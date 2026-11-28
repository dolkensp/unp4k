using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using unp4k.archive.Content;
using unp4k.archive.Vfs;

namespace unp4k.gui.ViewModels;

public enum PreviewKind
{
	None,
	Loading,
	Info,
	Text,
	Image,
	Model,
	Material,
	Hex,
	Error,
}

/// <summary>
/// Loads a preview for the selected item in the background. Each new selection cancels the last.
/// </summary>
public sealed partial class PreviewViewModel : ObservableObject
{
	/// <summary>
	/// Text previews are capped so a huge file can't stall the UI
	/// </summary>
	public const Int32 MaxTextBytes = 32 << 20;

	public const Int32 MaxHexBytes = 16 << 20;

	/// <summary>
	/// Above this size, syntax highlighting is turned off to keep scrolling smooth
	/// </summary>
	public const Int32 MaxHighlightedChars = 4 << 20;

	private CancellationTokenSource? _cancellation;

	[ObservableProperty] private PreviewKind _kind;
	[ObservableProperty] private String _title = String.Empty;
	[ObservableProperty] private String _subtitle = String.Empty;
	[ObservableProperty] private String _message = String.Empty;
	[ObservableProperty] private String? _text;
	[ObservableProperty] private Boolean _isXml;
	[ObservableProperty] private Bitmap? _image;
	[ObservableProperty] private HexLines? _hex;
	[ObservableProperty] private unp4k.archive.Models.LoadedModel? _model;
	[ObservableProperty] private IReadOnlyList<MaterialCardViewModel>? _materials;

	/// <summary>
	/// How 3D models are drawn (View ▸ View Mode)
	/// </summary>
	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(IsTextured), nameof(IsSolid), nameof(IsWireframe))]
	private unp4k.archive.Models.ModelViewMode _viewMode = Enum.TryParse<unp4k.archive.Models.ModelViewMode>(Environment.GetEnvironmentVariable("UNP4K_VIEW_MODE"), true, out var mode) ? mode : default;

	/// <summary>
	/// Draw models on the GPU when it works (View ▸ Renderer); off uses the CPU renderer
	/// </summary>
	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(UseCpu))]
	private Boolean _useGpu = true;

	public Boolean IsTextured => this.ViewMode == unp4k.archive.Models.ModelViewMode.Textured;
	public Boolean IsSolid => this.ViewMode == unp4k.archive.Models.ModelViewMode.Solid;
	public Boolean IsWireframe => this.ViewMode == unp4k.archive.Models.ModelViewMode.Wireframe;
	public Boolean UseCpu => !this.UseGpu;

	[CommunityToolkit.Mvvm.Input.RelayCommand]
	private void SetViewMode(String mode) => this.ViewMode = Enum.Parse<unp4k.archive.Models.ModelViewMode>(mode);

	[CommunityToolkit.Mvvm.Input.RelayCommand]
	private void SetRenderer(String renderer) => this.UseGpu = renderer == "GPU";

	/// <summary>
	/// Raised (on the UI thread) when a preview has finished loading
	/// </summary>
	public event EventHandler? Loaded;

	public void Clear()
	{
		this._cancellation?.Cancel();
		this.Reset(PreviewKind.None);
		this.Title = this.Subtitle = String.Empty;
	}

	public async Task ShowAsync(VfsNode? node)
	{
		this._cancellation?.Cancel();
		var cancellation = this._cancellation = new CancellationTokenSource();
		var token = cancellation.Token;

		if (node == null)
		{
			this.Clear();
			return;
		}

		this.Title = node.Name;
		this.Subtitle = Describe(node);

		// Show "Loading" only if the preview takes a moment, to avoid flicker
		var loading = Task.Delay(150, token).ContinueWith(t =>
		{
			if (!t.IsCanceled) Dispatcher.UIThread.Post(() => { if (!token.IsCancellationRequested) this.Reset(PreviewKind.Loading, "Loading…"); });
		}, TaskScheduler.Default);

		try
		{
			var result = await Task.Run(() => Load(node, token), token);
			if (token.IsCancellationRequested) return;

			this.Apply(result);
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex)
		{
			if (!token.IsCancellationRequested) this.Reset(PreviewKind.Error, ex.Message);
		}
		finally
		{
			if (!token.IsCancellationRequested)
			{
				cancellation.Cancel();
				this.Loaded?.Invoke(this, EventArgs.Empty);
			}
		}
	}

	private sealed record Result(PreviewKind Kind, String Message = "", String? Text = null, Boolean IsXml = false, DdsImage? Image = null, Byte[]? Bytes = null, unp4k.archive.Models.LoadedModel? Model = null, IReadOnlyList<(unp4k.archive.Models.ModelMaterial Material, UInt32[] Ball)>? Materials = null);

	/// <summary>
	/// Size of each material ball, in pixels
	/// </summary>
	public const Int32 MaterialBallSize = 96;

	private static Result Load(VfsNode node, CancellationToken token)
	{
		switch (node)
		{
			case VfsFolder folder:
				return new Result(PreviewKind.Info, $"{folder.Folders.Count:N0} folders, {folder.FileCount:N0} files");

			case VfsFile { IsContainer: true } container:
				var kind = ContainerKinds.Get(container.Name) == ContainerKind.DataForge ? "DataForge database" : "archive";
				var how = container.IsMounted ? "It is open: double-click to browse it." : "Double-click to open it and browse its contents.";
				var cost = container is P4kFile { Entry.Method: not 0 } ? " Compressed databases are unpacked to a temporary file first." : String.Empty;
				return new Result(PreviewKind.Info, $"This is a {kind}. {how}{cost}");

			case VfsFile file:
				var content = ContentInspector.Detect(file);
				token.ThrowIfCancellationRequested();

				switch (content)
				{
					case ContentKind.Dds:
						return new Result(PreviewKind.Image, Image: DdsDecoder.Decode(file));

					case ContentKind.Model:
						var model = unp4k.archive.Models.ModelLoader.Load(file, cancellationToken: token);
						var textured = model.Materials.Count(m => m?.Texture != null);
						var summary = $"{model.TriangleCount:N0} triangles, {model.Mesh.Submeshes.Length} parts, {model.Materials.Count} materials ({textured} textured). Drag to orbit, right-drag to pan, scroll to zoom, double-click to reset.";
						if (model.Warnings.Count > 0) summary += " " + String.Join(" ", model.Warnings);
						return new Result(PreviewKind.Model, summary, Model: model);

					case ContentKind.Xml or ContentKind.CryXml when file.Extension.Equals(".mtl", StringComparison.OrdinalIgnoreCase):
						return LoadMaterials(file, token);

					case ContentKind.Text:
					case ContentKind.Xml:
					case ContentKind.CryXml:
						var (text, truncated) = ContentInspector.ReadText(file, MaxTextBytes);
						return new Result(PreviewKind.Text, truncated ? $"Showing the first {ItemViewModel.FormatSize(MaxTextBytes)}" : String.Empty, text, content != ContentKind.Text);

					default:
						var bytes = file.ReadAllBytes(MaxHexBytes);
						var note = file.Size > MaxHexBytes ? $"Showing the first {ItemViewModel.FormatSize(MaxHexBytes)}" : String.Empty;
						return new Result(PreviewKind.Hex, note, Bytes: bytes);
				}

			default:
				return new Result(PreviewKind.None);
		}
	}

	/// <summary>
	/// A material file: its materials as rendered balls with their details, above the XML
	/// </summary>
	private static Result LoadMaterials(VfsFile file, CancellationToken token)
	{
		var (text, truncated) = ContentInspector.ReadText(file, MaxTextBytes);
		var library = unp4k.archive.Models.ModelLoader.LoadMaterials(file, cancellationToken: token);
		token.ThrowIfCancellationRequested();

		var materials = library.Materials.Where(m => m != null).Select(m => m!).ToList();
		var balls = new UInt32[materials.Count][];
		Parallel.For(0, materials.Count, new ParallelOptions { CancellationToken = token }, i => balls[i] = unp4k.archive.Models.MaterialPreview.Render(materials[i], MaterialBallSize * 2));

		var parts = new List<String> { $"{materials.Count} material{(materials.Count == 1 ? "" : "s")}" };
		if (library.Palette != null) parts.Add($"paint scheme {Path.GetFileNameWithoutExtension(library.Palette.RecordPath)}");
		var missing = materials.Sum(m => m.Textures.Count(t => t.Found == false));
		if (missing > 0) parts.Add($"{missing} texture file{(missing == 1 ? "" : "s")} not in the archive");
		if (truncated) parts.Add($"XML shows the first {ItemViewModel.FormatSize(MaxTextBytes)}");

		return new Result(PreviewKind.Material, String.Join(" · ", parts), text, IsXml: true, Materials: materials.Select((m, i) => (m, balls[i])).ToList());
	}

	private void Apply(Result result)
	{
		this.Reset(result.Kind, result.Message);

		switch (result.Kind)
		{
			case PreviewKind.Text:
				this.IsXml = result.IsXml && result.Text!.Length <= MaxHighlightedChars;
				this.Text = result.Text;
				break;

			case PreviewKind.Image:
				this.Image = ToBitmap(result.Image!);
				this.Message = result.Image!.Description;
				break;

			case PreviewKind.Hex:
				this.Hex = new HexLines(result.Bytes!);
				break;

			case PreviewKind.Model:
				this.Model = result.Model;
				break;

			case PreviewKind.Material:
				this.Materials = result.Materials!.Select(m => new MaterialCardViewModel(m.Material, ToBitmap(m.Ball, MaterialBallSize * 2))).ToList();
				this.IsXml = result.Text!.Length <= MaxHighlightedChars;
				this.Text = result.Text;
				break;
		}
	}

	private void Reset(PreviewKind kind, String message = "")
	{
		this.Kind = kind;
		this.Message = message;
		this.Text = null;
		this.Hex = null;
		this.Model = null;

		if (this.Materials != null)
		{
			foreach (var card in this.Materials) card.Ball.Dispose();
			this.Materials = null;
		}

		var image = this.Image;
		this.Image = null;
		image?.Dispose();
	}

	private static Bitmap ToBitmap(UInt32[] pixels, Int32 size)
	{
		var bitmap = new WriteableBitmap(new PixelSize(size, size), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Opaque);

		using (var buffer = bitmap.Lock())
		{
			for (var y = 0; y < size; y++)
			{
				System.Runtime.InteropServices.Marshal.Copy((Int32[])(Object)pixels, y * size, buffer.Address + y * buffer.RowBytes, size);
			}
		}

		return bitmap;
	}

	private static Bitmap ToBitmap(DdsImage image)
	{
		var bitmap = new WriteableBitmap(new PixelSize(image.Width, image.Height), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Unpremul);

		using (var buffer = bitmap.Lock())
		{
			var rowBytes = image.Width * 4;

			for (var y = 0; y < image.Height; y++)
			{
				System.Runtime.InteropServices.Marshal.Copy(image.Rgba, y * rowBytes, buffer.Address + y * buffer.RowBytes, rowBytes);
			}
		}

		return bitmap;
	}

	private static String Describe(VfsNode node) => node switch
	{
		VfsFolder folder => folder.MountedFrom != null ? "Opened container" : "Folder",
		VfsFile file => String.Join(" · ", new[]
		{
			ItemViewModel.TypeName(file),
			file.Size >= 0 ? ItemViewModel.FormatSize(file.Size) : null,
			file.CompressedSize is { } packed && packed != file.Size ? $"{ItemViewModel.FormatSize(packed)} packed" : null,
			String.IsNullOrEmpty(file.Details) ? null : file.Details,
		}.Where(s => s != null)),
		_ => String.Empty,
	};
}
