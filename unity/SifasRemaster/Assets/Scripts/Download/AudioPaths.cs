// Song audio on disk (2026-12-03): the games' own compressed audio is kept as shipped and decoded when it is played, in place
// of the decoded 16-bit WAV (about 1/6 of the size). The decode is HcaDecoder, so the samples are exactly the ones the WAV
// held (vgmstream-identical; checked file by file when the library was converted, notes/audio_hca):
//   <sheet>.awb        a SIFAS sound sheet: the AWB pack as downloaded (subsong 1, SIFAS key + the AWB subkey)
//   <music>.hca        an arcade song: its HCA stream cut from the arcade's sound/music.awb (no cipher)
//   chorus.json        an arcade preview window: {"song": <file, relative to this folder>, "start": sample, "samples": n}
//   <name>.wav / .ogg  as before (the UI tap sound, files not converted)
// No UnityEngine here: the downloader (gc, sizes) and the player (AudioFiles) resolve files the same way.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace SifasDownload
{
    public static class AudioPaths
    {
        static readonly string[] Exts = { ".awb", ".hca", ".wav", ".ogg" };

        /// <summary>A relative path read from a manifest, with this OS's separator (Linux build, user 12-13): the arcade-only
        /// manifests write bgm_file as ..\..\Arcade\..., and LibraryManager.ResolveFile works in '\'; on Linux '\' is a file-name
        /// character, not a folder separator. Windows: unchanged.</summary>
        public static string Native(string p)
        {
            return p == null || System.IO.Path.DirectorySeparatorChar == '\\' ? p : p.Replace('\\', '/');
        }

        /// <summary>The audio file a reference names, else the same name with another audio extension (a manifest written
        /// before the switch names &lt;sheet&gt;.wav, the file is &lt;sheet&gt;.awb; an arcade &lt;music&gt;.wav is &lt;music&gt;.hca),
        /// else for a chorus "&lt;dir&gt;/chorus.*" its chorus.json; null when none exists.</summary>
        public static string Resolve(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            if (File.Exists(path)) return path;
            var stem = Path.Combine(Path.GetDirectoryName(path) ?? "", Path.GetFileNameWithoutExtension(path));
            foreach (var e in Exts) if (File.Exists(stem + e)) return stem + e;
            if (File.Exists(stem + ".json") && string.Equals(Path.GetFileName(stem), "chorus", StringComparison.OrdinalIgnoreCase)) return stem + ".json";
            return null;
        }

        /// <summary>A file the downloader's gc always keeps: song-select previews and UI sounds.</summary>
        public static bool AlwaysKept(string name)
        {
            return name.StartsWith("se_") || name.EndsWith("_SABI.wav") || name.EndsWith("_SABI.awb");
        }

        /// <summary>True for a file Decode reads (the WAV / OGG ones the player loads through Unity).</summary>
        public static bool Compressed(string path)
        {
            var e = Path.GetExtension(path).ToLowerInvariant();
            return e == ".awb" || e == ".hca" || e == ".json";
        }

        /// <summary>The 16-bit interleaved samples of an .awb / .hca / chorus.json file (any thread).</summary>
        public static short[] Decode(string path, out int channels, out int rate)
        {
            if (Path.GetExtension(path).ToLowerInvariant() == ".json")
            {
                var j = Json.O(Json.Parse(File.ReadAllText(path, Encoding.UTF8)));
                var song = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path), Native((string)j["song"])));
                return Decode(File.ReadAllBytes(song), Json.I(j["start"]), Json.I(j["samples"]), out channels, out rate);
            }
            return Decode(File.ReadAllBytes(path), 0, -1, out channels, out rate);
        }

        /// <summary>CUSTOM (song length sort): the length in ms of an .awb / .hca file from its HCA header alone (FrameCount *
        /// 1024 - delay - padding at the sample rate, the samples Decode gives), reading the first bytes only; -1 when it
        /// cannot be read.</summary>
        public static int LengthMs(string path)
        {
            try
            {
                using (var f = File.OpenRead(path))
                {
                    var b = ReadAt(f, 0, 0x10000); int off = 0; ulong key = 0; ushort subkey = 0;
                    if (b.Length >= 16 && b[0] == 'A' && b[1] == 'F' && b[2] == 'S' && b[3] == '2')
                    {
                        // Awb.Locate's start of subsong 1 (Locate itself wants the whole file for the end of it)
                        int offSize = b[5], idAlign = BitConverter.ToUInt16(b, 6), count = BitConverter.ToInt32(b, 8), align = BitConverter.ToUInt16(b, 0x0C);
                        subkey = BitConverter.ToUInt16(b, 0x0E); int p = 0x10 + count * idAlign;
                        if (count < 1 || align == 0 || p + offSize > b.Length) return -1;
                        long start = offSize == 4 ? BitConverter.ToUInt32(b, p) : BitConverter.ToUInt16(b, p);
                        if (start % align != 0) start += align - start % align;
                        b = ReadAt(f, start, 0x2000); key = HcaDecoder.SifasKey;
                    }
                    var dec = new HcaDecoder(b, off, key, subkey);
                    return dec.SampleRate == 0 ? -1 : (int)Math.Round(dec.SampleCount * 1000.0 / dec.SampleRate);
                }
            }
            catch (Exception) { return -1; }
        }
        static byte[] ReadAt(Stream f, long at, int max)
        {
            f.Position = at; var b = new byte[(int)Math.Max(0, Math.Min(max, f.Length - at))]; int n = 0, r;
            while (n < b.Length && (r = f.Read(b, n, b.Length - n)) > 0) n += r;
            return b;
        }

        /// <summary>count -1: the whole stream. An AFS2 archive is a SIFAS sheet (subsong 1, SIFAS key and its subkey); a bare
        /// HCA stream is an arcade song (key 0: the arcade's streams have no cipher).</summary>
        public static short[] Decode(byte[] b, int first, int count, out int channels, out int rate)
        {
            int off = 0; ushort subkey = 0; ulong key = 0;
            if (b.Length >= 4 && b[0] == 'A' && b[1] == 'F' && b[2] == 'S' && b[3] == '2')
            {
                int size; Awb.Locate(b, 1, out off, out size, out subkey); key = HcaDecoder.SifasKey;
            }
            var dec = new HcaDecoder(b, off, key, subkey);
            channels = (int)dec.Channels; rate = (int)dec.SampleRate;
            return count < 0 ? dec.DecodeAll(b, off) : dec.Decode(b, off, first, count);
        }
    }
}
