// Console test harness for downloader/src (runs under the Unity editor's Mono in the sifas-unity container).
//   plan-check <index.json> <library> <live:stage|asset3d|movie> ...   C# plan vs library/win/mvs/<key>/manifest.json
//   decrypt-check <index.json> <packdir> <library> <n>                first n assets of the library manifests vs raw/lib
//   convert <in.unity3d> <out.unity3d>                                phone bundle -> PC bundle
//   roundtrip <in.unity3d> <out.unity3d>                              read + write without conversion (container test)
//   wav <awb> <out.wav>                                               AWB song -> wav
//   fetch <index.json> <library> <packdir|-> <live> <stage|asset3d>   full pipeline into <library>/win
//   suits <index.json> <library>                                      rewrite <library>/win/suits.json
//   gc <index.json> <library>
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using SifasDownload;

static class Program
{
    static int Main(string[] a)
    {
        try
        {
            switch (a[0])
            {
                case "plan-check": return PlanCheck(a);
                case "decrypt-check": return DecryptCheck(a);
                case "convert":
                    {
                        var sw = Stopwatch.StartNew();
                        var st = new ConvertStats();
                        var o = BundleConverter.Convert(File.ReadAllBytes(a[1]), st);
                        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(a[2])));
                        File.WriteAllBytes(a[2], o);
                        Console.WriteLine("converted " + a[1] + " -> " + o.Length + " bytes in " + sw.ElapsedMilliseconds + " ms: " + st);
                        return 0;
                    }
                case "roundtrip":
                    {
                        var bu = UnityFsBundle.Read(File.ReadAllBytes(a[1]));
                        Console.WriteLine("nodes: " + string.Join(", ", bu.Nodes.Select(n => n.ToString()).ToArray()) + "; block compression " + string.Join(",", bu.SourceBlockCompression.Distinct().Select(x => x.ToString()).ToArray()));
                        foreach (var n in bu.Nodes)
                            if ((n.Flags & 4) != 0)
                            {
                                var sf = SerializedFile.Read(n.Data);
                                Console.WriteLine("  sf v" + sf.Version + " " + sf.UnityVersion + " platform " + sf.TargetPlatform + " types " + sf.Types.Count + " objects " + sf.Objects.Count);
                                foreach (var o in sf.Objects)
                                    if (o.ClassId == 28 || o.ClassId == 48)
                                    {
                                        var d = sf.ObjectData(o);
                                        var v = TypeTree.Read(o.Type.Root, d);
                                        var w = TypeTree.Write(o.Type.Root, v);
                                        if (!w.SequenceEqual(d)) throw new Exception("type tree round trip differs for object " + o.PathId);
                                    }
                            }
                        File.WriteAllBytes(a[2], bu.Write());
                        return 0;
                    }
                case "wav":
                    {
                        var sw = Stopwatch.StartNew();
                        var w = HcaDecoder.AwbToWav(File.ReadAllBytes(a[1]));
                        File.WriteAllBytes(a[2], w);
                        Console.WriteLine("wav " + w.Length + " bytes in " + sw.ElapsedMilliseconds + " ms");
                        return 0;
                    }
                case "fetch": return Fetch(a);
                case "cancel-test":
                    {
                        // cancel after the 3rd converted file, check no ".part" is left, then resume to the end
                        var lm = LibraryManager.Open(a[1], a[2]); lm.PackCacheDir = a[3];
                        var plan = lm.Plan(int.Parse(a[4]), int.Parse(a[5]));
                        var cts = new CancellationTokenSource(); int converts = 0;
                        try { lm.Run(plan, (d, t, w) => { if (w.StartsWith("convert") && ++converts == 3) cts.Cancel(); }, cts.Token); Console.WriteLine("NOT cancelled"); return 1; }
                        catch (OperationCanceledException) { }
                        var parts = Directory.GetFiles(a[2], "*.part", SearchOption.AllDirectories).Length;
                        var plan2 = lm.Plan(int.Parse(a[4]), int.Parse(a[5]));
                        Console.WriteLine("cancelled: " + plan2.Files.Count(f => f.Local) + "/" + plan2.Files.Count + " files done, .part left: " + parts
                            + ", manifest written: " + File.Exists(Path.Combine(a[2], "win/mvs/" + plan.Key + "/manifest.json")));
                        lm.Run(plan2, null, CancellationToken.None);
                        var plan3 = lm.Plan(int.Parse(a[4]), int.Parse(a[5]));
                        Console.WriteLine("resumed: nothing to do = " + plan3.NothingToDo);
                        return parts == 0 && plan3.NothingToDo ? 0 : 1;
                    }
                case "suitviews-check":
                    {
                        var lm = LibraryManager.Open(a[1], a[2]);
                        var plan = lm.PlanSuitViews();
                        var text = File.ReadAllText(Path.Combine(a[2], "win/extras/suit_views/manifest.json"), Encoding.UTF8);
                        var diffs = new List<string>();
                        Diff("", Json.Parse(text), Json.Parse(Json.Write(plan.Manifest)), diffs);
                        Console.WriteLine("suit views: " + plan.Files.Count + " bundles, " + diffs.Count + " diffs, text " + (text == Json.Write(plan.Manifest) ? "byte-identical" : "differs"));
                        foreach (var d in diffs.Take(10)) Console.WriteLine("   " + d);
                        return diffs.Count;
                    }
                case "error-test":
                    {
                        // unreachable CDN: the run must end in DownloadException (UI: "Download error has occurred. Will you retry?")
                        var lm = LibraryManager.Open(a[1], a[2]);
                        lm.Fetcher = new Fetcher("http://127.0.0.1:9/") { Retries = 1 };
                        var plan = lm.Plan(int.Parse(a[3]), int.Parse(a[4]));
                        try { lm.Run(plan, null, CancellationToken.None); Console.WriteLine("no error?"); return 1; }
                        catch (DownloadException e) { Console.WriteLine("DownloadException: " + e.Message); return 0; }
                    }
                case "delete":
                    {
                        var lm = LibraryManager.Open(a[1], a[2]);
                        int n; long b;
                        var keys = lm.Delete(a[3], out n, out b);
                        Console.WriteLine("deleted " + string.Join(",", keys.ToArray()) + "; gc removed " + n + " files, " + b + " bytes");
                        return 0;
                    }
                case "suits":
                    {
                        var lm = LibraryManager.Open(a[1], a[2]);
                        Console.WriteLine("suits.json: " + lm.UpdateSuitsJson(a.Length > 3 ? a[3] : null) + " suits");
                        return 0;
                    }
                case "gc":
                    {
                        var lm = LibraryManager.Open(a[1], a[2]);
                        int n; long b; lm.Gc(out n, out b);
                        Console.WriteLine("gc removed " + n + " files, " + b + " bytes");
                        return 0;
                    }
            }
            Console.Error.WriteLine("unknown command");
            return 2;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }

    // ---- plan vs manifest ----
    static int PlanCheck(string[] a)
    {
        var ix = DownloadIndex.Load(a[1]);
        var lib = a[2];
        var planner = new Planner(ix);
        int bad = 0;
        for (int i = 3; i < a.Length; i++)
        {
            var parts = a[i].Split(':');
            int live = int.Parse(parts[0]);
            MvPlan plan;
            if (parts[1] == "movie") plan = planner.PlanMovie(live, Path.Combine(lib, "win"));
            else
            {
                int x = int.Parse(parts[1]);
                var st = planner.Stages(live);
                int a3d = x <= st.Count ? st[x - 1].Asset3d : x;
                var mf0 = Path.Combine(lib, "win/mvs/" + live + "_" + a3d + "/manifest.json");
                var old = new List<int>();
                if (File.Exists(mf0))
                    foreach (Dictionary<string, object> s in Json.A(Json.O(Json.Parse(File.ReadAllText(mf0)))["suits"])) old.Add(Json.I(s["suit_id"]));
                plan = planner.PlanMv(live, a3d, null, old, Path.Combine(lib, "win"));
            }
            var mf = Path.Combine(lib, "win/mvs/" + plan.Key + "/manifest.json");
            var expected = Json.Parse(File.ReadAllText(mf, Encoding.UTF8));
            var got = Json.Parse(Json.Write(plan.Manifest));
            var diffs = new List<string>();
            Diff("", expected, got, diffs);
            Console.WriteLine(plan.Key + ": " + plan.Files.Count + " files, assets " + plan.AssetBytes + " B, download " + plan.DownloadBytes + " B (" + MvPlan.SizeText(plan.DownloadBytes) + "), "
                + (diffs.Count == 0 ? "manifest IDENTICAL" : diffs.Count + " DIFFS"));
            foreach (var d in diffs.Take(20)) Console.WriteLine("   " + d);
            if (diffs.Count > 0) bad++;
            // byte-level: same text as Python's json.dump(indent=1)?
            var text = File.ReadAllText(mf, Encoding.UTF8);
            Console.WriteLine("   text " + (text == Json.Write(plan.Manifest) ? "byte-identical" : "differs (format only)"));
        }
        return bad;
    }

    static void Diff(string path, object e, object g, List<string> diffs)
    {
        if (e is Dictionary<string, object> && g is Dictionary<string, object>)
        {
            var de = (Dictionary<string, object>)e; var dg = (Dictionary<string, object>)g;
            foreach (var k in de.Keys.Union(dg.Keys))
            {
                if (!de.ContainsKey(k)) { diffs.Add(path + "/" + k + ": extra"); continue; }
                if (!dg.ContainsKey(k)) { diffs.Add(path + "/" + k + ": missing"); continue; }
                Diff(path + "/" + k, de[k], dg[k], diffs);
            }
            return;
        }
        if (e is List<object> && g is List<object>)
        {
            var le = (List<object>)e; var lg = (List<object>)g;
            if (le.Count != lg.Count) diffs.Add(path + ": count " + le.Count + " vs " + lg.Count);
            for (int i = 0; i < Math.Min(le.Count, lg.Count); i++) Diff(path + "[" + i + "]", le[i], lg[i], diffs);
            return;
        }
        if (!Equals(e, g)) diffs.Add(path + ": " + (e ?? "null") + " vs " + (g ?? "null"));
    }

    // ---- decrypt vs raw library ----
    static int DecryptCheck(string[] a)
    {
        var ix = DownloadIndex.Load(a[1]);
        string packDir = a[2], lib = a[3];
        int n = int.Parse(a[4]), ok = 0, bad = 0, skipped = 0;
        var rawLib = Path.Combine(lib, "raw");
        var files = Directory.GetFiles(Path.Combine(rawLib, "lib"), "*.unity3d", SearchOption.AllDirectories);
        var rnd = new Random(7);
        foreach (var f in files.OrderBy(x => rnd.Next()))
        {
            if (ok + bad >= n) break;
            var hex = Path.GetFileNameWithoutExtension(f);
            var path = Encoding.UTF8.GetString(Enumerable.Range(0, hex.Length / 2).Select(i => Convert.ToByte(hex.Substring(i * 2, 2), 16)).ToArray());
            AssetNode node;
            if (!ix.AssetByPath.TryGetValue(path, out node)) { skipped++; continue; }
            var pf = Path.Combine(packDir, node.Pack.Name);
            if (!File.Exists(pf)) { skipped++; continue; }
            var dec = AssetCrypto.DecryptCopy(File.ReadAllBytes(pf), node.Head, node.Size, node.Key1, node.Key2, ix.Key3);
            if (dec.SequenceEqual(File.ReadAllBytes(f))) ok++; else { bad++; Console.WriteLine("DIFF " + f); }
        }
        Console.WriteLine("decrypt: " + ok + " identical, " + bad + " different, " + skipped + " skipped (pack not cached)");
        return bad;
    }

    // ---- full pipeline ----
    static int Fetch(string[] a)
    {
        var lm = LibraryManager.Open(a[1], a[2]);
        if (a[3] != "-") lm.PackCacheDir = a[3];
        lm.Log = Console.WriteLine;
        int live = int.Parse(a[4]);
        MvPlan plan = a[5] == "movie" ? lm.PlanMovie(live) : lm.Plan(live, lm.Asset3dFor(live, int.Parse(a[5])));
        Console.WriteLine("plan " + plan.Key + ": " + plan.Files.Count + " files (" + plan.Files.Count(f => !f.Local) + " missing), download "
            + plan.PacksToDownload.Count + " packs, " + MvPlan.SizeText(plan.DownloadBytes));
        var sw = Stopwatch.StartNew();
        long lastPct = -1;
        lm.Run(plan, (done, total, what) =>
        {
            long pct = total > 0 ? done * 100 / total : 100;
            if (pct / 10 != lastPct / 10) { Console.WriteLine("  progress " + pct + "% (" + done + "/" + total + ") " + what); lastPct = pct; }
        }, CancellationToken.None);
        Console.WriteLine("done in " + sw.Elapsed.TotalSeconds.ToString("0.0") + " s");
        return 0;
    }
}
