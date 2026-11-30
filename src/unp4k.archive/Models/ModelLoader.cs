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
	/// <summary>
	/// A texture slot of a material: TexSlot1 (diffuse), TexSlot2 (normal), ...
	/// </summary>
	/// <param name="Found">Whether the .dds is in the archive (null when not checked)</param>
	public sealed record MaterialTexture(String Map, String File, Boolean? Found);

	/// <summary>
	/// A layer of a layered material (MatLayers): its own .mtl, tinted
	/// </summary>
	/// <param name="Tint">sRGB tint (the palette colour when <paramref name="PaletteSlot"/> applies)</param>
	/// <param name="PaletteSlot">PaletteTint: 1-3 select the paint scheme's entry A-C; 0 none</param>
	public sealed record MaterialLayer(String Name, String Path, Vector3 Tint, Int32 PaletteSlot);

	public sealed class ModelMaterial
	{
		public String Name { get; init; } = String.Empty;
		public String Shader { get; init; } = String.Empty;

		/// <summary>
		/// Position in the .mtl's SubMaterials (what submeshes refer to)
		/// </summary>
		public Int32 Index { get; init; }

		/// <summary>
		/// Shader options from StringGenMask (DECAL, NORMAL_MAP, ...)
		/// </summary>
		public IReadOnlyList<String> Flags { get; init; } = Array.Empty<String>();

		public String SurfaceType { get; init; } = String.Empty;
		public IReadOnlyList<MaterialTexture> Textures { get; internal set; } = Array.Empty<MaterialTexture>();
		public IReadOnlyList<MaterialLayer> Layers { get; init; } = Array.Empty<MaterialLayer>();

		/// <summary>
		/// The paint scheme entry (1-3) the colour came from, or 0
		/// </summary>
		public Int32 PaletteSlot { get; init; }

		/// <summary>
		/// How many times the texture repeats across the UVs (a layer's UVTiling)
		/// </summary>
		public Single UvTiling { get; init; } = 1;

		/// <summary>
		/// See-through (Glass shaders): drawn blended after everything else
		/// </summary>
		public Boolean IsGlass => this.Shader.StartsWith("Glass", StringComparison.OrdinalIgnoreCase);

		/// <summary>
		/// Laid over other surfaces (decal flag, mesh decals): drawn blended, by texture alpha, on top
		/// </summary>
		public Boolean IsDecal => this.Shader.Equals("MeshDecal", StringComparison.OrdinalIgnoreCase) || this.Flags.Any(f => f.Equals("DECAL", StringComparison.OrdinalIgnoreCase));

		/// <summary>
		/// Not drawn (NoDraw shader: proxies, placeholders)
		/// </summary>
		public Boolean Hidden { get; init; }

		/// <summary>
		/// How opaque it is (the .mtl's Opacity, 0-1): below 1, CryEngine blends it over what is behind
		/// </summary>
		public Single Opacity { get; init; } = 1;

		/// <summary>
		/// How much it glows (the .mtl's Glow)
		/// </summary>
		public Single Glow { get; init; }

		/// <summary>
		/// A hologram or UI surface (UIMesh shader: holo globes, displays): it gives light rather than
		/// taking it, added over what is behind it
		/// </summary>
		public Boolean IsHologram => this.Shader.Equals("UIMesh", StringComparison.OrdinalIgnoreCase);

		/// <summary>
		/// See-through by its opacity (not glass or a decal, which blend their own way): drawn blended
		/// </summary>
		public Boolean IsTranslucent => !this.IsGlass && !this.IsDecal && !this.IsHologram && this.Opacity < 0.995f;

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
	/// The materials of a .mtl file, by SubMaterials position
	/// </summary>
	public sealed record MaterialLibrary(String Path, IReadOnlyList<ModelMaterial?> Materials, ModelPalette? Palette, IReadOnlyList<String> Warnings);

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
		/// The file this was loaded from (a model, or a .cdf for a character)
		/// </summary>
		public String? Source { get; init; }

		/// <summary>
		/// The livery or paint it was loaded with (null for the default)
		/// </summary>
		public ModelVariant? Variant { get; init; }

		/// <summary>
		/// Every .mtl the model's materials came from (each part's, and their layers')
		/// </summary>
		public IReadOnlyList<VfsFile> MaterialFiles { get; init; } = Array.Empty<VfsFile>();

		/// <summary>
		/// The model files put together, for a character (.cdf): its skeleton and attachments
		/// </summary>
		public IReadOnlyList<VfsFile> Parts { get; init; } = Array.Empty<VfsFile>();

		/// <summary>
		/// How many parts were put together (a character's attachments); 1 for a single model
		/// </summary>
		public Int32 PartCount { get; init; } = 1;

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

		/// <summary>
		/// How the mesh moves with its skeleton, for a character with one (null otherwise)
		/// </summary>
		public CharacterRig? Rig { get; init; }

		/// <summary>
		/// The model with its vertices moved (a frame of an animation): materials, textures and indices
		/// are shared, so a renderer only needs the new vertices
		/// </summary>
		public LoadedModel WithPositions(Vector3[] positions) => new()
		{
			Mesh = this.Mesh.WithPositions(positions), Materials = this.Materials, MaterialFile = this.MaterialFile, Source = this.Source,
			Variant = this.Variant, MaterialFiles = this.MaterialFiles, Parts = this.Parts, PartCount = this.PartCount, Palette = this.Palette,
			Warnings = this.Warnings, VisibleMin = this.VisibleMin, VisibleMax = this.VisibleMax, VisibleRadius = this.VisibleRadius, Rig = this.Rig,
			Loadout = this.Loadout, Attachments = this.Attachments, Lights = this.Lights,
		};

		/// <summary>
		/// The lights of the model's interiors, when loaded with them, in the model's space
		/// </summary>
		public IReadOnlyList<PlacedLight> Lights { get; init; } = Array.Empty<PlacedLight>();

		/// <summary>
		/// The default loadout found for the model, when loaded with it (null otherwise, or if none was found)
		/// </summary>
		public Loadout? Loadout { get; init; }

		/// <summary>
		/// The items put on the model by its loadout, parents before their children. Each has its own
		/// range of the mesh's vertices, indices and submeshes (children's are separate from their
		/// parent's), so an item can be moved on its own: its vertices are in place by
		/// <see cref="ModelAttachment.World"/>, and a new world transform is <c>Local × the parent's</c>.
		/// The base model's own geometry comes first, before every attachment's.
		/// </summary>
		public IReadOnlyList<ModelAttachment> Attachments { get; init; } = Array.Empty<ModelAttachment>();

		public ModelMaterial? MaterialFor(in IvoSubmesh submesh) => submesh.MaterialIndex >= 0 && submesh.MaterialIndex < this.Materials.Count ? this.Materials[submesh.MaterialIndex] : null;
	}

	public static partial class ModelLoader
	{
		/// <summary>
		/// Loads a .cgf/.cga/.skin/.chr with its mesh companion, materials and diffuse textures
		/// (decoded at up to <paramref name="maxTextureSize"/>)
		/// </summary>
		/// <param name="usePalette">Look up the model's default paint scheme in the archive's .dcb (mounting it if needed)</param>
		/// <param name="includeLoadout">Put the items of the model's default loadout (thrusters, seats, guns...) on it
		/// at their hardpoints (models, not character definitions); see <see cref="LoadedModel.Attachments"/></param>
		/// <param name="records">Where entity records are read from for the loadout (default: the archive's .dcb)</param>
		public static LoadedModel Load(VfsFile modelFile, Int32 maxTextureSize = 512, CancellationToken cancellationToken = default, Boolean usePalette = true, ModelVariant? variant = null,
			Boolean includeLoadout = false, EntityRecordSource? records = null, Boolean includeInteriors = false, String? loadoutEntity = null)
		{
			// A character definition: its skeleton's parts put together
			if (modelFile.Name.EndsWith(".cdf", StringComparison.OrdinalIgnoreCase)) return LoadCharacter(modelFile, maxTextureSize, cancellationToken, usePalette, variant);

			// Wavefront OBJ (holoviewer ships): geometry only, drawn in grey
			if (modelFile.Name.EndsWith(".obj", StringComparison.OrdinalIgnoreCase))
			{
				var obj = ObjModel.Read(modelFile.ReadAllBytes());
				var (objMin, objMax, objRadius) = VisibleBounds(obj, Array.Empty<ModelMaterial?>());
				return new LoadedModel
				{
					Mesh = obj, Materials = Array.Empty<ModelMaterial?>(), Warnings = new[] { "OBJ: geometry only (no materials)" },
					VisibleMin = objMin, VisibleMax = objMax, VisibleRadius = objRadius, Source = modelFile.FullPath,
				};
			}

			var warnings = new List<String>();
			var root = TopRoot(modelFile);
			var dataForge = usePalette || variant != null || ((includeLoadout || includeInteriors) && records == null) ? OpenDataForge(root, warnings, cancellationToken) : null;
			var palette = usePalette || variant != null ? PaletteFor(dataForge, modelFile, variant, warnings) : null;
			var materialOverride = variant?.Material is { } material ? ResolveData(root, Path.ChangeExtension(material, ".mtl")) : null;

			Part part;

			try
			{
				part = LoadPart(root, modelFile, palette, materialOverride, warnings, cancellationToken);
			}
			catch (InvalidDataException) when (modelFile.Name.EndsWith(".chr", StringComparison.OrdinalIgnoreCase) && CharacterFor(modelFile) is { } cdf)
			{
				// A skeleton has no mesh of its own: show the character it belongs to
				return LoadCharacter(cdf, maxTextureSize, cancellationToken, usePalette, variant);
			}

			if (includeLoadout || includeInteriors) records ??= dataForge != null ? EntityRecordSource.FromDataForge(dataForge) : null;

			LoadedModel? result = null;
			if (includeLoadout)
			{
				var loadout = records != null ? FindLoadout(records, modelFile, variant, cancellationToken, loadoutEntity) : null;

				if (loadout != null) result = WithLoadout(modelFile, root, part, palette, variant, loadout, records!, maxTextureSize, warnings, cancellationToken);
				else warnings.Add(records == null ? "Loadout not loaded: no game database" : "No default loadout found for this model");
			}

			if (result == null)
			{
				LoadTextures(part.Materials, root, maxTextureSize, warnings, cancellationToken);

				var (min, max, radius) = VisibleBounds(part.Mesh, part.Materials);
				result = new LoadedModel
				{
					Mesh = part.Mesh, Materials = part.Materials, MaterialFile = part.MaterialFile?.FullPath, Palette = palette, Warnings = warnings,
					VisibleMin = min, VisibleMax = max, VisibleRadius = radius, Source = modelFile.FullPath, Variant = variant,
					MaterialFiles = MaterialFilesOf(root, new[] { part }),
					// A model with moving parts (canopies, doors, gear) moves them with its nodes
					Rig = NodeRig(part.Mesh),
				};
			}

			if (includeInteriors)
			{
				if (records != null) result = WithInteriors(result, modelFile, root, records, variant, maxTextureSize, warnings, cancellationToken, loadoutEntity);
				else warnings.Add("Interiors not loaded: no game database");
			}

			return result;
		}

		[System.Text.RegularExpressions.GeneratedRegex(@"^(?<base>.+)_lod\d+(?<ext>\.(cgf|cga|skin|chr))$", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
		private static partial System.Text.RegularExpressions.Regex LevelOfDetailName();

		/// <summary>
		/// For a level of detail (x_lod1.cga), the base model beside it (x.cga)
		/// </summary>
		internal static VfsFile? LevelOfDetailBase(VfsFile modelFile) =>
			LevelOfDetailName().Match(modelFile.Name) is { Success: true } lod
				? modelFile.Parent?.FindFile(lod.Groups["base"].Value + lod.Groups["ext"].Value)
				: null;

		/// <summary>
		/// The parts' .mtl files and the layer .mtl files their materials use
		/// </summary>
		private static List<VfsFile> MaterialFilesOf(VfsFolder root, IEnumerable<Part> parts)
		{
			var files = new List<VfsFile>();

			foreach (var part in parts)
			{
				if (part.MaterialFile != null) files.Add(part.MaterialFile);

				foreach (var layer in part.Materials.Where(m => m != null).SelectMany(m => m!.Layers))
				{
					if (ResolveData(root, Path.ChangeExtension(layer.Path, ".mtl")) is { } file) files.Add(file);
				}
			}

			return files.DistinctBy(f => f.FullPath, StringComparer.OrdinalIgnoreCase).ToList();
		}

		/// <summary>
		/// A model's mesh and materials (textures not yet loaded)
		/// </summary>
		private sealed record Part(IvoModel Mesh, List<ModelMaterial?> Materials, VfsFile? MaterialFile)
		{
			/// <summary>
			/// The model file it was read from
			/// </summary>
			public VfsFile? File { get; init; }
		}

		/// <summary>
		/// Reads a model and finds its materials: <paramref name="materialOverride"/> if given, else the
		/// model's own .mtl, else the one a .cdf gives it, else a .mtl of that name nearby
		/// </summary>
		private static Part LoadPart(VfsFolder root, VfsFile modelFile, ModelPalette? palette, VfsFile? materialOverride, List<String> warnings, CancellationToken cancellationToken)
		{
			var meshFile = modelFile.Parent?.FindFile(IvoModel.MeshFileName(modelFile.Name));

			// A level of detail (x_lod1.cga) has only its mesh: the material path and the nodes that
			// place its parts are in the base model (x.cga)
			var baseModel = LevelOfDetailBase(modelFile);
			var modelBytes = (baseModel ?? modelFile).ReadAllBytes();
			var mesh = IvoModel.Read(modelBytes, meshFile != null ? meshFile.ReadAllBytes() : modelFile.ReadAllBytes());
			NormaliseIndices(mesh);

			cancellationToken.ThrowIfCancellationRequested();

			// Paths are relative to Data; a bare name is next to the model. Skins and characters often
			// name a material that is not a file: the .cdf that attaches them says which .mtl to use.
			var mtl = materialOverride;

			if (mtl == null && !String.IsNullOrEmpty(mesh.MaterialPath))
			{
				var mtlName = Path.ChangeExtension(mesh.MaterialPath, ".mtl");
				mtl = ResolveData(root, mtlName) ?? modelFile.Parent?.FindFile(Path.GetFileName(mtlName));
			}

			mtl ??= MaterialFromCharacterDefinition(root, baseModel ?? modelFile);

			// Last resort: a .mtl of that name anywhere (armour and clothing keep theirs in variant
			// folders), the one sharing most of the model's path
			if (mtl == null && !String.IsNullOrEmpty(mesh.MaterialPath)) mtl = FindByName(root, Path.GetFileName(Path.ChangeExtension(mesh.MaterialPath, ".mtl")), modelFile, cancellationToken);

			if (mtl == null)
			{
				if (!String.IsNullOrEmpty(mesh.MaterialPath)) warnings.Add($"Material not found: {mesh.MaterialPath}");
				return new Part(mesh, new List<ModelMaterial?>(), null) { File = modelFile };
			}

			return new Part(mesh, ReadMaterials(mtl, root, palette, warnings), mtl) { File = modelFile };
		}

		/// <summary>
		/// Loads a .mtl on its own: each material with its diffuse texture (decoded at up to
		/// <paramref name="maxTextureSize"/>), and whether each texture slot's file is in the archive.
		/// The paint scheme is looked up by the .mtl's name, as for a model of the same name.
		/// </summary>
		public static MaterialLibrary LoadMaterials(VfsFile mtl, Int32 maxTextureSize = 256, CancellationToken cancellationToken = default, Boolean usePalette = true)
		{
			var warnings = new List<String>();
			var root = TopRoot(mtl);
			var palette = usePalette ? PaletteFor(OpenDataForge(root, warnings, cancellationToken), mtl, null, warnings) : null;
			var materials = ReadMaterials(mtl, root, palette, warnings);

			cancellationToken.ThrowIfCancellationRequested();
			LoadTextures(materials, root, maxTextureSize, warnings, cancellationToken);

			// Mark which texture slots exist (runtime "$" textures are not files)
			foreach (var material in materials)
			{
				if (material == null) continue;
				material.Textures = material.Textures.Select(t => t with { Found = t.File.StartsWith('$') ? null : ResolveData(root, Path.ChangeExtension(t.File, ".dds")) != null }).ToList();
			}

			return new MaterialLibrary(mtl.FullPath, materials, palette, warnings);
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
		/// The material a character definition (.cdf) gives this model: an attachment whose Binding is
		/// the model, or the .cdf's own Model. The .cdf files next to the model are checked, then
		/// those up to two folders above.
		/// </summary>
		private static VfsFile? MaterialFromCharacterDefinition(VfsFolder root, VfsFile modelFile)
		{
			var model = StripData(modelFile.RelativePath);
			var folder = modelFile.Parent;

			for (var level = 0; level < 3 && folder != null; level++, folder = folder.Parent)
			{
				foreach (var cdf in folder.Files.Where(f => f.Name.EndsWith(".cdf", StringComparison.OrdinalIgnoreCase)))
				{
					var definition = LoadXml(cdf)?.DocumentElement;
					if (definition == null) continue;

					foreach (var element in definition.SelectNodes("Model | AttachmentList/Attachment")!.OfType<XmlElement>())
					{
						var binding = StripData(element.GetAttribute(element.Name == "Model" ? "File" : "Binding"));
						var material = element.GetAttribute("Material");

						if (material.Length > 0 && binding.Equals(model, StringComparison.OrdinalIgnoreCase) && ResolveData(root, Path.ChangeExtension(material, ".mtl")) is { } mtl)
						{
							return mtl;
						}
					}
				}
			}

			return null;
		}

		private static VfsFile? FindByName(VfsFolder root, String name, VfsFile near, CancellationToken cancellationToken)
		{
			var path = near.RelativePath;

			return VfsSearch.Search(root, name, cancellationToken)
				.Where(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
				.Take(64)
				.OrderByDescending(f => CommonPrefix(f.RelativePath, path))
				.FirstOrDefault();

			static Int32 CommonPrefix(String a, String b)
			{
				var length = Math.Min(a.Length, b.Length);
				var i = 0;
				while (i < length && Char.ToLowerInvariant(a[i]) == Char.ToLowerInvariant(b[i])) i++;
				return i;
			}
		}

		/// <summary>
		/// A path relative to Data, with forward slashes
		/// </summary>
		private static String StripData(String path)
		{
			path = path.Replace('\\', '/').TrimStart('/');
			return path.StartsWith("Data/", StringComparison.OrdinalIgnoreCase) ? path[5..] : path;
		}

		/// <summary>
		/// The outermost root (a model inside an opened .socpak still refers to Data paths in Data.p4k)
		/// </summary>
		public static VfsFolder TopRoot(VfsNode node)
		{
			var folder = node as VfsFolder ?? node.Parent!;
			while (folder.Parent != null) folder = folder.Parent;
			return folder;
		}

		/// <summary>
		/// Finds a path relative to the game's Data folder (with or without the "Data/" prefix)
		/// </summary>
		internal static VfsFile? ResolveData(VfsFolder root, String path)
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
		/// <summary>
		/// The archive's DataForge (its .dcb, opened once and then shared), or null if it has none
		/// </summary>
		private static DataForge? OpenDataForge(VfsFolder root, List<String> warnings, CancellationToken cancellationToken)
		{
			try
			{
				var dcb = (root.ResolveAsync("Data", cancellationToken).GetAwaiter().GetResult() as VfsFolder)?.Containers
					.FirstOrDefault(f => f.Name.EndsWith(".dcb", StringComparison.OrdinalIgnoreCase));

				return dcb?.MountAsync(cancellationToken).GetAwaiter().GetResult() is DataForgeFolder { DataForge: var dataForge } ? dataForge : null;
			}
			catch (Exception ex) when (ex is IOException or InvalidDataException)
			{
				warnings.Add($"Game database not opened: {ex.Message}");
				return null;
			}
		}

		/// <summary>
		/// The variant's palette, else the model's default one
		/// </summary>
		private static ModelPalette? PaletteFor(DataForge? dataForge, VfsFile modelFile, ModelVariant? variant, List<String> warnings)
		{
			if (dataForge == null) return null;

			try
			{
				if (variant?.Palette is { } reference) return ReadPalette(dataForge, reference);
				return FindPalette(dataForge, modelFile);
			}
			catch (Exception ex) when (ex is IOException or InvalidDataException or XmlException)
			{
				warnings.Add($"Paint scheme not loaded: {ex.Message}");
				return null;
			}
		}

		private static ModelPalette? FindPalette(DataForge dataForge, VfsFile modelFile)
		{
			// The model's name, then without trailing parts ("anvl_carrack_ext" -> "anvl_carrack"),
			// so pieces of a ship (cockpit, exterior .mtl) find the ship's palette
			foreach (var name in NameCandidates(Path.GetFileNameWithoutExtension(modelFile.Name)))
			{
				if (FindRecordPath(dataForge.PathToRecordMap.Keys, "libs/foundry/records/tintpalettes/", "/" + name + "_default.xml") is { } path)
				{
					return ToPalette(dataForge.ReadRecordByPathAsXml(path), path);
				}

				if (FindRecordPath(dataForge.PathToRecordMap.Keys, "libs/foundry/records/entities/", "/" + name + ".xml") is { } entityPath
					&& dataForge.ReadRecordByPathAsXml(entityPath) is { } entity
					&& PaletteReference(entity, modelFile) is { } reference)
				{
					return ReadPalette(dataForge, reference);
				}
			}

			return null;
		}

		internal static ModelPalette? ReadPalette(DataForge dataForge, Guid reference)
		{
			var record = dataForge.ReadRecordByReferenceAsXml(new XmlDocument(), reference);
			return ToPalette(record, record?.GetAttribute("__path") ?? reference.ToString());
		}

		private static ModelPalette? ToPalette(XmlElement? record, String path)
		{
			if (record?.SelectSingleNode("root") is not XmlElement tree) return null;

			Vector3 Entry(String entry) => ByteColor(tree.SelectSingleNode(entry + "/tintColor") as XmlElement) ?? Vector3.One;
			return new ModelPalette(path, Entry("entryA"), Entry("entryB"), Entry("entryC"), ByteColor(tree.SelectSingleNode("glassColor") as XmlElement));
		}

		/// <summary>
		/// A name, then with its last "_part" removed, down to two parts ("anvl_carrack")
		/// </summary>
		private static IEnumerable<String> NameCandidates(String name)
		{
			yield return name;

			for (var cut = name.LastIndexOf('_'); cut > 0 && name.IndexOf('_') < cut; cut = name.LastIndexOf('_', cut - 1))
			{
				yield return name[..cut];
			}
		}

		private static String? FindRecordPath(IEnumerable<String> paths, String prefix, String suffix) =>
			paths.FirstOrDefault(p => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && p.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));

		/// <summary>
		/// The palette paired with this model's geometry in an entity record: the first
		/// <c>Palette</c> after a <c>Geometry</c> whose path is the model, else the entity's first palette
		/// </summary>
		private static Guid? PaletteReference(XmlElement entity, VfsFile modelFile)
		{
			var model = Path.ChangeExtension(modelFile.RelativePath.Replace('\\', '/'), null);
			var matched = false;
			Guid? first = null;

			foreach (var element in entity.SelectNodes("//Geometry | //Palette")!.OfType<XmlElement>())
			{
				if (element.Name == "Geometry")
				{
					// Compared without extensions, so a .mtl named like the model matches too
					var path = Path.ChangeExtension(element.GetAttribute("path").Replace('\\', '/'), null);
					matched = path.Length > 0 && model.EndsWith(path, StringComparison.OrdinalIgnoreCase);
				}
				else if (Guid.TryParse(element.GetAttribute("RootRecord"), out var reference) && reference != Guid.Empty)
				{
					if (matched) return reference;
					first ??= reference;
				}
			}

			// A piece of the entity (an exterior .mtl, a cockpit): its default palette is the first
			return first;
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

			if (subMaterials == null || subMaterials.Count == 0) materials.Add(ToMaterial(top, 0, root, palette, warnings));
			else materials.AddRange(subMaterials.Select((m, i) => ToMaterial(m, i, root, palette, warnings)));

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

		private static ModelMaterial ToMaterial(XmlElement element, Int32 index, VfsFolder root, ModelPalette? palette, List<String> warnings)
		{
			var paletteSlot = 0;
			var uvTiling = 1f;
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
					paletteSlot = slot;
					tint = Vector3.One;
				}

				// Layers tile their texture across the surface
				if (Single.TryParse(layer.GetAttribute("UVTiling"), NumberStyles.Float, CultureInfo.InvariantCulture, out var tiling) && tiling > 0) uvTiling = tiling;

				var layerFile = ResolveData(root, Path.ChangeExtension(layerPath, ".mtl"));
				var layerMaterial = layerFile == null ? null : LoadXml(layerFile)?.DocumentElement;

				if (layerMaterial != null)
				{
					texture = DiffuseTexture(layerMaterial);
					var layerColor = ParseColor(layerMaterial.GetAttribute("Diffuse")) ?? Vector3.One;

					// Metal layers keep their colour in Specular (diffuse is black)
					if (Math.Max(layerColor.X, Math.Max(layerColor.Y, layerColor.Z)) < 0.01f && ParseColor(layerMaterial.GetAttribute("Specular")) is { } layerSpecular && Math.Max(layerSpecular.X, Math.Max(layerSpecular.Y, layerSpecular.Z)) > 0.05f)
					{
						layerColor = layerSpecular;
					}

					color = layerColor * tint;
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
				Index = index,
				Flags = element.GetAttribute("StringGenMask").Split('%', StringSplitOptions.RemoveEmptyEntries),
				SurfaceType = element.GetAttribute("SurfaceType"),
				Textures = element.SelectNodes("Textures/Texture")!.OfType<XmlElement>().Select(t => new MaterialTexture(t.GetAttribute("Map"), t.GetAttribute("File"), null)).ToList(),
				Layers = element.SelectNodes("MatLayers/Layer")!.OfType<XmlElement>().Select(l =>
				{
					var slot = Int32.TryParse(l.GetAttribute("PaletteTint"), out var s) ? s : 0;
					var tint = palette?.Entry(slot) ?? LinearToSrgb(ParseColor(l.GetAttribute("TintColor")) ?? Vector3.One);
					return new MaterialLayer(l.GetAttribute("Name"), l.GetAttribute("Path"), tint, slot);
				}).ToList(),
				PaletteSlot = paletteSlot,
				UvTiling = uvTiling,
				AlphaCutoff = (Byte)Math.Clamp(alphaTest * 255, 0, 255),
				Opacity = Single.TryParse(element.GetAttribute("Opacity"), NumberStyles.Float, CultureInfo.InvariantCulture, out var opacity) ? Math.Clamp(opacity, 0, 1) : 1,
				Glow = Single.TryParse(element.GetAttribute("Glow"), NumberStyles.Float, CultureInfo.InvariantCulture, out var glow) ? Math.Max(0, glow) : 0,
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
			// 0: materials only (finding files to export, say)
			if (maxSize <= 0) return;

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

			// Materials using the same image share its pixels (a ship's library .mtl has hundreds of
			// sub-materials over a few dozen textures)
			var pixels = new Dictionary<String, UInt32[]>(StringComparer.OrdinalIgnoreCase);
			foreach (var material in materials)
			{
				if (material?.TexturePath == null || !decoded.TryGetValue(material.TexturePath, out var image) || image == null) continue;

				if (!pixels.TryGetValue(material.TexturePath, out var shared))
				{
					pixels[material.TexturePath] = shared = new UInt32[image.Width * image.Height];
					Buffer.BlockCopy(image.Rgba, 0, shared, 0, image.Rgba.Length);
				}

				material.Texture = shared;
				material.TextureWidth = image.Width;
				material.TextureHeight = image.Height;
			}

			if (!missing.IsEmpty) warnings.Add($"{missing.Count} texture(s) could not be loaded");
		}
	}
}
