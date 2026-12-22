using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

// ===================================================================================================================
// HAND BAKE: everything the hand bake (BakeHandsMath) and its disk cache (BakeKey / BakeSave / BakeRead) run or read.
//
// The bake cache key (BakeKey) hashes the SOURCE OF THIS FILE (BuildScript.MakeBakeSource -> Resources/bake_src.txt),
// not the rest of ArcDance, so an edit elsewhere in ArcDance keeps every song's cached hands, and any edit here bakes
// every song once again.
//
// RULE: anything the bake calls or reads must live in this file (or another file listed in BuildScript.BakeSourceFiles):
// methods, constants, static readonly fields and their initialisers, nested types. A bake helper left in ArcDance.cs or
// another class is code the key does not see: change it and the players keep serving the old (stale) hands.
//   - Runtime code may call into this file (FingerClear / ThumbClear use FingerNeedP, ThumbFrameP, AimQ, ...): fine.
//   - Allowed from outside: Unity / .NET API; ArcDance.Arg / FArg (the bake parameters are hashed as their resolved
//     values in BakeKeyParams: a parameter the bake starts to read must be added there); the Member / Side / Bone data
//     fields, whose values the key hashes (BakeKey: a field the bake starts to read must be hashed there).
//   - Check after editing: notes/audit_1209/scratch_bake/closure.py (lists every identifier used here that is defined
//     outside the hashed files and not allowed above).
// The poses the bake starts from (BakeHands: HandFk / HandSnap, outside this file) are hashed as their values (PS, PR, PT).
// ===================================================================================================================
public partial class ArcDance
{
    static readonly string[] sides = { "Left", "Right" };

    // closest point on triangle abc to p (Ericson, Real-Time Collision Detection 5.1.5)
    static Vector3 TriClosest(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 ab = b - a, ac = c - a, ap = p - a;
        float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap); if (d1 <= 0 && d2 <= 0) return a;
        Vector3 bp = p - b; float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp); if (d3 >= 0 && d4 <= d3) return b;
        float vc = d1 * d4 - d3 * d2; if (vc <= 0 && d1 >= 0 && d3 <= 0) return a + ab * (d1 / (d1 - d3));
        Vector3 cp = p - c; float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp); if (d6 >= 0 && d5 <= d6) return c;
        float vb = d5 * d2 - d1 * d6; if (vb <= 0 && d2 >= 0 && d6 <= 0) return a + ac * (d2 / (d2 - d6));
        float va = d3 * d6 - d5 * d4; if (va <= 0 && (d4 - d3) >= 0 && (d5 - d6) >= 0) return b + (c - b) * ((d4 - d3) / ((d4 - d3) + (d5 - d6)));
        float sum = va + vb + vc; if (Mathf.Abs(sum) < 1e-12f) return a;   // degenerate (collinear) triangle
        float den = 1f / sum; return a + ab * (vb * den) + ac * (vc * den);
    }

    // Thumb clearance (-arcthumb <cm>, default 1.2, 0 = off). The retarget leaves the thumb tip within 0.7 cm of the index
    // (and middle) finger bones in 34 % of samples (the thumb goes through the index finger when the hand closes); SIFAS's own clips: 0.04 %,
    // the arcade on its own skeleton: 6-17 %. Turn the thumb about its base joint (Thumb1) just far enough to keep Thumb3/Thumb4
    // that far from the index bones.
    static readonly float thumbClear = FArg("-arcthumb", 1.2f) / 100f;
    // Baked thumb (default). The 16 turn axes are built in Thumb1's parent (hand) space from the thumb's own direction and the
    // palm normal, not from world up, so direction d is the same axis in the hand on every frame (the old live search's
    // world-up axes changed meaning as the hand turned, one cause of its frame-to-frame direction jumps).
    // Hand points (world) as one snapshot, so the finger / thumb math runs on plain arrays: live on this frame's pose, and in
    // BakeHands on worker threads (Transforms may only be read on the main thread). Layout: Hand, Index1, Pinky1, then
    // finger f joint k at HJ(f, k), then finger f's joint-2 hinge axis in world space at HA(f) (zero if unknown). A missing
    // joint takes the position of the one before it (as the old code's fallbacks did).
    // HT: Thumb3's curl axis in world (Thumb2 rotation x thumbHinge; zero if unknown), for ThumbTip.
    const int HP = 29, HT = 28;
    static int HJ(int f, int k) { return 3 + f * 4 + k - 1; }
    static int HA(int f) { return 23 + f; }

    static Vector3 PalmNP(Vector3[] P, int o, int s) { var n = Vector3.Cross(P[o + 1] - P[o], P[o + 2] - P[o]).normalized; return s == 1 ? -n : n; }
    // rFix (parent space, unit; zero = none): the thumb direction to build (u, v) from instead of this frame's own
    // (BakeHandsMath's low-passed direction, -arcthumbaxis)
    static bool ThumbFrameP(Side sd, Vector3[] P, int o, Quaternion pr, int s, out Vector3 u, out Vector3 v, Vector3 rFix = default(Vector3))
    {
        u = v = Vector3.zero;
        if (!sd.has[0, 1]) return false;
        for (int k = 1; k <= 4; k++) if (!sd.has[1, k]) return false;
        var ipr = Quaternion.Inverse(pr);
        var r = rFix != Vector3.zero ? rFix : ipr * (P[o + HJ(0, 4)] - P[o + HJ(0, 1)]); if (r.sqrMagnitude < 1e-10f) return false; r.Normalize();
        var n = ipr * PalmNP(P, o, s); var fw = ipr * (P[o + 1] - P[o]).normalized;
        var refv = Mathf.Abs(Vector3.Dot(r, n)) < 0.9f ? n : fw;
        u = Vector3.Cross(r, refv).normalized; v = Vector3.Cross(r, u);   // parent space
        return true;
    }
    static Vector3 ThumbAxis(Vector3 u, Vector3 v, int d) { float ph = d * Mathf.PI / 8f; return Mathf.Cos(ph) * u + Mathf.Sin(ph) * v; }
    static float SegClear(Vector3 pt, Vector3[] seg, int ns)
    {
        float bd = float.MaxValue;
        for (int i = 0; i < ns; i += 2)
        {
            Vector3 a = seg[i], ab = seg[i + 1] - a;
            bd = Mathf.Min(bd, Vector3.Distance(pt, a + ab * Mathf.Clamp01(Vector3.Dot(pt - a, ab) / Mathf.Max(1e-10f, ab.sqrMagnitude))));
        }
        return bd;
    }
    // Clearance of the thumb tips now (c0), and per direction d the turn about Thumb1 that just clears (amt[d], bisection
    // inside the first 3 deg step that clears; cost[d] = amt[d]) or, when nothing within 30 deg clears, the turn with the most
    // clearance along d (amt[d]) and cost 30 + 100 x shortfall in cm. Returns c0 (or +inf when the hand has no thumb).
    // seg: scratch of 18. Thread-safe.
    static float ThumbSearchP(Side sd, Vector3[] P, int o, Quaternion pr, int s, float[] amt, float[] cost, Vector3[] seg, Vector3 rFix = default(Vector3))
    {
        Vector3 u, v;
        if (!ThumbFrameP(sd, P, o, pr, s, out u, out v, rFix)) return float.PositiveInfinity;
        Vector3 b1 = P[o + HJ(0, 1)], p3 = P[o + HJ(0, 3)], p4 = P[o + HJ(0, 4)];
        int nf = 1; while (nf < 3) { bool ok = true; for (int k = 1; k <= 4; k++) if (!sd.has[nf + 1, k]) ok = false; if (!ok) break; nf++; }
        int ns = 0;
        for (int f = 1; f <= nf; f++) for (int k = 1; k <= 3; k++) { seg[ns++] = P[o + HJ(f, k)]; seg[ns++] = P[o + HJ(f, k + 1)]; }
        float c0 = Mathf.Min(SegClear(p3, seg, ns), SegClear(p4, seg, ns));
        if (c0 >= thumbClear) return c0;
        var pn = Vector3.Cross(P[o + 1] - P[o], P[o + 2] - P[o]); pn = pn.sqrMagnitude > 1e-16f ? pn.normalized : Vector3.zero;
        for (int d = 0; d < 16; d++)
        {
            var ax = pr * ThumbAxis(u, v, d);
            float pk = 1f + thumbPlane * (1f - Mathf.Abs(Vector3.Dot(ax.normalized, pn)));   // a turn out of the palm plane costs more (thumbPlane)
            float lo = 0f, hi = -1f, bc = c0, ba = 0f;
            for (int step = 1; step <= 10; step++)
            {
                float a = 3f * step; var q = Quaternion.AngleAxis(a, ax);
                float c = Mathf.Min(SegClear(b1 + q * (p3 - b1), seg, ns), SegClear(b1 + q * (p4 - b1), seg, ns));
                if (c > bc) { bc = c; ba = a; }
                if (c >= thumbClear) { hi = a; break; }
                lo = a;
            }
            if (hi < 0f) { amt[d] = ba; cost[d] = 30f + 100f * 100f * (thumbClear - bc); continue; }
            for (int it = 0; it < 6; it++)
            {
                float mid = (lo + hi) * 0.5f; var q = Quaternion.AngleAxis(mid, ax);
                if (Mathf.Min(SegClear(b1 + q * (p3 - b1), seg, ns), SegClear(b1 + q * (p4 - b1), seg, ns)) >= thumbClear) hi = mid; else lo = mid;
            }
            amt[d] = hi; cost[d] = hi * pk;
        }
        return c0;
    }
    // ThumbTip curl (deg, 0..want) that Thumb3 can take about its own curl axis (HT) after the turn (x, y): the largest one, in 10
    // steps then bisection, at which Thumb4 and the Thumb3-4 midpoint keep min(thumbClear, their clearance after the turn alone)
    // from the index..ring bones and the last segment stays within max(thumbTipDev, its angle after the turn) of its unturned
    // (arcade) direction (d0a when not zero: the thumb as copied, before the aim moved it). P: the frame's points with the fingers opened (changed here). seg: scratch of 18.
    static float ThumbTipP(Side sd, Vector3[] P, Quaternion pr, int s, float x, float y, float want, Vector3[] seg, Vector3[] oseg, int nos, Vector3 d0a, Vector3 rFix = default(Vector3))
    {
        Vector3 u, v;
        float a = Mathf.Sqrt(x * x + y * y);
        if (want <= 1e-3f || a < 1e-3f || !ThumbFrameP(sd, P, 0, pr, s, out u, out v, rFix)) return 0f;
        int nf = 1; while (nf < 3) { bool ok = true; for (int k = 1; k <= 4; k++) if (!sd.has[nf + 1, k]) ok = false; if (!ok) break; nf++; }
        int ns = 0;
        for (int f = 1; f <= nf; f++) for (int k = 1; k <= 3; k++) { seg[ns++] = P[HJ(f, k)]; seg[ns++] = P[HJ(f, k + 1)]; }
        if (P[HT] == Vector3.zero) return 0f;
        var ax = pr * ((x * u + y * v) / a); var q = Quaternion.AngleAxis(a, ax); var b1 = P[HJ(0, 1)];
        Vector3 p3 = b1 + q * (P[HJ(0, 3)] - b1), p4 = b1 + q * (P[HJ(0, 4)] - b1), cu = q * P[HT], d0 = d0a != Vector3.zero ? d0a : P[HJ(0, 4)] - P[HJ(0, 3)];
        System.Func<float, Vector3> tip = bb => p3 + Quaternion.AngleAxis(bb, cu) * (p4 - p3);
        System.Func<float, float> clr = bb => { var t4 = tip(bb); return Mathf.Min(SegClear(t4, seg, ns), SegClear((p3 + t4) * 0.5f, seg, ns)); };
        System.Func<float, float> clrO = bb => { if (nos == 0) return float.MaxValue; var t4 = tip(bb); return Mathf.Min(SegClear(t4, oseg, nos), SegClear((p3 + t4) * 0.5f, oseg, nos)); };
        float need = Mathf.Min(thumbClear, clr(0f)), needO = Mathf.Min(thumbTipOther, clrO(0f)), dmax = Mathf.Max(thumbTipDev, Vector3.Angle(p4 - p3, d0));
        System.Func<float, bool> fits = bb => clr(bb) >= need && clrO(bb) >= needO && Vector3.Angle(tip(bb) - p3, d0) <= dmax;
        float lo = 0f, hi = -1f;
        for (int st = 1; st <= 10; st++) { float bb = want * st / 10f; if (!fits(bb)) { hi = bb; break; } lo = bb; }
        if (hi < 0f) return want;
        for (int it = 0; it < 6; it++) { float mid = (lo + hi) * 0.5f; if (fits(mid)) lo = mid; else hi = mid; }
        return lo;
    }

    // Thumb aim (notes/arcade_test/thumb_fist/NOTES.md "Attempt 5"). The rotation copy gives each SIFAS
    // thumb segment the arcade segment's world direction, but the thumbs are built differently (SIFAS: a long metacarpal from
    // near the wrist, the arcade's starts mid-palm; SIFAS palm 0.83 x the arcade's, index the same length), so in fists SIFAS's
    // tip stays 1.8-1.9 cm off the fingers where the arcade's is 1.3. The arcade thumb joints are placed in the SIFAS hand
    // instead: relative to the Index1 knuckle (arcade rig constants in its hand frame, then the bind lengths along D x bind
    // dir), times the index length ratio. Thumb1 turns to point at the arcade Thumb2, Thumb2 (Thumb3 following it) so that the
    // tip lands on the arcade tip; each turn soft-capped at thumbAimCap (knee thumbAimKnee: the gate's thumb pose_deliberate
    // line is 35 deg). Each turn is stored as the change of its bone's local rotation (Thumb1 in the hand, Thumb2 in Thumb1).
    // Baked in BakeHandsMath pass B (Attempt 4 did it at load, before FingerClear opened the fingers, and was held back on most
    // fist frames): per frame the largest share of the turns at which Thumb3 and the tip keep thumbClear from the OPENED
    // index..ring and the other hand clear as ThumbTip keeps it; where none does, the largest share at which ThumbClear's own
    // search keeps every thumb segment within thumbAimCap of the copy. Applied only in the arcade's fists, one fixed turn and
    // share per fist episode, ramped in and out over the arcade's own closing and opening. ThumbClear's search and the ThumbTip curl run on the
    // aimed thumb; BakeHandsMath then caps the share where the baked turn and the aim together exceed thumbAimCap, and eases
    // the aim off (smoothed like ThumbTip's curl) where it takes the thumb nearer the other hand.
    static readonly float thumbAimCap = FArg("-arcthumbaimcap", 33f), thumbAimKnee = FArg("-arcthumbaimknee", 25f);
    // arcade rig constants in its Hand frame (x Hand bind length): x Hand->Middle1, y palm side (orthogonalised), z = x cross y
    // (right hand mirrored); the same on every arcade hand (thumb_fist/thumb_aim.py)
    static readonly Vector3 arcThumbBase = new Vector3(0.4302f, -0.3060f, 0.1481f), arcIndexBase = new Vector3(1.0211f, -0.2003f, 0.0181f);
    static bool SameV(Vector3 a, Vector3 b) { return a.x == b.x && a.y == b.y && a.z == b.z; }   // bit-exact (Vector3 == is approximate)
    static Quaternion AimQ(Vector3 rv) { float a = rv.magnitude; return a > 1e-4f ? Quaternion.AngleAxis(a, rv / a) : Quaternion.identity; }
    static Vector3 RotVec(Quaternion q)   // axis x angle (deg), angle in -180..180
    {
        float ang; Vector3 ax; q.ToAngleAxis(out ang, out ax); if (ang > 180f) ang -= 360f;
        return float.IsNaN(ax.x) || float.IsInfinity(ax.x) ? Vector3.zero : ax * ang;
    }
    // the arcade fist (fist episodes of the aim): index tip to Index1 under this x the index length, the fist line of the
    // measurement (thumb_fist/thumb_gap_fist.py)
    static readonly float fistCurl = FArg("-arcthumbfist", 0.45f);
    static Quaternion SoftTurn(Vector3 from, Vector3 to)
    {
        float a = Vector3.Angle(from, to); var ax = Vector3.Cross(from, to);
        if (a < 1e-4f || ax.sqrMagnitude < 1e-16f) return Quaternion.identity;
        float K = Mathf.Min(thumbAimKnee, thumbAimCap), r = thumbAimCap - K;
        if (a > K) a = r > 1e-3f ? K + r * (float)System.Math.Tanh((a - K) / r) : K;
        return Quaternion.AngleAxis(a, ax);
    }
    // the aim applied to a frame's hand points: v1 the Thumb1 turn (world rotation vector), lw Thumb2's turn relative to
    // Thumb1 (world vector of the local one: unaimed Thumb1 rotation x l). Thumb2 / Thumb3 / Thumb4 moved, Thumb3 turning with Thumb2 (its
    // local rotation stays the arcade's) and Thumb3's curl axis with it, as ThumbClear's runtime aim leaves them
    static void AimP(Vector3[] P, Vector3 v1, Vector3 lw)
    {
        Quaternion q1 = AimQ(v1), q2 = q1 * AimQ(lw);
        Vector3 b1 = P[HJ(0, 1)], w1 = P[HJ(0, 2)] - b1, w2 = P[HJ(0, 3)] - P[HJ(0, 2)], w3 = P[HJ(0, 4)] - P[HJ(0, 3)];
        P[HJ(0, 2)] = b1 + q1 * w1; P[HJ(0, 3)] = P[HJ(0, 2)] + q2 * w2; P[HJ(0, 4)] = P[HJ(0, 3)] + q2 * w3;
        P[HT] = q2 * P[HT];
    }
    // per frame the aim as 6 floats, share applied: v1 in Thumb1's parent (hand) space and l, Thumb2's turn in Thumb1's own
    // space (so that each is the change of that bone's LOCAL rotation, what the step line measures; Thumb2's turn kept in
    // world or hand space came back conjugated by the arcade Thumb1's motion and with Thumb1's turn subtracted: 3-5 deg
    // steps on Thumb2), or null (no aim for this hand). opened(i): frame i's points into P with the fingers opened as
    // FingerClear opens them. Worker thread (no Transforms).
    static AimRaw ThumbAimRaw(Member m, int s, Vector3[][] PS, Quaternion[][] PR, Quaternion[][] PT, int F, System.Action<int> opened, Vector3[] P)
    {
        if (PS[s] == null) return null;
        var sd = m.side[s]; string S = sides[s];
        System.Func<string, int> row = n => System.Array.FindIndex(m.bones, b => b.name == n);
        int bh = row(S + "Hand"); var bt = new int[4]; var bx = new int[4];
        for (int k = 1; k <= 3; k++) { bt[k] = row(S + "HandThumb" + k); bx[k] = row(S + "HandIndex" + k); }
        if (bh < 0 || bt.Skip(1).Any(x => x < 0) || bx.Skip(1).Any(x => x < 0)) return null;
        for (int k = 1; k <= 4; k++) if (!sd.has[0, k] || !sd.has[1, k]) return null;
        var hb = m.bones[bh];
        if (hb.len <= 0f || hb.side == Vector3.zero || Enumerable.Range(1, 3).Any(k => m.bones[bt[k]].len <= 0f || m.bones[bx[k]].len <= 0f)) return null;   // .arcd before v5 / v3
        const float u = 1f / 32767f;
        System.Func<int, int, Quaternion> rq = (f, b) => { int o = (f * m.nb + b) * 4; return Quaternion.Normalize(new Quaternion(m.q[o] * u, m.q[o + 1] * u, m.q[o + 2] * u, m.q[o + 3] * u)); };
        float la = 0f; for (int k = 1; k <= 3; k++) la += m.bones[bx[k]].len;
        float zs = s == 0 ? 1f : -1f; var bd = arcThumbBase - arcIndexBase; bd.z *= zs;
        var r1 = new Vector3[F]; var r2 = new Vector3[F]; var cu = new float[F];
        for (int f = 0; f < F; f++)
        {
            { Vector3 ai = Vector3.zero; for (int k = 1; k <= 3; k++) { var xb = m.bones[bx[k]]; ai += xb.len * (rq(f, bx[k]) * xb.dir); } cu[f] = ai.magnitude / la; }   // the arcade index's curl
            int o = f * HP; var X = PS[s];
            float li = 0f; for (int k = 1; k <= 3; k++) li += Vector3.Distance(X[o + HJ(1, k)], X[o + HJ(1, k + 1)]);
            float kf = li / la;
            var Dh = rq(f, bh); Vector3 e1 = (Dh * hb.dir).normalized, sv = Dh * hb.side, e2 = (sv - Vector3.Dot(sv, e1) * e1).normalized, e3 = Vector3.Cross(e1, e2);
            var A = new Vector3[4]; A[0] = kf * hb.len * (bd.x * e1 + bd.y * e2 + bd.z * e3);
            for (int k = 1; k <= 3; k++) { var tb = m.bones[bt[k]]; A[k] = A[k - 1] + kf * tb.len * (rq(f, bt[k]) * tb.dir); }
            Vector3 I = X[o + HJ(1, 1)], J1 = X[o + HJ(0, 1)], w1 = X[o + HJ(0, 2)] - J1, w2 = X[o + HJ(0, 3)] - X[o + HJ(0, 2)], w3 = X[o + HJ(0, 4)] - X[o + HJ(0, 3)];
            var t1 = SoftTurn(w1, I + A[1] - J1);
            var J2 = J1 + t1 * w1;
            var t2 = SoftTurn(w2 + w3, I + A[3] - J2);   // Thumb2 (Thumb3 with it) turned so the tip lands on the arcade tip; relative to the turned Thumb1: t1^-1 t2
            r1[f] = Quaternion.Inverse(PR[s][f]) * RotVec(t1); r2[f] = Quaternion.Inverse(PT[s][f]) * RotVec(Quaternion.Inverse(t1) * t2);
        }
        // fist episodes. The arcade index's curl c (tip to Index1 / its length) is a fist under fistCurl (the fist line of
        // thumb_fist/thumb_gap_fist.py); an episode is a run of frames under this hand's usual open curl cO (the median of c over
        // its non-fist frames) that holds a fist frame, so a curl hovering at the fist line stays one episode. Per episode ONE
        // correction, the componentwise median of the per-frame turns over its fist frames (the held pose), as fixed as the
        // retarget's rest alignment: a turn that changes from frame to frame adds up to twice its per-frame change to the
        // bone's flick where the arcade holds or turns back (Attempt 5); a fixed one adds nothing. Weight 1 from an episode's
        // first to its last fist frame; between two episodes a cosine blend from one's turn to the next's over the whole open
        // time between them (the arcade's opening and closing), before the first and after the last a cosine ramp from / to
        // nothing over the time to the clip's start / end (a ramp inside the closing alone was 1-3 frames long where the
        // arcade's fingers snap shut: 0 -> 0.95 share in a frame, 10003 c1 36 deg steps).
        var w = new float[F]; var ep = new int[F]; for (int f = 0; f < F; f++) ep[f] = -1;
        var wB = new float[F]; var ep2 = new int[F]; for (int f = 0; f < F; f++) ep2[f] = -1;
        float cO; { var op = new List<float>(); for (int f = 0; f < F; f++) if (cu[f] >= fistCurl) op.Add(cu[f]); op.Sort(); cO = op.Count > 0 ? op[op.Count / 2] : 1f; }
        var co = new List<int[]>();   // first and last fist frame of each episode
        if (cO > fistCurl + 1e-3f)
            for (int f = 0; f < F; f++)
            {
                if (cu[f] >= cO) continue;
                int e = f; while (e + 1 < F && cu[e + 1] < cO) e++;
                int fa = f; while (fa <= e && cu[fa] >= fistCurl) fa++;
                if (fa <= e) { int fb = e; while (cu[fb] >= fistCurl) fb--; co.Add(new[] { fa, fb }); }
                f = e;
            }
        for (int k = 0; k < co.Count; k++)
        {
            int a0 = co[k][0], a1 = co[k][1];
            for (int i = a0; i <= a1; i++) { ep[i] = k; w[i] = 1f; }
            if (k == 0) for (int i = 0; i < a0; i++) { ep[i] = 0; w[i] = 0.5f * (1f - Mathf.Cos(Mathf.PI * (i + 1) / (a0 + 1f))); }
            if (k == co.Count - 1) for (int i = a1 + 1; i < F; i++) { ep[i] = k; w[i] = 0.5f * (1f - Mathf.Cos(Mathf.PI * (F - i) / (F - a1 + 0f))); }
            else for (int i = a1 + 1, b0 = co[k + 1][0]; i < b0; i++)
            {
                float x = 0.5f * (1f - Mathf.Cos(Mathf.PI * (i - a1) / (b0 - a1 + 0f)));
                ep[i] = k; w[i] = 1f - x; ep2[i] = k + 1; wB[i] = x;
            }
        }
        var K1 = new Vector3[co.Count]; var K2 = new Vector3[co.Count]; var kv = new List<Vector3>(); var kw = new List<Vector3>();
        for (int k = 0; k < co.Count; k++)
        {
            kv.Clear(); kw.Clear();
            for (int i = co[k][0]; i <= co[k][1]; i++) if (cu[i] < fistCurl) { kv.Add(r1[i]); kw.Add(r2[i]); }
            K1[k] = MedianVec(kv.ToArray(), 0, kv.Count - 1); K2[k] = MedianVec(kw.ToArray(), 0, kw.Count - 1);
        }
        var s2 = new Vector3[F];
        for (int f = 0; f < F; f++)
        {
            if (ep[f] < 0) { r1[f] = Vector3.zero; continue; }
            if (ep2[f] < 0) { r1[f] = K1[ep[f]]; s2[f] = K2[ep[f]]; continue; }
            r1[f] = w[f] * K1[ep[f]] + wB[f] * K1[ep2[f]]; s2[f] = w[f] * K2[ep[f]] + wB[f] * K2[ep2[f]];
        }
        // the share per frame, on the opened fingers (and the other hand placed by the arcade wrist offset, as ThumbTip does):
        // the largest at which Thumb3 and the tip keep thumbClear (ThumbClear then has nothing to turn). Where none does (fists:
        // the unaimed Thumb3 sits in the curled index), ThumbClear's own search is run on the aimed thumb at shares 0 .. 1 and
        // the largest share is taken whose Thumb1 (aim and that turn together) stays within thumbAimCap of the arcade's
        // direction, else the share with the least such deviation: the aim and the clearance turn never stack past the cap.
        int nf = 1; while (nf < 3) { bool ok = true; for (int k = 1; k <= 4; k++) if (!sd.has[nf + 1, k]) ok = false; if (!ok) break; nf++; }
        var sh = new float[F]; var seg = new Vector3[18]; var oseg = new Vector3[30]; var OS = PS[1 - s];
        var Pc = new Vector3[HP]; var sa = new float[16]; var sc = new float[16];
        for (int f = 0; f < F; f++)
        {
            sh[f] = 1f; float amax = Mathf.Max(r1[f].magnitude, s2[f].magnitude);
            // only the fist frames set their episode's share (ThumbAimApply's median)
            if (thumbClear <= 0f || amax < 1e-3f || cu[f] >= fistCurl || ep[f] < 0) continue;
            opened(f);
            int ns = 0;
            for (int g = 1; g <= nf; g++) for (int k = 1; k <= 3; k++) { seg[ns++] = P[HJ(g, k)]; seg[ns++] = P[HJ(g, k + 1)]; }
            int nos = 0;
            if (OS != null && m.anc != null)
            {
                int oo = f * HP; var shf = (m.anc[f * 5 + 4 - s] - m.anc[f * 5 + 3 + s]) * m.scale + PS[s][oo] - OS[oo];
                for (int g = 1; g < 5; g++) for (int k = 1; k <= 3; k++) { oseg[nos++] = OS[oo + HJ(g, k)] + shf; oseg[nos++] = OS[oo + HJ(g, k + 1)] + shf; }
            }
            var pr = PR[s][f]; Vector3 a1 = pr * r1[f], a2 = PT[s][f] * s2[f];
            Vector3 j1 = P[HJ(0, 1)], w1 = P[HJ(0, 2)] - j1, w2 = P[HJ(0, 3)] - P[HJ(0, 2)], w3 = P[HJ(0, 4)] - P[HJ(0, 3)];
            System.Func<float, Vector3> p3at = x => { var q1 = AimQ(a1 * x); return j1 + q1 * w1 + q1 * AimQ(a2 * x) * w2; };
            System.Func<float, Vector3> p4at = x => p3at(x) + AimQ(a1 * x) * AimQ(a2 * x) * w3;
            System.Func<float, float> clr = x => { var p3 = p3at(x); return Mathf.Min(SegClear(p3, seg, ns), SegClear(p4at(x), seg, ns)); };
            // the other hand: the whole moved thumb (Thumb2, Thumb3, the tip and the segment midpoints), as finger_pair counts any
            // thumb segment near the other hand's fingers (Thumb3 and the tip alone let clasps take the aimed Thumb2 into them)
            System.Func<float, float> clrO = x =>
            {
                if (nos == 0) return float.MaxValue;
                Vector3 p2 = j1 + AimQ(a1 * x) * w1, p3 = p3at(x), p4 = p4at(x);
                return Mathf.Min(Mathf.Min(SegClear(p2, oseg, nos), SegClear((p2 + p3) * 0.5f, oseg, nos)), Mathf.Min(Mathf.Min(SegClear(p3, oseg, nos), SegClear((p3 + p4) * 0.5f, oseg, nos)), SegClear(p4, oseg, nos)));
            };
            float L = thumbClear - 1e-5f, LO = Mathf.Min(thumbTipOther, clrO(0f)) - 1e-5f;
            System.Func<float, bool> okx = x => clr(x) >= L && clrO(x) >= LO;
            if (okx(1f)) continue;
            float lo = -1f, hi = 1f;
            for (int st = 9; st >= 0; st--) { float x = st / 10f; if (okx(x)) { lo = x; break; } hi = x; }
            if (lo >= 0f)
            {
                for (int it = 0; it < 6; it++) { float mid = 0.5f * (lo + hi); if (okx(mid)) lo = mid; else hi = mid; }
                sh[f] = lo; continue;
            }
            System.Array.Copy(P, Pc, HP);
            float bsx = 0f, bdev = float.MaxValue;
            for (int st = 4; st >= 0; st--)
            {
                float x = st / 4f;
                if (x > 0f && clrO(x) < LO) continue;   // never nearer the other hand than without the aim
                System.Array.Copy(Pc, P, HP); AimP(P, a1 * x, a2 * x);
                float dev = Vector3.Angle(P[HJ(0, 2)] - j1, w1);
                Vector3 tu, tv;
                if (ThumbSearchP(sd, P, 0, pr, s, sa, sc, seg) < thumbClear && ThumbFrameP(sd, P, 0, pr, s, out tu, out tv))
                {
                    int dm = 0; for (int d = 1; d < 16; d++) if (sc[d] < sc[dm]) dm = d;
                    dev = Vector3.Angle(Quaternion.AngleAxis(sa[dm], pr * ThumbAxis(tu, tv, dm)) * (P[HJ(0, 2)] - j1), w1);
                }
                if (dev <= thumbAimCap) { bsx = x; break; }
                if (dev < bdev) { bdev = dev; bsx = x; }
            }
            System.Array.Copy(Pc, P, HP);
            sh[f] = bsx;
        }
        return new AimRaw { sh = sh, w = w, ep = ep, w2 = wB, ep2 = ep2, K1 = K1, K2 = K2, fist = System.Array.ConvertAll(cu, c => c < fistCurl) };
    }
    // ThumbAimRaw: per frame the share before the caps (set on fist frames), the episode (-1 none) and its weight, in a blend
    // the next episode and its weight (ep2 -1 none), the arcade-fist frames; K1, K2: each episode's fixed Thumb1 / Thumb2 turns
    sealed class AimRaw { public float[] sh, w, w2; public int[] ep, ep2; public bool[] fist; public Vector3[] K1, K2; }
    // BakeHandsMath: one thumb episode's smoothed turn as it was added to X / Y (pass: the last pass that computed or reused it)
    sealed class EpBake { public int pass, e, tlo, thi, lo, hi; public float[] se; public float cx, cy; }
    // the share caps' other-hand clearance of one thumb point: its finger bones and palm triangle (Hand, Index1, Pinky1)
    static float OtherClr(Vector3 q, Vector3[] oseg, int nos, Vector3 pa, Vector3 pb, Vector3 pc) { return Mathf.Min(SegClear(q, oseg, nos), Vector3.Distance(q, TriClosest(q, pa, pb, pc))); }
    // true when no turn of the thumb about Thumb1 (any aim, any clearance turn) can bring a thumb point within thumbTipOther +
    // 1 cm of the other hand's bones / palm triangle (Pu: the unaimed points; see the share caps)
    static bool ThumbFarFromOther(Vector3[] Pu, Vector3[] oseg, int nos, Vector3 pa, Vector3 pb, Vector3 pc)
    {
        Vector3 b1 = Pu[HJ(0, 1)];
        float rt = Vector3.Distance(Pu[HJ(0, 2)], b1) + Vector3.Distance(Pu[HJ(0, 3)], Pu[HJ(0, 2)]) + Vector3.Distance(Pu[HJ(0, 4)], Pu[HJ(0, 3)]);
        Vector3 mn = Vector3.Min(Vector3.Min(pa, pb), pc), mx = Vector3.Max(Vector3.Max(pa, pb), pc);
        for (int k = 0; k < nos; k++) { mn = Vector3.Min(mn, oseg[k]); mx = Vector3.Max(mx, oseg[k]); }
        return Vector3.Distance(b1, (mn + mx) * 0.5f) - rt - 0.5f * (mx - mn).magnitude > thumbTipOther + 0.01f;
    }
    // the aim's largest turn on frame i (deg); the aim eased off by mul per frame (null: as is)
    static float AimMag(float[] A, int i) { int o = i * 6; return Mathf.Max(new Vector3(A[o], A[o + 1], A[o + 2]).magnitude, new Vector3(A[o + 3], A[o + 4], A[o + 5]).magnitude); }
    static float[] AimEase(float[] A, float[] mul, int F)
    {
        if (A == null || mul == null) return A;
        var o = new float[F * 6]; for (int i = 0; i < F; i++) for (int k = 0; k < 6; k++) o[i * 6 + k] = A[i * 6 + k] * mul[i];
        return o;
    }
    static Vector3 MedianVec(Vector3[] v, int a, int b)   // componentwise median of v[a..b]
    {
        int n = b - a + 1; var x = new float[n]; var o = Vector3.zero;
        for (int c = 0; c < 3; c++) { for (int i = 0; i < n; i++) x[i] = v[a + i][c]; System.Array.Sort(x); o[c] = (n & 1) == 1 ? x[n / 2] : 0.5f * (x[n / 2 - 1] + x[n / 2]); }
        return o;
    }
    // the aim as stored (6 floats per frame, share applied) from ThumbAimRaw under the caps shMax (null: none); shOut the share used
    static float[] ThumbAimApply(AimRaw raw, int F, float[] shMax, out float[] shOut)
    {
        shOut = null;
        if (raw == null) return null;
        var sh = raw.sh;
        // one share per episode, as fixed as its turn: the median over its fist frames (the frames that need less get ThumbClear's
        // turn), and under the caps BakeHandsMath sets after the turn (shMax: the applied share at which every thumb segment
        // stays within thumbAimCap) on every frame of it, ramps included
        int ne = raw.K1.Length; var she = new float[ne]; var tl = new List<float>[ne];
        for (int k = 0; k < ne; k++) tl[k] = new List<float>();
        for (int f = 0; f < F; f++) if (raw.fist[f] && raw.ep[f] >= 0 && raw.ep2[f] < 0) tl[raw.ep[f]].Add(sh[f]);
        for (int k = 0; k < ne; k++) { var t = tl[k]; t.Sort(); she[k] = t.Count == 0 ? 0f : (t.Count & 1) == 1 ? t[t.Count / 2] : 0.5f * (t[t.Count / 2 - 1] + t[t.Count / 2]); }
        if (shMax != null)
            for (int f = 0; f < F; f++)
            {
                // a blend of two episodes stays under the cap when both shares do (it is at most the larger); a ramp to
                // nothing scales its episode's share by w
                if (raw.ep2[f] >= 0) { she[raw.ep[f]] = Mathf.Min(she[raw.ep[f]], shMax[f]); she[raw.ep2[f]] = Mathf.Min(she[raw.ep2[f]], shMax[f]); }
                else if (raw.ep[f] >= 0 && raw.w[f] > 1e-4f) she[raw.ep[f]] = Mathf.Min(she[raw.ep[f]], shMax[f] / raw.w[f]);
            }
        shOut = new float[F]; var o1 = new Vector3[F]; var o2 = new Vector3[F];
        for (int f = 0; f < F; f++)
        {
            if (raw.ep[f] < 0) continue;
            float x1 = raw.w[f] * she[raw.ep[f]], x2 = raw.ep2[f] >= 0 ? raw.w2[f] * she[raw.ep2[f]] : 0f; shOut[f] = x1 + x2;
            o1[f] = x1 * raw.K1[raw.ep[f]] + (x2 > 0f ? x2 * raw.K1[raw.ep2[f]] : Vector3.zero);
            o2[f] = x1 * raw.K2[raw.ep[f]] + (x2 > 0f ? x2 * raw.K2[raw.ep2[f]] : Vector3.zero);
        }
        var outA = new float[F * 6];
        for (int f = 0; f < F; f++)
        {
            outA[f * 6] = o1[f].x; outA[f * 6 + 1] = o1[f].y; outA[f * 6 + 2] = o1[f].z; outA[f * 6 + 3] = o2[f].x; outA[f * 6 + 4] = o2[f].y; outA[f * 6 + 5] = o2[f].z;
        }
        return outA;
    }
    static readonly float thumbRate = FArg("-arcthumbrate", 3f);   // deg per arcade frame: slope limit of the baked thumb turn
    // ThumbClear's turn axes from a low-passed thumb direction (-arcthumbaxis <half window, arcade frames>, 0 = this frame's own
    // direction as before; thumb_fist/NOTES.md "Hand lines (merge round 2, agent J)"). ThumbFrameP builds (u, v) from the thumb's
    // own direction r, so a turn baked as (x, y) in that plane swings with the arcade thumb: 10089 c2 L 7.70 / 8.32 s, r turns
    // 31-37 deg in one frame under a 28 deg turn, ours steps ~17 deg more than the arcade. With the direction low-passed
    // (per-component median over +-this many frames, in the hand) the axes stay put in the hand through a there-and-back of up to
    // that many frames and follow every real move of the thumb as it is; the turn is stored as a hand-space rotation vector
    // (Side.thumbZ), so the runtime needs no axes. Default 1 (median of 3): 10089 c2 step>3 16 -> 10, flick>1.5 15 -> 12, the rest
    // of 10089 and 91430 unchanged. A Hann mean (window 1-6) fixed 10089 the same way but led every real move of the thumb by the
    // window: the axes turned in the hand before the arcade thumb did (91430 c106 R 44.47 s, frame 3504: the thumb steps 7 deg per
    // frame from 3505, the smoothed u already 1.3-3.2 deg per frame over 3502-3504), 91430 flick>1.5 113 -> 126 on every member.
    static readonly int thumbAxisW = Mathf.Max(0, (int)FArg("-arcthumbaxis", 1f));
    // ThumbClear's direction (12-10, user: Kotori's thumb "seems broken", 10011 69.9 s): with the arcade's angles the SIFAS thumb,
    // whose base sits 1.4 cm nearer the fingertips and 1.3 cm nearer the pinky than the arcade's (relative to Index1, in index
    // lengths: Thumb2 -0.12 / -0.07 vs -0.33 / +0.11), lies inside the index, and the cheapest turn that clears it lifted the
    // whole thumb out of the palm plane (Thumb1 27 deg off the palm, the arcade's 17): a wedge of glove on the back of the hand
    // where the arcade's thumb lies along the hand's edge. A turn's cost is its angle x (1 + thumbPlane x (1 - |axis . palm
    // normal|)): turns in the palm plane (axis along the normal) keep their cost, turns out of it cost up to 4x, so the thumb
    // moves sideways off the index as the arcade's sits (notes/overnight/agents_1209/kmh/sheets/kt_plane.png). 1 / 3 / 10 drawn:
    // 3 lies along the edge, 10 the same; gated (tp vs si): thumb_near 2 -> 0, palm 465 -> 459, finger_pair 20496 -> 20398.
    static readonly float thumbPlane = FArg("-arcthumbplane", 3f);
    // -arcbakediag <slot>:<file prefix>: per frame of that member's bake, one CSV per side (<prefix>_c<slot>_<L|R>.csv)
    static readonly string bakeDiag = Arg("-arcbakediag");

    // Thumb tip back to the fingers (-arcthumbtip <ratio>, default 3, 0 = off; thumb_fist/NOTES.md). ThumbClear turns the WHOLE
    // thumb about Thumb1 to get Thumb3 out of the curled index, which swings the tip 2.1-2.2 cm off the fingers in fists vs the
    // arcade's 1.3 (SIFAS's thumb is longer, its base near the wrist). Thumb3 then curls (its own native bend axis, local y of the
    // NativeLimits mean, fixed in Thumb2: Thumb3's local rotation changes by exactly the curl's change) by up to ratio x the turn.
    // Its own joint stays where the turn put it (Thumb3 clearance unchanged), only the tip comes back, no closer than the
    // clearance to the index..ring bones, and the last segment no more than -arcthumbtipdev deg (default 25) off its arcade
    // direction (sweep.py pose_deliberate counts thumb segments over 35). Baked as the wanted curl minus a smoothed shortfall
    // (SmoothNeed: never under the per-frame shortfall), then cut to the largest curve under it that moves at most
    // -arcthumbtiprate deg per arcade frame, then smoothed under (SmoothUnder). Default 0.35: the gate's step check counts > 3
    // deg added per dump frame and a dump frame can span 1.98 arcade frames (3 deg per frame: 10011 Thumb3 steps of 5.9 deg,
    // step>3.0 56 -> 581); on the arcade's own jerky Thumb3 (10011 c3 46.0 s: 2.0, 3.9, 0.1, 2.2 deg steps) a 1.4 deg per
    // frame curl still added flicks of 1.5-2.3 deg (flick>1.5 65 -> 70), and 0.7 still did where the arcade Thumb3 turns a
    // corner while the curl ramps across it (10003 c3 16.1 s / 13.0 s: steps 1.1 -> 2.5 deg, flick>1.5 24 -> 29).
    static readonly float thumbTip = FArg("-arcthumbtip", 3f), thumbTipDev = FArg("-arcthumbtipdev", 25f), thumbTipRate = FArg("-arcthumbtiprate", 0.35f);
    // The other hand (-arcthumbtipother <cm>, default 2.5): the curl brings Thumb3 no closer than this to the other hand's finger
    // bones (or no closer than it already is). PS has each hand under a fixed arm, but the hand rotations are the real world
    // ones, so the other hand is placed by the arcade's wrist offset x member scale (.arcd v4 anchors): with the hands within
    // 0.3 m that offset is our dumped wrist offset within 0.1-0.2 cm (median; p90 0.5-1.4, p99 1.4-2.1 cm; 10011 c1/4/5/6/9).
    // The gate's finger_pair line is 1.2 cm; the rest of the 2.5 is for that error and for the other thumb's own curl.
    static readonly float thumbTipOther = FArg("-arcthumbtipother", 2.5f) / 100f;

    // Fingertips into the own palm (-arcfinger <cm>, default 0.5, 0 = off). The arcade fists are tighter than the thicker
    // SIFAS gloves allow: index..pinky tips within 1.0 cm of the own palm triangle in 83 samples vs 22 for SIFAS's own clips
    // (1.2 cm: 216 vs 26). Open the finger at its middle knuckle (Finger2) just enough to keep Finger3/Finger4 that far away:
    // only about the knuckle's own hinge and never past straight (FingerNeedP: axis, trigger and cap). The free FromToRotation used
    // before could swing the joint about any axis and bent it backwards (Bokutachi: 50 events over 30 deg, 326 over 10 deg).
    // Matching the arcade's finger joint POSITIONS instead of angles was measured and rejected: the SIFAS tips then fold to
    // 10-50 deg at the middle knuckle, far past anything SIFAS's own dances do (measure/compare/CHANGES.md).
    // Default 0.5 cm (was 1.2), measured on Bokutachi (measure/compare/palm_tips.py, c3_count.py; HPT / WBNW never trigger):
    //   off: 14 tip samples through the palm, 59 under 5 mm; 0.5: none through, none under 5 mm (SIFAS's own dances come as
    //   close: HPT 10 under 5 mm), 48 joint samples > 10 deg off the arcade; 1.2 with this hinge rule: 855 > 10 deg (fingers
    //   opened far to reach 12 mm); the old free rotation at 1.2: 327, some bent backwards.
    static readonly float fingerClear = FArg("-arcfinger", 0.5f) / 100f;

    // signed clearance of a point from the palm triangle: negative when it sits over the palm on the back side ("through")
    static float PalmClear(Vector3 p, Vector3 h, Vector3 i1, Vector3 p1, Vector3 n)
    {
        var off = p - TriClosest(p, h, i1, p1); float d = off.magnitude;
        // "through the palm" only when the point is OVER the palm (offset along the normal); a straight or slightly bent-back
        // finger beyond the knuckles (nearest point on an edge) is an open hand (HPT 0:44, Kanan's "L")
        if (d > 1e-5f && Vector3.Dot(off, n) < -0.95f * d) return -d;
        // also through when it is behind the palm plane right at an edge (its projection onto the plane lies within the
        // clearance of the triangle): there the nearest point is on the edge and the offset is mostly sideways
        float depth = Vector3.Dot(p - h, n);
        if (depth < 0f) { var q = p - depth * n; if ((q - TriClosest(q, h, i1, p1)).magnitude < fingerClear) return -d; }
        return d;
    }
    // The opening (deg at joint 2) finger f needs this frame to keep joints 3 / 4 out of its own palm: no state, thread-safe.
    // -1 = nothing to open (finger missing or straight). axis / curl are what the apply step needs.
    static float FingerNeedP(Side sd, Vector3[] P, int o, int s, int f, out Vector3 axis, out float curl)
    {
        axis = Vector3.zero; curl = 0f;
        if (!sd.has[f, 1] || !sd.has[f, 2] || !sd.has[f, 3]) return -1f;
        Vector3 h = P[o], i1 = P[o + 1], p1 = P[o + 2], n = PalmNP(P, o, s);
        Vector3 c = P[o + HJ(f, 2)], p3 = P[o + HJ(f, 3)], p4 = P[o + HJ(f, 4)];
        System.Func<Vector3, Vector3, float> clear = (a3, a4) => Mathf.Min(PalmClear(a3, h, i1, p1, n), PalmClear(a4, h, i1, p1, n));
        Vector3 s1 = c - P[o + HJ(f, 1)], s2 = p3 - c;
        // Hinge axis = joint 2's own hinge (SIFAS finger joints 2 / 3 bend about one local axis: NativeLimits, see BuildSide),
        // signed so + curls; curl = the signed angle about it. Was Cross(s1, s2): where the arcade folds a finger to ~180 deg
        // (10003 c6 51.35 s: 179) that cross product is nearly zero and its direction follows small sideways wobbles, so a large
        // opening about it swung joint 2 110 deg per frame. Cross(s1, palm normal) fails the same way in a fist, and the
        // knuckle line Index1 -> Pinky1 is off the real hinge enough that opening about it swung the tip sideways into the
        // palm edge and the search straightened whole fingers out of a fist (10013 c3 97.4 s: ring finger 130 deg off).
        // Knuckle line only where the table has no entry.
        axis = P[o + HA(f)];
        if (axis == Vector3.zero) { axis = (p1 - i1).normalized; if (Vector3.Dot(axis, Vector3.Cross(0.5f * (i1 + p1) - h, n)) < 0f) axis = -axis; }
        curl = Mathf.Atan2(Vector3.Dot(Vector3.Cross(s1, s2), axis), Vector3.Dot(s1, s2)) * Mathf.Rad2Deg;   // 0 = straight
        // SIFAS's joint 2 spans about -38..+126 deg (NativeLimits). The arcade leaves that range both ways: folded forward past
        // 180 (10003 c6 51.33 s: 178 -> -178, seen to ~196) and bent back (10013 c8 67.0 s: -103). The angle is unwrapped at
        // the middle of the impossible arc (126..322 deg -> 224 = -136), so both stay continuous; a backward bend is left
        // alone (curl < 0.5: no opening). Unwrapping at -90 read c8's backward bend as a fold, opened it, and dropped the
        // opening 44 deg in one frame when the curl crossed -90.
        if (curl < -136f) curl += 360f;
        if (curl < 0.5f) return -1f;   // straight or bent back: nothing to open
        // Only a finger that is THROUGH the palm needs opening (then to fingerClear). Resting closer than fingerClear on the palm
        // side is a normal fist (SIFAS's own dances: HPT 10 samples under 5 mm); opening those, with the need widened and
        // smoothed, pulled fists open where the arcade folds a finger past 180 deg, and opening further pushed the tip into the
        // palm (10013 c3 97.1-97.3 s: 0.5 cm on the palm side -> -0.9 cm, measure/work/ring_cmp.py).
        if (clear(p3, p4) >= 0f) return 0f;
        var ax = axis;
        System.Func<float, float> at = th => { var R = Quaternion.AngleAxis(-th, ax); return clear(c + R * (p3 - c), c + R * (p4 - c)); };
        // The SMALLEST opening that clears: scan up from 0 in 2 deg steps, then bisect inside the step. A bisection over 0..curl
        // assumed the clearance grows as the finger opens; it does not where the arcade folds a finger past 180 deg (the tip
        // passes through the palm on the way to straight), and it landed inside the palm (10013 c3 97.3 s: opened 133 deg,
        // -0.8 cm, where 3 deg cleared). No step clears (the hand itself is in the way even straight): no opening.
        // Also none when clearing needs more than fingerOpenMax: a finger opened that far no longer reads as part of the fist
        // (10013 c3 97.1-97.4 s: the pinky, 150 deg into a fist and 0.5 cm through, cleared only 5 deg from straight), and a few
        // mm through the palm inside a closed fist is hidden by the fist.
        float lo = 0f, hi = -1f, lim = Mathf.Min(curl, fingerOpenMax);
        for (float th = 2f; ; th += 2f)
        {
            if (th > lim) th = lim;
            if (at(th) >= fingerClear) { hi = th; break; }
            lo = th;
            if (th >= lim) break;
        }
        if (hi < 0f) return 0f;
        for (int it = 0; it < 6; it++) { float mid = (lo + hi) * 0.5f; if (at(mid) >= fingerClear) hi = mid; else lo = mid; }
        return hi;
    }

    static readonly float fingerRate = FArg("-arcfingerrate", 6f);
    static readonly float fingerOpenMax = FArg("-arcfingermax", 45f);   // deg: largest opening FingerClear makes (FingerNeedP)

    // Hand bake (BAKE_PLAN.md). The finger and thumb fixes depend only on the
    // pose of the fingers in the hand, which is the arcade's per frame (every later layer moves the hand as a whole), so their
    // needs are computed once per song at load: every arcade frame, hands posed alone. A need a(f) >= 0 is then widened and
    // smoothed (SmoothNeed): s(f) >= a(f) on every frame, it starts before the contact and has no lag, and it cannot flick
    // faster than the window. Thumb: frames needing a turn are grouped into episodes, and each episode keeps ONE direction
    // (the one whose largest needed turn over the episode is smallest), so the direction never jumps inside an episode and
    // the amount is 0 at both ends. Fingers first (the thumb clears the opened fingers), then the thumb.
    static readonly int bakeW = Mathf.Max(1, (int)FArg("-arcbakew", 6f));   // smoothing half window, arcade frames (0.1 s)
    // m(f) = max of a over f-W..f+W; c = the lowest curve >= m whose slope is at most `rate` deg per frame
    // (c(f) = max over g of m(g) - rate |f - g|); s(f) = Hann-weighted mean of c over f-W..f+W. Every c(g) in the window of f
    // is >= m(g), a max over a range containing f, so s(f) >= a(f); and a mean of a curve with slope <= rate has slope <= rate.
    // Without the slope limit a large need (fingers: up to ~100 deg) came in over 2W frames, 10-15 deg per frame (pops).
    static float[] SmoothNeed(float[] a, int W, float rate)
    {
        int n = a.Length; var mx = new float[n]; var s = new float[n]; var w = new float[2 * W + 1];
        for (int k = -W; k <= W; k++) w[k + W] = 0.5f * (1f + Mathf.Cos(Mathf.PI * k / (W + 1)));
        for (int i = 0; i < n; i++) { float v = 0f; for (int j = Mathf.Max(0, i - W); j <= Mathf.Min(n - 1, i + W); j++) v = Mathf.Max(v, a[j]); mx[i] = v; }
        for (int i = 1; i < n; i++) mx[i] = Mathf.Max(mx[i], mx[i - 1] - rate);
        for (int i = n - 2; i >= 0; i--) mx[i] = Mathf.Max(mx[i], mx[i + 1] - rate);
        for (int i = 0; i < n; i++)
        {
            float sum = 0f, ws = 0f;
            for (int k = -W; k <= W; k++) { int j = i + k; if (j < 0 || j >= n) continue; sum += w[k + W] * mx[j]; ws += w[k + W]; }
            s[i] = ws > 0f ? sum / ws : 0f;
        }
        return s;
    }
    // SmoothNeed's dual: min over the window, then the Hann mean. Never above a (each value is a mean of minima over windows
    // that hold it), never steeper than a, and no corners (a corner of a turns into a curve over 2W + 1 frames).
    static float[] SmoothUnder(float[] a, int W)
    {
        int n = a.Length; var mn = new float[n]; var s = new float[n]; var w = new float[2 * W + 1];
        for (int k = -W; k <= W; k++) w[k + W] = 0.5f * (1f + Mathf.Cos(Mathf.PI * k / (W + 1)));
        for (int i = 0; i < n; i++) { float v = float.MaxValue; for (int j = Mathf.Max(0, i - W); j <= Mathf.Min(n - 1, i + W); j++) v = Mathf.Min(v, a[j]); mn[i] = v; }
        for (int i = 0; i < n; i++)
        {
            float sum = 0f, ws = 0f;
            for (int k = -W; k <= W; k++) { int j = i + k; if (j < 0 || j >= n) continue; sum += w[k + W] * mn[j]; ws += w[k + W]; }
            s[i] = ws > 0f ? sum / ws : 0f;
        }
        return s;
    }

    // Hand bake cache: cNN.<key>.hands per member (BakeCachePath, BakeSlot). The bake is a pure function of the posed hand points
    // (PS, PR, PT), the arcade rows it reads (BakeKey), the side's has / hinge tables, the bake parameters in BakeKeyParams and
    // the code, so the key is SHA-256 over exactly those (the code as the hash of this file, BakeSource; see the top of the
    // file: everything the bake runs must live here). Key mismatch, a missing or unreadable file:
    // bake as before and rewrite the file (temp file + move / replace; a failed write only logs). -arcbakecache 0 = off,
    // verify = always bake, then compare with the cached result bit for bit (log only, the file is not written).
    static readonly string bakeCacheMode = Arg("-arcbakecache") ?? "1";
    // Loading (user 2026-11-21): one cache file per key, cNN.<key prefix>.hands, instead of one cNN.hands that every other
    // build (they share Arcade/ through junctions), outfit or option rewrote, so the player's own entry was gone at its next
    // play (the user's log: every member baked at every MV). The newest BakeSlots files per member are kept (a hit refreshes
    // its time); older ones are deleted. The old cNN.hands is no longer read or written.
    // Per build (merge round 2026-11-27, agent D): the files now live in <player dir>/BakeCache/<data folder>/ (editor:
    // <project>/Library/BakeCache), not in Arcade/<live>/. The eviction was already least-recently-used, but every build with
    // another bake source has its own key (BakeSource), and the test builds of a round share Arcade/ through junctions: four or
    // more builds playing a song took turns evicting each other's entry, the installed player's included (all 14 gate songs
    // were at 3 of 3 slots). Per build, only that build's own keys (bake options, see BakeKeyParams) compete for its slots,
    // and a test build's cache goes away with its folder. buildwin.sh keeps BakeCache across rebuilds (an unchanged
    // ArcDanceBake.cs keeps its key; 12-10: was all of ArcDance.cs, so any ArcDance edit baked every song again).
    const int BakeSlots = 3;

    static string BakeSlot(string cacheFile, byte[] key)
    {
        var dir = Path.GetDirectoryName(cacheFile); var stem = Path.GetFileNameWithoutExtension(cacheFile);
        var cf = Path.Combine(dir, stem + "." + System.BitConverter.ToString(key, 0, 6).Replace("-", "").ToLowerInvariant() + ".hands");
        try
        {
            Directory.CreateDirectory(dir);
            if (File.Exists(cf)) File.SetLastWriteTimeUtc(cf, System.DateTime.UtcNow);
            var cfName = Path.GetFileName(cf);
            var old = new DirectoryInfo(dir).GetFiles(stem + ".????????????.hands").Where(x => !string.Equals(x.Name, cfName, System.StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(x => x.LastWriteTimeUtc).Skip(BakeSlots - 1);
            // one at a time: a file another player of this build has open stays (next time), the others still go
            foreach (var x in old) try { x.Delete(); } catch (System.Exception e) { Debug.LogWarning("[ARC] bake cache " + x.FullName + " not deleted: " + e.Message); }
        }
        catch (System.Exception e) { Debug.LogWarning("[ARC] bake cache slots in " + dir + ": " + e.Message); }
        return cf;
    }
    // The arguments BakeHandsMath reads (fingerClear, fingerRate, fingerOpenMax, thumbClear, thumbRate, bakeW, through
    // FingerNeedP / PalmClear / ThumbSearchP / SmoothNeed). Everything else that changes the bake changes the posed points
    // (PS / PR, hashed). A list of the -arc* flags to skip missed ~20 others (outfit, swing, IK, HD, ...) and every one of
    // them re-baked all hands (audit A-39k); a parameter the bake starts to read must be added here. Hashed as the resolved
    // values (OT-01): "-arcfinger 0.50", a repeated flag or the default spelled out give the same key as the default.
    // thumbPlane is always written (12-10; it was left out at 0 so that older keys still matched: the key format changed
    // with hands5 anyway, and a field that is sometimes absent shifts every byte after it).
    static void BakeKeyParams(BinaryWriter w) { w.Write(fingerClear); w.Write(fingerRate); w.Write(fingerOpenMax); w.Write(thumbClear); w.Write(thumbRate); w.Write(bakeW); w.Write(thumbTip); w.Write(thumbTipDev); w.Write(thumbTipRate); w.Write(thumbTipOther); w.Write(thumbAimCap); w.Write(thumbAimKnee); w.Write(fistCurl); w.Write(thumbAxisW); w.Write(thumbPlane); }
    // Hashed as the fields are produced through one 64 KB buffer. Loading (user 2026-11-21): the old MemoryStream of the
    // whole ~6 MB per member, built by nine bake threads at once, made the key take 0.8-1.4 s instead of ~0.1 s
    // (allocation-bound: the GC serializes them).
    static string bakeSource;
    static string BakeSource
    {
        get
        {
            if (bakeSource != null) return bakeSource;
            var t = Resources.Load<TextAsset>("bake_src");
            bakeSource = t != null && t.text.Trim().Length > 0 ? "src:" + t.text.Trim() : "guid:" + Application.buildGUID;
            return bakeSource;
        }
    }
    static byte[] BakeKey(Member m, Vector3[][] PS, Quaternion[][] PR, Quaternion[][] PT, int F)
    {
        using (var h = System.Security.Cryptography.SHA256.Create())
        using (var ms = new MemoryStream(1 << 16))
        using (var w = new BinaryWriter(ms))
        {
            var buf = new byte[1 << 16]; var fl = new float[1 << 14]; int nf = 0; var sh = new short[1 << 15]; int nsh = 0;
            System.Action flushW = () => { w.Flush(); if (ms.Length > 0) { var b = ms.GetBuffer(); h.TransformBlock(b, 0, (int)ms.Length, null, 0); ms.SetLength(0); } };
            System.Action flushF = () => { if (nf == 0) return; System.Buffer.BlockCopy(fl, 0, buf, 0, nf * 4); h.TransformBlock(buf, 0, nf * 4, null, 0); nf = 0; };
            System.Action<float> put = x => { fl[nf++] = x; if (nf == fl.Length) flushF(); };
            System.Action flushS = () => { if (nsh == 0) return; System.Buffer.BlockCopy(sh, 0, buf, 0, nsh * 2); h.TransformBlock(buf, 0, nsh * 2, null, 0); nsh = 0; };
            // the bake code: a hash of this file written at build time (BuildScript.MakeBakeSource), so only a change to the
            // bake's own source re-bakes; without it (editor play, an older build script) the build's GUID, new per build
            // hands5 (12-10): the code hash covers ArcDanceBake.cs only; PT, the bone names and the arcade hand rows are hashed
            w.Write("hands5"); w.Write(BakeSource); w.Write(F); w.Write(HP);   // the file holds thumbZ (hands4)
            BakeKeyParams(w);
            // ThumbAimRaw also reads the arcade bind data (dir, side, length) of the rows, found by name
            foreach (var b in m.bones) { w.Write(b.len); w.Write(b.dir.x); w.Write(b.dir.y); w.Write(b.dir.z); w.Write(b.side.x); w.Write(b.side.y); w.Write(b.side.z); w.Write(b.name ?? ""); }
            // ... and the arcade dance rotations (m.q) of its rows (Hand, HandThumb1..3, HandIndex1..3 per side): every row
            // whose name holds "Hand" (12-10: before, only through PS / PR, which a twist about a segment leaves unchanged).
            // A row the bake starts to read that has no "Hand" in its name must be added here.
            w.Write(m.nb); w.Write(m.q != null);
            if (m.q != null)
            {
                var rows = Enumerable.Range(0, m.bones.Length).Where(b => m.bones[b].name != null && m.bones[b].name.Contains("Hand")).ToArray();
                foreach (int b in rows) w.Write(b);
                flushW();
                for (int f = 0; f < F; f++)
                    foreach (int b in rows) { int o = (f * m.nb + b) * 4; for (int k = 0; k < 4; k++) { sh[nsh++] = m.q[o + k]; if (nsh == sh.Length) flushS(); } }
                flushS();
            }
            // ThumbTip's two-hands test reads the arcade wrist anchors and the member scale
            w.Write(m.scale); w.Write(m.anc != null);
            if (m.anc != null) for (int i = 0; i < F; i++) { var d = m.anc[i * 5 + 3] - m.anc[i * 5 + 4]; w.Write(d.x); w.Write(d.y); w.Write(d.z); }
            for (int s = 0; s < 2; s++)
            {
                var sd = m.side[s]; w.Write(sd.palmOk);
                for (int f = 0; f < 5; f++) { w.Write(sd.hinge[f].x); w.Write(sd.hinge[f].y); w.Write(sd.hinge[f].z); for (int k = 0; k < 5; k++) w.Write(sd.has[f, k]); }
                w.Write(PS[s] != null);
                if (PS[s] == null) continue;
                flushW();
                if (!System.BitConverter.IsLittleEndian) throw new System.NotSupportedException("big-endian");
                foreach (var v in PS[s]) { put(v.x); put(v.y); put(v.z); }
                foreach (var q in PR[s]) { put(q.x); put(q.y); put(q.z); put(q.w); }
                // Thumb1's world rotation (ThumbAimRaw, the aim's Thumb2 turn): not implied by PS (a twist about the thumb)
                foreach (var q in PT[s]) { put(q.x); put(q.y); put(q.z); put(q.w); }
                flushF();
            }
            flushW();
            h.TransformFinalBlock(buf, 0, 0);
            return h.Hash;
        }
    }
    static void WriteArr(BinaryWriter w, float[] a) { w.Write(a != null); if (a == null) return; w.Write(a.Length); foreach (var x in a) w.Write(x); }
    static float[] ReadArr(BinaryReader r, int expectLen)
    {
        if (!r.ReadBoolean()) return null;
        int n = r.ReadInt32();
        if (n < 0 || (expectLen >= 0 && n != expectLen) || (long)n * 4L > r.BaseStream.Length - r.BaseStream.Position) throw new InvalidDataException("bad array length " + n);
        var a = new float[n]; for (int i = 0; i < n; i++) a[i] = r.ReadSingle(); return a;
    }
    static void BakeSave(Member m, string cf, byte[] key, int F)
    {
        var tmp = cf + "." + System.Diagnostics.Process.GetCurrentProcess().Id + "." + System.Threading.Thread.CurrentThread.ManagedThreadId + ".tmp";
        try
        {
            using (var w = new BinaryWriter(File.Create(tmp)))
            {
                w.Write(key);
                for (int s = 0; s < 2; s++)
                {
                    var sd = m.side[s]; w.Write(sd.openS != null);
                    if (sd.openS != null) { w.Write(sd.openS.Length); foreach (var a in sd.openS) WriteArr(w, a); }
                    WriteArr(w, sd.thumbX); WriteArr(w, sd.thumbY); WriteArr(w, sd.thumbB); WriteArr(w, sd.thumbA); WriteArr(w, sd.thumbZ);
                }
            }
            // atomic (merge round, agent D): Delete + Move left a moment with no file, a player of the same build reading then
            // baked again. Move when there is none, else Replace (one rename: a reader sees the old or the new file, never
            // none or part of one); a Move that loses the race to another player's write falls back to Replace.
            if (!File.Exists(cf)) { try { File.Move(tmp, cf); return; } catch (IOException) { if (!File.Exists(cf)) throw; } }
            File.Replace(tmp, cf, null);
        }
        catch (System.Exception e) { Debug.LogWarning("[ARC] member " + m.slot + ": bake cache not written (" + e.Message + ")"); try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
    }
    // reads cf into (openS, thumbX, thumbY) per side; false when missing, unreadable or the key differs
    static bool BakeRead(string cf, byte[] key, int F, out float[][][] openS, out float[][] tx, out float[][] ty, out float[][] tb, out float[][] ta, out float[][] tz)
    {
        openS = new float[2][][]; tx = new float[2][]; ty = new float[2][]; tb = new float[2][]; ta = new float[2][]; tz = new float[2][];
        try
        {
            if (!File.Exists(cf)) return false;
            using (var r = new BinaryReader(File.OpenRead(cf)))
            {
                var k = r.ReadBytes(key.Length);
                if (k.Length != key.Length || !k.SequenceEqual(key)) return false;
                for (int s = 0; s < 2; s++)
                {
                    if (r.ReadBoolean())
                    {
                        int nf = r.ReadInt32();
                        if (nf != 5) return false;
                        openS[s] = new float[nf][]; for (int f = 0; f < nf; f++) openS[s][f] = ReadArr(r, F);
                    }
                    tx[s] = ReadArr(r, F); ty[s] = ReadArr(r, F); tb[s] = ReadArr(r, F); ta[s] = ReadArr(r, F * 6); tz[s] = ReadArr(r, F);
                }
                if (r.BaseStream.Position != r.BaseStream.Length) return false;
            }
            return true;
        }
        catch (System.Exception e) { Debug.LogWarning("[ARC] bake cache " + cf + " unreadable, baked again (" + e.Message + ")"); return false; }
    }
    static bool BakeLoad(Member m, string cf, byte[] key, int F)
    {
        float[][][] o; float[][] tx, ty, tb, ta, tz;
        if (!BakeRead(cf, key, F, out o, out tx, out ty, out tb, out ta, out tz)) return false;
        for (int s = 0; s < 2; s++) { m.side[s].openS = o[s]; m.side[s].thumbX = tx[s]; m.side[s].thumbY = ty[s]; m.side[s].thumbB = tb[s]; m.side[s].thumbA = ta[s]; m.side[s].thumbZ = tz[s]; }
        return true;
    }
    static string BakeVerify(Member m, string cf, byte[] key, int F)
    {
        float[][][] o; float[][] tx, ty, tb, ta, tz;
        if (!BakeRead(cf, key, F, out o, out tx, out ty, out tb, out ta, out tz)) return "no cache with this key";
        System.Func<float[], float[], bool> eq = (a, b) => a == null ? b == null : b != null && a.Length == b.Length && System.Linq.Enumerable.Range(0, a.Length).All(i => System.BitConverter.ToInt32(System.BitConverter.GetBytes(a[i]), 0) == System.BitConverter.ToInt32(System.BitConverter.GetBytes(b[i]), 0));
        for (int s = 0; s < 2; s++)
        {
            var sd = m.side[s];
            if ((sd.openS == null) != (o[s] == null) || (sd.openS != null && (sd.openS.Length != o[s].Length || Enumerable.Range(0, sd.openS.Length).Any(f => !eq(sd.openS[f], o[s][f])))))
                return "DIFFERENT (side " + s + " fingers)";
            if (!eq(sd.thumbX, tx[s]) || !eq(sd.thumbY, ty[s]) || !eq(sd.thumbB, tb[s]) || !eq(sd.thumbA, ta[s]) || !eq(sd.thumbZ, tz[s])) return "DIFFERENT (side " + s + " thumb)";
        }
        return "identical";
    }
    static void BakeHandsMath(Member m, Vector3[][] PS, Quaternion[][] PR, Quaternion[][] PT, int F, System.Diagnostics.Stopwatch sw, long snapMs)
    {
        var openS = new float[2][][]; var thumbX = new float[2][]; var thumbY = new float[2][]; var thumbZ = new float[2][]; var thumbB = new float[2][]; var thumbA = new float[2][];
        for (int s = 0; s < 2; s++) if (PS[s] != null) { openS[s] = new float[5][]; for (int f = 0; f < 5; f++) openS[s][f] = new float[F]; }
        // Loading (user 2026-11-21): the two hands are independent (pass B of a side reads only that side's pass A), so the
        // right hand runs on a second worker thread while this one does the left. Per-side counts, summed for the log.
        var cnt = new int[2, 3];   // [side, finger needs / over 30 deg / thumb episodes]
        var tms = new long[2, 5];   // [side, thumb aim ms / clearance search ms / episodes ms / share caps ms / passes]
        System.Action<int> bakeSide = s =>
        {
        // pass A: finger needs
        int nFing = 0, nFing30 = 0;
        if (fingerClear > 0f && PS[s] != null)
            {
                for (int f = 1; f < 5; f++)
                {
                    var need = new float[F];
                    for (int i = 0; i < F; i++) { Vector3 ax; float curl; need[i] = Mathf.Max(0f, FingerNeedP(m.side[s], PS[s], i * HP, s, f, out ax, out curl)); }
                    foreach (var x in need) { if (x > 0f) nFing++; if (x > 30f) nFing30++; }
                    openS[s][f] = SmoothNeed(need, bakeW, fingerRate);
                }
            }
        // pass B: thumb, with the smoothed finger opening applied as FingerClear applies it
        int nThumbEp = 0;
        if (thumbClear > 0f && PS[s] != null)
        {
            float[] ta = new float[16], tc = new float[16]; var seg = new Vector3[18]; var P = new Vector3[HP];
            // The turn is baked as a vector in the thumb's (u, v) plane: each episode's need is smoothed on its own (SmoothNeed:
            // it reaches 2W past the episode plus need / rate frames of slope tail) and added as amount x its direction. Nearby
            // episodes overlap and blend; there is no frame where the direction switches while the turn is not 0 (a direction
            // index per frame did, at 26-44 frames between episodes: up to 16 deg in one frame, REVIEW_FABLE2 3; before that the
            // tail was cut where the next episode's direction began, AUDIT_FABLE 7). Episodes still merge within 4W + 1 frames
            // (merging over the tails too gave nearby episodes one shared direction: gate 10003 c4 thumb_near 6 -> 12).
            int gap = 4 * bakeW + 1;
            {
                var sd = m.side[s];
                var amt = new float[F * 16]; var cost = new float[F * 16]; var needs = new bool[F];
                // Bake speed (merge round, agent D; thumb_fist/NOTES.md): opened() ran FingerNeedP on all four fingers of every
                // frame it was called for, several times per frame and pass, where almost no frame opens a finger (10089:
                // 0-6 need frames of 9240). open = Min(curl, openS) <= openS, so a finger whose openS is <= 1e-3 is skipped
                // below whatever FingerNeedP says (NaN curl: Min gives openS); FingerNeedP has no side effects. Frames with no
                // such finger are the plain copy. Same points, bit for bit.
                bool[] opn = null;
                if (fingerClear > 0f)
                {
                    opn = new bool[F];
                    for (int i = 0; i < F; i++) for (int f = 1; f < 5; f++) if (!(openS[s][f][i] <= 1e-3f)) { opn[i] = true; break; }
                }
                System.Action<int> opened = i =>   // frame i's hand points into P, fingers opened as FingerClear opens them
                {
                    System.Array.Copy(PS[s], i * HP, P, 0, HP);
                    if (fingerClear > 0f && opn[i])
                        for (int f = 1; f < 5; f++)
                        {
                            if (openS[s][f][i] <= 1e-3f) continue;
                            Vector3 ax; float curl;
                            if (FingerNeedP(sd, PS[s], i * HP, s, f, out ax, out curl) < 0f) continue;
                            float open = Mathf.Min(curl, openS[s][f][i]);
                            if (open <= 1e-3f) continue;
                            var R = Quaternion.AngleAxis(-open, ax); var c = P[HJ(f, 2)];
                            for (int k = 3; k <= 4; k++) P[HJ(f, k)] = c + R * (P[HJ(f, k)] - c);
                        }
                };
                // the aim first (ThumbAimRaw, ThumbAimApply): ThumbClear's search and the ThumbTip curl below see the aimed thumb. Then the
                // turn ThumbClear bakes (one direction per episode, smoothed: more than the single-frame turn the aim's share
                // test assumed) can take a thumb segment past thumbAimCap off the copy's (arcade) direction together with the aim; on those
                // frames the share is capped so that every segment stays within it under that turn, and the search and the episodes
                // are redone (on the frames whose aim changed), at most four times (the caps shrink about 5x per pass, 10003:
                // largest share drop 0.33-0.78, then 0.05-0.13, 0.01-0.03, under 0.008; the last pass applies that). Where the
                // aimed thumb comes nearer the other hand than thumbTipOther (or than without the aim), the aim is eased off on
                // those frames alone (oCut / oMul, below), not by the episode's share
                AimRaw raw = null; float[] aimA = null, aimF = null, shMax = null, shOut, cA = null, cX = null, cY = null, oCut = null, oMul = null; Vector3[] cR = null; var X = new float[F]; var Y = new float[F]; int nEp = 0;
                System.Action<int> aimed = i =>
                {
                    opened(i);
                    if (aimA == null) return;
                    int o = i * 6; var pr = PR[s][i];
                    AimP(P, pr * new Vector3(aimA[o], aimA[o + 1], aimA[o + 2]), PT[s][i] * new Vector3(aimA[o + 3], aimA[o + 4], aimA[o + 5]));
                };
                var swT = new System.Diagnostics.Stopwatch();
                // Bake speed (agent D): an episode's turn (below) reads only needs / amt / cost on its frames and the aimed
                // points of the frames of its tail window [tlo, thi]; each of those changes only on a frame whose aim changed
                // (the clearance search redoes exactly those). An episode with the same first and last frame as in the last
                // pass and no changed frame in its window has the same direction and curve: added again from epC, in the same
                // order, as the same floats. chgN: prefix count of the frames redone this pass.
                var chgN = new int[F + 1]; var epC = new Dictionary<int, EpBake>();
                // -arcthumbaxis: the aimed thumb's direction (Thumb1 -> tip) in Thumb1's parent space per frame, median-filtered (per
                // component, +-thumbAxisW frames) and normalised; ThumbClear's axes on frame i are built from RS[i] (ThumbFrameP rFix).
                // Recomputed after each pass's aim (it follows the aimed thumb); a frame whose RS changed is searched again like one
                // whose aim changed (its axes changed). null = the frame's own direction (as before).
                Vector3[] RS = null, rsRaw = thumbAxisW > 0 ? new Vector3[F] : null;
                System.Func<int, Vector3> rF = i => RS != null ? RS[i] : Vector3.zero;
                for (int pass = 0; ; pass++)
                {
                    var prevA = aimA; var prevRS = RS;
                    swT.Restart(); if (pass == 0) raw = ThumbAimRaw(m, s, PS, PR, PT, F, opened, P); aimF = ThumbAimApply(raw, F, shMax, out shOut); aimA = AimEase(aimF, oMul, F); tms[s, 0] += swT.ElapsedMilliseconds; swT.Restart();
                    if (rsRaw != null)
                    {
                        var rn = new Vector3[F]; var cs = new float[2 * thumbAxisW + 1];
                        for (int i = 0; i < F; i++) { aimed(i); var d = Quaternion.Inverse(PR[s][i]) * (P[HJ(0, 4)] - P[HJ(0, 1)]); rsRaw[i] = d.sqrMagnitude > 1e-10f ? d.normalized : Vector3.zero; }
                        for (int i = 0; i < F; i++)
                        {
                            var acc = Vector3.zero;
                            // the window's median per component: a there-and-back of up to thumbAxisW frames goes, a move stays
                            int lo = Mathf.Max(0, i - thumbAxisW), hi = Mathf.Min(F - 1, i + thumbAxisW), nn = hi - lo + 1;
                            for (int c = 0; c < 3; c++) { for (int j = lo; j <= hi; j++) cs[j - lo] = rsRaw[j][c]; System.Array.Sort(cs, 0, nn); acc[c] = (nn & 1) == 1 ? cs[nn / 2] : 0.5f * (cs[nn / 2 - 1] + cs[nn / 2]); }
                            rn[i] = acc.sqrMagnitude > 1e-10f ? acc.normalized : rsRaw[i];
                        }
                        RS = rn;
                    }
                    for (int i = 0; i < F; i++)
                    {
                        chgN[i + 1] = chgN[i];
                        if (prevA != null && aimA != null && (RS == null || (prevRS != null && SameV(prevRS[i], RS[i])))) { bool same = true; for (int k = 0; k < 6; k++) if (prevA[i * 6 + k] != aimA[i * 6 + k]) { same = false; break; } if (same) continue; }
                        chgN[i + 1]++;
                        aimed(i); needs[i] = false;
                        float c0 = ThumbSearchP(sd, P, 0, PR[s][i], s, ta, tc, seg, rF(i));
                        if (c0 >= thumbClear) continue;
                        needs[i] = true; System.Array.Copy(ta, 0, amt, i * 16, 16); System.Array.Copy(tc, 0, cost, i * 16, 16);
                    }
                    tms[s, 1] += swT.ElapsedMilliseconds; swT.Restart(); System.Array.Clear(X, 0, F); System.Array.Clear(Y, 0, F); nEp = 0;
                    int i0 = 0;
                    while (true)
                    {
                        while (i0 < F && !needs[i0]) i0++;
                        if (i0 >= F) break;
                        int e = i0;
                        for (int j = i0 + 1; j < F; j++) { if (needs[j]) e = j; else if (j - e > gap) break; }
                        EpBake ec;
                        if (epC.TryGetValue(i0, out ec) && ec.pass == pass - 1 && ec.e == e && chgN[ec.thi + 1] - chgN[ec.tlo] == 0)
                        {
                            for (int i = ec.lo; i <= ec.hi; i++) { X[i] += ec.se[i - ec.lo] * ec.cx; Y[i] += ec.se[i - ec.lo] * ec.cy; }
                            ec.pass = pass; nEp++; i0 = e + 1; continue;
                        }
                        // the direction: the least worst cost over the episode's frames, and over the frames its smoothed turn
                        // reaches without needing it (the tails): a tail turn that takes a clear Thumb3 / tip under thumbClear
                        // costs as an unreached clearance does (10011 c1 52.1 s, c6 86.4 s: a tail of 13-23 deg swung a clear
                        // thumb, 1.3-1.5 cm, into Index1, 0.1-0.7 cm)
                        float mAll = 0f; for (int i = i0; i <= e; i++) if (needs[i]) for (int d = 0; d < 16; d++) mAll = Mathf.Max(mAll, amt[i * 16 + d]);
                        int tpad = 3 * bakeW + Mathf.CeilToInt(mAll / Mathf.Max(thumbRate, 0.1f)) + 1;
                        int tlo = Mathf.Max(0, i0 - tpad), thi = Mathf.Min(F - 1, e + tpad), tn = thi - tlo + 1;
                        var tOk = new bool[tn]; var tB = new Vector3[tn * 3]; var tU = new Vector3[tn]; var tV = new Vector3[tn]; var tC = new float[tn]; var tS = new Vector3[tn * 18]; var tNs = new int[tn];
                        for (int i = tlo; i <= thi; i++)
                        {
                            int j = i - tlo;
                            aimed(i); Vector3 bu, bv;
                            if (!ThumbFrameP(sd, P, 0, PR[s][i], s, out bu, out bv, rF(i))) continue;
                            int ns = 0; for (int g = 1; g <= 3; g++) { bool ok = true; for (int k = 1; k <= 4; k++) if (!sd.has[g, k]) ok = false; if (!ok) break; for (int k = 1; k <= 3; k++) { tS[j * 18 + ns++] = P[HJ(g, k)]; tS[j * 18 + ns++] = P[HJ(g, k + 1)]; } }
                            System.Array.Copy(tS, j * 18, seg, 0, ns);
                            tB[j * 3] = P[HJ(0, 1)]; tB[j * 3 + 1] = P[HJ(0, 3)]; tB[j * 3 + 2] = P[HJ(0, 4)]; tNs[j] = ns;
                            tC[j] = Mathf.Min(SegClear(tB[j * 3 + 1], seg, ns), SegClear(tB[j * 3 + 2], seg, ns));
                            tU[j] = PR[s][i] * bu; tV[j] = PR[s][i] * bv; tOk[j] = true;
                        }
                        int bd = 0; float bc = float.MaxValue; var aeT = new float[tn];
                        for (int d = 0; d < 16; d++)
                        {
                            float mc = 0f; for (int i = i0; i <= e; i++) if (needs[i]) mc = Mathf.Max(mc, cost[i * 16 + d]);
                            if (mc >= bc) continue;
                            System.Array.Clear(aeT, 0, tn); for (int i = i0; i <= e; i++) if (needs[i]) aeT[i - tlo] = amt[i * 16 + d];
                            var seT = SmoothNeed(aeT, bakeW, thumbRate);
                            for (int j = 0; j < tn && mc < bc; j++)
                            {
                                if (!tOk[j] || seT[j] < 1e-3f) continue;
                                float phd = d * Mathf.PI / 8f; var q = Quaternion.AngleAxis(seT[j], Mathf.Cos(phd) * tU[j] + Mathf.Sin(phd) * tV[j]);
                                System.Array.Copy(tS, j * 18, seg, 0, tNs[j]); Vector3 b1 = tB[j * 3];
                                float c = Mathf.Min(SegClear(b1 + q * (tB[j * 3 + 1] - b1), seg, tNs[j]), SegClear(b1 + q * (tB[j * 3 + 2] - b1), seg, tNs[j]));
                                float want = Mathf.Min(thumbClear, tC[j]);
                                if (needs[tlo + j])
                                {   // a frame that needs a turn itself gets at least the clearance its own turn along d
                                    // gives; the smoothed curve (window max, thumbRate slope) can be far above that turn where the
                                    // need drops fast and turn the thumb back into the fingers (10013 c5 L 90.67-90.75 s: the
                                    // arcade fist opens in 4 frames, the 30 deg turn kept at 3 deg/frame takes Thumb3 / the tip from
                                    // 0.2-1.0 cm unturned to 0.10-0.57 cm off the opening index)
                                    float aj = amt[(tlo + j) * 16 + d]; var qj = Quaternion.AngleAxis(aj, Mathf.Cos(phd) * tU[j] + Mathf.Sin(phd) * tV[j]);
                                    want = Mathf.Min(thumbClear, Mathf.Min(SegClear(b1 + qj * (tB[j * 3 + 1] - b1), seg, tNs[j]), SegClear(b1 + qj * (tB[j * 3 + 2] - b1), seg, tNs[j])));
                                }
                                if (c < want - 1e-4f) mc = Mathf.Max(mc, 30f + 100f * 100f * (want - c));
                            }
                            if (mc < bc) { bc = mc; bd = d; }
                        }
                        float ma = 0f;
                        for (int i = i0; i <= e; i++) if (needs[i]) ma = Mathf.Max(ma, amt[i * 16 + bd]);
                        // the episode alone, on a window wide enough for its whole smoothed curve (2W + slope tail, both sides)
                        int pad = 3 * bakeW + Mathf.CeilToInt(ma / Mathf.Max(thumbRate, 0.1f)) + 1;
                        int lo = Mathf.Max(0, i0 - pad), hi = Mathf.Min(F - 1, e + pad);
                        var ae = new float[hi - lo + 1];
                        for (int i = i0; i <= e; i++) if (needs[i]) ae[i - lo] = amt[i * 16 + bd];
                        var se = SmoothNeed(ae, bakeW, thumbRate); float ph = bd * Mathf.PI / 8f, cx = Mathf.Cos(ph), cy = Mathf.Sin(ph);
                        for (int i = lo; i <= hi; i++) { X[i] += se[i - lo] * cx; Y[i] += se[i - lo] * cy; }
                        epC[i0] = new EpBake { pass = pass, e = e, tlo = tlo, thi = thi, lo = lo, hi = hi, se = se, cx = cx, cy = cy };
                        nEp++; i0 = e + 1;
                    }
                    tms[s, 2] += swT.ElapsedMilliseconds; swT.Restart();
                    if (aimA == null || pass == 4) { tms[s, 4]++; break; }
                    bool capped = false; var Pu = new Vector3[HP]; var OSc = PS[1 - s]; var osegC = new Vector3[30];
                    if (cA == null) { cA = new float[F * 6]; cX = new float[F]; cY = new float[F]; cR = new Vector3[F]; for (int i = 0; i < F; i++) cX[i] = float.NaN; }
                    for (int i = 0; i < F; i++)
                    {
                        float a = Mathf.Sqrt(X[i] * X[i] + Y[i] * Y[i]);
                        // every aimed frame, with or without a clearance turn: the episode's fixed turns (medians of Thumb1's
                        // and Thumb2's own turns, from different frames) can together take a segment past the cap alone
                        if (shOut[i] <= 1e-4f) continue;
                        // a frame whose aim and clearance turn (and its axes, -arcthumbaxis) are those it was capped under before gets the same cap
                        bool seen = cX[i] == X[i] && cY[i] == Y[i] && (RS == null || SameV(cR[i], RS[i])); for (int k = 0; k < 6 && seen; k++) if (cA[i * 6 + k] != aimA[i * 6 + k]) seen = false;
                        if (seen) continue;
                        cX[i] = X[i]; cY[i] = Y[i]; System.Array.Copy(aimA, i * 6, cA, i * 6, 6); if (RS != null) cR[i] = RS[i];
                        var pr = PR[s][i]; var T = Quaternion.identity;
                        if (a >= 1e-3f)
                        {
                            aimed(i); Vector3 bu, bv;
                            if (!ThumbFrameP(sd, P, 0, pr, s, out bu, out bv, rF(i))) continue;
                            T = Quaternion.AngleAxis(a, pr * ((X[i] * bu + Y[i] * bv) / a));
                        }
                        opened(i); System.Array.Copy(P, Pu, HP);
                        Vector3 v1w = pr * new Vector3(aimA[i * 6], aimA[i * 6 + 1], aimA[i * 6 + 2]), l2w = PT[s][i] * new Vector3(aimA[i * 6 + 3], aimA[i * 6 + 4], aimA[i * 6 + 5]);
                        System.Func<float, float> dev = k =>   // the largest thumb segment deviation from the copy (the arcade's direction)
                        {
                            System.Array.Copy(Pu, P, HP); AimP(P, v1w * k, l2w * k); float w = 0f;
                            for (int g = 1; g <= 3; g++) w = Mathf.Max(w, Vector3.Angle(T * (P[HJ(0, g + 1)] - P[HJ(0, g)]), Pu[HJ(0, g + 1)] - Pu[HJ(0, g)]));
                            return w;
                        };
                        // the limit: thumbAimCap, or what the clearance turn alone already takes (the aim adds nothing past it)
                        float lim = thumbAimCap, dev1 = dev(1f);   // dev is a pure function of k (it starts from Pu): computed once
                        if (dev1 > lim) lim = Mathf.Max(lim, dev(0f));
                        if (dev1 > lim)
                        {
                            float klo = 0f, khi = 1f;
                            for (int it = 0; it < 8; it++) { float mid = 0.5f * (klo + khi); if (dev(mid) <= lim) klo = mid; else khi = mid; }
                            if (shMax == null) { shMax = new float[F]; for (int j = 0; j < F; j++) shMax[j] = 1f; }
                            shMax[i] = Mathf.Min(shMax[i], klo * shOut[i]); capped = true;
                        }
                        // the other hand (placed by the arcade wrist offset, as ThumbTip does): its finger bones and palm triangle
                        // (Hand, Index1, Pinky1) against the whole moved thumb (Thumb2, Thumb3, the tip, the segment midpoints)
                        // under the clearance turn, no nearer than thumbTipOther or than without the aim. The fist share test
                        // takes its episode's median, and the blends and ramps between fists have none: the aim took Thumb3 into
                        // the other palm in clasps (10001 c7 45.0 s: 1.0-1.5 -> 0.0-0.3 cm, the arcade's >= 1 cm) and next to the
                        // other hand's fingers (10089 c5 54.8-57.4 s: 1.6-2.0 -> 0.8-1.2 cm, the arcade's 2.3-2.8). A cap of
                        // the episode's share there took the whole episode's aim away (the fist tip back to 1.6-2.0 cm on
                        // 10011, 10001), so these frames ease the aim off locally instead, the eased amount (deg) smoothed as
                        // ThumbTip's curl for the other hand is (SmoothNeed, thumbTipRate). At ThumbClear's rate (thumbRate, 3 deg
                        // per frame) the ease itself made the steps: step>3 10011 57 -> 328, 10089 69 -> 231.
                        if (OSc != null && m.anc != null)
                        {
                            int nos = 0, oo = i * HP; var shf = (m.anc[i * 5 + 4 - s] - m.anc[i * 5 + 3 + s]) * m.scale + PS[s][oo] - OSc[oo];
                            for (int g = 0; g < 5; g++) for (int k = 1; k <= 3; k++) { osegC[nos++] = OSc[oo + HJ(g, k)] + shf; osegC[nos++] = OSc[oo + HJ(g, k + 1)] + shf; }
                            Vector3 pa = OSc[oo] + shf, pb = OSc[oo + 1] + shf, pc = OSc[oo + 2] + shf;
                            // Bake speed (agent D): the five points below are b1 + T x (the aimed thumb - b1), the aim (AimP) turns
                            // Thumb2..4 about b1 with their lengths and T turns about b1, so every point lies within rt (the
                            // thumb's three segment lengths) of b1 at any k; every nearest point of the other hand (on its
                            // segments or palm triangle) lies in the box around those points, within its half diagonal ro of the
                            // box centre. When |b1 - centre| - rt - ro is over thumbTipOther + 1 cm (float error ~1e-6 m), clrO(k)
                            // >= thumbTipOther > LO for every k: the cut below cannot happen, so it is not computed.
                            if (ThumbFarFromOther(Pu, osegC, nos, pa, pb, pc)) continue;
                            System.Func<float, float> clrO = k =>
                            {
                                System.Array.Copy(Pu, P, HP); AimP(P, v1w * k, l2w * k); Vector3 b1 = Pu[HJ(0, 1)];
                                Vector3 p2 = b1 + T * (P[HJ(0, 2)] - b1), p3 = b1 + T * (P[HJ(0, 3)] - b1), p4 = b1 + T * (P[HJ(0, 4)] - b1);
                                float c = float.MaxValue;   // the same five points in the same order, without a new array per call
                                c = Mathf.Min(c, OtherClr(p2, osegC, nos, pa, pb, pc));
                                c = Mathf.Min(c, OtherClr((p2 + p3) * 0.5f, osegC, nos, pa, pb, pc));
                                c = Mathf.Min(c, OtherClr(p3, osegC, nos, pa, pb, pc));
                                c = Mathf.Min(c, OtherClr((p3 + p4) * 0.5f, osegC, nos, pa, pb, pc));
                                c = Mathf.Min(c, OtherClr(p4, osegC, nos, pa, pb, pc));
                                return c;
                            };
                            float LO = Mathf.Min(thumbTipOther, clrO(0f)) - 1e-5f;
                            if (clrO(1f) < LO)
                            {
                                float klo = 0f, khi = 1f;
                                for (int it = 0; it < 8; it++) { float mid = 0.5f * (klo + khi); if (clrO(mid) >= LO) klo = mid; else khi = mid; }
                                float full = AimMag(aimF, i), cut = full - klo * AimMag(aimA, i);
                                if (oCut == null) oCut = new float[F];
                                if (cut > oCut[i] + 1e-3f) { oCut[i] = cut; capped = true; }
                            }
                        }
                    }
                    if (oCut != null)
                    {
                        var so = SmoothNeed(oCut, bakeW, thumbTipRate); if (oMul == null) oMul = new float[F];
                        for (int i = 0; i < F; i++) { float full = AimMag(aimF, i); oMul[i] = full > 1e-3f ? Mathf.Clamp01(1f - so[i] / full) : 1f; }
                    }
                    tms[s, 3] += swT.ElapsedMilliseconds; tms[s, 4]++;
                    if (!capped) break;
                }
                thumbA[s] = aimA; nThumbEp += nEp;
                thumbX[s] = X; thumbY[s] = Y;
                if (thumbTip > 0f)
                {
                    // the other hand's finger bones in this hand's PS frame (thumbTipOther); no anchors (.arcd before v4): no curl,
                    // the other hand cannot be placed (10011 c1 35.9-36.1 s, c6 35.5 s: without it the two curled thumbs met,
                    // Thumb3 to Thumb3 1.2-1.5 -> 0.6-1.2 cm)
                    var want = new float[F]; var cut = new float[F]; var oseg = new Vector3[30]; var OS = PS[1 - s];
                    for (int i = 0; i < F; i++)
                    {
                        float a = Mathf.Sqrt(X[i] * X[i] + Y[i] * Y[i]);
                        if (a < 1e-3f) continue;
                        want[i] = thumbTip * a;
                        if (m.anc == null) { cut[i] = want[i]; continue; }
                        opened(i); var d0a = P[HJ(0, 4)] - P[HJ(0, 3)]; aimed(i);
                        int nos = 0;
                        if (OS != null)
                        {
                            int oo = i * HP; var sh = (m.anc[i * 5 + 4 - s] - m.anc[i * 5 + 3 + s]) * m.scale + PS[s][oo] - OS[oo];
                            for (int f = 0; f < 5; f++) for (int k = 1; k <= 3; k++) { oseg[nos++] = OS[oo + HJ(f, k)] + sh; oseg[nos++] = OS[oo + HJ(f, k + 1)] + sh; }
                        }
                        cut[i] = want[i] - ThumbTipP(sd, P, PR[s][i], s, X[i], Y[i], want[i], seg, oseg, nos, d0a, rF(i));
                    }
                    var sc = SmoothNeed(cut, bakeW, thumbRate); var Bv = new float[F];
                    for (int i = 0; i < F; i++) Bv[i] = Mathf.Max(0f, want[i] - sc[i]);
                    // the largest curve under that which moves at most thumbTipRate per frame (ratio x the turn alone could move
                    // ratio x thumbRate): never more curl than the clearance allows, no new steps on Thumb3
                    for (int i = 1; i < F; i++) Bv[i] = Mathf.Min(Bv[i], Bv[i - 1] + thumbTipRate);
                    for (int i = F - 2; i >= 0; i--) Bv[i] = Mathf.Min(Bv[i], Bv[i + 1] + thumbTipRate);
                    thumbB[s] = SmoothUnder(Bv, bakeW);   // no corners (a tent top was a 2.8 deg flick), never above Bv
                }
                if (bakeDiag != null && bakeDiag.StartsWith(m.slot + ":")) BakeDiagWrite(bakeDiag.Substring(bakeDiag.IndexOf(':') + 1) + "_c" + m.slot + "_" + (s == 0 ? "L" : "R") + ".csv",
                    m, s, sd, PS, PR, F, X, Y, RS, raw, aimF, aimA, oMul, needs, thumbB[s], opened, aimed, P);
                if (RS != null)
                {   // the turn as a hand-space rotation vector (Side.thumbZ): the runtime rebuilds no axes
                    var VX = new float[F]; var VY = new float[F]; var VZ = new float[F];
                    for (int i = 0; i < F; i++)
                    {
                        float a = Mathf.Sqrt(X[i] * X[i] + Y[i] * Y[i]); Vector3 bu, bv;
                        if (a < 1e-3f) continue;
                        opened(i);
                        if (!ThumbFrameP(sd, P, 0, PR[s][i], s, out bu, out bv, RS[i])) continue;
                        var V = X[i] * bu + Y[i] * bv; VX[i] = V.x; VY[i] = V.y; VZ[i] = V.z;
                    }
                    thumbX[s] = VX; thumbY[s] = VY; thumbZ[s] = VZ;
                }
            }
        }
        cnt[s, 0] = nFing; cnt[s, 1] = nFing30; cnt[s, 2] = nThumbEp;
        };
        System.Exception err0 = null, err1 = null;
        // the right hand on its own thread, not a pool item: this runs on a pool worker (BakeHands, one per member), and a pool
        // worker that waits on an item queued to the same pool waited for the pool to grow when all its threads were bake
        // workers (a first-frame stall on few cores, audit 2026-11-28 #32). Same math, same results.
        var th1 = new System.Threading.Thread(() => { try { bakeSide(1); } catch (System.Exception e) { err1 = e; } }) { IsBackground = true, Name = "hand bake R" };
        th1.Start();
        try { bakeSide(0); } catch (System.Exception e) { err0 = e; }
        th1.Join();
        if (err0 != null || err1 != null) throw new System.Exception("hand bake (" + (err0 != null ? "left" : "right") + ")", err0 ?? err1);
        int nFing = cnt[0, 0] + cnt[1, 0], nFing30 = cnt[0, 1] + cnt[1, 1], nThumbEp = cnt[0, 2] + cnt[1, 2];
        for (int s = 0; s < 2; s++) { m.side[s].openS = openS[s]; m.side[s].thumbX = thumbX[s]; m.side[s].thumbY = thumbY[s]; m.side[s].thumbZ = thumbZ[s]; m.side[s].thumbB = thumbB[s]; m.side[s].thumbA = thumbA[s]; }
        Debug.Log(string.Format("[ARC] member {0}: hands baked in {1} ms (poses {2} ms on the main thread; {3} frames, {4} thumb episodes, finger needs {5} frames, {6} over 30 deg)", m.slot, sw.ElapsedMilliseconds, snapMs, F, nThumbEp, nFing, nFing30) + string.Format("; thumb aim L/R {0}/{1} ms, clearance search {2}/{3}, episodes {4}/{5}, share caps {6}/{7}, passes {8}/{9}", tms[0, 0], tms[1, 0], tms[0, 1], tms[1, 1], tms[0, 2], tms[1, 2], tms[0, 3], tms[1, 3], tms[0, 4], tms[1, 4]));
    }

    // -arcbakediag: one side's bake per frame (diagnosis only; the bake's own arrays, and the clearances it leaves): arcade
    // fist flag, episode / weight (and the blend's), aim magnitude before / after the other-hand ease and its multiplier,
    // clearance-search need, thumb clearance to the own opened index..ring (cm) aimed without the turn / aimed with it /
    // unaimed with it, the other hand's clearance (placed by the arcade wrist offset; cm) aimed / unaimed with the turn,
    // the turn (deg), ThumbTip's curl, the thumb direction's and axis u's change from the last frame (deg, in the hand)
    static void BakeDiagWrite(string path, Member m, int s, Side sd, Vector3[][] PS, Quaternion[][] PR, int F, float[] X, float[] Y, Vector3[] RS,
        AimRaw raw, float[] aimF, float[] aimA, float[] oMul, bool[] needs, float[] B, System.Action<int> opened, System.Action<int> aimed, Vector3[] P)
    {
        try
        {
            var sb = new System.Text.StringBuilder("f,fist,ep,w,ep2,w2,aimF,aimA,oMul,need,c0,cT,cU,oT,oU,turn,B,dr,du\n");
            var seg = new Vector3[18]; var oseg = new Vector3[30]; var Pu = new Vector3[HP]; var OS = PS[1 - s];
            Vector3 rPrev = Vector3.zero, uPrev = Vector3.zero; var ic = System.Globalization.CultureInfo.InvariantCulture;
            for (int i = 0; i < F; i++)
            {
                opened(i); System.Array.Copy(P, Pu, HP);
                int ns = 0; for (int g = 1; g <= 3; g++) { bool ok = true; for (int k = 1; k <= 4; k++) if (!sd.has[g, k]) ok = false; if (!ok) break; for (int k = 1; k <= 3; k++) { seg[ns++] = Pu[HJ(g, k)]; seg[ns++] = Pu[HJ(g, k + 1)]; } }
                int nos = 0; Vector3 pa = Vector3.zero, pb = Vector3.zero, pc = Vector3.zero;
                if (OS != null && m.anc != null)
                {
                    int oo = i * HP; var shf = (m.anc[i * 5 + 4 - s] - m.anc[i * 5 + 3 + s]) * m.scale + PS[s][oo] - OS[oo];
                    for (int g = 0; g < 5; g++) for (int k = 1; k <= 3; k++) { oseg[nos++] = OS[oo + HJ(g, k)] + shf; oseg[nos++] = OS[oo + HJ(g, k + 1)] + shf; }
                    pa = OS[oo] + shf; pb = OS[oo + 1] + shf; pc = OS[oo + 2] + shf;
                }
                aimed(i); var Pa = (Vector3[])P.Clone();
                float a = Mathf.Sqrt(X[i] * X[i] + Y[i] * Y[i]); var T = Quaternion.identity; Vector3 bu, bv; var pr = PR[s][i];
                bool fr = ThumbFrameP(sd, Pa, 0, pr, s, out bu, out bv, RS != null ? RS[i] : Vector3.zero);
                if (a >= 1e-3f && fr) T = Quaternion.AngleAxis(a, pr * ((X[i] * bu + Y[i] * bv) / a));
                System.Func<Vector3[], bool, float> own = (QQ, tt) => { var b1 = QQ[HJ(0, 1)]; var q = tt ? T : Quaternion.identity; return ns == 0 ? -1f : 100f * Mathf.Min(SegClear(b1 + q * (QQ[HJ(0, 3)] - b1), seg, ns), SegClear(b1 + q * (QQ[HJ(0, 4)] - b1), seg, ns)); };
                System.Func<Vector3[], float> oth = QQ =>
                {
                    if (nos == 0) return -1f; var b1 = QQ[HJ(0, 1)]; float c = float.MaxValue;
                    for (int g = 2; g <= 4; g++) c = Mathf.Min(c, OtherClr(b1 + T * (QQ[HJ(0, g)] - b1), oseg, nos, pa, pb, pc));
                    return 100f * c;
                };
                var r = Quaternion.Inverse(pr) * (Pa[HJ(0, 4)] - Pa[HJ(0, 1)]); r.Normalize();
                float dr = i > 0 ? Vector3.Angle(r, rPrev) : 0f, du = i > 0 && fr ? Vector3.Angle(bu, uPrev) : 0f; rPrev = r; if (fr) uPrev = bu;
                int ep = raw != null ? raw.ep[i] : -1, ep2 = raw != null ? raw.ep2[i] : -1;
                sb.AppendLine(string.Format(ic, "{0},{1},{2},{3:F3},{4},{5:F3},{6:F2},{7:F2},{8:F3},{9},{10:F2},{11:F2},{12:F2},{13:F2},{14:F2},{15:F2},{16:F2},{17:F2},{18:F2}",
                    i, raw != null && raw.fist[i] ? 1 : 0, ep, raw != null ? raw.w[i] : 0f, ep2, raw != null ? raw.w2[i] : 0f,
                    aimF != null ? AimMag(aimF, i) : 0f, aimA != null ? AimMag(aimA, i) : 0f, oMul != null ? oMul[i] : 1f, needs[i] ? 1 : 0,
                    own(Pa, false), own(Pa, true), own(Pu, true), oth(Pa), oth(Pu), a, B != null ? B[i] : 0f, dr, du));
            }
            File.WriteAllText(path, sb.ToString());
            Debug.Log("[ARC] bake diag written: " + path);
        }
        catch (System.Exception e) { Debug.LogWarning("[ARC] bake diag " + path + ": " + e.Message); }
    }
}
