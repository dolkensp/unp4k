using System.Text;
using ICSharpCode.SharpZipLib.Zip;
using unp4k.archive.Content;
using unp4k.archive.Vfs;

namespace unp4k.archive.tests;

public sealed class P4kArchiveTests : IDisposable
{
	private readonly String _directory = Directory.CreateTempSubdirectory("unp4k-tests-").FullName;

	public void Dispose() => Directory.Delete(this._directory, recursive: true);

	private String Write(P4kBuilder builder, String name = "Data.p4k")
	{
		var path = Path.Combine(this._directory, name);
		builder.Write(path);
		return path;
	}

	private static Byte[] Sample(Int32 length, Int32 seed)
	{
		// Compressible but not trivial, and never ending in NUL (encryption trims trailing NULs)
		var random = new Random(seed);
		var text = new StringBuilder();
		while (text.Length < length) text.Append("line ").Append(random.Next(1000)).Append('\n');
		var bytes = Encoding.ASCII.GetBytes(text.ToString(0, length));
		bytes[^1] = (Byte)'!';
		return bytes;
	}

	private static Byte[] ReadAll(Stream stream)
	{
		using var buffer = new MemoryStream();
		stream.CopyTo(buffer);
		return buffer.ToArray();
	}

	[Theory]
	[InlineData(P4kArchive.MethodStored, false)]
	[InlineData(P4kArchive.MethodDeflate, false)]
	[InlineData(P4kArchive.MethodZstd, false)]
	[InlineData(P4kArchive.MethodStored, true)]
	[InlineData(P4kArchive.MethodDeflate, true)]
	[InlineData(P4kArchive.MethodZstd, true)]
	public void ReadsEntries(UInt16 method, Boolean encrypt)
	{
		var data = Sample(100_000, method * 2 + (encrypt ? 1 : 0));
		var path = this.Write(new P4kBuilder().Add("Data/file.bin", data, method, encrypt, encryptedSignature: encrypt));

		using var archive = P4kArchive.Open(path);

		Assert.Equal(1, archive.Count);
		var entry = archive.GetEntry(0);
		Assert.Equal(method, entry.Method);
		Assert.Equal(encrypt, entry.IsEncrypted);
		Assert.Equal(data.Length, entry.Size);
		Assert.Equal(new DateTime(2025, 6, 15, 12, 0, 0), entry.Modified);

		using var stream = archive.Open(0);
		Assert.Equal(data, ReadAll(stream));
	}

	[Fact]
	public void StoredEntriesAreZeroCopyAndSeekable()
	{
		var data = Sample(5000, 1);
		var path = this.Write(new P4kBuilder().Add("a.bin", data));

		using var archive = P4kArchive.Open(path);
		using var stream = archive.Open(0);

		Assert.IsType<UnmanagedMemoryStream>(stream);
		stream.Position = 4000;
		Assert.Equal(data[4000], (Byte)stream.ReadByte());
	}

	[Fact]
	public void ZstdMethodWithoutZstdFrameIsReadAsStored()
	{
		// Method 100 but the data isn't a zstd frame: read as-is (matches the old reader)
		var data = Sample(1000, 2);
		var builder = new P4kBuilder();
		builder.Add("raw.bin", data, P4kArchive.MethodStored);
		var bytes = builder.ToArray();

		// Patch the method in both headers to 100
		PatchMethod(bytes, 0x04034B50, 8);
		PatchMethod(bytes, 0x02014B50, 10);
		var path = Path.Combine(this._directory, "raw.p4k");
		File.WriteAllBytes(path, bytes);

		using var archive = P4kArchive.Open(path);
		Assert.Equal(P4kArchive.MethodZstd, archive.GetEntry(0).Method);
		Assert.Equal(data, ReadAll(archive.Open(0)));

		static void PatchMethod(Byte[] bytes, UInt32 signature, Int32 methodOffset)
		{
			var sig = BitConverter.GetBytes(signature);
			var at = bytes.AsSpan().IndexOf(sig);
			bytes[at + methodOffset] = 100;
			bytes[at + methodOffset + 1] = 0;
		}
	}

	[Fact]
	public void MatchesExistingSharpZipLibReader()
	{
		// The repo's existing p4k reader is the reference for how encryption is laid out
		var originals = new[] { Sample(3000, 3), Sample(50_000, 4), Sample(20_000, 5), Sample(40_000, 6) };
		var builder = new P4kBuilder()
			.Add("Data/stored.txt", originals[0])
			.Add("Data/deflate.txt", originals[1], P4kArchive.MethodDeflate)
			.Add("Data/encrypted.txt", originals[2], P4kArchive.MethodStored, encrypt: true, encryptedSignature: true)
			.Add("Data/encrypted-deflate.txt", originals[3], P4kArchive.MethodDeflate, encrypt: true, encryptedSignature: true);
		var path = this.Write(builder);

		using var archive = P4kArchive.Open(path);
		using var zip = new ZipFile(path) { Key = P4kArchive.DefaultKey };

		Assert.Equal(zip.Count, archive.Count);

		for (var i = 0; i < archive.Count; i++)
		{
			var reference = zip[i];
			Assert.Equal(reference.Name, archive.GetName(i));
			Assert.Equal(reference.IsAesCrypted, archive.GetEntry(i).IsEncrypted);

			// Ours reads back exactly what went in
			var ours = ReadAll(archive.Open(i));
			Assert.Equal(originals[i], ours);

			// The reference agrees, where it can read the entry: after decrypting it strips every
			// trailing zero byte (meant for the cipher's padding), so compressed data that ends in a
			// zero byte (as zlib's output may: Linux's zlib differs from macOS's) is cut short there
			Byte[] theirs;
			try { theirs = ReadAll(zip.GetInputStream(reference)); }
			catch (ICSharpCode.SharpZipLib.SharpZipBaseException) when (reference.IsAesCrypted && reference.CompressionMethod == CompressionMethod.Deflated) { continue; }

			Assert.Equal(theirs, ours);
		}
	}

	[Fact]
	public void WorksWithoutZip64()
	{
		var path = this.Write(new P4kBuilder { Cig = false, Zip64 = false }.Add("a/b.txt", "hello").Add("c.txt", "world", P4kArchive.MethodDeflate));

		using var archive = P4kArchive.Open(path);
		Assert.Equal(2, archive.Count);
		Assert.Equal("world", Encoding.UTF8.GetString(ReadAll(archive.Open(1))));
	}

	[Fact]
	public void BuildsFolderTree()
	{
		var path = this.Write(new P4kBuilder()
			.Add("root.txt", "r")
			.AddFolder("Data/Empty")
			.Add("Data/Scripts/a.lua", "a")
			.Add("Data/Scripts/b.lua", "b")
			.Add("Data\\Win\\back.txt", "back")
			.Add("data/scripts/c.lua", "c")
			.Add("Data/Ünïcødé/файл.txt", "u"));

		using var archive = P4kArchive.Open(path);
		var root = archive.Root;

		Assert.Equal(new[] { 0 }, root.FileIndexes.ToArray());
		var data = Assert.Single(root.Directories);
		Assert.Equal("Data", data.Name);
		Assert.Equal(new[] { "Empty", "Scripts", "Win", "Ünïcødé" }, data.Directories.Select(d => d.Name).OrderBy(n => n, StringComparer.Ordinal));

		// Folders differing only by case are merged, like a Windows file system
		var scripts = data.Directories.Single(d => d.Name == "Scripts");
		Assert.Equal(3, scripts.FileIndexes.Count);
		Assert.Empty(data.Directories.Single(d => d.Name == "Empty").FileIndexes);
		Assert.Single(data.Directories.Single(d => d.Name == "Win").FileIndexes);
	}

	[Fact]
	public void SearchesNamesCaseInsensitively()
	{
		var path = this.Write(new P4kBuilder()
			.Add("Data/Objects/Ships/AEGS/Gladius.cgf", "x")
			.Add("Data/Objects/Ships/ANVL/Hornet.cgf", "x")
			.Add("Data\\Textures\\gladius_diff.dds", "x"));

		using var archive = P4kArchive.Open(path);

		Assert.Equal(new[] { 0, 2 }, archive.Search("GLADIUS"));
		Assert.Equal(new[] { 0, 1 }, archive.Search("objects/ships"));
		Assert.Equal(new[] { 2 }, archive.Search("textures/glad"));
		Assert.Empty(archive.Search("nothing"));
	}

	[Fact]
	public void VfsBrowsesAndResolvesPaths()
	{
		var path = this.Write(new P4kBuilder()
			.Add("Data/Scripts/b.lua", "b")
			.Add("Data/Scripts/a.lua", "a")
			.Add("Data/Libs/x.xml", "<x/>"));

		var root = P4kFolder.OpenFile(path);

		try
		{
			Assert.Equal("Data.p4k", root.Name);
			var data = Assert.Single(root.Folders);
			Assert.Equal(new[] { "Libs", "Scripts" }, data.Folders.Select(f => f.Name));

			var scripts = data.FindFolder("scripts")!;
			Assert.Equal(new[] { "a.lua", "b.lua" }, scripts.Files.Select(f => f.Name));
			Assert.Equal("Data.p4k/Data/Scripts/a.lua", scripts.Files[0].FullPath);
			Assert.Equal("Data/Scripts/a.lua", scripts.Files[0].RelativePath);

			var resolved = root.ResolveAsync("data\\libs/X.XML").Result;
			Assert.Equal("x.xml", Assert.IsAssignableFrom<VfsFile>(resolved).Name);

			var found = VfsSearch.Search(root, "a.lua").ToList();
			Assert.Same(scripts.Files[0], Assert.Single(found));
		}
		finally
		{
			VfsOpen.Close(root);
		}
	}

	[Theory]
	[InlineData(P4kArchive.MethodStored)]
	[InlineData(P4kArchive.MethodZstd)]
	public void MountsNestedArchives(UInt16 method)
	{
		var inner = new P4kBuilder().Add("objects/inner.txt", "nested content", P4kArchive.MethodDeflate).ToArray();
		var path = this.Write(new P4kBuilder().Add("Data/ObjectContainers/base.socpak", inner, method));

		var root = P4kFolder.OpenFile(path);

		try
		{
			var socpak = (VfsFile)root.ResolveAsync("Data/ObjectContainers/base.socpak").Result!;
			Assert.True(socpak.IsContainer);

			var mounted = socpak.MountAsync().Result;
			Assert.Equal("base.socpak", mounted.Name);
			Assert.Same(socpak.Parent, mounted.Parent);
			Assert.Same(socpak, mounted.MountedFrom);

			var file = (VfsFile)root.ResolveAsync("Data/ObjectContainers/base.socpak/objects/inner.txt").Result!;
			Assert.Equal("nested content", Encoding.UTF8.GetString(file.ReadAllBytes()));

			// Once mounted, search reaches inside
			Assert.Contains(VfsSearch.Search(root, "inner.txt"), f => f.Name == "inner.txt");
		}
		finally
		{
			VfsOpen.Close(root);
		}
	}

	[Fact]
	public void ConvertsCryXml()
	{
		var path = this.Write(new P4kBuilder().Add("Data/thing.xml", Fixtures.CryXml(), P4kArchive.MethodZstd));
		var root = P4kFolder.OpenFile(path);

		try
		{
			var file = (VfsFile)root.ResolveAsync("Data/thing.xml").Result!;
			Assert.Equal(ContentKind.CryXml, ContentInspector.Detect(file));

			var (text, truncated) = ContentInspector.ReadText(file);
			Assert.False(truncated);
			Assert.Equal("<Root version=\"1\">\r\n  <Child name=\"two\" />\r\n</Root>", text);
		}
		finally
		{
			VfsOpen.Close(root);
		}
	}

	[Fact]
	public async Task ExtractsFoldersAndConvertsCryXml()
	{
		var path = this.Write(new P4kBuilder()
			.Add("Data/Scripts/a.lua", "print('a')", P4kArchive.MethodZstd)
			.Add("Data/Scripts/sub/b.lua", "print('b')", P4kArchive.MethodDeflate, encrypt: true)
			.Add("Data/thing.xml", Fixtures.CryXml()));

		var root = P4kFolder.OpenFile(path);
		var target = Path.Combine(this._directory, "out");

		try
		{
			var scripts = (VfsFolder)root.ResolveAsync("Data/Scripts").Result!;
			var thing = (VfsFile)root.ResolveAsync("Data/thing.xml").Result!;
			var reports = new List<ExtractProgress>();

			var errors = await Extractor.ExtractAsync(new VfsNode[] { scripts, thing }, target, progress: new SynchronousProgress<ExtractProgress>(reports.Add));

			Assert.Empty(errors);
			Assert.Equal("print('a')", File.ReadAllText(Path.Combine(target, "Scripts", "a.lua")));
			Assert.Equal("print('b')", File.ReadAllText(Path.Combine(target, "Scripts", "sub", "b.lua")));
			Assert.StartsWith("<Root version=\"1\">", File.ReadAllText(Path.Combine(target, "thing.xml")));
			Assert.Equal(3, reports.Max(r => r.FilesDone));
		}
		finally
		{
			VfsOpen.Close(root);
		}
	}

	[Fact]
	public async Task RawModePresentsFilesAsStored()
	{
		var inner = new P4kBuilder().Add("inner.txt", "nested").ToArray();
		var cryXml = Fixtures.CryXml();
		var path = this.Write(new P4kBuilder()
			.Add("Data/thing.xml", cryXml, P4kArchive.MethodZstd)
			.Add("Data/base.socpak", inner));

		var root = P4kFolder.OpenFile(path);
		var target = Path.Combine(this._directory, "raw");

		try
		{
			VfsOpen.GetOptions(root)!.Decode = false;

			var socpak = (VfsFile)root.ResolveAsync("Data/base.socpak").Result!;
			var thing = (VfsFile)root.ResolveAsync("Data/thing.xml").Result!;

			Assert.False(socpak.IsContainer);
			Assert.Null(await root.ResolveAsync("Data/base.socpak/inner.txt"));
			Assert.Equal(ContentKind.Binary, ContentInspector.Detect(thing));
			Assert.Equal(ContentKind.Binary, ContentInspector.Detect(socpak));

			// Extraction keeps the original bytes, even if conversion is asked for
			var errors = await Extractor.ExtractAsync(new VfsNode[] { thing, socpak }, target, new ExtractOptions { ConvertCryXml = true });
			Assert.Empty(errors);
			Assert.Equal(cryXml, File.ReadAllBytes(Path.Combine(target, "thing.xml")));
			Assert.Equal(inner, File.ReadAllBytes(Path.Combine(target, "base.socpak")));

			// Turning decoding back on restores conversion and containers
			VfsOpen.GetOptions(root)!.Decode = true;
			Assert.True(socpak.IsContainer);
			Assert.Equal(ContentKind.CryXml, ContentInspector.Detect(thing));
			Assert.Equal("nested", Encoding.UTF8.GetString(((VfsFile)(await root.ResolveAsync("Data/base.socpak/inner.txt"))!).ReadAllBytes()));
		}
		finally
		{
			VfsOpen.Close(root);
		}
	}

	[Fact]
	public void Crc32CMatchesTheStandardCheckValue()
	{
		// The CRC-32C check value for "123456789"
		Assert.Equal(0xE3069283u, Crc32C.Compute("123456789"u8));
		Assert.Equal(0u, Crc32C.Compute(ReadOnlySpan<Byte>.Empty));

		// Incremental use gives the same result
		var data = Sample(100_003, 11);
		var running = Crc32C.Append(~0u, data.AsSpan(0, 50_001));
		Assert.Equal(Crc32C.Compute(data), ~Crc32C.Append(running, data.AsSpan(50_001)));
	}

	[Fact]
	public void ReadsCigLayoutAndSpanDecodes()
	{
		var data = Sample(70_000, 12);
		var path = this.Write(new P4kBuilder()
			.Add("Data/a.bin", data, P4kArchive.MethodZstd)
			.Add("Data/b.bin", data, P4kArchive.MethodZstd, encrypt: true)
			.Add("Data/c.bin", data));

		using var archive = P4kArchive.Open(path);

		for (var i = 0; i < archive.Count; i++)
		{
			var entry = archive.GetEntry(i);
			Assert.True(entry.IsCigLayout);

			// Data is 4096-aligned, right after the local header's page
			Assert.Equal(0, archive.GetDataOffset(entry) % 4096);
			Assert.Equal(entry.LocalHeaderOffset + 4096, archive.GetDataOffset(entry));

			Assert.Equal(data, archive.ReadAllBytes(entry));
			Assert.Equal(32, archive.GetStoredSha256(i).Length);
			Assert.Equal(128, archive.GetSignature(i).Length);
		}

		Assert.True(archive.GetEntry(1).IsEncrypted);
		Assert.False(archive.GetEntry(0).IsEncrypted);
	}

	[Fact]
	public void VerifiesEntriesAndFindsDamage()
	{
		var data = Sample(50_000, 13);
		var bytes = new P4kBuilder()
			.Add("Data/zstd.bin", data, P4kArchive.MethodZstd)
			.Add("Data/encrypted.bin", data, P4kArchive.MethodZstd, encrypt: true)
			.Add("Data/stored.bin", data)
			.Add("Data/other.bin", Sample(9_000, 14), P4kArchive.MethodZstd)
			.ToArray();

		var clean = Path.Combine(this._directory, "clean.p4k");
		File.WriteAllBytes(clean, bytes);

		using (var archive = P4kArchive.Open(clean))
		{
			var summary = archive.VerifyAll();
			Assert.Equal(4, summary.Checked);
			Assert.Empty(summary.Failures);
		}

		// Flip one byte of the stored data of entry 0: the stored hash catches it without decoding
		Int64 dataOffset;
		using (var archive = P4kArchive.Open(clean)) dataOffset = archive.GetDataOffset(archive.GetEntry(0));

		var damaged = (Byte[])bytes.Clone();
		damaged[dataOffset + 100] ^= 0xFF;
		var damagedPath = Path.Combine(this._directory, "damaged.p4k");
		File.WriteAllBytes(damagedPath, damaged);

		using (var archive = P4kArchive.Open(damagedPath))
		{
			Assert.Equal(P4kVerifyStatus.StoredHashMismatch, archive.Verify(0).Status);
			// Decoding fails or gives the wrong CRC when only content is checked
			Assert.NotEqual(P4kVerifyStatus.Ok, archive.Verify(0, P4kVerifyChecks.Content).Status);
			Assert.True(archive.Verify(1).IsOk);
		}

		// Break the local header's copy of the name of entry 2
		Int64 localOffset;
		using (var archive = P4kArchive.Open(clean)) localOffset = archive.GetEntry(2).LocalHeaderOffset;

		var badHeader = (Byte[])bytes.Clone();
		badHeader[localOffset + 30] ^= 0x20;
		var badHeaderPath = Path.Combine(this._directory, "badheader.p4k");
		File.WriteAllBytes(badHeaderPath, badHeader);

		using (var archive = P4kArchive.Open(badHeaderPath))
		{
			var result = archive.Verify(2);
			Assert.Equal(P4kVerifyStatus.BadLocalHeader, result.Status);
			Assert.Equal(new[] { 2 }, archive.VerifyAll().Failures.Select(f => f.Index));
		}
	}

	private sealed class SynchronousProgress<T>(Action<T> report) : IProgress<T>
	{
		public void Report(T value)
		{
			lock (this) report(value);
		}
	}
}
