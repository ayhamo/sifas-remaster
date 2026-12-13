// CUSTOM (not in the game; -originalui hides it): the player's own settings, shown in the game's own Live Settings popup
// (Resources ui/prefabs/scenes/home/homepopuplivesetting = library/ui/export/HomePopupLiveSetting.json) inside its
// BasicPopupFrame (PopupDefine M 952x722). Opened from the song select's Settings button, the deck's Options button (the
// game's OperationsOptionButton opens HomePopupLiveSetting too, OpenLiveSetting(2) 0x25D1BE4) and the Showcase button.
// Only the game's parts are used, each with the game's behaviour:
//   - tabs: the popup's ProductToggleGroup of 4 tab buttons (ToggleTriggerGameObject ImageOn / ImageOff), 3 used and relabelled
//     Picture / Playback (the sound rows too) / Outfits (settings review 12-08; was Look / Quality / Playback / Showcase); every tab is a copy of the game's Operation cell (ScrollView + VerticalLayoutGroup)
//   - choice rows: copies of the Operation cell's Live Mode / 3D Quality rows: category band, description box (the chosen
//     choice's text), ProductToggleGroup radio grid of 360x48 cells, 2 per line (GridLayoutGroup spacing 32 x 24)
//   - ON/OFF rows: copies of its Play Video Live Show row (ProductToggleSwitch: knob (44,0) on / (-44,0) off, 0.1 s linear)
//   - volume rows: copies of the Volume cell's BGM row (ProductResettableButtonSlider: ProductSlider steps 10, - / + buttons,
//     the number 0-100, reset button)
// Every value is MvSettings (settings.json), saved at once. The GrayMask nodes (the game greys choices a device can't use)
// are turned off: every choice here is available.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public static class UiSettingsPopup
{
    public static UiPopup Current;
    // three tabs since the settings review 12-08 (notes/overnight/agents_1208/settings_review.md): Picture (the former Look and
    // Quality), Playback (with the sound rows), Outfits (the random-pick switches; the showcase rows only in the Showcase
    // button's popup). The prefab's fourth tab button is hidden.
    public const int TabLook = 0, TabPlayback = 1, TabShowcase = 2;
    static readonly string[] TabNames = { "Picture", "Playback", "Outfits" };
    static readonly string[] TabButtons = { "DisplayButton", "VolumeButton", "OperationButton", "AutoButton" };
    static bool showcasePopup;   // the popup was opened by the Showcase button (Start): the showcase rows are shown

    enum Kind { Choice, Switch, Volume }
    class Opt
    {
        public Kind kind; public string label, title; public string[] names, descs;   // descs: one per choice, or one for the row, or null (no box)
        public Func<int> get; public Action<int> set; public Func<string> raw; public Action refresh;
        public Func<bool> show; public GameObject go;   // show: the row is on screen only while true (the Style row's Custom parts); null = always
    }

    static readonly string[] LangPresets = { "", "ja", "romaji", "en", "ja,en" };
    static readonly string[] LangNames = { "All found", "Japanese", "Romaji", "English", "Japanese + English" };
    static readonly int[] Msaa = { 0, 0, 4, 8 }, Fps = { 0, 0, 120, 144 };
    static readonly int[] SeekSteps = { 1, 3, 5, 10, 15, 30 };
    static readonly int[] HairStiffs = { 100, -1 };   // -1: arcade hair dynamics (the softer 75 / 50 % steps were dropped, user 2026-11-21)
    const string GraphicsNote = "Graphics changes apply to the next MV. Choices marked (game) are the game's own settings.";

    static List<Opt>[] Tabs()
    {
        // Playback, with the sound rows (the former Playback and Volume tabs)
        var playback = new List<Opt>
        {
            // one row for the lyrics switch and its languages (review change 7): Off, or which files to show. The L key in the MV
            // still turns the lyrics off and back on with the last languages (it flips MvSettings.Lyrics only).
            new Opt { kind = Kind.Choice, label = "Lyrics", names = new[] { "Off" }.Concat(LangNames).ToArray(),
                descs = new[] { "No lyrics in the MV (the L key in the MV turns them on again).", "Lyrics from every lyrics file found (up to 2 lines at a time).",
                    "Japanese lyrics.", "Romaji lyrics.", "English lyrics.", "Japanese and English lyrics, one line each." },
                get = () => { if (!MvSettings.Lyrics) return 0; int k = Array.IndexOf(LangPresets, MvSettings.LyricsLangs.Replace(" ", "")); return k < 0 ? -1 : k + 1; },
                set = i => { if (i == 0) { MvSettings.Lyrics = false; return; } MvSettings.LyricsLangs = LangPresets[i - 1]; MvSettings.Lyrics = true; }, raw = () => MvSettings.LyricsLangs },
            Volume("MV song", () => MvSettings.MusicVolumeStep, v => MvSettings.MusicVolumeStep = v),
            // the two former "Menu music" rows in one (review change 6): 0 = off, the same value as the song select's Music button
            Volume("Song previews", () => MvSettings.MenuPreviewStep, v =>
            {
                MvSettings.MenuPreviewStep = v;
                var s = UnityEngine.Object.FindFirstObjectByType<SongSelectUi>(); if (s != null) s.ApplyMenuVolume();
                var m = UnityEngine.Object.FindFirstObjectByType<UiMuteButton>(); if (m != null) m.SendMessage("Refresh", SendMessageOptions.DontRequireReceiver);   // the Music button's label
            }),
            Volume("Tap sounds", () => MvSettings.SeVolumeStep, v => MvSettings.SeVolumeStep = v),
            // less-used rows, under More options (settings review 12-08); Screen ratio moved to Picture under Resolution (user 12-09)
            Shown(new Opt { kind = Kind.Choice, label = "Arrow-key seek step", names = SeekSteps.Select(s => s + " s").ToArray(),
                descs = new[] { "The Left / Right arrow keys jump back or forward by this much in the MV." },
                get = () => Array.IndexOf(SeekSteps, MvSettings.SeekStep), set = i => MvSettings.SeekStep = SeekSteps[i], raw = () => MvSettings.SeekStep + " s" }, more),
            MoreSwitch(),
        };
        // Picture: Style with its Custom parts, Graphics quality with its Custom parts, then the look rows
        var look = StyleRows();
        Func<bool> gCustom = () => MvSettings.GraphicsPreset == MvSettings.GraphicsCustom;
        look.Add(new Opt { kind = Kind.Choice, label = "Graphics quality", names = GraphicsNames, descs = GraphicsDescs,
            get = () => MvSettings.GraphicsPreset, set = i => { MvSettings.GraphicsPreset = i; RefreshRows(); } });
        var quality = new List<Opt>
        {
            // CUSTOM Resolution (user 12-09 "render scale is confusing"; was Render scale Game / 2x / 3x / 4x): each choice names the
            // size the MV is drawn at for the window the popup opens in, and 1080p no longer turns native with anti-aliasing
            ResolutionRow(),
            // the game's Smooth 3D Mode and Graphics Boost Mode are choices of these two rows (the same settings.json fields as the
            // deck's game options popup under -originalui, so both stay in sync)
            new Opt { kind = Kind.Choice, label = "Anti-aliasing", names = new[] { "Off", "Smooth 3D (game)", "MSAA 4x", "MSAA 8x" },
                // MSAA warning (user 12-10: no cap, the user decides; measured 2560x1440, 9 arcade outfits: 4x + MSAA 8x took 14 GB
                // of graphics memory and ran at 64 fps on an RTX 5070 Ti)
                descs = new[] { GraphicsNote, GraphicsNote,
                    "Smooth edges by 4 samples per pixel. With Resolution 2x-4x it multiplies their cost: much more graphics memory and power. " + GraphicsNote,
                    "Smooth edges by 8 samples per pixel. With Resolution 2x-4x it multiplies their cost: at 4x it can need over 14 GB of graphics memory and lose frames even on strong cards. " + GraphicsNote },
                get = () => MvSettings.MsaaLevel > 0 ? Array.IndexOf(Msaa, MvSettings.MsaaLevel) : MvSettings.AntiAliasing ? 1 : 0,
                set = i => { MvSettings.AntiAliasing = i > 0; MvSettings.MsaaLevel = Msaa[i]; }, raw = () => MvSettings.MsaaLevel + "x" },
            new Opt { kind = Kind.Choice, label = "Anisotropic filtering", names = new[] { "16x (max)", "Game" },
                descs = new[] { "Sharper textures at an angle (floors, walls).", "The game's own filtering levels." },
                get = () => MvSettings.AnisoMax ? 0 : 1, set = i => MvSettings.AnisoMax = i == 0 },
            // CUSTOM Shadow quality (user 12-08 "shadows seem pixelated", ArcShadow.Quality): the member shadow on the outfits and
            // the arcade floors; applies at once
            new Opt { kind = Kind.Choice, label = "Shadow quality", names = new[] { "Game", "High", "Ultra" },
                descs = new[] {
                    "The members' shadows on outfits and arcade floors as the arcade draws them: in close-ups their edges show small steps. On SIFAS stages this only matters with Shadows: Real.",
                    "Smooth shadow edges: the shadow is sharpened to what the camera shows and its edge is filtered, so close-ups show no steps.",
                    "As High, with a wider, softer edge." },
                get = () => MvSettings.ShadowQuality, set = i => MvSettings.ShadowQuality = i },
        };
        // Screen ratio (user 12-09: it is about the picture, not playback; was under Playback > More options): the game's Video
        // Mode Screen Ratio (dic 260030, MvUi.Begin CameraAspectCorrector Standard), relabelled to say what it does; shown under
        // Resolution (or under Graphics quality when the quality rows are hidden); -originalui keeps the game's popup
        var ratio = Switch("Screen ratio", "Keep 16:9: black bars on wider or taller windows", () => MvSettings.ScreenRatio, v => MvSettings.ScreenRatio = v);
        foreach (var o in quality) { look.Add(Shown(o, gCustom)); if (o.label == "Resolution") look.Add(ratio); }
        // review 2026-11-28 change 3, shorter texts 12-08: what each choice does to the MV, the menus and the hair (MvPlayer.Start's
        // fps block, MvSettings.ApplyMenuFps). Stored as before: Display rate = graphicsBoost, 120 / 144 = fpsCap; the old
        // fpsCap -1 ("Display rate" before Graphics Boost had a choice) is read as Graphics Boost (MvSettings.Migrate).
        var fps = new Opt { kind = Kind.Choice, label = "Frame rate", names = new[] { "60 (game)", "Display rate", "120", "144" },
            descs = new[] {
                "Default. MVs at 60 fps, menus at 30 fps, as in the game. Applies to the next MV.",
                "The game's Graphics Boost: MVs and menus at your display's refresh rate. Hair and skirts step once per frame.",
                "Up to 120 fps (never above your display's rate). Hair and skirts keep the game's 60 steps a second, smoothed in between.",
                "Up to 144 fps (never above your display's rate). Hair and skirts keep the game's 60 steps a second, smoothed in between." },
            get = () => MvSettings.FpsCap != 0 ? Array.IndexOf(Fps, MvSettings.FpsCap) : MvSettings.GraphicsBoost ? 1 : 0,
            set = i => { MvSettings.FpsCap = Fps[i]; MvSettings.GraphicsBoost = i == 1; }, raw = () => MvSettings.FpsCap.ToString() };
        // the Glow & colour row, moved from the former Graphics tab to Look; named Colour since 12-04 (Bloom has its own row now,
        // and the user finds "glow" an unknown word)
        look.Add(
            new Opt { kind = Kind.Choice, label = "Colour", names = new[] { "Like the game", "Vivid" },
                // CUSTOM (user 2026-11-28, notes/settings_compare/GLOW_REVIEW.md): two choices instead of Old look / Like the game /
                // More glow / More glow + colour. Old look equalled Like the game at Render scale Game and shrank blur and glow with
                // supersampling; More glow washed out bright stages. Vivid measured closest to the game's own recording.
                // Each text says what you see change (user 2026-11-21).
                descs = new[] {
                    "Default. Colours, bloom and the blurred background as the game draws them, whatever Resolution you use.",
                    "Like the game, plus stronger colours and deeper shadows: costumes and lights look more vivid, dark parts of the stage get darker. Closest to recordings of the game." },
                get = () => MvSettings.LightLook >= 3 ? 1 : 0, set = i => MvSettings.LightLook = i == 1 ? 3 : 1 });
        // CUSTOM Glow and Depth of field (user 12-03 "sometimes blur in general is not likeable", PostFX.GlowOn / DofOn,
        // notes/arcade_coverage/blur_setting): apply at once, also mid-song
        look.Add(
            // Better bloom = Sharp in code (user 12-03 eve, notes/arcade_coverage/sifas_glow): "bloom, just good, not blurry";
            // row named Bloom, option Better bloom (user 12-03: "glow is not known")
            new Opt { kind = Kind.Choice, label = "Bloom", names = new[] { "Game", "Better bloom", "Off" },
                descs = new[] {
                    "Default. Bright lights and lit parts of the stage spread a soft bloom around them, as in the game and the arcade.",
                    "Lights and white costumes still bloom, but tighter: the wide blurry haze around them on SIFAS stages is gone.",
                    "No bloom around lights and bright parts: lights and LEDs still shine, with sharp edges and no halo." },
                get = () => MvSettings.GlowMode, set = i => { MvSettings.GlowMode = i; RefreshRows(); } });
        look.Add(Shown(
            // CUSTOM Bloom strength (user 12-08 "maybe a settings to increase it or decrease it", PostFX.GlowK): scales the light
            // every bloom adds, with Game and Better bloom; applies at once. Named after the Bloom row (the user finds "glow" an
            // unknown word, 12-03)
            new Opt { kind = Kind.Choice, label = "Bloom strength", names = MvSettings.GlowStrengths.Select(v => v == 100 ? "100 % (game)" : v + " %").ToArray(),
                descs = new[] { "How much light the bloom adds around lights, white costumes and bright skin: below 100 % the haze is fainter, above it stronger. Works with Game and Better bloom. 100 % is the game's." },
                get = () => Array.IndexOf(MvSettings.GlowStrengths, MvSettings.GlowStrength), set = i => MvSettings.GlowStrength = MvSettings.GlowStrengths[i], raw = () => MvSettings.GlowStrength + " %" },
            () => MvSettings.Glow));   // nothing to scale with Bloom Off
        look.Add(
            // CUSTOM strength steps (user 12-08 "the depth of field is VERY BAD"): Off and how strongly the blur is blended in
            // (PostFX.DofK); stored as dofOff + dofStrength, so older files read as before (On = 100 %)
            new Opt { kind = Kind.Choice, label = "Depth of field", names = new[] { "Off", "25 %", "50 %", "75 %", "100 % (game)" },
                descs = new[] {
                    "No background blur: the whole stage stays sharp in every shot.",
                    "A light blur: the background stays almost sharp, with only a quarter of the game's blur and of the soft glow round the members.",
                    "Half of the game's background blur, and half of the soft glow round members in focus.",
                    "Three quarters of the game's background blur.",
                    "Default. Where the game or the arcade camera focuses on the members, the background (or a near object) is blurred as in the game." },
                get = () => { if (!MvSettings.DepthOfField) return 0; int k = Array.IndexOf(MvSettings.DofStrengths, MvSettings.DofStrength); return k < 0 ? -1 : k + 1; },
                set = i => { if (i == 0) { MvSettings.DepthOfField = false; return; } MvSettings.DofStrength = MvSettings.DofStrengths[i - 1]; MvSettings.DepthOfField = true; },
                raw = () => MvSettings.DofStrength + " %" });
        look.Add(
            // CUSTOM real member shadows (RealShadows.cs, user 2026-11-29, notes/shadows; arcade look and outfits 12-04,
            // notes/arcade_coverage/shadow_tiles/NOTES.md "Shadow plan"): applies at once, also mid-song. Arcade stages always draw
            // the arcade's own shadow (ArcShadow, MemberShadowRecv), whichever is chosen
            new Opt { kind = Kind.Choice, label = "Shadows", names = new[] { "Game", "Real" },
                descs = new[] {
                    "Default. A soft round shadow under each foot, as the game draws it. On an arcade stage the arcade's own shadow is drawn instead, on the floor and on the outfits.",
                    "Each member casts the shadow of her whole body onto the floor and onto the outfits, from the light of the song's arcade stage. On an arcade stage the arcade's own shadow is drawn." },
                get = () => MvSettings.Shadows ? 1 : 0, set = i => MvSettings.Shadows = i == 1 });
        look.Add(Shown(
            // CUSTOM Member lighting (LiveEffectsSmooth.cs, notes/arcade_coverage/smooth_light/IMPLEMENT.md): applies at once
            new Opt { kind = Kind.Choice, label = "Member lighting", names = new[] { "Auto", "Per shot", "Smooth" },
                descs = new[] {
                    "Default. The game's light on the members changes with each shot of the game's camera. In the other cameras (free, follow, fixed, arcade) it stays steady and changes with the music.",
                    "The light on the members changes with each shot of the game's camera, in every camera. In a still view some members can turn darker for a moment.",
                    "The light on the members stays steady and changes with the music, in every camera, the game's camera too. Dark shots made for one camera angle are lit like the shots around them." },
                get = () => MvSettings.MemberLight, set = i => MvSettings.MemberLight = i }, more));   // under More options (settings review 12-08)
        look.Add(
            // CUSTOM Stage lights (SifArcLights.cs, notes/arcade_coverage/stage_lights): applies from the next song
            new Opt { kind = Kind.Choice, label = "Stage lights", names = new[] { "Game", "Arcade" },
                descs = new[] {
                    "Default. Spotlight beams, lamps and LEDs on the game's stages as the game draws them.",
                    "The game's stages light up the way the arcade draws its lights: soft cone beams, and lamps and LEDs that glow. Arcade stages are unchanged. Applies from the next song." },
                get = () => MvSettings.ArcLights ? 1 : 0, set = i => MvSettings.ArcLights = i == 1 });
        look.Add(fps);
        look.Add(MoreSwitch());
        // Outfits: the showcase rows (only in the Showcase button's popup; settings review 12-08), each shown only where it does
        // something, and the two random-pick switches. Row order unchanged (UiTest scycle indexes count hidden rows too).
        Func<bool> sc = () => showcasePopup;
        var showcase = new List<Opt>
        {
            Shown(new Opt { kind = Kind.Choice, label = "Outfits", names = new[] { "Original", "Auto mix" },
                descs = new[] { "Each MV uses the outfits it normally uses.", "Members get random outfits from the ones on disk." },
                get = () => MvSettings.ShowcaseMix ? 1 : 0, set = i => { MvSettings.ShowcaseMix = i == 1; RefreshRows(); } }, sc),
            // CUSTOM (user 2026-12-02): which original outfits Original uses; stored 0 = Random (the default), shown last
            // (user 12-08: shown as "Both at random")
            Shown(new Opt { kind = Kind.Choice, label = "Original outfits", names = new[] { "SIFAS", "Arcade", "Both at random" },
                descs = new[] {
                    "With Original: every song uses its SIFAS outfits.",
                    "With Original: songs the arcade dresses in their own outfits use those. Songs without arcade outfits get random outfits from SIFAS and arcade.",
                    "Default. With Original: songs with both SIFAS and arcade outfits pick one of them at random for each MV. Songs with only one set wear it; songs with none get random outfits." },
                get = () => new[] { 2, 0, 1 }[MvSettings.ShowcaseOrig], set = i => MvSettings.ShowcaseOrig = new[] { 1, 2, 0 }[i] },
                () => showcasePopup && !MvSettings.ShowcaseMix),
            // CUSTOM (user 2026-12-02): the stage each MV plays on; a stage saved on the song's deck is skipped while a showcase
            // runs (ArcStageModel, CustomStage, user 12-03)
            // (user 12-04: option 0 "Own stage": SIFAS songs on their own SIFAS stage, as the deck; was "Arcade's stage")
            // (user 12-09: same choices, names and texts that say what each one does)
            Shown(new Opt { kind = Kind.Choice, label = "Stage", names = new[] { "Song's own stage", "Special only", "Mixed random" },
                descs = new[] {
                    "Default. Every song plays where it was made: a SIFAS song on its Special Stage, an arcade song on its own arcade stage. An arcade song without one gets a random arcade stage where its light show works.",
                    "Every song plays on a SIFAS Special Stage. Arcade songs use the SIFAS stage they borrow (some effects may be missing).",
                    "Each MV rolls a stage: a SIFAS song gets its Special Stage, its own arcade stage (if it has one), one of its group's arcade stages or another SIFAS song's stage. Arcade songs play as in Song's own stage." },
                get = () => MvSettings.ShowcaseStage, set = i => MvSettings.ShowcaseStage = i }, sc),
            Shown(new Opt { kind = Kind.Choice, label = "Songs with their own outfits", names = new[] { "Keep them", "Mix them too" },
                descs = new[] { "Songs that come with their own outfits keep them, even in Auto mix.", "Those songs get random outfits too." },
                get = () => MvSettings.ShowcaseMixOwn ? 1 : 0, set = i => MvSettings.ShowcaseMixOwn = i == 1 },
                () => showcasePopup && MvSettings.ShowcaseMix),
            // these two also drive the deck's Random Costumes (MvDeckUi.RandomCostumes), not only the showcase (review change 8)
            Switch("Random picks include T-shirts", "SIFAS and arcade live T-shirts, in every random pick", () => MvSettings.RandomTshirts, v => MvSettings.RandomTshirts = v),
            Switch("Random picks include school uniforms", "Showcase Auto mix and the deck's Random Costumes", () => MvSettings.RandomDefault, v => MvSettings.RandomDefault = v),
            Shown(new Opt { kind = Kind.Choice, label = "Rina-chan Board", names = new[] { "On", "Off", "Random" },
                descs = new[] { "Rina wears her board (the game's default).", "Rina shows her face.", "Picked at random for each MV." },
                get = () => MvSettings.ShowcaseRinaBoard, set = i => MvSettings.ShowcaseRinaBoard = i }, sc),
        };
        return new[] { look, playback, showcase };
    }

    // ---------------------------------------------------------------- Graphics quality (CUSTOM, settings review 12-08)
    // One row of presets over the four cost / sharpness parts (MvSettings.GraphicsPreset); Custom shows the part rows under it.
    // Command-line switches (-ssaa, -msaa, -shadowquality) still win.
    static readonly string[] GraphicsNames = { "Game", "Standard (default)", "High", "Ultra", "Custom" };
    static readonly string[] GraphicsDescs = {
        "The game's own: drawn at 1080p and stretched, the game's texture filtering and shadows. The fastest, softest picture; the default on Steam Deck and integrated graphics. Applies to the next MV.",
        "Default. Resolution 2x (4 times your screen's pixels, shrunk to fit), sharp textures at an angle, the arcade's shadows. Applies to the next MV.",
        "Resolution 3x (9 times your screen's pixels), and smooth shadow edges in close-ups. Needs a fast graphics card. Applies to the next MV.",
        "Resolution 4x (16 times your screen's pixels), and the softest shadow edges. Very heavy. Applies to the next MV.",
        "Pick each part below." };
    // Resolution: 1080p (the game's), Native, 2x-4x supersampling, each named with the size it draws at for this window
    // (PostFX.Alloc: height x factor, both sides within the GPU's texture limit)
    static Opt ResolutionRow()
    {
        int W = Mathf.Max(1, Screen.width), H = Mathf.Max(1, Screen.height), max = SystemInfo.maxTextureSize;
        Func<int, string> size = k =>
        {
            int h = k == 0 ? Mathf.Min(1080, H) : H * k;
            if (k > 1) h = Mathf.Min(h, max, (int)(max * (float)H / W));
            return Mathf.RoundToInt((float)W / H * h) + "×" + h;
        };
        var names = new[] { "1080p (game)", size(1) + " (native)", size(2) + " (2x)", size(3) + " (3x)", size(4) + " (4x)" };   // size first, factor in parentheses (user 12-09)
        var descs = new[] {
            "The game's own: the MV is drawn at " + size(0) + " and stretched to your window, whatever the anti-aliasing. Fastest, softest. Applies to the next MV.",
            "Drawn at your window's own size, " + size(1) + ": one sample per screen pixel. Applies to the next MV.",
            "Drawn at " + size(2) + " and shrunk to your window: 4 times the pixels of your screen. Smooth edges, hair edges too. Needs a strong graphics card above 1080p. Applies to the next MV.",
            "Drawn at " + size(3) + " and shrunk: 9 times the pixels of your screen. Very heavy above 1080p. Applies to the next MV.",
            "Drawn at " + size(4) + " and shrunk: 16 times the pixels of your screen. The heaviest choice: much graphics memory and power. Applies to the next MV." };
        return new Opt { kind = Kind.Choice, label = "Resolution", names = names, descs = descs,
            get = () => MvSettings.Resolution, set = i => MvSettings.Resolution = i, raw = () => MvSettings.Resolution.ToString() };
    }
    // the More options switch, at the bottom of the Picture and Playback tabs (both the same stored value)
    static Opt MoreSwitch() { return Switch("More options", "Show the less-used settings", () => MvSettings.MoreOptions, v => { MvSettings.MoreOptions = v; RefreshRows(); }); }
    static readonly Func<bool> more = () => MvSettings.MoreOptions;

    // ---------------------------------------------------------------- Style (CUSTOM, approved 2026-11-26)
    // One row of presets; each preset only writes the part settings (MvSettings.Style). Custom shows the part rows under it.
    // Command-line switches (-arcdance, -arccam, -archdhead, -hairstiff) still win over all of these.
    static readonly string[] StyleNames = { "SIFAS original", "Arcade dance, SIFAS look (default)", "Arcade dance, arcade hair physics", "Arcade full", "Custom" };
    static readonly string[] StyleDescs = {
        "The game's own dance, camera, heads and hair. Arcade outfits can still be picked per member.",
        "Arcade dance and camera, SIFAS heads and the game's hair swing. Songs without arcade dance data play the SIFAS dance.",
        "Arcade dance and camera, SIFAS heads. Arcade hair physics applies to members in arcade outfits; SIFAS outfits keep SIFAS hair physics. Songs without arcade dance data play the SIFAS dance.",
        "Arcade dance, camera, head, face and hair. Songs without arcade dance data play the SIFAS dance. Members in SIFAS outfits keep the SIFAS head.",
        "Pick each part below." };
    static List<Opt> StyleRows()
    {
        Func<bool> custom = () => MvSettings.Style == MvSettings.StyleCustom;
        return new List<Opt>
        {
            new Opt { kind = Kind.Choice, label = "Style", names = StyleNames, descs = StyleDescs,
                get = () => MvSettings.Style, set = i => { MvSettings.Style = i; UiDeckToggles.RefreshAll(); RefreshRows(); } },
            Shown(Switch("Arcade dance", "Arcade (SIFAC) dance and face where this song has the data", () => MvSettings.ArcadeDance, v => { MvSettings.ArcadeDance = v; UiDeckToggles.RefreshAll(); }), custom),   // the deck's buttons follow
            Shown(Switch("Arcade camera", "Arcade (SIFAC) camera where this song has the data", () => MvSettings.ArcadeCamera, v => { MvSettings.ArcadeCamera = v; UiDeckToggles.RefreshAll(); }), custom),
            Shown(new Opt { kind = Kind.Choice, label = "Head & hair", names = new[] { "SIFAS", "Arcade" },
                descs = new[] { "Members in arcade outfits keep their SIFAS head and hair.",
                    "Members in arcade outfits get the arcade's own head, face and hair. Members in SIFAS outfits keep the SIFAS head." },
                get = () => MvSettings.ArcadeHead ? 1 : 0, set = i => MvSettings.ArcadeHead = i == 1 }, custom),
            Shown(new Opt { kind = Kind.Choice, label = "Hair physics", names = new[] { "Game", "Arcade" },
                descs = new[] { "The game's hair swing.",
                    "The arcade's hair physics, for members in arcade outfits (their outfit's hair values). SIFAS outfits keep SIFAS hair physics; skirts keep the game's physics." },
                get = () => Array.IndexOf(HairStiffs, MvSettings.HairStiffPercent), set = i => MvSettings.HairStiffPercent = HairStiffs[i], raw = () => MvSettings.HairArcade ? "arcade" : MvSettings.HairStiffPercent + " %" }, custom),
            // CUSTOM softness (round3/hair_soft.md): SIFAS hair / skirt bones only; -swingsoft on the command line wins (read at song start).
            // Two choices since 2026-11-28 (user: Soft and Softest dropped; Softer keeps its strength, MvSettings.SwingSoftLevel)
            Shown(new Opt { kind = Kind.Choice, label = "Hair & skirt softness", names = new[] { "Game", "Softer" },
                descs = new[] { "The game's hair and skirt swing.",
                    "SIFAS hair and skirts swing more freely. Arcade hair physics and arcade outfits are not changed." },
                get = () => MvSettings.SwingSoftLevel, set = i => MvSettings.SwingSoftLevel = i }, custom),
        };
    }
    static Opt Shown(Opt o, Func<bool> show) { o.show = show; return o; }
    // after a Style change: rows shown / hidden, and every row redrawn (a preset changed the parts)
    static void RefreshRows()
    {
        if (tabs == null) return;
        foreach (var l in tabs) foreach (var o in l) { if (o.go != null) o.go.SetActive(o.show == null || o.show()); if (o.refresh != null) o.refresh(); }
    }

    static Opt Switch(string label, string title, Func<bool> get, Action<bool> set)
    {
        return new Opt { kind = Kind.Switch, label = label, title = title ?? label, names = new[] { "Off", "On" }, get = () => get() ? 1 : 0, set = i => set(i == 1) };
    }
    static Opt Volume(string label, Func<int> get, Action<int> set)
    {
        return new Opt { kind = Kind.Volume, label = label, names = Enumerable.Range(0, 11).Select(i => (i * 10).ToString()).ToArray(), get = get, set = set };
    }

    static List<Opt>[] tabs;
    static List<GameObject> cells;
    static int currentTab;

    public static UiPopup Open() { return Open(TabLook); }
    public static UiPopup Open(int tab) { return Build(UiStrings.Get("k.m_dic_option_title") ?? "Settings", tab, null); }
    public static UiPopup OpenShowcase(Action onStart) { return Build("Showcase", TabShowcase, onStart); }

    static UiPopup Build(string title, int tab, Action onStart)
    {
        if (MvSettings.OriginalUi || Current != null || UiDeckPopups.Current != null) return null;
        var json = UiBuilder.LoadScreen("HomePopupLiveSetting");
        if (json == null) return null;   // LoadScreen logged it (run scripts/uiexport.py HomePopupLiveSetting)
        UiTree ft;
        var p = UiPopup.Create("PlayerSettingsPopup", 5, true, out ft); if (p == null) return null;
        Current = p; showcasePopup = onStart != null;
        ft.SetText("Window/Background/Header/TitleText", title);
        var bg = ft.Find("Window/Background"); if (bg != null) ((RectTransform)bg.transform).sizeDelta = new Vector2(952, 722);   // PopupDefine M
        foreach (var n in new[] { "ButtonNegativeM", "ButtonOptionalM", "ButtonPositiveM" }) { var g = ft.Find(n); if (g != null) g.SetActive(false); }
        // Current / BackKey stay with this popup until its Out animation is over (BackKey is a no-op while it transitions):
        // handing them back before Close let a second Esc within the 0.3 s fall through to the screen's Esc (Quit / deck Back)
        Action handBack = () => { if (UiDeckPopups.Current == p) { UiDeckPopups.Current = null; UiDeckPopups.BackKey = null; } Current = null; tabs = null; cells = null; tabsShow = null; };
        Action doClose = () => { if (p.IsTransitioning) return; p.Close(handBack); };
        // BasicPopupFrame.ApplyButtonSize / ApplyButtonSpacing (M): one button = Button1 408x72; two = the prefab 232x72, Button2SpacingM 248
        bool two = onStart != null;
        var grp = ft.Find("Window/Background/Footer/ButtonGroup"); var hl = grp != null ? grp.GetComponent<HorizontalLayoutGroup>() : null;
        if (hl != null && two) hl.spacing = 248;
        var close = ft.Find("ButtonNegativeM");
        if (close != null)
        {
            close.SetActive(true); if (!two) ((RectTransform)close.transform).sizeDelta = new Vector2(408, 72);
            foreach (var t in close.GetComponentsInChildren<Text>(true)) t.text = UiStrings.Dic(690022) ?? "Close";
            ft.OnClick("ButtonNegativeM", () => { if (UiSubmitLock.TryLock()) doClose(); });
        }
        var start = two ? ft.Find("ButtonPositiveM") : null;
        if (start != null)
        {
            start.SetActive(true);
            foreach (var t in start.GetComponentsInChildren<Text>(true)) t.text = "Start";
            ft.OnClick("ButtonPositiveM", () => { if (p.IsTransitioning || !UiSubmitLock.TryLock()) return; p.Close(() => { handBack(); onStart(); }); });
        }
        UiDeckPopups.Current = p; UiDeckPopups.BackKey = () => { if (UiSubmitLock.TryLock()) doClose(); };

        var content = ft.Find("Window/Background/Content");
        if (content != null) BuildBody(json, content.transform, p, tab);
        p.Open();
        return p;
    }

    static void BuildBody(Dictionary<string, object> json, Transform parent, UiPopup p, int tab)
    {
        var tree = UiBuilder.Build(json, parent);
        var rt = (RectTransform)tree.root.transform; rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f); rt.anchoredPosition = Vector2.zero;
        var op = tree.Find("Tab/Contents/OperationCell");
        var opContent = op != null ? op.transform.Find("ScrollView/Viewport/Content") : null;
        var choice2 = opContent != null ? opContent.Find("LiveMode") : null;
        var choiceGrid = opContent != null ? opContent.Find("LiveQuality") : null;
        var sw = opContent != null ? opContent.Find("MovieLive") : null;
        var volGo = tree.Find("Tab/Contents/VolumeCell/ScrollSelectViewVertical/Viewport/Content/BGM");
        var vol = volGo != null ? volGo.transform : null;
        if (choice2 == null || choiceGrid == null || sw == null || vol == null) { Debug.LogError("[UI] settings: HomePopupLiveSetting rows missing"); return; }

        tabs = Tabs(); cells = new List<GameObject>();
        for (int i = 0; i < tabs.Length; i++)
        {
            var cell = UnityEngine.Object.Instantiate(op, op.transform.parent); cell.name = "Cell" + TabNames[i];
            var c = cell.transform.Find("ScrollView/Viewport/Content");
            for (int k = c.childCount - 1; k >= 0; k--) UnityEngine.Object.DestroyImmediate(c.GetChild(k).gameObject);
            foreach (var o in tabs[i])
            {
                var row = Clone(o.kind == Kind.Choice ? (o.names.Length <= 2 ? choice2 : choiceGrid) : o.kind == Kind.Switch ? sw : vol, c, o.label);
                o.go = row.gameObject;
                if (o.kind == Kind.Choice) ChoiceRow(row, o, p);
                else if (o.kind == Kind.Switch) SwitchRow(row, o, p);
                else VolumeRow(row, o, p);
                if (o.show != null && !o.show()) row.gameObject.SetActive(false);
            }
            // space under the last row (user 12-10): the Close button floats over the list's bottom, so the last row scrolls clear of it
            var pad = new GameObject("BottomSpace", typeof(RectTransform), typeof(LayoutElement));
            pad.transform.SetParent(c, false); var le = pad.GetComponent<LayoutElement>(); le.minHeight = le.preferredHeight = 110f;
            Scroll(cell.transform.Find("ScrollView"));
            cells.Add(cell);
        }
        foreach (var n in new[] { "DisplayCell", "VolumeCell", "OperationCell", "AutoCell" }) { var g = tree.Find("Tab/Contents/" + n); if (g != null) g.SetActive(false); }
        var buttons = TabButtons.Select(n => tree.Find("Tab/Tabs/" + n)).ToList();
        for (int i = 0; i < buttons.Count; i++) if (buttons[i] != null)
        {
            if (i >= TabNames.Length) { buttons[i].SetActive(false); continue; }   // the prefab's spare tab button (Radio skips inactive ones)
            foreach (var t in buttons[i].GetComponentsInChildren<Text>(true)) TabLabel(t, TabNames[i]);
        }
        var tabsNode = tree.Find("Tab/Tabs");
        if (tabsNode != null && TabNames.Length < TabButtons.Length)
        {
            // the bar's Base frame stretches over Tabs (532 wide, 4 buttons of 131 from x 4): cut to the buttons used, and drop the
            // divider lines past the last one (RightLine_2 at 397), so no empty fourth slot is drawn
            var trt = (RectTransform)tabsNode.transform; trt.sizeDelta = new Vector2(trt.sizeDelta.x - 131 * (TabButtons.Length - TabNames.Length), trt.sizeDelta.y);
            var l2 = tabsNode.transform.Find("Base/RightLine_2"); if (l2 != null && TabNames.Length < 4) l2.gameObject.SetActive(false);
        }
        tabsShow = tabsNode != null ? Radio(tabsNode.transform, () => currentTab, SelectTab, p) : null;
        SelectTab(Mathf.Clamp(tab, 0, cells.Count - 1));
    }

    // the longest tab name ("Showcase & random outfits") wraps onto two tighter lines and shrinks only if those are too tall
    // (TextViewShrink AllLineHeight), instead of shrinking on one line to an unreadable size; shorter names keep the prefab's
    // one-line shrink. The third tab is "Playback": "Playback & sound" shrank to an unreadable size on one line and spilled out
    // of the button when wrapped (user 2026-11-28 screenshots).
    static void TabLabel(Text t, string s)
    {
        t.text = s;
        if (s.Length <= 18) return;
        t.horizontalOverflow = HorizontalWrapMode.Wrap; t.resizeTextForBestFit = false; t.lineSpacing = 0.8f;
        var sh = t.GetComponent<UiTextShrink>(); if (sh != null) sh.criterion = 1;
    }

    static Action tabsShow;   // redraws the tab buttons (a tab chosen by code: Open(tab), UiTest stab)
    static void SelectTab(int i)
    {
        if (cells == null) return;
        currentTab = i;
        for (int k = 0; k < cells.Count; k++) cells[k].SetActive(k == i);
        if (tabsShow != null) tabsShow();
    }

    static Transform Clone(Transform tpl, Transform parent, string name)
    {
        var g = UnityEngine.Object.Instantiate(tpl.gameObject, parent); g.name = name; g.SetActive(true);
        return g.transform;
    }

    // ---------------------------------------------------------------- rows
    static void ChoiceRow(Transform row, Opt o, UiPopup p)
    {
        SetCategory(row, o.label);
        foreach (var t in row.GetComponentsInChildren<Transform>(true)) if (t.name == "GrayMask") t.gameObject.SetActive(false);
        var grid = row.Find("Body/RadioButtonToggle") as RectTransform; var gl = grid != null ? grid.GetComponent<GridLayoutGroup>() : null;
        var box = row.Find("Body/Image") as RectTransform;
        var desc = box != null ? box.Find("TextView") : null; var dt = desc != null ? desc.GetComponent<Text>() : null;
        if (grid == null || gl == null || grid.childCount == 0) return;
        if (dt != null)
        {
            // our texts wrap in the box: TextViewShrink's AllLineHeight mode (shrink only when the wrapped text is too tall), not
            // the prefab's FirstLineWidth, which shrinks a long single line to fit the width
            dt.horizontalOverflow = HorizontalWrapMode.Wrap; dt.resizeTextForBestFit = false;
            var sh = dt.GetComponent<UiTextShrink>(); if (sh != null) sh.criterion = 1;
        }
        var rrt = (RectTransform)row;
        // as many 360x48 cells as choices: lines removed or added against the template's own lines move the row's height
        // (the exported grid heights carry padding: Live Mode 60 for one 48 line, 3D Quality 200 for three lines)
        int tplLines = (grid.childCount + 1) / 2;
        while (grid.childCount < o.names.Length) UnityEngine.Object.Instantiate(grid.GetChild(0).gameObject, grid);
        for (int i = 0; i < grid.childCount; i++)
        {
            var t = grid.GetChild(i); bool on = i < o.names.Length;
            t.gameObject.SetActive(on); t.name = "Toggle" + i;
            var tv = t.Find("TextView"); var tx = tv != null ? tv.GetComponent<Text>() : null;
            if (on && tx != null)
            {
                ((RectTransform)tv).sizeDelta = new Vector2(290, ((RectTransform)tv).sizeDelta.y);   // the cell is 360 wide; the label starts at 60
                // one line: the prefab's ProductTextViewShrink (UiTextShrink, FirstLineWidth) shrinks a name wider than the cell
                // (the Style row's), instead of Unity's best fit wrapping it onto a second line below the cell
                tx.text = o.names[i]; tx.resizeTextForBestFit = false; tx.horizontalOverflow = HorizontalWrapMode.Overflow;
                var nsh = tx.GetComponent<UiTextShrink>(); if (nsh == null) nsh = tx.gameObject.AddComponent<UiTextShrink>(); nsh.criterion = 0;
            }
        }
        int lines = (o.names.Length + 1) / 2;
        float d = (tplLines - lines) * (gl.cellSize.y + gl.spacing.y);
        if (d != 0)
        {
            grid.sizeDelta = new Vector2(grid.sizeDelta.x, grid.sizeDelta.y - d); grid.anchoredPosition += new Vector2(0, d / 2);   // top edge stays
            rrt.sizeDelta = new Vector2(rrt.sizeDelta.x, rrt.sizeDelta.y - d);
        }
        if (o.descs == null && box != null)
        {
            // no description: the grid moves up into the box's place
            float boxTop = box.anchoredPosition.y + box.sizeDelta.y / 2, gridTop = grid.anchoredPosition.y + grid.sizeDelta.y / 2, up = boxTop - gridTop;
            box.gameObject.SetActive(false);
            grid.anchoredPosition += new Vector2(0, up); rrt.sizeDelta = new Vector2(rrt.sizeDelta.x, rrt.sizeDelta.y - up);
        }
        Action showDesc = () =>
        {
            if (dt == null || o.descs == null) return;
            int v = o.get();
            if (v >= o.names.Length) v = -1;   // a value set by hand in settings.json outside the choices
            if (v < 0) dt.text = o.raw != null ? "Set by hand in settings.json: " + o.raw() : "";
            else dt.text = o.descs.Length == o.names.Length ? o.descs[v] : o.descs[0];
        };
        var refresh = Radio(grid, o.get, v => { o.set(v); showDesc(); Debug.Log("[UI] setting " + o.label + " = " + o.names[v]); }, p);
        o.refresh = () => { refresh(); showDesc(); };
        showDesc();
    }

    static void SwitchRow(Transform row, Opt o, UiPopup p)
    {
        SetCategory(row, o.label);
        SetText(row, "Body/Title", o.title);
        var sw = row.Find("Body/ToggleSwitch"); if (sw == null) return;
        var knob = sw.Find("Knob") as RectTransform; var on = sw.Find("OnBackGround"); var off = sw.Find("OffBackGround");
        Action<bool> apply = animate =>
        {
            bool v = o.get() == 1;
            if (on != null) on.gameObject.SetActive(v); if (off != null) off.gameObject.SetActive(!v);
            if (knob == null) return;
            var to = new Vector2(v ? 44 : -44, 0);
            if (animate && p != null) p.StartCoroutine(Slide(knob, to, 0.1f)); else knob.anchoredPosition = to;
        };
        apply(false);
        o.refresh = () => apply(true);
        Click(sw.gameObject, () =>
        {
            if (p.IsTransitioning || !UiSubmitLock.TryLock()) return;
            o.set(1 - o.get()); apply(true);
            Debug.Log("[UI] setting " + o.label + " = " + o.names[o.get()]);
        });
    }

    // ProductResettableButtonSlider: ProductSlider (10 steps; the fill and the handle follow the value), - / + one step, the
    // number = step x 10, the reset button = full (this player's default, as before the setting existed)
    static void VolumeRow(Transform row, Opt o, UiPopup p)
    {
        var label = row.Find("TextView"); var lt = label != null ? label.GetComponent<Text>() : null;
        if (lt != null) { lt.text = o.label; lt.resizeTextForBestFit = true; lt.resizeTextMaxSize = lt.fontSize; lt.resizeTextMinSize = 12; lt.horizontalOverflow = HorizontalWrapMode.Wrap; }
        var bs = row.Find("ResettableButtonSlider/ButtonSlider");
        var track = bs != null ? bs.Find("ButtonSlider") as RectTransform : null;
        if (track == null) return;
        var fg = track.Find("FillRect/Foreground") as RectTransform; var handle = track.Find("Handle") as RectTransform;
        var num = bs.Find("Number"); var nt = num != null ? num.GetComponent<Text>() : null;
        Action show = () =>
        {
            int s = Mathf.Clamp(o.get(), 0, 10); float v = s / 10f, w = track.rect.width;
            if (fg != null) fg.sizeDelta = new Vector2(-w * (1 - v), fg.sizeDelta.y);
            if (handle != null) handle.anchoredPosition = new Vector2((v - 0.5f) * w, handle.anchoredPosition.y);
            if (nt != null) nt.text = (s * 10).ToString();
        };
        Action<int> setStep = s =>
        {
            s = Mathf.Clamp(s, 0, 10); if (s == o.get()) return;
            o.set(s); show(); Debug.Log("[UI] setting " + o.label + " = " + s * 10);
        };
        Canvas.ForceUpdateCanvases(); show();
        o.refresh = show;
        var sub = bs.Find("SubButton"); var add = bs.Find("AddButton"); var reset = row.Find("ResettableButtonSlider/ResetButton");
        if (sub != null) Click(sub.gameObject, () => { if (!p.IsTransitioning && UiSubmitLock.TryLock()) setStep(o.get() - 1); });
        if (add != null) Click(add.gameObject, () => { if (!p.IsTransitioning && UiSubmitLock.TryLock()) setStep(o.get() + 1); });
        if (reset != null)
        {
            SetText(reset, "TextView", "Reset");
            Click(reset.gameObject, () => { if (!p.IsTransitioning && UiSubmitLock.TryLock()) setStep(10); });
        }
        var drag = track.gameObject.AddComponent<UiStepDrag>(); drag.track = track; drag.steps = 10; drag.onStep = s => { if (!p.IsTransitioning) setStep(s); };
        // the track's layout settles a frame later (the cell is laid out by the VerticalLayoutGroup): draw again then
        p.StartCoroutine(Later(show));
    }

    static System.Collections.IEnumerator Later(Action a) { yield return null; a(); }

    // ---------------------------------------------------------------- the game's controls
    // ProductToggleGroup: one ProductToggle on; pressing the one already on does nothing. ToggleTriggerGameObject: ImageOn / ImageOff.
    // ProductButton colleague coolTime 0.2 s (UiSubmitLock). Returns the redraw (for a value changed elsewhere).
    static Action Radio(Transform group, Func<int> get, Action<int> onSelect, UiPopup p)
    {
        var items = new List<Transform>();
        foreach (Transform c in group) if (c.gameObject.activeSelf && c.Find("ImageOn") != null) items.Add(c);
        Action show = () =>
        {
            int cur = get();   // -1 (a value set by hand in settings.json): no choice lit
            for (int i = 0; i < items.Count; i++)
            {
                items[i].Find("ImageOn").gameObject.SetActive(i == cur);
                var off = items[i].Find("ImageOff"); if (off != null) off.gameObject.SetActive(i != cur);
            }
        };
        show();
        for (int i = 0; i < items.Count; i++)
        {
            int k = i;
            Click(items[i].gameObject, () =>
            {
                if (k == get() || p.IsTransitioning || !UiSubmitLock.TryLock()) return;
                onSelect(k); show();
            });
        }
        return show;
    }

    static System.Collections.IEnumerator Slide(RectTransform rt, Vector2 to, float dur)
    {
        var from = rt.anchoredPosition; float t = 0;
        while (t < dur && rt != null) { t += Time.unscaledDeltaTime; rt.anchoredPosition = Vector2.Lerp(from, to, Mathf.Clamp01(t / dur)); yield return null; }
    }

    static void Click(GameObject g, Action a)
    {
        var b = g.GetComponent<Button>();
        if (b == null) { b = g.AddComponent<Button>(); b.transition = Selectable.Transition.None; b.navigation = new Navigation { mode = Navigation.Mode.None }; }
        if (b.targetGraphic == null) b.targetGraphic = g.GetComponent<Graphic>();
        if (b.targetGraphic == null) b.targetGraphic = g.AddComponent<UiRaycastArea>();
        b.onClick.RemoveAllListeners(); b.onClick.AddListener(() => a());
    }

    static void Scroll(Transform sv)
    {
        if (sv == null) return;
        var vp = sv.Find("Viewport") as RectTransform; var c = vp != null ? vp.Find("Content") as RectTransform : null;
        if (c == null) return;
        var sr = sv.GetComponent<ScrollRect>(); if (sr == null) sr = sv.gameObject.AddComponent<ScrollRect>();
        sr.horizontal = false; sr.vertical = true; sr.movementType = ScrollRect.MovementType.Elastic; sr.elasticity = 0.1f;
        sr.inertia = true; sr.decelerationRate = 0.135f; sr.scrollSensitivity = 30f;
        sr.viewport = vp;
        if (vp.GetComponent<Mask>() == null && vp.GetComponent<RectMask2D>() == null) vp.gameObject.AddComponent<RectMask2D>();
        c.anchorMin = new Vector2(0, 1); c.anchorMax = new Vector2(1, 1); c.pivot = new Vector2(0.5f, 1); c.anchoredPosition = Vector2.zero; c.sizeDelta = new Vector2(0, c.sizeDelta.y);
        sr.content = c;
        if (sv.GetComponent<Graphic>() == null) sv.gameObject.AddComponent<UiRaycastArea>();
        var fit = c.GetComponent<ContentSizeFitter>(); if (fit == null) fit = c.gameObject.AddComponent<ContentSizeFitter>();
        fit.horizontalFit = ContentSizeFitter.FitMode.Unconstrained; fit.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        // CUSTOM (user 2026-11-21, photo 2 "the pink scroll bar is not moving correctly"): the prefab's pink bar was never
        // linked to this ScrollRect, so it stayed at the top. Linked here: it follows the scroll and sizes to the visible part.
        var bar = sv.GetComponentInChildren<Scrollbar>(true);
        // the prefab's ScrollbarVertical has Unity's Sliding Area / Handle layout but no Scrollbar component (stripped with the
        // game's own scroll code): one is added on it, driving the pink Handle
        var sbv = sv.Find("ScrollbarVertical"); var handle = sbv != null ? sbv.Find("SlidingArea/Handle") as RectTransform : null;
        if (bar == null && handle != null)
        {
            bar = sbv.gameObject.AddComponent<Scrollbar>();
            bar.handleRect = handle; bar.targetGraphic = handle.GetComponent<Graphic>();
            bar.transition = Selectable.Transition.None; bar.navigation = new Navigation { mode = Navigation.Mode.None };
        }
        if (bar != null)
        {
            bar.direction = Scrollbar.Direction.BottomToTop;
            sr.verticalScrollbar = bar; sr.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.Permanent;
        }
        else Debug.LogWarning("[UI] settings scroll: no scrollbar handle under " + sv.name);
    }

    // the category band's text node is named per row in the prefab (CategoryName, VibrationText, ...): set every Text under it
    static void SetCategory(Transform row, string s)
    {
        var cat = row.Find("Category"); if (cat == null) return;
        var c2 = cat.Find("BaseImage/CategoryName2"); if (c2 != null) c2.gameObject.SetActive(false);
        var c1 = cat.Find("BaseImage/CategoryName"); if (c1 != null) c1.gameObject.SetActive(true);
        foreach (var t in cat.GetComponentsInChildren<Text>(true)) t.text = s;
    }

    static void SetText(Transform root, string path, string s)
    {
        var t = root.Find(path); if (t == null) return;
        foreach (var x in t.GetComponentsInChildren<Text>(true)) x.text = s;
    }

    // TEST (UiTest scycle:<row>): next value of row <n> of the tab on screen, saved at once
    public static void Cycle(int index)
    {
        if (tabs == null || Current == null || currentTab < 0 || currentTab >= tabs.Length) return;
        var rows = tabs[currentTab];
        if (index < 0 || index >= rows.Count) return;
        var o = rows[index];
        int cur = o.get(), next = cur < 0 || cur >= o.names.Length - 1 ? 0 : cur + 1;
        o.set(next); if (o.refresh != null) o.refresh();
        Debug.Log("[UI] setting " + o.label + " = " + o.names[next]);
    }

    // TEST (UiTest stab:<n>): show tab n
    public static void Tab(int i) { if (Current != null && cells != null && i >= 0 && i < cells.Count) SelectTab(i); }   // Current: false once another screen destroyed the popup

    public static void Close() { if (Current != null && UiDeckPopups.BackKey != null && UiDeckPopups.Current == Current) UiDeckPopups.BackKey(); }
}

// ProductSlider drag (DragBehaviour): pressing or dragging on the track sets the step under the pointer
public class UiStepDrag : MonoBehaviour, IPointerDownHandler, IDragHandler
{
    public RectTransform track; public int steps = 10; public Action<int> onStep;
    public void OnPointerDown(PointerEventData e) { Set(e); }
    public void OnDrag(PointerEventData e) { Set(e); }
    void Set(PointerEventData e)
    {
        Vector2 local;
        if (track == null || onStep == null || !RectTransformUtility.ScreenPointToLocalPointInRectangle(track, e.position, e.pressEventCamera, out local)) return;
        var r = track.rect;
        onStep(Mathf.RoundToInt(Mathf.Clamp01((local.x - r.xMin) / r.width) * steps));
    }
}

// CUSTOM: the song select's "Settings" button (top right, left of the Downloads button), same style as UiMuteButton.
public class UiSettingsButton : MonoBehaviour
{
    public static UiSettingsButton Create(Action onClick) { return Create(onClick, "Settings", MvApp.Downloads != null ? -340 : -178); }


    static UiSettingsButton Create(Action onClick, string label, float x)
    {
        if (MvSettings.OriginalUi) return null;
        var screen = UiBuilder.LoadScreen("GlobalMenu");
        var canvas = UiBuilder.MakeCanvas("Menu" + label, 3, screen != null ? screen.O("canvas") : null, UiCams.Screen);
        var go = new GameObject(label + "Button", typeof(RectTransform), typeof(Image), typeof(Button));
        go.transform.SetParent(canvas.transform, false);
        var rt = (RectTransform)go.transform;
        rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(1, 1); rt.anchoredPosition = new Vector2(x, -12); rt.sizeDelta = new Vector2(150, 52);
        var img = go.GetComponent<Image>(); img.sprite = UiBuilder.GetSprite("ui_livepreparation_btn_01"); if (img.sprite == null) img.color = new Color(1, 1, 1, 0.95f);
        var b = UiBuilder.NoTint(go.GetComponent<Button>()); b.targetGraphic = img;
        var t = new GameObject("Label", typeof(RectTransform)).AddComponent<Text>();
        t.transform.SetParent(go.transform, false);
        var trt = (RectTransform)t.transform; trt.anchorMin = Vector2.zero; trt.anchorMax = Vector2.one; trt.sizeDelta = Vector2.zero;
        t.font = UiBuilder.GetFont("FOT-SkipStd-B"); t.fontSize = 20; t.alignment = TextAnchor.MiddleCenter; t.raycastTarget = false;
        t.color = new Color(0.235f, 0.235f, 0.302f); t.text = label;
        b.onClick.AddListener(() => { if (UiSubmitLock.TryLock()) onClick(); });
        return canvas.gameObject.AddComponent<UiSettingsButton>();
    }
}
