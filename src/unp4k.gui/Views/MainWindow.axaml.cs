using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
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

	/// <summary>
	/// Cmd on macOS, Ctrl elsewhere
	/// </summary>
	public static readonly KeyModifiers Command = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

	/// <summary>
	/// "⌘" or "Ctrl+" for hints
	/// </summary>
	public static readonly String CommandText = OperatingSystem.IsMacOS() ? "⌘" : "Ctrl+";

	private MainWindowViewModel? _viewModel;
	private readonly List<(KeyGesture Gesture, Action Run, String Menu, String Description)> _shortcuts = new();

	/// <summary>
	/// The most recently created main window (context menus in floating panes find it here)
	/// </summary>
	public static MainWindow? Current { get; private set; }

	public MainWindow()
	{
		this.InitializeComponent();
		Current = this;

		this.StartOpenButton.Click += async (_, _) => await this.PickAndOpenAsync();
		this.ExportButton.Click += async (_, _) => await this.ExportAsync(this.ExportButton);
		this.NotificationReveal.Content = OperatingSystem.IsMacOS() ? "Show in Finder" : OperatingSystem.IsWindows() ? "Show in Explorer" : "Show in Folder";
		this.NotificationReveal.Click += (_, _) => { if (this._viewModel?.Notification?.Reveal is { } path) Reveal(path); };
		this.NotificationDetails.Click += async (_, _) =>
		{
			if (this._viewModel?.Notification is { } note) await Dialogs.ShowTextAsync(this, "Details", note.Text + "\n\n" + String.Join("\n", note.Details));
		};

		this.AddHandler(DragDrop.DropEvent, this.OnDrop);
		this.AddHandler(DragDrop.DragEnterEvent, (_, _) => this.DropOverlay.IsVisible = true);
		this.AddHandler(DragDrop.DragLeaveEvent, (_, _) => this.DropOverlay.IsVisible = false);

		this.SetUpAddressBar();
		this.SetUpSearchBox();
		this.SetUpShortcuts();
		PreviewView.Attached += this.OnPreviewAttached;
	}

	public MainWindowViewModel? ViewModel => this._viewModel;

	/// <summary>
	/// The dock layout (explorer, files, preview)
	/// </summary>
	public DockFactory? DockFactory { get; private set; }

	protected override void OnDataContextChanged(EventArgs e)
	{
		base.OnDataContextChanged(e);
		if (this._viewModel != null)
		{
			this._viewModel.Preview.PropertyChanged -= this.OnPreviewChanged;
			this._viewModel.RecentFiles.CollectionChanged -= this.OnRecentFilesChanged;
			this._viewModel.PropertyChanged -= this.OnViewModelChanged;
		}

		this._viewModel = this.DataContext as MainWindowViewModel;
		if (this._viewModel == null) return;

		this._viewModel.Preview.PropertyChanged += this.OnPreviewChanged;
		this._viewModel.RecentFiles.CollectionChanged += this.OnRecentFilesChanged;
		this._viewModel.PropertyChanged += this.OnViewModelChanged;
		this.UpdateRecentMenu();
		this.ApplyWindowSettings();

		// The remembered layout (pane sizes, hidden panes); View > Reset Layout starts afresh
		this.BuildLayout(reset: false);
	}

	private void OnViewModelChanged(Object? sender, PropertyChangedEventArgs e)
	{
		if (e.PropertyName == nameof(MainWindowViewModel.CurrentFolder))
		{
			// Keep the end of a long path in view
			Dispatcher.UIThread.Post(() => this.BreadcrumbScroll.ScrollToEnd(), DispatcherPriority.Background);
		}
	}

	private void OnPreviewChanged(Object? sender, PropertyChangedEventArgs e)
	{
		if (this.DockFactory is not { } factory) return;

		switch (e.PropertyName)
		{
			case nameof(PreviewViewModel.AlwaysOnTop):
				DockFactory.Log($"Float Preview on Top turned {(this._viewModel!.Preview.AlwaysOnTop ? "on" : "off")}");
				// Float on top is for the preview's own window: show it if hidden, float it out if docked
				if (this._viewModel!.Preview.AlwaysOnTop && !factory.ShowPreview) factory.TogglePane(explorer: false);
				if (this._viewModel!.Preview.AlwaysOnTop && !factory.IsPreviewFloating && factory.Preview != null)
				{
					// After the menu (or command) has finished, as a drag would; and beside this window rather
					// than over the place it was docked (where it would look as if it never left)
					Dispatcher.UIThread.Post(() => this.FloatPreview(factory));
					break;
				}

				factory.ApplyAlwaysOnTop();
				break;

			case nameof(PreviewViewModel.Title):
				factory.UpdateWindowTitles();
				break;
		}
	}

	#region Layout and window

	/// <summary>
	/// Moves the preview into a window of its own, placed beside this one (inside it, near its right
	/// edge, when the screen has no room); it then stays above other windows when Always on Top is on
	/// </summary>
	private void FloatPreview(DockFactory factory)
	{
		DockFactory.Log($"Float Preview on Top: floating it (on top {this._viewModel?.Preview.AlwaysOnTop}, already floating {factory.IsPreviewFloating})");
		if (factory != this.DockFactory || factory.Preview is not { } preview || factory.IsPreviewFloating || !this._viewModel!.Preview.AlwaysOnTop) return;

		var scale = this.RenderScaling;
		var width = Math.Clamp(preview.Owner is Dock.Model.Core.IDock { } owner && GetWidth(owner) is var w and > 200 ? w : 520, 360, 900);
		var height = Math.Clamp(this.Bounds.Height * 0.8, 360, 900);
		var screen = this.Screens.ScreenFromWindow(this)?.WorkingArea;
		var right = this.Position.X + (Int32)(this.Bounds.Width * scale);
		var x = screen is { } area && right + width * scale <= area.Right ? right + 8 : right - (Int32)((width + 40) * scale);
		var y = this.Position.Y + (Int32)(60 * scale);

		preview.SetPointerScreenPosition(x, y);
		preview.SetVisibleBounds(x, y, width, height);
		factory.FloatDockable(preview);

		if (factory.PreviewHost() is { } host)
		{
			host.Position = new PixelPoint(x, y);
			host.Width = width;
			host.Height = height;
			host.Activate();
		}

		factory.RemoveStrayPreview();
		factory.ApplyAlwaysOnTop();
		factory.UpdateWindowTitles();

		static Double GetWidth(Dock.Model.Core.IDock dock)
		{
			dock.GetVisibleBounds(out _, out _, out var w, out _);
			return Double.IsNaN(w) ? 0 : w;
		}
	}

	/// <summary>
	/// Explorer left, files in the middle, preview right (View > Reset Layout)
	/// </summary>
	public void ResetLayout() => this.BuildLayout(reset: true);

	private void BuildLayout(Boolean reset)
	{
		if (this._viewModel == null) return;

		// Close any floating panes of the old layout first; the preview docks again, so it is not on top
		if (this.DockFactory is { } old)
		{
			old.SaveProportions();
			foreach (var window in old.HostWindows.ToList()) window.Exit();
		}

		this._viewModel.Preview.AlwaysOnTop = false;

		if (reset && this._viewModel.Settings is { } settings)
		{
			settings.ShowExplorer = settings.ShowPreview = true;
			settings.ExplorerProportion = settings.PreviewProportion = null;
		}

		DockFactory.Log(reset ? "View > Reset Layout" : "layout built");
		var factory = this.DockFactory = new DockFactory(this._viewModel);
		var layout = factory.CreateLayout();
		factory.InitLayout(layout);
		factory.PanesChanged += this.UpdatePaneMenus;
		this.Dock.Factory = factory;
		this.Dock.Layout = layout;
		this.UpdatePaneMenus();
	}

	private void ApplyWindowSettings()
	{
		if (this._viewModel?.Settings is not { } settings) return;

		if (settings.WindowWidth is > 300 and < 20000) this.Width = settings.WindowWidth.Value;
		if (settings.WindowHeight is > 200 and < 20000) this.Height = settings.WindowHeight.Value;
		// Only where a screen still is (a monitor may have gone since)
		if (settings.WindowX is { } x && settings.WindowY is { } y && this.Screens.All.Any(s => s.WorkingArea.Contains(new PixelPoint(x + 40, y + 20))))
		{
			this.WindowStartupLocation = WindowStartupLocation.Manual;
			this.Position = new PixelPoint(x, y);
		}

		if (settings.WindowMaximized) this.WindowState = WindowState.Maximized;
	}

	protected override void OnClosing(WindowClosingEventArgs e)
	{
		base.OnClosing(e);
		if (this._viewModel?.Settings is not { } settings) return;

		settings.WindowMaximized = this.WindowState == WindowState.Maximized;
		if (this.WindowState == WindowState.Normal)
		{
			settings.WindowWidth = this.Width;
			settings.WindowHeight = this.Height;
			settings.WindowX = this.Position.X;
			settings.WindowY = this.Position.Y;
		}

		this.DockFactory?.SaveProportions();
		settings.Save();
	}

	/// <summary>
	/// Brings the preview forward (shown, unpinned, its tab chosen, its window activated) and gives
	/// it the keyboard
	/// </summary>
	public void RevealPreview()
	{
		this.DockFactory?.RevealPreview();

		// Shown again or floated, it is made anew: focused once it is in its window
		if (PreviewView.Current is { } view && TopLevel.GetTopLevel(view) is not null) Dispatcher.UIThread.Post(() => FocusPreview(view), DispatcherPriority.Loaded);
		else this._focusPreviewWhenShown = true;
	}

	private Boolean _focusPreviewWhenShown;

	protected override void OnClosed(EventArgs e)
	{
		PreviewView.Attached -= this.OnPreviewAttached;
		base.OnClosed(e);
	}

	private void OnPreviewAttached(PreviewView view)
	{
		if (!this._focusPreviewWhenShown) return;

		this._focusPreviewWhenShown = false;
		Dispatcher.UIThread.Post(() => FocusPreview(view), DispatcherPriority.Loaded);
	}

	/// <summary>
	/// Gives the preview the keyboard, its window first (focus goes only to an active window)
	/// </summary>
	private static void FocusPreview(PreviewView view)
	{
		if (TopLevel.GetTopLevel(view) is Window window) window.Activate();
		view.Focus();
	}

	private void OnShowExplorerMenu(Object? sender, EventArgs e) => this.TogglePane(explorer: true);
	private void OnShowPreviewMenu(Object? sender, EventArgs e) => this.TogglePane(explorer: false);

	private void TogglePane(Boolean explorer)
	{
		if (this.DockFactory is not { } factory) return;

		factory.TogglePane(explorer);
	}

	private void UpdatePaneMenus()
	{
		if (this.DockFactory is not { } factory) return;

		if (FindMenuItem("Show Explorer") is { } explorer) explorer.IsChecked = factory.ShowExplorer;
		if (FindMenuItem("Show Preview") is { } preview) preview.IsChecked = factory.ShowPreview;
	}

	#endregion

	#region Menus and shortcuts

	private NativeMenuItem? FindMenuItem(String header) => NativeMenu.GetMenu(this) is { } menu ? Find(menu, header) : null;

	private static NativeMenuItem? Find(NativeMenu menu, String header)
	{
		foreach (var item in menu.Items.OfType<NativeMenuItem>())
		{
			if (item.Header == header) return item;
			if (item.Menu is { } sub && Find(sub, header) is { } found) return found;
		}

		return null;
	}

	private void SetUpShortcuts()
	{
		var mac = OperatingSystem.IsMacOS();
		var cmd = Command;

		void Add(String menu, Key key, KeyModifiers modifiers, Action run, String description)
		{
			var gesture = new KeyGesture(key, modifiers);
			this._shortcuts.Add((gesture, run, menu, description));
			if (FindMenuItem(menu) is { } item && item.Gesture == null) item.Gesture = gesture;
		}

		Add("Open…", Key.O, cmd, () => _ = this.PickAndOpenAsync(), "Open a .p4k, .dcb or other archive");
		Add("Export…", Key.E, cmd, () => _ = this.ExportAsync(this.ExportButton), "Export the selection (models offer formats)");
		if (mac) Add("Quit", Key.Q, cmd, this.Close, "Quit");
		Add("Copy Path", Key.C, cmd | (mac ? KeyModifiers.Alt : KeyModifiers.Shift), () => _ = this.CopyAsync(path: true), "Copy the selected file's archive path");
		Add("Find…", Key.F, cmd, () => { if (this._viewModel != null) this._viewModel.SearchThisFolder = false; this.FocusSearch(); }, "Search the archive");
		Add("Find in This Folder…", Key.F, cmd | KeyModifiers.Shift, () => { if (this._viewModel != null) this._viewModel.SearchThisFolder = true; this.FocusSearch(); }, "Search this folder and below");
		Add("Filter This Folder…", Key.F, cmd | KeyModifiers.Alt, () => FilesView.Current?.FocusFilter(), "Filter the list by name");
		Add("Go to Path…", Key.L, cmd, this.EditAddress, "Type a path");

		if (mac)
		{
			Add("Back", Key.OemOpenBrackets, cmd, () => this.Run(this._viewModel?.BackCommand), "Back");
			Add("Forward", Key.OemCloseBrackets, cmd, () => this.Run(this._viewModel?.ForwardCommand), "Forward");
			Add("Enclosing Folder", Key.Up, cmd, () => this.Run(this._viewModel?.UpCommand), "Enclosing folder");
			Add("Archive Root", Key.Up, cmd | KeyModifiers.Shift, () => this.Run(this._viewModel?.GoToRootCommand), "The archive's root");
			Add("Show in Folder", Key.R, cmd, this.ShowInFolder, "Show a search result in its folder");
		}
		else
		{
			Add("Back", Key.Left, KeyModifiers.Alt, () => this.Run(this._viewModel?.BackCommand), "Back");
			Add("Forward", Key.Right, KeyModifiers.Alt, () => this.Run(this._viewModel?.ForwardCommand), "Forward");
			Add("Enclosing Folder", Key.Up, KeyModifiers.Alt, () => this.Run(this._viewModel?.UpCommand), "Enclosing folder");
			Add("Archive Root", Key.Home, KeyModifiers.Alt, () => this.Run(this._viewModel?.GoToRootCommand), "The archive's root");
			Add("Show in Folder", Key.R, cmd, this.ShowInFolder, "Show a search result in its folder");
		}

		Add("Reset Camera", Key.D0, cmd, this.ResetCamera, "Reset the 3D view");
		Add("Show as Hex", Key.H, cmd | KeyModifiers.Shift, () => this._viewModel?.Preview.ToggleHexCommand.Execute(null), "Show the selected file's bytes, or its preview again");
		Add("Show Explorer", Key.D1, cmd | KeyModifiers.Alt, () => this.TogglePane(explorer: true), "Show or hide the explorer");
		Add("Show Preview", Key.D2, cmd | KeyModifiers.Alt, () => this.TogglePane(explorer: false), "Show or hide the preview");

		this.BackButton[ToolTip.TipProperty] = $"Back ({(mac ? "⌘[" : "Alt+Left")})";
		this.ForwardButton[ToolTip.TipProperty] = $"Forward ({(mac ? "⌘]" : "Alt+Right")})";
		this.UpButton[ToolTip.TipProperty] = $"Enclosing folder ({(mac ? "⌘↑" : "Alt+Up")} or Backspace)";
		this.ExportButton[ToolTip.TipProperty] = $"Export the selected items, or this folder ({CommandText}E). A model offers its related files and formats for Blender, Unreal, Unity and Godot.";
		this.SearchBox.PlaceholderText = $"Search ({CommandText}F) · ext:dds type:model";
		this.SearchBox[ToolTip.TipProperty] = SearchHelp;
	}

	private void Run(System.Windows.Input.ICommand? command)
	{
		if (command?.CanExecute(null) == true) command.Execute(null);
	}

	protected override void OnKeyDown(KeyEventArgs e)
	{
		base.OnKeyDown(e);
		if (e.Handled) return;

		// The macOS menu bar handles its own key equivalents
		if (OperatingSystem.IsMacOS() && NativeMenu.GetIsNativeMenuExported(this)) return;
		this.HandleShortcut(e);
	}

	/// <summary>
	/// Runs the window's shortcut for a key, if it has one (also for keys pressed in floating panes,
	/// which have no menu of their own)
	/// </summary>
	public void HandleShortcut(KeyEventArgs e)
	{
		if (e.Handled) return;

		foreach (var (gesture, run, _, _) in this._shortcuts)
		{
			if (!gesture.Matches(e)) continue;

			// Text boxes keep their own editing keys (Ctrl+Alt is AltGr on Windows keyboards)
			if (e.Source is TextBox && (gesture.KeyModifiers is KeyModifiers.Alt or KeyModifiers.None || gesture.KeyModifiers.HasFlag(KeyModifiers.Control | KeyModifiers.Alt))) continue;

			e.Handled = true;
			run();
			return;
		}
	}

	private void OnOpenMenu(Object? sender, EventArgs e) => _ = this.PickAndOpenAsync();
	private void OnExportMenu(Object? sender, EventArgs e) => _ = this.ExportAsync(this.ExportButton);
	private void OnQuitMenu(Object? sender, EventArgs e) => this.Close();
	private void OnResetLayoutMenu(Object? sender, EventArgs e) => this.ResetLayout();
	private void OnCopyPathMenu(Object? sender, EventArgs e) => _ = this.CopyAsync(path: true);
	private void OnCopyNameMenu(Object? sender, EventArgs e) => _ = this.CopyAsync(path: false);
	private void OnFindMenu(Object? sender, EventArgs e)
	{
		if (this._viewModel != null) this._viewModel.SearchThisFolder = false;
		this.FocusSearch();
	}
	private void OnFindInFolderMenu(Object? sender, EventArgs e)
	{
		if (this._viewModel != null) this._viewModel.SearchThisFolder = true;
		this.FocusSearch();
	}

	private void OnFilterMenu(Object? sender, EventArgs e) => FilesView.Current?.FocusFilter();
	private void OnGoToPathMenu(Object? sender, EventArgs e) => this.EditAddress();
	private void OnShowInFolderMenu(Object? sender, EventArgs e) => this.ShowInFolder();
	private void OnResetCameraMenu(Object? sender, EventArgs e) => this.ResetCamera();

	private void ResetCamera() => PreviewView.Current?.ResetCamera();

	private void ShowInFolder()
	{
		if (this._viewModel?.SelectedItem?.Node is VfsFile { Parent: { } folder } file) this._viewModel.Navigate(folder, select: file);
	}

	private void OnShortcutsMenu(Object? sender, EventArgs e)
	{
		var lines = this._shortcuts.Select(s => $"{Describe(s.Gesture),-18} {s.Description}").ToList();
		lines.Add(String.Empty);
		lines.Add("File list");
		lines.Add($"{"Enter",-18} Open a folder or container; show a search result in its folder");
		lines.Add($"{"Right / Left",-18} Show or hide a file's related files");
		lines.Add($"{"Backspace",-18} Enclosing folder");
		lines.Add($"{"Esc",-18} Clear the search or filter");
		lines.Add(String.Empty);
		lines.Add("Preview");
		lines.Add($"{"Space",-18} Play or pause a sound");
		lines.Add($"{"1 / 2 / 3",-18} Textured, solid or wireframe (3D view)");
		lines.Add($"{"F or Home",-18} Reset the camera (3D view), fit the image");
		lines.Add($"{"O",-18} Auto-orbit on or off (3D view)");
		lines.Add($"{"+ / -",-18} Zoom an image");
		lines.Add($"{CommandText + "F",-18} Find in text (when the text has focus)");
		lines.Add(String.Empty);
		lines.Add("3D view: drag to orbit, right-drag (or Shift-drag) to pan, scroll to zoom, double-click to reset.");
		_ = Dialogs.ShowTextAsync(this, "Keyboard Shortcuts", String.Join("\n", lines));
	}

	private static String Describe(KeyGesture gesture)
	{
		if (!OperatingSystem.IsMacOS()) return gesture.ToString();

		var text = String.Empty;
		if (gesture.KeyModifiers.HasFlag(KeyModifiers.Control)) text += "⌃";
		if (gesture.KeyModifiers.HasFlag(KeyModifiers.Alt)) text += "⌥";
		if (gesture.KeyModifiers.HasFlag(KeyModifiers.Shift)) text += "⇧";
		if (gesture.KeyModifiers.HasFlag(KeyModifiers.Meta)) text += "⌘";
		return text + gesture.Key switch
		{
			Key.OemOpenBrackets => "[",
			Key.OemCloseBrackets => "]",
			Key.Up => "↑",
			Key.D0 => "0",
			Key.D1 => "1",
			Key.D2 => "2",
			_ => gesture.Key.ToString(),
		};
	}

	public static readonly String SearchHelp = """
		Search finds files whose path contains every word, in any order.
		  ext:dds or *.dds     only that extension (ext:cga,cgf for several)
		  type:model           models; also texture, image, audio, material, xml, flash, animation, container, font
		  This folder          search the current folder and below it only
		Examples: "gladius type:model", "ext:wem ship", "aegs mtl"
		""";

	private void OnSearchHelpMenu(Object? sender, EventArgs e) => _ = Dialogs.ShowTextAsync(this, "Search Syntax", SearchHelp);

	private void OnRecentFilesChanged(Object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => this.UpdateRecentMenu();

	private void UpdateRecentMenu()
	{
		if (FindMenuItem("Open Recent") is not { } recent) return;

		var menu = recent.Menu ??= new NativeMenu();
		menu.Items.Clear();

		foreach (var path in this._viewModel?.RecentFiles ?? (IEnumerable<String>)Array.Empty<String>())
		{
			// Underscores would be taken as access keys
			var item = new NativeMenuItem(path.Replace("_", "__"));
			item.Click += (_, _) => _ = this._viewModel!.OpenRecentCommand.ExecuteAsync(path);
			menu.Items.Add(item);
		}

		if (menu.Items.Count == 0) menu.Items.Add(new NativeMenuItem("No recent files") { IsEnabled = false });
		else
		{
			menu.Items.Add(new NativeMenuItemSeparator());
			var clear = new NativeMenuItem("Clear Menu");
			clear.Click += (_, _) =>
			{
				if (this._viewModel?.Settings is { } settings) { settings.RecentFiles.Clear(); settings.Save(); }
				this._viewModel?.RecentFiles.Clear();
			};
			menu.Items.Add(clear);
		}
	}

	#endregion

	#region Address bar and search

	private void SetUpAddressBar()
	{
		this.AddressBox.IsVisible = false;
		this.AddressBox.AsyncPopulator = async (text, token) =>
		{
			var viewModel = this._viewModel;
			if (viewModel == null) return Array.Empty<Object>();
			return await Task.Run(() => viewModel.CompleteAddress(text).Cast<Object>().ToList(), token);
		};

		// Clicking the breadcrumb bar (not a segment) edits the path
		this.Breadcrumbs.PointerPressed += (_, e) =>
		{
			if (e.Source is not Button && !(e.Source is Visual v && v.FindAncestorOfType<Button>() != null)) this.EditAddress();
		};

		this.AddressBox.AddHandler(KeyDownEvent, async (_, e) =>
		{
			if (this._viewModel == null) return;

			switch (e.Key)
			{
				case Key.Enter when !this.AddressBox.IsDropDownOpen || this.AddressBox.SelectedItem == null:
					e.Handled = true;
					await this._viewModel.GoToAddressAsync();
					if (!this._viewModel.AddressInvalid) this.EndEditAddress();
					break;

				case Key.Escape when !this.AddressBox.IsDropDownOpen:
					e.Handled = true;
					this._viewModel.RevertAddress();
					this.EndEditAddress();
					break;
			}
		}, RoutingStrategies.Tunnel);

		// A chosen completion goes there straight away
		this.AddressBox.DropDownClosed += async (_, _) =>
		{
			if (this._viewModel == null || this.AddressBox.SelectedItem is not String chosen) return;
			this.AddressBox.SelectedItem = null;
			this._viewModel.AddressText = chosen;
			if (!chosen.EndsWith('/')) { await this._viewModel.GoToAddressAsync(); this.EndEditAddress(); }
		};

		this.AddressBox.LostFocus += (_, _) =>
		{
			if (this.AddressBox.IsKeyboardFocusWithin || this.AddressBox.IsDropDownOpen) return;
			if (this._viewModel is { AddressInvalid: false }) this._viewModel.RevertAddress();
			if (this._viewModel is { AddressInvalid: false }) this.EndEditAddress();
		};
	}

	/// <summary>
	/// Shows the path box in place of the breadcrumbs, with the path selected
	/// </summary>
	public void EditAddress()
	{
		if (this._viewModel?.HasRoot != true) return;

		this.Breadcrumbs.IsVisible = false;
		this.AddressBox.IsVisible = true;
		Dispatcher.UIThread.Post(() =>
		{
			this.AddressBox.Focus();
			if (this.AddressBox.FindDescendantOfType<TextBox>() is { } box) box.SelectAll();
		}, DispatcherPriority.Input);
	}

	private void EndEditAddress()
	{
		this.AddressBox.IsVisible = false;
		this.Breadcrumbs.IsVisible = true;
	}

	private void SetUpSearchBox()
	{
		this.SearchBox.AddHandler(KeyDownEvent, (_, e) =>
		{
			switch (e.Key)
			{
				case Key.Escape:
					e.Handled = true;
					this._viewModel?.ClearSearch();
					FilesView.Current?.FocusList();
					break;

				// Down or Enter moves into the results, on the first
				case Key.Down or Key.Enter when this._viewModel is { Items.Count: > 0 } vm:
					e.Handled = true;
					vm.SelectedItem ??= vm.Items[0];
					FilesView.Current?.FocusList();
					break;
			}
		}, RoutingStrategies.Tunnel);
	}

	private void FocusSearch()
	{
		this.SearchBox.Focus();
		this.SearchBox.SelectAll();
	}

	#endregion

	#region Export

	/// <summary>
	/// Models get their export choices (one or several); other files are exported as stored, and with
	/// nothing selected the whole folder is, after asking
	/// </summary>
	public async Task ExportAsync(Control anchor, IReadOnlyList<ItemViewModel>? items = null)
	{
		if (this._viewModel is not { HasRoot: true }) return;

		items ??= this._viewModel.SelectedItems.Count > 0 ? this._viewModel.SelectedItems
			: this._viewModel.SelectedItem is { } selected ? new[] { selected } : Array.Empty<ItemViewModel>();

		if (this._viewModel.IsExporting)
		{
			this._viewModel.Notify("An export is already running: wait for it to finish, or cancel it first", isError: true);
			return;
		}

		// Search results with nothing selected: the results, not the folder behind them
		if (items.Count == 0 && this._viewModel.IsSearchMode)
		{
			var results = this._viewModel.Items.Where(i => !i.IsNested).ToList();
			if (results.Count == 0) return;

			var answer = await Dialogs.AskAsync(this, "Export results", $"Nothing is selected. Export all {results.Count:N0} search results (with their related files)?", "Export Results…", "Cancel");
			if (answer != "Export Results…") return;
			items = results;
		}

		var models = items.Select(i => i.Node).OfType<VfsFile>().Where(f => MainWindowViewModel.IsModel(f) || MainWindowViewModel.IsAnimation(f)).ToList();
		if (models.Count > 0 && models.Count == items.Count)
		{
			this.ModelExportMenu(models).ShowAt(anchor);
			return;
		}

		if (items.Count == 0 && this._viewModel.CurrentFolder is { } folder)
		{
			var what = folder.Parent == null ? $"the whole of {folder.Name}" : $"\"{folder.Name}\"";
			var answer = await Dialogs.AskAsync(this, "Export folder",
				$"Nothing is selected. Export {what}: its {folder.Folders.Count:N0} folders and {folder.FileCount:N0} files, and everything inside them?",
				"Export Folder…", "Cancel");
			if (answer != "Export Folder…") return;
		}

		await this.PickAndExportAsync(items);
	}

	/// <summary>
	/// The export choices for models: as stored, with related files, or glTF for a 3D tool
	/// </summary>
	public MenuFlyout ModelExportMenu(IReadOnlyList<VfsFile> files)
	{
		var single = files.Count == 1 ? files[0] : null;
		var name = single != null ? Path.GetFileNameWithoutExtension(single.Name) : null;
		var preview = this._viewModel!.Preview;

		MenuItem Item(String header, String tip, ModelExportKind kind, String type) => new MenuItem
		{
			Header = single != null ? header : header.Replace("…", " (each)…"),
			Command = new CommunityToolkit.Mvvm.Input.AsyncRelayCommand(() => this.SaveModelsAsync(files, kind, type)),
			[ToolTip.TipProperty] = tip,
		};

		var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };

		// What the export will look like
		var shownVariant = single != null && preview.Model is { } shown && shown.Source == single.FullPath ? shown.Variant : null;
		var about = single != null ? $"{single.Name}{(shownVariant != null ? $" · paint: {shownVariant.Name}" : String.Empty)}" : $"{files.Count:N0} models";
		menu.Items.Add(new MenuItem { Header = new TextBlock { Text = about }, IsEnabled = false });
		menu.Items.Add(new Separator());

		var animationFiles = files.All(MainWindowViewModel.IsAnimation);
		menu.Items.Add(Item("Raw file…", "The file exactly as stored in the archive", ModelExportKind.Raw, animationFiles ? "Animation" : "Model"));
		if (!animationFiles) menu.Items.Add(Item("Raw file + related files (.zip)…", "The model, its geometry and levels of detail, its materials and every texture they use, with their archive paths", ModelExportKind.Zip, "Zip archive"));
		menu.Items.Add(new Separator());
		menu.Items.Add(Item("Blender (.glb)…", "glTF 2.0, textures included: File > Import > glTF 2.0", ModelExportKind.Blender, "glTF binary"));
		menu.Items.Add(Item("Unreal Engine (.gltf + textures)…", "glTF 2.0 with its textures beside it: drag into the Content Browser (Unreal 5 imports glTF natively)", ModelExportKind.Unreal, "glTF"));
		menu.Items.Add(Item("Unity (.glb, needs glTFast)…", "glTF 2.0, textures included: import with Unity's glTFast package (com.unity.cloud.gltfast)", ModelExportKind.Unity, "glTF binary"));
		menu.Items.Add(Item("Godot (.glb)…", "glTF 2.0, textures included: drop into the project (Godot imports glTF natively)", ModelExportKind.Godot, "glTF binary"));
		menu.Items.Add(new Separator());

		var loadout = new MenuItem
		{
			Header = "Include default loadout",
			ToggleType = MenuItemToggleType.CheckBox,
			IsChecked = preview.IncludeLoadout,
			StaysOpenOnClick = true,
			[ToolTip.TipProperty] = "Fit ships and vehicles with their default thrusters, seats, weapons and other parts (also View > Include Default Loadout)",
		};
		loadout.Click += (_, _) => preview.IncludeLoadout = !preview.IncludeLoadout;
		menu.Items.Add(loadout);

		var interiors = new MenuItem
		{
			Header = "Include interiors",
			ToggleType = MenuItemToggleType.CheckBox,
			IsChecked = preview.IncludeInteriors,
			StaysOpenOnClick = true,
			[ToolTip.TipProperty] = "Put ships' interiors, hangars and bays in place (their object containers). Large ships make large files.",
		};
		interiors.Click += (_, _) => preview.IncludeInteriors = !preview.IncludeInteriors;
		menu.Items.Add(interiors);

		var animations = new MenuItem
		{
			Header = "Include animations",
			ToggleType = MenuItemToggleType.CheckBox,
			IsChecked = preview.ExportAnimations || animationFiles,
			IsEnabled = !animationFiles,
			StaysOpenOnClick = true,
			[ToolTip.TipProperty] = "Rig the model and put in every animation it has (the game's actions, such as Canopy · Open, then each clip), baked at 30 fps; their sounds go beside it as .wav files. Animation files always export their clips.",
		};
		animations.Click += (_, _) => preview.ExportAnimations = !preview.ExportAnimations;
		menu.Items.Add(animations);

		return menu;
	}

	/// <summary>
	/// Exports the composer's timeline as one animation on the model shown (glTF, with its sound)
	/// </summary>
	public async Task ExportCompositionAsync()
	{
		if (this._viewModel?.Preview is not { ModelFile: { } file } preview || preview.CompositionForExport() is not { } composition) return;

		var target = await this.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
		{
			Title = "Export the composition",
			SuggestedFileName = $"{Path.GetFileNameWithoutExtension(file.Name)} composition.glb",
			DefaultExtension = "glb",
			FileTypeChoices = new[] { new FilePickerFileType("glTF binary") { Patterns = new[] { "*.glb" } }, new FilePickerFileType("glTF") { Patterns = new[] { "*.gltf" } } },
		});
		if (target?.TryGetLocalPath() is not { } path) return;

		var kind = Path.GetExtension(path).Equals(".gltf", StringComparison.OrdinalIgnoreCase) ? ModelExportKind.Unreal : ModelExportKind.Blender;
		await this._viewModel.ExportModelAsync(file, kind, path, composition);
	}

	private async Task SaveModelsAsync(IReadOnlyList<VfsFile> files, ModelExportKind kind, String type)
	{
		if (this._viewModel == null) return;

		if (files.Count > 1)
		{
			var folders = await this.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = $"Export {files.Count:N0} models to…" });
			if (folders.FirstOrDefault()?.TryGetLocalPath() is { } folder) await this._viewModel.ExportModelsAsync(files, kind, folder);
			return;
		}

		var file = files[0];
		var extension = MainWindowViewModel.ExportExtension(kind, file);
		var target = await this.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
		{
			Title = $"Export {file.Name}",
			SuggestedFileName = Path.GetFileNameWithoutExtension(file.Name) + extension,
			DefaultExtension = extension.TrimStart('.'),
			FileTypeChoices = new[] { new FilePickerFileType(type) { Patterns = new[] { "*" + extension } } },
		});

		var path = target?.TryGetLocalPath();
		if (path != null) await this._viewModel.ExportModelAsync(file, kind, path);
	}

	private async Task PickAndExportAsync(IReadOnlyList<ItemViewModel> items)
	{
		if (this._viewModel == null) return;
		if (this._viewModel.IsExporting)
		{
			this._viewModel.Notify("An export is already running: wait for it to finish, or cancel it first", isError: true);
			return;
		}

		var what = items.Count switch
		{
			0 => $"\"{this._viewModel.CurrentFolder?.Name}\"",
			1 => $"\"{items[0].Name}\"",
			_ => $"{items.Count:N0} items",
		};

		var folders = await this.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
		{
			Title = $"Export {what} to…",
			AllowMultiple = false,
		});

		var target = folders.FirstOrDefault()?.TryGetLocalPath();
		if (target == null) return;

		var request = new ExtractRequest(items, target);
		if (this._viewModel.ExtractCommand.CanExecute(request)) await this._viewModel.ExtractCommand.ExecuteAsync(request);
	}

	#endregion

	#region Context menus, clipboard, reveal

	/// <summary>
	/// The right-click menu for rows of the file list (or the selection they are part of)
	/// </summary>
	public ContextMenu ContextMenuFor(IReadOnlyList<ItemViewModel> items, Control anchor)
	{
		var menu = new ContextMenu();
		if (this._viewModel == null || items.Count == 0) return menu;

		var first = items[0];
		var vm = this._viewModel;

		MenuItem Item(String header, Action run, String? gesture = null, Boolean enabled = true)
		{
			var item = new MenuItem { Header = header, IsEnabled = enabled, InputGesture = gesture != null ? KeyGesture.Parse(gesture) : null };
			item.Click += (_, _) => run();
			return item;
		}

		if (items.Count == 1 && first.Node is VfsFolder or VfsFile { IsContainer: true })
		{
			menu.Items.Add(Item("Open", () => _ = vm.OpenItemAsync(first)));
		}

		if (vm.IsSearchMode && items.Count == 1 && first.Node is VfsFile { Parent: { } parent } result)
		{
			menu.Items.Add(Item("Show in Folder", () => vm.Navigate(parent, select: result)));
		}

		if (items.Count == 1 && first.HasCompanions)
		{
			menu.Items.Add(Item(first.IsExpanded ? "Hide Related Files" : "Show Related Files", () => first.IsExpanded = !first.IsExpanded));
		}

		if (menu.Items.Count > 0) menu.Items.Add(new Separator());

		var models = items.Select(i => i.Node).OfType<VfsFile>().Where(MainWindowViewModel.IsModel).ToList();
		if (models.Count > 0 && models.Count == items.Count)
		{
			var export = new MenuItem { Header = items.Count == 1 ? "Export As" : $"Export {items.Count:N0} Models As" };
			foreach (var entry in this.ModelExportMenu(models).Items) export.Items.Add(entry);
			menu.Items.Add(export);
		}

		menu.Items.Add(Item(items.Count == 1 ? "Export…" : $"Export {items.Count:N0} Items…", () => _ = this.PickAndExportAsync(items)));
		if (items.Count == 1 && first.Node is VfsFile)
		{
			menu.Items.Add(Item("Show as Hex", () =>
			{
				if (vm.SelectedItem != first) vm.SelectedItem = first;
				Dispatcher.UIThread.Post(() => _ = vm.Preview.ShowAsHexAsync(), DispatcherPriority.Background);
			}));
		}
		menu.Items.Add(new Separator());
		menu.Items.Add(Item(items.Count == 1 ? "Copy Path" : "Copy Paths", () => _ = this.SetClipboardAsync(String.Join("\n", items.Select(i => i.Node.FullPath)))));
		menu.Items.Add(Item(items.Count == 1 ? "Copy Name" : "Copy Names", () => _ = this.SetClipboardAsync(String.Join("\n", items.Select(i => i.Name)))));

		return menu;
	}

	/// <summary>
	/// The right-click menu for the explorer tree
	/// </summary>
	public ContextMenu ContextMenuForNode(FolderNodeViewModel node)
	{
		var menu = new ContextMenu();
		if (this._viewModel == null) return menu;

		var vm = this._viewModel;
		VfsNode? target = (VfsNode?)node.Folder ?? (VfsNode?)node.File ?? node.Container;

		MenuItem Item(String header, Action run)
		{
			var item = new MenuItem { Header = header };
			item.Click += (_, _) => run();
			return item;
		}

		menu.Items.Add(Item("Open", () => vm.SelectedNode = node));
		if (node.HasChildren) menu.Items.Add(Item(node.IsExpanded ? "Collapse" : "Expand", () => node.IsExpanded = !node.IsExpanded));
		menu.Items.Add(new Separator());

		if (target != null)
		{
			var item = new ItemViewModel(target);
			if (target is VfsFile file && MainWindowViewModel.IsModel(file))
			{
				var export = new MenuItem { Header = "Export As" };
				foreach (var entry in this.ModelExportMenu(new[] { file }).Items) export.Items.Add(entry);
				menu.Items.Add(export);
			}

			menu.Items.Add(Item("Export…", () => _ = this.PickAndExportAsync(new[] { item })));
			if (target is VfsFolder folder)
			{
				menu.Items.Add(Item("Find in This Folder…", () =>
				{
					vm.Navigate(folder);
					vm.SearchThisFolder = true;
					this.FocusSearch();
				}));
			}

			menu.Items.Add(new Separator());
			menu.Items.Add(Item("Copy Path", () => _ = this.SetClipboardAsync(target.FullPath)));
			menu.Items.Add(Item("Copy Name", () => _ = this.SetClipboardAsync(target.Name)));
		}

		return menu;
	}

	private async Task CopyAsync(Boolean path)
	{
		if (this._viewModel == null) return;

		var items = this._viewModel.SelectedItems.Count > 0 ? this._viewModel.SelectedItems
			: this._viewModel.SelectedItem is { } one ? new[] { one } : Array.Empty<ItemViewModel>();
		var text = items.Count > 0
			? String.Join("\n", items.Select(i => path ? i.Node.FullPath : i.Name))
			: path ? this._viewModel.CurrentFolder?.FullPath : this._viewModel.CurrentFolder?.Name;

		if (text != null) await this.SetClipboardAsync(text);
	}

	public async Task SetClipboardAsync(String text)
	{
		if (this.Clipboard is not { } clipboard) return;

		await clipboard.SetTextAsync(text);
		if (this._viewModel != null) this._viewModel.StatusText = text.Contains('\n') ? $"Copied {text.Count(c => c == '\n') + 1:N0} lines" : $"Copied {text}";
	}

	/// <summary>
	/// Goes to a file named in a preview's text
	/// </summary>
	public Task<Boolean> GoToReferenceAsync(String reference) =>
		this._viewModel?.GoToReferenceAsync(reference, this._viewModel.SelectedItem?.Node as VfsFile) ?? Task.FromResult(false);

	/// <summary>
	/// Tells about a result in the notification bar
	/// </summary>
	public void Notify(String text, String? reveal, Boolean isError = false, IReadOnlyList<String>? details = null) => this._viewModel?.Notify(text, isError, reveal, details);

	/// <summary>
	/// Shows a file or folder in Finder / Explorer / the file manager
	/// </summary>
	public static void Reveal(String path)
	{
		try
		{
			if (OperatingSystem.IsMacOS()) Process.Start("open", new[] { "-R", path });
			else if (OperatingSystem.IsWindows()) Process.Start("explorer.exe", $"/select,\"{path}\"");
			else Process.Start("xdg-open", new[] { Directory.Exists(path) ? path : Path.GetDirectoryName(path) ?? path });
		}
		catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
		{
		}
	}

	#endregion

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

	private async void OnDrop(Object? sender, DragEventArgs e)
	{
		this.DropOverlay.IsVisible = false;
		var path = e.DataTransfer.TryGetFiles()?.FirstOrDefault()?.TryGetLocalPath();
		if (path != null && File.Exists(path) && this._viewModel != null) await this._viewModel.OpenAsync(path);
	}
}
