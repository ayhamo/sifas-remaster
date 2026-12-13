// The shipped download index (downloader/tools/make_index.py -> sifas_dl_index.json): everything mvlib.py reads from
// asset_a_en.db / masterdata.db, so the player needs no SQLite. See make_index.py for the schema.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace SifasDownload
{
    public class PackInfo
    {
        public int Id;
        public string Name;
        public long FileSize;
        public string Metapack;      // null = the pack is its own file on the CDN
        public long MetapackOffset;
    }

    public class AssetNode
    {
        public int Id;
        public string Path;
        public string Table;         // null = no asset table row ("missing" in the manifest)
        public PackInfo Pack;
        public long Head, Size;
        public uint Key1, Key2;
        public int[] Deps;
        public string Hex { get { return DownloadIndex.Hex(Path); } }
    }

    public class LiveMv { public int Position, StageId, Asset3d; }

    public class LiveInfo
    {
        public int LiveId, MappingId;
        public string Bgm, Chorus;
        public List<LiveMv> Mvs = new List<LiveMv>();
        public PackInfo MoviePack;   // m_live_movie (codec h264) -> m_movie pack; null when the live has no video MV
        public AssetNode MovieBackground;
    }

    public class Asset3d { public int Id, StageId; public AssetNode Timeline, StageEffect, PropSkeleton, ShaderVariant; }
    public class MappingRow { public int CardPosition, MemberId, SuitId, Position; }   // SuitId 0 = null
    public class SuitInfo { public int Id, MemberId; public AssetNode Model; }
    public class SuitView { public int SuitId, ViewStatus; public AssetNode Model; }
    public class SoundInfo { public PackInfo Acb, Awb; }

    public class DownloadIndex
    {
        public string Cdn;
        public uint Key3;
        public readonly List<PackInfo> Packs = new List<PackInfo>();
        public readonly List<AssetNode> Assets = new List<AssetNode>();
        public readonly Dictionary<string, AssetNode> AssetByPath = new Dictionary<string, AssetNode>(StringComparer.Ordinal);
        public readonly Dictionary<int, LiveInfo> Lives = new Dictionary<int, LiveInfo>();
        public readonly Dictionary<int, Asset3d> Assets3d = new Dictionary<int, Asset3d>();
        public readonly Dictionary<int, AssetNode> StageModels = new Dictionary<int, AssetNode>();
        public readonly Dictionary<int, List<MappingRow>> Mappings = new Dictionary<int, List<MappingRow>>();
        public readonly Dictionary<int, int> MemberInitSuit = new Dictionary<int, int>();
        public readonly Dictionary<int, SuitInfo> Suits = new Dictionary<int, SuitInfo>();
        public readonly List<SuitView> SuitViews = new List<SuitView>();
        public readonly Dictionary<string, SoundInfo> Sounds = new Dictionary<string, SoundInfo>(StringComparer.Ordinal);

        public static DownloadIndex Load(string path) { return FromJson(File.ReadAllText(path, Encoding.UTF8)); }

        public static DownloadIndex FromJson(string json)
        {
            var j = Json.O(Json.Parse(json));
            if (Json.I(j["v"]) != 1) throw new InvalidDataException("download index: unknown version " + j["v"]);
            var ix = new DownloadIndex { Cdn = (string)j["cdn"], Key3 = (uint)Json.L(j["key3"]) };
            var tables = Json.A(j["tables"]);
            foreach (List<object> p in Json.A(j["packs"]))
                ix.Packs.Add(new PackInfo { Id = ix.Packs.Count, Name = (string)p[0], FileSize = Json.L(p[1]),
                    Metapack = string.IsNullOrEmpty((string)p[2]) ? null : (string)p[2], MetapackOffset = Json.L(p[3]) });
            foreach (List<object> a in Json.A(j["assets"]))
            {
                int t = Json.I(a[1]), pk = Json.I(a[2]);
                var deps = Json.A(a[7]);
                var n = new AssetNode { Id = ix.Assets.Count, Path = (string)a[0], Table = t < 0 ? null : (string)tables[t],
                    Pack = pk < 0 ? null : ix.Packs[pk], Head = Json.L(a[3]), Size = Json.L(a[4]),
                    Key1 = (uint)Json.L(a[5]), Key2 = (uint)Json.L(a[6]), Deps = new int[deps.Count] };
                for (int i = 0; i < deps.Count; i++) n.Deps[i] = Json.I(deps[i]);
                ix.Assets.Add(n); ix.AssetByPath[n.Path] = n;
            }
            foreach (var kv in Json.O(j["lives"]))
            {
                var o = Json.O(kv.Value);
                var lv = new LiveInfo { LiveId = int.Parse(kv.Key), Bgm = (string)o["bgm"], Chorus = (string)o["chorus"], MappingId = Json.I(o["map"]) };
                foreach (List<object> r in Json.A(o["mvs"]))
                    lv.Mvs.Add(new LiveMv { Position = Json.I(r[0]), StageId = Json.I(r[1]), Asset3d = Json.I(r[2]) });
                var mv = o["movie"] as List<object>;
                if (mv != null) { lv.MoviePack = ix.Packs[Json.I(mv[0])]; lv.MovieBackground = ix.Node(Json.I(mv[1])); }
                ix.Lives[lv.LiveId] = lv;
            }
            foreach (var kv in Json.O(j["a3d"]))
            {
                var r = Json.A(kv.Value);
                ix.Assets3d[int.Parse(kv.Key)] = new Asset3d { Id = int.Parse(kv.Key), Timeline = ix.Node(Json.I(r[0])), StageId = Json.I(r[1]),
                    StageEffect = ix.Node(Json.I(r[2])), PropSkeleton = ix.Node(Json.I(r[3])), ShaderVariant = ix.Node(Json.I(r[4])) };
            }
            foreach (var kv in Json.O(j["stages"])) ix.StageModels[int.Parse(kv.Key)] = ix.Node(Json.I(kv.Value));
            foreach (var kv in Json.O(j["maps"]))
            {
                var rows = new List<MappingRow>();
                foreach (List<object> r in Json.A(kv.Value))
                    rows.Add(new MappingRow { CardPosition = Json.I(r[0]), MemberId = Json.I(r[1]), SuitId = Json.I(r[2]), Position = Json.I(r[3]) });
                ix.Mappings[int.Parse(kv.Key)] = rows;
            }
            foreach (var kv in Json.O(j["member_init"])) ix.MemberInitSuit[int.Parse(kv.Key)] = Json.I(kv.Value);
            foreach (var kv in Json.O(j["suits"]))
            {
                var r = Json.A(kv.Value);
                ix.Suits[int.Parse(kv.Key)] = new SuitInfo { Id = int.Parse(kv.Key), MemberId = Json.I(r[0]), Model = ix.Node(Json.I(r[1])) };
            }
            foreach (List<object> r in Json.A(j["suit_views"]))
                ix.SuitViews.Add(new SuitView { SuitId = Json.I(r[0]), ViewStatus = Json.I(r[1]), Model = ix.Node(Json.I(r[2])) });
            foreach (var kv in Json.O(j["sounds"]))
            {
                var r = Json.A(kv.Value);
                int acb = Json.I(r[0]), awb = Json.I(r[1]);
                ix.Sounds[kv.Key] = new SoundInfo { Acb = acb < 0 ? null : ix.Packs[acb], Awb = awb < 0 ? null : ix.Packs[awb] };
            }
            return ix;
        }

        AssetNode Node(int id) { return id < 0 ? null : Assets[id]; }

        /// <summary>Dependency closure (mvlib: seen set, includes paths without an asset row).</summary>
        public HashSet<AssetNode> Closure(IEnumerable<AssetNode> roots)
        {
            var seen = new HashSet<AssetNode>();
            var stack = new Stack<AssetNode>();
            foreach (var r in roots) if (r != null) stack.Push(r);
            while (stack.Count > 0)
            {
                var n = stack.Pop();
                if (!seen.Add(n)) continue;
                foreach (var d in n.Deps) stack.Push(Assets[d]);
            }
            return seen;
        }

        /// <summary>Python's p.encode("utf-8").hex().</summary>
        public static string Hex(string s)
        {
            var b = Encoding.UTF8.GetBytes(s);
            var sb = new StringBuilder(b.Length * 2);
            foreach (var x in b) sb.Append(x.ToString("x2"));
            return sb.ToString();
        }

        /// <summary>Python str ordering (by code point, not UTF-16 unit).</summary>
        public static int CompareCodepoints(string a, string b)
        {
            int i = 0, j = 0;
            while (i < a.Length && j < b.Length)
            {
                int ca = char.ConvertToUtf32(a, i), cb = char.ConvertToUtf32(b, j);
                if (ca != cb) return ca < cb ? -1 : 1;
                i += char.IsSurrogatePair(a, i) ? 2 : 1; j += char.IsSurrogatePair(b, j) ? 2 : 1;
            }
            return (a.Length - i).CompareTo(b.Length - j);
        }
    }
}
