// The three game settings that change the MV (mv_deck_rules.md §3, §5), kept in <persistentDataPath>/settings.json:
//  - antiAliasing: GameSettingsDM.GetAntiAliasingMode 0x2586248 (unset = false) -> MSAAUtility.GetMSAALevel 0x295C74C = 2 / 1
//  - screenRatio:  LiveSettingVO.LiveMvScreenRatio "Video Mode Screen Ratio" (dic 260030, unset = false)
//  - graphicsBoost: Graphics Boost Mode (LiveQualitySettingDM.get_RefreshRateFpsMode, unset = false), see GraphicsBoost
// Command-line flags (-msaa N, -mvratio) still win for test runs.
using System.IO;
using UnityEngine;

public static class MvSettings
{
    [System.Serializable] class Data
    {
        public bool antiAliasing; public bool screenRatio; public bool menuMusicMuted; public bool graphicsBoost;
        // ---- custom options (roadmap step 4; not in the game; all off/neutral by default and ignored with -originalui) ----
        public bool lyricsOff;          // 4.3 lyrics overlay (on when a lyrics file exists, unless turned off)
        public string lyricsLangs = ""; // 4.3 comma list of lyric file languages to show ("" = all found, max 2 lines)
        public int renderScale;         // 4.4 0 = unset = 2 (remaster default, SSAA 2); 1 = game resolution; 2..4 = supersampling factor (PostFX.Ssaa); kept for older builds, resMode decides since 12-09
        public int resMode = -1;        // CUSTOM Resolution row (user 12-09): 0 = 1080p (the game's), 1 = native (the window's), 2..4 = supersampling; -1 = never chosen (worked out once at load from renderScale + anti-aliasing, MvSettings.D)
        public int msaaLevel;           // 4.4 0 = game (Smooth 3D setting: 2 or 1); 4 or 8 = custom MSAA
        public int fpsCap;              // 4.4 0 = game (60 in the MV, or Graphics Boost); n = n fps; the old -1 (display rate) is read as Graphics Boost (Migrate)
        public int lastLive;            // CUSTOM (user 12-03): the song the song select last showed, restored at the next start (0 = none)
        public bool anisoGame;          // 4.4 false = anisotropic filtering 16x on every mipmapped texture (default); true = the game's levels
        public System.Collections.Generic.List<PlayCount> playCounts = new System.Collections.Generic.List<PlayCount>();   // 4.6
        public int seekStep;            // arrow-key seek step in seconds (0 = 5)
        public bool showcaseMix;        // showcase outfits: false = each song's original outfits, true = auto mix (random local outfits)
        public bool showcaseMixOwn;     // auto mix also replaces the outfits of songs that have their own (mapping) outfits
        public bool randomTshirts;      // random outfit picks (auto mix, Random Costumes) include the live-event T-shirts (default: left out)
        public bool randomDefault;      // random outfit picks include each member's default outfit (default: left out)
        public bool arcDance = true, arcCam = true;   // remaster: arcade (SIFAC) dance + face / arcade camera, when <exe>/Arcade/<live id> has the data (ArcDance); On unless set
        public int showcaseRinaBoard;   // showcase Rina-chan Board: 0 = on (the game's default view 1), 1 = off (view 2), 2 = random per MV
        public int showcaseStage;       // CUSTOM showcase stage (user 2026-12-02): 0 = own stage (12-04: a SIFAS song its own SIFAS stage, an arcade-only song MvDeckUi.ArcStageOfSong; was the arcade's stage of the 12-01 rule), 1 = Special only (the last own stage), 2 = random per MV (Special, the song's arcade stage or a custom stage); a stage saved on the song's deck is skipped while a showcase runs (ArcStageModel, CustomStage, user 12-03)
        public int showcaseOrig;        // CUSTOM showcase Original outfits (user 2026-12-02): 0 = random per MV (SIFAS or Arcade), 1 = SIFAS, 2 = Arcade (the arcade's outfit of the song; a song without one gets a random mix)
        public int lightLookV2 = -1;    // CUSTOM Glow & colour: 1 = Like the game (DOF / bloom at the game's scale), 3 = Vivid (+ colour grade); 0 / 2 from the old four choices and -1 (never chosen) read as 1 (PostFX.LightLook)
        public string arcOutfits = "";  // arcade outfits per member, "<member id>:<series>,..." (ArcHd.AttachOutfits, OUTFITS.md); "" = SIFAS outfits (default)
        public int hairStiff;          // hair physics stiffness in percent of the game's (0 = 100, the game); 50 = about the arcade's hair sway (SwingSim.HairStiff); -1 = arcade hair physics on members in arcade outfits (SwingSim.ArcHairStep); SIFAS outfits keep the game hair
        public int arcHead;             // CUSTOM head & hair on arcade outfits: 0 = SIFAS head (default), 1 = arcade head (ArcHd headArc; -archdhead wins)
        public int style = -1;          // CUSTOM Style row: 0 SIFAS original, 1 arcade dance + SIFAS look, 2 + arcade hair physics, 3 arcade full, 4 custom; -1 = never chosen (inferred from the parts)
        public int stageLights;         // CUSTOM Stage lights on SIFAS stages (SifArcLights): 0 = never chosen (ArcLightsDefault), 1 = Game, 2 = Arcade
        public bool shadowsOn;          // CUSTOM real member shadows (RealShadows.cs, notes/shadows): false = the game's foot blobs (default)
        public int swingSoft;           // hair & skirt softness: 0 = the game, 2 = Softer (SwingSim.SoftLevels[1], round3/hair_soft.md); the dropped 1 (Soft) / 3 (Softest) are read as 0 / 2 (Migrate)
        public bool arcShading;         // unused since 2026-11-30 (arcade shading always on, ArcShade.On); kept so older settings files read alike
        public int memberLight;         // CUSTOM Member lighting (LiveEffectsSmooth.cs): 0 = Auto (default), 1 = Per shot, 2 = Smooth
        public bool glowOff, dofOff;    // CUSTOM Glow / Depth of field (PostFX.GlowOn / DofOn, user 12-03): true = that blur is skipped; missing = on (the game's look)
        public int glowMode;            // CUSTOM Glow, three choices (user 12-03 eve): 1 Game, 2 Sharp, 3 Off; 0 = never chosen (glowOff then decides: Off, else Game)
        public int glowStrength;        // CUSTOM Bloom strength in percent of the game's (user 12-08, PostFX.GlowK); 0 = never chosen = 100
        public int dofStrength;         // CUSTOM Depth of field strength in percent of the game's blend (user 12-08, PostFX.DofK); 0 = never chosen = 100; dofOff still means Off
        public int shadowQuality;       // CUSTOM Shadow quality (user 12-08, ArcShadow.Quality): 0 Game (the arcade's map and filter), 1 High, 2 Ultra
        public int graphicsPreset = -1; // CUSTOM Graphics quality row (settings review 12-08): 0 Game, 1 Standard, 2 High, 3 Ultra, 4 Custom; -1 = never chosen (inferred from the parts, as style)
        public bool moreOptions;        // CUSTOM settings popup: the less-used rows (Member lighting, Screen ratio, seek step) shown
        // volumes in the game's 10 slider steps (ProductSlider steps 10), stored as steps below full so a missing field = full (as before)
        public int musicVolumeCut, menuVolumeCut, seVolumeCut;
        // CUSTOM stage per song (CustomStage.cs, deck screen Stage button): the MV folder (library win/mvs) whose stage the song
        // plays on; no entry = the song's own stage. Per live, like playCounts.
        public System.Collections.Generic.List<StageChoice> stageFrom = new System.Collections.Generic.List<StageChoice>();
        // CUSTOM arcade stage per arcade-only song (ArcStageModel, deck screen Custom Stage toggle): the arcade stage id (stNNN,
        // <exe>/ArcadeStages) it plays on in place of the borrowed SIFAS stage; no entry = the borrowed stage. Per live.
        public System.Collections.Generic.List<ArcStageChoice> arcStage = new System.Collections.Generic.List<ArcStageChoice>();
        // CUSTOM: the arcade songs whose own stage toggle the user picked over the arcade's stage of the song (MvSettings.OwnStage)
        public System.Collections.Generic.List<int> ownStage = new System.Collections.Generic.List<int>();
    }
    [System.Serializable] public class PlayCount { public int liveId; public int count; public long lastPlayed; }
    [System.Serializable] public class StageChoice { public int liveId; public string mv; }
    [System.Serializable] public class ArcStageChoice { public int liveId; public string stage; }
    static Data data;
    // TEST (-settingsdir <dir>): settings.json in that folder instead of persistentDataPath, for checks on a copy
    static string FilePath { get { var d = CmdArgs.After("-settingsdir"); return Path.Combine(string.IsNullOrEmpty(d) ? Application.persistentDataPath : d, "settings.json"); } }
    // this process's temp file (settings.json.<tag>.tmp): two players saving at once never write or delete each other's
    static readonly string TmpTag = System.Guid.NewGuid().ToString("N").Substring(0, 8);
    static string TmpPath { get { return FilePath + "." + TmpTag + ".tmp"; } }
    // set when settings.json exists but could not be read and could not be kept aside: no save may replace it this session
    static bool saveBlocked;
    static string recoveredFrom;   // the leftover temp file the settings were read from: deleted after the first save

    static Data D
    {
        get
        {
            if (data != null) return data;
            data = Load();
            if (data == null) data = new Data();
            if (data.playCounts == null) data.playCounts = new System.Collections.Generic.List<PlayCount>();   // "playCounts": null in the file
            if (data.lyricsLangs == null) data.lyricsLangs = "";
            if (data.stageFrom == null) data.stageFrom = new System.Collections.Generic.List<StageChoice>();
            if (data.arcStage == null) data.arcStage = new System.Collections.Generic.List<ArcStageChoice>();
            if (data.ownStage == null) data.ownStage = new System.Collections.Generic.List<int>();
            if (Migrate(data)) Save();
            // Resolution never chosen: the picture the old settings gave. Render scale Game with anti-aliasing on drew at the
            // window's height (the game's needAntiAliasing rule, PostFX.Alloc), so it reads as Native; set in memory only, saved
            // with the next change
            // Graphics never chosen on a weak GPU (user 12-13, Steam Deck logs: Standard's Resolution 2x drew 2560x1444 for a
            // 1280x800 screen, 20 fps; 4x 10 fps): the Game preset (drawn at the screen's size up to 1080p) instead of Standard.
            // Only the default: any choice is kept, and 2x-4x stay selectable.
            if (data.resMode < 0 && data.renderScale == 0 && data.msaaLevel == 0 && !data.antiAliasing && WeakGpu())
            {
                data.resMode = Res1080; data.renderScale = 1; data.anisoGame = true;
                Debug.Log("[UI] weak GPU (" + SystemInfo.graphicsDeviceName + ", " + SystemInfo.graphicsMemorySize + " MB): graphics default Game instead of Standard");
            }
            if (data.resMode < 0) { int rs = data.renderScale == 0 ? 2 : data.renderScale; data.resMode = rs >= 2 ? Mathf.Clamp(rs, 2, 4) : data.antiAliasing || data.msaaLevel > 0 ? ResNative : Res1080; }
            return data;
        }
    }

    // settings.json, read so that a failure never ends in the user's settings being replaced by defaults:
    //  - a read that fails (another player is replacing the file, a sharing violation) or gives no settings is retried;
    //  - when it still fails, the file's bytes are kept as settings.json.bad-<time> (logged as an error) before defaults are
    //    used, so the next save cannot lose them; when the file cannot be read or kept at all, saving is off for this session.
    // No settings.json: a save that stopped after writing its temp file (old delete-then-move saves, audit 2026-11-28 #16;
    // or a first save killed before its move) leaves only settings.json.tmp / settings.json.<tag>.tmp: the newest is read.
    static Data Load()
    {
        var path = FilePath;
        string src = path;
        if (!File.Exists(path))
        {
            src = null;
            try
            {
                var dir = Path.GetDirectoryName(path);
                if (Directory.Exists(dir))
                {
                    System.DateTime best = System.DateTime.MinValue;
                    foreach (var f in Directory.GetFiles(dir, "settings.json*.tmp"))
                    { var t = File.GetLastWriteTimeUtc(f); if (src == null || t > best) { src = f; best = t; } }
                }
            }
            catch (System.Exception e) { Debug.LogWarning("[UI] settings: temp files not listed: " + e.Message); }
            if (src == null) return null;   // first run: defaults
            Debug.Log("[UI] settings.json missing, read from " + Path.GetFileName(src));
        }
        byte[] bytes = null; System.Exception last = null;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            if (attempt > 0) System.Threading.Thread.Sleep(100);
            try
            {
                using (var fs = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var ms = new MemoryStream()) { fs.CopyTo(ms); bytes = ms.ToArray(); }
                var d = JsonUtility.FromJson<Data>(System.Text.Encoding.UTF8.GetString(bytes).TrimStart('﻿'));   // as File.ReadAllText: a BOM is not text
                if (d != null)
                {
                    if (attempt > 0) Debug.Log("[UI] settings.json read on attempt " + (attempt + 1));
                    if (src != path) recoveredFrom = src;
                    return d;
                }
                last = new System.FormatException("no settings in the file (" + bytes.Length + " bytes)");
            }
            catch (System.Exception e) { last = e; }
        }
        if (src != path) { Debug.LogWarning("[UI] settings temp file " + Path.GetFileName(src) + " unreadable, defaults used: " + last.Message); return null; }
        if (bytes == null)
        {
            saveBlocked = true;
            Debug.LogError("[UI] settings.json could not be read (" + last.Message + "): defaults used and NOT saved this session, so the file stays as it is");
            return null;
        }
        var bad = path + ".bad-" + System.DateTime.Now.ToString("yyyyMMdd-HHmmss");
        try { File.WriteAllBytes(bad, bytes); }
        catch (System.Exception e)
        {
            saveBlocked = true;
            Debug.LogError("[UI] settings.json is not valid (" + last.Message + ") and could not be kept aside (" + e.Message + "): defaults used and NOT saved this session");
            return null;
        }
        Debug.LogError("[UI] settings.json is not valid (" + last.Message + "): kept as " + Path.GetFileName(bad) + ", defaults used");
        return null;
    }

    // Stored values of choices that were dropped (settings popup review 2026-11-28), mapped once at load and written back:
    //  - swingSoft 1 (Soft) -> 0 (Game), 3 (Softest) -> 2 (Softer); the Softer strength is unchanged
    //  - fpsCap -1 (the former "Display rate" value, no choice since) -> Graphics Boost (the display's refresh rate, vSync)
    static bool Migrate(Data d)
    {
        var log = new System.Collections.Generic.List<string>();
        if (d.swingSoft != 0 && d.swingSoft != 2) { int to = d.swingSoft >= 2 ? 2 : 0; log.Add("swingSoft " + d.swingSoft + " -> " + to); d.swingSoft = to; }
        if (d.fpsCap < 0) { log.Add("fpsCap " + d.fpsCap + " -> 0 + graphicsBoost"); d.fpsCap = 0; d.graphicsBoost = true; }
        if (log.Count == 0) return false;
        Debug.Log("[UI] settings.json migrated: " + string.Join(", ", log.ToArray()));
        return true;
    }

    public static bool AntiAliasing { get { return D.antiAliasing; } set { D.antiAliasing = value; Save(); } }
    public static bool ScreenRatio { get { return D.screenRatio; } set { D.screenRatio = value; Save(); } }
    // Graphics Boost Mode ("RefreshRateFpsMode", unset = false, LiveQualitySettingDM.get_RefreshRateFpsMode 0x26573D4):
    // FpsUtility.set_FPS 0x295BE3C(0) = targetFrameRate (int)(refreshRate + 0.5), vSyncCount 1, in the live and the menus.
    public static bool GraphicsBoost { get { return D.graphicsBoost; } set { D.graphicsBoost = value; Save(); ApplyMenuFps(); } }
    // Menus: TitleScene.Apply 0x21366F4 / CommonSettingsView toggle 0x2259CC0: Boost ? set_FPS(0) : set_FPS(30).
    // CUSTOM (FpsCap, 0 with -originalui): the chosen 120 / 144 in the menus too, not the game's 30. A cap
    // at or above the display's refresh rate runs as the refresh rate with vSync (as Graphics Boost), which paces evenly.
    public static void ApplyMenuFps()
    {
        int cap = FpsCap;
        if (cap == 0) { SetFps(GraphicsBoost ? 0 : 30); return; }
        int hz = (int)((float)Screen.currentResolution.refreshRateRatio.value + 0.5f);
        SetFps(hz > 0 && cap >= hz ? 0 : Mathf.Max(30, cap));
        Debug.Log("[UI] menu fps: target " + Application.targetFrameRate + ", vSync " + QualitySettings.vSyncCount + " (cap " + cap + ", display " + hz + " Hz)");
    }
    // FpsUtility.set_FPS 0x295BE3C.
    public static void SetFps(int v)
    {
        // a display that reports no refresh rate (0) would give targetFrameRate 0 (audit 2026-11-28 #28): 60 then
        if (v < 1) { int hz = (int)((float)Screen.currentResolution.refreshRateRatio.value + 0.5f); Application.targetFrameRate = hz >= 30 ? hz : 60; QualitySettings.vSyncCount = 1; }
        else { Application.targetFrameRate = v; QualitySettings.vSyncCount = 0; }
    }

    // Custom (not in the game): mute for the menu music (song-select previews). -originalui hides the custom extras.
    public static bool MenuMusicMuted { get { return D.menuMusicMuted; } set { D.menuMusicMuted = value; Save(); } }
    // CUSTOM one "Song previews" control (settings popup slider and the song select's Music button, review 2026-11-28 change 6):
    // 0 = off (muted, the last volume kept for the Music button's "on"); 1-10 = that volume, unmuted. Both stored fields stay.
    public static bool MenuMusicOff { get { return D.menuMusicMuted || MenuVolumeStep == 0; } }
    public static int MenuPreviewStep
    {
        get { return MenuMusicOff ? 0 : MenuVolumeStep; }
        set { if (value <= 0) D.menuMusicMuted = true; else { D.menuMusicMuted = false; D.menuVolumeCut = 10 - Mathf.Clamp(value, 1, 10); } Save(); }
    }
    // the Music button: off -> on at the last volume (full if it was 0); on -> off
    public static void ToggleMenuMusic() { MenuPreviewStep = MenuMusicOff ? (MenuVolumeStep > 0 ? MenuVolumeStep : 10) : 0; }
    // the exact argument (a path or another flag containing "-originalui" does not count); read once, it is polled per frame
    static int originalUi = -1;
    public static bool OriginalUi
    {
        get
        {
            if (originalUi < 0) originalUi = System.Array.Exists(CmdArgs.All, a => string.Equals(a, "-originalui", System.StringComparison.OrdinalIgnoreCase)) ? 1 : 0;
            return originalUi == 1;
        }
    }

    // ---- custom options (step 4) ----
    public static bool Lyrics { get { return !OriginalUi && !D.lyricsOff; } set { D.lyricsOff = !value; Save(); } }
    public static string LyricsLangs { get { return D.lyricsLangs ?? ""; } set { D.lyricsLangs = value ?? ""; Save(); } }
    // CUSTOM Resolution (settings popup Picture > Graphics quality > Custom, user 12-09 "render scale is confusing"): 0 = 1080p as
    // the game draws it (whatever the anti-aliasing), 1 = the window's own resolution, 2..4 = supersampling (PostFX.Ssaa).
    // renderScale is written too (1 for 1080p / native), so an older build reads the nearest it knows. -originalui: the game's
    // (1080p, raised to the window height by Smooth 3D, PostFX.Alloc).
    public const int Res1080 = 0, ResNative = 1;
    // A GPU too weak for Standard's 2x supersampling (only picks the first-run default above): the Steam Deck (AMD Custom GPU
    // 0405 / 0932, Mesa vangogh), integrated Intel graphics (UHD / Iris / HD; Arc cards are named "Arc(TM) A/B..." and are not
    // matched), AMD APU graphics ("Radeon(TM) Graphics", Vega, Radeon 6x0M-8x0M), or under 3.5 GB of graphics memory.
    static bool WeakGpu()
    {
        string n = (SystemInfo.graphicsDeviceName ?? "").ToLowerInvariant();
        if (n.Contains("custom gpu 0405") || n.Contains("custom gpu 0932") || n.Contains("vangogh")) return true;
        if (n.Contains("intel") && (n.Contains("uhd") || n.Contains("iris") || n.Contains("hd graphics") || n.Contains("intel(r) graphics"))) return true;
        if (n.Contains("radeon(tm) graphics") || n.Contains("radeon graphics") || n.Contains("vega") || System.Text.RegularExpressions.Regex.IsMatch(n, @"radeon\(tm\) [6-8][0-9]0m|radeon [6-8][0-9]0m")) return true;
        int mb = SystemInfo.graphicsMemorySize;
        return mb > 0 && mb < 3500;
    }
    public static int Resolution { get { return OriginalUi ? Res1080 : Mathf.Clamp(D.resMode, Res1080, 4); } set { D.resMode = Mathf.Clamp(value, Res1080, 4); D.renderScale = value >= 2 ? D.resMode : 1; Save(); } }
    public static int MsaaLevel { get { return OriginalUi ? 0 : D.msaaLevel; } set { D.msaaLevel = value; Save(); } }
    public static int FpsCap { get { return OriginalUi ? 0 : D.fpsCap; } set { D.fpsCap = value; Save(); ApplyMenuFps(); } }
    public static bool AnisoMax { get { return !OriginalUi && !D.anisoGame; } set { D.anisoGame = !value; Save(); } }
    // the arrow-key seek also works with -originalui (a player tool, invisible until used), so its step is not gated
    public static int LastLive { get { return OriginalUi ? 0 : D.lastLive; } set { if (OriginalUi || D.lastLive == value) return; D.lastLive = value; Save(); } }
    public static int SeekStep { get { return D.seekStep > 0 ? D.seekStep : 5; } set { D.seekStep = value; Save(); } }
    public static bool ShowcaseMix { get { return D.showcaseMix; } set { D.showcaseMix = value; Save(); } }
    public static bool ShowcaseMixOwn { get { return D.showcaseMixOwn; } set { D.showcaseMixOwn = value; Save(); } }
    public static bool RandomTshirts { get { return D.randomTshirts; } set { D.randomTshirts = value; Save(); } }
    public static bool RandomDefault { get { return D.randomDefault; } set { D.randomDefault = value; Save(); } }
    public static bool ArcadeDance { get { return !OriginalUi && D.arcDance; } set { D.arcDance = value; Save(); } }
    public static bool ArcadeCamera { get { return !OriginalUi && D.arcCam; } set { D.arcCam = value; Save(); } }
    // CUSTOM arcade outfits ("" with -originalui: nothing changes)
    public static string ArcadeOutfits { get { return OriginalUi || D.arcOutfits == null ? "" : D.arcOutfits; } set { D.arcOutfits = value ?? ""; Save(); } }
    public static int ShowcaseRinaBoard { get { return Mathf.Clamp(D.showcaseRinaBoard, 0, 2); } set { D.showcaseRinaBoard = value; Save(); } }
    public static int ShowcaseStage { get { return Mathf.Clamp(D.showcaseStage, 0, 2); } set { D.showcaseStage = value; Save(); } }
    public static int ShowcaseOrig { get { return Mathf.Clamp(D.showcaseOrig, 0, 2); } set { D.showcaseOrig = value; Save(); } }
    // -1 = arcade dynamics; anything else is the game's (an old saved 75 / 50 % step, dropped 2026-11-21, reads as Game)
    public static int HairStiffPercent { get { return !OriginalUi && D.hairStiff == -1 ? -1 : 100; } set { D.hairStiff = value == -1 ? -1 : 0; Save(); } }
    public static float HairStiffness { get { return HairStiffPercent > 0 ? HairStiffPercent / 100f : 1f; } }
    public static bool HairArcade { get { return HairStiffPercent == -1; } }
    // CUSTOM head & hair on arcade outfits (ArcHd): the arcade head instead of the SIFAS head; -archdhead on the command line wins
    public static bool ArcadeHead { get { return !OriginalUi && D.arcHead == 1; } set { D.arcHead = value ? 1 : 0; Save(); } }
    // CUSTOM Style presets (settings popup Look): each preset only writes the part settings above, see StylePresets.
    // A stored Custom stays Custom; otherwise (never chosen, or a preset) the style is whichever preset the parts match, or Custom.
    // Softness (review 2026-11-28 change 2) is a part too: every preset sets it to the game's, so a softer value means Custom
    // (its row stays under Custom, user design 2026-11-26) instead of staying on unseen under a preset.
    public const int StyleCustom = 4;
    // per preset: arcade dance, arcade camera, arcade head, arcade hair physics, softer hair & skirts
    static readonly bool[,] StylePresets = { { false, false, false, false, false }, { true, true, false, false, false }, { true, true, false, true, false }, { true, true, true, true, false } };
    public static int Style
    {
        get
        {
            if (D.style == StyleCustom) return StyleCustom;
            for (int i = 0; i < StyleCustom; i++)
                if (StylePresets[i, 0] == D.arcDance && StylePresets[i, 1] == D.arcCam && StylePresets[i, 2] == (D.arcHead == 1) && StylePresets[i, 3] == (D.hairStiff == -1) && StylePresets[i, 4] == (D.swingSoft != 0)) return i;
            return StyleCustom;
        }
        set
        {
            if (value >= 0 && value < StyleCustom)
            {
                D.arcDance = StylePresets[value, 0]; D.arcCam = StylePresets[value, 1];
                D.arcHead = StylePresets[value, 2] ? 1 : 0; D.hairStiff = StylePresets[value, 3] ? -1 : 0;
                D.swingSoft = StylePresets[value, 4] ? 2 : 0;
            }
            D.style = value; Save();
        }
    }
    // CUSTOM hair & skirt softness: 0 = Game, 1 = Softer (SwingSim.SoftLevels; 0 with -originalui). Stored as 0 / 2, the old
    // level numbers, so a settings.json written here reads the same in earlier builds.
    public static int SwingSoftLevel { get { return OriginalUi || D.swingSoft < 2 ? 0 : 1; } set { D.swingSoft = value >= 1 ? 2 : 0; Save(); } }
    // CUSTOM real member shadows (Look > Shadows, RealShadows.cs; off with -originalui)
    // CUSTOM Stage lights (Look tab, SifArcLights): the SIFAS stage's beams and lamps drawn as the arcade draws its lights, with
    // the arcade's light bloom; -originalui plays the game's look
    public const bool ArcLightsDefault = false;
    public static bool ArcLights { get { return !OriginalUi && (D.stageLights == 0 ? ArcLightsDefault : D.stageLights == 2); } set { D.stageLights = value ? 2 : 1; Save(); } }
    public static bool Shadows { get { return !OriginalUi && D.shadowsOn; } set { D.shadowsOn = value; Save(); } }
    // CUSTOM Glow and Depth of field (Look tab, PostFX.GlowOn / DofOn, notes/arcade_coverage/blur_setting): off skips the bloom /
    // diffusion glow, or the background blur; on (the default, and always with -originalui) is the game's look. Both apply at once.
    // Glow has three choices since 12-03 eve (notes/arcade_coverage/sifas_glow): Game, Sharp (the SIFAS bloom one pyramid level
    // narrower: its haze reaches half as far, intensity and threshold stay the game's) and Off. Older files: glowOff true = Off.
    public const int GlowGame = 0, GlowSharp = 1, GlowOffMode = 2;
    public static int GlowMode
    {
        get { if (OriginalUi) return GlowGame; int m = D.glowMode; return m >= 1 && m <= 3 ? m - 1 : D.glowOff ? GlowOffMode : GlowGame; }
        set { int v = Mathf.Clamp(value, GlowGame, GlowOffMode); D.glowMode = v + 1; D.glowOff = v == GlowOffMode; Save(); }
    }
    public static bool Glow { get { return GlowMode != GlowOffMode; } }
    // CUSTOM Bloom strength (Look tab, user 12-08 "maybe a setting to increase or decrease it"): the light every bloom adds (the
    // SIFAS bloom, Game or Sharp; the arcade stage's bloom and diffusion; Stage lights > Arcade's light bloom) x percent / 100.
    // 100 (the default, never chosen, and always with -originalui) is the game's. A value set by hand is kept within 1..300.
    public static readonly int[] GlowStrengths = { 25, 50, 75, 100, 125, 150 };
    public static int GlowStrength
    {
        get { return OriginalUi || D.glowStrength <= 0 ? 100 : Mathf.Clamp(D.glowStrength, 1, 300); }
        set { D.glowStrength = Mathf.Clamp(value, 1, 300); Save(); }
    }
    // CUSTOM Shadow quality (Look tab, user 12-08 "shadows seem pixelated", ArcShadow.Quality): the member shadow map (arcade
    // stages, and SIFAS stages with Shadows Real) fitted to the view and filtered smoothly. Game (default, always with
    // -originalui) is the arcade's own map and filter. Applies at once.
    public const int ShadowQGame = 0, ShadowQHigh = 1, ShadowQUltra = 2;
    public static int ShadowQuality { get { return OriginalUi ? ShadowQGame : Mathf.Clamp(D.shadowQuality, ShadowQGame, ShadowQUltra); } set { D.shadowQuality = Mathf.Clamp(value, ShadowQGame, ShadowQUltra); Save(); } }
    // CUSTOM Graphics quality (settings popup Picture tab, settings review 12-08, notes/overnight/agents_1208/settings_review.md):
    // one row of presets over Render scale, Anti-aliasing, Anisotropic filtering and Shadow quality, which only writes those
    // parts, as Style does. A stored Custom stays Custom; otherwise the preset the parts match, else Custom (so any saved mix,
    // e.g. gate_settings' Game scale + Smooth 3D, reads as Custom and nothing is rewritten). Standard = the remaster defaults.
    // Ultra has no MSAA: on top of 4x supersampling it adds GPU cost without a visible change.
    public const int GraphicsCustom = 4;
    // per preset: resolution (Res1080 / ResNative / 2..4), anti-aliasing (game switch), MSAA level, the game's anisotropic levels, shadow quality
    static readonly int[,] GraphicsPresets = { { Res1080, 0, 0, 1, ShadowQGame }, { 2, 0, 0, 0, ShadowQGame }, { 3, 0, 0, 0, ShadowQHigh }, { 4, 0, 0, 0, ShadowQUltra } };
    public static int GraphicsPreset
    {
        get
        {
            if (D.graphicsPreset == GraphicsCustom) return GraphicsCustom;
            for (int i = 0; i < GraphicsCustom; i++)
                if (GraphicsPresets[i, 0] == D.resMode && (GraphicsPresets[i, 1] == 1) == D.antiAliasing && GraphicsPresets[i, 2] == D.msaaLevel
                    && (GraphicsPresets[i, 3] == 1) == D.anisoGame && GraphicsPresets[i, 4] == D.shadowQuality) return i;
            return GraphicsCustom;
        }
        set
        {
            if (value >= 0 && value < GraphicsCustom)
            {
                D.resMode = GraphicsPresets[value, 0]; D.renderScale = D.resMode >= 2 ? D.resMode : 1; D.antiAliasing = GraphicsPresets[value, 1] == 1; D.msaaLevel = GraphicsPresets[value, 2];
                D.anisoGame = GraphicsPresets[value, 3] == 1; D.shadowQuality = GraphicsPresets[value, 4];
            }
            D.graphicsPreset = value; Save();
        }
    }
    // CUSTOM settings popup: the less-used rows on screen (a popup layout choice, kept between sessions)
    public static bool MoreOptions { get { return D.moreOptions; } set { D.moreOptions = value; Save(); } }
    public static bool DepthOfField { get { return OriginalUi || !D.dofOff; } set { D.dofOff = !value; Save(); } }
    // CUSTOM Depth of field strength (Look tab, one row with Off, user 12-08): how far a blurred pixel goes towards the blurred
    // image, percent of the game's (100: never chosen, and always with -originalui). A value set by hand is kept within 1..100.
    public static readonly int[] DofStrengths = { 25, 50, 75, 100 };
    public static int DofStrength
    {
        get { return OriginalUi || D.dofStrength <= 0 ? 100 : Mathf.Clamp(D.dofStrength, 1, 100); }
        set { D.dofStrength = Mathf.Clamp(value, 1, 100); Save(); }
    }
    // CUSTOM Member lighting (Look tab, LiveEffectsSmooth.cs, notes/arcade_coverage/smooth_light): 0 Auto = per shot in the SIFAS
    // camera, smooth in Free / Follow / Fixed and the arcade camera; 1 Per shot = the game's keys everywhere; 2 Smooth everywhere.
    // -originalui plays the game's (Per shot). TEST: -memberlight auto|pershot|smooth wins over the stored value.
    public const int MemberLightAuto = 0, MemberLightPerShot = 1, MemberLightSmooth = 2;
    static int memberLightArg = -2;
    public static int MemberLight
    {
        get
        {
            if (memberLightArg == -2)
            {
                var a = CmdArgs.Value("-memberlight");
                memberLightArg = a == "auto" ? MemberLightAuto : a == "pershot" ? MemberLightPerShot : a == "smooth" ? MemberLightSmooth : -1;
            }
            if (memberLightArg >= 0) return memberLightArg;
            return OriginalUi ? MemberLightPerShot : D.memberLight >= 0 && D.memberLight <= 2 ? D.memberLight : MemberLightAuto;
        }
        set { D.memberLight = value; Save(); }
    }
    // Glow & colour (2026-11-28, two choices): 1 = Like the game, 3 = Vivid. The stored numbers stay those of the four-choice
    // setting, so older builds read them alike; the dropped 0 (Old look) and 2 (More glow) read as 1.
    public static int LightLook { get { return OriginalUi ? 0 : D.lightLookV2 >= 3 ? 3 : 1; } set { D.lightLookV2 = value >= 3 ? 3 : 1; Save(); } }
    // CUSTOM volumes (settings popup Playback tab), 0-10 steps; -originalui plays everything at full volume as before
    public static int MusicVolumeStep { get { return 10 - Mathf.Clamp(D.musicVolumeCut, 0, 10); } set { D.musicVolumeCut = 10 - Mathf.Clamp(value, 0, 10); Save(); } }
    public static int MenuVolumeStep { get { return 10 - Mathf.Clamp(D.menuVolumeCut, 0, 10); } set { D.menuVolumeCut = 10 - Mathf.Clamp(value, 0, 10); Save(); } }
    public static int SeVolumeStep { get { return 10 - Mathf.Clamp(D.seVolumeCut, 0, 10); } set { D.seVolumeCut = 10 - Mathf.Clamp(value, 0, 10); Save(); } }
    public static float MusicVolume { get { return OriginalUi ? 1f : MusicVolumeStep / 10f; } }   // the MV's song
    public static float MenuVolume { get { return OriginalUi ? 1f : MenuVolumeStep / 10f; } }     // song-select chorus previews
    public static float SeVolume { get { return OriginalUi ? 1f : SeVolumeStep / 10f; } }         // UI tap sound
    public static int PlayCountOf(int liveId) { var p = D.playCounts.Find(x => x.liveId == liveId); return p != null ? p.count : 0; }
    public static void AddPlay(int liveId)
    {
        var p = D.playCounts.Find(x => x.liveId == liveId);
        if (p == null) { p = new PlayCount { liveId = liveId }; D.playCounts.Add(p); }
        p.count++; p.lastPlayed = System.DateTime.UtcNow.Ticks; Save();
    }

    // CUSTOM stage of a song: the MV folder name whose stage it plays on, null = its own stage (always with -originalui)
    public static string StageFrom(int liveId)
    {
        if (OriginalUi) return null;
        var s = D.stageFrom.Find(x => x != null && x.liveId == liveId);
        return s != null && !string.IsNullOrEmpty(s.mv) ? s.mv : null;
    }
    public static void SetStageFrom(int liveId, string mv)
    {
        D.stageFrom.RemoveAll(x => x == null || x.liveId == liveId);
        if (!string.IsNullOrEmpty(mv)) D.stageFrom.Add(new StageChoice { liveId = liveId, mv = mv });
        Save();
    }

    // CUSTOM arcade stage of an arcade-only song: the arcade stage id (stNNN), null = its borrowed stage (always with -originalui)
    public static string ArcStage(int liveId)
    {
        if (OriginalUi) return null;
        var s = D.arcStage.Find(x => x != null && x.liveId == liveId);
        // a saved stage that is not an arcade stage (UiDeckPopups.ArcStageExcluded, e.g. st091) counts as none: the song's default
        return s != null && !string.IsNullOrEmpty(s.stage) && !UiDeckPopups.ArcStageExcluded.Contains(s.stage) ? s.stage : null;
    }
    public static void SetArcStage(int liveId, string stage)
    {
        D.arcStage.RemoveAll(x => x == null || x.liveId == liveId);
        if (!string.IsNullOrEmpty(stage)) D.arcStage.Add(new ArcStageChoice { liveId = liveId, stage = stage });
        Save();
    }

    // CUSTOM: an arcade-only song whose deck opens on an arcade stage (MvDeckUi.ArcDefault: its arcade stage, else a random one)
    // when nothing is saved:
    // true once the user picked one of the song's own stage toggles instead, so that choice stays (always false with -originalui)
    public static bool OwnStage(int liveId) { return !OriginalUi && D.ownStage.Contains(liveId); }
    public static void SetOwnStage(int liveId, bool on)
    {
        if (on == D.ownStage.Contains(liveId)) return;
        D.ownStage.RemoveAll(x => x == liveId);
        if (on) D.ownStage.Add(liveId);
        Save();
    }

    static void Save()
    {
        var json = JsonUtility.ToJson(D);   // D first: it may load (and block saving)
        if (saveBlocked) { Debug.LogWarning("[UI] settings not saved: settings.json could not be read this session (see the error above)"); return; }
        // written to this process's temp file first, so a crash mid-write cannot leave a truncated settings.json (all
        // settings lost), then swapped in one step
        var tmp = TmpPath;
        try
        {
            var dir = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(tmp, json);
            if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null);   // one step: settings.json is never missing
            else File.Move(tmp, FilePath);
            if (recoveredFrom != null) { var r = recoveredFrom; recoveredFrom = null; try { File.Delete(r); } catch (System.Exception e) { Debug.LogWarning("[UI] settings: " + Path.GetFileName(r) + " not removed: " + e.Message); } }
        }
        catch (System.Exception e) { Debug.LogWarning("[UI] settings not saved: " + e.Message); try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
    }
}
