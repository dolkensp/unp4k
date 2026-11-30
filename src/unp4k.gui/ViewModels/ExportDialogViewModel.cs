using CommunityToolkit.Mvvm.ComponentModel;
using unp4k.archive.Models;

namespace unp4k.gui.ViewModels;

/// <summary>
/// How a glTF export lays out its meshes: each fitted item its own mesh, nested under what it hangs
/// from (Blender, Godot, Unity); every mesh skinned to one skeleton (Unreal: needs animations); or
/// the whole model as one mesh (no animations)
/// </summary>
public enum MeshLayout { Separate, Skinned, Merged }

/// <summary>
/// What an export writes: the format, what goes in, and how
/// </summary>
public sealed record ExportOptions(ModelExportKind Kind, Boolean Loadout, Boolean Interiors, Boolean Lights, Boolean Animations, Boolean Sounds, MeshLayout Layout, Int32 TextureSize)
{
	public Boolean IsGltf => this.Kind is not (ModelExportKind.Raw or ModelExportKind.Zip);

	/// <summary>
	/// The rig an animated export uses
	/// </summary>
	public ExportRig Rig => this.Layout == MeshLayout.Skinned ? ExportRig.Skinned : ExportRig.Nested;
}

/// <summary>
/// A format the export dialog offers
/// </summary>
public sealed record ExportFormat(ModelExportKind Kind, String Title, String Detail);

/// <summary>
/// The export dialog: the format, then what goes in and how. Choices that do not apply to the
/// format, or to each other, are greyed out: raw files take none; interior lights need the interior;
/// animation sounds need animations; one skinned skeleton needs animations, one merged mesh rules
/// them out. Animation files always export their clips, on the model they play on.
/// </summary>
public sealed partial class ExportDialogViewModel : ObservableObject
{
	public static readonly IReadOnlyList<Int32> TextureSizes = [4096, 2048, 1024, 512];

	public ExportDialogViewModel(IReadOnlyList<String> names, Boolean animationFiles, String? paint, ExportOptions defaults)
	{
		this.AnimationFiles = animationFiles;
		this.Title = names.Count == 1 ? $"Export {names[0]}" : $"Export {names.Count:N0} {(animationFiles ? "animation files" : "models")}";
		this.About = names.Count == 1 ? (paint != null ? $"{names[0]} · paint: {paint}" : names[0]) : String.Join(", ", names.Take(4)) + (names.Count > 4 ? $" and {names.Count - 4:N0} more" : String.Empty);

		var formats = new List<ExportFormat>
		{
			new(ModelExportKind.Blender, "Blender", "glTF binary (.glb), textures inside: File ▸ Import ▸ glTF 2.0"),
			new(ModelExportKind.Godot, "Godot", "glTF binary (.glb), textures inside: drop into the project"),
			new(ModelExportKind.Unity, "Unity", "glTF binary (.glb), textures inside: import with the glTFast package (com.unity.cloud.gltfast)"),
			new(ModelExportKind.Unreal, "Unreal Engine", "glTF (.gltf) with its textures beside it: drag into the Content Browser"),
			new(ModelExportKind.Raw, "Raw file", "The file exactly as stored in the archive"),
		};
		if (!animationFiles) formats.Add(new(ModelExportKind.Zip, "Raw file + related files (.zip)", "The model, its geometry and levels of detail, materials and every texture they use, with their archive paths"));
		this.Formats = formats;

		this._format = formats.FirstOrDefault(f => f.Kind == defaults.Kind) ?? formats[0];
		this._includeLoadout = defaults.Loadout;
		this._includeInteriors = defaults.Interiors;
		this._includeLights = defaults.Lights;
		this._includeAnimations = defaults.Animations;
		this._includeSounds = defaults.Sounds;
		this._layout = defaults.Layout;
		this._textureSize = TextureSizes.Contains(defaults.TextureSize) ? defaults.TextureSize : TextureSizes[0];
		this.Settle();
	}

	public String Title { get; }

	/// <summary>
	/// What is being exported (the file, and the paint chosen in the preview)
	/// </summary>
	public String About { get; }

	public Boolean AnimationFiles { get; }

	public IReadOnlyList<ExportFormat> Formats { get; }

	public IReadOnlyList<Int32> TextureSizeChoices => TextureSizes;

	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(IsGltf), nameof(CanChooseContent), nameof(CanIncludeLights), nameof(CanIncludeAnimations), nameof(CanIncludeSounds), nameof(CanSeparate), nameof(CanSkin), nameof(CanMerge), nameof(Summary))]
	private ExportFormat _format;

	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(Summary))]
	private Boolean _includeLoadout;

	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(CanIncludeLights), nameof(Summary))]
	private Boolean _includeInteriors;

	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(Summary))]
	private Boolean _includeLights;

	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(CanIncludeSounds), nameof(CanSkin), nameof(CanMerge), nameof(AnimationsChecked), nameof(Summary))]
	private Boolean _includeAnimations;

	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(Summary))]
	private Boolean _includeSounds;

	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(IsSeparate), nameof(IsSkinned), nameof(IsMerged), nameof(CanIncludeAnimations), nameof(CanIncludeSounds), nameof(AnimationsChecked), nameof(Summary))]
	private MeshLayout _layout;

	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(Summary))]
	private Int32 _textureSize;

	public Boolean IsGltf => this.Format.Kind is not (ModelExportKind.Raw or ModelExportKind.Zip);

	/// <summary>
	/// The loadout and interior: what goes in the model (also the related files of a .zip)
	/// </summary>
	public Boolean CanChooseContent => this.Format.Kind != ModelExportKind.Raw && !this.AnimationFiles;

	public Boolean CanIncludeLights => this.IsGltf && !this.AnimationFiles && this.IncludeInteriors;

	public Boolean CanIncludeAnimations => this.IsGltf && !this.AnimationFiles && this.Layout != MeshLayout.Merged;

	/// <summary>
	/// The animations box: always ticked for animation files (their clips are the point)
	/// </summary>
	public Boolean AnimationsChecked
	{
		get => this.AnimationFiles || (this.IncludeAnimations && this.Layout != MeshLayout.Merged);
		set { if (!this.AnimationFiles) this.IncludeAnimations = value; }
	}

	private Boolean Animated => this.IsGltf && this.AnimationsChecked;

	public Boolean CanIncludeSounds => this.Animated;

	public Boolean CanSeparate => this.IsGltf && !this.AnimationFiles;

	public Boolean CanSkin => this.Animated;

	public Boolean CanMerge => this.IsGltf && !this.AnimationFiles && !this.IncludeAnimations;

	public Boolean IsSeparate
	{
		get => this.Layout == MeshLayout.Separate;
		set { if (value) this.Layout = MeshLayout.Separate; }
	}

	public Boolean IsSkinned
	{
		get => this.Layout == MeshLayout.Skinned;
		set { if (value) this.Layout = MeshLayout.Skinned; }
	}

	public Boolean IsMerged
	{
		get => this.Layout == MeshLayout.Merged;
		set { if (value) this.Layout = MeshLayout.Merged; }
	}

	partial void OnFormatChanged(ExportFormat value)
	{
		// Unreal takes an animated model best skinned to one skeleton; the others with items nested
		if (value.Kind == ModelExportKind.Unreal && this.Layout == MeshLayout.Separate && this.Animated) this.Layout = MeshLayout.Skinned;
		else if (value.Kind != ModelExportKind.Unreal && this.Layout == MeshLayout.Skinned) this.Layout = MeshLayout.Separate;
		this.Settle();
	}

	partial void OnIncludeAnimationsChanged(Boolean value) => this.Settle();

	/// <summary>
	/// Keeps the choices consistent: a layout that no longer applies falls back to separate meshes
	/// </summary>
	private void Settle()
	{
		if (this.Layout == MeshLayout.Skinned && !this.Animated) this.Layout = MeshLayout.Separate;
		if (this.Layout == MeshLayout.Merged && (this.AnimationFiles || this.IncludeAnimations)) this.Layout = MeshLayout.Separate;
	}

	/// <summary>
	/// What the export will write, in a line
	/// </summary>
	public String Summary
	{
		get
		{
			if (!this.IsGltf) return this.Format.Kind == ModelExportKind.Raw ? "The file as stored." : $"A .zip of the model and everything it uses{this.Parts(" with its {0}")}.";

			var parts = new List<String> { this.Layout switch { MeshLayout.Merged => "one mesh", MeshLayout.Skinned => "every mesh skinned to one skeleton", _ => "each item its own mesh" } };
			if (this.Animated) parts.Add(this.IncludeSounds ? "animations, with their sounds as .wav files beside it" : "animations");
			if (this.CanIncludeLights && this.IncludeLights) parts.Add("interior lights");
			parts.Add(this.TextureSize >= 4096 ? "full-size textures" : $"textures up to {this.TextureSize} px");
			return $"glTF{this.Parts(" with its {0}")}: {String.Join(", ", parts)}.";
		}
	}

	private String Parts(String format)
	{
		if (!this.CanChooseContent) return String.Empty;
		var content = new[] { this.IncludeLoadout ? "loadout" : null, this.IncludeInteriors ? "interior" : null }.Where(x => x != null).ToList();
		return content.Count == 0 ? String.Empty : String.Format(format, String.Join(" and ", content));
	}

	/// <summary>
	/// The choices as they apply (greyed-out ones off)
	/// </summary>
	public ExportOptions Options => new(
		this.Format.Kind,
		Loadout: this.CanChooseContent && this.IncludeLoadout,
		Interiors: this.CanChooseContent && this.IncludeInteriors,
		Lights: this.CanIncludeLights && this.IncludeLights,
		Animations: this.Animated,
		Sounds: this.Animated && this.IncludeSounds,
		Layout: this.IsGltf ? this.Layout : MeshLayout.Separate,
		this.TextureSize);
}
