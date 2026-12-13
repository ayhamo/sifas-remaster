using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Playables;

// Arcade formation placement on the SIFAS stage (measure step 2, C1 in notes/arcade_test/measure/compare/REPORT.md).
// The SIFAS timeline puts its members at s x arcade + offset (per MV: HPT 1.027 / +0.27 m, WBNW 1.016 / +1.91 m, Bokutachi
// 1.082 / +3.02 m), while the single hips-height ratio with no offset put the girls 0.3-3 m behind their SIFAS spots (off the
// Bokutachi display, away from the WBNW spotlights). Computed here at load for every MV, nothing per song:
//   evaluate the SIFAS timeline every 0.5 s, read each member's SIFAS Hips x/z and the arcade hips x/z at the same dance clock,
//   fit SIFAS = s * arcade + (ox, oz) over all members by least squares with s = WorldScale (the body-height ratio; a free
//   scale is unstable, see below), start at the median offset, keep samples within 0.75 m
// (drops members off stage in an intro / outro) and fit again. Every member transform is put back afterwards, so later rest-pose captures still see the prefab pose.
// Applied to the hips (x/z; y keeps the member's height ratio) and to the arcade camera (x/z; y keeps WorldScale).
public partial class ArcDance
{
    public static float PlaceS = 1f;
    public static Vector2 PlaceO = Vector2.zero;

    /// arcade x/z -> SIFAS stage x/z
    public static Vector3 PlaceXZ(Vector3 arc, float y) { return new Vector3(arc.x * PlaceS + PlaceO.x, y, arc.z * PlaceS + PlaceO.y); }

    // Arcade camera without the arcade dance (Arcade dance off, Arcade camera on): the SIFAS members dance the SIFAS
    // choreography while the camera films arcade coordinates, so it needs the same placement as with the dance on (the camera
    // was 0.3-3 m off the girls at offset 0). Only the arcade hips tracks are read (nothing is driven) and fitted the same way.
    static void PlaceForCamera(PlayableDirector director, Dictionary<int, Transform> memberRoots, Dictionary<int, int> memberIds, Dictionary<int, int> slotIds)
    {
        var ms = new List<Member>();
        var dd = DataDir();
        if (dd != null && !StagePlace.HasValue)
            foreach (var kv in memberRoots.OrderBy(k => k.Key))
            {
                int id = PartId(kv.Key, memberIds, slotIds); if (id == 0 || kv.Value == null) continue;
                var f = System.IO.Path.Combine(dd, string.Format("c{0:00}.arcd", id));
                if (!System.IO.File.Exists(f)) continue;
                var m = ReadHips(f, kv.Key, id, kv.Value); if (m != null) ms.Add(m);
            }
        FitPlacement(director, ms, memberRoots.Values);
    }

    // the hips track of a .arcd (Load's format, versions 2-5), nothing else
    static Member ReadHips(string file, int slot, int id, Transform root)
    {
        var all = root.GetComponentsInChildren<Transform>(true);
        var hips = all.FirstOrDefault(x => x.name == "Hips" && x.parent != null && x.parent.name == "Hips_Position") ?? all.FirstOrDefault(x => x.name == "Hips");
        if (hips == null) return null;
        var m = new Member { slot = slot, id = id, hips = hips };
        // a damaged file (as ArcDance.Load refuses it): no placement from this member instead of an exception that ended the load.
        // The whole read is guarded: a damaged packed file throws from PackedFile.OpenRead itself (IOException / InvalidDataException)
        try
        {
            using (var r = new System.IO.BinaryReader(PackedFile.OpenRead(file), System.Text.Encoding.ASCII))
            {
                int ver = new string(r.ReadChars(4)) == "ARCD" ? r.ReadInt32() : -1;
                if (ver < 2 || ver > 5) return null;
                m.frames = r.ReadInt32(); m.fps = r.ReadSingle(); m.arcLeg = r.ReadSingle(); m.arcHipsY = r.ReadSingle(); m.arcFootY = r.ReadSingle();
                if (ver >= 4) r.ReadBytes(6 * 4);
                m.nb = r.ReadInt32();
                // fps > 0: FitPlacement's frame (t + Offset) * fps would be NaN / infinite and index the hips track out of range
                if (m.frames <= 0 || m.nb <= 0 || !(m.fps > 0f) || 12L * m.frames > r.BaseStream.Length) { Debug.LogError("[ARC] placement: bad dance file " + file); return null; }
                for (int i = 0; i < m.nb; i++) { RStr(r); RStr(r); RStr(r); RStr(r); r.ReadBytes(12 + (ver >= 3 ? 12 : 0) + (ver >= 5 ? 4 : 0)); }
                m.hipsPos = new Vector3[m.frames];
                for (int f = 0; f < m.frames; f++) m.hipsPos[f] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            }
        }
        catch (System.Exception e) when (SidecarError(e)) { Debug.LogError("[ARC] placement: damaged dance file " + file + " (" + e.GetType().Name + ": " + e.Message + ")"); return null; }
        return m;
    }

    static void FitPlacement(PlayableDirector director, List<Member> members, IEnumerable<Transform> roots)
    {
        PlaceS = WorldScale; PlaceO = Vector2.zero;
        if (StagePlace.HasValue)   // borrowed stage (ArcStage.cs): the stage's own offset, measured on its own song; arcade stage: 0
        { PlaceO = StagePlace.Value; Debug.Log("[ARC] placement: SIFAS = " + WorldScale.ToString("F4") + " x arcade + " + PlaceO.ToString("F3") + " m (" + (Borrowed ? "stage.txt" : "arcade stage") + ")"); return; }
        if (director == null || members.Count == 0) return;

        // snapshot every member transform (Evaluate below poses them), restored at the end
        var snapT = new List<Transform>(); var snapP = new List<Vector3>(); var snapR = new List<Quaternion>(); var snapS = new List<Vector3>();
        foreach (var root in roots)
            if (root != null)
                foreach (var tr in root.GetComponentsInChildren<Transform>(true))
                { snapT.Add(tr); snapP.Add(tr.localPosition); snapR.Add(tr.localRotation); snapS.Add(tr.localScale); }
        double t0 = director.time;

        var A = new List<Vector2>(); var B = new List<Vector2>();
        double dur = director.duration;
        for (double t = 0; t <= dur; t += 0.5)
        {
            director.time = t; director.Evaluate();
            foreach (var m in members)
            {
                // members the SIFAS MV hides (PortCulling) or that are inactive have no SIFAS spot to fit to
                if (PortCulling.IsInitiallyCulled(m.slot) || m.hips == null || !m.hips.gameObject.activeInHierarchy) continue;
                double fr = (t + Offset) * m.fps;
                if (fr < 0 || fr > m.frames - 1) continue;
                int i0 = (int)fr, i1 = Mathf.Min(i0 + 1, m.frames - 1);
                var hp = Vector3.Lerp(m.hipsPos[i0], m.hipsPos[i1], (float)(fr - i0));
                var sp = m.hips.position;
                if (float.IsNaN(sp.x) || float.IsNaN(sp.z)) continue;
                A.Add(new Vector2(hp.x, hp.z)); B.Add(new Vector2(sp.x, sp.z));
            }
        }

        // restore
        for (int i = 0; i < snapT.Count; i++)
        {
            var tr = snapT[i]; if (tr == null) continue;
            tr.localPosition = snapP[i]; tr.localRotation = snapR[i]; tr.localScale = snapS[i];
        }
        director.time = t0;

        if (A.Count < 20) { Debug.LogWarning("[ARC] placement: only " + A.Count + " samples, old placement kept"); return; }
        // s stays WorldScale (the review, measure/review/c1_more.txt, found the free per-MV scale unstable, 0.97-1.13 between
        // 10 s windows, while the offset holds within 0.1 m; the free fit is only logged).
        // Robust start: component-wise median of B - s A (a mean would be pulled by members off stage in an intro / outro),
        // then keep samples within 0.75 m of the current offset and refit with their mean, 4 times.
        float s = WorldScale, freeS = s; float rms = 0f; int n = 0;
        var dx = new List<float>(); var dz = new List<float>();
        for (int i = 0; i < A.Count; i++) { dx.Add(B[i].x - s * A[i].x); dz.Add(B[i].y - s * A[i].y); }
        dx.Sort(); dz.Sort();
        Vector2 o = new Vector2(dx[dx.Count / 2], dz[dz.Count / 2]);
        for (int it = 0; it < 4; it++)
        {
            Vector2 ma = Vector2.zero, mb = Vector2.zero; n = 0; double sq = 0;
            for (int i = 0; i < A.Count; i++)
            {
                float r = (s * A[i] + o - B[i]).magnitude;
                if (r > 0.75f) continue;
                ma += A[i]; mb += B[i]; n++; sq += r * r;
            }
            if (n < 20) break;
            ma /= n; mb /= n;
            double num = 0, den = 0;
            for (int i = 0; i < A.Count; i++)
                if ((s * A[i] + o - B[i]).magnitude <= 0.75f) { var da = A[i] - ma; num += Vector2.Dot(da, B[i] - mb); den += da.sqrMagnitude; }
            if (den > 1e-6) freeS = (float)(num / den);
            o = mb - s * ma; rms = Mathf.Sqrt((float)(sq / n));
        }
        if (n < 20 || float.IsNaN(o.x) || float.IsNaN(o.y) || o.magnitude > 10f)
        {
            Debug.LogWarning(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[ARC] placement fit rejected (offset {0}, {1} samples), old placement kept", o, n));
            return;
        }
        PlaceS = s; PlaceO = o;
        Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "[ARC] placement: SIFAS = {0:F4} x arcade + ({1:F3}, {2:F3}) m, rms {3:F3} m over {4} of {5} samples (free-fit scale would be {6:F4})",
            s, o.x, o.y, rms, n, A.Count, freeS));
    }

    // ---- SIFAS-only songs on an arcade stage (DESIGN.md section 8; a design, not arcade data)
    // The SIFAS dance and camera stay where the SIFAS timeline puts them, so the arcade stage is moved under them instead:
    //   arcade origin (where every arcade dance is centred: the median hips x / z of all 124 Arcade/<live> dances is (-0.005,
    //   -0.128) m) -> the SIFAS formation's centre: the component-wise median of every shown member's hips x / z, sampled every
    //   0.5 s over the whole timeline (as FitPlacement samples it);
    //   height 0: the arcade dance floor is at y 0 at the origin on every stage (the borrowed songs dance there at arcade y; the
    //   SIFAS feet stand at y 0 too, logged as "feet" below), so the stage keeps y 0;
    //   no rotation: the arcade dances and the SIFAS dances face the same way (the arcade dance plays under the SIFAS camera).
    // Per stage: SifasStageShift adds a fixed offset (arcade metres, Unity axes) for a stage whose dance area is not around its
    // origin; none needed so far (DESIGN.md section 8 lists the per-stage check). -arcsifplace x,y,z (test) sets the origin.
    public static Vector3 SifasOrigin = Vector3.zero;
    static readonly Dictionary<string, Vector3> SifasStageShift = new Dictionary<string, Vector3>();
    public static void SifasStagePlace(PlayableDirector director, Dictionary<int, Transform> memberRoots, string stage)
    {
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        SifasOrigin = Vector3.zero;
        var a = Arg("-arcsifplace");
        if (!string.IsNullOrEmpty(a))
        {
            var f = a.Split(',');
            float x, y, z;
            if (f.Length == 3 && float.TryParse(f[0], System.Globalization.NumberStyles.Float, ci, out x) && float.TryParse(f[1], System.Globalization.NumberStyles.Float, ci, out y)
                && float.TryParse(f[2], System.Globalization.NumberStyles.Float, ci, out z))
            { SifasOrigin = new Vector3(x, y, z); Debug.Log("[ARC] SIFAS-only placement: arcade origin at " + SifasOrigin.ToString("F3") + " (-arcsifplace)"); return; }
            Debug.LogError("[ARC] -arcsifplace " + a + ": expected x,y,z");
        }
        var hx = new List<float>(); var hz = new List<float>(); var feet = new List<float>();
        if (director != null && memberRoots != null)
        {
            var ms = new List<KeyValuePair<int, Transform[]>>();   // slot -> hips, left foot, right foot
            foreach (var kv in memberRoots.OrderBy(k => k.Key))
            {
                if (kv.Value == null) continue;
                var all = kv.Value.GetComponentsInChildren<Transform>(true);
                var hips = all.FirstOrDefault(x => x.name == "Hips" && x.parent != null && x.parent.name == "Hips_Position") ?? all.FirstOrDefault(x => x.name == "Hips");
                if (hips == null) continue;
                ms.Add(new KeyValuePair<int, Transform[]>(kv.Key, new[] { hips, all.FirstOrDefault(x => x.name == "LeftFoot"), all.FirstOrDefault(x => x.name == "RightFoot") }));
            }
            var snapT = new List<Transform>(); var snapP = new List<Vector3>(); var snapR = new List<Quaternion>(); var snapS = new List<Vector3>();
            foreach (var root in memberRoots.Values)
                if (root != null)
                    foreach (var tr in root.GetComponentsInChildren<Transform>(true))
                    { snapT.Add(tr); snapP.Add(tr.localPosition); snapR.Add(tr.localRotation); snapS.Add(tr.localScale); }
            double t0 = director.time, dur = director.duration;
            for (double t = 0; t <= dur; t += 0.5)
            {
                director.time = t; director.Evaluate();
                foreach (var m in ms)
                {
                    var h = m.Value[0];
                    if (PortCulling.IsInitiallyCulled(m.Key) || !h.gameObject.activeInHierarchy) continue;
                    var p = h.position; if (float.IsNaN(p.x) || float.IsNaN(p.z)) continue;
                    hx.Add(p.x); hz.Add(p.z);
                    if (m.Value[1] != null && m.Value[2] != null) feet.Add(Mathf.Min(m.Value[1].position.y, m.Value[2].position.y));
                }
            }
            for (int i = 0; i < snapT.Count; i++) { var tr = snapT[i]; if (tr == null) continue; tr.localPosition = snapP[i]; tr.localRotation = snapR[i]; tr.localScale = snapS[i]; }
            director.time = t0;
        }
        Vector3 shift; SifasStageShift.TryGetValue(stage ?? "", out shift);
        if (hx.Count < 20) { SifasOrigin = shift; Debug.LogWarning("[ARC] SIFAS-only placement: only " + hx.Count + " hips samples, arcade origin at the SIFAS origin + " + shift.ToString("F3")); return; }
        hx.Sort(); hz.Sort(); feet.Sort();
        SifasOrigin = new Vector3(hx[hx.Count / 2], 0f, hz[hz.Count / 2]) + shift;
        Debug.Log(string.Format(ci, "[ARC] SIFAS-only placement on {0}: arcade origin at ({1:F3}, {2:F3}, {3:F3}) = the SIFAS formation's median hips x / z over {4} samples (x {5:F2}..{6:F2}, z {7:F2}..{8:F2} p5..p95) + stage shift {9}; feet median {10:F3} m (p5 {11:F3})",
            stage, SifasOrigin.x, SifasOrigin.y, SifasOrigin.z, hx.Count, hx[hx.Count / 20], hx[hx.Count * 19 / 20], hz[hz.Count / 20], hz[hz.Count * 19 / 20], shift.ToString("F2"),
            feet.Count > 0 ? feet[feet.Count / 2] : float.NaN, feet.Count > 0 ? feet[feet.Count / 20] : float.NaN));
    }
}
