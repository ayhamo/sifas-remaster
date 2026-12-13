// Song-select info panel page curl (library/ui_probe/page_curl.md):
//  UiBakeUIPageTexture = LLAS.Components.UI.BakeUIPageTexture (CaptureGUITexture 2C2E06C, CustomTextureUtils.CreateTrimmingTexture 295BB28)
//  UiPaperCurl         = LLAS.Components.UI.PaperCurl.LateUpdate 23B8974 (verbatim)
//  UiPageCurl          = LiveMusicSelectPaperCurl (Setup 25C921C, OnApply 25C91C8) + the calls of LiveMusicSelectDifficultyInfo
//                        (Setup 2226D90, OnApply 2226FD4). The nextPage clip (Animator on Page, built by UiAnimImporter) drives it.
// The capture clears to the camera's background colour (0.192, 0.302, 0.475, 0), as in the game: the EntryPoint camera clears
// with Skybox, but level34's RenderSettings.m_SkyboxMaterial is null (read from the APK level34), and a Skybox clear without
// a skybox material fills with backgroundColor.
// Deviations: the previous trim texture is freed (the game leaks it, invisible); the clip's t=0 SE se_010_0023 is not
// played: the port has no UI SE playback (the SE cue sheets are CRI ACB data that the port does not fetch or decode).
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

public class UiBakeUIPageTexture : MonoBehaviour
{
    public Canvas rootCanvas; public RectTransform parentRect, rect; public GameObject paper;
    public RawImage frontImage, backImage;
    static Shader shader;
    Vector4 rectPosition; readonly Vector3[] rootCorners = new Vector3[4], corners = new Vector3[4];

    public void SetFrontTexture() { CaptureGUITexture(frontImage); }   // 2C2E060
    public void SetBackTexture() { CaptureGUITexture(backImage); }     // 2C2E654

    // the last trimmed captures are this component's own render textures: freed with it (song select left)
    void OnDestroy() { Free(frontImage); Free(backImage); }
    static void Free(RawImage raw)
    {
        var t = raw != null ? raw.texture as RenderTexture : null;
        if (t == null) return;
        raw.texture = null; t.Release(); Destroy(t);
    }

    void CaptureGUITexture(RawImage raw)                                // 2C2E06C
    {
        Canvas.ForceUpdateCanvases();
        parentRect.GetWorldCorners(rootCorners); rect.GetWorldCorners(corners);
        var cam = rootCanvas.worldCamera; var c = cam.transform.position;
        rectPosition = new Vector4(corners[0].x - c.x, corners[0].y - c.y, corners[2].x - c.x, corners[2].y - c.y);
        float w = Mathf.Abs(rootCorners[0].x - rootCorners[2].x), h = Mathf.Abs(rootCorners[0].y - rootCorners[1].y);
        rectPosition = new Vector4((rectPosition.x + w * .5f) / w, (rectPosition.y + h * .5f) / h,
                                   (rectPosition.z + w * .5f) / w, (rectPosition.w + h * .5f) / h);
        bool was = paper.activeSelf; paper.SetActive(false);
        var rt = RenderTexture.GetTemporary(cam.pixelWidth, cam.pixelHeight, 0);
        var cf = cam.clearFlags; var bg = cam.backgroundColor;
        cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = new Color(0.192f, 0.302f, 0.475f, 0f);
        cam.targetTexture = rt; cam.Render(); cam.targetTexture = null;
        cam.clearFlags = cf; cam.backgroundColor = bg;
        paper.SetActive(was);
        var old = raw.texture as RenderTexture; if (old != null) { old.Release(); Destroy(old); }   // DEVIATION: leak fix
        var r = rect.rect;
        raw.texture = CreateTrimmingTexture(rt, new Vector2(r.width, r.height), rectPosition);
        RenderTexture.ReleaseTemporary(rt);
    }

    static RenderTexture CreateTrimmingTexture(Texture src, Vector2 size, Vector4 uv)   // 295BB28
    {
        if (shader == null) shader = Shader.Find("Sifas/UiUvRectChange");
        var rt = new RenderTexture((int)size.x, (int)size.y, 0) { filterMode = FilterMode.Point };
        RenderTexture.active = rt;
        var m = new Material(shader); m.SetVector("_RectSize", uv);
        Graphics.Blit(src, rt, m); RenderTexture.active = null; Destroy(m); return rt;
    }
}

public class UiPaperCurl : MonoBehaviour
{
    public RectTransform rootRectTransform, backPage, frontPage, frontPageMask, gradationTexture;
    void LateUpdate()                                                   // 23B8974
    {
        if (!rootRectTransform || !backPage || !frontPage || !frontPageMask || !gradationTexture) return;
        frontPage.position = transform.parent.position; frontPage.eulerAngles = Vector3.zero;
        var lp = backPage.localPosition;
        float th = ((Mathf.Atan2(lp.y, lp.x) * -180f) / Mathf.PI + 90f) * -2f;
        backPage.eulerAngles = new Vector3(0, 0, th + -180f);
        frontPageMask.position = (frontPage.position + backPage.position) * 0.5f;
        var m = frontPageMask.localPosition; frontPageMask.localPosition = new Vector3(m.x, m.y, 0);
        frontPageMask.eulerAngles = new Vector3(0, 0, th * 0.5f);
        gradationTexture.position = frontPageMask.position;
        gradationTexture.eulerAngles = new Vector3(0, 0, th * 0.5f + 90f);
        frontPage.position = transform.parent.position; frontPage.eulerAngles = Vector3.zero;
        frontPage.sizeDelta = rootRectTransform.sizeDelta; backPage.sizeDelta = rootRectTransform.sizeDelta;
    }
}

public class UiPageCurl
{
    GameObject go; UiBakeUIPageTexture bake; List<GameObject> ignore; bool setup;

    static RectTransform R(UiTree tree, string p) { var g = tree.Find("ConvertToTexture/Page" + p); return g != null ? (RectTransform)g.transform : null; }

    public static UiPageCurl Create(UiTree tree, Canvas canvas, params string[] ignorePaths)
    {
        var root = tree.Find("ConvertToTexture"); if (root == null || R(tree, "/PageCurl/Front/Back") == null) return null;
        var pc = new UiPageCurl { go = root, ignore = new List<GameObject>() };
        foreach (var p in ignorePaths) { var g = tree.Find(p); if (g != null) pc.ignore.Add(g); }
        var b = pc.bake = root.AddComponent<UiBakeUIPageTexture>();
        b.rootCanvas = canvas; b.parentRect = (RectTransform)canvas.transform; b.rect = (RectTransform)root.transform;
        b.paper = R(tree, "/PageCurl").gameObject;
        b.frontImage = R(tree, "/PageCurl/Front").GetComponent<RawImage>(); b.backImage = R(tree, "/PageCurl/Front/Back").GetComponent<RawImage>();
        var curl = b.paper.AddComponent<UiPaperCurl>();
        curl.rootRectTransform = R(tree, ""); curl.backPage = R(tree, "/PageCurl/Front/Back"); curl.frontPage = R(tree, "/PageCurl/Front");
        curl.frontPageMask = R(tree, "/PageCurl"); curl.gradationTexture = R(tree, "/Shadow/GradOutter");
        foreach (var gr in root.GetComponentsInChildren<Graphic>(true)) gr.raycastTarget = false;
        root.SetActive(false);
        return pc;
    }

    // DifficultyInfo.Setup 2226D90 (first Apply): back bake without the ignored objects, then hide the curl
    void Setup()
    {
        setup = true;
        foreach (var g in ignore) g.SetActive(false);
        bake.SetBackTexture();      // LiveMusicSelectPaperCurl.Setup
        bake.SetFrontTexture();     // LiveMusicSelectPaperCurl.OnApply
        go.SetActive(false);
        foreach (var g in ignore) g.SetActive(true);
    }

    // DifficultyInfo.OnApply 2226FD4, branch "first live difficulty changed": call BEFORE the new content is written
    public void Apply()
    {
        if (!setup) Setup();
        go.SetActive(false);
        bake.SetFrontTexture();     // the old panel
        go.SetActive(true);         // re-enable resets the Animator: nextPage from t=0
    }
}
