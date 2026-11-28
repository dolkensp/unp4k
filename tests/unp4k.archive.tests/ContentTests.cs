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

	/// <summary>
	/// A minimal legacy DDS header (no mips) with the given pixel format fields
	/// </summary>
	private static Byte[] LegacyHeader(Int32 size, UInt32 flags, UInt32 fourCc, Int32 bitCount, UInt32 r, UInt32 g, UInt32 b, UInt32 a)
	{
		var h = new Byte[128];
		"DDS "u8.CopyTo(h);
		BitConverter.GetBytes(124).CopyTo(h, 4);
		BitConverter.GetBytes(size).CopyTo(h, 12);
		BitConverter.GetBytes(size).CopyTo(h, 16);
		BitConverter.GetBytes(1).CopyTo(h, 28);
		BitConverter.GetBytes(flags).CopyTo(h, 80);
		BitConverter.GetBytes(fourCc).CopyTo(h, 84);
		BitConverter.GetBytes(bitCount).CopyTo(h, 88);
		BitConverter.GetBytes(r).CopyTo(h, 92);
		BitConverter.GetBytes(g).CopyTo(h, 96);
		BitConverter.GetBytes(b).CopyTo(h, 100);
		BitConverter.GetBytes(a).CopyTo(h, 104);
		return h;
	}

	private DdsImage DecodeSingle(String name, Byte[] bytes)
	{
		var root = this.Open(new P4kBuilder().Add(name, bytes));
		try { return DdsDecoder.Decode((VfsFile)root.ResolveAsync(name).Result!); }
		finally { VfsOpen.Close(root); }
	}

	[Fact]
	public void DecodesGlossTextureWithoutMagic()
	{
		// Star Citizen's name.dds.a starts straight at the header, without "DDS "
		var (header, levels) = Fixtures.Bc1Texture(16);
		var bytes = header.Skip(4).Concat(levels.SelectMany(l => l)).ToArray();

		Assert.True(DdsDecoder.IsDds(bytes));
		Assert.Equal(ContentKind.Dds, ContentInspector.Detect("t_ddna.dds.a", bytes.AsSpan(0, 16)));
		AssertColour(this.DecodeSingle("t_ddna.dds.a", bytes), 0);
	}

	[Fact]
	public void ConvertsSignedBlocksToUnsigned()
	{
		// A BC4 SNORM block with both endpoints 0 (signed) decodes as mid grey
		var block = new Byte[8];
		DdsDecoder.MakeUnsigned(block, 8);
		Assert.Equal(new Byte[] { 0x80, 0x80, 0, 0, 0, 0, 0, 0 }, block);

		// BC5 blocks have two channel halves, each with its own endpoints
		var bc5 = new Byte[] { 0x7F, 0x81, 1, 2, 3, 4, 5, 6, 0x00, 0xFF, 1, 2, 3, 4, 5, 6 };
		DdsDecoder.MakeUnsigned(bc5, 16);
		Assert.Equal(new Byte[] { 0xFF, 0x01, 1, 2, 3, 4, 5, 6, 0x80, 0x7F, 1, 2, 3, 4, 5, 6 }, bc5);
	}

	[Fact]
	public void DecodesMaskedAndFloatFormats()
	{
		// 24-bit BGR: one red pixel per 3 bytes (blue, green, red in memory)
		var rgb = LegacyHeader(4, 0x40, 0, 24, 0xFF0000, 0xFF00, 0xFF, 0).Concat(Enumerable.Repeat(new Byte[] { 0, 0, 255 }, 16).SelectMany(p => p)).ToArray();
		var image = this.DecodeSingle("rgb.dds", rgb);
		Assert.Equal(new Byte[] { 255, 0, 0, 255 }, image.Rgba.Take(4));

		// 8-bit luminance shows as grey
		var lum = LegacyHeader(4, 0x20000, 0, 8, 0xFF, 0, 0, 0).Concat(Enumerable.Repeat((Byte)200, 16)).ToArray();
		Assert.Equal(new Byte[] { 200, 200, 200, 255 }, this.DecodeSingle("lum.dds", lum).Rgba.Take(4));

		// G16R16F (legacy numeric FourCC 112): channels are scaled to their own range
		var half = (Single v) => BitConverter.GetBytes(BitConverter.HalfToUInt16Bits((Half)v));
		var pixels = Enumerable.Range(0, 16).SelectMany(i => half(i).Concat(half(-i))).ToArray();
		var floats = this.DecodeSingle("vec.dds", LegacyHeader(4, 0x4, 112, 0, 0, 0, 0, 0).Concat(pixels).ToArray());
		Assert.Equal(new Byte[] { 0, 255, 0, 255 }, floats.Rgba.Take(4));
		Assert.Equal(new Byte[] { 255, 0, 0, 255 }, floats.Rgba.Skip(15 * 4).Take(4));
		Assert.Contains("G16R16 float", floats.Description);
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
			var dcbFile = (P4kFile)root.ResolveAsync("Data/Game2.dcb").Result!;
			Assert.Equal("Game2.dcb", dcbFile.Name);

			// The first mount built the decoded cache; a fresh archive reuses it
			Assert.True(dcbFile.BuiltCache);
			var again = P4kFolder.OpenFile(path);
			try
			{
				var dcb2 = (P4kFile)again.ResolveAsync("Data/Game2.dcb").Result!;
				var record2 = (VfsFile)again.ResolveAsync("Data/Game2.dcb/" + TagDatabase).Result!;
				Assert.False(dcb2.BuiltCache);
				Assert.Equal(expected.ReadAllBytes(), record2.ReadAllBytes());
			}
			finally
			{
				VfsOpen.Close(again);
			}
		}
		finally
		{
			VfsOpen.Close(root);
			VfsOpen.Close(loose);
		}
	}
}
