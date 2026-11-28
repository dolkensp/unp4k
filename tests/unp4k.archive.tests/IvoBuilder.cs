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
			var id = unp4k.archive.Models.IvoAnimation.BoneHash(name);
			w.Write(id); w.Write(id); w.Write(parent);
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

	/// <summary>
	/// A model file with named nodes, each placed in the model by <c>World</c> (the local matrix is
	/// worked out from the parent's), followed by two UInt16 tables (of 2 and 1 entries, as the
	/// header says) and the names
	/// </summary>
	public static Byte[] ModelFile(String materialPath, params (String Name, Int32 Parent, Matrix4x4 World)[] nodes)
	{
		using var chunk = new MemoryStream();
		var w = new BinaryWriter(chunk);
		w.Write(0); w.Write(nodes.Length); w.Write(0); w.Write(2); w.Write(1);
		w.Write(new Byte[64 - 20]);

		static void Matrix(BinaryWriter w, Matrix4x4 m)
		{
			// 3×4 row-major: rotation columns, then translation in the fourth
			Single[] rows = [m.M11, m.M21, m.M31, m.M41, m.M12, m.M22, m.M32, m.M42, m.M13, m.M23, m.M33, m.M43];
			foreach (var value in rows) w.Write(value);
		}

		foreach (var (_, parent, world) in nodes)
		{
			var start = chunk.Position;
			Matrix4x4.Invert(parent >= 0 ? nodes[parent].World : Matrix4x4.Identity, out var toParent);
			Matrix(w, world);
			Matrix(w, world * toParent);
			w.Write(new Byte[116 - 96]);
			w.Write((UInt16)(parent >= 0 ? parent : 0xFFFF)); w.Write((UInt16)(parent >= 0 ? 2 : 3));
			w.Write(new Byte[208 - (chunk.Position - start)]);
		}

		w.Write((UInt16)7); w.Write((UInt16)8); w.Write((UInt16)9);
		foreach (var (name, _, _) in nodes) { w.Write(Encoding.ASCII.GetBytes(name)); w.Write((Byte)0); }

		return File(new[] { (0x83353333u, Encoding.UTF8.GetBytes(materialPath + "\0\0\0\0")), (0x70697FDAu, chunk.ToArray()) });
	}

	/// <summary>
	/// A ship with a default loadout, and its records (as the DataForge writes them):
	/// <list type="bullet">
	/// <item>Data/Objects/test/test_ship.cga: a 2 m cube, with nodes "hardpoint_engine" at (0, -5, 0)
	/// turned 90° about Z, and "hardpoint_dash" at (0, 3, 1)</item>
	/// <item>TEST_Engine (by class name) on hardpoint_engine: engine.cga, a 2 m cube with node
	/// "hardpoint_nozzle" at (1, 0, 0), where TEST_Nozzle (by reference, given by the ship's entry)
	/// goes: nozzle.cgf, a 2 m cube</item>
	/// <item>TEST_Engine again on hardpoint_seat, a port whose helper is hardpoint_dash, 1 m above it;
	/// the engine's own default loadout puts the nozzle on it</item>
	/// <item>an empty port, a port without a node, an item without a model and a class that does not exist</item>
	/// </list>
	/// </summary>
	public static (P4kBuilder Archive, System.Xml.XmlElement[] Records) LoadoutArchive()
	{
		var (positions, uvs, indices) = Cube(2);
		var nozzle = Guid.Parse("6f0c8a52-2c1d-4c56-9a51-5d0a9c7f1e01");

		var records = $"""
			<Records>
			  <EntityClassDefinition.TEST_Ship __path="libs/foundry/records/entities/spaceships/test_ship.xml" __ref="0d9f6b8e-6f35-4d0f-8b55-0a4c64b7d001">
			    <Components>
			      <SGeometryResourceParams><Geometry><Geometry><Geometry path="Objects\Test\test_ship.cga" /></Geometry></Geometry></SGeometryResourceParams>
			      <SItemPortContainerComponentParams><Ports>
			        <SItemPortDef Name="hardpoint_seat"><AttachmentImplementation><SItemPortDefAttachmentImplementationBone><Helper><Helper Name="hardpoint_dash"><Offset><Rotation x="0" y="0" z="0" /><Position x="0" y="0" z="1" /></Offset></Helper></Helper></SItemPortDefAttachmentImplementationBone></AttachmentImplementation></SItemPortDef>
			      </Ports></SItemPortContainerComponentParams>
			      <SEntityComponentDefaultLoadoutParams><loadout><SItemPortLoadoutManualParams><entries>
			        <SItemPortLoadoutEntryParams itemPortName="hardpoint_paint" />
			        <SItemPortLoadoutEntryParams itemPortName="hardpoint_engine" entityClassName="TEST_Engine">
			          <loadout><SItemPortLoadoutManualParams><entries>
			            <SItemPortLoadoutEntryParams itemPortName="hardpoint_nozzle" entityClassReference="{nozzle}" />
			          </entries></SItemPortLoadoutManualParams></loadout>
			        </SItemPortLoadoutEntryParams>
			        <SItemPortLoadoutEntryParams itemPortName="hardpoint_seat" entityClassName="TEST_Engine" />
			        <SItemPortLoadoutEntryParams itemPortName="hardpoint_nowhere" entityClassName="TEST_Engine" />
			        <SItemPortLoadoutEntryParams itemPortName="hardpoint_controller" entityClassName="TEST_Controller" />
			        <SItemPortLoadoutEntryParams itemPortName="hardpoint_ghost" entityClassName="TEST_Missing" />
			      </entries></SItemPortLoadoutManualParams></loadout></SEntityComponentDefaultLoadoutParams>
			    </Components>
			  </EntityClassDefinition.TEST_Ship>
			  <EntityClassDefinition.TEST_Engine __path="libs/foundry/records/entities/scitem/ships/test_engine.xml" __ref="0d9f6b8e-6f35-4d0f-8b55-0a4c64b7d002">
			    <Components>
			      <SGeometryResourceParams><Geometry><Geometry><Geometry path="objects/test/engine.cga" /></Geometry></Geometry></SGeometryResourceParams>
			      <SEntityComponentDefaultLoadoutParams><loadout><SItemPortLoadoutManualParams><entries>
			        <SItemPortLoadoutEntryParams itemPortName="hardpoint_nozzle" entityClassName="TEST_Nozzle" />
			      </entries></SItemPortLoadoutManualParams></loadout></SEntityComponentDefaultLoadoutParams>
			    </Components>
			  </EntityClassDefinition.TEST_Engine>
			  <EntityClassDefinition.TEST_Nozzle __path="libs/foundry/records/entities/scitem/ships/test_nozzle.xml" __ref="{nozzle}">
			    <Components>
			      <SGeometryResourceParams><Geometry><Geometry><Geometry path="objects/test/nozzle.cgf" /></Geometry></Geometry></SGeometryResourceParams>
			    </Components>
			  </EntityClassDefinition.TEST_Nozzle>
			  <EntityClassDefinition.TEST_Controller __path="libs/foundry/records/entities/scitem/ships/test_controller.xml" __ref="0d9f6b8e-6f35-4d0f-8b55-0a4c64b7d004">
			    <Components />
			  </EntityClassDefinition.TEST_Controller>
			</Records>
			""";

		var document = new System.Xml.XmlDocument();
		document.LoadXml(records);

		var archive = CubeArchive()
			.Add("Data/Objects/test/test_ship.cga", ModelFile("objects/test/cube",
				("test_ship", -1, Matrix4x4.Identity),
				("hardpoint_engine", 0, Matrix4x4.CreateRotationZ(MathF.PI / 2) * Matrix4x4.CreateTranslation(0, -5, 0)),
				("hardpoint_dash", 0, Matrix4x4.CreateTranslation(0, 3, 1))))
			.Add("Data/Objects/test/test_ship.cgam", MeshFile(positions, uvs, indices, materialIndex: 1))
			.Add("Data/Objects/test/engine.cga", ModelFile("objects/test/cube",
				("engine", -1, Matrix4x4.Identity),
				("hardpoint_nozzle", 0, Matrix4x4.CreateTranslation(1, 0, 0))))
			.Add("Data/Objects/test/engine.cgam", MeshFile(positions, uvs, indices, materialIndex: 1))
			.Add("Data/Objects/test/nozzle.cgf", ModelFile("objects/test/cube"))
			.Add("Data/Objects/test/nozzle.cgfm", MeshFile(positions, uvs, indices, materialIndex: 1));

		return (archive, document.DocumentElement!.ChildNodes.OfType<System.Xml.XmlElement>().ToArray());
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

	/// <summary>
	/// An animation clip (.caf) of frames 0 to 10 at 30 fps for a skeleton with "root" and "arm": root has
	/// two float rotation keys (byte times, both identity); arm turns from identity to 90° about Z
	/// (48-bit rotations at frames 0 and 10, timed by a bitset) and moves along Y from 5 to 7 (packed
	/// UInt16 positions, only Y active, UInt16 times)
	/// </summary>
	public static Byte[] AnimationFile()
	{
		using var info = new MemoryStream();
		var i = new BinaryWriter(info);
		i.Write(2u); i.Write((UInt16)30); i.Write((UInt16)2); i.Write(0x90000u); i.Write(0); i.Write(10);
		i.Write(0f); i.Write(0f); i.Write(0f); i.Write(1f); i.Write(0f); i.Write(0f); i.Write(0f);

		var rootHash = unp4k.archive.Models.IvoAnimation.BoneHash("root");
		var hashes = new[] { rootHash, unp4k.archive.Models.IvoAnimation.BoneHash("arm") };
		Array.Sort(hashes);

		// Block: header (12), 2 hashes (8), 2 controllers (48), then the keys
		const Int32 KeysStart = 12 + 8 + 48;
		using var keys = new MemoryStream();
		var k = new BinaryWriter(keys);
		var at = new Dictionary<String, Int32>();
		void Mark(String name) => at[name] = KeysStart + (Int32)keys.Position;

		// root: byte times, float quaternions
		Mark("rootTimes"); k.Write((Byte)0); k.Write((Byte)10); k.Write((UInt16)0);
		Mark("rootRotations"); for (var n = 0; n < 2; n++) { k.Write(0f); k.Write(0f); k.Write(0f); k.Write(1f); }
		// arm: bitset times (start 0, end 10, bits 0 and 10), 48-bit rotations
		Mark("armTimes"); k.Write((UInt16)0); k.Write((UInt16)10); k.Write((1u << 0) | (1u << 10));
		Mark("armRotations"); WriteQuat48(k, Quaternion.Identity); WriteQuat48(k, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2));
		// arm: UInt16 times, packed positions with only Y active (scale, offset), then the keys
		Mark("armPositionTimes"); k.Write((UInt16)0); k.Write((UInt16)10);
		Mark("armPositions"); k.Write(Single.MaxValue); k.Write(2f / 65535); k.Write(Single.MaxValue); k.Write(0f); k.Write(5f); k.Write(0f);
		k.Write((UInt16)0); k.Write((UInt16)65535);

		using var block = new MemoryStream();
		var w = new BinaryWriter(block);
		w.Write(0x66616323u); w.Write((UInt16)2); w.Write((UInt16)0xFFFF); w.Write((UInt32)keys.Length);
		foreach (var hash in hashes) w.Write(hash);
		for (var c = 0; c < 2; c++)
		{
			var start = 12 + 8 + c * 24;
			if (hashes[c] == rootHash)
			{
				w.Write((UInt16)2); w.Write((UInt16)0x8040); w.Write(at["rootTimes"] - start); w.Write(at["rootRotations"] - start);
				w.Write((UInt16)0); w.Write((UInt16)0); w.Write(0); w.Write(0);
			}
			else
			{
				w.Write((UInt16)2); w.Write((UInt16)0x8242); w.Write(at["armTimes"] - start); w.Write(at["armRotations"] - start);
				w.Write((UInt16)2); w.Write((UInt16)0xC241); w.Write(at["armPositionTimes"] - start); w.Write(at["armPositions"] - start);
			}
		}

		w.Write(keys.ToArray());
		return File(new[] { (0x4733C6EDu, info.ToArray()), (0xA9496CB5u, block.ToArray()) });
	}

	/// <summary>
	/// A 48-bit "smallest three" quaternion: three 15-bit components, then the largest one's index at bit 46
	/// </summary>
	private static void WriteQuat48(BinaryWriter w, Quaternion q)
	{
		Span<Single> c = stackalloc Single[] { q.X, q.Y, q.Z, q.W };
		var largest = 0;
		for (var i = 1; i < 4; i++) if (MathF.Abs(c[i]) > MathF.Abs(c[largest])) largest = i;
		var sign = c[largest] < 0 ? -1 : 1;

		UInt64 bits = 0;
		var shift = 0;
		for (var i = 0; i < 4; i++)
		{
			if (i == largest) continue;
			bits |= (UInt64)MathF.Floor((sign * c[i] + 0.707106781f) * 23170f + 0.5f) << shift;
			shift += 15;
		}

		bits |= (UInt64)largest << 46;
		w.Write((UInt16)bits); w.Write((UInt16)(bits >> 16)); w.Write((UInt16)(bits >> 32));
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
