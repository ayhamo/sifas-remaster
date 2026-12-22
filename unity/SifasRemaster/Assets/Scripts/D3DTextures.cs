using System.IO;
using UnityEngine;

// Bundles on graphics APIs without ETC (Direct3D: the -force-d3d11 fallback). The library keeps the phone's ETC / ETC2 /
// crunched-ETC textures, which OpenGL samples as they are; Unity's player on D3D cannot unpack them ("Failed to decompress
// ... ETC2 UNorm") and the stage, effects and some member textures stay black. There a bundle with ETC textures is opened
// in memory with those textures decoded to RGBA32 (SifasDownload.BundleConverter.DecodeEtc, native decoder
// Plugins/x86_64/SifasTexDecode.dll). On OpenGL with ETC this is a plain AssetBundle.LoadFromFile.
// OpenGL without ETC (user 12-11, Steam Deck: radeonsi / Mesa, and the AMD Legion Go): Unity reports the ETC formats as not
// supported there, warns "RGBA Compressed ETC2 UNorm format is not supported, decompressing texture", fails the same way
// (307 textures, 2761 mip levels in the Deck's Player.log) and the GPU samples memory nobody wrote: coloured static on the
// stage walls / floor, wrong irises. NVIDIA's OpenGL driver has ETC, so the PC never showed it. So the decode runs on any
// API where Unity says one of the library's ETC formats is missing. -etcdecode (TEST): decode on every API.
public static class D3DTextures
{
    static readonly TextureFormat[] Etc = { TextureFormat.ETC_RGB4, TextureFormat.ETC2_RGB, TextureFormat.ETC2_RGBA1, TextureFormat.ETC2_RGBA8, TextureFormat.ETC_RGB4Crunched, TextureFormat.ETC2_RGBA8Crunched };
    public static readonly bool Active = Decide();
    static bool Decide()
    {
        var api = SystemInfo.graphicsDeviceType;
        bool gl = api == UnityEngine.Rendering.GraphicsDeviceType.OpenGLCore || api == UnityEngine.Rendering.GraphicsDeviceType.OpenGLES3;
        var missing = System.Array.FindAll(Etc, f => !SystemInfo.SupportsTextureFormat(f));
        bool on = !gl || missing.Length > 0 || CmdArgs.Has("-etcdecode");
        Debug.Log("[D3D] ETC decode " + (on ? "on" : "off") + ": " + api + " (" + SystemInfo.graphicsDeviceName + "), "
            + (missing.Length == 0 ? "all ETC formats supported" : "not supported: " + string.Join(", ", missing)) + (CmdArgs.Has("-etcdecode") ? ", -etcdecode" : ""));
        return on;
    }
    public static int Bundles, Textures; public static double Ms;

    public static AssetBundle LoadBundle(string path)
    {
        if (!Active) return AssetBundle.LoadFromFile(path);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        SifasDownload.UnityFsBundle bu;
        int n;
        try
        {
            bu = SifasDownload.UnityFsBundle.Read(File.ReadAllBytes(path));
            n = SifasDownload.BundleConverter.DecodeEtc(bu);
        }
        catch (System.Exception e)
        {
            Debug.LogError("[D3D] ETC decode failed for " + Path.GetFileName(path) + ": " + e.Message);
            return AssetBundle.LoadFromFile(path);
        }
        if (n == 0) { Debug.Log("[D3D] " + Path.GetFileName(path) + ": no ETC textures"); return AssetBundle.LoadFromFile(path); }
        var b = AssetBundle.LoadFromMemory(bu.Write(false));
        Bundles++; Textures += n; Ms += sw.Elapsed.TotalMilliseconds;
        Debug.Log(string.Format("[D3D] {0}: {1} ETC textures to RGBA32 in {2:F0} ms", Path.GetFileName(path), n, sw.Elapsed.TotalMilliseconds));
        return b;
    }
}
