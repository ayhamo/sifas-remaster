using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.Rendering;

// CUSTOM (2026-12-02): SIFAS stage lights in the arcade's look. Setting Look > Stage lights (Game / Arcade), test switch
// -arclights 0|1. Only on a SIFAS stage (not under an arcade stage, ArcStageModel.HidesDonor) with the post effects on.
// Each SIFAS light keeps its placement, colour and timing (the SIFAS ports still drive its transform, material and
// renderer.enabled); only how it is drawn changes, by light type (the GameObject name the SIFAS stage effects use on every
// stage, census notes/arcade_coverage/stage_lights/NOTES.md):
//   beams   *_bilcone (moving-head beams): the SIFAS draw is switched off (Renderer.forceRenderingOff, which the ports never
//           touch) and the quad is drawn with ArcSifShaft.shader, the arcade's spot shaft (light_volume_spot_shaft_billboard)
//           with the arcade head's cone (HeadCone, 7.5 deg) from the SIFAS head along the SIFAS axis and length
//   lamps   the arcade's own lamp objects in place of the SIFAS lamp sprites (ArcSifLampAssets: mesh, textures, material from
//           the arcade stage exports; ArcSifLampMesh.shader, ll3model unlit, blended by the sprite's lit coverage): *_lenz -> st104 move-head
//           lens disc (key 0.502), LED_light* -> st104 LED_Perlite front with its LED dot mask (0.392), LED_panel* stays the SIFAS
//           sprite (a lit surface, not a lamp: see Scan),
//           flash_light* -> st104 bulb (0.502). Each lit core of the SIFAS sprite (a quad of its mesh, the part of its texture at
//           half the core maximum, tex^4 luma) gets the arcade lamp, fitted into the core (round lamps keep their shape, bar
//           lights stretch; a long core takes a row of them) and driven by the sprite's colour, alpha and on / off (LampMesh).
//           The SIFAS sprite is switched off (forceRenderingOff)
//   follow  spotlight_0x (member follow shafts, PortSpotLightShaft, under the member roots): as the beams, the arcade spot shaft,
//           drawn on a quad over the SIFAS cut cone with the light at the cone's apex (FollowShape)
//   pools   fx_spo_are* (floor pools): the arcade has no pool sprite (its SpotProjectionRenderer never draws in play); a head
//           lights the floor through the light prepass, cone profile x the surface colour: ArcSifPool.shader
//           (frame += frame x C x (1 - (r / R)^2)), the SIFAS draw switched off
//   glow    the arcade bloom on the frame (ArcStagePost.LightBloom: luminance_diff (0.6, 1.001), 4 levels of downsample2 /
//           gaus_x_5 / gaus_y_5, add5 into an 8-bit target), before the SIFAS post (its DOF, bloom and flares as before). Fed
//           only where a light drew: the same lamp emission and beam draws go once more into a light target (a command buffer
//           after the transparent queue, with the camera's depth, so members and set pieces hide them as in the frame), and
//           luminance_diff runs on the frame x saturate(that target's luma). Without the mask the whole SIFAS frame above 1
//           bloomed a second time (white halos round hair against bright backdrops, smoke test 10003 at 30 / 60 s).
// Arcade stages render as before (this component is not attached there).
public class SifArcLights : MonoBehaviour
{
    enum Kind { Beam, Lens, Led, Bulb, Follow, Pool }   // no Panel: LED_panel* stays the SIFAS sprite (night A, audit 12-03)
    class Item { public Renderer r; public Mesh mesh, lamp; public Kind kind; public Vector4 box; public float apex, texMean, texPeak, beamR; public Vector4 quadUv; public bool hasQuadUv; public Texture2D prof; }
    static bool Shaft(Kind k) { return k == Kind.Beam || k == Kind.Follow; }
    static bool Lamp(Kind k) { return k == Kind.Lens || k == Kind.Led || k == Kind.Bulb; }

    // the arcade lamp emission keys (motion.pac material tracks pid 10, the value the lamp rows reach; x 10 in ll3model)
    // the arcade head's spot cone: outer = row +0x48 / 2 (FUN_14025d630); 15 deg full on 402 of the 602 scene spot heads of all 33
    // arcade stages (st104's moving heads among them; the rest 10 / 8 / 30 / 5 / 12 / 20 / 0.7), census of show.json type-3 rows.
    // cos from the exe's table cosine (ArcStageSpots.ArcCos: 0.991379, c37.y hooked on 1430), tan for the quad width tan(outer) x L
    const float HeadOuter = 7.5f * 0.017453294f;
    static readonly Vector4 HeadCone = new Vector4(ArcStageSpots.ArcCos(HeadOuter), Mathf.Tan(HeadOuter), 1f - ArcStageSpots.ArcCos(HeadOuter), 0f);   // z = 1 - cos (ArcSifShaft)
    const float KeyLens = 0.5019609928f, KeyLed = 0.3921568692f, KeyBulb = 0.5019609928f;
    // the arcade lamp of each SIFAS lamp type (census in ArcSifLampAssets)
    static ArcSifLampAssets.Asset AssetOf(Kind k)
    {
        switch (k)
        {
            case Kind.Lens: return ArcSifLampAssets.Get("st104", "gk_move_head_lens_001", false, false, KeyLens);
            case Kind.Bulb: return ArcSifLampAssets.Get("st104", "st_decoration_bulb_035_1", true, false, KeyBulb);
            case Kind.Led: return ArcSifLampAssets.FlatDisc(KeyLed);   // user 12-03: a flat lit face over the socket (was st104 gk_led_parlite_001)
        }
        return null;
    }

    public static bool Active { get { return instance != null && instance.isActiveAndEnabled; } }
    static SifArcLights instance;

    // the switch: -arclights 0|1 wins, else the setting
    public static bool On
    {
        get
        {
            var a = CmdArgs.Value("-arclights");
            if (a == "0") return false;
            if (a == "1") return true;
            return MvSettings.ArcLights;
        }
    }
    static readonly bool Diag = CmdArgs.Has("-arclightsdiag");
    static readonly float DiagEvery = float.Parse(CmdArgs.Value("-arclightsdiagevery") ?? "1", CultureInfo.InvariantCulture);   // TEST: seconds between the per-frame diag logs
    // TEST -arclightskeep beam,lens,led,bulb,follow,pool: those kinds keep the SIFAS draw (comparisons)
    // The moving-head beam cone (12-03, item F; user: "game beams are seeable, arcade has none"). The arcade head's 7.5 deg cone
    // on the SIFAS beams put more light on the frame than the SIFAS beams (11001 at 33 s, LDR sum over the frame of shafts on
    // minus shafts off: 2.4 x the SIFAS beams'), but as one smooth wash over 379 k pixels: the beams near the camera spread
    // 2.6 m wide and overlap, so no beam edge reads over the bright SIFAS backdrop (structure, |d - blur 12 px| / d: 0.10 against
    // the SIFAS beams' 0.25). Now the shaft takes the SIFAS beam's own shape and light, read from its texture over the quad
    // (BeamProfile): the cone's far-end half width r = the width of the SIFAS beam's light, and gain = the SIFAS beam's light
    // over the quad / the shaft's. Width: the arcade cone across the shaft at the fraction t of the length is 1 - (x / r t)^2
    // (the exe's (cos - cos outer) / (1 - cos outer) at small angles), equivalent width (light / peak) 4/3 r t; r is the
    // least-squares fit of that to the SIFAS texture's equivalent width row by row (rows weighted by their light), so the shaft's
    // peak is the SIFAS beam's core and a faint wide halo does not widen it. Light: the shaft's mean over its own 2r x L quad of
    // cone x vertex alpha (1 - t) is 1/9 (numerically 0.1110), so gain = 9 x mean x half width / r. The SIFAS beam adds C x C.a
    // x tex x tex.a, the shaft C x C.a x gain x cone x vertex alpha: the same light on the frame, as wide as the SIFAS beam; the
    // shaft stays the arcade's (cone, attenuation, view, soft depth). Two limits (ArcSifShaft): no pixel brighter than the SIFAS
    // texture's brightest texel (cone.w: near the head the shaft would otherwise run up to 9 x mean / peak over the SIFAS core,
    // 2.8 on bg0033's lasers), and at least a pixel wide with its light kept (a laser's cone is 0.04 deg: dots, not a line).
    // The colour, on / off and texture come from the material and the renderer's property block (Draw, CopyBlock).
    // Tried first: the quad's footprint as the cone (atan(half width / L)) with x tan(7.5) / tan(outer) (the arcade cone's
    // light): fine on 11001's wide fan textures, but bg0033's SIFAS beams are thin lasers in a wide quad (tex_grs_lit_so2098:
    // the core a tenth of the quad), and a cone over the whole quad turned every beam near the camera into a white bar and the
    // frame white (12098 at 95 s: band luma 224 against 84 in SIFAS; most of that was two beams SIFAS has off there, by their
    // block's _TintColor alpha 0, which the material alone does not show). Before 12-02 the narrow cone without a gain read as a
    // needle (NOTES.md section 3).
    // TEST -arcshaftouter <deg>|sifas (default sifas: the texture's width)
    static readonly string OuterArg = CmdArgs.Value("-arcshaftouter") ?? "sifas";
    const float ShaftQuadMean = 1f / 9f;
    // TEST (-arclightsdiag log only): |cos| between the SIFAS beam card's normal and the view ray to its centre. 12-03 (item F) the
    // shaft's gain was multiplied by it, for bg0010 / 11009 at 20 s (one litD beam's shaft over the whole frame where the SIFAS card
    // shows nothing); it read the card's stale turn (TurnBillboards below), and one value per beam does not follow a card that runs
    // past the camera. Since item G the shaft is drawn on the card itself (ArcSifShaft), which shows what the SIFAS card shows.
    static float Facing(Item it, Camera c)
    {
        if (it.kind != Kind.Beam) return 1f;
        var M = it.r.localToWorldMatrix;
        var n = M.MultiplyVector(Vector3.forward); var mid = M.MultiplyPoint3x4(new Vector3(it.box.x, 0.5f * (it.box.y + it.box.z), 0f));
        var v = mid - c.transform.position;
        if (n.sqrMagnitude < 1e-12f || v.sqrMagnitude < 1e-12f) return 1f;
        return Mathf.Abs(Vector3.Dot(n.normalized, v.normalized));
    }

    // The AxisBillboards of the SIFAS renderers switched off here. The game turns a billboard in AxisBillboard.OnWillRenderObject
    // (PortStageComponents), which Unity sends only to a renderer it draws; forceRenderingOff takes the renderer out of the
    // camera's draw, so its billboard stopped turning and kept the rotation of the frame it was switched off. The item F facing
    // gain read that stale card (12-03, bg0027 / 10089 at 42 s, -arclightsdiag: each beam's facing constant over the shot, 0.03 -
    // 0.94, litB_05 0.048 with the camera 36 m off its axis; 0.83 - 0.99 once turned), so beams the SIFAS card shows face on were
    // dimmed (bg0027's near-camera wash at 42.5 / 65 s, bg0002's fainter beams), and the lamp units, which take the sprite's
    // matrix, kept a stale turn too. Draw turns them as the game would for this camera (PortStageComponents.OnWillRenderObject),
    // before anything reads the matrices.
    readonly List<LLAS.Components.AxisBillboard.AxisBillboard> billboards = new List<LLAS.Components.AxisBillboard.AxisBillboard>();
    void Hidden(Renderer r)
    {
        var ab = r.GetComponent<LLAS.Components.AxisBillboard.AxisBillboard>();
        if (ab != null && !billboards.Contains(ab)) billboards.Add(ab);
    }
    void TurnBillboards(Camera c)
    {
        foreach (var ab in billboards)
            if (ab != null && ab.isActiveAndEnabled) PortStageComponents.OnWillRenderObject(ab.transform, ab.portCameraTargets, c);
    }

    // TEST (-arclightsdiag): a Coloring lamp's colour C = _TintColor x palette at its first unit's uv1, as ArcSifLampMesh's VS
    // computes it (the palette read back on the CPU), and the first disc's centre on screen
    string DiagColour(Item it)
    {
        try
        {
            var m = it.r.sharedMaterial; bool blk = ReadBlock(it.r);
            var pal = blk && rblk.HasTexture("_PaletteTex") ? rblk.GetTexture("_PaletteTex") : m.HasProperty("_PaletteTex") ? m.GetTexture("_PaletteTex") : null;
            var u1s = new List<Vector2>(); it.lamp.GetUVs(1, u1s); var vs = it.lamp.vertices;
            if (pal == null || u1s.Count == 0) return "-";
            var st = m.GetVector("_ColorIdTex_ST");
            float shift = blk && rblk.HasFloat("_Shift") ? rblk.GetFloat("_Shift") : m.GetFloat("_Shift"), speed = blk && rblk.HasFloat("_Speed") ? rblk.GetFloat("_Speed") : m.GetFloat("_Speed");
            float t = m.IsKeywordEnabled("_AUTO_PLAY_ON") ? Time.time : blk && rblk.HasFloat("_SelfTime") ? rblk.GetFloat("_SelfTime") : m.HasFloat("_SelfTime") ? m.GetFloat("_SelfTime") : 0f;
            float u = (Mathf.Floor((u1s[0].x * st.x + st.z) * 256f) * 0.99609375f + shift + 0.5f) * 0.00390625f, v = -t * speed;
            var rt = RenderTexture.GetTemporary(pal.width, pal.height, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            Graphics.Blit(pal, rt); var prev = RenderTexture.active; RenderTexture.active = rt;
            var tx = new Texture2D(pal.width, pal.height, TextureFormat.RGBAFloat, false, true); tx.ReadPixels(new Rect(0, 0, pal.width, pal.height), 0, 0); tx.Apply(false);
            RenderTexture.active = prev; RenderTexture.ReleaseTemporary(rt);
            var p = tx.GetPixelBilinear(u, v); Destroy(tx);
            var tint = blk && (rblk.HasVector("_TintColor") || rblk.HasColor("_TintColor")) ? (Color)rblk.GetVector("_TintColor") : m.GetColor("_TintColor");
            var w = it.r.localToWorldMatrix.MultiplyPoint3x4(vs[0]);
            return string.Format(CultureInfo.InvariantCulture, "{0} (palette {1} {2}x{3} at {4:F3}, {5:F3}: {6}; tint {7}), first disc vertex viewport {8}", (tint * p).ToString("F3"), pal.name, pal.width, pal.height, u, v, p.ToString("F3"), tint.ToString("F3"), cam.WorldToViewportPoint(w).ToString("F2"));
        }
        catch (System.Exception e) { return "err " + e.Message; }
    }

    // the row profile (BeamProfile) of a moving-head beam: ArcSifShaft lights the cone with it instead of gain x (1 - t)
    static void Prof(Item it, MaterialPropertyBlock b)
    {
        bool use = it.kind == Kind.Beam && it.prof != null && OuterArg == "sifas";
        b.SetFloat("_ArcUseProf", use ? 1f : 0f);
        b.SetFloat("_ArcCard", it.kind == Kind.Beam ? 1f : 0f);   // ArcSifShaft: moving-head beams on the SIFAS card, follow shafts on the arcade quad
        if (use) b.SetTexture("_ArcProfTex", it.prof);
    }

    static void ShaftCone(Item it, out Vector4 cone, out float gain)
    {
        cone = HeadCone; gain = 1f;
        if (it.kind != Kind.Beam) return;   // member follow shafts: their own cut cone (FollowShape), the head cone as before
        float L = Mathf.Max(it.box.z - it.apex, 1e-4f);
        float o = OuterArg == "sifas" ? Mathf.Atan(it.beamR / L) : float.Parse(OuterArg, CultureInfo.InvariantCulture) * 0.017453294f;
        o = Mathf.Clamp(o, 0.01f * 0.017453294f, HeadOuter);
        float so = Mathf.Sin(0.5f * o);
        cone = new Vector4(Mathf.Cos(o), Mathf.Tan(o), 2f * so * so, 0f);   // z = 1 - cos outer without the float cancellation (thin beams)
        gain = it.texMean * it.box.w / (ShaftQuadMean * Mathf.Tan(o) * L);
        if (it.texPeak > 0f) cone.w = it.texPeak;   // ArcSifShaft: no pixel brighter than the SIFAS beam's brightest texel
    }
    static readonly float LedGain = float.Parse(CmdArgs.Value("-arcledgain") ?? "1", CultureInfo.InvariantCulture);
    static readonly HashSet<string> Keep = new HashSet<string>((CmdArgs.Value("-arclightskeep") ?? "").ToLowerInvariant().Split(','));
    static readonly HashSet<int> OnlyIds = new HashSet<int>(System.Array.ConvertAll((CmdArgs.Value("-arcshaftonly") ?? "").Split(new[] { (char)44 }, System.StringSplitOptions.RemoveEmptyEntries), int.Parse));   // TEST -arcshaftonly 3,4: only those items (diag ids) drawn

    readonly List<Item> items = new List<Item>();
    readonly Dictionary<Material, Material> beamMats = new Dictionary<Material, Material>(), poolMats = new Dictionary<Material, Material>();
    readonly Dictionary<KeyValuePair<Material, Kind>, Material> lampMats = new Dictionary<KeyValuePair<Material, Kind>, Material>();
    readonly Dictionary<KeyValuePair<Mesh, Material>, Mesh> lampMeshes = new Dictionary<KeyValuePair<Mesh, Material>, Mesh>();
    readonly Dictionary<Texture, float[]> cores = new Dictionary<Texture, float[]>(), glows = new Dictionary<Texture, float[]>();
    readonly List<Mesh> quads = new List<Mesh>();
    readonly Dictionary<Material, int> synced = new Dictionary<Material, int>();
    MaterialPropertyBlock mpb;
    CommandBuffer cb; RenderTexture lightRt; bool lightReady;
    CommandBuffer cbBg; RenderTexture bgRt;   // the frame before the transparent queue, half size (_ArcBgTex: ArcSifLampMesh's LED cap)
    readonly List<MaterialPropertyBlock> cbProps = new List<MaterialPropertyBlock>();
    // the light target of this frame (null: not drawn this frame); PostFX passes it to ArcStagePost.LightBloom
    public static Texture LightTex { get { return instance != null && instance.lightReady ? instance.lightRt : null; } }
    Camera cam;
    Shader shaftSh, lampSh, poolSh, fixSh;
    float nextDiag;

    // membersRoot: the member follow shafts (PortSpotLightShaft instantiates fx_spo_sha_0N under each member root)
    public static void Attach(GameObject host, Transform stageRoot, Transform membersRoot, Camera cam)
    {
        if (!On || stageRoot == null || cam == null) return;
        if (ArcStageModel.HidesDonor) { Debug.Log("[ARCLIGHTS] off: arcade stage"); return; }
        if (!PortQualitySet.Current.PostEffect) { Debug.Log("[ARCLIGHTS] off: post effects off in this quality set"); return; }
        var sh1 = Resources.Load<Shader>("Shaders/ArcSifShaft"); var sh2 = Resources.Load<Shader>("Shaders/ArcSifLampMesh"); var sh3 = Resources.Load<Shader>("Shaders/ArcSifPool"); var sh4 = Resources.Load<Shader>("Shaders/ArcSifFixture");
        if (sh1 == null || !sh1.isSupported || sh2 == null || !sh2.isSupported || sh3 == null || !sh3.isSupported || sh4 == null || !sh4.isSupported) { Debug.LogError("[ARCLIGHTS] shaders missing or unsupported: off"); return; }
        if (!ArcStagePost.LoadMat()) { Debug.LogError("[ARCLIGHTS] arcade post shader missing: off"); return; }
        // -arclightsdbg 1 .. 7: the shaft program shows 1 its quad (magenta), 2 (cone, att, view), 3 (intensity, vertex alpha,
        // soft depth), 4 nothing, 5 its colour (palette x tint), 6 the SIFAS beam's own output (palette x tint x _MainTex, x alphas),
        // 7 the item id as a colour (frac(id x (0.37, 0.61, 0.83)) + 0.1); alpha 1 (read from the -arcstagepostdump scene)
        Shader.SetGlobalFloat("_ArcSifShaftDbg", float.Parse(CmdArgs.Value("-arclightsdbg") ?? "0", CultureInfo.InvariantCulture));
        var c = host.AddComponent<SifArcLights>();
        c.cam = cam; c.shaftSh = sh1; c.lampSh = sh2; c.poolSh = sh3; c.fixSh = sh4; c.mpb = new MaterialPropertyBlock();
        try { c.Scan(stageRoot, membersRoot); }
        catch (System.Exception e) { Debug.LogWarning("[ARCLIGHTS] scan failed, keeping SIFAS lights (" + e.Message + ")"); Destroy(c); return; }
        c.BuildTailTex(); Shader.SetGlobalFloat("_ArcSifBloomThr", 1e6f); Shader.SetGlobalFloat("_ArcSifBloomKnee", 0f); Shader.SetGlobalFloat("_ArcLightPass", 0f);   // PostFX sets the SIFAS bloom threshold each frame
        foreach (var d in stageRoot.GetComponentsInChildren<LLAS.Scene.Live.Components.LiveCoreStageDisplayCamera>(true))
            if (d.displayCamera != null && d.displayCamera != cam) c.displayCams.Add(d.displayCamera);
        if (c.displayCams.Count > 0) Debug.Log("[ARCLIGHTS] drawn for " + c.displayCams.Count + " stage display camera(s) too");
        instance = c;
        c.cb = new CommandBuffer { name = "SifArcLights light target" };
        cam.AddCommandBuffer(CameraEvent.AfterForwardAlpha, c.cb);
        c.cbBg = new CommandBuffer { name = "SifArcLights background" };
        cam.AddCommandBuffer(CameraEvent.BeforeForwardAlpha, c.cbBg);
        Shader.SetGlobalFloat("_ArcBgOn", 0f);
        Camera.onPreCull += c.Draw;
    }

    static bool Additive(Material m) { return m != null && m.HasProperty("_BlendDst") && Mathf.Approximately(m.GetFloat("_BlendDst"), 1f); }
    static int Family(Material m)   // 0 General, 1 Coloring, 2 FlashLight, -1 other
    {
        if (m == null || m.shader == null) return -1;
        var n = m.shader.name;
        if (n == "AS/General/Transparent" || n == "SifasD3D/AS/General/Transparent") return 0;
        if (n == "AS/Coloring/Transparent" || n == "SifasD3D/AS/Coloring/Transparent") return 1;
        if (n == "AS/FlashLight" || n == "SifasD3D/AS/FlashLight") return 2;
        return -1;
    }

    void Scan(Transform root, Transform membersRoot)
    {
        int[] n = new int[6]; int skipped = 0, noAsset = 0, lampVerts = 0, units = 0, panelsKept = 0, figuresKept = 0;
        var rs = new List<MeshRenderer>(root.GetComponentsInChildren<MeshRenderer>(true));
        if (Diag) Census(root);
        if (membersRoot != null)
            foreach (var r in membersRoot.GetComponentsInChildren<MeshRenderer>(true))
                if (r.gameObject.name.ToLowerInvariant().StartsWith("spotlight_")) rs.Add(r);
        foreach (var r in rs)
        {
            var name = r.gameObject.name.ToLowerInvariant();
            Kind k;
            if (name.EndsWith("_bilcone")) k = Kind.Beam;
            else if (name.EndsWith("_lenz")) k = Kind.Lens;
            // LED_panel* stays the SIFAS sprite (night A 12-02, open item 3 / A7): it is a lit surface (stair and floor strips,
            // window glass, wall panels), not a lamp. The st105 bar light in its lit cores is a 0.7 m stick whose program (grey
            // core x vModifierColor + 1.96 x tint) turns the SIFAS pastel colours white: white bars over the 10005 / 10001
            // stairs (p02) and a white box in the 1000301 window
            else if (name.StartsWith("led_panel")) { panelsKept++; continue; }
            else if (name.StartsWith("led_light")) k = Kind.Led;
            else if (name.StartsWith("flash_light")) k = Kind.Bulb;
            else if (name.StartsWith("spotlight_")) k = Kind.Follow;
            else if (name.StartsWith("fx_spo_are")) k = Kind.Pool;
            else continue;
            if (k == Kind.Beam && !Keep.Contains("fixture"))
                try { AddFixture(r); } catch (System.Exception e) { Debug.LogError("[ARCLIGHTS] fixture " + r.name + ": " + e + ": the SIFAS fixture kept"); }   // the arcade moving head in place of the SIFAS body / handle / base (DrawFixtures)
            if (k == Kind.Lens && OwnedLens(r)) continue;   // a moving head's lens: the arcade head's own lens (DrawFixtures)
            if (Keep.Contains(k.ToString().ToLowerInvariant())) { skipped++; continue; }   // TEST -arclightskeep: this kind stays the SIFAS draw
            var mf = r.GetComponent<MeshFilter>();
            var m = r.sharedMaterial; int fam = Family(m);
            if (mf == null || mf.sharedMesh == null || fam < 0 || !Additive(m) || (Shaft(k) && fam == 2) || ((k == Kind.Follow || k == Kind.Pool) && fam != 0)) { skipped++; continue; }
            var it = new Item { r = r, mesh = mf.sharedMesh, kind = k };
            if (k == Kind.Beam)
            {
                var b = it.mesh.bounds;   // the quad: x centre +- half width, apex at min y, far end at max y (the beam texture's head end)
                it.box = new Vector4(b.center.x, b.min.y, b.max.y, b.extents.x);
                it.apex = b.min.y;
                it.beamR = it.box.w; it.texMean = ShaftQuadMean; it.texPeak = 0f;   // no texture read: the quad's footprint, gain 1
                BeamQuad(it, m);
            }
            else if (k == Kind.Follow && !FollowShape(it)) { skipped++; continue; }
            else if (Lamp(k))
            {
                // CUSTOM (12-08, flower_star_glow): a sprite drawn as a lit figure stays the SIFAS sprite (Figure)
                var ft = m.HasProperty("_MainTex") ? m.GetTexture("_MainTex") : null;
                if (ft != null && Figure(ft)) { figuresKept++; if (Diag) Debug.Log("[ARCLIGHTS] " + r.name + " (" + ft.name + "): a lit figure, not a light: the SIFAS sprite kept"); continue; }
                var a = AssetOf(k);
                if (a == null) { noAsset++; continue; }   // export missing: the SIFAS sprite stays as it is
                var key = new KeyValuePair<Mesh, Material>(it.mesh, m);
                Mesh lm;
                // LED lights: one mesh per renderer, its discs fitted to the stage sockets where the renderer stands (LampMesh, Socket)
                if (k == Kind.Led) { if (!stageGeo) StageGeometry(root, membersRoot); lm = LampMesh(it.mesh, m, a, false, true, ref units, r); if (lm != null) { quads.Add(lm); lampVerts += lm.vertexCount; } }
                else if (!lampMeshes.TryGetValue(key, out lm)) { lm = LampMesh(it.mesh, m, a, false, false, ref units, null); lampMeshes[key] = lm; if (lm != null) lampVerts += lm.vertexCount; }
                if (lm == null) { skipped++; continue; }
                it.lamp = lm;
            }
            r.forceRenderingOff = true; Hidden(r);
            items.Add(it); n[(int)k]++;
        }
        if (fixtures.Count > 0 && HangFlip) MountRays(root, membersRoot);
        Debug.Log(string.Format(CultureInfo.InvariantCulture, "[ARCLIGHTS] on: beams {0} (arcade spot shaft), arcade lamps in place of the SIFAS lamp sprites: lenses {1} (+{4:F2}), LED lights {2} (+{5:F2}), LED panels kept as SIFAS sprites {8}, flash bulbs {3} (+{6:F2}) ({12} lit cores, {13} vertices); follow shafts {10} (arcade spot shaft), floor pools {11} (arcade spot prepass), {7} light-named renderers skipped (other shader / not additive / no lit core), {14} without the arcade export; arcade bloom 0.6 / 1.001, 4 levels",
            n[0], n[1], n[2], n[3], 10f * KeyLens, 10f * KeyLed, 10f * KeyBulb, skipped, panelsKept, 0, n[(int)Kind.Follow], n[(int)Kind.Pool], units, lampVerts, noAsset));
        if (figuresKept > 0) Debug.Log("[ARCLIGHTS] lamp sprites kept as SIFAS sprites (lit figures, not lights): " + figuresKept);
        if (stageGeo) Debug.Log(string.Format(CultureInfo.InvariantCulture, "[ARCLIGHTS] LED sockets: {0} disc(s) fitted to their stage socket, {1} kept at the sprite's glow (socket as wide or wider: {2}; no socket under the centre: {3}; billboard renderers: {4}); stage geometry {5} renderers, {6} triangles",
            sockFit, sockKept[0] + sockKept[1] + sockKept[2], sockKept[0], sockKept[1], sockKept[2], sgRenderers, sgT.Count / 3));
        Debug.Log("[ARCLIGHTS] moving-head fixtures: " + fixtures.Count + " drawn as the arcade st104 moving head (SIFAS body / handle / base off); " + billboards.Count + " AxisBillboards of switched-off renderers turned here");
    }

    // The arcade lamp mesh for one SIFAS lamp sprite mesh (in the sprite's local space, so the SIFAS transform, billboard
    // included, places it). Units: each quad of the sprite mesh (two triangles sharing an edge; a lone triangle alone). Its lit
    // core: the uv rect of the quad (x _MainTex_ST) sampled 32 x 32 on the sprite texture read back, c = luma(rgb^4) x a (the
    // core term of the SIFAS shaders, as ArcSifLamp had it), the box where c >= half its maximum; mapped to the quad by the
    // triangle's affine uv -> position map. The arcade lamp (its frame: x long, y short, z facing) is put in that box: N =
    // round(long / natural length) copies along the long side (natural length = short side / the lamp's aspect), each a round
    // lamp scaled uniformly to fit its cell, a bar (stretch) filling it. Each copy's vertices carry the unit's SIFAS uv1 and
    // vertex colour (TEXCOORD1 / 2) so ArcSifLampMesh.shader takes the sprite's own colour there.
    // fill (LED lights, user 12-03): the box is the sprite's whole glow, not its hot core (GlowScale), so the flat lit face covers
    // the lamp socket the SIFAS glow covered (11001 pillar sockets: the core box was 0.125 of the sprite quad, the socket ~0.25)
    // fill, socket (user 12-03 evening, bg0023 / 10036 side trusses: "the discs are bigger than the hole they sit in"): the glow box
    // is the sprite's light, not the lamp; the SIFAS sprite quads (1.54 m there) sit over a stage socket (an octagonal fan of the
    // stage model, inscribed radius 0.112 - 0.124 m, notes tools/sif_socket.py) and the glow disc had radius 0.27 m. A round disc
    // (one per unit) whose renderer r is not a billboard takes the socket's inscribed circle where the stage has a bounded socket
    // piece under it that is narrower than the glow (Socket); its level follows the smaller area (rect / cover, ArcSifLampMesh)
    Mesh LampMesh(Mesh sm, Material src, ArcSifLampAssets.Asset a, bool stretch, bool fill, ref int units, Renderer lr)
    {
        bool fit = fill && lr != null && lr.GetComponent<LLAS.Components.AxisBillboard.AxisBillboard>() == null;
        if (fill && !fit) sockKept[2]++;
        var l2w = lr != null ? lr.transform.localToWorldMatrix : Matrix4x4.identity;
        var tex = src.HasProperty("_MainTex") ? src.GetTexture("_MainTex") : null;
        if (tex == null) return null;
        Vector3[] v; Vector2[] uv; List<Vector2> uv1; Color[] sc0; int[] tri; string err;
        if (!ReadMesh(sm, out v, out uv, out uv1, out sc0, out tri, out err)) { Debug.LogWarning("[ARCLIGHTS] lamp mesh " + sm.name + ": " + err + ": SIFAS sprite kept"); return null; }
        var core = Core(tex); var glow = fill ? glows[tex] : null;
        var sc = src.GetTextureScale("_MainTex"); var so = src.GetTextureOffset("_MainTex");
        var P = new List<Vector3>(); var U0 = new List<Vector2>(); var U1 = new List<Vector2>(); var U2 = new List<Vector4>(); var U3 = new List<Vector3>(); var fills = new List<FillUnit>(); var C = new List<Color32>(); var I = new List<int>();
        int t = 0;
        while (t + 2 < tri.Length)
        {
            // the unit: this triangle and the next when they share an edge
            int nt = 3;
            if (t + 5 < tri.Length)
            {
                int sh = 0;
                for (int i = 0; i < 3; i++) for (int j = 3; j < 6; j++) if (tri[t + i] == tri[t + j] || v[tri[t + i]] == v[tri[t + j]]) sh++;
                if (sh >= 2) nt = 6;
            }
            int t0 = t; t += nt;
            Vector2 umin = new Vector2(float.MaxValue, float.MaxValue), umax = new Vector2(float.MinValue, float.MinValue), u1 = Vector2.zero; Vector4 col = Vector4.zero;
            for (int i = 0; i < nt; i++)
            {
                int q = tri[t0 + i]; var u = Vector2.Scale(uv[q], sc) + so;
                umin = Vector2.Min(umin, u); umax = Vector2.Max(umax, u);
                if (uv1.Count == v.Length) u1 += uv1[q];
                col += sc0 != null && sc0.Length == v.Length ? (Vector4)sc0[q] : Vector4.one;
            }
            u1 /= nt; col /= nt;
            // the affine uv -> position map of the first triangle
            int a0 = tri[t0], a1 = tri[t0 + 1], a2 = tri[t0 + 2];
            Vector2 w0 = Vector2.Scale(uv[a0], sc) + so, d1 = Vector2.Scale(uv[a1] - uv[a0], sc), d2 = Vector2.Scale(uv[a2] - uv[a0], sc);
            float det = d1.x * d2.y - d1.y * d2.x;
            if (Mathf.Abs(det) < 1e-10f) continue;
            Vector3 e1 = v[a1] - v[a0], e2 = v[a2] - v[a0];
            Vector3 Au = (e1 * d2.y - e2 * d1.y) / det, Av = (e2 * d1.x - e1 * d2.x) / det;
            // the core box in the unit's uv rect
            Vector2 bmin, bmax; float level = 1f;   // fill: the flat face's level (uv0.y, ArcSifLampMesh _ArcFlat)
            if (!CoreBox(core, umin, umax, out bmin, out bmax)) continue;
            if (fill)
            {
                float g = GlowScale(glow, umin, umax, bmin, bmax, out level);
                var bc = 0.5f * (bmin + bmax); var bh = 0.5f * g * (bmax - bmin);
                bmin = Vector2.Max(umin, bc - bh); bmax = Vector2.Min(umax, bc + bh);
            }
            if (Diag) Debug.Log(string.Format(CultureInfo.InvariantCulture, "[ARCLIGHTS] unit {0} {1}: uv {2:F3},{3:F3} .. {4:F3},{5:F3}, core {6:F3},{7:F3} .. {8:F3},{9:F3}, level {10:F3}, vertex {11}", sm.name, a.name, umin.x, umin.y, umax.x, umax.y, bmin.x, bmin.y, bmax.x, bmax.y, level, v[a0].ToString("F3")));
            var cuv = 0.5f * (bmin + bmax);
            var cen = v[a0] + Au * (cuv.x - w0.x) + Av * (cuv.y - w0.y);
            Vector3 Eu = Au * (bmax.x - bmin.x), Ev = Av * (bmax.y - bmin.y);
            Vector3 L = Eu.sqrMagnitude >= Ev.sqrMagnitude ? Eu : Ev, S = Eu.sqrMagnitude >= Ev.sqrMagnitude ? Ev : Eu;
            float Lc = L.magnitude, Sc = S.magnitude;
            if (Lc < 1e-6f || Sc < 1e-6f) continue;
            var Lh = L / Lc; var Nn = Vector3.Cross(Eu, Ev).normalized; var Sh = Vector3.Cross(Nn, Lh).normalized;
            float r = Mathf.Max(a.aspect, 1e-3f);
            int N = Mathf.Clamp(Mathf.RoundToInt(Lc / (Sc / r)), 1, 64);
            float sx, sy;
            if (stretch) { sx = Lc / N; sy = Sc / r; } else { sx = sy = Mathf.Min(Lc / N, Sc / r); }
            if (fit && N == 1)
            {
                // the unit in world space (the renderer's matrix at scan; LED renderers that are not billboards stay put on their stage)
                var cw = l2w.MultiplyPoint3x4(cen); var nw = l2w.MultiplyVector(Nn);
                float s = Mathf.Min(l2w.MultiplyVector(Lh).magnitude, l2w.MultiplyVector(Sh).magnitude);
                Vector3 c2; float rs; int pt; string why;
                int res = Socket(cw, nw.normalized, 0.5f * sx * s, out c2, out rs, out pt, out why);
                if (res == 0)
                {
                    var d = l2w.inverse.MultiplyPoint3x4(c2) - cen;   // to the socket: its centre, on its face
                    if (Diag) Debug.Log(string.Format(CultureInfo.InvariantCulture, "[ARCLIGHTS] socket {0} at {1} (world): glow disc r {2:F3} m, socket piece {3} triangles, inscribed r {4:F3} m, centre moved {5:F3} m (onto the socket face): disc r {4:F3}", sm.name, cw.ToString("F3"), 0.5f * sx * s, pt, rs, d.magnitude * s));
                    cen += d; sx = sy = 2f * rs / s; sockFit++;
                }
                else
                {
                    sockKept[res - 1]++;
                    if (Diag) Debug.Log(string.Format(CultureInfo.InvariantCulture, "[ARCLIGHTS] socket {0} at {1} (world): glow disc r {2:F3} m kept: {3}", sm.name, cw.ToString("F3"), 0.5f * sx * s, why));
                }
            }
            // fill: the SIFAS bloom's share (12-03 item G2). The sprite adds m x s per pixel (s = the texture's luma x alpha, m =
            // max(C.rgb) x C.a), the SIFAS bloom prefilter keeps a soft-knee share of it over its threshold; the discs must not
            // hand it more than the sprite's rect does. The table row (uv3.y: T(0) = the mean of s, and the histogram of s), the
            // area ratio rect / cover in uv3.x (cover: the discs' rim-weighted area in uv units), the share in uv3.z; ArcSifLampMesh
            // takes the level rect / cover x mean (the sprite's whole light), capped there
            Vector3 g3 = Vector3.zero;
            if (fill)
            {
                float rectA = Mathf.Abs((umax.x - umin.x) * (umax.y - umin.y)), boxA = Mathf.Abs((bmax.x - bmin.x) * (bmax.y - bmin.y));
                float cover = N * DiscCover * sx * sy / (Lc * Sc) * boxA;
                g3 = new Vector3(cover > 1e-9f ? rectA / cover : 0f, GlowRow(tex, glow, umin, umax), 1f);
                fills.Add(new FillUnit { cen = cen, size = sx, n = N, level = level, v0 = v[a0], w0 = w0, Au = Au, Av = Av, umin = umin, umax = umax, first = U3.Count, count = N * a.pos.Length });
            }
            if (fill && Diag) Debug.Log(string.Format(CultureInfo.InvariantCulture, "[ARCLIGHTS] unit {0}: {1} disc(s), flat level {2:F3}, rect / discs {6:F2}, tail row {7}, centre {3} (local), disc {4:F3}, palette u1 {5}", sm.name, N, level, cen.ToString("F3"), sx, u1.ToString("F3"), g3.x, g3.y));
            for (int k = 0; k < N; k++)
            {
                var tc = cen + Lh * (Lc * ((k + 0.5f) / N - 0.5f));
                int b0 = P.Count;
                for (int i = 0; i < a.pos.Length; i++)
                {
                    var p = a.pos[i];
                    P.Add(tc + Lh * (p.x * sx) + Sh * (p.y * sy) + Nn * (p.z * sy));
                    U0.Add(fill ? new Vector2(a.uv[i].x, level) : a.uv[i]); C.Add(a.col[i]); U1.Add(u1); U2.Add(col); U3.Add(g3);
                }
                foreach (var q in a.idx) I.Add(b0 + q);
            }
            units++;
        }
        if (P.Count == 0) return null;
        if (fill) StackedGroups(fills, glow, U3, sm.name);
        var mesh = new Mesh { name = "ArcSif lamp " + a.name + " on " + sm.name, hideFlags = HideFlags.DontSave, indexFormat = P.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
        mesh.SetVertices(P); mesh.SetUVs(0, U0); mesh.SetUVs(1, U1); mesh.SetUVs(2, U2); mesh.SetUVs(3, U3); mesh.SetColors(C); mesh.SetTriangles(I, 0);
        mesh.RecalculateBounds();
        return mesh;
    }

    // The stage's own opaque geometry, for the LED sockets (12-03 evening): every active MeshRenderer under the stage root that is
    // not a light sprite and draws before the transparent queue (the stage model, set pieces), its triangles in world space at scan.
    // Bundle meshes are not CPU-readable: positions and indices come from the GPU buffers (ReadMesh's Attr). Vertices at the same
    // place (0.1 mm) are one vertex, so a socket modelled as a piece of its own (bg0023's octagonal fans) is one connected piece.
    bool stageGeo; int sgRenderers, sockFit; readonly int[] sockKept = new int[3];
    readonly List<Vector3> sgP = new List<Vector3>(); readonly List<int> sgT = new List<int>(); readonly List<List<int>> sgVT = new List<List<int>>();
    // each submesh's run of triangles (its first triangle), its renderer and which side of its faces is drawn: the fixture mount
    // ray (MountRays) skips the moving heads' own parts and faces culled towards the head
    class Run { public Renderer r; public int start, cull; public bool flip; }
    readonly List<Run> sgRuns = new List<Run>();
    void StageGeometry(Transform root, Transform membersRoot)
    {
        stageGeo = true;
        var ids = new Dictionary<Vector3Int, int>();
        foreach (var r in root.GetComponentsInChildren<MeshRenderer>(false))
        {
            if (membersRoot != null && r.transform.IsChildOf(membersRoot)) continue;
            var n = r.gameObject.name.ToLowerInvariant();
            if (!r.enabled || n.EndsWith("_bilcone") || n.EndsWith("_lenz") || n.StartsWith("led_") || n.StartsWith("flash_light") || n.StartsWith("spotlight_") || n.StartsWith("fx_spo_are")) continue;
            var ms = r.sharedMaterials; bool opaque = ms.Length > 0;
            foreach (var m in ms) if (m == null || m.renderQueue >= 2500) opaque = false;
            var mf = r.GetComponent<MeshFilter>();
            if (!opaque || mf == null || mf.sharedMesh == null) continue;
            var mesh = mf.sharedMesh; string err = null;
            float[] p = mesh.isReadable ? null : Attr(mesh, VertexAttribute.Position, 3, ref err);
            Vector3[] v = mesh.isReadable ? mesh.vertices : null;
            if (v == null && p == null) { if (Diag) Debug.LogWarning("[ARCLIGHTS] stage geometry " + r.name + ": " + err); continue; }
            var M = r.localToWorldMatrix; int nv = mesh.vertexCount; var map = new int[nv];
            for (int i = 0; i < nv; i++)
            {
                var w = M.MultiplyPoint3x4(v != null ? v[i] : new Vector3(p[i * 3], p[i * 3 + 1], p[i * 3 + 2]));
                var key = new Vector3Int(Mathf.RoundToInt(w.x * 1e4f), Mathf.RoundToInt(w.y * 1e4f), Mathf.RoundToInt(w.z * 1e4f));
                int id;
                if (!ids.TryGetValue(key, out id)) { id = sgP.Count; ids[key] = id; sgP.Add(w); sgVT.Add(new List<int>()); }
                map[i] = id;
            }
            byte[] bytes = null; bool i16 = mesh.indexFormat == IndexFormat.UInt16;
            if (!mesh.isReadable) using (var ib = mesh.GetIndexBuffer()) { if (ib == null) continue; bytes = new byte[ib.count * ib.stride]; ib.GetData(bytes); }
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                var sd = mesh.GetSubMesh(s);
                if (sd.topology != MeshTopology.Triangles) continue;
                // AS/General/Opaque _CullMode (0 off, 1 front, 2 back); a shader without it: back
                var sm = ms[Mathf.Min(s, ms.Length - 1)];
                sgRuns.Add(new Run { r = r, start = sgT.Count / 3, cull = sm.HasProperty("_CullMode") ? Mathf.RoundToInt(sm.GetFloat("_CullMode")) : 2, flip = M.determinant < 0f });
                int[] tri = mesh.isReadable ? mesh.GetTriangles(s) : null;
                for (int i = 0; i + 2 < sd.indexCount; i += 3)
                {
                    int t = sgT.Count / 3; bool ok = true;
                    for (int j = 0; j < 3; j++)
                    {
                        int ix;
                        if (tri != null) ix = tri[i + j];
                        else
                        {
                            int o = (sd.indexStart + i + j) * (i16 ? 2 : 4);
                            if (o + (i16 ? 2 : 4) > bytes.Length) { ok = false; break; }
                            ix = (i16 ? System.BitConverter.ToUInt16(bytes, o) : System.BitConverter.ToInt32(bytes, o)) + sd.baseVertex;
                        }
                        if (ix < 0 || ix >= nv) { ok = false; break; }
                        sgT.Add(map[ix]);
                    }
                    if (!ok) { sgT.RemoveRange(t * 3, sgT.Count - t * 3); continue; }
                    for (int j = 0; j < 3; j++) sgVT[sgT[t * 3 + j]].Add(t);
                }
            }
            sgRenderers++;
        }
    }

    // The socket under an LED disc (centre c, unit normal n, the glow disc's radius R, world space). The triangle under the centre:
    // facing n (|cos| > 0.7), hit within 0.2 m along n (an LED sprite floats 0.5 - 3 cm off its socket on bg0023), the nearest.
    // Its piece: the triangles connected to it through shared vertices that reach into the window (1.5 R round the centre across n,
    // 0.5 m along it). Its footprint across n
    // (rasterised, 96 x 96 over the window); the disc is the widest circle in it that still holds the sprite's centre: a socket
    // modelled on its own (bg0023's octagonal fans) gives its inscribed circle, a lamp body standing out of its holder (bg0003 /
    // 10010 LOVELESS WORLD wall sconces: the flame bulb on its cup and bracket, one piece) the body's; a bar or band running on
    // through the window gives its width (bg0011 truss bars 0.111 m, bg0016 arch bands 0.10 - 0.13 m: the disc stays on the face
    // it sits on), a wall or a wider pole is no narrower than the glow (bg0002 / bg0005: kept). The disc sits on the socket's face (the
    // hit point, 5 mm off it towards the sprite: in the sprite's plane the disc floated up to 20 cm ahead of the lamp front and slid
    // off it in side views, bg0006 / bg0014 close-ups). 0 = fitted (rs < R), 1 = the socket is as wide or wider (the glow disc
    // kept), 2 = no socket under the centre.
    int Socket(Vector3 c, Vector3 n, float R, out Vector3 c2, out float rs, out int pieceTris, out string why)
    {
        c2 = c; rs = R; pieceTris = 0; why = null;
        int best = -1; float bestD = 0.2f, hit = 0f;
        for (int t = 0; t < sgT.Count / 3; t++)
        {
            Vector3 a = sgP[sgT[t * 3]], b = sgP[sgT[t * 3 + 1]], e = sgP[sgT[t * 3 + 2]];
            float da = Vector3.Dot(a - c, n), db = Vector3.Dot(b - c, n), de = Vector3.Dot(e - c, n);
            if ((da > bestD && db > bestD && de > bestD) || (da < -bestD && db < -bestD && de < -bestD)) continue;   // wholly beyond the window along n
            var nr = Vector3.Cross(b - a, e - a); float ln = nr.magnitude;
            if (ln < 1e-12f) continue;
            nr /= ln; float cs = Vector3.Dot(nr, n);
            if (Mathf.Abs(cs) < 0.7f) continue;
            float d = Vector3.Dot(a - c, nr) / cs;
            if (Mathf.Abs(d) >= bestD) continue;
            var q = c + n * d;
            if (Vector3.Dot(Vector3.Cross(b - a, q - a), nr) < -1e-9f || Vector3.Dot(Vector3.Cross(e - b, q - b), nr) < -1e-9f || Vector3.Dot(Vector3.Cross(a - e, q - e), nr) < -1e-9f) continue;
            best = t; bestD = Mathf.Abs(d); hit = d;
        }
        if (best < 0) { why = "no stage face under the centre"; return 2; }
        // the piece round the hit, within the window (1.5 R across n, 0.5 m along it): flood through shared vertices
        float W = 1.5f * R;
        var e1 = Vector3.Cross(n, Mathf.Abs(n.y) < 0.9f ? Vector3.up : Vector3.right).normalized; var e2 = Vector3.Cross(n, e1);
        // a triangle takes part when it reaches into the window (its extent across n overlaps it, along n it is not wholly beyond
        // 0.5 m on one side); the flood goes through every shared vertex, also those outside the window, so a large face whose
        // corners all lie outside (bg0005 / bg0011 / bg0013 walls and columns: the hit triangle alone gave the inscribed circle of
        // the tessellation, 0.03 - 0.14 m on evenly spaced LEDs) brings its neighbours and covers the window
        System.Func<int, bool> inWin = u =>
        {
            float x0 = float.MaxValue, x1 = float.MinValue, y0 = float.MaxValue, y1 = float.MinValue, z0 = float.MaxValue, z1 = float.MinValue;
            for (int j = 0; j < 3; j++)
            {
                var dv = sgP[sgT[u * 3 + j]] - c; float x = Vector3.Dot(dv, e1), y = Vector3.Dot(dv, e2), z = Vector3.Dot(dv, n);
                x0 = Mathf.Min(x0, x); x1 = Mathf.Max(x1, x); y0 = Mathf.Min(y0, y); y1 = Mathf.Max(y1, y); z0 = Mathf.Min(z0, z); z1 = Mathf.Max(z1, z);
            }
            return x1 > -W && x0 < W && y1 > -W && y0 < W && z1 > -0.5f && z0 < 0.5f;
        };
        var piece = new HashSet<int> { best }; var todo = new Stack<int>(); todo.Push(best);
        while (todo.Count > 0)
        {
            int t = todo.Pop();
            for (int j = 0; j < 3; j++)
                foreach (int u in sgVT[sgT[t * 3 + j]])
                    if (!piece.Contains(u) && inWin(u) && piece.Add(u)) { if (piece.Count > 8192) { why = "the face is a piece of more than 8192 triangles near the lamp"; return 2; } todo.Push(u); }
        }
        pieceTris = piece.Count;
        // its footprint across n, rasterised on a G x G grid over the window (outside the window counts as covered: a piece that
        // runs on past it is no narrower there), and the chamfer distance (3-4, / 3) of every covered cell to the nearest uncovered one
        const int G = 96; float px = 2f * W / G;
        var cov = new bool[G * G];
        foreach (int t in piece)
        {
            var P = new Vector2[3];
            for (int j = 0; j < 3; j++) { var dv = sgP[sgT[t * 3 + j]] - c; P[j] = new Vector2((Vector3.Dot(dv, e1) + W) / px, (Vector3.Dot(dv, e2) + W) / px); }
            float ar = (P[1].x - P[0].x) * (P[2].y - P[0].y) - (P[2].x - P[0].x) * (P[1].y - P[0].y);
            if (Mathf.Abs(ar) < 1e-9f) continue;   // seen edge-on: no footprint
            int x0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(P[0].x, Mathf.Min(P[1].x, P[2].x)))), x1 = Mathf.Min(G - 1, Mathf.CeilToInt(Mathf.Max(P[0].x, Mathf.Max(P[1].x, P[2].x))));
            int y0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(P[0].y, Mathf.Min(P[1].y, P[2].y)))), y1 = Mathf.Min(G - 1, Mathf.CeilToInt(Mathf.Max(P[0].y, Mathf.Max(P[1].y, P[2].y))));
            for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++)
            {
                float qx = x + 0.5f, qy = y + 0.5f;
                float w0 = ((P[1].x - qx) * (P[2].y - qy) - (P[2].x - qx) * (P[1].y - qy)) / ar, w1 = ((P[2].x - qx) * (P[0].y - qy) - (P[0].x - qx) * (P[2].y - qy)) / ar;
                if (w0 >= 0f && w1 >= 0f && w0 + w1 <= 1f) cov[y * G + x] = true;
            }
        }
        const int Big = 1 << 20; var dist = new int[G * G];
        for (int i = 0; i < G * G; i++) dist[i] = cov[i] ? Big : 0;
        System.Func<int, int, int> at = (x, y) => x < 0 || y < 0 || x >= G || y >= G ? Big : dist[y * G + x];
        for (int y = 0; y < G; y++) for (int x = 0; x < G; x++)
            if (dist[y * G + x] > 0) dist[y * G + x] = Mathf.Min(dist[y * G + x], Mathf.Min(Mathf.Min(at(x - 1, y) + 3, at(x, y - 1) + 3), Mathf.Min(at(x - 1, y - 1) + 4, at(x + 1, y - 1) + 4)));
        for (int y = G - 1; y >= 0; y--) for (int x = G - 1; x >= 0; x--)
            if (dist[y * G + x] > 0) dist[y * G + x] = Mathf.Min(dist[y * G + x], Mathf.Min(Mathf.Min(at(x + 1, y) + 3, at(x, y + 1) + 3), Mathf.Min(at(x + 1, y + 1) + 4, at(x - 1, y + 1) + 4)));
        // the disc: the widest circle in the footprint that still holds the sprite's centre (the cell whose distance d to the nearest
        // uncovered cell is largest with the centre within d of it); on a socket of its own (bg0023's octagons) that is its
        // inscribed circle, on a lamp body standing out of a larger piece (bg0003's sconce bulbs over their cups) the body's
        float bd = -1f; Vector2 bp = Vector2.zero;
        for (int y = 0; y < G; y++) for (int x = 0; x < G; x++)
        {
            float d = dist[y * G + x] >= Big ? float.MaxValue : dist[y * G + x] / 3f * px;   // to the cell edge: the chamfer counts cell centres
            var p = new Vector2((x + 0.5f) * px - W, (y + 0.5f) * px - W);
            if (d <= bd || p.magnitude > d) continue;
            bd = d; bp = p;
        }
        if (bd <= 0f) { why = "the footprint under the centre is empty"; return 2; }
        if (bd >= R) { why = string.Format(CultureInfo.InvariantCulture, "socket ({0} triangles) as wide as the glow or wider", pieceTris); return 1; }
        rs = bd;
        c2 = c + e1 * bp.x + e2 * bp.y + n * (hit - Mathf.Sign(hit) * Mathf.Min(0.005f, Mathf.Abs(hit)));   // on the face (5 mm off it, towards the sprite)
        return 0;
    }

    // TEST (-arclightsdiag with -arcstagepostdump <t> <dir>): the SIFAS LED sprites rasterised on the CPU at that frame, as
    // AS/Coloring/TextureTransparent draws them (C = palette x _TintColor, out = C x tex at mip 0 bilinear, blend _BlendSrc /
    // _BlendDst over black), each triangle of the sprite mesh (it.mesh) through the renderer's matrix and this camera (its
    // billboard turned), perspective-correct uv; into <dir>/ledmodel_<t>.bin (the post dump's format), to compare per pixel
    // against the keep-led minus no-LED scene dumps
    static readonly float[] ModelAt = ParseFirst(ArcDance.Arg("-arcstagepostdump"));
    static float[] ParseFirst(string s) { float f; return s != null && float.TryParse(s.Split(',')[0], NumberStyles.Float, CultureInfo.InvariantCulture, out f) ? new[] { f } : new float[0]; }
    bool modelDone;
    Color[] ReadTex(Texture tex, out int w, out int h)
    {
        w = tex.width; h = tex.height;
        var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
        Graphics.Blit(tex, rt); var prev = RenderTexture.active; RenderTexture.active = rt;
        var tx = new Texture2D(w, h, TextureFormat.RGBAFloat, false, true); tx.ReadPixels(new Rect(0, 0, w, h), 0, 0); tx.Apply(false);
        RenderTexture.active = prev; RenderTexture.ReleaseTemporary(rt);
        var px = tx.GetPixels(); Destroy(tx); return px;
    }
    static int WrapI(int i, int n, TextureWrapMode wrap) { return wrap == TextureWrapMode.Clamp ? Mathf.Clamp(i, 0, n - 1) : ((i % n) + n) % n; }
    static Color Bilin(Color[] px, int w, int h, float u, float v, TextureWrapMode wrap)
    {
        float x = u * w - 0.5f, y = v * h - 0.5f; int x0 = Mathf.FloorToInt(x), y0 = Mathf.FloorToInt(y); float fx = x - x0, fy = y - y0;
        int xa = WrapI(x0, w, wrap), xb = WrapI(x0 + 1, w, wrap), ya = WrapI(y0, h, wrap), yb = WrapI(y0 + 1, h, wrap);
        return Color.Lerp(Color.Lerp(px[ya * w + xa], px[ya * w + xb], fx), Color.Lerp(px[yb * w + xa], px[yb * w + xb], fx), fy);
    }
    void LedModelDump(Camera c)
    {
        if (modelDone || ModelAt.Length == 0 || MvPlayer.TraceTime < ModelAt[0] - 0.001f) return;
        modelDone = true;
        var a = CmdArgs.All; int ai = System.Array.IndexOf(a, "-arcstagepostdump"); var dir = ai + 2 < a.Length ? a[ai + 2] : ".";
        var ct = PostFX.ColorTarget; int W = ct != null ? ct.width : c.pixelWidth, H = ct != null ? ct.height : c.pixelHeight;
        var buf = new float[W * H * 4];
        var VP = GL.GetGPUProjectionMatrix(c.projectionMatrix, false) * c.worldToCameraMatrix;
        foreach (var it in items)
        {
            if (it.kind != Kind.Led || it.r == null || !it.r.enabled || !it.r.gameObject.activeInHierarchy || (c.cullingMask & (1 << it.r.gameObject.layer)) == 0) continue;
            var m0 = it.r.sharedMaterial; bool blk = ReadBlock(it.r);
            var tex = blk && rblk.HasTexture("_MainTex") && rblk.GetTexture("_MainTex") != null ? rblk.GetTexture("_MainTex") : m0.GetTexture("_MainTex");
            var pal = blk && rblk.HasTexture("_PaletteTex") ? rblk.GetTexture("_PaletteTex") : m0.HasProperty("_PaletteTex") ? m0.GetTexture("_PaletteTex") : null;
            if (tex == null || pal == null) continue;
            Vector3[] v; Vector2[] uv; List<Vector2> uv1; Color[] vc; int[] tri; string err;
            if (!ReadMesh(it.mesh, out v, out uv, out uv1, out vc, out tri, out err)) { Debug.Log("[ARCLIGHTS] ledmodel " + it.r.name + ": " + err); continue; }
            var st = m0.GetVector("_ColorIdTex_ST"); var sc = m0.GetTextureScale("_MainTex"); var so = m0.GetTextureOffset("_MainTex");
            float shift = blk && rblk.HasFloat("_Shift") ? rblk.GetFloat("_Shift") : m0.GetFloat("_Shift"), speed = blk && rblk.HasFloat("_Speed") ? rblk.GetFloat("_Speed") : m0.GetFloat("_Speed");
            float t = m0.IsKeywordEnabled("_AUTO_PLAY_ON") ? Time.time : blk && rblk.HasFloat("_SelfTime") ? rblk.GetFloat("_SelfTime") : m0.HasFloat("_SelfTime") ? m0.GetFloat("_SelfTime") : 0f;
            var tint = blk && (rblk.HasVector("_TintColor") || rblk.HasColor("_TintColor")) ? (Color)rblk.GetVector("_TintColor") : m0.GetColor("_TintColor");
            float bs = m0.HasProperty("_BlendSrc") ? m0.GetFloat("_BlendSrc") : -1, bd = m0.HasProperty("_BlendDst") ? m0.GetFloat("_BlendDst") : -1;
            int tw, th, pw, ph; var tp = ReadTex(tex, out tw, out th); var pp = ReadTex(pal, out pw, out ph);
            var M = VP * it.r.localToWorldMatrix;
            double light = 0; int npx = 0;
            for (int k = 0; k + 2 < tri.Length; k += 3)
            {
                var cl = new Vector4[3]; var sx = new Vector2[3]; bool bad = false;
                for (int j = 0; j < 3; j++)
                {
                    var p = v[tri[k + j]]; cl[j] = M * new Vector4(p.x, p.y, p.z, 1f);
                    if (cl[j].w <= 1e-5f) { bad = true; break; }
                    sx[j] = new Vector2((cl[j].x / cl[j].w * 0.5f + 0.5f) * W, (cl[j].y / cl[j].w * 0.5f + 0.5f) * H);
                }
                if (bad) continue;
                float area = (sx[1].x - sx[0].x) * (sx[2].y - sx[0].y) - (sx[2].x - sx[0].x) * (sx[1].y - sx[0].y);
                if (Mathf.Abs(area) < 1e-6f) continue;
                int x0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(sx[0].x, Mathf.Min(sx[1].x, sx[2].x)))), x1 = Mathf.Min(W - 1, Mathf.CeilToInt(Mathf.Max(sx[0].x, Mathf.Max(sx[1].x, sx[2].x))));
                int y0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(sx[0].y, Mathf.Min(sx[1].y, sx[2].y)))), y1 = Mathf.Min(H - 1, Mathf.CeilToInt(Mathf.Max(sx[0].y, Mathf.Max(sx[1].y, sx[2].y))));
                if (x1 < x0 || y1 < y0 || (x1 - x0 + 1) * (long)(y1 - y0 + 1) > 4000000) continue;
                // the colour: per triangle at its first vertex's uv1 (one palette entry per quad)
                var u1 = uv1.Count == v.Length ? uv1[tri[k]] : Vector2.zero;
                float pu = (Mathf.Floor((u1.x * st.x + st.z) * 256f) * 0.99609375f + shift + 0.5f) * 0.00390625f, pv = -t * speed;
                var C = tint * Bilin(pp, pw, ph, pu - Mathf.Floor(pu), pv - Mathf.Floor(pv), TextureWrapMode.Repeat);
                for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++)
                {
                    float px = x + 0.5f, py = y + 0.5f;
                    float b0 = ((sx[1].x - px) * (sx[2].y - py) - (sx[2].x - px) * (sx[1].y - py)) / area;
                    float b1 = ((sx[2].x - px) * (sx[0].y - py) - (sx[0].x - px) * (sx[2].y - py)) / area;
                    float b2 = 1f - b0 - b1;
                    if (b0 < 0 || b1 < 0 || b2 < 0) continue;
                    float q0 = b0 / cl[0].w, q1 = b1 / cl[1].w, q2 = b2 / cl[2].w, qs = q0 + q1 + q2;
                    var u = (uv[tri[k]] * q0 + uv[tri[k + 1]] * q1 + uv[tri[k + 2]] * q2) / qs;
                    u = Vector2.Scale(u, sc) + so;
                    var s = C * Bilin(tp, tw, th, u.x, u.y, tex.wrapMode);
                    float fs = bs == 5 ? s.a : bs == 1 ? 1f : bs == 0 ? 0f : s.a;   // SrcAlpha / One / Zero
                    int o = (y * W + x) * 4;
                    buf[o] += s.r * fs; buf[o + 1] += s.g * fs; buf[o + 2] += s.b * fs; buf[o + 3] += 1f;
                    light += Mathf.Max(s.r, Mathf.Max(s.g, s.b)) * fs; npx++;
                }
            }
            Debug.Log(string.Format(CultureInfo.InvariantCulture, "[ARCLIGHTS] ledmodel t {0:F3} {1}: tex {2} {3}x{4} wrap {5} filter {6} mips {7}, blend {8} {9}, kw [{10}], tint {11}, ST {12} {13}, tris {14}, frags {15}, light {16:F0}, vcol {17}",
                MvPlayer.TraceTime, it.r.name, tex.name, tw, th, tex.wrapMode, tex.filterMode, tex.mipmapCount, bs, bd, string.Join(",", m0.shaderKeywords), tint.ToString("F3"), sc.ToString("F3"), so.ToString("F3"), tri.Length / 3, npx, light, vc != null && vc.Length > 0 ? vc[0].ToString("F3") : "-"));
        }
        try
        {
            System.IO.Directory.CreateDirectory(dir);
            var bytes = new byte[buf.Length * 4]; System.Buffer.BlockCopy(buf, 0, bytes, 0, bytes.Length);
            using (var f = System.IO.File.Create(System.IO.Path.Combine(dir, "ledmodel_" + ModelAt[0].ToString("F3", CultureInfo.InvariantCulture) + ".bin"))) { var bw = new System.IO.BinaryWriter(f); bw.Write(W); bw.Write(H); bw.Write(bytes); }
            Debug.Log(string.Format(CultureInfo.InvariantCulture, "[ARCLIGHTS] ledmodel written {0}x{1} t {2:F4}", W, H, MvPlayer.TraceTime));
        }
        catch (System.Exception e) { Debug.LogWarning("[ARCLIGHTS] ledmodel dump: " + e.Message); }
    }

    // positions, uv0, uv1, colours and submesh 0's triangles of a SIFAS mesh: a mesh from a bundle is not CPU-readable, so its GPU
    // vertex / index buffers are read back (as ArcSifShow.Uv1X)
    static bool ReadMesh(Mesh m, out Vector3[] v, out Vector2[] uv, out List<Vector2> uv1, out Color[] col, out int[] tri, out string err)
    {
        v = null; uv = null; uv1 = new List<Vector2>(); col = null; tri = null; err = null;
        int n = m.vertexCount;
        if (m.isReadable)
        {
            v = m.vertices; uv = m.uv; m.GetUVs(1, uv1); col = m.colors; tri = m.GetTriangles(0);
            if (uv == null || uv.Length != n) { err = "no uv0"; return false; }
            return true;
        }
        var p = Attr(m, VertexAttribute.Position, 3, ref err); var t0 = Attr(m, VertexAttribute.TexCoord0, 2, ref err);
        if (p == null || t0 == null) { err = err ?? "no position / uv0"; return false; }
        var t1 = m.HasVertexAttribute(VertexAttribute.TexCoord1) ? Attr(m, VertexAttribute.TexCoord1, 2, ref err) : null;
        var c = m.HasVertexAttribute(VertexAttribute.Color) ? Attr(m, VertexAttribute.Color, 4, ref err) : null;
        if (err != null) return false;
        v = new Vector3[n]; uv = new Vector2[n];
        for (int i = 0; i < n; i++) { v[i] = new Vector3(p[i * 3], p[i * 3 + 1], p[i * 3 + 2]); uv[i] = new Vector2(t0[i * 2], t0[i * 2 + 1]); }
        if (t1 != null) for (int i = 0; i < n; i++) uv1.Add(new Vector2(t1[i * 2], t1[i * 2 + 1]));
        if (c != null) { col = new Color[n]; for (int i = 0; i < n; i++) col[i] = new Color(c[i * 4], c[i * 4 + 1], c[i * 4 + 2], c[i * 4 + 3]); }
        var sd = m.GetSubMesh(0);
        using (var ib = m.GetIndexBuffer())
        {
            if (ib == null) { err = "no index buffer"; return false; }
            var bytes = new byte[ib.count * ib.stride]; ib.GetData(bytes);
            bool i16 = m.indexFormat == IndexFormat.UInt16;
            tri = new int[sd.indexCount];
            for (int i = 0; i < sd.indexCount; i++)
            {
                int o = (sd.indexStart + i) * (i16 ? 2 : 4);
                if (o + (i16 ? 2 : 4) > bytes.Length) { err = "short index buffer"; return false; }
                tri[i] = (i16 ? System.BitConverter.ToUInt16(bytes, o) : System.BitConverter.ToInt32(bytes, o)) + sd.baseVertex;
            }
        }
        return true;
    }
    static float[] Attr(Mesh m, VertexAttribute at, int dims, ref string err)
    {
        if (!m.HasVertexAttribute(at)) { err = "no " + at; return null; }
        int n = m.vertexCount, s = m.GetVertexAttributeStream(at), off = m.GetVertexAttributeOffset(at), stride = m.GetVertexBufferStride(s);
        int dm = Mathf.Min(dims, m.GetVertexAttributeDimension(at));
        var fmt = m.GetVertexAttributeFormat(at);
        var r = new float[n * dims];
        if (at == VertexAttribute.Color && dims == 4 && dm < 4) for (int i = 0; i < n; i++) r[i * 4 + 3] = 1f;
        using (var gb = m.GetVertexBuffer(s))
        {
            if (gb == null) { err = "no vertex buffer"; return null; }
            var bytes = new byte[gb.count * gb.stride]; gb.GetData(bytes);
            int sz = fmt == VertexAttributeFormat.Float32 ? 4 : fmt == VertexAttributeFormat.Float16 || fmt == VertexAttributeFormat.UNorm16 ? 2 : fmt == VertexAttributeFormat.UNorm8 ? 1 : 0;
            if (sz == 0) { err = at + " format " + fmt; return null; }
            for (int i = 0; i < n; i++)
                for (int d = 0; d < dm; d++)
                {
                    int q = i * stride + off + d * sz;
                    if (q + sz > bytes.Length) { err = "short vertex buffer"; return null; }
                    r[i * dims + d] = sz == 4 ? System.BitConverter.ToSingle(bytes, q) : fmt == VertexAttributeFormat.Float16 ? Mathf.HalfToFloat(System.BitConverter.ToUInt16(bytes, q))
                        : sz == 2 ? System.BitConverter.ToUInt16(bytes, q) / 65535f : bytes[q] / 255f;
                }
        }
        return r;
    }

    // a SIFAS moving-head beam's light, read from its texture over its quad (the Core readback, luma x alpha; the quad's uv from
    // its mesh and _MainTex_ST, read once: BeamQuad). Per texture (the coloring track swaps a beam's _MainTex between its shaft
    // textures, LiveEffects ApplyTextureIndex; Draw takes the profile of the texture on the material that frame, BeamUse):
    // mean = the light's mean over the quad, peak = its brightest texel, r = the far-end half width of the arcade cone fitted to
    // the light's equivalent width across the quad (ShaftCone)
    class BeamTex { public float mean, peak, r; public Texture2D prof; }
    readonly List<Texture2D> profs = new List<Texture2D>();
    readonly Dictionary<KeyValuePair<Item, Texture>, BeamTex> beamTex = new Dictionary<KeyValuePair<Item, Texture>, BeamTex>();
    void BeamQuad(Item it, Material m)
    {
        Vector3[] v; Vector2[] uv; List<Vector2> uv1; Color[] col; int[] tri; string err;
        if (!ReadMesh(it.mesh, out v, out uv, out uv1, out col, out tri, out err)) { Debug.LogWarning("[ARCLIGHTS] beam " + it.r.name + ": " + err + ": the quad's footprint as the cone"); return; }
        float uL = 0, uR = 0, vN = 0, vF = 0; int nL = 0, nR = 0, nN = 0, nF = 0;
        for (int i = 0; i < v.Length; i++)
        {
            if (v[i].x < it.box.x) { uL += uv[i].x; nL++; } else { uR += uv[i].x; nR++; }
            if (Mathf.Abs(v[i].y - it.box.y) < Mathf.Abs(v[i].y - it.box.z)) { vN += uv[i].y; nN++; } else { vF += uv[i].y; nF++; }
        }
        if (nL == 0 || nR == 0 || nN == 0 || nF == 0) return;
        it.quadUv = new Vector4(uL / nL, uR / nR, vN / nN, vF / nF); it.hasQuadUv = true;
        BeamUse(it, m);
    }
    void BeamUse(Item it, Material m, Texture blockTex = null)
    {
        var bt = !it.hasQuadUv ? null : blockTex != null ? blockTex : m != null && m.HasProperty("_MainTex") ? m.GetTexture("_MainTex") : null;
        if (bt == null) { it.texMean = ShaftQuadMean; it.texPeak = 0f; it.beamR = it.box.w; it.prof = null; return; }   // the quad's footprint, gain 1
        BeamTex p; var key = new KeyValuePair<Item, Texture>(it, bt);
        if (!beamTex.TryGetValue(key, out p)) { p = BeamProfile(it, m, bt); beamTex[key] = p; }
        it.texMean = p.mean; it.texPeak = p.peak; it.beamR = p.r; it.prof = p.prof;
    }
    BeamTex BeamProfile(Item it, Material m, Texture bt)
    {
        var ts = m.GetTextureScale("_MainTex"); var to = m.GetTextureOffset("_MainTex");
        float uL = it.quadUv.x * ts.x + to.x, uR = it.quadUv.y * ts.x + to.x, vN = it.quadUv.z * ts.y + to.y, vF = it.quadUv.w * ts.y + to.y;
        Core(bt); var g = glows[bt];
        const int S = 64, T = 64;
        double sum = 0, near = 0, num = 0, den = 0, top = 0;
        var rows = new float[T];
        for (int j = 0; j < T; j++)
        {
            float t = (j + 0.5f) / T; int row = Texel(Mathf.Lerp(vN, vF, t), bt.wrapModeV);
            double e = 0, peak = 0;
            for (int k = 0; k < S; k++)
            {
                float x = g[row * CoreRes + Texel(Mathf.Lerp(uL, uR, (k + 0.5f) / S), bt.wrapModeU)];
                e += x; if (x > peak) peak = x;
            }
            sum += e; if (t < 0.1f) near += e; if (peak > top) top = peak;
            rows[j] = (float)(e / S);
            // the row's equivalent width (its light / its peak, in half widths: 2 e / S / peak); the shaft's row at t, a profile
            // 1 - (x / r t)^2, has 4/3 r t
            if (peak > 1e-6) { double em = e / S; num += em * t * 0.75 * (2.0 * em / peak); den += em * t * t; }
        }
        var p = new BeamTex { mean = (float)(sum / (S * T)), peak = (float)top, r = den > 1e-9 ? Mathf.Min((float)(num / den), 1f) * it.box.w : it.box.w };
        // the light along the beam, row by row (12-03, item G): A(t) with cone x A(t) carrying the SIFAS row's light at each t
        // (the SIFAS row adds its mean em(t) over the card's width 2 hw; the shaft's row at t, 1 - (x / r t)^2, is 4/3 r t wide:
        // A = 1.5 em hw / (r t)), r the cone's far half width as ShaftCone draws it. Item F carried only the whole beam's light,
        // spread along the arcade's vertex alpha 1 - t: where the SIFAS texture is dark (bg0010 / 11009 at 20 s, litD_01 / 02 seen
        // from next to their far ends: the SIFAS card's output there ~0, -arclightsdbg 6) the shaft still put (1 - t) x gain over
        // the frame (+43 G / +47 B over the frame drawn on the card).
        {
            float L = Mathf.Max(it.box.z - it.apex, 1e-4f), o = Mathf.Clamp(Mathf.Atan(p.r / L), 0.01f * 0.017453294f, HeadOuter), rr = Mathf.Tan(o) * L;
            var px = new Color[T];
            for (int j = 0; j < T; j++) { float t = (j + 0.5f) / T; px[j] = new Color(1.5f * rows[j] * it.box.w / (rr * t), 0f, 0f, 1f); }
            p.prof = new Texture2D(T, 1, TextureFormat.RGBAFloat, false, true) { name = "ArcSif beam profile " + bt.name, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.DontSave };
            p.prof.SetPixels(px); p.prof.Apply(false, true);
            profs.Add(p.prof);
        }
        if (Diag)
        {
            it.texMean = p.mean; it.texPeak = p.peak; it.beamR = p.r;
            Vector4 c; float gn; ShaftCone(it, out c, out gn);
            Debug.Log(string.Format(CultureInfo.InvariantCulture, "[ARCLIGHTS] beam {0}: texture {1} (wrap {2} / {3}), quad uv u {4:F3}..{5:F3} v {6:F3} (near) .. {7:F3} (far), mean {8:F3} (first tenth of the length {9:P0}), peak {10:F3}, r {11:F3} / half width {12:F3}, outer {13:F2} deg, gain {14:F2}",
                it.r.name, bt.name, bt.wrapModeU, bt.wrapModeV, uL, uR, vN, vF, p.mean, sum > 0 ? near / sum : 0, p.peak, p.r, it.box.w, Mathf.Acos(c.x) * Mathf.Rad2Deg, gn));
        }
        return p;
    }
    // the texel a sampler reads at a, by the texture's own wrap mode (a SIFAS beam quad's u runs -0.95 .. -0.05 on some stages:
    // with Clamp it reads the texture's edge column)
    static int Texel(float a, TextureWrapMode w)
    {
        int i = Mathf.FloorToInt(a * CoreRes);
        switch (w)
        {
            case TextureWrapMode.Clamp: return Mathf.Clamp(i, 0, CoreRes - 1);
            case TextureWrapMode.Mirror: { int p = ((i % (2 * CoreRes)) + 2 * CoreRes) % (2 * CoreRes); return p < CoreRes ? p : 2 * CoreRes - 1 - p; }
            case TextureWrapMode.MirrorOnce: { int p = i < 0 ? -1 - i : i; return Mathf.Min(p, CoreRes - 1); }
            default: { int p = i % CoreRes; return p < 0 ? p + CoreRes : p; }
        }
    }

    // the sprite texture read back (32-bit, as sampled), c = luma(rgb^4) x a per texel
    const int CoreRes = 128;
    float[] Core(Texture tex)
    {
        float[] c;
        if (cores.TryGetValue(tex, out c)) return c;
        var rt = RenderTexture.GetTemporary(CoreRes, CoreRes, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
        Graphics.Blit(tex, rt);
        var prev = RenderTexture.active; RenderTexture.active = rt;
        var t = new Texture2D(CoreRes, CoreRes, TextureFormat.RGBA32, false, true);
        t.ReadPixels(new Rect(0, 0, CoreRes, CoreRes), 0, 0); t.Apply(false);
        RenderTexture.active = prev; RenderTexture.ReleaseTemporary(rt);
        var px = t.GetPixels();
        if (Diag) { try { var dir = System.IO.Path.GetFullPath(ArcDance.Arg("-shotdir") ?? "shots"); System.IO.Directory.CreateDirectory(dir); System.IO.File.WriteAllBytes(System.IO.Path.Combine(dir, "arclights_tex_" + tex.name + ".png"), t.EncodeToPNG()); } catch (System.Exception e) { Debug.LogWarning("[ARCLIGHTS] tex dump: " + e.Message); } }
        Destroy(t);
        c = new float[px.Length]; var gl = new float[px.Length];
        for (int i = 0; i < px.Length; i++)
        {
            var p = px[i]; float r = p.r * p.r, g = p.g * p.g, b = p.b * p.b;
            c[i] = (0.299f * r * r + 0.587f * g * g + 0.114f * b * b) * p.a;
            gl[i] = (0.299f * p.r + 0.587f * p.g + 0.114f * p.b) * p.a;   // the visible glow: plain luma x alpha
        }
        cores[tex] = c; glows[tex] = gl;
        return c;
    }

    // CUSTOM (lead / user 12-08, flower_star_glow.png: "the stars and flower centres look weird" with Stage lights > Arcade). Which
    // SIFAS sprites become arcade lamps is the port's own mapping (names, Scan), not arcade data. 12087's stage (bg0006) names
    // the five-point stars on its flowers and set pieces LED_light_* (tex_grs_led_bg0006_02_x4), so they became round arcade LED
    // discs. The texture tells them apart: a light's glow falls off from its peak along every ray (point, disc, flare or
    // sparkle: the rise over 64 rays of 60 texels is <= 0.10 of the fall on every lamp texture the 60 stages of the Custom stage
    // picker use: fla_gen_01..05 0.005 - 0.097, fla_bg9999 / led_l_bg9999 0.045, led_l_bg0029 0.001), while a drawn figure
    // is shaded inside (its facets brighten again away from the brightest one: the bg0006 star 0.201). A figure stays the SIFAS
    // sprite, as Stage lights > Game draws it (sweep 12-08, notes/overnight/agents_1208/stg.md item 9). The whole texture is
    // read: the lamp textures hold one sprite each.
    readonly Dictionary<Texture, bool> figures = new Dictionary<Texture, bool>();
    const float FigureRise = 0.15f;
    bool Figure(Texture tex)
    {
        bool f;
        if (figures.TryGetValue(tex, out f)) return f;
        var c = Core(tex); var g = glows[tex];
        int px = 0, py = 0; float bv = -1f;   // the peak of the core term, 3 x 3 box
        for (int y = 0; y < CoreRes; y++) for (int x = 0; x < CoreRes; x++)
        {
            float s = 0f;
            for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
            {
                int yy = Mathf.Clamp(y + dy, 0, CoreRes - 1), xx = Mathf.Clamp(x + dx, 0, CoreRes - 1);
                s += c[yy * CoreRes + xx];
            }
            if (s > bv) { bv = s; px = x; py = y; }
        }
        float rise = 0f, fall = 0f;
        for (int k = 0; k < 64; k++)
        {
            float t = k * 2f * Mathf.PI / 64f, cs = Mathf.Cos(t), sn = Mathf.Sin(t);
            float first = g[py * CoreRes + px], prev = first, mn = first;
            for (int r = 1; r < 60; r++)
            {
                int x = (int)(px + r * cs), y = (int)(py + r * sn);
                if (x < 0 || y < 0 || x >= CoreRes || y >= CoreRes) break;
                float v = g[y * CoreRes + x];
                if (v > prev) rise += v - prev;
                prev = v; mn = Mathf.Min(mn, v);
            }
            fall += first - mn + 1e-6f;
        }
        f = rise / fall > FigureRise;
        if (Diag) Debug.Log(string.Format(CultureInfo.InvariantCulture, "[ARCLIGHTS] texture {0}: rise / fall {1:F3} from the peak ({2}, {3}): {4}", tex.name, rise / fall, px, py, f ? "a lit figure" : "a light"));
        figures[tex] = f;
        return f;
    }

    // TEST (-arclightsdiag): every renderer under the stage root (path, mesh, vertices, world size, material / shader) into
    // -shotdir/arclights_census.txt, to find the light fixture bodies
    static void Census(Transform root)
    {
        try
        {
            var sb = new System.Text.StringBuilder();
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
            {
                var path = r.name; for (var t = r.transform.parent; t != null && t != root; t = t.parent) path = t.name + "/" + path;
                var mf = r.GetComponent<MeshFilter>(); var sm = r as SkinnedMeshRenderer;
                var mesh = mf != null ? mf.sharedMesh : sm != null ? sm.sharedMesh : null; var m = r.sharedMaterial;
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0}\t{1}\t{2}\t{3}\t{4}\t{5}\t{6}\t{7}", path, mesh != null ? mesh.name : "-", mesh != null ? mesh.vertexCount : 0,
                    r.bounds.size.ToString("F2"), r.bounds.center.ToString("F2"), m != null ? m.name : "-", m != null && m.shader != null ? m.shader.name : "-", r.gameObject.activeInHierarchy && r.enabled ? "on" : "off"));
            }
            var dir = System.IO.Path.GetFullPath(ArcDance.Arg("-shotdir") ?? "shots"); System.IO.Directory.CreateDirectory(dir);
            System.IO.File.WriteAllText(System.IO.Path.Combine(dir, "arclights_census.txt"), sb.ToString());
        }
        catch (System.Exception e) { Debug.LogWarning("[ARCLIGHTS] census: " + e.Message); }
    }

    // the box (uv) in [umin, umax] where c >= half its maximum there, sampled 32 x 32 (wrapped)
    static bool CoreBox(float[] c, Vector2 umin, Vector2 umax, out Vector2 bmin, out Vector2 bmax)
    {
        const int G = 32;
        bmin = bmax = Vector2.zero;
        var s = new float[G * G]; float mx = 0f;
        for (int y = 0; y < G; y++) for (int x = 0; x < G; x++)
        {
            float u = Mathf.Lerp(umin.x, umax.x, (x + 0.5f) / G), w = Mathf.Lerp(umin.y, umax.y, (y + 0.5f) / G);
            int tx = ((Mathf.FloorToInt(u * CoreRes) % CoreRes) + CoreRes) % CoreRes, ty = ((Mathf.FloorToInt(w * CoreRes) % CoreRes) + CoreRes) % CoreRes;
            float f = c[ty * CoreRes + tx]; s[y * G + x] = f; mx = Mathf.Max(mx, f);
        }
        if (mx < 1e-3f) return false;
        int x0 = G, x1 = -1, y0 = G, y1 = -1;
        for (int y = 0; y < G; y++) for (int x = 0; x < G; x++)
            if (s[y * G + x] >= 0.5f * mx) { x0 = Mathf.Min(x0, x); x1 = Mathf.Max(x1, x); y0 = Mathf.Min(y0, y); y1 = Mathf.Max(y1, y); }
        bmin = new Vector2(Mathf.Lerp(umin.x, umax.x, (float)x0 / G), Mathf.Lerp(umin.y, umax.y, (float)y0 / G));
        bmax = new Vector2(Mathf.Lerp(umin.x, umax.x, (float)(x1 + 1) / G), Mathf.Lerp(umin.y, umax.y, (float)(y1 + 1) / G));
        return true;
    }

    // the scale from the core box to the sprite's glow (fill lamps): the glow area = texels of the unit's uv rect at a quarter of
    // the glow maximum or more (plain luma x alpha; the thin star rays add little area), k = sqrt(glow area / core box area), so
    // the box keeps its aspect (round lamps stay round, bars stay bars). 11001 LED_light_01 (tex_grs_fla_gen_01_x2): k 1.97
    static float GlowScale(float[] c, Vector2 umin, Vector2 umax, Vector2 bmin, Vector2 bmax, out float mean)
    {
        const int G = 64;
        float mx = 0f; var s = new float[G * G];
        for (int y = 0; y < G; y++) for (int x = 0; x < G; x++)
        {
            float u = Mathf.Lerp(umin.x, umax.x, (x + 0.5f) / G), w = Mathf.Lerp(umin.y, umax.y, (y + 0.5f) / G);
            int tx = ((Mathf.FloorToInt(u * CoreRes) % CoreRes) + CoreRes) % CoreRes, ty = ((Mathf.FloorToInt(w * CoreRes) % CoreRes) + CoreRes) % CoreRes;
            float f = c[ty * CoreRes + tx]; s[y * G + x] = f; mx = Mathf.Max(mx, f);
        }
        mean = 0f; if (mx < 1e-3f) return 1f;
        int n = 0; float sum = 0f; foreach (var f in s) if (f >= 0.25f * mx) { n++; sum += f; }
        mean = sum / Mathf.Max(n, 1);   // the sprite's mean value over its glow: the flat face's level (the same light over the same area)
        var ur = umax - umin; float rect = Mathf.Abs(ur.x * ur.y);
        float glowA = rect * n / (G * G), coreA = Mathf.Abs((bmax.x - bmin.x) * (bmax.y - bmin.y));
        return coreA < 1e-9f ? 1f : Mathf.Max(1f, Mathf.Sqrt(glowA / coreA));
    }

    // the tail table of the LED sprites (item G2): per unit uv rect, T(x) = mean over the rect of max(s - x, 0), s = luma x alpha
    // (glows), at x = k / (TailN - 1), k = 0 .. TailN - 1 (s <= 1: T = 0 beyond); one row per (texture, rect), in _ArcGlowTab
    const int TailN = 64;
    class FillUnit { public Vector3 cen, v0, Au, Av; public Vector2 w0, umin, umax; public float size, level; public int n, first, count; }
    readonly List<float[]> tailRows = new List<float[]>();
    readonly List<float> tailMax = new List<float>();
    readonly List<float[]> tailHist = new List<float[]>();
    int TailRow(float[] s, float smax)
    {
        var r = new float[TailN];
        for (int k = 0; k < TailN; k++)
        {
            float xk = smax * k / (TailN - 1); double sum = 0;
            foreach (var f in s) if (f > xk) sum += f - xk;
            r[k] = (float)(sum / s.Length);
        }
        var hist = new float[TailN];
        foreach (var f in s) hist[Mathf.Clamp(Mathf.RoundToInt(f / smax * (TailN - 1)), 0, TailN - 1)] += 1f / s.Length;
        tailRows.Add(r); tailMax.Add(smax); tailHist.Add(hist);
        return tailRows.Count - 1;
    }
    // stacked LED sprites (item G2): quads of one sprite mesh laid over the same lamp (bg0002 / 10003 LED_light_03: 4 quads per
    // flare, the core of each at the same spot) give one disc each at the same place, and the discs add up (4 x 0.53 = 2.1 there,
    // the SIFAS stack's peak 1.91) where the bloom threshold works on the sum. A group (one disc each, centres within a quarter of
    // the disc size, the same disc size) gets one tail table of the stack's summed light S (each quad's texture through its own
    // uv map, sampled 96 x 96 over the square holding every quad of the group) and its cap is shared in proportion to the item F
    // levels (share_k of the stack's level and cap, ArcSifLampMesh), ratio = the square's area / one disc's rim-weighted area
    void StackedGroups(List<FillUnit> fs, float[] glow, List<Vector3> U3, string meshName)
    {
        var used = new bool[fs.Count];
        for (int i = 0; i < fs.Count; i++)
        {
            if (used[i] || fs[i].n != 1) continue;
            var g = new List<int> { i };
            for (int j = i + 1; j < fs.Count; j++)
                if (!used[j] && fs[j].n == 1 && (fs[j].cen - fs[i].cen).magnitude < 0.25f * fs[i].size && Mathf.Abs(fs[j].size - fs[i].size) < 0.05f * fs[i].size) g.Add(j);
            if (g.Count < 2) continue;
            foreach (var j in g) used[j] = true;
            // the plane and the square: the first quad's axes, half size = the farthest quad corner from the centre
            var f0 = fs[i]; var e1 = f0.Au.normalized; var nn = Vector3.Cross(f0.Au, f0.Av).normalized; var e2 = Vector3.Cross(nn, e1).normalized;
            float h = 0f;
            foreach (var j in g)
            {
                var f = fs[j];
                foreach (var uv in new[] { f.umin, f.umax, new Vector2(f.umin.x, f.umax.y), new Vector2(f.umax.x, f.umin.y) })
                    h = Mathf.Max(h, (f.v0 + f.Au * (uv.x - f.w0.x) + f.Av * (uv.y - f.w0.y) - f0.cen).magnitude);
            }
            if (h < 1e-6f) continue;
            const int G = 96;
            var S = new float[G * G]; float smax = 0f;
            for (int y = 0; y < G; y++) for (int x = 0; x < G; x++)
            {
                var p = f0.cen + e1 * (h * (2f * (x + 0.5f) / G - 1f)) + e2 * (h * (2f * (y + 0.5f) / G - 1f));
                float sum = 0f;
                foreach (var j in g)
                {
                    var f = fs[j]; var d = p - f.v0;
                    float a11 = Vector3.Dot(f.Au, f.Au), a12 = Vector3.Dot(f.Au, f.Av), a22 = Vector3.Dot(f.Av, f.Av), b1 = Vector3.Dot(f.Au, d), b2 = Vector3.Dot(f.Av, d);
                    float det = a11 * a22 - a12 * a12; if (Mathf.Abs(det) < 1e-12f) continue;
                    float u = f.w0.x + (b1 * a22 - b2 * a12) / det, w = f.w0.y + (a11 * b2 - a12 * b1) / det;
                    if (u < Mathf.Min(f.umin.x, f.umax.x) || u > Mathf.Max(f.umin.x, f.umax.x) || w < Mathf.Min(f.umin.y, f.umax.y) || w > Mathf.Max(f.umin.y, f.umax.y)) continue;
                    int tx = ((Mathf.FloorToInt(u * CoreRes) % CoreRes) + CoreRes) % CoreRes, ty = ((Mathf.FloorToInt(w * CoreRes) % CoreRes) + CoreRes) % CoreRes;
                    sum += glow[ty * CoreRes + tx];
                }
                S[y * G + x] = sum; smax = Mathf.Max(smax, sum);
            }
            if (smax < 1e-6f) continue;
            int row = TailRow(S, smax);
            float cover = DiscCover * f0.size * f0.size, ratio = 4f * h * h / cover, lsum = 0f;
            foreach (var j in g) lsum += fs[j].level;
            foreach (var j in g)
                for (int k = fs[j].first; k < fs[j].first + fs[j].count; k++) U3[k] = new Vector3(ratio, row, lsum > 1e-6f ? fs[j].level / lsum : 1f / g.Count);
            if (Diag) Debug.Log(string.Format(CultureInfo.InvariantCulture, "[ARCLIGHTS] stacked LED group {0}: {1} quads at {2}, summed peak {3:F3}, square / disc {4:F1}, levels sum {5:F3}, tail row {6}", meshName, g.Count, f0.cen.ToString("F3"), smax, ratio, lsum, row));
        }
    }
    readonly Dictionary<string, int> tailKeys = new Dictionary<string, int>();
    Texture2D tailTex;
    int GlowRow(Texture tex, float[] c, Vector2 umin, Vector2 umax)
    {
        var key = tex.GetInstanceID() + string.Format(CultureInfo.InvariantCulture, " {0:F4} {1:F4} {2:F4} {3:F4}", umin.x, umin.y, umax.x, umax.y);
        int row;
        if (tailKeys.TryGetValue(key, out row)) return row;
        const int G = 64;
        var s = new float[G * G];
        for (int y = 0; y < G; y++) for (int x = 0; x < G; x++)
        {
            float u = Mathf.Lerp(umin.x, umax.x, (x + 0.5f) / G), w = Mathf.Lerp(umin.y, umax.y, (y + 0.5f) / G);
            int tx = ((Mathf.FloorToInt(u * CoreRes) % CoreRes) + CoreRes) % CoreRes, ty = ((Mathf.FloorToInt(w * CoreRes) % CoreRes) + CoreRes) % CoreRes;
            s[y * G + x] = c[ty * CoreRes + tx];
        }
        row = TailRow(s, 1f); tailKeys[key] = row;   // s = luma x alpha <= 1
        return row;
    }
    void BuildTailTex()
    {
        // audit 12-05 1.8: no rows (no LED sprite on this stage) also clears what an earlier MV's lights left in the globals
        if (tailRows.Count == 0) { ClearGlowTab(); return; }
        tailTex = new Texture2D(TailN, tailRows.Count, TextureFormat.RGBAFloat, false, true) { name = "SifArcLights LED tails", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave };
        var px = new Color[TailN * tailRows.Count];
        // r: T at x = g x k / 63; g: the row's range (1 for one sprite, the summed peak for a stack); b: the share of the rect's
        // samples with s nearest g x k / 63 (ArcSifLampMesh: the sprite's light through the bloom prefilter, sample by sample)
        for (int j = 0; j < tailRows.Count; j++) for (int k = 0; k < TailN; k++) px[j * TailN + k] = new Color(tailRows[j][k], tailMax[j], tailHist[j][k], 0);
        tailTex.SetPixels(px); tailTex.Apply(false);
        Shader.SetGlobalTexture("_ArcGlowTab", tailTex);
        Shader.SetGlobalFloat("_ArcGlowRows", tailRows.Count);
    }
    static void ClearGlowTab() { Shader.SetGlobalTexture("_ArcGlowTab", Texture2D.blackTexture); Shader.SetGlobalFloat("_ArcGlowRows", 0f); }
    // the flat disc's (ArcSifLampAssets.FlatDisc: a 32-gon of diameter 1, uv.x 0 at the centre .. 1 at the rim) area weighted by
    // ArcSifLampMesh's rim (1 - smoothstep(0.8, 1, uv.x)), as a fraction of its 1 x 1 box: polygon area x the integral of w(t) 2t dt
    static readonly float DiscCover = DiscCoverOf(32);
    static float DiscCoverOf(int S)
    {
        double poly = 0.5 * S * System.Math.Sin(2.0 * System.Math.PI / S) * 0.25, wsum = 0; const int K = 4096;
        for (int i = 0; i < K; i++)
        {
            double t = (i + 0.5) / K, x = System.Math.Min(System.Math.Max((t - 0.8) / 0.2, 0.0), 1.0);
            wsum += (1.0 - x * x * (3.0 - 2.0 * x)) * 2.0 * t / K;
        }
        return (float)(poly * wsum);
    }

    // A member follow shaft (spotlight_0x: a cut cone, narrow end at max y under the light, wide end at min y at the member,
    // spotlight_01 half widths 0.071 / 0.128 over y 0.215 .. -0.281) as the arcade shaft: a quad over the cone's height
    // (the SIFAS mesh has 57 vertices in rings; drawn as is, the shaft program's corner mapping would stack its triangles), the
    // light at the apex where the cone's sides meet (spotlight_01: y 0.833); the cone itself is the arcade head's (HeadCone; the SIFAS
    // cut cone's own half angle is 6.6 deg on spotlight_01), the box's half width is kept for the bounds only.
    bool FollowShape(Item it)
    {
        if (!it.mesh.isReadable) { Debug.LogWarning("[ARCLIGHTS] follow shaft mesh " + it.mesh.name + " not readable: skipped"); return false; }
        var v = it.mesh.vertices; var b = it.mesh.bounds;
        float h = b.size.y, top = b.max.y, bot = b.min.y, cx = b.center.x, wt = 0f, wb = 0f;
        if (v.Length < 4 || h <= 0f) return false;
        foreach (var p in v)
        {
            if (p.y >= top - 0.1f * h) wt = Mathf.Max(wt, Mathf.Abs(p.x - cx));
            if (p.y <= bot + 0.1f * h) wb = Mathf.Max(wb, Mathf.Abs(p.x - cx));
        }
        if (wb <= wt) { Debug.LogWarning("[ARCLIGHTS] follow shaft mesh " + it.mesh.name + " is not wider at its foot: skipped"); return false; }
        it.box = new Vector4(cx, top, bot, wb);
        it.apex = top + wt * h / (wb - wt);
        var q = new Mesh { name = "ArcSif follow quad " + it.mesh.name, hideFlags = HideFlags.DontSave };
        q.vertices = new[] { new Vector3(cx - wb, top, 0), new Vector3(cx + wb, top, 0), new Vector3(cx - wb, bot, 0), new Vector3(cx + wb, bot, 0) };
        q.colors = new[] { Color.white, Color.white, Color.white, Color.white };
        q.uv2 = new Vector2[4];
        q.triangles = new[] { 0, 1, 2, 2, 1, 3 };
        q.bounds = b;
        quads.Add(q);
        it.mesh = q;
        if (Diag) Debug.Log(string.Format(CultureInfo.InvariantCulture, "[ARCLIGHTS] follow {0}: y {1:F3} .. {2:F3}, half width {3:F3} / {4:F3}, apex y {5:F3}", it.r.name, top, bot, wt, wb, it.apex));
        return true;
    }

    // ---- the moving-head fixtures (12-03, item F; user: "arcade has spotlights that are much better, can't we replace the
    // whole thing"). Every SIFAS moving head (lit*_NN_All: [_base] / _Yrot_Ani (pan) / [_handle] / _Zrot_Ani (tilt) / _body,
    // _lenz, _bilcone; the same names on every stage, census sheets_f/census.tsv: litA 305, litB 2968, litC 1256, litD 776,
    // litE 6, lit 4 bodies) is drawn as the arcade's st104 moving head instead of its SIFAS body / handle / base (those switched
    // off with forceRenderingOff): head gk_move_head_001, yoke gk_move_head_arm_001, the box of gk_move_head_base_back under it,
    // material move_head_01 (ArcSifFixture.shader). Placed and moving with the SIFAS head: the arcade head's beam axis (the
    // lens disc's normal, 10 deg above its level rest pose) onto the SIFAS beam axis (the bilcone quad's +y, which turns with
    // _Zrot_Ani), its up onto the pan axis (_Yrot_Ani's up); the arcade lens centre at the SIFAS lens sprite's centre (the arcade
    // lens lamp the Lens kind draws there); the yoke turned by the pan only, hanging from the head's tilt pivot (the yoke's centre
    // at the head's centre height); the base under the yoke, turned as the SIFAS base. Scale: the SIFAS body's longest side over
    // the arcade head's (0.352). Each part drawn while its SIFAS part is (enabled, active).
    // The lens: the arcade head's own lens disc (gk_move_head_lens_001) in its place on the head, drawn with the Lens lamp material
    // of the SIFAS lens sprite (its colour, alpha and timing: the sprite's uv1 and vertex colour on the disc's vertices) and
    // coverage 1 (_ArcOpaque: the glass is there lit or not); the SIFAS lens sprite switched off. While the SIFAS sprite is off
    // the disc is drawn unlit (move_head_lens_01, the fixture shader).
    // Hung heads (user 12-10, 10012 bg0013 arm ends, 11022 bg0018 arch): a SIFAS head whose handle reaches from the tilt axis
    // towards +pan up (the mount above the head) hangs; the arcade yoke was always stood on its base towards -pan up, so on a
    // hung head the yoke opened upward round the head and nothing reached the mount (the head floated under the arm). The arcade
    // assembly (head, yoke, base) is now turned end over end about the beam for those: its up is the pan axis pointing away
    // from the mount (hung: -pan up). The arcade stages have no hung moving head (census of the 15 stage exports with
    // gk_move_head_arm*: all 135 stand), so this is the standing assembly as a whole, upside down. Where the SIFAS handle (with no
    // SIFAS base) reaches past the arcade yoke's foot, the arcade base box fills the space up to the mount (DrawFixtures).
    // -arcfixturehang 0: as before (TEST).
    static readonly bool HangFlip = CmdArgs.Value("-arcfixturehang") != "0";
    // Stretch to the mount (user 12-10): the SIFAS part's mesh box is not the mount (its far end runs on into the truss on 11022;
    // standing bases stand 3.5 cm lower than the arcade base's foot on most stages; bg0018_03 / bg0029 / bg0036 stems are longer
    // than the arcade yoke + base). The mount surface: the first stage triangle (StageGeometry, the moving heads' own parts left
    // out) hit by a ray along the pan axis from the tilt pivot away from the head (MountRays, at scan; kept as a distance along
    // the pan axis, so it moves with the fixture). The arcade base box is stretched (or shortened) along the axis from the yoke's
    // foot to that surface (or to the SIFAS part's end where that comes first: no hit within 2 m, or a SIFAS fixture that itself
    // stops short of any face on its axis), at most 2x its own height; past that the SIFAS mount part (the base, else the
    // handle) is drawn again so the fixture still connects. -arcfixturestretch 0: the 12-10 fix
    // only (base at its own height, the handle fill flush with the SIFAS end) (TEST). -arcfixturehang 0 turns both off.
    static readonly bool Stretch = HangFlip && CmdArgs.Value("-arcfixturestretch") != "0";
    const float StretchCap = 2f, MountRayMax = 2f;
    class Fixture { public Renderer body, handle, bas, lenz; public Transform beam, pan; public float s; public Quaternion lastArm = Quaternion.identity; public Mesh lens; public bool hung, logged, hasMount; public float reach;
        public bool hasHit, sifShown, offLogged; public float mountT; public string hitName; public Transform hitT; public Vector3 relPos, relUp; }
    // the mount hit holds while the fixture keeps its place on the hit piece (12-10, bg0036 / 11103: the litB fixtures turn over
    // with their moving set piece while the hit stage face stays; from 30 s the base reached for a face it no longer stood on):
    // the pan pivot and axis, kept in the hit renderer's space at scan, within 1 cm / 1.8 deg of where they are now
    static bool OnMount(Fixture f)
    {
        if (f.hitT == null) return false;
        return (f.hitT.TransformPoint(f.relPos) - f.pan.position).sqrMagnitude < 1e-4f && Vector3.Dot(f.hitT.TransformDirection(f.relUp).normalized, f.pan.up) > 0.9995f;
    }
    // TEST -arcfixturecam <beam name>,<distance m>[,<azimuth deg>[,<elevation deg>]]: the main camera looks at that fixture (the
    // middle of its tilt pivot and its mount end) from that distance, fov 30, near 2 cm; azimuth about world up from the side the
    // MV camera's first frame saw it from (default 0), elevation above its level (default 10). Close-ups of the mount (12-10).
    static readonly string FixCam = CmdArgs.Value("-arcfixturecam");
    Vector3 fixCamDir;
    void FixtureCam(Camera c)
    {
        var a = FixCam.Split(',');
        var f = fixtures.Find(x => x.beam.name.StartsWith(a[0], System.StringComparison.OrdinalIgnoreCase));
        if (f == null) return;
        float D = a.Length > 1 ? float.Parse(a[1], CultureInfo.InvariantCulture) : 1f, az = a.Length > 2 ? float.Parse(a[2], CultureInfo.InvariantCulture) : 0f, el = a.Length > 3 ? float.Parse(a[3], CultureInfo.InvariantCulture) : 10f;
        Vector3 m = (f.hung ? 1f : -1f) * f.pan.up, tilt = f.beam.parent.position;
        float end = f.hasHit ? Mathf.Min(f.mountT, f.reach) : f.reach;
        var target = 0.5f * (tilt + f.pan.position + m * end);
        if (fixCamDir == Vector3.zero) { var d0 = Flat(c.transform.position - target, Vector3.up); fixCamDir = d0.sqrMagnitude > 1e-6f ? d0.normalized : Vector3.forward; }
        var dir = Quaternion.AngleAxis(az, Vector3.up) * fixCamDir; dir = Quaternion.AngleAxis(el,Vector3.Cross(dir, Vector3.up).normalized) * dir;
        c.transform.position = target + dir.normalized * D; c.transform.rotation = Quaternion.LookRotation(target - c.transform.position, Vector3.up);
        c.fieldOfView = 30f; c.nearClipPlane = 0.02f;
    }
    // the mount surface of every fixture (Stretch): Moller-Trumbore against the stage triangles, the moving heads' own parts
    // (body, handle, base, lens of every fixture) skipped; the nearest hit within MountRayMax from the tilt pivot's point on the pan axis
    void MountRays(Transform root, Transform membersRoot)
    {
        if (!stageGeo) StageGeometry(root, membersRoot);
        var own = new HashSet<Renderer>();
        foreach (var f in fixtures) foreach (var r in new[] { f.body, f.handle, f.bas, f.lenz }) if (r != null) own.Add(r);
        int hits = 0;
        foreach (var f in fixtures)
        {
            if (!f.hasMount) continue;
            Vector3 m = (f.hung ? 1f : -1f) * f.pan.up, P = f.pan.position, o = P + f.pan.up * Vector3.Dot(f.beam.parent.position - P, f.pan.up);
            float best = MountRayMax; int bestRun = -1;
            for (int ri = 0; ri < sgRuns.Count; ri++)
            {
                var run = sgRuns[ri];
                if (own.Contains(run.r)) continue;
                int t1 = ri + 1 < sgRuns.Count ? sgRuns[ri + 1].start : sgT.Count / 3;
                for (int t = run.start; t < t1; t++)
                {
                    Vector3 a = sgP[sgT[t * 3]], e1 = sgP[sgT[t * 3 + 1]] - a, e2 = sgP[sgT[t * 3 + 2]] - a;
                    var pv = Vector3.Cross(m, e2); float det = Vector3.Dot(e1, pv);
                    if (Mathf.Abs(det) < 1e-12f) continue;
                    // det > 0: the face's front (Unity: clockwise, normal Cross(e1, e2)) looks back along the ray, at the head; a face
                    // culled on that side is not drawn there (12-10, bg0036 litB: a single-sided face seen from behind, 18 cm before
                    // the mount the SIFAS stem reaches, took the stretched base out of sight)
                    if (run.cull != 0 && ((det > 0f) != run.flip) != (run.cull == 2)) continue;
                    float inv = 1f / det; var tv = o - a; float u = Vector3.Dot(tv, pv) * inv;
                    if (u < 0f || u > 1f) continue;
                    var qv = Vector3.Cross(tv, e1); float v = Vector3.Dot(m, qv) * inv;
                    if (v < 0f || u + v > 1f) continue;
                    float d = Vector3.Dot(e2, qv) * inv;
                    if (d > 0f && d < best) { best = d; bestRun = ri; }
                }
            }
            if (bestRun < 0) continue;
            f.hasHit = true; f.mountT = Vector3.Dot(o + m * best - P, m); f.hitName = sgRuns[bestRun].r.name;
            f.hitT = sgRuns[bestRun].r.transform; f.relPos = f.hitT.InverseTransformPoint(P); f.relUp = f.hitT.InverseTransformDirection(f.pan.up); hits++;
        }
        Debug.Log(string.Format(CultureInfo.InvariantCulture, "[ARCLIGHTS] fixture mounts: {0} of {1} fixtures hit a stage surface within {2} m along the pan axis (stage geometry {3} renderers, {4} triangles){5}",
            hits, fixtures.Count, MountRayMax, sgRenderers, sgT.Count / 3, Stretch ? "" : " (not used: -arcfixturestretch 0)"));
    }
    bool OwnedLens(Renderer lenz)
    {
        var t = lenz.transform.parent;
        return !Keep.Contains("fixture") && Child(t, "_body") != null && Child(t, "_bilcone") != null && FixtureParts();
    }
    Mesh FixtureLens(Renderer lenz)
    {
        var sm = lenz.GetComponent<MeshFilter>().sharedMesh;
        Vector3[] v; Vector2[] uv; List<Vector2> uv1; Color[] col; int[] tri; string err;
        if (!ReadMesh(sm, out v, out uv, out uv1, out col, out tri, out err)) { Debug.LogWarning("[ARCLIGHTS] fixture lens " + sm.name + ": " + err); return null; }
        Vector2 u1 = Vector2.zero; Vector4 c = Vector4.zero;
        for (int i = 0; i < v.Length; i++) { if (uv1.Count == v.Length) u1 += uv1[i]; c += col != null && col.Length == v.Length ? (Vector4)col[i] : Vector4.one; }
        u1 /= Mathf.Max(v.Length, 1); c /= Mathf.Max(v.Length, 1);
        var src = fxLens.mesh; int n = src.vertexCount;
        var U1 = new List<Vector2>(); var U2 = new List<Vector4>(); for (int i = 0; i < n; i++) { U1.Add(u1); U2.Add(c); }
        var m = new Mesh { name = "ArcSif fixture lens on " + sm.name, hideFlags = HideFlags.DontSave };
        m.vertices = src.vertices; m.SetUVs(0, new List<Vector2>(src.uv)); m.SetUVs(1, U1); m.SetUVs(2, U2); m.colors32 = src.colors32; m.triangles = src.triangles; m.RecalculateBounds();
        quads.Add(m);
        return m;
    }
    readonly List<Fixture> fixtures = new List<Fixture>();
    readonly Dictionary<Texture, Material> fixMats = new Dictionary<Texture, Material>();
    static ArcSifLampAssets.Part fxHead, fxArm, fxBase, fxLens;
    static bool fxTried;
    static bool FixtureParts()
    {
        if (!fxTried)
        {
            fxTried = true;
            fxHead = ArcSifLampAssets.GetPart("st104", "gk_move_head_001", new Bounds());
            fxArm = ArcSifLampAssets.GetPart("st104", "gk_move_head_arm_001", new Bounds());
            fxLens = ArcSifLampAssets.GetPart("st104", "gk_move_head_lens_001", new Bounds());
            // head 001's base: the 0.37 x 0.16 x 0.35 box of the back row's bases under its yoke (x 7.29 .. 7.66, y 1.5 .. 1.657)
            fxBase = ArcSifLampAssets.GetPart("st104", "gk_move_head_base_back", new Bounds(new Vector3(7.476f, 1.575f, -10.675f), new Vector3(0.5f, 0.3f, 0.5f)));
        }
        return fxHead != null && fxArm != null && fxLens != null && fxBase != null;
    }
    static Renderer Child(Transform t, string suffix)
    {
        if (t == null) return null;
        for (int i = 0; i < t.childCount; i++)
        {
            var c = t.GetChild(i);
            // a renderer with its mesh (bg0003 / bg0006 carry lit parts whose MeshFilter has no mesh: those are not parts)
            if (c.name.EndsWith(suffix, System.StringComparison.OrdinalIgnoreCase)) { var r = c.GetComponent<MeshRenderer>(); var mf = c.GetComponent<MeshFilter>(); if (r != null && mf != null && mf.sharedMesh != null) return r; }
        }
        return null;
    }
    void AddFixture(Renderer beam)
    {
        var tilt = beam.transform.parent; if (tilt == null) return;
        var body = Child(tilt, "_body"); if (body == null || !FixtureParts()) return;
        var pan = tilt.parent; var all = pan != null ? pan.parent : null;
        var f = new Fixture { body = body, lenz = Child(tilt, "_lenz"), beam = beam.transform, pan = pan != null ? pan : tilt,
            handle = Child(pan, "_handle") ?? Child(all, "_handle"), bas = Child(all, "_base") ?? Child(pan, "_base") };
        var bm = body.GetComponent<MeshFilter>().sharedMesh;
        var sz = Vector3.Scale(bm.bounds.size, body.transform.lossyScale);
        f.s = Mathf.Max(Mathf.Abs(sz.x), Mathf.Abs(sz.y), Mathf.Abs(sz.z)) / Mathf.Max(fxHead.b.size.x, fxHead.b.size.y, fxHead.b.size.z);
        if (f.lenz != null) { f.lens = FixtureLens(f.lenz); if (f.lens == null) f.lenz = null; }
        // hung: the mount part (the base, else the handle) lies on the +pan up side of the tilt axis (an invariant of the pan turn)
        var mountR = f.bas ?? f.handle;
        if (mountR != null)
        {
            f.hung = Vector3.Dot(mountR.bounds.center - tilt.position, f.pan.up) > 0f;
            // its end on that side: from the pan pivot along the pan axis (the corners of its mesh box; kept through the pan turn)
            var mb = mountR.GetComponent<MeshFilter>().sharedMesh.bounds; float sg = f.hung ? 1f : -1f; f.reach = float.MinValue;
            for (int i = 0; i < 8; i++)
            {
                var w = mountR.transform.TransformPoint(mb.center + Vector3.Scale(mb.extents, new Vector3((i & 1) != 0 ? 1 : -1, (i & 2) != 0 ? 1 : -1, (i & 4) != 0 ? 1 : -1)));
                f.reach = Mathf.Max(f.reach, sg * Vector3.Dot(w - f.pan.position, f.pan.up));
            }
            f.hasMount = true;
        }
        foreach (var r in new[] { f.body, f.handle, f.bas, f.lenz }) if (r != null) { r.forceRenderingOff = true; Hidden(r); }
        fixtures.Add(f);
        if (Diag) Debug.Log(string.Format(CultureInfo.InvariantCulture, "[ARCLIGHTS] fixture {0}: body {1} size {2}, scale {3:F3}, handle {4}, base {5}, lens {6}, {7}",
            beam.name, body.name, sz.ToString("F3"), f.s, f.handle != null ? f.handle.name : "-", f.bas != null ? f.bas.name : "-", f.lenz != null ? f.lenz.name : "-", f.hung ? "hung" : "standing"));
    }
    static bool Shown(Renderer r, Camera c) { return r != null && r.enabled && r.gameObject.activeInHierarchy && (c.cullingMask & (1 << r.gameObject.layer)) != 0; }
    static Vector3 Flat(Vector3 v, Vector3 up) { return v - Vector3.Dot(v, up) * up; }
    Material FixMat(ArcSifLampAssets.Part p)
    {
        Material m;
        if (!fixMats.TryGetValue(p.tex, out m) || m == null)
        {
            m = new Material(fixSh) { name = "ArcSifFixture " + p.name, hideFlags = HideFlags.DontSave };
            m.SetTexture("_ArcTex", p.tex); m.SetVector("_ArcMod", p.mod);
            fixMats[p.tex] = m;
        }
        return m;
    }
    // the SIFAS part's stage terms (AS/General/Opaque _AmbientColor, _TintColor) for ArcSifFixture; Graphics.DrawMesh copies the block
    MaterialPropertyBlock termsMpb;
    MaterialPropertyBlock Terms(Renderer r)
    {
        if (termsMpb == null) termsMpb = new MaterialPropertyBlock();
        termsMpb.Clear();
        var m = r != null ? r.sharedMaterial : null;
        termsMpb.SetColor("_AmbientColor", m != null && m.HasProperty("_AmbientColor") ? m.GetColor("_AmbientColor") : new Color(1f, 1f, 1f, 0f));
        termsMpb.SetColor("_TintColor", m != null && m.HasProperty("_TintColor") ? m.GetColor("_TintColor") : Color.white);
        return termsMpb;
    }
    MaterialPropertyBlock opaqueMpb;
    void DrawFixtures(Camera c, bool useCb)
    {
        if (fixtures.Count == 0) return;
        if (opaqueMpb == null) { opaqueMpb = new MaterialPropertyBlock(); opaqueMpb.SetFloat("_ArcOpaque", 1f); }
        Vector3 headC = fxHead.b.center, armC = fxArm.b.center, lensC = fxLens.b.center, fa = fxLens.normal;
        var tiltA = new Vector3(armC.x, headC.y, armC.z); var panA = new Vector3(armC.x, fxArm.b.min.y, armC.z); var baseA = new Vector3(armC.x, fxBase.b.max.y, armC.z);
        var qHa = Quaternion.Inverse(Quaternion.LookRotation(fa, Vector3.up));
        var qAa = Quaternion.Inverse(Quaternion.LookRotation(Flat(fa, Vector3.up).normalized, Vector3.up));
        foreach (var f in fixtures)
        {
            if (!Shown(f.body, c)) continue;
            Vector3 up = HangFlip && f.hung ? -f.pan.up : f.pan.up, fs = f.beam.TransformDirection(Vector3.up).normalized, fh = Flat(fs, up);
            // the yoke: the pan only (the beam's direction across the pan axis); straight up or down along it: the last turn
            if (fh.sqrMagnitude > 1e-6f) f.lastArm = Quaternion.LookRotation(fh.normalized, up);
            var qArm = f.lastArm * qAa;
            var qHead = Quaternion.LookRotation(fs, fh.sqrMagnitude > 1e-6f ? up : -(f.lastArm * Vector3.forward)) * qHa;
            Vector3 anchor = f.lenz != null ? f.lenz.localToWorldMatrix.MultiplyPoint3x4(f.lenz.GetComponent<MeshFilter>().sharedMesh.bounds.center) : f.body.bounds.center;
            var S = Vector3.one * f.s;
            var mHead = Matrix4x4.TRS(anchor, qHead, S) * Matrix4x4.Translate(-lensC);
            var mArm = Matrix4x4.TRS(mHead.MultiplyPoint3x4(tiltA), qArm, S) * Matrix4x4.Translate(-tiltA);
            int layer = f.body.gameObject.layer;
            Graphics.DrawMesh(fxHead.mesh, mHead, FixMat(fxHead), layer, c, 0, Terms(f.body), ShadowCastingMode.Off, false);
            if (f.lens != null)
            {
                if (Shown(f.lenz, c) && Family(f.lenz.sharedMaterial) >= 0)
                {
                    var lm = LampMat(f.lenz.sharedMaterial, Kind.Lens);
                    // the lens sprite's own property block too (the timeline's colour lands there, CopyBlock), as for the other kinds
                    opaqueMpb.Clear(); opaqueMpb.SetFloat("_ArcOpaque", 1f); if (ReadBlock(f.lenz)) CopyBlock(opaqueMpb);
                    Graphics.DrawMesh(f.lens, mHead, lm, layer, c, 0, opaqueMpb, ShadowCastingMode.Off, false);
                    if (useCb) cb.DrawMesh(f.lens, mHead, lm, 0, 1, opaqueMpb);   // its emission into the light target (ArcStagePost.LightBloom)
                }
                else Graphics.DrawMesh(fxLens.mesh, mHead, FixMat(fxLens), layer, c, 0, Terms(f.body), ShadowCastingMode.Off, false);
            }
            if (Shown(f.handle, c)) Graphics.DrawMesh(fxArm.mesh, mArm, FixMat(fxArm), layer, c, 0, Terms(f.handle), ShadowCastingMode.Off, false);
            // the mount side (m, from the tilt axis towards the SIFAS base / handle end) and how far the SIFAS part reaches past the
            // arcade yoke's foot there (d); the arcade has no part between yoke and mount but its base, so with no SIFAS base the
            // arcade base fills it (the SIFAS handle's stem: bg0013 / bg0018 hung heads, d 8.6 cm at 10012 85.5 s), its far face
            // flush with the SIFAS mount when the box is longer than the space (no box poking through a thin truss)
            Vector3 m = (f.hung ? 1f : -1f) * f.pan.up, foot = mArm.MultiplyPoint3x4(panA);
            float d = f.hasMount ? Vector3.Dot(f.pan.position, m) + f.reach - Vector3.Dot(foot, m) : 0f;
            // Stretch: d is the space from the yoke's foot to the stage surface the mount ray hit, or to the SIFAS part's end when
            // that comes first (no hit, or the SIFAS part itself stops short of the surface: census 12-10, 85 of 938 fixtures end
            // 0.3 - 1.6 m before the first stage face on their axis, e.g. bg0006 litB hung under a 1.5 m gap: the arcade stays as
            // long as the SIFAS fixture); the base box spans it (scaled along the axis from its top at the foot, at most StretchCap
            // x its height); none when the foot already reaches it
            bool stretch = Stretch && f.hasMount, real = stretch && f.hasHit && OnMount(f);
            if (Diag && stretch && f.hasHit && !real && !f.offLogged && c == cam)
            {
                f.offLogged = true;
                Debug.Log(string.Format(CultureInfo.InvariantCulture, "[ARCLIGHTS] fixture {0} left its mount hit ({1}) at {2:F2} s: stretched to the SIFAS part's end from here", f.beam.name, f.hitName, Time.timeSinceLevelLoad));
            }
            if (real) d = Mathf.Min(d, Vector3.Dot(f.pan.position, m) + f.mountT - Vector3.Dot(foot, m));
            float bh = (fxBase.b.max.y - fxBase.b.min.y) * f.s, k = 1f;
            bool fill = HangFlip && f.bas == null && Shown(f.handle, c) && d > 0.005f;
            bool baseOn = stretch ? (Shown(f.bas, c) || Shown(f.handle, c)) && d > 0.005f : Shown(f.bas, c) || fill;
            if (stretch)
            {
                k = Mathf.Min(d / bh, StretchCap);
                // past the cap the SIFAS mount part is drawn again (its own renderer), so the fixture still reaches its mount
                bool sif = d > StretchCap * bh;
                if (c == cam && sif != f.sifShown) { f.sifShown = sif; var mr = f.bas ?? f.handle; if (mr != null) mr.forceRenderingOff = !sif; }
            }
            Matrix4x4 mBase = Matrix4x4.identity;
            if (baseOn)
            {
                var bf = f.bas != null ? Flat(f.bas.transform.forward, up) : Vector3.zero;
                var qBase = bf.sqrMagnitude > 1e-6f ? Quaternion.LookRotation(bf.normalized, up) : qArm;
                mBase = Matrix4x4.TRS(foot, qBase, S) * Matrix4x4.Scale(new Vector3(1f, k, 1f)) * Matrix4x4.Translate(-baseA);
                if (!stretch && fill && d < bh) mBase = Matrix4x4.Translate(-(bh - d) * m) * mBase;
                Graphics.DrawMesh(fxBase.mesh, mBase, FixMat(fxBase), layer, c, 0, Terms(f.bas ?? f.handle), ShadowCastingMode.Off, false);
            }
            if (Diag && !f.logged && c == cam && f.hasMount)
            {
                // gap: the SIFAS mount end against the arcade assembly's farthest drawn point towards it (corners of the drawn parts' boxes)
                f.logged = true;
                float arc = float.MinValue;
                System.Action<Bounds, Matrix4x4> ext = (b, M) => { for (int i = 0; i < 8; i++) arc = Mathf.Max(arc, Vector3.Dot(M.MultiplyPoint3x4(b.center + Vector3.Scale(b.extents, new Vector3((i & 1) != 0 ? 1 : -1, (i & 2) != 0 ? 1 : -1, (i & 4) != 0 ? 1 : -1))), m)); };
                ext(fxHead.b, mHead);
                if (Shown(f.handle, c)) ext(fxArm.b, mArm);
                if (baseOn) ext(fxBase.b, mBase);
                float sif = Vector3.Dot(f.pan.position, m) + f.reach;
                // the stage surface on the axis (mount ray) and the gap of what is drawn to it (with the SIFAS part when it is drawn
                // again past the cap); "-" when the ray hit nothing
                float drawn = f.sifShown ? Mathf.Max(arc, sif) : arc, srf = Vector3.Dot(f.pan.position, m) + f.mountT;
                string surf = f.hasHit ? string.Format(CultureInfo.InvariantCulture, "surface {0:F3} ({1}), surface gap {2:F3} m", srf, f.hitName, srf - drawn) : "surface -, surface gap -";
                Debug.Log(string.Format(CultureInfo.InvariantCulture, "[ARCLIGHTS] fixture {0} mount: {1}, pan up {2}, SIFAS {3} end {4:F3}, arcade end {5:F3}, gap {6:F3} m{7}, {11}, base x{12:F2}{13}, lens {8}, arcade tilt pivot {9}, SIFAS tilt pivot {10}",
                    f.beam.name, f.hung ? (HangFlip ? "hung (assembly turned)" : "hung (not turned, -arcfixturehang 0)") : "standing", f.pan.up.ToString("F2"), (f.bas ?? f.handle).name, sif, arc, sif - arc,
                    !stretch && fill ? " (arcade base fills " + d.ToString("F3", CultureInfo.InvariantCulture) + ")" : "", anchor.ToString("F3"), mHead.MultiplyPoint3x4(tiltA).ToString("F3"), f.beam.parent.position.ToString("F3"),
                    surf, baseOn ? k : 0f, f.sifShown ? ", SIFAS " + (f.bas ?? f.handle).name + " drawn again (past the cap)" : ""));
            }
        }
    }

    void OnDestroy()
    {
        Camera.onPreCull -= Draw;
        if (instance == this) instance = null;
        if (cb != null) { if (cam != null) cam.RemoveCommandBuffer(CameraEvent.AfterForwardAlpha, cb); cb.Release(); cb = null; }
        if (cbBg != null) { if (cam != null) cam.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha, cbBg); cbBg.Release(); cbBg = null; }
        if (lightRt != null) { lightRt.Release(); Destroy(lightRt); lightRt = null; }
        if (bgRt != null) { bgRt.Release(); Destroy(bgRt); bgRt = null; }
        Shader.SetGlobalFloat("_ArcBgOn", 0f);
        foreach (var it in items) if (it.r != null) it.r.forceRenderingOff = false;
        foreach (var f in fixtures) foreach (var r in new[] { f.body, f.handle, f.bas, f.lenz }) if (r != null) r.forceRenderingOff = false;
        foreach (var m in fixMats.Values) if (m != null) Destroy(m);
        foreach (var m in beamMats.Values) if (m != null) Destroy(m);
        foreach (var m in lampMats.Values) if (m != null) Destroy(m);
        foreach (var m in poolMats.Values) if (m != null) Destroy(m);
        foreach (var q in quads) if (q != null) Destroy(q);
        foreach (var q in profs) if (q != null) Destroy(q);
        if (tailTex != null) { if (Shader.GetGlobalTexture("_ArcGlowTab") == tailTex) ClearGlowTab(); Destroy(tailTex); }   // not a newer MV's table
        foreach (var q in lampMeshes.Values) if (q != null) Destroy(q);
    }

    // the arcade lamp material for a SIFAS lamp material: the SIFAS colour values copied once per frame (the ports write them
    // every frame), then the arcade lamp's own textures and material values
    Material LampMat(Material src, Kind k)
    {
        Material m; var key = new KeyValuePair<Material, Kind>(src, k);
        if (!lampMats.TryGetValue(key, out m) || m == null)
        {
            m = new Material(lampSh) { name = "ArcSifLampMesh " + src.name + " " + k, hideFlags = HideFlags.DontSave };
            lampMats[key] = m;
        }
        int fk = Time.frameCount, last;
        if (!(synced.TryGetValue(m, out last) && last == fk * 4 + 3))
        {
            synced[m] = fk * 4 + 3;
            var a = AssetOf(k);
            m.CopyPropertiesFromMaterial(src);
            m.SetFloat("_SelfTime", src.HasFloat("_SelfTime") ? src.GetFloat("_SelfTime") : 0f);   // no _SelfTime (AS/General/Transparent): no clip time; reading it logged every frame (12-08)
            int fam = Family(src);
            m.shaderKeywords = new string[0];
            m.EnableKeyword(fam == 1 ? "_ARC_COLORING" : fam == 2 ? "_ARC_FLASH" : "_ARC_GENERAL");
            foreach (var kw in new[] { "_VERTEX_COLOR_ON", "_AUTO_PLAY_ON", "_FLASH_ALL_ON" }) if (src.IsKeywordEnabled(kw)) m.EnableKeyword(kw);
            m.SetTexture("_ArcTex", a.tex); m.SetTexture("_ArcMsk", a.msk); m.SetFloat("_ArcUseMsk", a.useMask ? 1f : 0f);
            m.SetVector("_ArcMod", a.mod); m.SetFloat("_ArcATest", a.atest ? 1f : 0f); m.SetFloat("_ArcRef", a.aref);
            m.SetFloat("_ArcEmis", 10f * a.key);
            // LED lights: a flat lit face added to the frame (user 12-03; ArcSifLampMesh _ArcFlat), the others the arcade lamp body
            bool flat = k == Kind.Led;
            m.SetFloat("_ArcFlat", flat ? 1f : 0f); if (flat) m.SetFloat("_ArcEmis", LedGain);   // TEST -arcledgain (default 1)
            m.SetFloat("_ArcSrc", (float)(flat ? BlendMode.One : BlendMode.SrcAlpha)); m.SetFloat("_ArcDst", (float)(flat ? BlendMode.One : BlendMode.OneMinusSrcAlpha));
            m.renderQueue = src.renderQueue;   // in the SIFAS sprite's place in the queue: ArcSifLampMesh blends by the sprite's lit coverage (an off sprite: no lamp)
        }
        return m;
    }

    Material PoolMat(Material src)
    {
        Material m;
        if (!poolMats.TryGetValue(src, out m) || m == null)
        {
            m = new Material(poolSh) { name = "ArcSifPool " + src.name, hideFlags = HideFlags.DontSave };
            poolMats[src] = m;
        }
        int key = Time.frameCount * 4 + 2, last;   // once per frame: the SIFAS values (tint, texture placement)
        if (!(synced.TryGetValue(m, out last) && last == key)) { synced[m] = key; m.CopyPropertiesFromMaterial(src); m.renderQueue = src.renderQueue; }
        return m;
    }

    Material BeamMat(Material src)
    {
        Material m;
        if (!beamMats.TryGetValue(src, out m) || m == null)
        {
            m = new Material(shaftSh) { name = "ArcSifShaft " + src.name, hideFlags = HideFlags.DontSave };
            beamMats[src] = m;
        }
        // once per frame: the SIFAS material's current values (the ports write them every frame)
        int key = Time.frameCount * 4 + 1, last;
        if (!(synced.TryGetValue(m, out last) && last == key))
        {
            synced[m] = key;
            m.CopyPropertiesFromMaterial(src);
            m.SetFloat("_SelfTime", src.HasFloat("_SelfTime") ? src.GetFloat("_SelfTime") : 0f);   // no _SelfTime (AS/General/Transparent): no clip time; reading it logged every frame (12-08)
            m.shaderKeywords = new string[0];
            if (Family(src) == 1) m.EnableKeyword("_ARC_COLORING");
            m.SetVector("_ArcCone", HeadCone);
            foreach (var kw in new[] { "_VERTEX_COLOR_ON", "_AUTO_PLAY_ON", "_FLASH_ALL_ON" }) if (src.IsKeywordEnabled(kw)) m.EnableKeyword(kw);
            m.renderQueue = src.renderQueue;
        }
        return m;
    }

    // The SIFAS renderer's own property block: the MV timeline's material-property animation lands there, not on the shared
    // material (Unity animates a renderer's material properties through its block), so a beam or lamp the timeline dims or
    // switches off by its colour reads as on from the material alone (12-03: bg0033, 12098 at 95 s, litC_02 / 06 off in SIFAS,
    // drawn as white bars across the frame here). Those values go into this draw's block on top of the material's.
    static readonly string[] BlockVecs = { "_TintColor", "_Color", "_AmbientColor" }, BlockFloats = { "_Shift", "_Speed", "_SelfTime" }, BlockTexs = { "_MainTex", "_PaletteTex" };
    readonly MaterialPropertyBlock rblk = new MaterialPropertyBlock();
    bool ReadBlock(Renderer r)
    {
        if (!r.HasPropertyBlock()) return false;
        r.GetPropertyBlock(rblk);
        return !rblk.isEmpty;
    }
    void CopyBlock(MaterialPropertyBlock dst)
    {
        foreach (var n in BlockVecs) if (rblk.HasVector(n) || rblk.HasColor(n)) dst.SetVector(n, rblk.GetVector(n));
        foreach (var n in BlockFloats) if (rblk.HasFloat(n)) dst.SetFloat(n, rblk.GetFloat(n));
        foreach (var n in BlockTexs) if (rblk.HasTexture(n)) dst.SetTexture(n, rblk.GetTexture(n));
    }

    readonly List<Camera> displayCams = new List<Camera>();   // the stage's display cameras (PortDisplayCamera), set in Attach
    bool SubCam(Camera c)
    {
        if (c == null) return false;
        if (displayCams.Contains(c)) return true;
        return PortSplitScreen.Enabled && System.Array.IndexOf(PortSplitScreen.SubCameraTransforms, c.transform) >= 0;
    }

    void Draw(Camera c)
    {
        // the main camera, and the other cameras that render the stage: its display cameras (PortDisplayCamera, cull type Full:
        // the main camera's mask, into the LED screen's texture) and the split-screen sub cameras (PortSplitScreen). 12-03 item G,
        // bg0032 / 11054 at 72.5 s: the green and purple star LEDs Game shows on the big screen are the stage's LED_light sprites
        // seen by its display camera; switched off and redrawn for the main camera only, the screen showed their bare sockets
        // (-arclightskeep led brought them back; no lamp unit of the main camera's view lay there). These cameras get the lamps,
        // beams and fixtures drawn for them (Graphics.DrawMesh to that camera); the light target and its bloom stay the main
        // camera's (cb).
        bool main = c == cam;
        if (this == null || !isActiveAndEnabled || !(main || SubCam(c))) return;
        if (main && FixCam != null) FixtureCam(c);
        TurnBillboards(c);
        int drawn = 0, beams = 0, np = 0;
        // the light target: the camera's size and MSAA, its depth buffer (PostFX.DepthTarget), made for this frame first
        if (main) PostFX.EnsureTargets();
        var ct = PostFX.ColorTarget; var dt = PostFX.DepthTarget;
        if (main) { cb.Clear(); cbBg.Clear(); lightReady = false; }
        // CUSTOM Look > Glow off (PostFX.GlowOn): no light bloom, so no light target and no frame copy for the LED discs' bloom cap
        // (with the SIFAS bloom off PostFX leaves the cap open: the discs keep the sprite's whole light)
        bool useCb = main && ct != null && dt != null && PostFX.GlowOn;
        if (useCb)
        {
            if (lightRt == null || lightRt.width != ct.width || lightRt.height != ct.height || lightRt.antiAliasing != ct.antiAliasing || !lightRt.IsCreated())
            {
                if (lightRt != null) { lightRt.Release(); Destroy(lightRt); }
                lightRt = new RenderTexture(ct.width, ct.height, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
                    { name = "SifArcLights light target", antiAliasing = ct.antiAliasing, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave };
                lightRt.Create();
            }
            // the frame under the LED discs for their bloom cap (ArcSifLampMesh, _ArcBgTex): a half-size copy before the transparent
            // queue, for this camera's draw only (_ArcBgOn back to 0 at the end of cb: the display cameras see none)
            int bw = Mathf.Max(1, ct.width / 2), bh = Mathf.Max(1, ct.height / 2);
            if (bgRt == null || bgRt.width != bw || bgRt.height != bh || !bgRt.IsCreated())
            {
                if (bgRt != null) { bgRt.Release(); Destroy(bgRt); }
                bgRt = new RenderTexture(bw, bh, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
                    { name = "SifArcLights background", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave };
                bgRt.Create();
            }
            cbBg.Blit(new RenderTargetIdentifier(ct), new RenderTargetIdentifier(bgRt));
            cbBg.SetRenderTarget(new RenderTargetIdentifier(ct), new RenderTargetIdentifier(dt));
            cbBg.SetGlobalTexture("_ArcBgTex", new RenderTargetIdentifier(bgRt));
            cbBg.SetGlobalFloat("_ArcBgOn", 1f);
            cb.SetRenderTarget(new RenderTargetIdentifier(lightRt), new RenderTargetIdentifier(dt));
            cb.ClearRenderTarget(false, true, Color.clear);
            cb.SetGlobalFloat("_ArcLightPass", 1f);   // ArcSifLampMesh pass 1 draws only here (the camera's own draw of it discards)
            lightReady = true;
        }
        for (int ii = 0; ii < items.Count; ii++)   // by index: the item id is ii + 1 (items.IndexOf per item was O(N^2), audit 12-05 part 3)
        {
            var it = items[ii];
            var r = it.r;
            if (OnlyIds.Count > 0 && !OnlyIds.Contains(ii + 1)) continue;   // TEST -arcshaftonly
            if (r == null || !r.enabled || !r.gameObject.activeInHierarchy || (c.cullingMask & (1 << r.gameObject.layer)) == 0) continue;
            var src = r.sharedMaterial;
            if (Family(src) < 0) continue;
            mpb.Clear();
            bool blk = ReadBlock(r);
            if (blk) CopyBlock(mpb);
            Material m; var mesh = it.mesh;
            if (it.kind == Kind.Beam) BeamUse(it, src, blk && rblk.HasTexture("_MainTex") ? rblk.GetTexture("_MainTex") : null);   // this frame's beam texture
            if (Shaft(it.kind)) { m = BeamMat(src); Vector4 cone; float gain; ShaftCone(it, out cone, out gain); mpb.SetVector("_ArcBox", it.box); mpb.SetFloat("_ArcApex", it.apex); mpb.SetVector("_ArcCone", cone); mpb.SetFloat("_ArcGain", gain); Prof(it, mpb); mpb.SetFloat("_ArcDbgId", ii + 1); beams++; }
            else if (it.kind == Kind.Pool) m = PoolMat(src);
            else { m = LampMat(src, it.kind); mesh = it.lamp; }
            Graphics.DrawMesh(mesh, r.localToWorldMatrix, m, r.gameObject.layer, c, 0, mpb, ShadowCastingMode.Off, false);
            if (useCb)
            {
                if (np == cbProps.Count) cbProps.Add(new MaterialPropertyBlock());
                var pb = cbProps[np++]; pb.Clear();
                if (blk) CopyBlock(pb);
                if (Shaft(it.kind)) { Vector4 cone; float gain; ShaftCone(it, out cone, out gain); pb.SetVector("_ArcBox", it.box); pb.SetFloat("_ArcApex", it.apex); pb.SetVector("_ArcCone", cone); pb.SetFloat("_ArcGain", gain); Prof(it, pb); }
                // pass 1 of the pool (its light, additive) and of the lamp (no depth write)
                cb.DrawMesh(mesh, r.localToWorldMatrix, m, 0, Shaft(it.kind) ? 0 : 1, pb);
            }
            drawn++;
        }
        DrawFixtures(c, useCb);
        if (useCb) { cb.SetGlobalFloat("_ArcLightPass", 0f); cb.SetGlobalFloat("_ArcBgOn", 0f); cb.SetRenderTarget(new RenderTargetIdentifier(ct), new RenderTargetIdentifier(dt)); }
        if (Diag && main) LedModelDump(c);
        if (Diag && main && Time.unscaledTime >= nextDiag)
        {
            nextDiag = Time.unscaledTime + DiagEvery;
            foreach (var it in items)
            {
                if (!Shaft(it.kind) || it.r == null || !it.r.enabled || !it.r.gameObject.activeInHierarchy) continue;
                var src = it.r.sharedMaterial; var M = it.r.localToWorldMatrix;
                Vector3 a = M.MultiplyPoint3x4(new Vector3(it.box.x, it.box.y, 0)), b = M.MultiplyPoint3x4(new Vector3(it.box.x, it.box.z, 0)), l = M.MultiplyPoint3x4(new Vector3(it.box.x, it.apex, 0));
                float L = (b - l).magnitude; Vector4 hc; float hg; ShaftCone(it, out hc, out hg);
                Color tint = src != null && src.HasProperty("_TintColor") ? src.GetColor("_TintColor") : Color.magenta;
                if (ReadBlock(it.r)) Debug.Log(string.Format(CultureInfo.InvariantCulture, "[ARCLIGHTS] block t {0:F2} {1}: _TintColor {2}, _Color {3}, _MainTex {4}", MvPlayer.TraceTime, it.r.name,
                    rblk.HasVector("_TintColor") || rblk.HasColor("_TintColor") ? rblk.GetVector("_TintColor").ToString("F3") : "-", rblk.HasVector("_Color") || rblk.HasColor("_Color") ? rblk.GetVector("_Color").ToString("F3") : "-", rblk.HasTexture("_MainTex") && rblk.GetTexture("_MainTex") != null ? rblk.GetTexture("_MainTex").name : "-"));
                Debug.Log(string.Format(CultureInfo.InvariantCulture, "[ARCLIGHTS] shaft t {0:F2} id {20} {1} {2} {3} fam {4} kw [{5}] tint ({6:F3} {7:F3} {8:F3} {9:F3}) a {10} b {11} l {12} r {13:F3} L {14:F3} cosO {15:F5} cam {16:F2} layer {17} screen a {18} b {19} facing {21:F3}",
                    MvPlayer.TraceTime, it.kind, it.r.name, src != null ? src.name : "null", Family(src), src != null ? string.Join(",", src.shaderKeywords) : "", tint.r, tint.g, tint.b, tint.a,
                    a.ToString("F2"), b.ToString("F2"), l.ToString("F2"), hc.y * L, L, hc.x, (c.transform.position - a).magnitude, it.r.gameObject.layer, c.WorldToViewportPoint(a).ToString("F2"), c.WorldToViewportPoint(b).ToString("F2"), items.IndexOf(it) + 1, Facing(it, c)));
            }
            foreach (var it in items)   // the lamps: on / off, block tint, where their lamp mesh lands on screen
            {
                if (!Lamp(it.kind) || it.r == null || it.lamp == null) continue;
                var bb = it.lamp.bounds; var w = it.r.localToWorldMatrix.MultiplyPoint3x4(bb.center);
                bool blk = ReadBlock(it.r);
                Debug.Log(string.Format(CultureInfo.InvariantCulture, "[ARCLIGHTS] lamp t {0:F2} id {1} {2} {3} on {4} active {5} layer {6} queue {7} block tint {8} mat tint {9} kw [{10}] centre {11} viewport {12}",
                    MvPlayer.TraceTime, items.IndexOf(it) + 1, it.kind, it.r.name, it.r.enabled, it.r.gameObject.activeInHierarchy, it.r.gameObject.layer, it.r.sharedMaterial.renderQueue,
                    blk && (rblk.HasVector("_TintColor") || rblk.HasColor("_TintColor")) ? rblk.GetVector("_TintColor").ToString("F3") : "-",
                    it.r.sharedMaterial.HasProperty("_TintColor") ? it.r.sharedMaterial.GetColor("_TintColor").ToString("F3") : "-", string.Join(",", it.r.sharedMaterial.shaderKeywords), w.ToString("F2"), c.WorldToViewportPoint(w).ToString("F2"))
                    + " palette " + (blk && rblk.HasTexture("_PaletteTex") && rblk.GetTexture("_PaletteTex") != null ? "block " + rblk.GetTexture("_PaletteTex").name : it.r.sharedMaterial.HasProperty("_PaletteTex") && it.r.sharedMaterial.GetTexture("_PaletteTex") != null ? "mat " + it.r.sharedMaterial.GetTexture("_PaletteTex").name : "none")
                    + " global " + (Shader.GetGlobalTexture("_PaletteTex") != null ? Shader.GetGlobalTexture("_PaletteTex").name : "none")
                    + " idST " + (it.r.sharedMaterial.HasProperty("_ColorIdTex") ? it.r.sharedMaterial.GetVector("_ColorIdTex_ST").ToString("F3") : "-")
                    + " shift " + (blk && rblk.HasFloat("_Shift") ? rblk.GetFloat("_Shift") : it.r.sharedMaterial.HasProperty("_Shift") ? it.r.sharedMaterial.GetFloat("_Shift") : -1f).ToString(CultureInfo.InvariantCulture)
                    + " lampmesh " + it.lamp.bounds.size.ToString("F2") + " C " + DiagColour(it));
            }
            Debug.Log(string.Format(CultureInfo.InvariantCulture, "[ARCLIGHTS] t {0:F2}: {1} drawn ({2} beams) of {3}", MvPlayer.TraceTime, drawn, beams, items.Count));
        }
    }
}
