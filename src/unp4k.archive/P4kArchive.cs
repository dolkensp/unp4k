using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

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
	/// Reads a Star Citizen .p4k (zip64 with Cloud Imperium extensions; see docs/p4k-format.md), or
	/// any ordinary zip, straight from a memory map. The index keeps one 8-byte central directory
	/// offset per entry; everything else is read from the mapped pages when asked for, and the
	/// folder tree is built without allocating per entry.
	/// </summary>
	public sealed partial class P4kArchive : IDisposable
	{
		/// <summary>
		/// Public CryEngine key used for p4k entry encryption
		/// </summary>
		public static readonly Byte[] DefaultKey = { 0x5E, 0x7A, 0x20, 0x02, 0x30, 0x2E, 0xEB, 0x1A, 0x3B, 0xB6, 0x17, 0xC3, 0x0F, 0xDE, 0x1E, 0x47 };

		public const UInt16 MethodStored = 0;
		public const UInt16 MethodDeflate = 8;
		public const UInt16 MethodZstd = 100;

		// Where the hash and signature sit within the Cloud Imperium central extra (from its layout)
		private static readonly Int32 CigSignatureOffset = (Int32)Marshal.OffsetOf<CigCentralExtra>(nameof(CigCentralExtra.Signature));
		private static readonly Int32 CigSha256Offset = (Int32)Marshal.OffsetOf<CigCentralExtra>(nameof(CigCentralExtra.Sha256));

		private readonly Int64[] _centralOffsets;
		private readonly Byte[] _key;
		private readonly List<IDisposable> _owned = new();

		/// <summary>
		/// File wrappers created so far, so each entry has one wrapper wherever it is reached from
		/// (a folder listing or a search result) without building whole folders
		/// </summary>
		internal readonly ConcurrentDictionary<Int32, Vfs.P4kFile> Files = new();

		public MemoryRegion Region { get; }

		/// <summary>
		/// How contents are presented; shared with archives nested inside this one
		/// </summary>
		public VfsOptions Options { get; internal set; } = new();

		public Int32 Count => this._centralOffsets.Length;

		/// <summary>
		/// Start of the central directory; entry data must end before it
		/// </summary>
		public Int64 CentralDirectoryOffset { get; }

		/// <summary>
		/// Time taken to read the index and build the folder tree
		/// </summary>
		public TimeSpan LoadTime { get; }

		/// <summary>
		/// Of <see cref="LoadTime"/>, the time spent reading the central directory
		/// </summary>
		public TimeSpan IndexTime { get; }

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
			if (centralOffset < 0 || centralSize < 0 || centralOffset > region.Length - centralSize) throw new InvalidDataException("Central directory lies outside the file");

			this.CentralDirectoryOffset = centralOffset;
			this._centralOffsets = new Int64[count];

			var offset = centralOffset;
			var end = centralOffset + centralSize;

			var headerSize = Zip.SizeOf<CentralDirectoryHeader>();

			for (var i = 0; i < count; i++)
			{
				if (offset + headerSize > end) throw new InvalidDataException($"Central directory entry {i} runs past the directory");

				var header = Zip.Read<CentralDirectoryHeader>(region.Span(offset, headerSize));
				if (header.Signature != ZipSignatures.CentralHeader) throw new InvalidDataException($"Bad central directory entry {i} at 0x{offset:X}");

				this._centralOffsets[i] = offset;
				offset += header.RecordLength;

				if (offset > end) throw new InvalidDataException($"Central directory entry {i} runs past the directory");
			}

			this.IndexTime = stopwatch.Elapsed;
			this._directories = new DirectoryTable(this);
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
			var endSize = Zip.SizeOf<EndOfCentralDirectory>();

			// The end record is followed by a comment of up to 64 KB; search backwards for it
			var minimum = Math.Max(0, region.Length - endSize - UInt16.MaxValue);
			var position = -1L;

			for (var candidate = region.Length - endSize; candidate >= minimum; candidate--)
			{
				if (region.UInt32(candidate) == ZipSignatures.EndOfCentralDirectory)
				{
					position = candidate;
					break;
				}
			}

			if (position < 0) throw new InvalidDataException("Not a zip/p4k archive (no end of central directory)");

			var end = Zip.Read<EndOfCentralDirectory>(region.Span(position, endSize));
			Int64 count = end.EntriesTotal, size = end.CentralDirectorySize, offset = end.CentralDirectoryOffset;

			// Zip64: a locator sits immediately before the end record
			var locatorSize = Zip.SizeOf<Zip64Locator>();

			if (position >= locatorSize && region.UInt32(position - locatorSize) == ZipSignatures.Zip64Locator)
			{
				var locator = Zip.Read<Zip64Locator>(region.Span(position - locatorSize, locatorSize));
				var zip64Offset = (Int64)locator.Zip64EndOffset;
				var zip64Size = Zip.SizeOf<Zip64EndOfCentralDirectory>();

				if (zip64Offset < 0 || zip64Offset > region.Length - zip64Size) throw new InvalidDataException("Bad zip64 end of central directory");

				var zip64 = Zip.Read<Zip64EndOfCentralDirectory>(region.Span(zip64Offset, zip64Size));
				if (zip64.Signature != ZipSignatures.Zip64EndOfCentralDirectory) throw new InvalidDataException("Bad zip64 end of central directory");

				count = (Int64)zip64.EntriesTotal;
				size = (Int64)zip64.CentralDirectorySize;
				offset = (Int64)zip64.CentralDirectoryOffset;
			}

			return (count, offset, size);
		}

		#region Entries

		private CentralDirectoryHeader GetCentralHeader(Int32 index) => Zip.Read<CentralDirectoryHeader>(this.Region.Span(this._centralOffsets[index], Zip.SizeOf<CentralDirectoryHeader>()));

		public ReadOnlySpan<Byte> GetNameBytes(Int32 index)
		{
			var central = this._centralOffsets[index];
			var header = this.GetCentralHeader(index);
			return this.Region.Span(central + Zip.SizeOf<CentralDirectoryHeader>(), header.NameLength);
		}

		public String GetName(Int32 index) => Encoding.UTF8.GetString(this.GetNameBytes(index));

		private ReadOnlySpan<Byte> GetCentralExtra(Int32 index, Int32 nameLength, Int32 extraLength) =>
			this.Region.Span(this._centralOffsets[index] + Zip.SizeOf<CentralDirectoryHeader>() + nameLength, extraLength);

		/// <summary>
		/// Reads an entry's details from the central directory (no allocation)
		/// </summary>
		public P4kEntry GetEntry(Int32 index)
		{
			var header = this.GetCentralHeader(index);
			var extra = this.GetCentralExtra(index, header.NameLength, header.ExtraLength);

			Int64 size = header.Size, compressedSize = header.CompressedSize, localOffset = header.LocalHeaderOffset;
			Boolean encrypted = false, cig = false;

			if (extra.Length == Zip.SizeOf<CigCentralExtra>())
			{
				var cigExtra = Zip.Read<CigCentralExtra>(extra);

				if (cigExtra.IsValid)
				{
					// Cloud Imperium always writes every zip64 field
					size = (Int64)cigExtra.Zip64.Size;
					compressedSize = (Int64)cigExtra.Zip64.CompressedSize;
					localOffset = (Int64)cigExtra.Zip64.LocalHeaderOffset;
					encrypted = cigExtra.Encryption != 0;
					cig = true;
				}
			}

			if (!cig) ReadZip64Extra(extra, ref size, ref compressedSize, ref localOffset);

			return new P4kEntry(index, header.Method, encrypted, size, compressedSize, localOffset, header.Crc, DosToDateTime(header.ModifiedDate, header.ModifiedTime), header.NameLength, cig);
		}

		/// <summary>
		/// A block of the Cloud Imperium central extra, or empty for ordinary zips
		/// </summary>
		private ReadOnlySpan<Byte> GetCigBlock(Int32 index, Int32 offset, Int32 length)
		{
			var header = this.GetCentralHeader(index);
			var extra = this.GetCentralExtra(index, header.NameLength, header.ExtraLength);

			if (extra.Length != Zip.SizeOf<CigCentralExtra>() || !Zip.Read<CigCentralExtra>(extra).IsValid) return ReadOnlySpan<Byte>.Empty;

			return extra.Slice(offset, length);
		}

		/// <summary>
		/// The SHA-256 of an entry's stored bytes, from a Cloud Imperium archive (empty otherwise)
		/// </summary>
		public ReadOnlySpan<Byte> GetStoredSha256(Int32 index) => this.GetCigBlock(index, CigSha256Offset, 32);

		/// <summary>
		/// The 128-byte block (0x5000) that is most likely a signature; empty for ordinary zips
		/// </summary>
		public ReadOnlySpan<Byte> GetSignature(Int32 index) => this.GetCigBlock(index, CigSignatureOffset, 128);

		private static void ReadZip64Extra(ReadOnlySpan<Byte> extra, ref Int64 size, ref Int64 compressedSize, ref Int64 localOffset)
		{
			var position = 0;

			var blockHeaderSize = Zip.SizeOf<ExtraBlockHeader>();

			while (position + blockHeaderSize <= extra.Length)
			{
				var block = Zip.Read<ExtraBlockHeader>(extra.Slice(position));
				var data = extra.Slice(position + blockHeaderSize, Math.Min(block.Length, extra.Length - position - blockHeaderSize));

				if (block.Id == ExtraBlockIds.Zip64)
				{
					// Only the fields that overflowed are present, in this order
					var field = 0;
					if (size == UInt32.MaxValue && field + 8 <= data.Length) { size = BitConverter.ToInt64(data.Slice(field, 8)); field += 8; }
					if (compressedSize == UInt32.MaxValue && field + 8 <= data.Length) { compressedSize = BitConverter.ToInt64(data.Slice(field, 8)); field += 8; }
					if (localOffset == UInt32.MaxValue && field + 8 <= data.Length) { localOffset = BitConverter.ToInt64(data.Slice(field, 8)); }
					return;
				}

				position += blockHeaderSize + block.Length;
			}
		}

		private static DateTime? DosToDateTime(UInt16 date, UInt16 time)
		{
			Int32 year = 1980 + (date >> 9), month = (date >> 5) & 0x0F, day = date & 0x1F;
			Int32 hour = (time >> 11) & 0x1F, minute = (time >> 5) & 0x3F, second = (time & 0x1F) * 2;

			if (month < 1 || month > 12 || day < 1 || day > DateTime.DaysInMonth(year, month) || hour > 23 || minute > 59 || second > 59) return null;

			return new DateTime(year, month, day, hour, minute, second, DateTimeKind.Local);
		}

		/// <summary>
		/// Offset of the entry's stored (possibly encrypted and compressed) data. For Cloud Imperium
		/// archives it is computed (data is 4096-aligned after the local header); other zips read the
		/// local header.
		/// </summary>
		public Int64 GetDataOffset(in P4kEntry entry)
		{
			if (entry.IsCigLayout) return AlignUp(entry.LocalHeaderOffset + Zip.SizeOf<LocalFileHeader>() + entry.NameLength + Zip.CigMinimumLocalExtra, Zip.CigAlignment);

			return this.ReadLocalDataOffset(entry);
		}

		private Int64 ReadLocalDataOffset(in P4kEntry entry)
		{
			var local = this.ReadLocalHeader(entry);
			return entry.LocalHeaderOffset + Zip.SizeOf<LocalFileHeader>() + local.NameLength + local.ExtraLength;
		}

		private LocalFileHeader ReadLocalHeader(in P4kEntry entry)
		{
			var size = Zip.SizeOf<LocalFileHeader>();
			var offset = entry.LocalHeaderOffset;

			if (offset < 0 || offset > this.Region.Length - size) throw new InvalidDataException($"Local header for entry {entry.Index} lies outside the file");

			var header = Zip.Read<LocalFileHeader>(this.Region.Span(offset, size));
			if (header.Signature != ZipSignatures.LocalHeader && header.Signature != ZipSignatures.EncryptedLocalHeader) throw new InvalidDataException($"Bad local header for entry {entry.Index} at 0x{offset:X}");

			return header;
		}

		private static Int64 AlignUp(Int64 value, Int64 alignment) => (value + alignment - 1) / alignment * alignment;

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

	/// <param name="NameLength">Length in bytes of the entry's name</param>
	/// <param name="IsCigLayout">The entry has Cloud Imperium's extra data (SHA-256, signature, aligned data)</param>
	public readonly record struct P4kEntry(Int32 Index, UInt16 Method, Boolean IsEncrypted, Int64 Size, Int64 CompressedSize, Int64 LocalHeaderOffset, UInt32 Crc32, DateTime? Modified, Int32 NameLength = 0, Boolean IsCigLayout = false)
	{
		public String MethodName => this.Method switch
		{
			P4kArchive.MethodStored => "Store",
			P4kArchive.MethodDeflate => "Deflate",
			P4kArchive.MethodZstd => "Zstd",
			_ => $"Method {this.Method}",
		};
	}
}
