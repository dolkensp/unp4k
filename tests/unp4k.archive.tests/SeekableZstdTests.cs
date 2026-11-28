using System.Text;
using unp4k.archive.Vfs;

namespace unp4k.archive.tests;

public sealed class SeekableZstdTests : IDisposable
{
	private readonly String _directory = Directory.CreateTempSubdirectory("unp4k-szc-").FullName;

	public void Dispose() => Directory.Delete(this._directory, recursive: true);

	private static Byte[] Data(Int32 length)
	{
		var random = new Random(31);
		var text = new StringBuilder();
		while (text.Length < length) text.Append("record ").Append(random.Next(100_000)).Append(' ');
		return Encoding.ASCII.GetBytes(text.ToString(0, length));
	}

	private static unsafe MemoryRegion Region(Byte[] data) => MemoryRegion.CreateAnonymous(data.Length, (pointer, length) => data.CopyTo(new Span<Byte>((Byte*)pointer, (Int32)length)));

	[Fact]
	public void RandomReadsMatchTheOriginal()
	{
		var data = Data(1_000_003);
		var path = Path.Combine(this._directory, "a.szc");

		using (var region = Region(data)) SeekableZstdFile.Write(path, region, chunkSize: 16 << 10);

		using var file = SeekableZstdFile.TryOpen(path, data.Length, cacheBytes: 64 << 10)!;
		Assert.NotNull(file);
		Assert.True(new FileInfo(path).Length < data.Length / 2);

		using var stream = file.CreateStream();
		Assert.Equal(data.Length, stream.Length);

		var random = new Random(5);
		var buffer = new Byte[70_000];

		for (var i = 0; i < 300; i++)
		{
			// Ranges across chunk boundaries, with a cache too small to hold everything
			var start = random.Next(data.Length);
			var count = random.Next(1, buffer.Length);
			stream.Position = start;

			var read = stream.ReadAtLeast(buffer.AsSpan(0, count), count, throwOnEndOfStream: false);
			Assert.Equal(Math.Min(count, data.Length - start), read);
			Assert.True(buffer.AsSpan(0, read).SequenceEqual(data.AsSpan(start, read)));
		}

		// Several streams share the chunk cache safely
		Parallel.For(0, 8, worker =>
		{
			using var s = file.CreateStream();
			var b = new Byte[5_000];
			var r = new Random(worker);

			for (var i = 0; i < 200; i++)
			{
				var start = r.Next(data.Length - b.Length);
				s.Position = start;
				s.ReadExactly(b);
				Assert.True(b.AsSpan().SequenceEqual(data.AsSpan(start, b.Length)));
			}
		});
	}

	[Fact]
	public void RejectsIncompleteOrMismatchedFiles()
	{
		var data = Data(200_000);
		var path = Path.Combine(this._directory, "b.szc");
		using (var region = Region(data)) SeekableZstdFile.Write(path, region, chunkSize: 16 << 10);

		Assert.Null(SeekableZstdFile.TryOpen(path, data.Length + 1));
		Assert.Null(SeekableZstdFile.TryOpen(Path.Combine(this._directory, "missing.szc"), data.Length));

		var truncated = Path.Combine(this._directory, "c.szc");
		var bytes = File.ReadAllBytes(path);
		File.WriteAllBytes(truncated, bytes.AsSpan(0, bytes.Length - 20).ToArray());
		Assert.Null(SeekableZstdFile.TryOpen(truncated, data.Length));

		using var ok = SeekableZstdFile.TryOpen(path, data.Length);
		Assert.NotNull(ok);
	}

	[Theory]
	[InlineData(DecodedCacheMode.Mapped)]
	[InlineData(DecodedCacheMode.Compact)]
	public void ContainerCacheIsBuiltOnceAndReused(DecodedCacheMode mode)
	{
		var previous = DecodedCache.Mode;
		DecodedCache.Mode = mode;
		try { this.BuildAndReuse(); } finally { DecodedCache.Mode = previous; }
	}

	private void BuildAndReuse()
	{
		// A DataForge-sized stand-in is not needed: any compressed entry exercises the cache
		var data = Data(3_000_000);
		var archivePath = Path.Combine(this._directory, "Data.p4k");
		new P4kBuilder().Add("Data/big.bin", data, P4kArchive.MethodZstd).Write(archivePath);
		DecodedCache.Clear();

		using (var archive = P4kArchive.Open(archivePath))
		{
			using var first = DecodedCache.Open(archive, 0, out var built);
			Assert.True(built);
			using var stream = first.CreateStream();
			var copy = new Byte[data.Length];
			stream.ReadExactly(copy);
			Assert.Equal(data, copy);
		}

		using (var archive = P4kArchive.Open(archivePath))
		{
			using var second = DecodedCache.Open(archive, 0, out var built);
			Assert.False(built);
			Assert.Equal(data.Length, second.Length);
		}
	}
}
