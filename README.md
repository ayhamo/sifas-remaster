# SIFAS Remaster

A fan-made PC and Linux player for the 3D music videos of *Love Live! School Idol Festival ALL STARS* (SIFAS), with the
option to use dances, outfits, stages and faces from the arcade game *Love Live! School Idol Festival ~after school
ACTIVITY~*. It is built in Unity 6 (6000.3.28f1).

This repository holds the source code and the tools that were used to make the game's data. It contains no game data,
no game code and no keys. To run anything you need your own copies of the games.

Not affiliated with KLab, Bushiroad, SEGA, Sunrise or Lantis. All game content belongs to its owners.

## What is here

| Path | What it is |
|---|---|
| `unity/SifasRemaster/` | The Unity project: player, song select, settings, the arcade dance and outfit port, physics, the downloader |
| `unity/SifasRemaster/Assets/Editor/BuildScript.cs` | Batch-mode builds: Windows (IL2CPP) and Linux (IL2CPP, OpenGL) |
| `tools/arcade/` | Exporters that turn the arcade game's files into the data folders the player reads (dances, faces, outfits, stages, songs) |
| `tools/d3d11/` | `gen_d3d_shaders.py` translates the game's GLSL shaders to HLSL for Direct3D 11, and `texdecode/` is the native ETC / crunch texture decoder |
| `tools/lyrics/` | Lyrics pipeline: fetch from public sources, fit the timing to the song, check it |
| `notes/linux/` | Linux build in Docker and a headless smoke test |
| `notes/arcade_test/batch/buildwin.sh` | Windows build script |
| `notes/lyrics/` | How the lyrics were made (`REPORT.md`) and where each song's lyrics came from (`sources.csv`). No lyrics text |

## What is not here

- **Game data.** The SIFAS library (music videos, audio, UI) and the arcade data folders (`Arcade`, `ArcadeMV`, `ArcadeMembers`,
  `ArcadeOutfits`, `ArcadeStages`) are made by the tools from your own copies.
- **The SIFAS audio key.** Put it in `hca_key.txt` next to the game exe, or in the `SIFAS_HCA_KEY` environment variable. It is
  listed in vgmstream's `src/meta/hca_keys.h`. Without it SIFAS songs play silent. Arcade songs need no key.
- **Direct3D 11 shaders.** OpenGL (the default on Windows and Linux) uses the game's own shaders. For `-force-d3d11`, generate
  them from your library with `tools/d3d11/gen_d3d_shaders.py`.
- **Unity-Chan Toon Shader 2.** One optional remaster mode uses it. Add it from its own repository under
  `unity/SifasRemaster/Assets/Vendor/Toon/` if you want that mode.
- **Lyrics.** Only the scripts and the source list. Run `tools/lyrics/` to fetch them yourself.

## Building

Scripts read these environment variables instead of fixed paths:

| Variable | Points to |
|---|---|
| `SIFAS_DEV` | This repository |
| `SIFAS_GAME` | The game folder (the built player plus its data folders) |
| `ARCADE_ROOT` | Your arcade game dump, for the arcade exporters |
| `PROJECTS_DIR` | The folder that holds the three above (`tools/arcade/batch/drun.sh` only) |
| `PYTHON` | Python 3.13 with the packages in `tools/requirements.txt` (default `python`) |

Windows player (Unity 6000.3.28f1 with Windows IL2CPP support and the Visual Studio C++ build tools):

```bash
SS_DEST=unity/BuildTest SS_TAG=main bash notes/arcade_test/batch/buildwin.sh
```

Linux player (Docker, Unity's Linux IL2CPP editor image). The one-time licence step is in `notes/linux/README.md`.

```bash
DEST=unity/BuildLinux bash notes/linux/buildlinux.sh
```

The build takes its UI fonts and animations from the library's UI export (`library/ui/export`), so the library has to exist
first.

## Running

Put the player in the game folder next to `library/` and the arcade data folders, then start `SifasRemaster.exe` (Windows)
or `SifasRemaster_Linux.x86_64` (Linux, also on Steam Deck as a non-Steam game with Proton off).

## Licence

The code in this repository is under the MIT licence (`LICENSE`). Third-party code keeps its own licence, listed in `NOTICE.md`.
