using System.Globalization;
using System.IO;
using UnityEngine;

// The arcade's frame post chain with the arcade stage (switch -arcstage, attached by ArcStageModel; PostFX.OnPostRender runs it on
// the camera's colour before its own DOF / bloom / flares; without the switch nothing changes). Trace: notes/arcade_stage/README.md
// "Post", shaders: ArcStagePost.shader.
// Render device setup FUN_140118560 (render targets offscreen64 RGBA16F 1920 x 1080, offscreen64Bloom, offscreen_diffusion) and
// frame FUN_140119d70 (filter queue keys 0x080b bloom, DOF (FUN_1403041a0), 0x180b diffusion, 0x1c0b colour correction); the
// screen copy reads the last enabled stage's target (FUN_140178300: hsl, else diffusion, else bloom, else the scene).
//   bloom (bl::gfx::Bloom FUN_1402ea830 / FUN_1402eab10 / FUN_1402eb790): always on (+8 = 1; DAT_140b4d240 switches bloom and
//     diffusion off, only -highquality writes it and that writes 0); 4 levels, HDR targets, no blur_radial, no tonemap:
//     luminance_diff (blightness = DAT_140850118 = (0.6, 1.001)) into a full-size target, per level downsample2 -> gaus_x_5 ->
//     gaus_y_5 at the previous size / 4 (sizes: width >> 2 per level), add5 = scene + the 4 levels.
//   diffusion (FUN_1403084d0, half size): downsample2 -> diffusion_pass1 -> diffusion_pass2 -> diffusion_pass3 (scene + blur);
//     textureStep = step / full size (FUN_140308b20), weightTable[i] = exp(-0.5 (i / 3.5)^2), diffusionParam = (colour, w),
//     diffusionParam2.x = power (FUN_140308c70). Values: device defaults (FUN_140118560 / FUN_14011a6b0: step 3, colour
//     DAT_14085009c = white, w 0.3; ctor FUN_140308440 power 2), live start FUN_14013e830 w 0.4, then the stage's lgt
//     diffusionData when it has one (FUN_14025f570: step, w, power, colour; st104: 3, 0.3, 3, white).
//   colour correction (hsl_color, FUN_140308d80 / FUN_140308f70): on only when the lgt's colorCorrectionData is not all 1.0
//     (FUN_14025f570); st104's is (1, 1, 1, 1, 1): off, not ported.
// Hooked on 1430 (README "Post"): wiring luminance <- scene, level downsample <- previous level, add5 <- scene + the 4 levels,
// diffusion downsample <- the bloom output, pass3 <- (bloom output, pass2), screen copy <- the diffusion output; every post
// sampler is linear clamp; order bloom, DOF, diffusion, colour correction (PostFX: Bloom, its DOF composite, Diffusion).
public static class ArcStagePost
{
    [System.Serializable] class PostRec { public float[] diffusion, cc; }
    [System.Serializable] class StageFile { public PostRec post; }

    public static bool On { get; private set; }
    static float step = 3f, w = 0.4f, power = 2f; static Color col = Color.white;
    static Material mat;
    static readonly Vector4 Bright = new Vector4(0.6f, 1.001f, 0f, 0f);   // DAT_140850118 (0.6, 1.0010, 0, 0)
    static readonly Vector4[] Weights = new Vector4[8];
    static readonly bool Disabled = ArcDance.Arg("-arcstagenopost") != null;   // test switch
    const int PLum = 0, PDown = 1, PGx = 2, PGy = 3, PAdd = 4, PD1 = 5, PD2 = 6, PD3 = 7, PDof = 8, PLumMask = 9, PDownW = 10;

    static ArcStagePost()
    {
        // FUN_1403084d0: weightTable[i].x = expf(powf(i / 3.5, 2) * -0.5), i = 0..7
        for (int i = 0; i < 8; i++) Weights[i] = new Vector4((float)System.Math.Exp((float)System.Math.Pow(i / 3.5f, 2.0) * -0.5f), 0, 0, 0);
    }

    public static void Attach(string dir)
    {
        On = false;
        if (Disabled) return;
        var sh = Resources.Load<Shader>("Shaders/ArcStagePost");
        if (sh == null || !sh.isSupported) { Debug.LogError("[ARCSTAGE] post shader missing or unsupported: no arcade post"); return; }
        if (mat == null) mat = new Material(sh) { hideFlags = HideFlags.DontSave };
        // the live start's values, then the stage's diffusionData (an export without the post block: the live-start values)
        step = 3f; w = 0.4f; power = 2f; col = Color.white;
        var sf = JsonUtility.FromJson<StageFile>(File.ReadAllText(Path.Combine(dir, "arcstage.json")));
        var d = sf.post != null ? sf.post.diffusion : null;
        if (d != null && d.Length >= 7) { step = d[0]; w = d[1]; power = d[2]; col = new Color(d[3], d[4], d[5], d[6]); }
        bool cc = sf.post != null && sf.post.cc != null && sf.post.cc.Length >= 5 && System.Array.Exists(sf.post.cc, x => x != 1f);
        if (cc) Debug.LogWarning("[ARCSTAGE] post: the stage's colour correction is on (hsl_color), not ported");
        On = true;
        Debug.Log(string.Format(CultureInfo.InvariantCulture, "[ARCSTAGE] post: bloom (0.6, 1.001, 4 levels), diffusion step {0} w {1} power {2} colour {3}{4}",
            step, w, power, ColorUtility.ToHtmlStringRGBA(col), sf.post == null ? " (no post block in arcstage.json: live-start defaults)" : ""));
    }

    public static void Detach() { On = false; }

    // diag (-arcstagepostdump <s,s,..> <dir>): on the first frame at or after each song time, the chain's targets as raw float
    // RGBA (int width, int height, then w * h * 4 floats, bottom row first) <dir>/post_<t>_<stage>.bin: scene (the camera
    // colour), lum, add5, diff, result (PostFX's composite, what is presented); compared with the arcade's D3D11 targets
    static readonly float[] DumpAt = ParseTimes(ArcDance.Arg("-arcstagepostdump"));
    static string dumpDir; static int dumpNext; public static string DumpTag;
    public static string DumpPath(string stage) { return DumpTag == null ? null : Path.Combine(dumpDir, "post_" + DumpTag + "_" + stage + ".bin"); }   // PostFX: its bloom prefilter in the same dump
    static float[] ParseTimes(string s)
    {
        if (string.IsNullOrEmpty(s)) return new float[0];
        var a = CmdArgs.All; int i = System.Array.IndexOf(a, "-arcstagepostdump"); dumpDir = i + 2 < a.Length ? a[i + 2] : ".";
        return System.Array.ConvertAll(s.Split(','), x => float.Parse(x, CultureInfo.InvariantCulture));
    }
    public static void Dump(RenderTexture rt, string stage)
    {
        if (DumpTag == null || rt == null) return;
        var prev = RenderTexture.active; RenderTexture.active = rt;
        var t = new Texture2D(rt.width, rt.height, TextureFormat.RGBAFloat, false);
        t.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0); RenderTexture.active = prev;
        var px = t.GetRawTextureData(); Object.Destroy(t);
        using (var f = File.Create(Path.Combine(dumpDir, "post_" + DumpTag + "_" + stage + ".bin"))) { var bw = new BinaryWriter(f); bw.Write(rt.width); bw.Write(rt.height); bw.Write(px); }
        Debug.Log(string.Format(CultureInfo.InvariantCulture, "[ARCSTAGE] postdump {0} {1} {2}x{3} {4} t {5:F4}", DumpTag, stage, rt.width, rt.height, rt.format, MvPlayer.TraceTime));
    }

    // hooked targets (1430, 35 s): luminance and the 4 levels R16G16B16A16_FLOAT, the add5 output and every diffusion target
    // B8G8R8A8_UNORM (so the bloom output is clamped to 0..1)
    static RenderTexture Rt(int x, int y, bool ldr = false)
    {
        var r = RenderTexture.GetTemporary(Mathf.Max(1, x), Mathf.Max(1, y), 0, ldr ? RenderTextureFormat.ARGB32 : RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
        r.filterMode = FilterMode.Bilinear; r.wrapMode = TextureWrapMode.Clamp; return r;
    }
    static void Pass(RenderTexture src, RenderTexture dst, int p)
    {
        mat.SetVector("_TgtRcp", new Vector4(1f / dst.width, 1f / dst.height, 0, 0));
        Graphics.Blit(src, dst, mat, p);
    }

    // The arcade's post targets are a fixed 1920 x 1080 whatever the window (device setup FUN_140118560; hooked on st017 / 90001
    // 2026-12-02: scene, luminance, add5, the diffusion input and output 1920 x 1080, levels 480 x 270 .. 7 x 4, diffusion passes
    // 960 x 540, textureStep 3 / 1920 in every case; notes/arcade_stage/post_st017/README.md). Every blur of the chain is sized
    // in those texels, so the port runs its blurs at that reference size (1080 lines, width by the aspect) and only the
    // composites (add5, the DOF blend, diffusion_pass3) at the render size. Before, the blurs followed the render size: at the
    // remaster default (SSAA 2) the halos were 3/4 of the arcade's width, on a 1440p screen with SSAA 4 about 1/5, and in the
    // 720p test players 1.5 times.
    const int RefH = 1080;
    static int RefW(int w, int h) { return Mathf.Max(1, (int)System.Math.Round((double)w * RefH / h)); }
    // src at the reference size: 2:1 bilinear (2 x 2 box) halvings while more than twice as big, then one bilinear blit (also up,
    // from a render below 1080 lines); null when src already has it (the caller then reads src itself)
    static RenderTexture Reduce(RenderTexture src, int rw, int rh)
    {
        if (src.width == rw && src.height == rh) return null;
        RenderTexture cur = src, tmp = null;
        while (cur.height > 2 * rh)
        {
            var half = RenderTexture.GetTemporary(Mathf.Max(1, cur.width / 2), Mathf.Max(1, cur.height / 2), 0, src.format, RenderTextureReadWrite.Linear);
            half.filterMode = FilterMode.Bilinear; half.wrapMode = TextureWrapMode.Clamp;
            Graphics.Blit(cur, half);
            if (tmp != null) RenderTexture.ReleaseTemporary(tmp);
            cur = tmp = half;
        }
        var o = RenderTexture.GetTemporary(rw, rh, 0, src.format, RenderTextureReadWrite.Linear);
        o.filterMode = FilterMode.Bilinear; o.wrapMode = TextureWrapMode.Clamp;
        Graphics.Blit(cur, o);
        if (tmp != null) RenderTexture.ReleaseTemporary(tmp);
        return o;
    }

    // the arcade's bloom on the scene colour; returns a temporary the caller releases (null: off). PostFX runs its DOF on this
    // output and then Diffusion (the arcade's order bloom, DOF, diffusion, FUN_140119d70)
    // CUSTOM glow false (Look > Glow off, PostFX.GlowOn): no bloom; the scene goes into the same 8-bit target add5 writes (add5
    // with no levels: the arcade frame's clamp to 0..1 stays), so DOF and the plain screen copy after it see the arcade's range
    public static RenderTexture Bloom(RenderTexture scene, bool glow = true)
    {
        if (!On || mat == null || scene == null) return null;
        DumpTag = null;
        if (dumpNext < DumpAt.Length && MvPlayer.TraceTime >= DumpAt[dumpNext] - 0.001) { DumpTag = DumpAt[dumpNext].ToString("F3", CultureInfo.InvariantCulture); dumpNext++; }
        if (glow) return BloomChain(scene);
        Dump(scene, "scene");
        var o = Rt(scene.width, scene.height, true);
        Graphics.Blit(scene, o);
        Dump(o, "add5");
        return o;
    }

    // CUSTOM (SifArcLights, SIFAS stages with Stage lights > Arcade): the same bloom (luminance_diff, 4 levels, add5) on a SIFAS
    // frame, without the arcade stage, fed only where a stage light drew (lights: SifArcLights' own target of the lights' arcade
    // emission and beams; luminance_diff x saturate(its luma)); PostFX runs the SIFAS post on its output. -arcstagepostdump works
    // here too. Returns a temporary the caller releases (null: no material or no light target).
    // add5 goes into a target of the scene's own format here, not the arcade's 8-bit one: the SIFAS post after it (its bloom,
    // DOF, uber) reads an HDR frame (PostFX: RGB111110Float). The 8-bit add5 clamped every channel first (12-03, bg0038 / 12128
    // at 95 s, -arcstagepostdump scene: the floor LED lines (1.7, 2.2, 1.7) became (1, 1, 1), white lines without the SIFAS
    // bloom's green; the same clamp took bg0020's purple haze round the floor neon).
    public static RenderTexture LightBloom(RenderTexture scene, Texture lights)
    {
        if (mat == null || scene == null || lights == null) return null;
        DumpTag = null;
        if (dumpNext < DumpAt.Length && MvPlayer.TraceTime >= DumpAt[dumpNext] - 0.001) { DumpTag = DumpAt[dumpNext].ToString("F3", CultureInfo.InvariantCulture); dumpNext++; }
        mat.SetTexture("_LightTex", lights);
        return BloomChain(scene, PLumMask, false);
    }

    // the post material without the arcade stage (SifArcLights); false when the shader is missing
    public static bool LoadMat()
    {
        if (mat != null) return true;
        var sh = Resources.Load<Shader>("Shaders/ArcStagePost");
        if (sh == null || !sh.isSupported) return false;
        mat = new Material(sh) { hideFlags = HideFlags.DontSave };
        return true;
    }

    // ldrOut: add5 into the arcade's 8-bit target (the arcade stage); false: the scene's own format (LightBloom)
    static RenderTexture BloomChain(RenderTexture scene, int lumPass = PLum, bool ldrOut = true)
    {
        int W = scene.width, H = scene.height, rw = RefW(W, H), rh = RefH;
        Dump(scene, "scene");
        // --- bloom (luminance_diff at the reference size, as the arcade's full-size 1920 x 1080 target)
        var lum = Rt(rw, rh);
        mat.SetVector("_Bright", Bright);
        var red = Reduce(scene, rw, rh);
        Pass(red != null ? red : scene, lum, lumPass);
        if (red != null) RenderTexture.ReleaseTemporary(red);
        Dump(lum, "lum");
        var lv = new RenderTexture[4];
        RenderTexture prev = lum; int lw = rw, lh = rh;
        for (int k = 0; k < 4; k++)
        {
            lw >>= 2; lh >>= 2;
            var a = Rt(lw, lh); Pass(prev, a, PDown);
            var b = Rt(lw, lh); Pass(a, b, PGx);
            var c = Rt(lw, lh); Pass(b, c, PGy);
            RenderTexture.ReleaseTemporary(a); RenderTexture.ReleaseTemporary(b);
            lv[k] = c; prev = c;
        }
        RenderTexture bloom;
        if (ldrOut) bloom = Rt(W, H, true);
        else { bloom = RenderTexture.GetTemporary(W, H, 0, scene.format, RenderTextureReadWrite.Linear); bloom.filterMode = FilterMode.Bilinear; bloom.wrapMode = TextureWrapMode.Clamp; }
        mat.SetTexture("_L0", lv[0]); mat.SetTexture("_L1", lv[1]); mat.SetTexture("_L2", lv[2]); mat.SetTexture("_L3", lv[3]);
        mat.SetFloat("_AddCap", ldrOut ? 0f : 1f);
        mat.SetFloat("_BloomK", PostFX.GlowK);   // CUSTOM Bloom strength: the 4 levels' sum x k (1 = the arcade)
        Pass(scene, bloom, PAdd);
        Dump(bloom, "add5");
        RenderTexture.ReleaseTemporary(lum);
        for (int k = 0; k < 4; k++) RenderTexture.ReleaseTemporary(lv[k]);
        return bloom;
    }

    // the arcade's DOF on the bloom output (FUN_140304750 mode 1, dof_viewpos; hooked on 1430 with the viewer's noDof off:
    // add5 -> downsample2 to width >> 2 (RGBA16F) -> gaus_x_5 -> gaus_y_5, then the composite (add5, blur, depth) into a
    // full-size RGBA16F target that the diffusion reads). No gamma conversion anywhere: the blend is lerp(sharp, blur, near +
    // far) on the stored values. The weights: PostFX's arcade ramps (_DofNearFull .. _DofFarK on its material, the same
    // formula as SifasPost DofBlurWeight, notes/arcade_decomp/DOF_FALLOFF.md). Returns a temporary the caller releases.
    // Also on SIFAS stages under the arcade camera (PostFX: arcFar without the arcade stage): the record's ramps are the arcade's,
    // so the blur they blend in is the arcade's too (night A item 3: the SIFAS DOF pyramid used there before is a 1/8-size box
    // blur, several times wider than this one, and smeared a near member far past the arcade's look; 91370 at 30.5 s)
    // PostFX: whether Dof below can run (not with -arcstagenopost, nor without the shader): else PostFX keeps the SIFAS DOF
    public static bool DofAvailable { get { return !Disabled && LoadMat(); } }
    // _DofK: CUSTOM Look > Depth of field strength (PostFX.DofK on its material, 1 = the arcade's blend)
    static readonly string[] DofParams = { "_Distance", "_DofFarFull", "_DofFarK", "_DofNearFull", "_DofNearStart", "_DofNearK", "_DofK" };
    // weighted (SIFAS stages, PostFX): the blur from the blurred pixels only (pass 10 fragDownW: the SIFAS game's anti-aura rule;
    // the arcade's own stages keep the arcade's blur of the whole frame)
    public static RenderTexture Dof(RenderTexture bloom, Texture depth, Material post, bool weighted = false)
    {
        if (!DofAvailable || bloom == null) return null;
        int W = bloom.width, H = bloom.height, rw = RefW(W, H), rh = RefH;
        foreach (var n in DofParams) mat.SetFloat(n, post.GetFloat(n));
        mat.SetFloat("_DofWeighted", weighted ? 1f : 0f);
        mat.SetTexture("_SceneDepth", depth);
        var red = Reduce(bloom, rw, rh);   // the blur from the reference size (arcade: 1920 -> 480 x 270)
        var a = Rt(rw >> 2, rh >> 2); Pass(red != null ? red : bloom, a, weighted ? PDownW : PDown);
        if (red != null) RenderTexture.ReleaseTemporary(red);
        var b = Rt(rw >> 2, rh >> 2); Pass(a, b, PGx);
        var c = Rt(rw >> 2, rh >> 2); Pass(b, c, PGy);
        RenderTexture.ReleaseTemporary(a); RenderTexture.ReleaseTemporary(b);
        mat.SetTexture("_Blur", c);
        var o = Rt(W, H); Pass(bloom, o, PDof);
        RenderTexture.ReleaseTemporary(c);
        Dump(o, "dof");
        return o;
    }

    // the arcade's diffusion on the given image (the bloom output, after PostFX's DOF); returns a temporary the caller releases
    public static RenderTexture Diffusion(RenderTexture bloom)
    {
        if (!On || mat == null || bloom == null) return null;
        int W = bloom.width, H = bloom.height, rw = RefW(W, H), rh = RefH;
        // --- diffusion (FUN_1403084d0 param 0.5: (short)(width * 0.5) of the reference size; textureStep = step / that size)
        int hw = (int)(rw * 0.5f), hh = (int)(rh * 0.5f);
        var red = Reduce(bloom, rw, rh);
        var ds = Rt(hw, hh, true); Pass(red != null ? red : bloom, ds, PDown);
        if (red != null) RenderTexture.ReleaseTemporary(red);
        mat.SetVector("_Step", new Vector4(step / rw, step / rh, 0, 0));
        mat.SetVectorArray("_W", Weights);
        var p1 = Rt(hw, hh, true); Pass(ds, p1, PD1);
        var p2 = Rt(hw, hh, true); Pass(p1, p2, PD2);
        RenderTexture.ReleaseTemporary(ds); RenderTexture.ReleaseTemporary(p1);
        var outRt = Rt(W, H, true);
        mat.SetTexture("_Blur", p2);
        // CUSTOM Bloom strength: the diffusion's blend weight x k, at most 1 (k = 1: the stage's own weight, untouched)
        float k = PostFX.GlowK, dw = k == 1f ? w : Mathf.Min(w * k, 1f);
        mat.SetVector("_DP", new Vector4(col.r, col.g, col.b, dw));
        mat.SetVector("_DP2", new Vector4(power, 0, 0, 0));
        Pass(bloom, outRt, PD3);
        Dump(outRt, "diff");
        RenderTexture.ReleaseTemporary(p2);
        return outRt;
    }
}
