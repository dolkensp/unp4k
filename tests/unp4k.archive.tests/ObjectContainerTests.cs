using System.Numerics;
using System.Xml;
using unp4k.archive.Models;
using unp4k.archive.Vfs;

namespace unp4k.archive.tests;

public sealed class ObjectContainerTests : IDisposable
{
	private readonly String _directory = Directory.CreateTempSubdirectory("unp4k-socs-").FullName;

	public void Dispose() => Directory.Delete(this._directory, recursive: true);

	private static readonly Matrix4x4 Turned = Matrix4x4.CreateRotationZ(MathF.PI / 2) * Matrix4x4.CreateTranslation(10, -4, 2);

	private static void Near(Matrix4x4 expected, Matrix4x4 actual)
	{
		for (var r = 0; r < 4; r++)
		{
			for (var c = 0; c < 4; c++) Assert.Equal(expected[r, c], actual[r, c], 1e-4f);
		}
	}

	[Theory]
	[InlineData(8)]
	[InlineData(13)]
	[InlineData(15)]
	public void ReadsBrushPlacements(Int32 version)
	{
		var soc = new SocBuilder { Version = version, Decals = 2 };
		soc.Geometry.AddRange(["objects/a.cgf", "data/objects/b.cgf"]);
		soc.Materials.Add("objects/override");
		soc.Palettes.Add("Libs/Foundry/Records/TintPalettes/test|wall");
		soc.Brushes.Add(new SocBuilder.Brush(1, Turned, Material: 0, Palette: 0));
		soc.Brushes.Add(new SocBuilder.Brush(0, Matrix4x4.CreateScale(2) * Matrix4x4.CreateTranslation(1, 2, 3)));

		var chunk = SocGeometry.Read(soc.GeometryChunk());

		Assert.Equal(version, chunk.Version);
		Assert.Equal(["objects/a.cgf", "data/objects/b.cgf"], chunk.Geometry);
		Assert.Equal("objects/override", Assert.Single(chunk.Materials));
		Assert.Equal(2, chunk.Brushes.Length);
		Assert.Equal(2, chunk.Decals);
		Assert.Equal(0, chunk.UnreadBytes);

		var turned = chunk.Brushes[0];
		Assert.Equal((1, 0, 0), (turned.Geometry, turned.Material, turned.Palette));
		Near(Turned, turned.Transform);
		Assert.Equal(new Vector3(9, -5, 1), turned.BoundsMin);

		var scaled = chunk.Brushes[1];
		Assert.Equal((0, -1, -1), (scaled.Geometry, scaled.Material, scaled.Palette));
		Assert.Equal(new Vector3(2, 2, 6), Vector3.Transform(new Vector3(0.5f, 0, 1.5f), scaled.Transform));
	}

	[Fact]
	public void StopsAtPlacementsOfUnknownKind()
	{
		var soc = new SocBuilder();
		soc.Geometry.Add("objects/a.cgf");
		soc.Brushes.Add(new SocBuilder.Brush(0, Matrix4x4.Identity));
		var data = soc.GeometryChunk();

		// Turn the brush into a record type whose size is not known
		data[data.Length - 208] = 9;
		var chunk = SocGeometry.Read(data);

		Assert.Empty(chunk.Brushes);
		Assert.Equal(208, chunk.UnreadBytes);
	}

	[Fact]
	public void RejectsCountsBeyondTheChunk()
	{
		var soc = new SocBuilder();
		soc.Geometry.Add("objects/a.cgf");
		var data = soc.GeometryChunk();
		data[4] = 200;

		Assert.Throws<InvalidDataException>(() => SocGeometry.Read(data));
	}

	[Fact]
	public void ReadsEntitiesWithTheirGeometry()
	{
		var entities = ObjectContainer.ReadEntities("""
			<Entities>
			  <Entity Name="sign" EntityClass="GeomEntity" EntityClassGUID="01817445-e0c4-49a1-821d-e17740b5ffcc" Pos="1,2,3" Rotate="0.70710677,0,0,0.70710677" Scale="2">
			    <PropertiesDataCore>
			      <EntityGeometryResource>
			        <Geometry><Geometry>
			          <Geometry __type="GlobalResourceGeometry" path="objects/sign.cga" />
			          <Material __type="GlobalResourceMaterial" path="objects/sign_red" />
			        </Geometry></Geometry>
			      </EntityGeometryResource>
			    </PropertiesDataCore>
			    <RenderProxy Palette="Libs/Foundry/Records/TintPalettes/test|addon" />
			  </Entity>
			  <Entity Name="door" EntityClass="Door" ParentEntityCryGUID="4ab4f34f-b023-8805-f07a-a8629c8db69e" Pos="5,0,0" />
			</Entities>
			"""u8);

		Assert.Equal(2, entities.Count);
		var sign = entities[0];
		Assert.Equal(("objects/sign.cga", "objects/sign_red", "Libs/Foundry/Records/TintPalettes/test|addon"), (sign.Geometry, sign.Material, sign.Palette));
		Assert.Equal(Guid.Parse("01817445-e0c4-49a1-821d-e17740b5ffcc"), sign.ClassGuid);
		// Scaled by 2, turned a quarter about Z (w,x,y,z), then moved
		var p = Vector3.Transform(Vector3.UnitX, sign.Transform);
		Assert.Equal(1, p.X, 1e-4f); Assert.Equal(4, p.Y, 1e-4f); Assert.Equal(3, p.Z, 1e-4f);

		Assert.Null(entities[1].Geometry);
		Assert.True(entities[1].Attached);
	}

	[Fact]
	public void ReadsManifestChildren()
	{
		var children = ObjectContainer.ReadManifest("""
			<ObjectContainer version="14" name="body">
			 <StreamingOCs>
			  <OC name="body.soc">
			   <StreamingOCs>
			    <OC name="body/lights_default.soc" />
			    <OC name="body/lights_emergency.soc" />
			   </StreamingOCs>
			  </OC>
			 </StreamingOCs>
			 <ChildObjectContainers>
			  <Child external="0" name="body\Audio_Default" visible="1" />
			  <Child external="1" name="Data/ObjectContainers/test/room.socpak" pos="1,2,3" rot="0.70710677,0,0,0.70710677" />
			 </ChildObjectContainers>
			</ObjectContainer>
			"""u8);

		Assert.Equal(4, children.Count);
		Assert.Equal(new ObjectContainerChild("body\\Audio_Default", false, true, Matrix4x4.Identity), children[0]);
		Assert.True(children[1].External);
		Near(Matrix4x4.CreateRotationZ(MathF.PI / 2) * Matrix4x4.CreateTranslation(1, 2, 3), children[1].Transform);
		Assert.Equal(("body/lights_default", true), (children[2].Name, children[2].Visible));
		Assert.Equal(("body/lights_emergency", false), (children[3].Name, children[3].Visible));
	}

	/// <summary>
	/// An archive with a ship model (nodes), a container that places a brush and an entity and
	/// holds a child container twice, and a container that contains itself
	/// </summary>
	private String WriteArchive()
	{
		var room = new SocBuilder();
		room.Geometry.Add("objects/test/chair.cgf");
		room.Brushes.Add(new SocBuilder.Brush(0, Matrix4x4.CreateTranslation(0, 1, 0)));

		var hold = new SocBuilder
		{
			Entities = """
				<Entities>
				  <Entity Name="door" EntityClass="Door" EntityClassGUID="f130e12e-fd92-4ea9-ae88-06e1f2c98080" Pos="0,0,5" />
				  <Entity Name="box" EntityClass="GeomEntity" Pos="0,0,6">
				    <PropertiesDataCore><EntityGeometryResource><Geometry><Geometry>
				      <Geometry __type="GlobalResourceGeometry" path="Data/objects/test/box.cgf" />
				    </Geometry></Geometry></EntityGeometryResource></PropertiesDataCore>
				  </Entity>
				</Entities>
				""",
		};
		hold.Geometry.Add("data/objects/test/wall.cgf");
		hold.Palettes.Add("Libs/Foundry/Records/TintPalettes/test|wall");
		hold.Brushes.Add(new SocBuilder.Brush(0, Turned, Palette: 0));

		var holdManifest = """
			<ObjectContainer name="hold">
			 <ChildObjectContainers>
			  <Child external="1" name="Data/ObjectContainers/test/room.socpak" pos="2,0,0" rot="1,0,0,0" />
			  <Child external="1" name="ObjectContainers/test/room.socpak" pos="-2,0,0" rot="0,0,0,1" />
			  <Child external="1" name="ObjectContainers/test/missing.socpak" pos="0,0,0" rot="1,0,0,0" />
			 </ChildObjectContainers>
			</ObjectContainer>
			""";

		var loop = new SocBuilder();
		loop.Geometry.Add("objects/test/pipe.cgf");
		loop.Brushes.Add(new SocBuilder.Brush(0, Matrix4x4.Identity));
		var loopManifest = """<ObjectContainer name="loop"><ChildObjectContainers><Child external="1" name="ObjectContainers/test/loop.socpak" pos="1,0,0" rot="1,0,0,0" /></ChildObjectContainers></ObjectContainer>""";

		var path = Path.Combine(this._directory, "Socs.p4k");
		new P4kBuilder()
			.Add("Data/ObjectContainers/test/hold.socpak", SocBuilder.Socpak("hold", hold.ToArray(), holdManifest))
			.Add("Data/ObjectContainers/test/room.socpak", SocBuilder.Socpak("room", room.ToArray(), """<ObjectContainer name="room" />"""))
			.Add("Data/ObjectContainers/test/loop.socpak", SocBuilder.Socpak("loop", loop.ToArray(), loopManifest))
			.Add("Data/Objects/test/ship.cga", SocBuilder.NodeModel(("body", Vector3.Zero), ("helper_hold", new Vector3(0, -20, 3))))
			.Write(path);
		return path;
	}

	[Fact]
	public void PlacesContainersAndTheirChildren()
	{
		var root = P4kFolder.OpenFile(this.WriteArchive());
		try
		{
			var hold = (VfsFile)root.ResolveAsync("Data/ObjectContainers/test/hold.socpak").Result!;
			var warnings = new List<String>();
			var placed = ObjectContainer.Read(hold, Matrix4x4.Identity, null, warnings);

			Assert.Equal(4, placed.Count);

			var wall = placed.Single(p => p.Path == "objects/test/wall.cgf");
			Assert.Equal((PlacementSource.Brush, "Libs/Foundry/Records/TintPalettes/test|wall"), (wall.Source, wall.Palette));
			Assert.EndsWith("hold.socpak/hold.soc", wall.Container);
			Near(Turned, wall.Transform);

			var box = placed.Single(p => p.Path == "objects/test/box.cgf");
			Assert.Equal(PlacementSource.Entity, box.Source);
			Assert.Equal(new Vector3(0, 0, 6), box.Transform.Translation);

			// The room twice: moved +2 on X, and turned half about Z then moved -2
			var chairs = placed.Where(p => p.Path == "objects/test/chair.cgf").Select(p => p.Transform.Translation).OrderBy(t => t.X).ToList();
			Assert.Equal(2, chairs.Count);
			Assert.Equal(-2, chairs[0].X, 1e-4f); Assert.Equal(-1, chairs[0].Y, 1e-4f);
			Assert.Equal(new Vector3(2, 1, 0), chairs[1]);

			Assert.Contains(warnings, w => w.Contains("missing.socpak"));
		}
		finally
		{
			VfsOpen.Close(root);
		}
	}

	[Fact]
	public void ResolvesEntityGeometryAndHonoursOptions()
	{
		var root = P4kFolder.OpenFile(this.WriteArchive());
		try
		{
			var hold = (VfsFile)root.ResolveAsync("Data/ObjectContainers/test/hold.socpak").Result!;

			var resolved = ObjectContainer.Read(hold, new ObjectContainerOptions
			{
				EntityGeometry = e => e.EntityClass == "Door" ? ("objects/test/door.cga", "objects/test/door_red") : null,
			});
			var door = resolved.Single(p => p.Path == "objects/test/door.cga");
			Assert.Equal("objects/test/door_red", door.Material);
			Assert.Equal(new Vector3(0, 0, 5), door.Transform.Translation);

			var brushesOnly = ObjectContainer.Read(hold, new ObjectContainerOptions { IncludeEntities = false, IncludeChildren = false });
			Assert.Equal("objects/test/wall.cgf", Assert.Single(brushesOnly).Path);
		}
		finally
		{
			VfsOpen.Close(root);
		}
	}

	[Fact]
	public void StopsAtCyclesAndTheDepthLimit()
	{
		var root = P4kFolder.OpenFile(this.WriteArchive());
		try
		{
			var loop = (VfsFile)root.ResolveAsync("Data/ObjectContainers/test/loop.socpak").Result!;
			var warnings = new List<String>();

			var placed = ObjectContainer.Read(loop, Matrix4x4.Identity, null, warnings);
			Assert.Single(placed);
			Assert.Contains(warnings, w => w.Contains("contains itself"));

			var hold = (VfsFile)root.ResolveAsync("Data/ObjectContainers/test/hold.socpak").Result!;
			warnings.Clear();
			var shallow = ObjectContainer.Read(hold, Matrix4x4.Identity, new ObjectContainerOptions { MaxDepth = 0 }, warnings);
			Assert.DoesNotContain(shallow, p => p.Path.EndsWith("chair.cgf"));
			Assert.Contains(warnings, w => w.Contains("deeper than 0"));
		}
		finally
		{
			VfsOpen.Close(root);
		}
	}

	[Fact]
	public void PlacesVehicleContainersAtTheirNodes()
	{
		var root = P4kFolder.OpenFile(this.WriteArchive());
		try
		{
			var record = new XmlDocument();
			record.LoadXml("""
				<EntityClassDefinition.TEST_Ship>
				  <SVehicleObjectContainerParams fileName="ObjectContainers/test/room.socpak" boneName="helper_hold">
				    <Offset><Rotation x="0" y="0" z="0" /><Position x="0" y="-20" z="3" /></Offset>
				  </SVehicleObjectContainerParams>
				  <SVehicleObjectContainerParams fileName="ObjectContainers/test/room.socpak" boneName="no_such_node">
				    <Offset><Rotation x="0" y="0" z="90" /><Position x="5" y="0" z="0" /></Offset>
				  </SVehicleObjectContainerParams>
				</EntityClassDefinition.TEST_Ship>
				""");

			var containers = ObjectContainer.VehicleContainers(record.DocumentElement!);
			Assert.Equal(new VehicleObjectContainer("ObjectContainers/test/room.socpak", "helper_hold", new Vector3(0, -20, 3), Vector3.Zero), containers[0]);

			var ship = (VfsFile)root.ResolveAsync("Data/Objects/test/ship.cga").Result!;
			Assert.Equal(["body", "helper_hold"], ModelNodes.Read(ship.ReadAllBytes()).Select(n => n.Name));

			var placed = ObjectContainer.ReadVehicle(record.DocumentElement!, ship);
			Assert.Equal(2, placed.Count);
			// At the node: the chair (0,1,0 in the room) at 0,-19,3
			Assert.Equal(new Vector3(0, -19, 3), placed[0].Transform.Translation);
			// No node: the record's offset, turned 90° about Z
			Assert.Equal(4, placed[1].Transform.Translation.X, 1e-4f);
			Assert.Equal(0, placed[1].Transform.Translation.Y, 1e-4f);
		}
		finally
		{
			VfsOpen.Close(root);
		}
	}
}
