// Scene transitions and the loading screen (library/ui_probe/scene_transitions.md).
//  - LoadingType (TransitionDataBase.GetLoadingType 247DB70): song select <-> MV deck forward and MV end -> song select = 10
//    (full screen, character colours, particles), deck -> back = 14 (circle + text, no wipe), deck -> MV = 15 (full screen,
//    member-group colours, no particles, circle).
//  - Sequence (SceneGroupController.Out 2702CF0 / ChangeScene / In 27026A0): guard up, Show(type), change, Hide(type), In anim, guard off.
//  - Full screen (LoadingScene.Show element 1 / LoadingFullScreen 278E524): the whole LoadingUICanvas is rendered by the loading
//    camera into a RenderTexture (SceneTransitionClipping.OnEnable 24CC72C) and composited over the game through
//    AS_UI/AsUITransitionCutOff with mask transition_halftone, clips transition_halftone_in / _out (0.5 s each).
//  - Circle (LoadingText.OnApply 27E64FC): LoadingCircleText with Animator ac_common_loading_anim_01; without the ring the text
//    moves 108 px right (type 10).
// The loading root survives the scene reloads of MvApp (in the game LoadingScene is an always-loaded common scene).
// Content: loading_content.md (tips, music information; the blackboard pack is not local). Not ported: the screens' Out animations.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.UI;

public static class UiLoading
{
    // LoadingType 0 = Guard: LoadingManager.ShowAsCoroutine d__23 @27917B8 runs only Show(Barrier 0), the input barrier
    // (LoadingGuard, no visual; scene_transitions.md 3). Used by the deck -> MV start (StartLiveMv d__25 0x25D2998 state 0).
    public const int GuardOnly = 0, Tips = 10, Circle = 14, MusicInfo = 15;
    const int Layer = 20, WipeLayer = 21;
    static Host host;
    static Camera loadCam, wipeCam;
    static Canvas canvas;
    static UiTree tree, bg;
    static RawImage effect;
    static Material mat;
    static RenderTexture rt;
    static int shown = -1;
    public static bool Busy { get { return shown >= 0; } }

    class Host : MonoBehaviour { }

    // transition_halftone_in / _out (TransitionPreview controller, screen_anims.md §6): keys [t, value, inSlope, outSlope]
    static readonly AnimationCurve RangeIn = new AnimationCurve(new Keyframe(0f, 0.3f, 0f, 2.869f), new Keyframe(0.5f, 1f, 1.2e-7f, 0f));
    static readonly AnimationCurve RangeOut = new AnimationCurve(new Keyframe(0f, 0.3f, 0f, 3.191f), new Keyframe(0.5f, 0.97f, 1.2e-7f, 0f));
    const float ClipLen = 0.5f;

    static void Init()
    {
        if (host != null) return;
        var root = new GameObject("Loading"); UnityEngine.Object.DontDestroyOnLoad(root);
        root.transform.position = new Vector3(0f, -2000f, 0f);   // PLAYER-ONLY: away from the stage (see SyncCams)
        host = root.AddComponent<Host>();
        loadCam = NewCam("LoadingCamera", 90, 1 << Layer, CameraClearFlags.Depth, root.transform);
        wipeCam = NewCam("LoadingRendererCamera", 95, 1 << WipeLayer, CameraClearFlags.Depth, root.transform);
        var screen = UiBuilder.LoadScreen("Loading");
        canvas = UiBuilder.MakeCanvas("LoadingUICanvas", 0, screen != null ? screen.O("canvas") : null, loadCam);
        canvas.gameObject.layer = Layer; canvas.transform.SetParent(root.transform, false);
        tree = UiBuilder.Build(screen, canvas.transform);
        foreach (var n in new[] { "LoadingGrayout", "LoadingBlackboard", "LoadingMusicInfomation", "LoadingTips", "LoadingCoopInformation", "LoadingMusicInfomation/Container/GimmickContainer",
                                  "LoadingMovieContainer", "LoadingDownloadContainer", "LoadingLessonBusDownload", "LoadingMicroProgress",
                                  "BackKeyHandler", "LoadingFullScreen/Container/Background" })
        { var g = tree.Find(n); if (g != null) g.SetActive(false); }
        // LoadingGuard: the input guard (element 0); a clear raycast target over everything
        var guard = tree.Find("LoadingGuard");
        if (guard != null) { var gr = guard.GetComponent<Graphic>(); if (gr == null) gr = guard.AddComponent<UiRaycastArea>(); gr.raycastTarget = true; guard.SetActive(false); }   // its RaycastArea
        // the common background prefab under LoadingFullScreen (LoadCommonBackgroundPrefab, parent: see loading_content.md)
        var move = tree.Find("LoadingFullScreen/Container/BackgroundMove");
        bg = UiBuilder.Build("BgCommon", move != null ? move.transform : canvas.transform);
        if (bg != null)
        {
            foreach (var g in bg.root.GetComponentsInChildren<Graphic>(true)) g.raycastTarget = false;
            var tri = bg.Find("root/particle/triangle_01"); if (tri != null) { UiBgParticles.Setup(tri, 1); tri.layer = Layer; }
        }
        tree.Find("LoadingFullScreen").SetActive(false);
        tree.Find("LoadingText").SetActive(false);

        // RendererImageCanvas/RendereTexture: full-screen RawImage with the cutoff material
        var wc = UiBuilder.MakeCanvas("RendererImageCanvas", 0, null, wipeCam); wc.gameObject.layer = WipeLayer; wc.transform.SetParent(root.transform, false);
        UnityEngine.Object.Destroy(wc.GetComponent<GraphicRaycaster>());
        var ei = new GameObject("RendereTexture", typeof(RectTransform)); ei.layer = 5;
        var ert = (RectTransform)ei.transform; ert.SetParent(wc.transform, false); ert.anchorMin = Vector2.zero; ert.anchorMax = Vector2.one; ert.sizeDelta = Vector2.zero;
        effect = ei.AddComponent<RawImage>(); effect.raycastTarget = false;
        mat = new Material(Shader.Find("AS_UI/AsUITransitionCutOff"));
        mat.SetTexture("_MaskTex", UiBuilder.LoadTexture(Path.Combine(Path.Combine(UiBuilder.ExportDir, "textures"), "transition_halftone.png")));
        mat.SetColor("_Color", Color.white);            // SetupClip @24CC8D0 colour white
        effect.material = mat; ei.SetActive(false);
        SyncCams();
    }

    // PLAYER-ONLY: the two loading cameras render layers 20 and 21, which in the 3D stage are OverlayEffect and Invisible (culled
    // members). Left on during an MV they drew hidden members over the picture, so they run only while something is shown.
    // They are still on while a loading screen covers a live stage (MV start: stage loaded behind the screen, then the 0.5 s
    // wipe out; MV exit: the wipe in), and their orthographic view from the origin (+-5 up, 0.3..1000 forward) took in members
    // and stage effects on those layers. Hence the loading root sits 2000 below the stage (Init), where these cameras see
    // only their own canvases (screen-space-camera canvases follow their camera).
    static void SyncCams()
    {
        if (loadCam != null) loadCam.enabled = shown >= 0 || rt != null;
        if (wipeCam != null) wipeCam.enabled = effect != null && effect.gameObject.activeSelf;
    }

    static Camera NewCam(string name, float depth, int mask, CameraClearFlags clear, Transform parent)
    {
        var c = new GameObject(name).AddComponent<Camera>(); c.transform.SetParent(parent, false);
        c.depth = depth; c.clearFlags = clear; c.backgroundColor = new Color(0, 0, 0, 0); c.orthographic = true; c.cullingMask = mask;
        c.nearClipPlane = 0.3f; c.farClipPlane = 1000f; c.allowHDR = false; c.allowMSAA = false;
        return c;
    }

    static void Guard(bool on) { var g = tree.Find("LoadingGuard"); if (g != null) g.SetActive(on); }

    // LoadingText.OnApply @27E64FC
    static void ApplyText(bool circle)
    {
        var lt = tree.Find("LoadingText");
        foreach (var n in new[] { "LoadingCircleText/root/sprite/V_set", "LoadingCircleText/root/sprite/base" }) { var g = tree.Find(n); if (g != null) g.SetActive(circle); }
        var p = lt.transform.localPosition; lt.transform.localPosition = new Vector3(circle ? 0f : 108f, p.y, p.z);   // LoadingText.transform, textOnlyShitPositionX 108
        var cg = lt.GetComponent<CanvasGroup>(); if (cg != null) cg.alpha = 1f;   // SetAlpha @27E5218 (microProgress not shown)
        lt.SetActive(false); lt.SetActive(true);    // re-enable restarts ac_common_loading_anim_01
    }

    static void Colors(Color[] c, bool particles)
    {
        if (bg == null) return;
        var grad = bg.Find("root/bg/mask/grad"); var g = grad != null ? grad.GetComponent<UiGradation>() : null;
        if (g != null && c != null) { g.StartColor = c[0]; g.EndColor = c[1]; }
        var p = bg.Find("root/particle"); if (p != null) p.SetActive(particles);
        var solid = tree.Find("LoadingFullScreen/Container/BackgroundSolidColor"); if (solid != null) solid.SetActive(c == null);
    }

    static IEnumerator Wipe(bool @in)
    {
        if (@in)
        {
            if (rt != null) { rt.Release(); UnityEngine.Object.Destroy(rt); rt = null; }
            rt = new RenderTexture(Screen.width, Screen.height, 24);
            loadCam.targetTexture = rt; loadCam.clearFlags = CameraClearFlags.SolidColor;
            effect.texture = rt; effect.gameObject.SetActive(true);
            SyncCams();
        }
        mat.SetInt("_IsReverse", @in ? 0 : 1); mat.SetInt("_IsSoftness", 0); mat.SetInt("_IsVFlip", 1); mat.SetInt("_IsHFlip", 0);
        var curve = @in ? RangeIn : RangeOut;
        for (float t = 0; ; t += Time.unscaledDeltaTime)
        {
            mat.SetFloat("_Range", curve.Evaluate(Mathf.Min(t, ClipLen)));
            if (t >= ClipLen) break;
            yield return null;
        }
        if (!@in)
        {
            effect.gameObject.SetActive(false); effect.texture = null;
            loadCam.targetTexture = null; loadCam.clearFlags = CameraClearFlags.Depth;
            if (rt != null) { rt.Release(); UnityEngine.Object.Destroy(rt); rt = null; }
            SyncCams();
        }
    }

    // LoadingManager.ShowAsCoroutine d__23 @27917B8
    public static IEnumerator Show(int type, Color[] colors, SongSelectUi.Song song = null)
    {
        Init(); Guard(true); shown = type; SyncCams();
        if (type == Tips) ApplyTips();
        if (type == MusicInfo) ApplyMusicInfo(song);
        switch (type)
        {
            case Circle: ApplyText(true); break;
            case Tips:
            case MusicInfo:
                Colors(colors, type == Tips);
                ApplyText(type == MusicInfo);
                tree.Find("LoadingFullScreen").SetActive(true);
                yield return host.StartCoroutine(Wipe(true));
                break;
        }
    }

    // LoadingManager.HideAsCoroutine d__24
    // A Hide while another one is still wiping out (a showcase N / B in the MV's first 0.5 s: Showcase.PlayCo hides what
    // MvPlayer is already hiding) waits for that one instead of running a second wipe over the same material and texture.
    static bool hiding;
    public static IEnumerator Hide()
    {
        if (hiding) { Debug.Log("[UI] loading hide: another hide is running, waiting for it"); while (hiding) yield return null; }
        if (host == null || shown < 0) yield break;
        int type = shown;
        if (type == Tips || type == MusicInfo)
        {
            hiding = true;   // every Hide runs on the persistent host (UiLoading.Run), so nothing stops it before the end
            yield return host.StartCoroutine(Wipe(false));
            tree.Find("LoadingFullScreen").SetActive(false);
        }
        foreach (var n in new[] { "LoadingTips", "LoadingMusicInfomation" }) tree.Find(n).SetActive(false);
        tree.Find("LoadingText").SetActive(false);
        shown = -1; Guard(false); SyncCams(); hiding = false;
    }

    public static Coroutine Run(IEnumerator co) { Init(); return host.StartCoroutine(co); }

    // DownloadManager.Show 0x28C8524: LoadingManager.ShowAsCoroutine<Downloader>(17 GuardedMicroProgress for ProgressType
    // Micro, 18 GuardedDownload for FullScreen): the input guard plus the progress widget. Returns the Loading export's
    // SafeArea/LoadingMicroProgress node (shown) or null (hidden); Download/Ui/UiDownloads.cs fills it.
    public const int GuardedMicroProgress = 17, GuardedDownload = 18;
    public static GameObject MicroProgress(bool show, int type = GuardedMicroProgress)
    {
        Init();
        var g = tree.Find("LoadingMicroProgress");
        if (g != null) g.SetActive(show);
        Guard(show); shown = show ? type : -1; SyncCams();
        return show ? g : null;
    }

    // LoadingDM.GetLoadingTipsVO @26C37F8: all m_loading_tips rows minus the one shown last (State.LastShowLoadingTipsId,
    // session memory), Random.Choose = Random.Range(0, Count). LoadingTips.OnApply @27E6738 sets title + description only.
    // The blackboard behind it (m_ui_texture 45, pack s2wvq8) is not local, so LoadingBlackboard stays hidden.
    static List<object> tips; static int lastTip = int.MinValue;
    static readonly UiRandom tipRnd = new UiRandom();
    static void ApplyTips()
    {
        if (tips == null)
        {
            var p = Path.Combine(Path.Combine(MvApp.UiDataDir, "loading"), "tips.json");
            tips = MiniJson.ParseFile(p).L("tips") ?? new List<object>();   // no file, a broken one or no "tips" list: no tip
        }
        var pool = new List<Dictionary<string, object>>();
        foreach (var o in tips) { var d = o as Dictionary<string, object>; if (d != null && (int)d.N("id") != lastTip) pool.Add(d); }
        if (pool.Count == 0) return;
        // CUSTOM (user 12-08 "increase randomness"; -originalui keeps the game's rule above): a shuffle bag (UiRandom), every
        // tip once before one comes back (the game only leaves out the last one, so the same few of the 12 came back at once)
        var tip = MvSettings.OriginalUi ? pool[UnityEngine.Random.Range(0, pool.Count)] : pool[tipRnd.PickIndex("tips", pool.Count, i => pool[i].N("id").ToString())];
        lastTip = (int)tip.N("id");
        Debug.Log("[UI] loading tip " + lastTip + " (of " + pool.Count + ")");
        tree.SetText("LoadingTips/TipsTitle", tip.S("title"));
        tree.SetText("LoadingTips/TipsDescription", tip.S("description"));
        tree.Find("LoadingTips").SetActive(true);
    }

    // LoadingDM.GetNextLoadingLiveMusicVO @26C28CC (MV: State.LiveMv's m_live row) + LoadingMusicInfomation.OnApply @279437C:
    // jacket, title, source (hidden when null), author (copyright); no gimmicks for an MV (ApplyMusicGimmick: container off).
    static void ApplyMusicInfo(SongSelectUi.Song s)
    {
        if (s == null) return;
        var ji = tree.Get<RawImage>("Jacket/JacketImage");
        if (ji != null) { ji.texture = string.IsNullOrEmpty(s.jacket) ? null : UiBuilder.LoadTexture(Path.Combine(MvApp.UiDataDir, s.jacket)); ji.color = Color.white; ji.enabled = ji.texture != null; }
        tree.SetText("TextContainer/TitleTextView", s.name);
        var src = s.raw.S("source");
        var sg = tree.Find("TextContainer/SourceTextView"); if (sg != null) sg.SetActive(src != null);
        tree.SetText("TextContainer/SourceTextView", src ?? "");
        // CUSTOM (user 12-03): an arcade-only song names the stage this play takes (ArcStageModel.PlannedFor: the deck's or the
        // showcase's stage, set before this screen), not "SIFAS stage borrowed from <donor>" unless it plays that one
        var author = SongSelectUi.AuthorLine(s, ArcStageModel.PlannedFor(s.liveId));
        tree.SetText("MusicInfomation/AuthorTextView", author);
        if (s.arcadeOnly) Debug.Log("[UI] music information live " + s.liveId + ": " + author);
        tree.Find("LoadingMusicInfomation").SetActive(true);
    }

    // LoadingDM.GetCommonBackgroundGroupColorVOs @26C33D0: m_member_group.background_upper_left/bottom_right_color
    // (values from the master, loading_content.md §5)
    static readonly Dictionary<int, uint[]> GroupColors = new Dictionary<int, uint[]> {
        { 1, new uint[] { 0xF5C3D1FF, 0xF6E0E6FF } }, { 2, new uint[] { 0x9EDCF3FF, 0xD8F1F3FF } }, { 3, new uint[] { 0xF9DF97FF, 0xFBF4C5FF } },
        { 4, new uint[] { 0xF2BDEDFF, 0xF2DAF0FF } }, { 100, new uint[] { 0xC1C1CBFF, 0xE9E9EDFF } } };
    public static Color[] GroupColorsOf(int group)
    {
        uint[] c; if (!GroupColors.TryGetValue(group, out c)) return null;
        return new[] { Hex(c[0]), Hex(c[1]) };
    }
    static Color Hex(uint v) { return new Color32((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v); }

    // the favourite member's background colours (BackgroundCommon / GetCommonBackgroundCharacterColorVOs)
    public static Color[] CharacterColors()
    {
        var p = Path.Combine(MvApp.UiDataDir, "backgrounds.json");
        if (!File.Exists(p)) return null;
        var m = MiniJson.ParseFile(p).O("members").O(UiBackground.FavMember.ToString());
        if (m == null) return null;
        return new[] { Rgba(m.L("upper_left")), Rgba(m.L("bottom_right")) };
    }
    static Color Rgba(List<object> l) { return l != null && l.Count >= 4 ? new Color((float)(double)l[0], (float)(double)l[1], (float)(double)l[2], (float)(double)l[3]) : Color.white; }
}
