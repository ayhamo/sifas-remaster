// Packed player data (notes/size/SIZE_REPORT.md): an outfit .arch / vcol.bin, a dance .arcd or a finger scale .arcs may be stored packed
// ("SZPK", written by tools/arcade/szpack.py) under its usual name; every reader goes through ReadAllBytes / OpenRead, which
// hand back the plain bytes of either kind. Lossless: the bytes are exactly the plain file's (szpack.py verify).
//   "SZPK" i32 version 1, i64 raw length, i32 filter (0 none, 1 column delta)
//   filter 1: i32 head length, i32 order, i32 rows, i32 sections, per section i32 element size (2 or 4), i32 columns
//   then a raw deflate stream of the filtered bytes
// Filter 1: the head as it is, then per section (rows x columns integers, row-major, to the end of the file) the order-th
// difference along the rows (wrapping), as byte planes; undone here by order running sums. Thread-safe (no Unity calls).
// -packtime: one [PACK] log line per packed file read (ms), for the load-time check.
// Prefetch: a song's dance files are unpacked in parallel on worker threads before the members are loaded one by one
// (the unpacking was +0.13 s per MV on the main thread); the next OpenRead / ReadAllBytes of that path takes the result.
using System.IO;

public static class PackedFile
{
    static readonly bool LogTime = System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-packtime") >= 0;

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, System.Threading.Tasks.Task<byte[]>> pre =
        new System.Collections.Concurrent.ConcurrentDictionary<string, System.Threading.Tasks.Task<byte[]>>();

    // starts reading these files (the ones that exist) on worker threads; a read error comes back from the later read
    public static void Prefetch(System.Collections.Generic.IEnumerable<string> paths)
    {
        pre.Clear();   // one song at a time: whatever a failed load left is dropped
        foreach (var p in paths)
        {
            if (!File.Exists(p)) continue;
            var key = Path.GetFullPath(p);
            if (!pre.ContainsKey(key)) pre.TryAdd(key, System.Threading.Tasks.Task.Run(() => Read(key)));
        }
    }

    public static void ClearPrefetch() { pre.Clear(); }

    public static Stream OpenRead(string path)
    {
        var b = ReadAllBytes(path);
        return new MemoryStream(b, 0, b.Length, false, true);
    }

    public static byte[] ReadAllBytes(string path)
    {
        System.Threading.Tasks.Task<byte[]> t;
        if (!pre.IsEmpty && pre.TryRemove(Path.GetFullPath(path), out t)) return t.GetAwaiter().GetResult();   // its own exception, not an AggregateException
        return Read(path);
    }

    static byte[] Read(string path)
    {
        var p = File.ReadAllBytes(path);
        if (p.Length < 20 || p[0] != (byte)'S' || p[1] != (byte)'Z' || p[2] != (byte)'P' || p[3] != (byte)'K') return p;
        var sw = LogTime ? System.Diagnostics.Stopwatch.StartNew() : null;
        var r = Unpack(p, path);
        if (sw != null) UnityEngine.Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[PACK] {0}: {1} -> {2} bytes in {3:F1} ms", path, p.Length, r.Length, sw.Elapsed.TotalMilliseconds));
        return r;
    }

    static int I32(byte[] b, int o) { return System.BitConverter.ToInt32(b, o); }

    static byte[] Unpack(byte[] p, string path)
    {
        int ver = I32(p, 4); long raw = System.BitConverter.ToInt64(p, 8); int filt = I32(p, 16), o = 20;
        if (ver != 1 || raw < 0 || raw > int.MaxValue || (filt != 0 && filt != 1)) throw new IOException("bad packed file " + path);
        int head = 0, order = 0, rows = 0, ns = 0; int[] ek = null, ec = null;
        if (filt == 1)
        {
            if (p.Length < o + 16) throw new IOException("truncated packed file " + path);
            head = I32(p, o); order = I32(p, o + 4); rows = I32(p, o + 8); ns = I32(p, o + 12); o += 16;
            if (ns < 0 || ns > 64 || p.Length < o + ns * 8 || head < 0 || rows < 0 || order < 1 || order > 4) throw new IOException("bad packed file " + path);
            ek = new int[ns]; ec = new int[ns];
            long sum = head;
            for (int s = 0; s < ns; s++, o += 8)
            {
                ek[s] = I32(p, o); ec[s] = I32(p, o + 4);
                if ((ek[s] != 2 && ek[s] != 4) || ec[s] < 0) throw new IOException("bad packed file " + path);
                sum += (long)rows * ec[s] * ek[s];
            }
            if (sum != raw) throw new IOException("bad packed file " + path + ": sections do not fill it");
        }
        var body = new byte[raw];
        using (var z = new System.IO.Compression.DeflateStream(new MemoryStream(p, o, p.Length - o), System.IO.Compression.CompressionMode.Decompress))
        {
            int got = 0, k;
            while (got < body.Length && (k = z.Read(body, got, body.Length - got)) > 0) got += k;
            if (got != body.Length || z.ReadByte() >= 0) throw new IOException("packed file " + path + ": " + got + " bytes, header says " + raw);
        }
        if (filt == 0) return body;
        var res = new byte[raw];
        System.Buffer.BlockCopy(body, 0, res, 0, head);
        int at = head;
        for (int s = 0; s < ns; s++)
        {
            int c = ec[s], n = rows * c;
            if (ek[s] == 2)
            {
                var v = new short[n];
                for (int i = 0; i < n; i++) v[i] = (short)(body[at + i] | (body[at + n + i] << 8));
                for (int q = 0; q < order; q++) for (int i = c; i < n; i++) v[i] = unchecked((short)(v[i] + v[i - c]));
                System.Buffer.BlockCopy(v, 0, res, at, n * 2);
            }
            else
            {
                var v = new int[n];
                for (int i = 0; i < n; i++) v[i] = body[at + i] | (body[at + n + i] << 8) | (body[at + 2 * n + i] << 16) | (body[at + 3 * n + i] << 24);
                for (int q = 0; q < order; q++) for (int i = c; i < n; i++) v[i] = unchecked(v[i] + v[i - c]);
                System.Buffer.BlockCopy(v, 0, res, at, n * 4);
            }
            at += n * ek[s];
        }
        return res;
    }
}
