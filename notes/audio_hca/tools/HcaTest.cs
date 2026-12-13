// Test harness for the game's audio decode (Download/AudioPaths.cs + Hca.cs + HcaTables.cs + Json.cs), outside Unity
// (Unity's bundled .NET 6; build.sh compiles it). Modes:
//   sifas <file.awb> <file.wav>                  decode subsong 1 with the SIFAS key, compare the PCM with the WAV's data chunk
//   arc <music.awb> <stream 1-based> <file.wav>  decode an arcade music.awb subsong (key 0), compare likewise
//   extract <music.awb> <stream 1-based> <out.hca>   write one subsong's HCA stream
//   verify <list.tsv>   one line per file: <kept file (.awb / .hca / chorus.json)> TAB <wav>. Decodes each kept file with
//                       AudioPaths.Decode (the game's own load path) and compares the samples with the WAV; prints one line
//                       per file and a summary; exit 1 if any differs.
using System;
using System.Diagnostics;
using System.IO;
using SifasDownload;

static class HcaTest
{
    static int Main(string[] a)
    {
        if (a[0] == "verify") return Verify(a[1]);
        if (a[0] == "extract")
        {
            var b = File.ReadAllBytes(a[1]); int o, s; ushort k;
            Awb.Locate(b, int.Parse(a[2]), out o, out s, out k);
            var outp = new byte[s]; Buffer.BlockCopy(b, o, outp, 0, s);
            new HcaDecoder(outp, 0, 0, 0);   // header check: a bare, uncrypted HCA stream
            File.WriteAllBytes(a[3], outp);
            Console.WriteLine($"{Path.GetFileName(a[3])}: stream {a[2]}, {s} bytes");
            return 0;
        }
        bool sifas = a[0] == "sifas";
        var awb = File.ReadAllBytes(a[1]);
        int idx = sifas ? 1 : int.Parse(a[2]);
        var wavPath = sifas ? a[2] : a[3];
        int off, size; ushort subkey;
        Awb.Locate(awb, idx, out off, out size, out subkey);
        var sw = Stopwatch.StartNew();
        var dec = new HcaDecoder(awb, off, sifas ? HcaDecoder.SifasKey : 0UL, subkey);
        var pcm = dec.DecodeAll(awb, off);
        sw.Stop();
        double secs = pcm.Length / (double)dec.Channels / dec.SampleRate;
        string r = Compare(pcm, wavPath);
        Console.WriteLine($"{Path.GetFileName(wavPath)}: hca {size / 1e6:F2} MB, {dec.Channels} ch {dec.SampleRate} Hz, {secs:F1} s audio, decoded in {sw.ElapsedMilliseconds} ms, {r}");
        return r == "PCM IDENTICAL" ? 0 : 1;
    }

    static int Verify(string list)
    {
        int ok = 0, bad = 0; long keptBytes = 0, wavBytes = 0; var total = Stopwatch.StartNew();
        foreach (var line in File.ReadAllLines(list))
        {
            if (line.Trim().Length == 0) continue;
            var p = line.Split('\t');
            string r;
            try
            {
                var sw = Stopwatch.StartNew();
                int ch, rate; var pcm = AudioPaths.Decode(p[0], out ch, out rate);
                r = Compare(pcm, p[1]) + $" ({sw.ElapsedMilliseconds} ms, {ch} ch {rate} Hz)";
            }
            catch (Exception e) { r = "ERROR " + e.Message; }
            bool good = r.StartsWith("PCM IDENTICAL");
            if (good) { ok++; keptBytes += new FileInfo(p[0]).Length; wavBytes += new FileInfo(p[1]).Length; } else bad++;
            Console.WriteLine((good ? "ok   " : "FAIL ") + p[0] + " : " + r);
        }
        Console.WriteLine($"verify: {ok} identical, {bad} failed; kept files {keptBytes / 1e6:F0} MB for {wavBytes / 1e6:F0} MB of WAV; {total.ElapsedMilliseconds / 1000.0:F1} s");
        return bad == 0 ? 0 : 1;
    }

    static string Compare(short[] pcm, string wavPath)
    {
        var wav = File.ReadAllBytes(wavPath);
        int d = FindData(wav, out int dlen);
        if (dlen != pcm.Length * 2) return $"LENGTH DIFFERS (wav {dlen} bytes, decoded {pcm.Length * 2})";
        var mine = new byte[dlen]; Buffer.BlockCopy(pcm, 0, mine, 0, dlen);
        for (int i = 0; i < dlen; i++) if (mine[i] != wav[d + i]) return "PCM DIFFERS at byte " + i;
        return "PCM IDENTICAL";
    }

    static int FindData(byte[] w, out int len)
    {
        int p = 12;
        while (p + 8 <= w.Length)
        {
            int n = BitConverter.ToInt32(w, p + 4);
            if (w[p] == 'd' && w[p + 1] == 'a' && w[p + 2] == 't' && w[p + 3] == 'a') { len = Math.Min(n, w.Length - p - 8); return p + 8; }
            p += 8 + n + (n & 1);
        }
        throw new InvalidDataException("no data chunk");
    }
}
