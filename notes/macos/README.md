# Building SIFAS Remaster on a Mac

You need two archives:
- `sifas-remaster.7z`: the game folder (songs, arcade data, library, Windows and Linux players).
- `sifas-remaster-unity.7z`: the Unity project and this build script.

Open both with Keka or The Unarchiver (macOS can't open .7z on its own). Put the two folders anywhere, for example both in
`~/Games`.

## 1. Install Unity (once)
1. Install Unity Hub from unity.com and sign in with a free Unity account (Personal licence).
2. In the Hub: Installs > Install Editor > Archive, and install exactly **6000.3.28f1**. Tick the module
   **Mac Build Support (Mono)**. Optional: **Mac Build Support (IL2CPP)** for a faster player (that one also needs Xcode
   from the App Store).

## 2. Build
Open Terminal and run, with your own paths:
```
cd ~/Games/sifas-remaster-unity
bash notes/macos/build_on_mac.sh ~/Games/sifas-remaster
```
The first build imports the whole project and takes a while (30-60 minutes); later builds are faster. Add `IL2CPP=1` in
front (`IL2CPP=1 bash notes/macos/build_on_mac.sh ...`) for the IL2CPP player. If Unity is not in the default place, give
its binary as a second argument (`.../Unity.app/Contents/MacOS/Unity`).

The script builds `SifasRemaster.app`, copies it into the game folder (next to `Arcade`, `library` and the others) and
signs it for your Mac. The log is `unity/build_mac.log`.

## 3. Play
Open `SifasRemaster.app` in the game folder. Keep it in that folder: it reads the songs from the folders beside it.
Settings are saved in `~/Library/Application Support/local/SifasRemaster`.

## Good to know
- This macOS version has never been run on a Mac. It uses the same shader and texture path as the Windows D3D11 mode
  (the game's original OpenGL shaders don't run on Metal). If something looks wrong, send `unity/build_mac.log` and the
  player log (`~/Library/Logs/local/SifasRemaster/Player.log`).
- If you move the app to another Mac, run this once there: `xattr -cr SifasRemaster.app`.
