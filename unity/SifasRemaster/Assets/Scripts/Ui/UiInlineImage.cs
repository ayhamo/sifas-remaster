// Jigbox TextView inline image: a leading <img src=".." width=".." height=".." offsetY=".."/> in a label
// (library/ui_probe/select_buttons.md 1-2: the Video button's film icon and the Tips tab's info icon are such inline images,
// not separate nodes). uGUI Text cannot draw images, so the image is a RawImage child placed before the text and the
// text is shifted to make room. The texture comes from m_inline_image (scripts/inlineimg.py -> ui/data/inline.json).
// Size: traced, see Size() ("px" = canvas units; a plain number = a multiple of round(0.9 * advance of 'M'), the only such
// label in the data is the Video button: width="1.6" height="1").
// Vertical placement (traced): the image's bottom edge sits on the line baseline, moved by offsetY px (negative = down).
//  TextView.PlacementInlineImage 0x2F25430: InlineImageLayout.Add 0x2FC6BC0 (x = OffsetX + GlyphPlacement.X,
//    y = HorizontalLayoutedImage.OffsetY 0x2FC5608 (= TextLineOffsetY) - GlyphPlacement.Y - TextView.offsetY - visibleStartLineOffsetY,
//    w, h); that is the same baseline origin as the text glyphs (HorizontalLayoutedGlyph.GetVertices 0x2FC5458 adds
//    TextLineOffsetY - Y + (-offsetY - visibleStartLineOffsetY) to the baseline-relative CharacterInfo vertices, TextView.FillVertices 0x2F2588C).
//  InlineImageLayout.Place 0x2FC70B4 -> LoadInlineImageLayout 0x2FC72A8 -> b__0 0x2FC7544: localPosition = (x, y),
//    sizeDelta = (w, h); the pooled object (InlineImageGameObjectPool.CreateObject 0x2C4A96C, parent = the TextView,
//    InlineImageLayout ctor 0x2FC69E8) has anchors (0,1), pivot (0,0), scale 1: so (x, y) is the image's bottom-left corner.
//  GlyphPlacement.Y of an image = MainRenderingImageElement.OffsetY (TextLineBuilder.get_Result 0x312A324) = option offsetY
//    (CreateTemporaryMainRenderingElement 0x2FCA2E8 @0x2FCAC9C) = MainGlyphPlacementSpec.OffsetY = -offsetY
//    (TextSourceCompiler.CompileSingleTextRun 0x312C2B8 @0x312C92C-0x312CA10: neg of InlineImage.OffsetYWithPixel).
//    So bottom = baseline + offsetY. OffsetYWithPixel = MarkupParser.TryGetOffsetYPixelAttribute 0x2FCFFD0 ->
//    TryGetIntAttributeByPixelSuffix 0x2FCF538: trimmed value ending in the pixel suffix, the rest Int32.Parse'd, else none (0).
//  The port draws the text with uGUI, so the baseline is the uGUI baseline of the first glyph after the image (its drawn
//  quad minus its CharacterInfo.minY), see GlyphBaselineY.
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.UI;

public class UiInlineImage : MonoBehaviour
{
    static Dictionary<string, object> map;
    static readonly Regex Img = new Regex(@"<img\s+([^>]*?)/?>", RegexOptions.IgnoreCase);
    static readonly Regex Attr = new Regex(@"(\w+)\s*=\s*""([^""]*)""");

    string src, w, h, oy; Text text; RawImage image; Vector2 basePos; bool laid;

    // Called by the builder with the raw (unstripped) label text; adds the component when it starts with an <img>.
    public static void Attach(Text t, string raw)
    {
        if (t == null || string.IsNullOrEmpty(raw)) return;
        var m = Img.Match(raw); if (!m.Success || raw.Substring(0, m.Index).Trim().Length > 0) return;   // only a leading image
        var c = t.GetComponent<UiInlineImage>() ?? t.gameObject.AddComponent<UiInlineImage>();
        c.text = t; c.src = c.w = c.h = c.oy = null;
        foreach (Match a in Attr.Matches(m.Groups[1].Value))
        {
            var v = a.Groups[2].Value;
            switch (a.Groups[1].Value.ToLowerInvariant()) { case "src": c.src = v; break; case "width": c.w = v; break; case "height": c.h = v; break; case "offsety": c.oy = v; break; }   // dic uses offsetY and offsety
        }
        // the text after the image starts with a space (dic 54: '<img .../> Hide UI'): Jigbox lays the space out between image
        // and text; the labels here are trimmed, so the gap is added back in Layout
        var rest = raw.Substring(m.Index + m.Length);
        c.space = rest.Length > 0 && char.IsWhiteSpace(rest[0]);
        c.laid = false;
    }
    bool space;

    // the drawn advance of one space at the label's used font size (best fit included), in local units
    float SpaceWidth()
    {
        if (!space || text.font == null) return 0f;
        var g = text.cachedTextGenerator; int fs = g != null && g.fontSizeUsedForBestFit > 0 ? g.fontSizeUsedForBestFit : text.fontSize;
        CharacterInfo ci; text.font.RequestCharactersInTexture(" ", fs, text.fontStyle);
        return text.font.GetCharacterInfo(' ', out ci, fs, text.fontStyle) ? ci.advance / text.pixelsPerUnit : 0f;
    }

    static Texture Load(string s)
    {
        if (map == null)
        {
            var f = Path.Combine(MvApp.UiDataDir, "inline.json");
            map = MiniJson.ParseFile(f) as Dictionary<string, object> ?? new Dictionary<string, object>();
        }
        object rel; return s != null && map.TryGetValue(s, out rel) ? UiBuilder.LoadTexture(Path.Combine(MvApp.UiDataDir, (string)rel)) : null;
    }

    // MarkupParser.CreateWidthAttribute 0x2FD02C4 (height alike): "Npx" -> InlineImageSize(int) 0x2FC8B54, a plain number ->
    // InlineImageSize(float magnification) 0x2FC8BD0, missing -> CreateByDefaultMagnificationValue 0x2FC8C50 (1.0).
    // CalculatePixel 0x2FC8CAC: the pixel value, else Mathf.RoundToInt(mag * basicImageSize).
    float Size(string v)
    {
        float f; var inv = System.Globalization.CultureInfo.InvariantCulture; var fl = System.Globalization.NumberStyles.Float;
        v = v == null ? "" : v.Trim();
        if (v.EndsWith("px")) { int px; return int.TryParse(v.Substring(0, v.Length - 2), System.Globalization.NumberStyles.Integer, inv, out px) ? px : 0; }
        if (!float.TryParse(v, fl, inv, out f)) f = 1f;
        return Mathf.RoundToInt(f * BasicImageSize());
    }

    // LineRenderingElementsAssembly.CreateTemporaryMainRenderingElement 0x2FCA2E8 @0x2FCAAD8-0x2FCAB98: basicImageSize =
    // Math.Round(0.9f * Glyph.Width) of the size-base glyph 'M' in the run's font/size/style (TextSourceCompiler.
    // CompileSingleTextRun 0x312C2B8 @0x312CA5C); Glyph.Width (ctor 0x2FC04A4 @0x2FC0710) = CharacterInfo.advance 0x5244E78.
    float BasicImageSize()
    {
        var font = text.font; if (font == null) return text.fontSize;
        CharacterInfo ci; font.RequestCharactersInTexture("M", text.fontSize, text.fontStyle);
        if (!font.GetCharacterInfo('M', out ci, text.fontSize, text.fontStyle)) return text.fontSize;
        return (float)System.Math.Round(0.9f * ci.advance);
    }

    string lastText; float lastWidth, lastFont, lastGlyphX = float.NaN;
    void LateUpdate()
    {
        if (text == null) return;
        // re-lay when the label, its size or the shrink-adjusted font size changed after the first layout
        // (the text generator refreshes only at canvas rebuild, so a shrink lands a frame later: follow the drawn first glyph too)
        float w = text.preferredWidth, gx; if (!GlyphLeftX(out gx)) gx = float.NaN;
        if (laid && text.text == lastText && Mathf.Approximately(w, lastWidth) && Mathf.Approximately(text.fontSize, lastFont) && (Mathf.Approximately(gx, lastGlyphX) || float.IsNaN(gx))) return;
        lastText = text.text; lastWidth = w; lastFont = text.fontSize; lastGlyphX = gx;
        Layout();
    }

    void Layout()
    {
        laid = true;
        var tex = Load(src);
        if (image == null)
        {
            var go = new GameObject("InlineImage", typeof(RectTransform)); go.transform.SetParent(transform, false);
            image = go.AddComponent<RawImage>(); image.raycastTarget = false;
            var trt = (RectTransform)text.transform; basePos = trt.anchoredPosition;
        }
        image.texture = tex; image.gameObject.SetActive(tex != null);
        if (tex == null) return;
        float iw = Size(w), ih = Size(h), gap = SpaceWidth();
        float tw = text.preferredWidth, lh = text.preferredHeight;
        var rt = (RectTransform)text.transform; var r = rt.rect;
        var a = text.alignment; int col = (int)a % 3, row = (int)a / 3;   // TextAnchor: Upper/Middle/Lower x Left/Center/Right
        float shift = col == 0 ? iw + gap : col == 1 ? (iw + gap) / 2 : 0;
        rt.anchoredPosition = basePos + new Vector2(shift, 0);
        float left = col == 0 ? r.xMin : col == 1 ? r.center.x - tw / 2 : r.xMax - tw;   // text block's left edge (local)
        float cy = row == 0 ? r.yMax - lh / 2 : row == 1 ? r.center.y : r.yMin + lh / 2;
        var irt = (RectTransform)image.transform;
        irt.anchorMin = irt.anchorMax = rt.pivot; irt.pivot = new Vector2(0.5f, 0.5f);
        irt.sizeDelta = new Vector2(iw, ih);
        // anchored at the pivot: convert the local point (rect space) to the anchor-relative position
        var pivotLocal = new Vector2(r.xMin + r.width * rt.pivot.x, r.yMin + r.height * rt.pivot.y);
        // vertical: bottom edge on the baseline + offsetY px (header comment); the RawImage keeps pivot 0.5, so add ih / 2
        float by; bool glyph = GlyphBaselineY(out by);
        if (!glyph) laid = false;   // generator not filled yet: lay out again next frame
        float gx; bool gl = GlyphLeftX(out gx);   // the first glyph's drawn left edge (pivot-relative), else the measured block edge
        irt.anchoredPosition = new Vector2((gl ? gx : left - pivotLocal.x) - gap - iw / 2, glyph ? by + OffsetYPx() + ih / 2 : cy - pivotLocal.y);
    }

    // MarkupParser.TryGetIntAttributeByPixelSuffix 0x2FCF538: Trim, must end in "px", the number part Int32.Parse'd; else 0
    int OffsetYPx()
    {
        var v = oy == null ? "" : oy.Trim(); int px;
        if (!v.EndsWith("px")) return 0;
        return int.TryParse(v.Substring(0, v.Length - 2).Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out px) ? px : 0;
    }

    // The first vertex of the quad of character i, the first non-blank one. Unity 2018 emits a quad for every character
    // (an empty one for a space), so it is 4 * i; Unity 2019.1 and newer emit none for whitespace and rich-text tags, so the
    // first drawn character is quad 0 (4 * i there landed on a later letter and the icon covered the first one: "/ideo").
    static int FirstQuad(int i)
    {
#if UNITY_2019_1_OR_NEWER
        return 0;
#else
        return 4 * i;
#endif
    }

    bool GlyphLeftX(out float x)
    {
        x = 0; var g = text.cachedTextGenerator; var s = text.text;
        if (g == null || g.characterCount == 0 || string.IsNullOrEmpty(s)) return false;
        int i = 0; while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        int q = FirstQuad(i); var v = g.verts; if (i >= s.Length || v.Count < q + 4) return false;
        float lo = float.MaxValue; for (int k = q; k < q + 4; k++) lo = Mathf.Min(lo, v[k].position.x);
        x = lo / text.pixelsPerUnit; return true;
    }

    // The uGUI baseline of the first line (pivot-relative local space): the first glyph's drawn quad bottom minus its
    // CharacterInfo.minY (baseline-relative), scaled by drawn height / CharacterInfo height (covers pixelsPerUnit and shrink).
    bool GlyphBaselineY(out float y)
    {
        y = 0; var g = text.cachedTextGenerator; var s = text.text; var font = text.font;
        if (g == null || font == null || g.characterCount == 0 || string.IsNullOrEmpty(s)) return false;
        int i = 0; while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        int q = FirstQuad(i); var v = g.verts; if (i >= s.Length || v.Count < q + 4) return false;
        float lo = float.MaxValue, hi = float.MinValue;
        for (int k = q; k < q + 4; k++) { lo = Mathf.Min(lo, v[k].position.y); hi = Mathf.Max(hi, v[k].position.y); }
        if (hi <= lo) return false;
        CharacterInfo ci; font.RequestCharactersInTexture(s[i].ToString(), text.fontSize, text.fontStyle);
        // glyph not in this font (fallback font) or empty: take the quad bottom as the baseline
        if (!font.GetCharacterInfo(s[i], out ci, text.fontSize, text.fontStyle) || ci.maxY <= ci.minY) { y = lo / text.pixelsPerUnit; return true; }
        float scale = (hi - lo) / (ci.maxY - ci.minY);
        y = (lo - ci.minY * scale) / text.pixelsPerUnit; return true;
    }
}
