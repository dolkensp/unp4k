using unp4k.archive.Vfs;

namespace unp4k.gui.ViewModels;

/// <summary>
/// What the search box understands: words that must all appear in the path (in any order),
/// <c>ext:dds</c> or <c>*.dds</c> for an extension, and <c>type:model</c> (model, texture, audio,
/// material, xml, flash, animation, container) for a kind of file
/// </summary>
public sealed class SearchQuery
{
	public static readonly IReadOnlyDictionary<String, String[]> Types = new Dictionary<String, String[]>(StringComparer.OrdinalIgnoreCase)
	{
		["model"] = new[] { ".cgf", ".cga", ".skin", ".chr", ".cdf", ".obj" },
		["texture"] = new[] { ".dds", ".png", ".jpg", ".jpeg", ".tif", ".tga", ".gif", ".webp" },
		["image"] = new[] { ".dds", ".png", ".jpg", ".jpeg", ".tif", ".tga", ".gif", ".webp", ".svg" },
		["audio"] = new[] { ".wem", ".bnk", ".ogg", ".wav" },
		["material"] = new[] { ".mtl" },
		["xml"] = new[] { ".xml", ".mtl", ".cdf", ".chrparams", ".rmxml", ".entxml" },
		["flash"] = new[] { ".gfx", ".swf" },
		["animation"] = new[] { ".caf", ".dba", ".chrparams", ".bspace", ".comb", ".adb" },
		["container"] = new[] { ".socpak", ".pak", ".dcb", ".zip" },
		["font"] = new[] { ".ttf", ".otf" },
	};

	public IReadOnlyList<String> Words { get; private init; } = Array.Empty<String>();
	public IReadOnlyList<String> Extensions { get; private init; } = Array.Empty<String>();

	/// <summary>
	/// type: names that are not known (ignored, and said so)
	/// </summary>
	public IReadOnlyList<String> UnknownTypes { get; private init; } = Array.Empty<String>();

	/// <summary>
	/// What is passed to the archive's own (substring) search: the longest word, or the extension
	/// </summary>
	public String ArchiveQuery { get; private init; } = String.Empty;

	public static SearchQuery Parse(String text)
	{
		var words = new List<String>();
		var extensions = new List<String>();
		var unknown = new List<String>();

		foreach (var token in text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
		{
			if (token.StartsWith("ext:", StringComparison.OrdinalIgnoreCase) && token.Length > 4)
			{
				extensions.AddRange(token.Substring(4).Split(',', StringSplitOptions.RemoveEmptyEntries).Select(e => "." + e.TrimStart('.', '*')));
			}
			else if (token.StartsWith("*.") && token.Length > 2 && token.IndexOf('*', 1) < 0)
			{
				extensions.Add(token.Substring(1));
			}
			else if (token.StartsWith("type:", StringComparison.OrdinalIgnoreCase))
			{
				if (Types.TryGetValue(token.Substring(5), out var type)) extensions.AddRange(type);
				else unknown.Add(token.Substring(5));
			}
			else
			{
				words.Add(token.Replace('\\', '/'));
			}
		}

		var archive = words.OrderByDescending(w => w.Length).FirstOrDefault()
			?? (extensions.Count == 1 ? extensions[0] : ".");

		return new SearchQuery { Words = words, Extensions = extensions, ArchiveQuery = archive, UnknownTypes = unknown };
	}

	public Boolean Matches(VfsFile file)
	{
		if (this.Extensions.Count > 0 && !this.Extensions.Any(e => file.Name.EndsWith(e, StringComparison.OrdinalIgnoreCase))) return false;
		if (this.Words.Count <= 1) return true;

		var path = file.FullPath;
		foreach (var word in this.Words)
		{
			if (!path.Contains(word, StringComparison.OrdinalIgnoreCase)) return false;
		}

		return true;
	}
}
