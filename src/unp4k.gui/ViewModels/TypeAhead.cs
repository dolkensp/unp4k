namespace unp4k.gui.ViewModels;

/// <summary>
/// Type-ahead: typing a name's first letters selects it (letters typed within a second add up)
/// </summary>
public sealed class TypeAhead
{
	private String _typed = String.Empty;
	private DateTime _last;

	/// <summary>
	/// The first name starting with what has been typed, from the selection on (wrapping round)
	/// </summary>
	public Int32 Find(String text, IReadOnlyList<String> names, Int32 current)
	{
		var now = DateTime.UtcNow;
		this._typed = (now - this._last).TotalSeconds < 1 ? this._typed + text : text;
		this._last = now;
		if (names.Count == 0) return -1;

		// The same letter again steps through the names starting with it
		var repeat = this._typed.Length > 1 && this._typed.All(c => Char.ToLowerInvariant(c) == Char.ToLowerInvariant(this._typed[0]));
		var prefix = repeat ? this._typed.Substring(0, 1) : this._typed;
		var start = repeat || this._typed.Length == 1 ? current + 1 : Math.Max(0, current);

		for (var i = 0; i < names.Count; i++)
		{
			var index = (start + i) % names.Count;
			if (names[index].StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return index;
		}

		return -1;
	}
}
