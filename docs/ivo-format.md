# Star Citizen `#ivo` model format (as read by unp4k)

Reverse-engineered from a live `Data.p4k`, and checked against 3,000 random models: 99.5% parse,
submesh counts add up exactly, and every vertex decodes inside its bounding box. Fields marked
"unknown" are not needed for display.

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
| 24 | 12 | bounds min (3 × float) |
| 36 | 12 | bounds max (3 × float) |
| 168 | 48 × n | submeshes |

### Submesh (48 bytes)

| Offset | Size | Field |
|---|---|---|
| 0 | 2 | material index (into the `.mtl`'s `<SubMaterials>`, by position) |
| 2 | 2 | node index (most likely) |
| 4 | 4 | first index |
| 8 | 4 | index count |
| 12 | 4 | first vertex |
| 20 | 4 | vertex count |
| 24 | 24 | six floats (unknown; look like a centre and sizes) |

Indices are usually global; a few models store them relative to the submesh's first vertex.

### Streams

After the submeshes: `[type u32][bytes per element u32][elements]`, each stream padded to 8 bytes.
Index streams have one element per index; all others one per vertex.

| Type | Size | Contents |
|---|---|---|
| `0xEECDC168` | 2 or 4 | indices |
| `0xB3A70D5E` (also `0x91329AE9`) | 16 | position as 3 × snorm16 (+ 1 × padding) scaled into the bounds: `centre + snorm × halfExtent`; RGBA colour; UV as 2 × half |
| | 20 | position as 3 × float; RGBA colour; UV as 2 × half |
| `0xEE057252` | 8 | tangent frame (4 × snorm16, likely a quaternion); unused |
| `0x9D51C5EE` | 2 | unknown |

## Materials

The `.mtl` is CryXML. Submesh material indices select `<SubMaterials>/<Material>` entries by position.
`Shader="NoDraw"` entries are proxies and are not drawn. `TexSlot1` is the diffuse texture (`.tif` in
the file; the archive holds the `.dds`); `TexSlot2` is the normal map. The `Diffuse` colour tints the
texture. Layered materials may have no texture of their own and use `<MatLayers><Layer Path=...>`.
