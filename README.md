# SIFAS Remaster

A fan-made PC, Linux and macOS player for the 3D music videos of *Love Live! School Idol Festival ALL STARS* (SIFAS), with the
option to use dances, outfits, stages and faces from the arcade game *Love Live! School Idol Festival \~after school
ACTIVITY\~*. It is built in Unity 6 (6000.3.28f1).

This repository holds the source code and every tool that was used to make the game's data. With your own copies of the
games you can rebuild all of it: [EXPORTS.md](EXPORTS.md) lists each data folder and the script that makes it. The
repository contains no game data, no game code and no keys.

Not affiliated with KLab, Bushiroad, SEGA, Sunrise or Lantis. All game content belongs to its owners.

## What is here

| Path | What it is |
|---|---|
| `unity/SifasRemaster/` | The Unity project: player, song select, settings, the arcade dance and outfit port, physics, the downloader |
| `unity/SifasRemaster/Assets/Editor/BuildScript.cs` | Batch-mode builds: Windows (IL2CPP), Linux (IL2CPP, OpenGL) and macOS (Mono, Metal) |
| `tools/arcade/` | Exporters that turn the arcade game's files into the data folders the player reads (dances, faces, outfits, stages, songs), and the PS4 costume and costume effect converters |
| `notes/arcade_test/`, `notes/arcade_stage/`, `notes/arcade_shading/`, `notes/audio_hca/`, ... | The rest of the exporters and batch scripts, and the hand-made lists they read |
| `vendor/sifas-mv-poc/` | The SIFAS pipeline: fetches MV bundles, audio and UI from a SIFAS asset mirror and builds `library/` |
| `tools/d3d11/` | `gen_d3d_shaders.py` translates the game's GLSL shaders to HLSL for Direct3D 11, and `texdecode/` is the native ETC / crunch texture decoder |
| `tools/lyrics/` | Lyrics pipeline: fetch from public sources, fit the timing to the song, check it |
| `notes/linux/` | Linux build script, run on Windows, and a headless smoke test in Docker |
| `notes/macos/` | macOS build script, run on a Mac |
| `notes/arcade_test/batch/buildwin.sh` | Windows build script |
| `notes/lyrics/` | How the lyrics were made (`REPORT.md`) and where each song's lyrics came from (`sources.csv`). No lyrics text |

## What is not here

- **Game data.** The SIFAS library (music videos, audio, UI) and the arcade data folders (`Arcade`, `ArcadeMV`, `ArcadeMembers`,
  `ArcadeOutfits`, `ArcadeStages`) are made by the tools from your own copies.
- **The SIFAS audio key.** Put it in `hca_key.txt` next to the game exe, or in the `SIFAS_HCA_KEY` environment variable. It is
  listed in vgmstream's `src/meta/hca_keys.h`. Without it SIFAS songs play silent. Arcade songs need no key.
- **Direct3D 11 shaders.** OpenGL (the default on Windows and Linux) uses the game's own shaders. For `-force-d3d11`, generate
  them from your library with `tools/d3d11/gen_d3d_shaders.py`.
- **Lyrics.** Only the scripts and the source list. Run `tools/lyrics/` to fetch them yourself.

## Building

Scripts read these environment variables instead of fixed paths:

| Variable | Points to |
|---|---|
| `SIFAS_DEV` | This repository |
| `SIFAS_GAME` | The game folder (the built player plus its data folders) |
| `ARCADE_ROOT` | Your arcade game dump, for the arcade exporters |
| `SIFAS_CDN` | Base URL of a SIFAS asset mirror, for the SIFAS pipeline |
| `UNITY` | The Unity editor exe, for `buildwin.sh` and `buildlinux.sh` |
| `PROJECTS_DIR` | The folder holding the game, this repository and the arcade inputs (only `notes/arcade_shading/tools/dimmer_check.py`) |
| `PYTHON` | Python 3.13 with the packages in `tools/requirements.txt` (default `python`) |

Windows player (Unity 6000.3.28f1 with Windows IL2CPP support and the Visual Studio C++ build tools):

```bash
SS_DEST=unity/BuildTest SS_TAG=main bash notes/arcade_test/batch/buildwin.sh
```

Linux player, built on Windows with the same editor. It needs the editor's Linux Build Support (IL2CPP) module. The final
link step takes 15 to 20 minutes and about 17 GB of RAM; `notes/linux/README.md` has the details.

```bash
DEST=unity/BuildLinux bash notes/linux/buildlinux.sh
```

macOS player (on a Mac, Unity 6000.3.28f1 with Mac Build Support (Mono); untested so far). It builds `SifasRemaster.app`
into the game folder; `notes/macos/README.md` has the steps.

```bash
bash notes/macos/build_on_mac.sh <game folder>
```

The build takes its UI fonts and animations from the library's UI export (`library/ui/export`), so the library has to exist
first.

## Running

Put the player in the game folder next to `library/` and the arcade data folders, then start `SifasRemaster.exe` (Windows)
or `SifasRemaster_Linux.x86_64` (Linux, also on Steam Deck as a non-Steam game with Proton off), or open
`SifasRemaster.app` (macOS) from the game folder.

## Licence

The code in this repository is under the MIT licence (`LICENSE`). Third-party code keeps its own licence, listed in `NOTICE.md`.
