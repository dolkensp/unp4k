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
		this.ActualThemeVariantChanged += (_, _) =>
		{
			this.Checker.Background = this.CreateCheckerBrush();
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
		var material = this._preview?.Kind == PreviewKind.Material;
		var rows = this.TextSplit.RowDefinitions;
		rows[0].Height = material ? new GridLength(3, GridUnitType.Star) : new GridLength(0);
		rows[1].Height = new GridLength(material ? 5 : 0);
		rows[2].Height = new GridLength(material ? 2 : 1, GridUnitType.Star);
	}

	/// <summary>
	/// XML colours for the current theme (light or dark)
	/// </summary>
	private void ApplyHighlighting() =>
		this.TextPreview.SyntaxHighlighting = this._preview?.IsXml == true ? XmlHighlighting.For(this.ActualThemeVariant) : null;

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

		var bytes = ogg ? unp4k.archive.Audio.WwiseVorbis.ToOgg(preview.AudioSource!) : clip.ToWav();
		await File.WriteAllBytesAsync(path, bytes);
		preview.Message = $"Saved {Path.GetFileName(path)}";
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
