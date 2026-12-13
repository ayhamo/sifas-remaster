using System.Collections.Generic;
using System.IO;
using System.Linq;
using LLAS.Components.Members;
using UnityEngine;
using UnityEngine.Playables;

// SIFAS hair inside an arcade outfit (test aid, read-only; notes/arcade_test/physwork/round3/hair.md).
// -hairclip 1: every rendered frame, after every script has posed the members (order 3060), each member wearing an arcade
// outfit (ArcHd root "ArcHD_<outfit>" under her slot): her SIFAS hair vertices (>= 0.5 of the weight on bones named *Hair*,
// renderers outside the arcade root) are skinned and tested against the arcade outfit surface (every enabled skinned
// renderer under the arcade root: clothes and the arcade skin), skinned the same way.
// - Outfit triangles carried by the arcade Head bone or a bone under it (hair ties, head ribbons) are left out.
// - A hair vertex is inside when its nearest outfit triangle (within MaxD) is reached at an interior point (not an edge: an
//   open border such as a collar rim gives no side) and the vertex lies behind the triangle's interpolated skinned normal by
//   more than LogMin.
// Log per member every 0.5 s of song time: [HAIRCLIP] member <outfit> t= n= (the worst frame's hair vertices inside) depth=
// (deepest, cm) then <outfit bone>:<hair bone>=<count>/<deepest cm> for the worst frame, most first.
// At start: [HAIRCLIP] bones <outfit>: per SIFAS hair swing bone its radius and colliders (the SwingBoneManager's).
// -hairclipshots t1,t2,..: at each time a 4-view close-up (0.9 m, 512 px) of each member alone centred on her flagged hair
// vertices (else her neck), hc_<outfit>_<time>_<view>.png plus _m.png with the flagged vertices marked; quits after the last.
[DefaultExecutionOrder(3060)]
public class HairClipCheck : MonoBehaviour
{
    const float LogMin = 0.005f, MaxD = 0.03f, Cell = 0.04f, CullMargin = 0.1f;   // CullMargin: speed only (a corner skinned to other bones)
    static readonly System.Globalization.CultureInfo IC = System.Globalization.CultureInfo.InvariantCulture;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Boot()
    {
        if (ArcDance.Arg("-hairclip") == null || ArcDance.Arg("-hairclip") == "0") return;
        var go = new GameObject("HairClipCheck"); DontDestroyOnLoad(go); go.AddComponent<HairClipCheck>();
        Debug.Log("[HAIRCLIP] on");
    }

    class Sk
    {
        public SkinnedMeshRenderer r; public Transform[] bones; public Matrix4x4[] bp, M; public Vector3[] v, n; public BoneWeight[] bw;
        public int[] idx; public int[] tris; public Vector3[] pv, pn; public string[] lab;   // hair: selected vertices, their bone; outfit: triangles, per-triangle bone
        public int[] tb; public Vector3[] bc; public float[] br; public bool[] bOn;   // outfit: triangle's bone; per bone the bind-local sphere of its triangles (culling only)
        public void Pose()
        {
            for (int b = 0; b < bones.Length; b++) M[b] = bones[b] != null ? bones[b].localToWorldMatrix * bp[b] : Matrix4x4.identity;
        }
        public Vector3 P(int i) { return Skin(M, bw[i], v[i], true); }
        public Vector3 N(int i) { return Skin(M, bw[i], n[i], false).normalized; }
    }
    class Member
    {
        public string outfit; public Transform slot, arc; public PlayableDirector dir; public List<Sk> hair = new List<Sk>(), cloth = new List<Sk>();
        public float nextLog; public int wN; public float wD; public Dictionary<string, int> wK = new Dictionary<string, int>(); public Dictionary<string, float> wKD = new Dictionary<string, float>();
        public List<Vector3> hits = new List<Vector3>(); public Transform neck;
    }
    readonly List<Member> members = new List<Member>(); float lookAt;
    static readonly bool SifasToo = ArcDance.Arg("-hairclip") == "2";
    static bool PlayingNow() { return FindObjectsOfType<PlayableDirector>().Any(d => d.state == PlayState.Playing); }
    readonly List<float> shots = new List<float>(); bool shooting;

    void Start()
    {
        var a = ArcDance.Arg("-hairclipshots");
        if (!string.IsNullOrEmpty(a)) foreach (var s in a.Split(',')) { float t; if (float.TryParse(s, System.Globalization.NumberStyles.Float, IC, out t)) shots.Add(t); }
        shots.Sort();
    }

    static void Acc(ref Matrix4x4 m, Vector3 v, float w, bool pt, ref float x, ref float y, ref float z)
    {
        float t = pt ? 1f : 0f;
        x += w * (m.m00 * v.x + m.m01 * v.y + m.m02 * v.z + m.m03 * t);
        y += w * (m.m10 * v.x + m.m11 * v.y + m.m12 * v.z + m.m13 * t);
        z += w * (m.m20 * v.x + m.m21 * v.y + m.m22 * v.z + m.m23 * t);
    }
    static Vector3 Skin(Matrix4x4[] M, BoneWeight w, Vector3 v, bool pt)
    {
        float x = 0f, y = 0f, z = 0f;
        Acc(ref M[w.boneIndex0], v, w.weight0, pt, ref x, ref y, ref z);
        if (w.weight1 > 0f) Acc(ref M[w.boneIndex1], v, w.weight1, pt, ref x, ref y, ref z);
        if (w.weight2 > 0f) Acc(ref M[w.boneIndex2], v, w.weight2, pt, ref x, ref y, ref z);
        if (w.weight3 > 0f) Acc(ref M[w.boneIndex3], v, w.weight3, pt, ref x, ref y, ref z);
        return new Vector3(x, y, z);
    }
    static string Short(string n) { return n.Replace("Bip001_", ""); }

    static Sk Load(SkinnedMeshRenderer r)
    {
        var m = r.sharedMesh; if (m == null) return null;
        if (!m.isReadable) { Debug.LogWarning("[HAIRCLIP] " + r.name + ": mesh not readable"); return null; }
        var s = new Sk { r = r, bones = r.bones, bp = m.bindposes, v = m.vertices, n = m.normals, bw = m.boneWeights };
        if (s.bones == null || s.bp == null || s.bw == null || s.bw.Length != s.v.Length || s.bones.Length != s.bp.Length) return null;
        if (s.n == null || s.n.Length != s.v.Length) s.n = new Vector3[s.v.Length];
        s.M = new Matrix4x4[s.bones.Length];
        return s;
    }

    void Find()
    {
        foreach (var t in FindObjectsOfType<Transform>())
        {
            // -hairclip 2 also measures members in SIFAS outfits: root = their "Model", outfit surface = every enabled skinned renderer
            // of the model that carries no *Hair* bone (costume, body), the triangles on Head or below left out (as the arcade head)
            bool sif = SifasToo && t.name == "Model" && t.parent != null && t.parent.name.StartsWith("Member") && PlayingNow()
                && !t.parent.Cast<Transform>().Any(x => x.name.StartsWith("ArcHD_"));
            if (!(t.name.StartsWith("ArcHD_") || sif) || t.parent == null || members.Any(x => x.arc == t)) continue;
            var m = new Member { arc = t, slot = t.parent, outfit = sif ? "sifas_" + t.parent.name : t.name.Substring(6) };
            m.dir = FindObjectsOfType<PlayableDirector>().FirstOrDefault();
            var arcR = new HashSet<SkinnedMeshRenderer>(t.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .Where(r => !sif || r.bones == null || !r.bones.Any(b => b != null && b.name.IndexOf("Hair", System.StringComparison.Ordinal) >= 0)));
            foreach (var r in arcR)
            {
                if (!r.enabled || !r.gameObject.activeInHierarchy) continue;
                var s = Load(r); if (s == null) continue;
                s.tris = r.sharedMesh.triangles; int nt = s.tris.Length / 3; s.lab = new string[nt];
                // triangles carried by the arcade head (or a bone under it: the outfit's hair ties, head ribbons) are left out: hair
                // passing through a hair tie is not this check's business. lab null = left out.
                var headA = t.GetComponentsInChildren<Transform>(true).FirstOrDefault(x => x.name == (sif ? "Head" : "Bip001_Head"));
                for (int k = 0; k < nt; k++) { var w = s.bw[s.tris[3 * k]]; var b = s.bones[w.boneIndex0]; s.lab[k] = b == null ? "?" : headA != null && b.IsChildOf(headA) ? null : Short(b.name); }
                // culling spheres: per bone, its triangles' corners in the bone's bind frame (min / max box centre, farthest corner)
                int nb = s.bones.Length; s.tb = new int[nt]; s.bc = new Vector3[nb]; s.br = new float[nb]; s.bOn = new bool[nb];
                var mn = new Vector3[nb]; var mx = new Vector3[nb]; var any = new bool[nb];
                for (int k = 0; k < nt; k++)
                {
                    int bi = s.bw[s.tris[3 * k]].boneIndex0; s.tb[k] = bi;
                    for (int j = 0; j < 3; j++) { var l = s.bp[bi].MultiplyPoint3x4(s.v[s.tris[3 * k + j]]); if (!any[bi]) { mn[bi] = mx[bi] = l; any[bi] = true; } else { mn[bi] = Vector3.Min(mn[bi], l); mx[bi] = Vector3.Max(mx[bi], l); } }
                }
                for (int bi = 0; bi < nb; bi++) if (any[bi]) { s.bc[bi] = (mn[bi] + mx[bi]) * 0.5f; s.br[bi] = (mx[bi] - mn[bi]).magnitude * 0.5f; }
                // a triangle whose corners lean on other bones can reach past its bone's sphere: the sphere grows by MaxD and the
                // triangle's own box is still tested (cull only skips a bone whose grown sphere misses the hair box)
                s.pv = new Vector3[s.v.Length]; s.pn = new Vector3[s.v.Length];
                m.cloth.Add(s);
            }
            foreach (var r in t.parent.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (arcR.Contains(r) || r.bones == null) continue;
                bool any = r.bones.Any(b => b != null && b.name.IndexOf("Hair", System.StringComparison.Ordinal) >= 0);
                if (!any) continue;
                var s = Load(r); if (s == null) continue;
                var hb = s.bones.Select(b => b != null && b.name.IndexOf("Hair", System.StringComparison.Ordinal) >= 0).ToArray();
                var idx = new List<int>(); var lab = new List<string>();
                for (int i = 0; i < s.v.Length; i++)
                {
                    var w = s.bw[i]; float h = 0f; int best = w.boneIndex0; float bw0 = -1f;
                    System.Action<int, float> f = (bi, wt) => { if (wt > 0f && hb[bi]) { h += wt; if (wt > bw0) { bw0 = wt; best = bi; } } };
                    f(w.boneIndex0, w.weight0); f(w.boneIndex1, w.weight1); f(w.boneIndex2, w.weight2); f(w.boneIndex3, w.weight3);
                    if (h >= 0.5f) { idx.Add(i); lab.Add(s.bones[best].name); }
                }
                if (idx.Count == 0) continue;
                s.idx = idx.ToArray(); s.lab = lab.ToArray(); s.pv = new Vector3[s.idx.Length];
                m.hair.Add(s);
            }
            m.neck = t.parent.GetComponentsInChildren<Transform>(true).FirstOrDefault(x => x.name == "Neck");
            members.Add(m);
            Debug.Log(string.Format(IC, "[HAIRCLIP] member {0}: hair {1} ({2} vertices), outfit {3} renderers ({4} triangles)", m.outfit,
                string.Join(",", m.hair.Select(h => h.r.name).ToArray()), m.hair.Sum(h => h.idx.Length), m.cloth.Count, m.cloth.Sum(c => c.tris.Length / 3)));
            foreach (var mgr in t.parent.GetComponentsInChildren<SwingBoneManager>(true))
            {
                var cs = mgr.colliders ?? new List<SwingCollider>();
                var sb = new System.Text.StringBuilder();
                foreach (var b in (mgr.bones ?? new List<SwingBone>()))
                {
                    if (b == null || b.name.IndexOf("Hair", System.StringComparison.Ordinal) < 0) continue;
                    var names = new List<string>();
                    for (int k = 0; k < cs.Count && k < 32; k++) if (((b.colliderBits >> k) & 1u) != 0 && cs[k] != null) names.Add(cs[k].name);
                    sb.Append(string.Format(IC, " {0}(r{1:F3}{2}):{3}", b.name, b.radius, b.sibling != null ? ",sib" : "", string.Join("+", names.ToArray())));
                }
                Debug.Log("[HAIRCLIP] bones " + m.outfit + ":" + sb);
                Debug.Log("[HAIRCLIP] colliders " + m.outfit + ": " + string.Join(" ", cs.Where(c => c != null).Select(c => string.Format(IC, "{0}(r{1:F3}{2})", c.name, c.radius, c.sibling != null ? "->" + c.sibling.name + " r" + c.sibling.radius.ToString("F3", IC) : "")).ToArray()));
            }
        }
    }

    void LateUpdate()
    {
        if (Time.unscaledTime >= lookAt) { lookAt = Time.unscaledTime + 2f; try { Find(); } catch (System.Exception e) { Debug.LogException(e); } }
        members.RemoveAll(m => m.arc == null);
        foreach (var m in members)
        {
            if (m.dir == null || m.dir.state != PlayState.Playing) continue;
            try { Measure(m); } catch (System.Exception e) { Debug.LogException(e); }
        }
        if (shots.Count > 0 && !shooting && members.Count > 0 && members[0].dir != null && members[0].dir.time >= shots[0] - 1e-4) { shooting = true; StartCoroutine(Shoot()); }
    }

    readonly Dictionary<long, List<long>> grid = new Dictionary<long, List<long>>();
    static long Key(int x, int y, int z) { return ((long)(x & 0x1fffff) << 42) | ((long)(y & 0x1fffff) << 21) | (long)(z & 0x1fffff); }
    static int C(float f) { return Mathf.FloorToInt(f / Cell); }

    void Measure(Member m)
    {
        float now = (float)m.dir.time;
        Vector3 lo = Vector3.one * 1e9f, hi = -lo;
        foreach (var h in m.hair) { h.Pose(); for (int k = 0; k < h.idx.Length; k++) { var p = h.P(h.idx[k]); h.pv[k] = p; lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p); } }
        lo -= Vector3.one * MaxD; hi += Vector3.one * MaxD;
        foreach (var g in grid.Values) g.Clear();
        for (int ci = 0; ci < m.cloth.Count; ci++)
        {
            var c = m.cloth[ci]; if (!c.r.gameObject.activeInHierarchy) continue;
            c.Pose();
            for (int bi = 0; bi < c.bones.Length; bi++)
            {
                if (c.bones[bi] == null) { c.bOn[bi] = false; continue; }
                Vector3 w = c.bones[bi].localToWorldMatrix.MultiplyPoint3x4(c.bc[bi]);
                float r = c.br[bi] * c.bones[bi].lossyScale.x + MaxD + CullMargin;
                c.bOn[bi] = !(w.x + r < lo.x || w.y + r < lo.y || w.z + r < lo.z || w.x - r > hi.x || w.y - r > hi.y || w.z - r > hi.z);
            }
            var done = new bool[c.v.Length];
            for (int k = 0; k < c.tris.Length; k += 3)
            {
                if (c.lab[k / 3] == null || !c.bOn[c.tb[k / 3]]) continue;
                int a = c.tris[k], b = c.tris[k + 1], d = c.tris[k + 2];
                if (!done[a]) { c.pv[a] = c.P(a); c.pn[a] = c.N(a); done[a] = true; }
                if (!done[b]) { c.pv[b] = c.P(b); c.pn[b] = c.N(b); done[b] = true; }
                if (!done[d]) { c.pv[d] = c.P(d); c.pn[d] = c.N(d); done[d] = true; }
                Vector3 tl = Vector3.Min(c.pv[a], Vector3.Min(c.pv[b], c.pv[d])) - Vector3.one * MaxD, th = Vector3.Max(c.pv[a], Vector3.Max(c.pv[b], c.pv[d])) + Vector3.one * MaxD;
                if (th.x < lo.x || th.y < lo.y || th.z < lo.z || tl.x > hi.x || tl.y > hi.y || tl.z > hi.z) continue;
                for (int x = C(tl.x); x <= C(th.x); x++) for (int y = C(tl.y); y <= C(th.y); y++) for (int z = C(tl.z); z <= C(th.z); z++)
                {
                    List<long> l; long key = Key(x, y, z); if (!grid.TryGetValue(key, out l)) grid[key] = l = new List<long>();
                    l.Add(((long)ci << 32) | (uint)(k / 3));
                }
            }
        }
        int n = 0; float dep = 0f; var fk = new Dictionary<string, int>(); var fd = new Dictionary<string, float>();
        m.hits.Clear();
        foreach (var h in m.hair)
            for (int k = 0; k < h.idx.Length; k++)
            {
                var p = h.pv[k]; List<long> l;
                if (!grid.TryGetValue(Key(C(p.x), C(p.y), C(p.z)), out l) || l.Count == 0) continue;
                float best = MaxD; float sd = 0f; bool interior = false; string lab = null;
                foreach (var e in l)
                {
                    var c = m.cloth[(int)(e >> 32)]; int t = (int)(e & 0xffffffff) * 3;
                    int ia = c.tris[t], ib = c.tris[t + 1], id = c.tris[t + 2];
                    float u, v, w; var q = Closest(p, c.pv[ia], c.pv[ib], c.pv[id], out u, out v, out w);
                    float dist = (p - q).magnitude; if (dist >= best) continue;
                    best = dist; interior = u > 1e-4f && v > 1e-4f && w > 1e-4f;
                    var nn = (c.pn[ia] * u + c.pn[ib] * v + c.pn[id] * w);
                    sd = Vector3.Dot(p - q, nn.normalized); lab = c.lab[t / 3];
                }
                if (!interior || sd > -LogMin) continue;
                n++; float dd = -sd; if (dd > dep) dep = dd;
                var key = lab + ":" + h.lab[k]; int cnt; fk.TryGetValue(key, out cnt); fk[key] = cnt + 1; float od; fd.TryGetValue(key, out od); if (dd > od) fd[key] = dd;
                m.hits.Add(p);
            }
        if (n > m.wN) { m.wN = n; m.wK = fk; m.wKD = fd; }
        if (dep > m.wD) m.wD = dep;
        if (now < m.nextLog - 0.5f) m.nextLog = now;   // a backward seek: the next line is due now (song time went back past the last line)
        if (now < m.nextLog) return;
        m.nextLog = now + 0.5f;
        Debug.Log(string.Format(IC, "[HAIRCLIP] member {0} t={1:F2} n={2} depth={3:F2} {4}", m.outfit, now, m.wN, m.wD * 100f,
            string.Join(" ", m.wK.OrderByDescending(x => x.Value).Take(8).Select(x => string.Format(IC, "{0}={1}/{2:F1}", x.Key, x.Value, m.wKD[x.Key] * 100f)).ToArray())));
        m.wN = 0; m.wD = 0f; m.wK = new Dictionary<string, int>(); m.wKD = new Dictionary<string, float>();
    }

    // closest point on triangle abc to p (Ericson 5.1.5) with its barycentric weights u (a), v (b), w (c)
    static Vector3 Closest(Vector3 p, Vector3 a, Vector3 b, Vector3 c, out float u, out float v, out float w)
    {
        Vector3 ab = b - a, ac = c - a, ap = p - a;
        float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0f && d2 <= 0f) { u = 1; v = 0; w = 0; return a; }
        Vector3 bp = p - b; float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0f && d4 <= d3) { u = 0; v = 1; w = 0; return b; }
        float vc = d1 * d4 - d3 * d2;
        if (vc <= 0f && d1 >= 0f && d3 <= 0f) { float t = d1 / (d1 - d3); u = 1 - t; v = t; w = 0; return a + ab * t; }
        Vector3 cp = p - c; float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0f && d5 <= d6) { u = 0; v = 0; w = 1; return c; }
        float vb = d5 * d2 - d1 * d6;
        if (vb <= 0f && d2 >= 0f && d6 <= 0f) { float t = d2 / (d2 - d6); u = 1 - t; v = 0; w = t; return a + ac * t; }
        float va = d3 * d6 - d5 * d4;
        if (va <= 0f && (d4 - d3) >= 0f && (d5 - d6) >= 0f) { float t = (d4 - d3) / ((d4 - d3) + (d5 - d6)); u = 0; v = 1 - t; w = t; return b + (c - b) * t; }
        float den = 1f / (va + vb + vc); v = vb * den; w = vc * den; u = 1f - v - w;
        return a + ab * v + ac * w;
    }

    System.Collections.IEnumerator Shoot()
    {
        yield return new WaitForEndOfFrame();
        float at = shots[0]; shots.RemoveAt(0);
        const int W = 512;
        var main = Camera.main; var dir = Path.GetFullPath(ArcDance.Arg("-shotdir") ?? "shots"); Directory.CreateDirectory(dir);
        var rt = RenderTexture.GetTemporary(W, W, 24, RenderTextureFormat.ARGB32);
        var go = new GameObject("HairShotCam"); var cam = go.AddComponent<Camera>(); cam.enabled = false;
        if (main != null) cam.CopyFrom(main);
        cam.targetTexture = rt; cam.fieldOfView = 30f; cam.nearClipPlane = 0.02f; cam.farClipPlane = 50f;
        cam.cullingMask |= 1 << PortCulling.InvisibleLayer;
        foreach (var m in members)
        {
            var mine = new HashSet<Renderer>(m.slot.GetComponentsInChildren<Renderer>(true));
            var hidden = new List<Renderer>();
            foreach (var r in FindObjectsOfType<Renderer>()) if (r.enabled && !mine.Contains(r)) { r.enabled = false; hidden.Add(r); }
            Vector3 c = m.hits.Count > 0 ? m.hits.Aggregate(Vector3.zero, (s, p) => s + p) / m.hits.Count : m.neck != null ? m.neck.position + Vector3.down * 0.1f : m.slot.position + Vector3.up * 1.3f;
            var hips = m.slot.GetComponentsInChildren<Transform>(true).Where(x => x.name == "LeftUpLeg" || x.name == "RightUpLeg").ToArray();
            Vector3 front = hips.Length >= 2 ? Vector3.Cross(Vector3.up, hips.First(x => x.name == "LeftUpLeg").position - hips.First(x => x.name == "RightUpLeg").position) : Vector3.back;
            front.y = 0f; if (front.sqrMagnitude < 1e-6f) front = Vector3.back; front.Normalize();
            var views = new[] { new KeyValuePair<string, Vector3>("front", front), new KeyValuePair<string, Vector3>("left", Vector3.Cross(Vector3.up, front)),
                                new KeyValuePair<string, Vector3>("back", -front), new KeyValuePair<string, Vector3>("right", -Vector3.Cross(Vector3.up, front)) };
            foreach (var v in views)
            {
                go.transform.position = c + v.Value * 0.9f; go.transform.LookAt(c);
                cam.Render();
                var prev = RenderTexture.active; RenderTexture.active = rt;
                var tex = new Texture2D(W, W, TextureFormat.RGB24, false); tex.ReadPixels(new Rect(0, 0, W, W), 0, 0); tex.Apply();
                RenderTexture.active = prev;
                string bn = string.Format(IC, "hc_{0}_{1:F2}_{2}", m.outfit, at, v.Key);
                File.WriteAllBytes(Path.Combine(dir, bn + ".png"), tex.EncodeToPNG());
                if (m.hits.Count > 0)
                {
                    foreach (var h in m.hits)
                    {
                        Vector3 s = cam.WorldToScreenPoint(h); if (s.z <= 0f) continue;
                        int sx = Mathf.RoundToInt(s.x), sy = Mathf.RoundToInt(s.y);
                        for (int dx = -1; dx <= 1; dx++) for (int dy = -1; dy <= 1; dy++) { int x = sx + dx, y = sy + dy; if (x >= 0 && y >= 0 && x < W && y < W) tex.SetPixel(x, y, Color.red); }
                    }
                    tex.Apply(); File.WriteAllBytes(Path.Combine(dir, bn + "_m.png"), tex.EncodeToPNG());
                }
                Destroy(tex);
            }
            foreach (var r in hidden) if (r != null) r.enabled = true;
            Debug.Log(string.Format(IC, "[HAIRCLIP] shot {0} at {1:F3}: {2} flagged", m.outfit, at, m.hits.Count));
        }
        cam.targetTexture = null; Destroy(go); RenderTexture.ReleaseTemporary(rt);
        shooting = false;
        if (shots.Count == 0) Application.Quit();
    }
}
