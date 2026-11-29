# Star Citizen `#ivo` model format (as read by unp4k)

Reverse-engineered from a live `Data.p4k` and cross-checked with
[Cryengine-Converter](https://github.com/markemp/Cryengine-Converter). Checked against 3,000 random
models: 99.5% parse and the submesh counts add up exactly. Against 500 random models, 88% of the
decoded vertices land within 2% of the stored bounds (34% before the clamp described below). Fields
marked "unknown" are not needed for display.

All models (`.cgf`, `.cga`, `.skin`, `.chr`, about 400,000 in Data.p4k) are `#ivo` files. Each has a
companion file named with an extra `m` (`.cgfm`, `.cgam`, `.skinm`, `.chrm`) that holds the geometry.

## File

| Offset | Size | Field |
|---|---|---|
| 0 | 4 | magic `#ivo` |
| 4 | 4 | version (`0x900`) |
| 8 | 4 | chunk count |
| 12 | 4 | chunk table offset |

Chunk table entries are 16 bytes: type (4), version (4), offset (8). A chunk runs to the next chunk's
offset.

Chunks in the model file include `0x83353333` (material path: text relative to `Data`, no extension,
NUL-terminated), `0x70697FDA` (nodes), `0x9351756F`, `0x58DE1772`, `0xBE5E493E` and `0x92914444`
(mesh summary). The mesh file holds `0xB8757777` (the mesh) and `0xE0181074`.

## Mesh chunk (`0xB8757777`)

| Offset | Size | Field |
|---|---|---|
| 8 | 4 | vertex count |
| 12 | 4 | index count |
| 16 | 4 | submesh count |
| 24 | 12 | model bounds min (3 × float) |
| 36 | 12 | model bounds max (3 × float) |
| 48 | 12 | scaling bounds min (3 × float): what snorm16 positions are scaled into |
| 60 | 12 | scaling bounds max (3 × float) |
| 168 | 48 × n | submeshes |

### Submesh (48 bytes)

| Offset | Size | Field |
|---|---|---|
| 0 | 2 | material index (into the `.mtl`'s `<SubMaterials>`, by position) |
| 2 | 2 | node index: the node whose matrix places this submesh's vertices |
| 4 | 4 | first index |
| 8 | 4 | index count |
| 12 | 4 | first vertex |
| 20 | 4 | vertex count |
| 24 | 24 | six floats (unknown; look like a centre and sizes) |

Indices are global when they fit. Otherwise they count from a base vertex. 16-bit indices in
models with more than 65,536 vertices (the Asgard has 504,393) are relative to a running base that
moves on to a submesh's first vertex when the next group would not fit. Some models count from each
submesh's own first vertex. In both cases a submesh's lowest index is its first vertex, which gives
the offset (`firstVertex − minIndex`).

### Streams

After the submeshes: `[type u32][bytes per element u32][elements]`, each stream padded to 8 bytes.
Some meshes (many character `.skin` files) have 4 bytes per submesh before the first stream,
probably hashes. The index stream is the first stream, so it is found by its marker.
Index streams have one element per index; all others one per vertex.

| Type | Size | Contents |
|---|---|---|
| `0xEECDC168` | 2 or 4 | indices |
| `0xB3A70D5E` (also `0x91329AE9`) | 16 | position as 3 × snorm16 (+ 1 × padding), see below; RGBA colour; UV as 2 × half |
| | 20 | position as 3 × float; RGBA colour; UV as 2 × half |
| `0xEE057252` | 8 | tangent frame (4 × snorm16, likely a quaternion); unused |
| `0x9D51C5EE` | 2 | unknown (Cryengine-Converter: one bone index per vertex for rigid parts; not checked) |
| `0x6ECA3708` | 24 | skinning: 8 × UInt16 bone index, then 8 × byte weight (sum 255) |
| `0x677C7B23` | 12 | skinning: 4 × UInt16 bone index, then 4 × byte weight (sum 255) |
| `0xB95E9A1B` | 8 | unknown (tangents, by Cryengine-Converter) |
| `0x9CF3F615` | 4 | unknown (normals, by Cryengine-Converter) |

Skin bone indices count into the `.skin`'s **own** bone list (a `0xC2011111` chunk in the `.skin`,
84 bones for `m_body.skin`), not the `.chr`'s. Match them to the skeleton by bone id (the CRC-32 of
the name, see Animations): all 84 of `m_body.skin`'s bones are in `bhm_skeleton_v7.chr` (220 bones)
with the same bind positions. On 400 random skins every index is within the skin's bone list and
every vertex's weights sum to 255 (225 use 8 influences, 175 use 4). The 4-byte-per-submesh values
before the streams are not bone ids.

### Position decoding

snorm16 positions decode as `centre + snorm × max(halfExtent, 1)` per axis. `centre` and
`halfExtent` come from the scaling bounds; if they are empty (min = max), use the model bounds. The
clamp means a part smaller than 2 m on an axis is stored at its true size around the centre, not
stretched to fill the bounds.

## Nodes (`0x70697FDA`, model file)

| Offset | Size | Field |
|---|---|---|
| 4 | 4 | node count *n* |
| 8 | 4 | index of the root node (usually) |
| 12 | 4 | count *a* of the first UInt16 table |
| 16 | 4 | count *b* of the second UInt16 table |
| 64 | 208 × n | nodes |
| 64 + 208n | 2 × (a + b) | two UInt16 tables (unknown) |
| then | | node names: *n* NUL-terminated ASCII strings, in node order |

Node (208 bytes):

| Offset | Size | Field |
|---|---|---|
| 0 | 48 | placement in the model: 3 × 4 row-major matrix (rotation columns, then translation in the last column) |
| 48 | 48 | placement relative to the parent node, same layout |
| 108 | 4 | unknown (looks like a hash) |
| 116 | 2 | parent node index; `0xFFFF` for the root |
| 118 | 2 | node kind (unknown; 0 on mesh parts, 2 on most helpers and hardpoints, 3 on the root and some helpers) |
| 120 | 24 | bounding box (6 floats; zero on helpers) |

Every submesh's vertices are transformed by its node's model matrix (Cryengine-Converter calls
it `WorldToBone`, but it places the part). Multi-part models (`.cga` ships: wings, stabilisers,
gear) come out unassembled at the origin without it. Composing the local matrix with the parent's
model matrix gives the node's own model matrix (to 1e-6 on the Arrow, Gladius and Ironclad).

**Names.** The names follow the nodes and the two UInt16 tables. Read this way, all 21,014
`.cga`/`.cgf` files under `Objects/Spaceships` with nodes (6,394 more have an empty node
chunk) give *n* printable names; under `Objects/Spaceships/Ships` the root's name is the model's
file name for 15,415 of 15,457 (the rest are named after a part: `baker_target_baked`,
`btn_Doorpanel_Switch`). Names include the parts (`wing_left`, `canopy_glass`), helpers
(`landingpad_helper`) and the hardpoints items are fitted to (`hardpoint_thruster_main`: the
Arrow has 61). Some models are only nodes, with no mesh (missile pods: `missile_attach_01`…);
their nodes still place what is fitted to them. Bomb racks have an empty node chunk.

## Materials

**Which `.mtl`.** The model's material path is relative to `Data`, or a bare name next to the
model. Skins and characters often give a material *name* that is not a file. A character
definition (`.cdf`) attaches them and says which `.mtl` to use:
`<Attachment Binding="…/thing.skin" Material="…/thing_mat.mtl">`, or `<Model File=… Material=…>`.
The preview checks the `.cdf` files next to the model and up to two folders above. As a last
resort it searches for an `.mtl` of that name anywhere and takes the one sharing most of the
model's path (armour and clothing keep theirs in `mtl_var/` folders). On 300 random skins and
characters this finds a material for 91%. Skeleton-only `.chr` files have no mesh.

The `.mtl` is CryXML. Submesh material indices select `<SubMaterials>/<Material>` entries by position.
`Shader="NoDraw"` entries are proxies and are not drawn. `TexSlot1` is the diffuse texture (`.tif` in
the file; the archive holds the `.dds`); `TexSlot2` is the normal map. The `Diffuse` colour tints the
texture. Layered materials may have no texture of their own and use `<MatLayers><Layer Path=...>`
(its `TintColor` tints the layer's texture, and `UVTiling` repeats it). Metal layers keep their
colour in the layer material's `Specular`. `LayerBlend_V2` (weapons) works the same way. On `HardSurface` materials the layers always give the
look: their own `TexSlot1` is a macro AO map (`%MACRO_AO_MAP`), not a diffuse.

Colours (`Diffuse`, `Specular`, `TintColor`) are **linear** and must be converted to sRGB for display;
used as-is, ships come out almost black. Metals (`HardSurface`, raw metal) have a black diffuse and
keep their colour in `Specular`. `AlphaTest` (0-1) is a cut-out threshold on the diffuse alpha;
`%DECAL` materials are alpha-tested. `MeshDecal` entries without a diffuse map (stencils, livery
masks) only make sense blended over the hull, so the preview skips them.
Texture names starting with `$` (`$RenderToTexture`, `$TintPaletteDecal`) are made at runtime and
are not files.

## Paint schemes (tint palettes)

Paint colours are not in the `.mtl`. Layers with `PaletteTint="1"`/`"2"`/`"3"` take the colour of
`entryA`/`entryB`/`entryC` from a `TintPaletteTree` DataForge record, in place of the layer's
`TintColor`. Glass with `%USE_TINT_PALETTE`
takes `glassColor`. These colours are sRGB bytes (`<tintColor r g b>`); the `.mtl` defaults match
them after linear-to-sRGB conversion.

Ship entities (`libs/foundry/records/entities/spaceships/<ship>.xml`) pair each `<Geometry path>`
with a `<Palette RootRecord="guid">`; the first pair is the default, and liveries add a `<Material
path>` override. The default palette is also findable by name:
`libs/foundry/records/tintpalettes/brand/<maker>/<ship>/<model name>_default.xml`. Not every ship
has one (the Asgard only has named liveries). The preview tries the `_default` record first, then
the entity record named after the model. It repeats both with trailing `_part`s dropped
(`anvl_carrack_ext` → `anvl_carrack`), so ship pieces and exterior `.mtl` files find the ship's
palette. Both are lookups by name, so no scan of every record is
needed.

## Skeletons (`.chr`)

Chunk `0xC2011111` holds the bones: a count, then 68 bytes per bone, then the bone names
(NUL-separated).

| Offset | Size | Field |
|---|---|---|
| 0 | 4 | id: CRC-32 (IEEE, as in zip) of the bone name, case as written (checked on 327 bones) |
| 4 | 4 | id (often the same) |
| 8 | 4 | parent index (-1 for the root) |
| 12 | 16 | rotation relative to the parent (quaternion x, y, z, w) |
| 28 | 12 | position relative to the parent |
| 40 | 16 | rotation in the model |
| 56 | 12 | position in the model |

Composing the relative transforms down the tree gives the model-space ones (to 1e-7), so the
latter are used directly. Many `.chr` files are only a skeleton with no mesh.

## Characters (`.cdf`)

A character definition puts a model together: `<Model File="….chr">` (the skeleton) and
`<AttachmentList>`:

- `CA_SKIN`: a `.skin` bound to the skeleton, already in place (bind pose), with its `Material`.
- `CA_BONE`: a model placed on `BoneName` at `RelPosition` (x,y,z) and `RelRotation` (w,x,y,z),
  relative to the bone.

The preview shows a `.cdf`, or a skeleton-only `.chr` that one uses, as all its skin and bone
attachments put together. Other attachment kinds (proxies, faces) are not shown.

## Liveries and paints

Entity records (`libs/foundry/records/entities/…`) list variants of an item. Each
`<Geometry path>` (a model, or the `.cdf` that attaches it) is followed by an optional
`<Material path>` (a `.mtl` used instead of the model's) and a `<Palette RootRecord>`. A slot's
`MaterialAttachments="body,parts"` says which `.cdf` attachments the material is for. Without
it, the skins get it. Ships list their liveries this way. Weapons list their paints and
cosmetic editions (store, collector) the same way. The preview finds records by name (the
model's or its `.cdf`'s, then shorter) and checks their geometry. It also offers the other
palettes in the default palette's folder.


## Animations (`.caf`, `.dba`)

Decoded by `IvoAnimation`. Checked against every `.caf` in Data.p4k (54,658 files, 7.6 million
tracks, 490 million keys: all decode, every quaternion is unit length to 2e-7, key times increase and
none passes the clip's end frame) and every `.dba` (546 files, 15,921 clips). Posing
`bhm_skeleton_v7.chr` and skinning `m_body.skin` with a clip gives the expected motion (a standing
guide's head stays at 1.71 m, hands clasped behind the back; a crouching 360° turn).

A `.caf` is an `#ivo` file with two chunks (a few have unknown extras `0xC2387AD1`, `0x822D7322`):

**`0x4733C6ED` (v0x901, 48 bytes): animation info.**

| Offset | Size | Field |
|---|---|---|
| 0 | 4 | flags: bit 0 = additive (322 of 334 `_add` clips have it; 3 of 1,466 others do). Bit 1 unknown (most clips) |
| 4 | 2 | frames per second (always 30) |
| 6 | 2 | bone (track) count |
| 8 | 4 | unknown (usually `0x00090000`) |
| 12 | 4 | start frame |
| 16 | 4 | end frame (last key's frame) |
| 20 | 16 | rotation (x, y, z, w), usually identity: likely the clip's start location |
| 36 | 12 | position, usually zero |

**`0xA9496CB5` (v0x900): one `#caf` block.**

| Offset | Size | Field |
|---|---|---|
| 0 | 4 | `#caf` |
| 4 | 2 | track count *n* |
| 6 | 2 | `0xFFFF` (`0xAA55` in `.dba` blocks) |
| 8 | 4 | size of the key data |
| 12 | 4 × *n* | bone ids (CRC-32 of the bone name), sorted |
| 12 + 4*n* | 24 × *n* | controllers, one per bone id |

A controller is a rotation track then a position track, each 12 bytes: key count (2), format (2),
offset of the key times (4), offset of the key values (4). **Offsets count from the start of the
controller itself.** Format 0 means the track is absent (the bone keeps its bind value).

Format low nibble, key times (in frames):

| Value | Times |
|---|---|
| 0 | a byte per key |
| 1 | a UInt16 per key |
| 2 | start frame (UInt16), end frame (UInt16), then a bitset over the frames start..end, padded to 32 bits, low bit first; set bits are the keyed frames (popcount = key count, checked on every file) |

Rotation format high byte (`0x80`-`0x83`, the `0x40` bit of the low byte is usually set, meaning unknown):

| Value | Bytes per key | Values |
|---|---|---|
| `0x80` | 16 | float x, y, z, w |
| `0x82` | 6 | "smallest three": three 15-bit components (x, y, z, w order, the largest skipped, low bits first), value / 23170 − √½; the largest one's index at bit 46; it is rebuilt as √(1 − sum of squares) |
| `0x83` | 8 | the same with 21, 21 and 20-bit components (scales 1482909, 1482909, 741454), index at bit 62. Rare (additive clips) |

Position format high byte:

| Value | Values |
|---|---|
| `0xC0` | 3 floats per key |
| `0xC1` | scale (3 floats), offset (3 floats), then 3 × UInt16 per key: value × scale + offset |
| `0xC2` | the same header; only axes whose scale is not `float.MaxValue` are stored (2 bytes a key), **axis by axis**: every key's first stored axis, then every key's next (unlike `0xC1`, whose keys hold x, y, z together); the others are the offset throughout. Read key by key, a two-axis track plays its motion twice at double speed |

**Values are the bone's transform relative to its parent** and replace the skeleton's bind values
(they are not deltas), except in additive clips (flag bit 0), whose first keys are identity and which
apply on top of another animation (the order of composition is not checked). Interpolate rotations
with slerp and positions linearly between keys, holding the first and last. Pose = compose
parent-relative transforms down the skeleton (bones come after their parents).

Matching tracks to bones: a track's id is the CRC-32 of the bone name, which is also the bone's first
id in the skeleton. All 144 tracks of a male body clip match `bhm_skeleton_v7.chr`; IK targets and
helper bones (`*_IKBlend`, `*_IKTarget`) are animated too and are not drawn.

### `.dba` (animation databases)

A `.dba` packs many clips. Chunks: `0xF7351608` (index), `0x194FBC50` (data), sometimes
`0x570FCCBA`, `0x322BA3C7` (unknown).

- **Index** (v0x902): clip count (4), unknown (4), then 48 bytes per clip (flags (4), fps (2), track
  count (2), 3 unknown words, a rotation (16) and position (12)), then the clips' paths,
  NUL-separated (`animations/characters/human/male_v7/.../name.caf`). v0x900/0x901 (not seen in
  this Data.p4k) have no second word and 44-byte entries, by Cryengine-Converter.
- **Data**: a size (4), then one `#dba` block per clip, in index order, laid out like a `#caf` block.
  The blocks' headers, ids and controllers come back to back; the keys of all clips follow them (the
  controllers' offsets reach forward), so the next block starts right after a block's controllers.

### How names reach files

A skeleton's `.chrparams` (CryXML, next to the `.chr`) lists its animations in `<AnimationList>`:
`#filepath` sets a folder (relative to `Data`), `name="*" path="*/*.caf"` takes every clip below it
(the clip's name is its file name), and `$TracksDatabase` entries name `.dba` files (wildcards
allowed) whose clips are known by the paths in their index. `$AnimEventDatabase` points at
`.animevents`. `bhm_skeleton_v7.chrparams` uses `Animations/Characters/Human/male_v7`,
`Animations/pu/male` and others; the Vendetta's uses `Animations/fps_weapons/weapons_v7/apar/hmg/vendetta`.
`.bspace`, `.comb` and `.aim` (blend spaces, combinations, aim poses) are not decoded.

### Playing a clip (what the explorer does)

`ModelLoader.LoadAnimation` reads a `.caf` or `.dba` and finds what to show it on:

1. **The skeleton.** On first use, every `.chrparams` in the archive (about 4,300) is indexed: each
   `#filepath` folder (and sub-folders named by its entries) and each `$TracksDatabase` pattern maps to
   the `.chr` beside the `.chrparams`. A clip takes the skeletons whose folders or patterns match it;
   of those whose bones at least half its tracks find, the best match wins, ties going to a skeleton
   that characters use, then to a base skeleton rather than a `variants/` one (face animation sets
   add their own `.chrparams` with the same folders). With no listed match, every indexed skeleton is
   scored by how many tracks find their bone.
2. **A character.** The same pass reads every `.cdf`'s `<Model File>` (about 1,700), so each skeleton
   knows the characters wearing it. The one with the most `CA_SKIN` attachments is used (a whole body
   shows a clip best; NPC heads with their body suit come first for the human skeletons). With none,
   the skeleton is drawn as bones (`ModelLoader.SkeletonModel`).
3. **The rig.** A character loaded from a `.cdf` keeps a `CharacterRig`: for each part, its range of
   the merged mesh's vertices and either its skinning (its own bone list from its `0xC2011111` chunk,
   mapped to the skeleton by id) or the bone a `CA_BONE` attachment rides on. `Apply(pose)` moves the
   vertices by `inverse(bind) × posed` per bone, weighted for skins (linear blend skinning on the
   CPU, about 2–25 ms for 40k vertices).

"In place" takes the clip's travel out: the hips' horizontal drift from the bind pose is subtracted
from every bone (height and turning are kept).

### Moving parts of models (`.cga`)

Ships, doors, canopies and landing gear legs that are `.cga` models animate their **nodes**: a
model's `.chrparams` sits beside the `.cga` (3,885 do) and lists its clips by action name
(`canopy_open`, `landing_gear_extend`, `ladder_retract`…) under its `#filepath`, with
`$TracksDatabase` for the `.dba` holding them. A track's id is the CRC-32 of the node's name, as
for bones, so the node table works as a skeleton (`IvoSkeleton.FromNodes`: each node's local
matrix is its bind rotation and position). Each submesh belongs to one node (`IvoSubmesh.Node`)
and its vertices are stored already placed by that node, so a submesh moves rigidly with its node
(`ModelLoader.NodeRig`, used for any model with moving parts). A `.dba` can hold clips for
different models (each leg of a gear, the hull and the dashboard): each clip finds its own model.
