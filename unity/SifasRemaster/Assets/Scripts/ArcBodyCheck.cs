using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.Playables;

// Whole-body clipping check for the arcade outfit cloth (test aid, read-only; notes/arcade_test/physwork/round3/bodycheck.md).
// -arcbodycheck 1: every rendered frame (the 60 fps capture clock of -record: one frame = one 60 Hz physics tick), after
// every script has posed the member (execution order 3050, after ArcSwing -580), every vertex of every arcade cloth unit
// (all ArcSwing-turned bones: skirts, capes, sleeves, ribbons, ties, bows, tails, hair units) is tested against the member's
// body, split into parts: hips, waist, chest, neck, head, shoulder, upper arm, forearm, hand (palm + every finger phalanx),
// thigh, shin, foot (L / R).
// - Body: the member's own rendered body (under -archd the arcade HD body replaces the SIFAS body: its skin, the rigid
//   outfit over it, the head / face / hair weighted to the Bip001 skeleton). A body vertex: no weight on a turned (cloth)
//   bone, >= RigidW (0.5) of its weight on the Bip001 bones of one part (helper bones kata / arm_04 / hand_06 ... go to the part
//   whose bone segment is nearest at bind). Measured at bind from the mesh data (bindposes), not from a pose. A part bone
//   without a bindpose (Bip001 Arm / ForeArm: the arcade skins the upper arm to kata_01-03, the forearm to arm_04 / 05) takes
//   its bind from the arch file (ArcHd nodeBindL); before 2026-12-02 its pose at the first measured frame stood in for it and the
//   forearm core sat up to 35 cm off the forearm's own vertices (91380 Sarah at 2.0 s, -arcbodydump; the parts log marks it).
// - Part shape: in the part bone's frame, axis bone -> child bone (terminal parts: towards the vertices' centroid), over
//   the vertices' extent along it, H height x A angle bins; per bin the core radius = the 25th percentile distance from the
//   axis of the part's own vertices (the gate's thigh core is the same p25, over all angles per sixth: here per angle too,
//   as chests / hands are not round). Bins with < 3 vertices hold no body (a point there is never inside).
// - Inside: a cloth vertex closer to the axis than the core (bilinear over the filled bins) by more than 0.5 cm (LogMin, as
//   the gate), and by more than 0.5 cm plus its depth at bind when it already sat inside that part at bind (inner layers
//   built into the body, as the gate leaves out cloth within 1 cm of the thigh at bind).
// - Visible: the gate's rule (ArcSwing.MarkVisible) at bind, generalised: outward-facing (normal away from the axis) and
//   within 2 cm of the outermost cloth at its angle and height (48 angle bins, 2 cm height bins), around the hips axis for
//   cloth nearest the torso / legs / head, around the arm part's own axis for cloth nearest an upper arm, forearm or hand.
// - Surface: near a part, also the depth behind the plane of the 4 nearest body vertices (1.5 cm cell, 1 cm lateral).
// - Cloth against cloth: a visible vertex more than 0.5 cm behind another unit's sheet (plane of that unit's 4 nearest
//   vertices this frame), unless it lay behind that unit at bind too (an under-layer by design, BindSide).
// - Joints: within a limb's own skin radius of its pivot, cloth is not tested against the parts above it (Joint).
// Log: per member every 0.5 s of song time (the gate's windows), [ARCBODY] member <slot> <outfit> t= vin= (the worst frame's
// visible vertices inside any part) in= (all, hidden included) depth= (deepest visible, m) then per unit>part
// <worst frame's visible count>/<deepest, cm>@<that frame's song time>.
// -arcbodydump <t>: once at song time t, body vertices, core surface samples and flagged cloth into -shotdir/bodydump_<slot>.txt.
// -arcbodyshots <file>: lines "<slot> <time> <part> <unit|*>": at each time a 4-view close-up (0.9 m, 512 px) of that member
// alone centred on the flagged vertices of that unit / part (else the part), bs_<slot>_<time>_<part>_<view>.png, plus _m.png
// with the flagged vertices marked; quits after the last one.
// -arcclip 1 (the gate's clip rows, notes/arcade_test/measure/clip/CLIP.md): the same body tests every frame (cloth against
// cloth and the 0.5 s window lines are left out unless -arcbodycheck is on too), reduced per member and frame to two numbers:
// d1 = the deepest visible cloth vertex inside a body part, d3 = the 3rd deepest visible vertex of one cloth unit inside one
// body part (the largest such over the unit / part pairs: a patch of at least 3 vertices, not one stray vertex); the outfit's
// units and the head-borne ones (hair strands, head ribbons, earrings: units under Bip001_Head; h3 / h1) apart.
// Layer (l3 / l1): a visible cloth vertex behind another unit's sheet (the cloth against cloth test below, 1.5 cm reach).
// Also, with -arcclip, a visible cloth vertex whose own part (its nearest part at bind) lies in front of it along its outward
// normal (0.5-4 cm) counts as inside that part: the limb came through to the cloth's outside (-arcclipout 0: off). The
// outermost-surface rule for visible takes every mesh, not only the cloth (-arcclipvis 0: off).
// [ARCCLIP] f c<id> t= d3= d1= h3= h1= l3= l1= (cm) n= (visible vertices inside) at= hat= lat=: every frame with d1, h1 or l1 > 1 cm.
// [ARCCLIP] member <slot> c<id> <outfit> frames= d3>1= d3>3= d1>1= d1>3= h3>1= h3>3= l3>1= max3= max1= hmax3= lmax3= (cm @ song
// time) ms=: running totals, every 5 s of song time and at quit (compare/clip.py takes the last one).
// An arcade head (ArcHd headArc: the song-hd girls) is the head part as built; the SIFAS head is used only when it is drawn.
public partial class ArcHd
{
    // the member id of the ArcHd whose arcade root this is (-1: none, e.g. a prop): ArcBodyCheck's gate rows are keyed c<id>
    internal static int BcMemberOf(Transform r) { foreach (var h in Object.FindObjectsOfType<ArcHd>()) if (h != null && h.root == r) return h.memberId; return -1; }
    internal static bool BcHeadArc(Transform r) { foreach (var h in Object.FindObjectsOfType<ArcHd>()) if (h != null && h.root == r) return h.headArc; return false; }
    // the arch file's bind local rotation of every node this ArcHd built (Build: nodeBindL), for the nodes not in bindLocal yet;
    // -1: no ArcHd on this root. Bip001 Arm / ForeArm carry no skin weight in the arcade rigs (the upper arm is on kata_01-03,
    // the forearm on arm_04 / 05), so no mesh has their bindpose and their posed rotation must not stand in for it
    Quaternion[] nodeBindL;
    internal static int BcBindLocal(Transform r, Dictionary<Transform, Quaternion> bindLocal)
    {
        foreach (var h in Object.FindObjectsOfType<ArcHd>())
        {
            if (h == null || h.root != r || h.nodes == null || h.nodeBindL == null) continue;
            int n = 0;
            for (int i = 0; i < h.nodes.Length && i < h.nodeBindL.Length; i++) if (h.nodes[i] != null && !bindLocal.ContainsKey(h.nodes[i])) { bindLocal[h.nodes[i]] = h.nodeBindL[i]; n++; }
            return n;
        }
        return -1;
    }
}
public partial class ArcSwing
{
    internal static List<ArcSwing> BcLive { get { return live; } }
    internal PlayableDirector BcDirector { get { return director; } }
    internal int BcSlot { get { return slotN; } }
    internal Transform BcRoot { get { return bodyRoot; } }
    // the bones this component turns (simulated or aimed: as Build's "turned"), each with its unit's name, and their bind rotations
    internal void BcTurned(Dictionary<Transform, string> unit, Dictionary<Transform, Quaternion> bindLocal)
    {
        foreach (var j in joints)
        {
            if (!bindLocal.ContainsKey(j.t)) bindLocal[j.t] = j.bindLocal;
            if (!(j.sim || j.child != null) || unit.ContainsKey(j.t)) continue;
            unit[j.t] = j.u != null ? j.u.name : j.child != null && j.child.u != null ? j.child.u.name : "?";
        }
        // a reset root's skin stand-in (ArcSwing InitSquash: "<bone>#sq" under the bone) counts as its bone
        foreach (var j in joints) if (j.sq != null) { string u; if (unit.TryGetValue(j.t, out u)) unit[j.sq] = u; bindLocal[j.sq] = Quaternion.identity; }
    }
}

[DefaultExecutionOrder(3050)]
public class ArcBodyCheck : MonoBehaviour
{
    const float LogMin = 0.005f, VisMargin = 0.02f, VisBinH = 0.02f, NearBind = 0.03f, RigidW = 0.5f; const int VbA = 48;
    const float SurfCell = 0.015f, SurfLat = 0.01f;   // the surface test: nearest body vertices within 1.5 cm, at most 1 cm sideways from the nearest
    static readonly System.Globalization.CultureInfo IC = System.Globalization.CultureInfo.InvariantCulture;

    static bool On(string a) { var v = ArcDance.Arg(a); return v != null && v != "0"; }
    static readonly bool FullOn = On("-arcbodycheck"), ClipOn = On("-arcclip");
    const int ClipK = 3; const float ClipLog = 0.01f, ClipSum = 5f;
    static readonly bool ClipVis = ClipOn && ArcDance.Arg("-arcclipvis") != "0";
    static readonly float[] OutT = ArcDance.Arg("-arcclipout") == "0" ? new float[0] : new[] { 0.005f, 0.01f, 0.02f, 0.03f, 0.04f };   // -arcclipout 0: no covered-part probe   // -arcclipvis 0: cloth-only outermost (the -arcbodycheck rule)

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Boot()
    {
        if (!FullOn && !ClipOn) return;
        var go = new GameObject("ArcBodyCheck"); DontDestroyOnLoad(go); go.AddComponent<ArcBodyCheck>();
        if (FullOn) Debug.Log("[ARCBODY] on");
        if (ClipOn) Debug.Log("[ARCCLIP] on" + (FullOn ? " (with the whole -arcbodycheck)" : " (body tests only)"));
    }

    // ---- per member data ----
    class Part
    {
        public string label, bone; public int li; public Transform t; public Vector3 ax, rx, rz; public float h0, h1; public int H, A; public float[] core; public int nv;
        public float maxR; public Vector3 cLocal; public float bR;   // bounding sphere in the bone frame
        public Matrix4x4 bind;   // the part frame at bind in the arcade model space
        public Matrix4x4 w2l; public float sc; public Vector3 cW; public float bRW;   // this frame
        public float Ang(Vector3 v) { return Mathf.Atan2(Vector3.Dot(v, rz), Vector3.Dot(v, rx)) / (2f * Mathf.PI) + 0.5f; }
        // core radius at (h, angle), bilinear over the filled bins; -1: the point's own bin holds no body
        public float Core(float h, float a)
        {
            float fh = (h - h0) / Mathf.Max(h1 - h0, 1e-5f) * H, fa = a * A;
            int bh = Mathf.Clamp((int)fh, 0, H - 1), ba = ((int)Mathf.Floor(fa) % A + A) % A;
            if (core[bh * A + ba] < 0f) return -1f;
            fh = Mathf.Clamp(fh - 0.5f, 0f, H - 1f); fa -= 0.5f;
            int h_ = Mathf.Min((int)fh, Mathf.Max(0, H - 2)); float th = H > 1 ? fh - h_ : 0f; int h2 = Mathf.Min(h_ + 1, H - 1);
            int a0 = Mathf.FloorToInt(fa); float ta = fa - a0; a0 = (a0 % A + A) % A; int a1 = (a0 + 1) % A;
            float s = 0f, w = 0f;
            Add(h_, a0, (1 - th) * (1 - ta), ref s, ref w); Add(h_, a1, (1 - th) * ta, ref s, ref w);
            Add(h2, a0, th * (1 - ta), ref s, ref w); Add(h2, a1, th * ta, ref s, ref w);
            return w > 1e-6f ? s / w : core[bh * A + ba];
        }
        void Add(int h, int a, float wt, ref float s, ref float w) { float c = core[h * A + a]; if (c >= 0f && wt > 0f) { s += c * wt; w += wt; } }
        // depth inside the core in the bone frame's units (> 0: inside), -1e9: outside the part's extent or an empty bin
        // the body surface (bind, bone frame): vertices, normals, a hash grid of cell size `cell`; per bin the outermost radius
        public Vector3[] sp, sn; public Dictionary<long, int[]> grid; public float cell; public float[] outer;
        static long Key(int x, int y, int z) { return ((long)(x + 100000) * 200003L + (y + 100000)) * 200003L + (z + 100000); }
        public void BuildGrid(float c)
        {
            cell = c; var g = new Dictionary<long, List<int>>();
            for (int i = 0; i < sp.Length; i++) { long k = Key(Mathf.FloorToInt(sp[i].x / c), Mathf.FloorToInt(sp[i].y / c), Mathf.FloorToInt(sp[i].z / c)); List<int> l; if (!g.TryGetValue(k, out l)) g[k] = l = new List<int>(); l.Add(i); }
            grid = g.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray());
        }
        // signed distance (bone frame units) of q from the body surface: the plane of its 4 nearest surface vertices within
        // `cell` (centroid, mean normal); +1e9 when none is that near, or when q lies more than `lat` sideways from the nearest
        // (beyond an edge of the surface)
        readonly int[] kn = new int[4]; readonly float[] kd = new float[4];
        public float Surf(Vector3 q, float lat)
        {
            if (grid == null) return 1e9f;
            int n = 0; float c2 = cell * cell;
            int cx = Mathf.FloorToInt(q.x / cell), cy = Mathf.FloorToInt(q.y / cell), cz = Mathf.FloorToInt(q.z / cell);
            for (int x = cx - 1; x <= cx + 1; x++) for (int y = cy - 1; y <= cy + 1; y++) for (int z = cz - 1; z <= cz + 1; z++)
                    {
                        int[] l; if (!grid.TryGetValue(Key(x, y, z), out l)) continue;
                        foreach (int i in l)
                        {
                            float d = (sp[i] - q).sqrMagnitude; if (d > c2) continue;
                            if (n < 4) { kn[n] = i; kd[n] = d; n++; }
                            else { int w = 0; for (int k = 1; k < 4; k++) if (kd[k] > kd[w]) w = k; if (d < kd[w]) { kn[w] = i; kd[w] = d; } }
                        }
                    }
            if (n == 0) return 1e9f;
            Vector3 cen = Vector3.zero, nn = Vector3.zero; int b = 0;
            for (int k = 0; k < n; k++) { cen += sp[kn[k]]; nn += sn[kn[k]]; if (kd[k] < kd[b]) b = k; }
            cen /= n; if (nn.magnitude < 0.5f * n) return 1e9f; nn.Normalize();   // the near vertices disagree (two faces of a thin sheet): no side
            Vector3 dq = q - sp[kn[b]]; if ((dq - nn * Vector3.Dot(dq, nn)).magnitude > lat) return 1e9f;
            return Vector3.Dot(q - cen, nn);
        }
        public float Outer(float h, float a)
        {
            int bh = Mathf.Clamp((int)((h - h0) / Mathf.Max(h1 - h0, 1e-5f) * H), 0, H - 1), ba = ((int)Mathf.Floor(a * A) % A + A) % A;
            return outer[bh * A + ba];
        }
        // the test: the larger of the core depth and the depth behind the body surface (both bone frame units, > 0: inside);
        // surf: the surface gave it. The surface is looked at only inside the bin's outermost body radius (+ lat).
        public float Probe(Vector3 q, float lat, out bool surf)
        {
            surf = false;
            float h = Vector3.Dot(q, ax); if (h < h0 || h > h1) return -1e9f;
            Vector3 v = q - ax * h; float r = v.magnitude, a = Ang(v);
            float c = Core(h, a), dc = c < 0f ? -1e9f : c - r;
            float o = Outer(h, a); if (o < 0f || r > o + lat) return dc;
            float s = Surf(q, lat); if (s > 1e8f) return dc;
            if (-s > dc) { surf = true; return -s; }
            return dc;
        }
        public float Depth(Vector3 q)
        {
            float h = Vector3.Dot(q, ax); if (h < h0 || h > h1) return -1e9f;
            Vector3 v = q - ax * h; float c = Core(h, Ang(v)); if (c < 0f) return -1e9f;
            return c - v.magnitude;
        }
        // bind clearance estimate (model units) for picking the nearest part
        public float Clear(Vector3 q)
        {
            float h = Vector3.Dot(q, ax); Vector3 v = q - ax * h; float r = v.magnitude;
            float hc = Mathf.Clamp(h, h0, h1); float c = Core(hc, Ang(v)); if (c < 0f) c = 0f;
            float dh = Mathf.Abs(h - hc), dr = Mathf.Max(0f, r - c);
            return h == hc ? r - c : Mathf.Sqrt(dh * dh + dr * dr);
        }
    }
    class CMesh { public string name; public Transform[] bones; public Matrix4x4[] bp, M; public BoneWeight[] bw; public Vector3[] v, n; public int[] idx, unit; public bool[] vis; public Vector3[] pre; }
    // cloth against cloth (layer order): the cloth vertices of a member in a hash grid; a vertex's side of another unit's
    // sheet = the plane of the 4 nearest vertices of that unit (the unit of the nearest other-unit vertex) within `cell`,
    // at most `lat` sideways from the nearest, their normals agreeing (not the two faces of a thin sheet)
    class CGrid
    {
        public float cell; public Vector3[] pos; public System.Func<int, Vector3> nrm; public int[] unit;
        readonly Dictionary<long, List<int>> g = new Dictionary<long, List<int>>(); readonly Stack<List<int>> pool = new Stack<List<int>>();
        static long Key(int x, int y, int z) { return ((long)(x + 100000) * 200003L + (y + 100000)) * 200003L + (z + 100000); }
        public void Build(List<int> ids)
        {
            foreach (var l in g.Values) { l.Clear(); pool.Push(l); } g.Clear();
            foreach (int i in ids) { var p = pos[i]; long k = Key(Mathf.FloorToInt(p.x / cell), Mathf.FloorToInt(p.y / cell), Mathf.FloorToInt(p.z / cell)); List<int> l; if (!g.TryGetValue(k, out l)) g[k] = l = pool.Count > 0 ? pool.Pop() : new List<int>(); l.Add(i); }
        }
        readonly List<int> near = new List<int>(); readonly List<float> nd = new List<float>();
        public float Side(Vector3 q, int self, float lat, out int other)
        {
            other = -1; near.Clear(); nd.Clear(); float c2 = cell * cell, best = c2; int bi = -1;
            int cx = Mathf.FloorToInt(q.x / cell), cy = Mathf.FloorToInt(q.y / cell), cz = Mathf.FloorToInt(q.z / cell);
            for (int x = cx - 1; x <= cx + 1; x++) for (int y = cy - 1; y <= cy + 1; y++) for (int z = cz - 1; z <= cz + 1; z++)
                    {
                        List<int> l; if (!g.TryGetValue(Key(x, y, z), out l)) continue;
                        foreach (int i in l) { if (unit[i] == self) continue; float d = (pos[i] - q).sqrMagnitude; if (d > c2) continue; near.Add(i); nd.Add(d); if (d < best) { best = d; bi = i; } }
                    }
            if (bi < 0) return 1e9f;
            other = unit[bi];
            int[] kn = { bi, -1, -1, -1 }; float[] kd = { best, float.MaxValue, float.MaxValue, float.MaxValue };
            for (int j = 0; j < near.Count; j++)
            {
                int i = near[j]; if (i == bi || unit[i] != other) continue;
                int w = 1; for (int k = 2; k < 4; k++) if (kd[k] > kd[w]) w = k; if (nd[j] < kd[w]) { kd[w] = nd[j]; kn[w] = i; }
            }
            Vector3 cen = Vector3.zero, nn = Vector3.zero; int n = 0;
            for (int k = 0; k < 4; k++) if (kn[k] >= 0) { cen += pos[kn[k]]; nn += nrm(kn[k]); n++; }
            cen /= n; if (nn.magnitude < 0.5f * n) return 1e9f; nn.Normalize();
            Vector3 dq = q - pos[bi]; if ((dq - nn * Vector3.Dot(dq, nn)).magnitude > lat) return 1e9f;
            return Vector3.Dot(q - cen, nn);
        }
    }
    // the side of cloth vertex g against unit o's sheet at bind (m): the plane of o's up to 4 nearest bind vertices within 6 cm,
    // their mean normal; 1e9 when o is farther or its normals disagree. Cached per (vertex, unit); asked only for flagged vertices.
    static float BindSide(Member m, int g, int o)
    {
        if (m.bU[g] == o && m.bSd[g] < 1e8f) return m.bSd[g];
        long key = (long)g * 64 + o; float r; if (m.bSdO.TryGetValue(key, out r)) return r;
        Vector3 q = m.gBind[g]; float lim = 0.06f / m.bindSc; lim *= lim; int[] kn = { -1, -1, -1, -1 }; float[] kd = { lim, lim, lim, lim };
        foreach (int i in m.gIds)
        {
            if (m.gUnit[i] != o) continue; float d = (m.gBind[i] - q).sqrMagnitude; int w = 0;
            for (int k = 1; k < 4; k++) if (kd[k] > kd[w]) w = k; if (d < kd[w]) { kd[w] = d; kn[w] = i; }
        }
        Vector3 cen = Vector3.zero, nn = Vector3.zero; int n = 0;
        for (int k = 0; k < 4; k++) if (kn[k] >= 0) { cen += m.gBind[kn[k]]; nn += m.gBindN[kn[k]]; n++; }
        r = 1e9f; if (n > 0 && nn.magnitude >= 0.5f * n) r = Vector3.Dot(q - cen / n, nn.normalized) * m.bindSc;
        m.bSdO[key] = r; return r;
    }
    // a limb joint: cloth within R (the child limb's own skin radius at its joint end, measured) of the child bone's pivot is not
    // tested against the parent-side parts (the next 3 part bones up the hierarchy: Biped clavicles hang from the Neck): sleeve armholes, frills and cuffs that sit in the
    // joint rotate into the parent's static shape when the limb moves away from the bind pose. Still tested against the limb.
    class Joint { public Part q; public float R; public uint skip; }
    class BMesh { public Transform[] bones; public Matrix4x4[] bp; public BoneWeight[] bw; public Vector3[] v; public int[] idx; public string[] partLabel; public bool sifas; }
    class Member
    {
        public ArcSwing a; public int slot; public string outfit; public PlayableDirector dir;
        public List<Part> parts = new List<Part>(); public string[] labels; public int[][] groups;   // groups: parts per label
        public List<CMesh> cloth = new List<CMesh>(); public List<BMesh> body = new List<BMesh>(); public string[] units;
        public Dictionary<long, float> bindIn = new Dictionary<long, float>();   // (cloth vertex, label) -> depth at bind (m), when within 3 cm
        public int[] base0;   // per cloth mesh: global index of its first vertex
        // window
        public int[,] fN, wN, fS, wS; public float[,] wD; public float[,] wT; public int wVin, wIn; public float wDep; public float nextLog;
        // this frame's visible hits: cloth unit u inside body label l, or (cloth) behind the sheet of cloth unit l. Kept apart, not
        // packed as u * 64 + l (+ 32 for cloth): an outfit with more than 32 units (c109_d114 has 53) carried into the unit
        // field and the shots centred on another unit's vertices (hd audit 2026-11-30 #6)
        public struct Hit { public int u, l; public bool cloth; public Vector3 p; }
        public List<Hit> hits = new List<Hit>();
        public Transform hipL, hipR;
        // cloth against cloth: per global cloth vertex (base0[mesh] + vertex) its unit (-1: not cloth), this frame's position /
        // normal (normal computed on demand, stamp gNst), the bind relation (the other unit nearest at bind and the side of its sheet)
        public int gTot, frameNo; public int[] gUnit, gMesh, gIdx, gNst, bU; public Vector3[] gPos, gNrm, gBind, gBindN; public float[] bSd; public float bindSc; public readonly Dictionary<long, float> bSdO = new Dictionary<long, float>(); public CGrid cg; public List<int> gIds = new List<int>(); public List<Joint> joints = new List<Joint>();
        public int[,] fC, wC; public float[,] wCD, wCT;
        // -arcclip: per (unit, part) this frame's ClipK deepest visible depths; the running totals
        public int id = -1; public float[] topK, topC; public bool[] uHead; public int[] cov; public string covLog; public int cN, c3a, c3b, c1a, c1b, h3a, h3b, l3a; public float m3, m3t, m1, m1t, mh3, mh3t, ml3, ml3t; public double cMs; public float nextSum;
    }
    readonly Dictionary<ArcSwing, Member> members = new Dictionary<ArcSwing, Member>();
    float dumpAt = -1f; bool dumped;
    readonly SortedDictionary<float, List<string[]>> shots = new SortedDictionary<float, List<string[]>>(); bool shooting, shotsMode;

    void Start()
    {
        float t; if (float.TryParse(ArcDance.Arg("-arcbodydump") ?? "", System.Globalization.NumberStyles.Float, IC, out t)) dumpAt = t;
        var sf = ArcDance.Arg("-arcbodyshots");
        if (!string.IsNullOrEmpty(sf) && File.Exists(sf))
        {
            foreach (var line in File.ReadAllLines(sf))
            {
                var f = line.Split((char[])null, System.StringSplitOptions.RemoveEmptyEntries); float tt;
                if (f.Length < 4 || !float.TryParse(f[1], System.Globalization.NumberStyles.Float, IC, out tt)) continue;
                List<string[]> l; if (!shots.TryGetValue(tt, out l)) shots[tt] = l = new List<string[]>(); l.Add(f);
            }
            shotsMode = shots.Count > 0;
            Debug.Log("[ARCBODY] shots: " + shots.Values.Sum(l => l.Count) + " at " + shots.Count + " times from " + sf);
        }
    }

    void LateUpdate()
    {
        foreach (var a in ArcSwing.BcLive)
            if (a != null && !members.ContainsKey(a))
            {
                Member m = null;
                try { m = Init(a); } catch (System.Exception e) { Debug.LogException(e); }
                members[a] = m;
            }
        foreach (var kv in members.ToList()) if (kv.Key == null) members.Remove(kv.Key);
        bool dumpNow = false;
        foreach (var m in members.Values)
        {
            if (m == null || m.dir == null || m.dir.state != PlayState.Playing) continue;
            if (dumpAt >= 0f && !dumped && m.dir.time >= dumpAt) dumpNow = true;
            try { Measure(m, dumpNow); } catch (System.Exception e) { Debug.LogException(e); }
        }
        if (dumpNow) dumped = true;
        if (shotsMode && !shooting && shots.Count > 0)
        {
            var any = members.Values.FirstOrDefault(x => x != null && x.dir != null);
            if (any != null && any.dir.time >= shots.Keys.First() - 1e-4) { shooting = true; StartCoroutine(Shoot()); }
        }
    }

    // ---- init: body parts and cloth from the mesh data at bind ----
    static readonly System.Text.RegularExpressions.Regex RxLimb = new System.Text.RegularExpressions.Regex("^Bip001_(Left|Right)(Shoulder|Arm|ForeArm|Hand|UpLeg|Leg|Foot|ToeBase|Toebase)$");
    static readonly System.Text.RegularExpressions.Regex RxFinger = new System.Text.RegularExpressions.Regex("^Bip001_(Left|Right)Hand(Thumb|Index|Middle|Ring|Pinky)([123])$");

    Member Init(ArcSwing a)
    {
        var root = a.BcRoot; if (root == null) return null;
        var m = new Member { a = a, slot = a.BcSlot, dir = a.BcDirector, outfit = root.name.StartsWith("ArcHD_") ? root.name.Substring(6) : root.name };
        var unitOf = new Dictionary<Transform, string>(); var bindLocal = new Dictionary<Transform, Quaternion>(); a.BcTurned(unitOf, bindLocal);
        var nodes = root.GetComponentsInChildren<Transform>(true);
        var byName = new Dictionary<string, Transform>(); foreach (var n in nodes) if (!byName.ContainsKey(n.name)) byName[n.name] = n;
        var dups = nodes.GroupBy(n => n.name).Where(g => g.Count() > 1 && g.Key.StartsWith("Bip001_")).Select(g => g.Key + " x" + g.Count()).ToArray();
        if (dups.Length > 0) Debug.Log("[ARCBODY] member " + a.BcSlot + ": duplicate node names (the first is used): " + string.Join(" ", dups));
        Matrix4x4 toModel = root.worldToLocalMatrix; float rootSc = Mathf.Abs(root.lossyScale.x);
        // bind matrices (model = root space at bind) of every node: from the bindposes of the skinned meshes, else from the parent
        var smrs = root.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r.enabled && r.gameObject.activeInHierarchy && r.sharedMesh != null).ToArray();
        var mbind = new Dictionary<Transform, Matrix4x4>();
        foreach (var r in smrs)
        {
            if (r.bones == null || r.bones.Length == 0) continue;
            Matrix4x4 rm = toModel * r.transform.localToWorldMatrix; var bp = r.sharedMesh.bindposes;
            for (int b = 0; b < r.bones.Length && b < bp.Length; b++) if (r.bones[b] != null && !mbind.ContainsKey(r.bones[b])) mbind[r.bones[b]] = rm * bp[b].inverse;
        }
        var bound = new HashSet<Transform>(mbind.Keys);   // nodes with a bindpose; the others: parent chain x bind local (rig: ArcHd retarget, else swing bind, else the pose now)
        System.Func<Transform, Matrix4x4> MB = null;
        MB = t =>
        {
            Matrix4x4 M; if (t == null || t == root) return Matrix4x4.identity;
            if (mbind.TryGetValue(t, out M)) return M;
            Quaternion q; if (!bindLocal.TryGetValue(t, out q)) q = t.localRotation;
            M = MB(t.parent) * Matrix4x4.TRS(t.localPosition, q, t.localScale); mbind[t] = M; return M;
        };
        // nodes without a bindpose (Arm / ForeArm): the arch's bind local rotation (ArcHd), not the pose at this first frame
        var rigBind = new HashSet<Transform>(bindLocal.Keys); int nRig = ArcHd.BcBindLocal(root, bindLocal); rigBind = new HashSet<Transform>(bindLocal.Keys.Where(t => !rigBind.Contains(t)));
        Debug.Log("[ARCBODY] member " + m.slot + " nodes without a bindpose: " + (nRig < 0 ? "no ArcHd on this root, the pose at the first frame stands in" : "bind from the arch file (" + nRig + " nodes)") + ": "
            + string.Join(" ", nodes.Where(t => t != root && !bound.Contains(t) && t.name.StartsWith("Bip001_") && !unitOf.ContainsKey(t)).Select(t => t.name.Replace("Bip001_", "") + (rigBind.Contains(t) ? "" : "(pose)")).ToArray()));
        // parts
        System.Func<Transform, Vector3> BP = t => MB(t).MultiplyPoint3x4(Vector3.zero);
        var defs = new List<string[]>();   // label, bone, child
        defs.Add(new[] { "hips", "Bip001_Hips", "Bip001_Spine" }); defs.Add(new[] { "waist", "Bip001_Spine", "Bip001_Spine1" });
        defs.Add(new[] { "chest", "Bip001_Spine1", byName.ContainsKey("Bip001_Spine2") ? "Bip001_Spine2" : "Bip001_Neck" });
        if (byName.ContainsKey("Bip001_Spine2")) defs.Add(new[] { "chest", "Bip001_Spine2", "Bip001_Neck" });
        defs.Add(new[] { "neck", "Bip001_Neck", "Bip001_Head" }); defs.Add(new[] { "head", "Bip001_Head", "Bip001_HeadNub" });
        foreach (var S in new[] { "Left", "Right" })
        {
            string s = S == "Left" ? "_L" : "_R";
            defs.Add(new[] { "shoulder" + s, "Bip001_" + S + "Shoulder", "Bip001_" + S + "Arm" });
            defs.Add(new[] { "upperarm" + s, "Bip001_" + S + "Arm", "Bip001_" + S + "ForeArm" });
            defs.Add(new[] { "forearm" + s, "Bip001_" + S + "ForeArm", "Bip001_" + S + "Hand" });
            defs.Add(new[] { "hand" + s, "Bip001_" + S + "Hand", "Bip001_" + S + "HandMiddle1" });
            foreach (var f in new[] { "Thumb", "Index", "Middle", "Ring", "Pinky" })
                for (int k = 1; k <= 3; k++) defs.Add(new[] { "hand" + s, "Bip001_" + S + "Hand" + f + k, "Bip001_" + S + "Hand" + f + (k + 1) });
            defs.Add(new[] { "thigh" + s, "Bip001_" + S + "UpLeg", "Bip001_" + S + "Leg" });
            defs.Add(new[] { "shin" + s, "Bip001_" + S + "Leg", "Bip001_" + S + "Foot" });
            defs.Add(new[] { "foot" + s, "Bip001_" + S + "Foot", byName.ContainsKey("Bip001_" + S + "ToeBase") ? "Bip001_" + S + "ToeBase" : "Bip001_" + S + "Toebase" });
            defs.Add(new[] { "foot" + s, byName.ContainsKey("Bip001_" + S + "ToeBase") ? "Bip001_" + S + "ToeBase" : "Bip001_" + S + "Toebase", "" });
        }
        var partOf = new Dictionary<Transform, int>();
        foreach (var d in defs)
        {
            Transform t; if (!byName.TryGetValue(d[1], out t) || unitOf.ContainsKey(t)) continue;
            var p = new Part { label = d[0], bone = d[1], t = t };
            partOf[t] = m.parts.Count; m.parts.Add(p);
            Transform c; p.ax = d[2] != "" && byName.TryGetValue(d[2], out c) ? MB(t).inverse.MultiplyPoint3x4(BP(c)) : Vector3.zero;   // child in the bone frame
        }
        if (m.parts.Count == 0) return null;
        // helper Bip001 bones (kata, arm_04 / 05, hand_06, nubs, eye controls): the part whose bone segment is nearest at bind
        foreach (var n in nodes)
        {
            if (!n.name.StartsWith("Bip001_") || partOf.ContainsKey(n) || unitOf.ContainsKey(n) || n.name == "Bip001_Footsteps") continue;
            Vector3 q = BP(n); int best = -1; float bd = float.MaxValue;
            for (int i = 0; i < m.parts.Count; i++)
            {
                var p = m.parts[i]; Vector3 A = BP(p.t), B = MB(p.t).MultiplyPoint3x4(p.ax);
                Vector3 AB = B - A; float tt = Mathf.Clamp01(Vector3.Dot(q - A, AB) / Mathf.Max(AB.sqrMagnitude, 1e-9f)); float dd = (q - (A + AB * tt)).sqrMagnitude;
                if (dd < bd) { bd = dd; best = i; }
            }
            if (best >= 0) partOf[n] = best;
        }
        // the head's own nodes (head set, face, hair and ornament nodes under Bip001_Head that this component does not turn):
        // the head part; other non-Bip001 nodes (rigid outfit bones) carry no body
        int headP = m.parts.FindIndex(p => p.label == "head");
        if (headP >= 0)
            foreach (var n in nodes)
            {
                if (partOf.ContainsKey(n) || unitOf.ContainsKey(n)) continue;
                bool under = false, turnedUp = false;
                for (var x = n.parent; x != null && x != root; x = x.parent) { if (unitOf.ContainsKey(x)) turnedUp = true; if (x == m.parts[headP].t) { under = true; break; } }
                if (under && !turnedUp) partOf[n] = headP;
            }
        m.labels = m.parts.Select(p => p.label).Distinct().ToArray();
        foreach (var p in m.parts) p.li = System.Array.IndexOf(m.labels, p.label);
        m.groups = m.labels.Select(l => Enumerable.Range(0, m.parts.Count).Where(i => m.parts[i].label == l).ToArray()).ToArray();
        // every renderer as (bones, bindposes, weights, vertices); rigid meshes and the bone-less face as one bone (their node)
        var meshes = new List<KeyValuePair<Renderer, object[]>>();
        foreach (var r in root.GetComponentsInChildren<Renderer>(true))
        {
            if (!r.enabled || !r.gameObject.activeInHierarchy) continue;
            Mesh mesh = null; Transform[] bones; Matrix4x4[] bp; BoneWeight[] bw;
            var smr = r as SkinnedMeshRenderer;
            if (smr != null) mesh = smr.sharedMesh; else { var mf = r.GetComponent<MeshFilter>(); if (mf != null) mesh = mf.sharedMesh; }
            if (mesh == null || !mesh.isReadable) continue;
            var vs = mesh.vertices;
            if (smr != null && smr.bones != null && smr.bones.Length > 0)
            {
                bones = smr.bones; bp = mesh.bindposes; bw = mesh.boneWeights;   // bp: mesh -> bone at bind, so MB(bone) * bp: mesh -> model
            }
            else
            {
                var node = r.transform.parent; if (node == null) continue;
                bones = new[] { node }; bp = new[] { node.worldToLocalMatrix * r.transform.localToWorldMatrix };
                bw = new BoneWeight[vs.Length]; for (int i = 0; i < bw.Length; i++) bw[i] = new BoneWeight { boneIndex0 = 0, weight0 = 1f };
            }
            if (bw.Length != vs.Length) continue;
            meshes.Add(new KeyValuePair<Renderer, object[]>(r, new object[] { bones, bp, bw, vs, mesh.normals }));
        }
        // the body vertices of each part, in the part bone's bind frame
        var pts = m.parts.Select(_ => new List<Vector3>()).ToArray(); var nrm = m.parts.Select(_ => new List<Vector3>()).ToArray();
        var bodyM = new List<Vector3>(); var bodyL = new List<string>();   // -arcclip visibility: every body vertex at bind (model) and its part label
        var cl = new List<KeyValuePair<CMesh, Vector3[][]>>();   // cloth: the mesh and its bind positions / normals (model)
        var meshLog = new System.Text.StringBuilder();
        foreach (var kv in meshes)
        {
            var bones = (Transform[])kv.Value[0]; var bp = (Matrix4x4[])kv.Value[1]; var bw = (BoneWeight[])kv.Value[2]; var vs = (Vector3[])kv.Value[3]; var ns = (Vector3[])kv.Value[4];
            var Mb = bones.Select((b, i) => b != null ? MB(b) * bp[i] : Matrix4x4.identity).ToArray();   // mesh -> model at bind
            var turned = bones.Select(b => b != null && unitOf.ContainsKey(b)).ToArray();
            var pi = bones.Select(b => { int x; return b != null && partOf.TryGetValue(b, out x) ? x : -1; }).ToArray();
            var cIdx = new List<int>(); var cUnit = new List<int>(); var bIdx = new List<int>(); var bPart = new List<int>();
            var pB = new Vector3[vs.Length]; var nB = new Vector3[vs.Length];
            var unitsL = m.units == null ? new List<string>() : m.units.ToList();
            for (int i = 0; i < vs.Length; i++)
            {
                var w = bw[i]; int[] bi = { w.boneIndex0, w.boneIndex1, w.boneIndex2, w.boneIndex3 }; float[] ww = { w.weight0, w.weight1, w.weight2, w.weight3 };
                float tw = 0f, best = 0f; int bestB = -1; var pw = new Dictionary<int, float>(); float sum = 0f;
                Vector3 p = Vector3.zero, n = Vector3.zero;
                for (int k = 0; k < 4; k++)
                {
                    if (ww[k] <= 0f || bi[k] >= bones.Length) continue; sum += ww[k];
                    p += Mb[bi[k]].MultiplyPoint3x4(vs[i]) * ww[k]; if (ns != null && ns.Length > i) n += Mb[bi[k]].MultiplyVector(ns[i]) * ww[k];
                    if (turned[bi[k]]) { tw += ww[k]; if (ww[k] > best) { best = ww[k]; bestB = bi[k]; } }
                    else if (pi[bi[k]] >= 0) { float x; pw.TryGetValue(pi[bi[k]], out x); pw[pi[bi[k]]] = x + ww[k]; }
                }
                pB[i] = p; nB[i] = n.normalized;
                if (tw >= 0.25f)   // cloth (the gate's ClearMinW): the unit of its heaviest turned bone
                {
                    string u = unitOf[bones[bestB]]; int ui = unitsL.IndexOf(u); if (ui < 0) { ui = unitsL.Count; unitsL.Add(u); }
                    cIdx.Add(i); cUnit.Add(ui); continue;
                }
                if (tw > 0f || pw.Count == 0) continue;   // touched by a cloth bone, or on no body part: not body
                var top = pw.OrderByDescending(x => x.Value).First(); if (top.Value < RigidW * sum) continue;
                var Mi = MB(m.parts[top.Key].t).inverse;
                pts[top.Key].Add(Mi.MultiplyPoint3x4(p)); nrm[top.Key].Add(Mi.MultiplyVector(nB[i]).normalized); bIdx.Add(i); bPart.Add(top.Key);
                bodyM.Add(p); bodyL.Add(m.parts[top.Key].label);
            }
            m.units = unitsL.ToArray();
            meshLog.Append(string.Format(" {0}({1}:{2}v body {3} cloth {4})", kv.Key.name, bones.Length == 1 ? Chain(bones[0], root) : bones.Length + " bones", vs.Length, bIdx.Count, cIdx.Count));
            if (bIdx.Count > 0) m.body.Add(new BMesh { bones = bones, bp = bp, bw = bw, v = vs, idx = bIdx.ToArray(), partLabel = bPart.Select(x => m.parts[x].label).ToArray() });
            if (cIdx.Count > 0)
            {
                var C = new CMesh { name = kv.Key.name, bones = bones, bp = bp, M = new Matrix4x4[bones.Length], bw = bw, v = vs, n = ns != null && ns.Length == vs.Length ? ns : new Vector3[vs.Length], idx = cIdx.ToArray(), unit = cUnit.ToArray(), vis = new bool[vs.Length], pre = new Vector3[vs.Length] };
                m.cloth.Add(C); cl.Add(new KeyValuePair<CMesh, Vector3[][]>(C, new[] { pB, nB }));
            }
        }
        if (m.units == null) m.units = new string[0];
        Debug.Log("[ARCBODY] member " + m.slot + " meshes:" + meshLog + "; skipped renderers: " + string.Join(" ", root.GetComponentsInChildren<Renderer>(true).Where(r => !meshes.Any(x => x.Key == r)).Select(r => r.name + (r.enabled && r.gameObject.activeInHierarchy ? "" : "(off)")).ToArray()));
        foreach (var p in m.parts) p.bind = MB(p.t);
        // SIFAS head (-archdhead sifas, the 10089 / 11001 default: the arcade head part is not built, the SIFAS head, hair and
        // face are moved onto the arcade Bip001_Head every frame): the head part is measured from the SIFAS head renderers
        // (every SkinnedMeshRenderer of the SIFAS member whose bones all hang under its Head), in the SIFAS Head frame, from the
        // pose at this first frame (their bindposes are in the SIFAS model space). Hair on SIFAS swing bones (SwingSim) is left out.
        {
            Transform arcHead; byName.TryGetValue("Bip001_Head", out arcHead);
            var mem = GameObject.Find("EntryPoint/Live/Members/Member" + m.slot);
            Transform sh = mem == null ? null : mem.GetComponentsInChildren<Transform>(true).FirstOrDefault(x => x.name == "Head" && x.parent != null && x.parent.name == "Neck");
            int hp = m.parts.FindIndex(p => p.label == "head");
            // an arcade head (song-hd girls, -archdhead arc): ArcHd hides the whole SIFAS member at pre-cull (its renderers stay
            // enabled), so its head is not what is drawn: the head part stays the arcade one (2026-12-02, Saint Snow)
            if (ArcHd.BcHeadArc(root)) { sh = null; Debug.Log("[ARCBODY] member " + m.slot + " head from the arcade head (ArcHd arcade head, the SIFAS member is hidden)"); }
            if (sh != null && arcHead != null && hp >= 0)
            {
                var swing = new HashSet<Transform>(SwingBones(mem.transform));
                var P = new List<Vector3>(); var PN = new List<Vector3>(); var hl = new System.Text.StringBuilder(); var w2l = sh.worldToLocalMatrix;
                foreach (var r in mem.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    if (!r.enabled || !r.gameObject.activeInHierarchy || r.sharedMesh == null || !r.sharedMesh.isReadable) continue;
                    var mesh = r.sharedMesh; bool boneless = r.bones == null || r.bones.Length == 0;
                    var bones = boneless ? new[] { r.transform } : r.bones;
                    if (r.name == "Body" || bones.Any(b => b == null)) continue;
                    var bp = boneless ? new[] { Matrix4x4.identity } : mesh.bindposes; var vs = mesh.vertices; var ns = mesh.normals;
                    var bw = boneless ? Enumerable.Repeat(new BoneWeight { weight0 = 1f }, vs.Length).ToArray() : mesh.boneWeights;
                    var M = bones.Select((b, i) => b.localToWorldMatrix * bp[i]).ToArray(); var idx = new List<int>(); int sw = 0;
                    for (int i = 0; i < vs.Length; i++)
                    {
                        var w = bw[i]; int db = w.boneIndex0; float dw = w.weight0;
                        if (w.weight1 > dw) { dw = w.weight1; db = w.boneIndex1; } if (w.weight2 > dw) { dw = w.weight2; db = w.boneIndex2; } if (w.weight3 > dw) { dw = w.weight3; db = w.boneIndex3; }
                        if (!bones[db].IsChildOf(sh)) continue;
                        if (swing.Contains(bones[db])) { sw++; continue; }
                        P.Add(w2l.MultiplyPoint3x4(SkinM(M, w, vs[i]))); idx.Add(i);
                        Vector3 nw = ns != null && ns.Length > i ? M[w.boneIndex0].MultiplyVector(ns[i]) * w.weight0 + M[w.boneIndex1].MultiplyVector(ns[i]) * w.weight1
                            + M[w.boneIndex2].MultiplyVector(ns[i]) * w.weight2 + M[w.boneIndex3].MultiplyVector(ns[i]) * w.weight3 : Vector3.zero;
                        PN.Add(w2l.MultiplyVector(nw).normalized);
                    }
                    hl.Append(" " + r.name + ":" + idx.Count + "/" + vs.Length + (sw > 0 ? " (" + sw + " on swing bones)" : ""));
                    if (idx.Count > 0) m.body.Add(new BMesh { bones = bones, bp = bp, bw = bw, v = vs, idx = idx.ToArray(), partLabel = idx.Select(_ => "head").ToArray(), sifas = true });
                }
                if (P.Count >= 100)
                {
                    var p = m.parts[hp]; var rel = (arcHead.worldToLocalMatrix * sh.localToWorldMatrix).inverse; int na = pts[hp].Count;   // the arcade head-weighted vertices (accessories) into the SIFAS Head frame
                    foreach (var q in pts[hp]) P.Add(rel.MultiplyPoint3x4(q));
                    foreach (var q in nrm[hp]) PN.Add(rel.MultiplyVector(q).normalized);
                    p.t = sh; p.bone = "SIFAS_Head+" + na; p.ax = Vector3.zero; pts[hp] = P; nrm[hp] = PN;
                    p.bind = MB(arcHead) * (arcHead.worldToLocalMatrix * sh.localToWorldMatrix);
                    Debug.Log(string.Format(IC, "[ARCBODY] member {0}: head from the SIFAS head ({1:F3} m from Bip001_Head now):{2}", m.slot, Vector3.Distance(sh.position, arcHead.position), hl));
                }
            }
        }
        // part shapes
        var sbLog = new System.Text.StringBuilder();
        for (int i = 0; i < m.parts.Count; i++)
        {
            var p = m.parts[i]; var P = pts[i]; p.nv = P.Count;
            bool small = p.label.StartsWith("hand") && p.bone.Contains("Hand") && !p.bone.EndsWith("Hand") || p.bone.Contains("Toe");
            bool round = p.label.StartsWith("upperarm") || p.label.StartsWith("forearm") || p.label.StartsWith("thigh") || p.label.StartsWith("shin");
            if (p.ax.sqrMagnitude < 1e-10f) p.ax = P.Count > 0 ? Avg(P) : Vector3.up;   // terminal part: towards the centroid
            p.ax = p.ax.sqrMagnitude > 1e-10f ? p.ax.normalized : Vector3.up;
            p.rx = Vector3.Cross(p.ax, Mathf.Abs(p.ax.y) < 0.9f ? Vector3.up : Vector3.right).normalized; p.rz = Vector3.Cross(p.ax, p.rx);
            if (P.Count < 12) { p.core = null; sbLog.Append(" " + p.bone + ":" + P.Count + "(none)"); continue; }
            var hs = P.Select(q => Vector3.Dot(q, p.ax)).OrderBy(x => x).ToList();
            p.h0 = hs[hs.Count / 100]; p.h1 = hs[hs.Count - 1 - hs.Count / 100];
            float binH = (small ? 0.01f : round ? 0.03f : 0.025f) / rootSc;
            p.H = Mathf.Clamp(Mathf.CeilToInt((p.h1 - p.h0) / binH), 1, 24); p.A = small ? 8 : round ? 16 : 24;
            var bins = new List<float>[p.H * p.A]; for (int k = 0; k < bins.Length; k++) bins[k] = new List<float>();
            foreach (var q in P)
            {
                float h = Vector3.Dot(q, p.ax); if (h < p.h0 || h > p.h1) continue; Vector3 v = q - p.ax * h;
                int bh = Mathf.Clamp((int)((h - p.h0) / Mathf.Max(p.h1 - p.h0, 1e-5f) * p.H), 0, p.H - 1), ba = Mathf.Clamp((int)(p.Ang(v) * p.A), 0, p.A - 1);
                bins[bh * p.A + ba].Add(v.magnitude);
            }
            p.core = new float[bins.Length]; int filled = 0;
            for (int k = 0; k < bins.Length; k++) { if (bins[k].Count < 3) { p.core[k] = -1f; continue; } bins[k].Sort(); p.core[k] = bins[k][bins[k].Count / 4]; filled++; }
            p.outer = bins.Select(l => l.Count >= 3 ? l[l.Count - 1] : -1f).ToArray();
            p.sp = P.ToArray(); p.sn = nrm[i].ToArray(); p.BuildGrid(SurfCell / rootSc);
            var cs = p.core.Where(x => x >= 0f).OrderBy(x => x).ToList();
            p.maxR = cs.Count > 0 ? cs[cs.Count - 1] : 0f; p.cLocal = p.ax * (p.h0 + p.h1) * 0.5f; p.bR = Mathf.Sqrt(Sq((p.h1 - p.h0) * 0.5f) + Sq(p.outer.Max())) + 0.01f / rootSc;
            sbLog.Append(string.Format(IC, " {0}/{1}:{2}v,{3:F1}cm,r{4:F1}/{5:F1}/{6:F1},{7}/{8}", p.label, p.bone.Replace("Bip001_", "") + (bound.Contains(p.t) ? "" : rigBind.Contains(p.t) ? "(rig bind)" : "(pose bind)"), P.Count, (p.h1 - p.h0) * rootSc * 100f,
                cs.Count > 0 ? cs[0] * rootSc * 100f : 0f, cs.Count > 0 ? cs[cs.Count / 2] * rootSc * 100f : 0f, p.maxR * rootSc * 100f, filled, bins.Length));
            if (cs.Count == 0) p.core = null;
        }
        m.parts.RemoveAll(p => p.core == null);
        m.groups = m.labels.Select(l => Enumerable.Range(0, m.parts.Count).Where(i => m.parts[i].label == l).ToArray()).ToArray();
        // limb joints (Joint): the next 3 parts up the bone hierarchy
        {
            var jl = new System.Text.StringBuilder();
            foreach (var q in m.parts)
            {
                bool limb = q.label.StartsWith("shoulder") || q.label.StartsWith("upperarm") || q.label.StartsWith("forearm") || q.label.StartsWith("thigh") || q.label.StartsWith("shin")
                    || q.label.StartsWith("hand") && q.bone.EndsWith("Hand") || q.label.StartsWith("foot") && q.bone.EndsWith("Foot");
                if (!limb || q.outer == null) continue;
                uint skip = 0; int lv = 0; var names = new List<string>();
                for (var t = q.t.parent; t != null && lv < 3; t = t.parent)
                {
                    var pp = m.parts.FirstOrDefault(x => x.t == t); if (pp == null) continue;
                    int l = System.Array.IndexOf(m.labels, pp.label); if (l >= 0 && pp.label != q.label) { skip |= 1u << l; names.Add(pp.label); } lv++;
                }
                if (skip == 0) continue;
                float R = 0f; for (int bh = 0; bh < Mathf.Min(2, q.H); bh++) for (int ai = 0; ai < q.A; ai++) R = Mathf.Max(R, q.outer[bh * q.A + ai]);
                if (R <= 0f) continue;
                m.joints.Add(new Joint { q = q, R = R, skip = skip }); jl.Append(string.Format(IC, " {0}:{1:F1}cm>{2}", q.label, R * rootSc * 100f, string.Join("/", names.ToArray())));
            }
            Debug.Log("[ARCBODY] member " + m.slot + " joints (limb: skin radius at the joint, parent parts not tested within it):" + jl);
        }
        Debug.Log(string.Format(IC, "[ARCBODY] member {0} {1}: parts (label/bone (rig bind / pose bind: no bindpose, bind from the retarget / from the pose at start): body vertices, extent, core radius min/median/max cm, filled bins){2}", m.slot, m.outfit, sbLog));
        // cloth: per vertex the nearest part at bind (its visibility frame), the bind-near (vertex, label) pairs, then visibility
        Transform hL, hR, sp; byName.TryGetValue("Bip001_LeftUpLeg", out hL); byName.TryGetValue("Bip001_RightUpLeg", out hR); byName.TryGetValue("Bip001_Spine", out sp);
        m.hipL = hL; m.hipR = hR;
        if (hL == null || hR == null || sp == null) { Debug.LogWarning("[ARCBODY] member " + m.slot + ": no hips frame, every cloth vertex visible"); }
        Matrix4x4 bodyF = Matrix4x4.identity;
        if (hL != null && hR != null && sp != null)
        {
            Vector3 c = (BP(hL) + BP(hR)) * 0.5f, up = (BP(sp) - c).normalized, x = Vector3.ProjectOnPlane(BP(hR) - BP(hL), up).normalized, z = Vector3.Cross(up, x);
            var F = new Matrix4x4(); F.SetColumn(0, x); F.SetColumn(1, up); F.SetColumn(2, z); F.SetColumn(3, new Vector4(c.x, c.y, c.z, 1f)); bodyF = F.inverse;
        }
        System.Func<Part, Matrix4x4> PartF = p =>
        {
            var F = new Matrix4x4(); var B = p.bind; F.SetColumn(0, B.MultiplyVector(p.rx).normalized); F.SetColumn(1, B.MultiplyVector(p.ax).normalized); F.SetColumn(2, B.MultiplyVector(p.rz).normalized);
            var o = B.MultiplyPoint3x4(Vector3.zero); F.SetColumn(3, new Vector4(o.x, o.y, o.z, 1f)); return F.inverse;
        };
        var domF = new List<Matrix4x4> { bodyF }; var domName = new List<string> { "body" }; var armDom = new Dictionary<string, int>();
        foreach (var p in m.parts) if (p.bone.EndsWith("Arm") && !p.bone.EndsWith("ForeArm") || p.bone.EndsWith("ForeArm") || p.bone.EndsWith("Hand"))
            { armDom[p.label] = domF.Count; domF.Add(PartF(p)); domName.Add(p.label); }
        var gidx = new List<KeyValuePair<CMesh, int>>(); var dom = new List<int>(); var fp = new List<Vector3>(); var fn = new List<Vector3>(); var nearP = new List<int>();   // nearP: each cloth vertex's nearest part at bind (-arcclip: the part it covers)
        int gbase = 0; m.base0 = new int[m.cloth.Count]; int ci = 0; var partInv = m.parts.Select(p => p.bind.inverse).ToArray();
        foreach (var kv in cl)
        {
            var C = kv.Key; var pB = kv.Value[0]; var nB = kv.Value[1]; m.base0[ci++] = gbase;
            foreach (int i in C.idx)
            {
                int best = -1; float bc = float.MaxValue;
                for (int k = 0; k < m.parts.Count; k++)
                {
                    var p = m.parts[k]; Vector3 q = partInv[k].MultiplyPoint3x4(pB[i]);
                    float clr = p.Clear(q); if (clr < bc) { bc = clr; best = k; }
                    bool sf; float d = p.Probe(q, SurfLat / rootSc, out sf) * rootSc;
                    if (d > -NearBind) { long key = (long)(gbase + i) * 64 + p.li; float o; if (!m.bindIn.TryGetValue(key, out o) || d > o) m.bindIn[key] = d; }
                }
                int dm = 0; if (best >= 0 && armDom.ContainsKey(m.parts[best].label)) dm = armDom[m.parts[best].label];
                var F = domF[dm]; gidx.Add(new KeyValuePair<CMesh, int>(C, i)); dom.Add(dm); fp.Add(F.MultiplyPoint3x4(pB[i])); fn.Add(F.MultiplyVector(nB[i])); nearP.Add(best);
            }
            gbase += C.v.Length;
        }
        // cloth against cloth: global indices, the bind positions / normals, each vertex's bind relation to the nearest other unit
        m.gTot = gbase; m.gUnit = Enumerable.Repeat(-1, gbase).ToArray(); m.gMesh = new int[gbase]; m.gIdx = new int[gbase]; m.gNst = new int[gbase]; m.bU = new int[gbase]; m.bSd = new float[gbase];
        m.gPos = new Vector3[gbase]; m.gNrm = new Vector3[gbase];
        for (int mi = 0; mi < cl.Count; mi++)
        {
            var C = cl[mi].Key;
            for (int k = 0; k < C.idx.Length; k++) { int g = m.base0[mi] + C.idx[k]; m.gUnit[g] = C.unit[k]; m.gMesh[g] = mi; m.gIdx[g] = C.idx[k]; m.gPos[g] = cl[mi].Value[0][C.idx[k]]; m.gNrm[g] = cl[mi].Value[1][C.idx[k]]; m.gIds.Add(g); }
        }
        m.gBind = (Vector3[])m.gPos.Clone(); m.gBindN = (Vector3[])m.gNrm.Clone(); m.bindSc = rootSc;
        m.cg = new CGrid { cell = SurfCell / rootSc, pos = m.gPos, unit = m.gUnit };
        { var nb = m.gNrm; m.cg.nrm = g => nb[g]; }
        m.cg.Build(m.gIds); int nRel = 0;
        foreach (int g in m.gIds) { int o; m.bSd[g] = m.cg.Side(m.gPos[g], m.gUnit[g], SurfLat / rootSc, out o) * rootSc; m.bU[g] = o; if (o >= 0 && m.bSd[g] < 1e8f) nRel++; else m.bSd[g] = 1e9f; }
        { var mm = m; m.cg.nrm = g => ClothNormal(mm, g); m.cg.cell = SurfCell; }   // from now on: this frame's world positions and normals
        int vis = 0, tot = gidx.Count; var visBy = new int[domF.Count]; var totBy = new int[domF.Count];
        for (int d = 0; d < domF.Count; d++)
        {
            var ids = Enumerable.Range(0, gidx.Count).Where(k => dom[k] == d).ToList(); if (ids.Count == 0) continue;
            float y0 = ids.Min(k => fp[k].y) - 0.01f / rootSc, y1 = ids.Max(k => fp[k].y) + 0.01f / rootSc; int VH = Mathf.Max(1, Mathf.CeilToInt((y1 - y0) / (VisBinH / rootSc)));
            var mx = new float[VbA * VH]; for (int k = 0; k < mx.Length; k++) mx[k] = -1f;
            System.Func<Vector3, int> bin = q => { int hi = Mathf.Clamp(Mathf.FloorToInt((q.y - y0) / (y1 - y0) * VH), 0, VH - 1); float an = Mathf.Atan2(q.z, q.x) / (2f * Mathf.PI) + 0.5f; return hi * VbA + Mathf.Clamp(Mathf.FloorToInt(an * VbA), 0, VbA - 1); };
            foreach (int k in ids) { float r = new Vector2(fp[k].x, fp[k].z).magnitude; int b = bin(fp[k]); if (r > mx[b]) mx[b] = r; }
            // -arcclip: the outermost surface is that of every mesh, not only the cloth: a cloth vertex more than 2 cm under a rigid
            // outfit piece or the skin (a sleeve end under a fur cuff) is hidden. Body vertices of the same frame's parts: an arm
            // frame takes its own part, the hips frame every part but the arms (out sideways at bind).
            if (ClipVis)
            {
                var F = domF[d]; string dn = domName[d];
                for (int k = 0; k < bodyM.Count; k++)
                {
                    string lb = bodyL[k]; bool arm = lb.StartsWith("upperarm") || lb.StartsWith("forearm") || lb.StartsWith("hand");
                    if (d == 0 ? arm : lb != dn) continue;
                    Vector3 qb = F.MultiplyPoint3x4(bodyM[k]); if (qb.y < y0 || qb.y > y1) continue;
                    float r = new Vector2(qb.x, qb.z).magnitude; int b = bin(qb); if (r > mx[b]) mx[b] = r;
                }
            }
            foreach (int k in ids)
            {
                totBy[d]++;
                Vector2 hv = new Vector2(fp[k].x, fp[k].z); float r = hv.magnitude; if (r < 1e-5f) continue;
                int b = bin(fp[k]), hi = b / VbA, ai = b % VbA; float top = -1f;
                for (int dd = -1; dd <= 1; dd++) top = Mathf.Max(top, mx[hi * VbA + (ai + dd + VbA) % VbA]);
                bool outward = Vector2.Dot(new Vector2(fn[k].x, fn[k].z), hv / r) > 0.1f;
                if (outward && r >= top - VisMargin / rootSc) { gidx[k].Key.vis[gidx[k].Value] = true; vis++; visBy[d]++; }
            }
        }
        // -arcclip, the part a cloth vertex covers: each visible cloth vertex's nearest part at bind (a skirt panel its thigh, a sleeve
        // its upper arm) is probed every frame along the vertex's outward normal (OutT, 0.5-4 cm). That part in front of the cloth
        // means the limb came through to the cloth's outside: a panel that went behind the raised thigh is no longer inside the
        // thigh, so the core test alone misses it. A vertex whose probe finds the part already at bind is left out.
        m.cov = Enumerable.Repeat(-1, gbase).ToArray(); int nCov = 0, nCovBind = 0;
        if (ClipOn)
        {
            var cIdx = new Dictionary<CMesh, int>(); for (int x = 0; x < m.cloth.Count; x++) cIdx[m.cloth[x]] = x;
            for (int k = 0; k < gidx.Count; k++)
            {
                var C = gidx[k].Key; int i = gidx[k].Value; if (!C.vis[i] || nearP[k] < 0) continue;
                int g = m.base0[cIdx[C]] + i, li = m.parts[nearP[k]].li; float bd = -1e9f;
                foreach (int pi in m.groups[li]) foreach (float t in OutT) bd = Mathf.Max(bd, m.parts[pi].Depth(partInv[pi].MultiplyPoint3x4(m.gBind[g] + m.gBindN[g] * (t / rootSc))) * rootSc);
                if (bd > LogMin) { nCovBind++; continue; }
                m.cov[g] = li; nCov++;
            }
        }
        m.covLog = nCov + " visible cloth vertices probed for their own part in front (" + nCovBind + " left out: part in front at bind)";
        int U = m.units.Length, L = m.labels.Length;
        m.fN = new int[U, L]; m.wN = new int[U, L]; m.fS = new int[U, L]; m.wS = new int[U, L]; m.fC = new int[U, U]; m.wC = new int[U, U]; m.wCD = new float[U, U]; m.wCT = new float[U, U]; m.wD = new float[U, L]; m.wT = new float[U, L];
        Debug.Log(string.Format(IC, "[ARCBODY] member {0} {1}: {2} cloth vertices of {3} units in {4} meshes, {5} visible ({6}); {7} bind-near (vertex, part) pairs, {9} cloth vertices with a bind relation to another unit's sheet; units: {8}",
            m.slot, m.outfit, tot, U, m.cloth.Count, vis, string.Join(" ", Enumerable.Range(0, domF.Count).Where(d => totBy[d] > 0).Select(d => domName[d] + " " + visBy[d] + "/" + totBy[d]).ToArray()),
            m.bindIn.Count, string.Join(" ", m.units), nRel));
        // self check at bind: the share of each part's own body vertices more than LogMin inside its own core
        var sc = new System.Text.StringBuilder();
        {
            var inside = new int[L]; var all = new int[L]; var cross = new int[L];
            foreach (var B in m.body)
            {
                if (B.sifas) continue;
                var Mb = B.bones.Select((b, i) => b != null ? MB(b) * B.bp[i] : Matrix4x4.identity).ToArray();
                for (int k = 0; k < B.idx.Length; k++)
                {
                    int i = B.idx[k]; var w = B.bw[i]; Vector3 p = Vector3.zero;
                    if (w.weight0 > 0f) p += Mb[w.boneIndex0].MultiplyPoint3x4(B.v[i]) * w.weight0; if (w.weight1 > 0f) p += Mb[w.boneIndex1].MultiplyPoint3x4(B.v[i]) * w.weight1;
                    if (w.weight2 > 0f) p += Mb[w.boneIndex2].MultiplyPoint3x4(B.v[i]) * w.weight2; if (w.weight3 > 0f) p += Mb[w.boneIndex3].MultiplyPoint3x4(B.v[i]) * w.weight3;
                    string lab = B.partLabel[k];
                    for (int q = 0; q < m.parts.Count; q++)
                    {
                        float dd = m.parts[q].Depth(partInv[q].MultiplyPoint3x4(p)) * rootSc; if (dd <= LogMin) continue;
                        if (m.parts[q].label == lab) inside[m.parts[q].li]++; else cross[m.parts[q].li]++;
                    }
                    if (lab != null) all[System.Array.IndexOf(m.labels, lab)]++;
                }
            }
            for (int l = 0; l < L; l++) if (all[l] > 0) sc.Append(string.Format(IC, " {0}:{1:F1}%/{2}", m.labels[l], 100f * inside[l] / all[l], cross[l]));
            Debug.Log("[ARCBODY] member " + m.slot + " self check at bind (own body vertices > 0.5 cm inside their own core, % / other parts' body vertices inside this core):" + sc);
        }
        m.nextLog = 0f;
        m.id = ArcHd.BcMemberOf(root); m.topK = new float[U * L * ClipK]; m.topC = new float[U * U * ClipK];
        { Transform hd; byName.TryGetValue("Bip001_Head", out hd); m.uHead = m.units.Select(un => hd != null && unitOf.Any(kv => kv.Value == un && kv.Key.IsChildOf(hd))).ToArray(); }
        if (ClipOn) Debug.Log(string.Format(IC, "[ARCCLIP] member {0} c{1} {2}: {3} cloth vertices ({4} visible) of {5} units against {6} body parts; {8}; head-borne units {7}",
            m.slot, m.id, m.outfit, tot, vis, U, m.parts.Count, string.Join(" ", m.units.Where((un, i) => m.uHead[i]).ToArray()), m.covLog));
        return m;
    }

    // the SIFAS swing bones (SwingBone components, stepped by SwingSim) and everything under them
    static IEnumerable<Transform> SwingBones(Transform mem)
    {
        var s = new HashSet<Transform>();
        foreach (var b in mem.GetComponentsInChildren<LLAS.Components.Members.SwingBone>(true)) foreach (var t in b.GetComponentsInChildren<Transform>(true)) s.Add(t);
        return s;
    }
    static string Chain(Transform t, Transform root) { var l = new List<string>(); for (int i = 0; t != null && t != root && i < 4; i++, t = t.parent) l.Add(t.name); return string.Join("<", l.ToArray()); }
    static Vector3 Avg(List<Vector3> l) { var s = Vector3.zero; foreach (var p in l) s += p; return s / Mathf.Max(1, l.Count); }
    static float Sq(float x) { return x * x; }

    // ---- per frame ----
    static void Acc(ref Matrix4x4 m, Vector3 v, float w, ref float x, ref float y, ref float z)
    {
        x += w * (m.m00 * v.x + m.m01 * v.y + m.m02 * v.z + m.m03);
        y += w * (m.m10 * v.x + m.m11 * v.y + m.m12 * v.z + m.m13);
        z += w * (m.m20 * v.x + m.m21 * v.y + m.m22 * v.z + m.m23);
    }
    static Vector3 SkinM(Matrix4x4[] M, BoneWeight w, Vector3 v)
    {
        float x = 0f, y = 0f, z = 0f;
        Acc(ref M[w.boneIndex0], v, w.weight0, ref x, ref y, ref z);
        if (w.weight1 > 0f) Acc(ref M[w.boneIndex1], v, w.weight1, ref x, ref y, ref z);
        if (w.weight2 > 0f) Acc(ref M[w.boneIndex2], v, w.weight2, ref x, ref y, ref z);
        if (w.weight3 > 0f) Acc(ref M[w.boneIndex3], v, w.weight3, ref x, ref y, ref z);
        return new Vector3(x, y, z);
    }

    // this frame's normal of a cloth vertex (the skinning matrices of its mesh are this frame's: Measure sets them first)
    static Vector3 ClothNormal(Member m, int g)
    {
        if (m.gNst[g] == m.frameNo) return m.gNrm[g];
        var C = m.cloth[m.gMesh[g]]; int i = m.gIdx[g]; var w = C.bw[i]; var n0 = C.n[i];
        Vector3 n = C.M[w.boneIndex0].MultiplyVector(n0) * w.weight0;
        if (w.weight1 > 0f) n += C.M[w.boneIndex1].MultiplyVector(n0) * w.weight1;
        if (w.weight2 > 0f) n += C.M[w.boneIndex2].MultiplyVector(n0) * w.weight2;
        if (w.weight3 > 0f) n += C.M[w.boneIndex3].MultiplyVector(n0) * w.weight3;
        m.gNrm[g] = n.normalized; m.gNst[g] = m.frameNo; return m.gNrm[g];
    }

    void Measure(Member m, bool dump)
    {
        int U = m.units.Length, L = m.labels.Length;
        var sw = ClipOn ? System.Diagnostics.Stopwatch.StartNew() : null;
        if (ClipOn) { System.Array.Clear(m.topK, 0, m.topK.Length); System.Array.Clear(m.topC, 0, m.topC.Length); }
        foreach (var p in m.parts)
        {
            p.w2l = p.t.worldToLocalMatrix; var ls = p.t.lossyScale; p.sc = (Mathf.Abs(ls.x) + Mathf.Abs(ls.y) + Mathf.Abs(ls.z)) / 3f;
            p.cW = p.t.TransformPoint(p.cLocal); p.bRW = p.bR * p.sc;
        }
        // label spheres (a hand: palm + 15 phalanges)
        var gc = new Vector3[L]; var gr = new float[L];
        for (int l = 0; l < L; l++)
        {
            var g = m.groups[l]; if (g.Length == 0) { gr[l] = -1f; continue; }
            Vector3 c = Vector3.zero; foreach (int i in g) c += m.parts[i].cW; c /= g.Length; float r = 0f;
            foreach (int i in g) r = Mathf.Max(r, Vector3.Distance(c, m.parts[i].cW) + m.parts[i].bRW); gc[l] = c; gr[l] = r;
        }
        System.Array.Clear(m.fN, 0, m.fN.Length); System.Array.Clear(m.fS, 0, m.fS.Length);
        int vin = 0, inAll = 0; float dep = 0f; float now = (float)m.dir.time;
        var dl = new float[L]; var sl = new bool[L];
        m.hits.Clear();
        System.Text.StringBuilder sb = dump ? new System.Text.StringBuilder() : null;
        for (int ci = 0; ci < m.cloth.Count; ci++)
        {
            var C = m.cloth[ci];
            for (int b = 0; b < C.bones.Length; b++) C.M[b] = C.bones[b] != null ? C.bones[b].localToWorldMatrix * C.bp[b] : Matrix4x4.identity;
            for (int k = 0; k < C.idx.Length; k++) { int i = C.idx[k]; m.gPos[m.base0[ci] + i] = SkinM(C.M, C.bw[i], C.v[i]); }
        }
        m.frameNo++; m.cg.Build(m.gIds); System.Array.Clear(m.fC, 0, m.fC.Length);
        for (int ci = 0; ci < m.cloth.Count; ci++)
        {
            var C = m.cloth[ci];
            for (int k = 0; k < C.idx.Length; k++)
            {
                int i = C.idx[k], g = m.base0[ci] + i; Vector3 p = m.gPos[g];
                if (C.vis[i])   // cloth against cloth (-arcclip: the layer rows): behind another unit's sheet by more than LogMin (more than at bind, against the same unit)
                {
                    int o; float s = m.cg.Side(p, C.unit[k], SurfLat, out o);
                    if (o >= 0 && s < 1e8f && s < -LogMin && BindSide(m, g, o) >= -LogMin)   // behind o now, and not behind o at bind (an under-layer by design)
                    {
                        int u0 = C.unit[k]; m.fC[u0, o]++; if (-s > m.wCD[u0, o]) m.wCD[u0, o] = -s;
                        if (ClipOn) { int oc = (u0 * U + o) * ClipK; float dc = -s; for (int q = 0; q < ClipK; q++) if (dc > m.topC[oc + q]) { float x = m.topC[oc + q]; m.topC[oc + q] = dc; dc = x; } }
                        m.hits.Add(new Member.Hit { u = u0, l = o, cloth = true, p = p });
                    }
                }
                uint mask = 0, jm = 0; float raw = -1f; int rawL = -1;   // raw: the deepest core depth before the thresholds (dump only)
                foreach (var J in m.joints) { float r = J.R * J.q.sc; if ((p - J.q.t.position).sqrMagnitude < r * r) jm |= J.skip; }
                for (int l = 0; l < L; l++)
                {
                    if ((jm & (1u << l)) != 0 || gr[l] < 0f || (p - gc[l]).sqrMagnitude > gr[l] * gr[l]) continue;
                    foreach (int pi in m.groups[l])
                    {
                        var P = m.parts[pi]; if ((p - P.cW).sqrMagnitude > P.bRW * P.bRW) continue;
                        bool sf; float d = P.Probe(P.w2l.MultiplyPoint3x4(p), SurfLat / P.sc, out sf) * P.sc; if (d > raw) { raw = d; rawL = l; } if (d <= LogMin) continue;
                        float bd; if (m.bindIn.TryGetValue((long)(m.base0[ci] + i) * 64 + l, out bd) && d <= bd + LogMin) continue;   // inside at bind already: only deeper counts
                        if ((mask & (1u << l)) == 0) { mask |= 1u << l; dl[l] = d; sl[l] = sf; } else if (d > dl[l]) { dl[l] = d; sl[l] = sf; }
                    }
                }
                int cv = m.cov[g];   // -arcclip: the part this cloth covers, in front of it (along its outward normal)
                if (cv >= 0 && (jm & (1u << cv)) == 0 && gr[cv] >= 0f && (p - gc[cv]).sqrMagnitude < Sq(gr[cv] + 0.04f))
                {
                    Vector3 nn = ClothNormal(m, g); float od = -1e9f;
                    foreach (int pi in m.groups[cv])
                    {
                        var P = m.parts[pi]; if ((p - P.cW).sqrMagnitude > Sq(P.bRW + 0.04f)) continue;
                        foreach (float t in OutT) od = Mathf.Max(od, P.Depth(P.w2l.MultiplyPoint3x4(p + nn * t)) * P.sc);
                    }
                    if (od > LogMin) { if ((mask & (1u << cv)) == 0) { mask |= 1u << cv; dl[cv] = od; sl[cv] = false; } else if (od > dl[cv]) dl[cv] = od; }
                }
                if (dump) sb.AppendLine(string.Format(IC, "C {0:F4} {1:F4} {2:F4} {3} {4} {5} {6}:{7:F3}", p.x, p.y, p.z, m.units[C.unit[k]], C.vis[i] ? 1 : 0, mask == 0 ? "-" : string.Join(",", Enumerable.Range(0, L).Where(l => (mask & (1u << l)) != 0).Select(l => m.labels[l] + ":" + dl[l].ToString("F3", IC)).ToArray()), rawL >= 0 ? m.labels[rawL] : "-", raw));
                if (mask == 0) continue;
                inAll++;
                if (!C.vis[i]) continue;
                vin++; int u = C.unit[k];
                for (int l = 0; l < L; l++)
                {
                    if ((mask & (1u << l)) == 0) continue;
                    m.fN[u, l]++; if (sl[l]) m.fS[u, l]++; if (dl[l] > dep) dep = dl[l];
                    if (dl[l] > m.wD[u, l]) m.wD[u, l] = dl[l];
                    m.hits.Add(new Member.Hit { u = u, l = l, cloth = false, p = p });
                    if (ClipOn)   // this pair's ClipK deepest, descending
                    {
                        int o = (u * L + l) * ClipK; float d = dl[l];
                        for (int q = 0; q < ClipK; q++) if (d > m.topK[o + q]) { float x = m.topK[o + q]; m.topK[o + q] = d; d = x; }
                    }
                }
            }
        }
        if (ClipOn) ClipFrame(m, U, L, vin, now, sw);
        for (int u = 0; u < U; u++) for (int l = 0; l < L; l++) if (m.fN[u, l] > m.wN[u, l]) { m.wN[u, l] = m.fN[u, l]; m.wS[u, l] = m.fS[u, l]; m.wT[u, l] = now; }
        for (int u = 0; u < U; u++) for (int o = 0; o < U; o++) if (m.fC[u, o] > m.wC[u, o]) { m.wC[u, o] = m.fC[u, o]; m.wCT[u, o] = now; }
        if (vin > m.wVin) m.wVin = vin; if (inAll > m.wIn) m.wIn = inAll; if (dep > m.wDep) m.wDep = dep;
        if (dump) Dump(m, sb);
        if (!FullOn || now < m.nextLog) return;   // -arcclip alone: no window lines
        m.nextLog = now + 0.5f;
        var pairs = new List<KeyValuePair<int, string>>();
        for (int u = 0; u < U; u++) for (int l = 0; l < L; l++)
                if (m.wN[u, l] > 0) pairs.Add(new KeyValuePair<int, string>(m.wN[u, l], string.Format(IC, "{0}>{1}={2}/{5}/{3:F1}@{4:F3}", m.units[u], m.labels[l], m.wN[u, l], m.wD[u, l] * 100f, m.wT[u, l], m.wS[u, l])));
        for (int u = 0; u < U; u++) for (int o = 0; o < U; o++)   // cloth against cloth: unit>cloth:<other unit>=<count>/0/<deepest cm>@<frame>
                if (m.wC[u, o] > 0) pairs.Add(new KeyValuePair<int, string>(m.wC[u, o], string.Format(IC, "{0}>cloth:{1}={2}/0/{3:F1}@{4:F3}", m.units[u], m.units[o], m.wC[u, o], m.wCD[u, o] * 100f, m.wCT[u, o])));
        System.Array.Clear(m.wC, 0, m.wC.Length); System.Array.Clear(m.wCD, 0, m.wCD.Length); System.Array.Clear(m.wCT, 0, m.wCT.Length);
        Debug.Log(string.Format(IC, "[ARCBODY] member {0} {1} t={2:F2} vin={3} in={4} depth={5:F3} {6}", m.slot, m.outfit, now, m.wVin, m.wIn, m.wDep,
            string.Join(" ", pairs.OrderByDescending(x => x.Key).Select(x => x.Value).ToArray())));
        System.Array.Clear(m.wN, 0, m.wN.Length); System.Array.Clear(m.wS, 0, m.wS.Length); System.Array.Clear(m.wD, 0, m.wD.Length); System.Array.Clear(m.wT, 0, m.wT.Length);
        m.wVin = 0; m.wIn = 0; m.wDep = 0f;
    }

    // -arcclip: this frame's numbers into the member's totals: the outfit units against the body (d3 / d1), the head-borne units
    // (hair, head ribbons, earrings: units under Bip001_Head; h3 / h1) against the body, and cloth behind another unit's sheet
    // (layer: l3, the 3rd deepest vertex of one unit behind one other unit; the sheet test reaches 1.5 cm, so l3 <= 1.5 cm);
    // the frame line when d1, h1 or l1 is over 1 cm, the totals line every 5 s
    void ClipFrame(Member m, int U, int L, int vin, float now, System.Diagnostics.Stopwatch sw)
    {
        float d3 = 0f, d1 = 0f, h3 = 0f, h1 = 0f, l3 = 0f, l1 = 0f; int at = -1, at1 = -1, ht = -1, ht1 = -1, lt = -1, lt1 = -1;
        for (int x = 0; x < U * L; x++)
        {
            float vk = m.topK[x * ClipK + ClipK - 1], v1 = m.topK[x * ClipK];
            if (m.uHead[x / L]) { if (vk > h3) { h3 = vk; ht = x; } if (v1 > h1) { h1 = v1; ht1 = x; } }
            else { if (vk > d3) { d3 = vk; at = x; } if (v1 > d1) { d1 = v1; at1 = x; } }
        }
        for (int x = 0; x < U * U; x++) { float vk = m.topC[x * ClipK + ClipK - 1], v1 = m.topC[x * ClipK]; if (vk > l3) { l3 = vk; lt = x; } if (v1 > l1) { l1 = v1; lt1 = x; } }
        if (at < 0) at = at1; if (ht < 0) ht = ht1; if (lt < 0) lt = lt1;
        m.cN++;
        if (d3 > 0.01f) m.c3a++; if (d3 > 0.03f) m.c3b++; if (d1 > 0.01f) m.c1a++; if (d1 > 0.03f) m.c1b++;
        if (h3 > 0.01f) m.h3a++; if (h3 > 0.03f) m.h3b++; if (l3 > 0.01f) m.l3a++;
        if (d3 > m.m3) { m.m3 = d3; m.m3t = now; } if (d1 > m.m1) { m.m1 = d1; m.m1t = now; } if (h3 > m.mh3) { m.mh3 = h3; m.mh3t = now; } if (l3 > m.ml3) { m.ml3 = l3; m.ml3t = now; }
        if (d1 > ClipLog || h1 > ClipLog || l1 > ClipLog)
            Debug.Log(string.Format(IC, "[ARCCLIP] f c{0} t={1:F3} d3={2:F2} d1={3:F2} h3={4:F2} h1={5:F2} l3={6:F2} l1={7:F2} n={8} at={9} hat={10} lat={11}", m.id, now, d3 * 100f, d1 * 100f, h3 * 100f, h1 * 100f, l3 * 100f, l1 * 100f, vin,
                at >= 0 ? m.units[at / L] + ">" + m.labels[at % L] : "-", ht >= 0 ? m.units[ht / L] + ">" + m.labels[ht % L] : "-", lt >= 0 ? m.units[lt / U] + ">cloth-" + m.units[lt % U] : "-"));
        sw.Stop(); m.cMs += sw.Elapsed.TotalMilliseconds;
        if (now >= m.nextSum) { m.nextSum = now + ClipSum; ClipSumLine(m); }
    }
    static void ClipSumLine(Member m)
    {
        Debug.Log(string.Format(IC, "[ARCCLIP] member {0} c{1} {2} frames={3} d3>1={4} d3>3={5} d1>1={6} d1>3={7} h3>1={8} h3>3={9} l3>1={10} max3={11:F2}@{12:F3} max1={13:F2}@{14:F3} hmax3={15:F2}@{16:F3} lmax3={17:F2}@{18:F3} ms={19:F3}",
            m.slot, m.id, m.outfit, m.cN, m.c3a, m.c3b, m.c1a, m.c1b, m.h3a, m.h3b, m.l3a, m.m3 * 100f, m.m3t, m.m1 * 100f, m.m1t, m.mh3 * 100f, m.mh3t, m.ml3 * 100f, m.ml3t, m.cN > 0 ? m.cMs / m.cN : 0.0));
    }
    bool clipDone;
    void OnApplicationQuit() { ClipFinal(); }
    void OnDestroy() { ClipFinal(); }
    void ClipFinal()
    {
        if (!ClipOn || clipDone) return; clipDone = true;
        foreach (var m in members.Values) if (m != null && m.cN > 0) ClipSumLine(m);
        Debug.Log("[ARCCLIP] end");
    }

    // -arcbodydump: B = body vertex (posed, label), K = core surface sample (per filled bin centre, at the core radius)
    void Dump(Member m, System.Text.StringBuilder sb)
    {
        foreach (var B in m.body)
        {
            var M = B.bones.Select((b, i) => b != null ? b.localToWorldMatrix * B.bp[i] : Matrix4x4.identity).ToArray();
            for (int k = 0; k < B.idx.Length; k++) { Vector3 p = SkinM(M, B.bw[B.idx[k]], B.v[B.idx[k]]); sb.AppendLine(string.Format(IC, "B {0:F4} {1:F4} {2:F4} {3}", p.x, p.y, p.z, B.partLabel[k])); }
        }
        foreach (var p in m.parts)
            for (int h = 0; h < p.H; h++) for (int a = 0; a < p.A; a++)
                {
                    float c = p.core[h * p.A + a]; if (c < 0f) continue;
                    float hh = p.h0 + (h + 0.5f) / p.H * (p.h1 - p.h0), an = ((a + 0.5f) / p.A - 0.5f) * 2f * Mathf.PI;
                    Vector3 q = p.ax * hh + (p.rx * Mathf.Cos(an) + p.rz * Mathf.Sin(an)) * c, w = p.t.TransformPoint(q);
                    sb.AppendLine(string.Format(IC, "K {0:F4} {1:F4} {2:F4} {3}", w.x, w.y, w.z, p.label));
                }
        if (m.hipL != null && m.hipR != null) { Vector3 f = Vector3.Cross(Vector3.up, m.hipL.position - m.hipR.position); sb.AppendLine(string.Format(IC, "F {0:F4} {1:F4} {2:F4}", f.x, f.y, f.z)); }
        var dir = Path.GetFullPath(ArcDance.Arg("-shotdir") ?? "shots"); Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "bodydump_" + m.slot + ".txt"), sb.ToString());
        Debug.Log("[ARCBODY] dump member " + m.slot + " at " + m.dir.time.ToString("F3", IC));
    }

    // ---- -arcbodyshots ----
    System.Collections.IEnumerator Shoot()
    {
        yield return new WaitForEndOfFrame();
        float at = shots.Keys.First(); var items = shots[at]; shots.Remove(at);
        const int W = 512;
        var main = Camera.main; var dir = Path.GetFullPath(ArcDance.Arg("-shotdir") ?? "shots"); Directory.CreateDirectory(dir);
        var rt = RenderTexture.GetTemporary(W, W, 24, RenderTextureFormat.ARGB32);
        var go = new GameObject("BodyShotCam"); var cam = go.AddComponent<Camera>(); cam.enabled = false;
        if (main != null) cam.CopyFrom(main);
        cam.targetTexture = rt; cam.fieldOfView = 30f; cam.nearClipPlane = 0.02f; cam.farClipPlane = 50f;
        cam.cullingMask |= 1 << PortCulling.InvisibleLayer;
        foreach (var it in items)
        {
            int slot; if (!int.TryParse(it[0], out slot)) continue;
            var m = members.Values.FirstOrDefault(x => x != null && x.slot == slot); if (m == null) continue;
            bool cl = it[2].StartsWith("cloth:");
            int l = cl ? System.Array.IndexOf(m.units, it[2].Substring(6)) : System.Array.IndexOf(m.labels, it[2]); int u = it[3] == "*" ? -1 : System.Array.IndexOf(m.units, it[3]);
            var hp = m.hits.Where(h => (u < 0 || h.u == u) && (l < 0 || (h.cloth == cl && h.l == l))).Select(h => h.p).ToList();
            Vector3 c;
            if (hp.Count > 0) c = Avg(hp);
            else { var pp = !cl && l >= 0 ? m.groups[l].Select(i => m.parts[i].cW).ToList() : new List<Vector3>(); c = pp.Count > 0 ? Avg(pp) : m.hipL != null && m.hipR != null ? (m.hipL.position + m.hipR.position) * 0.5f : m.a.transform.position; }   // no hit, no part: her hips (the ArcSwing host sits on the floor)
            var mine = new HashSet<Renderer>(m.a.BcRoot.GetComponentsInChildren<Renderer>(true));
            var memGo = GameObject.Find("EntryPoint/Live/Members/Member" + slot); if (memGo != null) foreach (var r in memGo.GetComponentsInChildren<Renderer>(true)) mine.Add(r);   // the SIFAS head (ArcHd hides the rest of the SIFAS member itself)
            var hidden = new List<Renderer>();
            foreach (var r in FindObjectsOfType<Renderer>()) if (r.enabled && !mine.Contains(r) && (r is SkinnedMeshRenderer || (r.bounds.center - c).magnitude < 2.5f)) { r.enabled = false; hidden.Add(r); }
            Vector3 front = m.hipL != null && m.hipR != null ? Vector3.Cross(Vector3.up, m.hipL.position - m.hipR.position) : Vector3.back; front.y = 0f;
            if (front.sqrMagnitude < 1e-6f) front = Vector3.back; front.Normalize();
            var views = new[] { new KeyValuePair<string, Vector3>("front", front), new KeyValuePair<string, Vector3>("left", Vector3.Cross(Vector3.up, front)),
                                new KeyValuePair<string, Vector3>("back", -front), new KeyValuePair<string, Vector3>("right", -Vector3.Cross(Vector3.up, front)) };
            foreach (var v in views)
            {
                go.transform.position = c + v.Value * 0.7f; go.transform.LookAt(c);
                cam.Render();
                var prev = RenderTexture.active; RenderTexture.active = rt;
                var tex = new Texture2D(W, W, TextureFormat.RGB24, false); tex.ReadPixels(new Rect(0, 0, W, W), 0, 0); tex.Apply();
                RenderTexture.active = prev;
                string bn = string.Format(IC, "bs_{0}_{1:F3}_{2}_{3}", slot, at, it[2].Replace(":", "-"), v.Key);
                File.WriteAllBytes(Path.Combine(dir, bn + ".png"), tex.EncodeToPNG());
                foreach (var h in hp)
                {
                    Vector3 s = cam.WorldToScreenPoint(h); if (s.z <= 0f) continue;
                    int sx = Mathf.RoundToInt(s.x), sy = Mathf.RoundToInt(s.y);
                    for (int dx = -2; dx <= 2; dx++) for (int dy = -2; dy <= 2; dy++) if (Mathf.Abs(dx) == 2 || Mathf.Abs(dy) == 2) { int x = sx + dx, y = sy + dy; if (x >= 0 && y >= 0 && x < W && y < W) tex.SetPixel(x, y, Color.red); }
                }
                tex.Apply(); File.WriteAllBytes(Path.Combine(dir, bn + "_m.png"), tex.EncodeToPNG());
                Destroy(tex);
            }
            foreach (var r in hidden) if (r != null) r.enabled = true;
            Debug.Log(string.Format(IC, "[ARCBODYSHOT] member {0} {1} {2} {3} at {4:F3}: {5} hits", slot, at, it[2], it[3], m.dir.time, hp.Count));
        }
        cam.targetTexture = null; Destroy(go); RenderTexture.ReleaseTemporary(rt);
        shooting = false;
        if (shots.Count == 0) Application.Quit();
    }
}
