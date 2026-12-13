using UnityEngine;

// The game's post stack (trimmed PostProcessing v1: DOF, Bloom, 3 classic flares; re/SPEC_lighting_post.md §3).
// Like LiveCoreCamera.SetRenderTextures, the camera renders into its own colour RT plus a separate depth RT
// (the member shaders have no ShadowCaster pass, so _CameraDepthTexture would miss them), and OnPostRender
// composites into an RT that a second, empty camera (PostPresent) puts on screen. Parameters are written each frame by LiveEffects from the timeline.
[RequireComponent(typeof(Camera))]
public class PostFX : MonoBehaviour
{
    public bool bloomOn; public float bloomIntensity, bloomThreshold, bloomSoftKnee, bloomRadius; public bool antiFlicker;
    // ArcCam only (arcFar set by ArcCam; false = the game's lens model): the arcade's far blur, distances in world m. No blur
    // before farStart, rising linearly to farK (blend towards the blurred image) at farFull and beyond; nothing in front of
    // farStart is blurred by the far side. Near side (arcade record 107): full blend nearK at nearFull and closer, falling
    // linearly to none at nearStart (nearFull < nearStart < farStart); nearK 0 = no near blur. The two sides do not overlap
    // (ll3 FUN_140304270 clamps); the blend is the larger of the two.
    public bool arcFar; public float farStart, farFull, farK, nearFull, nearStart, nearK;
    public bool nearSet;   // ArcCam: the near side is switched on (a near cue, not after nearoff / off); only then does far start clamp past near start
    public bool dofOn; public float focusDistance, aperture, focalLength; public int kernelSize; public bool useCameraFov, antiAura;
    public Color[] flareColor = new Color[3]; public Vector2[] flareCenter = new Vector2[3];
    public float[] flareIntensity = new float[3], flareSmoothness = new float[3], flareRoundness = new float[3];
    public bool[] flareRounded = new bool[3];
    // FlareModel.enabled: false in the profile ("Reset", sharedassets35); LiveFlareMixer.PostProcess 0x29288C0 calls
    // LiveCoreCameraPostProcessFlare.SetFlareEnabled(true) 0x2F63C18 every frame it runs and nothing in the MV sets it back.
    public bool flareEnabled;
    public bool disabled;   // -nopost
    // PostProcessingBehaviour.firstRender 0x81: true in .ctor 0x2CD2108, cleared at the end of the first OnPostRender 0x2CD1858.
    bool firstRender = true;
    int lastUber = -1;      // diag: last uber decision, logged on change

    Camera cam; Material mat;
    RenderTexture color, depth, result;
    int allocMsaa; RenderTextureFormat allocFmt;   // what Alloc made the targets with (RenderTexture.format may not echo Default)
    RenderTexture depthResolved; Material resolveMat;   // Msaa > 1 only: single-sample copy of the MSAA depth for DOF
    public static PostFX Instance;
    // the camera's colour / depth targets (SifArcLights draws its light buffer with this depth); null before the first frame
    public static RenderTexture ColorTarget { get { return Instance != null ? Instance.color : null; } }
    public static RenderTexture DepthTarget { get { return Instance != null ? Instance.depth : null; } }
    public static Material Grade;   // remaster PoC final grade (Remaster.cs), applied when presenting and saving
    // CUSTOM lights study prototypes (notes/unity6/LIGHTS_STUDY.md). Levels, cumulative: 0 = the old look, 1 = game scale,
    // 2 = + glow, 3 = + colour. Settings "Glow & colour" (MvSettings.LightLook) offers only 1 (Like the game) and 3 (Vivid) since
    // 2026-11-28 (notes/settings_compare/GLOW_REVIEW.md); 3 is then the game scale + colour without the glow step.
    // Test flags: -lightlook N (all four levels, as before), single parts -postscale 1, -glowk <gain>, -glowrad <add>, -vivid 1.
    //   game scale: DOF blur size from the game's render height (h / Ssaa; the game's formula with the SSAA height gave 1/Ssaa of
    //               the blur) and the 420 px reduced image built by 2x box steps (one bilinear blit from a 4x SSAA frame skipped
    //               most pixels, so small lights fell out of the bloom)
    //   glow:       bloom radius + GlowRadius (one more pyramid level: wider haze) and intensity x GlowGain (the game recording's
    //               highlights spill more light than ours at the game scale; intensity alone over-brightens without the haze)
    //   colour:     final grade (RemasterGrade: vibrance, S-curve, no lift): the recording is more saturated, with deeper darks
    public static int LightLook { get { int a = IntArg("-lightlook", -1); return a >= 0 ? a : MvSettings.LightLook; } }
    public static bool PostScale { get { return IntArg("-postscale", 0) == 1 || LightLook >= 1; } }
    public static float GlowGain { get { float g; return float.TryParse(StrArg("-glowk") ?? "", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out g) && g > 0f ? g : GlowStep ? GlowDefault : 1f; } }
    public const float GlowDefault = 1.25f, GlowRadiusDefault = 1f;
    public static float GlowRadius { get { float g; return float.TryParse(StrArg("-glowrad") ?? "", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out g) ? g : GlowStep ? GlowRadiusDefault : 0f; } }
    public static bool Vivid { get { return IntArg("-vivid", 0) == 1 || LightLook >= 3; } }
    // the glow step: -lightlook 2 / 3 on the command line (the four test levels), never from the settings (Vivid has no glow step)
    static bool GlowStep { get { int a = IntArg("-lightlook", -1); return a >= 2; } }
    // CUSTOM Look > Glow and Depth of field (MvSettings.Glow / DepthOfField, user 12-03, notes/arcade_coverage/blur_setting), read
    // every frame so a change applies at once. Glow off skips the SIFAS bloom (and its reduced image), the arcade stage's bloom and
    // diffusion (ArcStagePost: the scene copied into the arcade's 8-bit target instead of add5, the DOF output is the frame) and
    // SifArcLights' light bloom (and its light target / frame copy); DOF off skips the SIFAS DOF pyramid and the arcade DOF.
    // Flares, the grade and the lights themselves stay. TEST: -glow 0|1 and -dof 0|1 win over the stored values.
    // -glow game|sharp|off (0 = off, 1 = game, as before; 2 = sharp)
    static readonly int GlowArg = ParseGlow(StrArg("-glow")), DofArg = IntArg("-dof", -1);
    static int ParseGlow(string s)
    {
        if (s == null) return -1;
        switch (s.ToLowerInvariant()) { case "0": case "off": return MvSettings.GlowOffMode; case "1": case "on": case "game": return MvSettings.GlowGame; case "2": case "sharp": return MvSettings.GlowSharp; }
        return -1;
    }
    public static int GlowMode { get { return GlowArg >= 0 ? GlowArg : MvSettings.GlowMode; } }
    public static bool GlowOn { get { return GlowMode != MvSettings.GlowOffMode; } }
    // CUSTOM Look > Bloom strength (MvSettings.GlowStrength, user 12-08): the added light of every bloom x GlowK (the SIFAS
    // bloom's intensity below; ArcStagePost: the arcade bloom's add5 levels and the diffusion's weight). 1 = the game, exactly.
    // TEST: -glowstrength <percent> wins over the stored value (not with -originalui).
    static readonly int GlowStrengthArg = IntArg("-glowstrength", -1);
    public static float GlowK { get { return MvSettings.OriginalUi ? 1f : (GlowStrengthArg > 0 ? Mathf.Min(GlowStrengthArg, 300) : MvSettings.GlowStrength) / 100f; } }
    // CUSTOM Look > Glow Sharp: the SIFAS bloom one pyramid level narrower (as -glowrad -1); 0 = the game
    public static float SharpRadius { get { return GlowMode == MvSettings.GlowSharp ? -1f : 0f; } }
    public static bool DofOn { get { return DofArg >= 0 ? DofArg != 0 : MvSettings.DepthOfField; } }
    // CUSTOM Look > Depth of field strength (MvSettings.DofStrength, user 12-08): the blend towards the blurred image x DofK (the
    // SIFAS uber and its arcade-stage composite, ArcStagePost's arcade DOF). 1 = the game, exactly. TEST: -dofstrength <percent>
    // wins (not with -originalui).
    static readonly int DofStrengthArg = IntArg("-dofstrength", -1);
    public static float DofK { get { return MvSettings.OriginalUi ? 1f : (DofStrengthArg > 0 ? Mathf.Min(DofStrengthArg, 100) : MvSettings.DofStrength) / 100f; } }
    static string StrArg(string n) { var a = CmdArgs.All; int i = System.Array.IndexOf(a, n); return i >= 0 && i + 1 < a.Length ? a[i + 1] : null; }
    // remaster PoC HDR bloom: on with -remaster unless -rmhdr 0
    public static readonly bool Hdr = HasArg("-remaster") && !(System.Array.IndexOf(CmdArgs.All, "-rmhdr") >= 0 && IntArg("-rmhdr", 1) == 0);
    static bool HasArg(string n) { return System.Array.IndexOf(CmdArgs.All, n) >= 0; }
    public static int ColorWidth { get { return Instance != null && Instance.color != null ? Instance.color.width : Screen.width; } }
    public static int ColorHeight { get { return Instance != null && Instance.color != null ? Instance.color.height : Mathf.Min(1080, Screen.height); } }

    // Test helper: save the final composited image straight from the result RT (independent of window focus/occlusion,
    // which made ScreenCapture return black frames). Falls back to ScreenCapture when post is disabled.
    public static void Save(string path)
    {
        var p = Instance;
        RenderTexture src = p != null && !p.disabled ? p.result : null, graded = null;
        // the grade first, as when presenting (Present blits through Grade): the composite path used to save the frame ungraded
        if (src != null && Grade != null) { graded = RenderTexture.GetTemporary(src.width, src.height, 0, src.format); Graphics.Blit(src, graded, Grade); src = graded; }
        if (PortSplitScreen.SaveComposite(path, src)) { if (graded != null) RenderTexture.ReleaseTemporary(graded); return; }   // + OverlayCamera (layer 20) on top
        if (src == null) { ScreenCapture.CaptureScreenshot(path); return; }
        var prev = RenderTexture.active; RenderTexture.active = src;
        var tex = new Texture2D(src.width, src.height, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, src.width, src.height), 0, 0); tex.Apply();
        RenderTexture.active = prev;
        if (graded != null) RenderTexture.ReleaseTemporary(graded);
        System.IO.File.WriteAllBytes(path, tex.EncodeToPNG());
        Destroy(tex);
    }
    public static bool rawDebug = System.Array.IndexOf(CmdArgs.All, "-postraw") >= 0;
    // LiveCoreCameraManager.Update3DCameraRenderTextures: antiAliasing = MSAAUtility.GetMSAALevel(needAntiAliasing) = 2 or 1;
    // needAntiAliasing = enableAntiAliasingMode && quality < 21 (max/high 3D); the setting is off by default, -msaa 2 = on.
    static readonly int MsaaArg = IntArg("-msaa", 0);
    public static int Msaa { get { return MsaaArg > 0 ? MsaaArg : MvSettings.MsaaLevel > 1 ? MvSettings.MsaaLevel : (MvSettings.AntiAliasing ? 2 : 1); } }   // GetMSAALevel: AA setting ? 2 : 1; custom 4.4 MsaaLevel 4/8 overrides
    static readonly int SsaaArg = IntArg("-ssaa", 0);
    // custom 4.4: the Resolution setting's supersampling (2..4) when no -ssaa is given; 1 = 1080p or native (MvSettings.Resolution)
    public static int Ssaa { get { return Mathf.Clamp(SsaaArg > 0 ? SsaaArg : (MvSettings.Resolution >= 2 ? MvSettings.Resolution : 1), 1, 4); } }
    static int IntArg(string name, int def) { var a = CmdArgs.All; int i = System.Array.IndexOf(a, name), v; return i >= 0 && i + 1 < a.Length && int.TryParse(a[i + 1], out v) ? v : def; }

    // Presents the composited frame: a camera that draws nothing and runs after the main one.
    class Present : MonoBehaviour
    {
        public PostFX owner;
        Camera self;
        // LiveSplitScreenEffect.UpdateMainCameraStatus: with the main camera disabled its post stack and "Blit to back buffer"
        // do not run, so the stale composite must not be presented either.
        void LateUpdate() { if (self == null) self = GetComponent<Camera>(); bool on = owner == null || owner.cam == null || owner.cam.enabled; if (self.enabled != on) self.enabled = on; }
        void OnRenderImage(RenderTexture src, RenderTexture dst)
        {
            var from = owner != null && !owner.disabled && owner.result != null ? owner.result : src;
            if (Grade != null) Graphics.Blit(from, dst, Grade); else Graphics.Blit(from, dst);
        }
    }
    readonly RenderTexture[] down = new RenderTexture[16], up = new RenderTexture[16];
    readonly Vector4[] flareCols = new Vector4[3], flareCtrs = new Vector4[3], flareSets = new Vector4[3]; readonly float[] flareOn = new float[3];
    readonly RenderTexture[] dofRt = new RenderTexture[5];   // DepthOfFieldComponent.renderTexturesCache
    const int PassDofPrefilter = 3, PassDofBeforeBlur = 4, PassDofPost = 5, PassUber = 6, PassDofComp = 8;

    void Awake()
    {
        cam = GetComponent<Camera>(); Instance = this;
        var sh = Resources.Load<Shader>("Shaders/SifasPost") ?? Shader.Find("Hidden/SifasMV/Post");
        if (sh == null || !sh.isSupported) { Debug.LogError("[POST] shader missing/unsupported"); disabled = true; return; }
        mat = new Material(sh) { hideFlags = HideFlags.DontSave };
        var pgo = new GameObject("PostPresent");
        pgo.transform.SetParent(transform, false);
        var pc = pgo.AddComponent<Camera>();
        pc.cullingMask = 0; pc.clearFlags = CameraClearFlags.Nothing; pc.depth = cam.depth + 1; pc.useOcclusionCulling = false;
        pgo.AddComponent<Present>().owner = this;
    }

    void Alloc()
    {
        // Update3DCameraRenderTextures 0x2F61B18: the 3D render targets are rtH = quality RenderingResolution (1080), capped at
        // Screen.height (AA mode, default off, would take max(rtH, Screen.height)); rtW = Math.Round(aspect * rtH), half-to-even.
        // The game's final "Blit to back buffer" then stretches it to the screen.
        // Enhancement (opt-in, -ssaa N): supersampling. Native screen height x Ssaa (2 = 4 samples per pixel), box-downsampled by the
        // present blit. Unlike MSAA it keeps the plain depth RT that DOF reads and also smooths alpha-tested hair edges.
        int h = Ssaa > 1 ? Screen.height * Ssaa : Mathf.Min(1080, Screen.height);
        if (Ssaa > 1) { int max = SystemInfo.maxTextureSize; h = Mathf.Min(h, max, (int)(max * (float)Screen.height / Screen.width)); }   // custom: both sides within the GPU limit (4x on a 4K+ screen)
        // Without supersampling: the game raises 1080 to the native height with Smooth 3D (needAntiAliasing, 0x2F61B18). That stays
        // for -originalui and a -ssaa given on the command line (the test runs); otherwise the Resolution setting says it (user 12-09:
        // 1080p stays 1080p with any anti-aliasing, Native is the window's height)
        if (Ssaa == 1)
        {
            if (SsaaArg > 0 || MvSettings.OriginalUi) { if (Msaa > 1) h = Mathf.Max(h, Screen.height); }
            else if (MvSettings.Resolution == MvSettings.ResNative) h = Screen.height;
        }
        if (Screen.width <= 0 || Screen.height <= 0) return;   // minimized: keep what there is (or nothing yet)
        int w = (int)System.Math.Round((double)((float)Screen.width / Screen.height * h));
        // LiveCoreCameraManager.Update3DCameraRenderTextures (Ghidra 0x2F61B18): with post effects on, the 3D camera renders
        // into RGB111110Float (format 22) when supported, else Default. HDR keeps lanterns/LEDs above 1.0 so bloom picks them up.
        var fmt = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGB111110Float) ? RenderTextureFormat.RGB111110Float : RenderTextureFormat.ARGBHalf;
        // quality sets 1/2: posteffect 0 -> Default (LDR) beforePost. Not with the arcade stage: the arcade's scene target is
        // RGBA16F and its bloom always runs (ArcStagePost; 12-08: on bg0007_02 / bg0008 songs the LDR target and the skipped
        // post below took the arcade stage's whole bloom / diffusion, e.g. the d106 trim halo on 11008)
        if (!PortQualitySet.Current.PostEffect && !ArcStagePost.On) fmt = RenderTextureFormat.Default;
        if (TestLdr) fmt = RenderTextureFormat.Default;   // TEST: the game's fallback path (no RGB111110Float support)
        // IsCreated: the driver may drop render textures (device reset); they are then made anew. format: ArcStagePost.On is
        // set at the stage attach, after the first frames. Audit 12-05 1.6: the size alone missed a settings change at the same
        // size (Smooth 3D / MSAA level on a screen of 1080 lines or less, the quality set's format), which kept the old targets
        // until the window size changed
        if (color != null && color.width == w && color.height == h && allocMsaa == Msaa && allocFmt == fmt && color.format == fmt && result.useMipMap == (Ssaa > 1)
            && color.IsCreated() && depth.IsCreated() && result.IsCreated()) return;
        Free();
        allocMsaa = Msaa; allocFmt = fmt;
        // Both 3D targets get antiAliasing = MSAAUtility.GetMSAALevel (1 or 2) and bilinear filtering before Create. Unity
        // resolves the multisampled colour when the post effects sample it; the depth is resolved by SifasDepthResolve.
        color = new RenderTexture(w, h, 0, fmt) { name = "MV Color", antiAliasing = Msaa, filterMode = FilterMode.Bilinear };
        result = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32) { name = "MV Result" };
        // custom SSAA: the present Blit samples result once per screen pixel; bilinear alone averages only 2x2 texels (exact at
        // 2x, a single centre texel at 3x, 4 of 16 at 4x). Mipmaps + trilinear make it a box filter (LOD log2(Ssaa)).
        if (Ssaa > 1) { result.useMipMap = true; result.autoGenerateMips = true; result.filterMode = FilterMode.Trilinear; }
        result.Create();
        depth = new RenderTexture(w, h, 24, RenderTextureFormat.Depth) { name = "MV Depth", antiAliasing = Msaa, filterMode = FilterMode.Bilinear };
        // the resolved single-sample depth is only read by the -rtdepth DOF (the default DOF reads _CameraDepthTexture); without
        // it the RFloat copy cost 55-220 MB of VRAM for nothing
        if (Msaa > 1 && RtDepth)
        {
            depth.bindTextureMS = true;
            depthResolved = new RenderTexture(w, h, 0, RenderTextureFormat.RFloat) { name = "MV Depth Resolved", filterMode = FilterMode.Bilinear };
            depthResolved.Create();
            if (resolveMat == null) { var rs = Resources.Load<Shader>("Shaders/SifasDepthResolve"); if (rs != null && rs.isSupported) resolveMat = new Material(rs) { hideFlags = HideFlags.DontSave }; else Debug.LogError("[POST] depth resolve shader missing/unsupported"); }
        }
        color.Create(); depth.Create();
        // Update3DCameraRenderTextures 0x2F61B18 also sets the global _RenderTextureResolution = (rtWidth, rtHeight, 0, 0):
        // rtHeight = quality RenderingResolution (1080 for max/high) capped at Screen.height, rtWidth = Math.Round(aspect*rtHeight)
        // (half-to-even). The member Outline/Main/Depth shaders scale the outline width by rtHeight/_ScreenParams.y, so without it
        // the outlines have zero width.
        int rtH = h, rtW = w;
        Shader.SetGlobalVector("_RenderTextureResolution", new Vector4(rtW, rtH, 0f, 0f));
        Debug.Log("[POST] render targets " + w + "x" + h + " _RenderTextureResolution " + rtW + "x" + rtH);
    }

    void Free()
    {
        // the camera renders into color/depth (SetTargetBuffers): detach it first, else Unity reports "Releasing a render
        // texture which is being used as a camera target" on every MV exit
        if (cam != null) cam.targetTexture = null;
        if (color != null) { color.Release(); Destroy(color); color = null; }
        if (depth != null) { depth.Release(); Destroy(depth); depth = null; }
        if (depthResolved != null) { depthResolved.Release(); Destroy(depthResolved); depthResolved = null; }
        if (result != null) { result.Release(); Destroy(result); result = null; }
    }

    void OnDestroy()
    {
        Free();
        // DontSave materials are never unloaded by Unity: this MV's post materials, and its grade (MvPlayer / Remaster)
        if (mat != null) Destroy(mat);
        if (resolveMat != null) Destroy(resolveMat);
        if (Instance == this) { Instance = null; if (Grade != null) { Destroy(Grade); Grade = null; } }
    }

    // the camera's targets as this frame will render them: SifArcLights.Draw (Camera.onPreCull, before OnPreRender) binds them
    // into its command buffers, so a resize or a device reset must make them anew before that (audit 12-05 1.5: Alloc ran only
    // in OnPreRender and destroyed the targets the buffers had just bound)
    public static void EnsureTargets() { var p = Instance; if (p != null && !p.disabled) p.Alloc(); }

    void OnPreRender()
    {
        if (disabled) return;
        Alloc();
        if (color == null) return;   // minimized before the first frame
        cam.SetTargetBuffers(color.colorBuffer, depth.depthBuffer);
        // arcade materials (ArcMember / ArcFur / ArcEfx ARCCLAMP passes, ArcSifLight.cginc): their values above 1 stay only for
        // the arcade post chain (arcade stage); before the SIFAS post they are clamped to the arcade's on-screen range
        Shader.SetGlobalFloat(ArcHdrId, ArcStagePost.On ? 1f : 0f);
        cam.depthTextureMode |= DepthTextureMode.Depth;   // the game DOF/Uber read _CameraDepthTexture (ShadowCaster passes, queue <= 2500)
    }

    static readonly int ArcHdrId = Shader.PropertyToID("_ArcHdr");
    static readonly bool TestLdr = System.Array.IndexOf(CmdArgs.All, "-testldr") >= 0;   // TEST
    static readonly bool TestNoBloom = System.Array.IndexOf(CmdArgs.All, "-nobloom") >= 0;
    static readonly bool RtDepth = System.Array.IndexOf(CmdArgs.All, "-rtdepth") >= 0;   // TEST: old DOF depth (whole scene depth buffer)
    static readonly bool TestNoDof = System.Array.IndexOf(CmdArgs.All, "-nodof") >= 0;
    public static string DumpNext;   // TEST: raw float dump of the post buffers on the next frame
    static void SaveRaw(RenderTexture rt, string path)
    {
        var prev = RenderTexture.active; RenderTexture.active = rt;
        var t = new Texture2D(rt.width, rt.height, TextureFormat.RGBAFloat, false);
        t.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0); RenderTexture.active = prev;
        var px = t.GetRawTextureData(); Destroy(t);
        using (var f = System.IO.File.Create(path)) { var bw = new System.IO.BinaryWriter(f); bw.Write(rt.width); bw.Write(rt.height); bw.Write(px); }
    }
    public static readonly bool BloomTrace = System.Array.IndexOf(CmdArgs.All, "-bloomtrace") >= 0;   // TEST
    static string MeanOf(RenderTexture rt)
    {
        var prev = RenderTexture.active; RenderTexture.active = rt;
        var t = new Texture2D(rt.width, rt.height, TextureFormat.RGBAFloat, false);
        t.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0); RenderTexture.active = prev;
        var px = t.GetPixels(); Destroy(t); double sum = 0, mx = 0;
        foreach (var c in px) { double v = System.Math.Max(c.r, System.Math.Max(c.g, c.b)); sum += v; if (v > mx) mx = v; }
        return (sum / px.Length).ToString("F4", System.Globalization.CultureInfo.InvariantCulture) + "/" + mx.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
    }
    static readonly bool TestBloomDbg = System.Array.IndexOf(CmdArgs.All, "-bloomdbg") >= 0;
    // TEST: max and mean RGB of a render texture
    static string Probe(RenderTexture rt)
    {
        var prev = RenderTexture.active; RenderTexture.active = rt;
        var t = new Texture2D(rt.width, rt.height, TextureFormat.RGBAFloat, false);
        t.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0); RenderTexture.active = prev;
        var px = t.GetPixels(); Destroy(t);
        float mx = 0; Vector3 sum = Vector3.zero;
        foreach (var c in px) { mx = Mathf.Max(mx, Mathf.Max(c.r, Mathf.Max(c.g, c.b))); sum += new Vector3(c.r, c.g, c.b); }
        sum /= px.Length;
        return rt.width + "x" + rt.height + " max=" + mx.ToString("F3") + " mean=" + sum.ToString("F3");
    }
    void OnPostRender()
    {
        if (disabled || color == null) return;
        int w = color.width, h = color.height;
        // Quality sets 1/2 (posteffect 0): PostProcessingBehaviour disabled (0x2F63744), no afterPost RT; "Blit to back buffer" shows beforePost.
        // Not with the arcade stage: its chain (ArcStagePost) is the arcade's frame and runs whatever the SIFAS stage's set.
        bool sifPost = PortQualitySet.Current.PostEffect;
        if (!sifPost && !ArcStagePost.On) { Graphics.Blit(color, result); return; }
        // Player-only black loading frames (cullingMask 0 until MvPlayer.Reveal): pass through without using up firstRender,
        // so the first visible frame is the game's first OnPostRender.
        if (cam != null && cam.cullingMask == 0) { Graphics.Blit(color, result); return; }
        // arcade stage (-arcstage): the arcade's frame chain (FUN_140119d70: bloom, DOF, diffusion; ArcStagePost). Its bloom runs on
        // the scene first, the DOF below on the bloom output, then the diffusion; the SIFAS bloom and flares stay off (the arcade's
        // chain and its screen copy FUN_140178300 have nothing else). Without the switch Bloom returns null and every pass below
        // reads the camera colour as before.
        // CUSTOM Glow off (GlowOn): the arcade stage's chain keeps its 8-bit frame without bloom / diffusion, no light bloom
        bool glow = GlowOn;
        var arcScene = ArcStagePost.Bloom(color, glow);
        // CUSTOM SIFAS stage with Stage lights > Arcade (SifArcLights): the arcade bloom first, then the SIFAS post below on its
        // output (DOF, SIFAS bloom, flares, uber as without it)
        var lightBloom = arcScene == null && glow && SifArcLights.Active ? ArcStagePost.LightBloom(color, SifArcLights.LightTex) : null;
        var scene = arcScene != null ? arcScene : lightBloom != null ? lightBloom : color;
        bool arcPost = arcScene != null;
        // the arcade camera's DOF (ArcStagePost.Dof) when it can run (audit 12-03: without its shader, or with -arcstagenopost,
        // the SIFAS DOF pyramid below with the record's ramps, as before night A)
        bool useArcDof = arcFar && ArcStagePost.DofAvailable;

        // DepthOfFieldComponent.get_active 0x2CCE500: model.enabled (0x10) && isSupportARGBHalfCache (0x20) && !context.interrupted
        // (0x30); no aperture test. model.enabled = SetDepthOfFieldEnabled 0x2F63A3C(clip processed). ARGBHalf is supported on PC.
        bool dof = dofOn && DofOn;   // CUSTOM Depth of field off: no DOF of either kind
        mat.SetFloat("_DofK", DofK);   // CUSTOM Depth of field strength (ArcStagePost.Dof copies it)
        if (!sifPost && !useArcDof) dof = false;   // posteffect 0 (arcade stage only): no SIFAS DOF; the arcade camera's DOF stays
        // BloomComponent.get_active 0x2CCC96C: model.enabled (0x10) && settings.intensity (0x18) > 0 && !context.interrupted.
        bool bloom = bloomOn && bloomIntensity > 0f && !arcPost && glow;   // CUSTOM Glow off: no bloom
        if (TestNoBloom) bloom = false; if (TestNoDof) dof = false;   // TEST flags
        // DOF depth: _CameraDepthTexture (members have no ShadowCaster, see the class comment), or with -rtdepth the camera's own
        // depth (resolved when multisampled). A multisampled depth cannot be read directly: no DOF on a frame without either.
        Texture sceneDepth = null;
        if (dof)
        {
            var camDepth = Shader.GetGlobalTexture("_CameraDepthTexture");
            if (RtDepth) sceneDepth = depthResolved != null ? (Texture)depthResolved : depth;
            else if (camDepth != null) sceneDepth = camDepth;
            else if (Msaa <= 1) sceneDepth = depth;
            if (sceneDepth == null) dof = false;
        }
        // FlareComponent.get_active 0x2CCF60C: model.enabled (0x10) && !context.interrupted. TryPrepareUberImageEffect<FlareModel>
        // 0x2DA83C4(flare, uber, force = firstRender): if (active || force) { Prepare(uber); return true; } return false.
        bool flare = (flareEnabled || firstRender) && !arcPost;

        // PostProcessingBehaviour.OnPostRender (0x2CD1858): uberMaterial.shaderKeywords = null; if (dof.active || bloom.active)
        // { Blit(source, GetReducedImage(), blitMaterial); useUber = true }; DOF/Bloom Prepare when active; then
        // if (useUber | TryPrepare<Flare>) Blit(source, destination, uber, 0) else Graphics.Blit(source, destination) (no material).
        // Not replicated: on the first frame the game also calls DepthOfField/Bloom.Prepare with inactive models (force);
        // firstRender is kept for the first visible frame (hidden loading frames skip above); only the uber/no-uber choice is kept.
        bool useUber = dof || bloom || flare || Hdr;   // remaster HDR: always composite, for the highlight roll-off
        mat.SetFloat("_RmHdr", Hdr ? 1f : 0f);
        if (useUber != (lastUber == 1))
        {
            lastUber = useUber ? 1 : 0;
            Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[POST] uber={0} t={1:F3} dof={2} bloom={3} flare={4} first={5}",
                useUber ? 1 : 0, MvPlayer.TraceTime, dof ? 1 : 0, bloom ? 1 : 0, flareEnabled ? 1 : 0, firstRender ? 1 : 0));
        }

        // PostProcessingContext.CreateReducedImage (0x2CD22D0): new RenderTexture(Round(aspect*420, AwayFromZero), 420, 0,
        // SupportsRenderTextureFormat(RGB111110Float) ? RGB111110Float : Default); constructor defaults (Bilinear, wrap Repeat).
        RenderTexture reduced = null;
        int rh = 420, rw = (int)System.Math.Round((double)((float)w / h * rh), System.MidpointRounding.AwayFromZero);
        if ((dof && !useArcDof) || bloom)   // the arcade camera's DOF (ArcStagePost.Dof) works on the full scene, not the reduced image
        {
            var rfmt = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGB111110Float) && !TestLdr ? RenderTextureFormat.RGB111110Float : RenderTextureFormat.Default;
            reduced = RenderTexture.GetTemporary(rw, rh, 0, rfmt);
            reduced.filterMode = FilterMode.Bilinear; reduced.wrapMode = TextureWrapMode.Repeat;
            if (PostScale && h > 2 * rh)
            {   // CUSTOM game scale: halve with bilinear (2x2 box) blits until one more blit is at most 2:1, as from the game's frame
                RenderTexture src = scene, tmp = null;
                while (src.height > 2 * rh)
                {
                    var half = RenderTexture.GetTemporary(Mathf.Max(1, src.width / 2), Mathf.Max(1, src.height / 2), 0, rfmt);
                    half.filterMode = FilterMode.Bilinear;
                    Graphics.Blit(src, half);
                    if (tmp != null) RenderTexture.ReleaseTemporary(tmp);
                    src = tmp = half;
                }
                Graphics.Blit(src, reduced);
                if (tmp != null) RenderTexture.ReleaseTemporary(tmp);
            }
            else Graphics.Blit(scene, reduced);
        }

        // --- Depth of field: DepthOfFieldComponent.Prepare (0x2CCE8B4) ---
        if (dof)
        {
            const float filmHeight = 0.024f;
            float f = useCameraFov ? filmHeight * 0.5f / Mathf.Tan(0.5f * cam.fieldOfView * Mathf.Deg2Rad) : focalLength / 1000f;
            float s = Mathf.Max(focusDistance, f);
            float coeff = f * f / (aperture * (s - f) * filmHeight * 2f);
            if (float.IsInfinity(coeff) || float.IsNaN(coeff)) coeff = 1e30f;   // game: +inf (aperture 0 or s <= f) = every pixel fully blurred
            int k = Mathf.Clamp(kernelSize, 0, 3);
            // full-res source height. CUSTOM game scale: the height the game itself would render at, without SSAA (1080 at most,
            // the native height with Smooth 3D, as the targets above); h / Ssaa was the native height, so on a screen above
            // 1080 the blur came out smaller than the game's (25 % at 1440p, 50 % at 4K; guesswork review PX-01). Msaa > 1 is the
            // game's Smooth 3D (needAntiAliasing): Update3DCameraRenderTextures 0x2F61B18 then renders at max(1080 cap, Screen.height)
            // = Screen.height, so Screen.height is the game's own height there, with or without our SSAA (audit A4-M5b, checked)
            int gameH = Ssaa > 1 ? (Msaa > 1 ? Screen.height : Mathf.Min(1080, Screen.height)) : h;
            float maxCoC = Mathf.Min(0.05f, (k * 4f + 6f) / (PostScale ? Mathf.Max(1f, gameH) : h));
            // arcade camera (ArcCam): the record's far start / far full / strength replace the lens model (shader: DofBlurWeight)
            // the exe's own clamps (ll3 FUN_140304270), in its order: near full >= 0.0001, near start > near full, far start >
            // near start, far full > far start (each by 0.0001 m; a hard edge when a cue has full <= start). Strengths are not
            // clamped: the exe's dof_viewpos shader blends sharp x (1 - near - far) + blur x (near + far) as is (notes/arcade_decomp/
            // DOF_FALLOFF.md); _DofFarFull > 0 selects the far ramp in the shader
            float nF = Mathf.Max(nearFull, 1e-4f), nS = Mathf.Max(nearStart, nF + 1e-4f), fS = Mathf.Max(farStart, (arcFar && !nearSet ? 0f : nS) + 1e-4f);   // near side off: no clamp against its stale distances (ArcCam already clamped to the stage default)
            if (arcFar) s = fS;
            mat.SetFloat("_DofFarFull", arcFar ? Mathf.Max(farFull, fS + 1e-4f) : 0f); mat.SetFloat("_DofFarK", arcFar ? Mathf.Max(0f, farK) : 1f);
            // arcade near side: 0 strength = off in the shader
            mat.SetFloat("_DofNearK", arcFar ? Mathf.Max(0f, nearK) : 0f);
            mat.SetFloat("_DofNearFull", nF); mat.SetFloat("_DofNearStart", nS);
            mat.SetFloat("_Distance", s); mat.SetFloat("_LensCoeff", coeff);
            if (BloomTrace) Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[DTRACE] {0:F4} fovV={1:F2} f={2:F5} focus={3:F3} s={4:F3} ap={5:F3} coeff={6:F6} maxCoC={7:F5} h={8} bgCoC40m={9:F5} aura={10} kernel={11} arc={12} far={13:F3}-{14:F3}x{15:F2} near={16:F3}-{17:F3}x{18:F2} frame={19}",
                MvPlayer.TraceTime, cam.fieldOfView, f, focusDistance, s, aperture, coeff, maxCoC, h, (40f - s) * coeff / 40f, antiAura ? 1 : 0, kernelSize, arcFar ? 1 : 0, fS, farFull, farK, nF, nS, nearK, Time.frameCount));
            mat.SetFloat("_MaxCoC", maxCoC); mat.SetFloat("_RcpMaxCoC", 1f / maxCoC);
            if (RtDepth && depthResolved != null && resolveMat != null) { resolveMat.SetTexture("_DepthMS", depth); Graphics.Blit(null, depthResolved, resolveMat, 0); }
            mat.SetTexture("_SceneDepth", sceneDepth);
            if (DumpNext != null) { var dd = RenderTexture.GetTemporary(color.width, color.height, 0, RenderTextureFormat.ARGBFloat); Graphics.Blit(null, dd, mat, 7); SaveRaw(dd, DumpNext + "_depth.bin"); RenderTexture.ReleaseTemporary(dd); }   // TEST
            // CreateRenderTextures (0x2CCF0C0): level i = reduced / (2 << i), ARGBHalf, bilinear, clamp
            // (not with the arcade stage and camera: ArcStagePost.Dof makes its own blur)
            if (!useArcDof)
            {
                for (int i = 0; i <= k + 1; i++)
                {
                    dofRt[i] = RenderTexture.GetTemporary(Mathf.Max(1, rw / (2 << i)), Mathf.Max(1, rh / (2 << i)), 0, RenderTextureFormat.ARGBHalf);
                    dofRt[i].filterMode = FilterMode.Bilinear; dofRt[i].wrapMode = TextureWrapMode.Clamp;
                }
                Graphics.Blit(reduced, dofRt[0], mat, antiAura ? PassDofBeforeBlur : PassDofPrefilter);
                for (int i = 0; i <= k; i++) Graphics.Blit(dofRt[i], dofRt[i + 1], mat, PassDofPost);   // down
                for (int i = k; i >= 0; i--) Graphics.Blit(dofRt[i + 1], dofRt[i], mat, PassDofPost);  // up (overwrite)
                mat.SetTexture("_DofTex", dofRt[0]);
            }
        }
        // arcade stage: the DOF composite on the bloom output (pass 8), then the arcade diffusion; the uber below only finishes
        RenderTexture arcDiff = null;
        if (arcPost)
        {
            RenderTexture dofOut = null;
            if (dof && useArcDof)
            {   // the arcade's own DOF (ArcStagePost.Dof: blur and blend on the stored 8-bit values, as the exe; pass 8 below blurs
                // and blends in linear and went back to sRGB, +1.2 to +3.4 luma over the arcade's DOF on 1430)
                dofOut = ArcStagePost.Dof(scene, sceneDepth, mat);
                dof = false;
            }
            else if (dof)
            {
                dofOut = RenderTexture.GetTemporary(scene.width, scene.height, 0, scene.format, RenderTextureReadWrite.Linear);
                Graphics.Blit(scene, dofOut, mat, PassDofComp);
                dof = false;
            }
            arcDiff = glow ? ArcStagePost.Diffusion(dofOut != null ? dofOut : scene) : null;
            // CUSTOM Glow off: no diffusion; the DOF output (when there is one) is the frame, released as arcDiff below
            if (arcDiff == null && dofOut != null) { arcDiff = dofOut; dofOut = null; }
            if (dofOut != null) RenderTexture.ReleaseTemporary(dofOut);
            if (arcDiff != null) scene = arcDiff;
        }
        // SIFAS stage under the arcade camera: the arcade's DOF (its blur and blend, ArcStagePost.Dof) on the scene, before the
        // SIFAS bloom / flares / uber; the bloom keeps the sharp reduced image, as the uber adds it after its own DOF step
        // (12-08 user "the depth of field is VERY BAD": the arcade blur took the members in focus into the background round them, a
        // glow following every member edge; the blur is now built from the blurred pixels only, as the SIFAS game's own DOF
        // "Before Blur" pass does: ArcStagePost.Dof weighted)
        RenderTexture arcDof = null;
        if (dof && useArcDof && !arcPost)
        {
            arcDof = ArcStagePost.Dof(scene, sceneDepth, mat, true);
            if (arcDof != null) scene = arcDof;
            dof = false;   // no ArcStagePost DOF (its shader missing / unsupported): no DOF, never the uber DOF on a _DofTex not built this frame
        }
        mat.SetFloat("_DofOn", dof ? 1f : 0f);

        // --- Bloom (PostProcessingBehaviour.OnPostRender + BloomComponent.Prepare 0x2CCCA50) ---
        // The game prefilters from PostProcessingContext's reduced image: a plain copy 420 px high
        // (reducedImageHeight), width Round(aspect*420, AwayFromZero) (CreateReducedImage 0x2CD22D0).
        RenderTexture bloomTex = null; int iterations = 0;
        if (bloom)
        {
            int tw = rw / 2, th = rh / 2;
            int maxLevels = 0;   // pyramid depth caps the iterations (BloomComponent.CreateRenderTextures)
            for (int cw = tw, ch = th; maxLevels < 16 && cw >= 3 && ch >= 3; cw /= 2, ch /= 2) maxLevels++;
            float logh = Mathf.Log(th, 2) + bloomRadius + GlowRadius + SharpRadius - 8f;   // GlowRadius, SharpRadius: CUSTOM, 0 = the game
            int loghI = (int)logh;
            iterations = Mathf.Clamp(loghI, 1, maxLevels);
            float sampleScale = 0.5f + logh - loghI;
            float lthresh = Mathf.GammaToLinearSpace(bloomThreshold);   // thresholdLinear, no clamp
            float knee = lthresh * bloomSoftKnee + 1e-5f;
            mat.SetFloat("_Threshold", lthresh);
            Shader.SetGlobalFloat("_ArcSifBloomThr", lthresh); Shader.SetGlobalFloat("_ArcSifBloomKnee", knee);   // CUSTOM: SifArcLights' LED discs keep under the sprite's bloom share (ArcSifLampMesh)
            mat.SetVector("_Curve", new Vector3(lthresh - knee, knee * 2f, 0.25f / knee));
            mat.SetFloat("_SampleScale", sampleScale);
            mat.SetFloat("_PrefilterOffs", antiFlicker ? -0.5f : 0f);
            mat.SetFloat("_AntiFlicker", antiFlicker ? 1f : 0f);   // BloomComponent: ANTI_FLICKER keyword
            var pre = BloomRT(tw, th);
            Graphics.Blit(reduced, pre, mat, 0);
            var last = pre;
            for (int l = 0; l < iterations; l++)
            {
                down[l] = BloomRT(last.width / 2, last.height / 2);
                mat.SetFloat("_FirstDown", l == 0 ? 1f : 0f);   // game: pass 1 for the first level, pass 2 after
                Graphics.Blit(last, down[l], mat, 1);
                last = down[l];
            }
            for (int l = iterations - 2; l >= 0; l--)
            {
                mat.SetTexture("_BaseTex", down[l]);
                up[l] = BloomRT(down[l].width, down[l].height);
                Graphics.Blit(last, up[l], mat, 2);
                last = up[l];
            }
            bloomTex = last;
            if (TestBloomDbg && Time.frameCount % 30 == 0)
            {
                var src = new Texture2D(8, 8, TextureFormat.RGBAFloat, false); var cs = new Color[64];
                for (int q = 0; q < 64; q++) cs[q] = new Color(0.596f, 0.568f, 0.68f, 1f);
                src.SetPixels(cs); src.Apply();
                var dst = RenderTexture.GetTemporary(8, 8, 0, RenderTextureFormat.ARGBFloat);
                Graphics.Blit(src, dst, mat, 0);
                Debug.Log("[BLOOMDBG] unit prefilter(0.596,0.568,0.68) -> " + Probe(dst));
                RenderTexture.ReleaseTemporary(dst); Destroy(src);
            }
            if (ArcStagePost.DumpPath("pre") != null) { SaveRaw(reduced, ArcStagePost.DumpPath("reduced")); SaveRaw(pre, ArcStagePost.DumpPath("pre")); }   // TEST -arcstagepostdump
            if (DumpNext != null) { SaveRaw(color, DumpNext + "_color.bin"); SaveRaw(reduced, DumpNext + "_reduced.bin"); SaveRaw(pre, DumpNext + "_pre.bin"); SaveRaw(bloomTex, DumpNext + "_bloom.bin"); DumpNext = null; }
            if (TestBloomDbg && Time.frameCount % 30 == 0)
            {
                Debug.Log("[BLOOMDBG] mat _Threshold=" + mat.GetFloat("_Threshold") + " _Curve=" + mat.GetVector("_Curve").ToString("F4") + " _PrefilterOffs=" + mat.GetFloat("_PrefilterOffs") + " _AntiFlicker=" + mat.GetFloat("_AntiFlicker")); Debug.Log(string.Format("[BLOOMDBG] thr={0} knee={1} rad={2} int={3} it={4} ss={5} pre={6} d0={7} d1={8} d2={9} out={10} src={11}",
                    bloomThreshold, bloomSoftKnee, bloomRadius, bloomIntensity, iterations, sampleScale,
                    Probe(pre), Probe(down[0]), iterations > 1 ? Probe(down[1]) : "-", iterations > 2 ? Probe(down[2]) : "-", Probe(bloomTex), Probe(reduced)));
            }
            if (BloomTrace) Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[BTRACE] {0:F4} thr={1:F3} knee={2:F3} rad={3:F2} int={4:F3} it={5} af={6} pre={7} out={8}",
                MvPlayer.TraceTime, bloomThreshold, bloomSoftKnee, bloomRadius, bloomIntensity, iterations, antiFlicker ? 1 : 0, MeanOf(pre), MeanOf(bloomTex)));
            RenderTexture.ReleaseTemporary(pre);
            mat.SetTexture("_BloomTex", bloomTex);
            mat.SetVector("_Bloom_Settings", new Vector4(sampleScale, bloomIntensity * GlowGain * GlowK, 1f, 0f));   // GlowGain, GlowK: CUSTOM, 1 = the game
        }
        else { mat.SetVector("_Bloom_Settings", Vector4.zero); Shader.SetGlobalFloat("_ArcSifBloomThr", 1e6f); Shader.SetGlobalFloat("_ArcSifBloomKnee", 0f); }

        // --- Flares (FlareComponent.Prepare 0x2CCF698, only through TryPrepareUberImageEffect: active or first frame) ---
        var cols = flareCols; var ctrs = flareCtrs; var sets = flareSets; var on = flareOn;   // reused (were 4 arrays a frame)
        for (int i = 0; i < 3; i++)
        {
            on[i] = flare && !Mathf.Approximately(flareIntensity[i], 0f) ? 1f : 0f;
            cols[i] = flareColor[i]; ctrs[i] = flareCenter[i];
            sets[i] = new Vector4(flareIntensity[i] * 3f, flareSmoothness[i] * 5f, (1f - flareRoundness[i]) * 6f + flareRoundness[i], flareRounded[i] ? 1f : 0f);
        }
        mat.SetVectorArray("_Flare_Colors", cols); mat.SetVectorArray("_Flare_Centers", ctrs);
        mat.SetVectorArray("_Flare_Settings", sets); mat.SetFloatArray("_FlareOn", on);

        // --- Composite into the afterPost RT (PostPresent shows it) ---
        // OnPostRender 0x2CD1AEC: before the uber blit, EnableKeyword("UNITY_COLORSPACE_GAMMA") when
        // QualitySettings.activeColorSpace != Linear (the uber's gamma->linear in / linear->gamma out).
        mat.SetFloat("_ColorSpaceGamma", QualitySettings.activeColorSpace != ColorSpace.Linear ? 1f : 0f);
        // arcade stage: the screen copy FUN_140178300 is a plain copy of the diffusion output (hooked on 1430: backbuffer = the
        // diffusion target); DOF, bloom and flares are already done or off there, and the uber's gamma -> linear -> sRGB round
        // trip cost 0.1-0.6 luma
        if (rawDebug || !useUber || arcPost) Graphics.Blit(scene, result);   // 0x2CD1B8C: Graphics.Blit(source, destination), no material
        else Graphics.Blit(scene, result, mat, PassUber);         // 0x2CD1B58: Graphics.Blit(source, destination, uber, 0)
        if (arcPost) { ArcStagePost.Dump(result, "result"); ArcStagePost.DumpTag = null; }   // diag -arcstagepostdump
        firstRender = false;                                      // 0x2CD1B98

        if (reduced != null) RenderTexture.ReleaseTemporary(reduced);
        if (arcScene != null) RenderTexture.ReleaseTemporary(arcScene);
        if (lightBloom != null) RenderTexture.ReleaseTemporary(lightBloom);
        if (arcDiff != null) RenderTexture.ReleaseTemporary(arcDiff);
        if (arcDof != null) RenderTexture.ReleaseTemporary(arcDof);
        for (int i = 0; i < dofRt.Length; i++) if (dofRt[i] != null) { RenderTexture.ReleaseTemporary(dofRt[i]); dofRt[i] = null; }
        for (int l = 0; l < 16; l++)
        {
            if (down[l] != null) { RenderTexture.ReleaseTemporary(down[l]); down[l] = null; }
            if (up[l] != null) { RenderTexture.ReleaseTemporary(up[l]); up[l] = null; }
        }
    }

    // Bloom pyramid textures: desktop path is DefaultHDR, Bilinear + Clamp (BloomComponent.CreateRenderTextures)
    static RenderTexture BloomRT(int w, int h)
    {
        // BloomComponent.CreateRenderTextures 0x2CCD564: Application.isMobilePlatform ? Default : DefaultHDR. The game ships only
        // on phones, so Default (8-bit ARGB32); its GLES3 Bloom passes store RGBM (EncodeHDR) and Uber decodes it (SifasPost _Rgbm).
        var r = RenderTexture.GetTemporary(Mathf.Max(1, w), Mathf.Max(1, h), 0, Hdr ? RenderTextureFormat.ARGBHalf : RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);   // remaster HDR: half float, no RGBM banding
        r.filterMode = FilterMode.Bilinear; r.wrapMode = TextureWrapMode.Clamp; return r;
    }
}
