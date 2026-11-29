using System.Globalization;
using Avalonia;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using unp4k.archive.Content;
using unp4k.archive.Vfs;

namespace unp4k.gui.ViewModels;

/// <summary>
/// A row in the file list. Sort keys keep folders above files when sorting ascending.
/// </summary>
public sealed partial class ItemViewModel : ObservableObject
{
	public VfsNode Node { get; }

	/// <summary>
	/// Companion files nested under this one (see <see cref="FileNesting"/>)
	/// </summary>
	public List<ItemViewModel>? Companions { get; internal set; }

	/// <summary>
	/// The file this one is nested under, if any
	/// </summary>
	public ItemViewModel? NestedUnder { get; internal set; }

	public Boolean HasCompanions => this.Companions is { Count: > 0 };
	public Boolean IsNested => this.NestedUnder != null;
	public Thickness NameIndent => new(this.IsNested ? 26 : 0, 0, 0, 0);

	/// <summary>
	/// Whether the companions are shown below this row
	/// </summary>
	[ObservableProperty] private Boolean _isExpanded;

	/// <summary>
	/// Raised when <see cref="IsExpanded"/> changes, so the list can show or hide the companions
	/// </summary>
	public event Action<ItemViewModel>? ExpandedChanged;

	partial void OnIsExpandedChanged(Boolean value) => this.ExpandedChanged?.Invoke(this);
	public Boolean IsFolder => this.Node is VfsFolder;
	public VfsFile? File => this.Node as VfsFile;

	public String Name => this.Node.Name;
	public String SizeText { get; }
	public String PackedText { get; }
	public String TypeText { get; }
	public String ModifiedText { get; }
	public String Details { get; }

	/// <summary>
	/// Folder holding the item, shown for search results
	/// </summary>
	public String Location => this.Node.Parent?.RelativePath ?? String.Empty;

	/// <summary>
	/// Whether the row shows <see cref="Location"/> (search results come from many folders)
	/// </summary>
	public Boolean ShowLocation { get; init; }

	public Int64 SizeKey { get; }
	public Int64 PackedKey { get; }
	public DateTime ModifiedKey { get; }

	public Geometry? Icon => Icons.Geometry(this.Node);
	public IBrush? IconBrush => Icons.Brush(this.Node);
	public Boolean IsDatabase => Icons.IsDatabase(this.Node);
	public Boolean HasDatabase => Icons.HasDatabase(this.Node);
	public Boolean HasBadge => this.IsDatabase || this.HasDatabase;
	public String? BadgeTip => this.IsDatabase ? "From the game database (Game2.dcb)" : this.HasDatabase ? "Has records from the game database (Game2.dcb) as well as archive files" : null;

	public ItemViewModel(VfsNode node)
	{
		this.Node = node;
		switch (node)
		{
			case VfsFolder folder:
				this.SizeText = this.PackedText = this.ModifiedText = String.Empty;
				this.TypeText = folder.MountedFrom != null ? "Opened container" : "Folder";
				this.Details = folder.FileCount > 0 ? $"{folder.FileCount:N0} files" : String.Empty;
				this.SizeKey = this.PackedKey = -1;
				this.ModifiedKey = DateTime.MinValue;
				break;

			case VfsFile file:
				this.SizeText = file.Size >= 0 ? FormatSize(file.Size) : String.Empty;
				this.PackedText = file.CompressedSize is { } packed && packed != file.Size ? FormatSize(packed) : String.Empty;
				this.TypeText = TypeName(file);
				this.ModifiedText = file.Modified?.ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture) ?? String.Empty;
				this.Details = file.Details;
				this.SizeKey = file.Size;
				this.PackedKey = file.CompressedSize ?? file.Size;
				this.ModifiedKey = file.Modified ?? DateTime.MinValue;
				break;

			default:
				throw new ArgumentException("Unknown node type", nameof(node));
		}
	}

	/// <summary>
	/// Compares rows by a column. Folders sort before files when ascending.
	/// </summary>
	public static Comparison<ItemViewModel> Comparer(String column, Boolean ascending)
	{
		Comparison<ItemViewModel> compare = column switch
		{
			"Size" => (a, b) => a.SizeKey.CompareTo(b.SizeKey),
			"Packed" => (a, b) => a.PackedKey.CompareTo(b.PackedKey),
			"Modified" => (a, b) => a.ModifiedKey.CompareTo(b.ModifiedKey),
			"Type" => (a, b) => Ranked(a, b, String.Compare(a.TypeText, b.TypeText, StringComparison.OrdinalIgnoreCase)),
			"Location" => (a, b) => String.Compare(a.Location, b.Location, StringComparison.OrdinalIgnoreCase),
			_ => (a, b) => 0,
		};

		// Ties (and the Name column) fall back to folders first, then name
		Comparison<ItemViewModel> byName = (a, b) => Ranked(a, b, String.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

		return (a, b) =>
		{
			var result = compare(a, b);
			if (result == 0) result = byName(a, b);
			return ascending ? result : -result;
		};

		static Int32 Ranked(ItemViewModel a, ItemViewModel b, Int32 then) => a.IsFolder != b.IsFolder ? (a.IsFolder ? -1 : 1) : then;
	}

	public static String TypeName(VfsFile file)
	{
		if (file is DataForgeRecordFile) return "DataForge record";

		// Only while it can be opened; with decoding off it is an ordinary file
		if (file.IsContainer)
		{
			switch (ContainerKinds.Get(file.Name))
			{
				case ContainerKind.DataForge: return "DataForge database";
				case ContainerKind.Archive: return "Archive";
			}
		}

		if (ContentInspector.IsSplitDdsPart(file.Name)) return "DDS mip data";

		var extension = file.Extension.TrimStart('.');
		return extension.Length == 0 ? "File" : extension.ToUpperInvariant() + " file";
	}

	public static String FormatSize(Int64 bytes)
	{
		if (bytes < 1024) return $"{bytes:N0} B";

		String[] units = { "KB", "MB", "GB", "TB" };
		Double value = bytes;
		var unit = -1;

		do
		{
			value /= 1024;
			unit++;
		}
		while (value >= 1024 && unit < units.Length - 1);

		return $"{value.ToString(value < 10 ? "0.0" : "0", CultureInfo.CurrentCulture)} {units[unit]}";
	}
}

/// <summary>
/// Icon geometry and colour for a node, from the application resources
/// </summary>
public static class Icons
{
	public static Geometry? Geometry(VfsNode node) => Resource<Geometry>(node switch
	{
		VfsFolder { MountedFrom: { } from } => KeyForContainer(from),
		VfsFolder => "Icon.Folder",
		VfsFile { IsContainer: true } file => KeyForContainer(file),
		VfsFile file => KeyForFile(file),
		_ => "Icon.File",
	});

	/// <summary>
	/// From the game database (shown with a database badge and tint when it is blended into Data)
	/// </summary>
	public static Boolean IsDatabase(VfsNode node) => node is DataForgeRecordFile or OverlayFolder { IsSecondaryOnly: true };

	/// <summary>
	/// A blended folder with records from the game database as well as archive files
	/// </summary>
	public static Boolean HasDatabase(VfsNode node) => node is OverlayFolder { IsMerged: true };

	public static IBrush? Brush(VfsNode node) => Resource<IBrush>(node switch
	{
		OverlayFolder { IsSecondaryOnly: true } => "DatabaseIcon",
		DataForgeRecordFile => "DatabaseIcon",
		VfsFolder { MountedFrom: not null } => "ContainerIcon",
		VfsFolder => "FolderIcon",
		VfsFile { IsContainer: true } => "ContainerIcon",
		_ => "FileIcon",
	});

	private static String KeyForContainer(VfsFile file) => ContainerKinds.Get(file.Name) == ContainerKind.DataForge ? "Icon.Database" : "Icon.Archive";

	private static String KeyForFile(VfsFile file)
	{
		if (file is DataForgeRecordFile) return "Icon.Code";

		return file.Extension.ToLowerInvariant() switch
		{
			".dds" or ".a" or ".png" or ".jpg" or ".tif" or ".tga" => file.Name.Contains(".dds", StringComparison.OrdinalIgnoreCase) && !ContentInspector.IsSplitDdsPart(file.Name) ? "Icon.Image" : "Icon.File",
			".xml" or ".mtl" or ".json" or ".lua" or ".cfg" or ".ini" or ".txt" or ".chrparams" or ".cdf" or ".adb" or ".entxml" => "Icon.Code",
			".cgf" or ".cga" or ".skin" or ".chr" or ".cdf" => "Icon.Model",
			_ => "Icon.File",
		};
	}

	private static T? Resource<T>(String key) where T : class
	{
		var app = Application.Current;
		if (app == null) return null;

		return app.TryGetResource(key, app.ActualThemeVariant, out var value) ? value as T : null;
	}
}
