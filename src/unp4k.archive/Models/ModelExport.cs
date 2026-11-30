using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using unp4k.archive.Content;
using unp4k.archive.Vfs;

namespace unp4k.archive.Models
{
	/// <summary>
	/// What a glTF export is for: Blender, Godot and Unity (with glTFast) take a single .glb;
	/// Unreal gets a .gltf with its textures as separate PNG files beside it
	/// </summary>
	public enum ModelExportTarget { Blender, Godot, Unreal, Unity }

	public sealed record ModelExportResult(String Path, Int32 Files, Int32 Textures, IReadOnlyList<String> Warnings)
	{
		/// <summary>
		/// How many animations went in (0 for a model exported still)
		/// </summary>
		public Int32 Animations { get; init; }

		/// <summary>
		/// How many interior lights went in
		/// </summary>
		public Int32 Lights { get; init; }
	}

	/// <summary>
	/// Exports a model: its file and everything it uses as a .zip, or the model put together as
	/// glTF 2.0 (meshes, materials, full-size textures) for Blender, Unreal, Unity or Godot
	/// </summary>
	public static partial class ModelExport
	{
		/// <summary>
		/// Largest texture side written to glTF (game textures go up to 4K and beyond)
		/// </summary>
		public const Int32 DefaultTextureSize = 4096;

		#region Related files

		[GeneratedRegex(@"^(?<base>.+?)(_lod\d+)?(?<ext>\.(cgf|cga|skin|chr))m?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
		private static partial Regex ModelName();

		/// <summary>
		/// The model and everything it uses: its geometry and levels of detail, a character's
		/// skeleton and attachments, the .mtl files (and their layers), and every texture they
		/// name with all its parts (mips, alpha); with <paramref name="includeLoadout"/>, the models,
		/// materials and textures of the items its default loadout puts on it too
		/// </summary>
		/// <param name="records">Where entity records are read from for the loadout (default: the archive's .dcb)</param>
		public static IReadOnlyList<VfsFile> RelatedFiles(VfsFile model, ModelVariant? variant = null, CancellationToken cancellationToken = default, Boolean includeLoadout = false, EntityRecordSource? records = null, Boolean includeInteriors = false, String? loadoutEntity = null)
		{
			var loaded = ModelLoader.Load(model, maxTextureSize: 0, cancellationToken, usePalette: false, variant: variant, includeLoadout: includeLoadout, records: records, includeInteriors: includeInteriors, loadoutEntity: loadoutEntity);
			var root = ModelLoader.TopRoot(model);
			var files = new List<VfsFile> { model };

			foreach (var part in loaded.Parts.Count > 0 ? loaded.Parts : new[] { ModelLoader.LevelOfDetailBase(model) ?? model })
			{
				AddModel(files, part);
			}

			files.AddRange(loaded.MaterialFiles);

			// Every texture slot (not only the diffuse the preview shows), and the layers' diffuse
			var textures = loaded.Materials.Where(m => m != null)
				.SelectMany(m => m!.Textures.Select(t => t.File).Append(m.TexturePath))
				.Where(t => !String.IsNullOrEmpty(t) && !t!.StartsWith('$'))
				.Distinct(StringComparer.OrdinalIgnoreCase);

			foreach (var texture in textures)
			{
				if (ModelLoader.ResolveData(root, Path.ChangeExtension(texture!, ".dds")) is not { } dds) continue;

				files.Add(dds);

				// Split mips and alpha: name.dds.1, name.dds.1a, name.dds.a
				if (dds.Parent != null) files.AddRange(dds.Parent.Files.Where(f => f.Name.StartsWith(dds.Name + ".", StringComparison.OrdinalIgnoreCase)));
			}

			return files.DistinctBy(f => f.FullPath, StringComparer.OrdinalIgnoreCase).ToList();
		}

		/// <summary>
		/// A model file with its geometry, and the levels of detail beside it with theirs
		/// </summary>
		private static void AddModel(List<VfsFile> files, VfsFile model)
		{
			files.Add(model);
			if (model.Parent == null || ModelName().Match(model.Name) is not { Success: true } name) return;

			var stem = name.Groups["base"].Value;
			var extension = name.Groups["ext"].Value;

			foreach (var file in model.Parent.Files)
			{
				if (ModelName().Match(file.Name) is { Success: true } other
					&& other.Groups["base"].Value.Equals(stem, StringComparison.OrdinalIgnoreCase)
					&& other.Groups["ext"].Value.Equals(extension, StringComparison.OrdinalIgnoreCase))
				{
					files.Add(file);
				}
			}
		}

		/// <summary>
		/// Writes a model and everything it uses (<see cref="RelatedFiles"/>) to a .zip
		/// </summary>
		public static void WriteZip(VfsFile model, Stream output, ModelVariant? variant = null, Boolean includeLoadout = false, CancellationToken cancellationToken = default, Boolean includeInteriors = false) =>
			WriteZip(RelatedFiles(model, variant, cancellationToken, includeLoadout, includeInteriors: includeInteriors), output, cancellationToken);

		/// <summary>
		/// Writes files to a .zip with their paths inside the archive (Data/Objects/...)
		/// </summary>
		public static void WriteZip(IReadOnlyList<VfsFile> files, Stream output, CancellationToken cancellationToken = default)
		{
			using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);

			foreach (var file in files)
			{
				cancellationToken.ThrowIfCancellationRequested();

				var entry = zip.CreateEntry(file.RelativePath.Replace('\\', '/'), CompressionLevel.Optimal);
				entry.LastWriteTime = file.Modified ?? DateTimeOffset.Now;

				using var source = file.Open();
				using var target = entry.Open();
				source.CopyTo(target);
			}
		}

		#endregion

		#region glTF

		/// <summary>
		/// Writes the model put together as glTF 2.0: a mesh with a primitive per material,
		/// converted to glTF's Y-up (CryEngine is Z-up; both are metres), smooth normals, texture
		/// tiling applied to the UVs, materials with their colour (palette included), diffuse and
		/// normal textures, and cut-out / blended transparency. <paramref name="path"/> is the .glb
		/// or .gltf to write; a .gltf gets its .bin and textures beside it. With
		/// <paramref name="includeLoadout"/>, the items of the model's default loadout are put on it,
		/// each as its own node (named after its port) under the node it is fitted to, so they can be
		/// moved or hidden on their own.
		/// </summary>
		/// <param name="records">Where entity records are read from for the loadout (default: the archive's .dcb)</param>
		/// <param name="includeAnimations">Rig the model and put in every animation it has (the game's actions, then each clip), with their sounds as .wav files beside it</param>
		/// <param name="animations">These animations instead (a composition, say); null for all of them</param>
		/// <param name="rig">With animations: fitted items nested under the joints that carry them (Blender, Godot, Unity), or every mesh skinned (Unreal)</param>
		/// <param name="includeLights">With interiors: their lights, as glTF lights (KHR_lights_punctual), under a "Lights" node</param>
		/// <param name="includeSounds">With animations: each animation's sounds as a .wav beside the model</param>
		/// <param name="mergeMeshes">Without animations: the whole model (fitted items and interior too) as one mesh, rather than each item its own</param>
		public static ModelExportResult WriteGltf(VfsFile model, String path, ModelVariant? variant = null, Int32 textureSize = DefaultTextureSize, CancellationToken cancellationToken = default, Boolean includeLoadout = false, EntityRecordSource? records = null, Boolean includeInteriors = false, String? loadoutEntity = null, Boolean includeAnimations = false, IReadOnlyList<ExportAnimation>? animations = null, ExportRig rig = ExportRig.Nested, Boolean includeLights = true, Boolean includeSounds = true, Boolean mergeMeshes = false)
		{
			var loaded = ModelLoader.Load(model, maxTextureSize: textureSize, cancellationToken, usePalette: true, variant: variant, includeLoadout: includeLoadout, records: records, includeInteriors: includeInteriors, loadoutEntity: loadoutEntity);
			var warnings = new List<String>(loaded.Warnings);

			ShipAnimator? animator = null;
			if (includeAnimations || animations != null)
			{
				// Nothing in it moves: exported still
				animator = ModelLoader.FindShipAnimations(loaded, model, cancellationToken);
			}

			return WriteGltf(loaded, ModelLoader.TopRoot(model), path, animator, animator == null ? null : animations ?? ExportAnimation.All(animator), textureSize, warnings, rig, cancellationToken, includeLights, includeSounds, mergeMeshes);
		}

		/// <summary>
		/// Writes an animation file's clips (a .caf, or every clip of a .dba) as glTF 2.0: the model they
		/// play on (a character for its skeleton, or the ship part), rigged, with each clip that plays on
		/// it as an animation, and their sounds as .wav files beside it
		/// </summary>
		public static ModelExportResult WriteAnimationGltf(VfsFile animationFile, String path, Int32 textureSize = DefaultTextureSize, CancellationToken cancellationToken = default, Boolean includeSounds = true)
		{
			var animation = ModelLoader.LoadAnimation(animationFile, textureSize, cancellationToken);
			if (animation.Clips.Count == 0) throw new InvalidDataException("This file has no clips to export");

			// The model the first clip plays on, and every clip that plays on that model
			LoadedModel ModelOf(IvoAnimation clip) => animation.ModelFor?.Invoke(clip) ?? animation.Model;
			var model = ModelOf(animation.Clips[0]);
			if (model.Rig == null) throw new InvalidDataException("No skeleton was found for these clips, so there is nothing to move");

			var clips = animation.Clips.Select((clip, i) => (Clip: clip, Index: i))
				.Where(c => ReferenceEquals(ModelOf(c.Clip), model))
				.Select(c => (Name: c.Clip.Name is { } clipPath ? Path.GetFileNameWithoutExtension(clipPath) : $"Clip {c.Index + 1}", c.Clip, Path: c.Clip.Name ?? animationFile.RelativePath))
				.ToList();

			var warnings = new List<String>(model.Warnings);
			var skipped = animation.Clips.Count - clips.Count;
			if (skipped > 0) warnings.Add($"{skipped} clip{(skipped == 1 ? " plays" : "s play")} on another model: left out");

			var animator = ShipAnimator.ForRig(model, clips);
			return WriteGltf(model, ModelLoader.TopRoot(animationFile), path, animator, ExportAnimation.All(animator), textureSize, warnings, ExportRig.Skinned, cancellationToken, includeSounds: includeSounds);
		}

		private static ModelExportResult WriteGltf(LoadedModel loaded, VfsFolder root, String path, ShipAnimator? animator, IReadOnlyList<ExportAnimation>? animations, Int32 textureSize, List<String> warnings, ExportRig rig, CancellationToken cancellationToken, Boolean includeLights = true, Boolean includeSounds = true, Boolean mergeMeshes = false)
		{
			var binary = Path.GetExtension(path).Equals(".glb", StringComparison.OrdinalIgnoreCase);
			var name = Path.GetFileNameWithoutExtension(path);

			var gltf = new GltfBuilder(binary, name);
			var written = new List<String>();

			// Materials (hidden ones are left out with their geometry)
			var materialIndex = new Dictionary<Int32, Int32>();
			var textures = new Dictionary<String, Int32>(StringComparer.OrdinalIgnoreCase);

			// Textures first: decoding normal maps and compressing PNGs is most of the work, so each
			// distinct image is made once, in parallel
			var jobs = new Dictionary<String, Func<(Byte[] Png, String Name)?>>(StringComparer.OrdinalIgnoreCase);

			// Only materials some geometry uses (an interior's parts each bring their whole .mtl)
			var used = new HashSet<Int32>();
			foreach (var submesh in loaded.Mesh.Submeshes) if (submesh.MaterialIndex >= 0 && submesh.MaterialIndex < loaded.Materials.Count) used.Add(submesh.MaterialIndex);

			foreach (var m in used)
			{
				if (loaded.Materials[m] is not { Hidden: false } material) continue;

				if (material is { Texture: { } pixels, TexturePath: { } texturePath })
				{
					var (width, height) = (material.TextureWidth, material.TextureHeight);
					jobs.TryAdd(texturePath, () => (PngWriter.Encode(MemoryMarshal.AsBytes(pixels.AsSpan()), width, height), Path.GetFileNameWithoutExtension(texturePath)));
				}

				if (material.Textures.FirstOrDefault(t => IsNormalMap(t.File))?.File is { } normalPath)
				{
					jobs.TryAdd(normalPath, () => NormalMap(root, normalPath, textureSize, warnings));
				}
			}

			var images = new System.Collections.Concurrent.ConcurrentDictionary<String, (Byte[] Png, String Name)?>(StringComparer.OrdinalIgnoreCase);
			System.Threading.Tasks.Parallel.ForEach(jobs, new System.Threading.Tasks.ParallelOptions { CancellationToken = cancellationToken }, job => images[job.Key] = job.Value());

			Int32? Texture(String? key)
			{
				if (key == null) return null;
				if (textures.TryGetValue(key, out var existing)) return existing;
				if (!images.TryGetValue(key, out var image) || image is not { } made) return null;

				return textures[key] = gltf.AddTexture(made.Png, made.Name);
			}

			// Each material when first used; materials alike in everything glTF keeps written once
			// (an interior repeats the same few across hundreds of parts)
			var alike = new Dictionary<(String, Vector3, Byte, Boolean, Boolean, Single, Int32?, Int32?), Int32>();
			Int32 MaterialOf(Int32 m)
			{
				if (materialIndex.TryGetValue(m, out var existing)) return existing;
				var material = loaded.Materials[m]!;

				var diffuse = material.Texture != null ? Texture(material.TexturePath) : null;
				var normal = Texture(material.Textures.FirstOrDefault(t => IsNormalMap(t.File))?.File);
				var key = (material.Name, material.Color, material.AlphaCutoff, material.IsGlass, material.IsDecal, material.Opacity, diffuse, normal);
				if (!alike.TryGetValue(key, out var index)) alike[key] = index = gltf.AddMaterial(material, diffuse, normal);
				return materialIndex[m] = index;
			}

			// Geometry: a mesh for the model and one for each item on it, each with a primitive per
			// material (submeshes sharing one are merged)
			var mesh = loaded.Mesh;

			// Animated: one skeleton for every moving part, and every mesh skinned to it
			var skeleton = animator != null && animations is { Count: > 0 } ? ExportSkeleton.Build(loaded, animator) : null;

			Int32? Mesh(String meshName, ArraySegment<IvoSubmesh> submeshes, Matrix4x4? transform) => SkinnedMesh(meshName, submeshes, transform, skeleton != null);

			Int32? SkinnedMesh(String meshName, ArraySegment<IvoSubmesh> submeshes, Matrix4x4? transform, Boolean skinned)
			{
				gltf.BeginMesh(meshName);

				var groups = submeshes
					.Where(s => loaded.MaterialFor(s)?.Hidden != true)
					.GroupBy(s => loaded.MaterialFor(s) != null ? s.MaterialIndex : -1);

				foreach (var group in groups)
				{
					cancellationToken.ThrowIfCancellationRequested();

					var tiling = group.Key >= 0 ? loaded.Materials[group.Key]!.UvTiling : 1;
					var material = group.Key >= 0 && loaded.Materials[group.Key] is { Hidden: false } ? MaterialOf(group.Key) : gltf.DefaultMaterial();
					gltf.AddPrimitive(mesh, group, tiling, material, skinned ? null : transform, skinned ? skeleton : null);
				}

				return gltf.EndMesh();
			}

			var baseSubmeshes = loaded.Attachments.Count > 0 ? loaded.Attachments.Min(a => a.FirstSubmesh) : mesh.Submeshes.Length;

			// The interior comes after the fitted items (with none, it is part of the model's own range)
			var interior = loaded.Attachments.Count > 0 ? loaded.Attachments.Max(a => a.FirstSubmesh + a.SubmeshCount) : mesh.Submeshes.Length;
			var interiorRange = new ArraySegment<IvoSubmesh>(mesh.Submeshes, interior, mesh.Submeshes.Length - interior);

			if (skeleton != null)
			{
				var exported = WriteAnimated(gltf, loaded, name, skeleton, animator!, animations!, baseSubmeshes, interiorRange, SkinnedMesh, rig, cancellationToken);
				if (gltf.PrimitiveCount == 0) throw new InvalidDataException("Nothing to export: every part of this model is hidden");
				var animatedLights = includeLights ? gltf.AddLights(loaded.Lights) : 0;

				written.AddRange(gltf.Write(path));
				if (includeSounds) written.AddRange(WriteSounds(root, path, animations!, warnings, cancellationToken));
				return new ModelExportResult(path, written.Count, textures.Count, warnings) { Animations = exported, Lights = animatedLights };
			}

			// Merged: every submesh (items and interior included) in the one mesh, as placed
			var rootNode = gltf.AddNode(name, Mesh(name, new ArraySegment<IvoSubmesh>(mesh.Submeshes, 0, mergeMeshes ? mesh.Submeshes.Length : baseSubmeshes), null), null, null);
			var nodes = new Int32[loaded.Attachments.Count];

			for (var a = 0; a < (mergeMeshes ? 0 : loaded.Attachments.Count); a++)
			{
				// Each item in its own space (its vertices are in place in the model), placed by its node
				var attachment = loaded.Attachments[a];
				var toItem = Matrix4x4.Invert(attachment.World, out var inverse) ? inverse : Matrix4x4.Identity;
				var itemName = attachment.Entry.ClassName ?? attachment.Port;
				var itemMesh = Mesh(itemName, new ArraySegment<IvoSubmesh>(mesh.Submeshes, attachment.FirstSubmesh, attachment.SubmeshCount), toItem);
				nodes[a] = gltf.AddNode(attachment.Port, itemMesh, attachment.Local, attachment.Parent >= 0 ? nodes[attachment.Parent] : rootNode);
			}

			if (!mergeMeshes && interiorRange.Count > 0 && Mesh("Interior", interiorRange, null) is { } interiorMesh) gltf.AddNode("Interior", interiorMesh, null, rootNode);

			if (gltf.PrimitiveCount == 0) throw new InvalidDataException("Nothing to export: every part of this model is hidden");
			var lights = includeLights ? gltf.AddLights(loaded.Lights) : 0;

			written.AddRange(gltf.Write(path));
			return new ModelExportResult(path, written.Count, textures.Count, warnings) { Lights = lights };
		}

		private static Boolean IsNormalMap(String file)
		{
			var stem = Path.GetFileNameWithoutExtension(file);
			return stem.EndsWith("_ddn", StringComparison.OrdinalIgnoreCase) || stem.EndsWith("_ddna", StringComparison.OrdinalIgnoreCase);
		}

		/// <summary>
		/// A normal map as glTF wants it: X and Y from the texture's red and green, Z rebuilt
		/// (block-compressed normal maps keep only two channels)
		/// </summary>
		private static (Byte[] Png, String Name)? NormalMap(VfsFolder root, String path, Int32 size, List<String> warnings)
		{
			try
			{
				if (ModelLoader.ResolveData(root, Path.ChangeExtension(path, ".dds")) is not { } file) return null;

				var image = DdsDecoder.Decode(file, size);
				var pixels = image.Rgba;

				for (var i = 0; i < pixels.Length; i += 4)
				{
					var x = pixels[i] / 127.5f - 1;
					var y = pixels[i + 1] / 127.5f - 1;
					var z = MathF.Sqrt(Math.Max(0, 1 - x * x - y * y));
					pixels[i + 2] = (Byte)Math.Clamp((z + 1) * 127.5f, 0, 255);
					pixels[i + 3] = 255;
				}

				return (PngWriter.Encode(pixels, image.Width, image.Height, opaque: true), Path.GetFileNameWithoutExtension(path));
			}
			catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or IOException)
			{
				lock (warnings) warnings.Add($"Normal map not exported ({Path.GetFileName(path)}): {ex.Message}");
				return null;
			}
		}

		/// <summary>
		/// Builds a glTF 2.0 document and its binary buffer
		/// </summary>
		private sealed class GltfBuilder
		{
			private const Int32 ArrayBuffer = 34962, ElementArrayBuffer = 34963;
			private const Int32 Float = 5126, UnsignedInt = 5125, UnsignedShort = 5123;

			private readonly Boolean _binary;
			private readonly String _name;
			private readonly MemoryStream _buffer = new();
			private readonly List<Action<Utf8JsonWriter>> _bufferViews = new();
			private readonly List<Action<Utf8JsonWriter>> _accessors = new();
			private readonly List<Action<Utf8JsonWriter>> _materials = new();
			private readonly List<(String Name, List<Action<Utf8JsonWriter>> Primitives)> _meshes = new();
			private sealed class Node
			{
				public required String Name;
				public Int32? Mesh;
				public Matrix4x4? Matrix;
				public Vector3? Translation;
				public Quaternion? Rotation;
				public Int32? Skin;
				public Int32? Light;
				public readonly List<Int32> Children = new();
				public Boolean IsChild;
			}

			private readonly List<Node> _nodes = new();
			private readonly List<Action<Utf8JsonWriter>> _skins = new();
			private readonly List<Action<Utf8JsonWriter>> _animations = new();
			private readonly List<Action<Utf8JsonWriter>> _lights = new();
			private List<Action<Utf8JsonWriter>> _primitives = new();
			private String _meshName = String.Empty;
			private Int32 _primitiveCount;
			private readonly List<Action<Utf8JsonWriter>> _images = new();
			private readonly List<(String File, Byte[] Png)> _externalImages = new();
			private readonly HashSet<String> _imageNames = new(StringComparer.OrdinalIgnoreCase);
			private Int32? _defaultMaterial;

			public GltfBuilder(Boolean binary, String name)
			{
				this._binary = binary;
				this._name = name;
			}

			public Int32 PrimitiveCount => this._primitiveCount;

			/// <summary>
			/// Starts a mesh: the primitives added next go in it
			/// </summary>
			public void BeginMesh(String name)
			{
				this._meshName = name;
				this._primitives = new List<Action<Utf8JsonWriter>>();
			}

			/// <summary>
			/// Ends the mesh begun last; its index, or null if it has no primitives (and so is left out)
			/// </summary>
			public Int32? EndMesh()
			{
				if (this._primitives.Count == 0) return null;

				this._meshes.Add((this._meshName, this._primitives));
				this._primitiveCount += this._primitives.Count;
				return this._meshes.Count - 1;
			}

			/// <summary>
			/// Adds a node: a mesh (if any) placed by a CryEngine (Z-up, row-vector) matrix relative to its parent
			/// </summary>
			public Int32 AddNode(String name, Int32? mesh, Matrix4x4? matrix, Int32? parent)
			{
				this._nodes.Add(new Node { Name = name, Mesh = mesh, Matrix = matrix, IsChild = parent != null });
				var index = this._nodes.Count - 1;
				if (parent is { } p) this._nodes[p].Children.Add(index);
				return index;
			}

			/// <summary>
			/// Adds a joint: a node placed by translation and rotation (from a CryEngine matrix relative to
			/// its parent), so animations can move it
			/// </summary>
			public Int32 AddJoint(String name, Matrix4x4 local, Int32? parent)
			{
				var (translation, rotation) = Trs(local);
				this._nodes.Add(new Node { Name = name, Translation = translation, Rotation = rotation, IsChild = parent != null });
				var index = this._nodes.Count - 1;
				if (parent is { } p) this._nodes[p].Children.Add(index);
				return index;
			}

			/// <summary>
			/// glTF candela for an authored CryEngine light intensity of 1 (there is no fixed relation:
			/// the game's exposure adapts; this matches StarBreaker's exports)
			/// </summary>
			public const Single CandelaPerIntensity = 1500;

			/// <summary>
			/// Adds the lights (in the model's space) as KHR_lights_punctual lights, each on its own
			/// node under one "Lights" node: projectors as spots (their cone), planar lights as
			/// half-space spots, omni and ambient lights as points (ambient at a quarter), with their
			/// reach as the range. Each light's settings as authored go in its extras. Returns how many.
			/// </summary>
			public Int32 AddLights(IReadOnlyList<PlacedLight> lights)
			{
				if (lights.Count == 0) return 0;

				var group = this.AddNode("Lights", null, null, null);
				var count = 0;
				foreach (var light in lights)
				{
					var settings = light.Light;
					var state = settings.Default;

					// glTF lights shine along the node's -Z: in CryEngine space (Z-up) that is +Y, turned onto the light's +X
					if (!Matrix4x4.Decompose(light.Transform, out _, out var rotation, out var translation)) (rotation, translation) = (Quaternion.Identity, light.Position);
					var placement = Matrix4x4.CreateRotationZ(-MathF.PI / 2) * Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(rotation)) * Matrix4x4.CreateTranslation(translation);

					var type = settings.Kind switch
					{
						SocLightKind.Projector when settings.Fov is > 0 and < 179.5f => "spot",
						SocLightKind.Planar => "spot",
						SocLightKind.Directional => "directional",
						_ => "point",
					};
					var outer = settings.Kind == SocLightKind.Planar ? MathF.PI / 2 * 0.999f : Math.Min(settings.Fov * 0.5f * MathF.PI / 180, MathF.PI / 2 * 0.999f);
					var intensity = state.Intensity * CandelaPerIntensity * (settings.Kind == SocLightKind.Ambient ? 0.25f : 1);
					var color = state.Color;
					var peak = MathF.Max(color.X, MathF.Max(color.Y, color.Z));
					if (peak > 1) { intensity *= peak; color /= peak; }

					var index = this._lights.Count;
					this._lights.Add(w =>
					{
						w.WriteStartObject();
						w.WriteString("name", light.Name);
						w.WriteString("type", type);
						w.WriteStartArray("color"); w.WriteNumberValue(color.X); w.WriteNumberValue(color.Y); w.WriteNumberValue(color.Z); w.WriteEndArray();
						w.WriteNumber("intensity", intensity);
						if (type != "directional" && settings.Radius > 0) w.WriteNumber("range", settings.Radius);
						if (type == "spot")
						{
							w.WriteStartObject("spot");
							w.WriteNumber("innerConeAngle", outer * 0.8f);
							w.WriteNumber("outerConeAngle", outer);
							w.WriteEndObject();
						}

						w.WriteStartObject("extras");
						w.WriteString("lightType", settings.Kind.ToString());
						w.WriteNumber("radius", settings.Radius);
						if (settings.Fov > 0) w.WriteNumber("fov", settings.Fov);
						if (settings.Kind == SocLightKind.Planar) { w.WriteNumber("width", settings.Width); w.WriteNumber("height", settings.Height); }
						w.WriteString("container", light.Container);
						w.WriteStartArray("states");
						foreach (var s in settings.States)
						{
							w.WriteStartObject();
							w.WriteString("name", s.Name);
							w.WriteNumber("intensity", s.Intensity);
							w.WriteStartArray("color"); w.WriteNumberValue(s.Color.X); w.WriteNumberValue(s.Color.Y); w.WriteNumberValue(s.Color.Z); w.WriteEndArray();
							if (s.Temperature > 0) w.WriteNumber("temperature", s.Temperature);
							w.WriteEndObject();
						}

						w.WriteEndArray();
						w.WriteEndObject();
						w.WriteEndObject();
					});

					var node = this.AddNode(light.Name, null, placement, group);
					this._nodes[node].Light = index;
					count++;
				}

				return count;
			}

			public void SetMesh(Int32 node, Int32? mesh, Int32? skin)
			{
				this._nodes[node].Mesh = mesh;
				this._nodes[node].Skin = mesh != null ? skin : null;
			}

			/// <summary>
			/// A CryEngine (Z-up, row-vector) matrix as glTF's Y-up translation and rotation
			/// </summary>
			public static (Vector3 Translation, Quaternion Rotation) Trs(Matrix4x4 local)
			{
				var yUp = YUpToZUp * local * ZUpToYUp;
				return Matrix4x4.Decompose(yUp, out _, out var rotation, out var translation)
					? (translation, Quaternion.Normalize(rotation))
					: (yUp.Translation, Quaternion.Identity);
			}

			/// <summary>
			/// A skin: its joints (nodes) and where each rests (CryEngine, model space), the first joint its root
			/// </summary>
			public Int32 AddSkin(IReadOnlyList<Int32> joints, IReadOnlyList<Matrix4x4> rest)
			{
				var inverse = new Single[joints.Count * 16];
				for (var j = 0; j < joints.Count; j++)
				{
					// glTF wants model to joint: the inverse of where the joint rests (Y-up)
					var yUp = YUpToZUp * rest[j] * ZUpToYUp;
					if (!Matrix4x4.Invert(yUp, out var unbind)) unbind = Matrix4x4.Identity;
					for (var r = 0; r < 4; r++) for (var c = 0; c < 4; c++) inverse[j * 16 + r * 4 + c] = unbind[r, c];
				}

				var accessor = this.Accessor(this.BufferView(MemoryMarshal.AsBytes(inverse.AsSpan()), null), Float, joints.Count, "MAT4");
				var list = joints.ToArray();
				this._skins.Add(w =>
				{
					w.WriteStartObject();
					w.WriteNumber("inverseBindMatrices", accessor);
					w.WriteNumber("skeleton", list[0]);
					w.WriteStartArray("joints"); foreach (var j in list) w.WriteNumberValue(j); w.WriteEndArray();
					w.WriteEndObject();
				});

				return this._skins.Count - 1;
			}

			/// <summary>
			/// An animation: shared key times (seconds), and for each moving node its translations (x, y, z)
			/// and rotations (x, y, z, w), linearly interpolated
			/// </summary>
			public void AddAnimation(String name, Single[] times, IReadOnlyList<(Int32 Node, Single[] Translations, Single[] Rotations)> channels)
			{
				if (channels.Count == 0 || times.Length == 0) return;

				var input = this.ScalarAccessor(times);
				var samplers = new List<(Int32 Output, Int32 Node, String Path)>();
				foreach (var (node, translations, rotations) in channels)
				{
					if (translations.Length > 0) samplers.Add((this.Accessor(this.BufferView(MemoryMarshal.AsBytes(translations.AsSpan()), null), Float, times.Length, "VEC3"), node, "translation"));
					if (rotations.Length > 0) samplers.Add((this.Accessor(this.BufferView(MemoryMarshal.AsBytes(rotations.AsSpan()), null), Float, times.Length, "VEC4"), node, "rotation"));
				}

				this._animations.Add(w =>
				{
					w.WriteStartObject();
					w.WriteString("name", name);
					w.WriteStartArray("samplers");
					foreach (var (output, _, _) in samplers)
					{
						w.WriteStartObject(); w.WriteNumber("input", input); w.WriteNumber("output", output); w.WriteString("interpolation", "LINEAR"); w.WriteEndObject();
					}
					w.WriteEndArray();
					w.WriteStartArray("channels");
					for (var s = 0; s < samplers.Count; s++)
					{
						w.WriteStartObject();
						w.WriteNumber("sampler", s);
						w.WriteStartObject("target"); w.WriteNumber("node", samplers[s].Node); w.WriteString("path", samplers[s].Path); w.WriteEndObject();
						w.WriteEndObject();
					}
					w.WriteEndArray();
					w.WriteEndObject();
				});
			}

			public Int32 AnimationCount => this._animations.Count;

			private Int32 ScalarAccessor(Single[] values)
			{
				var view = this.BufferView(MemoryMarshal.AsBytes(values.AsSpan()), null);
				var min = values.Min();
				var max = values.Max();
				this._accessors.Add(w =>
				{
					w.WriteStartObject();
					w.WriteNumber("bufferView", view);
					w.WriteNumber("componentType", Float);
					w.WriteNumber("count", values.Length);
					w.WriteString("type", "SCALAR");
					w.WriteStartArray("min"); w.WriteNumberValue(min); w.WriteEndArray();
					w.WriteStartArray("max"); w.WriteNumberValue(max); w.WriteEndArray();
					w.WriteEndObject();
				});
				return this._accessors.Count - 1;
			}

			private Int32 BufferView(ReadOnlySpan<Byte> data, Int32? target)
			{
				// Each view starts 4-byte aligned
				while (this._buffer.Length % 4 != 0) this._buffer.WriteByte(0);

				var offset = this._buffer.Length;
				this._buffer.Write(data);
				var length = data.Length;

				this._bufferViews.Add(w =>
				{
					w.WriteStartObject();
					w.WriteNumber("buffer", 0);
					w.WriteNumber("byteOffset", offset);
					w.WriteNumber("byteLength", length);
					if (target is { } t) w.WriteNumber("target", t);
					w.WriteEndObject();
				});

				return this._bufferViews.Count - 1;
			}

			private Int32 Accessor(Int32 view, Int32 componentType, Int32 count, String type, Vector3? min = null, Vector3? max = null)
			{
				this._accessors.Add(w =>
				{
					w.WriteStartObject();
					w.WriteNumber("bufferView", view);
					w.WriteNumber("componentType", componentType);
					w.WriteNumber("count", count);
					w.WriteString("type", type);

					if (min is { } lo && max is { } hi)
					{
						w.WriteStartArray("min"); w.WriteNumberValue(lo.X); w.WriteNumberValue(lo.Y); w.WriteNumberValue(lo.Z); w.WriteEndArray();
						w.WriteStartArray("max"); w.WriteNumberValue(hi.X); w.WriteNumberValue(hi.Y); w.WriteNumberValue(hi.Z); w.WriteEndArray();
					}

					w.WriteEndObject();
				});

				return this._accessors.Count - 1;
			}

			public Int32 AddTexture(Byte[] png, String name)
			{
				var unique = name;
				for (var n = 2; !this._imageNames.Add(unique); n++) unique = $"{name}_{n}";

				if (this._binary)
				{
					var view = this.BufferView(png, null);
					this._images.Add(w => { w.WriteStartObject(); w.WriteString("name", unique); w.WriteNumber("bufferView", view); w.WriteString("mimeType", "image/png"); w.WriteEndObject(); });
				}
				else
				{
					var file = $"{this._name}_textures/{unique}.png";
					this._externalImages.Add((file, png));
					this._images.Add(w => { w.WriteStartObject(); w.WriteString("name", unique); w.WriteString("uri", Uri.EscapeDataString(file).Replace("%2F", "/")); w.WriteEndObject(); });
				}

				// One texture per image, sharing a repeat sampler
				return this._images.Count - 1;
			}

			public Int32 AddMaterial(ModelMaterial material, Int32? diffuse, Int32? normal)
			{
				var color = SrgbToLinear(material.Color);
				var glass = material.IsGlass;
				var decal = material.IsDecal;
				// Holograms glow (emissive, in their own colour) and are mostly see-through
				var hologram = material.IsHologram;
				var alpha = glass ? 0.3f : hologram ? Math.Clamp(material.Opacity + material.Glow, 0.05f, 1) : material.IsTranslucent ? material.Opacity : 1f;

				this._materials.Add(w =>
				{
					w.WriteStartObject();
					w.WriteString("name", material.Name);
					w.WriteBoolean("doubleSided", true);

					w.WriteStartObject("pbrMetallicRoughness");
					w.WriteStartArray("baseColorFactor"); w.WriteNumberValue(color.X); w.WriteNumberValue(color.Y); w.WriteNumberValue(color.Z); w.WriteNumberValue(alpha); w.WriteEndArray();
					if (diffuse is { } d) { w.WriteStartObject("baseColorTexture"); w.WriteNumber("index", d); w.WriteEndObject(); }
					w.WriteNumber("metallicFactor", 0);
					w.WriteNumber("roughnessFactor", glass ? 0.1 : 0.6);
					w.WriteEndObject();

					if (normal is { } n) { w.WriteStartObject("normalTexture"); w.WriteNumber("index", n); w.WriteEndObject(); }

					if (hologram)
					{
						w.WriteStartArray("emissiveFactor"); w.WriteNumberValue(color.X); w.WriteNumberValue(color.Y); w.WriteNumberValue(color.Z); w.WriteEndArray();
						if (diffuse is { } e) { w.WriteStartObject("emissiveTexture"); w.WriteNumber("index", e); w.WriteEndObject(); }
					}

					// Glass, decals and see-through materials blend; alpha-tested materials cut out
					if (glass || decal || hologram || alpha < 1) w.WriteString("alphaMode", "BLEND");
					else if (material.AlphaCutoff > 0 && diffuse != null) { w.WriteString("alphaMode", "MASK"); w.WriteNumber("alphaCutoff", Math.Round(material.AlphaCutoff / 255.0, 3)); }

					w.WriteEndObject();
				});

				return this._materials.Count - 1;
			}

			public Int32 DefaultMaterial() => this._defaultMaterial ??= this.AddMaterial(new ModelMaterial { Name = "default", Color = new Vector3(0.75f) }, null, null);

			/// <summary>
			/// Submeshes as one primitive: their vertices (each once), moved by <paramref name="transform"/>
			/// if given, converted to Y-up
			/// </summary>
			public void AddPrimitive(IvoModel mesh, IEnumerable<IvoSubmesh> submeshes, Single uvTiling, Int32 material, Matrix4x4? transform = null, ExportSkeleton? skeleton = null)
			{
				var remap = new Dictionary<Int32, Int32>();
				var vertices = new List<Int32>();
				var indices = new List<Int32>();

				Int32 Map(Int32 vertex)
				{
					if (!remap.TryGetValue(vertex, out var mapped))
					{
						remap[vertex] = mapped = vertices.Count;
						vertices.Add(vertex);
					}

					return mapped;
				}

				foreach (var submesh in submeshes)
				{
					var end = Math.Min(mesh.Indices.Length, submesh.FirstIndex + submesh.IndexCount);

					for (var i = submesh.FirstIndex; i + 2 < end; i += 3)
					{
						Int32 a = mesh.Indices[i], b = mesh.Indices[i + 1], c = mesh.Indices[i + 2];
						if ((UInt32)a >= (UInt32)mesh.Positions.Length || (UInt32)b >= (UInt32)mesh.Positions.Length || (UInt32)c >= (UInt32)mesh.Positions.Length) continue;

						// (no stackalloc here: it is not freed until the method returns, and big models
						// have hundreds of thousands of triangles)
						indices.Add(Map(a));
						indices.Add(Map(b));
						indices.Add(Map(c));
					}
				}

				if (indices.Count == 0) return;

				// Smooth normals: each vertex the area-weighted sum of its triangles' normals
				var placed = new Vector3[vertices.Count];
				for (var i = 0; i < vertices.Count; i++) placed[i] = transform is { } t ? Vector3.Transform(mesh.Positions[vertices[i]], t) : mesh.Positions[vertices[i]];

				var normals = new Vector3[vertices.Count];
				for (var i = 0; i < indices.Count; i += 3)
				{
					var p0 = placed[indices[i]];
					var face = Vector3.Cross(placed[indices[i + 1]] - p0, placed[indices[i + 2]] - p0);
					normals[indices[i]] += face; normals[indices[i + 1]] += face; normals[indices[i + 2]] += face;
				}

				var positions = new Single[vertices.Count * 3];
				var normalData = new Single[vertices.Count * 3];
				var uvs = new Single[vertices.Count * 2];
				var min = new Vector3(Single.MaxValue);
				var max = new Vector3(Single.MinValue);

				for (var i = 0; i < vertices.Count; i++)
				{
					var p = ToYUp(placed[i]);
					var n = normals[i].LengthSquared() > 0 ? ToYUp(Vector3.Normalize(normals[i])) : Vector3.UnitY;
					var uv = vertices[i] < mesh.Uvs.Length ? mesh.Uvs[vertices[i]] * uvTiling : Vector2.Zero;

					positions[i * 3] = p.X; positions[i * 3 + 1] = p.Y; positions[i * 3 + 2] = p.Z;
					normalData[i * 3] = n.X; normalData[i * 3 + 1] = n.Y; normalData[i * 3 + 2] = n.Z;
					uvs[i * 2] = uv.X; uvs[i * 2 + 1] = uv.Y;
					min = Vector3.Min(min, p);
					max = Vector3.Max(max, p);
				}

				var position = this.Accessor(this.BufferView(MemoryMarshal.AsBytes(positions.AsSpan()), ArrayBuffer), Float, vertices.Count, "VEC3", min, max);
				var normal = this.Accessor(this.BufferView(MemoryMarshal.AsBytes(normalData.AsSpan()), ArrayBuffer), Float, vertices.Count, "VEC3");
				var uv0 = this.Accessor(this.BufferView(MemoryMarshal.AsBytes(uvs.AsSpan()), ArrayBuffer), Float, vertices.Count, "VEC2");
				var index = this.Accessor(this.BufferView(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(indices)), ElementArrayBuffer), UnsignedInt, indices.Count, "SCALAR");

				// Skinned: the joints each vertex follows, and how much
				Int32? jointsAccessor = null, weightsAccessor = null;
				if (skeleton != null)
				{
					const Int32 n = ExportSkeleton.Influences;
					var joints = new UInt16[vertices.Count * n];
					var weights = new Single[vertices.Count * n];
					for (var i = 0; i < vertices.Count; i++)
					{
						Array.Copy(skeleton.VertexJoints, vertices[i] * n, joints, i * n, n);
						Array.Copy(skeleton.VertexWeights, vertices[i] * n, weights, i * n, n);
					}

					jointsAccessor = this.Accessor(this.BufferView(MemoryMarshal.AsBytes(joints.AsSpan()), ArrayBuffer), UnsignedShort, vertices.Count, "VEC4");
					weightsAccessor = this.Accessor(this.BufferView(MemoryMarshal.AsBytes(weights.AsSpan()), ArrayBuffer), Float, vertices.Count, "VEC4");
				}

				this._primitives.Add(w =>
				{
					w.WriteStartObject();
					w.WriteStartObject("attributes");
					w.WriteNumber("POSITION", position);
					w.WriteNumber("NORMAL", normal);
					w.WriteNumber("TEXCOORD_0", uv0);
					if (jointsAccessor is { } ja) w.WriteNumber("JOINTS_0", ja);
					if (weightsAccessor is { } wa) w.WriteNumber("WEIGHTS_0", wa);
					w.WriteEndObject();
					w.WriteNumber("indices", index);
					w.WriteNumber("material", material);
					w.WriteEndObject();
				});
			}

			/// <summary>
			/// CryEngine is Z-up, glTF Y-up (both right-handed): a quarter turn about X
			/// </summary>
			private static Vector3 ToYUp(Vector3 v) => new(v.X, v.Z, -v.Y);

			/// <summary>
			/// The same quarter turn as a row-vector matrix (p × ZUpToYUp = ToYUp(p)), and back
			/// </summary>
			private static readonly Matrix4x4 ZUpToYUp = new(1, 0, 0, 0, 0, 0, -1, 0, 0, 1, 0, 0, 0, 0, 0, 1);
			private static readonly Matrix4x4 YUpToZUp = Matrix4x4.Transpose(ZUpToYUp);

			private static Vector3 SrgbToLinear(Vector3 c)
			{
				static Single Channel(Single v) => v <= 0.04045f ? v / 12.92f : MathF.Pow((v + 0.055f) / 1.055f, 2.4f);
				return new Vector3(Channel(Math.Clamp(c.X, 0, 1)), Channel(Math.Clamp(c.Y, 0, 1)), Channel(Math.Clamp(c.Z, 0, 1)));
			}

			/// <summary>
			/// Writes the .glb, or the .gltf with its .bin and textures; returns the files written
			/// </summary>
			public IReadOnlyList<String> Write(String path)
			{
				var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
				var written = new List<String>();
				var binFile = this._name + ".bin";

				using var json = new MemoryStream();
				using (var w = new Utf8JsonWriter(json, new JsonWriterOptions { Indented = !this._binary }))
				{
					w.WriteStartObject();

					w.WriteStartObject("asset");
					w.WriteString("version", "2.0");
					w.WriteString("generator", "unp4k");
					w.WriteEndObject();

					if (this._lights.Count > 0)
					{
						w.WriteStartArray("extensionsUsed"); w.WriteStringValue("KHR_lights_punctual"); w.WriteEndArray();
						w.WriteStartObject("extensions"); w.WriteStartObject("KHR_lights_punctual");
						WriteArray(w, "lights", this._lights);
						w.WriteEndObject(); w.WriteEndObject();
					}

					w.WriteNumber("scene", 0);
					w.WriteStartArray("scenes"); w.WriteStartObject(); w.WriteStartArray("nodes");
					for (var n = 0; n < this._nodes.Count; n++) if (!this._nodes[n].IsChild) w.WriteNumberValue(n);
					w.WriteEndArray(); w.WriteEndObject(); w.WriteEndArray();

					w.WriteStartArray("nodes");
					foreach (var node in this._nodes)
					{
						var (nodeName, mesh, matrix, children) = (node.Name, node.Mesh, node.Matrix, node.Children);
						w.WriteStartObject();
						w.WriteString("name", nodeName);
						if (mesh is { } m) w.WriteNumber("mesh", m);
						if (node.Skin is { } skin) w.WriteNumber("skin", skin);

						if (node.Translation is { } translation && translation != Vector3.Zero)
						{
							w.WriteStartArray("translation"); w.WriteNumberValue(translation.X); w.WriteNumberValue(translation.Y); w.WriteNumberValue(translation.Z); w.WriteEndArray();
						}

						if (node.Rotation is { } rotation && !rotation.IsIdentity)
						{
							w.WriteStartArray("rotation"); w.WriteNumberValue(rotation.X); w.WriteNumberValue(rotation.Y); w.WriteNumberValue(rotation.Z); w.WriteNumberValue(rotation.W); w.WriteEndArray();
						}

						if (matrix is { } local && !local.IsIdentity)
						{
							// Turned into Y-up; a row-vector matrix's rows are glTF's column-major columns
							var yUp = YUpToZUp * local * ZUpToYUp;
							w.WriteStartArray("matrix");
							for (var r = 0; r < 4; r++) for (var c = 0; c < 4; c++) w.WriteNumberValue(yUp[r, c]);
							w.WriteEndArray();
						}

						if (children.Count > 0) { w.WriteStartArray("children"); foreach (var child in children) w.WriteNumberValue(child); w.WriteEndArray(); }
						if (node.Light is { } lightIndex)
						{
							w.WriteStartObject("extensions"); w.WriteStartObject("KHR_lights_punctual"); w.WriteNumber("light", lightIndex); w.WriteEndObject(); w.WriteEndObject();
						}

						w.WriteEndObject();
					}
					w.WriteEndArray();

					w.WriteStartArray("meshes");
					foreach (var (meshName, primitives) in this._meshes)
					{
						w.WriteStartObject();
						w.WriteString("name", meshName);
						w.WriteStartArray("primitives"); foreach (var p in primitives) p(w); w.WriteEndArray();
						w.WriteEndObject();
					}
					w.WriteEndArray();

					WriteArray(w, "materials", this._materials);
					WriteArray(w, "skins", this._skins);
					WriteArray(w, "animations", this._animations);

					if (this._images.Count > 0)
					{
						w.WriteStartArray("samplers");
						w.WriteStartObject(); w.WriteNumber("magFilter", 9729); w.WriteNumber("minFilter", 9987); w.WriteNumber("wrapS", 10497); w.WriteNumber("wrapT", 10497); w.WriteEndObject();
						w.WriteEndArray();

						WriteArray(w, "images", this._images);

						w.WriteStartArray("textures");
						for (var i = 0; i < this._images.Count; i++) { w.WriteStartObject(); w.WriteNumber("sampler", 0); w.WriteNumber("source", i); w.WriteEndObject(); }
						w.WriteEndArray();
					}

					WriteArray(w, "accessors", this._accessors);
					WriteArray(w, "bufferViews", this._bufferViews);

					w.WriteStartArray("buffers");
					w.WriteStartObject();
					w.WriteNumber("byteLength", this._buffer.Length);
					if (!this._binary) w.WriteString("uri", Uri.EscapeDataString(binFile));
					w.WriteEndObject();
					w.WriteEndArray();

					w.WriteEndObject();
				}

				if (this._binary)
				{
					WriteGlb(path, json, this._buffer);
					written.Add(path);
				}
				else
				{
					File.WriteAllBytes(path, json.ToArray());
					written.Add(path);

					var bin = Path.Combine(directory, binFile);
					using (var file = File.Create(bin)) this._buffer.WriteTo(file);
					written.Add(bin);

					foreach (var (relative, png) in this._externalImages)
					{
						var file = Path.Combine(directory, relative);
						Directory.CreateDirectory(Path.GetDirectoryName(file)!);
						File.WriteAllBytes(file, png);
						written.Add(file);
					}
				}

				return written;
			}

			private static void WriteArray(Utf8JsonWriter w, String name, List<Action<Utf8JsonWriter>> items)
			{
				if (items.Count == 0) return;
				w.WriteStartArray(name);
				foreach (var item in items) item(w);
				w.WriteEndArray();
			}

			/// <summary>
			/// Binary glTF: header, JSON chunk (space-padded), BIN chunk (zero-padded)
			/// </summary>
			private static void WriteGlb(String path, MemoryStream json, MemoryStream buffer)
			{
				var jsonLength = (Int32)((json.Length + 3) & ~3);
				var binLength = (Int32)((buffer.Length + 3) & ~3);

				using var file = File.Create(path);
				using var w = new BinaryWriter(file);

				w.Write(0x46546C67u); // "glTF"
				w.Write(2u);
				w.Write(12 + 8 + jsonLength + 8 + binLength);

				w.Write(jsonLength);
				w.Write(0x4E4F534Au); // "JSON"
				json.WriteTo(file);
				for (var i = json.Length; i < jsonLength; i++) w.Write((Byte)' ');

				w.Write(binLength);
				w.Write(0x004E4942u); // "BIN"
				buffer.WriteTo(file);
				for (var i = buffer.Length; i < binLength; i++) w.Write((Byte)0);
			}
		}

		#endregion
	}
}
