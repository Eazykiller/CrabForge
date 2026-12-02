# CrabForge on Linux

CrabForge runs natively on Linux x64. The GUI uses Avalonia (X11, or XWayland on Wayland desktops), the 3D views use OpenGL, and audio goes through PulseAudio or PipeWire.

## Requirements

| Component | Needed for | Package (Arch / Debian/Ubuntu / Fedora) |
|---|---|---|
| `libpulse-simple.so.0` | Audio playback | `libpulse` / `libpulse0` / `pulseaudio-libs` (already there with PipeWire's `pipewire-pulse`) |
| OpenGL driver (Mesa or vendor) | World, Peds, and 3D model views | `mesa` / `libgl1-mesa-dri` / `mesa-dri-drivers` |
| `wine` | Bink 2 video playback and export | `wine` / `wine` / `wine` |
| `ffmpeg` | `.mp4` / `.mov` video export | `ffmpeg` / `ffmpeg` / `ffmpeg` |
| `fontconfig`, `libICE`, `libSM` | Avalonia runtime | normally preinstalled |

The release build is self-contained, so you don't need a .NET runtime.

## Install

1. Download `CrabForge-gui-linux-x64.zip` from the [releases page](https://github.com/SKBwastaken/CrabForge/releases) and extract it.
2. Run the installer from the extracted folder:

   ```sh
   ./install.sh
   ```

   It installs for the current user only (no root):

   | Path | Contents |
   |---|---|
   | `~/.local/opt/crabforge/` | Program files |
   | `~/.local/bin/crabforge` | GUI launcher |
   | `~/.local/bin/rageforge` | CLI |
   | `~/.local/share/applications/crabforge.desktop` | App menu entry |

   Make sure `~/.local/bin` is on your `PATH`.

You can also skip the installer and run `./RageForge.Gui` or `./rageforge` straight from the extracted folder.

To uninstall, delete the paths listed above.

## Bink 2 video (optional)

CrabForge decodes `.bk2` files with RAD's `radvideo64.exe` (`BinkConv`), which only exists for Windows. On Linux, CrabForge starts it through Wine automatically.

1. Download **The RAD Video Tools** (the Windows installer) from <https://www.radgametools.com/bnkdown.htm>. The *command line Player for GNU/Linux* listed on that page can only play videos and can't convert them, so it won't work.
2. Install it into your Wine prefix:

   ```sh
   wine RADTools.exe
   ```

3. Keep the default install folder. CrabForge searches these locations:
   - `$WINEPREFIX/drive_c/Program Files (x86)/RADVideo/radvideo64.exe`
   - `~/.wine/drive_c/Program Files (x86)/RADVideo/radvideo64.exe`
   - the `Program Files` variants of both

   If it isn't found, use **Set radvideo64.exe…** in the Audio / Video pane to pick it manually.

To export videos to `.mp4` / `.mov`, you also need `ffmpeg` on `PATH`. Raw `.bk2` export works without any external tools.

## Where data is stored

Windows uses `%LOCALAPPDATA%\RageForge\`. On Linux the same files go to `~/.local/share/RageForge/`, including the index cache, favorites, notes, settings, thumbnails, and `crash.log`. Temporary video work files go to `/tmp/RageForge/`.

## Differences from Windows

- **Audio output** uses PulseAudio/PipeWire instead of WinMM.
- **First-person mouse look** in the World view uses pointer capture instead of cursor warping. Hold the left mouse button and drag.
- **Game folder scan** ignores the case of `.rpf` / `.ttpf` file extensions, because Linux file systems are case-sensitive.
- **In-app updater** writes a shell script instead of a `.cmd` file and downloads `CrabForge-gui-linux-x64.zip`.

## Build from source

You need the .NET 10 SDK (Arch: `dotnet-sdk-10.0`).

```sh
dotnet build RageForge.slnx -c Release
dotnet test -c Release
./src/RageForge.Gui/bin/Release/net10.0/RageForge.Gui
```

To build a self-contained release folder plus `CrabForge-gui-linux-x64.zip`:

```sh
packaging/linux/publish.sh [version] [outdir]   # default outdir: publish/linux-x64
```

To update a git checkout (pull, rebuild, restart):

```sh
./update.sh
```

## Troubleshooting

- **No sound:** check that `pactl info` works. If it doesn't, install `pipewire-pulse` (or PulseAudio). Errors are printed to stderr with the `[audio]` prefix.
- **"Wine is required…" when playing a video:** install `wine` and make sure it's on `PATH`.
- **A blank or black 3D view:** start with `LIBGL_ALWAYS_SOFTWARE=1 crabforge` to rule out a driver problem.
- **The window doesn't show up on Wayland:** make sure XWayland is available.
