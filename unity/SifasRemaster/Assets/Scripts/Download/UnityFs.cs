// UnityFS asset bundle container (format 6, Unity 2018.4): read (LZMA / LZ4 blocks), write (LZ4 blocks of 128 KiB, or one LZMA block).
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace SifasDownload
{
    public class BundleNode
    {
        public string Path;
        public uint Flags;          // 4 = SerializedFile
        public byte[] Data;
        public override string ToString() { return Path + " (" + Data.Length + " bytes, flags " + Flags + ")"; }
    }

    public class UnityFsBundle
    {
        public string Signature = "UnityFS";
        public uint FormatVersion = 6;
        public string PlayerVersion = "5.x.x";
        public string EngineRevision = "2018.4.23f1";
        public uint SourceFlags;
        public readonly List<int> SourceBlockCompression = new List<int>();   // census / tests
        public readonly List<BundleNode> Nodes = new List<BundleNode>();

        public static UnityFsBundle Read(byte[] b)
        {
            var r = new BeReader(b);
            var bu = new UnityFsBundle();
            bu.Signature = r.CString();
            if (bu.Signature != "UnityFS") throw new InvalidDataException("not a UnityFS bundle: " + bu.Signature);
            bu.FormatVersion = r.U32();
            bu.PlayerVersion = r.CString();
            bu.EngineRevision = r.CString();
            r.I64();   // total size
            int cInfo = (int)r.U32(), uInfo = (int)r.U32();
            uint flags = r.U32();
            bu.SourceFlags = flags;
            if (bu.FormatVersion >= 7) r.Pos = (r.Pos + 15) & ~15;
            int infoPos = (flags & 0x80) != 0 ? b.Length - cInfo : r.Pos;
            var info = Decompress(b, infoPos, cInfo, uInfo, (int)(flags & 0x3f));
            int dataPos = (flags & 0x80) != 0 ? r.Pos : infoPos + cInfo;
            if ((flags & 0x200) != 0) dataPos = (dataPos + 15) & ~15;

            var ir = new BeReader(info);
            ir.Pos = 16;
            int nb = ir.I32();
            var blocks = new List<int[]>();
            long total = 0;
            for (int i = 0; i < nb; i++) { int us = (int)ir.U32(), cs = (int)ir.U32(), fl = ir.U16(); blocks.Add(new[] { us, cs, fl }); total += us; bu.SourceBlockCompression.Add(fl & 0x3f); }
            var data = new byte[total];
            int dp = 0, sp = dataPos;
            foreach (var bl in blocks)
            {
                var chunk = Decompress(b, sp, bl[1], bl[0], bl[2] & 0x3f);
                Buffer.BlockCopy(chunk, 0, data, dp, chunk.Length);
                dp += bl[0]; sp += bl[1];
            }
            int nn = ir.I32();
            for (int i = 0; i < nn; i++)
            {
                long off = ir.I64(), sz = ir.I64();
                uint fl = ir.U32();
                var path = ir.CString();
                var nd = new byte[sz];
                Buffer.BlockCopy(data, (int)off, nd, 0, (int)sz);
                bu.Nodes.Add(new BundleNode { Path = path, Flags = fl, Data = nd });
            }
            return bu;
        }

        static byte[] Decompress(byte[] b, int pos, int csize, int usize, int comp)
        {
            switch (comp)
            {
                case 0: { var o = new byte[usize]; Buffer.BlockCopy(b, pos, o, 0, usize); return o; }
                case 1: return Lzma.Decode(b, pos, csize, usize);
                case 2: case 3: return Lz4.Decode(b, pos, csize, usize);
                default: throw new NotSupportedException("UnityFS compression " + comp);
            }
        }

        public const int ChunkSize = 0x20000;

        /// <summary>Writes the bundle: data in LZ4 blocks of 128 KiB (stored when LZ4 does not help), LZ4 block table after the header.
        /// CUSTOM lzma: one LZMA block for all data and an LZMA block table (the layout of Unity's and UnityPy's LZMA bundles):
        /// about a third smaller on disk, slower to load (Unity decompresses an LZMA bundle whole).</summary>
        public byte[] Write(bool compress = true, bool lzma = false)
        {
            if (!compress) return WriteStored();
            var data = new MemoryStream();
            var nodeOffsets = new List<long>();
            foreach (var n in Nodes) { nodeOffsets.Add(data.Length); data.Write(n.Data, 0, n.Data.Length); }
            var all = data.ToArray();
            bool lz = compress && lzma;

            var blockData = new MemoryStream();
            var blocks = new List<int[]>();
            if (lz && all.Length > 0)
            {
                var c = Lzma.Encode(all, 0, all.Length);
                if (c.Length < all.Length) { blockData.Write(c, 0, c.Length); blocks.Add(new[] { all.Length, c.Length, 1 }); }
                else { blockData.Write(all, 0, all.Length); blocks.Add(new[] { all.Length, all.Length, 0 }); }
            }
            else for (int p = 0; p < all.Length || (p == 0 && all.Length == 0); p += ChunkSize)
            {
                int n = Math.Min(ChunkSize, all.Length - p);
                if (n <= 0) break;
                byte[] c = compress ? Lz4.Encode(all, p, n) : null;
                if (c != null && c.Length < n) { blockData.Write(c, 0, c.Length); blocks.Add(new[] { n, c.Length, 2 }); }
                else { blockData.Write(all, p, n); blocks.Add(new[] { n, n, 0 }); }
            }

            var iw = new BeWriter();
            iw.Bytes(new byte[16]);
            iw.I32(blocks.Count);
            foreach (var bl in blocks) { iw.U32((uint)bl[0]); iw.U32((uint)bl[1]); iw.U16((ushort)bl[2]); }
            iw.I32(Nodes.Count);
            for (int i = 0; i < Nodes.Count; i++) { iw.I64(nodeOffsets[i]); iw.I64(Nodes[i].Data.Length); iw.U32(Nodes[i].Flags); iw.CString(Nodes[i].Path); }
            var info = iw.ToArray();
            var cinfo = !compress ? info : lz ? Lzma.Encode(info, 0, info.Length) : Lz4.Encode(info, 0, info.Length);
            uint infoComp = !compress ? 0u : lz ? 1u : 2u;

            var hw = new BeWriter();
            hw.CString(Signature); hw.U32(FormatVersion); hw.CString(PlayerVersion); hw.CString(EngineRevision);
            long headerLen = hw.Length + 8 + 4 + 4 + 4;
            long total = headerLen + cinfo.Length + blockData.Length;
            hw.I64(total); hw.U32((uint)cinfo.Length); hw.U32((uint)info.Length); hw.U32(0x40 | infoComp);
            hw.Bytes(cinfo);
            var bd = blockData.ToArray();
            hw.Bytes(bd);
            return hw.ToArray();
        }

        /// <summary>Write(false), byte for byte, with one allocation of the bundle's size: header and block table first, then the
        /// node data copied straight in (D3DTextures loads decoded bundles of 30+ MB; the stream path made about five full copies).</summary>
        byte[] WriteStored()
        {
            long all = 0;
            var nodeOffsets = new List<long>();
            foreach (var n in Nodes) { nodeOffsets.Add(all); all += n.Data.Length; }
            var iw = new BeWriter();
            iw.Bytes(new byte[16]);
            int nb = (int)((all + ChunkSize - 1) / ChunkSize);
            iw.I32(nb);
            for (long p = 0; p < all; p += ChunkSize) { uint n = (uint)Math.Min(ChunkSize, all - p); iw.U32(n); iw.U32(n); iw.U16(0); }
            iw.I32(Nodes.Count);
            for (int i = 0; i < Nodes.Count; i++) { iw.I64(nodeOffsets[i]); iw.I64(Nodes[i].Data.Length); iw.U32(Nodes[i].Flags); iw.CString(Nodes[i].Path); }
            var info = iw.ToArray();
            var hw = new BeWriter();
            hw.CString(Signature); hw.U32(FormatVersion); hw.CString(PlayerVersion); hw.CString(EngineRevision);
            long headerLen = hw.Length + 8 + 4 + 4 + 4;
            hw.I64(headerLen + info.Length + all); hw.U32((uint)info.Length); hw.U32((uint)info.Length); hw.U32(0x40);
            hw.Bytes(info);
            var head = hw.ToArray();
            var o = new byte[head.Length + all];
            Buffer.BlockCopy(head, 0, o, 0, head.Length);
            long q = head.Length;
            foreach (var n in Nodes) { Buffer.BlockCopy(n.Data, 0, o, (int)q, n.Data.Length); q += n.Data.Length; }
            return o;
        }
    }

    // ---- big/little endian helpers ----
    public class BeReader
    {
        public readonly byte[] B; public int Pos;
        public BeReader(byte[] b, int pos = 0) { B = b; Pos = pos; }
        public byte U8() { return B[Pos++]; }
        public ushort U16() { Pos += 2; return (ushort)((B[Pos - 2] << 8) | B[Pos - 1]); }
        public uint U32() { Pos += 4; return (uint)((B[Pos - 4] << 24) | (B[Pos - 3] << 16) | (B[Pos - 2] << 8) | B[Pos - 1]); }
        public int I32() { return (int)U32(); }
        public long I64() { long hi = U32(); long lo = U32(); return (hi << 32) | lo; }
        public string CString() { int s = Pos; while (B[Pos] != 0) Pos++; Pos++; return Encoding.UTF8.GetString(B, s, Pos - 1 - s); }
    }

    public class BeWriter
    {
        readonly MemoryStream m = new MemoryStream();
        public long Length { get { return m.Length; } }
        public void U8(byte v) { m.WriteByte(v); }
        public void U16(ushort v) { m.WriteByte((byte)(v >> 8)); m.WriteByte((byte)v); }
        public void U32(uint v) { m.WriteByte((byte)(v >> 24)); m.WriteByte((byte)(v >> 16)); m.WriteByte((byte)(v >> 8)); m.WriteByte((byte)v); }
        public void I32(int v) { U32((uint)v); }
        public void I64(long v) { U32((uint)(v >> 32)); U32((uint)v); }
        public void Bytes(byte[] b) { m.Write(b, 0, b.Length); }
        public void CString(string s) { Bytes(Encoding.UTF8.GetBytes(s)); m.WriteByte(0); }
        public byte[] ToArray() { return m.ToArray(); }
    }
}
