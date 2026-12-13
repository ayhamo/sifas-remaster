// ASTC LDR decoder (any 2D block size), output RGBA32 in storage order (row 0 = first block row, like Unity's raw data).
// Follows the ASTC specification (Khronos Data Format spec, ASTC chapter): block mode, partitions (hash), integer
// sequence encoding (trits/quints), color endpoint unquantization and modes 0..15 (LDR), weight unquantization and
// bilinear infill, dual plane. The 16-bit-to-8-bit step uses texture2ddecoder's rounding (what UnityPy decodes with) so
// pixels match it exactly: c16 = (e0*(64-w) + e1*w + 32) >> 6 with e = v<<8|v, then (c16*255 + 32768) / 65536.
// HDR endpoint modes (2, 3, 7, 11, 14, 15) and error blocks give magenta (255, 0, 255, 255), as texture2ddecoder does for
// error blocks; HDR does not occur in the SIFAS library (only ASTC_RGBA_6x6).
using System;

namespace SifasDownload
{
    public static class Astc
    {
        /// <summary>Unity TextureFormat -> ASTC block size (w, h), or null when not ASTC.</summary>
        public static int[] BlockSize(int unityFormat)
        {
            int[] dims = { 4, 5, 6, 8, 10, 12 };
            if (unityFormat >= 48 && unityFormat <= 59) { int d = dims[(unityFormat - 48) % 6]; return new[] { d, d }; }   // ASTC_RGB_*, ASTC_RGBA_*
            if (unityFormat >= 66 && unityFormat <= 71) { int d = dims[unityFormat - 66]; return new[] { d, d }; }       // ASTC_HDR_* (2019+)
            return null;
        }

        public static byte[] Decode(byte[] data, int offset, int width, int height, int bw, int bh)
        {
            var img = new byte[width * height * 4];
            int bx = (width + bw - 1) / bw, by = (height + bh - 1) / bh;
            var buf = new uint[bw * bh];
            var blk = new Block();
            int p = offset;
            for (int y = 0; y < by; y++)
                for (int x = 0; x < bx; x++, p += 16)
                {
                    DecodeBlock(data, p, bw, bh, buf, blk);
                    for (int j = 0; j < bh; j++)
                    {
                        int py = y * bh + j;
                        if (py >= height) break;
                        for (int i = 0; i < bw; i++)
                        {
                            int px = x * bw + i;
                            if (px >= width) break;
                            uint c = buf[j * bw + i];
                            int o = (py * width + px) * 4;
                            img[o] = (byte)c; img[o + 1] = (byte)(c >> 8); img[o + 2] = (byte)(c >> 16); img[o + 3] = (byte)(c >> 24);
                        }
                    }
                }
            return img;
        }

        static uint Rgba(int r, int g, int b, int a) { return (uint)(r | (g << 8) | (b << 16) | (a << 24)); }
        const uint Magenta = 0xFFFF00FF;

        class Block
        {
            public int gw, gh, parts, dual, planeSel, weightRange, weightNum, cemRange, evNum;
            public readonly int[] cem = new int[4];
            public readonly int[,] ep = new int[4, 8];
            public readonly int[,] w = new int[144, 2];
            public readonly int[] part = new int[144];
            public bool error;
        }

        // ---- bit helpers (LSB-first in the 128-bit block) ----
        static int Bits(byte[] b, int o, int bit, int len)
        {
            if (len <= 0) return 0;
            ulong v = 0;
            for (int i = 0; i < len; i++)
            {
                int k = bit + i;
                if (k < 0 || k >= 128) continue;
                v |= (ulong)((b[o + (k >> 3)] >> (k & 7)) & 1) << i;
            }
            return (int)v;
        }
        static ulong Bits64(byte[] b, int o, int bit, int len)
        {
            ulong v = 0;
            for (int i = 0; i < len; i++)
            {
                int k = bit + i;
                if (k < 0 || k >= 128) continue;
                v |= (ulong)((b[o + (k >> 3)] >> (k & 7)) & 1) << i;
            }
            return v;
        }
        static ulong Reverse(ulong v, int n) { ulong r = 0; for (int i = 0; i < n; i++) r |= ((v >> i) & 1) << (n - 1 - i); return r; }

        // quantization ranges: (trits/quints marker, bits). Weight ranges indexed by the 4-bit range field (spec table).
        static readonly int[] WeightA = { 0, 0, 0, 3, 0, 5, 3, 0, 0, 0, 5, 3, 0, 5, 3, 0 };
        static readonly int[] WeightB = { 0, 0, 1, 0, 2, 0, 1, 3, 0, 0, 1, 2, 4, 2, 3, 5 };
        // color endpoint ranges from 255 down to 5 (choose the largest that fits)
        static readonly int[] CemA = { 0, 3, 5, 0, 3, 5, 0, 3, 5, 0, 3, 5, 0, 3, 5, 0, 3, 0, 0 };
        static readonly int[] CemB = { 8, 6, 5, 7, 5, 4, 6, 4, 3, 5, 3, 2, 4, 2, 1, 3, 1, 2, 1 };

        static int IseBits(int a, int b, int count)
        {
            if (a == 3) return count * b + (count * 8 + 4) / 5;
            if (a == 5) return count * b + (count * 7 + 2) / 3;
            return count * b;
        }

        static void DecodeBlock(byte[] d, int o, int bw, int bh, uint[] outp, Block k)
        {
            int n = bw * bh;
            // void extent
            if ((d[o] & 0xFF) == 0xFC && (d[o + 1] & 1) == 1)
            {
                uint c;
                if ((d[o + 1] & 2) != 0) c = Rgba(F16ToU8(d, o + 8), F16ToU8(d, o + 10), F16ToU8(d, o + 12), F16ToU8(d, o + 14));
                else c = Rgba(d[o + 9], d[o + 11], d[o + 13], d[o + 15]);   // top byte of each UNORM16
                for (int i = 0; i < n; i++) outp[i] = c;
                return;
            }
            if (((d[o] & 0xC3) == 0xC0 && (d[o + 1] & 1) == 1) || (d[o] & 0xF) == 0) { Fill(outp, n, Magenta); return; }
            k.error = false;
            BlockMode(d, o, k);
            if (k.error || k.weightNum > 64 || k.gw > bw || k.gh > bh) { Fill(outp, n, Magenta); return; }
            Endpoints(d, o, k);
            if (k.error) { Fill(outp, n, Magenta); return; }
            Weights(d, o, bw, bh, k);
            if (k.parts > 1) Partition(d, o, bw, bh, k);
            int[] ps = { 0, 0, 0, 0 };
            if (k.dual != 0) ps[k.planeSel] = 1;
            for (int i = 0; i < n; i++)
            {
                int p = k.parts > 1 ? k.part[i] : 0;
                int r = Sel(k.ep[p, 0], k.ep[p, 4], k.w[i, ps[0]]);
                int g = Sel(k.ep[p, 1], k.ep[p, 5], k.w[i, ps[1]]);
                int b = Sel(k.ep[p, 2], k.ep[p, 6], k.w[i, ps[2]]);
                int a = Sel(k.ep[p, 3], k.ep[p, 7], k.w[i, ps[3]]);
                outp[i] = Rgba(r, g, b, a);
            }
        }

        static void Fill(uint[] o, int n, uint c) { for (int i = 0; i < n; i++) o[i] = c; }

        static int Sel(int v0, int v1, int w)
        {
            int c = ((v0 << 8 | v0) * (64 - w) + (v1 << 8 | v1) * w + 32) >> 6;
            return (c * 255 + 32768) / 65536;
        }

        static int F16ToU8(byte[] d, int p)
        {
            int h = d[p] | (d[p + 1] << 8);
            int e = (h >> 10) & 0x1F, m = h & 0x3FF;
            float f;
            if (e == 0) f = m * (1f / 16777216f);
            else if (e == 31) return (h & 0x8000) != 0 ? 0 : 255;   // inf/nan: clamp like roundf(f*255) on inf
            else f = (float)((1 + m / 1024.0) * Math.Pow(2, e - 15));
            if ((h & 0x8000) != 0) f = -f;
            float c = (float)Math.Round(f * 255f, MidpointRounding.AwayFromZero);
            return c < 0 ? 0 : c > 255 ? 255 : (int)c;
        }

        // ---- block mode: weight grid size, weight range, dual plane, partitions, CEMs, endpoint range ----
        static void BlockMode(byte[] d, int o, Block k)
        {
            int b0 = d[o], b1 = d[o + 1];
            int u16 = b0 | (b1 << 8);
            k.dual = (b1 & 4) != 0 ? 1 : 0;
            k.weightRange = ((b0 >> 4) & 1) | ((b1 << 2) & 8);
            if ((b0 & 3) != 0)
            {
                k.weightRange |= (b0 << 1) & 6;
                switch (b0 & 0xC)
                {
                    case 0: k.gw = ((u16 >> 7) & 3) + 4; k.gh = ((b0 >> 5) & 3) + 2; break;
                    case 4: k.gw = ((u16 >> 7) & 3) + 8; k.gh = ((b0 >> 5) & 3) + 2; break;
                    case 8: k.gw = ((b0 >> 5) & 3) + 2; k.gh = ((u16 >> 7) & 3) + 8; break;
                    default:
                        if ((b1 & 1) != 0) { k.gw = ((b0 >> 7) & 1) + 2; k.gh = ((b0 >> 5) & 3) + 2; }
                        else { k.gw = ((b0 >> 5) & 3) + 2; k.gh = ((b0 >> 7) & 1) + 6; }
                        break;
                }
            }
            else
            {
                k.weightRange |= (b0 >> 1) & 6;
                switch (u16 & 0x180)
                {
                    case 0: k.gw = 12; k.gh = ((b0 >> 5) & 3) + 2; break;
                    case 0x80: k.gw = ((b0 >> 5) & 3) + 2; k.gh = 12; break;
                    case 0x100: k.gw = ((b0 >> 5) & 3) + 6; k.gh = ((b1 >> 1) & 3) + 6; k.dual = 0; k.weightRange &= 7; break;
                    default: k.gw = (b0 & 0x20) != 0 ? 10 : 6; k.gh = (b0 & 0x20) != 0 ? 6 : 10; break;
                }
            }
            k.parts = ((b1 >> 3) & 3) + 1;
            k.weightNum = k.gw * k.gh * (k.dual + 1);
            int weightBits = IseBits(WeightA[k.weightRange], WeightB[k.weightRange], k.weightNum);
            if (weightBits < 24 || weightBits > 96 || (k.parts == 4 && k.dual != 0)) { k.error = true; return; }
            int configBits, cemBase = 0;
            if (k.parts == 1) { k.cem[0] = (Bits(d, o, 13, 4)); configBits = 17; }
            else
            {
                cemBase = Bits(d, o, 23, 2);
                if (cemBase == 0)
                {
                    int c = Bits(d, o, 25, 4);
                    for (int i = 0; i < k.parts; i++) k.cem[i] = c;
                    configBits = 29;
                }
                else
                {
                    // class bits (C) follow the base, then mode bits (M); extra bits sit just below the weights
                    int extra = 3 * k.parts - 4;
                    int bitsAvail = 4;   // bits 25..28
                    ulong cemBits = (ulong)(uint)Bits(d, o, 25, bitsAvail) | ((ulong)(uint)Bits(d, o, 128 - weightBits - extra, extra) << bitsAvail);
                    for (int i = 0; i < k.parts; i++)
                    {
                        int cbit = (int)((cemBits >> i) & 1);
                        int m = (int)((cemBits >> (k.parts + 2 * i)) & 3);
                        k.cem[i] = ((cemBase - 1 + cbit) << 2) | m;
                    }
                    configBits = 25 + k.parts * 3;
                }
            }
            if (k.dual != 0)
            {
                configBits += 2;
                int extra = (k.parts > 1 && cemBase != 0) ? 3 * k.parts - 4 : 0;
                k.planeSel = Bits(d, o, 128 - weightBits - extra - 2, 2);
            }
            int remain = 128 - configBits - weightBits;
            k.evNum = 0;
            for (int i = 0; i < k.parts; i++) k.evNum += ((k.cem[i] >> 2) + 1) * 2;
            if (k.evNum > 18) { k.error = true; return; }
            k.cemRange = -1;
            for (int i = 0; i < CemA.Length; i++)
                if (IseBits(CemA[i], CemB[i], k.evNum) <= remain) { k.cemRange = i; break; }
            if (k.cemRange < 0) k.error = true;
        }

        // ---- integer sequence decoding ----
        static readonly int[][] TritDecode = BuildTrits();
        static readonly int[][] QuintDecode = BuildQuints();

        static int[][] BuildTrits()
        {
            var t = new int[256][];
            for (int T = 0; T < 256; T++)
            {
                int c, t4, t3, t2, t1, t0;
                if (((T >> 2) & 7) == 7) { c = ((T >> 5) & 7) << 2 | (T & 3); t4 = 2; t3 = 2; }
                else
                {
                    c = T & 0x1F;
                    if (((T >> 5) & 3) == 3) { t4 = 2; t3 = (T >> 7) & 1; }
                    else { t4 = (T >> 7) & 1; t3 = (T >> 5) & 3; }
                }
                if ((c & 3) == 3) { t2 = 2; t1 = (c >> 4) & 1; t0 = ((c >> 3) & 1) << 1 | ((c >> 2) & 1 & ~((c >> 3) & 1)); }
                else if (((c >> 2) & 3) == 3) { t2 = 2; t1 = 2; t0 = c & 3; }
                else { t2 = (c >> 4) & 1; t1 = (c >> 2) & 3; t0 = (c & 2) | ((c & 1) & ~((c >> 1) & 1)); }
                t[T] = new[] { t0, t1, t2, t3, t4 };
            }
            return t;
        }

        static int[][] BuildQuints()
        {
            var q = new int[128][];
            for (int Q = 0; Q < 128; Q++)
            {
                int q0, q1, q2, c;
                if (((Q >> 1) & 3) == 3 && ((Q >> 5) & 3) == 0)
                {
                    q2 = ((Q & 1) << 2) | ((((Q >> 4) & 1) & ~(Q & 1)) << 1) | (((Q >> 3) & 1) & ~(Q & 1));
                    q1 = 4; q0 = 4;
                }
                else
                {
                    if (((Q >> 1) & 3) == 3) { q2 = 4; c = (((Q >> 3) & 3) << 3) | ((~(Q >> 5) & 3) << 1) | (Q & 1); }
                    else { q2 = (Q >> 5) & 3; c = Q & 0x1F; }
                    if ((c & 7) == 5) { q1 = 4; q0 = (c >> 3) & 3; }
                    else { q1 = (c >> 3) & 3; q0 = c & 7; }
                }
                q[Q] = new[] { q0, q1, q2 };
            }
            return q;
        }

        /// <summary>Decodes count values (bits, trit/quint) starting at bit; reverse = read the weight area (bit-reversed from the top).</summary>
        static void Ise(byte[] d, int o, int bit, int a, int b, int count, bool reverse, int[] vbits, int[] vtq)
        {
            // Read the whole sequence as a bit stream (reversed stream for weights), then decode.
            int total = IseBits(a, b, count);
            ulong lo, hi;
            Func<int, int, int> get;
            if (!reverse)
                get = (pos, len) => Bits(d, o, bit + pos, Math.Min(len, total - pos));   // bits past the sequence end read as 0
            else
            {
                // weights: block bits 127 downward form the stream
                lo = Reverse(Bits64(d, o, 64, 64), 64); hi = Reverse(Bits64(d, o, 0, 64), 64);
                ulong rlo = lo, rhi = hi;
                get = (pos, len) =>
                {
                    int v = 0;
                    for (int i = 0; i < len; i++)
                    {
                        int k = pos + i;
                        if (k >= 128 || k >= total) continue;
                        ulong w = k < 64 ? rlo : rhi;
                        v |= (int)((w >> (k & 63)) & 1) << i;
                    }
                    return v;
                };
            }
            int nidx = 0;
            if (a == 3)
            {
                int pos = 0;
                for (int blk = 0; nidx < count; blk++)
                {
                    int[] m = new int[5]; int T = 0;
                    int[] tb = { 2, 2, 1, 2, 1 }; int tshift = 0;
                    for (int j = 0; j < 5; j++)
                    {
                        m[j] = get(pos, b); pos += b;
                        int t = get(pos, tb[j]); pos += tb[j];
                        T |= t << tshift; tshift += tb[j];
                    }
                    var tr = TritDecode[T];
                    for (int j = 0; j < 5 && nidx < count; j++, nidx++) { vbits[nidx] = m[j]; vtq[nidx] = tr[j]; }
                }
            }
            else if (a == 5)
            {
                int pos = 0;
                int[] qb = { 3, 2, 2 };
                for (int blk = 0; nidx < count; blk++)
                {
                    int[] m = new int[3]; int Q = 0, qs = 0;
                    for (int j = 0; j < 3; j++)
                    {
                        m[j] = get(pos, b); pos += b;
                        int q = get(pos, qb[j]); pos += qb[j];
                        Q |= q << qs; qs += qb[j];
                    }
                    var qd = QuintDecode[Q];
                    for (int j = 0; j < 3 && nidx < count; j++, nidx++) { vbits[nidx] = m[j]; vtq[nidx] = qd[j]; }
                }
            }
            else
                for (int pos = 0; nidx < count; nidx++, pos += b) { vbits[nidx] = get(pos, b); vtq[nidx] = 0; }
        }

        // ---- color endpoints ----
        static void Endpoints(byte[] d, int o, Block k)
        {
            int a = CemA[k.cemRange], b = CemB[k.cemRange];
            var bits = new int[32]; var tq = new int[32]; var ev = new int[32];
            Ise(d, o, k.parts == 1 ? 17 : 29, a, b, k.evNum, false, bits, tq);
            for (int i = 0; i < k.evNum; i++) ev[i] = UnquantColor(a, b, bits[i], tq[i]);
            int vi = 0;
            for (int p = 0; p < k.parts; p++)
            {
                int[] v = new int[8];
                int cnt = ((k.cem[p] >> 2) + 1) * 2;
                for (int i = 0; i < cnt; i++) v[i] = ev[vi + i];
                vi += cnt;
                if (!EndpointMode(k.cem[p], v, k, p)) { k.error = true; return; }
            }
        }

        static int UnquantColor(int a, int b, int bits, int tq)
        {
            if (a == 0)
            {
                // bit replication to 8 bits
                int v = bits, n = b, r = 0, have = 0;
                while (have < 8) { r = (r << n) | v; have += n; }
                return r >> (have - 8);
            }
            int A = (bits & 1) != 0 ? 0x1FF : 0, x = bits >> 1, B = 0, C;
            if (a == 3)
            {
                C = new[] { 0, 204, 93, 44, 22, 11, 5 }[b];
                switch (b)
                {
                    case 1: B = 0; break;
                    case 2: B = 0x116 * x; break;            // b000b0bb0 with b = x (1 bit)
                    case 3: B = (x << 7) | (x << 2) | x; break;
                    case 4: B = (x << 6) | x; break;
                    case 5: B = (x << 5) | (x >> 2); break;
                    case 6: B = (x << 4) | (x >> 4); break;
                }
            }
            else
            {
                C = new[] { 0, 113, 54, 26, 13, 6 }[b];
                switch (b)
                {
                    case 1: B = 0; break;
                    case 2: B = 0x10C * x; break;
                    case 3: B = (x << 7) | (x << 1) | (x >> 1); break;
                    case 4: B = (x << 6) | (x >> 1); break;
                    case 5: B = (x << 5) | (x >> 3); break;
                }
            }
            int T = tq * C + B;
            T ^= A;
            return (A & 0x80) | (T >> 2);
        }

        static int Clamp(int x) { return x < 0 ? 0 : x > 255 ? 255 : x; }
        static void BitTransferSigned(ref int a, ref int b) { b = (b >> 1) | (a & 0x80); a = (a >> 1) & 0x3F; if ((a & 0x20) != 0) a -= 0x40; }

        static void Set(Block k, int p, int r0, int g0, int b0, int a0, int r1, int g1, int b1, int a1)
        { k.ep[p, 0] = r0; k.ep[p, 1] = g0; k.ep[p, 2] = b0; k.ep[p, 3] = a0; k.ep[p, 4] = r1; k.ep[p, 5] = g1; k.ep[p, 6] = b1; k.ep[p, 7] = a1; }
        static void SetClamp(Block k, int p, int r0, int g0, int b0, int a0, int r1, int g1, int b1, int a1)
        { Set(k, p, Clamp(r0), Clamp(g0), Clamp(b0), Clamp(a0), Clamp(r1), Clamp(g1), Clamp(b1), Clamp(a1)); }
        // blue contraction: (r+b)/2, (g+b)/2
        static void SetBlue(Block k, int p, int r0, int g0, int b0, int a0, int r1, int g1, int b1, int a1, bool clamp)
        {
            int[] x = { (r0 + b0) >> 1, (g0 + b0) >> 1, b0, a0, (r1 + b1) >> 1, (g1 + b1) >> 1, b1, a1 };
            if (clamp) for (int i = 0; i < 8; i++) x[i] = Clamp(x[i]);
            Set(k, p, x[0], x[1], x[2], x[3], x[4], x[5], x[6], x[7]);
        }

        static bool EndpointMode(int mode, int[] v, Block k, int p)
        {
            switch (mode)
            {
                case 0: Set(k, p, v[0], v[0], v[0], 255, v[1], v[1], v[1], 255); return true;
                case 1:
                    {
                        int l0 = (v[0] >> 2) | (v[1] & 0xC0), l1 = Clamp(l0 + (v[1] & 0x3F));
                        Set(k, p, l0, l0, l0, 255, l1, l1, l1, 255); return true;
                    }
                case 4: Set(k, p, v[0], v[0], v[0], v[2], v[1], v[1], v[1], v[3]); return true;
                case 5:
                    BitTransferSigned(ref v[1], ref v[0]); BitTransferSigned(ref v[3], ref v[2]);
                    v[1] += v[0];
                    SetClamp(k, p, v[0], v[0], v[0], v[2], v[1], v[1], v[1], v[2] + v[3]); return true;
                case 6: Set(k, p, v[0] * v[3] >> 8, v[1] * v[3] >> 8, v[2] * v[3] >> 8, 255, v[0], v[1], v[2], 255); return true;
                case 8:
                    if (v[0] + v[2] + v[4] <= v[1] + v[3] + v[5]) Set(k, p, v[0], v[2], v[4], 255, v[1], v[3], v[5], 255);
                    else SetBlue(k, p, v[1], v[3], v[5], 255, v[0], v[2], v[4], 255, false);
                    return true;
                case 9:
                    BitTransferSigned(ref v[1], ref v[0]); BitTransferSigned(ref v[3], ref v[2]); BitTransferSigned(ref v[5], ref v[4]);
                    if (v[1] + v[3] + v[5] >= 0) SetClamp(k, p, v[0], v[2], v[4], 255, v[0] + v[1], v[2] + v[3], v[4] + v[5], 255);
                    else SetBlue(k, p, v[0] + v[1], v[2] + v[3], v[4] + v[5], 255, v[0], v[2], v[4], 255, true);
                    return true;
                case 10: Set(k, p, v[0] * v[3] >> 8, v[1] * v[3] >> 8, v[2] * v[3] >> 8, v[4], v[0], v[1], v[2], v[5]); return true;
                case 12:
                    if (v[0] + v[2] + v[4] <= v[1] + v[3] + v[5]) Set(k, p, v[0], v[2], v[4], v[6], v[1], v[3], v[5], v[7]);
                    else SetBlue(k, p, v[1], v[3], v[5], v[7], v[0], v[2], v[4], v[6], false);
                    return true;
                case 13:
                    BitTransferSigned(ref v[1], ref v[0]); BitTransferSigned(ref v[3], ref v[2]);
                    BitTransferSigned(ref v[5], ref v[4]); BitTransferSigned(ref v[7], ref v[6]);
                    if (v[1] + v[3] + v[5] >= 0) SetClamp(k, p, v[0], v[2], v[4], v[6], v[0] + v[1], v[2] + v[3], v[4] + v[5], v[6] + v[7]);
                    else SetBlue(k, p, v[0] + v[1], v[2] + v[3], v[4] + v[5], v[6] + v[7], v[0], v[2], v[4], v[6], true);
                    return true;
                default: return false;   // HDR modes 2, 3, 7, 11, 14, 15
            }
        }

        // ---- weights: unquantize to 0..64, then infill from the weight grid to texels ----
        static void Weights(byte[] d, int o, int bw, int bh, Block k)
        {
            int a = WeightA[k.weightRange], b = WeightB[k.weightRange];
            var bits = new int[128]; var tq = new int[128]; var wv = new int[128];
            Ise(d, o, 0, a, b, k.weightNum, true, bits, tq);
            for (int i = 0; i < k.weightNum; i++)
            {
                int w;
                if (a == 0)
                {
                    int v = bits[i], r = 0, have = 0;
                    while (have < 6) { r = (r << b) | v; have += b; }
                    w = r >> (have - 6);
                }
                else if (b == 0) { wv[i] = tq[i] * (a == 3 ? 32 : 16); continue; }   // already 0..64 (no >32 step)
                else
                {
                    int A = (bits[i] & 1) != 0 ? 0x7F : 0, x = bits[i] >> 1, B = 0, C;
                    if (a == 3)
                    {
                        C = new[] { 0, 50, 23, 11 }[b];
                        if (b == 2) B = (x & 1) != 0 ? 0x45 : 0;            // b000b0bb ... (x: 1 bit)
                        else if (b == 3) B = ((bits[i] << 4) | (bits[i] >> 1)) & 0x63;    // cb000cb from the 3 bits cba
                    }
                    else
                    {
                        C = new[] { 0, 28, 13 }[b];
                        if (b == 2) B = (x & 1) != 0 ? 0x42 : 0;
                    }
                    int T = (tq[i] * C + B) ^ A;
                    w = (A & 0x20) | (T >> 2);
                }
                if (w > 32) w++;
                wv[i] = w;
            }
            int ds = (1024 + bw / 2) / (bw - 1), dt = (1024 + bh / 2) / (bh - 1);
            int pn = k.dual + 1;
            for (int t = 0, i = 0; t < bh; t++)
                for (int s = 0; s < bw; s++, i++)
                {
                    int gs = (ds * s * (k.gw - 1) + 32) >> 6, gt = (dt * t * (k.gh - 1) + 32) >> 6;
                    int fs = gs & 0xF, ft = gt & 0xF;
                    int v = (gs >> 4) + (gt >> 4) * k.gw;
                    int w11 = (fs * ft + 8) >> 4, w10 = ft - w11, w01 = fs - w11, w00 = 16 - fs - ft + w11;
                    for (int pl = 0; pl < pn; pl++)
                    {
                        int p00 = W(wv, v * pn + pl), p01 = W(wv, (v + 1) * pn + pl), p10 = W(wv, (v + k.gw) * pn + pl), p11 = W(wv, (v + k.gw + 1) * pn + pl);
                        k.w[i, pl] = (p00 * w00 + p01 * w01 + p10 * w10 + p11 * w11 + 8) >> 4;
                    }
                }
        }

        static int W(int[] wv, int i) { return i < wv.Length ? wv[i] : 0; }

        // ---- partition selection (spec hash) ----
        static void Partition(byte[] d, int o, int bw, int bh, Block k)
        {
            bool small = bw * bh < 31;
            int seed = Bits(d, o, 13, 10) | ((k.parts - 1) << 10);
            uint rnum = (uint)seed;
            rnum ^= rnum >> 15; rnum -= rnum << 17; rnum += rnum << 7; rnum += rnum << 4;
            rnum ^= rnum >> 5; rnum += rnum << 16; rnum ^= rnum >> 7; rnum ^= rnum >> 3;
            rnum ^= rnum << 6; rnum ^= rnum >> 17;
            var sd = new int[8];
            for (int i = 0; i < 8; i++) { sd[i] = (int)((rnum >> (i * 4)) & 0xF); sd[i] *= sd[i]; }
            int sh0 = (seed & 2) != 0 ? 4 : 5, sh1 = k.parts == 3 ? 6 : 5;
            for (int i = 0; i < 8; i++) sd[i] >>= ((seed & 1) != 0) == (i % 2 == 0) ? sh0 : sh1;
            for (int y = 0, i = 0; y < bh; y++)
                for (int x = 0; x < bw; x++, i++)
                {
                    int xx = small ? x << 1 : x, yy = small ? y << 1 : y;
                    int a = (sd[0] * xx + sd[1] * yy + (int)(rnum >> 14)) & 0x3F;
                    int b = (sd[2] * xx + sd[3] * yy + (int)(rnum >> 10)) & 0x3F;
                    int c = k.parts < 3 ? 0 : (sd[4] * xx + sd[5] * yy + (int)(rnum >> 6)) & 0x3F;
                    int e = k.parts < 4 ? 0 : (sd[6] * xx + sd[7] * yy + (int)(rnum >> 2)) & 0x3F;
                    k.part[i] = (a >= b && a >= c && a >= e) ? 0 : (b >= c && b >= e) ? 1 : (c >= e) ? 2 : 3;
                }
        }
    }
}
