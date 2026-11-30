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
	private VfsNode? _node;

	/// <summary>
	/// A warning shown above the preview: a file cut short, or a renderer fallback
	/// </summary>
	[ObservableProperty] private String? _banner;

	/// <summary>
	/// Shows the file's bytes, when its preview failed or is not what is wanted
	/// </summary>
	[CommunityToolkit.Mvvm.Input.RelayCommand]
	public async Task ShowAsHexAsync()
	{
		if (this._node is not VfsFile file) return;

		this._cancellation?.Cancel();
		var token = (this._cancellation = new CancellationTokenSource()).Token;

		try
		{
			var bytes = await BackgroundWork.Shared.Run(() => file.ReadAllBytes(MaxHexBytes), token);
			if (token.IsCancellationRequested || this._node != file) return;

			this.Reset(PreviewKind.Hex, file.Size > MaxHexBytes ? $"Raw bytes: showing the first {ItemViewModel.FormatSize(MaxHexBytes)}" : "Raw bytes");
			this.Hex = new HexLines(bytes);
			this.IsForcedHex = true;
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex) when (ex is IOException or InvalidDataException)
		{
			this.Message = $"Could not read the file: {ex.Message}";
		}
	}

	/// <summary>
	/// The bytes are shown because they were asked for (View > Show as Hex), not because the file
	/// has no other preview: offer the way back
	/// </summary>
	[ObservableProperty] private Boolean _isForcedHex;

	/// <summary>
	/// The preview again, after Show as Hex
	/// </summary>
	[CommunityToolkit.Mvvm.Input.RelayCommand]
	private Task ShowPreviewAgain() => this._node is { } node ? this.ShowAsync(node, force: true) : Task.CompletedTask;

	/// <summary>
	/// Hex, or back to the preview (View > Show as Hex)
	/// </summary>
	[CommunityToolkit.Mvvm.Input.RelayCommand]
	private Task ToggleHex() => this.IsForcedHex ? this.ShowPreviewAgain() : this.ShowAsHexAsync();

	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(IsModel), nameof(IsLoading), nameof(IsEmpty), nameof(IsError))]
	private PreviewKind _kind;

	public Boolean IsLoading => this.Kind == PreviewKind.Loading;
	public Boolean IsEmpty => this.Kind == PreviewKind.None;
	public Boolean IsError => this.Kind == PreviewKind.Error;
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
	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(HasLights))]
	private unp4k.archive.Models.LoadedModel? _model;

	/// <summary>
	/// The model has interior lights to show (it was loaded with its interior)
	/// </summary>
	public Boolean HasLights => this.Model?.Lights.Count > 0;

	/// <summary>
	/// Light the model with its interior lights (the Lights toggle beside Interior): the rest of the
	/// view dims so they show
	/// </summary>
	[ObservableProperty] private Boolean _showLights = true;

	[CommunityToolkit.Mvvm.Input.RelayCommand]
	private void ToggleShowLights() => this.ShowLights = !this.ShowLights;

	partial void OnShowLightsChanged(Boolean value) => this.SaveSettings();

	/// <summary>
	/// How bright the interior lights are drawn (the slider beside Lights): 1 as authored, from a
	/// quarter to four times
	/// </summary>
	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(LightBrightnessText))]
	private Double _lightBrightness = 1;

	public String LightBrightnessText => $"×{this.LightBrightness:0.##}";

	partial void OnLightBrightnessChanged(Double value) => this.SaveSettings();

	[CommunityToolkit.Mvvm.Input.RelayCommand]
	private void ResetLightBrightness() => this.LightBrightness = 1;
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

	/// <summary>
	/// Auto-Orbit chosen (menu, toolbar, O): remembered. Handling the view stops the turning for
	/// that model only.
	/// </summary>
	[CommunityToolkit.Mvvm.Input.RelayCommand]
	public void ToggleAutoOrbit()
	{
		this.AutoOrbit = !this.AutoOrbit;
		this.PrefersAutoOrbit = this.AutoOrbit;
		if (this._settings is { } settings) { settings.AutoOrbit = this.AutoOrbit; settings.Save(); }
	}

	/// <summary>
	/// The Auto-Orbit preference (View menu), apart from whether the model shown is turning now
	/// </summary>
	[ObservableProperty] private Boolean _prefersAutoOrbit;

	/// <summary>
	/// The View menu's Auto-Orbit: the preference, applied to the model shown
	/// </summary>
	[CommunityToolkit.Mvvm.Input.RelayCommand]
	private void TogglePrefersAutoOrbit()
	{
		this.PrefersAutoOrbit = !this.PrefersAutoOrbit;
		this.AutoOrbit = this.PrefersAutoOrbit;
		if (this._settings is { } settings) { settings.AutoOrbit = this.PrefersAutoOrbit; settings.Save(); }
	}

	/// <summary>
	/// Keep the preview's floating window above other windows (View > Preview Always on Top)
	/// </summary>
	[ObservableProperty] private Boolean _alwaysOnTop;

	[CommunityToolkit.Mvvm.Input.RelayCommand]
	private void ToggleAlwaysOnTop() => this.AlwaysOnTop = !this.AlwaysOnTop;

	/// <summary>
	/// Assemble ships and vehicles with their default loadout: thrusters, seats, weapons and the
	/// rest fitted at their hardpoints (View > Include Default Loadout)
	/// </summary>
	[ObservableProperty] private Boolean _includeLoadout;

	[CommunityToolkit.Mvvm.Input.RelayCommand]
	private void ToggleIncludeLoadout() => this.IncludeLoadout = !this.IncludeLoadout;

	/// <summary>
	/// Put ships' interiors in place: the object containers (rooms, hangars, bays) their record hangs
	/// from the model (View > Include Interiors). Large ships take a while and a lot of memory.
	/// </summary>
	[ObservableProperty] private Boolean _includeInteriors;

	[CommunityToolkit.Mvvm.Input.RelayCommand]
	private void ToggleIncludeInteriors() => this.IncludeInteriors = !this.IncludeInteriors;

	partial void OnIncludeInteriorsChanged(Boolean value)
	{
		this.SaveSettings();
		this.ApplyModelOptions();
	}

	/// <summary>
	/// Play a sound as soon as it is shown
	/// </summary>
	[ObservableProperty] private Boolean _autoPlayAudio;

	/// <summary>
	/// Start a sound again when it ends
	/// </summary>
	[ObservableProperty] private Boolean _loopAudio;

	/// <summary>
	/// Wrap long lines in text previews
	/// </summary>
	[ObservableProperty] private Boolean _wordWrap;

	[CommunityToolkit.Mvvm.Input.RelayCommand]
	private void ToggleWordWrap() => this.WordWrap = !this.WordWrap;

	[CommunityToolkit.Mvvm.Input.RelayCommand]
	private void ToggleAutoPlayAudio() => this.AutoPlayAudio = !this.AutoPlayAudio;

	[CommunityToolkit.Mvvm.Input.RelayCommand]
	private void ToggleLoopAudio() => this.LoopAudio = !this.LoopAudio;

	private AppSettings? _settings;

	public void UseSettings(AppSettings settings)
	{
		this._settings = null;
		if (Enum.TryParse<unp4k.archive.Models.ModelViewMode>(settings.ViewMode, out var mode)) this.ViewMode = mode;
		this.UseGpu = settings.PreferGpu;
		this.AutoOrbit = settings.AutoOrbit;
		this.PrefersAutoOrbit = settings.AutoOrbit;
		this.IncludeLoadout = settings.IncludeLoadout;
		this.IncludeInteriors = settings.IncludeInteriors;
		this.ShowLights = settings.ShowLights;
		this.LightBrightness = settings.LightBrightness is >= 0.25 and <= 4 ? settings.LightBrightness : 1;
		this.ExportAnimations = settings.ExportAnimations;
		this.AutoPlayAudio = settings.AutoPlayAudio;
		this.LoopAudio = settings.LoopAudio;
		this.WordWrap = settings.WordWrap;
		this.LockRoot = settings.AnimationInPlace;
		this.AnimationSound = settings.AnimationSound;
		this.AnimationSpeed = Speeds.Contains(settings.AnimationSpeed) ? settings.AnimationSpeed : 1.0;
		this._settings = settings;
	}

	private void SaveSettings()
	{
		if (this._settings is not { } settings) return;

		settings.ViewMode = this.ViewMode.ToString();
		settings.PreferGpu = this.UseGpu;
		settings.IncludeLoadout = this.IncludeLoadout;
		settings.IncludeInteriors = this.IncludeInteriors;
		settings.ShowLights = this.ShowLights;
		settings.LightBrightness = this.LightBrightness;
		settings.ExportAnimations = this.ExportAnimations;
		settings.AutoPlayAudio = this.AutoPlayAudio;
		settings.LoopAudio = this.LoopAudio;
		settings.WordWrap = this.WordWrap;
		settings.Save();
	}

	partial void OnViewModeChanged(unp4k.archive.Models.ModelViewMode value) => this.SaveSettings();
	partial void OnUseGpuChanged(Boolean value) => this.SaveSettings();
	partial void OnAutoPlayAudioChanged(Boolean value) => this.SaveSettings();
	partial void OnLoopAudioChanged(Boolean value) => this.SaveSettings();
	partial void OnWordWrapChanged(Boolean value) => this.SaveSettings();

	partial void OnIncludeLoadoutChanged(Boolean value)
	{
		this.SaveSettings();
		if (this._settingLoadouts) return;

		// The toolbar's toggle: the first loadout (the ship's own), or none
		if (this.Loadouts.Count > 1)
		{
			this._settingLoadouts = true;
			this.SelectedLoadout = value ? this.Loadouts[1] : this.Loadouts[0];
			this._settingLoadouts = false;
		}

		this.ApplyModelOptions();
	}

	/// <summary>
	/// What a model can be fitted with (View > Include Default Loadout chooses the first): none,
	/// or each ship record using the model (the ship, and variants fitted out differently)
	/// </summary>
	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(HasLoadouts))]
	private IReadOnlyList<LoadoutOption> _loadouts = Array.Empty<LoadoutOption>();

	[ObservableProperty] private LoadoutOption? _selectedLoadout;

	public Boolean HasLoadouts => this.Loadouts.Count > 1;

	public sealed record LoadoutOption(String Label, unp4k.archive.Models.LoadoutChoice? Choice)
	{
		public override String ToString() => this.Label;
	}

	private Boolean _settingLoadouts;
	private CancellationTokenSource? _loadoutLookup;

	/// <summary>
	/// The paint a loadout comes with: the first paint of its record for a variant, the default for
	/// the ship's own record (the first listed)
	/// </summary>
	private unp4k.archive.Models.ModelVariant? PaintFor(unp4k.archive.Models.LoadoutChoice chosen)
	{
		if (this.Variants.Count == 0) return null;
		if (this.Loadouts.Count > 1 && this.Loadouts[1].Choice == chosen) return this.Variants[0];

		return this.Variants.FirstOrDefault(v => String.Equals(v.Entity, chosen.EntityPath, StringComparison.OrdinalIgnoreCase));
	}

	/// <summary>
	/// The record of the loadout chosen (null: the model's own record, or none)
	/// </summary>
	private String? LoadoutEntity => this.SelectedLoadout?.Choice?.EntityPath;

	/// <summary>
	/// Looks up the loadouts a model can be shown with, after it is shown (it reads game database records)
	/// </summary>
	private void FindLoadouts(VfsFile file)
	{
		this._loadoutLookup?.Cancel();
		var token = (this._loadoutLookup = new CancellationTokenSource()).Token;

		BackgroundWork.Shared.Run(() => unp4k.archive.Models.ModelLoader.FindLoadouts(file, token), token).ContinueWith(task =>
		{
			if (!task.IsCompletedSuccessfully || token.IsCancellationRequested || this._modelFile != file || task.Result.Count == 0) return;

			var options = new List<LoadoutOption> { new("None (the model only)", null) };
			options.AddRange(task.Result.Select(c => new LoadoutOption(c.ToString(), c)));

			this._settingLoadouts = true;
			this.Loadouts = options;
			this.SelectedLoadout = this.IncludeLoadout ? options[1] : options[0];
			this._settingLoadouts = false;
		}, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.FromCurrentSynchronizationContext());
	}

	partial void OnSelectedLoadoutChanged(LoadoutOption? value)
	{
		if (this._settingLoadouts || value == null) return;

		// Choosing one fits it (and remembers that loadouts are wanted); None shows the model alone
		this._settingLoadouts = true;
		this.IncludeLoadout = value.Choice != null;
		this._settingLoadouts = false;

		// Its own paint, as the game fits it: a variant's paint scheme (Procyon, Blacjac), or the
		// default for the ship's own record. Paint can still be changed after.
		if (value.Choice is { } chosen && this.PaintFor(chosen) is { } paint && paint != this.SelectedVariant)
		{
			this._settingVariants = true;
			this.SelectedVariant = paint;
			this._settingVariants = false;
		}

		this.ApplyModelOptions();
	}

	/// <summary>
	/// After Loadout or Interior changes: a shown model is loaded again; one still loading is
	/// started again with the new choice
	/// </summary>
	private void ApplyModelOptions()
	{
		if (this.Kind == PreviewKind.Model && this.Animation == null) this.ReloadModel();
		else if (this.Kind == PreviewKind.Loading && this._node is VfsFile file && unp4k.gui.ViewModels.MainWindowViewModel.IsModel(file)) _ = this.ShowAsync(file, force: true);
	}

	/// <summary>
	/// Loads the shown model again (another paint, or with or without its loadout)
	/// </summary>
	private void ReloadModel() => this.OnSelectedVariantChanged(this.SelectedVariant);

	public Boolean IsModel => this.Kind == PreviewKind.Model;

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
		this._node = null;
		this._cancellation?.Cancel();
		this.Reset(PreviewKind.None);
		this.Title = this.Subtitle = String.Empty;
	}

	public async Task ShowAsync(VfsNode? node, Boolean force = false)
	{
		// Already shown (or loading): a list re-sorted or filtered selects it again
		if (!force && node != null && node == this._node && this.Kind is not (PreviewKind.Error or PreviewKind.None)) return;

		this._cancellation?.Cancel();
		var cancellation = this._cancellation = new CancellationTokenSource();
		var token = cancellation.Token;

		if (node == null)
		{
			this.Clear();
			return;
		}

		this._node = node;
		this.Title = node.Name;
		this.Subtitle = Describe(node);

		// Show "Loading" only if the preview takes a moment, to avoid flicker
		var loading = Task.Delay(150, token).ContinueWith(t =>
		{
			if (!t.IsCanceled) Dispatcher.UIThread.Post(() => { if (!token.IsCancellationRequested) this.Reset(PreviewKind.Loading, "Loading…"); });
		}, TaskScheduler.Default);

		try
		{
			var (loadout, interiors) = (this.IncludeLoadout, this.IncludeInteriors);
			var result = await BackgroundWork.Shared.Run(() => Load(node, token, loadout, interiors), token);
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

	private sealed record Result(PreviewKind Kind, String Message = "", String? Text = null, Boolean IsXml = false, DdsImage? Image = null, Byte[]? Bytes = null, unp4k.archive.Models.LoadedModel? Model = null, IReadOnlyList<(unp4k.archive.Models.ModelMaterial Material, UInt32[] Ball)>? Materials = null, VfsFile? File = null, LoadedAudio? Audio = null, FlashFile? Flash = null, Byte[]? Picture = null, Boolean IsJson = false, unp4k.archive.Models.LoadedAnimation? Animation = null);

	/// <summary>
	/// A sound ready to play: the decoded clip, the .wem it came from (for saving as Ogg), and for a
	/// soundbank, the media inside it
	/// </summary>
	public sealed record LoadedAudio(unp4k.archive.Audio.AudioClip? Clip, Byte[]? Source, String Description, Byte[]? Bank, IReadOnlyList<BankMediaItem> Media);

	public sealed record BankMediaItem(unp4k.archive.Audio.WwiseAudio.BankMedia Media)
	{
		public Int32 Number { get; init; }
		public Int32 Count { get; init; }

		public override String ToString() => $"{this.Number} of {this.Count}: {this.Media.Id}.wem · {ItemViewModel.FormatSize(this.Media.Size)}";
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
		BackgroundWork.Shared.Run(() => DecodeFlashImage(source, value)).ContinueWith(task =>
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

	#region Animation

	/// <summary>
	/// The animation shown (its clips, skeleton and the character it plays on)
	/// </summary>
	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(IsAnimationFile))]
	private unp4k.archive.Models.LoadedAnimation? _animation;

	/// <summary>
	/// The file shown is an animation (.caf/.dba), not a model with moving parts
	/// </summary>
	public Boolean IsAnimationFile => this.Animation != null;

	/// <summary>
	/// There is something to play: an animation file's clips, or a ship's moving parts
	/// </summary>
	public Boolean HasAnimation => this.Clips.Count > 0;

	/// <summary>
	/// A model's moving parts (gear, canopy, doors), found after it is shown
	/// </summary>
	private unp4k.archive.Models.ShipAnimator? _shipAnimator;
	private CancellationTokenSource? _shipAnimationLookup;

	[ObservableProperty] private IReadOnlyList<ClipChoice> _clips = Array.Empty<ClipChoice>();

	/// <summary>
	/// The clip that plays (when not composing; clips play together in the composer)
	/// </summary>
	[ObservableProperty] private ClipChoice? _selectedClip;

	/// <summary>
	/// Time on the timeline in seconds, from 0 to <see cref="AnimationEnd"/> (the longest clip playing)
	/// </summary>
	[ObservableProperty] private Double _animationFrame;
	[ObservableProperty] private Double _animationStart;
	[ObservableProperty] private Double _animationEnd = 1;
	[ObservableProperty] private Boolean _isAnimating;
	[ObservableProperty] private String _animationTime = String.Empty;

	/// <summary>
	/// Keep the character in place: the clip's movement across the floor is taken out
	/// </summary>
	[ObservableProperty] private Boolean _lockRoot = true;

	public static IReadOnlyList<Double> Speeds { get; } = new[] { 0.1, 0.25, 0.5, 1.0, 1.5, 2.0, 4.0 };
	[ObservableProperty] private Double _animationSpeed = 1.0;

	/// <summary>
	/// What happens at the end: start again, stop (holding the last frame), or turn round
	/// </summary>
	public enum PlayMode { Loop, Once, Bounce }

	public static IReadOnlyList<PlayMode> PlayModes { get; } = new[] { PlayMode.Loop, PlayMode.Once, PlayMode.Bounce };
	[ObservableProperty] private PlayMode _animationMode = PlayMode.Loop;

	/// <summary>
	/// Play backwards (from the end); reverse sound cues play instead of forward ones
	/// </summary>
	[ObservableProperty] private Boolean _playReversed;

	/// <summary>
	/// Play the clips' sounds (their audio events), in step with the animation
	/// </summary>
	[ObservableProperty] private Boolean _animationSound = true;

	/// <summary>
	/// The sound cues of what plays, for the timeline: where they are (0 to 1) and what they play
	/// </summary>
	[ObservableProperty] private IReadOnlyList<CueMarker> _cueMarkers = Array.Empty<CueMarker>();
	[ObservableProperty] private String _soundStatus = String.Empty;

	public sealed record CueMarker(Double Position, String Label);

	public Boolean HasClips => this.Clips.Count > 1;

	/// <summary>
	/// Something to play: a clip of an animation file (on the model its skeleton belongs to), or a
	/// named action of a model's moving parts, <paramref name="Seconds"/> long
	/// </summary>
	public sealed record ClipChoice(String Label, Double Seconds, unp4k.archive.Models.IvoAnimation? Clip, String? Action, String? ClipPath, Func<unp4k.archive.Models.LoadedModel?> Model, Boolean IsCharacter)
	{
		/// <summary>
		/// A Mannequin fragment ("Canopy · Open"): its animations (some backwards) and sounds
		/// </summary>
		public unp4k.archive.Models.ShipFragment? Fragment { get; init; }

		/// <summary>
		/// The fragment that undoes this one (Close for Open), if there is one
		/// </summary>
		public ClipChoice? Opposite { get; set; }

		public override String ToString() => this.Label;
	}

	/// <summary>
	/// A clip placed on the timeline: when it starts, which way it plays, and its lane (composer row)
	/// </summary>
	public sealed partial class Placement : ObservableObject
	{
		public Placement(ClipChoice choice, Double start = 0, Boolean reversed = false, Int32 lane = 0)
		{
			this.Choice = choice;
			this._start = start;
			this._reversed = reversed;
			this._lane = lane;
		}

		public ClipChoice Choice { get; }
		[ObservableProperty] private Double _start;
		[ObservableProperty] private Boolean _reversed;
		[ObservableProperty] private Int32 _lane;

		public Double End => this.Start + this.Choice.Seconds;

		/// <summary>
		/// Seconds into the clip at a time on the timeline (clamped: before its start, its first frame;
		/// after its end, its last), in the direction it plays
		/// </summary>
		public Double Local(Double time)
		{
			var into = Math.Clamp(time - this.Start, 0, this.Choice.Seconds);
			return this.Reversed ? this.Choice.Seconds - into : into;
		}

		public override String ToString() => $"{this.Choice.Label}{(this.Reversed ? " (backwards)" : String.Empty)} at {this.Start:0.00} s";
	}

	/// <summary>
	/// The composer: clips placed on lanes, played together
	/// </summary>
	public System.Collections.ObjectModel.ObservableCollection<Placement> Composition { get; } = new();

	[ObservableProperty] private Boolean _isComposing;

	/// <summary>
	/// Play a fragment's opposite (Close after Open) where the timeline turns round or plays
	/// backwards, as the game does, rather than the same clip backwards
	/// </summary>
	[ObservableProperty] private Boolean _useOpposites = true;

	/// <summary>
	/// Whether the composer panel shows. Opening it plays the composition; closing it only hides it
	/// (the composition goes on playing, and is kept) until another clip is chosen.
	/// </summary>
	[ObservableProperty] private Boolean _showComposer;

	/// <summary>
	/// Opposites only matter for a single clip (a composition says what plays)
	/// </summary>
	public String OppositesHeader => this.IsComposing ? "Play Opposites (single clips only)" : "Play Opposites";

	/// <summary>
	/// The sound button shows its status while sounds are being found; otherwise in its tooltip
	/// </summary>
	public Boolean IsFindingSounds => this.SoundStatus.EndsWith('…');

	public String SoundTip => (this.AnimationSound ? "Sound on: the clips' sounds play with them (click to mute)" : "Sound off: click to hear the clips' sounds")
		+ (this.SoundStatus.Length > 0 ? $" · {this.SoundStatus}" : String.Empty)
		+ (this.AnimationSound && Math.Abs(this.AnimationSpeed - 1) > 1e-6 ? " · sounds play at 1× speed only" : String.Empty);

	partial void OnSoundStatusChanged(String value)
	{
		this.OnPropertyChanged(nameof(this.IsFindingSounds));
		this.OnPropertyChanged(nameof(this.SoundTip));
	}

	/// <summary>
	/// glTF exports rig the model and put in its animations (the export menu's toggle)
	/// </summary>
	[ObservableProperty] private Boolean _exportAnimations = true;

	partial void OnExportAnimationsChanged(Boolean value) => this.SaveSettings();

	/// <summary>
	/// The composition can be exported: a ship's (or a model's own) actions arranged on the timeline
	/// </summary>
	public Boolean CanExportComposition => this.IsComposing && this.Composition.Count > 0 && this._shipAnimator != null && this.ModelFile != null && this.Composition.All(p => p.Choice.Clip == null);

	/// <summary>
	/// The composition as one animation to export: what plays at each moment (the clip playing now
	/// over those held, as the preview has it) and its sounds
	/// </summary>
	public IReadOnlyList<unp4k.archive.Models.ExportAnimation>? CompositionForExport()
	{
		if (!this.CanExportComposition || this._shipAnimator is not { } animator) return null;

		var placements = this.Composition.ToList();
		var length = (Single)placements.Max(p => p.End);

		IReadOnlyList<unp4k.archive.Models.ShipMotion> At(Single time)
		{
			var motions = new List<unp4k.archive.Models.ShipMotion>();
			foreach (var placement in Prioritised(placements, time))
			{
				var local = (Single)placement.Local(time);
				if (placement.Choice.Fragment is { } fragment) motions.AddRange(animator.Motions(fragment, local));
				else if (placement.Choice.Action is { } action) motions.Add(new unp4k.archive.Models.ShipMotion(action, local));
			}

			return motions;
		}

		var (clips, triggers) = this.SoundClips(reverse: false);
		return new[]
		{
			new unp4k.archive.Models.ExportAnimation("Composition", length, At) { SoundClips = clips, SoundTriggers = triggers },
		};
	}

	partial void OnShowComposerChanged(Boolean value)
	{
		if (value && !this.IsComposing) this.IsComposing = true;

		// Closed with nothing arranged: back to the clip chosen
		else if (!value && this.IsComposing && this.Composition.Count == 0 && !this._settingClips) this.IsComposing = false;
	}

	partial void OnIsComposingChanged(Boolean value)
	{
		// Starting to compose: what plays now is the first arrangement
		if (value && this.Composition.Count == 0) foreach (var placement in this.PlacementsNow()) this.Compose(placement.Choice, placement.Start, placement.Lane, placement.Reversed);
		if (!this._settingClips) this.OnPlayingChanged(pose: true);
		this.OnMenuChanged();
		this.OnPropertyChanged(nameof(this.OppositesHeader));
	}

	/// <summary>
	/// Adds a clip to the composition (at a time and lane)
	/// </summary>
	public Placement Compose(ClipChoice choice, Double start, Int32 lane, Boolean reversed = false)
	{
		var placement = new Placement(choice, Math.Max(0, start), reversed, Math.Max(0, lane));
		placement.PropertyChanged += (_, _) => this.OnCompositionChanged();
		this.Composition.Add(placement);
		this.OnCompositionChanged();
		return placement;
	}

	public void RemoveFromComposition(Placement placement)
	{
		this.Composition.Remove(placement);
		this.OnCompositionChanged();
	}

	/// <summary>
	/// Empties the timeline (undoable) and stops playing
	/// </summary>
	[CommunityToolkit.Mvvm.Input.RelayCommand]
	private void ClearComposition()
	{
		if (this.Composition.Count == 0) return;

		this.Snapshot();
		if (this.IsAnimating) this.PlayPauseAnimation();
		this.Composition.Clear();
		this.OnCompositionChanged();
		this.AnimationFrame = 0;
	}

	private void OnCompositionChanged()
	{
		if (this.IsComposing && !this._settingClips) this.OnPlayingChanged(pose: true, keepTime: true);
		this.OnMenuChanged();
	}

	/// <summary>
	/// Adds clips one after another on the first lane, from where the composition ends (Open, then
	/// Close: the usual arrangement)
	/// </summary>
	public void AddAfter(IReadOnlyList<ClipChoice> choices)
	{
		if (choices.Count == 0) return;

		this.Snapshot();
		var at = this.Composition.Count == 0 ? 0 : this.Composition.Max(p => p.End);
		foreach (var choice in choices)
		{
			this.Compose(choice, at, 0);
			at += choice.Seconds;
		}
	}

	/// <summary>
	/// Adds clips at the playhead, each on the first lane where nothing else plays then (so they
	/// play together)
	/// </summary>
	public void LayerAtPlayhead(IReadOnlyList<ClipChoice> choices)
	{
		if (choices.Count == 0) return;

		this.Snapshot();
		var at = this.AnimationFrame;
		foreach (var choice in choices)
		{
			var lane = 0;
			while (this.Composition.Any(p => p.Lane == lane && p.Start < at + choice.Seconds && at < p.End)) lane++;
			this.Compose(choice, at, lane);
		}
	}

	#region Undo

	private readonly List<IReadOnlyList<(ClipChoice Choice, Double Start, Boolean Reversed, Int32 Lane)>> _undo = new();
	private readonly List<IReadOnlyList<(ClipChoice Choice, Double Start, Boolean Reversed, Int32 Lane)>> _redo = new();
	private const Int32 UndoDepth = 20;

	private IReadOnlyList<(ClipChoice, Double, Boolean, Int32)> Arrangement() => this.Composition.Select(p => (p.Choice, p.Start, p.Reversed, p.Lane)).ToList();

	/// <summary>
	/// Remembers the composition before a change, for Undo
	/// </summary>
	public void Snapshot()
	{
		this._undo.Add(this.Arrangement());
		if (this._undo.Count > UndoDepth) this._undo.RemoveAt(0);
		this._redo.Clear();
	}

	[CommunityToolkit.Mvvm.Input.RelayCommand]
	public void UndoComposition() => this.Step(this._undo, this._redo);

	[CommunityToolkit.Mvvm.Input.RelayCommand]
	public void RedoComposition() => this.Step(this._redo, this._undo);

	private void Step(List<IReadOnlyList<(ClipChoice Choice, Double Start, Boolean Reversed, Int32 Lane)>> from, List<IReadOnlyList<(ClipChoice Choice, Double Start, Boolean Reversed, Int32 Lane)>> to)
	{
		if (from.Count == 0) return;

		to.Add(this.Arrangement());
		var arrangement = from[^1];
		from.RemoveAt(from.Count - 1);

		this._settingClips = true;
		this.Composition.Clear();
		foreach (var p in arrangement) this.Compose(p.Choice, p.Start, p.Lane, p.Reversed);
		this._settingClips = false;
		this.OnCompositionChanged();
	}

	#endregion

	#region The clip menu

	/// <summary>
	/// The composition, as an entry in the clip menu (above the clips) while it has clips
	/// </summary>
	public sealed class CompositionEntry(String label)
	{
		// Compared by reference: a list re-made for a changed composition must not find the old entry
		public String Label { get; } = label;
		public override String ToString() => this.Label;
	}

	private CompositionEntry? _compositionEntry;
	private Boolean _menuChanging;

	/// <summary>
	/// "Composition (3 clips)", or "(empty)"
	/// </summary>
	public String CompositionSummary => this.Composition.Count == 0 ? "Composition (empty)" : $"Composition ({Count(this.Composition.Count, "clip")})";

	/// <summary>
	/// What the clip menu lists: the composition (if there is one), then every clip
	/// </summary>
	/// <remarks>One list, changed in place: a menu given a new list keeps (and writes back) what it
	/// had chosen rather than taking the new choice</remarks>
	public System.Collections.ObjectModel.ObservableCollection<Object> ClipMenu { get; } = new();

	private IReadOnlyList<ClipChoice>? _menuClips;

	/// <summary>
	/// What the clip menu shows chosen: the composition while it plays, else the clip. Choosing
	/// the composition plays it; choosing a clip plays that clip (the composition is kept).
	/// </summary>
	public Object? MenuSelection
	{
		get => this.IsComposing && this._compositionEntry != null ? this._compositionEntry : this.SelectedClip;
		set
		{
			// A menu given a new list re-asserts what it had chosen: not a choice
			if (this._menuChanging) return;

			if (value is CompositionEntry) this.IsComposing = true;
			else if (value is ClipChoice clip)
			{
				if (this.IsComposing && !this.ShowComposer) this.IsComposing = false;
				this.SelectedClip = clip;
			}
		}
	}

	/// <summary>
	/// The clip list in the composer: each clip with how many times it is on the timeline
	/// </summary>
	public sealed record PaletteItem(ClipChoice Choice, Int32 Count)
	{
		public String Uses => this.Count > 0 ? $"×{this.Count}" : String.Empty;
		public override String ToString() => this.Choice.Label;
	}

	public IReadOnlyList<PaletteItem> PaletteItems => this.Clips.Select(c => new PaletteItem(c, this.Composition.Count(p => p.Choice == c))).ToList();

	private void OnMenuChanged()
	{
		var summary = this.CompositionSummary;
		this.OnPropertyChanged(nameof(this.CompositionSummary));

		this._menuChanging = true;
		try
		{
			// The clips, when they change
			if (!ReferenceEquals(this._menuClips, this.Clips))
			{
				this._menuClips = this.Clips;
				this.ClipMenu.Clear();
				this._compositionEntry = null;
				foreach (var clip in this.Clips) this.ClipMenu.Add(clip);
			}

			// The composition's entry at the top, while it has clips (made again when its label changes)
			if (this.Composition.Count == 0)
			{
				if (this._compositionEntry != null) this.ClipMenu.Remove(this._compositionEntry);
				this._compositionEntry = null;
			}
			else if (this._compositionEntry?.Label != summary)
			{
				var entry = new CompositionEntry(summary);
				if (this._compositionEntry != null) this.ClipMenu[0] = entry;
				else this.ClipMenu.Insert(0, entry);
				this._compositionEntry = entry;
			}
		}
		finally
		{
			this._menuChanging = false;
		}

		this.OnPropertyChanged(nameof(this.MenuSelection));
		this.OnPropertyChanged(nameof(this.PaletteItems));
		this.OnPropertyChanged(nameof(this.CanExportComposition));
	}

	#endregion

	/// <summary>
	/// What plays: the composition, or the main clip with the tracks ticked to play with it, all from
	/// the start
	/// </summary>
	private IReadOnlyList<Placement> Playing() => this.IsComposing ? this.Composition.ToList() : this.PlacementsNow();

	private IReadOnlyList<Placement> PlacementsNow() => this.SelectedClip is { } main ? new[] { new Placement(main) } : Array.Empty<Placement>();

	/// <summary>
	/// The clip choices for an animation file: each plays on the model its skeleton belongs to
	/// </summary>
	private IReadOnlyList<ClipChoice> FileClips(unp4k.archive.Models.LoadedAnimation animation, VfsFile file) => animation.Clips.Select((clip, i) =>
	{
		unp4k.archive.Models.LoadedModel? ModelFor() => animation.ModelFor?.Invoke(clip) ?? animation.Model;
		var name = clip.Name is { } path ? Path.GetFileNameWithoutExtension(path) : $"Clip {i + 1}";
		var clipPath = clip.Name ?? file.RelativePath;
		return new ClipChoice($"{name} · {clip.Duration:0.0} s", Math.Max(1.0 / 30, clip.Duration), clip, null, clipPath, ModelFor, true);
	}).ToList();

	/// <summary>
	/// The clip choices for a model's moving parts: each action plays on every part that has it
	/// </summary>
	private static IReadOnlyList<ClipChoice> ShipClips(unp4k.archive.Models.ShipAnimator animator, unp4k.archive.Models.LoadedModel model)
	{
		// The game's actions first (fragments: with their sounds, opposites, clips played backwards),
		// then every animation on its own
		var fragments = animator.Fragments.Select(f =>
		{
			var seconds = animator.Duration(f);
			return new ClipChoice($"{f.Label} · {seconds:0.0} s", Math.Max(1.0 / 30, seconds), null, null, null, () => model, false) { Fragment = f };
		}).ToList();

		foreach (var choice in fragments)
		{
			var opposite = choice.Fragment!.Fragment.Opposite(animator.Fragments.Where(f => f.Member == choice.Fragment.Member).Select(f => f.Fragment));
			choice.Opposite = opposite == null ? null : fragments.FirstOrDefault(c => c.Fragment!.Fragment == opposite && c.Fragment.Member == choice.Fragment.Member);
		}

		var actions = animator.Actions.Select(action =>
		{
			var parts = animator.PartsIn(action);
			var seconds = animator.Duration(action);
			return new ClipChoice($"Clip: {action.Replace('_', ' ')} · {parts} part{(parts == 1 ? "" : "s")} · {seconds:0.0} s", Math.Max(1.0 / 30, seconds), null, action, null, () => model, false);
		});

		return fragments.Concat(actions).ToList();
	}

	/// <summary>
	/// Looks for the shown model's moving parts (its own and its fitted items'), off the UI thread
	/// </summary>
	private void FindShipAnimations(VfsFile file, unp4k.archive.Models.LoadedModel model)
	{
		this._shipAnimationLookup?.Cancel();
		var token = (this._shipAnimationLookup = new CancellationTokenSource()).Token;

		BackgroundWork.Shared.Run(() => unp4k.archive.Models.ModelLoader.FindShipAnimations(model, file, token), token).ContinueWith(task =>
		{
			if (!task.IsCompletedSuccessfully || token.IsCancellationRequested || this.Model != model || task.Result is not { } animator) return;

			// The same ship again (another paint or loadout): what was set up carries over
			var same = this._animationSource == file;

			this._shipAnimator = animator;
			this._animationSource = file;
			this.SetClips(ShipClips(animator, model), c => c.Fragment?.Fragment is { Scope: var scope, FragTags: var tags } && scope.Contains("Landing", StringComparison.OrdinalIgnoreCase) && tags.Equals("Retract", StringComparison.OrdinalIgnoreCase),
				c => c.Label.StartsWith("Clip: landing gear retract", StringComparison.OrdinalIgnoreCase), keep: same);

			// A ship's action plays once and holds (gear stays up)
			if (!same) this.AnimationMode = PlayMode.Once;
		}, TaskScheduler.FromCurrentSynchronizationContext());
	}

	private Boolean _settingClips;

	/// <summary>
	/// The clip chosen before a reload (another paint or loadout) emptied the list
	/// </summary>
	private ClipChoice? _selectedBeforeReload;

	/// <summary>
	/// The file whose archive the sounds come from
	/// </summary>
	private VfsFile? _animationSource;

	/// <summary>
	/// Sets the clips that can play. With <paramref name="keep"/> (the same model reloaded with
	/// another paint or loadout) the composition, the clip shown and the time stay,
	/// each moved to its clip in the new list; any the new list lacks (an item no longer fitted) go.
	/// </summary>
	private void SetClips(IReadOnlyList<ClipChoice> clips, Func<ClipChoice, Boolean>? first = null, Func<ClipChoice, Boolean>? second = null, Boolean keep = false)
	{
		var byKey = new Dictionary<String, ClipChoice>();
		foreach (var clip in clips) byKey.TryAdd(Key(clip), clip);
		ClipChoice? Match(ClipChoice? old) => old != null && byKey.TryGetValue(Key(old), out var found) ? found : null;

		var composition = keep ? this.Composition.Select(p => (Choice: Match(p.Choice), p.Start, p.Reversed, p.Lane)).Where(p => p.Choice != null).ToList() : null;
		var composing = keep && this.IsComposing;
		var showing = keep && this.ShowComposer;
		var selected = keep ? Match(this.SelectedClip ?? this._selectedBeforeReload) : null;
		this._selectedBeforeReload = null;
		var time = this.AnimationFrame;

		// Undo steps name the clips of the model before (a reload makes new ones)
		this._undo.Clear();
		this._redo.Clear();

		this._settingClips = true;
		this.Clips = clips;
		this.Composition.Clear();
		this.IsComposing = false;
		this.SelectedClip = selected ?? (first != null ? clips.FirstOrDefault(first) : null) ?? (second != null ? clips.FirstOrDefault(second) : null) ?? clips.FirstOrDefault();

		if (keep)
		{
			foreach (var p in composition!) this.Compose(p.Choice!, p.Start, p.Lane, p.Reversed);
			this.IsComposing = composing;
		}

		this.ShowComposer = showing;

		this._settingClips = false;
		this.OnMenuChanged();
		this.OnPlayingChanged(pose: keep, keepTime: keep);
		if (keep) this.AnimationFrame = Math.Min(time, this.AnimationEnd);

		// What a clip is, across reloads: its fragment, action or clip file (not the model it plays on)
		static String Key(ClipChoice clip) => clip.Fragment is { } fragment ? $"fragment:{fragment.Label}" : clip.Action is { } action ? $"action:{action}" : $"clip:{clip.ClipPath}:{clip.Label}";
	}

	public Boolean IsCharacterClip => this.SelectedClip?.IsCharacter == true;

	private Avalonia.Threading.DispatcherTimer? _animationTimer;
	private System.Diagnostics.Stopwatch? _animationClock;
	private Double _lastTick;
	private Int32 _direction = 1;
	private Boolean _posing;
	private Double? _pendingTime;
	private Boolean _settingFrame;
	private Boolean _settingOpposite;

	/// <summary>
	/// The timeline's length in seconds (the composer draws to it)
	/// </summary>
	public Double AnimationLength => this.AnimationEnd;

	partial void OnClipsChanged(IReadOnlyList<ClipChoice> value)
	{
		this.OnMenuChanged();
		this.OnPropertyChanged(nameof(HasClips));
		this.OnPropertyChanged(nameof(HasAnimation));
	}

	private void ShowAnimation(unp4k.archive.Models.LoadedAnimation animation, VfsFile file)
	{
		this.Animation = animation;
		this._animationSource = file;
		this.SetClips(this.FileClips(animation, file));
		this.AnimationMode = PlayMode.Loop;
		this.PlayAnimation();
	}

	partial void OnSelectedClipChanged(ClipChoice? value)
	{
		this.OnPropertyChanged(nameof(IsCharacterClip));
		this.OnPropertyChanged(nameof(this.MenuSelection));
		if (value == null || this._settingClips) return;

		// Choosing a clip with the composer closed plays that clip (the composition is kept for later)
		if (this.IsComposing && !this.ShowComposer) { this.IsComposing = false; return; }

		this.OnPlayingChanged(pose: true);
	}

	/// <summary>
	/// What plays changed: the timeline takes the longest clip, the sounds are found again, and
	/// (unless a model's parts start as loaded) the start is shown
	/// </summary>
	private void OnPlayingChanged(Boolean pose, Boolean keepTime = false)
	{
		var playing = this.Playing();
		var length = playing.Count == 0 ? 1 : Math.Max(1.0 / 30, playing.Max(c => c.End));

		this._settingFrame = true;
		this.AnimationStart = 0;
		this.AnimationEnd = length;
		this.AnimationFrame = keepTime ? Math.Min(this.AnimationFrame, length) : this.PlayReversed ? length : 0;
		this._settingFrame = false;
		this.OnPropertyChanged(nameof(AnimationLength));
		this._direction = this.PlayReversed ? -1 : 1;
		this.UpdateAnimationTime(this.AnimationFrame);

		this._soundtracks.Clear();
		this.StopSound();
		this.FindSounds();
		if (this.IsAnimating) this.StartSound();
		if (pose) this.PoseAt(this.AnimationFrame);
	}

	partial void OnAnimationFrameChanged(Double value)
	{
		// Dragging the timeline shows that moment (and pauses)
		if (this._settingFrame) return;
		if (this.IsAnimating) this.PauseAnimation();
		this.PoseAt(value);
	}

	partial void OnLockRootChanged(Boolean value)
	{
		if (this._settings is { } settings) { settings.AnimationInPlace = value; settings.Save(); }
		this.PoseAt(this.AnimationFrame);
	}

	partial void OnAnimationSpeedChanged(Double value)
	{
		if (this._settings is { } settings) { settings.AnimationSpeed = value; settings.Save(); }
		this.OnPropertyChanged(nameof(this.SoundTip));

		// The sound is recorded at normal speed
		this.StopSound();
		if (this.IsAnimating) this.StartSound();
	}

	partial void OnPlayReversedChanged(Boolean value)
	{
		if (this._settingOpposite) return;
		this._direction = value ? -1 : 1;
		this.FindSounds();
		this.StopSound();
		if (this.IsAnimating) this.StartSound();
	}

	partial void OnAnimationSoundChanged(Boolean value)
	{
		if (this._settings is { } settings) { settings.AnimationSound = value; settings.Save(); }
		this.OnPropertyChanged(nameof(this.SoundTip));
		this.StopSound();
		if (value && this.IsAnimating) this.StartSound();
	}

	[CommunityToolkit.Mvvm.Input.RelayCommand]
	public void PlayPauseAnimation()
	{
		if (this.IsAnimating) this.PauseAnimation();
		else this.PlayAnimation();
	}

	/// <summary>
	/// To the start (or the end, playing backwards)
	/// </summary>
	[CommunityToolkit.Mvvm.Input.RelayCommand]
	private void RewindAnimation() => this.SeekAnimation(this.PlayReversed ? this.AnimationEnd : 0);

	/// <summary>
	/// One frame (a thirtieth of a second) back or forward
	/// </summary>
	public void StepAnimation(Int32 frames)
	{
		if (this.IsAnimating) this.PauseAnimation();
		this.SeekAnimation(Math.Clamp(this.AnimationFrame + frames / 30.0, 0, this.AnimationEnd));
	}

	private void SeekAnimation(Double time)
	{
		this._settingFrame = true;
		this.AnimationFrame = time;
		this._settingFrame = false;
		this.PoseAt(time);
		if (this.IsAnimating) { this.StopSound(); this.StartSound(); }
	}

	private void PlayAnimation()
	{
		if (this.SelectedClip == null) return;

		// Backwards, a fragment with an opposite plays that instead (Close rather than Open backwards)
		if (this.PlayReversed && this.UseOpposites && !this.IsComposing && this.SelectedClip.Opposite is { } opposite)
		{
			this._settingOpposite = true;
			this.PlayReversed = false;
			this.SelectedClip = opposite;
			this._settingOpposite = false;
		}

		// Played to the end (once): from the start again
		this._direction = this.PlayReversed ? -1 : 1;
		if (this._direction > 0 && this.AnimationFrame >= this.AnimationEnd - 1e-3) this.SeekAnimation(0);
		if (this._direction < 0 && this.AnimationFrame <= 1e-3) this.SeekAnimation(this.AnimationEnd);

		this._animationClock = System.Diagnostics.Stopwatch.StartNew();
		this._lastTick = 0;
		this.IsAnimating = true;
		this._animationTimer ??= new Avalonia.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(16), Avalonia.Threading.DispatcherPriority.Render, (_, _) => this.TickAnimation());
		this._animationTimer.Start();
		this.StartSound();
	}

	private void PauseAnimation()
	{
		this._animationTimer?.Stop();
		this.IsAnimating = false;
		this.StopSound();
	}

	private void StopAnimation()
	{
		this._animationTimer?.Stop();
		this.IsAnimating = false;
		this._pendingTime = null;
		this.StopSound();
	}

	private void AnimationFrameSilently(Double time)
	{
		this._settingFrame = true;
		this.AnimationFrame = time;
		this._settingFrame = false;
	}

	/// <summary>
	/// Moves the time on by the real time since the last tick (times speed, in the current
	/// direction), handling the ends: loop round, stop, or turn round
	/// </summary>
	private void TickAnimation()
	{
		if (this.SelectedClip == null || this._animationClock == null) return;

		var now = this._animationClock.Elapsed.TotalSeconds;
		var time = this.AnimationFrame + (now - this._lastTick) * this.AnimationSpeed * this._direction;
		this._lastTick = now;
		var end = this.AnimationEnd;

		if (time > end || time < 0)
		{
			switch (this.AnimationMode)
			{
				case PlayMode.Once:
					time = Math.Clamp(time, 0, end);
					this.AnimationFrameSilently(time);
					this.PoseAt(time);
					this.PauseAnimation();
					return;

				case PlayMode.Bounce when this.UseOpposites && !this.IsComposing && this.SelectedClip?.Opposite is { } opposite:
					// Turned round by the opposite fragment, as the game does (Open, then Close)
					this.StopSound();
					this.SelectedClip = opposite;
					this._direction = 1;
					this.AnimationFrameSilently(0);
					this._lastTick = now;
					this.PoseAt(0);
					this.StartSound();
					return;

				case PlayMode.Bounce:
					time = time > end ? end - (time - end) : -time;
					this._direction = -this._direction;
					break;

				default:
					time = this._direction > 0 ? time - end : end + time;
					break;
			}

			time = Math.Clamp(time, 0, end);

			// The sound starts again from the new place (turned round: the other direction's cues)
			this.StopSound();
			this.AnimationFrameSilently(time);
			this.StartSound();
		}

		this.AnimationFrameSilently(time);
		this.PoseAt(time);
	}

	/// <summary>
	/// Poses at a time, off the UI thread; while one pose is being made, the latest asked for waits
	/// (so a slow model drops frames rather than falling behind)
	/// </summary>
	private void PoseAt(Double time)
	{
		var playing = this.Playing();
		if (playing.Count == 0) return;

		this.UpdateAnimationTime(time);
		if (this._posing)
		{
			this._pendingTime = time;
			return;
		}

		this._posing = true;
		var lockRoot = this.LockRoot;
		var animator = this._shipAnimator;
		BackgroundWork.Shared.Run(() => Pose(playing, time, lockRoot, animator)).ContinueWith(task =>
		{
			this._posing = false;
			if (this.SelectedClip == null || !ReferenceEquals(this.Playing().FirstOrDefault()?.Choice, playing[0].Choice)) return;

			if (task.IsCompletedSuccessfully && task.Result is { Model: { } model, Positions: { } positions }) this.Model = model.WithPositions(positions);
			else if (task.IsFaulted) this.Message = $"Could not play this clip: {task.Exception?.GetBaseException().Message}";

			if (this._pendingTime is { } next)
			{
				this._pendingTime = null;
				this.PoseAt(next);
			}
		}, TaskScheduler.FromCurrentSynchronizationContext());
	}

	/// <summary>
	/// The vertices with the clips playing at a time (seconds; each clip holds its last frame once
	/// it has ended): a ship's actions together, or an animation file's clips layered on one model
	/// </summary>
	private static (unp4k.archive.Models.LoadedModel? Model, System.Numerics.Vector3[]? Positions) Pose(IReadOnlyList<Placement> playing, Double time, Boolean inPlace, unp4k.archive.Models.ShipAnimator? animator)
	{
		var main = playing[0].Choice;
		var model = main.Model();
		if (model == null) return (null, null);

		// Parts moved by several clips take the last layer's keys: the clip playing now goes last,
		// so a clip that has not started (holding its first frame) or has ended (its last) does
		// not hide one that is playing
		playing = Prioritised(playing, time);

		if (animator != null && main.Clip == null)
		{
			var motions = new List<unp4k.archive.Models.ShipMotion>();
			foreach (var placement in playing)
			{
				var local = (Single)placement.Local(time);
				if (placement.Choice.Fragment is { } fragment) motions.AddRange(animator.Motions(fragment, local));
				else if (placement.Choice.Action is { } action) motions.Add(new unp4k.archive.Models.ShipMotion(action, local));
			}

			return (model, animator.Apply(motions));
		}

		if (model.Rig is not { } rig) return (model, null);

		// Clips of another model (another landing gear leg) cannot layer on this one
		var layers = playing.Where(p => p.Choice.Clip != null && ReferenceEquals(p.Choice.Model(), model))
			.Select(p => (p.Choice.Clip!, p.Choice.Clip!.StartFrame + (Single)Math.Min(p.Local(time) * p.Choice.Clip.FramesPerSecond, p.Choice.Clip.EndFrame - p.Choice.Clip.StartFrame)))
			.ToList();
		var pose = unp4k.archive.Models.IvoAnimation.PoseLayers(rig.Skeleton, layers, rig.IsNodeRig);
		if (inPlace) KeepInPlace(rig.Skeleton, pose);
		return (model, rig.Apply(pose));
	}

	/// <summary>
	/// Placements in layer order at a time: those yet to start first (the soonest last), then those
	/// that have ended (the latest to end last), then those playing (the latest to start last)
	/// </summary>
	internal static IReadOnlyList<Placement> Prioritised(IReadOnlyList<Placement> playing, Double time) => playing
		.Select((p, i) => (p, i))
		.OrderBy(x => time < x.p.Start ? 0 : time >= x.p.End ? 1 : 2)
		.ThenBy(x => time < x.p.Start ? -x.p.Start : time >= x.p.End ? x.p.End : x.p.Start)
		.ThenBy(x => x.i)
		.Select(x => x.p)
		.ToList();

	/// <summary>
	/// Takes the clip's travel across the floor out of the pose: the hips stay over where they are
	/// in the bind pose (height and turning are kept)
	/// </summary>
	private static void KeepInPlace(unp4k.archive.Models.IvoSkeleton skeleton, System.Numerics.Matrix4x4[] pose)
	{
		var hips = -1;
		for (var i = 0; i < skeleton.Bones.Count; i++)
		{
			if (skeleton.Bones[i].Name.Equals("Hips", StringComparison.OrdinalIgnoreCase) || skeleton.Bones[i].Name.Equals("Bip01 Pelvis", StringComparison.OrdinalIgnoreCase)) { hips = i; break; }
		}

		if (hips < 0) hips = skeleton.Bones.Count > 1 ? 1 : 0;
		if (hips >= pose.Length) return;

		var drift = pose[hips].Translation - skeleton.Bones[hips].World.Translation;
		var shift = new System.Numerics.Vector3(drift.X, drift.Y, 0);
		for (var i = 0; i < pose.Length; i++) pose[i].Translation -= shift;
	}

	private void UpdateAnimationTime(Double time)
	{
		var frames = (Int32)Math.Round(time * 30);
		var total = (Int32)Math.Round(this.AnimationEnd * 30);
		this.AnimationTime = $"{time:0.00} s / {this.AnimationEnd:0.00} s · frame {frames} of {total}{(this._direction < 0 ? " · backwards" : String.Empty)}";
	}

	#region Sound

	/// <summary>
	/// Mixed sound for what plays, each way, made once
	/// </summary>
	private readonly Dictionary<Boolean, unp4k.archive.Audio.AudioClip?> _soundtracks = new();
	private Int32 _soundRequest;

	/// <summary>
	/// The clips playing, placed on the timeline, for their sound cues
	/// </summary>
	private (IReadOnlyList<unp4k.archive.Models.SoundtrackClip> Clips, IReadOnlyList<(Double Time, String Trigger)> Triggers) SoundClips(Boolean reverse)
	{
		var end = this.AnimationEnd;
		var clips = new List<unp4k.archive.Models.SoundtrackClip>();
		var triggers = new List<(Double, String)>();

		// A time on the timeline as heard: backwards, the end comes first
		Double At(Double time) => reverse ? end - time : time;

		foreach (var placement in this.Playing())
		{
			var choice = placement.Choice;
			var backwards = reverse != placement.Reversed;

			if (choice.Fragment is { } fragment && this._shipAnimator is { } shipAnimator)
			{
				// The fragment's own sounds (forwards only: the game plays the opposite fragment's for the way back)
				if (!backwards) foreach (var sound in fragment.Fragment.Sounds) triggers.Add((At(placement.Start + sound.Time), sound.Trigger));

				// And its animations' events, each the way it plays
				foreach (var animation in fragment.Fragment.Animations)
				{
					foreach (var (path, duration) in shipAnimator.ClipsOf(animation.Name))
					{
						var length = duration / Math.Max(0.01, Math.Abs(animation.Speed));
						var start = placement.Start + animation.Start;
						clips.Add(new unp4k.archive.Models.SoundtrackClip(path, reverse ? end - start - length : start, length, backwards != animation.Reversed));
					}
				}

				continue;
			}

			IEnumerable<(String Path, Double Duration)> parts = choice.Action != null && this._shipAnimator is { } animator
				? animator.ClipsOf(choice.Action).Select(c => (c.Path, (Double)c.Duration))
				: choice.ClipPath != null ? new[] { (choice.ClipPath, choice.Seconds) } : Array.Empty<(String, Double)>();

			foreach (var (path, duration) in parts) clips.Add(new unp4k.archive.Models.SoundtrackClip(path, reverse ? end - placement.Start - duration : placement.Start, duration, backwards));
		}

		return (clips, triggers);
	}

	/// <summary>
	/// Finds the cues of what plays (for the timeline's marks), off the UI thread
	/// </summary>
	private void FindSounds()
	{
		this.CueMarkers = Array.Empty<CueMarker>();
		if (this._animationSource is not { } file || this.Playing().Count == 0) return;

		var request = ++this._soundRequest;
		var reverse = this.PlayReversed;
		var (clips, triggers) = this.SoundClips(reverse);
		var end = Math.Max(1e-3, this.AnimationEnd);
		var root = unp4k.archive.Models.ModelLoader.TopRoot(file);
		this.SoundStatus = "Finding sounds…";

		BackgroundWork.Shared.Run(() => unp4k.archive.Models.Soundtrack.Cues(root, clips, triggers)).ContinueWith(task =>
		{
			if (request != this._soundRequest) return;

			if (!task.IsCompletedSuccessfully)
			{
				this.SoundStatus = "No sounds";
				return;
			}

			var cues = task.Result;
			this.CueMarkers = cues.Select(c => new CueMarker(Math.Clamp((reverse ? end - c.Time : c.Time) / end, 0, 1), $"{c.Time:0.00} s: {c.EventName}{(c.Media.Count == 0 ? " (not found)" : String.Empty)}")).ToList();
			var heard = cues.Count(c => c.Media.Count > 0);
			this.SoundStatus = cues.Count == 0 ? "No sounds" : $"{cues.Count} sound cue{(cues.Count == 1 ? "" : "s")}{(heard < cues.Count ? $" ({cues.Count - heard} not found)" : String.Empty)}";
		}, TaskScheduler.FromCurrentSynchronizationContext());
	}

	/// <summary>
	/// The mixed sound for what plays, one way (made on first use)
	/// </summary>
	public unp4k.archive.Audio.AudioClip? Soundtrack(Boolean reverse)
	{
		lock (this._soundtracks)
		{
			if (this._soundtracks.TryGetValue(reverse, out var made)) return made;
		}

		if (this._animationSource is not { } file) return null;

		var root = unp4k.archive.Models.ModelLoader.TopRoot(file);
		var (clips, triggers) = this.SoundClips(reverse);
		var cues = unp4k.archive.Models.Soundtrack.Cues(root, clips, triggers);
		var mix = cues.Count == 0 ? null : unp4k.archive.Models.Soundtrack.Mix(root, cues, this.AnimationEnd + 1);

		lock (this._soundtracks) this._soundtracks[reverse] = mix;
		return mix;
	}

	/// <summary>
	/// Plays the sound from where the animation is, in its direction (only at normal speed: the
	/// recordings are not stretched)
	/// </summary>
	private void StartSound()
	{
		if (!this.AnimationSound || Math.Abs(this.AnimationSpeed - 1) > 1e-6 || this._animationSource == null) return;

		var request = ++this._soundRequest;
		var reverse = this._direction < 0;
		var at = reverse ? this.AnimationEnd - this.AnimationFrame : this.AnimationFrame;
		var playing = this.Playing();

		BackgroundWork.Shared.Run(() =>
		{
			var mix = this.Soundtrack(reverse);
			if (mix == null || request != this._soundRequest) return;

			var from = (Int32)(Math.Max(0, at) * mix.SampleRate);
			if (from >= mix.Frames) return;
			unp4k.gui.Views.AudioPlayer.Play(mix.ToWav(from), mix.Duration - TimeSpan.FromSeconds(at), unp4k.gui.Views.AudioPlayer.NextGeneration());
		});
	}

	private void StopSound()
	{
		this._soundRequest++;
		if (this.HasAnimation) unp4k.gui.Views.AudioPlayer.Stop();
	}

	#endregion

	#endregion

	#region Images: channels, mip levels, saving

	/// <summary>
	/// Which channels an image shows: all, colour without alpha, or one channel as grey
	/// </summary>
	public static IReadOnlyList<String> ChannelChoices { get; } = new[] { "RGBA", "RGB", "R", "G", "B", "A" };

	[ObservableProperty] private String _selectedChannel = "RGBA";

	/// <summary>
	/// A DDS texture's mip levels ("2048×2048 (mip 1)"), to look at another size
	/// </summary>
	[ObservableProperty] private IReadOnlyList<MipChoice> _mipChoices = Array.Empty<MipChoice>();
	[ObservableProperty] private MipChoice? _selectedMip;

	public sealed record MipChoice(Int32 Level, Int32 Width, Int32 Height)
	{
		public override String ToString() => $"{this.Width}×{this.Height} (mip {this.Level})";
	}

	public Boolean HasMips => this.MipChoices.Count > 1;

	/// <summary>
	/// The decoded pixels (for channels and saving as PNG); null for a picture shown as encoded
	/// </summary>
	public DdsImage? ImagePixels { get; private set; }

	/// <summary>
	/// A picture's own bytes (PNG, JPEG…), saved as they are
	/// </summary>
	public Byte[]? PictureBytes { get; private set; }

	public Boolean HasChannels => this.ImagePixels != null;

	private VfsFile? _imageFile;
	private Boolean _settingMip;

	partial void OnMipChoicesChanged(IReadOnlyList<MipChoice> value) => this.OnPropertyChanged(nameof(HasMips));

	partial void OnSelectedChannelChanged(String value)
	{
		if (this.ImagePixels is { } pixels) this.SetImage(ToBitmap(Channel(pixels, value)));
	}

	partial void OnSelectedMipChanged(MipChoice? value)
	{
		if (this._settingMip || value == null || this._imageFile is not { } file) return;

		var size = Math.Max(value.Width, value.Height);
		BackgroundWork.Shared.Run(() => DdsDecoder.Decode(file, size)).ContinueWith(task =>
		{
			if (this._imageFile != file || this.SelectedMip != value) return;

			if (task.IsCompletedSuccessfully)
			{
				this.ImagePixels = task.Result;
				this.SetImage(ToBitmap(Channel(task.Result, this.SelectedChannel)));
				this.Message = task.Result.Description;
			}
			else
			{
				this.Message = $"Could not decode that size: {task.Exception?.GetBaseException().Message}";
			}
		}, TaskScheduler.FromCurrentSynchronizationContext());
	}

	private void SetImage(Bitmap bitmap)
	{
		var old = this.Image;
		this.Image = bitmap;
		old?.Dispose();
	}

	/// <summary>
	/// The image with only some channels: RGB (opaque), or one channel as grey
	/// </summary>
	private static DdsImage Channel(DdsImage image, String channel)
	{
		if (channel == "RGBA") return image;

		var source = image.Rgba;
		var rgba = new Byte[source.Length];
		var pick = channel switch { "R" => 0, "G" => 1, "B" => 2, "A" => 3, _ => -1 };

		for (var i = 0; i + 3 < source.Length; i += 4)
		{
			if (pick < 0)
			{
				rgba[i] = source[i];
				rgba[i + 1] = source[i + 1];
				rgba[i + 2] = source[i + 2];
			}
			else
			{
				rgba[i] = rgba[i + 1] = rgba[i + 2] = source[i + pick];
			}

			rgba[i + 3] = 255;
		}

		return image with { Rgba = rgba };
	}

	private static IReadOnlyList<MipChoice> Mips(VfsFile file, DdsImage shown, out MipChoice? current)
	{
		current = null;

		try
		{
			var head = file.ReadAllBytes(256);
			if (!head.AsSpan().StartsWith("DDS "u8)) head = "DDS "u8.ToArray().Concat(head).ToArray();
			var header = DdsDecoder.ReadHeader(head);

			var list = new List<MipChoice>();
			for (var level = 0; level < header.MipCount; level++)
			{
				var (w, h) = (Math.Max(1, header.Width >> level), Math.Max(1, header.Height >> level));
				if (Math.Max(w, h) < 16 && list.Count > 0) break;
				list.Add(new MipChoice(level, w, h));
			}

			current = list.FirstOrDefault(m => m.Width == shown.Width && m.Height == shown.Height);
			return list;
		}
		catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException)
		{
			return Array.Empty<MipChoice>();
		}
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
			var media = bank.Media.Select((m, i) => new BankMediaItem(m) { Number = i + 1, Count = bank.Media.Count }).ToList();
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

		if (this.AutoPlayAudio && this.AudioClip != null) Avalonia.Threading.Dispatcher.UIThread.Post(this.PlayAudio);
	}

	partial void OnSelectedMediaChanged(BankMediaItem? value)
	{
		if (this._settingMedia || value == null || this._bank is not { } bank) return;

		// Another sound in the bank, decoded off the UI thread
		this.StopAudio();
		var source = bank.AsSpan(value.Media.Offset, value.Media.Size).ToArray();
		var about = this.AudioDescription.Split('\n')[0];
		this.AudioDescription = $"{about}\nDecoding…";

		BackgroundWork.Shared.Run(() => unp4k.archive.Audio.WwiseAudio.Decode(source)).ContinueWith(task =>
		{
			if (this.SelectedMedia != value) return;

			this.AudioSource = source;
			if (task.IsCompletedSuccessfully)
			{
				this.AudioClip = task.Result;
				this.AudioDescription = $"{about}\n{Describe(task.Result, source)}";
			}
			else
			{
				this.AudioClip = null;
				this.AudioDescription = $"{about}\nThis sound could not be decoded: {task.Exception?.GetBaseException().Message}";
			}

			this.OnPropertyChanged(nameof(CanSaveOgg));

			// Stepping through a bank with autoplay on plays each sound
			if (this.AutoPlayAudio && this.AudioClip != null) this.PlayAudio();
		}, TaskScheduler.FromCurrentSynchronizationContext());
	}

	/// <summary>
	/// "0:12.3 / 1:02.4": where playback is, and the sound's length
	/// </summary>
	[ObservableProperty] private String _audioTime = String.Empty;

	/// <summary>
	/// Seconds into the clip where the current playback started (it plays from a point)
	/// </summary>
	private Double _playFrom;

	/// <summary>
	/// Paused (or stopped after a seek) at this position, 0 to 1; negative when at the start
	/// </summary>
	private Double _pausedAt = -1;

	public Boolean CanPlay => this.AudioClip != null;

	partial void OnAudioClipChanged(unp4k.archive.Audio.AudioClip? value)
	{
		this._pausedAt = -1;
		this.OnPropertyChanged(nameof(CanPlay));
		this.UpdateAudioTime(0);
	}

	partial void OnIsPlayingChanged(Boolean value) => this.OnPropertyChanged(nameof(PlayPauseText));

	/// <summary>
	/// The play button's label
	/// </summary>
	public String PlayPauseText => this.IsPlaying ? "Pause" : this._pausedAt > 0 ? "Resume" : "Play";

	[CommunityToolkit.Mvvm.Input.RelayCommand]
	private void PlayAudio() => this.PlayFrom(this._pausedAt > 0 && this._pausedAt < 1 ? this._pausedAt : 0);

	/// <summary>
	/// Play, or pause if playing (Space)
	/// </summary>
	[CommunityToolkit.Mvvm.Input.RelayCommand]
	public void PlayPause()
	{
		if (this.IsPlaying) this.PauseAudio();
		else this.PlayAudio();
	}

	private void PauseAudio()
	{
		var at = this.PlayPosition;
		this.StopAudio();
		this._pausedAt = at;
		this.PlayPosition = at;
		this.OnPropertyChanged(nameof(PlayPauseText));
	}

	/// <summary>
	/// Moves playback to a point, 0 to 1 (clicking the waveform)
	/// </summary>
	public void SeekAudio(Double fraction)
	{
		if (this.AudioClip == null) return;

		fraction = Math.Clamp(fraction, 0, 0.999);
		if (this.IsPlaying) this.PlayFrom(fraction);
		else
		{
			// A play still being prepared starts from here instead (it is dropped; Play picks up the point)
			this._playRequest++;
			unp4k.gui.Views.AudioPlayer.Stop();
			this._pausedAt = fraction;
			this.PlayPosition = fraction;
			this.UpdateAudioTime(fraction * this.AudioClip.Duration.TotalSeconds);
			this.OnPropertyChanged(nameof(PlayPauseText));
		}
	}

	private Int32 _playRequest;

	private void PlayFrom(Double fraction)
	{
		if (this.AudioClip is not { } clip) return;

		var fromFrame = (Int32)(fraction * clip.Frames);
		var from = clip.SampleRate == 0 ? 0 : fromFrame / (Double)clip.SampleRate;
		var request = ++this._playRequest;
		var ticket = unp4k.gui.Views.AudioPlayer.NextGeneration();

		// Building the WAV and writing it for the player takes a moment for a long sound: off the UI thread
		BackgroundWork.Shared.Run(() =>
		{
			var wav = clip.ToWav(fromFrame);
			unp4k.gui.Views.AudioPlayer.Play(wav, clip.Duration - TimeSpan.FromSeconds(from), ticket);
		}).ContinueWith(task =>
		{
			if (request != this._playRequest || this.AudioClip != clip)
			{
				// A later play, a seek or another sound took over
				return;
			}

			if (!task.IsCompletedSuccessfully)
			{
				this.Message = $"Could not play: {task.Exception?.GetBaseException().Message}";
				return;
			}

			this._playFrom = from;
			this._pausedAt = -1;
			this.IsPlaying = true;
			this._playClock = System.Diagnostics.Stopwatch.StartNew();
			this._playTimer ??= new Avalonia.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(40), Avalonia.Threading.DispatcherPriority.Background, (_, _) => this.TickAudio());
			this._playTimer.Start();
		}, TaskScheduler.FromCurrentSynchronizationContext());
	}

	private void TickAudio()
	{
		var duration = this.AudioClip?.Duration.TotalSeconds ?? 0;
		var elapsed = this._playFrom + (this._playClock?.Elapsed.TotalSeconds ?? 0);
		var playedFor = this._playClock?.Elapsed.TotalSeconds ?? 0;

		// Stop when the player ends (or the sound's length has passed); loop if asked
		if (duration <= 0 || elapsed >= duration + 0.25 || (!unp4k.gui.Views.AudioPlayer.IsPlaying && playedFor > 0.5))
		{
			this.StopAudio();
			if (this.LoopAudio && duration > 0) this.PlayFrom(0);
			return;
		}

		this.PlayPosition = Math.Min(1, elapsed / duration);
		this.UpdateAudioTime(Math.Min(elapsed, duration));
	}

	private void UpdateAudioTime(Double seconds)
	{
		if (this.AudioClip is not { } clip)
		{
			this.AudioTime = String.Empty;
			return;
		}

		static String Format(Double s) => TimeSpan.FromSeconds(s).ToString(s >= 3600 ? @"h\:mm\:ss" : @"m\:ss\.f");
		this.AudioTime = $"{Format(seconds)} / {Format(clip.Duration.TotalSeconds)}";
	}

	[CommunityToolkit.Mvvm.Input.RelayCommand]
	public void StopAudio()
	{
		this._playRequest++;
		unp4k.gui.Views.AudioPlayer.Stop();
		this._playTimer?.Stop();
		this.IsPlaying = false;
		this.PlayPosition = -1;
		this._pausedAt = -1;
		this.UpdateAudioTime(0);
	}

	/// <summary>
	/// The previous / next sound in a soundbank
	/// </summary>
	[CommunityToolkit.Mvvm.Input.RelayCommand]
	private void PreviousMedia() => this.StepMedia(-1);

	[CommunityToolkit.Mvvm.Input.RelayCommand]
	private void NextMedia() => this.StepMedia(1);

	private void StepMedia(Int32 step)
	{
		if (this.BankMedia.Count == 0) return;

		var index = this.SelectedMedia is { } media ? this.BankMedia.ToList().IndexOf(media) : -1;
		this.SelectedMedia = this.BankMedia[Math.Clamp(index + step, 0, this.BankMedia.Count - 1)];
	}

	/// <summary>
	/// A soundbank's embedded sounds as bytes (for Export all sounds)
	/// </summary>
	public IEnumerable<(UInt32 Id, Byte[] Wem)> BankSounds()
	{
		if (this._bank is not { } bank) yield break;
		foreach (var item in this.BankMedia) yield return (item.Media.Id, bank.AsSpan(item.Media.Offset, item.Media.Size).ToArray());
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

	/// <summary>
	/// The model a geometry file belongs to: x.cgfm → x.cgf, x.cgam → x.cga, x.skinm → x.skin,
	/// x.chrm → x.chr (beside it); null for any other file, or if the model is not there
	/// </summary>
	internal static VfsFile? MeshOwner(VfsFile file)
	{
		var extension = file.Extension.ToLowerInvariant();
		if (extension is not (".cgfm" or ".cgam" or ".skinm" or ".chrm") || file.Parent is not { } folder) return null;

		return folder.FindFile(file.Name[..^1]);
	}

	private static String Summarise(unp4k.archive.Models.LoadedModel model)
	{
		var textured = model.Materials.Count(m => m?.Texture != null);
		var parts = model.PartCount > 1 ? $"{model.PartCount} parts put together, " : String.Empty;
		var summary = $"{parts}{model.TriangleCount:N0} triangles, {model.Mesh.Submeshes.Length} submeshes, {model.Materials.Count} materials ({textured} textured).";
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

	/// <summary>
	/// The model file shown (for exporting it from the preview)
	/// </summary>
	public VfsFile? ModelFile => this._modelFile;

	/// <summary>
	/// The loadout record chosen for the model shown (exports use it)
	/// </summary>
	public String? ChosenLoadoutEntity => this.LoadoutEntity;
	private Boolean _settingVariants;
	private CancellationTokenSource? _variantCancellation;

	/// <summary>
	/// The paint lookup: apart from reloads, so toggling Loadout while it runs does not lose the list
	/// </summary>
	private CancellationTokenSource? _variantLookup;

	/// <summary>
	/// Looks up the model's variants after it is shown (it reads game database records)
	/// </summary>
	private void FindVariants(VfsFile file)
	{
		this._variantLookup?.Cancel();
		var token = (this._variantLookup = new CancellationTokenSource()).Token;

		BackgroundWork.Shared.Run(() => unp4k.archive.Models.ModelLoader.FindVariants(file, token), token).ContinueWith(task =>
		{
			if (!task.IsCompletedSuccessfully || token.IsCancellationRequested || this._modelFile != file) return;

			this._settingVariants = true;
			this.Variants = task.Result;
			this.SelectedVariant = task.Result.FirstOrDefault();
			this._settingVariants = false;
		}, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.FromCurrentSynchronizationContext());
	}

	/// <summary>
	/// The model is being loaded again (another paint, or with its loadout)
	/// </summary>
	[ObservableProperty] private Boolean _isReloading;
	[ObservableProperty] private String _reloadingText = String.Empty;

	partial void OnSelectedVariantChanged(unp4k.archive.Models.ModelVariant? value)
	{
		if (this._settingVariants || this._modelFile is not { } file || this.Kind != PreviewKind.Model) return;

		// Reload with the chosen palette / material; the default is loaded without a variant
		var variant = value == this.Variants.FirstOrDefault() ? null : value;
		this._variantCancellation?.Cancel();
		var token = (this._variantCancellation = new CancellationTokenSource()).Token;
		var extras = String.Join(" and ", new[] { this.IncludeLoadout ? (this.SelectedLoadout?.Choice is { } chosen ? $"{chosen.DisplayName ?? chosen.RecordName} loadout" : "loadout") : null, this.IncludeInteriors ? "interior" : null }.Where(x => x != null));
		this.ReloadingText = extras.Length > 0 ? $"Loading {value?.Name ?? file.Name} with its {extras}…" : $"Loading {value?.Name ?? file.Name}…";
		this.IsReloading = true;

		var (loadout, interiors, entity) = (this.IncludeLoadout, this.IncludeInteriors, this.LoadoutEntity);
		BackgroundWork.Shared.Run(() => unp4k.archive.Models.ModelLoader.Load(file, cancellationToken: token, variant: variant, includeLoadout: loadout, includeInteriors: interiors, loadoutEntity: entity), token).ContinueWith(task =>
		{
			if (token.IsCancellationRequested || this._modelFile != file) return;

			this.IsReloading = false;
			if (task.IsCompletedSuccessfully)
			{
				// Moving parts belong to the model as loaded: found again for the new one (the
				// composition and the clip chosen carry over to it)
				this.StopAnimation();
				this._selectedBeforeReload = this.SelectedClip ?? this._selectedBeforeReload;
				this._settingClips = true;
				this.Clips = Array.Empty<ClipChoice>();
				this.SelectedClip = null;
				this._settingClips = false;

				this.Model = task.Result;
				this.Message = Summarise(task.Result);
				this.FindShipAnimations(file, task.Result);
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

	private static Result Load(VfsNode node, CancellationToken token, Boolean includeLoadout = false, Boolean includeInteriors = false)
	{
		switch (node)
		{
			case VfsFolder folder:
				return new Result(PreviewKind.Info, $"{Count(folder.Folders.Count, "folder")}, {Count(folder.FileCount, "file")}");

			case VfsFile { IsContainer: true } container:
				var kind = ContainerKinds.Get(container.Name) == ContainerKind.DataForge ? "DataForge database" : "archive";
				var how = container.IsMounted ? "It is open: double-click to browse it." : "Double-click to open it and browse its contents.";
				var cost = container is P4kFile { Entry.Method: not 0 } ? " Compressed databases are unpacked to a temporary file first." : String.Empty;
				return new Result(PreviewKind.Info, $"This is a {kind}. {how}{cost}");

			// Animations: shown on a character using their skeleton
			case VfsFile animation when animation.Extension.ToLowerInvariant() is ".caf" or ".dba":
				var loaded = unp4k.archive.Models.ModelLoader.LoadAnimation(animation, cancellationToken: token);
				return new Result(PreviewKind.Model, loaded.Description, Model: loaded.Model, File: animation, Animation: loaded);

			// A model's geometry half (.cgfm, .cgam, .skinm, .chrm): its mesh data only, so the model it
			// belongs to is shown
			case VfsFile geometry when MeshOwner(geometry) is { } owner:
				var whole = unp4k.archive.Models.ModelLoader.Load(owner, cancellationToken: token, includeLoadout: includeLoadout, includeInteriors: includeInteriors);
				return new Result(PreviewKind.Model, $"The geometry of {owner.Name} (its vertices and triangles; the model's parts and materials are in {owner.Name}), shown as that model. {Summarise(whole)}", Model: whole, File: owner);

			case VfsFile file:
				var content = ContentInspector.Detect(file);
				token.ThrowIfCancellationRequested();

				switch (content)
				{
					case ContentKind.Dds:
						return new Result(PreviewKind.Image, Image: DdsDecoder.Decode(file), File: file);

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
						var images = flash.Images.Count == 0 ? String.Empty : $" · {Count(flash.Images.Count, "image")}";
						return new Result(PreviewKind.Flash, $"{(flash.Signature is "GFX" or "CFX" ? "Scaleform" : "Flash")} user interface{images}. Shapes and ActionScript are listed, not drawn.", report, File: file, Flash: flash);
					}

					case ContentKind.Model:
					case ContentKind.Xml or ContentKind.CryXml when file.Extension.Equals(".cdf", StringComparison.OrdinalIgnoreCase):
						var model = unp4k.archive.Models.ModelLoader.Load(file, cancellationToken: token, includeLoadout: includeLoadout, includeInteriors: includeInteriors);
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
		this.Banner = result.Message.Contains("Showing the first") || result.Message.Contains("shows the first") ? result.Message : null;

		switch (result.Kind)
		{
			case PreviewKind.Text:
				this.IsJson = result.IsJson && result.Text!.Length <= MaxHighlightedChars;
				this.IsXml = result.IsXml && result.Text!.Length <= MaxHighlightedChars;
				this.Text = result.Text;
				break;

			case PreviewKind.Image when result.Picture != null:
				this.PictureBytes = result.Picture;
				this.Image = new Bitmap(new MemoryStream(result.Picture));
				this.Message = $"{result.Message} · {this.Image.PixelSize.Width}×{this.Image.PixelSize.Height}".TrimStart(' ', '·');
				break;

			case PreviewKind.Image:
				this.ImagePixels = result.Image;
				this.OnPropertyChanged(nameof(HasChannels));
				this.Image = ToBitmap(Channel(result.Image!, this.SelectedChannel));
				this.Message = result.Image!.Description;

				if (result.File != null)
				{
					this._imageFile = result.File;
					this._settingMip = true;
					this.MipChoices = Mips(result.File, result.Image, out var current);
					this.SelectedMip = current;
					this._settingMip = false;
				}

				break;

			case PreviewKind.Hex:
				this.Hex = new HexLines(result.Bytes!);
				break;

			case PreviewKind.Model when result.Animation != null:
				this.Model = result.Model;
				this.ShowAnimation(result.Animation, result.File!);
				break;

			case PreviewKind.Model:
				// Each model starts turning if Auto-Orbit is on (dragging the last one stopped it for that one)
				if (this._settings is { } orbit) this.AutoOrbit = orbit.AutoOrbit;
				this.Model = result.Model;
				this._modelFile = result.File;
				if (result.File != null)
				{
					this.FindVariants(result.File);
					this.FindLoadouts(result.File);
					this.FindShipAnimations(result.File, result.Model!);
				}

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
		this.IsForcedHex = false;
		this.StopAnimation();
		this.Animation = null;
		this.Banner = null;
		this.IsReloading = false;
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
		this._settingMedia = true;
		this.SelectedMedia = null;
		this._settingMedia = false;
		this._shipAnimationLookup?.Cancel();
		this._shipAnimator = null;
		this._animationSource = null;
		this.CueMarkers = Array.Empty<CueMarker>();
		this.SoundStatus = String.Empty;
		this._settingClips = true;
		this.Clips = Array.Empty<ClipChoice>();
		this.SelectedClip = null;
		this._settingClips = false;
		this._variantCancellation?.Cancel();
		this._variantLookup?.Cancel();
		this._loadoutLookup?.Cancel();
		this._settingLoadouts = true;
		this.Loadouts = Array.Empty<LoadoutOption>();
		this.SelectedLoadout = null;
		this._settingLoadouts = false;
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

		this.ImagePixels = null;
		this.PictureBytes = null;
		this._imageFile = null;
		this._settingMip = true;
		this.MipChoices = Array.Empty<MipChoice>();
		this.SelectedMip = null;
		this._settingMip = false;
		this.OnPropertyChanged(nameof(HasChannels));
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

	public static String Count(Int32 count, String noun) => $"{count:N0} {noun}{(count == 1 ? String.Empty : "s")}";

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
