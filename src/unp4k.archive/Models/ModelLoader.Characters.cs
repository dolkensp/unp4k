using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Xml;
using unp4k.archive.Vfs;

namespace unp4k.archive.Models
{
	public static partial class ModelLoader
	{
		/// <summary>
		/// A character definition (.cdf) put together: the skeleton's own mesh if it has one, each skin
		/// attachment (already in place), and each bone attachment placed at its bone. A variant's
		/// material goes on the attachments it names (or the skins).
		/// </summary>
		private static LoadedModel LoadCharacter(VfsFile cdf, Int32 maxTextureSize, CancellationToken cancellationToken, Boolean usePalette, ModelVariant? variant)
		{
			var warnings = new List<String>();
			var root = TopRoot(cdf);
			var definition = LoadXml(cdf)?.DocumentElement ?? throw new InvalidDataException("Not a character definition");

			var dataForge = usePalette || variant != null ? OpenDataForge(root, warnings, cancellationToken) : null;
			var palette = PaletteFor(dataForge, cdf, variant, warnings);
			var variantMaterial = variant?.Material is { } material ? ResolveData(root, Path.ChangeExtension(material, ".mtl")) : null;

			var character = ReadCharacter(definition, root, palette, variantMaterial, variant, warnings, cancellationToken);
			var placed = character.Placed;

			if (placed.Count == 0) throw new InvalidDataException("This character has no parts to show");

			var (mesh, materials) = Merge(placed);
			LoadTextures(materials, root, maxTextureSize, warnings, cancellationToken);
			var rig = character.Skeleton is { } skeleton ? BuildRig(skeleton, placed, character.RigBones, mesh.Positions) : null;

			var (min, max, radius) = VisibleBounds(mesh, materials);
			return new LoadedModel
			{
				Mesh = mesh, Materials = materials, MaterialFile = null, Palette = palette, Warnings = warnings,
				VisibleMin = min, VisibleMax = max, VisibleRadius = radius, Source = cdf.FullPath, Variant = variant,
				PartCount = placed.Count, MaterialFiles = MaterialFilesOf(root, character.Parts),
				// The skeleton is part of the character even when it has no mesh of its own
				Parts = character.Files,
				Rig = rig,
			};
		}

		/// <summary>
		/// A character's parts, each with where it goes, and its skeleton
		/// </summary>
		/// <param name="Parts">Every part read (for the .mtl files they use)</param>
		/// <param name="Files">The skeleton and the part files</param>
		/// <param name="RigBones">For each placed part, the bone a rigid attachment rides on (-1 for the rest)</param>
		private sealed record Character(List<(Part Part, Matrix4x4 Transform)> Placed, IReadOnlyList<Part> Parts, IReadOnlyList<VfsFile> Files, IvoSkeleton? Skeleton, List<Int32> RigBones);

		/// <summary>
		/// Reads the parts a character definition puts together (see <see cref="LoadCharacter"/>)
		/// </summary>
		private static Character ReadCharacter(XmlElement definition, VfsFolder root, ModelPalette? palette, VfsFile? variantMaterial, ModelVariant? variant, List<String> warnings, CancellationToken cancellationToken)
		{
			var placed = new List<(Part Part, Matrix4x4 Transform)>();
			var rigBones = new List<Int32>(); // per placed part: the bone a rigid attachment rides on (-1 for the rest)
			var parts = new Dictionary<(String, String?), Part>(); // shared parts (a bullet on two bones) are read once
			IvoSkeleton? skeleton = null;
			VfsFile? skeletonFile = null;

			Part? Read(VfsFile file, VfsFile? mtl)
			{
				var key = (file.FullPath, mtl?.FullPath);
				if (parts.TryGetValue(key, out var part)) return part;

				try
				{
					return parts[key] = LoadPart(root, file, palette, mtl, warnings, cancellationToken);
				}
				catch (InvalidDataException ex)
				{
					warnings.Add($"{file.Name}: {ex.Message}");
					return null;
				}
			}

			// The skeleton: its bones place the bone attachments; it may have a mesh of its own too
			if (definition.SelectSingleNode("Model") is XmlElement model && ResolveData(root, model.GetAttribute("File")) is { } chr)
			{
				skeleton = IvoSkeleton.Read(chr.ReadAllBytes());
				skeletonFile = chr;

				try
				{
					var mtl = MaterialAttribute(root, model);
					placed.Add((LoadPart(root, chr, palette, mtl, warnings, cancellationToken), Matrix4x4.Identity));
					rigBones.Add(-1);
				}
				catch (InvalidDataException)
				{
					// Skeleton only
				}
			}

			var unsupported = 0;

			foreach (var attachment in definition.SelectNodes("AttachmentList/Attachment")!.OfType<XmlElement>())
			{
				cancellationToken.ThrowIfCancellationRequested();

				var type = attachment.GetAttribute("Type");
				if (type is not ("CA_SKIN" or "CA_BONE")) { unsupported++; continue; }

				var binding = attachment.GetAttribute("Binding");
				if (ResolveData(root, binding) is not { } file)
				{
					warnings.Add($"Attachment not found: {binding}");
					continue;
				}

				// The variant's material replaces the attachment's when it applies to it
				var name = attachment.GetAttribute("AName");
				var useVariant = variantMaterial != null && (variant!.MaterialAttachments is { } names ? names.Contains(name, StringComparer.OrdinalIgnoreCase) : type == "CA_SKIN");
				var mtl = useVariant ? variantMaterial : MaterialAttribute(root, attachment);

				var transform = Matrix4x4.Identity;
				var boneIndex = -1;

				if (type == "CA_BONE")
				{
					var boneName = attachment.GetAttribute("BoneName");
					if (skeleton?.Find(boneName) is not { } bone)
					{
						warnings.Add($"Bone not found for {name}: {boneName}");
						continue;
					}

					// Relative rotation is w,x,y,z; then the bone's place in the model
					var rotation = ParseQuaternion(attachment.GetAttribute("RelRotation"));
					var position = ParseColor(attachment.GetAttribute("RelPosition")) ?? Vector3.Zero;
					transform = Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(position) * bone.World;
					boneIndex = IndexOf(skeleton, boneName);
				}

				if (Read(file, mtl) is { } part)
				{
					placed.Add((part, transform));
					rigBones.Add(boneIndex);
				}
			}

			if (unsupported > 0) warnings.Add($"{unsupported} attachment(s) of other kinds not shown");

			return new Character(placed, parts.Values.Concat(placed.Select(p => p.Part)).Distinct().ToList(),
				placed.Select(p => p.Part.File).Prepend(skeletonFile).Where(f => f != null).Select(f => f!).Distinct().ToList(), skeleton, rigBones);
		}

		private static Int32 IndexOf(IvoSkeleton skeleton, String boneName)
		{
			for (var i = 0; i < skeleton.Bones.Count; i++) if (skeleton.Bones[i].Name.Equals(boneName, StringComparison.OrdinalIgnoreCase)) return i;
			return -1;
		}

		/// <summary>
		/// How the merged mesh follows the skeleton: skinned parts by their weights (their own bone
		/// list mapped to the skeleton by id), attachments with their bone. Vertex ranges follow
		/// <see cref="Merge"/>'s order.
		/// </summary>
		private static CharacterRig BuildRig(IvoSkeleton skeleton, List<(Part Part, Matrix4x4 Transform)> placed, List<Int32> rigBones, Vector3[] bind)
		{
			var parts = new List<RigPart>(placed.Count);
			var start = 0;
			var maps = new Dictionary<Part, Int32[]?>(ReferenceEqualityComparer.Instance);

			for (var i = 0; i < placed.Count; i++)
			{
				var (part, _) = placed[i];
				var count = part.Mesh.Positions.Length;

				Int32[]? map = null;
				if (rigBones[i] < 0 && part.Mesh.SkinInfluences > 0 && !maps.TryGetValue(part, out map))
				{
					// The skin's own bones, matched to the skeleton's by id
					try
					{
						map = part.File != null && IvoSkeleton.Read(part.File.ReadAllBytes()) is { } own ? IvoSkinning.MapBones(own, skeleton) : null;
					}
					catch (IOException)
					{
						map = null;
					}

					maps[part] = map;
				}

				parts.Add(new RigPart(start, count, map != null ? part.Mesh : null, map, rigBones[i]));
				start += count;
			}

			// Merge put each part's vertices in this order
			return new CharacterRig(skeleton, parts, bind);
		}

		private static VfsFile? MaterialAttribute(VfsFolder root, XmlElement element) =>
			element.GetAttribute("Material") is { Length: > 0 } path ? ResolveData(root, Path.ChangeExtension(path, ".mtl")) : null;

		private static Quaternion ParseQuaternion(String value)
		{
			var parts = value.Split(',');
			if (parts.Length != 4) return Quaternion.Identity;

			var v = parts.Select(p => Single.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : 0).ToArray();
			var q = new Quaternion(v[1], v[2], v[3], v[0]);
			return q.LengthSquared() > 1e-8f ? Quaternion.Normalize(q) : Quaternion.Identity;
		}

		/// <summary>
		/// One mesh from placed parts: vertices moved into place, indices and submeshes offset, each
		/// part's materials appended (once per distinct part). <paramref name="starts"/>, if given, gets
		/// where each placed part's vertices, indices and submeshes begin; <paramref name="nodes"/> are
		/// kept as the merged mesh's nodes.
		/// </summary>
		private static (IvoModel Mesh, List<ModelMaterial?> Materials) Merge(List<(Part Part, Matrix4x4 Transform)> placed, List<(Int32 Vertex, Int32 Index, Int32 Submesh)>? starts = null, IReadOnlyList<IvoNode>? nodes = null)
		{
			// (sized up front: a ship with its loadout runs to millions of vertices)
			var vertexCount = placed.Sum(p => p.Part.Mesh.Positions.Length);
			var positions = new List<Vector3>(vertexCount);
			var uvs = new List<Vector2>(vertexCount);
			var colors = new List<UInt32>(vertexCount);
			var indices = new List<Int32>(placed.Sum(p => p.Part.Mesh.Indices.Length));
			var submeshes = new List<IvoSubmesh>(placed.Sum(p => p.Part.Mesh.Submeshes.Length));
			var materials = new List<ModelMaterial?>();
			var materialBase = new Dictionary<Part, Int32>(ReferenceEqualityComparer.Instance);

			foreach (var (part, transform) in placed)
			{
				if (!materialBase.TryGetValue(part, out var firstMaterial))
				{
					materialBase[part] = firstMaterial = materials.Count;
					materials.AddRange(part.Materials);
				}

				var mesh = part.Mesh;
				var vertexBase = positions.Count;
				var indexBase = indices.Count;
				starts?.Add((vertexBase, indexBase, submeshes.Count));

				foreach (var p in mesh.Positions) positions.Add(transform.IsIdentity ? p : Vector3.Transform(p, transform));
				uvs.AddRange(mesh.Uvs);
				colors.AddRange(mesh.Colors);
				foreach (var index in mesh.Indices) indices.Add(index + vertexBase);

				foreach (var submesh in mesh.Submeshes)
				{
					// A submesh without a material stays without one
					var material = submesh.MaterialIndex < part.Materials.Count ? submesh.MaterialIndex + firstMaterial : Int32.MaxValue;
					submeshes.Add(submesh with { MaterialIndex = material, FirstIndex = submesh.FirstIndex + indexBase, FirstVertex = submesh.FirstVertex + vertexBase });
				}
			}

			var min = positions.Count > 0 ? positions.Aggregate(Vector3.Min) : Vector3.Zero;
			var max = positions.Count > 0 ? positions.Aggregate(Vector3.Max) : Vector3.Zero;
			return (new IvoModel(positions.ToArray(), uvs.ToArray(), colors.ToArray(), indices.ToArray(), submeshes.ToArray(), min, max, null) { Nodes = nodes ?? Array.Empty<IvoNode>() }, materials);
		}

		/// <summary>
		/// The .cdf files that attach this model (next to it, and up to two folders above)
		/// </summary>
		private static IEnumerable<VfsFile> CharacterDefinitionsUsing(VfsFile modelFile)
		{
			var model = StripData(modelFile.RelativePath);

			foreach (var (cdf, definition) in NearbyCharacterDefinitions(modelFile))
			{
				if (definition.SelectNodes("Model | AttachmentList/Attachment")!.OfType<XmlElement>()
					.Any(e => StripData(e.GetAttribute(e.Name == "Model" ? "File" : "Binding")).Equals(model, StringComparison.OrdinalIgnoreCase)))
				{
					yield return cdf;
				}
			}
		}

		/// <summary>
		/// The .cdf whose skeleton is this .chr
		/// </summary>
		private static VfsFile? CharacterFor(VfsFile chr)
		{
			var model = StripData(chr.RelativePath);

			return NearbyCharacterDefinitions(chr)
				.Where(c => c.Definition.SelectSingleNode("Model") is XmlElement m && StripData(m.GetAttribute("File")).Equals(model, StringComparison.OrdinalIgnoreCase))
				.Select(c => c.File)
				.FirstOrDefault();
		}

		private static IEnumerable<(VfsFile File, XmlElement Definition)> NearbyCharacterDefinitions(VfsFile modelFile)
		{
			var folder = modelFile.Parent;

			for (var level = 0; level < 3 && folder != null; level++, folder = folder.Parent)
			{
				foreach (var cdf in folder.Files.Where(f => f.Name.EndsWith(".cdf", StringComparison.OrdinalIgnoreCase)))
				{
					if (LoadXml(cdf)?.DocumentElement is { } definition) yield return (cdf, definition);
				}
			}
		}
	}
}
