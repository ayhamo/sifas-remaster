// The arcade's swing trails on the hand props (the gold fan trails of 0100): accessory commands 26 (create, 0x1400c6b50 /
// 0x1400c6ca0 / 0x1400c6df0), 27 (on / off) and 28 (other edge nodes and texture), drawn by bl::efx::Trace (ll3.exe 0x1402f3f70
// ctor, 0x1402f4a20 update, 0x1402f4c20 sample, 0x1402f5110 attributes, 0x1402f5590 / 0x1402f4620 / 0x1402f62e0 Catmull-Rom,
// 0x1402f56e0 draw). What the exe does every 60 fps update while the trail is on: one sample of the two edge nodes' world
// positions into a ring of A = 36 (command 26 byte), flagged a duplicate (not drawn) when both points are within 0.01 of the
// sample before; while off, the oldest entry is cleared each update (the trail drains from its tail). The strip is the valid
// non-duplicate entries, newest first, v = i / segments (0 newest .. 1 oldest), u = 0 / 1 at the two edge nodes; while on, the two
// newest segments get B - 1 = 3 Catmull-Rom points in between (tangents (next - previous) / 2, the newest segment uses itself
// as previous, the oldest its end as next), older segments keep the points they got then. Vertex colour white (0x140852f34 at
// both ends), texture trace_%03d (command 26 / 28 parameter), additive (ArcTrace.shader has the draw state).
// Here the trail is a function of the dance frame only (correct after a seek): for frame F the ring is replayed from the
// exported samples of frames max(create, F - 120) .. F (an entry lives at most 36 + 36 updates: 36 writes on, 36 clears off),
// and the strip is put on our prop root through the arcade prop root of frame F (both from <cc>_trail<slot>_<music>.bin,
// arc_props.py export_trail): the arcade's own trail shape, relative to the fan, on our fan.
// Not traced: whether the command of a frame runs before or after that frame's trail update (here before), the sampler's address
// mode (clamp here), fog on the trail (none here).
using System.Collections.Generic;
using System.IO;
using UnityEngine;

public partial class ArcProps
{
    class TrailEv { public int f, cmd; public byte[] b; }
    class Trail
    {
        public int slot; public string file; public readonly List<TrailEv> ev = new List<TrailEv>();
        public bool tried; public int f0, n, nn; public int[] ids; public float[] root, pts;
        public GameObject go; public Mesh mesh; public MeshRenderer mr; public int texShown = int.MinValue; public bool logged;
        // the exe's ring (Trace +0xb8 entries, 0x9a / 0x9b / 0x9c) and the in-between points of each entry
        public int R, SUB; public Vector3[] ea, eb, sa, sb; public bool[] valid, dup;
        public readonly List<Vector3> vtx = new List<Vector3>(); public readonly List<Vector2> uv = new List<Vector2>();
        public readonly List<Color32> col = new List<Color32>(); public readonly List<int> tri = new List<int>();
        public int[] tmp, list; public MaterialPropertyBlock mpb;   // per-frame scratch (TrailRing walk, strip entries, texture)
    }

    const float TraceDup = 0.01f;   // Trace +0xb0 (0x3c23d70a)
    readonly Dictionary<int, string> trailTexFile = new Dictionary<int, string>();
    readonly Dictionary<int, Texture2D> trailTex = new Dictionary<int, Texture2D>();
    Material trailMat; bool trailMatTried;

    static Trail TrailOf(Mem m, int slot)
    {
        Trail t; if (!m.trails.TryGetValue(slot, out t)) { t = new Trail { slot = slot }; m.trails[slot] = t; }
        return t;
    }

    static byte[] Hex(string h)
    {
        var b = new byte[h.Length / 2];
        for (int i = 0; i < b.Length; i++) b[i] = System.Convert.ToByte(h.Substring(i * 2, 2), 16);
        return b;
    }

    bool LoadTrail(Trail t)
    {
        if (t.tried) return t.root != null;
        t.tried = true;
        if (t.file == null) { Debug.LogError("[ARCPROP] trail slot " + t.slot + ": no trailfile line, not drawn"); return false; }
        var path = Path.Combine(dir, t.file);
        try
        {
            using (var r = new BinaryReader(PackedFile.OpenRead(path), System.Text.Encoding.ASCII))
            {
                if (new string(r.ReadChars(4)) != "ARTR" || r.ReadInt32() != 1) throw new IOException("not ARTR v1");
                r.ReadInt32(); t.f0 = r.ReadInt32(); t.n = r.ReadInt32(); t.nn = r.ReadInt32();
                if (t.n <= 0 || t.nn <= 0 || t.nn > 16) throw new IOException("bad counts " + t.n + " / " + t.nn);
                t.ids = new int[t.nn];
                for (int k = 0; k < t.nn; k++) { t.ids[k] = r.ReadInt32(); S(r); }
                var rb = r.ReadBytes(t.n * 12 * 4); var pb = r.ReadBytes(t.n * t.nn * 3 * 4);
                if (rb.Length != t.n * 48 || pb.Length != t.n * t.nn * 12) throw new IOException("truncated");
                t.root = new float[t.n * 12]; System.Buffer.BlockCopy(rb, 0, t.root, 0, rb.Length);
                t.pts = new float[t.n * t.nn * 3]; System.Buffer.BlockCopy(pb, 0, t.pts, 0, pb.Length);
            }
        }
        catch (System.Exception e) { Debug.LogError("[ARCPROP] " + path + " not loaded (" + e.Message + "): trail not drawn"); t.root = null; return false; }
        for (int i = 1; i < t.ev.Count; i++)
            if (t.ev[i].f < t.ev[i - 1].f) { Debug.LogError("[ARCPROP] trail slot " + t.slot + ": commands out of frame order, not drawn"); t.root = null; return false; }
        return true;
    }

    Vector3 TrailPt(Trail t, int u, int id)
    {
        int i = Mathf.Clamp(u - t.f0, 0, t.n - 1), k = System.Array.IndexOf(t.ids, id);
        if (k < 0) return Vector3.zero;
        int o = (i * t.nn + k) * 3;
        return new Vector3(t.pts[o], t.pts[o + 1], t.pts[o + 2]);
    }

    static Vector3 Hermite(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float s)   // 0x1402f62e0
    {
        Vector3 m1 = (p2 - p0) * 0.5f, m2 = (p3 - p1) * 0.5f;
        float s2 = s * s, s3 = s2 * s;
        return (2f * p1 - 2f * p2 + m1 + m2) * s3 + (-3f * p1 + 3f * p2 - 2f * m1 - m2) * s2 + m1 * s + p1;
    }

    // entries newest first (0x1402f5110's walk back from 0x9a over valid, non-duplicate entries)
    static int Walk(Trail t, int from, int[] list, int want)
    {
        int idx = from, got = 0;
        for (int guard = 0; guard < t.R && got < want; guard++)
        {
            idx = idx == 0 ? t.R - 1 : idx - 1;
            if (t.valid[idx] && !t.dup[idx]) list[got++] = idx;
        }
        return got;
    }

    // replay the exe's trail for dance frame F; false when there is nothing to draw
    bool TrailRing(Trail t, int F, out int a, out int count, out int[] list)
    {
        a = 0; count = 0; list = null;
        TrailEv ce = null;
        foreach (var e in t.ev) if (e.cmd == 26 && e.f <= F && e.b.Length >= 16) ce = e;
        if (ce == null || ce.b[4] == 0) return false;
        Alloc(t, ce.b[4], ce.b[5] < 2 ? 0 : ce.b[5]);
        int S = Mathf.Max(ce.f, F - 120);
        bool on = false; int nA = -1, nB = -1, tex = -1, b = 0, c = -1;
        int ei = 0;
        // state at S from the commands before it (a create resets everything)
        for (; ei < t.ev.Count && t.ev[ei].f < S; ei++) Apply(t, t.ev[ei], ref on, ref nA, ref nB, ref tex, ref a, ref b, ref c);
        if (t.R <= 0) return false;
        for (int i = 0; i < t.R; i++) { t.valid[i] = false; t.dup[i] = false; }
        a = 0; b = 0; c = -1;
        if (t.tmp == null || t.tmp.Length < t.R) { t.tmp = new int[t.R]; t.list = new int[t.R + 1]; }
        var tmp = t.tmp;
        for (int u = S; u <= F; u++)
        {
            for (; ei < t.ev.Count && t.ev[ei].f == u; ei++) Apply(t, t.ev[ei], ref on, ref nA, ref nB, ref tex, ref a, ref b, ref c);
            if (on)   // 0x1402f4a20 on: sample (0x1402f4c20), 0x9c = old 0x9a, 0x9a + 1, 0x9b = 0x9a
            {
                var pa = TrailPt(t, u, nA); var pb = TrailPt(t, u, nB);
                t.ea[a] = pa; t.eb[a] = pb; t.valid[a] = true;
                t.dup[a] = c >= 0 && t.valid[c] && Vector3.Distance(pa, t.ea[c]) <= TraceDup && Vector3.Distance(pb, t.eb[c]) <= TraceDup;
                c = a; a = (a + 1) % t.R; b = a;
            }
            else      // off: clear the oldest (0x9b), 0x9c gone when it was that one
            {
                if (c == b) c = -1;
                t.valid[b] = false; t.dup[b] = false; b = (b + 1) % t.R;
            }
            count = 0;
            for (int i = 0; i < t.R; i++) if (t.valid[i] && !t.dup[i]) count++;
            if (count > 0) count--;
            if (count > 0 && on && t.SUB > 1)   // 0x1402f5590 / 0x1402f4620: only the two newest segments get new points
            {
                int got = Walk(t, a, tmp, Mathf.Min(count + 1, 4));
                for (int k = 0; k < 2 && k < count && k + 1 < got; k++)
                {
                    int cur = tmp[k], p0 = k > 0 ? tmp[k - 1] : cur, p2 = tmp[k + 1];
                    int p3 = k != count - 1 && k + 2 < got ? tmp[k + 2] : p2;
                    for (int s = 1; s < t.SUB; s++)
                    {
                        float fr = s / (float)t.SUB;
                        t.sa[cur * (t.SUB - 1) + s - 1] = Hermite(t.ea[p0], t.ea[cur], t.ea[p2], t.ea[p3], fr);
                        t.sb[cur * (t.SUB - 1) + s - 1] = Hermite(t.eb[p0], t.eb[cur], t.eb[p2], t.eb[p3], fr);
                    }
                }
            }
        }
        t.texShown = tex;
        if (count <= 0) return false;
        list = t.list;   // count + 1 <= R entries (count is the valid entries less one)
        return Walk(t, a, list, count + 1) == count + 1;
    }

    static void Alloc(Trail t, int R, int SUB)
    {
        if (R == t.R && SUB == t.SUB && t.ea != null) return;
        t.R = R; t.SUB = SUB;
        t.ea = new Vector3[R]; t.eb = new Vector3[R]; t.valid = new bool[R]; t.dup = new bool[R];
        t.sa = new Vector3[R * Mathf.Max(1, SUB - 1)]; t.sb = new Vector3[R * Mathf.Max(1, SUB - 1)];
    }

    void Apply(Trail t, TrailEv e, ref bool on, ref int nA, ref int nB, ref int tex, ref int a, ref int b, ref int c)
    {
        var d = e.b;
        if (e.cmd == 26 && d.Length >= 16 && d[4] > 0)   // create: ring A, subdivisions B (0 below 2), nodes, texture; on
        {
            Alloc(t, d[4], d[5] < 2 ? 0 : d[5]);
            for (int i = 0; i < t.R; i++) { t.valid[i] = false; t.dup[i] = false; }
            a = 0; b = 0; c = -1; on = true;
            nA = System.BitConverter.ToUInt16(d, 6); nB = System.BitConverter.ToUInt16(d, 8); tex = System.BitConverter.ToInt32(d, 12);
        }
        else if (e.cmd == 27 && d.Length >= 5) { on = d[4] != 0; if (on) c = -1; }
        else if (e.cmd == 28 && d.Length >= 12) { nA = System.BitConverter.ToUInt16(d, 4); nB = System.BitConverter.ToUInt16(d, 6); tex = System.BitConverter.ToInt32(d, 8); }
    }

    Texture2D TraceTex(int n)
    {
        Texture2D tx; if (trailTex.TryGetValue(n, out tx)) return tx;
        trailTex[n] = null;
        string fn;
        if (!trailTexFile.TryGetValue(n, out fn)) { Debug.LogError("[ARCPROP] no trailtex line for trace_" + n.ToString("000")); return null; }
        tx = new Texture2D(2, 2, TextureFormat.RGBA32, true);
        if (!tx.LoadImage(PackedFile.ReadAllBytes(Path.Combine(dir, fn)), true)) { Debug.LogError("[ARCPROP] " + fn + " not decoded"); Destroy(tx); return null; }
        tx.wrapMode = TextureWrapMode.Clamp; tx.name = Path.GetFileNameWithoutExtension(fn);
        assets.Add(tx); trailTex[n] = tx;
        return tx;
    }

    // a strip point into the arcade prop root of frame ri / 12 (R: rotation rows and position, 12 floats per frame)
    static Vector3 L(float[] R, int ri, Vector3 p)
    {
        float x = p.x - R[ri + 3], y = p.y - R[ri + 7], z = p.z - R[ri + 11];
        return new Vector3(R[ri] * x + R[ri + 4] * y + R[ri + 8] * z, R[ri + 1] * x + R[ri + 5] * y + R[ri + 9] * z, R[ri + 2] * x + R[ri + 6] * y + R[ri + 10] * z);
    }

    // after the prop's pose this frame; it = the slot's shown instance (null: none, trail hidden)
    void DrawTrail(Mem m, Trail t, Inst it, double fr)
    {
        if (it == null || it.root == null || !LoadTrail(t)) { if (t.go != null) t.go.SetActive(false); return; }
        int F = (int)System.Math.Floor(fr + 1e-6);
        int a, count; int[] list;
        bool any = TrailRing(t, F, out a, out count, out list);
        if (!any) { if (t.go != null) t.go.SetActive(false); return; }
        if (t.go == null)
        {
            if (!trailMatTried)
            {
                trailMatTried = true;
                var sh = Resources.Load<Shader>("Shaders/ArcTrace") ?? Shader.Find("Hidden/SifasMV/ArcTrace");
                if (sh == null) Debug.LogError("[ARCPROP] no ArcTrace shader: trails not drawn");
                else { trailMat = new Material(sh) { name = "ArcTrace" }; assets.Add(trailMat); }
            }
            if (trailMat == null) return;
            t.go = new GameObject("ArcPropTrail_" + m.who.id + "_" + t.slot); m.made.Add(t.go);
            t.mesh = new Mesh { name = t.go.name }; t.mesh.MarkDynamic(); assets.Add(t.mesh);
            t.go.AddComponent<MeshFilter>().sharedMesh = t.mesh;
            t.mr = t.go.AddComponent<MeshRenderer>(); t.mr.sharedMaterial = trailMat;
            t.mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; t.mr.receiveShadows = false;
            t.go.layer = m.layer;
        }
        if (t.go.transform.parent != it.root) { t.go.transform.SetParent(it.root, false); t.go.layer = m.layer; }
        t.go.transform.localPosition = Vector3.zero; t.go.transform.localRotation = Quaternion.identity; t.go.transform.localScale = Vector3.one;
        var tx = TraceTex(t.texShown);
        if (t.mpb == null) t.mpb = new MaterialPropertyBlock();
        t.mpb.SetTexture("_MainTex", tx != null ? tx : Texture2D.whiteTexture); t.mr.SetPropertyBlock(t.mpb);
        // the arcade prop root of frame F: strip points into its frame, then onto our prop root (the mesh's parent)
        int ri = Mathf.Clamp(F - t.f0, 0, t.n - 1) * 12; var R = t.root;
        t.vtx.Clear(); t.uv.Clear(); t.col.Clear(); t.tri.Clear();
        var white = new Color32(255, 255, 255, 255);
        for (int i = 0; i <= count; i++)
        {
            int e = list[i]; float ti = i / (float)count;
            t.vtx.Add(L(R, ri, t.ea[e])); t.uv.Add(new Vector2(0f, 1f - ti));
            t.vtx.Add(L(R, ri, t.eb[e])); t.uv.Add(new Vector2(1f, 1f - ti));
            if (i < count && t.SUB > 1)
            {
                float tn = (i + 1) / (float)count;
                for (int s = 1; s < t.SUB; s++)
                {
                    float ts = ti + s * (tn - ti) / t.SUB;
                    t.vtx.Add(L(R, ri, t.sa[e * (t.SUB - 1) + s - 1])); t.uv.Add(new Vector2(0f, 1f - ts));
                    t.vtx.Add(L(R, ri, t.sb[e * (t.SUB - 1) + s - 1])); t.uv.Add(new Vector2(1f, 1f - ts));
                }
            }
        }
        for (int i = 0; i < t.vtx.Count; i++) t.col.Add(white);
        for (int i = 0; i + 3 < t.vtx.Count; i += 2) { t.tri.Add(i); t.tri.Add(i + 1); t.tri.Add(i + 2); t.tri.Add(i + 1); t.tri.Add(i + 3); t.tri.Add(i + 2); }
        t.mesh.Clear();
        t.mesh.SetVertices(t.vtx); t.mesh.SetUVs(0, t.uv); t.mesh.SetColors(t.col); t.mesh.SetTriangles(t.tri, 0, true);
        if (!t.go.activeSelf) t.go.SetActive(true);
        if (!t.logged)
        {
            t.logged = true;
            Debug.Log("[ARCPROP] member " + m.who.id + " slot " + t.slot + ": trail from " + t.file + " (frames " + t.f0 + ".." + (t.f0 + t.n - 1) + ", ring " + t.R +
                      ", " + t.SUB + " sub), first drawn at frame " + F + " with " + count + " segments, " + (tx != null ? tx.name : "no texture"));
        }
    }
}
