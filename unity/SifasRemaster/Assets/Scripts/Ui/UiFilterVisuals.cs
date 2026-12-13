// Looks and layout of the FilterSorterPopup cells (library/ui_probe/filter_popup_visuals.md).
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.UI;

// BasicPopupFrame for this popup (visuals 1): size M, 3 buttons, PopupDM texts
static class PopupText
{
    public static string Positive { get { return UiStrings.Dic(369) ?? "Confirm"; } }   // GetDecisionButtonText 0x2333360 (k.common_l_p506)
    public static string Optional { get { return UiStrings.Dic(368) ?? "Reset"; } }     // GetResetButtonText 0x23332E4 (k.common_l_p505)
    public static string Negative { get { return UiStrings.Dic(370) ?? "Cancel"; } }    // GetCancelButtonText 0x23333DC (k.common_l_p507)

    // ApplyPopupSize 0x2BA51C0 (PopupDefine M = 952x722), ApplyButtonSize 0x2BA5268 (Button3SizeM 232x72),
    // ApplyButtonSpacing 0x2BA5754 (Button3SpacingM 8)
    public static void ApplySize(UiTree frame)
    {
        var bg = frame.Find("Window/Background"); if (bg != null) ((RectTransform)bg.transform).sizeDelta = new Vector2(952, 722);
        foreach (var n in new[] { "ButtonNegativeM", "ButtonOptionalM", "ButtonPositiveM" })
        { var g = frame.Find(n); if (g != null) ((RectTransform)g.transform).sizeDelta = new Vector2(232, 72); }
        var grp = frame.Find("Footer/ButtonGroup"); var hl = grp != null ? grp.GetComponent<HorizontalLayoutGroup>() : null;
        if (hl != null) hl.spacing = 8;
    }
}

static class FilterVisuals
{
    // FilterCategoryController.cctor 0x2697648 ButtonSizeDict: style -> (cell w, cell h, spacing.y, padTop, padBottom)
    static readonly Dictionary<int, float[]> Size = new Dictionary<int, float[]> {
        { 1, new[] { 80f, 80f, 20f, 20f, 20f } }, { 2, new[] { 80f, 80f, 20f, 20f, 20f } }, { 3, new[] { 176f, 64f, 24f, 24f, 24f } },
        { 11, new[] { 154f, 56f, 15f, 24f, 24f } }, { 4, new[] { 184f, 56f, 4f, 16f, 16f } }, { 5, new[] { 272f, 60f, 4f, 16f, 16f } },
        { 12, new[] { 272f, 60f, 4f, 16f, 16f } }, { 6, new[] { 184f, 48f, 24f, 24f, 24f } }, { 7, new[] { 256f, 48f, 32f, 24f, 24f } },
        { 8, new[] { 830f, 48f, 32f, 24f, 24f } }, { 9, new[] { 408f, 48f, 32f, 24f, 24f } } };
    static readonly Dictionary<int, int> ImageIndex = new Dictionary<int, int> { { 1, 0 }, { 2, 1 }, { 3, 2 }, { 11, 2 } };   // ImageButtonCondition.cctor 0x2B38844
    static readonly Color White = Color.white, Select = new Color32(0xFF, 0xF6, 0xE3, 0xFF);                                 // UIColor 0 / 22
    const float Grayout = 0.6f, GrayoutLight = 0.85098f;   // GetMultiplitiveColor 0x2484A24: 1 - a(1 - rgb); 24 a=0x66, 23 a=0x26

    // ImageButtonCondition.GetTextColor 0x2B386BC: styles 1 and 2 WhiteThemeColor (text #FFFFFF, outline clear), the rest
    // DefaultThemeColor (text #3C3C4B, outline #FFFFFF) (cctor 0x2B38844)
    static readonly Color ThemeText = new Color32(0x3C, 0x3C, 0x4B, 0xFF);

    // registered = GraphicComponentInfo DefaultColor per graphic (RegisterColor 0x29E7B98); multiplied = the GrayoutGroup
    // GraphicGroup is not in its initial state (colorStatus None, currentColor white), see Reset below
    public class Cell { public UiTree tree; public int type; public Dictionary<Graphic, Color> registered = new Dictionary<Graphic, Color>(); public bool multiplied; }

    // OnApply 0x269671C: FixedColumnCount = column_constraint, cell/spacing/padding by style, then
    // GridLayoutGroupExpand.ApplyAlignment 0x242E2A8 (Justify): spacing.x = floor((width - padL - padR - n*cell) / (n-1))
    public static void SetupGrid(UiSongFilter.Category c, GridLayoutGroup g) { Grid(g, c.buttonStyle, c.columns, true); }
    // SorterCategoryController.OnApply 0x269A4DC: style 8, spacing (0, 32), prefab padding kept
    public static void SetupSorterGrid(UiSongFilter f, GridLayoutGroup g) { Grid(g, 8, f.sorterColumns, false); }

    static void Grid(GridLayoutGroup g, int style, int cols, bool pad)
    {
        if (g == null) return;
        float[] s; if (!Size.TryGetValue(style, out s)) return;
        g.constraint = GridLayoutGroup.Constraint.FixedColumnCount; g.constraintCount = Mathf.Max(1, cols);
        g.cellSize = new Vector2(s[0], s[1]); g.spacing = new Vector2(0, s[2]);
        if (pad) { g.padding.top = (int)s[3]; g.padding.bottom = (int)s[4]; }
        int n = g.constraintCount;
        if (n >= 2)
        {
            float avail = ((RectTransform)g.transform).rect.width - g.padding.left - g.padding.right;
            g.spacing = new Vector2(Mathf.Floor((avail - s[0] * n) / (n - 1)), g.spacing.y);
        }
    }

    // OnApply step 4: an empty GameObject per DisplayIndex gap; returns the running index after the next cell
    public static int Spacers(Transform grid, int running, int displayIndex)
    {
        while (running < displayIndex) { var sp = new GameObject("Spacer", typeof(RectTransform)); sp.transform.SetParent(grid, false); running++; }
        return running + 1;
    }

    // GetCellTemplatePath 0x26965B4: 1 Image, 2 Toggle, 3 Radio
    public static Cell BuildCondition(UiSongFilter.Category c, UiSongFilter.Cond x, Transform grid)
    {
        string prefab = c.buttonType == 1 ? "FilterImageButtonCondition" : c.buttonType == 2 ? "FilterToggleButtonCondition" : "FilterRadioButtonCondition";
        var t = UiBuilder.Build(prefab, grid);
        var cell = new Cell { tree = t, type = c.buttonType };
        if (c.buttonType == 1)
        {
            // FilterImageButtonCondition.OnApply 0x2698AE0: vo text colours, GraphicInfo.RegisterColor, then base OnApply 0x2B37ED8
            var text = t.Get<Text>("GrayoutGroup/Text");
            if (text != null) { text.color = x.textColor ?? Color.clear; text.text = x.text ?? ""; }
            var ol = text != null ? text.GetComponent<UiProductOutline>() : null;
            if (ol != null) ol.effectColor = x.outlineColor ?? Color.clear;   // SetOutlinColor 0x22C4510: colour only, stays disabled
            var img = t.Get<RawImage>("GrayoutGroup/Image");
            Texture tex = !string.IsNullOrEmpty(x.image) ? UiBuilder.LoadTexture(Path.Combine(MvApp.UiDataDir, x.image)) : null;
            if (img != null) { img.texture = tex; img.gameObject.SetActive(tex != null); }
            int idx; if (!ImageIndex.TryGetValue(c.buttonStyle, out idx)) idx = 0;
            Switch(t, "GrayoutGroup/BaseImageGroup", idx); Switch(t, "SelectImageGroup", idx);
            // grayGroup.GraphicInfo.RegisterColor 0x29E7B98: DefaultColor = the current colour of every Graphic under GrayoutGroup
            // (GraphicGroup.Awake 0x32703E0 -> FindGraphicComponents: GetComponentsInChildren, inactive included), so the
            // snapshot holds the condition's text colour. Then base OnApply 0x2B37ED8 sets the theme colour (GetTextColor).
            var grp = t.Find("GrayoutGroup");
            if (grp != null) foreach (var gr in grp.GetComponentsInChildren<Graphic>(true)) cell.registered[gr] = gr.color;
            bool white = c.buttonStyle == 1 || c.buttonStyle == 2;
            if (text != null) text.color = white ? White : ThemeText;
            if (ol != null) ol.effectColor = white ? Color.clear : White;
        }
        else if (c.buttonType == 2)
        {
            foreach (var p in new[] { "ImageOn/Text", "ImageOff/Text" }) { var tx = t.Get<Text>(p); if (tx != null) tx.text = x.text ?? ""; }   // 0x2B39300
        }
        else { var tx = t.Get<Text>("Text"); if (tx != null) tx.text = x.text ?? ""; }
        return cell;
    }

    static void Switch(UiTree t, string path, int idx)
    {
        var g = t.Find(path); if (g == null) return;
        int i = 0; foreach (Transform ch in g.transform) ch.gameObject.SetActive(i++ == idx);
    }

    static Image ActiveBase(UiTree t)
    {
        var g = t.Find("GrayoutGroup/BaseImageGroup"); if (g == null) return null;
        foreach (Transform ch in g.transform) if (ch.gameObject.activeSelf) return ch.GetComponent<Image>();
        return null;
    }

    public static void ApplySelect(UiSongFilter.Category c, UiSongFilter.Cond x, Cell cell)
    {
        bool sel = x.selected; var t = cell.tree;
        if (cell.type == 1)
        {
            // base ApplySelectStatus 0x2B38504, then FilterImageButtonCondition 0x2698D68 for category 12
            var si = t.Find("SelectImageGroup"); if (si != null) si.SetActive(sel);
            Pass(cell, t, sel, White, Grayout);
            if (c.category == 12) Pass(cell, t, sel, Select, GrayoutLight);
        }
        else if (cell.type == 2) Toggle(t, "ImageOn", "ImageOff", sel);                                // 0x2B395DC
        else Radio(t, sel);
    }

    // grayGroup.ResetColor(); selected: the active base image colour; else grayGroup.SetColorMultiply(GetMultiplitiveColor).
    static void Pass(Cell cell, UiTree t, bool sel, Color selColor, float m)
    {
        Reset(cell);
        if (sel) { var b = ActiveBase(t); if (b != null) b.color = selColor; return; }
        // GraphicGroup.SetColorMultiply 0x326EF1C -> GraphicComponentInfo.SetColorMultiply: DefaultColor.rgb * m, alpha kept
        foreach (var kv in cell.registered) if (kv.Key != null) { var k = kv.Value; kv.Key.color = new Color(k.r * m, k.g * m, k.b * m, k.a); }
        cell.multiplied = true;
    }

    // GraphicGroup.ResetColor 0x326E898 returns at once while IsDifference(None, white, currentAlpha) 0x326FECC is false, i.e.
    // while the group is still in its ctor state (0x3270680: currentColor white, colorStatus None); otherwise it goes back to
    // that state and GraphicComponentInfo.ResetColor 0x29E7CD8 sets every valid graphic to its DefaultColor. So a cell that is
    // selected when the popup opens keeps the theme text colour; after it has been unselected (multiplied) and selected again,
    // the text shows the condition's own colour (e.g. Solo/Other/All of category 12: #3C3C4B, then #494949).
    static void Reset(Cell cell)
    {
        if (!cell.multiplied) return;
        foreach (var kv in cell.registered) if (kv.Key != null) kv.Key.color = kv.Value;
        cell.multiplied = false;
    }

    // RadioButtonCondition.ApplySelectStatus 0x2B38F5C
    static void Radio(UiTree t, bool sel)
    {
        Toggle(t, "Toggle/ImageOn", "Toggle/ImageOff", sel);
        var bg = t.Get<Image>("Background"); if (bg != null) bg.color = sel ? Select : White;
    }

    static void Toggle(UiTree t, string on, string off, bool sel)
    {
        var a = t.Find(on); if (a != null) a.SetActive(sel);
        var b = t.Find(off); if (b != null) b.SetActive(!sel);
    }

    public static void SetupSorterCondition(UiSongFilter.SortCond x, UiTree cell) { var tx = cell.Get<Text>("Text"); if (tx != null) tx.text = x.text ?? ""; }
    public static void ApplySorterSelect(UiSongFilter.SortCond x, UiTree cell) { Radio(cell, x.selected); }
}
