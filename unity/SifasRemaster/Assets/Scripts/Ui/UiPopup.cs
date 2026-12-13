// Port of the BasicPopupFrame open/close transition (spec: library/ui_probe/popup_transition.md).
//  - ProductBasicPopupTransition.In (<In>d__12 0x2816E54): input blocker on, popup camera on, FullScreenBlurManager.StartBlur
//    (when IsBlurBackground), SceneTransitionAnimatorExecuter.In -> SceneTransitionAnimatorTrigger plays inAnimationClip
//    (PopupFromAlphaToneIn, 0.3 s, Window RawImage alpha 0 -> 1) on unscaled time, input blocker off.
//  - Out (<Out>d__13): blocker on, outAnimationClip (PopupFromAlphaToneOut), EndBlur, blocker off, onClosed.
//  - The Window RawImage is the Mask graphic with AS_UI/SpriteAlphaTone(beta) (material BasicPopupTransition); the Mask makes
//    uGUI enable UNITY_UI_ALPHACLIP, so only the dots that pass are written to the stencil: the content appears through a
//    halftone dissolve.
//  - Blur: FullScreenBlurNew on the topmost camera below the popup camera; the popup camera clears depth only meanwhile.
// The clips are sampled with AnimationClip.SampleAnimation, which evaluates the same curves the PlayableGraph would.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.UI;

public static class UiCams
{
    static Camera screenCam, popupCam;
    // The screen camera (song select / deck screens). Depth 0, solid black.
    public static Camera Screen
    {
        get
        {
            if (screenCam != null) return screenCam;
            screenCam = NewCam("UiScreenCamera", 0, CameraClearFlags.SolidColor);
            return screenCam;
        }
    }
    // The popup camera (BasicPopupFrame/Camera: depth 50, clear flags 3 = Depth, orthographic).
    public static Camera Popup
    {
        get
        {
            if (popupCam != null) return popupCam;
            popupCam = NewCam("UiPopupCamera", 50, CameraClearFlags.Depth);
            return popupCam;
        }
    }
    // the popup camera if one exists, never a new one (a popup destroyed with its scene must not create one while unloading)
    public static Camera PopupIfAny { get { return popupCam; } }
    static Camera NewCam(string name, float depth, CameraClearFlags clear)
    {
        var c = new GameObject(name).AddComponent<Camera>();
        c.depth = depth; c.clearFlags = clear; c.backgroundColor = Color.black; c.orthographic = true;
        c.cullingMask = 1 << 5; c.nearClipPlane = 0.3f; c.farClipPlane = 1000f; c.allowHDR = false; c.allowMSAA = false;
        return c;
    }
}

// Port of LLAS.FullScreenBlurNew (OnRenderImage 0x28DC770, Blur 0x28DC548) with the kernel of FullScreenBlurManager
// (CalculateOneDimensionalKernel 0x28DAE6C: w[i] = 0.039894227 * exp(-i^2 / 200), i = -r..r, normalized; r = 2 low / 5 high).
public class UiFullScreenBlur : MonoBehaviour
{
    public float blurSpreadSize = 2f, downSampleRate = 0.5f;
    public int quality = 1;                       // 1 = low (5 taps, passes 2/3), otherwise high (11 taps, passes 0/1)
    public Color blurColor = new Color(0.502f, 0.502f, 0.502f, 1f);
    Material mat;

    public void Init(float spread, int q, float down, Color col)
    {
        blurSpreadSize = spread; quality = q; downSampleRate = down; blurColor = col;
        mat = new Material(Shader.Find("AS_UI/GaussianBlur"));
        int r = quality == 1 ? 2 : 5;
        var k = new float[11]; float sum = 0;
        for (int i = -r; i <= r; i++) { k[i + r] = 0.039894227f * Mathf.Exp(-(i * i) / 200f); sum += k[i + r]; }
        for (int i = 0; i <= 2 * r; i++) k[i] /= sum;
        mat.SetFloatArray("_GaussianKernel", k);
        mat.SetColor("_BlurColor", blurColor);
    }

    void OnRenderImage(RenderTexture src, RenderTexture dst)
    {
        if (mat == null || src == null) { Graphics.Blit(src, dst); return; }
        var tmp = RenderTexture.GetTemporary((int)(UnityEngine.Screen.width * downSampleRate), (int)(UnityEngine.Screen.height * downSampleRate), 0, RenderTextureFormat.ARGB32);
        Graphics.Blit(src, tmp);
        mat.SetFloat("_SampleSize", blurSpreadSize * 0.5f);
        if (blurSpreadSize == 0) Graphics.Blit(tmp, dst);
        else
        {
            var t = RenderTexture.GetTemporary(tmp.width, tmp.height, 0, RenderTextureFormat.ARGB32);
            int p = quality == 1 ? 2 : 0;
            Graphics.Blit(tmp, t, mat, p);
            Graphics.Blit(t, dst, mat, p + 1);
            RenderTexture.ReleaseTemporary(t);
        }
        RenderTexture.ReleaseTemporary(tmp);
    }

    void OnDestroy() { if (mat != null) Destroy(mat); }
}

public class UiPopup : MonoBehaviour
{
    public UiTree frame;
    public bool blurBackground = true;
    public bool IsTransitioning { get; private set; }
    GameObject blocker; RawImage window; UiFullScreenBlur blur; Camera blurCam; CameraClearFlags cachedClear;
    static Material toneMat;

    // Builds a BasicPopupFrame on its own canvas. blur = IsBlurBackground (the MV pause popup turns it off).
    public static UiPopup Create(string name, int sortOrder, bool blur, out UiTree tree)
    {
        var frameJson = UiBuilder.LoadScreen("BasicPopupFrame"); tree = null;
        if (frameJson == null) return null;
        var cam = blur ? UiCams.Popup : null;
        var c = UiBuilder.MakeCanvas(name, sortOrder, frameJson.O("canvas"), cam);
        tree = UiBuilder.Build(frameJson, c.transform);
        var camNode = tree.Find("Camera"); if (camNode != null) camNode.SetActive(false);     // our popup camera replaces it
        var p = c.gameObject.AddComponent<UiPopup>();
        p.frame = tree; p.blurBackground = blur;
        p.Setup();
        return p;
    }

    void Setup()
    {
        // SceneTransitionAnimatorTrigger plays its clips through a PlayableGraph on this Animator; we sample the clips ourselves,
        // so the Animator must not evaluate (its default pose would overwrite the sampled Window alpha every frame).
        var ra = frame.root.GetComponent<Animator>();
        if (ra != null) ra.enabled = false;
        var w = frame.Find("UICanvas/Window") ?? frame.Find("Window");
        window = w != null ? w.GetComponent<RawImage>() : null;
        if (window != null)
        {
            window.material = ToneMaterial();
            window.color = new Color(1, 1, 1, 0);
        }
        blocker = frame.Find("SystemInputBlocker");
        if (blocker != null && blocker.GetComponent<Graphic>() == null) { var im = blocker.AddComponent<Image>(); im.color = Color.clear; }
    }

    static Material ToneMaterial()
    {
        if (toneMat != null) return toneMat;
        toneMat = new Material(Shader.Find("AS_UI/SpriteAlphaTone(beta)")) { name = "BasicPopupTransition" };
        var tex = Path.Combine(UiBuilder.ExportDir, "textures");
        toneMat.SetTexture("_DotTex", UiBuilder.LoadTexture(Path.Combine(tex, "ToneDot3.png")));
        toneMat.SetTextureScale("_DotTex", new Vector2(20, 20));
        toneMat.SetTexture("_FadeTex", UiBuilder.LoadTexture(Path.Combine(tex, "ToneFade1.png")));
        toneMat.SetFloat("_Angle", 45); toneMat.SetFloat("_CutoffContlast", 1);
        return toneMat;
    }

    public void Open(Action onOpened = null) { StartCoroutine(In(onOpened)); }
    public void Close(Action onClosed = null) { if (!closing) StartCoroutine(Out(onClosed)); }
    bool closing;

    IEnumerator In(Action done)
    {
        IsTransitioning = true; if (blocker != null) blocker.SetActive(true);
        if (blurBackground) StartBlur();
        yield return Play("PopupFromAlphaToneIn");
        if (blocker != null) blocker.SetActive(false);
        IsTransitioning = false;
        if (done != null) done();
    }

    IEnumerator Out(Action done)
    {
        closing = true; IsTransitioning = true; if (blocker != null) blocker.SetActive(true);
        yield return Play("PopupFromAlphaToneOut");
        EndBlur();
        if (blocker != null) blocker.SetActive(false);
        IsTransitioning = false;
        Destroy(gameObject);
        if (done != null) done();
    }

    IEnumerator Play(string clipName)
    {
        var clip = UiBuilder.TriggerClip(clipName);
        if (clip == null || frame.root == null) { Debug.LogWarning("[UI] no clip " + clipName); yield break; }
        float t = 0;
        while (true)
        {
            clip.SampleAnimation(frame.root, Mathf.Min(t, clip.length));
            // the Animator path calls Graphic.OnDidApplyAnimationProperties (vertices dirty); SampleAnimation does not
            foreach (var g in frame.root.GetComponentsInChildren<Graphic>(true)) g.SetVerticesDirty();
            if (t >= clip.length) break;
            yield return null;
            t += Time.unscaledDeltaTime;
        }
    }

    // FullScreenBlurManager.StartBlur 0x28DB3E0 / FindBlurCamera 0x28DBB4C / EndBlur 0x28DB114
    void StartBlur()
    {
        var front = UiCams.Popup;
        cachedClear = front.clearFlags; front.clearFlags = CameraClearFlags.Depth; clearSaved = true;
        Camera best = null;
        foreach (var c in FindObjectsByType<Camera>(FindObjectsSortMode.InstanceID))
            if (c != null && c.enabled && c.targetTexture == null && c.gameObject.activeInHierarchy && c.depth < front.depth && (best == null || c.depth > best.depth))
                best = c;
        if (best == null) return;
        var par = frame.Script(frame.root, "FullScreenBlurParameter"); var raw = par != null ? par.O("raw") : null;
        var bc = raw != null ? raw.O("blurColor") : null;
        blurCam = best;
        blur = best.gameObject.AddComponent<UiFullScreenBlur>();
        blur.Init(raw != null ? (float)raw.N("blurSpreadSize", 2) : 2f, raw != null ? (int)raw.N("quality", 1) : 1,
                  raw != null ? (float)raw.N("downSampleRate", 0.5) : 0.5f,
                  bc != null ? new Color((float)bc.N("r"), (float)bc.N("g"), (float)bc.N("b"), (float)bc.N("a", 1)) : new Color(0.502f, 0.502f, 0.502f, 1));
    }

    void EndBlur()
    {
        // only what StartBlur changed, on the camera that still exists (OnDestroy also runs during a scene unload)
        var pc = UiCams.PopupIfAny;
        if (clearSaved && pc != null) pc.clearFlags = cachedClear;
        clearSaved = false;
        if (blur != null) { blur.enabled = false; Destroy(blur); blur = null; }
    }
    bool clearSaved;

    // CUSTOM: whether any BasicPopupFrame popup is on screen (settings, filter, deck pickers, messages, downloads, live detail,
    // the MV pause menu), for keys that belong to the screen below (Space on the 2D song player)
    static readonly HashSet<UiPopup> open = new HashSet<UiPopup>();
    public static bool AnyOpen { get { open.RemoveWhere(p => p == null); return open.Count > 0; } }
    void Awake() { open.Add(this); }

    void OnDestroy() { open.Remove(this); EndBlur(); }
}
