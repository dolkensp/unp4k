using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using unp4k.archive;

namespace unp4k.archive.tests;

/// <summary>
/// Writes archives for tests. By default they match a real Star Citizen .p4k (docs/p4k-format.md):
/// 4096-aligned local headers and data with a 0x0666 padding block, the 206-byte Cloud Imperium
/// central extra (whose block lengths include their headers), SHA-256 of the stored bytes,
/// CRC-32C of the decoded data, and AES encryption flagged in block 0x5002. With
/// <see cref="Cig"/> off it writes an ordinary zip (CRC-32, optional standard zip64).
/// </summary>
public sealed class P4kBuilder
{
	public sealed record Entry(String Name, Byte[] Data, UInt16 Method, Boolean Encrypt, Boolean EncryptedSignature);

	private readonly List<Entry> _entries = new();

	/// <summary>
	/// Cloud Imperium layout (implies zip64)
	/// </summary>
	public Boolean Cig { get; init; } = true;

	/// <summary>
	/// For ordinary zips: write standard zip64 records
	/// </summary>
	public Boolean Zip64 { get; init; } = true;

	public P4kBuilder Add(String name, Byte[] data, UInt16 method = P4kArchive.MethodStored, Boolean encrypt = false, Boolean encryptedSignature = false)
	{
		this._entries.Add(new Entry(name, data, method, encrypt, encryptedSignature));
		return this;
	}

	public P4kBuilder Add(String name, String text, UInt16 method = P4kArchive.MethodStored, Boolean encrypt = false) => this.Add(name, Encoding.UTF8.GetBytes(text), method, encrypt);

	public P4kBuilder AddFolder(String name) => this.Add(name.TrimEnd('/') + "/", Array.Empty<Byte>());

	public Byte[] ToArray()
	{
		using var stream = new MemoryStream();
		this.Write(stream);
		return stream.ToArray();
	}

	public void Write(String path)
	{
		using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
		this.Write(stream);
	}

	private const Int32 Alignment = 4096;

	public void Write(Stream output)
	{
		var zip64 = this.Cig || this.Zip64;
		var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
		var central = new MemoryStream();
		var cw = new BinaryWriter(central);

		foreach (var entry in this._entries)
		{
			var stored = Compress(entry.Data, entry.Method);
			if (entry.Encrypt) stored = Encrypt(stored);

			var name = Encoding.UTF8.GetBytes(entry.Name);
			var crc = this.Cig ? Crc32C.Compute(entry.Data) : Crc32(entry.Data);

			if (this.Cig) Pad(output, Alignment);
			var offset = output.Position;

			// Local header
			Byte[] localExtra;

			if (this.Cig)
			{
				// zip64 block, then a padding block so the data starts on the next boundary
				var dataOffset = AlignUp(offset + 30 + name.Length + 36, Alignment);
				localExtra = new Byte[dataOffset - offset - 30 - name.Length];
				CigZip64(entry.Data.Length, stored.Length, offset).CopyTo(localExtra, 0);
				BinaryPrimitives.WriteUInt16LittleEndian(localExtra.AsSpan(32), 0x0666);
				BinaryPrimitives.WriteUInt16LittleEndian(localExtra.AsSpan(34), (UInt16)(localExtra.Length - 32));
			}
			else
			{
				localExtra = zip64 ? StandardZip64(entry.Data.Length, stored.Length, offset) : Array.Empty<Byte>();
			}

			writer.Write(entry.EncryptedSignature ? 0x14034B50u : 0x04034B50u);
			writer.Write((UInt16)45);
			writer.Write((UInt16)0);
			writer.Write(entry.Method);
			writer.Write((UInt16)0x6000);                        // 12:00:00
			writer.Write((UInt16)((45 << 9) | (6 << 5) | 15));  // 2025-06-15
			writer.Write(crc);
			writer.Write(zip64 ? UInt32.MaxValue : (UInt32)stored.Length);
			writer.Write(zip64 ? UInt32.MaxValue : (UInt32)entry.Data.Length);
			writer.Write((UInt16)name.Length);
			writer.Write((UInt16)localExtra.Length);
			writer.Write(name);
			writer.Write(localExtra);
			writer.Flush();
			output.Write(stored);

			// Central directory record
			var extra = this.Cig ? CigCentralExtra(entry.Data.Length, stored, offset, entry.Encrypt, name) : zip64 ? StandardZip64(entry.Data.Length, stored.Length, offset) : Array.Empty<Byte>();

			cw.Write(0x02014B50u);
			cw.Write((UInt16)(this.Cig ? 0x2E : 45));
			cw.Write((UInt16)45);
			cw.Write((UInt16)0);
			cw.Write(entry.Method);
			cw.Write((UInt16)0x6000);
			cw.Write((UInt16)((45 << 9) | (6 << 5) | 15));
			cw.Write(crc);
			cw.Write(zip64 ? UInt32.MaxValue : (UInt32)stored.Length);
			cw.Write(zip64 ? UInt32.MaxValue : (UInt32)entry.Data.Length);
			cw.Write((UInt16)name.Length);
			cw.Write((UInt16)extra.Length);
			cw.Write((UInt16)0);
			cw.Write((UInt16)(this.Cig ? 0xFFFF : 0));
			cw.Write((UInt16)0);
			cw.Write(0u);
			cw.Write(zip64 ? UInt32.MaxValue : (UInt32)offset);
			cw.Write(name);
			cw.Write(extra);
		}

		if (this.Cig) Pad(output, Alignment);

		cw.Flush();
		var centralOffset = output.Position;
		central.Position = 0;
		central.CopyTo(output);
		var centralSize = central.Length;
		var count = this._entries.Count;

		if (zip64)
		{
			var zip64Offset = output.Position;

			writer.Write(0x06064B50u);
			writer.Write(44L);
			writer.Write((UInt16)45);
			writer.Write((UInt16)45);
			writer.Write(0u);
			writer.Write(0u);
			writer.Write((Int64)count);
			writer.Write((Int64)count);
			writer.Write(centralSize);
			writer.Write(centralOffset);

			writer.Write(0x07064B50u);
			writer.Write(0u);
			writer.Write(zip64Offset);
			writer.Write(1u);
		}

		writer.Write(0x06054B50u);
		writer.Write((UInt16)0);
		writer.Write((UInt16)0);
		writer.Write(zip64 ? UInt16.MaxValue : (UInt16)count);
		writer.Write(zip64 ? UInt16.MaxValue : (UInt16)count);
		writer.Write(zip64 ? UInt32.MaxValue : (UInt32)centralSize);
		writer.Write(zip64 ? UInt32.MaxValue : (UInt32)centralOffset);
		writer.Write((UInt16)0);
		writer.Flush();
	}

	private static Int64 AlignUp(Int64 value, Int64 alignment) => (value + alignment - 1) / alignment * alignment;

	private static void Pad(Stream output, Int32 alignment)
	{
		var padding = (Int32)(AlignUp(output.Position, alignment) - output.Position);
		if (padding > 0) output.Write(new Byte[padding]);
	}

	/// <summary>
	/// Cloud Imperium zip64 block: length 32 (includes the header), all fields present, disk 0
	/// </summary>
	private static Byte[] CigZip64(Int64 size, Int64 compressedSize, Int64 offset)
	{
		var block = new Byte[32];
		BinaryPrimitives.WriteUInt16LittleEndian(block, 0x0001);
		BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(2), 32);
		BinaryPrimitives.WriteInt64LittleEndian(block.AsSpan(4), size);
		BinaryPrimitives.WriteInt64LittleEndian(block.AsSpan(12), compressedSize);
		BinaryPrimitives.WriteInt64LittleEndian(block.AsSpan(20), offset);
		return block;
	}

	/// <summary>
	/// [0x0001 zip64][0x5000 signature, 128 B][0x5002 encryption UInt16][0x5003 SHA-256 of stored bytes]
	/// </summary>
	private static Byte[] CigCentralExtra(Int64 size, Byte[] stored, Int64 offset, Boolean encrypted, Byte[] name)
	{
		var extra = new Byte[206];
		CigZip64(size, stored.Length, offset).CopyTo(extra, 0);

		BinaryPrimitives.WriteUInt16LittleEndian(extra.AsSpan(32), 0x5000);
		BinaryPrimitives.WriteUInt16LittleEndian(extra.AsSpan(34), 132);
		SHA512.HashData(name).CopyTo(extra, 36);          // stand-in for the signature: depends on the path
		SHA512.HashData(stored).CopyTo(extra, 100);

		BinaryPrimitives.WriteUInt16LittleEndian(extra.AsSpan(164), 0x5002);
		BinaryPrimitives.WriteUInt16LittleEndian(extra.AsSpan(166), 6);
		BinaryPrimitives.WriteUInt16LittleEndian(extra.AsSpan(168), encrypted ? (UInt16)1 : (UInt16)0);

		BinaryPrimitives.WriteUInt16LittleEndian(extra.AsSpan(170), 0x5003);
		BinaryPrimitives.WriteUInt16LittleEndian(extra.AsSpan(172), 36);
		SHA256.HashData(stored).CopyTo(extra, 174);

		return extra;
	}

	private static Byte[] StandardZip64(Int64 size, Int64 compressedSize, Int64 offset)
	{
		var extra = new Byte[28];
		BinaryPrimitives.WriteUInt16LittleEndian(extra, 0x0001);
		BinaryPrimitives.WriteUInt16LittleEndian(extra.AsSpan(2), 24);
		BinaryPrimitives.WriteInt64LittleEndian(extra.AsSpan(4), size);
		BinaryPrimitives.WriteInt64LittleEndian(extra.AsSpan(12), compressedSize);
		BinaryPrimitives.WriteInt64LittleEndian(extra.AsSpan(20), offset);
		return extra;
	}

	public static Byte[] Compress(Byte[] data, UInt16 method)
	{
		switch (method)
		{
			case P4kArchive.MethodStored:
				return data;

			case P4kArchive.MethodDeflate:
				using (var output = new MemoryStream())
				{
					using (var deflate = new DeflateStream(output, CompressionLevel.Fastest, leaveOpen: true)) deflate.Write(data);
					return output.ToArray();
				}

			case P4kArchive.MethodZstd:
				using (var compressor = new ZstdSharp.Compressor(3)) return compressor.Wrap(data).ToArray();

			default:
				throw new NotSupportedException();
		}
	}

	private static Byte[] Encrypt(Byte[] data)
	{
		var padded = new Byte[(data.Length + 15) / 16 * 16];
		data.CopyTo(padded, 0);

		using var aes = Aes.Create();
		aes.Key = P4kArchive.DefaultKey;
		return aes.EncryptCbc(padded, new Byte[16], PaddingMode.None);
	}

	private static readonly UInt32[] CrcTable = Enumerable.Range(0, 256).Select(n =>
	{
		var c = (UInt32)n;
		for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
		return c;
	}).ToArray();

	private static UInt32 Crc32(Byte[] data)
	{
		var crc = 0xFFFFFFFFu;
		foreach (var b in data) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
		return crc ^ 0xFFFFFFFFu;
	}
}
