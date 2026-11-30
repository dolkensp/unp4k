using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using Avalonia.Media.Imaging;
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
	private PreviewViewModel.ClipChoice? _paletteDrag;
	private Point _paletteFrom;

	/// <summary>
	/// The preview on screen (the window's menu resets its camera)
	/// </summary>
	public static PreviewView? Current { get; private set; }

	/// <summary>
	/// A preview view was put in a window (made anew when its pane is shown again or floats)
	/// </summary>
	public static event Action<PreviewView>? Attached;

	protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
	{
		base.OnAttachedToVisualTree(e);
		Current = this;
		Attached?.Invoke(this);
	}

	public PreviewView()
	{
		this.InitializeComponent();
		Current = this;
		this.ImageView.Checker = this.CreateCheckerBrush();

		// Find (Cmd/Ctrl+F) inside the text
		var search = AvaloniaEdit.Search.SearchPanel.Install(this.TextPreview);
		this.FindTextButton.Click += (_, _) => search.Open();

		// Cmd/Ctrl+click a path in the text to go to that file
		this.TextPreview.TextArea.AddHandler(PointerPressedEvent, async (_, e) =>
		{
			var command = e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Meta) || e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Control);
			if (!command || this.TextPreview.GetPositionFromPoint(e.GetPosition(this.TextPreview)) is not { } position) return;

			var reference = PathAt(this.TextPreview.Document, this.TextPreview.Document.GetOffset(position.Location));
			if (reference == null || MainWindow.Current is not { } window) return;

			e.Handled = true;
			await window.GoToReferenceAsync(reference);
		}, Avalonia.Interactivity.RoutingStrategies.Tunnel);

		this.ZoomInButton.Click += (_, _) => this.ImageView.ZoomBy(1.25);
		this.ZoomOutButton.Click += (_, _) => this.ImageView.ZoomBy(0.8);
		this.FitButton.Click += (_, _) => this.ImageView.Fit();
		this.ActualSizeButton.Click += (_, _) => this.ImageView.ActualSize();
		this.SaveImageButton.Click += async (_, _) => await this.SaveImageAsync();
		this.ResetCameraButton.Click += (_, _) => this.ResetCamera();
		this.LightBrightnessValue.DoubleTapped += (_, _) => this._preview?.ResetLightBrightnessCommand.Execute(null);
		this.ExportModelButton.Click += (_, _) =>
		{
			if (MainWindow.Current is { } window && this._preview?.ModelFile is { } file) _ = window.ExportModelsWithDialogAsync(new[] { file });
		};
		this.Waveform.Seek += fraction => this._preview?.SeekAudio(fraction);

		// Composer: choose clips in the list, then Add (Enter, or double-click) puts them after the
		// composition, Layer (Shift+Enter) at the playhead; or drag one onto a lane
		this.ComposerPalette.DoubleTapped += (_, _) => this.AddChosenClips(layer: false);
		this.ComposerAdd.Click += (_, _) => this.AddChosenClips(layer: false);
		this.ComposerLayer.Click += (_, _) => this.AddChosenClips(layer: true);
		this.ComposerPalette.KeyDown += (_, e) =>
		{
			if (e.Key == Avalonia.Input.Key.Enter)
			{
				this.AddChosenClips(layer: e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Shift));
				e.Handled = true;
			}
			else if (AnimationComposer.UndoKey(e) is { } redo && this._preview is { } preview)
			{
				if (redo) preview.RedoComposition();
				else preview.UndoComposition();
				e.Handled = true;
			}
		};
		this.ComposerPalette.SelectionChanged += (_, _) => this.UpdateComposerButtons();
		this.UpdateComposerButtons();
		this.ComposerSplitter.DragCompleted += (_, _) => this.SaveComposerLayout();
		this.ComposerListSplitter.DragCompleted += (_, _) => this.SaveComposerLayout();
		this.ModelArea.SizeChanged += (_, _) => this.ApplyComposerLayout();
		this.ComposerPalette.AddHandler(PointerPressedEvent, (_, e) =>
		{
			this._paletteDrag = ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as PreviewViewModel.PaletteItem)?.Choice;
			this._paletteFrom = e.GetPosition(this);
		}, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
		this.ComposerPalette.AddHandler(PointerMovedEvent, (_, e) =>
		{
			if (this._paletteDrag == null) return;
			var over = this.Composer.Bounds.Contains(e.GetPosition(this.Composer)) || new Rect(this.Composer.Bounds.Size).Contains(e.GetPosition(this.Composer));
			this.Composer.Cursor = over ? new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.DragCopy) : null;
		}, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
		this.ComposerPalette.AddHandler(PointerReleasedEvent, (_, e) =>
		{
			var choice = this._paletteDrag;
			this._paletteDrag = null;
			this.Composer.Cursor = null;
			if (choice == null || (e.GetPosition(this) - this._paletteFrom) is var moved && Math.Abs(moved.X) + Math.Abs(moved.Y) < 8) return;

			var point = e.GetPosition(this.Composer);
			if (new Rect(this.Composer.Bounds.Size).Contains(point)) this.Composer.Drop(choice, point);
		}, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);

		this.SaveSoundtrackItem.Click += async (_, _) => await this.SaveSoundtrackAsync();
		this.ExportCompositionItem.Click += async (_, _) => { if (MainWindow.Current is { } window) await window.ExportCompositionAsync(); };
		this.ExportSoundsButton.Click += async (_, _) => await this.ExportSoundsAsync();
		this.CopyHexButton.Click += async (_, _) => await this.CopyHexAsync();
		this.HexOffsetBox.KeyDown += (_, e) =>
		{
			if (e.Key != Avalonia.Input.Key.Enter) return;
			e.Handled = true;
			this.GoToOffset(this.HexOffsetBox.Text);
		};
		this.HexList.KeyDown += async (_, e) =>
		{
			if (e.Key == Avalonia.Input.Key.C && (e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Control) || e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Meta)))
			{
				e.Handled = true;
				await this.CopyHexAsync();
			}
		};
		this.SaveWavButton.Click += async (_, _) => await this.SaveAudioAsync(ogg: false);
		this.SaveOggButton.Click += async (_, _) => await this.SaveAudioAsync(ogg: true);
		this.ExportFlashImagesButton.Click += async (_, _) => await this.ExportFlashImagesAsync();
		this.FlashChecker.Background = this.CreateCheckerBrush();
		this.ActualThemeVariantChanged += (_, _) =>
		{
			this.ImageView.Checker = this.CreateCheckerBrush();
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
			this.ApplyComposerLayout();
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

			case nameof(PreviewViewModel.ShowComposer):
				if (!this._preview!.ShowComposer) this.SaveComposerLayout();
				this.ApplyComposerLayout();
				break;

			// Another file: its image starts fitted (another channel of the same one keeps the view)
			case nameof(PreviewViewModel.Title):
				this.ImageView.Fit();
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
	/// The path-like run of text around an offset (letters, digits, / \ . _ - and :), if it looks like a path
	/// </summary>
	private static String? PathAt(TextDocument document, Int32 offset)
	{
		static Boolean IsPathChar(Char c) => Char.IsLetterOrDigit(c) || c is '/' or '\\' or '.' or '_' or '-' or ':' or '$' or '|';

		var start = offset;
		var end = offset;
		while (start > 0 && IsPathChar(document.GetCharAt(start - 1))) start--;
		while (end < document.TextLength && IsPathChar(document.GetCharAt(end))) end++;
		if (end - start < 3) return null;

		var text = document.GetText(start, end - start);
		var bar = text.IndexOf('|'); // a palette entry: "…/palette.xml|entry"
		if (bar >= 0) text = text.Substring(0, bar);
		return text.Contains('/') || text.Contains('\\') || text.Contains('.') ? text.TrimEnd('.', ':') : null;
	}

	/// <summary>
	/// Saves the sounds of what plays, mixed as heard (in the direction it plays), as WAV
	/// </summary>
	private async Task SaveSoundtrackAsync()
	{
		if (this._preview is not { } preview || TopLevel.GetTopLevel(this) is not { } top) return;

		var reverse = preview.PlayReversed;
		var mix = await BackgroundWork.Shared.Run(() => preview.Soundtrack(reverse));
		if (mix == null)
		{
			MainWindow.Current?.Notify("There are no sounds to save for this animation", null, isError: true);
			return;
		}

		var name = Path.GetFileNameWithoutExtension(preview.Title) + "_" + (preview.SelectedClip?.Label.Split(" · ")[0] ?? "animation").Replace(' ', '_');
		var target = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
		{
			Title = "Save the animation's sound",
			SuggestedFileName = name + ".wav",
			DefaultExtension = "wav",
			FileTypeChoices = new[] { new FilePickerFileType("WAV audio") { Patterns = new[] { "*.wav" } } },
		});

		if (target?.TryGetLocalPath() is not { } path) return;

		try
		{
			await File.WriteAllBytesAsync(path, mix.ToWav());
			MainWindow.Current?.Notify($"Saved {Path.GetFileName(path)} ({mix.Duration.TotalSeconds:0.0} s)", path);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			MainWindow.Current?.Notify($"Could not save the sound: {ex.Message}", null, isError: true);
		}
	}

	/// <summary>
	/// Back to the model's starting view
	/// </summary>
	public void ResetCamera() => this.ModelPreview.ResetView();

	#region Composer

	/// <summary>
	/// Adds the clips chosen in the composer's list (in list order): one after another after the
	/// composition, or together at the playhead
	/// </summary>
	private void AddChosenClips(Boolean layer)
	{
		if (this._preview is not { } preview) return;

		var chosen = this.ComposerPalette.SelectedItems?.OfType<PreviewViewModel.PaletteItem>()
			.OrderBy(i => preview.PaletteItems.ToList().FindIndex(p => p.Choice == i.Choice))
			.Select(i => i.Choice).ToList() ?? new List<PreviewViewModel.ClipChoice>();
		if (chosen.Count == 0) return;

		if (layer) preview.LayerAtPlayhead(chosen);
		else preview.AddAfter(chosen);
	}

	private void UpdateComposerButtons()
	{
		var any = this.ComposerPalette.SelectedItems?.Count > 0;
		this.ComposerAdd.IsEnabled = any;
		this.ComposerLayer.IsEnabled = any;
	}

	private const Double DefaultComposerHeight = 230, MinComposerHeight = 150, DefaultComposerListWidth = 160;

	private static AppSettings? Settings => MainWindow.Current?.ViewModel?.Settings;

	/// <summary>
	/// The heading's row: its own height while collapsed; with the composer, the height last left
	/// (at most 60% of the model's area). Its clip list's width as last left.
	/// </summary>
	private void ApplyComposerLayout()
	{
		var row = this.ModelArea.RowDefinitions[2];
		var shown = this._preview?.ShowComposer == true;
		var max = Math.Max(MinComposerHeight, this.ModelArea.Bounds.Height * 0.6);

		if (!shown)
		{
			row.MinHeight = 0;
			row.MaxHeight = Double.PositiveInfinity;
			row.Height = GridLength.Auto;
		}
		else
		{
			row.MinHeight = MinComposerHeight;
			row.MaxHeight = max;
			if (!row.Height.IsAbsolute) row.Height = new GridLength(Math.Clamp(Settings?.ComposerHeight ?? DefaultComposerHeight, MinComposerHeight, max));
		}

		var list = this.ComposerColumns.ColumnDefinitions[0];
		list.MinWidth = 110;
		if (this._composerListApplied) return;
		this._composerListApplied = true;
		list.Width = new GridLength(Math.Max(110, Settings?.ComposerListWidth ?? DefaultComposerListWidth));
	}

	private Boolean _composerListApplied;

	private void SaveComposerLayout()
	{
		if (Settings is not { } settings) return;

		if (this._preview?.ShowComposer == true && this.ModelArea.RowDefinitions[2].ActualHeight is > 0 and var height) settings.ComposerHeight = height;
		settings.ComposerListWidth = this.ComposerColumns.ColumnDefinitions[0].ActualWidth;
		settings.Save();
	}

	#endregion

	/// <summary>
	/// Keys for what is shown: Space plays or pauses a sound; 1/2/3 set the 3D view mode, F or Home
	/// resets it, O turns auto-orbit on or off; images zoom with + and - (handled by the image)
	/// </summary>
	protected override void OnKeyDown(Avalonia.Input.KeyEventArgs e)
	{
		base.OnKeyDown(e);
		if (e.Handled || this._preview is not { } preview || e.Source is TextBox || e.Source is AvaloniaEdit.Editing.TextArea) return;
		if (e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Control) || e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Meta)) return;

		switch (preview.Kind)
		{
			case PreviewKind.Audio when e.Key == Avalonia.Input.Key.Space:
				preview.PlayPause();
				break;

			case PreviewKind.Model when e.Key == Avalonia.Input.Key.Space && preview.HasAnimation:
				preview.PlayPauseAnimation();
				break;

			// , and . step a frame back or forward
			// C shows or hides the composer
			case PreviewKind.Model when preview.HasClips && e.Key == Avalonia.Input.Key.C:
				preview.ShowComposer = !preview.ShowComposer;
				break;

			case PreviewKind.Model when preview.HasAnimation && e.Key is Avalonia.Input.Key.OemComma or Avalonia.Input.Key.OemPeriod:
				preview.StepAnimation(e.Key == Avalonia.Input.Key.OemComma ? -1 : 1);
				break;

			case PreviewKind.Model when e.Key is Avalonia.Input.Key.D1 or Avalonia.Input.Key.NumPad1:
				preview.ViewMode = unp4k.archive.Models.ModelViewMode.Textured;
				break;

			case PreviewKind.Model when e.Key is Avalonia.Input.Key.D2 or Avalonia.Input.Key.NumPad2:
				preview.ViewMode = unp4k.archive.Models.ModelViewMode.Solid;
				break;

			case PreviewKind.Model when e.Key is Avalonia.Input.Key.D3 or Avalonia.Input.Key.NumPad3:
				preview.ViewMode = unp4k.archive.Models.ModelViewMode.Wireframe;
				break;

			case PreviewKind.Model when e.Key is Avalonia.Input.Key.F or Avalonia.Input.Key.Home:
				this.ResetCamera();
				break;

			case PreviewKind.Model when e.Key == Avalonia.Input.Key.O:
				preview.ToggleAutoOrbit();
				break;

			default:
				return;
		}

		e.Handled = true;
	}

	/// <summary>
	/// Saves the image shown as PNG (decoded pixels with the channels shown, or a picture's own bytes)
	/// </summary>
	private async Task SaveImageAsync()
	{
		if (this._preview is not { } preview || TopLevel.GetTopLevel(this) is not { } top) return;

		var name = Path.GetFileNameWithoutExtension(preview.Title.Replace(".dds", String.Empty, StringComparison.OrdinalIgnoreCase));
		var pixels = preview.ImagePixels;
		var channel = preview.SelectedChannel;
		var channelPixels = pixels != null && channel != "RGBA" ? ChannelPixels(preview) : null;
		var picture = preview.PictureBytes;
		var shownBitmap = preview.Image;
		var keep = pixels == null && preview.PictureBytes != null && preview.PictureBytes.AsSpan().StartsWith(new Byte[] { 0x89, (Byte)'P', (Byte)'N', (Byte)'G' });
		var target = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
		{
			Title = "Save image",
			SuggestedFileName = name + (preview.SelectedChannel is "RGBA" or "RGB" ? String.Empty : "_" + preview.SelectedChannel) + ".png",
			DefaultExtension = "png",
			FileTypeChoices = new[] { new FilePickerFileType("PNG image") { Patterns = new[] { "*.png" } } },
		});

		if (target?.TryGetLocalPath() is not { } path) return;

		try
		{
			if (pixels != null)
			{
				var rgba = channelPixels ?? pixels.Rgba;
				await File.WriteAllBytesAsync(path, unp4k.archive.Models.PngWriter.Encode(rgba, pixels.Width, pixels.Height));
			}
			else if (keep)
			{
				await File.WriteAllBytesAsync(path, picture!);
			}
			else if (shownBitmap is { } bitmap)
			{
				bitmap.Save(path);
			}

			MainWindow.Current?.Notify($"Saved {Path.GetFileName(path)}", path);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			MainWindow.Current?.Notify($"Could not save the image: {ex.Message}", null, isError: true);
		}
	}

	private static Byte[] ChannelPixels(PreviewViewModel preview)
	{
		// The bitmap shown has the channel applied: read it back
		var bitmap = (WriteableBitmap)preview.Image!;
		using var buffer = bitmap.Lock();
		var width = bitmap.PixelSize.Width;
		var height = bitmap.PixelSize.Height;
		var rgba = new Byte[width * height * 4];
		for (var y = 0; y < height; y++) System.Runtime.InteropServices.Marshal.Copy(buffer.Address + y * buffer.RowBytes, rgba, y * width * 4, width * 4);
		return rgba;
	}

	/// <summary>
	/// Saves every sound in the soundbank to a folder: Ogg Vorbis when it is Wwise Vorbis (not
	/// re-encoded), WAV otherwise
	/// </summary>
	private async Task ExportSoundsAsync()
	{
		if (this._preview is not { } preview || TopLevel.GetTopLevel(this) is not { } top) return;

		var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = $"Export the sounds of {preview.Title} to…" });
		if (folders.FirstOrDefault()?.TryGetLocalPath() is not { } folder) return;

		var sounds = preview.BankSounds().ToList();
		if (MainWindow.Current?.ViewModel is not { } main) return;

		await main.RunExportAsync("Exporting sounds", async (token, progress) =>
		{
			var (written, failed) = await BackgroundWork.Shared.Run(() =>
			{
				var errors = new List<String>();
				var count = 0;
				for (var i = 0; i < sounds.Count; i++)
				{
					token.ThrowIfCancellationRequested();
					var (id, wem) = sounds[i];
					try
					{
						if (unp4k.archive.Audio.WwiseVorbis.IsWwiseVorbis(wem)) File.WriteAllBytes(Path.Combine(folder, $"{id}.ogg"), unp4k.archive.Audio.WwiseVorbis.ToOgg(wem));
						else File.WriteAllBytes(Path.Combine(folder, $"{id}.wav"), unp4k.archive.Audio.WwiseAudio.Decode(wem).ToWav());
						count++;
					}
					catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or IOException or UnauthorizedAccessException)
					{
						errors.Add($"{id}: {ex.Message}");
					}

					progress.Report((i + 1, sounds.Count));
				}

				return (count, errors);
			}, token);

			MainWindow.Current?.Notify($"Exported {written:N0} of {sounds.Count:N0} sounds to {folder}", folder, isError: failed.Count > 0, details: failed);
		});
	}

	private async Task CopyHexAsync()
	{
		if (this._preview?.Hex is not { } hex || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;

		var selected = this.HexList.SelectedItems?.OfType<String>().OrderBy(l => l).ToList();
		var lines = selected is { Count: > 0 } ? selected : hex.Take(4096).ToList();
		await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, String.Join("\n", lines));
		this._preview.Message = $"Copied {lines.Count:N0} line{(lines.Count == 1 ? "" : "s")}";
	}

	private void GoToOffset(String? text)
	{
		if (this._preview?.Hex is not { } hex || String.IsNullOrWhiteSpace(text)) return;

		text = text.Trim();
		var parsed = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
			? Int64.TryParse(text.AsSpan(2), System.Globalization.NumberStyles.HexNumber, null, out var value)
			: Int64.TryParse(text, out value);
		var size = (Int64)hex.Count * HexLines.BytesPerLine;
		if (!parsed || value < 0 || value >= size)
		{
			this._preview.Message = parsed ? $"Offset {value:N0} (0x{value:X}) is past the end (0x{size:X})" : $"Not an offset: {text} (decimal, or hex with 0x)";
			this.HexOffsetBox.Classes.Set("invalid", true);
			return;
		}

		this.HexOffsetBox.Classes.Set("invalid", false);
		this._preview.Message = $"Offset {value:N0} = 0x{value:X}";
		var line = (Int32)(value / HexLines.BytesPerLine);
		this.HexList.SelectedIndex = line;
		this.HexList.ScrollIntoView(line);
	}

	/// <summary>
	/// Saves the sound as WAV (decoded) or Ogg Vorbis (rebuilt from the Wwise file, not re-encoded)
	/// </summary>
	private async Task SaveAudioAsync(Boolean ogg)
	{
		if (this._preview is not { AudioClip: { } clip, AudioSource: { } source } preview || TopLevel.GetTopLevel(this) is not { } top) return;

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

		try
		{
			var bytes = ogg ? (source.AsSpan().StartsWith("OggS"u8) ? source : unp4k.archive.Audio.WwiseVorbis.ToOgg(source)) : clip.ToWav();
			await File.WriteAllBytesAsync(path, bytes);
			MainWindow.Current?.Notify($"Saved {Path.GetFileName(path)}", path);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
		{
			MainWindow.Current?.Notify($"Could not save the sound: {ex.Message}", null, isError: true);
		}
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
		if (MainWindow.Current?.ViewModel is not { } main) return;

		await main.RunExportAsync("Exporting images", async (token, progress) =>
		{
			var (written, missing) = await BackgroundWork.Shared.Run(() =>
			{
				Int32 count = 0, notFound = 0, done = 0;
				foreach (var image in images)
				{
					token.ThrowIfCancellationRequested();
					progress.Report((++done, images.Count));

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
					catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or IOException or UnauthorizedAccessException)
					{
						notFound++;
					}
				}

				return (count, notFound);
			}, token);

			MainWindow.Current?.Notify($"Exported {PreviewViewModel.Count(written, "image")} to {folder}{(missing > 0 ? $"; {missing} not available" : String.Empty)}", folder, isError: missing > 0 && written == 0);
		});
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
