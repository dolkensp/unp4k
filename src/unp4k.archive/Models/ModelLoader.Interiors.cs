using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using unp4k.archive.Vfs;

namespace unp4k.archive.Models
{
	public static partial class ModelLoader
	{
		/// <summary>
		/// Most models in an interior repeat (panels, lights, pipes): their textures are read
		/// smaller to keep a whole ship's interior in memory
		/// </summary>
		private const Int32 InteriorTextureSize = 256;

		/// <summary>
		/// The model with its vehicle's object containers (interiors, hangars and bays: .socpak files the
		/// entity record hangs from the model's nodes) put in place. Each distinct model is read once.
		/// </summary>
		private static LoadedModel WithInteriors(LoadedModel model, VfsFile modelFile, VfsFolder root, EntityRecordSource records, ModelVariant? variant,
			Int32 maxTextureSize, List<String> warnings, CancellationToken cancellationToken, String? entityOverride = null)
		{
			var entityPath = entityOverride ?? (variant is { Entity.Length: > 0 } ? variant.Entity : null) ?? LoadoutResolver.FindEntity(records, (LevelOfDetailBase(modelFile) ?? modelFile).RelativePath, cancellationToken);
			if (entityPath == null || records.Read(entityPath) is not { } record)
			{
				warnings.Add("Interiors not loaded: no entity record found for this model");
				return model;
			}

			// Entities (doors, panels) mostly take their geometry from their class's record
			var byClass = new ConcurrentDictionary<Guid, (String, String?)?>();
			var lightDefaults = new ConcurrentDictionary<Guid, System.Xml.XmlElement?>();
			var options = new ObjectContainerOptions
			{
				LightDefaults = guid => lightDefaults.GetOrAdd(guid, g => records.PathOf(g) is { } path && records.Read(path) is { } classRecord
					? classRecord.SelectSingleNode("Components/LightComponentParams") as System.Xml.XmlElement : null),
				EntityGeometry = entity => byClass.GetOrAdd(entity.ClassGuid, guid =>
				{
					var path = records.PathOf(guid);
					return path != null && records.Read(path) is { } classRecord && LoadoutRecord.Parse(path, classRecord).Geometry is { } geometry ? (geometry, null) : null;
				}),
			};

			var notes = new List<String>();
			var lights = new List<PlacedLight>();
			var placements = ObjectContainer.ReadVehicle(record, modelFile, options, notes, lights);

			// Some interiors place the ship's own hull again (an occluder shell, never real interior
			// geometry): it is drawn already
			var hull = ObjectContainer.DataPath((LevelOfDetailBase(modelFile) ?? modelFile).RelativePath);
			var withoutHull = placements.Where(p => !String.Equals(p.Path, hull, StringComparison.OrdinalIgnoreCase)).ToList();
			var hullCopies = placements.Count - withoutHull.Count;
			placements = withoutHull;
			cancellationToken.ThrowIfCancellationRequested();
			if (placements.Count == 0)
			{
				warnings.Add("No interior (object containers) for this model");
				return model;
			}

			// Each distinct model (with its material) read once, in parallel
			var keys = placements.Select(p => (Path: p.Path, Material: p.Material)).Distinct().ToList();
			var parts = new ConcurrentDictionary<(String, String?), Part?>();
			var missing = 0;
			var partWarnings = new ConcurrentBag<String>();

			Parallel.ForEach(keys, new ParallelOptions { CancellationToken = cancellationToken }, key =>
			{
				Part? part = null;
				try
				{
					if (ResolveData(root, key.Path) is { } file)
					{
						var mtl = key.Material is { Length: > 0 } m ? ResolveData(root, Path.ChangeExtension(m, ".mtl")) : null;
						var list = new List<String>();
						part = LoadPart(root, file, model.Palette, mtl, list, cancellationToken);
						foreach (var w in list) partWarnings.Add(w);
					}
					else
					{
						Interlocked.Increment(ref missing);
					}
				}
				catch (InvalidDataException)
				{
					// No geometry of its own (helpers, proxies)
				}

				parts[key] = part;
			});

			// The model first (so its vertex ranges, and its attachments', stay as they are), then the interior
			var basePart = new Part(model.Mesh, model.Materials.ToList(), null) { File = modelFile };
			var placed = new List<(Part Part, Matrix4x4 Transform)>(placements.Count + 1) { (basePart, Matrix4x4.Identity) };
			foreach (var placement in placements)
			{
				if (parts.TryGetValue((placement.Path, placement.Material), out var part) && part != null) placed.Add((part, placement.Transform));
			}

			var interiorParts = parts.Values.Where(p => p != null).Select(p => p!).Distinct().ToList();
			var interiorMaterials = interiorParts.SelectMany(p => p.Materials).ToList();
			LoadTextures(interiorMaterials, root, Math.Min(maxTextureSize, InteriorTextureSize), warnings, cancellationToken);

			var (mesh, materials) = Merge(placed);
			var (min, max, radius) = VisibleBounds(mesh, materials);

			warnings.Add($"Interior: {placed.Count - 1:N0} placements of {interiorParts.Count:N0} models from {placements.Select(p => p.Container).Distinct().Count():N0} containers, {lights.Count:N0} lights"
				+ (missing > 0 ? $"; {missing:N0} model files not in the archive" : String.Empty)
				+ (hullCopies > 0 ? $"; {hullCopies:N0} copies of the hull left out" : String.Empty));
			warnings.AddRange(notes.Take(5));

			return new LoadedModel
			{
				Mesh = mesh, Materials = materials, MaterialFile = model.MaterialFile, Palette = model.Palette, Warnings = warnings,
				VisibleMin = min, VisibleMax = max, VisibleRadius = radius, Source = model.Source, Variant = model.Variant,
				PartCount = model.PartCount + interiorParts.Count, Loadout = model.Loadout, Attachments = model.Attachments, Lights = lights,
				MaterialFiles = model.MaterialFiles.Concat(MaterialFilesOf(root, interiorParts)).Distinct().ToList(),
				Parts = (model.Parts.Count > 0 ? model.Parts : new[] { LevelOfDetailBase(modelFile) ?? modelFile }).Concat(interiorParts.Select(p => p.File).Where(f => f != null).Select(f => f!))
					.Concat(placements.Select(p => p.Container).Distinct().Select(c => ResolveData(root, c)).Where(f => f != null).Select(f => f!)).Distinct().ToList(),
			};
		}
	}
}
