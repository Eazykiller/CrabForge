# CrabForge

Independent open-source research, visualization, and extraction toolkit for next-generation RAGE engine archives (`RPF9` archives and `TTPF` texture stores). GUI + CLI, Windows x64 and Linux x64.

> **Disclaimer:** This repository contains **source code only**. It contains **no copyrighted game files, game assets, encryption keys, or proprietary third-party binaries**. All tests use synthetic data. Users are solely responsible for ensuring they only inspect lawfully accessible local files.

## Credits & Lineage

This edition combines the latest upstream viewer/assembler improvements with restored export capabilities and new quality-of-life features:

- **[nullbrik/RageForge](https://github.com/nullbrik/RageForge) (`v0.7.271126`)** — Upstream base: RPF9 carving & TTPF decoding core, 3D World streaming viewer, 3D Peds character/animal assembler, Xbox BCPack BC1 support, RDNA2 shader disassembler, unit test suite, and safe browser-only update check.
- **[Ahmet-Dedeler/bcpack-rs](https://github.com/Ahmet-Dedeler/bcpack-rs)** — Clean-room BCPack BC7 block rebuild and constant tables (MIT OR Apache-2.0), used for full-size BC7 textures stored in Xbox BCPack chunks.
- **[zsy-miao/RageForge](https://github.com/zsy-miao/RageForge) (`v0.4.1`)** — Restored export & extraction layer: `Png` writer, `GltfExport` (`.glb`), `SceneExport`, `AwcDecoder.WriteWav`, GUI raw/batch texture export, and CLI export commands (`export`, `export-all`, `export-area`, `ttpf dump`, `ttpf dump-all`).

## Features

- **Explorer (`Ctrl+1`):** Browse indexed resources by category, archive, texture store, or favorites, with non-filtering **Find in List** (`Ctrl+G`, `F3` / `Shift+F3`), **Reveal in Archive**, 1:1 Windows Explorer resizable columns (auto-fit & visibility toggles), and live right-hand 3D/Audio/Video preview sidebars (including **World / Map**, **Interiors**, and **Map Placements**).
- **World (`Ctrl+2`):** Fly over the map in 3D with native LOD hierarchy streaming (HD, LOD, SLOD1-3) up to 6 km, sky, time of day, fog, water, and **First-Person fly camera (`F`)** (`WASD`, `Space` up, `Ctrl` down, `Shift` boost, mouse-wheel speed, `Esc` release).
- **Peds (`Ctrl+3`):** Assemble modular characters and animals in 3D with face textures and export directly as `.glb`.
- **Models (`Ctrl+4`):** Dedicated 3D model browser with a resizable ~4:3 right-hand 3D preview sidebar (`Rotate` with smooth cubic-bezier resume, `Wire`, `Textures`, `Lock Cam`, `Reset`, LOD/layer switcher, cavity + 3-point studio shading, pop-out `ViewerWindow`, and batch `.glb` export).
- **Audio (`Ctrl+5`):** Every AWC archive, grouped automatically (music & long streams, stems, engines, dialogue, SFX banks), with persistent header caching, waveform preview, live volume/mute, and `.wav` export.
- **Radio (`Ctrl+6`):** Radio stations, music banks, mixes, host voice lines, and songs with titles & durations, plus **Live Radio Mode** (`Tune In`, synchronized 60-minute broadcast clock, instant station zapping with `< Prev` / `Skip` / `Next >`, optional radio tuning static, real `0xBD` `INTRO`/`OUTRO` marker-timed DJ talkover with music ducking, shared global ads & news toggle, and `15 / 30 / 60 min` offline WAV mix export).
- **Favorites (`Ctrl+7`):** Search, filter by type, star (`Ctrl+D`), rename (`R` / `F2`), apply color tags & hotkey presets, and import/export portable JSON Tag Packs (`crabforge-tags.json`).
- **Textures (`.ttpf`):** AMD Gfx10/RDNA2 detiling + BC1–BC7 + Xbox BCPack BC1/BC7, smooth scroll-wheel zoom (`10%–1600%`), and `.png` export.
- **Video (`Bink 2`):** Header inspection, in-app playback with synchronized audio & timeline scrubbing (requires local `radvideo64.exe`), and export to `.mp4`, `.mov` (requires local `radvideo64.exe` + `ffmpeg.exe`), or raw `.bk2`.
- **Shaders:** RDNA2 pipeline cache disassembly (GFX10.3 ISA and pseudo-HLSL).

## Optional External Tools (Not Bundled)

To comply with third-party licenses, no proprietary binaries are included in this repository or its releases:

- **RAD Video Tools (`radvideo64.exe`):** Required for in-app `.bk2` video playback and `.mp4`/`.mov` video conversion. Download officially from [radgametools.com](https://www.radgametools.com/bnkdown.htm) and either install RAD Video Tools or place `radvideo64.exe` in the same folder as `RageForge.Gui.exe`.
- **FFmpeg (`ffmpeg.exe`):** Required only for `.mp4` / `.mov` video encoding (must be in `PATH` or in the same folder as `RageForge.Gui.exe`). Raw `.bk2` export works without external tools.

## Linux

CrabForge runs natively on Linux x64 (X11 or XWayland). Download `CrabForge-gui-linux-x64.zip` from the releases page, extract it, and run `./install.sh` to install it for the current user (`~/.local/opt/crabforge`, a `crabforge` / `rageforge` launcher in `~/.local/bin`, and a desktop entry). You can also run `./RageForge.Gui` directly from the extracted folder.

- **Audio** plays through PulseAudio or PipeWire (`pipewire-pulse`), via `libpulse-simple.so.0`.
- **Bink 2 video** needs the Windows `radvideo64.exe`, which CrabForge runs through **Wine** (`wine` on `PATH`). Install RAD Video Tools into your Wine prefix (it is found automatically in `~/.wine` or `$WINEPREFIX`) or pick `radvideo64.exe` manually in the app.
- **Video export** additionally needs `ffmpeg` on `PATH`.
- User data lives in `~/.local/share/RageForge/` instead of `%LOCALAPPDATA%\RageForge\`.
- First-person mouse lock in the World view uses pointer capture instead of cursor warping.

Build a release folder yourself with `packaging/linux/publish.sh`. Source checkouts update with `./update.sh`. See [docs/LINUX.md](docs/LINUX.md) for details.

## CLI

```
rageforge index <gameRoot>                        Index every archive (cached)
rageforge categories <gameRoot>                   Categories with item counts
rageforge archives <gameRoot>                     Archives with item counts
rageforge list <gameRoot> [category] [n]          List indexed files of a category
rageforge search <gameRoot> <text> [n]            Search every archive by name
rageforge show <gameRoot> <name>                  Describe a model, textures, audio, video, place or text
rageforge peds <gameRoot> [filter]                Characters and animals with their pieces
rageforge export <gameRoot> <name> <out>          Export .glb, .png, .wav, .bk2, text, or raw
rageforge export-all <gameRoot> <category> <out>  Export every file of a category
rageforge export-area <gameRoot> <block> <radius> <out>  Export a map area as one .glb
rageforge info <archive.rpf>                      Show an RPF9 header
rageforge ttpf list <store.ttpf>                  List textures in a store
rageforge ttpf dump <store.ttpf> <out> [format]   Decode every texture to PNG
rageforge ttpf dump-all <gameRoot> <out>          Decode every store of the game
rageforge shaders <shaders.rpf> [n] [--hlsl]      Shader cache summary or one shader's disassembly
rageforge materials <gameRoot> <model>            Shader parameters and textures of a model
```

## Local Files & Privacy

CrabForge opens archives read-only and never modifies original files. It stores only local user data under `%LOCALAPPDATA%\RageForge\` (Linux: `~/.local/share/RageForge/`; kept for full backwards compatibility with existing indexes and settings):

- `index\` — cached scan metadata
- `favorites.json`, `labels.json`, `colors.json`, `notes.json`, `presets.json` — user tags, favorites, presets, and archive notes
- `columns.json`, `keybindings.json`, `lastfolder.txt`, `theme.txt`, `volume.txt` — UI preferences
- `audio-meta-v1.bin`, `radio-songs-v1.json` — local audio/radio header caches
- `crash.log` — local error log

## Build from Source

Requires the .NET 10 SDK.

```
git clone https://github.com/SKBwastaken/CrabForge.git
cd CrabForge
dotnet build RageForge.slnx -c Release
dotnet test -c Release
```

## License

CrabForge is licensed under the [GNU Lesser General Public License v3.0](LICENSE) (`LGPL-3.0-only`). The LGPL supplements the [GNU GPL v3.0](COPYING), included as required. Third-party notices are listed in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

This project is independent and is not affiliated with or endorsed by Rockstar Games, Take-Two Interactive, or Epic Games.
