# Making the game data

Every data folder the player reads is made by the scripts in this repository from your own copies of the games. This page
lists each folder, the script that writes it and what it needs. Commands run from the repository root in Git Bash (Windows)
or bash (Linux).

## What you need

| Input | Used for |
|---|---|
| A PC dump of the arcade game *\~after school ACTIVITY\~* (the folder with `ll3.exe`, `live/`, `chr/`, `stage/`, `sound/music.awb`) | Everything under `Arcade*` |
| A clone of [alfarell/love-live-sif-pc](https://github.com/alfarell/love-live-sif-pc) (MIT) | Its `repository/tools` modules read the arcade `.pac`, `.bmar` and texture formats |
| The SIFAC MV Viewer by YumeGipsu (from loveliveradio.ca) | Its `data/catalog.json` lists the songs and every outfit. `run/engine_tables.txt`, a table dump the viewer writes while running, feeds the song defaults |
| SIFAS game data: the `asset_a_en.db`, `masterdata.db` and `dictionary_en_*.db` databases and the asset packs (the game is closed, so this means a community mirror) | `library/` |
| The SIFAS Android APK and an Il2CppDumper `DummyDll` dump of it | The UI export (`library/ui/export`, its animations and shaders) |
| Python 3.13 with `tools/requirements.txt` (numpy, Pillow and UnityPy are enough for the exporters), vgmstream, ffmpeg | All scripts |
| A built player | A few steps render with the player (outfit icons, some stage thumbnails, the SIFAS lip timing) |

Arrange the arcade inputs like this and point `ARCADE_ROOT` at the top folder:

```
<ARCADE_ROOT>/
  Love Live! School idol festival ~after school ACTIVITY~/   the dump
  ref/love-live-sif-pc/                                      the clone
  viewer/SIFAC-MVViewer/                                     the viewer (data/catalog.json, run/engine_tables.txt)
```

`tools/arcade/batch/drun.sh` runs an exporter with these folders mapped to the short paths the scripts use (`/g` dump,
`/tools` love-live-sif-pc, `/cat` catalogue, `/slib` the game's `library`, `/t` the batch folder, `/o` `notes/arcade_test/batch`).
It reads `ARCADE_ROOT`, `SIFAS_GAME` (the game folder) and `PYTHON`. Without them it looks for `../lovelivePS4` and
`../sifas-remaster` next to this repository.

## Arcade songs: `Arcade/<live>/`

One wrapper per kind of song does all steps:

| Song kind | Command |
|---|---|
| SIFAS song with an MV, arcade dance on top | `bash tools/arcade/batch/song.sh <arcade music id>` (lineup from `v5_list.txt`) |
| Arcade-only song on a borrowed SIFAS stage | `bash tools/arcade/batch/nomv_song.sh <music> <donor MV> <place x> <place z>` (batch: `notes/arcade_test/batch/nomv_all.sh`) |
| Song with full arcade members (Saint Snow) | `bash tools/arcade/batch/hd_song.sh <music> <donor MV> <x> <z> <arcade ids> <stand-in SIFAS ids> <outfits>` |

The wrappers install into `unity/Build/` (make it a link to your game folder) and need a built player there for the lip
timing step. The steps behind them, each runnable on its own through `drun.sh`:

| File | Script | Notes |
|---|---|---|
| `cNN.arcd`, `.arcs`, `.arct` (dance), `<music>.arcc`, `.arci` (camera) | `tools/arcade/batch/arc_dance.py <music> <out> <arcade ids>` | Lineups per song are in `notes/arcade_test/batch/v5_list.txt` |
| `face_<music>.txt` | `tools/arcade/batch/arc_face.py`, all songs with `face_all.py` | Needs `notes/arcade_test/faces/facial_datas.bin` and `facial_preset_datas.bin`, which `notes/arcade_test/faces/probe5.py` extracts from `common/common.pac` |
| `offset.txt` | `tools/arcade/batch/check_song.py` | Offsets from `audio_offset.py`, kept in `notes/arcade_test/batch/audio/offsets.csv` |
| `dofcue_<music>.txt`, flare images | `tools/arcade/batch/arc_dof.py` | |
| `stage.txt` | `tools/arcade/batch/arc_stage.py` | Reads `stage_gimmicks.json` from `notes/arcade_test/stage_fx/stage_dump.py` |
| `<music>.hca` | `tools/arcade/batch/arc_wav.py` | Stream map from `music_streams.py` and `music_streams_match.py` (`audio/music_stream_map.csv`) |
| `props_<music>.txt`, prop meshes | `tools/arcade/batch/arc_props.py` | |
| `hd/` (full arcade members) | `notes/arcade_test/hd_chars/scripts/hd_export.py`, `phys_export.py`, `coll_export.py`, `arcshade.py` | Run by `hd_song.sh` through `notes/arcade_test/hd_chars/work/run_wt.sh` |
| `Arcade/song_table.json` | `notes/arcade_stage/gen/song_defaults.py` | Needs the viewer's `engine_tables.txt` |
| `Arcade/brow_profiles.txt` | `tools/arcade/batch/brow_profiles.py` | |

The player reads plain or packed files. `tools/arcade/szpack.py pack` writes the packed form the release uses. The packed
form is lossless: `szpack.py unpack` gives back the exporter's bytes.

## Arcade-only song list: `ArcadeMV/<live>/`

`tools/arcade/batch/nomv_manifest.py` (run by `nomv_song.sh`) writes `manifest.json`, `jacket.jpg` and the chorus preview. It
needs the donor MV's manifest in `library/win/mvs`, the catalogue and the arcade `ui/ui_music_thumbnail.pac`. The song list is
`notes/arcade_test/batch/nomv_list.txt` (from `nomv_list.py`). `nomv_manual.txt` lists the hand-made entries.

## Outfits: `ArcadeOutfits/`

| File | Script |
|---|---|
| The outfit list | `notes/arcade_test/hd_chars/scripts/out_index.py list` |
| `.arch` mesh, textures, `phys.json`, `coll.json` | `notes/arcade_test/batch/out_export.sh` (runs `hd_export.py`, `phys_export.py`, `coll_export.py`) |
| `vcol.bin` | `notes/arcade_test/batch/out_vcol.sh` |
| `skin8.bin`, `arcshade.*` | `notes/overnight/out_tools/skin8_all.sh`, `notes/arcade_shading/tools/shade_all.sh` |
| `index.json` | `out_index.py index` |
| `icon.png` | `notes/arcade_test/batch/out_iconshots.sh` and `out_catalog.sh` (renders with the player) |
| `icon_card.png` | `tools/arcade/card_icons.py` |
| `eyehinoise.txt` | `tools/arcade/batch/eyehi_export.py` |
| `hairlinks.json`, `arcphys.json` | `hairlinks_export.py` writes the first. The second is a hand-made list of three rejected outfits. The build installs both from `notes/arcade_test/hd_chars/scripts/` |
| `_efx/` | `tools/arcade/efx/efx_export.py`, then `efx_ps4.py` for the Paint Memories effects (needs the PS4 version's `ef.pac` and `ef_common.pac`) |
| `_shared/`, packing | `tools/arcade/szpack.py dedupe`, `pack`, `png` |

About 160 outfits (series d151 to d153, d155, d156, d160, d303, d309, d323, d327, d350, d360, d405, d407, d409, d414, d415,
d432) and the Saint Snow d260 outfits exist only in the PS4 version. `tools/arcade/costume_port/ps4cos.py` converts a PS4 dump's
costume files to the arcade layout. `add_cards.py` and `catalog_add.py` add their rows to the arcade card table and the viewer
catalogue. Without a PS4 dump you get the arcade outfits only.

## Members: `ArcadeMembers/`

`notes/arcade_test/hd_chars/scripts/arc_members.py` writes `members.json`. `notes/arcade_coverage/saintsnow/tools/ss_members.py`
adds the Saint Snow outfit names. `tools/arcade/arc_member_cards.py` makes the pictures from the arcade card art.

## Stages: `ArcadeStages/`

| File | Script |
|---|---|
| `stNNN/arcstage.json`, `arcstage.bin`, cubemaps, textures | `notes/arcade_stage/tools/arc_stage_export.py` |
| `stNNN/arcfx.json`, `efx/`, laser images, `collision.bin` | `notes/arcade_stage/tools/arc_stage_fx_export.py` |
| `show.json`, `cues_*.json`, `dofstage_*.txt`, `dofsong_*.txt`, `stagelink.json` | `notes/arcade_stage/tools/arc_stage_show.py` |
| `_monitor/` (stage screen videos) | `notes/arcade_stage/tools/arc_monitor_export.py` (needs ffmpeg) |
| `_ctrl/efx/` | `tools/arcade/efx/efx_ctrl_export.py` |
| `dress_illum.json` | `notes/arcade_stage/gen/dress_illum.py` |
| `stNNN/thumb.png` | `notes/arcade_stage/thumbs/stage_thumbs.py`. Six stages have no arcade thumbnail and use a player render |

Stages st090, st190 and st290 come with the MV viewer. st091 and st113 are SIFAS stages rebuilt in the arcade format by
`tools/arcade/stage_port/sifas_stage.py` and `sifas_fx.py`.

## SIFAS library: `library/`

The SIFAS pipeline is in `vendor/sifas-mv-poc/`. Set `SIFAS_CDN` to the base URL of a SIFAS asset mirror (ending in
`/static/`) and put the databases in `vendor/sifas-mv-poc/data/db/`. The library is written to `vendor/sifas-mv-poc/library/`.
Copy its `win/`, `ui/`, `lyrics/` and `sifas_dl_index.json` into the game folder's `library/`.

| Output | Script |
|---|---|
| `win/mvs/*/manifest.json`, `win/lib/...` (MV bundles, audio, movies, suit views) | `vendor/sifas-mv-poc/scripts/mvlib.py fetch-all` (`mvlib_docker.sh` runs it in Docker). The player's own downloader fetches the same bundles |
| `win/suits.json` | `scripts/suitindex.py` |
| `sifas_dl_index.json` (the downloader's index) | `vendor/sifas-mv-poc/downloader/tools/make_index.py` |
| `ui/data/` | `scripts/uidata.py`, `inlineimg.py`, `livedetail.py`, `statictext.py` |
| `ui/export/`, `ui/export/anim`, `ui/shaders` | `scripts/uiexport.py`, `uianim.py`, `uishaders.py` (need the APK and the DummyDll dump) |

Older libraries stored audio as WAV. `notes/audio_hca/tools/convert.py` converts it to the `.awb` the player reads.

## Lyrics: `library/lyrics/`

`tools/lyrics/` fetches lyrics from public sites (LRCLIB, NetEase, YouTube captions, the Love Live! fandom wiki) and fits the
timing to each song. `notes/lyrics/REPORT.md` describes the method and `sources.csv` lists the source used for each song.

## Not reproducible from the game files alone

- A few steps take their input from a running program: the viewer's `engine_tables.txt`, and the outfit icons and six stage
  thumbnails rendered with the player.
- Hand-made lists: `notes/arcade_test/batch/v5_list.txt` (lineups), `sweep_list.txt` (song list), `nomv_manual.txt`,
  `place.txt` (stand positions for borrowed stages), `arcphys.json`, and the hidden-object table at the top of
  `tools/arcade/batch/arc_stage.py`. `hd_song.sh` takes the Saint Snow stand-in slots and outfits as arguments. Its header
  lists the ones used.
