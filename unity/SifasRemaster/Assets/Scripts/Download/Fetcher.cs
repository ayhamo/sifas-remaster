// CDN download (packs and byte ranges of metapacks) and the asset XOR decryption (mvlib.get_pack / mvlib.decrypt).
// Transport is System.Net.HttpWebRequest (works in Unity's Mono); swap it through IHttp if needed (e.g. UnityWebRequest).
using System;
using System.IO;
using System.Net;
using System.Threading;

namespace SifasDownload
{
    public static class AssetCrypto
    {
        public const uint DefaultKey3 = 12345;

        /// <summary>mvlib.decrypt: three MSVC rand() LCGs, byte ^= top bytes of k1^k2^k3. In place on buf[offset..offset+count).</summary>
        public static void Decrypt(byte[] buf, int offset, int count, uint k1, uint k2, uint k3 = DefaultKey3)
        {
            for (int i = offset, end = offset + count; i < end; i++)
            {
                buf[i] ^= (byte)((k1 >> 24) ^ (k2 >> 24) ^ (k3 >> 24));
                k1 = unchecked(k1 * 0x343FD + 0x269EC3);
                k2 = unchecked(k2 * 0x343FD + 0x269EC3);
                k3 = unchecked(k3 * 0x343FD + 0x269EC3);
            }
        }

        public static byte[] DecryptCopy(byte[] pack, long head, long size, uint k1, uint k2, uint k3 = DefaultKey3)
        {
            var b = new byte[size];
            Buffer.BlockCopy(pack, (int)head, b, 0, (int)size);
            Decrypt(b, 0, b.Length, k1, k2, k3);
            return b;
        }
    }

    /// <summary>Errors worth a "Download error has occurred. Will you retry?" popup (network, size mismatch).</summary>
    public class DownloadException : Exception
    {
        public DownloadException(string msg, Exception inner = null) : base(msg, inner) { }
    }

    /// <summary>Progress: bytes done of total for the whole run; called from the worker thread.</summary>
    public delegate void ProgressCallback(long done, long total, string what);

    public interface IHttp
    {
        /// <summary>Writes url's bytes [from, from+length) (or the whole file when length &lt; 0) to dst; calls onBytes per chunk.</summary>
        void Get(string url, long from, long length, Stream dst, Action<int> onBytes, CancellationToken cancel);
    }

    public class HttpWebRequestHttp : IHttp
    {
        public int TimeoutMs = 180000;
        public string UserAgent = "sifas-mv-poc";

        public void Get(string url, long from, long length, Stream dst, Action<int> onBytes, CancellationToken cancel)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = UserAgent;
            req.Timeout = TimeoutMs; req.ReadWriteTimeout = TimeoutMs;
            req.AutomaticDecompression = DecompressionMethods.None;
            if (length >= 0) req.AddRange(from, from + length - 1);
            using (cancel.Register(() => { try { req.Abort(); } catch { } }))
            using (var resp = (HttpWebResponse)req.GetResponse())
            {
                if (length >= 0 && resp.StatusCode != HttpStatusCode.PartialContent)
                    throw new DownloadException(url + ": server ignored the byte range (HTTP " + (int)resp.StatusCode + ")");
                using (var s = resp.GetResponseStream())
                {
                    var buf = new byte[1 << 16];
                    int n;
                    while ((n = s.Read(buf, 0, buf.Length)) > 0)
                    {
                        cancel.ThrowIfCancellationRequested();
                        dst.Write(buf, 0, n);
                        if (onBytes != null) onBytes(n);
                    }
                }
            }
        }
    }

    public class Fetcher
    {
        public readonly string Cdn;
        public IHttp Http = new HttpWebRequestHttp();
        public int Retries = 2;   // extra attempts per pack before the error reaches the UI

        public Fetcher(string cdn) { Cdn = cdn; }

        /// <summary>mvlib.get_pack: the pack's bytes (from packDir when cached, else the CDN; a metapack is a byte range).
        /// With keep, the pack is stored in packDir (".part" then rename).</summary>
        public byte[] GetPack(PackInfo pack, string packDir, bool keep, Action<int> onBytes, CancellationToken cancel)
        {
            if (packDir != null)
            {
                var cached = Path.Combine(packDir, pack.Name);
                if (File.Exists(cached)) return File.ReadAllBytes(cached);
            }
            var url = Cdn + (pack.Metapack ?? pack.Name);
            // the pack is buffered whole in one byte array (max 2 GB); none of the game's packs comes near that
            if (pack.FileSize < 0 || pack.FileSize > 0x7FFFFFC7) throw new DownloadException(pack.Name + ": " + pack.FileSize + " bytes cannot be buffered");
            Exception last = null;
            for (int attempt = 0; attempt <= Retries; attempt++)
            {
                cancel.ThrowIfCancellationRequested();
                long got = 0;
                try
                {
                    var ms = new MemoryStream((int)pack.FileSize);   // FileSize <= int.MaxValue: checked above
                    Http.Get(url, pack.MetapackOffset, pack.Metapack != null ? pack.FileSize : -1, ms,
                        n => { got += n; if (onBytes != null) onBytes(n); }, cancel);
                    if (ms.Length != pack.FileSize)
                        throw new DownloadException(pack.Name + ": got " + ms.Length + " bytes, expected " + pack.FileSize);
                    // the stream's own buffer when it is exactly the pack (capacity preset to FileSize): no second copy
                    var data = ms.Capacity == ms.Length ? ms.GetBuffer() : ms.ToArray();
                    if (keep && packDir != null)
                    {
                        LibraryManager.WriteAtomic(Path.Combine(packDir, pack.Name), data);   // a failed write leaves no <pack>.part
                    }
                    return data;
                }
                catch (OperationCanceledException) { throw; }
                // Cancel aborts the request (Http.Get): whatever that surfaces as (WebException, IOException from the stream
                // read, a short-read DownloadException) is the cancel, also on the last attempt, not a download error
                catch (Exception e) when (cancel.IsCancellationRequested) { throw new OperationCanceledException("cancelled", e); }
                catch (Exception e)
                {
                    last = e;
                    if (onBytes != null && got > 0) onBytes((int)-got);   // undo this attempt's progress
                }
            }
            throw last as DownloadException ?? new DownloadException(pack.Name + ": " + (last != null ? last.Message : "failed"), last);
        }
    }
}
