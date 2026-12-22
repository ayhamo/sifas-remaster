// What the player UI calls: plan (sizes for the "Download Confirmation" popup), run (download + decrypt + convert +
// audio + manifest, with progress and cancellation), delete / gc (mvlib delete / gc rules) and the suits.json index
// (scripts/suitindex.py). Layout and manifests are the ones scripts/mvlib.py writes (see its docstring).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace SifasDownload
{
    /// <summary>Hook for video-only MVs: USM pack bytes -> MP4 file (mvlib uses wannacri + ffmpeg; not built in, see README).</summary>
    public interface IMovieConverter { void UsmToMp4(byte[] usm, string mp4Path); }

    public class LibraryManager
    {
        public readonly DownloadIndex Index;
        public readonly Planner Planner;
        public readonly string LibraryDir;           // <library>, holding win/ (and raw/ when KeepRaw)
        public string WinDir { get { return Path.Combine(LibraryDir, "win"); } }
        public string RawDir { get { return Path.Combine(LibraryDir, "raw"); } }
        public string PackCacheDir;                 // packs read from here when present (mvlib: data/packs); null = none
        public bool KeepPacks;                      // also store downloaded packs in PackCacheDir
        public bool KeepRaw;                        // also write decrypted phone bundles to raw/ like mvlib (not needed by the player)
        public Fetcher Fetcher;
        public IMovieConverter MovieConverter;
        public Action<string> Log = s => { };
        // <exe>/ArcadeMV: the arcade-only songs' stand-in manifests (tools/arcade/batch/nomv_manifest.py). They load the bundles
        // of their donor MV, so Gc keeps every file they reference (else deleting a donor MV broke its arcade songs); null = none
        public string ArcadeMvDir;

        public LibraryManager(DownloadIndex index, string libraryDir)
        {
            Index = index; Planner = new Planner(index); LibraryDir = libraryDir; Fetcher = new Fetcher(index.Cdn);
        }

        public static LibraryManager Open(string indexJsonPath, string libraryDir) { return new LibraryManager(DownloadIndex.Load(indexJsonPath), libraryDir); }

        // ---------------- planning ----------------

        public static string MvKey(int liveId, int asset3d) { return liveId + "_" + asset3d; }

        /// <summary>3D MV: mvlib fetch(live, asset3d, extraSuits); suits already in an existing manifest are kept like mvlib.</summary>
        public MvPlan Plan(int liveId, int asset3d, IEnumerable<int> extraSuits = null)
        {
            var plan = Planner.PlanMv(liveId, asset3d, extraSuits, ExistingSuits(MvKey(liveId, asset3d)), WinDir);
            Planner.Finish(plan, WinDir, PackCacheDir);
            return plan;
        }

        /// <summary>mvlib fetch's stage argument: position (1..n) or a live_3d_asset id.</summary>
        public int Asset3dFor(int liveId, int stageOrAsset)
        {
            var st = Planner.Stages(liveId);
            return stageOrAsset <= st.Count ? st[stageOrAsset - 1].Asset3d : stageOrAsset;
        }

        public MvPlan PlanMovie(int liveId)
        {
            var plan = Planner.PlanMovie(liveId, WinDir);
            Planner.Finish(plan, WinDir, PackCacheDir);
            return plan;
        }

        /// <summary>CUSTOM: a 2D-only song's full audio for the audio-only player (Planner.PlanSong).</summary>
        public MvPlan PlanSong(int liveId, string jacket)
        {
            var plan = Planner.PlanSong(liveId, jacket, WinDir);
            Planner.Finish(plan, WinDir, PackCacheDir);
            return plan;
        }

        /// <summary>Song-select chorus preview or any song sheet -> win/lib/audio/<sheet>.wav (mvlib fetch-previews); no manifest.</summary>
        public MvPlan PlanAudio(string sheet)
        {
            var plan = new MvPlan { Key = null };
            Planner.AddAudio(plan, sheet);
            Planner.Finish(plan, WinDir, PackCacheDir);
            return plan;
        }

        /// <summary>m_suit_view outfit models (mvlib fetch-suit-views) -> win/extras/suit_views/manifest.json.
        /// suitIds = null: every row (exactly mvlib's manifest); else only those suits' view models, plus the assets the
        /// existing extras manifest already lists (so earlier downloads stay referenced for gc).</summary>
        public MvPlan PlanSuitViews(IEnumerable<int> suitIds = null)
        {
            var plan = new MvPlan { Key = "extras/suit_views", ManifestRel = "extras/suit_views/manifest.json" };
            var want = suitIds == null ? null : new HashSet<int>(suitIds);
            var roots = Index.SuitViews.Where(v => v.Model != null && (want == null || want.Contains(v.SuitId))).Select(v => v.Model).ToList();
            var existing = Path.Combine(WinDir, Path.Combine("extras", Path.Combine("suit_views", "manifest.json")));
            if (want != null && File.Exists(existing))
                foreach (Dictionary<string, object> e in Json.A(Json.O(Json.Parse(File.ReadAllText(existing, Encoding.UTF8)))["assets"]))
                {
                    AssetNode n;
                    if (Index.AssetByPath.TryGetValue((string)e["asset_path"], out n)) roots.Add(n);
                }
            var seen = Index.Closure(roots);
            var nodes = seen.Where(n => n.Table != null).ToList();
            nodes.Sort((x, y) => DownloadIndex.CompareCodepoints(x.Path, y.Path));
            var entries = new List<object>();
            foreach (var n in nodes)
            {
                var rel = Planner.BundleRel(n);
                plan.Files.Add(new PlannedFile { Kind = FileKind.Bundle, Rel = rel, Asset = n, Pack = n.Pack });
                var e = new JsonObject(); e["asset_path"] = n.Path; e["table"] = n.Table; e["file"] = "../../" + rel; entries.Add(e);
            }
            var man = new JsonObject();
            man["suit_views"] = Index.SuitViews.Where(v => v.Model != null).Select(v => { var o = new JsonObject(); o["suit_id"] = (long)v.SuitId; o["view_status"] = (long)v.ViewStatus; o["asset_path_hex"] = v.Model.Hex; return (object)o; }).ToList();
            man["assets"] = entries;
            plan.Manifest = man;
            Planner.Finish(plan, WinDir, PackCacheDir);
            return plan;
        }

        /// <summary>Outfits downloaded outside any MV (the player's "Download all outfits"): win/extras/suits/manifest.json
        /// {"suits": [ids], "assets": [{asset_path, table, file}]}, so Gc keeps their files. Not an mvlib format.</summary>
        public const string SuitsManifestRel = "extras/suits/manifest.json";
        public string SuitViewsManifestPath { get { return Path.Combine(WinDir, Path.Combine("extras", Path.Combine("suit_views", "manifest.json"))); } }
        string SuitsManifestPath { get { return Path.Combine(WinDir, Path.Combine("extras", Path.Combine("suits", "manifest.json"))); } }

        /// <summary>The suit ids win/extras/suits/manifest.json lists (empty when there is none).</summary>
        public List<int> ExtraSuits()
        {
            var r = new List<int>();
            if (!File.Exists(SuitsManifestPath)) return r;
            object s;
            if (Json.O(Json.Parse(File.ReadAllText(SuitsManifestPath, Encoding.UTF8))).TryGetValue("suits", out s) && s is List<object>)
                foreach (var o in (List<object>)s) r.Add(Json.I(o));
            return r;
        }

        /// <summary>m_suit outfit models with their dependency closure -> win/extras/suits/manifest.json. suitIds = null: every
        /// suit of the index that is not local yet (IsSuitLocal). Suits the existing extras manifest lists stay listed.</summary>
        public MvPlan PlanSuits(IEnumerable<int> suitIds = null)
        {
            var want = new SortedSet<int>(suitIds ?? Index.Suits.Keys.Where(id => !IsSuitLocal(id, 1)));
            foreach (var s in ExtraSuits()) want.Add(s);
            var plan = BuildSuitsPlan(want);
            Planner.Finish(plan, WinDir, PackCacheDir);
            return plan;
        }

        MvPlan BuildSuitsPlan(IEnumerable<int> ids)
        {
            var plan = new MvPlan { Key = "extras/suits", ManifestRel = SuitsManifestRel };
            var list = ids.Where(id => Index.Suits.ContainsKey(id) && Index.Suits[id].Model != null).Distinct().OrderBy(x => x).ToList();
            var seen = Index.Closure(list.Select(id => Index.Suits[id].Model));
            plan.Missing = seen.Where(n => n.Table == null).Select(n => n.Path).ToList();
            var nodes = seen.Where(n => n.Table != null).ToList();
            nodes.Sort((x, y) => DownloadIndex.CompareCodepoints(x.Path, y.Path));
            var entries = new List<object>();
            foreach (var n in nodes)
            {
                var rel = Planner.BundleRel(n);
                plan.Files.Add(new PlannedFile { Kind = FileKind.Bundle, Rel = rel, Asset = n, Pack = n.Pack });
                var e = new JsonObject(); e["asset_path"] = n.Path; e["table"] = n.Table; e["file"] = "../../" + rel; entries.Add(e);
            }
            var man = new JsonObject();
            man["suits"] = list.Select(id => (object)(long)id).ToList();
            man["assets"] = entries;
            plan.Manifest = man;
            return plan;
        }

        /// <summary>Removes suits from win/extras/suits/manifest.json (null = all; the manifest and its folder go when none is
        /// left), then Gc: files an MV or the other extras still use stay. Run UpdateSuitsJson afterwards.</summary>
        public void DeleteSuits(IEnumerable<int> suitIds, out int filesRemoved, out long bytesFreed)
        {
            var drop = suitIds == null ? null : new HashSet<int>(suitIds);
            var keep = ExtraSuits().Where(id => drop != null && !drop.Contains(id)).ToList();
            var path = SuitsManifestPath;
            if (keep.Count == 0)
            {
                if (File.Exists(path)) File.Delete(path);
                var dir = Path.GetDirectoryName(path);
                if (Directory.Exists(dir) && Directory.GetFileSystemEntries(dir).Length == 0) Directory.Delete(dir);
            }
            else if (File.Exists(path)) WriteAtomic(path, Encoding.UTF8.GetBytes(Json.Write(BuildSuitsPlan(keep).Manifest)));
            // "Delete all" also drops the outfit view models "Download all" fetched (extras/suit_views); files an MV uses stay (Gc)
            if (suitIds == null)
            {
                var vpath = SuitViewsManifestPath;
                if (File.Exists(vpath)) File.Delete(vpath);
                var vdir = Path.GetDirectoryName(vpath);
                if (Directory.Exists(vdir) && Directory.GetFileSystemEntries(vdir).Length == 0) Directory.Delete(vdir);
            }
            Gc(out filesRemoved, out bytesFreed);
        }

        /// <summary>True when the suit's model (viewStatus 2 = its m_suit_view model) and its whole dependency closure are
        /// converted locally (replaces members.json's static model_local / view2_model_local flags after downloads).</summary>
        public bool IsSuitLocal(int suitId, int viewStatus = 1)
        {
            AssetNode model = null;
            if (viewStatus == 2) { var v = Index.SuitViews.FirstOrDefault(x => x.SuitId == suitId && x.ViewStatus == 2); model = v != null ? v.Model : null; }
            else { SuitInfo s; if (Index.Suits.TryGetValue(suitId, out s)) model = s.Model; }
            if (model == null) return false;
            return Index.Closure(new[] { model }).Where(n => n.Table != null).All(n => File.Exists(Path.Combine(WinDir, Planner.BundleRel(n))));
        }

        List<int> ExistingSuits(string key)
        {
            var p = Path.Combine(WinDir, Path.Combine("mvs", Path.Combine(key, "manifest.json")));
            var r = new List<int>();
            if (!File.Exists(p)) return r;
            var man = Json.O(Json.Parse(File.ReadAllText(p, Encoding.UTF8)));
            object suits;
            if (man.TryGetValue("suits", out suits) && suits is List<object>)
                foreach (Dictionary<string, object> s in (List<object>)suits) r.Add(Json.I(s["suit_id"]));
            return r;
        }

        // ---------------- running ----------------

        /// <summary>Downloads, converts and writes every missing file of the plan, then the manifest. Runs synchronously:
        /// call it from a worker thread (System.Threading.Thread) and marshal progress to the UI. Throws
        /// OperationCanceledException on cancel and DownloadException for network errors (retry = call Run again; finished
        /// files are kept; a failed write deletes its ".part", WriteAtomic).</summary>
        public void Run(MvPlan plan, ProgressCallback progress, CancellationToken cancel)
        {
            Planner.Finish(plan, WinDir, PackCacheDir);   // re-check what is local now
            // a library that cannot be written (user 12-09 audit, ship.md #5: a read-only install under Program Files): said
            // before any pack is fetched, with what to do, instead of the first file write's bare access error after the
            // download. (Downloads stay in this library: every reader of win/ looks only here, so no second folder is used.)
            if ((plan.Files.Any(pf => !pf.Local) || plan.ManifestPathCache != null) && !CanWrite(WinDir))
                throw new UnauthorizedAccessException("the library folder " + WinDir + " cannot be written (read-only install, e.g. under Program Files): move the game folder to a user folder, or start it with -library <a writable library folder>");
            long total = plan.DownloadBytes, done = 0;
            Action<string> report = what => { if (progress != null) progress(done, total, what); };
            var byPack = new List<KeyValuePair<PackInfo, List<PlannedFile>>>();
            foreach (var f in plan.Files)
            {
                if (f.Local) continue;
                if (f.Pack == null) throw new InvalidDataException("no pack for " + f.Rel);
                int i = byPack.FindIndex(x => x.Key == f.Pack);
                if (i < 0) byPack.Add(new KeyValuePair<PackInfo, List<PlannedFile>>(f.Pack, new List<PlannedFile> { f }));
                else byPack[i].Value.Add(f);
            }
            report("start");
            foreach (var kv in byPack)
            {
                cancel.ThrowIfCancellationRequested();
                report("download " + kv.Key.Name);
                var pack = Fetcher.GetPack(kv.Key, PackCacheDir, KeepPacks, n => { done += n; report("download " + kv.Key.Name); }, cancel);
                foreach (var f in kv.Value)
                {
                    cancel.ThrowIfCancellationRequested();
                    report("convert " + f.Rel);
                    Produce(plan, f, pack);
                    f.Local = true;
                }
            }
            if (plan.Manifest != null && plan.ManifestPathCache != null)
            {
                WriteAtomic(plan.ManifestPathCache, Encoding.UTF8.GetBytes(Json.Write(plan.Manifest)));
                if (KeepRaw)
                {
                    var rawMan = plan.ManifestPathCache.Replace(WinDir, RawDir);
                    WriteAtomic(rawMan, Encoding.UTF8.GetBytes(Json.Write(plan.Manifest)));
                }
            }
            report("done");
        }

        /// <summary>CUSTOM: library tables ("member_model", "live_timeline", ...) whose converted bundles are written LZMA instead
        /// of LZ4 (smaller on disk, slower to load). null = none. Default: member_model only, as the library was repacked
        /// (member bundles about half the size, about +1.5-2 s per MV load; the timelines barely shrink and cost the most load time).</summary>
        public static HashSet<string> LzmaTables = new HashSet<string> { "member_model" };

        void Produce(MvPlan plan, PlannedFile f, byte[] pack)
        {
            var dst = Path.Combine(WinDir, f.Rel);
            switch (f.Kind)
            {
                case FileKind.Bundle:
                    {
                        var a = f.Asset;
                        var dec = AssetCrypto.DecryptCopy(pack, a.Head, a.Size, a.Key1, a.Key2, Index.Key3);
                        if (KeepRaw) WriteAtomic(Path.Combine(RawDir, f.Rel), dec);
                        var stats = new ConvertStats();
                        bool lz = LzmaTables != null && a.Table != null && LzmaTables.Contains(a.Table);
                        var conv = BundleConverter.Convert(dec, stats, lz);
                        WriteAtomic(dst, conv);
                        Log("[dl] " + f.Rel + ": " + stats + (lz ? ", LZMA" : ""));
                        break;
                    }
                case FileKind.Audio:
                    {   // kept as downloaded (AudioPaths): decoded once here first, so a bad pack fails the download as before
                        int ch, rate; var pcm = AudioPaths.Decode(pack, 0, -1, out ch, out rate);
                        WriteAtomic(dst, pack);
                        Log("[dl] audio " + f.Rel + " (" + (pcm.Length / Math.Max(1, ch) / (double)Math.Max(1, rate)).ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + " s)");
                        break;
                    }
                case FileKind.MovieBackground:
                    {
                        var a = f.Asset;
                        var img = AssetCrypto.DecryptCopy(pack, a.Head, a.Size, a.Key1, a.Key2, Index.Key3);
                        string ext = img.Length > 1 && img[0] == 0xFF && img[1] == 0xD8 ? ".jpg"
                            : img.Length > 3 && img[0] == 0x89 && img[1] == 'P' && img[2] == 'N' && img[3] == 'G' ? ".png" : ".bin";
                        if (!Path.HasExtension(f.Rel)) f.Rel += ext;
                        WriteAtomic(Path.Combine(WinDir, f.Rel), img);
                        if (KeepRaw) WriteAtomic(Path.Combine(RawDir, f.Rel), img);
                        if (plan.Manifest != null) plan.Manifest["background_file"] = "../../" + f.Rel;
                        break;
                    }
                case FileKind.Movie:
                    if (MovieConverter == null) throw new NotSupportedException("video MV " + plan.LiveId + ": USM -> MP4 conversion is not built in (README: movie MVs)");
                    Directory.CreateDirectory(Path.GetDirectoryName(dst));
                    var mp4 = dst + ".part.mp4";
                    try { MovieConverter.UsmToMp4(pack, mp4); MoveOver(mp4, dst); }
                    catch { DeleteQuietly(mp4); throw; }
                    break;
            }
        }

        /// <summary>Writes path through path.part and one swap (MoveOver). A failed write or swap (disk full, an exception
        /// mid-write) deletes the .part, so no partial file is left behind.</summary>
        internal static void WriteAtomic(string path, byte[] data)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var tmp = path + ".part";
            try { File.WriteAllBytes(tmp, data); MoveOver(tmp, path); }
            catch { DeleteQuietly(tmp); throw; }
        }

        // dir can be made and a small file created and deleted in it; tested once per folder (a true result is kept, a false one
        // is tested again at the next download, so fixing the folder's rights needs no restart)
        bool CanWrite(string dir)
        {
            if (writableOk == dir) return true;
            try
            {
                Directory.CreateDirectory(dir);
                var f = Path.Combine(dir, ".write_test_" + System.Diagnostics.Process.GetCurrentProcess().Id + ".tmp");
                File.WriteAllBytes(f, new byte[1]);
                File.Delete(f);
                writableOk = dir;
                return true;
            }
            catch (Exception e) { Log("[dl] " + dir + " cannot be written: " + e.Message); return false; }
        }
        string writableOk;

        static void DeleteQuietly(string f) { try { if (File.Exists(f)) File.Delete(f); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

        /// <summary>Puts the finished file tmp in place of path. An existing path is swapped in one step (File.Replace), never
        /// deleted first: a crash between a Delete and a Move used to leave only the temp file, which no reader looks at.</summary>
        internal static void MoveOver(string tmp, string path)
        {
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }

        // ---------------- delete / gc (mvlib delete, gc, referenced) ----------------

        /// <summary>mvlib delete: removes MV folders "<spec>" or "<spec>_*" (raw and win), then gc. Returns removed keys.</summary>
        public List<string> Delete(string spec, out int filesRemoved, out long bytesFreed)
        {
            var keys = new List<string>();
            var mvs = Path.Combine(WinDir, "mvs");
            if (Directory.Exists(mvs))
                foreach (var d in Directory.GetDirectories(mvs))
                {
                    var k = Path.GetFileName(d);
                    if (k == spec || k.StartsWith(spec + "_")) keys.Add(k);
                }
            foreach (var k in keys)
                foreach (var side in new[] { WinDir, RawDir })
                {
                    var d = Path.Combine(side, Path.Combine("mvs", k));
                    if (Directory.Exists(d)) Directory.Delete(d, true);
                }
            Gc(out filesRemoved, out bytesFreed);
            return keys;
        }

        // every file a library manifest references; bad = the manifests that could not be read (their files are unknown)
        HashSet<string> Referenced(List<string> bad)
        {
            var refs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var side in new[] { RawDir, WinDir })
                foreach (var sub in new[] { "mvs", "extras" })
                {
                    var dir = Path.Combine(side, sub);
                    if (!Directory.Exists(dir)) continue;
                    foreach (var d in Directory.GetDirectories(dir))
                    {
                        List<string> files;
                        try { files = ManifestFiles(d); }
                        catch (Exception e) { bad.Add(d + " (" + e.Message + ")"); continue; }
                        if (files != null) foreach (var f in files) refs.Add(f);
                    }
                }
            foreach (var files in ArcadeMvFiles(bad).Values) foreach (var f in files) refs.Add(f);
            return refs;
        }

        /// <summary>ManifestFiles, or null with a log line when the manifest cannot be read (truncated, hand-edited): a list of
        /// the library shows the rest instead of failing as a whole.</summary>
        public List<string> TryManifestFiles(string d, string mvsDir = null)
        {
            try { return ManifestFiles(d, mvsDir); }
            catch (Exception e) { Log("[DL] manifest in " + d + " not read: " + e.Message); return null; }
        }

        /// <summary>The arcade-only songs' stand-in MVs (ArcadeMvDir/&lt;live&gt; with a manifest), folder -> the files of this
        /// library they reference (their donor's bundles, ResolveFile). A stand-in that cannot be read is left out with a log
        /// line: the song list skips it too (SongSelectUi.AddArcadeOnly).</summary>
        public Dictionary<string, List<string>> ArcadeMvFiles() { return ArcadeMvFiles(null); }
        Dictionary<string, List<string>> ArcadeMvFiles(List<string> bad)
        {
            var r = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(ArcadeMvDir) || !Directory.Exists(ArcadeMvDir)) return r;
            var mvs = Path.Combine(WinDir, "mvs");
            foreach (var d in Directory.GetDirectories(ArcadeMvDir))
            {
                try { var files = ManifestFiles(d, mvs); if (files != null) r[d] = files; }
                catch (Exception e) { if (bad != null) bad.Add(d + " (" + e.Message + ")"); else Log("[DL] arcade stand-in " + d + " not read: " + e.Message); }
            }
            return r;
        }

        /// <summary>Full path of the asset file f of the manifest in folder d. A stand-in MV (manifest "donor_mv", in
        /// &lt;exe&gt;/ArcadeMV) loads its donor's bundles: its asset files are relative to the donor's folder &lt;mvsDir&gt;/&lt;donor&gt;
        /// of the library in use (nomv_manifest.py). Stand-ins written before 2026-11-28 hold absolute paths into the library
        /// they were made from (...\mvs\&lt;donor&gt;\..\..\lib\...): the part after \mvs\&lt;donor&gt;\ is re-based the same way, so
        /// the library in use (-library) is read, not the one baked in. Without a library (mvsDir null or empty) or a donor,
        /// f is relative to d (an absolute f stays as it is).</summary>
        public static string ResolveFile(string d, string donor, string mvsDir, string f)
        {
            if (!string.IsNullOrEmpty(donor) && !string.IsNullOrEmpty(mvsDir))
            {
                var rel = f.Replace('/', '\\');
                // the stand-in manifests' asset files are absolute Windows paths (D:\...\mvs\<donor>\..\..\lib\...): rooted on
                // every OS, not only where Path.IsPathRooted knows drive letters (Linux build, user 12-13: every arcade-only song
                // read as not downloaded and offered "Download Video Clip")
                if (Path.IsPathRooted(f) || Path.IsPathRooted(rel) || (rel.Length > 2 && rel[1] == ':' && rel[2] == '\\') || rel.StartsWith("\\"))
                {
                    var key = "\\mvs\\" + donor + "\\";
                    int i = rel.LastIndexOf(key, StringComparison.OrdinalIgnoreCase);
                    rel = i >= 0 ? rel.Substring(i + key.Length) : null;
                }
                if (rel != null) return Path.GetFullPath(Path.Combine(Path.Combine(mvsDir, donor), AudioPaths.Native(rel)));
            }
            return Path.GetFullPath(Path.Combine(d, AudioPaths.Native(f)));
        }

        /// <summary>The donor MV folder name a stand-in manifest in folder d borrows ("donor_mv"), null for any other MV.</summary>
        public static string DonorOf(string d)
        {
            var mf = Path.Combine(d, "manifest.json");
            if (!File.Exists(mf)) return null;
            object v;
            return Json.O(Json.Parse(File.ReadAllText(mf, Encoding.UTF8))).TryGetValue("donor_mv", out v) ? v as string : null;
        }

        /// <summary>Full paths of every file the manifest in folder d references (assets, bgm, movie, background); null when
        /// d has no manifest.json. mvsDir: the library's win/mvs, where a stand-in MV's donor files are (ResolveFile).</summary>
        public static List<string> ManifestFiles(string d, string mvsDir = null)
        {
            var mf = Path.Combine(d, "manifest.json");
            if (!File.Exists(mf)) return null;
            var man = Json.O(Json.Parse(File.ReadAllText(mf, Encoding.UTF8)));
            var files = new List<string>();
            object assets, donor;
            var dn = man.TryGetValue("donor_mv", out donor) ? donor as string : null;
            if (man.TryGetValue("assets", out assets) && assets is List<object>)
                foreach (Dictionary<string, object> e in (List<object>)assets) files.Add(ResolveFile(d, dn, mvsDir, (string)e["file"]));
            foreach (var k in new[] { "bgm_file", "movie_file", "background_file" })
            {
                object v;
                if (man.TryGetValue(k, out v) && v is string && ((string)v).Length > 0)
                {
                    var full = Path.GetFullPath(Path.Combine(d, AudioPaths.Native((string)v)));
                    // a song named <sheet>.wav by a manifest written before 2026-12-03 is kept as <sheet>.awb: that file is the one used
                    files.Add(k == "bgm_file" ? AudioPaths.Resolve(full) ?? full : full);
                }
            }
            return files;
        }

        /// <summary>The downloaded MVs (win/mvs/&lt;key&gt; with a manifest), key -> referenced files (full paths). For the
        /// player's download manager (sizes on disk, what a Delete frees).</summary>
        public Dictionary<string, List<string>> MvFiles()
        {
            var r = new Dictionary<string, List<string>>();
            var mvs = Path.Combine(WinDir, "mvs");
            if (!Directory.Exists(mvs)) return r;
            foreach (var d in Directory.GetDirectories(mvs))
            {
                var files = TryManifestFiles(d);   // an unreadable one is left out (logged), the rest is listed
                if (files != null) r[Path.GetFileName(d)] = files;
            }
            return r;
        }

        /// <summary>mvlib gc: deletes lib files no manifest references (keeps *_SABI.awb / .wav previews and se_* UI sounds). Fails
        /// closed: when a library manifest cannot be read, the files it holds are unknown, so nothing is deleted (logged with
        /// the manifest's folder); a Delete before it still completes.</summary>
        public void Gc(out int removed, out long freed)
        {
            var bad = new List<string>();
            var refs = Referenced(bad);
            removed = 0; freed = 0;
            if (bad.Count > 0) { Log("[DL] gc skipped, unreadable manifest(s): " + string.Join("; ", bad.ToArray())); return; }
            foreach (var side in new[] { RawDir, WinDir })
            {
                var lib = Path.Combine(side, "lib");
                if (!Directory.Exists(lib)) continue;
                foreach (var f in Directory.GetFiles(lib, "*", SearchOption.AllDirectories))
                {
                    var name = Path.GetFileName(f);
                    if (AudioPaths.AlwaysKept(name)) continue;
                    if (refs.Contains(Path.GetFullPath(f))) continue;
                    // a stage scene bundle played this session stays open (MvPlayer.sceneBundles cache): skip it, the next gc removes it
                    long len = new FileInfo(f).Length;
                    try { File.Delete(f); } catch (IOException) { continue; } catch (UnauthorizedAccessException) { continue; }
                    freed += len; removed++;
                }
            }
        }

        // ---------------- suits.json (scripts/suitindex.py) ----------------

        /// <summary>Rewrites win/suits.json: every suit (m_suit) and m_suit_view model ("<suit>_v<status>") whose whole
        /// dependency closure is converted locally. (suitindex.py's m_suit_non_playable query names a column that does not
        /// exist, so it lists no non-playable suits; same here.) Returns the number of suits listed.</summary>
        public int UpdateSuitsJson(string outPath = null)
        {
            var rows = new List<object[]>();   // key, member, model
            foreach (var s in Index.Suits.Values) rows.Add(new object[] { s.Id.ToString(), s.MemberId, s.Model });
            foreach (var v in Index.SuitViews)
            {
                SuitInfo si;
                if (Index.Suits.TryGetValue(v.SuitId, out si)) rows.Add(new object[] { v.SuitId + "_v" + v.ViewStatus, si.MemberId, v.Model });
            }
            var outj = new JsonObject();
            foreach (var r in rows)
            {
                var model = (AssetNode)r[2];
                if (model == null) continue;
                var seen = Index.Closure(new[] { model }).Where(n => n.Table != null).ToList();
                seen.Sort((x, y) => DownloadIndex.CompareCodepoints(x.Path, y.Path));
                var files = new List<object>();
                bool ok = true;
                foreach (var n in seen)
                {
                    var rel = Planner.BundleRel(n);
                    if (!File.Exists(Path.Combine(WinDir, rel))) { ok = false; break; }
                    files.Add(rel);
                }
                if (!ok || files.Count == 0) continue;
                var e = new JsonObject(); e["member_id"] = (long)(int)r[1]; e["model_hex"] = model.Hex; e["files"] = files;
                outj[(string)r[0]] = e;
            }
            WriteAtomic(outPath ?? Path.Combine(WinDir, "suits.json"), Encoding.UTF8.GetBytes(Json.Write(outj, 0)));
            return outj.Count;
        }
    }
}
