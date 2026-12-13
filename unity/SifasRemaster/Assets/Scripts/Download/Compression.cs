// LZ4 block codec (decode + a greedy hash encoder that follows the LZ4 block end rules) and an LZMA decoder / encoder
// (UnityFS blocks with compression 1: 5-byte properties + raw LZMA stream, uncompressed size known from the block table).
using System;

namespace SifasDownload
{
    public static class Lz4
    {
        public static byte[] Decode(byte[] src, int off, int len, int outSize)
        {
            var dst = new byte[outSize];
            int ip = off, end = off + len, op = 0;
            while (ip < end)
            {
                int token = src[ip++];
                int lit = token >> 4;
                if (lit == 15) { int b; do { b = src[ip++]; lit += b; } while (b == 255); }
                Buffer.BlockCopy(src, ip, dst, op, lit); ip += lit; op += lit;
                if (ip >= end) break;
                int offset = src[ip] | (src[ip + 1] << 8); ip += 2;
                if (offset == 0 || offset > op) throw new InvalidOperationException("LZ4: bad offset");
                int ml = token & 15;
                if (ml == 15) { int b; do { b = src[ip++]; ml += b; } while (b == 255); }
                ml += 4;
                int from = op - offset;
                if (offset >= ml) { Buffer.BlockCopy(dst, from, dst, op, ml); op += ml; }
                else for (int i = 0; i < ml; i++) dst[op++] = dst[from + i];
            }
            if (op != outSize) throw new InvalidOperationException("LZ4: decoded " + op + " bytes, expected " + outSize);
            return dst;
        }

        const int HashLog = 16, MinMatch = 4, LastLiterals = 5, MfLimit = 12, MaxOffset = 65535;

        static int Hash(byte[] b, int i) { return (int)(((uint)(b[i] | (b[i + 1] << 8) | (b[i + 2] << 16) | (b[i + 3] << 24)) * 2654435761u) >> (32 - HashLog)); }

        /// <summary>LZ4 block (no size prefix), like lz4.block.compress(store_size=False). Greedy, one hash candidate.</summary>
        public static byte[] Encode(byte[] src, int off, int len)
        {
            var dst = new byte[len + len / 255 + 16];
            int op = 0, anchor = off, ip = off, end = off + len;
            int matchLimit = end - LastLiterals, mfLimit = end - MfLimit;
            if (len >= MfLimit + 1)
            {
                var table = new int[1 << HashLog];
                for (int i = 0; i < table.Length; i++) table[i] = -1;
                while (ip < mfLimit)
                {
                    int h = Hash(src, ip);
                    int cand = table[h];
                    table[h] = ip;
                    if (cand < 0 || ip - cand > MaxOffset || src[cand] != src[ip] || src[cand + 1] != src[ip + 1] || src[cand + 2] != src[ip + 2] || src[cand + 3] != src[ip + 3])
                    { ip++; continue; }
                    int ml = MinMatch;
                    while (ip + ml < matchLimit && src[cand + ml] == src[ip + ml]) ml++;
                    // sequence: literals [anchor, ip), match (ip - cand, ml)
                    op = WriteSequence(dst, op, src, anchor, ip - anchor, ip - cand, ml);
                    for (int k = ip + 1; k < ip + ml && k < mfLimit; k += 2) table[Hash(src, k)] = k;
                    ip += ml; anchor = ip;
                }
            }
            // last literals
            int last = end - anchor;
            if (op + last + last / 255 + 2 > dst.Length) Array.Resize(ref dst, op + last + last / 255 + 16);
            int tokenPos = op++;
            if (last >= 15) { dst[tokenPos] = 0xF0; int r = last - 15; while (r >= 255) { dst[op++] = 255; r -= 255; } dst[op++] = (byte)r; }
            else dst[tokenPos] = (byte)(last << 4);
            Buffer.BlockCopy(src, anchor, dst, op, last); op += last;
            Array.Resize(ref dst, op);
            return dst;
        }

        static int WriteSequence(byte[] dst, int op, byte[] src, int litStart, int lit, int offset, int ml)
        {
            int tokenPos = op++;
            int t;
            if (lit >= 15) { t = 0xF0; int r = lit - 15; while (r >= 255) { dst[op++] = 255; r -= 255; } dst[op++] = (byte)r; }
            else t = lit << 4;
            Buffer.BlockCopy(src, litStart, dst, op, lit); op += lit;
            dst[op++] = (byte)offset; dst[op++] = (byte)(offset >> 8);
            int m = ml - MinMatch;
            if (m >= 15) { t |= 15; m -= 15; while (m >= 255) { dst[op++] = 255; m -= 255; } dst[op++] = (byte)m; }
            else t |= m;
            dst[tokenPos] = (byte)t;
            return op;
        }
    }

    public static class Lzma
    {
        /// <summary>Decodes a Unity LZMA block: props byte, dict size (4), then the range-coded stream.</summary>
        public static byte[] Decode(byte[] src, int off, int len, int outSize)
        {
            return new Decoder(src, off, len).Run(outSize);
        }

        /// <summary>CUSTOM: encodes a Unity LZMA block (props 0x5D = lc 3 / lp 0 / pb 2, dictionary 8 MiB, no end marker: the
        /// block table carries the size), the layout Unity and UnityPy write for LZMA bundles. Hash-chain match finder,
        /// greedy parse with one-step lazy matching, rep0-3 and short-rep; Decode() reads it back.</summary>
        public static byte[] Encode(byte[] src, int off, int len)
        {
            return new Encoder(src, off, len).Run();
        }

        class Encoder
        {
            const int kNumStates = 12, kPosStatesMax = 16, kMatchMax = 273, kDictLog = 23, kHashLog = 18, kDepth = 64;
            const int lc = 3, pb = 2;
            readonly byte[] s; readonly int off, n;
            readonly ushort[] isMatch = new ushort[kNumStates * kPosStatesMax], isRep = new ushort[kNumStates], isRepG0 = new ushort[kNumStates],
                isRepG1 = new ushort[kNumStates], isRepG2 = new ushort[kNumStates], isRep0Long = new ushort[kNumStates * kPosStatesMax],
                posSlot = new ushort[4 * 64], posEnc = new ushort[114], align = new ushort[16], literal = new ushort[0x300 << lc];
            readonly LenEncoder len = new LenEncoder(), repLen = new LenEncoder();
            readonly int[] head = new int[1 << kHashLog], prev;
            int inserted;   // positions below this are in the hash chains
            const int dictSize = 1 << kDictLog;

            // range coder (LZMA SDK RangeCoder.Encoder)
            ulong low; uint range = 0xFFFFFFFF; byte cache; long cacheSize = 1;
            readonly System.IO.MemoryStream o = new System.IO.MemoryStream();

            public Encoder(byte[] src, int offset, int length)
            {
                s = src; off = offset; n = length;
                prev = new int[Math.Min(dictSize, Math.Max(1, length))];
                for (int i = 0; i < head.Length; i++) head[i] = -1;
                foreach (var a in new[] { isMatch, isRep, isRepG0, isRepG1, isRepG2, isRep0Long, posSlot, posEnc, align, literal }) Init(a);
            }

            static void Init(ushort[] a) { for (int i = 0; i < a.Length; i++) a[i] = 1024; }

            void ShiftLow()
            {
                if ((uint)low < 0xFF000000u || (uint)(low >> 32) == 1)
                {
                    byte temp = cache;
                    do { o.WriteByte((byte)(temp + (byte)(low >> 32))); temp = 0xFF; } while (--cacheSize != 0);
                    cache = (byte)((uint)low >> 24);
                }
                cacheSize++;
                low = (ulong)(((uint)low) << 8);
            }

            void Bit(ushort[] probs, int i, int bit)
            {
                uint prob = probs[i];
                uint bound = (range >> 11) * prob;
                if (bit == 0) { range = bound; probs[i] = (ushort)(prob + ((2048 - prob) >> 5)); }
                else { low += bound; range -= bound; probs[i] = (ushort)(prob - (prob >> 5)); }
                while (range < (1u << 24)) { range <<= 8; ShiftLow(); }
            }

            void Direct(uint v, int bits)
            {
                for (int i = bits - 1; i >= 0; i--)
                {
                    range >>= 1;
                    if (((v >> i) & 1) != 0) low += range;
                    while (range < (1u << 24)) { range <<= 8; ShiftLow(); }
                }
            }

            void Tree(ushort[] probs, int baseIdx, int bits, int sym)
            {
                int m = 1;
                for (int i = bits - 1; i >= 0; i--) { int b = (sym >> i) & 1; Bit(probs, baseIdx + m, b); m = (m << 1) | b; }
            }

            void Reverse(ushort[] probs, int baseIdx, int bits, int sym)
            {
                int m = 1;
                for (int i = 0; i < bits; i++) { int b = sym & 1; sym >>= 1; Bit(probs, baseIdx + m, b); m = (m << 1) | b; }
            }

            class LenEncoder
            {
                public readonly ushort[] choice = new ushort[2], low = new ushort[16 * 8], mid = new ushort[16 * 8], high = new ushort[256];
                public LenEncoder() { Init(choice); Init(low); Init(mid); Init(high); }
                public void Encode(Encoder e, int l, int posState)   // l = length - 2
                {
                    if (l < 8) { e.Bit(choice, 0, 0); e.Tree(low, posState * 8, 3, l); return; }
                    e.Bit(choice, 0, 1);
                    if (l < 16) { e.Bit(choice, 1, 0); e.Tree(mid, posState * 8, 3, l - 8); return; }
                    e.Bit(choice, 1, 1); e.Tree(high, 0, 8, l - 16);
                }
            }

            int Hash(int p) { int i = off + p; return (int)(((uint)(s[i] | (s[i + 1] << 8) | (s[i + 2] << 16)) * 2654435761u) >> (32 - kHashLog)); }

            void InsertUpTo(int p)   // adds positions [inserted, p] to the hash chains
            {
                for (; inserted <= p && inserted + 3 <= n; inserted++)
                {
                    int h = Hash(inserted);
                    prev[inserted % prev.Length] = head[h]; head[h] = inserted;
                }
                if (inserted <= p) inserted = p + 1;
            }

            int Common(int a, int b, int max)   // matching bytes at a and b (b < a), up to max
            {
                int l = 0; a += off; b += off;
                while (l < max && s[a + l] == s[b + l]) l++;
                return l;
            }

            // longest match at p from the chains (p itself not inserted yet); returns length, dist = distance - 1
            int Find(int p, int max, out int dist)
            {
                dist = 0; int best = 0;
                if (max < 3 || p + 3 > n) return 0;
                int c = head[Hash(p)];
                for (int d = kDepth; d > 0 && c >= 0 && p - c < prev.Length && p - c <= dictSize - 1; d--)
                {
                    if (s[off + c + best] == s[off + p + best])
                    {
                        int l = Common(p, c, max);
                        if (l > best) { best = l; dist = p - c - 1; if (l == max) break; }
                    }
                    int nc = prev[c % prev.Length];
                    if (nc >= c) break;
                    c = nc;
                }
                return best >= 3 ? best : 0;
            }

            static int Slot(uint d)
            {
                if (d < 4) return (int)d;
                int nb = 31; while ((d >> nb) == 0) nb--;
                return (nb << 1) | (int)((d >> (nb - 1)) & 1);
            }

            public byte[] Run()
            {
                int dictBytes = dictSize;
                o.WriteByte((byte)((pb * 5 + 0) * 9 + lc));
                for (int i = 0; i < 4; i++) o.WriteByte((byte)(dictBytes >> (8 * i)));
                int state = 0; var rep = new uint[4];
                int p = 0, pbMask = (1 << pb) - 1;
                while (p < n)
                {
                    int posState = p & pbMask, max = Math.Min(kMatchMax, n - p);
                    InsertUpTo(p - 1);
                    int mDist = 0, mLen = p > 0 ? Find(p, max, out mDist) : 0;
                    int rLen = 0, rIdx = 0;
                    if (p > 0)
                        for (int r = 0; r < 4; r++)
                        {
                            if (rep[r] >= (uint)p) continue;
                            int l = Common(p, p - (int)rep[r] - 1, max);
                            if (l > rLen) { rLen = l; rIdx = r; }
                        }
                    int kind = 0, l2 = 0;   // 0 literal, 1 match, 2 rep, 3 short rep
                    if (rLen >= 2 && rLen + 1 >= mLen) { kind = 2; l2 = rLen; }
                    else if (mLen >= 3)
                    {
                        kind = 1; l2 = mLen;
                        if (mLen < kMatchMax && p + 1 < n)   // one-step lazy: a clearly longer match at p+1 wins
                        {
                            InsertUpTo(p);
                            int d1, l1 = Find(p + 1, Math.Min(kMatchMax, n - p - 1), out d1);
                            if (l1 > mLen + 1 || (l1 == mLen + 1 && d1 < mDist)) kind = 0;
                        }
                    }
                    if (kind == 0 && p > 0 && rep[0] < (uint)p && s[off + p] == s[off + p - (int)rep[0] - 1]) kind = 3;

                    if (kind == 0)
                    {
                        Bit(isMatch, (state << 4) + posState, 0);
                        int prevB = p > 0 ? s[off + p - 1] : 0;
                        int b = 0x300 * (prevB >> (8 - lc)), cur = s[off + p], sym = 1;
                        if (state >= 7)
                        {
                            int mb = s[off + p - (int)rep[0] - 1]; bool same = true;
                            for (int i = 7; i >= 0; i--)
                            {
                                int bit = (cur >> i) & 1;
                                if (same) { int m = (mb >> i) & 1; Bit(literal, b + ((1 + m) << 8) + sym, bit); same = m == bit; }
                                else Bit(literal, b + sym, bit);
                                sym = (sym << 1) | bit;
                            }
                        }
                        else for (int i = 7; i >= 0; i--) { int bit = (cur >> i) & 1; Bit(literal, b + sym, bit); sym = (sym << 1) | bit; }
                        state = state < 4 ? 0 : state < 10 ? state - 3 : state - 6;
                        p++;
                        continue;
                    }
                    Bit(isMatch, (state << 4) + posState, 1);
                    if (kind == 3)
                    {
                        Bit(isRep, state, 1); Bit(isRepG0, state, 0); Bit(isRep0Long, (state << 4) + posState, 0);
                        state = state < 7 ? 9 : 11; p++;
                        continue;
                    }
                    if (kind == 2)
                    {
                        Bit(isRep, state, 1);
                        if (rIdx == 0) { Bit(isRepG0, state, 0); Bit(isRep0Long, (state << 4) + posState, 1); }
                        else
                        {
                            Bit(isRepG0, state, 1);
                            uint d = rep[rIdx];
                            if (rIdx == 1) Bit(isRepG1, state, 0);
                            else { Bit(isRepG1, state, 1); Bit(isRepG2, state, rIdx == 2 ? 0 : 1); if (rIdx == 3) rep[3] = rep[2]; rep[2] = rep[1]; }
                            rep[1] = rep[0]; rep[0] = d;
                        }
                        repLen.Encode(this, l2 - 2, posState);
                        state = state < 7 ? 8 : 11;
                    }
                    else
                    {
                        Bit(isRep, state, 0);
                        len.Encode(this, l2 - 2, posState);
                        uint dist = (uint)mDist;
                        int lenState = Math.Min(l2 - 2, 3), slot = Slot(dist);
                        Tree(posSlot, lenState * 64, 6, slot);
                        if (slot >= 4)
                        {
                            int nd = (slot >> 1) - 1; uint baseD = (uint)((2 | (slot & 1)) << nd), red = dist - baseD;
                            if (slot < 14) Reverse(posEnc, (int)baseD - slot - 1, nd, (int)red);
                            else { Direct(red >> 4, nd - 4); Reverse(align, 0, 4, (int)(red & 15)); }
                        }
                        rep[3] = rep[2]; rep[2] = rep[1]; rep[1] = rep[0]; rep[0] = dist;
                        state = state < 7 ? 7 : 10;
                    }
                    p += l2;
                }
                for (int i = 0; i < 5; i++) ShiftLow();
                return o.ToArray();
            }
        }

        class Decoder
        {
            readonly byte[] s; int p; readonly int end;
            uint range = 0xFFFFFFFF, code;
            readonly int lc, lp, pb;

            const int kNumStates = 12, kPosStatesMax = 16;
            readonly ushort[] isMatch = new ushort[kNumStates * kPosStatesMax], isRep = new ushort[kNumStates], isRepG0 = new ushort[kNumStates],
                isRepG1 = new ushort[kNumStates], isRepG2 = new ushort[kNumStates], isRep0Long = new ushort[kNumStates * kPosStatesMax],
                posSlot = new ushort[4 * 64], posDec = new ushort[114], align = new ushort[16], literal;
            readonly LenDecoder len = new LenDecoder(), repLen = new LenDecoder();

            public Decoder(byte[] src, int off, int length)
            {
                s = src; p = off; end = off + length;
                int d = s[p];
                if (d >= 9 * 5 * 5) throw new InvalidOperationException("LZMA: bad properties");
                lc = d % 9; d /= 9; lp = d % 5; pb = d / 5;
                p += 5;
                literal = new ushort[0x300 << (lc + lp)];
                foreach (var a in new[] { isMatch, isRep, isRepG0, isRepG1, isRepG2, isRep0Long, posSlot, posDec, align, literal }) Init(a);
                for (int i = 0; i < 5; i++) code = (code << 8) | Next();
            }

            static void Init(ushort[] a) { for (int i = 0; i < a.Length; i++) a[i] = 1024; }
            uint Next() { return p < end ? s[p++] : 0u; }

            int Bit(ushort[] probs, int i)
            {
                uint prob = probs[i];
                uint bound = (range >> 11) * prob;
                int bit;
                if (code < bound) { range = bound; probs[i] = (ushort)(prob + ((2048 - prob) >> 5)); bit = 0; }
                else { range -= bound; code -= bound; probs[i] = (ushort)(prob - (prob >> 5)); bit = 1; }
                if (range < (1u << 24)) { range <<= 8; code = (code << 8) | Next(); }
                return bit;
            }

            uint Direct(int n)
            {
                uint res = 0;
                for (; n > 0; n--)
                {
                    range >>= 1;
                    uint t = code >= range ? 1u : 0u;
                    if (t == 1) code -= range;
                    res = (res << 1) | t;
                    if (range < (1u << 24)) { range <<= 8; code = (code << 8) | Next(); }
                }
                return res;
            }

            int Tree(ushort[] probs, int baseIdx, int bits)
            {
                int m = 1;
                for (int i = 0; i < bits; i++) m = (m << 1) | Bit(probs, baseIdx + m);
                return m - (1 << bits);
            }

            int Reverse(ushort[] probs, int baseIdx, int bits)
            {
                int m = 1, sym = 0;
                for (int i = 0; i < bits; i++) { int b = Bit(probs, baseIdx + m); m = (m << 1) | b; sym |= b << i; }
                return sym;
            }

            class LenDecoder
            {
                public readonly ushort[] choice = new ushort[2], low = new ushort[16 * 8], mid = new ushort[16 * 8], high = new ushort[256];
                public LenDecoder() { Init(choice); Init(low); Init(mid); Init(high); }
                public int Decode(Decoder d, int posState)
                {
                    if (d.Bit(choice, 0) == 0) return d.Tree(low, posState * 8, 3);
                    if (d.Bit(choice, 1) == 0) return 8 + d.Tree(mid, posState * 8, 3);
                    return 16 + d.Tree(high, 0, 8);
                }
            }

            public byte[] Run(int outSize)
            {
                var o = new byte[outSize];
                int op = 0, state = 0;
                uint rep0 = 0, rep1 = 0, rep2 = 0, rep3 = 0;
                int pbMask = (1 << pb) - 1, lpMask = (1 << lp) - 1;
                while (op < outSize)
                {
                    int posState = op & pbMask;
                    if (Bit(isMatch, (state << 4) + posState) == 0)
                    {
                        int prev = op > 0 ? o[op - 1] : 0;
                        int b = 0x300 * (((op & lpMask) << lc) + (prev >> (8 - lc)));
                        int sym = 1;
                        if (state >= 7)
                        {
                            int matchByte = o[op - (int)rep0 - 1];
                            do
                            {
                                int mb = (matchByte >> 7) & 1; matchByte <<= 1;
                                int bit = Bit(literal, b + ((1 + mb) << 8) + sym);
                                sym = (sym << 1) | bit;
                                if (mb != bit) break;
                            } while (sym < 0x100);
                        }
                        while (sym < 0x100) sym = (sym << 1) | Bit(literal, b + sym);
                        o[op++] = (byte)sym;
                        state = state < 4 ? 0 : state < 10 ? state - 3 : state - 6;
                        continue;
                    }
                    int l;
                    if (Bit(isRep, state) == 1)
                    {
                        if (op == 0) throw new InvalidOperationException("LZMA: rep at start");
                        if (Bit(isRepG0, state) == 0)
                        {
                            if (Bit(isRep0Long, (state << 4) + posState) == 0)
                            {
                                state = state < 7 ? 9 : 11;
                                o[op] = o[op - (int)rep0 - 1]; op++;
                                continue;
                            }
                        }
                        else
                        {
                            uint dist;
                            if (Bit(isRepG1, state) == 0) dist = rep1;
                            else
                            {
                                if (Bit(isRepG2, state) == 0) dist = rep2;
                                else { dist = rep3; rep3 = rep2; }
                                rep2 = rep1;
                            }
                            rep1 = rep0; rep0 = dist;
                        }
                        l = repLen.Decode(this, posState);
                        state = state < 7 ? 8 : 11;
                    }
                    else
                    {
                        rep3 = rep2; rep2 = rep1; rep1 = rep0;
                        l = len.Decode(this, posState);
                        state = state < 7 ? 7 : 10;
                        int lenState = l < 3 ? l : 3;
                        int slot = Tree(posSlot, lenState * 64, 6);
                        if (slot < 4) rep0 = (uint)slot;
                        else
                        {
                            int nd = (slot >> 1) - 1;
                            uint dist = (uint)((2 | (slot & 1)) << nd);
                            if (slot < 14) dist += (uint)Reverse(posDec, (int)dist - slot - 1, nd);
                            else { dist += Direct(nd - 4) << 4; dist += (uint)Reverse(align, 0, 4); }
                            rep0 = dist;
                            if (rep0 == 0xFFFFFFFF) break;   // end marker
                        }
                        if (rep0 >= op) throw new InvalidOperationException("LZMA: bad distance");
                    }
                    l += 2;
                    int from = op - (int)rep0 - 1;
                    if (op + l > outSize) l = outSize - op;
                    for (int i = 0; i < l; i++) o[op++] = o[from + i];
                }
                if (op != outSize) throw new InvalidOperationException("LZMA: decoded " + op + " bytes, expected " + outSize);
                return o;
            }
        }
    }
}
