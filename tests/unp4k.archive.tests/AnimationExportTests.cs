using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;
using unp4k.archive.Models;
using unp4k.archive.Vfs;

namespace unp4k.archive.tests;

/// <summary>
/// glTF exports with animations: the rig, skinned and posed from the exported keys, puts every vertex
/// where the animator does (UNP4K_LARGE_ARCHIVE: a Data.p4k)
/// </summary>
public sealed class AnimationExportTests : IDisposable
{
	private readonly String _directory = Path.Combine(Path.GetTempPath(), "unp4k-anim-" + Guid.NewGuid().ToString("N"));

	public AnimationExportTests() => Directory.CreateDirectory(this._directory);

	public void Dispose()
	{
		try { Directory.Delete(this._directory, recursive: true); } catch (IOException) { }
	}

	[Theory]
	[InlineData("Data/Objects/Spaceships/Ships/AEGS/Eclipse/AEGS_Eclipse.cga", "Landing Gear · Deploy", ExportRig.Nested)]
	[InlineData("Data/Objects/Spaceships/Ships/AEGS/Eclipse/AEGS_Eclipse.cga", "Landing Gear · Deploy", ExportRig.Skinned)]
	[InlineData("Data/Objects/Spaceships/Ships/AEGS/Avenger/AEGS_Avenger.cga", "Canopy · Open", ExportRig.Nested)]
	public void TheRigMovesEveryVertexAsTheAnimatorDoes(String modelPath, String animationName, ExportRig rig)
	{
		var path = Environment.GetEnvironmentVariable("UNP4K_LARGE_ARCHIVE");
		if (path == null || !File.Exists(path)) Assert.Skip("Set UNP4K_LARGE_ARCHIVE to a Data.p4k to run");

		var root = P4kFolder.OpenFile(path);
		try
		{
			var file = (VfsFile)root.ResolveAsync(modelPath).Result!;
			var glb = Path.Combine(this._directory, Path.GetFileNameWithoutExtension(modelPath) + ".glb");
			var result = ModelExport.WriteGltf(file, glb, textureSize: 16, includeLoadout: true, includeAnimations: true, rig: rig);
			Assert.True(result.Animations > 3, $"{result.Animations} animations");

			// The same model and animator the export used
			var loaded = ModelLoader.Load(file, maxTextureSize: 0, usePalette: false, includeLoadout: true);
			var animator = ModelLoader.FindShipAnimations(loaded, file)!;
			var animation = ExportAnimation.All(animator).First(a => a.Name == animationName);

			var gltf = Gltf.Read(glb);
			var index = gltf.AnimationIndex(animationName);

			// Nested: fitted items are their own meshes, each under the joint that carries it
			Assert.Equal(rig == ExportRig.Nested, gltf.UnskinnedMeshNodes() > 10);
			Assert.True(index >= 0, $"no animation named {animationName}");

			// The rest pose, and frames through the animation
			foreach (var frame in new[] { -1, 0, gltf.FrameCount(index) / 2, gltf.FrameCount(index) - 1 })
			{
				var time = frame < 0 ? 0 : gltf.Time(index, frame);
				var expected = frame < 0 ? loaded.Mesh.Positions : animator.Apply(animation.At(time));
				var skinned = gltf.Skinned(frame < 0 ? -1 : index, frame);

				var worst = 0f;
				var compared = 0;
				var travelled = 0f;
				foreach (var (rest, moved) in skinned)
				{
					travelled = MathF.Max(travelled, Vector3.Distance(rest, moved));
					// The vertex (by where it rests) and where the animator puts it
					if (!gltf.Lookup(loaded.Mesh.Positions, rest, out var candidates)) continue;
					var best = candidates.Min(v => Vector3.Distance(ToYUp(expected[v]), moved));
					worst = MathF.Max(worst, best);
					compared++;
				}

				Assert.True(compared > 1000, $"only {compared} vertices compared");
				if (frame == gltf.FrameCount(index) / 2) Assert.True(travelled > 0.1f, $"nothing moved mid-way ({travelled * 100:0.0} cm at most)");
				if (frame < 0) Assert.True(travelled < 1e-4f, "the rest pose moved something");
				Assert.True(worst < 0.002f, $"{animationName} frame {frame}: a vertex is {worst * 100:0.00} cm from where the animator puts it");
			}

			// The sounds, beside the model
			Assert.Contains(Directory.GetFiles(this._directory, "*.wav"), f => Path.GetFileName(f).Contains(animationName));
		}
		finally
		{
			VfsOpen.Close(root);
		}
	}

	/// <summary>
	/// An animation file exports the character its clip plays on, skinned (several bones a vertex),
	/// and the skin puts every vertex where the clip does
	/// </summary>
	[Fact]
	public void AnAnimationFileExportsItsCharacterSkinned()
	{
		var path = Environment.GetEnvironmentVariable("UNP4K_LARGE_ARCHIVE");
		if (path == null || !File.Exists(path)) Assert.Skip("Set UNP4K_LARGE_ARCHIVE to a Data.p4k to run");

		var root = P4kFolder.OpenFile(path);
		try
		{
			var file = (VfsFile)root.ResolveAsync("Data/Animations/Characters/Human/female_v2/ai/wkr/ai_wkr_stand_ntrl_gladius_wingtip_left_mtool_inspect_01.caf").Result!;
			var glb = Path.Combine(this._directory, "inspect.glb");
			var result = ModelExport.WriteAnimationGltf(file, glb, textureSize: 16);
			Assert.Equal(1, result.Animations);

			// The same character and clip, as the export had them
			var loaded = ModelLoader.LoadAnimation(file, 16);
			var model = loaded.ModelFor?.Invoke(loaded.Clips[0]) ?? loaded.Model;
			var animator = ShipAnimator.ForRig(model, new[] { ("clip", loaded.Clips[0], (String?)null) });
			var animation = ExportAnimation.All(animator)[0];

			var gltf = Gltf.Read(glb);
			var frame = gltf.FrameCount(0) / 2;
			var expected = animator.Apply(animation.At(gltf.Time(0, frame)));

			var worst = 0f;
			var compared = 0;
			var blended = 0;
			foreach (var (rest, moved) in gltf.Skinned(0, frame))
			{
				if (!gltf.Lookup(model.Mesh.Positions, rest, out var candidates)) continue;
				worst = MathF.Max(worst, candidates.Min(v => Vector3.Distance(ToYUp(expected[v]), moved)));
				compared++;
			}

			blended = gltf.BlendedVertices();
			Assert.True(compared > 1000, $"only {compared} vertices compared");
			Assert.True(blended > 100, $"only {blended} vertices follow more than one bone");
			Assert.True(worst < 0.002f, $"a vertex is {worst * 100:0.00} cm from where the clip puts it");
		}
		finally
		{
			VfsOpen.Close(root);
		}
	}

	private static Vector3 ToYUp(Vector3 v) => new(v.X, v.Z, -v.Y);

	/// <summary>
	/// Just enough of a glTF reader to pose and skin what the exporter writes
	/// </summary>
	private sealed class Gltf
	{
		private JsonElement _json;
		private Byte[] _bin = Array.Empty<Byte>();
		private Dictionary<(Int64, Int64, Int64), List<Int32>>? _byRest;

		public static Gltf Read(String path)
		{
			var data = File.ReadAllBytes(path);
			var jsonLength = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(12));
			var json = JsonDocument.Parse(data.AsMemory(20, jsonLength)).RootElement;
			var binStart = 20 + jsonLength + 8;
			return new Gltf { _json = json, _bin = data[binStart..] };
		}

		private Single[] Floats(Int32 accessor, out Int32 count, out Int32 components)
		{
			var a = this._json.GetProperty("accessors")[accessor];
			var view = this._json.GetProperty("bufferViews")[a.GetProperty("bufferView").GetInt32()];
			var offset = view.GetProperty("byteOffset").GetInt32();
			count = a.GetProperty("count").GetInt32();
			components = a.GetProperty("type").GetString() switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, "MAT4" => 16, _ => 1 };
			var type = a.GetProperty("componentType").GetInt32();
			var values = new Single[count * components];
			for (var i = 0; i < values.Length; i++)
			{
				values[i] = type switch
				{
					5126 => BinaryPrimitives.ReadSingleLittleEndian(this._bin.AsSpan(offset + i * 4)),
					5123 => BinaryPrimitives.ReadUInt16LittleEndian(this._bin.AsSpan(offset + i * 2)),
					5125 => BinaryPrimitives.ReadUInt32LittleEndian(this._bin.AsSpan(offset + i * 4)),
					_ => throw new NotSupportedException(),
				};
			}

			return values;
		}

		public Int32 AnimationIndex(String name)
		{
			var animations = this._json.GetProperty("animations");
			for (var i = 0; i < animations.GetArrayLength(); i++) if (animations[i].GetProperty("name").GetString() == name) return i;
			return -1;
		}

		private Single[] Times(Int32 animation) => this.Floats(this._json.GetProperty("animations")[animation].GetProperty("samplers")[0].GetProperty("input").GetInt32(), out _, out _);

		public Int32 FrameCount(Int32 animation) => this.Times(animation).Length;
		public Single Time(Int32 animation, Int32 frame) => this.Times(animation)[frame];

		/// <summary>
		/// Each skinned vertex: where it rests (as written) and where the skin puts it at a frame of an
		/// animation (animation -1: the rest pose)
		/// </summary>
		public IEnumerable<(Vector3 Resting, Vector3 Moved)> Skinned(Int32 animation, Int32 frame)
		{
			var nodes = this._json.GetProperty("nodes");
			var count = nodes.GetArrayLength();
			var translation = new Vector3[count];
			var rotation = new Quaternion[count];
			var parent = Enumerable.Repeat(-1, count).ToArray();

			for (var n = 0; n < count; n++)
			{
				var node = nodes[n];
				translation[n] = node.TryGetProperty("translation", out var t) ? new Vector3(t[0].GetSingle(), t[1].GetSingle(), t[2].GetSingle()) : Vector3.Zero;
				rotation[n] = node.TryGetProperty("rotation", out var r) ? new Quaternion(r[0].GetSingle(), r[1].GetSingle(), r[2].GetSingle(), r[3].GetSingle()) : Quaternion.Identity;
				if (node.TryGetProperty("children", out var children)) foreach (var c in children.EnumerateArray()) parent[c.GetInt32()] = n;
			}

			if (animation >= 0)
			{
				var a = this._json.GetProperty("animations")[animation];
				var samplers = a.GetProperty("samplers");
				foreach (var channel in a.GetProperty("channels").EnumerateArray())
				{
					var target = channel.GetProperty("target");
					var node = target.GetProperty("node").GetInt32();
					var output = this.Floats(samplers[channel.GetProperty("sampler").GetInt32()].GetProperty("output").GetInt32(), out _, out var components);
					if (target.GetProperty("path").GetString() == "translation") translation[node] = new Vector3(output[frame * 3], output[frame * 3 + 1], output[frame * 3 + 2]);
					else rotation[node] = new Quaternion(output[frame * 4], output[frame * 4 + 1], output[frame * 4 + 2], output[frame * 4 + 3]);
				}
			}

			// Globals, parents first (the exporter writes parents before children), posed and at rest
			Matrix4x4[] Globals(Vector3[] t, Quaternion[] r)
			{
				var globals = new Matrix4x4[count];
				for (var n = 0; n < count; n++)
				{
					var local = Matrix4x4.CreateFromQuaternion(r[n]) * Matrix4x4.CreateTranslation(t[n]);
					globals[n] = parent[n] >= 0 ? local * globals[parent[n]] : local;
				}

				return globals;
			}

			var restTranslation = new Vector3[count];
			var restRotation = new Quaternion[count];
			for (var n = 0; n < count; n++)
			{
				var node = nodes[n];
				restTranslation[n] = node.TryGetProperty("translation", out var t) ? new Vector3(t[0].GetSingle(), t[1].GetSingle(), t[2].GetSingle()) : Vector3.Zero;
				restRotation[n] = node.TryGetProperty("rotation", out var r) ? new Quaternion(r[0].GetSingle(), r[1].GetSingle(), r[2].GetSingle(), r[3].GetSingle()) : Quaternion.Identity;
			}

			var global = Globals(translation, rotation);
			var restGlobal = Globals(restTranslation, restRotation);

			// Meshes on nodes of their own move with their node
			for (var n = 0; n < count; n++)
			{
				var node = nodes[n];
				if (!node.TryGetProperty("mesh", out var meshIndex) || node.TryGetProperty("skin", out _)) continue;

				foreach (var primitive in this._json.GetProperty("meshes")[meshIndex.GetInt32()].GetProperty("primitives").EnumerateArray())
				{
					var positions = this.Floats(primitive.GetProperty("attributes").GetProperty("POSITION").GetInt32(), out var vertices, out _);
					for (var v = 0; v < vertices; v++)
					{
						var p = new Vector3(positions[v * 3], positions[v * 3 + 1], positions[v * 3 + 2]);
						yield return (Vector3.Transform(p, restGlobal[n]), Vector3.Transform(p, global[n]));
					}
				}
			}

			var skin = this._json.GetProperty("skins")[0];
			var joints = skin.GetProperty("joints").EnumerateArray().Select(j => j.GetInt32()).ToArray();
			var inverse = this.Floats(skin.GetProperty("inverseBindMatrices").GetInt32(), out _, out _);
			var jointMatrix = new Matrix4x4[joints.Length];
			for (var j = 0; j < joints.Length; j++)
			{
				var m = new Matrix4x4();
				for (var r = 0; r < 4; r++) for (var c = 0; c < 4; c++) m[r, c] = inverse[j * 16 + r * 4 + c];
				jointMatrix[j] = m * global[joints[j]];
			}

			foreach (var mesh in this.SkinnedMeshes())
			{
				foreach (var primitive in mesh.GetProperty("primitives").EnumerateArray())
				{
					var attributes = primitive.GetProperty("attributes");
					var positions = this.Floats(attributes.GetProperty("POSITION").GetInt32(), out var vertices, out _);
					var jointIds = this.Floats(attributes.GetProperty("JOINTS_0").GetInt32(), out _, out _);
					var weights = this.Floats(attributes.GetProperty("WEIGHTS_0").GetInt32(), out _, out _);

					for (var v = 0; v < vertices; v++)
					{
						var rest = new Vector3(positions[v * 3], positions[v * 3 + 1], positions[v * 3 + 2]);
						var moved = Vector3.Zero;
						for (var k = 0; k < 4; k++) moved += Vector3.Transform(rest, jointMatrix[(Int32)jointIds[v * 4 + k]]) * weights[v * 4 + k];
						yield return (rest, moved);
					}
				}
			}
		}

		private IEnumerable<JsonElement> SkinnedMeshes()
		{
			var meshes = this._json.GetProperty("meshes");
			foreach (var node in this._json.GetProperty("nodes").EnumerateArray())
			{
				if (node.TryGetProperty("mesh", out var mesh) && node.TryGetProperty("skin", out _)) yield return meshes[mesh.GetInt32()];
			}
		}

		public Int32 UnskinnedMeshNodes() => this._json.GetProperty("nodes").EnumerateArray().Count(n => n.TryGetProperty("mesh", out _) && !n.TryGetProperty("skin", out _));

		/// <summary>
		/// How many vertices follow more than one joint
		/// </summary>
		public Int32 BlendedVertices()
		{
			var count = 0;
			foreach (var mesh in this.SkinnedMeshes())
			{
				foreach (var primitive in mesh.GetProperty("primitives").EnumerateArray())
				{
					var weights = this.Floats(primitive.GetProperty("attributes").GetProperty("WEIGHTS_0").GetInt32(), out var vertices, out _);
					for (var v = 0; v < vertices; v++) if (weights[v * 4 + 1] > 0) count++;
				}
			}

			return count;
		}

		/// <summary>
		/// The model's vertices that rest at a point (Y-up)
		/// </summary>
		public Boolean Lookup(Vector3[] bind, Vector3 rest, out List<Int32> vertices)
		{
			static (Int64, Int64, Int64) Key(Vector3 p) => ((Int64)MathF.Round(p.X * 1000), (Int64)MathF.Round(p.Y * 1000), (Int64)MathF.Round(p.Z * 1000));

			if (this._byRest == null)
			{
				this._byRest = new();
				for (var v = 0; v < bind.Length; v++)
				{
					var key = Key(ToYUp(bind[v]));
					if (!this._byRest.TryGetValue(key, out var list)) this._byRest[key] = list = new List<Int32>();
					list.Add(v);
				}
			}

			return this._byRest.TryGetValue(Key(rest), out vertices!);
		}
	}
}
