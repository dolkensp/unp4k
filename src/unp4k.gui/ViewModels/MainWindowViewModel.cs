using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using unp4k.archive;
using unp4k.archive.Vfs;

namespace unp4k.gui.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
	/// <summary>
	/// Search results beyond this are not listed
	/// </summary>
	public const Int32 MaxSearchResults = 5000;

	/// <summary>
	/// A place in the history: the folder, what was selected in it, and the search shown (if any)
	/// </summary>
	private sealed record Place(VfsFolder Folder, VfsNode? Selected, String? Search);

	private readonly Stack<Place> _back = new();
	private readonly Stack<Place> _forward = new();

	/// <summary>
	/// Selected when the search results arrive (Back to a search)
	/// </summary>
	private VfsNode? _pendingSelection;

	private Place? Here() => this.CurrentFolder == null ? null : new Place(this.CurrentFolder, this.SelectedItem?.Node, this.IsSearchMode ? this.SearchText : null);
	private readonly DispatcherTimer _memoryTimer;
	private CancellationTokenSource? _listing;
	private CancellationTokenSource? _search;
	private CancellationTokenSource? _busy;
	private Boolean _syncingTree;
	private Boolean _clearingSearch;
	private String _rootStatus = String.Empty;
	private String _sortColumn = "Name";
	private Boolean _sortAscending = true;

	public FolderTreeViewModel Tree { get; } = new();
	public PreviewViewModel Preview { get; } = new();
	public ColumnHeaders Headers { get; } = new();
	public ColumnWidths Columns { get; } = new();

	[ObservableProperty] private VfsFolder? _root;
	[ObservableProperty] private VfsFolder? _currentFolder;
	[ObservableProperty] private FolderNodeViewModel? _selectedNode;
	[ObservableProperty] private IReadOnlyList<ItemViewModel> _items = Array.Empty<ItemViewModel>();

	/// <summary>
	/// The listing without nested companions (<see cref="Items"/> adds those of expanded rows)
	/// </summary>
	private List<ItemViewModel> _topItems = new();
	[ObservableProperty] private ItemViewModel? _selectedItem;

	/// <summary>
	/// Every selected row in the file list (what Extract extracts)
	/// </summary>
	public IReadOnlyList<ItemViewModel> SelectedItems { get; set; } = Array.Empty<ItemViewModel>();
	[ObservableProperty] private String _addressText = String.Empty;
	[ObservableProperty] private String _searchText = String.Empty;
	[ObservableProperty] private Boolean _isSearchMode;
	[ObservableProperty] private String _statusText = "Open a .p4k or .dcb file to start";
	[ObservableProperty] private String _memoryText = String.Empty;
	[ObservableProperty] private Boolean _isBusy;
	[ObservableProperty] private String _busyText = String.Empty;
	[ObservableProperty] private Double _busyProgress;
	[ObservableProperty] private Boolean _busyIsIndeterminate = true;
	[ObservableProperty] private String _title = "unp4k explorer";

	/// <summary>
	/// Convert CryXML and open containers as folders. Off shows and extracts files exactly as stored.
	/// </summary>
	[ObservableProperty] private Boolean _decodeContents = true;

	/// <summary>
	/// Show heap and working set in the status bar (View > Show Memory Usage)
	/// </summary>
	[ObservableProperty] private Boolean _showMemory;

	/// <summary>
	/// What the app remembers between sessions; null (nothing remembered) in tests
	/// </summary>
	public AppSettings? Settings { get; private set; }

	/// <summary>
	/// Recently opened files, newest first (File > Open Recent, the start page)
	/// </summary>
	public ObservableCollection<String> RecentFiles { get; } = new();

	/// <summary>
	/// Star Citizen installs found on this machine (offered on the start page)
	/// </summary>
	[ObservableProperty] private IReadOnlyList<String> _installs = Array.Empty<String>();

	/// <summary>
	/// Why the last file could not be opened, shown on the start page
	/// </summary>
	[ObservableProperty] private String? _openError;

	/// <summary>
	/// The latest result worth telling about: shown in a bar until dismissed or replaced
	/// </summary>
	[ObservableProperty] private Notification? _notification;

	/// <summary>
	/// A search is running
	/// </summary>
	[ObservableProperty] private Boolean _isSearching;

	/// <summary>
	/// Shown over an empty file list: a search with no results, or an empty folder
	/// </summary>
	[ObservableProperty] private String? _emptyText;

	/// <summary>
	/// Shown above the list when search results were capped
	/// </summary>
	[ObservableProperty] private String? _searchBanner;

	/// <summary>
	/// Search the current folder only, not the whole archive
	/// </summary>
	[ObservableProperty] private Boolean _searchThisFolder;

	/// <summary>
	/// The address bar holds a path that was not found
	/// </summary>
	[ObservableProperty] private Boolean _addressInvalid;

	/// <summary>
	/// "3 selected · 12 MB" (empty with one or no selection)
	/// </summary>
	[ObservableProperty] private String _selectionText = String.Empty;

	/// <summary>
	/// Filters the current listing by name (not a search: only this folder, instantly)
	/// </summary>
	[ObservableProperty] private String _filterText = String.Empty;

	public Boolean HasRoot => this.Root != null;

	/// <summary>
	/// Blend the game database (Data/Game2.dcb) into the Data folder, as the game sees them: one
	/// file system (View > Blend Game Database into Data)
	/// </summary>
	[ObservableProperty] private Boolean _blendDatabase;

	/// <summary>
	/// The blended view's root, while the game database is blended in
	/// </summary>
	public OverlayFolder? Overlay { get; private set; }

	/// <summary>
	/// The root shown: the blended view, or the archive itself
	/// </summary>
	public VfsFolder? ViewRoot => (VfsFolder?)this.Overlay ?? this.Root;

	/// <summary>
	/// Shown in the status bar with a busy indicator while the database opens for blending
	/// </summary>
	[ObservableProperty] private String? _blendingText;

	[RelayCommand]
	private void ToggleBlendDatabase() => this.BlendDatabase = !this.BlendDatabase;

	/// <summary>
	/// Game database records name a weak pointer's target by the path of what owns it, rather than
	/// by its struct and place (a little slower: owners are found as they are needed)
	/// </summary>
	[ObservableProperty] private Boolean _weakPointerPaths;

	[RelayCommand]
	private void ToggleWeakPointerPaths() => this.WeakPointerPaths = !this.WeakPointerPaths;

	partial void OnWeakPointerPathsChanged(Boolean value)
	{
		unforge.DataForge.WeakPointerPaths = value;
		if (this.Settings is { } settings) { settings.WeakPointerPaths = value; settings.Save(); }

		// The record shown: again, the new way
		if (this.SelectedItem?.Node is DataForgeRecordFile record) _ = this.Preview.ShowAsync(record, force: true);
	}

	#region Tree filter

	/// <summary>
	/// The kinds of asset the folder tree is narrowed to (the explorer's filter buttons; several can
	/// be on): only folders holding one of them, somewhere beneath, are shown
	/// </summary>
	public AssetKinds TreeFilter
	{
		get => this._treeFilter;
		set
		{
			if (value == this._treeFilter) return;
			this._treeFilter = value;
			this.OnPropertyChanged();
			foreach (var name in new[] { nameof(this.TreeModels), nameof(this.TreeTextures), nameof(this.TreeMaterials), nameof(this.TreeAnimations), nameof(this.TreeAudio), nameof(this.TreeVideo), nameof(this.TreeData), nameof(this.IsTreeFiltered) }) this.OnPropertyChanged(name);
			if (this.Settings is { } settings) { settings.TreeFilter = (Int32)value; settings.Save(); }
			_ = this.ApplyTreeFilterAsync();
		}
	}

	private AssetKinds _treeFilter;

	public Boolean IsTreeFiltered => this._treeFilter != AssetKinds.None;
	public Boolean TreeModels { get => this.HasTreeKind(AssetKinds.Models); set => this.SetTreeKind(AssetKinds.Models, value); }
	public Boolean TreeTextures { get => this.HasTreeKind(AssetKinds.Textures); set => this.SetTreeKind(AssetKinds.Textures, value); }
	public Boolean TreeMaterials { get => this.HasTreeKind(AssetKinds.Materials); set => this.SetTreeKind(AssetKinds.Materials, value); }
	public Boolean TreeAnimations { get => this.HasTreeKind(AssetKinds.Animations); set => this.SetTreeKind(AssetKinds.Animations, value); }
	public Boolean TreeAudio { get => this.HasTreeKind(AssetKinds.Audio); set => this.SetTreeKind(AssetKinds.Audio, value); }
	public Boolean TreeVideo { get => this.HasTreeKind(AssetKinds.Video); set => this.SetTreeKind(AssetKinds.Video, value); }
	public Boolean TreeData { get => this.HasTreeKind(AssetKinds.Data); set => this.SetTreeKind(AssetKinds.Data, value); }

	private Boolean HasTreeKind(AssetKinds kind) => (this._treeFilter & kind) != 0;
	private void SetTreeKind(AssetKinds kind, Boolean on) => this.TreeFilter = on ? this._treeFilter | kind : this._treeFilter & ~kind;

	[RelayCommand]
	private void ClearTreeFilter() => this.TreeFilter = AssetKinds.None;

	private Int32 _treeFilterGeneration;

	/// <summary>
	/// Works out what each folder holds (once per archive, off the UI thread), then narrows the tree
	/// and keeps it on the folder being looked at
	/// </summary>
	internal async Task ApplyTreeFilterAsync()
	{
		var generation = ++this._treeFilterGeneration;
		var kinds = this._treeFilter;

		if (kinds != AssetKinds.None && this.ViewRoot is { } root)
		{
			this.BlendingText = "Finding what each folder holds…";
			try { await BackgroundWork.Shared.Run(() => AssetIndex.Of(root)); }
			finally { if (generation == this._treeFilterGeneration) this.BlendingText = null; }
		}

		if (generation != this._treeFilterGeneration) return;

		this.Tree.Filter(kinds);
		if (this.CurrentFolder is { } current && !this.IsSearchMode) this.SyncTree(current);
	}

	#endregion

	partial void OnBlendDatabaseChanged(Boolean value)
	{
		if (this.Settings is { } settings) { settings.BlendDatabase = value; settings.Save(); }
		if (this.Root != null) _ = this.ApplyBlendAsync();
	}

	/// <summary>
	/// Builds (or removes) the blended view, opening the game database if needed, and shows the
	/// same folder in it
	/// </summary>
	private async Task ApplyBlendAsync()
	{
		var root = this.Root;
		if (root == null) return;

		VfsFolder? database = null;
		if (this.BlendDatabase && this.DecodeContents && root is P4kFolder && root.FindFolder("Data") is { } data && data.FindFile("Game2.dcb") is { IsContainer: true } dcb)
		{
			// Its own wait: other busy tasks (opening a container, a path) must not cancel the blend
			this.BlendingText = "Opening the game database to blend it into Data…";
			try
			{
				var mount = dcb.MountAsync();
				BackgroundWork.Shared.Watch(mount);
				database = await mount;
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				this.BlendingText = null;
				this.Notify($"Could not open the game database to blend it in: {ex.Message}", isError: true);
				this._blendDatabase = false;
				this.OnPropertyChanged(nameof(this.BlendDatabase));
				return;
			}

			this.BlendingText = null;

			// Turned off (or another file opened) while the database opened
			if (this.Root != root || !this.BlendDatabase || !this.DecodeContents) return;
		}

		var current = this.CurrentFolder;
		var selected = this.SelectedItem?.Node;
		this.Overlay = database == null ? null : OverlayFolder.Create(root, new Dictionary<String, VfsFolder> { ["Data"] = database });
		this.OnPropertyChanged(nameof(this.ViewRoot));
		this.Tree.SetRoot(this.ViewRoot!);

		// The same place in the other view
		var target = current switch
		{
			null => this.ViewRoot!,
			OverlayFolder overlay when this.Overlay == null => overlay.Primary ?? overlay.Secondary ?? root,
			_ => current,
		};

		this._back.Clear();
		this._forward.Clear();
		this.Navigate(target, record: false, select: selected);

		if (this.Overlay != null) this.StatusText = "The game database is blended into Data: its records are shown with a database badge";
	}

	/// <summary>
	/// The folder as shown in the current view (its blended counterpart while blending)
	/// </summary>
	private VfsFolder InView(VfsFolder folder) => this.Overlay is { } overlay && folder is not OverlayFolder ? overlay.Find(folder) ?? folder : folder;
	public Boolean HasRecentFiles => this.RecentFiles.Count > 0;
	public Boolean HasInstalls => this.Installs.Count > 0;

	/// <summary>
	/// Applies remembered settings, and remembers changes from now on
	/// </summary>
	public void UseSettings(AppSettings settings)
	{
		this.Settings = settings;
		this.Columns.Load(settings);
		this.DecodeContents = settings.DecodeContents;
		this._blendDatabase = settings.BlendDatabase;
		this._weakPointerPaths = settings.WeakPointerPaths;
		unforge.DataForge.WeakPointerPaths = settings.WeakPointerPaths;
		this._treeFilter = (AssetKinds)settings.TreeFilter & (AssetKinds)127;
		this.Tree.Filter(this._treeFilter);
		this.ShowMemory = settings.ShowMemory;
		this._sortColumn = settings.SortColumn is "Name" or "Location" or "Size" or "Packed" or "Type" or "Modified" ? settings.SortColumn : "Name";
		this._sortAscending = settings.SortAscending;
		this.Headers.Update(this._sortColumn, this._sortAscending);
		this.RecentFiles.Clear();
		foreach (var file in settings.RecentFiles) this.RecentFiles.Add(file);
		this.OnPropertyChanged(nameof(this.HasRecentFiles));
		this.Preview.UseSettings(settings);

		// Looking for installs touches the disk: off the UI thread
		Task.Run(AppSettings.FindInstalls).ContinueWith(t =>
		{
			if (t.IsCompletedSuccessfully) this.Installs = t.Result.Where(p => !this.RecentFiles.Contains(p)).ToList();
		}, TaskScheduler.FromCurrentSynchronizationContext());
	}

	partial void OnInstallsChanged(IReadOnlyList<String> value) => this.OnPropertyChanged(nameof(this.HasInstalls));

	partial void OnShowMemoryChanged(Boolean value)
	{
		if (this.Settings is { } settings) { settings.ShowMemory = value; settings.Save(); }
		this.UpdateMemory();
	}

	[RelayCommand]
	private void ToggleShowMemory() => this.ShowMemory = !this.ShowMemory;

	[RelayCommand]
	private void DismissNotification() => this.Notification = null;

	/// <summary>
	/// Tells about a result in the notification bar (and the status bar)
	/// </summary>
	public void Notify(String text, Boolean isError = false, String? reveal = null, IReadOnlyList<String>? details = null)
	{
		this.StatusText = text;
		this.Notification = new Notification(text, isError, reveal, details ?? Array.Empty<String>());
	}

	[RelayCommand]
	private async Task OpenRecentAsync(String path)
	{
		if (!File.Exists(path))
		{
			this.OpenError = $"{path} is no longer there";
			if (this.Root != null) this.Notify(this.OpenError, isError: true);
			this.RecentFiles.Remove(path);
			this.Settings?.RecentFiles.Remove(path);
			this.Settings?.Save();
			this.OnPropertyChanged(nameof(this.HasRecentFiles));
			return;
		}

		await this.OpenAsync(path);
	}

	public MainWindowViewModel()
	{
		this.Tree.OpenContainerAsync = this.MountAsync;
		this._memoryTimer = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) => this.UpdateMemory());
		this._memoryTimer.Start();
		this.UpdateMemory();
	}

	private void UpdateMemory()
	{
		if (!this.ShowMemory)
		{
			this.MemoryText = String.Empty;
			return;
		}

		using var process = Process.GetCurrentProcess();
		this.MemoryText = $"Heap {ItemViewModel.FormatSize(GC.GetTotalMemory(false))} · Working set {ItemViewModel.FormatSize(process.WorkingSet64)}";
	}

	#region Opening

	public async Task OpenAsync(String path)
	{
		var cancellation = this.BeginBusy($"Opening {Path.GetFileName(path)}…");

		try
		{
			var stopwatch = Stopwatch.StartNew();
			var filter = this._treeFilter;
			var root = await Task.Run(() =>
			{
				var opened = VfsOpen.OpenFile(path);

				// The tree is narrowed to kinds of asset: find what each folder holds here, not on the UI thread
				if (filter != AssetKinds.None) AssetIndex.Of(opened);
				return opened;
			}, cancellation.Token);

			// Cancelled (or another file chosen) while it opened: this one is not wanted
			if (cancellation.IsCancellationRequested)
			{
				VfsOpen.Close(root);
				throw new OperationCanceledException();
			}
			var elapsed = stopwatch.Elapsed;

			this.CloseRoot();

			this.Root = root;
			this.Title = $"{root.Name} — unp4k explorer";
			if (VfsOpen.GetOptions(root) is { } options) options.Decode = this.DecodeContents;

			this.Tree.SetRoot(root);

			var count = root is P4kFolder p4k ? $"{p4k.Archive.Count:N0} entries" : $"{((DataForgeFolder)root).DataForge.PathToRecordMap.Count:N0} record paths";
			this._rootStatus = $"{root.Name}: {count}, opened in {elapsed.TotalSeconds:0.00} s";

			this.Navigate(root, record: false);
			this.OpenError = null;
			if (this.BlendDatabase) _ = this.ApplyBlendAsync();

			if (this.Settings is { SeenTip: false } first)
			{
				first.SeenTip = true;
				var command = OperatingSystem.IsMacOS() ? "⌘" : "Ctrl+";
				this.Notify($"Tip: search every file with {command}F (try type:model or ext:wem) · double-click .dcb or .socpak files to open them · right-click for more · View > Include Default Loadout fits ships with their parts · View > Blend Game Database shows the database's records in Data · Help > Keyboard Shortcuts");
			}

			if (this.Settings is { } settings)
			{
				settings.AddRecent(path);
				settings.Save();
				this.RecentFiles.Clear();
				foreach (var file in settings.RecentFiles) this.RecentFiles.Add(file);
				this.OnPropertyChanged(nameof(this.HasRecentFiles));
			}
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			this.OpenError = $"Could not open {Path.GetFileName(path)}: {ex.Message}";

			// The start page shows it; with an archive open, the notification bar does
			if (this.Root != null) this.Notify(this.OpenError, isError: true);
			else this.StatusText = this.OpenError;
		}
		catch (OperationCanceledException)
		{
			this.StatusText = "Opening cancelled";
		}
		finally
		{
			this.EndBusy(cancellation);
		}
	}

	private void CloseRoot()
	{
		this.Overlay = null;
		this._listing?.Cancel();
		this._search?.Cancel();
		this.Preview.Clear();
		this.ShowItems(new List<ItemViewModel>());
		this.Tree.Clear();
		this._back.Clear();
		this._forward.Clear();
		this.CurrentFolder = null;

		// The archive is memory-mapped: close it once nothing still reads it
		if (this.Root is { } old) BackgroundWork.Shared.WhenIdle().ContinueWith(_ => VfsOpen.Close(old), TaskScheduler.Default);
		this.Root = null;
	}

	partial void OnRootChanged(VfsFolder? value) => this.OnPropertyChanged(nameof(this.HasRoot));

	partial void OnDecodeContentsChanged(Boolean value)
	{
		if (this.Settings is { } settings) { settings.DecodeContents = value; settings.Save(); }
		if (this.Root == null || this.CurrentFolder == null) return;
		if (VfsOpen.GetOptions(this.Root) is { } options) options.Decode = value;

		// The database is a container: blended only while decoding
		if (this.BlendDatabase)
		{
			if (value) { _ = this.ApplyBlendAsync(); return; }
			if (this.CurrentFolder is OverlayFolder overlay) this.CurrentFolder = overlay.Primary ?? this.Root;
			this.Overlay = null;
			this._back.Clear();
			this._forward.Clear();
			this.OnPropertyChanged(nameof(this.ViewRoot));
		}

		// Raw mode can't show the inside of a container, so step out to the outermost one
		var folder = this.CurrentFolder!;
		var outermost = OutermostContainer(folder);
		var selected = this.SelectedItem?.Node;

		// The tree lists containers only while decoding, so rebuild it
		this.Tree.SetRoot(this.Root);

		if (!value && outermost?.Parent != null) this.Navigate(outermost.Parent, select: outermost);
		else this.Navigate(folder, record: false, select: selected);

		this.StatusText = value ? "Decoding on: CryXML is converted and containers open as folders" : "Decoding off: files are shown and extracted exactly as stored";
	}

	#endregion

	#region Navigation

	public void Navigate(VfsFolder folder, Boolean record = true, VfsNode? select = null)
	{
		folder = this.InView(folder);

		// Leaving search results counts as a move, even to the same folder (Back returns to them)
		if (record && this.Here() is { } here && (this.CurrentFolder != folder || this.IsSearchMode))
		{
			this._back.Push(here);
			this._forward.Clear();
		}

		this.CurrentFolder = folder;
		this.AddressText = folder.FullPath;
		this.AddressInvalid = false;
		this.FilterText = String.Empty;

		this.ExitSearch();
		this.SyncTree(folder);
		this.LoadListing(folder, select);
		this.UpdateCommands();
	}

	private void LoadListing(VfsFolder folder, VfsNode? select)
	{
		this._listing?.Cancel();
		var cancellation = this._listing = new CancellationTokenSource();
		var token = cancellation.Token;

		// Build rows off the UI thread: a folder can hold tens of thousands of files
		BackgroundWork.Shared.Run(() =>
		{
			var items = new List<ItemViewModel>(folder.Folders.Count + folder.FileCount);
			items.AddRange(folder.Folders.Select(f => new ItemViewModel(f)));
			token.ThrowIfCancellationRequested();
			items.AddRange(folder.Files.Select(f => new ItemViewModel(f)));
			return this.Sorted(FileNesting.Nest(items));
		}, token).ContinueWith(t =>
		{
			if (token.IsCancellationRequested) return;

			if (t.IsFaulted)
			{
				this.StatusText = $"Could not list {folder.Name}: {t.Exception!.GetBaseException().Message}";
				return;
			}

			// A companion is selected by expanding the file it is nested under
			var selected = select == null ? null : t.Result.SelectMany(i => i.Companions is { } c ? c.Prepend(i) : new[] { i }).FirstOrDefault(i => i.Node == select);
			if (selected?.NestedUnder is { } parent) parent.IsExpanded = true;

			this.ShowItems(t.Result);
			this.SelectedItem = selected;
			this.StatusText = $"{this._rootStatus} · {PreviewViewModel.Count(folder.Folders.Count, "folder")}, {PreviewViewModel.Count(folder.FileCount, "file")} here";

			if (this.SelectedItem == null) _ = this.Preview.ShowAsync(folder);
		}, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.FromCurrentSynchronizationContext());
	}

	/// <summary>
	/// Selects the folder in the tree, expanding its ancestors
	/// </summary>
	/// <summary>
	/// Selects a node in the current listing, showing it if it is nested under another file
	/// </summary>
	private void SelectInListing(VfsNode node)
	{
		var item = this._topItems.SelectMany(i => i.Companions is { } c ? c.Prepend(i) : new[] { i }).FirstOrDefault(i => i.Node == node);
		if (item?.NestedUnder is { } nestedUnder) nestedUnder.IsExpanded = true;
		if (item != null) this.SelectedItem = item;
	}

	private void SyncTree(VfsFolder folder)
	{
		var node = this.Tree.Reveal(folder);
		if (node == null) return;

		this._syncingTree = true;
		this.SelectedNode = node;
		this._syncingTree = false;
	}

	partial void OnSelectedNodeChanged(FolderNodeViewModel? value)
	{
		if (this._syncingTree || value == null) return;

		// A file in the tree: show its folder with it selected (and previewed), keeping the tree on it
		if (value.File is { Parent: { } fileFolder } file)
		{
			if (fileFolder != this.CurrentFolder || this.IsSearchMode) this.Navigate(fileFolder, select: file);
			else this.SelectInListing(file);

			this._syncingTree = true;
			this.SelectedNode = value;
			this._syncingTree = false;
			return;
		}

		if (value.Folder != null && value.Folder == this.CurrentFolder) return;

		// A container that has not been opened yet: open it, then show it
		if (value.Folder == null)
		{
			_ = this.OpenContainerNodeAsync(value);
			return;
		}

		// Containers opened earlier stay in the tree; with decoding off, show the container file instead
		if (!this.DecodeContents && OutermostContainer(value.Folder) is { Parent: { } parent } container)
		{
			this.Navigate(parent, select: container);
			return;
		}

		this.Navigate(value.Folder);
	}

	private async Task OpenContainerNodeAsync(FolderNodeViewModel node)
	{
		var folder = await this.MountAsync(node.Container!);

		if (folder != null) this.Navigate(folder);
		else this.SyncTree(this.CurrentFolder!);
	}

	/// <summary>
	/// The outermost opened container a folder is inside, if any
	/// </summary>
	private static VfsFile? OutermostContainer(VfsFolder folder)
	{
		VfsFile? outermost = null;
		for (var f = folder; f != null; f = f.Parent) if (f.MountedFrom != null) outermost = f.MountedFrom;
		return outermost;
	}

	/// <summary>
	/// The list is being rebuilt around the same selection (a sort, the filter): the preview stays
	/// </summary>
	private Boolean _rebuildingList;

	partial void OnSelectedItemChanged(ItemViewModel? value)
	{
		if (this._rebuildingList) return;
		if (value != null) _ = this.Preview.ShowAsync(value.Node);
		else if (this.CurrentFolder != null && !this.IsSearchMode) _ = this.Preview.ShowAsync(this.CurrentFolder);
	}

	[RelayCommand(CanExecute = nameof(CanGoBack))]
	private void Back()
	{
		if (this.Here() is { } here) this._forward.Push(here);
		this.GoTo(this._back.Pop());
	}

	/// <summary>
	/// Returns to a place in the history: its folder with its selection, or its search
	/// </summary>
	private void GoTo(Place place)
	{
		if (place.Search != null)
		{
			// Straight back to the results, with the result that was selected
			this.CurrentFolder = place.Folder;
			this.AddressText = place.Folder.FullPath;
			this.SyncTree(place.Folder);
			this.SearchText = place.Search;
			this._pendingSelection = place.Selected;
		}
		else
		{
			this.Navigate(place.Folder, record: false, select: place.Selected);
		}
		this.UpdateCommands();
	}

	private Boolean CanGoBack() => this._back.Count > 0;

	[RelayCommand(CanExecute = nameof(CanGoForward))]
	private void Forward()
	{
		if (this.Here() is { } here) this._back.Push(here);
		this.GoTo(this._forward.Pop());
	}

	private Boolean CanGoForward() => this._forward.Count > 0;

	[RelayCommand(CanExecute = nameof(CanGoUp))]
	private void Up()
	{
		var current = this.CurrentFolder!;
		this.Navigate(current.Parent!, select: (VfsNode?)current.MountedFrom ?? current);
	}

	private Boolean CanGoUp() => this.CurrentFolder?.Parent != null;

	private void UpdateCommands()
	{
		this.BackCommand.NotifyCanExecuteChanged();
		this.ForwardCommand.NotifyCanExecuteChanged();
		this.UpCommand.NotifyCanExecuteChanged();
		this.ExtractCommand.NotifyCanExecuteChanged();
	}

	/// <summary>
	/// Opens an item: enters a folder, opens a container, or (for a search result) shows the file in its folder
	/// </summary>
	[RelayCommand]
	public async Task OpenItemAsync(ItemViewModel? item)
	{
		item ??= this.SelectedItem;
		if (item == null) return;

		switch (item.Node)
		{
			case VfsFolder folder:
				this.Navigate(folder);
				break;

			case VfsFile { IsContainer: true } container:
				var mounted = await this.MountAsync(container);
				if (mounted != null) this.Navigate(mounted);
				break;

			case VfsFile file when this.IsSearchMode && file.Parent != null:
				this.Navigate(file.Parent, select: file);
				break;
		}
	}

	private async Task<VfsFolder?> MountAsync(VfsFile container)
	{
		if (container.IsMounted) return await container.MountAsync();

		var cancellation = this.BeginBusy($"Opening {container.Name}…");

		try
		{
			var stopwatch = Stopwatch.StartNew();
			// The mount itself is shared and runs on if this wait is cancelled; it reads the archive, so it is watched
			var mount = container.MountAsync();
			BackgroundWork.Shared.Watch(mount);
			var folder = await mount.WaitAsync(cancellation.Token);
			this._rootStatus = $"{this._rootStatus.Split(" · ")[0]} · opened {container.Name} in {stopwatch.Elapsed.TotalSeconds:0.00} s";
			return folder;
		}
		catch (OperationCanceledException)
		{
			this.StatusText = $"Stopped waiting for {container.Name}: it carries on opening in the background, so opening it again is quicker";
			return null;
		}
		catch (Exception ex)
		{
			this.StatusText = $"Could not open {container.Name}: {ex.Message}";
			return null;
		}
		finally
		{
			this.EndBusy(cancellation);
		}
	}

	partial void OnAddressTextChanged(String value) => this.AddressInvalid = false;

	/// <summary>
	/// Puts the current folder's path back in the address bar (Esc)
	/// </summary>
	[RelayCommand]
	public void RevertAddress()
	{
		this.AddressText = this.CurrentFolder?.FullPath ?? String.Empty;
		this.AddressInvalid = false;
	}

	/// <summary>
	/// Path completions for the address bar: folders and files below the typed folder whose names
	/// start with the last typed segment
	/// </summary>
	public IEnumerable<String> CompleteAddress(String? text)
	{
		if (this.ViewRoot is not { } root || text == null) yield break;

		var path = text.Replace('\\', '/');
		if (path.StartsWith(root.Name + "/", StringComparison.OrdinalIgnoreCase)) path = path.Substring(root.Name.Length + 1);
		var slash = path.LastIndexOf('/');
		var folderPath = slash < 0 ? String.Empty : path.Substring(0, slash);
		var prefix = slash < 0 ? path : path.Substring(slash + 1);

		VfsFolder? folder = root;
		foreach (var segment in folderPath.Split('/', StringSplitOptions.RemoveEmptyEntries))
		{
			folder = folder.FindFolder(segment);
			if (folder == null) yield break;
		}

		var count = 0;
		foreach (var child in folder.Folders)
		{
			if (!child.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
			yield return child.FullPath + "/";
			if (++count >= 50) yield break;
		}

		// Files only once the folder is chosen (a folder can hold tens of thousands)
		if (prefix.Length == 0 && folder.FileCount > 2000) yield break;
		foreach (var file in folder.Files)
		{
			if (!file.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
			yield return file.FullPath;
			if (++count >= 50) yield break;
		}
	}

	/// <summary>
	/// The folders from the root to the current one, for the breadcrumb bar
	/// </summary>
	public IReadOnlyList<Crumb> Breadcrumbs
	{
		get
		{
			var list = new List<Crumb>();
			for (var f = this.CurrentFolder; f != null; f = f.Parent) list.Insert(0, new Crumb(f, f.Parent != null));
			return list;
		}
	}

	[RelayCommand]
	private void ToggleDecodeContents() => this.DecodeContents = !this.DecodeContents;

	partial void OnCurrentFolderChanged(VfsFolder? value) => this.OnPropertyChanged(nameof(this.Breadcrumbs));

	[RelayCommand]
	private void GoToFolder(VfsFolder folder) => this.Navigate(folder);

	[RelayCommand(CanExecute = nameof(CanGoUp))]
	private void GoToRoot()
	{
		if (this.ViewRoot != null) this.Navigate(this.ViewRoot);
	}

	/// <summary>
	/// Goes to a file a text names (a path in XML, a material, a texture): tried as written, under
	/// Data, in the game database, with the usual extensions, and next to the file shown. Returns
	/// whether it was found.
	/// </summary>
	public async Task<Boolean> GoToReferenceAsync(String reference, VfsFile? from = null)
	{
		if (this.Root is not { } root) return false;

		var path = reference.Trim().Trim('"', '\'', ',', ';', '(', ')').Replace('\\', '/').TrimStart('/');
		if (path.Length < 3) return false;

		var candidates = new List<String> { path, "Data/" + path };
		if (Path.GetExtension(path).Length == 0) candidates.AddRange(new[] { ".mtl", ".dds", ".xml", ".cgf", ".cga" }.SelectMany(e => new[] { path + e, "Data/" + path + e }));
		if (from?.Parent is { } beside) candidates.Add(beside.RelativePath + "/" + path);

		// Record paths live in the game database (Data/Game2.dcb)
		var inDatabase = root.FindFolder("Data")?.FindFile("Game2.dcb") is { IsContainer: true } dcb && path.StartsWith("libs/", StringComparison.OrdinalIgnoreCase)
			? dcb : null;

		foreach (var candidate in candidates)
		{
			VfsNode? node = null;
			try
			{
				node = await (this.ViewRoot ?? root).ResolveAsync(candidate) ?? await root.ResolveAsync(candidate);
			}
			catch (Exception ex) when (ex is IOException or InvalidDataException or OperationCanceledException)
			{
			}

			if (node is VfsFile { Parent: { } folder } file) { this.Navigate(folder, select: file); return true; }
			if (node is VfsFolder found) { this.Navigate(found); return true; }
		}

		if (inDatabase != null && await this.MountAsync(inDatabase) is { } database
			&& await database.ResolveAsync(path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) ? path : path + ".xml") is VfsFile { Parent: { } recordFolder } record)
		{
			this.Navigate(recordFolder, select: record);
			return true;
		}

		this.StatusText = $"Not found: {path}";
		return false;
	}

	/// <summary>
	/// Goes to the path typed in the address bar
	/// </summary>
	[RelayCommand]
	public async Task GoToAddressAsync()
	{
		if (this.Root == null) return;

		var path = this.AddressText.Trim().Replace('\\', '/');
		if (path.StartsWith(this.Root.Name + "/", StringComparison.OrdinalIgnoreCase)) path = path.Substring(this.Root.Name.Length + 1);
		else if (String.Equals(path, this.Root.Name, StringComparison.OrdinalIgnoreCase)) path = String.Empty;

		var cancellation = this.BeginBusy("Finding path…");

		try
		{
			// The blended view first (database records under Data), then the archive itself
			var node = await this.ViewRoot!.ResolveAsync(path, cancellation.Token) ?? await this.Root.ResolveAsync(path, cancellation.Token);

			switch (node)
			{
				case VfsFolder folder: this.Navigate(folder); break;

				// Typing a container's path opens it, as a file manager does with a zip
				case VfsFile { IsContainer: true } container:
					var mounted = await this.MountAsync(container);
					if (mounted != null) this.Navigate(mounted);
					break;

				case VfsFile file when file.Parent != null: this.Navigate(file.Parent, select: file); break;
				default:
					this.StatusText = $"Not found: {this.AddressText}";
					this.AddressInvalid = true;
					break;
			}
		}
		catch (OperationCanceledException)
		{
			this.StatusText = "Cancelled";
		}
		catch (Exception ex)
		{
			this.StatusText = $"Could not open {this.AddressText}: {ex.Message}";
		}
		finally
		{
			this.EndBusy(cancellation);
		}
	}

	#endregion

	#region Sorting

	/// <summary>
	/// Sorts by a column; choosing the same column again reverses the order
	/// </summary>
	[RelayCommand]
	private void Sort(String column)
	{
		this._sortAscending = column != this._sortColumn || !this._sortAscending;
		this._sortColumn = column;
		this.Headers.Update(column, this._sortAscending);
		if (this.Settings is { } settings) { settings.SortColumn = column; settings.SortAscending = this._sortAscending; settings.Save(); }

		var selected = this.SelectedItem;
		this._rebuildingList = true;
		this.ShowItems(this.Sorted(this._topItems.ToList()));
		this.SelectedItem = selected;
		this._rebuildingList = false;
	}

	/// <summary>
	/// Shows a listing, with the companions of expanded rows below them
	/// </summary>
	private void ShowItems(List<ItemViewModel> top)
	{
		foreach (var item in this._topItems) item.ExpandedChanged -= this.OnItemExpandedChanged;

		this._topItems = top;
		foreach (var item in top) if (item.HasCompanions) item.ExpandedChanged += this.OnItemExpandedChanged;

		this.Items = new BatchObservableCollection<ItemViewModel>(FileNesting.Flatten(this.Filtered(top)));
		this.UpdateEmptyText();
	}

	private List<ItemViewModel> Filtered(List<ItemViewModel> top) => !this.IsSearchMode && this.FilterText.Trim() is { Length: > 0 } filter
		? top.Where(i => i.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) || (i.Companions?.Any(c => c.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)) ?? false)).ToList()
		: top;

	partial void OnFilterTextChanged(String value)
	{
		var selected = this.SelectedItem;
		this._rebuildingList = true;
		this.Items = new BatchObservableCollection<ItemViewModel>(FileNesting.Flatten(this.Filtered(this._topItems)));
		this.UpdateEmptyText();
		this.SelectedItem = selected != null && this.Items.Contains(selected) ? selected : null;
		this._rebuildingList = false;

		// Filtered out: the folder is previewed instead
		if (this.SelectedItem == null && selected != null && this.CurrentFolder != null) _ = this.Preview.ShowAsync(this.CurrentFolder);
	}

	[RelayCommand]
	private void ClearFilter() => this.FilterText = String.Empty;

	private void UpdateEmptyText()
	{
		if (this.Items.Count > 0 || this.Root == null) this.EmptyText = null;
		else if (this.IsSearchMode) this.EmptyText = $"No files match \"{this.SearchText.Trim()}\"{(this.SearchThisFolder ? " in this folder" : String.Empty)}";
		else if (this.FilterText.Trim().Length > 0) this.EmptyText = $"Nothing here matches \"{this.FilterText.Trim()}\"";
		else this.EmptyText = this.CurrentFolder == null ? null : "This folder is empty";
	}

	/// <summary>
	/// Updates the selection summary ("3 selected · 12 MB")
	/// </summary>
	public void UpdateSelection(IReadOnlyList<ItemViewModel> items)
	{
		this.SelectedItems = items;
		if (items.Count < 2)
		{
			this.SelectionText = String.Empty;
			return;
		}

		var bytes = items.Sum(i => i.Node is VfsFile { Size: > 0 } f ? f.Size : 0);
		var folders = items.Count(i => i.Node is VfsFolder);
		this.SelectionText = $"{items.Count:N0} selected{(bytes > 0 ? $" · {ItemViewModel.FormatSize(bytes)}" : String.Empty)}{(folders > 0 ? $" (and {folders:N0} folder{(folders == 1 ? "" : "s")})" : String.Empty)}";
	}

	private void OnItemExpandedChanged(ItemViewModel item)
	{
		var selected = this.SelectedItem;

		// Insert or remove the related files in place, so the list keeps its scroll position and selection
		if (this.Items is BatchObservableCollection<ItemViewModel> rows && item.Companions is { } companions && rows.IndexOf(item) is var at and >= 0)
		{
			var shown = at + 1 < rows.Count && rows[at + 1].NestedUnder == item;
			if (item.IsExpanded && !shown) rows.InsertRange(at + 1, companions);
			else if (!item.IsExpanded && shown) rows.RemoveRange(at + 1, companions.Count);
		}
		else
		{
			this.Items = new BatchObservableCollection<ItemViewModel>(FileNesting.Flatten(this.Filtered(this._topItems)));
		}

		// Collapsing hides a selected companion: select its parent instead
		this.SelectedItem = selected?.NestedUnder is { IsExpanded: false } parent ? parent : selected;
	}

	private List<ItemViewModel> Sorted(List<ItemViewModel> items)
	{
		// The listing already comes folders-first by name
		if (this._sortColumn == "Name" && this._sortAscending && !this.IsSearchMode) return items;

		items.Sort(ItemViewModel.Comparer(this._sortColumn, this._sortAscending));
		return items;
	}

	#endregion

	#region Search

	partial void OnSearchTextChanged(String value)
	{
		if (this._clearingSearch) return;

		this._search?.Cancel();

		if (String.IsNullOrWhiteSpace(value))
		{
			this.IsSearching = false;
			if (this.IsSearchMode && this.CurrentFolder != null) this.Navigate(this.CurrentFolder, record: false);
			return;
		}

		var cancellation = this._search = new CancellationTokenSource();
		_ = this.SearchAsync(value, cancellation.Token);
	}

	partial void OnSearchThisFolderChanged(Boolean value)
	{
		if (!String.IsNullOrWhiteSpace(this.SearchText)) this.OnSearchTextChanged(this.SearchText);
	}

	/// <summary>
	/// Clears the search and goes back to the folder (the clear button, or Esc)
	/// </summary>
	[RelayCommand]
	public void ClearSearch()
	{
		if (this.SearchText.Length == 0 && !this.IsSearchMode) return;
		this.SearchText = String.Empty;
	}

	private async Task SearchAsync(String text, CancellationToken token)
	{
		var root = this.Root;
		if (root == null) return;

		var query = SearchQuery.Parse(text);
		var scope = this.SearchThisFolder ? this.CurrentFolder : null;

		try
		{
			// Wait for typing to pause
			await Task.Delay(250, token);
			this.IsSearching = true;

			var stopwatch = Stopwatch.StartNew();
			var results = await BackgroundWork.Shared.Run(() => VfsSearch.Search(root, query.ArchiveQuery, token)
				.Where(f => query.Matches(f) && (scope == null || IsInside(f, scope)))
				.Take(MaxSearchResults + 1)
				.Select(f => new ItemViewModel(f) { ShowLocation = true })
				.ToList(), token);
			if (token.IsCancellationRequested) return;

			var more = results.Count > MaxSearchResults;
			if (more) results.RemoveAt(results.Count - 1);

			this._listing?.Cancel();
			this.IsSearchMode = true;
			this.SearchBanner = more ? $"Showing the first {MaxSearchResults:N0} results. Add words, ext:dds or type:model to narrow the search." : null;
			this.ShowItems(this.Sorted(FileNesting.Nest(results)));
			var pending = this._pendingSelection;
			this._pendingSelection = null;
			this.SelectedItem = pending == null ? null : this.Items.FirstOrDefault(i => i.Node == pending);
			if (this.SelectedItem == null) this.Preview.Clear();
			var rows = this.Items.Count(i => !i.IsNested);
			this.StatusText = $"{(more ? "First " : String.Empty)}{PreviewViewModel.Count(rows, "result")}{(rows != results.Count ? $" ({results.Count:N0} files with their related files)" : String.Empty)} for \"{text.Trim()}\"{(scope != null ? $" in {scope.Name}" : String.Empty)} in {stopwatch.Elapsed.TotalMilliseconds:0} ms"
				+ (query.UnknownTypes.Count > 0 ? $" · unknown type {String.Join(", ", query.UnknownTypes)} ignored (known: {String.Join(", ", SearchQuery.Types.Keys)})" : String.Empty);
		}
		catch (OperationCanceledException)
		{
		}
		finally
		{
			if (!token.IsCancellationRequested) this.IsSearching = false;
		}
	}

	private static Boolean IsInside(VfsNode node, VfsFolder folder)
	{
		// A blended folder holds what is in either of its folders
		if (folder is OverlayFolder overlay) return (overlay.Primary != null && IsInside(node, overlay.Primary)) || (overlay.Secondary != null && IsInside(node, overlay.Secondary));

		for (var f = node.Parent; f != null; f = f.Parent) if (f == folder) return true;
		return false;
	}

	private void ExitSearch()
	{
		this._search?.Cancel();
		this._pendingSelection = null;
		this.IsSearchMode = false;
		this.IsSearching = false;
		this.SearchBanner = null;

		if (this.SearchText.Length > 0)
		{
			// Clear the box without triggering another navigation
			this._clearingSearch = true;
			this.SearchText = String.Empty;
			this._clearingSearch = false;
		}
	}

	#endregion

	#region Extraction

	/// <summary>
	/// Extracts the given items (or the current folder) to <paramref name="targetDirectory"/>
	/// </summary>
	[RelayCommand(CanExecute = nameof(CanExtract))]
	public async Task ExtractAsync(ExtractRequest request)
	{
		// Nested companions go with their file (a model needs its geometry, a texture its mips)
		var nodes = request.Items.Count > 0
			? request.Items.SelectMany(i => i.Companions is { } companions ? companions.Prepend(i) : new[] { i }).Select(i => i.Node).Distinct().ToList()
			: new List<VfsNode> { this.CurrentFolder! };
		if (this.BeginExport("Preparing to export…") is not { } cancellation) return;
		var stopwatch = Stopwatch.StartNew();
		var lastReport = 0L;

		var progress = new Progress<ExtractProgress>(p =>
		{
			// Progress arrives from many threads; the UI only needs a few updates a second
			var now = stopwatch.ElapsedMilliseconds;
			if (now - lastReport < 100 && p.FilesDone < p.FilesTotal) return;
			lastReport = now;

			this.BusyIsIndeterminate = false;
			this.BusyProgress = p.FilesTotal == 0 ? 0 : 100.0 * p.FilesDone / p.FilesTotal;
			this.BusyText = $"Exporting {p.FilesDone:N0} of {p.FilesTotal:N0} · {ItemViewModel.FormatSize(p.BytesWritten)}";
		});

		try
		{
			var options = new ExtractOptions { ConvertCryXml = this.DecodeContents };
			var errors = await BackgroundWork.Shared.Run(() => Extractor.ExtractAsync(nodes, request.TargetDirectory, options, progress, cancellation.Token));

			if (errors.Count == 0) this.Notify($"Exported to {request.TargetDirectory} in {stopwatch.Elapsed.TotalSeconds:0.0} s", reveal: request.TargetDirectory);
			else this.Notify($"Exported with {errors.Count:N0} error{(errors.Count == 1 ? "" : "s")} (first: {errors[0].Path}: {errors[0].Error})", isError: true, reveal: request.TargetDirectory, details: errors.Select(e => $"{e.Path}: {e.Error}").ToList());
		}
		catch (OperationCanceledException)
		{
			this.StatusText = "Export cancelled";
		}
		catch (Exception ex)
		{
			this.Notify($"Export failed: {ex.Message}", isError: true);
		}
		finally
		{
			this.EndBusy(cancellation);
		}
	}

	private Boolean CanExtract(ExtractRequest? request) => this.CurrentFolder != null && this._export == null;

	#endregion

	#region Busy state

	#region Model export

	/// <summary>
	/// Models get export choices (raw, with related files, or for a 3D tool); other files are extracted
	/// </summary>
	/// <summary>
	/// Animation clips (.caf) and databases (.dba): exported with the model they play on
	/// </summary>
	public static Boolean IsAnimation(VfsNode node) => node is VfsFile file && Path.GetExtension(file.Name).ToLowerInvariant() is ".caf" or ".dba";

	public static Boolean IsModel(VfsNode node) => node is VfsFile file && Path.GetExtension(file.Name).ToLowerInvariant() is ".cgf" or ".cga" or ".skin" or ".chr" or ".cdf";

	/// <summary>
	/// The export dialog's starting choices: the last ones made, with the loadout, interior and
	/// animations as the preview has them
	/// </summary>
	public ExportOptions DefaultExportOptions()
	{
		var settings = this.Settings;
		var kind = Enum.TryParse<ModelExportKind>(settings?.ExportFormat, out var k) ? k : ModelExportKind.Blender;
		var layout = Enum.TryParse<MeshLayout>(settings?.ExportLayout, out var l) ? l : MeshLayout.Separate;
		return new ExportOptions(kind, this.Preview.IncludeLoadout, this.Preview.IncludeInteriors, settings?.ExportLights ?? true, this.Preview.ExportAnimations,
			settings?.ExportSounds ?? true, layout, settings?.ExportTextureSize ?? unp4k.archive.Models.ModelExport.DefaultTextureSize);
	}

	/// <summary>
	/// Keeps the export dialog's choices for next time (the loadout and interior stay as the preview has them)
	/// </summary>
	public void RememberExportOptions(ExportOptions options, Boolean animationFiles)
	{
		if (options.IsGltf && !animationFiles) this.Preview.ExportAnimations = options.Animations;
		if (this.Settings is not { } settings) return;

		settings.ExportFormat = options.Kind.ToString();
		if (options.IsGltf)
		{
			if (!animationFiles) settings.ExportLights = options.Lights;
			if (options.Animations) settings.ExportSounds = options.Sounds;
			settings.ExportLayout = options.Layout.ToString();
			settings.ExportTextureSize = options.TextureSize;
		}

		settings.Save();
	}

	/// <summary>
	/// The options a quick export uses (the composer's, the tests'): the preview's loadout, interior
	/// and animations, the rest as last chosen, laid out for <paramref name="kind"/>
	/// </summary>
	public ExportOptions OptionsFor(ModelExportKind kind)
	{
		var defaults = this.DefaultExportOptions();
		var layout = kind == ModelExportKind.Unreal ? MeshLayout.Skinned : defaults.Layout == MeshLayout.Skinned ? MeshLayout.Separate : defaults.Layout;
		return defaults with { Kind = kind, Layout = layout };
	}

	/// <summary>
	/// Exports a model: the file as stored, it and everything it uses as a .zip, or glTF for a 3D
	/// tool (with the paint chosen in the preview, if it is the model shown there)
	/// </summary>
	public Task ExportModelAsync(VfsFile file, ModelExportKind kind, String target, IReadOnlyList<unp4k.archive.Models.ExportAnimation>? animations = null) =>
		this.ExportModelAsync(file, this.OptionsFor(kind) with { Animations = animations != null || this.Preview.ExportAnimations }, target, animations);

	/// <summary>
	/// Exports a model as <paramref name="options"/> say (with the paint chosen in the preview, if it
	/// is the model shown there); <paramref name="animations"/> instead of all of its own (a composition)
	/// </summary>
	public async Task ExportModelAsync(VfsFile file, ExportOptions options, String target, IReadOnlyList<unp4k.archive.Models.ExportAnimation>? animations = null)
	{
		if (this.BeginExport($"Exporting {file.Name}…") is not { } cancellation) return;
		var stopwatch = Stopwatch.StartNew();

		try
		{
			var (summary, warnings) = await BackgroundWork.Shared.Run(() => this.ExportOne(file, options, target, cancellation.Token, animations), cancellation.Token);
			var text = $"Exported {file.Name} to {target} · {summary} · {stopwatch.Elapsed.TotalSeconds:0.0} s";
			if (warnings.Count > 0) this.Notify($"{text} · {warnings.Count} warning{(warnings.Count == 1 ? "" : "s")}", reveal: target, details: warnings);
			else this.Notify(text, reveal: target);
		}
		catch (OperationCanceledException)
		{
			this.StatusText = "Export cancelled";
		}
		catch (Exception ex)
		{
			this.Notify($"Export of {file.Name} failed: {ex.Message}", isError: true);
		}
		finally
		{
			this.EndBusy(cancellation);
		}
	}

	/// <summary>
	/// Exports several models into a folder, each named after its file
	/// </summary>
	public Task ExportModelsAsync(IReadOnlyList<VfsFile> files, ModelExportKind kind, String folder) => this.ExportModelsAsync(files, this.OptionsFor(kind), folder);

	/// <summary>
	/// Exports several models into a folder as <paramref name="options"/> say, each named after its file
	/// </summary>
	public async Task ExportModelsAsync(IReadOnlyList<VfsFile> files, ExportOptions options, String folder)
	{
		var kind = options.Kind;
		if (this.BeginExport($"Exporting {files.Count:N0} models…") is not { } cancellation) return;
		var stopwatch = Stopwatch.StartNew();
		var problems = new List<String>();
		var done = 0;

		try
		{
			for (var i = 0; i < files.Count; i++)
			{
				var file = files[i];
				this.BusyIsIndeterminate = false;
				this.BusyProgress = 100.0 * i / files.Count;
				this.BusyText = $"Exporting {file.Name} ({i + 1:N0} of {files.Count:N0})…";

				var target = Path.Combine(folder, Path.GetFileNameWithoutExtension(file.Name) + ExportExtension(kind, file));

				try
				{
					var (_, warnings) = await BackgroundWork.Shared.Run(() => this.ExportOne(file, options, target, cancellation.Token), cancellation.Token);
					problems.AddRange(warnings.Select(w => $"{file.Name}: {w}"));
					done++;
				}
				catch (Exception ex) when (ex is not OperationCanceledException)
				{
					problems.Add($"{file.Name}: failed: {ex.Message}");
				}
			}

			var text = $"Exported {done:N0} of {files.Count:N0} models to {folder} in {stopwatch.Elapsed.TotalSeconds:0.0} s";
			this.Notify(problems.Count == 0 ? text : $"{text} · {problems.Count} problem{(problems.Count == 1 ? "" : "s")}", isError: done < files.Count, reveal: folder, details: problems);
		}
		catch (OperationCanceledException)
		{
			this.StatusText = $"Export cancelled after {done:N0} models";
		}
		finally
		{
			this.EndBusy(cancellation);
		}
	}

	/// <summary>
	/// The file extension an export kind writes
	/// </summary>
	public static String ExportExtension(ModelExportKind kind, VfsFile file) => kind switch
	{
		ModelExportKind.Raw => Path.GetExtension(file.Name),
		ModelExportKind.Zip => ".zip",
		ModelExportKind.Unreal => ".gltf",
		_ => ".glb",
	};

	/// <summary>
	/// Include the default loadout (thrusters, seats, weapons…) when exporting models
	/// </summary>
	public Boolean IncludeLoadout => this.Preview.IncludeLoadout;

	private (String Summary, IReadOnlyList<String> Warnings) ExportOne(VfsFile file, ExportOptions options, String target, CancellationToken token, IReadOnlyList<unp4k.archive.Models.ExportAnimation>? animations = null)
	{
		var kind = options.Kind;
		// The paint and loadout chosen in the preview, if this is the model shown there
		var isShown = this.Preview.Model is { } shown && shown.Source == file.FullPath;
		var variant = isShown ? this.Preview.Model!.Variant : null;
		var loadoutEntity = isShown ? this.Preview.ChosenLoadoutEntity : null;

		switch (kind)
		{
			case ModelExportKind.Raw:
				using (var source = file.Open())
				using (var output = File.Create(target)) source.CopyTo(output);
				return ("1 file", Array.Empty<String>());

			case ModelExportKind.Zip:
				var files = unp4k.archive.Models.ModelExport.RelatedFiles(file, variant, token, includeLoadout: options.Loadout, includeInteriors: options.Interiors, loadoutEntity: loadoutEntity);
				using (var output = File.Create(target)) unp4k.archive.Models.ModelExport.WriteZip(files, output, token);
				return ($"{files.Count:N0} files", Array.Empty<String>());

			default:
				// An animation file: the model its clips play on, rigged, with every clip
				var result = IsAnimation(file)
					? unp4k.archive.Models.ModelExport.WriteAnimationGltf(file, target, options.TextureSize, cancellationToken: token, includeSounds: options.Sounds)
					: unp4k.archive.Models.ModelExport.WriteGltf(file, target, variant, options.TextureSize, cancellationToken: token, includeLoadout: options.Loadout, includeInteriors: options.Interiors, loadoutEntity: loadoutEntity,
						includeAnimations: options.Animations, animations: options.Animations ? animations : null, rig: options.Rig,
						includeLights: options.Lights, includeSounds: options.Sounds, mergeMeshes: options.Layout == MeshLayout.Merged);
				var moving = result.Animations > 0 ? $"{result.Animations} animation{(result.Animations == 1 ? "" : "s")}, " : String.Empty;
				var lit = result.Lights > 0 ? $"{result.Lights:N0} lights, " : String.Empty;
				return ($"{moving}{lit}{result.Textures} textures{(result.Files > 1 ? $", {result.Files} files" : String.Empty)}", result.Warnings);
		}
	}

	#endregion

	/// <summary>
	/// The running export: kept apart from short tasks (opening a container, finding a path), which
	/// cancel each other but never an export
	/// </summary>
	private CancellationTokenSource? _export;

	public Boolean IsExporting => this._export != null;

	private CancellationTokenSource BeginBusy(String text)
	{
		this._busy?.Cancel();
		var cancellation = this._busy = new CancellationTokenSource();
		this._shortTaskText = text;

		if (this._export == null)
		{
			this.BusyText = text;
			this.BusyIsIndeterminate = true;
			this.BusyProgress = 0;
		}

		this.UpdateBusy();
		return cancellation;
	}

	/// <summary>
	/// Starts an export, or says one is already running (null)
	/// </summary>
	private CancellationTokenSource? BeginExport(String text)
	{
		if (this._export != null)
		{
			this.Notify("An export is already running: wait for it to finish, or cancel it first", isError: true);
			return null;
		}

		var cancellation = this._export = new CancellationTokenSource();
		this.BusyText = text;
		this.BusyIsIndeterminate = true;
		this.BusyProgress = 0;
		this.UpdateBusy();
		return cancellation;
	}

	/// <summary>
	/// Runs an export started elsewhere (a soundbank's sounds, a Flash file's images) with the
	/// status bar's progress and Cancel: <paramref name="work"/> reports (done, total)
	/// </summary>
	public async Task RunExportAsync(String text, Func<CancellationToken, IProgress<(Int32 Done, Int32 Total)>, Task> work)
	{
		if (this.BeginExport(text) is not { } cancellation) return;

		var progress = new Progress<(Int32 Done, Int32 Total)>(p =>
		{
			this.BusyIsIndeterminate = false;
			this.BusyProgress = p.Total == 0 ? 0 : 100.0 * p.Done / p.Total;
			this.BusyText = $"{text} {p.Done:N0} of {p.Total:N0}";
		});

		try
		{
			await work(cancellation.Token, progress);
		}
		catch (OperationCanceledException)
		{
			this.StatusText = "Export cancelled";
		}
		catch (Exception ex)
		{
			this.Notify($"Export failed: {ex.Message}", isError: true, details: new[] { ex.ToString() });
		}
		finally
		{
			this.EndBusy(cancellation);
		}
	}

	private void EndBusy(CancellationTokenSource cancellation)
	{
		if (this._export == cancellation)
		{
			this._export = null;

			// A short task still running shows its own text again
			if (this._busy != null) { this.BusyText = this._shortTaskText; this.BusyIsIndeterminate = true; }
		}
		else if (this._busy == cancellation) this._busy = null;
		else return;

		this.UpdateBusy();
	}

	/// <summary>
	/// The current short task's text (shown again when an export over it ends)
	/// </summary>
	private String _shortTaskText = String.Empty;
	private void UpdateBusy()
	{
		this.IsBusy = this._busy != null || this._export != null;
		this.ExtractCommand.NotifyCanExecuteChanged();
	}

	/// <summary>
	/// Cancel (the status bar's button): the export if one is running, else the current task
	/// </summary>
	[RelayCommand]
	private void CancelBusy() => (this._export ?? this._busy)?.Cancel();

	#endregion

	public void Dispose()
	{
		this._memoryTimer.Stop();
		this.CloseRoot();
	}
}

/// <summary>
/// How a model is exported: as stored, with what it uses (.zip), or as glTF for a 3D tool
/// </summary>
public enum ModelExportKind { Raw, Zip, Blender, Unreal, Unity, Godot }

/// <summary>
/// A result shown in the notification bar: what happened, a folder or file to reveal, and details
/// (every error or warning)
/// </summary>
public sealed record Notification(String Text, Boolean IsError, String? Reveal, IReadOnlyList<String> Details)
{
	public Boolean HasReveal => this.Reveal != null;
	public Boolean HasDetails => this.Details.Count > 0;
}

/// <summary>
/// A breadcrumb: a folder, with a separator before it unless it is the first
/// </summary>
public sealed record Crumb(VfsFolder Folder, Boolean HasSeparator);

public sealed record ExtractRequest(IReadOnlyList<ItemViewModel> Items, String TargetDirectory);

/// <summary>
/// File list column titles, with an arrow on the sorted column
/// </summary>
public sealed partial class ColumnHeaders : ObservableObject
{
	[ObservableProperty] private String _name = "Name ▲";
	[ObservableProperty] private String _location = "Location";
	[ObservableProperty] private String _size = "Size";
	[ObservableProperty] private String _packed = "Packed";
	[ObservableProperty] private String _type = "Type";
	[ObservableProperty] private String _modified = "Modified";

	public void Update(String column, Boolean ascending)
	{
		var arrow = ascending ? " ▲" : " ▼";
		this.Name = "Name" + (column == "Name" ? arrow : String.Empty);
		this.Location = "Location" + (column == "Location" ? arrow : String.Empty);
		this.Size = "Size" + (column == "Size" ? arrow : String.Empty);
		this.Packed = "Packed" + (column == "Packed" ? arrow : String.Empty);
		this.Type = "Type" + (column == "Type" ? arrow : String.Empty);
		this.Modified = "Modified" + (column == "Modified" ? arrow : String.Empty);
	}
}
