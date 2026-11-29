using System;
using System.Buffers;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Threading;

namespace unp4k.archive
{
	public sealed partial class P4kArchive
	{
		/// <summary>
		/// Entries up to this size are decoded in one call when opened as a stream (much faster than
		/// stream decompression for the many small files in a p4k)
		/// </summary>
		public const Int32 BufferedStreamLimit = 1 << 20;

		// Reused per thread: decompressors and AES instances are expensive to create
		[ThreadStatic] private static ZstdSharp.Decompressor? t_zstd;
		[ThreadStatic] private static Aes? t_aes;
		[ThreadStatic] private static Byte[]? t_aesKey;

		private static ReadOnlySpan<Byte> ZstdMagic => [0x28, 0xB5, 0x2F, 0xFD];

		/// <summary>
		/// The entry's bytes as stored (compressed and/or encrypted), straight from the map
		/// </summary>
		public ReadOnlySpan<Byte> GetStoredBytes(in P4kEntry entry)
		{
			if (entry.CompressedSize > Int32.MaxValue) throw new NotSupportedException($"Entry {entry.Index} is over 2 GB; use Open() to stream it");
			return this.Region.Span(this.GetDataOffset(entry), (Int32)entry.CompressedSize);
		}

		/// <summary>
		/// Decodes an entry into <paramref name="destination"/> (at least <see cref="P4kEntry.Size"/>
		/// bytes) and returns the number of bytes written. Allocates nothing for unencrypted entries.
		/// </summary>
		public Int32 Read(in P4kEntry entry, Span<Byte> destination)
		{
			if (entry.Size > destination.Length) throw new ArgumentException($"Destination holds {destination.Length} bytes; the entry has {entry.Size}", nameof(destination));

			var stored = this.GetStoredBytes(entry);
			Byte[]? rented = null;

			try
			{
				if (entry.IsEncrypted)
				{
					rented = Buffers.Rent(stored.Length);
					stored = this.Decrypt(stored, rented, entry);
				}

				switch (entry.Method)
				{
					case MethodStored:
						stored.CopyTo(destination);
						return stored.Length;

					case MethodZstd when stored.StartsWith(ZstdMagic):
						return (t_zstd ??= new ZstdSharp.Decompressor()).Unwrap(stored, destination);

					case MethodZstd:
						// Marked zstd but stored as is
						stored.CopyTo(destination);
						return stored.Length;

					case MethodDeflate:
						return InflateInto(stored, destination);

					default:
						throw new NotSupportedException($"Compression method {entry.Method} is not supported");
				}
			}
			finally
			{
				if (rented != null) Buffers.Return(rented);
			}
		}

		/// <summary>
		/// Decodes a whole entry into a new array
		/// </summary>
		public Byte[] ReadAllBytes(in P4kEntry entry)
		{
			if (entry.Size > Array.MaxLength) throw new NotSupportedException($"Entry {entry.Index} is over 2 GB; use Open() to stream it");

			var bytes = GC.AllocateUninitializedArray<Byte>((Int32)entry.Size);
			var written = this.Read(entry, bytes);

			return written == bytes.Length ? bytes : bytes.AsSpan(0, written).ToArray();
		}

		public Byte[] ReadAllBytes(Int32 index) => this.ReadAllBytes(this.GetEntry(index));

		private static unsafe Int32 InflateInto(ReadOnlySpan<Byte> source, Span<Byte> destination)
		{
			fixed (Byte* pointer = source)
			{
				using var input = new UnmanagedMemoryStream(pointer, source.Length);
				using var inflate = new DeflateStream(input, CompressionMode.Decompress);
				return inflate.ReadAtLeast(destination, destination.Length, throwOnEndOfStream: false);
			}
		}

		/// <summary>
		/// AES-128-CBC with a zero IV and no padding; returns the plaintext within <paramref name="buffer"/>.
		/// A stored entry is cut to its size; compressed data has its zero padding trimmed, as
		/// CryEngine does.
		/// </summary>
		private ReadOnlySpan<Byte> Decrypt(ReadOnlySpan<Byte> cipherText, Byte[] buffer, in P4kEntry entry)
		{
			if (t_aes == null || !ReferenceEquals(t_aesKey, this._key))
			{
				t_aes?.Dispose();
				t_aes = Aes.Create();
				t_aes.Key = this._key;
				t_aesKey = this._key;
			}

			Span<Byte> iv = stackalloc Byte[16];
			iv.Clear();

			var length = t_aes.DecryptCbc(cipherText, iv, buffer, PaddingMode.None);
			var plain = buffer.AsSpan(0, length);

			if (entry.Method == MethodStored) return plain.Slice(0, (Int32)Math.Min(entry.Size, length));

			var end = plain.LastIndexOfAnyExcept((Byte)0) + 1;
			return plain.Slice(0, end);
		}

		/// <summary>
		/// Opens an entry's decoded contents. Small entries are decoded in one call; a stored,
		/// unencrypted entry is a zero-copy, seekable view of the map; anything else streams.
		/// </summary>
		public Stream Open(Int32 index) => this.Open(this.GetEntry(index));

		public Stream Open(in P4kEntry entry)
		{
			if (entry.Method == MethodStored && !entry.IsEncrypted) return this.Region.OpenStream(this.GetDataOffset(entry), entry.CompressedSize);

			if (entry.Size <= BufferedStreamLimit) return new MemoryStream(this.ReadAllBytes(entry), writable: false);

			Stream stream = this.Region.OpenStream(this.GetDataOffset(entry), entry.CompressedSize);

			if (entry.IsEncrypted)
			{
				var cipherText = this.GetStoredBytes(entry);
				var plain = GC.AllocateUninitializedArray<Byte>(cipherText.Length);
				var decrypted = this.Decrypt(cipherText, plain, entry);
				stream = new MemoryStream(plain, 0, decrypted.Length, writable: false);
			}

			switch (entry.Method)
			{
				case MethodStored:
					return stream;

				case MethodDeflate:
					return new DeflateStream(stream, CompressionMode.Decompress);

				case MethodZstd:
					// Some entries are marked zstd but are stored as is; check the frame magic
					Span<Byte> magic = stackalloc Byte[4];
					var read = stream.ReadAtLeast(magic, magic.Length, throwOnEndOfStream: false);
					stream.Position = 0;

					return read == magic.Length && magic.SequenceEqual(ZstdMagic) ? new ZstdSharp.DecompressionStream(stream) : stream;

				default:
					stream.Dispose();
					throw new NotSupportedException($"Compression method {entry.Method} is not supported");
			}
		}

		/// <summary>
		/// Gives a region holding an entry's decoded contents: a zero-copy slice for a stored,
		/// unencrypted entry, otherwise the entry decoded into anonymous memory (released when the
		/// archive is disposed). For large entries that only need random access, prefer
		/// <see cref="DecodedCache"/>, which keeps no full decoded copy.
		/// </summary>
		public MemoryRegion OpenRegion(Int32 index, CancellationToken cancellationToken = default)
		{
			var entry = this.GetEntry(index);

			if (entry.Method == MethodStored && !entry.IsEncrypted) return this.Region.Slice(this.GetDataOffset(entry), entry.Size);

			var region = DecodedCache.DecodeToMemory(this, entry, cancellationToken);
			this.Own(region);
			return region;
		}
	}
}
