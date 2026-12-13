using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Playables;

// CUSTOM (arcade dance only, SwingSim.ArcExtra; notes/overnight/agents_1208/knee.md): a SIFAS dress carried over the raised
// thigh where no skirt bone can move it. TEST, off by default (see On); meant to replace SkirtDrape (it ray-marched every cloth vertex along a bind-pose horizontal and
// draped the result: in kneels its front vertices marched 35-50 cm down the thigh while their neighbours left sideways after
// 3-5 cm, torn spikes, and 7.5 ms a frame; it stays behind -skirtdrape 1 as a test aid only, and this pass is then off).
// SwingSim.SkirtClear turns the *Skirt* bones out of the leg capsules; the cloth that still pokes is weighted >= 0.8 to Hips /
// Spine with nothing on a skirt bone, so this pass moves the drawn vertices themselves.
// - Her thighs are tapered capsules on her own posed bones (<Side>UpLeg -> <Side>Leg, a sphere at each end). The radius along
//   the axis is measured once at load from her own skin (Body vertices >= 0.3 on UpLeg or Leg, the rest on that leg chain /
//   Hips, in a piece of the mesh that has purely leg-skinned vertices: her skin and stockings, never a skirt panel partly
//   skinned to a thigh), per 2 cm bin, the largest distance from the bone axis. No bones, weights or arcade values invented.
// - Pelvis cloth: weight on Hips, on non-leg bones under Hips (the skirt bones) or on the first Spine bone below the next one;
//   pieces of the mesh joined to the thigh skin are her skin, not cloth. Each vertex keeps its bind clearance c0 from each
//   thigh: what hugs a leg by design may stay as close as it was (limit min(Gap, c0 - 1 cm)).
// - The move: a cloth vertex inside a raised thigh goes along the thigh, out past her knee cap (to the sphere at the knee joint +
//   its limit): the knee pushes the dress ahead of it, as a dress lies over a raised knee. (Tried first and dropped, one render
//   each, notes knee.md: the radial push out of the capsule cut a round hole in the panel with the knee in it; turning the cloth
//   with the thigh by the least angle that clears it slid the panel off the side of the knee.)
// - A tent, no steps, no spikes: the move spreads over the cloth (mesh edges, plus links between layers / pieces closer than
//   2 cm at bind, so an outer panel moves with the underskirt under it): a neighbour moves at least the move less KTent x its
//   distance along the cloth. Every vertex moves along the same thigh axis and the move changes at most KTent per metre of
//   cloth, so an edge stretches at most sqrt(1 + KTent^2) times: neighbours stay neighbours.
// - Held at the waist: a node moves at most KPin x its distance along the cloth from the hold line of its piece (the top 1 cm
//   of that piece of cloth at bind: the waist line, the obi edge), so the dress hangs from her waist and is not torn off it.
// - Weighted by the vertex's share on pelvis bones (0 at 0.5, full at 0.8) and off its share on the legs (full at 0, 0 at
//   0.2): cloth blended onto a thigh fades out instead of a step at a weight threshold.
// - Only while a thigh is raised (turned more than GateDeg from its bind direction in her Hips frame: kneels, high knees).
//   Standing and walking do nothing at all (0 ms, the original mesh drawn); the mesh copy is made at the first raised thigh,
//   the original positions put back when the legs are down.
// The move is written into a per-member copy of the drawn mesh (bind-space offsets through each vertex's own blended skinning
// matrix), so only the drawn pose changes; the bones, the swing simulation and SkirtClear are untouched.
// -kneeclear 1: on (TEST, off by default, see On). TEST -kneeclearlog <from>:<to> (MV seconds): per member and frame with a raised thigh, the cloth
// vertices inside a thigh before / after, deepest cm, carried count, largest move, microseconds. TEST -kneecleargate 0: run on
// every frame and log, below the gate, what it would move (nothing is written there).
[DefaultExecutionOrder(3045)]
public partial class KneeClear : MonoBehaviour
{
    static readonly System.Globalization.CultureInfo IC = System.Globalization.CultureInfo.InvariantCulture;
    const float Gap = 0.004f, G = 0.01f, BinLen = 0.02f, ThighW = 0.3f, GateDeg = 20f, Reach = 0.3f, ProxR = 0.02f, KTent = 1.2f, KPin = 1f;
    // OFF by default (TEST, -kneeclear 1; knee.md 12-08): the tent covers the 91380 knees, but it stands a short skirt out
    // over a thigh raised to the side as a plate with dark holes (91370 Riko 6.5-7.5 s) and turns 91380 Yoshiko's skirt into a
    // dark board: the same trade-off SkirtDrape had. Third approach on this problem, so stopped for the user's call.
    // -kneeclear 2: the XPBD cloth solve instead of the tent (KneeClear.Xpbd.cs, notes/overnight/agents_1208/xk.md; TEST, off by default).
    static readonly bool On = (ArcDance.Arg("-kneeclear") == "1" || ArcDance.Arg("-kneeclear") == "2") && ArcDance.Arg("-skirtdrape") != "1";
    static readonly bool Xp = ArcDance.Arg("-kneeclear") == "2";
    static readonly bool NoGate = ArcDance.Arg("-kneecleargate") == "0";
    static float logFrom = -1f, logTo = -1f; static bool logRead;

    // a tapered capsule along a bone axis: radius per bin (measured at bind), sphere ends
    class Cap
    {
        public float[] R; public float len0;
        public float Radius(float t)
        {
            float x = Mathf.Clamp01(t) * len0 / BinLen - 0.5f; int i = Mathf.Clamp((int)Mathf.Floor(x), 0, R.Length - 1), j = Mathf.Min(i + 1, R.Length - 1);
            return R[i] + (R[j] - R[i]) * Mathf.Clamp01(x - i);
        }
        public Vector3 o, ax; public float len;
        public float Sd(Vector3 p)
        {
            var q = p - o; float u = Vector3.Dot(q, ax); float t = len > 1e-6f ? u / len : 0f;
            return (q - ax * Mathf.Clamp(u, 0f, len)).magnitude - Radius(t);
        }
    }
    class Leg { public Cap cap, shin; public int up, knee, foot = -1; public Vector3 bindDir; public bool raised; public Vector3 axis; public float ang; }
    class Sk
    {
        public SkinnedMeshRenderer r; public Mesh orig, copy; public Transform[] bones; public Matrix4x4[] bp; public BoneWeight[] bw;
        public Vector3[] v0, v; public int hips; public int[] cand; public float[] wf, c0; public Leg[] legs;
        public int[] node; public int nNodes; public int[][] nb; public float[][] nw;   // welded cand nodes, links and their lengths (m)
        public float[] phiN, U; public Vector3[] pos, p0;
        public float[] F; public bool dirty; public int[] heap; public float[] hk;
    }
    readonly List<Sk> sks = new List<Sk>();
    bool built, dead; string member; PlayableDirector dir;

    void Awake()
    {
        Transform m = transform; while (m != null && !m.name.StartsWith("Member", System.StringComparison.Ordinal)) m = m.parent;
        member = m != null ? m.name : name;
    }

    static float W(BoneWeight w, bool[] s)
    {
        return (s[w.boneIndex0] ? w.weight0 : 0f) + (s[w.boneIndex1] ? w.weight1 : 0f) + (s[w.boneIndex2] ? w.weight2 : 0f) + (s[w.boneIndex3] ? w.weight3 : 0f);
    }
    static float W1(BoneWeight w, int b)
    {
        return (w.boneIndex0 == b ? w.weight0 : 0f) + (w.boneIndex1 == b ? w.weight1 : 0f) + (w.boneIndex2 == b ? w.weight2 : 0f) + (w.boneIndex3 == b ? w.weight3 : 0f);
    }
    static void Acc(float[] F, int b, float w, Vector3 v, ref float x, ref float y, ref float z)
    {
        int o = b * 12;
        x += w * (F[o] * v.x + F[o + 1] * v.y + F[o + 2] * v.z + F[o + 3]);
        y += w * (F[o + 4] * v.x + F[o + 5] * v.y + F[o + 6] * v.z + F[o + 7]);
        z += w * (F[o + 8] * v.x + F[o + 9] * v.y + F[o + 10] * v.z + F[o + 11]);
    }
    static Vector3 Skin(float[] F, BoneWeight w, Vector3 v)
    {
        float x = 0f, y = 0f, z = 0f;
        Acc(F, w.boneIndex0, w.weight0, v, ref x, ref y, ref z);
        if (w.weight1 > 0f) Acc(F, w.boneIndex1, w.weight1, v, ref x, ref y, ref z);
        if (w.weight2 > 0f) Acc(F, w.boneIndex2, w.weight2, v, ref x, ref y, ref z);
        if (w.weight3 > 0f) Acc(F, w.boneIndex3, w.weight3, v, ref x, ref y, ref z);
        return new Vector3(x, y, z);
    }
    // the linear part of the vertex's blended skinning matrix (row major, 9 floats)
    static void Lin(float[] F, BoneWeight w, float[] m)
    {
        for (int k = 0; k < 9; k++) m[k] = 0f;
        for (int j = 0; j < 4; j++)
        {
            int bi = j == 0 ? w.boneIndex0 : j == 1 ? w.boneIndex1 : j == 2 ? w.boneIndex2 : w.boneIndex3;
            float x = j == 0 ? w.weight0 : j == 1 ? w.weight1 : j == 2 ? w.weight2 : w.weight3; if (x <= 0f) continue;
            int o = bi * 12;
            m[0] += x * F[o]; m[1] += x * F[o + 1]; m[2] += x * F[o + 2]; m[3] += x * F[o + 4]; m[4] += x * F[o + 5]; m[5] += x * F[o + 6];
            m[6] += x * F[o + 8]; m[7] += x * F[o + 9]; m[8] += x * F[o + 10];
        }
    }
    
    static Vector3 Solve(float[] m, Vector3 d)   // m^-1 d
    {
        float a = m[0], b = m[1], c = m[2], e = m[3], f = m[4], g = m[5], h = m[6], i = m[7], k = m[8];
        float A = f * k - g * i, B = -(e * k - g * h), C = e * i - f * h, det = a * A + b * B + c * C;
        if (Mathf.Abs(det) < 1e-12f) return Vector3.zero;
        float id = 1f / det;
        return new Vector3((A * d.x + (c * i - b * k) * d.y + (b * g - c * f) * d.z) * id,
                           (B * d.x + (a * k - c * h) * d.y + (c * e - a * g) * d.z) * id,
                           (C * d.x + (b * h - a * i) * d.y + (a * f - b * e) * d.z) * id);
    }

    // the radius profile of a bone axis from its skin at bind (mesh space -> world m by sc)
    static Cap Measure(Vector3 A, Vector3 B, List<Vector3> pts, float sc)
    {
        var ax = B - A; float len = ax.magnitude; if (len < 1e-6f) return null; ax /= len;
        int nb = Mathf.Max(1, Mathf.CeilToInt(len * sc / BinLen)); var R = new float[nb]; for (int k = 0; k < nb; k++) R[k] = -1f;
        foreach (var p in pts)
        {
            float u = Vector3.Dot(p - A, ax); if (u < 0f || u > len) continue;
            int k = Mathf.Min(nb - 1, (int)(u * sc / BinLen));
            float r = (p - A - ax * u).magnitude * sc; if (r > R[k]) R[k] = r;
        }
        int last = -1;
        for (int k = 0; k < nb; k++)
        {
            if (R[k] < 0f) continue;
            if (last >= 0) for (int j = last + 1; j < k; j++) R[j] = R[last] + (R[k] - R[last]) * (j - last) / (float)(k - last);
            else for (int j = 0; j < k; j++) R[j] = R[k];
            last = k;
        }
        if (last < 0) return null;
        for (int j = last + 1; j < nb; j++) R[j] = R[last];
        var c = (float[])R.Clone();   // each bin the largest of itself and its neighbours (an enclosing shape)
        for (int k = 0; k < nb; k++) R[k] = Mathf.Max(c[k], Mathf.Max(k > 0 ? c[k - 1] : 0f, k + 1 < nb ? c[k + 1] : 0f));
        return new Cap { R = R, len0 = len * sc };
    }

    void Build()
    {
        built = true;
        var slot = transform.parent;
        if (slot != null && slot.Cast<Transform>().Any(x => x.name.StartsWith("ArcHD_", System.StringComparison.Ordinal))) { dead = true; return; }   // arcade outfit: the SIFAS body is hidden
        foreach (var r in GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (!r.enabled || !r.gameObject.activeInHierarchy) continue;
            var mesh = r.sharedMesh; if (mesh == null || !mesh.isReadable) continue;
            var bones = r.bones; var bp = mesh.bindposes; var bw = mesh.boneWeights; var v0 = mesh.vertices;
            if (bones == null || bones.Length != bp.Length || bw.Length != v0.Length) continue;
            int hips = System.Array.FindIndex(bones, x => x != null && x.name == "Hips"); if (hips < 0) continue;
            Transform hipsT = bones[hips], spine = null; var upLegs = new List<Transform>();
            foreach (Transform ch in hipsT) { if (ch.name.StartsWith("Spine", System.StringComparison.Ordinal)) spine = ch; if (ch.name == "LeftUpLeg" || ch.name == "RightUpLeg") upLegs.Add(ch); }
            if (spine == null || upLegs.Count == 0) continue;
            var pelvis = new bool[bones.Length]; var leg = new bool[bones.Length];
            for (int k = 0; k < bones.Length; k++)
            {
                var x = bones[k]; if (x == null) continue;
                bool underLeg = upLegs.Any(u => x.IsChildOf(u)), underSpine = x.IsChildOf(spine);
                leg[k] = underLeg; pelvis[k] = x == hipsT || (x.IsChildOf(hipsT) && !underLeg && !underSpine) || x == spine;
            }
            float sc = (bones[hips].localToWorldMatrix * bp[hips]).MultiplyVector(Vector3.right).magnitude;   // mesh -> world units
            System.Func<int, Vector3> J = k => bp[k].inverse.MultiplyPoint3x4(Vector3.zero);   // a joint at bind (mesh space)
            float spineTop = float.MaxValue; Vector3 upB = (J(System.Array.IndexOf(bones, spine)) - J(hips)).normalized;
            foreach (Transform ch in spine) if (ch.name.StartsWith("Spine", System.StringComparison.Ordinal)) { int si = System.Array.IndexOf(bones, ch); if (si >= 0) spineTop = Vector3.Dot(J(si) - J(hips), upB); }
            // pieces of the mesh (connected by triangles)
            var tris = mesh.triangles; var root = new int[v0.Length]; for (int i = 0; i < root.Length; i++) root[i] = i;
            System.Func<int, int> find = null; find = x => { while (root[x] != x) { root[x] = root[root[x]]; x = root[x]; } return x; };
            for (int t = 0; t + 2 < tris.Length; t += 3) { int ra = find(tris[t]), rb = find(tris[t + 1]), rc = find(tris[t + 2]); root[rb] = ra; root[find(rc)] = ra; }
            // leg pieces: pieces with purely leg-skinned vertices (her skin, stockings); a skirt panel partly on a thigh has none
            var legPiece = new Dictionary<int, int>();
            for (int i = 0; i < v0.Length; i++) if (W(bw[i], leg) >= 0.999f) { int k = find(i); int c; legPiece.TryGetValue(k, out c); legPiece[k] = c + 1; }
            var legs = new List<Leg>(); var skinRoot = new HashSet<int>();
            foreach (var u in upLegs)
            {
                var kneeT = u.Find(u.name.Replace("UpLeg", "Leg")); if (kneeT == null) continue;
                int ui = System.Array.IndexOf(bones, u), ki = System.Array.IndexOf(bones, kneeT);
                if (ui < 0 || ki < 0) continue;
                var chain = new bool[bones.Length]; for (int k = 0; k < bones.Length; k++) chain[k] = bones[k] != null && (bones[k] == u || bones[k].IsChildOf(u) || k == hips);
                var tp = new List<Vector3>(); int nThigh = 0;
                for (int i = 0; i < v0.Length; i++)
                {
                    int c; if (!legPiece.TryGetValue(find(i), out c) || c < 8 || W(bw[i], chain) < 0.99f) continue;
                    if (W1(bw[i], ui) >= ThighW) { tp.Add(v0[i]); skinRoot.Add(find(i)); nThigh++; }
                    else if (W1(bw[i], ki) >= ThighW) tp.Add(v0[i]);   // the knee (skinned mostly to Leg)
                }
                var cap = nThigh >= 8 ? Measure(J(ui), J(ki), tp, sc) : null; if (cap == null) continue;
                var Lg = new Leg { cap = cap, up = ui, knee = ki, bindDir = bp[hips].MultiplyVector(J(ki) - J(ui)).normalized };
                if (Xp)
                {   // the shin (Leg -> Foot), measured the same way from her own skin skinned to Leg
                    var footT = kneeT.Find(u.name.Replace("UpLeg", "Foot")); int fi = footT != null ? System.Array.IndexOf(bones, footT) : -1;
                    if (fi >= 0)
                    {
                        var sp = new List<Vector3>();
                        for (int i = 0; i < v0.Length; i++)
                        {
                            int c; if (!legPiece.TryGetValue(find(i), out c) || c < 8 || W(bw[i], chain) < 0.99f) continue;
                            if (W1(bw[i], ki) >= ThighW) sp.Add(v0[i]);
                        }
                        if (sp.Count >= 8) { Lg.shin = Measure(J(ki), J(fi), sp, sc); if (Lg.shin != null) Lg.foot = fi; }
                    }
                }
                legs.Add(Lg);
            }
            if (legs.Count == 0) continue;
            int nl = legs.Count;
            // pelvis cloth within reach of a thigh (Reach beyond the knee), its weight factor and its bind clearance from each thigh
            var cand = new List<int>(); var wf = new List<float>(); var c0 = new List<float>(); int skinOut = 0;
            foreach (var L in legs) { L.cap.o = J(L.up) * sc; var e = J(L.knee) * sc - L.cap.o; L.cap.len = e.magnitude; L.cap.ax = e / Mathf.Max(L.cap.len, 1e-6f); }
            for (int i = 0; i < v0.Length; i++)
            {
                var w = bw[i]; float wp = W(w, pelvis), wl = W(w, leg);
                float f = Mathf.Clamp01((wp - 0.5f) / 0.3f) * Mathf.Clamp01(1f - wl / 0.2f); if (f <= 0f) continue;
                if (skinRoot.Contains(find(i))) { skinOut++; continue; }
                if (Vector3.Dot(v0[i] - J(hips), upB) > spineTop) continue;
                var p = v0[i] * sc; bool near = false; var cl = new float[nl];
                for (int k = 0; k < nl; k++) { cl[k] = legs[k].cap.Sd(p); if ((p - legs[k].cap.o).magnitude < legs[k].cap.len + legs[k].cap.R[legs[k].cap.R.Length - 1] + Reach) near = true; }
                if (!near) continue;
                cand.Add(i); wf.Add(f); c0.AddRange(cl);
            }
            if (cand.Count == 0) continue;
            // weld by bind position into nodes; links: triangle edges, and nodes of other pieces closer than ProxR (layers)
            var nodeOf = new Dictionary<Vector3Int, int>(); var node = new int[cand.Count]; var ci = new Dictionary<int, int>(); var nPos = new List<Vector3>();
            for (int k = 0; k < cand.Count; k++)
            {
                var key = Vector3Int.RoundToInt(v0[cand[k]] * sc * 10000f); int n;
                if (!nodeOf.TryGetValue(key, out n)) { n = nodeOf.Count; nodeOf[key] = n; nPos.Add(v0[cand[k]] * sc); }
                node[k] = n; ci[cand[k]] = k;
            }
            int nn = nodeOf.Count; var nbs = new Dictionary<int, float>[nn]; for (int k = 0; k < nn; k++) nbs[k] = new Dictionary<int, float>();
            System.Action<int, int> link = (a, b) => { if (a == b) return; float d = Vector3.Distance(nPos[a], nPos[b]); nbs[a][b] = d; nbs[b][a] = d; };
            for (int t = 0; t + 2 < tris.Length; t += 3)
                for (int e = 0; e < 3; e++) { int a, b; if (ci.TryGetValue(tris[t + e], out a) && ci.TryGetValue(tris[t + (e + 1) % 3], out b)) link(node[a], node[b]); }
            // the hold line of each piece of cloth (its top 1 cm, in her bind up axis: the waist line, the obi edge)
            var pin = new bool[nn]; var nH = nPos.Select(x => Vector3.Dot(x, upB)).ToArray();
            {
                var pc = new int[nn]; for (int k = 0; k < nn; k++) pc[k] = -1;
                for (int k0 = 0; k0 < nn; k0++)
                {
                    if (pc[k0] >= 0) continue;
                    var st = new Stack<int>(); var mem = new List<int>(); st.Push(k0); pc[k0] = k0;
                    while (st.Count > 0) { int x = st.Pop(); mem.Add(x); foreach (int y in nbs[x].Keys) if (pc[y] < 0) { pc[y] = k0; st.Push(y); } }
                    float top = mem.Max(x => nH[x]); foreach (int x in mem) pin[x] = nH[x] >= top - 0.01f;
                }
            }
            int nProx = 0;
            {
                var grid = new Dictionary<Vector3Int, List<int>>();
                for (int k = 0; k < nn; k++) { var g = Vector3Int.FloorToInt(nPos[k] / ProxR); List<int> l; if (!grid.TryGetValue(g, out l)) grid[g] = l = new List<int>(); l.Add(k); }
                for (int k = 0; k < nn; k++)
                {
                    var g = Vector3Int.FloorToInt(nPos[k] / ProxR);
                    for (int dx = -1; dx <= 1; dx++) for (int dy = -1; dy <= 1; dy++) for (int dz = -1; dz <= 1; dz++)
                    {
                        List<int> l; if (!grid.TryGetValue(g + new Vector3Int(dx, dy, dz), out l)) continue;
                        foreach (int j in l) if (j > k && !nbs[k].ContainsKey(j) && (nPos[k] - nPos[j]).sqrMagnitude < ProxR * ProxR) { link(k, j); nProx++; }
                    }
                }
            }
            var s = new Sk { r = r, orig = mesh, bones = bones, bp = bp, bw = bw, v0 = v0, hips = hips, cand = cand.ToArray(), wf = wf.ToArray(), c0 = c0.ToArray(),
                legs = legs.ToArray(), node = node, nNodes = nn, nb = nbs.Select(x => x.Keys.ToArray()).ToArray(), nw = nbs.Select(x => x.Values.ToArray()).ToArray(),
                phiN = new float[nn], pos = new Vector3[cand.Count], p0 = new Vector3[cand.Count], F = new float[bones.Length * 12],
                };
            int hs = nn + nbs.Sum(x => x.Count) + 1; s.heap = new int[hs]; s.hk = new float[hs];
            // the most a node may move: KPin x its distance along the cloth from the hold line (shortest path, keys negated in the
            // max-heap). The cloth hangs from there, so a move fades to 0 at the waist instead of tearing it off her
            s.U = new float[nn];
            {
                var d = s.phiN; for (int k = 0; k < nn; k++) d[k] = pin[k] ? 0f : float.MaxValue;
                int n = 0; for (int k = 0; k < nn; k++) if (pin[k]) { s.heap[n] = k; s.hk[n] = 0f; n++; Up(s.heap, s.hk, n - 1); }
                while (n > 0)
                {
                    int x = s.heap[0]; float kx = -s.hk[0]; n--; s.heap[0] = s.heap[n]; s.hk[0] = s.hk[n]; Down(s.heap, s.hk, n, 0);
                    if (kx > d[x]) continue;
                    for (int j = 0; j < s.nb[x].Length; j++)
                    {
                        int y = s.nb[x][j]; float q = kx + s.nw[x][j]; if (q >= d[y] || n >= s.heap.Length) continue;
                        d[y] = q; s.heap[n] = y; s.hk[n] = -q; n++; Up(s.heap, s.hk, n - 1);
                    }
                }
                for (int k = 0; k < nn; k++) s.U[k] = d[k] == float.MaxValue ? 0f : d[k] * KPin;
                System.Array.Clear(d, 0, nn);
            }
            if (Xp) BuildXp(s, mesh, tris, ci, nPos, nbs, pin, sc, J);
            sks.Add(s);
            Debug.Log(string.Format(IC, "[KNEECLEAR] {0} {1}: {2} pelvis cloth vertices ({3} nodes, {4} layer links) of {5} ({6} on her skin, left out); thigh radius per 2 cm, hip -> knee: {7}",
                member, r.name, cand.Count, nn, nProx, v0.Length, skinOut, string.Join("; ", legs.Select(L => bones[L.up].name + " " + string.Join("/", L.cap.R.Select(x => (x * 100f).ToString("F1", IC))) + " cm"))));
        }
        if (sks.Count == 0) dead = true;
    }

    void LateUpdate()
    {
        if (!On || dead || !SwingSim.ArcExtra) return;
        if (!logRead)
        {
            logRead = true; var a = ArcDance.Arg("-kneeclearlog");
            if (!string.IsNullOrEmpty(a)) { var p = a.Split(':'); if (p.Length == 2) { float.TryParse(p[0], System.Globalization.NumberStyles.Float, IC, out logFrom); float.TryParse(p[1], System.Globalization.NumberStyles.Float, IC, out logTo); } }
        }
        if (!built) Build();
        if (dead) return;
        foreach (var s in sks) if (Xp) RunXp(s); else Run(s);
    }

    // the move spread over the cloth: each node at least its neighbour's move less KTent x the link length (a max-first sweep)
    static void Spread(Sk s)
    {
        // a binary max-heap of (move, node) entries; a node whose move rose is pushed again and its older entries skipped
        int n = 0; var h = s.heap; var k = s.hk; var ph = s.phiN;
        for (int i = 0; i < s.nNodes; i++) if (ph[i] > 0f) { h[n] = i; k[n] = ph[i]; n++; Up(h, k, n - 1); }
        while (n > 0)
        {
            int x = h[0]; float kx = k[0]; n--; h[0] = h[n]; k[0] = k[n]; Down(h, k, n, 0);
            if (kx < ph[x]) continue;   // stale
            var nb = s.nb[x]; var nw = s.nw[x];
            for (int j = 0; j < nb.Length; j++)
            {
                float q = kx - nw[j] * KTent; int y = nb[j]; if (q <= ph[y]) continue;
                ph[y] = q; if (n >= h.Length) continue;
                h[n] = y; k[n] = q; n++; Up(h, k, n - 1);
            }
        }
    }
    static void Up(int[] h, float[] k, int i)
    {
        while (i > 0) { int p = (i - 1) / 2; if (k[i] <= k[p]) break; int t = h[i]; h[i] = h[p]; h[p] = t; float f = k[i]; k[i] = k[p]; k[p] = f; i = p; }
    }
    static void Down(int[] h, float[] k, int n, int i)
    {
        while (true)
        {
            int l = 2 * i + 1, r = l + 1, m = i; if (l < n && k[l] > k[m]) m = l; if (r < n && k[r] > k[m]) m = r; if (m == i) break;
            int t = h[i]; h[i] = h[m]; h[m] = t; float f = k[i]; k[i] = k[m]; k[m] = f; i = m;
        }
    }

    readonly float[] lin = new float[9];
    void Run(Sk s)
    {
        var hipsT = s.bones[s.hips]; bool any = false;
        foreach (var L in s.legs)
        {
            Vector3 hp = s.bones[L.up].position, cur = (s.bones[L.knee].position - hp).normalized, bnd = hipsT.TransformDirection(L.bindDir).normalized;
            float a = Vector3.Angle(bnd, cur); L.raised = a > GateDeg; any |= L.raised;
            var ax = Vector3.Cross(bnd, cur); L.axis = ax.sqrMagnitude > 1e-12f ? ax.normalized : Vector3.up; L.ang = a * Mathf.Deg2Rad;
            L.cap.o = hp; L.cap.len = Vector3.Distance(hp, s.bones[L.knee].position); L.cap.ax = cur;
        }
        if (!any && !NoGate)
        {
            if (s.dirty) Write(s, false);   // legs down: the original mesh again
            return;
        }
        bool log = false;
        if (logTo > 0f)
        {
            if (dir == null) dir = FindObjectsByType<PlayableDirector>(FindObjectsSortMode.None).FirstOrDefault();
            double time = dir != null ? dir.time : -1; log = time >= logFrom && time <= logTo;
        }
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        var F = s.F;
        for (int b = 0; b < s.bones.Length; b++)
        {
            var m = s.bones[b] != null ? s.bones[b].localToWorldMatrix * s.bp[b] : Matrix4x4.identity; int o = b * 12;
            F[o] = m.m00; F[o + 1] = m.m01; F[o + 2] = m.m02; F[o + 3] = m.m03; F[o + 4] = m.m10; F[o + 5] = m.m11;
            F[o + 6] = m.m12; F[o + 7] = m.m13; F[o + 8] = m.m20; F[o + 9] = m.m21; F[o + 10] = m.m22; F[o + 11] = m.m23;
        }
        int nc = s.cand.Length, nl = s.legs.Length, inBefore = 0, inAfter = 0, carried = 0; float deep = 0f, maxMove = 0f;
        for (int ci = 0; ci < nc; ci++) s.p0[ci] = s.pos[ci] = Skin(F, s.bw[s.cand[ci]], s.v0[s.cand[ci]]);
        for (int li = 0; li < nl; li++)
        {
            var L = s.legs[li]; var C = L.cap; var hp = C.o;
            System.Array.Clear(s.phiN, 0, s.nNodes);
            if (!L.raised && !NoGate) continue;
            float Rk = C.Radius(1f);
            for (int ci = 0; ci < nc; ci++)
            {
                float lim = Mathf.Min(Gap, s.c0[ci * nl + li] - G);
                var p = s.pos[ci]; float x = C.Sd(p) - lim; if (x >= 0f) continue;
                inBefore++; deep = Mathf.Max(deep, -x);
                // along the thigh, out past the knee cap (the sphere at the knee joint, + its limit)
                var q = p - hp; float u = Vector3.Dot(q, C.ax), r = (q - C.ax * u).magnitude, rk = Rk + lim;
                float a = C.len + (r < rk ? Mathf.Sqrt(rk * rk - r * r) : 0f) - u;
                int nd = s.node[ci]; if (a > s.phiN[nd]) s.phiN[nd] = a;
            }
            Spread(s);
            for (int ci = 0; ci < nc; ci++)
            {
                int nd = s.node[ci]; float a = Mathf.Min(s.phiN[nd], s.U[nd]) * s.wf[ci];
                if (a > 0f) s.pos[ci] += C.ax * a;
            }
        }
        bool gated = !s.legs.Any(L => L.raised);
        if (NoGate && gated)
        {   // TEST: what the gate skips (nothing is written)
            for (int ci = 0; ci < nc; ci++) { float d = (s.pos[ci] - s.p0[ci]).magnitude; if (d > 1e-5f) { carried++; maxMove = Mathf.Max(maxMove, d); } }
            if (carried > 0) Debug.Log(string.Format(IC, "[KNEECLEARGATE] {0} t={1:F2} below the gate: {2} would move, largest {3:F2} cm, {4} inside", member, Time.time, carried, maxMove * 100f, inBefore));
            if (s.dirty) Write(s, false);
            return;
        }
        if (s.v == null)
        {
            s.v = (Vector3[])s.v0.Clone();
        }
        for (int ci = 0; ci < nc; ci++)
        {
            int i = s.cand[ci]; var dv = s.pos[ci] - s.p0[ci]; float dm = dv.magnitude;
            if (dm < 1e-6f) { s.v[i] = s.v0[i]; continue; }
            carried++; maxMove = Mathf.Max(maxMove, dm);
            Lin(F, s.bw[i], lin);
            s.v[i] = s.v0[i] + Solve(lin, dv);
            if (log) for (int li = 0; li < nl; li++) if (s.legs[li].cap.Sd(s.pos[ci]) < Mathf.Min(0f, s.c0[ci * nl + li])) { inAfter++; break; }
        }
        Write(s, carried > 0);
        if (log)
        {
            double us = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1e6 / System.Diagnostics.Stopwatch.Frequency;
            Debug.Log(string.Format(IC, "[KNEECLEAR] {0} t={1:F3} raised {2}: inside before {3} (deepest {4:F1} cm), carried {5}, largest move {6:F1} cm, inside after {7}, {8:F0} us",
                member, dir != null ? dir.time : -1, string.Join(" ", s.legs.Select(L => s.bones[L.up].name + "=" + (L.raised ? (L.ang * Mathf.Rad2Deg).ToString("F0", IC) : "0"))), inBefore, deep * 100f, carried, maxMove * 100f, inAfter, us));
        }
    }

    // the whole vertex array into the mesh copy (made at the first move; Mesh.SetVertices(array, start,
    // length) takes a slice as the new array, not a range update); moved = false: the original values back
    static void Write(Sk s, bool moved)
    {
        if (!moved && !s.dirty) return;
        if (s.copy == null) { s.copy = Instantiate(s.orig); s.copy.name = s.orig.name + " (knee)"; s.copy.MarkDynamic(); s.r.sharedMesh = s.copy; }
        const UnityEngine.Rendering.MeshUpdateFlags fl = UnityEngine.Rendering.MeshUpdateFlags.DontRecalculateBounds | UnityEngine.Rendering.MeshUpdateFlags.DontValidateIndices;
        int n = s.v0.Length;
        s.copy.SetVertices(moved ? s.v : s.v0, 0, n, fl);
        s.dirty = moved;
    }

    // (audit 12-08) the mesh copies go with the component: the renderer gets its original mesh back
    void OnDestroy()
    {
        foreach (var s in sks)
        {
            if (s.copy == null) continue;
            if (s.r != null && s.r.sharedMesh == s.copy) s.r.sharedMesh = s.orig;
            Destroy(s.copy); s.copy = null;
        }
    }
}
