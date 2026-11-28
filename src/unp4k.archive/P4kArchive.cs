using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace unp4k.archive
{
	/// <summary>
	/// Settings that change how archive contents are presented
	/// </summary>
	public sealed class VfsOptions
	{
		/// <summary>
		/// Convert CryXML to XML and open containers (.dcb, .socpak, .pak, .zip) as folders. When off,
		/// every file is shown and extracted exactly as stored.
		/// </summary>
		public Boolean Decode { get; set; } = true;
	}

	/// <summary>
	/// Reads a Star Citizen .p4k (a zip64 archive with CryEngine AES encryption and zstd) straight
	/// from a memory map. The index holds one central directory offset per entry (8 bytes); names,
	/// sizes and flags are read from the mapped central directory when asked for.
	/// </summary>
	public sealed class P4kArchive : IDisposable
	{
		/// <summary>
		/// Public CryEngine key used for p4k entry encryption
		/// </summary>
		public static readonly Byte[] DefaultKey = { 0x5E, 0x7A, 0x20, 0x02, 0x30, 0x2E, 0xEB, 0x1A, 0x3B, 0xB6, 0x17, 0xC3, 0x0F, 0xDE, 0x1E, 0x47 };

		public const UInt16 MethodStored = 0;
		public const UInt16 MethodDeflate = 8;
		public const UInt16 MethodZstd = 100;

		private const UInt32 LocalHeaderSignature = 0x04034B50;
		private const UInt32 EncryptedLocalHeaderSignature = 0x14034B50;
		private const UInt32 CentralHeaderSignature = 0x02014B50;
		private const UInt32 EndOfCentralDirectorySignature = 0x06054B50;
		private const UInt32 Zip64LocatorSignature = 0x07064B50;
		private const UInt32 Zip64EndOfCentralDirectorySignature = 0x06064B50;

		private readonly Int64[] _centralOffsets;
		private readonly Byte[] _key;
		private readonly List<IDisposable> _owned = new();

		/// <summary>
		/// File wrappers created so far, so each entry has one wrapper wherever it is reached from
		/// (a folder listing or a search result) without building whole folders
		/// </summary>
		internal readonly System.Collections.Concurrent.ConcurrentDictionary<Int32, Vfs.P4kFile> Files = new();

		public MemoryRegion Region { get; }

		/// <summary>
		/// How contents are presented; shared with archives nested inside this one
		/// </summary>
		public VfsOptions Options { get; internal set; } = new();
		public Int32 Count => this._centralOffsets.Length;
		public P4kDirectory Root { get; }

		/// <summary>
		/// Time taken to read the index and build the folder tree
		/// </summary>
		public TimeSpan LoadTime { get; }

		/// <summary>
		/// Of <see cref="LoadTime"/>, the time spent reading the central directory
		/// </summary>
		public TimeSpan IndexTime { get; }

		private Dictionary<String, P4kDirectory> _directories = null!;

		public static P4kArchive Open(String path, Byte[]? key = null)
		{
			var region = MemoryRegion.MapFile(path);

			try
			{
				var archive = new P4kArchive(region, key);
				archive._owned.Add(region);
				return archive;
			}
			catch
			{
				region.Dispose();
				throw;
			}
		}

		/// <summary>
		/// Opens an archive held in a region (for example a stored zip inside another archive).
		/// The caller keeps ownership of the region unless it is passed to <see cref="Own"/>.
		/// </summary>
		public P4kArchive(MemoryRegion region, Byte[]? key = null)
		{
			var stopwatch = Stopwatch.StartNew();

			this.Region = region;
			this._key = key ?? DefaultKey;

			var (count, centralOffset, centralSize) = this.ReadEndOfCentralDirectory();

			if (count > Array.MaxLength) throw new InvalidDataException($"Too many entries ({count})");

			this._centralOffsets = new Int64[count];

			var offset = centralOffset;
			var end = centralOffset + centralSize;

			for (var i = 0; i < count; i++)
			{
				if (offset + 46 > end || region.UInt32(offset) != CentralHeaderSignature) throw new InvalidDataException($"Bad central directory entry {i} at 0x{offset:X}");

				this._centralOffsets[i] = offset;
				offset += 46 + region.UInt16(offset + 28) + region.UInt16(offset + 30) + region.UInt16(offset + 32);
			}

			this.IndexTime = stopwatch.Elapsed;
			this.Root = this.BuildTree();
			this.LoadTime = stopwatch.Elapsed;
		}

		/// <summary>
		/// Disposes <paramref name="resource"/> together with this archive
		/// </summary>
		public void Own(IDisposable resource)
		{
			lock (this._owned) this._owned.Add(resource);
		}

		private (Int64 count, Int64 offset, Int64 size) ReadEndOfCentralDirectory()
		{
			var region = this.Region;

			// The end record is 22 bytes plus a comment of up to 64 KB
			var minimum = Math.Max(0, region.Length - 22 - UInt16.MaxValue);
			var eocd = -1L;

			for (var position = region.Length - 22; position >= minimum; position--)
			{
				if (region.UInt32(position) == EndOfCentralDirectorySignature)
				{
					eocd = position;
					break;
				}
			}

			if (eocd < 0) throw new InvalidDataException("Not a zip/p4k archive (no end of central directory)");

			Int64 count = region.UInt16(eocd + 10);
			Int64 size = region.UInt32(eocd + 12);
			Int64 offset = region.UInt32(eocd + 16);

			// Zip64: a locator sits immediately before the end record
			if (eocd >= 20 && region.UInt32(eocd - 20) == Zip64LocatorSignature)
			{
				var zip64 = (Int64)region.UInt64(eocd - 20 + 8);

				if (region.UInt32(zip64) != Zip64EndOfCentralDirectorySignature) throw new InvalidDataException("Bad zip64 end of central directory");

				count = (Int64)region.UInt64(zip64 + 32);
				size = (Int64)region.UInt64(zip64 + 40);
				offset = (Int64)region.UInt64(zip64 + 48);
			}

			return (count, offset, size);
		}

		#region Entries

		public ReadOnlySpan<Byte> GetNameBytes(Int32 index)
		{
			var central = this._centralOffsets[index];
			return this.Region.Span(central + 46, this.Region.UInt16(central + 28));
		}

		public String GetName(Int32 index) => Encoding.UTF8.GetString(this.GetNameBytes(index));

		/// <summary>
		/// Reads an entry's details from the central directory
		/// </summary>
		public P4kEntry GetEntry(Int32 index)
		{
			var region = this.Region;
			var central = this._centralOffsets[index];

			var method = region.UInt16(central + 10);
			var dosTime = region.UInt16(central + 12);
			var dosDate = region.UInt16(central + 14);
			var crc = region.UInt32(central + 16);
			Int64 compressedSize = region.UInt32(central + 20);
			Int64 size = region.UInt32(central + 24);
			var nameLength = region.UInt16(central + 28);
			var extraLength = region.UInt16(central + 30);
			Int64 localOffset = region.UInt32(central + 42);

			var extra = region.Span(central + 46 + nameLength, extraLength);

			ReadZip64Extra(extra, ref size, ref compressedSize, ref localOffset);

			// CryEngine marks encrypted entries in its own extra data block
			var encrypted = extra.Length > 168 && extra[168] != 0;

			return new P4kEntry(index, method, encrypted, size, compressedSize, localOffset, crc, DosToDateTime(dosDate, dosTime));
		}

		private static void ReadZip64Extra(ReadOnlySpan<Byte> extra, ref Int64 size, ref Int64 compressedSize, ref Int64 localOffset)
		{
			var position = 0;

			while (position + 4 <= extra.Length)
			{
				var id = BitConverter.ToUInt16(extra.Slice(position, 2));
				var length = BitConverter.ToUInt16(extra.Slice(position + 2, 2));
				var data = extra.Slice(position + 4, Math.Min(length, extra.Length - position - 4));

				if (id == 0x0001)
				{
					// Only the fields that overflowed are present, in this order
					var field = 0;
					if (size == UInt32.MaxValue && field + 8 <= data.Length) { size = BitConverter.ToInt64(data.Slice(field, 8)); field += 8; }
					if (compressedSize == UInt32.MaxValue && field + 8 <= data.Length) { compressedSize = BitConverter.ToInt64(data.Slice(field, 8)); field += 8; }
					if (localOffset == UInt32.MaxValue && field + 8 <= data.Length) { localOffset = BitConverter.ToInt64(data.Slice(field, 8)); }
					return;
				}

				position += 4 + length;
			}
		}

		private static DateTime? DosToDateTime(UInt16 date, UInt16 time)
		{
			try
			{
				return new DateTime(1980 + (date >> 9), Math.Max(1, (date >> 5) & 0x0F), Math.Max(1, date & 0x1F), (time >> 11) & 0x1F, (time >> 5) & 0x3F, (time & 0x1F) * 2, DateTimeKind.Local);
			}
			catch (ArgumentOutOfRangeException)
			{
				return null;
			}
		}

		/// <summary>
		/// Offset of the entry's (possibly encrypted and compressed) data in the region
		/// </summary>
		public Int64 GetDataOffset(in P4kEntry entry)
		{
			var region = this.Region;
			var local = entry.LocalHeaderOffset;
			var signature = region.UInt32(local);

			if (signature != LocalHeaderSignature && signature != EncryptedLocalHeaderSignature) throw new InvalidDataException($"Bad local header for entry {entry.Index} at 0x{local:X}");

			return local + 30 + region.UInt16(local + 26) + region.UInt16(local + 28);
		}

		/// <summary>
		/// Opens an entry's decoded contents. A stored, unencrypted entry is a zero-copy view of the
		/// map and is seekable; other entries decompress as they are read.
		/// </summary>
		public Stream Open(Int32 index) => this.Open(this.GetEntry(index));

		public Stream Open(in P4kEntry entry)
		{
			var stream = this.Region.OpenStream(this.GetDataOffset(entry), entry.CompressedSize);

			if (entry.IsEncrypted) stream = this.Decrypt(stream, entry.CompressedSize);

			switch (entry.Method)
			{
				case MethodStored:
					return stream;

				case MethodDeflate:
					return new DeflateStream(stream, CompressionMode.Decompress);

				case MethodZstd:
					// Some entries are marked zstd but are stored as-is; check the frame magic
					Span<Byte> magic = stackalloc Byte[4];
					var read = stream.Read(magic);
					stream.Position = 0;

					if (read == 4 && magic[0] == 0x28 && magic[1] == 0xB5 && magic[2] == 0x2F && magic[3] == 0xFD) return new ZstdSharp.DecompressionStream(stream);

					return stream;

				default:
					stream.Dispose();
					throw new NotSupportedException($"Compression method {entry.Method} is not supported");
			}
		}

		private Stream Decrypt(Stream encrypted, Int64 length)
		{
			if (length > Int32.MaxValue) throw new NotSupportedException("Encrypted entries over 2 GB are not supported");

			var cipherText = new Byte[length];
			encrypted.ReadExactly(cipherText);
			encrypted.Dispose();

			using var aes = Aes.Create();
			aes.Key = this._key;

			var plainText = aes.DecryptCbc(cipherText, new Byte[16], PaddingMode.None);

			// Encrypted entries are padded with NULs; trim them as CryEngine does
			var end = plainText.Length;
			while (end > 0 && plainText[end - 1] == 0) end--;

			return new MemoryStream(plainText, 0, end, writable: false);
		}

		/// <summary>
		/// Gives a region holding an entry's decoded contents: a zero-copy slice for a stored,
		/// unencrypted entry, otherwise the entry decompressed to a mapped temporary file that is
		/// deleted when the archive is disposed.
		/// </summary>
		public MemoryRegion OpenRegion(Int32 index, CancellationToken cancellationToken = default)
		{
			var entry = this.GetEntry(index);

			if (entry.Method == MethodStored && !entry.IsEncrypted) return this.Region.Slice(this.GetDataOffset(entry), entry.Size);

			var region = TempFileRegion.Create(this.Open(entry), cancellationToken);
			this.Own(region);
			return region;
		}

		#endregion

		#region Folder tree

		private P4kDirectory BuildTree()
		{
			var root = new P4kDirectory(String.Empty, null);
			var directories = this._directories = new Dictionary<String, P4kDirectory>(StringComparer.OrdinalIgnoreCase) { [String.Empty] = root };
			var files = new Dictionary<P4kDirectory, List<Int32>>();

			// Entries are mostly grouped by folder, so remember the last folder and skip the lookup
			// (and the string it needs) while the folder part of the name is unchanged
			var lastFolder = Array.Empty<Byte>();
			var lastDirectory = root;

			for (var index = 0; index < this.Count; index++)
			{
				var name = this.GetNameBytes(index);
				var separator = name.LastIndexOfAny((Byte)'/', (Byte)'\\');
				var folder = separator < 0 ? ReadOnlySpan<Byte>.Empty : name.Slice(0, separator);

				P4kDirectory directory;

				if (folder.SequenceEqual(lastFolder))
				{
					directory = lastDirectory;
				}
				else
				{
					directory = GetDirectory(directories, NormalisePath(folder));
					lastFolder = folder.ToArray();
					lastDirectory = directory;
				}

				// Names ending in a separator are folder entries
				if (separator == name.Length - 1) continue;

				if (!files.TryGetValue(directory, out var list)) files[directory] = list = new List<Int32>();
				list.Add(index);
			}

			foreach (var (directory, list) in files) directory.FileIndexes = list.ToArray();

			return root;
		}

		/// <summary>
		/// The directory at a '/' or '\\' separated path (case-insensitive), or null
		/// </summary>
		public P4kDirectory? FindDirectory(String path)
		{
			path = path.Replace('\\', '/').Trim('/');
			return this._directories.TryGetValue(path, out var directory) ? directory : null;
		}

		/// <summary>
		/// The directory holding an entry
		/// </summary>
		public P4kDirectory GetDirectory(Int32 index)
		{
			var name = this.GetNameBytes(index);
			var separator = name.LastIndexOfAny((Byte)'/', (Byte)'\\');
			return this._directories[separator < 0 ? String.Empty : NormalisePath(name.Slice(0, separator))];
		}

		private static String NormalisePath(ReadOnlySpan<Byte> path)
		{
			var text = Encoding.UTF8.GetString(path);
			return text.IndexOf('\\') >= 0 ? text.Replace('\\', '/') : text;
		}

		private static P4kDirectory GetDirectory(Dictionary<String, P4kDirectory> directories, String path)
		{
			if (directories.TryGetValue(path, out var directory)) return directory;

			var separator = path.LastIndexOf('/');
			var parent = GetDirectory(directories, separator < 0 ? String.Empty : path.Substring(0, separator));

			directory = new P4kDirectory(path.Substring(separator + 1), parent);
			parent.ChildList.Add(directory);
			directories[path] = directory;

			return directory;
		}

		#endregion

		#region Search

		/// <summary>
		/// Finds entries whose path contains <paramref name="query"/> (ASCII case-insensitive),
		/// scanning names directly in the mapped central directory.
		/// </summary>
		public IEnumerable<Int32> Search(String query, CancellationToken cancellationToken = default)
		{
			var needle = Encoding.UTF8.GetBytes(query.Replace('\\', '/'));
			if (needle.Length == 0) yield break;

			for (var index = 0; index < this.Count; index++)
			{
				if ((index & 0x3FFF) == 0) cancellationToken.ThrowIfCancellationRequested();

				if (ContainsIgnoreCase(this.GetNameBytes(index), needle)) yield return index;
			}
		}

		internal static Boolean ContainsIgnoreCase(ReadOnlySpan<Byte> haystack, ReadOnlySpan<Byte> needle)
		{
			var first = needle[0];
			var start = 0;

			while (start <= haystack.Length - needle.Length)
			{
				// Vectorised jump to the next byte that could start a match
				var remaining = haystack.Slice(start, haystack.Length - needle.Length - start + 1);
				var found = first == '/'
					? remaining.IndexOfAny((Byte)'/', (Byte)'\\')
					: remaining.IndexOfAny(Lower(first), Upper(first));

				if (found < 0) return false;

				start += found;

				if (MatchesAt(haystack.Slice(start, needle.Length), needle)) return true;

				start++;
			}

			return false;
		}

		private static Boolean MatchesAt(ReadOnlySpan<Byte> candidate, ReadOnlySpan<Byte> needle)
		{
			for (var i = 1; i < needle.Length; i++)
			{
				var h = candidate[i];
				var n = needle[i];

				if (h == n || Lower(h) == Lower(n) || (n == '/' && h == '\\')) continue;

				return false;
			}

			return true;
		}

		private static Byte Lower(Byte b) => b >= 'A' && b <= 'Z' ? (Byte)(b + 32) : b;
		private static Byte Upper(Byte b) => b >= 'a' && b <= 'z' ? (Byte)(b - 32) : b;

		#endregion

		public void Dispose()
		{
			lock (this._owned)
			{
				// Dispose in reverse: nested archives before the regions they sit in
				for (var i = this._owned.Count - 1; i >= 0; i--) this._owned[i].Dispose();
				this._owned.Clear();
			}
		}
	}

	public readonly record struct P4kEntry(Int32 Index, UInt16 Method, Boolean IsEncrypted, Int64 Size, Int64 CompressedSize, Int64 LocalHeaderOffset, UInt32 Crc32, DateTime? Modified)
	{
		public String MethodName => this.Method switch
		{
			P4kArchive.MethodStored => "Store",
			P4kArchive.MethodDeflate => "Deflate",
			P4kArchive.MethodZstd => "Zstd",
			_ => $"Method {this.Method}",
		};
	}

	public sealed class P4kDirectory
	{
		internal readonly List<P4kDirectory> ChildList = new();

		public String Name { get; }
		public P4kDirectory? Parent { get; }
		public IReadOnlyList<P4kDirectory> Directories => this.ChildList;
		public Int32[] FileIndexes { get; internal set; } = Array.Empty<Int32>();

		/// <summary>
		/// Cached wrapper used by the virtual file system
		/// </summary>
		internal Object? Tag { get; set; }

		internal P4kDirectory(String name, P4kDirectory? parent)
		{
			this.Name = name;
			this.Parent = parent;
		}

		public override String ToString() => this.Name;
	}
}
