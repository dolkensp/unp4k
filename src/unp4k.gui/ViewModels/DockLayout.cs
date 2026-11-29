using Avalonia.VisualTree;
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

	/// <summary>
	/// Every floating window made for this layout that is still open (the dock library forgets a
	/// window once it is emptied, but does not always close it)
	/// </summary>
	private readonly List<HostWindow> _created = new();
	internal IReadOnlyList<HostWindow> OpenWindows => this._created;
	private Int32 _windowNumber;

	/// <summary>
	/// Closes floating windows that hold no pane any more (moved out, or closed): the dock library
	/// stops tracking such a window, but on macOS it can stay open, its stale copy of a pane still
	/// showing (and, bound to the same preview, still updating)
	/// </summary>
	public void CloseEmptyWindows()
	{
		foreach (var window in this._created.ToList())
		{
			var tracked = this.HostWindows.Contains(window);
			var holds = window.Window?.Layout is IDock root && this.FindDockable(root, d => d is Tool) != null;
			if (tracked && holds) continue;

			Log($"window #{window.Tag} {(tracked ? "is empty" : "is no longer tracked")}: closing it");
			window.Close();
		}
	}

	#region Log

	/// <summary>
	/// What the panes do (docked, floated, moved, closed; windows made and closed), written to
	/// dock.log beside the settings, for reproducing layout problems
	/// </summary>
	public static String LogPath { get; } = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "unp4k", "dock.log");

	private static Boolean _logStarted;

	internal static void Log(String text)
	{
		try
		{
			System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(LogPath)!);
			if (!_logStarted)
			{
				_logStarted = true;
				System.IO.File.WriteAllText(LogPath, $"unp4k dock log, {DateTime.Now:yyyy-MM-dd HH:mm:ss}{Environment.NewLine}");
			}

			System.IO.File.AppendAllText(LogPath, $"{DateTime.Now:HH:mm:ss.fff} {text}{Environment.NewLine}");
		}
		catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
		{
		}
	}

	private static String Name(IDockable? dockable) => dockable == null ? "(none)" : $"{dockable.GetType().Name}\"{dockable.Id}\"";

	private String Where(IDockable? dockable)
	{
		if (dockable == null) return "nowhere";

		var chain = new List<String>();
		for (var d = dockable.Owner; d != null; d = d.Owner) chain.Add(d.Id ?? d.GetType().Name);

		var window = this.HostWindows.OfType<HostWindow>().FirstOrDefault(h => h.Window?.Layout is IDock root && this.FindDockable(root, x => x == dockable) != null);
		return $"{String.Join(" < ", chain)}{(window != null ? $" in window #{window.Tag}" : String.Empty)}";
	}

	/// <summary>
	/// The panes now: where the preview and explorer are, and every floating window
	/// </summary>
	public void LogState(String when)
	{
		var windows = String.Join("; ", this._created.Select(w => $"#{w.Tag} {(this.HostWindows.Contains(w) ? "tracked" : "UNTRACKED")} {(w.IsVisible ? "shown" : "hidden")} holds [{(w.Window?.Layout is IDock root ? String.Join(", ", Tools(root)) : String.Empty)}] previews {w.GetVisualDescendants().OfType<unp4k.gui.Views.PreviewView>().Count()}"));
		Log($"  state after {when}: preview at {this.Where(this.Preview)}, explorer at {this.Where(this.Explorer)}, show preview {this.ShowPreview}, windows: {(windows.Length > 0 ? windows : "none")}");

		IEnumerable<String> Tools(IDock dock)
		{
			foreach (var d in dock.VisibleDockables ?? new List<IDockable>())
			{
				if (d is Tool tool) yield return tool.Id;
				else if (d is IDock inner) foreach (var name in Tools(inner)) yield return name;
			}
		}
	}

	public override void OnDockableClosed(IDockable? dockable)
	{
		Log($"closed {Name(dockable)}");
		this.ClosedPane(dockable);
	}

	public override void OnDockableRemoved(IDockable? dockable) { base.OnDockableRemoved(dockable); Log($"removed {Name(dockable)}"); }
	public override void OnDockableAdded(IDockable? dockable) { base.OnDockableAdded(dockable); Log($"added {Name(dockable)} to {Name(dockable?.Owner)}"); }
	public override void OnDockableUndocked(IDockable? dockable, DockOperation operation) { base.OnDockableUndocked(dockable, operation); Log($"undocked {Name(dockable)} ({operation})"); }
	public override void OnDockablePinned(IDockable? dockable) { base.OnDockablePinned(dockable); Log($"pinned {Name(dockable)}"); Avalonia.Threading.Dispatcher.UIThread.Post(this.AfterMove); }
	public override void OnDockableUnpinned(IDockable? dockable) { base.OnDockableUnpinned(dockable); Log($"unpinned {Name(dockable)}"); Avalonia.Threading.Dispatcher.UIThread.Post(this.AfterMove); }
	public override void OnWindowAdded(IDockWindow? window) { base.OnWindowAdded(window); Log($"window added ({window?.Id})"); }
	public override void OnWindowRemoved(IDockWindow? window) { base.OnWindowRemoved(window); Log($"window removed ({window?.Id})"); Avalonia.Threading.Dispatcher.UIThread.Post(this.AfterMove); }
	public override void OnWindowClosed(IDockWindow? window) { base.OnWindowClosed(window); Log($"window closed ({window?.Id})"); Avalonia.Threading.Dispatcher.UIThread.Post(this.AfterMove); }

	#endregion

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
			// A hidden pane is not in its dock (View > Show … puts it there; listed already, it would show twice)
			ActiveDockable = this.ShowExplorer ? explorer : null,
			VisibleDockables = this.ShowExplorer ? this.CreateList<IDockable>(explorer) : this.CreateList<IDockable>(),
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
			ActiveDockable = this.ShowPreview ? preview : null,
			VisibleDockables = this.ShowPreview ? this.CreateList<IDockable>(preview) : this.CreateList<IDockable>(),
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
	/// Brings the preview forward wherever it is: shown if hidden, out of the side bar if pinned
	/// there, its tab chosen, its window activated if it floats
	/// </summary>
	public void RevealPreview()
	{
		if (this.Preview is not { } preview) return;

		Log("revealing the preview");
		if (!this.ShowPreview) this.TogglePane(explorer: false);

		var root = this.FindRoot(preview, _ => true);
		if (root != null && this.IsDockablePinned(preview, root)) this.UnpinDockable(preview);

		if (preview.Owner is IDock owner) owner.ActiveDockable = preview;
		this.SetActiveDockable(preview);
		if (preview.Owner is IDock dock) this.SetFocusedDockable(dock, preview);
		this.PreviewHost()?.Activate();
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
		Log($"window opened ({window?.Id})");
		Avalonia.Threading.Dispatcher.UIThread.Post(this.AfterMove);
	}

	public override void OnDockableMoved(IDockable? dockable)
	{
		base.OnDockableMoved(dockable);
		Log($"moved {Name(dockable)} to {this.Where(dockable)}");
		Avalonia.Threading.Dispatcher.UIThread.Post(this.AfterMove);
	}

	public override void OnDockableDocked(IDockable? dockable, DockOperation operation)
	{
		base.OnDockableDocked(dockable, operation);
		Log($"docked {Name(dockable)} ({operation}) at {this.Where(dockable)}");
		Avalonia.Threading.Dispatcher.UIThread.Post(this.AfterMove);
	}

	private void AfterMove()
	{
		this.CloseEmptyWindows();
		this.ApplyAlwaysOnTop();
		this.UpdateWindowTitles();
		this.LogState("a change");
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
		Log($"View > Show {(explorer ? "Explorer" : "Preview")}: {(shown ? "hiding" : "showing")} it (now at {this.Where(tool)})");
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

			// Once: never a second tab for the same pane
			if (home.VisibleDockables?.Contains(tool) != true) this.AddDockable(home, tool);
			else tool.Owner = home;
			home.ActiveDockable = tool;
		}

		if (explorer) this.ShowExplorer = !shown;
		else this.ShowPreview = !shown;

		this.SaveProportions();
		this.PanesChanged?.Invoke();
		Avalonia.Threading.Dispatcher.UIThread.Post(this.AfterMove);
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
	private void ClosedPane(IDockable? dockable)
	{
		base.OnDockableClosed(dockable);
		Avalonia.Threading.Dispatcher.UIThread.Post(this.AfterMove);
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
				this._created.Add(window);
				var number = ++this._windowNumber;
				window.Tag = number;
				Log($"window #{number} created");
				window.Closed += (_, _) => { this._created.Remove(window); Log($"window #{number} closed"); };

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
