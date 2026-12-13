using UnityEngine;

// What ArcHd needs from ArcDance's members to put an arcade outfit on the arcade dance exactly.
public partial class ArcDance
{
    static ArcDance probeInst;
    static Bone DrivenBone(Transform sif)
    {
        if (probeInst == null) probeInst = FindFirstObjectByType<ArcDance>();
        if (probeInst == null || sif == null) return null;
        foreach (var m in probeInst.members) foreach (var b in m.bones) if (b != null && b.t == sif) return b;
        return null;
    }
    // the rest and align ArcDance poses this SIFAS bone with (world = D * align * rest), false if ArcDance does not drive it
    public static bool RestAlign(Transform sif, out Quaternion rest, out Quaternion align)
    {
        var b = DrivenBone(sif); rest = b != null ? b.rest : Quaternion.identity; align = b != null ? b.align : Quaternion.identity;
        return b != null;
    }
    // the ArcDance bone driving this SIFAS bone (null if none), looked up once; HandleCur reads its arcade world delta D each
    // frame (ArcHd's arm twist helpers: the arcade's own kataX_02 / armX_05 against Arm / ForeArm)
    public static object DriveHandle(Transform sif) { return DrivenBone(sif); }
    public static Quaternion HandleCur(object h) { var b = h as Bone; return b != null ? b.cur : Quaternion.identity; }
    // SpineRoot: the member whose SIFAS hips this is (null if ArcDance does not drive it), looked up once; SpineDir reads this
    // frame's arcade pelvis direction, hips -> spine root (world; zero without v5 data), so the
    // outfit's own arcade Bip001_Spine is put on it like the SIFAS Spine is
    public static object MemberHandle(Transform sifHips)
    {
        if (probeInst == null) probeInst = FindFirstObjectByType<ArcDance>();
        if (probeInst == null || sifHips == null) return null;
        foreach (var m in probeInst.members) if (m.hips == sifHips) return m;
        return null;
    }
    // ArcHd.ArcK: this member's drawn legs are the arcade's own pose (Ground then keeps the arcade's hips height)
    public static void SetArcLegs(object h, bool on) { var m = h as Member; if (m != null) m.arcLegs = on; }
    public static Vector3 SpineDir(object h) { var m = h as Member; return m != null ? m.spDir : Vector3.zero; }
    // Arm twist helpers (LoadTwist, cNN.arct): the row of this arcade node in the member's sidecar (-1 when there is none),
    // looked up once; TwistCur gives this frame's local rotation of that row (frames blended as the dance bones are)
    public static int TwistRow(object h, string arcNode)
    {
        var m = h as Member;
        return m != null && m.tName != null ? System.Array.IndexOf(m.tName, arcNode) : -1;
    }
    public static Quaternion TwistCur(object h, int row)
    {
        var m = (Member)h; int n = m.tN, o0 = (m.ci0 * n + row) * 4, o1 = (m.ci1 * n + row) * 4; const float s = 1f / 32767f; var d = m.tData;
        return Quaternion.Slerp(new Quaternion(d[o0] * s, d[o0 + 1] * s, d[o0 + 2] * s, d[o0 + 3] * s),
                                new Quaternion(d[o1] * s, d[o1 + 1] * s, d[o1 + 2] * s, d[o1 + 3] * s), m.ca);
    }
    // .arct v2: true when this row has a scale track, with this frame's local scale (frames blended linearly, as LoadScale's)
    public static bool TwistScale(object h, int row, out Vector3 scale)
    {
        var m = (Member)h; int k = m.tsOf != null ? m.tsOf[row] : -1;
        if (k < 0) { scale = Vector3.one; return false; }
        int n = m.tsN, o0 = (m.ci0 * n + k) * 3, o1 = (m.ci1 * n + k) * 3; const float s = 1f / 16384f; var d = m.tsData;
        scale = Vector3.Lerp(new Vector3(d[o0] * s, d[o0 + 1] * s, d[o0 + 2] * s), new Vector3(d[o1] * s, d[o1 + 1] * s, d[o1 + 2] * s), m.ca);
        return true;
    }
    // ArcHd.ContactAnchors, after its final retarget: the drawn upper arm (outfit Arm -> ForeArm) and forearm (ForeArm -> Hand)
    // in the SIFAS Arm / ForeArm frames. The outfit copies those rotations x K, so the vectors are fixed per member; the next
    // frame's Contact solves the drawn arm with them (TwoBone's virtual arm). With diag: how far the drawn hand / arm root were
    // from where Contact put them this frame (the solve is exact when both are ~0), logged at each new maximum.
    public static void OutfitArms(object h, Transform[] a, bool diag)
    {
        var m = h as Member;
        if (m == null || m.armL == null || m.foreL == null || m.armR == null || m.foreR == null) return;
        if (diag && m.vFrame == Time.frameCount)
            for (int s = 0; s < 2; s++)
            {
                float er = Vector3.Distance(m.vRoot[s], a[3 * s].position), eh = Vector3.Distance(DrawnHand(m, s), a[3 * s + 2].position);
                if (er > m.vErrRoot + 1e-5f || eh > m.vErrHand + 1e-5f)
                {
                    m.vErrRoot = Mathf.Max(m.vErrRoot, er); m.vErrHand = Mathf.Max(m.vErrHand, eh);
                    Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[ARCIK] member {0} drawn arm: max so far root {1:F4} cm, hand {2:F4} cm (frame {3}, {4})", m.slot, 100f * m.vErrRoot, 100f * m.vErrHand, Time.frameCount, s == 0 ? "L" : "R"));
                }
            }
        Transform[] up = { m.armL, m.armR }, lo = { m.foreL, m.foreR };
        for (int s = 0; s < 2; s++)
        {
            m.outU[s] = Quaternion.Inverse(up[s].rotation) * (a[3 * s + 1].position - a[3 * s].position);
            m.outL[s] = Quaternion.Inverse(lo[s].rotation) * (a[3 * s + 2].position - a[3 * s + 1].position);
        }
        m.outFrame = Time.frameCount;
    }
    // the drawn hand (outfit wrist) from this frame's drawn arm root and the SIFAS Arm / ForeArm rotations as they are now
    static Vector3 DrawnHand(Member m, int s)
    {
        return m.vRoot[s] + (s == 0 ? m.armL : m.armR).rotation * m.outU[s] + (s == 0 ? m.foreL : m.foreR).rotation * m.outL[s];
    }
    // -arcdumprig under an arcade outfit: the drawn body's points (ArcHd.ContactAnchors), written next to the SIFAS rig as
    // outfit_remaster_cNN.bin (ArcRigDump), so measure/compare/sweep.py checks the body that is drawn
    public static void OutfitDumpPoints(object h, Transform[] t, string[] names)
    {
        var m = h as Member;
        if (m != null) { m.outDump = t; m.outDumpNames = names; }
    }
    // test aid (-arcoutdirect): this frame's arcade world delta D
    public static bool ArcCur(Transform sif, out Quaternion d)
    {
        var b = DrivenBone(sif); d = b != null ? b.cur : Quaternion.identity; return b != null;
    }
}
