using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

// Set-down cache (user 12-09 audit, notes/audit_1209/loading.md item 1). The set-down of the head accessories onto the SIFAS hair
// (SetDownCore in ArcHd.cs: three SdSurf grids, clusters, Gauss-Newton fits per cluster) ran on the main thread at every MV
// load: 13-100 ms a member, ~425 ms of the 939 ms outfit step with 9 SIFAS-head outfits (h8_fold10_arc_tip), 180 ms for one
// Ruby outfit. It is a pure function of its inputs, so its result is kept on disk and the next load with the same inputs reads
// it instead.
// Key: a 128-bit hash over exactly what SetDownCore reads (every ds mesh's fields it uses: vertices, normals, triangles, skin;
// every arcade node's name, parent, matrices and hair-joint flag; the outfit root and its parents' transforms; the outfit's
// phys.json strands; the SIFAS hair MakeSifHair built: points, triangles, head frames, bone names, bind poses; the set-down
// constants and -archdhairdiff), plus SdCacheVer and the Unity version (its native matrix / quaternion code). Any other
// SIFAS head, outfit, scale or slot place is another key, so the cache can never serve another result than the computation:
// it only skips it. A change to SetDownCore or a helper it calls must bump SdCacheVer (listed above SetDownCore).
// Result: the log lines, sdKeep, the vertices / normals of every mesh it replaced (raw float bits) and the chain-root
// SetPositionAndRotation calls with their exact arguments, replayed in the same order. MakeSifHair runs on a hit too (Build
// reuses its SifHair for the hair-borne and kept pieces, and the key needs it).
// Files: <BakeCache root>/setdown/<outfit folder>_<root name>.m<member>.<12 hex>.sd (BakeCache root: MvApp.WritableDir, as
// the hand bake; editor: <project>/Library/BakeCache); the newest SdCacheSlots per outfit and member are kept (a hit refreshes
// its time). Written as temp file + move / replace; any IO error = a miss (computed as before), a failed write only logs.
//   -archdsetdowncache 0        off (computed every load, as before)
//   -archdsetdowncache verify   always computed; the result is checked against its own serialized form and against the cached
//                               file for this key (when there is one); logs the max difference (must be 0); writes nothing
//   (-archdmeshcheck: off, its old-way meshes are set down too)
// Log, one line per member: [ARCHD] member N setdown cache: hit | miss (...) | verify ... | off, with the ms.
public partial class ArcHd
{
    static readonly string SdCacheMode = ArcDance.Arg("-archdsetdowncache") ?? "1";
    const string SdCacheVer = "setdown3";   // setdown2 (12-14): tops pieces stay (SdTops); setdown3: tops seated with the neck (SeatTops)
    const int SdCacheSlots = 4;
    const int SdMagic = 0x31434453;   // "SDC1"
    // what SetDownCore did, recorded while sdOut is set (ArcHd.cs) and read back from a cache file
    class SdOut
    {
        public List<string> log = new List<string>();   // "\u0001" + text after "[ARCHD] member <slot> setdown", or the whole line
        public List<KeyValuePair<int, List<int[]>>> keep = new List<KeyValuePair<int, List<int[]>>>();
        public List<int> mi = new List<int>(); public List<Vector3[]> mv = new List<Vector3[]>(), mn = new List<Vector3[]>();
        public List<int> ni = new List<int>(); public List<Vector3> np = new List<Vector3>(); public List<Quaternion> nr = new List<Quaternion>();
    }
    SdOut sdOut;
    string SdLogPre() { return "[ARCHD] member " + slotN + " setdown"; }
    void SdLog(string s)
    {
        Debug.Log(s);
        if (sdOut == null) return;
        var pre = SdLogPre();
        sdOut.log.Add(s.StartsWith(pre, System.StringComparison.Ordinal) ? "\u0001" + s.Substring(pre.Length) : s);
    }

    // head accessories onto the SIFAS hair (night G); audit 12-03: returns the SIFAS hair it built (Build reuses it for the
    // hair-borne pieces instead of a second MakeSifHair; the set-down moves only outfit nodes under the arcade head, which
    // MakeSifHair does not read); olds: -archdmeshcheck's old-way meshes (null when off), set down with ds
    SifHair SetDownHeadAcce(MeshData[] ds, string dir, SkinnedMeshRenderer body, float outfitScale, MeshData[] olds)
    {
        sdKeep.Clear();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var h = MakeSifHair(body, outfitScale); if (h == null || h.tris == null || h.tris.t.Length == 0) return h;
        long msHair = sw.ElapsedMilliseconds;
        var ic = System.Globalization.CultureInfo.InvariantCulture;
        string pre = "[ARCHD] member " + slotN + " setdown cache";
        bool on = SdCacheMode != "0" && !MeshCheck, verify = SdCacheMode == "verify";
        byte[] key = null; string cf = null;
        if (on)
        {
            try { key = SdKey(h, ds, dir); cf = SdSlot(SdCacheFile(dir), key, !verify); }
            catch (System.Exception e) { Debug.LogWarning(pre + ": no key (" + e.GetType().Name + ": " + e.Message + "), computed"); key = null; }
        }
        long msKey = sw.ElapsedMilliseconds - msHair;
        string why = !on ? (MeshCheck ? "off (-archdmeshcheck)" : "off (-archdsetdowncache 0)") : key == null ? "miss (no key)" : null;
        if (key != null && !verify)
        {
            long t0 = sw.ElapsedMilliseconds; string err;
            var got = SdRead(cf, key, out err);
            if (got != null)
            {
                err = SdCheck(got, ds);
                if (err == null)
                {
                    SdApply(got, ds);
                    Debug.Log(string.Format(ic, "{0}: hit, {1} ms (SIFAS hair {2}, key {3}, read and apply {4} ms) {5}", pre, sw.ElapsedMilliseconds, msHair, msKey, sw.ElapsedMilliseconds - t0, Path.GetFileName(cf)));
                    return h;
                }
                why = "miss (file does not fit the meshes: " + err + ")";
            }
            else why = "miss (" + (err ?? "no entry") + ")";
        }
        long tc = sw.ElapsedMilliseconds;
        var cap = key != null ? new SdOut() : null;
        sdOut = cap;
        try { SetDownCore(h, ds, dir, olds); }
        finally { sdOut = null; }
        long msCore = sw.ElapsedMilliseconds - tc;
        if (cap == null) { Debug.Log(string.Format(ic, "{0}: {1}, computed in {2} ms (SIFAS hair {3}, set-down {4} ms)", pre, why, sw.ElapsedMilliseconds, msHair, msCore)); return h; }
        foreach (var kv in sdKeep) cap.keep.Add(new KeyValuePair<int, List<int[]>>(kv.Key, kv.Value.Select(a => (int[])a.Clone()).ToList()));
        byte[] bytes = null;
        try { bytes = SdBytes(key, cap); } catch (System.Exception e) { Debug.LogWarning(pre + ": not serialized (" + e.GetType().Name + ": " + e.Message + ")"); }
        if (verify)
        {   // computed vs its own serialized form (the write / read path), and vs the file the cache holds for this key
            string rt, fl;
            if (bytes == null) rt = "not serialized";
            else
            {
                string e1; var back = SdParse(bytes, key, out e1);
                rt = back == null ? "unreadable (" + e1 + ")" : SdDiff(cap, back);
            }
            string e2; var file = File.Exists(cf) ? SdRead(cf, key, out e2) : null;
            fl = file != null ? SdDiff(cap, file) + " " + Path.GetFileName(cf) : "no cached entry for this key (" + Path.GetFileName(cf) + ")";
            Debug.Log(string.Format(ic, "{0} verify: round trip {1}; cached file {2}; computed in {3} ms (SIFAS hair {4}, key {5}, set-down {6} ms)", pre, rt, fl, sw.ElapsedMilliseconds, msHair, msKey, msCore));
            return h;
        }
        long tw = sw.ElapsedMilliseconds;
        if (bytes != null) SdWrite(cf, bytes, pre);
        Debug.Log(string.Format(ic, "{0}: {1}, computed in {2} ms (SIFAS hair {3}, key {4}, set-down {5}, write {6} ms)", pre, why, sw.ElapsedMilliseconds, msHair, msKey, msCore, sw.ElapsedMilliseconds - tw));
        return h;
    }

    // <BakeCache root>/setdown/<outfit folder>_<root name>.m<member> (no extension; SdSlot adds the key). Main thread.
    string SdCacheFile(string dir)
    {
        string baseDir = Application.isEditor ? Path.Combine(Path.Combine(GameDir.Root, "Library"), "BakeCache") : MvApp.WritableDir("BakeCache");
        var stem = (Path.GetFileName(dir) ?? "") + "_" + root.name + ".m" + memberId;
        foreach (var c in Path.GetInvalidFileNameChars()) stem = stem.Replace(c, '_');
        return Path.Combine(Path.Combine(baseDir, "setdown"), stem.Replace('*', '_').Replace('?', '_'));
    }
    // the file for this key; the newest SdCacheSlots of the stem are kept (as ArcDance.BakeSlot). evict false (verify): nothing
    // is touched
    static string SdSlot(string stemPath, byte[] key, bool evict)
    {
        var dir = Path.GetDirectoryName(stemPath); var stem = Path.GetFileName(stemPath);
        var cf = Path.Combine(dir, stem + "." + System.BitConverter.ToString(key, 0, 6).Replace("-", "").ToLowerInvariant() + ".sd");
        if (!evict) return cf;
        try
        {
            Directory.CreateDirectory(dir);
            if (File.Exists(cf)) File.SetLastWriteTimeUtc(cf, System.DateTime.UtcNow);
            var cfName = Path.GetFileName(cf);
            var old = new DirectoryInfo(dir).GetFiles(stem + ".????????????.sd").Where(x => !string.Equals(x.Name, cfName, System.StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(x => x.LastWriteTimeUtc).Skip(SdCacheSlots - 1);
            foreach (var x in old) try { x.Delete(); } catch (System.Exception e) { Debug.LogWarning("[ARCHD] setdown cache " + x.FullName + " not deleted: " + e.Message); }
        }
        catch (System.Exception e) { Debug.LogWarning("[ARCHD] setdown cache slots in " + dir + ": " + e.Message); }
        return cf;
    }

    // 128-bit key over every input of SetDownCore (not cryptographic: two xxHash64-style lanes over the raw 32-bit words; the
    // inputs are our own files, nobody crafts collisions). Main thread (Transform reads).
    sealed class SdHash
    {
        const ulong P1 = 11400714785074694791UL, P2 = 14029467366897019727UL, P3 = 1609587929392839161UL, P4 = 9650029242287828579UL, P5 = 2870177450012600261UL;
        ulong a = unchecked(P1 + P2), b = P5; long n;
        static ulong Rotl(ulong x, int r) { return (x << r) | (x >> (64 - r)); }
        public void U(uint x)
        {
            a = Rotl(a + x * P2, 31) * P1;
            b = Rotl(b ^ ((x + (ulong)n) * P3), 27) * P1 + P4;
            n++;
        }
        public void I(int x) { U((uint)x); }
        public void F(float x) { U(System.BitConverter.ToUInt32(System.BitConverter.GetBytes(x), 0)); }
        public void B(bool x) { U(x ? 1u : 0u); }
        public void S(string s) { if (s == null) { U(0xFFFFFFFFu); return; } I(s.Length); foreach (char c in s) U(c); }
        public void M(Matrix4x4 m) { Arr(new[] { m }); }
        public void Arr<T>(T[] x) where T : struct
        {
            if (x == null) { U(0xFFFFFFFEu); return; }
            I(x.Length);
            var w = System.Runtime.InteropServices.MemoryMarshal.Cast<T, uint>(new System.ReadOnlySpan<T>(x));
            for (int i = 0; i < w.Length; i++) U(w[i]);
        }
        static ulong Aval(ulong h) { h ^= h >> 33; h *= P2; h ^= h >> 29; h *= P3; h ^= h >> 32; return h; }
        public byte[] Done()
        {
            var r = new byte[16];
            System.BitConverter.GetBytes(Aval(a ^ (ulong)n)).CopyTo(r, 0);
            System.BitConverter.GetBytes(Aval(b + (ulong)n * P5)).CopyTo(r, 8);
            return r;
        }
    }
    byte[] SdKey(SifHair h, MeshData[] ds, string dir)
    {
        var k = new SdHash();
        k.S(SdCacheVer); k.S(Application.unityVersion);
        foreach (var c in new[] { SdLink, SdNear, SdMove, SdTurn, SdGain, SdInTol, SdInGain, SdOff, SdScale.x, SdScale.y }) k.F(c);
        k.B(HairDiffKeep); k.B(SdTops); k.B(SeatTops);
        // the outfit root and everything above it (world matrices of the nodes come from this chain)
        k.M(root.localToWorldMatrix); k.M(root.worldToLocalMatrix);
        for (var t = root; t != null; t = t.parent) { var lp = t.localPosition; var lr = t.localRotation; var ls = t.localScale; k.Arr(new[] { lp, ls }); k.Arr(new[] { lr }); }
        // arcade nodes
        var idx = new Dictionary<Transform, int>(); for (int i = 0; i < nodes.Length; i++) idx[nodes[i]] = i;
        k.I(nodes.Length); k.I(System.Array.IndexOf(nodes, arcHead));
        k.B(HairSwingJoints != null); k.I(HairSwingJoints != null ? HairSwingJoints.Count : -1);
        for (int i = 0; i < nodes.Length; i++)
        {
            var t = nodes[i]; int par; if (t.parent == null || !idx.TryGetValue(t.parent, out par)) par = t.parent == root ? -2 : -1;
            k.S(t.name); k.I(par); k.B(t == arcHead || t.IsChildOf(arcHead)); k.B(HairSwingJoints != null && HairSwingJoints.Contains(t));
            k.M(t.localToWorldMatrix); k.Arr(new[] { t.position, t.localPosition, t.localScale }); k.Arr(new[] { t.localRotation });
        }
        // outfit meshes
        k.I(ds.Length);
        foreach (var d in ds)
        {
            k.S(d.name); k.B(d.skip); k.I(d.part); k.I(d.node); k.I(d.col); k.B(d.headX); k.B(d.faceFront); k.I(d.nv);
            k.Arr(d.v); k.Arr(d.n); k.Arr(d.tri); k.Arr(d.bones); k.Arr(d.bp); k.Arr(d.bw);
        }
        // the outfit's strands (phys.json)
        var st = ArcSwing.Strands(dir);
        k.I(st != null ? st.Count : -1);
        if (st != null) foreach (var s in st) { k.I(s.Length); foreach (var nm in s) k.S(nm); }
        // the SIFAS hair (MakeSifHair's result; StrandStart reads its renderers' bone names and bind poses)
        k.F(h.unit); k.M(h.Q); k.Arr(h.p); k.Arr(h.tris.p); k.Arr(h.tris.t); k.Arr(h.G);
        k.I(h.r.Length);
        foreach (var r in h.r)
        {
            var bones = r.bones; k.I(bones.Length); foreach (var b in bones) k.S(b != null ? b.name : null);
            k.Arr(r.sharedMesh.bindposes);
        }
        return k.Done();
    }

    // file: magic, key, log, keep, meshes, node moves; floats as their raw bits (BinaryWriter / BinaryReader)
    static byte[] SdBytes(byte[] key, SdOut o)
    {
        using (var ms = new MemoryStream())
        using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8))
        {
            w.Write(SdMagic); w.Write(key.Length); w.Write(key);
            w.Write(o.log.Count); foreach (var s in o.log) w.Write(s);
            w.Write(o.keep.Count);
            foreach (var kv in o.keep) { w.Write(kv.Key); w.Write(kv.Value.Count); foreach (var a in kv.Value) { w.Write(a.Length); foreach (int x in a) w.Write(x); } }
            w.Write(o.mi.Count);
            for (int i = 0; i < o.mi.Count; i++)
            {
                w.Write(o.mi[i]);
                foreach (var a in new[] { o.mv[i], o.mn[i] })
                {
                    w.Write(a != null); if (a == null) continue;
                    w.Write(a.Length); foreach (var p in a) { w.Write(p.x); w.Write(p.y); w.Write(p.z); }
                }
            }
            w.Write(o.ni.Count);
            for (int i = 0; i < o.ni.Count; i++)
            {
                w.Write(o.ni[i]); var p = o.np[i]; var q = o.nr[i];
                w.Write(p.x); w.Write(p.y); w.Write(p.z); w.Write(q.x); w.Write(q.y); w.Write(q.z); w.Write(q.w);
            }
            w.Write(SdMagic);
            w.Flush();
            return ms.ToArray();
        }
    }
    // null when the bytes are not a whole file for this key (err says why)
    static SdOut SdParse(byte[] b, byte[] key, out string err)
    {
        err = null;
        try
        {
            using (var r = new BinaryReader(new MemoryStream(b, false), System.Text.Encoding.UTF8))
            {
                if (r.ReadInt32() != SdMagic) { err = "not a set-down cache file"; return null; }
                var k = r.ReadBytes(r.ReadInt32());
                if (!k.SequenceEqual(key)) { err = "key differs"; return null; }
                var o = new SdOut();
                int n = r.ReadInt32(); for (int i = 0; i < n; i++) o.log.Add(r.ReadString());
                n = r.ReadInt32();
                for (int i = 0; i < n; i++)
                {
                    int mi = r.ReadInt32(), c = r.ReadInt32(); var l = new List<int[]>(c);
                    for (int j = 0; j < c; j++) { var a = new int[r.ReadInt32()]; for (int x = 0; x < a.Length; x++) a[x] = r.ReadInt32(); l.Add(a); }
                    o.keep.Add(new KeyValuePair<int, List<int[]>>(mi, l));
                }
                n = r.ReadInt32();
                for (int i = 0; i < n; i++)
                {
                    o.mi.Add(r.ReadInt32());
                    for (int j = 0; j < 2; j++)
                    {
                        Vector3[] a = null;
                        if (r.ReadBoolean()) { a = new Vector3[r.ReadInt32()]; for (int x = 0; x < a.Length; x++) a[x] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()); }
                        (j == 0 ? o.mv : o.mn).Add(a);
                    }
                }
                n = r.ReadInt32();
                for (int i = 0; i < n; i++)
                {
                    o.ni.Add(r.ReadInt32());
                    o.np.Add(new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()));
                    o.nr.Add(new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle()));
                }
                if (r.ReadInt32() != SdMagic || r.BaseStream.Position != b.Length) { err = "truncated or longer than written"; return null; }
                return o;
            }
        }
        catch (System.Exception e) { err = e.GetType().Name + ": " + e.Message; return null; }
    }
    static SdOut SdRead(string cf, byte[] key, out string err)
    {
        err = null;
        byte[] b;
        try { if (!File.Exists(cf)) return null; b = File.ReadAllBytes(cf); }
        catch (System.Exception e) { err = "unreadable: " + e.Message; return null; }
        return SdParse(b, key, out err);
    }
    static void SdWrite(string cf, byte[] bytes, string pre)
    {
        var tmp = cf + "." + System.Diagnostics.Process.GetCurrentProcess().Id + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cf));
            File.WriteAllBytes(tmp, bytes);
            // atomic as ArcDance.BakeSave: Move when there is none, else Replace (a reader sees the old or the new file)
            if (!File.Exists(cf)) { try { File.Move(tmp, cf); return; } catch (IOException) { if (!File.Exists(cf)) throw; } }
            File.Replace(tmp, cf, null);
        }
        catch (System.Exception e) { Debug.LogWarning(pre + ": not written (" + e.Message + ")"); try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
    }
    // null when o fits these meshes and nodes (same key, so it should; a damaged file must not throw in Build)
    string SdCheck(SdOut o, MeshData[] ds)
    {
        if (o.mv.Count != o.mi.Count || o.mn.Count != o.mi.Count || o.np.Count != o.ni.Count || o.nr.Count != o.ni.Count) return "counts";
        for (int i = 0; i < o.mi.Count; i++)
        {
            int di = o.mi[i]; if (di < 0 || di >= ds.Length) return "mesh " + di;
            var d = ds[di];
            if (d.v == null || o.mv[i] == null || o.mv[i].Length != d.v.Length) return "vertices of " + d.name;
            if ((d.n == null) != (o.mn[i] == null) || (d.n != null && o.mn[i].Length != d.n.Length)) return "normals of " + d.name;
        }
        foreach (var kv in o.keep)
        {
            if (kv.Key < 0 || kv.Key >= ds.Length) return "kept mesh " + kv.Key;
            foreach (var a in kv.Value) foreach (int k in a) if (k < 0 || k >= ds[kv.Key].nv) return "kept vertex of " + ds[kv.Key].name;
        }
        foreach (int i in o.ni) if (i < 0 || i >= nodes.Length) return "node " + i;
        return null;
    }
    // what SetDownCore leaves behind, in its order: the log lines, the replaced meshes (a copy as SetDownCore makes, never the
    // parsed arrays), sdKeep, the chain-root moves
    void SdApply(SdOut o, MeshData[] ds)
    {
        var pre = SdLogPre();
        foreach (var s in o.log) Debug.Log(s.Length > 0 && s[0] == '\u0001' ? pre + s.Substring(1) : s);
        for (int i = 0; i < o.mi.Count; i++) { int di = o.mi[i]; var nd = ds[di].WithTri(ds[di].tri); nd.v = o.mv[i]; nd.n = o.mn[i]; ds[di] = nd; }
        foreach (var kv in o.keep) sdKeep[kv.Key] = kv.Value;
        for (int i = 0; i < o.ni.Count; i++) nodes[o.ni[i]].SetPositionAndRotation(o.np[i], o.nr[i]);
    }
    // verify: "max difference X (n of N values differ)", or what differs in structure
    static string SdDiff(SdOut a, SdOut b)
    {
        var ic = System.Globalization.CultureInfo.InvariantCulture;
        if (!a.log.SequenceEqual(b.log)) return "log lines differ";
        if (a.keep.Count != b.keep.Count) return "kept clusters differ";
        for (int i = 0; i < a.keep.Count; i++)
            if (a.keep[i].Key != b.keep[i].Key || a.keep[i].Value.Count != b.keep[i].Value.Count || a.keep[i].Value.Where((x, j) => !x.SequenceEqual(b.keep[i].Value[j])).Any()) return "kept clusters differ";
        if (!a.mi.SequenceEqual(b.mi) || !a.ni.SequenceEqual(b.ni)) return "moved meshes / nodes differ";
        long n = 0, bad = 0; double max = 0;
        System.Action<float, float> C = (x, y) =>
        {
            n++;
            if (System.BitConverter.ToUInt32(System.BitConverter.GetBytes(x), 0) == System.BitConverter.ToUInt32(System.BitConverter.GetBytes(y), 0)) return;
            bad++; double d = System.Math.Abs((double)x - y); max = System.Math.Max(max, double.IsNaN(d) ? double.PositiveInfinity : d);
        };
        for (int i = 0; i < a.mi.Count; i++)
            for (int j = 0; j < 2; j++)
            {
                var x = j == 0 ? a.mv[i] : a.mn[i]; var y = j == 0 ? b.mv[i] : b.mn[i];
                if ((x == null) != (y == null) || (x != null && x.Length != y.Length)) return "mesh " + a.mi[i] + " array sizes differ";
                if (x != null) for (int k = 0; k < x.Length; k++) { C(x[k].x, y[k].x); C(x[k].y, y[k].y); C(x[k].z, y[k].z); }
            }
        for (int i = 0; i < a.ni.Count; i++)
        {
            C(a.np[i].x, b.np[i].x); C(a.np[i].y, b.np[i].y); C(a.np[i].z, b.np[i].z);
            C(a.nr[i].x, b.nr[i].x); C(a.nr[i].y, b.nr[i].y); C(a.nr[i].z, b.nr[i].z); C(a.nr[i].w, b.nr[i].w);
        }
        return string.Format(ic, "max difference {0:G9} ({1} of {2} values differ; {3} log lines, {4} kept clusters, {5} meshes, {6} chain roots)", max, bad, n, a.log.Count, a.keep.Count, a.mi.Count, a.ni.Count);
    }
}
