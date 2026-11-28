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
	Audio,
	Flash,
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

	/// <summary>
	/// The text is JSON (highlighted as such)
	/// </summary>
	[ObservableProperty] private Boolean _isJson;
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

	/// <summary>
	/// Turn slowly around the model (View > Auto-Orbit); dragging or panning turns it off, zooming does not
	/// </summary>
	[ObservableProperty] private Boolean _autoOrbit;

	[CommunityToolkit.Mvvm.Input.RelayCommand]
	private void ToggleAutoOrbit() => this.AutoOrbit = !this.AutoOrbit;

	/// <summary>
	/// Keep the preview's floating window above other windows (View > Preview Always on Top)
	/// </summary>
	[ObservableProperty] private Boolean _alwaysOnTop;

	[CommunityToolkit.Mvvm.Input.RelayCommand]
	private void ToggleAlwaysOnTop() => this.AlwaysOnTop = !this.AlwaysOnTop;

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

	private sealed record Result(PreviewKind Kind, String Message = "", String? Text = null, Boolean IsXml = false, DdsImage? Image = null, Byte[]? Bytes = null, unp4k.archive.Models.LoadedModel? Model = null, IReadOnlyList<(unp4k.archive.Models.ModelMaterial Material, UInt32[] Ball)>? Materials = null, VfsFile? File = null, LoadedAudio? Audio = null, FlashFile? Flash = null, Byte[]? Picture = null, Boolean IsJson = false);

	/// <summary>
	/// A sound ready to play: the decoded clip, the .wem it came from (for saving as Ogg), and for a
	/// soundbank, the media inside it
	/// </summary>
	public sealed record LoadedAudio(unp4k.archive.Audio.AudioClip? Clip, Byte[]? Source, String Description, Byte[]? Bank, IReadOnlyList<BankMediaItem> Media);

	public sealed record BankMediaItem(unp4k.archive.Audio.WwiseAudio.BankMedia Media)
	{
		public override String ToString() => $"{this.Media.Id}.wem · {ItemViewModel.FormatSize(this.Media.Size)}";
	}

	#region Flash / Scaleform

	[ObservableProperty] private IReadOnlyList<FlashImage> _flashImages = Array.Empty<FlashImage>();
	[ObservableProperty] private FlashImage? _selectedFlashImage;
	[ObservableProperty] private Avalonia.Media.Imaging.Bitmap? _flashBitmap;
	[ObservableProperty] private String _flashImageNote = String.Empty;

	public Boolean HasFlashImages => this.FlashImages.Count > 0;

	/// <summary>
	/// The .gfx/.swf being shown (its external textures resolve beside it)
	/// </summary>
	public VfsFile? FlashSource { get; private set; }

	partial void OnFlashImagesChanged(IReadOnlyList<FlashImage> value) => this.OnPropertyChanged(nameof(HasFlashImages));

	partial void OnSelectedFlashImageChanged(FlashImage? value)
	{
		var previous = this.FlashBitmap;
		this.FlashBitmap = null;
		previous?.Dispose();
		this.FlashImageNote = String.Empty;
		if (value == null || this.FlashSource is not { } source) return;

		// Decode off the UI thread: external textures are DDS files
		Task.Run(() => DecodeFlashImage(source, value)).ContinueWith(task =>
		{
			if (this.SelectedFlashImage != value) { (task.Result.Image as IDisposable)?.Dispose(); return; }
			this.FlashBitmap = task.Result.Image;
			this.FlashImageNote = task.Result.Note;
		}, TaskScheduler.FromCurrentSynchronizationContext());
	}

	/// <summary>
	/// The picture for an image in a Flash file, and a line about it
	/// </summary>
	public static (Avalonia.Media.Imaging.Bitmap? Image, String Note) DecodeFlashImage(VfsFile source, FlashImage image)
	{
		try
		{
			if (image.Rgba != null) return (ToBitmap(new DdsImage(image.Width, image.Height, image.Rgba, String.Empty)), $"{image.Width}×{image.Height}, {image.Kind}");
			if (image.Encoded != null) return (new Avalonia.Media.Imaging.Bitmap(new MemoryStream(image.Encoded)), $"{image.Kind}, {ItemViewModel.FormatSize(image.Encoded.Length)}");

			if (image.ExternalFile != null)
			{
				if (FlashFile.ResolveExternal(source, image.ExternalFile) is not { } file) return (null, $"Not in the archive: {image.ExternalFile}");
				var dds = DdsDecoder.Decode(file);
				return (ToBitmap(dds), $"{file.RelativePath} · {dds.Description}");
			}
		}
		catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or ArgumentException or IOException)
		{
			return (null, $"Could not decode: {ex.Message}");
		}

		return (null, image.Kind);
	}

	#endregion

	#region Audio

	[ObservableProperty] private unp4k.archive.Audio.AudioClip? _audioClip;
	[ObservableProperty] private String _audioDescription = String.Empty;
	[ObservableProperty] private IReadOnlyList<BankMediaItem> _bankMedia = Array.Empty<BankMediaItem>();
	[ObservableProperty] private BankMediaItem? _selectedMedia;
	[ObservableProperty] private Boolean _isPlaying;
	[ObservableProperty] private Double _playPosition = -1;

	public Boolean HasBankMedia => this.BankMedia.Count > 0;

	/// <summary>
	/// The .wem the clip came from: saved as Ogg when it is Wwise Vorbis
	/// </summary>
	public Byte[]? AudioSource { get; private set; }
	public Boolean CanSaveOgg => this.AudioSource != null && (unp4k.archive.Audio.WwiseVorbis.IsWwiseVorbis(this.AudioSource) || this.AudioSource.AsSpan().StartsWith("OggS"u8));

	private Byte[]? _bank;
	private Avalonia.Threading.DispatcherTimer? _playTimer;
	private System.Diagnostics.Stopwatch? _playClock;
	private Boolean _settingMedia;

	partial void OnBankMediaChanged(IReadOnlyList<BankMediaItem> value) => this.OnPropertyChanged(nameof(HasBankMedia));

	private static LoadedAudio LoadAudio(VfsFile file, CancellationToken token)
	{
		var bytes = file.ReadAllBytes();

		if (bytes.AsSpan().StartsWith("OggS"u8))
		{
			var ogg = unp4k.archive.Audio.WwiseAudio.DecodeOgg(bytes);
			return new LoadedAudio(ogg, bytes, $"Ogg Vorbis · {ogg.Channels} channel{(ogg.Channels == 1 ? "" : "s")} · {ogg.SampleRate:N0} Hz · {ogg.Duration.ToString(@"m\:ss\.f")}", null, Array.Empty<BankMediaItem>());
		}

		if (bytes.AsSpan().StartsWith("BKHD"u8))
		{
			var bank = unp4k.archive.Audio.WwiseAudio.ReadBank(bytes);
			var media = bank.Media.Select(m => new BankMediaItem(m)).ToList();
			var about = $"Wwise soundbank (version {bank.Version}): {bank.Media.Count} embedded sound{(bank.Media.Count == 1 ? "" : "s")}, {bank.HierarchyObjects:N0} events/objects. Sections: {String.Join(", ", bank.Sections.Select(s => $"{s.Key} {ItemViewModel.FormatSize(s.Value)}"))}";
			if (media.Count == 0) return new LoadedAudio(null, null, about + ". The sounds it plays are separate .wem files (named by id).", bytes, media);

			var first = bank.Media[0];
			var source = bytes.AsSpan(first.Offset, first.Size).ToArray();
			token.ThrowIfCancellationRequested();
			return new LoadedAudio(unp4k.archive.Audio.WwiseAudio.Decode(source), source, about, bytes, media);
		}

		var clip = unp4k.archive.Audio.WwiseAudio.Decode(bytes);
		return new LoadedAudio(clip, bytes, Describe(clip, bytes), null, Array.Empty<BankMediaItem>());
	}

	private static String Describe(unp4k.archive.Audio.AudioClip clip, Byte[] source) =>
		$"{(unp4k.archive.Audio.WwiseVorbis.IsWwiseVorbis(source) ? "Wwise Vorbis" : "PCM")} · {clip.Channels} channel{(clip.Channels == 1 ? "" : "s")} · {clip.SampleRate:N0} Hz · {clip.Duration.ToString(@"m\:ss\.f")}";

	private void ShowAudio(LoadedAudio audio)
	{
		this.StopAudio();
		this._bank = audio.Bank;
		this.AudioSource = audio.Source;
		this.AudioClip = audio.Clip;
		this.AudioDescription = audio.Clip != null && audio.Source != null ? $"{audio.Description}{(audio.Bank != null ? "\n" : String.Empty)}{(audio.Bank != null ? Describe(audio.Clip, audio.Source) : String.Empty)}" : audio.Description;
		this.OnPropertyChanged(nameof(CanSaveOgg));

		this._settingMedia = true;
		this.BankMedia = audio.Media;
		this.SelectedMedia = audio.Media.FirstOrDefault();
		this._settingMedia = false;
	}

	partial void OnSelectedMediaChanged(BankMediaItem? value)
	{
		if (this._settingMedia || value == null || this._bank is not { } bank) return;

		// Another sound in the bank
		this.StopAudio();
		var source = bank.AsSpan(value.Media.Offset, value.Media.Size).ToArray();

		try
		{
			this.AudioSource = source;
			this.AudioClip = unp4k.archive.Audio.WwiseAudio.Decode(source);
			var about = this.AudioDescription.Split('\n')[0];
			this.AudioDescription = $"{about}\n{Describe(this.AudioClip, source)}";
		}
		catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
		{
			this.AudioClip = null;
			this.AudioDescription = $"{this.AudioDescription.Split('\n')[0]}\nThis sound could not be decoded: {ex.Message}";
		}

		this.OnPropertyChanged(nameof(CanSaveOgg));
	}

	[CommunityToolkit.Mvvm.Input.RelayCommand]
	private void PlayAudio()
	{
		if (this.AudioClip is not { } clip) return;

		try
		{
			unp4k.gui.Views.AudioPlayer.Play(clip.ToWav(), clip.Duration);
		}
		catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
		{
			this.Message = $"Could not play: {ex.Message}";
			return;
		}

		this.IsPlaying = true;
		this._playClock = System.Diagnostics.Stopwatch.StartNew();
		this._playTimer ??= new Avalonia.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(40), Avalonia.Threading.DispatcherPriority.Background, (_, _) => this.TickAudio());
		this._playTimer.Start();
	}

	private void TickAudio()
	{
		var duration = this.AudioClip?.Duration.TotalSeconds ?? 0;
		var elapsed = this._playClock?.Elapsed.TotalSeconds ?? 0;

		// Stop when the player ends (or the sound's length has passed)
		if (duration <= 0 || elapsed >= duration + 0.25 || (!unp4k.gui.Views.AudioPlayer.IsPlaying && elapsed > 0.5))
		{
			this.StopAudio();
			return;
		}

		this.PlayPosition = Math.Min(1, elapsed / duration);
	}

	[CommunityToolkit.Mvvm.Input.RelayCommand]
	public void StopAudio()
	{
		unp4k.gui.Views.AudioPlayer.Stop();
		this._playTimer?.Stop();
		this.IsPlaying = false;
		this.PlayPosition = -1;
	}

	#endregion

	/// <summary>
	/// JSON indented, two spaces (as written if it does not parse)
	/// </summary>
	private static String PrettyJson(String json)
	{
		try
		{
			using var document = System.Text.Json.JsonDocument.Parse(json, new System.Text.Json.JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = System.Text.Json.JsonCommentHandling.Skip });
			return System.Text.Json.JsonSerializer.Serialize(document.RootElement, new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
		}
		catch (System.Text.Json.JsonException)
		{
			return json;
		}
	}

	private static String Summarise(unp4k.archive.Models.LoadedModel model)
	{
		var textured = model.Materials.Count(m => m?.Texture != null);
		var parts = model.PartCount > 1 ? $"{model.PartCount} parts put together, " : String.Empty;
		var summary = $"{parts}{model.TriangleCount:N0} triangles, {model.Mesh.Submeshes.Length} submeshes, {model.Materials.Count} materials ({textured} textured). Drag to orbit, right-drag to pan, scroll to zoom, double-click to reset.";
		return model.Warnings.Count > 0 ? summary + " " + String.Join(" ", model.Warnings) : summary;
	}

	#region Variants (liveries and paints)

	/// <summary>
	/// The model's liveries / paints (the default first); empty when the game defines none
	/// </summary>
	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(HasVariants))]
	private IReadOnlyList<unp4k.archive.Models.ModelVariant> _variants = Array.Empty<unp4k.archive.Models.ModelVariant>();

	[ObservableProperty] private unp4k.archive.Models.ModelVariant? _selectedVariant;

	public Boolean HasVariants => this.Variants.Count > 1;

	private VfsFile? _modelFile;
	private Boolean _settingVariants;
	private CancellationTokenSource? _variantCancellation;

	/// <summary>
	/// Looks up the model's variants after it is shown (it reads game database records)
	/// </summary>
	private void FindVariants(VfsFile file)
	{
		this._variantCancellation?.Cancel();
		var token = (this._variantCancellation = new CancellationTokenSource()).Token;

		Task.Run(() => unp4k.archive.Models.ModelLoader.FindVariants(file, token), token).ContinueWith(task =>
		{
			if (!task.IsCompletedSuccessfully || token.IsCancellationRequested || this._modelFile != file) return;

			this._settingVariants = true;
			this.Variants = task.Result;
			this.SelectedVariant = task.Result.FirstOrDefault();
			this._settingVariants = false;
		}, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.FromCurrentSynchronizationContext());
	}

	partial void OnSelectedVariantChanged(unp4k.archive.Models.ModelVariant? value)
	{
		if (this._settingVariants || this._modelFile is not { } file || this.Kind != PreviewKind.Model) return;

		// Reload with the chosen palette / material; the default is loaded without a variant
		var variant = value == this.Variants.FirstOrDefault() ? null : value;
		this._variantCancellation?.Cancel();
		var token = (this._variantCancellation = new CancellationTokenSource()).Token;
		this.Message = $"Loading {value?.Name}…";

		Task.Run(() => unp4k.archive.Models.ModelLoader.Load(file, cancellationToken: token, variant: variant), token).ContinueWith(task =>
		{
			if (token.IsCancellationRequested || this._modelFile != file) return;

			if (task.IsCompletedSuccessfully)
			{
				this.Model = task.Result;
				this.Message = Summarise(task.Result);
			}
			else
			{
				this.Message = task.Exception?.GetBaseException().Message ?? "Could not load that paint";
			}
		}, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.FromCurrentSynchronizationContext());
	}

	#endregion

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

					case ContentKind.Audio:
						return new Result(PreviewKind.Audio, Audio: LoadAudio(file, token));

					case ContentKind.Raster:
						return new Result(PreviewKind.Image, Image: RasterImage.Decode(file.Name, file.ReadAllBytes()));

					case ContentKind.Stars:
					{
						var stars = StarCatalogue.Read(file.ReadAllBytes());
						return new Result(PreviewKind.Image, Image: StarCatalogue.SkyMap(stars));
					}

					case ContentKind.Picture:
						return new Result(PreviewKind.Image, $"{ItemViewModel.FormatSize(file.Size)} {file.Extension.TrimStart('.').ToUpperInvariant()}", Picture: file.ReadAllBytes());

					case ContentKind.Svg:
					{
						var (png, about) = unp4k.gui.Views.ImageRendering.Svg(file.ReadAllBytes());
						return new Result(PreviewKind.Image, about, Picture: png);
					}

					case ContentKind.Font:
					{
						var (png, about) = unp4k.gui.Views.ImageRendering.FontSample(file.ReadAllBytes());
						return new Result(PreviewKind.Image, about, Picture: png);
					}

					case ContentKind.FaceRig:
						return new Result(PreviewKind.Text, "Names inside a CIG face rig file; its layout is not decoded", FaceRigFiles.Describe(file.Name, file.ReadAllBytes()));

					case ContentKind.Json:
					{
						var (json, jsonTruncated) = ContentInspector.ReadText(file, MaxTextBytes);
						return new Result(PreviewKind.Text, jsonTruncated ? $"Showing the first {ItemViewModel.FormatSize(MaxTextBytes)}" : "JSON, formatted", jsonTruncated ? json : PrettyJson(json), IsJson: !jsonTruncated);
					}

					case ContentKind.Flash:
					{
						var flash = FlashFile.Read(file.ReadAllBytes());
						var report = flash.Describe(name => FlashFile.ResolveExternal(file, name)?.RelativePath);
						var images = flash.Images.Count == 0 ? String.Empty : $" · {flash.Images.Count} image(s)";
						return new Result(PreviewKind.Flash, $"{(flash.Signature is "GFX" or "CFX" ? "Scaleform" : "Flash")} user interface{images}. Shapes and ActionScript are listed, not drawn.", report, File: file, Flash: flash);
					}

					case ContentKind.Model:
					case ContentKind.Xml or ContentKind.CryXml when file.Extension.Equals(".cdf", StringComparison.OrdinalIgnoreCase):
						var model = unp4k.archive.Models.ModelLoader.Load(file, cancellationToken: token);
						return new Result(PreviewKind.Model, Summarise(model), Model: model, File: file);

					case ContentKind.Xml or ContentKind.CryXml when file.Extension.Equals(".mtl", StringComparison.OrdinalIgnoreCase):
						return LoadMaterials(file, token);

					case ContentKind.Text:
					case ContentKind.Xml:
					case ContentKind.CryXml:
						var (text, truncated) = ContentInspector.ReadText(file, MaxTextBytes);
						return new Result(PreviewKind.Text, truncated ? $"Showing the first {ItemViewModel.FormatSize(MaxTextBytes)}" : String.Empty, text, content != ContentKind.Text);

					default:
						var bytes = file.ReadAllBytes(MaxHexBytes);

						// Object container lists and tables, damage maps: what is known, then the data
						if (ObjectContainerFiles.CanDescribe(file))
						{
							return new Result(PreviewKind.Text, "Decoded as far as the format is known; the rest in hex", ObjectContainerFiles.Describe(file));
						}

						// A character customizer save: what it is made of, then its data
						if (file.Extension.Equals(".chf", StringComparison.OrdinalIgnoreCase) && CharacterHeadFile.Unpack(bytes) is { } payload)
						{
							return new Result(PreviewKind.Text, $"Character customizer save: {payload.Length:N0} bytes of data (zstd-compressed in a 4 KB slot)", DescribeCharacter(file, bytes, payload, token));
						}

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

	/// <summary>
	/// A .chf as text: its header, the items it references (named from the game database), and a
	/// hex dump of the decompressed data
	/// </summary>
	private static String DescribeCharacter(VfsFile file, Byte[] bytes, Byte[] payload, CancellationToken token)
	{
		var text = new System.Text.StringBuilder();
		text.AppendLine("Character customizer save (.chf)");
		text.AppendLine($"  header: \"BB\", unknown 0x{BitConverter.ToUInt16(bytes, 2):X4}, unknown 0x{BitConverter.ToUInt32(bytes, 4):X8}, {BitConverter.ToInt32(bytes, 8):N0} bytes compressed, {payload.Length:N0} bytes of data");
		text.AppendLine();

		var resolve = unp4k.archive.Models.ModelLoader.RecordResolver(file, token);
		if (resolve == null)
		{
			text.AppendLine("Items: open this from a Data.p4k with its game database to name them");
		}
		else
		{
			text.AppendLine("Items (game database records, as CryGUIDs):");
			foreach (var (offset, reference, record) in CharacterHeadFile.References(payload, resolve))
			{
				text.AppendLine($"  0x{offset:X4}  {Path.GetFileNameWithoutExtension(record),-48} {reference}  {record}");
			}
		}

		text.AppendLine();
		text.AppendLine("Data (decompressed):");
		for (var row = 0; row < payload.Length; row += 16)
		{
			var line = payload.AsSpan(row, Math.Min(16, payload.Length - row));
			var hex = String.Join(" ", line.ToArray().Select(b => b.ToString("X2")));
			var ascii = new String(line.ToArray().Select(b => b is >= 32 and < 127 ? (Char)b : '.').ToArray());
			text.AppendLine($"  {row:X4}  {hex,-47}  {ascii}");
		}

		return text.ToString();
	}

	private void Apply(Result result)
	{
		this.Reset(result.Kind, result.Message);

		switch (result.Kind)
		{
			case PreviewKind.Text:
				this.IsJson = result.IsJson && result.Text!.Length <= MaxHighlightedChars;
				this.IsXml = result.IsXml && result.Text!.Length <= MaxHighlightedChars;
				this.Text = result.Text;
				break;

			case PreviewKind.Image when result.Picture != null:
				this.Image = new Bitmap(new MemoryStream(result.Picture));
				this.Message = $"{result.Message} · {this.Image.PixelSize.Width}×{this.Image.PixelSize.Height}".TrimStart(' ', '·');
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
				this._modelFile = result.File;
				if (result.File != null) this.FindVariants(result.File);
				break;

			case PreviewKind.Audio:
				this.ShowAudio(result.Audio!);
				break;

			case PreviewKind.Flash:
				this.FlashSource = result.File;
				this.FlashImages = result.Flash!.Images;
				this.IsJson = false;
				this.SelectedFlashImage = result.Flash.Images.FirstOrDefault(i => i.Rgba != null || i.Encoded != null || i.ExternalFile != null);
				this.IsXml = false;
				this.Text = result.Text;
				break;

			case PreviewKind.Material:
				this.Materials = result.Materials!.Select(m => new MaterialCardViewModel(m.Material, ToBitmap(m.Ball, MaterialBallSize * 2))).ToList();
				this.IsJson = false;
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
		this._modelFile = null;
		this.StopAudio();
		this.FlashSource = null;
		this.FlashImages = Array.Empty<FlashImage>();
		this.SelectedFlashImage = null;
		this.AudioClip = null;
		this.AudioSource = null;
		this._bank = null;
		this.BankMedia = Array.Empty<BankMediaItem>();
		this._variantCancellation?.Cancel();
		this._settingVariants = true;
		this.Variants = Array.Empty<unp4k.archive.Models.ModelVariant>();
		this.SelectedVariant = null;
		this._settingVariants = false;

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

	public static Bitmap ToBitmap(DdsImage image)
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
