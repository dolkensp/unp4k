# Other Star Citizen formats (as read by unp4k)

Findings from a live `Data.p4k`. "Unknown" means not decoded yet.

## CryXML in other clothing

Many files are CryXML (`CryXmlB`) whatever their extension, e.g. `Libs/CIGAudio/CIGAudioData.bin`,
`.rmxml`, `.entxml` and `.xml`. Two things the converter has to handle:

- **Names that are not valid XML.** Element names can be `0`, `1`… (`CIGAudioData.bin`) or empty
  (`.rmxml` room maps). They are written readably: `_0`, `_`.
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
| `name.brmp` | `BMRP`, a version, then at 20 a count and that many CryGUIDs: the static entities (`entityCountStatic` in the manifest) |
| `name.altg` | `ALTG` and a small table (unknown) |
| `name.rmxml` | room map (CryXML): rooms linked by `SuperGUID` pairs, with `Distance` and `Features` |
| `name/entdata/*.entxml` | one entity each (CryXML), e.g. a child container's placement |
| textures, `.cgf` models | some containers carry their own |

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
| `0x0010` | geometry placed in the container: model paths (`objects/buildingsets/…/counter_office_1_a.cgf`) and binary placements (unknown) |
| `0x0008`, `0x0009` | binary records keyed by GUID (unknown) |

The preview shows a chunk file as XML: each chunk with what it holds, the CryXML converted, and
the names in binary chunks listed. Some `.cgf` models inside containers use this older format
rather than `#ivo`; the 3D preview does not read them yet.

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
