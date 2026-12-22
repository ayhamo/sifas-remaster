// LiveMvDeckSelect (level42) with the game's layout and the rules from library/ui_probe/mv_deck_rules.md and
// library/ui_probe/deck_customize.md:
//  - stages: m_live_mv rows ordered by position (GetSelectableStageVOs 0x25EF5F4) on the Left/Center/Right toggles; the initial
//    stage is always the last one, on every entry (LiveMvDeckSelectVO ctor 0x25EC500: LastOrDefault at 0x25ec8c0 -> StageVO
//    ctor 0x25F5C00; Root.OnApply 0x25D0EEC uses InitialSelectedStageIndex at 0x25d1180; nothing is remembered).
//  - movie lives (92997-9, m_live_movie, 2D-only): OnApply 0x25D0EEC hides StageSelectToggleButtonGroup [0x30] and
//    DisableStageSelectToggleButtonGroup [0x38] (IsMovieLive && Is2dOnly, 0x25d1050 / 0x25d1088); OnApplyOptionMode 0x25D1488 ->
//    OnChangeMovieLiveMode 0x25D195C (IsMovieLive && (OperationVO.IsMovieLive || Is2dOnly)) shows MovieLiveTextView [0x68] with
//    GetMovieLiveText 0x25ED514 = dic 340005 "Hide members during video." and hides both stage groups and the whole
//    LiveDeckInformation/TabGroup [0x20] (0x25d1ac4..0x25d1af0). Otherwise: text off, stage group on, disabled group off, tabs on.
//    No code path activates DisableStageSelectToggleButtonGroup.
//  - MusicInfo (LiveMvDeckSelectMusicInformation.OnApply 0x25D0B84, once from Root.OnApply): TitleText = m_live.name,
//    DetailText = CopyrightTextDM.GetOneLineCopyrightText 0x2207A54(m_live.copyright) (LiveMvDeckSelectVO ctor 0x25ec938..40)
//    = TextDM.OneLineText ctor 0x22A1A24: Replace("<br/>", " ") then Replace("\n", " "). A stage change touches no text
//    (OnChangeStageToggle 0x25D1938 only stores selectedStage).
//  - OptionTextView (OnApplyOptionMode 0x25D1488): LiveSettingPopupDM.get_IsOpenMovieLive 0x2746518 = m_live_mode has rows
//    (2 rows: always true) -> GetLiveQualityDimensionNameText 0x25ED3B4(liveId): HasMoviePathVO && LiveSettingVO.IsMovieLive
//    -> dic 120035 "Video Clip Live Show"; else Is2dMode -> m_live_quality_mode 50 dimension_name; else the current
//    LiveQualityMode's dimension_name (every 3D mode: k.m_live_quality_mode_3d "3D"). Re-applied when the settings popup closes.
//  - tabs (GetTabVOs 0x25EF21C): [0] Custom (dic 690011) on the Left toggle, [1] Original (dic 690017) on the Right; OnApply
//    selects 0. A tab shows only its own LiveMvDeckMemberListParts; deck name = "" (Custom) / m_live.original_deck_name.
//    CUSTOM (not with -originalui): Original is labelled "Original SIFAS" and a third tab "Original Arcade" follows (CreateArcadeTab,
//    Arcade(): the arcade's outfit of the song, Arcade/song_table.json), shown in the Original list.
//  - lineup: Original = GetMemberMasterIdByPos 0x2681828 / GetSuitMasterIdByPos 0x268285C (songs.json original_lineup);
//    Custom default = the original members by position wearing m_member_init suits (deck_customize.md 7).
//  - slots (LiveMvDeckMemberParts.Apply): ApplyRootSize 0x24391CC, gradation MemberBgColorTop/Bottom, standing image native
//    size scaled to 409 high (0x2439C5C), Center by position, member button only on Custom (0x24395F0), suit icon square
//    (0x2439708), Original-only default-suit icon when the suit was changed (ShowDefaultSuitIconForOriginal 0x24399F8), and
//    only when the mapping row has a suit (DeckMemberOriginalVO ctor 0x25F47DC builds OriginalMemberSuitVO only if
//    originalSuitMasterId.HasValue, tbz at 0x25f4a10; 0x24399F8 skips a null VO, cbz at 0x2439a4c).
//  - edits: UpdateDeckMember 0x25EFBD8 (a member already in the deck swaps slots, otherwise init suit) / UpdateDeckSuit
//    0x25F0BE8; the game saves through /liveMv/saveDeck, here PlayerPrefs per live (non-playable suits saved as 0 = null).
//  - EditButton (auto-select costumes, Original only, ApplyAutoSelectButton 0x243A474): UpdateDeckAuto 0x25F19A0 resets the
//    Original suits to the mapping (library/ui_probe/original_suits_auto.md 2). CUSTOM: on Customize it is "Random Costumes";
//    on Original SIFAS / Original Arcade two buttons, "Auto (original)" (AutoButton: AutoSelect / ArcadeAuto) and the Random one.
//    Original Arcade has a third, "Select outfit set" (OpenOutfitSets: one arcade outfit series for the whole deck).
//  - Play: the selected tab's deck (Play 0x25EF874 sends its LiveMvDeckType); here MvApp.PlayMv with a lineup string.
//    StartLiveMv d__25 0x25D2998: ShowAsCoroutine(Guard 0), PlayCenterVoice 0x25D1728, HideAsCoroutine(Guard 0),
//    TransitionScene(LiveMvScene.TransitionData, 1) (type 15 wipe).
//  - Downloads (in-exe, MvApp.Downloads): as the game, missing 3D outfits are downloaded inside Play (<ClickedPlayButton>d__29
//    0x25D25E0: confirm, progress, then the MV starts). Player choice, not the game: DownloadButton also shows for a 3D stage
//    whose MV data is not local (the game shows it only for a movie live whose video is missing, OnApplyFooterButton
//    0x25D1540; it gets 3D data with the song). Movie MVs cannot be downloaded in the player yet (notice popup).
//  - Every ProductButton here has colleague {group 0, coolTime 0.2} (LiveMvDeckSelect.json): UiSubmitLock on each click.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;

public class MvDeckUi : MonoBehaviour
{
    public SongSelectUi.Song song;
    public Action onBack;
    Canvas canvas;
    UiTree tree;
    List<Dictionary<string, object>> stages;
    int stageIndex;
    int deckIndex;                 // 0 = Custom, 1 = Original (LiveMvDeckType Custom 2 / Original 1); CUSTOM 2 = Original Arcade
    bool movie;
    static readonly string[] ToggleNames = { "LeftToggleButton", "CenterToggleButton", "RightToggleButton" };

    // mapHasSuit: the m_live_member_mapping row has a suit (songs.json suit_source "mapping"); otherwise mapSuit is the
    // m_member_init / m_suit_non_playable fallback and the Original tab has no OriginalMemberSuitVO
    // pos: the slot's index in the MV's whole lineup (an arcade-only song's deck leaves out the donor members not in the song);
    // arc: the arcade outfit series this slot wears over its SIFAS suit (Custom deck only, null = the SIFAS suit)
    public class Slot { public int member, suit, mapMember, mapSuit, pos; public bool center, mapHasSuit; public string arc; }

    static UnityEngine.Events.UnityAction Locked(Action a) { return () => { if (UiSubmitLock.TryLock()) a(); }; }

    void Start()
    {
        var screen = UiBuilder.LoadScreen("LiveMvDeckSelect");
        canvas = UiBuilder.MakeCanvas("LiveMvDeckSelect", 1, screen != null ? screen.O("canvas") : null, UiCams.Screen);
        if (screen == null) { Back(); return; }
        tree = UiBuilder.Build(screen, canvas.transform);
        Debug.Log("[UI] LiveMvDeckSelect built: " + tree.byPath.Count + " nodes, live " + song.liveId);

        // MusicInformation.OnApply 0x25D0B84: title + one-line copyright (GetOneLineCopyrightText 0x2207A54), set once
        tree.SetText("MusicInfo/TitleText", song.name);
        tree.SetText("MusicInfo/DetailText", (song.raw.S("copyright") ?? "").Replace("<br/>", " ").Replace("\n", " "));
        stages = song.mvs.Where(m => m.S("kind") != "video").OrderBy(m => m.N("position")).ToList();
        // TEST (-uitest runs only, -uiteststages <n>): the deck with the song's first n stages, for the toggle layout of a 2-stage
        // song (the library has none: SIFAS songs have 3 or 0 3D stages, arcade-only songs 1)
        int tsn; if (!string.IsNullOrEmpty(UiTest.ArgValue("-uitest")) && int.TryParse(UiTest.ArgValue("-uiteststages") ?? "", out tsn) && tsn > 0 && tsn < stages.Count)
        { stages = stages.Take(tsn).ToList(); Debug.Log("[UITEST] deck of live " + song.liveId + " limited to " + tsn + " stage(s)"); }
        // movie mode: IsMovieLive && (OperationVO.IsMovieLive || Is2dOnly); the 3 movie lives are 2D-only and the export lists
        // no 3D stage for them (LiveSettingMovieMode unset = true as well, mv_deck_rules.md 3)
        movie = song.IsMovie && stages.Count == 0;
        // OnApply 0x25D0EEC + OnChangeMovieLiveMode 0x25D195C (see the header)
        SetActive("StageSelectToggleButtonGroup", !movie);
        SetActive("DisableStageSelectToggleButtonGroup", false);
        SetActive("LiveDeckInformation/TabGroup", !movie);
        SetActive("MovieLiveTextView", movie);
        if (movie) tree.SetText("MovieLiveTextView", UiStrings.Dic(340005) ?? "Hide members during video.");
        ApplyOptionMode();

        var grp = tree.Find("StageSelectToggleButtonGroup");
        for (int i = 0; i < ToggleNames.Length; i++)
        {
            var tg = grp != null ? FindChild(grp.transform, ToggleNames[i]) : null;
            if (tg == null) continue;
            if (i >= stages.Count) { tg.gameObject.SetActive(false); continue; }
            // CUSTOM (user 12-03): an arcade-only song's one own stage is the SIFAS stage it borrows from its donor song (the
            // donor's "Special Stage"); it plays only when picked (or with no arcade stage export), so it says what it is
            var name = song.arcadeOnly ? "SIFAS Stage" : stages[i].S("stage_name") ?? ("Stage " + (i + 1));
            foreach (var t in tg.GetComponentsInChildren<Text>(true)) t.text = name;
            int k = i;
            var b = tg.GetComponent<Button>() ?? UiBuilder.NoTint(tg.gameObject.AddComponent<Button>());
            b.onClick.AddListener(Locked(() => SelectStage(k)));
        }
        CreateStageToggles(grp);

        var tabs = tree.Find("TabGroup/MyDeckToggle");
        if (tabs != null)
        {
            for (int i = 0; i < 2; i++)
            {
                var tg = FindChild(tabs.transform, i == 0 ? "LeftToggleButton" : "RightToggleButton");
                if (tg == null) continue;
                foreach (var t in tg.GetComponentsInChildren<Text>(true)) t.text = i == 0 ? (UiStrings.Dic(690011) ?? "Customize") : OriginalLabel;
                int k = i;
                var b = tg.GetComponent<Button>() ?? UiBuilder.NoTint(tg.gameObject.AddComponent<Button>());
                b.onClick.AddListener(Locked(() => SelectTab(k)));
            }
            CreateArcadeTab(tabs.transform);
        }
        deckIndex = 0;   // TabGroup OnApply selects tab 0 (Custom); a movie live hides the whole TabGroup

        // the EditButton's own label, read before the first Render (which writes "Random Costumes" over it on Customize)
        var eb = tree.Find("EditButton"); var et = eb != null ? eb.GetComponentInChildren<Text>(true) : null; editLabel = et != null ? et.text : null;
        CreateAutoButton(eb);
        // InitialSelectedStageIndex: always the last selectable stage (LiveMvDeckSelectVO ctor 0x25EC500 LastOrDefault).
        // CUSTOM: a saved custom stage for this song starts on the Custom Stage toggle (the song's MV stays the last stage's)
        // CUSTOM (user 2026-12-03, replacing the 12-01 rule): with nothing saved a song with its own SIFAS MV opens on that (the
        // game's default), an arcade-only song on the Arcade Stage toggle: the arcade's stage of the song, else a random arcade
        // stage (ArcDefault, found in CreateStageToggles). A SIFAS song's arcade stage is a saved choice (MvSettings.ArcStage)
        // that the Arcade Stage toggle shows.
        // CUSTOM (user 2026-12-02): an arcade-only song's own arcade stage saved through Custom Stage (a save from before the
        // Arcade Stage toggle, or a pick of it in the picker) is the Arcade Stage toggle's state: nothing saved, own stage not
        // picked (not a random pick's stage: that one stays a saved choice)
        if (song.arcadeOnly && !arcRandom && arcDefault != null && MvSettings.ArcStage(song.liveId) == arcDefault) { MvSettings.SetArcStage(song.liveId, null); MvSettings.SetOwnStage(song.liveId, false); Debug.Log("[UI] live " + song.liveId + ": saved custom stage " + arcDefault + " is the song's arcade stage: Arcade Stage toggle"); }
        customStage = customToggle != null && SavedCustom != null;
        ShowStage(Math.Max(0, stages.Count - 1));
        if (ArcSelected && ArcDefault != null)
            Debug.Log("[UI] deck of live " + song.liveId + " opens on " + (arcRandom ? "a random arcade stage: " + ArcDefault + " (the song has no arcade stage, picked for this visit)" : "its arcade stage: " + ArcDefault + " (the arcade's stage of the song, " + DeckSource(song) + ")"));
        else if (ArcSelected) Debug.Log("[UI] deck of live " + song.liveId + " opens on its saved arcade stage: " + SavedCustom + " (Arcade Stage toggle)");
        else if (customStage) Debug.Log("[UI] deck of live " + song.liveId + " opens on its custom stage: " + SavedCustom);
        else Debug.Log("[UI] deck of live " + song.liveId + " opens on its own stage " + stageIndex + (arcDefault == null ? "" : !song.arcadeOnly ? " (a song with its own SIFAS MV; its arcade stage " + arcDefault + " is the Arcade Stage toggle)"
            : " (arcade stage " + arcDefault + (arcRandom ? ", random," : "") + " not taken: " + (MvSettings.OwnStage(song.liveId) ? "own stage picked" : "a stage saved") + ")"));

        tree.OnClick("EditButton", Locked(EditButton));
        tree.OnClick("PlayButton", Locked(Play));
        tree.OnClick("OperationsOptionButton", Locked(OpenOptions));
        // LiveMvDeckSelectRoot.Setup 0x25D0D4C: GetDownloadText 0x25F2538 = dic 340006 (k.live_mv_deck_select_l_110)
        var dlb = tree.Find("DownloadButton"); if (dlb != null) foreach (var t in dlb.GetComponentsInChildren<Text>(true)) t.text = UiStrings.Dic(340006) ?? "Download Video Clip";
        // the game's b__23_1 0x25D20C4 downloads the movie pack (DownloadManager.Download(dl, Micro)); here OnDownloadButton
        tree.OnClick("DownloadButton", Locked(OnDownloadButton));
        UiDeckToggles.Create(canvas.transform, song, movie, () => customStage && ArcChoice ? SavedCustom : null);   // CUSTOM: Arcade dance / Arcade camera on/off before Play (where they matter)
        UiTest.Attach(this);
    }

    static Transform FindChild(Transform t, string name)
    {
        foreach (var c in t.GetComponentsInChildren<Transform>(true)) if (c.name == name) return c;
        return null;
    }

    static void SetToggleState(Transform tg, bool selected, string label)
    {
        if (tg == null) return;
        var sel = tg.Find("Select"); var des = tg.Find("Deselect"); var dis = tg.Find("Disable");
        if (sel != null) sel.gameObject.SetActive(selected);
        if (des != null) des.gameObject.SetActive(!selected);
        if (dis != null) dis.gameObject.SetActive(false);
        if (label != null) foreach (var t in tg.GetComponentsInChildren<Text>(true)) t.text = label;
    }

    void SetActive(string n, bool on) { var g = tree.Find(n); if (g != null) g.SetActive(on); }

    string CurrentDir()
    {
        if (stages.Count == 0) { var v = song.mvs.FirstOrDefault(m => m.S("kind") == "video"); return v != null ? v.S("dir") : null; }
        return stages[stageIndex].S("dir");
    }

    // an arcade-only song's stand-in (absolute dir in <exe>/ArcadeMV) counts when it can play: the donor MV's bundles are in
    // the library too (MvApp.StandInReady); else the deck shows Download, which fetches the donor MV (PlanCurrent)
    bool Downloaded(string dir)
    {
        if (string.IsNullOrEmpty(dir)) return false;
        if (song != null && song.arcadeOnly && Path.IsPathRooted(dir)) return MvApp.StandInReady(dir);
        return File.Exists(Path.Combine(Path.Combine(MvApp.MvsDir, dir), "manifest.json"));
    }

    // a tap on one of the song's own stage toggles. CUSTOM: it also ends a custom stage choice (the song plays that stage again)
    public void SelectStage(int i)
    {
        // CUSTOM (user 2026-12-02): a generic own stage has no toggle (HideOwnToggle); its index means the last own stage (Special)
        if (HideOwnToggle(i)) { Debug.Log("[UI] own stage " + i + " is a generic stage without a toggle: stage " + (stages.Count - 1)); i = stages.Count - 1; }
        if (customStage || SavedCustom != null) ClearCustomStage("own stage toggle " + i);
        // an arcade-only song's own (borrowed) stage over its default arcade stage: kept for the next visit (a SIFAS song opens
        // on its own stage anyway)
        if (song.arcadeOnly && arcDefault != null && !MvSettings.OwnStage(song.liveId)) { MvSettings.SetOwnStage(song.liveId, true); Debug.Log("[UI] live " + song.liveId + ": own stage picked over the arcade's stage " + arcDefault); UiDeckToggles.RefreshAll(); }
        ShowStage(i);
    }

    void ShowStage(int i)
    {
        stageIndex = Mathf.Clamp(i, 0, Math.Max(0, stages.Count - 1));
        var grp = tree.Find("StageSelectToggleButtonGroup");
        for (int k = 0; k < ToggleNames.Length && grp != null; k++)
        {
            var tg = FindChild(grp.transform, ToggleNames[k]);
            if (tg != null && k < stages.Count) SetToggleState(tg, k == stageIndex && !customStage, null);
        }
        if (arcToggle != null) SetToggleState(arcToggle, ArcSelected, null);
        if (customToggle != null) { SetToggleState(customToggle, customStage && !ArcSelected, null); FitCustomLabel(CustomStageLabel()); }
        // CUSTOM (night_c, user 2026-12-02): an arcade-only song's one-line copyright names the stage it plays: an arcade stage
        // (Arcade Stage or Custom Stage toggle) instead of "SIFAS stage borrowed from <donor>", which stays for the borrowed one
        if (song.arcadeOnly && !MvSettings.OriginalUi)
        {
            // only a stage whose export is there plays (ArcStageModel.Requested); a saved one whose folder went missing plays
            // the borrowed stage, so the text names the borrowed stage then (as the song panel and the toggle's "(missing)")
            var arcSt = customStage && SavedCustom != null && ArcStageModel.Playable(SavedCustom) ? SavedCustom : null;
            // CUSTOM (user 12-08): on the borrowed SIFAS stage (SIFAS Stage toggle) the line says it is a fitted stand-in instead
            var line = arcSt == null ? FittedStageNote : SongSelectUi.AuthorLine(song, arcSt).Replace("<br/>", " ").Replace("\n", " ");
            tree.SetText("MusicInfo/DetailText", line);   // (user 12-03: one text for every screen)
            Debug.Log("[UI] deck of live " + song.liveId + " detail line: " + line);
        }
        // OnChangeStageToggle 0x25D1938 only stores selectedStage; the lists follow the stage's lineup (identical per live)
        Render();
    }

    // ---------------------------------------------------------------- CUSTOM Custom Stage toggle (not in the game)
    // User 2026-12-01: a toggle "Custom Stage" after the song's own stage toggles (and Arcade Stage), made from the game's own toggle
    // (same look); a tap opens the stage picker (UiDeckPopups, styled like the member picker), a pick makes it the stage the
    // song plays on, Close keeps the deck as it was; a tap while it is selected opens the picker again. A SIFAS song picks another
    // song's MV stage (CustomStage.cs, MvSettings.StageFrom), an arcade-only song an arcade stage (ArcStageModel,
    // MvSettings.ArcStage). A saved choice opens the deck on this toggle, labelled with the picked stage's name (its place after
    // the own toggles says it is the custom one); one of the own stage toggles clears it.
    // Hidden with -originalui and for movie lives (no stage group), and when there is nothing to pick. The group keeps its
    // 532 width (toggles narrower than the prefab's 174 only when they would not fit). Its labels keep the copied toggle's Text
    // and RectTransform as they are (font, size, colours, alignment, rect: the baseline of the own toggles); only the size fit
    // differs (FitCustomLabel).
    // User 2026-12-02: the row is "Special Stage | Arcade Stage | Custom Stage". An own stage that is a generic stage gets no
    // toggle (HideOwnToggle: Auditorium 1000702 / Outdoor 1000801, an own stage of 110 songs each; they are in the Custom Stage
    // picker instead). 12007's own 1000710 / 1000810 are its alone and keep their toggles. The song's MV stays the last
    // stage's (InitialSelectedStageIndex), so a pick of
    // Arcade or Custom keeps its dance and camera data. The Arcade Stage toggle (a copy of the same toggle, before Custom) shows
    // only when the song has an arcade stage of its own (arcDefault; an arcade-only song without one: its random pick) and plays it
    // (ArcSelected: an arcade-only song's default, a SIFAS song's saved arcade stage); with -originalui the row is the game's own toggles.
    Transform customToggle, arcToggle;
    bool customStage;          // a stage other than the song's own plays: the Arcade Stage toggle's (ArcSelected) or the Custom Stage toggle's
    bool ArcSelected { get { return customStage && arcToggle != null && (ArcDefault != null || (!song.arcadeOnly && MvSettings.ArcStage(song.liveId) == arcDefault)); } }
    // an own stage with no toggle: a generic stage (UiDeckPopups.IsGenericStage: shared by several songs, not the last own stage)
    bool HideOwnToggle(int i) { return !MvSettings.OriginalUi && !movie && i >= 0 && i < stages.Count - 1 && UiDeckPopups.IsGenericStage(stages[i]); }
    // A SIFAS song with arcade data picks from both (DESIGN.md section 7): its group's arcade stages (sifasArc, read when the
    // toggle is made) and the SIFAS stages; the two settings exclude each other (a pick clears the other), and a saved arcade
    // stage wins, as in the player (ArcStageModel.On; CustomStage refuses stageFrom then; "(missing)" when its export is gone)
    List<string> sifasArc = new List<string>();
    bool sifasOnly; int sifOwn, sifShow;   // sifasArc is a SIFAS-only song's list (UiDeckPopups.SifasOnlyArcStages: own / show part sizes)
    bool ArcChoice { get { return song.arcadeOnly || MvSettings.ArcStage(song.liveId) != null || ArcDefault != null; } }
    string SavedCustom { get { return ArcChoice ? (MvSettings.ArcStage(song.liveId) ?? ArcDefault) : MvSettings.StageFrom(song.liveId); } }

    // ---------------------------------------------------------------- CUSTOM the deck's default stage (user 2026-12-03)
    // The stage the deck opens on while nothing is saved for the song (no Custom Stage pick, no SIFAS stage, own stage not picked:
    // MvSettings.OwnStage), never with -originalui (the game's default):
    //  - a song with its own SIFAS MV (with or without arcade data): the game's default, the last own stage
    //    (InitialSelectedStageIndex). Its arcade stage (the demo row's, arcDefault) is the Arcade Stage toggle, a saved choice
    //    when tapped (MvSettings.ArcStage), no longer the default (the 12-01 rule opened such songs on it);
    //  - an arcade-only song (no SIFAS MV, a borrowed stage: ArcDance.Borrowed): the arcade's stage of the song,
    //    Arcade/song_table.json "stageFile" (notes/arcade_stage/gen/song_defaults.py: the stage of the arcade's demo table row of
    //    the song, ll3.exe b4fa08, stageSource "demo"; else the stage select's default, the first stage row of its group,
    //    stageSource "select", counted only while SelectRowIsArcStage), when its export is there;
    //  - an arcade-only song without one: a random arcade stage with a show for the song, of those the Custom Stage picker offers it
    //    (UiDeckPopups.ArcStageList's show set; all of its list when none has a show), picked once per deck visit (arcRandom).
    // Not saved: Play hands it to the player for that play (ArcStageModel.DeckStage); the Arcade Stage toggle shows it.
    // The Showcase (user 12-08) takes an arcade-only song's own arcade stage or a random one with a show too, with its own
    // picks (Showcase.PickStage); command-line runs (-mv, the gate) take no deck default.
    // stageSource "select" (the stage select's default, not a stage the arcade names for the song): true counts it as the song's
    // arcade stage (61 arcade-only songs, notes/arcade_coverage/stage_default/NOTES.md), false gives those songs a random stage
    // User 12-03 (after seeing that "select" is only the first stage of the group's list): random, with show
    static readonly bool SelectRowIsArcStage = false;
    // -deckstageselect 0 (test switch): as SelectRowIsArcStage false, for the UI test of the random default
    static bool SelectRowCounts { get { return SelectRowIsArcStage && UiTest.ArgValue("-deckstageselect") != "0"; } }
    string arcDefault;   // the Arcade Stage toggle's stage: the song's arcade stage, or (arcade-only, none) the random pick
    bool arcRandom;      // arcDefault is this visit's random pick
    // the deck's default stage while nothing is saved: an arcade-only song's arcDefault; null: the song's own (last) stage
    string ArcDefault
    {
        get
        {
            if (!song.arcadeOnly || arcDefault == null || MvSettings.OwnStage(song.liveId) || MvSettings.ArcStage(song.liveId) != null || MvSettings.StageFrom(song.liveId) != null) return null;
            return arcDefault;
        }
    }
    string FindArcDefault()
    {
        arcRandom = false;
        if (MvSettings.OriginalUi || (!song.arcadeOnly && !song.HasArcade)) return null;
        string why;
        var st = DeckTableStage(song, sifasArc, out why);
        if (st != null || !song.arcadeOnly)
        {
            if (why != null) Debug.Log("[UI] live " + song.liveId + ": " + why + ": no Arcade Stage toggle");
            return st;
        }
        st = RandomArcStageOf(song);
        if (st == null) { Debug.Log("[UI] live " + song.liveId + ": " + why + " and no arcade stage export in " + ArcStageModel.StagesRoot + ": borrowed stage"); return null; }
        arcRandom = true;
        Debug.Log("[UI] live " + song.liveId + ": " + why + ": random arcade stage " + st + " (" + UiDeckPopups.ArcStageName(st) + ") for this visit (the song panel's pick)");
        return st;
    }
    // CUSTOM (user 12-08): the random arcade stage of an arcade-only song without one of its own, picked early: the song panel
    // shows it (picture and name, SongSelectUi.ArcStageOfPanel) and the deck opens on the same one. Picked once (a shuffle bag
    // per song, UiRandom) among the song's stages with a show (user 12-03 "random, but with show"; all of its list when none has
    // one), kept until an MV plays on it (Play: UsedRandomArcStage), then the next showing picks another. Nothing saved.
    static readonly Dictionary<int, string> randomArcPick = new Dictionary<int, string>();
    internal static string RandomArcStageOf(SongSelectUi.Song s)
    {
        string st;
        if (randomArcPick.TryGetValue(s.liveId, out st) && ArcStageModel.Playable(st)) return st;
        HashSet<string> own, show; var pool = UiDeckPopups.ArcStageList(s.liveId, out own, out show);
        if (pool.Count == 0) return null;
        var shows = pool.Where(show.Contains).ToList(); if (shows.Count > 0) pool = shows;
        st = stageRnd.Pick("live" + s.liveId, pool); randomArcPick[s.liveId] = st;
        Debug.Log("[UI] live " + s.liveId + ": random arcade stage " + st + " (" + UiDeckPopups.ArcStageName(st) + ") of " + pool.Count + (shows.Count > 0 ? " with show" : " (none with show)") + " picked");
        return st;
    }
    static void UsedRandomArcStage(int live) { randomArcPick.Remove(live); }
    // the arcade's stage of the song for the deck: the table's stage (TableStage; a "select" row only while SelectRowIsArcStage),
    // not excluded, with its export, and (a SIFAS song) one of its arcade stages (sifasArc); null and why not
    static string DeckTableStage(SongSelectUi.Song s, ICollection<string> sifasArc, out string why)
    {
        why = null;
        var st = TableStage(s);
        var e = SongTable(s.liveId);
        if (string.IsNullOrEmpty(st)) { why = e == null ? "no row in " + SongTableFile : "the table names no arcade stage"; return null; }
        if (s.arcadeOnly && !SelectRowCounts && e.S("stageSource") == "select") { why = "the table's stage " + st + " is the stage select's default (stageSource select, not counted)"; return null; }
        if (UiDeckPopups.ArcStageExcluded.Contains(st)) { why = "the table's stage " + st + " is excluded (not an arcade stage)"; return null; }
        if (!ArcStageModel.Playable(st)) { why = "the arcade's stage " + st + " has no export in " + ArcStageModel.StagesRoot; return null; }
        if (!s.arcadeOnly && (sifasArc == null || !sifasArc.Contains(st))) { why = "the arcade's stage " + st + " is not among its arcade stages (" + (sifasArc != null ? string.Join(",", sifasArc.ToArray()) : "") + ")"; return null; }
        return st;
    }
    const string FittedStageNote = "Fitted SIFAS stage: some effects may be missing";
    // the stage source of the deck's default for an arcade-only song (logs)
    static string DeckSource(SongSelectUi.Song s) { var e = SongTable(s.liveId); return "Arcade/song_table.json, stageSource " + (e != null ? e.S("stageSource") ?? "demo" : "none"); }
    // the arcade stage an arcade-only song's deck opens on with nothing saved (the song panel): its arcade stage; "" when the deck
    // picks a random one; null: none (not an arcade-only song, -originalui, no stage export at all)
    internal static string DeckArcStageOf(SongSelectUi.Song s)
    {
        if (s == null || !s.arcadeOnly || MvSettings.OriginalUi) return null;
        string why; var st = DeckTableStage(s, null, out why);
        if (st != null) return st;
        HashSet<string> own, show; return UiDeckPopups.ArcStageList(s.liveId, out own, out show).Count > 0 ? "" : null;
    }

    // Arcade/song_table.json (notes/arcade_stage/gen/song_defaults.py): live -> the arcade's stage (stageFile) and outfit series
    // (costume) of the song; {} when the file is missing
    static Dictionary<int, Dictionary<string, object>> songTable;
    static string SongTableFile { get { return Path.Combine(Path.Combine(GameDir.Root, "Arcade"), "song_table.json"); } }
    internal static Dictionary<string, object> SongTable(int liveId)
    {
        if (songTable == null)
        {
            songTable = new Dictionary<int, Dictionary<string, object>>();
            var f = SongTableFile;
            if (!File.Exists(f)) Debug.Log("[DECK] no " + f + ": no arcade stage / outfit of the song");
            else
            {
                var j = MiniJson.ParseFile(f);
                var l = j != null ? j.L("lives") : null;
                if (l != null) foreach (var o in l.OfType<Dictionary<string, object>>()) songTable[(int)o.N("live")] = o;
                Debug.Log("[DECK] " + f + ": " + songTable.Count + " arcade songs");
            }
        }
        Dictionary<string, object> e; return songTable.TryGetValue(liveId, out e) ? e : null;
    }
    string CustomStageLabel()
    {
        var v = customStage && !ArcSelected ? SavedCustom : null;
        if (v == null) return "Custom Stage";
        return ArcChoice ? UiDeckPopups.ArcStageLabel(v) : UiDeckPopups.StageLabel(v);
    }

    void CreateStageToggles(GameObject grp)
    {
        if (MvSettings.OriginalUi || movie || grp == null || stages.Count == 0) return;
        // the own stage toggles the row keeps: not those of generic stages (HideOwnToggle)
        var toggles = new List<Transform>();
        for (int i = 0; i < ToggleNames.Length && i < stages.Count; i++)
        {
            var t = FindChild(grp.transform, ToggleNames[i]); if (t == null) continue;
            if (HideOwnToggle(i)) { t.gameObject.SetActive(false); continue; }
            toggles.Add(t);
        }
        var tmpl = FindChild(grp.transform, "RightToggleButton");
        if (toggles.Count == 0 || tmpl == null) return;
        var layout = toggles[toggles.Count - 1].parent;
        HashSet<string> own, show;
        if (!song.arcadeOnly) sifasArc = UiDeckPopups.SifasArcStages(song.liveId);
        // a SIFAS-only song (no arcade data): every arcade stage, its group's first (DESIGN.md section 8)
        if (!song.arcadeOnly && sifasArc.Count == 0) { sifasArc = UiDeckPopups.SifasOnlyArcStages(song.liveId, song.group, out sifOwn, out sifShow); sifasOnly = sifasArc.Count > 0; }
        int n = song.arcadeOnly ? UiDeckPopups.ArcStageList(song.liveId, out own, out show).Count : UiDeckPopups.StageList().Count(e => e.liveId != song.liveId) + UiDeckPopups.GenericCount(song.liveId) + sifasArc.Count;
        if (n == 0) Debug.Log("[UI] custom stage toggle: nothing to pick for live " + song.liveId + " (no " + (song.arcadeOnly ? "arcade stage export in " + ArcStageModel.StagesRoot : "other SIFAS MV stage in the library") + ")");
        // the arcade's stage of the song (needs sifasArc, read above; the picker offers it too, so it comes with a Custom Stage toggle)
        arcDefault = n > 0 ? FindArcDefault() : null;
        if (arcDefault != null) { arcToggle = AddStageToggle(layout, tmpl, "ArcadeStageToggleButton", OpenArcStage); SetToggleState(arcToggle, false, "Arcade Stage"); }
        if (n > 0)
        {
            customToggle = AddStageToggle(layout, tmpl, "CustomStageToggleButton", OpenCustomStage);
            // its labels: the copied toggle's own Texts unchanged, but sized by FitCustomLabel in place of the prefab's one-line
            // shrink (UiTextShrink FirstLineWidth, no lower bound: a long stage name would go unreadably small)
            customLabels.Clear();
            foreach (var t in customToggle.GetComponentsInChildren<Text>(true))
            {
                var sh = t.GetComponent<UiTextShrink>(); if (sh != null) { sh.enabled = false; Destroy(sh); }
                customLabels.Add(new KeyValuePair<Text, int>(t, t.fontSize));
            }
        }
        // the separators: a Line only between two shown toggles (the game's Lines next to hidden toggles go)
        bool seen = false; Transform pending = null;
        foreach (Transform c in layout)
        {
            if (c.name == "Line") { c.gameObject.SetActive(false); if (seen && pending == null) pending = c; }
            else if (c.name.EndsWith("ToggleButton") && c.gameObject.activeSelf) { if (pending != null) pending.gameObject.SetActive(true); pending = null; seen = true; }
        }
        // widths: the toggles' own 174 while they fit the group, else an equal share of it
        float groupW = ((RectTransform)grp.transform).rect.width; if (groupW <= 0) groupW = ((RectTransform)grp.transform).sizeDelta.x;
        int lines = 0, nt = 0;
        foreach (Transform c in layout) { if (!c.gameObject.activeSelf) continue; if (c.name == "Line") lines++; else if (c.name.EndsWith("ToggleButton")) nt++; }
        float tw = ((RectTransform)tmpl).sizeDelta.x;
        float w = Mathf.Min(tw, Mathf.Floor((groupW - 2f * lines) / Math.Max(1, nt)));
        if (w < tw)
            foreach (Transform c in layout)
            {
                if (!c.gameObject.activeSelf || !c.name.EndsWith("ToggleButton")) continue;
                var rt = (RectTransform)c; rt.sizeDelta = new Vector2(w, rt.sizeDelta.y);
                var le = c.GetComponent<LayoutElement>(); if (le != null) le.preferredWidth = w;
            }
        // CUSTOM (user 12-09, photo of Landing action Yeah!!): the group's dark Background panel is the game's 532 for 3 toggles;
        // with fewer shown it stood out empty around them on light MVs (dark ones hide it). It now spans the shown toggles
        // (they sit centred in the group's layout).
        var bg = grp.transform.Find("Background");
        if (bg != null)
        {
            float span = Mathf.Min(groupW, nt * w + 2f * lines);
            var brt = (RectTransform)bg; brt.anchorMin = new Vector2(0.5f, 0); brt.anchorMax = new Vector2(0.5f, 1);
            brt.sizeDelta = new Vector2(span, brt.sizeDelta.y); brt.anchoredPosition = new Vector2(0, brt.anchoredPosition.y);
        }
        Debug.Log("[UI] stage toggles for live " + song.liveId + ": own " + string.Join(",", toggles.Select(t => t.name).ToArray()) + " of " + stages.Count + " stage(s)"
            + (arcToggle != null ? ", Arcade Stage " + arcDefault : ", no Arcade Stage") + (customToggle != null ? ", Custom Stage" : ", no Custom Stage") + ", width " + w.ToString("F1") + " of " + groupW.ToString("F0")
            + (bg != null ? ", panel " + ((RectTransform)bg).sizeDelta.x.ToString("F0") : ", no panel")
            + (n > 0 ? ", " + n + " " + (song.arcadeOnly ? "arcade" : "SIFAS") + " stages to pick" + (sifasArc.Count > 0 ? " (" + sifasArc.Count + " of them arcade stages of its group)" : "") : ""));
    }

    // a copy of the game's stage toggle (the template's look and size) after the last shown toggle, with a Line before it
    Transform AddStageToggle(Transform layout, Transform tmpl, string name, Action onTap)
    {
        Transform last = null;
        foreach (Transform c in layout) if (c.name.EndsWith("ToggleButton") && c.gameObject.activeSelf) last = c;
        var go = Instantiate(tmpl.gameObject, layout, false); go.name = name; go.SetActive(true);
        Transform src = null; foreach (Transform c in layout) if (c.name == "Line") { src = c; break; }
        int at = last != null ? last.GetSiblingIndex() + 1 : layout.childCount - 1;
        if (src != null) { var line = Instantiate(src.gameObject, layout, false).transform; line.name = "Line"; line.SetSiblingIndex(at); at++; }
        go.transform.SetSiblingIndex(at);
        var b = go.GetComponent<Button>() ?? UiBuilder.NoTint(go.AddComponent<Button>());
        b.onClick.RemoveAllListeners();
        b.onClick.AddListener(Locked(onTap));
        return go.transform;
    }

    // a tap on Arcade Stage: the arcade's own stage of the song (an arcade-only song without one: this visit's random pick).
    // An arcade-only song: saved as nothing saved and own stage not picked, the state the deck opens on Arcade Stage from
    // (ArcDefault). A SIFAS song (user 12-03: it opens on its own stage): saved as its arcade stage (MvSettings.ArcStage), which
    // the deck shows on this toggle. Not a Custom Stage pick.
    public void OpenArcStage()
    {
        if (arcToggle == null || UiDeckPopups.Current != null || UiLoading.Busy) return;
        SelectArcStage();
    }
    void SelectArcStage()
    {
        if (song.arcadeOnly)
        {
            if (MvSettings.ArcStage(song.liveId) != null) ClearCustomStage("arcade stage toggle");
            if (MvSettings.OwnStage(song.liveId)) MvSettings.SetOwnStage(song.liveId, false);
        }
        else
        {
            if (MvSettings.StageFrom(song.liveId) != null) MvSettings.SetStageFrom(song.liveId, null);   // the two exclude each other
            MvSettings.SetArcStage(song.liveId, arcDefault);
        }
        customStage = true;
        Debug.Log("[UI] arcade stage of live " + song.liveId + ": " + arcDefault + " (" + UiDeckPopups.ArcStageName(arcDefault) + ")" + (song.arcadeOnly ? arcRandom ? ", random pick of this visit" : "" : ", saved"));
        ShowStage(stageIndex);
        UiDeckToggles.RefreshAll();
    }

    // the Custom Stage toggle's Texts with their authored font size
    readonly List<KeyValuePair<Text, int>> customLabels = new List<KeyValuePair<Text, int>>();
    const int CustomLabelMin = 16;
    // one line in the toggle's label rect: the authored size when it fits, else the size that fits (as the game's FirstLineWidth
    // shrink) but not below CustomLabelMin; still too wide at that size: cut with "..." until it fits
    // the layout the label was fitted for: the deck's first fit runs in Start, before the canvas scaler has set its scale
    // (pixelsPerUnit), so LateUpdate fits again once that or the toggle width changes (as UiTextShrink re-runs on a new rect)
    float fitPpu = -1f, fitW = -1f;
    void LateUpdate()
    {
        if (customToggle == null || customLabels.Count == 0) return;
        if (FitKeyPpu() != fitPpu || ((RectTransform)customToggle).rect.width != fitW) FitCustomLabel(CustomStageLabel());
    }
    // every label's pixelsPerUnit (an inactive one's reads differently, so all of them, selected or not)
    float FitKeyPpu() { float k = 0; foreach (var kv in customLabels) if (kv.Key != null) k += kv.Key.pixelsPerUnit; return k; }

    void FitCustomLabel(string label)
    {
        fitPpu = FitKeyPpu(); fitW = customToggle != null ? ((RectTransform)customToggle).rect.width : -1f;
        foreach (var kv in customLabels)
        {
            var t = kv.Key; if (t == null) continue;
            float w = ((RectTransform)t.transform).rect.width;
            // measured as uGUI lays the text out (Text.preferredWidth: the canvas scale factor's glyph sizes / pixelsPerUnit); at
            // scale 1 the glyphs round differently and a label measured as fitting wrapped to 2 lines on the 131 toggle
            var gen = new TextGenerator(); var s = t.GetGenerationSettings(new Vector2(w, 0)); float ppu = t.pixelsPerUnit > 0 ? t.pixelsPerUnit : 1f;
            s.horizontalOverflow = HorizontalWrapMode.Overflow; s.verticalOverflow = VerticalWrapMode.Overflow;
            Func<string, int, float> width = (x, size) => { s.fontSize = size; return gen.GetPreferredWidth(x, s) / ppu; };
            int fs = kv.Value; string text = label;
            if (w > 0)
            {
                float lim = w - 1f;   // 1 unit of slack against sub-pixel rounding in the wrapping layout
                while (fs > CustomLabelMin && width(text, fs) > lim) fs--;
                if (width(text, fs) > lim)
                {
                    int n = text.Length;
                    while (n > 1 && width(text.Substring(0, n).TrimEnd() + "...", fs) > lim) n--;
                    text = text.Substring(0, n).TrimEnd() + "...";
                }
            }
            t.fontSize = fs; t.text = text;
        }
    }

    // a tap on Custom Stage (also when it is the selected toggle): the picker; a pick selects the toggle, Close changes nothing
    public void OpenCustomStage()
    {
        if (customToggle == null || UiDeckPopups.Current != null || UiLoading.Busy) return;
        var cur = SavedCustom;
        Action<string> picked = v =>
        {
            // CUSTOM (user 2026-12-02): a pick of the song's own arcade stage selects the Arcade Stage toggle, not Custom Stage
            // (not a pick of this visit's random stage: that one is saved as a Custom Stage pick)
            if (v != null && arcToggle != null && !arcRandom && v == arcDefault) { Debug.Log("[UI] custom stage pick " + v + " is the song's arcade stage: Arcade Stage toggle"); SelectArcStage(); return; }
            // an arcade stage id (stNNN with an export; MV folders are <live>_<mv>): the picker also offers the arcade stages
            // without this song's light show (user 12-09), which are not in sifasArc
            bool arc = song.arcadeOnly || (v != null && (sifasArc.Contains(v) || (v.StartsWith("st", StringComparison.Ordinal) && ArcStageModel.Playable(v))));
            if (v != null) MvSettings.SetOwnStage(song.liveId, false);   // a pick is saved: it wins over the arcade's stage of the song
            if (song.arcadeOnly) MvSettings.SetArcStage(song.liveId, v);
            else if (arc) { MvSettings.SetStageFrom(song.liveId, null); MvSettings.SetArcStage(song.liveId, v); }   // the two exclude each other
            else { MvSettings.SetArcStage(song.liveId, null); MvSettings.SetStageFrom(song.liveId, v); }
            customStage = v != null;
            Debug.Log("[UI] custom stage of live " + song.liveId + ": " + (v ?? "none") + " (" + (arc ? "arcade stage " + UiDeckPopups.ArcStageName(v) : UiDeckPopups.StageLabel(v)) + ")");
            ShowStage(stageIndex);
            UiDeckToggles.RefreshAll();
        };
        if (song.arcadeOnly) UiDeckPopups.OpenArcStageSelect(song.liveId, song.group, cur, picked);
        else UiDeckPopups.OpenStageSelect(song.liveId, song.group, cur, picked, sifasArc, sifasOnly, sifOwn, sifShow);
    }

    void ClearCustomStage(string why)
    {
        var was = SavedCustom;
        if (song.arcadeOnly) { if (was != null) MvSettings.SetArcStage(song.liveId, null); }
        else
        {   // both: a SIFAS song may have either saved
            if (MvSettings.StageFrom(song.liveId) != null) MvSettings.SetStageFrom(song.liveId, null);
            if (MvSettings.ArcStage(song.liveId) != null) MvSettings.SetArcStage(song.liveId, null);
            UiDeckToggles.RefreshAll();
        }
        customStage = false;
        Debug.Log("[UI] custom stage of live " + song.liveId + " cleared (" + why + "): was " + (was ?? "none"));
    }

    // TEST (UiTest dstagelog): the toggles as the deck has them and the saved choices
    public void LogStageToggles()
    {
        var lbl = customToggle != null ? customToggle.GetComponentInChildren<Text>(true) : null;
        var grp = tree.Find("StageSelectToggleButtonGroup"); var shown = new List<string>();
        if (grp != null) foreach (var c in grp.GetComponentsInChildren<Transform>(false)) if (c.name.EndsWith("ToggleButton")) { var tl = c.GetComponentInChildren<Text>(false); shown.Add(c.name + "\"" + (tl != null ? tl.text : "") + "\""); }
        Debug.Log("[UITEST] stage toggles live " + song.liveId + ": own " + stages.Count + ", shown [" + string.Join(" | ", shown.ToArray()) + "], selected " + (ArcSelected ? "arcade " + SavedCustom : customStage ? "custom" : "own " + stageIndex)
            + ", arcade toggle " + (arcToggle != null ? "yes" : "none")
            + ", custom toggle " + (customToggle == null ? "none" : "\"" + (lbl != null ? lbl.text : "") + "\" size " + (lbl != null ? lbl.fontSize : 0) + " width " + ((RectTransform)customToggle).rect.width.ToString("F1"))
            + ", saved stageFrom " + (MvSettings.StageFrom(song.liveId) ?? "none") + ", saved arcStage " + (MvSettings.ArcStage(song.liveId) ?? "none")
            + ", arcade stage toggle's stage " + (arcDefault ?? "none") + (arcDefault == null ? "" : (arcRandom ? " (random)" : " (the song's)") + (ArcDefault != null ? " (default)" : !song.arcadeOnly ? " (SIFAS song: not the default)" : " (not taken" + (MvSettings.OwnStage(song.liveId) ? ", own stage picked)" : ")"))));
    }

    // LiveMvDeckTabGroup toggle: selectedDeckIndex = i, only lists[i] active
    public void SelectTab(int i)
    {
        if (movie) return;
        deckIndex = Mathf.Clamp(i, 0, arcadeTab != null ? 2 : 1);
        Render();
    }

    // ---------------------------------------------------------------- CUSTOM 3 tabs (user 2026-12-01)
    // "Customize", "Original SIFAS" (the game's Original tab, renamed; same deck and saved key) and "Original Arcade" (deck 2,
    // Arcade()): a copy of the game's Right toggle and its Line appended to the tab group, which grows to the right by one toggle
    // (its left edge stays; the space up to the deck name on the right is free). Not with -originalui (the game's two tabs, its
    // "Original" label) and not for a movie live (no tab group).
    Transform arcadeTab;
    string OriginalLabel { get { return MvSettings.OriginalUi ? (UiStrings.Dic(690017) ?? "Original") : "Original SIFAS"; } }
    const string ArcadeTabLabel = "Original Arcade";
    static string DeckName(int i) { return i == 0 ? "custom" : i == 1 ? "original" : "arcade"; }

    void CreateArcadeTab(Transform group)
    {
        if (MvSettings.OriginalUi || movie) return;
        var right = FindChild(group, "RightToggleButton");
        if (right == null) return;
        var layout = right.parent;
        Transform line = null; foreach (Transform c in layout) if (c.name == "Line") { line = c; break; }
        if (line != null) { var l2 = Instantiate(line.gameObject, layout, false).transform; l2.name = "Line"; l2.SetAsLastSibling(); l2.gameObject.SetActive(true); }
        var go = Instantiate(right.gameObject, layout, false); go.name = "ArcadeToggleButton"; go.SetActive(true);
        arcadeTab = go.transform; arcadeTab.SetAsLastSibling();
        foreach (var t in go.GetComponentsInChildren<Text>(true)) t.text = ArcadeTabLabel;
        var b = go.GetComponent<Button>() ?? UiBuilder.NoTint(go.AddComponent<Button>());
        b.onClick.RemoveAllListeners(); b.onClick.AddListener(Locked(() => SelectTab(2)));
        // the group one toggle and one line wider, its left edge kept
        var grt = (RectTransform)group;
        float add = ((RectTransform)right).sizeDelta.x + (line != null ? ((RectTransform)line).sizeDelta.x : 0f);
        float left = grt.anchoredPosition.x - grt.sizeDelta.x * grt.pivot.x;
        grt.sizeDelta = new Vector2(grt.sizeDelta.x + add, grt.sizeDelta.y);
        grt.anchoredPosition = new Vector2(left + grt.sizeDelta.x * grt.pivot.x, grt.anchoredPosition.y);
        Debug.Log("[UI] deck tabs of live " + song.liveId + ": Customize, " + OriginalLabel + ", " + ArcadeTabLabel + " (tab group " + grt.sizeDelta.x.ToString("F0") + " wide)");
    }

    // ---------------------------------------------------------------- decks
    // the MV's whole lineup by position ("donor": an arcade-only song's borrowed outfits, SongSelectUi.AddArcadeOnly, shown as
    // its Original deck's outfits like a mapping suit)
    List<Slot> FullMapping() { return FullMapping(song, stages.Count > 0 ? stages[stageIndex] : song.mvs.FirstOrDefault()); }
    static List<Slot> FullMapping(SongSelectUi.Song song, Dictionary<string, object> mv)
    {
        var lineup = (mv != null ? mv.L("original_lineup") : null) ?? song.raw.L("original_lineup") ?? new List<object>();
        return lineup.OfType<Dictionary<string, object>>().OrderBy(d => d.N("position")).Select((d, i) => new Slot {
            member = (int)d.N("member_master_id"), suit = (int)d.N("suit_master_id"), mapMember = (int)d.N("member_master_id"), pos = i,
            mapSuit = (int)d.N("suit_master_id"), center = d.B("is_center"), mapHasSuit = d.S("suit_source") == "mapping" || d.S("suit_source") == "donor" }).ToList();
    }

    // CUSTOM (arcade-only songs on a borrowed stage): the deck is the song's performers only. The donor's members who are not in
    // the arcade song have no arcade dance (<exe>/Arcade/<live>/c<member>.arcd) and are hidden in the MV (ArcDance.Attach), so
    // their slots would be outfits nobody sees and a centre voice of someone who does not sing. Their positions still go to the
    // MV as "0" (Lineup). The arcade girls (Saint Snow) always perform.
    List<Slot> Mapping() { return Mapping(song, FullMapping()); }
    static List<Slot> Mapping(SongSelectUi.Song song, List<Slot> all)
    {
        if (!song.arcadeOnly) return all;
        var dir = Path.Combine(Path.Combine(GameDir.Root, "Arcade"), song.liveId.ToString());
        if (!Directory.Exists(dir)) return all;
        var on = all.Where(s => IsArcadeMember(s.member) || File.Exists(Path.Combine(dir, string.Format("c{0:00}.arcd", s.member)))).ToList();
        return on.Count > 0 ? on : all;
    }

    // CUSTOM: the deck's PlayerPrefs keys; -uitest runs use their own keys (UiTestDeck_*), which the test steps delete again,
    // so a test never touches the user's saved decks
    static string KeyPrefix { get { return string.IsNullOrEmpty(UiTest.ArgValue("-uitest")) ? "" : "UiTestDeck_"; } }
    string CustomKey { get { return KeyPrefix + "MvDeckCustom_" + song.liveId; } }
    string OriginalKey { get { return KeyPrefix + "MvDeckOriginal_" + song.liveId; } }

    // GetMemberMasterIdByPos (Custom branch): saved members Take(count), nulls filled with the remaining original members;
    // suits: saved suit -> m_member_init.suit_m_id -> first m_suit_non_playable (b__12 0x2684914). Center stays with the position.
    // Saved entries are per lineup position (Slot.pos), "member:suit:arc" (arc: the slot's arcade outfit series, empty = none).
    // CUSTOM arcade outfits (user 2026-11-21, A-10): they belong to this live's Custom deck like its suits. An entry saved before
    // that ("member:suit", no third field) takes the member's old global choice (MvSettings.ArcadeOutfits, which nothing writes
    // any more) as her default on Custom decks, so earlier picks are kept; the Original deck never wears arcade outfits.
    List<Slot> Custom()
    {
        var map = Mapping(); int n = map.Count;
        var saved = (PlayerPrefs.GetString(CustomKey, "") ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
        var mem = new int[n]; var suit = new int[n]; var arc = new string[n]; var arcSet = new bool[n];
        // arcade girls (Saint Snow) keep their slot, nobody else takes it; their outfit is the saved one when the song has it
        // (an ArcSuit: "member:suit:" as the others' entries), else the song's default (the lineup's suit)
        for (int i = 0; i < n; i++)
        {
            if (!IsArcadeMember(map[i].member)) continue;
            mem[i] = map[i].member; suit[i] = map[i].suit; arcSet[i] = true;
            int at = map[i].pos, a, b; var p = at < saved.Length ? saved[at].Split(':') : new string[0];
            if (p.Length > 1 && int.TryParse(p[0], out a) && a == mem[i] && int.TryParse(p[1], out b) && ArcSuitOk(a, b) != 0) suit[i] = b;
        }
        for (int i = 0; i < n; i++)
        {
            int at = map[i].pos;
            if (IsArcadeMember(map[i].member) || at >= saved.Length) continue;
            var p = saved[at].Split(':'); int a, b;
            if (int.TryParse(p[0], out a) && Member(a) != null && !IsArcadeMember(a) && !mem.Contains(a)) mem[i] = a;
            if (p.Length > 1 && int.TryParse(p[1], out b) && mem[i] != 0 && SuitsOf(mem[i]).Contains(b)) suit[i] = b;
            if (p.Length > 2 && mem[i] == a) { arc[i] = p[2].Length > 0 ? p[2] : null; arcSet[i] = true; }
        }
        var rest = new Queue<int>(map.Select(s => s.member).Where(m => !mem.Contains(m)));
        for (int i = 0; i < n; i++) if (mem[i] == 0 && rest.Count > 0) mem[i] = rest.Dequeue();
        return Enumerable.Range(0, n).Select(i => new Slot {
            member = mem[i], suit = suit[i] != 0 ? suit[i] : DefaultSuit(mem[i]), mapMember = map[i].member, mapSuit = map[i].suit, center = map[i].center,
            pos = map[i].pos, arc = arcSet[i] ? Installed(mem[i], arc[i]) : LegacyArc(mem[i]) }).ToList();
    }

    // an arcade outfit series if it is installed for the member (ArcadeOutfits/c<member>_<series>), else null
    static string Installed(int member, string ser) { return !string.IsNullOrEmpty(ser) && !MvSettings.OriginalUi && ArcHd.OutfitsOf(member).Contains(ser) ? ser : null; }
    // the member's pre-A-10 global arcade outfit choice (read only)
    static string LegacyArc(int member) { return IsArcadeMember(member) ? null : Installed(member, ArcHd.SavedOutfit(member)); }

    // Original: the mapping, with the suit changes saved for this live (the suit button works on both tabs); no arcade outfits
    List<Slot> Original()
    {
        var map = Mapping();
        var saved = (PlayerPrefs.GetString(OriginalKey, "") ?? "").Split(',');
        foreach (var s in map) { int b; if (s.pos < saved.Length && int.TryParse(saved[s.pos], out b) && b != 0 && (IsArcadeMember(s.member) ? ArcSuitOk(s.member, b) != 0 : SuitsOf(s.member).Contains(b))) s.suit = b; }
        return map;
    }

    List<Slot> Deck(int index) { return index == 0 ? Custom() : index == 2 ? Arcade() : Original(); }

    // CUSTOM "Original Arcade" (deck 2, user 2026-12-01): the song's own members by position (as Original SIFAS: for the 59
    // SIFAS songs with arcade data the member set equals the arcade's .arcd set, and the arcade dance places each girl by her
    // own track, so the arcade's positions need no slot change), each in the arcade outfit the arcade names for the song
    // (Arcade/song_table.json "costume": the demo table's series, else the series named after the song) when it is installed
    // for her (ArcHd.OutfitsOf), else a random one of her installed
    // arcade outfits; none installed: her mapping suit. The picks are saved per live (ArcadeKey, "suit:series" per lineup
    // position, suit 0 = the mapping suit, series "" = none picked), so a random pick stays until Random Arcade or the suit
    // popup changes it; a saved series no longer installed is picked again. The arcade girls (Saint Snow) by the same rule
    // among their outfits of the song (ArcOwnOf: 91380 d217, 91900 / 91910 / 91930 d200; 91940 random).
    // Auto (original) (user 2026-12-02, ArcadeAuto) drops the saved picks, so every member is dressed again by this rule.
    // The arcade itself has no per-member outfit of a song: in play the player's cards pick them; the demo table (b4fa08 +8) gives
    // one series for the whole lineup of 18 musics (notes/arcade_coverage/outfit_picker/README.md).
    string ArcadeKey { get { return KeyPrefix + "MvDeckArcade_" + song.liveId; } }
    string SongCostume() { return SongCostume(song.liveId); }
    internal static string SongCostumeOf(int liveId) { return SongCostume(liveId); }   // Showcase: Original outfits = Arcade
    // Showcase (user 2026-12-02): the arcade's own stage of a song by the deck's 12-01 rule, without a deck: the table's stage
    // when it is not excluded, has an export, and (a SIFAS song) is one of the song's arcade stages; null: none. The Showcase
    // keeps this pick (user 12-03); the deck's default changed (DeckTableStage, FindArcDefault: a SIFAS song opens on its own
    // stage, an arcade-only song without its arcade stage on a random one)
    // Showcase (user 12-08): an arcade-only song's own arcade stage as its deck takes it (DeckTableStage: a demo row of the table,
    // never the stage select's default of its group, not excluded, with its export); null: none (the showcase then picks one of
    // its stages with a show, as FindArcDefault)
    internal static string ArcDemoStageOf(SongSelectUi.Song s)
    {
        if (MvSettings.OriginalUi || s == null || !s.arcadeOnly) return null;
        string why; return DeckTableStage(s, null, out why);
    }
    internal static string ArcStageOfSong(SongSelectUi.Song s)
    {
        if (MvSettings.OriginalUi || s == null || !s.HasArcade) return null;
        var st = TableStage(s);
        if (string.IsNullOrEmpty(st) || UiDeckPopups.ArcStageExcluded.Contains(st) || !ArcStageModel.Playable(st)) return null;
        if (!s.arcadeOnly && !UiDeckPopups.SifasArcStages(s.liveId).Contains(st)) return null;
        return st;
    }
    // the table's stage the song takes (night_c, user 2026-12-02): an arcade-only song any (stageSource "demo": the demo row's
    // stage, "select": the stage select's default, the first s_stage_datas row of its group, so it never stays on its borrowed
    // SIFAS stage while the arcade has one); a SIFAS song only the demo row's (its Arcade Stage toggle; the Showcase's Like the
    // deck). A row without stageSource (song_table v2) is a demo row.
    static string TableStage(SongSelectUi.Song s)
    {
        var e = SongTable(s.liveId); var st = e != null ? e.S("stageFile") : null;
        if (string.IsNullOrEmpty(st)) return null;
        if (!s.arcadeOnly && e.S("stageSource") == "select") return null;
        return st;
    }
    static string SongCostume(int liveId) { var e = SongTable(liveId); var c = e != null ? e.S("costume") : null; return string.IsNullOrEmpty(c) ? null : c; }
    // the deck's random choices (user 12-08 "increase randomness", UiRandom): one generator per feature, seeded once per launch
    // from RandomNumberGenerator, and a shuffle bag per member (per song for the stage and the arcade girls): an outfit comes
    // back only after the rest of her pool was picked. In memory for this launch only; nothing saved.
    static readonly UiRandom arcRnd = new UiRandom();       // Random Arcade
    static readonly UiRandom autoRnd = new UiRandom();      // Original Arcade with nothing saved / Auto (original): the fallback outfits
    static readonly UiRandom sifasRnd = new UiRandom();     // Random SIFAS
    static readonly UiRandom costumeRnd = new UiRandom();   // Random Costumes
    static readonly UiRandom stageRnd = new UiRandom();     // an arcade-only song's random deck stage (FindArcDefault)
    List<Slot> Arcade()
    {
        var map = Mapping(); var raw = PlayerPrefs.GetString(ArcadeKey, "") ?? "";
        var saved = raw.Length > 0 ? raw.Split(',') : new string[0];
        var own = SongCostume(); var made = new List<string>();
        foreach (var s in map)
        {
            var p = s.pos < saved.Length ? saved[s.pos].Split(':') : new string[0]; int b;
            if (IsArcadeMember(s.member))
            {   // Saint Snow: by the same rule among the song's outfits for her, saved as "<ArcSuit>:" (no ArcadeOutfits series)
                if (p.Length > 1 && int.TryParse(p[0], out b) && ArcSuitOk(s.member, b) != 0) { s.suit = b; continue; }
                var have = ArcHd.HdOutfitsOf(song.liveId, s.member); var mine = ArcOwnOf(song.liveId, have);
                var pick = mine ?? (have.Count > 0 ? autoRnd.Pick("girl" + s.member + ":" + song.liveId, have) : null);
                if (pick != null) s.suit = ArcSuit(s.member, pick);
                made.Add(s.member + ":" + (pick ?? "none") + (pick == null ? "" : mine != null ? " (song)" : " (random)"));
                continue;
            }
            if (p.Length > 1 && int.TryParse(p[0], out b) && b != 0 && SuitsOf(s.member).Contains(b)) s.suit = b;
            if (p.Length > 1 && (p[1].Length == 0 || Installed(s.member, p[1]) != null)) { s.arc = p[1].Length > 0 ? p[1] : null; continue; }
            s.arc = OriginalArc(s.member, own);
            made.Add(s.member + ":" + (s.arc ?? "none") + (s.arc != null && s.arc == own ? " (song)" : s.arc != null ? " (random)" : ""));
        }
        if (made.Count > 0)
        {
            Save(2, map);
            Debug.Log("[DECK] arcade deck of live " + song.liveId + " (song outfit " + (own ?? "none") + "): " + string.Join(", ", made.ToArray()));
        }
        return map;
    }
    // the arcade's outfit of the song when the member has it, else a random one of her installed arcade outfits (RandomArcPool:
    // no arcade T-shirts unless MvSettings.RandomTshirts); null: none installed
    static string OriginalArc(int member, string own)
    {
        if (MvSettings.OriginalUi) return null;
        var l = ArcHd.OutfitsOf(member);
        if (own != null && l.Contains(own)) return own;
        var p = RandomArcPool(member);
        return p.Count > 0 ? autoRnd.Pick("m" + member, p) : null;
    }

    // CUSTOM "Auto (original)" on Original Arcade (user 2026-12-02): every member back to the arcade's outfit of the song (the
    // rule above, from nothing saved), the SIFAS suits back to the mapping; the arcade's Auto counterpart of AutoSelect
    public void ArcadeAuto()
    {
        if (movie || deckIndex != 2 || MvSettings.OriginalUi) return;
        PlayerPrefs.DeleteKey(ArcadeKey); PlayerPrefs.Save();
        var own = SongCostume();
        Debug.Log("[DECK] auto (original): Original Arcade deck of live " + song.liveId + " reset to " + (own != null ? "the arcade's outfit " + own : "a random arcade outfit each (the arcade names no outfit for this song)"));
        Render();
    }

    // CUSTOM "Select outfit set" (Original Arcade, user 2026-12-03): one arcade outfit series for the whole deck, as the SIFAC MV
    // Viewer's "Same costume for everyone" list. The popup (UiDeckPopups.OpenOutfitSets) has one section per installed series
    // that a member of this deck has: a header with the series' name (ArcadeOutfits/index.json, ArcHd.OutfitTitle) and the
    // picture of every member it is installed for (ArcHd.OutfitIcon, the suit popup's arcade tile picture), no names. Sections are
    // in the viewer's order: by name, ordinal (digits, then capitals, then lower case: "Aozora Jumping Heart" .. "MIRAI TICKET",
    // "Maid in Residence"), then series; the live T-shirt sets (IsArcTshirt) after all the others, in the same order among
    // themselves ("1st Live Tshirt" .. "6th Live Tshirt"; user 2026-12-03). T-shirt sets are listed (a deliberate pick, not a
    // random one). The suit popup lists a member's outfits by series id (ArcHd.OutfitsOf), not by this order.
    // A pick dresses every member of the deck who has the series (ArcHd.OutfitsOf); the others keep their outfit (logged). The
    // arcade girls (Saint Snow) keep their fixed place and take the series only when the song has it for them (ArcHd.HdOutfitsOf),
    // as their suit popup allows. Saved as the per-member picks are (Save 2).
    public void OpenOutfitSets()
    {
        if (movie || deckIndex != 2 || MvSettings.OriginalUi) return;
        var deck = Arcade();
        var have = new HashSet<string>();
        foreach (var s in deck)
        {
            if (IsArcadeMember(s.member)) { foreach (var x in ArcHd.HdOutfitsOf(song.liveId, s.member)) have.Add(x); continue; }
            foreach (var x in ArcHd.OutfitsOf(s.member)) have.Add(x);
        }
        var by = OutfitSetMembers();
        var sets = new List<UiDeckPopups.OutfitSet>();
        foreach (var ser in have)
        {
            List<int> ids; if (!by.TryGetValue(ser, out ids)) continue;   // only the Saint Snow HD outfits of the song: no picture set
            var wear = deck.Where(s => !IsArcadeMember(s.member) && ids.Contains(s.member)).ToList();
            bool cur = wear.Count > 0 && wear.All(s => s.arc == ser);
            sets.Add(new UiDeckPopups.OutfitSet { series = ser, title = ArcHd.OutfitTitle(ser), group = GroupOf(ids[0]), members = ids, current = cur });
        }
        sets.Sort((a, b) =>
        {
            int c = IsArcTshirt(a.series).CompareTo(IsArcTshirt(b.series)); if (c != 0) return c;   // the live T-shirts last (user 2026-12-03)
            c = string.CompareOrdinal(a.title, b.title); return c != 0 ? c : string.CompareOrdinal(a.series, b.series);
        });
        Debug.Log("[DECK] outfit sets of live " + song.liveId + ": " + sets.Count + " (" + string.Join(", ", sets.Select(x => x.series + " " + x.title + " " + x.members.Count + (x.current ? " current" : "")).ToArray()) + ")");
        UiDeckPopups.OpenOutfitSets(sets, ApplyOutfitSet);
    }

    // the installed arcade outfits by series: series -> member ids (ArcadeOutfits/c<member>_<series>/c<member>_<series>.arch)
    static Dictionary<string, List<int>> OutfitSetMembers()
    {
        var r = new Dictionary<string, List<int>>();
        foreach (var id in MemberIds().Where(x => !IsArcadeMember(x)).OrderBy(x => x))
            foreach (var ser in ArcHd.OutfitsOf(id)) { List<int> l; if (!r.TryGetValue(ser, out l)) r[ser] = l = new List<int>(); l.Add(id); }
        return r;
    }

    public void ApplyOutfitSet(string ser)
    {
        if (movie || deckIndex != 2 || MvSettings.OriginalUi || string.IsNullOrEmpty(ser)) return;
        var deck = Arcade(); var done = new List<string>(); var kept = new List<string>();
        foreach (var s in deck)
        {
            if (IsArcadeMember(s.member))
            {
                if (ArcHd.HdOutfitsOf(song.liveId, s.member).Contains(ser)) { s.suit = ArcSuit(s.member, ser); done.Add(s.member + " (arcade member)"); }
                else kept.Add(s.member + ":" + (ArcSeriesOf(s.member, s.suit) ?? "none") + " (arcade member, the song has no " + ser + " for her)");
                continue;
            }
            if (Installed(s.member, ser) != null) { s.arc = ser; done.Add(s.member.ToString()); }
            else kept.Add(s.member + ":" + (s.arc ?? "none") + " (no " + ser + ")");
        }
        Save(2, deck);
        Debug.Log("[DECK] outfit set " + ser + " " + ArcHd.OutfitTitle(ser) + ": dressed " + done.Count + " (" + string.Join(", ", done.ToArray()) + ")"
            + (kept.Count > 0 ? "; kept " + string.Join(", ", kept.ToArray()) : ""));
        Render();
    }

    // the Auto (original) button of the tab: Original SIFAS = the game's auto-select (AutoSelect), Original Arcade = ArcadeAuto
    public void AutoButton() { if (deckIndex == 1) AutoSelect(); else if (deckIndex == 2) ArcadeAuto(); }

    // CUSTOM: the arcade's live T-shirt outfits. The arcade's card table (ll3.exe rva b4dad8, engine_tables.txt "## card", +0x18
    // dress name) names six series "<n> Live Tシャツ": d110, d151, d152, d153, d155, d156 (Aqours; no mu's series), the only dress
    // names with Tシャツ (notes/arcade_coverage/outfit_picker/README.md). ArcadeOutfits/index.json carries those names
    // ("4th Live Tshirt", written from the same catalogue), so the class is read from there, not listed here.
    internal static bool IsArcTshirt(string ser)
    {
        if (string.IsNullOrEmpty(ser)) return false;
        var t = ArcHd.OutfitTitle(ser) ?? "";
        return t.IndexOf("Tshirt", StringComparison.OrdinalIgnoreCase) >= 0 || t.IndexOf("T-shirt", StringComparison.OrdinalIgnoreCase) >= 0 || t.Contains("Tシャツ");
    }
    // the installed arcade outfits a random pick (Random Costumes, Random Arcade, the Original Arcade fallback, showcase Auto mix)
    // chooses from: without the arcade T-shirts unless MvSettings.RandomTshirts; when that leaves nothing, all of them
    internal static List<string> RandomArcPool(int member) { return RandomArcPool(member, MvSettings.RandomTshirts); }
    internal static List<string> RandomArcPool(int member, bool tshirts)
    {
        var all = ArcHd.OutfitsOf(member);
        if (tshirts) return all;
        var p = all.Where(x => !IsArcTshirt(x)).ToList();
        return p.Count > 0 ? p : all;
    }

    // CUSTOM "Random Arcade" (deck 2): every member a random installed arcade outfit of hers (RandomArcPool), another than now
    // when she has more
    public void RandomArcade()
    {
        if (movie || deckIndex != 2 || MvSettings.OriginalUi) return;
        var deck = Arcade(); var picks = new List<string>();
        foreach (var s in deck)
        {
            if (IsArcadeMember(s.member)) { picks.Add(RandomGirlOutfit(s, arcRnd)); continue; }
            var l = RandomArcPool(s.member); if (l.Count > 1 && s.arc != null) l.Remove(s.arc);
            if (l.Count == 0) { picks.Add(s.member + " (no arcade outfit installed)"); continue; }
            s.arc = arcRnd.Pick("m" + s.member, l); picks.Add(s.member + ":" + s.arc);
        }
        Save(2, deck);
        Debug.Log("[DECK] random arcade: " + string.Join(", ", picks.ToArray()));
        Render();
    }

    // CUSTOM "Random SIFAS" (deck 1, the game's auto-select spot; the game's button with -originalui): every member of the
    // Original SIFAS deck a random SIFAS suit of hers (RandomPool: local, the T-shirt / uniform settings), another than now
    public void RandomSifas()
    {
        if (movie || deckIndex != 1 || MvSettings.OriginalUi) return;
        var deck = Original(); var picks = new List<string>();
        foreach (var s in deck)
        {
            if (IsArcadeMember(s.member)) { picks.Add(s.member + " (arcade member, kept)"); continue; }
            var l = BoardOff(s.member) ? BoardOffPool(s.member) : RandomPool(s.member); if (l.Count > 1) l.Remove(s.suit);
            if (l.Count == 0) { picks.Add(s.member + ":" + s.suit + " (no local suit, kept)"); continue; }
            s.suit = sifasRnd.Pick("m" + s.member, l); picks.Add(s.member + ":" + s.suit);
        }
        Save(1, deck);
        Debug.Log("[DECK] random SIFAS: " + string.Join(", ", picks.ToArray()));
        Render();
    }

    // one entry per lineup position; a position the deck leaves out (a donor member not in an arcade-only song) keeps the
    // mapping member with no saved suit, so the entries stay where Custom / Original read them
    void Save(int index, List<Slot> deck)
    {
        var full = FullMapping(); var by = deck.ToDictionary(s => s.pos);
        Func<Slot, string> entry = f =>
        {
            Slot s; bool has = by.TryGetValue(f.pos, out s);
            if (index == 0) return has ? s.member + ":" + (IsNonPlayableSuit(s.suit) ? 0 : s.suit) + ":" + (s.arc ?? "") : f.member + ":0";
            if (index == 2 && has && IsArcadeMember(s.member)) return s.suit + ":";   // Saint Snow: her outfit (ArcSuit), always kept
            if (index == 2) return has && !IsArcadeMember(s.member) ? (s.suit != s.mapSuit && !IsNonPlayableSuit(s.suit) ? s.suit : 0) + ":" + (s.arc ?? "") : "0";
            return has && s.suit != s.mapSuit ? s.suit.ToString() : "0";
        };
        PlayerPrefs.SetString(index == 0 ? CustomKey : index == 2 ? ArcadeKey : OriginalKey, string.Join(",", full.Select(entry).ToArray()));
        PlayerPrefs.Save();
    }

    // EditButton = auto-select costumes: OnClickAutoSelectButton 0x243A6EC -> UpdateDeckAuto 0x25F19A0 (Original only): every
    // position back to the mapping suit (owned; offline all are) else m_member_init, saved; then all lists re-applied.
    public void AutoSelect()
    {
        if (deckIndex != 1) return;
        PlayerPrefs.DeleteKey(OriginalKey); PlayerPrefs.Save(); Debug.Log("[DECK] auto-select: Original deck reset to the mapping suits");
        Render();
    }

    // the EditButton (also UiTest dedit): Random Costumes / Random SIFAS / Random Arcade by tab; the game's auto-select with -originalui
    public void EditButton() { if (deckIndex == 0) RandomCostumes(); else if (deckIndex == 2) RandomArcade(); else if (MvSettings.OriginalUi) AutoSelect(); else RandomSifas(); }

    // UpdateDeckMember 0x25EFBD8 (Custom only)
    void UpdateDeckMember(int slot, int member)
    {
        var deck = Custom(); if (slot >= deck.Count || deck[slot].member == member) return;
        int k = deck.FindIndex(s => s.member == member);
        if (k >= 0)
        {   // the two members swap slots with their outfits (SIFAS suit and arcade outfit)
            var m = deck[k].member; var s = deck[k].suit; var a = deck[k].arc;
            deck[k].member = deck[slot].member; deck[k].suit = deck[slot].suit; deck[k].arc = deck[slot].arc;
            deck[slot].member = m; deck[slot].suit = s; deck[slot].arc = a;
        }
        else { deck[slot].member = member; deck[slot].suit = DefaultSuit(member); deck[slot].arc = LegacyArc(member); }
        Save(0, deck); Debug.Log("[DECK] member slot " + (slot + 1) + " -> " + member + (k >= 0 ? " (swapped with slot " + (k + 1) + ")" : ""));
        Render();
    }

    // UpdateDeckSuit 0x25F0BE8; arc: the arcade outfit picked in the suit popup (Custom deck only, null = the SIFAS suit)
    void UpdateDeckSuit(int index, int slot, int suit, string arc)
    {
        var deck = Deck(index); if (slot >= deck.Count) return;
        deck[slot].suit = suit; if (index != 1) deck[slot].arc = Installed(deck[slot].member, arc);
        Save(index, deck); Debug.Log("[DECK] suit tab " + index + " slot " + (slot + 1) + " -> " + suit + (index != 1 && deck[slot].arc != null ? " arcade " + deck[slot].arc : ""));
        Render();
    }

    public void OpenMemberPopup(int slot)
    {
        if (deckIndex != 0) return;
        var deck = Custom(); if (slot >= deck.Count) return;
        if (IsArcadeMember(deck[slot].member)) { FixedSlotNotice(deck[slot].member, slot); return; }
        UiDeckPopups.OpenMemberSelect(deck[slot].member, m => UpdateDeckMember(slot, m));
    }

    public void OpenSuitPopup(int slot)
    {
        var deck = Deck(deckIndex); if (slot >= deck.Count) return; int tab = deckIndex;
        int m = deck[slot].member;
        if (IsArcadeMember(m))
        {   // Saint Snow: her outfits of this song (one tile each, her ArcSuits) on every tab; picked like a SIFAS suit
            var only = ArcHd.HdOutfitsOf(song.liveId, m).Select(x => ArcSuit(m, x)).Where(x => x != 0).ToList();
            if (only.Count < 2) { FixedSlotNotice(m, slot); return; }
            UiDeckPopups.OpenSuitChange(m, deck[slot].suit, null, false, 0, (s, v, a) => UpdateDeckSuit(tab, slot, s, null), only);
            return;
        }
        // GetRinaBoardToggleVO: only 209 has a toggle (view = the member's global ViewStatus); others pass 0 (toggle hidden).
        // Arcade outfit tiles on the Custom and Original Arcade tabs (the Original SIFAS deck plays SIFAS outfits).
        string note; SuitNotes.TryGetValue(song.liveId, out note);
        UiDeckPopups.OpenSuitChange(m, deck[slot].suit, tab != 1 ? deck[slot].arc : null, tab != 1, m == RinaBoard.Member ? RinaBoard.View : 0,
            (s, v, a) => { if (m == RinaBoard.Member) RinaBoard.View = v; UpdateDeckSuit(tab, slot, s, a); }, null, note);
    }

    // Remaster: a one-line note in the suit picker (not for the arcade girls' own outfits above) of songs where SIFAS outfits
    // have a known fault (user 12-08: "just a small note that SIFAS outfits are bugged somewhere is fine"). 91370 Daydream
    // Warrior and 91380 Awaken the power hold deep kneels, and the knee pokes through SIFAS skirts and dresses whose upper
    // cloth is skinned to the hips (notes/overnight/agents_1208/knee.md, sk.md, xk.md); arcade outfits are not affected.
    const string KneeNote = "SIFAS outfits: the knee can show through skirts in this song's kneels. Arcade outfits are not affected.";
    static readonly Dictionary<int, string> SuitNotes = new Dictionary<int, string> { { 91370, KneeNote }, { 91380, KneeNote } };

    // CUSTOM: an arcade girl's place (Saint Snow) cannot be switched (the song's lineup is the arcade's): a click on her member
    // says so instead of doing nothing (her outfit: OpenSuitPopup, unless the song has only one for her)
    void FixedSlotNotice(int member, int slot)
    {
        Debug.Log("[DECK] slot " + (slot + 1) + ": arcade member " + member + ", fixed place (notice shown)");
        if (UiDeckPopups.Current != null || UiLoading.Busy) return;
        var name = Member(member) != null ? Member(member).S("name") : null;
        UiMessagePopup.Show(name ?? "Arcade member", (name ?? "She") + " is in this song as the arcade has her: her place stays as it is.", UiStrings.Dic(132) ?? "OK", null, null, null);
    }

    // Random Costumes / Random Arcade for an arcade girl (Saint Snow): another of her outfits of this song, at random
    string RandomGirlOutfit(Slot s, UiRandom rnd)
    {
        var l = ArcHd.HdOutfitsOf(song.liveId, s.member); var cur = ArcSeriesOf(s.member, s.suit);
        if (l.Count > 1 && cur != null) l.Remove(cur);
        if (l.Count == 0) return s.member + " (arcade member, no outfit of this song)";
        var pick = rnd.Pick("girl" + s.member + ":" + song.liveId, l); s.suit = ArcSuit(s.member, pick);
        return s.member + ":" + pick + " (arcade member)";
    }

    static readonly System.Text.RegularExpressions.Regex MemberListRe = new System.Text.RegularExpressions.Regex(@"LiveMvDeckMemberListParts(#\d+)?$");
    List<GameObject> memberLists; int memberListsOf = -1;
    // OnDeckUpdate: re-apply every tab, then the Play / Download state of the selected deck
    void Render()
    {
        var tabs = tree.Find("TabGroup/MyDeckToggle");
        if (tabs != null)
        {
            SetToggleState(FindChild(tabs.transform, "LeftToggleButton"), deckIndex == 0, null);
            SetToggleState(FindChild(tabs.transform, "RightToggleButton"), deckIndex == 1, null);
            if (arcadeTab != null) SetToggleState(arcadeTab, deckIndex == 2, null);
        }
        tree.SetText("DeckNameTextView", deckIndex == 0 ? "" : (song.raw.S("original_deck_name") ?? ""));
        // the two member lists, found once per built tree (the regex ran over every node at each selection; audit 12-05 Part 3)
        if (memberLists == null || memberListsOf != tree.byPath.Count)
        {
            memberListsOf = tree.byPath.Count;
            memberLists = tree.byPath.Where(kv => MemberListRe.IsMatch(kv.Key)).OrderBy(kv => kv.Key.Length).ThenBy(kv => kv.Key).Select(kv => kv.Value).ToList();
        }
        var lists = memberLists;
        // CUSTOM: the Original Arcade deck (2) is shown in the Original list (1), the game has two lists
        int shown = Math.Min(deckIndex, 1);
        for (int i = 0; i < lists.Count; i++)
        {
            lists[i].SetActive(i == shown);
            if (i < 2) { int d = i == 1 && deckIndex == 2 ? 2 : i; ShowList(lists[i], Deck(d), d); }
        }
        // ApplyAutoSelectButton 0x243A474: Original only. CUSTOM (hidden with -originalui): on Customize the same button
        // spot holds "Random Costumes" (RandomCostumes, SIFAS and arcade outfits), on Original SIFAS "Random SIFAS"
        // (RandomSifas), on Original Arcade "Random Arcade" (RandomArcade), each next to AutoButton (below)
        // CUSTOM (user 2026-12-02): Original SIFAS and Original Arcade get two buttons, "Auto (original)" (AutoButton: the
        // game's auto-select / ArcadeAuto) and the tab's Random button; Customize keeps the one Random Costumes button
        bool custom = !MvSettings.OriginalUi;
        SetActive("EditButton", (deckIndex >= 1 || custom) && !movie);
        var eb = tree.Find("EditButton");
        var label = !custom ? editLabel : deckIndex == 0 ? "Random Costumes" : deckIndex == 1 ? "Random SIFAS" : "Random Arcade";
        if (eb != null && label != null) foreach (var t in eb.GetComponentsInChildren<Text>(true)) t.text = label;
        LayoutAutoButton(eb, custom && deckIndex >= 1 && !movie);
        ApplyFooterButton();
    }

    // ---------------------------------------------------------------- CUSTOM Auto (original) button (user 2026-12-02)
    // A copy of the game's EditButton (same frame, font, colours, shrink-to-fit label) named AutoButton. On the two Original tabs
    // the pair sits right of Play in the space the EditButton had: LiveMvDeckSelect.json FooterButtons (1334 wide reference, x
    // from the centre): PlayButton 408 wide at 0 ([-204, 204]), EditButton 232 wide at 384 ([268, 500]); the pair is two
    // 196-wide buttons 10 apart from 228 on ([228, 424] Auto, [434, 630] Random): 24 from Play, 37 from the right edge; the
    // labels shrink to fit as the EditButton's does (UiTextShrink). On Customize the EditButton goes back to its own rect.
    RectTransform autoButton, setButton;
    Vector2 editPos, editSize;
    const float PairLeft = 228f, PairWidth = 196f, PairGap = 10f, TrioWidth = 136f;
    void CreateAutoButton(GameObject eb)
    {
        if (eb == null || MvSettings.OriginalUi) return;
        var ert = (RectTransform)eb.transform; editPos = ert.anchoredPosition; editSize = ert.sizeDelta;
        var go = Instantiate(eb, eb.transform.parent, false); go.name = "AutoButton"; go.SetActive(false);
        go.transform.SetSiblingIndex(eb.transform.GetSiblingIndex() + 1);
        autoButton = (RectTransform)go.transform;
        foreach (var t in go.GetComponentsInChildren<Text>(true)) t.text = "Auto (original)";
        var b = go.GetComponent<Button>() ?? UiBuilder.NoTint(go.AddComponent<Button>());
        b.onClick.RemoveAllListeners(); b.onClick.AddListener(Locked(AutoButton));
        // CUSTOM (user 2026-12-03): "Select outfit set" on Original Arcade, the same copy of the EditButton
        var sg = Instantiate(eb, eb.transform.parent, false); sg.name = "OutfitSetButton"; sg.SetActive(false);
        sg.transform.SetSiblingIndex(go.transform.GetSiblingIndex() + 1);
        setButton = (RectTransform)sg.transform;
        foreach (var t in sg.GetComponentsInChildren<Text>(true)) t.text = "Select outfit set";
        var sb = sg.GetComponent<Button>() ?? UiBuilder.NoTint(sg.AddComponent<Button>());
        sb.onClick.RemoveAllListeners(); sb.onClick.AddListener(Locked(OpenOutfitSets));
    }
    void LayoutAutoButton(GameObject eb, bool pair)
    {
        if (autoButton == null || eb == null) return;
        var ert = (RectTransform)eb.transform;
        bool trio = pair && deckIndex == 2;
        autoButton.gameObject.SetActive(pair);
        if (setButton != null) setButton.gameObject.SetActive(trio);
        if (!pair) { ert.anchoredPosition = editPos; ert.sizeDelta = editSize; return; }
        // two buttons: 196 wide from 228; three (Original Arcade: Auto, Random Arcade, Select outfit set): 136 wide from 228,
        // 10 apart, to 656 (11 from the right edge of the 1334 reference)
        float w = trio ? TrioWidth : PairWidth;
        autoButton.sizeDelta = new Vector2(w, editSize.y); autoButton.anchoredPosition = new Vector2(PairLeft + w * 0.5f, editPos.y);
        ert.sizeDelta = new Vector2(w, editSize.y); ert.anchoredPosition = new Vector2(PairLeft + w * 1.5f + PairGap, editPos.y);
        if (trio) { setButton.sizeDelta = new Vector2(w, editSize.y); setButton.anchoredPosition = new Vector2(PairLeft + w * 2.5f + 2 * PairGap, editPos.y); }
    }

    // OnApplyFooterButton 0x25D1540: showDl = movie mode && !HasDownloadedMovie -> DownloadButton, else PlayButton. Missing 3D
    // outfits keep PlayButton: Play downloads them (<ClickedPlayButton>d__29 0x25D25E0). Player choice: a 3D MV whose stage is
    // not downloaded shows DownloadButton as well (the game downloads that data with the song, from the song select, which
    // the player does not port). With -originalui that custom button is off: the game rule (PlayButton for every 3D stage),
    // and Play downloads a missing stage like missing outfits (Play below), as the game's live data comes with the song.
    void ApplyFooterButton()
    {
        bool dl = Downloaded(CurrentDir());
        bool showDl = MvSettings.OriginalUi ? movie && !dl : !dl;
        SetActive("PlayButton", !showDl);
        SetActive("DownloadButton", showDl);
    }

    // ---------------------------------------------------------------- downloads (MvApp.Downloads, Download/Ui/UiDownloads.cs)
    // DownloadButton. Game (<Setup>b__23_1 0x25D20C4 -> g__Download|6 0x25D23FC): the movie package with ProgressType Micro,
    // then OnApplyFooterButton: the footer switches to Play, playback does not start. Player choice for 3D: the same flow for
    // the stage's MV data plus the deck's missing outfits. Movie MVs (USM -> MP4) are not supported by the downloader yet.
    public void OnDownloadButton()
    {
        if (UiDownloadJob.Running != null || UiLoading.Busy || UiDeckPopups.Current != null) return;
        if (movie)
        {
            Debug.Log("[DL] video clip " + CurrentDir() + ": movie MVs (USM -> MP4) are not supported by the in-exe downloader yet; fetch it with scripts/mvlib.py");
            UiMessagePopup.Show(UiStrings.Dic(340006) ?? "Download Video Clip", "Video clip downloads are not supported in the player yet.", UiStrings.Dic(132) ?? "OK", null, null, null);
            return;
        }
        var plans = PlanCurrent(); if (plans == null) return;
        UiDownloadJob.Confirm(plans, UiLoading.GuardedMicroProgress, "MV " + CurrentDir(), () => Render(), () => Render());
    }

    // The plans for the selected stage and deck: the MV (mvlib fetch live asset3d) with the deck's missing m_suit outfits as
    // extra suits, plus their m_suit_view models (ViewStatus 2) when the deck shows any. Game (GetLiveMemberModelPackageDownloader
    // 0x2B91378): "suit:{SuitId}" packages for the deck's suits.
    List<SifasDownload.MvPlan> PlanCurrent()
    {
        var lm = MvApp.Downloads;
        if (lm == null || stages.Count == 0) { Debug.Log("[DL] no download index: " + CurrentDir() + MissingSuitsText() + " cannot be downloaded in the player"); NotAvailable(); return null; }
        var deck = Deck(deckIndex); var missing = MissingSuits();
        var extra = deck.Where(s => !View2(s) && missing.Contains(s.suit)).Select(s => s.suit).Distinct().ToList();
        var views = deck.Where(s => View2(s) && missing.Contains(s.suit)).Select(s => s.suit).Distinct().ToList();
        try
        {
            var plans = new List<SifasDownload.MvPlan>();
            var mv = stages[stageIndex];
            if (song.arcadeOnly)
            {   // the arcade live id is not in the download index: the stand-in's own data comes with the build, so the plan is
                // the donor MV it borrows (when its bundles are not all here) and the deck's outfits as separate downloads
                // (extras/suits, kept by gc like "Download all")
                var donor = mv.S("donor_dir") ?? ""; int us = donor.IndexOf('_'), donorLive;
                if (!Downloaded(CurrentDir()))
                {
                    if (us <= 0 || !int.TryParse(donor.Substring(0, us), out donorLive)) throw new ArgumentException("no donor MV for the stand-in " + CurrentDir());
                    plans.Add(lm.Plan(donorLive, (int)mv.N("live_3d_asset_id")));
                }
                if (extra.Count > 0) plans.Add(lm.PlanSuits(extra));
            }
            else plans.Add(lm.Plan(song.liveId, (int)mv.N("live_3d_asset_id"), extra.Count > 0 ? extra : null));
            if (views.Count > 0) plans.Add(lm.PlanSuitViews(views));
            return plans;
        }
        catch (Exception e)
        {   // a message, not a silent dead Play / Download button
            Debug.LogError("[DL] plan " + CurrentDir() + " failed: " + e);
            UiMessagePopup.Show(UiStrings.Dic(373) ?? "Error", "This MV cannot be downloaded.\n<size=20>" + e.Message + "</size>", UiStrings.Dic(132) ?? "OK", null, null, null);
            return null;
        }
    }

    // the deck needs MV data or outfits that are not on disk and cannot be downloaded here (no download index, or the index
    // does not list them): say so (OK only) instead of a Play / Download press that does nothing
    void NotAvailable()
    {
        var m = MissingSuits();
        UiMessagePopup.Show(UiStrings.Dic(373) ?? "Error", "This deck cannot be played: its data is not on disk and cannot be downloaded."
            + (m.Count > 0 ? "\n<size=20>Outfits not available: " + string.Join(", ", m.Select(x => x.ToString()).ToArray()) + "</size>" : ""),
            UiStrings.Dic(132) ?? "OK", null, null, null);
    }

    void ShowList(GameObject list, List<Slot> deck, int index)
    {
        var parts = list.GetComponentsInChildren<Transform>(true).Where(t => t.name.StartsWith("LiveMvDeckMemberParts")).ToList();
        int n = deck.Count;
        float w = n == 10 ? 114 : n == 11 ? 102 : n == 12 ? 94 : 128;      // ApplyRootSize: IconSizeMember10/11/12, IconSizeNormal
        for (int i = 0; i < parts.Count; i++)
        {
            bool on = i < n;
            parts[i].gameObject.SetActive(on);
            if (!on) continue;
            var s = deck[i];
            var rt = (RectTransform)parts[i]; rt.sizeDelta = new Vector2(w, rt.sizeDelta.y);
            var le = parts[i].GetComponent<LayoutElement>(); if (le != null) le.preferredWidth = w;
            var mem = Member(s.member);
            var grad = FindChild(parts[i], "UICommonPartsSheet2"); var gd = grad != null ? grad.GetComponent<UiGradation>() : null;
            if (gd != null && mem != null) { gd.StartColor = Col(mem.L("bg_color_top"), gd.StartColor); gd.EndColor = Col(mem.L("bg_color_bottom"), gd.EndColor); }
            // ApplyMemberImage 0x2439428: memberCenterObject.SetActive(vo.IsCenter); CenterText = 690021
            var center = FindChild(parts[i], "Center"); if (center != null) center.gameObject.SetActive(s.center);
            var ct = FindChild(parts[i], "CenterText"); if (ct != null) { var t = ct.GetComponent<Text>(); if (t != null) t.text = UiStrings.Dic(690021) ?? "Center"; }
            var standing = FindChild(parts[i], "StangingImage"); var img = standing != null ? standing.GetComponent<RawImage>() : null;
            var tex = StandingImage(s.member);
            if (img != null)
            {
                img.texture = tex; img.enabled = tex != null;
                if (tex != null) { var srt = (RectTransform)standing; srt.sizeDelta = new Vector2(tex.width, tex.height); srt.localScale = Vector3.one * (409f / tex.height); }
            }
            var suitRoot = FindChild(parts[i], "SuitThumbnail"); if (suitRoot != null) ((RectTransform)suitRoot).sizeDelta = new Vector2(w, w);
            var suit = FindChild(parts[i], "SuitImage"); var si = suit != null ? suit.GetComponent<RawImage>() : null;
            var stex = SuitThumb(s.suit);
            // an arcade outfit shows its own picture, not the SIFAS suit underneath (user 2026-11-20); the slot's own pick
            // (Custom deck, Slot.arc), never on the Original deck
            var aser = index != 1 ? s.arc : null;   // Custom and Original Arcade decks
            var aico = aser != null ? ArcHd.OutfitIcon(s.member, aser) : null;
            if (aico != null) stex = aico;
            if (si != null) { si.texture = stex; si.enabled = stex != null; }
            if (suitRoot != null) ArcadeBadge(suitRoot, aser != null);
            var osi = FindChild(parts[i], "OriginalSuitImage");
            if (osi != null)
            {
                // ShowDefaultSuitIconForOriginal 0x24399F8: OriginalMemberSuitVO != null (mapping suit HasValue) && MasterIds differ
                bool showOrig = index == 1 && s.mapHasSuit && s.suit != s.mapSuit;
                osi.gameObject.SetActive(showOrig);
                var oi = osi.GetComponent<RawImage>(); if (showOrig && oi != null) oi.texture = SuitThumb(s.mapSuit);
            }
            int k = i;
            var mb = FindChild(parts[i], "MemberButton");
            if (mb != null) { var b = Btn(mb.gameObject); b.onClick.RemoveAllListeners(); b.enabled = index == 0; b.onClick.AddListener(Locked(() => OpenMemberPopup(k))); }
            var sb = FindChild(parts[i], "SuitThumbnailButton");
            if (sb != null) { var b = Btn(sb.gameObject); b.onClick.RemoveAllListeners(); b.onClick.AddListener(Locked(() => OpenSuitPopup(k))); }
        }
    }

    // Remaster: a strip over the suit thumbnail when the slot wears an arcade outfit (Slot.arc, suit popup / Random Costumes)
    void ArcadeBadge(Transform suitRoot, bool on)
    {
        var b = suitRoot.Find("ArcadeBadge");
        if (b == null)
        {
            if (!on) return;
            var go = new GameObject("ArcadeBadge", typeof(RectTransform), typeof(Image)); go.transform.SetParent(suitRoot, false);
            var rt = (RectTransform)go.transform; rt.anchorMin = new Vector2(0, 0); rt.anchorMax = new Vector2(1, 0); rt.pivot = new Vector2(0.5f, 0); rt.sizeDelta = new Vector2(0, 26);
            var img = go.GetComponent<Image>(); img.color = new Color32(0xE4, 0x00, 0x7F, 0xE0); img.raycastTarget = false;
            var t = new GameObject("Label", typeof(RectTransform)).AddComponent<Text>(); t.transform.SetParent(go.transform, false);
            var lrt = (RectTransform)t.transform; lrt.anchorMin = Vector2.zero; lrt.anchorMax = Vector2.one; lrt.sizeDelta = Vector2.zero;
            var fontRef = tree.root.GetComponentInChildren<Text>(true);
            t.font = fontRef != null ? fontRef.font : UiBuilder.GetFont(null); t.fontSize = 18; t.alignment = TextAnchor.MiddleCenter; t.color = Color.white;
            t.text = "ARCADE"; t.raycastTarget = false;
            b = go.transform;
        }
        b.SetAsLastSibling(); b.gameObject.SetActive(on);
    }

    static Button Btn(GameObject g)
    {
        var b = g.GetComponent<Button>();
        if (b == null) { b = UiBuilder.NoTint(g.AddComponent<Button>()); b.targetGraphic = g.GetComponent<Graphic>(); }
        return b;
    }

    static Color Col(List<object> c, Color fallback)
    {
        if (c == null || c.Count < 3) return fallback;
        return new Color(Convert.ToSingle(c[0]), Convert.ToSingle(c[1]), Convert.ToSingle(c[2]), c.Count > 3 ? Convert.ToSingle(c[3]) : 1f);
    }

    // a chosen outfit plays if the MV's own manifest has it (the mapping suits) or its model is in the local library
    List<int> MissingSuits()
    {
        if (movie) return new List<int>();
        var deck = Deck(deckIndex); var map = new HashSet<int>(Mapping().Select(s => s.suit));
        // an arcade member's outfit is a file of the song's own hd folder (ArcHd.HdFile), never a download
        return deck.Where(s => !(IsArcadeMember(s.member) && ArcSuitOk(s.member, s.suit) != 0)).Where(s => View2(s) ?!SuitLocal(s.suit, true) : (!map.Contains(s.suit) && !SuitLocal(s.suit, false))).Select(s => s.suit).ToList();
    }

    string MissingSuitsText() { var m = MissingSuits(); return m.Count == 0 ? "" : "; outfits not downloaded: " + string.Join(",", m.Select(x => x.ToString()).ToArray()); }

    // ---------------------------------------------------------------- members.json
    static Dictionary<int, Dictionary<string, object>> members;          // id -> entry (m_member preferred over m_member_non_playable)
    static Dictionary<int, Dictionary<string, object>> suitsById;        // suit id -> suit entry
    static Dictionary<int, int> suitMember; static HashSet<int> npSuits;
    static Dictionary<int, List<int>> suitsByMember;
    static List<KeyValuePair<int, string>> groups;
    static Dictionary<int, List<KeyValuePair<int, string>>> startSe;     // m_live_start_se: member -> (love_level, voice_asset_path)
    static Dictionary<int, List<string>> startSeNp;                     // m_live_start_se_non_playable: member -> voice_asset_path

    static void LoadMembers()
    {
        if (members != null) return;
        members = new Dictionary<int, Dictionary<string, object>>(); suitsById = new Dictionary<int, Dictionary<string, object>>();
        suitMember = new Dictionary<int, int>(); npSuits = new HashSet<int>(); suitsByMember = new Dictionary<int, List<int>>();
        groups = new List<KeyValuePair<int, string>>();
        startSe = new Dictionary<int, List<KeyValuePair<int, string>>>(); startSeNp = new Dictionary<int, List<string>>();
        var f = Path.Combine(MvApp.UiDataDir, "members.json");
        var j = MiniJson.ParseFile(f);   // missing or broken (logged): the empty tables above, no exception on every later call
        if (j == null) return;
        var gl = j.L("groups");
        if (gl != null) groups = gl.OrderBy(g => g.N("display_order")).Select(g => new KeyValuePair<int, string>((int)g.N("id"), g.S("name"))).ToList();
        var l = j as List<object> ?? j.L("members");
        if (l == null) return;
        l = new List<object>(l); l.AddRange(ArcadeMembers());
        // GetLiveMvMemberGroupVOs: m_member Union m_member_non_playable by id (an id in both, e.g. 210, is one member: the
        // playable row and its m_suit list win; the non-playable suits stay known for the lineups that use them)
        foreach (var o in l.OfType<Dictionary<string, object>>().OrderBy(o => o.S("source") == "non_playable" ? 1 : 0))
        {
            int id = (int)o.N("member_master_id"); bool np = o.S("source") == "non_playable";
            bool primary = !members.ContainsKey(id);
            if (primary) { members[id] = o; suitsByMember[id] = new List<int>(); }
            // centre voice cues (GetCenterVoiceSoundCueVO 0x25ED8E8), from either source row of the id
            var se = o.L("live_start_se");
            if (se != null) foreach (var r in se.OfType<Dictionary<string, object>>()) { if (!startSe.ContainsKey(id)) startSe[id] = new List<KeyValuePair<int, string>>(); startSe[id].Add(new KeyValuePair<int, string>((int)r.N("love_level"), r.S("voice_asset_path"))); }
            var sen = o.L("live_start_se_non_playable");
            if (sen != null) foreach (var c in sen) { var cue = c as string; if (cue == null) continue; if (!startSeNp.ContainsKey(id)) startSeNp[id] = new List<string>(); startSeNp[id].Add(cue); }
            var sl = o.L("suits"); if (sl == null) continue;
            foreach (var s in sl)
            {
                var sid = (int)s.N("suit_master_id"); suitsById[sid] = s as Dictionary<string, object>; suitMember[sid] = id;
                if (np) npSuits.Add(sid);
                if (primary) suitsByMember[id].Add(sid);
            }
        }
    }

    // CUSTOM (remaster, user 2026-11-21): the arcade-only girls (Saint Snow: 111 Sarah, 112 Leah), from
    // <exe>/ArcadeMembers/members.json: the same shape as members.json (groups + members, "source": "arcade"), pictures relative
    // to that folder (arc_members.py, from the catalogue shots). One suit per arcade outfit (ArcSuit). They show in the decks
    // of the songs that play them (SongSelectUi.AddArcadeOnly writes them into the lineup), in fixed slots (they cannot be
    // switched, and the member popup does not offer them), dressed in any of their outfits the song has (ArcOwnOf below).
    public static string ArcadeMembersDir { get { return Path.Combine(GameDir.Root, "ArcadeMembers"); } }
    static HashSet<int> arcadeIds = new HashSet<int>();
    public static bool IsArcadeMember(int id) { LoadMembers(); return arcadeIds.Contains(id); }
    // suit id of an arcade member's outfit: 900000000 + member * 1000 + series number (d217 -> 217); no SIFAS suit is that high
    public static int ArcSuit(int member, string series) { int n; return int.TryParse((series ?? "").TrimStart('d'), out n) ? 900000000 + member * 1000 + n : 0; }
    // the series of an arcade member's suit id (ArcSuit), null when it is not one of hers
    public static string ArcSeriesOf(int member, int suit) { return suit >= 900000000 && (suit - 900000000) / 1000 == member ? "d" + (suit % 1000).ToString("000") : null; }

    // CUSTOM (Saint Snow outfits, 2026-12-02; notes/arcade_coverage/saintsnow/NOTES.md): the arcade dresses Sarah and Leah by
    // the player's cards like every girl (card table: d200, d217, d260), so their slot is re-dressed like the others, among the
    // outfits exported for the song (ArcHd.HdOutfitsOf: Arcade/<live>/hd/c<id>_<series>.arch). Their place stays fixed: the
    // song's lineup is the arcade's, and no other song has them.
    // The arcade's own outfit of a song for her: the song's series (Arcade/song_table.json costume: the demo table's, else the
    // series named after the song) when she has it, else her series whose arcade dress name (ArcadeOutfits/index.json, from the
    // card table) is the song's title (91380 "Awaken the power": the Aqours have d117, Saint Snow d217); null: the arcade
    // names none (91940).
    public static string ArcOwnOf(int live, IList<string> have)
    {
        if (have == null || have.Count == 0) return null;
        var own = SongCostume(live); if (own != null && have.Contains(own)) return own;
        var e = SongTable(live); var t = e != null ? e.S("title") : null;
        if (!string.IsNullOrEmpty(t)) foreach (var s in have) if (string.Equals(ArcHd.OutfitTitle(s), t, StringComparison.OrdinalIgnoreCase)) return s;
        return null;
    }
    // her outfit when nothing is picked (the song's lineup, Original SIFAS, Customize, direct runs): the arcade's own, else her
    // first series (d200, the lowest card number of hers)
    public static string ArcDefaultOf(int live, IList<string> have) { return ArcOwnOf(live, have) ?? (have != null && have.Count > 0 ? have[0] : null); }
    // an arcade member's suit when the song has that outfit for her, else 0
    int ArcSuitOk(int member, int suit) { var s = ArcSeriesOf(member, suit); return s != null && ArcHd.HdOutfitsOf(song.liveId, member).Contains(s) ? suit : 0; }
    static List<object> ArcadeMembers()
    {
        var res = new List<object>(); arcadeIds = new HashSet<int>();
        var f = Path.Combine(ArcadeMembersDir, "members.json");
        if (!File.Exists(f)) return res;
        try
        {
            var j = MiniJson.Parse(File.ReadAllText(f));
            var gl = j.L("groups");
            if (gl != null) foreach (var g in gl.OfType<Dictionary<string, object>>()) if (!groups.Any(x => x.Key == (int)g.N("id"))) groups.Add(new KeyValuePair<int, string>((int)g.N("id"), g.S("name")));
            System.Action<Dictionary<string, object>, string> abs = (d, k) => { var v = d.S(k); if (!string.IsNullOrEmpty(v)) d[k] = Path.Combine(ArcadeMembersDir, v); };
            foreach (var m in (j.L("members") ?? new List<object>()).OfType<Dictionary<string, object>>())
            {
                abs(m, "thumbnail"); abs(m, "standing_thumbnail");
                var sl = m.L("suits"); if (sl != null) foreach (var s in sl.OfType<Dictionary<string, object>>()) abs(s, "thumbnail");
                arcadeIds.Add((int)m.N("member_master_id")); res.Add(m);
            }
            Debug.Log("[DECK] arcade members: " + string.Join(",", arcadeIds.Select(x => x.ToString()).ToArray()));
        }
        catch (Exception e) { Debug.LogWarning("[DECK] " + f + ": " + e.Message); }
        return res;
    }

    public static Dictionary<string, object> Member(int id) { LoadMembers(); Dictionary<string, object> m; return members.TryGetValue(id, out m) ? m : null; }
    public static IEnumerable<int> MemberIds() { LoadMembers(); return members.Keys; }
    public static List<KeyValuePair<int, string>> Groups() { LoadMembers(); return groups; }
    public static int GroupOf(int id) { var m = Member(id); var g = m != null ? m.O("group") : null; return g != null ? (int)g.N("id") : -1; }
    // GetMemberSuitVOs 0x25F14B8: m_suit of the member by display_order (offline: all owned) / its m_suit_non_playable row
    public static List<int> SuitsOf(int member) { LoadMembers(); List<int> l; return suitsByMember.TryGetValue(member, out l) ? l : new List<int>(); }
    internal static bool IsNonPlayableSuit(int suit) { LoadMembers(); return npSuits.Contains(suit); }
    // CUSTOM: the live-event T-shirt outfits (166 rows, all named "<event> T-Shirt: <member>", 19 event sets: 2 for every
    // member, the rest per group or sub-unit)
    // Case-insensitive: 9 Aqours 6th Live rows are spelt "T-shirt" (members.json 2026-11-21: 166 "T-Shirt" + 9 "T-shirt").
    internal static bool IsTshirt(int suit) { LoadMembers(); Dictionary<string, object> s; return suitsById.TryGetValue(suit, out s) && (s.S("name") ?? "").IndexOf("T-Shirt", StringComparison.OrdinalIgnoreCase) >= 0; }
    // CUSTOM: the outfits a random pick (Random Costumes, showcase Auto mix) chooses from: playable and on disk, without the
    // T-shirts unless MvSettings.RandomTshirts and without the member's default outfit (members.json init_suit_master_id,
    // as DefaultSuit) unless MvSettings.RandomDefault; when that leaves nothing, every local outfit counts again
    internal static List<int> RandomPool(int member) { return RandomPool(member, MvSettings.RandomTshirts, MvSettings.RandomDefault); }
    // Rina with the Rina-chan Board off (RinaBoard.View 2; tester 12-16: Random skipped her, the slot was kept): the random
    // pick (Random Costumes / Random SIFAS) chooses among her suits with a board-off model on disk (m_suit_view row and its
    // model local, as View2 / SuitLocal(view2) need), so the board stays off: RandomPool's suits that have one, else every
    // local playable suit that has one. No arcade outfit for her there (the arcade has no Rina).
    static bool BoardOff(int member) { return member == RinaBoard.Member && RinaBoard.View == 2; }
    static bool HasBoardOff(int suit) { LoadMembers(); Dictionary<string, object> e; return suitsById.TryGetValue(suit, out e) && e.S("view2_model_asset_path") != null && SuitLocal(suit, true); }
    internal static List<int> BoardOffPool(int member)
    {
        var p = RandomPool(member).Where(HasBoardOff).ToList();
        return p.Count > 0 ? p : SuitsOf(member).Where(x => !IsNonPlayableSuit(x) && SuitLocal(x, false) && HasBoardOff(x)).ToList();
    }
    internal static List<int> RandomPool(int member, bool tshirts, bool defaults)
    {
        var local = SuitsOf(member).Where(x => !IsNonPlayableSuit(x) && SuitLocal(x, false)).ToList();
        var m = Member(member); int init = m != null ? (int)m.N("init_suit_master_id") : 0;
        var pool = local.Where(x => (tshirts || !IsTshirt(x)) && (defaults || (x != init && !IsSchoolUniform(x)))).ToList();
        return pool.Count > 0 ? pool : local;
    }
    // CUSTOM (user 2026-11-21, showcase gave Chika "Uranohoshi High Uniform (Summer)" with default outfits off): the default
    // outfits are the school uniforms, winter AND summer. members.json flags only the winter one (the init suit, "default":
    // true); the summer ones are ordinary suits there. Rule (all 1527 suits checked 2026-11-21): a member's "default" suit, a
    // "<school> High [School] Uniform (...)" (29 members), or the "(Summer)" version of her own default suit's name (Setsuna:
    // "Afterschool School Idol" / "Afterschool School Idol (Summer)", her school idol look stands in for the uniform).
    internal static bool IsSchoolUniform(int suit)
    {
        LoadMembers(); Dictionary<string, object> s; int member;
        if (!suitsById.TryGetValue(suit, out s)) return false;
        var name = s.S("name") ?? "";
        if (s.B("default") || name.Contains(" Uniform (")) return true;
        const string summer = " (Summer)";
        if (!name.EndsWith(summer) || !suitMember.TryGetValue(suit, out member)) return false;
        var bare = name.Substring(0, name.Length - summer.Length);
        Dictionary<string, object> d;
        return SuitsOf(member).Any(x => suitsById.TryGetValue(x, out d) && d.B("default") && (d.S("name") ?? "").Replace(" (Winter)", "") == bare);
    }

    // TEST (UiTest pools): every playable member's random pool with the T-shirts and the default outfits left out; logs what
    // stays that the rules should have removed (expected: none), and what they remove
    public static void LogPools()
    {
        LoadMembers(); int bad = 0, total = 0;
        foreach (var id in members.Keys.OrderBy(x => x))
        {
            var m = members[id]; if (m.S("source") == "non_playable" || IsArcadeMember(id)) continue;
            var all = SuitsOf(id).Where(x => !IsNonPlayableSuit(x)).ToList();
            var pool = RandomPool(id, false, false);
            var left = pool.Where(x => IsTshirt(x) || IsSchoolUniform(x)).ToList();
            var gone = all.Where(x => IsTshirt(x) || IsSchoolUniform(x)).ToList();
            bad += left.Count; total += pool.Count;
            Debug.Log("[POOL] member " + id + ": pool " + pool.Count + " of " + all.Count + " (local " + all.Count(x => SuitLocal(x, false)) + "), excluded " + gone.Count(IsTshirt) + " T-shirts + "
                + gone.Count(IsSchoolUniform) + " uniforms [" + string.Join(",", gone.Where(IsSchoolUniform).Select(x => x.ToString()).ToArray()) + "]" + (left.Count > 0 ? ", STILL IN: " + string.Join(",", left.Select(x => x.ToString()).ToArray()) : ""));
        }
        Debug.Log("[POOL] done: " + total + " pool suits, " + bad + " T-shirt / uniform left in the pools");
        // the arcade pools (RandomArcPool with the switch off): the arcade T-shirts (IsArcTshirt) must all be out
        int abad = 0, atotal = 0; var tsh = new SortedSet<string>();
        foreach (var id in members.Keys.OrderBy(x => x))
        {
            var m = members[id]; if (m.S("source") == "non_playable" || IsArcadeMember(id)) continue;
            var all = ArcHd.OutfitsOf(id); if (all.Count == 0) continue;
            var pool = RandomArcPool(id, false);
            var gone = all.Where(IsArcTshirt).ToList(); var left = pool.Where(IsArcTshirt).ToList();
            foreach (var g in gone) tsh.Add(g);
            abad += left.Count; atotal += pool.Count;
            Debug.Log("[POOL] arcade member " + id + ": pool " + pool.Count + " of " + all.Count + ", excluded " + gone.Count + " arcade T-shirts [" + string.Join(",", gone.ToArray()) + "]"
                + (left.Count > 0 ? ", STILL IN: " + string.Join(",", left.ToArray()) : ""));
        }
        Debug.Log("[POOL] arcade done: " + atotal + " pool outfits, " + abad + " arcade T-shirts left in the pools; arcade T-shirt series: "
            + string.Join(", ", tsh.Select(x => x + " " + ArcHd.OutfitTitle(x)).ToArray()));
    }

    // TEST (UiTest arcaudit): every arcade song in the song list, its Original Arcade deck as Auto (original) makes it with nothing
    // saved: per member the outfit and why (the song's outfit / a random pick and the reason). Nothing is saved or changed.
    public static void ArcadeAudit()
    {
        var songs = SongSelectUi.Songs ?? new List<SongSelectUi.Song>(); int n = 0, own = 0, fall = 0, sarc = 0, srnd = 0, sborrow = 0;
        foreach (var song in songs.Where(s => s.HasArcade && !s.IsMovie).OrderBy(s => s.liveId))
        {
            var stagesOf = song.mvs.Where(m => m.S("kind") != "video").OrderBy(m => m.N("position")).ToList();
            var map = Mapping(song, FullMapping(song, stagesOf.Count > 0 ? stagesOf[stagesOf.Count - 1] : song.mvs.FirstOrDefault()));
            var cost = SongCostume(song.liveId); var e = SongTable(song.liveId);
            var parts = new List<string>(); bool allOwn = true; var why = new SortedSet<string>();
            foreach (var s in map)
            {
                if (IsArcadeMember(s.member))
                {   // Saint Snow: the song's own outfit of hers (ArcOwnOf) among the ones exported for the song
                    var h = ArcHd.HdOutfitsOf(song.liveId, s.member); var mine = ArcOwnOf(song.liveId, h);
                    if (mine != null) { parts.Add(s.member + "=" + mine + " (arcade member, of " + string.Join("/", h.ToArray()) + ")"); continue; }
                    allOwn = false; why.Add(h.Count == 0 ? "arcade member " + s.member + " has no outfit exported for this song" : "the arcade names no outfit for this song (no demo-table row, no card series named after it)");
                    parts.Add(s.member + "=" + (h.Count == 0 ? "none" : "random of " + string.Join("/", h.ToArray())) + " (arcade member)"); continue;
                }
                var l = ArcHd.OutfitsOf(s.member);
                if (cost != null && l.Contains(cost)) { parts.Add(s.member + "=" + cost); continue; }
                allOwn = false;
                string r = l.Count == 0 ? "member has no arcade outfit (SIFAS suit kept)" : cost == null ? "the arcade names no outfit for this song (no demo-table row, no card series named after it)" : cost + " not installed for member " + s.member;
                why.Add(r); parts.Add(s.member + "=" + (l.Count == 0 ? "none" : "random"));
            }
            n++; if (allOwn) own++; else fall++;
            Debug.Log("[ARCAUDIT] live " + song.liveId + " " + song.name + " | costume " + (cost ?? "-") + " (" + (e != null ? e.S("costumeSource") ?? "" : "no table row") + ") | "
                + string.Join(" ", parts.ToArray()) + " | " + (allOwn ? "MATCH" : "FALLBACK: " + string.Join("; ", why.ToArray())));
            // the stage (night_c; user 12-03): the table's stage and source, the stage the deck opens on with nothing saved
            // (DeckArcStageOf: an arcade-only song's arcade stage or a random one; a SIFAS song its own) and the one the
            // showcase's Own stage takes (an arcade-only song ArcStageOfSong, 12-04: a SIFAS song never; none: the song's own SIFAS stage, an arcade-only song's borrowed one)
            var ts = e != null ? e.S("stageFile") : null; var ds = DeckArcStageOf(song); var ss = song.arcadeOnly ? ArcStageOfSong(song) : null;
            if (ds == "") srnd++; else if (ds != null) sarc++; else if (song.arcadeOnly) sborrow++;
            Debug.Log("[ARCAUDIT] stage live " + song.liveId + (song.arcadeOnly ? " arcade-only" : " SIFAS") + " | table " + (string.IsNullOrEmpty(ts) ? "-" : ts + " (" + (e.S("stageSource") ?? "demo") + ")")
                + " | deck default " + (ds == "" ? "RANDOM arcade stage" : ds != null ? "arcade " + ds : song.arcadeOnly ? "BORROWED SIFAS stage" : "own SIFAS stage")
                + " | showcase " + (ss != null ? "arcade " + ss : "own stage"));
        }
        Debug.Log("[ARCAUDIT] done: " + n + " arcade songs, " + own + " every member in the arcade's outfit, " + fall + " with a fallback; deck stage: " + sarc + " arcade-only songs on their arcade stage, " + srnd + " on a random one, " + sborrow + " on a borrowed stage");
    }
    // the outfit's model (view2: its m_suit_view model) and its whole dependency closure are converted locally: the downloader
    // index checks the files (they change with in-exe downloads); suits the index does not know (m_suit_non_playable) and a
    // run without the index use members.json's static model_local / view2_model_local
    internal static bool SuitLocal(int suit, bool view2)
    {
        var lm = MvApp.Downloads;
        if (lm != null && (view2 ? lm.Index.SuitViews.Any(v => v.SuitId == suit && v.ViewStatus == 2) : lm.Index.Suits.ContainsKey(suit)))
            return lm.IsSuitLocal(suit, view2 ? 2 : 1);
        LoadMembers(); Dictionary<string, object> s; return suitsById.TryGetValue(suit, out s) && s.B(view2 ? "view2_model_local" : "model_local");
    }
    // GetMvLiveMember3DAssetVOs b__1 0x2629608: m_suit_view(suit, ViewStatus) replaces the model when a row exists
    static bool View2(Slot s) { if (s.member != RinaBoard.Member || RinaBoard.View != 2) return false; LoadMembers(); Dictionary<string, object> e; return suitsById.TryGetValue(s.suit, out e) && e.S("view2_model_asset_path") != null; }
    // m_member_init.suit_m_id, else the first m_suit_non_playable row
    internal static int DefaultSuit(int member) { var m = Member(member); var i = m != null ? (int)m.N("init_suit_master_id") : 0; if (i != 0) return i; var l = SuitsOf(member); return l.Count > 0 ? l[0] : 0; }

    static Texture2D Thumb(string rel) { return string.IsNullOrEmpty(rel) ? null : UiBuilder.LoadTexture(Path.Combine(MvApp.UiDataDir, rel)); }
    public static Texture2D MemberThumb(int id) { var m = Member(id); return m != null ? Thumb(m.S("thumbnail")) : null; }
    static Texture2D StandingImage(int id) { var m = Member(id); return m != null ? Thumb(m.S("standing_thumbnail") ?? m.S("thumbnail")) : null; }
    public static Texture2D SuitThumb(int suitId) { LoadMembers(); Dictionary<string, object> s; return suitsById.TryGetValue(suitId, out s) ? Thumb(s.S("thumbnail")) : null; }

    // the lineup string MvPlayer reads (member:suit per deck position); the untouched Original deck plays the manifest as is
    string Lineup()
    {
        if (movie) return null;
        var deck = Deck(deckIndex);
        if (deckIndex == 1 && deck.All(s => s.suit == s.mapSuit && !View2(s))) return null;
        bool arcDeck = deckIndex != 1 && !MvSettings.OriginalUi;   // Custom and Original Arcade wear their arcade outfits
        // an arcade girl's slot goes as 0 (MvPlayer keeps the MV's own member there: ArcHd puts her on it), and so does a
        // position the deck leaves out (a donor member not in an arcade-only song, hidden in the MV)
        var by = deck.ToDictionary(s => s.pos);
        // under an arcade outfit (Custom deck) the SIFAS suit is only her head and base model: her default suit when local
        // (ArcHd.BaseSuit), so a hat or headband of the picked suit doesn't sit on top of the arcade outfit
        return string.Join(",", FullMapping().Select(f => {
            Slot s; if (!by.TryGetValue(f.pos, out s) || IsArcadeMember(s.member)) return "0";
            var arc = arcDeck ? s.arc : null;
            int b = ArcHd.BaseSuit(s.suit, arc, DefaultSuit(s.member));
            return s.member + ":" + b + (b == s.suit && View2(s) ? ":2" : ""); }).ToArray());
    }

    // the arcade outfits this deck plays ("member:series,..." for ArcHd.Override): the Custom / Original Arcade deck's picks,
    // none on Original SIFAS. The arcade girls (Saint Snow) on every tab: their outfit (ArcSuit) is always an arcade one, which
    // ArcHd.HdFile plays (girl id:series; ArcadeOutfits has no folder of theirs, so AttachOutfits leaves them alone)
    string ArcadeOutfitPicks()
    {
        if (movie) return "";
        var deck = Deck(deckIndex);
        var girls = deck.Where(s => IsArcadeMember(s.member) && ArcSeriesOf(s.member, s.suit) != null).Select(s => s.member + ":" + ArcSeriesOf(s.member, s.suit));
        if (deckIndex == 1 || MvSettings.OriginalUi) return string.Join(",", girls.ToArray());
        return string.Join(",", deck.Where(s => s.arc != null && !IsArcadeMember(s.member)).Select(s => s.member + ":" + s.arc).Concat(girls).ToArray());
    }

    // CUSTOM 4.2 "Random Costumes" (Customize tab, EditButton spot; hidden with -originalui): every member of the Custom deck
    // gets a random outfit among the member's playable suits that are LOCAL (never a download), a different one than now when
    // the member has more than one; the deck is saved and shown, so it can still be edited. Rina with the board off picks
    // among her board-off suits (BoardOffPool).
    // TEST (UiTest ddump / darc / dclean): both decks as the screen has them, a slot's arcade outfit as the suit popup sets it
    // (saved under the -uitest keys only, KeyPrefix), and those test keys removed again
    public void LogDecks()
    {
        for (int t = 0; t < (arcadeTab != null ? 3 : 2); t++)
            Debug.Log("[DECK] dump live " + song.liveId + " " + DeckName(t) + ": " + string.Join(" ", Deck(t).Select(s => "p" + s.pos + "=" + s.member + ":" + s.suit
                + (t != 1 && s.arc != null ? ":arc " + s.arc : "") + (s.center ? "*" : "")).ToArray()) + " | lineup " + (Lineup() ?? "(original)") + " | arcade " + ArcadeOutfitPicks()
                + " | toggles " + (canvas != null && canvas.transform.Find("ArcadeDanceToggle") != null ? "shown" : "none"));
    }
    public void TestArc(int slot, string ser) { var d = Custom(); if (slot < d.Count) UpdateDeckSuit(0, slot, d[slot].suit, ser); }
    public void TestCleanKeys() { if (KeyPrefix.Length == 0) return; PlayerPrefs.DeleteKey(CustomKey); PlayerPrefs.DeleteKey(OriginalKey); PlayerPrefs.DeleteKey(ArcadeKey); PlayerPrefs.Save(); Debug.Log("[DECK] test keys " + CustomKey + ", " + OriginalKey + ", " + ArcadeKey + " removed"); Render(); }

    string editLabel;
    public void RandomCostumes()
    {
        if (movie || deckIndex != 0 || MvSettings.OriginalUi) return;
        var deck = Custom(); var picks = new List<string>();
        foreach (var s in deck)
        {
            if (IsArcadeMember(s.member)) { picks.Add(RandomGirlOutfit(s, costumeRnd)); continue; }
            // CUSTOM (user 2026-11-20): the member's installed arcade outfits join the pool; picking one makes it this slot's
            // arcade outfit (saved with this live's Custom deck, A-10: not for every song), picking a SIFAS suit clears it
            bool off = BoardOff(s.member);
            var local = off ? BoardOffPool(s.member) : RandomPool(s.member);
            var arc = off ? new List<string>() : RandomArcPool(s.member); var cur = s.arc;
            if (cur != null) arc.Remove(cur); else if (local.Count > 1) local.Remove(s.suit);
            int n = local.Count + arc.Count;
            if (n == 0) { picks.Add(s.member + ":" + s.suit + " (no local suit, kept)"); continue; }
            // was a new System.Random() per click (seeded from the clock: clicks a moment apart gave stepping picks); now one
            // generator per launch and a shuffle bag per member over her SIFAS suits and arcade outfits (UiRandom)
            int k = costumeRnd.PickIndex("m" + s.member, n, i => i < local.Count ? "s" + local[i] : "a" + arc[i - local.Count]);
            if (k < local.Count) { s.suit = local[k]; s.arc = null; picks.Add(s.member + ":" + s.suit); }
            else { s.arc = arc[k - local.Count]; picks.Add(s.member + ":arcade " + s.arc); }
        }
        Save(0, deck);
        Debug.Log("[DECK] random costumes: " + string.Join(", ", picks.ToArray()));
        Render();
    }

    // <ClickedPlayButton>d__29 0x25D25E0: GetLiveMemberModelPackageDownloader for the deck's suits; null -> OnClickPlayButton
    // at once, else DownloadManager.Download(dl, onNegative: Launcher.Reboot) 0x28C5234 (ProgressType FullScreen), then
    // OnClickPlayButton 0x25D17EC -> StartLiveMv: the MV starts by itself after the download.
    public void Play() { Play(true); }

    void Play(bool allowDownload)
    {
        var dir = CurrentDir();
        if (UiDownloadJob.Active) return;
        // a 3D stage not on disk: only reachable with -originalui (otherwise DownloadButton replaces PlayButton, ApplyFooterButton)
        bool stageMissing = !Downloaded(dir);
        if (stageMissing && (movie || !MvSettings.OriginalUi)) return;
        if (stageMissing || MissingSuits().Count > 0)
        {
            // still missing after the download (the index does not have it, so the plan had nothing to fetch): a message, not
            // a dead Play button
            if (!allowDownload) { Debug.LogError("[DL] " + dir + ": MV data or outfits still missing after the download" + MissingSuitsText()); Render(); NotAvailable(); return; }
            if (UiLoading.Busy || UiDeckPopups.Current != null) return;
            var plans = PlanCurrent(); if (plans == null) return;
            UiDownloadJob.Confirm(plans, UiLoading.GuardedDownload, "outfits for " + dir + MissingSuitsText(), () => { Render(); Play(false); }, () => Render());
            return;
        }
        var lineup = Lineup(); var arcs = ArcadeOutfitPicks();
        // an arcade-only song's default stage (not saved: its arcade stage or this visit's random one) goes to the player for
        // this play only (ArcStageModel.Saved)
        var dflt = customStage ? ArcDefault : null;
        ArcStageModel.DeckLive = dflt != null ? song.liveId : 0; ArcStageModel.DeckStage = dflt;
        if (dflt != null && arcRandom) UsedRandomArcStage(song.liveId);   // played: the song panel picks another next time
        if (ArcSelected) Debug.Log("[UI] play on arcade stage " + SavedCustom + " (Arcade Stage toggle, " + (dflt == null ? "saved" : arcRandom ? "random pick of this visit, not saved" : "the arcade's stage of the song, not saved") + ")");
        else if (customStage) Debug.Log("[UI] play on custom stage " + SavedCustom + " (" + CustomStageLabel() + ")");
        Debug.Log("[UI] play " + dir + " deck " + DeckName(deckIndex) + " lineup " + (lineup ?? "(original)") + " arcade outfits " + (arcs.Length > 0 ? arcs : "(none)"));
        if (UiLoading.Busy) return;
        UiLoading.Run(PlayCo(Path.Combine(MvApp.MvsDir, dir), lineup, arcs));
    }

    // <StartLiveMv>d__25 0x25D2998: state 0 ShowAsCoroutine(Guard 0) (input barrier, no visual), state 1 PlayCenterVoice
    // 0x25D1728 (0x25d2af0) + HideAsCoroutine(Guard 0), state 2 TransitionScene(new LiveMvScene.TransitionData(), 1), which runs
    // scene_transitions.md case (c): LoadingType 15 with the song's member-group colours and music information
    // (loading_content.md). The MV player hides it once the MV starts.
    System.Collections.IEnumerator PlayCo(string dir, string lineup, string arcs)
    {
        yield return UiLoading.Show(UiLoading.GuardOnly, null);
        var sel = GetComponent<SongSelectUi>(); if (sel != null) sel.StopPreview();   // the chorus preview kept on the deck (CUSTOM) fades out
        PlayCenterVoice();
        yield return UiLoading.Hide();
        yield return UiLoading.Show(UiLoading.MusicInfo, UiLoading.GroupColorsOf(song.group), song);
        // the deck's own arcade outfits, explicitly ("" = none, becomes ArcHd.Override): the old global per-member choice must
        // not dress this MV (SongSelectUi.Start clears the override again via Showcase.Stop when the song select comes back)
        MvApp.PlayMv(dir, lineup, arcs ?? "");
    }

    // PlayCenterVoice 0x25D1728: Sound.Play(GetCenterVoiceSoundCueVO(tabGroup.CurrentDeckTab)). GetCenterVoiceSoundCueVO 0x25ED8E8:
    //  - centre = Random.Choose(deck members Where IsCenter (b__18_0 0x25F2BEC) Select MemberMasterId (b__18_1 0x25F2CA0))
    //    (0x25edf7c); Random.Choose = Random.Range(0, Count) (as in LoadingDM.GetLoadingTipsVO).
    //  - cues = m_live_start_se "WHERE member_id = ? AND love_level <= ?" with UserMember.LoveLevel, or 1 when the user has no
    //    such member (cbz at 0x25ee06c -> mov w0, #1); offline there is no user data, so love_level <= 1. Each row's
    //    VoiceAssetPath (b__18_2 0x25F2E80) is already a SoundCueVO; if none (Any at 0x25ee1e4):
    //    m_live_start_se_non_playable "WHERE member_id = ?" (b__18_3 0x25F2EB0). Then Random.Choose(cues) (0x25ee360).
    //  - a vo_sys_ cue is its own sheet (asset_a_en m_asset_sound has a sheet per cue, e.g. vo_sys_m0001_008), played like
    //    UiTapSound from library/win/lib/audio/<cue>.wav. The voice keeps playing across the scene change.
    // CUSTOM (user 12-08 "increase randomness"; -originalui keeps the game's Random.Choose): a shuffle bag (UiRandom), so the
    // same line does not come back before the member's other lines were said
    static readonly UiRandom voiceRnd = new UiRandom();
    void PlayCenterVoice()
    {
        LoadMembers();
        var deck = Deck(deckIndex);
        var centres = deck.Where(s => s.center).Select(s => s.member).ToList();
        // CUSTOM (arcade-only songs): the donor's centre may not be in the song (Mapping leaves her out); then one of the song's
        // own performers says the line
        if (centres.Count == 0 && song.arcadeOnly) { centres = deck.Select(s => s.member).ToList(); Debug.Log("[UI] centre voice: the donor's centre is not in this song, one of its " + centres.Count + " performers"); }
        if (centres.Count == 0) { Debug.Log("[UI] centre voice: the deck has no centre"); return; }
        int c = MvSettings.OriginalUi ? centres[UnityEngine.Random.Range(0, centres.Count)] : voiceRnd.Pick("centre", centres);
        const int loveLevel = 1;
        List<KeyValuePair<int, string>> rows; List<string> np;
        var cues = startSe.TryGetValue(c, out rows) ? rows.Where(r => r.Key <= loveLevel).Select(r => r.Value).ToList() : new List<string>();
        if (cues.Count == 0 && startSeNp.TryGetValue(c, out np)) cues = np;
        if (cues.Count == 0) { Debug.Log("[UI] centre voice: no m_live_start_se cue for member " + c + " (members.json has no live_start_se)"); return; }
        var cue = MvSettings.OriginalUi ? cues[UnityEngine.Random.Range(0, cues.Count)] : voiceRnd.Pick("cue" + c, cues);
        Debug.Log("[UI] centre voice " + c + " " + cue + " (of " + centres.Count + " centres, " + cues.Count + " cues)");
        UiVoice.Play(cue);
    }

    // Options popup: a player choice, not the game. The game's OperationsOptionButton (<Setup>b__23_2 0x25D2284) opens the Live
    // Show settings popup, OpenLiveSetting(2) 0x25D1BE4 -> PopupManager.Open(new HomePopupLiveSetting.Order(..., onClose =
    // OnApplyOptionMode)); Smooth 3D and Graphics Boost sit in the game's System settings, not there. Here the MV-related
    // settings (MvSettings) are offered in the game's BasicPopupFrame (UiPopup: halftone in/out and background blur as
    // ProductBasicPopupTransition); Positive button (and the back key) closes, then the option label is re-applied as on close.
    GameObject options; UiPopup optionsPopup;
    public void OpenOptions()
    {
        if (options != null) return;
        if (!MvSettings.OriginalUi) { UiSettingsPopup.Open(UiSettingsPopup.TabLook); return; }   // CUSTOM: the settings popup (the game's Live Settings look) on its Look tab (Style, next to the deck's arcade switches); the game's own OpenLiveSetting(2) opens HomePopupLiveSetting (which tab the 2 selects is not traced)
        UiTree ft;
        optionsPopup = UiPopup.Create("Options", 5, true, out ft); if (optionsPopup == null) return;
        options = optionsPopup.gameObject;
        ft.SetText("Window/Background/Header/TitleText", UiStrings.Get("k.m_dic_option_title") ?? "Settings");
        foreach (var n in new[] { "ButtonNegativeM", "ButtonOptionalM" }) { var g = ft.Find(n); if (g != null) g.SetActive(false); }
        var pos = ft.Find("ButtonPositiveM"); if (pos != null) foreach (var t in pos.GetComponentsInChildren<Text>(true)) t.text = "OK";
        ft.OnClick("ButtonPositiveM", Locked(CloseOptions));
        var content = ft.Find("Window/Background/Content");
        if (content != null)
        {
            var lay = content.AddComponent<VerticalLayoutGroup>(); lay.childAlignment = TextAnchor.MiddleCenter; lay.spacing = 16;
            lay.childControlHeight = false; lay.childControlWidth = false; lay.childForceExpandHeight = false; lay.childForceExpandWidth = false;
            OptionRow(content.transform, () => "Smooth 3D Mode: " + (MvSettings.AntiAliasing ? "On" : "Off"), () => MvSettings.AntiAliasing = !MvSettings.AntiAliasing);
            OptionRow(content.transform, () => "Graphics Boost Mode: " + (MvSettings.GraphicsBoost ? "On" : "Off"), () => MvSettings.GraphicsBoost = !MvSettings.GraphicsBoost);
            OptionRow(content.transform, () => (UiStrings.Dic(260030) ?? "Video Mode Screen Ratio") + ": " + (MvSettings.ScreenRatio ? "On" : "Off"), () => MvSettings.ScreenRatio = !MvSettings.ScreenRatio);
        }
        optionsPopup.Open();
    }

    public void CloseOptions() { if (optionsPopup != null && !optionsPopup.IsTransitioning) { optionsPopup.Close(() => { options = null; optionsPopup = null; ApplyOptionMode(); }); } }

    // OnApplyOptionMode 0x25D1488 -> OptionTextView (rules in the header). The player only renders 3D, so the non-movie label is
    // the 3D dimension name; k.m_live_quality_mode_3d is not in strings.json yet, hence the "3D" fallback.
    void ApplyOptionMode()
    {
        var label = movie ? (UiStrings.Dic(120035) ?? "Video Clip Live Show") : (UiStrings.Get("m_live_quality_mode_3d") ?? "3D");
        tree.SetText("OperationsOptionButton/OptionTextView", label);
    }

    void OptionRow(Transform parent, Func<string> label, Action toggle)
    {
        var go = new GameObject("Option", typeof(RectTransform), typeof(Image), typeof(Button));
        go.transform.SetParent(parent, false);
        ((RectTransform)go.transform).sizeDelta = new Vector2(560, 64);
        go.GetComponent<Image>().color = new Color(1f, 1f, 1f, 0.9f);
        var t = new GameObject("Label", typeof(RectTransform)).AddComponent<Text>();
        t.transform.SetParent(go.transform, false);
        var rt = (RectTransform)t.transform; rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one; rt.sizeDelta = Vector2.zero;
        var fontRef = tree.root.GetComponentInChildren<Text>(true);
        t.font = fontRef != null ? fontRef.font : UiBuilder.GetFont(null); t.fontSize = 30; t.alignment = TextAnchor.MiddleCenter;
        t.color = new Color(0.27f, 0.27f, 0.27f); t.text = label();
        go.GetComponent<Button>().onClick.AddListener(() => { toggle(); t.text = label(); });
    }

    // GlobalMenu back button: no back action on this scene -> BackScene (song select); popups sit above it and take it first
    public void OnBackButton() { if (UiDeckPopups.Current != null || options != null) return; Back(); }

    public void Back() { if (options != null) Destroy(options); if (UiDeckPopups.Current != null) { Destroy(UiDeckPopups.Current.gameObject); UiDeckPopups.Current = null; UiDeckPopups.BackKey = null; } if (canvas != null) Destroy(canvas.gameObject); if (onBack != null) onBack(); }

    // Back key: the open popup's registered back-key button (BasicPopupFrame.OnCompleteOpen 0x2BA58E4; UiDeckPopups.BackKey:
    // member picker Close, suit picker OK), else the GlobalMenu back button (RegisterBackKeyHandler 0x226292C). Each is a
    // ProductButton press, so the shared cool time applies.
    void Update()
    {
        if (Input.GetKeyDown(KeyCode.Escape)) EscKey();
    }

    // the Escape key on the deck (also UiTest esc)
    public void EscKey()
    {
        if (UiLoading.Busy) return;   // no back during the Play loading / ToDeck wipe
        if (UiDeckPopups.Current != null) { if (UiDeckPopups.BackKey != null) UiDeckPopups.BackKey(); }
        else if (options != null) { if (UiSubmitLock.TryLock()) CloseOptions(); }
        else if (UiSubmitLock.TryLock()) Back();
    }
}

// One-shot voice cue for PlayCenterVoice. It survives the scene reload into the MV (the game's Sound is a MonoSingleton in a
// common scene). No WAV -> log what to fetch and stay silent.
public class UiVoice : MonoBehaviour
{
    public static void Play(string cue)
    {
        var named = Path.Combine(Path.Combine(Path.Combine(Path.Combine(MvApp.LibraryDir, "win"), "lib"), "audio"), cue + ".wav");
        var wav = SifasDownload.AudioPaths.Resolve(named);   // <cue>.awb (the sheet as downloaded) or an older <cue>.wav
        if (wav == null) { Debug.Log("[UI] centre voice " + cue + ": no " + named + " (needs the sound sheet " + cue + " from asset_a_en m_asset_sound)"); return; }
        var go = new GameObject("CenterVoice " + cue); DontDestroyOnLoad(go);
        var v = go.AddComponent<UiVoice>(); v.StartCoroutine(v.Run(wav, cue));
    }

    System.Collections.IEnumerator Run(string wav, string cue)
    {
        var src = gameObject.AddComponent<AudioSource>(); src.playOnAwake = false;
        src.volume = MvSettings.SeVolume;   // CUSTOM: Settings > Playback > Tap sounds (1 with -originalui)
        using (var req = AudioLoad.Start(wav))
        {
            while (!req.isDone) yield return null;
            src.clip = req.Clip();
        }
        if (src.clip == null) { Debug.Log("[UI] centre voice " + cue + ": load failed"); Destroy(gameObject); yield break; }
        src.Play();
        Debug.Log("[UI] centre voice " + cue + " playing (" + src.clip.length.ToString("F2") + " s, volume " + src.volume.ToString("F1") + ")");
        float t = 0f; while (t < src.clip.length + 0.1f) { t += Time.unscaledDeltaTime; yield return null; }
        Destroy(gameObject);
    }
    // the voice clip is this object's own (A-18): freed with it, also when a new voice replaces it early
    void OnDestroy() { var s = GetComponent<AudioSource>(); if (s != null && s.clip != null) Destroy(s.clip); }
}
