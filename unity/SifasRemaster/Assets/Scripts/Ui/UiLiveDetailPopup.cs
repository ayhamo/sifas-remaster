// Port of PopupLiveDetail, the song-select "Tips" / Info popup (spec: library/ui_probe/remaining_ui.md A; data:
// library/ui_probe/live_detail_data.md -> ui/data/live_detail.json made by scripts/livedetail.py).
//  - Open: LiveMusicSelectController.OnLiveInfoDetail 0x2223038 -> GetLiveGameStageDetailVO 0x20AD0C8 ->
//    new PopupLiveDetail.Order(vo, blur = true) 0x27621A0, title GetPopupLiveDetailTitle 0x20AD2B4 (dic 74 "Info"),
//    ApplyFooterVisible(true), PopupManager.OpenOverlay. The difficulty is the selected one; this MV song select has no
//    difficulty picker, so it is live_detail.json default_difficulty_type (10: offline the last-played id is -1 and the
//    category fallback gives Beginner, see live_detail_data.md).
//  - OnApply 0x23C1988: tabController.Apply(0); tab texts dic 311019 / 311020; ApplyPopupFrame 0x23C1C5C (ApplySize(2) =
//    M 952x722, blur, negative off, positive = PopupDM.GetCloseButtonDefaultText 0x23331EC = dic 366, frame footer on,
//    the popup's own Retire/UIHide/Restart footer off); ApplyRootContainer 0x23C1EA8 (containers on when their list is
//    non-empty / IsGameOverCondition); ApplyHeader 0x23C2100; ApplyGameOverCondition 0x23C23EC; ApplyLiveDetailContent
//    0x23C2440; difficultyImage.SetActive(GetCanChangeDifficulty) last.
//  - Cells: MusicGimmickCell.OnApply 0x23B7A0C and AppealTime/ChanceGimmickTileViewCell.OnApply 0x2C2B6C8 (title + detail
//    SetText); LiveDetailReward.OnApply 0x2437E24 (toggle = IsClearedSubject, text = RewardDetail, ItemThumbnail).
//  - Tile view heights (controllers' OnApply set tileViewRectTransform.sizeDelta.y before the virtual list applies):
//    AppealTime/AppealChance 0x2C2B7B4: (cellSize.y + spacing.y) * (n/2 + n%2); drops 0x24379C0: (cellSize.y + spacing.y)
//    * ceil(n/8). Cell sizes, spacings and paddings are the prefab's ProductTileViewVertical values.
//    cellSize.y = 134: TileViewBase.get_CellSize 0x32C2278 returns Model.CellSize (vtable +0x1B8 = get_Model, slot 9), and
//    ProductTileViewVertical.get_Model 0x237FB74 returns productModel (0xA0: cell 400x134), not the stale "tile" model (104).
//    Cells keep their prefab size, centred in their tile slot (Jigbox cellPivot 0.5).
// UNTRACED: the tab switch visuals (ProductTab internals) are plain on/off of ImageOn/ImageOff and the two scroll views.
// ItemThumbnail frame / rarity / attribute decoration for accessories, ThumbnailScaler internals (uniform scale to the
// container), inline <img> anywhere but at the start of a label (stripped).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;

public static class UiLiveDetailPopup
{
    public static UiPopup Current;
    static Dictionary<string, object> data;
    static UiTree tree;

    static Dictionary<string, object> Data()
    {
        if (data != null) return data;
        var f = Path.Combine(MvApp.UiDataDir, "live_detail.json");
        data = MiniJson.ParseFile(f) as Dictionary<string, object>;
        return data;
    }

    static Dictionary<string, object> O(Dictionary<string, object> d, string k) { object v; return d != null && d.TryGetValue(k, out v) ? v as Dictionary<string, object> : null; }
    static List<object> L(Dictionary<string, object> d, string k) { object v; return d != null && d.TryGetValue(k, out v) ? v as List<object> ?? new List<object>() : new List<object>(); }
    static string S(Dictionary<string, object> d, string k) { object v; return d != null && d.TryGetValue(k, out v) ? v as string : null; }
    static double N(Dictionary<string, object> d, string k, double def = 0) { object v; return d != null && d.TryGetValue(k, out v) && v is double ? (double)v : def; }
    static bool B(Dictionary<string, object> d, string k) { object v; return d != null && d.TryGetValue(k, out v) && v is bool && (bool)v; }

    // the LiveGameStageDetailVO of live <liveId> at difficulty type <type> (0 = the default type)
    static Dictionary<string, object> Detail(int liveId, int type)
    {
        var all = Data(); var diffs = O(O(O(all, "lives"), liveId.ToString()), "difficulties");
        if (diffs == null || diffs.Count == 0) return null;
        if (type == 0) type = (int)N(all, "default_difficulty_type", 10);
        var d = O(diffs, type.ToString());
        return d ?? O(diffs, diffs.Keys.OrderBy(k => int.Parse(k)).First());
    }

    public static bool Has(int liveId) { return Detail(liveId, 0) != null; }

    public static void Open(int liveId, int difficultyType = 0)
    {
        if (Current != null) return;
        var vo = Detail(liveId, difficultyType);
        if (vo == null) { Debug.LogWarning("[UI] PopupLiveDetail: no live_detail.json entry for live " + liveId); return; }
        var popup = O(Data(), "popup");
        UiTree ft;
        var p = UiPopup.Create("PopupLiveDetail", 5, true, out ft); if (p == null) return;
        Current = p;
        ft.SetText("Window/Background/Header/TitleText", UiStrings.Dic(74) ?? S(popup, "title") ?? "Info");
        var bg = ft.Find("Window/Background"); if (bg != null) ((RectTransform)bg.transform).sizeDelta = new Vector2(952, 722);   // ApplySize(2)
        foreach (var n in new[] { "ButtonNegativeM", "ButtonOptionalM" }) { var g = ft.Find(n); if (g != null) g.SetActive(false); }
        var pos = ft.Find("ButtonPositiveM");
        if (pos != null)
        {
            pos.SetActive(true); ((RectTransform)pos.transform).sizeDelta = new Vector2(408, 72);   // PopupDefine Button1
            foreach (var t in pos.GetComponentsInChildren<Text>(true)) t.text = UiStrings.Dic(366) ?? "Close";
            ft.OnClick("ButtonPositiveM", () => { if (!p.IsTransitioning && UiSubmitLock.TryLock()) Close(); });   // BasicPopupFrame colleague {group 0, 0.2}
        }

        var content = ft.Find("Window/Background/Content"); var json = UiBuilder.LoadScreen("PopupLiveDetail");
        if (content == null || json == null) { Debug.LogError("[UI] PopupLiveDetail: frame or export missing"); p.Open(); return; }
        tree = UiBuilder.Build(json, content.transform);
        Apply(tree, vo, popup);
        p.Open();
    }

    public static void Close() { var p = Current; if (p == null) return; p.Close(() => { Current = null; tree = null; }); }

    const string M = "Content/CaptureScrollView_Music/Viewport/Content/", R = "Content/CaptureScrollView_Reward/Viewport/Content/";

    static void Apply(UiTree t, Dictionary<string, object> vo, Dictionary<string, object> popup)
    {
        // OnApply: tabs
        SetTexts(t, "Header/Toggle/ToggleGroup/Music", UiStrings.Dic(311019) ?? S(popup, "tab_song_info") ?? "Song Info");
        SetTexts(t, "Header/Toggle/ToggleGroup/Reward", UiStrings.Dic(311020) ?? S(popup, "tab_reward_info") ?? "Reward Information");
        Scroll(t, "Content/CaptureScrollView_Music"); Scroll(t, "Content/CaptureScrollView_Reward");
        t.OnClick("Header/Toggle/ToggleGroup/Music", () => Tab(0));
        t.OnClick("Header/Toggle/ToggleGroup/Reward", () => Tab(1));
        Tab(0);   // tabController.Apply(0)
        var footer = t.Find("Footer"); if (footer != null) footer.SetActive(false);   // footer.SetActive(!FooterVisible), FooterVisible = true

        // ApplyRootContainer
        var go = O(vo, "game_over");
        Active(t, M + "GameOverConditionContainer", B(go, "is_game_over_condition"));
        Active(t, R + "DropItemContainer", L(vo, "drops").Count > 0);
        Active(t, M + "MusicGimmickContainer", L(vo, "music_gimmicks").Count > 0);
        Active(t, M + "AppealTimeGimmickContainer", L(vo, "appeal_time_gimmicks").Count > 0);
        Active(t, M + "AppealChanceGimmickContainer", L(vo, "appeal_chance_gimmicks").Count > 0);
        Active(t, M + "NoteGimmickContainer", L(vo, "note_gimmick_icons").Count > 0);
        var suit = O(vo, "suit_bonus");
        Active(t, M + "SuitBonusContainer", suit != null && L(suit, "suits").Count > 0);

        // ApplyHeader
        const string H = M + "HeaderContainer/";
        Txt(t, H + "MusicContainer/MusicNameTextView", S(vo, "music_name"));
        Txt(t, H + "MusicContainer/MusicInformationTextView", S(vo, "music_information"));
        int el = (int)N(vo, "element_index", -1);
        for (int i = 0; i < 7; i++) Active(t, H + "MusicContainer/ElementBase/Element" + i, i == el);
        Txt(t, H + "CaptureContainer/DifficultyImage/DifficultyTextView", S(vo, "difficulty_label"));
        Txt(t, H + "CaptureContainer/RecommendedScoreTextView", S(vo, "recommended_score_text"));
        Txt(t, H + "CaptureContainer/RecommendedStaminaTextView", S(vo, "recommended_stamina_text"));
        Txt(t, H + "CaptureContainer/LPTextView", S(vo, "consumed_lp_text"));
        Txt(t, H + "GoalContainer/Container/ScoreTextView", S(vo, "target_score_text"));
        DifficultyColor(t, (int)N(vo, "difficulty_color_index", 0));
        // ApplyGameOverCondition
        Txt(t, M + "GameOverConditionContainer/GameOverConditionBase/GameOverConditionTextView", S(go, "text"));

        // ApplyLiveDetailContent: rewardTitleTextToggle = IsStoryLiveRewardTitle (false: no story VO) -> off state shown
        Active(t, R + "RewardContainer/CategoryImage/TextToggle/FirstClearRewardTextView", false);
        Active(t, R + "RewardContainer/CategoryImage/TextToggle/CategoryRewardTextView", true);
        var missions = L(vo, "missions");
        for (int i = 0; i < 3; i++)
        {
            var row = R + "RewardContainer/Container/Reward0" + (i + 1);
            var m = i < missions.Count ? missions[i] as Dictionary<string, object> : null;
            bool cleared = B(m, "cleared");
            Active(t, row + "/RewardToggleImage/OnStateGameObject", cleared);
            Active(t, row + "/RewardToggleImage/OffStateGameObject", !cleared);
            Txt(t, row + "/RewardDescriptionTextView", S(m, "text") ?? "");
            var c = t.Find(row + "/ItemThumbnailContainer");
            if (c != null && m != null) Thumbnail(c.transform, O(m, "reward"));
        }
        // drops: LiveDetailDropContentThumbnailTileViewVerticalController (cell 88, spacing 15x8, padding 30/24/0/4, 8 per row)
        var drops = L(vo, "drops").OfType<Dictionary<string, object>>().ToList();
        var dropHost = Tiles(t, R + "DropItemContainer/DropItemTileViewVertical", drops.Count, 8, new Vector2(88, 88), new Vector2(15, 8), new RectOffset(30, 24, 0, 4));
        if (dropHost != null)
            foreach (var d in drops)
            {
                var slot = Slot(dropHost, new Vector2(88, 88));
                var cell = UiBuilder.Build("LiveDetailDropContentThumbnailTileViewCell", slot); if (cell == null) continue;
                Centre(cell.root, new Vector2(80, 80));
                var tc = cell.root.transform.Find("ThumbnailContainer"); Thumbnail(tc != null ? tc : cell.root.transform, d);
            }
        // music gimmicks: one MusicGimmickCell per VO under CellContainer (VerticalLayoutGroup, spacing 16)
        var mg = t.Find(M + "MusicGimmickContainer/CellContainer");
        if (mg != null)
            foreach (var g in L(vo, "music_gimmicks").OfType<Dictionary<string, object>>())
            {
                var cell = UiBuilder.Build("MusicGimmickCell", mg.transform); if (cell == null) continue;
                GimmickText(cell, "GimmickTitle", S(g, "title")); GimmickText(cell, "GimmickDetail", S(g, "detail"));
            }
        Gimmicks(t, M + "AppealTimeGimmickContainer/GimmickTileViewVertical", "AppealTimeGimmickTileViewCell", L(vo, "appeal_time_gimmicks"));
        Gimmicks(t, M + "AppealChanceGimmickContainer/GimmickTileViewVertical", "AppealChanceGimmickTileViewCell", L(vo, "appeal_chance_gimmicks"));

        // difficultyImage.gameObject.SetActive(PopupLiveDetailDM.GetCanChangeDifficulty()) (last in OnApply)
        Active(t, H + "CaptureContainer/DifficultyImage", B(popup, "can_change_difficulty"));
        foreach (var path in new[] { M, R }) { var c = t.Find(path.TrimEnd('/')); if (c != null) LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)c.transform); }
    }

    // ProductTabController.Apply(i): toggle on/off states + ProductTabContents shows tab view i
    public static void Tab(int i)
    {
        var t = tree; if (t == null) return;
        string[] tabs = { "Music", "Reward" };
        for (int k = 0; k < 2; k++)
        {
            Active(t, "Header/Toggle/ToggleGroup/" + tabs[k] + "/ImageOn", k == i);
            Active(t, "Header/Toggle/ToggleGroup/" + tabs[k] + "/ImageOff", k != i);
        }
        Active(t, "Content/CaptureScrollView_Music", i == 0);
        Active(t, "Content/CaptureScrollView_Reward", i == 1);
    }

    // TEST: scroll the visible tab (1 = top, 0 = bottom)
    public static void ScrollTo(float v)
    {
        if (tree == null) return;
        foreach (var n in new[] { "Content/CaptureScrollView_Music", "Content/CaptureScrollView_Reward" })
        { var g = tree.Find(n); var sr = g != null && g.activeSelf ? g.GetComponent<ScrollRect>() : null; if (sr != null) sr.verticalNormalizedPosition = v; }
    }

    static void Gimmicks(UiTree t, string path, string cellName, List<object> list)
    {
        var items = list.OfType<Dictionary<string, object>>().ToList();
        // ProductTileViewVertical: cell 400x134, spacing 16x8, padding left 23 / bottom 4, 2 per row
        var host = Tiles(t, path, items.Count, 2, new Vector2(400, 134), new Vector2(16, 8), new RectOffset(23, 0, 0, 4));
        if (host == null) return;
        foreach (var g in items)
        {
            var slot = Slot(host, new Vector2(400, 134));
            var cell = UiBuilder.Build(cellName, slot); if (cell == null) continue;
            Centre(cell.root, new Vector2(400, 134));
            GimmickText(cell, "GimmickTitleTextView", S(g, "title")); GimmickText(cell, "GimmickDetailTextView", S(g, "detail"));
        }
    }

    // the tile view: height = (cell.y + spacing.y) * rows (controller OnApply), cells laid out on a grid in its Content
    static Transform Tiles(UiTree t, string path, int n, int perRow, Vector2 cell, Vector2 spacing, RectOffset pad)
    {
        var tv = t.Find(path); if (tv == null) return null;
        var sr = tv.GetComponent<ScrollRect>(); if (sr != null) sr.enabled = false;
        int rows = (n + perRow - 1) / perRow;
        var rt = (RectTransform)tv.transform; rt.sizeDelta = new Vector2(rt.sizeDelta.x, (cell.y + spacing.y) * rows);
        var vp = t.Find(path + "/Viewport"); var c = t.Find(path + "/Viewport/Content"); if (c == null) return null;
        if (vp != null) Stretch((RectTransform)vp.transform);
        Stretch((RectTransform)c.transform);
        var grid = c.GetComponent<GridLayoutGroup>() ?? c.AddComponent<GridLayoutGroup>();
        grid.cellSize = cell; grid.spacing = spacing; grid.padding = pad;
        grid.startAxis = GridLayoutGroup.Axis.Horizontal; grid.startCorner = GridLayoutGroup.Corner.UpperLeft; grid.childAlignment = TextAnchor.UpperLeft;
        grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount; grid.constraintCount = perRow;
        return c.transform;
    }

    static Transform Slot(Transform host, Vector2 size)
    {
        var g = new GameObject("Slot", typeof(RectTransform)); g.layer = 5;
        var rt = (RectTransform)g.transform; rt.SetParent(host, false); rt.sizeDelta = size;
        return rt;
    }

    static void Centre(GameObject g, Vector2 size)
    {
        var rt = (RectTransform)g.transform;
        rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f); rt.anchoredPosition = Vector2.zero; rt.sizeDelta = size;
    }

    static void Stretch(RectTransform rt) { rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one; rt.pivot = new Vector2(0.5f, 1f); rt.sizeDelta = Vector2.zero; rt.anchoredPosition = Vector2.zero; }

    // ItemThumbnail (128x128) under a ThumbnailGenerator container, scaled to fit it (ThumbnailScaler)
    static void Thumbnail(Transform container, Dictionary<string, object> vo)
    {
        if (vo == null) return;
        var it = UiBuilder.Build("ItemThumbnail", container); if (it == null) return;
        var rt = (RectTransform)it.root.transform; rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f); rt.anchoredPosition = Vector2.zero;
        var cs = ((RectTransform)container).rect.size; float s = Mathf.Min(cs.x, cs.y);
        if (s <= 0) s = Mathf.Min(((RectTransform)container).sizeDelta.x, ((RectTransform)container).sizeDelta.y);
        rt.localScale = Vector3.one * (s > 0 ? s / 128f : 1f);
        var load = it.root.transform.Find("EffectRoot/Button/AsyncLoading"); if (load != null) load.gameObject.SetActive(false);
        var th = it.root.transform.Find("EffectRoot/Button/ContentNode/InGray/Thumbnail");
        var ri = th != null ? th.GetComponent<RawImage>() : null;
        var file = S(vo, "thumbnail");
        var tex = file != null ? UiBuilder.LoadTexture(Path.Combine(MvApp.UiDataDir, file)) : null;
        if (ri != null) { ri.texture = tex; ri.color = Color.white; ri.enabled = tex != null; }
        var amt = it.root.transform.Find("EffectRoot/Button/ContentNode/InGray/ContentAmount");
        if (amt != null)
        {
            bool show = B(vo, "show_amount") && S(vo, "amount_text") != null;
            amt.gameObject.SetActive(show);
            if (show) foreach (var x in amt.GetComponentsInChildren<Text>(true)) x.text = S(vo, "amount_text");
        }
    }

    // difficultyImage.color = difficultyColors[GetDifficultyColor index] (prefab serialized colours)
    static void DifficultyColor(UiTree t, int index)
    {
        var img = t.Get<Image>(M + "HeaderContainer/CaptureContainer/DifficultyImage"); if (img == null) return;
        var sc = t.Script(t.root, "PopupLiveDetail"); object raw;
        if (sc == null || !sc.TryGetValue("raw", out raw)) return;
        object cols; if (!(raw is Dictionary<string, object>) || !((Dictionary<string, object>)raw).TryGetValue("difficultyColors", out cols)) return;
        var list = cols as List<object>; if (list == null || index < 0 || index >= list.Count) return;
        var c = list[index] as Dictionary<string, object>; if (c == null) return;
        img.color = new Color((float)N(c, "r", 1), (float)N(c, "g", 1), (float)N(c, "b", 1), (float)N(c, "a", 1));
    }

    static void GimmickText(UiTree cell, string name, string raw)
    {
        var g = cell.root.transform.Find(name); var tx = g != null ? g.GetComponent<Text>() : null;
        if (tx == null || raw == null) return;
        tx.text = UiStrings.Clean(raw);
        UiInlineImage.Attach(tx, raw);
    }

    static void Scroll(UiTree t, string path)
    {
        var sv = t.Find(path); if (sv == null) return;
        var sr = sv.GetComponent<ScrollRect>() ?? sv.AddComponent<ScrollRect>();
        sr.horizontal = false; sr.vertical = true; sr.movementType = ScrollRect.MovementType.Elastic; sr.elasticity = 0.1f;
        sr.inertia = true; sr.decelerationRate = 0.135f; sr.scrollSensitivity = 30f;
        var vp = t.Find(path + "/Viewport"); if (vp == null) return;
        Stretch((RectTransform)vp.transform);
        sr.viewport = (RectTransform)vp.transform;
        if (vp.GetComponent<Mask>() == null && vp.GetComponent<RectMask2D>() == null) vp.AddComponent<RectMask2D>();
        var c = t.Find(path + "/Viewport/Content"); if (c == null) return;
        sr.content = (RectTransform)c.transform;
        if (sv.GetComponent<Graphic>() == null) sv.AddComponent<UiRaycastArea>();
        var bar = t.Find(path + "/ScrollbarVertical");
        if (bar != null)
        {
            var sb = bar.GetComponent<Scrollbar>() ?? bar.AddComponent<Scrollbar>();
            sb.direction = Scrollbar.Direction.BottomToTop; sb.transition = Selectable.Transition.None;
            var h = t.Find(path + "/ScrollbarVertical/SlidingArea/Handle"); if (h != null) { sb.handleRect = (RectTransform)h.transform; sb.targetGraphic = h.GetComponent<Graphic>(); }
            sr.verticalScrollbar = sb; sr.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide; sr.verticalScrollbarSpacing = 0;
        }
    }

    static void SetTexts(UiTree t, string path, string s) { var g = t.Find(path); if (g == null || s == null) return; foreach (var x in g.GetComponentsInChildren<Text>(true)) x.text = s; }
    static void Txt(UiTree t, string path, string s) { var g = t.Find(path); var x = g != null ? g.GetComponent<Text>() : null; if (x != null && s != null) x.text = s; }
    static void Active(UiTree t, string path, bool on) { var g = t.Find(path); if (g != null) g.SetActive(on); }
}
