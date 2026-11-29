using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace unp4k.archive.tests;

/// <summary>
/// Writes object container scenes (.soc chunk files) for tests, laid out as the game's
/// (docs/other-formats.md): a geometry chunk (0x0010) of names and placement records, and an
/// entity chunk (0x0004)
/// </summary>
public sealed class SocBuilder
{
	public sealed record Brush(Int32 Geometry, Matrix4x4 Transform, Int32 Material = -1, Int32 Palette = -1);

	public List<String> Geometry { get; } = new();
	public List<String> Materials { get; } = new();
	public List<String> Palettes { get; } = new();
	public List<Brush> Brushes { get; } = new();
	public Int32 Decals { get; set; }
	public Int32 Version { get; set; } = 15;

	/// <summary>
	/// Entity chunk contents (XML text; the game writes CryXML, which reads the same)
	/// </summary>
	public String? Entities { get; set; }

	/// <summary>
	/// The geometry chunk alone
	/// </summary>
	public Byte[] GeometryChunk()
	{
		using var output = new MemoryStream();
		var w = new BinaryWriter(output);

		w.Write(0); w.Write(this.Geometry.Count);
		foreach (var name in this.Geometry) Name(w, name);
		w.Write((UInt16)this.Materials.Count); w.Write((UInt16)this.Palettes.Count);
		foreach (var name in this.Materials) Name(w, name);
		foreach (var name in this.Palettes) Name(w, name);

		var brushSize = this.Version <= 11 ? 176 : 176 + 8 * (this.Version - 11);
		w.Write(this.Version);
		for (var i = 0; i < 3; i++) w.Write(-Single.MaxValue);
		for (var i = 0; i < 3; i++) w.Write(Single.MaxValue);
		w.Write(this.Brushes.Count * brushSize + this.Decals * 136);

		foreach (var brush in this.Brushes)
		{
			var record = new Byte[brushSize];
			var t = brush.Transform;
			BinaryPrimitives.WriteInt32LittleEndian(record, 1);
			// Bounding box: a metre around the origin of the brush
			Double[] box = [t.M41 - 1, t.M42 - 1, t.M43 - 1, t.M41 + 1, t.M42 + 1, t.M43 + 1];
			for (var i = 0; i < 6; i++) BinaryPrimitives.WriteDoubleLittleEndian(record.AsSpan(4 + i * 8), box[i]);
			BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(56), 0x20B83008);
			BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(60), (UInt16)brush.Geometry);
			record[62] = 100; record[63] = 100;

			// Row-major 3×4, translation in the fourth column
			Double[] m = [t.M11, t.M21, t.M31, t.M41, t.M12, t.M22, t.M32, t.M42, t.M13, t.M23, t.M33, t.M43];
			for (var i = 0; i < 12; i++) BinaryPrimitives.WriteDoubleLittleEndian(record.AsSpan(64 + i * 8), m[i]);

			var at = this.Version <= 11 ? 162 : 168;
			BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(at), 8);
			BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(at + 2), (UInt16)brush.Material);
			BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(at + 4), (UInt16)brush.Palette);
			w.Write(record);
		}

		for (var i = 0; i < this.Decals; i++)
		{
			var record = new Byte[136];
			BinaryPrimitives.WriteInt32LittleEndian(record, 16);
			w.Write(record);
		}

		return output.ToArray();
	}

	/// <summary>
	/// The whole .soc: header chunk, geometry chunk, entity chunk
	/// </summary>
	public Byte[] ToArray()
	{
		var chunks = new List<(UInt16 Type, UInt16 Version, Byte[] Data)> { (0x0002, 5, new Byte[4]), (0x0010, 1, this.GeometryChunk()) };
		if (this.Entities != null) chunks.Add((0x0004, 3, Encoding.UTF8.GetBytes(this.Entities)));

		using var output = new MemoryStream();
		var w = new BinaryWriter(output);
		w.Write("CrCh"u8); w.Write(0x746); w.Write(chunks.Count); w.Write(16);

		var offset = 16 + chunks.Count * 16;
		var id = 1;
		foreach (var (type, version, data) in chunks)
		{
			w.Write(type); w.Write(version); w.Write(id++); w.Write(data.Length); w.Write(offset);
			offset += data.Length;
		}

		foreach (var (_, _, data) in chunks) w.Write(data);
		return output.ToArray();
	}

	private static void Name(BinaryWriter w, String name)
	{
		var field = new Byte[256];
		Encoding.UTF8.GetBytes(name, field);
		w.Write(field);
	}

	/// <summary>
	/// A .socpak (a zip) holding a scene and its manifest
	/// </summary>
	public static Byte[] Socpak(String name, Byte[] soc, String manifest, params (String Name, Byte[] Data)[] more)
	{
		var builder = new P4kBuilder { Cig = false, Zip64 = false }.Add(name + ".soc", soc).Add(name + ".xml", manifest);
		foreach (var (file, data) in more) builder.Add(file, data);
		return builder.ToArray();
	}

	/// <summary>
	/// An #ivo model file with only a named node table (each node placed by a translation)
	/// </summary>
	public static Byte[] NodeModel(params (String Name, Vector3 Translation)[] nodes)
	{
		var names = Encoding.UTF8.GetBytes(String.Join("\0", nodes.Select(n => n.Name)) + "\0");
		var chunk = new Byte[64 + nodes.Length * 208 + names.Length];
		BinaryPrimitives.WriteInt32LittleEndian(chunk.AsSpan(4), nodes.Length);
		BinaryPrimitives.WriteInt32LittleEndian(chunk.AsSpan(20), names.Length);

		for (var n = 0; n < nodes.Length; n++)
		{
			var t = nodes[n].Translation;
			Single[] row = [1, 0, 0, t.X, 0, 1, 0, t.Y, 0, 0, 1, t.Z];
			for (var i = 0; i < row.Length; i++) BinaryPrimitives.WriteSingleLittleEndian(chunk.AsSpan(64 + n * 208 + i * 4), row[i]);
		}

		names.CopyTo(chunk, 64 + nodes.Length * 208);

		using var output = new MemoryStream();
		var w = new BinaryWriter(output);
		w.Write(0x6F766923u); w.Write(0x900u); w.Write(1); w.Write(16);
		w.Write(0x70697FDAu); w.Write(0x900u); w.Write(32L);
		w.Write(chunk);
		return output.ToArray();
	}
}
