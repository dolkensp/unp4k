using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Highlighting;
using unp4k.archive.Vfs;
using unp4k.gui.ViewModels;

namespace unp4k.gui.Views;

public partial class MainWindow : Window
{
	private static readonly FilePickerFileType[] FileTypes =
	{
		new("Star Citizen files") { Patterns = new[] { "*.p4k", "*.dcb", "*.pak", "*.zip", "*.socpak" } },
		new("All files") { Patterns = new[] { "*" } },
	};

	private MainWindowViewModel? _viewModel;

	public MainWindow()
	{
		this.InitializeComponent();

		this.StartOpenButton.Click += async (_, _) => await this.PickAndOpenAsync();
		this.ExtractButton.Click += async (_, _) => await this.ExportAsync();
		this.AddHandler(DragDrop.DropEvent, this.OnDrop);
	}

	/// <summary>
	/// The dock layout (explorer, files, preview)
	/// </summary>
	public DockFactory? DockFactory { get; private set; }

	protected override void OnDataContextChanged(EventArgs e)
	{
		base.OnDataContextChanged(e);
		if (this._viewModel != null) this._viewModel.Preview.PropertyChanged -= this.OnPreviewChanged;
		this._viewModel = this.DataContext as MainWindowViewModel;
		if (this._viewModel == null) return;

		this._viewModel.Preview.PropertyChanged += this.OnPreviewChanged;
		this.ResetLayout();
	}

	private void OnPreviewChanged(Object? sender, PropertyChangedEventArgs e)
	{
		if (e.PropertyName != nameof(PreviewViewModel.AlwaysOnTop) || this.DockFactory is not { } factory) return;

		// Always on top is for the preview's own window: float it out if it is docked
		if (this._viewModel!.Preview.AlwaysOnTop && !factory.IsPreviewFloating && factory.Preview != null) factory.FloatDockable(factory.Preview);

		factory.ApplyAlwaysOnTop();
	}

	/// <summary>
	/// Explorer left, files in the middle, preview right (View > Reset Layout)
	/// </summary>
	public void ResetLayout()
	{
		if (this._viewModel == null) return;

		// Close any floating panes of the old layout first; the preview docks again, so it is not on top
		if (this.DockFactory is { } old) foreach (var window in old.HostWindows.ToList()) window.Exit();
		this._viewModel.Preview.AlwaysOnTop = false;

		var factory = this.DockFactory = new DockFactory(this._viewModel);
		var layout = factory.CreateLayout();
		factory.InitLayout(layout);
		this.Dock.Factory = factory;
		this.Dock.Layout = layout;
	}

	protected override void OnKeyDown(KeyEventArgs e)
	{
		base.OnKeyDown(e);
		if (e.Handled) return;

		var command = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
		if (!command) return;

		switch (e.Key)
		{
			case Key.O:
				e.Handled = true;
				_ = this.PickAndOpenAsync();
				break;

			case Key.F:
				e.Handled = true;
				this.SearchBox.Focus();
				this.SearchBox.SelectAll();
				break;

			case Key.L:
				e.Handled = true;
				this.AddressBox.Focus();
				this.AddressBox.SelectAll();
				break;
		}
	}

	// Menu items (NativeMenu: the macOS menu bar, or the in-window menu elsewhere)
	private void OnOpenMenu(Object? sender, EventArgs e) => _ = this.PickAndOpenAsync();
	private void OnExtractMenu(Object? sender, EventArgs e) => _ = this.ExportAsync();

	/// <summary>
	/// One model selected: offer its export choices; otherwise extract the selection (or folder)
	/// </summary>
	private async Task ExportAsync()
	{
		if (this._viewModel?.SelectedItems is [{ Node: VfsFile file }] && MainWindowViewModel.IsModel(file))
		{
			this.ShowModelExportMenu(file);
			return;
		}

		await this.PickAndExtractAsync();
	}

	private void ShowModelExportMenu(VfsFile file)
	{
		var name = Path.GetFileNameWithoutExtension(file.Name);

		MenuItem Item(String header, String tip, ModelExportKind kind, String extension, String type) => new MenuItem
		{
			Header = header,
			Command = new CommunityToolkit.Mvvm.Input.AsyncRelayCommand(() => this.SaveModelAsync(file, kind, name + extension, type)),
			[ToolTip.TipProperty] = tip,
		};

		var menu = new MenuFlyout
		{
			Placement = PlacementMode.BottomEdgeAlignedRight,
			Items =
			{
				Item("Raw file…", "The file exactly as stored in the archive", ModelExportKind.Raw, Path.GetExtension(file.Name), "Model"),
				Item("Raw file + related files (.zip)…", "The model, its geometry and levels of detail, its materials and every texture they use, with their archive paths", ModelExportKind.Zip, ".zip", "Zip archive"),
				new Separator(),
				Item("Blender (.glb)…", "glTF 2.0, textures included: File > Import > glTF 2.0", ModelExportKind.Blender, ".glb", "glTF binary"),
				Item("Unreal Engine (.gltf + textures)…", "glTF 2.0 with its textures beside it: drag into the Content Browser (Unreal 5 imports glTF natively)", ModelExportKind.Unreal, ".gltf", "glTF"),
				Item("Unity (.glb, needs glTFast)…", "glTF 2.0, textures included: import with Unity's glTFast package (com.unity.cloud.gltfast)", ModelExportKind.Unity, ".glb", "glTF binary"),
				Item("Godot (.glb)…", "glTF 2.0, textures included: drop into the project (Godot imports glTF natively)", ModelExportKind.Godot, ".glb", "glTF binary"),
			},
		};

		menu.ShowAt(this.ExtractButton);
	}

	private async Task SaveModelAsync(VfsFile file, ModelExportKind kind, String suggested, String type)
	{
		var extension = Path.GetExtension(suggested);
		var target = await this.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
		{
			Title = $"Export {file.Name}",
			SuggestedFileName = suggested,
			DefaultExtension = extension.TrimStart('.'),
			FileTypeChoices = new[] { new FilePickerFileType(type) { Patterns = new[] { "*" + extension } } },
		});

		var path = target?.TryGetLocalPath();
		if (path != null && this._viewModel != null) await this._viewModel.ExportModelAsync(file, kind, path);
	}
	private void OnQuitMenu(Object? sender, EventArgs e) => this.Close();
	private void OnResetLayoutMenu(Object? sender, EventArgs e) => this.ResetLayout();

	private async Task PickAndOpenAsync()
	{
		var files = await this.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
		{
			Title = "Open a Star Citizen file",
			AllowMultiple = false,
			FileTypeFilter = FileTypes,
		});

		var path = files.FirstOrDefault()?.TryGetLocalPath();
		if (path != null && this._viewModel != null) await this._viewModel.OpenAsync(path);
	}

	private async Task PickAndExtractAsync()
	{
		if (this._viewModel == null) return;

		var items = this._viewModel.SelectedItems.ToList();
		var what = items.Count switch
		{
			0 => $"\"{this._viewModel.CurrentFolder?.Name}\"",
			1 => $"\"{items[0].Name}\"",
			_ => $"{items.Count:N0} items",
		};

		var folders = await this.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
		{
			Title = $"Extract {what} to…",
			AllowMultiple = false,
		});

		var target = folders.FirstOrDefault()?.TryGetLocalPath();
		if (target == null) return;

		var request = new ExtractRequest(items, target);
		if (this._viewModel.ExtractCommand.CanExecute(request)) await this._viewModel.ExtractCommand.ExecuteAsync(request);
	}

	private async void OnDrop(Object? sender, DragEventArgs e)
	{
		var path = e.DataTransfer.TryGetFiles()?.FirstOrDefault()?.TryGetLocalPath();
		if (path != null && File.Exists(path) && this._viewModel != null) await this._viewModel.OpenAsync(path);
	}
}
