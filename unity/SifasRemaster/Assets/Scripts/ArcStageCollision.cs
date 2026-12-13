using System.IO;
using UnityEngine;

// The arcade stage's collision mesh (collision.pac, arc_stage_fx_export.py collision.bin: triangles in the arcade Y-up world)
// and the beam clip of LaserBeamRenderer 259fe0 (25a545-25a6af): each beam start -> end is cast through the stage's
// btCollisionWorld (31f4f0: btCollisionWorld::rayTest with ClosestRayResultCallback, both triangle faces, flags 0) and the
// beam ends at the closest hit. Untraced (marked): whether the world holds bodies besides the stage mesh (group / mask -1 and
// the Custom_RayResultCallback filter would accept them; only 2610e0's stage mesh was found adding to it).
public static class ArcStageCollision
{
    static Vector3[] tri;            // 3 per triangle
    static Vector3[] lo, hi;         // per triangle bounds

    public static bool Has { get { return tri != null; } }

    public static void Load(string dir)
    {
        tri = null; lo = hi = null;
        var f = Path.Combine(dir, "collision.bin");
        if (!File.Exists(f)) { Debug.Log("[ARCSTAGE] no collision.bin: beams are not clipped (the stage has no collision.pac)"); return; }
        var b = File.ReadAllBytes(f);
        if (b.Length < 8 || b[0] != 'A' || b[1] != 'C' || b[2] != 'O' || b[3] != 'L') { Debug.LogError("[ARCSTAGE] bad " + f); return; }
        int n = System.BitConverter.ToInt32(b, 4);
        if (n < 0 || b.Length != 8 + n * 36) { Debug.LogError("[ARCSTAGE] truncated " + f); return; }
        var t = new Vector3[n * 3]; lo = new Vector3[n]; hi = new Vector3[n];
        for (int i = 0; i < n * 3; i++)
            t[i] = new Vector3(System.BitConverter.ToSingle(b, 8 + 12 * i), System.BitConverter.ToSingle(b, 12 + 12 * i), System.BitConverter.ToSingle(b, 16 + 12 * i));
        for (int i = 0; i < n; i++) { lo[i] = Vector3.Min(Vector3.Min(t[3 * i], t[3 * i + 1]), t[3 * i + 2]); hi[i] = Vector3.Max(Vector3.Max(t[3 * i], t[3 * i + 1]), t[3 * i + 2]); }
        tri = t;
        Debug.Log("[ARCSTAGE] collision: " + n + " triangles (beam clip)");
    }

    public static void Clear() { tri = null; lo = hi = null; }

    // closest hit of the segment from -> from + d (fraction 0..1), both faces; arcade world
    public static bool Ray(Vector3 from, Vector3 d, out Vector3 hit)
    {
        hit = Vector3.zero;
        if (tri == null) return false;
        var to = from + d;
        Vector3 sl = Vector3.Min(from, to), sh = Vector3.Max(from, to);
        float best = 1f; bool any = false;
        for (int i = 0; i < lo.Length; i++)
        {
            if (hi[i].x < sl.x || lo[i].x > sh.x || hi[i].y < sl.y || lo[i].y > sh.y || hi[i].z < sl.z || lo[i].z > sh.z) continue;
            Vector3 a = tri[3 * i], e1 = tri[3 * i + 1] - a, e2 = tri[3 * i + 2] - a;
            var p = Vector3.Cross(d, e2);
            float det = Vector3.Dot(e1, p);
            if (Mathf.Abs(det) < 1e-12f) continue;
            float inv = 1f / det;
            var s = from - a;
            float u = Vector3.Dot(s, p) * inv; if (u < 0f || u > 1f) continue;
            var q = Vector3.Cross(s, e1);
            float v = Vector3.Dot(d, q) * inv; if (v < 0f || u + v > 1f) continue;
            float tt = Vector3.Dot(e2, q) * inv;
            if (tt >= 0f && tt < best) { best = tt; any = true; }
        }
        if (any) hit = from + d * best;
        return any;
    }
}
