using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// The arcade's member shadow on the stage (arcade stages, ArcStageModel; notes/arcade_coverage/st006/NOTES.md "Shadows", traced
// in ll3.exe with stghook modes 11 / 12). One shadow map a frame:
//   map      6144 x 3072 R16G16_FLOAT + D24S8 depth (DAT_140b4d240 = 0: full size), cleared to (1, 0), border (1, 1, 1, 1)
//   casters  the members' meshes only (about 75 draws, skinned and rigid parts; no stage mesh), cull none, depth LESS_EQUAL,
//            no depth bias; PS 07183132 x = z/w + min(max(|ddx|, |ddy|), 0.1) (ArcShadowCast.shader)
//   light    the ShadowCaster main entry (FUN_140118560 / ctor FUN_140117ea0; update FUN_140307630 mode 2, path 3078a4): the
//            light's direction (+0x28; the stage's first character directional light, hooked on st006), box = the members'
//            bbox (FUN_14011e280 -> FUN_1400c5480 flag 0: per member whose sphere passes the camera frustum with radius 1.2,
//            centre + 0.8 x (off.x, 0, off.z) +- 1.2; off = table entry +0x14, on st006 the light direction), centre C, diag
//            = |max - min|, eye = C - dir diag / 2, view = LookAt RH (eye, C, up y; FUN_14025c1d0), ortho over the 8 box corners
//            in view space (width / height = their x / y range), near 0.5, far diag (FUN_1402ec8e0), D3D z in [0, 1]
//   receive  the lit stage programs' dir light 0 (diffuse and specular) x shadow (ArcStage.shader ArcShadow): 4 x 4 taps of
//            the bilinear map, step vShadowParam.z = 1/3072 from uv - 1.5 step, lit when depth >= saturate(z) - 0.001,
//            shadow = lit / 16 (vShadowParam = (0.8, 0.001, 1/3072, 100); bias matrix +0.5/6144, +0.5/3072 texel offsets)
// The member sphere centre (FUN_1403477c0: model world translation + the local centre, radius 0.8) follows the hips: the local
// centre is written each frame by FUN_1400d3c70 as node [chara + 0x4166]'s world translation minus node 0's (the node is
// Bip001_Hips on every member, stghook mode 12, 12-02), r = 0.8; node 0 is the model translation, so the centre is the hips'
// world position (st006 20001: 0.31 high for a sitting member, 0.84..0.90 standing). The box only places the map's texel grid
// (its size moves with it), the shadow's shape and place come from the light direction.
// When (12-02, NIGHT_1202 B3): the map is fitted and drawn from the main camera's onPreCull, i.e. with the view that is about to
// render. It was fitted in LateUpdate, before the camera's final pose: CameraModes (Free / Follow / Fixed) moves the lens only
// in onBeforeRender, and its LateUpdate (order -1000) runs before ArcCam's (-900), which put the arcade camera's shot back. So the
// frustum test above used the arcade shot, not the custom view: a member the shot did not frame left the box, and her shadow
// (and any part of a framed member outside the shrunken box) vanished from the custom view at every arcade cut (91380 on
// st112, 10043 on st006). The arcade fits with the camera it renders with; so does this now.
// While it is attached the SIFAS foot blobs are hidden (MemberBlobs; the arcade has none).
// -arcshadowlog: a log line each time the set of members in the box changes (TEST).
// CUSTOM Look > Shadow quality (MvSettings.ShadowQuality, user 12-08 "shadows seem pixelated"; notes/overnight/agents_1208/opt.md),
// read every frame. Game (default, always with -originalui) is everything above, unchanged. High / Ultra:
//   fit     the map's x / y range only covers what the camera sees of the members' box (the box's part inside the view
//           frustum, seen from the light), padded by the filter and the outfits' normal offset; the light's eye, z range and
//           the box itself stay the arcade's. The texel size is rounded up to quarter-octave steps and the range is snapped to
//           whole texels in a light frame fixed to the world, so shadow edges do not crawl while the camera moves. Never
//           coarser than Game's fit (a view that sees the whole box keeps Game's range). _ArcShTexel stays Game's texel: the
//           outfits' normal offset (MemberShadowRecv) keeps its world size.
//   filter  ArcShadow.cginc ArcShadowPcf: per texel depth compares, bilinearly weighted (the arcade compares a bilinearly
//           interpolated depth, so its 16 taps step together on the texel grid: the stair-steps of the user's close-ups),
//           4 x 4 taps (High) or 6 x 6 (Ultra) one texel apart.
// TEST: -shadowquality game|high|ultra wins over the stored value.
[DefaultExecutionOrder(3100)]   // after the dance (ArcDance) and the outfit posing scripts
public class ArcShadow : MonoBehaviour
{
    const int W = 6144, H = 3072;
    Transform members; Camera cam; CommandBuffer cb; RenderTexture rt; Material mat;
    Vector3 lightU;   // Unity world direction the light travels
    readonly List<Renderer> rends = new List<Renderer>(); readonly List<float> ids = new List<float>();
    readonly List<Transform> hips = new List<Transform>();
    static readonly int CastIdId = Shader.PropertyToID("_ArcShCastId"), TexelId = Shader.PropertyToID("_ArcShTexel");
    // the caster id each member writes (the map's y): her slot number + 1 (MemberId). The arcade's member receivers (ArcMember /
    // ArcFur, castId 0), the stage (castId 0) and the SIFAS outfit layer (MemberShadowRecv) count every id, so they see the
    // same map as with id 0
    public static float MemberId(Transform t, Transform members)
    {
        while (t != null && t.parent != members) t = t.parent;
        return t != null ? t.GetSiblingIndex() + 1 : 0f;
    }
    float nextScan; int logs; bool logBox = CmdArgs.Has("-arcshadowlog"); string lastBox;
    static readonly int VPId = Shader.PropertyToID("_ArcShVP"), MapId = Shader.PropertyToID("_ArcShMap"), OnId = Shader.PropertyToID("_ArcShOn");
    static readonly int QId = Shader.PropertyToID("_ArcShQ");
    // CUSTOM Look > Shadow quality: 0 Game, 1 High, 2 Ultra (-shadowquality wins)
    static readonly int QArg = ParseQ(CmdArgs.Value("-shadowquality"));
    static int ParseQ(string s)
    {
        switch ((s ?? "").ToLowerInvariant()) { case "0": case "game": return MvSettings.ShadowQGame; case "1": case "high": return MvSettings.ShadowQHigh; case "2": case "ultra": return MvSettings.ShadowQUltra; }
        return -1;
    }
    public static int Quality { get { return MvSettings.OriginalUi ? MvSettings.ShadowQGame : QArg >= 0 ? QArg : MvSettings.ShadowQuality; } }
    int lastQ = -1;

    public static void Attach(GameObject host, Transform live, string stage)
    {
        Shader.SetGlobalFloat(OnId, 0f);
        var m = live != null ? live.Find("Members") : null;
        if (m == null) { Debug.LogWarning("[ARCSHADOW] no Live/Members: no member shadows"); return; }
        Vector3 d;
        if (!ArcShade.CharLight0(stage, out d)) { Debug.LogWarning("[ARCSHADOW] " + stage + ": no character light in arcshade_lights.json: no member shadows"); return; }
        Make(host, m, d, stage);
    }

    // SIFAS stage, Look > Shadows Real in the arcade look (RealShadows, user 12-04 photos 75-77): the same members-only map, lit by
    // ShadowRig's light, read in world space by the outfits (MemberShadowRecv, ArcMember / ArcFur). Unity's screen-space mask
    // gave the outfits whatever lay behind them in the camera depth (the floor with the other members' shadows on it). Returns
    // the component (the caller destroys it when the shadows go off); null when it cannot be made.
    public static ArcShadow AttachLight(GameObject host, Transform live, Vector3 lightDirUnity, string why)
    {
        var m = live != null ? live.Find("Members") : null;
        if (m == null) return null;
        return Make(host, m, lightDirUnity, why);
    }

    public static bool Live { get { return liveCount > 0; } }
    static int liveCount;

    static ArcShadow Make(GameObject host, Transform m, Vector3 d, string stage)
    {
        var sh = Resources.Load<Shader>("Shaders/ArcShadowCast");
        if (sh == null || !sh.isSupported || !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGHalf)) { Debug.LogError("[ARCSHADOW] caster shader or RGHalf target unsupported: no member shadows"); return null; }
        var c = host.AddComponent<ArcShadow>();
        c.members = m; c.lightU = d.normalized; c.mat = new Material(sh) { hideFlags = HideFlags.DontSave };
        c.rt = new RenderTexture(W, H, 24, RenderTextureFormat.RGHalf, RenderTextureReadWrite.Linear) { name = "ArcShadowMap", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, useMipMap = false };
        c.rt.Create();
        c.cb = new CommandBuffer { name = "ArcShadow" };
        MemberBlobs.Want(c, true);   // the SIFAS foot blobs off while the arcade shadow draws (user 2026-12-03)
        Debug.Log("[ARCSHADOW] " + stage + ": light (Unity) " + d.normalized.ToString("F4") + ", map " + W + "x" + H);
        liveCount++;
        return c;
    }

    void Scan()
    {
        rends.Clear(); hips.Clear(); ids.Clear();
        for (int i = 0; i < members.childCount; i++)
        {
            var slot = members.GetChild(i);
            Transform hp = null;
            foreach (var t in slot.GetComponentsInChildren<Transform>(true))
                if (t.name == "Hips" && (hp == null || (t.parent != null && t.parent.name == "Hips_Position"))) hp = t;
            if (hp != null) hips.Add(hp);
            foreach (var r in slot.GetComponentsInChildren<Renderer>(true))
                if ((r is SkinnedMeshRenderer || r is MeshRenderer) && !Blob(r)) { rends.Add(r); ids.Add(i + 1); }
        }
    }

    // the SIFAS foot blob shadows (MemberShadow prefabs; RealShadows' test): not member meshes, they do not cast
    static bool Blob(Renderer r)
    {
        foreach (var m in r.sharedMaterials)
            if (m != null && (m.name.ToLower().Contains("shadow") || m.shader.name.ToLower().Contains("shadow"))) return true;
        return false;
    }

    void OnEnable() { Camera.onPreCull += PreCull; }
    void OnDisable() { Camera.onPreCull -= PreCull; }

    void LateUpdate()
    {
        if (Time.unscaledTime >= nextScan) { nextScan = Time.unscaledTime + 1f; Scan(); }   // outfits and HD girls attach after the start
        MemberBlobs.Sync();
        var c = Camera.main;
        if (c != cam)
        {
            if (cam != null) cam.RemoveCommandBuffer(CameraEvent.BeforeForwardOpaque, cb);
            cam = c;
            if (cam != null) cam.AddCommandBuffer(CameraEvent.BeforeForwardOpaque, cb);
        }
        if (cam == null) { cb.Clear(); Shader.SetGlobalFloat(OnId, 0f); }
    }

    // the main camera's final pose of this frame (after every LateUpdate and onBeforeRender: CameraModes, ArcCam, lens offsets)
    void PreCull(Camera c)
    {
        if (c == null || c != cam || cb == null) return;
        cb.Clear();
        Matrix4x4 vp;
        if (cam == null || !Fit(out vp)) { Shader.SetGlobalFloat(OnId, 0f); return; }
        cb.SetRenderTarget(rt);
        cb.ClearRenderTarget(true, true, new Color(1f, 0f, 0f, 0f), 1f);
        cb.SetGlobalMatrix(VPId, vp);
        int inv = PortCulling.InvisibleLayer, n = 0; float lastId = -1f;
        for (int j = 0; j < rends.Count; j++)
        {
            var r = rends[j];
            if (r == null || !r.enabled || r.forceRenderingOff || !r.gameObject.activeInHierarchy || r.gameObject.layer == inv) continue;
            if (ids[j] != lastId) { lastId = ids[j]; cb.SetGlobalFloat(CastIdId, lastId); }
            int subs = r is SkinnedMeshRenderer s ? (s.sharedMesh != null ? s.sharedMesh.subMeshCount : 0) : r.sharedMaterials.Length;
            for (int k = 0; k < subs; k++) cb.DrawRenderer(r, mat, k, 0);
            n++;
        }
        cb.SetGlobalFloat(CastIdId, 0f);
        Shader.SetGlobalMatrix(VPId, vp);
        Shader.SetGlobalTexture(MapId, rt);
        Shader.SetGlobalFloat(OnId, 1f);
        if (logs < 3 && Time.frameCount % 120 == 0) { logs++; Debug.Log("[ARCSHADOW] casters " + n + " renderers, members " + hips.Count); }
    }

    // the light camera of FUN_140307630 mode 2 in arcade space, folded with Unity -> arcade (x mirrored, / scale): Unity world ->
    // light clip (x, y in [-1, 1], z in [0, 1])
    readonly Plane[] frustum = new Plane[6];
    bool Fit(out Matrix4x4 vp)
    {
        vp = Matrix4x4.identity;
        float sc = Shader.GetGlobalFloat("_StScale"); Vector3 org = Shader.GetGlobalVector("_StOrg");
        if (sc <= 0f || !ArcStageModel.Built) { sc = ArcDance.WorldScale > 0f ? ArcDance.WorldScale : 1f; org = Vector3.zero; }   // SIFAS stage: arcade units by the dance's scale
        var dir = new Vector3(-lightU.x, lightU.y, lightU.z).normalized;   // arcade axes
        GeometryUtility.CalculateFrustumPlanes(cam, frustum);
        Vector3 mn = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue), mx = -mn; int k = 0;
        foreach (var hp in hips)
        {
            if (hp == null || !hp.gameObject.activeInHierarchy) continue;
            var p = (hp.position - org) / sc; p.x = -p.x;
            var ctr = new Vector3(p.x + 0.8f * dir.x, p.y, p.z + 0.8f * dir.z);   // the hips (FUN_1400d3c70); FUN_1400c5480 flag 0: + 0.8 x (off.x, 0, off.z)
            var cu = new Vector3(-ctr.x, ctr.y, ctr.z) * sc + org;
            bool inside = true;
            foreach (var pl in frustum) if (pl.GetDistanceToPoint(cu) < -1.2f * sc) { inside = false; break; }
            if (!inside) continue;
            mn = Vector3.Min(mn, ctr - Vector3.one * 1.2f); mx = Vector3.Max(mx, ctr + Vector3.one * 1.2f); k++;
            if (logBox) inBox.Append(hp.root.name == hp.name ? "?" : MemberName(hp)).Append(' ');
        }
        if (logBox)
        {
            var box = inBox.ToString(); inBox.Length = 0;
            if (box != lastBox) { lastBox = box; Debug.Log("[ARCSHADOW] t " + Time.time.ToString("F3") + " frame " + Time.frameCount + " in box: " + (box.Length > 0 ? box : "none") + "(" + k + " of " + hips.Count + "), camera " + cam.transform.position.ToString("F2")); }
        }
        if (k == 0) return false;
        var C = (mn + mx) * 0.5f; float diag = (mx - mn).magnitude;
        var eye = C - dir * diag * 0.5f;
        var z = -dir; var x = Vector3.Cross(Vector3.up, z).normalized; var y = Vector3.Cross(z, x);   // LookAt RH
        var V = new Matrix4x4(new Vector4(x.x, y.x, z.x, 0), new Vector4(x.y, y.y, z.y, 0), new Vector4(x.z, y.z, z.z, 0),
                              new Vector4(-Vector3.Dot(x, eye), -Vector3.Dot(y, eye), -Vector3.Dot(z, eye), 1));
        float x0 = float.MaxValue, x1 = float.MinValue, y0 = float.MaxValue, y1 = float.MinValue;
        for (int i = 0; i < 8; i++)
        {
            var q = V.MultiplyPoint3x4(new Vector3((i & 1) != 0 ? mx.x : mn.x, (i & 2) != 0 ? mx.y : mn.y, (i & 4) != 0 ? mx.z : mn.z));
            x0 = Mathf.Min(x0, q.x); x1 = Mathf.Max(x1, q.x); y0 = Mathf.Min(y0, q.y); y1 = Mathf.Max(y1, q.y);
        }
        float w = x1 - x0, h = y1 - y0, zn = 0.5f, zf = diag;
        if (w < 1e-4f || h < 1e-4f || zf <= zn) return false;
        Shader.SetGlobalFloat(TexelId, Mathf.Max(w / W, h / H) * sc);   // one map texel in Unity units (MemberShadowRecv's normal offset)
        var P = Matrix4x4.zero;   // D3DXMatrixOrthoRH: z' = z / (zn - zf) + zn / (zn - zf)
        P.m00 = 2f / w; P.m11 = 2f / h; P.m22 = 1f / (zn - zf); P.m23 = zn / (zn - zf); P.m33 = 1f;
        // CUSTOM Shadow quality High / Ultra: the x / y range fitted to the view (class comment); Game keeps the matrix above
        int qual = Quality;
        if (qual != lastQ) { lastQ = qual; Debug.Log("[ARCSHADOW] shadow quality " + (qual == MvSettings.ShadowQUltra ? "ultra" : qual == MvSettings.ShadowQHigh ? "high" : "game")); }
        Shader.SetGlobalFloat(QId, qual);
        float vx0, vx1, vy0, vy1;
        if (qual != MvSettings.ShadowQGame && ViewRange(V, x, y, eye, mn, mx, sc, org, frustum, Mathf.Max(w / W, h / H), qual == MvSettings.ShadowQUltra ? 6 : 4, out vx0, out vx1, out vy0, out vy1))
        {   // D3DXMatrixOrthoOffCenterRH over the fitted range (z as above)
            P.m00 = 2f / (vx1 - vx0); P.m03 = -(vx1 + vx0) / (vx1 - vx0); P.m11 = 2f / (vy1 - vy0); P.m13 = -(vy1 + vy0) / (vy1 - vy0);
        }
        var A = Matrix4x4.Scale(new Vector3(-1f / sc, 1f / sc, 1f / sc)) * Matrix4x4.Translate(-org);   // Unity world -> arcade
        vp = P * V * A;
        return true;
    }

    // CUSTOM Shadow quality (class comment): the light-view x / y range (V space, arcade units) of the part of the box [mn, mx]
    // (arcade space) that lies inside the camera's frustum (planes, Unity space), padded, its texel size rounded up to quarter
    // octaves and the range snapped to whole texels in the light frame (x, y) fixed to the world. False: nothing of the box is
    // in view, or the fitted texel would not be finer than Game's (gameTexel): Game's range stays.
    readonly List<Vector3> pts = new List<Vector3>(64), polyA = new List<Vector3>(16), polyB = new List<Vector3>(16);
    readonly Vector3[] fc = new Vector3[8], bc = new Vector3[8];
    readonly Plane[] boxPl = new Plane[6];
    static readonly int[][] Faces = { new[] { 0, 1, 3, 2 }, new[] { 4, 6, 7, 5 }, new[] { 0, 4, 5, 1 }, new[] { 2, 3, 7, 6 }, new[] { 0, 2, 6, 4 }, new[] { 1, 5, 7, 3 } };
    bool ViewRange(Matrix4x4 V, Vector3 lx, Vector3 ly, Vector3 eye, Vector3 mn, Vector3 mx, float sc, Vector3 org, Plane[] planes, float gameTexel, int taps,
        out float x0, out float x1, out float y0, out float y1)
    {
        x0 = x1 = y0 = y1 = 0f;
        // the box in Unity space (x mirrored and scaled: still axis aligned); corner i: bit 0 x, bit 1 y, bit 2 z
        Vector3 umn = new Vector3(-mx.x, mn.y, mn.z) * sc + org, umx = new Vector3(-mn.x, mx.y, mx.z) * sc + org;
        for (int i = 0; i < 8; i++) bc[i] = new Vector3((i & 1) != 0 ? umx.x : umn.x, (i & 2) != 0 ? umx.y : umn.y, (i & 4) != 0 ? umx.z : umn.z);
        boxPl[0] = new Plane(Vector3.right, umn); boxPl[1] = new Plane(Vector3.left, umx); boxPl[2] = new Plane(Vector3.up, umn);
        boxPl[3] = new Plane(Vector3.down, umx); boxPl[4] = new Plane(Vector3.forward, umn); boxPl[5] = new Plane(Vector3.back, umx);
        // the frustum's corners (near, then far), same bit order: bit 0 viewport x, bit 1 viewport y, bit 2 far
        for (int i = 0; i < 8; i++) fc[i] = cam.ViewportToWorldPoint(new Vector3(i & 1, (i >> 1) & 1, (i & 4) != 0 ? cam.farClipPlane : cam.nearClipPlane));
        pts.Clear();
        // the vertices of box n frustum: the box's faces clipped by the frustum, and the frustum's faces clipped by the box
        foreach (var f in Faces) { polyA.Clear(); foreach (int k in f) polyA.Add(bc[k]); ClipAll(planes); pts.AddRange(polyA); }
        foreach (var f in Faces) { polyA.Clear(); foreach (int k in f) polyA.Add(fc[k]); ClipAll(boxPl); pts.AddRange(polyA); }
        if (pts.Count == 0) return false;
        float a0 = float.MaxValue, a1 = float.MinValue, b0 = float.MaxValue, b1 = float.MinValue;
        foreach (var u in pts)
        {
            var q = V.MultiplyPoint3x4(new Vector3(-(u.x - org.x) / sc, (u.y - org.y) / sc, (u.z - org.z) / sc));
            a0 = Mathf.Min(a0, q.x); a1 = Mathf.Max(a1, q.x); b0 = Mathf.Min(b0, q.y); b1 = Mathf.Max(b1, q.y);
        }
        // padding: the outfits' normal offset (MemberShadowRecv, 4 of Game's texels) plus a margin
        float pad = 6f * gameTexel; a0 -= pad; a1 += pad; b0 -= pad; b1 += pad;
        // texel: fits the range with the filter's reach (taps + 2 texels) spare on each side; quarter octaves, never finer than 1/64 mm
        int spare = taps + 2;
        float t = Mathf.Max((a1 - a0) / (W - 2 * spare), (b1 - b0) / (H - 2 * spare), 1e-5f);
        t = Mathf.Pow(2f, Mathf.Ceil(Mathf.Log(t, 2f) * 4f) / 4f);
        if (t >= gameTexel) return false;
        // snapped in the world-fixed light frame: V space x = lx . p - lx . eye (y alike)
        float ex = Vector3.Dot(lx, eye), ey = Vector3.Dot(ly, eye);
        float cx = (a0 + a1) * 0.5f + ex, cy = (b0 + b1) * 0.5f + ey;
        float fx0 = Mathf.Floor(cx / t - W * 0.5f) * t, fy0 = Mathf.Floor(cy / t - H * 0.5f) * t;
        x0 = fx0 - ex; x1 = x0 + W * t; y0 = fy0 - ey; y1 = y0 + H * t;
        return true;
    }
    void ClipAll(Plane[] pl) { for (int i = 0; i < pl.Length && polyA.Count > 0; i++) Clip(pl[i]); }
    // Sutherland-Hodgman: polyA clipped to the plane's positive side (Unity's frustum planes and boxPl face inwards)
    void Clip(Plane p)
    {
        polyB.Clear();
        int n = polyA.Count;
        for (int i = 0; i < n; i++)
        {
            Vector3 a = polyA[i], b = polyA[(i + 1) % n];
            float da = p.GetDistanceToPoint(a), db = p.GetDistanceToPoint(b);
            if (da >= 0f) polyB.Add(a);
            if ((da >= 0f) != (db >= 0f)) polyB.Add(a + (b - a) * (da / (da - db)));
        }
        polyA.Clear(); polyA.AddRange(polyB);
    }

    readonly System.Text.StringBuilder inBox = new System.Text.StringBuilder();
    static string MemberName(Transform t) { while (t.parent != null && t.parent.name != "Members") t = t.parent; return t.name; }

    void OnDestroy()
    {
        if (rt != null) liveCount--;
        Shader.SetGlobalFloat(OnId, 0f);
        MemberBlobs.Want(this, false);
        if (cam != null && cb != null) cam.RemoveCommandBuffer(CameraEvent.BeforeForwardOpaque, cb);
        cb?.Release();
        if (rt != null) { rt.Release(); Destroy(rt); }
        if (mat != null) Destroy(mat);
    }
}
