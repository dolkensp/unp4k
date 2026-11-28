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

	private readonly Stack<VfsFolder> _back = new();
	private readonly Stack<VfsFolder> _forward = new();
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

	public Boolean HasRoot => this.Root != null;

	public MainWindowViewModel()
	{
		this.Tree.OpenContainerAsync = this.MountAsync;
		this._memoryTimer = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) => this.UpdateMemory());
		this._memoryTimer.Start();
		this.UpdateMemory();
	}

	private void UpdateMemory()
	{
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
			var root = await Task.Run(() => VfsOpen.OpenFile(path), cancellation.Token);
			var elapsed = stopwatch.Elapsed;

			this.CloseRoot();

			this.Root = root;
			this.Title = $"{root.Name} — unp4k explorer";
			if (VfsOpen.GetOptions(root) is { } options) options.Decode = this.DecodeContents;

			this.Tree.SetRoot(root);

			var count = root is P4kFolder p4k ? $"{p4k.Archive.Count:N0} entries" : $"{((DataForgeFolder)root).DataForge.PathToRecordMap.Count:N0} record paths";
			this._rootStatus = $"{root.Name}: {count}, opened in {elapsed.TotalSeconds:0.00} s";

			this.Navigate(root, record: false);
		}
		catch (Exception ex)
		{
			this.StatusText = $"Could not open {Path.GetFileName(path)}: {ex.Message}";
		}
		finally
		{
			this.EndBusy(cancellation);
		}
	}

	private void CloseRoot()
	{
		this._listing?.Cancel();
		this._search?.Cancel();
		this.Preview.Clear();
		this.ShowItems(new List<ItemViewModel>());
		this.Tree.Clear();
		this._back.Clear();
		this._forward.Clear();
		this.CurrentFolder = null;

		if (this.Root != null) VfsOpen.Close(this.Root);
		this.Root = null;
	}

	partial void OnRootChanged(VfsFolder? value) => this.OnPropertyChanged(nameof(this.HasRoot));

	partial void OnDecodeContentsChanged(Boolean value)
	{
		if (this.Root == null || this.CurrentFolder == null) return;
		if (VfsOpen.GetOptions(this.Root) is { } options) options.Decode = value;

		// Raw mode can't show the inside of a container, so step out to the outermost one
		var folder = this.CurrentFolder;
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
		if (record && this.CurrentFolder != null && this.CurrentFolder != folder)
		{
			this._back.Push(this.CurrentFolder);
			this._forward.Clear();
		}

		this.CurrentFolder = folder;
		this.AddressText = folder.FullPath;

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
		Task.Run(() =>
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
			this.StatusText = $"{this._rootStatus} · {folder.Folders.Count:N0} folders, {folder.FileCount:N0} files here";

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

	partial void OnSelectedItemChanged(ItemViewModel? value)
	{
		if (value != null) _ = this.Preview.ShowAsync(value.Node);
		else if (this.CurrentFolder != null && !this.IsSearchMode) _ = this.Preview.ShowAsync(this.CurrentFolder);
	}

	[RelayCommand(CanExecute = nameof(CanGoBack))]
	private void Back()
	{
		this._forward.Push(this.CurrentFolder!);
		this.Navigate(this._back.Pop(), record: false);
	}

	private Boolean CanGoBack() => this._back.Count > 0;

	[RelayCommand(CanExecute = nameof(CanGoForward))]
	private void Forward()
	{
		this._back.Push(this.CurrentFolder!);
		this.Navigate(this._forward.Pop(), record: false);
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
			var folder = await container.MountAsync(cancellation.Token);
			this._rootStatus = $"{this._rootStatus.Split(" · ")[0]} · opened {container.Name} in {stopwatch.Elapsed.TotalSeconds:0.00} s";
			return folder;
		}
		catch (OperationCanceledException)
		{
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
			var node = await this.Root.ResolveAsync(path, cancellation.Token);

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
					this.AddressText = this.CurrentFolder?.FullPath ?? String.Empty;
					break;
			}
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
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

		var selected = this.SelectedItem;
		this.ShowItems(this.Sorted(this._topItems.ToList()));
		this.SelectedItem = selected;
	}

	/// <summary>
	/// Shows a listing, with the companions of expanded rows below them
	/// </summary>
	private void ShowItems(List<ItemViewModel> top)
	{
		foreach (var item in this._topItems) item.ExpandedChanged -= this.OnItemExpandedChanged;

		this._topItems = top;
		foreach (var item in top) if (item.HasCompanions) item.ExpandedChanged += this.OnItemExpandedChanged;

		this.Items = FileNesting.Flatten(top);
	}

	private void OnItemExpandedChanged(ItemViewModel item)
	{
		var selected = this.SelectedItem;
		this.Items = FileNesting.Flatten(this._topItems);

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
			if (this.IsSearchMode && this.CurrentFolder != null) this.Navigate(this.CurrentFolder, record: false);
			return;
		}

		var cancellation = this._search = new CancellationTokenSource();
		_ = this.SearchAsync(value, cancellation.Token);
	}

	private async Task SearchAsync(String query, CancellationToken token)
	{
		var root = this.Root;
		if (root == null) return;

		try
		{
			// Wait for typing to pause
			await Task.Delay(250, token);

			var stopwatch = Stopwatch.StartNew();
			var results = await Task.Run(() => VfsSearch.Search(root, query, token).Take(MaxSearchResults + 1).Select(f => new ItemViewModel(f) { ShowLocation = true }).ToList(), token);
			if (token.IsCancellationRequested) return;

			var more = results.Count > MaxSearchResults;
			if (more) results.RemoveAt(results.Count - 1);

			this._listing?.Cancel();
			this.IsSearchMode = true;
			this.ShowItems(this.Sorted(FileNesting.Nest(results)));
			this.SelectedItem = null;
			this.Preview.Clear();
			this.StatusText = $"{(more ? "First " : String.Empty)}{results.Count:N0} results for \"{query}\" in {stopwatch.Elapsed.TotalMilliseconds:0} ms";
		}
		catch (OperationCanceledException)
		{
		}
	}

	private void ExitSearch()
	{
		this._search?.Cancel();
		this.IsSearchMode = false;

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
		var cancellation = this.BeginBusy("Preparing…");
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
			this.BusyText = $"Extracting {p.FilesDone:N0} of {p.FilesTotal:N0} · {ItemViewModel.FormatSize(p.BytesWritten)}";
		});

		try
		{
			var options = new ExtractOptions { ConvertCryXml = this.DecodeContents };
			var errors = await Task.Run(() => Extractor.ExtractAsync(nodes, request.TargetDirectory, options, progress, cancellation.Token));

			this.StatusText = errors.Count == 0
				? $"Extracted to {request.TargetDirectory} in {stopwatch.Elapsed.TotalSeconds:0.0} s"
				: $"Extracted with {errors.Count:N0} errors (first: {errors[0].Path}: {errors[0].Error})";
		}
		catch (OperationCanceledException)
		{
			this.StatusText = "Extraction cancelled";
		}
		catch (Exception ex)
		{
			this.StatusText = $"Extraction failed: {ex.Message}";
		}
		finally
		{
			this.EndBusy(cancellation);
		}
	}

	private Boolean CanExtract(ExtractRequest? request) => this.CurrentFolder != null && !this.IsBusy;

	#endregion

	#region Busy state

	#region Model export

	/// <summary>
	/// Models get export choices (raw, with related files, or for a 3D tool); other files are extracted
	/// </summary>
	public static Boolean IsModel(VfsNode node) => node is VfsFile file && Path.GetExtension(file.Name).ToLowerInvariant() is ".cgf" or ".cga" or ".skin" or ".chr" or ".cdf";

	/// <summary>
	/// Exports a model: the file as stored, it and everything it uses as a .zip, or glTF for a 3D
	/// tool (with the paint chosen in the preview, if it is the model shown there)
	/// </summary>
	public async Task ExportModelAsync(VfsFile file, ModelExportKind kind, String target)
	{
		var cancellation = this.BeginBusy($"Exporting {file.Name}…");
		var stopwatch = Stopwatch.StartNew();
		var variant = this.Preview.Model is { } shown && shown.Source == file.FullPath ? shown.Variant : null;

		try
		{
			var summary = await Task.Run(() =>
			{
				switch (kind)
				{
					case ModelExportKind.Raw:
						using (var source = file.Open())
						using (var output = File.Create(target)) source.CopyTo(output);
						return "1 file";

					case ModelExportKind.Zip:
						var files = unp4k.archive.Models.ModelExport.RelatedFiles(file, variant, cancellation.Token);
						using (var output = File.Create(target)) unp4k.archive.Models.ModelExport.WriteZip(files, output, cancellation.Token);
						return $"{files.Count:N0} files";

					default:
						var result = unp4k.archive.Models.ModelExport.WriteGltf(file, target, variant, cancellationToken: cancellation.Token);
						var notes = result.Warnings.Count > 0 ? $" ({result.Warnings.Count} warning(s): {result.Warnings[0]})" : String.Empty;
						return $"{result.Textures} textures{(result.Files > 1 ? $", {result.Files} files" : String.Empty)}{notes}";
				}
			}, cancellation.Token);

			this.StatusText = $"Exported {file.Name} to {target} · {summary} · {stopwatch.Elapsed.TotalSeconds:0.0} s";
		}
		catch (OperationCanceledException)
		{
			this.StatusText = "Export cancelled";
		}
		catch (Exception ex)
		{
			this.StatusText = $"Export failed: {ex.Message}";
		}
		finally
		{
			this.EndBusy(cancellation);
		}
	}

	#endregion

	private CancellationTokenSource BeginBusy(String text)
	{
		this._busy?.Cancel();
		var cancellation = this._busy = new CancellationTokenSource();

		this.BusyText = text;
		this.BusyIsIndeterminate = true;
		this.BusyProgress = 0;
		this.IsBusy = true;
		this.ExtractCommand.NotifyCanExecuteChanged();

		return cancellation;
	}

	private void EndBusy(CancellationTokenSource cancellation)
	{
		if (this._busy != cancellation) return;

		this._busy = null;
		this.IsBusy = false;
		this.ExtractCommand.NotifyCanExecuteChanged();
	}

	[RelayCommand]
	private void CancelBusy() => this._busy?.Cancel();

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
