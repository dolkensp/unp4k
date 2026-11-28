# Other Star Citizen formats (as read by unp4k)

Findings from a live `Data.p4k`. "Unknown" means not decoded yet.

## CryXML in other clothing

Many files are CryXML (`CryXmlB`) whatever their extension, e.g. `Libs/CIGAudio/CIGAudioData.bin`,
`.rmxml`, `.entxml` and `.xml`. Two things the converter has to handle:

- **Names that are not valid XML.** Element names can be `0`, `1`… (`CIGAudioData.bin`) or empty
  (`.rmxml` room maps). They are written readably: `_0`, `_`.
- **XML namespaces.** Some files are SpreadsheetML (`Libs/Communication/Voice`): CryXML keeps
  `xmlns` declarations and prefixed names (`ss:Type`) as plain strings. They are turned back into
  namespaces; a prefix that is never declared becomes part of the name (`ss_Type`).
- **Empty strings and shared tails.** An empty string is a real value, not a missing one. An
  offset that does not start a string points into one (strings share their tails), so it reads
  from there to the string's end.

A sweep of 300 random `.socpak` containers (3,785 CryXML/XML files: `.entxml`, `.xml`, `.soc`,
`.rmxml`, `.ale`, `.rmp`) converts every file to well-formed XML.

`CIGAudioData.bin` is the audio logic: 14 triggers (`Play_AMB_PT_Bush`…), 14 parameters
(`GP_PT_MAT_Sand`, `GP_PT_Biome_Altitude`…), 20 RTPCs, 7 events, and 105 logic graphs with
their nodes, links and editor positions. The node classes are listed in `LogicNodeClasses.xml`
beside it.

## CryGUID

CryEngine writes GUIDs as two little-endian 64-bit halves (high, low), formatted
`hhhhhhhh-hhhh-hhhh-llll-llllllllllll`. The bytes
`e2 10 6c 52 66 e9 83 42 a8 49 87 dd 31 3d 37 3b` are `4283e966-526c-10e2-3b37-3d31dd8749a8`.
This is not .NET's `Guid` byte order. DataForge record references found in `.brmp` and `.chf`
files use this layout.

## Object containers (`.socpak`)

A `.socpak` is a zip archive (10,631 in `Data.p4k`) holding a piece of a level:

| File | Contents |
|---|---|
| `name.xml` | manifest: version, entity counts, bounds, child containers (`<ChildObjectContainers>`), and `crcSOC`, the **CRC-32C of the `.soc`** |
| `name_editor.xml` | editor data |
| `name.soc` | the scene: a chunk file (below) |
| `name.brmp` | the entities, below |
| `name.altg` | `ALTG`, below |
| `name.rmxml` | room map (CryXML): rooms linked by `SuperGUID` pairs, with `Distance` and `Features` |
| `name/entdata/*.entxml` | one entity each (CryXML), e.g. a child container's placement |
| textures, `.cgf` models | some containers carry their own |

### Entity lists (`.brmp`)

| Offset | Size | Field |
|---|---|---|
| 0 | 4 | `BMRP` |
| 4 | 4 | varies (unknown; reads as a float in some: -4.0, 0, 1e10) |
| 8 | 12 | zero |
| 20 | 4 | static entity count (the manifest's `entityCountStatic`) |
| 24 | 4 | dynamic entity count (`entityCountDynamic`) |
| 28 | 16 × n | CryGUIDs: the static entities, then the dynamic ones |

The static entities are the `.soc`'s (every one matches an `EntityCryGUID` there); the dynamic
ones are not in the `.soc`. The preview names the static ones (class and position) from it.

### `.altg`

`ALTG`, 4 zero bytes, a version (6) at 8, 16 zero bytes, and an entry count at 28; then entries
of varying size: floats, including bounding boxes (6 floats, min then max), and 32-bit values
that look like hashes. Not decoded; the preview lists the bounding boxes it finds and the hex.

### Chunk files (`.soc`, older `.cgf`)

`CrChF`, a version (`0x746`) at 4, the chunk count at 8 and the chunk table offset at 12. Each
table entry is 16 bytes:

| Offset | Size | Field |
|---|---|---|
| 0 | 2 | type |
| 2 | 2 | version |
| 4 | 4 | id |
| 8 | 4 | size |
| 12 | 4 | offset |

`.soc` chunk types seen:

| Type | Contents |
|---|---|
| `0x0002` | header (4 bytes) |
| `0x0004` | the container's entities, CryXML: names, classes, positions, rotations, components, tags |
| `0x000E` | visibility areas and portals (`visarea002`, `portal002`) |
| `0x0010` | static geometry ("brushes"): model, material and palette names, then placements (below) |
| `0x0008`, `0x0009` | binary records keyed by GUID (unknown) |

The preview shows a chunk file as XML: each chunk with what it holds, the CryXML converted, and
the names in binary chunks listed. Some `.cgf` models inside containers use this older format
rather than `#ivo`; the 3D preview does not read them yet.

#### Static geometry (chunk `0x0010`)

Read by `SocGeometry.Read`; `ObjectContainer.Read` places everything (below). Little-endian
throughout; names are fixed 256-byte, NUL-padded fields.

| Offset | Size | Field |
|---|---|---|
| 0 | 4 | 0 |
| 4 | 4 | model count *g* |
| 8 | 256 × *g* | model paths, relative to Data (some start `data/`) |
| | 2 | material count *m* |
| | 2 | tint palette count *t* |
| | 256 × *m* | material paths (`.mtl` without the extension) |
| | 256 × *t* | tint palettes, `Libs/Foundry/Records/TintPalettes/…` plus an optional `\|entry` |
| | 4 | version (8, 9, 10, 12, 13, 14, 15; 15 in 87% of files) |
| | 24 | bounding box, 6 floats: −FLT_MAX ×3, +FLT_MAX ×3 in every file |
| | 4 | size in bytes of the records that follow (they run to the chunk's end) |
| | | records, each starting with its type (u32) |

Brush record (type 1), 176 bytes up to version 10 and 8 more per version from 12 (184, 192, 200,
208 for 12–15):

| Offset | Size | Field |
|---|---|---|
| 0 | 4 | type (1) |
| 4 | 48 | bounding box in container space, 6 doubles (min x y z, max x y z) |
| 52 | 4 | 0 |
| 56 | 4 | render flags (e.g. `0x20B83008`; not decoded) |
| 60 | 2 | model index; `0xFFFF` = none (74 of 1.2 million) |
| 62 | 2 | view distance and LOD ratios, a byte each (usually 100, 100) |
| 64 | 96 | 3 × 4 row-major matrix of **doubles**: rotation (× scale) in the first three columns, translation in the fourth. It places the model in the container. |
| 160 | | version ≤ 10: u16 (0), u16 flags (8 or 0xA), **u16 material index**, **u16 palette index**, 8 bytes |
| 160 | | version ≥ 12: 8 bytes (0), u16 flags (8, 0xC, 0x28), **u16 material index**, **u16 palette index**, a byte (0–15, unknown), a byte (0xFF in 99.9%), then zeros and rare values |

Material and palette indices are `0xFFFF` for none. A material replaces the model's own `.mtl`.
An out-of-range palette index (only seen as 0 when the list is empty) means none.

Decal records (type 16) are 136 bytes in every version (not decoded: they appear to hold a
bounding box, a quaternion as doubles, a position and a size; the decal's projection). Type 9 (360 bytes in version 13) occurs in 10
`.soc` files only; reading stops at an unknown type.

Checked on all 10,631 `.socpak` files in `Data.p4k` (3.39 million brushes, 41,600 entities with
geometry): no errors, and every record walk ends exactly at the chunk's end except those 10. In a
sample of 2,285 chunks (1.21 million brushes) every matrix is orthogonal with a positive
determinant (no mirroring): 69% unit scale, 31% uniform scale, none non-uniform. 99.6% of the
model paths in ship containers resolve to a file (the rest are missing from the archive).

#### Entities with geometry (chunk `0x0004`)

Entities carry their own placement: `Pos` (x,y,z), `Rotate` (quaternion **w,x,y,z**, identity
when absent) and `Scale` (one value or x,y,z). Positions are in the container's space even for
entities attached to another one (`ParentEntityCryGUID`, `AttachmentTarget`,
`ParentOffsetPos/Rot`): the attachment is already applied. An entity names its geometry with
`PropertiesDataCore/EntityGeometryResource/…/Geometry[@__type='GlobalResourceGeometry']/@path`
(a `GlobalResourceMaterial` sibling may override the material) and its tint with
`RenderProxy/@Palette`. Most entity classes (doors, panels, lights) get their geometry from their
class instead: `EntityClassGUID` is the DataForge record whose `SGeometryResourceParams` holds
it. `ObjectContainerOptions.EntityGeometry` lets the caller look those up.

#### Placing containers

- **The `.socpak`'s scene** is `name.soc`; everything in it is in the container's space.
- **Child containers** are listed in the manifest (`name.xml`): `<ChildObjectContainers><Child
  external="1" name="Data/objectcontainers/…/x.socpak" pos="x,y,z" rot="w,x,y,z" />`. The child
  is placed at that transform in the parent's space (and so on, recursively). `external="0"`
  children, and the `<StreamingOCs>` below the main `.soc`, are further `.soc` layers in the same
  `.socpak` and space (lighting, effects, audio, emergency states); they hold almost no geometry
  and are left out by default (`ObjectContainerOptions.IncludeLayers`).
- **Vehicles** list their containers in the entity record: `<SVehicleObjectContainerParams
  fileName="ObjectContainers/Ships/DRAK/ironclad/hold.socpak" boneName="drak_ironclad">` with
  `<Offset><Rotation x y z /><Position x y z /></Offset>` (Euler degrees). The container hangs
  from the node `boneName` of the vehicle's model (the node's matrix in the #ivo node chunk is
  already in model space). The offset is a copy of that node's placement, not added to it: over
  4,639 containers of 1,103 vehicle records, the offset equals the node's translation in 87% and
  its rotation in 99%; most of the rest are centimetres off, and 224 are metres off (Valkyrie
  wing-light containers have a 0.25 m offset on a node 11 m out, which looks bone-relative).
  `ObjectContainer.ReadVehicle` uses the node, and the offset only when the model has no such
  node (56 containers, 7 of them with a non-zero offset). Socpaks spawned at run time (a
  `TransitManager`'s `carriageInterior` lift car) are not placed.
- Transforms compose child-first: `brush × child × parent × vehicle node` (row vectors).

## "BB" save slots (`.chf`, `.dm`)

Character customizer saves (`.chf`) and damage maps (`Libs/DamageMaps/**.dm`, 35 files: ships,
stations, salvage parts) share a container: a fixed 4 KB or 8 KB slot with a 16-byte header and
a zstd frame (below). A damage map's data begins with 4 and 16 then dense packed data (not
decoded; most likely a damage grid). The preview shows the header and the decompressed data.

## Character customizer saves (`.chf`)

`Libs/CharacterCustomizer` (54 files, named after NPCs): a fixed **4,096-byte** slot.

| Offset | Size | Field |
|---|---|---|
| 0 | 2 | `BB` |
| 2 | 2 | varies per file (unknown) |
| 4 | 4 | varies per file (unknown; not CRC-32 or CRC-32C of the payload or the frame) |
| 8 | 4 | compressed size |
| 12 | 4 | uncompressed size |
| 16 | … | zstd frame |

What follows the frame is not data: usually `0xDEADBEEF` fill, sometimes leftover floats (an
uninitialised buffer).

The payload (1.7–2.5 KB) holds the character's items as CryGUIDs of DataForge records, 28 bytes
apart: body, head, eyes, hair, eyebrows, eyelashes, facial hair, stubble, piercings and scalp
(the first reference, at 8, is the tag database). Between them are counts, pairs of 16-bit
values (most likely face blend weights) and floats. The preview lists the items by name from
the game database, then shows the data in hex.

## Audio (Wwise)

`Data/Sounds/wwise`: 119,645 `.wem` media files (`Media/`, with language folders such as
`English(US)`) and 2,442 `.bnk` soundbanks.

**`.wem`** is a RIFF WAVE. Every sampled file is **Wwise Vorbis** (codec `0xFFFF`, a 66-byte
`fmt` with the Vorbis settings inside, 1 to 6 channels). Wwise strips the Vorbis identification
and comment headers, packs the setup header and replaces its codebooks with indexes into a
shared library (aoTuV 6.03), and drops each audio packet's type and window bits. unp4k rebuilds
a standard Ogg Vorbis stream from it with a port of ww2ogg (BSD; `Audio/ww2ogg-LICENSE.txt`),
setting the Ogg granule positions as revorb would (Wwise packets carry none), and decodes it
with NVorbis. Of 150 random files, every one decodes to exactly the sample count its header
gives. PCM `.wem` files (codec 1) are read directly.

**`.bnk`** sections: `BKHD` (version, bank id), `DIDX` (embedded media: id, offset into DATA,
size), `DATA`, `HIRC` (the event and mixing hierarchy; its object count is shown). Banks that do
not embed their sounds play separate `.wem` files named by id.

The preview shows the format, channels, rate and length, the waveform, and plays the sound with
the system's player (afplay, PlaySound, paplay/aplay). It saves WAV (decoded) or Ogg (rebuilt,
not re-encoded). A soundbank's embedded sounds can be picked one by one.

## User interfaces (`.gfx`, `.swf`)

276 Scaleform `.gfx` files (in-world screens and displays under `UI/EnvironmentalScreens`,
kiosks, and font packs under `Localization`) and 331 Flash `.swf` files. Scaleform is Flash with
its own signatures: `GFX` (uncompressed) or `CFX` (zlib from byte 8), next to Flash's `FWS`/`CWS`.
After the header (frame rectangle in twips, frame rate as 8.8, frame count) come tags: a 16-bit
`[code:10][length:6]` header, with a 32-bit length after it when the 6 bits are all set.

Scaleform adds tags from 1000: `ExporterInfo` (1000), `DefineExternalImage` (1001; 16-bit id),
`DefineExternalImage2` (1009; 32-bit id), `FontTextureInfo`, `DefineCompactedFont`,
`DefineSubImage` and others. An external image is: id, bitmap format (16), target width and height
(16 each), then two length-prefixed strings, the export name and the file name: a path relative
to the `.gfx` without an extension, e.g. `../../../Textures/Themes/Comms/Theme_Comms`. The
texture is the `.dds` at that path. Most screens draw their artwork from such textures; of 747
external images in the game files, 654 are in `Data.p4k`.

All 607 files read. The preview lists the tags, exported symbols, ActionScript classes, imports,
frame labels, fonts (e.g. Noto Sans SC with 13,918 glyphs) and text fields, and shows each image:
embedded bitmaps (lossless decoded, JPEG/PNG/GIF as stored; 745 in all) and the textures used.
Export images saves them to a folder. Shapes and ActionScript are listed, not drawn or run.

## Planet grids (`.r16`, `.r8`, `.raw`)

Headerless square grids under `Textures/planets`: `.r16` is 16-bit **big-endian** (read that way,
neighbouring heights differ about 20 times less than little-endian), e.g. 512² displacement maps
of whole planets (equirectangular); `.r8` is 8-bit (terrain masks, 1024²). The side is the square
root of the size. The preview shows them in grey, stretched from the lowest to the highest value.

## Star catalogue (`Libs/Sky/stars.dat`)

`STAR`, two 16-bit versions (1, 1), a count (87,475), then 12 bytes per star: right ascension
(hours, float), declination (degrees, float), and colour RGBA whose alpha reads as brightness.
The preview draws the sky as an equirectangular map.

## Face rigs (`.dna`, `.RigLogic`)

`.dna` starts `DNA V1.6` and `.RigLogic` `RIG V1.9` followed by the rig's name. They are CIG
formats, not Epic's MetaHuman DNA, though the rig controls follow MetaHuman's naming
(`CTL_R_brow_down.translateY`, `CTL_expressions.blinkR`…). Not decoded; the preview lists the
version, name, and the controls with the attributes they drive (RigLogic) or the names inside.

## Default loadouts (ships, vehicles, items)

Many ship models are partial: thrusters, seats, dashboards, guns, missile racks, doors and
components are separate items, fitted at hardpoints by the entity's **default loadout** in the
DataForge (`Game2.dcb`). The 3D preview and the glTF/zip exports can put them on
(`ModelLoader.Load(…, includeLoadout: true)`).

**The entity record.** The ship's record (`libs/foundry/records/entities/spaceships/anvl_arrow.xml`)
names its model (`SGeometryResourceParams` … `<Geometry path="Objects\…\ANVL_Arrow.cga">`) and has

```xml
<SEntityComponentDefaultLoadoutParams><loadout><SItemPortLoadoutManualParams><entries>
  <SItemPortLoadoutEntryParams itemPortName="hardpoint_thruster_main" entityClassName="ANVL_Arrow_Thruster_Main" />
  <SItemPortLoadoutEntryParams itemPortName="hardpoint_gimbal_mount" entityClassReference="62022f65-…">
    <loadout><SItemPortLoadoutManualParams><entries>
      <SItemPortLoadoutEntryParams itemPortName="hardpoint_weapon_01" entityClassReference="81645f3b-…" />
    </entries></SItemPortLoadoutManualParams></loadout>
  </SItemPortLoadoutEntryParams>
  <SItemPortLoadoutEntryParams itemPortName="hardpoint_paint" />
</entries></SItemPortLoadoutManualParams></loadout></SEntityComponentDefaultLoadoutParams>
```

- The item is named by `entityClassName` (its record is `libs/foundry/records/entities/**/<name
  lowercased>.xml`, e.g. `scitem/ships/thrusters/anvl_arrow_thruster_main.xml`; the record element
  is `EntityClassDefinition.<name>`) or by `entityClassReference`, a record GUID. Newer ships (the
  Ironclad) use references throughout. An entry with neither leaves the port empty.
- An entry's own `loadout` is what is fitted to that item (a dashboard's screens, a gimbal's
  guns). Without one, the item's record's own default loadout applies (a gun's barrel, mechanism
  and power array; a relay's fuses).
- The item's record gives its model the same way as the ship's (the first `Geometry path`), and
  may give a `Material path` and a `Palette RootRecord` after it. Items without a model are
  controllers, software and the like. An item without its own palette takes its parent's.
- Ports are matched to nodes of the parent's model by name (`hardpoint_thruster_main`, see the
  node names in [ivo-format.md](ivo-format.md#nodes-0x70697fda-model-file)). A port defined in the
  record's `SItemPortContainerComponentParams/Ports/SItemPortDef` can name another node:
  `AttachmentImplementation/*/Helper/Helper Name="…"` with an `Offset` (position, and rotation in
  degrees about X, Y, Z). The Arrow's life support goes on `hardpoint_seat_pilot` this way.
- The item is placed by the node's matrix in the parent's model. A nested item is placed by its
  parent item's node: `item world = offset × node (in the parent item) × parent world`. An item
  can be a `.cdf` (bones and the parts' nodes are its attachment points) or a model with only
  nodes (missile pods). An item without a model that has items fitted to it (the Ironclad's
  docking collar, which holds the command module) passes its place on to them.

**Resolving** (`LoadoutResolver.Resolve`) follows references to a depth of 8, and not into an item
already being resolved further up (a rack whose own loadout fits itself). Records are parsed once
per database and kept, and class names are found through an index of entity record file names,
so a big ship's 400 entries cost one read per distinct item. Which record goes with a model
(`LoadoutResolver.FindEntity`): entity records named like the model (full name, then shorter),
shortest name first, whose geometry is the model and that have a loadout; a livery from an entity
record uses that record.

**How much is placed.** Across 50 random ship records (distinct models), 4,528 of 4,677 fitted
items with a model (96.8%) are placed, about 2 s per ship without textures; the Arrow gets 54 of 54
(thrusters, seat, dashboard, gimbal and Gatling, wing guns, missile racks and missiles), the
Gladius 54 of 55, the Ironclad 279 of 280. What is not placed:

- ports whose node is not in the model, mostly interior ones (`hardpoint_relay_bridge`, door
  panels, `$slot_…`), whose helpers are presumably in the ship's object containers (`.socpak`);
- missiles on bomb racks (the rack models have an empty node chunk) and a gun's `magAttach`;
- salvage heads' `hardpoint_salvage_subItem01`.

`SItemPortLoadoutXMLParams` (a loadout in a separate XML file under `Scripts/Loadouts`) is not
read: of 1,108 ship and ground vehicle records, 1,100 have manual loadouts and 10 an XML one,
mostly templates with no file named.

**In the loaded model**, `LoadedModel.Attachments` lists each placed item (parents first) with its
port, loadout entry, model file, parent attachment, `Local` (relative to the parent) and `World`
(in the model) transforms, and its own range of vertices, indices and submeshes (the base model's
geometry comes first). The glTF export writes each item as its own node, named after its port,
under its parent's node, with its mesh in its own space.

## Landing gear and moving parts (whole ships)

A vehicle's landing gear is not in its loadout: its record's `VehicleComponentParams landingSystem`
names a `VehicleLandingGearSystem` record whose `<gears>` give each leg's model (`geometry path`,
a `.cdf` or `.cga`) and the node of the vehicle it hangs from (`bone`, such as
`helper_landing_gear_front`). With Include Default Loadout these legs are fitted like items.

`ModelLoader.FindShipAnimations(model, file)` gathers what moves: the vehicle's own nodes (from its
`.chrparams`) and every fitted item with an animation list (gear legs: a character's skeleton from
its `.cdf`; canopies and dashboards: their nodes). An action plays on every part that names it
(`landing_gear_retract` moves three legs and the gear doors in the hull), each part's bone moves
taken into the space it is fitted in (`CharacterRig.ApplyInto`). Clips hold their last frame, so
"retract" leaves the gear up.

## Interiors (vehicle object containers)

`ModelLoader.Load(…, includeInteriors: true)` (View ▸ Include Interiors) puts a vehicle's object
containers in place: its entity record's `SVehicleObjectContainerParams` list `.socpak` files, each
hung from a node of the vehicle model (see "Object containers" for the placement rules). Every
placement is read with `ObjectContainer.ReadVehicle`; each distinct model (with its material
override) is loaded once, in parallel, and every placement adds a transformed copy to the merged
mesh after the vehicle's own geometry (so the loadout's attachment ranges stay valid). Interior
textures are read at 256 px. Materials that use the same image share one decoded copy.

For scale: the Ironclad's 10 containers place 8,663 copies of 1,000 models. With its loadout that
is 25 million triangles, about 2.3 GB, and half a minute to load, so the option is off by default.

## Other previews

- Holoviewer ships (`Objects/Spaceships/Holoviewer_Ships/**.obj`): Wavefront OBJ from 3ds Max, one
  object without materials, centimetres, Y-up; shown in the 3D viewer in grey.
- SVG (4,043 UI vector images), PNG/JPEG/GIF, TrueType/OpenType fonts (a sample sheet), Ogg (the
  jukebox music in `mods/JukeboxMusic`, played like Wwise sounds).
- JSON planet and ecosystem data (`.dpl` harvestable depletion, `.eco`, `.climasset`,
  `.geoasset`, `.opr` object presets, `.json`) is formatted and highlighted.

