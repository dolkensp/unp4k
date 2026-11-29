using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Xml;
using unforge;

namespace unp4k.archive.Models
{
	/// <summary>
	/// An item fitted to a port of a ship, vehicle or item by its default loadout, with what the item
	/// itself has fitted (a dashboard's screens, a gimbal's guns)
	/// </summary>
	/// <param name="Port">The item port it is fitted to ("hardpoint_thruster_main")</param>
	/// <param name="ClassName">The item's entity class ("ANVL_Arrow_Thruster_Main"); null when the port is left empty</param>
	/// <param name="RecordPath">The item's entity record; null when it was not found (or the port is empty)</param>
	/// <param name="Geometry">The item's model as the record gives it (relative to Data); null for items without one (controllers, software)</param>
	/// <param name="Material">A .mtl the record puts on the model in place of its own (relative to Data)</param>
	/// <param name="Palette">The paint scheme (TintPaletteTree record) the record gives the item</param>
	/// <param name="Helper">The node of the parent's model the item goes on: the port's helper, else the port's name</param>
	/// <param name="Offset">Where the item sits relative to that node (the port's helper offset; usually none)</param>
	public sealed record LoadoutEntry(String Port, String? ClassName, String? RecordPath, String? Geometry, String? Material, Guid? Palette, String Helper, Matrix4x4 Offset, IReadOnlyList<LoadoutEntry> Children)
	{
		/// <summary>
		/// This entry and everything fitted under it, depth first
		/// </summary>
		public IEnumerable<LoadoutEntry> DescendantsAndSelf()
		{
			yield return this;
			foreach (var child in this.Children) foreach (var entry in child.DescendantsAndSelf()) yield return entry;
		}
	}

	/// <summary>
	/// The default loadout of an entity (a ship, vehicle or item): the items on its ports, nested
	/// </summary>
	/// <param name="EntityPath">The entity record it comes from</param>
	/// <param name="Geometry">The entity's own model (relative to Data)</param>
	/// <summary>
	/// A loadout a model can be shown with: an entity record using it, and the game's name for it
	/// </summary>
	public sealed record LoadoutChoice(String? DisplayName, String EntityPath)
	{
		public String RecordName => System.IO.Path.GetFileNameWithoutExtension(this.EntityPath);

		public override String ToString() => this.DisplayName is { } name ? $"{name} · {this.RecordName}" : this.RecordName;
	}

	public sealed record Loadout(String EntityPath, String? Geometry, IReadOnlyList<LoadoutEntry> Entries)
	{
		/// <summary>
		/// Every entry, nested ones included, depth first
		/// </summary>
		public IEnumerable<LoadoutEntry> All => this.Entries.SelectMany(e => e.DescendantsAndSelf());
	}

	/// <summary>
	/// Where entity records come from: the game database (<see cref="FromDataForge"/>), or records
	/// given as XML (<see cref="FromRecords"/>, as the DataForge writes them: <c>__path</c> and
	/// <c>__ref</c> attributes on the record element). Records read for loadouts are parsed once and
	/// kept, so a big ship's 200 ports cost one read per distinct item.
	/// </summary>
	public abstract class EntityRecordSource
	{
		internal const String EntitiesPrefix = "libs/foundry/records/entities/";

		private static readonly ConditionalWeakTable<DataForge, EntityRecordSource> DataForgeSources = new();

		private readonly ConcurrentDictionary<String, LoadoutRecord?> _records = new(StringComparer.OrdinalIgnoreCase);
		private Dictionary<String, List<String>>? _entitiesByName;

		/// <summary>
		/// Every record path
		/// </summary>
		public abstract IEnumerable<String> Paths { get; }

		/// <summary>
		/// The record at a path (null if there is none)
		/// </summary>
		public abstract XmlElement? Read(String path);

		/// <summary>
		/// The path of the record a reference points to (null if there is none)
		/// </summary>
		public abstract String? PathOf(Guid reference);

		/// <summary>
		/// The game database's records (one source per database, so its caches are shared)
		/// </summary>
		public static EntityRecordSource FromDataForge(DataForge dataForge) => DataForgeSources.GetValue(dataForge, df => new DataForgeRecords(df));

		/// <summary>
		/// Records given as XML elements, each with its <c>__path</c> (and <c>__ref</c> to be referred to)
		/// </summary>
		public static EntityRecordSource FromRecords(IEnumerable<XmlElement> records) => new XmlRecords(records);

		/// <summary>
		/// The entity record for an entity class name: <c>libs/foundry/records/entities/**/&lt;name&gt;.xml</c>
		/// (the one whose record is named after the class, when several files share the name)
		/// </summary>
		public String? EntityPath(String className)
		{
			if (!this.EntitiesByName().TryGetValue(className, out var candidates)) return null;
			if (candidates.Count == 1) return candidates[0];

			return candidates.FirstOrDefault(p => this.Record(p)?.ClassName.Equals(className, StringComparison.OrdinalIgnoreCase) == true) ?? candidates[0];
		}

		/// <summary>
		/// Entity record paths whose file name starts with <paramref name="prefix"/>
		/// </summary>
		internal IEnumerable<String> EntityPathsStartingWith(String prefix) =>
			this.EntitiesByName().Where(e => e.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).SelectMany(e => e.Value);

		/// <summary>
		/// Entity record paths by file name without extension (built once)
		/// </summary>
		private Dictionary<String, List<String>> EntitiesByName() => LazyInitializer.EnsureInitialized(ref this._entitiesByName, () =>
		{
			var map = new Dictionary<String, List<String>>(StringComparer.OrdinalIgnoreCase);

			foreach (var path in this.Paths)
			{
				if (!path.StartsWith(EntitiesPrefix, StringComparison.OrdinalIgnoreCase)) continue;

				var name = Path.GetFileNameWithoutExtension(path);
				if (!map.TryGetValue(name, out var paths)) map[name] = paths = new List<String>(1);
				paths.Add(path);
			}

			return map;
		});

		/// <summary>
		/// A record read for its loadout (parsed once)
		/// </summary>
		internal LoadoutRecord? Record(String path) => this._records.GetOrAdd(path, p =>
		{
			try
			{
				return this.Read(p) is { } element ? LoadoutRecord.Parse(p, element) : null;
			}
			catch (Exception ex) when (ex is IOException or InvalidDataException or XmlException)
			{
				return null;
			}
		});

		private sealed class DataForgeRecords(DataForge dataForge) : EntityRecordSource
		{
			private Dictionary<Int32, String>? _paths;

			public override IEnumerable<String> Paths => dataForge.PathToRecordMap.Keys;

			public override XmlElement? Read(String path) => dataForge.PathToRecordMap.ContainsKey(path) ? dataForge.ReadRecordByPathAsXml(path) : null;

			public override String? PathOf(Guid reference)
			{
				if (!dataForge.ReferenceToRecordMap.TryGetValue(reference, out var index)) return null;

				var paths = LazyInitializer.EnsureInitialized(ref this._paths, () =>
				{
					var map = new Dictionary<Int32, String>();
					foreach (var (path, indexes) in dataForge.PathToRecordMap) foreach (var i in indexes) map[i] = path;
					return map;
				});

				return paths.GetValueOrDefault(index);
			}
		}

		private sealed class XmlRecords : EntityRecordSource
		{
			private readonly Dictionary<String, XmlElement> _byPath = new(StringComparer.OrdinalIgnoreCase);
			private readonly Dictionary<Guid, String> _byReference = new();

			public XmlRecords(IEnumerable<XmlElement> records)
			{
				foreach (var record in records)
				{
					var path = record.GetAttribute("__path");
					if (path.Length == 0) continue;

					this._byPath[path] = record;
					if (Guid.TryParse(record.GetAttribute("__ref"), out var reference)) this._byReference[reference] = path;
				}
			}

			public override IEnumerable<String> Paths => this._byPath.Keys;
			public override XmlElement? Read(String path) => this._byPath.GetValueOrDefault(path);
			public override String? PathOf(Guid reference) => this._byReference.GetValueOrDefault(reference);
		}
	}

	/// <summary>
	/// What a loadout needs from an entity record: its class, model, ports and default loadout
	/// </summary>
	internal sealed record LoadoutRecord(String Path, String ClassName, IReadOnlyList<String> Geometries, String? Material, Guid? Palette,
		IReadOnlyDictionary<String, (String Helper, Matrix4x4 Offset)> Ports, IReadOnlyList<LoadoutRecord.Entry> Loadout)
	{
		/// <summary>
		/// A loadout entry as written: the port, the item by class name or reference, and the item's own loadout if given
		/// </summary>
		internal sealed record Entry(String Port, String? ClassName, Guid? Reference, IReadOnlyList<Entry>? Children);

		public String? Geometry => this.Geometries.Count > 0 ? this.Geometries[0] : null;

		public static LoadoutRecord Parse(String path, XmlElement record)
		{
			// Several records at one path are wrapped: the first is used
			if (record.Name == DataForge.SharedPathRootName && record.FirstChild is XmlElement first) record = first;

			var dot = record.Name.IndexOf('.');
			var className = dot >= 0 ? record.Name[(dot + 1)..] : System.IO.Path.GetFileNameWithoutExtension(path);

			// The model: the first geometry with a path, and the material and palette that follow it
			var geometries = new List<String>();
			String? material = null;
			Guid? palette = null;

			foreach (var element in record.SelectNodes(".//Geometry[@path] | .//Material[@path] | .//Palette[@RootRecord]")!.OfType<XmlElement>())
			{
				switch (element.Name)
				{
					case "Geometry":
						if (element.GetAttribute("path") is { Length: > 0 } geometry) geometries.Add(geometry);
						break;
					case "Material" when geometries.Count == 1 && material == null:
						if (element.GetAttribute("path") is { Length: > 0 } mtl) material = mtl;
						break;
					case "Palette" when geometries.Count == 1 && palette == null:
						if (Guid.TryParse(element.GetAttribute("RootRecord"), out var reference) && reference != Guid.Empty) palette = reference;
						break;
				}
			}

			// Ports that name a helper (node) other than their own name, or an offset from it
			var ports = new Dictionary<String, (String, Matrix4x4)>(StringComparer.OrdinalIgnoreCase);

			foreach (var port in record.SelectNodes(".//SItemPortContainerComponentParams/Ports/SItemPortDef")!.OfType<XmlElement>())
			{
				var name = port.GetAttribute("Name");
				if (name.Length == 0) continue;

				if (port.SelectSingleNode("AttachmentImplementation/*/Helper/Helper") is XmlElement helper && helper.GetAttribute("Name") is { Length: > 0 } helperName)
				{
					ports[name] = (helperName, Offset(helper.SelectSingleNode("Offset") as XmlElement));
				}
			}

			var loadout = record.SelectSingleNode(".//SEntityComponentDefaultLoadoutParams/loadout") is XmlElement loadoutElement ? Entries(loadoutElement) : null;
			return new LoadoutRecord(path, className, geometries, material, palette, ports, loadout ?? (IReadOnlyList<Entry>)Array.Empty<Entry>());
		}

		/// <summary>
		/// The entries of a <c>loadout</c> element (manual loadouts; null if it has none)
		/// </summary>
		private static List<Entry>? Entries(XmlElement loadout)
		{
			if (loadout.SelectSingleNode("SItemPortLoadoutManualParams/entries") is not XmlElement entries) return null;

			var list = new List<Entry>();

			foreach (var entry in entries.ChildNodes.OfType<XmlElement>())
			{
				if (entry.Name != "SItemPortLoadoutEntryParams") continue;

				var className = entry.GetAttribute("entityClassName");
				Guid? reference = Guid.TryParse(entry.GetAttribute("entityClassReference"), out var guid) && guid != Guid.Empty ? guid : null;
				var children = entry.SelectSingleNode("loadout") is XmlElement nested ? Entries(nested) : null;

				list.Add(new Entry(entry.GetAttribute("itemPortName"), className.Length > 0 ? className : null, reference, children is { Count: > 0 } ? children : null));
			}

			return list;
		}

		/// <summary>
		/// A helper offset: position, and rotation in degrees about X, then Y, then Z
		/// </summary>
		private static Matrix4x4 Offset(XmlElement? offset)
		{
			if (offset == null) return Matrix4x4.Identity;

			var rotation = Vector(offset.SelectSingleNode("Rotation") as XmlElement) * (MathF.PI / 180);
			var position = Vector(offset.SelectSingleNode("Position") as XmlElement);

			return Matrix4x4.CreateRotationX(rotation.X) * Matrix4x4.CreateRotationY(rotation.Y) * Matrix4x4.CreateRotationZ(rotation.Z) * Matrix4x4.CreateTranslation(position);
		}

		private static Vector3 Vector(XmlElement? element)
		{
			if (element == null) return Vector3.Zero;

			static Single Value(XmlElement e, String name) => Single.TryParse(e.GetAttribute(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
			return new Vector3(Value(element, "x"), Value(element, "y"), Value(element, "z"));
		}
	}

	/// <summary>
	/// Works out an entity's default loadout from its record and those of the items it names
	/// </summary>
	public static class LoadoutResolver
	{
		/// <summary>
		/// How deep items within items are followed (a ship, its gimbal, the gun, the gun's optics...)
		/// </summary>
		public const Int32 DefaultMaxDepth = 8;

		/// <summary>
		/// The default loadout of the entity record at <paramref name="entityPath"/>, or null if there is no such record
		/// </summary>
		public static Loadout? Resolve(EntityRecordSource records, String entityPath, Int32 maxDepth = DefaultMaxDepth, CancellationToken cancellationToken = default)
		{
			if (records.Record(entityPath) is not { } entity) return null;

			var stack = new HashSet<String>(StringComparer.OrdinalIgnoreCase) { entity.Path };
			var entries = Entries(records, entity, entity.Loadout, 1, maxDepth, stack, cancellationToken).ToList();
			entries.AddRange(LandingGear(records, entityPath));
			return new Loadout(entity.Path, entity.Geometry, entries);
		}

		/// <summary>
		/// A vehicle's landing gear: not in its loadout but in the landing system its record names
		/// (<c>VehicleComponentParams landingSystem</c> → <c>VehicleLandingGearSystem</c>), each leg a
		/// model hung from a node of the vehicle ("helper_landing_gear_front")
		/// </summary>
		public static IEnumerable<LoadoutEntry> LandingGear(EntityRecordSource records, String entityPath)
		{
			if (records.Read(entityPath)?.SelectSingleNode(".//VehicleComponentParams[@landingSystem]") is not System.Xml.XmlElement vehicle
				|| !Guid.TryParse(vehicle.GetAttribute("landingSystem"), out var reference)
				|| reference == Guid.Empty
				|| records.PathOf(reference) is not { } systemPath
				|| records.Read(systemPath) is not { } system)
			{
				yield break;
			}

			foreach (var gear in system.SelectNodes(".//VehicleLandingGear")!.OfType<System.Xml.XmlElement>())
			{
				var bone = gear.GetAttribute("bone");
				var geometry = (gear.SelectSingleNode("geometry") as System.Xml.XmlElement)?.GetAttribute("path");
				if (String.IsNullOrEmpty(bone) || String.IsNullOrEmpty(geometry)) continue;

				yield return new LoadoutEntry(bone, "LandingGear", systemPath, geometry, null, null, bone, Matrix4x4.Identity, Array.Empty<LoadoutEntry>());
			}
		}

		private static List<LoadoutEntry> Entries(EntityRecordSource records, LoadoutRecord host, IReadOnlyList<LoadoutRecord.Entry> entries, Int32 depth, Int32 maxDepth, HashSet<String> stack, CancellationToken cancellationToken)
		{
			var list = new List<LoadoutEntry>(entries.Count);

			foreach (var entry in entries)
			{
				cancellationToken.ThrowIfCancellationRequested();

				var path = entry.Reference is { } reference ? records.PathOf(reference) : entry.ClassName is { } name ? records.EntityPath(name) : null;
				var item = path != null ? records.Record(path) : null;
				var (helper, offset) = host.Ports.TryGetValue(entry.Port, out var port) ? port : (entry.Port, Matrix4x4.Identity);

				// The item's own loadout, unless the entry gives one; not followed into an item that is
				// already being resolved further up (a cycle) or past the depth limit
				IReadOnlyList<LoadoutEntry> children = Array.Empty<LoadoutEntry>();

				if (item != null && depth < maxDepth && stack.Add(item.Path))
				{
					children = Entries(records, item, entry.Children ?? item.Loadout, depth + 1, maxDepth, stack, cancellationToken);
					stack.Remove(item.Path);
				}

				list.Add(new LoadoutEntry(entry.Port, item?.ClassName ?? entry.ClassName, item?.Path, item?.Geometry, item?.Material, item?.Palette, helper, offset, children));
			}

			return list;
		}

		/// <summary>
		/// The entity record whose model is <paramref name="geometry"/> (relative to Data, without
		/// extension) and that has a default loadout: records named like the model are tried, the full
		/// name first and then shorter ones ("anvl_arrow_ext" -> "anvl_arrow"); among several, the one
		/// with the shortest name. Null if none is found.
		/// </summary>
		/// <summary>
		/// Every entity record with a loadout that uses the model (a ship and its variants: the same
		/// hull fitted out differently), shortest name (the base ship) first
		/// </summary>
		public static IReadOnlyList<String> FindEntities(EntityRecordSource records, String geometry, CancellationToken cancellationToken = default)
		{
			const Int32 MaxRecords = 200;
			var key = GeometryKey(geometry);
			var name = Path.GetFileName(key);
			var found = new List<String>();

			foreach (var candidate in NameCandidates(name))
			{
				foreach (var path in records.EntityPathsStartingWith(candidate).Take(MaxRecords))
				{
					cancellationToken.ThrowIfCancellationRequested();
					if (found.Contains(path, StringComparer.OrdinalIgnoreCase)) continue;

					if (records.Record(path) is { Loadout.Count: > 0 } record && record.Geometries.Any(g => GeometryKey(g).Equals(key, StringComparison.OrdinalIgnoreCase)))
					{
						found.Add(path);
					}
				}

				// The model's own name found its ship; shorter candidates would only find other ships
				if (found.Count > 0) break;
			}

			return found.OrderBy(p => Path.GetFileNameWithoutExtension(p).Length).ThenBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
		}

		public static String? FindEntity(EntityRecordSource records, String geometry, CancellationToken cancellationToken = default)
		{
			const Int32 MaxRecords = 80;
			var key = GeometryKey(geometry);
			var name = Path.GetFileName(key);

			foreach (var candidate in NameCandidates(name))
			{
				var matches = records.EntityPathsStartingWith(candidate)
					.OrderBy(p => Path.GetFileNameWithoutExtension(p).Length)
					.ThenBy(p => p, StringComparer.OrdinalIgnoreCase)
					.Take(MaxRecords);

				foreach (var path in matches)
				{
					cancellationToken.ThrowIfCancellationRequested();

					if (records.Record(path) is { Loadout.Count: > 0 } record && record.Geometries.Any(g => GeometryKey(g).Equals(key, StringComparison.OrdinalIgnoreCase)))
					{
						return path;
					}
				}
			}

			return null;
		}

		/// <summary>
		/// A model path as records give it: relative to Data, no extension, '/'
		/// </summary>
		internal static String GeometryKey(String path)
		{
			path = path.Replace('\\', '/').TrimStart('/');
			if (path.StartsWith("Data/", StringComparison.OrdinalIgnoreCase)) path = path[5..];
			return Path.ChangeExtension(path, null) ?? String.Empty;
		}

		private static IEnumerable<String> NameCandidates(String name)
		{
			yield return name;

			for (var cut = name.LastIndexOf('_'); cut > 0 && name.IndexOf('_') < cut; cut = name.LastIndexOf('_', cut - 1))
			{
				yield return name[..cut];
			}
		}
	}
}
