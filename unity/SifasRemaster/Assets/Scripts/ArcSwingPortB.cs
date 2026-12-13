using System.Collections.Generic;
using System.Linq;
using UnityEngine;

// ArcSwing collider ports, round 3 "portB" (physwork/round3/portB.md; specs spec_a / spec_b / spec_c / spec_d there):
// - UpperArm (codes 21 / 22, d84e0 / d8600) on the arm trackers (e8770 / e8130 / e80b0, f5390) with lift1 / lift2 and the
//   aim
// - hand limit (ef450 inside ef860, forearm blocks e9d60 / e9fb0)
// - LegLinkedHoop (code 10 on Hips, d8b70 / d8c50 / d5e00 / d9320 / d9080)
// - Flat3S (0x401 / 0x402, e0350 / e03f0 node slot) as the one-sided mesh (kind 12)
// - Shoulders (code 13, df8c0 / e78c0 / dfa80 / de6e0) and Back2 (0x300 / 0x301, ddd80 / dd860 / dd280) as class-set meshes
//   (kind 11)
// - colliders of a joint in record-id order (f6e40 bit order): one rule with portA's, in LinkJoints / LinkRoots
// Arcade conventions as in ArcSwing.cs: RM = arcade row frames in the arcade world (Unity world with x mirrored, Mx).
public partial class ArcSwing
{
    // ---- arm trackers (char +0x58c Left / +0x5f0 Right) and the elbow weight +0x658 (f5390), forearm blocks (e9d60) ----
    struct ArmTrk { public RM F; public float el, az; }
    readonly ArmTrk[] trk = new ArmTrk[2]; float elbow658; bool needTrk, trkOk, needFore, foreOk, pbLooked;
    Dictionary<string, Transform> pbNames;
    Transform pbSp1; readonly Transform[] pbArm = new Transform[2], pbFa = new Transform[2], pbHand = new Transform[2];
    struct Fore { public Matrix4x4 Ai, Bi; public Vector3 A, tip; public float L; }
    Fore foreL, foreR;
    Transform PbBone(string n) { Transform t; var d = boneByName ?? pbNames; return d != null && d.TryGetValue(n, out t) ? t : null; }
    void PbLook()
    {
        if (pbLooked) return; pbLooked = true;
        pbSp1 = PbBone("Bip001_Spine1");
        for (int s = 0; s < 2; s++) { string S = s == 0 ? "Left" : "Right"; pbArm[s] = PbBone("Bip001_" + S + "Arm"); pbFa[s] = PbBone("Bip001_" + S + "ForeArm"); pbHand[s] = PbBone("Bip001_" + S + "Hand"); }
    }
    bool TrkBones() { PbLook(); return pbSp1 != null && pbArm[0] != null && pbArm[1] != null && pbFa[0] != null && pbFa[1] != null; }
    // e8130: d = target - origin in Spine1-local; el = atan2(d.x, hypot(d.z, d.y)), az = atan2(d.y, d.z); fold (e80b0, |el| > 45
    // deg): az += wrap(side - az)(1 - sin x), x = 2(90 deg - |el|); frame = RotY(el) RotZ(az) RotY(-90 deg) Spine1 rows, origin = origin
    static ArmTrk E8130(RM S, Vector3 originA, Vector3 targetA, bool fold, float side)
    {
        Vector3 d = S.L(targetA) - S.L(originA);
        float el = Mathf.Atan2(d.x, Mathf.Sqrt(d.z * d.z + d.y * d.y)), az = Mathf.Atan2(d.y, d.z);
        if (fold && Mathf.Abs(el) > Mathf.PI / 4f)
        { float x = el > 0f ? 2f * (Mathf.PI / 2f - el) : 2f * (el + Mathf.PI / 2f); az = Wrap(az + Wrap(side - az) * (1f - Mathf.Sin(x))); }
        RM So = S; So.o = originA;
        return new ArmTrk { F = QY(el) * QZ(az) * QY(-Mathf.PI / 2f) * So, el = el, az = az };
    }
    void PortBTrackers()
    {
        if (needTrk && trkOk)
        {
            RM S = ABone(pbSp1);
            for (int s = 0; s < 2; s++) trk[s] = E8130(S, Mx(WP(pbArm[s])), Mx(WP(pbFa[s])), true, s == 0 ? 0f : Mathf.PI);
            float D2 = (WP(pbFa[0]) - WP(pbFa[1])).sqrMagnitude;
            elbow658 = D2 > 0.09f ? 0f : D2 < 0.010000001f ? 1f : (0.3f - Mathf.Sqrt(D2)) * 4.9999995f;
        }
        if (needFore)
        {
            if (!pbLooked) { PbLook(); }
            foreOk = pbFa[0] != null && pbFa[1] != null && pbHand[0] != null && pbHand[1] != null;
            if (foreOk) { foreL = E9d60(pbFa[0], pbHand[0]); foreR = E9d60(pbFa[1], pbHand[1]); }
        }
    }
    static Fore E9d60(Transform fa, Transform hand)   // forearm block: origins, inverses, tip = (0.1, 0, 0) x Hand (DAT_8500e0), length
    {
        Matrix4x4 A = WM(fa) * Mc, B = WM(hand) * Mc; Vector3 a = WP(fa), b = WP(hand);
        return new Fore { Ai = A.inverse, Bi = B.inverse, A = a, tip = B.MultiplyPoint3x4(new Vector3(0.1f, 0f, 0f)), L = Vector3.Distance(a, b) };
    }
    static float E9fb0(ref Fore k, Vector3 p)   // squared distance of p to the forearm-hand capsule axis
    {
        Vector3 pa = k.Ai.MultiplyPoint3x4(p);
        if (pa.x < 0f) return (p - k.A).sqrMagnitude;
        if (pa.x > k.L) { Vector3 pb = k.Bi.MultiplyPoint3x4(p); return pb.x > 0.1f ? (p - k.tip).sqrMagnitude : pb.y * pb.y + pb.z * pb.z; }
        return pa.y * pa.y + pa.z * pa.z;
    }
    // ef450 (spec_a 6.3): the box point a (limit frame, arcade axes) pulled toward the target near a hand; the parent's +0x284 = f
    void HandLimit(Joint j, Vector3 p, ref Vector3 a)
    {
        uint w = unchecked((uint)j.hw), m = w & 0x60000000u; float f;
        if (m == 0x60000000u) f = j.h284;
        else
        {
            float D = m == 0x20000000u ? E9fb0(ref foreL, p) : m == 0x40000000u ? E9fb0(ref foreR, p) : Mathf.Min(E9fb0(ref foreR, p), E9fb0(ref foreL, p));
            float g = 1f; if (D < j.hr1 * j.hr1) g = D <= j.hr0 * j.hr0 ? 0f : (Mathf.Sqrt(D) - j.hr0) / (j.hr1 - j.hr0);
            f = Mathf.Min(g, j.h284);
        }
        if (f < 1f)
        {
            if ((w & (a.x > 0f ? 1u : 2u)) != 0) a.x *= f;
            if ((w & (a.y > 0f ? 4u : 8u)) != 0) a.y *= f;
            if ((w & (a.z > 0f ? 0x10u : 0x20u)) != 0) a.z *= f;
        }
        if (j.up != null) j.up.h284 = f;
    }

    // ---- Cuff (type 3, PhysicsUnitCuff: f9600 / f98f0 build, fa2b0 -> f9d70 / f99a0 before the cloth step f81f0) ----
    // B1 = bone at rec+0x120, B2 = rec+0x128; K_i = (strand i's depth-1 particle frame at build) x B1(build)^-1; each step
    // q = (a, 0, 0) x B2, l = q x B1^-1 (side 0: z negated, side 1: x, y negated), a1 = atan2(l.z, l.x), a2 = atan2(l.y,
    // hypot(l.z, l.x)); the root bone of strand i gets the rotation of K_i x RotY(a1 k1) x RotZ(a2 k2) x B1 (k1 = block[a1 < 0
    // ? 0 : 1], k2 = block[a2 < 0 ? 2 : 3]), its translation kept.
    class CuffU { public string name; public Transform b1, b2; public float a; public int side; public float[][] blk; public Transform[] roots; public Matrix4x4[] K; }
    readonly List<CuffU> cuffs = new List<CuffU>();
    // ---- ChainAv2 (type 8; spec_b C: f1930 build, f15b0 bind, f0d00 / f0b80 / f0fd0 step) ----
    // The strand lists triples (side-1 bone, side-2 bone, own bone); the own bone of triple k >= 1 is an Av2 particle: Q = w A +
    // (1 - w) B (A, B = this step's side bones of row k), Qp the same for row k - 1; frame F = RotX(-theta) x N_bind (theta = the
    // angle of Q off the node bone's X axis, in N_bind's local y / z), origin Q, turned the shortest way so the bind direction to
    // Qp points at Qp; pos = bind offset in F. No inertia, force or gain.
    class Av2 { public Joint A, B, C, D; public float w; public Transform N; public Matrix4x4 Nb; public Vector3 a, off; }
    static Vector3 Av2Pos(Joint x) { return x.sim && x.arc ? x.cur : WP(x.t, x.vi); }
    static Matrix4x4 Av2Frame(Av2 v, Matrix4x4 N, Vector3 Q, Vector3 Qp, bool turn)
    {
        Vector3 o = N.GetColumn(3), x = ((Vector3)N.GetColumn(0)).normalized;
        Vector3 d = Q - (o + x * Vector3.Dot(Q - o, x)), dl = v.Nb.inverse.MultiplyVector(d);   // +0x300: N_bind^-1 (rotation)
        float th = Mathf.Atan2(dl.y, dl.z);
        Matrix4x4 F = v.Nb * Matrix4x4.Rotate(Quaternion.AngleAxis(-th * Mathf.Rad2Deg, Vector3.right)); F.SetColumn(3, new Vector4(Q.x, Q.y, Q.z, 1f));
        if (turn)
        {   // e7c30: a onto b = normalize(Qp x F^-1), when a . b < 1
            Vector3 b = F.inverse.MultiplyPoint3x4(Qp).normalized;
            if (Vector3.Dot(v.a, b) < 1f && b.sqrMagnitude > 0.5f) F = F * Matrix4x4.Rotate(Quaternion.FromToRotation(v.a, b));
        }
        return F;
    }
    void Av2Step(Joint j)
    {
        var v = j.av2; Vector3 A = Av2Pos(v.A), B = Av2Pos(v.B), C = Av2Pos(v.C), D = Av2Pos(v.D);
        Vector3 Q = v.w * A + (1f - v.w) * B, Qp = v.w * C + (1f - v.w) * D;
        j.prev = j.p0 = j.cur; j.avel = Vector3.zero;
        Vector3 p = Av2Frame(v, WM(v.N) * Mc, Q, Qp, true).MultiplyPoint3x4(v.off);
        Vector3 Pu = j.up.sim ? XrPos(j.up, j.u) : WP(j.up.t, j.vu);
        if (j.coll != null && j.coll.Length > 0)
        {
            j.cColl = null; j.cPrio = -128; j.cTri = -1;   // f0d00: +0x1a0 = 0, +0x1c4 = -1, +0x1c8 = -128, then one f6e40 pass, +0x1d4 &= +0x1a0
            Efd10(j, ref p, Pu, false);   // f6e40 (Ghidra dropped its prev argument; spec_b C reads it as none: GenHit here takes the parent as prev)
            float dl = Vector3.Distance(p, Pu); if (dl < j.lenMin) j.lenMin = dl;
        }
        j.cur = p;
        j.rigid = ArcRigid(j.up) * j.relBind;   // ede90 (aim at the parent), as ArcStepOne ends
        Vector3 b0 = j.rigid * j.backLocal, bb = Pu - p;
        j.frame = b0.sqrMagnitude > 1e-12f && bb.sqrMagnitude > 1e-12f ? Quaternion.FromToRotation(b0, bb) * j.rigid : j.rigid;
    }
    void BuildAv2(List<Unit> units, Dictionary<string, Transform> byName, System.Text.StringBuilder sb)
    {
        var byT = new Dictionary<Transform, Joint>(); foreach (var j in joints) if (!byT.ContainsKey(j.t)) byT[j.t] = j;   // the first joint of a bone (DblChain extra particles come after)
        foreach (var u in units)
        {
            if ((u.type & 0xffffff) != 8 || u.bones == null) continue;
            foreach (var s in u.strands)
            {
                int made = 0;
                for (int k = 1; 3 * k + 2 < s.Length; k++)
                {
                    Transform tA, tB, tC, tD, tJ; Joint jA, jB, jC, jD, J; float[] P;
                    if (!byName.TryGetValue(s[3 * k], out tA) || !byName.TryGetValue(s[3 * k + 1], out tB) || !byName.TryGetValue(s[3 * k - 3], out tC) || !byName.TryGetValue(s[3 * k - 2], out tD)
                        || !byName.TryGetValue(s[3 * k + 2], out tJ)) continue;
                    if (!byT.TryGetValue(tA, out jA) || !byT.TryGetValue(tB, out jB) || !byT.TryGetValue(tC, out jC) || !byT.TryGetValue(tD, out jD) || !byT.TryGetValue(tJ, out J)) continue;
                    if (!J.sim || !J.arc || !u.bones.TryGetValue(tJ.name, out P) || P.Length < 17) continue;
                    int nd = (int)P[16]; Transform N; if (nd < 0 || nd >= GainNodes.Length || !byName.TryGetValue(GainNodes[nd], out N)) continue;
                    var v = new Av2 { A = jA, B = jB, C = jC, D = jD, w = P[0], N = N };
                    var Nb = N.localToWorldMatrix * Mc; Nb.SetColumn(3, new Vector4(0f, 0f, 0f, 1f)); v.Nb = Nb;   // +0x2c0: rotation at build, translation 0
                    Vector3 Q = v.w * tA.position + (1f - v.w) * tB.position, Qp = v.w * tC.position + (1f - v.w) * tD.position;
                    v.a = Vector3.forward; var Fb = Av2Frame(v, N.localToWorldMatrix * Mc, Q, Qp, false);   // F_bind (the turn is the identity at bind by construction)
                    v.a = Fb.inverse.MultiplyPoint3x4(Qp).normalized; v.off = Fb.inverse.MultiplyPoint3x4(tJ.position);   // +0x380, +0x340
                    J.av2 = v; J.u = u; J.sOn = false; made++;
                }
                if (made > 0) sb.Append("\n  " + u.name + ": " + made + " Av2 particles (owner unit before: rows' cloth unit)");
            }
        }
    }
    void PortBBuild(List<Unit> units, Dictionary<string, Transform> byName, int member)
    {
        var sa = new System.Text.StringBuilder(); BuildAv2(units, byName, sa); if (sa.Length > 0) Debug.Log("[ARCAV2] member " + member + ":" + sa);
        var sb = new System.Text.StringBuilder();
        foreach (var u in units)
        {
            if ((u.type & 0xffffff) != 3 || u.cuff == null) continue;
            var d = u.cuff; Transform b1, b2;
            int side = System.Convert.ToInt32(d["side"]);
            if (side > 1) { sb.Append("\n  " + u.name + ": side " + side + " (f9d70's second branch, not in the data): not driven"); continue; }   // spec_b E: side 0 / 1 in all 72 units
            if (!byName.TryGetValue((string)d["bone1"], out b1) || !byName.TryGetValue((string)d["bone2"], out b2)) { sb.Append("\n  " + u.name + ": B1 / B2 not in the .arch: not driven (f9d70 returns)"); continue; }
            var blocks = ((List<object>)d["blocks"]).Select(x => ((List<object>)x).Select(Fo).ToArray()).ToArray();
            var cu = new CuffU { name = u.name, b1 = b1, b2 = b2, a = Fo(d["a"]), side = side };
            var roots = new List<Transform>(); var K = new List<Matrix4x4>(); var bl = new List<float[]>(); float maxDev = 0f;
            Matrix4x4 B1i = (b1.localToWorldMatrix * Mc).inverse;
            for (int i = 0; i < u.strands.Count && i < blocks.Length; i++)
            {
                var s = u.strands[i]; Transform r, d1;
                if (s.Length < 2 || !byName.TryGetValue(s[0], out r) || !byName.TryGetValue(s[1], out d1)) continue;
                var j = joints.FirstOrDefault(x => x.t == r);
                if (j == null || j.sim || j.child == null) continue;   // only a pinned root whose chain steps here
                roots.Add(r); bl.Add(blocks[i]);
                var k = B1i * (d1.localToWorldMatrix * Mc); K.Add(k);   // row D1 x B1^-1 = column B1_u^-1 D1_u
                Quaternion at0 = (b1.localToWorldMatrix * Mc * k * McInv).rotation;   // a1 = a2 = 0
                maxDev = Mathf.Max(maxDev, Quaternion.Angle(at0, r.rotation));
            }
            if (roots.Count == 0) continue;
            cu.roots = roots.ToArray(); cu.K = K.ToArray(); cu.blk = bl.ToArray(); cuffs.Add(cu);
            sb.Append(string.Format(System.Globalization.CultureInfo.InvariantCulture, "\n  {0}: B1 {1}, B2 {2}, a {3:F3}, side {4}, {5} roots (K x B1 at a1 = a2 = 0 vs the root's bind: max {6:F2} deg)", u.name, b1.name, b2.name, cu.a, side, roots.Count, maxDev));
        }
        if (cuffs.Count > 0 || sb.Length > 0) Debug.Log("[ARCCUFF] member " + member + ": " + cuffs.Count + " cuff units driven" + sb);
    }
    void DriveCuffs()
    {
        foreach (var c in cuffs)
        {
            Matrix4x4 B = WM(c.b1) * Mc, C = WM(c.b2) * Mc;
            Vector3 l = B.inverse.MultiplyPoint3x4(C.MultiplyPoint3x4(new Vector3(c.a, 0f, 0f)));
            if (c.side == 0) l.z = -l.z; else { l.x = -l.x; l.y = -l.y; }
            float a1 = Mathf.Atan2(l.z, l.x), a2 = Mathf.Atan2(l.y, Mathf.Sqrt(l.z * l.z + l.x * l.x));
            for (int i = 0; i < c.roots.Length; i++)
            {
                var k = c.blk[i]; float r1 = a1 * (a1 < 0f ? k[0] : k[1]), r2 = a2 * (a2 < 0f ? k[2] : k[3]);
                // row K RotY(r1) RotZ(r2) B1 = column B1_u Rz(r2) Ry(r1) K_u (spec_a 1: the row RotY / RotZ act as the right-hand Ry / Rz)
                Matrix4x4 R = B * Matrix4x4.Rotate(Quaternion.AngleAxis(r2 * Mathf.Rad2Deg, Vector3.forward)) * Matrix4x4.Rotate(Quaternion.AngleAxis(r1 * Mathf.Rad2Deg, Vector3.up)) * c.K[i];
                SetWR(c.roots[i], (R * McInv).rotation);
            }
        }
    }

    // ---- load ----
    static void PortBRec(Coll c, Dictionary<string, object> d)
    {
        System.Func<object, long> I = v => System.Convert.ToInt64(v, System.Globalization.CultureInfo.InvariantCulture);
        if (d.ContainsKey("id")) c.id = (int)I(d["id"]);
        if (d.ContainsKey("code")) c.code = (int)I(d["code"]);
    }
    void PortBHoop(Coll c, string cls, List<string> bones, Dictionary<string, object> pr, System.Func<string, Transform> B)
    {
        if (c.kind != 1) return;
        if (cls == "UpperArm" && (c.code == 21 || c.code == 22))
        {   // d84e0: side +0x158 (code 21 Left), lift1 / lift2 (+0x164 / +0x174), aim bone +0x138 (bones[2])
            if (!TrkBones()) return;
            c.side = c.code == 21 ? 0 : 1; needTrk = true; trkOk = true;
            if (pr.ContainsKey("lift")) { var l = (List<object>)pr["lift"]; c.lift1 = Fo(l[0]); c.lift2 = Fo(l[1]); }
            c.aim = bones.Count > 2 ? B(bones[2]) : null;
        }
        else if (cls == "LegLinkedHoop" && pr.ContainsKey("leg_link") && bones.Count > 2)
        {   // d8a60 / d8b70: thighs (a missing one disables the collider), L0..L4 (L3 / L4 deg -> rad), K = (-cone - L1) 0.017453294 1.67
            c.leg = new[] { B(bones[1]), B(bones[2]) };
            if (c.leg[0] == null || c.leg[1] == null) { c.kind = 0; c.leg = null; return; }
            c.LL = ((List<object>)pr["leg_link"]).Select(Fo).ToArray();
            if (c.LL.Length < 5) { c.leg = null; return; }
            c.LL[3] *= Mathf.Deg2Rad; c.LL[4] *= Mathf.Deg2Rad;
            c.K = (-Fo(pr["cone_deg"]) - c.LL[1]) * 0.017453294f * 1.67f; c.LG = new Matrix4x4[2];
        }
    }
    bool BuildFlat3S(Coll c, Dictionary<string, object> pr, List<string> bones, List<object> offs, System.Func<string, Transform> B)
    {
        if (c.code != 0x401 && c.code != 0x402 || !TrkBones()) return false;
        var nbI = ((List<object>)pr["node_bone"]).Select(x => System.Convert.ToInt32(x)).ToArray();
        c.gb = nbI.Select(i => i >= 0 && i < bones.Count ? B(bones[i]) : null).ToArray(); c.gl = offs.Select(V3).ToArray();
        var tl = ((List<object>)pr["tris"]).SelectMany(t => ((List<object>)t).Select(x => System.Convert.ToInt32(x))).ToList();
        if (c.gb.Length != 4 || c.gl.Length != 4 || c.gb.Any(t => t == null) || tl.Any(i => i >= 4)) return false;   // mesh flags 1: 3 bones, 4 nodes (all 78 in the data)
        c.gt = GTris(tl); c.gw = new Vector3[4]; c.f3s = true; needTrk = true; trkOk = true;
        return c.gt.Length > 0;
    }
    static readonly int[] ShTris = { 0, 2, 1, 0, 5, 6, 2, 3, 1, 6, 5, 7, 2, 4, 3, 6, 7, 8 };   // table bc56b0
    static readonly int[] B2Tris = { 7, 3, 0, 8, 0, 1, 9, 4, 3, 7, 0, 8, 7, 9, 3, 6, 0, 3, 6, 10, 0, 6, 3, 11, 0, 10, 1, 3, 4, 11, 10, 2, 1, 11, 4, 5, 1, 2, 8, 4, 9, 5,
        6, 11, 10, 10, 11, 14, 10, 12, 2, 11, 5, 13, 10, 14, 12, 11, 13, 14, 8, 2, 12, 9, 13, 5 };   // bc5400 (15 nodes); bc5370: the first 14, then (8,2,10) (9,11,5)
    bool BuildBody(Coll c, string cls, Dictionary<string, object> pr, System.Func<string, Transform> B)
    {
        c.tp = ((List<object>)pr["raw"]).Select(Fo).ToArray(); if (c.tp.Length < (cls == "Shoulders" ? 20 : 23)) return false;
        c.tb = new[] { "Bip001_Spine1", "Bip001_Neck", "Bip001_Head", "Bip001_Hips", "Bip001_LeftArm", "Bip001_LeftForeArm", "Bip001_LeftHand",
            "Bip001_RightArm", "Bip001_RightForeArm", "Bip001_RightHand" }.Select(B).ToArray();
        if (c.tb.Any(t => t == null)) return false;
        RM S = ABone(c.tb[0]);   // +0x16c: |elbow - shoulder| in Spine1-local, at build (e8810), as BuildTorso
        c.tL = new[] { (S.L(Mx(c.tb[5].position)) - S.L(Mx(c.tb[4].position))).magnitude, (S.L(Mx(c.tb[8].position)) - S.L(Mx(c.tb[7].position))).magnitude };
        var p = c.tp; List<int> tl;
        if (cls == "Shoulders")
        {   // df8c0 node locals (only 0, 1, 4, 5, 8 are used as loaded; 2, 3, 6, 7 come from e78c0 / de6e0 each frame)
            c.tl = new[] { new Vector3(p[1], p[0], 0f), new Vector3(p[3], p[4], -p[2]), new Vector3(p[6], p[7], -p[5]), new Vector3(p[9], p[10], p[8]), new Vector3(p[19], -p[17], p[18]),
                new Vector3(p[3], p[4], p[2]), new Vector3(p[6], p[7], p[5]), new Vector3(p[9], p[10], -p[8]), new Vector3(p[19], p[17], p[18]) };
            c.gw = new Vector3[9]; tl = ShTris.ToList();
        }
        else
        {   // ddd80 / de220: bones table Spine, Spine1, Head, Hips; ref bone Hips (0x300) / Spine (0x301); p19 > 0 || p20 > 0: 15 nodes
            if (c.code != 0x300 && c.code != 0x301) return false;
            c.b2 = new[] { B("Bip001_Spine"), c.tb[0], c.tb[2], c.tb[3] }; if (c.b2[0] == null) return false;
            bool big = p[19] > 0f || p[20] > 0f; int nn = big ? 15 : 12;
            c.tl = new[] { new Vector3(p[8], p[9], p[7]), new Vector3(p[11], p[12], -p[10]), new Vector3(p[14], p[15], p[13]), new Vector3(p[8], p[9], -p[7]), new Vector3(p[11], p[12], p[10]),
                new Vector3(p[14], p[15], -p[13]), new Vector3(0f, -p[0], 0f), new Vector3(p[22], -p[21], 0f), Vector3.zero, Vector3.zero, Vector3.zero, Vector3.zero, Vector3.zero, Vector3.zero, new Vector3(p[20], -p[19], 0f) };
            c.gw = new Vector3[nn];
            tl = big ? B2Tris.ToList() : B2Tris.Take(14 * 3).Concat(new[] { 8, 2, 10, 9, 11, 5 }).ToList();
        }
        c.gt = GTris(tl); c.cls = cls;
        return c.gt.Length > 0;
    }
    void PortBLinked(int member)
    {
        int moved = collReordered;   // counted in LinkJoints
        foreach (var j in joints)
        {
            if (!j.sim || j.coll == null) continue;
            foreach (var c in j.coll) c.used = true;
        }
        var pb = colls.Where(c => c.side >= 0 || c.leg != null || c.f3s || c.cls == "Shoulders" || c.cls == "Back2").ToList();
        Debug.Log("[ARCPORTB] member " + member + ": " + pb.Count(c => c.side >= 0) + " UpperArm on trackers, " + pb.Count(c => c.leg != null) + " LegLinkedHoop, "
            + pb.Count(c => c.f3s) + " Flat3S, " + pb.Count(c => c.cls == "Shoulders") + " Shoulders, " + pb.Count(c => c.cls == "Back2") + " Back2 ("
            + pb.Count(c => c.cls == "Back2" && c.used) + " linked); " + joints.Count(j => j.arc && j.hw < 0) + " joints with the hand limit; " + moved + " joints' colliders reordered by id");
    }

    // ---- per frame ----
    bool PortBFrame(Coll c)   // true: handled here (CollPass0's mesh loop)
    {
        if (c.kind == 12 && c.f3s) { if (trkOk) Flat3SFrame(c); return true; }
        if (c.kind == 11 && c.cls == "Shoulders") { if (c.used) ShouldersFrame(c); return true; }
        if (c.kind == 11 && c.cls == "Back2") { if (c.used) Back2Frame(c); return true; }
        return false;
    }
    // d8600 (spec_a 3.2): tracker frame, offset in it (cbb30), lift1 / lift2 along its local Y, aim (e8130 fold 0, origin kept), shape
    bool UpperArmFrame(Coll c)
    {
        if (!trkOk) return false;
        ArmTrk T = trk[c.side]; RM F = T.F; F.o = T.F.P(c.off);
        float s = c.side == 0 ? T.az : (T.az > 0f ? Mathf.PI - T.az : -(T.az + Mathf.PI));
        if (c.lift1 != 0f && Mathf.Abs(T.el) < 0.78539824f && Mathf.Abs(s) < 0.78539824f)
            F.o += Mathf.Cos(2f * Mathf.Abs(T.el)) * Mathf.Cos(2f * Mathf.Abs(s)) * c.lift1 * F.b;
        if (c.lift2 != 0f && Mathf.Abs(T.el) < 0.39269912f)
        {
            float u = Mathf.Abs(s - 2.2689283f), g = u < 0.39269912f ? Mathf.Cos(4f * u) : 0f; g = Mathf.Max(g, elbow658);
            if (g > 0f) F.o += g * Mathf.Cos(4f * Mathf.Abs(T.el)) * c.lift2 * F.b;
        }
        if (c.aim != null) { Vector3 o = F.o; F = E8130(ABone(pbSp1), o, Mx(WP(c.aim)), false, 0f).F; F.o = o; }
        c.W = Cols(Mx(F.a), Mx(F.b), Mx(F.c), Mx(F.o)) * c.rot * c.scale; c.Wi = c.W.inverse;
        return true;
    }
    // d8c50 (spec_a 4.2): per thigh, G = Hips turned by the thigh's direction in the hoop frame (d5e00), offset, shape; +0x198
    void LegLinkFrame(Coll c)
    {
        Matrix4x4 H = WM(c.bone) * Mc;
        for (int i = 0; i < 2; i++)
        {
            Vector3 d = c.Wi.MultiplyVector(-(Vector3)(WM(c.leg[i]) * Mc).GetColumn(0));
            float th = Mathf.Atan2(d.y, d.x); if (c.K > 0f && Mathf.Abs(th) < c.K) { float r = Mathf.Abs(th) / c.K; th *= r * r; }
            Matrix4x4 G = H * Matrix4x4.Rotate(Quaternion.AngleAxis(th * c.LL[1] * Mathf.Rad2Deg, Vector3.forward));
            if (c.LL[2] != 0f) G = G * Matrix4x4.Rotate(Quaternion.AngleAxis(Mathf.Atan2(-d.z, 1f) * c.LL[2] * Mathf.Rad2Deg, Vector3.up));
            c.LG[i] = G * Matrix4x4.Translate(c.off) * c.rot * c.scale;   // 0 Left (+0x1d8), 1 Right (+0x218)
        }
        c.L198 = (c.W * Matrix4x4.Scale(new Vector3(1f, c.a, c.a))).inverse;
    }
    static Matrix4x4 Blend4(Matrix4x4 A, Matrix4x4 B, float t)   // d5640: element-wise A (1 - t) + B t, no re-orthonormalisation
    {
        float s = 1f - t; var M = new Matrix4x4();
        for (int i = 0; i < 16; i++) M[i] = A[i] * s + B[i] * t;
        return M;
    }
    // d9320 -> d9080: the frame for this point (near / far thigh frame by the side, faded to F away from the hoop), then the hoop test
    static bool LegHoop(Coll c, ref Vector3 p, ref Vector3 side)
    {
        Vector3 q = c.Wi.MultiplyPoint3x4(p); var L = c.LL; Matrix4x4 near, far, M; float phi;
        if (q.z <= 0f) { phi = Mathf.Atan2(-q.z, q.y); near = c.LG[1]; far = c.LG[0]; } else { phi = Mathf.Atan2(q.z, q.y); near = c.LG[0]; far = c.LG[1]; }
        if (phi >= L[3] && phi >= L[4]) return HoopCore(c, c.W, c.Wi, ref p, ref side);
        if (phi >= L[3]) M = Blend4(near, c.W, (phi - L[3]) / (L[4] - L[3]));
        else M = Blend4(far, near, 0.5f + 0.5f * phi / L[3]);
        // DEEP audit 3.6 (checked 12-08, agents_1208/hair.md item 5): phi / L[3] above is never a 0 / 0: phi >= 0 (atan2 of |z|), so
        // with L[3] = 0 the first test already holds and that branch is not reached. (sqrt(r2) - 1) / (L[0] - 1) is -inf at
        // L[0] = 1 and blends M into infinities; no record has it (leg_link L0 1.5..6.0 over 63 LegLinkedHoops, q4.py), so this
        // guard changes no exported outfit
        float r2 = c.L198.MultiplyPoint3x4(p).sqrMagnitude;
        if (r2 < L[0] * L[0] && L[0] > 1f) M = Blend4(c.W, M, (Mathf.Sqrt(r2) - 1f) / (L[0] - 1f));
        return HoopCore(c, M, M.inverse, ref p, ref side);
    }
    static bool HoopCore(Coll c, Matrix4x4 W, Matrix4x4 Wi, ref Vector3 p, ref Vector3 side)   // CollOne case 1 on a given frame
    {
        Vector3 q = Wi.MultiplyPoint3x4(p); float xc = Mathf.Clamp(q.x, c.xmin, c.xmax), r = Mathf.Max(0f, c.a + xc * c.tanc);
        bool mid = q.x > c.xmin && q.x < c.xmax;
        Vector3 ctr = new Vector3(mid ? q.x : xc, 0f, 0f), d = q - ctr; float m = d.magnitude;
        if (c.inside) { if (m <= r || m < 1e-7f) return false; p = W.MultiplyPoint3x4(ctr + d / m * r); return true; }
        if (m >= r) { side = d / Mathf.Max(m, 1e-7f); return false; }
        Vector3 s = HoopSide ? (mid ? new Vector3(0f, side.y, side.z) : side) : Vector3.zero;   // d6a10: no side memory (ArcSwing.HoopSide)
        if (ConeProj && mid) { p = W.MultiplyPoint3x4(ConeOut(q.x, m, r, OutOf(d, r, s) / r, c.a, c.tanc, c.k5)); return true; }   // d9320 -> d6a10 middle section (rootpush.md)
        p = W.MultiplyPoint3x4(ctr + OutOf(d, r, s)); return true;
    }
    // e03f0 (spec_c 1.4, trace-checked in spec_d 1.2): nodes 0..2 on their bones (1 / 2 z blended by the unfolded elevation),
    // node 3 from the tracker, pushed in-plane by L3.x, then the wrong-side / 15..60 deg blend to node 0 mirrored
    void Flat3SFrame(Coll c)
    {
        bool lf = c.code == 0x401; ArmTrk T = trk[lf ? 0 : 1]; float e = T.el;
        RM B0 = ABone(c.gb[0]), B1 = ABone(c.gb[1]), B2 = ABone(c.gb[2]); Vector3 l0 = c.gl[0], l1 = c.gl[1], l2 = c.gl[2], l3 = c.gl[3];
        Vector3 W0 = B0.P(l0), W1, W2;
        if (e > 0f)
        {
            float t = e < 1.0471977f ? e * 0.95492953f : 1f;
            if (lf) { W1 = B1.P(new Vector3(l1.x, l1.y, (1f - t) * l1.z + t * l2.z)); W2 = B2.P(l2); }
            else { W1 = B1.P(l1); W2 = B2.P(new Vector3(l2.x, l2.y, (1f - t) * l2.z + t * l1.z)); }
        }
        else { W1 = B1.P(l1); W2 = B2.P(l2); }
        Vector3 Q = Mx(WP(c.gb[3])) + T.F.V(new Vector3(0f, l3.y, l3.z));
        Vector3 S = lf ? W1 : W2, O = lf ? W2 : W1, u = Nz(O - Q), v = Nz(S - O);
        Q += l3.x * Vector3.Cross(Vector3.Cross(v, u), u);
        Vector3 n = Nz(O - W0), m = Vector3.Cross(v, n); float sd = Vector3.Dot(m, Q) - Vector3.Dot(m, S);
        bool wrong = lf ? sd < 0f : sd >= 0f;
        if (wrong || e > 0.26179942f)
        {
            Vector3 Fb = B0.P(new Vector3(l0.x, l0.y, -l0.z));
            if (!wrong && e <= 1.0471977f) { float t = (e - 0.26179942f) * 1.2732394f; Q = Q * (1f - t) + Fb * t; } else Q = Fb;
        }
        c.gw[0] = Mx(W0); c.gw[1] = Mx(W1); c.gw[2] = Mx(W2); c.gw[3] = Mx(Q);
        GenTris(c);
    }
    // de6e0 with a given low / high point pair (Shoulders: e78c0, the same pair for both sides)
    static void De6e0P(Vector3 aLo, Vector3 bLo, Vector3 aHi, Vector3 bHi, float el, out Vector3 a, out Vector3 b)
    {
        if (el > 0.52359885f) { a = aHi; b = bHi; return; }
        if (el > -0.52359885f) { float t = (el + 0.52359885f) / 1.0471977f; a = (aHi - aLo) * t + aLo; b = (bHi - bLo) * t + bLo; return; }
        a = aLo; b = bLo;
    }
    void ShouldersFrame(Coll c)   // dfa80
    {
        if (c.tw == null) { c.tw = new Vector3[17]; c.tarm = new ArmS[2]; c.twts = new float[2]; }
        var p = c.tp; var A = c.tarm; A[0] = ArmState(c, 0); A[1] = ArmState(c, 1); var W = c.tw;
        Vector3 aLo = new Vector3(p[6], p[7], -p[5]), bLo = new Vector3(p[9], p[10], -p[8]), aHi = new Vector3(p[12], p[13], -p[11]), bHi = new Vector3(p[15], p[16], -p[14]), a0, b0, a1, b1;
        De6e0P(aLo, bLo, aHi, bHi, A[0].el, out a0, out b0); De6e0P(aLo, bLo, aHi, bHi, A[1].el, out a1, out b1);
        W[0] = ABone(c.tb[0]).P(c.tl[0]); W[1] = A[1].M0.P(c.tl[1]); W[2] = A[1].M3.P(a1); W[3] = A[1].M3.P(new Vector3(b1.x, b1.y, -b1.z)); W[4] = A[1].M2.P(c.tl[4]);
        W[5] = A[0].M0.P(c.tl[5]); W[6] = A[0].M3.P(new Vector3(a0.x, a0.y, -a0.z)); W[7] = A[0].M3.P(b0); W[8] = A[0].M2.P(c.tl[8]);
        for (int k = 0; k < c.gw.Length; k++) c.gw[k] = Mx(W[k]);
        GenTris(c);
    }
    // dd280: node 10 / 11 start (x, y, z) in the ref bone's local, eased to the elbow node and the hand (Back's dc390 with fixed
    // thresholds); wts[s] = the side weight (+0xec / +0xf0). Line by line from fn/dd280.c.
    static void Dd280(Coll c, ArmS[] A, RM R, Vector3[] W, float[] wts, int s, ref float z, ref float y, ref float x)
    {
        var p = c.tp; wts[s] = 0f; float f15 = 0f, f11 = 0.5f, v = A[s].q.z;
        bool b7 = s == 0 ? 0f < v : v < 0f;
        if (!b7 && v != 0f) z = (Dv(Mathf.Abs(v), A[s].L) * 0.5f + 1f) * z;
        Vector3 e = R.L(W[s == 0 ? 2 : 5]); float f12 = e.x, f10 = e.y;
        if (f12 < 0.3f)
        {
            float f9 = e.z * 0.75f, f13 = z;
            b7 = s == 0 ? f13 < f9 : f9 < f13;
            if (b7 || f13 == f9) f11 = f10;
            else
            {
                b7 = s == 0 ? f9 < 0f : 0f < f9; f15 = 1f;
                if (b7 || f9 == 0f) wts[s] = 1f;
                else { f15 = 1f - Mathf.Abs(f9) / Mathf.Abs(f13); f11 = Mathf.Abs(f9) / Mathf.Abs(f13) * 0.5f + 0.5f; wts[s] = f15; }
                f9 = f13 * (1f - f11) + f11 * f9;
                f11 = (1f - f11) * y + f11 * f10;
            }
            float f14 = y;
            if (f10 < f14 + 0.1f)
            {
                float f8 = 1f; if (f14 < f10) f8 = 1f - (f10 - f14) * 10f;
                if (0.20000002f < f12) f8 *= (0.3f - f12) * 10f;
                f15 *= f8; wts[s] = f15;
                z = f13 * (1f - f8) + f8 * f9; y = f14 * (1f - f8) + f8 * f11;
            }
        }
        Vector3 Q = R.L(Mx(WP(c.tb[6 + 3 * s])) - p[13] * R.b); float qx = Q.x, qy = Q.y, qz = Q.z;   // char +0x784: the hand; (0, -p13, 0) in the ref rows
        if (qx < 0.2f && qy < y + 0.1f)
        {
            float y9 = y, z14 = z, lim; if (s == 0) { lim = z14 + 0.1f; b7 = lim < qz; } else { lim = z14 - 0.1f; b7 = qz < lim; }
            if (!b7 && lim != qz)
            {
                float k12 = 0f, ky = qy;
                if (y9 < qy) { k12 = (qy - y9) * 10f; if (0.1f < qx) { float t = (0.2f - qx) * 10f; k12 = t * k12 + (1f - t); } ky = y9; }
                b7 = s == 0 ? z14 < qz : qz < z14;
                if (b7)
                {
                    float f = Mathf.Abs(qz - z14) * 10f; if (f <= k12) f = k12;
                    float g = 1f - f; if (f15 < g) wts[s] = g;
                    y = g * ky + y9 * f; x = f * x + g * qx;
                }
                else if (k12 <= 0f) { y = ky; z = qz; wts[s] = 1f; x = qx; }
                else
                {
                    if (wts[s] <= k12 && k12 != wts[s]) wts[s] = k12;
                    float g = 1f - k12; y = ky * g + y9 * k12; z = qz * g + z14 * k12; x = k12 * x + g * qx;
                }
            }
        }
    }
    void Back2Frame(Coll c)   // dd860 for node indices 0..n-1 in order (d99b0)
    {
        if (c.tw == null) { c.tw = new Vector3[17]; c.tarm = new ArmS[2]; c.twts = new float[2]; }
        var p = c.tp; var A = c.tarm; A[0] = ArmState(c, 0); A[1] = ArmState(c, 1); var W = c.tw; var wts = c.twts;
        RM R = ABone(c.code == 0x300 ? c.b2[3] : c.b2[0]);
        // case 0: nodes 2 / 5 with the plain locals, dd280 per side, larger z -> node 10, smaller -> 11 (x ref bone), node 0
        W[2] = A[0].M2.P(new Vector3(p[15], -p[13], p[14])); W[5] = A[1].M2.P(new Vector3(p[15], p[13], p[14]));
        float z0 = p[17], y0 = -p[16], x0 = p[18], z1 = -p[17], y1 = -p[16], x1 = p[18];
        Dd280(c, A, R, W, wts, 0, ref z0, ref y0, ref x0); Dd280(c, A, R, W, wts, 1, ref z1, ref y1, ref x1);
        bool s0big = z1 <= z0;
        W[10] = R.P(s0big ? new Vector3(x0, y0, z0) : new Vector3(x1, y1, z1)); W[11] = R.P(s0big ? new Vector3(x1, y1, z1) : new Vector3(x0, y0, z0));
        W[0] = A[0].M1.P(c.tl[0]);   // dc230 0: arm0 M1 (0x6a0)
        W[1] = A[0].M3.P(c.tl[1]);   // dc230 1: arm0 M3 (0x6e0)
        for (int s = 0; s < 2; s++)   // cases 2 / 5: db1b0 (a = p14, b = p15, c = p13, w = +0xec / +0xf0), as Back
        {
            float a = p[14], b = p[15], cc = p[13], v = A[s].q.z, L = A[s].L, w = wts[s];
            if (s == 0 ? v > 0f : v < 0f) cc *= 1f - Dv(Mathf.Abs(v), L);
            if (A[s].e > 0f && w < 1f) { float k = Dv(L + A[s].e, L), w1 = 1f - w; a = (A[s].e + a) * w1 + a * w; b = w1 * b * k + b * w; cc = w1 * cc * k + cc * w; }
            if (s == 0) { W[2] = A[0].M2.P(new Vector3(b, -cc, a)); W[3] = A[1].M1.P(c.tl[3]); W[4] = A[1].M3.P(c.tl[4]); }   // dc230 3 / 4: arm1 M1 (0x814) / M3 (0x854)
            else W[5] = A[1].M2.P(new Vector3(b, cc, a));
        }
        {   // case 6: m = ((n0 + n3) / 2 + n10 + n11) / 3; in Spine1-local, never forward of y = -p0
            RM S = ABone(c.b2[1]); Vector3 m = ((W[0] + W[3]) * 0.5f + W[10] + W[11]) * 0.33333334f, ml = S.L(m);
            W[6] = -p[0] <= ml.y ? S.P(new Vector3(ml.x, -p[0], ml.z)) : m;
        }
        W[7] = ABone(c.b2[2]).P(c.tl[7]);   // Head (db040)
        float yh, y5; RM h80, h100, h140, x80, x100, x140; Tracker(c.tb[2], out yh, out h80, out h100, out h140); Tracker(c.tb[0], out y5, out x80, out x100, out x140);
        float yd = Wrap(yh - y5);
        for (int s = 0; s < 2; s++)   // cases 8 / 9: dbc20 with the x offset +0xb0 = 0
        {
            float u = A[s].q.y, r = p[1], hh = p[2], ph = p[3] * Mathf.Deg2Rad;
            if (u > 0f) { float t = Mathf.Min(5f * u, 1f); r = Mathf.Lerp(p[1], 0.8f, t); ph = Mathf.Lerp(p[3] * Mathf.Deg2Rad, 60f * Mathf.Deg2Rad, t); hh = Mathf.Lerp(p[2], 1.2f, t); }
            var l = new Vector3(s == 0 ? r * Mathf.Cos(ph) : -r * Mathf.Cos(ph), hh, r * Mathf.Sin(ph) - p[0]);
            RM F = s == 0 ? h100 : h140; float sc = F.a.magnitude;
            if ((s == 0 ? yd > 0f : yd < 0f) && sc > 0f) { RM t = Rows(F.a / sc, F.b / sc, F.c / sc, Vector3.zero) * QY(-yd); F = Scaled(t, sc, F.o); }
            W[8 + s] = F.P(l);
        }
        if (c.gw.Length > 12)
        {
            float yp; RM p80, p100, p140; Tracker(c.tb[3], out yp, out p80, out p100, out p140);
            for (int s = 0; s < 2; s++)   // cases 12 / 13: dc040 in the Hips tracker's yaw frame
            {
                float ang = p[6] * Mathf.Deg2Rad;
                W[12 + s] = p80.P(new Vector3(s == 0 ? p[4] * Mathf.Cos(ang) + p[17] : -p[17] - p[4] * Mathf.Cos(ang), p[5], p[4] * Mathf.Sin(ang) - p[16]));
            }
            W[14] = ABone(c.b2[3]).P(c.tl[14]);   // Hips (db040)
        }
        for (int k = 0; k < c.gw.Length; k++) c.gw[k] = Mx(W[k]);
        GenTris(c);
    }
}
