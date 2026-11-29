using unforge;
using unp4k.archive.Content;

namespace unp4k.archive.tests;

public sealed class ContentNameTests
{
	/// <summary>
	/// CryXML can name elements "0", "1"… (Libs/CIGAudio/CIGAudioData.bin); the DOM accepts that
	/// but an XmlWriter does not, so such names are made readable as for DataForge
	/// </summary>
	[Theory]
	[InlineData("0", "_0")]
	[InlineData("12", "_12")]
	[InlineData("Genmod Seeds", "Genmod_Seeds")]
	[InlineData("objects", "objects")]
	[InlineData("", "_")]
	public void MakesInvalidXmlNamesReadable(String name, String expected) => Assert.Equal(expected, DataForgeElement.ElementName(name));

	/// <summary>
	/// A CryGUID is two little-endian 64-bit halves: these bytes from miningasteroid_006.brmp are
	/// the EntityCryGUID of its first entity
	/// </summary>
	[Fact]
	public void ReadsCryGuids()
	{
		var bytes = Convert.FromHexString("E2106C5266E98342A84987DD313D373B");
		Assert.Equal(Guid.Parse("4283e966-526c-10e2-3b37-3d31dd8749a8"), CryGuid.Read(bytes));
	}

	/// <summary>
	/// A .soc chunk file reads as XML: its CryXML entities converted, names in binary chunks listed
	/// </summary>
	[Fact]
	public void ReadsSocChunkFilesAsXml()
	{
		var entities = Fixtures.CryXml();
		var geometry = System.Text.Encoding.ASCII.GetBytes("\0\0\0\0objects/test/crate_a.cgf\0\x01\x02\x03");

		using var file = new MemoryStream();
		var w = new BinaryWriter(file);
		w.Write("CrChF"u8.ToArray()); w.Write((Byte)0); w.Write((Byte)0); w.Write((Byte)0); // magic, padded to 8
		w.BaseStream.Position = 4; w.Write(0x746); w.Write(2); w.Write(16);

		// Table: [type u16][version u16][id][size][offset]
		var data = 16 + 2 * 16;
		w.Write((UInt16)0x0010); w.Write((UInt16)1); w.Write(1); w.Write(geometry.Length); w.Write(data);
		w.Write((UInt16)0x0004); w.Write((UInt16)3); w.Write(2); w.Write(entities.Length); w.Write(data + geometry.Length);
		w.Write(geometry); w.Write(entities);

		var xml = SocFile.ToXml(file.ToArray());
		Assert.Equal(ContentKind.CryXml, ContentInspector.Detect("thing.soc", file.ToArray().AsSpan(0, 16)));
		Assert.Contains("<Name>objects/test/crate_a.cgf</Name>", xml);
		Assert.Contains("holds=\"entities (CryXML)\"", xml);
		Assert.Equal(2, SocFile.ReadChunks(file.ToArray()).Length);
	}

	/// <summary>
	/// SpreadsheetML stored as CryXML (Libs/Communication/Voice): xmlns declarations and prefixed
	/// names become real namespaces, so the XML is well-formed
	/// </summary>
	[Fact]
	public void KeepsXmlNamespacesFromCryXml()
	{
		var bytes = Fixtures.CryXml(("Workbook", new[] { ("xmlns", "urn:schemas-microsoft-com:office:spreadsheet"), ("xmlns:ss", "urn:schemas-microsoft-com:office:spreadsheet") }),
			("ss:Worksheet", new[] { ("ss:Name", "Lines"), ("undeclared:Thing", "1") }));

		var xml = ContentInspector.CryXmlToString(bytes);
		var document = new System.Xml.XmlDocument();
		document.LoadXml(xml);

		Assert.Equal("urn:schemas-microsoft-com:office:spreadsheet", document.DocumentElement!.NamespaceURI);
		var sheet = (System.Xml.XmlElement)document.DocumentElement.FirstChild!;
		Assert.Equal("Lines", sheet.GetAttribute("Name", "urn:schemas-microsoft-com:office:spreadsheet"));
		Assert.Equal("1", sheet.GetAttribute("undeclared_Thing"));
	}

	[Fact]
	public void UnpacksCharacterHeadFiles()
	{
		var payload = Enumerable.Range(0, 1800).Select(i => (Byte)(i % 7)).ToArray();
		using var zstd = new ZstdSharp.Compressor();
		var frame = zstd.Wrap(payload).ToArray();

		// "BB", two unknown fields, the sizes, the frame, then 0xDEADBEEF fill to 4 KB
		var file = new Byte[4096];
		for (var i = 16 + frame.Length; i + 4 <= file.Length; i += 4) BitConverter.TryWriteBytes(file.AsSpan(i), 0xDEADBEEFu);
		file[0] = (Byte)'B'; file[1] = (Byte)'B';
		BitConverter.TryWriteBytes(file.AsSpan(8), frame.Length);
		BitConverter.TryWriteBytes(file.AsSpan(12), payload.Length);
		frame.CopyTo(file, 16);

		Assert.Equal(payload, CharacterHeadFile.Unpack(file));
		Assert.Null(CharacterHeadFile.Unpack(new Byte[4096]));
	}
}

public sealed class QuickPreviewTests
{
	/// <summary>
	/// A big-endian 16-bit grid: a ramp from top to bottom
	/// </summary>
	public static Byte[] Ramp16(Int32 side = 64)
	{
		var data = new Byte[side * side * 2];
		for (var y = 0; y < side; y++) for (var x = 0; x < side; x++) System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan((y * side + x) * 2), (UInt16)(y * 1000));
		return data;
	}

	public static Byte[] Stars()
	{
		using var stream = new MemoryStream();
		var w = new BinaryWriter(stream);
		w.Write("STAR"u8); w.Write((UInt16)1); w.Write((UInt16)1); w.Write(2);
		w.Write(6.0f); w.Write(0f); w.Write(new Byte[] { 255, 255, 255, 255 }); // on the equator, 6h
		w.Write(18.0f); w.Write(45f); w.Write(new Byte[] { 255, 0, 0, 255 });
		return stream.ToArray();
	}

	[Fact]
	public void ReadsPlanetGridsBigEndian()
	{
		var image = RasterImage.Decode("x_displ.r16", Ramp16());
		Assert.Equal(64, image.Width);
		Assert.Equal(0, image.Rgba[0]);                        // top row: lowest
		Assert.Equal(255, image.Rgba[(63 * 64) * 4]);         // bottom row: highest
		Assert.Contains("height map", image.Description);
		Assert.Equal(ContentKind.Raster, ContentInspector.Detect("x.r16", Ramp16().AsSpan(0, 16)));
		Assert.Null(RasterImage.Shape("x.r16", 1000));
	}

	[Fact]
	public void ReadsTheStarCatalogue()
	{
		var stars = StarCatalogue.Read(Stars());
		Assert.Equal(2, stars.Length);
		Assert.Equal((18f, 45f), (stars[1].RightAscension, stars[1].Declination));

		// 6h on the equator: three quarters across (24h at the left), half way down
		var map = StarCatalogue.SkyMap(stars, 400);
		var o = (100 * 400 + 300) * 4;
		Assert.True(map.Rgba[o] > 200 && map.Rgba[o + 1] > 200);
	}

	[Fact]
	public void SummarisesFaceRigs()
	{
		var rig = new List<Byte>("RIG V1.9face_a\0\0\0\0"u8.ToArray());
		foreach (var name in new[] { "CTL_R_brow_down", "translateY", "CTL_R_brow_down", "microDown", "CTL_expressions", "blinkR" }) { rig.AddRange(System.Text.Encoding.ASCII.GetBytes(name)); rig.Add(0); }

		var text = FaceRigFiles.Describe("face.RigLogic", rig.ToArray());
		Assert.Contains("name: face_a", text);
		Assert.Contains("CTL_R_brow_down: microDown, translateY", text);
		Assert.Contains("Controls (2)", text);
	}

	[Fact]
	public void ReadsObjModels()
	{
		var obj = "# test\nv 0 0 0\nv 1 0 0\nv 1 1 0\nv 0 1 0\nvt 0 0\nvt 1 0\nvt 1 1\nvt 0 1\nf 1/1 2/2 3/3 4/4\n"u8;
		var mesh = unp4k.archive.Models.ObjModel.Read(obj);
		Assert.Equal(6, mesh.Indices.Length);    // the quad as two triangles
		Assert.Equal(4, mesh.Positions.Length);
		Assert.Equal(new System.Numerics.Vector3(1, 0, 1), mesh.Positions[2]); // Y-up to Z-up
		Assert.Equal(new System.Numerics.Vector2(1, 0), mesh.Uvs[2]);          // V flipped
	}
}
