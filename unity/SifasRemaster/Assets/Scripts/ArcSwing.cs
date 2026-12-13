using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.Playables;

// Swing physics on an arcade outfit (ARC_PHYSICS.md): skirts, capes, ribbons and tails of ArcHd outfits, which otherwise
// stay at bind (rigid skirts, thighs through them in wide steps).
// - Data: <outfit dir>/phys.json (phys_export.py): the arcade's own dynamics units (dynamics_data_*.bin) with their strands
//   (bone names as in the .arch) and step parameters (inertia, decay, shape, gain, force).
// - Step: the arcade particle step (ArcStepOne, ll3.exe f0730 / f0320 / ec9d0), 60 Hz fixed tick, with the merged per-bone
//   P from phys.json "bones"; a strand ends at the first bone without that data. Root pre-passes Sleeve / Skirt2, the cloth
//   side terms, and the arcade's own colliders (coll.json, below).
// - Removed 2026-11-24 (stand-ins, not arcade; notes/audit_20261124/AUDIT.md 6, physwork/fixes_20261124.md): the GPU push and
//   vertex cloth (ArcPush.compute, -arcpush*, -arccloth*), and the old step with its cone / relative cone / -arcswinglimits
//   limits, measured leg skin capsules as colliders, hem rings, coat-over-skirt layers and mount follow velocity.
// Units under the arcade head are skipped when the SIFAS head is shown (their meshes are not built).
// -arcswing 0 turns it off; -arcswinglog logs cloth vertices inside the legs every 0.5 s (the measure in ARC_PHYSICS.md).
[DefaultExecutionOrder(-580)]   // after ArcHd (-590: arcade skeleton follows the posed SIFAS member), before SwingSim (-500)
public partial class ArcSwing : MonoBehaviour   // portB: the collider ports in ArcSwingPortB.cs
{
    class Unit { public string name; public int type, ord; public float inertia, decay, shape, gain, force; public List<string[]> strands = new List<string[]>(); public Dictionary<string, object> sleeve, skirt2, cloth;   // cloth: the Cloth record bytes (types 2, 3, 9, 0xc, 0x101; phys_export.py)
        public Dictionary<string, float[]> bones;
        public Dictionary<string, int> w68; public float r0 = -1f, r1 = -1f; public Dictionary<string, object> cuff; }   // portB: P+0x68 per bone as an integer (bones[14]; a float loses its bits), the unit hand radii (r0 / r1), the cuff record (type 3)
        // phys.json "bones": per bone the merged P (unit -> strand -> bone, eb880; phys_export.py pout)
    // One unit's root particle on a shared pinned root bone (f01c0 per unit): the unit's order, its first strand child under
    // the bone, the bone's f0730 flags in that unit, and (drawn pass) the bone table's rotation that unit's root takes
    class RootClaim { public int ord; public Joint child, shadow; public bool noAim, noWrite, rst; public Quaternion seenD; }   // shadow: the root's collision in this unit (f01c0 -> efe30 with this unit's mask)
    class Joint
    {
        public Transform t; public Joint up;          // up: the joint this one hangs from (its hierarchy parent)
        public Transform anchor;                       // the first ancestor ArcSwing does not turn (the pose between 60 Hz steps is carried in its frame)
        public Unit u; public float len; public bool sim;
        public bool ghost;                             // a DblChain (type 10) chain-B particle: stepped and blended, never written to its bone (Dbl)
        public Quaternion bindLocal; public Vector3 anim, cur, prev, fv, local, localPrev;   // local / localPrev: the last two steps' particle in the anchor's frame (drawn pose only)
        public Joint child;                            // first simulated child: this joint's bone aims at it
        // the arcade's colliders (coll.json): the ones this joint's unit links (merged per bone, eb880); per collider the side
        // it was last on (shape space; meshes: the sign in x); callow: how deep it may stay (the measured torso, kind 7)
        public Coll[] coll; public Vector3[] cside; public float[] callow; public bool torso, legU; public Vector3 rc1, rc2; public int rcN;   // legU: its unit links a Legs hull (kind 8) on some joint (-arcswingrecollide)
        public uint pmask; public Transform gnode;     // the arcade part mask (P+0x64, unit | strand | bone); the physics node of the gain term
        public Vector3 offLocal, backLocal; public Quaternion relBind, frame;   // bind offset in the parent's frame, the axis back to the parent, the bind turn from the parent; the frame now
        // the arcade particle (ARC_COLLISION.md 3d): merged P, length range, box limits in the parent particle's
        // axes (arcade: x along the bone), velocity, the rigid-chain frame (+0x50), the bone's bind local position (stretch)
        public bool arc; public float ain, adc, ash, agn, afo, lenMin, lenMin0, lenMax; public int lflags; public Vector3 lmin, lmax, lmin0, lmax0, avel, bindPos, frc; public Quaternion rigid;   // lmin0 / lmax0: the base bounds (+0x220.. / +0x22c..), lmin / lmax the live ones (+0x208.. / +0x214..)
        // the force frame P+0x00 and node (eec00 / ea780), P+0x18 (eeab0), w2 of its own node (P+0x80 byte 0) or the parent's (f0730),
        // the bind direction in the node's bind frame, the position at the start of the step (+0x11c), the drawn position
        public int afr, gi = -1; public float a18, w2, yawB; public bool aw2; public Vector3 bindDirN, p0, disp; public Quaternion nrotB; public Transform upNode;
        // the cloth units: the cloth particle's side terms (ConstraintPointWithSide, ARC_COLLISION.md 3e):
        // the row neighbours (+0x338 left, +0x340 right), the side velocity (+0x2c0) and its decay / near / far stiffness
        // (P+0x1c / 0x24 / 0x28), the side shape weight (P+0x20), the flagged ancestor (e79e0) and the elevation to it (+0x2d0,
        // bind +0x2cc), per side the bind distance, the anchor-ring distance, the near / far bounds and their slopes (f2310),
        // the row mode / blend / bind roll angle (f2750: +0x2d6, +0x2d8, +0x2dc)
        public Joint sL, sR, sAnc; public Vector3 sv; public float sDec, sShW, sNear, sFar, elev, elev0, sT, phi0; public int sMode = -1; public bool sFixed, sOn;
        public float[] sd0 = new float[2], sr = new float[2], sMin = new float[2], sMax = new float[2], sSlMin = new float[2], sSlMax = new float[2];
        // f1fb0 / f3c80 (coverage item 20): the strand level byte (+0x2d4), the side bits (+0x2d5: 1 the left neighbour, 2 the right
        // one has a lower level), the side terms on (P+0x20 > 0 and P+0x64 bit 29), the bind point in each neighbour's bind frame
        // (f2310 record +0, via the neighbour's +0x90) and the mode-3 blend (+0x2e0 = dL / (dL + dR))
        public int sLvl = 255, sSide; public bool sShOn; public Vector3[] sLoc = new Vector3[2]; public float sW;
        // f0730 / ede90 write-back: the frame written to the bone (+0xd0 after the re-aim at the child, flag 1), the flag bytes
        // that skip the re-aim (P+0x82, bit 4) and the write (bits 2 | 4 without 0x10: P+0x81 and P+0x82 set, P+0x84 not), and
        // the animated world rotation (an unwritten bone keeps its animated matrix)
        public Quaternion frameW, animRot, rigidD; public bool noAim, noWrite;   // rigidD: the rigid chain at draw time
        public Quaternion seenQ = Quaternion.identity;   // the parent frame (SeenFrame) of the last step (-arcswingposedump sq=, test aid)
        // a pinned root bone that strands of several units start from (RootClaim): those units in list order, and the bone
        // table's rotation now (tab, set at each unit's turn of the step); claim: this particle's own unit's claim on its root
        // tabP: the table's position of the bone now (a unit's root collision moves the point it writes); cr: the claimed root a
        // claim's shadow collides for
        public List<RootClaim> claims; public RootClaim claim; public Quaternion tab; public Vector3 tabP; public Joint cr;
        // spec_b B (db2f0 carry): the contact efd10 recorded at the end of the last step (collider, triangle, contact point in the
        // triangle frame, weight +0x1a8 = min(P+0x2c + collider +0x54, 1), -1: none), P+0x2c / 0x30 / 0x34; ground: contact id 31
        public Coll cColl; public int cTri, cPrio; public Vector3 cLoc; public ulong cEx, cHit; public Vector3 cN; public float cW = -1f, p2c = -1f, p30, p34; public bool cGround;
        // spec_d 2.5 (f01c0 -> efe30): a strand root with a collider mask: its colliders (id order), sides, the P+0x85..0x87 keep
        // bits (+0x204 0x8 / 0x80 / 0x800), the moved position this step
        // rL: rP in the root bone's frame at the step (RootDrawOn: the drawn root bone takes it on every drawn frame)
        // rst: P+0x88 (+0x1fc 0x80): f0730 -> ede90(.., child, 1) puts the drawn root back on its bone-table point
        // rD: the collided point's distance from the point the step started from; sq / sqS: the skin's stand-in for the drawn
        // bone and its local x scale this frame (RootSquash)
        // cpUp: the strand that holds this joint starts at a particle an earlier strand of the same unit steps
        public Coll[] rcoll; public Vector3[] rside; public int rlf, klf; public Vector3 rP, rL; public bool rMoved, rst, cpUp; public float rD; public Transform sq; public float sqS = 1f; public Unit ru; public List<Joint> xr; public Joint xo;   // ru: the unit whose turn runs the root step; xr: a foreign root's shadows, one per unit it roots (step.md item 3), xo: its owner
        // ec9d0 / ec7d0 (coverage item 8): the base angle offset vector +0x128 (arcade axes, world length) and its flags +0x1fc
        // 0x20 (set) / 0x40 (x term 0); the rigid-chain origin (+0x50 translation); P+2 ground offset +0x1dc (arcade m)
        public Vector3 aoffV, rigidP; public int aoffF; public float gOff;
        public Vector3 aBase; public bool aEv;   // the base angles +0x134..0x13c (deg) for ec7d0 (anim event 120, AngEv); aEv: a song event names this node
        public sbyte rollOn = -1; public bool rollUp; public Joint[] dk;   // perf: the cloth roll flags of the bone table (P+13 bit 28 clear; the flagged parent), looked up once
        public int vi = -1, va = -1, vu = -1;   // perf: the VPose cache index of t, anchor and up.t (-1: not cached; InitVPose)
        public Av2 av2;   // portB: a ChainAv2 particle (type 8, f15b0 / f0d00), stepped by Av2Step
        public int hw; public float hr0, hr1, h284 = 1f;   // portB, hand limit (ef450): merged P+0x68 (< 0: on), r0 / r1 (P+0x6c / 0x70), the factor +0x284 (1 at load, never reset)
        public float gQ8, gQc, gQ10 = float.MaxValue;   // the GenHit query (ec9d0 +0x254 / +0x258 / +0x25c): longest length, its square, the reach from the parent
    }
    // a leg capsule: its axis fitted to the leg skin (the arcade leg bone runs off-centre in the leg), kept in the bone's frame
    class Capsule { public Transform a; public Vector3 ea, eb; public float[] prof; public float t0, ts0; public float[] core; public string name; public KeyValuePair<SkinnedMeshRenderer, int>[] surf;
        public float Rad(float t) { float x = Mathf.Clamp(t * Bins - 0.5f, 0f, Bins - 1f); int i = Mathf.Min((int)x, Bins - 2); return Mathf.Lerp(prof[i], prof[i + 1], x - i); }
        public float Core(float t) { float x = Mathf.Clamp(t * Bins - 0.5f, 0f, Bins - 1f); int i = Mathf.Min((int)x, Bins - 2); return Mathf.Lerp(core[i], core[i + 1], x - i); }
        // ends in world space; Hold() caches them while one LateUpdate runs (the legs do not move inside it), Free() goes live again
        Vector3 hA, hB; bool held;
        public void Hold() { hA = a.TransformPoint(ea); hB = a.TransformPoint(eb); held = true; } public void Free() { held = false; }
        public Vector3 A { get { return held ? hA : a.TransformPoint(ea); } } public Vector3 B { get { return held ? hB : a.TransformPoint(eb); } } }

    // PhysicsUnitSleeve (unit type 9; ll3.exe ctor fa2d0, params fa8e0, per frame fb580 + faa00; phys.json "sleeve",
    // ARC_PHYSICS.md 2): before its strands step, the arcade turns each strand's root bone by the angles of a point on the
    // arm (x along the arm bone) seen from a frame bone (origin at the origin bone): elevation and azimuth, each times the
    // strand's own factors, faded by elevation, plus an optional slide along the root's X. Nico d011's capelet halves
    // (tops_capeL / R) lift and swing with the upper arms this way; without it the arm goes through the rigid capelet.
    // -arcsleevelog <t>: the angles once at song time t.
    class Sleeve { public string name; public Transform origin, frame, arm; public float x, ang; public int f0, f1; public bool flip; public int b1, b2;
        public Transform[] roots; public float[][] k; public Matrix4x4[] rel; }
    readonly List<Sleeve> sleeves = new List<Sleeve>();
    readonly Dictionary<Transform, KeyValuePair<Quaternion, Vector3>> sleeveBind = new Dictionary<Transform, KeyValuePair<Quaternion, Vector3>>();   // the driven roots and frames at bind (local rotation and position: the slide moves the position)
    bool sleeveLogged; Transform sleeveS1;   // sleeveS1: Bip001_Spine1, for the -arcsleevelog test aid only
    static Matrix4x4 Rot(Quaternion q) { return Matrix4x4.Rotate(q); }
    static Matrix4x4 RX(float a) { float c = Mathf.Cos(a), s = Mathf.Sin(a); var m = Matrix4x4.identity; m.m11 = c; m.m12 = -s; m.m21 = s; m.m22 = c; return m; }   // the D3D row rotations, as column matrices
    static Matrix4x4 RY(float a) { float c = Mathf.Cos(a), s = Mathf.Sin(a); var m = Matrix4x4.identity; m.m00 = c; m.m02 = s; m.m20 = -s; m.m22 = c; return m; }
    static Matrix4x4 RZ(float a) { float c = Mathf.Cos(a), s = Mathf.Sin(a); var m = Matrix4x4.identity; m.m00 = c; m.m01 = -s; m.m10 = s; m.m11 = c; return m; }
    Matrix4x4 SleeveFrame(Sleeve s) { return Rot(WR(s.frame)) * Mc * RX(s.ang); }   // arcade-local -> world (rotation), with the frame's turn about X

    void BuildSleeves(List<Unit> units, Dictionary<string, Transform> byName, int member)
    {
        System.Func<object, float> F = o => System.Convert.ToSingle(o, System.Globalization.CultureInfo.InvariantCulture);
        byName.TryGetValue("Bip001_Spine1", out sleeveS1);
        foreach (var u in units)
        {
            if (u.sleeve == null) continue;
            var d = u.sleeve; Transform o, f, a;
            if (!(d["origin"] is string) || !(d["frame"] is string) || !(d["arm"] is string)
                || !byName.TryGetValue((string)d["origin"], out o) || !byName.TryGetValue((string)d["frame"], out f) || !byName.TryGetValue((string)d["arm"], out a)) continue;   // the arcade drives only with all three bones
            var s = new Sleeve { name = u.name, origin = o, frame = f, arm = a, x = F(d["x"]), ang = F(d["ang"]) * Mathf.Deg2Rad, f0 = System.Convert.ToInt32(d["f0"]), f1 = System.Convert.ToInt32(d["f1"]) };
            // fa8e0: flip = (f0 & 0x81) != 0, b1 = f0 & 0x7f, b2 from f1 (low two bits 1 <-> 3 swapped)
            s.flip = (s.f0 & 0x81) != 0; s.b1 = s.f0 & 0x7f; int lo = s.f1 & 3; s.b2 = (lo == 1 ? 3 : lo == 3 ? 1 : lo) | (s.f1 & 0xfc);
            var rs = new List<Transform>(); var ks = new List<float[]>();
            foreach (var so in (List<object>)d["strands"])
            {
                var sd = (Dictionary<string, object>)so; Transform r;
                if (!(sd["root"] is string) || !byName.TryGetValue((string)sd["root"], out r)) continue;
                var k = ((List<object>)sd["k"]).Select(F).ToArray();
                for (int i = 4; i <= 6; i++) k[i] *= Mathf.Deg2Rad;
                rs.Add(r); ks.Add(k);
            }
            if (rs.Count == 0) continue;
            s.roots = rs.ToArray(); s.k = ks.ToArray();
            foreach (var t in rs.Concat(new[] { f })) if (!sleeveBind.ContainsKey(t) && !t.name.StartsWith("Bip001_")) sleeveBind[t] = new KeyValuePair<Quaternion, Vector3>(t.localRotation, t.localPosition);
            var Fi = SleeveFrame(s).transpose;   // the ctor: each root's rotation in the frame at bind
            s.rel = s.roots.Select(r => Fi * Rot(r.rotation) * Mc).ToArray();
            sleeves.Add(s);
            float el, az; SleeveAngles(s, out el, out az);
            Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[ARCSLEEVE] member {0} {1}: origin {2} frame {3} arm {4} x {5} flags {6:x2} {7:x2}, {8} roots; angles now el {9:F1} az {10:F1} deg",
                member, u.name, o.name, f.name, a.name, s.x, s.f0, s.f1, s.roots.Length, el * Mathf.Rad2Deg, az * Mathf.Rad2Deg)
                + (sleeveLogAt >= 0f ? string.Concat(s.rel.Select((m, i) => " REL " + s.roots[i].name + string.Concat(Enumerable.Range(0, 9).Select(q => (" " + m[q % 3, q / 3].ToString("F4", System.Globalization.CultureInfo.InvariantCulture))).ToArray())).ToArray()) : ""));   // test aid: rel in row form (row i = root axis i in the frame's axes)
        }
    }

    // PhysicsUnitSkirt2 (type 0x101, phys.json "skirt2"; ll3.exe f8470 / f9200 /
    // f8cb0, ARC_PHYSICS.md): before the step each strand root is set to its bind turn in the reference bone's frame, turned
    // by RotY(k_splay * splay) then RotX(k_pitch * pitch) of a thigh (or the larger / smaller pitch, or a blend of the two)
    class Skirt2 { public string name; public Transform refB, thL, thR; public Transform[] roots; public int[] flags; public float[] blend; public float[][] kp, ks; public Matrix4x4[] rel; public Quaternion[] bind; }
    readonly List<Skirt2> skirts2 = new List<Skirt2>();
    float skirt2LogAt = -1f;

    void BuildSkirt2(List<Unit> units, Dictionary<string, Transform> byName, int member)
    {
        System.Func<object, float> F = o => System.Convert.ToSingle(o, System.Globalization.CultureInfo.InvariantCulture);
        Transform thL, thR; if (!byName.TryGetValue("Bip001_LeftUpLeg", out thL) || !byName.TryGetValue("Bip001_RightUpLeg", out thR)) return;   // f8470: no thighs, no turn
        foreach (var u in units)
        {
            if (u.skirt2 == null) continue;
            Transform rb; if (!(u.skirt2["ref"] is string) || !byName.TryGetValue((string)u.skirt2["ref"], out rb)) continue;
            var s = new Skirt2 { name = u.name, refB = rb, thL = thL, thR = thR };
            var rs = new List<Transform>(); var fl = new List<int>(); var bl = new List<float>(); var kp = new List<float[]>(); var ks = new List<float[]>();
            foreach (var so in (List<object>)u.skirt2["strands"])
            {
                var sd = (Dictionary<string, object>)so; Transform r;
                if (!(sd["root"] is string) || !byName.TryGetValue((string)sd["root"], out r)) continue;
                rs.Add(r); fl.Add(System.Convert.ToInt32(sd["flags"])); bl.Add(F(sd["blend"]));
                kp.Add(((List<object>)sd["k_pitch"]).Select(F).ToArray()); ks.Add(((List<object>)sd["k_splay"]).Select(F).ToArray());
            }
            if (rs.Count == 0) continue;
            s.roots = rs.ToArray(); s.flags = fl.ToArray(); s.blend = bl.ToArray(); s.kp = kp.ToArray(); s.ks = ks.ToArray();
            var Ri = (Rot(rb.rotation) * Mc).transpose;   // f8470: each root's turn in the reference bone's frame at bind
            s.rel = s.roots.Select(r => Ri * Rot(r.rotation) * Mc).ToArray(); s.bind = s.roots.Select(r => r.localRotation).ToArray();
            skirts2.Add(s);
            float[] p, sp; Skirt2Angles(s, out p, out sp);
            Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[ARCSKIRT2] member {0} {1}: ref {2}, {3} roots; pitch L {4:F1} R {5:F1} splay L {6:F1} R {7:F1} deg",
                member, u.name, rb.name, s.roots.Length, p[0] * Mathf.Rad2Deg, p[1] * Mathf.Rad2Deg, sp[0] * Mathf.Rad2Deg, sp[1] * Mathf.Rad2Deg));
        }
        float t; if (float.TryParse(ArcDance.Arg("-arcskirt2log") ?? "", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out t)) skirt2LogAt = t;
    }

    // f9200: each thigh's arcade X in the reference bone's arcade frame (x, y, z): pitch = atan2(y, -z), splay = atan2(-x, |(y, z)|);
    // p = {left, right, larger, smaller}, sp = {left, right}
    readonly float[] s2p = new float[4], s2sp = new float[2];
    void Skirt2Angles(Skirt2 s, out float[] p, out float[] sp)
    {
        var Ri = (Rot(WR(s.refB)) * Mc).transpose; p = s2p; sp = s2sp;   // reused buffers (audit 3 M-3)
        for (int i = 0; i < 2; i++)
        {
            Vector3 v = Ri.MultiplyVector(Rot(WR(i == 0 ? s.thL : s.thR)).MultiplyVector(Mc.MultiplyVector(Vector3.right)));
            p[i] = Mathf.Atan2(v.y, -v.z); sp[i] = Mathf.Atan2(-v.x, Mathf.Sqrt(v.y * v.y + v.z * v.z));
        }
        p[2] = Mathf.Max(p[0], p[1]); p[3] = Mathf.Min(p[0], p[1]);
    }

    // f8cb0 per strand: pitch / splay by flags and blend, k by sign; root = ref * RotX(kp pitch) * RotY(ks splay) * bind turn
    // (column form of the arcade's bind * RotY * RotX * ref); the root keeps its position
    void DriveSkirt2()
    {
        System.Text.StringBuilder log = null;
        if (skirt2LogAt >= 0f && director.time >= skirt2LogAt) { skirt2LogAt = -1f; log = new System.Text.StringBuilder(); }
        foreach (var s in skirts2)
        {
            float[] p, sp; Skirt2Angles(s, out p, out sp);
            Matrix4x4 Rf = Rot(WR(s.refB)) * Mc;
            if (log != null) log.Append(string.Format(System.Globalization.CultureInfo.InvariantCulture, "\n  {0}: pitch L {1:F1} R {2:F1} splay L {3:F1} R {4:F1} deg;", s.name, p[0] * Mathf.Rad2Deg, p[1] * Mathf.Rad2Deg, sp[0] * Mathf.Rad2Deg, sp[1] * Mathf.Rad2Deg));
            for (int i = 0; i < s.roots.Length; i++)
            {
                float b = s.blend[i], pa, sa; int f = s.flags[i];
                float pl = (f & 1) != 0 ? p[2] : (f & 2) != 0 ? p[3] : p[0], pr = (f & 1) != 0 ? p[2] : (f & 2) != 0 ? p[3] : p[1];
                if (b <= -1f) { pa = pl; sa = sp[0]; }
                else if (b >= 1f) { pa = pr; sa = sp[1]; }
                else { float t = b * 0.5f + 0.5f; pa = (f & 3) != 0 ? pl : t * p[1] + (1f - t) * p[0]; sa = t * sp[1] + (1f - t) * sp[0]; }
                float ap = (pa <= 0f ? s.kp[i][1] : s.kp[i][0]) * pa, as_ = (sa <= 0f ? s.ks[i][1] : s.ks[i][0]) * sa;
                var r = s.roots[i]; Quaternion before = (Rf * s.rel[i] * Mc.transpose).rotation;   // the log: the turn off the bind turn
                SetWR(r, (Rf * RX(ap) * RY(as_) * s.rel[i] * Mc.transpose).rotation);
                if (log != null) log.Append(string.Format(System.Globalization.CultureInfo.InvariantCulture, " {0}:{1:F0}", r.name.Substring(Mathf.Max(0, r.name.Length - 14)), Quaternion.Angle(before, WR(r))));
            }
        }
        if (log != null) Debug.Log("[ARCSKIRT2] member " + slotN + " at " + director.time.ToString("F2") + ":" + log);
    }

    // fb580: the arm point (x, 0, 0) on the arm bone, in the frame bone's arcade axes with the origin bone's position
    void SleeveAngles(Sleeve s, out float el, out float az)
    {
        Vector3 P = WTP(s.arm, Mc.MultiplyPoint3x4(new Vector3(s.x, 0f, 0f)));
        Vector3 v = SleeveFrame(s).transpose.MultiplyVector(P - WP(s.origin));
        float X = v.x, Y = v.y, Z = v.z; int b1 = s.b1;
        if ((s.b2 & 1) == 0)
        {
            if ((b1 & 1) == 0) { if ((b1 & 2) != 0) Y = -Y; if ((b1 & 4) != 0) Z = -Z; }
            else { X = -X; if ((b1 & 2) == 0) Y = -Y; if ((b1 & 4) != 0) Z = -Z; }
            el = Mathf.Atan2(Z, Mathf.Sqrt(Y * Y + X * X)); az = Mathf.Atan2(Y, X);
        }
        else
        {
            float W = Z;
            if ((b1 & 1) == 0) { if ((b1 & 2) != 0) Y = -Y; if ((b1 & 4) == 0) W = -Z; }
            else X = -X;
            el = Mathf.Atan2(Y, Mathf.Sqrt(W * W + X * X)); az = Mathf.Atan2(W, X);
        }
    }

    void DriveSleeves()
    {
        foreach (var kv in sleeveBind) { SetLR(kv.Key, kv.Value.Key); SetLP(kv.Key, kv.Value.Value); }   // the animated pose: bind under the posed body
        System.Text.StringBuilder log = null;
        if (!sleeveLogged && sleeveLogAt >= 0f && director.time >= sleeveLogAt) { sleeveLogged = true; log = new System.Text.StringBuilder(); }
        const float Q = Mathf.PI / 4f, E = Mathf.PI / 8f, H = Mathf.PI / 2f;
        foreach (var s in sleeves)
        {
            float el, az; SleeveAngles(s, out el, out az);
            var Fm = SleeveFrame(s);   // taken once, before any root (the frame bone can be one of them) is turned
            int c3 = s.b1; bool flip = s.flip;
            if (log != null) log.Append(string.Format(System.Globalization.CultureInfo.InvariantCulture, "\n  {0}: el {1:F1} az {2:F1} deg", s.name, el * Mathf.Rad2Deg, az * Mathf.Rad2Deg));
            if (log != null && sleeveS1 != null)   // test aid: the arm direction and the frame in Spine1's arcade axes (row form), to set against the arcade trace
            {
                Vector3 d = (WTP(s.arm, Mc.MultiplyPoint3x4(new Vector3(s.x, 0f, 0f))) - WP(s.origin)).normalized; var S = Rot(WR(sleeveS1)) * Mc;
                log.Append(string.Format(System.Globalization.CultureInfo.InvariantCulture, " ARMS1 {0:F4} {1:F4} {2:F4} FS1", Vector3.Dot(d, S.GetColumn(0)), Vector3.Dot(d, S.GetColumn(1)), Vector3.Dot(d, S.GetColumn(2))));
                for (int a = 0; a < 3; a++) for (int b = 0; b < 3; b++) log.Append(string.Format(System.Globalization.CultureInfo.InvariantCulture, " {0:F4}", Vector3.Dot(Fm.GetColumn(a), S.GetColumn(b))));
            }
            for (int i = 0; i < s.roots.Length; i++)   // faa00
            {
                var k = s.k[i];
                float f13 = (c3 == 1 || c3 == 2 || c3 == 6) ? el : -el;
                f13 *= el <= 0f ? k[0] : k[1];
                float azv = c3 == 6 ? -az : az;
                bool pos = flip ? az < 0f : 0f < az;
                float f11 = (pos || az == 0f ? k[3] : k[2]) * azv, f9, f12 = 1f;
                float e0 = k[4], e1 = k[5], e2 = k[6];
                if (e1 <= e0 || e1 <= el)
                {
                    f9 = f11;
                    if (e1 < e2 && e1 < el) { f12 = el < e2 ? 1f - (el - e1) / (e2 - e1) : 0f; f9 = f11 * f12; }
                }
                else if (e0 < el) { f12 = 1f - (e1 - el) / (e1 - e0); f11 *= f12; f9 = f11; }
                else { f12 = 0f; f11 = 0f; f9 = 0f; }
                Matrix4x4 M;
                if ((s.b2 & 2) == 0) M = Fm * RZ(f9) * RY(f13);
                else if ((s.b2 & 4) == 0) M = Fm * RY(f9) * RZ(-f13);
                else
                {
                    float a = !flip ? (0f <= az ? 0.4f : -0.4f) : (az <= 0f ? 0.4f : -0.4f);
                    M = Fm * RX(f11) * RY(a * f9) * RZ(-f13);
                }
                // the slide along the root's own X (t1, t2): by the arm's azimuth and elevation
                float sl = 0f;
                if (k[8] != 0f)
                {
                    float w, c = flip ? H : -H;
                    if (!flip ? az < -H : az > H) w = 1f;
                    else w = Mathf.Abs(az - c) < Q ? 1f - Mathf.Abs(az - c) / Q : 0f;
                    sl = k[8] * f12 * w;
                }
                if (k[7] != 0f)
                {
                    float w = 1f;
                    if (!flip ? az > 0f : az < 0f) w = 0f;
                    else if (Mathf.Abs(az) < Q) w = Mathf.Abs(az) / Q;
                    w *= f12;
                    if (-E < el) { float g = el < E ? (el + E) / Q : 1f; w = (1f - g) * w + g; }
                    sl += k[7] * w;
                }
                var r = s.roots[i];
                Vector3 p = WP(r), ax = WTD(r, Mc.MultiplyVector(Vector3.right));
                Quaternion before = WR(r);
                SetWR(r, (M * s.rel[i] * Mc.transpose).rotation);
                if (sl != 0f) SetWP(r, p + ax * sl);
                if (log != null) log.Append(string.Format(System.Globalization.CultureInfo.InvariantCulture, " {0}:{1:F0}", r.name.Replace("_11_dsom_bon_top_", ""), Quaternion.Angle(before, WR(r))));
                if (log != null && sleeveS1 != null)   // test aid: the turned root in Spine1's arcade axes (row form)
                {
                    var S = Rot(WR(sleeveS1)) * Mc; var Rr = Rot(WR(r)) * Mc; log.Append(" RS1");
                    for (int a = 0; a < 3; a++) for (int b = 0; b < 3; b++) log.Append(string.Format(System.Globalization.CultureInfo.InvariantCulture, " {0:F4}", Vector3.Dot(Rr.GetColumn(a), S.GetColumn(b))));
                }
            }
        }
        if (log != null) Debug.Log("[ARCSLEEVE] member " + slotN + " at " + director.time.ToString("F2") + " (root " + (spaceRoot != null ? spaceRoot.name + " " + WP(spaceRoot).ToString("F3") : "-") + "):" + log);
    }
    PlayableDirector director;
    readonly List<Joint> joints = new List<Joint>();    // top-down (parents before children)
    readonly List<Capsule> legs = new List<Capsule>();
    bool init, off; double lastTime = -1; float acc; int slotN;

    // Default mode (no -arcswing on the command line, 2026-11-24, physwork/run10089.md): the arcade path (arcade step + cloth +
    // 60 Hz tick, Sleeve / Skirt2 pre-passes, aim axis, HoopST, Legs, merged links, GenHit) runs on every arcade outfit, as
    // ll3.exe does (no per-costume table there: bbea0 / f4480 / f5670 build every unit, review OQ4). ArcadeOutfits/arcphys.json
    // is the override list (2026-11-27 verify-all, outfit_mesh_chest.md): an outfit listed "on": false stays rigid, units
    // listed "rigid" stay rigid; no file or a bad file: every outfit on. -arcswing 1 (tests): the same arcade path on every
    // outfit, arcphys.json not read. -arcswing 0: none.
    static bool AutoMode() { return ArcDance.Arg("-arcswing") == null; }
    static bool AF(string a) { return ArcDance.Arg(a) != "0"; }
    static readonly bool LogArg = ArcDance.Arg("-arcswinglog") != null;
    class OutfitPhys { public bool on = true; public HashSet<string> rigid = new HashSet<string>(); }
    static Dictionary<string, OutfitPhys> outfitPhys; static string outfitPhysDir;
    static OutfitPhys OutfitEntry(string dir)
    {
        string top = Path.GetDirectoryName(dir);
        if (outfitPhys == null || outfitPhysDir != top)
        {
            outfitPhys = new Dictionary<string, OutfitPhys>(); outfitPhysDir = top;
            var f = Path.Combine(top ?? "", "arcphys.json");
            if (!File.Exists(f)) Debug.Log("[ARCSWING] no " + f + ": no overrides, every arcade outfit simulated");
            else
            {   // all or nothing: the whole file is checked before any entry is used (a bad entry used to leave the ones before it on)
                var read = new Dictionary<string, OutfitPhys>(); string err = null;
                try
                {
                    var top0 = MiniJson.Parse(File.ReadAllText(f)) as Dictionary<string, object>; object os;
                    if (top0 == null || !top0.TryGetValue("outfits", out os) || !(os is Dictionary<string, object>)) err = "no \"outfits\" object";
                    else foreach (var kv in (Dictionary<string, object>)os)
                    {
                        var d = kv.Value as Dictionary<string, object>; if (d == null) { err = kv.Key + ": not an object"; break; }
                        var e = new OutfitPhys(); object o;
                        if (d.TryGetValue("on", out o)) { if (!(o is bool)) { err = kv.Key + ": \"on\" is not true / false"; break; } e.on = (bool)o; }
                        if (d.TryGetValue("rigid", out o))
                        {
                            var l = o as List<object>; if (l == null || l.Any(x => !(x is string))) { err = kv.Key + ": \"rigid\" is not a list of unit names"; break; }
                            foreach (var x in l) e.rigid.Add((string)x);
                        }
                        read[kv.Key] = e;
                    }
                }
                catch (System.Exception ex) { err = ex.Message; }
                if (err != null) Debug.LogWarning("[ARCSWING] " + f + ": " + err + "; file not used, every arcade outfit simulated");
                else
                {
                    outfitPhys = read;
                    Debug.Log("[ARCSWING] " + f + ": " + (read.Count == 0 ? "no outfits" : string.Join(", ", read.Select(kv => kv.Key + (kv.Value.on ? " on" : " off")
                        + (kv.Value.rigid.Count > 0 ? " (" + kv.Value.rigid.Count + " units rigid)" : "")).ToArray())));
                }
            }
        }
        OutfitPhys r; return outfitPhys.TryGetValue(Path.GetFileName(dir), out r) ? r : null;
    }

    // -arcswing 1: on for every outfit (tests, arcphys.json not read); default: on except the outfits arcphys.json lists
    // "on": false (an entry without "on" stays on); -arcswing 0: off. Off: the outfit stays rigid (still measured with
    // -arcswinglog / -arcswingdet). Always true: the SIFAS hair needs the colliders of every outfit (ArcSwingHair.cs)
    static bool Wanted(string dir, out OutfitPhys entry, out bool off)
    {
        entry = AutoMode() ? OutfitEntry(dir) : null;
        off = AutoMode() ? entry != null && !entry.on : ArcDance.Arg("-arcswing") != "1";
        return true;
    }

    // phys.json and coll.json of an outfit read and parsed on a worker thread (LOAD_SURVEY "Merge round, agent G"): ArcHd.PrefetchOutfits
    // starts them with the outfit's mesh and texture jobs, Attach takes the result (or parses on the main thread as before when
    // none was started). A taken job is removed, so a second slot with the same outfit parses its own copy (the parsed objects
    // are not shared between components). The worker never throws: errors come back as the message Attach logged before.
    class JsonJob { public List<Unit> units; public string physErr; public bool collRead; public Dictionary<string, object> coll; public string collErr; }
    static readonly Dictionary<string, System.Threading.Tasks.Task<JsonJob>> jsonJobs = new Dictionary<string, System.Threading.Tasks.Task<JsonJob>>();   // main thread only
    internal static void Prefetch(string dir, System.Threading.CancellationToken ct)
    {
        OutfitPhys entry; bool off;
        if (jsonJobs.ContainsKey(dir) || !Wanted(dir, out entry, out off)) return;
        var f = Path.Combine(dir, "phys.json"); var cf = Path.Combine(dir, "coll.json");
        if (!File.Exists(f)) return;
        bool coll = File.Exists(cf);
        jsonJobs[dir] = System.Threading.Tasks.Task.Run(() =>
        {
            var j = new JsonJob();
            if (ct.IsCancellationRequested) { j.physErr = "cancelled"; return j; }
            try { j.units = Parse(File.ReadAllText(f)); } catch (System.Exception e) { j.physErr = e.Message; return j; }
            if (coll && !ct.IsCancellationRequested)
            {
                j.collRead = true;
                try { j.coll = MiniJson.Parse(File.ReadAllText(cf)) as Dictionary<string, object>; } catch (System.Exception e) { j.collErr = e.Message; }
            }
            return j;
        });
    }
    static JsonJob TakeJson(string dir)
    {
        System.Threading.Tasks.Task<JsonJob> t;
        if (!jsonJobs.TryGetValue(dir, out t)) return null;
        jsonJobs.Remove(dir);
        var j = t.Result;   // never faults
        return j.physErr == "cancelled" ? null : j;
    }
    // The strands of an outfit's phys.json, read only (ArcHd.HairJoints: which arcade hair joints swing): the prefetched parse
    // when there is one (left in place for Attach), else the file. null: no phys.json or it does not parse.
    // unitOf (optional): filled with the unit name of every returned strand, in the same order
    internal static List<string[]> Strands(string dir, List<string> unitOf = null)
    {
        System.Threading.Tasks.Task<JsonJob> t; List<Unit> units = null;
        if (jsonJobs.TryGetValue(dir, out t) && t.Result.physErr == null) units = t.Result.units;   // never faults
        if (units == null)
        {
            var f = Path.Combine(dir, "phys.json");
            if (!File.Exists(f)) return null;
            try { units = Parse(File.ReadAllText(f)); } catch (System.Exception e) { Debug.LogWarning("[ARCSWING] " + f + ": " + e.Message); return null; }
        }
        var res = new List<string[]>(); foreach (var u in units) { res.AddRange(u.strands); if (unitOf != null) foreach (var s in u.strands) unitOf.Add(u.name); }
        return res;
    }
    internal static void ReleaseJobs() { jsonJobs.Clear(); }   // the workers stop at their cancellation check (ArcHd.ReleaseJobs cancels the token)

    // hairJoints (ArcHd.HairSwingJoints): under the SIFAS head the arcade hair joints; a head strand with none of them after its
    // root is an outfit chain and swings (null: every head strand skipped under the SIFAS head, as before)
    public static void Attach(GameObject host, PlayableDirector director, Transform root, Transform[] nodes, string dir, bool headArc, int slotN, int member, HashSet<Transform> hairJoints = null, int part = 0)
    {
        OutfitPhys entry; bool off;
        if (!Wanted(dir, out entry, out off)) return;
        var f = Path.Combine(dir, "phys.json");
        if (!File.Exists(f)) { Debug.Log("[ARCSWING] member " + member + ": no phys.json, outfit stays rigid"); return; }
        var pre = TakeJson(dir);
        List<Unit> units;
        if (pre != null) { units = pre.units; if (pre.physErr != null) { Debug.LogWarning("[ARCSWING] " + f + ": " + pre.physErr); return; } }
        else
        {
            try { units = Parse(File.ReadAllText(f)); }
            catch (System.Exception e) { Debug.LogWarning("[ARCSWING] " + f + ": " + e.Message); return; }
        }
        var ordAll = new Dictionary<string, int>(); foreach (var u in units) if (!ordAll.ContainsKey(u.name)) ordAll[u.name] = u.ord;   // phys.json order (the arcade unit list without its hit units), rigid units included
        var allUnits = units;   // SwingSim.ArcHairStep: the SIFAS hair takes its per-bone values from these (arcphys.json "rigid" included: it only stops our cloth port)
        if (entry != null && entry.rigid.Count > 0)   // arcphys.json "rigid": these units are not simulated or driven at all
        {
            var kept = units.Where(u => entry.rigid.Contains(u.name)).Select(u => u.name).ToArray();
            units = units.Where(u => !entry.rigid.Contains(u.name)).ToList();
            Debug.Log("[ARCSWING] member " + member + " (" + Path.GetFileName(dir) + "): " + kept.Length + " units kept rigid by arcphys.json: " + string.Join(", ", kept));
        }
        var c = host.AddComponent<ArcSwing>();
        c.director = director; c.slotN = slotN; c.off = off; c.dressId = DressId(Path.GetFileName(dir)); c.partId = part;
        c.unitOrd = ordAll; c.hairDir = dir;   // hairDir: ArcSwingHair.cs (hairlinks.json next to the outfit folders)
        c.hairUnits = new Dictionary<string, Unit>(); foreach (var u in allUnits) if (!c.hairUnits.ContainsKey(u.name)) c.hairUnits[u.name] = u;
        var cf = Path.Combine(dir, "coll.json");
        if (File.Exists(cf))
        {
            if (pre != null && pre.collRead) { if (pre.collErr != null) Debug.LogWarning("[ARCCOLL] " + cf + ": " + pre.collErr); else c.collData = pre.coll; }
            else
            {
                try { c.collData = MiniJson.Parse(File.ReadAllText(cf)) as Dictionary<string, object>; }
                catch (System.Exception e) { Debug.LogWarning("[ARCCOLL] " + cf + ": " + e.Message); }
            }
        }
        else Debug.Log("[ARCCOLL] member " + member + ": no coll.json, the leg capsules only and the torso strands stay rigid");
        // a phys.json / coll.json that parses but does not hold what Build expects: this outfit stays rigid, the others load
        try { c.Build(units, root, nodes, headArc, member, hairJoints); }
        catch (System.Exception e) { Debug.LogError("[ARCSWING] member " + member + " (" + Path.GetFileName(dir) + "): physics not built (" + e.GetType().Name + ": " + e.Message + "), outfit stays rigid"); c.enabled = false; Destroy(c); return; }   // disabled now: off the live list before any LateUpdate
        if (c.joints.Count(j => j.sim) == 0 && c.sleeves.Count == 0 && c.colls.Count == 0 && !SwingSim.ArcHairStep) { Destroy(c); return; }   // ArcHairStep: HairFor / HairGroups / HairP need it even with no collider
        if (c.joints.Count(j => j.sim) == 0 && c.sleeves.Count == 0) c.off = true;   // kept for the SIFAS hair's colliders only
    }

    static List<Unit> Parse(string text)
    {
        var res = new List<Unit>();
        var d = MiniJson.Parse(text) as Dictionary<string, object>;
        foreach (var o in (List<object>)d["units"])
        {
            var u = (Dictionary<string, object>)o;
            System.Func<string, float> F = k => System.Convert.ToSingle(u[k], System.Globalization.CultureInfo.InvariantCulture);
            var un = new Unit { ord = res.Count, name = (string)u["name"], type = System.Convert.ToInt32(u["type"]), inertia = F("inertia"), decay = F("decay"), shape = F("shape"), gain = F("gain"), force = F("force") };
            foreach (var s in (List<object>)u["strands"]) un.strands.Add(((List<object>)s).Select(x => (string)x).ToArray());
            object sv; if (u.TryGetValue("sleeve", out sv)) un.sleeve = sv as Dictionary<string, object>;
            object kv2; if (u.TryGetValue("skirt2", out kv2)) un.skirt2 = kv2 as Dictionary<string, object>;
            object cv; if (u.TryGetValue("cloth", out cv)) un.cloth = cv as Dictionary<string, object>;
            object bv; if (u.TryGetValue("bones", out bv) && bv is Dictionary<string, object>)
                un.bones = ((Dictionary<string, object>)bv).ToDictionary(kv => kv.Key, kv => ((List<object>)kv.Value).Select(x => System.Convert.ToSingle(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray());
            if (un.bones != null)   // portB: P+0x68 (bones[14]) as an integer: 0x80000038 as a float is -2^31, the axis bits lost
            { un.w68 = new Dictionary<string, int>(); foreach (var kv in (Dictionary<string, object>)bv) { var l = (List<object>)kv.Value; if (l.Count > 14) un.w68[kv.Key] = unchecked((int)System.Convert.ToInt64(l[14], System.Globalization.CultureInfo.InvariantCulture)); } }
            if (u.ContainsKey("r0")) un.r0 = F("r0"); if (u.ContainsKey("r1")) un.r1 = F("r1");
            object cf; if (u.TryGetValue("cuff", out cf)) un.cuff = cf as Dictionary<string, object>;
            res.Add(un);
        }
        return res;
    }

    // -arcswingspace 1 (test, off): simulate in the member root's frame (the arcade's skeleton space is not traced; in
    // world space a 3 cm cape segment with shape 0.05 is dragged flat by any body speed over ~1 cm a frame)
    static readonly bool SpaceOn = ArcDance.Arg("-arcswingspace") == "1";
    Transform spaceRoot; Matrix4x4 spacePrevInv; bool spaceHave;

    void Build(List<Unit> units, Transform root, Transform[] nodes, bool headArc, int member, HashSet<Transform> hairJoints)
    {
        spaceRoot = root;
        bodyRoot = root; bodyN = nodes.Where(n => n != null && n != root && n.IsChildOf(root)).Distinct().ToArray();
        foreach (var n in nodes) if (n != null && !bindW.ContainsKey(n)) bindW[n] = new KeyValuePair<Vector3, Quaternion>(n.position, n.rotation);   // SwingSim.ArcHairInit (HairBind)
        var byName = new Dictionary<string, Transform>();
        foreach (var n in nodes) if (!byName.ContainsKey(n.name)) byName[n.name] = n;
        hairNames = byName;   // ArcSwingHair.cs (HairBone)
        Transform head; byName.TryGetValue("Bip001_Head", out head);
        Transform spine; if (!byName.TryGetValue("Bip001_Spine1", out spine)) byName.TryGetValue("Bip001_Spine", out spine);   // skirts can hang off Bip001_Spine (waist); capes start higher
        var byT = new Dictionary<Transform, Joint>();
        int skippedHead = 0, broken = 0, noData = 0, torso = 0, torsoSim = 0, torsoFree = 0; var rigidUnits = new HashSet<string>(); var freeUnits = new HashSet<string>();
        var headSwing = new List<string>();   // under the SIFAS head: head strands that are outfit chains (they swing)
        if (collData != null) LoadColl(byName, root, member);
        BuildSleeves(units, byName, member);
        BuildSkirt2(units, byName, member);
        var unitStrands = new List<KeyValuePair<Unit, List<Joint[]>>>();
        // ChainAv2 (type 8, f77a0) strands list (A, B, J) triples; its particles are the J bones (BuildAv2). Where no other unit
        // lists a J bone (the base pack's double chains c01_hairB_IN_04 / _05: the D / E chains), the J bones are built here as
        // this unit's chain so BuildAv2 finds them; where a cloth unit lists them (Nico's tops_cape_*_av) that unit builds them as before
        var listed = new HashSet<string>(); foreach (var u in units) if ((u.type & 0xffffff) != 8) foreach (var s in u.strands) foreach (var n in s) listed.Add(n);
        foreach (var u in units)
        {
            var ss = new List<Joint[]>();
            foreach (var s0 in u.strands)
            {
                var s = s0;
                if ((u.type & 0xffffff) == 8 && s0.Length >= 6 && s0.Length % 3 == 0)
                {
                    var J = s0.Where((x, i) => i % 3 == 2).ToArray();
                    if (!J.Skip(1).Any(listed.Contains)) s = J;
                }
                var ts = new List<Transform>();
                foreach (var n in s)
                {
                    Transform t; if (!byName.TryGetValue(n, out t)) break;
                    if (ts.Count > 0 && t.name.StartsWith("Bip001_")) break;   // a body bone is never simulated
                    // not a parent chain: bind (type 0) and averaged (8) units are other classes. The arcade links a strand's
                    // particles by the strand list, not the bones: Eli's btm_ribbon (type 1) hangs each ribbon from a coat root's
                    // particle (trace/eli: depth-1 parent = btm_coat_DM_07/08_00_start, the ribbons move up to 37 cm off rigid);
                    // that first link is kept
                    if (ts.Count > 0 && t.parent != ts[ts.Count - 1] && !(ts.Count == 1 && (u.type & 0xffffff) != 8)) { broken++; break; }   // low 24 bits: the class (the top byte is the source flag, base / post units carry 0x01)
                    float[] P; if (ts.Count > 0 && (u.bones == null || !u.bones.TryGetValue(n, out P) || P.Length < 22)) { noData++; break; }   // no merged P: not stepped (no stand-in)
                    ts.Add(t);
                }
                if (ts.Count < 2) continue;
                if (!headArc && head != null && ts[0].IsChildOf(head) && (hairJoints == null || ts.Skip(1).Any(hairJoints.Contains))) { skippedHead++; continue; }
                if (!headArc && head != null && ts[0].IsChildOf(head)) headSwing.Add(u.name);
                // Capes, collars, bust ribbons and sleeves (strands under Bip001_Spine1) swing only with the arcade's own colliders
                // (coll.json) and only when their unit links some (unit or per bone): without them they swing
                // into the body. What hangs from the waist and hips (skirts, waist ribbons, tails) always swings.
                bool tor = spine != null && ts[1].IsChildOf(spine);   // the first simulated bone (a foreign root ts[0] can hang elsewhere; audit 3 L-1)
                // audit 3 item 8: a unit that links no collider at all in the arcade (coll.json: no unit link,
                // no bone "on", every merged list empty) steps there with its limits (f83e0 level) and force only, so it steps here
                // too; a unit whose colliders are not loaded or not ported stays rigid as above
                bool free = tor && collData != null && UnitZero(u.name);
                if (tor && !free && (collData == null || !UnitLinked(u.name))) { torso++; rigidUnits.Add(u.name + "<" + ts[0].parent.name); continue; }
                if (free) { torsoFree++; freeUnits.Add(u.name); }
                if (tor) torsoSim++;
                var js = new Joint[ts.Count];
                for (int k = 0; k < ts.Count; k++)
                {
                    Joint j;
                    if (!byT.TryGetValue(ts[k], out j))
                    {
                        j = new Joint { t = ts[k], bindLocal = ts[k].localRotation };
                        byT[ts[k]] = j;
                    }
                    if (k > 0 && !j.sim) { j.sim = true; j.u = u; j.up = byT[ts[k - 1]]; j.len = Vector3.Distance(ts[k].position, ts[k - 1].position); j.torso = tor; j.cpUp = k == 1 && js[0].sim && js[0].u == u; }   // first unit to claim a joint drives it
                    js[k] = j;
                }
                ss.Add(js);
            }
            unitStrands.Add(new KeyValuePair<Unit, List<Joint[]>>(u, ss));
        }
        // top-down order, anchors, the bone each joint aims
        var all = byT.Values.ToList();
        System.Func<Transform, int> depth = t => { int d = 0; for (var x = t; x != null; x = x.parent) d++; return d; };
        all.Sort((a, b) => depth(a.t).CompareTo(depth(b.t)));
        {   // audit 3 H-3: a foreign root can sit as deep as or deeper than the joint hanging from it; the
            // arcade steps a particle's parent first (f0730, recursive from the strand root), so every joint goes after its up
            // (depth order kept otherwise)
            var topo = new List<Joint>(all.Count); var seen = new HashSet<Joint>(); var onPath = new HashSet<Joint>();
            System.Action<Joint> visit = null;
            // a strand rooted at a copy of an earlier strand's particle (cpUp) steps after that strand's own child of
            // the particle (the arcade steps strand by strand, and the copy reads the frame the earlier strand wrote)
            visit = j => { if (seen.Contains(j) || !onPath.Add(j)) return; if (j.sim && j.up != null) visit(j.up); if (j.cpUp) foreach (var x in all) if (x.up == j.up && x.sim && !x.cpUp) visit(x); onPath.Remove(j); seen.Add(j); topo.Add(j); };
            foreach (var j in all) visit(j);
            all = topo;
        }
        var ownChild = new List<string>();
        foreach (var j in all)
        {
            if (!(j.sim && j.up != null && !j.up.t.name.StartsWith("Bip001_") && j.t.parent == j.up.t)) continue;   // never turn a retargeted body bone
            if (j.cpUp) continue;   // a copy-rooted strand's first particle is not its root particle's child (that is the next particle of the particle's own strand)
            if (j.up.child == null) j.up.child = j;   // a foreign-root link never aims its root (the root keeps its own strand's child)
            else if (j.up.sim && j.u == j.up.u && j.up.child.u != j.up.u) { ownChild.Add(j.up.t.name + "->" + j.t.name + " (was " + j.up.child.t.name + "<" + j.up.child.u.name + ")"); j.up.child = j; }
        }
        { var cp = all.Where(j => j.cpUp).Select(j => j.up.t.name + "->" + j.t.name).ToArray(); if (cp.Length > 0) Debug.Log("[ARCSWING] member " + member + ": " + cp.Length + " strands start at a copy of a particle of their own unit (its written frame): " + string.Join(", ", cp)); }
        if (ownChild.Count > 0) Debug.Log("[ARCSWING] member " + member + ": " + ownChild.Count + " particles aim their own strand's child, not another unit's strand root on them: " + string.Join(", ", ownChild.ToArray()));
        BuildDbl(unitStrands, all, member);   // type 10: chain B and the last A particle, appended (stepped after the unit's own joints)
        var turned = new HashSet<Transform>(all.Where(j => j.sim || j.child != null).Select(j => j.t));
        foreach (var j in all) { var a = j.t; while (a.parent != null && turned.Contains(a)) a = a.parent; j.anchor = a; }   // the mount: first ancestor this component does not turn
        joints.AddRange(all);
        foreach (var j in all) if (j.sim)   // the arcade shape target: bind relations to the parent joint (bind, as built)
        {
            var qu = Quaternion.Inverse(j.up.t.rotation);
            j.offLocal = qu * (j.t.position - j.up.t.position); j.relBind = qu * j.t.rotation;
            j.backLocal = Quaternion.Inverse(j.t.rotation) * (j.up.t.position - j.t.position);
        }
        InitArcStep(all, member, byName);
        foreach (var d in dbls) foreach (var j in d.A) if (j.u == d.u) { j.noAim = false; j.noWrite = false; }   // f7550 ends in f1b10 on chain A: every A particle re-aimed at its child (ede90 flag 1) and written, whatever its f0730 flags
        InitAngEv(all, member);
        // step.md item 4: BuildAv2 (in PortBBuild) hands the ChainAv2 particles to their type-8 unit (Nico's DM_09_01 / 11_01 ...:
        // tops_cape_09_av / 11_av); before it they belong to the first cloth unit that listed them (capeB), so InitClothSide built
        // capeB a partial ring of those four and InitXRoll skipped capeB. So the owners are settled first.
        PortBBuild(units, byName, member);
        InitClothSide(all, member);   // the cloth particles' side terms
        InitXRoll(units, all, member);   // spec_b D: roll-only cloth units over other units' particles

        var smrs = root.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r.bones != null && r.bones.Length > 0 && r.sharedMesh != null).ToArray(); dumpSmrs = smrs;
        // The leg capsules (Measure), the cloth vertices and panels (InitCloth / MarkVisible) are read only by the -arcswinglog
        // measure (Log: thighs / shins, cloth, panels; -arcswingdump and -arcswingtrace run inside it) and by the log lines
        // here: the step never reads them since the vertex clearance and the leg-capsule collision went (2026-11-24). Without
        // -arcswinglog they are not built: they CPU-skinned every outfit vertex at load (LOAD_SURVEY "Merge round, agent G").
        // -arcswingdet needs the same measure (Det runs inside Log); alone it prints only [ARCDET], not [ARCSWINGLOG].
        logOn = LogArg || DetOn;
        if (logOn) foreach (var S in new[] { "Left", "Right" })
        {
            Transform up, kn, ft;
            if (!byName.TryGetValue("Bip001_" + S + "UpLeg", out up) || !byName.TryGetValue("Bip001_" + S + "Leg", out kn) || !byName.TryGetValue("Bip001_" + S + "Foot", out ft)) continue;
            legs.Add(Measure(S + " thigh", up, kn, smrs, turned, true));
            legs.Add(Measure(S + " shin", kn, ft, smrs, turned, false));
        }
        if (ArmLogOn) InitArmLog(units, byName, smrs, member);
        if (collData != null)
        {
            LinkJoints(byT, member); LinkRoots();
            PortBLinked(member);   // portB: colliders in id order (f6e40), linked flags
        }
        byName.TryGetValue("Bip001_LeftUpLeg", out hipL); byName.TryGetValue("Bip001_RightUpLeg", out hipR); byName.TryGetValue("Bip001_Spine", out hipUp);
        Debug.Log(string.Format("[ARCSWING] member {0}: {1} units, {2} simulated joints, {3} strands cut at a bone without per-bone data, {4} head strands skipped, {7} torso strands left rigid, {8} torso strands simulated (coll.json), {5} strands cut (not a bone chain); legs {6}",
            member, units.Count, joints.Count(j => j.sim), noData, skippedHead, broken,
            logOn ? string.Join(", ", legs.Select(c => string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0} {1:F3}-{2:F3}", c.name, c.prof.Min(), c.prof.Max())).ToArray()) : "not measured (-arcswinglog only)", torso, torsoSim));
        Debug.Log("[ARCSWING] member " + member + (off ? " held rigid (arcphys.json \"on\": false or -arcswing 0), built: " : " simulated: ") + string.Join(" ", unitStrands.Where(x => x.Value.Count > 0)
            .Select(x => x.Key.name + "<" + Chain(x.Value[0][0].t.parent)).Distinct().ToArray()) + "; rigid: " + string.Join(" ", rigidUnits.ToArray())
            + "; torso units with no collider in the arcade (" + torsoFree + " strands): " + (freeUnits.Count > 0 ? string.Join(" ", freeUnits.ToArray()) : "none"));
        if (headSwing.Count > 0) Debug.Log("[ARCSWING] member " + member + ": " + headSwing.Count + " head strands swing under the SIFAS head (outfit chains, not arcade hair): " + string.Join(" ", headSwing.Distinct().ToArray()));
        if (logOn) InitCloth(smrs);   // the -arcswinglog measure only (above)
        InitVPose(); InitSquash(smrs);
        { var tr = ArcDance.Arg("-arcswingtrace"); if (tr != null && tr.Contains(",")) { traceName = tr.Split(',')[0]; float.TryParse(tr.Split(',')[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out traceFrom); } }
    }

    Transform hipL, hipR, hipUp;
    Vector3 HipC { get { return (hipL.position + hipR.position) * 0.5f; } }
    Vector3 HipAxis { get { return (hipUp.position - HipC).normalized; } }
    float Radial(Vector3 p, out Vector3 h) { Vector3 a = HipAxis, v = p - HipC; h = v - a * Vector3.Dot(v, a); return h.magnitude; }
    static string Chain(Transform t) { var l = new List<string>(); for (int i = 0; t != null && i < 4 && !t.name.StartsWith("Bip001_"); i++, t = t.parent) l.Add(t.name); if (t != null) l.Add(t.name); return string.Join("<", l.ToArray()); }
    static bool IsTorso(Joint j) { return j.torso || (j.child != null && j.child.torso); }   // a cape / collar / sleeve bone (coll.json)
    static Vector3 Avg(List<Vector3> l) { var s = Vector3.zero; foreach (var p in l) s += p; return s / Mathf.Max(1, l.Count); }
    static float SegPointDist(Vector3 a, Vector3 b, Vector3 p) { var ab = b - a; float t = Mathf.Clamp01(Vector3.Dot(p - a, ab) / Mathf.Max(ab.sqrMagnitude, 1e-9f)); return Vector3.Distance(p, a + ab * t); }

    // Leg capsule from the outfit's own leg skin at bind: vertices with >= 0.3 weight on the two leg bones of the segment and
    // none on a cloth bone (legs, tights, boots). Axis: through the centroids of the first and last filled sixth of the
    // segment (the arcade leg bone runs off-centre in the leg), kept in the bone's frame. Radius: the median distance from
    // that axis in each sixth (SKIRT_PANEL.md measured SIFAS thighs the same way). The vertices are kept as the leg surface
    // for the -arcswinglog measure.
    const int Bins = 6;
    static Capsule Measure(string name, Transform a, Transform b, SkinnedMeshRenderer[] smrs, HashSet<Transform> clothBones, bool keepSurface, HashSet<Transform> own = null)
    {
        var pts = new List<Vector3>(); var ts = new List<float>(); var surf = new List<KeyValuePair<SkinnedMeshRenderer, int>>();
        Vector3 A = a.position, B = b.position, AB = B - A;
        foreach (var r in smrs)
        {
            int ia = System.Array.IndexOf(r.bones, a), ib = System.Array.IndexOf(r.bones, b); var on = own != null ? r.bones.Select(x => own.Contains(x)).ToArray() : null; if (ia < 0 && ib < 0 && (on == null || !on.Any(x => x))) continue;   // own (the arm measure): weight on these bones instead of a and b
            var cl = r.bones.Select(x => clothBones.Contains(x)).ToArray();
            var m = r.sharedMesh; var bw = m.boneWeights; var vs = m.vertices; var bp = m.bindposes;
            for (int i = 0; i < vs.Length; i++)
            {
                var w = bw[i];
                if ((cl[w.boneIndex0] && w.weight0 > 0f) || (cl[w.boneIndex1] && w.weight1 > 0f) || (cl[w.boneIndex2] && w.weight2 > 0f) || (cl[w.boneIndex3] && w.weight3 > 0f)) continue;
                float wt = 0f;
                if (on != null) { if (on[w.boneIndex0]) wt += w.weight0; if (on[w.boneIndex1]) wt += w.weight1; if (on[w.boneIndex2]) wt += w.weight2; if (on[w.boneIndex3]) wt += w.weight3; } else {
                if (w.boneIndex0 == ia || w.boneIndex0 == ib) wt += w.weight0; if (w.boneIndex1 == ia || w.boneIndex1 == ib) wt += w.weight1;
                if (w.boneIndex2 == ia || w.boneIndex2 == ib) wt += w.weight2; if (w.boneIndex3 == ia || w.boneIndex3 == ib) wt += w.weight3; }
                if (wt < 0.3f) continue;
                Vector3 p = Skin(r, bp, w, vs[i]);
                float t = Vector3.Dot(p - A, AB) / AB.sqrMagnitude;
                if (t < 0f || t > 1f) continue;
                pts.Add(p); ts.Add(t); if (keepSurface) surf.Add(new KeyValuePair<SkinnedMeshRenderer, int>(r, i));
            }
        }
        var bin = new List<int>[Bins]; for (int k = 0; k < Bins; k++) bin[k] = new List<int>();
        for (int i = 0; i < pts.Count; i++) bin[Mathf.Min(Bins - 1, (int)(ts[i] * Bins))].Add(i);
        Vector3 E0 = A, E1 = B;
        int f0 = System.Array.FindIndex(bin, l => l.Count >= 8), f1 = System.Array.FindLastIndex(bin, l => l.Count >= 8);
        if (f0 >= 0 && f1 > f0)
        {
            Vector3 c0 = Avg(bin[f0].Select(i => pts[i]).ToList()), c1 = Avg(bin[f1].Select(i => pts[i]).ToList());
            float t0 = bin[f0].Average(i => ts[i]), t1 = bin[f1].Average(i => ts[i]);
            Vector3 dir = (c1 - c0) / Mathf.Max(1e-4f, t1 - t0);
            E0 = c0 - dir * t0; E1 = c0 + dir * (1f - t0);
        }
        var prof = new float[Bins];
        var core = new float[Bins];   // p25: the leg's sure inside (the -arcswinglog measure)
        for (int k = 0; k < Bins; k++)
        {
            if (bin[k].Count < 8) { prof[k] = -1f; core[k] = -1f; continue; }
            var d = bin[k].Select(i => SegPointDist(E0, E1, pts[i])).OrderBy(x => x).ToList();
            prof[k] = d[d.Count / 2];
            core[k] = d[d.Count / 4];
        }
        Fill(prof, 0.06f); Fill(core, 0.045f);   // empty sixths: the nearest filled one
        // solid only from the first sixth with its own leg skin (>= 20 vertices): above it the leg is under cloth (bloomers,
        // inner layers on the skirt bones), cannot show through the skirt, and pushing the cloth off it flares the skirt
        int s0 = System.Array.FindIndex(bin, l => l.Count >= 20); float tSolid = s0 > 0 ? s0 / (float)Bins : 0f;
        // the leg's own skin starts at the first sixth whose radius could be measured (>= 8 skin vertices, as prof / core): the
        // -arcswinglog measure uses the leg from there (the bone-turning passes keep t0 above)
        int k0 = System.Array.FindIndex(bin, l => l.Count >= 8); float tSkin = k0 > 0 ? k0 / (float)Bins : 0f;
        var c = new Capsule { a = a, ea = a.InverseTransformPoint(E0), eb = a.InverseTransformPoint(E1), prof = prof, core = core, name = name, t0 = tSolid, ts0 = tSkin };
        if (keepSurface) c.surf = surf.ToArray();
        Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[ARCSWING] {0}: {1} skin vertices ({2}), axis moved {3:F3} / {4:F3} from the bone, radius by sixth {5} (core {7}), solid from {6:F2}, skin from {8:F2}",
            name, pts.Count, string.Join(" ", bin.Select(l => l.Count.ToString()).ToArray()), Vector3.Distance(E0, A), Vector3.Distance(E1, B),
            string.Join(" ", prof.Select(x => x.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)).ToArray()), c.t0, string.Join(" ", core.Select(x => x.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)).ToArray()), c.ts0));
        return c;
    }

    static void Fill(float[] a, float def)
    {
        var src = (float[])a.Clone();
        for (int k = 0; k < a.Length; k++)
        {
            if (src[k] >= 0f) continue;
            a[k] = def;
            for (int s = 1; s < a.Length; s++) { if (k - s >= 0 && src[k - s] >= 0f) { a[k] = src[k - s]; break; } if (k + s < a.Length && src[k + s] >= 0f) { a[k] = src[k + s]; break; } }
        }
    }

    static Vector3 Skin(SkinnedMeshRenderer r, Matrix4x4[] bp, BoneWeight w, Vector3 v)
    {
        Vector3 p = Vector3.zero;
        if (w.weight0 > 0f) p += (r.bones[w.boneIndex0].localToWorldMatrix * bp[w.boneIndex0]).MultiplyPoint3x4(v) * w.weight0;
        if (w.weight1 > 0f) p += (r.bones[w.boneIndex1].localToWorldMatrix * bp[w.boneIndex1]).MultiplyPoint3x4(v) * w.weight1;
        if (w.weight2 > 0f) p += (r.bones[w.boneIndex2].localToWorldMatrix * bp[w.boneIndex2]).MultiplyPoint3x4(v) * w.weight2;
        if (w.weight3 > 0f) p += (r.bones[w.boneIndex3].localToWorldMatrix * bp[w.boneIndex3]).MultiplyPoint3x4(v) * w.weight3;
        return p;
    }

    // signed clearance of point p from the capsule surface
    static float Dist(Capsule c, Vector3 p)
    {
        Vector3 A = c.A, AB = c.B - A;
        float t = Mathf.Clamp(Vector3.Dot(p - A, AB) / Mathf.Max(AB.sqrMagnitude, 1e-9f), c.t0, 1f);
        return Vector3.Distance(p, A + AB * t) - c.Rad(t);
    }


    Vector3 RootPos(Joint j) { return j.up.sim ? j.up.cur : j.up.t.position; }

    void Reset()
    {
        foreach (var j in joints)   // the side memory of particles, strand roots (RootStep) and a foreign root's shadows (j.xr)
        {
            if (j.cside != null) System.Array.Clear(j.cside, 0, j.cside.Length);
            if (j.rside != null) System.Array.Clear(j.rside, 0, j.rside.Length);
            if (j.xr != null) foreach (var s in j.xr) if (s.rside != null) System.Array.Clear(s.rside, 0, s.rside.Length);
        }
        foreach (var j in joints) { j.lmin = j.lmin0; j.lmax = j.lmax0; j.cur = j.prev = j.anim; j.fv = Vector3.zero; j.local = j.localPrev = WITP(j.anchor, j.anim); j.frame = j.rigid = j.frameW = WR(j.t); j.avel = Vector3.zero; j.lenMin = j.lenMin0; j.p0 = j.disp = j.anim; j.w2 = 0f; j.sv = Vector3.zero; j.elev = j.elev0; j.cW = -1f; j.cColl = null; j.cGround = false; j.rMoved = false; j.cEx = 0ul; if (j.xr != null) foreach (var s in j.xr) { s.rMoved = false; s.cEx = 0ul; } }
        acc = 0f; lastLocal.Clear(); gainNodes.Clear();   // a seek: the nodes' yaw and drop start again (no w2 from the jump, audit F-05)
        spaceHave = false;   // -arcswingspace: no carry across the seek (audit 3 M-2)
    }

    // All members in one go, from the first ArcSwing's LateUpdate each frame (the others return): each steps (Begin), then
    // each finishes (Finish: the measure). The members do not touch each other's bones.
    static readonly List<ArcSwing> live = new List<ArcSwing>(), going = new List<ArcSwing>(), liveSnap = new List<ArcSwing>();
    static int drivenFrame = -1;
    void OnEnable() { if (!live.Contains(this)) live.Add(this); }
    void OnDisable() { live.Remove(this); }

    static float frameT0 = -1f; static int frameN;
    void LateUpdate()
    {
        if (drivenFrame == Time.frameCount) return;
        drivenFrame = Time.frameCount;
        if (perfOn)   // -arcswingperf: real time per frame (whole player), every 120 frames
        {
            if (frameT0 < 0f) frameT0 = Time.realtimeSinceStartup;
            if (++frameN == 120) { Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[FRAMETIME] {0:F1} ms/frame real (song {1:F1} s)", (Time.realtimeSinceStartup - frameT0) * 1000f / 120f, director != null ? director.time : 0)); frameN = 0; frameT0 = Time.realtimeSinceStartup; }
        }
        going.Clear();
        liveSnap.Clear(); liveSnap.AddRange(live);   // a copy without a new array each frame (audit 3 M-3)
        foreach (var a in liveSnap)
        {
            bool held = false; long t0 = PT(), b0 = perfStat ? AllocB() : 0;
            try { held = a.Begin(); }
            catch (System.Exception e) { Debug.LogException(e); foreach (var c in a.legs) c.Free(); held = false; }
            if (held) going.Add(a);
            if (perfStat) { perfAllocB += System.Math.Max(0L, AllocB() - b0); PerfMember(a, PT() - t0); }
        }
        if (perfStat) PerfStatFrame(liveSnap.Count > 0 ? liveSnap[0].director : null);
        foreach (var a in going)
        {
            try { a.Finish(); }
            catch (System.Exception e) { Debug.LogException(e); }
            finally { foreach (var c in a.legs) c.Free(); }
        }
        PerfFrame(going.Count);
    }

    // the step; true when the member is mid-frame (legs held) and waits for Finish
    bool Begin()
    {
        if (director == null) return false;
        double time = director.time;
        // a seek (MvPlayer.SeekTo, any distance) or a jump of the clock starts the cloth again at the new time (audit 3.6: a
        // seek of 0.5 s or less used to keep the old velocities while playing and the old pose while paused)
        bool jump = (lastTime >= 0 && System.Math.Abs(time - lastTime) > 0.5) || seenSeek != MvPlayer.SeekCount;
        lastTime = time; seenSeek = MvPlayer.SeekCount;
        if (off) { HairFrame(); if (logOn && director.state == PlayState.Playing) Log(); return false; }
        bool paused = director.state != PlayState.Playing;
        if (init && !jump && paused) return false;   // paused: keep the last pose
        Perf(1, true);
        foreach (var c in legs) c.Hold();
        Frame(jump, paused);   // paused: a seek shows the reset pose at the new time (no step)
        Perf(1, false);
        return true;
    }

    void Finish()
    {
        if (logOn) Log();
    }

    int seenSeek = MvPlayer.SeekCount;
    // the drawn frame rate: the fixed capture clock (-record), vSync at the display rate, or the frame cap (none: above 60)
    static float DrawnHz()
    {
        if (Time.captureFramerate > 0) return Time.captureFramerate;
        if (QualitySettings.vSyncCount > 0) return (float)Screen.currentResolution.refreshRateRatio.value / QualitySettings.vSyncCount;
        return Application.targetFrameRate > 0 ? Application.targetFrameRate : float.MaxValue;
    }
    // the blend above 60 fps (Drawn), on a frame of dt seconds: a drawn rate above 60 and the frame shorter than the 60 Hz tick
    // (the steps then come at most one a frame with no backlog, so the leftover acc / tick is how far the frame is into the
    // next tick). Also SwingSim's arcade hair step at Hz 0 (ArcTickFrame).
    // 12-03 (user: the cloth "lagging a little" against the body): the test was this frame's dt alone. At a real clock near
    // 60 fps (frames of 15-20 ms around the 16.7 ms tick, hidden 144 Hz vSync run 91380, physics/smooth/NOTES.md) it flipped
    // every frame or two between the blend (drawn one step behind) and the frame's own step (drawn at the last step): the
    // drawn cloth jumped a part of a tick ahead, then back (29 of 325 frames, the drawn cloth clock's advance per real
    // advance sd 0.166). Now the frame time is smoothed (about 10 frames) with a 3 % hysteresis around the tick, so the blend
    // stays on through single long frames and only a sustained rate below 60 (48 fps on 144 Hz, the case above) draws each
    // step. A 60 fps clock (-record, 60 fps cap) never blends: unchanged.
    static float blendAvg = -1f; static int blendFrame = -1; static bool blendOn;
    internal static bool BlendFrame(float dt)
    {
        if (DrawnHz() <= 60.5f) return false;
        const float tick = 1f / 60f;
        if (blendFrame != Time.frameCount)
        {
            blendFrame = Time.frameCount;
            blendAvg = blendAvg < 0f ? dt : blendAvg + (Mathf.Min(dt, 0.1f) - blendAvg) * 0.1f;
            blendOn = blendOn ? blendAvg < tick * 1.03f : blendAvg < tick * 0.97f;
        }
        return blendOn;
    }
    float lastLerp = -1f;
    // -arcswingframelog <bone>,<t0>,<t1> (test aid): every drawn frame in [t0, t1) the bone's drawn end and its particle in
    // its anchor's frame (cm), with dt, the steps and the blend: `[ARCFRAME] member f t dt steps alpha drawn state`.
    // <bone> starting with '*': every simulated joint whose name contains the rest, one line a frame, each joint's drawn and
    // animated (rigid) position in the Hips frame (mm) after the Hips world position (mm): `[ARCFRAMES] member f t dt steps
    // alpha hips | drawn anim ...` (names once in `[ARCFRAMES] member names`)
    static readonly string[] frameLogArg = (ArcDance.Arg("-arcswingframelog") ?? "").Split(',');
    string frameLog = frameLogArg.Length == 3 ? frameLogArg[0] : null; Joint frameLogJ; Joint[] frameLogJs;
    float poseLogAt = float.TryParse(ArcDance.Arg("-arcswingposelog") ?? "", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out poseLogTmp) ? poseLogTmp : -1f; static float poseLogTmp;
    void FrameLog(int steps)
    {
        var IC = System.Globalization.CultureInfo.InvariantCulture;
        float t0, t1; if (!float.TryParse(frameLogArg[1], System.Globalization.NumberStyles.Float, IC, out t0) || !float.TryParse(frameLogArg[2], System.Globalization.NumberStyles.Float, IC, out t1)) { frameLog = null; return; }
        if (director.time < t0 || director.time >= t1) return;
        if (frameLog.StartsWith("*"))
        {
            var H = NodeBone("Bip001_Hips"); if (H == null) { frameLog = null; return; }
            if (frameLogJs == null)
            {
                frameLogJs = joints.Where(x => x.sim && x.t.name.Contains(frameLog.Substring(1))).ToArray();
                if (frameLogJs.Length == 0) { frameLog = null; return; }
                Debug.Log("[ARCFRAMES] member " + slotN + " names " + string.Join(" ", frameLogJs.Select(x => x.t.name)));
            }
            var sb = new System.Text.StringBuilder(); Vector3 h = H.position * 1000f;
            sb.Append(string.Format(IC, "[ARCFRAMES] member {0} f={1} t={2:F5} dt={3:F5} steps={4} alpha={5:F3} hips={6:F2},{7:F2},{8:F2} |", slotN, Time.frameCount, director.time, Time.deltaTime, steps, lastLerp, h.x, h.y, h.z));
            foreach (var j in frameLogJs)
            {
                Vector3 d = H.InverseTransformPoint(j.t.position) * 1000f, an = H.InverseTransformPoint(j.anim) * 1000f;
                sb.Append(string.Format(IC, " {0:F2},{1:F2},{2:F2},{3:F2},{4:F2},{5:F2}", d.x, d.y, d.z, an.x, an.y, an.z));
            }
            Debug.Log(sb.ToString()); return;
        }
        if (frameLogJ == null) { frameLogJ = joints.FirstOrDefault(x => x.sim && x.t.name == frameLog); if (frameLogJ == null) { frameLog = null; return; } }
        var j1 = frameLogJ; Vector3 d1 = j1.anchor.InverseTransformPoint(j1.t.position) * 100f, s1 = j1.anchor.InverseTransformPoint(j1.cur) * 100f, a1 = j1.anchor.position * 100f;
        Debug.Log(string.Format(IC, "[ARCFRAME] m{0} f={1} t={2:F5} dt={3:F5} steps={4} alpha={5:F3} drawn={6:F3},{7:F3},{8:F3} state={9:F3},{10:F3},{11:F3} anchor={12:F2},{13:F2},{14:F2} {15}",
            slotN, Time.frameCount, director.time, Time.deltaTime, steps, lastLerp, d1.x, d1.y, d1.z, s1.x, s1.y, s1.z, a1.x, a1.y, a1.z, j1.anchor.name));
    }
    // Each step on the body at its own tick (2026-11-25). The arcade steps once per 60 Hz frame on that frame's pose (ticks.csv: one call per 1/60 s,
    // BONE = the pose of that call). Here a frame of dt runs the steps whose ticks fell in it; tick s of the frame lies at
    // tau = (s + 1) tick - acc0 after the previous frame (acc0: the accumulator before this dt), so it gets the body at
    // w = tau / dt between the previous frame's pose and this one's (local rotations slerped, positions and scales lerped,
    // the outfit root in world space). Before, a 45 fps frame with 2 steps ran both on one pose (the second step saw no body
    // motion, the first all of it) and a 144 Hz frame's step saw 2 or 3 frames of motion as one tick: the cloth's own wobble
    // at real frame rates (physwork/fixes_20261125.md, Eli smoothness). At a 60 fps clock every tick falls on its frame
    // (w = 1): nothing changes.
    // Type 0 units link a foreign root too: Riko d122 top_tie (type 0, strand Bip001_Spine1 -> top_tie_DM_00_start, whose bone
    // parent is top_tie under the neck) is unit 2 of the arcade's capture (trace r1430: depth-0 particle = Bip001_Spine1, the
    // tie's 4 particles at depth 1-4 hang from it). Before, only types other than 0 and 8 linked one and the tie stayed rigid
    // through the bust.
    // f0730 aims a particle at its own strand's child (+0x298). A particle that is also the root of other units' strands (Leah
    // d200 top_sholder_R_DM_01: top_shoulder_R's joint, the root of top_frill_R_bind's 6 strands and top_cross_R) has several
    // child bones; the first one in the (unstable) depth sort became its child, often another unit's, and WrittenFrame then
    // kept the flag-0 frame: the drawn DM_01 stood 36-43 deg off the arcade's frame (trace 1930001, X along DM_01 -> DM_02 in
    // the arcade), the pad mesh 4-6 cm off. Now the own strand's child wins; each other unit's re-aim of the root (XRootsBuild)
    // takes that unit's first child of it.
    Transform bodyRoot; Transform[] bodyN; bool bodyHave;
    void SnapBody()
    {
        long pt = PT();
        if (vp != null) vp.Snap();
        PH(0, pt);
    }
    void BodyAt(float w) { long pt = PT(); if (vp != null) vp.BodyAt(w); PH(1, pt); }   // vpose: the cache only (no Transform, no leg hold: nothing reads the legs inside a step)
    void Frame(bool jump, bool paused)
    {
        if (vp != null) { vc = vp; vp.Begin(); }   // vpose: every pose read / write of this member goes to the cache until VFlush
        try { Frame0(jump, paused); }
        finally { vc = null; }
    }
    void Frame0(bool jump, bool paused)
    {
        AngEvApply();   // anim event 120 by dance clock (before this frame's reset / steps read +0x128)
        SnapBody(); if (jump || !init) bodyHave = false;
        if (vp != null) vp.BodyAt(1f);   // the cache on this frame's pose (the turned bones still hold last frame's drawn pose: PosePass resets them)
        PosePass();
        collAtCur = false;
        if (!init || jump) { CollPass(jump); collAtCur = true; }   // sub-pose: the colliders only for a step that runs on this pose
        bool reset = !init || jump;
        if (reset)
        {
            bool first = !init; if (first) CollBindLog(); init = true; Reset();
            // the song start (13d4a0 -> c8910 flag 8): ed650 mode 1 and the f6c60 settle; a seek (ours, no arcade reset there):
            // the mode-0 placement only, for the base angle offsets (effe0)
            if (first) { ArcReset(true); Settle(); Debug.Log("[ARCSETTLE] member " + slotN + ": t=" + director.time.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + " settled in " + settleSteps + " steps"); }
            else ArcReset(false);
        }
        FrameSteps(jump, paused, reset);
        if (bodyN != null) bodyHave = true;
    }
    // the body-driven pass before a step: bind under the posed body, the root drives, the animated pose (PosePass), the
    // colliders (CollPass)
    bool collAtCur;
    void PosePass() { long pt = PT(); PosePass0(); PH(2, pt); }
    void PosePass0()
    {
        long q0 = PT();
        foreach (var j in joints) if (j.sim || j.child != null) SetLR(j.t, j.vi, j.bindLocal);
        foreach (var j in joints) if (j.arc) SetLP(j.t, j.vi, j.bindPos);   // the stretched bones back to bind
        RootDrawReset();   // and the roots drawn at their collided point
        foreach (var s in skirts2) for (int i = 0; i < s.roots.Length; i++) SetLR(s.roots[i], s.bind[i]);
        foreach (var kv in sleeveBind) { SetLR(kv.Key, kv.Value.Key); SetLP(kv.Key, kv.Value.Value); }
        PH(11, q0); q0 = PT();
        if (logOn) SnapAnim();   // the measure's splay reference: bind under the posed body, before the root pre-passes (F-15)
        if (sleeves.Count > 0) DriveSleeves();   // the arcade turns these roots with the arm before its step (PhysicsUnitSleeve)
        if (skirts2.Count > 0) DriveSkirt2();   // and these with the thighs (PhysicsUnitSkirt2, f9200)
        if (cuffs.Count > 0) DriveCuffs();   // portB: and the cuff strand roots with the wrist (PhysicsUnitCuff, f9d70 / f99a0)
        PH(12, q0); q0 = PT();
        foreach (var j in joints) { j.anim = WP(j.t, j.vi); j.animRot = WR(j.t, j.vi); }   // bind under the posed body: the arcade's "animated" pose
        PH(13, q0);
    }

    // ---- vpose (audit 3 phase 3, perf, round3/perf.md): the member's pose in a C# cache ----
    // Before, every sub-step wrote the whole outfit skeleton into Unity (BodyAt: ~306 nodes, PosePass: the turned bones) and
    // read world poses back (each read walks the hierarchy), 3 to 5 times a frame. Now the outfit hierarchy (the root and
    // every .arch node with its ancestors, depth-first) is held as local TRS + lazily recomputed world matrices: BodyAt and
    // PosePass set locals in the cache, every pose read of the step path (WP / WR / WM / WTP / WITP) comes from it, the drawn
    // write-back sets it too, and VFlush writes the bones ArcSwing turns into Unity once a frame (local position and
    // rotation). The body bones are never written (they hold the frame's pose already). Same math as Unity's TRS chain
    // (world = parent world x TRS(local), world rotation = parent rotation x local); differences are float rounding.
    VPose vp; static VPose vc;   // vc: the cache of the member being stepped (null: the helpers use the Transforms)
    sealed class RefEq : IEqualityComparer<Transform>
    {
        public bool Equals(Transform a, Transform b) { return ReferenceEquals(a, b); }
        public int GetHashCode(Transform t) { return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(t); }
    }
    sealed class VPose
    {
        public Transform root; public Transform[] T; public int[] par, end; public bool[] lerp;
        public Vector3[] lp, ls, bpP, bcP, bpS, bcS; public Quaternion[] lr, bpR, bcR;
        public Matrix4x4[] wm, wmi; public Quaternion[] wr; public bool[] dirty, idirty;
        public readonly Dictionary<Transform, int> idx = new Dictionary<Transform, int>(new RefEq());   // by reference: no UnityEngine.Object equality on each lookup
        public Matrix4x4 parM = Matrix4x4.identity; public Quaternion parR = Quaternion.identity; Matrix4x4 parMi = Matrix4x4.identity;
        public Vector3 rpP, rcP; public Quaternion rpR, rcR; bool snapped;
        public int[] flush;   // the nodes ArcSwing writes (turned joints, Sleeve / Skirt2 roots and frames)
        public VPose(Transform root, IEnumerable<Transform> nodes)
        {
            this.root = root;
            var keep = new HashSet<Transform> { root }; var lerpSet = new HashSet<Transform>();
            foreach (var n in nodes)
            {
                if (n == null || n == root || !n.IsChildOf(root)) continue;
                lerpSet.Add(n);   // the old BodyAt set (bodyN): lerped between frames; their ancestors up to the root are held as they are
                for (var x = n; x != null && x != root; x = x.parent) if (!keep.Add(x)) break;
            }
            T = root.GetComponentsInChildren<Transform>(true).Where(keep.Contains).ToArray();   // depth-first: a subtree is a contiguous range
            int N = T.Length; par = new int[N]; end = new int[N]; lerp = new bool[N];
            for (int i = 0; i < N; i++) idx[T[i]] = i;
            for (int i = 0; i < N; i++) { int p; par[i] = i > 0 && idx.TryGetValue(T[i].parent, out p) ? p : -1; lerp[i] = lerpSet.Contains(T[i]); }
            for (int i = N - 1; i >= 0; i--) { end[i] = i + 1; for (int k = i + 1; k < N && par[k] >= 0 && IsUnder(k, i); k++) end[i] = k + 1; }
            lp = new Vector3[N]; ls = new Vector3[N]; lr = new Quaternion[N]; bpP = new Vector3[N]; bcP = new Vector3[N]; bpS = new Vector3[N]; bcS = new Vector3[N];
            bpR = new Quaternion[N]; bcR = new Quaternion[N]; wm = new Matrix4x4[N]; wmi = new Matrix4x4[N]; wr = new Quaternion[N]; dirty = new bool[N]; idirty = new bool[N];
            for (int i = 0; i < N; i++) dirty[i] = true;
        }
        bool IsUnder(int k, int i) { for (int x = par[k]; x >= 0; x = par[x]) if (x == i) return true; return false; }
        public void Begin()   // the root's parent this frame (nothing ArcSwing does moves it)
        {
            var p = root.parent; parM = p != null ? p.localToWorldMatrix : Matrix4x4.identity; parR = p != null ? p.rotation : Quaternion.identity; parMi = AffInv(parM);
        }
        public void Snap()   // as SnapBody: this frame's locals (the root as world position / rotation), the last frame's kept
        {
            var t0 = bpP; bpP = bcP; bcP = t0; var t1 = bpS; bpS = bcS; bcS = t1; var t2 = bpR; bpR = bcR; bcR = t2; rpP = rcP; rpR = rcR;
            for (int i = 1; i < T.Length; i++) { var t = T[i]; t.GetLocalPositionAndRotation(out bcP[i], out bcR[i]); bcS[i] = t.localScale; }   // one native call for both
            rcP = root.position; rcR = root.rotation; bcP[0] = root.localPosition; bcR[0] = root.localRotation; bcS[0] = root.localScale;
            if (!snapped) { snapped = true; rpP = rcP; rpR = rcR; System.Array.Copy(bcP, bpP, bcP.Length); System.Array.Copy(bcR, bpR, bcR.Length); System.Array.Copy(bcS, bpS, bcS.Length); }
        }
        public void BodyAt(float w)   // the root in world space, the .arch nodes' locals lerped / slerped, the rest as they are
        {
            int N = T.Length;
            if (w >= 1f) { for (int i = 0; i < N; i++) { lp[i] = bcP[i]; lr[i] = bcR[i]; ls[i] = bcS[i]; } }
            else
            {
                lr[0] = Quaternion.Inverse(parR) * Quaternion.Slerp(rpR, rcR, w); lp[0] = parMi.MultiplyPoint3x4(Vector3.Lerp(rpP, rcP, w)); ls[0] = bcS[0];   // SetPositionAndRotation
                for (int i = 1; i < N; i++)
                {
                    if (lerp[i]) { lp[i] = Vector3.Lerp(bpP[i], bcP[i], w); lr[i] = Quaternion.Slerp(bpR[i], bcR[i], w); ls[i] = Vector3.Lerp(bpS[i], bcS[i], w); }
                    else { lp[i] = bcP[i]; lr[i] = bcR[i]; ls[i] = bcS[i]; }
                }
            }
            for (int i = 0; i < N; i++) dirty[i] = true;
        }
        public Matrix4x4 M(int i) { if (dirty[i]) Fix(i); return wm[i]; }
        public Quaternion R(int i) { if (dirty[i]) Fix(i); return wr[i]; }
        public Vector3 P(int i) { if (dirty[i]) Fix(i); return new Vector3(wm[i].m03, wm[i].m13, wm[i].m23); }   // as M(i).GetColumn(3)
        public Matrix4x4 Mi(int i) { if (dirty[i]) Fix(i); if (idirty[i]) { wmi[i] = AffInv(wm[i]); idirty[i] = false; } return wmi[i]; }
        void Fix(int i)
        {
            int p = par[i];
            if (p >= 0) { wm[i] = M(p) * Matrix4x4.TRS(lp[i], lr[i], ls[i]); wr[i] = wr[p] * lr[i]; }
            else { wm[i] = parM * Matrix4x4.TRS(lp[i], lr[i], ls[i]); wr[i] = parR * lr[i]; }
            dirty[i] = false; idirty[i] = true;
        }
        void Dirty(int i) { for (int k = i; k < end[i]; k++) dirty[k] = true; }
        public void SetLR(int i, Quaternion q) { lr[i] = q; Dirty(i); }
        public void SetLP(int i, Vector3 v) { lp[i] = v; Dirty(i); }
        public void SetWR(int i, Quaternion q) { int p = par[i]; lr[i] = Quaternion.Inverse(p >= 0 ? R(p) : parR) * q; Dirty(i); }       // Transform.rotation =
        public void SetWP(int i, Vector3 v) { int p = par[i]; lp[i] = (p >= 0 ? Mi(p) : parMi).MultiplyPoint3x4(v); Dirty(i); }        // Transform.position =
        public Vector3 Lossy(int i) { var m = Matrix4x4.Rotate(Quaternion.Inverse(R(i))) * M(i); return new Vector3(m.m00, m.m11, m.m22); }   // as Transform.lossyScale
        public void Flush() { foreach (int i in flush) T[i].SetLocalPositionAndRotation(lp[i], lr[i]); }
    }
    static Matrix4x4 AffInv(Matrix4x4 m)   // inverse of an affine matrix (3x3 inverse, translation)
    {
        float a = m.m00, b = m.m01, c = m.m02, d = m.m10, e = m.m11, f = m.m12, g = m.m20, h = m.m21, k = m.m22;
        float A = e * k - f * h, B = f * g - d * k, C = d * h - e * g, det = a * A + b * B + c * C;
        if (det == 0f) return m.inverse;
        float s = 1f / det; var r = Matrix4x4.identity;
        r.m00 = A * s; r.m01 = (c * h - b * k) * s; r.m02 = (b * f - c * e) * s;
        r.m10 = B * s; r.m11 = (a * k - c * g) * s; r.m12 = (c * d - a * f) * s;
        r.m20 = C * s; r.m21 = (b * g - a * h) * s; r.m22 = (a * e - b * d) * s;
        float x = m.m03, y = m.m13, z = m.m23;
        r.m03 = -(r.m00 * x + r.m01 * y + r.m02 * z); r.m13 = -(r.m10 * x + r.m11 * y + r.m12 * z); r.m23 = -(r.m20 * x + r.m21 * y + r.m22 * z);
        return r;
    }
    void InitVPose()
    {
        if (bodyRoot == null) return;
        System.Func<Transform, int> V = x => { int k; return (object)x != null && vp.idx.TryGetValue(x, out k) ? k : -1; };
        var extra = new List<Transform>(bodyN);
        foreach (var j in joints) extra.Add(j.t);
        vp = new VPose(bodyRoot, extra);
        var fl = new HashSet<int>(); int i;
        foreach (var j in joints) if ((j.sim || j.child != null || j.arc || j.rcoll != null || j.claims != null) && vp.idx.TryGetValue(j.t, out i)) fl.Add(i);
        foreach (var s in skirts2) foreach (var r in s.roots) if (vp.idx.TryGetValue(r, out i)) fl.Add(i);
        foreach (var kv in sleeveBind) if (vp.idx.TryGetValue(kv.Key, out i)) fl.Add(i);
        vp.flush = fl.OrderBy(x => x).ToArray();
        foreach (var j in joints) { j.vi = V(j.t); j.va = V(j.anchor); j.vu = j.up != null ? V(j.up.t) : -1; }
        // the root shadows (built in LinkRoots, before this) read their bone through the cache too: with vi -1 they read the
        // Transform, i.e. the last flushed drawn pose, and RootDrawOn compounded its own move (d106 top_waist DM_11, 0.02 -> 1.3 m)
        foreach (var s in claimShadows.Concat(joints.Where(x => x.xr != null).SelectMany(x => x.xr))) s.vi = V(s.t);
        int outside = joints.Count(j => !vp.idx.ContainsKey(j.t) || !vp.idx.ContainsKey(j.anchor));
        Debug.Log("[ARCSWING] member " + slotN + " vpose: " + vp.T.Length + " nodes cached (" + bodyN.Length + " lerped), " + vp.flush.Length + " written once a frame" + (outside > 0 ? ", " + outside + " joints outside the cache (Transform reads)" : ""));
    }
    // the pose helpers: the cache of the member being stepped, else the Transform (build time, logs)
    static int VI(Transform t) { int i; return vc != null && (object)t != null && vc.idx.TryGetValue(t, out i) ? i : -1; }
    // the same with the index the joint holds (Joint.vi / va / vu): no lookup on the hot loops
    static Vector3 WP(Transform t, int i) { return vc != null && i >= 0 ? vc.P(i) : t.position; }
    static Quaternion WR(Transform t, int i) { return vc != null && i >= 0 ? vc.R(i) : t.rotation; }
    static Vector3 WTP(Transform t, int i, Vector3 p) { return vc != null && i >= 0 ? vc.M(i).MultiplyPoint3x4(p) : t.TransformPoint(p); }
    static Vector3 WITP(Transform t, int i, Vector3 p) { return vc != null && i >= 0 ? vc.Mi(i).MultiplyPoint3x4(p) : t.InverseTransformPoint(p); }
    static void SetLR(Transform t, int i, Quaternion q) { if (vc != null && i >= 0) vc.SetLR(i, q); else t.localRotation = q; }
    static void SetLP(Transform t, int i, Vector3 v) { if (vc != null && i >= 0) vc.SetLP(i, v); else t.localPosition = v; }
    static void SetWR(Transform t, int i, Quaternion q) { if (vc != null && i >= 0) vc.SetWR(i, q); else t.rotation = q; }
    static void SetWP(Transform t, int i, Vector3 v) { if (vc != null && i >= 0) vc.SetWP(i, v); else t.position = v; }
    static Matrix4x4 WM(Transform t) { int i = VI(t); return i >= 0 ? vc.M(i) : t.localToWorldMatrix; }
    static Vector3 WP(Transform t) { int i = VI(t); return i >= 0 ? (Vector3)vc.M(i).GetColumn(3) : t.position; }
    static Quaternion WR(Transform t) { int i = VI(t); return i >= 0 ? vc.R(i) : t.rotation; }
    static Vector3 WTP(Transform t, Vector3 p) { int i = VI(t); return i >= 0 ? vc.M(i).MultiplyPoint3x4(p) : t.TransformPoint(p); }
    static Vector3 WITP(Transform t, Vector3 p) { int i = VI(t); return i >= 0 ? vc.Mi(i).MultiplyPoint3x4(p) : t.InverseTransformPoint(p); }
    static Vector3 WTD(Transform t, Vector3 d) { int i = VI(t); return i >= 0 ? vc.R(i) * d : t.TransformDirection(d); }
    static Vector3 WITD(Transform t, Vector3 d) { int i = VI(t); return i >= 0 ? Quaternion.Inverse(vc.R(i)) * d : t.InverseTransformDirection(d); }
    static Vector3 WLossy(Transform t) { int i = VI(t); return i >= 0 ? vc.Lossy(i) : t.lossyScale; }
    static void SetLR(Transform t, Quaternion q) { int i = VI(t); if (i >= 0) vc.SetLR(i, q); else t.localRotation = q; }
    static void SetLP(Transform t, Vector3 v) { int i = VI(t); if (i >= 0) vc.SetLP(i, v); else t.localPosition = v; }
    static void SetWR(Transform t, Quaternion q) { int i = VI(t); if (i >= 0) vc.SetWR(i, q); else t.rotation = q; }
    static void SetWP(Transform t, Vector3 v) { int i = VI(t); if (i >= 0) vc.SetWP(i, v); else t.position = v; }
    void VFlush() { if (vc != null) { long pt = PT(); vc.Flush(); PH(6, pt); } }
    void CollPass(bool jump) { long pt = PT(); CollPass0(jump); PH(3, pt); }
    void CollPass0(bool jump)
    {
        long q0 = PT();
        PortBTrackers();   // portB: f5390 arm trackers + elbow weight, e9d60 forearm blocks (f68f0: before the colliders)
        hitHold = mhits.Count > 0 && init && !jump;   // after a reset (and on the first frame) every ManualHit starts from this pose
        if (colls.Count > 0) CollFrame();
        hitHold = false;
        PH(18, q0); q0 = PT();
        foreach (var c in colls) { if (PortBFrame(c)) continue; if (c.kind == 11) TorsoFrame(c); else if (c.kind == 12) GenFrame(c, false); }   // f68f0 collider loop: Front2 (df2e0) / Back (dc980) nodes, Flat3 (db040) on its bones, then the mesh (d99b0)
        PH(19, q0); q0 = PT();
        foreach (var c in colls) if (c.kind == 10 && !(init && !jump && GenFirst(c))) GenFrame(c, init && !jump);   // d99b0, once a frame before the steps (after a reset: the animated pose; M-6 above)
        PH(20, q0);
    }
    // The frame that resets the cloth adds nothing to the tick accumulator: the reset pose is time zero of the simulation, and that frame's dt is time before it (the first played frame
    // of a run has a real-time dt, e.g. 0.12 / 0.13 ms in two -record runs, step_tools/st_det_a / b: it shifted every later
    // sub-pose weight and made repeated runs differ by up to 2.3 mm, perf2.md open item 1, step.md item 2)
    static readonly bool CatchUp = ArcDance.Arg("-arcswingcatchup") == "1";
    void FrameSteps(bool jump, bool paused, bool reset = false)
    {

        // the tick: a fixed accumulator, the same for every frame rate. The arcade step runs one step per 1/60 s of game time
        // (TRUTH.md (b)). A short frame steps 0 times and the next one catches up (60 fps jitter no longer drops ticks, audit
        // 3.5); a hitch steps once (below). Paused (a seek): no step, the reset pose. With -arcswingcatchup 1 at 30 fps each
        // of the 2 steps gets half the frame's yaw (GainW2): what a 60 Hz simulation of the same motion sees, not half the impulse.
        // Hitch (item 20.3, traced): ll3.exe's loop 264be0 waits until QPC >= last + freq / 60 (timer +0x10 = 60), then sets
        // last = now (the overrun is not credited), ticks the timer once (33fb10: +0x44 = elapsed us * 60 / 1e6) and runs the app
        // update once (b9450: 26c700 dt = +0x44 / slow-mo divisor -> bbbc0 -> one f68f0, where dt only gates != 0). A long frame
        // is one physics step while the motion advances by the whole dt: no catch-up. Default: at most 1 step a frame, whole
        // ticks behind are dropped (the fraction is kept so that above 60 fps the steps still average 60 a second).
        // -arcswingcatchup 1: the old catch-up (up to 4 steps, then the rest dropped).
        int steps = 0; const float tick = 1f / 60f; float acc0 = acc, fdt = Time.deltaTime;
        if (!paused)
        {
            if (!reset) acc += Time.deltaTime;
            int cap = CatchUp ? 4 : 1;
            while (acc >= tick - 1e-5f && steps < cap) { acc -= tick; steps++; }
            if (acc >= tick - 1e-5f) acc = CatchUp ? 0f : acc % tick;   // still behind after the cap: the hitch's rest is dropped
        }
        lastSteps = steps;
        if (SpaceOn && spaceRoot != null)   // -arcswingspace 1 (test): the joints' state carried by the member root's motion
        {
            Matrix4x4 now = WM(spaceRoot);
            if (spaceHave) { var D = now * spacePrevInv; foreach (var j in joints) if (j.sim) { j.cur = D.MultiplyPoint3x4(j.cur); j.prev = D.MultiplyPoint3x4(j.prev); j.fv = D.MultiplyVector(j.fv); } }
            spacePrevInv = now.inverse; spaceHave = true;
        }
        Perf(0, true);
        bool subUsed = false, lastSub = false; bool canSub = bodyHave && !jump && fdt > 1e-6f;
        for (int s = 0; s < steps; s++)
        {
            float w = canSub ? Mathf.Clamp01(((s + 1) * tick - acc0) / fdt) : 1f; lastSub = w < 1f - 1e-4f;
            if (lastSub) { BodyAt(w); PosePass(); CollPass(jump); subUsed = true; }
            else
            {
                if (subUsed) { BodyAt(1f); PosePass(); subUsed = false; collAtCur = false; }
                if (!collAtCur) { CollPass(jump); collAtCur = true; }
            }
            long pt = PT();
            Step();
            long q1 = PT(); foreach (var j in joints) if (j.sim) { j.localPrev = j.local; j.local = WITP(j.anchor, j.va, j.cur); } PH(17, q1);   // drawn pose only
            PH(4, pt);
        }
        if (subUsed) { BodyAt(1f); PosePass(); }   // back on this frame's pose for the drawn bones (no colliders: nothing steps on it)
        // ...but the SIFAS hair (SwingSim, after this component) tests these colliders every frame: on a frame whose colliders are
        // not on this pose (sub-pose on, above 60 fps no step ran, or the last step was a sub-step) they are framed again, as
        // HairFrame does for a rigid outfit (audit 2026-11-28 #31: the hair met them at an earlier pose). Framing reads the
        // pose only (no cloth state), so the cloth is unchanged; at 60 fps every frame's step is on the frame pose.
        if (hairNeed && (subUsed || !collAtCur)) { HairFrame(); collAtCur = true; }
        Perf(0, false);
        long pd = PT(); Drawn(steps, lastSub); PH(5, pd);
        if (poseDumpAt.Length > 0) PoseDump();
    }
    void Drawn(int steps, bool lastSub)
    {
        const float tick = 1f / 60f;
        // drawn: at a drawn rate of 60 fps or less, the last step's pose, between 60 Hz steps carried by the anchor (the state
        // is not touched, audit F-14). Above 60 fps (display only, as SwingSim at Hz 60): one step
        // behind, the anchor-frame particle blended between the last two steps by the tick's leftover acc / tick, so the
        // cloth moves on every drawn frame instead of only on the frames that step (144 Hz: steps 0/1/0/1/1, the twitch).
        // Only on a frame shorter than the tick (BlendFrame): below 60 fps on a fast display each frame steps once and acc % tick
        // leaves an arbitrary fraction (48 fps on 144 Hz: 0.25, 0.5, 0.75, 0, the drawn cloth advanced 1.25, 1.25, 1.25, 0.25
        // ticks); such a frame draws its own step.
        bool lerp = BlendFrame(Time.deltaTime); float al = Mathf.Clamp01(acc / tick); lastLerp = lerp ? al : -1f;
        long q0 = PT();
        foreach (var j in joints) if (j.sim) j.disp = lerp ? WTP(j.anchor, j.va, Vector3.Lerp(j.localPrev, j.local, al)) : steps > 0 && !lastSub ? j.cur : WTP(j.anchor, j.va, j.local);
        PH(7, q0); q0 = PT();
        {   // f0730 write-back on the drawn particles (as WrittenFrame in Step): rigid chain from the root's bone
            foreach (var j in joints) if (j.claims != null)   // the table each unit's root particle takes, in unit order (as ClaimStep)
            {
                Quaternion q = WR(j.t, j.vi); Vector3 o = WP(j.t, j.vi);
                foreach (var c in j.claims) { c.seenD = q; if (!c.noAim && !c.noWrite) q = AimAt(q, c.child.offLocal, c.child.disp - o); }
            }
            if (sqJ != null) foreach (var j in sqJ) j.sqS = 1f;
            foreach (var j in joints) if (j.arc) j.rigidD = (j.cpUp ? j.up.frameW : j.up.arc ? j.up.rigidD : j.claim != null ? j.claim.seenD : WR(j.up.t, j.vu)) * j.relBind;   // edcc0, before any bone moves
            foreach (var j in joints)   // top-down
            {
                if (j.arc)
                {
                    if (j.ghost) continue;   // DblChain chain B: never written (f7550 writes chain A only)
                    if (j.noWrite) { SetWP(j.t, j.vi, j.anim); SetWR(j.t, j.vi, j.animRot); continue; }   // not written: the bone keeps its animated matrix
                    Vector3 pu = j.up.arc ? j.up.disp : WP(j.up.t, j.vu), b0 = j.rigidD * j.backLocal, b = pu - j.disp;   // ede90 flag 0
                    Quaternion f0 = b0.sqrMagnitude > 1e-12f && b.sqrMagnitude > 1e-12f ? Quaternion.FromToRotation(b0, b) * j.rigidD : j.rigidD;
                    SetWP(j.t, j.vi, j.disp); SetWR(j.t, j.vi, WrittenFrame(j, j.rigidD, f0, j.disp, x => x.disp));
                }
                else if (j.claims != null)   // a pinned root claimed by units: each unit that may re-aims and writes it in turn; the bone is the last write
                {
                    Quaternion q = WR(j.t, j.vi); Vector3 b = WP(j.t, j.vi), o = b; bool w = false, wp = false;
                    foreach (var c in j.claims) if (!c.noWrite)
                    {
                        // RootDrawOn: the point this unit's root collision moved it to (f01c0 -> efe30 put it in +0xd0, f0730 writes it)
                        if (RootDrawOn && c.shadow != null && c.shadow.rMoved && !(c.rst && !c.noAim)) { o = b + q * c.shadow.rL; wp = true; }
                        else if (RootDrawOn) o = b;
                        if (!c.noAim) { q = AimAt(q, c.child.offLocal, c.child.disp - o); w = true; }
                        if (j.sq != null) j.sqS = c.rst && !c.noAim && c.shadow != null && c.shadow.rMoved ? Squash(c.child, c.shadow.rD) : 1f;   // the bone is the last write
                    }
                    if (wp && o != b) SetWP(j.t, j.vi, o);
                    if (w) SetWR(j.t, j.vi, q);
                }
                else if (!j.noWrite && (RootMovedDraw(j) || (j.child != null && j.child.arc && !j.noAim)))   // a pinned root (f01c0: its bone, moved by its collision), re-aimed at its child
                {
                    if (RootMovedDraw(j)) SetWP(j.t, j.vi, WP(j.t, j.vi) + WR(j.t, j.vi) * j.rL);
                    if (j.child != null && j.child.arc && !j.noAim) { Quaternion q = WR(j.t, j.vi); SetWR(j.t, j.vi, WrittenFrame(j, q, q, WP(j.t, j.vi), x => x.disp)); }
                    if (j.sq != null && j.rMoved) j.sqS = Squash(j.child, j.rD);
                }
            }
        }
        PH(8, q0); q0 = PT();
        XRootsBuild();
        if (clothUs.Count > 0 || xrolls.Count > 0 || xAimOrds.Count > 0) ClothRoll();   // f35c0 (record +0x11f) on the drawn bones
        PH(9, q0);
        if (sqJ != null) foreach (var j in sqJ) { var v = new Vector3(j.sqS, 1f, 1f); if (j.sq.localScale != v) j.sq.localScale = v; }
        VFlush();   // vpose: the turned bones into Unity, once a frame; the logs below read the Transforms
        vc = null;
        if (frameLog != null) FrameLog(steps);
        if (poseLogAt >= 0f && director.time >= poseLogAt && NodeBone("Bip001_Hips") != null)
        {   // -arcswingposelog <t> (test aid): once, every strand bone of every unit: drawn and animated (rigid) position in the
            // Hips frame (cm), and the bone's turn off its animated direction (deg)
            poseLogAt = -1f; var IC = System.Globalization.CultureInfo.InvariantCulture; var sb = new System.Text.StringBuilder(); var H = NodeBone("Bip001_Hips");
            foreach (var j in joints)
            {
                Vector3 d = H.InverseTransformPoint(j.t.position) * 100f, a = H.InverseTransformPoint(j.anim) * 100f;
                sb.Append(string.Format(IC, "\n  {0} {1} sim={2} drawn={3:F2},{4:F2},{5:F2} anim={6:F2},{7:F2},{8:F2} c={9}", j.u != null ? j.u.name : "-", j.t.name, j.sim ? 1 : 0, d.x, d.y, d.z, a.x, a.y, a.z, j.coll != null ? j.coll.Length : 0));
                if (j.coll != null) foreach (var c in j.coll) if ((c.kind == 10 || c.kind == 11 || c.kind == 12) && c.gt != null)
                {   // GenHit: the triangle whose prism holds the particle (nearest plane): plane distance (cm, + = kept side) and
                    // whether that side faces away from the mesh centre (out=1)
                    Vector3 mc = Vector3.zero; foreach (var w in c.gw) mc += w; mc /= c.gw.Length; float bz = float.MaxValue; GTri bt = null;
                    foreach (var T in c.gt) { if (!T.valid) continue; var L = GLocal(T, j.cur); if (GRegion(T, L.x, L.y) < 0 && Mathf.Abs(L.z) < Mathf.Abs(bz)) { bz = L.z; bt = T; } }
                    if (bt != null) sb.Append(string.Format(IC, " gh[{0} tri {1}: {2:F2} out={3}]", c.name, bt.idx, bz * 100f, Vector3.Dot(bt.n, bt.c - mc) > 0f ? 1 : 0));
                    else sb.Append(" gh[" + c.name + " none]");
                }
            }
            foreach (var c in colls) if (c.kind == 10 && c.gj != null)
            {   // each GenHit node as the step sees it (particle position + frame) vs on the drawn bone (cm), and the frame's
                // turn off the drawn bone (deg)
                sb.Append("\n  GenHit " + c.name + ":");
                for (int k = 0; k < c.gb.Length; k++)
                {
                    var j = c.gj[k]; if (j == null) continue;
                    Quaternion fq = j.frameW;
                    Vector3 ps = (Matrix4x4.TRS(j.cur, fq, c.gb[k].lossyScale) * Mc).MultiplyPoint3x4(c.gl[k]), pd = (c.gb[k].localToWorldMatrix * Mc).MultiplyPoint3x4(c.gl[k]), ph = H.InverseTransformPoint(c.gw[k]) * 100f, pj = H.InverseTransformPoint(j.cur) * 100f;
                    sb.Append(string.Format(IC, " {0}:{1:F1}/{2:F0} n={3:F1},{4:F1},{5:F1} j={6:F1},{7:F1},{8:F1}", c.gb[k].name.Substring(Mathf.Max(0, c.gb[k].name.Length - 8)), Vector3.Distance(ps, pd) * 100f, Quaternion.Angle(fq, c.gb[k].rotation), ph.x, ph.y, ph.z, pj.x, pj.y, pj.z));
                }
            }
            foreach (var nb in new[] { "Bip001_Head", "Bip001_Neck", "Bip001_RightArm", "Bip001_RightForeArm", "Bip001_LeftArm", "Bip001_LeftForeArm", "Bip001_LeftUpLeg", "Bip001_LeftLeg", "Bip001_RightUpLeg", "Bip001_RightLeg" })
            {   // test aid: body bones in the same frame (set against the arcade trace's BONE table)
                var t = NodeBone(nb); if (t == null) continue; var hp = H.InverseTransformPoint(t.position) * 100f;
                sb.Append(string.Format(IC, "\n  bone {0} {1:F2},{2:F2},{3:F2}", nb, hp.x, hp.y, hp.z));
            }
            var cl = ArcDance.Arg("-arccolllog");   // -arccolllog <name,...> (test aid, with -arcswingposelog): those hoops' frames and the linked joints in them
            if (cl != null) foreach (var c in colls) if (c.kind == 1 && cl.Split(',').Contains(c.name))
            {
                Vector3 o = H.InverseTransformPoint(c.W.MultiplyPoint3x4(Vector3.zero)) * 100f, ax = H.InverseTransformDirection(((Vector3)c.W.GetColumn(0)).normalized);
                sb.Append(string.Format(IC, "\n  coll {0}: origin {1:F2},{2:F2},{3:F2} axis {4:F3},{5:F3},{6:F3} x {7:F3}..{8:F3} a {9:F3} tan {10:F3} |Y| {11:F3} |Z| {12:F3}", c.name, o.x, o.y, o.z, ax.x, ax.y, ax.z, c.xmin, c.xmax, c.a, c.tanc,
                    ((Vector3)c.W.GetColumn(1)).magnitude, ((Vector3)c.W.GetColumn(2)).magnitude));
                foreach (var j in joints) if (j.coll != null && j.coll.Contains(c))
                    foreach (var pp in new[] { j.cur, j.anim })
                    {
                        Vector3 q = c.Wi.MultiplyPoint3x4(pp); float m = new Vector2(q.y, q.z).magnitude, r = c.a + Mathf.Clamp(q.x, c.xmin, c.xmax) * c.tanc;
                        sb.Append(string.Format(IC, "\n    {0} {1}: x {2:F3} m {3:F3} r(x) {4:F3}", j.t.name, pp == j.cur ? "cur" : "anim", q.x, m, r));
                    }
            }
            Debug.Log("[ARCPOSE] member " + slotN + " at " + director.time.ToString("F3", IC) + " frame " + H.name + ":" + sb);
        }
        foreach (var j in joints) if (j.child != null && Traced(j.child)) physLocal = j.t.localRotation;
        if (!torsoLogged && torsoLogAt >= 0f && director.time >= torsoLogAt)
        {   // -arcswingtorsolog <t> (test aid): once, every simulated torso joint: from its animated position (cm), the bone's turn
            // from its animated direction (deg), where its drawn bone end is vs the joint (cm)
            torsoLogged = true; var sb = new System.Text.StringBuilder();
            foreach (var j in joints) if (j.sim && j.torso)
                sb.Append(string.Format(System.Globalization.CultureInfo.InvariantCulture, "\n  {0} dev={1:F1} turn={2:F0} drawn={3:F1} len={4:F3} dSpine1(up,front,side)={5} fv={6:F2} v={7:F2}", j.t.name, Vector3.Distance(j.cur, j.anim) * 100f,
                    Vector3.Angle(j.cur - RootPos(j), j.anim - j.up.anim), Vector3.Distance(j.t.position, j.cur) * 100f, j.len,
                    (Mc.inverse.MultiplyVector(j.anchor.InverseTransformDirection(j.cur - j.anim)) * 100f).ToString("F1"), j.fv.magnitude * 100f, (j.cur - j.prev).magnitude * 100f));
            Debug.Log("[ARCCOLL] member " + slotN + " torso joints at " + director.time.ToString("F2") + ":" + sb);
        }
        if (armCaps.Count > 0 && director.state == PlayState.Playing) ArmLog();
        if (DevLogOn && director.state == PlayState.Playing) DevLog();
    }

    // -arcarmlog (measure, test aid): the arm-driven units' cloth (strand bones of the units with a "sleeve" record:
    // Nico's capelet halves, collar ends; Eli's collar and ribbons) against the upper arms. Each upper arm is a capsule
    // fitted to its own skin at bind (Measure, as the legs); a cloth vertex (>= 0.5 weight on those bones) clips when it is
    // more than 0.5 cm inside the arm's core (p25 skin distance), between 15 % and 95 % of the arm (the cloth rests on the
    // shoulder at the arm's root). Logged per 0.5 s window: `[ARCARMLOG] member <slot> t= ain=<worst frame count>
    // adepth=<deepest cm>`.
    static readonly bool ArmLogOn = ArcDance.Arg("-arcarmlog") != null;
    readonly List<Capsule> armCaps = new List<Capsule>();
    readonly List<KeyValuePair<SkinnedMeshRenderer, int>> armCloth = new List<KeyValuePair<SkinnedMeshRenderer, int>>();
    readonly Dictionary<SkinnedMeshRenderer, Matrix4x4[]> armBp = new Dictionary<SkinnedMeshRenderer, Matrix4x4[]>();
    readonly Dictionary<SkinnedMeshRenderer, BoneWeight[]> armBw = new Dictionary<SkinnedMeshRenderer, BoneWeight[]>();
    readonly Dictionary<SkinnedMeshRenderer, Vector3[]> armV = new Dictionary<SkinnedMeshRenderer, Vector3[]>();
    int armWin = -1, armIn, armInX; float armDepth; float[] armBind;   // armBind: each vertex's depth on the first logged frame (bind contact, F-15)

    void InitArmLog(List<Unit> units, Dictionary<string, Transform> byName, SkinnedMeshRenderer[] smrs, int member)
    {
        var bones = new HashSet<Transform>();
        foreach (var u in units) if (u.sleeve != null) foreach (var s in u.strands) foreach (var n in s) { Transform t; if (byName.TryGetValue(n, out t) && !t.name.StartsWith("Bip001_")) bones.Add(t); }
        if (bones.Count == 0) return;
        foreach (var S in new[] { "Left", "Right" })
        {
            Transform a, b; if (!byName.TryGetValue("Bip001_" + S + "UpperArm", out a) && !byName.TryGetValue("Bip001_" + S + "Arm", out a)) continue;
            if (!byName.TryGetValue("Bip001_" + S + "ForeArm", out b)) continue;
            // the arm skin can hang on twist bones under the upper arm: every bone under it but not under the forearm, and the forearm
            var own = new HashSet<Transform>(a.GetComponentsInChildren<Transform>(true).Where(x => x == b || !x.IsChildOf(b)));
            armCaps.Add(Measure(S + " upper arm", a, b, smrs, bones, false, own));
        }
        foreach (var r in smrs)
        {
            var on = r.bones.Select(x => bones.Contains(x)).ToArray(); if (!on.Any(x => x)) continue;
            var m = r.sharedMesh; var bw = m.boneWeights; int n0 = armCloth.Count;
            for (int i = 0; i < bw.Length; i++)
            {
                var w = bw[i]; float wt = (on[w.boneIndex0] ? w.weight0 : 0f) + (on[w.boneIndex1] ? w.weight1 : 0f) + (on[w.boneIndex2] ? w.weight2 : 0f) + (on[w.boneIndex3] ? w.weight3 : 0f);
                if (wt >= 0.5f) armCloth.Add(new KeyValuePair<SkinnedMeshRenderer, int>(r, i));
            }
            if (armCloth.Count > n0) { armBp[r] = m.bindposes; armBw[r] = bw; armV[r] = m.vertices; }
        }
        Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[ARCARMLOG] member {0}: {1} cloth vertices on {2} arm-driven bones; arms {3}", member, armCloth.Count, bones.Count,
            string.Join(", ", armCaps.Select(c => string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0} core {1:F3}-{2:F3}", c.name, c.core.Min(), c.core.Max())).ToArray())));
    }

    void ArmLog()
    {
        int win = (int)(director.time * 2.0);
        if (win != armWin)
        {
            if (armWin >= 0) Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[ARCARMLOG] member {0} t={1:F1} ain={2} adepth={3:F1} ainx={4}", slotN, armWin * 0.5f, armIn, armDepth * 100f, armInX));
            armWin = win; armIn = 0; armDepth = 0f; armInX = 0;
        }
        int n = 0, nx = 0; bool first = armBind == null; if (first) armBind = new float[armCloth.Count];
        for (int k = 0; k < armCloth.Count; k++)
        {
            var kv = armCloth[k]; var r = kv.Key; Vector3 p = Skin(r, armBp[r], armBw[r][kv.Value], armV[r][kv.Value]);
            float dm = -1f;
            foreach (var c in armCaps)
            {
                Vector3 A = c.A, B = c.B, AB = B - A; float t = Vector3.Dot(p - A, AB) / AB.sqrMagnitude;
                if (t < 0.15f || t > 0.95f) continue;
                float d = c.Core(t) - 0.005f - Vector3.Distance(p, A + AB * t);
                dm = Mathf.Max(dm, d);
            }
            if (first) armBind[k] = Mathf.Max(0f, dm);
            if (dm > 0f) { n++; armDepth = Mathf.Max(armDepth, dm); }
            if (dm - armBind[k] > 0.005f) nx++;   // ainx: deeper than at bind by more than 0.5 cm
        }
        armIn = Mathf.Max(armIn, n); armInX = Mathf.Max(armInX, nx);
    }

    // -arcswingperf (test aid): ms per frame, all members, of the steps and the push (CPU side), logged every 120 frames
    static readonly bool perfOn = ArcDance.Arg("-arcswingperf") != null;
    // (all passes: Begin, i.e. the root pre-passes, the colliders' frame, the steps, the drawn pose and bone write-back, the
    // cloth roll; the steps alone as before)
    static readonly System.Diagnostics.Stopwatch[] perfW = { new System.Diagnostics.Stopwatch(), new System.Diagnostics.Stopwatch() };
    static int perfN;
    static void Perf(int k, bool start) { if (!perfOn) return; if (start) perfW[k].Start(); else perfW[k].Stop(); }
    static void PerfFrame(int members)   // once a frame, after every member
    {
        if (!perfOn || members == 0 || ++perfN % 120 != 0) return;
        Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[ARCSWINGPERF] ms/frame, {0} members: all passes {1:F3} (per member {2:F3}), of that the steps {3:F3}",
            members, perfW[1].Elapsed.TotalMilliseconds / 120, perfW[1].Elapsed.TotalMilliseconds / 120 / members, perfW[0].Elapsed.TotalMilliseconds / 120));
        foreach (var w in perfW) w.Reset();
    }

    // -arcperf <t0>,<t1> (test aid, audit 3 phase 3): every drawn frame with song time in [t0, t1): the CPU time of each member's
    // ArcSwing pass (Begin: pre-passes, colliders, steps, drawn pose, write-back), of every SwingSim (Update + LateUpdate, the
    // LateUpdate counted in the next frame), and of the ArcSwing phases summed over the members. At t1, once:
    // `[ARCPERF] <key> n=<frames> mean=<ms> p95=<ms> max=<ms>`; "arc all" / "phys all" also split by frames with and without a
    // step. Stopwatch ticks; nothing else changes.
    static readonly float[] perfWin = PerfWin(ArcDance.Arg("-arcperf"));
    static readonly bool perfStat = perfWin != null;
    static float[] PerfWin(string a)
    {
        if (a == null) return null; var s = a.Split(','); float t0, t1; var IC = System.Globalization.CultureInfo.InvariantCulture;
        return s.Length == 2 && float.TryParse(s[0], System.Globalization.NumberStyles.Float, IC, out t0) && float.TryParse(s[1], System.Globalization.NumberStyles.Float, IC, out t1) ? new[] { t0, t1 } : null;
    }
    // the per-frame test-aid times, parsed once (ArcDance.Arg copies the whole command line each call: an allocation every
    // frame per member; audit 3 M-3)
    static float ArgT(string n) { float v; return float.TryParse(ArcDance.Arg(n) ?? "", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) ? v : -1f; }
    static readonly float sleeveLogAt = ArgT("-arcsleevelog"), torsoLogAt = ArgT("-arcswingtorsolog");
    static long PT() { return perfStat ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L; }
    static void PH(int k, long t0) { if (perfStat) phT[k] += System.Diagnostics.Stopwatch.GetTimestamp() - t0; }
    static readonly string[] phName = { "ph snap", "ph bodyAt", "ph pose", "ph coll", "ph step", "ph draw", "ph flush", "sub draw.disp", "sub draw.write", "sub draw.roll", "sub draw.tail", "sub pose.reset", "sub pose.drive", "sub pose.anim", "sub step.gen", "sub step.arc", "sub step.side+frames", "sub step.local", "sub coll.frame", "sub coll.torso+flat3", "sub coll.gen" };
    static readonly long[] phT = new long[21];
    static readonly Dictionary<string, List<float>> perfS = new Dictionary<string, List<float>>();
    static readonly Dictionary<object, string> swingKey = new Dictionary<object, string>();
    static readonly Dictionary<string, long> swingNow = new Dictionary<string, long>();
    static readonly List<string> perfMemKeys = new List<string>(); static readonly List<long> perfMemT = new List<long>();
    static bool perfDone; static int perfSteps;
    public static bool PerfOnStat { get { return perfStat; } }
    public static long PerfT() { return PT(); }
    public static void PerfSwing(object who, long ticks)   // SwingSim: its time this frame
    {
        string k; if (!swingKey.TryGetValue(who, out k)) { k = "swing " + (who is Component ? ((Component)who).gameObject.name : "?") + "#" + swingKey.Count; swingKey[who] = k; }
        long v; swingNow.TryGetValue(k, out v); swingNow[k] = v + ticks;
    }
    // -arcperf: growth of the Mono heap over the members' Begin this frame (GC.GetAllocatedBytesForCurrentThread reads 0 in this
    // player); a GC inside the frame reads as no growth
    static long perfAllocB;
    static long AllocB() { return UnityEngine.Profiling.Profiler.GetMonoUsedSizeLong(); }
    static void PerfMember(ArcSwing a, long ticks) { perfMemKeys.Add("arc m" + a.slotN); perfMemT.Add(ticks); perfSteps = Mathf.Max(perfSteps, a.lastSteps); }
    static void PerfAdd(string k, float ms) { List<float> l; if (!perfS.TryGetValue(k, out l)) perfS[k] = l = new List<float>(); l.Add(ms); }
    static void PerfStatFrame(PlayableDirector d)
    {
        double ms = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        bool inWin = !perfDone && d != null && d.state == PlayState.Playing && d.time >= perfWin[0] && d.time < perfWin[1];
        if (inWin)
        {
            long arc = 0, sw = 0;
            for (int i = 0; i < perfMemKeys.Count; i++) { PerfAdd(perfMemKeys[i], (float)(perfMemT[i] * ms)); arc += perfMemT[i]; }
            foreach (var kv in swingNow) { PerfAdd(kv.Key, (float)(kv.Value * ms)); sw += kv.Value; }
            PerfAdd("arc alloc bytes", perfAllocB);
            PerfAdd("arc all", (float)(arc * ms)); PerfAdd("swing all", (float)(sw * ms)); PerfAdd("phys all", (float)((arc + sw) * ms));
            PerfAdd(perfSteps > 0 ? "arc all, step frames" : "arc all, no-step frames", (float)(arc * ms));
            PerfAdd(perfSteps > 0 ? "phys all, step frames" : "phys all, no-step frames", (float)((arc + sw) * ms));
            for (int k = 0; k < phT.Length; k++) PerfAdd(phName[k], (float)(phT[k] * ms));
        }
        else if (!perfDone && d != null && d.time >= perfWin[1] && perfS.Count > 0)
        {
            perfDone = true; var IC = System.Globalization.CultureInfo.InvariantCulture; var sb = new System.Text.StringBuilder();
            sb.Append(string.Format(IC, "[ARCPERF] song {0:F1}..{1:F1} s, {2} members, drawn {3:F0} Hz", perfWin[0], perfWin[1], perfMemKeys.Count, DrawnHz()));
            foreach (var kv in perfS.OrderBy(x => x.Key, System.StringComparer.Ordinal))
            {
                var l = kv.Value.OrderBy(x => x).ToList();
                sb.Append(string.Format(IC, "\n[ARCPERF] {0}: n={1} mean={2:F4} p95={3:F4} max={4:F4}", kv.Key, l.Count, l.Average(), l[Mathf.Min(l.Count - 1, (int)(l.Count * 0.95f))], l[l.Count - 1]));
            }
            Debug.Log(sb.ToString());
        }
        perfAllocB = 0;
        perfMemKeys.Clear(); perfMemT.Clear(); swingNow.Clear(); System.Array.Clear(phT, 0, phT.Length); perfSteps = 0;
    }

    // -arcswingposedump <t>,<t>,... (test aid, regression of the perf refactor): at the first drawn frame at or after each song
    // time, every joint of every member in world space at full float precision ("R"): its particle (cur), previous (prev),
    // animated pose (anim), drawn bone position and rotation: `[ARCDUMP] m<slot> <t index> <joint index> <name> ...`
    static readonly float[] poseDumpAt = (ArcDance.Arg("-arcswingposedump") ?? "").Split(',').Select(x => { float v; return float.TryParse(x, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) ? v : -1f; }).Where(v => v >= 0f).ToArray();
    int poseDumpNext;
    void PoseDump()
    {
        if (poseDumpNext >= poseDumpAt.Length || director.time < poseDumpAt[poseDumpNext]) return;
        var IC = System.Globalization.CultureInfo.InvariantCulture; var sb = new System.Text.StringBuilder();
        System.Func<Vector3, string> V = v => v.x.ToString("R", IC) + "," + v.y.ToString("R", IC) + "," + v.z.ToString("R", IC);
        for (int i = 0; i < joints.Count; i++)
        {
            var j = joints[i]; var q = j.t.rotation;
            sb.Append(string.Format(IC, "\n[ARCDUMP] m{0} {1} {2} {3} sim={4} cur={5} prev={6} anim={7} drawn={8} rot={9},{10},{11},{12}", slotN, poseDumpNext, i, j.t.name, j.sim ? 1 : 0,
                V(j.cur), V(j.prev), V(j.anim), V(j.t.position), q.x.ToString("R", IC), q.y.ToString("R", IC), q.z.ToString("R", IC), q.w.ToString("R", IC)));
            if (j.arc) sb.Append(string.Format(IC, " v={0} fv={1} w2={2} frc={3} len={4},{5} lmin={6} lmax={7} chit={8:X}", V(j.avel), V(j.fv), j.w2.ToString("R", IC), V(j.frc), j.lenMin.ToString("R", IC), j.lenMax.ToString("R", IC), V(j.lmin), V(j.lmax), j.cHit));   // live box bounds (+0x208 / +0x214, arcade axes) and the colliders hit this step
            if (j.arc) { System.Func<Quaternion, string> Q = r => r.x.ToString("R", IC) + "," + r.y.ToString("R", IC) + "," + r.z.ToString("R", IC) + "," + r.w.ToString("R", IC); sb.Append(" fw=" + Q(j.frameW) + " sq=" + Q(j.seenQ) + " up=" + (j.up != null ? j.up.t.name : "-")); }   // written frame, the parent frame its last step saw, its parent joint   // the step terms (arcade +0x170 / +0x17c / +0x194 / eec00 / +0x238 / +0x240)
            // the root collision of the last step (f01c0 -> efe30): per collision (own / claim shadow / foreign shadow) its unit, the moved point, the collider
            var rs = new List<Joint>(); if (j.rcoll != null) rs.Add(j); if (j.claims != null) foreach (var c in j.claims) if (c.shadow != null) rs.Add(c.shadow); if (j.xr != null) rs.AddRange(j.xr);
            foreach (var r in rs) sb.Append(string.Format(IC, " root[{0}]={1}:{2}:{3}", r.ru != null ? r.ru.name : "-", r.rMoved ? 1 : 0, V(r.rP), r.cColl != null ? r.cColl.name : "-"));
        }
        foreach (var c in colls) if (c.kind == 8)   // the Legs hulls of the last collider pass (LegsFrame): per leg the hull frame (origin = thigh point T_i), length, radii
            for (int i = 0; i < 2; i++)
                sb.Append(string.Format(IC, "\n[ARCLEGS] m{0} {1} {2} {3} o={4} x={5} y={6} z={7} len={8} r0={9} r1={10} ws={11}", slotN, poseDumpNext, c.name, i,
                    V(c.LW[i].GetColumn(3)), V(c.LW[i].GetColumn(0)), V(c.LW[i].GetColumn(1)), V(c.LW[i].GetColumn(2)), c.llen[i].ToString("R", IC), c.lr0[i].ToString("R", IC), c.lr1[i].ToString("R", IC), c.ws.ToString("R", IC)));
        var cl = ArcDance.Arg("-arccolllog");   // with -arccolllog <name,...> (test aid, HAIRARM.md): those hoops' frames of the last collider pass (world
        // columns) and every linked joint's particle in the hoop frame, set against the arcade's COLL +0x88 / +0xc8 per step
        if (cl != null) foreach (var c in colls) if (c.kind == 1 && cl.Split(',').Contains(c.name))
        {
            sb.Append(string.Format(IC, "\n[ARCDUMPC] m{0} {1} {2} W={3};{4};{5};{6} a={7} xmin={8} xmax={9} tan={10}", slotN, poseDumpNext, c.name, V(c.W.GetColumn(0)), V(c.W.GetColumn(1)),
                V(c.W.GetColumn(2)), V(c.W.GetColumn(3)), c.a.ToString("R", IC), c.xmin.ToString("R", IC), c.xmax.ToString("R", IC), c.tanc.ToString("R", IC)));
            foreach (var j in joints) if (j.sim && j.coll != null && j.coll.Contains(c))
                sb.Append(string.Format(IC, "\n[ARCDUMPC] m{0} {1} {2} j {3} q={4}", slotN, poseDumpNext, c.name, j.t.name, V(c.Wi.MultiplyPoint3x4(j.cur))));
        }
        foreach (var nb in new[] { "Bip001_Spine1", "Bip001_Neck", "Bip001_Head", "Bip001_RightArm", "Bip001_RightForeArm", "Bip001_LeftArm", "Bip001_LeftForeArm" })
        {   // body bones (world, arcade frame = the bone's matrix * Mc), for the same frames on the arcade's BONE table
            var t = NodeBone(nb); if (t == null) continue; var m = t.localToWorldMatrix * Mc;
            sb.Append(string.Format(IC, "\n[ARCDUMPB] m{0} {1} {2} M={3};{4};{5};{6}", slotN, poseDumpNext, nb, V(m.GetColumn(0)), V(m.GetColumn(1)), V(m.GetColumn(2)), V(m.GetColumn(3))));
        }
        Debug.Log("[ARCDUMP] m" + slotN + " t=" + director.time.ToString("R", IC) + " frame " + Time.frameCount + sb);
        MeshDump();
        poseDumpNext++;
    }
    // -arcswingposedump with -arcdumprig <dir> (test aid): the drawn skinned meshes of this member at the dump, world space, as
    // <dir>/skin_m<slot>_<dump>.bin: per mesh i32 name length, name (ascii), i32 vertex count, count * 3 f32 (mesh vertex order)
    SkinnedMeshRenderer[] dumpSmrs;
    void MeshDump()
    {
        string dir = ArcDance.Arg("-arcdumprig"); if (string.IsNullOrEmpty(dir) || dumpSmrs == null) return;
        try
        {
            System.IO.Directory.CreateDirectory(dir);
            using (var w = new System.IO.BinaryWriter(System.IO.File.Create(System.IO.Path.Combine(dir, "skin_m" + slotN + "_" + poseDumpNext + ".bin"))))
            {
                var m = new Mesh();
                foreach (var r in dumpSmrs)
                {
                    if (r == null || r.sharedMesh == null) continue;
                    r.BakeMesh(m, true);
                    var M = Matrix4x4.TRS(r.transform.position, r.transform.rotation, Vector3.one); var vs = m.vertices;
                    var nm = System.Text.Encoding.ASCII.GetBytes(r.sharedMesh.name); w.Write(nm.Length); w.Write(nm); w.Write(vs.Length);
                    foreach (var v in vs) { var p = M.MultiplyPoint3x4(v); w.Write(p.x); w.Write(p.y); w.Write(p.z); }
                }
                UnityEngine.Object.Destroy(m);
            }
        }
        catch (System.Exception e) { Debug.LogWarning("[ARCDUMP] mesh dump: " + e.Message); }
    }

    // The arcade particle step for every simulated strand (since 2026-11-24 the only step)
    // ll3.exe f0730 / f0320 (ARC_COLLISION.md 3d). Parent before child. Velocity (eeab0:
    // v += pos - prev, v *= inertia, pos += v), gain (eead0), force, the shape pull to the bind offset in the parent
    // particle's frame (ef240 / edcc0), then box limits around that target in the parent's axes and the length range
    // (ef860 / ef710 / ebd60), the linked colliders (efd10), the shortest length remembered (efbf0), the frame re-aimed back
    // at the parent from the rigid chain (ede90 flag 0). Per bone the merged P from phys.json "bones". These joints get no
    // 50 deg cone, no relative cone, no leg capsules, no length snap; the drawn bones stretch to the particles as the
    // arcade writes them (f0730). The cloth limit level (f83e0) scales the outward limit of the first particles and the gain
    // (ClothLimitLevel). Since ported: the arm-scale limits (ef450, ArcSwingPortB.cs), the contact velocity (carry, below) and efaf0 (ArcBounds).
    int dressId = -1, partId;   // partId: the arcade dance part this slot plays (ArcDance.PartId), whose motion carries the anim events

    // Anim event 120 (traced 12-08, notes/overnight/agents_1208/trc.md item 4; table ArcAngEv.cs, notes/overnight/trc/gen_angev.py):
    // the member's live motion (ACGP) names a node id and 3 angles; 0x1400d4030 resolves the id in her costume's BMD id table
    // (not found: nothing), and every unit calls ec7d0 on its particles on that node: +0x128 = (sgn(a) L (1 - cos a), L sin b,
    // L sin c), a / b / c = event angles + the particle's base angles, L = +0x18c; flags +0x1fc |= 0x20 (|= 0x40 when the x term
    // is 0; all terms 0: &= ~0x60). A later event on the node replaces it; the song start (c8910 -> slot +0x28, ec980) puts the
    // base back. Only the China (d006), School (d003 / d303), Blazers (d010) and d001 costumes of c02-c09 hold the ids, on 12
    // μ's songs. Applied here by dance clock (ArcProps: ACGP frame = (director time + ArcDance.Offset) x 60), stateless on
    // a seek back. Each row fires at its frame + ArcAngEv.EvD ticks: the motion's event player runs twice per tick (13d6c0, then
    // fe6f0) and 2fe200 stops a call after one command while the player's byte +0x61 is set (13d6c0 sets it after its call),
    // so a frame with more than 2 commands fires the rest one tick later (hooked, a080 5900 / 7350 / 7770; see gen_angev.py).
    struct AngEvRow { public int frame, fire; public Joint[] js; public Vector3 a; }
    List<AngEvRow> angEv; int angEvNext; double angEvClock = double.MinValue;
    void InitAngEv(List<Joint> all, int member)
    {
        if (partId <= 0 || hairDir == null) return;
        var dance = ArcDance.DanceDir; if (dance == null || !Directory.Exists(dance)) return;   // the events go with the arcade dance
        // the dance's own camera file is <music id>.arcc (audit 12-08: take the numeric one if a folder ever holds others)
        int music = 0; var cam = Directory.GetFiles(dance, "*.arcc").FirstOrDefault(f => int.TryParse(Path.GetFileNameWithoutExtension(f), out music));
        if (cam == null) return;
        int arcMember = partId >= 101 && partId <= 109 ? partId - 90 : partId;   // the part's file id (arc_dance.py: arcade c11-c19 = SIFAS 101-109)
        string outfit = Path.GetFileName(hairDir);
        var names = new Dictionary<int, string>();
        for (int i = 0; i + 2 < ArcAngEv.Names.Length; i += 3) if (ArcAngEv.Names[i] == outfit) names[int.Parse(ArcAngEv.Names[i + 1])] = ArcAngEv.Names[i + 2];
        if (names.Count == 0) return;
        var rows = new List<AngEvRow>(); var log = new System.Text.StringBuilder();
        for (int k = 0; k * 4 + 3 < ArcAngEv.EvI.Length; k++)
        {
            int o = k * 4; string nm;
            if (ArcAngEv.EvI[o] != music || ArcAngEv.EvI[o + 1] != arcMember || !names.TryGetValue(ArcAngEv.EvI[o + 3], out nm)) continue;
            var js = all.Where(j => j.arc && j.t.name == nm).ToArray();
            var a = new Vector3(ArcAngEv.EvA[k * 3], ArcAngEv.EvA[k * 3 + 1], ArcAngEv.EvA[k * 3 + 2]);
            if (js.Length == 0) { log.Append(string.Format(" [frame {0} {1}: no particle]", ArcAngEv.EvI[o + 2], nm)); continue; }
            foreach (var j in js) j.aEv = true;
            rows.Add(new AngEvRow { frame = ArcAngEv.EvI[o + 2], fire = ArcAngEv.EvI[o + 2] + ArcAngEv.EvD[k], js = js, a = a });
            log.Append(string.Format(System.Globalization.CultureInfo.InvariantCulture, " [frame {0} {1} x{2} ({3:G4}, {4:G4}, {5:G4})]", ArcAngEv.EvI[o + 2], nm, js.Length, a.x, a.y, a.z));
        }
        if (rows.Count == 0 && log.Length == 0) return;
        angEv = rows;   // table order: frame, then the motion's own order on one frame (a later command on the node wins)
        Debug.Log("[ARCANGEV] member " + member + " (" + outfit + ", part c" + arcMember.ToString("00") + ", music " + music + "): " + rows.Count + " angle events" + log);
    }
    static void Ec7d0(Joint j, Vector3 ev)
    {
        float L = j.len, ax = ev.x + j.aBase.x, c = 1f - Mathf.Cos(ax * 0.017453294f); if (ax < 0f) c = -c;
        var v = new Vector3(L * c, Mathf.Sin((ev.y + j.aBase.y) * 0.017453294f) * L, Mathf.Sin((ev.z + j.aBase.z) * 0.017453294f) * L);
        j.aoffV = v;
        if (v.x == 0f && v.y == 0f && v.z == 0f) j.aoffF &= ~0x60;
        else { j.aoffF |= 0x20; if (v.x == 0f) j.aoffF |= 0x40; }
    }
    void AngEvApply()
    {
        if (angEv == null || director == null) return;
        double fr = (director.time + ArcDance.Offset) * 60.0;
        if (fr < angEvClock)   // back in time (a seek): the song-start state (ec980: the base angles), then the events up to now
        {
            foreach (var r in angEv) foreach (var j in r.js) { j.aoffF = 0; Ec7d0(j, Vector3.zero); }   // = the build state (ec9d0 -> ec7d0(0, 0, 0))
            angEvNext = 0;
        }
        angEvClock = fr;
        for (; angEvNext < angEv.Count && angEv[angEvNext].fire <= fr; angEvNext++)
        {
            var r = angEv[angEvNext]; foreach (var j in r.js) Ec7d0(j, r.a);
            Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[ARCANGEV] member {0} t={1:F3} clock frame {2:F1} event frame {3} fires {10}: {4} ({5:G4}, {6:G4}, {7:G4}) -> +0x128 {8} flags {9:x}",
                slotN, director.time, fr, r.frame, r.js[0].t.name, r.a.x, r.a.y, r.a.z, r.js[0].aoffV.ToString("F4"), r.js[0].aoffF, r.fire));
        }
    }
    static int DressId(string outfit)   // "c2_d031" -> 31 (the dress id f83e0 indexes its table with)
    {
        int i = outfit == null ? -1 : outfit.IndexOf("_d"); if (i < 0) return -1;
        int n = 0, k = i + 2; for (; k < outfit.Length && char.IsDigit(outfit[k]); k++) n = n * 10 + (outfit[k] - '0');
        return k > i + 2 ? n : -1;
    }
    // f83e0: the cloth record byte +0x120 (phys.json cloth.b120) when < 128, else the dress id's entry in DAT_14084d410
    // (RVA 0x84d410, read from ll3.exe: gravity/read_f83e0_table.py). Only Cloth (2), 0xc and Skirt2 (0x101) call it (f7d70);
    // Cuff (3, f42a0) and Sleeve (9, f4380) zero +0x120. -1: not applied.
    static int ClothLimitLevel(Unit u, int dress)
    {
        int t = u.type & 0xffffff; if (t != 2 && t != 0xc && t != 0x101) return -1;
        object o; if (u.cloth == null || !u.cloth.TryGetValue("b120", out o)) return -1;
        int b = System.Convert.ToInt32(o); if (b < 128) return b;
        switch (dress)
        {
            case 1: case 13: case 105: return 1;
            case 9: case 54: return 3;
            case 0: case 2: case 4: case 5: case 6: case 7: case 10: case 11: case 16: case 17: case 18: case 19: case 20:
            case 21: case 23: case 24: case 26: case 28: case 29: case 30: case 31: case 32: case 33: case 50: case 51:
            case 52: case 53: case 55: case 56: case 90: case 101: case 102: case 103: case 104: case 106: case 107:
            case 109: case 110: case 112: case 113: case 116: case 117: case 118: case 122: case 127: case 128: case 129:
            case 130: case 131: case 132: case 200: case 217: return 2;
            default: return 0;   // also out of 0..255 (f83e0 returns 0)
        }
    }
    static float Bound(int axis, float deg)   // ebd60: x (along the bone) 1 - cos, signed; y, z sin
    {
        float r = deg * Mathf.Deg2Rad; if (axis != 0) return Mathf.Sin(r);
        float c = 1f - Mathf.Cos(r); return deg < 0f ? -c : c;
    }
    static Vector3 ToArc(Vector3 v) { return new Vector3(-v.x, -v.z, v.y); }     // .arch bone-local -> arcade bone-local (Mc inverse)
    static Vector3 FromArc(Vector3 a) { return new Vector3(-a.x, a.z, -a.y); }   // Mc
    // ea780 (mode 4): yaw = atan2(-w.z, w.x), w = the node bone's local (0, 0, 1) in the arcade world (Y up; Unity is the arcade
    // world with x mirrored, hd_export.py: axis node Z-up -> Y-up, then X mirror), radians. Legs and feet (mode 5): (0, 0, -1).
    static float NodeYaw(Transform n) { Vector3 z = (WM(n) * Mc).MultiplyVector(Vector3.forward); return Mathf.Atan2(-z.z, -z.x); }
    void InitArcStep(List<Joint> all, int member, Dictionary<string, Transform> byName)
    {
        int n = 0, nlog = 0, miss = 0, nodeless = 0, nkeep = 0, nAoff = 0; var frames = new int[9]; var sb = new System.Text.StringBuilder();
        System.Func<float[], Transform> Node = P => { int nd = P.Length > 16 ? (int)P[16] : -1; Transform t; return nd >= 0 && nd < GainNodes.Length && byName.TryGetValue(GainNodes[nd], out t) ? t : null; };
        foreach (var j in all)
        {
            if (!j.sim) continue;
            float[] P; if (j.u.bones == null || !j.u.bones.TryGetValue(j.t.name, out P) || P.Length < 22) { miss++; continue; }
            j.arc = true; n++;
            { int w; pbNames = byName; j.hw = j.u.w68 != null && j.u.w68.TryGetValue(j.t.name, out w) ? w : 0; j.hr0 = P.Length > 36 ? P[35] : j.u.r0; j.hr1 = P.Length > 36 ? P[36] : j.u.r1; if (j.hw < 0) needFore = true; }   // portB: ec9d0 hand-limit setup (merged r0 / r1 per bone, eb880)
            j.ain = P[0]; j.adc = P[1]; j.ash = P[2]; j.agn = P[3]; j.afo = P[4];
            j.afr = (int)P[15]; j.a18 = P[17]; j.aw2 = P[21] != 0f; frames[Mathf.Clamp(j.afr, 0, 8)]++;
            j.p2c = P[18]; j.p30 = P[19]; j.p34 = P[20]; j.cW = -1f; j.cColl = null;   // P+0x2c / 0x30 / 0x34 (spec_b B)
            if (P.Length > 25) { j.noAim = P[23] != 0f; j.noWrite = P[22] != 0f && P[23] != 0f && P[25] == 0f; }   // f0730: +0x1fc bits 2 / 4 / 0x10 (ec9d0: P+0x81 / 0x82 / 0x84)
            j.gnode = Node(P); j.gi = j.gnode != null ? (int)P[16] : -1;
            if (j.gnode == null)   // ed650: no node, no gain; no force unless frame 0
            {
                nodeless++; j.agn = -1f; if (j.afr != 0) j.afo = -1f;
            }
            else
            {
                Vector3 d = j.t.position - j.gnode.position; float r = new Vector2(d.x, d.z).magnitude;   // ebdd0: +0x2ac, the XZ distance to the node at bind
                if (j.agn >= 0f) j.agn = r > 1e-6f ? j.agn / r : -1f;   // ed650: gain / that distance (0: none, the arcade would divide by 0)
                j.yawB = NodeYaw(j.gnode); j.nrotB = j.gnode.rotation;
            }
            j.bindDirN = (j.t.position - j.up.t.position).normalized;   // ec9d0: +0x158, self - parent at load (world)
            j.upNode = null;   // f0730: w2 from the parent particle; a strand root (not stepped here) passes its own node's when its byte is set
            float[] Pu; if ((!j.up.sim || XUp(j)) && j.u.bones.TryGetValue(j.up.t.name, out Pu) && Pu.Length > 21 && Pu[21] != 0f) j.upNode = Node(Pu);
            if (!j.up.sim && j.t.parent == j.up.t && j.u.bones.TryGetValue(j.up.t.name, out Pu) && Pu.Length > 25) {   // a foreign root (btm_ribbon) keeps its own strand's flags
                j.up.noAim = Pu[23] != 0f; j.up.noWrite = Pu[22] != 0f && Pu[23] != 0f && Pu[25] == 0f; }   // the pinned root (f01c0) goes through f0730 too
            float L = j.len; j.lenMin0 = j.lenMin = P[5] * L; j.lenMax = P[6] * L;
            float[] mn = { P[7], P[8], P[9] }, mx = { P[10], P[11], P[12] };
            int lvl = ClothLimitLevel(j.u, dressId);
            if (lvl > 0)   // ec9d0 (f83e0 level): the limit +0x202 & 3 picks (y min, y max, z min, z max) shrinks on the first
            {              // particles below the strand root (e79e0, child walk +0x298), the gain shrinks on all
                int sel = (int)((((uint)P[13]) >> 16) & 3u); float[] lim = (sel & 1) != 0 ? mx : mn; int ax = (sel & 2) != 0 ? 2 : 1;
                int dp = 0; for (var x = j; x != null && x.sim && x.u == j.u; x = x.up) dp++;   // 1 = first particle under the root
                float[] f = lvl == 1 ? new[] { 0.5f } : lvl == 2 ? new[] { 0.25f, 0.5f } : lvl == 3 ? new[] { 0.125f, 0.25f, 0.5f } : lvl == 4 ? new[] { 0.0625f, 0.125f, 0.25f } : null;
                float g = lvl == 2 ? 0.5f : lvl == 3 ? 0.25f : lvl == 4 ? 0.125f : 1f;
                if (f != null && dp >= 1 && dp <= f.Length) lim[ax] *= f[dp - 1];
                if (j.agn >= 0f) j.agn *= g;
                if (lvl == 5) { lim[ax] = 0f; j.adc = -1f; j.agn = -1f; }   // +0x1e8 decay, +0x1f0 gain = -1; above 5: unchanged
            }
            if (mn[0] <= -90f)   // ec9d0: an open x min takes the smaller of the two y limits (part mask bit 17: z)
            {
                int k = ((((uint)P[13]) >> 16) & 2) != 0 ? 2 : 1;
                float m = Mathf.Min(Mathf.Abs(mn[k]), Mathf.Abs(mx[k])); if (mn[0] < -m) mn[0] = -m;
            }
            j.lflags = 0;
            for (int a = 0; a < 3; a++)
            {
                if (mn[a] > -90f) { j.lflags |= 1 << (2 * a); j.lmin[a] = Bound(a, mn[a]) * L; }
                if (mx[a] < 90f) { j.lflags |= 2 << (2 * a); j.lmax[a] = Bound(a, mx[a]) * L; }
            }
            j.lmin0 = j.lmin; j.lmax0 = j.lmax;   // ed650 / ec9d0: the live bounds start from the base ones (ec9d0's local_c8 retention needs an earlier init: none here)
            // ec9d0:35 +0x1dc = (s8) P+2 x 0.01 (bones[40]); ec9d0:96-100 (not P+0x81, has a parent): +0x134.. = P+0x58 / 0x5c /
            // 0x60 (bones[37..39], deg), ec7d0(0, 0, 0): +0x128 = (sgn(ax) L (1 - cos ax), L sin ay, L sin az), L = +0x18c the bind
            // length; flag 0x20 when any term != 0, 0x40 when the x term is 0
            j.gOff = P.Length > 40 ? P[40] * 0.01f : 0f; j.aoffF = 0; j.aoffV = Vector3.zero; j.aBase = Vector3.zero;
            if (P.Length > 39 && P[22] == 0f)
            {
                j.aBase = new Vector3(P[37], P[38], P[39]);
                float ax = P[37], c = L * (1f - Mathf.Cos(ax * 0.017453294f)); if (ax < 0f) c = -c;
                Vector3 v = new Vector3(c, Mathf.Sin(P[38] * 0.017453294f) * L, Mathf.Sin(P[39] * 0.017453294f) * L);
                if (v.x != 0f || v.y != 0f || v.z != 0f) { j.aoffV = v; j.aoffF = 0x20 | (v.x == 0f ? 0x40 : 0); nAoff++; }
            }
            j.klf = P.Length > 28 && MaskOk(P, P[22] != 0f) ? (P[26] != 0f ? 0x8 : 0) | (P[27] != 0f ? 0x80 : 0) | (P[28] != 0f ? 0x800 : 0) : 0;   // +0x204 keep bits (ec6c0: P+0x85..0x87; only when ec9d0 calls ec6c0, MaskOk)
            if (j.klf != 0) nkeep++;
            j.bindPos = j.t.localPosition;
            if (j.torso && ++nlog <= 4) sb.Append(string.Format(System.Globalization.CultureInfo.InvariantCulture, "\n  {0}: bind offset in the parent's arcade axes {1} (len {2:F3}), limits deg min {3:F1} {4:F1} {5:F1} max {6:F1} {7:F1} {8:F1}, shape {9:F3}, force {10:F4} frame {11} node {12} (heading at bind {13:F1} deg), gain/r {14:F3}, P18 {15:F4}, own w2 {16}",
                j.t.name, (ToArc(j.offLocal) * 100f).ToString("F2"), j.len, mn[0], mn[1], mn[2], mx[0], mx[1], mx[2], j.ash, j.afo, j.afr, j.gnode != null ? j.gnode.name : "-", j.yawB * Mathf.Rad2Deg, j.agn, j.a18, j.aw2));
        }
        int nShared = 0;
        {   // the claims on each pinned root bone, in unit order (RootClaim)
            foreach (var j in all)
            {
                float[] Pu; var r = j.up;
                if (!j.arc || r == null || r.sim || j.t.parent != r.t || r.t.name.StartsWith("Bip001_") || !j.u.bones.TryGetValue(r.t.name, out Pu) || Pu.Length <= 25) continue;
                if (r.claims == null) r.claims = new List<RootClaim>();
                var c = r.claims.FirstOrDefault(x => x.ord == j.u.ord);
                if (c == null) { c = new RootClaim { ord = j.u.ord, child = j, noAim = Pu[23] != 0f, noWrite = Pu[22] != 0f && Pu[23] != 0f && Pu[25] == 0f, rst = Pu.Length > 29 && Pu[29] != 0f }; r.claims.Add(c); }   // the unit's first strand child (all is parents-first): its root aims there
                j.claim = c;
            }
            foreach (var j in all) if (j.claims != null)
            {
                j.claims.Sort((a, b) => a.ord.CompareTo(b.ord));
                if (j.claims.Count > 1) nShared++;
            }
        }
        Debug.Log("[ARCSTEP] member " + member + ": " + n + " joints on the arcade step (" + nkeep + " with ef240 keep bits, " + nAoff + " with base angle offsets, " + nShared + " pinned roots shared by units), " + miss + " without per-bone data, " + nodeless
            + " without a node; force frames 0..8: " + string.Join(" ", frames.Select(x => x.ToString()).ToArray()) + " (3..8: ea780 frames)" + sb);
    }
    Quaternion ArcFrame(Joint j) { return j.sim && j.arc ? j.frame : tabOn && j.claims != null ? j.tab : WR(j.t, j.vi); }
    Quaternion ArcRigid(Joint j) { return j.sim && j.arc ? j.rigid : tabOn && j.claims != null ? j.tab : WR(j.t, j.vi); }
    // f01c0 per unit (traced on Kanan c103_d106, live 1110001, notes/arcade_test/d106clip): a pinned root bone that strands of
    // several units start from has one root particle per unit, and each takes the bone table's matrix at its unit's turn. The
    // epaulette base bone (_06_HPT_bon_top_kataL / R_base_DM_01_00_start) is the root of tops_kata*_base (type 9, P+0x82
    // clear: re-aimed at base_DM_01_01_end and written) and of tops_kata*_frill (0x101, after it, P+0x81 / 0x82 set: neither).
    // In the trace the frill's root frame is the base unit's written frame (the frill's first particles sit 0.0 cm from the
    // rigid chain on it, 2.2 cm median from the chain on the Sleeve pre-pass output), and that written frame is the drawn bone.
    // Here one joint stood for the bone: the frill saw the pre-pass output, and the root's flags came from whichever claiming
    // joint came last (the frill's: never re-aimed), so the fringe turned up with the arm into the sleeve instead of hanging
    // from the base. Now each unit's particles see the bone as the units before it in the list left it this step (tab), a unit
    // whose flags allow re-aims and writes it at its turn, and the drawn bone is the last write. A root one unit claims is
    // unchanged.
    bool tabOn;   // Step only: tab is the bone table now; elsewhere (reset, settle) the pinned roots read their bones
    Vector3 ArcLimits(Joint j, Vector3 p, Vector3 T, Quaternion Fu, Quaternion Fi)   // ef860: the box around the target, parent axes
    {
        bool hl = j.hw < 0 && foreOk && !settleNoHand;   // ef450 returns at once while char +0x948 is set (f6c60)
        if (j.lflags == 0 && !hl) return p;
        Vector3 a = ToArc(Fi * (p - T)), a0 = a;
        if (hl) HandLimit(j, p, ref a);   // portB: ef450, called by ef860 before the box clamp
        for (int k = 0; k < 3; k++)
        {
            if ((j.lflags & (1 << (2 * k))) != 0 && a[k] < j.lmin[k]) a[k] = j.lmin[k];
            if ((j.lflags & (2 << (2 * k))) != 0 && a[k] > j.lmax[k]) a[k] = j.lmax[k];
        }
        return a == a0 ? p : T + Fu * FromArc(a);
    }
    // efaf0 / ef620 (step.md item 5): the box bounds follow contacts on the kept axes. In the edcc0 frame (the one ef860 clamps
    // in), per axis whose keep bit (+0x204 0x8 / 0x80 / 0x800; exe tables 0x5935f0 / fc / 0x593608 = min 1/0x10/0x100, max
    // 2/0x20/0x200, keep 8/0x80/0x800) is set: a min bound in contact (+0x1a0 != 0) with the point below its base becomes the
    // point's coordinate (not below -len, +0x18c), else it moves 5 % back to the base; a max bound likewise above its base, up
    // to +len. ef860 clamps the next step with these.
    void ArcBounds(Joint j, Vector3 p, Vector3 T, Quaternion Fi)
    {
        Vector3 a = ToArc(Fi * (p - T)); bool hit = j.cHit != 0ul; float L = j.len;
        for (int k = 0; k < 3; k++)
        {
            if ((j.klf & (0x8 << (4 * k))) == 0) continue;
            if ((j.lflags & (1 << (2 * k))) != 0)
                j.lmin[k] = !hit || a[k] >= j.lmin0[k] ? j.lmin0[k] * 0.05f + j.lmin[k] * 0.95f : Mathf.Max(a[k], -L);
            if ((j.lflags & (2 << (2 * k))) != 0)
                j.lmax[k] = hit && a[k] > j.lmax0[k] ? Mathf.Min(a[k], L) : j.lmax0[k] * 0.05f + j.lmax[k] * 0.95f;
        }
    }
    static int ArcLen(Joint j, ref Vector3 p, Vector3 Pu)   // ef710: -1 pushed out to the shortest length, 1 pulled in to the longest
    {
        Vector3 d = p - Pu; float m = d.magnitude; if (m < 1e-9f) return 0;
        if (m < j.lenMin) { p = Pu + d / m * j.lenMin; return -1; }
        if (m > j.lenMax) { p = Pu + d / m * j.lenMax; return 1; }
        return 0;
    }
    bool ArcCollide(Joint j, ref Vector3 p, ulong only = ~0ul)
    {
        foreach (var c in j.coll) if (c.kind == 4 && c.nj != null) for (int i = 0; i < c.nb.Length; i++) c.nw[i] = c.nj[i] != null ? c.nj[i].cur : WP(c.nb[i]);
        return CollPass(j, j.coll, j.cside, j.callow, ref p, only);
    }
    // f6e40 over one particle's colliders (id order). da8b0 / efd10: the contact record (+0x1ac) is taken by the first collider
    // that hits with a higher priority than the one recorded (start -128), or re-written by the same collider (efd10's second
    // f6e40 pass). Exclusion (contact +0x28 = particle +0x1d4, step.md item 5): in the mesh family (da8b0, lines 187-191),
    // Sphere2 (d66b0:32-35) and Hip (e1250:49-53), a collider that hits while the recorded priority is higher sets its bit
    // there and does not move the point; while the bit is set it never moves it (it still reports the hit); efd10 keeps
    // only the bits of colliders that hit in its first pass (+0x1d4 &= +0x1a0). Hoop (d7730), Ground (d6180) and LegLinked
    // (d9320) have no exclusion. Priorities: -1 on 27 face / neck colliders (c6, c7_d004), 0 on all others.
    static bool HasExcl(Coll c) { return c.cls == "Sphere2" || c.cls == "Hip" || c.kind == 8 || (c.kind >= 10 && c.kind <= 12); }   // kind 8 Legs: e23a0:23-25
    // e4900: Legs contacts carry (leg capsule: d32c0 on the leg frame; Legs +0x54 = 0, e17d0).
    bool CollPass(Joint j, Coll[] cs, Vector3[] sides, float[] allow, ref Vector3 p, ulong only = ~0ul)
    {
        bool hit = false;
        for (int i = 0; i < cs.Length; i++)
        {
            var c = cs[i]; ghTri = -1; ulong bit = c.id >= 0 && c.id < 64 ? 1ul << c.id : 0ul; if (bit != 0ul && (only & bit) == 0ul) continue;   // efd10 pass 2: only the colliders that hit in pass 1
            if (bit != 0ul && HasExcl(c))
            {
                Vector3 q = p;
                if (!CollOne(c, ref q, ref sides[i], j, allow != null ? allow[i] : 0f)) continue;
                hit = true; j.cHit |= bit;
                if ((j.cEx & bit) != 0ul) continue;
                if (c.prio < j.cPrio) { j.cEx |= bit; continue; }
                p = q;
            }
            else
            {
                if (!CollOne(c, ref p, ref sides[i], j, allow != null ? allow[i] : 0f)) continue;
                hit = true; j.cHit |= bit;
            }
            if (rootLog != null && cs == j.rcoll) { string key = j.t.name + " <- " + c.name + " (" + c.cls + ")"; float[] s; if (!rootLog.TryGetValue(key, out s)) rootLog[key] = s = new float[2]; s[0]++; s[1] = Mathf.Max(s[1], (p - (j.xo != null ? j.xo.cur : WP(j.t, j.vi))).magnitude); }
            if (j.cColl == null || c.prio > j.cPrio || c == j.cColl) { j.cColl = c; j.cPrio = c.prio; j.cTri = ghTri; j.cLoc = ghLoc; j.cN = ghN; }
        }
        return hit;
    }
    // efd10.c: the second f6e40 gets +0x1a0 (pass 1's hit bits) as its collider mask (f6e40.c tests slot k only when bit k is set),
    // so pass 2 re-tests only the colliders that hit in pass 1.
    // efd10's two passes: +0x1a0 = the first pass's hit bits, +0x1d4 &= it; ef710 and the second pass only when a contact was
    // recorded (+0x1c4 >= 0; without exclusion every hit is recorded, so this is the old "any hit")
    // Not the arcade (user decision 12-03, notes/coat_neck/NOTES.md): efd10 collides again only after ef710 pushed the point
    // out to the shortest length; after a pull back to the longest length it does not, so a cloth end the leg hull pushed out
    // goes back inside (the arcade does this too: HPT trace, Riko d111 DM_12_03_end in 1458 of 2221 contact steps). On a
    // raised thigh the end then stays inside under the thigh and the skirt shows the knee (11078 Riko d111, 17.9-18.8 s).
    // A plain second pass is not enough there (tried 12-03, recoll_riko.png): the hull pushes out radially at the point's own
    // angle, so an end that was pulled in under the raised thigh goes out under it again, and the panel between it and its
    // parent (on top of the thigh) still crosses the knee.
    // -arcswingrecollide 1 (default): for units that link a Legs hull, after the pull to the longest length, a point inside a
    // Legs hull goes out onto it again (LegOutToward: radially, or round toward its parent's side when it is under the leg from
    // its parent), then the other colliders that hit in the first pass test it once more. The segment may stay a little longer
    // than its longest length. 0: the arcade.
    static readonly bool Recollide = ArcDance.Arg("-arcswingrecollide") != "0";
    // -arcswingrecolllog 1 (test aid): per member and second, on the simulated joints of Legs-linked units, the step-to-step
    // acceleration |x(n) - 2 x(n-1) + x(n-2)| (cm; jitter / pops show here) max / p99 / where, the second-pass pushes (count,
    // largest move) and the turns toward the parent; `[ARCRECOLL] member N t= pushes= pushmax= acc max= p99= at= turns=`
    static readonly bool RecollLogOn = ArcDance.Arg("-arcswingrecolllog") == "1";
    int rcPush, rcTurn; float rcPushMax, rcWin = float.NaN, rcMax; string rcAt = "-"; readonly List<float> rcAcc = new List<float>();
    void RecollLog()
    {
        foreach (var j in joints)
        {
            if (!j.sim || !j.legU) continue;
            if (j.rcN >= 2) { float a = (j.cur - 2f * j.rc1 + j.rc2).magnitude * 100f; rcAcc.Add(a); if (a > rcMax) { rcMax = a; rcAt = j.t.name.Replace("_11_movie_bon_", ""); } }
            j.rc2 = j.rc1; j.rc1 = j.cur; j.rcN++;
        }
        float t = director != null ? (float)director.time : 0f;
        if (float.IsNaN(rcWin)) rcWin = Mathf.Floor(t);
        if (t < rcWin + 1f && t >= rcWin) return;
        rcAcc.Sort(); float p99 = rcAcc.Count > 0 ? rcAcc[Mathf.Min(rcAcc.Count - 1, (int)(rcAcc.Count * 0.99f))] : 0f;
        Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[ARCRECOLL] member {0} t={1:F0} pushes={2} pushmax={3:F2} acc max={4:F2} p99={5:F2} at={6} turns={7}", slotN, rcWin, rcPush, rcPushMax, rcMax, p99, rcAt, rcTurn));
        if (t < rcWin) foreach (var j in joints) j.rcN = 0;   // a seek back
        rcPush = rcTurn = 0; rcPushMax = 0f; rcMax = 0f; rcAt = "-"; rcAcc.Clear(); rcWin = Mathf.Floor(t);
    }
    void Recollide2(Joint j, ref Vector3 p, Vector3 Pu)
    {
        ulong legBits = 0ul;
        foreach (var c in j.coll)
        {
            if (c.kind != 8) continue;
            if (c.id >= 0 && c.id < 64) legBits |= 1ul << c.id;
            if (c.id >= 0 && c.id < 64 && (j.cHit & (1ul << c.id)) == 0ul) continue;   // as pass 2: only a collider that hit
            uint m = j.pmask & 3u;
            for (int i = 0; i < 2; i++) if ((m >> i & 1u) != 0 && LegOutToward(c, i, ref p, Pu, j.up != null && j.up.cColl == c && j.up.cTri == 100 + i, RecollLogOn ? this : null)) { j.cColl = c; j.cPrio = c.prio; j.cTri = ghTri; j.cLoc = ghLoc; j.cN = ghN; }   // the contact the next step's carry reads
        }
        ArcCollide(j, ref p, j.cHit & ~legBits);
    }
    // LegHit for the second pass: a point inside the hull goes onto its surface at the same x, out radially, unless its parent s
    // lies on this leg (sOn: the parent's last contact is this hull), the point is more than 90 degrees round the leg axis from
    // it and the thigh is raised (axis over 45 degrees from vertical): an end under a raised thigh whose parent lies on top of
    // it. Then its angle turns toward the parent's by at most RecollTurn degrees per step, so in two or three steps it comes
    // round to the parent's side and stays there. (11078 Ruby / 11008 Mari d101 have ends that far round a standing leg;
    // turning those made them pop, hence the raised-thigh test.)
    // RecollTurn 45 (not traced: our own rule): on 11078 Riko d111 15 and 25-30 degrees leave the end under the thigh or
    // swinging, 35-180 put it on top; the jump grows with the turn (largest step-to-step acceleration 5-6 cm at 35-45, 14 at 180)
    static readonly float RecollTurn = ArcDance.Arg("-arcswingrecollturn") != null ? float.Parse(ArcDance.Arg("-arcswingrecollturn"), System.Globalization.CultureInfo.InvariantCulture) : 45f;   // test aid: 0 = always radial, 180 = straight to the parent's angle
    static bool LegOutToward(Coll c, int i, ref Vector3 p, Vector3 s, bool sOn, ArcSwing log = null)
    {
        if ((c.lflags >> i & 1u) != 0) return false;
        Vector3 q = c.LWi[i].MultiplyPoint3x4(p); float r0 = c.lr0[i], r1 = c.lr1[i], L = c.llen[i], R;
        if (q.x < -r0 || q.x > L + r1) return false;
        if (q.x < 0f) R = Mathf.Cos(q.x / r0 * -1.5707964f) * r0;
        else if (q.x > L) R = Mathf.Cos((q.x - L) / r1 * 1.5707964f) * r1;
        else { float t = q.x / L; R = (1f - t) * r0 + t * r1; }
        if (q.y * q.y + q.z * q.z >= R * R) return false;
        Vector3 qs = c.LWi[i].MultiplyPoint3x4(s); float a = Mathf.Atan2(q.y, q.z) * Mathf.Rad2Deg;
        if (sOn && qs.y * qs.y + qs.z * qs.z > 1e-10f)
        {
            float d = Mathf.DeltaAngle(a, Mathf.Atan2(qs.y, qs.z) * Mathf.Rad2Deg);
            float ax = ((Vector3)c.LW[i].GetColumn(0)).normalized.y;   // world up of the leg axis: a raised thigh is over 45 degrees from vertical
            if (Mathf.Abs(d) > 90f && Mathf.Abs(ax) < 0.7071f) { a += Mathf.Clamp(d, -RecollTurn, RecollTurn); if (log != null) log.rcTurn++; }
        }
        a *= Mathf.Deg2Rad;
        Vector3 l = new Vector3(q.x, Mathf.Sin(a) * R, Mathf.Cos(a) * R); Vector3 p0 = p; p = c.LW[i].MultiplyPoint3x4(l);
        if (log != null) { log.rcPush++; log.rcPushMax = Mathf.Max(log.rcPushMax, (p - p0).magnitude * 100f); }
        ghTri = 100 + i; ghLoc = l; ghN = c.LW[i].MultiplyVector(new Vector3(0f, Mathf.Sin(a), Mathf.Cos(a))).normalized; return true;   // as LegHit
    }
    bool Efd10(Joint j, ref Vector3 p, Vector3 Pu, bool lenPass)
    {
        j.cHit = 0ul; bool hit = ArcCollide(j, ref p); j.cEx &= j.cHit;
        bool rec = j.cColl != null;
        if (rec && lenPass)
        {
            int lr = ArcLen(j, ref p, Pu);
            if (lr < 0) ArcCollide(j, ref p, j.cHit);   // efd10: f6e40(mask +0x1a0)
            else if (lr > 0 && Recollide && j.legU) Recollide2(j, ref p, Pu);   // not the arcade: see Recollide
        }
        return hit;
    }
    // spec_b B: the carry (db2f0) at the top of f0320 for a particle whose last step ended in a mesh contact (+0x1a8 >= 0):
    // w >= 1: the contact point in the triangle's frame now; 0 < w < 1: blended with pos + the centroid motion; w <= 0: pos +
    // the motion. The velocity is replaced by (d - n (d.n)) P+0x30 + n (d.n) P+0x34 (n: the triangle's normal now).
    // Mesh family here: GenHit / Front2 / Back / Flat3 (kinds 10..12). Legs (e4900 -> db2f0 / d32c0) are ported
    // separately (kind 8, not a mesh).
    static int ghTri; static Vector3 ghLoc, ghN;   // GenHit's contact (triangle index, point in its d9bc0 frame) on a hit
    // ec9d0 / eec00: frame 0 pulls (0, -force, 0) world (m per step); otherwise force along the bind direction (self - parent at
    // load, world) turned by the node's matrix #frame (ea780): #1 the node's turn since bind, #2 RotY of its absolute yaw
    // (verify_A: not the change since bind). #3..#8 add a pitch of the node (fVar9, halved, quartered, or less 30 / 45 / 60
    // deg): TrkFrame below (tops_cape_mant uses 4 and 6).
    Vector3 ArcForce(Joint j)   // arcade units, times uScale
    {
        float a = j.afo * uScale;
        if (j.afr == 0) return Vector3.down * a;
        if (j.afr == 1) return WR(j.gnode) * Quaternion.Inverse(j.nrotB) * j.bindDirN * a;
        return Mx(TrkFrame(j.gi, j.gnode, Mathf.Clamp(j.afr, 2, 8)).V(Mx(j.bindDirN))) * a;   // eec00: bindDir (+0x164) . frame k
    }
    // spec_b A (ea780): trackers 8..13 (legs / feet) are type 5: w = -(row 2) before the same atan2, so their frame #2 is the
    // type-4 frame turned by pi (the horizontal force flips).
    // spec_b A: ea780 frames #2..#8 per tracker, once per step (stepCount), on the bone pose of the step. Arcade world rows
    // (RM, A * B = A first then B). Type 4: w = row 2, type 5 (8..13): w = -row 2; X = atan2(-w.z, w.x), Z = asin(w.y);
    // N = M . (rows (cosX,0,sinX)/(0,1,0)/(-sinX,0,cosX)), Y = atan2(-N[1][1], N[1][2]); #2 = QY(X); Y > 0: #3 = QX(Y) #2,
    // Y >= 60 deg: #6/#7/#8 = QX(Y - 30/45/60 deg) #2, else #6 = QX(Y/2) #2, #7 = QX(Y/4) #2; #4 = QZ(Z) #3 if Z > 0, #5 =
    // QZ(Z) #3 if Z < 0 (else #3). Checked against the trace by specb_tools/trk_av2.py (a), <= 0.025 deg.
    // The c104_d122 (11001) btm_skirt flip at t=56.55 noted in portA.md does not happen with portA + portB together, and the
    // tracker frames were not its cause (physwork/round3/step.md section 2)
    readonly int[] trkKey = new int[15]; readonly RM[] trkF = new RM[15 * 7];
    // -arcswingtrklog <t0>,<t1> (test aid, step.md): ea780 inputs / outputs per built tracker and step for song times t0..t1
    // (bone rows, X / Y / Z deg), and at t1 per tracker the range of Y over the run, steps with |Y| > 150 deg, one-step Y jumps > 90
    static readonly float[] trkLogW = ParseWin(ArcDance.Arg("-arcswingtrklog"));
    static float[] ParseWin(string a)
    {
        if (string.IsNullOrEmpty(a)) return null; var s = a.Split(','); float t0, t1; var IC = System.Globalization.CultureInfo.InvariantCulture;
        return s.Length == 2 && float.TryParse(s[0], System.Globalization.NumberStyles.Float, IC, out t0) && float.TryParse(s[1], System.Globalization.NumberStyles.Float, IC, out t1) ? new[] { t0, t1 } : null;
    }
    readonly float[] trkYmin = Enumerable.Repeat(999f, 15).ToArray(), trkYmax = Enumerable.Repeat(-999f, 15).ToArray(), trkYlast = Enumerable.Repeat(999f, 15).ToArray();
    readonly int[] trkNear = new int[15], trkJump = new int[15]; bool trkSummed;
    void TrkLog(int gi, Transform n, RM M, float X, float Y, float Z)
    {
        float yd = Y * Mathf.Rad2Deg, t = director != null ? (float)director.time : -1f; var IC = System.Globalization.CultureInfo.InvariantCulture;
        trkYmin[gi] = Mathf.Min(trkYmin[gi], yd); trkYmax[gi] = Mathf.Max(trkYmax[gi], yd);
        if (Mathf.Abs(yd) > 150f) trkNear[gi]++;
        if (trkYlast[gi] < 900f && Mathf.Abs(yd - trkYlast[gi]) > 90f) { trkJump[gi]++; Debug.Log(string.Format(IC, "[ARCTRK] member {0} t={1:F3} tracker {2} {3}: Y jump {4:F1} -> {5:F1} deg", slotN, t, gi, n.name, trkYlast[gi], yd)); }
        trkYlast[gi] = yd;
        if (t >= trkLogW[0] && t <= trkLogW[1])
            Debug.Log(string.Format(IC, "[ARCTRK] member {0} t={1:F3} step {2} tracker {3} {4}: rows a ({5:F3},{6:F3},{7:F3}) b ({8:F3},{9:F3},{10:F3}) c ({11:F3},{12:F3},{13:F3}) X {14:F1} Y {15:F1} Z {16:F1}",
                slotN, t, stepCount, gi, n.name, M.a.x, M.a.y, M.a.z, M.b.x, M.b.y, M.b.z, M.c.x, M.c.y, M.c.z, X * Mathf.Rad2Deg, yd, Z * Mathf.Rad2Deg));
        if (t > trkLogW[1] && !trkSummed)
        {
            trkSummed = true; var sb = new System.Text.StringBuilder();
            for (int i = 0; i < 15; i++) if (trkYmax[i] > -900f) sb.Append(string.Format(IC, "\n  tracker {0}: Y {1:F1}..{2:F1} deg, |Y|>150 {3} steps, one-step jumps >90 {4}", i, trkYmin[i], trkYmax[i], trkNear[i], trkJump[i]));
            Debug.Log("[ARCTRK] member " + slotN + " summary to t=" + t.ToString("F2", IC) + sb);
        }
    }
    RM TrkFrame(int gi, Transform n, int k)
    {
        if (gi < 0 || gi >= 15) gi = 0;
        int key = stepCount + 1;   // 0 = never built
        if (trkKey[gi] != key)
        {
            RM M; float X, Y, Z; TrkBuild(gi, n, trkF, gi * 7, out M, out X, out Y, out Z); trkKey[gi] = key;
            if (trkLogW != null) TrkLog(gi, n, M, X, Y, Z);
        }
        return trkF[gi * 7 + (k - 2)];
    }
    // ea780 frames #2..#8 of node n (tracker gi) into dst[b..b+6] (TrkFrame's body; SwingSim.ArcHairStep builds them fresh)
    static void TrkBuild(int gi, Transform n, RM[] dst, int b, out RM M, out float X, out float Y, out float Z)
    {
        M = ABone(n); bool t5 = gi >= 8 && gi <= 13;
        Vector3 w = M.c.normalized; if (t5) w = -w;
        X = Mathf.Atan2(-w.z, w.x); Z = Mathf.Asin(Mathf.Clamp(w.y, -1f, 1f));
        float cx = Mathf.Cos(X), sx = Mathf.Sin(X);
        RM A = Rows(new Vector3(cx, 0f, sx), new Vector3(0f, 1f, 0f), new Vector3(-sx, 0f, cx), Vector3.zero);
        Vector3 nb = A.V(M.b.normalized); Y = Mathf.Atan2(-nb.y, nb.z);
        RM F2 = QY(X), F3 = F2, F6 = F2, F7 = F2, F8 = F2;
        if (Y > 0f)
        {
            F3 = QX(Y) * F2;
            if (Y >= 1.0471977f) { F6 = QX(Y - 0.52359885f) * F2; F7 = QX(Y - 0.78539824f) * F2; F8 = QX(Y - 1.0471977f) * F2; }
            else { F6 = QX(Y * 0.5f) * F2; F7 = QX(Y * 0.25f) * F2; }
        }
        dst[b] = F2; dst[b + 1] = F3; dst[b + 2] = Z > 0f ? QZ(Z) * F3 : F3; dst[b + 3] = Z < 0f ? QZ(Z) * F3 : F3;
        dst[b + 4] = F6; dst[b + 5] = F7; dst[b + 6] = F8;
    }
    // eeab0's child is the particle's child in its own unit: the last particle of a unit whose _end hangs in another unit (Sarah
    // d217 mantle_DM_0x_06 -> unit 16's mantle_DM_0x_07_end) kicks along its segment as a tip (RAW trace: |kick| = P+0x18, cos to the
    // segment 1.0000 over 301 steps, 0.83 to the other unit's end); before, the other unit's end drew it down, 15 deg.
    // f0730's w2 of a particle whose parent is stepped in another unit (the arcade: a depth-0 copy of that particle in this unit,
    // Sarah d217 unit 16's tail roots): the copy root's own, from its per-bone node when its byte is set (else 0), as a strand root;
    // not the other unit's particle's w2 (RAW trace: E's +0x194 = the copy root's = tracker 7 +0x26c on 201 of 201 calls; the
    // copied particle's is tracker 6's, 12-24% off). A copy root of the same unit (Leah hairB) keeps the copied particle's
    // (trace: equal on 201 of 201).
    static bool XUp(Joint j) { return j.up != null && j.up.sim && j.up.u != null && j.u != null && j.up.u != j.u; }
    void ArcStepOne(Joint j)
    {
        if (j.cpUp && !j.up.noWrite) j.up.frameW = WrittenFrame(j.up, j.up.rigid, j.up.frame, j.up.cur, x => x.cur);   // the table as the earlier strand wrote it
        j.rigidP = UpRigidPos(j) + SeenRigid(j) * j.offLocal;   // edcc0 / effe0: +0x50 = the parent's +0x50 x the bind local (its origin)
        if (j.av2 != null) { Av2Step(j); return; }   // portB: ChainAv2
        Vector3 Pu = UpPos(j); Quaternion Fu = SeenFrame(j); j.seenQ = Fu;
        Vector3 T = Pu + Fu * j.offLocal, p;
        // f0730: w2 from the particle's own node when its P+0x80 byte is set, else the parent particle's (a strand root: its own
        // node's when its byte is set, else 0)
        j.w2 = j.aw2 && j.gnode != null ? GainW2(j.gnode) : j.up.arc && !XUp(j) ? j.up.w2 : j.upNode != null ? GainW2(j.upNode) : 0f;
        if (j.ash >= 1f) { RigidStep(j, Pu, Fu); return; }   // f0320 shape >= 1: effe0, then efe30 only with a collider mask
        if (j.aoffF != 0) Edb10(j, Pu, ref T, ref Fu, SeenRigid(j) * j.relBind);   // edcc0 -> edb10: the target and its frame bent by the base angles
        Quaternion Fi = Quaternion.Inverse(Fu);
        Vector3 Pu0 = j.up.arc ? j.up.p0 : Pu;   // the parent's +0x11c: where it was before its own step this step
        {
            if (j.cW >= 0f && j.cColl != null && j.cColl.kind == 8 && j.cTri >= 100)   // e4900: a Legs capsule contact (tri 100 / 101): d32c0, the contact point in that leg's frame now (no blend, no motion); n = the normal stored at the hit
            {
                Vector3 pc = j.cColl.LW[j.cTri - 100].MultiplyPoint3x4(j.cLoc);
                if (j.ain > 0f) { Vector3 d = pc - j.cur; float dn = Vector3.Dot(d, j.cN); j.avel = (d - j.cN * dn) * j.p30 + j.cN * (dn * j.p34); }
                j.cur = pc;
            }
            else if (j.cW >= 0f && j.cColl != null && (j.cColl.kind != 8 || j.cTri < 100) && j.cTri >= 0)   // f0320 top: the carry (db2f0, spec_b B); a Legs crotch mesh contact (tri < 100) too (e4900 -> db2f0)
            {
                var CT = j.cColl.gt[j.cTri]; float w = j.cW; Vector3 lw = GWorld(CT, j.cLoc);
                Vector3 pc = w >= 1f ? lw : w > 0f ? (j.cur + CT.mv) * (1f - w) + lw * w : j.cur + CT.mv;
                if (j.ain > 0f) { Vector3 d = pc - j.cur; float dn = Vector3.Dot(d, CT.n); j.avel = (d - CT.n * dn) * j.p30 + CT.n * (dn * j.p34); }
                j.cur = pc;
            }
            else if (j.ain > 0f)
            {
                j.avel += j.cur - j.prev;
                if (j.cGround) { j.avel.x *= 0.5f; j.avel.z *= 0.5f; }   // the last contact was the ground (id 31)
            }
            p = j.cur;
            j.prev = j.p0 = j.cur;
            if (j.ain > 0f)   // eeab0
            {
                j.avel *= j.ain;
                if (j.a18 > 0f)   // P+0x18: along the segment from the parent toward the child (tip: along the segment) when they agree
                {
                    Vector3 s = j.p0 - Pu0;
                    if (j.child != null && j.child.arc && j.child.u == j.u) { Vector3 c = j.child.cur - j.p0; if (Vector3.Dot(c, s) > 0f) j.avel += c.normalized * (j.a18 * uScale); }
                    else if (Vector3.Dot(s, Fu * Vector3.left) > 0f) j.avel += s.normalized * (j.a18 * uScale);   // spec_c 2.2: column 0 of the edcc0 frame's inverse = its row 0 (arcade X = Unity Fu * left)
                }
                p += j.avel;
            }
            if (j.sOn) { p += j.sv; j.sv *= j.sDec; }   // f2260 (cloth): the side velocity of the row pass, decayed by P+0x1c
            if (j.agn > 0f)   // eead0
            {
                j.fv *= j.adc;
                Matrix4x4 N = WM(j.gnode) * Mc; Vector3 o = N.GetColumn(3), ax = ((Vector3)N.GetColumn(0)).normalized;
                Vector3 gp = T;   // spec_c 3.3: ea500's point = edcc0's frame origin (f0320 local_68) = the bind offset in the parent's seen frame
                j.fv += (gp - (o + ax * Vector3.Dot(gp - o, ax))) * (j.agn * j.w2);
                p += j.fv;
            }
            if (j.afo > 0f) { j.frc = ArcForce(j); p += j.frc; }   // eec00 (frc: -arcswingposedump)
            if (j.ash > 0f && !j.cGround)   // ef240; f0320: not while the last contact (+0x1c4) is the ground (id 0x1f)
            {
                if ((j.klf & 0x888) == 0) p = Vector3.Lerp(p, T, j.ash);
                else if ((j.klf & 0x888) != 0x888)
                {   // ef240.c 18-40: the point in the target frame (rows = the parent's seen frame, origin T); each axis whose keep bit
                    // (+0x204 0x8 x / 0x80 y / 0x800 z) is clear moves toward T by the shape weight, a kept axis stays; all three kept: unchanged
                    Vector3 l = ToArc(Fi * (p - T)); float s = 1f - j.ash;
                    if ((j.klf & 0x8) == 0) l.x *= s; if ((j.klf & 0x80) == 0) l.y *= s; if ((j.klf & 0x800) == 0) l.z *= s;
                    p = T + Fu * FromArc(l);
                }
            }
            if (j.sShOn && (j.sSide == 1 || j.sSide == 2) && !j.cGround) SideShape(j, ref p);   // f1fb0, in the ef240 slot
        }
        bool coll = j.coll != null && j.coll.Length > 0;
        if (coll) j.lenMin = j.lenMin0 * 0.05f + j.lenMin * 0.95f;      // efbf0: the shortest length grows back
        p = ArcLimits(j, p, T, Fu, Fi);
        if (ArcLen(j, ref p, Pu) != 0) p = ArcLimits(j, p, T, Fu, Fi);
        if (j.sShOn && j.sSide != 0 && j.ash < 1f) SideLimits(j, ref p, Pu);   // f3c80, after ef860
        j.cColl = null; j.cPrio = -128; j.cTri = -1;   // efd10: +0x1c4 = -1, +0x1c8 = -128
        if (coll)
        {
            Efd10(j, ref p, Pu, true);   // efd10
            if ((j.klf & 0x888) != 0) ArcBounds(j, p, T, Fi);   // efbf0 -> efaf0, after efd10, before the shortest length
            float dl = Vector3.Distance(p, Pu); if (dl < j.lenMin) j.lenMin = dl;
        }
        // efd10: +0x1a8 = min(P+0x2c + contact[9], 1) with a contact, else -1; contact[9] = the mesh collider's +0x54 (0 for the
        // mesh ctors), -2 for Hoop / Sphere2 / Ground / LegLinked (never >= 0 with P+0x2c <= 1)
        // Legs (e23a0:64): contact[9] = the collider's +0x54: 0 from LegsBase (e17d0), -2 when the record flags (+0x90 = rec+0)
        // have bit 29 (e26c0:30-32); a leg contact carries too
        j.cW = j.cColl != null && ((j.cColl.kind >= 10 && j.cColl.kind <= 12 && j.cTri >= 0) || (j.cColl.kind == 8 && j.cTri >= 0))
            ? Mathf.Min(j.p2c + (j.cColl.kind == 8 && (j.cColl.lflags & 0x20000000u) != 0 ? -2f : 0f), 1f) : -1f;
        j.cGround = j.cColl != null && j.cColl.id == 31;
        j.cur = p; St(j, "arc", p);
        if (j.sOn && !j.aw2 && j.sAnc != null) j.elev = Elev(j, p, APos(j.sAnc));   // f3ea0 (cloth): the elevation to the flagged ancestor
        j.rigid = SeenRigid(j) * j.relBind;   // edcc0: +0x50 = the parent's +0x50 x the bind local
        Vector3 b0 = j.rigid * j.backLocal, b = Pu - p;   // ede90 flag 0: re-aimed so the axis back to the parent points there
        j.frame = b0.sqrMagnitude > 1e-12f && b.sqrMagnitude > 1e-12f ? Quaternion.FromToRotation(b0, b) * j.rigid : j.rigid;
    }

    // ---- coverage items 8-11 (notes/arcade_coverage/REPORT.md, physics/c/*.c) ----
    // Base angle offsets (effe0); the ground on the stage floor, no shape on the ground; shape >= 1 particles on the effe0 target + efe30 (traced step for step against the exe, fcb981e; the [ARCDEV] rise on Eli d031 btm_ribbon 1.4 -> 2.1 cm is the exe pushing its rest pose out of coat_ribbon_u every step). The
    // hoop contact of a rigid particle is traced and ported as is: efe30 -> efd10 (no ef710 with the P+0x80 byte) -> f6e40 ->
    // Hoop +0x18 d7820 -> d7730(this, +0x88, +0xc8, pos, contact) -> d6a10: the point alone in the hoop frame, no parent point and
    // no +0x238 state; then the keep bits in the +0x50 frame (+0x90 in, +0x50 out) and +0x110 = that point. On Eli d031 the coat
    // ribbons (btm_ribbon, keep x,y) rest 1.84 cm inside coat_ribbon_u on every step (effe0 target = +0x50 origin, 0.07 cm from
    // the bone), so the exe's push puts d1 2.1 cm (median) from the animated place, vs 1.4 cm on the free step. That is distance
    // from the pose, not from the arcade (no trace of btm_ribbon left). Reset placement / settle at the song start.
    // the parent's rigid-chain origin (+0x50 translation): its own for a parent particle, the bone (as the frame SeenRigid takes)
    // for a pinned root or another unit's particle
    Vector3 UpRigidPos(Joint j)
    {
        var u = j.up;
        if (XParent(j)) return u.noWrite ? WP(u.t, u.vi) : UpPos(j);
        return u.sim && u.arc ? u.rigidP : UpPos(j);
    }
    // edb10 (flag 0x20) on a frame F with origin o: o += v in F's axes (cbb30); d = normalize(parent +0x110 - o); flag 0x40 (x
    // term 0): o = parent - d L; d into the particle's +0x50 axes (+0x90 = its inverse, f31d0); e7c30 turns F (local, cba00 order)
    // the shortest way so the particle's axis +0x140 (bind direction to the parent) lies on that d, nothing when the dot >= 1.
    // edcc0 passes the target frame (parent +0xd0 axes, origin parent +0xd0 x bind local), effe0 / ebdd0 the particle's +0xd0
    // (parent +0xd0 x bind local, axes included)
    static void Edb10(Joint j, Vector3 Pu, ref Vector3 o, ref Quaternion F, Quaternion R50)
    {
        o += F * FromArc(j.aoffV);
        Vector3 d = Nz(Pu - o);
        if ((j.aoffF & 0x40) != 0) o = Pu - d * j.len;
        Vector3 dl = Quaternion.Inverse(R50) * d, a = j.backLocal.normalized;
        if (Vector3.Dot(a, dl) < 1f && dl.sqrMagnitude > 0f) F = F * Quaternion.FromToRotation(a, dl);
    }
    // f0320 (shape >= 1, +0x1ec >= 1): effe0 puts the particle on +0xd0 = parent +0xd0 x bind local (edb10 when flagged), its
    // position that origin; only with a collider mask (+0x198) efe30: efd10 (ef710 against the parent's +0x110 unless the
    // P+0x80 byte, +0x1fc bit 0), and when a contact was recorded the push is kept only on the keep-bit axes (+0x204 8 / 0x80 /
    // 0x800) in the +0x50 frame about its origin (none kept: the +0x50 origin), then ede90 flag 0. No velocity, gain, force,
    // shape, box, length or bounds (ec9d0 turned them off; f0320 skips eeab0 .. efbf0). Without a contact the frame stays effe0's.
    void RigidStep(Joint j, Vector3 Pu, Quaternion Fu)
    {
        Quaternion R50 = SeenRigid(j) * j.relBind, Fd = Fu * j.relBind;
        Vector3 p = Pu + Fu * j.offLocal;
        if (j.aoffF != 0) Edb10(j, Pu, ref p, ref Fd, R50);
        j.prev = j.p0 = j.cur; j.avel = Vector3.zero;
        j.cColl = null; j.cPrio = -128; j.cTri = -1;
        bool rec = false;
        if (j.coll != null && j.coll.Length > 0)
        {
            Efd10(j, ref p, Pu, !j.aw2);
            rec = j.cColl != null;   // efd10 returns 1 only when +0x1c4 >= 0
            if (rec && (j.klf & 0x888) != 0x888)
            {
                Vector3 l = ToArc(Quaternion.Inverse(R50) * (p - j.rigidP));
                if ((j.klf & 0x8) == 0) l.x = 0f; if ((j.klf & 0x80) == 0) l.y = 0f; if ((j.klf & 0x800) == 0) l.z = 0f;
                p = j.rigidP + R50 * FromArc(l);
            }
        }
        j.cW = j.cColl != null && ((j.cColl.kind >= 10 && j.cColl.kind <= 12 && j.cTri >= 0) || (j.cColl.kind == 8 && j.cTri >= 0))
            ? Mathf.Min(j.p2c + (j.cColl.kind == 8 && (j.cColl.lflags & 0x20000000u) != 0 ? -2f : 0f), 1f) : -1f;
        j.cGround = j.cColl != null && j.cColl.id == 31;
        j.cur = p; St(j, "arc", p);
        if (j.sOn && !j.aw2 && j.sAnc != null) j.elev = Elev(j, p, APos(j.sAnc));
        j.rigid = R50;
        if (!rec) { j.frame = Fd; return; }
        Vector3 b0 = R50 * j.backLocal, b = Pu - p;   // ede90 flag 0
        j.frame = b0.sqrMagnitude > 1e-12f && b.sqrMagnitude > 1e-12f ? Quaternion.FromToRotation(b0, b) * R50 : R50;
    }
    // ed650 (per particle, parents first) at a reset; mode 1 (c8910 flag 8: the song start) adds the gain-circle placement and
    // the contact bounds. effe0: the particle on parent +0xd0 x bind local (edb10), velocities 0. Mode 1, shape < 1: no node
    // (+0x26c < 0): its y = the parent's y; else r = ea500 (the point minus its foot on the node bone's X axis), w = that axis
    // (tracker type 4), minus it (type 5: legs / feet, nodes 8..13), pos = parent + normalize(normalize(r) + w) L; then ede90
    // flag 0. Bounds back to the base; mode 1 with a collider mask: ef620 on x, y, z with a contact, the point in the +0x50
    // frame (+0x90). Av2 particles (f0af0) keep their own reset (mode 0, placed by f0b80; ours: the animated pose).
    void ArcReset(bool mode1)
    {
        foreach (var j in joints)
        {
            if (!j.arc || j.av2 != null) continue;
            Vector3 Pu = UpPos(j); Quaternion Fu = SeenFrame(j), Rs = SeenRigid(j);
            Quaternion R50 = Rs * j.relBind, F = Fu * j.relBind; j.rigid = R50; j.rigidP = UpRigidPos(j) + Rs * j.offLocal;
            Vector3 p = Pu + Fu * j.offLocal;
            if (j.aoffF != 0) Edb10(j, Pu, ref p, ref F, R50);
            if (mode1 && j.ash < 1f)
            {
                if (j.gnode == null) p.y = Pu.y;
                else
                {
                    Matrix4x4 N = WM(j.gnode) * Mc; Vector3 o = N.GetColumn(3), ax = ((Vector3)N.GetColumn(0)).normalized;
                    Vector3 r = p - (o + ax * Vector3.Dot(p - o, ax)), w = j.gi >= 8 && j.gi <= 13 ? -ax : ax;
                    p = Pu + Nz(Nz(r) + w) * j.len;
                }
                Vector3 b0 = R50 * j.backLocal, b = Pu - p;
                F = b0.sqrMagnitude > 1e-12f && b.sqrMagnitude > 1e-12f ? Quaternion.FromToRotation(b0, b) * R50 : R50;
            }
            j.frame = j.frameW = F; j.cur = j.prev = j.p0 = j.disp = p; j.local = j.localPrev = WITP(j.anchor, j.va, p);
            j.lmin = j.lmin0; j.lmax = j.lmax0;
            if (mode1 && j.coll != null && j.coll.Length > 0)
            {
                Vector3 a = ToArc(Quaternion.Inverse(R50) * (p - j.rigidP)); float L = j.len;
                for (int k = 0; k < 3; k++)
                {
                    if ((j.klf & (0x8 << (4 * k))) == 0) continue;   // ef620 with param_4 = 1 (contact)
                    if ((j.lflags & (1 << (2 * k))) != 0) j.lmin[k] = j.lmin0[k] <= a[k] ? j.lmin0[k] * 0.05f + j.lmin[k] * 0.95f : Mathf.Max(a[k], -L);
                    if ((j.lflags & (2 << (2 * k))) != 0) j.lmax[k] = j.lmax0[k] <= a[k] && a[k] != j.lmax0[k] ? Mathf.Min(a[k], L) : j.lmax0[k] * 0.05f + j.lmax[k] * 0.95f;
                }
            }
        }
    }
    // f6c60 (c8910 flag 8: +0x18 = 300 steps, +0x1c = 15): up to 300 steps on the frozen pose; steps 1..30 write w2 = (k 10 deg /
    // 30)^2, k = 29..0, to all 15 trackers and set char +0x948 (ef450, the hand limit, returns at once), later steps keep the last
    // w2 (0; ea630 does not run here); each step ends with the units' largest squared particle move (+0x18), and 15 steps in a
    // row below 1e-6 (arcade m^2) stop it. The move is +0x110 - +0x11c (f7a20 / f08a0), and f0320 sets +0x11c after the db2f0
    // carry, so a particle resting in a mesh contact whose stored point is not where the step leaves it counts the carry jump on
    // every step: Nico d011 top_cape_DM_02 / _18 _03_end (cape tri 20 / 21, still to 0.005 mm, jump 1.61-1.64 mm) and Eli d031
    // btm_skirt_DM_11 (coat_in_hit tri 5 <-> legs_r / legs_sb, jumps 3.3-4.7 mm) never stay below it: all 300 steps, as f6c60 runs
    float settleW2 = -1f; bool settleNoHand; int settleSteps = -1;
    void Settle()
    {
        float s2 = spaceRoot != null ? Mathf.Max(1e-12f, WLossy(spaceRoot).y * WLossy(spaceRoot).y) : 1f; int stable = 0, it = 0;   // s2: world m^2 -> arcade m^2 (outfit scale)
        for (it = 1; it <= 300; it++)
        {
            float k = (30 - it) * 0.17453295f / 30f; settleW2 = it <= 30 ? k * k : 0f; settleNoHand = it <= 30;
            Step();
            float mx = -1f; foreach (var j in joints) if (j.arc) { float m = (j.cur - j.prev).sqrMagnitude; if (m > mx) mx = m; }
            if (mx / s2 < 1e-6f) { if (++stable >= 15) break; } else stable = 0;
        }
        settleW2 = -1f; settleNoHand = false; settleSteps = Mathf.Min(it, 300);
        foreach (var j in joints) if (j.sim) { j.local = j.localPrev = WITP(j.anchor, j.va, j.cur); j.disp = j.cur; }
    }

    // ---- the cloth units' side terms (types 2, 3, 9, 0xc, 0x101; ARC_COLLISION.md 3e) ----
    // The cloth particle (ConstraintPointWithSide, vtable 72b5a8) runs the chain step (f3ea0 -> f0320; f3f70 -> ec9d0;
    // f2260 -> ee800 = eeab0; f1fb0 -> ef240; f3c80 -> ef860) and adds: the side velocity (f2260: pos += sv, sv *= P+0x1c),
    // the elevation to its flagged ancestor after the step (f3ea0 / f1c90), and after every strand stepped (f81f0) the
    // row passes: f2e30 (record +0x11e: 1, or 2 = blended with the next neighbour) springs neighbours of a row back into
    // [near, far] bounds that follow the elevation (f2310), feeding sv; f35c0 (record +0x11f) rolls each particle's frame
    // about its X so the neighbour lies at its bind angle (drawn bones only here).
    // Side shape / limits (coverage item 20), on a particle with P+0x20 > 0 and P+0x64 bit 29 and a lower-level neighbour
    // (+0x2d5 bit 1 left, 2 right): f1fb0 (the shape slot, after ef240): pos = lerp(pos, record point x the neighbour's +0xd0,
    // P+0x20), then in that frame (f31d0 of the neighbour's +0xd0) y is kept at least half the record's y on its side; both
    // bits: f1fb0 reads null pointers (the exe would crash), so the data has none (counted in the log). f3c80 (after ef860):
    // f2ba0 per side, skipped for a P+0x80 particle or one without a flagged ancestor: the distance to the neighbour's +0x110
    // clamped into [near, far] (P+0x64 bit 31: [d0 / 2, d0]; else f2e30's bounds at the mean elevation, this particle's taken at
    // the point and written to +0x2d0); both bits: both sides from the same point, blended by +0x2e0 when both moved; ef710
    // after any change. f81f0 steps the strands by level byte (f7d70 +0x6f), so a lower-level neighbour has finished this step.
    // the neighbour's +0xd0 now: its strand stepped before this one (lower level), so its frame is the written one (f0730:
    // ede90 flag 1 at its child, else the flag-0 frame of its step), origin its +0x110
    static Quaternion NbFrame(Joint n) { return n.sim && n.arc ? WrittenFrame(n, n.rigid, n.frame, n.cur, x => x.cur) : WR(n.t); }
    static Vector3 NbPos(Joint n) { return n.sim && n.arc ? n.cur : WP(n.t); }
    void SideShape(Joint j, ref Vector3 p)   // f1fb0 after ef240
    {
        int k = j.sSide == 1 ? 0 : 1; Joint n = k == 0 ? j.sL : j.sR;
        Quaternion F = NbFrame(n); Vector3 o = NbPos(n);
        p = (o + F * j.sLoc[k]) * j.sShW + p * (1f - j.sShW);
        Vector3 l = ToArc(Quaternion.Inverse(F) * (p - o)); float h = ToArc(j.sLoc[k]).y * 0.5f;
        bool beyond = ToArc(j.sLoc[k]).y >= 0f ? h < l.y : l.y < h;
        if (!beyond && l.y != h) { l.y = h; p = o + F * FromArc(l); }
    }
    bool SideClamp(Joint j, ref Vector3 p, int k)   // f2ba0
    {
        Joint n = k == 0 ? j.sL : j.sR;
        if (j.aw2 || j.sAnc == null) return false;
        Vector3 o = NbPos(n), d = p - o; float dd = d.sqrMagnitude, near, far;
        if (j.sFixed) { near = j.sd0[k] * 0.5f; far = j.sd0[k]; }
        else
        {
            j.elev = Elev(j, p, APos(j.sAnc));   // +0x2d0 at the point
            float a = (j.elev + n.elev) * 0.5f, r = j.sr[k], lmax = a * j.sSlMax[k] + r, lmin = a * j.sSlMin[k] + r;
            near = r; if (lmin < r) { near = j.sMin[k]; if (j.sMin[k] <= lmin) near = lmin; }
            far = near <= lmax ? lmax : near;
        }
        bool a1 = dd < near * near, a2 = far * far < dd;
        if (dd > 0f && (a1 || a2)) { Vector3 u = d / Mathf.Sqrt(dd); p = o + u * (a2 ? far : near); }
        return a1 || a2;
    }
    void SideLimits(Joint j, ref Vector3 p, Vector3 Pu)   // f3c80 after ef860
    {
        bool c;
        if (j.sSide != 3) c = SideClamp(j, ref p, j.sSide == 1 ? 0 : 1);
        else
        {
            Vector3 pL = p, pR = p; bool cL = SideClamp(j, ref pL, 0), cR = SideClamp(j, ref pR, 1);
            c = cL || cR; if (cL && cR) p = pL * j.sW + pR * (1f - j.sW); else if (cL) p = pL; else if (cR) p = pR;
        }
        if (c) ArcLen(j, ref p, Pu);   // ef710 against the parent's +0x110
    }
    class ClothU { public Unit u; public int mode; public bool twist; public readonly List<Joint> rows = new List<Joint>(); public List<Joint> order; }
    readonly List<ClothU> clothUs = new List<ClothU>();
    static Vector3 APos(Joint a) { return a.sim && a.arc ? a.cur : a.rMoved ? a.rP : WP(a.t); }
    static float Elev(Joint j, Vector3 p, Vector3 a)   // f1c90: angle of p - a above the plane square to the node bone's X
    {
        if (j.gnode == null) return 0f;
        Vector3 ax = ((Vector3)(WM(j.gnode) * Mc).GetColumn(0)).normalized, d = p - a; float x = Vector3.Dot(d, ax);
        return Mathf.Atan2(x, (d - ax * x).magnitude);
    }
    static bool Flagged(Joint j, Unit u) { float[] P; return u.bones != null && u.bones.TryGetValue(j.t.name, out P) && P.Length > 21 && P[21] != 0f; }   // +0x1fc bit 0 (P+0x80), the strand root by its unit
    static Vector3 SideDir(Joint j, System.Func<Joint, Vector3> P)   // f2750 / f35c0: the direction across the row by the mode
    {
        switch (j.sMode)
        {
            case 0: return P(j.sR) - P(j);
            case 1: return P(j) - P(j.sL);
            case 2: return (P(j.sR) * j.sT + P(j) * (1f - j.sT)) - P(j.sL);
            default: return P(j.sR) - (P(j.sL) * j.sT + P(j) * (1f - j.sT));
        }
    }
    static float Roll(Transform t, Vector3 d)   // atan2(-y, z) of d in the bone's arcade axes
    {
        Vector3 y = t.rotation * Mc.MultiplyVector(Vector3.up), z = t.rotation * Mc.MultiplyVector(Vector3.forward);
        return Mathf.Atan2(-Vector3.Dot(d, y), Vector3.Dot(d, z));
    }
    // f7d70: bVar16 = (record +0x11c == 0) is the first strand index of the linking loop, and only index 0 links to the last
    // strand. So +0x11c != 0 closes the row into a ring, +0x11c == 0 leaves it open (f42a0: a Cuff's default +0x11c = 1).
    // Traced +0x338 / +0x340 neighbours (round3/cape.md 1, cape_tools/ring.py): Nico's capes / mant / eri (0) open, her
    // btm_skirtA (1) a ring; Honoka's top_hem (0) open, sleeves and skirts (1) rings.
    static bool RingClosed(object o11c) { return System.Convert.ToInt32(o11c) != 0; }
    void InitClothSide(List<Joint> all, int member)
    {
        var byN = new Dictionary<string, Joint>(); foreach (var j in all) if (!byN.ContainsKey(j.t.name)) byN[j.t.name] = j;
        var sb = new System.Text.StringBuilder(); int nu = 0, nj = 0, noData = 0, notPorted = 0, noElev = 0, nSide = 0, nSide3 = 0, nSideU = 0;
        foreach (var u in all.Where(j => j.sim && j.arc).Select(j => j.u).Distinct().ToList())
        {
            int t24 = u.type & 0xffffff; if (t24 != 2 && t24 != 3 && t24 != 9 && t24 != 0xc && t24 != 0x101) continue;
            object o11c, o11e, o11f, olv;
            if (u.cloth == null || !u.cloth.TryGetValue("b11c", out o11c) || !u.cloth.TryGetValue("f2e30_mode", out o11e) || !u.cloth.TryGetValue("f35c0", out o11f) || !u.cloth.TryGetValue("levels", out olv)
                || u.bones.Values.Any(P => P.Length < 35)) { noData++; sb.Append("\n  " + u.name + ": no cloth export (b11c / levels / P+0x1c..0x28): side terms off"); continue; }
            var cu = new ClothU { u = u, mode = System.Convert.ToInt32(o11e), twist = System.Convert.ToInt32(o11f) != 0 };
            // strands as the record lists them; a strand's particle at depth k (k >= 1: the root is not in a row)
            var st = u.strands.Select(s => s.Select(n => { Joint j; return byN.TryGetValue(n, out j) && j.sim && j.arc && j.u == u ? j : null; }).ToArray()).ToList();
            System.Func<int, int, Joint> At = (i, k) => k < st[i].Length ? st[i][k] : null;
            int ns = st.Count, depth = ns > 0 ? st.Max(s => s.Length) - 1 : 0;
            for (int i = RingClosed(o11c) ? 0 : 1; i < ns && ns > 1; i++)   // f7d70: strand 0 links to the last one only on a ring (RingClosed)
                for (int k = 1; k <= depth; k++) { Joint a = At(i, k), b = At(i == 0 ? ns - 1 : i - 1, k); if (a != null && b != null) { a.sL = b; b.sR = a; } }
            for (int k = 1; k <= depth; k++)   // f7d70: each row starts at the first strand (record order) that has a particle there
                for (int i = 0; i < ns; i++) { var a = At(i, k); if (a != null) { cu.rows.Add(a); break; } }
            var lv = olv is List<object> ? ((List<object>)olv).Select(v => System.Convert.ToInt32(v)).ToList() : new List<int>();
            for (int i = 0; i < ns; i++) foreach (var j in st[i])
            {
                if (j == null) continue;
                float[] P = u.bones[j.t.name]; nj++;
                j.sDec = P[31]; j.sShW = P[32]; j.sNear = P[33]; j.sFar = P[34]; j.sv = Vector3.zero; j.sOn = true;
                uint pm = (uint)P[13]; j.sFixed = (pm & 0x80000000u) != 0;
                j.sLvl = i < lv.Count ? lv[i] : 255;   // f3fa0: the strand's level byte (record +0x121 + strand) on every particle
                j.sShOn = j.sShW > 0f && (pm & 0x20000000u) != 0; j.sSide = 0; j.sW = 0f;
                if (j.sShW > 0f && (pm & 0x20000000u) != 0) notPorted++;
                j.sAnc = null; for (var a = j.up; a != null; a = a.up) if (Flagged(a, u)) { j.sAnc = a; break; }   // e79e0 from the parent
                j.elev0 = j.elev = Flagged(j, u) || j.sAnc == null ? 0f : Elev(j, j.t.position, j.sAnc.t.position);   // f1dd0 -> f1c90 at bind
            }
            foreach (var s in st) foreach (var j in s)   // f2750 / f2310 at bind (all neighbours linked first)
            {
                if (j == null || (j.sL == null && j.sR == null)) continue;
                Vector3 me = j.t.position;
                if (j.sL == null) j.sMode = 0;
                else if (j.sR == null) j.sMode = 1;
                else
                {
                    float dL = Vector3.Distance(j.sL.t.position, me), dR = Vector3.Distance(me, j.sR.t.position);
                    if (dR <= dL) { j.sMode = 3; j.sT = dR / dL; } else { j.sMode = 2; j.sT = dL / dR; }
                    j.sW = dL / (dR + dL);   // f2750: +0x2e0
                }
                // f2750: +0x2d5 |= 1 when the left neighbour's level byte is lower, |= 2 for the right one; f2310 (flag 1): the
                // record's point = this particle's bind position in the neighbour's bind frame (+0x90 = the inverse of its +0x50)
                if (j.sL != null && j.sL.sLvl < j.sLvl) j.sSide |= 1;
                if (j.sR != null && j.sR.sLvl < j.sLvl) j.sSide |= 2;
                if (j.sL != null) j.sLoc[0] = Quaternion.Inverse(j.sL.t.rotation) * (me - j.sL.t.position);
                if (j.sR != null) j.sLoc[1] = Quaternion.Inverse(j.sR.t.rotation) * (me - j.sR.t.position);
                if (j.sShOn && j.sSide != 0) { nSide++; if (j.sSide == 3) nSide3++; }
                j.phi0 = Roll(j.t, SideDir(j, x => x.t.position));
                Joint aS = Flagged(j, u) ? j : j.sAnc; float[] P = u.bones[j.t.name]; uint sel = (((uint)P[13]) >> 16) & 3u;
                for (int k = 0; k < 2; k++)
                {
                    Joint nb = k == 0 ? j.sL : j.sR; if (nb == null) continue;
                    Joint aN = Flagged(nb, u) ? nb : nb.sAnc;
                    j.sd0[k] = Vector3.Distance(nb.t.position, me);
                    // the half range: the y or z bound by the part mask bits 16-17 (record +0x11d), else the bind length
                    bool minSide = (sel == 0 || sel == 2) ? k == 0 : k == 1; int ax = sel < 2 ? 2 : 1;
                    float m = j.len;
                    if (minSide && (j.lflags & (1 << (2 * ax))) != 0) m = -j.lmin[ax]; else if (!minSide && (j.lflags & (2 << (2 * ax))) != 0) m = j.lmax[ax];
                    j.sMax[k] = j.sd0[k] + m; j.sMin[k] = j.sd0[k] - m;
                    if (aS == null || aN == null) { j.sr[k] = j.sd0[k]; noElev++; continue; }   // f2310 returns: no ring distance
                    System.Func<Joint, Joint, Vector3> Ring = (p, a) => { Vector3 h = p.t.position - a.t.position; float dd = h.magnitude; h.y = 0f; return a.t.position + (h.sqrMagnitude > 1e-12f ? h.normalized * dd : Vector3.zero); };
                    j.sr[k] = Vector3.Distance(Ring(nb, aN), Ring(j, aS));
                    if (Mathf.Abs(j.elev0) > 1e-6f) { j.sSlMax[k] = (j.sMax[k] - j.sr[k]) / j.elev0; j.sSlMin[k] = (j.sMin[k] - j.sr[k]) / j.elev0; } else noElev++;
                }
            }
            // f7d70 +0x6f: f81f0 steps the strands by ascending level byte (first index on a tie), each root to tip (f0730)
            cu.order = Enumerable.Range(0, ns).OrderBy(i => i < lv.Count ? lv[i] : 255).ThenBy(i => i).SelectMany(i => st[i].Where(j => j != null)).Distinct().ToList();
            if (st.Any(s => s.Any(j => j != null && j.sShOn && j.sSide != 0))) nSideU++;
            clothUs.Add(cu); nu++;
            sb.Append(string.Format(System.Globalization.CultureInfo.InvariantCulture, "\n  {0} (type {1:x}): rows {2}{6}, side pass mode {3}, roll {4}; {5}", u.name, u.type, cu.rows.Count, cu.mode, cu.twist ? "on" : "off",
                string.Join("; ", st.SelectMany(s => s).Where(j => j != null && j.sMode >= 0).Take(3).Select(j => string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "{0}: d0 {1:F3} r {2:F3} [{3:F3}, {4:F3}] elev0 {5:F1} k {6:F2}/{7:F2}/{8:F2}", j.t.name, j.sd0[1], j.sr[1], j.sMin[1], j.sMax[1], j.elev0 * Mathf.Rad2Deg, j.sDec, j.sNear, j.sFar)).ToArray()), RingClosed(o11c) ? " (ring)" : " (open)"));
        }
        Debug.Log("[ARCCLOTH] member " + member + ": " + nu + " cloth units, " + nj + " particles; " + noData + " units without cloth data, " + notPorted
            + " particles with P+0x20 > 0 and P+0x64 bit 29, " + nSide + " of them with a lower-level neighbour (side shape / limits on, " + nSideU + " units; " + nSide3 + " with both, f1fb0 skips those), " + noElev + " sides without a bind elevation or ring (bounds fixed)" + sb);
        clothUs.Sort((a, b) => a.u.ord.CompareTo(b.u.ord));
        stepGroups = null;   // StepGroups takes the cloth units' strand order
    }
    // f68f0 runs the units in list order and each unit's f81f0 rolls its rows (f35c0) and writes the bones at its turn, so the
    // drawn bones carry the LAST unit's roll: Nico's DM_08 / DM_12 rows are rolled by capeL / capeR (ord 2 / 3), then by capeB
    // (ord 9) over its own rows, then mant's roots (ord 10). ClothRoll interleaves the roll-only units (XRollDrawn) and the
    // foreign-root re-aims (XAimDrawn) by comparing ords with the cloth units in list order, but clothUs was in joint (depth)
    // order (Nico: btm_skirtA 17 first, capeR 3 before capeL 2, mant 10 last): every roll-only and re-aim ran before the first
    // cloth unit, so capeL / capeR re-rolled DM_08 / DM_12 after capeB (round3/cape.md 3). Step's per-group calls were in order.
    void SidePass(Joint start, bool blend)   // f2e30 along one row (start .. its right neighbours, around a ring once)
    {
        for (var A = start; ;)
        {
            var B = A.sR; if (B == null) return;
            bool near = A.sNear != 0f || B.sNear != 0f, far = A.sFar != 0f || B.sFar != 0f;
            if (near || far)
            {
                Vector3 d = A.cur - B.cur; float dd = d.sqrMagnitude, dmin, dmax;
                if (A.sFixed) dmin = dmax = A.sd0[1];
                else
                {
                    float a = (B.elev + A.elev) * 0.5f, r = A.sr[1], lmax = a * A.sSlMax[1] + r, lmin = a * A.sSlMin[1] + r;
                    dmin = r; if (lmin < r) { dmin = A.sMin[1]; if (A.sMin[1] <= lmin) dmin = lmin; }
                    dmax = dmin <= lmax ? lmax : dmin;
                }
                bool isNear = near && dd < dmin * dmin, isFar = !isNear && far && dd > dmax * dmax;
                if ((isNear || isFar) && dd > 1e-12f)
                {
                    Vector3 c = B.cur + d / Mathf.Sqrt(dd) * (isNear ? dmin : dmax) - A.cur; float cm = c.magnitude;
                    float kA = isNear ? A.sNear : A.sFar, kB = isNear ? B.sNear : B.sFar;
                    if (blend && A.sL != null) { Vector3 w = (isNear ? A.sL.cur - A.cur : A.cur - A.sL.cur).normalized; A.sv += (w * cm + c) * (0.5f * kA); }
                    else A.sv += c * kA;
                    if (blend && B.sR != null) { Vector3 w = (isNear ? B.sR.cur - B.cur : B.cur - B.sR.cur).normalized; B.sv += (w * cm - c) * (0.5f * kB); }
                    else B.sv -= c * kB;
                }
            }
            A = B; if (A == start) return;
        }
    }
    void ClothRoll()   // f35c0 on the drawn bones: each row particle's bone turned about its X to its bind roll to the row
    {
        int xi = 0, xa = 0;
        foreach (var cu in clothUs)
        {
            while (xi < xrolls.Count && cu.u != null && xrolls[xi].u.ord < cu.u.ord) XRollDrawn(xrolls[xi++]);   // spec_b D: in unit order
            while (xa < xAimOrds.Count && cu.u != null && xAimOrds[xa] <= cu.u.ord) XAimDrawn(xAimOrds[xa++]);   // a child unit's re-aim of its foreign roots, before its roll
            if (!cu.twist) continue;
            foreach (var start in cu.rows)
                for (var j = start; j != null && j.sMode >= 0;)
                {
                    if (RollOn(cu, j))
                    {
                        Quaternion jr = WR(j.t, j.vi);
                        Vector3 X = jr * Mc.MultiplyVector(Vector3.right), dp = Vector3.ProjectOnPlane(SideDir(j, x => x.disp), X);
                        Vector3 w0 = Vector3.ProjectOnPlane(jr * Mc.MultiplyVector(new Vector3(0f, -Mathf.Sin(j.phi0), Mathf.Cos(j.phi0))), X);
                        if (dp.sqrMagnitude > 1e-12f && w0.sqrMagnitude > 1e-12f)
                        {
                            float al = Vector3.SignedAngle(w0, dp, X);
                            RollKeep(j, Quaternion.AngleAxis(al, X) * jr);
                            var up = j.up;
                            if (j.rollUp)
                            {   // the flagged parent (a strand root) turns the same about its own X; this bone keeps its world pose
                                Vector3 sp = WP(j.t, j.vi); Quaternion sq = WR(j.t, j.vi), ur = WR(up.t, j.vu);
                                if (RollKeepOn) RollKeep(up, Quaternion.AngleAxis(al, ur * Mc.MultiplyVector(Vector3.right)) * ur);   // every bone below it keeps its pose
                                else { SetWR(up.t, j.vu, Quaternion.AngleAxis(al, ur * Mc.MultiplyVector(Vector3.right)) * ur); SetWP(j.t, j.vi, sp); SetWR(j.t, j.vi, sq); }
                            }
                        }
                    }
                    j = j.sR; if (j == start) break;
                }
        }
        while (xi < xrolls.Count) XRollDrawn(xrolls[xi++]);
        while (xa < xAimOrds.Count) XAimDrawn(xAimOrds[xa++]);
    }
    // f35c0 turns each row particle's frame (+0xd0) and writes it to that particle's own bone table entry: the bones below
    // keep the matrices they were written with. Our drawn bones are a Transform hierarchy, so turning one turned its child
    // particles' bones with it (d106 kneel 108.5 s: btm_skirt DM_12_03_end drawn 2.5 cm off its particle, DM_01_02 /
    // DM_12_02 / DM_11_03_end 15-28 deg off the arcade's written frames). Now the joints hanging from it keep their world pose,
    // as the aims do (XRollDrawn / XAimDrawn). -arcswingrollkeep 0: as before (a roll carried the bones below).
    static readonly bool RollKeepOn = AF("-arcswingrollkeep");
    void RollKeep(Joint j, Quaternion q)
    {
        if (!RollKeepOn) { SetWR(j.t, j.vi, q); return; }
        if (j.dk == null) j.dk = joints.Where(x => x.up == j && x.t != j.t).ToArray();
        var ks = j.dk; int n = Mathf.Min(ks.Length, xkP.Length);
        for (int i = 0; i < n; i++) { xkP[i] = WP(ks[i].t, ks[i].vi); xkR[i] = WR(ks[i].t, ks[i].vi); }
        SetWR(j.t, j.vi, q);
        for (int i = 0; i < n; i++) { SetWP(ks[i].t, ks[i].vi, xkP[i]); SetWR(ks[i].t, ks[i].vi, xkR[i]); }
    }

    // The arcade's absolute lengths per step, the force (eec00, P+0x10 x the bind direction / frame) and the kick (P+0x18), are
    // arcade units; our world is the arcade's times the outfit root's scale (ArcHd / ArcOutfit: member scale, e.g. 1.0411 on
    // Honoka d004, 1.0429 on the Saint Snow girls). Unscaled they were 4 % short (HAIRARM.md 7: Honoka hairB_G force 0.6712
    // arcade cm against the arcade's 0.7000, the tips 0.15 cm median off).
    float uScale = 1f;
    // ---- PhysicsUnitDblChain (unit type 10, f70b0 / f7550; notes/arcade_coverage/outfit_clip/NOTES.md). Nico d014's gold chains
    // (tops_chain_L / _R) are the only type-10 units in the data; phys_export / coll_export skipped them (no strands), so the
    // chain hung rigid from the tie clip and cut through her dress (photo later_1204/nico_gold_chain_clip.png).
    // f70b0: chain A = one ConstraintPointDbl particle per bone 0 .. n-1 (ebdd0 root, ebc70 children, the unit P +0x1c merged
    // per bone record), chain B = bones n-1 down to 2 (root on bone n-1); +0x58 = n, +0x5c = n-3, +0x60 = 1 / (n-3).
    // ConstraintPointDbl has ConstraintPoint's slots (vtable 72b568, INVENTORY.md). f7550 per step: f0730(A), f0730(B), then for
    // i = 0 .. n-3 the A particle of bone i+1 and the B particle of the same bone both get w B + (1-w) A at +0x110 (w = i / (n-3));
    // then f1b10(A) writes every A particle, re-aimed at its child (ede90 flag 1, no flag test). B is never written.
    // Here: A's middle bones are this unit's joints; A's root and last bone are usually other units' particles (tops_chain_bind
    // hangs bone 0 from the tie and bone n-1 from Bip001_Hips, both stepped earlier in the unit list). B's root reads the bone
    // table of bone n-1 (f01c0) = that earlier particle (A's own f0730 does not write it: P+0x81 / 0x82 set, 0x84 clear), so B
    // hangs from it (j.up = that joint, the foreign-root path). A's last particle, when another unit owns bone n-1, is an
    // extra joint written last (f1b10's final write of that bone).
    class Dbl { public Unit u; public Joint[] A, B; public float step; }
    readonly List<Dbl> dbls = new List<Dbl>();
    void BuildDbl(List<KeyValuePair<Unit, List<Joint[]>>> unitStrands, List<Joint> all, int member)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var kv in unitStrands)
        {
            var u = kv.Key; if ((u.type & 0xffffff) != 10) continue;
            foreach (var js in kv.Value)
            {
                int n = js.Length;
                bool ok = n >= 4 && js[n - 1].sim; for (int k = 1; k < n - 1 && ok; k++) ok = js[k].sim && js[k].u == u && js[k].up == js[k - 1];
                if (!ok) { sb.Append(" " + u.name + ":skipped(" + n + " bones, chain not built whole)"); continue; }
                System.Func<Transform, Joint, Joint> G = (t, up) => new Joint { t = t, bindLocal = t.localRotation, sim = true, u = u, up = up, len = Vector3.Distance(t.position, up.t.position), torso = js[1].torso };
                var A = (Joint[])js.Clone();
                if (js[n - 1].u != u || js[n - 1].up != js[n - 2])
                {   // bone n-1 belongs to another unit (or hangs elsewhere): A's own last particle, written after it
                    var a = G(js[n - 1].t, js[n - 2]); A[n - 1] = a; all.Add(a);
                    js[n - 2].child = a;
                }
                var B = new Joint[n - 2]; B[0] = js[n - 1];
                for (int k = 1; k < n - 2; k++) { B[k] = G(js[n - 1 - k].t, B[k - 1]); B[k].ghost = true; all.Add(B[k]); if (k > 1 || B[0].u == u) B[k - 1].child = B[k]; }
                dbls.Add(new Dbl { u = u, A = A, B = B, step = 1f / (n - 3) });
                sb.Append(" " + u.name + ":A " + n + " B " + (n - 2) + " (B root " + B[0].t.name + (B[0].u != null && B[0].u != u ? " of " + B[0].u.name : "") + ")");
            }
        }
        if (sb.Length > 0) Debug.Log("[ARCSWING] member " + member + " DblChain (type 10):" + sb);
    }
    void DblBlend(int ord)   // f7550 after both chains stepped
    {
        foreach (var d in dbls)
        {
            if (d.u.ord != ord) continue;
            int n = d.A.Length; float w = 0f;
            for (int i = 0; i <= n - 3; i++, w += d.step)
            {
                int bi = n - i - 2; if (bi >= d.B.Length || bi < 1) continue;   // bone i+1 in B (B[0] is the root: never blended)
                Joint a = d.A[i + 1], b = d.B[bi];
                Vector3 p = b.cur * w + a.cur * (1f - w); a.cur = p; b.cur = p;
            }
        }
    }
    void Step()   // stepCount: the gain nodes refresh once per step
    {
        stepCount++;
        if (RecollLogOn) RecollLog();
        uScale = spaceRoot != null ? WLossy(spaceRoot).y : 1f;
        // f68f0 runs the units in list order. A physics unit steps its strands (parents first), then its row pass (f81f0,
        // record +0x11e); f0730: after a particle's child chain stepped, ede90 flag 1 turns its rigid-chain frame (+0x50) the
        // shortest way so the bind direction to the child (+0x14c) points at the child, and that frame (+0xd0) is written to
        // the bone (without a child, or with P+0x82, the flag-0 frame of its own step). A GenHit unit's slot (fcd20 -> d99b0)
        // rebuilds its mesh from the bone table there, so the units before it in the list are read as written this step and
        // the ones after it as written by the last step (raw Honoka trace: the outer skirt's touching particles sit on the
        // skirtB_hit mesh of this step's inner skirt, median 0.06 mm, vs 0.6 mm on the last step's; physwork/fixes_20261125.md)
        int from = int.MinValue, xi = 0;
        tabOn = true;
        foreach (var j in joints) if (j.claims != null)   // the bone table at the step's start: the pinned roots' bones after the pre-passes
        { j.tab = WR(j.t, j.vi); j.tabP = j.rP = WP(j.t, j.vi); j.rMoved = true; foreach (var c in j.claims) if (c.shadow != null) c.shadow.rMoved = false; }
        foreach (var g in StepGroups())
        {
            while (xi < xrolls.Count && xrolls[xi].u.ord < g.Key) { int o = xrolls[xi].u.ord; GenSlots(from, o); from = o; XRollStep(xrolls[xi++]); }   // spec_b D: a roll-only unit's turn
            long q0 = PT(); GenSlots(from, g.Key); from = g.Key; PH(14, q0); q0 = PT();
            RootStep(g.Key);   // f01c0 -> efe30 for the unit's masked roots before its strands step
            foreach (var j in g.Value) ArcStepOne(j);
            if (dbls.Count > 0) DblBlend(g.Key);   // f7550: chain A, chain B, then the blend (type 10)
            PH(15, q0); q0 = PT();
            foreach (var cu in clothUs) if (cu.mode >= 1 && cu.u != null && cu.u.ord == g.Key) foreach (var r in cu.rows) SidePass(r, cu.mode == 2);
            foreach (var j in g.Value) j.frameW = WrittenFrame(j, j.rigid, j.frame, j.cur, x => x.cur);
            XRootAim(g.Key);
            ClaimStep(g.Key);
            StepRoots(g.Key); PH(16, q0);
        }
        while (xi < xrolls.Count) { int o = xrolls[xi].u.ord; GenSlots(from, o); from = o; XRollStep(xrolls[xi++]); }
        { long q0 = PT(); GenSlots(from, int.MaxValue); PH(14, q0); }
        tabOn = false;
    }
    // audit 3 M-1: what the bone table holds after a unit stepped, for the GenHit slots after it. f0730: a pinned strand root
    // (f01c0 takes its bone's matrix) is re-aimed at its child after the child chain stepped (ede90 flag 1) and written to its
    // bone (unless P+0x82 / the write flags keep it); then f81f0 (after every strand of the unit) runs f35c0 (record +0x11f):
    // each row particle's frame (+0xd0) turned about its X so the row lies at its bind roll, the flagged parent by the same
    // angle, and writes the bones (ARC_COLLISION.md 3d, 3e). Here those frames go to frameW (read only by GenFrame) of the
    // particles and of the pinned roots (GenFrame used the un-aimed bind bone for a root and the un-rolled frames before).
    // The drawn bones keep their own pass (FrameSteps: re-aim, then ClothRoll on disp).
    Dictionary<int, List<Joint>> rootsByOrd; Dictionary<int, List<KeyValuePair<Joint, RootClaim>>> claimsByOrd;
    static Quaternion AimAt(Quaternion q, Vector3 off, Vector3 d)   // ede90 flag 1: q turned the shortest way so its bind offset off points along d
    {
        Vector3 a = q * off; return a.sqrMagnitude > 1e-12f && d.sqrMagnitude > 1e-12f ? Quaternion.FromToRotation(a, d) * q : q;
    }
    // after a unit's strands stepped: f0730 on its root particle of each claimed root, re-aimed at its child from
    // the table's matrix (tab) and written to the table, unless the unit's flags for the root say not to
    void ClaimStep(int ord)
    {
        if (claimsByOrd == null)
        {
            claimsByOrd = new Dictionary<int, List<KeyValuePair<Joint, RootClaim>>>();
            foreach (var j in joints) if (j.claims != null) foreach (var c in j.claims)
            { List<KeyValuePair<Joint, RootClaim>> l; if (!claimsByOrd.TryGetValue(c.ord, out l)) claimsByOrd[c.ord] = l = new List<KeyValuePair<Joint, RootClaim>>(); l.Add(new KeyValuePair<Joint, RootClaim>(j, c)); }
        }
        List<KeyValuePair<Joint, RootClaim>> cs; if (!claimsByOrd.TryGetValue(ord, out cs)) return;
        foreach (var kv in cs)
        {
            Joint j = kv.Key; var c = kv.Value;
            if (!c.noWrite)   // written: the point (moved by this unit's root collision) and the frame, re-aimed unless P+0x82
            {
                Vector3 o = ClaimPos(c, j);
                if (!c.noAim) j.tab = AimAt(j.tab, c.child.offLocal, c.child.cur - o);
                j.tabP = j.rP = o;
            }
            j.frameW = j.tab;   // what GenFrame reads for the bone
        }
    }
    void StepRoots(int ord)
    {
        if (rootsByOrd == null)
        {
            rootsByOrd = new Dictionary<int, List<Joint>>();
            foreach (var j in joints) if (!j.sim && j.claims == null && j.child != null && j.child.arc && j.child.u != null)   // a claimed root: ClaimStep
            { List<Joint> l; if (!rootsByOrd.TryGetValue(j.child.u.ord, out l)) rootsByOrd[j.child.u.ord] = l = new List<Joint>(); l.Add(j); }
        }
        List<Joint> rs;
        if (rootsByOrd.TryGetValue(ord, out rs))
            foreach (var j in rs) { Quaternion q = WR(j.t, j.vi); j.frameW = j.noAim || j.noWrite ? q : WrittenFrame(j, q, q, RootPos(j, j.vi), x => x.cur); }
        foreach (var cu in clothUs) if (cu.twist && cu.u != null && cu.u.ord == ord) RollFrames(cu);
    }
    // f35c0.c 157-200: the parent particle is rolled with the row particle when it is the first flagged ancestor, P+0x82 clear
    // (+0x1fc & 4, ec9d0.c 56) and 0x10000000 clear, whoever drives its bone: mant rolls its pinned roots DM_08_03 .. 12_03
    // (capeL / capeR / cape_10 / av bones), eri*_02 their 01 roots (round3/cape.md 2).
    static bool RollOn(ClothU cu, Joint j)   // perf: the bone-table flags ClothRoll / RollFrames read, once per joint (the table and the links do not change)
    {
        if (j.rollOn < 0)
        {
            float[] P = cu.u.bones[j.t.name];
            j.rollOn = (sbyte)(((((uint)P[13]) & 0x10000000u) == 0) ? 1 : 0);
            var up = j.up; float[] Pu;
            j.rollUp = up != null && j.sAnc == up && cu.u.bones.TryGetValue(up.t.name, out Pu) && Pu.Length > 23 && Pu[23] == 0f && (((uint)Pu[13]) & 0x10000000u) == 0;
        }
        return j.rollOn == 1;
    }
    void RollFrames(ClothU cu)   // f35c0 on the step's particle frames (ClothRoll below does the same on the drawn bones)
    {
        foreach (var start in cu.rows)
            for (var j = start; j != null && j.sMode >= 0;)
            {
                if (RollOn(cu, j))
                {
                    Vector3 X = j.frameW * Mc.MultiplyVector(Vector3.right), dp = Vector3.ProjectOnPlane(SideDir(j, x => x.cur), X);
                    Vector3 w0 = Vector3.ProjectOnPlane(j.frameW * Mc.MultiplyVector(new Vector3(0f, -Mathf.Sin(j.phi0), Mathf.Cos(j.phi0))), X);
                    if (dp.sqrMagnitude > 1e-12f && w0.sqrMagnitude > 1e-12f)
                    {
                        float al = Vector3.SignedAngle(w0, dp, X);
                        j.frameW = Quaternion.AngleAxis(al, X) * j.frameW;
                        var up = j.up;
                        if (j.rollUp)
                            up.frameW = Quaternion.AngleAxis(al, up.frameW * Mc.MultiplyVector(Vector3.right)) * up.frameW;
                    }
                }
                j = j.sR; if (j == start) break;
            }
    }
    // ---- spec_b D: cross-unit ClothRoll (step.md item 4) ----
    // f81f0 runs f0730 on every strand of a unit, then (record +0x11f) f35c0 along each row. A cloth unit whose row particles
    // are all driven by earlier units (Nico c9_d011 capeB / capeF: every particle P+0x81, so f01c0 copies the bone the owner
    // wrote, trk_av2.py (c) 0.000 mm) still rolls at its turn over its own rows: its strands, its ring flag (+0x11c), its
    // neighbours and bind rolls (f2750 +0x2d6 / 0x2d8 / 0x2dc at load): each row particle's +0xd0 (= that bone) turned about
    // its X so the row lies at its bind roll, the flagged parent by the same angle when it is the direct parent, not pinned
    // (+0x1fc & 4) and not 0x10000000, both written to the bone table (f35c0.c). Here: the owners' frameW at the unit's turn
    // in Step (between the step groups around its order, GenHit slots split there) and the drawn bones in ClothRoll before
    // the first own-particle cloth unit with a higher order. f2e30 is not run on them (capeB / capeF: mode 0).
    class XNode { public Joint j, up; public XNode L, R; public int mode = -1; public float sT, phi0; public bool on, rollUp; }
    class XRollU { public Unit u; public readonly List<XNode> rows = new List<XNode>(); public readonly List<XAim> aims = new List<XAim>(); }
    // f81f0 -> f0730 on each strand of the roll-only unit before its rows roll: every particle is pinned (f01c0 copies the bone
    // table), the child chain runs first, then (f0730.c 22-26) a particle with +0x1fc & 4 clear (P+0x82) is turned by ede90
    // flag 1 so its bind direction to ITS UNIT'S strand child points at that child, and written (f0730.c 27-45: the write is
    // skipped only for (+0x1fc & 0x16) == 6). capeB's strands skip a bone (DM_08_00, 08_01, 08_03; DM_12 likewise), so capeB
    // turns DM_08_01 / 12_01 at DM_08_03 / 12_03, not at 08_02 / 12_02 as capeL / capeR did; its DM_09 / 11 rows turn the
    // ChainAv2 bones (09_av / 11_av aim at the parent, spec_b C) at their strand child (round3/cape.md 5).
    class XAim { public Joint j, c; public Vector3 off; public Joint[] kids; }
    readonly List<XRollU> xrolls = new List<XRollU>();
    static Vector3 XSide(XNode n, System.Func<Joint, Vector3> P)   // f35c0's side vector by the row mode (as SideDir)
    {
        switch (n.mode)
        {
            case 0: return P(n.R.j) - P(n.j);
            case 1: return P(n.j) - P(n.L.j);
            case 2: return (P(n.R.j) * n.sT + P(n.j) * (1f - n.sT)) - P(n.L.j);
            default: return P(n.R.j) - (P(n.L.j) * n.sT + P(n.j) * (1f - n.sT));
        }
    }
    void InitXRoll(List<Unit> units, List<Joint> all, int member)
    {
        var byN = new Dictionary<string, Joint>(); foreach (var j in all) if (!byN.ContainsKey(j.t.name)) byN[j.t.name] = j;
        var sb = new System.Text.StringBuilder();
        foreach (var u in units.OrderBy(x => x.ord))
        {
            int t24 = u.type & 0xffffff; if (t24 != 2 && t24 != 3 && t24 != 9 && t24 != 0xc && t24 != 0x101) continue;
            object o11c, o11f;
            if (u.cloth == null || u.bones == null || !u.cloth.TryGetValue("b11c", out o11c) || !u.cloth.TryGetValue("f35c0", out o11f) || System.Convert.ToInt32(o11f) == 0) continue;
            if (all.Any(j => j.sim && j.arc && j.u == u)) continue;   // own particles: InitClothSide / RollFrames
            var st = u.strands.Select(s => s.Select(n => { Joint j; return byN.TryGetValue(n, out j) ? j : null; }).ToArray()).ToList();
            int ns = st.Count, depth = ns > 0 ? st.Max(s => s.Length) - 1 : 0; if (ns < 2 || depth < 1) continue;
            var nd = new XNode[ns, depth + 1]; int cnt = 0;
            for (int i = 0; i < ns; i++)
                for (int k = 1; k < st[i].Length; k++)
                {
                    var j = st[i][k]; float[] P; if (j == null || !j.sim || !j.arc || !u.bones.TryGetValue(j.t.name, out P) || P.Length < 24) continue;
                    var n = nd[i, k] = new XNode { j = j, up = st[i][k - 1] }; cnt++;
                    n.on = (((uint)P[13]) & 0x10000000u) == 0;
                    Joint anc = Flagged(j, u) ? j : null;   // e79e0 from the parent: the first flagged particle up the unit's strand
                    if (anc == null) for (int m = k - 1; m >= 0; m--) if (st[i][m] != null && Flagged(st[i][m], u)) { anc = st[i][m]; break; }
                    float[] Pu; n.rollUp = n.up != null && anc == n.up && u.bones.TryGetValue(n.up.t.name, out Pu) && Pu.Length > 23 && Pu[23] == 0f && (((uint)Pu[13]) & 0x10000000u) == 0;
                }
            if (cnt == 0) continue;
            var x = new XRollU { u = u };
            {   // f7d70 +0x6f: strands by ascending level byte (+0x2d4, first index on a tie), f81f0 runs f0730 in that order
                object olv; var lv = u.cloth.TryGetValue("levels", out olv) && olv is List<object> ? ((List<object>)olv).Select(v => System.Convert.ToInt32(v)).ToList() : null;
                var order = Enumerable.Range(0, ns).OrderBy(i => lv != null && i < lv.Count ? lv[i] : 255).ThenBy(i => i).ToList();
                foreach (int i in order)
                    for (int k = st[i].Length - 2; k >= 0; k--)   // the child chain first: the deepest aim first
                    {
                        Joint j = st[i][k], c = st[i][k + 1]; float[] P;
                        if (j == null || c == null || !u.bones.TryGetValue(j.t.name, out P) || P.Length < 24 || P[23] != 0f) continue;
                        x.aims.Add(new XAim { j = j, c = c, off = Quaternion.Inverse(j.t.rotation) * (c.t.position - j.t.position), kids = all.Where(q => q.up == j).ToArray() });   // +0x14c at load (bind)
                    }
            }
            for (int i = RingClosed(o11c) ? 0 : 1; i < ns; i++)   // f7d70: strand 0 links to the last one only on a ring (RingClosed)
                for (int k = 1; k <= depth; k++) { XNode a = nd[i, k], b = nd[i == 0 ? ns - 1 : i - 1, k]; if (a != null && b != null) { a.L = b; b.R = a; } }
            for (int k = 1; k <= depth; k++) for (int i = 0; i < ns; i++) if (nd[i, k] != null) { x.rows.Add(nd[i, k]); break; }
            foreach (var n in nd)
            {
                if (n == null || (n.L == null && n.R == null)) continue;
                Vector3 me = n.j.t.position;   // f2750 at load (bind)
                if (n.L == null) n.mode = 0;
                else if (n.R == null) n.mode = 1;
                else
                {
                    float dL = Vector3.Distance(n.L.j.t.position, me), dR = Vector3.Distance(me, n.R.j.t.position);
                    if (dR <= dL) { n.mode = 3; n.sT = dR / dL; } else { n.mode = 2; n.sT = dL / dR; }
                }
                n.phi0 = Roll(n.j.t, XSide(n, y => y.t.position));
            }
            xrolls.Add(x);
            sb.Append("\n  " + u.name + " (ord " + u.ord + "): " + cnt + " row particles of other units, rows " + x.rows.Count + ", ring " + RingClosed(o11c) + ", strand aims " + x.aims.Count + ", parent rolls " + nd.Cast<XNode>().Count(n => n != null && n.rollUp)
                + "; " + string.Join(" ", nd.Cast<XNode>().Where(n => n != null).Select(n => n.j.t.name.Substring(Mathf.Max(0, n.j.t.name.Length - 8)) + "<" + n.j.u.name).ToArray()));
        }
        if (xrolls.Count > 0) Debug.Log("[ARCXROLL] member " + member + ": " + xrolls.Count + " roll-only cloth units" + sb);
    }
    void XRollStep(XRollU x)   // f35c0 on the bone table (frameW) at the unit's turn
    {
        foreach (var a in x.aims)   // f0730 / ede90 flag 1 first (XAim): each pinned particle turned at its strand child in this unit
        {
            Vector3 v = a.j.frameW * a.off, d = (a.c.sim && a.c.arc ? a.c.cur : RootPos(a.c, a.c.vi)) - (a.j.sim && a.j.arc ? a.j.cur : RootPos(a.j, a.j.vi));
            if (v.sqrMagnitude > 1e-12f && d.sqrMagnitude > 1e-12f) a.j.frameW = Quaternion.FromToRotation(v, d) * a.j.frameW;
        }
        foreach (var start in x.rows)
            for (var n = start; n != null && n.mode >= 0;)
            {
                var j = n.j;
                if (n.on)
                {
                    Vector3 X = j.frameW * Mc.MultiplyVector(Vector3.right), dp = Vector3.ProjectOnPlane(XSide(n, APos), X);
                    Vector3 w0 = Vector3.ProjectOnPlane(j.frameW * Mc.MultiplyVector(new Vector3(0f, -Mathf.Sin(n.phi0), Mathf.Cos(n.phi0))), X);
                    if (dp.sqrMagnitude > 1e-12f && w0.sqrMagnitude > 1e-12f)
                    {
                        float al = Vector3.SignedAngle(w0, dp, X);
                        j.frameW = Quaternion.AngleAxis(al, X) * j.frameW;
                        if (n.rollUp) n.up.frameW = Quaternion.AngleAxis(al, n.up.frameW * Mc.MultiplyVector(Vector3.right)) * n.up.frameW;
                    }
                }
                n = n.R; if (n == start) break;
            }
    }
    void XRollDrawn(XRollU x)   // the same on the drawn bones (as ClothRoll)
    {
        foreach (var a in x.aims)   // f0730 / ede90 flag 1 first (XAim), on the drawn bones; the bones below keep their world pose
        {
            Quaternion q = WR(a.j.t, a.j.vi); Vector3 v = q * a.off, d = (a.c.sim && a.c.arc ? a.c.disp : WP(a.c.t, a.c.vi)) - (a.j.sim && a.j.arc ? a.j.disp : WP(a.j.t, a.j.vi));
            if (v.sqrMagnitude <= 1e-12f || d.sqrMagnitude <= 1e-12f) continue;
            var ks = a.kids; for (int i = 0; i < ks.Length; i++) { xkP[i] = WP(ks[i].t, ks[i].vi); xkR[i] = WR(ks[i].t, ks[i].vi); }
            SetWR(a.j.t, a.j.vi, Quaternion.FromToRotation(v, d) * q);
            for (int i = 0; i < ks.Length; i++) { SetWP(ks[i].t, ks[i].vi, xkP[i]); SetWR(ks[i].t, ks[i].vi, xkR[i]); }
        }
        foreach (var start in x.rows)
            for (var n = start; n != null && n.mode >= 0;)
            {
                var j = n.j;
                if (n.on)
                {
                    Quaternion jr = WR(j.t, j.vi);
                    Vector3 X = jr * Mc.MultiplyVector(Vector3.right), dp = Vector3.ProjectOnPlane(XSide(n, y => y.sim && y.arc ? y.disp : WP(y.t, y.vi)), X);
                    Vector3 w0 = Vector3.ProjectOnPlane(jr * Mc.MultiplyVector(new Vector3(0f, -Mathf.Sin(n.phi0), Mathf.Cos(n.phi0))), X);
                    if (dp.sqrMagnitude > 1e-12f && w0.sqrMagnitude > 1e-12f)
                    {
                        float al = Vector3.SignedAngle(w0, dp, X);
                        RollKeep(j, Quaternion.AngleAxis(al, X) * jr);
                        if (n.rollUp)
                        {   // the parent turns the same about its own X; this bone keeps its world pose
                            var up = n.up; int ui = VI(up.t);
                            Vector3 sp = WP(j.t, j.vi); Quaternion sq = WR(j.t, j.vi), ur = WR(up.t, ui);
                            if (RollKeepOn && up.vi == ui) RollKeep(up, Quaternion.AngleAxis(al, ur * Mc.MultiplyVector(Vector3.right)) * ur);
                            else { SetWR(up.t, ui, Quaternion.AngleAxis(al, ur * Mc.MultiplyVector(Vector3.right)) * ur); SetWP(j.t, j.vi, sp); SetWR(j.t, j.vi, sq); }
                        }
                    }
                }
                n = n.R; if (n == start) break;
            }
    }
    // spec_b D / f01c0: a strand whose root particle another unit drives (mant's DM_08_03 .. 12_03, eriL_02's 02_01, Eli's
    // btm_ribbon roots) sees that root as its own unit's root step does: f01c0 copies the bone table (+0x50 = +0xd0 = the
    // bone the owner wrote at its turn, then any later unit's roll), not the owner's own step frame.
    // f0730 in the child's unit: its pinned root (the other unit's particle, f01c0) is re-aimed at its child after the child
    // chain stepped (ede90 flag 1) and written to the bone, unless that unit's P+0x82 for the root says not to (as StepRoots
    // for a non-particle root). The owner's own turn wrote the flag-0 frame (WrittenFrame: no foreign child).
    Dictionary<int, List<KeyValuePair<Joint, Joint>>> xRootsByOrd; List<int> xAimOrds; Dictionary<Joint, Joint[]> xAimKids;
    void XRootsBuild()
    {
        if (xRootsByOrd != null) return;
        xRootsByOrd = new Dictionary<int, List<KeyValuePair<Joint, Joint>>>(); var seen = new HashSet<Joint>(); var firstOf = new HashSet<KeyValuePair<Joint, Unit>>();
        foreach (var c in joints)
        {
            var o = c.up; if (!c.sim || !c.arc || c.u == null || o == null || !o.sim || !o.arc || o.u == c.u) continue;
            if (!firstOf.Add(new KeyValuePair<Joint, Unit>(o, c.u))) continue;   // c.u's first strand child of o (o.child is o's own strand's)
            float[] Pr; if (c.u.bones == null || !c.u.bones.TryGetValue(o.t.name, out Pr) || Pr.Length < 24 || Pr[23] != 0f) continue;   // P+0x82: not re-aimed
            seen.Add(o);
            List<KeyValuePair<Joint, Joint>> l; if (!xRootsByOrd.TryGetValue(c.u.ord, out l)) xRootsByOrd[c.u.ord] = l = new List<KeyValuePair<Joint, Joint>>();
            l.Add(new KeyValuePair<Joint, Joint>(o, c));
        }
        xAimOrds = xRootsByOrd.Keys.OrderBy(k => k).ToList();
        xAimKids = new Dictionary<Joint, Joint[]>();
        foreach (var o in seen) xAimKids[o] = joints.Where(k => k.up == o).ToArray();
    }
    void XRootAim(int ord)
    {
        XRootsBuild();
        List<KeyValuePair<Joint, Joint>> rs; if (!xRootsByOrd.TryGetValue(ord, out rs)) return;
        foreach (var kv in rs)
        {
            Joint o = kv.Key, c = kv.Value; Vector3 a = o.frameW * c.offLocal, d = c.cur - o.cur;
            if (a.sqrMagnitude > 1e-12f && d.sqrMagnitude > 1e-12f) o.frameW = Quaternion.FromToRotation(a, d) * o.frameW;
        }
    }
    // the same re-aim on the drawn bones, at the child unit's turn in ClothRoll's unit order (after earlier units' rolls,
    // before that unit's own roll, as in Step: XRootAim then RollFrames). The write pass gave these bones the owner's flag-0
    // frame (WrittenFrame: no foreign child); without this the drawn DM_xx_02 never turned to its skirt2 child (build 3:
    // Kotori's btm_skirt vertices on DM_xx_02 5 cm inside the thighs, 118 gate windows, step.md item 1). The bones below keep
    // their world pose. A bone the owner does not write (noWrite: its animated matrix) is left as it is.
    void XAimDrawn(int ord)
    {
        List<KeyValuePair<Joint, Joint>> rs; if (!xRootsByOrd.TryGetValue(ord, out rs)) return;
        foreach (var kv in rs)
        {
            Joint o = kv.Key, c = kv.Value; if (o.noWrite) continue;
            if (o.sq != null) { o.sqS = 1f; if (o.xr != null) foreach (var s in o.xr) if (s.ru == c.u && s.rst && s.rMoved) o.sqS = Squash(c, s.rD); }   // this unit's write is the bone's last
            Quaternion q = WR(o.t, o.vi); Vector3 a = q * c.offLocal, d = c.disp - o.disp;
            if (a.sqrMagnitude <= 1e-12f || d.sqrMagnitude <= 1e-12f) continue;
            var ks = xAimKids[o]; for (int i = 0; i < ks.Length; i++) { xkP[i] = WP(ks[i].t, ks[i].vi); xkR[i] = WR(ks[i].t, ks[i].vi); }
            SetWR(o.t, o.vi, Quaternion.FromToRotation(a, d) * q);
            for (int i = 0; i < ks.Length; i++) { SetWP(ks[i].t, ks[i].vi, xkP[i]); SetWR(ks[i].t, ks[i].vi, xkR[i]); }
        }
    }
    readonly Vector3[] xkP = new Vector3[64]; readonly Quaternion[] xkR = new Quaternion[64];
    // A strand whose first bone is a particle of an earlier strand of the same unit (Leah d200 c22_hairP_L: strands
    // [DM_00_00_start, DM_00_01, DM_01_02, ..], [DM_00_01, DM_02_02, ..], [DM_00_01, DM_03_02, ..]) starts in the arcade at a
    // pinned copy of that particle (depth 0, +0x1fc 6: no aim), which f01c0 reads from the bone table, i.e. the particle's place
    // and the frame f0730 wrote for it after its own strand stepped. Traced on Leah d200 (1930001, DELTA_M11.md): the copies
    // equal the strand-1 particle in place and frame at every call. So the strand's rigid chain (+0x50) and target frame hang
    // from that written frame, as for another unit's particle (XParent), not from the particle's own rigid chain: with shape
    // 1.0 (DM_02_02 / DM_03_02) ours hung 2-3 cm (median, 14 cm max) off the arcade's.
    static bool XParent(Joint j) { var u = j.up; return u.sim && u.arc && (u.u != j.u || j.cpUp); }
    Quaternion SeenFrame(Joint j) { var u = j.up; return XParent(j) ? (u.noWrite ? WR(u.t, u.vi) : u.frameW) : ArcFrame(u); }
    Quaternion SeenRigid(Joint j) { var u = j.up; return XParent(j) ? (u.noWrite ? WR(u.t, u.vi) : u.frameW) : ArcRigid(u); }
    List<KeyValuePair<int, List<Joint>>> stepGroups;
    List<Joint> ClothOrder(int ord, List<Joint> l)   // f81f0: a cloth unit's strands by level byte, each root to tip; the rest after, in depth order
    {
        var cu = clothUs.FirstOrDefault(c => c.u != null && c.u.ord == ord && c.order != null); if (cu == null) return l;
        var set = new HashSet<Joint>(l); var r = cu.order.Where(set.Contains).ToList(); var inR = new HashSet<Joint>(r);
        r.AddRange(l.Where(j => !inR.Contains(j))); return r;
    }
    List<KeyValuePair<int, List<Joint>>> StepGroups()
    {
        if (stepGroups == null)
            stepGroups = joints.Where(j => j.arc).GroupBy(j => j.u != null ? j.u.ord : int.MaxValue).OrderBy(g => g.Key)
                .Select(g => new KeyValuePair<int, List<Joint>>(g.Key, ClothOrder(g.Key, g.ToList()))).ToList();   // GroupBy keeps the depth order
        return stepGroups;
    }
    // audit 3 M-6: with the unit order, a GenHit mesh whose slot comes before the first unit is rebuilt by Step's first
    // GenSlots before anything reads it, so CollPass skips it (the same mesh, one build less). The meshes with a later slot
    // keep CollPass's build: the units before their slot read it (this frame's body pose, the last step's particles).
    bool GenFirst(Coll c) { var g = StepGroups(); return g.Count > 0 && c.genAt < g[0].Key; }
    void GenSlots(int lo, int hi)   // the GenHit and ManualHit units in [lo, hi)
    {
        foreach (var c in colls) if (c.kind == 10 && c.genAt >= lo && c.genAt < hi) GenFrame(c, true);
        foreach (var c in mhits) if (c.hitAt >= lo && c.hitAt < hi) HitFrame(c);
    }
    // ManualHit units (0x201 Sphere2 / 0x202 Hoop: fcd50 -> f5c40 with +0x174 = 1). f68f0's collider loop updates only the
    // table entries whose +0x174 is 0, so such a collider is built at its unit's slot alone (fcd20: collider vtable+8 when its
    // +0x44 is set), from the bone table as the units before it in the list wrote it this step; the units before the slot
    // read the last step's build. Night I (Leah d200, trace l1930r, units 11 / 12 / 23 / 24 = ids 37 / 39 / 1 / 3):
    // c22_spad_l_hit's W is the same call's written frame of top_sholder_L_DM_02_end (origin 0.0000 cm, local x constant),
    // ours was the animated bone (axes 11-33 deg off; hairP_L DM_01_02 / DM_03_02 0.5-0.65 cm).
    readonly List<Coll> mhits = new List<Coll>();
    bool hitHold;   // CollPass0 on a running cloth: a ManualHit built at its slot keeps that frame
    Matrix4x4 HitBM(Transform t, Joint j)   // the bone's frame as the bone table holds it at the slot (GenFrame's node frame)
    {
        if (j == null) return WM(t) * Mc;
        if (j.sim) return Matrix4x4.TRS(j.cur, j.frameW, WLossy(t)) * Mc;
        return Matrix4x4.TRS(j.rMoved ? j.rP : WP(t), j.frameW, WLossy(t)) * Mc;
    }
    void HitFrame(Coll c)
    {
        Matrix4x4 B = HitBM(c.bone, c.hj);
        if (c.kind == 1) HoopW(c, B, c.aim != null ? HitBM(c.aim, c.ha) : B);
        else { c.W = B * Matrix4x4.Translate(c.off) * Matrix4x4.Scale(c.radii); c.Wi = c.W.inverse; }
        c.hitStep = stepCount;
    }
    static Quaternion WrittenFrame(Joint j, Quaternion rigid, Quaternion flag0, Vector3 p, System.Func<Joint, Vector3> P)
    {
        var c = j.child; if (c == null || !c.arc || j.noAim || (j.sim && c.u != j.u)) return flag0;   // f0730 aims along its own unit's strand only: a child in another unit (Eli's btm_skirt DM_xx_02 -> skirt2) is not this unit's; that unit re-aims the bone at its turn (XRootAim)
        Vector3 a = rigid * c.offLocal, d = P(c) - p;   // c.offLocal: the child's bind offset in this bone's frame (+0x14c direction)
        return a.sqrMagnitude > 1e-12f && d.sqrMagnitude > 1e-12f ? Quaternion.FromToRotation(a, d) * rigid : rigid;
    }

    // ---- the arcade's own colliders (coll.json from coll_export.py, ARC_COLLISION.md) ----
    // Each joint collides with the colliders its unit links (P[0xc0 + id]), with its bone's overrides (1 on, 255 off). The
    // cloth particles are points (the arcade adds no radius). A point inside a shape goes out along the shape's normal, on
    // the side it was last on outside it (a body part sweeping through a point carries it along instead of pushing it out
    // the far side); a triangle mesh holds a point on the side it was on while it is over the mesh. The shapes are built
    // in the arcade bone frame (Biped: X along the bone) and taken into the .arch bones by p_u = (-x, z, -y) (hd_export.py
    // converts every node that way). Used as decoded: Hoop / HoopST / UpperArm / LegLinkedHoop (tapered elliptic capsule),
    // Sphere2 (ellipsoid), Hip (4 rings), Flat3 (triangles on bone points), GenHit meshes (grid over strand bones), Ground.
    // Not decoded, so not run: LegsLong, the Front2 / Back nodes the game sets at run time (only their bone-fixed nodes and the
    // triangles among them are used). Not used: priorities, the aim's up vector.
    // Since ported (ArcSwingPortB.cs / the carry above): Back2, Shoulders, the carry (db2f0), hand / forearm radii (r0 / r1),
    // the LegLinkedHoop thigh link, the UpperArm lift.
    // Legs / LowerLegs as the arcade builds them (kinds 8, 9, e4600 / e7460) on the particles whose merged collider bytes
    // (unit, strand, bone; eb880) link them and whose part mask (P+0x64, ec9d0) has the leg's bit (the measured skin capsules
    // that stood in for them were removed 2026-11-24).
    // HoopST's own frame (d7f40). A Hoop / HoopST aim turns its record axis (+0x4c, coll.json params.up; d5d40 / d7f40 -> e7c30,
    // shortest turn of that axis onto the target) instead of X; a zero axis gives no turn.
    Dictionary<string, object> collData;
    Dictionary<string, int> unitOrd;   // unit name -> its place in phys.json (GenHit slots, Step)
    class Coll
    {
        public int id = -1, prio; public string name, cls; public int kind;           // id / priority (coll.json); kind: 1 hoop, 2 ellipsoid, 3 hip rings, 4 triangles, 5 ground, 6 legs (capsules)
        public Transform bone, aim; public Vector3 off, aimOff, aimAxis = Vector3.right; public bool full, inside;
        public float a, b, xmin, xmax, tanc, k5; public Matrix4x4 rot, scale;
        public Vector3 radii; public float[][] rings;
        public Transform[] nb; public Vector3[] np; public int[] tris; public Joint[] nj;   // triangles: node bone, offset, (grid: joint)
        public float height; public Transform root;
        public Transform[] lb; public float[][] lp; public uint lflags; public float thighLen, ws = 1f;   // ws: the member world scale (the arcade values are in its unscaled metres)   // kind 8 (Legs hull) / 9 (LowerLegs): bones, per-leg raw blocks, flags
        public Matrix4x4[] LW = new Matrix4x4[2], LWi = new Matrix4x4[2]; public float[] llen = new float[2], lr0 = new float[2], lr1 = new float[2], lxmin = new float[2], lk5 = new float[2], ltan = new float[2];
        public bool crotch; public int cA0 = -1, cA1 = -2, cB0 = -1, cB1 = -2, cBn; public Vector4[] cpl = new Vector4[4]; public Vector3[] cTW = new Vector3[2];   // kind 8 crotch meshes (in gw / gt): tri ranges A / B (inclusive), B's first node; gate planes B0 A0 B1 A1; thighW
        public Matrix4x4 W, Wi; public Vector3[] nw;         // this frame: shape space -> world; node positions (bone-fixed ones)
        public Transform[] gb; public Joint[] gj, gr; public Vector3[] gl, gw; public GTri[] gt; public Vector3 gmn, gmx;   // kind 10 GenHit: node bone, its arcade particle, local offset, world; triangles; AABB
        public int genAt = -1;   // kind 10: the unit (phys.json order) after which its unit slot rebuilds the mesh each step; -1: before the first
        public bool mh; public string hitAfter; public int hitAt = int.MinValue, hitStep = -1; public Joint hj, ha;   // ManualHit unit (kind 1 / 2): coll.json params.after_unit, its slot (phys.json order; MinValue: none), the step it was last built; the joints of its bone / aim bone
        public float[] tp; public Transform[] tb, tn; public Vector3[] tl; public float[] tL;   // kind 11 torso: record floats, body bones, node bones / load locals, arm lengths
        public Vector3[] tw; public ArmS[] tarm; public float[] twts;   // kind 11: per-frame buffers (node worlds, the two arm states, Back side weights)
        public int code, side = -1; public float lift1, lift2; public bool f3s;   // portB: record id (f6e40 order), code; UpperArm side (21 / 22) and lifts; Flat3S
        public Transform[] b2; public bool used;   // portB: Back2's bone table (Spine, Spine1, Head, Hips); linked by some joint
        public bool own;   // from the outfit's own collision file (coll.json source not "base:"): hair use, ArcSwingHair.cs
        public Transform[] leg; public float[] LL; public float K; public Matrix4x4[] LG; public Matrix4x4 L198;   // portB: LegLinkedHoop thighs, L0..L4 (L3 / L4 rad), K, thigh frames, +0x198
    }
    // a GenHit triangle (d9620 record, d9bc0 per frame): corners (node indices, stored as bytes), own index and the neighbour
    // across each edge (signed bytes, -1: none); this frame: plane n / d, frame (origin v1, x along v0 -> v1, y, z = n), the 2D
    // corners a = x of v0, b = x of v2, h = y of v2, AABB, centroid
    class GTri
    {
        public int v0, v1, v2; public sbyte idx; public sbyte[] nb = new sbyte[3]; public bool valid;
        public Vector3 mv, cLast, cStep; public int mvKey = -1;   // spec_b B: centroid motion since the last step (+0x54)
        public Vector3 n, e, y, o, c, mn, mx; public float d, a, b, h;
    }
    readonly List<Coll> colls = new List<Coll>();
    // per unit (coll.json links): part mask P+0x64 of the unit and (strand | bone) per bone, the strand layer's collider bytes
    // per bone (by collider name), the gain node P+0x01 of the unit and per bone
    class LinkX { public uint pm; public Dictionary<string, uint> bpm = new Dictionary<string, uint>(); public Dictionary<string, Dictionary<string, int>> strand = new Dictionary<string, Dictionary<string, int>>(); public int node = -1; public Dictionary<string, int> bnode = new Dictionary<string, int>();
        public Dictionary<string, string[]> merged = new Dictionary<string, string[]>();   // coll.json merged_colliders: eb880 exactly, per bone
        public Dictionary<string, int> mnode = new Dictionary<string, int>(); }   // coll.json merged_node: P+1 after eb880 (bone over strand over unit, < 0 inherits)
    // each bone's collider list and gain node come from coll.json's exact
    // eb880 merge (merged_colliders / merged_node) instead of unit links + bone on/off and bone/unit node; the strand layer
    // (strand_masks, and a 255 byte that is -1 there, not ON) was missing from both
    readonly Dictionary<string, LinkX> linkX = new Dictionary<string, LinkX>();
    // the 15 physics nodes the character builds (f5110); P+0x01 indexes them
    static readonly string[] GainNodes = { "Bip001_Head", "Bip001_kataL_02", "Bip001_armL_05", "Bip001_kataR_02", "Bip001_armR_05", "Bip001_Spine1", "Bip001_Spine", "Bip001_Hips",
        "Bip001_LeftUpLeg", "Bip001_LeftLeg", "Bip001_RightUpLeg", "Bip001_RightLeg", "Bip001_LeftFoot", "Bip001_RightFoot", "Bip001_Spine1" };
    Dictionary<string, Transform> boneByName;
    Transform NodeBone(string n) { Transform t; return boneByName != null && boneByName.TryGetValue(n, out t) ? t : null; }
    // ec9d0: the LowerLegs bits of a part mask: 0x100 / 0x200 as set, plus the leg bit 1 / 2 unless 0x400 / 0x800 excludes it
    static uint LowerBits(uint m) { return (m & 0x300u) | ((m & 0x401u) == 1u ? 0x100u : 0u) | ((m & 0x802u) == 2u ? 0x200u : 0u); }
    // the gain term's per-node motion (ea630): w2 = (yaw change, clamped to +-10 deg, rad)^2, plus half the drop when it moves down
    class GainNode { public float yaw; public Vector3 pos; public float w2; public int frame = -1; }
    readonly Dictionary<Transform, GainNode> gainNodes = new Dictionary<Transform, GainNode>();
    float GainW2(Transform n)
    {
        if (settleW2 >= 0f) return settleW2;   // f6c60: the settle's w2 on all trackers
        GainNode g; if (!gainNodes.TryGetValue(n, out g)) { g = new GainNode(); gainNodes[n] = g; }
        // once per step, on the node at the step's tick (sub-pose; the arcade runs ea630 once per step while the body moves on)
        int key = stepCount;
        if (g.frame == key) return g.w2;
        Vector3 z = (WM(n) * Mc).MultiplyVector(Vector3.forward); float yaw = Mathf.Atan2(z.x, z.z); Vector3 p = WP(n);   // ea780: heading of local Z
        if (g.frame < 0) g.w2 = 0f;
        else
        {
            float dy = Mathf.DeltaAngle(g.yaw * Mathf.Rad2Deg, yaw * Mathf.Rad2Deg) * Mathf.Deg2Rad, c = Mathf.Clamp(dy, -0.17453295f, 0.17453295f);
            g.w2 = c * c; float drop = p.y - g.pos.y; if (drop < 0f) g.w2 -= drop * 0.5f;
        }
        g.yaw = yaw; g.pos = p; g.frame = key; return g.w2;
    }
    int stepCount;
    readonly Dictionary<string, KeyValuePair<HashSet<string>, Dictionary<string, Dictionary<string, string>>>> links = new Dictionary<string, KeyValuePair<HashSet<string>, Dictionary<string, Dictionary<string, string>>>>();
    static readonly Matrix4x4 Mc = new Matrix4x4(new Vector4(-1, 0, 0, 0), new Vector4(0, 0, -1, 0), new Vector4(0, 1, 0, 0), new Vector4(0, 0, 0, 1));   // arcade bone-local -> .arch bone-local: (x, y, z) -> (-x, z, -y)
    static readonly Matrix4x4 McInv = Mc.inverse;   // here, after Mc: static initializers of one type run in file order only within one file (it sat in ArcSwingPortB.cs, audit 2026-11-28 #31)
    static float Fo(object o) { return System.Convert.ToSingle(o, System.Globalization.CultureInfo.InvariantCulture); }
    static Vector3 V3(object o) { var l = (List<object>)o; return new Vector3(Fo(l[0]), Fo(l[1]), Fo(l[2])); }
    // a unit links a collider only when one it names (unit links, a bone's "on", or the exact per-bone merge) is
    // loaded and used (not skipped by CollSkip): a torso strand with none would swing into the body (audit 2026-11-24 3.4)
    bool UnitLinked(string unit)
    {
        KeyValuePair<HashSet<string>, Dictionary<string, Dictionary<string, string>>> l; if (!links.TryGetValue(unit, out l)) return false;
        var names = new HashSet<string>(l.Key); foreach (var d in l.Value.Values) foreach (var kv in d) if (kv.Value == "on") names.Add(kv.Key);
        LinkX x; if (linkX.TryGetValue(unit, out x) && x.merged.Count > 0) { names.Clear(); foreach (var m in x.merged.Values) names.UnionWith(m); }   // LinkJoints uses the merge then
        return names.Any(n => { Coll c; return collByName != null && collByName.TryGetValue(n, out c) && !CollSkip(c); });
    }

    // audit 3 item 8: gated 2026-11-24 (10089 4/8/3/45 same, c6/c7 2/0, c104 6), frames checked
    // the unit links no collider at all in the arcade data (its link record exists, with no unit collider, no bone "on" and
    // every exact merge empty): not one we failed to load
    bool UnitZero(string unit)
    {
        KeyValuePair<HashSet<string>, Dictionary<string, Dictionary<string, string>>> l; if (!links.TryGetValue(unit, out l)) return false;
        if (l.Key.Count > 0 || l.Value.Values.Any(d => d.Values.Any(v => v == "on"))) return false;
        LinkX x; if (linkX.TryGetValue(unit, out x) && x.merged.Values.Any(m => m.Length > 0)) return false;
        return true;
    }

    void LoadColl(Dictionary<string, Transform> byName, Transform root, int member)
    {
        var byN = new Dictionary<string, Coll>(); var skipped = new List<string>(); var idName = new Dictionary<string, string>(); boneByName = byName; int notSlot = 0;
        foreach (var o in (List<object>)collData["colliders"])
        {
            var d = (Dictionary<string, object>)o; string cls = (string)d["class"], shape = (string)d["shape"], name = (string)d["name"];
            if (d.ContainsKey("slot") && d["slot"] is bool && !(bool)d["slot"]) { notSlot++; continue; }   // another record holds this id's slot (f4480 order, coll_export.py)
            if (d.ContainsKey("id")) { string ids = System.Convert.ToString(d["id"], System.Globalization.CultureInfo.InvariantCulture); if (!idName.ContainsKey(ids)) idName[ids] = name; }
            var bones = ((List<object>)d["bones"]).Select(x => x as string).ToList();
            var offs = ((List<object>)d["offsets"]).ToList();
            var pr = d.ContainsKey("params") ? d["params"] as Dictionary<string, object> : null;
            var fl = d.ContainsKey("flags") ? d["flags"] as Dictionary<string, object> : null;
            System.Func<string, Transform> B = n => { Transform t; return n != null && byName.TryGetValue(n, out t) ? t : null; };
            var c = new Coll { name = name, cls = cls, own = d.ContainsKey("source") && !System.Convert.ToString(d["source"]).StartsWith("base:") };
            if (d.ContainsKey("id")) c.id = System.Convert.ToInt32(d["id"], System.Globalization.CultureInfo.InvariantCulture); if (d.ContainsKey("priority")) c.prio = System.Convert.ToInt32(d["priority"], System.Globalization.CultureInfo.InvariantCulture);
            PortBRec(c, d);   // portB: record id / code
            c.mh = fl != null && fl.ContainsKey("manual_hit_unit") && fl["manual_hit_unit"] is bool && (bool)fl["manual_hit_unit"];
            if (c.mh && pr != null && pr.ContainsKey("after_unit")) c.hitAfter = pr["after_unit"] as string ?? "";   // "": no unit before it (its slot comes first)
            if (shape == "legs" && cls == "Legs" || shape == "lower_legs")
            {   // the arcade's own leg shapes (ARC_COLLISION.md Legs / LowerLegs), hit only by particles whose part mask allows
                c.kind = shape == "legs" ? 8 : 9; c.lb = bones.Select(B).ToArray();
                c.lp = new[] { ((List<object>)pr["raw_left"]).Select(Fo).ToArray(), ((List<object>)pr["raw_right"]).Select(Fo).ToArray() };
                c.lflags = (uint)System.Convert.ToUInt64(fl["bits"], System.Globalization.CultureInfo.InvariantCulture);
                if (c.lb.Any(t => t == null)) c.kind = 0;
                if (c.kind == 8 && CrotchOn) CrotchBuild(c);
            }
            else if (cls == "Legs" || cls == "LegsLong" || cls == "LowerLegs") c.kind = 0;   // not decoded (LegsLong)
            else if (shape == "hoop")
            {
                c.kind = 1; c.bone = B(bones[0]); var r = (List<object>)d["radii"];
                c.a = Fo(r[0]); c.b = Fo(r[1]); c.off = V3(offs[0]);
                c.xmax = Fo(pr["x_max"]); c.xmin = Fo(pr["x_min"]); c.tanc = Mathf.Tan(Fo(pr["cone_deg"]) * Mathf.Deg2Rad);
                c.k5 = Mathf.Sin(Fo(pr["cone_deg"]) * Mathf.Deg2Rad) * Mathf.Cos(Fo(pr["cone_deg"]) * Mathf.Deg2Rad);   // d75f0: +0x128
                var rd = V3(pr["rot_deg"]);
                c.rot = Matrix4x4.Rotate(Quaternion.AngleAxis(rd.y, Vector3.up) * Quaternion.AngleAxis(rd.x, Vector3.right) * Quaternion.AngleAxis(rd.z, Vector3.forward));   // Scale, RotZ, RotX, RotY (row vectors)
                c.scale = Matrix4x4.Scale(new Vector3(1f, c.a > 1e-6f ? c.b / c.a : 1f, 1f));
                c.inside = pr["inside"] is bool && (bool)pr["inside"]; c.full = pr["offset_before_aim"] is bool && (bool)pr["offset_before_aim"];
                int ai = cls == "UpperArm" ? 2 : 1;   // UpperArm: bones Arm, ForeArm (+ aim); others: bone (+ aim), LegLinkedHoop then the thighs
                if (offs.Count > ai) { c.aim = B(bones[ai]); c.aimOff = V3(offs[ai]); }
                if (pr.ContainsKey("up")) c.aimAxis = V3(pr["up"]);   // e7c30: a zero axis turns nothing
                if (c.bone == null) c.kind = 0;
                PortBHoop(c, cls, bones, pr, B);   // portB: UpperArm (d8600) / LegLinkedHoop (d8c50) data
            }
            else if (shape == "ellipsoid") { c.kind = 2; c.bone = B(bones[0]); c.off = V3(offs[0]); c.radii = V3(d["radii"]); if (c.bone == null) c.kind = 0; }
            else if (shape == "hip_rings")
            {
                c.kind = 3; c.bone = B(bones[0]); c.aim = B(bones[1]);
                c.rings = ((List<object>)pr["rings_x_cy_cz_rz_ry"]).Select(x => ((List<object>)x).Select(Fo).ToArray()).OrderByDescending(x => x[0]).ToArray();
                if (c.bone == null || c.aim == null) c.kind = 0;
            }
            else if (shape == "tri_mesh" && (cls == "Front2" || cls == "Back") && pr != null && pr.ContainsKey("raw"))
            {   // Front2 (df2e0) / Back (dc980): every node each frame as the class sets it (TorsoFrame), the shared mesh test
                c.kind = BuildTorso(c, cls, pr, bones, offs, B) ? 11 : 0;
                if (c.kind == 0) skipped.Add(name + " (" + cls + ": a body bone missing)");
            }
            else if (shape == "tri_mesh" && cls == "Flat3" && pr != null)
            {   // Flat3 (code 0x400 / 4; dfec0 -> d9620, vtable 72b090: d99b0 / dafb0 / db2f0 / db040, INVENTORY 2): a
                // CharacterHitMesh with every node fixed on its bone (db040) and the shared one-sided hit test (dafb0 / da8b0 /
                // da2f0, decode_A_torso.md 4): kind 12
                var nbI = ((List<object>)pr["node_bone"]).Select(x => System.Convert.ToInt32(x)).ToArray();
                c.gb = nbI.Select(i => i >= 0 && i < bones.Count ? B(bones[i]) : null).ToArray(); c.gl = offs.Select(V3).ToArray();
                var tl = ((List<object>)pr["tris"]).SelectMany(t => ((List<object>)t).Select(x => System.Convert.ToInt32(x))).ToList();
                c.gt = GTris(tl); c.gw = new Vector3[c.gb.Length];
                c.kind = c.gb.Length > 0 && c.gb.Length == c.gl.Length && c.gb.All(t => t != null) && c.gt.Length > 0 && tl.All(i => i < c.gb.Length) ? 12 : 0;
                if (c.kind == 0) skipped.Add(name + " (Flat3: a node bone not in the .arch)");
            }
            else if (shape == "tri_mesh" && cls == "Flat3S" && pr != null)
            {   // portB: Flat3S (0x401 / 0x402, vtable 72b0c8: the Flat3 mesh with slot5 e03f0): one-sided mesh (kind 12), nodes per Flat3SFrame
                c.kind = BuildFlat3S(c, pr, bones, offs, B) ? 12 : 0;
                if (c.kind == 0) skipped.Add(name + " (Flat3S: a node bone or an arm tracker bone not in the .arch)");
            }
            else if (shape == "tri_mesh")
            {
                // Flat3: every node on a bone. Front2 / Back: only the nodes set to a bone at load (node_bone >= 0); the others
                // the class computes at run time (not decoded), and so are the triangles that use them
                var nbI = ((List<object>)pr["node_bone"]).Select(x => System.Convert.ToInt32(x)).ToArray();
                c.nb = nbI.Select(i => i >= 0 && i < bones.Count ? B(bones[i]) : null).ToArray(); c.np = offs.Select(V3).ToArray();
                var tl = new List<int>();
                foreach (var t in (List<object>)pr["tris"]) { var ti = ((List<object>)t).Select(x => System.Convert.ToInt32(x)).ToArray(); if (ti.All(i => c.nb[i] != null)) tl.AddRange(ti); }
                c.tris = tl.ToArray(); c.kind = c.tris.Length > 0 ? 4 : 0; c.nw = new Vector3[c.np.Length];
                if (c.kind == 0) skipped.Add(name + " (no triangle on bone-fixed nodes)");
            }
            else if (shape == "grid_mesh" && pr != null && pr.ContainsKey("cell_offsets") && pr.ContainsKey("diag"))
            {   // the arcade path: GenHit as built (fca40 / db560 / db8a0 / d9620) from the exported per-cell offsets and diagonal bits
                c.kind = BuildGenHit(c, pr, fl, B) ? 10 : 0;
                int ga; c.genAt = pr.ContainsKey("after_unit") && pr["after_unit"] is string && unitOrd != null && unitOrd.TryGetValue((string)pr["after_unit"], out ga) ? ga : -1;
                if (c.kind == 0) skipped.Add(name + " (GenHit: a node bone not in the .arch, the arcade drops the whole mesh)");
            }
            else if (shape == "grid_mesh")
            {
                // GenHit (type 7 unit): a rows x cols grid over its strands' bones, closed: the last strand next to the first. A
                // vertex that is a simulated joint is taken where the step has it now. Params P+0xc.. (13 floats) not decoded.
                // Empty cells (a null name, or past a strand's end) are holes: no triangle uses them.
                var gn = ((List<object>)pr["grid"]).Select(s => ((List<object>)s).Select(x => x as string).ToArray()).ToList();
                var grid = gn.Select(s => s.Select(B).ToArray()).ToList();
                int cols = System.Convert.ToInt32(pr["cols"]); bool closed = fl != null && fl.ContainsKey("closed") && fl["closed"] is bool && (bool)fl["closed"];
                int miss = gn.Sum(s => s.Count(x => x != null && B(x) == null));
                var vt = new List<Transform>(); var tl = new List<int>();
                System.Func<int, int, int> V = (s, k) => { if (k >= grid[s].Length || grid[s][k] == null) return -1; var t = grid[s][k]; int i = vt.IndexOf(t); if (i < 0) { vt.Add(t); i = vt.Count - 1; } return i; };
                for (int s = 0; s < grid.Count; s++)
                {
                    int s2 = s + 1; if (s2 == grid.Count) { if (!closed || grid.Count < 3) break; s2 = 0; }
                    for (int k = 0; k + 1 < cols; k++)
                    {
                        int a0 = V(s, k), a1 = V(s2, k), b1 = V(s2, k + 1), b0 = V(s, k + 1);
                        if (a0 >= 0 && a1 >= 0 && b1 >= 0 && a0 != a1 && a1 != b1 && a0 != b1) tl.AddRange(new[] { a0, a1, b1 });
                        if (a0 >= 0 && b1 >= 0 && b0 >= 0 && a0 != b1 && b1 != b0 && a0 != b0) tl.AddRange(new[] { a0, b1, b0 });
                    }
                }
                c.nb = vt.ToArray(); c.np = new Vector3[vt.Count]; c.tris = tl.ToArray(); c.nw = new Vector3[vt.Count];
                c.kind = miss == 0 && c.tris.Length > 0 ? 4 : 0;
                if (c.kind == 0) skipped.Add(name + (miss > 0 ? " (grid: " + miss + " bones not in the .arch)" : " (grid: no triangle)"));
            }
            else if (shape == "plane") { c.kind = 5; c.root = root; c.height = pr != null && pr.ContainsKey("height") ? Fo(pr["height"]) : 0f; }
            else if ((cls == "Shoulders" || cls == "Back2") && pr != null && pr.ContainsKey("raw"))
            {   // portB: Shoulders (code 13, dfa80) / Back2 (0x300 / 0x301, dd860): class-set nodes, the shared one-sided mesh test
                c.kind = BuildBody(c, cls, pr, B) ? 11 : 0;
                if (c.kind == 0) skipped.Add(name + " (" + cls + ": a body bone missing)");
            }
            else skipped.Add(name + " (" + cls + ": not decoded)");
            if (c.kind == 0 && shape != "tri_mesh" && shape != "grid_mesh" && !skipped.Any(s => s.StartsWith(name + " "))) skipped.Add(name + " (" + cls + ": bone missing)");
            if (c.kind != 0) { colls.Add(c); if (!byN.ContainsKey(name)) byN[name] = c; }
        }
        foreach (var o in (List<object>)collData["links"])
        {
            var d = (Dictionary<string, object>)o;
            var set = new HashSet<string>(((List<object>)d["colliders"]).Select(x => (string)x));
            var bo = new Dictionary<string, Dictionary<string, string>>();
            foreach (var kv in (Dictionary<string, object>)d["bone_overrides"]) bo[kv.Key] = ((Dictionary<string, object>)kv.Value).ToDictionary(x => x.Key, x => x.Value as string ?? "");
            links[(string)d["unit"]] = new KeyValuePair<HashSet<string>, Dictionary<string, Dictionary<string, string>>>(set, bo);
            {   // always: a torso strand's gain node comes from here too (audit F-05)
                var x = new LinkX();
                System.Func<object, long> I = v => System.Convert.ToInt64(v, System.Globalization.CultureInfo.InvariantCulture);
                if (d.ContainsKey("part_mask")) x.pm = (uint)I(d["part_mask"]);
                if (d.ContainsKey("bone_part_masks")) foreach (var kv in (Dictionary<string, object>)d["bone_part_masks"]) x.bpm[kv.Key] = (uint)I(kv.Value);
                if (d.ContainsKey("strand_masks"))
                    foreach (var kv in (Dictionary<string, object>)d["strand_masks"])
                    {
                        var m = new Dictionary<string, int>();
                        foreach (var e in (Dictionary<string, object>)kv.Value) { string n; if (idName.TryGetValue(e.Key, out n)) m[n] = (int)I(e.Value); }
                        x.strand[kv.Key] = m;
                    }
                if (d.ContainsKey("merged_colliders")) foreach (var kv in (Dictionary<string, object>)d["merged_colliders"]) x.merged[kv.Key] = ((List<object>)kv.Value).Select(v => (string)v).ToArray();
                if (d.ContainsKey("node")) x.node = (int)I(d["node"]);
                if (d.ContainsKey("bone_nodes")) foreach (var kv in (Dictionary<string, object>)d["bone_nodes"]) x.bnode[kv.Key] = (int)I(kv.Value);
                if (d.ContainsKey("merged_node")) foreach (var kv in (Dictionary<string, object>)d["merged_node"]) x.mnode[kv.Key] = (int)I(kv.Value);
                linkX[(string)d["unit"]] = x;
            }
        }
        collByName = byN;
        Debug.Log("[ARCCOLL] member " + member + ": " + colls.Count + " colliders (" + string.Join(", ", colls.GroupBy(c => c.cls).Select(g => g.Key + " " + g.Count()).ToArray())
            + "); not used or in part: " + (skipped.Count > 0 ? string.Join("; ", skipped.ToArray()) : "none") + (notSlot > 0 ? "; " + notSlot + " records not in their id's slot" : ""));
    }
    // coll.json "slot" (open_points_fix.md 3): f4480 fills the character's collider table in a fixed order (f5c40 replaces a slot,
    // f5ce0 param 1 only fills empty ones), so one record per id is live.
    Dictionary<string, Coll> collByName;
    // -arcswingcollskip <name,name,...> (test, A/B): those colliders are not used; a class name (Mesh, Hoop, ...) drops the
    // class, * every shape (the leg capsules stay)
    static readonly string[] collSkip = (ArcDance.Arg("-arcswingcollskip") ?? "").Split(',').Where(x => x.Length > 0).ToArray();
    // GenHit grids (class Mesh) only with -arcswingcollgrid 1: their raw params are undecoded and they worsen the gate (Eli 4 -> 49, Honoka 7 -> 21)
    static readonly bool GridOn = ArcDance.Arg("-arcswingcollgrid") == "1";
    static bool CollSkip(Coll c) { return ((c.cls == "Mesh" && c.kind != 10 && !GridOn) || collSkip.Contains(c.name) || collSkip.Contains(c.cls) || collSkip.Contains("*")); }   // kind 10: the ported GenHit (arcade path)

    // ---- spec_d 2.5: root collision (f01c0 -> efe30) ----
    // f01c0 places a strand root on its bone (+0x50), then, when its collider mask (+0x198) is not empty, efe30: efd10 on that
    // point (no ef710 here: strand roots have no particle parent); on a contact the moved point is taken into the rigid frame
    // (+0x90) and only the local axes whose keep bit is set (+0x204 0x8 x, 0x80 y, 0x800 z; ec6c0 from P+0x85 / 0x86 / 0x87)
    // stay, all three set: unchanged. Then +0xd0 origin = the point (rows stay +0x50): the children's parent position (ef710,
    // P+0x18, aim) and the origin of their edcc0 frame. Traced (rootcol.py): Nico 21,793 / 21,799 contact steps off the rigid
    // origin, local z 0 to 1.7e-7 m; with it the cape / skirt 1-step error is exact (spec_d 2.3). A root's mesh contacts
    // (coverage item 20): ec9d0 leaves a pinned particle's GenHit query at +0x254 = +0x258 = 0, +0x25c = FLT_MAX (bit 2 skips
    // the lengths), the Joint defaults; dafb0 / da8b0 / da670 take it with no parent (da670: a null parent or +0x25c = FLT_MAX
    // accepts without the reach test), so roots hit GenHit / Front2 / Back / Flat3 and the Legs crotch meshes too.
    static Vector3 RootPos(Joint r, int vi) { return r.rMoved ? r.rP : WP(r.t, vi); }
    // The drawn root bone at the moved point too: f01c0 puts the collided point in the particle's frame (+0xd0 row 3 =
    // +0x110) and f0730 writes that whole frame, position included, to the bone table unless (+0x1fc & 0x16) == 6
    // (notes/arcade_decomp/fn/f01c0.c, f0730.c). Before, the drawn bone kept its rigid point and only the children saw the
    // move: Yoshiko d106 at the 108 s kneel, top_waist / btm_skirt DM_11 / DM_12 roots drawn 2.4-3.4 cm off the arcade's
    // (arctrace, same dance frame; the legs and every stepped particle within 0.6 / 2 cm), the red skirt's top over the white
    // layer at the raised thigh (notes/overnight/d106leg). The move is kept in the bone's frame (rL) so a drawn frame between
    // steps carries it with the body. -arcswingrootdraw 0: the bone keeps its point (before).
    static readonly bool RootDrawOn = AF("-arcswingrootdraw");
    // Except a root with P+0x88 (+0x1fc 0x80, ec9d0) that aims at its child: f0730 calls ede90(root, child, 1) (when +0x1fc & 4
    // is clear), and ede90 then puts +0x110 back on the root's bone-table point (+0x188 entry, row 3) before it builds the aimed
    // frame, so the bone is written at its rigid point; the collided point fed only the step. Traced on Sarah d260 (1940001,
    // notes/arcade_test/measure/clip/DELTA_M11.md): her sleeve roots (keep 0x008, +0x1fc 0x9b) replay 1-4.5 cm into
    // arm_sleeve_l0 / r0 and the trace's post +0x110 stays on BONE at every call, while the btm_skirt roots (+0x1fc 0x1b) move.
    // 528 masked roots in 659 outfits carry it (sleeves, arm frills).
    static bool RootMovedDraw(Joint j) { return RootDrawOn && j.rMoved && j.rcoll != null && j.claims == null && !(j.rst && !j.noAim); }
    // The same ede90 call (param_3 != 0, +0x1fc 0x80) then scales the written frame's local x axis (arcade row 0, the bone's
    // local x line: ToArc) by max(0, (L - d) / L): L the child's rest link length (child +0x18c), d the distance from the
    // reset point to the collided point it replaced. Sarah d260's sleeve roots and DM_04_01 shadow roots write x norms down
    // to 0.11 and 0 in the trace while her skirt roots keep 1; without it the sleeve skin at those roots sat 2-7 cm off the
    // arcade's (unit_skin.py, DELTA_M11.md). A scaled bone would carry the scale to the strand below, so the skin binds to a
    // stand-in child of the bone ("<bone>#sq", identity local pose, same bindpose) whose local x scale is the factor.
    List<Joint> sqJ;
    static float Squash(Joint child, float d) { float L = child.offLocal.magnitude; return L > 1e-6f ? Mathf.Max(0f, (L - d) / L) : 1f; }
    void InitSquash(SkinnedMeshRenderer[] smrs)
    {
        if (!RootDrawOn) return;
        var l = joints.Where(j => !j.noWrite && (j.sim ? j.xr != null && j.xr.Any(s => s.rst)
            : j.claims != null ? j.claims.Any(c => c.rst && !c.noAim && !c.noWrite && c.shadow != null)
            : j.rst && j.rcoll != null && !j.noAim && j.child != null && j.child.arc)).ToList();
        if (l.Count == 0) return;
        var map = new Dictionary<Transform, Transform>();
        foreach (var j in l)
        {
            var g = new GameObject(j.t.name + "#sq").transform; g.SetParent(j.t, false);
            g.localPosition = Vector3.zero; g.localRotation = Quaternion.identity; g.localScale = Vector3.one; j.sq = g; map[j.t] = g;
        }
        int nb = 0;
        foreach (var r in smrs)
        {
            var b = r.bones; bool ch = false;
            for (int i = 0; i < b.Length; i++) { Transform g; if (b[i] != null && map.TryGetValue(b[i], out g)) { b[i] = g; ch = true; nb++; } }
            if (ch) r.bones = b;
        }
        sqJ = l;
        Debug.Log("[ARCSWING] member " + slotN + ": " + l.Count + " reset roots squash their skin (ede90 +0x1fc 0x80), " + nb + " skin bindings: " + string.Join(" ", l.Select(j => j.t.name).ToArray()));
    }
    // the roots the write-back may move and their bind local positions: every PosePass puts them back (also after a BodyAt
    // inside the frame: the body snapshot holds the drawn, moved point, so a flag "moved since the last reset" would miss it)
    List<KeyValuePair<Joint, Vector3>> rootBindLP;
    void RootDrawReset()
    {
        if (!RootDrawOn) return;
        if (rootBindLP == null) rootBindLP = joints.Where(j => !j.arc && (j.rcoll != null || j.claims != null)).Select(j => new KeyValuePair<Joint, Vector3>(j, j.t.localPosition)).ToList();
        foreach (var kv in rootBindLP) SetLP(kv.Key.t, kv.Key.vi, kv.Value);
    }
    Dictionary<int, List<Joint>> rootCollByOrd;
    // -arcswingrootlog <song s> (test aid): per root and collider the hit count and largest push (cm), logged once at that time
    static readonly float rootLogAt = float.TryParse(ArcDance.Arg("-arcswingrootlog") ?? "", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out rootLogTmp) ? rootLogTmp : -1f; static float rootLogTmp;
    Dictionary<string, float[]> rootLog = rootLogAt >= 0f ? new Dictionary<string, float[]>() : null; float rootMax; int rootSteps, rootTotal; bool rootLogged;
    void RootLogOut(int member) { if (rootLog == null || rootLogged) return; rootLogged = true; var sb = new System.Text.StringBuilder(); foreach (var kv in rootLog.OrderByDescending(k => k.Value[0])) sb.Append(string.Format(System.Globalization.CultureInfo.InvariantCulture, "\n  {0}: {1} steps, max {2:F2} cm{3}", kv.Key, kv.Value[0], kv.Value[1] * 100f, kv.Value.Length > 2 ? string.Format(System.Globalization.CultureInfo.InvariantCulture, ", mean {0:F2} cm", kv.Value[2] * 100f / Mathf.Max(1f, kv.Value[0])) : "")); Debug.Log("[ARCROOT] member " + member + ": " + rootSteps + " moved root-steps of " + rootTotal + ", max move after the keep bits " + (rootMax * 100f).ToString("F2") + " cm" + sb); foreach (var kv in rootQ.OrderBy(k => k.Key)) { System.Func<int, string> Q = k => { var v = kv.Value.Select(x => x[k]).OrderBy(x => x).ToList(); return string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:F4} [{1:F4} {2:F4}]", v[v.Count / 2], v[v.Count / 20], v[v.Count * 19 / 20]); }; Debug.Log("[ARCROOTQ] member " + member + " " + kv.Key + ": x " + Q(0) + " m " + Q(1) + " ang " + Q(2)); } }
    readonly Dictionary<string, List<Vector3>> rootQ = new Dictionary<string, List<Vector3>>();
    void RootStep(int ord)
    {
        if (rootCollByOrd == null)
        {
            rootCollByOrd = new Dictionary<int, List<Joint>>();
            foreach (var j in joints.Concat(joints.Where(x => x.xr != null).SelectMany(x => x.xr)).Concat(claimShadows).ToList()) if (j.rcoll != null && j.rcoll.Length > 0 && j.ru != null)
            { List<Joint> l; if (!rootCollByOrd.TryGetValue(j.ru.ord, out l)) rootCollByOrd[j.ru.ord] = l = new List<Joint>(); l.Add(j); }
        }
        if (rootLog != null && !rootLogged && director != null && director.time >= rootLogAt) RootLogOut(slotN);
        List<Joint> rs; if (!rootCollByOrd.TryGetValue(ord, out rs)) return;
        for (int k = 0; k < rs.Count; k++)
        {
            var r = rs[k]; r.rMoved = false; r.rD = 0f; if (rootLog != null) rootTotal++;
            // a foreign root (shadow): f01c0 copies the bone table, i.e. where the owner particle is and the frame it wrote
            bool tb = r.cr != null && tabOn;   // a claim's shadow: the table as the units before this one left it
            Vector3 o = tb ? r.cr.tabP : r.xo != null ? r.xo.cur : WP(r.t, r.vi), p = o;
            r.cColl = null; r.cPrio = -128; r.cTri = -1; r.cHit = 0ul;   // efe30 -> efd10, one f6e40 pass (no parent: no ef710)
            if (rootLog != null) foreach (var c in r.rcoll) if (c.kind == 1 && c.leg == null) { Vector3 lq = c.Wi.MultiplyPoint3x4(o); string qk = r.t.name + " in " + c.name; List<Vector3> ql; if (!rootQ.TryGetValue(qk, out ql)) rootQ[qk] = ql = new List<Vector3>(); ql.Add(new Vector3(lq.x, Mathf.Sqrt(lq.y * lq.y + lq.z * lq.z), Mathf.Atan2(lq.y, lq.z) * Mathf.Rad2Deg)); }   // rootpush.md: the root's bone origin in the hoop's frame (x, |yz|, angle), as stframe.py on the trace
            CollPass(r, r.rcoll, r.rside, null, ref p); r.cEx &= r.cHit;
            if (r.cColl == null) continue;   // efe30: +0x1c4 >= 0
            if ((r.rlf & 0x888) != 0x888)
            {
                Quaternion q = tb ? r.cr.tab : r.xo != null ? (r.xo.noWrite ? WR(r.t, r.vi) : r.xo.frameW) : WR(r.t, r.vi); Vector3 l = ToArc(Quaternion.Inverse(q) * (p - o));
                if ((r.rlf & 0x8) == 0) l.x = 0f; if ((r.rlf & 0x80) == 0) l.y = 0f; if ((r.rlf & 0x800) == 0) l.z = 0f;
                p = o + q * FromArc(l);
            }
            r.rP = p; r.rMoved = true; r.rD = (p - o).magnitude; r.rL = Quaternion.Inverse(WR(r.t, r.vi)) * (p - WP(r.t, r.vi));
            if (rootLog != null) { float dm = (p - o).magnitude; if (dm > rootMax) rootMax = dm; rootSteps++; string rk = "= " + r.t.name + (r.xo != null ? " (shadow in " + r.ru.name + ")" : ""); float[] rv; if (!rootLog.TryGetValue(rk, out rv)) rootLog[rk] = rv = new float[3]; rv[0]++; rv[1] = Mathf.Max(rv[1], dm); rv[2] += dm; }   // per root after the keep bits: contacts, max, sum (rootstat.py: the trace's figures)
        }
    }
    void LinkRoots()   // after LinkJoints: the masked strand roots' colliders (coll.json merged_colliders of the root bone, its unit)
    {
        int n = 0;
        foreach (var j in joints)
        {
            if (j.sim || j.child == null || !j.child.arc || j.child.u == null) continue;
            if (j.claims != null) { foreach (var cl in j.claims) { var s = ClaimShadow(j, cl.child.u); if (s != null) { cl.shadow = s; n++; } } continue; }
            LinkX x; string[] mg; float[] P;
            if (!linkX.TryGetValue(j.child.u.name, out x) || !x.merged.TryGetValue(j.t.name, out mg) || mg.Length == 0) continue;
            if (j.child.u.bones == null || !j.child.u.bones.TryGetValue(j.t.name, out P) || P.Length < 29) continue;
            if (!MaskOk(P, true)) continue;   // ec9d0: a pinned root gets its mask (ec6c0) only with P+0x84
            uint bp; x.bpm.TryGetValue(j.t.name, out bp); j.pmask = x.pm | bp;
            var cs = mg.Select(nm => { Coll c; return collByName.TryGetValue(nm, out c) ? c : null; }).Where(c => c != null && !CollSkip(c) && c.kind != 6).ToList();
            cs.RemoveAll(c => c.kind == 8 && (j.pmask & LegBits(c)) == 0 || c.kind == 9 && LowerBits(j.pmask) == 0);
            if (cs.Count == 0) continue;
            j.rcoll = cs.OrderBy(c => c.id).ToArray(); j.rside = new Vector3[j.rcoll.Length];
            j.rlf = (P[26] != 0f ? 0x8 : 0) | (P[27] != 0f ? 0x80 : 0) | (P[28] != 0f ? 0x800 : 0); j.ru = j.child.u; n++;
            j.rst = P.Length > 29 && P[29] != 0f;
            j.gOff = P.Length > 40 ? P[40] * 0.01f : 0f;   // ec9d0:35 (the root's own +0x1dc, its unit's merged P)
        }
        // step.md item 3: a strand root that is another unit's particle (mant's DM_08_03 <- capeL, skirt2's DM_xx_02 <- skirt:
        // 1783 masked roots in 149 outfits, step_tools/rootpar.py) is in its own unit a pinned root (f01c0) with that unit's
        // mask: it collides at that unit's turn from the bone table (the owner's position and written frame), and the moved
        // point is that unit's children's parent position / frame origin. The owner particle itself is not moved (its +0x110
        // is its own); a shadow joint keeps the root's contact record apart from the owner's.
        int nx = 0;
            foreach (var o in joints.ToList())
            {
                if (!o.sim || !o.arc) continue;
                foreach (var c0 in joints.Where(c => c.sim && c.arc && c.up == o && c.u != null && c.u != o.u).GroupBy(c => c.u).Select(g => g.First()).ToList())
            {
                LinkX x; string[] mg; float[] P;
                if (!linkX.TryGetValue(c0.u.name, out x) || !x.merged.TryGetValue(o.t.name, out mg) || mg.Length == 0) continue;
                if (c0.u.bones == null || !c0.u.bones.TryGetValue(o.t.name, out P) || P.Length < 29) continue;
                if (!MaskOk(P, true)) continue;   // ec9d0: pinned in c0's unit (f01c0), mask only with P+0x84
                var s = new Joint { t = o.t, vi = o.vi, xo = o, ru = c0.u, sim = false, up = null };
                uint bp; x.bpm.TryGetValue(o.t.name, out bp); s.pmask = x.pm | bp;
                var cs = mg.Select(nm => { Coll c; return collByName.TryGetValue(nm, out c) ? c : null; }).Where(c => c != null && !CollSkip(c) && c.kind != 6).ToList();
                cs.RemoveAll(c => c.kind == 8 && (s.pmask & LegBits(c)) == 0 || c.kind == 9 && LowerBits(s.pmask) == 0);
                if (cs.Count == 0) continue;
                s.rcoll = cs.OrderBy(c => c.id).ToArray(); s.rside = new Vector3[s.rcoll.Length];
                s.rlf = (P[26] != 0f ? 0x8 : 0) | (P[27] != 0f ? 0x80 : 0) | (P[28] != 0f ? 0x800 : 0); s.gOff = P.Length > 40 ? P[40] * 0.01f : 0f;
                s.rst = P.Length > 29 && P[29] != 0f;
                (o.xr ?? (o.xr = new List<Joint>())).Add(s); nx++;
            }
            }
        if (n + nx > 0) Debug.Log("[ARCCOLL] " + n + " strand roots collide (f01c0 -> efe30), " + nx + " of them another unit's particle (shadow)");
    }
    readonly List<Joint> claimShadows = new List<Joint>();
    // a claimed root collides in each claiming unit with that unit's merged colliders for the bone, when its P
    // for the bone gives it a mask (MaskOk: P+0x84), from the table's position and frame at that unit's turn (RootStep)
    Joint ClaimShadow(Joint r, Unit u)
    {
        LinkX x; string[] mg; float[] P;
        if (!linkX.TryGetValue(u.name, out x) || !x.merged.TryGetValue(r.t.name, out mg) || mg.Length == 0) return null;
        if (u.bones == null || !u.bones.TryGetValue(r.t.name, out P) || P.Length < 29 || !MaskOk(P, true)) return null;
        var s = new Joint { t = r.t, vi = r.vi, cr = r, ru = u, sim = false, up = null };
        uint bp; x.bpm.TryGetValue(r.t.name, out bp); s.pmask = x.pm | bp;
        var cs = mg.Select(nm => { Coll c; return collByName.TryGetValue(nm, out c) ? c : null; }).Where(c => c != null && !CollSkip(c) && c.kind != 6).ToList();
        cs.RemoveAll(c => c.kind == 8 && (s.pmask & LegBits(c)) == 0 || c.kind == 9 && LowerBits(s.pmask) == 0);
        if (cs.Count == 0) return null;
        s.rcoll = cs.OrderBy(c => c.id).ToArray(); s.rside = new Vector3[s.rcoll.Length];
        s.rlf = (P[26] != 0f ? 0x8 : 0) | (P[27] != 0f ? 0x80 : 0) | (P[28] != 0f ? 0x800 : 0); s.gOff = P.Length > 40 ? P[40] * 0.01f : 0f;
        claimShadows.Add(s); return s;
    }
    // ec9d0 (lines 95-133, 496-506): the collider mask +0x198 (and the +0x204 keep bits) come from ec6c0, which ec9d0 calls
    // for a pinned particle (+0x1fc bit 2: P+0x81 or no parent) only when P+0x84 is set, for a free one with shape +0x1ec
    // (P+0x0c) >= 1 only when P+0x84 is set, and for a free one with shape < 1 always. Checked on every traced particle
    // (step_tools/rootstat.py notes, step.md item 3): raw_honoka 242 / raw_nico 284 parts, no exception. The exporter's
    // merged masks ignore it (Honoka btm_skirtA DM_05..09 roots: coll.json {hip, legs}, traced mask 0).
    int nMask84;
    static bool MaskOk(float[] P, bool pinned) { return P == null || P.Length <= 25 || P[25] != 0f || (!pinned && P[2] < 1f); }
    // the parent position a joint sees: a foreign root moved by its root collision in this joint's unit (shadow), else as before
    static Vector3 XrPos(Joint u, Unit by)
    {
        if (u.xr != null) foreach (var s in u.xr) if (s.ru == by) return s.rMoved ? s.rP : u.cur;
        return u.cur;
    }
    static Vector3 UpPos(Joint j) { var u = j.up; return u.sim ? XrPos(u, j.u) : j.claim != null ? ClaimPos(j.claim, u) : RootPos(u, j.vu); }
    // a claimed root seen by its unit's particles: moved by that unit's own root collision, else the table's point (tabP via
    // rP: Step keeps rP = tabP for a claimed root)
    static Vector3 ClaimPos(RootClaim c, Joint r) { return c.shadow != null && c.shadow.rMoved ? c.shadow.rP : RootPos(r, r.vi); }
    // after Build: each simulated joint's collider list (its unit's links, then its bone's on / off)
    // f6e40 runs a particle's colliders in bit (= id) order, one pass (spec_d 1.4); the contact record keeps the first hit (spec_b B).
    int collReordered;
    void LinkJoints(Dictionary<Transform, Joint> byT, int member)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var j in joints)
        {
            if (!j.sim) continue;
            KeyValuePair<HashSet<string>, Dictionary<string, Dictionary<string, string>>> l;
            var set = new HashSet<string>();
            if (links.TryGetValue(j.u.name, out l))
            {
                set.UnionWith(l.Key);
                Dictionary<string, string> ov;
                if (l.Value.TryGetValue(j.t.name, out ov)) foreach (var kv in ov) { if (kv.Value == "on") set.Add(kv.Key); else if (kv.Value == "off") set.Remove(kv.Key); }
                LinkX x;
                if (linkX.TryGetValue(j.u.name, out x))
                {   // eb880 twice (f7d70: strand over unit, then bone over that): a byte is 0 if either side is negative, else the OR
                    Dictionary<string, int> sm; x.strand.TryGetValue(j.t.name, out sm); if (ov == null) ov = new Dictionary<string, string>();
                    var names = new HashSet<string>(l.Key); if (sm != null) names.UnionWith(sm.Keys); names.UnionWith(ov.Keys);
                    set.Clear();
                    string[] mg;
                    if (x.merged.TryGetValue(j.t.name, out mg)) set.UnionWith(mg);   // the exporter's exact merge (signed bytes on all three layers)
                    else foreach (var n in names)
                    {
                        string b; ov.TryGetValue(n, out b); int s = 0; if (sm != null) sm.TryGetValue(n, out s);
                        if (b != "off" && (b == "on" || (s < 128 && (s > 0 || l.Key.Contains(n))))) set.Add(n);
                    }
                    uint bp; x.bpm.TryGetValue(j.t.name, out bp); j.pmask = x.pm | bp;
                }
            }
            { float[] Pm; if (j.u.bones != null && j.u.bones.TryGetValue(j.t.name, out Pm) && !MaskOk(Pm, Pm.Length > 22 && Pm[22] != 0f)) { set.Clear(); nMask84++; } }   // ec9d0: no ec6c0, mask 0
            var cs = set.Select(n => { Coll c; return collByName.TryGetValue(n, out c) ? c : null; }).Where(c => c != null && !CollSkip(c)).ToList();
            cs.RemoveAll(c => c.kind == 8 && (j.pmask & LegBits(c)) == 0 || c.kind == 9 && LowerBits(j.pmask) == 0);   // e4600 / e7460: no leg bit, no test
            if (cs.Any(c => c.kind >= 10 && c.kind <= 12)) GenQuery(j);
            j.coll = cs.Where(c => c.kind != 6).ToArray(); { var o = j.coll.OrderBy(c => c.id).ToArray(); if (!o.SequenceEqual(j.coll)) collReordered++; j.coll = o; } j.cside = new Vector3[j.coll.Length]; j.callow = new float[j.coll.Length];
        }
        foreach (var c in colls) if (c.cls == "Mesh" && c.kind == 4) c.nj = c.nb.Select(t => { Joint x; return byT.TryGetValue(t, out x) && x.sim ? x : null; }).ToArray();
        foreach (var c in colls) if (c.kind == 10) c.gj = c.gb.Select(t => { Joint x; return byT.TryGetValue(t, out x) && x.sim && x.arc ? x : null; }).ToArray();
        foreach (var c in colls) if (c.kind == 10) c.gr = c.gb.Select(t => { Joint x; return byT.TryGetValue(t, out x) && !x.sim && x.child != null && x.child.arc ? x : null; }).ToArray();   // M-1: the pinned roots
        mhits.Clear();
        foreach (var c in colls) if (c.mh && (c.kind == 1 && c.side < 0 && c.leg == null || c.kind == 2))
        {   // the bone / aim bone as GenFrame takes a node: a stepped joint, or a pinned root StepRoots turns
            System.Func<Transform, Joint> J = t => { Joint x; return t != null && byT.TryGetValue(t, out x) && (x.sim && x.arc || !x.sim && x.child != null && x.child.arc) ? x : null; };
            c.hj = J(c.bone); c.ha = J(c.aim);
            if (c.hj == null && c.ha == null) continue;   // only body bones: the slot builds what CollFrame builds
            int ga;
            if (c.hitAfter == "") c.hitAt = -1;
            else if (c.hitAfter != null && unitOrd != null && unitOrd.TryGetValue(c.hitAfter, out ga)) c.hitAt = ga;
            else   // a coll.json from before params.after_unit: after the last unit that steps its bones (mhslot.py: the same frames for every tester in the 118 manual hits installed)
            {
                System.Func<Joint, int> O = x => x == null ? int.MinValue : x.sim && x.u != null ? x.u.ord : x.ru != null ? x.ru.ord : int.MinValue;
                c.hitAt = Mathf.Max(O(c.hj), O(c.ha)); if (c.hitAt == int.MinValue) continue;
            }
            mhits.Add(c);
        }
        foreach (var g in joints.Where(j => j.sim && j.coll != null).GroupBy(j => j.u))   // -arcswingrecollide: units that link a Legs hull
        { bool leg = g.Any(j => j.coll.Any(c => c.kind == 8)); foreach (var j in g) j.legU = leg; }
        foreach (var g in joints.Where(j => j.sim).GroupBy(j => j.u.name))
            sb.Append(" " + g.Key + "[" + string.Join(",", g.SelectMany(j => j.coll.Select(c => c.name)).Distinct().ToArray()) + "]");
        Debug.Log("[ARCCOLL] member " + member + " links:" + sb + (nMask84 > 0 ? " (" + nMask84 + " particles without a mask: ec9d0 P+0x84 rule)" : ""));
    }

    // this frame's shape frames (the body bones do not move while the member steps)
    void CollFrame()
    {
        foreach (var c in colls)
        {
            if (hitHold && c.hitStep >= 0 && c.hitAt != int.MinValue) continue;   // a ManualHit: its slot's build of the last step stands
            if (c.kind == 1 && c.side >= 0 && UpperArmFrame(c)) continue;   // portB: UpperArm on the arm tracker (d8600)
            if (c.kind == 1)
            {
                Matrix4x4 B = WM(c.bone) * Mc;
                HoopW(c, B, c.aim != null ? WM(c.aim) * Mc : B);
                if (c.leg != null) LegLinkFrame(c);   // portB: d8c50, the thigh frames after the plain hoop frame
            }
            else if (c.kind == 2) { c.W = WM(c.bone) * Mc * Matrix4x4.Translate(c.off) * Matrix4x4.Scale(c.radii); c.Wi = c.W.inverse; }
            else if (c.kind == 3)
            {
                Matrix4x4 B = WM(c.bone) * Mc;
                Vector3 t = B.inverse.MultiplyPoint3x4(WP(c.aim));   // X turned to point at the Spine
                c.W = B * Matrix4x4.Rotate(Quaternion.FromToRotation(Vector3.right, t)); c.Wi = c.W.inverse;
            }
            else if (c.kind == 4 && c.nj == null) { for (int i = 0; i < c.nb.Length; i++) if (c.nb[i] != null) c.nw[i] = (WM(c.nb[i]) * Mc).MultiplyPoint3x4(c.np[i]); }
            else if (c.kind == 8) LegsFrame(c);
            else if (c.kind == 9) LowerLegsFrame(c);
        }
    }

    // a Hoop / HoopST frame from its bone's and its aim bone's arcade frames (CollFrame: the bone table's pose; HitFrame: a
    // ManualHit's slot)
    void HoopW(Coll c, Matrix4x4 B, Matrix4x4 Am)
    {
        Matrix4x4 A = Matrix4x4.identity;
        Vector3 o = c.full ? c.off : Vector3.zero;
        if (c.aim != null)
        {
            Vector3 t = B.inverse.MultiplyPoint3x4(Am.MultiplyPoint3x4(c.aimOff)) - o;
            if (t.sqrMagnitude > 1e-10f && c.aimAxis.sqrMagnitude > 1e-10f) A = Matrix4x4.Rotate(Quaternion.FromToRotation(c.aimAxis, t));
        }
        c.W = c.full ? B * Matrix4x4.Translate(c.off) * A * c.rot * c.scale : B * A * Matrix4x4.Translate(c.off) * c.rot * c.scale;
        if (c.cls == "HoopST")
        {   // d7f40: offset in the bone frame, then the aim; when X then points up, local Z is turned onto its own
            // horizontal direction (DAT_852ee0 = (0, 0, 1), y of the world direction zeroed); the hit is the Hoop's (d7820 -> d7730)
            if (c.aim != null)
            {   // d7f40's target: the aim bone's origin minus the offset taken in the hoop's own bone (not the aim bone)
                Vector3 t = B.inverse.MultiplyVector((Vector3)Am.GetColumn(3) - B.MultiplyPoint3x4(c.aimOff));
                A = t.sqrMagnitude > 1e-10f && c.aimAxis.sqrMagnitude > 1e-10f ? Matrix4x4.Rotate(Quaternion.FromToRotation(c.aimAxis, t)) : Matrix4x4.identity;
            }
            Matrix4x4 F = B * Matrix4x4.Translate(c.off) * A;
            if (F.GetColumn(0).y > 0f)
            {
                Vector3 z = F.GetColumn(2); z.y = 0f; Vector3 zl = F.inverse.MultiplyVector(z);
                if (zl.sqrMagnitude > 1e-10f) F = F * Matrix4x4.Rotate(Quaternion.FromToRotation(Vector3.forward, zl.normalized));
            }
            c.W = F * c.rot * c.scale;
        }
        c.Wi = c.W.inverse;
    }
    static Matrix4x4 Arc(Transform t) { return WM(t) * Mc; }   // arcade bone frame -> world
    // d5be0: X = p3 -> p4, Z = (p3 - p2) x X, Y = X x Z (as columns), in arcade axes; in Unity world (Mc has det -1, a cross
    // product changes sign) Z = X x (p3 - p2), Y = Z x X (audit 2026-11-22 P3-3)
    static void Frame3(Vector3 p2, Vector3 p3, Vector3 p4, out Vector3 X, out Vector3 Y, out Vector3 Z)
    { X = (p4 - p3).normalized; Z = Vector3.Cross(X, p3 - p2).normalized; Y = Vector3.Cross(Z, X); }
    static Matrix4x4 Cols(Vector3 X, Vector3 Y, Vector3 Z, Vector3 o) { var m = Matrix4x4.identity; m.SetColumn(0, X); m.SetColumn(1, Y); m.SetColumn(2, Z); m.SetColumn(3, new Vector4(o.x, o.y, o.z, 1f)); return m; }
    // ea2a0 (char +0xab0, per leg): 1 - |cos| of the leg (hip -> foot) to the up axis; 1 once the hip is 0.25 above the knee or
    // foot, blended over 0.18..0.25. The bones of its three indices were not traced: UpLeg, Leg, Foot and world up are [guess].
    float KneeV(int leg, float ws)
    {
        Transform a = NodeBone(leg == 0 ? "Bip001_LeftUpLeg" : "Bip001_RightUpLeg"), b = NodeBone(leg == 0 ? "Bip001_LeftLeg" : "Bip001_RightLeg"), f = NodeBone(leg == 0 ? "Bip001_LeftFoot" : "Bip001_RightFoot");
        if (a == null || b == null || f == null) return 1f;
        Vector3 ap = WP(a), bp = WP(b), fp = WP(f); float v = 1f - Mathf.Abs(Vector3.Dot((fp - ap).normalized, Vector3.up)), h = Mathf.Max(ap.y - bp.y, ap.y - fp.y) / ws;   // heights in arcade metres
        if (h > 0.25f) return 1f; if (h > 0.18f) { float t = (h - 0.18f) * 14.285716f; return (1f - t) * v + t; } return v;
    }
    // CharacterHitLegs per frame (e3bc0): per leg a frame from the thigh to the knee, the hull radius r_thigh .. r_knee along it
    readonly Vector3[][] lgB = { new Vector3[2], new Vector3[2], new Vector3[2], new Vector3[2], new Vector3[2], new Vector3[2] };
    // -arcswinglegsws 0: the Legs / LowerLegs record values unscaled (ws 1, before 12-02; A/B only)
    static readonly bool LegsWsOn = AF("-arcswinglegsws");
    void LegsFrame(Coll c)
    {
        Matrix4x4 H = Arc(c.lb[0]), Hi = H.inverse; Vector3[] tW = lgB[0], kW = lgB[1];   // reused buffers (audit 3 M-3)
        c.ws = LegsWsOn ? ((Vector3)H.GetColumn(0)).magnitude : 1f;   // the member world scale: the record's offsets, radii and heights are arcade metres (+0x2f8 is measured, so already scaled)
        Vector3[] offT = lgB[2], offK = lgB[3];
        for (int i = 0; i < 2; i++)
        {
            float[] v = c.lp[i]; float zs = i == 0 ? 1f : -1f;
            Matrix4x4 U = Arc(c.lb[1 + i]), K = Arc(c.lb[3 + i]);
            Vector3 dh = Hi.MultiplyVector(-(Vector3)U.GetColumn(0));
            Matrix4x4 FA = U * Matrix4x4.Rotate(Quaternion.AngleAxis(Mathf.Atan2(dh.y, dh.x) * v[18] * Mathf.Rad2Deg, Vector3.forward));   // d5e00
            if (v[19] != 0f) FA = FA * Matrix4x4.Rotate(Quaternion.AngleAxis(Mathf.Atan2(-dh.z, 1f) * v[19] * Mathf.Rad2Deg, Vector3.up));
            Matrix4x4 FB = U; FB.SetColumn(3, K.GetColumn(3));
            tW[i] = FA.MultiplyPoint3x4(new Vector3(v[0], v[1], v[2] * zs)); kW[i] = FB.MultiplyPoint3x4(new Vector3(v[5], v[6], v[7] * zs));
            offT[i] = c.ws * new Vector3(v[10], v[11], v[12] * zs); offK[i] = c.ws * new Vector3(v[14], v[15], v[16] * zs);
        }
        if (c.thighLen <= 0f) c.thighLen = Vector3.Distance(WP(c.lb[1]), WP(c.lb[3]));   // +0x2f8, set at load
        Vector3[] tP = lgB[4], kP = lgB[5];
        for (int i = 0; i < 2; i++)
        {
            int o = 1 - i; Vector3 X, Y, Z;
            Frame3(tW[o], tW[i], kW[i], out X, out Y, out Z); tP[i] = tW[i] + X * offT[i].x + Y * offT[i].y + Z * offT[i].z; lgZ[i] = Z;
            Frame3(kW[o], kW[i], tW[i], out X, out Y, out Z); kP[i] = kW[i] + X * offK[i].x + Y * offK[i].y + Z * offK[i].z; lgZ[2 + i] = Z;
        }
        for (int i = 0; i < 2; i++)
        {
            float[] v = c.lp[i]; Vector3 X, Y, Z; Frame3(tP[1 - i], tP[i], kP[i], out X, out Y, out Z);
            c.LW[i] = Cols(X, Y, Z, tP[i]); c.LWi[i] = c.LW[i].inverse;
            c.llen[i] = c.thighLen - c.ws * (v[0] - v[5] + v[10] + v[14]); c.lr0[i] = v[13] * c.ws; c.lr1[i] = v[17] * c.ws;
            if ((c.lflags & 0x40000000u) == 0) { float k = KneeV(i, c.ws); if (k < 0.34f) c.lr1[i] *= Mathf.Max(0.7f, (k * 2.9411764f) * (k * 2.9411764f)); }
        }
        if (c.crotch) { c.cTW[0] = tW[0]; c.cTW[1] = tW[1]; CrotchFrame(c, tP, kP); }
    }
    readonly Vector3[] lgZ = new Vector3[4];   // this frame's Z axes of T0, T1, K0, K1 (e3bc0)

    // ---- Legs crotch meshes (codes 7 and 0x500; decode_C_genhit_legs.md 2, call sites e43ee / e44b5 / e41f0 by disassembly,
    // outfit_mesh_chest.md "crotch meshes"). Mesh A (part bit 8, flags bit 2 = 0) lies on the +Z side of the thigh frames,
    // mesh B (part bit 4, flags bit 3 = 0) on the -Z side; Z = X (down the leg) x (this thigh - the other) in Unity world
    // (Frame3), i.e. A behind the legs, B in front. Topology (e26c0 tables), node positions (e3bc0 / e41f0 / e1960 / e1cc0 /
    // e1e10 / e1f20), triangle frames (d99b0 / d9bc0 = GenTris), gate planes (e33e0), per-frame switch-off (e35c0), test
    // (e4600: after the hulls, best = the side leg's r_thigh, da8b0 over the mesh's own triangle range). -arcswingcrotch 0: off.
    static readonly bool CrotchOn = AF("-arcswingcrotch");
    static uint LegBits(Coll c) { return c.crotch ? 0xFu : 3u; }
    static void CrotchBuild(Coll c)
    {
        bool hasA = (c.lflags & 4u) == 0, hasB = (c.lflags & 8u) == 0, b31 = (c.lflags & 0x80000000u) != 0, c7 = c.code == 7;
        if (!hasA && !hasB || (c.code != 7 && c.code != 0x500)) return;
        int nA = hasA ? 5 : 0, nB = hasB ? (c7 ? 6 : 5) : 0; var tl = new List<int>();
        if (hasA)
        {
            int[] t = c7 ? new[] { 4, 2, 0, 4, 1, 3, 4, 0, 1, 4, 3, 2 } : new[] { 4, 2, 0, 4, 1, 3, 2, 4, 3 };
            c.cA0 = 0; tl.AddRange(t); c.cA1 = tl.Count / 3 - 1;
        }
        if (hasB)
        {
            int[] t = c7 ? new[] { 5, 0, 2, 5, 3, 1, 5, 1, 0, 5, 2, 4, 5, 4, 3 } : b31 ? new[] { 4, 0, 2, 4, 3, 1, 2, 3, 4 } : new[] { 4, 0, 2, 4, 3, 1, 4, 1, 0 };
            c.cB0 = tl.Count / 3; c.cBn = nA; foreach (int k in t) tl.Add(k + nA); c.cB1 = tl.Count / 3 - 1;
        }
        c.gt = GTris(tl); c.gw = new Vector3[nA + nB]; c.crotch = true;
    }
    // e1960 (0x500 apex, flags bit 31 = 0): in Hips-local, x = 0.8 min + 0.2 max of the two, y and z their mean
    static Vector3 CrotchH(Matrix4x4 H, Matrix4x4 Hi, Vector3 p, Vector3 q)
    {
        Vector3 a = Hi.MultiplyPoint3x4(p), b = Hi.MultiplyPoint3x4(q);
        float x = b.x <= a.x ? b.x * 0.8f + a.x * 0.2f : b.x * 0.2f + a.x * 0.8f;
        return H.MultiplyPoint3x4(new Vector3(x, (a.y + b.y) * 0.5f, (a.z + b.z) * 0.5f));
    }
    // e1cc0 (code 7 apex): world x, z the mean; y the mean (bit 31) or 0.8 of the one with the smaller Hips-local x + 0.2 of the
    // other (the arcade world is the Unity world with x mirrored, so world y and the means are the same here)
    static Vector3 CrotchY(Matrix4x4 Hi, Vector3 p, Vector3 q, bool b31)
    {
        Vector3 m = (p + q) * 0.5f; if (b31) return m;
        float xp = Hi.MultiplyPoint3x4(p).x, xq = Hi.MultiplyPoint3x4(q).x;
        m.y = xq <= xp ? p.y * 0.2f + q.y * 0.8f : p.y * 0.8f + q.y * 0.2f; return m;
    }
    // e1e10: bit 31: ((a + b) / 2 + c) / 2, else (a + b + c) / 3
    static Vector3 CrotchC(Vector3 a, Vector3 b, Vector3 c, bool b31) { return b31 ? ((a + b) * 0.5f + c) * 0.5f : (a + b + c) * 0.333333f; }
    void CrotchFrame(Coll c, Vector3[] tP, Vector3[] kP)
    {
        bool hasA = c.cA0 >= 0, hasB = c.cB0 >= 0, b31 = (c.lflags & 0x80000000u) != 0, c7 = c.code == 7;
        Matrix4x4 H = Arc(c.lb[0]), Hi = H.inverse; var g = c.gw;
        float rt0 = c.lr0[0], rt1 = c.lr0[1], rk0 = c.lr1[0], rk1 = c.lr1[1];
        if (hasA)   // a0 = (0,0,rt0) T0, a1 = (0,0,-rt1) T1, a2 = (0,0,-rk0) K0, a3 = (0,0,rk1) K1 (e2eb0 / e3bc0)
        {
            g[0] = tP[0] + lgZ[0] * rt0; g[1] = tP[1] - lgZ[1] * rt1; g[2] = kP[0] - lgZ[2] * rk0; g[3] = kP[1] + lgZ[3] * rk1;
            g[4] = c7 ? (g[0] + g[1] + g[2] + g[3]) * 0.25f : b31 ? (g[0] + g[1]) * 0.5f : CrotchH(H, Hi, g[0], g[1]);   // e1f20(4, 0) / e1960(4, 0, 1)
        }
        if (hasB)   // b0 = (0,0,-rt0) T0, b1 = (0,0,rt1) T1, b2 = (0,0,rk0) K0, b3 = (0,0,-rk1) K1
        {
            int n = c.cBn;
            g[n] = tP[0] - lgZ[0] * rt0; g[n + 1] = tP[1] + lgZ[1] * rt1; g[n + 2] = kP[0] + lgZ[2] * rk0; g[n + 3] = kP[1] - lgZ[3] * rk1;
            if (c7) { g[n + 4] = CrotchY(Hi, g[n + 2], g[n + 3], b31); g[n + 5] = CrotchC(g[n], g[n + 1], g[n + 4], b31); }   // e1cc0(.., 2, 3), e1e10(.., 0, 1, 4)
            else g[n + 4] = b31 ? (g[n] + g[n + 1]) * 0.5f : CrotchH(H, Hi, g[n + 2], g[n + 3]);   // e1960(.., 0, 1) / (.., 2, 3)
        }
        GenTris(c);
        // e33e0: per leg a plane through Na, n = norm((Nb - Na) x (Na - thighW_i)) in arcade axes (cross sign flips here, Frame3)
        if (hasB) { int n = c.cBn; c.cpl[0] = CrotchPlane(g[n + 2], g[n], c.cTW[0]); c.cpl[2] = CrotchPlane(g[n + 1], g[n + 3], c.cTW[1]); }
        if (hasA) { c.cpl[1] = CrotchPlane(g[0], g[2], c.cTW[0]); c.cpl[3] = CrotchPlane(g[3], g[1], c.cTW[1]); }
        var T = c.gt;
        if (!c7)
        {   // e35c0 0x500: mesh B only, flags bit 31 = 0, simple cone test e20f0
            if (hasB && !b31)
            {
                int n = c.cBn, t = c.cB0;
                if (LegCone(c, 0, g[n + 3]) || LegCone(c, 1, g[n + 2])) { T[t].valid = T[t + 1].valid = T[t + 2].valid = false; }
                else
                {
                    if (LegCone(c, 0, g[n + 4])) T[t].valid = false;
                    if (LegCone(c, 1, g[n + 4])) { T[t + 1].valid = false; if (!T[t].valid) T[t + 2].valid = false; }
                }
            }
            return;
        }
        if (hasA)
        {   // code 7 mesh A: full hull test e2230
            int t = c.cA0;
            if (LegIn(c, 0, g[3]) || LegIn(c, 1, g[2])) T[t + 3].valid = false;
            int k = 0; if (LegIn(c, 0, g[4])) { T[t].valid = false; k++; }
            if (LegIn(c, 1, g[4])) { T[t + 1].valid = false; k++; }
            if (k > 1 || Vector3.Dot(T[t + 3].n, T[t + 2].n) < 0f) T[t + 2].valid = false;
        }
        if (hasB)
        {   // code 7 mesh B
            int n = c.cBn, t = c.cB0, k = 0;
            if (LegIn(c, 0, g[n + 5])) { T[t].valid = false; if (LegIn(c, 0, g[n + 4])) T[t + 3].valid = false; k = LegIn(c, 0, g[n + 1]) ? 2 : 1; }
            if (LegIn(c, 1, g[n + 5])) { T[t + 1].valid = false; int k0 = k; k = k0 + 1; if (LegIn(c, 1, g[n + 4])) T[t + 4].valid = false; if (LegIn(c, 1, g[n])) k = k0 + 2; }
            if (k < 2)
            {
                if (Vector3.Dot(T[t + 3].n, T[t].n) < 0.5f) T[t].valid = T[t + 2].valid = false;
                if (Vector3.Dot(T[t + 4].n, T[t + 1].n) < 0.5f) T[t + 1].valid = T[t + 2].valid = false;
                if (T[t + 2].valid && (Vector3.Dot(T[t + 2].n, T[t + 3].n) < -0.5f || Vector3.Dot(T[t + 2].n, T[t + 4].n) < -0.5f)) T[t + 2].valid = false;
            }
            else T[t + 2].valid = false;
        }
    }
    static Vector4 CrotchPlane(Vector3 Na, Vector3 Nb, Vector3 th)
    {
        Vector3 n = Vector3.Cross(Na - th, Nb - Na).normalized; return new Vector4(n.x, n.y, n.z, -Vector3.Dot(n, Na));
    }
    static float PlaneAt(Vector4 pl, Vector3 p) { return pl.x * p.x + pl.y * p.y + pl.z * p.z + pl.w; }
    // e20f0: the simple hull test (radius r_thigh .. r_knee along x / len, no x range, no caps)
    static bool LegCone(Coll c, int i, Vector3 p)
    {
        if ((c.lflags >> i & 1u) != 0) return false;
        Vector3 q = c.LWi[i].MultiplyPoint3x4(p); float t = q.x / c.llen[i], R = (1f - t) * c.lr0[i] + t * c.lr1[i];
        return -R < q.y && q.y < R && -R < q.z && q.z < R && q.y * q.y + q.z * q.z < R * R;
    }
    // e2230: the full hull test (LegHit without the push)
    static bool LegIn(Coll c, int i, Vector3 p)
    {
        if ((c.lflags >> i & 1u) != 0) return false;
        Vector3 q = c.LWi[i].MultiplyPoint3x4(p); float r0 = c.lr0[i], r1 = c.lr1[i], L = c.llen[i], R;
        if (q.x < -r0 || q.x > L + r1) return false;
        if (q.x < 0f) R = Mathf.Cos(q.x / r0 * -1.5707964f) * r0;
        else if (q.x > L) R = Mathf.Cos((q.x - L) / r1 * 1.5707964f) * r1;
        else { float t = q.x / L; R = (1f - t) * r0 + t * r1; }
        return q.y * q.y + q.z * q.z < R * R;
    }
    // e4600 after the hulls: mesh B (part bit 4) when its gate planes pass (an off B0 / B1 triangle lets its plane pass),
    // then mesh A (part bit 8) when both its planes pass; best = r_thigh of the side's leg (unscaled +0x134)
    static bool CrotchHit(Coll c, ref Vector3 p, Joint self, int side, Vector3 prev)
    {
        // e4600.c 52 / 62: one best (local_res8) for both meshes, and one result (uVar4): mesh A's call, when its planes pass,
        // replaces mesh B's result (p keeps B's push either way)
        bool hit = false; float best = c.lp[side][13] * c.ws;
        if (c.cB0 >= 0 && (self.pmask & 4u) != 0)
        {
            var T = c.gt; int t = c.cB0;
            if ((!T[t].valid || PlaneAt(c.cpl[0], p) < 0f) && (!T[t + 1].valid || PlaneAt(c.cpl[2], p) < 0f))
                hit = GenHitR(c, ref p, self.gQ8, self.gQc, self.gQ10, prev, c.cB0, c.cB1, ref best);
        }
        if (c.cA0 >= 0 && (self.pmask & 8u) != 0 && PlaneAt(c.cpl[1], p) < 0f && PlaneAt(c.cpl[3], p) < 0f)
            hit = GenHitR(c, ref p, self.gQ8, self.gQc, self.gQ10, prev, c.cA0, c.cA1, ref best);
        return hit;
    }
    // CharacterHitLowerLegs per frame (e6ab0): a hoop from the thigh point down past the foot, its cone half the knee bend
    void LowerLegsFrame(Coll c)
    {
        c.ws = LegsWsOn ? ((Vector3)Arc(c.lb[0]).GetColumn(0)).magnitude : 1f;   // as LegsFrame
        for (int i = 0; i < 2; i++)
        {
            float[] v = c.lp[i]; float zs = i == 0 ? 1f : -1f; int b = 1 + 4 * i;
            Vector3 A = Arc(c.lb[b]).MultiplyPoint3x4(new Vector3(v[0], v[1], v[2] * zs)), Kn = Arc(c.lb[b + 1]).MultiplyPoint3x4(new Vector3(v[5], v[6], v[7] * zs));
            Vector3 F = WP(c.lb[b + 2]), T = WP(c.lb[b + 3]);
            if (c.lxmin[i] == 0f) { c.llen[i] = Vector3.Distance(A, Kn); c.lr1[i] = Vector3.Distance(F, Kn) + v[17] * c.ws; c.lxmin[i] = -(c.llen[i] + c.lr1[i]); }   // e6800: at load
            Vector3 d1 = (F - Kn).normalized, E = Kn + d1 * Mathf.Max(Vector3.Dot(T - Kn, d1), c.lr1[i]), Td = (Kn - A).normalized;
            Vector3 X = (A - (Kn + E) * 0.5f).normalized, Y = Vector3.Cross(Td, X).normalized, Z = Vector3.Cross(Y, X);   // arcade X x Td, X x Y (det Mc = -1)
            if ((c.lflags & 0x40000000u) == 0) { float k = KneeV(i, c.ws); if (k < 0.5f) Y *= Mathf.Max(0.3f, (2f * k) * (2f * k)); }
            c.LW[i] = Cols(X, Y, Z, A); c.LWi[i] = c.LW[i].inverse;
            float g = -0.5f * Mathf.Acos(Mathf.Clamp(Vector3.Dot((E - A).normalized, Td), -1f, 1f));
            c.lr0[i] = v[13] * c.ws; c.lk5[i] = Mathf.Sin(g) * Mathf.Cos(g); c.ltan[i] = Mathf.Tan(g);
        }
    }
    // e1fe0 / e2230 / e23a0: inside the leg hull -> out radially at the same x
    static bool LegHit(Coll c, int i, ref Vector3 p)
    {
        if ((c.lflags >> i & 1u) != 0) return false;
        Vector3 q = c.LWi[i].MultiplyPoint3x4(p); float r0 = c.lr0[i], r1 = c.lr1[i], L = c.llen[i], R;
        if (q.x < -r0 || q.x > L + r1) return false;
        if (q.x < 0f) R = Mathf.Cos(q.x / r0 * -1.5707964f) * r0;
        else if (q.x > L) R = Mathf.Cos((q.x - L) / r1 * 1.5707964f) * r1;
        else { float t = q.x / L; R = (1f - t) * r0 + t * r1; }
        if (q.y * q.y + q.z * q.z >= R * R) return false;
        float a = Mathf.Atan2(q.y, q.z); Vector3 l = new Vector3(q.x, Mathf.Sin(a) * R, Mathf.Cos(a) * R); p = c.LW[i].MultiplyPoint3x4(l);
        ghTri = 100 + i; ghLoc = l; ghN = c.LW[i].MultiplyVector(new Vector3(0f, Mathf.Sin(a), Mathf.Cos(a))).normalized; return true;   // e23a0: contact tri 100 + leg, the point in the leg frame, its normal
    }
    // d6a10 (outside hoop) on a LowerLegs frame: x from xmin to 0, radius a + x tan, spheres of the end radius at the ends
    static bool LowerHit(Coll c, int i, ref Vector3 p)
    {
        if ((c.lflags >> i & 1u) != 0) return false;
        Vector3 q = c.LWi[i].MultiplyPoint3x4(p); float a = c.lr0[i], tn = c.ltan[i], xmin = c.lxmin[i], xmax = 0f;
        if (q.x < xmin || q.x > xmax)
        {
            float xe = q.x < xmin ? xmin : xmax, r = xe * tn + a;
            if (Mathf.Abs(q.z) >= r || Mathf.Abs(q.y) >= r) return false;
            Vector3 d = new Vector3(q.x - xe, q.y, q.z);
            if ((xe == xmin ? d.x <= -r : d.x >= r) || d.sqrMagnitude >= r * r) return false;
            d = d.normalized * r; d.x += xe; p = c.LW[i].MultiplyPoint3x4(d); return true;
        }
        float rm = q.x * tn + a;
        if (Mathf.Abs(q.z) >= rm || Mathf.Abs(q.y) >= rm || q.y * q.y + q.z * q.z >= rm * rm) return false;
        float dm = Mathf.Sqrt(q.y * q.y + q.z * q.z), x2 = q.x + (dm - rm) * c.lk5[i], r2 = x2 * tn + a, ang = Mathf.Atan2(q.y, q.z);
        p = c.LW[i].MultiplyPoint3x4(new Vector3(x2, Mathf.Sin(ang) * r2, Mathf.Cos(ang) * r2)); return true;
    }

    // out of a ball / circle of radius r about the origin, toward side s when it has one (as PushOut with a side)
    static Vector3 OutOf(Vector3 d, float r, Vector3 s)
    {
        if (s.sqrMagnitude > 1e-8f)
        {
            s.Normalize(); float along = Vector3.Dot(d, s); Vector3 perp = d - s * along; float pm = perp.magnitude;
            if (pm < r) return perp + s * Mathf.Sqrt(r * r - pm * pm);
        }
        float m = d.magnitude; return m > 1e-7f ? d / m * r : (s.sqrMagnitude > 1e-8f ? s.normalized * r : Vector3.up * r);
    }

    // d6a10 middle section (outside hoop, xmin <= x <= xmax; rootpush.md): a point at radius m < r(x) = a + x tan goes onto the
    // cone's surface line, not out radially: x += (m - r) * (+0x128 = sin(cone) cos(cone), d75f0), then the radius at the new
    // x (no clamp), same angle. For Eli's skirt_top (HoopST, 60 deg) that is half the radial push; for the 15 deg hip 3.4 %
    // less. LowerHit already does this. dir: the unit yz direction (OutOf's side choice). Trace replay (rootpush_tools/hooprep.py):
    // Eli's roots 0.004-0.07 cm median error against 0.15-1.6 cm radial. Was opt-in (gate m3 0 -> 1
    // window at the existing Kotori skirt / right thigh site, rootpush.md).
    // Default on since 12-02 (notes/overnight/d106leg): with the drawn root at its collided point (RootDrawOn) the radial push
    // showed on Yoshiko d106 (108.5 s kneel, back roots btm_skirt DM_06-08 3-3.7 cm off the arcade); the cone rule puts every
    // btm_skirt root within 0.02 cm of the trace there (rootrep.py replay of d6a10 = the trace within 0.06-0.57 cm), the
    // children 1.03 -> 0.56 cm median. -arcswingconeproj 0: radial (before)
    static readonly bool ConeProj = ArcDance.Arg("-arcswingconeproj") != "0";
    // d6a10 (hoop core, also UpperArm / LegLinkedHoop): a point inside goes out along its own current direction (middle:
    // atan2(y, z) at the current x; ends: the normalised offset from the end centre). It keeps no memory of the side the point
    // came from; OutOf's side choice here pushed lapel tips caught on the inner side of an UpperArm hoop through the arm onto the
    // chest (cape_lapel_fix.md). Default: no side, as d6a10; -arcswinghoopside 1: the old side memory
    static readonly bool HoopSide = ArcDance.Arg("-arcswinghoopside") == "1";
    static Vector3 ConeOut(float x, float m, float r, Vector3 dir, float a, float tn, float k5)
    { float x2 = x + (m - r) * k5, r2 = x2 * tn + a; return new Vector3(x2, dir.y * r2, dir.z * r2); }
    // one collider against point p (world); side: this joint's memory for it; self: the joint (a mesh skips its own vertex)
    static bool CollOne(Coll c, ref Vector3 p, ref Vector3 side, Joint self, float allow = 0f)
    {
        switch (c.kind)
        {
            case 1:   // hoop: x from xmin to xmax, radius a + x tan(cone) (Y by b / a), round ends of the end radius
            {
                if (c.leg != null) return LegHoop(c, ref p, ref side);   // portB: LegLinkedHoop, the frame blended per point (d9320 / d9080)
                Vector3 q = c.Wi.MultiplyPoint3x4(p); float xc = Mathf.Clamp(q.x, c.xmin, c.xmax), r = Mathf.Max(0f, c.a + xc * c.tanc);
                bool mid = q.x > c.xmin && q.x < c.xmax;
                Vector3 ctr = new Vector3(mid ? q.x : xc, 0f, 0f), d = q - ctr; float m = d.magnitude;
                if (c.inside) { if (m <= r || m < 1e-7f) return false; p = c.W.MultiplyPoint3x4(ctr + d / m * r); return true; }
                if (m >= r) { side = d / Mathf.Max(m, 1e-7f); return false; }
                Vector3 s = HoopSide ? (mid ? new Vector3(0f, side.y, side.z) : side) : Vector3.zero;   // d6a10 keeps no side: out along the current direction (HoopSide)
                if (ConeProj && mid) { p = c.W.MultiplyPoint3x4(ConeOut(q.x, m, r, OutOf(d, r, s) / r, c.a, c.tanc, c.k5)); return true; }
                p = c.W.MultiplyPoint3x4(ctr + OutOf(d, r, s)); return true;
            }
            case 2:   // ellipsoid: the unit ball in its scaled frame
            {
                Vector3 q = c.Wi.MultiplyPoint3x4(p); float m = q.magnitude;
                if (m >= 1f) { side = q / m; return false; }
                p = c.W.MultiplyPoint3x4(OutOf(q, 1f, side)); return true;
            }
            case 3:   // hip: ellipse rings along X (Hips -> Spine), interpolated between them; out radially
            {
                Vector3 q = c.Wi.MultiplyPoint3x4(p); var R = c.rings;
                if (q.x > R[0][0] || q.x < R[R.Length - 1][0]) return false;
                int k = 0; while (k + 2 < R.Length && q.x < R[k + 1][0]) k++;
                float f = Mathf.Approximately(R[k][0], R[k + 1][0]) ? 0f : (q.x - R[k][0]) / (R[k + 1][0] - R[k][0]);
                float cy = Mathf.Lerp(R[k][1], R[k + 1][1], f), cz = Mathf.Lerp(R[k][2], R[k + 1][2], f), rz = Mathf.Lerp(R[k][3], R[k + 1][3], f), ry = Mathf.Lerp(R[k][4], R[k + 1][4], f);
                if (ry < 1e-5f || rz < 1e-5f) return false;
                Vector3 u = new Vector3(0f, (q.y - cy) / ry, (q.z - cz) / rz); float m = u.magnitude;
                if (m >= 1f) { side = u / m; return false; }
                u = OutOf(u, 1f, new Vector3(0f, side.y, side.z));
                p = c.W.MultiplyPoint3x4(new Vector3(q.x, cy + u.y * ry, cz + u.z * rz)); return true;
            }
            case 4:   // triangles: the one under p (p projects into it) nearest along its normal; p stays on the side it was on
            {
                float best = float.MaxValue, sd = 0f; Vector3 bn = Vector3.zero;
                for (int i = 0; i < c.tris.Length; i += 3)
                {
                    int i0 = c.tris[i], i1 = c.tris[i + 1], i2 = c.tris[i + 2];
                    if (c.nj != null && (c.nj[i0] == self || c.nj[i1] == self || c.nj[i2] == self) && self != null) continue;
                    Vector3 a = c.nw[i0], b = c.nw[i1], e = c.nw[i2], n = Vector3.Cross(b - a, e - a); float n2 = n.sqrMagnitude; if (n2 < 1e-12f) continue;
                    Vector3 w = p - a; float s = Vector3.Dot(n, w) / n2;
                    Vector3 pp = w - n * s;   // in the plane, from a
                    float bb = Vector3.Dot(Vector3.Cross(pp, e - a), n) / n2, cc = Vector3.Dot(Vector3.Cross(b - a, pp), n) / n2;
                    if (bb < 0f || cc < 0f || bb + cc > 1f) continue;
                    float dist = s * Mathf.Sqrt(n2);
                    if (Mathf.Abs(dist) < best) { best = Mathf.Abs(dist); sd = dist; bn = n / Mathf.Sqrt(n2); }
                }
                if (best == float.MaxValue) { side.x = 0f; return false; }   // off the mesh: free to come back over it from either side
                if (side.x == 0f) { side.x = sd >= 0f ? 1f : -1f; return false; }
                if (sd * side.x >= 0f) return false;
                p -= bn * sd; return true;
            }
            case 5:   // ground (d6180): y below the height + the particle's +0x1dc (P+2) -> y = that, arcade world y (0 = the stage floor)
            {
                // from the member's slot (ArcHd: root = slot + the shoe sole lift, which the floor must not take),
                // arcade metres times the outfit scale; no slot: the outfit root frame at the collider height
                Transform fl = c.root.parent;
                float y = fl != null ? fl.position.y + (c.height + (self != null ? self.gOff : 0f)) * WLossy(c.root).y : WTP(c.root, new Vector3(0f, c.height, 0f)).y;
                if (p.y >= y) return false; p.y = y; return true;
            }
            case 8:   // Legs hull (e4600): the leg on the point's side of the Hips first; a leg only for its part-mask bit
            case 9:   // LowerLegs (e7460): the same order, bits 0x100 / 0x200
            {
                if (self == null) return false;
                uint m = c.kind == 8 ? self.pmask & 3u : LowerBits(self.pmask) >> 8;
                int first = Arc(c.lb[0]).inverse.MultiplyPoint3x4(p).z <= 0f ? 1 : 0;
                bool hit = false;
                for (int k = 0; k < 2; k++) { int i = k == 0 ? first : 1 - first; if ((m >> i & 1u) != 0) hit |= c.kind == 8 ? LegHit(c, i, ref p) : LowerHit(c, i, ref p); }
                if (c.kind == 8 && c.crotch && (self.arc || !self.sim))   // e4600: the crotch meshes after the hulls (the arcade particle's GenHit query)
                    hit |= CrotchHit(c, ref p, self, first, !self.arc ? p : self.up.sim ? XrPos(self.up, self.u) : self.up.rMoved ? self.up.rP : WP(self.up.t));
                return hit;
            }
            case 10:   // GenHit (dafb0 / da8b0): only for an arcade particle, its parent's position as prev
            case 11:   // Front2 / Back: the same mesh test (decode_A_torso.md 4)
            case 12:   // Flat3 (vtable 72b090 slot 3 = dafb0)
                return self != null && (self.arc || !self.sim) && GenHit(c, ref p, self.gQ8, self.gQc, self.gQ10, !self.arc ? p : self.up.sim ? XrPos(self.up, self.u) : self.up.rMoved ? self.up.rP : WP(self.up.t));
        }
        return false;
    }

    // -arcswingcolllog (test aid): on the first frame, each simulated joint's animated position against its colliders: the
    // push each one would give it there (the designed pose should be outside them all)
    // -arcswingkneelog 1 (test aid, with -arcswingshots): at each shot, the simulated joints within 15 cm of a knee: distance,
    // part mask, the leg-class colliders they have and how far each would push them now (cm); joints the legs hold or miss
    public void KneeLog(float at)
    {
        var sb = new System.Text.StringBuilder();
        Transform kl = NodeBone("Bip001_LeftLeg"), kr = NodeBone("Bip001_RightLeg"); if (kl == null || kr == null) return;
        foreach (var j in joints)
        {
            if (!j.sim) continue;
            float dl = Vector3.Distance(j.cur, kl.position), dr = Vector3.Distance(j.cur, kr.position);
            if (Mathf.Min(dl, dr) > 0.25f) continue;
            Transform kn = dl < dr ? kl : kr; Vector3 oc = transform.InverseTransformVector(j.cur - kn.position) * 100f, oa = transform.InverseTransformVector(j.anim - kn.position) * 100f;   // member root frame, cm
            sb.Append(string.Format(System.Globalization.CultureInfo.InvariantCulture, "\n  {0} {1} {2}={3:F1}cm m={4:X} cur({5:F0},{6:F0},{7:F0}) anim({8:F0},{9:F0},{10:F0})", j.u.name, j.t.name.Substring(Mathf.Max(0, j.t.name.Length - 12)), dl < dr ? "L" : "R", Mathf.Min(dl, dr) * 100f, j.pmask, oc.x, oc.y, oc.z, oa.x, oa.y, oa.z));
            sb.Append(string.Format(System.Globalization.CultureInfo.InvariantCulture, " ex={0:X} hit={1:X} c={2}/{3} prio {4} W={5:F2} colls={6}", j.cEx, j.cHit, j.cColl != null ? j.cColl.name : "-", j.cTri, j.cPrio, j.cW,
                j.coll != null ? string.Join(",", j.coll.Select(c => c.name + "#" + c.id + "p" + c.prio)) : "-"));
            if (j.coll != null) for (int i = 0; i < j.coll.Length; i++)
                {
                    var c = j.coll[i]; if (c.kind != 8 && c.kind != 9 && c.kind != 1) continue;
                    Vector3 q = j.cur, sd = j.cside[i]; CollOne(c, ref q, ref sd, j, j.callow[i]);
                    sb.Append(string.Format(System.Globalization.CultureInfo.InvariantCulture, " {0}:{1:F1}", c.name, Vector3.Distance(q, j.cur) * 100f));
                    if (c.kind == 8) { int li = dl < dr ? 0 : 1; Vector3 lq = c.LWi[li].MultiplyPoint3x4(j.cur), kq = c.LWi[li].MultiplyPoint3x4(kn.position);   // the near leg's hull: joint and knee at x / radius, hull length, end radii (cm)
                        sb.Append(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[leg{0} j x{1:F1} r{2:F1} knee x{3:F1} r{4:F1} L{5:F1} r0 {6:F1} r1 {7:F1}{8}]", li, lq.x * 100f, Mathf.Sqrt(lq.y * lq.y + lq.z * lq.z) * 100f,
                            kq.x * 100f, Mathf.Sqrt(kq.y * kq.y + kq.z * kq.z) * 100f, c.llen[li] * 100f, c.lr0[li] * 100f, c.lr1[li] * 100f, (c.lflags >> li & 1u) != 0 ? " off" : "")); }
                }
        }
        foreach (var g in joints.Where(j => j.sim).GroupBy(j => j.u.name))   // per unit: how far the joints are from the animated pose, the worst one
        {
            var w = g.OrderByDescending(j => (j.cur - j.anim).sqrMagnitude).First(); Vector3 dv = transform.InverseTransformVector(w.cur - w.anim) * 100f;
            sb.Append(string.Format(System.Globalization.CultureInfo.InvariantCulture, "\n  dev {0}: mean {1:F1} max {2:F1}cm at {3} ({4:F0},{5:F0},{6:F0})", g.Key, g.Average(j => (j.cur - j.anim).magnitude) * 100f,
                (w.cur - w.anim).magnitude * 100f, w.t.name.Substring(Mathf.Max(0, w.t.name.Length - 12)), dv.x, dv.y, dv.z));
        }
        Debug.Log("[ARCKNEE] member " + slotN + " t " + at.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + sb);
    }

    void CollBindLog()
    {
        if (ArcDance.Arg("-arcswingcolllog") == null) return;
        var sb = new System.Text.StringBuilder(); int n = 0;
        foreach (var j in joints)
        {
            if (!j.sim || j.coll == null) continue;
            for (int ci = 0; ci < j.coll.Length; ci++)
            {   var c = j.coll[ci];
                if (c.kind == 4 && c.nj != null) for (int i = 0; i < c.nb.Length; i++) c.nw[i] = WP(c.nb[i]);
                Vector3 q = j.anim, sd = Vector3.zero; CollOne(c, ref q, ref sd, j, j.callow[ci]);
                float d = Vector3.Distance(q, j.anim);
                if (d > 0.002f) { n++; sb.Append(string.Format(System.Globalization.CultureInfo.InvariantCulture, " {0}:{1}:{2:F1}", j.t.name.Replace("_bon_", "~").Substring(Mathf.Max(0, j.t.name.Length - 22)), c.name, d * 100f));
                    if (c.kind == 8) for (int i = 0; i < 2; i++) { Vector3 lq = c.LWi[i].MultiplyPoint3x4(j.anim); sb.Append(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[m{0:X} leg{1} x {2:F1}/{3:F1} rad {4:F1}]", j.pmask, i, lq.x * 100f, c.llen[i] * 100f, Mathf.Sqrt(lq.y * lq.y + lq.z * lq.z) * 100f)); } }
            }
        }
        Debug.Log("[ARCCOLL] member " + slotN + " bind pose inside a collider (joint:collider:cm), " + n + ":" + sb);
        {   // the legs hulls (kind 8): per leg thigh' and knee' from the UpLeg and Leg bones (Hips arcade frame, z to the left, cm), length, radii
            var hs = new System.Text.StringBuilder(); var seen = new HashSet<string>();
            foreach (var j in joints) if (j.sim && j.coll != null) foreach (var c in j.coll)
                {
                    if (c.kind != 8 || !seen.Add(c.name)) continue;
                    hs.Append("\n  " + c.name);
                    if (seen.Count == 1) for (int i = 1; i < 5; i++)   // the leg bones' arcade axes in the Hips arcade frame
                        {
                            Matrix4x4 Hb = Arc(c.lb[0]).inverse * Arc(c.lb[i]);
                            hs.Append(string.Format(System.Globalization.CultureInfo.InvariantCulture, " {0} X({1:F2},{2:F2},{3:F2}) Y({4:F2},{5:F2},{6:F2}) Z({7:F2},{8:F2},{9:F2});", c.lb[i].name,
                                Hb.m00, Hb.m10, Hb.m20, Hb.m01, Hb.m11, Hb.m21, Hb.m02, Hb.m12, Hb.m22));
                        }
                    for (int i = 0; i < 2; i++)
                    {
                        Vector3 tp = c.LW[i].GetColumn(3), x = c.LW[i].GetColumn(0), kp = tp + x * c.llen[i];
                        Matrix4x4 Hi = Arc(c.lb[0]).inverse; Vector3 a = Hi.MultiplyVector(tp - WP(c.lb[1 + i])) * 100f, b = Hi.MultiplyVector(kp - WP(c.lb[3 + i])) * 100f;   // the Hips arcade frame
                        hs.Append(string.Format(System.Globalization.CultureInfo.InvariantCulture, " {0}: thigh'-UpLeg ({1:F1},{2:F1},{3:F1}) end-Leg ({4:F1},{5:F1},{6:F1}) len {7:F1} r {8:F1}/{9:F1} bone {10:F1}",
                            i == 0 ? "L" : "R", a.x, a.y, a.z, b.x, b.y, b.z, c.llen[i] * 100f, c.lr0[i] * 100f, c.lr1[i] * 100f, Vector3.Distance(WP(c.lb[1 + i]), WP(c.lb[3 + i])) * 100f));
                    }
                }
            if (hs.Length > 0) Debug.Log("[ARCCOLL] member " + slotN + " legs hulls:" + hs);
        }
        // the body's outward direction at each joint (radial from the hips' axis), in its bone's arcade frame (the parent's:
        // X along the bone): per unit the mean Y and Z, to read which sign of the angle limits points away from the body
        if (hipL == null || hipR == null || hipUp == null) return;
        var lines = new List<string>();
        foreach (var g in joints.Where(j => j.sim).GroupBy(j => j.u.name))
        {
            float sy = 0f, sz = 0f, sx = 0f; int k = 0;
            foreach (var j in g)
            {
                Vector3 h; Radial(j.anim, out h); if (h.sqrMagnitude < 1e-8f) continue;
                Vector3 l = Mc.inverse.MultiplyVector(WITD(j.up.t, h.normalized)).normalized; sx += l.x; sy += l.y; sz += l.z; k++;
            }
            if (k > 0) lines.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0} x {1:F2} y {2:F2} z {3:F2}", g.Key, sx / k, sy / k, sz / k));
        }
        Debug.Log("[ARCCOLL] member " + slotN + " outward in the bone frame (mean): " + string.Join("; ", lines.ToArray()));
    }


    // ---- GenHit (type 7 unit -> CharacterHitMesh, kind 10), ported from ll3.exe (decode_C_genhit_legs.md 1, decode_A_torso.md 4,
    // physwork/fixes_20261124.md 6). Arcade path only; needs coll.json params cell_offsets / diag (coll_export.py).
    // Build (fca40, db560, db8a0, d9620): every named cell (r < rows, c < cols, c < its strand's length) is a node, row-major,
    // on that cell's bone at offset[r][c] (arcade bone axes); any node bone missing drops the mesh. Cells r = 0 .. rows-2
    // (closed: rows-1, the last row pairs with row 0) x c = 0 .. cols-2, corners A (r,c) B (r,c+1) C (r',c) D (r',c+1):
    // 4 corners diag bit 0 = 0 -> (A,C,D) (A,D,B), = 1 -> (A,C,B) (B,C,D); 3 corners as below; corner indices are bytes.
    // Neighbour across each edge (v0v1, v1v2, v2v0): the first other triangle holding both corners (a signed byte).
    // The bone table is read where our particle is (cur / frame: the last step's write-back, INVENTORY 1.3 [guess] on the
    // arcade's order); after a reset, and for bones not on the arcade step, the bone as posed. No carry (db2f0) and no
    // contact priority (a single linked collider makes it inert, efd10); neither is ported for any collider.
    static bool BuildGenHit(Coll c, Dictionary<string, object> pr, Dictionary<string, object> fl, System.Func<string, Transform> B)
    {
        var gn = ((List<object>)pr["grid"]).Select(s => ((List<object>)s).Select(x => x as string).ToArray()).ToList();
        int rows = System.Convert.ToInt32(pr["rows"]), cols = System.Convert.ToInt32(pr["cols"]);
        bool closed = fl != null && fl.ContainsKey("closed") && fl["closed"] is bool && (bool)fl["closed"];
        var off = (List<object>)pr["cell_offsets"]; var dg = (List<object>)pr["diag"];
        var map = new int[Mathf.Max(rows, 1), Mathf.Max(cols, 1)]; var nb = new List<Transform>(); var nl = new List<Vector3>(); bool miss = false;
        for (int r = 0; r < rows; r++)
            for (int k = 0; k < cols; k++)
            {
                map[r, k] = -1;
                if (r >= gn.Count || k >= gn[r].Length || gn[r][k] == null) continue;
                var t = B(gn[r][k]); if (t == null) miss = true;
                map[r, k] = nb.Count; nb.Add(t); nl.Add(V3(((List<object>)off[r])[k]));
            }
        if (miss || nb.Count == 0) return false;
        var tl = new List<int>(); System.Action<int, int, int> Add = (x, y, z) => { tl.Add((byte)x); tl.Add((byte)y); tl.Add((byte)z); };
        int R = closed ? rows : rows - 1;
        for (int r = 0; r < R; r++)
        {
            int r2 = r + 1 >= rows ? r + 1 - rows : r + 1;
            for (int k = 0; k + 1 < cols; k++)
            {
                int A = map[r, k], Bv = map[r, k + 1], C = map[r2, k], D = map[r2, k + 1];
                int nv = (A >= 0 ? 1 : 0) + (Bv >= 0 ? 1 : 0) + (C >= 0 ? 1 : 0) + (D >= 0 ? 1 : 0);
                if (nv == 4) { if ((System.Convert.ToInt32(((List<object>)dg[r])[k]) & 1) == 0) { Add(A, C, D); Add(A, D, Bv); } else { Add(A, C, Bv); Add(Bv, C, D); } }
                else if (nv == 3) { if (A < 0) Add(Bv, C, D); else if (Bv < 0) Add(A, C, D); else if (D < 0) Add(A, C, Bv); else Add(A, D, Bv); }
            }
        }
        var gt = GTris(tl); int n = gt.Length;
        c.gb = nb.ToArray(); c.gl = nl.ToArray(); c.gw = new Vector3[nb.Count]; c.gt = gt;
        return n > 0;
    }
    static GTri[] GTris(List<int> tl)   // d9620: corner triples as listed; per edge the first other triangle holding both corners
    {
        int n = tl.Count / 3; var gt = new GTri[n];
        for (int i = 0; i < n; i++) gt[i] = new GTri { v0 = tl[3 * i], v1 = tl[3 * i + 1], v2 = tl[3 * i + 2], idx = unchecked((sbyte)(byte)i) };
        for (int i = 0; i < n; i++)
            for (int e = 0; e < 3; e++)
            {
                int a = e == 0 ? gt[i].v0 : e == 1 ? gt[i].v1 : gt[i].v2, b = e == 0 ? gt[i].v1 : e == 1 ? gt[i].v2 : gt[i].v0, f = -1;
                for (int j = 0; j < n && f < 0; j++)
                {
                    if (j == i) continue; var J = gt[j];
                    bool ha = J.v0 == a || J.v1 == a || J.v2 == a, hb = J.v0 == b || J.v1 == b || J.v2 == b;
                    if (ha && hb) f = j;
                }
                gt[i].nb[e] = f < 0 ? (sbyte)-1 : unchecked((sbyte)(byte)f);
            }
        return gt;
    }

    // ---- Front2 (code 20, df2e0) and Back (code 1, dc980 / dc230): the torso meshes capes collide with (Nico's capelet) ----
    // decode_A_torso.md 2.0-2.2, every formula checked against the raw Nico trace (physwork/fixes_20261125.md 3: MESH node
    // worlds, 59 calls, all 34 nodes within 0.001 mm; tools/nicofront.py, nicolocal.py, nicoback.py, nicotrk2.py, nb_dc390.py).
    // Worked in the arcade's own handedness: A = the Unity world with x mirrored (Unity is the arcade world mirrored, Mc has
    // det -1), bone frames as arcade rows (Arc(t) columns, mirrored). Row-vector frames: p = o + l.x a + l.y b + l.z c.
    // audit 3 H-2: Flat3 on the one-sided mesh test (kind 12).
    struct RM
    {
        public Vector3 a, b, c, o;
        public Vector3 P(Vector3 l) { return o + a * l.x + b * l.y + c * l.z; }
        public Vector3 V(Vector3 l) { return a * l.x + b * l.y + c * l.z; }
        public Vector3 L(Vector3 p) { Vector3 d = p - o; return new Vector3(Dv(Vector3.Dot(d, a), a.sqrMagnitude), Dv(Vector3.Dot(d, b), b.sqrMagnitude), Dv(Vector3.Dot(d, c), c.sqrMagnitude)); }   // inverse (orthogonal rows); a zero row (collinear shoulder / neck / Spine1) gives 0
        public static RM operator *(RM A, RM B) { return new RM { a = B.V(A.a), b = B.V(A.b), c = B.V(A.c), o = B.P(A.o) }; }   // A, then B (cba00)
    }
    static RM Rows(Vector3 a, Vector3 b, Vector3 c, Vector3 o) { return new RM { a = a, b = b, c = c, o = o }; }
    static RM QX(float t) { float c = Mathf.Cos(t), s = Mathf.Sin(t); return Rows(new Vector3(1, 0, 0), new Vector3(0, c, s), new Vector3(0, -s, c), Vector3.zero); }
    static RM QY(float t) { float c = Mathf.Cos(t), s = Mathf.Sin(t); return Rows(new Vector3(c, 0, -s), new Vector3(0, 1, 0), new Vector3(s, 0, c), Vector3.zero); }
    static RM QZ(float t) { float c = Mathf.Cos(t), s = Mathf.Sin(t); return Rows(new Vector3(c, s, 0), new Vector3(-s, c, 0), new Vector3(0, 0, 1), Vector3.zero); }
    static Vector3 Mx(Vector3 v) { return new Vector3(-v.x, v.y, v.z); }
    static RM ABone(Transform t) { var m = Arc(t); return Rows(Mx(m.GetColumn(0)), Mx(m.GetColumn(1)), Mx(m.GetColumn(2)), Mx(WP(t))); }
    static float Wrap(float a) { a = (a + Mathf.PI) % (2f * Mathf.PI); if (a < 0f) a += 2f * Mathf.PI; return a - Mathf.PI; }
    // the arm state (e8e90): M0 / M1 (e8a20 from the Neck / Head), M2 (elbow frame), M3 (shoulder turned to the elbow), all in
    // Spine1-local first; q = elbow in M0-local, el = its elevation, e = hand z in M2-local, L = upper arm length
    struct ArmS { public RM M0, M1, M2, M3; public Vector3 q, Xw; public float el, e, L; }
    static RM E8a20(Vector3 X, Vector3 A) { Vector3 x = (X - A).normalized, w = (-X).normalized, r2 = Vector3.Cross(x, w); return Rows(x, Vector3.Cross(x, r2), r2, X); }   // rows 1, 2 not normalized
    static float Dv(float a, float b) { return b != 0f ? a / b : 0f; }   // audit 3 M-5: a zero length gives 0, not NaN (no arcade answer: the game divides)
    static ArmS ArmState(Coll c, int side)
    {
        RM S = ABone(c.tb[0]); int k = 4 + 3 * side;
        Vector3 X = S.L(Mx(WP(c.tb[k]))), Y = S.L(Mx(WP(c.tb[k + 1]))), Nk = S.L(Mx(WP(c.tb[1]))), Hd = S.L(Mx(WP(c.tb[2])));
        RM R0 = E8a20(X, Nk); var s = new ArmS { M0 = R0 * S, M1 = E8a20(X, Hd) * S, Xw = Mx(WP(c.tb[k])), L = c.tL[side] };
        Vector3 d = Y - Nk; float a = Mathf.Atan2(-d.y, d.z), b = Mathf.Atan2(d.x, Mathf.Sqrt(d.y * d.y + d.z * d.z));
        if (Mathf.Abs(b) > Mathf.PI / 4f) a += Wrap((side == 0 ? 0f : Mathf.PI) - a) * (1f - Mathf.Sin(2f * (Mathf.PI / 2f - Mathf.Abs(b))));   // e80b0
        RM m2 = QY(b) * QX(a); m2.o = Y; s.M2 = m2 * S;
        s.q = R0.L(Y); float h = 0.5f * Mathf.Atan2(-s.q.z, s.q.x); s.el = Mathf.Atan2(s.q.y, Mathf.Sqrt(s.q.x * s.q.x + s.q.z * s.q.z));
        RM R = QZ(s.el) * QY(h); R.c = -R.c; RM r0 = R0; r0.o = Vector3.zero; RM m3 = R * r0 * S; m3.o = s.Xw; s.M3 = m3;   // e8ba0 (0x852ec0 = identity)
        s.e = s.M2.L(Mx(WP(c.tb[k + 2]))).z;
        return s;
    }
    // a body tracker (ea780, mode 4): yaw / pitch of the bone's z row, roll of the rest; +0x80 = RotY(yaw), +0x100 / +0x140
    // = RotY(yaw) after RotX(roll > 0), after RotZ(pitch) for pitch > 0 / < 0; origin the bone. Rows scaled as the bone.
    static void Tracker(Transform t, out float yaw, out RM f80, out RM f100, out RM f140)
    {
        RM P = ABone(t); float sc = P.a.magnitude; RM Pn = Rows(P.a.normalized, P.b.normalized, P.c.normalized, Vector3.zero);
        Vector3 w = Pn.c; yaw = Mathf.Atan2(-w.z, w.x); float pitch = Mathf.Asin(Mathf.Clamp(w.y, -1f, 1f));
        RM m = Pn * QY(-yaw); float roll = Mathf.Atan2(-m.b.y, m.b.z);
        RM c = roll > 0f ? QX(roll) * QY(yaw) : QY(yaw);
        f80 = QY(yaw); f100 = pitch > 0f ? QZ(pitch) * c : c; f140 = pitch < 0f ? QZ(pitch) * c : c;
        f80 = Scaled(f80, sc, P.o); f100 = Scaled(f100, sc, P.o); f140 = Scaled(f140, sc, P.o);
    }
    static RM Scaled(RM r, float sc, Vector3 o) { return Rows(r.a * sc, r.b * sc, r.c * sc, o); }
    static bool BuildTorso(Coll c, string cls, Dictionary<string, object> pr, List<string> bones, List<object> offs, System.Func<string, Transform> B)
    {
        c.tp = ((List<object>)pr["raw"]).Select(Fo).ToArray(); if (c.tp.Length < (cls == "Front2" ? 49 : 26)) return false;
        c.tb = new[] { "Bip001_Spine1", "Bip001_Neck", "Bip001_Head", "Bip001_Hips", "Bip001_LeftArm", "Bip001_LeftForeArm", "Bip001_LeftHand",
            "Bip001_RightArm", "Bip001_RightForeArm", "Bip001_RightHand" }.Select(B).ToArray();
        if (c.tb.Any(t => t == null)) return false;
        var nbI = ((List<object>)pr["node_bone"]).Select(x => System.Convert.ToInt32(x)).ToArray();
        c.tn = nbI.Select(i => i >= 0 && i < bones.Count ? B(bones[i]) : null).ToArray(); c.tl = offs.Select(V3).ToArray();
        // de8b0: Front2 builds 17 nodes / 26 triangles when p46 > 0 (bones Spine1, Spine), else 15 / 20 (Spine1 only: the first
        // 20 rows of table bc55d0 use nodes 0..14; debe0 sets nodes 15 / 16 only when the node count is > 15). Back: 17 always.
        int nn = cls == "Front2" && c.tp[46] <= 0f ? 15 : 17;
        if (c.tn.Length != nn || c.tl.Length != nn || nbI.Where((i, k) => i >= 0 && c.tn[k] == null).Any()) return false;
        c.gw = new Vector3[nn]; c.gt = GTris(((List<object>)pr["tris"]).SelectMany(t => ((List<object>)t).Select(x => System.Convert.ToInt32(x))).ToList());
        if (c.gt.Any(T => T.v0 >= nn || T.v1 >= nn || T.v2 >= nn)) return false;
        RM S = ABone(c.tb[0]);   // +0x16c: |elbow - shoulder| in Spine1-local, at build (e8810)
        c.tL = new[] { (S.L(Mx(c.tb[5].position)) - S.L(Mx(c.tb[4].position))).magnitude, (S.L(Mx(c.tb[8].position)) - S.L(Mx(c.tb[7].position))).magnitude };
        c.cls = cls; return c.gt.Length > 0;
    }
    void TorsoFrame(Coll c)
    {
        // per collider buffers (audit 3 M-3: the arm states, node worlds and Back weights were new arrays every sub-step)
        if (c.tw == null) { c.tw = new Vector3[17]; c.tarm = new ArmS[2]; c.twts = new float[2]; }
        var p = c.tp; var A = c.tarm; A[0] = ArmState(c, 0); A[1] = ArmState(c, 1); var W = c.tw;
        if (c.cls == "Front2")
        {
            Vector3 s0a, s0b, s1a, s1b; De6e0(p, A[0].el, 0, out s0a, out s0b); De6e0(p, A[1].el, 1, out s1a, out s1b);
            W[0] = A[1].M0.P(c.tl[0]); W[1] = A[1].M0.P(c.tl[1]); W[2] = A[1].M3.P(s1a); W[3] = A[1].M3.P(new Vector3(s1b.x, s1b.y, -s1b.z));
            W[4] = A[1].M2.P(c.tl[4]); W[5] = A[1].M2.P(c.tl[5]); W[6] = A[0].M0.P(c.tl[6]); W[7] = A[0].M0.P(c.tl[7]);
            W[8] = A[0].M3.P(new Vector3(s0a.x, s0a.y, -s0a.z)); W[9] = A[0].M3.P(s0b); W[10] = A[0].M2.P(c.tl[10]); W[11] = A[0].M2.P(c.tl[11]);
            if (Vector3.Dot(W[8] - W[2], A[0].Xw - A[1].Xw) < 0f) W[2] = W[8] = (W[2] + W[8]) * 0.5f;   // the two shoulder points crossed: both at their middle
            float q1 = A[1].q.z, q0 = A[0].q.z;   // chest points 13 / 14 (y swapped per frame), z eased by the arm reaching across
            float z13 = q1 > 0f ? -p[2] * (1f - 0.5f * Mathf.Sin(Dv(Mathf.Abs(q1), A[1].L) * Mathf.PI / 2f)) : -p[2];
            float z14 = q0 < 0f ? p[2] * (1f - 0.5f * Mathf.Sin(Dv(Mathf.Abs(q0), A[0].L) * Mathf.PI / 2f)) : p[2];
            RM Sp1 = ABone(c.tn[13]);
            W[12] = Bn(c, 12); W[13] = Sp1.P(new Vector3(p[3], p[1], z13)); W[14] = Sp1.P(new Vector3(p[3], p[0], z14));
            if (c.gw.Length > 15) { W[15] = Bn(c, 15); W[16] = Bn(c, 16); }   // de8b0: the Spine nodes only in the 17-node form
        }
        else   // Back
        {
            RM H = ABone(c.tb[3]); var wts = c.twts;
            Vector3 r0 = Dc390(c, A, H, wts, 0, new Vector3(p[17], -p[16], p[18])), r1 = Dc390(c, A, H, wts, 1, new Vector3(-p[17], -p[16], p[18]));
            Vector3 big = r1.x <= r0.x ? r0 : r1, small = r1.x <= r0.x ? r1 : r0;
            W[12] = H.P(new Vector3(big.z, big.y, big.x)); W[13] = H.P(new Vector3(small.z, small.y, small.x));
            W[0] = A[0].M1.P(c.tl[0]); W[1] = A[0].M3.P(c.tl[1]); W[3] = A[1].M1.P(c.tl[3]); W[4] = A[1].M3.P(c.tl[4]);
            for (int s = 0; s < 2; s++)   // db1b0: nodes 2 / 5 on the elbow, stretched toward the hand unless dc390 took over
            {
                float a = p[14], b = p[15], cc = p[13], v = A[s].q.z, L = A[s].L, w = wts[s];
                if (s == 0 ? v > 0f : v < 0f) cc *= 1f - Dv(Mathf.Abs(v), L);
                if (A[s].e > 0f && w < 1f) { float k = Dv(L + A[s].e, L), w1 = 1f - w; a = (A[s].e + a) * w1 + a * w; b = w1 * b * k + b * w; cc = w1 * cc * k + cc * w; }
                W[s == 0 ? 2 : 5] = A[s].M2.P(new Vector3(b, s == 0 ? -cc : cc, a));
            }
            RM S = ABone(c.tb[0]); Vector3 m = (W[0] + W[3] + W[12] + W[13]) * 0.25f, ml = S.L(m);   // node 6: never forward of Spine1 y = -p0
            W[6] = ml.y >= -p[0] ? S.P(new Vector3(ml.x, -p[0], ml.z)) : m;
            W[7] = Bn(c, 7); W[8] = Bn(c, 8); W[9] = Bn(c, 9); W[16] = Bn(c, 16);
            float yh, y5; RM h80, h100, h140, x80, x100, x140; Tracker(c.tb[2], out yh, out h80, out h100, out h140); Tracker(c.tb[0], out y5, out x80, out x100, out x140);
            float yd = Wrap(yh - y5);
            for (int s = 0; s < 2; s++)   // dbc20: nodes 10 / 11 beside the head, raised with the arm, in the head tracker's frame
            {
                float u = A[s].q.y, r = p[1], hh = p[2], ph = p[3] * Mathf.Deg2Rad;
                if (u > 0f) { float t = Mathf.Min(5f * u, 1f); r = Mathf.Lerp(p[1], 0.8f, t); ph = Mathf.Lerp(p[3] * Mathf.Deg2Rad, 60f * Mathf.Deg2Rad, t); hh = Mathf.Lerp(p[2], 1.2f, t); }
                var l = new Vector3(s == 0 ? r * Mathf.Cos(ph) + p[22] : -p[22] - r * Mathf.Cos(ph), hh, r * Mathf.Sin(ph) - p[0]);
                RM F = s == 0 ? h100 : h140; float sc = F.a.magnitude;
                if ((s == 0 ? yd > 0f : yd < 0f) && sc > 0f) { RM t = Rows(F.a / sc, F.b / sc, F.c / sc, Vector3.zero) * QY(-yd); F = Scaled(t, sc, F.o); }   // the head turned off the chest
                W[10 + s] = F.P(l);
            }
            float yp; RM p80, p100, p140; Tracker(c.tb[3], out yp, out p80, out p100, out p140);
            for (int s = 0; s < 2; s++)   // dc040: nodes 14 / 15 in the Hips tracker's yaw frame
            {
                float ang = p[6] * Mathf.Deg2Rad;
                W[14 + s] = p80.P(new Vector3(s == 0 ? p[4] * Mathf.Cos(ang) + p[17] : -p[17] - p[4] * Mathf.Cos(ang), p[5], p[4] * Mathf.Sin(ang) - p[16]));
            }
        }
        for (int k = 0; k < c.gw.Length; k++) c.gw[k] = Mx(W[k]);
        GenTris(c);
    }
    static Vector3 Bn(Coll c, int k) { return ABone(c.tn[k]).P(c.tl[k]); }   // db040: a bone-fixed node
    // de6e0: the low / high node pair of Front2 by the arm's elevation (side s, el its arm state +0x150)
    static void De6e0(float[] p, float el, int s, out Vector3 a, out Vector3 b)
    {
        Vector3 aLo, bLo, aHi, bHi;
        if (s == 0) { aLo = new Vector3(p[13], p[14], -p[12]); bLo = new Vector3(p[19], p[20], -p[18]); aHi = new Vector3(p[25], p[26], -p[24]); bHi = new Vector3(p[31], p[32], -p[30]); }
        else { aLo = new Vector3(p[16], p[17], -p[15]); bLo = new Vector3(p[22], p[23], -p[21]); aHi = new Vector3(p[28], p[29], -p[27]); bHi = new Vector3(p[34], p[35], -p[33]); }
        float th = el * Mathf.Rad2Deg;
        if (th > 30f) { a = aHi; b = bHi; return; }
        if (th < -30f) { a = aLo; b = bLo; return; }
        float t = (th + 30f) / 60f; a = Vector3.Lerp(aLo, aHi, t); b = Vector3.Lerp(bLo, bHi, t);
    }
    // dc390: Back node 12 / 13 start (p18, -p16, +-p17) in Hips-local, eased to the elbow and the hand; wts[s]: the side weight
    static Vector3 Dc390(Coll c, ArmS[] A, RM H, float[] wts, int s, Vector3 zyx)
    {
        var p = c.tp;
        float z = zyx.x, y = zyx.y, x = zyx.z, xs = H.L(A[s].Xw).x, f16 = 0f, f11 = 0.5f; wts[s] = 0f;
        float v = A[s].q.z; bool b7 = s == 0 ? v > 0f : v < 0f;
        if (!b7 && v != 0f) z = (Dv(Mathf.Abs(v), A[s].L) * 0.5f + 1f) * z;
        Vector3 e = H.L(A[s].M2.P(s == 0 ? new Vector3(p[15], -p[13], p[14]) : new Vector3(p[15], p[13], p[14]))); float ey = e.y;   // the elbow node, plain locals
        if (e.x < xs)
        {
            float y0 = y;
            if (ey < y0 + 0.1f)
            {
                float z0 = z, ez = e.z * 0.5f; b7 = s == 0 ? z0 < ez : ez < z0;
                if (!b7)
                {
                    b7 = s == 0 ? ez < 0f : ez > 0f; f16 = 1f;
                    if (b7 || ez == 0f) wts[s] = 1f;
                    else { f16 = 1f - Dv(Mathf.Abs(ez), Mathf.Abs(z0)); f11 = Dv(Mathf.Abs(ez), Mathf.Abs(z0)) * 0.5f + 0.5f; wts[s] = f16; }
                    float ezb = z0 * (1f - f11) + f11 * ez;
                    if (y0 <= ey) { float t = (ey - y0) / 0.1f, f12 = 1f - t; f16 *= f12; wts[s] = f16; z = z0 * t + f12 * ezb; }
                    else { z = ezb; y = (1f - f11) * ey + y0 * f11; }
                }
            }
            Vector3 Q = H.L(Mx(WP(c.tb[6 + 3 * s])) - p[13] * H.b); float qx = Q.x, qy = Q.y, qz = Q.z;   // the hand, p13 down the Hips y row
            if (qx < xs && qy < 0f)
            {
                float z1 = z, lim = s == 0 ? z1 + 0.1f : z1 - 0.1f; b7 = s == 0 ? lim < qz : qz < lim;
                if (!b7 && lim != qz)
                {
                    float f12 = -0.1f <= qy ? (qy + 0.1f) / 0.1f : 0f, y1 = y, f8 = qy <= y1 ? qy : y1;
                    b7 = s == 0 ? z1 < qz : qz < z1;
                    if (b7)
                    {
                        float f9 = Mathf.Abs(qz - z1) / 0.1f; if (f9 <= f12) f9 = f12;
                        float f15 = 1f - f9; if (f16 < f15) wts[s] = f15;
                        f16 = f15 * f8 + y1 * f9; x = f9 * x + f15 * qx;
                    }
                    else
                    {
                        if (f12 <= 0f) { wts[s] = 1f; return new Vector3(qz, f8, qx); }
                        if (wts[s] < f12) wts[s] = f12;
                        float f14 = 1f - f12; f16 = f14 * f8 + y1 * f12; z = f14 * qz + z1 * f12; x = f12 * x + f14 * qx;
                    }
                    y = f16;
                }
            }
        }
        return new Vector3(z, y, x);
    }
    // ec9d0: +0x254 = P+0x3c x the bind length (0 when the factor is < 0), +0x258 its square, +0x25c = that + min(length / 2,
    // 0.05) unless the particle is fixed (P+0x81) or its shape is < 1 with P+0x84 set (then FLT_MAX: no limits)
    static void GenQuery(Joint j)
    {
        float[] P; if (j.u.bones == null || !j.u.bones.TryGetValue(j.t.name, out P) || P.Length < 26) return;
        float L = j.len; j.gQ8 = P[6] >= 0f ? P[6] * L : 0f; j.gQc = j.gQ8 * j.gQ8; j.gQ10 = float.MaxValue;
        bool fixedP = P[22] != 0f;
        if (!fixedP && (P[2] >= 1f || P[25] == 0f)) j.gQ10 = j.gQ8 + Mathf.Min(L * 0.5f, 0.05f);
    }
    static Vector3 Nz(Vector3 v) { float m = v.magnitude; return m > 0f ? v / m : Vector3.zero; }   // cb500: zero stays zero
    // d99b0 / db040 / d9bc0 in Unity world. Unity is the arcade world with x mirrored (det -1), so every arcade cross product
    // changes sign: n = (v2 - v1) x e there is e x (v2 - v1) here, the frame's y = e x n there is n x e here (kept side +n)
    void GenFrame(Coll c, bool useSim)
    {
        for (int k = 0; k < c.gb.Length; k++)
        {
            var j = useSim && c.gj != null ? c.gj[k] : null; var r = useSim && j == null && c.gr != null ? c.gr[k] : null;   // r: a pinned root, aimed / rolled this step (M-1)
            var g = c.gb[k]; Matrix4x4 M = (j != null ? Matrix4x4.TRS(j.cur, j.frameW, WLossy(g)) : r != null ? Matrix4x4.TRS(r.rMoved ? r.rP : WP(g), r.frameW, WLossy(g)) : WM(g)) * Mc;
            c.gw[k] = M.MultiplyPoint3x4(c.gl[k]);
        }
        GenTris(c);
    }
    void GenTris(Coll c)   // d99b0 after the nodes: mesh AABB, each triangle's frame (d9bc0)
    {
        c.gmn = c.gmx = c.gw[0]; foreach (var w in c.gw) { c.gmn = Vector3.Min(c.gmn, w); c.gmx = Vector3.Max(c.gmx, w); }
        foreach (var T in c.gt)
        {
            Vector3 v0 = c.gw[T.v0], v1 = c.gw[T.v1], v2 = c.gw[T.v2];
            T.mn = Vector3.Min(v0, Vector3.Min(v1, v2)); T.mx = Vector3.Max(v0, Vector3.Max(v1, v2)); T.c = (v0 + v1 + v2) * 0.333333f;
            if (T.mvKey != stepCount) { T.cStep = T.mvKey < 0 ? T.c : T.cLast; T.mvKey = stepCount; }   // +0x54: centroid now - at the last build of the previous step
            T.cLast = T.c; T.mv = T.c - T.cStep;
            T.e = Nz(v1 - v0); T.n = Nz(Vector3.Cross(T.e, v2 - v1)); T.y = Vector3.Cross(T.n, T.e); T.o = v1; T.d = -Vector3.Dot(T.n, v0);
            T.a = Vector3.Dot(v0 - v1, T.e); T.b = Vector3.Dot(v2 - v1, T.e); T.h = Vector3.Dot(v2 - v1, T.y);
            T.valid = !(-0.01f < T.a || T.h < 0.01f);
        }
    }
    static Vector3 GLocal(GTri T, Vector3 p) { Vector3 q = p - T.o; return new Vector3(Vector3.Dot(q, T.e), Vector3.Dot(q, T.y), Vector3.Dot(q, T.n)); }
    static Vector3 GWorld(GTri T, Vector3 l) { return T.o + T.e * l.x + T.y * l.y + T.n * l.z; }
    static float GPlane(GTri T, Vector3 p) { return Vector3.Dot(T.n, p) + T.d; }
    static bool GBox(Vector3 p, Vector3 mn, Vector3 mx, float m)   // da050
    {
        if (m <= 0f) return true;
        return p.x >= mn.x - m && p.x <= mx.x + m && p.y >= mn.y - m && p.y <= mx.y + m && p.z >= mn.z - m && p.z <= mx.z + m;
    }
    static int GRegion(GTri T, float x, float y)   // da110: -1 inside the prism, 0..2 outside that edge, 3 none
    {
        const float e1 = 0.000390625f, e2 = 0.00256f; float a = T.a, b = T.b, h = T.h, s2; int k = -1;
        float s0 = y * -a;
        if (s0 < -e1) { if (T.nb[0] < 0) return 3; k = 0; }
        else if (s0 < e1) { if (a - e2 < x && x < e2) return -1; k = 0; }
        float s1 = b * y - h * x;
        if (s1 < -e1) { if (T.nb[1] < 0) return 3; }
        else if (s1 < e1)
        {
            float lo, hi; if (b >= 0f) { lo = -e2; hi = b + e2; } else { lo = b - e2; hi = e2; }
            if (!(x <= lo || x >= hi || y <= -e2 || y >= h + e2)) return -1;
        }
        else goto E2;
        if (k >= 0) return 3;
        k = 1;
    E2:
        s2 = (y - h) * (a - b) - (x - b) * -h;
        if (s2 >= e1) return k;
        if (s2 >= -e1) { float lo = Mathf.Min(a, b), hi = Mathf.Max(a, b); if (lo - e2 < x && x < hi + e2 && -e2 < y && y < h + e2) return -1; }
        else if (T.nb[2] < 0) return 3;
        return k < 0 ? 2 : 3;
    }
    static bool GAccept(Vector3 q, ref Vector3 X, Vector3 prev, float Qc, float Q10)   // the limits of da670 / da2f0
    {
        if (Q10 >= float.MaxValue) { X = q; return true; }
        if ((q - prev).sqrMagnitude <= Q10 * Q10 && (q - X).sqrMagnitude <= Mathf.Min(Qc, 0.0025000002f)) { X = q; return true; }
        return false;
    }
    static bool GEdge(Coll c, GTri T, ref Vector3 X, Vector3 prev, float Qc, float Q10, int e)   // da670: onto the edge line
    {
        Vector3 A = c.gw[e == 0 ? T.v0 : e == 1 ? T.v1 : T.v2], Bw = c.gw[e == 0 ? T.v1 : e == 1 ? T.v2 : T.v0];
        float len = (Bw - A).magnitude; Vector3 u = (Bw - A) / len; float t = Vector3.Dot(X - A, u);
        if (!(-0.00256f <= t && t <= len + 0.00256f)) return false;
        return GAccept(A + u * t, ref X, prev, Qc, Q10);
    }
    static bool GenHit(Coll c, ref Vector3 p, float Q8, float Qc, float Q10, Vector3 prev)   // dafb0 + da8b0
    {
        if (!GBox(p, c.gmn, c.gmx, Q8)) return false;
        float best = Q10 >= float.MaxValue ? float.MaxValue : Q8 * 1.7320504f * 0.5f;
        return GenHitR(c, ref p, Q8, Qc, Q10, prev, 0, c.gt.Length - 1, ref best);
    }
    // da8b0 over triangles t0..t1 from the start distance best; best is da8b0's *param_4, left at the nearest candidate
    // (e4600 hands mesh B's to mesh A)
    static bool GenHitR(Coll c, ref Vector3 p, float Q8, float Qc, float Q10, Vector3 prev, int t0, int t1, ref float best)
    {
        int cand = -1, kind = -2; Vector3 candL = Vector3.zero, candW = Vector3.zero; var G = c.gt;
        for (int i = t0; i <= t1; i++)
        {
            var T = G[i]; int r = 3;
            if (T.valid && GBox(p, T.mn, T.mx, Q8))
            {
                Vector3 L = GLocal(T, p); r = GRegion(T, L.x, L.y);
                if (r < 0) { if (Mathf.Abs(L.z) < best) { best = Mathf.Abs(L.z); kind = -1; candL = L; cand = i; } continue; }
            }
            if (r > 2) continue;
            int nbi = T.nb[r]; if (nbi < 0 || !(T.idx < G[nbi].idx)) continue;
            var N = G[nbi]; bool concave = Vector3.Dot(T.n, T.c - N.c) < 0f;
            Vector3 q = p;
            if (GPlane(T, p) < 0f || GPlane(N, p) < 0f)   // behind either face: a concave edge only, p over the neighbour
            {
                if (!concave) continue;
                bool ok = N.valid && GBox(p, N.mn, N.mx, Q8);
                if (ok) { Vector3 LN = GLocal(N, p); int rN = GRegion(N, LN.x, LN.y); ok = rN < 0 || (rN <= 2 && N.nb[rN] == T.idx); }
                if (!ok) continue;
                if (GEdge(c, T, ref q, prev, Qc, Q10, r) && (best >= float.MaxValue || (q - p).sqrMagnitude <= best * best)) { best = (q - p).magnitude; kind = r; candW = q; candL = GLocal(T, q); cand = i; }
            }
            else   // in front of both: a convex edge nearer than the best cancels the hit
            {
                if (concave) continue;
                if (GEdge(c, T, ref q, prev, Qc, Q10, r) && (best >= float.MaxValue || (q - p).sqrMagnitude <= best * best)) { best = (q - p).magnitude; cand = -1; }
            }
        }
        if (cand < 0) return false;
        Vector3 P = p;
        if (kind < 0) { if (!GFace(c, G[cand], ref P, candL, prev, Q8, Qc, Q10)) return false; }
        else { P = candW; ghLoc = candL; }   // da8b0: an edge hit records the pushed point in the triangle frame
        ghTri = cand;
        p = P; return true;
    }
    static bool GFace(Coll c, GTri T, ref Vector3 P, Vector3 L, Vector3 prev, float Q8, float Qc, float Q10)   // da2f0: one-sided
    {
        bool behind = GPlane(T, P) < 0f;
        Vector3 C = behind ? GWorld(T, new Vector3(L.x, L.y, 0f)) : P;
        bool edge = false;
        for (int e = 0; e < 3 && !edge; e++)
        {
            int j = T.nb[e]; if (j < 0) continue; var N = c.gt[j];
            if (GPlane(N, C) < 0f && Vector3.Dot(T.n, T.c - N.c) < 0f && N.valid && GBox(C, N.mn, N.mx, Q8))
            {
                Vector3 LN = GLocal(N, C);
                if (GRegion(N, LN.x, LN.y) < 0) { Vector3 q = C; if (GEdge(c, T, ref q, prev, Qc, Q10, e)) { C = q; edge = true; } }
            }
        }
        if (!edge && !behind) return false;
        ghLoc = edge ? L : new Vector3(L.x, L.y, 0f);   // da2f0: behind: the query point projected (z = 0); an edge push: the query point itself (d32c0 of param_2)
        return GAccept(C, ref P, prev, Qc, Q10);
    }

    // ---- cloth vertices: the vertex clearance pass and the -arcswinglog measure ----
    // Cloth vertex: >= 0.25 weight on the bones this component turns, clear of both thighs by 1 cm at bind (inner layers next
    // to the hip joint sit inside the thigh at bind by design and are left out).
    class Cloth { public SkinnedMeshRenderer r; public Transform[] bones; public int[] idx; public bool[] vis; public BoneWeight[] bw; public Vector3[] v; public Matrix4x4[] bp, M;
        public Matrix4x4[] MA;               // -arcswinglog: the skinning matrices of the animated pose (bind under the posed body)
        public Vector3[] pre; }  // -arcswinglog: this frame's skinned positions
    // the cloth vertices one bone carries (as SwingSim.SkirtClear's panel, per arcade bone): mesh, vertex, own weight, and
    // the mesh bones their skinning needs
    class Panel { public int[] m, v; public float[] own; public int[] self; public List<KeyValuePair<int, int[]>> need; }
    readonly List<Cloth> cloth = new List<Cloth>();
    readonly List<KeyValuePair<Joint, Panel>> panels = new List<KeyValuePair<Joint, Panel>>();
    const float ClearMinW = 0.25f;

    // Which cloth vertices can be seen from outside, at bind: the outward-facing ones (normal away from the hips axis) that
    // lie within VisMargin of the outermost cloth around the hips at their angle and height (48 x 32 bins over all cloth
    // meshes of the member). Linings (facing in) and layers covered by another (a skirt tier under the next, the skirt
    // under a coat) are hidden. The clear passes push only visible vertices out of the thighs, as the arcade does nothing
    // about the hidden ones: clearing every lining with the legs together took 60-70 deg and the skirts stood out wide.
    public static readonly bool VisOnly = ArcDance.Arg("-arcswingvis") != "0";   // -arcswingvis 0: every vertex (before)
    const float VisMargin = 0.02f; const int VbA = 48, VbH = 32;
    void MarkVisible()
    {
        int tot = 0, vis = 0;
        Vector3 c, up, x, z; HipFrame(out c, out up, out x, out z);
        var pos = new List<Vector3[]>(); var nrm = new List<Vector3[]>(); float h0 = float.MaxValue, h1 = float.MinValue;
        foreach (var C in cloth)
        {
            for (int b = 0; b < C.bones.Length; b++) C.M[b] = C.bones[b].localToWorldMatrix * C.bp[b];
            var ns = C.r.sharedMesh.normals; var P = new Vector3[C.v.Length]; var N = new Vector3[C.v.Length];
            foreach (int i in C.idx)
            {
                P[i] = SkinNow(C, i); var w = C.bw[i];
                Vector3 n = ns.Length > i ? ns[i] : Vector3.zero;
                N[i] = C.M[w.boneIndex0].MultiplyVector(n) * w.weight0 + C.M[w.boneIndex1].MultiplyVector(n) * w.weight1
                     + C.M[w.boneIndex2].MultiplyVector(n) * w.weight2 + C.M[w.boneIndex3].MultiplyVector(n) * w.weight3;
                float h = Vector3.Dot(P[i] - c, up); h0 = Mathf.Min(h0, h); h1 = Mathf.Max(h1, h);
            }
            pos.Add(P); nrm.Add(N); C.vis = new bool[C.v.Length];
        }
        if (h0 > h1) return;
        h0 -= 0.01f; h1 += 0.01f;
        var mx = new float[VbA * VbH]; for (int k = 0; k < mx.Length; k++) mx[k] = -1f;
        System.Func<Vector3, float, int> bin = (q, r) =>
        {
            Vector3 v = q - c; float h = Vector3.Dot(v, up); Vector3 hv = v - up * h;
            int hi = Mathf.Clamp(Mathf.FloorToInt((h - h0) / (h1 - h0) * VbH), 0, VbH - 1);
            float a = Mathf.Atan2(Vector3.Dot(hv, z), Vector3.Dot(hv, x)) / (2f * Mathf.PI) + 0.5f;
            return hi * VbA + Mathf.Clamp(Mathf.FloorToInt(a * VbA), 0, VbA - 1);
        };
        for (int mi = 0; mi < cloth.Count; mi++)
            foreach (int i in cloth[mi].idx)
            {
                Vector3 v = pos[mi][i] - c; Vector3 hv = v - up * Vector3.Dot(v, up); float r = hv.magnitude;
                int b = bin(pos[mi][i], r); if (r > mx[b]) mx[b] = r;
            }
        for (int mi = 0; mi < cloth.Count; mi++)
        {
            var C = cloth[mi];
            foreach (int i in C.idx)
            {
                tot++;
                Vector3 v = pos[mi][i] - c; Vector3 hv = v - up * Vector3.Dot(v, up); float r = hv.magnitude; if (r < 1e-4f) continue;
                int b = bin(pos[mi][i], r), hi = b / VbA, ai = b % VbA; float top = -1f;
                for (int d = -1; d <= 1; d++) top = Mathf.Max(top, mx[hi * VbA + (ai + d + VbA) % VbA]);
                bool outward = Vector3.Dot(nrm[mi][i], hv / r) > 0.1f;
                if (outward && r >= top - VisMargin) { C.vis[i] = true; vis++; }
            }
        }
        Debug.Log("[ARCSWING] member " + slotN + ": " + vis + " of " + tot + " cloth vertices visible from outside" + (VisOnly ? "" : " (not used: -arcswingvis 0)"));
    }

    void InitCloth(SkinnedMeshRenderer[] smrs)
    {
        var turned = joints.Where(j => j.child != null && !IsTorso(j)).ToList();   // the measure: the cloth below the chest, as before the capes swung
        var simT = new HashSet<Transform>(joints.Where(j => (j.sim || j.child != null) && !IsTorso(j)).Select(j => j.t));
        var thighs = legs.Where(c => c.name.EndsWith("thigh")).ToArray();
        foreach (var r in smrs)
        {
            if (!r.enabled || !r.gameObject.activeInHierarchy) continue;
            var on = r.bones.Select(b => simT.Contains(b)).ToArray();
            var m = r.sharedMesh; var bw = m.boneWeights; var vs = m.vertices; var bp = m.bindposes; var l = new List<int>();
            for (int i = 0; i < bw.Length; i++)
            {
                var w = bw[i];
                float wt = (on[w.boneIndex0] ? w.weight0 : 0f) + (on[w.boneIndex1] ? w.weight1 : 0f) + (on[w.boneIndex2] ? w.weight2 : 0f) + (on[w.boneIndex3] ? w.weight3 : 0f);
                if (wt < ClearMinW) continue;
                Vector3 p = Skin(r, bp, w, vs[i]);
                if (thighs.All(c => Dist(c, p) > 0.01f)) l.Add(i);
            }
            if (l.Count > 0) cloth.Add(new Cloth { r = r, bones = r.bones, idx = l.ToArray(), bw = bw, v = vs, bp = bp, M = new Matrix4x4[r.bones.Length] });
        }
        MarkVisible();
        foreach (var j in turned)
        {
            var pm = new List<int>(); var pv = new List<int>(); var po = new List<float>(); var ps = new List<int>(); var need = new Dictionary<int, HashSet<int>>();
            for (int mi = 0; mi < cloth.Count; mi++)
            {
                var C = cloth[mi]; int self = System.Array.IndexOf(C.bones, j.t); if (self < 0) continue;
                foreach (int i in C.idx)
                {
                    if (VisOnly && !C.vis[i]) continue;   // hidden layers may pass through the legs (MarkVisible)
                    var w = C.bw[i];
                    float o = (w.boneIndex0 == self ? w.weight0 : 0f) + (w.boneIndex1 == self ? w.weight1 : 0f) + (w.boneIndex2 == self ? w.weight2 : 0f) + (w.boneIndex3 == self ? w.weight3 : 0f);
                    if (o < ClearMinW) continue;
                    pm.Add(mi); pv.Add(i); po.Add(o); ps.Add(self);
                    HashSet<int> h; if (!need.TryGetValue(mi, out h)) need[mi] = h = new HashSet<int> { self };
                    h.Add(w.boneIndex0); h.Add(w.boneIndex1); h.Add(w.boneIndex2); h.Add(w.boneIndex3);
                }
            }
            if (pv.Count > 0)
                panels.Add(new KeyValuePair<Joint, Panel>(j, new Panel { m = pm.ToArray(), v = pv.ToArray(), own = po.ToArray(), self = ps.ToArray(),
                    need = need.Select(kv => new KeyValuePair<int, int[]>(kv.Key, kv.Value.ToArray())).ToList() }));
        }
        Debug.Log("[ARCSWING] member " + slotN + ": " + cloth.Sum(c => c.idx.Length) + " cloth vertices in " + string.Join(", ", cloth.Select(x => x.r.name + " " + x.idx.Length).ToArray())
            + "; " + panels.Count + " bones with a panel");
    }

    void HipFrame(out Vector3 c, out Vector3 up, out Vector3 x, out Vector3 z)
    {
        c = HipC; up = HipAxis; x = Vector3.ProjectOnPlane(hipR.position - hipL.position, up).normalized; z = Vector3.Cross(up, x);
    }
    // linear skinning with the matrices in C.M, in plain float math (the Vector3 / Matrix4x4 operators cost several calls
    // each under Mono; the measure's hot loop)
    static Vector3 SkinNow(Cloth C, int i)
    {
        var w = C.bw[i]; var v = C.v[i]; float x = 0f, y = 0f, z = 0f;
        Acc(ref C.M[w.boneIndex0], v, w.weight0, ref x, ref y, ref z);
        if (w.weight1 > 0f) Acc(ref C.M[w.boneIndex1], v, w.weight1, ref x, ref y, ref z);
        if (w.weight2 > 0f) Acc(ref C.M[w.boneIndex2], v, w.weight2, ref x, ref y, ref z);
        if (w.weight3 > 0f) Acc(ref C.M[w.boneIndex3], v, w.weight3, ref x, ref y, ref z);
        return new Vector3(x, y, z);
    }
    static void Acc(ref Matrix4x4 m, Vector3 v, float w, ref float x, ref float y, ref float z)
    {
        x += w * (m.m00 * v.x + m.m01 * v.y + m.m02 * v.z + m.m03);
        y += w * (m.m10 * v.x + m.m11 * v.y + m.m12 * v.z + m.m13);
        z += w * (m.m20 * v.x + m.m21 * v.y + m.m22 * v.z + m.m23);
    }
    static float PArg(string n, float d) { float v; return float.TryParse(ArcDance.Arg(n) ?? "", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) ? v : d; }
    // -arcswingdevlog (measure, test aid): per unit and chain depth, how far the drawn joints sit from their animated place
    // (bind under the posed body, after the root pre-passes): median / p99 / max over the played frames, printed once at the
    // end. The same measure as notes/arcade_truth/tools/truth_dev.py on the arcade traces (TRUTH.md "Truth envelope").
    static readonly bool DevLogOn = ArcDance.Arg("-arcswingdevlog") != null;
    readonly Dictionary<string, List<float>> devs = new Dictionary<string, List<float>>();
    void DevLog()
    {
        foreach (var j in joints)
        {
            if (!j.sim) continue;
            int d = 1; for (var a = j.up; a != null && a.sim; a = a.up) d++;
            string k = j.u.name + " d" + d; List<float> l; if (!devs.TryGetValue(k, out l)) devs[k] = l = new List<float>();
            l.Add(Vector3.Distance(j.arc ? j.disp : j.cur, j.anim));
        }
    }
    void DevPrint()
    {
        if (devs.Count == 0) return;
        var sb = new System.Text.StringBuilder();
        foreach (var kv in devs.OrderBy(x => x.Key, System.StringComparer.Ordinal))
        {
            var v = kv.Value; v.Sort(); int n = v.Count;
            sb.Append(string.Format(System.Globalization.CultureInfo.InvariantCulture, "\n  {0}: n={1} median {2:F1} cm p99 {3:F1} cm max {4:F1} cm", kv.Key, n, v[n / 2] * 100f, v[Mathf.Min(n - 1, 99 * n / 100)] * 100f, v[n - 1] * 100f));
        }
        Debug.Log("[ARCDEV] member " + slotN + ":" + sb); devs.Clear();
    }
    void OnDestroy()
    {
        if (DevLogOn) DevPrint();
    }

    void SnapAnim()
    {
        foreach (var C in cloth) { if (C.MA == null) C.MA = new Matrix4x4[C.bones.Length]; for (int b = 0; b < C.bones.Length; b++) C.MA[b] = WM(C.bones[b]) * C.bp[b]; }
        animValid = true;
    }
    bool animValid;
    static Vector3 SkinM(Matrix4x4[] M, BoneWeight w, Vector3 v)
    {
        float x = 0f, y = 0f, z = 0f;
        Acc(ref M[w.boneIndex0], v, w.weight0, ref x, ref y, ref z);
        if (w.weight1 > 0f) Acc(ref M[w.boneIndex1], v, w.weight1, ref x, ref y, ref z);
        if (w.weight2 > 0f) Acc(ref M[w.boneIndex2], v, w.weight2, ref x, ref y, ref z);
        if (w.weight3 > 0f) Acc(ref M[w.boneIndex3], v, w.weight3, ref x, ref y, ref z);
        return new Vector3(x, y, z);
    }

    // -arcswinglog: the measure (SKIRT_PANEL.md style: against the thigh mesh, not the physics capsule). A cloth vertex
    // clips when it is more than 0.5 cm inside the thigh's core: the fitted axis with, per sixth, the 25th percentile distance
    // of the thigh's own skin vertices (UpLeg / Leg skinned, no cloth weight), solid only where that skin exists: from the
    // skin's first measured sixth (ts0) down, no leg above it (above the hip joint is the hips and bloomers, not the leg; a
    // ball there counted cloth that wraps the top of the thigh). Logged per 0.5 s window: the worst frame's count and the
    // deepest vertex (mesh, depth, position down the thigh).
    // -arcswingdump <t>: once, at song time t, every cloth vertex near a thigh (x y z, mesh, clips 0/1, depth) into
    // -shotdir/swdump_<slot>.txt (physwork/tools/swplot.py).
    string traceName; float traceFrom; int lastSteps; bool torsoLogged;
    readonly System.Text.StringBuilder stage = new System.Text.StringBuilder(); Quaternion physLocal; Quaternion? lastPhys;
    bool Traced(Joint j) { return traceName != null && director.time >= traceFrom && director.time < traceFrom + 1f && (j.t.name == traceName || (j.child != null && j.child.t.name == traceName)); }
    void St(Joint j, string tag, Vector3 p) { if (Traced(j)) stage.Append(string.Format(System.Globalization.CultureInfo.InvariantCulture, " {0}.{1}={2:F3}", j.t.name.Substring(Mathf.Max(0, j.t.name.Length - 5)), tag, Vector3.Distance(p, j.prev))); }
    float nextLog; int logIn, logVin; float logDepth, logJump; string logWhere = "", jumpWhere = ""; bool logOn, dumped;
    readonly Dictionary<Joint, Quaternion> lastLocal = new Dictionary<Joint, Quaternion>();
    const float LogMin = 0.005f;
    static float CoreDepth(Capsule c, Vector3 p, out float t)
    {
        Vector3 A = c.A, AB = c.B - A;
        t = Vector3.Dot(p - A, AB) / Mathf.Max(AB.sqrMagnitude, 1e-9f);
        if (t < c.ts0) return -1f;
        float tc = Mathf.Min(t, 1f);
        return c.Core(tc) - Vector3.Distance(p, A + AB * tc);
    }

    void Log()
    {
        int cnt = 0, vcnt = 0; float dep = 0f; string where = "";
        var IC = System.Globalization.CultureInfo.InvariantCulture;
        float dumpAt; System.Text.StringBuilder dump = null;
        if (!dumped && float.TryParse(ArcDance.Arg("-arcswingdump") ?? "", System.Globalization.NumberStyles.Float, IC, out dumpAt) && director.time >= dumpAt) { dumped = true; dump = new System.Text.StringBuilder(); }
        var thighs = legs.Where(c => c.name.EndsWith("thigh")).ToArray(); var shins = legs.Where(c => c.name.EndsWith("shin")).ToArray();
        int svcnt = 0; float sinSum = 0f;   // svin: visible cloth inside a shin's core (F-15); sinw: inward move from the pose (cm, mean)
        Vector3 hc = Vector3.zero, hu = Vector3.up; bool hips = hipL != null && hipR != null && hipUp != null; if (hips) { hc = HipC; hu = HipAxis; }
        float spSum = 0f, spMax = 0f; int spN = 0; int crT = 0, crTR = 0, crB = 0, crBR = 0;
        foreach (var C in cloth)
        {
            for (int k = 0; k < C.bones.Length; k++) C.M[k] = C.bones[k].localToWorldMatrix * C.bp[k];
            if (C.pre == null) C.pre = new Vector3[C.v.Length];
            foreach (int i in C.idx)
            {
                var w = C.bw[i]; var v = C.v[i];
                C.pre[i] = C.M[w.boneIndex0].MultiplyPoint3x4(v) * w.weight0 + C.M[w.boneIndex1].MultiplyPoint3x4(v) * w.weight1
                          + C.M[w.boneIndex2].MultiplyPoint3x4(v) * w.weight2 + C.M[w.boneIndex3].MultiplyPoint3x4(v) * w.weight3;
            }
        }
        if (DetOn && animValid) Det(thighs, shins);
        foreach (var C in cloth)
        {
            foreach (int i in C.idx)
            {
                var w = C.bw[i]; var v = C.v[i]; Vector3 p = C.pre[i];
                if (hips && C.vis != null && C.vis[i])
                {
                    // splay: how far the drawn cloth stands out from the hips axis beyond the animated pose (the rigid outfit)
                    Vector3 pa = animValid && C.MA != null ? SkinM(C.MA, w, v) : C.pre[i];
                    Vector3 va = pa - hc, vp = p - hc;
                    float d = (vp - hu * Vector3.Dot(vp, hu)).magnitude - (va - hu * Vector3.Dot(va, hu)).magnitude;
                    if (d > 0f) { spSum += d; if (d > spMax) spMax = d; } else sinSum -= d;
                    spN++;
                    foreach (var c in shins) { float ts; if (CoreDepth(c, p, out ts) > LogMin) { svcnt++; break; } }
                }
                foreach (var c in thighs)
                {
                    float t, d = CoreDepth(c, p, out t);
                    if (dump != null && d > -0.03f) dump.AppendLine(string.Format(IC, "C {0:F4} {1:F4} {2:F4} {3} {4} {5:F4}", p.x, p.y, p.z, C.r.name, d > LogMin ? 1 : 0, d));
                    if (d <= LogMin) continue;
                    cnt++;
                    if (C.vis != null && C.vis[i])
                    {
                        vcnt++;
                        // against the real leg skin: the nearest kept skin vertex within 3 cm, inside its surface by more than 0.5 cm
                        bool top = t < c.ts0 + 0.5f * RealTop / Mathf.Max(1e-4f, (c.B - c.A).magnitude), real = RealIn(c, p);
                        if (top) { crT++; if (real) crTR++; } else { crB++; if (real) crBR++; }
                    }
                    if (d > dep) { dep = d; var wb = C.bw[i]; where = string.Format(IC, "{0} v{1} {2} {3:F2} down {4}", C.r.name, i, c.name, t, C.bones[wb.boneIndex0].name); }   // {4}: the vertex's main bone (step.md item 4)
                    break;
                }
            }
        }
        if (dump != null)
        {
            foreach (var c in thighs)
                if (c.surf != null)
                    foreach (var kv in c.surf)
                    {
                        var r = kv.Key; var m = r.sharedMesh;   // (dump only)
                        Vector3 q = Skin(r, m.bindposes, m.boneWeights[kv.Value], m.vertices[kv.Value]);
                        dump.AppendLine(string.Format(IC, "L {0:F4} {1:F4} {2:F4} 0 0 0", q.x, q.y, q.z));
                    }
            foreach (var j in joints)   // J <name> <deg from the animated direction> <clearance to each leg capsule, m>
            {
                if (!j.sim) continue;
                Vector3 R = RootPos(j);
                dump.AppendLine(string.Format(IC, "J {0} {1:F1} {2}", j.t.name, Vector3.Angle(j.cur - R, j.anim - j.up.t.position),
                    string.Join(" ", legs.Select(c => Dist(c, j.cur).ToString("F3", IC)).ToArray())));
            }
            var dir = Path.GetFullPath(ArcDance.Arg("-shotdir") ?? "shots"); Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "swdump_" + slotN + ".txt"), dump.ToString());
            Debug.Log("[ARCSWING] dump at " + director.time.ToString("F2", IC));
        }
        if (traceName != null && director.time >= traceFrom && director.time < traceFrom + 1f)   // -arcswingtrace <bone>,<t>: every frame
            foreach (var j in joints)
                if (j.t.name == traceName && j.sim)
                {
                    Quaternion q0; float d = lastLocal.TryGetValue(j.up, out q0) ? Quaternion.Angle(q0, j.up.t.localRotation) : -1f;
                    float dp = lastPhys.HasValue ? Quaternion.Angle(lastPhys.Value, physLocal) : -1f; lastPhys = physLocal;
                    Debug.Log(string.Format(IC, "[ARCSWINGTRACE] f={0} t={1:F4} dt={2:F4} steps={3} bone-turn={4:F1} phys-turn={10:F1} cur={5:F4},{6:F4},{7:F4} anim-dev={8:F1} legs={9} |{11}",
                        Time.frameCount, director.time, Time.deltaTime, lastSteps, d, j.cur.x, j.cur.y, j.cur.z,
                        Vector3.Angle(j.cur - RootPos(j), j.anim - j.up.anim), string.Join(" ", legs.Select(c => Dist(c, j.cur).ToString("F3", IC)).ToArray()), dp, stage));
                    stage.Length = 0;
                }
        foreach (var kv in panels)   // jump: the largest turn of a cloth bone from one frame to the next (its parent's frame)
        {
            Quaternion q; var j = kv.Key;
            if (lastLocal.TryGetValue(j, out q)) { float a = Quaternion.Angle(q, j.t.localRotation); if (a > logJump) { logJump = a; jumpWhere = j.t.name; } }
            lastLocal[j] = j.t.localRotation;
        }
        if (cnt > logIn) logIn = cnt;
        if (svcnt > logSvin) logSvin = svcnt; logSinw += spN > 0 ? sinSum / spN : 0f;
        if (vcnt > logVin) { logVin = vcnt; logCr = string.Format(IC, "{0}/{1},{2}/{3}", crT, crTR, crB, crBR); }
        if (dep > logDepth) { logDepth = dep; logWhere = where; }
        logSplay += spN > 0 ? spSum / spN : 0f; logWin++; if (spMax > logSmax) logSmax = spMax;
        foreach (var j in joints) { if (!j.sim || !j.torso) continue; float dv = Vector3.Distance(j.cur, j.anim); logTd += dv; logTn++; if (dv > logTmax) logTmax = dv;
            if (j.coll != null) for (int i = 0; i < j.coll.Length; i++) { if (j.coll[i].kind == 4) continue; Vector3 q = j.cur, sd = j.cside[i]; if (CollOne(j.coll[i], ref q, ref sd, j, j.callow[i]) && Vector3.Distance(q, j.cur) > 0.002f) logTin++; } }   // torso joints: tdev / tmax from the animated pose (cm), tin: still more than 2 mm inside a collider (shapes)
        if (director.time < nextLog - 0.5f - 1e-3f) nextLog = (float)director.time;   // a backward seek: log on from the new time (the window logs went silent until the old time)
        if (director.time < nextLog) return;
        nextLog = (float)director.time + 0.5f;
        // splay: mean over the window's frames of the visible cloth's mean outward move from the animated pose (cm), smax: the
        // largest one (cm). (inv / pjump / why / invwhy / legv / pjleg / pjat / pex measured the GPU push, removed 2026-11-24)
        if (LogArg) Debug.Log(string.Format(IC, "[ARCSWINGLOG] member {0} t={1:F2} in={2} vin={7} depth={3:F3} {4} jump={5:F1} {6} splay={8:F2} smax={9:F2} real={10} tdev={11:F2} tmax={12:F2} tin={13} svin={14} sinw={15:F2}",slotN, director.time, logIn, logDepth, logWhere, logJump, jumpWhere, logVin,
            logSplay / Mathf.Max(1, logWin) * 100f, logSmax * 100f, logCr, logTd / Mathf.Max(1, logTn) * 100f, logTmax * 100f, logTin, logSvin, logSinw / Mathf.Max(1, logWin) * 100f));
        logSvin = 0; logSinw = 0f;
        logTd = 0f; logTn = 0; logTmax = 0f; logTin = 0;
        logCr = "0/0,0/0";
        logIn = 0; logVin = 0; logDepth = 0f; logWhere = ""; logJump = 0f; jumpWhere = ""; logSplay = 0f; logWin = 0; logSmax = 0f;
    }
    // -arcswingdet (test aid, verify-all detector 2026-11-27, outfit_mesh_chest.md): every frame, the cloth as simulated
    // against the same cloth on the animated pose (SnapAnim: the rigid outfit) in the same run. Per 0.1 s window the worst
    // frame of each: visible cloth vertices inside a thigh core (phys - rigid), of those inside the real leg skin (phys -
    // rigid), inside a shin core (phys - rigid), cloth triangles turned over against the rigid one (normal dot < -0.5), and
    // triangles stretched (an edge > 1.8x) or crushed (< 0.35x) against the rigid one; then on the visible cloth only: cross =
    // vertices on the other side of a thigh axis than the rigid one (radial directions turned > 100 deg, within 2 core radii
    // of the axis: the cloth went through the leg), tin = triangles with the centroid or an edge midpoint inside a thigh core
    // (phys - rigid: the leg through a panel between its corners), flipv = visible triangles turned over, smax = the largest
    // edge ratio x10 (rigid edge >= 5 mm), strv = visible edges > 2.5x. A line only when one is above 0.
    // [ARCDET] member t dIn (inP/inR) dReal (rP/rR) dShin flip str cross tin flipv smax strv exp tun(skin) tear tearn fa fs fsa fn ja js tfa
    // (2026-11-28, REVIEW_FINDINGS_agentC sec. 1.4): fa = rigid area (mm2) of the visible triangles turned over (big panels
    // count more than ribbon / hem bits), fs / fsa = visible triangles both turned over and stretched or crushed (an edge
    // > 1.8x or < 0.35x) on the same triangle, count / area, fn = turned-over visible area with the centroid within 2 core
    // radii of a thigh axis (a fold at the leg), ja / js = the largest frame-over-frame rise of fa / strv in the window (a snag
    // or pop-through, not a slow plateau), tfa = the song time of the window's worst fa frame. Per mesh (for a song baseline
    // per unit): [ARCDETU] member t k:fa/fsa/strv/din ... (meshes with any above 0), the names once as [ARCDETN] member k name.
    static readonly bool DetOn = ArcDance.Arg("-arcswingdet") != null, DetExp = ArcDance.Arg("-arcswingdet") == "exp";   // exp (slow): only with -arcswingdet exp
    readonly Dictionary<Cloth, int[]> detTris = new Dictionary<Cloth, int[]>(); readonly Dictionary<Cloth, Vector3[]> detR = new Dictionary<Cloth, Vector3[]>();
    float detNext = -1f; int dIn, dInP, dInR, dReal, dRP, dRR, dShin, dFlip, dStr, dCross, dTin, dFlipV, dSmax, dStrV;
    int dFa, dFs, dFsa, dFn, dJa, dJs, prevFa = -1, prevStrV = -1; float dTfa; bool detNamed;
    readonly Dictionary<Cloth, int[]> detU = new Dictionary<Cloth, int[]>();   // per mesh: window max of fa, fsa, strv, din
    static bool DetNear(Capsule[] cs, Vector3 p)   // within 2 core radii of a thigh axis (below the skin start: not the hips)
    {
        foreach (var c in cs)
        {
            Vector3 A = c.A, AB = c.B - A; float t = Vector3.Dot(p - A, AB) / Mathf.Max(AB.sqrMagnitude, 1e-9f);
            if (t < c.ts0 || t > 1f) continue;
            if ((p - (A + AB * t)).magnitude < 2f * c.Core(t)) return true;
        }
        return false;
    }
    static bool DetCoreIn(Capsule[] cs, Vector3 p) { foreach (var c in cs) { float t; if (CoreDepth(c, p, out t) > LogMin) return true; } return false; }
    static bool DetCross(Capsule[] cs, Vector3 p, Vector3 q)   // p phys, q rigid: on the other side of a thigh axis
    {
        foreach (var c in cs)
        {
            Vector3 A = c.A, AB = c.B - A; float L2 = Mathf.Max(AB.sqrMagnitude, 1e-9f);
            float tp = Vector3.Dot(p - A, AB) / L2, tq = Vector3.Dot(q - A, AB) / L2;
            if (tp < c.ts0 || tp > 1f || tq < c.ts0 || tq > 1f) continue;
            Vector3 rp = p - (A + AB * tp), rq = q - (A + AB * tq); float r = c.Core(tp);
            if (rp.magnitude > 2f * r || rq.magnitude > 3f * r || rp.sqrMagnitude < 1e-10f || rq.sqrMagnitude < 1e-10f) continue;
            if (Vector3.Dot(rp.normalized, rq.normalized) < -0.17f) return true;
        }
        return false;
    }
    void Det(Capsule[] thighs, Capsule[] shins)
    {
        int inP = 0, inR = 0, rP = 0, rR = 0, sP = 0, sR = 0, flip = 0, str = 0, cross = 0, tiP = 0, tiR = 0, flipV = 0, smax = 0, strV = 0, tunP = 0, tunR = 0, tearMax = 0, tearN = 0;
        bool expo = DetExp && Time.frameCount % 3 == 0; dxP.Clear(); dxR.Clear();
        float fa = 0f, fsa = 0f, fn = 0f; int fs = 0;
        if (!detNamed) { detNamed = true; for (int k = 0; k < cloth.Count; k++) Debug.Log("[ARCDETN] " + slotN + " " + k + " " + (cloth[k].r != null ? cloth[k].r.name : "?")); }
        foreach (var C in cloth)
        {
            float uFa = 0f, uFsa = 0f; int uStr = 0, uInP = 0, uInR = 0;
            int[] tr; Vector3[] R;
            if (!detTris.TryGetValue(C, out tr))
            {
                var inI = new bool[C.v.Length]; foreach (int i in C.idx) inI[i] = true;
                var all = C.r.sharedMesh.triangles; var l = new List<int>();
                for (int k = 0; k + 2 < all.Length; k += 3) if (inI[all[k]] && inI[all[k + 1]] && inI[all[k + 2]]) { l.Add(all[k]); l.Add(all[k + 1]); l.Add(all[k + 2]); }
                detTris[C] = tr = l.ToArray(); detR[C] = new Vector3[C.v.Length];
            }
            R = detR[C];
            foreach (int i in C.idx) R[i] = SkinM(C.MA, C.bw[i], C.v[i]);
            foreach (int i in C.idx)
            {
                if (C.vis == null || !C.vis[i]) continue;
                Vector3 p = C.pre[i], q = R[i];
                foreach (var c in thighs) { float t; if (CoreDepth(c, p, out t) > LogMin) { inP++; uInP++; if (RealIn(c, p)) rP++; break; } }
                foreach (var c in thighs) { float t; if (CoreDepth(c, q, out t) > LogMin) { inR++; uInR++; if (RealIn(c, q)) rR++; break; } }
                foreach (var c in shins) { float t; if (CoreDepth(c, p, out t) > LogMin) { sP++; break; } }
                foreach (var c in shins) { float t; if (CoreDepth(c, q, out t) > LogMin) { sR++; break; } }
                if (DetCross(thighs, p, q)) cross++;
                if (DetSkin(thighs, p)) tunP++;
                if (DetSkin(thighs, q)) tunR++;
            }
            int[] pr; if (!detPair.TryGetValue(C, out pr)) detPair[C] = pr = DetPairs(C);
            for (int k = 0; k + 1 < pr.Length; k += 2)
            {
                float g = (C.pre[pr[k]] - C.pre[pr[k + 1]]).magnitude - (R[pr[k]] - R[pr[k + 1]]).magnitude;
                int mm = Mathf.RoundToInt(g * 1000f); if (mm > tearMax) tearMax = mm; if (mm > 5) tearN++;
            }
            var P = C.pre;
            for (int k = 0; k < tr.Length; k += 3)
            {
                int a = tr[k], b = tr[k + 1], e = tr[k + 2];
                Vector3 nP = Vector3.Cross(P[b] - P[a], P[e] - P[a]), nR = Vector3.Cross(R[b] - R[a], R[e] - R[a]);
                float mP = nP.magnitude, mR = nR.magnitude;
                if (mR < 1e-8f) continue;
                bool vis = C.vis != null && C.vis[a] && C.vis[b] && C.vis[e];
                bool fl = mP > 1e-9f && Vector3.Dot(nP, nR) < -0.5f * mP * mR;
                if (fl) { flip++; if (vis) flipV++; }
                bool st = false;
                for (int s = 0; s < 3; s++)
                {
                    int u = tr[k + s], w = tr[k + (s + 1) % 3]; float lr = (R[u] - R[w]).magnitude; if (lr < 0.002f) continue;
                    float x = (P[u] - P[w]).magnitude / lr; if (x > 1.8f || x < 0.35f) st = true;
                    if (vis && lr >= 0.005f) { int x10 = Mathf.RoundToInt(x * 10f); if (x10 > smax) smax = x10; if (x > 2.5f) { strV++; uStr++; } }
                }
                if (st) str++;
                if (fl && vis)
                {
                    float ar = 0.5e6f * mR; fa += ar; uFa += ar;
                    if (st) { fs++; fsa += ar; uFsa += ar; }
                    if (DetNear(thighs, (P[a] + P[b] + P[e]) / 3f)) fn += ar;
                }
                if (!vis) continue;
                if (expo) { dxP.Add(P[a]); dxP.Add(P[b]); dxP.Add(P[e]); dxR.Add(R[a]); dxR.Add(R[b]); dxR.Add(R[e]); }
                Vector3 cP = (P[a] + P[b] + P[e]) / 3f, cR = (R[a] + R[b] + R[e]) / 3f;
                if (DetCoreIn(thighs, cP) || DetCoreIn(thighs, (P[a] + P[b]) * 0.5f) || DetCoreIn(thighs, (P[b] + P[e]) * 0.5f) || DetCoreIn(thighs, (P[e] + P[a]) * 0.5f)) tiP++;
                if (DetCoreIn(thighs, cR) || DetCoreIn(thighs, (R[a] + R[b]) * 0.5f) || DetCoreIn(thighs, (R[b] + R[e]) * 0.5f) || DetCoreIn(thighs, (R[e] + R[a]) * 0.5f)) tiR++;
            }
            int[] um; if (!detU.TryGetValue(C, out um)) detU[C] = um = new int[4];
            um[0] = Mathf.Max(um[0], Mathf.RoundToInt(uFa)); um[1] = Mathf.Max(um[1], Mathf.RoundToInt(uFsa)); um[2] = Mathf.Max(um[2], uStr); um[3] = Mathf.Max(um[3], uInP - uInR);
        }
        int iFa = Mathf.RoundToInt(fa);
        if (iFa > dFa) { dFa = iFa; dTfa = (float)director.time; }
        if (fs > dFs) dFs = fs; int iFsa = Mathf.RoundToInt(fsa); if (iFsa > dFsa) dFsa = iFsa; int iFn = Mathf.RoundToInt(fn); if (iFn > dFn) dFn = iFn;
        if (prevFa >= 0 && iFa - prevFa > dJa) dJa = iFa - prevFa; if (prevStrV >= 0 && strV - prevStrV > dJs) dJs = strV - prevStrV;
        prevFa = iFa; prevStrV = strV;
        if (inP - inR > dIn) { dIn = inP - inR; dInP = inP; dInR = inR; }
        if (rP - rR > dReal) { dReal = rP - rR; dRP = rP; dRR = rR; }
        if (sP - sR > dShin) dShin = sP - sR;
        if (flip > dFlip) dFlip = flip; if (str > dStr) dStr = str;
        if (cross > dCross) dCross = cross; if (tiP - tiR > dTin) dTin = tiP - tiR; if (flipV > dFlipV) dFlipV = flipV; if (smax > dSmax) dSmax = smax; if (strV > dStrV) dStrV = strV;
        if (expo) { int x = DetExpose(thighs); if (x > dExp) dExp = x; }
        if (tunP - tunR > dTun) dTun = tunP - tunR; if (tearMax > dTear) dTear = tearMax; if (tearN > dTearN) dTearN = tearN;
        float now = (float)director.time;
        if (detNext < 0f || now < detNext - 0.1f - 1e-3f) detNext = now + 0.1f;   // (also after a backward seek)
        if (now < detNext) return;
        detNext = now + 0.1f;
        if (dIn > 0 || dReal > 0 || dShin > 0 || dFlip > 0 || dStr > 0 || dCross > 0 || dTin > 0 || dSmax > 25 || dExp > 0 || dTun > 0 || dTear > 5)
        {
            Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[ARCDET] {0} {1:F2} {2} ({3}/{4}) {5} ({6}/{7}) {8} {9} {10} {11} {12} {13} {14} {15} {16} {17} {18} {19} {20} {21} {22} {23} {24} {25} {26:F3}", slotN, now, dIn, dInP, dInR, dReal, dRP, dRR, dShin, dFlip, dStr, dCross, dTin, dFlipV, dSmax, dStrV, dExp, dTun, dTear, dTearN, dFa, dFs, dFsa, dFn, dJa, dJs, dTfa));
            var sb = new System.Text.StringBuilder();
            for (int k = 0; k < cloth.Count; k++) { int[] um; if (detU.TryGetValue(cloth[k], out um) && (um[0] > 0 || um[1] > 0 || um[2] > 0 || um[3] > 0)) sb.Append(' ').Append(k).Append(':').Append(um[0]).Append('/').Append(um[1]).Append('/').Append(um[2]).Append('/').Append(um[3]); }
            if (sb.Length > 0) Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[ARCDETU] {0} {1:F2}{2}", slotN, now, sb));
        }
        foreach (var um in detU.Values) System.Array.Clear(um, 0, 4);
        dIn = dInP = dInR = dReal = dRP = dRR = dShin = dFlip = dStr = dCross = dTin = dFlipV = dSmax = dStrV = dExp = dTun = dTear = dTearN = 0;
        dFa = dFs = dFsa = dFn = dJa = dJs = 0; dTfa = 0f;
    }
    // skin (logged as "tun"): visible cloth vertices inside the real thigh skin anywhere on the thigh (RealIn, not only in the
    // core), phys - rigid. (A first "tun" = cloth paths through the core between frames was 0 on all calibration members.)
    // tear / tearn: seam pairs (visible cloth vertices at the same bind position, < 0.1 mm, in one mesh) pulled apart beyond
    // the rigid pose: the largest gap growth (mm) and the pairs > 5 mm (a slit opening along a seam)
    int dTun, dTear, dTearN; readonly Dictionary<Cloth, int[]> detPair = new Dictionary<Cloth, int[]>();
    bool DetSkin(Capsule[] cs, Vector3 p)
    {
        foreach (var c in cs)
        {
            Vector3 A = c.A, AB = c.B - A; float t = Vector3.Dot(p - A, AB) / Mathf.Max(AB.sqrMagnitude, 1e-9f);
            if (t < c.ts0 || t > 1f) continue;
            if ((p - (A + AB * t)).magnitude > 2f * c.Core(t)) continue;
            if (RealIn(c, p)) return true;
        }
        return false;
    }
    static int[] DetPairs(Cloth C)
    {
        var map = new Dictionary<Vector3Int, List<int>>(); var l = new List<int>();
        foreach (int i in C.idx)
        {
            if (C.vis == null || !C.vis[i]) continue;
            var v = C.v[i]; var key = new Vector3Int(Mathf.RoundToInt(v.x * 10000f), Mathf.RoundToInt(v.y * 10000f), Mathf.RoundToInt(v.z * 10000f));
            List<int> s; if (!map.TryGetValue(key, out s)) map[key] = s = new List<int>();
            foreach (int j in s) { l.Add(j); l.Add(i); }
            s.Add(i);
        }
        return l.ToArray();
    }
    // exp: thigh skin samples (about 80 per thigh, on the thigh below the hip) that the visible cloth covers in the rigid pose
    // but not as simulated, looking out along the body's front / back / left / right (only where the skin faces that way):
    // the leg showing through where the outfit covers it (a leg through a panel or frill, a slit). Every 3rd frame.
    int dExp; readonly List<Vector3> dxP = new List<Vector3>(), dxR = new List<Vector3>(); readonly Vector3[] dxD = new Vector3[4];
    int DetExpose(Capsule[] thighs)
    {
        if (thighs.Length < 2 || dxR.Count == 0) return 0;
        Vector3 side = thighs[0].A - thighs[1].A; side.y = 0f; if (side.sqrMagnitude < 1e-8f) return 0;
        side.Normalize(); Vector3 front = Vector3.Cross(Vector3.up, side).normalized;
        dxD[0] = front; dxD[1] = -front; dxD[2] = side; dxD[3] = -side;
        int exp = 0;
        foreach (var c in thighs)
        {
            Vector3[] P, N; if (!SurfGet(c, out P, out N)) continue;
            Vector3 A = c.A, AB = c.B - A; float L2 = Mathf.Max(AB.sqrMagnitude, 1e-9f); int step = Mathf.Max(1, P.Length / 80);
            for (int k = 0; k < P.Length; k += step)
            {
                float t = Vector3.Dot(P[k] - A, AB) / L2; if (t < c.ts0 || t > 1f) continue;
                foreach (var d in dxD)
                {
                    if (Vector3.Dot(N[k], d) < 0.3f) continue;
                    Vector3 o = P[k] + d * 0.003f;
                    if (DetRay(dxR, o, d) && !DetRay(dxP, o, d)) exp++;
                }
            }
        }
        return exp;
    }
    static bool DetRay(List<Vector3> T, Vector3 o, Vector3 d)   // Moller-Trumbore, both sides, hit within 0.5 m
    {
        for (int i = 0; i + 2 < T.Count; i += 3)
        {
            Vector3 e1 = T[i + 1] - T[i], e2 = T[i + 2] - T[i], h = Vector3.Cross(d, e2); float a = Vector3.Dot(e1, h);
            if (a > -1e-9f && a < 1e-9f) continue;
            float f = 1f / a; Vector3 s = o - T[i]; float u = f * Vector3.Dot(s, h); if (u < 0f || u > 1f) continue;
            Vector3 q = Vector3.Cross(s, e1); float v = f * Vector3.Dot(d, q); if (v < 0f || u + v > 1f) continue;
            float tt = f * Vector3.Dot(e2, q); if (tt > 0f && tt < 0.5f) return true;
        }
        return false;
    }
    // real=: the worst frame's visible hits split into top (above the thigh's solid start + the push's top soft end) and
    // below, each as hits/hits inside the real leg skin (RealIn)
    string logCr = "0/0,0/0";
    readonly Dictionary<Capsule, Vector3[]> surfP = new Dictionary<Capsule, Vector3[]>(), surfN = new Dictionary<Capsule, Vector3[]>(); int surfFrame = -1;
    bool RealIn(Capsule c, Vector3 p)
    {
        Vector3[] P, N; if (!SurfGet(c, out P, out N)) return false;
        int best = -1; float bd = 0.03f * 0.03f;
        for (int k = 0; k < P.Length; k++) { float d = (P[k] - p).sqrMagnitude; if (d < bd) { bd = d; best = k; } }
        return best >= 0 && Vector3.Dot(p - P[best], N[best]) < -LogMin;
    }
    // the thigh's kept skin vertices and normals this frame (cached per frame)
    bool SurfGet(Capsule c, out Vector3[] P, out Vector3[] N)
    {
        P = N = null;
        if (c.surf == null || c.surf.Length == 0) return false;
        if (surfFrame != Time.frameCount) { surfFrame = Time.frameCount; surfP.Clear(); surfN.Clear(); }
        if (!surfP.TryGetValue(c, out P))
        {
            P = new Vector3[c.surf.Length]; N = new Vector3[c.surf.Length];
            for (int k = 0; k < c.surf.Length; k++)
            {
                var r = c.surf[k].Key; int i = c.surf[k].Value; var m = r.sharedMesh; var w = SurfBW(m)[i]; var bp = SurfBP(m);
                Vector3 v = SurfV(m)[i], n = SurfN(m)[i];
                P[k] = Skin(r, bp, w, v);
                Vector3 nn = Vector3.zero;
                if (w.weight0 > 0f) nn += (r.bones[w.boneIndex0].localToWorldMatrix * bp[w.boneIndex0]).MultiplyVector(n) * w.weight0;
                if (w.weight1 > 0f) nn += (r.bones[w.boneIndex1].localToWorldMatrix * bp[w.boneIndex1]).MultiplyVector(n) * w.weight1;
                if (w.weight2 > 0f) nn += (r.bones[w.boneIndex2].localToWorldMatrix * bp[w.boneIndex2]).MultiplyVector(n) * w.weight2;
                if (w.weight3 > 0f) nn += (r.bones[w.boneIndex3].localToWorldMatrix * bp[w.boneIndex3]).MultiplyVector(n) * w.weight3;
                N[k] = nn.normalized;
            }
            surfP[c] = P; surfN[c] = N;
        }
        else N = surfN[c];
        return true;
    }
    // the mesh arrays RealIn reads, once per mesh
    readonly Dictionary<Mesh, object[]> meshCache = new Dictionary<Mesh, object[]>();
    object[] MeshArr(Mesh m) { object[] a; if (!meshCache.TryGetValue(m, out a)) meshCache[m] = a = new object[] { m.boneWeights, m.bindposes, m.vertices, m.normals }; return a; }
    BoneWeight[] SurfBW(Mesh m) { return (BoneWeight[])MeshArr(m)[0]; }
    Matrix4x4[] SurfBP(Mesh m) { return (Matrix4x4[])MeshArr(m)[1]; }
    Vector3[] SurfV(Mesh m) { return (Vector3[])MeshArr(m)[2]; }
    Vector3[] SurfN(Mesh m) { return (Vector3[])MeshArr(m)[3]; }
    const float RealTop = 0.03f;   // real=: the top band (the soft top end of the removed GPU push, kept so real= reads as before)
    float logTd, logTmax; int logTn, logTin;
    float logSplay, logSmax, logSinw; int logWin, logSvin;
}

// Test aid (ARC_PHYSICS.md): -arcswingshots t1,t2,... renders each member wearing an arcade outfit alone, waist to knees, from
// the front, her left, her back and her right (2.6 m away, 512 x 512 each; -arcswingshotsupper 1: shoulders and arms from 1.5 m)
// at those song times into -shotdir as sw_<slot>_<time>_<view>.png, then quits after the last one.
[DefaultExecutionOrder(3100)]
public class ArcSwingShots : MonoBehaviour
{
    PlayableDirector director; readonly List<float> times = new List<float>(); bool busy;
    // -arcswingshotsall 1: every member (SIFAS suits, the song-hd girls), not only those in an arcade outfit
    static readonly bool All = ArcDance.Arg("-arcswingshotsall") == "1";
    static readonly bool Upper = ArcDance.Arg("-arcswingshotsupper") == "1", HeadShot = ArcDance.Arg("-arcswingshotsupper") == "head";
    // -arcswingshotsupper face (test aid, head accessories): the head alone, framed in the SIFAS head's own frame (face = head z,
    // up = head -x), 0.75 m away at 30 deg: front, her left 3/4 (45 deg), her left, back, her right 3/4, her right
    static readonly bool FaceShot = ArcDance.Arg("-arcswingshotsupper") == "face", PrintShot = ArcDance.Arg("-arcswingshotsprint") == "1";
    readonly Dictionary<int, Transform> others = new Dictionary<int, Transform>();
    readonly Dictionary<int, Transform> roots = new Dictionary<int, Transform>();

    public static void Attach(GameObject host, PlayableDirector director, Dictionary<int, Transform> memberRoots, Dictionary<int, int> memberIds)
    {
        var a = ArcDance.Arg("-arcswingshots"); if (string.IsNullOrEmpty(a)) return;
        var ch = ArcHd.OutfitChoices(); var c = host.AddComponent<ArcSwingShots>(); c.director = director;
        foreach (var s in a.Split(',')) { float t; if (float.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out t)) c.times.Add(t); }
        c.times.Sort();
        foreach (var kv in memberRoots) { int id; if (memberIds.TryGetValue(kv.Key, out id) && (ch.ContainsKey(id) || All)) c.roots[kv.Key] = kv.Value; else c.others[kv.Key] = kv.Value; }
    }

    void LateUpdate()
    {
        if (busy || director == null || times.Count == 0 || director.time < times[0]) return;
        busy = true; StartCoroutine(Shoot());
    }

    // -arcswingshotsdepth 1 (TEST, wdg 12-08, with -arcswingshotsprint 1): per print view also the drawn view depth (m, RFloat,
    // 512 x 512, rows bottom up) of the SIFAS face (CombineFace) alone and of the print alone: <shot>_dface.bin / _dprint.bin;
    // the print's depth only where its texture is drawn (alpha > 0, star 12-08)
    static readonly bool DepthShot = ArcDance.Arg("-arcswingshotsdepth") == "1";
    static void PrintDepth(Camera cam, Transform member, string dir, string stem)
    {
        var sh = Resources.Load<Shader>("Shaders/PrintDepthTest"); if (sh == null) { Debug.LogError("[ARCSWINGSHOT] no PrintDepthTest shader"); return; }
        const int W = 512; var drt = RenderTexture.GetTemporary(W, W, 24, RenderTextureFormat.RFloat);
        var keepRt = cam.targetTexture; var keepFlags = cam.clearFlags; var keepBg = cam.backgroundColor;
        cam.targetTexture = drt; cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = Color.clear;
        var rs = member.GetComponentsInChildren<Renderer>(true).Where(r => r.enabled).ToArray();
        foreach (var part in new[] { "face", "print" })
        {
            foreach (var r in rs) r.enabled = part == "face" ? r.name == "CombineFace" : r.name.IndexOf("face_print", System.StringComparison.OrdinalIgnoreCase) >= 0;
            Shader.SetGlobalFloat("_PrintDepthClip", part == "print" ? 1f : 0f);   // the print: its drawn texels only (alpha > 0)
            cam.RenderWithShader(sh, "");
            var prev = RenderTexture.active; RenderTexture.active = drt;
            var t = new Texture2D(W, W, TextureFormat.RFloat, false); t.ReadPixels(new Rect(0, 0, W, W), 0, 0); t.Apply();
            RenderTexture.active = prev;
            File.WriteAllBytes(Path.Combine(dir, stem + "_d" + part + ".bin"), t.GetRawTextureData()); Destroy(t);
        }
        foreach (var r in rs) r.enabled = true;
        Shader.SetGlobalFloat("_PrintDepthClip", 0f);
        cam.targetTexture = keepRt; cam.clearFlags = keepFlags; cam.backgroundColor = keepBg; RenderTexture.ReleaseTemporary(drt);
    }

    System.Collections.IEnumerator Shoot()
    {
        yield return new WaitForEndOfFrame();
        float at = times[0]; times.RemoveAt(0);
        if (ArcDance.Arg("-arcswingkneelog") == "1") foreach (var s in FindObjectsOfType<ArcSwing>()) s.KneeLog(at);
        const int W = 512;
        var main = Camera.main; var dir = Path.GetFullPath(ArcDance.Arg("-shotdir") ?? "shots"); Directory.CreateDirectory(dir);
        var rt = RenderTexture.GetTemporary(W, W, 24, RenderTextureFormat.ARGB32);
        var go = new GameObject("SwingShotCam"); var cam = go.AddComponent<Camera>(); cam.enabled = false;
        if (main != null) cam.CopyFrom(main);
        cam.targetTexture = rt; cam.fieldOfView = 30f; cam.nearClipPlane = 0.05f; cam.farClipPlane = 50f;
        cam.cullingMask |= 1 << PortCulling.InvisibleLayer;
        var all = roots.Concat(others).ToDictionary(k => k.Key, k => k.Value.GetComponentsInChildren<Renderer>(true).Where(r => r.enabled).ToArray());   // everyone else hidden
        foreach (var kv in roots)
        {
            var bones = kv.Value.GetComponentsInChildren<Transform>(true);
            var hips = bones.FirstOrDefault(x => x.name == "Hips" && x.parent != null && x.parent.name == "Hips_Position") ?? bones.FirstOrDefault(x => x.name == "Hips");
            var lu = bones.FirstOrDefault(x => x.name == "LeftUpLeg"); var ru = bones.FirstOrDefault(x => x.name == "RightUpLeg");
            var ll = bones.FirstOrDefault(x => x.name == "LeftLeg"); var rl = bones.FirstOrDefault(x => x.name == "RightLeg");
            if (hips == null || lu == null || ru == null) continue;
            foreach (var o in all) if (o.Key != kv.Key) foreach (var r in o.Value) r.enabled = false;
            var c = ll != null && rl != null ? (lu.position + ru.position + ll.position + rl.position) * 0.25f : hips.position + Vector3.down * 0.2f;
            if (Upper)   // -arcswingshotsupper 1 (test aid): shoulders and arms instead of waist to knees
            {
                var la = bones.FirstOrDefault(x => x.name == "LeftArm"); var ra = bones.FirstOrDefault(x => x.name == "RightArm");
                if (la != null && ra != null) c = (la.position + ra.position) * 0.5f + Vector3.down * 0.08f;
            }
            if (HeadShot)   // -arcswingshotsupper head (test aid): head and hair down to the chest (hair-borne pieces, ArcHd.HairBorneAttach)
            {
                var hd = hips.GetComponentsInChildren<Transform>(true).FirstOrDefault(x => x.name == "Head"); var sp = bones.FirstOrDefault(x => x.name == "Spine2");
                if (hd != null) c = sp != null ? (hd.position * 2f + sp.position) / 3f : hd.position;
            }
            var front = Vector3.Cross(Vector3.up, lu.position - ru.position); front.y = 0; if (front.sqrMagnitude < 1e-6f) front = Vector3.back;
            front.Normalize();
            if (FaceShot)
            {
                var hd = hips.GetComponentsInChildren<Transform>(true).FirstOrDefault(x => x.name == "Head");
                if (hd != null)
                {
                    Vector3 f = hd.rotation * Vector3.forward, up = -(hd.rotation * Vector3.right);
                    var hc = hd.position + up * 0.09f + f * 0.01f;   // about the middle of the head (skull, hair)
                    var side = Vector3.Cross(f, up);   // her left
                    var fv = new[] { new KeyValuePair<string, Vector3>("front", f), new KeyValuePair<string, Vector3>("l34", (f + side).normalized),
                                     new KeyValuePair<string, Vector3>("left", side), new KeyValuePair<string, Vector3>("back", -f),
                                     new KeyValuePair<string, Vector3>("r34", (f - side).normalized), new KeyValuePair<string, Vector3>("right", -side) };
                    float dist = 0.75f; var aim = hc;
                    if (PrintShot)   // -arcswingshotsprint 1 (test aid, d116 face prints): 0.2 m from the print, along the head front,
                    {                // radially through the print and between the two (about 0.2 mm per pixel)
                        var pr = kv.Value.GetComponentsInChildren<Renderer>(true).FirstOrDefault(r => r.name.IndexOf("face_print", System.StringComparison.OrdinalIgnoreCase) >= 0);
                        if (pr == null) { foreach (var o in all) foreach (var r in o.Value) r.enabled = true; continue; }
                        aim = pr.bounds.center; var rad = (aim - hc).normalized; dist = 0.2f;
                        fv = new[] { new KeyValuePair<string, Vector3>("pf", f), new KeyValuePair<string, Vector3>("pm", (f + rad).normalized), new KeyValuePair<string, Vector3>("pr", rad) };
                    }
                    foreach (var v in fv)
                    {
                        go.transform.position = aim + v.Value * dist; go.transform.LookAt(aim, up);
                        cam.Render();
                        var prev0 = RenderTexture.active; RenderTexture.active = rt;
                        var tex0 = new Texture2D(W, W, TextureFormat.RGB24, false); tex0.ReadPixels(new Rect(0, 0, W, W), 0, 0); tex0.Apply();
                        RenderTexture.active = prev0;
                        File.WriteAllBytes(Path.Combine(dir, string.Format(System.Globalization.CultureInfo.InvariantCulture, "sw_{0}_{1:F2}_{2}.png", kv.Key, at, v.Key)), tex0.EncodeToPNG());
                        Destroy(tex0);
                        if (PrintShot && DepthShot) PrintDepth(cam, kv.Value, dir, string.Format(System.Globalization.CultureInfo.InvariantCulture, "sw_{0}_{1:F2}_{2}", kv.Key, at, v.Key));
                    }
                }
                foreach (var o in all) foreach (var r in o.Value) r.enabled = true;
                continue;
            }
            var views = new[] { new KeyValuePair<string, Vector3>("front", front), new KeyValuePair<string, Vector3>("left", Vector3.Cross(Vector3.up, front)),
                                new KeyValuePair<string, Vector3>("back", -front), new KeyValuePair<string, Vector3>("right", -Vector3.Cross(Vector3.up, front)) };
            foreach (var v in views)
            {
                go.transform.position = c + v.Value * (HeadShot ? 1.4f : Upper ? 1.5f : 2.6f) + Vector3.up * 0.1f; go.transform.LookAt(c);
                cam.Render();
                var prev = RenderTexture.active; RenderTexture.active = rt;
                var tex = new Texture2D(W, W, TextureFormat.RGB24, false); tex.ReadPixels(new Rect(0, 0, W, W), 0, 0); tex.Apply();
                RenderTexture.active = prev;
                File.WriteAllBytes(Path.Combine(dir, string.Format(System.Globalization.CultureInfo.InvariantCulture, "sw_{0}_{1:F2}_{2}.png", kv.Key, at, v.Key)), tex.EncodeToPNG());
                Destroy(tex);
            }
            foreach (var o in all) foreach (var r in o.Value) r.enabled = true;
        }
        Debug.Log("[ARCSWINGSHOT] " + at.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + " at " + director.time.ToString("F3", System.Globalization.CultureInfo.InvariantCulture));
        cam.targetTexture = null; Destroy(go); RenderTexture.ReleaseTemporary(rt);
        busy = false;
        if (times.Count == 0) Application.Quit();
    }
}
