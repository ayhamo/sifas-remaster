using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

// Arcade stage scene spot lights (switch -arcstage, ArcStageModel; with the show only): the lit term of the spot heads on the lit
// stage programs: the light prepass (ArcStage.shader / ArcStageWater.shader PreSpot, every enabled head) and the two vPointLights
// slots of the 0x1x variants (Point, _StL*). Trace: notes/arcade_stage/README.md "Spot lights", "Spot prepass".
//   heads   FUN_140257a20: per type-3 gimmick row (table order), per model node whose name starts with the row's +0x38 prefix (node
//           table order), one ll3::VolumeLight (FUN_14025ce30); row byte 0x52 != 1 (every st104 row) -> scene spot light
//           FUN_14011d0f0(scene, 3, 3, 0), created disabled (FUN_14011df50, struct byte 0x4d = 0).
//   params  FUN_14025d630: cone (inner 0, outer = row +0x48 angle / 2 in radians), length L = row +0x44; per frame FUN_14025d820 ->
//           FUN_14025d410 / FUN_14025d200: position = the node's world translation, direction = its normalized Z row (scale
//           removed), near = L, far = L + 1, exponent 1 (ctor); colour = s_imageColorSpotlight[gimmick +0x140] through
//           FUN_14011c0c0 (float -> byte), intensity = gimmick +0x230 (the spot fade, ArcStageShow.Intensity); on = intensity > 0
//           (FUN_140257290; FUN_140255e30 switches every head off when the row stops).
//   push    FUN_14011d800: colour = colB + (colA - colB) dimmer +0x144 (FUN_14011c170, bytes, then the / 255 table), intensity
//           +0xd4, FUN_14030d050 attenuation (scale -1 / (far^e - near^e), bias far^e / (far^e - near^e)). colB (entry +0x10) of a
//           spot is DAT_140852f30 = bytes (0, 0, 0, 255) from the create FUN_14011d0f0 and is never written for it (FUN_14025d630 /
//           FUN_14025d200 / FUN_14025d820 copy it unchanged; only colA takes the s_imageColorSpotlight colour), so the colour is
//           colA x dimmer (alpha 1); dimmer 1.0 for 1430 (no type-60 records). The shaders only see the pushed colour.
//   slots   LightSpace FUN_14035dd90 lists the enabled lights in registration order (light_data.lgt records first, FUN_14025f570,
//           then the gimmicks' heads); the stage's ModelRenderer gathers the local lights with mask 0xffffffff (no group test),
//           sphere test against its bounds (the whole stage), no sort; FUN_14033c720 uploads them in that order and the lit pixel
//           programs read slots 0 and 1. So slot 0 = the lgt point light (st104 has one), slot 1 = the first enabled head.
//           The stage renderer takes the local-light path (ModelRenderer prepare FUN_1402ee9b0: flags 0x107 when model +0x6c0 > 0
//           or Context +0xcf == 0; hooked on 1430: 104_sunshinenight +0x6c0 = 12, Context +0xcf = 1). +0x6c0 is the count of the
//           model's draw parts whose material has byte +0x8c set and +0x8d clear (FUN_140344790 via FUN_1402e6fb0); Context +0xcf
//           is the view's +0xe0 (FUN_14033e3d0), 1 from ll3::scSetup slot 10 (FUN_140115470) at the live's view setup.
//   cone    FUN_14033c720: (cos inner, cos outer, inner, outer); the pixel factor is in ArcStage.shader Point(). The cosines come
//           from the exe's table cosine FUN_14031da80 (257 entries, step 2 pi / 256, linear between them: cos 7.5 deg = 0.991379
//           as hooked, not 0.991445), ArcCos below.
//   prepass the lit stage draws (the 0x2xx variants) get the spots only through the light prepass: one SpotLightVolume
//           (bl::gfx, vtable 0x74b248) per enabled scene spot light, param setup FUN_14030ed10 -> vSpotLight[5] = view position
//           (light +0x18) and w = light +0x24, colour = light +0x5c (rgb) with w = intensity +0xd4 x +0xd0 (1), att = light +0x84
//           (exp, scale, bias), view direction (light +0x28), cone (cos +0xa0, cos +0xa4, +0xa0, +0xa4); PS acaf3eaf (ArcStage.shader
//           PreSpot). Hooked on 1430 (17.2 s: 1 volume, 20.5 s: 4; idx 18 draws into the R11G11B10 target): colour (1, 1, 1, 1),
//           att (1, -1, 9) = near 8, far 9, cone (1, 0.991379, 0, 0.1309). So every enabled head reaches the stage, not just slot 1.
//   shafts  every type-3 scene light owns a volume (light ctor FUN_14030cd90 -> FUN_14030e530, light +0xe0) whose draw
//           FUN_14030f060 renders sh_custom light_volume_spot_shaft_billboard for each enabled head (hooked on 1430: 17 draws at
//           35 s, 4 at 95 s, 10 at 110 s, 66-330 per 500 ms around 60 s and 8-270 around 75 s): ArcShaft.shader has the mesh,
//           constants and state. The core draw (vFlareSize) needs volume +0x130 > 0; it is 0 on every hooked draw.
//   cull    the prepass renderer FUN_14030a480 queries the LightSpace with flags 0x207 (FUN_14035e330): bit 9 keeps only list
//           entries whose +4 is 0, and FUN_14030d840 draws the prepass volume and the shaft of each light it returns. Entry +4 is
//           light +0xb4, stored by FUN_14035dd90 after the per-frame light update FUN_14030d110 (writer hooked with a DR1 write
//           watch on 1430: rip 30d1a2, called from 35debb): bounding sphere = (position, far = L + 1); +0xb0 bit 1 set -> 0; else
//           FUN_1402f2200 against the view's six world planes (view +0x350, FUN_1402f2140 from the view's near 0.1 / far 400 /
//           projection (fov 30, 16:9 hooked) and camera matrix): dot(n, c) + d < -radius on any plane -> 1 (culled); inside -> 0,
//           then the distance / screen-size fade FUN_14030d390 (+0xc0..+0xcc), 1 if it reaches 0. Hooked on every spot: +0xb0 = 1
//           (bit 1 clear), fades all 0 (+0xd0 = 1). So a head lights the prepass and draws its shaft only while its sphere touches
//           the camera frustum: Cull() below, per camera (Camera.onPreCull). The vPointLights slots query 0x107 (no bit 9): unfiltered.
public class ArcStageSpots : MonoBehaviour
{
    [System.Serializable] class NodeRec { public string name; }
    [System.Serializable] class RowRec { public int id, type; public string attach; public float[] vol; public int[] volb; }
    [System.Serializable] class ShowFile { public NodeRec[] nodes; public RowRec[] gimmicks; }
    [System.Serializable] class StageFile { public float[] points; }

    class Head { public int row; public string node; public float len, cosOuter, outer; }

    readonly List<Head> heads = new List<Head>();
    Transform root;
    int lgtPoints;
    int lastHead = -2;   // diag: the head in slot 1, logged on change
    Material shaftMat;
    Mesh shaftMesh;
    int shaftCount;
    readonly List<Vector3> sv = new List<Vector3>();
    readonly List<Color> sc = new List<Color>();
    readonly List<Vector4> su0 = new List<Vector4>(), su1 = new List<Vector4>(), su2 = new List<Vector4>();
    readonly List<int> si = new List<int>();
    static readonly Vector3[] Corner = { new Vector3(1, -1, 0), new Vector3(-1, 1, 0), new Vector3(1, -1, 1), new Vector3(-1, 1, 1) };
    static readonly int[] CornerIdx = { 0, 1, 2, 1, 3, 2 };

    static readonly bool Diag = ArcDance.Arg("-arcstageshowdiag") != null;
    static readonly bool Off = ArcDance.Arg("-arcstagenospots") != null;   // test switch: no spot lights (slots as ArcStageModel set them, no prepass spots)
    const int MaxPre = 64;   // ArcStage.shader _StSp* array size
    readonly Vector4[] pPos = new Vector4[MaxPre], pCol = new Vector4[MaxPre], pAtt = new Vector4[MaxPre], pDir = new Vector4[MaxPre], pCone = new Vector4[MaxPre];
    int preCount;
    bool preWarned;
    // enabled heads of the current step (OnStep), filtered per camera in Cull
    readonly Vector4[] cPos = new Vector4[MaxPre], cCol = new Vector4[MaxPre], cAtt = new Vector4[MaxPre], cDir = new Vector4[MaxPre], cCone = new Vector4[MaxPre];
    readonly Head[] cHead = new Head[MaxPre];
    readonly float[] cRad = new float[MaxPre];
    int candCount;
    double stepT;
    bool camLogged;   // diag: the camera and the candidates' plane distances once, at 17.2 s
    readonly Plane[] planes = new Plane[6];

    public static void Attach(GameObject go, Transform root, string dir)
    {
        if (!ArcStageShow.On || Off) return;
        var showPath = Path.Combine(dir, "show.json");
        var c = go.AddComponent<ArcStageSpots>();
        try { c.Build(showPath, Path.Combine(dir, "arcstage.json"), root); }
        catch (System.Exception e) { Debug.LogError("[ARCSTAGE] spots " + dir + ": " + e); Destroy(c); return; }
        ArcStageShow.Stepped += c.OnStep;
        ArcStageShow.Restarted += c.OnRestart;
        Camera.onPreCull += c.Cull;
        var sh = Resources.Load<Shader>("Shaders/ArcShaft");
        if (sh == null || !sh.isSupported) { Debug.LogError("[ARCSTAGE] ArcShaft shader missing: spot shafts off"); return; }
        c.shaftMat = new Material(sh) { name = "ArcShaft", hideFlags = HideFlags.DontSave, renderQueue = 3010 };   // screen layer 10 (30f060 submits there): after layer 9 (ArcStageOrder)
        c.shaftMesh = new Mesh { name = "ArcShaft" }; c.shaftMesh.MarkDynamic();
    }

    void Build(string showPath, string stagePath, Transform r)
    {
        root = r;
        var sf = JsonUtility.FromJson<ShowFile>(File.ReadAllText(showPath));
        var st = JsonUtility.FromJson<StageFile>(File.ReadAllText(stagePath));
        lgtPoints = st.points != null ? st.points.Length / 10 : 0;
        foreach (var g in sf.gimmicks)
        {
            if (g.type != 3 || string.IsNullOrEmpty(g.attach) || g.vol == null || g.vol.Length < 2) continue;
            if (g.volb != null && g.volb.Length > 2 && g.volb[2] == 1) continue;   // 0x52 == 1: volume only, no scene light
            float outer = g.vol[1] * 0.017453294f * 0.5f;   // FUN_14025d630: degrees * 0.017453294, half
            foreach (var n in sf.nodes)
                if (n.name.StartsWith(g.attach, System.StringComparison.Ordinal))
                    heads.Add(new Head { row = g.id, node = n.name, len = g.vol[0], outer = outer, cosOuter = ArcCos(outer) });
        }
        Debug.Log(string.Format(CultureInfo.InvariantCulture, "[ARCSTAGE] spots: {0} scene spot lights (heads), {1} lgt point light(s) before them", heads.Count, lgtPoints));
    }

    void OnDestroy()
    {
        ArcStageShow.Stepped -= OnStep;
        ArcStageShow.Restarted -= OnRestart;
        Camera.onPreCull -= Cull;
        Shader.SetGlobalFloat("_StSpN", 0f);
        if (shaftMesh != null) Destroy(shaftMesh);
        if (shaftMat != null) Destroy(shaftMat);
    }

    void OnRestart() { if (this != null) OnStep(0); }

    // after each controller step: slots after the lgt point lights take the enabled heads in creation order; every enabled head
    // is a prepass / shaft candidate (registration order, as the volumes are drawn), culled per camera in Cull
    void OnStep(double t)
    {
        if (this == null) return;
        int slot = lgtPoints, first = -1;
        candCount = 0; stepT = t;
        float rs = root.lossyScale.x;
        for (int i = 0; i < heads.Count; i++)
        {
            var h = heads[i];
            float k = ArcStageShow.Intensity(h.row);
            if (!(k > 0f)) continue;
            Matrix4x4 w;
            if (!ArcStageShow.NodeWorld(h.node, out w)) continue;
            Vector3 p = w.GetColumn(3), z = ((Vector3)w.GetColumn(2)).normalized;
            // arcade Y-up world -> stage root local (Unity = (-x, y, z)) -> Unity world
            var pu = root.TransformPoint(new Vector3(-p.x, p.y, p.z));
            var du = root.TransformDirection(new Vector3(-z.x, z.y, z.z)).normalized;
            var c = ArcStageShow.RowColor(h.row, "spot");
            var col = new Vector4(Col(c.r), Col(c.g), Col(c.b), k);
            var att = Att(h.len, h.len + 1f, 1f);
            var cone = new Vector4(1f, h.cosOuter, 0f, h.outer);   // cos(inner 0) = 1
            if (slot < 2)
            {
                Set(slot, pu, du, col, att, cone);
                if (first < 0) first = i;
                slot++;
            }
            if (candCount < MaxPre)
            {
                cPos[candCount] = new Vector4(pu.x, pu.y, pu.z, 0); cCol[candCount] = col; cAtt[candCount] = att;
                cDir[candCount] = new Vector4(du.x, du.y, du.z, 0); cCone[candCount] = cone; cHead[candCount] = h;
                cRad[candCount] = (h.len + 1f) * rs;   // bounding sphere radius = far (FUN_14030d110, light +0x90)
                candCount++;
            }
            else if (!preWarned) { preWarned = true; Debug.LogWarning("[ARCSTAGE] spots: more than " + MaxPre + " enabled heads, prepass list full"); }
        }
        for (; slot < 2; slot++) Clear(slot);
        if (Diag && first != lastHead)
        {
            lastHead = first;
            string c0 = first >= 0 ? string.Format(CultureInfo.InvariantCulture, " colour {0:F4} {1:F4} {2:F4} x {3:F4}", cCol[0].x, cCol[0].y, cCol[0].z, cCol[0].w) : "";
            Debug.Log(string.Format(CultureInfo.InvariantCulture, "[ARCSTAGE] spots t {0:F2}: first enabled head {1}{2}, {3} enabled heads", t, first >= 0 ? heads[first].row + "/" + heads[first].node : "none", c0, candCount));
        }
    }

    // FUN_14030d110 / FUN_1402f2200 per camera: the enabled heads whose sphere (position, far) is not behind any of the six frustum
    // planes light the prepass (_StSp*) and draw a shaft; the globals hold for this camera's render
    void Cull(Camera cam)
    {
        if (this == null || root == null) return;
        if ((cam.cullingMask & (1 << root.gameObject.layer)) == 0) return;
        GeometryUtility.CalculateFrustumPlanes(cam, planes);
        sv.Clear(); sc.Clear(); su0.Clear(); su1.Clear(); su2.Clear(); si.Clear();
        shaftCount = 0; preCount = 0;
        for (int i = 0; i < candCount; i++)
        {
            Vector3 c = cPos[i];
            bool inside = true;
            for (int k = 0; k < 6 && inside; k++) if (planes[k].GetDistanceToPoint(c) < -cRad[i]) inside = false;
            if (!inside) continue;
            pPos[preCount] = cPos[i]; pCol[preCount] = cCol[i]; pAtt[preCount] = cAtt[i]; pDir[preCount] = cDir[i]; pCone[preCount] = cCone[i];
            preCount++;
            if (shaftMat != null) AddShaft(c, cDir[i], cHead[i], cCol[i]);
        }
        Shader.SetGlobalVectorArray("_StSpPos", pPos); Shader.SetGlobalVectorArray("_StSpCol", pCol); Shader.SetGlobalVectorArray("_StSpAtt", pAtt);
        Shader.SetGlobalVectorArray("_StSpDir", pDir); Shader.SetGlobalVectorArray("_StSpCone", pCone);
        Shader.SetGlobalFloat("_StSpN", preCount);
        if (Diag && stepT >= 17.2 && !camLogged)
        {
            camLogged = true;
            float rs = root.lossyScale.x;
            Vector3 cp = root.InverseTransformPoint(cam.transform.position), cf = root.InverseTransformDirection(cam.transform.forward);
            var sb = new System.Text.StringBuilder(string.Format(CultureInfo.InvariantCulture,
                "[ARCSTAGE] spotcull cam t {0:F3}: arcade pos {1:F3} {2:F3} {3:F3} fwd {4:F4} {5:F4} {6:F4} fov {7:F3} aspect {8:F4} near {9} far {10} scale {11}",
                stepT, -cp.x, cp.y, cp.z, -cf.x, cf.y, cf.z, cam.fieldOfView, cam.aspect, cam.nearClipPlane, cam.farClipPlane, rs));
            for (int i = 0; i < candCount; i++)
            {
                Vector3 lp = root.InverseTransformPoint(cPos[i]); float md = 1e9f;
                for (int k = 0; k < 6; k++) md = Mathf.Min(md, planes[k].GetDistanceToPoint(cPos[i]));
                sb.Append(string.Format(CultureInfo.InvariantCulture, " | {0:F2} {1:F2} {2:F2} r {3:F2} min plane {4:F2}", -lp.x, lp.y, lp.z, cRad[i] / rs, md / rs));
            }
            Debug.Log(sb.ToString());
        }
        if (Diag && stepT > 16.3 && stepT < 23.3)
            Debug.Log(string.Format(CultureInfo.InvariantCulture, "[ARCSTAGE] spotcull t {0:F3} f{1} {2}: enabled {3} in frustum {4}", stepT, Time.frameCount, cam.name, candCount, preCount));
        if (DumpTo > 0f && stepT >= DumpFrom && stepT <= DumpTo && stepT != dumpedT)
        {
            // test aid -arcspotdump <from> <to> (song s): the prepass list as the arcade's vSpotLight cb (stghook mode 7 "prepass
            // idx 18": view position (camera space, arcade units, -z ahead), colour x w, att, view direction, cone)
            dumpedT = stepT;
            float rs = root.lossyScale.x; var V = cam.worldToCameraMatrix;
            var sb = new System.Text.StringBuilder(string.Format(CultureInfo.InvariantCulture, "[ARCSTAGE] spotdump t {0:F3} n {1}", stepT, preCount));
            for (int i = 0; i < preCount; i++)
            {
                Vector3 vp = V.MultiplyPoint((Vector3)pPos[i]) / rs, vd = V.MultiplyVector((Vector3)pDir[i]).normalized;
                sb.Append(string.Format(CultureInfo.InvariantCulture, " | p {0:F2} {1:F2} {2:F2} c {3:F4} {4:F4} {5:F4} {6:F3} a {7:F1} {8:F3} {9:F3} d {10:F4} {11:F4} {12:F4} k {13:F4} {14:F4}",
                    vp.x, vp.y, vp.z, pCol[i].x, pCol[i].y, pCol[i].z, pCol[i].w, pAtt[i].x, pAtt[i].y, pAtt[i].z, vd.x, vd.y, vd.z, pCone[i].y, pCone[i].w));
            }
            Debug.Log(sb.ToString());
        }
        if (shaftMesh != null && si.Count > 0) DrawShafts(cam);
    }
    static readonly float DumpFrom = DumpArg(0), DumpTo = DumpArg(1);
    double dumpedT = -1;
    static float DumpArg(int k)
    {
        var a = CmdArgs.All; int i = System.Array.IndexOf(a, "-arcspotdump"); float v;
        return i >= 0 && i + 1 + k < a.Length && float.TryParse(a[i + 1 + k], NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : -1f;
    }

    // FUN_14030f060: vShaftPos[0] = position, [1] = position + direction x L, w = tan(outer) x L; colour (the light's, alpha 1)
    // x min(intensity +0xd4, 1) on all four components
    void AddShaft(Vector3 pu, Vector3 du, Head h, Vector4 col)
    {
        float s = Mathf.Min(col.w, 1f);
        var a = new Vector4(pu.x, pu.y, pu.z, Mathf.Tan(h.outer) * h.len);
        var e = pu + du * h.len;
        var b = new Vector4(e.x, e.y, e.z, h.cosOuter);
        var cc = new Vector4(col.x * s, col.y * s, col.z * s, s);
        int bs = sv.Count;
        for (int k = 0; k < 4; k++)
        {
            sv.Add(Corner[k]); sc.Add(new Color(1, 1, 1, k < 2 ? 1 : 0));
            su0.Add(a); su1.Add(b); su2.Add(cc);
        }
        foreach (var x in CornerIdx) si.Add(bs + x);
        shaftCount++;
    }

    void DrawShafts(Camera cam)
    {
        shaftMesh.Clear();
        shaftMesh.SetVertices(sv); shaftMesh.SetColors(sc);
        shaftMesh.SetUVs(0, su0); shaftMesh.SetUVs(1, su1); shaftMesh.SetUVs(2, su2);
        shaftMesh.SetTriangles(si, 0, false);
        shaftMesh.bounds = new Bounds(Vector3.zero, Vector3.one * 100000f);
        Graphics.DrawMesh(shaftMesh, Matrix4x4.identity, shaftMat, root.gameObject.layer, cam, 0, null, ShadowCastingMode.Off, false);
    }

    // FUN_14011c0c0 (float -> byte) then FUN_14011c170 (colB black: colA x dimmer, dimmer 1 here) and the / 255 table
    static float Col(float x) { return ArcStageShow.FloatByte(x) / 255f; }

    // FUN_14030d050(near, far, exp): (exp, scale -1 / (far^e - near^e), bias far^e / (far^e - near^e))
    static Vector4 Att(float near, float far, float e)
    {
        double ne = System.Math.Pow(near, e), fe = System.Math.Pow(far, e);
        return new Vector4(e, (float)(-1.0 / (fe - ne)), (float)(fe / (fe - ne)), 0);
    }

    // FUN_14031da80: table cosine. x 683565248 (2^32 / 2 pi as float) truncated to an int; the top 8 bits pick the entry, the low
    // 24 bits lerp to the next (x 2^-24); entries cos(float(i x 2 pi / 256)) (FUN_14031df20, 257 of them)
    internal static float ArcCos(float a)
    {
        uint u = (uint)(long)(a * 683565248f);
        int i = (int)(u >> 24); float fr = u & 0xffffff;
        float c0 = (float)System.Math.Cos((float)(i * 0.00390625 * 6.2831854820251465));
        float c1 = (float)System.Math.Cos((float)((i + 1) * 0.00390625 * 6.2831854820251465));
        return c0 + fr * (c1 - c0) * 5.960464477539063e-08f;
    }

    static void Set(int i, Vector3 pos, Vector3 dir, Vector4 col, Vector4 att, Vector4 cone)
    {
        Shader.SetGlobalVector("_StLPos" + i, new Vector4(pos.x, pos.y, pos.z, 0));
        Shader.SetGlobalVector("_StLCol" + i, col);
        Shader.SetGlobalVector("_StLAtt" + i, att);
        Shader.SetGlobalVector("_StLDir" + i, new Vector4(dir.x, dir.y, dir.z, 0));
        Shader.SetGlobalVector("_StLCone" + i, cone);
    }

    static void Clear(int i)
    {
        Shader.SetGlobalVector("_StLPos" + i, Vector4.zero); Shader.SetGlobalVector("_StLCol" + i, Vector4.zero);
        Shader.SetGlobalVector("_StLAtt" + i, new Vector4(1, 0, 0, 0));
        Shader.SetGlobalVector("_StLDir" + i, Vector4.zero); Shader.SetGlobalVector("_StLCone" + i, Vector4.zero);
    }
}
