// LiveMusicSelect (level34) with the game's layout (UiBuilder) and the MV-relevant behaviour from the decompile
// (library/ui_probe/song_select_ui.md):
//  - list = the Basic category (GetBasic 0x20A7800), one cell per live in live_id order; songs.json carries that list plus
//    the story-only movie lives, which GetBasic does not list (BasicCells)
//  - cell: jacket + title (LiveMusicSelectScrollCell), tapping selects it (decided CellVO)
//  - MV button rules SwitchDecideAndMvBtnStatus 0x2221F38: disabled when IsExtra || (Is2dOnly && !IsMovieLive);
//    otherwise EnableMvBtn stays visible, clickable only when downloaded, and MvBtnDownload (the balloon, drawn on top) shows
//    when the MV isn't downloaded (here: no manifest in library/win/mvs)
//  - OnMusicVideoBtn 0x2223F54 -> LiveMvDeckSelect (MvDeckUi)
//  - group jump (LiveMusicSelectJumpGroup: Muse / Aqours / Niji) scrolls to the group's first song
// Not ported (no meaning offline): difficulty toggles, skip tickets, ranking, banners, campaigns, playlists, training items.
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;

public class SongSelectUi : MonoBehaviour
{
    public class Song
    {
        public int liveId, group; public string name, jacket, chorus; public bool is2dOnly, isExtra;
        public List<Dictionary<string, object>> mvs = new List<Dictionary<string, object>>();
        public Dictionary<string, object> raw;
        public bool IsMovie { get { return raw.B("is_movie_live") || mvs.Any(m => m.S("kind") == "video"); } }
        public bool HasMv { get { return mvs.Count > 0; } }
        public bool arcadeOnly;   // from ArcadeMV: an arcade song SIFAS doesn't have, on a borrowed SIFAS stage
        bool? hasArcade;
        public bool HasArcade { get { if (hasArcade == null) hasArcade = Directory.Exists(Path.Combine(Path.Combine(GameDir.Root, "Arcade"), liveId.ToString())); return hasArcade.Value; } }
        // an arcade-only song: its stand-in can play (the donor MV's bundles are in the library, MvApp.StandInReady)
        public bool AnyDownloaded { get { return arcadeOnly ? mvs.Any(m => MvApp.StandInReady(m.S("dir"))) : mvs.Any(m => Directory.Exists(Path.Combine(MvApp.MvsDir, m.S("dir") ?? "-")) && File.Exists(Path.Combine(Path.Combine(MvApp.MvsDir, m.S("dir")), "manifest.json"))); } }
    }

    public static List<Song> Songs;
    // currentCellVOs: the Basic list (GetBasic 0x20A7800 order: live_id) after FilterAndSortLiveMusicCellVOs (UiSongFilter)
    List<Song> cells = new List<Song>();
    UiSongFilter filter;
    UiFilterSorterPopup filterPopup;
    public UiFilterSorterPopup FilterPopup { get { return filterPopup; } }
    Canvas canvas;
    UiTree tree;
    Song selected;   // the last song OnAdjustCell applied; stands in for DifficultyInfo.currentFirstLiveDifficultyId (0xF8), kept by OnAdjustCell(null)
    UiPageCurl curl;
    GameObject inputBlocker;
    Song current;   // currentSelectedCellVO (0x158): null while the filter result is empty (library/ui_probe/empty_list.md)
    UiCarousel car;
    readonly GameObject[] slotGo = new GameObject[UiCarousel.Pool];
    readonly UiTree[] slotTree = new UiTree[UiCarousel.Pool];
    readonly Song[] slotSong = new Song[UiCarousel.Pool];
    AudioSource preview;
    Coroutine previewCo;
    // LiveMusicSelectScrollCell.slideAnimator (0xD8, SlideAnimContainer: ac_common_in_out_slide_01) / scaleAnimator (0xE0, selectedBtn)
    readonly Dictionary<GameObject, Animator> slideAnim = new Dictionary<GameObject, Animator>(), scaleAnim = new Dictionary<GameObject, Animator>();

    public static List<Song> LoadSongs()
    {
        if (Songs != null) return Songs;
        var arr = MiniJson.ParseFile(Path.Combine(MvApp.UiDataDir, "songs.json"));   // null (logged) when missing or broken: no songs
        var list = arr as List<object> ?? arr.L("songs") ?? new List<object>();
        Songs = new List<Song>();
        foreach (var o in list)
        {
            var d = o as Dictionary<string, object>; if (d == null) continue;
            var s = new Song { raw = d, liveId = (int)d.N("live_id"), name = d.S("name") ?? d.S("name_ja") ?? ("live " + d.N("live_id")),
                jacket = d.S("jacket"), chorus = d.S("chorus_bgm_path"), is2dOnly = d.B("is_2d_live"), isExtra = d.S("category") == "extra" };
            object g; d.TryGetValue("member_group", out g); s.group = g is Dictionary<string, object> ? (int)g.N("id") : g is double ? (int)(double)g : 0;
            var mvs = d.L("mvs"); if (mvs != null) foreach (var m in mvs) if (m is Dictionary<string, object>) s.mvs.Add((Dictionary<string, object>)m);
            Songs.Add(s);
        }
        if (!MvSettings.OriginalUi) AddArcadeOnly();   // custom songs: not in the game-exact UI
        return Songs;
    }

    // remaster: arcade songs with no SIFAS MV (<exe>/ArcadeMV/<live>/manifest.json, tools/arcade/batch/nomv_manifest.py). Each
    // one is a copy of its donor song's entry (group, colours, background, sort place right after the donor) with its own
    // live id, title (manifest "title") and one stage: the donor MV entry (stage name, lineup) pointed at the ArcadeMV folder.
    // Jacket <folder>/jacket.jpg and chorus preview <folder>/chorus.wav (the arcade's own cover and preview window) when present.
    static void AddArcadeOnly()
    {
        var root = MvApp.ArcadeMvDir;
        if (!Directory.Exists(root)) return;
        foreach (var dir in Directory.GetDirectories(root).OrderBy(d => d))
        {
            Dictionary<string, object> man;
            try { man = MiniJson.Parse(File.ReadAllText(Path.Combine(dir, "manifest.json"))) as Dictionary<string, object>; }
            catch (System.Exception e) { Debug.LogWarning("[UI] ArcadeMV " + dir + ": " + e.Message); continue; }
            if (man == null) continue;
            var donorDir = man.S("donor_mv"); int live = (int)man.N("live_id");
            var donor = Songs.FirstOrDefault(x => x.mvs.Any(m => m.S("dir") == donorDir));
            if (donor == null || Songs.Any(x => x.liveId == live)) { Debug.LogWarning("[UI] ArcadeMV " + dir + ": no donor song " + donorDir + " or live id taken"); continue; }
            var raw = new Dictionary<string, object>(donor.raw);
            var title = man.S("title") ?? ("Arcade " + live);
            var jacket = Path.Combine(dir, "jacket.jpg"); var chorus = Path.Combine(dir, "chorus");   // the preview plays chorus.json (a window of the song) / chorus.wav
            raw["live_id"] = (double)live; raw["name"] = title; raw["name_ja"] = title; raw["pronunciation"] = man.S("pronunciation") ?? title;
            raw["display_order"] = donor.raw.N("display_order") + 0.5; raw["copyright"] = "Arcade audio, SIFAS stage borrowed from " + donor.name;
            raw["jacket"] = File.Exists(jacket) ? jacket : null; raw["bgm_path"] = man.S("bgm_path");
            raw["chorus_bgm_path"] = SifasDownload.AudioPaths.Resolve(chorus + ".wav") != null ? chorus : null;
            raw["is_2d_live"] = false; raw["is_movie_live"] = false; raw["category"] = "basic";
            var mv = new Dictionary<string, object>(donor.mvs.First(m => m.S("dir") == donorDir));
            mv["dir"] = dir; mv["position"] = 1.0;   // absolute: Path.Combine(MvsDir, dir) keeps it
            mv["donor_dir"] = donorDir;               // the library MV whose bundles it loads (MvDeckUi.PlanCurrent downloads it)
            // the donor's outfits are only the borrowed stage's starting point, not this song's own: a "mapping" row (the donor
            // song's m_live_member_mapping suit) becomes "donor", so the showcase's "songs with their own outfits" rule does
            // not lock the arcade song to the donor's outfits (the deck still shows them as the Original deck's outfits)
            var rows = mv.L("original_lineup");
            if (rows != null)
                mv["original_lineup"] = rows.OfType<Dictionary<string, object>>().Select(r =>
                {
                    var c = new Dictionary<string, object>(r); if (c.S("suit_source") == "mapping") c["suit_source"] = "donor"; return (object)c;
                }).ToList();
            ArcadeLineup(mv, live);
            // member_count is the arcade song's own dancers (Arcade/<live>/cNN.arcd, one per girl), not the donor's (user 12-13:
            // the 18 arcade solos, e.g. Daring!! on Takaramonos, kept the donor's 9 and never showed under the Solo filter)
            var arcDir = Path.Combine(Path.Combine(GameDir.Root, "Arcade"), live.ToString());
            var dancerIds = Directory.Exists(arcDir) ? Directory.GetFiles(arcDir, "c*.arcd").Select(f => { int id; return int.TryParse(Path.GetFileNameWithoutExtension(f).Substring(1), out id) ? id : 0; }).Where(id => id > 0).ToList() : new List<int>();
            int dancers = dancerIds.Count;
            if (dancers > 0)
            {
                raw["member_count"] = (double)dancers;
                // a slot with an HD girl (Arcade/<live>/hd/c<slot>_*.arch, ArcadeLineup) is that girl: the Saint Snow-only songs
                // dance Sarah and Leah on stand-in slots 104 / 108, so their singers are 111 / 112, not two Aqours members
                var hd = ArcHd.HdDirOf(live);
                var singers = dancerIds.Select(id => Directory.Exists(hd) && Directory.GetFiles(hd, string.Format("c{0:00}_*.arch", id)).Length > 0 ? ArcHd.HdGirl(hd, id) : id).ToList();
                raw["unit"] = ArcUnit(singers, live);
            }
            raw["mvs"] = new List<object> { mv };
            var s = new Song { raw = raw, liveId = live, name = title, jacket = (string)raw["jacket"], chorus = (string)raw["chorus_bgm_path"], group = donor.group, arcadeOnly = true };
            s.mvs.Add(mv);
            Songs.Add(s);
        }
    }

    // CUSTOM (tester 12-19: 21 arcade songs to the filter's "Other"): an arcade-only song's unit from its own singers, not the
    // donor's (copied with the donor's entry: always none, so every duet / trio sat in its group's cell). SIFAS's rule, read
    // from its own songs: a unit song's lineup is exactly that unit (unit songs' original_lineup: Printemps 1 3 8, lily white
    // 4 5 7, BiBi 2 6 9, CYaRon! 101 105 109, AZALEA 103 104 107, Guilty Kiss 102 106 108, ...); a song by another combination
    // is unit 99 "Other" (11021 Daisuki Dattara Daijoubu!, Chika / Riko / You; 11093 BANZAI! digital trippers); solos and
    // whole groups have none (Solo: member_count 1; the group cells). So: one singer or every member of one group -> none,
    // the lineup of a SIFAS unit -> that unit, else -> Other (the unit object of a SIFAS unit-99 song).
    static Dictionary<string, object> unitOther; static Dictionary<string, Dictionary<string, object>> unitByLineup;
    static object ArcUnit(List<int> ids, int live)
    {
        if (unitByLineup == null)
        {
            unitByLineup = new Dictionary<string, Dictionary<string, object>>();
            foreach (var x in Songs.Where(x => !x.arcadeOnly))
            {
                var u = x.raw.O("unit"); if (u == null) continue;
                if ((int)u.N("id") == 99) { if (unitOther == null) unitOther = u; continue; }
                foreach (var mv in x.mvs)
                {
                    var l = (mv.L("original_lineup") ?? new List<object>()).OfType<Dictionary<string, object>>().Select(r => (int)r.N("member_master_id")).Where(i => i > 0).Distinct().OrderBy(i => i).ToList();
                    if (l.Count > 1) { var k = string.Join(",", l.Select(i => i.ToString()).ToArray()); if (!unitByLineup.ContainsKey(k)) unitByLineup[k] = u; }
                }
            }
            if (unitOther == null) unitOther = new Dictionary<string, object> { { "id", 99.0 }, { "name", "Other" } };
        }
        var set = ids.Distinct().OrderBy(i => i).ToList();
        string why; object res;
        var groups = set.Select(MvDeckUi.GroupOf).Distinct().ToList();
        Dictionary<string, object> unit;
        if (set.Count <= 1) { res = null; why = "solo"; }
        else if (groups.Count == 1 && groups[0] > 0 && MvDeckUi.MemberIds().Where(i => MvDeckUi.GroupOf(i) == groups[0]).OrderBy(i => i).SequenceEqual(set)) { res = null; why = "whole group " + groups[0]; }
        else if (unitByLineup.TryGetValue(string.Join(",", set.Select(i => i.ToString()).ToArray()), out unit)) { res = unit; why = "unit " + unit.S("name"); }
        else { res = unitOther; why = "Other"; }
        Debug.Log("[UI] arcade song " + live + " singers " + string.Join(",", set.Select(i => i.ToString()).ToArray()) + ": " + why);
        return res;
    }

    // CUSTOM (tester 12-16, photos of Angelic Angel / KiRa-KiRa Sensation! / Hop? Stop? Nonstop! / Yume Kataruyori): the picture
    // of the stage an MV row plays. The game shows m_live_mv's stage (stage_thumbnail), but 6 of the 333 3D MVs load another one
    // (rendered_stage_id = m_live_3d_asset.live_stage_master_id: 10009 1000501, 10068 1001501, 11072 1001801, 12096 1002511,
    // 10004 1000301; the row's picture is the heart stage 1000101 or, for 10004, 1000401). Those show the played stage's own
    // picture (thumbs/stage/<rendered id>.jpg); 11022's 1001803 has none in the game data, so it keeps the row's picture.
    internal static string StageThumb(Dictionary<string, object> mv)
    {
        if (mv == null) return null;
        var th = mv.S("stage_thumbnail");
        if (MvSettings.OriginalUi) return th;
        var rid = mv.S("rendered_stage_id");
        if (rid == null || rid == mv.S("stage_id")) return th;
        var own = "thumbs/stage/" + rid + ".jpg";
        return File.Exists(Path.Combine(MvApp.UiDataDir, own)) ? own : th;
    }

    // the arcade stage an arcade-only song's deck opens on (MvDeckUi: a saved arcade stage, else, unless its own (borrowed) stage
    // was picked, the deck's default MvDeckUi.DeckArcStageOf: the song's arcade stage, "" when the deck picks a random one);
    // null: the borrowed SIFAS stage (or not an arcade-only song)
    static string ArcStageOfPanel(Song s)
    {
        if (s == null || !s.arcadeOnly || MvSettings.OriginalUi) return null;
        var saved = MvSettings.ArcStage(s.liveId);
        if (saved != null) return ArcStageModel.Playable(saved) ? saved : null;
        if (MvSettings.OwnStage(s.liveId)) return null;
        var d = MvDeckUi.DeckArcStageOf(s);
        // CUSTOM (user 12-08): the random one is picked here already, shown (name and picture) and taken by the deck
        return d == "" ? MvDeckUi.RandomArcStageOf(s) : d;
    }

    // CUSTOM (user 12-03): the author line of an arcade-only song names the stage it plays on, wherever it shows (song panel,
    // deck, music-information loading screen, MV pause popup): an arcade stage "Arcade audio, arcade stage <name>", the deck's
    // random pick "Arcade audio, random arcade stage", else the borrowed SIFAS stage (its copyright "Arcade audio, SIFAS stage
    // borrowed from <donor>", now only when that stage was picked or no arcade stage export exists). Other songs: their copyright.
    internal static string AuthorLine(Song s, string arcStage, bool random = false)
    {
        if (s == null) return "";
        if (s.arcadeOnly && !MvSettings.OriginalUi)
        {
            if (arcStage != null) return "Arcade audio, arcade stage " + UiDeckPopups.ArcStageName(arcStage);
            if (random) return "Arcade audio, random arcade stage";
        }
        return s.raw.S("copyright") ?? "";
    }
    // the stage name line of an arcade-only song where the MV shows its stage (pause popup): the arcade stage it plays, else
    // "SIFAS Stage" (the borrowed one, as its deck toggle says); null: not an arcade-only song (the MV's own stage name)
    internal static string ArcadeOnlyStageName(Song s, string arcStage)
    {
        if (s == null || !s.arcadeOnly || MvSettings.OriginalUi) return null;
        return arcStage != null ? UiDeckPopups.ArcStageName(arcStage) : "SIFAS Stage";
    }

    // CUSTOM (user 2026-11-21): the arcade HD girls a song plays (<exe>/Arcade/<live>/hd/c<id>_<series>.arch, Saint Snow) go
    // into the deck lineup as the arcade members (MvDeckUi.ArcadeMembers: 111 Sarah, 112 Leah), in their song's outfit, so the
    // deck shows them. Ids below 111 are stand-in slots (the Saint Snow-only songs play them on two Aqours bodies, Sarah on
    // the lower id): the deck then is the two girls alone. Ids 111+ are extra slots next to the donor's members (91380: Aqours
    // and Saint Snow): they are added after them. ArcHd still finds the girls by the hd files, whatever the deck says.
    // A song has one file per girl and outfit (c<id>_<series>.arch, every Saint Snow card outfit): the lineup's suit is the
    // song's default (MvDeckUi.ArcDefaultOf: the arcade's own outfit of the song, else her first series), the deck re-dresses her.
    static void ArcadeLineup(Dictionary<string, object> mv, int live)
    {
        var hd = ArcHd.HdDirOf(live);
        if (!Directory.Exists(hd)) return;
        var ids = Directory.GetFiles(hd, "c*_*.arch").Select(f => Path.GetFileNameWithoutExtension(f).Split('_'))
            .Select(p => { int id; return int.TryParse(p[0].Substring(1), out id) && p.Length > 1 ? id : 0; })
            .Where(k => k > 0).Distinct().OrderBy(k => k).ToList();
        if (ids.Count == 0) return;
        bool standIn = ids[0] < 111;
        var rows = standIn ? new List<object>() : new List<object>(mv.L("original_lineup") ?? new List<object>());
        foreach (var fid in ids)
        {
            int member = ArcHd.HdGirl(hd, fid);
            if (!MvDeckUi.IsArcadeMember(member)) { Debug.LogWarning("[UI] live " + live + ": arcade girl " + member + " not in ArcadeMembers/members.json"); return; }
            rows.Add(new Dictionary<string, object> { { "position", (double)(rows.Count + 1) }, { "member_master_id", (double)member },
                { "suit_master_id", (double)MvDeckUi.ArcSuit(member, MvDeckUi.ArcDefaultOf(live, ArcHd.HdSeries(hd, fid))) }, { "is_center", false }, { "suit_source", "arcade" } });
        }
        mv["original_lineup"] = rows;
    }

    void Start()
    {
        UiBuilder.Init(MvApp.UiExportDir);
        UiStrings.Load(Path.Combine(MvApp.UiDataDir, "strings.json"));
        LoadSongs();
        var screen = UiBuilder.LoadScreen("LiveMusicSelect");
        canvas = UiBuilder.MakeCanvas("LiveMusicSelect", 0, screen != null ? screen.O("canvas") : null, UiCams.Screen);
        UiBackground.ShowCommon();   // BackgroundDM.GetBackgroundVO: Common, favourite member colours
        if (screen == null) { Debug.LogError("[UI] LiveMusicSelect export missing"); return; }
        tree = UiBuilder.Build(screen, canvas.transform);
        Debug.Log("[UI] LiveMusicSelect built: " + tree.byPath.Count + " nodes, " + Songs.Count + " songs");
        preview = gameObject.AddComponent<AudioSource>(); preview.loop = true;
        previewOld = gameObject.AddComponent<AudioSource>(); previewOld.loop = true;
        UiBackButton.Create(OnBackButton);
        UiMuteButton.Create();
        downloadsButton = UiDownloadsButton.Create(OpenDownloads);   // CUSTOM download manager (null with -originalui)
        settingsButton = UiSettingsButton.Create(OpenSettings);      // CUSTOM player settings (null with -originalui)
        Showcase.Stop();                                             // back in the song select: no showcase runs
        search = UiSongSearch.Create(OnSearchChanged);               // CUSTOM song search (null with -originalui)

        // Parts with no offline meaning stay hidden.
        foreach (var n in new[] { "DifficultyContainer", "SkipTicketBtn", "VoltageRankingBtn", "BannerContainer", "TrainingItemListButton",
                                  "CampaignBtn", "PlayList", "LiveDetailBtn/Balloon", "DecideButtonGameObjectSwitcher",
                                  "LiveInfoContainer", "ConsumeLp", "StageImageContainer/TrophyContainer", "CategoryBtn" })
        { var g = tree.Find(n); if (g != null) g.SetActive(false); }
        // noteInputBlocker (0x88, SafeArea/RightArea/Info/InputBlocker, RaycastArea): on at OnDeselect 0x2222778 (a scroll moved
        // the selection), off at OnAdjustCell (SetActive(false) @0x2221D5C); it covers the Info buttons between snaps
        inputBlocker = tree.Find("Info/InputBlocker");

        filter = UiSongFilter.Load();
        cells = UiSongSearch.Apply(filter.Apply(BasicCells()));
        BuildList();
        SetupSortButton();
        SetupShowcaseButton();   // CUSTOM (before SetupJumpGroup: a copy of the Jump button as the game built it)
        SetupJumpGroup();
        ApplyJumpState(cells);
        ApplyListState();
        curl = UiPageCurl.Create(tree, canvas, "Info/ButtonContainer", "Info/LiveDetailBtn");   // paperIgnoreObject (DifficultyContainer stays hidden here)
        // LiveMusicSelect.json ProductButtons: colleague {group 0, coolTime 0.2}, the shared UiSubmitLock
        tree.OnClick("EnableMvBtn", () => { if (UiSubmitLock.TryLock()) OnMusicVideoBtn(); });
        tree.OnClick("Info/LiveDetailBtn", () => { if (UiSubmitLock.TryLock()) OnLiveInfoDetail(); });   // liveInfoDetailBtn -> OnLiveInfoDetail 0x2223038

        // LiveMusicSelectScene.OnEnter d__12 0x223C8B4: defaultSelectCellIdx = Max(0, FirstIndex(cells, the cell whose
        // LiveDifficultyIds hold the transition's LiveDifficultyId)) @0x223CC3C-0x223CC84 (b__0 0x223C758), -1 when none was
        // given; ApplyController 0x223C164 -> DeliveryObject.DefaultSelectCellIdx. The last played live stands in for that
        // difficulty id (MvApp.LastLiveId); otherwise the first cell. The game's "music not found" popup (GetMusicNotFoundPopupTexts
        // @0x223CA1C) for a filtered-out last song is not ported.
        // CUSTOM (user 12-03): at the first song select of a run the last song of the previous run (MvSettings.LastLive)
        int last = MvApp.LastLiveId != 0 ? MvApp.LastLiveId : MvSettings.LastLive;
        var start = cells.FirstOrDefault(s => s.liveId == last) ?? cells.FirstOrDefault();
        Debug.Log("[UI] song select opens on live " + (start != null ? start.liveId : 0) + (MvApp.LastLiveId != 0 ? " (last played this run)" : last != 0 ? " (last song of the previous run)" : ""));
        StartCoroutine(EnterAfterLoading(start));   // LiveMusicSelectController.OnApply 0x222096C: StartCoroutine(scrollDeco.StartEntryAnim())
        UiTest.Attach(this);
    }

    void BuildList()
    {
        var sv = tree.Find("MusicScrollView");
        var cn = tree.Find("MusicScrollView/Viewport/Content");
        if (sv == null || cn == null) { Debug.LogError("[UI] no MusicScrollView/Viewport/Content"); return; }
        var old = sv.GetComponent<ScrollRect>(); if (old != null) Destroy(old);            // the carousel takes the input
        if (sv.GetComponent<Graphic>() == null) { var hit = sv.AddComponent<Image>(); hit.color = Color.clear; }   // drag anywhere on the list
        var content = (RectTransform)cn.transform;
        foreach (Transform c in content) Destroy(c.gameObject);
        // cells are placed relative to the viewport centre (carousel.md §5): content fills the viewport, pivot at its centre
        content.anchorMin = Vector2.zero; content.anchorMax = Vector2.one; content.sizeDelta = Vector2.zero; content.pivot = new Vector2(0.5f, 0.5f);
        content.anchoredPosition = Vector2.zero;

        car = sv.AddComponent<UiCarousel>();
        car.count = cells.Count;
        var cellScreen = UiBuilder.LoadScreen("LiveMusicSelectScrollCell");
        for (int i = 0; i < UiCarousel.Pool; i++)
        {
            GameObject cell; UiTree ct = null;
            if (cellScreen != null) { ct = UiBuilder.Build(cellScreen, content); cell = ct.root; }
            else
            {
                cell = new GameObject("Cell", typeof(RectTransform), typeof(Image));
                cell.transform.SetParent(content, false);
                var t = new GameObject("Title", typeof(RectTransform)).AddComponent<Text>(); t.transform.SetParent(cell.transform, false);
                t.font = UiBuilder.GetFont(null); t.color = Color.black; t.fontSize = 28;
            }
            // UpdateCellTransform 2778CD0: 530 x 104 (full content width x cellSize), pivot centre
            var crt = (RectTransform)cell.transform;
            crt.anchorMin = crt.anchorMax = crt.pivot = new Vector2(0.5f, 0.5f); crt.sizeDelta = new Vector2(530, UiCarousel.CellSize);
            if (ct != null)
            {
                foreach (var n in new[] { "New", "TrophyContainer", "RemainCount", "Campaign", "Lock", "Grayout" })   // no offline state
                { var g = ct.Find(n); if (g != null) g.SetActive(false); }
                var sa = ct.Find("SlideAnimContainer"); var an = sa != null ? sa.GetComponent<Animator>() : null; if (an != null) slideAnim[cell] = an;
                var sc = ct.Find("SlideAnimContainer/ScaleAnimContainer"); an = sc != null ? sc.GetComponent<Animator>() : null; if (an != null) scaleAnim[cell] = an;
            }
            int slotIdx = i;
            var btn = cell.GetComponent<Button>() ?? UiBuilder.NoTint(cell.AddComponent<Button>());
            if (btn.targetGraphic == null) btn.targetGraphic = cell.GetComponentInChildren<Graphic>();
            btn.onClick.AddListener(() => car.Tap(slotIdx));                                   // ChangeSelectCellOrAdjust
            slotGo[i] = cell; slotTree[i] = ct; car.slot[i] = crt;
        }
        car.bind = Bind;
        // LiveMusicSelectScroll.OnSelect 0x25CA140 -> controller OnSelect 0x22226D8: only Sound.Play(cellSelectedSoundCueVO 0x1A0)
        // while isSelectedSeEnable; the tick SE is not ported (no UI SE). The panel waits for OnAdjustCell.
        car.onSelect = idx => { };
        car.onDeselect = () => { if (inputBlocker != null) inputBlocker.SetActive(true); };   // OnDeselect 0x25CA1C0 -> 0x2222778
        car.onAdjustComplete = OnAdjustComplete;
    }

    // ProductCellBase rebind for a pooled cell (LiveMusicSelectScrollCell apply)
    void Bind(int slotIdx, int dataIdx)
    {
        var s = cells[dataIdx]; var ct = slotTree[slotIdx]; var cell = slotGo[slotIdx];
        if (slotSong[slotIdx] == s) return; slotSong[slotIdx] = s;
        if (ct == null) { var t0 = cell.GetComponentInChildren<Text>(true); if (t0 != null) t0.text = s.name; return; }
        var title = FirstText(ct, "Title"); if (title != null) title.text = s.name;
        // CellVO tags: Is2dOnly -> 2DTag, IsMovieLive -> MovieTag (m_dic 200017), IsIllustLive -> IllustTag (200042)
        var tm = ct.Find("TagContainer/MovieTag"); if (tm != null) { tm.SetActive(s.IsMovie); SetLabel(tm, UiStrings.Dic(200017)); }
        var t2 = ct.Find("TagContainer/2DTag"); if (t2 != null) { t2.SetActive(s.is2dOnly); SetLabel(t2, "2D"); }
        // our own tags, made from the 2D tag: ARCADE = the arcade version is there (Arcade/<live id>; the arcade-only songs on a
        // borrowed stage have only this one), MV = SIFAS has its own 3D MV of the song
        if (t2 != null && !MvSettings.OriginalUi)   // custom tags: not in the game-exact UI
        {
            TagLike(t2, "ArcadeTag", "ARCADE", 84f).SetActive(s.HasArcade);
            TagLike(t2, "SifasMvTag", "MV", 56f).SetActive(s.HasMv && !s.arcadeOnly && !s.is2dOnly);
        }
        var ti = ct.Find("TagContainer/IllustTag"); if (ti != null) ti.SetActive(false);
        var jk = ct.Find("Jacket"); if (jk != null) SetJacket(jk, s);
        // UpdateCellColor @0x25CC020: gradients off, Deco3 hidden, deco1 = Dark, deco2 = Light, title outline = Title
        // (CellVO.Colors = m_member_group music_select_dark/light/title_color of m_live.member_group)
        // A pooled cell is rebound to other songs: a song without "colors" gets the prefab's look back (recorded the first time
        // the cell is bound), not the previous song's colours.
        var col = s.raw.O("colors");
        var d3 = ct.Find("Base/Deco3");
        if (d3 != null) { bool on; if (!prefabActive.TryGetValue(d3, out on)) prefabActive[d3] = on = d3.activeSelf; d3.SetActive(col == null && on); }
        var d1 = ct.Get<Image>("Base/Deco1"); if (d1 != null) { var c0 = PrefabColor(d1, d1.color); d1.color = col != null ? Rgba(col.L("dark")) : c0; }
        var d2 = ct.Get<Image>("Base/Deco2"); if (d2 != null) { var c0 = PrefabColor(d2, d2.color); d2.color = col != null ? Rgba(col.L("light")) : c0; }
        var tl = ct.Find("Title"); var ol = tl != null ? tl.GetComponent<UiProductOutline>() : null;
        if (ol != null) { var c0 = PrefabColor(ol, ol.effectColor); ol.effectColor = col != null ? Rgba(col.L("title")) : c0; }
    }
    readonly Dictionary<GameObject, bool> prefabActive = new Dictionary<GameObject, bool>();
    readonly Dictionary<Object, Color> prefabColor = new Dictionary<Object, Color>();
    Color PrefabColor(Object k, Color now) { Color c; if (!prefabColor.TryGetValue(k, out c)) prefabColor[k] = c = now; return c; }

    static Color Rgba(List<object> l)
    {
        return l != null && l.Count == 4 ? new Color((float)(double)l[0], (float)(double)l[1], (float)(double)l[2], (float)(double)l[3]) : Color.white;
    }

    // a copy of the 2D tag (same sprite and text style) with its own label, made once per pooled cell
    static GameObject TagLike(GameObject src, string name, string label, float width)
    {
        var parent = src.transform.parent; var tr = parent.Find(name);
        if (tr == null)
        {
            var g = Instantiate(src, parent, false); g.name = name;
            var rt = g.GetComponent<RectTransform>(); if (rt != null) rt.sizeDelta = new Vector2(width, rt.sizeDelta.y);
            SetLabel(g, label); tr = g.transform;
        }
        return tr.gameObject;
    }

    static void SetLabel(GameObject g, string text) { if (text == null) return; foreach (var t in g.GetComponentsInChildren<Text>(true)) t.text = text; }

    static Text FirstText(UiTree t, string name) { var g = t.Find(name); return g != null ? (g.GetComponent<Text>() ?? g.GetComponentInChildren<Text>(true)) : null; }

    static void SetJacket(GameObject g, Song s)
    {
        var tex = string.IsNullOrEmpty(s.jacket) ? null : UiBuilder.LoadTexture(Path.Combine(MvApp.UiDataDir, s.jacket));
        var ri = g.GetComponent<RawImage>() ?? g.GetComponentInChildren<RawImage>(true);
        // no jacket (an ArcadeMV folder without jacket.jpg, a missing file): clear it, else a reused cell and the info panel
        // kept the jacket of the song shown there before
        if (tex == null) { if (ri != null) { ri.texture = null; ri.enabled = false; } return; }
        if (ri == null && g.GetComponent<Graphic>() == null) ri = g.AddComponent<RawImage>();
        if (ri != null) { ri.texture = tex; ri.color = Color.white; ri.enabled = true; }
    }

    // LiveMusicSelectController.OnAdjustCell 0x2221CE4 (a cell): reached only after a snap / jump (OnAdjustComplete 0x25C9F88)
    // or a list apply, never per cell during a scroll. noteInputBlocker off (@0x2221D5C), currentSelectedCellVO = cell
    // (@0x2221D7C), difficultyInfo.Apply (@0x2221DE4), SwitchDecideAndMvBtnStatus (@0x2221E3C), Sound.Play(chorus) with no
    // same-cue check (@0x2221EA8): re-adjusting the same song restarts its preview.
    void OnAdjustCell(Song s)
    {
        if (inputBlocker != null) inputBlocker.SetActive(false);
        // DifficultyInfo.OnApply 2226FD4: the page curl only when First(dict).Value.Id != currentFirstLiveDifficultyId
        // (b.eq @0x22270BC skips 0x22270C0-0x2227154); bake the old panel, restart nextPage
        if (s != selected && curl != null) curl.Apply();
        selected = s; MvApp.LastLiveId = s.liveId; MvSettings.LastLive = s.liveId;
        current = s;
        foreach (var n in InfoContainers) { var cg = Group(n); cg.alpha = 1; }   // DifficultyInfo.OnApply @0x2227188-0x22271DC: always, curl or not
        SetActive("Info/LiveDetailBtn", true);   // SwitchDecideAndMvBtnStatus 0x222240C: on for any cell (tap = OnLiveInfoDetail -> PopupLiveDetail)
        // MusicInfo: jacket + title + stage image of the decided cell
        var info = tree.Find("Info/MusicInfo");
        if (info != null)
        {
            var title = info.GetComponentsInChildren<Text>(true).FirstOrDefault(t => t.name.Contains("Title") || t.name.Contains("Name"));
            if (title != null) title.text = s.name;
            var jc = tree.Find("JacketContainer/Jacket/Jacket");
            if (jc != null) SetJacket(jc, s);
            // CUSTOM (night_c, user 2026-12-02): an arcade-only song names and shows the stage its deck opens on: its arcade stage
            // (ArcStageOfPanel) rather than "SIFAS stage borrowed from <donor>", which stays only when it plays the borrowed stage
            // (user 12-08: a song without its own arcade stage shows its random pick, MvDeckUi.RandomArcStageOf, which the deck
            // then opens on; "" only remains for an old caller: the text says random and no stage image shows)
            var arcPanel = ArcStageOfPanel(s); var arcRandom = arcPanel == ""; var arcSt = arcRandom ? null : arcPanel;
            var au = tree.Find("MusicInfo/MusicInfo/Author"); if (au != null) { var t = au.GetComponent<Text>(); if (t != null) t.text = AuthorLine(s, arcSt, arcRandom); }
            // stage image: the deck screen's initial stage (last m_live_mv position; an arcade stage: its thumb.png)
            var st = tree.Find("StageImageContainer/StageImage/StageImage");
            var last = s.mvs.Where(m => m.S("kind") != "video").OrderBy(m => m.N("position")).LastOrDefault();
            var ri = st != null ? st.GetComponent<RawImage>() : null;
            var lastThumb = StageThumb(last);
            var thumbFile = arcRandom ? null : arcSt != null ? UiDeckPopups.ArcStageThumb(arcSt) : lastThumb != null ? Path.Combine(MvApp.UiDataDir, lastThumb) : null;
            if (ri != null) { var tex = thumbFile != null && File.Exists(thumbFile) ? UiBuilder.LoadTexture(thumbFile) : null; ri.texture = tex; ri.enabled = tex != null; }
            if (s.arcadeOnly) Debug.Log("[UI] song panel live " + s.liveId + ": " + (arcRandom ? "random arcade stage (picked by the deck)" : arcSt != null ? "arcade stage " + arcSt + " (" + UiDeckPopups.ArcStageName(arcSt) + ")" : "borrowed stage (" + (s.raw.S("copyright") ?? "") + ")"));
            foreach (var al in new[] { "JacketContainer/Jacket/AsyncLoading", "StageImageContainer/StageImage/AsyncLoading" }) { var g = tree.Find(al); if (g != null) g.SetActive(false); }
        }
        // SwitchDecideAndMvBtnStatus 0x2221F38 (w2 = HasDownloaded 0x20AD000 @0x2221E2C): disabled = IsExtra || (Is2dOnly &&
        // !IsMovieLive), nothing else (the port's former "no MV rows" term is gone: no such check in the game, and every song of
        // songs.json that the rule enables has MV rows; the Video click still refuses a song without one).
        // enableMvBtn (0xD8) active = !disabled (@0x22223A0-0x22223B0, independent of the download), Clickable (vtable +0x278)
        // = hasDownloaded && LockMessage == null (@0x22223B8-0x22223FC; no lock offline); mvDownLoad (0xE0) = !disabled && !hasDownloaded (@0x2222328-0x222233C), a
        // balloon drawn over the Video button (later sibling); disableMvBtn (0xE8) = disabled.
        // CUSTOM (UiSongPlayer): another song stops the 2D song player; the same song keeps it (no preview over it)
        if (songPlayer != null && songPlayer.Active && songPlayer.Song != s) songPlayer.Stop();
        ApplyMvButtons(s);
        if (songPlayer == null || !songPlayer.Active) PlayPreview(s);
    }

    // CUSTOM (player choice, off with -originalui): the Video button stays clickable for a song with no downloaded MV, so the
    // deck screen can download it (the game's way, DecideBtn "Download Song" in the live flow, is not ported). The balloon
    // (MvBtnDownload) keeps the game rule.
    static bool OpenUndownloaded { get { return !MvSettings.OriginalUi && MvApp.Downloads != null; } }

    void ApplyMvButtons(Song s)
    {
        bool disabled = s.isExtra || (s.is2dOnly && !s.IsMovie);
        bool downloaded = !disabled && s.AnyDownloaded;
        SetActive("EnableMvBtn", !disabled);
        SetClickable("EnableMvBtn", downloaded || (!disabled && OpenUndownloaded));
        SetActive("MvBtnDownload", !disabled && !downloaded);
        SetActive("DisableMvBtn", disabled);
        if (disabled)
        {   // disableMvButtonText @0xF0: Is2dOnly -> Get2dOnlyMvButtonText 0x20ADDFC (m_dic 200003), else IsExtra ->
            // GetExtraMvButtonText 0x20ADE7C (200004); an Extra 2D-only song gets the 2D text (@0x2221F68-0x2221F84, 0x2222264)
            var lb = tree.Find("DisableMvBtn/Label"); var lt = lb != null ? lb.GetComponent<Text>() : null;
            if (lt != null) lt.text = UiStrings.Dic(s.is2dOnly ? 200003 : s.isExtra ? 200004 : 200003) ?? "This song has no video.";
        }
        ApplyPlayCount(s);
        ApplySongDlButtons(s, disabled);
        ApplyPlaySong(s);
    }

    // CUSTOM (off with -originalui or without a download index): a 2D-only song (no video in the game, and not one the arcade
    // has: only 3 of the 94 are in the arcade, ported as arcade songs) gets "Play Song" right of the disabled Video button:
    // the full song (mvs/<live>_audio, downloaded on the first play), played right here by UiSongPlayer (user 2026-11-21: no
    // loading screen, a progress bar with seek, and Stop); it used to open the movie player's audio mode.
    Button playSong, pauseSong;
    UiSongPlayer songPlayer;
    static bool CanPlaySong(Song s) { return s != null && s.is2dOnly && !s.IsMovie && !MvSettings.OriginalUi && MvApp.Downloads != null; }
    void ApplyPlaySong(Song s)
    {
        if (!CanPlaySong(s)) { if (playSong != null) playSong.gameObject.SetActive(false); if (pauseSong != null) pauseSong.gameObject.SetActive(false); return; }
        if (playSong == null)
        {
            playSong = SongButton("CustomPlaySong", "Play Song", 0, () => { if (current != null) PlaySong(current); });
            if (playSong == null) return;
        }
        playSong.gameObject.SetActive(true);
        const float w = 170f;
        bool playing = songPlayer != null && songPlayer.Active && songPlayer.Song == (current ?? s);
        SetSongButton(playSong, w, playing ? "Stop Song" : UiSongDownloads.SongOnDisk(current ?? s) ? "Play Song" : "Get Song");
        PlaceRightOf("DisableMvBtn", playSong, 0, w);
        // user 2026-11-24: a Pause button next to Stop Song while the song plays (Space did it already); reads Resume when paused
        if (pauseSong == null) pauseSong = SongButton("CustomPauseSong", "Pause", 0, () => { if (songPlayer != null) songPlayer.TogglePause(); });
        if (pauseSong != null)
        {
            pauseSong.gameObject.SetActive(playing);
            SetSongButton(pauseSong, 130f, songPlayer != null && songPlayer.Paused ? "Resume" : "Pause");
            // right after Stop Song (14 apart, as the other buttons); 130 wide so it stays inside the panel
            var prt = (RectTransform)playSong.transform; var qrt = (RectTransform)pauseSong.transform;
            qrt.anchorMin = prt.anchorMin; qrt.anchorMax = prt.anchorMax; qrt.pivot = prt.pivot;
            qrt.anchoredPosition = prt.anchoredPosition + new Vector2((1f - prt.pivot.x) * prt.sizeDelta.x + 14f + qrt.pivot.x * 130f, 0f);
        }
    }
    public void PlaySong(Song s)
    {
        if (!CanPlaySong(s)) return;
        if (songPlayer != null && songPlayer.Active && songPlayer.Song == s) { songPlayer.Stop(); PlayPreview(s); return; }   // "Stop Song"
        if (UiSongDownloads.SongOnDisk(s)) { PlaySongHere(s); return; }
        UiSongDownloads.DownloadSong(s, () => { RefreshMvButtons(); if (UiSongDownloads.SongOnDisk(s) && current == s) PlaySongHere(s); });
    }
    void PlaySongHere(Song s)
    {
        var wav = UiSongPlayer.WavOf(UiSongDownloads.SongDir(s));
        var lg = tree.Find("DisableMvBtn"); var left = lg != null ? lg.transform as RectTransform : null;
        if (wav == null || left == null || playSong == null) { Debug.LogWarning("[UI] play song " + s.liveId + ": no audio file or buttons"); return; }
        if (songPlayer == null)
        {
            songPlayer = UiSongPlayer.Create(gameObject); songPlayer.onChanged = () => { if (current != null) ApplyPlaySong(current); };
            songPlayer.onFinished = () => { if (current != null) PlayPreview(current); };   // as "Stop Song": the preview again
        }
        StopPreview();
        Debug.Log("[UI] play song " + s.liveId + " here (" + Path.GetFileName(wav) + ")");
        songPlayer.Play(s, wav, left, (RectTransform)playSong.transform);
    }
    // TEST (UiTest playsong / songseek:<0-1>): the button, and a click on the bar
    public void TestPlaySong() { if (current != null) PlaySong(current); }
    public void TestSongSeek(float f) { if (songPlayer != null) songPlayer.Seek(f); }
    public void TestSongPause() { if (songPlayer != null) songPlayer.TogglePause(); }

    // CUSTOM (off with -originalui or without a download index): "Download" (the song's 3D MV stages not on disk) and "Delete"
    // (the stages on disk) left of the Video button; UiSongDownloads does the work, then the Video button state follows.
    Button songDl, songDel;
    void ApplySongDlButtons(Song s, bool disabled)
    {
        if (MvSettings.OriginalUi || MvApp.Downloads == null) return;
        if (songDl == null)
        {
            songDl = SongButton("CustomSongDownload", "Download", 0, () => { if (current != null) UiSongDownloads.Download(current, RefreshMvButtons); });
            songDel = SongButton("CustomSongDelete", "Delete", 1, () => { if (current != null) UiSongDownloads.Delete(current, this, RefreshMvButtons); });
            if (songDl == null) return;
        }
        int miss = disabled ? 0 : UiSongDownloads.Missing(s).Count, have = disabled ? 0 : UiSongDownloads.Present(s).Count, total = miss + have;
        bool dl = miss > 0, del = have > 0;
        songDl.gameObject.SetActive(dl); songDel.gameObject.SetActive(del);
        // right of the Video button: the info panel has room for only one button left of it, and a partly downloaded song
        // shows both (left of Video the second one slid under the song list: Angelic Angel with 1 of 3 stages, 2026-11-18).
        // The label says how many stages each one covers when both show.
        const float w = 150f;
        SetSongButton(songDl, w, dl && del ? "Get " + miss + "/" + total : "Download");
        SetSongButton(songDel, w, dl && del ? "Delete " + have : "Delete");
        PlaceRightOfVideo(songDl, 0, w); PlaceRightOfVideo(songDel, dl ? 1 : 0, w);
    }

    // left edge 14 px right of the Video button's visible right edge (its world corners)
    void PlaceRightOfVideo(Button b, int slot, float w) { PlaceRightOf("EnableMvBtn", b, slot, w); }
    void PlaceRightOf(string refName, Button b, int slot, float w)
    {
        var btn = tree.Find(refName); if (btn == null || b == null) return;
        var c = new Vector3[4]; ((RectTransform)btn.transform).GetWorldCorners(c);
        var parent = (RectTransform)b.transform.parent;
        var right = parent.InverseTransformPoint((c[2] + c[3]) * 0.5f);
        var rt = (RectTransform)b.transform; rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f); rt.pivot = new Vector2(0f, 0.5f);
        rt.anchoredPosition = new Vector2(right.x - parent.rect.center.x + 14 + slot * (w + 14), right.y - parent.rect.center.y);
    }

    static void SetSongButton(Button b, float w, string label)
    {
        ((RectTransform)b.transform).sizeDelta = new Vector2(w, 52);
        var t = b.GetComponentInChildren<Text>(true); if (t != null) t.text = label;
    }

    Button SongButton(string name, string label, int slot, System.Action onClick)
    {
        var btn = tree.Find("EnableMvBtn"); if (btn == null) return null;
        var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
        go.transform.SetParent(btn.transform.parent, false);
        var b = (RectTransform)btn.transform; var rt = (RectTransform)go.transform;
        rt.anchorMin = b.anchorMin; rt.anchorMax = b.anchorMax; rt.pivot = new Vector2(1f, 0.5f); rt.sizeDelta = new Vector2(150, 52);
        rt.anchoredPosition = b.anchoredPosition + new Vector2(-b.pivot.x * b.rect.width - 14 - slot * 164, (0.5f - b.pivot.y) * b.rect.height);   // left of the Video button
        var img = go.GetComponent<Image>(); img.sprite = UiBuilder.GetSprite("ui_livepreparation_btn_01"); if (img.sprite == null) img.color = new Color(1, 1, 1, 0.95f);
        var bt = UiBuilder.NoTint(go.GetComponent<Button>()); bt.targetGraphic = img;
        var t = new GameObject("Label", typeof(RectTransform)).AddComponent<Text>();
        t.transform.SetParent(go.transform, false);
        var trt = (RectTransform)t.transform; trt.anchorMin = Vector2.zero; trt.anchorMax = Vector2.one; trt.sizeDelta = Vector2.zero;
        t.font = UiBuilder.GetFont("FOT-SkipStd-B"); t.fontSize = 20; t.alignment = TextAnchor.MiddleCenter; t.raycastTarget = false;
        t.color = new Color(0.235f, 0.235f, 0.302f); t.text = label;
        bt.onClick.AddListener(() => { if (!UiSongDownloads.Busy && filterPopup == null && UiSubmitLock.TryLock()) onClick(); });
        return bt;
    }

    // CUSTOM: the empty filter result (OnAdjustCellNull) hides the per-song extras; the next OnAdjustCell shows them again
    void HideSongExtras()
    {
        if (songDl != null) songDl.gameObject.SetActive(false);
        if (songDel != null) songDel.gameObject.SetActive(false);
        if (playSong != null) playSong.gameObject.SetActive(false);
        if (songPlayer != null) songPlayer.Stop();
        if (playCount != null) playCount.text = "";
    }

    // TEST (UiTest songdl / songdel): the per-song buttons
    public void TestSongDownload() { if (current != null) UiSongDownloads.Download(current, RefreshMvButtons); }
    public void TestSongDelete() { if (current != null) UiSongDownloads.Delete(current, this, RefreshMvButtons); }

    // CUSTOM 4.6 (off with -originalui): "Played N times" above the Video button, left-aligned with it (MvSettings.PlayCountOf:
    // MVs played to the end). Right of it are the per-song Download / Delete buttons.
    Text playCount;
    void ApplyPlayCount(Song s)
    {
        if (MvSettings.OriginalUi) return;
        if (playCount == null)
        {
            var btn = tree.Find("EnableMvBtn"); if (btn == null) return;
            playCount = new GameObject("CustomPlayCount", typeof(RectTransform)).AddComponent<Text>();
            playCount.transform.SetParent(btn.transform.parent, false);
            var b = (RectTransform)btn.transform; var rt = (RectTransform)playCount.transform;
            rt.anchorMin = b.anchorMin; rt.anchorMax = b.anchorMax; rt.pivot = new Vector2(0f, 0.5f);
            rt.anchoredPosition = b.anchoredPosition + new Vector2(-b.pivot.x * b.rect.width + 4, (1f - b.pivot.y) * b.rect.height + 16);   // above the button
            rt.sizeDelta = new Vector2(220, 24);
            playCount.font = UiBuilder.GetFont("FOT-SkipStd-B"); playCount.fontSize = 17; playCount.alignment = TextAnchor.MiddleLeft; playCount.raycastTarget = false;
            playCount.color = new Color(0.4f, 0.4f, 0.45f); playCount.horizontalOverflow = HorizontalWrapMode.Overflow;
        }
        int n = s.HasMv ? MvSettings.PlayCountOf(s.liveId) : 0;
        playCount.text = n > 0 ? "Played " + n + (n == 1 ? " time" : " times") : "";
    }

    // ---- CUSTOM download manager (UiDownloadManager; -originalui hides its button) ----
    UiDownloadsButton downloadsButton;
    public void OpenDownloads()
    {
        if (UiLoading.Busy || filterPopup != null || UiLiveDetailPopup.Current != null || GetComponent<MvDeckUi>() != null) return;
        UiDownloadManager.Open(RefreshMvButtons);
    }

    // ---- CUSTOM player settings (UiSettingsPopup; -originalui hides its button) ----
    UiSettingsButton settingsButton;
    // ---- CUSTOM song search (UiSongSearch): re-run the stored filter/sort, then the text match, and switch the list like a
    // filter change ----
    UiSongSearch search;
    // false: not now (a popup, a loading screen or the deck is up); the search box tries again shortly
    bool OnSearchChanged()
    {
        if (filterPopup != null || UiLoading.Busy || GetComponent<MvDeckUi>() != null) return false;
        StartCoroutine(StartSwitchMusicScroll(UiSongSearch.Apply(filter.Apply(BasicCells()))));
        return true;
    }
    public void OpenSettings()
    {
        if (UiLoading.Busy || filterPopup != null || UiLiveDetailPopup.Current != null || GetComponent<MvDeckUi>() != null) return;
        UiSettingsPopup.Open();
    }
    // ---- CUSTOM showcase (Showcase.cs): the outfit popup, then every MV on disk of the current list in random order ----
    // Its button is a copy of the game's Jump button in the side column, one step above Jump (the Jump -> Sort distance);
    // the top bar has no room left. Hidden with -originalui.
    void SetupShowcaseButton()
    {
        if (MvSettings.OriginalUi) return;
        var jump = tree.Find("JumpBtn"); var sort = tree.Find("SortBtn"); if (jump == null || sort == null) return;
        var go = Instantiate(jump, jump.transform.parent); go.name = "ShowcaseBtn";
        go.transform.position = jump.transform.position - (sort.transform.position - jump.transform.position);   // one step above Jump
        foreach (var t in go.GetComponentsInChildren<Text>(true))
        {
            t.text = "Showcase"; t.resizeTextForBestFit = true; t.resizeTextMaxSize = t.fontSize; t.resizeTextMinSize = Mathf.Max(8, t.fontSize / 2);
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
        }
        var b = go.GetComponent<Button>();   // as UiTree.OnClick: no tint, no keyboard navigation (Enter would reopen the popup)
        if (b == null) { b = go.AddComponent<Button>(); b.transition = Selectable.Transition.None; b.navigation = new Navigation { mode = Navigation.Mode.None }; }
        b.onClick.AddListener(() => { if (UiSubmitLock.TryLock()) OpenShowcase(); });
    }
    public void OpenShowcase()
    {
        if (UiLoading.Busy || filterPopup != null || UiLiveDetailPopup.Current != null || GetComponent<MvDeckUi>() != null) return;
        UiSettingsPopup.OpenShowcase(StartShowcase);
    }
    // TEST (UiTest showcase): start at once with the stored outfit choice
    public void StartShowcase()
    {
        if (UiLoading.Busy || GetComponent<MvDeckUi>() != null) return;
        if (Showcase.Start(cells)) { StopPreview(); if (songPlayer != null) songPlayer.Stop(); }   // the 2D song too, not only the preview
        else UiMessagePopup.Show("Showcase", "No MV of the current list is on disk.", "OK", null, null, null);
    }

    // TEST (UiTest scdry): the showcase's random choices over the current list, nothing played
    public void TestShowcaseDry(int starts, int picks) { Showcase.TestDry(cells, starts, picks); }

    // TEST (UiTest fnone): show the unfiltered Basic list for this session without touching the stored filter
    public void TestUnfiltered() { StartCoroutine(StartSwitchMusicScroll(BasicCells())); }

    // after a delete: the Video button / balloon of the selected song follow the files again (AnyDownloaded)
    public void RefreshMvButtons() { if (current != null) ApplyMvButtons(current); }

    void SetActive(string n, bool on) { var g = tree.Find(n); if (g != null) g.SetActive(on); }

    // m_live.chorus_bgm_path (music_XXXX_SABI) preview on the Bgm player, when its audio has been fetched
    // (library/win/lib/audio/<path>.wav). LiveMusicSelectController.OnAdjustCell 0x2221CE4 -> Sound.Play(chorus), no same-cue
    // check (snapping back restarts it). Bgm fader (InitializePlayers 0x24E0264, CrossFadeBgm(500) 0x24DE8D0): the new cue fades in
    // over 500 ms while the old one is released over 500 ms; Stop releases over 500 ms. Looping comes from the waveform (no
    // SetLoop on these paths): every cached _SABI AWB (data/packs, 219 sheets) has an HCA 'loop' chunk covering the whole
    // file (start sample 0, end = sample count; music_1055_SABI ends 320 samples early), so the whole-file loop matches.
    // The ACB WaveformTable LoopFlag was not read (ACB packs not cached). library/ui_probe/preview_back.md 1.
    AudioSource previewOld;
    internal void StopPreview() { if (preview != null && preview.isPlaying) Debug.Log("[UI] preview stopped at " + preview.time.ToString("F1") + " s"); previewSong = null; if (previewCo != null) { StopCoroutine(previewCo); previewCo = null; } DropPreviewReq(); if (preview != null && preview.isPlaying) SwapPreview(); }
    // A-18: the preview's load request is disposed once read and aborted when StopPreview cancels the load; a preview clip
    // is destroyed when its source is reused (and both with song select)
    AudioLoad previewReq;
    void DropPreviewReq() { if (previewReq == null) return; previewReq.Dispose(); previewReq = null; }
    static void DropClip(AudioSource a) { if (a == null) return; a.Stop(); var c = a.clip; a.clip = null; if (c != null) Destroy(c); }
    void OnDestroy() { DropPreviewReq(); DropClip(preview); DropClip(previewOld); }
    void SwapPreview()
    {
        var old = preview; preview = previewOld; previewOld = old;
        DropClip(preview);
        if (old.isPlaying) StartCoroutine(Fade(old, old.volume, 0f, 0.5f, true));
    }
    // to < 0: fade in to the menu volume, read every frame (CUSTOM: a slider move during the fade is kept)
    System.Collections.IEnumerator Fade(AudioSource a, float from, float to, float dur, bool stop)
    {
        var clip = a.clip; float t = 0;
        while (t < dur && a.clip == clip) { t += Time.unscaledDeltaTime; a.volume = Mathf.Lerp(from, to < 0 ? MvSettings.MenuVolume : to, Mathf.Clamp01(t / dur)); yield return null; }
        if (stop && a.clip == clip) { a.Stop(); a.volume = 1f; }
    }
    Song previewSong;   // the song whose preview is playing: back from its deck, it goes on instead of restarting
    void PlayPreview(Song s)
    {
        if (s == previewSong && (previewCo != null || (preview != null && preview.isPlaying))) return;
        StopPreview();
        if (string.IsNullOrEmpty(s.chorus) || Arg("-nomusic") != null) return;
        var wav = SifasDownload.AudioPaths.Resolve(Path.Combine(Path.Combine(Path.Combine(Path.Combine(MvApp.LibraryDir, "win"), "lib"), "audio"), s.chorus + ".wav"));   // <sheet>.awb / arcade chorus.json
        if (wav == null) return;
        previewSong = s;
        if (previewCo != null) StopCoroutine(previewCo);
        previewCo = StartCoroutine(LoadPreview(wav));
    }

    System.Collections.IEnumerator LoadPreview(string wav)
    {
        DropPreviewReq();
        var req = previewReq = AudioLoad.Start(wav);
        while (!req.isDone) yield return null;
        var clip = req.Clip();   // registered with AudioDeviceWatch (reloaded after an audio reset)
        DropPreviewReq();
        Debug.Log("[UI] preview " + Path.GetFileName(wav) + (clip != null ? " " + clip.length.ToString("F1") + " s" : " failed"));
        previewCo = null;   // loaded (or failed): PlayPreview's "already loading" test must not hold this song for good
        if (clip == null) previewSong = null;   // a failed load is retried the next time the song is picked
        if (clip != null) { DropClip(preview); preview.clip = clip; preview.volume = 0f; preview.Play(); StartCoroutine(Fade(preview, 0f, -1f, 0.5f, false)); }   // to the menu volume (CUSTOM; 1 with -originalui, as before)
    }

    // CUSTOM: the settings popup's Menu music slider, heard at once on the playing preview
    public void ApplyMenuVolume() { if (preview != null && preview.isPlaying) preview.volume = MvSettings.MenuVolume; }

    // ---- LiveMusicSelectJumpGroup (library/ui_probe/select_buttons.md 3) ----
    static readonly KeyValuePair<string, int>[] JumpGroups = { new KeyValuePair<string, int>("Muse", 1), new KeyValuePair<string, int>("Aqours", 2), new KeyValuePair<string, int>("Niji", 3) };
    const float JumpTweenDuration = 0.11f;   // tweenDuration 0x60 (serialized)
    GameObject jumpBase; RectTransform jumpSheet; bool jumpOpened, jumpTweening;

    // Setup 0x25C849C: Muse/Aqours/Niji -> OnClickJumpButton(1/2/3), Base -> Close; Base inactive, sheet at closedScale (0,0)
    // OnApply 0x25C8768: logos AsyncImage <- MemberGroupMaster.LogoImageSmallAssetPath (same files as the filter's 12_1..12_3)
    void SetupJumpGroup()
    {
        foreach (var kv in JumpGroups)
        {
            int grp = kv.Value; string p = "JumpGroupSheet/VerticalLayout/" + kv.Key;
            tree.OnClick(p, () => { if (UiSubmitLock.TryLock()) OnClickJumpButton(grp); });
            var logo = tree.Get<RawImage>(p + "/RawImage");
            if (logo != null) logo.texture = UiBuilder.LoadTexture(Path.Combine(Path.Combine(MvApp.UiDataDir, "filter"), "12_" + grp + ".png"));
        }
        jumpBase = tree.Find("JumpGroupArea/Base");
        if (jumpBase != null)
        {
            if (jumpBase.GetComponent<Graphic>() == null) jumpBase.AddComponent<UiRaycastArea>();   // RaycastArea (normally added by the builder)
            tree.OnClick("JumpGroupArea/Base", CloseJump);
            jumpBase.SetActive(false);
        }
        var sheet = tree.Find("JumpGroupSheet");
        if (sheet != null) { sheet.SetActive(true); jumpSheet = (RectTransform)sheet.transform; jumpSheet.localScale = Vector3.zero; }
        // OnApply: jumpButtonLabel (0x140, JumpBtn/JumpLabel).SetText(LiveMusicSelectDM.GetJumpButtonText 0x20ADEFC = m_dic 200044)
        tree.SetText("JumpBtn/JumpLabel", UiStrings.Dic(200044) ?? "Jump");
        tree.OnClick("JumpBtn", () => { if (UiSubmitLock.TryLock()) OpenJump(); });   // controller Setup: jumpButton (0x138) -> jumpGroup.Open
    }

    // Open 0x25C8A8C: no-op while tweening or open; Base on, closedScale -> openedScale over tweenDuration
    void OpenJump()
    {
        if (jumpTweening || jumpOpened || jumpSheet == null) return;
        if (jumpBase != null) jumpBase.SetActive(true);
        jumpOpened = true; StartCoroutine(JumpTween(Vector3.zero, Vector3.one));
    }

    // Close 0x25C8BE0: no-op while tweening or closed; current scale -> closedScale, Base off
    void CloseJump()
    {
        if (jumpTweening || !jumpOpened || jumpSheet == null) return;
        if (jumpBase != null) jumpBase.SetActive(false);
        jumpOpened = false; StartCoroutine(JumpTween(jumpSheet.localScale, Vector3.zero));
    }

    // OnUpdate 0x25C8DA8 / OnComplete 0x25C8EE0; TweenBase ctor 0x420AA4C leaves motionType 0 = Linear
    System.Collections.IEnumerator JumpTween(Vector3 a, Vector3 b)
    {
        jumpTweening = true;
        for (float t = 0; t < JumpTweenDuration; t += Time.deltaTime) { jumpSheet.localScale = Vector3.Lerp(a, b, t / JumpTweenDuration); yield return null; }
        jumpSheet.localScale = b; jumpTweening = false;
    }

    // OnClickJumpButton 0x25C9020: Close, then the callback (JumpToGroupFirst)
    void OnClickJumpButton(int group) { CloseJump(); JumpTo(group); }

    // JumpToGroupFirst 0x222443C: the first cell of currentCellVOs with that group, unless it is currentSelectedCellVO
    // (ldr x8,[x19,#0x158] @0x2224500)
    void JumpTo(int group)
    {
        var s = cells.FirstOrDefault(x => x.group == group);
        if (s != null && s != current) JumpToSong(s);
    }

    // GetBasic 0x20A7800: LiveDifficultyMaster 'WHERE unlock_pattern NOT IN (?, ?)' = (9, 8) @0x20A799C, b__20_0 0x25E17CC
    // type < 35, b__1 0x25E3B84 unlock not in {3,5,6,7,8,10} (InitializeArray @0x20A787C), ORDER BY live_id, GroupBy live_id.
    // songs.json category "basic" marks exactly those lives (scripts/uidata.py); the movie lives 92997-92999 have only a
    // StoryOnly (9) difficulty, so the song select does not list them. Input order of FilterAndSort (ties of the name sort keep it).
    static List<Song> BasicCells() { return Songs.Where(s => s.raw.S("category") == "basic").OrderBy(s => s.liveId).ToList(); }

    // ---- filter / sort (library/ui_probe/song_filter.md 1.2, 3) ----
    void SetupSortButton()
    {
        tree.OnClick("SortBtn", () => { if (UiSubmitLock.TryLock()) OnSortBtn(); });
        UpdateSortButton();
    }

    // GetFilterSorterButtonSprite 0x2221800: sortBtnSprites[IsFilterSorterDefault ? 0 : 1] on SortBtn/ButtonBase
    void UpdateSortButton()
    {
        var im = tree.Get<Image>("SortBtn/ButtonBase");
        var sp = UiBuilder.GetSprite(filter.IsFilterSorterDefault ? "ui_livepreparation_btn_01" : "ui_livepreparation_btn_02");
        if (im != null && sp != null) im.sprite = sp;
    }

    // TEST: what the EventSystem hits at the centre of a node
    public void HitGrid(string path)
    {
        var g = tree.Find(path); if (g == null) return; var rt = (RectTransform)g.transform; var c = new Vector3[4]; rt.GetWorldCorners(c);
        var cam = canvas.worldCamera; var a = RectTransformUtility.WorldToScreenPoint(cam, c[0]); var b = RectTransformUtility.WorldToScreenPoint(cam, c[2]);
        var sb = new System.Text.StringBuilder("[GRID] " + path + " " + a + "-" + b + "\n");
        for (int y = 4; y >= 0; y--) { for (int x = 0; x < 7; x++) {
            var p = new Vector2(Mathf.Lerp(a.x, b.x, (x + 0.5f) / 7f), Mathf.Lerp(a.y, b.y, (y + 0.5f) / 5f));
            var ev = new UnityEngine.EventSystems.PointerEventData(UnityEngine.EventSystems.EventSystem.current) { position = p }; var hits = new List<UnityEngine.EventSystems.RaycastResult>(); UnityEngine.EventSystems.EventSystem.current.RaycastAll(ev, hits);
            var h = hits.Count > 0 ? UnityEngine.EventSystems.ExecuteEvents.GetEventHandler<UnityEngine.EventSystems.IPointerClickHandler>(hits[0].gameObject) : null;
            sb.Append(h == g ? " O" : " " + (hits.Count > 0 ? hits[0].gameObject.name : "-")); } sb.Append("\n"); }
        Debug.Log(sb.ToString());
    }

    public void Click(string path)
    {
        var g = tree.Find(path); if (g == null) return;
        var ev = new UnityEngine.EventSystems.PointerEventData(UnityEngine.EventSystems.EventSystem.current) { position = RectTransformUtility.WorldToScreenPoint(canvas.worldCamera, g.transform.position), button = UnityEngine.EventSystems.PointerEventData.InputButton.Left };
        var hits = new List<UnityEngine.EventSystems.RaycastResult>(); UnityEngine.EventSystems.EventSystem.current.RaycastAll(ev, hits); if (hits.Count == 0) { Debug.Log("[CLICK] nothing hit"); return; }
        var go = hits[0].gameObject; ev.pointerCurrentRaycast = ev.pointerPressRaycast = hits[0];
        var down = UnityEngine.EventSystems.ExecuteEvents.ExecuteHierarchy(go, ev, UnityEngine.EventSystems.ExecuteEvents.pointerDownHandler);
        ev.pointerPress = UnityEngine.EventSystems.ExecuteEvents.GetEventHandler<UnityEngine.EventSystems.IPointerClickHandler>(go); ev.rawPointerPress = go; ev.eligibleForClick = true;
        UnityEngine.EventSystems.ExecuteEvents.Execute(ev.pointerPress, ev, UnityEngine.EventSystems.ExecuteEvents.pointerUpHandler);
        UnityEngine.EventSystems.ExecuteEvents.Execute(ev.pointerPress, ev, UnityEngine.EventSystems.ExecuteEvents.pointerClickHandler);
        Debug.Log("[CLICK] " + path + " down=" + (down != null ? down.name : "none") + " click=" + (ev.pointerPress != null ? ev.pointerPress.name : "none"));
    }

    public void LogHits(string path)
    {
        var g = tree.Find(path); if (g == null) { Debug.Log("[HIT] no node " + path); return; }
        var cam = canvas.worldCamera; var p = RectTransformUtility.WorldToScreenPoint(cam, g.transform.position);
        var ev = new UnityEngine.EventSystems.PointerEventData(UnityEngine.EventSystems.EventSystem.current) { position = p };
        var hits = new List<UnityEngine.EventSystems.RaycastResult>();
        if (UnityEngine.EventSystems.EventSystem.current == null) { Debug.Log("[HIT] no EventSystem"); return; }
        UnityEngine.EventSystems.EventSystem.current.RaycastAll(ev, hits);
        Debug.Log("[HIT] " + path + " at " + p + ": " + string.Join(" | ", hits.Select(h => h.gameObject.name + "/" + (h.gameObject.transform.parent ? h.gameObject.transform.parent.name : "") + " d" + h.depth + " so" + h.sortingOrder).ToArray()));
        if (hits.Count > 0) { var hh = UnityEngine.EventSystems.ExecuteEvents.GetEventHandler<UnityEngine.EventSystems.IPointerClickHandler>(hits[0].gameObject); var bb = hh != null ? hh.GetComponent<Button>() : null; Debug.Log("[HIT] click handler: " + (hh != null ? hh.name + "/" + (hh.transform.parent ? hh.transform.parent.name : "") + " comps=" + string.Join(",", hh.GetComponents<Component>().Select(c => c.GetType().Name).ToArray()) + (bb != null ? " interactable=" + bb.interactable + " listeners=" + bb.onClick.GetPersistentEventCount() + " target=" + g.name + " same=" + (hh == g) : "") : "none")); }
    }

    // OnSortBtn 0x2222D68: FilterSorterPopup.Order(2, 2, showFilterFirst), OnPositiveClosed -> b__76_0
    public void OnSortBtn()
    {
        if (filterPopup != null || UiLoading.Busy) { Debug.Log("[SORT] ignored: popup=" + (filterPopup != null) + " busy=" + UiLoading.Busy); return; }
        Debug.Log("[SORT] open");
        filterPopup = UiFilterSorterPopup.Open(filter, () =>
        {
            filterPopup = null;
            filter = UiSongFilter.Load();                       // b__76_0 0x22246B8: re-read from storage
            var next = UiSongSearch.Apply(filter.Apply(BasicCells()));
            UpdateSortButton();
            StartCoroutine(StartSwitchMusicScroll(next));
        }, () => { filterPopup = null; });
    }

    // StartSwitchMusicScroll d__70 0x22268C0
    System.Collections.IEnumerator StartSwitchMusicScroll(List<Song> next)
    {
        UiLoading.Run(UiLoading.Show(0, null));                  // LoadingManager.Show(Guard)
        int idx = Mathf.Max(0, next.IndexOf(current));           // b__70_0: currentSelectedCellVO if it survived, else 0
        // state 0, before StartExitAnim: currentCellVOs = cells, CheckHasGroupMusic @0x2226C58, ChangeJumpButtonState @0x2226C68
        ApplyJumpState(next);
        yield return StartExitAnim();
        cells = next;
        Debug.Log("[UI] list " + cells.Count + " songs: " + string.Join(",", cells.Select(s => s.liveId.ToString()).ToArray()));
        // state 1: scroll.Apply(Delivery(idx, cells, ...)) -> LiveMusicSelectScroll.OnApply 0x25C94AC: non-empty -> JumpByIndex
        // (tail call @0x25C9AE8) -> RelayoutByIndex -> OnCompleteAdjust -> OnAdjustComplete -> OnAdjustCell, always (also for the
        // same song: the preview restarts); empty -> OnAdjustCell(null) (@0x25C9B4C)
        car.count = cells.Count;
        for (int i = 0; i < UiCarousel.Pool; i++) slotSong[i] = null;
        ApplyListState();
        if (cells.Count > 0) car.Jump(idx);
        else OnAdjustCellNull();
        yield return StartEntryAnim();
        yield return UiLoading.Run(UiLoading.Hide());
    }

    // LiveMusicSelectScroll.OnApply 0x25C94AC: emptyCellMessage.SetActive(cells.Length == 0) (0x25C9A2C), scrollView CanvasGroup
    // alpha 0 and no input when empty (cells stay underneath); liveInfoDetailBtn.SetActive(cells.Length != 0) (hidden here: no
    // offline meaning)
    void ApplyListState()
    {
        bool empty = cells.Count == 0;
        SetActive("ScrollContainer/Message", empty);
        var sv = Group("MusicScrollView"); sv.alpha = empty ? 0 : 1; sv.blocksRaycasts = sv.interactable = !empty;
        if (car != null) car.enabled = !empty;
    }

    // CheckHasGroupMusic 0x222185C (GroupType 100 sets all three flags) + ChangeJumpButtonState 0x222193C on currentCellVOs
    void ApplyJumpState(List<Song> list)
    {
        System.Func<int, bool> has = gr => list.Any(s => s.group == gr || s.group == 100);
        int groups = new[] { 1, 2, 3 }.Count(has);
        SetClickable("JumpBtn", groups >= 2 && filter.IsSorterDefault);
        foreach (var kv in JumpGroups) SetClickable("JumpGroupSheet/VerticalLayout/" + kv.Key, has(kv.Value));
    }

    // BasicButton.set_Clickable 0x337935C (library/ui_probe/button_disabled_color.md): raycastTarget = value; with isSyncColor
    // ChangeColor (changeColorSecond 0: instant): non-clickable -> SetColorMultiply(disableColor) 0x29E853C on every Graphic of
    // the button and its children (graphicGroup null): rgb = saved.rgb * lerp(1, d.rgb, d.a), alpha kept; clickable -> ResetColor
    // (exact saved colour). Colours are saved once, before the first change.
    readonly Dictionary<Graphic, Color> baseColors = new Dictionary<Graphic, Color>();
    void SetClickable(string path, bool on)
    {
        var g = tree.Find(path); if (g == null) return;
        var b = g.GetComponent<Button>(); if (b != null) b.interactable = on;
        var pb = tree.Script(g, "ProductButton"); var raw = pb != null ? pb.O("raw") : null;
        var dc = raw != null ? raw.O("disableColor") : null;
        var d = dc != null ? new Color((float)dc.N("r"), (float)dc.N("g"), (float)dc.N("b"), (float)dc.N("a", 1)) : new Color(0.5f, 0.5f, 0.5f, 1f);
        bool sync = raw == null || raw.N("isSyncColor", 1) != 0, colorChange = raw == null || raw.N("isEnableColorChange", 1) != 0;
        if (!sync || !colorChange) return;
        foreach (var gr in g.GetComponentsInChildren<Graphic>(true))
        {
            Color c; if (!baseColors.TryGetValue(gr, out c)) baseColors[gr] = c = gr.color;
            gr.color = on ? c : new Color(c.r * Mathf.Lerp(1, d.r, d.a), c.g * Mathf.Lerp(1, d.g, d.a), c.b * Mathf.Lerp(1, d.b, d.a), c.a);
        }
    }

    // DifficultyInfo musicInfoContainer 0x98 / jacketContainer 0xA0 / stageBgContainer 0xA8 / liveInfoContainer 0xB0
    static readonly string[] InfoContainers = { "Info/MusicInfo/MusicInfo", "Info/MusicInfo/JacketContainer", "Info/MusicInfo/StageImageContainer", "Info/MusicInfo/LiveInfoContainer" };
    CanvasGroup Group(string path)
    {
        var g = tree.Find(path); if (g == null) return new GameObject("_cg").AddComponent<CanvasGroup>();
        return g.GetComponent<CanvasGroup>() ?? g.AddComponent<CanvasGroup>();
    }

    // OnAdjustCell(null) 0x2221CE4 (empty filter result): current = null; DifficultyInfo.OnApply(null) -> the 4 containers alpha 0
    // (no page curl); SwitchDecideAndMvBtnStatus(null): enableMvBtn active + Clickable false, mvDownLoad / disableMvBtn off;
    // the chorus preview stops. decidedCellVO (selected here) is kept.
    void OnAdjustCellNull()
    {
        if (inputBlocker != null) inputBlocker.SetActive(false);   // @0x2221D5C, before the null check
        current = null;
        foreach (var n in InfoContainers) Group(n).alpha = 0;
        SetActive("EnableMvBtn", true); SetClickable("EnableMvBtn", false);
        SetActive("Info/LiveDetailBtn", false);   // SwitchDecideAndMvBtnStatus 0x222212C: liveInfoDetailBtn off for a null cell
        SetActive("MvBtnDownload", false); SetActive("DisableMvBtn", false);
        HideSongExtras();   // CUSTOM: no song, so no Download / Delete / "Played N times" of the previous one (no-op with -originalui)
        StopPreview();
    }

    // JumpByVO 25CA394 -> JumpByIndex (vtable +0x4C8 @0x25CA574) -> RelayoutByIndex 2F19B18: instant, the song becomes the
    // selected (centre) cell; the jump ends in OnCompleteAdjust -> OnAdjustComplete (pop + OnAdjustCell, UiCarousel.Jump)
    void JumpToSong(Song s)
    {
        int i = cells.IndexOf(s); if (i < 0 || car == null) return;
        car.Jump(i);
    }

    // OnLiveInfoDetail 0x2223038: PopupLiveDetail of the selected cell's difficulty (UiLiveDetailPopup)
    public void OnLiveInfoDetail()
    {
        if (current == null || UiLoading.Busy) return;
        UiLiveDetailPopup.Open(current.liveId);
    }

    // OnMusicVideoBtn 0x2223F54 -> LiveMvDeckSelect
    public void OnMusicVideoBtn()
    {
        // enableMvBtn.Clickable: false while empty (OnAdjustCell(null)) and unless downloaded (SwitchDecideAndMvBtnStatus @0x22223B8)
        if (current == null || !current.HasMv || !(current.AnyDownloaded || OpenUndownloaded) || UiLoading.Busy || UiDeckPopups.Current != null) return;
        StartCoroutine(ToDeck());
    }

    // scene_transitions.md case (a): LoadingType 10 (halftone wipe to the full loading screen), change, wipe out
    System.Collections.IEnumerator ToDeck()
    {
        yield return UiLoading.Run(UiLoading.Show(UiLoading.Tips, UiLoading.CharacterColors()));
        // the deck scene plays the favourite member BGM instead (m_member.bgm_path, not in the asset DB: silence). CUSTOM (user
        // 2026-11-21, "all is on, i hear no song preview"): the song's chorus preview keeps playing on the deck screen (its Music
        // button mutes it); MvDeckUi.PlayCo stops it before the MV. -originalui keeps the game's silence.
        if (MvSettings.OriginalUi) StopPreview();
        canvas.gameObject.SetActive(false);
        if (downloadsButton != null) downloadsButton.gameObject.SetActive(false);
        if (settingsButton != null) settingsButton.gameObject.SetActive(false);
        if (search != null) search.gameObject.SetActive(false);
        UiBackground.ShowStage(selected.raw.S("deck_background"));   // LiveMvDeckSelectScene.OnEnter 0x223E0A4: Expert stage bg
        var deck = gameObject.AddComponent<MvDeckUi>();
        deck.song = selected;
        deck.onBack = () => StartCoroutine(FromDeck(deck));
        yield return null;                                            // deck Start builds its canvas
        yield return UiLoading.Run(UiLoading.Hide());
    }

    // case (b): BackScene, LoadingType 14 (circle + text, no wipe); the background is kept (only its colours re-applied)
    System.Collections.IEnumerator FromDeck(MvDeckUi deck)
    {
        yield return UiLoading.Run(UiLoading.Show(UiLoading.Circle, null));
        UiBackground.ShowCommon(); canvas.gameObject.SetActive(true); Destroy(deck);
        if (downloadsButton != null) downloadsButton.gameObject.SetActive(true);
        if (settingsButton != null) settingsButton.gameObject.SetActive(true);
        if (search != null) search.gameObject.SetActive(true);
        JumpToSong(selected);   // controller OnApply -> scroll.Apply -> OnAdjustCell: the chorus preview starts again
        yield return null;
        yield return UiLoading.Run(UiLoading.Hide());
        StartCoroutine(StartEntryAnim()); UiTest.Resume(this);
    }

    // a tap on the song's cell when it is in the pool, else a jump
    public void TapLive(int liveId)
    {
        var s = cells.FirstOrDefault(x => x.liveId == liveId); if (s == null || car == null) return;
        int idx = cells.IndexOf(s);
        for (int i = 0; i < UiCarousel.Pool; i++) if (car.DataAt(i) == idx) { car.Tap(i); return; }
        JumpToSong(s);
    }
    public void SelectByLive(int liveId) { var s = cells.FirstOrDefault(x => x.liveId == liveId); if (s != null) JumpToSong(s); }

    // after a scene reload (MV end): SceneGroupController.In 27026A0 = Hide(loading), then the In animation. The controller
    // OnApply (scroll.Apply -> OnAdjustCell, or OnAdjustCell(null) for an empty list) runs before.
    System.Collections.IEnumerator EnterAfterLoading(Song s)
    {
        if (s != null) JumpToSong(s); else OnAdjustCellNull();
        if (UiLoading.Busy) yield return UiLoading.Run(UiLoading.Hide());
        yield return StartEntryAnim();
    }

    // ---- cell entry / exit (LiveMusicSelectScroll.StartAnimCoroutine d__14 0x25CAF98) ----
    // Cells = the 13 pooled cells (ProductMusicScrollView.Cells), here in slot order top to bottom.
    const float MaxAnimationDelay = 0.6f;   // LiveMusicSelectScroll.maxAnimationDelay (serialized)
    public System.Collections.IEnumerator StartEntryAnim() { return StartAnimCoroutine("play01"); }
    public System.Collections.IEnumerator StartExitAnim() { return StartAnimCoroutine("play05"); }

    System.Collections.IEnumerator StartAnimCoroutine(string trigger)
    {
        // state 0: scrollView CanvasGroup (0x40) alpha == 0 -> done at once, no yield (@0x25CB02C-0x25CB048): an empty list
        // skips the entry animation, leaving an empty list skips the exit animation
        if (Group("MusicScrollView").alpha == 0f) yield break;
        yield return null;
        var list = slotGo.Where(g => g != null && slideAnim.ContainsKey(g)).ToList();
        int n = list.Count, running = 0;
        for (int i = 1; i <= n; i++)
        {
            int c = Mathf.CeilToInt(i * 0.5f);
            var target = (i % 2 == 0) ? list[c - 1] : list[n - c];
            float delay = MaxAnimationDelay * (n - i) / n;
            running++;
            StartCoroutine(CellAnim(slideAnim[target], delay, trigger, () => running--));
        }
        while (running > 0) yield return null;
    }

    // LiveMusicSelectScrollCell.StartAnimator d__44 0x25CDB7C: wait delay, SetTrigger, wait for the state to finish
    static System.Collections.IEnumerator CellAnim(Animator a, float delay, string trigger, System.Action done)
    {
        yield return new WaitForSeconds(delay);
        if (a != null)
        {
            a.SetTrigger(trigger);
            yield return null; yield return null;
            while (a != null && a.isActiveAndEnabled && a.GetCurrentAnimatorStateInfo(0).normalizedTime < 1f) yield return null;
        }
        done();
    }

    // OnAdjustComplete 0x25C9F88: cell.StartScaleAnim 0x25CA0A8 (selectedBtn play01), then Delivery.OnAdjustCell(cellVO)
    // (Action<CellVO>.Invoke @0x25CA04C) with no same-cell check: snapping back to the same song re-runs OnAdjustCell
    void OnAdjustComplete(int idx)
    {
        Animator a; var g = slotGo[UiCarousel.Sel];
        if (g != null && scaleAnim.TryGetValue(g, out a) && a != null) a.SetTrigger("play01");
        if (idx < cells.Count) OnAdjustCell(cells[idx]);
    }

    // GlobalMenu back button: the deck (BackScene to the song select) or the song select (<Setup>b__11_0 0x223C4C4: jump list
    // open -> close it, else BackScene = Home, which the player does not have: quit, as Esc already did)
    void OnBackButton()
    {
        if (UiLoading.Busy || filterPopup != null) return;
        var deck = GetComponent<MvDeckUi>();
        if (deck != null) { deck.OnBackButton(); return; }
        if (UiDeckPopups.Current != null) return;   // the download manager's popups sit above it
        if (jumpOpened) { CloseJump(); return; }
        Application.Quit();
    }

    void Update()
    {
        if (preview != null) { bool mute = MvSettings.MenuMusicMuted && !MvSettings.OriginalUi; preview.mute = previewOld.mute = mute; }   // custom mute (UiMuteButton)
        if (Input.GetKeyDown(KeyCode.Escape)) EscKey();
    }

    // the Escape key on the song select (also UiTest esc)
    public void EscKey()
    {
        if (UiLoading.Busy || GetComponent<MvDeckUi>() != null || filterPopup != null || UiSongSearch.Focused) return;
        if (UiDeckPopups.Current != null) { if (UiDeckPopups.BackKey != null) UiDeckPopups.BackKey(); return; }   // download manager / its popups
        if (UiLiveDetailPopup.Current != null) { UiLiveDetailPopup.Close(); return; }   // back = the popup's close
        if (jumpOpened) { CloseJump(); return; }   // LiveMusicSelectScene.<Setup>b__11_0 0x223C4C4: IsOpenedJumpGroupList -> Close first
        Debug.Log("[UI] Esc on the song select: quit");
        Application.Quit();
    }

    static string Arg(string name)
    {
        var a = CmdArgs.All;
        for (int i = 0; i < a.Length; i++) if (a[i] == name) return i + 1 < a.Length ? a[i + 1] : "";
        return null;
    }
}
