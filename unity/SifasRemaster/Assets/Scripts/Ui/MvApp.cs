// App-level flow like the game's scene transitions (song_select_ui.md §1): LiveMusicSelect -> LiveMvDeckSelect -> LiveMv,
// and after the MV (natural end or Exit) back to LiveMusicSelect (LiveMvScene.get_NextSceneTransitionData 0x223E8F0 makes a
// new LiveMusicSelectScene.TransitionData). The selection travels in static state, as in the game (the LiveMv TransitionData
// is the parameterless ctor). Without -mv the player opens the song select; with -mv it plays that folder directly (old CLI).
using System;
using System.IO;
using UnityEngine;
using UnityEngine.SceneManagement;

public static class MvApp
{
    public static string PendingMv;        // MV folder chosen in the deck screen
    public static string PendingLineup;    // custom deck, same syntax as -lineup (member[:suit],...), null = original
    public static bool FromUi;             // the MV was started from the UI: exit returns to the song select
    public static int LastLiveId;          // song select restores the selection to this live
    // (no stored stage: the deck screen always opens on the last stage, LiveMvDeckSelectVO ctor 0x25EC500 LastOrDefault)

    public static string Arg(string name)
    {
        var a = CmdArgs.All;
        for (int i = 0; i < a.Length; i++) if (a[i] == name) return i + 1 < a.Length ? a[i + 1] : "";
        return null;
    }

    // library/ (ui/export, ui/data, win/mvs): -library <dir>, else the first parent of the exe folder that has library/ui.
    public static string LibraryDir
    {
        get
        {
            if (libDir != null) return libDir;
            var a = Arg("-library");
            if (!string.IsNullOrEmpty(a)) return libDir = Path.GetFullPath(a);
            var d = new DirectoryInfo(Path.GetDirectoryName(Application.dataPath));
            for (int i = 0; i < 6 && d != null; i++, d = d.Parent)
            {
                var p = Path.Combine(d.FullName, "library");
                if (Directory.Exists(Path.Combine(p, "ui"))) return libDir = p;
                // remaster copy: the main player project next to this one (sifas-mv-poc/library), so the song select works without a copy
                var sib = Path.Combine(Path.Combine(d.FullName, "sifas-mv-poc"), "library");
                if (Directory.Exists(Path.Combine(sib, "ui"))) return libDir = sib;
            }
            return libDir = "";
        }
    }
    static string libDir;

    // The MV library was not found (user 12-09 audit, ship.md #1 blocker): the exe used to open and quit with exit code 1 and
    // only Player.log said why. A Windows message box says where the library is looked for, then the player quits. Batch mode
    // (and the editor) only log it: nobody would be there to close the box.
    public static void LibraryMissing()
    {
        string exeDir = Path.GetDirectoryName(Application.dataPath);
        string msg = LibraryDir.Length == 0
            ? "The MV library folder was not found.\n\nIt is looked for as a folder named \"library\" with a \"ui\" folder inside, next to the game ("
              + exeDir + ") or in one of up to 5 folders above it.\n\nMove the library folder there, or start the game with -library <folder>."
            : "The MV library at\n" + LibraryDir + "\nhas no song list (ui\\data\\songs.json).\n\nCheck that the library folder is complete, or start the game with -library <folder>.";
        Debug.LogError("[UI] " + msg.Replace("\n\n", " ").Replace('\n', ' '));
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        if (!Application.isBatchMode)
        {
            try { MessageBoxW(IntPtr.Zero, msg, "SIFAS Remaster", 0x10 | 0x10000 | 0x40000); }   // MB_ICONERROR | MB_SETFOREGROUND | MB_TOPMOST
            catch (Exception e) { Debug.LogError("[UI] message box failed: " + e.Message); }
        }
#endif
        Application.Quit(1);
    }
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
#endif

    // Where a cache the player writes next to the exe goes (user 12-09 audit, ship.md #5): <exe>/<sub> as before when that
    // folder can be written; under a read-only install (Program Files) every write there failed (BakeCache: the hands baked
    // again at every load), so then %LOCALAPPDATA%\SifasRemaster\<sub>. Tested once per folder (create and delete a small
    // file), the choice logged once. Main thread (Application.dataPath).
    public static string WritableDir(string sub)
    {
        string r;
        lock (writable) if (writable.TryGetValue(sub, out r)) return r;
        var exe = Path.Combine(Path.GetDirectoryName(Application.dataPath), sub);
        r = exe;
        if (!CanWrite(exe))
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrEmpty(local)) r = Path.Combine(Path.Combine(local, "SifasRemaster"), sub);
            Debug.LogWarning("[APP] " + exe + " cannot be written (read-only install?): " + sub + " goes to " + r);
        }
        else Debug.Log("[APP] " + sub + " in " + r);
        lock (writable) writable[sub] = r;
        return r;
    }
    static readonly System.Collections.Generic.Dictionary<string, string> writable = new System.Collections.Generic.Dictionary<string, string>();
    // true when dir exists or can be made, and a file can be created and deleted in it
    public static bool CanWrite(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            var f = Path.Combine(dir, ".write_test_" + System.Diagnostics.Process.GetCurrentProcess().Id + ".tmp");
            File.WriteAllBytes(f, new byte[1]);
            File.Delete(f);
            return true;
        }
        catch (Exception) { return false; }
    }

    public static string UiExportDir { get { return Path.Combine(Path.Combine(LibraryDir, "ui"), "export"); } }
    public static string UiDataDir { get { return Path.Combine(Path.Combine(LibraryDir, "ui"), "data"); } }
    public static string MvsDir { get { return Path.Combine(Path.Combine(LibraryDir, "win"), "mvs"); } }
    // the arcade-only songs' stand-in MVs (SongSelectUi.AddArcadeOnly, tools/arcade/batch/nomv_manifest.py)
    public static string ArcadeMvDir { get { return Path.Combine(Path.GetDirectoryName(Application.dataPath), "ArcadeMV"); } }
    // an arcade-only song's stand-in MV folder can play: its manifest is there and so is every file it loads, the donor MV's
    // bundles in this library included (LibraryManager.ResolveFile). Not ready: the deck offers the donor MV's download.
    public static bool StandInReady(string dir)
    {
        try
        {
            var files = SifasDownload.LibraryManager.ManifestFiles(dir, LibraryDir.Length > 0 ? MvsDir : null);
            if (files == null) return false;
            foreach (var f in files) if (!File.Exists(f)) return false;
            return true;
        }
        catch (Exception e) { Debug.LogWarning("[UI] stand-in MV " + dir + " not read: " + e.Message); return false; }
    }

    // file:/// URL of a local file for UnityWebRequest: '%', '#' and '?' in the path are escaped, so a folder name with them
    // stays part of the path instead of reading as an escape, a fragment or a query (audit 2026-11-28 #24). Every other
    // character is passed as before, so the URL of a path without them is unchanged.
    public static string FileUrl(string path)
    {
        return "file:///" + path.Replace('\\', '/').Replace("%", "%25").Replace("#", "%23").Replace("?", "%3F");
    }
    public static bool HasUi { get { return LibraryDir.Length > 0 && File.Exists(Path.Combine(UiDataDir, "songs.json")); } }

    // The in-exe downloader (Scripts/Download, SifasDownload namespace), opened once. Its index is <library>/sifas_dl_index.json
    // (a copy of downloader/index/sifas_dl_index.json, built by downloader/tools/make_index.py); -dlindex <file> overrides it.
    // null when the index is missing or broken: the screens then fall back to the static members.json flags and offer no
    // downloads.
    public static SifasDownload.LibraryManager Downloads
    {
        get
        {
            if (downloadsTried) return downloads;
            downloadsTried = true;
            var idx = Arg("-dlindex");
            if (string.IsNullOrEmpty(idx)) idx = Path.Combine(LibraryDir, "sifas_dl_index.json");
            if (LibraryDir.Length == 0 || !File.Exists(idx)) { Debug.LogWarning("[DL] no download index at " + idx + ": downloads off"); return null; }
            try
            {
                var t = Time.realtimeSinceStartup;
                downloads = SifasDownload.LibraryManager.Open(idx, LibraryDir);
                downloads.PackCacheDir = null; downloads.KeepPacks = false; downloads.KeepRaw = false;
                downloads.ArcadeMvDir = ArcadeMvDir;   // gc keeps the donor bundles the arcade-only songs load
                downloads.Log = s => Debug.Log(s);   // called on the worker thread; Debug.Log is thread-safe
                Debug.Log("[DL] index " + idx + " opened in " + (Time.realtimeSinceStartup - t).ToString("F2") + " s");
            }
            catch (Exception e) { Debug.LogError("[DL] index " + idx + " failed: " + e); downloads = null; }
            return downloads;
        }
    }
    static SifasDownload.LibraryManager downloads; static bool downloadsTried;

    // arcOutfits: the deck's own arcade outfit picks for this MV (MvDeckUi, "member:series,...", "" = none), else null
    public static void PlayMv(string dir, string lineup, string arcOutfits = null)
    {
        PendingMv = dir; PendingLineup = lineup; FromUi = true;
        if (!Showcase.Active) ArcHd.Override = null;   // a showcase's arcade outfit picks are for its own MVs only
        if (arcOutfits != null) ArcHd.Override = arcOutfits;
        MvPlayer.LoadClock();   // [LOAD] timing from the pick to the first frame
        Reload();
    }

    public static void ReturnToSelect()
    {
        PendingMv = null; PendingLineup = null;
        Reload();
    }

    static void Reload()
    {
        Time.timeScale = 1f; Time.captureFramerate = 0;
        SceneManager.LoadScene(0, LoadSceneMode.Single);   // bundles are unloaded by MvPlayer.Start once the old scene is gone
    }
}
