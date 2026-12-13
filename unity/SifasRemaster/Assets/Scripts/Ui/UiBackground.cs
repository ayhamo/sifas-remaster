// The game's background layer (library/ui_probe/backgrounds.md): BackgroundScene's own camera EntryPoint/Camera (depth -50,
// culling mask 1<<18 "Background", orthographic) with a Screen Space Camera canvas (plane distance 100, layer 18), under the
// screen canvases. Two contents:
//  - Common (song select): prefab background/common (BgCommon.json) with its Animator ac_common_bg_movebg_01; the gradient
//    colours come from BackgroundCommonController.SetColor (immediate: gradient.StartColor = colors[0], EndColor = colors[1])
//    with colors = m_member[favourite].background_upper_left/bottom_right (GetCommonBackgroundCharacterColorVOs 0x217526C).
//  - Default (MV deck): prefab background/default, Target RawImage = the Expert stage background
//    (GetLiveDifficultyStageBackgroundVO 0x2175430), fitted by AspectImageAdjuster (type Background).
// Particles of background/common: UiBgParticles.cs (library/ui_probe/bg_particles.md).
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.UI;

public static class UiBackground
{
    public const int Layer = 18;
    static Camera cam;
    static Canvas canvas;
    static UiTree common;
    static RawImage stage;
    static string stagePath;

    // -favmember <m_member id>: the player's favourite (navi) member. In the game it is account data from the server
    // (UserStatus.favorite_member_id, picked in the tutorial), not in the APK, so it cannot be traced; 5 by default here
    // (the elichika server, which is not the game, creates accounts with 1).
    public static int FavMember
    {
        get { int v; var a = MvApp.Arg("-favmember"); return a != null && int.TryParse(a, out v) ? v : 5; }
    }

    static Canvas Canvas
    {
        get
        {
            if (canvas != null) return canvas;
            cam = new GameObject("BackgroundCamera").AddComponent<Camera>();
            cam.depth = -50; cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = Color.white; cam.orthographic = true;
            cam.cullingMask = 1 << Layer; cam.nearClipPlane = 0.3f; cam.farClipPlane = 1000f; cam.allowHDR = false; cam.allowMSAA = false;
            var info = new Dictionary<string, object> { { "screenMatchMode", 0.0 }, { "match", 1.0 } };   // CanvasScaler 1334x750, match height
            canvas = UiBuilder.MakeCanvas("Background", 0, info, cam);
            canvas.gameObject.layer = Layer;
            Object.Destroy(canvas.GetComponent<GraphicRaycaster>());
            // the screen camera draws over the background: clear depth only
            UiCams.Screen.clearFlags = CameraClearFlags.Depth;
            return canvas;
        }
    }

    public static void ShowCommon()
    {
        var c = Canvas;
        if (stage != null) stage.transform.parent.gameObject.SetActive(false);
        if (common == null || common.root == null)   // (the scene reload after an MV destroys the old objects)
        {
            common = UiBuilder.Build("BgCommon", c.transform);
            if (common == null) return;
            foreach (var g in common.root.GetComponentsInChildren<Graphic>(true)) g.raycastTarget = false;
            var tri = common.Find("root/particle/triangle_01"); if (tri != null) UiBgParticles.Setup(tri, 1);   // bg_particles.md
        }
        common.root.SetActive(true);
        SetCommonColors(FavMember);
    }

    static void SetCommonColors(int member)
    {
        var p = Path.Combine(MvApp.UiDataDir, "backgrounds.json");
        if (!File.Exists(p)) return;
        var m = MiniJson.ParseFile(p).O("members").O(member.ToString());
        var grad = common.Find("root/bg/mask/grad"); var g = grad != null ? grad.GetComponent<UiGradation>() : null;
        if (m == null || g == null) { Debug.LogWarning("[UI] no background colours for member " + member); return; }
        g.StartColor = Rgba(m.L("upper_left"));
        g.EndColor = Rgba(m.L("bottom_right"));
    }

    static Color Rgba(List<object> l)
    {
        return l != null && l.Count >= 4 ? new Color((float)(double)l[0], (float)(double)l[1], (float)(double)l[2], (float)(double)l[3]) : Color.white;
    }

    // relPath: songs.json deck_background (relative to library/ui/data). Loaded on enter only, as in the game.
    public static void ShowStage(string relPath)
    {
        var c = Canvas;
        if (common != null && common.root != null) common.root.SetActive(false);
        if (stage == null)
        {
            stagePath = null;
            var def = new GameObject("Default", typeof(RectTransform)); def.layer = 5;
            var drt = (RectTransform)def.transform; drt.SetParent(c.transform, false);
            drt.anchorMin = Vector2.zero; drt.anchorMax = Vector2.one; drt.sizeDelta = Vector2.zero;
            var t = new GameObject("Target", typeof(RectTransform)); t.layer = 5;
            var trt = (RectTransform)t.transform; trt.SetParent(drt, false);
            trt.anchorMin = Vector2.zero; trt.anchorMax = Vector2.one; trt.sizeDelta = new Vector2(33.07f, 0);   // prefab value; Adjust zeroes it
            stage = t.AddComponent<RawImage>(); stage.raycastTarget = false;
            t.AddComponent<UiAspectImageAdjuster>();
        }
        stage.transform.parent.gameObject.SetActive(true);
        if (relPath != stagePath)
        {
            stagePath = relPath;
            var full = string.IsNullOrEmpty(relPath) ? null : Path.Combine(MvApp.UiDataDir, relPath);
            var tex = full != null && File.Exists(full) ? UiBuilder.LoadTexture(full) : null;
            stage.texture = tex; stage.color = tex != null ? Color.white : Color.black;
            if (tex == null) Debug.LogWarning("[UI] stage background missing: " + relPath);
        }
    }
}
