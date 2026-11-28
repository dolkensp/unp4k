using System.Text.RegularExpressions;
using unp4k.archive.Vfs;

namespace unp4k.gui.ViewModels;

/// <summary>
/// Groups companion files under the file they belong to, like Visual Studio's file nesting:
/// <list type="bullet">
/// <item>model geometry: <c>x.cgfm</c> under <c>x.cgf</c> (also .cgam, .skinm, .chrm)</item>
/// <item>levels of detail: <c>x_lod1.cgf</c> under <c>x.cgf</c> (and its <c>x_lod1.cgfm</c> with it)</item>
/// <item>split textures: <c>x.dds.1</c>…<c>x.dds.N</c>, <c>x.dds.a</c> and <c>x.dds.Na</c> under <c>x.dds</c></item>
/// </list>
/// A companion nests under the outermost file of its chain that is in the same list and folder.
/// </summary>
public static partial class FileNesting
{
	private static readonly (String Companion, String Parent)[] Extensions =
	{
		(".cgfm", ".cgf"),
		(".cgam", ".cga"),
		(".skinm", ".skin"),
		(".chrm", ".chr"),
	};

	[GeneratedRegex(@"^(?<base>.+)_lod\d+(?<ext>\.(cgf|cga|skin|chr))$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
	private static partial Regex LevelOfDetail();

	/// <summary>
	/// The name of the file a companion belongs to (one step), or null if it is not a companion
	/// </summary>
	public static String? ParentName(String name)
	{
		foreach (var (companion, parent) in Extensions)
		{
			if (name.EndsWith(companion, StringComparison.OrdinalIgnoreCase)) return name[..^companion.Length] + parent;
		}

		// x_lod1.cgf -> x.cgf
		if (LevelOfDetail().Match(name) is { Success: true } lod) return lod.Groups["base"].Value + lod.Groups["ext"].Value;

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
	/// Groups items under the outermost file each one's chain of parents reaches (only files with a
	/// parent in the list move; the order of the rest is kept). Companions are in natural order.
	/// </summary>
	public static List<(T Item, List<T>? Companions)> Group<T>(IReadOnlyList<T> items, Func<T, VfsNode> node)
	{
		Dictionary<(VfsFolder?, String), Int32>? byName = null;

		for (var i = 0; i < items.Count; i++)
		{
			if (node(items[i]) is VfsFile file && ParentName(file.Name) != null)
			{
				byName = new Dictionary<(VfsFolder?, String), Int32>(items.Count);
				break;
			}
		}

		// Nothing to nest: the common case for most folders
		if (byName == null) return items.Select(i => (i, (List<T>?)null)).ToList();

		for (var i = 0; i < items.Count; i++)
		{
			if (node(items[i]) is VfsFile file) byName.TryAdd((file.Parent, file.Name.ToLowerInvariant()), i);
		}

		// Each file's outermost ancestor in the list (itself if none)
		var root = new Int32[items.Count];

		for (var i = 0; i < items.Count; i++)
		{
			root[i] = i;
			if (node(items[i]) is not VfsFile file) continue;

			var name = file.Name;
			for (var step = 0; step < 4 && ParentName(name) is { } parentName; step++)
			{
				// Follow the chain through names that are not in the list too (x_lod1.cgfm -> x_lod1.cgf -> x.cgf)
				name = parentName;
				if (byName.TryGetValue((file.Parent, parentName.ToLowerInvariant()), out var parent) && parent != i) root[i] = parent;
			}
		}

		var groups = new Dictionary<Int32, List<T>>();
		for (var i = 0; i < items.Count; i++)
		{
			if (root[i] != i) (groups.TryGetValue(root[i], out var list) ? list : groups[root[i]] = new List<T>()).Add(items[i]);
		}

		var result = new List<(T, List<T>?)>(items.Count - groups.Values.Sum(g => g.Count));
		for (var i = 0; i < items.Count; i++)
		{
			if (root[i] != i) continue;

			var companions = groups.GetValueOrDefault(i);
			companions?.Sort((a, b) => NaturalCompare(node(a).Name, node(b).Name));
			result.Add((items[i], companions));
		}

		return result;
	}

	/// <summary>
	/// Moves companions out of <paramref name="items"/> into their parent's <see cref="ItemViewModel.Companions"/>
	/// </summary>
	public static List<ItemViewModel> Nest(List<ItemViewModel> items)
	{
		var groups = Group(items, i => i.Node);
		if (groups.Count == items.Count) return items;

		var top = new List<ItemViewModel>(groups.Count);

		foreach (var (item, companions) in groups)
		{
			if (companions != null)
			{
				item.Companions = companions;
				foreach (var companion in companions) companion.NestedUnder = item;
			}

			top.Add(item);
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

	/// <summary>
	/// Compares names with runs of digits as numbers (lod2 before lod10, .dds.2 before .dds.10)
	/// </summary>
	public static Int32 NaturalCompare(String a, String b)
	{
		Int32 i = 0, j = 0;

		while (i < a.Length && j < b.Length)
		{
			if (Char.IsDigit(a[i]) && Char.IsDigit(b[j]))
			{
				var startA = i; var startB = j;
				while (i < a.Length && Char.IsDigit(a[i])) i++;
				while (j < b.Length && Char.IsDigit(b[j])) j++;

				var numberA = a.AsSpan(startA, i - startA).TrimStart('0');
				var numberB = b.AsSpan(startB, j - startB).TrimStart('0');
				if (numberA.Length != numberB.Length) return numberA.Length.CompareTo(numberB.Length);

				var digits = numberA.SequenceCompareTo(numberB);
				if (digits != 0) return digits;
				continue;
			}

			var c = Char.ToLowerInvariant(a[i]).CompareTo(Char.ToLowerInvariant(b[j]));
			if (c != 0) return c;
			i++; j++;
		}

		return (a.Length - i).CompareTo(b.Length - j);
	}
}
