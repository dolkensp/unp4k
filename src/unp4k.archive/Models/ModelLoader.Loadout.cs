using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Xml;
using unp4k.archive.Vfs;

namespace unp4k.archive.Models
{
	/// <summary>
	/// An item a loadout put on a model: where it went and which part of the merged mesh is its own
	/// </summary>
	/// <param name="Entry">The loadout entry (port, item class, record, model)</param>
	/// <param name="Parent">Index of the attachment it is fitted to in <see cref="LoadedModel.Attachments"/>; -1 for the base model</param>
	/// <param name="Model">The item's model file (path in the archive)</param>
	/// <param name="Local">Where the item is relative to its parent (the port's node, with the port's offset)</param>
	/// <param name="World">Where the item is in the model: <c>Local × the parent's World</c> (the base model's is the identity)</param>
	public sealed record ModelAttachment(LoadoutEntry Entry, Int32 Parent, String Model, Matrix4x4 Local, Matrix4x4 World,
		Int32 FirstVertex, Int32 VertexCount, Int32 FirstIndex, Int32 IndexCount, Int32 FirstSubmesh, Int32 SubmeshCount)
	{
		/// <summary>
		/// The port the item is fitted to
		/// </summary>
		public String Port => this.Entry.Port;
	}

	public static partial class ModelLoader
	{
		/// <summary>
		/// The default loadout of a model: from the entity record of the variant if it has one, else
		/// the entity record found for the model (see <see cref="LoadoutResolver.FindEntity"/>). Null if
		/// there is no game database or no record with a loadout uses the model.
		/// </summary>
		public static Loadout? FindLoadout(VfsFile modelFile, ModelVariant? variant = null, CancellationToken cancellationToken = default) =>
			OpenDataForge(TopRoot(modelFile), new List<String>(), cancellationToken) is { } dataForge
				? FindLoadout(EntityRecordSource.FromDataForge(dataForge), modelFile, variant, cancellationToken)
				: null;

		/// <summary>
		/// The loadouts a model can be shown with: each entity record using it (the ship, and variants
		/// of it fitted out differently), named as the game names them
		/// </summary>
		public static IReadOnlyList<LoadoutChoice> FindLoadouts(VfsFile modelFile, CancellationToken cancellationToken = default)
		{
			var root = TopRoot(modelFile);
			if (OpenDataForge(root, new List<String>(), cancellationToken) is not { } dataForge) return Array.Empty<LoadoutChoice>();

			var records = EntityRecordSource.FromDataForge(dataForge);
			return LoadoutResolver.FindEntities(records, (LevelOfDetailBase(modelFile) ?? modelFile).RelativePath, cancellationToken)
				.Select(path =>
				{
					// The game's name for the ship (VehicleComponentParams vehicleName), else the item's
					var record = records.Read(path);
					var key = (record?.SelectSingleNode(".//VehicleComponentParams/@vehicleName") ?? record?.SelectSingleNode(".//AttachDef/Localization/@Name"))?.Value;
					return new LoadoutChoice(Localization.Text(root, key), path);
				})
				.ToList();
		}

		private static Loadout? FindLoadout(EntityRecordSource records, VfsFile modelFile, ModelVariant? variant, CancellationToken cancellationToken, String? entityPath = null)
		{
			var entity = entityPath ?? (variant is { Entity.Length: > 0 } ? variant.Entity : LoadoutResolver.FindEntity(records, (LevelOfDetailBase(modelFile) ?? modelFile).RelativePath, cancellationToken));
			return entity != null ? LoadoutResolver.Resolve(records, entity, cancellationToken: cancellationToken) : null;
		}

		/// <summary>
		/// An item's model read for a loadout: its parts placed in the item, and where its nodes are
		/// (for the items fitted to it)
		/// </summary>
		private sealed record ItemModel(VfsFile File, List<(Part Part, Matrix4x4 Transform)> Pieces, IReadOnlyList<Part> Parts, IReadOnlyList<VfsFile> Files, Func<String, Matrix4x4?> Node, ModelPalette? Palette);

		/// <summary>
		/// The model with its loadout's items put on: each item's model (with its own material, and
		/// its own paint scheme or else its parent's) placed at the node of its port, and the items
		/// fitted to it at its nodes in turn
		/// </summary>
		private static LoadedModel WithLoadout(VfsFile modelFile, VfsFolder root, Part basePart, ModelPalette? palette, ModelVariant? variant, Loadout loadout, EntityRecordSource records,
			Int32 maxTextureSize, List<String> warnings, CancellationToken cancellationToken)
		{
			var placed = new List<(Part Part, Matrix4x4 Transform)> { (basePart, Matrix4x4.Identity) };
			var attachments = new List<(LoadoutEntry Entry, Int32 Parent, VfsFile File, Matrix4x4 Local, Matrix4x4 World, Int32 FirstPiece, Int32 PieceCount)>();
			var items = new Dictionary<(String, String?, String?), ItemModel?>();
			var palettes = new Dictionary<Guid, ModelPalette?>();
			Int32 noNode = 0, noModel = 0;

			ModelPalette? Palette(Guid reference, ModelPalette? fallback)
			{
				if (!palettes.TryGetValue(reference, out var found))
				{
					var path = records.PathOf(reference);
					palettes[reference] = found = path != null ? ToPalette(records.Read(path), path) : null;
				}

				return found ?? fallback;
			}

			ItemModel? Item(LoadoutEntry entry, ModelPalette? hostPalette)
			{
				if (ResolveData(root, entry.Geometry!) is not { } file) return null;

				var itemPalette = entry.Palette is { } reference ? Palette(reference, hostPalette) : hostPalette;
				var mtl = entry.Material is { } material ? ResolveData(root, Path.ChangeExtension(material, ".mtl")) : null;
				var key = (file.FullPath, mtl?.FullPath, itemPalette?.RecordPath);

				if (!items.TryGetValue(key, out var item)) items[key] = item = ReadItem(file, root, itemPalette, mtl, warnings, cancellationToken);
				return item;
			}

			void Place(IReadOnlyList<LoadoutEntry> entries, Func<String, Matrix4x4?> node, Matrix4x4 hostWorld, Int32 parent, ModelPalette? hostPalette)
			{
				foreach (var entry in entries)
				{
					cancellationToken.ThrowIfCancellationRequested();

					// Items without a model (controllers, software, a docking collar) have nothing to show;
					// what is fitted to them (the vehicle on a docking collar) goes where they are
					if (entry.Geometry == null)
					{
						if (entry.Children.Count > 0 && node(entry.Helper) is { } at) Place(entry.Children, _ => Matrix4x4.Identity, entry.Offset * at * hostWorld, parent, hostPalette);
						continue;
					}

					if (node(entry.Helper) is not { } helper) { noNode++; continue; }
					if (Item(entry, hostPalette) is not { } item) { noModel++; continue; }

					var local = entry.Offset * helper;
					var world = local * hostWorld;
					var index = attachments.Count;

					attachments.Add((entry, parent, item.File, local, world, placed.Count, item.Pieces.Count));
					foreach (var (part, transform) in item.Pieces) placed.Add((part, transform * world));

					Place(entry.Children, item.Node, world, index, item.Palette);
				}
			}

			Place(loadout.Entries, name => basePart.Mesh.FindNode(name)?.World, Matrix4x4.Identity, -1, palette);

			var starts = new List<(Int32 Vertex, Int32 Index, Int32 Submesh)>(placed.Count);
			var (mesh, materials) = Merge(placed, starts, basePart.Mesh.Nodes);
			(Int32 Vertex, Int32 Index, Int32 Submesh) end = (mesh.Positions.Length, mesh.Indices.Length, mesh.Submeshes.Length);

			var result = attachments.Select(a =>
			{
				// An item with no pieces of its own (only nodes, for what is fitted to it) has an empty range
				var first = a.FirstPiece < starts.Count ? starts[a.FirstPiece] : end;
				var next = a.FirstPiece + a.PieceCount < starts.Count ? starts[a.FirstPiece + a.PieceCount] : end;
				return new ModelAttachment(a.Entry, a.Parent, a.File.RelativePath, a.Local, a.World,
					first.Vertex, next.Item1 - first.Vertex, first.Index, next.Item2 - first.Index, first.Submesh, next.Item3 - first.Submesh);
			}).ToList();

			// What could not be put on
			var fitted = loadout.All.Count(e => e.Geometry != null);
			if (attachments.Count < fitted)
			{
				var reasons = new List<String>();
				if (noNode > 0) reasons.Add($"{noNode} with no node for their port");
				if (noModel > 0) reasons.Add($"{noModel} whose model was not found");
				var unreached = fitted - attachments.Count - noNode - noModel;
				if (unreached > 0) reasons.Add($"{unreached} fitted to items that were not placed");
				warnings.Add($"Loadout: {attachments.Count} of {fitted} items placed ({String.Join(", ", reasons)})");
			}

			LoadTextures(materials, root, maxTextureSize, warnings, cancellationToken);

			var parts = items.Values.Where(i => i != null).SelectMany(i => i!.Parts).Prepend(basePart).ToList();
			var files = items.Values.Where(i => i != null).SelectMany(i => i!.Files).Prepend(LevelOfDetailBase(modelFile) ?? modelFile).Distinct().ToList();
			var (min, max, radius) = VisibleBounds(mesh, materials);

			return new LoadedModel
			{
				Mesh = mesh, Materials = materials, MaterialFile = basePart.MaterialFile?.FullPath, Palette = palette, Warnings = warnings.Distinct().ToList(),
				VisibleMin = min, VisibleMax = max, VisibleRadius = radius, Source = modelFile.FullPath, Variant = variant,
				PartCount = placed.Count, MaterialFiles = MaterialFilesOf(root, parts), Parts = files,
				Loadout = loadout, Attachments = result,
			};
		}

		/// <summary>
		/// Reads an item's model: a .cga/.cgf (or one with only nodes, like a missile rack's
		/// attachment points), or a character definition (.cdf, guns), whose bones and parts' nodes
		/// are where items fit
		/// </summary>
		private static ItemModel? ReadItem(VfsFile file, VfsFolder root, ModelPalette? palette, VfsFile? mtl, List<String> warnings, CancellationToken cancellationToken)
		{
			try
			{
				if (file.Name.EndsWith(".cdf", StringComparison.OrdinalIgnoreCase))
				{
					if (LoadXml(file)?.DocumentElement is not { } definition) return null;

					// The record's material goes on the character's skins, as a livery's would
					var variant = mtl != null ? new ModelVariant(String.Empty, String.Empty, null, mtl.RelativePath, null) : null;
					var character = ReadCharacter(definition, root, palette, mtl, variant, warnings, cancellationToken);

					Matrix4x4? CharacterNode(String name)
					{
						if (character.Skeleton?.Find(name) is { } bone) return bone.World;

						foreach (var (part, transform) in character.Placed)
						{
							if (part.Mesh.FindNode(name) is { } node) return node.World * transform;
						}

						return null;
					}

					return new ItemModel(file, character.Placed, character.Parts, character.Files.Prepend(file).ToList(), CharacterNode, palette);
				}

				var part = LoadPart(root, file, palette, mtl, warnings, cancellationToken);
				return new ItemModel(file, new List<(Part, Matrix4x4)> { (part, Matrix4x4.Identity) }, new[] { part }, new[] { file }, name => part.Mesh.FindNode(name)?.World, palette);
			}
			catch (InvalidDataException)
			{
				// No mesh: its nodes may still hold what is fitted to it
				try
				{
					var nodes = IvoModel.ReadNodes((LevelOfDetailBase(file) ?? file).ReadAllBytes());
					if (nodes.Count == 0) return null;

					Matrix4x4? Node(String name)
					{
						foreach (var node in nodes)
						{
							if (node.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return node.World;
						}

						return null;
					}

					return new ItemModel(file, new List<(Part, Matrix4x4)>(), Array.Empty<Part>(), new[] { file }, Node, palette);
				}
				catch (InvalidDataException)
				{
					return null;
				}
			}
		}
	}
}
