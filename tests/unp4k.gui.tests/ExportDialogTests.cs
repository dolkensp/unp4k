using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using unp4k.gui.ViewModels;
using unp4k.gui.Views;

namespace unp4k.gui.tests;

/// <summary>
/// The export dialog: choices that do not apply to the format, or to each other, grey out, and the
/// options it gives are as they apply
/// </summary>
public sealed class ExportDialogTests
{
	private static readonly ExportOptions Defaults = new(ModelExportKind.Blender, Loadout: true, Interiors: true, Lights: true, Animations: true, Sounds: true, MeshLayout.Separate, 4096);

	private static ExportDialogViewModel Dialog(ExportOptions? defaults = null, Boolean animationFiles = false) =>
		new(["AEGS_Avenger.cga"], animationFiles, "Default", defaults ?? Defaults);

	private static void Choose(ExportDialogViewModel dialog, ModelExportKind kind) => dialog.Format = dialog.Formats.Single(f => f.Kind == kind);

	[Fact]
	public void RawFilesTakeNoOtherChoices()
	{
		var dialog = Dialog();
		Choose(dialog, ModelExportKind.Raw);

		Assert.False(dialog.IsGltf || dialog.CanChooseContent || dialog.CanIncludeLights || dialog.CanIncludeAnimations || dialog.CanIncludeSounds || dialog.CanSeparate || dialog.CanSkin || dialog.CanMerge);
		Assert.Equal(new ExportOptions(ModelExportKind.Raw, false, false, false, false, false, MeshLayout.Separate, 4096), dialog.Options);

		// A .zip takes the loadout and interior (their files go in), nothing glTF
		Choose(dialog, ModelExportKind.Zip);
		Assert.True(dialog.CanChooseContent);
		Assert.False(dialog.CanIncludeLights || dialog.CanIncludeAnimations);
		Assert.Equal((true, true, false, false), (dialog.Options.Loadout, dialog.Options.Interiors, dialog.Options.Lights, dialog.Options.Animations));
	}

	[Fact]
	public void LightsNeedTheInteriorAndSoundsNeedAnimations()
	{
		var dialog = Dialog();
		Assert.True(dialog.CanIncludeLights && dialog.CanIncludeSounds);

		dialog.IncludeInteriors = false;
		Assert.False(dialog.CanIncludeLights);
		Assert.False(dialog.Options.Lights);

		dialog.AnimationsChecked = false;
		Assert.False(dialog.CanIncludeSounds);
		Assert.False(dialog.Options.Sounds);
	}

	/// <summary>
	/// One merged mesh and animations rule each other out; one skeleton needs animations
	/// </summary>
	[Fact]
	public void MergedMeshesAndAnimationsGreyEachOtherOut()
	{
		var dialog = Dialog();
		Assert.False(dialog.CanMerge);
		Assert.True(dialog.CanSkin);

		dialog.AnimationsChecked = false;
		Assert.True(dialog.CanMerge);
		Assert.False(dialog.CanSkin);

		dialog.IsMerged = true;
		Assert.False(dialog.CanIncludeAnimations);
		Assert.False(dialog.AnimationsChecked);
		Assert.Equal((MeshLayout.Merged, false), (dialog.Options.Layout, dialog.Options.Animations));

		// Back to separate meshes: animations can be had again
		dialog.IsSeparate = true;
		Assert.True(dialog.CanIncludeAnimations);
	}

	/// <summary>
	/// Unreal starts skinned to one skeleton when animated; without animations, that falls back to separate meshes
	/// </summary>
	[Fact]
	public void UnrealIsSkinnedWhenAnimated()
	{
		var dialog = Dialog();
		Choose(dialog, ModelExportKind.Unreal);
		Assert.Equal(MeshLayout.Skinned, dialog.Layout);
		Assert.Equal(unp4k.archive.Models.ExportRig.Skinned, dialog.Options.Rig);

		dialog.AnimationsChecked = false;
		Assert.Equal(MeshLayout.Separate, dialog.Layout);

		Choose(dialog, ModelExportKind.Godot);
		dialog.AnimationsChecked = true;
		Assert.Equal(MeshLayout.Separate, dialog.Layout);
	}

	/// <summary>
	/// Animation files always export their clips (on the model they play on): no loadout, interior or merging
	/// </summary>
	[Fact]
	public void AnimationFilesAlwaysExportTheirClips()
	{
		var dialog = Dialog(Defaults with { Animations = false }, animationFiles: true);

		Assert.DoesNotContain(dialog.Formats, f => f.Kind == ModelExportKind.Zip);
		Assert.True(dialog.AnimationsChecked);
		Assert.False(dialog.CanIncludeAnimations || dialog.CanChooseContent || dialog.CanMerge);
		Assert.True(dialog.Options.Animations);
		Assert.True(dialog.CanIncludeSounds);
	}

	/// <summary>
	/// The window shows the choices, greyed out as they apply, and gives the options chosen
	/// </summary>
	[AvaloniaFact]
	public void TheWindowGreysOutWhatDoesNotApply()
	{
		var model = Dialog();
		var window = new ExportDialog { DataContext = model };
		window.Show();
		Dispatcher.UIThread.RunJobs();

		T Find<T>(String name) where T : Control => window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

		Assert.True(Find<CheckBox>("LightsBox").IsEnabled);
		Assert.False(Find<RadioButton>("MergedRadio").IsEnabled);
		Screenshot(window, "export-dialog");

		Find<CheckBox>("AnimationsBox").IsChecked = false;
		Dispatcher.UIThread.RunJobs();
		Assert.True(Find<RadioButton>("MergedRadio").IsEnabled);
		Assert.False(Find<CheckBox>("SoundsBox").IsEnabled);

		Find<RadioButton>("MergedRadio").IsChecked = true;
		Dispatcher.UIThread.RunJobs();
		Assert.False(Find<CheckBox>("AnimationsBox").IsEnabled);

		model.Format = model.Formats.Single(f => f.Kind == ModelExportKind.Raw);
		Dispatcher.UIThread.RunJobs();
		Assert.False(Find<CheckBox>("LoadoutBox").IsEnabled);
		Assert.False(Find<ComboBox>("TextureSizeBox").IsEffectivelyEnabled);
		Screenshot(window, "export-dialog-raw");

		window.Close();
	}

	private static void Screenshot(Window window, String name)
	{
		if (Environment.GetEnvironmentVariable("UNP4K_SCREENSHOTS") is not { } directory) return;

		Directory.CreateDirectory(directory);
		AvaloniaHeadlessPlatform.ForceRenderTimerTick();
		window.CaptureRenderedFrame()?.Save(Path.Combine(directory, name + ".png"));
	}
}
