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
	public String Name => this.Container?.Name ?? this.Folder!.Name;

	public Thickness Indent => new(this.Depth * 16, 0, 0, 0);
	public Geometry? Icon => this.Container != null ? Icons.Geometry(this.Container) : Icons.Geometry(this.Folder!);
	public IBrush? IconBrush => this.Container != null ? Icons.Brush(this.Container) : Icons.Brush(this.Folder!);

	[ObservableProperty]
	private Boolean _isExpanded;

	[ObservableProperty]
	private Boolean _hasChildren;

	internal FolderNodeViewModel(FolderTreeViewModel tree, VfsFolder folder, FolderNodeViewModel? parent) : this(tree, parent)
	{
		this.Folder = folder;
		this._hasChildren = folder.HasFolders || folder.Containers.Any();
	}

	internal FolderNodeViewModel(FolderTreeViewModel tree, VfsFile container, FolderNodeViewModel? parent) : this(tree, parent)
	{
		this.Container = container;
		this.Folder = container.IsMounted ? container.MountAsync().Result : null;

		// Shown as expandable until opened; a container almost always has contents
		this._hasChildren = this.Folder == null || this.Folder.HasFolders || this.Folder.Containers.Any();
	}

	private FolderNodeViewModel(FolderTreeViewModel tree, FolderNodeViewModel? parent)
	{
		this._tree = tree;
		this.Parent = parent;
		this.Depth = parent == null ? 0 : parent.Depth + 1;
	}

	internal Boolean ChildrenCreated => this._children != null;

	/// <summary>
	/// Sub-folders, then containers (in folder order)
	/// </summary>
	internal List<FolderNodeViewModel> Children => this._children ??= this.CreateChildren();

	private List<FolderNodeViewModel> CreateChildren()
	{
		if (this.Folder == null) return new List<FolderNodeViewModel>();

		var children = this.Folder.Folders.Select(f => new FolderNodeViewModel(this._tree, f, this)).ToList();
		children.AddRange(this.Folder.Containers.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).Select(c => new FolderNodeViewModel(this._tree, c, this)));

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
		this.HasChildren = folder.HasFolders || folder.Containers.Any();
	}

	partial void OnIsExpandedChanged(Boolean value)
	{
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
