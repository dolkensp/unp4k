using unp4k.archive.Vfs;

namespace unp4k.gui.ViewModels;

/// <summary>
/// Groups companion files under the file they belong to, like Visual Studio's file nesting:
/// <list type="bullet">
/// <item>model geometry: <c>x.cgfm</c> under <c>x.cgf</c> (also .cgam, .skinm, .chrm)</item>
/// <item>split textures: <c>x.dds.1</c>…<c>x.dds.N</c>, <c>x.dds.a</c> and <c>x.dds.Na</c> under <c>x.dds</c></item>
/// </list>
/// A companion only nests when its parent is in the same list, in the same folder.
/// </summary>
public static class FileNesting
{
	private static readonly (String Companion, String Parent)[] Extensions =
	{
		(".cgfm", ".cgf"),
		(".cgam", ".cga"),
		(".skinm", ".skin"),
		(".chrm", ".chr"),
	};

	/// <summary>
	/// The name of the file a companion belongs to, or null if it is not a companion
	/// </summary>
	public static String? ParentName(String name)
	{
		foreach (var (companion, parent) in Extensions)
		{
			if (name.EndsWith(companion, StringComparison.OrdinalIgnoreCase)) return name[..^companion.Length] + parent;
		}

		// x.dds.<digits>[a] and x.dds.a
		var dds = name.LastIndexOf(".dds.", StringComparison.OrdinalIgnoreCase);
		if (dds > 0)
		{
			var suffix = name.AsSpan(dds + 5);
			var digits = suffix.Length > 0 && suffix[^1] is 'a' or 'A' ? suffix[..^1] : suffix;
			if (suffix.Length > 0 && (digits.Length == 0 || digits.IndexOfAnyExceptInRange('0', '9') < 0)) return name[..(dds + 4)];
		}

		return null;
	}

	/// <summary>
	/// Moves companions out of <paramref name="items"/> into their parent's <see cref="ItemViewModel.Companions"/>
	/// </summary>
	public static List<ItemViewModel> Nest(List<ItemViewModel> items)
	{
		Dictionary<(VfsFolder?, String), ItemViewModel>? files = null;

		foreach (var item in items)
		{
			if (item.File != null && ParentName(item.Name) != null)
			{
				files = new Dictionary<(VfsFolder?, String), ItemViewModel>(items.Count);
				break;
			}
		}

		// Nothing to nest: the common case for most folders
		if (files == null) return items;

		foreach (var item in items)
		{
			if (item.File != null) files.TryAdd((item.Node.Parent, item.Name.ToLowerInvariant()), item);
		}

		var top = new List<ItemViewModel>(items.Count);

		foreach (var item in items)
		{
			if (item.File != null && ParentName(item.Name) is { } parentName && files.TryGetValue((item.Node.Parent, parentName.ToLowerInvariant()), out var parent) && parent != item)
			{
				(parent.Companions ??= new List<ItemViewModel>()).Add(item);
				item.NestedUnder = parent;
			}
			else
			{
				top.Add(item);
			}
		}

		foreach (var item in top)
		{
			// Mips in numeric order (.dds.2 before .dds.10)
			item.Companions?.Sort((a, b) => a.Name.Length != b.Name.Length ? a.Name.Length.CompareTo(b.Name.Length) : String.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
		}

		return top;
	}

	/// <summary>
	/// The rows to show: each item, followed by its companions when expanded
	/// </summary>
	public static List<ItemViewModel> Flatten(IReadOnlyList<ItemViewModel> top)
	{
		var rows = new List<ItemViewModel>(top.Count);

		foreach (var item in top)
		{
			rows.Add(item);
			if (item.IsExpanded && item.Companions != null) rows.AddRange(item.Companions);
		}

		return rows;
	}
}
