// What one MV needs, computed exactly like scripts/mvlib.py fetch() / fetch_movie() / audio() (same roots, member rows,
// suits, dependency closure, sorted asset list, manifest fields), from the shipped DownloadIndex.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SifasDownload
{
    public enum FileKind { Bundle, Audio, MovieBackground, Movie }

    public class PlannedFile
    {
        public FileKind Kind;
        public string Rel;           // relative to <library>/win, e.g. "lib/stage/456f.unity3d"
        public AssetNode Asset;      // Bundle / MovieBackground
        public PackInfo Pack;        // pack holding the bytes (Bundle, MovieBackground: asset pack; Audio: AWB pack; Movie: USM pack)
        public string Sheet;         // Audio: m_asset_sound sheet (bgm_path)
        public bool Local;           // already in the library when planned
        public override string ToString() { return Kind + " " + Rel + (Local ? " (local)" : ""); }
    }

    public class MvPlan
    {
        public string Key;                       // "<live>_<asset3d>" or "<live>_movie"
        public int LiveId, Asset3d;
        public bool IsMovie;
        public JsonObject Manifest;              // written to win/mvs/<Key>/manifest.json after every file exists
        public List<PlannedFile> Files = new List<PlannedFile>();
        public List<string> Missing = new List<string>();
        public long AssetBytes;                  // mvlib's "total" (sum of asset sizes, MB in its log line)
        public List<PackInfo> PacksToDownload = new List<PackInfo>();
        public long DownloadBytes;               // sum of PacksToDownload file sizes = the confirm popup's size
        public bool NothingToDo { get { return Files.All(f => f.Local) && (ManifestRel == null || File.Exists(ManifestPathCache)); } }
        internal string ManifestPathCache;
        /// <summary>Manifest path relative to win/: "mvs/<Key>/manifest.json", "extras/suit_views/manifest.json", or null (audio only).</summary>
        public string ManifestRel;

        /// <summary>Bytes to download for several plans, each pack once (two plans can need the same pack; the second plan
        /// finds it local when its turn comes, Planner.Finish).</summary>
        public static long UniqueBytes(IEnumerable<MvPlan> plans)
        {
            var seen = new HashSet<int>(); long b = 0;
            foreach (var p in plans) foreach (var k in p.PacksToDownload) if (seen.Add(k.Id)) b += k.FileSize;
            return b;
        }

        /// <summary>The game's popup size text (FileSizeToStringCeil 0x20E4A60): c = ceil(bytes*100/2^20) -> "c/100.c%100 MB".</summary>
        public static string SizeText(long bytes)
        {
            long c = (bytes * 100 + (1L << 20) - 1) >> 20;
            return (c / 100) + "." + (c % 100).ToString("00") + " MB";
        }
    }

    public class Planner
    {
        public readonly DownloadIndex Index;
        public Planner(DownloadIndex index) { Index = index; }

        public static string BundleRel(AssetNode a) { return "lib/" + a.Table + "/" + a.Hex + ".unity3d"; }
        // the sheet's AWB as downloaded (AudioPaths: decoded when played, 2026-12-03; was a decoded <sheet>.wav)
        public static string AudioRel(string sheet) { return "lib/audio/" + sheet + ".awb"; }

        /// <summary>mvlib.stages(): (position, stage, asset3d) of a live, by position.</summary>
        public List<LiveMv> Stages(int liveId)
        {
            LiveInfo lv;
            return Index.Lives.TryGetValue(liveId, out lv) ? lv.Mvs.OrderBy(x => x.Position).ToList() : new List<LiveMv>();
        }

        /// <summary>mvlib.fetch(live_id, asset3d, extra_suits) without the downloading. oldSuits = suit ids of an existing
        /// manifest for the same key (mvlib keeps them); winDir = <library>/win to mark files already local (may be null).</summary>
        public MvPlan PlanMv(int liveId, int asset3d, IEnumerable<int> extraSuits, IEnumerable<int> oldSuits, string winDir)
        {
            Asset3d a;
            if (!Index.Assets3d.TryGetValue(asset3d, out a)) throw new ArgumentException("unknown live_3d_asset " + asset3d);
            LiveInfo lv;
            if (!Index.Lives.TryGetValue(liveId, out lv)) throw new ArgumentException("unknown live " + liveId);
            AssetNode stageModel;
            Index.StageModels.TryGetValue(a.StageId, out stageModel);

            // members: m_live_member_mapping left join m_member_init, join m_suit on coalesce(suit, init suit), order by card_position
            var members = new List<object[]>();   // card_position, member, model, suit, position
            List<MappingRow> rows;
            if (Index.Mappings.TryGetValue(lv.MappingId, out rows))
                foreach (var r in rows.OrderBy(x => x.CardPosition))
                {
                    int suit = r.SuitId;
                    if (suit == 0) { int s; if (!Index.MemberInitSuit.TryGetValue(r.MemberId, out s)) continue; suit = s; }
                    SuitInfo si;
                    // a suit without a model row (index model id -1) has nothing to load: dropped like an unknown suit
                    if (!Index.Suits.TryGetValue(suit, out si) || si.Model == null) continue;
                    members.Add(new object[] { r.CardPosition, r.MemberId, si.Model, suit, r.Position });
                }

            var roots = new List<KeyValuePair<string, AssetNode>>();
            Action<string, AssetNode> setRoot = (k, v) =>
            {
                int i = roots.FindIndex(x => x.Key == k);
                if (i >= 0) roots[i] = new KeyValuePair<string, AssetNode>(k, v); else roots.Add(new KeyValuePair<string, AssetNode>(k, v));
            };
            setRoot("timeline", a.Timeline); setRoot("stage_model", stageModel); setRoot("stage_effect", a.StageEffect);
            setRoot("prop_skeleton", a.PropSkeleton); setRoot("shader_variant", a.ShaderVariant);
            foreach (var mm in members) setRoot("member_pos" + mm[0] + "_m" + mm[1], (AssetNode)mm[2]);

            var suitIds = new SortedSet<int>(extraSuits ?? new int[0]);
            foreach (var mm in members) suitIds.Add((int)mm[3]);
            if (oldSuits != null) foreach (var s in oldSuits) suitIds.Add(s);
            var suits = new List<SuitInfo>();
            foreach (var sid in suitIds)
            {
                SuitInfo si;
                if (Index.Suits.TryGetValue(sid, out si) && si.Model != null) { suits.Add(si); setRoot("suit_" + sid, si.Model); }
            }
            roots.RemoveAll(x => x.Value == null || string.IsNullOrEmpty(x.Value.Path));

            var seen = Index.Closure(roots.Select(x => x.Value));
            var plan = new MvPlan { Key = liveId + "_" + asset3d, LiveId = liveId, Asset3d = asset3d, ManifestRel = "mvs/" + liveId + "_" + asset3d + "/manifest.json" };
            plan.Missing = seen.Where(n => n.Table == null).Select(n => n.Path).ToList();
            plan.Missing.Sort(DownloadIndex.CompareCodepoints);
            var have = seen.Where(n => n.Table != null).ToList();
            have.Sort((x, y) => DownloadIndex.CompareCodepoints(x.Path, y.Path));

            var entries = new List<object>();
            foreach (var n in have)
            {
                var rel = BundleRel(n);
                plan.Files.Add(new PlannedFile { Kind = FileKind.Bundle, Rel = rel, Asset = n, Pack = n.Pack });
                plan.AssetBytes += n.Size;
                var e = new JsonObject();
                e["asset_path"] = n.Path; e["asset_path_hex"] = n.Hex; e["table"] = n.Table; e["pack"] = n.Pack != null ? n.Pack.Name : null;   // no pack: fine when local, else Run stops with "no pack for"
                e["size"] = n.Size; e["file"] = "../../" + rel;
                entries.Add(e);
            }
            var wav = AddAudio(plan, lv.Bgm);

            var man = new JsonObject();
            man["live_id"] = (long)liveId; man["live_3d_asset_id"] = (long)asset3d; man["live_stage_id"] = (long)a.StageId;
            man["bgm_path"] = lv.Bgm; man["bgm_file"] = wav == null ? null : "../../" + wav;
            var ro = new JsonObject();
            foreach (var kv in roots) ro[kv.Key] = kv.Value.Hex;
            man["roots"] = ro;
            man["missing"] = plan.Missing.Cast<object>().ToList();
            man["roles"] = roots.Select(kv => { var o = new JsonObject(); o["role"] = kv.Key; o["asset_path_hex"] = kv.Value.Hex; return (object)o; }).ToList();
            man["members"] = members.Select(mm =>
            {
                var o = new JsonObject();
                o["position"] = (long)(int)mm[0]; o["deck_position"] = (long)(int)mm[4]; o["member_id"] = (long)(int)mm[1];
                o["asset_path_hex"] = ((AssetNode)mm[2]).Hex; o["suit_id"] = (long)(int)mm[3];
                return (object)o;
            }).ToList();
            man["suits"] = suits.Select(s =>
            {
                var o = new JsonObject(); o["suit_id"] = (long)s.Id; o["member_id"] = (long)s.MemberId; o["asset_path_hex"] = s.Model.Hex;
                return (object)o;
            }).ToList();
            man["assets"] = entries;
            plan.Manifest = man;
            Finish(plan, winDir, null);
            return plan;
        }

        /// <summary>mvlib.fetch_movie(): background texture + song + the H.264 movie (conversion: see README, not built in).</summary>
        public MvPlan PlanMovie(int liveId, string winDir)
        {
            LiveInfo lv;
            if (!Index.Lives.TryGetValue(liveId, out lv) || lv.MoviePack == null) throw new ArgumentException("no h264 movie for " + liveId);
            if (lv.MovieBackground == null) throw new ArgumentException("no background image for the movie of " + liveId);
            var plan = new MvPlan { Key = liveId + "_movie", LiveId = liveId, IsMovie = true, ManifestRel = "mvs/" + liveId + "_movie/manifest.json" };
            var movieRel = "lib/movie/" + liveId + ".mp4";
            plan.Files.Add(new PlannedFile { Kind = FileKind.Movie, Rel = movieRel, Pack = lv.MoviePack });
            // background: a plain image after decryption; the extension (.jpg/.png/.bin) is known after the download
            string bgRel = "lib/texture/" + lv.MovieBackground.Hex;
            if (winDir != null)
                foreach (var ext in new[] { ".jpg", ".png", ".bin" })
                    if (File.Exists(Path.Combine(winDir, bgRel + ext))) { bgRel += ext; break; }
            plan.Files.Add(new PlannedFile { Kind = FileKind.MovieBackground, Rel = bgRel, Asset = lv.MovieBackground, Pack = lv.MovieBackground.Pack });
            var wav = AddAudio(plan, lv.Bgm);
            var man = new JsonObject();
            man["live_id"] = (long)liveId; man["is_movie"] = true; man["bgm_path"] = lv.Bgm;
            man["bgm_file"] = wav == null ? null : "../../" + wav;
            man["movie_file"] = "../../" + movieRel; man["background_file"] = "../../" + bgRel;
            man["members"] = new List<object>(); man["suits"] = new List<object>(); man["roles"] = new List<object>(); man["assets"] = new List<object>();
            plan.Manifest = man;
            Finish(plan, winDir, null);
            return plan;
        }

        /// <summary>CUSTOM: a 2D-only song (no MV in the game; the arcade has none of them as a dance either, only 3 of 94 at all, and
        /// those 3 are ported as arcade songs): the full song from m_live.bgm_path, played by the movie player in audio mode with
        /// the jacket (<paramref name="jacket"/>: songs.json path, relative to library/ui/data). Folder mvs/<live>_audio.</summary>
        public MvPlan PlanSong(int liveId, string jacket, string winDir)
        {
            LiveInfo lv;
            if (!Index.Lives.TryGetValue(liveId, out lv) || string.IsNullOrEmpty(lv.Bgm)) throw new ArgumentException("no song audio for " + liveId);
            var plan = new MvPlan { Key = liveId + "_audio", LiveId = liveId, IsMovie = true, ManifestRel = "mvs/" + liveId + "_audio/manifest.json" };
            var wav = AddAudio(plan, lv.Bgm);
            if (wav == null) throw new ArgumentException("no AWB for " + lv.Bgm);
            var man = new JsonObject();
            man["live_id"] = (long)liveId; man["is_movie"] = true; man["audio_only"] = true; man["bgm_path"] = lv.Bgm;
            man["bgm_file"] = "../../" + wav; man["movie_file"] = null; man["background_file"] = null; man["jacket"] = jacket;
            man["members"] = new List<object>(); man["suits"] = new List<object>(); man["roles"] = new List<object>(); man["assets"] = new List<object>();
            plan.Manifest = man;
            Finish(plan, winDir, null);
            return plan;
        }

        /// <summary>mvlib.audio(): win/lib/audio/<sheet>.awb, the sheet's AWB. Returns the lib-relative path, null if no sheet.</summary>
        public string AddAudio(MvPlan plan, string sheet)
        {
            SoundInfo s;
            if (string.IsNullOrEmpty(sheet) || !Index.Sounds.TryGetValue(sheet, out s) || s.Awb == null) return null;
            var rel = AudioRel(sheet);
            plan.Files.Add(new PlannedFile { Kind = FileKind.Audio, Rel = rel, Pack = s.Awb, Sheet = sheet });
            return rel;
        }

        /// <summary>Marks local files and sums the packs still to download (packs already in packCacheDir are free).</summary>
        public static void Finish(MvPlan plan, string winDir, string packCacheDir)
        {
            plan.PacksToDownload.Clear(); plan.DownloadBytes = 0;
            if (winDir != null && plan.ManifestRel != null) plan.ManifestPathCache = Path.Combine(winDir, plan.ManifestRel.Replace('/', Path.DirectorySeparatorChar));
            var seenPacks = new HashSet<PackInfo>();
            foreach (var f in plan.Files)
            {
                f.Local = winDir != null && (f.Kind == FileKind.MovieBackground
                    ? Path.HasExtension(f.Rel) && File.Exists(Path.Combine(winDir, f.Rel))
                    : f.Kind == FileKind.Bundle || f.Kind == FileKind.Audio ? Whole(Path.Combine(winDir, f.Rel), f)
                    : File.Exists(Path.Combine(winDir, f.Rel)));
                if (f.Local || f.Pack == null || !seenPacks.Add(f.Pack)) continue;
                if (packCacheDir != null && File.Exists(Path.Combine(packCacheDir, f.Pack.Name))) continue;
                plan.PacksToDownload.Add(f.Pack); plan.DownloadBytes += f.Pack.FileSize;
            }
        }

        // A truncated file counted as local (user 12-09 audit, ship.md #6): only File.Exists was checked, so a bundle cut short
        // (a crash or a full disk while another tool wrote it) was never fetched again and the MV loaded without it. Now a file
        // counts only when its length is the one it must have:
        // - Bundle: the UnityFS header's total size (BundleConverter writes it; checked 12-09 against the library: 3170 of 3170
        //   bundles have header size == file length).
        // - Audio (<sheet>.awb): the AWB pack's FileSize from the index (the pack is written as downloaded, LibraryManager.Produce;
        //   410 of 410 library .awb files match).
        // A file that does not match is planned again; the download replaces it (WriteAtomic). Movies and backgrounds have no
        // known size here and keep the File.Exists check. Results are kept per path, length and write time (one stat per file
        // on later plans).
        static bool Whole(string path, PlannedFile f)
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) return false;
            long len = fi.Length, stamp = fi.LastWriteTimeUtc.Ticks;
            lock (wholeSeen)
            {
                long[] c;
                if (wholeSeen.TryGetValue(path, out c) && c[0] == len && c[1] == stamp) return c[2] != 0;
            }
            long want = -1;
            if (f.Kind == FileKind.Audio) want = f.Pack != null ? f.Pack.FileSize : -1;
            else
            {
                try
                {
                    using (var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        var b = new byte[Math.Min(256, len)];
                        int n = 0, r;
                        while (n < b.Length && (r = s.Read(b, n, b.Length - n)) > 0) n += r;
                        want = UnityFsSize(b, n);
                    }
                }
                catch (IOException) { return true; }                  // open elsewhere (being written or loaded): as before
                catch (UnauthorizedAccessException) { return true; }
            }
            // -1: no size known (not a UnityFS header, no pack): as before, it exists; -2: cut inside the UnityFS header
            bool ok = want == -1 ? !(f.Kind == FileKind.Bundle && len < 8) : want >= 0 && len == want;
            lock (wholeSeen) wholeSeen[path] = new[] { len, stamp, ok ? 1L : 0L };
            return ok;
        }
        static readonly Dictionary<string, long[]> wholeSeen = new Dictionary<string, long[]>(StringComparer.OrdinalIgnoreCase);
        // "UnityFS\0", u32 format version, player version and engine revision (C strings), then the big-endian i64 total size
        // (UnityFsBundle.Read / Write); -1 when the file is not UnityFS, -2 when it ends before the size
        static long UnityFsSize(byte[] b, int n)
        {
            const string sig = "UnityFS";
            if (n < 8) return -1;
            for (int k = 0; k < sig.Length; k++) if (b[k] != sig[k]) return -1;
            if (b[7] != 0) return -1;
            int i = 12;
            for (int s = 0; s < 2; s++) { while (i < n && b[i] != 0) i++; if (i >= n) return -2; i++; }
            if (i + 8 > n) return -2;
            long v = 0;
            for (int k = 0; k < 8; k++) v = (v << 8) | b[i + k];
            return v;
        }
    }
}
