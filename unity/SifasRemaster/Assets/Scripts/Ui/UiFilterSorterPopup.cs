// FilterSorterPopup (UI/Prefabs/Scenes/FilterSorter/FilterSorterPopup) in the BasicPopupFrame, scenes filter 2 / sorter 2.
// Spec: library/ui_probe/song_filter.md 2 (behaviour) + library/ui_probe/filter_popup_visuals.md (layout and looks).
//  OnApply 0x26992D0: both scenes -> tab header visible, frame title hidden; Positive / Optional (Reset) / Negative
//  tab tap <Setup>b__10_0: currentMode = index != 0 (toggles [Sorter, Filter]); content of the other mode inactive
//  OnPositive 0x2699680: SaveFilterQuery, SaveSorterQuery, SaveShowFilterFirst(mode == Filter), close, PositiveClosed
//  OnOptional 0x26999D8: ResetSorter + every ResetCategory, no save, no close; Negative: close only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;

public class UiFilterSorterPopup : MonoBehaviour
{
    UiPopup popup; UiTree frame, tree; UiSongFilter work; bool filterMode; Action onPositive, onNegative;
    readonly List<Action> refresh = new List<Action>();

    public static UiFilterSorterPopup Open(UiSongFilter saved, Action onPositiveClosed, Action onNegativeClosed)
    {
        UiTree ft;
        var p = UiPopup.Create("FilterSorterPopup", 5, true, out ft); if (p == null) return null;
        var me = p.gameObject.AddComponent<UiFilterSorterPopup>();
        me.popup = p; me.frame = ft; me.work = saved.Clone(); me.onPositive = onPositiveClosed; me.onNegative = onNegativeClosed;
        me.Build();
        p.Open();
        return me;
    }

    void Build()
    {
        var content = frame.Find("Window/Background/Content");
        var screen = UiBuilder.LoadScreen("FilterSorterPopup");
        if (content == null || screen == null) { Debug.LogError("[UI] FilterSorterPopup: frame or export missing"); return; }
        FrameSetup();
        tree = UiBuilder.Build(screen, content.transform);
        var rt = (RectTransform)tree.root.transform; rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f); rt.anchoredPosition = Vector2.zero;

        ScrollView("Content/Filter/FilterScrollView");
        ScrollView("Content/Sorter/SorterScrollView");
        BuildFilter();
        BuildSorter();

        // tabs: ProductToggleGroup toggles = [Sorter, Filter]; ToggleTriggerGameObject ImageOn / ImageOff
        tree.OnClick("Header/Toggle/ToggleGroup/Sorter", () => SetMode(false));
        tree.OnClick("Header/Toggle/ToggleGroup/Filter", () => SetMode(true));
        SetMode(work.ShowFilterFirst);   // Order.mode = GetShowFilterFirst (absent -> Sort)
        Refresh();
    }

    void FrameSetup()
    {
        var hdr = frame.Find("Window/Background/Header"); if (hdr != null) hdr.SetActive(false);   // both scenes: title hidden
        var opt = frame.Find("ButtonOptionalM"); if (opt != null) opt.SetActive(true);
        Button("ButtonPositiveM", PopupText.Positive, OnPositive);
        Button("ButtonOptionalM", PopupText.Optional, OnOptional);
        Button("ButtonNegativeM", PopupText.Negative, OnNegative);
        PopupText.ApplySize(frame);
    }

    void Button(string node, string text, Action a)
    {
        var g = frame.Find(node); if (g == null) return;
        foreach (var t in g.GetComponentsInChildren<Text>(true)) t.text = text;
        frame.OnClick(node, () => { if (!popup.IsTransitioning && UiSubmitLock.TryLock()) a(); });   // BasicPopupFrame colleague {group 0, 0.2}
    }

    void SetMode(bool filter)
    {
        filterMode = filter;
        Active("Content/Filter", filter); Active("Content/Sorter", !filter);
        Toggle("Header/Toggle/ToggleGroup/Filter", filter); Toggle("Header/Toggle/ToggleGroup/Sorter", !filter);
    }

    void Active(string p, bool on) { var g = tree.Find(p); if (g != null) g.SetActive(on); }
    void Toggle(string p, bool on) { Active(p + "/ImageOn", on); Active(p + "/ImageOff", !on); }

    // ProductScrollRect = uGUI ScrollRect with the serialized values (vertical, Elastic 0.1, inertia, decel 0.135,
    // AutoHideAndExpandViewport); its Scrollbar BottomToTop with handle SlidingArea/Handle
    void ScrollView(string path)
    {
        var sv = tree.Find(path); if (sv == null) return;
        var sr = sv.GetComponent<ScrollRect>() ?? sv.AddComponent<ScrollRect>();
        sr.horizontal = false; sr.vertical = true; sr.movementType = ScrollRect.MovementType.Elastic; sr.elasticity = 0.1f;
        sr.inertia = true; sr.decelerationRate = 0.135f; sr.scrollSensitivity = 1f;
        sr.viewport = (RectTransform)tree.Find(path + "/Viewport").transform;
        sr.content = (RectTransform)tree.Find(path + "/Viewport/Content").transform;
        if (sv.GetComponent<Graphic>() == null) { var hit = sv.AddComponent<Image>(); hit.color = Color.clear; }
        var bar = tree.Find(path + "/ScrollbarVertical");
        if (bar != null)
        {
            var sb = bar.GetComponent<Scrollbar>() ?? bar.AddComponent<Scrollbar>();
            sb.direction = Scrollbar.Direction.BottomToTop; sb.transition = Selectable.Transition.None;
            var h = tree.Find(path + "/ScrollbarVertical/SlidingArea/Handle"); if (h != null) { sb.handleRect = (RectTransform)h.transform; sb.targetGraphic = h.GetComponent<Graphic>(); }
            sr.verticalScrollbar = sb; sr.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHideAndExpandViewport; sr.verticalScrollbarSpacing = 0;
        }
    }

    // ---------------------------------------------------------------- filter tab
    void BuildFilter()
    {
        var parent = tree.Find("Content/Filter/FilterScrollView/Viewport/Content"); if (parent == null) return;
        foreach (var c in work.categories)
        {
            var cat = UiBuilder.Build("FilterCategory", parent.transform);
            var title = cat.Find("Title/SharedCategoryBand/CategoryNameTextView"); if (title != null) { var t = title.GetComponent<Text>(); if (t != null) t.text = c.title; }
            var grid = cat.Get<GridLayoutGroup>("Grid");
            FilterVisuals.SetupGrid(c, grid);
            int running = 0;
            foreach (var x in c.conds)
            {
                running = FilterVisuals.Spacers(grid.transform, running, x.displayIndex);
                var cell = FilterVisuals.BuildCondition(c, x, grid.transform);
                var cc = c; var xx = x;
                var b = cell.tree.root.GetComponent<Button>() ?? UiBuilder.NoTint(cell.tree.root.AddComponent<Button>());
                if (b.targetGraphic == null) b.targetGraphic = cell.tree.root.GetComponentInChildren<Graphic>();
                b.onClick.AddListener(() => { UiSongFilter.Click(cc, xx); Refresh(); });
                refresh.Add(() => FilterVisuals.ApplySelect(c, x, cell));
            }
        }
    }

    // ---------------------------------------------------------------- sorter tab
    void BuildSorter()
    {
        var parent = tree.Find("Content/Sorter/SorterScrollView/Viewport/Content"); if (parent == null) return;
        var cat = UiBuilder.Build("SorterCategory", parent.transform);
        var grid = cat.Get<GridLayoutGroup>("Grid");
        FilterVisuals.SetupSorterGrid(work, grid);
        int running = 0;
        foreach (var x in work.sortConds)
        {
            running = FilterVisuals.Spacers(grid.transform, running, x.displayIndex);
            var cell = UiBuilder.Build("SorterRadioButtonCondition", grid.transform);
            FilterVisuals.SetupSorterCondition(x, cell);
            var xx = x;
            var b = cell.root.GetComponent<Button>() ?? UiBuilder.NoTint(cell.root.AddComponent<Button>());
            if (b.targetGraphic == null) b.targetGraphic = cell.root.GetComponentInChildren<Graphic>();
            b.onClick.AddListener(() => { work.ClickSort(xx); Refresh(); });
            refresh.Add(() => FilterVisuals.ApplySorterSelect(x, cell));
        }
        // SortButtonGroup: toggles [Asc, Desc]; OnApply 0x269B6E0 index = Order != Asc; b__10_0 writes CurrentOrder
        tree.OnClick("Content/Sorter/SortButtonGroup/AscButton", () => { work.sortOrder = UiSongFilter.Asc; Refresh(); });
        tree.OnClick("Content/Sorter/SortButtonGroup/DescButton", () => { work.sortOrder = UiSongFilter.Desc; Refresh(); });
        refresh.Add(() =>
        {
            Toggle("Content/Sorter/SortButtonGroup/AscButton", work.sortOrder == UiSongFilter.Asc);
            Toggle("Content/Sorter/SortButtonGroup/DescButton", work.sortOrder != UiSongFilter.Asc);
        });
    }

    void Refresh() { foreach (var r in refresh) r(); }

    // ---------------------------------------------------------------- buttons
    void OnPositive()
    {
        work.Save();
        work.SaveShowFilterFirst(filterMode);
        popup.Close(() => { if (onPositive != null) onPositive(); });
    }
    void OnOptional() { work.Reset(); Refresh(); }
    void OnNegative() { popup.Close(() => { if (onNegative != null) onNegative(); }); }

    void Update() { if (Input.GetKeyDown(KeyCode.Escape) && !popup.IsTransitioning) OnNegative(); }

    // TEST hooks (UiTest steps ftab, fcond, fsort, forder, fok, freset, fcancel)
    public void TestTab(bool filter) { SetMode(filter); }
    public void TestCond(int category, int condition)
    {
        var c = work.categories.FirstOrDefault(x => x.category == category); var x2 = c != null ? c.conds.FirstOrDefault(x => x.condition == condition) : null;
        if (x2 != null) { UiSongFilter.Click(c, x2); Refresh(); }
    }
    public void TestSort(int condition) { var x = work.sortConds.FirstOrDefault(s => s.condition == condition); if (x != null) { work.ClickSort(x); Refresh(); } }
    public void TestOrder(int order) { work.sortOrder = order; Refresh(); }
    public void TestOk() { OnPositive(); }
    public void TestReset() { OnOptional(); }
    public void TestCancel() { OnNegative(); }
    public void TestScroll(float v) { var sr = tree.Find("Content/Filter/FilterScrollView"); var r = sr != null ? sr.GetComponent<ScrollRect>() : null; if (r != null) r.verticalNormalizedPosition = v; }
}
