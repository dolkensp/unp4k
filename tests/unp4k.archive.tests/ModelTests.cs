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
	public void ExportsGltfAndRelatedFiles()
	{
		var path = Path.Combine(this._directory, "Export.p4k");
		IvoBuilder.CharacterArchive().Write(path);
		var root = P4kFolder.OpenFile(path);

		try
		{
			var gun = (VfsFile)root.ResolveAsync("Data/Objects/test/gun.cdf").Result!;

			// .glb: one file with the texture inside, Z-up turned to glTF's Y-up
			var glb = Path.Combine(this._directory, "gun.glb");
			var result = ModelExport.WriteGltf(gun, glb);
			Assert.Equal(1, result.Textures);

			var bytes = File.ReadAllBytes(glb);
			Assert.Equal(0x46546C67u, BitConverter.ToUInt32(bytes, 0));
			var json = System.Text.Json.JsonDocument.Parse(bytes.AsMemory(20, BitConverter.ToInt32(bytes, 12)));
			var doc = json.RootElement;

			// (each part brings its materials: the skin's and the bone attachment's)
			var material = doc.GetProperty("materials").EnumerateArray().First(m => m.GetProperty("name").GetString() == "painted");
			Assert.True(material.GetProperty("pbrMetallicRoughness").TryGetProperty("baseColorTexture", out _));
			Assert.Equal("image/png", doc.GetProperty("images")[0].GetProperty("mimeType").GetString());

			// The cube on the muzzle bone sits at y 4..6 in the game: z -6..-4 in glTF
			var positions = doc.GetProperty("meshes")[0].GetProperty("primitives").EnumerateArray()
				.Select(p => doc.GetProperty("accessors")[p.GetProperty("attributes").GetProperty("POSITION").GetInt32()]).ToList();
			Assert.Equal(-6, positions.Min(a => a.GetProperty("min")[2].GetSingle()), 3);
			Assert.Equal(1, positions.Max(a => a.GetProperty("max")[1].GetSingle()), 3);

			// .gltf: the buffer and textures beside it
			var gltf = Path.Combine(this._directory, "unreal", "gun.gltf");
			Directory.CreateDirectory(Path.GetDirectoryName(gltf)!);
			Assert.Equal(3, ModelExport.WriteGltf(gun, gltf).Files);
			Assert.True(File.Exists(Path.Combine(this._directory, "unreal", "gun.bin")));
			Assert.Single(Directory.GetFiles(Path.Combine(this._directory, "unreal", "gun_textures"), "*.png"));

			// Related files of a model: its geometry, level of detail, material and texture
			var cube = (VfsFile)root.ResolveAsync("Data/Objects/test/cube.cgf").Result!;
			var related = ModelExport.RelatedFiles(cube).Select(f => f.RelativePath).ToList();
			Assert.Equal(new[] { "Data/Objects/test/cube.cgf", "Data/Objects/test/cube.cgfm", "Data/Objects/test/cube_lod1.cgf", "Data/Objects/test/cube_lod1.cgfm", "Data/Objects/test/cube.mtl", "Data/Objects/test/textures/red_diff.dds" }.Order(), related.Order());

			// ...and of a character: its skeleton and attachments too
			Assert.Contains("Data/Objects/test/rig.chr", ModelExport.RelatedFiles(gun).Select(f => f.RelativePath));

			using var zip = new MemoryStream();
			ModelExport.WriteZip(ModelExport.RelatedFiles(cube), zip);
			zip.Position = 0;
			using var archive = new System.IO.Compression.ZipArchive(zip);
			Assert.Contains(archive.Entries, e => e.FullName == "Data/Objects/test/cube.mtl");
		}
		finally
		{
			VfsOpen.Close(root);
		}
	}

	/// <summary>
	/// Big models export on a small stack (the app exports on thread-pool threads): 80,000 triangles
	/// overflowed the stack when each triangle took stack space
	/// </summary>
	[Fact]
	public void ExportsALargeModelOnASmallStack()
	{
		var (positions, uvs, indices) = IvoBuilder.Grid(200);
		var path = Path.Combine(this._directory, "Grid.p4k");
		new P4kBuilder()
			.Add("Data/Objects/test/grid.cgf", IvoBuilder.ModelFile("objects/test/none"))
			.Add("Data/Objects/test/grid.cgfm", IvoBuilder.MeshFile(positions, uvs, indices, materialIndex: 0))
			.Write(path);
		var root = P4kFolder.OpenFile(path);

		try
		{
			var grid = (VfsFile)root.ResolveAsync("Data/Objects/test/grid.cgf").Result!;
			Exception? failure = null;
			var thread = new Thread(() =>
			{
				try { ModelExport.WriteGltf(grid, Path.Combine(this._directory, "grid.glb")); }
				catch (Exception ex) { failure = ex; }
			}, maxStackSize: 256 * 1024);

			thread.Start();
			thread.Join();

			Assert.Null(failure);
			Assert.True(new FileInfo(Path.Combine(this._directory, "grid.glb")).Length > 80_000 * 3 * 4);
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
	public void ReadsAnAnimationClip()
	{
		var clip = IvoAnimation.ReadCaf(IvoBuilder.AnimationFile())!;

		Assert.Equal(30, clip.FramesPerSecond);
		Assert.Equal(10, clip.EndFrame);
		Assert.Equal(10 / 30f, clip.Duration, 5);
		Assert.Equal(2, clip.Tracks.Count);

		var arm = clip.Find(IvoAnimation.BoneHash("arm"))!;
		Assert.Equal(new Single[] { 0, 10 }, arm.RotationTimes);
		Assert.Equal(new Single[] { 0, 10 }, arm.PositionTimes);
		Assert.True(Quaternion.Dot(Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2), arm.RotationAt(10)!.Value) > 0.9999f);
		Assert.True(Quaternion.Dot(Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 4), arm.RotationAt(5)!.Value) > 0.9999f);
		Assert.Equal(5f, arm.PositionAt(0)!.Value.Y, 4);
		Assert.Equal(6f, arm.PositionAt(5)!.Value.Y, 3);
		Assert.Equal(7f, arm.PositionAt(99)!.Value.Y, 4);
		Assert.Equal(0f, arm.PositionAt(5)!.Value.X);

		var root = clip.Find(IvoAnimation.BoneHash("root"))!;
		Assert.Equal(Quaternion.Identity, root.RotationAt(3));
		Assert.Null(root.PositionAt(3));
	}

	[Fact]
	public void PosesASkeletonWithAClip()
	{
		var skeleton = IvoSkeleton.Read(IvoBuilder.SkeletonFile(("root", -1, Vector3.Zero), ("arm", 0, new Vector3(0, 5, 0)), ("hand", 1, new Vector3(1, 5, 0))))!;
		var clip = IvoAnimation.ReadCaf(IvoBuilder.AnimationFile())!;

		// At frame 10 the arm is at y = 7 and turned 90° about Z, so the hand (1 m along the arm's X) is at (0, 8, 0)
		var pose = clip.Pose(skeleton, 10);
		Assert.True(Vector3.Distance(new Vector3(0, 7, 0), pose[1].Translation) < 1e-3f);
		Assert.True(Vector3.Distance(new Vector3(0, 8, 0), pose[2].Translation) < 1e-3f);

		// At frame 0 everything is in the bind pose
		pose = clip.Pose(skeleton, 0);
		Assert.True(Vector3.Distance(new Vector3(1, 5, 0), pose[2].Translation) < 1e-3f);
	}

	[Fact]
	public void DrawsASkeletonAsBonesThatFollowAPose()
	{
		var skeleton = IvoSkeleton.Read(IvoBuilder.SkeletonFile(("root", -1, Vector3.Zero), ("arm", 0, new Vector3(0, 5, 0)), ("hand", 1, new Vector3(1, 5, 0))))!;
		var clip = IvoAnimation.ReadCaf(IvoBuilder.AnimationFile())!;
		var model = ModelLoader.SkeletonModel(skeleton, "rig.chr");

		// Two bones drawn (root→arm, arm→hand), each riding on its parent
		Assert.Equal(2, model.Rig!.Parts.Count);
		Assert.Equal(new[] { 0, 1 }, model.Rig.Parts.Select(p => p.Bone));
		Assert.Equal(12, model.Mesh.Positions.Length);

		// In the bind pose nothing moves; at frame 10 the hand bone's tip is at (0, 8, 0)
		Assert.Equal(model.Mesh.Positions, model.Rig.Apply(clip.Pose(skeleton, 0)), new Vector3Comparer(1e-3f));
		var posed = model.Rig.Apply(clip.Pose(skeleton, 10));
		Assert.True(Vector3.Distance(new Vector3(0, 8, 0), posed[11]) < 1e-3f);

		// A posed copy shares everything but the vertices
		var frame = model.WithPositions(posed);
		Assert.Same(model.Materials, frame.Materials);
		Assert.Same(model.Mesh.Indices, frame.Mesh.Indices);
		Assert.Equal(model.Source, frame.Source);
	}

	[Fact]
	public void PosesBonesListedBeforeTheirParents()
	{
		// A model's node table can list a child before its parent (the Gladius's ladder does):
		// the pose still composes each bone on its parent's
		var skeleton = IvoSkeleton.Read(IvoBuilder.SkeletonFile(("hand", 1, new Vector3(1, 5, 0)), ("arm", 2, new Vector3(0, 5, 0)), ("root", -1, Vector3.Zero)))!;
		var clip = IvoAnimation.ReadCaf(IvoBuilder.AnimationFile())!;

		var pose = clip.Pose(skeleton, 10);
		Assert.True(Vector3.Distance(new Vector3(0, 7, 0), pose[1].Translation) < 1e-3f);
		Assert.True(Vector3.Distance(new Vector3(0, 8, 0), pose[0].Translation) < 1e-3f);

		// At frame 0, the bind pose
		Assert.True(Vector3.Distance(new Vector3(1, 5, 0), clip.Pose(skeleton, 0)[0].Translation) < 1e-3f);
	}

	[Fact]
	public void AModelsNodesActAsASkeleton()
	{
		var nodes = IvoModel.ReadNodes(SocBuilder.NodeModel(("ship", Vector3.Zero), ("canopy", new Vector3(0, 2, 1))));
		var skeleton = IvoSkeleton.FromNodes(nodes)!;

		// Animation tracks find a node by the CRC-32 of its name, as they find a bone
		Assert.Equal(2, skeleton.Bones.Count);
		Assert.Equal(IvoAnimation.BoneHash("canopy"), skeleton.Bones[1].Id);
		Assert.Equal(new Vector3(0, 2, 1), skeleton.Bones[1].World.Translation);
	}

	[Fact]
	public void ARigMovesItsVerticesWhereTheyAreFitted()
	{
		// A skeleton drawn as bones, fitted 10 m along X inside a larger mesh (3 vertices before it)
		var skeleton = IvoSkeleton.Read(IvoBuilder.SkeletonFile(("root", -1, Vector3.Zero), ("arm", 0, new Vector3(0, 5, 0)), ("hand", 1, new Vector3(1, 5, 0))))!;
		var rig = ModelLoader.SkeletonModel(skeleton, "rig.chr").Rig!;
		var world = Matrix4x4.CreateTranslation(10, 0, 0);
		var bind = new Vector3[3].Concat(rig.BindPositions.Select(p => Vector3.Transform(p, world))).ToArray();
		var result = (Vector3[])bind.Clone();

		// Every bone 2 m up: the fitted vertices move 2 m up, the others stay
		var pose = skeleton.Bones.Select(b => b.World * Matrix4x4.CreateTranslation(0, 0, 2)).ToArray();
		rig.ApplyInto(pose, bind, result, 3, world);

		Assert.Equal(bind.Take(3), result.Take(3));
		for (var v = 3; v < bind.Length; v++) Assert.Equal(bind[v] + new Vector3(0, 0, 2), result[v], new Vector3Comparer(1e-3f));
	}

	[Fact]
	public void ACharactersAttachmentsFollowTheirBones()
	{
		var path = Path.Combine(this._directory, "Rig.p4k");
		IvoBuilder.CharacterArchive().Write(path);
		var root = P4kFolder.OpenFile(path);

		try
		{
			var model = ModelLoader.Load((VfsFile)root.ResolveAsync("Data/Objects/test/gun.cdf").Result!);
			var rig = model.Rig!;
			Assert.Equal(2, rig.Parts.Count);

			// Move every bone 3 m up: the attachment on the muzzle goes with it, the unskinned skin stays
			var pose = rig.Skeleton.Bones.Select(b => b.World * Matrix4x4.CreateTranslation(0, 0, 3)).ToArray();
			var moved = rig.Apply(pose);
			var attachment = rig.Parts.Single(p => p.Bone >= 0);
			var skin = rig.Parts.Single(p => p.Bone < 0);

			for (var v = attachment.VertexStart; v < attachment.VertexStart + attachment.VertexCount; v++) Assert.Equal(model.Mesh.Positions[v] + new Vector3(0, 0, 3), moved[v], new Vector3Comparer(1e-3f));
			for (var v = skin.VertexStart; v < skin.VertexStart + skin.VertexCount; v++) Assert.Equal(model.Mesh.Positions[v], moved[v]);
		}
		finally
		{
			VfsOpen.Close(root);
		}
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
