using System.Numerics;
using System.Xml;
using unp4k.archive.Models;
using unp4k.archive.Vfs;

namespace unp4k.archive.tests;

/// <summary>
/// Interior lights: read from object containers (entities and their lighting layers) over their
/// class's defaults, and how the preview lights a surface with them
/// </summary>
public sealed class LightTests : IDisposable
{
	private readonly String _directory = Directory.CreateTempSubdirectory("unp4k-lights-").FullName;

	public void Dispose() => Directory.Delete(this._directory, recursive: true);

	/// <summary>
	/// The Light class's defaults, as its record (libs/foundry/records/entities/lights/light.xml) has them
	/// </summary>
	private static XmlElement ClassDefaults()
	{
		var document = new XmlDocument();
		document.LoadXml("""
			<LightComponentParams active="1" lightType="Omni" useTemperature="0">
			  <sizeParams lightRadius="10" bulbRadius="0.05" planeWidth="1" planeHeight="1" />
			  <defaultState intensity="1" temperature="6600"><color r="1" g="1" b="1" /></defaultState>
			  <auxiliaryState intensity="1" temperature="6600"><color r="1" g="1" b="1" /></auxiliaryState>
			  <projectorParams FOV="90" />
			  <shadowParams shadowCasting="0" />
			</LightComponentParams>
			""");
		return document.DocumentElement!;
	}

	/// <summary>
	/// A light switched on by its light group (stored inactive) that sets only some of its settings:
	/// the rest come from its class
	/// </summary>
	[Fact]
	public void ReadsALightOverItsClassDefaults()
	{
		var document = new XmlDocument();
		document.LoadXml("""
			<EntityComponentLight __type="LightComponentParams" active="0" lightType="Projector">
			  <sizeParams lightRadius="1.7" />
			  <defaultState intensity="0.35" temperature="2200"><color r="0.1" g="0.4" b="0.6" /></defaultState>
			  <projectorParams FOV="50" />
			  <shadowParams shadowCasting="1" />
			</EntityComponentLight>
			""");

		var light = ObjectContainer.ReadLight(document.DocumentElement!, ClassDefaults());

		Assert.Equal(SocLightKind.Projector, light.Kind);
		Assert.Equal((1.7f, 50f, 1f, 0.05f, true), (light.Radius, light.Fov, light.Width, light.BulbRadius, light.CastsShadows));
		Assert.Equal(0.35f, light.Default.Intensity, 1e-5f);
		// The class does not use colour temperature, so the colour is as authored
		Assert.Equal(new Vector3(0.1f, 0.4f, 0.6f), light.Default.Color);
		// A state the light leaves out entirely comes from the class
		Assert.Equal(1, light.States.Single(s => s.Name == "auxiliaryState").Intensity);
	}

	/// <summary>
	/// With colour temperature on, the authored colour is tinted by the black body's colour
	/// </summary>
	[Fact]
	public void TintsByColourTemperature()
	{
		var document = new XmlDocument();
		document.LoadXml("""
			<EntityComponentLight lightType="Omni" useTemperature="1">
			  <defaultState intensity="1" temperature="2500"><color r="1" g="1" b="1" /></defaultState>
			</EntityComponentLight>
			""");

		var warm = ObjectContainer.ReadLight(document.DocumentElement!).Default;
		Assert.Equal(2500, warm.Temperature);
		Assert.Equal(1, warm.Color.X, 1e-3f);
		Assert.True(warm.Color.Y < 0.4f && warm.Color.Z < warm.Color.Y, $"{warm.Color}");

		// Daylight is nearly white; very hot is blue
		var daylight = ObjectContainer.Kelvin(6600);
		Assert.True(daylight.X > 0.95f && daylight.Y > 0.9f && daylight.Z > 0.9f, $"{daylight}");
		var hot = ObjectContainer.Kelvin(20000);
		Assert.True(hot.Z > hot.X, $"{hot}");
	}

	/// <summary>
	/// Lights come from a container's own scene and from its visible lighting layers (not the
	/// emergency one), with their entity's transform, even when layer geometry is not read
	/// </summary>
	[Fact]
	public void CollectsLightsFromScenesAndLightingLayers()
	{
		var main = new SocBuilder
		{
			Entities = """
				<Entities>
				  <Entity Name="ceiling" EntityClass="Light" EntityClassGUID="4d9b25df-2a9b-4d6f-aaf0-d421bc8b7e60" Pos="1,2,3" Rotate="0.70710677,0,0.70710677,0">
				    <PropertiesDataCore><EntityComponentLight lightType="Projector"><projectorParams FOV="120" /></EntityComponentLight></PropertiesDataCore>
				  </Entity>
				  <Entity Name="box" EntityClass="GeomEntity" Pos="0,0,6" />
				</Entities>
				""",
		};
		var lighting = new SocBuilder { Entities = """<Entities><Entity Name="lamp" EntityClass="Light" Pos="0,0,1"><PropertiesDataCore><EntityComponentLight lightType="SoftOmni" /></PropertiesDataCore></Entity></Entities>""" };
		var emergency = new SocBuilder { Entities = """<Entities><Entity Name="alarm" EntityClass="Light" Pos="0,0,2"><PropertiesDataCore><EntityComponentLight lightType="Omni" /></PropertiesDataCore></Entity></Entities>""" };

		var manifest = """
			<ObjectContainer name="cabin">
			 <ChildObjectContainers>
			  <Child external="0" name="cabin/cabin_DEFAULT" visible="1" />
			  <Child external="0" name="cabin/cabin_EMERGENCY" visible="0" />
			 </ChildObjectContainers>
			</ObjectContainer>
			""";

		var path = Path.Combine(this._directory, "Lights.p4k");
		new P4kBuilder()
			.Add("Data/ObjectContainers/test/cabin.socpak", SocBuilder.Socpak("cabin", main.ToArray(), manifest,
				("cabin/cabin_default.soc", lighting.ToArray()), ("cabin/cabin_emergency.soc", emergency.ToArray())))
			.Write(path);

		var root = P4kFolder.OpenFile(path);
		try
		{
			var cabin = (VfsFile)root.ResolveAsync("Data/ObjectContainers/test/cabin.socpak").Result!;
			var lights = new List<PlacedLight>();
			var moved = Matrix4x4.CreateTranslation(10, 0, 0);
			ObjectContainer.Read(cabin, moved, new ObjectContainerOptions { LightDefaults = _ => ClassDefaults() }, null, lights);

			Assert.Equal(["ceiling", "lamp"], lights.Select(l => l.Name).OrderBy(n => n));

			var ceiling = lights.Single(l => l.Name == "ceiling");
			Assert.Equal(new Vector3(11, 2, 3), ceiling.Position);
			// Turned a quarter about Y (w,x,y,z): it shines along its +X, which now points down
			Assert.Equal(-1, ceiling.Direction.Z, 1e-4f);
			Assert.Equal((SocLightKind.Projector, 120f, 10f), (ceiling.Light.Kind, ceiling.Light.Fov, ceiling.Light.Radius));

			var lamp = lights.Single(l => l.Name == "lamp");
			Assert.Equal(SocLightKind.SoftOmni, lamp.Light.Kind);
			Assert.Equal(new Vector3(10, 0, 1), lamp.Position);

			var none = new List<PlacedLight>();
			ObjectContainer.Read(cabin, Matrix4x4.Identity, new ObjectContainerOptions { IncludeLights = false }, null, none);
			Assert.Empty(none);
		}
		finally
		{
			VfsOpen.Close(root);
		}
	}

	/// <summary>
	/// A real ship's interior lights: the Aurora's cabin light hangs from the ceiling shining down,
	/// and the glTF export has every light, and the interior's geometry beside its loadout
	/// (UNP4K_LARGE_ARCHIVE: a Data.p4k)
	/// </summary>
	[Fact]
	public void ExportsAShipsInteriorLights()
	{
		if (GameData.Archive is not { } archive) { Assert.Skip("Set UNP4K_LARGE_ARCHIVE to a Data.p4k to run"); return; }

		var root = P4kFolder.OpenFile(archive);
		try
		{
			var file = (VfsFile)root.ResolveAsync("Data/Objects/Spaceships/Ships/RSI/Aurora/Exterior/RSI_Aurora.cga").Result!;
			var loaded = ModelLoader.Load(file, maxTextureSize: 0, usePalette: false, includeInteriors: true);
			Assert.True(loaded.Lights.Count > 10, $"{loaded.Lights.Count} lights");

			var cabin = loaded.Lights.Single(l => l.Name == "Light-024");
			Assert.Equal(SocLightKind.Projector, cabin.Light.Kind);
			Assert.Equal(-1, cabin.Direction.Z, 1e-3f);

			var glb = Path.Combine(this._directory, "aurora.glb");
			var result = ModelExport.WriteGltf(file, glb, textureSize: 16, includeInteriors: true, includeLoadout: true);
			Assert.Equal(loaded.Lights.Count, result.Lights);

			var data = File.ReadAllBytes(glb);
			var json = System.Text.Json.JsonDocument.Parse(data.AsMemory(20, System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(12)))).RootElement;

			// With a loadout, the interior (after the fitted items) is still exported, as its own mesh
			Assert.Contains("Interior", json.GetProperty("nodes").EnumerateArray().Select(n => n.GetProperty("name").GetString()));
			Assert.Contains("KHR_lights_punctual", json.GetProperty("extensionsUsed").EnumerateArray().Select(e => e.GetString()));
			Assert.Equal(loaded.Lights.Count, json.GetProperty("extensions").GetProperty("KHR_lights_punctual").GetProperty("lights").GetArrayLength());

			// Left out on request
			Assert.Equal(0, ModelExport.WriteGltf(file, Path.Combine(this._directory, "dark.glb"), textureSize: 16, includeInteriors: true, includeLights: false).Lights);
		}
		finally
		{
			VfsOpen.Close(root);
		}
	}

	/// <summary>
	/// The preview lights a surface only from the side facing the viewer, within a light's reach and
	/// a spot's cone
	/// </summary>
	[Fact]
	public void LightsSurfacesFacingTheViewerWithinReach()
	{
		var down = new PreviewLight(new Vector3(0, 0, 2), -Vector3.UnitZ, Vector3.One, 3, MathF.Cos(0.5f), MathF.Cos(0.4f), Ambient: false);
		ReadOnlySpan<PreviewLight> lights = [down];

		// A floor below it, seen from above: lit
		var floor = PreviewLighting.At(lights, Vector3.Zero, Vector3.UnitZ);
		Assert.True(floor.X > 0.5f, $"{floor}");

		// The same floor seen from below (its normal turned away from the light): not lit
		Assert.Equal(Vector3.Zero, PreviewLighting.At(lights, Vector3.Zero, -Vector3.UnitZ));

		// Outside the cone, and beyond its reach: not lit
		Assert.Equal(Vector3.Zero, PreviewLighting.At(lights, new Vector3(2, 0, 0), Vector3.UnitZ));
		Assert.Equal(Vector3.Zero, PreviewLighting.At(lights, new Vector3(0, 0, -2), Vector3.UnitZ));

		// Nearer is brighter
		Assert.True(PreviewLighting.At(lights, new Vector3(0, 0, 1), Vector3.UnitZ).X > floor.X);
	}

	/// <summary>
	/// Of many lights, those nearest the viewer are drawn
	/// </summary>
	[Fact]
	public void DrawsTheLightsNearestTheViewer()
	{
		var lights = Enumerable.Range(0, PreviewLighting.MaxLights + 20)
			.Select(i => new PreviewLight(new Vector3(i * 10, 0, 0), Vector3.UnitX, Vector3.One, 2, -1, -1, false)).ToArray();

		var nearest = PreviewLighting.Nearest(lights, new Vector3(-5, 0, 0));
		Assert.Equal(PreviewLighting.MaxLights, nearest.Length);
		Assert.Equal(0, nearest.Min(l => l.Position.X));
		Assert.Equal((PreviewLighting.MaxLights - 1) * 10, nearest.Max(l => l.Position.X));
	}
}
