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
	public void LevelsOfDetailTakeTheirMaterialsFromTheBaseModel()
	{
		var path = Path.Combine(this._directory, "Lod.p4k");
		IvoBuilder.CubeArchive().Write(path);
		var root = P4kFolder.OpenFile(path);

		try
		{
			var lod = ModelLoader.Load((VfsFile)root.ResolveAsync("Data/Objects/test/cube_lod1.cgf").Result!);

			Assert.Equal("objects/test/cube", lod.Mesh.MaterialPath);
			Assert.EndsWith("cube.mtl", lod.MaterialFile);
			Assert.Equal("painted", lod.MaterialFor(lod.Mesh.Submeshes[0])!.Name);
			Assert.Empty(lod.Warnings);
		}
		finally
		{
			VfsOpen.Close(root);
		}
	}

	[Fact]
	public void ReadsASkeleton()
	{
		var skeleton = IvoSkeleton.Read(IvoBuilder.SkeletonFile(("root", -1, Vector3.Zero), ("muzzle", 0, new Vector3(0, 5, 0))))!;

		Assert.Equal(new[] { "root", "muzzle" }, skeleton.Bones.Select(b => b.Name));
		Assert.Equal(0, skeleton.Find("MUZZLE")!.Value.Parent);
		Assert.Equal(new Vector3(0, 5, 0), skeleton.Find("muzzle")!.Value.World.Translation);
		Assert.Null(skeleton.Find("missing"));
	}

	[Fact]
	public void PutsACharacterTogetherFromItsDefinition()
	{
		var path = Path.Combine(this._directory, "Character.p4k");
		IvoBuilder.CharacterArchive().Write(path);
		var root = P4kFolder.OpenFile(path);

		try
		{
			var model = ModelLoader.Load((VfsFile)root.ResolveAsync("Data/Objects/test/gun.cdf").Result!);

			// The skin (its material from the .cdf, though the skin names one that is not a file)
			// and the cube on the muzzle bone, 1 m along X: x from -1 to 2, y from -1 to 6
			Assert.Equal(2, model.PartCount);
			Assert.Equal(24, model.TriangleCount);
			Assert.Empty(model.Warnings);
			Assert.Equal(new Vector3(-1, -1, -1), model.VisibleMin, new Vector3Comparer(1e-3f));
			Assert.Equal(new Vector3(2, 6, 1), model.VisibleMax, new Vector3Comparer(1e-3f));
			Assert.All(model.Mesh.Submeshes, s => Assert.Equal("painted", model.MaterialFor(s)!.Name));

			// The skeleton alone shows the character it belongs to
			var fromSkeleton = ModelLoader.Load((VfsFile)root.ResolveAsync("Data/Objects/test/rig.chr").Result!);
			Assert.Equal(2, fromSkeleton.PartCount);
		}
		finally
		{
			VfsOpen.Close(root);
		}
	}

	private sealed class Vector3Comparer(Single tolerance) : IEqualityComparer<Vector3>
	{
		public Boolean Equals(Vector3 a, Vector3 b) => Vector3.Distance(a, b) <= tolerance;
		public Int32 GetHashCode(Vector3 v) => 0;
	}

	/// <summary>
	/// Liveries and paints from the real game database (UNP4K_LARGE_ARCHIVE: a Data.p4k)
	/// </summary>
	[Fact]
	public void FindsLiveriesAndPaintsInTheGame()
	{
		var path = Environment.GetEnvironmentVariable("UNP4K_LARGE_ARCHIVE");
		if (path == null || !File.Exists(path)) Assert.Skip("Set UNP4K_LARGE_ARCHIVE to a Data.p4k to run");

		var root = P4kFolder.OpenFile(path);

		try
		{
			var arrow = (VfsFile)root.ResolveAsync("Data/Objects/Spaceships/Ships/ANVL/Arrow/ANVL_Arrow.cga").Result!;
			var liveries = ModelLoader.FindVariants(arrow);
			Assert.StartsWith("Default · anvl_arrow_default", liveries[0].Name);
			Assert.Contains(liveries, v => v.Name == "anvl_arrow_fleet_black" && v.Palette != null);
			Assert.Contains(liveries, v => v.Material?.EndsWith("anvl_arrow_beige_grey_red_headhunters.mtl", StringComparison.OrdinalIgnoreCase) == true);

			var cdf = (VfsFile)root.ResolveAsync("Data/Objects/fps_weapons/weapons_v7/apar/HMG/vendetta/apar_hmg_ballistic_01.cdf").Result!;
			var gun = ModelLoader.Load(cdf);
			Assert.Equal(3, gun.PartCount); // the gun and two bullets on their bones

			var collector = ModelLoader.FindVariants(cdf).Single(v => v.Material?.Contains("collector", StringComparison.OrdinalIgnoreCase) == true);
			Assert.Equal(new[] { "body", "parts" }, collector.MaterialAttachments);
			var painted = ModelLoader.Load(cdf, variant: collector);
			Assert.EndsWith("apar_weapon_ice_blue_black.xml", painted.Palette!.RecordPath);
			Assert.Same(collector, painted.Variant);

			// The collector material replaces the gun's own: its materials differ from the default's
			Assert.NotEqual(gun.Materials.Select(m => m?.TexturePath), painted.Materials.Select(m => m?.TexturePath));
		}
		finally
		{
			VfsOpen.Close(root);
		}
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
