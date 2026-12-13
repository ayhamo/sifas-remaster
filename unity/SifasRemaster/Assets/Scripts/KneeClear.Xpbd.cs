using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Playables;

// CUSTOM, TEST (-kneeclear 2, off by default; notes/overnight/agents_1208/xk.md): the pelvis cloth of KneeClear (same selection,
// same thigh capsules measured from her own skin, same 20 deg thigh gate, same bind-space write-back) solved as a small XPBD
// cloth instead of the tent push, only while a thigh is raised.
// - Constraints come from her bind mesh only: stretch = every mesh edge and every 2 cm layer link at its bind length (the layer
//   links couple unwelded trims / ribbons / linings to the panel next to them); bending = the two far corners of each pair of
//   triangles sharing an edge, at their bind distance (soft, XBendAlpha).
// - Pins (inverse mass 0): the hold line of each piece (its top 1 cm: waist, obi edge) and every cloth node on an edge to a vertex
//   that is not pelvis cloth. The inverse mass of the rest is the vertex's pelvis factor (KneeClear wf) times 1 - its share on
//   *Skirt* bones blended 0.2 -> 0.8, so cloth carried by a skirt bone stays with SwingSim / SkirtClear.
// - Collision: tapered capsules on her thighs (UpLeg -> Leg) and shins (Leg -> Foot), radius per 2 cm from her own skin, each
//   node kept at its bind clearance limit (min(4 mm, c0 - 1 cm)). A node is pushed out on its own side of the limb: the side it
//   was at bind, turned with the limb bone (the front of a thigh is its top once raised), so a panel goes over a raised knee and
//   is not split around it.
// - Quasi-static and time coherent: each frame starts from the pose-skinned cloth plus the last frame's solved offset times
//   XDecay (damped back to the drawn cloth when nothing pushes), XIters Gauss-Seidel iterations.
// - Drawn = skinned + blend x offset, blend smoothstep over GateDeg .. GateDeg + XBlendDeg of the most raised thigh: no pop.
// Result (xk.md, 12-08): stays OFF. As specified (skirt-bone cloth pinned) it changes nothing: 55-75 % of the pelvis cloth, and
// the part the knee pokes through, is >= 0.8 on *Skirt* bones. With that cloth freed (-kneexpskirt 0) it covers Mari's knee in
// the side view but flares the other short skirts into bells (Riko, Hanamaru, You), tears 91370 Riko's skirt and opens Kanan's
// coat: the same trade-off as SkirtDrape / KneeClear A-C, so the SIFAS-rig limit is accepted.
public partial class KneeClear
{
    // TEST -kneexpiters <n> (5), -kneexpdecay <0..1> (0.85): the parameter checks of xk.md
    static readonly int XIters = (int)ArgF("-kneexpiters", 5f);
    static readonly float XDecay = ArgF("-kneexpdecay", 0.85f);
    const float XBendAlpha = 0.5f, XBlendDeg = 10f, XSkirtLo = 0.2f, XSkirtHi = 0.8f;
    // TEST -kneexpskirt <0..1>: how fully cloth on *Skirt* bones is pinned (1 = the review's pin, 0 = simulated like the rest)
    static readonly float XSkirtPin = ArgF("-kneexpskirt", 1f);
    static float ArgF(string n, float d) { float v; var a = ArcDance.Arg(n); return a != null && float.TryParse(a, System.Globalization.NumberStyles.Float, IC, out v) ? v : d; }

    class Xs
    {
        public int nn; public int[] rep; public float[] w;
        public int[] ea, eb; public float[] er, lam; public int nStretch;
        public Cap[] caps; public int[] capBone; public Vector3[][] side, sideW; public float[][] lim;
        public Vector3[] ps, x, off; public bool live;
    }
    readonly Dictionary<Sk, Xs> xs = new Dictionary<Sk, Xs>();

    static float Smooth01(float t) { t = Mathf.Clamp01(t); return t * t * (3f - 2f * t); }

    void BuildXp(Sk s, Mesh mesh, int[] tris, Dictionary<int, int> ci, List<Vector3> nPos, Dictionary<int, float>[] nbs, bool[] pin, float sc, System.Func<int, Vector3> J)
    {
        int nn = s.nNodes, nc = s.cand.Length;
        var X = new Xs { nn = nn, rep = new int[nn], w = new float[nn], ps = new Vector3[nn], x = new Vector3[nn], off = new Vector3[nn] };
        var skirt = new bool[s.bones.Length];
        for (int k = 0; k < skirt.Length; k++) skirt[k] = s.bones[k] != null && s.bones[k].name.IndexOf("Skirt", System.StringComparison.Ordinal) >= 0;
        for (int n = 0; n < nn; n++) { X.rep[n] = -1; X.w[n] = float.MaxValue; }
        for (int k = 0; k < nc; k++)
        {
            int n = s.node[k]; if (X.rep[n] < 0) X.rep[n] = k;
            float f = s.wf[k] * (1f - XSkirtPin * Smooth01((W(s.bw[s.cand[k]], skirt) - XSkirtLo) / (XSkirtHi - XSkirtLo)));
            X.w[n] = Mathf.Min(X.w[n], f);
        }
        int nPin = 0, nBound = 0, nHold = 0, nLow = 0;
        var bound = new bool[nn];
        for (int t = 0; t + 2 < tris.Length; t += 3)
            for (int e = 0; e < 3; e++)
            {
                int va = tris[t + e], vb = tris[t + (e + 1) % 3], a, b; bool ia = ci.TryGetValue(va, out a), ib = ci.TryGetValue(vb, out b);
                if (ia && !ib) bound[s.node[a]] = true; else if (ib && !ia) bound[s.node[b]] = true;
            }
        for (int n = 0; n < nn; n++)
        {
            if (bound[n]) nBound++; else if (pin[n]) nHold++; else if (X.w[n] <= 1e-4f) nLow++;
            if (pin[n] || bound[n] || X.w[n] <= 1e-4f) { X.w[n] = 0f; nPin++; }
        }
        // stretch: mesh edges and layer links at their bind lengths
        var ea = new List<int>(); var eb = new List<int>(); var er = new List<float>();
        for (int a = 0; a < nn; a++) foreach (var kv in nbs[a]) if (kv.Key > a) { ea.Add(a); eb.Add(kv.Key); er.Add(kv.Value); }
        X.nStretch = ea.Count;
        // bending: far corners of two triangles sharing an edge, at their bind distance
        var opp = new Dictionary<long, int>(); var seen = new HashSet<long>();
        for (int t = 0; t + 2 < tris.Length; t += 3)
        {
            int a, b, c; if (!ci.TryGetValue(tris[t], out a) || !ci.TryGetValue(tris[t + 1], out b) || !ci.TryGetValue(tris[t + 2], out c)) continue;
            int[] q = { s.node[a], s.node[b], s.node[c] }; if (q[0] == q[1] || q[1] == q[2] || q[0] == q[2]) continue;
            for (int e = 0; e < 3; e++)
            {
                int p0 = q[e], p1 = q[(e + 1) % 3], o = q[(e + 2) % 3];
                long key = (long)Mathf.Min(p0, p1) * nn + Mathf.Max(p0, p1); int o2;
                if (!opp.TryGetValue(key, out o2)) { opp[key] = o; continue; }
                if (o2 == o || nbs[o].ContainsKey(o2)) continue;
                long pk = (long)Mathf.Min(o, o2) * nn + Mathf.Max(o, o2); if (!seen.Add(pk)) continue;
                ea.Add(o); eb.Add(o2); er.Add(Vector3.Distance(nPos[o], nPos[o2]));
            }
        }
        X.ea = ea.ToArray(); X.eb = eb.ToArray(); X.er = er.ToArray(); X.lam = new float[X.ea.Length];
        // capsules: each thigh and shin, with every node's bind side and clearance limit
        var caps = new List<Cap>(); var cb = new List<int>(); var sides = new List<Vector3[]>(); var lims = new List<float[]>();
        foreach (var L in s.legs)
        {
            for (int pass = 0; pass < 2; pass++)
            {
                Cap C = pass == 0 ? L.cap : L.shin; if (C == null) continue;
                int b0 = pass == 0 ? L.up : L.knee, b1 = pass == 0 ? L.knee : L.foot;
                Vector3 o = J(b0) * sc, e = J(b1) * sc - o; float len = e.magnitude; Vector3 ax = e / Mathf.Max(len, 1e-6f);
                C.o = o; C.ax = ax; C.len = len;
                var sd = new Vector3[nn]; var lm = new float[nn];
                for (int n = 0; n < nn; n++)
                {
                    var p = nPos[n]; float u = Mathf.Clamp(Vector3.Dot(p - o, ax), 0f, len); var r = p - (o + ax * u);
                    sd[n] = r.sqrMagnitude > 1e-12f ? r.normalized : Vector3.zero;
                    lm[n] = Mathf.Min(Gap, C.Sd(p) - G);
                }
                caps.Add(C); cb.Add(b0); sides.Add(sd); lims.Add(lm);
            }
        }
        X.caps = caps.ToArray(); X.capBone = cb.ToArray(); X.side = sides.ToArray(); X.lim = lims.ToArray();
        X.sideW = new Vector3[X.caps.Length][]; for (int k = 0; k < X.caps.Length; k++) X.sideW[k] = new Vector3[nn];
        xs[s] = X;
        Debug.Log(string.Format(IC, "[KNEEXPBD] {0} {1}: {2} nodes ({3} pinned: {4} on the cloth border, {9} hold line, {10} skirt-bone / low weight), {5} stretch + {6} bend constraints, {7} capsules; shin radius per 2 cm, knee -> foot: {8}",
            member, s.r.name, nn, nPin, nBound, X.nStretch, X.ea.Length - X.nStretch, X.caps.Length,
            string.Join("; ", System.Array.ConvertAll(s.legs, L => s.bones[L.knee].name + " " + (L.shin == null ? "-" : string.Join("/", System.Array.ConvertAll(L.shin.R, r => (r * 100f).ToString("F1", IC)))) + " cm")), nHold, nLow));
    }

    // push a node out of a capsule on its own side (see the header); true if it was inside
    static bool Collide(Cap C, Vector3 sdW, float lim, ref Vector3 p)
    {
        var q = p - C.o; float u = Vector3.Dot(q, C.ax), uc = Mathf.Clamp(u, 0f, C.len); var c = C.o + C.ax * uc; var r = p - c;
        float R = C.Radius(C.len > 1e-6f ? uc / C.len : 0f) + lim; if (R <= 0f) return false;
        float rl2 = r.sqrMagnitude; if (rl2 >= R * R) return false;
        float rl = Mathf.Sqrt(rl2); Vector3 dir;
        if (rl > 1e-6f && Vector3.Dot(r, sdW) >= 0f) dir = r / rl;
        else
        {
            dir = u > 0f && u < C.len ? sdW - C.ax * Vector3.Dot(sdW, C.ax) : sdW;
            if (dir.sqrMagnitude < 1e-10f) { if (rl <= 1e-6f) return false; dir = r / rl; } else dir.Normalize();
        }
        p = c + dir * R; return true;
    }

    void RunXp(Sk s)
    {
        var X = xs[s]; var hipsT = s.bones[s.hips]; float maxA = 0f;
        foreach (var L in s.legs)
        {
            Vector3 hp = s.bones[L.up].position, kp = s.bones[L.knee].position, cur = (kp - hp).normalized, bnd = hipsT.TransformDirection(L.bindDir).normalized;
            float a = Vector3.Angle(bnd, cur); L.raised = a > GateDeg; L.ang = a * Mathf.Deg2Rad; maxA = Mathf.Max(maxA, a);
            L.cap.o = hp; L.cap.len = Vector3.Distance(hp, kp); L.cap.ax = cur;
            if (L.shin != null) { var fp = s.bones[L.foot].position; L.shin.o = kp; L.shin.len = Vector3.Distance(kp, fp); L.shin.ax = (fp - kp) / Mathf.Max(L.shin.len, 1e-6f); }
        }
        if (maxA <= GateDeg && !NoGate)
        {
            X.live = false;
            if (s.dirty) Write(s, false);
            return;
        }
        float blend = NoGate ? 1f : Smooth01((maxA - GateDeg) / XBlendDeg);
        bool log = false;
        if (logTo > 0f)
        {
            if (dir == null) dir = FindAnyObjectByType<PlayableDirector>();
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
        int nn = X.nn, nk = X.caps.Length;
        var ps = X.ps; var x = X.x; var off = X.off; var w = X.w;
        for (int n = 0; n < nn; n++) { int c = s.cand[X.rep[n]]; ps[n] = Skin(F, s.bw[c], s.v0[c]); }
        for (int k = 0; k < nk; k++)
        {   // the bind side of each node, turned with the limb bone
            int o = X.capBone[k] * 12; var sd = X.side[k]; var sw = X.sideW[k];
            for (int n = 0; n < nn; n++)
            {
                var v = sd[n];
                var r = new Vector3(F[o] * v.x + F[o + 1] * v.y + F[o + 2] * v.z, F[o + 4] * v.x + F[o + 5] * v.y + F[o + 6] * v.z, F[o + 8] * v.x + F[o + 9] * v.y + F[o + 10] * v.z);
                sw[n] = r.sqrMagnitude > 1e-12f ? r.normalized : Vector3.zero;
            }
        }
        if (!X.live) { System.Array.Clear(off, 0, nn); X.live = true; }
        int inBefore = 0, inAfter = 0, inPinned = 0;
        for (int n = 0; n < nn; n++)
        {
            x[n] = w[n] > 0f ? ps[n] + off[n] * XDecay : ps[n];
            if (log) { var p = ps[n]; for (int k = 0; k < nk; k++) if (Collide(X.caps[k], X.sideW[k][n], X.lim[k][n], ref p)) { if (w[n] > 0f) inBefore++; else inPinned++; break; } }
        }
        System.Array.Clear(X.lam, 0, X.lam.Length);
        int ne = X.ea.Length, ns = X.nStretch;
        for (int it = 0; it < XIters; it++)
        {
            for (int e = 0; e < ne; e++)
            {
                int a = X.ea[e], b = X.eb[e]; float wa = w[a], wb = w[b]; if (wa + wb <= 0f) continue;
                var d = x[b] - x[a]; float l = d.magnitude; if (l < 1e-9f) continue;
                float alpha = e < ns ? 0f : XBendAlpha, C = l - X.er[e];
                float dl = (-C - alpha * X.lam[e]) / (wa + wb + alpha); X.lam[e] += dl;
                var g = d * (dl / l); x[a] -= g * wa; x[b] += g * wb;
            }
            for (int k = 0; k < nk; k++)
            {
                var C = X.caps[k]; var sw = X.sideW[k]; var lm = X.lim[k];
                for (int n = 0; n < nn; n++) if (w[n] > 0f) Collide(C, sw[n], lm[n], ref x[n]);
            }
        }
        float maxOff = 0f, maxStr = 1f;
        for (int n = 0; n < nn; n++)
        {
            off[n] = x[n] - ps[n]; maxOff = Mathf.Max(maxOff, off[n].magnitude);
            if (log && w[n] > 0f) { var p = x[n]; for (int k = 0; k < nk; k++) if (Collide(X.caps[k], X.sideW[k][n], X.lim[k][n] - 0.002f, ref p)) { inAfter++; break; } }
        }
        if (log) for (int e = 0; e < ns; e++) if (X.er[e] > 1e-4f && w[X.ea[e]] + w[X.eb[e]] > 0f) maxStr = Mathf.Max(maxStr, (x[X.eb[e]] - x[X.ea[e]]).magnitude / X.er[e]);
        if (s.v == null) s.v = (Vector3[])s.v0.Clone();
        int carried = 0; int nc = s.cand.Length;
        for (int k = 0; k < nc; k++)
        {
            int i = s.cand[k]; var dv = off[s.node[k]] * blend;
            if (dv.sqrMagnitude < 1e-12f) { s.v[i] = s.v0[i]; continue; }
            carried++;
            Lin(F, s.bw[i], lin);
            s.v[i] = s.v0[i] + Solve(lin, dv);
        }
        Write(s, carried > 0);
        if (log)
        {
            double us = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1e6 / System.Diagnostics.Stopwatch.Frequency;
            var sb = new System.Text.StringBuilder();
            foreach (var L in s.legs) sb.Append(s.bones[L.up].name).Append('=').Append((L.ang * Mathf.Rad2Deg).ToString("F0", IC)).Append(' ');
            Debug.Log(string.Format(IC, "[KNEEXPBD] {0} t={1:F3} {2}blend {3:F2}: inside before {4} (+{10} pinned), after {5}, moved {6}, largest offset {7:F1} cm, longest edge x{8:F2}, {9:F0} us",
                member, dir != null ? dir.time : -1, sb, blend, inBefore, inAfter, carried, maxOff * 100f, maxStr, us, inPinned));
        }
    }
}
