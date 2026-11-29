using Dock.Avalonia.Controls;
using Dock.Model.Controls;
using Dock.Model.Core;
using Dock.Model.Mvvm;
using Dock.Model.Mvvm.Controls;

namespace unp4k.gui.ViewModels;

/// <summary>
/// The folder tree, as a dockable pane
/// </summary>
public sealed class ExplorerTool : Tool
{
	public ExplorerTool(MainWindowViewModel main)
	{
		this.Main = main;
		this.Id = "Explorer";
		this.Title = "P4K Explorer";
		this.CanClose = true;
	}

	public MainWindowViewModel Main { get; }
}

/// <summary>
/// The file list: the main area, always present
/// </summary>
public sealed class FilesDocument : Document
{
	public FilesDocument(MainWindowViewModel main)
	{
		this.Main = main;
		this.Id = "Files";
		this.Title = "Files";
		this.CanClose = false;
		this.CanFloat = false;
		this.CanPin = false;
	}

	public MainWindowViewModel Main { get; }
}

/// <summary>
/// The preview, as a dockable pane
/// </summary>
public sealed class PreviewTool : Tool
{
	public PreviewTool(MainWindowViewModel main)
	{
		this.Main = main;
		this.Id = "Preview";
		this.Title = "Preview";
		this.CanClose = true;
	}

	public MainWindowViewModel Main { get; }
}

/// <summary>
/// Explorer on the left, files in the middle, preview on the right. Explorer and Preview can be
/// dragged to another side, tabbed together, or pulled out into floating windows.
/// </summary>
public sealed class DockFactory : Factory
{
	private readonly MainWindowViewModel _main;

	public DockFactory(MainWindowViewModel main)
	{
		this._main = main;
		this.ShowExplorer = main.Settings?.ShowExplorer ?? true;
		this.ShowPreview = main.Settings?.ShowPreview ?? true;
	}

	public ExplorerTool? Explorer { get; private set; }
	public PreviewTool? Preview { get; private set; }

	/// <summary>
	/// Whether the explorer / preview are in the layout (View > Show Explorer / Show Preview, or
	/// closing their tab)
	/// </summary>
	public Boolean ShowExplorer { get; set; }
	public Boolean ShowPreview { get; set; }

	/// <summary>
	/// A pane was closed (the View menu's ticks follow)
	/// </summary>
	public event Action? PanesChanged;

	private ToolDock? _left;
	private ToolDock? _right;
	private ProportionalDock? _mainDock;

	public override IRootDock CreateLayout()
	{
		var settings = this._main.Settings;
		var explorer = this.Explorer = new ExplorerTool(this._main);
		var files = new FilesDocument(this._main);
		var preview = this.Preview = new PreviewTool(this._main);

		var left = this._left = new ToolDock
		{
			Id = "Left",
			Proportion = settings?.ExplorerProportion is > 0.05 and < 0.8 ? settings.ExplorerProportion.Value : 0.2,
			Alignment = Alignment.Left,
			ActiveDockable = explorer,
			VisibleDockables = this.CreateList<IDockable>(explorer),
		};

		var middle = new DocumentDock
		{
			Id = "Middle",
			IsCollapsable = false,
			CanCreateDocument = false,
			ActiveDockable = files,
			VisibleDockables = this.CreateList<IDockable>(files),
		};

		var right = this._right = new ToolDock
		{
			Id = "Right",
			Proportion = settings?.PreviewProportion is > 0.05 and < 0.8 ? settings.PreviewProportion.Value : 0.33,
			Alignment = Alignment.Right,
			ActiveDockable = preview,
			VisibleDockables = this.CreateList<IDockable>(preview),
		};

		var main = this._mainDock = new ProportionalDock
		{
			Id = "Main",
			Orientation = Orientation.Horizontal,
			VisibleDockables = this.CreateList<IDockable>(),
		};

		if (this.ShowExplorer) { main.VisibleDockables.Add(left); main.VisibleDockables.Add(new ProportionalDockSplitter()); }
		main.VisibleDockables.Add(middle);
		if (this.ShowPreview) { main.VisibleDockables.Add(new ProportionalDockSplitter()); main.VisibleDockables.Add(right); }

		var root = this.CreateRootDock();
		root.Id = "Root";
		root.IsCollapsable = false;
		root.ActiveDockable = main;
		root.DefaultDockable = main;
		root.VisibleDockables = this.CreateList<IDockable>(main);
		return root;
	}

	/// <summary>
	/// Whether the preview is in a floating window of its own (or tabbed into one)
	/// </summary>
	public Boolean IsPreviewFloating => this.PreviewHost() != null;

	/// <summary>
	/// The floating window holding the preview, if it floats
	/// </summary>
	public Avalonia.Controls.Window? PreviewHost()
	{
		if (this.Preview == null) return null;

		foreach (var host in this.HostWindows)
		{
			if (host is Avalonia.Controls.Window window && host.Window?.Layout is IDock root && this.FindDockable(root, d => d == this.Preview) != null) return window;
		}

		return null;
	}

	/// <summary>
	/// Takes the preview out of the main window's layout if it is still there while it floats (one
	/// pane, one place)
	/// </summary>
	public void RemoveStrayPreview()
	{
		if (this.Preview is not { } preview || this.PreviewHost() is null || this._mainDock is not { } main) return;

		foreach (var dock in new IDock?[] { this._right, this._left, main })
		{
			if (dock?.VisibleDockables is { } dockables && dockables.Contains(preview) && preview.Owner != dock) dockables.Remove(preview);
		}
	}

	/// <summary>
	/// Puts the preview's floating window above other windows when Always on Top is on (and only
	/// that window: the others are not)
	/// </summary>
	public void ApplyAlwaysOnTop()
	{
		var preview = this.PreviewHost();

		foreach (var host in this.HostWindows)
		{
			if (host is Avalonia.Controls.Window window) window.Topmost = window == preview && this._main.Preview.AlwaysOnTop;
		}
	}

	// The preview may float out, move between windows or dock back: keep Always on Top on its window
	public override void OnWindowOpened(IDockWindow? window)
	{
		base.OnWindowOpened(window);
		Avalonia.Threading.Dispatcher.UIThread.Post(this.AfterMove);
	}

	public override void OnDockableMoved(IDockable? dockable)
	{
		base.OnDockableMoved(dockable);
		Avalonia.Threading.Dispatcher.UIThread.Post(this.AfterMove);
	}

	public override void OnDockableDocked(IDockable? dockable, DockOperation operation)
	{
		base.OnDockableDocked(dockable, operation);
		Avalonia.Threading.Dispatcher.UIThread.Post(this.AfterMove);
	}

	private void AfterMove()
	{
		this.ApplyAlwaysOnTop();
		this.UpdateWindowTitles();
	}

	/// <summary>
	/// Shows or hides the explorer or the preview where it is, without rebuilding the layout (so
	/// the other panes keep their state: the camera, zoom, scroll)
	/// </summary>
	public void TogglePane(Boolean explorer)
	{
		var tool = explorer ? (Tool?)this.Explorer : this.Preview;
		var home = explorer ? this._left : this._right;
		if (tool == null || home == null || this._mainDock is not { VisibleDockables: { } panes } main) return;

		var shown = explorer ? this.ShowExplorer : this.ShowPreview;
		if (shown)
		{
			if (tool.Owner != null) this.RemoveDockable(tool, true);
			if (!explorer) this._main.Preview.AlwaysOnTop = false;
		}
		else
		{
			// Its dock goes back on its side (it is taken out when emptied), then the pane into it
			if (!panes.Contains(home))
			{
				if (explorer)
				{
					this.InsertDockable(main, new ProportionalDockSplitter(), 0);
					this.InsertDockable(main, home, 0);
				}
				else
				{
					this.AddDockable(main, new ProportionalDockSplitter());
					this.AddDockable(main, home);
				}
			}

			this.AddDockable(home, tool);
			home.ActiveDockable = tool;
		}

		if (explorer) this.ShowExplorer = !shown;
		else this.ShowPreview = !shown;

		this.SaveProportions();
		this.PanesChanged?.Invoke();
	}

	/// <summary>
	/// Remembers the explorer and preview widths
	/// </summary>
	public void SaveProportions()
	{
		if (this._main.Settings is not { } settings) return;

		if (this.ShowExplorer && this._left is { Proportion: > 0 and < 1 } left) settings.ExplorerProportion = left.Proportion;
		if (this.ShowPreview && this._right is { Proportion: > 0 and < 1 } right) settings.PreviewProportion = right.Proportion;
		settings.ShowExplorer = this.ShowExplorer;
		settings.ShowPreview = this.ShowPreview;
		settings.Save();
	}

	// Closing a pane's tab hides it until View > Show … or Reset Layout
	public override void OnDockableClosed(IDockable? dockable)
	{
		base.OnDockableClosed(dockable);
		if (dockable == this.Explorer) this.ShowExplorer = false;
		else if (dockable == this.Preview) { this.ShowPreview = false; this._main.Preview.AlwaysOnTop = false; }
		else return;

		this.SaveProportions();
		this.PanesChanged?.Invoke();
	}

	/// <summary>
	/// Names floating windows after what they hold ("Preview: ship.cga", "P4K Explorer")
	/// </summary>
	public void UpdateWindowTitles()
	{
		foreach (var host in this.HostWindows)
		{
			if (host is not Avalonia.Controls.Window window || host.Window?.Layout is not IDock root) continue;

			var titles = new List<String>();
			if (this.Preview != null && this.FindDockable(root, d => d == this.Preview) != null)
			{
				titles.Add(String.IsNullOrEmpty(this._main.Preview.Title) ? "Preview" : $"Preview: {this._main.Preview.Title}");
			}

			if (this.Explorer != null && this.FindDockable(root, d => d == this.Explorer) != null) titles.Add("P4K Explorer");
			window.Title = titles.Count > 0 ? String.Join(" · ", titles) + " — unp4k" : "unp4k";
		}
	}

	public override void InitLayout(IDockable layout)
	{
		// Floating panes get a window of their own
		this.HostWindowLocator = new Dictionary<String, Func<IHostWindow?>>
		{
			[nameof(IDockWindow)] = () =>
			{
				var window = new HostWindow { Title = "unp4k" };

				// The main window's typeface (a new window would otherwise take the platform default)
				if (unp4k.gui.Views.MainWindow.Current is { } main) window.FontFamily = main.FontFamily;

				// The main window's shortcuts work here too (a floating pane has no menu bar)
				window.KeyDown += (_, e) => unp4k.gui.Views.MainWindow.Current?.HandleShortcut(e);
				return window;
			},
		};

		base.InitLayout(layout);
	}
}
