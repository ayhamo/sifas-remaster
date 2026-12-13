# Linux / SteamOS build (12-13)

Native Linux IL2CPP player, built in Docker on the PC (Docker Desktop) with the GameCI image
`unityci/editor:ubuntu-6000.3.28f1-linux-il2cpp-3` (same Unity version as the Windows build, Linux IL2CPP module and
toolchain inside). The Windows Unity install is not touched.

## Pieces
- `BuildScript.BuildLinuxIl2cpp` (Assets/Editor/BuildScript.cs): same settings as the Windows player, target
  StandaloneLinux64, OpenGL Core only (the game's GLES3 shader programs run as GL Core; Vulkan would not run them).
- `Plugins/x86_64/libSifasTexDecode.so`: the ETC decoder (D3DTextures) for Mesa, built by
  `tools/d3d11/texdecode/build_linux.sh` (Docker, Debian bookworm, needs glibc 2.35+).
- `SifasDownload.AudioPaths.Native`: manifest paths written with `\` (the arcade-only manifests' bgm_file, and
  LibraryManager.ResolveFile) get `/` on Linux.
- `MvPlayer.MemLog` (-memlog): the kernel32 memory call is Windows-only.
- MvApp's message box and WindowPos are already Windows-only (`#if UNITY_STANDALONE_WIN`).

## Container (once)
```bash
MSYS_NO_PATHCONV=1 docker run -d --name sifas-linux --hostname sifas-linux --mac-address 02:42:ac:11:00:43 \
  -v "<this repo>:/work" -v "<game folder>:/game:ro" \
  -v "C:/ProgramData/Unity/Unity_lic.ulf:/seed/Unity_lic.ulf:ro" \
  -v sifas-linux-license:/root/.local/share/unity3d -v sifas-linux-config:/root/.config/unity3d \
  unityci/editor:ubuntu-6000.3.28f1-linux-il2cpp-3 sleep infinity
```
Licence (you run it, it asks for your Unity login): `docker exec -it sifas-linux bash /work/notes/linux/activate.sh`.
The fixed hostname and MAC keep the licence binding when the container is made again.

## Build
`bash notes/linux/buildlinux.sh` -> `unity/BuildLinux` (exe `SifasRemaster_Linux.x86_64`, `SifasRemaster_Linux_Data`,
`UnityPlayer.so`, `GameAssembly.so`, `libdecor*.so`). Renamed from Unity's `SifasRemaster` so the Linux player sits in the same
game folder as the Windows one (each reads its own `<exe name>_Data`, both share the data folders; user 12-13).
Never use the game folder as DEST: the script empties DEST first. Install = copy only those player files into the game folder.
Smoke test: `bash notes/linux/smoketest.sh` (hidden, Xvfb + Mesa llvmpipe in Docker; shots and log in notes/linux/smoke). The first build imports the whole project for Linux (slow); `.il2cpp/p_linux/Library` is kept.

## On the Deck
Unzip the game folder (both players inside) and run `SifasRemaster_Linux.x86_64`: mark it executable once (a zip made on
Windows drops the flag: Dolphin Properties > Permissions, or `chmod +x`), add it to Steam as a non-Steam game, Proton off.
Linux file names are case-sensitive: a data path whose case differs from the file on disk fails there and not on Windows.
