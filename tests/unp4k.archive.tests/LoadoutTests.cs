using System.Numerics;
using System.Xml;
using unp4k.archive.Models;
using unp4k.archive.Vfs;

namespace unp4k.archive.tests;

public sealed class LoadoutTests : IDisposable
{
	private readonly String _directory = Directory.CreateTempSubdirectory("unp4k-loadout-").FullName;

	public void Dispose() => Directory.Delete(this._directory, recursive: true);

	[Fact]
	public void ReadsNodeNamesParentsAndLocalPlacement()
	{
		var (positions, uvs, indices) = IvoBuilder.Cube(2);
		var turned = Matrix4x4.CreateRotationZ(MathF.PI / 2) * Matrix4x4.CreateTranslation(0, -5, 0);
		var model = IvoModel.Read(
			IvoBuilder.ModelFile("objects/test/cube", ("ship", -1, Matrix4x4.CreateTranslation(0, 0, 1)), ("hardpoint_engine", 0, turned)),
			IvoBuilder.MeshFile(positions, uvs, indices, materialIndex: 0));

		Assert.Equal(new[] { "ship", "hardpoint_engine" }, model.Nodes.Select(n => n.Name));
		Assert.Equal(-1, model.Nodes[0].Parent);
		Assert.Equal(0, model.Nodes[1].Parent);

		var engine = model.FindNode("HARDPOINT_ENGINE")!.Value;
		Assert.Equal(turned, engine.World);
		Assert.True(Vector3.Distance(new Vector3(0, -5, -1), engine.Local.Translation) < 1e-5f);
		Assert.Null(model.FindNode("missing"));

		// The nodes of a model without a mesh can still be read
		Assert.Equal(2, IvoModel.ReadNodes(IvoBuilder.ModelFile("x", ("a", -1, Matrix4x4.Identity), ("b", 0, Matrix4x4.Identity))).Count);
	}

	[Fact]
	public void ResolvesANestedLoadout()
	{
		var (_, elements) = IvoBuilder.LoadoutArchive();
		var records = EntityRecordSource.FromRecords(elements);

		Assert.Equal("libs/foundry/records/entities/spaceships/test_ship.xml", LoadoutResolver.FindEntity(records, "Data/Objects/Test/test_ship.cga"));

		var loadout = LoadoutResolver.Resolve(records, "libs/foundry/records/entities/spaceships/test_ship.xml")!;
		Assert.Equal(@"Objects\Test\test_ship.cga", loadout.Geometry);
		Assert.Equal(new[] { "hardpoint_paint", "hardpoint_engine", "hardpoint_seat", "hardpoint_nowhere", "hardpoint_controller", "hardpoint_ghost" }, loadout.Entries.Select(e => e.Port));

		// An empty port, an item by class name, its nested item by reference (given by the ship)
		Assert.Null(loadout.Entries[0].ClassName);
		var engine = loadout.Entries[1];
		Assert.Equal("TEST_Engine", engine.ClassName);
		Assert.Equal("objects/test/engine.cga", engine.Geometry);
		Assert.Equal("hardpoint_engine", engine.Helper);
		var nozzle = Assert.Single(engine.Children);
		Assert.Equal("TEST_Nozzle", nozzle.ClassName);
		Assert.Equal("libs/foundry/records/entities/scitem/ships/test_nozzle.xml", nozzle.RecordPath);

		// A port with a helper and an offset; the item's own loadout when the entry gives none
		var seat = loadout.Entries[2];
		Assert.Equal("hardpoint_dash", seat.Helper);
		Assert.Equal(new Vector3(0, 0, 1), seat.Offset.Translation);
		Assert.Equal("TEST_Nozzle", Assert.Single(seat.Children).ClassName);

		// No model, and no record
		Assert.Null(loadout.Entries[4].Geometry);
		Assert.NotNull(loadout.Entries[4].RecordPath);
		Assert.Null(loadout.Entries[5].RecordPath);
		Assert.Equal("TEST_Missing", loadout.Entries[5].ClassName);

		Assert.Equal(6 + 3, loadout.All.Count());
	}

	[Fact]
	public void StopsAtCyclesAndTheDepthLimit()
	{
		// A rack whose own loadout fits another of itself, forever
		var document = new XmlDocument();
		document.LoadXml("""
			<EntityClassDefinition.TEST_Rack __path="libs/foundry/records/entities/scitem/test_rack.xml">
			  <SGeometryResourceParams><Geometry path="objects/test/rack.cga" /></SGeometryResourceParams>
			  <SEntityComponentDefaultLoadoutParams><loadout><SItemPortLoadoutManualParams><entries>
			    <SItemPortLoadoutEntryParams itemPortName="hardpoint_rack" entityClassName="TEST_Rack" />
			  </entries></SItemPortLoadoutManualParams></loadout></SEntityComponentDefaultLoadoutParams>
			</EntityClassDefinition.TEST_Rack>
			""");
		var records = EntityRecordSource.FromRecords(new[] { document.DocumentElement! });

		// The rack on itself once, then not again inside that
		var loadout = LoadoutResolver.Resolve(records, "libs/foundry/records/entities/scitem/test_rack.xml")!;
		var entry = Assert.Single(loadout.Entries);
		Assert.Equal("TEST_Rack", entry.ClassName);
		Assert.Empty(entry.Children);

		// The depth limit stops nesting too
		var (_, elements) = IvoBuilder.LoadoutArchive();
		var shallow = LoadoutResolver.Resolve(EntityRecordSource.FromRecords(elements), "libs/foundry/records/entities/spaceships/test_ship.xml", maxDepth: 1)!;
		Assert.All(shallow.Entries, e => Assert.Empty(e.Children));
	}

	[Fact]
	public void PutsTheLoadoutOnTheModel()
	{
		var path = Path.Combine(this._directory, "Ship.p4k");
		var (archive, elements) = IvoBuilder.LoadoutArchive();
		archive.Write(path);
		var root = P4kFolder.OpenFile(path);
		var records = EntityRecordSource.FromRecords(elements);

		try
		{
			var ship = (VfsFile)root.ResolveAsync("Data/Objects/test/test_ship.cga").Result!;

			// Without the loadout: the ship alone
			var bare = ModelLoader.Load(ship, records: records);
			Assert.Empty(bare.Attachments);
			Assert.Equal(12, bare.TriangleCount);

			var model = ModelLoader.Load(ship, includeLoadout: true, records: records);
			Assert.Equal(5, model.PartCount);
			Assert.Equal(5 * 12, model.TriangleCount);
			Assert.Equal("libs/foundry/records/entities/spaceships/test_ship.xml", model.Loadout!.EntityPath);
			Assert.Contains("Loadout: 4 of 6 items placed (1 with no node for their port, 1 fitted to items that were not placed)", model.Warnings);

			// The engine turned at its hardpoint, the nozzle at the engine's; the engine on the seat
			// port goes 1 m above the dash helper, with the nozzle from its own loadout
			Assert.Equal(new[] { "hardpoint_engine", "hardpoint_nozzle", "hardpoint_seat", "hardpoint_nozzle" }, model.Attachments.Select(a => a.Port));
			Assert.Equal(new[] { -1, 0, -1, 2 }, model.Attachments.Select(a => a.Parent));
			Assert.Equal(new[] { "Data/Objects/test/engine.cga", "Data/Objects/test/nozzle.cgf", "Data/Objects/test/engine.cga", "Data/Objects/test/nozzle.cgf" }, model.Attachments.Select(a => a.Model));

			Vector3 Centre(ModelAttachment a)
			{
				var span = model.Mesh.Positions.AsSpan(a.FirstVertex, a.VertexCount);
				var sum = Vector3.Zero;
				foreach (var p in span) sum += p;
				return sum / span.Length;
			}

			Assert.True(Vector3.Distance(new Vector3(0, -5, 0), Centre(model.Attachments[0])) < 1e-3f);
			Assert.True(Vector3.Distance(new Vector3(0, -4, 0), Centre(model.Attachments[1])) < 1e-3f);
			Assert.True(Vector3.Distance(new Vector3(0, 3, 2), Centre(model.Attachments[2])) < 1e-3f);
			Assert.True(Vector3.Distance(new Vector3(1, 3, 2), Centre(model.Attachments[3])) < 1e-3f);

			// World is Local × the parent's World; the ranges are each item's own, after the ship's
			var nozzle = model.Attachments[1];
			Assert.True(Vector3.Distance((nozzle.Local * model.Attachments[0].World).Translation, nozzle.World.Translation) < 1e-5f);
			Assert.Equal(24, model.Attachments[0].FirstVertex);
			Assert.All(model.Attachments, a => Assert.Equal((24, 36, 1), (a.VertexCount, a.IndexCount, a.SubmeshCount)));
			Assert.Equal(model.Mesh.Submeshes.Length, model.Attachments[^1].FirstSubmesh + 1);
			Assert.Equal("test_ship", model.Mesh.Nodes[0].Name);

			// Each item keeps its materials
			Assert.All(model.Mesh.Submeshes, s => Assert.Equal("painted", model.MaterialFor(s)!.Name));
			Assert.Equal(new[] { "Data/Objects/test/test_ship.cga", "Data/Objects/test/engine.cga", "Data/Objects/test/nozzle.cgf" }, model.Parts.Select(p => p.RelativePath));
		}
		finally
		{
			VfsOpen.Close(root);
		}
	}

	[Fact]
	public void ExportsTheLoadoutAsNodes()
	{
		var path = Path.Combine(this._directory, "Export.p4k");
		var (archive, elements) = IvoBuilder.LoadoutArchive();
		archive.Write(path);
		var root = P4kFolder.OpenFile(path);
		var records = EntityRecordSource.FromRecords(elements);

		try
		{
			var ship = (VfsFile)root.ResolveAsync("Data/Objects/test/test_ship.cga").Result!;

			// The items' files go in the .zip too
			var related = ModelExport.RelatedFiles(ship, includeLoadout: true, records: records).Select(f => f.RelativePath).ToList();
			Assert.Subset(related.ToHashSet(), new[] { "Data/Objects/test/test_ship.cgam", "Data/Objects/test/engine.cga", "Data/Objects/test/engine.cgam", "Data/Objects/test/nozzle.cgf", "Data/Objects/test/nozzle.cgfm", "Data/Objects/test/cube.mtl", "Data/Objects/test/textures/red_diff.dds" }.ToHashSet());
			Assert.DoesNotContain("Data/Objects/test/engine.cga", ModelExport.RelatedFiles(ship, records: records).Select(f => f.RelativePath));

			var glb = Path.Combine(this._directory, "ship.glb");
			ModelExport.WriteGltf(ship, glb, includeLoadout: true, records: records);

			var bytes = File.ReadAllBytes(glb);
			var doc = System.Text.Json.JsonDocument.Parse(bytes.AsMemory(20, BitConverter.ToInt32(bytes, 12))).RootElement;
			var nodes = doc.GetProperty("nodes").EnumerateArray().ToList();

			// The ship, its two engines, a nozzle under each
			Assert.Equal(new[] { "ship", "hardpoint_engine", "hardpoint_nozzle", "hardpoint_seat", "hardpoint_nozzle" }, nodes.Select(n => n.GetProperty("name").GetString()));
			Assert.Equal(new[] { 1, 3 }, nodes[0].GetProperty("children").EnumerateArray().Select(c => c.GetInt32()));
			Assert.Equal(new[] { 2 }, nodes[1].GetProperty("children").EnumerateArray().Select(c => c.GetInt32()));
			Assert.Equal(new[] { 0 }, doc.GetProperty("scenes")[0].GetProperty("nodes").EnumerateArray().Select(n => n.GetInt32()));
			Assert.Equal(5, doc.GetProperty("meshes").GetArrayLength());

			// The engine's node: game (0, -5, 0) is glTF (0, 0, 5), turned 90° about the game's Z (glTF's Y)
			var matrix = nodes[1].GetProperty("matrix").EnumerateArray().Select(v => v.GetSingle()).ToArray();
			Assert.Equal(new Single[] { 0, 0, 5, 1 }, matrix[12..], new ToleranceComparer(1e-5f));
			Assert.Equal(new Single[] { 0, 0, -1, 0 }, matrix[0..4], new ToleranceComparer(1e-5f));

			// Each item's mesh is in its own space: a cube around its origin
			var engineMesh = doc.GetProperty("meshes")[nodes[1].GetProperty("mesh").GetInt32()];
			var accessor = doc.GetProperty("accessors")[engineMesh.GetProperty("primitives")[0].GetProperty("attributes").GetProperty("POSITION").GetInt32()];
			Assert.Equal(-1, accessor.GetProperty("min")[1].GetSingle(), 3);
			Assert.Equal(1, accessor.GetProperty("max")[1].GetSingle(), 3);
		}
		finally
		{
			VfsOpen.Close(root);
		}
	}

	private sealed class ToleranceComparer(Single tolerance) : IEqualityComparer<Single>
	{
		public Boolean Equals(Single a, Single b) => MathF.Abs(a - b) <= tolerance;
		public Int32 GetHashCode(Single v) => 0;
	}

	/// <summary>
	/// Default loadouts from the real game (UNP4K_LARGE_ARCHIVE: a Data.p4k)
	/// </summary>
	[Fact]
	public void PutsDefaultLoadoutsOnShipsInTheGame()
	{
		var path = Environment.GetEnvironmentVariable("UNP4K_LARGE_ARCHIVE");
		if (path == null || !File.Exists(path)) Assert.Skip("Set UNP4K_LARGE_ARCHIVE to a Data.p4k to run");

		var root = P4kFolder.OpenFile(path);

		try
		{
			var arrow = (VfsFile)root.ResolveAsync("Data/Objects/Spaceships/Ships/ANVL/Arrow/ANVL_Arrow.cga").Result!;
			var loadout = ModelLoader.FindLoadout(arrow)!;
			Assert.Equal("libs/foundry/records/entities/spaceships/anvl_arrow.xml", loadout.EntityPath);
			Assert.Contains(loadout.Entries, e => e.Port == "hardpoint_thruster_main" && e.ClassName == "ANVL_Arrow_Thruster_Main" && e.Geometry!.EndsWith("anvl_arrow_thruster_main.cga", StringComparison.OrdinalIgnoreCase));
			Assert.Contains(loadout.All, e => e.Port == "hardpoint_weapon_01"); // gimbal mount -> gun, by reference

			var model = ModelLoader.Load(arrow, maxTextureSize: 0, includeLoadout: true);
			Assert.True(model.Attachments.Count >= 50, $"{model.Attachments.Count} items placed");
			var thruster = model.Attachments.Single(a => a.Port == "hardpoint_thruster_main");
			Assert.Equal(-3.3f, thruster.World.Translation.Y, 1);
			Assert.Contains(model.Parts, p => p.Name.Equals("ANVL_Arrow_Thruster_Main.cga", StringComparison.OrdinalIgnoreCase));

			// The Gladius' cockpit: seat and dashboard
			var gladius = (VfsFile)root.ResolveAsync("Data/Objects/Spaceships/Ships/AEGS/Gladius/AEGS_Gladius.cga").Result!;
			var cockpit = ModelLoader.Load(gladius, maxTextureSize: 0, includeLoadout: true);
			Assert.Contains(cockpit.Attachments, a => a.Port.Contains("seat", StringComparison.OrdinalIgnoreCase) && a.VertexCount > 0);
			Assert.Contains(cockpit.Attachments, a => a.Port.Contains("dashboard", StringComparison.OrdinalIgnoreCase) && a.VertexCount > 0);
		}
		finally
		{
			VfsOpen.Close(root);
		}
	}

	/// <summary>
	/// An item with no geometry of its own, placed last, has an empty range (the Avenger's loadout
	/// threw); its moving parts play (UNP4K_LARGE_ARCHIVE: a Data.p4k)
	/// </summary>
	[Fact]
	public void LoadsTheAvengerWithItsLoadout()
	{
		var path = Environment.GetEnvironmentVariable("UNP4K_LARGE_ARCHIVE");
		if (path == null || !File.Exists(path)) Assert.Skip("Set UNP4K_LARGE_ARCHIVE to a Data.p4k to run");

		var root = P4kFolder.OpenFile(path);
		try
		{
			var file = (VfsFile)root.ResolveAsync("Data/Objects/Spaceships/Ships/AEGS/Avenger/AEGS_Avenger.cga").Result!;
			var model = ModelLoader.Load(file, includeLoadout: true, maxTextureSize: 0, usePalette: false);
			Assert.True(model.Attachments.Count > 20);
			Assert.All(model.Attachments, a => Assert.InRange(a.FirstVertex + a.VertexCount, 0, model.Mesh.Positions.Length));

			var animations = ModelLoader.FindShipAnimations(model, file)!;
			Assert.Contains(animations.Actions, a => a.Contains("landing_gear", StringComparison.OrdinalIgnoreCase));

			// The front leg holds together through its whole extend: its wheel's keys store two axes
			// one after the other (read key by key, they played the motion twice and the wheel parted
			// from the leg), and two tyre vertices weighted to the wheel's compression bone follow the
			// piston around them
			var front = animations.Members.Single(m => m.Name.Contains("front_landing_gear_front"));
			var rig = front.Rig;
			Assert.Equal(2, rig.Parts.Sum(p => p.StrayVertices));

			var mesh = rig.Parts.First(p => p.IsSkinned).Skin!;
			var clip = front.Clips["landing_gear_extend"];
			for (var f = 0.05f; f < 1; f += 0.1f)
			{
				var moved = rig.Apply(IvoAnimation.PoseLayers(rig.Skeleton, new[] { (clip, clip.StartFrame + (clip.EndFrame - clip.StartFrame) * f) }, false));
				for (var i = 0; i + 2 < mesh.Indices.Length; i += 3)
				{
					for (var e = 0; e < 3; e++)
					{
						Int32 a = mesh.Indices[i + e], b = mesh.Indices[i + (e + 1) % 3];
						var rest = System.Numerics.Vector3.Distance(rig.BindPositions[a], rig.BindPositions[b]);
						if (rest > 0.001f) Assert.InRange(System.Numerics.Vector3.Distance(moved[a], moved[b]) / rest, 0, 20);
					}
				}
			}
		}
		finally
		{
			VfsOpen.Close(root);
		}
	}

	/// <summary>
	/// What is fitted to a moving node goes with it: the Eclipse's main gear hangs from its wingtips,
	/// which fold up as the gear extends (UNP4K_LARGE_ARCHIVE: a Data.p4k)
	/// </summary>
	[Fact]
	public void FittedItemsFollowTheNodesTheyHangFrom()
	{
		var path = Environment.GetEnvironmentVariable("UNP4K_LARGE_ARCHIVE");
		if (path == null || !File.Exists(path)) Assert.Skip("Set UNP4K_LARGE_ARCHIVE to a Data.p4k to run");

		var root = P4kFolder.OpenFile(path);
		try
		{
			var file = (VfsFile)root.ResolveAsync("Data/Objects/Spaceships/Ships/AEGS/Eclipse/AEGS_Eclipse.cga").Result!;
			var model = ModelLoader.Load(file, includeLoadout: true, maxTextureSize: 0, usePalette: false);
			var animations = ModelLoader.FindShipAnimations(model, file)!;
			var left = model.Attachments.Single(a => a.Port == "landinggear_left");

			// Extended, the leg is as loaded in itself, but the folded wing has carried it inboard
			var end = animations.Apply("landing_gear_extend", 99f);
			var before = model.Mesh.Positions.Skip(left.FirstVertex).Take(left.VertexCount).Average(p => p.X);
			var after = end.Skip(left.FirstVertex).Take(left.VertexCount).Average(p => p.X);
			Assert.True(Math.Abs(after - before) > 0.5, $"the left gear stayed at x {before:0.00} (now {after:0.00})");
		}
		finally
		{
			VfsOpen.Close(root);
		}
	}
}
