# unp4k [![Release](https://github.com/dolkensp/unp4k/actions/workflows/release.yaml/badge.svg)](https://github.com/dolkensp/unp4k/actions/workflows/release.yaml)
These tools allow users to open, decrypt, and extract data from Star Citizen `.p4k` files.

# Installation:
1. Download `unp4k-suite-v3.3.x.zip`
2. Right click the zip and select *Properties*
3. Under the *General* tab, check the *Unblock* checkbox at the bottom if it exists, and click ok
4. Extract the selected zip to your desired installation directory

NOTE: unforge currently requires [.Net Framework 4.6.2](https://www.microsoft.com/net/download/thank-you/net462) or greater to run. If you receive the error `Method not found: '!!0[] System.Array.Empty()'.` you will need to install this framework.

# Quickstart:

1. Drag `Data.p4k` from the `Starcitizen\LIVE` folder, directly onto `unp4k.exe`

# Advanced Command Line Usage:

1. Launch a command line, and navigate to the unp4k directory
2. Execute `unp4k.exe c:\path\to\data.p4k [filter]` where filter is a keyword used to filter the results (the default filter is `*.*`)

NOTE: The filter does not fully support wildcards. To extract files of a certain type, you may use `*.ext` as the filter, but no further wildcard functionality exists.

# unp4k.fs - Virtual Filesystem

`unp4k.fs` mounts a `.p4k` or `.dcb` file as a read-only virtual drive using [Dokan](https://github.com/dokan-dev/dokany), letting you browse and read Star Citizen game assets directly in Windows Explorer without extracting anything to disk.

**Prerequisites:** [Dokan](https://github.com/dokan-dev/dokany/releases) must be installed.

## Usage:

```
unp4k.fs.exe [--raw] [path-to-file] [mount-point]
```

- `path-to-file` — path to a `.p4k` or `.dcb` file. Defaults to `Data.p4k` in the current directory.
- `mount-point` — drive letter or empty directory to mount to (e.g. `S:` or `C:\sc-data`). Defaults to `<filename>.unp4k` next to the input file.
- `--raw` — serve every file in a `.p4k` exactly as stored: CryXML is not converted and `.dcb` records are not added. Use it to get the original files for validation or testing.

**Examples:**

```
unp4k.fs.exe
unp4k.fs.exe "D:\Roberts Space Industries\StarCitizen\LIVE\Data.p4k"
unp4k.fs.exe "D:\Roberts Space Industries\StarCitizen\LIVE\Data.p4k" S:
unp4k.fs.exe game.dcb X:\virtual
```

Once mounted, CryXML files are served as standard XML and DataForge records are extracted as XML on demand. Press `Q` or `Esc` to unmount and exit.

## Interactive options (while mounted):

| Key | Option | Default | Range |
|-----|--------|---------|-------|
| `1` | Max reference depth — how deeply nested DataForge references are followed | 1 | 1–1000 |
| `2` | Max pointer depth — recursion safety limit for DataForge structures | library default | 10–1000 |
| `3` | Max nodes — node count safety limit per DataForge record | library default | 1000–1000000 |

# unp4k.gui - Explorer

`unp4k.gui` is a cross-platform (Windows, macOS, Linux) file explorer for `.p4k` and `.dcb` files, built with [Avalonia](https://avaloniaui.net/). It opens Star Citizen's `Data.p4k` in a couple of seconds and lets you browse, preview, search and extract without unpacking anything first.

```
unp4k.gui [path-to-file]
```

You can also drag a file onto the window, use **File ▸ Open**, or pick one from **File ▸ Open Recent** or the start page (which also lists Star Citizen installs it finds). The window, panes, column widths, sort and preview choices are remembered between sessions. **Help ▸ Keyboard Shortcuts** lists every shortcut (`⌘` on macOS, `Ctrl` elsewhere).

- **Browse** with the P4K Explorer tree (folders and files), the file list (click a column header to sort, drag its edge to resize, double-click the edge to fit), the breadcrumb bar (click a folder, or click the bar to type a path, with completion), the **Go** menu and Back / Forward / Up (`⌘[`, `⌘]`, `⌘↑` on macOS; `Alt+Left`, `Alt+Right`, `Alt+Up` elsewhere; or `Backspace`). **Filter this folder** narrows the list by name. Right-click a file or folder for Open, Export, Copy Path and more.
- **Open containers** such as `Game.dcb` or nested `.pak`/`.socpak` archives by double-clicking them. They open in place, so their contents appear in the tree and you can type paths through them (e.g. `Data/Game.dcb/libs/foundry/records/...`).
- **Related files nest** under the file they belong to, in the list and the tree: geometry (`.cgfm`, `.cgam`, `.skinm`, `.chrm`), levels of detail (`_lod1`…) and split texture parts (`.dds.N`, `.dds.a`).
- **Preview** the selected file: CryXML is shown as XML, DataForge records as XML, text with syntax highlighting, DDS textures as images (including Star Citizen's split `.dds.N` mip files), materials (`.mtl`) as rendered material balls above their XML, and anything else as hex.
- **3D models** (`.cgf`, `.cga`, `.skin`, `.chr`, and `.cdf` characters put together from their parts) show with their materials, textures and paint. Drag to orbit, right-drag to pan, scroll to zoom, double-click to reset. **Paint** picks a livery or paint the game defines (ship liveries, weapon and armour paints). **View** sets the mode (Textured, Solid, Wireframe), the renderer (GPU with OpenGL, or CPU; the CPU is used if OpenGL is unavailable) and **Auto-Orbit**.
- **Audio**: Wwise sounds (`.wem`) and soundbanks (`.bnk`) show their waveform and play in the preview (`Space` plays or pauses, click the waveform to seek, loop, play automatically), and save as WAV or Ogg Vorbis; a soundbank's sounds can all be exported at once.
- **User interfaces**: Scaleform `.gfx` and Flash `.swf` files show their structure (symbols, classes, fonts, text) and their images, including the textures they draw from, which can be exported.
- **More previews**: planet height maps and masks (`.r16`, `.r8`), the sky's star catalogue drawn as a sky map, holoviewer ships (`.obj`), SVG, PNG/JPEG, fonts, Ogg music, formatted JSON planet data, and summaries of the face rigs (`.dna`, `.RigLogic`).
- **Images** zoom (scroll, `+`/`-`), pan (drag) and fit (`F`, or double-click for 100%); show one channel at a time; switch a texture's mip level; and save as PNG. Text has find (`⌘F` in the text) and word wrap; hex has go to offset and copy.
- **Panes**: the P4K Explorer and Preview can be docked to any side, tabbed together, pulled out into their own windows, or closed (bring them back from the View menu); **View ▸ Float Preview on Top** keeps a floating preview above other windows, and **View ▸ Reset Layout** restores the default.
- **Search** all file names with the search box (`⌘F`/`Ctrl+F`). Every word must appear in the path; `ext:dds` (or `*.dds`) and `type:model` (also texture, audio, material, xml, flash, animation, container, font) narrow it, and **This folder** searches only below the current folder. It also searches containers you have opened.
- **Blend the game database into Data** (View menu): the game reads `Data.p4k`'s Data folder and `Game2.dcb` as one file system, so their paths overlap (`Data/Libs/Foundry/Records/…`). With this on, the database's records appear in Data's folders, marked with a blue database badge.
- **Loadouts and interiors** (View menu, the 3D view's toolbar, and the export menu): **Include Default Loadout** fits ships and vehicles with the items their game record gives them (thrusters, seats, dashboards, landing gear, weapons, components) at their hardpoints; **Include Interiors** puts their object containers in place (rooms, hangars and bays; large ships take a while). Both apply to the preview and to zip and glTF exports, where each fitted item is its own node.
- **Animations**: `.caf` clips and `.dba` databases play on a character using their skeleton (found from the game's `.chrparams`), with a timeline, speed, a clip picker and **In place** to keep the character from walking off.
- **Export** the selected files and folders, or the current folder (after asking), with **Export** (`⌘E`/`Ctrl+E`). When it finishes, a bar shows the result with **Reveal** and, if anything went wrong, **Show details**. CryXML is converted to readable XML. For a model, Export offers:
  - the **raw file** as stored;
  - the **raw file with its related files** as a `.zip`: geometry, levels of detail, materials (with their layers) and every texture they use, at their archive paths;
  - **glTF 2.0** for **Blender** or **Godot** (`.glb`), **Unreal Engine 5** (`.gltf` with the textures beside it: drag it into the Content Browser), or **Unity** (`.glb`, with Unity's glTFast package). The model is put together and converted to Y-up, with full-size diffuse and normal textures, the chosen paint, and cut-out or blended transparency for decals and glass.
- **Decode** (on by default) converts CryXML and opens containers as folders. Untick it to see and extract every file exactly as stored in the archive, e.g. to get original files for validation or testing.

Everything is read through memory-mapped files. The index stores one 8-byte offset per entry and the folder tree is built in a single pass, so a million-entry archive takes about 70 MB of managed memory. File contents are only read when you preview or extract them. A compressed `.dcb` inside a `.p4k` is unpacked to a temporary file and memory-mapped, rather than held in RAM.

Opening a compressed `.dcb` (such as `Data/Game2.dcb`) decodes it once into a memory-mapped cache file, which later opens reuse (about 0.7 s instead of 1.8 s). Mapped pages are file-backed, so the OS can drop them under memory pressure. A compact mode (`DecodedCacheMode.Compact`, about a tenth of the disk space, but slower) is available in the library. Caches are named after the file's SHA-256, so a patched `Data.p4k` builds a fresh one. They live in `~/Library/Caches/unp4k/decoded` (macOS), `~/.cache/unp4k/decoded` (Linux) or `%LOCALAPPDATA%\unp4k\cache\decoded` (Windows), and can be deleted at any time. unp4k.fs uses the same cache.

The reading code lives in the `unp4k.archive` library, so it can be used without the GUI. `docs/p4k-format.md` describes the `.p4k` format byte by byte.

# File Format Overview:

The p4k files used by Star Citizen are Zip archives.

Star Citizen supports data in multiple modes inside the archive, including STORE, DEFLATE, and custom support for ZSTD.

Star Citizen also implements bespoke encryption over *some* of the data inside the archive - this can all be decrypted with the same public key that is utilized by CryEngine based games for various encryption routines within the engine.

Inside the p4k file, XML files are often stored as CryXML rather than raw XML.

CryXML is a basic serialized XML format which `unforge.exe` is able to deserialize.

Inside the p4k file, there is also a `game.dcb` file, which is a bespoke database format, with similarities to CryXML.

This is the product of what is known internally as "DataForge", and is also able to be converted/extracted using the `unforge.exe` tool.
