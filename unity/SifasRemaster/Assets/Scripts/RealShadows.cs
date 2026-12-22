using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

// CUSTOM real member shadows (Look > Shadows, user 2026-11-29; notes/shadows/). Not in SIFAS, which draws only a soft blob
// under each foot (MemberShadow.cs). Unity's built-in shadow map: one fixed directional "stage" light; the members cast.
// The SIFAS stage shaders are unlit and never read Unity shadows, so the shadow is laid on top by a receiver drawn with
// SifasRemaster/FloorShadow (multiply):
//   -shadowrecv plane (default): an invisible plane at the members' floor height. Members on raised parts cast onto the
//                                floor level; steps, stairs and props get none.
//   -shadowrecv stage:           each opaque stage mesh drawn once more with a depth offset: shadows fall on the real
//                                stage surfaces (steps, stairs, props), at the cost of drawing the stage twice.
// Moved out of Remaster.cs (the -remaster plus PoC, 2.2), which keeps them on by default (-rmshadows 0 = off).
// Off = the game's blob shadows and the project's shadow settings: frames identical to before.
// Arcade look (user 12-04, notes/arcade_coverage/shadow_tiles/NOTES.md "Shadow plan"): the light runs along the first character
// light of the song's arcade stage rig (ShadowRig: its own arcade stage, else the group default) and the floor multiply is
// that rig's floor shadow colour at strength 1, soft edged (PCF, as the arcade filters); a stage without a rig keeps the fixed
// light (68 deg, yaw 25, purple 0.55, soft). Never on an arcade stage: ArcShadow draws the arcade's own shadow there (no double shadows), whatever
// Look > Shadows says. The SIFAS outfits receive it too (MemberShadowRecv).
// Flags: -shadows 1|0 (wins over the setting), -shadowrecv plane|stage, -shadowres 0..3 (Low..VeryHigh, 3),
//   -shadowcasc 1|2|4 (4), -rmshadowstr <0..1> (0.55), -rmshadowangle (68), -rmshadowyaw (25),
//   -rmshadowdist (m, 45), -shadowprops 1 (non-member objects cast too; default members only). Cost: -frametimelog <warmup s> logs [FRAMETIME] windows and a summary (with or without shadows).
//   Debug: -shadowdump (log every caster and stray skinned vertices), -shadowcastonly <name part> (only those renderers cast),
//   -shadowplaney <m> (plane height above the lowest member slot, 0.01), -shadowqueue <q> (TEST: the receiver's render queue).
// The SIFAS foot blobs go through MemberBlobs (hidden while this or ArcShadow draws a member shadow).
// Members the game hides (PortCulling moves their renderers to the Invisible layer, still enabled) cast no shadow: the light's
// culling mask leaves that layer out (built-in pipeline: shadow casters are culled by the light's mask, not the camera's).
// Known limit: the receiver writes depth (ShadowCaster pass, needed for Unity's screen-space shadow mask), so inside the plane
// (2 x the 14 m fade radius) the camera depth texture used by the DOF and soft particles sees the invisible plane too.
[DefaultExecutionOrder(1001)]   // after Remaster (1000) and the member scripts: floor and new renderers from this frame
public class RealShadows : MonoBehaviour
{
    // as every other Arg helper: "" when the flag is the last argument (a trailing -frametimelog / -shadowdump was ignored, audit 12-05 Part 2 #8)
    static string Arg(string n) { return CmdArgs.After(n); }
    static float FArg(string n, float d) { float v; return float.TryParse(Arg(n) ?? "", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) ? v : d; }

    // the flag wins; then the remaster PoC (plus: on unless -rmshadows 0); then the setting (MvSettings.Shadows, off with -originalui)
    public static bool Wanted
    {
        get
        {
            var f = Arg("-shadows");
            if (f == "1") return true;
            if (f == "0") return false;
            if (Remaster.Mode == "plus") return Arg("-rmshadows") != "0";
            return MvSettings.Shadows;
        }
    }

    Transform membersT, stageT;
    GameObject arcMap;   // the outfits' shadow map in the arcade look (ArcShadow.AttachLight); the floor keeps Unity's shadow
    Light shadowLight; Transform floorPlane; Material recvMat; Renderer floorRend;
    readonly List<KeyValuePair<Renderer, Renderer>> stageRecv = new List<KeyValuePair<Renderer, Renderer>>();   // stage renderer -> its receiver copy
    Renderer[] blobs = new Renderer[0];   // hidden with forceRenderingOff (never .enabled, which the game and ArcDance own)
    readonly List<Renderer> bodies = new List<Renderer>();   // member skinned meshes: the fade centre
    readonly Dictionary<Renderer, ShadowCastingMode> propCast = new Dictionary<Renderer, ShadowCastingMode>();   // non-member casters switched off
    int scanNo, sceneLogs; bool active, stageMode, dumped; float nextScan; int floorLog, strayLogs; Mesh bakeMesh; readonly HashSet<Renderer> seenCasters = new HashSet<Renderer>();
    string MemberOf(Transform t) { while (t != null && t.parent != membersT) t = t.parent; return t != null ? t.name : "?"; }

    // project shadow settings, restored when the last MV that changed them goes (a direct MV -> MV may already have set them)
    static object[] projectShadows;
    static int users;
    bool counted;

    // the light while shadows are on (MemberShadowRecv copies its screen-space shadow mask), null otherwise
    public static Light ActiveLight { get; private set; }
    // the receivers' darkening: shadow colour (1 = none) x strength
    public static Color ShadowColor { get; private set; }
    public static float Strength { get; private set; }

    public static RealShadows Apply(GameObject host, Transform members, Transform stage)
    {
        if (members == null) return null;
        var r = host.AddComponent<RealShadows>();
        r.membersT = members; r.stageT = stage;
        if (Arg("-frametimelog") != null) host.AddComponent<FrameTimeLog>();
        return r;
    }

    void TurnOn()
    {
        var sh = Resources.Load<Shader>("Shaders/RemasterFloorShadow");
        if (sh == null || !sh.isSupported) { Debug.LogError("[SHADOWS] receiver shader missing/unsupported"); enabled = false; return; }
        if (projectShadows == null)
            projectShadows = new object[] { QualitySettings.shadows, QualitySettings.shadowResolution, QualitySettings.shadowDistance, QualitySettings.shadowCascades, QualitySettings.shadowProjection };
        if (!counted) { users++; counted = true; }
        // soft (PCF) in both looks: the arcade filters too (ArcShadow.cginc: 4 x 4 bilinear taps, a soft edge a few texels wide);
        // Unity's Hard is one unfiltered tap: staircase blocks and acne on SIFAS outfits in close-ups (user 12-04 recording
        // 093839, notes/arcade_coverage/shadow_tiles/filter_test.png).
        QualitySettings.shadows = ShadowQuality.All;
        QualitySettings.shadowResolution = (ShadowResolution)Mathf.Clamp((int)FArg("-shadowres", 3f), 0, 3);
        QualitySettings.shadowDistance = FArg("-rmshadowdist", 45f);
        int casc = (int)FArg("-shadowcasc", 4f);
        QualitySettings.shadowCascades = casc >= 4 ? 4 : casc >= 2 ? 2 : 1;
        QualitySettings.shadowProjection = ShadowProjection.StableFit;
        if (shadowLight == null)
        {
            var lg = new GameObject("RealShadowLight");
            lg.transform.SetParent(transform, false);
            shadowLight = lg.AddComponent<Light>();
            shadowLight.type = LightType.Directional; shadowLight.intensity = 1f; shadowLight.color = Color.white;
            shadowLight.shadowStrength = 1f; shadowLight.shadowBias = 0.04f; shadowLight.shadowNormalBias = 0.3f;
            // fixed stage light, steep (short shadows under the feet like overhead stage spots); the arcade look turns it below
            lg.transform.rotation = Quaternion.Euler(FArg("-rmshadowangle", 68f), FArg("-rmshadowyaw", 25f), 0f);
            shadowLight.cullingMask = ~(1 << PortCulling.InvisibleLayer);   // hidden members cast no shadow
        }
        shadowLight.shadows = LightShadows.Soft;
        if (recvMat == null)
        {
            recvMat = new Material(sh) { hideFlags = HideFlags.DontSave };
            recvMat.SetFloat("_Strength", FArg("-rmshadowstr", 0.55f));
            // TEST: the receiver's queue (default the shader's Geometry+10 = 2010). Under an arcade stage ArcStageOrder puts the
            // stage's list-0 meshes at 2001.. after the member blocks, so a floor drawn after 2010 covers the receiver's multiply
            // (notes/arcade_coverage/shadow_tiles/NOTES.md)
            if (Arg("-shadowqueue") != null) recvMat.renderQueue = (int)FArg("-shadowqueue", 2010f);
        }
        var col = new Color(0.55f, 0.52f, 0.68f, 1f); float str = FArg("-rmshadowstr", 0.55f); string look;
        {
            string why; var st = ShadowRig.StageFor(ArcDance.LiveId, out why);
            Vector3 d; Color c;
            if (ArcShade.CharLight0(st, out d) && ShadowRig.FloorShadowColor(st, out c))
            {
                shadowLight.transform.rotation = Quaternion.LookRotation(d.normalized, Mathf.Abs(d.normalized.y) > 0.99f ? Vector3.forward : Vector3.up);
                col = c; str = 1f;
                if (arcMap == null && membersT != null && !ArcStageModel.Built)
                {   // the outfits read the members-only map (12-04 morning: Unity's screen-space mask)
                    arcMap = new GameObject("RealShadowOutfitMap"); arcMap.transform.SetParent(transform, false);
                    if (ArcShadow.AttachLight(arcMap, membersT.parent, d, "SIFAS stage, " + st) == null) { Destroy(arcMap); arcMap = null; }
                }
                look = "arcade look " + st + " (" + why + "), light " + d.normalized.ToString("F3") + ", colour " + c.r.ToString("F3") + " " + c.g.ToString("F3") + " " + c.b.ToString("F3");
            }
            else look = "arcade look " + st + " (" + why + "): no light or export, fixed light";
        }
        recvMat.SetColor("_ShadowColor", col); recvMat.SetFloat("_Strength", str);
        ShadowColor = col; Strength = str;
        stageMode = Arg("-shadowrecv") == "stage" && stageT != null;
        if (stageMode)
        {
            recvMat.SetFloat("_OffF", -1f); recvMat.SetFloat("_OffU", -2f); recvMat.SetFloat("_StencilWrite", 64f);
            if (stageRecv.Count == 0) BuildStageReceivers();
            foreach (var kv in stageRecv) if (kv.Value != null) kv.Value.enabled = kv.Key != null && kv.Key.enabled && kv.Key.gameObject.activeInHierarchy;
        }
        else
        {
            recvMat.SetFloat("_OffF", 0f); recvMat.SetFloat("_OffU", 0f); recvMat.SetFloat("_StencilWrite", 0f);
            if (floorPlane == null)
            {
                var plane = GameObject.CreatePrimitive(PrimitiveType.Quad);
                Destroy(plane.GetComponent<Collider>());
                plane.name = "RealShadowFloor";
                plane.transform.SetParent(transform, true);
                plane.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
                plane.transform.localScale = new Vector3(28f, 28f, 1f);   // the shader's fade radius (14 m) either side: no larger depth footprint than needed
                floorRend = plane.GetComponent<MeshRenderer>();
                floorRend.sharedMaterial = recvMat; floorRend.receiveShadows = true; floorRend.shadowCastingMode = ShadowCastingMode.Off;
                floorPlane = plane.transform;
            }
            floorRend.enabled = true;
        }
        shadowLight.enabled = true;
        ActiveLight = shadowLight;
        MemberBlobs.Want(this, true);   // the SIFAS foot blobs (ShadowComponent toe shadows) off while real shadows are on
        scanNo = 0; ScanCasters();
        active = true;
        Debug.Log("[SHADOWS] on: receiver " + (stageMode ? "stage (" + stageRecv.Count + " meshes)" : "plane") + ", res " + QualitySettings.shadowResolution + ", "
            + QualitySettings.shadowCascades + " cascades, soft, " + QualitySettings.shadowDistance + " m; blob shadow renderers hidden=" + blobs.Length + ", non-member casters off=" + propCast.Count + "; " + look);
    }

    // a receiver copy of every opaque, static stage mesh (skinned / transparent / effect parts are left out)
    void BuildStageReceivers()
    {
        int skipped = 0;
        foreach (var mr in stageT.GetComponentsInChildren<MeshRenderer>(true))
        {
            var mf = mr.GetComponent<MeshFilter>();
            var mats = mr.sharedMaterials;
            if (mf == null || mf.sharedMesh == null || mats.Length == 0 || mats.Any(m => m == null || m.renderQueue >= 2450)) { skipped++; continue; }
            var go = new GameObject(mr.name + "_ShadowRecv");
            go.transform.SetParent(mr.transform, false);
            go.layer = mr.gameObject.layer;
            go.AddComponent<MeshFilter>().sharedMesh = mf.sharedMesh;
            var rr = go.AddComponent<MeshRenderer>();
            rr.sharedMaterials = Enumerable.Repeat(recvMat, mf.sharedMesh.subMeshCount).ToArray();
            rr.receiveShadows = true; rr.shadowCastingMode = ShadowCastingMode.Off;
            rr.lightProbeUsage = LightProbeUsage.Off; rr.reflectionProbeUsage = ReflectionProbeUsage.Off;
            stageRecv.Add(new KeyValuePair<Renderer, Renderer>(mr, rr));
        }
        Debug.Log("[SHADOWS] stage receivers: " + stageRecv.Count + " meshes (" + skipped + " transparent/empty left out)");
    }

    void TurnOff()
    {
        if (arcMap != null) { Destroy(arcMap); arcMap = null; }
        if (shadowLight != null) shadowLight.enabled = false;
        if (ActiveLight == shadowLight) ActiveLight = null;
        if (floorRend != null) floorRend.enabled = false;
        foreach (var kv in stageRecv) if (kv.Value != null) kv.Value.enabled = false;
        foreach (var b in blobs) if (b != null) b.forceRenderingOff = false;
        blobs = new Renderer[0];
        MemberBlobs.Want(this, false);   // shown again unless ArcShadow still draws
        foreach (var kv in propCast) if (kv.Key != null) kv.Key.shadowCastingMode = kv.Value;
        propCast.Clear();
        Restore();
        active = false;
        Debug.Log("[SHADOWS] off");
    }

    void Restore()
    {
        if (!counted) return;
        counted = false;
        if (--users == 0 && projectShadows != null)
        {
            QualitySettings.shadows = (ShadowQuality)projectShadows[0]; QualitySettings.shadowResolution = (ShadowResolution)projectShadows[1];
            QualitySettings.shadowDistance = (float)projectShadows[2]; QualitySettings.shadowCascades = (int)projectShadows[3];
            QualitySettings.shadowProjection = (ShadowProjection)projectShadows[4];
        }
    }

    // member renderers cast (arcade outfits, HD girls and swapped outfits are attached after the MV starts: rescanned)
    void ScanCasters()
    {
        bodies.Clear();
        // SIFAS blob shadows: the toe shadows themselves are MemberBlobs' (found by structure, every second); this name test
        // hides any other "shadow" renderer as before. The whole-scene scans (these, non-member casters) run every 5th member
        // scan (5 s).
        // One scene query serves both (was two FindObjectsByType a scan: CODEBASE audit 12-05 Part 3), unsorted.
        bool scene = scanNo++ % 5 == 0;
        Renderer[] all = null; var sw = scene && sceneLogs < 2 ? System.Diagnostics.Stopwatch.StartNew() : null;
        if (scene)
        {
            all = FindObjectsByType<Renderer>(FindObjectsSortMode.None);
            var bl = new List<Renderer>();
            foreach (var r in all)
            {
                if (r == floorRend || MemberBlobs.IsBlob(r)) continue;
                foreach (var m in r.sharedMaterials)
                    if (m != null && m != recvMat && (m.name.IndexOf("shadow", System.StringComparison.OrdinalIgnoreCase) >= 0 || m.shader.name.IndexOf("shadow", System.StringComparison.OrdinalIgnoreCase) >= 0)) { bl.Add(r); break; }
            }
            blobs = bl.ToArray();
        }
        bool dump = Arg("-shadowdump") != null && !dumped; dumped = true;
        if (Arg("-shadowdump") != null)   // every renderer (hidden ones too) that would draw into the shadow map
            foreach (var r in Resources.FindObjectsOfTypeAll<Renderer>())
                if (r != null && r.enabled && r.gameObject.activeInHierarchy && r.shadowCastingMode != ShadowCastingMode.Off && r.gameObject.scene.IsValid() && seenCasters.Add(r))
                    Debug.Log("[SHADOWS] live caster " + r.GetType().Name + " " + r.transform.root.name + ".../" + r.transform.parent?.name + "/" + r.name + " cast=" + r.shadowCastingMode
                        + " flags=" + r.gameObject.hideFlags + " member=" + r.transform.IsChildOf(membersT) + " mats=" + string.Join(",", r.sharedMaterials.Select(m => m == null ? "null" : m.shader.name)));
        // -shadowdump: also every scan, any enabled skinned mesh whose deformed vertices reach far from its member (stray casters)
        if (Arg("-shadowdump") != null && strayLogs < 60)
            foreach (var r in membersT.GetComponentsInChildren<SkinnedMeshRenderer>(false))
            {
                if (!r.enabled) continue;
                if (bakeMesh == null) bakeMesh = new Mesh();
                r.BakeMesh(bakeMesh, true);
                var v = bakeMesh.vertices; if (v.Length == 0) continue;
                var mn = Vector3.positiveInfinity; var mx = Vector3.negativeInfinity; int far = 0;
                var l2w = r.transform.localToWorldMatrix;
                var c0 = r.rootBone != null ? r.rootBone.position : r.transform.position;
                for (int k = 0; k < v.Length; k++)
                {
                    var w = l2w.MultiplyPoint3x4(v[k]); mn = Vector3.Min(mn, w); mx = Vector3.Max(mx, w);
                    if ((w - c0).magnitude > 2.5f) far++;
                }
                if (far > 0 || (mx - mn).magnitude > 3f)
                {
                    strayLogs++;
                    Debug.Log("[SHADOWS] stray t=" + Time.time.ToString("F1") + " " + r.transform.parent?.name + "/" + r.name + " in " + r.transform.root.name + "/" + MemberOf(r.transform)
                        + " verts=" + v.Length + " far=" + far + " min=" + mn.ToString("F2") + " max=" + mx.ToString("F2"));
                }
            }
        foreach (var r in membersT.GetComponentsInChildren<Renderer>(true))
        {
            if (dump) Debug.Log("[SHADOWS] caster " + r.GetType().Name + " " + r.transform.parent?.name + "/" + r.name + " en=" + r.enabled + " act=" + r.gameObject.activeInHierarchy
                + " cast=" + r.shadowCastingMode + " size=" + r.bounds.size.ToString("F2") + " mats=" + string.Join(",", r.sharedMaterials.Select(m => m == null ? "null" : m.name + "|" + m.shader.name + "|" + m.renderQueue)));
            var only = Arg("-shadowcastonly");   // debug: only renderers whose name contains this cast
            var want = only == null || r.name.Contains(only) ? ShadowCastingMode.On : ShadowCastingMode.Off;
            if (r.shadowCastingMode != want) r.shadowCastingMode = want;
            if (r.receiveShadows) r.receiveShadows = false;
            if (r is SkinnedMeshRenderer) bodies.Add(r);
        }
        // members only (default): anything else that casts (stage props, poles, lights) is switched off while shadows are on,
        // else a prop out of shot lays long stray lines over the floor. -shadowprops 1 keeps them.
        if (scene && Arg("-shadowprops") != "1")
            foreach (var r in all)
            {
                if (r == null || r.shadowCastingMode == ShadowCastingMode.Off || r.transform.IsChildOf(membersT)) continue;   // (the host is EntryPoint, which also holds the stage: our own plane and receivers never cast)
                if (!propCast.ContainsKey(r)) propCast.Add(r, r.shadowCastingMode);
                r.shadowCastingMode = ShadowCastingMode.Off;
            }
        FloorLayer();
        if (sw != null) { sceneLogs++; Debug.Log("[SHADOWS] scene scan: " + all.Length + " renderers, " + sw.Elapsed.TotalMilliseconds.ToString("F2") + " ms (with the member scan)"); }
        nextScan = Time.unscaledTime + 1f;
    }

    // A transparent layer lying on the members' floor (10089 bg0027: the animated flowers dis_01/main mat_dis_logo_gen_alb_00 at
    // queue 3000, and LED_panel_04) draws after the Geometry+10 receiver and covers its shadow; Unity gives no shadow to a
    // receiver past queue 2500 (tested: -shadowqueue 3001 drew nothing). On such a floor the plane takes FloorShadowArc instead,
    // at the layer's queue + 1: the same light, colour and strength from the members-only map the outfits read (arcMap).
    // Found by bounds, every scan: an enabled stage renderer with a material past 2500, flat (height < 0.1 m) within 0.1 m of the
    // floor, under the members' centre.
    Material arcRecvMat; int layerQ = -1;
    void FloorLayer()
    {
        if (stageMode || floorRend == null || stageT == null) return;
        int q = 0; string what = null;
        if (arcMap != null && floorPlane != null)
        {
            var c = recvMat.GetVector("_Center"); float fy = floorPlane.position.y;
            foreach (var r in stageT.GetComponentsInChildren<Renderer>(false))
            {
                if (!r.enabled || r.forceRenderingOff) continue;
                var b = r.bounds;
                if (b.size.y > 0.1f || Mathf.Abs(b.center.y - fy) > 0.1f || c.x < b.min.x || c.x > b.max.x || c.z < b.min.z || c.z > b.max.z) continue;
                foreach (var m in r.sharedMaterials)
                    if (m != null && m.renderQueue > 2500 && m.renderQueue > q) { q = m.renderQueue; what = r.name + " " + m.name; }
            }
        }
        if (q == layerQ) return;
        layerQ = q;
        if (q > 0)
        {
            var sh = Resources.Load<Shader>("Shaders/RemasterFloorShadowArc");
            if (sh == null || !sh.isSupported) { Debug.LogWarning("[SHADOWS] FloorShadowArc missing: the floor layer covers the shadow"); return; }
            if (arcRecvMat == null) arcRecvMat = new Material(sh) { hideFlags = HideFlags.DontSave };
            arcRecvMat.renderQueue = q + 1;
            floorRend.sharedMaterial = arcRecvMat;
        }
        else floorRend.sharedMaterial = recvMat;
        Debug.Log("[SHADOWS] floor layer: " + (q > 0 ? what + " at queue " + q + ": receiver FloorShadowArc at " + (q + 1) : "none: receiver FloorShadow"));
    }

    void LateUpdate()
    {
        bool want = Wanted && !ArcStageModel.Built;   // an arcade stage draws the arcade's own shadow (ArcShadow) instead
        if (want != active) { if (want) TurnOn(); else TurnOff(); }
        if (!active) return;
        if (Time.unscaledTime >= nextScan) ScanCasters();
        MemberBlobs.Sync();
        foreach (var b in blobs) if (b != null && !b.forceRenderingOff) b.forceRenderingOff = true;
        // floor height = the lowest member slot (slots stand on the stage floor); centre = the members' visible meshes
        // (the slots stay at the stage origin: the dance moves the bones, not the slot)
        float y = float.MaxValue; int n = 0;
        foreach (Transform s in membersT)
        {
            if (!s.gameObject.activeInHierarchy || !s.name.StartsWith("Member")) continue;
            y = Mathf.Min(y, s.position.y); n++;
        }
        if (n == 0) return;
        Vector3 c = Vector3.zero; int nb = 0;
        int inv = PortCulling.InvisibleLayer;
        foreach (var r in bodies)
            if (r != null && r.enabled && r.gameObject.activeInHierarchy && r.gameObject.layer != inv) { c += r.bounds.center; nb++; }
        c = nb > 0 ? c / nb : Vector3.zero;
        recvMat.SetVector("_Center", c);
        if (arcRecvMat != null) { arcRecvMat.SetVector("_Center", c); arcRecvMat.SetColor("_ShadowColor", ShadowColor); arcRecvMat.SetFloat("_Strength", Strength); }
        if (stageMode)
        {
            // receivers follow their stage part's visibility (the timeline shows / hides stage parts)
            foreach (var kv in stageRecv)
            {
                if (kv.Value == null) continue;
                bool on = kv.Key != null && kv.Key.enabled && kv.Key.gameObject.activeInHierarchy;
                if (kv.Value.enabled != on) kv.Value.enabled = on;
            }
        }
        else floorPlane.position = new Vector3(c.x, y + FArg("-shadowplaney", 0.01f), c.z);
        if (Arg("-shadowstagedump") != null && floorLog == 300 && stageT != null)   // TEST: what draws on the stage after the receiver
            foreach (var r in stageT.GetComponentsInChildren<Renderer>(false))
                if (r.enabled && r.gameObject.layer != inv)
                    Debug.Log("[SHADOWS] stage " + r.GetType().Name + " " + r.transform.parent?.name + "/" + r.name + " y " + r.bounds.center.y.ToString("F2") + " size " + r.bounds.size.ToString("F1")
                        + " mats " + string.Join(",", r.sharedMaterials.Select(m => m == null ? "null" : m.name + "|" + m.shader.name + "|q" + m.renderQueue)));
        if (floorLog++ % 600 == 0) Debug.Log("[SHADOWS] members' centre " + c.ToString("F3") + ", floor " + y.ToString("F3") + " (" + n + " members)");
    }

    void OnDestroy()
    {
        if (ActiveLight == shadowLight) ActiveLight = null;
        if (recvMat != null) Destroy(recvMat);
        if (arcRecvMat != null) Destroy(arcRecvMat);
        if (bakeMesh != null) Destroy(bakeMesh);
        foreach (var b in blobs) if (b != null) b.forceRenderingOff = false;
        // the non-member casters switched off go back to their own mode, as in TurnOff (DEEP audit 12-05 1.8: a renderer that
        // outlives this component, e.g. a prop kept across a direct MV -> MV, stayed without its shadow)
        foreach (var kv in propCast) if (kv.Key != null) kv.Key.shadowCastingMode = kv.Value;
        propCast.Clear();
        MemberBlobs.Want(this, false);
        Restore();
    }
}

// -frametimelog <warmup s>: CPU frame time (unscaled delta) per 120-frame window, plus the GPU time where the platform
// reports it (FrameTimingManager, PlayerSettings frame timing stats), and a summary when the MV ends.
public class FrameTimeLog : MonoBehaviour
{
    readonly List<float> cpu = new List<float>(), gpu = new List<float>();
    readonly FrameTiming[] ft = new FrameTiming[1];
    float warm; int win; double winSum;

    void Start()
    {
        var a = CmdArgs.All; int i = System.Array.IndexOf(a, "-frametimelog"); float w;
        warm = i >= 0 && i + 1 < a.Length && float.TryParse(a[i + 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out w) ? w : 5f;
        warm += Time.realtimeSinceStartup;
    }

    void Update()
    {
        FrameTimingManager.CaptureFrameTimings();
        if (Time.realtimeSinceStartup < warm) return;
        float ms = Time.unscaledDeltaTime * 1000f;
        cpu.Add(ms); winSum += ms;
        if (FrameTimingManager.GetLatestTimings(1, ft) == 1 && ft[0].gpuFrameTime > 0) gpu.Add((float)ft[0].gpuFrameTime);
        if (++win == 120) { Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[FRAMETIME] {0:F2} ms/frame", winSum / 120)); win = 0; winSum = 0; }
    }

    static string Stats(List<float> v)
    {
        if (v.Count == 0) return "n/a";
        var s = v.OrderBy(x => x).ToList();
        return string.Format(System.Globalization.CultureInfo.InvariantCulture, "mean {0:F2} median {1:F2} p95 {2:F2} ms (n {3})", v.Average(), s[s.Count / 2], s[(int)(s.Count * 0.95)], s.Count);
    }

    void OnDestroy() { Debug.Log("[FRAMETIME] summary cpu " + Stats(cpu) + " | gpu " + Stats(gpu)); }
}
