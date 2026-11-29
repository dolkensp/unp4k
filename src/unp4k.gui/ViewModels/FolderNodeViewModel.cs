using Avalonia;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using unp4k.archive.Vfs;

namespace unp4k.gui.ViewModels;

/// <summary>
/// A row in the flattened folder tree: a folder, or a container file (a .dcb or nested archive)
/// that opens in place when expanded or selected. Children are only created when the row is
/// expanded, and only rows that are scrolled into view get UI elements.
/// </summary>
public sealed partial class FolderNodeViewModel : ObservableObject
{
	private List<FolderNodeViewModel>? _children;
	private readonly FolderTreeViewModel _tree;

	/// <summary>
	/// The folder this row shows; null for a container that has not been opened yet
	/// </summary>
	public VfsFolder? Folder { get; private set; }

	/// <summary>
	/// The container file this row stands for, if it is one
	/// </summary>
	public VfsFile? Container { get; }

	public FolderNodeViewModel? Parent { get; }
	public Int32 Depth { get; }
	/// <summary>
	/// The file this row stands for, if it is a plain file (a leaf: not a folder or container)
	/// </summary>
	public VfsFile? File { get; }

	public Boolean IsLeaf => this.File != null;

	public String Name => this.File?.Name ?? this.Container?.Name ?? this.Folder!.Name;

	public Thickness Indent => new(this.Depth * 16, 0, 0, 0);
	public Geometry? Icon => Icons.Geometry((VfsNode?)this.File ?? (VfsNode?)this.Container ?? this.Folder!);
	public IBrush? IconBrush => Icons.Brush((VfsNode?)this.File ?? (VfsNode?)this.Container ?? this.Folder!);
	public Boolean IsDatabase => Icons.IsDatabase((VfsNode?)this.File ?? (VfsNode?)this.Container ?? this.Folder!);
	public Boolean HasDatabase => Icons.HasDatabase((VfsNode?)this.File ?? (VfsNode?)this.Container ?? this.Folder!);
	public Boolean HasBadge => this.IsDatabase || this.HasDatabase;
	public String? BadgeTip => this.IsDatabase ? "From the game database (Game2.dcb)" : this.HasDatabase ? "Has records from the game database (Game2.dcb) as well as archive files" : null;

	[ObservableProperty]
	[NotifyPropertyChangedFor(nameof(AccessibleName))]
	private Boolean _isExpanded;

	/// <summary>
	/// What a screen reader says for the row: its name, level, and whether it is expanded
	/// </summary>
	public String AccessibleName => $"{this.Name}, level {this.Depth + 1}{(this.HasChildren ? this.IsExpanded ? ", expanded" : ", collapsed" : String.Empty)}{(this.IsDatabase ? ", from the game database" : String.Empty)}";

	[ObservableProperty]
	private Boolean _hasChildren;

	internal FolderNodeViewModel(FolderTreeViewModel tree, VfsFolder folder, FolderNodeViewModel? parent) : this(tree, parent)
	{
		this.Folder = folder;
		this._hasChildren = folder.HasFolders || folder.FileCount > 0;
	}

	/// <summary>
	/// A row for a file: a container (opens in place) or a plain file (a leaf)
	/// </summary>
	internal static FolderNodeViewModel ForFile(FolderTreeViewModel tree, VfsFile file, FolderNodeViewModel? parent) =>
		file.IsContainer ? new FolderNodeViewModel(tree, file, parent) : new FolderNodeViewModel(tree, parent, file);

	private FolderNodeViewModel(FolderTreeViewModel tree, FolderNodeViewModel? parent, VfsFile file) : this(tree, parent)
	{
		this.File = file;
	}

	internal FolderNodeViewModel(FolderTreeViewModel tree, VfsFile container, FolderNodeViewModel? parent) : this(tree, parent)
	{
		this.Container = container;
		this.Folder = container.IsMounted ? container.MountAsync().Result : null;

		// Shown as expandable until opened; a container almost always has contents
		this._hasChildren = this.Folder == null || this.Folder.HasFolders || this.Folder.FileCount > 0;
	}

	private FolderNodeViewModel(FolderTreeViewModel tree, FolderNodeViewModel? parent)
	{
		this._tree = tree;
		this.Parent = parent;
		this.Depth = parent == null ? 0 : parent.Depth + 1;
	}

	internal Boolean ChildrenCreated => this._children != null;

	/// <summary>
	/// Sub-folders, then files by name (containers open in place; other files are leaves)
	/// </summary>
	internal List<FolderNodeViewModel> Children => this._children ??= this.CreateChildren();

	private List<FolderNodeViewModel> CreateChildren()
	{
		if (this.Folder == null || this.IsLeaf) return new List<FolderNodeViewModel>();

		var children = new List<FolderNodeViewModel>(this.Folder.Folders.Count + this.Folder.FileCount);
		children.AddRange(this.Folder.Folders.Where(this._tree.Shows).Select(f => new FolderNodeViewModel(this._tree, f, this)));
		// Companion files (geometry, LODs, texture parts) nest under their model or texture, as in the list
		var files = this.Folder.Files.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();

		foreach (var (file, companions) in FileNesting.Group(files, f => f))
		{
			// Narrowed to kinds of asset: a file that is not one goes, with its companions
			if (!this._tree.Shows(file)) continue;

			var node = ForFile(this._tree, file, this);
			children.Add(node);

			if (companions == null) continue;

			if (node.IsLeaf)
			{
				node._children = companions.Select(c => ForFile(this._tree, c, node)).ToList();
				node._hasChildren = true;
			}
			else
			{
				children.AddRange(companions.Select(c => ForFile(this._tree, c, this)));
			}
		}

		return children;
	}

	/// <summary>
	/// Attaches the opened contents of a container row
	/// </summary>
	internal void Bind(VfsFolder folder)
	{
		if (this.Folder == folder) return;

		this.Folder = folder;
		this._children = null;
		this.HasChildren = folder.HasFolders || folder.FileCount > 0;
	}

	partial void OnIsExpandedChanged(Boolean value)
	{
		// A file with nested companions expands to show them
		if (this.IsLeaf)
		{
			if (!this.HasChildren) return;
			if (value) this._tree.ShowChildren(this);
			else this._tree.HideChildren(this);
			return;
		}

		if (!value) this._tree.HideChildren(this);
		else if (this.Folder == null) this._tree.OpenContainer(this);
		else this._tree.ShowChildren(this);
	}

	/// <summary>
	/// The child row for a sub-folder or an opened container, adding it if it is new
	/// </summary>
	internal FolderNodeViewModel GetOrAddChild(VfsFolder folder)
	{
		var existing = this.Children.FirstOrDefault(c => c.Folder == folder || (c.Container != null && c.Container == folder.MountedFrom));

		if (existing != null)
		{
			existing.Bind(folder);
			return existing;
		}

		var node = folder.MountedFrom != null ? new FolderNodeViewModel(this._tree, folder.MountedFrom, this) : new FolderNodeViewModel(this._tree, folder, this);
		node.Bind(folder);
		this.Children.Add(node);
		this.HasChildren = true;

		if (this.IsExpanded) this._tree.InsertRow(node);

		return node;
	}
}
