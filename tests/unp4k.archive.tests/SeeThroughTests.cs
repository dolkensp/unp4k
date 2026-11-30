using unp4k.archive.Models;
using unp4k.archive.Vfs;

namespace unp4k.archive.tests;

/// <summary>
/// Materials that are see-through by their opacity, and holograms (UIMesh), are drawn and exported
/// blended rather than solid
/// </summary>
public sealed class SeeThroughTests : IDisposable
{
	private readonly String _directory = Directory.CreateTempSubdirectory("unp4k-holo-").FullName;

	public void Dispose() => Directory.Delete(this._directory, recursive: true);

	[Fact]
	public void KnowsWhatIsSeeThrough()
	{
		Assert.True(new ModelMaterial { Shader = "Illum", Opacity = 0.15f }.IsTranslucent);
		Assert.False(new ModelMaterial { Shader = "Illum" }.IsTranslucent);

		// Glass, decals and holograms blend their own way
		Assert.False(new ModelMaterial { Shader = "GlassPBR", Opacity = 0.5f }.IsTranslucent);
		Assert.False(new ModelMaterial { Shader = "MeshDecal", Opacity = 0.5f }.IsTranslucent);

		var hologram = new ModelMaterial { Shader = "UIMesh", Opacity = 0.1f };
		Assert.True(hologram.IsHologram);
		Assert.False(hologram.IsTranslucent);
	}

	/// <summary>
	/// The Javelin's holo globe: its .mtl gives its shell an opacity of 0.1 and the UIMesh shader,
	/// and the glTF export blends it and makes it glow (UNP4K_LARGE_ARCHIVE: a Data.p4k)
	/// </summary>
	[Fact]
	public void ExportsAHologramSeeThroughAndGlowing()
	{
		if (GameData.Archive is not { } archive) { Assert.Skip("Set UNP4K_LARGE_ARCHIVE to a Data.p4k to run"); return; }

		var root = P4kFolder.OpenFile(archive);
		try
		{
			var file = (VfsFile)root.ResolveAsync("Data/Objects/UI/Holo/HoloVolume/hologlobe_3m.cgf").Result!;
			var loaded = ModelLoader.Load(file, maxTextureSize: 0, usePalette: false);
			var shell = loaded.Materials.First(m => m?.Name == "holo_sphere_outerglow")!;
			Assert.Equal((0.1f, true), (shell.Opacity, shell.IsHologram));
			Assert.Equal(0.03f, shell.Glow, 1e-4f);

			var glb = Path.Combine(this._directory, "globe.glb");
			ModelExport.WriteGltf(file, glb, textureSize: 16);
			var data = File.ReadAllBytes(glb);
			var json = System.Text.Json.JsonDocument.Parse(data.AsMemory(20, System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(12)))).RootElement;

			var exported = json.GetProperty("materials").EnumerateArray().First(m => m.GetProperty("name").GetString() == "holo_sphere_outerglow");
			Assert.Equal("BLEND", exported.GetProperty("alphaMode").GetString());
			Assert.True(exported.GetProperty("pbrMetallicRoughness").GetProperty("baseColorFactor")[3].GetSingle() < 0.2f);
			Assert.True(exported.TryGetProperty("emissiveFactor", out _));
		}
		finally
		{
			VfsOpen.Close(root);
		}
	}
}
