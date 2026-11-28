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
		this.CanClose = false;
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
		this.CanClose = false;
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

	public DockFactory(MainWindowViewModel main) => this._main = main;

	public ExplorerTool? Explorer { get; private set; }
	public PreviewTool? Preview { get; private set; }

	public override IRootDock CreateLayout()
	{
		var explorer = this.Explorer = new ExplorerTool(this._main);
		var files = new FilesDocument(this._main);
		var preview = this.Preview = new PreviewTool(this._main);

		var left = new ToolDock
		{
			Id = "Left",
			Proportion = 0.2,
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

		var right = new ToolDock
		{
			Id = "Right",
			Proportion = 0.33,
			Alignment = Alignment.Right,
			ActiveDockable = preview,
			VisibleDockables = this.CreateList<IDockable>(preview),
		};

		var main = new ProportionalDock
		{
			Id = "Main",
			Orientation = Orientation.Horizontal,
			VisibleDockables = this.CreateList<IDockable>(left, new ProportionalDockSplitter(), middle, new ProportionalDockSplitter(), right),
		};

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
		Avalonia.Threading.Dispatcher.UIThread.Post(this.ApplyAlwaysOnTop);
	}

	public override void OnDockableMoved(IDockable? dockable)
	{
		base.OnDockableMoved(dockable);
		Avalonia.Threading.Dispatcher.UIThread.Post(this.ApplyAlwaysOnTop);
	}

	public override void OnDockableDocked(IDockable? dockable, DockOperation operation)
	{
		base.OnDockableDocked(dockable, operation);
		Avalonia.Threading.Dispatcher.UIThread.Post(this.ApplyAlwaysOnTop);
	}

	public override void InitLayout(IDockable layout)
	{
		// Floating panes get a window of their own
		this.HostWindowLocator = new Dictionary<String, Func<IHostWindow?>>
		{
			[nameof(IDockWindow)] = () => new HostWindow { Title = "unp4k" },
		};

		base.InitLayout(layout);
	}
}
