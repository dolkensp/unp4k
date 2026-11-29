using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Xml;
using unforge;
using unp4k.archive.Content;
using unp4k.archive.Vfs;

namespace unp4k.archive.Models
{
	/// <summary>
	/// Where a placed model came from: a brush (static geometry in the .soc's chunk 0x0010) or an
	/// entity of the .soc's entity list (chunk 0x0004) that names its geometry
	/// </summary>
	public enum PlacementSource { Brush, Entity }

	/// <summary>
	/// A model placed in an object container. <paramref name="Path"/> is relative to Data with
	/// forward slashes; <paramref name="Transform"/> takes the model into the space the container
	/// was read in (System.Numerics row-vector convention: <c>Vector3.Transform(p, Transform)</c>).
	/// <paramref name="Material"/> replaces the model's own .mtl when set (relative to Data, as
	/// written: often without the extension); <paramref name="Palette"/> is the tint palette as
	/// written (<c>Libs/Foundry/Records/TintPalettes/…|entry</c>). <paramref name="Container"/> is
	/// the .soc it was read from.
	/// </summary>
	public readonly record struct PlacedGeometry(String Path, Matrix4x4 Transform, String? Material, String? Palette, PlacementSource Source, String Container);

	/// <summary>
	/// One brush of a .soc's geometry chunk: an index into <see cref="SocGeometry.Geometry"/>, its
	/// placement in the container, and indices into the material and palette lists (-1 for none).
	/// <paramref name="RenderFlags"/> is the brush's 32-bit render flag word (not decoded).
	/// </summary>
	public readonly record struct SocBrush(Int32 Geometry, Matrix4x4 Transform, Int32 Material, Int32 Palette, Vector3 BoundsMin, Vector3 BoundsMax, UInt32 RenderFlags);

	/// <summary>
	/// An entity of a .soc's entity list (CryXML chunk 0x0004) with its placement in the container
	/// and the geometry it names itself (<c>EntityGeometryResource</c>), if any. Entities that get
	/// their geometry from their class (<paramref name="ClassGuid"/>, a DataForge record) have none.
	/// </summary>
	public readonly record struct SocEntity(String Name, String EntityClass, Guid ClassGuid, Matrix4x4 Transform, String? Geometry, String? Material, String? Palette, Boolean Attached)
	{
		/// <summary>
		/// The light the entity gives (its <c>EntityComponentLight</c>), if any, as the entity sets
		/// it (what it leaves out takes the light class's defaults: see <see cref="LightComponent"/>)
		/// </summary>
		public SocLight? Light { get; init; }

		/// <summary>
		/// The entity's <c>EntityComponentLight</c> element, to read again over its class's defaults
		/// </summary>
		public XmlElement? LightComponent { get; init; }
	}

	/// <summary>
	/// The kind of a light (<c>lightType</c>): Omni and SoftOmni shine every way, Projector in a
	/// cone, Planar from a rectangle, Ambient fills a room softly, Directional like the sun
	/// </summary>
	public enum SocLightKind { Omni, SoftOmni, Projector, Planar, Ambient, Directional }

	/// <summary>
	/// One state of a light (<c>defaultState</c>, <c>auxiliaryState</c>, <c>emergencyState</c>,
	/// <c>cinematicState</c>, <c>offState</c>): the authored intensity (CryEngine units: about 1 for
	/// a typical lamp), and the colour (linear RGB, 0-1: the authored colour, tinted by the colour
	/// temperature when the light uses one)
	/// </summary>
	public readonly record struct SocLightState(String Name, Single Intensity, Vector3 Color, Single Temperature);

	/// <summary>
	/// A light entity's settings (<c>LightComponentParams</c>). It shines along its entity's +X
	/// axis (a projector's cone, a planar light's face); <paramref name="Radius"/> is how far it
	/// reaches, <paramref name="Fov"/> a projector's full cone angle in degrees,
	/// <paramref name="Width"/> × <paramref name="Height"/> a planar light's size, all in metres.
	/// <see cref="Default"/> is the state the ship is normally in.
	/// </summary>
	public sealed record SocLight(SocLightKind Kind, Single Radius, Single Fov, Single Width, Single Height, Single BulbRadius, Boolean CastsShadows, IReadOnlyList<SocLightState> States)
	{
		/// <summary>
		/// The normal state (<c>defaultState</c>; the first lit one if a light has none)
		/// </summary>
		public SocLightState Default => this.States.FirstOrDefault(s => s.Name == "defaultState") is { Name: not null } d ? d
			: this.States.FirstOrDefault(s => s.Intensity > 0) is { Name: not null } lit ? lit : new SocLightState("defaultState", 0, Vector3.One, 0);
	}

	/// <summary>
	/// A light placed by an object container: its entity's name, settings, and transform into the
	/// space the container was read in (it shines along the transform's +X axis)
	/// </summary>
	public readonly record struct PlacedLight(String Name, SocLight Light, Matrix4x4 Transform, String Container)
	{
		public Vector3 Position => this.Transform.Translation;

		public Vector3 Direction => Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitX, this.Transform));
	}

	/// <summary>
	/// A child object container listed in a .socpak's manifest (<c>&lt;ChildObjectContainers&gt;</c>).
	/// External children are other .socpak files placed at <paramref name="Transform"/>; internal ones
	/// are further .soc files in the same .socpak (lighting, effect and audio layers), in its space.
	/// </summary>
	public readonly record struct ObjectContainerChild(String Name, Boolean External, Boolean Visible, Matrix4x4 Transform);

	/// <summary>
	/// An object container attached to a vehicle by its entity record
	/// (<c>SVehicleObjectContainerParams</c>): the .socpak, the model node it hangs from, and the
	/// record's offset (position, and rotation as x/y/z Euler angles in degrees)
	/// </summary>
	public readonly record struct VehicleObjectContainer(String FileName, String BoneName, Vector3 OffsetPosition, Vector3 OffsetRotation);

	/// <summary>
	/// The static geometry chunk (type 0x0010) of a .soc: model, material and tint palette names,
	/// then placement records. See docs/other-formats.md.
	/// </summary>
	public sealed class SocGeometry
	{
		public const UInt16 ChunkType = 0x0010;

		/// <summary>
		/// Record type of a placed model (brush)
		/// </summary>
		public const Int32 BrushRecord = 1;

		/// <summary>
		/// Record type of a decal (136 bytes in every version; not decoded)
		/// </summary>
		public const Int32 DecalRecord = 16;

		private const Int32 NameSize = 256;
		private const Int32 DecalSize = 136;

		public Int32 Version { get; }
		public IReadOnlyList<String> Geometry { get; }
		public IReadOnlyList<String> Materials { get; }
		public IReadOnlyList<String> Palettes { get; }
		public SocBrush[] Brushes { get; }
		public Int32 Decals { get; }

		/// <summary>
		/// Bytes of placement records left unread: a record of a type whose size is not known stops
		/// the reading
		/// </summary>
		public Int32 UnreadBytes { get; }

		private SocGeometry(Int32 version, String[] geometry, String[] materials, String[] palettes, SocBrush[] brushes, Int32 decals, Int32 unread)
		{
			this.Version = version;
			this.Geometry = geometry;
			this.Materials = materials;
			this.Palettes = palettes;
			this.Brushes = brushes;
			this.Decals = decals;
			this.UnreadBytes = unread;
		}

		/// <summary>
		/// Size of a brush record: 176 bytes up to version 11, then 8 more per version
		/// (versions 8, 9, 10, 12, 13, 14 and 15 seen)
		/// </summary>
		public static Int32 BrushSize(Int32 version) => version <= 11 ? 176 : 176 + 8 * (version - 11);

		public static SocGeometry Read(ReadOnlySpan<Byte> chunk)
		{
			if (chunk.Length < 12) throw new InvalidDataException("Geometry chunk too short");

			var geometryCount = BinaryPrimitives.ReadInt32LittleEndian(chunk.Slice(4));
			var p = 8L + (Int64)geometryCount * NameSize;
			if (geometryCount < 0 || p + 4 > chunk.Length) throw new InvalidDataException("Bad geometry count");

			var geometry = ReadNames(chunk.Slice(8), geometryCount);
			var materialCount = BinaryPrimitives.ReadUInt16LittleEndian(chunk.Slice((Int32)p));
			var paletteCount = BinaryPrimitives.ReadUInt16LittleEndian(chunk.Slice((Int32)p + 2));
			p += 4;
			if (p + (Int64)(materialCount + paletteCount) * NameSize + 32 > chunk.Length) throw new InvalidDataException("Bad material or palette count");

			var materials = ReadNames(chunk.Slice((Int32)p), materialCount);
			p += materialCount * NameSize;
			var palettes = ReadNames(chunk.Slice((Int32)p), paletteCount);
			p += paletteCount * NameSize;

			// Version, then a bounding box (6 floats; empty in every file seen), then the records' size
			var version = BinaryPrimitives.ReadInt32LittleEndian(chunk.Slice((Int32)p));
			var recordBytes = BinaryPrimitives.ReadInt32LittleEndian(chunk.Slice((Int32)p + 28));
			p += 32;
			if (recordBytes < 0 || p + recordBytes > chunk.Length) throw new InvalidDataException("Bad record size");

			var records = chunk.Slice((Int32)p, recordBytes);
			var brushSize = BrushSize(version);

			// Count first, so the brush array is allocated once at its size
			var brushCount = 0;
			var decals = 0;
			var end = Walk(records, brushSize, ref brushCount, ref decals);

			var brushes = brushCount == 0 ? Array.Empty<SocBrush>() : new SocBrush[brushCount];
			var b = 0;
			for (var r = 0; r < end; )
			{
				var type = BinaryPrimitives.ReadInt32LittleEndian(records.Slice(r));
				if (type == BrushRecord)
				{
					brushes[b++] = ReadBrush(records.Slice(r, brushSize), version, geometry.Length, materials.Length, palettes.Length);
					r += brushSize;
				}
				else r += DecalSize;
			}

			return new SocGeometry(version, geometry, materials, palettes, brushes, decals, records.Length - end);
		}

		/// <summary>
		/// Walks the records as far as their sizes are known, counting them; returns where it stopped
		/// </summary>
		private static Int32 Walk(ReadOnlySpan<Byte> records, Int32 brushSize, ref Int32 brushes, ref Int32 decals)
		{
			var r = 0;
			while (r + 4 <= records.Length)
			{
				var type = BinaryPrimitives.ReadInt32LittleEndian(records.Slice(r));
				var size = type switch { BrushRecord => brushSize, DecalRecord => DecalSize, _ => 0 };
				if (size == 0 || r + size > records.Length) break;

				if (type == BrushRecord) brushes++;
				else decals++;
				r += size;
			}

			return r;
		}

		/// <summary>
		/// A brush record: type (1), a bounding box in container space (6 doubles, min then max), 4
		/// bytes (0), the render flags, the geometry index (u16), view distance and LOD ratios (u8 each,
		/// usually 100), a 3×4 row-major matrix of doubles (rotation and scale, translation in the
		/// fourth column), then version-dependent fields with the material and palette indices
		/// </summary>
		private static SocBrush ReadBrush(ReadOnlySpan<Byte> record, Int32 version, Int32 geometryCount, Int32 materialCount, Int32 paletteCount)
		{
			var min = new Vector3((Single)D(record, 4), (Single)D(record, 12), (Single)D(record, 20));
			var max = new Vector3((Single)D(record, 28), (Single)D(record, 36), (Single)D(record, 44));
			var flags = BinaryPrimitives.ReadUInt32LittleEndian(record.Slice(56));
			var geometry = (Int32)BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(60));

			// Row-major 3×4 (column-vector convention) to System.Numerics (row vectors): transposed
			var transform = new Matrix4x4(
				(Single)D(record, 64), (Single)D(record, 96), (Single)D(record, 128), 0,
				(Single)D(record, 72), (Single)D(record, 104), (Single)D(record, 136), 0,
				(Single)D(record, 80), (Single)D(record, 112), (Single)D(record, 144), 0,
				(Single)D(record, 88), (Single)D(record, 120), (Single)D(record, 152), 1);

			// Up to version 11: u16 at 160, flags (u16), material, palette; from 12: 8 bytes first
			var at = version <= 11 ? 164 : 170;
			var material = (Int32)BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(at));
			var palette = (Int32)BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(at + 2));

			return new SocBrush(
				geometry < geometryCount ? geometry : -1, transform,
				material < materialCount ? material : -1, palette < paletteCount ? palette : -1,
				min, max, flags);
		}

		private static Double D(ReadOnlySpan<Byte> data, Int32 offset) => BinaryPrimitives.ReadDoubleLittleEndian(data.Slice(offset));

		/// <summary>
		/// Fixed 256-byte NUL-padded names
		/// </summary>
		private static String[] ReadNames(ReadOnlySpan<Byte> data, Int32 count)
		{
			if (count == 0) return Array.Empty<String>();

			var names = new String[count];
			for (var i = 0; i < count; i++)
			{
				var field = data.Slice(i * NameSize, NameSize);
				var length = field.IndexOf((Byte)0);
				names[i] = Encoding.UTF8.GetString(length < 0 ? field : field.Slice(0, length));
			}

			return names;
		}
	}

	/// <summary>
	/// Options for <see cref="ObjectContainer.Read(VfsFile, Matrix4x4, ObjectContainerOptions?, ICollection{String}?)"/>
	/// </summary>
	public sealed class ObjectContainerOptions
	{
		/// <summary>
		/// How deep child containers are followed (the container itself is depth 0)
		/// </summary>
		public Int32 MaxDepth { get; init; } = 8;

		/// <summary>
		/// Entities that name their own geometry are placed too (doors, panels, signs, ladders)
		/// </summary>
		public Boolean IncludeEntities { get; init; } = true;

		/// <summary>
		/// External child containers (other .socpak files) are placed too
		/// </summary>
		public Boolean IncludeChildren { get; init; } = true;

		/// <summary>
		/// Internal layers (further .soc files inside the .socpak: lighting, effects and audio
		/// states) are read too: the visible ones listed in the manifest's children, and the
		/// streamed ones (<c>&lt;StreamingOCs&gt;</c>) whose name does not mark them as an
		/// emergency or alternative state
		/// </summary>
		public Boolean IncludeLayers { get; init; }

		/// <summary>
		/// Geometry for entities that do not name it themselves (most get it from their class):
		/// return the model path and an optional material, or null to skip the entity
		/// </summary>
		public Func<SocEntity, (String Geometry, String? Material)?>? EntityGeometry { get; init; }

		/// <summary>
		/// Lights are read too (see <see cref="ObjectContainer.ReadVehicle(XmlElement, VfsFile, ObjectContainerOptions?, ICollection{String}?, ICollection{PlacedLight}?)"/>)
		/// </summary>
		public Boolean IncludeLights { get; init; } = true;

		/// <summary>
		/// A light entity's class defaults (the <c>LightComponentParams</c> of its entity class
		/// record), by class: what an entity leaves out of its light comes from there
		/// </summary>
		public Func<Guid, XmlElement?>? LightDefaults { get; init; }
	}

	/// <summary>
	/// Reads the models placed by object containers (.socpak, or a bare .soc): static brushes,
	/// entities with geometry, and child containers, recursively, with their transforms
	/// </summary>
	public static class ObjectContainer
	{
		/// <summary>
		/// The models a container places, in its own space
		/// </summary>
		public static IReadOnlyList<PlacedGeometry> Read(VfsFile socpakOrSoc, ObjectContainerOptions? options = null) =>
			Read(socpakOrSoc, Matrix4x4.Identity, options);

		/// <summary>
		/// The models a container places, moved by <paramref name="transform"/> (for example the
		/// vehicle node it hangs from). Problems (missing children, cycles, the depth limit, chunks
		/// that do not read) go to <paramref name="warnings"/> rather than stopping the reading.
		/// </summary>
		public static IReadOnlyList<PlacedGeometry> Read(VfsFile socpakOrSoc, Matrix4x4 transform, ObjectContainerOptions? options = null, ICollection<String>? warnings = null, ICollection<PlacedLight>? lights = null)
		{
			var reader = new Reader(options ?? new ObjectContainerOptions(), ModelLoader.TopRoot(socpakOrSoc), warnings);
			reader.Container(socpakOrSoc, transform, 0);
			if (lights != null) foreach (var light in reader.Lights) lights.Add(light);
			return reader.Placed;
		}

		/// <summary>
		/// The object containers of a vehicle placed by its entity record (DataForge XML of an
		/// <c>EntityClassDefinition</c> with <c>SVehicleObjectContainerParams</c>): each hangs from the
		/// node of <paramref name="modelFile"/> (the vehicle's .cga/.cgf) named by its boneName; the
		/// record's offset is used only when the model has no such node. The lights they place go to
		/// <paramref name="lights"/>, in the vehicle's space.
		/// </summary>
		public static IReadOnlyList<PlacedGeometry> ReadVehicle(XmlElement entityRecord, VfsFile modelFile, ObjectContainerOptions? options = null, ICollection<String>? warnings = null, ICollection<PlacedLight>? lights = null)
		{
			var root = ModelLoader.TopRoot(modelFile);
			var nodes = ModelNodes.Read(modelFile.ReadAllBytes());
			var reader = new Reader(options ?? new ObjectContainerOptions(), root, warnings);

			foreach (var container in VehicleContainers(entityRecord))
			{
				if (ModelLoader.ResolveData(root, container.FileName) is not { } file)
				{
					warnings?.Add($"Object container not found: {container.FileName}");
					continue;
				}

				reader.Container(file, Placement(container, nodes), 0);
			}

			if (lights != null) foreach (var light in reader.Lights) lights.Add(light);
			return reader.Placed;
		}

		/// <summary>
		/// Where a vehicle's container goes in the vehicle's model: the node's transform, or the
		/// record's offset when the model has no node of that name
		/// </summary>
		public static Matrix4x4 Placement(VehicleObjectContainer container, IReadOnlyList<(String Name, Matrix4x4 Transform)> nodes)
		{
			foreach (var (name, transform) in nodes)
			{
				if (String.Equals(name, container.BoneName, StringComparison.OrdinalIgnoreCase)) return transform;
			}

			// CryEngine's Ang3 order: X, then Y, then Z (row vectors: X * Y * Z)
			var r = container.OffsetRotation * (MathF.PI / 180);
			return Matrix4x4.CreateRotationX(r.X) * Matrix4x4.CreateRotationY(r.Y) * Matrix4x4.CreateRotationZ(r.Z) * Matrix4x4.CreateTranslation(container.OffsetPosition);
		}

		/// <summary>
		/// The <c>SVehicleObjectContainerParams</c> of an entity record
		/// </summary>
		public static IReadOnlyList<VehicleObjectContainer> VehicleContainers(XmlElement entityRecord)
		{
			var list = new List<VehicleObjectContainer>();
			foreach (XmlElement element in entityRecord.GetElementsByTagName("SVehicleObjectContainerParams"))
			{
				var fileName = element.GetAttribute("fileName");
				if (fileName.Length == 0) continue;

				var position = element.SelectSingleNode("Offset/Position") as XmlElement;
				var rotation = element.SelectSingleNode("Offset/Rotation") as XmlElement;
				list.Add(new VehicleObjectContainer(fileName, element.GetAttribute("boneName"), XyzAttributes(position), XyzAttributes(rotation)));
			}

			return list;
		}

		/// <summary>
		/// The static geometry and entities of a .soc
		/// </summary>
		public static (SocGeometry[] Geometry, IReadOnlyList<SocEntity> Entities) ReadScene(ReadOnlySpan<Byte> soc, ICollection<String>? warnings = null)
		{
			var chunks = SocFile.ReadChunks(soc);
			var count = 0;
			foreach (var chunk in chunks) if (chunk.Type == SocGeometry.ChunkType) count++;

			var geometry = new SocGeometry[count];
			var g = 0;
			IReadOnlyList<SocEntity> entities = Array.Empty<SocEntity>();

			foreach (var chunk in chunks)
			{
				if (chunk.Offset < 0 || chunk.Size < 0 || (Int64)chunk.Offset + chunk.Size > soc.Length)
				{
					warnings?.Add($"Chunk {chunk.Id} lies outside the file");
					continue;
				}

				var data = soc.Slice(chunk.Offset, chunk.Size);
				try
				{
					if (chunk.Type == SocGeometry.ChunkType) geometry[g++] = SocGeometry.Read(data);
					else if (chunk.Type == 0x0004) entities = ReadEntities(data);
				}
				catch (Exception ex) when (ex is InvalidDataException or XmlException or FormatException or IOException)
				{
					warnings?.Add($"Chunk {chunk.Id} (0x{chunk.Type:X4}) not read: {ex.Message}");
				}
			}

			if (g < geometry.Length) Array.Resize(ref geometry, g);
			return (geometry, entities);
		}

		/// <summary>
		/// The entities of an entity chunk (CryXML, or XML text): placement (<c>Pos</c>,
		/// <c>Rotate</c> as w,x,y,z, <c>Scale</c>; container space, also for entities attached to
		/// another) and the geometry and material named by <c>EntityGeometryResource</c>
		/// </summary>
		public static IReadOnlyList<SocEntity> ReadEntities(ReadOnlySpan<Byte> chunk)
		{
			var document = LoadXml(chunk);
			var list = new List<SocEntity>();
			if (document?.DocumentElement == null) return list;

			foreach (XmlElement entity in document.GetElementsByTagName("Entity"))
			{
				var entityClass = entity.GetAttribute("EntityClass");
				if (entityClass.Length == 0) continue;

				var transform = Matrix4x4.CreateScale(ParseScale(entity.GetAttribute("Scale")))
					* Matrix4x4.CreateFromQuaternion(ParseQuaternion(entity.GetAttribute("Rotate")))
					* Matrix4x4.CreateTranslation(ParseVector(entity.GetAttribute("Pos")));

				String? geometry = null, material = null;
				if (entity.SelectSingleNode("PropertiesDataCore/EntityGeometryResource//*[@__type='GlobalResourceGeometry']") is XmlElement resource)
				{
					geometry = NullIfEmpty(resource.GetAttribute("path"));
					material = NullIfEmpty((resource.ParentNode?.SelectSingleNode("*[@__type='GlobalResourceMaterial']") as XmlElement)?.GetAttribute("path"));
				}

				var palette = NullIfEmpty((entity.SelectSingleNode("RenderProxy") as XmlElement)?.GetAttribute("Palette"));
				Guid.TryParse(entity.GetAttribute("EntityClassGUID"), out var classGuid);

				list.Add(new SocEntity(entity.GetAttribute("Name"), entityClass, classGuid, transform, geometry, material, palette, entity.HasAttribute("ParentEntityCryGUID"))
				{
					Light = entity.SelectSingleNode("PropertiesDataCore/EntityComponentLight") is XmlElement light ? ReadLight(light) : null,
					LightComponent = entity.SelectSingleNode("PropertiesDataCore/EntityComponentLight") as XmlElement,
				});
			}

			return list;
		}

		/// <summary>
		/// A light's settings from its <c>LightComponentParams</c>. A setting the light leaves out
		/// (entities are rarely <c>__fullyInstanced</c>) comes from <paramref name="defaults"/>, its
		/// class's <c>LightComponentParams</c> (the <c>Light</c> entity class), when given. Lights
		/// in a light group are stored inactive (<c>active="0"</c>: the group switches them on), so
		/// that is not read as off.
		/// </summary>
		public static SocLight ReadLight(XmlElement light, XmlElement? defaults = null)
		{
			String? Text(String path) => (light.SelectSingleNode(path) ?? defaults?.SelectSingleNode(path)) is XmlAttribute a ? a.Value : null;
			Single Number(String path, Single fallback = 0) => Single.TryParse(Text(path), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : fallback;

			if (!Enum.TryParse<SocLightKind>(Text("@lightType"), ignoreCase: true, out var kind)) kind = SocLightKind.Omni;

			var useTemperature = Text("@useTemperature") == "1";
			var states = new List<SocLightState>();
			foreach (var name in new[] { "defaultState", "auxiliaryState", "emergencyState", "cinematicState", "offState" })
			{
				if (light.SelectSingleNode(name) is null && defaults?.SelectSingleNode(name) is null) continue;

				var color = new Vector3(Number(name + "/color/@r", 1), Number(name + "/color/@g", 1), Number(name + "/color/@b", 1));
				var temperature = Number(name + "/@temperature");
				if (useTemperature && temperature > 0) color *= Kelvin(temperature);

				states.Add(new SocLightState(name, Number(name + "/@intensity"), color, useTemperature ? temperature : 0));
			}

			return new SocLight(kind, Number("sizeParams/@lightRadius"), Number("projectorParams/@FOV"), Number("sizeParams/@planeWidth"), Number("sizeParams/@planeHeight"),
				Number("sizeParams/@bulbRadius"), Text("shadowParams/@shadowCasting") == "1", states);
		}

		/// <summary>
		/// The colour of a black body at <paramref name="kelvin"/> (1,000-40,000 K), linear RGB with
		/// its brightest channel 1 (Tanner Helland's fit, then sRGB to linear)
		/// </summary>
		public static Vector3 Kelvin(Single kelvin)
		{
			var t = Math.Clamp(kelvin, 1000, 40000) / 100;
			Single r = t <= 66 ? 255 : 329.698727446f * MathF.Pow(t - 60, -0.1332047592f);
			Single g = t <= 66 ? 99.4708025861f * MathF.Log(t) - 161.1195681661f : 288.1221695283f * MathF.Pow(t - 60, -0.0755148492f);
			Single b = t >= 66 ? 255 : t <= 19 ? 0 : 138.5177312231f * MathF.Log(t - 10) - 305.0447927307f;

			static Single Linear(Single srgb)
			{
				var c = Math.Clamp(srgb / 255, 0, 1);
				return c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
			}

			return new Vector3(Linear(r), Linear(g), Linear(b));
		}

		/// <summary>
		/// The child containers in a .socpak manifest (<c>&lt;ChildObjectContainers&gt;&lt;Child&gt;</c>:
		/// <c>external</c>, <c>name</c>, <c>visible</c>, <c>pos</c>, <c>rot</c> as w,x,y,z, <c>scale</c>)
		/// and the streamed layers (<c>&lt;StreamingOCs&gt;</c> below the main .soc), as internal children
		/// </summary>
		public static IReadOnlyList<ObjectContainerChild> ReadManifest(ReadOnlySpan<Byte> manifest)
		{
			var document = LoadXml(manifest);
			var list = new List<ObjectContainerChild>();
			if (document?.DocumentElement == null) return list;

			foreach (XmlElement child in document.DocumentElement.SelectNodes("ChildObjectContainers/Child")!)
			{
				var transform = Matrix4x4.CreateScale(ParseScale(child.GetAttribute("scale")))
					* Matrix4x4.CreateFromQuaternion(ParseQuaternion(child.GetAttribute("rot")))
					* Matrix4x4.CreateTranslation(ParseVector(child.GetAttribute("pos")));

				list.Add(new ObjectContainerChild(child.GetAttribute("name"), child.GetAttribute("external") == "1", child.GetAttribute("visible") != "0", transform));
			}

			// Streamed layers: the main .soc lists the others beneath it
			foreach (XmlElement layer in document.DocumentElement.SelectNodes("StreamingOCs/OC/StreamingOCs//OC")!)
			{
				var name = layer.GetAttribute("name");
				if (name.Length > 0) list.Add(new ObjectContainerChild(Path.ChangeExtension(name, null), false, !IsAlternativeState(name), Matrix4x4.Identity));
			}

			return list;
		}

		/// <summary>
		/// Layers for a state other than the normal one (<c>…_VFX_Emergency.soc</c>, <c>…_Off.soc</c>, <c>…_Damaged.soc</c>)
		/// </summary>
		private static Boolean IsAlternativeState(String name)
		{
			var stem = Path.GetFileNameWithoutExtension(name);
			return stem.Contains("emergency", StringComparison.OrdinalIgnoreCase) || stem.EndsWith("_off", StringComparison.OrdinalIgnoreCase)
				|| stem.Contains("damaged", StringComparison.OrdinalIgnoreCase);
		}

		private sealed class Reader(ObjectContainerOptions options, VfsFolder root, ICollection<String>? warnings)
		{
			public List<PlacedGeometry> Placed { get; } = new();

			public List<PlacedLight> Lights { get; } = new();

			// Containers being read (the chain from the outermost): a container may appear many times, but not inside itself
			private readonly HashSet<String> _open = new(StringComparer.OrdinalIgnoreCase);

			public void Container(VfsFile file, Matrix4x4 transform, Int32 depth)
			{
				if (depth > options.MaxDepth)
				{
					warnings?.Add($"{file.FullPath}: deeper than {options.MaxDepth} containers; not read");
					return;
				}

				if (!this._open.Add(file.FullPath))
				{
					warnings?.Add($"{file.FullPath}: contains itself; not read again");
					return;
				}

				try
				{
					if (!file.IsContainer)
					{
						this.Scene(file, transform);
						return;
					}

					var folder = file.MountAsync().GetAwaiter().GetResult();
					var stem = Path.GetFileNameWithoutExtension(file.Name);
					var soc = folder.FindFile(stem + ".soc");
					if (soc == null)
					{
						foreach (var candidate in folder.Files)
						{
							if (candidate.Name.EndsWith(".soc", StringComparison.OrdinalIgnoreCase)) { soc = candidate; break; }
						}
					}

					if (soc != null) this.Scene(soc, transform);
					else warnings?.Add($"{file.FullPath}: no .soc");

					if (folder.FindFile(stem + ".xml") is not { } manifestFile) return;

					IReadOnlyList<ObjectContainerChild> children;
					try
					{
						children = ReadManifest(manifestFile.ReadAllBytes());
					}
					catch (Exception ex) when (ex is XmlException or FormatException or IOException)
					{
						warnings?.Add($"{manifestFile.FullPath}: not read: {ex.Message}");
						return;
					}

					foreach (var child in children)
					{
						if (child.External)
						{
							if (!options.IncludeChildren) continue;

							if (ModelLoader.ResolveData(root, child.Name) is { } childFile) this.Container(childFile, child.Transform * transform, depth + 1);
							else warnings?.Add($"{file.FullPath}: child container not found: {child.Name}");
						}
						else if (child.Visible && (options.IncludeLayers || options.IncludeLights))
						{
							// A ship's lights are mostly in its lighting layers (…_DEFAULT): read for
							// their lights alone when layers are not wanted
							var layer = folder.ResolveAsync(child.Name.Replace('\\', '/') + ".soc").GetAwaiter().GetResult() as VfsFile;
							if (layer != null && layer != soc) this.Scene(layer, child.Transform * transform, lightsOnly: !options.IncludeLayers);
						}
					}
				}
				catch (Exception ex) when (ex is IOException or InvalidDataException)
				{
					warnings?.Add($"{file.FullPath}: not read: {ex.Message}");
				}
				finally
				{
					this._open.Remove(file.FullPath);
				}
			}

			private void Scene(VfsFile soc, Matrix4x4 transform, Boolean lightsOnly = false)
			{
				var (geometry, entities) = ReadScene(soc.ReadAllBytes(), warnings);
				var container = soc.FullPath;

				if (lightsOnly)
				{
					foreach (var entity in entities)
					{
						if (entity.LightComponent is { } light) this.Lights.Add(new PlacedLight(entity.Name, ReadLight(light, options.LightDefaults?.Invoke(entity.ClassGuid)), entity.Transform * transform, container));
					}

					return;
				}

				foreach (var chunk in geometry)
				{
					if (chunk.UnreadBytes > 0) warnings?.Add($"{container}: {chunk.UnreadBytes:N0} bytes of placements of an unknown kind not read");

					// Each model's path once per chunk, not once per brush
					var paths = new String[chunk.Geometry.Count];
					for (var i = 0; i < paths.Length; i++) paths[i] = DataPath(chunk.Geometry[i]);

					foreach (var brush in chunk.Brushes)
					{
						if (brush.Geometry < 0) continue;

						this.Placed.Add(new PlacedGeometry(paths[brush.Geometry], brush.Transform * transform,
							brush.Material >= 0 ? chunk.Materials[brush.Material] : null,
							brush.Palette >= 0 ? chunk.Palettes[brush.Palette] : null,
							PlacementSource.Brush, container));
					}
				}

				if (options.IncludeLights)
				{
					foreach (var entity in entities)
					{
						if (entity.LightComponent is { } light) this.Lights.Add(new PlacedLight(entity.Name, ReadLight(light, options.LightDefaults?.Invoke(entity.ClassGuid)), entity.Transform * transform, container));
					}
				}

				if (!options.IncludeEntities) return;

				foreach (var entity in entities)
				{
					var geometryPath = entity.Geometry;
					var material = entity.Material;
					if (geometryPath == null && options.EntityGeometry?.Invoke(entity) is { } resolved) (geometryPath, material) = resolved;
					if (geometryPath == null) continue;

					this.Placed.Add(new PlacedGeometry(DataPath(geometryPath), entity.Transform * transform, material, entity.Palette, PlacementSource.Entity, container));
				}
			}
		}

		/// <summary>
		/// A path relative to Data with forward slashes
		/// </summary>
		public static String DataPath(String path)
		{
			path = path.Replace('\\', '/').TrimStart('/');
			return path.StartsWith("Data/", StringComparison.OrdinalIgnoreCase) ? path.Substring(5) : path;
		}

		private static XmlDocument? LoadXml(ReadOnlySpan<Byte> data)
		{
			var start = 0;
			while (start < data.Length && data[start] is (Byte)' ' or (Byte)'\t' or (Byte)'\r' or (Byte)'\n' or 0xEF or 0xBB or 0xBF) start++;

			if (start < data.Length && data[start] == (Byte)'<')
			{
				var document = new XmlDocument();
				document.LoadXml(Encoding.UTF8.GetString(data.Slice(start)));
				return document;
			}

			return CryXmlSerializer.ReadStream(new MemoryStream(data.ToArray()), ByteOrderEnum.AutoDetect, writeLog: false);
		}

		private static String? NullIfEmpty(String? value) => String.IsNullOrEmpty(value) ? null : value;

		private static Vector3 XyzAttributes(XmlElement? element) => element == null ? Vector3.Zero : new Vector3(
			ParseFloat(element.GetAttribute("x")), ParseFloat(element.GetAttribute("y")), ParseFloat(element.GetAttribute("z")));

		private static Single ParseFloat(String value) => Single.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : 0;

		/// <summary>
		/// "x,y,z" (missing parts are 0)
		/// </summary>
		internal static Vector3 ParseVector(String value)
		{
			if (value.Length == 0) return Vector3.Zero;

			Span<Single> v = stackalloc Single[3];
			var count = ParseFloats(value, v);
			return count == 0 ? Vector3.Zero : new Vector3(v[0], v[1], v[2]);
		}

		/// <summary>
		/// One value (uniform) or "x,y,z"; missing is 1
		/// </summary>
		internal static Vector3 ParseScale(String value)
		{
			if (value.Length == 0) return Vector3.One;

			Span<Single> v = stackalloc Single[3];
			var count = ParseFloats(value, v);
			if (count == 0) return Vector3.One;
			return count == 1 ? new Vector3(v[0]) : new Vector3(v[0], v[1], v[2]);
		}

		/// <summary>
		/// CryEngine order: "w,x,y,z"; identity when missing or degenerate
		/// </summary>
		internal static Quaternion ParseQuaternion(String value)
		{
			if (value.Length == 0) return Quaternion.Identity;

			Span<Single> v = stackalloc Single[4];
			if (ParseFloats(value, v) != 4) return Quaternion.Identity;

			var q = new Quaternion(v[1], v[2], v[3], v[0]);
			return q.LengthSquared() > 1e-8f ? Quaternion.Normalize(q) : Quaternion.Identity;
		}

		private static Int32 ParseFloats(ReadOnlySpan<Char> text, Span<Single> values)
		{
			values.Clear();
			var count = 0;
			while (count < values.Length && text.Length > 0)
			{
				var comma = text.IndexOf(',');
				var part = comma < 0 ? text : text.Slice(0, comma);
				if (!Single.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out values[count])) return 0;
				count++;
				text = comma < 0 ? ReadOnlySpan<Char>.Empty : text.Slice(comma + 1);
			}

			return count;
		}
	}

	/// <summary>
	/// The node table of an #ivo model (chunk 0x70697FDA in the .cga/.cgf/.skin): each node's name and
	/// its placement in the model (the 3×4 matrix at the start of each 208-byte node; see
	/// docs/ivo-format.md)
	/// </summary>
	public static class ModelNodes
	{
		private const UInt32 Magic = 0x6F766923; // "#ivo"
		private const UInt32 ChunkNodes = 0x70697FDA;
		private const Int32 NodeTableOffset = 64;
		private const Int32 NodeSize = 208;

		public static IReadOnlyList<(String Name, Matrix4x4 Transform)> Read(ReadOnlySpan<Byte> modelFile)
		{
			if (modelFile.Length < 16 || BinaryPrimitives.ReadUInt32LittleEndian(modelFile) != Magic) return Array.Empty<(String, Matrix4x4)>();

			var count = BinaryPrimitives.ReadInt32LittleEndian(modelFile.Slice(8));
			var table = BinaryPrimitives.ReadInt32LittleEndian(modelFile.Slice(12));
			if (count < 0 || table < 16 || table + count * 16L > modelFile.Length) return Array.Empty<(String, Matrix4x4)>();

			for (var c = 0; c < count; c++)
			{
				var entry = modelFile.Slice(table + c * 16);
				if (BinaryPrimitives.ReadUInt32LittleEndian(entry) != ChunkNodes) continue;

				var offset = BinaryPrimitives.ReadInt64LittleEndian(entry.Slice(8));
				if (offset < 0 || offset + NodeTableOffset > modelFile.Length) break;
				return ReadChunk(modelFile.Slice((Int32)offset));
			}

			return Array.Empty<(String, Matrix4x4)>();
		}

		/// <summary>
		/// Header: node count at 4, then two counts of 16-bit entries at 12 and 16 that follow the
		/// nodes, and the length of the NUL-separated name table that follows those at 20
		/// </summary>
		private static IReadOnlyList<(String Name, Matrix4x4 Transform)> ReadChunk(ReadOnlySpan<Byte> chunk)
		{
			var count = BinaryPrimitives.ReadInt32LittleEndian(chunk.Slice(4));
			var extraA = BinaryPrimitives.ReadInt32LittleEndian(chunk.Slice(12));
			var extraB = BinaryPrimitives.ReadInt32LittleEndian(chunk.Slice(16));
			var namesLength = BinaryPrimitives.ReadInt32LittleEndian(chunk.Slice(20));
			var namesAt = NodeTableOffset + (Int64)count * NodeSize + ((Int64)extraA + extraB) * 2;
			if (count <= 0 || extraA < 0 || extraB < 0 || namesLength < 0 || namesAt + namesLength > chunk.Length) return Array.Empty<(String, Matrix4x4)>();

			var names = chunk.Slice((Int32)namesAt, namesLength);
			var nodes = new (String, Matrix4x4)[count];

			for (var n = 0; n < count; n++)
			{
				var end = names.IndexOf((Byte)0);
				var name = end < 0 ? names : names.Slice(0, end);
				names = end < 0 ? ReadOnlySpan<Byte>.Empty : names.Slice(end + 1);

				var m = chunk.Slice(NodeTableOffset + n * NodeSize);
				nodes[n] = (Encoding.UTF8.GetString(name), new Matrix4x4(
					F(m, 0), F(m, 16), F(m, 32), 0,
					F(m, 4), F(m, 20), F(m, 36), 0,
					F(m, 8), F(m, 24), F(m, 40), 0,
					F(m, 12), F(m, 28), F(m, 44), 1));
			}

			return nodes;
		}

		private static Single F(ReadOnlySpan<Byte> data, Int32 offset) => BinaryPrimitives.ReadSingleLittleEndian(data.Slice(offset));
	}
}
