using System.Collections.Generic;
using System.IO;
using UnityEngine;

// CUSTOM (2026-12-02): the arcade's own lamp objects for the SIFAS stage lights (SifArcLights, Look > Stage lights > Arcade).
// One arcade lamp per SIFAS lamp type, read from the arcade stage exports (ArcadeStages/<st>/arcstage.json + .bin + PNGs,
// notes/arcade_stage/tools/arc_stage_export.py) with its material: ll3model unlit (ArcStage.shader's base path,
// out = tex x vcol x vModifierColor + 10 x vEmissionColor x mask.y), blend row 1 (opaque), depth write, alpha test as the material.
// Census (notes/arcade_coverage/stage_lights/NOTES.md, tools/arc_lampmesh.py over the exports, tools/arc_lamps.py for the keys):
//   Lens   st104 gk_move_head_lens_001: move_head_lens_01 (lens_001), the moving-head lens disc; key 0.502
//   Bulb   st104 st_decoration_bulb_035_1, one part (59 quads of 0.2): bulb_01 (tx_ef_decoration_circle_bulb_001, alpha test
//          127); key 0.502 (the material's own vEmissionColor)
//   Led    st104 gk_led_parlite_001: LED_Perlite, program 00000010 (emission x tx_gk_led_perlite_mask G). Only the triangles the
//          mask lights (32 of 520: the 0.39 front with the LED dots); the housing is the SIFAS stage's own model. Key 0.392
//   Panel  st105 ef_barlight_mesh_0, one part (a 0.705 x 0.228 quad): barlight_05 (barlight_mask), no mask; key 0.196
// The keys are the lamp rows' emission tracks (motion.pac pid 10). The geometry is put in the asset's own frame: x the longest
// principal axis, y the next, z the facing (the mean vertex normal's side), in units of the x extent, centred on its bounds.
public static class ArcSifLampAssets
{
    public class Asset
    {
        public string name;
        public Vector3[] pos; public Vector2[] uv; public Color32[] col; public int[] idx;
        public float aspect;                       // y extent / x extent
        public Texture2D tex, msk; public bool useMask;
        public bool atest; public float aref; public Vector4 mod; public int type;
        public float key;                          // the arcade emission key; the shader adds 10 x key x the SIFAS colour
    }

    [System.Serializable] class M { public string name, col, msk, vs, ps; public int atest, aref, blendRow, zwrite, type, mskWrap; public float[] mod; }
    [System.Serializable] class R { public string name; public int mat, flip; public float[] rw; }   // rw: arcstage.bin v5 node-local mesh (ArcStageModel.RestMatrix)
    [System.Serializable] class F { public int v; public M[] mats; public R[] meshes; }

    static readonly Dictionary<string, Asset> cache = new Dictionary<string, Asset>();

    // CUSTOM flat lit face for the SIFAS LED lights (user 12-03: "flat them and let them over the whole hole"): a 32-segment
    // disc of diameter 1 in the asset frame (x / y the face, z 0), uv.x = the radius 0 .. 1 (ArcSifLampMesh's soft rim), drawn
    // with _ArcFlat. The arcade par-light front (gk_led_parlite_001, 18 LED dots in a dark face) read as a speck at socket
    // size (11001 pillars: 9 px dots inside a 25 px socket). The disc's level is the SIFAS sprite's own light (SifArcLights
    // LampMesh: uv.y = the sprite texture's mean over its glow), not the arcade key.
    static Asset flatDisc;
    public static Asset FlatDisc(float key)
    {
        if (flatDisc != null) return flatDisc;
        const int S = 32;
        var a = new Asset { name = "flat disc", key = key, aspect = 1f, mod = Vector4.one, aref = 127 };
        a.pos = new Vector3[S + 1]; a.uv = new Vector2[S + 1]; a.col = new Color32[S + 1]; a.idx = new int[S * 3];
        a.pos[0] = Vector3.zero; a.uv[0] = Vector2.zero; a.col[0] = new Color32(255, 255, 255, 255);
        for (int i = 0; i < S; i++)
        {
            float t = 2f * Mathf.PI * i / S;
            a.pos[i + 1] = new Vector3(0.5f * Mathf.Cos(t), 0.5f * Mathf.Sin(t), 0f); a.uv[i + 1] = new Vector2(1f, 0f); a.col[i + 1] = a.col[0];
            a.idx[i * 3] = 0; a.idx[i * 3 + 1] = i + 1; a.idx[i * 3 + 2] = (i + 1) % S + 1;
        }
        a.tex = Texture2D.whiteTexture; a.msk = null; a.useMask = false;
        flatDisc = a;
        return a;
    }

    // CUSTOM (12-03, item F; user: "arcade has spotlights that are much better, can't we replace the whole thing"): a part of an
    // arcade fixture as stored, in arcade stage coordinates (SifArcLights.Fixture places it): its mesh (only the triangles whose
    // centre lies in box, when given), colour map, vModifierColor, bounds and mean normal
    public class Part { public string name; public Mesh mesh; public Texture2D tex; public Vector4 mod; public Bounds b; public Vector3 normal; }
    static readonly Dictionary<string, Part> parts = new Dictionary<string, Part>();
    public static Part GetPart(string stage, string mesh, Bounds box)
    {
        var id = stage + "/" + mesh + "/" + box.ToString("F3");
        Part p;
        if (parts.TryGetValue(id, out p)) return p;
        p = null;
        try
        {
            var dir = ArcStageModel.DirOf(stage);
            Vector3[] pos, nor; Vector2[] uv; Color32[] col; int[] idx; M mat;
            ReadRaw(dir, mesh, out pos, out nor, out uv, out col, out idx, out mat);
            var keep = new List<int>(); var map = new Dictionary<int, int>();
            var vp = new List<Vector3>(); var vu = new List<Vector2>(); var vc = new List<Color32>(); var vn = Vector3.zero;
            bool all = box.size == Vector3.zero;
            for (int t = 0; t + 2 < idx.Length; t += 3)
            {
                if (!all && !box.Contains((pos[idx[t]] + pos[idx[t + 1]] + pos[idx[t + 2]]) / 3f)) continue;
                for (int j = 0; j < 3; j++)
                {
                    int s = idx[t + j], d;
                    if (!map.TryGetValue(s, out d)) { d = vp.Count; map[s] = d; vp.Add(pos[s]); vu.Add(uv[s]); vc.Add(col[s]); vn += nor[s]; }
                    keep.Add(d);
                }
            }
            if (keep.Count == 0) throw new System.Exception("no triangles in the box");
            var m = new Mesh { name = "ArcSif fixture " + mesh, hideFlags = HideFlags.DontSave };
            m.SetVertices(vp); m.SetUVs(0, vu); m.SetColors(vc); m.SetTriangles(keep, 0); m.RecalculateBounds();
            p = new Part { name = id, mesh = m, tex = Tex(dir, mat.col, true, false), mod = V(mat.mod, Vector4.one), b = m.bounds, normal = vn.normalized };
            Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[ARCLIGHTS] arcade fixture part {0} ({1}): {2} vertices, {3} triangles, bounds {4} .. {5}, mean normal {6}",
                mesh, mat.name, vp.Count, keep.Count / 3, p.b.min.ToString("F3"), p.b.max.ToString("F3"), p.normal.ToString("F3")));
        }
        catch (System.Exception e) { Debug.LogError("[ARCLIGHTS] arcade fixture part " + id + ": " + e.Message); }
        parts[id] = p;
        return p;
    }

    // part: -1 = the whole mesh, else the connected part that holds the mesh's first triangle; maskFaces: only the triangles whose
    // uv box reaches a mask texel with G > 0.5
    public static Asset Get(string stage, string mesh, bool onePart, bool maskFaces, float key)
    {
        var id = stage + "/" + mesh;
        Asset a;
        if (cache.TryGetValue(id, out a)) return a;
        a = null;
        try { a = Load(ArcStageModel.DirOf(stage), mesh, onePart, maskFaces, key); }
        catch (System.Exception e) { Debug.LogError("[ARCLIGHTS] arcade lamp " + id + ": " + e.Message); }
        if (a != null) a.name = id;
        cache[id] = a;
        return a;
    }

    static Asset Load(string dir, string mesh, bool onePart, bool maskFaces, float key)
    {
        Vector3[] pos, nor; Vector2[] uv; Color32[] col; int[] idx; M mat;
        ReadRaw(dir, mesh, out pos, out nor, out uv, out col, out idx, out mat);
        return Build(dir, mesh, pos, nor, uv, col, idx, mat, onePart, maskFaces, key);
    }

    // one mesh of an export as stored (arcade stage coordinates), the material record, the winding flip applied
    static void ReadRaw(string dir, string mesh, out Vector3[] pos, out Vector3[] nor, out Vector2[] uv, out Color32[] col, out int[] idx, out M mat)
    {
        var jp = Path.Combine(dir, "arcstage.json"); var bp = Path.Combine(dir, "arcstage.bin");
        if (!File.Exists(jp) || !File.Exists(bp)) throw new System.Exception("export missing in " + dir);
        var sf = JsonUtility.FromJson<F>(File.ReadAllText(jp));
        int k = -1;
        for (int i = 0; i < sf.meshes.Length; i++) if (sf.meshes[i].name == mesh) { k = i; break; }
        if (k < 0) throw new System.Exception("mesh " + mesh + " not in the export");
        var rec = sf.meshes[k]; mat = sf.mats[rec.mat];
        pos = null; nor = null; uv = null; col = null; idx = null;
        using (var br = new BinaryReader(File.OpenRead(bp)))
        {
            if (new string(br.ReadChars(4)) != "ASTG") throw new System.Exception("arcstage.bin: bad magic");
            int ver = br.ReadInt32(), n = br.ReadInt32();
            if (ver < 1 || ver > 5 || n != sf.meshes.Length) throw new System.Exception("arcstage.bin: version " + ver + ", " + n + " meshes");
            for (int j = 0; j <= k; j++)
            {
                int cnt = br.ReadInt32(), ni = br.ReadInt32(), hasTan = br.ReadInt32(), hasH = ver >= 2 ? br.ReadInt32() : 0;
                long size = (long)cnt * (12 + 12 + 8 + 4) + (hasTan != 0 ? cnt * 16L : 0) + (hasH != 0 ? cnt * 4L : 0) + ni * 4L + (ver >= 3 ? cnt * 12L : 0);
                if (j < k) { br.BaseStream.Seek(size, SeekOrigin.Current); if (ver >= 4 && br.ReadInt32() != 0) br.BaseStream.Seek(cnt * 8L, SeekOrigin.Current); continue; }
                pos = new Vector3[cnt]; nor = new Vector3[cnt]; uv = new Vector2[cnt]; col = new Color32[cnt];
                for (int q = 0; q < cnt; q++) pos[q] = new Vector3(br.ReadSingle(), br.ReadSingle(), br.ReadSingle());
                for (int q = 0; q < cnt; q++) nor[q] = new Vector3(br.ReadSingle(), br.ReadSingle(), br.ReadSingle());
                for (int q = 0; q < cnt; q++) uv[q] = new Vector2(br.ReadSingle(), br.ReadSingle());
                for (int q = 0; q < cnt; q++) { var b = br.ReadBytes(4); col[q] = new Color32(b[0], b[1], b[2], b[3]); }
                if (hasTan != 0) br.BaseStream.Seek(cnt * 16L, SeekOrigin.Current);
                if (hasH != 0) br.BaseStream.Seek(cnt * 4L, SeekOrigin.Current);
                idx = new int[ni]; for (int q = 0; q < ni; q++) idx[q] = br.ReadInt32();
            }
        }
        if (rec.flip != 0) for (int j = 0; j + 2 < idx.Length; j += 3) { int x = idx[j]; idx[j] = idx[j + 2]; idx[j + 2] = x; }
        // v5 node-local mesh: back to the rest world, as the v4 exports stored it (rw keeps orientation: the winding holds)
        if (ArcStageModel.RestMatrix(rec.rw, out var rw))
        {
            var nt = rw.inverse.transpose;
            for (int q = 0; q < pos.Length; q++) { pos[q] = rw.MultiplyPoint3x4(pos[q]); nor[q] = nt.MultiplyVector(nor[q]).normalized; }
        }
    }

    static Asset Build(string dir, string mesh, Vector3[] pos, Vector3[] nor, Vector2[] uv, Color32[] col, int[] idx, M mat, bool onePart, bool maskFaces, float key)
    {
        var a = new Asset { key = key, atest = mat.atest != 0, aref = mat.aref, type = mat.type, mod = V(mat.mod, Vector4.one) };
        a.tex = Tex(dir, mat.col, true, false);
        bool progMask = mat.ps != null && mat.ps.Length == 8 && mat.ps[6] != '0';
        Texture2D mskRead = progMask && !string.IsNullOrEmpty(mat.msk) ? Tex(dir, mat.msk, mat.mskWrap != 0, true) : null;
        a.msk = mskRead; a.useMask = mskRead != null;

        // the triangles to keep
        var keep = new List<int>();
        int[] part = null;
        if (onePart)
        {
            part = new int[pos.Length]; for (int i = 0; i < part.Length; i++) part[i] = i;
            System.Func<int, int> fd = null; fd = x => { while (part[x] != x) { part[x] = part[part[x]]; x = part[x]; } return x; };
            for (int t = 0; t + 2 < idx.Length; t += 3) { int r0 = fd(idx[t]); part[fd(idx[t + 1])] = r0; part[fd(idx[t + 2])] = r0; }
            int p0 = fd(idx[0]); var inPart = new int[part.Length];
            for (int i = 0; i < part.Length; i++) inPart[i] = fd(i) == p0 ? 1 : 0;
            part = inPart;
        }
        Color32[] mpx = maskFaces && mskRead != null ? mskRead.GetPixels32() : null;
        for (int t = 0; t + 2 < idx.Length; t += 3)
        {
            if (part != null && part[idx[t]] == 0) continue;
            if (mpx != null && !MaskLit(mpx, mskRead.width, mskRead.height, uv[idx[t]], uv[idx[t + 1]], uv[idx[t + 2]])) continue;
            keep.Add(idx[t]); keep.Add(idx[t + 1]); keep.Add(idx[t + 2]);
        }
        if (keep.Count == 0) throw new System.Exception("no triangles kept in " + mesh);
        if (maskFaces && mskRead != null) mskRead.Apply(true, true);   // done reading: upload, no longer readable

        // remap to the used vertices
        var map = new Dictionary<int, int>(); var vp = new List<Vector3>(); var vn = Vector3.zero;
        var vu = new List<Vector2>(); var vc = new List<Color32>(); var ni2 = new int[keep.Count];
        for (int i = 0; i < keep.Count; i++)
        {
            int s = keep[i], d;
            if (!map.TryGetValue(s, out d)) { d = vp.Count; map[s] = d; vp.Add(pos[s]); vu.Add(uv[s]); vc.Add(col[s]); vn += nor[s]; }
            ni2[i] = d;
        }
        // principal axes
        var c = Vector3.zero; foreach (var p in vp) c += p; c /= vp.Count;
        var cov = new float[3, 3];
        foreach (var p in vp) { var d = p - c; for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) cov[i, j] += d[i] * d[j]; }
        var ax = Eigen(cov);
        var ext = new float[3]; var lo = new float[3]; var hi = new float[3];
        for (int i = 0; i < 3; i++) { lo[i] = float.MaxValue; hi[i] = float.MinValue; foreach (var p in vp) { float f = Vector3.Dot(p - c, ax[i]); lo[i] = Mathf.Min(lo[i], f); hi[i] = Mathf.Max(hi[i], f); } ext[i] = hi[i] - lo[i]; }
        var order = new List<int> { 0, 1, 2 }; order.Sort((x, y) => ext[y].CompareTo(ext[x]));   // longest first
        Vector3 X = ax[order[0]], Y = ax[order[1]], Z = Vector3.Cross(X, Y).normalized;
        if (Vector3.Dot(Z, vn) < 0f) { Z = -Z; Y = -Y; }   // facing the mean normal, right-handed
        float ex = Mathf.Max(ext[order[0]], 1e-6f);
        var mid = c + X * (0.5f * (lo[order[0]] + hi[order[0]])) + ax[order[1]] * (0.5f * (lo[order[1]] + hi[order[1]])) + ax[order[2]] * (0.5f * (lo[order[2]] + hi[order[2]]));
        a.pos = new Vector3[vp.Count];
        for (int i = 0; i < vp.Count; i++) { var d = vp[i] - mid; a.pos[i] = new Vector3(Vector3.Dot(d, X), Vector3.Dot(d, Y), Vector3.Dot(d, Z)) / ex; }
        a.uv = vu.ToArray(); a.col = vc.ToArray(); a.idx = ni2;
        a.aspect = ext[order[1]] / ex;
        Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[ARCLIGHTS] arcade lamp {0} ({1}): {2} vertices, {3} triangles, {4:F3} x {5:F3} x {6:F3}, mask {7}, alpha test {8}, key {9:F3}",
            mesh, mat.name, vp.Count, ni2.Length / 3, ex, ext[order[1]], ext[order[2]], a.useMask, a.atest, key));
        return a;
    }

    static Vector4 V(float[] f, Vector4 d) { return f != null && f.Length >= 4 ? new Vector4(f[0], f[1], f[2], f[3]) : d; }

    // a texture of the export (as ArcStageModel: sRGB, mips, trilinear); readable: kept on the CPU (the caller applies it)
    static Texture2D Tex(string dir, string name, bool wrap, bool readable)
    {
        if (string.IsNullOrEmpty(name)) return null;
        var p = Path.Combine(dir, name + ".png");
        if (!File.Exists(p)) throw new System.Exception("texture " + p + " missing");
        var t = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = name, hideFlags = HideFlags.DontSave };
        if (!t.LoadImage(File.ReadAllBytes(p), !readable)) throw new System.Exception("texture " + p + " unreadable");
        t.wrapMode = wrap ? TextureWrapMode.Repeat : TextureWrapMode.Clamp; t.filterMode = FilterMode.Trilinear;
        return t;
    }

    // does the triangle's uv box reach a mask texel with G > 0.5 (Unity uv: texel y = v x (h - 1), wrapped)
    static bool MaskLit(Color32[] px, int w, int h, Vector2 a, Vector2 b, Vector2 c)
    {
        var lo = Vector2.Min(a, Vector2.Min(b, c)); var hi = Vector2.Max(a, Vector2.Max(b, c));
        int x0 = Mathf.FloorToInt(lo.x * (w - 1)), x1 = Mathf.CeilToInt(hi.x * (w - 1)), y0 = Mathf.FloorToInt(lo.y * (h - 1)), y1 = Mathf.CeilToInt(hi.y * (h - 1));
        for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++)
            if (px[((y % h) + h) % h * w + ((x % w) + w) % w].g > 127) return true;
        return false;
    }

    // eigenvectors of a symmetric 3 x 3 matrix (Jacobi rotations)
    static Vector3[] Eigen(float[,] a)
    {
        var m = (float[,])a.Clone(); var v = new float[3, 3] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };
        for (int it = 0; it < 50; it++)
        {
            int p = 0, q = 1; float big = Mathf.Abs(m[0, 1]);
            if (Mathf.Abs(m[0, 2]) > big) { p = 0; q = 2; big = Mathf.Abs(m[0, 2]); }
            if (Mathf.Abs(m[1, 2]) > big) { p = 1; q = 2; big = Mathf.Abs(m[1, 2]); }
            if (big < 1e-12f) break;
            float th = 0.5f * Mathf.Atan2(2f * m[p, q], m[q, q] - m[p, p]);
            float cs = Mathf.Cos(th), sn = Mathf.Sin(th);
            for (int k = 0; k < 3; k++) { float mkp = m[k, p], mkq = m[k, q]; m[k, p] = cs * mkp - sn * mkq; m[k, q] = sn * mkp + cs * mkq; }
            for (int k = 0; k < 3; k++) { float mpk = m[p, k], mqk = m[q, k]; m[p, k] = cs * mpk - sn * mqk; m[q, k] = sn * mpk + cs * mqk; }
            for (int k = 0; k < 3; k++) { float vkp = v[k, p], vkq = v[k, q]; v[k, p] = cs * vkp - sn * vkq; v[k, q] = sn * vkp + cs * vkq; }
        }
        return new[] { new Vector3(v[0, 0], v[1, 0], v[2, 0]).normalized, new Vector3(v[0, 1], v[1, 1], v[2, 1]).normalized, new Vector3(v[0, 2], v[1, 2], v[2, 2]).normalized };
    }
}
