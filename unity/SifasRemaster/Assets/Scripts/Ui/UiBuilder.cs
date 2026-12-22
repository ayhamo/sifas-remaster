// Builds uGUI from the game's own screen layouts, exported from the APK by scripts/uiexport.py
// (library/ui/export/<Screen>.json + sprites/ + textures/ + fonts/). Geometry, sprites, colours and texts are the game's;
// behaviour (buttons, lists) is attached by the screen scripts (SongSelectUi, MvDeckUi) from the decompile.
// Fonts: the build copies the exported TTFs into Assets/Resources/UiFonts (Unity can't load a TTF at runtime).
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public class UiTree
{
    public string name;
    public GameObject root;
    public readonly Dictionary<string, GameObject> byPath = new Dictionary<string, GameObject>();
    public readonly Dictionary<GameObject, List<Dictionary<string, object>>> comps = new Dictionary<GameObject, List<Dictionary<string, object>>>();

    // Path from root ('/'-joined names, root name excluded) or a plain node name (first match, depth-first order).
    public GameObject Find(string path)
    {
        GameObject g;
        if (byPath.TryGetValue(path, out g)) return g;
        foreach (var kv in byPath) if (kv.Key == path || kv.Key.EndsWith("/" + path)) return kv.Value;
        return null;
    }
    public T Get<T>(string path) where T : Component { var g = Find(path); return g != null ? g.GetComponent<T>() : null; }
    public Dictionary<string, object> Script(GameObject g, string classSuffix)
    {
        List<Dictionary<string, object>> l;
        if (g == null || !comps.TryGetValue(g, out l)) return null;
        return l.FirstOrDefault(c => (c.S("class") ?? "").EndsWith(classSuffix));
    }
    public void SetText(string path, string text) { var g = Find(path); if (g == null) return; var t = g.GetComponent<Text>(); if (t != null) t.text = text; }
    public Button OnClick(string path, UnityEngine.Events.UnityAction a)
    {
        var g = Find(path); if (g == null) { Debug.LogWarning("[UI] " + name + ": no node " + path); return null; }
        var b = g.GetComponent<Button>();
        if (b == null) { b = g.AddComponent<Button>(); b.transition = Selectable.Transition.None; b.navigation = new Navigation { mode = Navigation.Mode.None }; }   // press feedback is UiButtonTransition (the game has no tint)
        if (b.targetGraphic == null) b.targetGraphic = g.GetComponent<Graphic>();
        b.onClick.AddListener(a);
        return b;
    }
}

public static class UiBuilder
{
    public static string ExportDir;     // library/ui/export
    static Dictionary<string, object> spriteMeta, fontMap;
    static readonly Dictionary<string, Sprite> sprites = new Dictionary<string, Sprite>();
    static readonly Dictionary<string, Texture2D> textures = new Dictionary<string, Texture2D>();
    static Font fallbackFont;

    public static bool Init(string exportDir)
    {
        ExportDir = exportDir;
        if (!Directory.Exists(exportDir)) { Debug.LogError("[UI] no UI export at " + exportDir); return false; }
        var sj = Path.Combine(exportDir, "sprites.json");
        spriteMeta = MiniJson.ParseFile(sj) as Dictionary<string, object> ?? new Dictionary<string, object>();
        var fj = Path.Combine(exportDir, "fonts.json");
        fontMap = MiniJson.ParseFile(fj) as Dictionary<string, object> ?? new Dictionary<string, object>();
        fallbackFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        if (Object.FindFirstObjectByType<EventSystem>() == null)
        {
            var es = new GameObject("EventSystem"); es.AddComponent<EventSystem>(); es.AddComponent<StandaloneInputModule>();
        }
        return true;
    }

    public static Texture2D LoadTexture(string file)
    {
        Texture2D t;
        if (textures.TryGetValue(file, out t)) return t;
        if (!File.Exists(file)) return null;
        t = new Texture2D(2, 2, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        t.LoadImage(File.ReadAllBytes(file), true);   // GPU copy only: nothing reads UI pixels back (a readable one kept both)
        // the game's sampler state (textures.json wrapU/wrapV/filter from m_TextureSettings); e.g. ToneDot3 is Repeat
        var meta = TextureMeta(file);
        if (meta != null)
        {
            t.wrapModeU = (TextureWrapMode)(int)meta.N("wrapU", 1); t.wrapModeV = (TextureWrapMode)(int)meta.N("wrapV", 1);
            t.filterMode = (FilterMode)(int)meta.N("filter", 1);
        }
        textures[file] = t;
        return t;
    }

    // Song images (library/ui/data: jackets, stage pictures, backgrounds) leave the cache when an MV starts (MvPlayer): browsing
    // the song select had kept every one seen for the whole session. They are only dropped from the cache, not destroyed: one
    // still on screen (the loading wipe's jacket) stays until nothing uses it, then Resources.UnloadUnusedAssets frees it.
    // The UI's own sprites and textures (library/ui/export) stay cached. Everything else goes: the arcade-only songs' jackets
    // (ArcadeMV/<live>/jacket.jpg) and the arcade stage pictures (ArcadeStages/<st>/thumb.png) are not under ui/data and used
    // to stay for the whole session (audit 12-05 Part 2 #5).
    public static int DropSongImages()
    {
        if (string.IsNullOrEmpty(MvApp.LibraryDir) || string.IsNullOrEmpty(ExportDir)) return 0;
        var keep = Path.GetFullPath(ExportDir);
        var drop = textures.Keys.Where(k => !Path.GetFullPath(k).StartsWith(keep, System.StringComparison.OrdinalIgnoreCase)).ToList();
        long px = 0;
        foreach (var k in drop) { var t = textures[k]; if (t != null) px += (long)t.width * t.height; textures.Remove(k); }
        if (drop.Count > 0) Debug.Log("[UI] texture cache: dropped " + drop.Count + " song images (" + (px * 4 >> 20) + " MB), kept " + textures.Count);
        return drop.Count;
    }

    static Dictionary<string, Dictionary<string, object>> texMeta;
    static Dictionary<string, object> TextureMeta(string file)
    {
        if (ExportDir == null) return null;
        if (texMeta == null)
        {
            texMeta = new Dictionary<string, Dictionary<string, object>>();
            var p = Path.Combine(ExportDir, "textures.json");
            var d = MiniJson.ParseFile(p) as Dictionary<string, object>;
            if (d != null) foreach (var kv in d) { var m = kv.Value as Dictionary<string, object>; var f = m != null ? m.S("file") : null; if (f != null) texMeta[Path.GetFileName(f)] = m; }
        }
        if (!Path.GetFullPath(file).StartsWith(Path.GetFullPath(ExportDir))) return null;   // jackets etc. (data dir) keep Clamp
        Dictionary<string, object> r; return texMeta.TryGetValue(Path.GetFileName(file), out r) ? r : null;
    }

    public static Sprite GetSprite(string key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        Sprite s;
        if (sprites.TryGetValue(key, out s)) return s;
        var tex = LoadTexture(Path.Combine(Path.Combine(ExportDir, "sprites"), key + ".png"));
        if (tex == null) { sprites[key] = null; return null; }
        object m; spriteMeta.TryGetValue(key, out m);
        var b = m.L("border"); var p = m.L("pivot");
        var border = b != null && b.Count == 4 ? new Vector4((float)(double)b[0], (float)(double)b[1], (float)(double)b[2], (float)(double)b[3]) : Vector4.zero;
        var pivot = p != null && p.Count == 2 ? new Vector2((float)(double)p[0], (float)(double)p[1]) : new Vector2(0.5f, 0.5f);
        float ppu = (float)m.N("ppu", 100);
        s = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), pivot, ppu, 0, SpriteMeshType.FullRect, border);
        s.name = key;
        sprites[key] = s;
        return s;
    }

    public static Font GetFont(string name)
    {
        if (string.IsNullOrEmpty(name)) return fallbackFont;
        var f = Resources.Load<Font>("UiFonts/" + Path.GetFileNameWithoutExtension(fontMap.S(name) ?? name));
        return f != null ? f : fallbackFont;
    }

    public static Dictionary<string, object> LoadScreen(string name)
    {
        var p = Path.Combine(ExportDir, name + ".json");
        if (!File.Exists(p)) { Debug.LogError("[UI] missing screen " + p); return null; }
        return MiniJson.ParseFile(p) as Dictionary<string, object>;
    }

    // A screen-space canvas like the game's SafedCanvasScaler (ScaleWithScreenSize 1334x750, Expand) unless the export says otherwise.
    public static Canvas MakeCanvas(string name, int sortOrder, Dictionary<string, object> canvasInfo, Camera cam = null)
    {
        var go = new GameObject(name); go.layer = 5;   // UI: camera canvases are culled by the root canvas layer
        var c = go.AddComponent<Canvas>(); c.sortingOrder = sortOrder;
        if (cam != null) { c.renderMode = RenderMode.ScreenSpaceCamera; c.worldCamera = cam; c.planeDistance = 100; } else c.renderMode = RenderMode.ScreenSpaceOverlay;
        var sc = go.AddComponent<CanvasScaler>();
        sc.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        var r = canvasInfo.L("ref");
        sc.referenceResolution = r != null && r.Count == 2 ? new Vector2((float)(double)r[0], (float)(double)r[1]) : new Vector2(1334, 750);
        sc.screenMatchMode = canvasInfo != null && canvasInfo.Has("screenMatchMode") ? (CanvasScaler.ScreenMatchMode)(int)canvasInfo.N("screenMatchMode") : CanvasScaler.ScreenMatchMode.Expand;
        sc.matchWidthOrHeight = (float)canvasInfo.N("match", 0);
        go.AddComponent<GraphicRaycaster>();
        return c;
    }

    // Build a screen JSON under parent (usually a canvas). Returns the tree with path lookup. animators false: the game's Animators are
    // left out, for a caller that uses a part of the screen without its animations (UiBackButton: GlobalMenu's controllers
    // ac_globalmenu_*, ac_tutorial_open_01 belong to menu parts it hides, and were never exported).
    public static UiTree Build(Dictionary<string, object> screen, Transform parent, bool animators = true)
    {
        var tree = new UiTree { name = screen.S("name") };
        var rootNode = screen.O("root");
        tree.root = Node(rootNode, parent, "", tree, true);
        Attach(tree, animators);
        return tree;
    }

    // Behaviour that needs the whole tree (references by path): button transitions and the game's Animators.
    static void Attach(UiTree tree, bool animators)
    {
        foreach (var kv in tree.comps)
        {
            var go = kv.Key;
            foreach (var c in kv.Value)
            {
                var cls = c.S("class") ?? "";
                if (c.S("t") == "Script" && cls == "LLAS.Components.UI.ButtonTransition")
                {
                    var raw = c.O("raw");
                    var bt = go.AddComponent<UiButtonTransition>();
                    bt.transitionType = (int)raw.N("transitionType", 1);
                    bt.isEnabled = raw.N("isEnabled", 1) != 0;
                    var tr = raw.O("targetTransform"); var tgo = tr != null ? tree.Find(tr.S("ref") ?? "") : null;
                    bt.target = tgo != null ? tgo.transform : go.transform;
                    bt.enabled = c.B("enabled", true);
                }
                else if (animators && c.S("t") == "Other" && c.S("type") == "Animator")
                {
                    var raw = c.O("raw");
                    var ext = raw.O("m_Controller").S("ext") ?? "";
                    var an = go.GetComponent<Animator>() ?? go.AddComponent<Animator>();
                    an.updateMode = (AnimatorUpdateMode)(int)raw.N("m_UpdateMode", 0);
                    an.cullingMode = (AnimatorCullingMode)(int)raw.N("m_CullingMode", 0);
                    an.keepAnimatorStateOnDisable = raw.B("m_KeepAnimatorControllerStateOnDisable", false);
                    if (ext.StartsWith("AnimatorController "))
                    {
                        var cn = ext.Substring(19);
                        an.runtimeAnimatorController = Resources.Load<RuntimeAnimatorController>("UiAnim/" + cn + "/" + cn);
                        if (an.runtimeAnimatorController == null) Debug.LogWarning("[UI] no animator controller " + cn);
                    }
                    an.enabled = c.B("enabled", true);
                }
            }
        }
    }

    public static Button NoTint(Button b) { b.transition = Selectable.Transition.None; b.navigation = new Navigation { mode = Navigation.Mode.None }; return b; }

    // A clip that AnimatorTrigger plays through a PlayableGraph (Resources/UiAnim/clips).
    public static AnimationClip TriggerClip(string name) { return Resources.Load<AnimationClip>("UiAnim/clips/" + name); }

    public static UiTree Build(string screenName, Transform parent)
    {
        var s = LoadScreen(screenName);
        return s != null ? Build(s, parent) : null;
    }

    static float F(List<object> l, int i, float def = 0) { return l != null && i < l.Count && l[i] is double ? (float)(double)l[i] : def; }
    static Color Col(object o, string k) { var l = o.L(k); return l != null && l.Count >= 4 ? new Color(F(l, 0), F(l, 1), F(l, 2), F(l, 3)) : Color.white; }

    static GameObject Node(Dictionary<string, object> n, Transform parent, string path, UiTree tree, bool isRoot)
    {
        var go = new GameObject(n.S("name") ?? "node", typeof(RectTransform));
        go.layer = 5;   // UI
        var rt = (RectTransform)go.transform;
        rt.SetParent(parent, false);
        var r = n.O("rt");
        if (r != null)
        {
            rt.anchorMin = new Vector2(F(r.L("amin"), 0), F(r.L("amin"), 1));
            rt.anchorMax = new Vector2(F(r.L("amax"), 0), F(r.L("amax"), 1));
            rt.pivot = new Vector2(F(r.L("pivot"), 0, .5f), F(r.L("pivot"), 1, .5f));
            rt.sizeDelta = new Vector2(F(r.L("size"), 0), F(r.L("size"), 1));
            rt.anchoredPosition = new Vector2(F(r.L("pos"), 0), F(r.L("pos"), 1));
            var p3 = r.L("pos"); if (p3 != null && p3.Count > 2) rt.localPosition = new Vector3(rt.localPosition.x, rt.localPosition.y, F(p3, 2));
            var s = r.L("scale"); if (s != null) rt.localScale = new Vector3(F(s, 0, 1), F(s, 1, 1), F(s, 2, 1));
            var q = r.L("rot"); if (q != null && q.Count == 4) rt.localRotation = new Quaternion(F(q, 0), F(q, 1), F(q, 2), F(q, 3, 1));
        }
        else
        {
            // plain Transform (or the root of a prefab without RectTransform): stretch over the parent
            rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one; rt.sizeDelta = Vector2.zero;
            var tp = n.L("tpos"); if (tp != null) rt.localPosition = new Vector3(F(tp, 0), F(tp, 1), F(tp, 2));
            var ts = n.L("tscale"); if (ts != null) rt.localScale = new Vector3(F(ts, 0, 1), F(ts, 1, 1), F(ts, 2, 1));
        }
        // A nested Canvas of the game (Screen Space - Camera: tiny world scale / zero rect set by Unity at runtime) fills our
        // overlay canvas instead.
        var csl = n.L("comps");
        if (csl != null && csl.Any(c => c.S("t") == "Other" && c.S("type") == "Canvas"))
        { rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one; rt.sizeDelta = Vector2.zero; rt.anchoredPosition3D = Vector3.zero; rt.localScale = Vector3.one; rt.localRotation = Quaternion.identity; }
        if (!isRoot) tree.byPath[path] = go; else tree.byPath[""] = go;
        var cl = new List<Dictionary<string, object>>();
        tree.comps[go] = cl;
        var cs = n.L("comps");
        if (cs != null) foreach (var co in cs) { var c = co as Dictionary<string, object>; if (c == null) continue; cl.Add(c); Comp(go, c); }
        // A Mask added before its Graphic (the data's component order): uGUI 2.0 (Unity 6) marks the graphic as the masking one
        // only in Mask.OnEnable, so the graphic would then also take its parent's stencil, draw a plain rect and never write the
        // stencil its children test (the filter list showed empty). Re-enabling the mask once the graphic exists fixes it.
        var mask = go.GetComponent<Mask>();
        if (mask != null && mask.enabled && go.GetComponent<Graphic>() != null) { mask.enabled = false; mask.enabled = true; }
        // Jigbox RaycastArea: an invisible raycast Graphic (m_RaycastTarget from the serialized data)
        var ra = cl.FirstOrDefault(c => (c.S("class") ?? "") == "Jigbox.Components.RaycastArea");
        if (ra != null && go.GetComponent<Graphic>() == null) { var a = go.AddComponent<UiRaycastArea>(); a.raycastTarget = ra.O("raw") == null || ra.O("raw").N("m_RaycastTarget", 1) != 0; }
        // Jigbox TextViewShrink (shrinkEnabled; criterionSize 0 = FirstLineWidth, 1 = AllLineHeight): the font shrinks to fit
        var tvs = go.GetComponent<Text>() == null ? null : cl.FirstOrDefault(c => c.S("t") == "Script" && (c.S("class") ?? "").EndsWith("TextViewShrink")
            && c.O("raw") != null && c.O("raw").N("shrinkEnabled", 0) == 1);
        if (tvs != null) go.AddComponent<UiTextShrink>().criterion = (int)tvs.O("raw").N("criterionSize", 0);
        // LLAS ProductOutline (Jigbox RoundOutline): an 8-direction outline mesh effect on the graphic
        var po = cl.FirstOrDefault(c => c.S("t") == "Script" && (c.S("class") ?? "").EndsWith("ProductOutline") && c.O("raw") != null);
        if (po != null && go.GetComponent<Graphic>() != null)
        {
            var pr = po.O("raw"); var o = go.AddComponent<UiProductOutline>();
            var ec = pr.O("m_EffectColor"); var ed = pr.O("m_EffectDistance"); var op = pr.O("offsetPosition");
            if (ec != null) o.effectColor = new Color((float)ec.N("r"), (float)ec.N("g"), (float)ec.N("b"), (float)ec.N("a", 1));
            if (ed != null) o.effectDistance = new Vector2((float)ed.N("x"), (float)ed.N("y"));
            if (op != null) o.offsetPosition = new Vector2((float)op.N("x"), (float)op.N("y"));
            o.useGraphicAlpha = pr.N("m_UseGraphicAlpha", 0) == 1;
            o.drawCount = (int)pr.N("drawCount", 8);
            o.enabled = pr.N("m_Enabled", 1) == 1;
        }
        // Jigbox Gradation: two-colour vertex gradient mesh effect (UiGradation.cs)
        var gd = cl.FirstOrDefault(c => c.S("t") == "Script" && c.S("class") == "Jigbox.Components.Gradation" && c.O("raw") != null);
        if (gd != null && go.GetComponent<Graphic>() != null)
        {
            var gr = gd.O("raw"); var g = go.AddComponent<UiGradation>();
            g.direction = (int)gr.N("direction", 1); g.type = (int)gr.N("type", 0); g.rangeByVertices = gr.N("rangeByVertices", 0) == 1;
            var sc = gr.O("startColor"); var ec = gr.O("endColor");
            if (sc != null) g.startColor = new Color((float)sc.N("r"), (float)sc.N("g"), (float)sc.N("b"), (float)sc.N("a", 1));
            if (ec != null) g.endColor = new Color((float)ec.N("r"), (float)ec.N("g"), (float)ec.N("b"), (float)ec.N("a", 1));
            g.enabled = gr.N("m_Enabled", 1) == 1 && gd.B("enabled", true);
        }
        var ch = n.L("children");
        if (ch != null)
            foreach (var co in ch)
            {
                var c = co as Dictionary<string, object>; if (c == null) continue;
                var nm = c.S("name") ?? "node";
                var cp = path.Length == 0 ? nm : path + "/" + nm;
                if (tree.byPath.ContainsKey(cp)) { int k = 1; while (tree.byPath.ContainsKey(cp + "#" + k)) k++; cp = cp + "#" + k; }
                Node(c, go.transform, cp, tree, false);
            }
        go.SetActive(n.B("active", true));
        return go;
    }

    static void Comp(GameObject go, Dictionary<string, object> c)
    {
        switch (c.S("t"))
        {
            case "Image":
            {
                if (go.GetComponent<Graphic>() != null) break;
                var img = go.AddComponent<Image>();
                img.sprite = GetSprite(c.S("sprite"));
                img.color = Col(c, "color");
                img.type = (Image.Type)(int)c.N("type");
                img.fillCenter = c.B("fillCenter", true);
                img.raycastTarget = c.B("raycast", true);
                img.preserveAspect = c.B("preserveAspect");
                img.fillMethod = (Image.FillMethod)(int)c.N("fillMethod", 4);
                img.fillAmount = (float)c.N("fillAmount", 1);
                img.fillOrigin = (int)c.N("fillOrigin");
                img.fillClockwise = c.B("fillClockwise", true);
                if (img.sprite == null && c.Has("sprite")) img.enabled = false;   // atlas sprite we couldn't export: hide rather than draw a white box
                if (img.type == Image.Type.Sliced && img.sprite != null && img.sprite.border == Vector4.zero) img.type = Image.Type.Simple;
                break;
            }
            case "RawImage":
            {
                if (go.GetComponent<Graphic>() != null) break;
                var ri = go.AddComponent<RawImage>();
                var key = c.S("texture");
                if (!string.IsNullOrEmpty(key)) ri.texture = LoadTexture(Path.Combine(Path.Combine(ExportDir, "textures"), key + ".png"));
                ri.color = Col(c, "color");
                var uv = c.L("uv"); if (uv != null && uv.Count == 4) ri.uvRect = new Rect(F(uv, 0), F(uv, 1), F(uv, 2), F(uv, 3));
                ri.raycastTarget = c.B("raycast", true);
                break;
            }
            case "Text":
            {
                if (go.GetComponent<Graphic>() != null) break;
                var t = go.AddComponent<Text>();
                t.font = GetFont(c.S("font"));
                t.text = UiStrings.Resolve(c.S("key"), UiStrings.Clean(c.S("text") ?? ""));
                t.fontSize = Mathf.Max(1, (int)c.N("size", 24));
                t.color = Col(c, "color");
                t.alignment = TextAlign(c);
                t.horizontalOverflow = HorizontalWrapMode.Wrap; t.verticalOverflow = VerticalWrapMode.Overflow;
                t.resizeTextForBestFit = false; t.raycastTarget = false; t.supportRichText = true;
                UiInlineImage.Attach(t, UiStrings.Raw(c.S("key")) ?? c.S("text"));   // leading <img> (Video / Tips icons)
                break;
            }
            case "Mask": go.AddComponent<Mask>().showMaskGraphic = c.B("showGraphic", true); break;
            case "Layout": Layout(go, c.S("class"), c.O("raw")); break;
            case "RectMask2D": go.AddComponent<RectMask2D>(); break;
            case "CanvasGroup":
            {
                var g = go.AddComponent<CanvasGroup>();
                g.alpha = (float)c.N("alpha", 1); g.interactable = c.B("interactable", true); g.blocksRaycasts = c.B("blocksRaycasts", true);
                break;
            }
        }
    }

    // uGUI layout components as serialized (HorizontalLayoutGroup / VerticalLayoutGroup / GridLayoutGroup / LayoutElement / ContentSizeFitter)
    static void Layout(GameObject go, string cls, Dictionary<string, object> r)
    {
        if (r == null || r.N("m_Enabled", 1) == 0) return;
        var pad = r.O("m_Padding");
        System.Func<RectOffset> P = () => new RectOffset((int)pad.N("m_Left"), (int)pad.N("m_Right"), (int)pad.N("m_Top"), (int)pad.N("m_Bottom"));
        switch (cls)
        {
            case "HorizontalLayoutGroup":
            case "VerticalLayoutGroup":
            {
                HorizontalOrVerticalLayoutGroup g = cls[0] == 'H' ? (HorizontalOrVerticalLayoutGroup)go.AddComponent<HorizontalLayoutGroup>() : go.AddComponent<VerticalLayoutGroup>();
                if (pad != null) g.padding = P();
                g.childAlignment = (TextAnchor)(int)r.N("m_ChildAlignment"); g.spacing = (float)r.N("m_Spacing");
                g.childForceExpandWidth = r.B("m_ChildForceExpandWidth"); g.childForceExpandHeight = r.B("m_ChildForceExpandHeight");
                g.childControlWidth = r.B("m_ChildControlWidth"); g.childControlHeight = r.B("m_ChildControlHeight");
                break;
            }
            case "GridLayoutGroup":
            {
                var g = go.AddComponent<GridLayoutGroup>();
                if (pad != null) g.padding = P();
                g.childAlignment = (TextAnchor)(int)r.N("m_ChildAlignment");
                g.startCorner = (GridLayoutGroup.Corner)(int)r.N("m_StartCorner"); g.startAxis = (GridLayoutGroup.Axis)(int)r.N("m_StartAxis");
                var cs = r.O("m_CellSize"); if (cs != null) g.cellSize = new Vector2((float)cs.N("x"), (float)cs.N("y"));
                var sp = r.O("m_Spacing"); if (sp != null) g.spacing = new Vector2((float)sp.N("x"), (float)sp.N("y"));
                g.constraint = (GridLayoutGroup.Constraint)(int)r.N("m_Constraint"); g.constraintCount = Mathf.Max(1, (int)r.N("m_ConstraintCount", 1));
                break;
            }
            case "LayoutElement":
            {
                var e = go.AddComponent<LayoutElement>();
                e.ignoreLayout = r.B("m_IgnoreLayout");
                e.minWidth = (float)r.N("m_MinWidth", -1); e.minHeight = (float)r.N("m_MinHeight", -1);
                e.preferredWidth = (float)r.N("m_PreferredWidth", -1); e.preferredHeight = (float)r.N("m_PreferredHeight", -1);
                e.flexibleWidth = (float)r.N("m_FlexibleWidth", -1); e.flexibleHeight = (float)r.N("m_FlexibleHeight", -1);
                break;
            }
            case "ContentSizeFitter":
            {
                var f = go.AddComponent<ContentSizeFitter>();
                f.horizontalFit = (ContentSizeFitter.FitMode)(int)r.N("m_HorizontalFit"); f.verticalFit = (ContentSizeFitter.FitMode)(int)r.N("m_VerticalFit");
                break;
            }
        }
    }

    // TextView alignment: the export keeps the raw enum ints; Jigbox TextAlign (Left/Center/Right/Justify...) and
    // TextVerticalAlign (Top/Center/Bottom). Plain TextAnchor ints (0..8) pass through.
    static TextAnchor TextAlign(Dictionary<string, object> c)
    {
        var raw = c.O("raw");
        if (raw != null && (raw.Has("alignment") || raw.Has("verticalAlignment")))
        {
            int h = (int)raw.N("alignment", 1), v = (int)raw.N("verticalAlignment", 1);
            h = h == 0 ? 0 : h == 2 ? 2 : 1;   // Left / Center / Right (Justify -> center)
            v = v == 0 ? 0 : v == 2 ? 2 : 1;   // Top / Center / Bottom
            return (TextAnchor)(v * 3 + h);
        }
        object a; c.TryGetValue("align", out a);   // neither raw alignment nor align: centre (no KeyNotFoundException)
        if (a is double && (double)a >= 0 && (double)a <= 8) return (TextAnchor)(int)(double)a;
        return TextAnchor.MiddleCenter;
    }
}

// ProductButton cool time (Jigbox SubmitColleague / SubmitMediator). A click takes a lock for its colleague's group
// (SubmitMediator.GetLock 0x29EB6C4 refuses while any lock of the same group is held); the lock ends coolTime after it is
// released (SubmitLockInfo.IsElapsedCoolTime 0x29EBB2C: realtimeSinceStartup >= unlockedTime + coolTime, checked by
// SubmitMediator.Update 0x29EBC6C). Every ProductButton of LiveMvDeckSelect.json (stage and tab toggles, MemberButton,
// SuitThumbnailButton, Edit/Play/Download/OperationsOption), BasicPopupFrame.json (Negative/Optional/Positive),
// LiveMvDeckMemberSelectPopup.json (member cell), SuitChangePopup.json (ToggleSwitch), SuitChangePopupSuitTileViewCell.json
// (the tile) and the GlobalMenu.json BackButton has
// colleague {group 0, coolTime 0.2}: one shared lock.
// Lock/unlock in the game: ButtonBase.OnPointerDown 0x3261AAC takes the lock (SubmitColleague.GetLock 0x29EB47C);
// OnPointerUp 0x3261C04 sets isRelease (0x48) and fires Up, OnPointerClick 0x3261DF4 fires Click, and ButtonBase.LateUpdate
// 0x3262B4C of that frame unlocks (SubmitColleague.Unlock 0x29EB884 -> SubmitMediator.Unlock 0x29EB914), which starts the
// coolTime; OnDisable 0x3262BE4 / OnDestroy 0x3262C48 unlock too, and SubmitMediator.Update 0x29EBC6C, with Input.touchCount 0,
// sums deltaTime and calls SubmitLockInfo.AutoUnlock 0x29EBBDC on the held locks once it reaches AutoUnlockTime 0.5 s
// (cctor 0x29EC164). The port locks at the click instead: for a click the lock ends in the same frame
// as in the game, so the coolTime window is the same. Not matched (every caller wires onClick, in files outside this one):
// while a button is held, other group-0 buttons stay usable here, and a press dragged off without a click starts no coolTime.
public static class UiSubmitLock
{
    static readonly float[] until = new float[10];   // SubmitMediator.SubmitGroup _1.._10
    public static bool TryLock(int group = 0, float coolTime = 0.2f)
    {
        float now = Time.realtimeSinceStartup;
        if (now < until[group]) return false;
        until[group] = now + coolTime;
        return true;
    }
}

// EN strings from library/ui/data/strings.json: {"en": {key without "k.": text}, "dic_ids": {m_dic id: key}}.
// Texts are stored as in the dictionary (Jigbox markup, HTML entities): entities are decoded, markup tags stripped.
public static class UiStrings
{
    static Dictionary<string, object> en, ids, statics;   // statics: StaticTextLocalizer textId -> text (static_text, dictionary_en_s; scripts/statictext.py)
    public static void Load(string file)
    {
        if (en != null) return;
        var j = MiniJson.ParseFile(file);
        en = j.O("en") ?? new Dictionary<string, object>(); ids = j.O("dic_ids") ?? new Dictionary<string, object>();
        var sf = Path.Combine(Path.GetDirectoryName(file), "static_text.json");
        statics = MiniJson.ParseFile(sf) as Dictionary<string, object> ?? new Dictionary<string, object>();
    }
    public static string Get(string key)
    {
        if (en == null || string.IsNullOrEmpty(key)) return null;
        object sv; if (statics != null && statics.TryGetValue(key, out sv)) return Clean(sv as string);
        object v; if (!en.TryGetValue(key.StartsWith("k.") ? key.Substring(2) : key, out v)) return null;
        return Clean(v as string);
    }
    public static string Dic(int id) { object k; return ids != null && ids.TryGetValue(id.ToString(), out k) ? Get(k as string) : null; }
    // the m_dic text with its Jigbox markup kept (inline <img>, e.g. dic 54 live_pose_l_p103 "Hide UI" with its icon)
    public static string DicRaw(int id) { object k; return ids != null && ids.TryGetValue(id.ToString(), out k) ? Raw(k as string) : null; }
    public static string Resolve(string key, string fallback) { return Get(key) ?? fallback; }
    // the stored text with its Jigbox markup (inline <img> tags) kept
    public static string Raw(string key)
    {
        if (en == null || string.IsNullOrEmpty(key)) return null;
        object sv; if (statics != null && statics.TryGetValue(key, out sv)) return sv as string;
        object v; return en.TryGetValue(key.StartsWith("k.") ? key.Substring(2) : key, out v) ? v as string : null;
    }
    public static string Clean(string s)
    {
        if (s == null) return null;
        s = System.Text.RegularExpressions.Regex.Replace(s, @"<(?!/?(size|color|b|i)\b)[^>]*>", "");   // strip Jigbox-only tags, keep uGUI rich text
        return System.Net.WebUtility.HtmlDecode(s);
    }
}
