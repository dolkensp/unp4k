using System.Text;
using unp4k.archive.Content;
using unp4k.archive.Vfs;

namespace unp4k.archive.tests;

public sealed class ContentTests : IDisposable
{
	private readonly String _directory = Directory.CreateTempSubdirectory("unp4k-tests-").FullName;

	public void Dispose() => Directory.Delete(this._directory, recursive: true);

	private VfsFolder Open(P4kBuilder builder)
	{
		var path = Path.Combine(this._directory, Guid.NewGuid() + ".p4k");
		builder.Write(path);
		return P4kFolder.OpenFile(path);
	}

	private static void AssertColour(DdsImage image, Int32 level)
	{
		var (r, g, b) = Fixtures.LevelColour(level);
		Assert.Equal(new[] { r, g, b, (Byte)255 }, image.Rgba.Take(4));
	}

	[Fact]
	public void DecodesUnsplitDds()
	{
		var (header, levels) = Fixtures.Bc1Texture(64);
		var root = this.Open(new P4kBuilder().Add("tex.dds", header.Concat(levels.SelectMany(l => l)).ToArray()));

		try
		{
			var file = (VfsFile)root.ResolveAsync("tex.dds").Result!;
			Assert.Equal(ContentKind.Dds, ContentInspector.Detect(file));

			var image = DdsDecoder.Decode(file);
			Assert.Equal((64, 64), (image.Width, image.Height));
			AssertColour(image, 0);

			// A size limit picks the largest level that fits
			var small = DdsDecoder.Decode(file, maxDimension: 16);
			Assert.Equal(16, small.Width);
			AssertColour(small, 2);
		}
		finally
		{
			VfsOpen.Close(root);
		}
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void DecodesSplitDdsWhicheverWayPartsAreNumbered(Boolean highestIsLargest)
	{
		// name.dds holds the header and mips 3+, name.dds.N hold mips 0-2 one per file
		var (header, levels) = Fixtures.Bc1Texture(64);
		var builder = new P4kBuilder().Add("Data/tex.dds", header.Concat(levels.Skip(3).SelectMany(l => l)).ToArray(), P4kArchive.MethodZstd);

		for (var part = 1; part <= 3; part++)
		{
			var level = highestIsLargest ? 3 - part : part - 1;
			builder.Add($"Data/tex.dds.{part}", levels[level], P4kArchive.MethodZstd);
		}

		var root = this.Open(builder);

		try
		{
			var file = (VfsFile)root.ResolveAsync("Data/tex.dds").Result!;
			var image = DdsDecoder.Decode(file);

			Assert.Equal(64, image.Width);
			AssertColour(image, 0);
			Assert.Contains("split into 4 files", image.Description);

			// The parts themselves are not shown as textures
			var part1 = (VfsFile)root.ResolveAsync("Data/tex.dds.1").Result!;
			Assert.Equal(ContentKind.Binary, ContentInspector.Detect(part1));
		}
		finally
		{
			VfsOpen.Close(root);
		}
	}

	[Fact]
	public void DecodesSplitAlphaTexture()
	{
		var (header, levels) = Fixtures.Bc1Texture(32);
		var root = this.Open(new P4kBuilder()
			.Add("t.dds.a", header.Concat(levels.Skip(1).SelectMany(l => l)).ToArray())
			.Add("t.dds.1a", levels[0]));

		try
		{
			var image = DdsDecoder.Decode((VfsFile)root.ResolveAsync("t.dds.a").Result!);
			Assert.Equal(32, image.Width);
			AssertColour(image, 0);
		}
		finally
		{
			VfsOpen.Close(root);
		}
	}

	[Fact]
	public void DetectsTextAndBinary()
	{
		Assert.Equal(ContentKind.Xml, ContentInspector.Detect("a.mtl", "﻿<Material/>"u8));
		Assert.Equal(ContentKind.Text, ContentInspector.Detect("a.cfg", "sys_spec=1"u8));
		Assert.Equal(ContentKind.Text, ContentInspector.Detect("noext", "plain words"u8));
		Assert.Equal(ContentKind.Binary, ContentInspector.Detect("a.cgf", new Byte[] { 0x43, 0x72, 0x43, 0x68, 0, 1, 2 }));
		Assert.Equal(ContentKind.CryXml, ContentInspector.Detect("a.xml", "CryXmlB\0"u8));
	}
}

public sealed class DataForgeTests : IDisposable
{
	private readonly String _directory = Directory.CreateTempSubdirectory("unp4k-tests-").FullName;

	public void Dispose() => Directory.Delete(this._directory, recursive: true);

	/// <summary>
	/// A real game database placed in the repo root (not committed); tests skip without it
	/// </summary>
	private static String? FindGameDcb()
	{
		for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
		{
			var candidate = Path.Combine(directory.FullName, "Game2.dcb");
			if (File.Exists(candidate)) return candidate;
		}

		return null;
	}

	private const String TagDatabase = "libs/foundry/records/tagdatabase/tagdatabase.tagdatabase.xml";

	[Fact]
	public void BrowsesLooseDcb()
	{
		var dcb = FindGameDcb();
		if (dcb == null) Assert.Skip("Game2.dcb not found");

		var root = DataForgeFolder.OpenFile(dcb);

		try
		{
			var file = (DataForgeRecordFile)root.ResolveAsync(TagDatabase).Result!;
			Assert.True(file.RecordCount > 1);

			var xml = Encoding.UTF8.GetString(file.ReadAllBytes());
			Assert.StartsWith($"<Records __path=\"{TagDatabase}\">", xml);

			Assert.Contains(VfsSearch.Search(root, "tagdatabase.tagdatabase"), f => f == file);
		}
		finally
		{
			VfsOpen.Close(root);
		}
	}

	[Fact]
	public void MountsCompressedDcbInsideP4k()
	{
		var dcb = FindGameDcb();
		if (dcb == null) Assert.Skip("Game2.dcb not found");

		var path = Path.Combine(this._directory, "Data.p4k");
		new P4kBuilder().Add("Data/Game2.dcb", File.ReadAllBytes(dcb), P4kArchive.MethodZstd).Write(path);

		var loose = DataForgeFolder.OpenFile(dcb);
		var root = P4kFolder.OpenFile(path);

		try
		{
			var record = (VfsFile)root.ResolveAsync("Data/Game2.dcb/" + TagDatabase).Result!;
			var expected = (VfsFile)loose.ResolveAsync(TagDatabase).Result!;

			Assert.Equal(expected.ReadAllBytes(), record.ReadAllBytes());
			Assert.Equal("Game2.dcb", ((VfsFile)root.ResolveAsync("Data/Game2.dcb").Result!).Name);
		}
		finally
		{
			VfsOpen.Close(root);
			VfsOpen.Close(loose);
		}
	}
}
