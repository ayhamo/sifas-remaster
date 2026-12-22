// CRI HCA decoder (C# port of clHCA as shipped in vgmstream r2168, the decoder mvlib.py runs), AFS2 (.awb) reader and
// a 16-bit PCM WAV writer matching vgmstream-cli's output (float -> (int)(f * 32767), clamped; 44-byte header).
// The SIFAS audio key is not part of this repository. Put it in hca_key.txt next to the game exe (decimal or 0x hex)
// or in the SIFAS_HCA_KEY environment variable; vgmstream's src/meta/hca_keys.h lists it. Without it SIFAS songs are
// silent (arcade songs have no cipher); the AWB header subkey (offset 0x0E) is mixed in like vgmstream's hca_set_encryption_key.
using System;
using System.IO;

namespace SifasDownload
{
    public static class Awb
    {
        /// <summary>AFS2 archive: (offset, size) of subsong `index` (1-based, vgmstream default 1) and the 16-bit subkey.</summary>
        public static void Locate(byte[] b, int index, out int offset, out int size, out ushort subkey)
        {
            if (b.Length < 16 || b[0] != 'A' || b[1] != 'F' || b[2] != 'S' || b[3] != '2') throw new InvalidDataException("not an AFS2 (.awb) file");
            int offSize = b[5];
            int idAlign = BitConverter.ToUInt16(b, 6);
            int count = BitConverter.ToInt32(b, 8);
            int align = BitConverter.ToUInt16(b, 0x0C);
            subkey = BitConverter.ToUInt16(b, 0x0E);
            if (index < 1 || index > count) throw new ArgumentOutOfRangeException("index");
            if (align == 0) throw new InvalidDataException("AWB: alignment 0");   // a bad file, not a DivideByZeroException
            int p = 0x10 + count * idAlign + (index - 1) * offSize;
            if (p < 0 || p + 2 * offSize > b.Length) throw new InvalidDataException("AWB: offset table past the end");
            long start, next;
            if (offSize == 4) { start = BitConverter.ToUInt32(b, p); next = BitConverter.ToUInt32(b, p + 4); }
            else if (offSize == 2) { start = BitConverter.ToUInt16(b, p); next = BitConverter.ToUInt16(b, p + 2); }
            else throw new NotSupportedException("AWB offset size " + offSize);
            if (start % align != 0) start += align - start % align;
            if (next % align != 0 && next < b.Length) next += align - next % align;
            if (next > b.Length || next < start) throw new InvalidDataException("AWB: subsong " + index + " out of range");
            offset = (int)start; size = (int)(next - start);
        }
    }

    public static class Wav
    {
        public static void Write(Stream s, short[] interleaved, int channels, int rate)
        {
            var w = new BinaryWriter(s);
            int dataLen = interleaved.Length * 2;
            w.Write(new[] { (byte)'R', (byte)'I', (byte)'F', (byte)'F' }); w.Write(36 + dataLen);
            w.Write(new[] { (byte)'W', (byte)'A', (byte)'V', (byte)'E', (byte)'f', (byte)'m', (byte)'t', (byte)' ' });
            w.Write(16); w.Write((short)1); w.Write((short)channels); w.Write(rate); w.Write(rate * channels * 2);
            w.Write((short)(channels * 2)); w.Write((short)16);
            w.Write(new[] { (byte)'d', (byte)'a', (byte)'t', (byte)'a' }); w.Write(dataLen);
            var buf = new byte[dataLen];
            Buffer.BlockCopy(interleaved, 0, buf, 0, dataLen);
            w.Write(buf);
            w.Flush();
        }
    }

    public class HcaDecoder
    {
        public static readonly ulong SifasKey = LoadKey();
        static ulong LoadKey()
        {
            string v = Environment.GetEnvironmentVariable("SIFAS_HCA_KEY");
            if (string.IsNullOrEmpty(v))
            {
                var dir = AppDomain.CurrentDomain.BaseDirectory;
                for (int i = 0; i < 6 && !string.IsNullOrEmpty(dir); i++)
                {
                    var f = Path.Combine(dir, "hca_key.txt");
                    if (File.Exists(f)) { v = File.ReadAllText(f); break; }
                    dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                }
            }
            if (string.IsNullOrEmpty(v)) return 0;
            v = v.Trim();
            ulong k;
            if (v.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                return ulong.TryParse(v.Substring(2), System.Globalization.NumberStyles.HexNumber, null, out k) ? k : 0;
            return ulong.TryParse(v, out k) ? k : 0;
        }

        // ---- header ----
        public uint Version, HeaderSize, Channels, SampleRate, FrameCount, EncoderDelay, EncoderPadding;
        uint frameSize, minRes, maxRes, trackCount, channelConfig, stereoType, totalBands, baseBands, stereoBands, bandsPerHfr, msStereo;
        uint athType, ciphType;
        public bool Loop;
        uint hfrGroupCount;
        readonly byte[] athCurve = new byte[128];
        readonly byte[] cipher = new byte[256];
        uint random = 1;
        Channel[] ch;
        public int SampleCount { get { return (int)(FrameCount * 1024 - EncoderDelay - EncoderPadding); } }

        const int DISCRETE = 0, STEREO_PRIMARY = 1, STEREO_SECONDARY = 2;

        class Channel
        {
            public int type;
            public uint coded;
            public readonly byte[] intensity = new byte[8], scalefactors = new byte[128], resolution = new byte[128], noises = new byte[128];
            public uint noiseCount, validCount;
            public readonly float[] gain = new float[128];
            public readonly float[][] spectra = new float[8][];
            public readonly float[] temp = new float[128], prev = new float[128];
            public readonly float[][] wave = new float[8][];
            public Channel() { for (int i = 0; i < 8; i++) { spectra[i] = new float[128]; wave[i] = new float[128]; } }
        }

        static readonly float[] ScaleTable = Floats(HcaTables.hcadequantizer_scaling_table_float_hex);
        static readonly float[] RangeTable = Floats(HcaTables.hcadequantizer_range_table_float_hex);
        static readonly float[] ConvTable = Floats(HcaTables.hcadecoder_scale_conversion_table_hex);
        static readonly float[] IntensityTable = Floats(HcaTables.hcadecoder_intensity_ratio_table_hex);
        static readonly float[] SinTable = Floats(HcaTables.sin_tables_hex), CosTable = Floats(HcaTables.cos_tables_hex);
        static readonly float[] Window = Floats(HcaTables.hcaimdct_window_float_hex);
        static float[] Floats(uint[] u) { var f = new float[u.Length]; for (int i = 0; i < u.Length; i++) f[i] = BitConverter.ToSingle(BitConverter.GetBytes(u[i]), 0); return f; }

        // ---- bit reader (big-endian, MSB first) ----
        byte[] bd; int bsize, bit;
        void BrInit(byte[] d, int size) { bd = d; bsize = size * 8; bit = 0; }
        uint Peek(int n, int baseOff = 0)
        {
            if (n == 0 || bit + n > bsize) return 0;
            uint v = 0;
            int pos = bit;
            for (int i = 0; i < n; i++, pos++) v = (v << 1) | (uint)((bd[baseOff + (pos >> 3)] >> (7 - (pos & 7))) & 1);
            return v;
        }
        uint Read(int n) { uint v = Peek(n); bit += n; return v; }

        static ushort Crc16(byte[] d, int off, int size)
        {
            ushort sum = 0;
            for (int i = 0; i < size; i++) sum = (ushort)((sum << 8) ^ HcaTables.hcacommon_crc_mask_table[(sum >> 8) ^ d[off + i]]);
            return sum;
        }

        public HcaDecoder(byte[] hca, int off, ulong keycode, ushort subkey)
        {
            if (subkey != 0) keycode = unchecked(keycode * (((ulong)subkey << 16) | (ushort)(~subkey + 2)));
            // the whole header (its size at +6, big-endian), at least the first 0x1000 bytes as before
            int hs = hca.Length - off >= 8 ? (hca[off + 6] << 8) | hca[off + 7] : 0;
            var hdr = new byte[Math.Min(hca.Length - off, Math.Max(0x1000, hs))];
            Buffer.BlockCopy(hca, off, hdr, 0, hdr.Length);
            ParseHeader(hdr, keycode);
        }

        const uint MASK = 0x7F7F7F7F;

        void ParseHeader(byte[] d, ulong keycode)
        {
            BrInit(d, d.Length);
            uint size = (uint)d.Length;
            if ((Peek(32) & MASK) != 0x48434100) throw new InvalidDataException("HCA: no HCA header");
            bit += 32; Version = Read(16); HeaderSize = Read(16);
            if (Version != 0x0101 && Version != 0x0102 && Version != 0x0103 && Version != 0x0200 && Version != 0x0300) throw new InvalidDataException("HCA: version " + Version);
            if (size < HeaderSize) throw new InvalidDataException("HCA: header size " + HeaderSize + " past the end");   // clHCA: size < header_size -> HCA_ERROR_PARAMS
            if (Crc16(d, 0, (int)HeaderSize) != 0) throw new InvalidDataException("HCA: header checksum");
            size -= 8;
            if (size >= 0x10 && (Peek(32) & MASK) == 0x666D7400)
            {
                bit += 32; Channels = Read(8); SampleRate = Read(24); FrameCount = Read(32); EncoderDelay = Read(16); EncoderPadding = Read(16);
                size -= 0x10;
            }
            else throw new InvalidDataException("HCA: no fmt");
            if (size >= 0x10 && (Peek(32) & MASK) == 0x636F6D70)
            {
                bit += 32; frameSize = Read(16); minRes = Read(8); maxRes = Read(8); trackCount = Read(8); channelConfig = Read(8);
                totalBands = Read(8); baseBands = Read(8); stereoBands = Read(8); bandsPerHfr = Read(8); msStereo = Read(8); Read(8);
                size -= 0x10;
            }
            else if (size >= 0x0c && (Peek(32) & MASK) == 0x64656300)
            {
                bit += 32; frameSize = Read(16); minRes = Read(8); maxRes = Read(8); totalBands = Read(8) + 1; baseBands = Read(8) + 1;
                trackCount = Read(4); channelConfig = Read(4); stereoType = Read(8);
                if (stereoType == 0) baseBands = totalBands;
                stereoBands = totalBands - baseBands; bandsPerHfr = 0;
                size -= 0x0c;
            }
            else throw new InvalidDataException("HCA: no comp/dec");
            if (size >= 0x08 && (Peek(32) & MASK) == 0x76627200) { bit += 32; Read(16); Read(16); size -= 8; }
            if (size >= 0x06 && (Peek(32) & MASK) == 0x61746800) { bit += 32; athType = Read(16); }
            else athType = Version < 0x0200 ? 1u : 0u;
            if (size >= 0x10 && (Peek(32) & MASK) == 0x6C6F6F70) { bit += 32; Read(32); Read(32); Read(16); Read(16); Loop = true; size -= 0x10; }
            if (size >= 0x06 && (Peek(32) & MASK) == 0x63697068) { bit += 32; ciphType = Read(16); size -= 6; }
            else ciphType = 0;
            if (frameSize < 8 || frameSize > 0xFFFF) throw new InvalidDataException("HCA: frame size");
            if (trackCount == 0) trackCount = 1;
            if (totalBands > 128 || baseBands + stereoBands > totalBands || stereoBands > baseBands || msStereo != 0) throw new InvalidDataException("HCA: unsupported band config");
            hfrGroupCount = bandsPerHfr > 0 ? (totalBands - baseBands - stereoBands + bandsPerHfr - 1) / bandsPerHfr : 0;

            var types = new int[16];
            uint cpt = Channels / trackCount;
            if (stereoBands > 0 && cpt > 1)
                for (uint t = 0; t < trackCount; t++)
                {
                    int b = (int)(t * cpt);
                    switch (cpt)
                    {
                        case 2: types[b] = 1; types[b + 1] = 2; break;
                        case 3: types[b] = 1; types[b + 1] = 2; break;
                        case 4: types[b] = 1; types[b + 1] = 2; if (channelConfig == 0) { types[b + 2] = 1; types[b + 3] = 2; } break;
                        case 5: types[b] = 1; types[b + 1] = 2; if (channelConfig <= 2) { types[b + 3] = 1; types[b + 4] = 2; } break;
                        case 6: case 7: types[b] = 1; types[b + 1] = 2; types[b + 4] = 1; types[b + 5] = 2; break;
                        case 8: types[b] = 1; types[b + 1] = 2; types[b + 4] = 1; types[b + 5] = 2; types[b + 6] = 1; types[b + 7] = 2; break;
                    }
                }
            ch = new Channel[Channels];
            for (int i = 0; i < Channels; i++)
                ch[i] = new Channel { type = types[i], coded = baseBands + (types[i] == STEREO_SECONDARY ? 0 : stereoBands) };

            if (athType == 1)
            {
                uint acc = 0;
                for (int i = 0; i < 128; i++)
                {
                    acc += SampleRate; uint idx = acc >> 13;
                    if (idx >= 654) { for (int k = i; k < 128; k++) athCurve[k] = 0xFF; break; }
                    athCurve[i] = HcaTables.ath_base_curve[idx];
                }
            }
            else if (athType != 0) throw new InvalidDataException("HCA: ath type " + athType);

            uint ct = ciphType == 56 && keycode == 0 ? 0 : ciphType;
            if (ct == 0) for (int i = 0; i < 256; i++) cipher[i] = (byte)i;
            else if (ct == 1)
            {
                int v = 0;
                for (int i = 1; i < 255; i++) { v = (v * 13 + 11) & 0xFF; if (v == 0 || v == 0xFF) v = (v * 13 + 11) & 0xFF; cipher[i] = (byte)v; }
                cipher[0] = 0; cipher[255] = 255;
            }
            else if (ct == 56) Cipher56(keycode);
            else throw new InvalidDataException("HCA: cipher " + ciphType);
        }

        static void Table56(byte[] r, byte key)
        {
            int mul = ((key & 1) << 3) | 5, add = (key & 0xE) | 1;
            key >>= 4;
            for (int i = 0; i < 16; i++) { key = (byte)((key * mul + add) & 0xF); r[i] = key; }
        }

        void Cipher56(ulong keycode)
        {
            var kc = new byte[8]; var seed = new byte[16]; var bas = new byte[256]; var br = new byte[16]; var bc = new byte[16];
            if (keycode != 0) keycode--;
            for (int r = 0; r < 7; r++) { kc[r] = (byte)keycode; keycode >>= 8; }
            seed[0] = kc[1]; seed[1] = (byte)(kc[1] ^ kc[6]); seed[2] = (byte)(kc[2] ^ kc[3]); seed[3] = kc[2];
            seed[4] = (byte)(kc[2] ^ kc[1]); seed[5] = (byte)(kc[3] ^ kc[4]); seed[6] = kc[3]; seed[7] = (byte)(kc[3] ^ kc[2]);
            seed[8] = (byte)(kc[4] ^ kc[5]); seed[9] = kc[4]; seed[10] = (byte)(kc[4] ^ kc[3]); seed[11] = (byte)(kc[5] ^ kc[6]);
            seed[12] = kc[5]; seed[13] = (byte)(kc[5] ^ kc[4]); seed[14] = (byte)(kc[6] ^ kc[1]); seed[15] = kc[6];
            Table56(br, kc[0]);
            for (int r = 0; r < 16; r++)
            {
                Table56(bc, seed[r]);
                byte nb = (byte)(br[r] << 4);
                for (int c = 0; c < 16; c++) bas[r * 16 + c] = (byte)(nb | bc[c]);
            }
            uint x = 0; int pos = 1;
            for (int i = 0; i < 256; i++)
            {
                x = (x + 17) & 0xFF;
                if (bas[x] != 0 && bas[x] != 0xFF) cipher[pos++] = bas[x];
            }
            cipher[0] = 0; cipher[255] = 255;
        }

        /// <summary>Decodes the whole stream like vgmstream-cli -i: SampleCount frames after EncoderDelay, interleaved 16-bit.</summary>
        public short[] DecodeAll(byte[] hca, int off) { return Decode(hca, off, 0, SampleCount); }

        /// <summary>Samples [first, first + count) of the stream (sample frames after EncoderDelay), interleaved 16-bit: the same
        /// values DecodeAll gives there. Every frame from the start is decoded (the noise generator and the overlap carry from
        /// frame to frame), only the window is kept; decoding stops after it (an arcade preview window).</summary>
        public short[] Decode(byte[] hca, int off, int first, int count)
        {
            int nch = (int)Channels;
            if (first < 0 || count < 0 || first > SampleCount) throw new ArgumentOutOfRangeException("first", "HCA: window " + first + "+" + count + " of " + SampleCount);
            int total = Math.Min(SampleCount, first + count);
            var outp = new short[(total - first) * nch];
            int skip = (int)EncoderDelay, written = 0;
            var frame = new byte[frameSize];
            for (uint f = 0; f < FrameCount && written < total; f++)
            {
                int fo = off + (int)HeaderSize + (int)(f * frameSize);
                // a truncated stream is a bad file, not silence at the end of the WAV
                if (fo + frameSize > hca.Length) throw new InvalidDataException("HCA: truncated at frame " + f + " of " + FrameCount);
                Buffer.BlockCopy(hca, fo, frame, 0, (int)frameSize);
                DecodeFrame(frame);
                for (int sf = 0; sf < 8; sf++)
                    for (int s = 0; s < 128; s++)
                    {
                        if (skip > 0) { skip--; continue; }
                        if (written >= total) break;
                        if (written >= first)
                            for (int c = 0; c < nch; c++)
                            {
                                float fv = ch[c].wave[sf][s];
                                int v = (int)(float)(fv * 32767.0f);
                                if (v > 32767) v = 32767; else if (v < -32768) v = -32768;
                                outp[(written - first) * nch + c] = (short)v;
                            }
                        written++;
                    }
            }
            return outp;
        }

        void DecodeFrame(byte[] d)
        {
            BrInit(d, (int)frameSize);
            if (Read(16) != 0xFFFF) throw new InvalidDataException("HCA: frame sync");
            if (Crc16(d, 0, (int)frameSize) != 0) throw new InvalidDataException("HCA: frame checksum");
            for (int i = 0; i < frameSize; i++) d[i] = cipher[d[i]];
            uint noise = Read(9), boundary = Read(7);
            uint packed = (noise << 8) - boundary;
            foreach (var c in ch)
            {
                UnpackScalefactors(c);
                UnpackIntensity(c);
                CalculateResolution(c, packed);
                for (int i = 0; i < c.coded; i++) c.gain[i] = ScaleTable[c.scalefactors[i]] * RangeTable[c.resolution[i]];
            }
            for (int sf = 0; sf < 8; sf++) foreach (var c in ch) Dequantize(c, sf);
            for (int sf = 0; sf < 8; sf++)
            {
                int hfrCh = (channelConfig & 0x80) != 0 ? 1 : (int)Channels;
                for (int c = 0; c < hfrCh; c++) { ReconstructNoise(ch[c], sf); ReconstructHighFrequency(ch[c], sf); }
                if (stereoBands > 0) for (int c = 0; c < Channels - 1; c++) IntensityStereo(ch[c], ch[c + 1], sf);
                foreach (var c in ch) Imdct(c, sf);
            }
        }

        void UnpackScalefactors(Channel c)
        {
            uint cs = c.coded;
            uint hs = (c.type == STEREO_SECONDARY || hfrGroupCount == 0 || Version <= 0x0200) ? 0 : hfrGroupCount;
            uint n = cs + hs;
            int deltaBits = (int)Read(3);
            if (deltaBits >= 6) { for (int i = 0; i < n; i++) c.scalefactors[i] = (byte)Read(6); }
            else if (deltaBits > 0)
            {
                byte expected = (byte)((1 << deltaBits) - 1);
                byte value = (byte)Read(6);
                c.scalefactors[0] = value;
                for (int i = 1; i < n; i++)
                {
                    byte delta = (byte)Read(deltaBits);
                    if (delta == expected) value = (byte)Read(6);
                    else
                    {
                        int test = value + (delta - (expected >> 1));
                        if (test < 0 || test >= 64) throw new InvalidDataException("HCA: scalefactor (wrong key?)");
                        value = (byte)((value - (expected >> 1) + delta) & 0x3F);
                    }
                    c.scalefactors[i] = value;
                }
            }
            else for (int i = 0; i < 128; i++) c.scalefactors[i] = 0;
            for (int i = (int)hs; i > 0; i--) c.scalefactors[128 - 1 - hs + i] = c.scalefactors[cs - 1 + i];
        }

        void UnpackIntensity(Channel c)
        {
            if (c.type == STEREO_SECONDARY)
            {
                if (Version <= 0x0200)
                {
                    byte v = (byte)Peek(4);
                    c.intensity[0] = v;
                    if (v < 15) { bit += 4; for (int i = 1; i < 8; i++) c.intensity[i] = (byte)Read(4); }
                }
                else
                {
                    byte v = (byte)Peek(4);
                    if (v < 15)
                    {
                        bit += 4;
                        int deltaBits = (int)Read(2);
                        c.intensity[0] = v;
                        if (deltaBits == 3) for (int i = 1; i < 8; i++) c.intensity[i] = (byte)Read(4);
                        else
                        {
                            byte bmax = (byte)((2 << deltaBits) - 1);
                            int bits = deltaBits + 1;
                            for (int i = 1; i < 8; i++)
                            {
                                byte delta = (byte)Read(bits);
                                if (delta == bmax) v = (byte)Read(4);
                                else { v = (byte)(v - (bmax >> 1) + delta); if (v > 15) throw new InvalidDataException("HCA: intensity"); }
                                c.intensity[i] = v;
                            }
                        }
                    }
                    else { bit += 4; for (int i = 0; i < 8; i++) c.intensity[i] = 7; }
                }
            }
            else if (Version <= 0x0200)
            {
                for (int i = 0; i < hfrGroupCount; i++) c.scalefactors[128 - hfrGroupCount + i] = (byte)Read(6);
            }
        }

        void CalculateResolution(Channel c, uint packed)
        {
            uint noiseCount = 0, validCount = 0;
            for (int i = 0; i < c.coded; i++)
            {
                byte res = 0;
                byte sf = c.scalefactors[i];
                if (sf > 0)
                {
                    int noiseLevel = athCurve[i] + (int)((packed + (uint)i) >> 8);
                    int curve = noiseLevel + 1 - ((5 * sf) >> 1);
                    if (curve < 0) res = 15;
                    else if (curve <= 65) res = HcaTables.hcadecoder_invert_table[curve];
                    else res = 0;
                    if (res > maxRes) res = (byte)maxRes; else if (res < minRes) res = (byte)minRes;
                    if (res < 1) { c.noises[noiseCount] = (byte)i; noiseCount++; }
                    else { c.noises[128 - 1 - validCount] = (byte)i; validCount++; }
                }
                c.resolution[i] = res;
            }
            c.noiseCount = noiseCount; c.validCount = validCount;
            for (uint i = c.coded; i < 128; i++) c.resolution[i] = 0;
        }

        void Dequantize(Channel c, int sf)
        {
            var sp = c.spectra[sf];
            for (int i = 0; i < c.coded; i++)
            {
                float qc;
                byte res = c.resolution[i];
                int bits = HcaTables.hcatbdecoder_max_bit_table[res];
                uint code = Read(bits);
                if (res > 7)
                {
                    int signedCode = (1 - (int)((code & 1) << 1)) * (int)(code >> 1);
                    if (signedCode == 0) bit -= 1;
                    qc = signedCode;
                }
                else
                {
                    int index = (res << 4) + (int)code;
                    bit += HcaTables.hcatbdecoder_read_bit_table[index] - bits;
                    qc = HcaTables.hcatbdecoder_read_val_table[index];
                }
                sp[i] = c.gain[i] * qc;
            }
            for (uint i = c.coded; i < 128; i++) sp[i] = 0;
        }

        void ReconstructNoise(Channel c, int sf)
        {
            if (minRes > 0) return;
            if (c.validCount == 0 || c.noiseCount == 0) return;
            if (!(msStereo == 0 || c.type == STEREO_PRIMARY)) return;
            var sp = c.spectra[sf];
            uint r = random;
            for (int i = 0; i < c.noiseCount; i++)
            {
                r = unchecked(0x343FD * r + 0x269EC3);
                uint ro = (r >> 16) & 0x7FFF;
                int ri = (int)(128 - c.validCount + ((ro * c.validCount) >> 15));
                int target = c.noises[i], source = c.noises[ri];
                int st = c.scalefactors[target], ss = c.scalefactors[source];
                int sc = (st - ss + 62) & ~((st - ss + 62) >> 31);
                sp[target] = ConvTable[sc] * sp[source];
            }
            random = r;
        }

        void ReconstructHighFrequency(Channel c, int sf)
        {
            if (bandsPerHfr == 0 || c.type == STEREO_SECONDARY) return;
            var sp = c.spectra[sf];
            int start = (int)(stereoBands + baseBands), high = start, low = start - 1;
            int hfrBase = (int)(128 - hfrGroupCount);
            int limit = Version <= 0x0200 ? (int)hfrGroupCount : (int)hfrGroupCount >> 1;
            for (int g = 0; g < hfrGroupCount; g++)
            {
                int adj = g < limit ? -1 : 1;
                if (high >= totalBands || low < 0) break;
                for (int i = 0; i < bandsPerHfr; i++)
                {
                    if (high >= totalBands || low < 0) break;
                    int sc = c.scalefactors[hfrBase + g] - c.scalefactors[low] + 63;
                    sc = sc & ~(sc >> 31);
                    sp[high] = ConvTable[sc] * sp[low];
                    high++; low += adj;
                }
            }
            sp[high - 1] = 0.0f;
        }

        void IntensityStereo(Channel l, Channel r, int sf)
        {
            if (l.type != STEREO_PRIMARY) return;
            float ratioL = IntensityTable[r.intensity[sf]];
            float ratioR = 2.0f - ratioL;
            var spl = l.spectra[sf]; var spr = r.spectra[sf];
            for (int b = (int)baseBands; b < totalBands; b++)
            {
                float cl = spl[b] * ratioL, cr = spl[b] * ratioR;
                spl[b] = cl; spr[b] = cr;
            }
        }

        void Imdct(Channel c, int sf)
        {
            const int size = 128, half = 64;
            float[] spec = c.spectra[sf], tmp = c.temp;
            // pre-rotation butterflies: spectra -> temp -> spectra ... (7 passes, result in temp)
            {
                float[] src = spec, dst = tmp;
                int count1 = 1, count2 = half;
                for (int i = 0; i < 7; i++)
                {
                    int s = 0, d1 = 0, d2 = count2;
                    for (int j = 0; j < count1; j++)
                    {
                        for (int k = 0; k < count2; k++)
                        {
                            float a = src[s++], b = src[s++];
                            dst[d1++] = a + b; dst[d2++] = a - b;
                        }
                        d1 += count2; d2 += count2;
                    }
                    var sw = src; src = dst; dst = sw;
                    count1 <<= 1; count2 >>= 1;
                }
            }
            // DCT-IV twiddles: temp -> spectra -> temp ... (result in spectra)
            {
                float[] src = tmp, dst = spec;
                int count1 = half, count2 = 1;
                for (int i = 0; i < 7; i++)
                {
                    int ti = i * 64;
                    int d1 = 0, d2 = count2 * 2 - 1, s1 = 0, s2 = count2;
                    for (int j = 0; j < count1; j++)
                    {
                        for (int k = 0; k < count2; k++)
                        {
                            float a = src[s1++], b = src[s2++];
                            float sn = SinTable[ti], cs = CosTable[ti]; ti++;
                            dst[d1++] = (float)(a * sn) - (float)(b * cs);
                            dst[d2--] = (float)(a * cs) + (float)(b * sn);
                        }
                        s1 += count2; s2 += count2; d1 += count2; d2 += count2 * 3;
                    }
                    var sw = src; src = dst; dst = sw;
                    count1 >>= 1; count2 <<= 1;
                }
            }
            var wave = c.wave[sf]; var prev = c.prev;
            for (int i = 0; i < half; i++)
            {
                wave[i] = (float)(Window[i] * spec[i + half]) + prev[i];
                wave[i + half] = (float)(Window[i + half] * spec[size - 1 - i]) - prev[i + half];
                prev[i] = Window[size - 1 - i] * spec[half - i - 1];
                prev[i + half] = Window[half - i - 1] * spec[i];
            }
        }

        /// <summary>Song sheet (AWB pack bytes) -> WAV bytes, like `vgmstream-cli -i -o out.wav x.awb` (first subsong).</summary>
        public static byte[] AwbToWav(byte[] awb, ulong key = 0)
        {
            if (key == 0) key = SifasKey;
            int off, size; ushort subkey;
            Awb.Locate(awb, 1, out off, out size, out subkey);
            var dec = new HcaDecoder(awb, off, key, subkey);
            var pcm = dec.DecodeAll(awb, off);
            var ms = new MemoryStream(44 + pcm.Length * 2);
            Wav.Write(ms, pcm, (int)dec.Channels, (int)dec.SampleRate);
            return ms.ToArray();
        }
    }
}
