using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using AvaloniaEdit.Document;
using unp4k.gui.ViewModels;

namespace unp4k.gui.Views;

/// <summary>
/// The preview pane: text/XML, images, 3D models, materials and hex
/// </summary>
public partial class PreviewView : UserControl
{
	private PreviewViewModel? _preview;

	public PreviewView()
	{
		this.InitializeComponent();
		this.Checker.Background = this.CreateCheckerBrush();
		this.SaveWavButton.Click += async (_, _) => await this.SaveAudioAsync(ogg: false);
		this.SaveOggButton.Click += async (_, _) => await this.SaveAudioAsync(ogg: true);
		this.ExportFlashImagesButton.Click += async (_, _) => await this.ExportFlashImagesAsync();
		this.FlashChecker.Background = this.CreateCheckerBrush();
		this.ActualThemeVariantChanged += (_, _) =>
		{
			this.Checker.Background = this.CreateCheckerBrush();
			this.FlashChecker.Background = this.CreateCheckerBrush();
			this.ApplyHighlighting();
		};
	}

	protected override void OnDataContextChanged(EventArgs e)
	{
		base.OnDataContextChanged(e);

		if (this._preview != null) this._preview.PropertyChanged -= this.OnPreviewChanged;
		this._preview = this.DataContext as PreviewViewModel;

		if (this._preview != null)
		{
			this._preview.PropertyChanged += this.OnPreviewChanged;

			// Docked again or floated: show what is already loaded
			this.ShowText();
			this.ApplyHighlighting();
			this.LayOutText();
		}
	}

	private void OnPreviewChanged(Object? sender, PropertyChangedEventArgs e)
	{
		switch (e.PropertyName)
		{
			case nameof(PreviewViewModel.Text):
				this.ShowText();
				break;

			case nameof(PreviewViewModel.IsXml):
			case nameof(PreviewViewModel.IsJson):
				this.ApplyHighlighting();
				break;

			case nameof(PreviewViewModel.Kind):
				this.LayOutText();
				break;
		}
	}

	/// <summary>
	/// The editor keeps the text in its own rope structure; set it directly rather than binding
	/// </summary>
	private void ShowText()
	{
		this.TextPreview.Document = new TextDocument(this._preview?.Text ?? String.Empty);
		this.TextPreview.ScrollToHome();
	}

	/// <summary>
	/// A material file splits the pane: materials above, XML below; plain text gets it all
	/// </summary>
	private void LayOutText()
	{
		var material = this._preview?.Kind is PreviewKind.Material or PreviewKind.Flash;
		var rows = this.TextSplit.RowDefinitions;
		rows[0].Height = material ? new GridLength(3, GridUnitType.Star) : new GridLength(0);
		rows[1].Height = new GridLength(material ? 5 : 0);
		rows[2].Height = new GridLength(material ? 2 : 1, GridUnitType.Star);
	}

	/// <summary>
	/// XML colours for the current theme (light or dark)
	/// </summary>
	private void ApplyHighlighting() =>
		this.TextPreview.SyntaxHighlighting = this._preview?.IsXml == true ? XmlHighlighting.For(this.ActualThemeVariant)
			: this._preview?.IsJson == true ? XmlHighlighting.JsonFor(this.ActualThemeVariant)
			: null;

	/// <summary>
	/// Saves the sound as WAV (decoded) or Ogg Vorbis (rebuilt from the Wwise file, not re-encoded)
	/// </summary>
	private async Task SaveAudioAsync(Boolean ogg)
	{
		if (this._preview is not { AudioClip: { } clip } preview || TopLevel.GetTopLevel(this) is not { } top) return;

		var name = Path.GetFileNameWithoutExtension(preview.SelectedMedia?.Media.Id.ToString() ?? preview.Title);
		var extension = ogg ? ".ogg" : ".wav";
		var target = await top.StorageProvider.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
		{
			Title = "Save sound",
			SuggestedFileName = name + extension,
			DefaultExtension = extension.TrimStart('.'),
			FileTypeChoices = new[] { new Avalonia.Platform.Storage.FilePickerFileType(ogg ? "Ogg Vorbis" : "WAV audio") { Patterns = new[] { "*" + extension } } },
		});

		if (target?.TryGetLocalPath() is not { } path) return;

		var source = preview.AudioSource!;
		var bytes = ogg ? (source.AsSpan().StartsWith("OggS"u8) ? source : unp4k.archive.Audio.WwiseVorbis.ToOgg(source)) : clip.ToWav();
		await File.WriteAllBytesAsync(path, bytes);
		preview.Message = $"Saved {Path.GetFileName(path)}";
	}

	/// <summary>
	/// Saves every image of the Flash file to a folder: embedded bitmaps as PNG, embedded JPEG/PNG/GIF
	/// as they are, the external textures it uses decoded to PNG
	/// </summary>
	private async Task ExportFlashImagesAsync()
	{
		if (this._preview is not { FlashSource: { } source } preview || TopLevel.GetTopLevel(this) is not { } top) return;

		var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = $"Export the images of {source.Name} to…" });
		if (folders.FirstOrDefault()?.TryGetLocalPath() is not { } folder) return;

		var images = preview.FlashImages;
		preview.Message = $"Exporting {images.Count} image(s)…";

		var (written, missing) = await Task.Run(() =>
		{
			Int32 count = 0, notFound = 0;
			foreach (var image in images)
			{
				try
				{
					var name = $"{Path.GetFileNameWithoutExtension(source.Name)}_{image.CharacterId}";
					if (image.Rgba != null)
					{
						File.WriteAllBytes(Path.Combine(folder, name + ".png"), unp4k.archive.Models.PngWriter.Encode(image.Rgba, image.Width, image.Height));
					}
					else if (image.Encoded != null)
					{
						var extension = image.Kind.StartsWith("PNG") ? ".png" : image.Kind.StartsWith("GIF") ? ".gif" : ".jpg";
						File.WriteAllBytes(Path.Combine(folder, name + extension), image.Encoded);
					}
					else if (image.ExternalFile != null && unp4k.archive.Content.FlashFile.ResolveExternal(source, image.ExternalFile) is { } texture)
					{
						var dds = unp4k.archive.Content.DdsDecoder.Decode(texture, 8192);
						File.WriteAllBytes(Path.Combine(folder, Path.GetFileNameWithoutExtension(texture.Name) + ".png"), unp4k.archive.Models.PngWriter.Encode(dds.Rgba, dds.Width, dds.Height));
					}
					else
					{
						notFound++;
						continue;
					}

					count++;
				}
				catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or IOException)
				{
					notFound++;
				}
			}

			return (count, notFound);
		});

		preview.Message = $"Exported {written} image(s) to {folder}{(missing > 0 ? $"; {missing} not available" : String.Empty)}";
	}

	/// <summary>
	/// Checkerboard shown behind textures so transparency is visible
	/// </summary>
	private IBrush CreateCheckerBrush()
	{
		var a = this.FindResource("CheckerA") as IBrush ?? Brushes.White;
		var b = this.FindResource("CheckerB") as IBrush ?? Brushes.LightGray;

		var group = new DrawingGroup();
		group.Children.Add(new GeometryDrawing { Brush = a, Geometry = new RectangleGeometry(new Rect(0, 0, 16, 16)) });
		group.Children.Add(new GeometryDrawing { Brush = b, Geometry = new RectangleGeometry(new Rect(0, 0, 8, 8)) });
		group.Children.Add(new GeometryDrawing { Brush = b, Geometry = new RectangleGeometry(new Rect(8, 8, 8, 8)) });

		return new DrawingBrush(group)
		{
			TileMode = TileMode.Tile,
			DestinationRect = new RelativeRect(0, 0, 16, 16, RelativeUnit.Absolute),
			SourceRect = new RelativeRect(0, 0, 16, 16, RelativeUnit.Absolute),
		};
	}
}
