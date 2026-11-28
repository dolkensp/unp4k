using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace unp4k.archive
{
	/// <summary>
	/// A file holding data as independent zstd chunks plus an index, so any byte range can be read
	/// by decoding only the chunks it covers. Used to give random access to large compressed entries
	/// (such as Game.dcb) without keeping them decoded in memory or in a temporary file.
	/// </summary>
	/// <remarks>
	/// Layout: [header][chunk 0][chunk 1]...[chunk N-1][index: N × ChunkIndexEntry][trailer magic]
	/// </remarks>
	public sealed class SeekableZstdFile : IDecodedContent
	{
		/// <summary>
		/// Decoded chunk size. 64 KB keeps decoded chunks below the 85 KB large-object threshold, so
		/// cache misses do not churn the large object heap.
		/// </summary>
		public const Int32 DefaultChunkSize = 64 << 10;

		private static ReadOnlySpan<Byte> Magic => "UNP4KSZ1"u8;

		[StructLayout(LayoutKind.Sequential, Pack = 1)]
		private readonly struct Header
		{
			public readonly UInt64 Magic;
			public readonly Int64 DecodedLength;
			public readonly Int32 ChunkSize;
			public readonly Int32 ChunkCount;
			public readonly Int64 IndexOffset;

			public Header(UInt64 magic, Int64 decodedLength, Int32 chunkSize, Int32 chunkCount, Int64 indexOffset)
			{
				this.Magic = magic;
				this.DecodedLength = decodedLength;
				this.ChunkSize = chunkSize;
				this.ChunkCount = chunkCount;
				this.IndexOffset = indexOffset;
			}
		}

		[StructLayout(LayoutKind.Sequential, Pack = 1)]
		private readonly struct ChunkIndexEntry
		{
			public readonly Int64 Offset;
			public readonly Int32 Length;

			public ChunkIndexEntry(Int64 offset, Int32 length)
			{
				this.Offset = offset;
				this.Length = length;
			}
		}

		private readonly MemoryRegion _region;
		private readonly ChunkIndexEntry[] _index;
		private readonly ChunkCache _cache;

		public Int64 Length { get; }
		public Int32 ChunkSize { get; }
		public String Path { get; }

		private SeekableZstdFile(String path, MemoryRegion region, Int64 length, Int32 chunkSize, ChunkIndexEntry[] index, Int64 cacheBytes)
		{
			this.Path = path;
			this._region = region;
			this.Length = length;
			this.ChunkSize = chunkSize;
			this._index = index;
			this._cache = new ChunkCache(Math.Max(4, (Int32)(cacheBytes / chunkSize)));
		}

		/// <summary>
		/// Opens a cache file through a memory map. Returns null if it is missing, incomplete or not
		/// of <paramref name="expectedLength"/>.
		/// </summary>
		/// <param name="cacheBytes">How much decoded data to keep for re-reads (shared by all streams)</param>
		public static SeekableZstdFile? TryOpen(String path, Int64 expectedLength, Int64 cacheBytes = 32 << 20)
		{
			if (!File.Exists(path)) return null;

			MemoryRegion? region = null;

			try
			{
				region = MemoryRegion.MapFile(path);

				var headerSize = Zip.SizeOf<Header>();
				var indexEntrySize = Zip.SizeOf<ChunkIndexEntry>();

				if (region.Length < headerSize + Magic.Length) return Fail();
				if (!region.Span(0, Magic.Length).SequenceEqual(Magic) || !region.Span(region.Length - Magic.Length, Magic.Length).SequenceEqual(Magic)) return Fail();

				var header = Zip.Read<Header>(region.Span(0, headerSize));

				if (header.DecodedLength != expectedLength || header.ChunkSize <= 0 || header.ChunkCount < 0) return Fail();
				if (header.IndexOffset < headerSize || header.IndexOffset + (Int64)header.ChunkCount * indexEntrySize + Magic.Length != region.Length) return Fail();
				if ((Int64)header.ChunkCount * header.ChunkSize < header.DecodedLength || (Int64)(header.ChunkCount - 1) * header.ChunkSize >= Math.Max(1, header.DecodedLength)) return Fail();

				var index = MemoryMarshal.Cast<Byte, ChunkIndexEntry>(region.Span(header.IndexOffset, header.ChunkCount * indexEntrySize)).ToArray();

				foreach (var chunk in index)
				{
					if (chunk.Offset < headerSize || chunk.Length <= 0 || chunk.Offset + chunk.Length > header.IndexOffset) return Fail();
				}

				return new SeekableZstdFile(path, region, header.DecodedLength, header.ChunkSize, index, cacheBytes);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
			{
				return Fail();
			}

			SeekableZstdFile? Fail()
			{
				region?.Dispose();
				return null;
			}
		}

		/// <summary>
		/// Writes <paramref name="data"/> as a cache file, compressing chunks in parallel. The file is
		/// written under a temporary name and renamed once complete, so a partial file is never used.
		/// </summary>
		public static unsafe void Write(String path, MemoryRegion data, Int32 chunkSize = DefaultChunkSize, Int32 level = 1, CancellationToken cancellationToken = default)
		{
			Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);

			var temporary = path + "." + Guid.NewGuid().ToString("N") + ".partial";
			var chunkCount = (Int32)((data.Length + chunkSize - 1) / chunkSize);
			var index = new ChunkIndexEntry[chunkCount];

			try
			{
				using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20))
				{
					var headerSize = Zip.SizeOf<Header>();
					output.Write(new Byte[headerSize]);

					// Compress a batch of chunks in parallel, then write them in order; memory stays at one batch
					var batch = Math.Max(1, Environment.ProcessorCount * 4);
					var compressed = new Byte[batch][];

					using var compressors = new ThreadLocal<ZstdSharp.Compressor>(() => new ZstdSharp.Compressor(level), trackAllValues: true);

					for (var first = 0; first < chunkCount; first += batch)
					{
						cancellationToken.ThrowIfCancellationRequested();

						var count = Math.Min(batch, chunkCount - first);

						Parallel.For(0, count, new ParallelOptions { CancellationToken = cancellationToken }, i =>
						{
							var chunk = first + i;
							var start = (Int64)chunk * chunkSize;
							var length = (Int32)Math.Min(chunkSize, data.Length - start);

							compressed[i] = compressors.Value!.Wrap(data.Span(start, length)).ToArray();
						});

						for (var i = 0; i < count; i++)
						{
							index[first + i] = new ChunkIndexEntry(output.Position, compressed[i].Length);
							output.Write(compressed[i]);
							compressed[i] = null!;
						}
					}

					foreach (var compressor in compressors.Values) compressor.Dispose();

					var indexOffset = output.Position;
					output.Write(MemoryMarshal.AsBytes(index.AsSpan()));
					output.Write(Magic);

					var header = new Header(MemoryMarshal.Read<UInt64>(Magic), data.Length, chunkSize, chunkCount, indexOffset);
					output.Position = 0;
					output.Write(MemoryMarshal.AsBytes(new ReadOnlySpan<Header>(in header)));
				}

				File.Move(temporary, path, overwrite: true);
			}
			catch
			{
				MemoryRegion.TryDelete(temporary);
				throw;
			}
		}

		/// <summary>
		/// A seekable, read-only stream over the decoded data. Streams share the chunk cache; each
		/// stream is for one thread at a time.
		/// </summary>
		public Stream CreateStream() => new ChunkStream(this);

		[ThreadStatic] private static ZstdSharp.Decompressor? t_decompressor;

		private Byte[] GetChunk(Int32 chunk)
		{
			var cached = this._cache.Get(chunk);
			if (cached != null) return cached;

			var entry = this._index[chunk];
			var length = (Int32)Math.Min(this.ChunkSize, this.Length - (Int64)chunk * this.ChunkSize);
			var decoded = GC.AllocateUninitializedArray<Byte>(length);

			var written = (t_decompressor ??= new ZstdSharp.Decompressor()).Unwrap(this._region.Span(entry.Offset, entry.Length), decoded);
			if (written != length) throw new InvalidDataException($"Chunk {chunk} of {this.Path} decoded to {written} bytes, expected {length}");

			this._cache.Add(chunk, decoded);
			return decoded;
		}

		public void Dispose() => this._region.Dispose();

		/// <summary>
		/// Least-recently-used decoded chunks, shared by all streams over one file
		/// </summary>
		private sealed class ChunkCache
		{
			private readonly Int32 _capacity;
			private readonly Dictionary<Int32, LinkedListNode<(Int32 Chunk, Byte[] Data)>> _map = new();
			private readonly LinkedList<(Int32 Chunk, Byte[] Data)> _order = new();

			public ChunkCache(Int32 capacity) => this._capacity = capacity;

			public Byte[]? Get(Int32 chunk)
			{
				lock (this._map)
				{
					if (!this._map.TryGetValue(chunk, out var node)) return null;

					this._order.Remove(node);
					this._order.AddFirst(node);
					return node.Value.Data;
				}
			}

			public void Add(Int32 chunk, Byte[] data)
			{
				lock (this._map)
				{
					if (this._map.ContainsKey(chunk)) return;

					this._map[chunk] = this._order.AddFirst((chunk, data));

					while (this._map.Count > this._capacity)
					{
						var last = this._order.Last!;
						this._order.RemoveLast();
						this._map.Remove(last.Value.Chunk);
					}
				}
			}
		}

		private sealed class ChunkStream : Stream
		{
			private readonly SeekableZstdFile _file;
			private Int64 _position;

			// The chunk being read, kept so sequential reads skip the shared cache
			private Int32 _currentChunk = -1;
			private Byte[]? _current;

			public ChunkStream(SeekableZstdFile file) => this._file = file;

			public override Boolean CanRead => true;
			public override Boolean CanSeek => true;
			public override Boolean CanWrite => false;
			public override Int64 Length => this._file.Length;

			public override Int64 Position
			{
				get => this._position;
				set => this._position = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
			}

			public override Int32 Read(Byte[] buffer, Int32 offset, Int32 count) => this.Read(buffer.AsSpan(offset, count));

			public override Int32 Read(Span<Byte> destination)
			{
				var total = 0;

				while (destination.Length > 0 && this._position < this._file.Length)
				{
					var chunk = (Int32)(this._position / this._file.ChunkSize);
					var within = (Int32)(this._position - (Int64)chunk * this._file.ChunkSize);

					if (chunk != this._currentChunk)
					{
						this._current = this._file.GetChunk(chunk);
						this._currentChunk = chunk;
					}

					var available = this._current!.AsSpan(within);
					var count = Math.Min(available.Length, destination.Length);

					available.Slice(0, count).CopyTo(destination);
					destination = destination.Slice(count);
					this._position += count;
					total += count;
				}

				return total;
			}

			public override Int32 ReadByte()
			{
				Span<Byte> one = stackalloc Byte[1];
				return this.Read(one) == 1 ? one[0] : -1;
			}

			public override Int64 Seek(Int64 offset, SeekOrigin origin) => this.Position = origin switch
			{
				SeekOrigin.Begin => offset,
				SeekOrigin.Current => this._position + offset,
				SeekOrigin.End => this._file.Length + offset,
				_ => throw new ArgumentOutOfRangeException(nameof(origin)),
			};

			public override void Flush() { }
			public override void SetLength(Int64 value) => throw new NotSupportedException();
			public override void Write(Byte[] buffer, Int32 offset, Int32 count) => throw new NotSupportedException();
		}
	}
}
