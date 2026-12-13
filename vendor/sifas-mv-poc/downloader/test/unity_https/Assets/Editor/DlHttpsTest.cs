// Runs the downloader inside Unity 2018.4's own Mono runtime (UnityTLS for HTTPS) in a throwaway editor project:
// downloads 12054_1205401 from the CDN with no pack cache into downloader/test_out/cdn_lib.
// Editor: unity-editor -batchmode -nographics -quit -projectPath <copy of this folder> -executeMethod DlHttpsTest.Run
using System;
using System.Threading;
using SifasDownload;
using UnityEngine;

public static class DlHttpsTest
{
    public static void Run()
    {
        try
        {
            var lm = LibraryManager.Open("/work/downloader/index/sifas_dl_index.json", "/work/downloader/test_out/cdn_lib");
            lm.Log = s => Debug.Log(s);
            var plan = lm.Plan(12054, 1205401);
            Debug.Log("[DLTEST] plan " + plan.Key + " " + plan.PacksToDownload.Count + " packs " + MvPlan.SizeText(plan.DownloadBytes));
            long last = -1;
            var t0 = DateTime.Now;
            lm.Run(plan, (d, tot, what) => { long p = tot > 0 ? d * 10 / tot : 10; if (p != last) { last = p; Debug.Log("[DLTEST] " + d + "/" + tot + " " + what); } }, CancellationToken.None);
            Debug.Log("[DLTEST] OK in " + (DateTime.Now - t0).TotalSeconds.ToString("0.0") + " s");
        }
        catch (Exception e) { Debug.Log("[DLTEST] FAILED " + e); }
    }
}
