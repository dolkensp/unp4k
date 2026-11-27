using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using unp4k.archive;

namespace unp4k.archive.tests;

/// <summary>
/// Writes p4k-style archives for tests: zip64 records on every entry (as Star Citizen's p4k has),
/// store/deflate/zstd, CryEngine AES encryption flagged at extra-data byte 168, and the
/// PK\x03\x14 local header signature.
/// </summary>
public sealed class P4kBuilder
{
	public sealed record Entry(String Name, Byte[] Data, UInt16 Method, Boolean Encrypt, Boolean EncryptedSignature);

	private readonly List<Entry> _entries = new();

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

	public void Write(Stream output)
	{
		var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
		var central = new MemoryStream();
		var cw = new BinaryWriter(central);

		foreach (var entry in this._entries)
		{
			var stored = Compress(entry.Data, entry.Method);
			if (entry.Encrypt) stored = Encrypt(stored);

			var name = Encoding.UTF8.GetBytes(entry.Name);
			var crc = Crc32(entry.Data);
			var offset = output.Position;

			var zip64Extra = this.Zip64 ? Zip64Extra(entry.Data.Length, stored.Length, offset) : Array.Empty<Byte>();

			// Local header
			writer.Write(entry.EncryptedSignature ? 0x14034B50u : 0x04034B50u);
			writer.Write((UInt16)45);
			writer.Write((UInt16)0);
			writer.Write(entry.Method);
			writer.Write((UInt16)0x6000);           // 12:00:00
			writer.Write((UInt16)((45 << 9) | (6 << 5) | 15)); // 2025-06-15
			writer.Write(crc);
			writer.Write(this.Zip64 ? UInt32.MaxValue : (UInt32)stored.Length);
			writer.Write(this.Zip64 ? UInt32.MaxValue : (UInt32)entry.Data.Length);
			writer.Write((UInt16)name.Length);
			writer.Write((UInt16)zip64Extra.Length);
			writer.Write(name);
			writer.Write(zip64Extra);
			writer.Write(stored);

			// Central directory: zip64 block, then a CryEngine block so byte 168 is the encryption flag
			var cryBlock = new Byte[Math.Max(4, 169 - zip64Extra.Length + 4)];
			BinaryPrimitives.WriteUInt16LittleEndian(cryBlock, 0x5000);
			BinaryPrimitives.WriteUInt16LittleEndian(cryBlock.AsSpan(2), (UInt16)(cryBlock.Length - 4));
			var extra = zip64Extra.Concat(cryBlock).ToArray();
			extra[168] = entry.Encrypt ? (Byte)1 : (Byte)0;

			cw.Write(0x02014B50u);
			cw.Write((UInt16)45);
			cw.Write((UInt16)45);
			cw.Write((UInt16)0);
			cw.Write(entry.Method);
			cw.Write((UInt16)0x6000);
			cw.Write((UInt16)((45 << 9) | (6 << 5) | 15));
			cw.Write(crc);
			cw.Write(this.Zip64 ? UInt32.MaxValue : (UInt32)stored.Length);
			cw.Write(this.Zip64 ? UInt32.MaxValue : (UInt32)entry.Data.Length);
			cw.Write((UInt16)name.Length);
			cw.Write((UInt16)extra.Length);
			cw.Write((UInt16)0);
			cw.Write((UInt16)0);
			cw.Write((UInt16)0);
			cw.Write(0u);
			cw.Write(this.Zip64 ? UInt32.MaxValue : (UInt32)offset);
			cw.Write(name);
			cw.Write(extra);
		}

		cw.Flush();
		var centralOffset = output.Position;
		central.Position = 0;
		central.CopyTo(output);
		var centralSize = central.Length;
		var count = this._entries.Count;

		if (this.Zip64)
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
		writer.Write(this.Zip64 ? UInt16.MaxValue : (UInt16)count);
		writer.Write(this.Zip64 ? UInt16.MaxValue : (UInt16)count);
		writer.Write(this.Zip64 ? UInt32.MaxValue : (UInt32)centralSize);
		writer.Write(this.Zip64 ? UInt32.MaxValue : (UInt32)centralOffset);
		writer.Write((UInt16)0);
		writer.Flush();
	}

	private static Byte[] Zip64Extra(Int64 size, Int64 compressedSize, Int64 offset)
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
