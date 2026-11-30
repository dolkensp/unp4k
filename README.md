# unp4k [![Release](https://github.com/dolkensp/unp4k/actions/workflows/release.yaml/badge.svg)](https://github.com/dolkensp/unp4k/actions/workflows/release.yaml)
These tools allow users to open, decrypt, and extract data from Star Citizen `.p4k` files.

# Downloads

Every [release](https://github.com/dolkensp/unp4k/releases) has each tool on its own, and the whole suite, for every platform. Everything is self-contained: nothing else needs installing.

| Platform | Suite (every tool) | Tools on their own |
|----------|--------------------|--------------------|
| Windows (64-bit) | `unp4k-suite-win-x64` | `unp4k`, `unforge`, `unp4k.gui`, `unp4k.fs` |
| Windows (32-bit) | `unp4k-suite-win-x86` | `unp4k`, `unforge`, `unp4k.gui`, `unp4k.fs` |
| Windows (ARM64) | `unp4k-suite-win-arm64` | `unp4k`, `unforge`, `unp4k.gui`, `unp4k.fs` |
| Linux (x64) | `unp4k-suite-linux-x64` | `unp4k`, `unforge`, `unp4k.gui`, `unp4k.fs` |
| Linux (ARM64) | `unp4k-suite-linux-arm64` | `unp4k`, `unforge`, `unp4k.gui`, `unp4k.fs` |
| macOS (Apple Silicon) | `unp4k-suite-osx-arm64` | `unp4k`, `unforge`, `unp4k.gui` (`unp4k.app`), `unp4k.fs` |
| macOS (Intel) | `unp4k-suite-osx-x64` | `unp4k`, `unforge`, `unp4k.gui` (`unp4k.app`), `unp4k.fs` |

- **unp4k**: extracts files from `Data.p4k` (command line).
- **unforge** (`unforge.cli`): converts CryXML and the game database (`.dcb`) to XML (command line).
- **unp4k.gui**: the explorer: browse, preview (models, textures, audio, animations…), search and export.
- **unp4k.fs**: mounts a `.p4k` or `.dcb` as a read-only drive, to browse in Windows Explorer or Finder (Windows with [Dokan](https://github.com/dokan-dev/dokany); macOS with [FUSE-T](https://www.fuse-t.org/) or [macFUSE](https://osxfuse.github.io/); Linux with libfuse 2).

**Windows:** right-click the zip, choose *Properties*, tick *Unblock* if it is there, then extract it.

**macOS:** unzip and drag `unp4k.app` to Applications. The app is not notarised, so the first time, right-click it and choose *Open* (or run `xattr -dr com.apple.quarantine /Applications/unp4k.app`). It opens `.p4k` and `.dcb` files from Finder (*Open With*, or drop one on its Dock icon).

**Linux:** unzip and run `./unp4k.gui`. The tools need OpenSSL and ICU (`libssl3`, `libicu`), and the explorer the usual desktop libraries (fontconfig, libX11, libICE, libSM), which most systems have.

# Quickstart:

1. Drag `Data.p4k` from the `StarCitizen\LIVE` folder directly onto `unp4k.exe` (Windows), or run `unp4k path/to/Data.p4k` (macOS, Linux).
2. Or open it in **unp4k.gui** to browse and preview before extracting anything.

# Advanced Command Line Usage:

1. Open a terminal in the unp4k folder
2. Run `unp4k c:\path\to\data.p4k [filter]` (`./unp4k` on macOS and Linux), where filter is a keyword used to filter the results (the default filter is `*.*`)

NOTE: The filter does not fully support wildcards. To extract files of a certain type, you may use `*.ext` as the filter, but no further wildcard functionality exists.

# unp4k.fs - Virtual Filesystem

`unp4k.fs` mounts a `.p4k` or `.dcb` file as a read-only virtual drive, letting you browse and read Star Citizen game assets directly in Windows Explorer or Finder (or any program) without extracting anything to disk.

**Prerequisites:**
- **Windows:** [Dokan](https://github.com/dokan-dev/dokany/releases) must be installed.
- **macOS:** [FUSE-T](https://www.fuse-t.org/) (no kernel extension: `brew install macos-fuse-t/homebrew-cask/fuse-t`) or [macFUSE](https://osxfuse.github.io/).
- **Linux:** libfuse 2 (Debian/Ubuntu: `sudo apt install fuse libfuse2`, or `libfuse2t64` on Ubuntu 24.04; Fedora: `sudo dnf install fuse fuse-libs`; Arch: `sudo pacman -S fuse2`).

## Usage:

```
unp4k.fs.exe [--raw] [path-to-file] [mount-point]     (Windows)
./unp4k.fs [--raw] [path-to-file] [mount-point]       (macOS, Linux)
```

- `path-to-file` — path to a `.p4k` or `.dcb` file. Defaults to `Data.p4k` in the current directory.
- `mount-point` — drive letter or empty directory to mount to (e.g. `S:` or `C:\sc-data`; on macOS a folder, e.g. `~/sc-data`). Defaults to `<filename>.unp4k` next to the input file.
- `--raw` — serve every file in a `.p4k` exactly as stored: CryXML is not converted and `.dcb` records are not added. Use it to get the original files for validation or testing.

**Examples:**

```
unp4k.fs.exe
unp4k.fs.exe "D:\Roberts Space Industries\StarCitizen\LIVE\Data.p4k"
unp4k.fs.exe "D:\Roberts Space Industries\StarCitizen\LIVE\Data.p4k" S:
unp4k.fs.exe game.dcb X:\virtual
./unp4k.fs ~/Games/StarCitizen/LIVE/Data.p4k ~/sc-data      (macOS, Linux)
```

Once mounted, CryXML files are served as standard XML and DataForge records are extracted as XML on demand. Press `Q` or `Esc` to unmount and exit (on macOS and Linux, `Ctrl+C` also unmounts cleanly). Without a keyboard (in the background, a service or a container) it stays mounted until it is stopped (`Ctrl+C`, `kill`).

## Interactive options (while mounted):

| Key | Option | Default | Range |
|-----|--------|---------|-------|
| `1` | Max reference depth — how deeply nested DataForge references are followed | 1 | 1–1000 |
| `2` | Max pointer depth — recursion safety limit for DataForge structures | library default | 10–1000 |
| `3` | Max nodes — node count safety limit per DataForge record | library default | 1000–1000000 |

# unp4k.gui - Explorer

`unp4k.gui` is a cross-platform (Windows, macOS, Linux) file explorer for `.p4k` and `.dcb` files, built with [Avalonia](https://avaloniaui.net/). It opens Star Citizen's `Data.p4k` in a couple of seconds and lets you browse, preview, search and extract without unpacking anything first.

```
unp4k.gui [path-to-file] [path-inside-it]
```

On macOS it is an app (`unp4k.app`): open a `.p4k` from Finder with it, or run `open -a unp4k Data.p4k`.

You can also drag a file onto the window, use **File ▸ Open**, or pick one from **File ▸ Open Recent** or the start page (which also lists Star Citizen installs it finds). The window, panes, column widths, sort and preview choices are remembered between sessions. **Help ▸ Keyboard Shortcuts** lists every shortcut (`⌘` on macOS, `Ctrl` elsewhere).

- **Browse** with the P4K Explorer tree (folders and files), the file list (click a column header to sort, drag its edge to resize, double-click the edge to fit), the breadcrumb bar (click a folder, or click the bar to type a path, with completion), the **Go** menu and Back / Forward / Up (`⌘[`, `⌘]`, `⌘↑` on macOS; `Alt+Left`, `Alt+Right`, `Alt+Up` elsewhere; or `Backspace`). **Filter this folder** narrows the list by name. The icon buttons above the tree narrow it to kinds of asset (models, textures, materials, animations, audio, video, data): only folders that hold one somewhere beneath them stay, so the paths a model needs are easy to follow (the preview still brings in its loadouts and paints). Double-click a file (or press `Enter`) to bring the preview forward wherever it is. Right-click a file or folder for Open, Export, Copy Path and more.
- **Open containers** such as `Game.dcb` or nested `.pak`/`.socpak` archives by double-clicking them. They open in place, so their contents appear in the tree and you can type paths through them (e.g. `Data/Game.dcb/libs/foundry/records/...`).
- **Related files nest** under the file they belong to, in the list and the tree: geometry (`.cgfm`, `.cgam`, `.skinm`, `.chrm`), levels of detail (`_lod1`…) and split texture parts (`.dds.N`, `.dds.a`). A geometry file previews as the model it belongs to.
- **Preview** the selected file: CryXML is shown as XML, DataForge records as XML, text with syntax highlighting, DDS textures as images (including Star Citizen's split `.dds.N` mip files), materials (`.mtl`) as rendered material balls above their XML, and anything else as hex.
- **3D models** (`.cgf`, `.cga`, `.skin`, `.chr`, and `.cdf` characters put together from their parts) show with their materials, textures and paint. Drag to orbit, right-drag to pan, scroll to zoom, double-click to reset. **Loadout** picks one of the ship's loadouts (the game's records for it, like its paints), and then **Paint** a livery or paint the game defines (ship liveries, weapon and armour paints); a loadout chooses the paint it comes with, which you can still change. **View** sets the mode (Textured, Solid, Wireframe), the renderer (GPU with OpenGL, or CPU; the CPU is used if OpenGL is unavailable) and **Auto-Orbit**.
- **Audio**: Wwise sounds (`.wem`) and soundbanks (`.bnk`) show their waveform and play in the preview (`Space` plays or pauses, click the waveform to seek, loop, play automatically), and save as WAV or Ogg Vorbis; a soundbank's sounds can all be exported at once.
- **User interfaces**: Scaleform `.gfx` and Flash `.swf` files show their structure (symbols, classes, fonts, text) and their images, including the textures they draw from, which can be exported.
- **More previews**: planet height maps and masks (`.r16`, `.r8`), the sky's star catalogue drawn as a sky map, holoviewer ships (`.obj`), SVG, PNG/JPEG, fonts, Ogg music, formatted JSON planet data, and summaries of the face rigs (`.dna`, `.RigLogic`).
- **Images** zoom (scroll, `+`/`-`), pan (drag) and fit (`F`, or double-click for 100%); show one channel at a time; switch a texture's mip level; and save as PNG. Text has find (`⌘F` in the text) and word wrap; hex has go to offset and copy.
- **Panes**: the P4K Explorer and Preview can be docked to any side, tabbed together, pulled out into their own windows, or closed (bring them back from the View menu); **View ▸ Float Preview on Top** keeps a floating preview above other windows, and **View ▸ Reset Layout** restores the default. What the panes do is written to `dock.log` beside the settings, to help with reports of layout problems.
- **Search** all file names with the search box (`⌘F`/`Ctrl+F`). Every word must appear in the path; `ext:dds` (or `*.dds`) and `type:model` (also texture, audio, material, xml, flash, animation, container, font) narrow it, and **This folder** searches only below the current folder. It also searches containers you have opened.
- **Blend the game database into Data** (View menu): the game reads `Data.p4k`'s Data folder and `Game2.dcb` as one file system, so their paths overlap (`Data/Libs/Foundry/Records/…`). With this on, the database's records appear in Data's folders, marked with a blue database badge.
- **Loadouts and interiors** (View menu, the 3D view's toolbar, and the export dialog): **Include Default Loadout** fits ships and vehicles with the items their game record gives them (thrusters, seats, dashboards, landing gear, weapons, components) at their hardpoints; **Include Interiors** puts their object containers in place (rooms, hangars and bays; large ships take a while). Both apply to the preview and to zip and glTF exports, where each fitted item is its own node. A copy of the hull that some interiors place again is left out.
- **Interior lights** (the **Lights** toggle beside *Interior*, or View ▸ Interior Lights): the interior's lights (projectors, omni, planar and ambient lights, read with their class's defaults, from the containers and their lighting layers) light the ship, the rest dimmed so they show: the 48 nearest the view, each surface lit only from the side facing you, so lights inside do not show through the hull. The slider beside it sets how bright they are (double-click its value for as authored). The Javelin has about 3,000.
- **See-through surfaces**: materials with an *Opacity* below 1 are drawn blended at that opacity, and holograms (the *UIMesh* shader: holo globes, displays) glow over what is behind them rather than drawing solid; glTF exports blend them too, holograms with an emissive colour. Their animated shader effects (pulses, interference) are not reproduced.
- **Animations**: `.caf` clips and `.dba` databases play on a character using their skeleton (found from the game's `.chrparams`), with **In place** to keep the character from walking off. Ships and vehicles play their moving parts: landing gear, canopies, ladders, doors, seats and dashboards, including the fitted items' (gear legs, seats), each part carried by the one it hangs from (gear on a folding wing goes up with the wing). The clips come from the game's actions (its Mannequin fragments, such as *Canopy · Open*, with the sounds they play) and from each animation on its own.
  - **Transport**: play, pause, step a frame (`,` `.`), backwards, speed, and at the end loop, stop or bounce. **Opposites** turns round with the action's opposite (*Close* after *Open*), as the game does, rather than running it backwards.
  - **Sound**: the clips' sounds (Wwise events) play with them at 1× (the speaker in the animation heading turns them on and off; ticks on the timeline mark them), and **Save Sound…** writes what plays as a WAV.
  - **Composer**: the animation heading under the model holds what plays (a clip, or your composition). Expand it (`C`) to arrange clips on lanes against time: choose clips in the list and **Add** them one after another (`Enter`, or double-click) or **Layer** them at the playhead to play together (`Shift+Enter`), or drag one onto a lane; drag blocks to move them, right-click one to play it backwards, add its opposite or copy it, `Delete` to remove the chosen one, `Ctrl/Cmd+Z` to undo. Collapsing it only hides it: the composition plays on, and stays in the clip menu. Another paint or loadout keeps it. **Export Composition…** writes it out as an animation (see Export).
- **Export** the selected files and folders, or the current folder (after asking), with **Export** (`⌘E`/`Ctrl+E`). When it finishes, a bar shows the result with **Reveal** and, if anything went wrong, **Show details**. CryXML is converted to readable XML. For a model, Export opens the export dialog: the format, then what goes in (loadout, interior and its lights, animations and their sounds), how the meshes are laid out (each item its own mesh, skinned to one skeleton, or one merged mesh) and the texture size. Choices that do not apply to the format, or to each other, are greyed out (lights need the interior, sounds need animations, one merged mesh rules out animations), and the last choices are remembered. The formats:
  - the **raw file** as stored;
  - the **raw file with its related files** as a `.zip`: geometry, levels of detail, materials (with their layers) and every texture they use, at their archive paths;
  - **glTF 2.0** for **Blender** or **Godot** (`.glb`), **Unreal Engine 5** (`.gltf` with the textures beside it: drag it into the Content Browser), or **Unity** (`.glb`, with Unity's glTFast package). The model is put together and converted to Y-up, with full-size diffuse and normal textures, the chosen paint, and cut-out or blended transparency for decals and glass.
  - **Interior lights** (with the interior): as glTF lights (`KHR_lights_punctual`, which Blender, Godot, Unity and Unreal import), under a *Lights* node: projectors as spots with their cone, planar lights as half-space spots, omni and ambient lights as points, each with its reach as its range and the game's colour (colour temperature included). The game's units are not physical: an authored intensity of 1 is written as 1,500 cd (select the lights and scale their power to taste). Each light's settings as authored (type, radius, the default, auxiliary, emergency and cinematic states) are in its extras.
  - **With animations** (on by default; the dialog's **Animations**): the model is rigged (one skeleton: skinned parts' bones, and a bone for each part that moves rigidly, placed where it turns) and every animation it has goes in by name: the game's actions (*Canopy · Open*, *Landing Gear · Deploy*) and then each clip, baked at 30 fps. Each animation's sounds are mixed into a `.wav` beside the model, to place on a timeline. Blender imports them as actions, Godot into an AnimationPlayer, Unity (glTFast) as clips and Unreal 5 as animation sequences. For Blender, Godot and Unity, fitted items stay meshes of their own, each under the bone it hangs from (an item that moves by itself, like a gear leg, is skinned); for Unreal every mesh is skinned to the skeleton, which its importer takes best. Untick it for a still model with each item nested under its port, or as one merged mesh. Exporting a `.caf` or `.dba` gives the character (or part) its clips play on, with them. **Export Composition…** (in the animation heading's `⋯` menu) exports your composer timeline as one animation.
  - **Importing into Blender**: Blender's glTF importer draws every bone as a sphere (with *Bone Dir* left at *Blender*), so an animated ship comes in covered in orbs; a ship can have a few hundred bones. Under *Bones & Skin* in the import dialog, tick *Disable Bone Shape* (or choose *Temperance* or *Fortune* for *Bone Dir*, which draws ordinary bones). On a model already imported, hide the armature, or turn off *Bones* in the viewport's *Overlays*; the animations still play. Each animation comes in as an action on the armature, and as a track in the NLA editor: choose one in the Action Editor to play it.
- **Decode** (on by default) converts CryXML and opens containers as folders. Untick it to see and extract every file exactly as stored in the archive, e.g. to get original files for validation or testing.

Everything is read through memory-mapped files. The index stores one 8-byte offset per entry and the folder tree is built in a single pass, so a million-entry archive takes about 70 MB of managed memory. File contents are only read when you preview or extract them. A compressed `.dcb` inside a `.p4k` is unpacked to a temporary file and memory-mapped, rather than held in RAM.

Opening a compressed `.dcb` (such as `Data/Game2.dcb`) decodes it once into a memory-mapped cache file, which later opens reuse (about 0.7 s instead of 1.8 s). Mapped pages are file-backed, so the OS can drop them under memory pressure. A compact mode (`DecodedCacheMode.Compact`, about a tenth of the disk space, but slower) is available in the library. Caches are named after the file's SHA-256, so a patched `Data.p4k` builds a fresh one. They live in `~/Library/Caches/unp4k/decoded` (macOS), `~/.cache/unp4k/decoded` (Linux) or `%LOCALAPPDATA%\unp4k\cache\decoded` (Windows), and can be deleted at any time. unp4k.fs uses the same cache.

The reading code lives in the `unp4k.archive` library, so it can be used without the GUI. The `unforge` library can also write a game database: `DataForgeWriter` builds a `.dcb` from enums, structs (every DataForge data type, single or as arrays, inline classes, references, strong and weak pointers), their instances and records. `docs/p4k-format.md` describes the `.p4k` format byte by byte.

# Building from source

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```
dotnet build unp4k.sln -c Release
dotnet run --project src/unp4k.gui -c Release -- path/to/Data.p4k
```

Packaging for a platform (each tool, and the suite, in `artifacts/<platform>/`):

```
scripts/package.sh win-x64        # also win-x86, win-arm64, linux-x64, linux-arm64, osx-arm64, osx-x64
scripts/package-macos.sh          # just unp4k.app, for this Mac
```

Releases are built by GitHub Actions (`.github/workflows/release.yaml`): every push builds and tests all seven platforms in parallel, and a push to `main` publishes the release.

**Tests**: `dotnet test tests/unp4k.archive.tests` and `dotnet test tests/unp4k.gui.tests` (the explorer's run headless). Tests against the real game files run when `UNP4K_LARGE_ARCHIVE` points at a `Data.p4k`, and `UNP4K_GAME_DCB` at a `Game2.dcb` (by default the one beside that `Data.p4k`); the game's files are never part of the repo, and the tests that need them skip without them. Synthetic fixtures (`tests/unp4k.archive.tests/Fixtures`: an encrypted archive, and a database holding every DataForge type) run everywhere; set `UNP4K_SCREENSHOTS` to a folder to save the explorer's screenshots there.

**Formats**: `docs/p4k-format.md` (the archive), `docs/ivo-format.md` (models, skeletons and animations), `docs/dcb-format.md` (the game database) and `docs/other-formats.md` (textures, audio, materials, loadouts and more).

# File Format Overview:

The p4k files used by Star Citizen are Zip archives.

Star Citizen supports data in multiple modes inside the archive, including STORE, DEFLATE, and custom support for ZSTD.

Star Citizen also implements bespoke encryption over *some* of the data inside the archive - this can all be decrypted with the same public key that is utilized by CryEngine based games for various encryption routines within the engine.

Inside the p4k file, XML files are often stored as CryXML rather than raw XML.

CryXML is a basic serialized XML format which `unforge.exe` is able to deserialize.

Inside the p4k file, there is also a `game.dcb` file, which is a bespoke database format, with similarities to CryXML.

This is the product of what is known internally as "DataForge", and is also able to be converted/extracted using the `unforge.exe` tool.
