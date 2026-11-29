using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Xml;
using unforge;
using unp4k.archive.Vfs;

namespace unp4k.archive.Models
{
	/// <summary>
	/// A livery or paint of a model: a palette, and/or a material file in place of the model's own
	/// </summary>
	/// <param name="Name">The palette's or material's name, as the game names it</param>
	/// <param name="Entity">The entity record it comes from (empty for a palette on its own)</param>
	/// <param name="Palette">TintPaletteTree record reference</param>
	/// <param name="Material">.mtl path (relative to Data) used instead of the model's own</param>
	/// <param name="MaterialAttachments">For a character: the attachments the material applies to (null: its skins)</param>
	public sealed record ModelVariant(String Name, String Entity, Guid? Palette, String? Material, IReadOnlyList<String>? MaterialAttachments)
	{
		public override String ToString() => this.Name;
	}

	public static partial class ModelLoader
	{
		private const String EntitiesPrefix = "libs/foundry/records/entities/";
		private const String PalettesPrefix = "libs/foundry/records/tintpalettes/";

		/// <summary>
		/// Most entity records read when looking for variants (some names match dozens of items)
		/// </summary>
		private const Int32 MaxEntityRecords = 80;

		private static readonly ConditionalWeakTable<DataForge, Dictionary<Int32, String>> RecordPaths = new();

		/// <summary>
		/// The liveries and paints the game defines for a model, the default first. Entity records
		/// pair a geometry (the model, or the .cdf that attaches it) with a palette and/or material:
		/// <c>&lt;Geometry path&gt;</c> then <c>&lt;Material path&gt;</c> and <c>&lt;Palette RootRecord&gt;</c>.
		/// Records are found by name (the model's or the .cdf's, then shorter), so not every record is
		/// read; the other palettes next to the default one are added too.
		/// </summary>
		public static IReadOnlyList<ModelVariant> FindVariants(VfsFile modelFile, CancellationToken cancellationToken = default)
		{
			var root = TopRoot(modelFile);
			var dataForge = OpenDataForge(root, new List<String>(), cancellationToken);
			if (dataForge == null) return Array.Empty<ModelVariant>();

			// What entity records may call this model: its own path, and the .cdf files that use it
			// (a level of detail goes by its base model)
			modelFile = LevelOfDetailBase(modelFile) ?? modelFile;
			var geometries = new HashSet<String>(StringComparer.OrdinalIgnoreCase) { GeometryKey(modelFile.RelativePath) };
			foreach (var cdf in CharacterDefinitionsUsing(modelFile)) geometries.Add(GeometryKey(cdf.RelativePath));

			// The default: the model's own materials with the palette found for it (the entity's first)
			var defaultPalette = FindPalette(dataForge, modelFile);
			var defaultName = defaultPalette != null ? $"Default · {Path.GetFileNameWithoutExtension(defaultPalette.RecordPath)}" : "Default";
			var variants = new List<ModelVariant> { new(defaultName, String.Empty, null, null, null) };
			var seen = new HashSet<(Guid?, String?)> { (null, null) };

			// The same palette on its own is the default again
			if (defaultPalette != null && dataForge.ReadRecordByPathAsXml(defaultPalette.RecordPath)?.GetAttribute("__ref") is { } defaultText && Guid.TryParse(defaultText, out var defaultReference))
			{
				seen.Add((defaultReference, null));
			}

			foreach (var path in EntityRecordsNamedLike(dataForge, geometries))
			{
				cancellationToken.ThrowIfCancellationRequested();

				XmlElement? entity;
				try { entity = dataForge.ReadRecordByPathAsXml(path); }
				catch (Exception ex) when (ex is IOException or InvalidDataException) { continue; }

				if (entity == null) continue;

				foreach (var (geometry, palette, material, attachments) in GeometryVariants(entity))
				{
					if (!geometries.Contains(geometry) || (palette == null && material == null)) continue;
					if (!seen.Add((palette, material?.ToLowerInvariant()))) continue;

					var name = palette is { } reference && PathOf(dataForge, reference) is { } palettePath
						? Path.GetFileNameWithoutExtension(palettePath)
						: Path.GetFileNameWithoutExtension(material!);

					// A material changes more than the palette: name it after the material
					if (material != null && palette != null) name = $"{Path.GetFileNameWithoutExtension(material)} · {name}";

					variants.Add(new ModelVariant(name, path, palette, material, attachments));
				}
			}

			// Other paint schemes beside the default palette (named liveries without their own entity)
			if (defaultPalette != null && Path.GetDirectoryName(defaultPalette.RecordPath)?.Replace('\\', '/') is { Length: > 0 } folder)
			{
				foreach (var path in dataForge.PathToRecordMap.Keys.Where(p => p.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase) && p.IndexOf('/', folder.Length + 1) < 0).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
				{
					if (dataForge.ReadRecordByPathAsXml(path)?.GetAttribute("__ref") is { } text && Guid.TryParse(text, out var reference) && seen.Add((reference, null)))
					{
						variants.Add(new ModelVariant(Path.GetFileNameWithoutExtension(path), String.Empty, reference, null, null));
					}
				}
			}

			return variants.Count > 1 ? variants : Array.Empty<ModelVariant>();
		}

		/// <summary>
		/// A model or .cdf path as entity records give it: relative to Data, no extension, '/'
		/// </summary>
		private static String GeometryKey(String path) => Path.ChangeExtension(StripData(path), null) ?? String.Empty;

		/// <summary>
		/// Entity records whose file name starts with one of the geometries' names, trying the full
		/// names first and then shorter ones ("anvl_carrack_ext" -> "anvl_carrack")
		/// </summary>
		private static IEnumerable<String> EntityRecordsNamedLike(DataForge dataForge, IEnumerable<String> geometries)
		{
			var entities = dataForge.PathToRecordMap.Keys.Where(p => p.StartsWith(EntitiesPrefix, StringComparison.OrdinalIgnoreCase)).ToList();
			var found = new List<String>();

			foreach (var geometry in geometries)
			{
				foreach (var name in NameCandidates(Path.GetFileName(geometry)))
				{
					var matches = entities.Where(p => Path.GetFileName(p).StartsWith(name, StringComparison.OrdinalIgnoreCase)).ToList();
					if (matches.Count == 0) continue;

					found.AddRange(matches);
					break;
				}
			}

			// The record named exactly after the model first (its variants are the main ones)
			return found.Distinct(StringComparer.OrdinalIgnoreCase)
				.OrderBy(p => Path.GetFileNameWithoutExtension(p).Length)
				.ThenBy(p => p, StringComparer.OrdinalIgnoreCase)
				.Take(MaxEntityRecords);
		}

		/// <summary>
		/// Each <c>&lt;Geometry path&gt;</c> in an entity record with the material and palette that follow it
		/// </summary>
		private static IEnumerable<(String Geometry, Guid? Palette, String? Material, IReadOnlyList<String>? Attachments)> GeometryVariants(XmlElement entity)
		{
			String? geometry = null;
			Guid? palette = null;
			String? material = null;
			IReadOnlyList<String>? attachments = null;

			foreach (var element in entity.SelectNodes("//Geometry[@path] | //Material[@path] | //Palette[@RootRecord]")!.OfType<XmlElement>())
			{
				switch (element.Name)
				{
					case "Geometry":
						if (geometry != null) yield return (geometry, palette, material, attachments);

						geometry = GeometryKey(element.GetAttribute("path"));
						palette = null;
						material = null;

						// The slot around the path may say which attachments the material is for
						var names = (element.ParentNode as XmlElement)?.GetAttribute("MaterialAttachments");
						attachments = String.IsNullOrEmpty(names) ? null : names.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
						break;

					case "Material" when geometry != null && material == null:
						var path = element.GetAttribute("path");
						if (path.Length > 0) material = StripData(path);
						break;

					case "Palette" when geometry != null && palette == null:
						if (Guid.TryParse(element.GetAttribute("RootRecord"), out var reference) && reference != Guid.Empty) palette = reference;
						break;
				}
			}

			if (geometry != null) yield return (geometry, palette, material, attachments);
		}

		/// <summary>
		/// The game database record a reference points to, through the archive's .dcb (opened if
		/// need be); null if there is none
		/// </summary>
		public static String? RecordPath(VfsNode node, Guid reference, CancellationToken cancellationToken = default) =>
			RecordResolver(node, cancellationToken)?.Invoke(reference);

		/// <summary>
		/// Looks references up in the archive's game database (opened once); null if there is none
		/// </summary>
		public static Func<Guid, String?>? RecordResolver(VfsNode node, CancellationToken cancellationToken = default) =>
			OpenDataForge(TopRoot(node), new List<String>(), cancellationToken) is { } dataForge ? reference => PathOf(dataForge, reference) : null;

		/// <summary>
		/// The path of the record a reference points to
		/// </summary>
		private static String? PathOf(DataForge dataForge, Guid reference)
		{
			if (!dataForge.ReferenceToRecordMap.TryGetValue(reference, out var index)) return null;

			var paths = RecordPaths.GetValue(dataForge, df =>
			{
				var map = new Dictionary<Int32, String>();
				foreach (var (path, indexes) in df.PathToRecordMap) foreach (var i in indexes) map[i] = path;
				return map;
			});

			return paths.GetValueOrDefault(index);
		}
	}
}
