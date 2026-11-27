using Avalonia;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using unp4k.archive.Vfs;

namespace unp4k.gui.ViewModels;

/// <summary>
/// A folder row in the flattened folder tree. Children are only created when the folder is
/// expanded, and only rows that are scrolled into view get UI elements.
/// </summary>
public sealed partial class FolderNodeViewModel : ObservableObject
{
	private List<FolderNodeViewModel>? _children;
	private readonly FolderTreeViewModel _tree;

	public VfsFolder Folder { get; }
	public FolderNodeViewModel? Parent { get; }
	public Int32 Depth { get; }
	public String Name => this.Folder.Name;

	public Thickness Indent => new(this.Depth * 16, 0, 0, 0);
	public Geometry? Icon => Icons.Geometry(this.Folder);
	public IBrush? IconBrush => Icons.Brush(this.Folder);

	[ObservableProperty]
	private Boolean _isExpanded;

	[ObservableProperty]
	private Boolean _hasChildren;

	internal FolderNodeViewModel(FolderTreeViewModel tree, VfsFolder folder, FolderNodeViewModel? parent)
	{
		this._tree = tree;
		this.Folder = folder;
		this.Parent = parent;
		this.Depth = parent == null ? 0 : parent.Depth + 1;
		this._hasChildren = folder.HasFolders;
	}

	internal Boolean ChildrenCreated => this._children != null;

	/// <summary>
	/// Sub-folders, plus containers in this folder that have been opened
	/// </summary>
	internal List<FolderNodeViewModel> Children => this._children ??= this.CreateChildren();

	private List<FolderNodeViewModel> CreateChildren()
	{
		var children = this.Folder.Folders.Select(f => new FolderNodeViewModel(this._tree, f, this)).ToList();

		// Avoid building a large file list just to look for opened containers
		if (this.Folder is not P4kFolder { HasBuiltFiles: false })
		{
			foreach (var file in this.Folder.Files.Where(f => f.IsContainer && f.IsMounted)) children.Add(new FolderNodeViewModel(this._tree, file.MountAsync().Result, this));
		}

		return children;
	}

	partial void OnIsExpandedChanged(Boolean value)
	{
		if (value) this._tree.ShowChildren(this);
		else this._tree.HideChildren(this);
	}

	/// <summary>
	/// The child row for a sub-folder or an opened container, adding it if it is new
	/// </summary>
	internal FolderNodeViewModel GetOrAddChild(VfsFolder folder)
	{
		var existing = this.Children.FirstOrDefault(c => c.Folder == folder);
		if (existing != null) return existing;

		var node = new FolderNodeViewModel(this._tree, folder, this);
		this.Children.Add(node);
		this.HasChildren = true;

		if (this.IsExpanded) this._tree.InsertRow(node);

		return node;
	}
}
