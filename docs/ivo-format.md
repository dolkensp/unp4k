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
| `0x9D51C5EE` | 2 | unknown |

### Position decoding

snorm16 positions decode as `centre + snorm × max(halfExtent, 1)` per axis. `centre` and
`halfExtent` come from the scaling bounds; if they are empty (min = max), use the model bounds. The
clamp means a part smaller than 2 m on an axis is stored at its true size around the centre, not
stretched to fill the bounds.

## Nodes (`0x70697FDA`, model file)

| Offset | Size | Field |
|---|---|---|
| 4 | 4 | node count |
| 64 | 208 × n | nodes |

Each node starts with a 3 × 4 row-major matrix (12 floats: rotation columns, then translation in
the last column). It places the node's geometry in the model, and Cryengine-Converter calls it
`WorldToBone`. The parent index is at +112 and a bounding box at +120..+143. The names follow the
nodes as a NUL-separated string table. Every submesh's vertices are transformed by its node's
matrix. Multi-part models (`.cga` ships: wings, stabilisers, gear) come out unassembled at the
origin without it.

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
| 0 | 4 | id |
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

