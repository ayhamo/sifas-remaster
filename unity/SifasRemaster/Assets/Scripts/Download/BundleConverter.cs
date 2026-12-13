// Phone bundle -> PC bundle, the C# counterpart of scripts/retarget.py convert(), reduced to what the standalone test
// (library/docs/STANDALONE_DOWNLOAD_TEST.md) showed is needed: target platform 19 (StandaloneWindows64) in every serialized
// file, ASTC textures -> RGBA32 (Unity on PC decodes ETC/ETC2/crunched itself, so those stay), and GLES3 shader programs
// relabelled as GLCore (retarget.gles3_to_glcore / _patch_subprogram).
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace SifasDownload
{
    public class ConvertStats
    {
        public int SerializedFiles, AstcTextures, Shaders, OtherTextures;
        public override string ToString() { return "files " + SerializedFiles + ", ASTC->RGBA32 " + AstcTextures + ", shaders GLES3->GLCore " + Shaders + ", textures kept " + OtherTextures; }
    }

    public static class BundleConverter
    {
        public const int Win64 = 19;
        public const int RGBA32 = 4;

        public static byte[] Convert(byte[] phoneBundle, ConvertStats stats = null, bool lzma = false)
        {
            var bu = UnityFsBundle.Read(phoneBundle);
            ConvertBundle(bu, stats ?? new ConvertStats());
            return bu.Write(true, lzma);   // CUSTOM lzma: LibraryManager.LzmaTables
        }

        public static void ConvertBundle(UnityFsBundle bu, ConvertStats stats)
        {
            foreach (var node in bu.Nodes)
            {
                if ((node.Flags & 4) == 0 && !SerializedFile.Looks(node.Data)) continue;
                var sf = SerializedFile.Read(node.Data);
                stats.SerializedFiles++;
                foreach (var o in sf.Objects)
                {
                    if (o.ClassId == SerializedFile.ClassTexture2D) ConvertTexture(bu, sf, o, stats);
                    else if (o.ClassId == SerializedFile.ClassShader) PatchShaderObject(sf, o, stats);
                }
                node.Data = sf.Write(Win64);
            }
        }

        // ---- Texture2D: ASTC -> RGBA32, one mip, image inline (UnityPy Texture2D.image setter + save) ----
        static void ConvertTexture(UnityFsBundle bu, SerializedFile sf, ObjectInfo o, ConvertStats stats)
        {
            if (o.Type.Root == null) throw new NotSupportedException("Texture2D without type tree");
            var tex = (Dictionary<string, object>)TypeTree.Read(o.Type.Root, sf.ObjectData(o), sf.BigEndian);
            int fmt = System.Convert.ToInt32(tex["m_TextureFormat"]);
            var block = Astc.BlockSize(fmt);
            if (block == null) { stats.OtherTextures++; return; }
            int w = System.Convert.ToInt32(tex["m_Width"]), h = System.Convert.ToInt32(tex["m_Height"]);
            byte[] src = (byte[])tex["image data"];
            var sd = (Dictionary<string, object>)tex["m_StreamData"];
            var spath = (string)sd["path"];
            int soff = 0;
            if (!string.IsNullOrEmpty(spath))
            {
                var name = spath.Substring(spath.LastIndexOf('/') + 1);
                var res = bu.Nodes.Find(n => n.Path == name || n.Path.EndsWith("/" + name));
                if (res == null) throw new InvalidDataException("texture stream " + spath + " not in bundle");
                src = res.Data; soff = (int)System.Convert.ToUInt32(sd["offset"]);
            }
            // every mip level, in Unity's order (level 0 first): the phone bundles carry full chains (stage textures 11 levels);
            // keeping only level 0 made minified surfaces shimmer (library/docs/FLICKER_CHECK.md §3; same fix as scripts/retarget.py)
            int mips = Math.Max(1, System.Convert.ToInt32(tex["m_MipCount"]));
            var all = new MemoryStream();
            int off = soff;
            for (int i = 0; i < mips; i++)
            {
                int x = Math.Max(1, w >> i), y = Math.Max(1, h >> i);
                int n = ((x + block[0] - 1) / block[0]) * ((y + block[1] - 1) / block[1]) * 16;
                if (off + n > src.Length) throw new InvalidDataException("ASTC mip " + i + " of " + w + "x" + h + ": data too short");
                var lvl = Astc.Decode(src, off, x, y, block[0], block[1]);
                all.Write(lvl, 0, lvl.Length); off += n;
            }
            var rgba = all.ToArray();
            tex["m_TextureFormat"] = RGBA32;
            tex["m_MipCount"] = mips;
            tex["m_CompleteImageSize"] = rgba.Length;
            tex["image data"] = rgba;
            sd["offset"] = 0u; sd["size"] = 0u; sd["path"] = "";
            o.NewData = TypeTree.Write(o.Type.Root, tex);
            stats.AstcTextures++;
        }

        // ---- Texture2D: ETC / ETC2 / crunched ETC -> RGBA32, for graphics APIs without ETC (Direct3D) ----
        // The library keeps ETC textures (stage 306 + effects 3263 are ETC2_RGBA8Crunched, the rest ETC_RGB4 / RGBA32):
        // OpenGL samples them, but Unity's standalone player on D3D cannot unpack them ("Failed to decompress ... ETC2 UNorm",
        // the texture stays black). D3DTextures.LoadBundle runs this on a bundle in memory before loading it there.
        [System.Runtime.InteropServices.DllImport("SifasTexDecode")] static extern int sifas_etc_decode(int format, IntPtr data, int w, int h, byte[] rgba);
        [System.Runtime.InteropServices.DllImport("SifasTexDecode")] static extern int sifas_crunch_decode(IntPtr data, uint size, int level, int format, int w, int h, byte[] rgba);
        public const int ETC_RGB4 = 34, ETC2_RGB = 45, ETC2_RGBA1 = 46, ETC2_RGBA8 = 47, ETC_RGB4Crunched = 64, ETC2_RGBA8Crunched = 65;
        static bool IsEtc(int f) { return f == ETC_RGB4 || f == ETC2_RGB || f == ETC2_RGBA1 || f == ETC2_RGBA8 || f == ETC_RGB4Crunched || f == ETC2_RGBA8Crunched; }

        /// <summary>Decodes every ETC texture of the bundle to RGBA32 (all mips); returns how many were decoded.</summary>
        public static int DecodeEtc(UnityFsBundle bu)
        {
            int n = 0;
            foreach (var node in bu.Nodes)
            {
                if ((node.Flags & 4) == 0 && !SerializedFile.Looks(node.Data)) continue;
                var sf = SerializedFile.Read(node.Data);
                int k = 0;
                foreach (var o in sf.Objects)
                    if ((o.ClassId == SerializedFile.ClassTexture2D || o.ClassId == SerializedFile.ClassCubemap) && DecodeEtcTexture(bu, sf, o)) k++;
                if (k > 0) { node.Data = sf.Write(Win64); n += k; }
            }
            if (n > 0) DropUnreferencedStreams(bu);
            return n;
        }

        // the decoded textures are inline now: a .resS stream file no serialized file names any more is dead weight in the
        // bundle loaded from memory (stage_effect/245a38: 1.09 MB). Kept when any object still names it (other textures,
        // meshes: the path "archive:/CAB-.../CAB-....resS" is stored in the object data).
        static void DropUnreferencedStreams(UnityFsBundle bu)
        {
            var files = bu.Nodes.FindAll(x => (x.Flags & 4) != 0 || SerializedFile.Looks(x.Data));
            bu.Nodes.RemoveAll(x => x.Path.EndsWith(".resS", StringComparison.Ordinal) && !files.Contains(x)
                && !files.Exists(f => IndexOf(f.Data, Encoding.UTF8.GetBytes(x.Path.Substring(x.Path.LastIndexOf('/') + 1))) >= 0));
        }

        static int IndexOf(byte[] hay, byte[] needle)
        {
            if (needle.Length == 0) return -1;
            for (int i = 0, last = hay.Length - needle.Length; i <= last; i++)
            {
                if (hay[i] != needle[0]) continue;
                int j = 1; while (j < needle.Length && hay[i + j] == needle[j]) j++;
                if (j == needle.Length) return i;
            }
            return -1;
        }

        static bool DecodeEtcTexture(UnityFsBundle bu, SerializedFile sf, ObjectInfo o)
        {
            if (o.Type.Root == null) return false;
            var tex = (Dictionary<string, object>)TypeTree.Read(o.Type.Root, sf.ObjectData(o), sf.BigEndian);
            int fmt = System.Convert.ToInt32(tex["m_TextureFormat"]);
            if (!IsEtc(fmt)) return false;
            int w = System.Convert.ToInt32(tex["m_Width"]), h = System.Convert.ToInt32(tex["m_Height"]);
            byte[] src = (byte[])tex["image data"];
            var sd = (Dictionary<string, object>)tex["m_StreamData"];
            var spath = (string)sd["path"];
            int soff = 0, slen = src.Length;
            if (!string.IsNullOrEmpty(spath))
            {
                var name = spath.Substring(spath.LastIndexOf('/') + 1);
                var res = bu.Nodes.Find(x => x.Path == name || x.Path.EndsWith("/" + name));
                if (res == null) throw new InvalidDataException("texture stream " + spath + " not in bundle");
                src = res.Data; soff = (int)System.Convert.ToUInt32(sd["offset"]); slen = (int)System.Convert.ToUInt32(sd["size"]);
                if (soff < 0 || slen < 0 || (long)soff + slen > src.Length) throw new InvalidDataException("texture stream " + spath + ": " + soff + "+" + slen + " past " + src.Length);   // before handing pointers to the native decoder
            }
            int mips = Math.Max(1, System.Convert.ToInt32(tex["m_MipCount"]));
            var all = new MemoryStream();
            var pin = System.Runtime.InteropServices.GCHandle.Alloc(src, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                IntPtr basePtr = pin.AddrOfPinnedObject();
                bool crunched = fmt == ETC_RGB4Crunched || fmt == ETC2_RGBA8Crunched;
                // a Cubemap (stage reflection probes, ETC_RGB4) holds m_ImageCount faces one after the other, each with its mip chain
                int images = tex.ContainsKey("m_ImageCount") ? Math.Max(1, System.Convert.ToInt32(tex["m_ImageCount"])) : 1;
                if (crunched && images > 1) throw new InvalidDataException("crunched texture with " + images + " images");
                int block = fmt == ETC2_RGBA8 ? 16 : 8, off = soff;
                for (int img = 0; img < images; img++)
                for (int i = 0; i < mips; i++)
                {
                    int x = Math.Max(1, w >> i), y = Math.Max(1, h >> i);
                    var lvl = new byte[x * y * 4];
                    int ok;
                    if (crunched) ok = sifas_crunch_decode(new IntPtr(basePtr.ToInt64() + soff), (uint)slen, i, fmt, x, y, lvl);
                    else
                    {
                        int n = ((x + 3) / 4) * ((y + 3) / 4) * block;
                        if (off + n > soff + slen) throw new InvalidDataException("ETC mip " + i + " of " + w + "x" + h + ": data too short");
                        ok = sifas_etc_decode(fmt, new IntPtr(basePtr.ToInt64() + off), x, y, lvl); off += n;
                    }
                    if (ok == 0) throw new InvalidDataException("ETC format " + fmt + " mip " + i + " of " + w + "x" + h + ": decode failed");
                    all.Write(lvl, 0, lvl.Length);
                }
            }
            finally { pin.Free(); }
            var rgba = all.ToArray();
            tex["m_TextureFormat"] = RGBA32;
            tex["m_CompleteImageSize"] = rgba.Length / (tex.ContainsKey("m_ImageCount") ? Math.Max(1, System.Convert.ToInt32(tex["m_ImageCount"])) : 1);   // per face
            tex["image data"] = rgba;
            sd["offset"] = 0u; sd["size"] = 0u; sd["path"] = "";
            o.NewData = TypeTree.Write(o.Type.Root, tex);
            return true;
        }

        // ---- Shader: retarget.gles3_to_glcore ----
        const int GLES3 = 9, GLCORE = 15;
        static int ProgType(int t) { return t == 4 ? 7 : (t == 3 || t == 2) ? 8 : t; }   // GLES3 -> GLCore41, GLES31(AEP) -> GLCore43

        static void PatchShaderObject(SerializedFile sf, ObjectInfo o, ConvertStats stats)
        {
            if (o.Type.Root == null) throw new NotSupportedException("Shader without type tree");
            var t = (Dictionary<string, object>)TypeTree.Read(o.Type.Root, sf.ObjectData(o), sf.BigEndian);
            if (Gles3ToGlCore(t)) { o.NewData = TypeTree.Write(o.Type.Root, t); stats.Shaders++; }
        }

        static List<object> L(object o) { return (List<object>)o; }
        static int I(object o) { return System.Convert.ToInt32(o); }

        public static bool Gles3ToGlCore(Dictionary<string, object> t)
        {
            var platforms = L(t["platforms"]);
            bool has = false;
            foreach (var p in platforms) if (I(p) == GLES3) has = true;
            if (!has) return false;
            var blob = (byte[])t["compressedBlob"];
            var offsets = L(t["offsets"]); var clens = L(t["compressedLengths"]); var dlens = L(t["decompressedLengths"]);
            var newBlob = new MemoryStream();
            var nOff = new List<object>(); var nC = new List<object>(); var nD = new List<object>();
            for (int i = 0; i < platforms.Count; i++)
            {
                var raw = Lz4.Decode(blob, I(offsets[i]), I(clens[i]), I(dlens[i]));
                if (I(platforms[i]) == GLES3)
                {
                    int count = BitConverter.ToInt32(raw, 0);
                    var subs = new List<byte[]>();
                    for (int k = 0; k < count; k++)
                    {
                        int so = BitConverter.ToInt32(raw, 4 + 8 * k), sl = BitConverter.ToInt32(raw, 8 + 8 * k);
                        var sub = new byte[sl]; Buffer.BlockCopy(raw, so, sub, 0, sl);
                        subs.Add(PatchSubprogram(sub));
                    }
                    var w = new LeWriter();
                    w.U32((uint)count);
                    int pos = 4 + 8 * count, body = 0;
                    foreach (var s in subs) { w.U32((uint)(pos + body)); w.U32((uint)s.Length); body += s.Length; }
                    foreach (var s in subs) w.Bytes(s);
                    raw = w.ToArray();
                }
                var comp = Lz4.Encode(raw, 0, raw.Length);
                nOff.Add((uint)newBlob.Length); nC.Add((uint)comp.Length); nD.Add((uint)raw.Length);
                newBlob.Write(comp, 0, comp.Length);
            }
            var np = new List<object>();
            foreach (var p in platforms) np.Add(I(p) == GLES3 ? (uint)GLCORE : System.Convert.ToUInt32(p));
            t["platforms"] = np; t["offsets"] = nOff; t["compressedLengths"] = nC; t["decompressedLengths"] = nD;
            t["compressedBlob"] = newBlob.ToArray();
            var parsed = (Dictionary<string, object>)t["m_ParsedForm"];
            foreach (Dictionary<string, object> ss in L(parsed["m_SubShaders"]))
                foreach (Dictionary<string, object> ps in L(ss["m_Passes"]))
                    foreach (var k in new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain" })
                    {
                        object prog;
                        if (!ps.TryGetValue(k, out prog)) continue;
                        foreach (Dictionary<string, object> sp in L(((Dictionary<string, object>)prog)["m_SubPrograms"]))
                            sp["m_GpuProgramType"] = ProgType(I(sp["m_GpuProgramType"]));
                    }
            return true;
        }

        static readonly byte[] V300 = Encoding.ASCII.GetBytes("#version 300 es"), V410 = Encoding.ASCII.GetBytes("#version 410"),
            V430 = Encoding.ASCII.GetBytes("#version 430"), V31 = Encoding.ASCII.GetBytes("#version 31");

        /// <summary>retarget._patch_subprogram: one serialized GPU program (2018.4 layout).</summary>
        public static byte[] PatchSubprogram(byte[] sub)
        {
            int version = BitConverter.ToInt32(sub, 0), ptype = BitConverter.ToInt32(sub, 4);
            int p = 8 + 12;
            if (version >= 201608170) p += 4;
            int n = BitConverter.ToInt32(sub, p); p += 4;
            for (int i = 0; i < n; i++) { int ln = BitConverter.ToInt32(sub, p); p += 4 + ln; p += (4 - p % 4) % 4; }
            var head = new byte[p]; Buffer.BlockCopy(sub, 0, head, 0, p);
            var pt = BitConverter.GetBytes(ProgType(ptype)); Buffer.BlockCopy(pt, 0, head, 4, 4);
            int clen = BitConverter.ToInt32(sub, p);
            var code = new byte[clen]; Buffer.BlockCopy(sub, p + 4, code, 0, clen);
            int restStart = p + 4 + clen; restStart += (4 - restStart % 4) % 4;
            var nc = ReplaceVersions(code);
            var w = new LeWriter();
            w.Bytes(head); w.U32((uint)nc.Length); w.Bytes(nc); w.Align();
            if (restStart < sub.Length) w.Bytes(sub, restStart, sub.Length - restStart);
            return w.ToArray();
        }

        /// <summary>re.sub("#version 300 es" -> "#version 410"), re.sub("#version 31\d es" -> "#version 430").</summary>
        static byte[] ReplaceVersions(byte[] code)
        {
            var o = new MemoryStream(code.Length);
            int i = 0;
            while (i < code.Length)
            {
                if (Match(code, i, V300)) { o.Write(V410, 0, V410.Length); i += V300.Length; continue; }
                // "#version 31" digit " es"
                if (i + 15 <= code.Length && Match(code, i, V31) && code[i + 11] >= '0' && code[i + 11] <= '9'
                    && code[i + 12] == ' ' && code[i + 13] == 'e' && code[i + 14] == 's')
                { o.Write(V430, 0, V430.Length); i += 15; continue; }
                o.WriteByte(code[i]); i++;
            }
            return o.ToArray();
        }

        static bool Match(byte[] b, int at, byte[] pat)
        {
            if (at + pat.Length > b.Length) return false;
            for (int k = 0; k < pat.Length; k++) if (b[at + k] != pat[k]) return false;
            return true;
        }
    }
}
