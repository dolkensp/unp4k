using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace unp4k.archive.tests;

/// <summary>
/// Writes minimal Star Citizen "#ivo" models for tests (the layout read by IvoModel): a model
/// file with the material path chunk, and a mesh file with the mesh chunk.
/// </summary>
public static class IvoBuilder
{
	/// <summary>
	/// A cube of 6 quads (24 vertices, 12 triangles), each face mapped to the whole texture
	/// </summary>
	public static (Vector3[] Positions, Vector2[] Uvs, UInt16[] Indices) Cube(Single size)
	{
		var positions = new List<Vector3>();
		var uvs = new List<Vector2>();
		var indices = new List<UInt16>();
		var h = size / 2;

		void Face(Vector3 normal, Vector3 u, Vector3 v)
		{
			var start = (UInt16)positions.Count;
			var center = normal * h;
			positions.AddRange(new[] { center - u * h - v * h, center + u * h - v * h, center + u * h + v * h, center - u * h + v * h });
			uvs.AddRange(new[] { new Vector2(0, 1), new Vector2(1, 1), new Vector2(1, 0), new Vector2(0, 0) });
			indices.AddRange(new[] { start, (UInt16)(start + 1), (UInt16)(start + 2), start, (UInt16)(start + 2), (UInt16)(start + 3) });
		}

		Face(Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ);
		Face(-Vector3.UnitX, -Vector3.UnitY, Vector3.UnitZ);
		Face(Vector3.UnitY, -Vector3.UnitX, Vector3.UnitZ);
		Face(-Vector3.UnitY, Vector3.UnitX, Vector3.UnitZ);
		Face(Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY);
		Face(-Vector3.UnitZ, Vector3.UnitX, -Vector3.UnitY);

		return (positions.ToArray(), uvs.ToArray(), indices.ToArray());
	}

	/// <summary>
	/// A skeleton (.chr): bones by name, parent index and model-space position (no rotation)
	/// </summary>
	public static Byte[] SkeletonFile(params (String Name, Int32 Parent, Vector3 Position)[] bones)
	{
		using var chunk = new MemoryStream();
		var w = new BinaryWriter(chunk);
		w.Write(bones.Length);

		foreach (var (name, parent, position) in bones)
		{
			var local = parent >= 0 ? position - bones[parent].Position : position;
			w.Write(name.GetHashCode()); w.Write(name.GetHashCode()); w.Write(parent);
			w.Write(0f); w.Write(0f); w.Write(0f); w.Write(1f); w.Write(local.X); w.Write(local.Y); w.Write(local.Z);
			w.Write(0f); w.Write(0f); w.Write(0f); w.Write(1f); w.Write(position.X); w.Write(position.Y); w.Write(position.Z);
		}

		foreach (var (name, _, _) in bones) { w.Write(Encoding.UTF8.GetBytes(name)); w.Write((Byte)0); }

		return File(new[] { (0xC2011111u, chunk.ToArray()) });
	}

	/// <summary>
	/// A character: a skeleton with a "muzzle" bone at (0, 5, 0), a cube skin, and a cube attached
	/// to the muzzle 1 m along X, put together by a .cdf (Data/Objects/test/gun.cdf)
	/// </summary>
	public static P4kBuilder CharacterArchive()
	{
		var (positions, uvs, indices) = Cube(2);

		var cdf = """
			<CharacterDefinition>
			  <Model File="objects/test/rig.chr" />
			  <AttachmentList>
			    <Attachment Type="CA_SKIN" AName="body" Binding="objects/test/body.skin" Material="objects/test/cube.mtl" />
			    <Attachment Type="CA_BONE" AName="tip" Binding="objects/test/cube.cgf" BoneName="muzzle" RelRotation="1,0,0,0" RelPosition="1,0,0" />
			  </AttachmentList>
			</CharacterDefinition>
			""";

		return CubeArchive()
			.Add("Data/Objects/test/rig.chr", SkeletonFile(("root", -1, Vector3.Zero), ("muzzle", 0, new Vector3(0, 5, 0))))
			.Add("Data/Objects/test/body.skin", ModelFile("not_a_file_material"))
			.Add("Data/Objects/test/body.skinm", MeshFile(positions, uvs, indices, materialIndex: 1))
			.Add("Data/Objects/test/gun.cdf", cdf);
	}

	/// <summary>
	/// A flat grid of n×n quads (2n² triangles) on the XY plane
	/// </summary>
	public static (Vector3[] Positions, Vector2[] Uvs, UInt16[] Indices) Grid(Int32 n)
	{
		var positions = new List<Vector3>();
		var uvs = new List<Vector2>();
		var indices = new List<UInt16>();

		for (var y = 0; y <= n; y++)
		{
			for (var x = 0; x <= n; x++)
			{
				positions.Add(new Vector3(x, y, (x + y) % 2));
				uvs.Add(new Vector2(x / (Single)n, y / (Single)n));
			}
		}

		for (var y = 0; y < n; y++)
		{
			for (var x = 0; x < n; x++)
			{
				var a = (UInt16)(y * (n + 1) + x);
				var b = (UInt16)(a + n + 1);
				indices.AddRange(new[] { a, b, (UInt16)(a + 1), (UInt16)(a + 1), b, (UInt16)(b + 1) });
			}
		}

		return (positions.ToArray(), uvs.ToArray(), indices.ToArray());
	}

	public static Byte[] ModelFile(String materialPath) => File(new[] { (0x83353333u, Encoding.UTF8.GetBytes(materialPath + "\0\0\0\0")) });

	/// <summary>
	/// A model file with a node chunk: each node placed by a translation (the 3×4 row-major matrix at the node's start)
	/// </summary>
	public static Byte[] ModelFile(String materialPath, params Vector3[] nodeTranslations)
	{
		var nodes = new Byte[64 + nodeTranslations.Length * 208];
		BinaryPrimitives.WriteInt32LittleEndian(nodes.AsSpan(4), nodeTranslations.Length);

		for (var n = 0; n < nodeTranslations.Length; n++)
		{
			var m = nodes.AsSpan(64 + n * 208);
			Single[] row = [1, 0, 0, nodeTranslations[n].X, 0, 1, 0, nodeTranslations[n].Y, 0, 0, 1, nodeTranslations[n].Z];
			for (var i = 0; i < row.Length; i++) BinaryPrimitives.WriteSingleLittleEndian(m.Slice(i * 4), row[i]);
		}

		return File(new[] { (0x83353333u, Encoding.UTF8.GetBytes(materialPath + "\0\0\0\0")), (0x70697FDAu, nodes) });
	}

	/// <param name="materialIndex">Low half of the submesh's first field</param>
	/// <param name="node">High half of the submesh's first field</param>
	public static Byte[] MeshFile(Vector3[] positions, Vector2[] uvs, UInt16[] indices, Int32 materialIndex, Int32 node = 0)
	{
		var min = positions.Aggregate(Vector3.Min);
		var max = positions.Aggregate(Vector3.Max);
		var center = (min + max) / 2;
		var extent = (max - min) / 2;

		using var mesh = new MemoryStream();
		var w = new BinaryWriter(mesh);

		w.Write(0); w.Write(1); w.Write(positions.Length); w.Write(indices.Length); w.Write(1); w.Write(0f);
		w.Write(min.X); w.Write(min.Y); w.Write(min.Z); w.Write(max.X); w.Write(max.Y); w.Write(max.Z);
		w.Write(new Byte[168 - 48]);

		// One submesh: packed material/node, first index, index count, first vertex, 0, vertex count, 6 floats
		w.Write((UInt32)materialIndex | (UInt32)node << 16); w.Write(0); w.Write(indices.Length); w.Write(0); w.Write(0); w.Write(positions.Length);
		for (var i = 0; i < 6; i++) w.Write(0f);

		void Pad() { while (mesh.Position % 8 != 0) w.Write((Byte)0); }

		w.Write(0xEECDC168u); w.Write(2);
		foreach (var index in indices) w.Write(index);
		Pad();

		w.Write(0xB3A70D5Eu); w.Write(16);
		for (var i = 0; i < positions.Length; i++)
		{
			var snorm = (positions[i] - center) / new Vector3(Math.Max(extent.X, 1e-6f), Math.Max(extent.Y, 1e-6f), Math.Max(extent.Z, 1e-6f)) * 32767;
			w.Write((Int16)MathF.Round(snorm.X)); w.Write((Int16)MathF.Round(snorm.Y)); w.Write((Int16)MathF.Round(snorm.Z)); w.Write((Int16)32767);
			w.Write(0xFFFFFFFFu);
			w.Write(BitConverter.HalfToUInt16Bits((Half)uvs[i].X)); w.Write(BitConverter.HalfToUInt16Bits((Half)uvs[i].Y));
		}
		Pad();

		return File(new[] { (0xB8757777u, mesh.ToArray()) });
	}

	private static Byte[] File((UInt32 Type, Byte[] Data)[] chunks)
	{
		using var output = new MemoryStream();
		var w = new BinaryWriter(output);
		var tableOffset = 16;
		var dataOffset = tableOffset + chunks.Length * 16;

		w.Write(0x6F766923u); w.Write(0x900u); w.Write(chunks.Length); w.Write(tableOffset);

		var offset = (Int64)dataOffset;
		foreach (var (type, data) in chunks)
		{
			w.Write(type); w.Write(0x900u); w.Write(offset);
			offset += data.Length;
		}

		foreach (var (_, data) in chunks) w.Write(data);
		return output.ToArray();
	}

	/// <summary>
	/// A textured cube: Data/Objects/test/cube.cgf (+ .cgfm), its material and a red texture.
	/// Material index 1 is used, with node 3 packed into the high half of the submesh field.
	/// </summary>
	public static P4kBuilder CubeArchive()
	{
		var (positions, uvs, indices) = Cube(2);
		var (header, levels) = Fixtures.Bc1Texture(64);

		var mtl = """
			<Material MtlFlags="256">
			  <SubMaterials>
			    <Material Name="proxy" Shader="NoDraw" Diffuse="1,0,0" />
			    <Material Name="painted" Shader="Illum" Diffuse="1,1,1">
			      <Textures>
			        <Texture Map="TexSlot1" File="Objects/test/textures/red_diff.tif" />
			        <Texture Map="TexSlot2" File="Objects/test/textures/red_ddn.tif" />
			      </Textures>
			    </Material>
			  </SubMaterials>
			</Material>
			""";

		return new P4kBuilder()
			.Add("Data/Objects/test/cube.cgf", ModelFile("objects/test/cube"))
			.Add("Data/Objects/test/cube.cgfm", MeshFile(positions, uvs, indices, materialIndex: 1, node: 3), P4kArchive.MethodZstd)
			.Add("Data/Objects/test/cube.mtl", mtl)
			// A level of detail: like the game's, only a summary chunk; material and nodes come from cube.cgf
			.Add("Data/Objects/test/cube_lod1.cgf", File(new[] { (0x92914444u, new Byte[16]) }))
			.Add("Data/Objects/test/cube_lod1.cgfm", MeshFile(positions, uvs, indices, materialIndex: 1), P4kArchive.MethodZstd)
			.Add("Data/Objects/test/textures/red_diff.dds", header.Concat(levels.SelectMany(l => l)).ToArray());
	}

}
