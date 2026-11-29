using System.Collections;
using System.Collections.Specialized;

namespace unp4k.gui.ViewModels;

/// <summary>
/// Hex dump lines generated on demand. It implements IList so the virtualizing list only asks for
/// the rows on screen instead of materialising every line.
/// </summary>
public sealed class HexLines : IReadOnlyList<String>, IList, INotifyCollectionChanged
{
	public const Int32 BytesPerLine = 16;

	private readonly Byte[] _data;

	public HexLines(Byte[] data) => this._data = data;

	public Int32 Count => (this._data.Length + BytesPerLine - 1) / BytesPerLine;

	public String this[Int32 index]
	{
		get
		{
			var offset = index * BytesPerLine;
			var length = Math.Min(BytesPerLine, this._data.Length - offset);
			// A 6-digit offset (hex is shown for at most 16 MB), then the bytes, then their characters
			var line = new Char[6 + 2 + BytesPerLine * 3 + 1 + BytesPerLine];
			Array.Fill(line, ' ');

			offset.ToString("X6").CopyTo(0, line, 0, 6);

			for (var i = 0; i < length; i++)
			{
				var b = this._data[offset + i];
				var column = 8 + i * 3 + (i >= 8 ? 1 : 0);
				line[column] = Hex(b >> 4);
				line[column + 1] = Hex(b & 0xF);
				line[8 + BytesPerLine * 3 + 1 + i] = b >= 0x20 && b < 0x7F ? (Char)b : '.';
			}

			return new String(line);
		}
	}

	private static Char Hex(Int32 nibble) => (Char)(nibble < 10 ? '0' + nibble : 'A' + nibble - 10);

	public IEnumerator<String> GetEnumerator()
	{
		for (var i = 0; i < this.Count; i++) yield return this[i];
	}

	IEnumerator IEnumerable.GetEnumerator() => this.GetEnumerator();

	// Read-only IList
	Object? IList.this[Int32 index] { get => this[index]; set => throw new NotSupportedException(); }
	Boolean IList.IsFixedSize => true;
	Boolean IList.IsReadOnly => true;
	Boolean ICollection.IsSynchronized => false;
	Object ICollection.SyncRoot => this;
	Int32 IList.Add(Object? value) => throw new NotSupportedException();
	void IList.Clear() => throw new NotSupportedException();
	Boolean IList.Contains(Object? value) => value is String s && this.IndexOf(s) >= 0;
	Int32 IList.IndexOf(Object? value) => value is String s ? this.IndexOf(s) : -1;
	void IList.Insert(Int32 index, Object? value) => throw new NotSupportedException();
	void IList.Remove(Object? value) => throw new NotSupportedException();
	void IList.RemoveAt(Int32 index) => throw new NotSupportedException();
	void ICollection.CopyTo(Array array, Int32 index) { for (var i = 0; i < this.Count; i++) array.SetValue(this[i], index + i); }

	// Lines are strings, so equal lines are indistinguishable; the offset prefix makes each unique
	private Int32 IndexOf(String line) => Int32.TryParse(line.AsSpan(0, 6), System.Globalization.NumberStyles.HexNumber, null, out var offset) ? offset / BytesPerLine : -1;

	// Never changes; present so the list control treats this as a live list rather than copying it
	public event NotifyCollectionChangedEventHandler? CollectionChanged { add { } remove { } }
}
