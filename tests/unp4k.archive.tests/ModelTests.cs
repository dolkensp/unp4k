using System.Numerics;
using unp4k.archive.Content;
using unp4k.archive.Models;
using unp4k.archive.Vfs;

namespace unp4k.archive.tests;

public sealed class ModelTests : IDisposable
{
	private readonly String _directory = Directory.CreateTempSubdirectory("unp4k-models-").FullName;

	public void Dispose() => Directory.Delete(this._directory, recursive: true);

	[Fact]
	public void ReadsIvoGeometry()
	{
		var (positions, uvs, indices) = IvoBuilder.Cube(2);
		var model = IvoModel.Read(IvoBuilder.ModelFile("objects/test/cube"), IvoBuilder.MeshFile(positions, uvs, indices, materialIndex: 5, node: 9));

		Assert.Equal("objects/test/cube", model.MaterialPath);
		Assert.Equal(24, model.Positions.Length);
		Assert.Equal(indices.Select(i => (Int32)i), model.Indices);
		Assert.Equal(new IvoSubmesh(5, 0, 36, 0, 24, Node: 9), Assert.Single(model.Submeshes));
		Assert.Equal(new Vector3(-1), model.BoundsMin);
		Assert.Equal(new Vector3(1), model.BoundsMax);

		// Positions are snorm16 within the bounds, so accurate to about 1/32767 of the extent
		for (var i = 0; i < positions.Length; i++) Assert.True(Vector3.Distance(positions[i], model.Positions[i]) < 1e-3f);
		Assert.Equal(uvs, model.Uvs);
	}

	[Fact]
	public void PlacesSubmeshesWithTheirNodeMatrix()
	{
		var (positions, uvs, indices) = IvoBuilder.Cube(2);
		var offset = new Vector3(10, -4, 2);
		var model = IvoModel.Read(IvoBuilder.ModelFile("objects/test/cube", Vector3.Zero, offset), IvoBuilder.MeshFile(positions, uvs, indices, materialIndex: 0, node: 1));

		for (var i = 0; i < positions.Length; i++) Assert.True(Vector3.Distance(positions[i] + offset, model.Positions[i]) < 1e-3f);
	}

	[Theory]
	[InlineData(40, 0)]
	[InlineData(0, -25)]
	[InlineData(-30, 15)]
	public void PanningMovesTheModelWithThePointer(Single dx, Single dy)
	{
		var (positions, uvs, indices) = IvoBuilder.Cube(2);
		var mesh = IvoModel.Read(IvoBuilder.ModelFile("objects/test/cube"), IvoBuilder.MeshFile(positions, uvs, indices, materialIndex: 0));
		var model = new LoadedModel { Mesh = mesh, Materials = Array.Empty<ModelMaterial?>(), Warnings = Array.Empty<String>(), VisibleMin = mesh.BoundsMin, VisibleMax = mesh.BoundsMax };
		const Int32 width = 400, height = 300;

		Vector2 Centre(ModelCamera camera)
		{
			var clip = Vector4.Transform(Vector3.Zero, camera.ViewFor(model, width / (Single)height).ViewProjection);
			return new Vector2((clip.X / clip.W * 0.5f + 0.5f) * width, (0.5f - clip.Y / clip.W * 0.5f) * height);
		}

		var camera = new ModelCamera();
		var before = Centre(camera);
		camera.Pan(dx, dy, height);
		var after = Centre(camera);

		Assert.Equal(dx, after.X - before.X, 0.5f);
		Assert.Equal(dy, after.Y - before.Y, 0.5f);
	}

	[Fact]
	public void LoadsMaterialsAndRendersTheTexture()
	{
		var path = Path.Combine(this._directory, "Data.p4k");
		IvoBuilder.CubeArchive().Write(path);
		var root = P4kFolder.OpenFile(path);

		try
		{
			var file = (VfsFile)root.ResolveAsync("Data/Objects/test/cube.cgf").Result!;
			Assert.Equal(ContentKind.Model, ContentInspector.Detect(file));

			var model = ModelLoader.Load(file);
			Assert.Empty(model.Warnings);
			Assert.Equal(2, model.Materials.Count);
			Assert.True(model.Materials[0]!.Hidden);

			var painted = model.MaterialFor(model.Mesh.Submeshes[0])!;
			Assert.Equal("painted", painted.Name);
			Assert.Equal(64, painted.TextureWidth);

			// The cube fills the middle of the frame, shaded red (the texture's top mip is red)
			const Int32 size = 200;
			var pixels = new UInt32[size * size];
			ModelRenderer.Render(model, new ModelCamera(), size, size, pixels);

			var middle = pixels[size / 2 * size + size / 2];
			Byte r = (Byte)middle, g = (Byte)(middle >> 8), b = (Byte)(middle >> 16);
			Assert.True(r > 60 && g < 20 && b < 20, $"expected red, got {r},{g},{b}");
		}
		finally
		{
			VfsOpen.Close(root);
		}
	}
}
