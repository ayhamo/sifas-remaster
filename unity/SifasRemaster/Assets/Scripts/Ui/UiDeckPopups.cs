// The two pickers of the MV deck screen (library/ui_probe/deck_customize.md 4-5), each in a BasicPopupFrame (UiPopup).
//  LiveMvDeckMemberSelectPopup (OnApply 0x25CF5E4): title 690012 "Switch Video Members", negative "Close" (690022) only,
//    ApplySize(3) = L 1312x722. Groups (m_member_group by display_order, only groups with members), members by id in rows
//    of 12 (Buffer(Constant.HomeNaviMemberHorizontalShowMax = 12)), the slot's member pre-selected (b__8 0x25F58C4).
//    OnClickCell 0x25CF944: select the tapped cell, then Close(OnPositive): a tap picks and closes at once.
//  SuitChangePopup (OnApply 0x24713AC): title PopupDM.GetSuitChangeTitleText (dic 371), positive OK (367) only, size 2 =
//    M 952x722; the member's suits, the current one pre-selected (Order ctor 0x2471A98); a tile tap only selects
//    (cell b__10_0 -> ApplySelectState); OK (b__7_0 0x24717C4) applies. The Rina board toggle (member 209, OnApply
//    0x24713AC) is shown and always clickable (no save, so IsRinaBoardUnlocked is taken as true); its value is read only on OK.
// Group header colours: GroupColors (m_member_group navi popup colours). MemberThumbnail scale: ThumbnailScaler, 90/128.
// Group layout (CategorizeTileViewVertical, traced above OpenMemberSelect): header 404x34 at x 16, 14 to the
//   first row, rows 1192x120 at x 14 apart, 16 from a group's last row to the next header; members top-aligned in the row.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;

public static class UiDeckPopups
{
    public static UiPopup Current;      // the open picker
    // The back key of the open picker (MvDeckUi.Update on Escape). Neither SuitChangePopup.Order ctor 0x2471A98 nor
    // LiveMvDeckMemberSelectPopup.Order ctor 0x25D055C sets BackKeyTargetButton, so BasicPopupFrame.OnCompleteOpen 0x2BA58E4
    // registers the first active footer button in the order Negative (0x80), Optional (0x78), Positive (0x88):
    // member picker = Close (no pick), suit picker = OK (applies the selected suit).
    public static Action BackKey;

    static UiPopup Frame(string name, string title, Vector2 size, out UiTree ft)
    {
        var p = UiPopup.Create(name, 5, true, out ft); if (p == null) return null;
        ft.SetText("Window/Background/Header/TitleText", title);
        var bg = ft.Find("Window/Background"); if (bg != null) ((RectTransform)bg.transform).sizeDelta = size;
        foreach (var n in new[] { "ButtonNegativeM", "ButtonOptionalM", "ButtonPositiveM" }) { var g = ft.Find(n); if (g != null) g.SetActive(false); }
        Current = p; BackKey = null;
        return p;
    }

    // one visible footer button: PopupDefine Button1 408x72. Each picker shows exactly one, so it is also the back-key target.
    static void FooterButton(UiTree ft, UiPopup p, string node, string text, Action a)
    {
        var g = ft.Find(node); if (g == null) return;
        g.SetActive(true); ((RectTransform)g.transform).sizeDelta = new Vector2(408, 72);
        foreach (var t in g.GetComponentsInChildren<Text>(true)) t.text = text;
        Action press = () => { if (!p.IsTransitioning && UiSubmitLock.TryLock()) a(); };   // BasicPopupFrame.json colleague coolTime 0.2
        ft.OnClick(node, () => press());
        BackKey = press;
    }

    static void Closed() { Current = null; BackKey = null; stagePick = null; setPick = null; stageTiles.Clear(); stageSections.Clear(); }

    static UiTree Content(UiTree ft, string screen)
    {
        var content = ft.Find("Window/Background/Content"); var json = UiBuilder.LoadScreen(screen);
        if (content == null || json == null) { Debug.LogError("[UI] " + screen + ": frame or export missing"); return null; }
        var tree = UiBuilder.Build(json, content.transform);
        var rt = (RectTransform)tree.root.transform; rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f); rt.anchoredPosition = Vector2.zero;
        return tree;
    }

    static RectTransform ScrollView(UiTree tree, string path)
    {
        var sv = tree.Find(path); if (sv == null) return null;
        var sr = sv.GetComponent<ScrollRect>() ?? sv.AddComponent<ScrollRect>();
        sr.horizontal = false; sr.vertical = true; sr.movementType = ScrollRect.MovementType.Elastic; sr.elasticity = 0.1f;
        sr.inertia = true; sr.decelerationRate = 0.135f; sr.scrollSensitivity = 30f;
        var vp = tree.Find(path + "/Viewport");
        sr.viewport = (RectTransform)vp.transform;
        if (vp.GetComponent<Mask>() == null && vp.GetComponent<RectMask2D>() == null) vp.AddComponent<RectMask2D>();
        var c = (RectTransform)tree.Find(path + "/Viewport/Content").transform;
        c.anchorMin = new Vector2(0, 1); c.anchorMax = new Vector2(1, 1); c.pivot = new Vector2(0.5f, 1); c.anchoredPosition = Vector2.zero; c.sizeDelta = new Vector2(0, c.sizeDelta.y);
        sr.content = c;
        if (sv.GetComponent<Graphic>() == null) sv.AddComponent<UiRaycastArea>();
        var bar = tree.Find(path + "/ScrollbarVertical");
        if (bar != null)
        {
            var sb = bar.GetComponent<Scrollbar>() ?? bar.AddComponent<Scrollbar>();
            sb.direction = Scrollbar.Direction.BottomToTop; sb.transition = Selectable.Transition.None;
            var h = tree.Find(path + "/ScrollbarVertical/SlidingArea/Handle"); if (h != null) { sb.handleRect = (RectTransform)h.transform; sb.targetGraphic = h.GetComponent<Graphic>(); }
            sr.verticalScrollbar = sb; sr.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHideAndExpandViewport; sr.verticalScrollbarSpacing = 0;
        }
        var fit = c.GetComponent<ContentSizeFitter>() ?? c.gameObject.AddComponent<ContentSizeFitter>();
        fit.horizontalFit = ContentSizeFitter.FitMode.Unconstrained; fit.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        return c;
    }

    static Button Click(GameObject g, Action a)
    {
        var b = g.GetComponent<Button>();
        if (b == null) { b = g.AddComponent<Button>(); b.transition = Selectable.Transition.None; b.navigation = new Navigation { mode = Navigation.Mode.None }; }
        if (b.targetGraphic == null) b.targetGraphic = g.GetComponent<Graphic>();
        b.onClick.RemoveAllListeners(); b.onClick.AddListener(() => a());
        return b;
    }

    static void SetText(Transform t, string s) { foreach (var x in t.GetComponentsInChildren<Text>(true)) x.text = s; }

    // ---------------------------------------------------------------- LiveMvDeckMemberSelectPopup
    // Group layout, ProductCategorizeTileViewVertical serialized values (export LiveMvDeckMemberSelectPopup.json): padding
    // left 16 / top 0, cellSize 1192x120 (one row = one cell), spacing (10, 14), categorySize 404x34, categoryPivot 0.5,
    // categorySpacing 14, categoryBlockSpacing 16, categoryAnchor TopLeft. CategorizeModelLogicProxyVertical:
    //  GetCategoryPosition 0x2C3CCD4: header k at (padding.left + pivot.x * 404, -(padding.top + pivot.y * 34 + sum over the
    //    earlier groups of [GetCategorySizeWithSpacing 0x2C3CB70 (34 + 14) + rows * (120 + 14) - 14 + 16])); the view sets
    //    anchor/pivot/size from it (CategorizeViewLogicProxy.UpdateCategoryTransform 0x2C4041C);
    //  rows: TileModelVertical.CellPosition 0x32C20C8 (padding.left + col * (w + 10), padding.top + row * (120 + 14)) plus
    //    GetOffsetPosition 0x2C3CF08 = (k + 1) * (34 + 14) + k * (16 - 14) for group k (CategorizeTileModelVertical.CellPosition
    //    0x2C3DE04). So: header, 14 (categorySpacing), rows 14 apart (cell spacing), 16 (categoryBlockSpacing), next header.
    //  Row cell (MemberRowTemplate): HorizontalLayoutGroup padding 0, spacing 10, childAlignment UpperLeft, no control; the
    //    row OnApply 0x25CF258 only instantiates the member cells. So the 90x90 members sit at the row's top-left.
    const float GroupPadLeft = 16, CategorySpacing = 14, RowSpacing = 14, CategoryBlockSpacing = 16;

    static void Gap(Transform content, float h)
    {
        var g = new GameObject("Gap", typeof(RectTransform)); g.transform.SetParent(content, false);
        ((RectTransform)g.transform).sizeDelta = new Vector2(0, h);
    }

    public static void OpenMemberSelect(int currentMember, Action<int> onPick)
    {
        if (Current != null) return;
        UiTree ft;
        var p = Frame("LiveMvDeckMemberSelectPopup", UiStrings.Dic(690012) ?? "Switch Video Members", new Vector2(1312, 722), out ft); if (p == null) return;
        FooterButton(ft, p, "ButtonNegativeM", UiStrings.Dic(690022) ?? "Close", () => p.Close(Closed));
        var tree = Content(ft, "LiveMvDeckMemberSelectPopup");
        var content = tree != null ? ScrollView(tree, "CategorizeTileViewVertical") : null;
        var groupT = tree != null ? tree.Find("Template/MemberGroupTemplate") : null;
        var rowT = tree != null ? tree.Find("Template/MemberRowTemplate") : null;
        var cellT = tree != null ? tree.Find("Template/MemberTemplate") : null;
        if (content == null || groupT == null || rowT == null || cellT == null) { p.Open(); return; }
        var lay = content.gameObject.AddComponent<VerticalLayoutGroup>();
        // the gaps differ (14 / 14 / 16), so spacing 0 plus Gap spacers; padding left 16 for headers and rows alike
        lay.spacing = 0; lay.padding = new RectOffset((int)GroupPadLeft, 0, 0, 0); lay.childAlignment = TextAnchor.UpperLeft;
        lay.childControlWidth = lay.childControlHeight = lay.childForceExpandWidth = lay.childForceExpandHeight = false;

        var cells = new List<GameObject>(); bool picked = false, first = true;
        foreach (var g in MvDeckUi.Groups())
        {
            var ids = MvDeckUi.MemberIds().Where(id => MvDeckUi.GroupOf(id) == g.Key && !MvDeckUi.IsArcadeMember(id)).OrderBy(id => id).ToList();
            if (ids.Count == 0) continue;
            if (!first) Gap(content, CategoryBlockSpacing);
            first = false;
            var head = UnityEngine.Object.Instantiate(groupT, content); head.name = "Group" + g.Key;
            SetText(head.transform, g.Value);
            GroupColors(head.transform, g.Key);
            Gap(content, CategorySpacing);
            for (int r = 0; r < ids.Count; r += 12)
            {
                if (r > 0) Gap(content, RowSpacing);
                var row = UnityEngine.Object.Instantiate(rowT, content); row.name = "Row";
                var hl = row.GetComponent<HorizontalLayoutGroup>() ?? row.AddComponent<HorizontalLayoutGroup>();
                hl.padding = new RectOffset(0, 0, 0, 0); hl.spacing = 10; hl.childAlignment = TextAnchor.UpperLeft;
                hl.childControlWidth = hl.childControlHeight = hl.childForceExpandWidth = hl.childForceExpandHeight = false;
                foreach (var id in ids.Skip(r).Take(12))
                {
                    var cell = UnityEngine.Object.Instantiate(cellT, row.transform); cell.name = "Member" + id; cells.Add(cell);
                    var thumb = cell.transform.Find("MemberThumbnailContainer/MemberThumbnail");
                    // cell OnApply: thumbnail.Scaler.ScaleToRect(thumbnailContainer, MemberThumbnail.DefaultSize) (ScaleToRect
                    // 0x23903E0 -> ScaleToSize 0x23902C0: localScale = (rect.w / 128, rect.h / 128, 1) unless equal; DefaultSize
                    // 128x128 from MemberThumbnail.cctor 0x23B76DC); the container stretches over the 90x90 MemberTemplate
                    if (thumb != null) thumb.localScale = new Vector3(90f / 128f, 90f / 128f, 1f);
                    var load = cell.transform.Find("MemberThumbnailContainer/MemberThumbnail/Button/AsyncLoading"); if (load != null) load.gameObject.SetActive(false);
                    var img = cell.transform.Find("MemberThumbnailContainer/MemberThumbnail/Button/ContentNode/InGray/Thumbnail");
                    var ri = img != null ? img.GetComponent<RawImage>() : null;
                    if (ri != null) { ri.texture = MvDeckUi.MemberThumb(id); ri.enabled = ri.texture != null; }
                    var sel = cell.transform.Find("IsSelected"); if (sel != null) sel.gameObject.SetActive(id == currentMember);
                    var btn = cell.transform.Find("MemberThumbnailContainer/MemberThumbnail/Button");
                    int k = id;
                    if (btn != null) Click(btn.gameObject, () =>
                    {
                        if (picked || p.IsTransitioning || !UiSubmitLock.TryLock()) return;   // member cell colleague coolTime 0.2
                        picked = true;
                        foreach (var c in cells) { var s = c.transform.Find("IsSelected"); if (s != null) s.gameObject.SetActive(c.name == "Member" + k); }
                        p.Close(() => { Closed(); onPick(k); });
                    });
                }
            }
        }
        p.Open();
    }

    // LiveMvDeckMemberSelectCategorizedListViewCategory.OnApply 0x25CEBA8: background (Name Image).color = BackgroundColor,
    // categoryTitle text colour = TextColor, its TextOutline effectColor = TextOutlineColor; LiveMvMemberGroupVO ctor 0x25F57F8
    // takes them from MemberGroupMaster.Row NaviPopupBackgroundColor / NaviPopupTextColor / NaviPopupTextOutlineColor.
    // Values: m_member_group navi_popup_background_color / _text_color / _text_outline_color (0xRRGGBBAA, masterdata.db);
    // they are not in members.json, so they are copied here.
    static readonly Dictionary<int, uint[]> NaviPopupColors = new Dictionary<int, uint[]>
    {
        { 1, new uint[] { 0xFF60C1FF, 0xFFFFFFFF, 0xD10275FF } },
        { 2, new uint[] { 0x19A9F4FF, 0xFFFFFFFF, 0x077BB8FF } },
        { 3, new uint[] { 0xDBBA36FF, 0xFFFFFFFF, 0xB3910AFF } },
        { 4, new uint[] { 0xFFFFFFFF, 0xFFFFFFFF, 0xFFFFFFFF } },
        { 100, new uint[] { 0xFFFFFFFF, 0xFFFFFFFF, 0xFFFFFFFF } },
    };

    static Color Rgba(uint v) { return new Color((v >> 24) / 255f, ((v >> 16) & 255) / 255f, ((v >> 8) & 255) / 255f, (v & 255) / 255f); }

    static void GroupColors(Transform head, int group)
    {
        uint[] c; if (!NaviPopupColors.TryGetValue(group, out c)) return;
        var bg = head.Find("Name"); var img = bg != null ? bg.GetComponent<Image>() : null; if (img != null) img.color = Rgba(c[0]);
        var tv = head.Find("TextView"); if (tv == null) return;
        foreach (var t in tv.GetComponents<Text>()) t.color = Rgba(c[1]);
        var ol = tv.GetComponent<UiProductOutline>(); if (ol != null) ol.effectColor = Rgba(c[2]);
    }

    static void RinaToggle(UiTree tree, UiPopup p, int member, int view, Func<bool> get, Action<bool> set)
    {
        var root = tree.Find("Toggle"); if (root == null) return;
        root.SetActive(view != 0);
        if (view == 0) return;
        var desc = tree.Find("Toggle/DescriptionText"); var dt = desc != null ? desc.GetComponent<Text>() : null;
        if (dt != null) dt.text = UiStrings.Clean(UiStrings.Get("m_dic_member_face_board_unlock_text_" + member) ?? "");
        var sw = tree.Find("Toggle/ToggleSwitch"); if (sw == null) return;
        var knob = tree.Find("Toggle/ToggleSwitch/Knob"); var on = tree.Find("Toggle/ToggleSwitch/OnBackGround"); var off = tree.Find("Toggle/ToggleSwitch/OffBackGround");
        Action<bool, bool> apply = (v, animate) =>
        {
            if (on != null) on.SetActive(v); if (off != null) off.SetActive(!v);
            if (knob == null) return;
            var rt = (RectTransform)knob.transform; var to = new Vector2(v ? 44 : -44, 0);
            if (animate) p.StartCoroutine(Slide(rt, to, 0.1f)); else rt.anchoredPosition = to;
        };
        apply(get(), false);
        Click(sw, () =>
        {
            if (p.IsTransitioning || !UiSubmitLock.TryLock()) return;   // ProductButton colleague coolTime 0.2 s (SuitChangePopup.json)
            set(!get()); apply(get(), true);
        });
    }

    static System.Collections.IEnumerator Slide(RectTransform rt, Vector2 to, float dur)
    {
        var from = rt.anchoredPosition; float t = 0;
        while (t < dur) { t += Time.unscaledDeltaTime; rt.anchoredPosition = Vector2.Lerp(from, to, Mathf.Clamp01(t / dur)); yield return null; }
    }

    // ---------------------------------------------------------------- CUSTOM stage picker (not in the game)
    // The deck screen's Custom Stage toggle (MvDeckUi, the last toggle of the stage row) opens it, in the member
    // picker's frame, scroll view and group headers, 3 tiles per row; a tap picks and closes, as in the member picker; Close
    // keeps the deck as it was.
    //  - a SIFAS song (CustomStage.cs): every other song's own stage (its last 3D MV by position = the deck's default stage, the
    //    "Special Stage") that is in the library, grouped by member group; a SIFAS song with arcade data and its show
    //    (SifasArcStages) gets the arcade stages of its group first, under "This song's stages" (ArcStageModel.SifasOn);
    //  - an arcade-only song (ArcStageModel, borrowed stage): the arcade stages in <exe>/ArcadeStages with a model export
    //    (arcstage.json + .bin), the ones with this song's cues (cues_<live>.json: the stage show runs with the song) first under
    //    "This song's stages", then the rest under "Other arcade stages" (static stage: no show without the song's cues).
    // User 12-09: every section header opens / closes its section (all start closed); a SIFAS song with arcade data also gets
    // the other arcade stages (no light show), and the arcade sections come before the other songs' SIFAS stages.
    public class StageEntry { public string dir, song, thumb; public int group, liveId; }   // thumb: the played stage's picture (SongSelectUi.StageThumb; ui data path)
    public static List<StageEntry> StageList()
    {
        var list = new List<StageEntry>();
        if (SongSelectUi.Songs == null) return list;
        foreach (var s in SongSelectUi.Songs)
        {
            if (s.arcadeOnly) continue;
            var mv = s.mvs.Where(m => m.S("kind") != "video").OrderBy(m => m.N("position")).LastOrDefault();
            var dir = mv != null ? mv.S("dir") : null;
            if (string.IsNullOrEmpty(dir) || !System.IO.File.Exists(System.IO.Path.Combine(System.IO.Path.Combine(MvApp.MvsDir, dir), "manifest.json"))) continue;
            list.Add(new StageEntry { dir = dir, song = s.name, group = s.group, liveId = s.liveId, thumb = SongSelectUi.StageThumb(mv) });   // the picture of the stage it plays
        }
        return list.OrderBy(e => e.group).ThenBy(e => e.liveId).ToList();
    }

    // CUSTOM (user 2026-12-02) the generic SIFAS stages: a stage_id that is an own stage of more than one SIFAS song at a place
    // other than the song's last (its Special Stage). In songs.json that is Auditorium 1000702 and Outdoor 1000801 (110 songs
    // each); 12007's 1000710 / 1000810 belong to it alone, so they are not generic. The deck shows no own toggle for a generic
    // stage (MvDeckUi.HideOwnToggle); the Custom Stage picker offers each generic stage to every SIFAS song instead (GenericTiles).
    static Dictionary<long, Dictionary<string, object>> genericStages;   // stage_id -> one MV row of it (name, thumbnail)
    static Dictionary<long, Dictionary<string, object>> GenericStages()
    {
        if (genericStages != null || SongSelectUi.Songs == null) return genericStages ?? new Dictionary<long, Dictionary<string, object>>();
        var users = new Dictionary<long, HashSet<int>>(); var row = new Dictionary<long, Dictionary<string, object>>();
        foreach (var s in SongSelectUi.Songs)
        {
            if (s.arcadeOnly) continue;
            var own = s.mvs.Where(m => m.S("kind") != "video").OrderBy(m => m.N("position")).ToList();
            for (int i = 0; i < own.Count - 1; i++)
            {
                long id = (long)own[i].N("stage_id"); if (id == 0) continue;
                HashSet<int> u; if (!users.TryGetValue(id, out u)) users[id] = u = new HashSet<int>();
                u.Add(s.liveId); if (!row.ContainsKey(id)) row[id] = own[i];
            }
        }
        genericStages = new Dictionary<long, Dictionary<string, object>>();
        foreach (var kv in users.Where(kv => kv.Value.Count > 1).OrderBy(kv => kv.Key)) genericStages[kv.Key] = row[kv.Key];
        Debug.Log("[UI] generic SIFAS stages (an own stage of " + "more than one song, not its last): " + string.Join(", ", genericStages.Select(kv => kv.Key + " " + kv.Value.S("stage_name") + " (" + users[kv.Key].Count + " songs)").ToArray()));
        return genericStages;
    }
    public static bool IsGenericStage(Dictionary<string, object> mv) { return mv != null && GenericStages().ContainsKey((long)mv.N("stage_id")); }
    // the generic stages for a SIFAS song's Custom Stage picker: each one from the song's own MV of that stage when it is in the
    // library (the same song: its stage timeline is this song's), else the first library MV of the stage
    public static int GenericCount(int liveId) { return GenericTiles(liveId).Count; }
    static List<Tile> GenericTiles(int liveId)
    {
        var tiles = new List<Tile>();
        if (SongSelectUi.Songs == null) return tiles;
        Func<string, bool> local = d => !string.IsNullOrEmpty(d) && System.IO.File.Exists(System.IO.Path.Combine(System.IO.Path.Combine(MvApp.MvsDir, d), "manifest.json"));
        foreach (var kv in GenericStages())
        {
            Dictionary<string, object> pick = null;
            foreach (var s in SongSelectUi.Songs.Where(x => !x.arcadeOnly).OrderBy(x => x.liveId == liveId ? 0 : 1).ThenBy(x => x.liveId))
            {
                pick = s.mvs.FirstOrDefault(m => m.S("kind") != "video" && (long)m.N("stage_id") == kv.Key && local(m.S("dir")));
                if (pick != null) break;
            }
            if (pick == null) continue;
            var th = pick.S("stage_thumbnail");
            tiles.Add(new Tile { key = pick.S("dir"), label = pick.S("stage_name") ?? kv.Value.S("stage_name"), pic = th != null ? System.IO.Path.Combine(MvApp.UiDataDir, th) : null });
        }
        return tiles;
    }

    // the label of a stored SIFAS stage choice (null = own): the song whose MV it is, else the folder name; "<name> (missing)"
    // when that folder has no manifest.json (the player then plays the own stage, CustomStage.OpenStageSource). The saved choice
    // is kept: the stage is back once the folder is.
    public static string StageLabel(string dir)
    {
        if (string.IsNullOrEmpty(dir)) return "Own";
        string name = dir;
        if (SongSelectUi.Songs != null)
            foreach (var s in SongSelectUi.Songs)
            {
                var mv = s.mvs.FirstOrDefault(m => m.S("dir") == dir);
                if (mv != null) { name = IsGenericStage(mv) ? (mv.S("stage_name") ?? s.name) : s.name; break; }   // a generic stage by its name (Auditorium / Outdoor Stage)
            }
        var full = System.IO.Path.IsPathRooted(dir) ? dir : System.IO.Path.Combine(MvApp.MvsDir, dir);
        return System.IO.File.Exists(System.IO.Path.Combine(full, "manifest.json")) ? name : name + " (missing)";
    }

    // Arcade stage names: the arcade's stage table titles (common.pac.arcade stage_datas.bin s_stage_datas, printed by
    // notes/arcade_stage/gen/stage_table.py; rows 301-312 are the Saint Snow copies of st101-st112), in English. Stage files
    // that no table row names (st091, st113, st300) are "Stage NNN"; st090 / st190 are named below, st290 is hidden.
    static readonly Dictionary<string, string> ArcStageNames = new Dictionary<string, string>
    {
        { "st001", "Stage of Live" },              // ステージ・オブ・ライブ
        { "st002", "School Gymnasium" },           // 学院体育館
        { "st003", "Beach" },                      // ビーチ
        { "st004", "Pedestrian Street" },          // 歩行者天国
        { "st005", "Outdoor Arena" },              // 野外アリーナ
        { "st006", "Night and Light" },            // ナイトアンドライト
        { "st007", "Lawn Park" },                  // 芝生公園
        { "st008", "Fairy-Tale World" },           // メルヘンワールド
        { "st009", "Broadway" },                   // ブロードウェイ
        { "st011", "Grand Castle" },               // グランドキャッスル
        { "st012", "Chinatown" },                  // チャイナタウン
        { "st013", "Cyberspace" },                 // サイバースペース
        { "st014", "Dream Marine" },               // ドリーム・マリン号
        { "st015", "Twinkle Park" },               // トゥインクル・パーク
        { "st016", "Floral Garden" },              // フローラル・ガーデン
        { "st017", "Nine's Dream Hall" },          // ナインズ・ドリームホール
        { "st018", "Seaside Park" },               // 海浜公園
        { "st019", "Sakura Garden" },              // サクラ・ガーデン
        { "st101", "Grand Arena" },                // グランドアリーナ
        { "st102", "Sunshine Arena" },             // サンシャインアリーナ
        { "st103", "Sunshine Arena (Evening)" },   // サンシャインアリーナ（夕方）
        { "st104", "Sunshine Arena (Night)" },     // サンシャインアリーナ（夜）
        { "st105", "Natural Cafe" },               // ナチュラルカフェ
        { "st106", "Twilight City" },              // トワイライトシティ
        { "st107", "Rock Fire" },                  // ロックファイヤー
        { "st108", "Nakamise Shopping Street" },   // 仲見世通り商店街
        { "st109", "Old Capital Garden" },         // 古都庭園
        { "st110", "Tropical Resort" },            // トロピカルリゾート
        { "st111", "Live of Night Rock" },         // ライブ・オブ・ナイトロック
        { "st112", "HAKODATE" },                   // HAKODATE
        // no table row: plain backdrops (white room; green screen, 0,254,0). User 2026-12-01: named by what they show.
        { "st090", "White background" },
        { "st190", "Green background" },
    };
    // stage files that are not arcade stages to offer: left out of the picker (ArcStageList, SifasArcStages, SifasOnlyArcStages),
    // of the deck's default stage (MvDeckUi.FindArcDefault) and of a saved choice (MvSettings.ArcStage reads it as none, so the
    // song's default plays). Their files stay in ArcadeStages.
    //  - st290: a byte-identical copy of st190 (arcstage.bin and every texture equal)
    //  - st091 (viewer stage 91, the summer-coloured map): not an arcade stage; a failed attempt to import a SIFAS stage into the
    //    arcade (user 2026-12-02)
    public static readonly HashSet<string> ArcStageExcluded = new HashSet<string> { "st290", "st091" };
    static HashSet<string> ArcStageHidden { get { return ArcStageExcluded; } }
    public static string ArcStageName(string id)
    {
        if (string.IsNullOrEmpty(id)) return "Borrowed";
        string n; if (ArcStageNames.TryGetValue(id, out n)) return n;
        return id.StartsWith("st", StringComparison.Ordinal) ? "Stage " + id.Substring(2) : id;
    }
    // the label of a stored arcade stage choice; "(missing)" when its export is gone (the borrowed stage then plays, ArcStageModel)
    public static string ArcStageLabel(string id) { return ArcStageName(id) + (ArcStageModel.Playable(id) ? "" : " (missing)"); }

    // the arcade stages the picker offers: stNNN folders with a model export, in three parts (README "Any song on any stage"):
    //  - own: the stages the arcade offers for this song, i.e. the stage table rows of the song's group (the arcade's stage select
    //    lists only rows of the player's group mode, its song select only songs of that mode: ll3.exe 1e0d10 / 10d8f2), or a stage
    //    with its own cues_<live>.json; with a show;
    //  - show: other stages whose gimmick rows answer the song's records (a stage file without a table row, st091 / st113 /
    //    st300, for an Aqours song);
    //  - the rest: static (another group's stages: mu's songs carry only record-299 gate records, which only the mu's stages'
    //    gate rows answer, Aqours / Saint Snow songs only slot records, which only the Aqours stages' slot rows answer; and the
    //    stages without a gimmick table, st090 / st190).
    // A stage with show.json but no stagelink.json and the song's songs/ cues counts as show (the vocabulary is not known).
    public static List<string> ArcStageList(int liveId, out HashSet<string> own, out HashSet<string> show)
    {
        own = new HashSet<string>(); show = new HashSet<string>(); var list = new List<string>();
        var root = ArcStageModel.StagesRoot;
        if (!System.IO.Directory.Exists(root)) return list;
        var song = SongVocab(liveId);
        foreach (var d in System.IO.Directory.GetDirectories(root).Select(x => System.IO.Path.GetFileName(x)).OrderBy(x => x, StringComparer.Ordinal))
        {
            if (!d.StartsWith("st", StringComparison.Ordinal) || ArcStageHidden.Contains(d) || !ArcStageModel.Playable(d)) continue;
            list.Add(d);
            var dir = ArcStageModel.DirOf(d);
            if (!System.IO.File.Exists(System.IO.Path.Combine(dir, "show.json"))) continue;
            bool pair = System.IO.File.Exists(System.IO.Path.Combine(dir, "cues_" + liveId + ".json"));
            var link = ArcStageModel.Link(dir);
            bool answers = song != null && (link == null || (song.gate > 0 && link.gate > 0) || (song.slots != null && link.slots != null && song.slots.Intersect(link.slots).Any()));
            if (!pair && !answers) continue;
            show.Add(d);
            if (pair || (song != null && link != null && link.HasKind(song.group))) own.Add(d);
        }
        var o = own; var s = show;
        return list.Where(o.Contains).Concat(list.Where(x => s.Contains(x) && !o.Contains(x))).Concat(list.Where(x => !s.Contains(x))).ToList();
    }
    // A SIFAS song's arcade stages (DESIGN.md section 7): only a song with its arcade version's data (Arcade/<live> with offset.txt
    // and a camera, no stage.txt: ArcDance.HasArcadeData) and its show (songs/cues_<live>.json, exported with the live's audio
    // offset); the stages the arcade itself offers for the song, i.e. the table rows of its group (ArcStageList's own set: the
    // arcade's stage select lists only its group mode's rows). Empty for any other song.
    public static List<string> SifasArcStages(int liveId)
    {
        var d = System.IO.Path.Combine(System.IO.Path.Combine(GameDir.Root, "Arcade"), liveId.ToString());
        if (!System.IO.Directory.Exists(d) || System.IO.File.Exists(System.IO.Path.Combine(d, "stage.txt")) || !System.IO.File.Exists(System.IO.Path.Combine(d, "offset.txt"))
            || System.IO.Directory.GetFiles(d, "*.arcc").Length == 0 || SongVocab(liveId) == null) return new List<string>();
        HashSet<string> own, show; var all = ArcStageList(liveId, out own, out show);
        return all.Where(own.Contains).ToList();
    }
    // A SIFAS-only song's arcade stages (DESIGN.md section 8: no arcade dance data, no stage.txt; its show is made from its own
    // SIFAS stage timeline, ArcSifShow, so every stage with a gimmick table can run it): own = the stage table rows of its group
    // (SIFAS member group 1 muse -> arcade kind 0, 2 Aqours -> kind 1: the stages the arcade offers that group), then every other
    // stage with show.json (Nijigasaki and the rest: the arcade has no Nijigasaki stages, so all of them), then the stages without
    // a gimmick table (st090 White / st190 Green background: static). ownCount / showCount: the sizes of the first two parts.
    // Empty for a song with arcade data or a borrowed stage (SifasArcStages / OpenArcStageSelect) and without any export.
    public static List<string> SifasOnlyArcStages(int liveId, int group, out int ownCount, out int showCount)
    {
        ownCount = showCount = 0;
        var d = System.IO.Path.Combine(System.IO.Path.Combine(GameDir.Root, "Arcade"), liveId.ToString());
        if (System.IO.File.Exists(System.IO.Path.Combine(d, "stage.txt"))
            || (System.IO.File.Exists(System.IO.Path.Combine(d, "offset.txt")) && System.IO.Directory.Exists(d) && System.IO.Directory.GetFiles(d, "*.arcc").Length > 0)) return new List<string>();
        var root = ArcStageModel.StagesRoot;
        if (!System.IO.Directory.Exists(root)) return new List<string>();
        int kind = group == 1 ? 0 : group == 2 ? 1 : -1;
        var own = new List<string>(); var show = new List<string>(); var other = new List<string>();
        foreach (var st in System.IO.Directory.GetDirectories(root).Select(x => System.IO.Path.GetFileName(x)).OrderBy(x => x, StringComparer.Ordinal))
        {
            if (!st.StartsWith("st", StringComparison.Ordinal) || ArcStageHidden.Contains(st) || !ArcStageModel.Playable(st)) continue;
            var dir = ArcStageModel.DirOf(st);
            if (!System.IO.File.Exists(System.IO.Path.Combine(dir, "show.json"))) { other.Add(st); continue; }
            var link = ArcStageModel.Link(dir);
            if (kind >= 0 && link != null && link.HasKind(kind)) own.Add(st); else show.Add(st);
        }
        ownCount = own.Count; showCount = show.Count;
        return own.Concat(show).Concat(other).ToList();
    }

    // the song's cue vocabulary from songs/cues_<live>.json (arc_stage_show.py song form): group, record-299 count, slots; null
    // when the song has no such file
    [Serializable] class SongVocabFile { public int group, gate; public int[] slots; }
    static SongVocabFile SongVocab(int liveId)
    {
        var f = System.IO.Path.Combine(ArcStageModel.SongsDir, "cues_" + liveId + ".json");
        if (!System.IO.File.Exists(f)) return null;
        try { return JsonUtility.FromJson<SongVocabFile>(System.IO.File.ReadAllText(f)); }
        catch (Exception e) { Debug.LogError("[UI] " + f + ": " + e.Message); return null; }
    }

    // a picker section: a group header (its colours from m_member_group by group id, an unknown id keeps the template's) and its
    // tiles (key, label)
    class TileSection { public string header; public int colors; public List<Tile> tiles; }
    // a picker tile: key (mv dir / stNNN), label, picture file (null or missing: a grey placeholder above the label)
    class Tile { public string key, label, pic; }
    // the picture of an arcade stage: <stage dir>/thumb.png, the arcade's own ui_stage_thumbnail.pac stage_<NNN> (the Saint Snow
    // rows 301-312 use st101-st112, whose pictures these are), or a frame of the empty stage for the 6 stages the arcade has none
    // for (notes/arcade_stage/thumbs/stage_thumbs.py)
    public static string ArcStageThumb(string id) { return System.IO.Path.Combine(ArcStageModel.DirOf(id), "thumb.png"); }

    static Action<string> stagePick;   // the open stage picker's pick (TestStagePick)
    const float HeadW = 760;           // the stage picker's section header width (the tile rows are 1172)
    // SIFAS song: the other songs' stages; current = the saved MV folder or arcade stage id (null = none); arcStages: the song's
    // arcade stages (SifasArcStages; null or empty: none), first, under "This song's stages" in the group's colours
    // sifasOnly (a SIFAS-only song, SifasOnlyArcStages): arcStages holds its arcade stages in three parts (ownCount of its group's,
    // showCount other stages with a gimmick table, the rest static), shown after the SIFAS stages as "Arcade stages: <group>",
    // "Arcade stages" and "Arcade stages (no show)"
    public static void OpenStageSelect(int liveId, int group, string current, Action<string> onPick, List<string> arcStages = null, bool sifasOnly = false, int ownCount = 0, int showCount = 0)
    {
        var names = new Dictionary<int, string>(); foreach (var kv in MvDeckUi.Groups()) names[kv.Key] = kv.Value;
        var all = StageList().Where(e => e.liveId != liveId).ToList();   // the song's own stages are the deck's stage toggles
        var secs = all.GroupBy(e => e.group).Select(g => { string gn; return new TileSection { header = names.TryGetValue(g.Key, out gn) ? gn : "", colors = g.Key,
            tiles = g.Select(e => new Tile { key = e.dir, label = e.song, pic = e.thumb != null ? System.IO.Path.Combine(MvApp.UiDataDir, e.thumb) : null }).ToList() }; }).ToList();
        int na = arcStages != null ? arcStages.Count : 0;
        // CUSTOM (user 12-09 "organize it"): the order is the Auditorium / Outdoor Stage (the generic stages, no longer own
        // toggles, user 2026-12-02), the arcade stages (the song's with its light show, then the others), then the other songs'
        // SIFAS stages by group; every section starts collapsed (OpenTiles)
        var front = new List<TileSection>();
        var gen = GenericTiles(liveId);
        if (gen.Count > 0) front.Add(new TileSection { header = "SIFAS stages", colors = group, tiles = gen });
        if (na > 0 && !sifasOnly)
        {
            front.Add(new TileSection { header = "This song's arcade stages (light show)", colors = group, tiles = arcStages.Select(ArcTile).ToList() });
            // user 12-09 (MIRACLE WAVE): the other arcade stages too; their light shows do not answer this song's cues, so they
            // play without one (ArcStageModel.Eligible takes any stage with an export)
            HashSet<string> o, s; var others = ArcStageList(liveId, out o, out s).Where(x => !arcStages.Contains(x)).ToList();
            var withShow = others.Where(s.Contains).ToList(); var noShow = others.Where(x => !s.Contains(x)).ToList();   // st113 / st300 answer Aqours songs' cues
            if (withShow.Count > 0) front.Add(new TileSection { header = "Other arcade stages (light show)", colors = group, tiles = withShow.Select(ArcTile).ToList() });
            if (noShow.Count > 0) front.Add(new TileSection { header = "Other arcade stages (no light show)", colors = group, tiles = noShow.Select(ArcTile).ToList() });
        }
        if (na > 0 && sifasOnly)
        {
            string gn; names.TryGetValue(group, out gn);
            var own = arcStages.Take(ownCount).ToList(); var shows = arcStages.Skip(ownCount).Take(showCount).ToList(); var rest = arcStages.Skip(ownCount + showCount).ToList();
            if (own.Count > 0) front.Add(new TileSection { header = "Arcade stages: " + (gn ?? "this group"), colors = group, tiles = own.Select(ArcTile).ToList() });
            if (shows.Count > 0) front.Add(new TileSection { header = own.Count > 0 ? "Other arcade stages" : "Arcade stages", colors = group, tiles = shows.Select(ArcTile).ToList() });
            if (rest.Count > 0) front.Add(new TileSection { header = "Arcade stages (no show)", colors = group, tiles = rest.Select(ArcTile).ToList() });
        }
        foreach (var sec in secs) if (!string.IsNullOrEmpty(sec.header)) sec.header += " SIFAS stages";   // the other songs' stages by group: "μ's SIFAS stages"
        secs.InsertRange(0, front);
        if (OpenTiles(secs, current, onPick))
            Debug.Log("[UI] stage list for live " + liveId + ": " + (gen.Count > 0 ? gen.Count + " generic (" + string.Join(", ", gen.Select(t => t.label + " " + t.key).ToArray()) + ") + " : "") + all.Count + " stages" + (na > 0 && !sifasOnly ? " + " + na + " arcade stages of its group: " + string.Join(",", arcStages.ToArray()) : "")
                + (na > 0 && sifasOnly ? " + " + na + " arcade stages (SIFAS-only song: " + ownCount + " of its group: " + string.Join(",", arcStages.Take(ownCount).ToArray()) + "; " + showCount + " other with a gimmick table: "
                    + string.Join(",", arcStages.Skip(ownCount).Take(showCount).ToArray()) + "; " + (na - ownCount - showCount) + " static: " + string.Join(",", arcStages.Skip(ownCount + showCount).ToArray()) + ")" : "")
                + ", current " + (current ?? "own"));
    }
    static Tile ArcTile(string id) { return new Tile { key = id, label = ArcStageName(id) + "  <size=16>" + id + "</size>", pic = ArcStageThumb(id) }; }

    // arcade-only song: the arcade stages; current = the saved stage id (null = the borrowed stage)
    public static void OpenArcStageSelect(int liveId, int group, string current, Action<string> onPick)
    {
        HashSet<string> ownSet, showSet; var all = ArcStageList(liveId, out ownSet, out showSet);
        Func<string, Tile> tile = ArcTile;
        var secs = new List<TileSection>();
        var own = all.Where(ownSet.Contains).ToList(); var shows = all.Where(x => showSet.Contains(x) && !ownSet.Contains(x)).ToList();
        var other = all.Where(x => !showSet.Contains(x)).ToList();
        if (own.Count > 0) secs.Add(new TileSection { header = "This song's arcade stages (light show)", colors = group, tiles = own.Select(tile).ToList() });
        if (shows.Count > 0) secs.Add(new TileSection { header = "Other arcade stages (light show)", colors = group, tiles = shows.Select(tile).ToList() });
        if (other.Count > 0) secs.Add(new TileSection { header = "Other arcade stages (no light show)", colors = group, tiles = other.Select(tile).ToList() });
        if (OpenTiles(secs, current, onPick))
            Debug.Log("[UI] arcade stage list for live " + liveId + ": " + all.Count + " stages (" + own.Count + " this song's: " + string.Join(",", own.ToArray()) + "; "
                + shows.Count + " other with a show: " + string.Join(",", shows.ToArray()) + "; " + other.Count + " static), current " + (current ?? "borrowed"));
    }

    static bool OpenTiles(List<TileSection> secs, string current, Action<string> onPick)
    {
        if (Current != null) return false;
        UiTree ft;
        var p = Frame("StageSelectPopup", "Custom Stage", new Vector2(1312, 722), out ft); if (p == null) return false;
        FooterButton(ft, p, "ButtonNegativeM", UiStrings.Dic(690022) ?? "Close", () => p.Close(() => { Closed(); stagePick = null; }));
        var tree = Content(ft, "LiveMvDeckMemberSelectPopup");
        var content = tree != null ? ScrollView(tree, "CategorizeTileViewVertical") : null;
        var groupT = tree != null ? tree.Find("Template/MemberGroupTemplate") : null;
        if (content == null || groupT == null) { p.Open(); return true; }
        var lay = content.gameObject.AddComponent<VerticalLayoutGroup>();
        // centred (user 12-09 "center them, it looks nicer"): each section header and its tile rows in the middle of the view,
        // as the outfit set picker
        lay.spacing = 0; lay.padding = new RectOffset(0, 0, 0, 0); lay.childAlignment = TextAnchor.UpperCenter;
        lay.childControlWidth = lay.childControlHeight = lay.childForceExpandWidth = lay.childForceExpandHeight = false;
        var font = UiBuilder.GetFont("FOT-SkipStd-B");   // as the deck screen's own buttons (UiDeckToggles.Button)
        var sprite = UiBuilder.GetSprite("ui_livepreparation_btn_01");
        bool picked = false;
        Action<string> pick = key =>
        {
            if (picked || p.IsTransitioning) return;
            picked = true;
            p.Close(() => { Closed(); stagePick = null; onPick(key); });
        };
        stagePick = pick;
        // picture card: a 16:9 picture (the SIFAS stage_thumbnail is 392x224, the arcade's 576x324) over a one-line label.
        // The card is the button sprite, 104 px square, sliced by the game only left / right: on a 277 px card its 10-row drop
        // shadow stretched to 27 px and ran over the label. Its opaque body is columns 9-94 / rows 8-93 (rows 94-103 the
        // shadow, the rest transparent), so a copy sliced with borders past the rounded corners and the shadow keeps them at
        // their size (CardSprite); the picture and the label sit inside the body.
        var card = CardSprite(sprite);
        var cv = content.GetComponentInParent<Canvas>();
        float bk = card != null && cv != null ? cv.referencePixelsPerUnit / card.pixelsPerUnit : 1f;   // canvas units per sprite pixel
        float TOP = 8 * bk, BOT = 10 * bk, SIDE = 9 * bk;
        const float W = 384, PAD = 4, LH = 46, G = 10;
        float PH = (W - 2 * (SIDE + PAD)) * 9f / 16f, H = TOP + PAD + PH + LH + BOT;
        bool first = true;
        stageTiles.Clear(); stageSections.Clear();
        foreach (var sec in secs)
        {
            if (!first) Gap(content, CategoryBlockSpacing);
            first = false;
            var head = UnityEngine.Object.Instantiate(groupT, content); head.name = "Group_" + sec.header;
            GroupColors(head.transform, sec.colors);
            // wider than the member picker's header (user 12-09: "Other arcade stages (light show) (2)" wrapped): centred, so
            // it has the room; the label keeps one line
            var hrt = (RectTransform)head.transform; hrt.sizeDelta = new Vector2(HeadW, hrt.sizeDelta.y);
            var hle = head.GetComponent<LayoutElement>(); if (hle != null) hle.preferredWidth = HeadW;
            foreach (var ht in head.GetComponentsInChildren<Text>(true)) ht.horizontalOverflow = HorizontalWrapMode.Overflow;
            // CUSTOM (user 12-09): a header is a button that opens / closes its section, with the tile count; all start closed
            var gap = new GameObject("Gap", typeof(RectTransform)); gap.transform.SetParent(content, false);
            ((RectTransform)gap.transform).sizeDelta = new Vector2(0, CategorySpacing);
            var items = sec.tiles; int nr = (items.Count + 2) / 3;
            var row = new GameObject("Rows_" + sec.header, typeof(RectTransform)); row.transform.SetParent(content, false);
            string title = sec.header + "  (" + items.Count + ")"; var headT = head.transform; var rowG = row; var gapG = gap.gameObject;
            Action<bool> show = open =>
            {
                rowG.SetActive(open); gapG.SetActive(open);
                SetText(headT, (open ? "－ " : "＋ ") + title);
                LayoutRebuilder.MarkLayoutForRebuild(content);
            };
            if (head.GetComponent<Graphic>() == null) head.AddComponent<UiRaycastArea>();
            Click(head, () => show(!rowG.activeSelf));
            stageSections[sec.header] = () => show(!rowG.activeSelf);
            show(false);
            ((RectTransform)row.transform).sizeDelta = new Vector2(3 * W + 2 * G, nr * H + (nr - 1) * G);
            var grid = row.AddComponent<GridLayoutGroup>(); grid.cellSize = new Vector2(W, H); grid.spacing = new Vector2(G, G);
            grid.startAxis = GridLayoutGroup.Axis.Horizontal; grid.childAlignment = TextAnchor.UpperLeft;
            grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount; grid.constraintCount = 3;
            foreach (var it in items)
            {
                var b = new GameObject("Stage_" + it.key, typeof(RectTransform), typeof(Image));
                b.transform.SetParent(row.transform, false);
                var img = b.GetComponent<Image>(); img.sprite = card; img.type = card != null && card.border != Vector4.zero ? Image.Type.Sliced : Image.Type.Simple;
                img.color = it.key == current ? new Color32(0xFF, 0x9E, 0xCB, 0xFF) : Color.white;
                var pic = new GameObject("Picture", typeof(RectTransform), typeof(RawImage)); pic.transform.SetParent(b.transform, false);
                var prt = (RectTransform)pic.transform; prt.anchorMin = prt.anchorMax = prt.pivot = new Vector2(0.5f, 1);
                prt.sizeDelta = new Vector2(W - 2 * (SIDE + PAD), PH); prt.anchoredPosition = new Vector2(0, -TOP - PAD);
                var raw = pic.GetComponent<RawImage>(); raw.raycastTarget = false; raw.color = new Color(0.86f, 0.86f, 0.89f);
                if (!string.IsNullOrEmpty(it.pic)) pic.AddComponent<LazyPicture>().file = it.pic;
                var t = new GameObject("Label", typeof(RectTransform)).AddComponent<Text>(); t.transform.SetParent(b.transform, false);
                var trt = (RectTransform)t.transform; trt.anchorMin = Vector2.zero; trt.anchorMax = new Vector2(1, 0); trt.pivot = new Vector2(0.5f, 0);
                trt.sizeDelta = new Vector2(-2 * SIDE - 16, LH); trt.anchoredPosition = new Vector2(0, BOT);
                t.font = font; t.fontSize = 24; t.alignment = TextAnchor.MiddleCenter; t.raycastTarget = false; t.supportRichText = true;
                t.resizeTextForBestFit = true; t.resizeTextMinSize = 12; t.resizeTextMaxSize = 24; t.horizontalOverflow = HorizontalWrapMode.Wrap;
                t.lineSpacing = 0.9f; t.color = new Color(0.235f, 0.235f, 0.302f); t.text = it.label;
                string k = it.key;
                stageTiles[k] = Click(b, () => { if (picked || !UiSubmitLock.TryLock()) return; pick(k); });
            }
        }
        p.Open();
        return true;
    }

    // the picker card: ui_livepreparation_btn_01 re-sliced (border left, bottom, right, top in sprite pixels: past the rounded
    // corners, which reach 3 px into the body, and past the shadow rows), made once. The game's own slicing of it
    // (sprites.json border 25, 0, 76, 0) is horizontal only: on a tall card it stretches the shadow with the height.
    static Sprite cardSprite;
    static Sprite CardSprite(Sprite s)
    {
        if (s == null) return null;
        if (cardSprite == null || cardSprite.texture != s.texture)
            cardSprite = Sprite.Create(s.texture, s.rect, new Vector2(0.5f, 0.5f), s.pixelsPerUnit, 0, SpriteMeshType.FullRect, new Vector4(12, 14, 12, 12));
        return cardSprite;
    }

    // a tile picture, loaded a few per frame (a SIFAS list is ~150 JPEGs; all at once would hold the popup's opening); a missing
    // file keeps the grey placeholder and is logged
    class LazyPicture : MonoBehaviour
    {
        public string file; static int frame, used; const int PerFrame = 6;
        void Update()
        {
            if (Time.frameCount != frame) { frame = Time.frameCount; used = 0; }
            if (used >= PerFrame) return;
            used++; enabled = false;
            var tex = UiBuilder.LoadTexture(file);
            var raw = GetComponent<RawImage>();
            if (tex != null) { raw.texture = tex; raw.color = Color.white; }
            else Debug.LogWarning("[UI] stage picture missing: " + file);
        }
    }

    // TEST (-uitest dstagepick:<mv dir | stNNN>): a tap on that tile of the open stage picker
    // (from the open picker's own list: a tile in a closed section is inactive, GameObject.Find would miss it)
    static readonly Dictionary<string, Button> stageTiles = new Dictionary<string, Button>();
    static readonly Dictionary<string, Action> stageSections = new Dictionary<string, Action>();   // header -> open / close
    public static void TestStagePick(string key)
    {
        Button btn; stageTiles.TryGetValue(key, out btn);
        if (btn == null || stagePick == null) { Debug.LogWarning("[UITEST] stage tile " + key + " not in an open stage picker"); return; }
        btn.onClick.Invoke();
    }
    // TEST (-uitest dstagesec:<header start>): a tap on the first section header of the open stage picker that starts with it
    public static void TestStageSection(string head)
    {
        var k = stageSections.Keys.FirstOrDefault(x => x.StartsWith(head, StringComparison.OrdinalIgnoreCase));
        if (k == null || stagePick == null) { Debug.LogWarning("[UITEST] stage section " + head + " not in an open stage picker (" + string.Join(" | ", stageSections.Keys.ToArray()) + ")"); return; }
        stageSections[k](); Debug.Log("[UITEST] stage section " + k + " tapped");
    }

    // ---------------------------------------------------------------- CUSTOM outfit set picker (user 2026-12-03)
    // MvDeckUi.OpenOutfitSets: one section per arcade outfit series, as the member picker lays out its groups (the
    // LiveMvDeckMemberSelectPopup export: header MemberGroupTemplate in the group's navi colours, 14, rows, 16, next header).
    // Headers and rows are centred in the view (user 2026-12-03). A row holds up to 10 pictures, each the suit popup's tile (SuitChangePopupSuitTileViewCell, 128) drawn at 108 (10 x 108
    // + 9 x 10 = 1170, the stage picker's row width), with the member's arcade outfit picture and no label. A tap on a picture
    // or on the header picks the set; the current set (every deck member who has it wears it) shows the tiles' select frame.
    public class OutfitSet { public string series, title; public int group; public List<int> members; public bool current; }
    static Action<string> setPick;   // the open set picker's pick (TestOutfitSetPick)
    const int SetCols = 10; const float SetTile = 108, SetGap = 10;
    public static void OpenOutfitSets(List<OutfitSet> sets, Action<string> onPick)
    {
        if (Current != null) return;
        UiTree ft;
        var p = Frame("OutfitSetPopup", "Select Outfit Set", new Vector2(1312, 722), out ft); if (p == null) return;
        FooterButton(ft, p, "ButtonNegativeM", UiStrings.Dic(690022) ?? "Close", () => p.Close(() => { Closed(); setPick = null; }));
        var tree = Content(ft, "LiveMvDeckMemberSelectPopup");
        var content = tree != null ? ScrollView(tree, "CategorizeTileViewVertical") : null;
        var groupT = tree != null ? tree.Find("Template/MemberGroupTemplate") : null;
        var cellScreen = UiBuilder.LoadScreen("SuitChangePopupSuitTileViewCell");
        if (content == null || groupT == null || cellScreen == null) { p.Open(); return; }
        var lay = content.gameObject.AddComponent<VerticalLayoutGroup>();
        // centred (user 2026-12-03: "make them center, left is bad"): each header and its picture row in the middle of the view
        lay.spacing = 0; lay.padding = new RectOffset(0, 0, 0, 0); lay.childAlignment = TextAnchor.UpperCenter;
        lay.childControlWidth = lay.childControlHeight = lay.childForceExpandWidth = lay.childForceExpandHeight = false;
        bool picked = false;
        Action<string> pick = key =>
        {
            if (picked || p.IsTransitioning) return;
            picked = true;
            p.Close(() => { Closed(); setPick = null; onPick(key); });
        };
        setPick = pick;
        bool first = true;
        foreach (var set in sets)
        {
            if (!first) Gap(content, CategoryBlockSpacing);
            first = false;
            var head = UnityEngine.Object.Instantiate(groupT, content); head.name = "Set_" + set.series;
            SetText(head.transform, set.title);
            GroupColors(head.transform, set.group);
            // a long name ("Function Rock (Special Color)") widens the header past the template's 404
            var hrt = (RectTransform)head.transform; var ht = head.GetComponentInChildren<Text>(true);
            if (ht != null) hrt.sizeDelta = new Vector2(Mathf.Max(hrt.sizeDelta.x, ht.preferredWidth + 48), hrt.sizeDelta.y);
            string key = set.series;
            Click(head, () => { if (picked || !UiSubmitLock.TryLock()) return; pick(key); });
            Gap(content, CategorySpacing);
            int n = set.members.Count, nr = (n + SetCols - 1) / SetCols, nc = Mathf.Min(n, SetCols);   // the row as wide as its pictures
            var row = new GameObject("Tiles_" + set.series, typeof(RectTransform)); row.transform.SetParent(content, false);
            ((RectTransform)row.transform).sizeDelta = new Vector2(nc * SetTile + (nc - 1) * SetGap, nr * SetTile + (nr - 1) * SetGap);
            var grid = row.AddComponent<GridLayoutGroup>(); grid.cellSize = new Vector2(SetTile, SetTile); grid.spacing = new Vector2(SetGap, SetGap);
            grid.startAxis = GridLayoutGroup.Axis.Horizontal; grid.childAlignment = TextAnchor.UpperCenter;
            grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount; grid.constraintCount = SetCols;
            foreach (var m in set.members)
            {
                var holder = new GameObject("Member" + m, typeof(RectTransform), typeof(UiRaycastArea)); holder.transform.SetParent(row.transform, false);
                var cell = UiBuilder.Build(cellScreen, holder.transform); if (cell == null) continue;
                var crt = (RectTransform)cell.root.transform; crt.anchorMin = crt.anchorMax = crt.pivot = new Vector2(0.5f, 0.5f);
                crt.anchoredPosition = Vector2.zero; crt.localScale = new Vector3(SetTile / 128f, SetTile / 128f, 1f);
                var r = cell.root.transform.Find("RawImage"); var ri = r != null ? r.GetComponent<RawImage>() : null;
                var icon = ArcHd.OutfitIcon(m, set.series);
                if (ri != null) { ri.texture = icon; ri.enabled = icon != null; }
                if (icon == null) Debug.LogWarning("[UI] outfit set " + set.series + ": no picture for member " + m);
                var bonus = cell.root.transform.Find("SuitBonusIcon"); if (bonus != null) bonus.gameObject.SetActive(false);
                var f = cell.root.transform.Find("SelectFrame"); if (f != null) f.gameObject.SetActive(set.current);
                foreach (var g in cell.root.GetComponentsInChildren<Graphic>(true)) g.raycastTarget = false;
                Click(holder, () => { if (picked || !UiSubmitLock.TryLock()) return; pick(key); });
            }
        }
        // opened at the current set (its header at the top of the view), else at the top
        var cur = sets.FirstOrDefault(x => x.current);
        var ch = cur != null ? content.Find("Set_" + cur.series) as RectTransform : null;
        if (ch != null)
        {
            LayoutRebuilder.ForceRebuildLayoutImmediate(content);
            var vp = content.parent as RectTransform;
            float max = Mathf.Max(0f, content.rect.height - (vp != null ? vp.rect.height : 0f));
            content.anchoredPosition = new Vector2(content.anchoredPosition.x, Mathf.Clamp(-ch.anchoredPosition.y - ch.rect.height * (1f - ch.pivot.y), 0f, max));
            Debug.Log("[UI] outfit set picker opened at the current set " + cur.series + " (scroll " + content.anchoredPosition.y.ToString("F0") + " of " + max.ToString("F0") + ")");
        }
        p.Open();
    }

    // TEST (-uitest dsetpick:<series>): a tap on that set's first picture in the open set picker
    public static void TestOutfitSetPick(string series)
    {
        var row = GameObject.Find("Tiles_" + series);
        var b = row != null && row.transform.childCount > 0 ? row.transform.GetChild(0).GetComponent<Button>() : null;
        if (b == null || setPick == null) { Debug.LogWarning("[UITEST] outfit set " + series + " not in an open set picker"); return; }
        b.onClick.Invoke();
    }

    // ---------------------------------------------------------------- SuitChangePopup
    // currentArc / allowArc / onOk's string: the slot's arcade outfit (Custom deck only, MvDeckUi.Slot.arc; null = SIFAS suit)
    // only: the suits offered instead of all of the member's (Saint Snow: her outfits of the song, MvDeckUi.OpenSuitPopup)
    // note: a one-line remark under the tiles (MvDeckUi.SuitNotes, a song's known SIFAS outfit fault; null = none)
    public static void OpenSuitChange(int member, int currentSuit, string currentArc, bool allowArc, int view, Action<int, int, string> onOk, List<int> only = null, string note = null)
    {
        if (Current != null) return;
        var suits = only ?? MvDeckUi.SuitsOf(member);
        UiTree ft;
        var p = Frame("SuitChangePopup", UiStrings.Dic(371) ?? "Change Outfit", new Vector2(952, 722), out ft); if (p == null) return;
        int selected = suits.Contains(currentSuit) ? currentSuit : suits.FirstOrDefault();
        // Remaster: arcade outfits installed for this member (ArcHd.OutfitsOf) follow the SIFAS tiles (Custom deck only). Picking
        // one keeps the deck's SIFAS suit and gives the slot that arcade outfit (saved with the deck); a SIFAS tile clears it.
        var arcs = MvSettings.OriginalUi || !allowArc ? new List<string>() : ArcHd.OutfitsOf(member);
        string arcSel = currentArc != null && arcs.Contains(currentArc) ? currentArc : null;
        bool isOn = view != 2;
        // b__7_0 0x24717C4: view = (rina == null || !unlocked) ? 1 : (toggle.IsOn ? 1 : 2)
        FooterButton(ft, p, "ButtonPositiveM", UiStrings.Dic(367) ?? "OK", () => { int s = selected, v = view == 0 ? 1 : (isOn ? 1 : 2); string a = arcSel; p.Close(() => { Closed(); if (s != 0) onOk(s, v, a); }); });
        var tree = Content(ft, "SuitChangePopup");
        if (tree != null) RinaToggle(tree, p, member, view, () => isOn, x => isOn = x);
        if (tree != null && !string.IsNullOrEmpty(note)) SuitNote(tree, view != 0, note);
        var content = tree != null ? ScrollView(tree, "TileView") : null;
        if (content == null) { p.Open(); return; }
        // ProductTileViewVertical: cell 128, spacing 36, padding left 36 / bottom 24 (prefab serialized values)
        var grid = content.gameObject.AddComponent<GridLayoutGroup>();
        grid.cellSize = new Vector2(128, 128); grid.spacing = new Vector2(36, 36); grid.padding = new RectOffset(36, 0, 0, 24);
        grid.startAxis = GridLayoutGroup.Axis.Horizontal; grid.childAlignment = TextAnchor.UpperLeft;
        var tiles = new List<KeyValuePair<int, GameObject>>();
        var arcTiles = new List<KeyValuePair<string, GameObject>>();
        Action refresh = () =>
        {
            foreach (var t in tiles) { var f = t.Value.transform.Find("SelectFrame"); if (f != null) f.gameObject.SetActive(arcSel == null && t.Key == selected); }
            foreach (var t in arcTiles) { var f = t.Value.transform.Find("SelectFrame"); if (f != null) f.gameObject.SetActive(t.Key == arcSel); }
        };
        // the cell's screen is read and parsed once for all tiles (A-19: it was parsed again for each of 70-90 tiles)
        var cellScreen = UiBuilder.LoadScreen("SuitChangePopupSuitTileViewCell");
        foreach (var sid in suits)
        {
            var cell = cellScreen != null ? UiBuilder.Build(cellScreen, content) : null; if (cell == null) continue;
            cell.root.name = "Suit" + sid; tiles.Add(new KeyValuePair<int, GameObject>(sid, cell.root));
            var ri = cell.Get<RawImage>("RawImage"); if (ri == null) { var r = cell.root.transform.Find("RawImage"); ri = r != null ? r.GetComponent<RawImage>() : null; }
            if (ri != null) { ri.texture = MvDeckUi.SuitThumb(sid); ri.enabled = ri.texture != null; }
            // ApplySuitBonusIcon 0x2471CB4: icon active = MemberSuitVO.HasSuitBonus; the ctor lambda b__0 0x283C140 is true for an
            // m_suit_bonus row with TimeDM.IsHolding(start_at, end_at) and an m_suit_bonus_suit (bonus, suit) row. Both
            // m_suit_bonus rows run 2021-10-23..2021-12-31 (1634968800..1640930400), long past, so it is always false.
            var bonus = cell.root.transform.Find("SuitBonusIcon"); if (bonus != null) bonus.gameObject.SetActive(false);
            int k = sid;
            Click(cell.root, () => { if (!UiSubmitLock.TryLock()) return; selected = k; arcSel = null; refresh(); });   // tile colleague coolTime 0.2
        }
        // Arcade tiles: the outfit's picture (ArcHd.OutfitIcon) with a pink strip naming the song it comes from; without a
        // picture, a tinted tile with "ARCADE" and the song
        var font = UiBuilder.GetFont(null); { var fr = p.GetComponentInChildren<Text>(true); if (fr != null && fr.font != null) font = fr.font; }
        foreach (var ser in arcs)
        {
            var cell = cellScreen != null ? UiBuilder.Build(cellScreen, content) : null; if (cell == null) continue;
            cell.root.name = "Arcade_" + ser; arcTiles.Add(new KeyValuePair<string, GameObject>(ser, cell.root));
            var icon = ArcHd.OutfitIcon(member, ser);
            var r = cell.root.transform.Find("RawImage"); var rri = r != null ? r.GetComponent<RawImage>() : null;
            if (icon != null && rri != null) { rri.texture = icon; rri.enabled = true; } else if (r != null) r.gameObject.SetActive(false);
            var bonus = cell.root.transform.Find("SuitBonusIcon"); if (bonus != null) bonus.gameObject.SetActive(false);
            var bg = new GameObject("ArcadeBg", typeof(RectTransform), typeof(Image)); bg.transform.SetParent(cell.root.transform, false);
            var brt = (RectTransform)bg.transform; brt.anchorMin = Vector2.zero; brt.anchorMax = icon != null ? new Vector2(1, 0.3f) : Vector2.one; brt.sizeDelta = Vector2.zero;
            if (icon != null) { if (r != null) bg.transform.SetSiblingIndex(r.GetSiblingIndex() + 1); } else bg.transform.SetAsFirstSibling();
            bg.GetComponent<Image>().color = icon != null ? new Color32(0xE4, 0x00, 0x7F, 0xD8) : new Color32(0xFF, 0xE3, 0xEE, 0xFF);
            bg.GetComponent<Image>().raycastTarget = false;
            var t = new GameObject("ArcadeLabel", typeof(RectTransform)).AddComponent<Text>(); t.transform.SetParent(bg.transform, false);
            var trt = (RectTransform)t.transform; trt.anchorMin = Vector2.zero; trt.anchorMax = Vector2.one; trt.sizeDelta = new Vector2(-8, -4);
            t.font = font; t.fontSize = 18; t.alignment = TextAnchor.MiddleCenter; t.horizontalOverflow = HorizontalWrapMode.Wrap; t.verticalOverflow = VerticalWrapMode.Truncate;
            t.resizeTextForBestFit = true; t.resizeTextMinSize = 10; t.resizeTextMaxSize = 18; t.raycastTarget = false;
            t.color = icon != null ? Color.white : (Color)new Color32(0xE4, 0x00, 0x7F, 0xFF);
            t.text = icon != null ? ArcHd.OutfitTitle(ser) : "ARCADE\n" + ArcHd.OutfitTitle(ser);
            if (cell.root.GetComponent<Graphic>() == null) bg.GetComponent<Image>().raycastTarget = true;
            string k = ser;
            Click(cell.root, () => { if (!UiSubmitLock.TryLock()) return; arcSel = k; refresh(); });
        }
        refresh();
        p.Open();
    }

    // The suit picker's note in the Rina toggle's description style (Toggle/DescriptionText: FOT-SkipStd-B 18, 60,60,75, left,
    // 868x60). Without the toggle it takes that text's place under the tiles (empty for every member but 209); with the
    // toggle the tile view gives up a 48 strip at its bottom for it.
    static void SuitNote(UiTree tree, bool toggleShown, string note)
    {
        var desc = tree.Find("Toggle/DescriptionText"); var dt = desc != null ? desc.GetComponent<Text>() : null;
        var tv = tree.Find("TileView"); if (dt == null || tv == null) return;
        var root = (RectTransform)tree.root.transform; var tvr = (RectTransform)tv.transform; var drt = (RectTransform)desc.transform;
        var t = new GameObject("SuitNote", typeof(RectTransform)).AddComponent<Text>(); t.transform.SetParent(root, false);
        var rt = (RectTransform)t.transform; rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
        if (!toggleShown) { rt.sizeDelta = drt.sizeDelta; rt.anchoredPosition = root.InverseTransformPoint(drt.position); }
        else
        {
            const float strip = 48;
            tvr.sizeDelta -= new Vector2(0, strip); tvr.anchoredPosition += new Vector2(0, strip / 2);
            rt.sizeDelta = new Vector2(drt.sizeDelta.x, strip); rt.anchoredPosition = new Vector2(tvr.anchoredPosition.x, tvr.anchoredPosition.y - tvr.sizeDelta.y / 2 - strip / 2);
        }
        t.font = dt.font; t.fontSize = dt.fontSize; t.color = dt.color; t.alignment = TextAnchor.MiddleLeft; t.raycastTarget = false;
        t.horizontalOverflow = HorizontalWrapMode.Wrap; t.verticalOverflow = VerticalWrapMode.Truncate;
        t.resizeTextForBestFit = true; t.resizeTextMinSize = 12; t.resizeTextMaxSize = dt.fontSize;
        t.text = note;
        Debug.Log("[UI] suit picker note (" + (toggleShown ? "under the tiles, Rina toggle shown" : "in the description's place") + "): " + note);
    }
}

// Rina-chan Board toggle of SuitChangePopup (OnApply 0x24713AC; GetRinaBoardToggleVO 0x274EA04): shown only for a member
// with an m_member_view_status_unlock_condition row (209). Offline the board counts as unlocked (story 1020912 owned), so the
// description is the unlock text, the toggle is clickable and isOn = (view == 1). ProductToggleSwitchTransition: knob
// positionOn (44,0) / positionOff (-44,0), duration 0.1, linear: Awake 0x2380FAC creates a TweenVector3 without setting a
// motion type, and the TweenBase ctor 0x420AA4C sets only easingType 2, so MotionType stays 0 (Linear); StartTransition
// 0x2380D20 tweens from the current localPosition. ToggleTriggerGameObject On/OffBackGround.
static class RinaBoard
{
    public const int Member = 209;
    // under -uitest its own key (UiSongFilter.KeyPrefix "UiTest_"), so a test never reads or writes the user's board view (audit 12-05)
    static string Key { get { return UiSongFilter.KeyPrefix + "MvMemberViewStatus_" + Member; } }
    public static int View { get { return PlayerPrefs.GetInt(Key, 1); } set { PlayerPrefs.SetInt(Key, value); PlayerPrefs.Save(); } }
}

