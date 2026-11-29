using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using unp4k.archive.Vfs;

namespace unp4k.gui.ViewModels;

/// <summary>
/// The folder tree as a flat list of visible rows, so a virtualizing list only creates controls for
/// rows on screen. Expanding inserts the newly visible rows in one batch; collapsing removes them.
/// </summary>
public sealed class FolderTreeViewModel
{
	public BatchObservableCollection<FolderNodeViewModel> Rows { get; } = new();

	public FolderNodeViewModel? Root { get; private set; }

	/// <summary>
	/// Opens a container for a row that is expanded (returns null if it could not be opened)
	/// </summary>
	public Func<VfsFile, Task<VfsFolder?>>? OpenContainerAsync { get; set; }

	/// <summary>
	/// The kinds of asset the tree is narrowed to (folders show only if they hold one somewhere
	/// beneath them, files only if they are one); none shows everything
	/// </summary>
	public AssetKinds Kinds { get; private set; }

	internal Boolean Shows(VfsFolder folder) => this.Kinds == AssetKinds.None || (AssetIndex.Of(folder) & this.Kinds) != 0;

	internal Boolean Shows(VfsFile file)
	{
		if (this.Kinds == AssetKinds.None) return true;

		// An opened container by what is in it; one not yet opened by its name (.socpak: models)
		if (file.IsContainer && file.IsMounted) return this.Shows(file.MountAsync().Result);
		return (AssetIndex.Of(file) & this.Kinds) != 0;
	}

	/// <summary>
	/// Narrows the tree to kinds of asset (none: everything), keeping open the folders that were
	/// </summary>
	public void Filter(AssetKinds kinds)
	{
		if (kinds == this.Kinds) return;

		this.Kinds = kinds;
		if (this.Root?.Folder is not { } root) return;

		var expanded = this.Rows.Where(r => r.IsExpanded).Select(Key).OfType<VfsNode>().ToHashSet();
		this.SetRoot(root);

		// Rows open below the one being looked at, so this reaches the ones they show
		for (var i = 1; i < this.Rows.Count; i++)
		{
			if (!this.Rows[i].IsExpanded && Key(this.Rows[i]) is { } key && expanded.Contains(key)) this.Rows[i].IsExpanded = true;
		}

		static VfsNode? Key(FolderNodeViewModel row) => (VfsNode?)row.File ?? (VfsNode?)row.Container ?? row.Folder;
	}

	public FolderNodeViewModel SetRoot(VfsFolder folder)
	{
		this.Rows.Clear();
		this.Root = new FolderNodeViewModel(this, folder, null);
		this.Rows.Add(this.Root);
		this.Root.IsExpanded = true;
		return this.Root;
	}

	public void Clear()
	{
		this.Root = null;
		this.Rows.Clear();
	}

	/// <summary>
	/// The row for a folder, expanding its ancestors so it is visible
	/// </summary>
	public FolderNodeViewModel? Reveal(VfsFolder folder)
	{
		if (this.Root == null) return null;

		var chain = new List<VfsFolder>();
		for (var f = folder; f != null; f = f.Parent) chain.Add(f);
		chain.Reverse();

		if (chain[0] != this.Root.Folder) return null;

		var node = this.Root;

		foreach (var next in chain.Skip(1))
		{
			node.IsExpanded = true;
			node = node.GetOrAddChild(next);
		}

		return node;
	}

	/// <summary>
	/// Opens an expanded container row, then shows its contents
	/// </summary>
	internal async void OpenContainer(FolderNodeViewModel node)
	{
		var folder = node.Container == null || this.OpenContainerAsync == null ? null : await this.OpenContainerAsync(node.Container);

		if (folder == null)
		{
			node.IsExpanded = false;
			return;
		}

		node.Bind(folder);
		if (node.IsExpanded) this.ShowChildren(node);
	}

	internal void ShowChildren(FolderNodeViewModel node)
	{
		var index = this.Rows.IndexOf(node);
		if (index < 0) return;

		var rows = new List<FolderNodeViewModel>();
		AddVisible(node, rows);
		this.Rows.InsertRange(index + 1, rows);
	}

	internal void HideChildren(FolderNodeViewModel node)
	{
		var index = this.Rows.IndexOf(node);
		if (index < 0) return;

		var end = index + 1;
		while (end < this.Rows.Count && this.Rows[end].Depth > node.Depth) end++;

		this.Rows.RemoveRange(index + 1, end - index - 1);
	}

	/// <summary>
	/// Adds a new child row after the last visible descendant of its parent
	/// </summary>
	internal void InsertRow(FolderNodeViewModel node)
	{
		var parent = this.Rows.IndexOf(node.Parent!);
		if (parent < 0) return;

		var end = parent + 1;
		while (end < this.Rows.Count && this.Rows[end].Depth > node.Parent!.Depth) end++;

		this.Rows.InsertRange(end, new[] { node });
	}

	private static void AddVisible(FolderNodeViewModel node, List<FolderNodeViewModel> rows)
	{
		foreach (var child in node.Children)
		{
			rows.Add(child);
			if (child.IsExpanded) AddVisible(child, rows);
		}
	}
}

/// <summary>
/// An observable collection that can add or remove a run of items with one notification
/// </summary>
public sealed class BatchObservableCollection<T> : ObservableCollection<T>
{
	public BatchObservableCollection() { }

	public BatchObservableCollection(IEnumerable<T> items) : base(items) { }

	public void InsertRange(Int32 index, IReadOnlyList<T> items)
	{
		if (items.Count == 0) return;

		this.CheckReentrancy();
		for (var i = 0; i < items.Count; i++) this.Items.Insert(index + i, items[i]);

		this.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(this.Count)));
		this.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Item[]"));
		this.OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, (IList)items.ToList(), index));
	}

	public void RemoveRange(Int32 index, Int32 count)
	{
		if (count == 0) return;

		this.CheckReentrancy();
		var removed = new List<T>(count);

		for (var i = 0; i < count; i++)
		{
			removed.Add(this.Items[index]);
			this.Items.RemoveAt(index);
		}

		this.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(this.Count)));
		this.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Item[]"));
		this.OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Remove, removed, index));
	}
}
