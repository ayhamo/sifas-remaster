using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Playables;

// CUSTOM (arcade dance only, SwingSim.ArcExtra; notes/arcade_coverage/mari_skirt/NOTES.md): SIFAS dress cloth kept out of the
// thighs where the skirt bones cannot do it. A SIFAS skirt is single bones in a ring, and SkirtClear turns each one about its
// root, inside the game's rotation limits, until its panel leaves the thigh capsule. In an arcade kneel the thigh comes up
// nearly level and its knee goes through the panel just under the waist (91380 Mari 201083003, 18 s with SkirtClear on: 129
// SkirtA1 and 59 LeftSkirtB1 vertices up to 7.5 cm inside her left thigh): there a turn that clears the panel is far past the
// bone's limits, and the Hips / Spine skinned waist cloth cannot turn at all.
// So after every script has posed the members (order 3040), each member in a SIFAS outfit has her pelvis cloth tested against
// her thighs. Pelvis cloth: Body vertices with >= 0.8 of their weight on Hips, on bones under Hips that are not under a leg, or
// on Spine (the waist under the obi) up to the height of Spine1; the pieces of the mesh that are one with the thigh skin
// (connected by triangles: her hip and belly skin) are not cloth and stay where they are.
// - The thigh is her own skin, posed this frame: the Body vertices with >= 0.3 of their weight on <Side>UpLeg and the rest on
//   the leg chain or Hips (the thigh, the knee blend). Along the hip -> knee axis, per 2 cm from 15 % of the thigh length to
//   its farthest vertex (the knee cap), the largest distance of those vertices from the axis (gaps filled, each bin the
//   largest of itself and its neighbours): an enclosing round shape, open at the hip.
// - A cloth vertex inside, or within Margin + Band outside, moves along its own outward direction (horizontal, away from the
//   body's up axis through Hips, in the Hips frame: how a dress lies over a leg that comes up through it) out of that shape:
//   its distance x along that direction from the surface (negative inside) becomes Margin + Band * exp((x - Margin - Band) /
//   Fall). This is monotonic in x, so cloth layers keep their order (the outer panel stays over the underskirt).
// - The move is capped at the height of cloth hanging under the vertex (a short skirt pushed 35-50 cm out stood as a flat
//   disc, 91380 Hanamaru / Yoshiko) and at the height of its piece of cloth. What the cap leaves inside is lifted straight up
//   until it clears (the panel rides up on the thigh; without it 32 Mari vertices stayed inside and her knee showed through),
//   at most the height of cloth above it up to where its piece is held (the waist line, the obi: the cloth swings about it;
//   lifted past it, a panel stood up over the waist and showed its dark lining as a board: 91370 Dia 6.5 s). A lift that
//   turns a triangle over is halved at that triangle's corners, up to 6 times.
// - The move drapes over the mesh (vertices at one position are one node; each node takes a neighbour's move x the edge
//   factor along its own direction): down it hangs from the contact (x 0.95 per edge), sideways x 0.6, up toward the waist
//   it falls off linearly to 0 at the top of the pelvis cloth, so the cloth forms a tent over the knee instead of a cut.
//   Layers lying on each other (nodes within 2 cm, offset along the outward direction) move together (x 1), so the outer
//   panel does not open a gap over the underskirt and show its dark inside (Mari 18.5 s).
// - The cloth between vertices: every moved edge is sampled at 1/4, 1/2, 3/4; a sample inside a thigh (the coarse cloth
//   over the top of a raised thigh: its vertices clear it, the triangle between them does not) raises the less-moved end,
//   then the drape runs again (up to 4 times).
// - Cloth already inside a thigh in the bind pose (a lining that hugs the leg by design) is left alone.
// - The normals and tangents of the moved triangles turn with them (triangles turned over are drawn from behind and left out),
//   so a tilted panel is lit as it lies.
// The move is written into a per-member copy of the drawn mesh (bind-space offsets through each vertex's own skinning
// matrix), so only the drawn pose changes; the bones, the simulation, SkirtClear and every other pass are untouched.
// -skirtdrape 0: off (A/B); -skirtdrapespine 0 / -skirtdrapeprox 0 / -skirtdrapenormals 0 / -skirtdrapeliftfold 0 /
// -skirtdraperise 0: one part off.
// TEST -skirtdrapelog <from>:<to> (MV seconds): per member and frame, the pelvis cloth inside each thigh before the move
// (count, deepest cm, by carrying bone; +H = also on Hips), moved vertices, the largest move, the moves cut by the cap and the
// largest lift, the triangles whose lift was cut (liftcut), inside after, the cloth triangles cutting a thigh and turned
// over, and at half seconds the thigh / knee points the camera sees past all of her triangles (back faces culled as drawn).
// TEST -skirtdrapedump <Member>@<t, 3 decimals>: that frame, every pelvis cloth vertex's posed and drawn position, its move,
// lift and caps.
[DefaultExecutionOrder(3040)]
public class SkirtDrape : MonoBehaviour
{
    static readonly System.Globalization.CultureInfo IC = System.Globalization.CultureInfo.InvariantCulture;
    const float Margin = 0.01f, Band = 0.015f, Fall = 0.08f, MaxPush = 0.6f, PelvisW = 0.8f, LegW = 0.2f, ThighW = 0.3f;
    const float T0 = 0.15f, BinLen = 0.02f, Spread = 0.6f, Down = 0.95f; const int Sweeps = 80;
    // OFF by default (user 12-04 recordings 093544 / 093715: kneeling SIFAS skirts torn into spikes in play, and the frame time
    // doubled: 10011 at 2560 x 1440, 6.95 -> 14.4 ms, -skirtdrape 0 6.97 ms; notes/arcade_coverage/perf_1204). -skirtdrape 1: on (TEST).
    static readonly bool On = ArcDance.Arg("-skirtdrape") == "1";
    static readonly bool ProxOn = ArcDance.Arg("-skirtdrapeprox") != "0", SpineOn = ArcDance.Arg("-skirtdrapespine") != "0";
    const float ProxR = 0.02f, LayerCos = 0.7f;
    static readonly bool NormOn = ArcDance.Arg("-skirtdrapenormals") != "0", LiftFoldOn = ArcDance.Arg("-skirtdrapeliftfold") != "0";
    static readonly bool RiseOn = ArcDance.Arg("-skirtdraperise") != "0";
    static float logFrom = -1f, logTo = -1f; static bool logRead;
    static readonly string DumpAt = ArcDance.Arg("-skirtdrapedump");   // TEST: <Member>@<t F3>, every candidate's rest / drawn position

    // an enclosing round shape along a hip -> knee axis (see the header)
    class Shape
    {
        public Vector3 o, a; public float len, tEnd; public float[] R;
        public void Fit(Vector3 hip, Vector3 knee, IList<Vector3> pts, int nb)
        {
            o = hip; a = knee - hip; len = a.magnitude; a /= Mathf.Max(len, 1e-6f);
            if (R == null || R.Length != nb) R = new float[nb];
            for (int b = 0; b < nb; b++) R[b] = -1f;
            tEnd = 0f;
            foreach (var p in pts)
            {
                var q = p - o; float t = Vector3.Dot(q, a) / len; if (t < T0) continue;
                int b = (int)((t - T0) * len / BinLen); if (b >= nb) continue;
                float r = (q - a * (t * len)).magnitude; if (r > R[b]) R[b] = r; if (t > tEnd) tEnd = t;
            }
            int last = -1, lastB = -1;
            for (int b = 0; b < nb; b++)
            {
                if (R[b] < 0f) continue;
                if (lastB >= 0) for (int k = lastB + 1; k < b; k++) R[k] = R[lastB] + (R[b] - R[lastB]) * (k - lastB) / (float)(b - lastB);
                lastB = b; last = b;
            }
            if (last < 0) { tEnd = 0f; return; }
            var c = (float[])R.Clone();
            for (int b = 0; b <= last; b++) R[b] = Mathf.Max(c[b], Mathf.Max(b > 0 ? c[b - 1] : -1f, b < last ? c[b + 1] : -1f));
        }
        // signed distance (approximate; exact radially and at the knee end): negative inside
        public float Sd(Vector3 p)
        {
            if (tEnd <= T0) return 1f;
            var q = p - o; float t = Vector3.Dot(q, a) / len;
            float end = (t - tEnd) * len, start = (T0 - t) * len;
            float r = (q - a * (t * len)).magnitude;
            float x = (Mathf.Clamp(t, T0, tEnd) - T0) * len / BinLen - 0.5f; int b = Mathf.Clamp((int)Mathf.Floor(x), 0, R.Length - 1); int b2 = Mathf.Min(b + 1, R.Length - 1);
            float f = Mathf.Clamp01(x - b); float rb = R[b] < 0f ? R[b2] : R[b], rb2 = R[b2] < 0f ? rb : R[b2];
            return Mathf.Max(r - (rb + (rb2 - rb) * f), Mathf.Max(end, start));
        }
    }
    class Leg { public string side; public int up = -1, knee = -1; public int[] skin, kneeSkin; public Shape now = new Shape(); public readonly List<Vector3> pts = new List<Vector3>(); }
    class Sk
    {
        public SkinnedMeshRenderer r; public Mesh copy; public Transform[] bones; public Matrix4x4[] bp, M; public BoneWeight[] bw;
        public Vector3[] v0, v; public int hips; public int[] cand; public Vector3[] dir; public bool[] skipLeg;   // skipLeg[ci * legs + li]: inside that thigh at bind
        public int[] node; public int[][] nodeNb; public float[][] nodeF; public int nNodes;   // candidates welded by bind position, node adjacency
        public float[] push, hang, cap, lift, rise; public Vector3 up; public int[] rep; public Vector3[] dw; public Leg[] legs; public int nb;
        public HashSet<int> moved = new HashSet<int>(), now = new HashSet<int>();
        public Vector3[] n0, n; public Vector4[] t0, t; public int[][] vTris; public HashSet<int> turned = new HashSet<int>(), turnNow = new HashSet<int>();
        public int[] ctri; public bool[][] nodeProx; public Shape[] bindShapes; public float sc; public int[] tris;
        public bool[] legBone, isCand; public float[] F;   // F: this frame's skinning matrices, 12 floats per bone (rows 0-2)   // -skirtdrapelog: the vertices left out of the pass that are inside a thigh
    }
    readonly List<Sk> sks = new List<Sk>();
    bool built, dead; string member; PlayableDirector dir;

    public void Init(List<LLAS.Components.Members.SwingCollider> colliders)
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
    static Vector3 SkinF(float[] F, BoneWeight w, Vector3 v)
    {
        float x = 0f, y = 0f, z = 0f;
        Acc(F, w.boneIndex0, w.weight0, v, ref x, ref y, ref z);
        if (w.weight1 > 0f) Acc(F, w.boneIndex1, w.weight1, v, ref x, ref y, ref z);
        if (w.weight2 > 0f) Acc(F, w.boneIndex2, w.weight2, v, ref x, ref y, ref z);
        if (w.weight3 > 0f) Acc(F, w.boneIndex3, w.weight3, v, ref x, ref y, ref z);
        return new Vector3(x, y, z);
    }
    // the linear part of the blended skinning matrix
    static Matrix4x4 Lin(Matrix4x4[] M, BoneWeight w)
    {
        var r = Matrix4x4.identity; Matrix4x4 a = M[w.boneIndex0], b = M[w.boneIndex1], c = M[w.boneIndex2], d = M[w.boneIndex3];
        float x = w.weight0, y = w.weight1, z = w.weight2, u = w.weight3;
        r.m00 = a.m00 * x + b.m00 * y + c.m00 * z + d.m00 * u; r.m01 = a.m01 * x + b.m01 * y + c.m01 * z + d.m01 * u; r.m02 = a.m02 * x + b.m02 * y + c.m02 * z + d.m02 * u;
        r.m10 = a.m10 * x + b.m10 * y + c.m10 * z + d.m10 * u; r.m11 = a.m11 * x + b.m11 * y + c.m11 * z + d.m11 * u; r.m12 = a.m12 * x + b.m12 * y + c.m12 * z + d.m12 * u;
        r.m20 = a.m20 * x + b.m20 * y + c.m20 * z + d.m20 * u; r.m21 = a.m21 * x + b.m21 * y + c.m21 * z + d.m21 * u; r.m22 = a.m22 * x + b.m22 * y + c.m22 * z + d.m22 * u;
        return r;
    }

    // the thigh's points: its skin, and the Leg-skinned vertices of the knee cap (within KneeR of the knee joint and past
    // KneeT of the hip -> knee axis: the front of the bent knee, not the shin below it)
    const float KneeR = 0.09f, KneeT = 0.95f;
    static List<Vector3> KneePts(Leg L, System.Func<int, Vector3> pos, Vector3 knee, Vector3 hip)
    {
        var res = new List<Vector3>(L.skin.Length + 32); foreach (int i in L.skin) res.Add(pos(i));
        var a = knee - hip; float l2 = Mathf.Max(a.sqrMagnitude, 1e-9f);
        foreach (int i in L.kneeSkin) { var p = pos(i); if ((p - knee).sqrMagnitude < KneeR * KneeR && Vector3.Dot(p - hip, a) / l2 >= KneeT) res.Add(p); }
        return res;
    }

    void Build()
    {
        built = true;
        var slot = transform.parent;
        if (slot != null && slot.Cast<Transform>().Any(x => x.name.StartsWith("ArcHD_", System.StringComparison.Ordinal))) { dead = true; return; }   // arcade outfit: the SIFAS body is hidden
        foreach (var r in GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (!r.enabled || !r.gameObject.activeInHierarchy) continue;   // the drawn mesh, not an inactive LOD
            var mesh = r.sharedMesh; if (mesh == null || !mesh.isReadable) continue;
            var bones = r.bones; var bp = mesh.bindposes; var bw = mesh.boneWeights; var v0 = mesh.vertices;
            if (bones == null || bones.Length != bp.Length || bw.Length != v0.Length) continue;
            int hips = System.Array.FindIndex(bones, b => b != null && b.name == "Hips"); if (hips < 0) continue;
            Transform hipsT = bones[hips], spine = null; var upLegs = new List<Transform>();
            foreach (Transform ch in hipsT) { if (ch.name.StartsWith("Spine", System.StringComparison.Ordinal)) spine = ch; if (ch.name == "LeftUpLeg" || ch.name == "RightUpLeg") upLegs.Add(ch); }
            if (spine == null || upLegs.Count == 0) continue;
            var pelvis = new bool[bones.Length]; var leg = new bool[bones.Length];
            for (int k = 0; k < bones.Length; k++)
            {
                var b = bones[k]; if (b == null) continue;
                bool underLeg = upLegs.Any(u => b.IsChildOf(u)), underSpine = b.IsChildOf(spine);
                leg[k] = underLeg; pelvis[k] = b == hipsT || (b.IsChildOf(hipsT) && !underLeg && !underSpine) || (SpineOn && b == spine);
            }
            // the waist on the first spine bone counts as pelvis cloth up to the next spine bone (the cloth under an obi or a
            // waistband that the knee comes up to); above it is the bodice
            float spineTop = float.MaxValue;
            if (SpineOn && ArcDance.Arg("-skirtdrapespinetop") != "0") foreach (Transform ch in spine) if (ch.name.StartsWith("Spine", System.StringComparison.Ordinal)) spineTop = Vector3.Dot(hipsT.InverseTransformPoint(ch.position), hipsT.InverseTransformPoint(spine.position).normalized);
            // the thighs: skin with >= ThighW on UpLeg, the rest on that leg or Hips
            var legs = new List<Leg>(); int nb = 0;
            foreach (var u in upLegs)
            {
                var kneeT = u.Find(u.name.Replace("UpLeg", "Leg")); if (kneeT == null) continue;
                var L = new Leg { side = u.name.Replace("UpLeg", ""), up = System.Array.IndexOf(bones, u), knee = System.Array.IndexOf(bones, kneeT) };
                if (L.up < 0 || L.knee < 0) continue;
                var chain = new bool[bones.Length]; for (int k = 0; k < bones.Length; k++) chain[k] = bones[k] != null && (bones[k] == u || bones[k].IsChildOf(u) || k == hips);
                var sk = new List<int>();
                var ks = new List<int>();
                for (int i = 0; i < v0.Length; i++)
                {
                    if (W1(bw[i], L.up) >= ThighW && W(bw[i], chain) >= 0.99f) sk.Add(i);
                    else if (W1(bw[i], L.knee) >= ThighW && W(bw[i], chain) >= 0.99f) ks.Add(i);   // the knee cap is skinned mostly to Leg
                }
                L.kneeSkin = ks.ToArray();
                if (sk.Count < 8) continue;
                L.skin = sk.ToArray();
                nb = Mathf.Max(nb, Mathf.CeilToInt(Vector3.Distance(u.position, kneeT.position) * 1.6f / BinLen));   // to 1.6 x the thigh length: past any knee cap
                legs.Add(L);
            }
            if (legs.Count == 0) continue;
            var up = hipsT.InverseTransformPoint(spine.position).normalized;   // the body's up axis in the Hips frame (bind = rig local)
            // the thighs at bind (mesh space)
            var bindShapes = legs.Select(L =>
            {
                var sh = new Shape(); sh.Fit(bp[L.up].inverse.MultiplyPoint3x4(Vector3.zero), bp[L.knee].inverse.MultiplyPoint3x4(Vector3.zero), KneePts(L, i => v0[i], bp[L.knee].inverse.MultiplyPoint3x4(Vector3.zero), bp[L.up].inverse.MultiplyPoint3x4(Vector3.zero)), nb);
                return sh;
            }).ToArray();
            float sc = (bones[hips].localToWorldMatrix * bp[hips]).MultiplyVector(Vector3.right).magnitude;   // mesh -> world units
            // her skin is one piece with the thighs (connected by its triangles): the hip and belly skin on Hips / Spine is not cloth.
            // Taken as cloth it was carried out with the dress and came through it as a patch of skin in front of the knee
            var tris = mesh.triangles; var root = new int[v0.Length]; for (int i = 0; i < root.Length; i++) root[i] = i;
            System.Func<int, int> find = null; find = x => { while (root[x] != x) { root[x] = root[root[x]]; x = root[x]; } return x; };
            for (int t = 0; t + 2 < tris.Length; t += 3) { int ra = find(tris[t]), rb = find(tris[t + 1]), rc = find(tris[t + 2]); root[rb] = ra; root[find(rc)] = ra; }
            var skinRoot = new HashSet<int>(); foreach (var L in legs) foreach (int i in L.skin) skinRoot.Add(find(i));
            var cand = new List<int>(); var dirs = new List<Vector3>(); var skip = new List<bool>(); int atBind = 0, skinOut = 0;
            for (int i = 0; i < v0.Length; i++)
            {
                var w = bw[i];
                if (W(w, pelvis) < PelvisW || W(w, leg) >= LegW) continue;
                if (skinRoot.Contains(find(i))) { skinOut++; continue; }
                var q = bp[hips].MultiplyPoint3x4(v0[i]); var rad = q - up * Vector3.Dot(q, up);
                if (rad.magnitude < 0.02f || Vector3.Dot(q, up) > spineTop) continue;
                var s2 = bindShapes.Select(sh => sh.Sd(v0[i]) * sc < Margin).ToArray();
                if (s2.All(x => x)) { atBind++; continue; }
                if (s2.Any(x => x)) atBind++;
                cand.Add(i); dirs.Add(rad.normalized); skip.AddRange(s2);
            }
            if (cand.Count == 0) continue;
            // weld by bind position, then node adjacency from the triangles
            var nodeOf = new Dictionary<Vector3Int, int>(); var node = new int[cand.Count]; var ci = new Dictionary<int, int>();
            for (int k = 0; k < cand.Count; k++)
            {
                var key = Vector3Int.RoundToInt(v0[cand[k]] * 10000f); int n;
                if (!nodeOf.TryGetValue(key, out n)) { n = nodeOf.Count; nodeOf[key] = n; }
                node[k] = n; ci[cand[k]] = k;
            }
            var nbs = new HashSet<int>[nodeOf.Count]; for (int k = 0; k < nbs.Length; k++) nbs[k] = new HashSet<int>();
            for (int t = 0; t + 2 < tris.Length; t += 3)
                for (int e = 0; e < 3; e++)
                {
                    int a, b; if (!ci.TryGetValue(tris[t + e], out a) || !ci.TryGetValue(tris[t + (e + 1) % 3], out b)) continue;
                    if (node[a] != node[b]) { nbs[node[a]].Add(node[b]); nbs[node[b]].Add(node[a]); }
                }
            // spread factor per node edge (from nodeNb[n][k] to n): up toward the waist the move falls off linearly to 0 at the top
            // of the pelvis cloth (cloth pinned at the waist, lying over the thigh), down it hangs from the contact (x Down per
            // edge), sideways x Spread; an edge in between blends by how vertical it is (all in the Hips bind frame)
            var nPos = new Vector3[nodeOf.Count];
            for (int k = 0; k < cand.Count; k++) nPos[node[k]] = bp[hips].MultiplyPoint3x4(v0[cand[k]]);
            float H0 = nPos.Max(x => Vector3.Dot(x, up));
            // the cloth hanging under each node (world m): the most height it drops down the mesh from it, edge by edge, each going down.
            // A knee can carry the cloth forward only as far as that cloth reaches: a long dress lies over the knee, a short
            // skirt cannot (pushed further, its hem would stand out as a flat disc), so a node's own move is capped at it
            float hsc = hipsT.lossyScale.x; var hang = new float[nbs.Length];
            foreach (int n in Enumerable.Range(0, nbs.Length).OrderBy(x => Vector3.Dot(nPos[x], up)))
            {
                float hn = Vector3.Dot(nPos[n], up);
                foreach (int j in nbs[n]) if (Vector3.Dot(nPos[j], up) < hn - 1e-5f) hang[n] = Mathf.Max(hang[n], hang[j] + (hn - Vector3.Dot(nPos[j], up)) * hsc);
            }
            // the cloth above each node up to where its piece is held (the top of the piece: the waist line, the obi): the most height
            // it rises up the mesh from it. The cloth swings about that line, so a node goes up at most that far (lifted past it, a
            // panel stood up over the waist and showed its dark lining as a board: 91370 Dia 6.5 s)
            var rise = new float[nbs.Length];
            foreach (int n in Enumerable.Range(0, nbs.Length).OrderByDescending(x => Vector3.Dot(nPos[x], up)))
            {
                float hn = Vector3.Dot(nPos[n], up);
                foreach (int j in nbs[n]) if (Vector3.Dot(nPos[j], up) > hn + 1e-5f) rise[n] = Mathf.Max(rise[n], rise[j] + (Vector3.Dot(nPos[j], up) - hn) * hsc);
            }
            // layers and panels: nodes of other pieces within ProxR are linked (the outer panel over the underskirt, the front
            // panel's edge over the side panel). A layer (offset mostly along the outward direction) moves with it (factor 1), so a
            // moved panel does not open a gap onto the layer under it or show its inside; a piece beside it takes the move as the
            // mesh would (the factors below), so a move does not run undamped around the ring of panels
            // each piece of cloth (connected by its triangles) can be carried out at most its own height: a short frill or a waist
            // layer linked under a long panel stood out as a flat disc when it took the panel's whole move
            var isl = new int[nbs.Length]; for (int n = 0; n < isl.Length; n++) isl[n] = -1;
            var capN = new float[nbs.Length];
            for (int n0 = 0; n0 < isl.Length; n0++)
            {
                if (isl[n0] >= 0) continue;
                var stack = new Stack<int>(); var memb = new List<int>(); stack.Push(n0); isl[n0] = n0;
                while (stack.Count > 0) { int xa = stack.Pop(); memb.Add(xa); foreach (int ya in nbs[xa]) if (isl[ya] < 0) { isl[ya] = n0; stack.Push(ya); } }
                float hLo = memb.Min(z => Vector3.Dot(nPos[z], up)), hHi = memb.Max(z => Vector3.Dot(nPos[z], up));
                foreach (int xm in memb) capN[xm] = (hHi - hLo) * hsc + Margin + Band;
            }
            var prox = new HashSet<long>();
            if (ProxOn)
            {
                float r2 = ProxR / Mathf.Max(hsc, 1e-6f); r2 *= r2;
                for (int a = 0; a < nPos.Length; a++)
                    for (int b = a + 1; b < nPos.Length; b++)
                        if ((nPos[a] - nPos[b]).sqrMagnitude < r2 && !nbs[a].Contains(b)) { nbs[a].Add(b); nbs[b].Add(a); prox.Add((long)a << 32 | (uint)b); prox.Add((long)b << 32 | (uint)a); }
            }
            var nbArr = nbs.Select(x => x.ToArray()).ToArray(); var nF = new float[nbArr.Length][]; var nP = new bool[nbArr.Length][];
            var nDir = new Vector3[nbArr.Length]; for (int k = 0; k < cand.Count; k++) nDir[node[k]] = dirs[k];
            for (int n = 0; n < nbArr.Length; n++)
            {
                nF[n] = new float[nbArr[n].Length]; nP[n] = new bool[nbArr[n].Length]; float hn = Vector3.Dot(nPos[n], up);
                for (int k = 0; k < nbArr[n].Length; k++)
                {
                    int j = nbArr[n][k];
                    if (prox.Contains((long)n << 32 | (uint)j))
                    {   // a layer under / over (offset mostly along the outward direction) moves with it; a piece beside it spreads as cloth does
                        nP[n][k] = true; var o = nPos[n] - nPos[j];
                        if (o.magnitude < 0.002f / Mathf.Max(hsc, 1e-6f) || Mathf.Abs(Vector3.Dot(o.normalized, nDir[n])) >= LayerCos) { nF[n][k] = 1f; continue; }
                    } float hj = Vector3.Dot(nPos[j], up), dh = hn - hj, dl = Vector3.Distance(nPos[n], nPos[j]);
                    float cv = dl > 1e-6f ? Mathf.Clamp01(Mathf.Abs(dh) / dl) : 0f;
                    float vf = dh > 0f ? Mathf.Clamp01((H0 - hn) / Mathf.Max(H0 - hj, 1e-4f)) : Down;
                    nF[n][k] = Spread + (vf - Spread) * cv;
                }
            }
            var s = new Sk { r = r, bones = bones, bp = bp, M = new Matrix4x4[bones.Length], bw = bw, v0 = v0, v = (Vector3[])v0.Clone(), hips = hips, cand = cand.ToArray(), dir = dirs.ToArray(),
                skipLeg = skip.ToArray(), node = node, nNodes = nodeOf.Count, nodeNb = nbArr, nodeF = nF, push = new float[nodeOf.Count], dw = new Vector3[cand.Count], legs = legs.ToArray(), nb = nb, legBone = leg, isCand = new bool[v0.Length] };
            foreach (int i in cand) s.isCand[i] = true;
            s.nodeProx = nP; s.bindShapes = bindShapes; s.sc = sc; s.tris = tris;
            { var ct = new List<int>(); for (int t = 0; t + 2 < tris.Length; t += 3) { int a, b, c; if (ci.TryGetValue(tris[t], out a) && ci.TryGetValue(tris[t + 1], out b) && ci.TryGetValue(tris[t + 2], out c)) { ct.Add(a); ct.Add(b); ct.Add(c); } } s.ctri = ct.ToArray(); }
            // the triangles at each vertex that shares a triangle with pelvis cloth (their normals turn with the moved cloth)
            if (NormOn && mesh.normals.Length == v0.Length)
            {
                s.n0 = mesh.normals; s.n = (Vector3[])s.n0.Clone();
                var tg = mesh.tangents; if (tg.Length == v0.Length) { s.t0 = tg; s.t = (Vector4[])tg.Clone(); }
                var lists = new List<int>[v0.Length];
                for (int t = 0; t + 2 < tris.Length; t += 3)
                {
                    if (!s.isCand[tris[t]] && !s.isCand[tris[t + 1]] && !s.isCand[tris[t + 2]]) continue;
                    for (int e = 0; e < 3; e++) { int i = tris[t + e]; (lists[i] ?? (lists[i] = new List<int>())).Add(t); }
                }
                s.vTris = lists.Select(x => x?.ToArray()).ToArray();
            }
            s.hang = hang; s.rise = rise; s.cap = capN;
            s.lift = new float[s.nNodes]; s.up = up; s.rep = new int[s.nNodes]; for (int k = cand.Count - 1; k >= 0; k--) s.rep[node[k]] = k;
            if (On) { s.copy = Instantiate(mesh); s.copy.name = mesh.name + " (drape)"; s.copy.MarkDynamic(); r.sharedMesh = s.copy; }
            sks.Add(s);
            Debug.Log(string.Format(IC, "[SKIRTDRAPE] {0} {1}: {2} pelvis cloth vertices ({3} nodes) of {4}, {5} inside a thigh at bind (left there), {10} on her skin (left out), thigh skin {6}, longest hanging cloth {8:F2} m, {9} layer links{7}",
                member, r.name, cand.Count, s.nNodes, v0.Length, atBind, string.Join(" ", legs.Select(x => x.side + " " + x.skin.Length)), On ? "" : " (-skirtdrape 0: measure only)", hang.Length > 0 ? hang.Max() : 0f, prox.Count / 2, skinOut));
        }
        if (sks.Count == 0) dead = true;
    }

    void LateUpdate()
    {
        if (dead || !SwingSim.ArcExtra) return;
        if (!logRead)
        {
            logRead = true; var a = ArcDance.Arg("-skirtdrapelog");
            if (!string.IsNullOrEmpty(a)) { var p = a.Split(':'); if (p.Length == 2) { float.TryParse(p[0], System.Globalization.NumberStyles.Float, IC, out logFrom); float.TryParse(p[1], System.Globalization.NumberStyles.Float, IC, out logTo); } }
        }
        if (!built) Build();
        if (dead) return;
        if (dir == null) dir = FindObjectsByType<PlayableDirector>(FindObjectsSortMode.None).FirstOrDefault();
        double time = dir != null ? dir.time : -1;
        bool log = logTo > 0f && time >= logFrom && time <= logTo;
        if (!On && !log) return;
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        foreach (var s in sks)
        {
            if (s.F == null) s.F = new float[s.bones.Length * 12];
            for (int b = 0; b < s.bones.Length; b++)
            {
                var m = s.M[b] = s.bones[b] != null ? s.bones[b].localToWorldMatrix * s.bp[b] : Matrix4x4.identity; int o = b * 12;
                s.F[o] = m.m00; s.F[o + 1] = m.m01; s.F[o + 2] = m.m02; s.F[o + 3] = m.m03; s.F[o + 4] = m.m10; s.F[o + 5] = m.m11;
                s.F[o + 6] = m.m12; s.F[o + 7] = m.m13; s.F[o + 8] = m.m20; s.F[o + 9] = m.m21; s.F[o + 10] = m.m22; s.F[o + 11] = m.m23;
            }
            var hipsM = s.bones[s.hips].localToWorldMatrix;
            int nl = s.legs.Length;
            foreach (var L in s.legs)
            {
                var sF = s.F; var sbw = s.bw; var sv = s.v0;
                var pts = KneePts(L, i => SkinF(sF, sbw[i], sv[i]), s.bones[L.knee].position, s.bones[L.up].position);
                L.pts.Clear(); L.pts.AddRange(pts);
                L.now.Fit(s.bones[L.up].position, s.bones[L.knee].position, L.pts, s.nb);
            }
            int[] inN = new int[nl]; float[] inMax = new float[nl]; int after = 0, capped = 0; float maxPush = 0f;
            var by = log ? new Dictionary<string, float[]>() : null;
            System.Array.Clear(s.push, 0, s.push.Length); System.Array.Clear(s.lift, 0, s.lift.Length);
            var upW = hipsM.MultiplyVector(s.up).normalized;
            var pos = new Vector3[s.cand.Length]; var dws = new Vector3[s.cand.Length];
            for (int ci = 0; ci < s.cand.Length; ci++)
            {
                int i = s.cand[ci]; var w = s.bw[i];
                var p0 = SkinF(s.F, w, s.v0[i]); var p = p0; pos[ci] = p0;
                var d = hipsM.MultiplyVector(s.dir[ci]).normalized; dws[ci] = d;
                for (int li = 0; li < nl; li++)
                {
                    if (s.skipLeg[ci * nl + li]) continue;
                    var sh = s.legs[li].now;
                    float sd = sh.Sd(p);
                    if (sd > Margin + Band + 0.002f) continue;
                    float x;
                    if (sd < 0f)
                    {
                        if (log) { inN[li]++; inMax[li] = Mathf.Max(inMax[li], -sd); string k = Carrier(s, w); float[] e; if (!by.TryGetValue(k, out e)) by[k] = e = new float[2]; e[0]++; e[1] = Mathf.Max(e[1], -sd); }
                        float u = 0f, f = sd; int it = 0;
                        while (f < 0f && u < MaxPush && it++ < 300) { u += Mathf.Max(-f, 0.002f); f = sh.Sd(p + d * u); }
                        if (f < 0f) continue;   // no way out along d within MaxPush
                        float lo = Mathf.Max(0f, u - Mathf.Max(0.002f, -sd)), hi = u;
                        for (int k = 0; k < 8; k++) { float m = (lo + hi) * 0.5f; if (sh.Sd(p + d * m) < 0f) lo = m; else hi = m; }
                        x = -hi;
                    }
                    else
                    {
                        float hi = -1f;
                        for (float u = 0.0025f; u <= Margin + Band + 0.0025f; u += 0.0025f) if (sh.Sd(p - d * u) < 0f) { hi = u; break; }
                        if (hi < 0f) continue;
                        float lo = hi - 0.0025f;
                        for (int k = 0; k < 6; k++) { float m = (lo + hi) * 0.5f; if (sh.Sd(p - d * m) < 0f) hi = m; else lo = m; }
                        x = hi;
                    }
                    if (x >= Margin + Band) continue;
                    p += d * (Margin + Band * Mathf.Exp((x - Margin - Band) / Fall) - x);
                }
                int nd = s.node[ci]; float pu = Vector3.Dot(p - p0, dws[ci]); float lim = Mathf.Min(s.hang[nd] + Margin + Band, s.cap[nd]);
                if (pu > lim)
                {   // cut at the cloth's reach: the rest of the way out is up, over the thigh (a short piece rides up on it)
                    pu = lim; capped++;
                    var pc = p0 + d * pu; float u = 0f; int it = 0;
                    while (u < MaxPush && it++ < 300)
                    {
                        float worst = 1f;
                        for (int li = 0; li < nl; li++) if (!s.skipLeg[ci * nl + li]) worst = Mathf.Min(worst, s.legs[li].now.Sd(pc + upW * u));
                        if (worst >= Margin) break;
                        u += Mathf.Max(Margin - worst, 0.002f);
                    }
                    if (u > s.lift[nd]) s.lift[nd] = u;
                }
                if (pu > s.push[nd]) s.push[nd] = pu;
            }
            // drape, then the cloth between vertices: an edge whose chord still cuts a thigh (the coarse cloth over the top of a
            // raised thigh: its vertices clear it, the triangle between them does not) lifts its less-moved end until it clears
            Drape(s, s.push, true); Drape(s, s.lift, false);
            for (int n = 0; n < s.nNodes; n++)
            {
                if (RiseOn && s.lift[n] > s.rise[n]) s.lift[n] = s.rise[n];
            }
            var rest = (Vector3[])pos.Clone();
            float maxLift = 0f; for (int ci = 0; ci < s.cand.Length; ci++) { float lf = s.lift[s.node[ci]]; if (lf > 0f) { pos[ci] += upW * lf; maxLift = Mathf.Max(maxLift, lf); } }   // the lift is part of the rest position from here
            for (int pass = 0; pass < ChordPasses; pass++) { if (!Chords(s, pos, dws)) break; Drape(s, s.push, true); }
            // a lift that turns a triangle over stands the panel up past upright: it is drawn from behind (culled) and shows the dark
            // lining under it as a board (91370 Dia 6.5 s). Such a triangle's lifted corners go down by half, up to 6 times
            int liftCut = 0;
            if (LiftFoldOn && maxLift > 0f)
                for (int pass = 0; pass < 6; pass++)
                {
                    bool ch = false;
                    for (int t = 0; t + 2 < s.ctri.Length; t += 3)
                    {
                        int a = s.ctri[t], b = s.ctri[t + 1], c = s.ctri[t + 2]; int na = s.node[a], nb2 = s.node[b], nc = s.node[c];
                        if (s.lift[na] <= 0f && s.lift[nb2] <= 0f && s.lift[nc] <= 0f) continue;
                        if (Vector3.Dot(Vector3.Cross(rest[b] - rest[a], rest[c] - rest[a]), Vector3.Cross(Fin(s, rest, dws, upW, b) - Fin(s, rest, dws, upW, a), Fin(s, rest, dws, upW, c) - Fin(s, rest, dws, upW, a))) >= 0f) continue;
                        foreach (int nn in new[] { na, nb2, nc }) if (s.lift[nn] > 0f) { s.lift[nn] = s.lift[nn] < 0.004f ? 0f : s.lift[nn] * 0.5f; ch = true; }
                        liftCut++;
                    }
                    if (!ch) break;
                }
            if (liftCut > 0) { maxLift = 0f; for (int ci = 0; ci < s.cand.Length; ci++) { float lf = s.lift[s.node[ci]]; pos[ci] = rest[ci] + upW * lf; maxLift = Mathf.Max(maxLift, lf); } }
            int folded = log ? Folded(s, rest, dws, upW) : 0;
            s.now.Clear();
            for (int ci = 0; ci < s.cand.Length; ci++)
            {
                float pu = s.push[s.node[ci]], lf = s.lift[s.node[ci]]; if (pu <= 1e-5f && lf <= 1e-5f) continue;
                int i = s.cand[ci]; var dw = dws[ci] * pu + upW * lf; maxPush = Mathf.Max(maxPush, pu);
                if (log) for (int li = 0; li < nl; li++) if (!s.skipLeg[ci * nl + li] && s.legs[li].now.Sd(pos[ci] + dws[ci] * pu) < 0f) after++;
                if (!On) continue;
                s.v[i] = s.v0[i] + Lin(s.M, s.bw[i]).inverse.MultiplyVector(dw);   // bind-space offset through this vertex's own skinning
                s.now.Add(i);
            }
            if (On)
            {
                bool change = s.now.Count > 0;
                foreach (int i in s.moved) if (!s.now.Contains(i)) { s.v[i] = s.v0[i]; change = true; }
                if (change) s.copy.SetVertices(s.v);
                if (change && s.vTris != null) Turn(s);
                var tmp = s.moved; s.moved = s.now; s.now = tmp;
            }
            if (log && DumpAt != null && DumpAt == member + "@" + time.ToString("F3", IC))
                for (int ci = 0; ci < s.cand.Length; ci++)
                {
                    int nd = s.node[ci]; var r0 = rest[ci]; var f = Fin(s, rest, dws, upW, ci);
                    Debug.Log(string.Format(IC, "[SKIRTDUMP] {0} {1} {2} {3:F4} {4:F4} {5:F4} {6:F4} {7:F4} {8:F4} push={9:F4} lift={10:F4} cap={11:F4} hang={12:F4} {13}", member, ci, s.cand[ci], r0.x, r0.y, r0.z, f.x, f.y, f.z, s.push[nd], s.lift[nd], s.cap[nd], s.hang[nd], Carrier(s, s.bw[s.cand[ci]])));
                }
            if (log && (inN.Sum() > 0 || s.moved.Count > 0))
            {
                var sb = new System.Text.StringBuilder();
                sb.AppendFormat(IC, "[SKIRTDRAPE] {0} t={1:F3} {2}", member, time, s.r.name);
                for (int li = 0; li < nl; li++) sb.AppendFormat(IC, " {0} in={1} max={2:F2}", s.legs[li].side, inN[li], inMax[li] * 100f);
                sb.AppendFormat(IC, " moved={0} maxmove={1:F2} capped={4} maxlift={5:F2} liftcut={6} after={2} ms={3:F2}", On ? s.moved.Count : 0, maxPush * 100f, after, (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency, capped, maxLift * 100f, liftCut);
                foreach (var kv in by.OrderByDescending(x => x.Value[0])) sb.AppendFormat(IC, " {0}={1}/{2:F2}", kv.Key, (int)kv.Value[0], kv.Value[1] * 100f);
                // the vertices this pass leaves out (not pelvis cloth, or inside at bind) that are inside a thigh, by carrying bone
                var ex = new Dictionary<string, float[]>();
                for (int i = 0; i < s.v0.Length; i++)
                {
                    if (s.isCand[i] || W(s.bw[i], s.legBone) >= LegW) continue;
                    var p = SkinF(s.F, s.bw[i], s.v0[i]); float sd = 0f;
                    foreach (var L in s.legs) sd = Mathf.Min(sd, L.now.Sd(p));
                    if (sd >= 0f) continue;
                    string k = Carrier(s, s.bw[i]); float[] e; if (!ex.TryGetValue(k, out e)) ex[k] = e = new float[2]; e[0]++; e[1] = Mathf.Max(e[1], -sd);
                }
                if (ex.Count > 0) { sb.Append(" | left out inside:"); foreach (var kv in ex.OrderByDescending(x => x.Value[0])) sb.AppendFormat(IC, " {0}={1}/{2:F2}", kv.Key, (int)kv.Value[0], kv.Value[1] * 100f); }
                // the drawn triangles (not on a leg) cutting a thigh after the move (centroid or an edge middle inside, not inside at
                // bind): all three vertices moved cloth / some / none (by the carrying bone of the first)
                var P = new Vector3[s.v0.Length]; var got = new bool[s.v0.Length];
                System.Func<int, Vector3> at = i => { if (!got[i]) { got[i] = true; P[i] = SkinF(s.F, s.bw[i], s.v[i]); } return P[i]; };
                int tc = 0, tm = 0; var to = new Dictionary<string, int>();
                for (int t = 0; t + 2 < s.tris.Length; t += 3)
                {
                    int a = s.tris[t], b = s.tris[t + 1], c = s.tris[t + 2];
                    if (W(s.bw[a], s.legBone) >= LegW || W(s.bw[b], s.legBone) >= LegW || W(s.bw[c], s.legBone) >= LegW) continue;
                    Vector3 A = at(a), B = at(b), C = at(c); bool hit = false;
                    for (int li = 0; li < nl && !hit; li++)
                    {
                        var sh = s.legs[li].now; var bs = s.bindShapes[li];
                        if (bs.Sd((s.v0[a] + s.v0[b] + s.v0[c]) / 3f) * s.sc < Margin) continue;
                        hit = sh.Sd((A + B + C) / 3f) < 0f || sh.Sd((A + B) * 0.5f) < 0f || sh.Sd((B + C) * 0.5f) < 0f || sh.Sd((C + A) * 0.5f) < 0f;
                    }
                    if (!hit) continue;
                    int nc = (s.isCand[a] ? 1 : 0) + (s.isCand[b] ? 1 : 0) + (s.isCand[c] ? 1 : 0);
                    if (nc == 3) tc++; else if (nc > 0) tm++; else { string k = Carrier(s, s.bw[a]); int e; to.TryGetValue(k, out e); to[k] = e + 1; }
                }
                sb.AppendFormat(IC, " | tris inside: cloth={0} mixed={1} folded={2}", tc, tm, folded);
                foreach (var kv in to.OrderByDescending(x => x.Value)) sb.AppendFormat(IC, " {0}={1}", kv.Key, kv.Value);
                // what the camera sees: the thigh points (skin and knee cap) with a clear line to the render camera through every
                // drawn triangle of this member (all her skinned meshes as drawn this frame, the moved cloth included)
                var vp = CameraModes.ViewPos;
                if (vp.HasValue && Mathf.Abs((float)(time * 2.0 - System.Math.Round(time * 2.0))) < 0.017f)   // at the half seconds (the -record frames of checks.sh)
                {
                    var occ = Occluders(); var cp = vp.Value; sb.AppendFormat(IC, " | view {0:F2},{1:F2},{2:F2}", cp.x, cp.y, cp.z);
                    for (int li = 0; li < nl; li++)
                    {
                        var L = s.legs[li]; var kp = s.bones[L.knee].position; var hp = s.bones[L.up].position; var ax = kp - hp; float l2 = Mathf.Max(ax.sqrMagnitude, 1e-9f);
                        // the thigh skin and the whole knee (every Leg-skinned vertex within 12 cm of the knee joint)
                        var vis = new List<Vector3>(); foreach (int i in L.skin) vis.Add(SkinF(s.F, s.bw[i], s.v0[i]));
                        foreach (int i in L.kneeSkin) { var q = SkinF(s.F, s.bw[i], s.v0[i]); if ((q - kp).sqrMagnitude < 0.0144f) vis.Add(q); }
                        int seen = 0, knee = 0, back = 0, all = vis.Count;
                        foreach (var p in vis)
                        {
                            var dirc = cp - p; float dist = dirc.magnitude; dirc /= dist;
                            int bl = Blocked(occ, p + dirc * 0.003f, dirc, dist); if (bl == 1) continue;
                            seen++; if (bl == 2) back++; if (Vector3.Dot(p - hp, ax) / l2 > 0.6f) knee++;
                        }
                        sb.AppendFormat(IC, " | seen {0}={1}/{2} knee={3} throughback={4}", s.legs[li].side, seen, all, knee, back);
                    }
                }
                Debug.Log(sb.ToString());
            }
        }
    }

    // the normals (and tangents) of the moved cloth and of the vertices sharing a triangle with it turn as their triangles turned
    // (bind space: the summed face normals before and after the move); the outline and the lighting follow the moved panel
    // instead of keeping its rest facing
    static void Turn(Sk s)
    {
        s.turnNow.Clear();
        foreach (int i in s.now) foreach (int t in s.vTris[i]) for (int e = 0; e < 3; e++) s.turnNow.Add(s.tris[t + e]);
        foreach (int i in s.turnNow)
        {
            var ts = s.vTris[i]; if (ts == null) continue;
            Vector3 a = Vector3.zero, b = Vector3.zero;
            foreach (int t in ts)
            {
                int x = s.tris[t], y = s.tris[t + 1], z = s.tris[t + 2];
                var c0 = Vector3.Cross(s.v0[y] - s.v0[x], s.v0[z] - s.v0[x]); var c1 = Vector3.Cross(s.v[y] - s.v[x], s.v[z] - s.v[x]);
                if (Vector3.Dot(c0, c1) <= 0f) continue;   // a turned-over triangle is drawn from behind (culled): its flipped normal would
                a += c0; b += c1;                           // turn the shading of the vertex away from the light (91370 Dia: a dark board)
            }
            var q = a.sqrMagnitude > 1e-20f && b.sqrMagnitude > 1e-20f ? Quaternion.FromToRotation(a, b) : Quaternion.identity;
            s.n[i] = q * s.n0[i];
            if (s.t != null) { var r = q * (Vector3)s.t0[i]; s.t[i] = new Vector4(r.x, r.y, r.z, s.t0[i].w); }
        }
        foreach (int i in s.turned) if (!s.turnNow.Contains(i)) { s.n[i] = s.n0[i]; if (s.t != null) s.t[i] = s.t0[i]; }
        s.copy.SetNormals(s.n); if (s.t != null) s.copy.SetTangents(s.t);
        var tmp = s.turned; s.turned = s.turnNow; s.turnNow = tmp;
    }

    // TEST (-skirtdrapelog): this member's drawn triangles in world space (9 floats each), baked from her skinned meshes
    List<float> occBuf; List<bool> occTwo = new List<bool>(); int occFrame = -1;
    List<float> Occluders()
    {
        if (occFrame == Time.frameCount && occBuf != null) return occBuf;
        occFrame = Time.frameCount; occBuf = occBuf ?? new List<float>(); occBuf.Clear(); occTwo.Clear();
        var bm = new Mesh();
        foreach (var r in GetComponentsInChildren<SkinnedMeshRenderer>())
        {
            if (!r.enabled || !r.gameObject.activeInHierarchy || r.sharedMesh == null) continue;
            r.BakeMesh(bm, true); var vs = bm.vertices; var m = Matrix4x4.TRS(r.transform.position, r.transform.rotation, Vector3.one);
            for (int i = 0; i < vs.Length; i++) vs[i] = m.MultiplyPoint3x4(vs[i]);
            var mats = r.sharedMaterials;
            for (int sub = 0; sub < bm.subMeshCount; sub++)
            {
                // drawn from both sides only with culling off (the SIFAS member shader's _CullMode, 2 = back by default)
                var mat = sub < mats.Length ? mats[sub] : null; float cull = 2f;
                if (mat != null) { if (mat.HasProperty("_CullMode")) cull = mat.GetFloat("_CullMode"); else if (mat.HasProperty("_Cull")) cull = mat.GetFloat("_Cull"); }
                var ts = bm.GetTriangles(sub);
                for (int t = 0; t + 2 < ts.Length; t += 3) { occTwo.Add(cull < 0.5f); for (int e = 0; e < 3; e++) { var v = vs[ts[t + e]]; occBuf.Add(v.x); occBuf.Add(v.y); occBuf.Add(v.z); } }
            }
        }
        Destroy(bm);
        return occBuf;
    }
    // 1: a triangle drawn toward the camera is in the way; 2: only triangles facing away (back-face culled, so not drawn) are; 0: clear
    int Blocked(List<float> o, Vector3 p, Vector3 d, float maxT)
    {
        int res = 0;
        for (int k = 0; k + 8 < o.Count; k += 9)
        {
            var a = new Vector3(o[k], o[k + 1], o[k + 2]); var e1 = new Vector3(o[k + 3], o[k + 4], o[k + 5]) - a; var e2 = new Vector3(o[k + 6], o[k + 7], o[k + 8]) - a;
            var h = Vector3.Cross(d, e2); float det = Vector3.Dot(e1, h); if (det > -1e-9f && det < 1e-9f) continue;
            float f = 1f / det; var q = p - a; float u = f * Vector3.Dot(q, h); if (u < 0f || u > 1f) continue;
            var qq = Vector3.Cross(q, e1); float v = f * Vector3.Dot(d, qq); if (v < 0f || u + v > 1f) continue;
            float t = f * Vector3.Dot(e2, qq); if (t <= 1e-4f || t >= maxT) continue;
            if (occTwo[k / 9] || Vector3.Dot(Vector3.Cross(e1, e2), d) > 0f) return 1;
            res = 2;
        }
        return res;
    }

    // TEST (-skirtdrapelog): the pelvis cloth triangles the move turned over (their normal now points against the rest one).
    // Raising all three corners to the largest move (tried, MS13-MS18) closed them but blew the dress up past her hands; the
    // camera test (seen ... throughback) finds no thigh point seen through a turned-over triangle without it
    static int Folded(Sk s, Vector3[] rest, Vector3[] dws, Vector3 upW)
    {
        int n = 0;
        for (int t = 0; t + 2 < s.ctri.Length; t += 3)
        {
            int a = s.ctri[t], b = s.ctri[t + 1], c = s.ctri[t + 2];
            if (s.push[s.node[a]] + s.push[s.node[b]] + s.push[s.node[c]] + s.lift[s.node[a]] + s.lift[s.node[b]] + s.lift[s.node[c]] <= 1e-5f) continue;
            Vector3 A = Fin(s, rest, dws, upW, a), B = Fin(s, rest, dws, upW, b), C = Fin(s, rest, dws, upW, c);
            var n1 = Vector3.Cross(B - A, C - A); var n0 = Vector3.Cross(rest[b] - rest[a], rest[c] - rest[a]);
            if (Vector3.Dot(n0, n1) >= 0f) continue;
            n++;
        }
        return n;
    }

    // where candidate ci is drawn: its posed position, the lift and the push
    static Vector3 Fin(Sk s, Vector3[] rest, Vector3[] dws, Vector3 upW, int ci) { int n = s.node[ci]; return rest[ci] + upW * s.lift[n] + dws[ci] * s.push[n]; }

    // a node takes its neighbour's move x the edge factor (nodeF) when that is more than its own, until nothing changes
    static void Drape(Sk s, float[] P, bool capped)
    {
        bool any = false; for (int n = 0; n < s.nNodes && !any; n++) any = P[n] > 0f;
        for (int sweep = 0; any && sweep < Sweeps; sweep++)
        {
            bool ch = false;
            for (int n = 0; n < s.nNodes; n++)
            {
                var nb = s.nodeNb[n]; var nf = s.nodeF[n];
                for (int k = 0; k < nb.Length; k++) { float c = P[nb[k]] * nf[k]; if (capped) c = Mathf.Min(c, s.cap[n]); if (c > P[n] + 1e-5f) { P[n] = c; ch = true; } }
            }
            if (!ch) break;
        }
    }

    // every moved node edge sampled at 1/4, 1/2, 3/4: a sample inside a thigh (or within Margin of it) raises the end with the
    // smaller move by what the sample lacks over that end's share of it; true when anything changed
    const int ChordPasses = 4;
    static readonly float[] ChordT = { 0.25f, 0.5f, 0.75f };
    static bool Chords(Sk s, Vector3[] pos, Vector3[] dws)
    {
        bool ch = false; int nl = s.legs.Length;
        for (int n = 0; n < s.nNodes; n++)
        {
            int cn = s.rep[n]; var nb = s.nodeNb[n];
            for (int k = 0; k < nb.Length; k++)
            {
                int j = nb[k]; if (j < n || s.nodeProx[n][k]) continue;
                if (s.push[n] <= 1e-5f && s.push[j] <= 1e-5f) continue;
                int cj = s.rep[j];
                for (int li = 0; li < nl; li++)
                {
                    if (s.skipLeg[cn * nl + li] || s.skipLeg[cj * nl + li]) continue;
                    var sh = s.legs[li].now;
                    foreach (float t in ChordT)
                    {
                        var A = pos[cn] + dws[cn] * s.push[n]; var B = pos[cj] + dws[cj] * s.push[j];
                        float sd = sh.Sd(Vector3.Lerp(A, B, t)); if (sd >= Margin) continue;
                        bool low = s.push[n] <= s.push[j]; int m = low ? n : j; float share = Mathf.Max(low ? 1f - t : t, 0.25f);
                        float np = Mathf.Min(Mathf.Min(MaxPush, s.push[m] + (Margin - sd) / share), Mathf.Max(s.push[m], Mathf.Min(s.hang[m] + Margin + Band, s.cap[m])));
                        if (np > s.push[m] + 1e-4f) { s.push[m] = np; ch = true; }
                    }
                }
            }
        }
        return ch;
    }

    // the bone carrying the most weight (+H: also on Hips)
    static string Carrier(Sk s, BoneWeight w)
    {
        int b = w.boneIndex0; float x = w.weight0;
        if (w.weight1 > x) { b = w.boneIndex1; x = w.weight1; }
        if (w.weight2 > x) { b = w.boneIndex2; x = w.weight2; }
        if (w.weight3 > x) { b = w.boneIndex3; }
        return s.bones[b] != null ? s.bones[b].name + (b == s.hips || W1(w, s.hips) < 0.01f ? "" : "+H") : "?";
    }

    void OnDestroy() { foreach (var s in sks) if (s.copy != null) Destroy(s.copy); }
}
