using System;
using System.Buffers.Binary;

namespace unp4k.archive.Content
{
	/// <summary>
	/// Character customizer saves (.chf, Libs/CharacterCustomizer): a fixed 4 KB slot holding a
	/// 16-byte header and a zstd frame; the rest of the slot is not data (often 0xDEADBEEF fill).
	/// <code>
	/// 0  2  "BB"
	/// 2  2  varies per file (unknown)
	/// 4  4  varies per file: not CRC-32 or CRC-32C of the payload or the frame
	/// 8  4  compressed size (the zstd frame from offset 16)
	/// 12 4  uncompressed size
	/// </code>
	/// The payload is binary: counts, pairs of 16-bit values (most likely face blend weights), floats,
	/// and the items the character wears as CryGUIDs (two little-endian 64-bit halves) of DataForge
	/// records, 28 bytes apart: body, head, eyes, hair, eyebrows, eyelashes, facial hair, piercings…
	/// The first reference (at 8) is the tag database.
	/// </summary>
	public static class CharacterHeadFile
	{
		private const Int32 HeaderSize = 16;
		private const UInt32 ZstdMagic = 0xFD2FB528;

		public static Boolean IsCharacterHead(ReadOnlySpan<Byte> data) =>
			data.Length >= HeaderSize + 4 && data[0] == (Byte)'B' && data[1] == (Byte)'B' && BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(HeaderSize)) == ZstdMagic;

		/// <summary>
		/// Every offset in the payload holding a reference that <paramref name="resolve"/> knows,
		/// with what it resolves to
		/// </summary>
		public static System.Collections.Generic.List<(Int32 Offset, Guid Reference, String Record)> References(ReadOnlySpan<Byte> payload, Func<Guid, String?> resolve)
		{
			var found = new System.Collections.Generic.List<(Int32, Guid, String)>();

			for (var offset = 0; offset + 16 <= payload.Length; offset++)
			{
				var reference = CryGuid.Read(payload.Slice(offset));
				if (resolve(reference) is { } record) found.Add((offset, reference, record));
			}

			return found;
		}

		/// <summary>
		/// The decompressed payload, or null if this is not a character head file
		/// </summary>
		public static Byte[]? Unpack(ReadOnlySpan<Byte> data)
		{
			if (!IsCharacterHead(data)) return null;

			var packed = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(8));
			var size = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(12));
			if (packed <= 0 || HeaderSize + (Int64)packed > data.Length || size <= 0 || size > 16 << 20) return null;

			using var zstd = new ZstdSharp.Decompressor();
			var payload = zstd.Unwrap(data.Slice(HeaderSize, packed)).ToArray();
			return payload.Length == size ? payload : null;
		}
	}
}
