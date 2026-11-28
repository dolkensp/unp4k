using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using unforge;
using unp4k.archive.Content;
using unp4k.archive.Vfs;

namespace unp4k.archive.Models
{
	/// <summary>
	/// What a submesh is drawn with: a texture (RGBA, top row first) and/or a colour
	/// </summary>
	public sealed class ModelMaterial
	{
		public String Name { get; init; } = String.Empty;
		public String Shader { get; init; } = String.Empty;

		/// <summary>
		/// Not drawn (NoDraw shader: proxies, placeholders)
		/// </summary>
		public Boolean Hidden { get; init; }

		public Vector3 Color { get; init; } = Vector3.One;

		/// <summary>
		/// Texels with alpha below this (0-255) are not drawn: alpha-tested materials and decals; 0 draws everything
		/// </summary>
		public Byte AlphaCutoff { get; init; }
		public String? TexturePath { get; init; }

		public UInt32[]? Texture { get; internal set; }
		public Int32 TextureWidth { get; internal set; }
		public Int32 TextureHeight { get; internal set; }
	}

	/// <summary>
	/// A ship/item paint scheme from the DataForge (TintPaletteTree): layers with PaletteTint 1-3
	/// take entries A-C; tint-palette glass takes the glass colour. Colours are sRGB.
	/// </summary>
	public sealed record ModelPalette(String RecordPath, Vector3 EntryA, Vector3 EntryB, Vector3 EntryC, Vector3? Glass)
	{
		public Vector3? Entry(Int32 slot) => slot switch { 1 => this.EntryA, 2 => this.EntryB, 3 => this.EntryC, _ => null };
	}

	/// <summary>
	/// A model with its materials and textures, ready to render
	/// </summary>
	public sealed class LoadedModel
	{
		public required IvoModel Mesh { get; init; }

		/// <summary>
		/// Materials by submesh material index (null where the .mtl has no such entry)
		/// </summary>
		public required IReadOnlyList<ModelMaterial?> Materials { get; init; }

		public String? MaterialFile { get; init; }

		/// <summary>
		/// The default paint scheme found for the model, if any
		/// </summary>
		public ModelPalette? Palette { get; init; }

		/// <summary>
		/// Notes about anything that could not be loaded (missing .mtl, textures)
		/// </summary>
		public required IReadOnlyList<String> Warnings { get; init; }

		public Int32 TriangleCount => this.Mesh.Indices.Length / 3;

		/// <summary>
		/// Bounds of the geometry that is drawn (the stored bounds also cover hidden parts)
		/// </summary>
		public Vector3 VisibleMin { get; init; }
		public Vector3 VisibleMax { get; init; }

		/// <summary>
		/// Radius of the drawn vertices around the centre of the visible bounds (frames tighter than the box)
		/// </summary>
		public Single VisibleRadius { get; init; }

		public ModelMaterial? MaterialFor(in IvoSubmesh submesh) => submesh.MaterialIndex >= 0 && submesh.MaterialIndex < this.Materials.Count ? this.Materials[submesh.MaterialIndex] : null;
	}

	public static class ModelLoader
	{
		/// <summary>
		/// Loads a .cgf/.cga/.skin/.chr with its mesh companion, materials and diffuse textures
		/// (decoded at up to <paramref name="maxTextureSize"/>)
		/// </summary>
		/// <param name="usePalette">Look up the model's default paint scheme in the archive's .dcb (mounting it if needed)</param>
		public static LoadedModel Load(VfsFile modelFile, Int32 maxTextureSize = 512, CancellationToken cancellationToken = default, Boolean usePalette = true)
		{
			var warnings = new List<String>();
			var meshFile = modelFile.Parent?.FindFile(IvoModel.MeshFileName(modelFile.Name));

			var modelBytes = modelFile.ReadAllBytes();
			var mesh = IvoModel.Read(modelBytes, meshFile != null ? meshFile.ReadAllBytes() : modelBytes);
			NormaliseIndices(mesh);

			cancellationToken.ThrowIfCancellationRequested();

			var root = TopRoot(modelFile);
			var palette = usePalette ? FindPalette(root, modelFile, warnings, cancellationToken) : null;
			IReadOnlyList<ModelMaterial?> materials = Array.Empty<ModelMaterial?>();
			String? materialFile = null;

			if (!String.IsNullOrEmpty(mesh.MaterialPath))
			{
				// Paths are relative to Data; a bare name is next to the model
				var mtlName = Path.ChangeExtension(mesh.MaterialPath, ".mtl");
				var mtl = ResolveData(root, mtlName) ?? modelFile.Parent?.FindFile(Path.GetFileName(mtlName));

				if (mtl == null)
				{
					warnings.Add($"Material not found: {mesh.MaterialPath}");
				}
				else
				{
					materialFile = mtl.FullPath;
					materials = ReadMaterials(mtl, root, palette, warnings);
				}
			}

			LoadTextures(materials, root, maxTextureSize, warnings, cancellationToken);

			var (min, max, radius) = VisibleBounds(mesh, materials);
			return new LoadedModel { Mesh = mesh, Materials = materials, MaterialFile = materialFile, Palette = palette, Warnings = warnings, VisibleMin = min, VisibleMax = max, VisibleRadius = radius };
		}

		private static (Vector3 Min, Vector3 Max, Single Radius) VisibleBounds(IvoModel mesh, IReadOnlyList<ModelMaterial?> materials)
		{
			var (min, max) = VisibleBox(mesh, materials);
			var center = (min + max) / 2;
			var radiusSquared = 0f;

			foreach (var submesh in mesh.Submeshes)
			{
				var material = submesh.MaterialIndex >= 0 && submesh.MaterialIndex < materials.Count ? materials[submesh.MaterialIndex] : null;
				if (material?.Hidden == true) continue;

				var end = Math.Min(mesh.Indices.Length, submesh.FirstIndex + submesh.IndexCount);
				for (var i = submesh.FirstIndex; i < end; i++)
				{
					var index = mesh.Indices[i];
					if ((UInt32)index < (UInt32)mesh.Positions.Length) radiusSquared = Math.Max(radiusSquared, Vector3.DistanceSquared(center, mesh.Positions[index]));
				}
			}

			return (min, max, radiusSquared > 0 ? MathF.Sqrt(radiusSquared) : Vector3.Distance(min, max) / 2);
		}

		private static (Vector3 Min, Vector3 Max) VisibleBox(IvoModel mesh, IReadOnlyList<ModelMaterial?> materials)
		{
			var min = new Vector3(Single.MaxValue);
			var max = new Vector3(Single.MinValue);

			foreach (var submesh in mesh.Submeshes)
			{
				var material = submesh.MaterialIndex >= 0 && submesh.MaterialIndex < materials.Count ? materials[submesh.MaterialIndex] : null;
				if (material?.Hidden == true) continue;

				var end = Math.Min(mesh.Indices.Length, submesh.FirstIndex + submesh.IndexCount);

				for (var i = submesh.FirstIndex; i < end; i++)
				{
					var index = mesh.Indices[i];
					if ((UInt32)index >= (UInt32)mesh.Positions.Length) continue;

					min = Vector3.Min(min, mesh.Positions[index]);
					max = Vector3.Max(max, mesh.Positions[index]);
				}
			}

			return min.X <= max.X ? (min, max) : (mesh.BoundsMin, mesh.BoundsMax);
		}

		/// <summary>
		/// Indices are global when they fit; otherwise they count from a base vertex. 16-bit indices
		/// in models with more than 65,536 vertices are relative to a running base that moves on when
		/// the next submeshes would not fit, and some models count from each submesh's first vertex.
		/// Either way the submesh's lowest index is its first vertex, which gives the offset.
		/// </summary>
		private static void NormaliseIndices(IvoModel mesh)
		{
			foreach (var submesh in mesh.Submeshes)
			{
				var end = Math.Min(mesh.Indices.Length, submesh.FirstIndex + submesh.IndexCount);
				if (end <= submesh.FirstIndex) continue;

				var span = mesh.Indices.AsSpan(submesh.FirstIndex, end - submesh.FirstIndex);
				var min = Int32.MaxValue;
				var max = Int32.MinValue;

				foreach (var index in span)
				{
					min = Math.Min(min, index);
					max = Math.Max(max, index);
				}

				var vertexEnd = submesh.FirstVertex + submesh.VertexCount;
				if (min >= submesh.FirstVertex && max < vertexEnd) continue;

				// Only rebase when the whole range then lands inside the submesh's vertices
				var offset = submesh.FirstVertex - min;
				if (max + offset >= vertexEnd || max + offset >= mesh.Positions.Length) continue;

				foreach (ref var index in span) index += offset;
			}
		}

		/// <summary>
		/// The outermost root (a model inside an opened .socpak still refers to Data paths in Data.p4k)
		/// </summary>
		private static VfsFolder TopRoot(VfsNode node)
		{
			var folder = node as VfsFolder ?? node.Parent!;
			while (folder.Parent != null) folder = folder.Parent;
			return folder;
		}

		/// <summary>
		/// Finds a path relative to the game's Data folder (with or without the "Data/" prefix)
		/// </summary>
		private static VfsFile? ResolveData(VfsFolder root, String path)
		{
			path = path.Replace('\\', '/').TrimStart('/');

			return root.ResolveAsync("Data/" + path).GetAwaiter().GetResult() as VfsFile
				?? root.ResolveAsync(path).GetAwaiter().GetResult() as VfsFile;
		}

		/// <summary>
		/// The default tint palette for a model, found by name so no scan of every record is needed:
		/// <list type="number">
		/// <item>the record <c>libs/foundry/records/tintpalettes/**/&lt;model name&gt;_default.xml</c></item>
		/// <item>else the entity record <c>libs/foundry/records/entities/**/&lt;model name&gt;.xml</c>, whose
		/// first <c>&lt;Geometry path&gt;</c> for this model is followed by its <c>&lt;Palette RootRecord&gt;</c></item>
		/// </list>
		/// </summary>
		private static ModelPalette? FindPalette(VfsFolder root, VfsFile modelFile, List<String> warnings, CancellationToken cancellationToken)
		{
			try
			{
				var dcb = (root.ResolveAsync("Data", cancellationToken).GetAwaiter().GetResult() as VfsFolder)?.Containers
					.FirstOrDefault(f => f.Name.EndsWith(".dcb", StringComparison.OrdinalIgnoreCase));
				if (dcb == null) return null;

				if (dcb.MountAsync(cancellationToken).GetAwaiter().GetResult() is not DataForgeFolder { DataForge: var dataForge }) return null;

				var name = Path.GetFileNameWithoutExtension(modelFile.Name);
				XmlElement? record = null;
				String? path = FindRecordPath(dataForge.PathToRecordMap.Keys, "libs/foundry/records/tintpalettes/", "/" + name + "_default.xml");

				if (path != null)
				{
					record = dataForge.ReadRecordByPathAsXml(path);
				}
				else if (FindRecordPath(dataForge.PathToRecordMap.Keys, "libs/foundry/records/entities/", "/" + name + ".xml") is { } entityPath
					&& dataForge.ReadRecordByPathAsXml(entityPath) is { } entity
					&& PaletteReference(entity, modelFile) is { } reference)
				{
					record = dataForge.ReadRecordByReferenceAsXml(new XmlDocument(), reference);
					path = record?.GetAttribute("__path") is { Length: > 0 } recordPath ? recordPath : entityPath;
				}

				if (record?.SelectSingleNode("root") is not XmlElement tree) return null;

				Vector3 Entry(String entry) => ByteColor(tree.SelectSingleNode(entry + "/tintColor") as XmlElement) ?? Vector3.One;
				return new ModelPalette(path!, Entry("entryA"), Entry("entryB"), Entry("entryC"), ByteColor(tree.SelectSingleNode("glassColor") as XmlElement));
			}
			catch (Exception ex) when (ex is IOException or InvalidDataException or XmlException)
			{
				warnings.Add($"Paint scheme not loaded: {ex.Message}");
				return null;
			}
		}

		private static String? FindRecordPath(IEnumerable<String> paths, String prefix, String suffix) =>
			paths.FirstOrDefault(p => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && p.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));

		/// <summary>
		/// The palette paired with this model's geometry in an entity record: the first
		/// <c>Palette</c> after a <c>Geometry</c> whose path is the model
		/// </summary>
		private static Guid? PaletteReference(XmlElement entity, VfsFile modelFile)
		{
			var model = modelFile.RelativePath.Replace('\\', '/');
			var matched = false;

			foreach (var element in entity.SelectNodes("//Geometry | //Palette")!.OfType<XmlElement>())
			{
				if (element.Name == "Geometry")
				{
					var path = element.GetAttribute("path").Replace('\\', '/');
					matched = path.Length > 0 && model.EndsWith(path, StringComparison.OrdinalIgnoreCase);
				}
				else if (matched && Guid.TryParse(element.GetAttribute("RootRecord"), out var reference) && reference != Guid.Empty)
				{
					return reference;
				}
			}

			return null;
		}

		private static Vector3? ByteColor(XmlElement? element) =>
			element != null && Byte.TryParse(element.GetAttribute("r"), out var r) && Byte.TryParse(element.GetAttribute("g"), out var g) && Byte.TryParse(element.GetAttribute("b"), out var b)
				? new Vector3(r, g, b) / 255 : null;

		private static List<ModelMaterial?> ReadMaterials(VfsFile mtl, VfsFolder root, ModelPalette? palette, List<String> warnings)
		{
			var document = LoadXml(mtl);
			var top = document?.DocumentElement;
			var materials = new List<ModelMaterial?>();

			if (top == null)
			{
				warnings.Add($"Could not read {mtl.Name}");
				return materials;
			}

			// A material file is either one material, or a list of sub-materials indexed by position
			var subMaterials = top.SelectSingleNode("SubMaterials")?.ChildNodes.OfType<XmlElement>().Where(e => e.Name == "Material").ToList();

			if (subMaterials == null || subMaterials.Count == 0) materials.Add(ToMaterial(top, root, palette, warnings));
			else materials.AddRange(subMaterials.Select(m => ToMaterial(m, root, palette, warnings)));

			return materials;
		}

		private static XmlDocument? LoadXml(VfsFile file)
		{
			try
			{
				var (text, _) = ContentInspector.ReadText(file);
				var document = new XmlDocument();
				document.LoadXml(text);
				return document;
			}
			catch (Exception ex) when (ex is XmlException or InvalidDataException or FormatException)
			{
				return null;
			}
		}

		private static ModelMaterial ToMaterial(XmlElement element, VfsFolder root, ModelPalette? palette, List<String> warnings)
		{
			var shader = element.GetAttribute("Shader");
			var texture = DiffuseTexture(element);
			var color = ParseColor(element.GetAttribute("Diffuse")) ?? Vector3.One;
			var srgbTint = Vector3.One;

			// Layered materials (common on ships) take their look from the first layer's material.
			// HardSurface's own TexSlot1 is a macro AO map, not a diffuse, so its layers always win.
			var hardSurface = shader.Equals("HardSurface", StringComparison.OrdinalIgnoreCase);
			if ((texture == null || hardSurface) && element.SelectSingleNode("MatLayers/Layer") is XmlElement layer && layer.GetAttribute("Path") is { Length: > 0 } layerPath)
			{
				var tint = ParseColor(layer.GetAttribute("TintColor")) ?? Vector3.One;

				// PaletteTint 1-3 takes the paint scheme's entry A-C instead of the layer's own tint
				// (sRGB, so applied after conversion)
				if (Int32.TryParse(layer.GetAttribute("PaletteTint"), out var slot) && palette?.Entry(slot) is { } paint)
				{
					srgbTint = paint;
					tint = Vector3.One;
				}

				var layerFile = ResolveData(root, Path.ChangeExtension(layerPath, ".mtl"));
				var layerMaterial = layerFile == null ? null : LoadXml(layerFile)?.DocumentElement;

				if (layerMaterial != null)
				{
					texture = DiffuseTexture(layerMaterial);
					color = (ParseColor(layerMaterial.GetAttribute("Diffuse")) ?? Vector3.One) * tint;
				}
				else
				{
					texture = null;
					color = tint;
				}
			}

			// Glass tinted by the paint scheme
			if (palette?.Glass is { } glass && shader.StartsWith("Glass", StringComparison.OrdinalIgnoreCase) && element.GetAttribute("StringGenMask").Contains("%USE_TINT_PALETTE", StringComparison.OrdinalIgnoreCase))
			{
				(color, srgbTint) = (Vector3.One, glass);
			}

			// Metals keep their colour in Specular (diffuse is black)
			if (Math.Max(color.X, Math.Max(color.Y, color.Z)) < 0.01f && ParseColor(element.GetAttribute("Specular")) is { } specular && Math.Max(specular.X, Math.Max(specular.Y, specular.Z)) > 0.25f)
			{
				color = specular;
			}

			// Alpha-tested materials give their threshold; decals are cut out at half opacity
			var alphaTest = Single.TryParse(element.GetAttribute("AlphaTest"), NumberStyles.Float, CultureInfo.InvariantCulture, out var test) ? test : 0;
			if (alphaTest <= 0 && element.GetAttribute("StringGenMask").Contains("%DECAL", StringComparison.OrdinalIgnoreCase)) alphaTest = 0.5f;

			return new ModelMaterial
			{
				Name = element.GetAttribute("Name"),
				Shader = shader,
				AlphaCutoff = (Byte)Math.Clamp(alphaTest * 255, 0, 255),
				// Mesh decals without a diffuse map (stencils, paint masks) would draw as solid overlays
				Hidden = shader.Equals("NoDraw", StringComparison.OrdinalIgnoreCase) || (texture == null && shader.Equals("MeshDecal", StringComparison.OrdinalIgnoreCase)),
				Color = LinearToSrgb(color) * srgbTint,
				TexturePath = texture,
			};
		}

		/// <summary>
		/// Material colours are linear; textures and the screen are sRGB
		/// </summary>
		private static Vector3 LinearToSrgb(Vector3 c)
		{
			static Single Channel(Single v) => v <= 0.0031308f ? v * 12.92f : 1.055f * MathF.Pow(v, 1 / 2.4f) - 0.055f;
			return new Vector3(Channel(Math.Clamp(c.X, 0, 1)), Channel(Math.Clamp(c.Y, 0, 1)), Channel(Math.Clamp(c.Z, 0, 1)));
		}

		private static String? DiffuseTexture(XmlElement material)
		{
			foreach (var texture in material.SelectNodes("Textures/Texture")!.OfType<XmlElement>())
			{
				var map = texture.GetAttribute("Map");
				if (map.Equals("TexSlot1", StringComparison.OrdinalIgnoreCase) || map.Equals("Diffuse", StringComparison.OrdinalIgnoreCase))
				{
					// "$RenderToTexture", "$TintPaletteDecal" and the like are made at runtime, not files
					var file = texture.GetAttribute("File");
					return file.StartsWith('$') ? null : file;
				}
			}

			return null;
		}

		private static Vector3? ParseColor(String value)
		{
			var parts = value.Split(',');
			if (parts.Length < 3) return null;

			return Single.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var r)
				&& Single.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var g)
				&& Single.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var b)
				? new Vector3(r, g, b) : null;
		}

		/// <summary>
		/// Decodes each distinct diffuse texture once, in parallel
		/// </summary>
		private static void LoadTextures(IReadOnlyList<ModelMaterial?> materials, VfsFolder root, Int32 maxSize, List<String> warnings, CancellationToken cancellationToken)
		{
			var paths = materials.Where(m => m is { Hidden: false, TexturePath: not null }).Select(m => m!.TexturePath!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
			var decoded = new ConcurrentDictionary<String, DdsImage?>(StringComparer.OrdinalIgnoreCase);
			var missing = new ConcurrentBag<String>();

			Parallel.ForEach(paths, new ParallelOptions { CancellationToken = cancellationToken }, path =>
			{
				try
				{
					var file = ResolveData(root, Path.ChangeExtension(path, ".dds"));
					decoded[path] = file == null ? null : DdsDecoder.Decode(file, maxSize);
					if (file == null) missing.Add(path);
				}
				catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or IOException)
				{
					decoded[path] = null;
					missing.Add(path);
				}
			});

			foreach (var material in materials)
			{
				if (material?.TexturePath == null || !decoded.TryGetValue(material.TexturePath, out var image) || image == null) continue;

				material.Texture = new UInt32[image.Width * image.Height];
				Buffer.BlockCopy(image.Rgba, 0, material.Texture, 0, image.Rgba.Length);
				material.TextureWidth = image.Width;
				material.TextureHeight = image.Height;
			}

			if (!missing.IsEmpty) warnings.Add($"{missing.Count} texture(s) could not be loaded");
		}
	}
}
