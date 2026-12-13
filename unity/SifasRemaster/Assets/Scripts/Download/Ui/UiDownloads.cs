// The player side of the in-exe downloader (Scripts/Download, MvApp.Downloads). Game flow (DownloadManager, traced in
// downloader/README.md "Wiring" and the RVAs below):
//  - DownloadManager.<Download>d__11 0x28C7724 switches on PackageDownloader.PreparationStatus: UpToDate -> no UI;
//    ReadyNoDownload / ReadyToCopy / ReadyToSplit -> DownloadPackage without a popup; Ready -> the confirm popup first.
//  - confirm (<>c__DisplayClass11_0.<Download>b__0 0x28C5AC0): MessagePopup, ApplySize(2), SystemFlag; title
//    GetDownloadReadyTitle 0x20E3ECC = m_dic 128 "Download Confirmation"; OK = GetReadyPopupPositiveButtonText 0x20E405C
//    (m_dic 132), Cancel = GetReadyPopupNegativeButtonText 0x20E4150 (m_dic 133); message GetDownloadReadyMessage 0x20E4244 =
//    m_dic_str2 21 (m.download_ready_popup_message_other) formatted with (FileSizeToStringCeil 0x20E4A60 of the size, free
//    storage floor). Cancel (b__1 0x28C5D40) runs onNegative: Launcher.Reboot for the Play path (b__29_1 0x25D236C), nothing
//    for the deck's movie button. The port never reboots: Cancel only closes.
//  - DownloadPackage d__12 0x28C7F10: Operation.Run with a retry callback, Show(progress, type) 0x28C8524 =
//    LoadingManager.ShowAsCoroutine<Downloader>(Micro -> 17 GuardedMicroProgress, FullScreen -> 18 GuardedDownload), wait,
//    Hide.
//  - error (b__0 0x28C5DB0): MessagePopup, title PopupDM.GetDownloadErrorTitleText 0x2333458 (m_dic 373 "Error"), message
//    GetDownloadErrorMessageText 0x2333550 (m_dic 375 "Download error has occurred. Will you retry?"); positive = retry,
//    negative = AbortDownload 0x28C58C4 (hide, abort, Launcher.Reboot). The port: Cancel closes and leaves the library
//    consistent (LibraryManager.Run leaves no .part files; a later Run resumes).
// Traced 2026-11-13 (library/docs/audit2/audit-downloads.md): popup sizes (UiMessagePopup.Show), the ready message template
// (ReadyMessage), the progress widget's value / texts (UiDownloadJob.Update) and the gauge (ShowWidget / SetValue).
// UNTRACED (marked where used): the texts of m.download_ready_popup_message_other and m.download_category_* (data: no m
// dictionary is local; the code around them is traced), the MessagePopup message body layout (the port's text box), the
// GuardedDownload (18) full-screen widget (LoadingDownload prefab, not in the UI export: the micro widget stands in), and
// whether either widget has a cancel button (the port's cancel is CUSTOM, hidden with -originalui).
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using SifasDownload;
using UnityEngine;
using UnityEngine.UI;

// A BasicPopupFrame message popup (the game's MessagePopup): title, a text body, Positive and optional Negative buttons.
// While open it is UiDeckPopups.Current with its back key, so the deck / song select Esc handling targets it; the previous
// popup (the download manager) comes back when it closes.
public static class UiMessagePopup
{
    class Entry { public UiPopup popup; public Action pos, neg; public UiPopup prevCurrent; public Action prevBack; }
    static readonly List<Entry> stack = new List<Entry>();
    // an entry whose popup was destroyed without Close (scene change, MvDeckUi.Back) must not block downloads for the session
    public static bool IsOpen { get { stack.RemoveAll(e => e.popup == null); return stack.Count > 0; } }
    public static readonly Vector2 SizeS = new Vector2(952, 548), SizeM = new Vector2(952, 722);   // PopupDefine S / M

    public static UiPopup Show(string title, string message, string posText, string negText, Action onPos, Action onNeg, Vector2? size = null)
    {
        UiTree ft;
        bool blur = UiDeckPopups.Current == null;   // a popup over another popup does not blur again
        var p = UiPopup.Create("MessagePopup", 7 + stack.Count, blur, out ft);
        if (p == null) { Debug.LogWarning("[DL] popup frame missing: " + title + " / " + message); if (onPos != null) onPos(); return null; }
        ft.SetText("Window/Background/Header/TitleText", title);
        // MessagePopup.Order.ctor 0x27EF4AC Size = 1 (S); OnApply 0x27EE2D4 rootRectTransform.sizeDelta =
        // PopupDefine.GetPopupRectSize(Size), Frame.ApplySize(Size): the confirm calls ApplySize(2) = M 952x722 (SizeM), the
        // error popup keeps S 952x548 (SizeS)
        var bg = ft.Find("Window/Background"); if (bg != null) ((RectTransform)bg.transform).sizeDelta = size ?? SizeS;
        // BasicPopupFrame.ApplyButtonSpacing 0x2BA5754 (size != 3): two buttons = Button2SpacingM 248, else the prefab 8
        var grp = ft.Find("Window/Background/Footer/ButtonGroup"); var hl = grp != null ? grp.GetComponent<HorizontalLayoutGroup>() : null;
        if (hl != null) hl.spacing = negText != null ? 248 : 8;
        foreach (var n in new[] { "ButtonNegativeM", "ButtonOptionalM", "ButtonPositiveM" }) { var g = ft.Find(n); if (g != null) g.SetActive(false); }
        var e = new Entry { popup = p, prevCurrent = UiDeckPopups.Current, prevBack = UiDeckPopups.BackKey };
        e.pos = () => Close(e, onPos);
        if (negText != null) e.neg = () => Close(e, onNeg);
        Button(ft, p, "ButtonPositiveM", posText, e.pos, negText == null);
        if (negText != null) Button(ft, p, "ButtonNegativeM", negText, e.neg, false);
        var content = ft.Find("Window/Background/Content");
        if (content != null)
        {
            var t = new GameObject("Message", typeof(RectTransform)).AddComponent<Text>();
            t.transform.SetParent(content.transform, false);
            var rt = (RectTransform)t.transform; rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one; rt.offsetMin = new Vector2(48, 125); rt.offsetMax = new Vector2(-48, -84);   // between Header (18 + 48) and Footer / Pattern (15 + 102)
            t.font = UiBuilder.GetFont("FOT-SkipStd-B"); t.fontSize = 26; t.alignment = TextAnchor.MiddleCenter; t.supportRichText = true;
            t.color = new Color(0.286f, 0.286f, 0.286f); t.horizontalOverflow = HorizontalWrapMode.Wrap; t.raycastTarget = false;
            t.text = message;
        }
        // BasicPopupFrame.OnCompleteOpen 0x2BA58E4: back key = the first active of Negative, Optional, Positive
        UiDeckPopups.Current = p;
        var back = e.neg ?? e.pos;
        UiDeckPopups.BackKey = () => { if (!p.IsTransitioning && UiSubmitLock.TryLock()) back(); };
        stack.Add(e);
        Debug.Log("[DL] popup \"" + title + "\": " + message.Replace("\n", " | "));
        p.Open();
        return p;
    }

    static void Button(UiTree ft, UiPopup p, string node, string text, Action a, bool single)
    {
        var g = ft.Find(node); if (g == null) return;
        g.SetActive(true);
        if (single) ((RectTransform)g.transform).sizeDelta = new Vector2(408, 72);   // PopupDefine Button1 408x72 (as UiDeckPopups)
        foreach (var t in g.GetComponentsInChildren<Text>(true)) t.text = text;
        ft.OnClick(node, () => { if (!p.IsTransitioning && UiSubmitLock.TryLock()) a(); });   // BasicPopupFrame colleague coolTime 0.2
    }

    static void Close(Entry e, Action then)
    {
        if (e.popup == null || e.popup.IsTransitioning) return;
        // the popup keeps Current / BackKey (its back key is a no-op while it transitions) until its Out animation is over;
        // only then the screen below gets them back, right before the continuation. Handing them back first left ~0.1 s
        // after the submit lock in which Esc closed the manager or the deck under a delete / download about to start.
        e.popup.Close(() =>
        {
            stack.Remove(e);
            UiDeckPopups.Current = e.prevCurrent; UiDeckPopups.BackKey = e.prevBack;
            if (then != null) then();
        });
    }

    // TEST (UiTest popok / popno): press the top popup's Positive / Negative button
    public static void PressTop(bool positive)
    {
        if (stack.Count == 0) { Debug.Log("[DL] no popup to press"); return; }
        var e = stack[stack.Count - 1];
        var a = positive ? e.pos : (e.neg ?? e.pos);
        if (a != null) a();
    }
}

// One download run: progress on the Loading screen's LoadingMicroProgress widget, LibraryManager.Run on a worker thread,
// progress polled in Update, then the error popup with retry, or onDone / onAbort on the main thread.
public class UiDownloadJob : MonoBehaviour
{
    public static UiDownloadJob Running;
    // Worker threads still running. A job destroyed mid-run (its host gone) only cancels its worker, which stops at its next
    // cancel check and may still write files then: Active stays true until it has ended, so no new job and no delete / Gc
    // (which removes files no manifest lists yet) starts beside it.
    static int workers;
    public static bool Active { get { return Running != null || Volatile.Read(ref workers) > 0; } }
    List<MvPlan> plans; int loadingType; Action onDone, onAbort; string label;
    Thread thread; CancellationTokenSource cts;
    bool workerDone = true, destroyed;   // under lk: the worker has ended / OnDestroy ran (whoever is last disposes cts)
    volatile int state;              // 0 running, 1 done, 2 error, 3 cancelled
    readonly object lk = new object();
    long doneBytes, totalBytes; string what = ""; Exception error;
    int packsDone, packTotal;        // download_ls_101 {2}/{3} (the game's receivedFiles / numFiles)
    Text status, statusDetail, totalDetail; RectTransform gauge; Graphic bloom; GameObject cancelButton;
    float started;

    // the confirm step of <Download>d__11 0x28C7724, then the run
    public static void Confirm(List<MvPlan> plans, int loadingType, string label, Action onDone, Action onAbort)
    {
        // every caller gets one of its two callbacks (one waiting on them to re-enable its UI would hang otherwise)
        if (Active) { Debug.Log("[DL] a download is already running"); if (onAbort != null) onAbort(); return; }
        plans = plans.Where(p => p != null && !p.NothingToDo).ToList();
        if (plans.Count == 0) { Debug.Log("[DL] " + label + ": up to date, nothing to download"); if (onDone != null) onDone(); return; }   // UpToDate: no UI
        long bytes = MvPlan.UniqueBytes(plans);   // a pack two plans share counts once
        var missing = plans.SelectMany(p => p.Missing).Distinct().ToList();
        Debug.Log("[DL] " + label + ": " + plans.Count + " plan(s), " + plans.Sum(p => p.Files.Count(f => !f.Local)) + " files, " + plans.Sum(p => p.PacksToDownload.Count) + " packs, " + bytes + " bytes" + (missing.Count > 0 ? ", " + missing.Count + " assets not in the index" : ""));
        if (bytes == 0) { Begin(plans, loadingType, label, onDone, onAbort); return; }   // ReadyNoDownload-like: no popup
        UiMessagePopup.Show(UiStrings.Dic(128) ?? "Download Confirmation", ReadyMessage(plans, bytes), UiStrings.Dic(132) ?? "OK", UiStrings.Dic(133) ?? "Cancel",
            () => Begin(plans, loadingType, label, onDone, onAbort),
            () => { Debug.Log("[DL] " + label + ": cancelled at the confirmation (the game reboots here on the Play path; the port only closes)"); if (onAbort != null) onAbort(); },
            UiMessagePopup.SizeM);
    }

    // DownloadDM.GetDownloadReadyMessage 0x20E4244: m_dic_str3 13 k.download_ready_popup_message_categories_1 (local) with
    // {0} = m_dic_str2 21 m.download_ready_popup_message_other (FileSizeToStringCeil 0x20E4A60 of the total, FileSizeToStringFloor
    // of DeviceInfo.Storage << 10), {1} = "\n".Join of the m_dic_download category lines by priority (each with the
    // category's FileSizeToStringCeil), {2} = the additional texts ("\n\n" + joined; none for MV / outfit data).
    // UNTRACED (data, not code): the m dictionary is not local, so the texts of m.download_ready_popup_message_other and of
    // the m.download_category_* lines are stand-ins carrying the traced arguments. Jigbox <size value="18"> -> uGUI <size=18>.
    static string ReadyMessage(List<MvPlan> plans, long bytes)
    {
        string free = null;
        try { var root = Path.GetPathRoot(Path.GetFullPath(MvApp.LibraryDir)); free = FloorMb(new DriveInfo(root).AvailableFreeSpace); } catch { }
        string other = "Data will be downloaded. Is that all right?\n<size=20>Download size: " + MvPlan.SizeText(bytes) + (free != null ? "   Free storage: " + free : "") + "</size>";
        long suits = 0, mvs = 0;
        foreach (var p in plans) { if (p.Key != null && p.Key.StartsWith("extras/suit", StringComparison.OrdinalIgnoreCase)) suits += p.DownloadBytes; else mvs += p.DownloadBytes; }
        var cats = new List<string>();
        if (mvs > 0) cats.Add("MV data: " + MvPlan.SizeText(mvs));       // category 0 live (priority order)
        if (suits > 0) cats.Add("Outfits: " + MvPlan.SizeText(suits));   // category 3 suit
        var tpl = UiStrings.Raw("download_ready_popup_message_categories_1");
        if (tpl == null) return other + "\n\n" + string.Join("\n", cats.ToArray());
        tpl = System.Text.RegularExpressions.Regex.Replace(tpl, "<size value=\"(\\d+)\">", "<size=$1>");
        try { return UiStrings.Clean(string.Format(tpl, other, string.Join("\n", cats.ToArray()), "")); }
        catch (FormatException) { return other; }
    }

    static string FloorMb(long bytes) { long c = bytes * 100 >> 20; return (c / 100) + "." + (c % 100).ToString("00") + " MB"; }

    static void Begin(List<MvPlan> plans, int loadingType, string label, Action onDone, Action onAbort)
    {
        var go = new GameObject("DownloadJob");
        var j = go.AddComponent<UiDownloadJob>();
        j.plans = plans; j.loadingType = loadingType; j.label = label; j.onDone = onDone; j.onAbort = onAbort;
        Running = j;
        j.Run();
    }

    void Run()
    {
        ShowWidget(true);
        if (cts != null) cts.Dispose();   // a retry: the previous worker has ended (state 2)
        cts = new CancellationTokenSource(); state = 0; error = null; started = Time.realtimeSinceStartup;
        lock (lk) workerDone = false;
        var src = cts;
        lock (lk) { doneBytes = 0; totalBytes = MvPlan.UniqueBytes(plans); what = "start"; packsDone = 0; packTotal = plans.SelectMany(p => p.PacksToDownload).Select(k => k.Id).Distinct().Count(); }
        var lm = MvApp.Downloads; var token = cts.Token;
        Debug.Log("[DL] " + label + ": start (" + MvPlan.SizeText(totalBytes) + ")");
        thread = new Thread(() =>
        {
            try
            {
                long finished = 0;
                for (int i = 0; i < plans.Count; i++)
                {
                    var p = plans[i]; long before = finished;
                    long rest = plans.Skip(i + 1).Sum(x => x.DownloadBytes);
                    lm.Run(p, (d, t, w) =>
                    {
                        lock (lk)
                        {
                            // a pack is received when the run moves on from its "download <pack>" step
                            if (what.StartsWith("download ") && w != what && packsDone < packTotal) packsDone++;
                            doneBytes = before + d; totalBytes = before + t + rest; what = w;
                        }
                    }, token);
                    lock (lk) finished = doneBytes;
                }
                lock (lk) what = "suits.json";
                lm.UpdateSuitsJson();
                state = 1;
            }
            catch (OperationCanceledException) { state = 3; }
            catch (Exception e) { error = e; state = 2; }
            finally
            {
                lock (lk) { workerDone = true; if (destroyed) { src.Dispose(); cts = null; } }
                Interlocked.Decrement(ref workers);
            }
        }) { IsBackground = true, Name = "SifasDownload" };
        Interlocked.Increment(ref workers);
        thread.Start();
    }

    void ShowWidget(bool show)
    {
        var w = UiLoading.MicroProgress(show, loadingType == UiLoading.GuardedDownload ? UiLoading.GuardedDownload : UiLoading.GuardedMicroProgress);
        if (!show) { if (cancelButton != null) Destroy(cancelButton); cancelButton = null; return; }
        if (w == null) return;
        Func<string, Text> txt = n => { var t = w.transform.Find("GaugeContainer/" + n); return t != null ? t.GetComponent<Text>() : null; };
        status = txt("StatusDescription"); statusDetail = txt("StatusProgressDetail"); totalDetail = txt("TotalProgressDetail");
        // ProductStripeGauge (export: fillMethod 0, fillOrigin 0, target = FillRect/Foreground). HorizontalGaugeView.InitView
        // 0x327073C sets the target's pivot x to 0; UpdateView 0x3270870 RectTransformUtils.SetSize(target, fillRect.rect.width *
        // value, height). The port's anchors (0..value, offsets 0) give the same rect.
        var fg = w.transform.Find("GaugeContainer/StripeGaugeS/FillRect/Foreground"); gauge = fg != null ? (RectTransform)fg : null;
        var bl = fg != null ? fg.Find("Bloom") : null; bloom = bl != null ? bl.GetComponent<Graphic>() : null;
        SetValue(0);
        if (!MvSettings.OriginalUi) cancelButton = CancelButton(w.transform.Find("GaugeContainer") ?? w.transform);
    }

    // CUSTOM (not traced in the game, -originalui hides it): a Cancel button above the progress box; Esc does the same
    GameObject CancelButton(Transform parent)
    {
        var go = new GameObject("CustomCancelButton", typeof(RectTransform), typeof(Image), typeof(Button));
        go.transform.SetParent(parent, false);
        var rt = (RectTransform)go.transform; rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(1, 1); rt.anchoredPosition = new Vector2(0, 64); rt.sizeDelta = new Vector2(150, 52);
        var img = go.GetComponent<Image>(); img.sprite = UiBuilder.GetSprite("ui_livepreparation_btn_01"); if (img.sprite == null) img.color = new Color(1, 1, 1, 0.95f);
        var b = UiBuilder.NoTint(go.GetComponent<Button>()); b.targetGraphic = img;
        var t = new GameObject("Label", typeof(RectTransform)).AddComponent<Text>(); t.transform.SetParent(go.transform, false);
        var trt = (RectTransform)t.transform; trt.anchorMin = Vector2.zero; trt.anchorMax = Vector2.one; trt.sizeDelta = Vector2.zero;
        t.font = UiBuilder.GetFont("FOT-SkipStd-B"); t.fontSize = 20; t.alignment = TextAnchor.MiddleCenter; t.raycastTarget = false; t.color = new Color(0.235f, 0.235f, 0.302f);
        t.text = UiStrings.Dic(133) ?? "Cancel";
        b.onClick.AddListener(() => { if (UiSubmitLock.TryLock()) Cancel(); });
        return go;
    }

    public void Cancel()
    {
        if (state != 0 || cts == null) return;
        Debug.Log("[DL] " + label + ": cancel requested");
        cts.Cancel();
    }

    void SetValue(float v)
    {
        if (gauge != null) { gauge.anchorMin = new Vector2(0, 0); gauge.anchorMax = new Vector2(Mathf.Clamp01(v), 1); gauge.offsetMin = gauge.offsetMax = Vector2.zero; }
        // ProductStripeGauge.UpdateView 0x237D4D4 (showBloom): Bloom alpha = Clamp01(gauge width * value * 0.5 / (bloom width * 0.25))
        if (bloom != null && gauge != null && gauge.parent != null)
        {
            float bw = bloom.rectTransform.rect.width, gw = ((RectTransform)gauge.parent).rect.width;
            var c = bloom.color; c.a = bw > 0 ? Mathf.Clamp01(gw * Mathf.Clamp01(v) * 0.5f / (bw * 0.25f)) : 0f; bloom.color = c;
        }
    }

    void Update()
    {
        if (state == 4) return;   // handled: the error popup is open (or the object is being destroyed); not again every frame
        long d, t; string w; int pd, pt;
        lock (lk) { d = doneBytes; t = totalBytes; w = what; pd = packsDone; pt = packTotal; }
        float v = t > 0 ? (float)((double)d / t) : 0f;
        bool downloading = w.StartsWith("download "), processing = w.StartsWith("convert") || w == "suits.json";
        // LoadingManager <>c__DisplayClass17_0.b__1 0x2B32734 feeds LoadingMicroProgress.UpdateView 0x2793198 with
        // (TotalProgress, StatusDescription, StatusProgressDetail, TotalProgressDetail) of DownloadPackageOperationMain.
        // get_TotalProgress 0x2B98AB0: NotRun 0, GetPackUrl 0.01, DownloadRun 0.02 + 0.9498 * download progress,
        // DownloadRunEnd 0.9699, SplitMetaPacks 0.97 + 0.0098 * split progress, SplitMetaPacksEnd 0.9799; finished = 1.
        float g = state == 1 ? 1f : w == "start" && d == 0 ? 0.01f : w == "suits.json" ? 0.9799f : w == "done" ? 0.9699f : 0.02f + 0.9498f * v;
        SetValue(g);
        // get_StatusDescription 0x2B988B8 -> DownloadDM.GetDownloadStateText 0x20E3CB8 (DownloadState -> m_dic 115..123 =
        // download_ls_102_1..9). The port's steps: "start" = NotRun 102_1, a pack download = DownloadRun 102_4, a plan's
        // "done" = DownloadRunEnd 102_5, converting / suits.json = SplitMetaPacks 102_6 (the port converts per pack), done =
        // Finished 102_9.
        string sk = state == 1 ? "download_ls_102_9" : processing ? "download_ls_102_6" : w == "done" ? "download_ls_102_5"
            : downloading || d > 0 ? "download_ls_102_4" : "download_ls_102_1";
        if (status != null) status.text = UiStrings.Get(sk) ?? (sk.EndsWith("9") ? "Download Complete" : sk.EndsWith("6") ? "Processing files..."
            : sk.EndsWith("5") ? "Data download complete." : sk.EndsWith("4") ? "Downloading data..." : "Setting up...");
        // DownloadRun: GetStatusProgressDetailDownloadRunText 0x20E4FD4 = download_ls_101 "{0} / {1} ({2}/{3})" with
        // FileSizeToStringFloor(received), FileSizeToStringCeil(total), receivedFiles, numFiles; SplitMetaPacks:
        // GetStatusProgressDetailSplitMetaPacksText 0x20E50B8 = download_ls_104 "{0} / {1}" (done / numFiles). The other states'
        // text was not decompiled (get_StatusProgressDetail 0x2B988F0 timed out in Ghidra): empty here.
        if (statusDetail != null) statusDetail.text = state == 1 ? ""
            : downloading ? string.Format(UiStrings.Get("download_ls_101") ?? "{0} / {1} ({2}/{3})", FloorMb(d), MvPlan.SizeText(t), pd, pt)
            : processing ? string.Format(UiStrings.Get("download_ls_104") ?? "{0} / {1}", pd, pt) : "";
        // TotalProgressDetail 0x2B98A6C / GetTotalProgressDetailText 0x20E5168: p = clamp(0, 10000, (int)(value * 10000 + 0.5))
        int pc = Mathf.Clamp((int)(g * 10000 + 0.5f), 0, 10000); if (totalDetail != null) totalDetail.text = string.Format(UiStrings.Get("download_ls_103") ?? "{0}.{1:00}%", pc / 100, pc % 100);
        if (state == 0 && Input.GetKeyDown(KeyCode.Escape) && !MvSettings.OriginalUi) Cancel();   // CUSTOM
        if (state == 0) return;
        int s = state; state = 4;   // handled
        ShowWidget(false);
        float secs = Time.realtimeSinceStartup - started;
        if (s == 1)
        {
            Debug.Log("[DL] " + label + ": done, " + MvPlan.SizeText(d) + " in " + secs.ToString("F1") + " s");
            Finish(); if (onDone != null) onDone();
        }
        else if (s == 3)
        {
            Debug.Log("[DL] " + label + ": cancelled after " + secs.ToString("F1") + " s (finished files kept, no .part left)");
            Finish(); if (onAbort != null) onAbort();
        }
        else
        {
            var e = error;
            if (e is DownloadException) Debug.LogWarning("[DL] " + label + ": download error: " + e.Message);
            else Debug.LogError("[DL] " + label + ": unexpected error (bug): " + e);
            UiMessagePopup.Show(UiStrings.Dic(373) ?? "Error", UiStrings.Dic(375) ?? "Download error has occurred. Will you retry?",
                UiStrings.Dic(132) ?? "OK", UiStrings.Dic(133) ?? "Cancel",
                () => { Debug.Log("[DL] " + label + ": retry"); Run(); },
                () => { Debug.Log("[DL] " + label + ": aborted after the error (the game reboots here; the port only closes)"); Finish(); if (onAbort != null) onAbort(); });
        }
    }

    void Finish() { if (Running == this) Running = null; Destroy(gameObject); }

    // a running worker gets the cancel and checks it at its next step (Active stays true until it has ended; it then releases
    // the token source); an ended one's token source is released here
    void OnDestroy()
    {
        lock (lk)
        {
            destroyed = true;
            if (cts != null) { if (!workerDone) cts.Cancel(); else { cts.Dispose(); cts = null; } }
        }
        if (Running == this) Running = null;
    }
}

// CUSTOM (not in the game; -originalui hides its button): the download manager, reached from the song select's "Downloads"
// button. Two tabs:
//  - MVs: one row per song (its stages as chips: stage, size, Delete), sorted by song or by size; a chip asks, then
//    LibraryManager.Delete (manifest + files no other manifest uses), Gc, UpdateSuitsJson.
//  - Outfits: per member (by group, with the member icon) how many of the member's m_suit outfits are on disk and how many
//    were downloaded separately (win/extras/suits) with their size; per member "Download N" (PlanSuits of the missing ones)
//    and "Delete N" (DeleteSuits of the separate ones; files an MV also uses stay); "Download all" / "Delete all" on top.
public static class UiDownloadManager
{
    public static UiPopup Current;
    static RectTransform listContent; static ScrollRect scroll; static Text header, toolbarText; static Action changed;
    static List<Row> rows = new List<Row>();
    class Row { public string key, song, stage; public long size, frees, manifest; public int order, position; public bool movie; public List<string> files; }
    static Dictionary<string, long> fileSizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
    const string SuitsKey = "extras/suits";
    static int tab; static bool sortBySize;
    static int show;   // MVs tab: 0 on disk, 1 not downloaded, 2 all
    static readonly string[] ShowNames = { "On disk", "Not downloaded", "All" };
    static readonly GameObject[] tabs = new GameObject[2];
    static GameObject sortButton, showButton, allOutfits, deleteAllOutfits;
    static readonly Color Ink = new Color(0.235f, 0.235f, 0.302f), Grey = new Color(0.55f, 0.55f, 0.6f), Orange = new Color(1f, 0.72f, 0.25f);

    public static UiPopup Open(Action onChanged)
    {
        var lm = MvApp.Downloads;
        if (MvSettings.OriginalUi || Current != null || lm == null || UiDeckPopups.Current != null) return null;
        changed = onChanged;
        UiTree ft;
        var p = UiPopup.Create("DownloadManagerPopup", 5, true, out ft); if (p == null) return null;
        Current = p;
        ft.SetText("Window/Background/Header/TitleText", "Downloads");
        var bg = ft.Find("Window/Background"); if (bg != null) ((RectTransform)bg.transform).sizeDelta = new Vector2(1312, 722);   // PopupDefine L
        foreach (var n in new[] { "ButtonNegativeM", "ButtonOptionalM", "ButtonPositiveM" }) { var g = ft.Find(n); if (g != null) g.SetActive(false); }
        var close = ft.Find("ButtonNegativeM");
        // closed mid-scan: ScanDone (a coroutine of this popup) never runs, so the scan flag is dropped here
        // Current / BackKey are handed back only when the Out animation is over (as UiMessagePopup.Close): a second Esc during
        // the 0.3 s then hits this popup's BackKey (a no-op while it transitions), not the screen below (song select Quit)
        Action doClose = () => { if (p.IsTransitioning) return; p.Close(() => { if (UiDeckPopups.Current == p) { UiDeckPopups.Current = null; UiDeckPopups.BackKey = null; } Current = null; scanGen++; Scanning = false; }); };
        if (close != null)
        {
            close.SetActive(true); ((RectTransform)close.transform).sizeDelta = new Vector2(408, 72);
            foreach (var t in close.GetComponentsInChildren<Text>(true)) t.text = UiStrings.Dic(690022) ?? "Close";
            ft.OnClick("ButtonNegativeM", () => { if (UiSubmitLock.TryLock()) doClose(); });
        }
        UiDeckPopups.Current = p; UiDeckPopups.BackKey = () => { if (UiSubmitLock.TryLock()) doClose(); };

        var content = ft.Find("Window/Background/Content");
        if (content != null)
        {
            var ct = content.transform;
            // tabs (top left) and the library total (top right)
            for (int i = 0; i < 2; i++) { int k = i; tabs[i] = TopButton(ct, i == 0 ? "MvsTab" : "OutfitsTab", new Vector2(32 + i * 248, -78), new Vector2(240, 56), i == 0 ? "MVs" : "Outfits", 24, () => SetTab(k)); }
            header = MakeText(ct, "Header", 20, TextAnchor.MiddleRight);
            Place(header.transform, new Vector2(1, 1), new Vector2(-32, -78), new Vector2(560, 56));
            // toolbar: summary (left), the tab's buttons (right)
            toolbarText = MakeText(ct, "Toolbar", 20, TextAnchor.MiddleLeft); toolbarText.color = Grey;
            Place(toolbarText.transform, new Vector2(0, 1), new Vector2(40, -146), new Vector2(760, 40));
            sortButton = TopButton(ct, "SortButton", new Vector2(-32, -146), new Vector2(200, 40), "", 18, () => { sortBySize = !sortBySize; Rebuild(); }, true);
            showButton = TopButton(ct, "ShowButton", new Vector2(-244, -146), new Vector2(270, 40), "", 18, () => { show = (show + 1) % 3; Rebuild(); if (scroll != null) scroll.verticalNormalizedPosition = 1f; }, true);
            deleteAllOutfits = TopButton(ct, "DeleteAllOutfitsButton", new Vector2(-32, -146), new Vector2(180, 40), "Delete all", 18, () => RequestDelete(SuitsKey), true);
            allOutfits = TopButton(ct, "DownloadAllOutfitsButton", new Vector2(-224, -146), new Vector2(290, 40), "Download all (...)", 18, RequestAllOutfits, true);
            var sv = new GameObject("List", typeof(RectTransform), typeof(RectMask2D), typeof(UiRaycastArea), typeof(ScrollRect));
            sv.transform.SetParent(ct, false);
            var srt = (RectTransform)sv.transform; srt.anchorMin = Vector2.zero; srt.anchorMax = Vector2.one; srt.offsetMin = new Vector2(32, 125); srt.offsetMax = new Vector2(-32, -192);
            var c = new GameObject("Content", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
            c.transform.SetParent(sv.transform, false);
            listContent = (RectTransform)c.transform; listContent.anchorMin = new Vector2(0, 1); listContent.anchorMax = new Vector2(1, 1); listContent.pivot = new Vector2(0.5f, 1); listContent.sizeDelta = Vector2.zero;
            var lay = c.GetComponent<VerticalLayoutGroup>(); lay.spacing = 6; lay.childControlHeight = true; lay.childControlWidth = true; lay.childForceExpandHeight = false; lay.childForceExpandWidth = true;
            c.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            scroll = sv.GetComponent<ScrollRect>(); scroll.content = listContent; scroll.horizontal = false; scroll.vertical = true; scroll.viewport = srt;
            scroll.movementType = ScrollRect.MovementType.Elastic; scroll.elasticity = 0.1f; scroll.scrollSensitivity = 30f;
        }
        Refresh();
        p.Open();
        return p;
    }

    public static void SetTab(int i)
    {
        if (tab == i && Current != null) return;
        tab = i; Refresh();
        if (scroll != null) scroll.verticalNormalizedPosition = 1f;
    }

    // ---- building blocks ----
    static void Place(Transform t, Vector2 anchor, Vector2 pos, Vector2 size)
    {
        var rt = (RectTransform)t; rt.anchorMin = rt.anchorMax = rt.pivot = anchor; rt.anchoredPosition = pos; rt.sizeDelta = size;
    }

    static GameObject TopButton(Transform parent, string name, Vector2 pos, Vector2 size, string label, int fontSize, Action onClick, bool right = false)
    {
        var b = MakeButton(parent, name, label, fontSize, onClick);
        Place(b.transform, right ? new Vector2(1, 1) : new Vector2(0, 1), pos, size);
        return b;
    }

    static GameObject MakeButton(Transform parent, string name, string label, int fontSize, Action onClick)
    {
        var bgo = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
        bgo.transform.SetParent(parent, false);
        var img = bgo.GetComponent<Image>(); img.sprite = UiBuilder.GetSprite("ui_livepreparation_btn_01"); if (img.sprite == null) img.color = new Color(0.9f, 0.9f, 0.95f);
        var b = UiBuilder.NoTint(bgo.GetComponent<Button>()); b.targetGraphic = img;
        var bl = MakeText(bgo.transform, "Label", fontSize, TextAnchor.MiddleCenter); var blr = (RectTransform)bl.transform; blr.anchorMin = Vector2.zero; blr.anchorMax = Vector2.one; blr.sizeDelta = Vector2.zero;
        bl.color = Ink; bl.text = label;
        b.onClick.AddListener(() => { if (UiSubmitLock.TryLock()) onClick(); });
        return bgo;
    }

    static void Highlight(GameObject b, bool on)
    {
        if (b == null) return;
        b.GetComponent<Image>().color = on ? Orange : Color.white;
        var t = b.GetComponentInChildren<Text>(true); if (t != null) t.color = on ? Color.white : Ink;
    }

    static void SetLabel(GameObject b, string s) { if (b == null) return; var t = b.GetComponentInChildren<Text>(true); if (t != null) t.text = s; }

    static Text MakeText(Transform parent, string name, int size, TextAnchor align)
    {
        var t = new GameObject(name, typeof(RectTransform)).AddComponent<Text>();
        t.transform.SetParent(parent, false);
        t.font = UiBuilder.GetFont("FOT-SkipStd-B"); t.fontSize = size; t.alignment = align; t.raycastTarget = false;
        t.color = new Color(0.286f, 0.286f, 0.286f); t.horizontalOverflow = HorizontalWrapMode.Overflow; t.verticalOverflow = VerticalWrapMode.Overflow; t.lineSpacing = 0.8f;
        return t;
    }

    static GameObject RowBase(string name, float height, float alpha = 0.85f)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(LayoutElement));
        go.transform.SetParent(listContent, false);
        go.GetComponent<LayoutElement>().preferredHeight = height;
        go.GetComponent<Image>().color = new Color(1f, 1f, 1f, alpha);
        return go;
    }

    static Text Fill(Transform parent, string name, int size, TextAnchor align, float x0, float x1, float left, float right)
    {
        var t = MakeText(parent, name, size, align);
        var rt = (RectTransform)t.transform; rt.anchorMin = new Vector2(x0, 0); rt.anchorMax = new Vector2(x1, 1); rt.offsetMin = new Vector2(left, 0); rt.offsetMax = new Vector2(-right, 0);
        return t;
    }

    // ---- data ----
    // sizes on disk: every file a manifest references (stage, members, timeline, audio), counted once per MV; "frees" = the
    // files no other manifest (MV or extras) references, plus the manifest itself. Runs on a worker thread (Refresh): file
    // and directory reads only; the song list and the video stage name are read on the main thread first.
    class ScanResult { public List<Row> rows; public Dictionary<string, long> sizes; public long total; public int mvs; public double ms; }
    static ScanResult Scan(LibraryManager lm, List<SongSelectUi.Song> songs, string videoName)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var byKey = lm.MvFiles();
        var refCount = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var extras = Path.Combine(lm.WinDir, "extras");
        var lists = byKey.Values.ToList();
        if (Directory.Exists(extras)) foreach (var d in Directory.GetDirectories(extras)) { var f = lm.TryManifestFiles(d); if (f != null) lists.Add(f); }
        lists.AddRange(lm.ArcadeMvFiles().Values);   // the arcade-only songs' donor bundles stay on a Delete (Gc): not freed
        foreach (var l in lists) foreach (var f in l.Distinct(StringComparer.OrdinalIgnoreCase)) { int n; refCount.TryGetValue(f, out n); refCount[f] = n + 1; }
        var sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        Func<string, long> size = f => { long s; if (!sizes.TryGetValue(f, out s)) { var fi = new FileInfo(f); sizes[f] = s = fi.Exists ? fi.Length : 0; } return s; };
        var rows = new List<Row>();
        foreach (var kv in byKey)
        {
            var r = new Row { key = kv.Key, song = "Not in the song list: " + kv.Key, stage = "", order = int.MaxValue };   // e.g. a hand-made test MV
            // a 2D song's full audio (<live>_audio, UiSongDownloads.SongDir / Planner.PlanSong) is no mvs entry: its song by live id
            int audioLive;
            if (kv.Key.EndsWith("_audio") && int.TryParse(kv.Key.Substring(0, kv.Key.Length - 6), out audioLive))
            {
                var so = songs.FirstOrDefault(x => x.liveId == audioLive);
                if (so != null) { r.song = so.name; r.order = so.liveId; r.stage = "Song audio"; }
            }
            for (int i = 0; i < songs.Count && r.order == int.MaxValue; i++)
            {
                var mv = songs[i].mvs.FirstOrDefault(m => m.S("dir") == kv.Key); if (mv == null) continue;
                r.song = songs[i].name; r.order = songs[i].liveId; r.position = (int)mv.N("position");
                r.movie = mv.S("kind") == "video"; r.stage = r.movie ? videoName : (mv.S("stage_name") ?? "");
                break;
            }
            var man = new FileInfo(Path.Combine(Path.Combine(Path.Combine(lm.WinDir, "mvs"), kv.Key), "manifest.json"));
            foreach (var f in kv.Value.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                long s = size(f); r.size += s;
                if (refCount[f] <= 1 && !SifasDownload.AudioPaths.AlwaysKept(Path.GetFileName(f))) r.frees += s;
            }
            r.size += man.Length; r.frees += man.Length; r.manifest = man.Length; r.files = kv.Value.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            rows.Add(r);
        }
        rows = rows.OrderBy(r => r.order).ThenBy(r => r.position).ThenBy(r => r.key).ToList();
        // outfits downloaded outside an MV ("Download all"); Delete all = DeleteSuits(null)
        var extraSuits = lm.ExtraSuits();
        var sdir = Path.Combine(extras, "suits");
        // the outfit view models "Download all" fetched (extras/suit_views) belong to the same row: Delete all removes them too
        var vdir = Path.GetDirectoryName(lm.SuitViewsManifestPath);
        var sfiles = extraSuits.Count > 0 ? lm.TryManifestFiles(sdir) : null;
        var vfiles = lm.TryManifestFiles(vdir);
        if (sfiles != null || vfiles != null)
        {
            var r = new Row { key = SuitsKey, song = "All " + extraSuits.Count + " outfits downloaded separately" + (vfiles != null ? " (+ view models)" : ""), stage = "", order = -1 };
            // a file both lists reference counts once here; it is freed only when no MV uses it
            var own = (sfiles ?? new List<string>()).Concat(vfiles ?? new List<string>()).ToList();
            var ownCount = own.GroupBy(f => f, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
            foreach (var f in own.Distinct(StringComparer.OrdinalIgnoreCase)) { long s = size(f); r.size += s; if (refCount[f] <= ownCount[f]) r.frees += s; }
            foreach (var m in new[] { Path.Combine(sdir, "manifest.json"), lm.SuitViewsManifestPath }) { var man = new FileInfo(m); if (man.Exists) { r.size += man.Length; r.frees += man.Length; } }
            rows.Insert(0, r);
        }
        long total = 0;   // library/win on disk (every file, not only the referenced ones)
        if (Directory.Exists(lm.WinDir)) foreach (var f in Directory.GetFiles(lm.WinDir, "*", SearchOption.AllDirectories)) total += new FileInfo(f).Length;
        return new ScanResult { rows = rows, sizes = sizes, total = total, mvs = byKey.Count, ms = sw.Elapsed.TotalMilliseconds };
    }

    static string Gb(long b) { return b >= (1L << 30) ? (b / (double)(1L << 30)).ToString("F2") + " GB" : MvPlan.SizeText(b); }

    // A-19: the scan (0.6-0.8 s for 335 MVs, plus the walk of library/win for the total) ran on the main thread at every open,
    // tab, sort and delete. Now on a worker; the list is rebuilt when it is done, and a newer Refresh supersedes an older scan.
    static int scanGen; static long lastTotal = -1;
    public static bool Scanning { get; private set; }
    static int planWorkers;   // Outfits tab plan threads still running (PlanOutfitsCo; counted by the thread, so a closed popup cannot strand it)
    // a scan or an outfit plan is reading the library on a worker: deletes and downloads wait for it (a file deleted under the
    // scan failed it, "scan failed" until the next Refresh; a plan next to a download worker read half-written files)
    static bool Reading { get { return Scanning || System.Threading.Volatile.Read(ref planWorkers) > 0; } }
    public static void Refresh()
    {
        if (Current == null || listContent == null) return;
        var lm = MvApp.Downloads; var songs = SongSelectUi.LoadSongs(); var videoName = UiStrings.Dic(120035) ?? "Video Clip";
        int gen = ++scanGen; Scanning = true;
        if (lastTotal < 0) { header.text = "Total on disk: ...  <size=16>(library/win)</size>"; toolbarText.text = "Reading the library..."; }
        var task = System.Threading.Tasks.Task.Run(() => Scan(lm, songs, videoName));
        Current.StartCoroutine(ScanDone(gen, task));
    }
    static IEnumerator ScanDone(int gen, System.Threading.Tasks.Task<ScanResult> task)
    {
        while (!task.IsCompleted) yield return null;
        if (gen != scanGen) yield break;   // superseded
        Scanning = false;
        if (Current == null || listContent == null) yield break;   // the manager closed
        if (task.IsFaulted) { Debug.LogError("[DL] manager: scan failed (a manifest could not be read): " + task.Exception); rows = new List<Row>(); fileSizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase); lastTotal = 0; }
        else { var s = task.Result; rows = s.rows; fileSizes = s.sizes; lastTotal = s.total; Debug.Log("[DL] manager: " + s.mvs + " MVs scanned in " + (s.ms / 1000.0).ToString("F2") + " s (worker)"); }
        Rebuild();
    }
    // the list from the last scan (a sort or show change needs no new scan)
    static void Rebuild()
    {
        if (Current == null || listContent == null) return;
        long total = Math.Max(0, lastTotal);
        int mvs = rows.Count(r => r.key != SuitsKey);
        header.text = "Total on disk: " + Gb(total) + "  <size=16>(library/win)</size>";
        Debug.Log("[DL] manager: " + mvs + " MVs" + (rows.Count > mvs ? " + separate outfits" : "") + ", library/win " + total + " bytes, tab " + tab);
        for (int i = 0; i < 2; i++) Highlight(tabs[i], i == tab);
        sortButton.SetActive(tab == 0); showButton.SetActive(tab == 0); allOutfits.SetActive(tab == 1); deleteAllOutfits.SetActive(false);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        foreach (Transform c in listContent) UnityEngine.Object.Destroy(c.gameObject);
        if (tab == 0) BuildMvs();
        else { toolbarText.text = "Checking outfits..."; PlanOutfits(); }
        // the rows are made again on each scan, sort, show and tab change (user actions only, never per frame): the cost is logged
        Debug.Log("[DL] manager: list rows " + listContent.childCount + " (old ones go at the frame end), built in " + sw.Elapsed.TotalMilliseconds.ToString("F1") + " ms");
    }

    // ---- MVs tab ----
    static void BuildMvs()
    {
        var mvRows = rows.Where(r => r.key != SuitsKey).ToList();
        SetLabel(sortButton, "Sort: " + (sortBySize ? "Size" : "Song"));
        SetLabel(showButton, "Show: " + ShowNames[show]);
        sortButton.SetActive(show != 1);   // nothing on disk to size in the not-downloaded view
        var songs = mvRows.GroupBy(r => r.order == int.MaxValue ? "?" + r.key : r.order.ToString()).Select(g => g.ToList()).ToList();
        // not downloaded: every 3D stage of a listed song with no manifest on disk (arcade-only songs live outside the library)
        var missing = SongSelectUi.LoadSongs().Where(s => !Path.IsPathRooted(s.mvs.Select(m => m.S("dir") ?? "").FirstOrDefault() ?? ""))
            .Select(s => new KeyValuePair<SongSelectUi.Song, List<Dictionary<string, object>>>(s, UiSongDownloads.Missing(s)))
            .Where(kv => kv.Value.Count > 0).OrderBy(kv => kv.Key.liveId).ToList();
        int nMissing = missing.Sum(kv => kv.Value.Count);
        int nMvs = mvRows.Count(r => !r.key.EndsWith("_audio"));   // a 2D song's audio row is on disk but is no MV
        toolbarText.text = show == 1 ? nMissing + " MVs of " + missing.Count + " songs not downloaded"
            : nMvs + " MVs of " + songs.Count + " songs on disk" + (show == 2 ? ", " + nMissing + " not downloaded" : "");
        // by the size shown in the row (SongBytes: shared files once), not the sum of the stages
        songs = sortBySize ? songs.OrderByDescending(g => SongBytes(g)).ToList() : songs.OrderBy(g => g[0].order).ThenBy(g => g[0].key).ToList();
        if (show == 2 && !sortBySize)
        {   // one list in song order: a song can have stages on disk and stages missing
            var byLive = missing.ToDictionary(kv => kv.Key.liveId, kv => kv);
            var done = new HashSet<int>();
            foreach (var g in songs)
            {
                AddSongRow(g);
                KeyValuePair<SongSelectUi.Song, List<Dictionary<string, object>>> m;
                if (byLive.TryGetValue(g[0].order, out m)) { AddMissingRow(m.Key, m.Value); done.Add(g[0].order); }
            }
            foreach (var kv in missing) if (!done.Contains(kv.Key.liveId)) AddMissingRow(kv.Key, kv.Value);
        }
        else
        {
            if (show != 1) foreach (var g in songs) AddSongRow(g);
            if (show != 0) foreach (var kv in missing) AddMissingRow(kv.Key, kv.Value);
        }
        bool empty = show == 1 ? missing.Count == 0 : show == 0 ? songs.Count == 0 : songs.Count + missing.Count == 0;   // (Destroy is deferred: childCount still counts the old rows)
        if (empty)
        { var go = RowBase("Empty", 80); Fill(go.transform, "Text", 22, TextAnchor.MiddleCenter, 0, 1, 0, 0).text = show == 1 ? "Every MV is downloaded." : "No MVs downloaded."; }
    }

    // a song's stages that are not on disk: one chip per stage (downloads that stage), plus "Download all" when there are more
    static void AddMissingRow(SongSelectUi.Song s, List<Dictionary<string, object>> stages)
    {
        var go = RowBase("Missing " + s.liveId, 76, 0.55f);
        var name = Fill(go.transform, "Name", 22, TextAnchor.MiddleLeft, 0, 1, 16, 0);
        name.horizontalOverflow = HorizontalWrapMode.Wrap; name.color = Grey;
        name.text = s.name + "\n<size=16>" + (stages.Count == 1 ? "1 stage" : stages.Count + " stages") + " not downloaded</size>";
        var chips = stages.OrderBy(m => m.N("position")).Select(m => new KeyValuePair<string, Action>(
            (m.S("stage_name") ?? m.S("dir")) + "\n<size=14><color=#3a7bd5>Download</color></size>", () => RequestDownload(s, new List<Dictionary<string, object>> { m }))).ToList();
        if (stages.Count > 1) chips.Add(new KeyValuePair<string, Action>("All " + stages.Count + "\n<size=14><color=#3a7bd5>Download</color></size>", () => RequestDownload(s, stages)));
        Chips(go, name, chips);
    }

    static void RequestDownload(SongSelectUi.Song s, List<Dictionary<string, object>> stages)
    {
        var lm = MvApp.Downloads; if (lm == null || UiSongDownloads.Busy || Reading) return;
        var plans = new List<MvPlan>();
        try { foreach (var m in stages) plans.Add(lm.Plan(s.liveId, (int)m.N("live_3d_asset_id"))); }
        catch (Exception e)
        {
            Debug.LogError("[DL] manager: plan for song " + s.liveId + " failed: " + e);
            UiMessagePopup.Show(UiStrings.Dic(373) ?? "Error", "This MV cannot be downloaded.\n<size=20>" + e.Message + "</size>", UiStrings.Dic(132) ?? "OK", null, null, null);
            return;
        }
        UiDownloadJob.Confirm(plans, UiLoading.GuardedMicroProgress, "MVs of " + s.name, AfterChange, AfterChange);
    }

    // chips right aligned in a row, each a button with a title line and a small action line; the name text ends before them
    static void Chips(GameObject row, Text name, List<KeyValuePair<string, Action>> chips)
    {
        const float w = 232, gap = 10;
        for (int i = 0; i < chips.Count; i++)
        {
            var c = chips[chips.Count - 1 - i];
            var chip = MakeButton(row.transform, "Chip " + i, c.Key, 17, c.Value);
            var lbl = chip.GetComponentInChildren<Text>(true); lbl.lineSpacing = 1f; lbl.horizontalOverflow = HorizontalWrapMode.Wrap;
            lbl.resizeTextForBestFit = true; lbl.resizeTextMinSize = 12; lbl.resizeTextMaxSize = 17;
            var lr = (RectTransform)lbl.transform; lr.offsetMin = new Vector2(10, 4); lr.offsetMax = new Vector2(-10, -4);
            Place(chip.transform, new Vector2(1, 0.5f), new Vector2(-10 - i * (w + gap), 0), new Vector2(w, 62));
        }
        var nrt = (RectTransform)name.transform; nrt.offsetMax = new Vector2(-(20 + chips.Count * (w + gap)), 0);
    }

    // the song's real size: its stages share the members, the music and most effects, so each file counts once (the union of
    // the stages' files) plus every stage's manifest
    static long SongBytes(List<Row> g)
    {
        return g.Where(r => r.files != null).SelectMany(r => r.files).Distinct(StringComparer.OrdinalIgnoreCase)
            .Sum(x => { long v; return fileSizes.TryGetValue(x, out v) ? v : 0L; }) + g.Sum(r => r.manifest);
    }

    static void AddSongRow(List<Row> g)
    {
        var first = g[0];
        var go = RowBase("Song " + first.order, 76);
        int played = first.order > 0 && first.order != int.MaxValue ? MvSettings.PlayCountOf(first.order) : 0;   // 4.6 (counted per live)
        var name = Fill(go.transform, "Name", 22, TextAnchor.MiddleLeft, 0, 1, 16, 0);
        name.horizontalOverflow = HorizontalWrapMode.Wrap;
        long songBytes = SongBytes(g);
        // a 2D song's audio download (<id>_audio, chip "Song audio") is not a stage
        int stages = g.Count(r => r.stage != "Song audio"); bool audio = stages < g.Count;
        string what = stages == 0 ? "Song audio" : (stages == 1 ? "1 stage" : stages + " stages") + (audio ? " + song audio" : "");
        name.text = first.song + "\n<size=16><color=#8a8a99>" + what + "  ·  " + MvPlan.SizeText(songBytes) + " on disk"
            + (played > 0 ? "  ·  played " + played + (played == 1 ? " time" : " times") : "") + "</color></size>";
        // stage chips, right aligned: stage name, then the space it frees and Delete
        Chips(go, name, g.Select(r => { string key = r.key; return new KeyValuePair<string, Action>(
            (r.stage.Length > 0 ? r.stage : "MV " + r.key) + "\n<size=14>" + MvPlan.SizeText(r.frees) + "  ·  <color=#d0455a>Delete</color></size>", () => RequestDelete(key)); }).ToList());
    }

    // ---- Outfits tab ----
    class MemberStat { public int id, total, local; public List<int> missing = new List<int>(), extra = new List<int>(); public long extraBytes; }
    static List<MvPlan> outfitPlans; static int planToken;

    static void PlanOutfits()
    {
        var lm = MvApp.Downloads; int token = ++planToken; outfitPlans = null;
        SetLabel(allOutfits, "Download all (...)");
        if (Current != null) Current.StartCoroutine(PlanOutfitsCo(lm, token));
    }

    static IEnumerator PlanOutfitsCo(LibraryManager lm, int token)
    {
        bool fin = false; List<MvPlan> plans = null; List<MemberStat> stats = null; Exception err = null; float t0 = Time.realtimeSinceStartup;
        Interlocked.Increment(ref planWorkers);
        new Thread(() =>
        {
            try
            {
                plans = new List<MvPlan> { lm.PlanSuits(null), lm.PlanSuitViews(null) };
                // per member: every m_suit of the index, local or not; the separately downloaded ones with their files
                var extra = new HashSet<int>(lm.ExtraSuits());
                var byMember = new Dictionary<int, MemberStat>();
                var fileOwners = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);
                foreach (var s in lm.Index.Suits.Values)
                {
                    MemberStat st; if (!byMember.TryGetValue(s.MemberId, out st)) byMember[s.MemberId] = st = new MemberStat { id = s.MemberId };
                    st.total++;
                    if (lm.IsSuitLocal(s.Id, 1)) st.local++; else st.missing.Add(s.Id);
                    if (extra.Contains(s.Id) && s.Model != null)
                    {
                        st.extra.Add(s.Id);
                        foreach (var n in lm.Index.Closure(new[] { s.Model }).Where(n => n.Table != null))
                        {
                            var f = Path.Combine(lm.WinDir, Planner.BundleRel(n));
                            HashSet<int> o; if (!fileOwners.TryGetValue(f, out o)) fileOwners[f] = o = new HashSet<int>(); o.Add(s.MemberId);
                        }
                    }
                }
                // a member's separate outfits' size: files only that member's separate outfits use and no MV manifest lists
                var mvFiles = new HashSet<string>(lm.MvFiles().Values.SelectMany(x => x), StringComparer.OrdinalIgnoreCase);
                foreach (var kv in fileOwners)
                    if (kv.Value.Count == 1 && !mvFiles.Contains(kv.Key)) { var fi = new FileInfo(kv.Key); if (fi.Exists) byMember[kv.Value.First()].extraBytes += fi.Length; }
                stats = byMember.Values.ToList();
            }
            catch (Exception e) { err = e; }
            fin = true; Interlocked.Decrement(ref planWorkers);
        }) { IsBackground = true, Name = "SifasPlanSuits" }.Start();
        while (!fin) yield return null;
        if (token != planToken || Current == null) yield break;
        if (err != null) { Debug.LogError("[DL] outfit plan failed: " + err); SetLabel(allOutfits, "Download all (error)"); if (tab == 1) toolbarText.text = "Could not check the outfits."; yield break; }
        outfitPlans = plans;
        var todo = plans.Where(p => !p.NothingToDo).ToList();
        long bytes = MvPlan.UniqueBytes(todo);
        int suits = stats.Sum(s => s.total), local = stats.Sum(s => s.local);
        Debug.Log("[DL] outfits: " + (suits - local) + " of " + suits + " m_suit models not local; plan " + plans[0].Files.Count(f => !f.Local) + " suit files + "
            + plans[1].Files.Count(f => !f.Local) + " view files, " + todo.Sum(p => p.PacksToDownload.Count) + " packs, " + bytes + " bytes ("
            + (Time.realtimeSinceStartup - t0).ToString("F2") + " s)");
        SetLabel(allOutfits, todo.Count == 0 ? "All outfits downloaded" : "Download all (" + Gb(bytes) + ")");
        // switched to the MVs tab while planning: the toolbar text and "Delete all" belong to the Outfits tab only
        if (tab != 1) yield break;
        var sep = rows.FirstOrDefault(r => r.key == SuitsKey);
        toolbarText.text = local + " / " + suits + " on disk" + (sep != null ? "  ·  " + stats.Sum(s => s.extra.Count) + " downloaded separately (" + Gb(sep.size) + ")" : "");
        deleteAllOutfits.SetActive(sep != null);
        Place(allOutfits.transform, new Vector2(1, 1), new Vector2(sep != null ? -224 : -32, -146), new Vector2(290, 40));
        foreach (Transform c in listContent) UnityEngine.Object.Destroy(c.gameObject);
        var byId = stats.ToDictionary(s => s.id);
        foreach (var grp in MvDeckUi.Groups())
        {
            var ms = stats.Where(s => MvDeckUi.GroupOf(s.id) == grp.Key).OrderBy(s => s.id).ToList();
            if (ms.Count == 0) continue;
            var gt = RowBase("Group " + grp.Key, 40, 0f);
            Fill(gt.transform, "Name", 22, TextAnchor.LowerLeft, 0, 1, 8, 0).text = grp.Value;
            foreach (var s in ms) { AddMemberRow(s); byId.Remove(s.id); }
        }
        foreach (var s in byId.Values.OrderBy(x => x.id)) AddMemberRow(s);
    }

    static void AddMemberRow(MemberStat s)
    {
        var go = RowBase("Member " + s.id, 64);
        var icon = new GameObject("Icon", typeof(RectTransform), typeof(RawImage));
        icon.transform.SetParent(go.transform, false);
        Place(icon.transform, new Vector2(0, 0.5f), new Vector2(10, 0), new Vector2(52, 52));
        var tex = MvDeckUi.MemberThumb(s.id); var ri = icon.GetComponent<RawImage>(); ri.texture = tex; ri.enabled = tex != null;
        var m = MvDeckUi.Member(s.id);
        var name = Fill(go.transform, "Name", 22, TextAnchor.MiddleLeft, 0, 1, 74, 420);
        name.text = (m != null ? m.S("name") : "Member " + s.id) + "\n<size=16><color=#8a8a99>" + s.local + " of " + s.total + " outfits on disk"
            + (s.extra.Count > 0 ? "  ·  " + s.extra.Count + " downloaded separately (" + MvPlan.SizeText(s.extraBytes) + ")" : "") + "</color></size>";
        int id = s.id; var missing = s.missing.ToList(); var extra = s.extra.ToList();
        if (missing.Count > 0)
        {
            var b = MakeButton(go.transform, "Download", "Download " + missing.Count, 18, () => RequestSuits(id, missing));
            Place(b.transform, new Vector2(1, 0.5f), new Vector2(extra.Count > 0 ? -196 : -8, 0), new Vector2(200, 48));
        }
        else
        {
            var t = MakeText(go.transform, "AllHere", 18, TextAnchor.MiddleCenter); t.color = Grey; t.text = "All on disk";
            Place(t.transform, new Vector2(1, 0.5f), new Vector2(extra.Count > 0 ? -196 : -8, 0), new Vector2(200, 48));
        }
        if (extra.Count > 0)
        {
            var b = MakeButton(go.transform, "Delete", "Delete " + extra.Count, 18, () => RequestDeleteSuits(id, extra, s.extraBytes));
            Place(b.transform, new Vector2(1, 0.5f), new Vector2(-8, 0), new Vector2(180, 48));
        }
    }

    public static void RequestAllOutfits()
    {
        if (outfitPlans == null || UiLoading.Busy || UiMessagePopup.IsOpen || UiDownloadJob.Active || Reading) { Debug.Log("[DL] outfits: plan not ready"); return; }
        UiDownloadJob.Confirm(outfitPlans, UiLoading.GuardedMicroProgress, "all outfits", AfterChange, AfterChange);
    }

    static void RequestSuits(int member, List<int> ids)
    {
        var lm = MvApp.Downloads; if (lm == null || Current == null || UiLoading.Busy || UiMessagePopup.IsOpen || UiDownloadJob.Active || Reading) return;
        UiDownloadJob.Confirm(new List<MvPlan> { lm.PlanSuits(ids) }, UiLoading.GuardedMicroProgress, "member " + member + " outfits (" + ids.Count + ")", AfterChange, AfterChange);
    }

    // TEST (UiTest dlsuit:<id>|smallest): one outfit through the same flow (the smallest = fewest pack bytes)
    public static void RequestSuit(string which)
    {
        var lm = MvApp.Downloads; if (lm == null || Current == null) return;
        int id;
        if (which == "smallest")
        {
            float t0 = Time.realtimeSinceStartup;
            var best = lm.Index.Suits.Keys.Where(s => !lm.IsSuitLocal(s, 1)).Select(s => new { s, b = lm.PlanSuits(new[] { s }).DownloadBytes }).Where(x => x.b > 0).OrderBy(x => x.b).FirstOrDefault();
            if (best == null) { Debug.Log("[DL] no missing outfit"); return; }
            id = best.s; Debug.Log("[DL] smallest missing outfit " + id + ": " + best.b + " bytes (searched in " + (Time.realtimeSinceStartup - t0).ToString("F1") + " s)");
        }
        else id = int.Parse(which);
        UiDownloadJob.Confirm(new List<MvPlan> { lm.PlanSuits(new[] { id }) }, UiLoading.GuardedMicroProgress, "outfit " + id, AfterChange, AfterChange);
    }

    static void AfterChange() { Refresh(); if (changed != null) changed(); }

    // ---- deleting ----
    // the confirmation, then Delete + Gc + UpdateSuitsJson on a worker thread behind the loading circle (LoadingType 14)
    public static void RequestDelete(string key)
    {
        var r = rows.FirstOrDefault(x => x.key == key);
        if (r == null || Current == null || UiLoading.Busy || UiMessagePopup.IsOpen || UiDownloadJob.Active || Reading) { Debug.Log("[DL] manager: cannot delete " + key + " now"); return; }
        var msg = r.key == SuitsKey
            ? r.song + "\n\nDelete these outfits? About " + MvPlan.SizeText(r.frees) + " will be freed.\n<size=20>Outfits an MV download also uses stay.</size>"
            : r.song + "\n<size=22>" + r.stage + "</size>\n\nDelete this MV? About " + MvPlan.SizeText(r.frees) + " will be freed."
            + (r.movie ? "\n<size=20>Video clip MVs cannot be downloaded again in the player yet.</size>" : "\n<size=20>You can download it again from the song list.</size>");
        // DeleteCo runs on the loading host (UiLoading.Run), not on the manager popup: a coroutine of a destroyed popup stops
        // at its worker wait and never hides the loading circle (UiLoading.Busy stuck, input guard up until a restart)
        UiMessagePopup.Show("Delete Download", msg, UiStrings.Dic(132) ?? "OK", UiStrings.Dic(133) ?? "Cancel", () => UiLoading.Run(DeleteCo(r.key, r.key == SuitsKey ? null : r.key, null)), null);
    }

    static void RequestDeleteSuits(int member, List<int> ids, long bytes)
    {
        if (Current == null || UiLoading.Busy || UiMessagePopup.IsOpen || UiDownloadJob.Active || Reading) return;
        var m = MvDeckUi.Member(member);
        var msg = (m != null ? m.S("name") : "Member " + member) + "\n\nDelete " + ids.Count + (ids.Count == 1 ? " outfit" : " outfits") + " downloaded separately? About "
            + MvPlan.SizeText(bytes) + " will be freed.\n<size=20>Outfits an MV download also uses stay.</size>";
        UiMessagePopup.Show("Delete Download", msg, UiStrings.Dic(132) ?? "OK", UiStrings.Dic(133) ?? "Cancel", () => UiLoading.Run(DeleteCo("member " + member, null, ids)), null);
    }

    // mvKey: one MV; else suits (null = every separately downloaded outfit)
    static IEnumerator DeleteCo(string label, string mvKey, List<int> suits)
    {
        var lm = MvApp.Downloads;
        yield return UiLoading.Run(UiLoading.Show(UiLoading.Circle, null));
        bool fin = false; Exception err = null; int n = 0; long bytes = 0;
        var th = new Thread(() =>
        {
            try
            {
                // Delete / DeleteSuits end with their own Gc (a second pass found nothing)
                if (mvKey != null) lm.Delete(mvKey, out n, out bytes);
                else lm.DeleteSuits(suits, out n, out bytes);
                lm.UpdateSuitsJson();
            }
            catch (Exception e) { err = e; }
            fin = true;
        }) { IsBackground = true, Name = "SifasDelete" };
        th.Start();
        while (!fin) yield return null;
        yield return UiLoading.Run(UiLoading.Hide());
        if (err != null) Debug.LogError("[DL] delete " + label + " failed: " + err);
        else Debug.Log("[DL] deleted " + label + ": " + n + " lib files, " + bytes + " bytes freed; suits.json updated");
        Refresh();
        if (changed != null) changed();
        if (err != null) UiMessagePopup.Show(UiStrings.Dic(373) ?? "Error", "It could not be deleted.\n<size=20>" + err.Message + "</size>", UiStrings.Dic(132) ?? "OK", null, null, null);
    }

    // TEST (UiTest mclose / mtab)
    public static void Close() { if (Current != null && UiDeckPopups.BackKey != null && UiDeckPopups.Current == Current) UiDeckPopups.BackKey(); }
}


// CUSTOM: the song select's "Downloads" button (top right, left of the custom music toggle), same style as UiMuteButton.
public class UiDownloadsButton : MonoBehaviour
{
    public static UiDownloadsButton Create(Action onClick)
    {
        if (MvSettings.OriginalUi || MvApp.Downloads == null) return null;
        var screen = UiBuilder.LoadScreen("GlobalMenu");
        var canvas = UiBuilder.MakeCanvas("MenuDownloads", 3, screen != null ? screen.O("canvas") : null, UiCams.Screen);
        var go = new GameObject("DownloadsButton", typeof(RectTransform), typeof(Image), typeof(Button));
        go.transform.SetParent(canvas.transform, false);
        var rt = (RectTransform)go.transform;
        rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(1, 1); rt.anchoredPosition = new Vector2(-178, -12); rt.sizeDelta = new Vector2(150, 52);
        var img = go.GetComponent<Image>(); img.sprite = UiBuilder.GetSprite("ui_livepreparation_btn_01"); if (img.sprite == null) img.color = new Color(1, 1, 1, 0.95f);
        var b = UiBuilder.NoTint(go.GetComponent<Button>()); b.targetGraphic = img;
        var t = new GameObject("Label", typeof(RectTransform)).AddComponent<Text>();
        t.transform.SetParent(go.transform, false);
        var trt = (RectTransform)t.transform; trt.anchorMin = Vector2.zero; trt.anchorMax = Vector2.one; trt.sizeDelta = Vector2.zero;
        t.font = UiBuilder.GetFont("FOT-SkipStd-B"); t.fontSize = 20; t.alignment = TextAnchor.MiddleCenter; t.raycastTarget = false;
        t.color = new Color(0.235f, 0.235f, 0.302f); t.text = "Downloads";
        b.onClick.AddListener(() => { if (UiSubmitLock.TryLock()) onClick(); });
        return canvas.gameObject.AddComponent<UiDownloadsButton>();
    }
}

// CUSTOM (-originalui hides it): per-song Download / Delete buttons in the song select (SongSelectUi.ApplySongDlButtons).
// Download fetches every 3D MV stage of the song that is not on disk yet (original deck outfits; video-clip MVs are not
// supported by the in-exe downloader); Delete removes all of the song's MV folders ("<liveId>_*", LibraryManager.Delete),
// then gc, so outfits other MVs or the outfit pack still use stay.
public static class UiSongDownloads
{
    static string Dir(Dictionary<string, object> m) { return m.S("dir") ?? "-"; }
    static bool OnDisk(Dictionary<string, object> m) { return File.Exists(Path.Combine(Path.Combine(MvApp.MvsDir, Dir(m)), "manifest.json")); }
    // An arcade-only song's MV is a stand-in in <exe>/ArcadeMV (absolute dir, SongSelectUi.AddArcadeOnly), not a library
    // folder: nothing of it can be deleted here (LibraryManager.Delete only knows win/mvs), and it is missing while the donor
    // MV's bundles it loads are not all in the library (MvApp.StandInReady); Download then fetches that donor MV.
    static bool StandIn(Dictionary<string, object> m) { return Path.IsPathRooted(Dir(m)); }
    public static List<Dictionary<string, object>> Missing(SongSelectUi.Song s) { return s.mvs.Where(m => m.S("kind") != "video" && (StandIn(m) ? !MvApp.StandInReady(Dir(m)) : !OnDisk(m))).ToList(); }
    public static List<Dictionary<string, object>> Present(SongSelectUi.Song s) { return s.mvs.Where(m => !StandIn(m) && OnDisk(m)).ToList(); }
    // the live whose MV a stage plans: the song's own, or a stand-in's donor ("<live>_<asset3d>" in donor_dir)
    static int PlanLive(SongSelectUi.Song s, Dictionary<string, object> m)
    {
        if (!StandIn(m)) return s.liveId;
        var d = m.S("donor_dir") ?? ""; int us = d.IndexOf('_'), live;
        if (us <= 0 || !int.TryParse(d.Substring(0, us), out live)) throw new ArgumentException("no donor MV for the stand-in " + Dir(m));
        return live;
    }
    public static bool Busy { get { return UiDownloadJob.Active || UiLoading.Busy || UiMessagePopup.IsOpen; } }

    public static void Download(SongSelectUi.Song s, Action done)
    {
        var lm = MvApp.Downloads; if (lm == null || Busy) return;
        var plans = new List<MvPlan>();
        try { foreach (var m in Missing(s)) plans.Add(lm.Plan(PlanLive(s, m), (int)m.N("live_3d_asset_id"))); }
        catch (Exception e)
        {
            Debug.LogError("[DL] song " + s.liveId + ": plan failed: " + e);
            UiMessagePopup.Show(UiStrings.Dic(373) ?? "Error", "This song cannot be downloaded.\n<size=20>" + e.Message + "</size>", UiStrings.Dic(132) ?? "OK", null, null, null);
            return;
        }
        Debug.Log("[DL] song " + s.liveId + ": download " + plans.Count + " MV(s)");
        UiDownloadJob.Confirm(plans, UiLoading.GuardedMicroProgress, "MVs of " + s.name, done, done);
    }

    // a 2D-only song's full audio for the audio-only player (SongSelectUi.PlaySong, Planner.PlanSong)
    public static string SongDir(SongSelectUi.Song s) { return Path.Combine(MvApp.MvsDir, s.liveId + "_audio"); }
    public static bool SongOnDisk(SongSelectUi.Song s) { return File.Exists(Path.Combine(SongDir(s), "manifest.json")); }
    public static void DownloadSong(SongSelectUi.Song s, Action done)
    {
        var lm = MvApp.Downloads; if (lm == null || Busy) return;
        MvPlan plan;
        try { plan = lm.PlanSong(s.liveId, s.jacket); }
        catch (Exception e)
        {
            Debug.LogError("[DL] song " + s.liveId + ": audio plan failed: " + e);
            UiMessagePopup.Show(UiStrings.Dic(373) ?? "Error", "This song cannot be downloaded.\n<size=20>" + e.Message + "</size>", UiStrings.Dic(132) ?? "OK", null, null, null);
            return;
        }
        Debug.Log("[DL] song " + s.liveId + ": download the song audio");
        UiDownloadJob.Confirm(new List<MvPlan> { plan }, UiLoading.GuardedMicroProgress, "song " + s.name, done, null);
    }

    public static void Delete(SongSelectUi.Song s, MonoBehaviour host, Action done)
    {
        var lm = MvApp.Downloads; var have = Present(s);
        if (lm == null || Busy || have.Count == 0) return;
        // a video-clip MV (<liveId>_movie) is deleted too (LibraryManager.Delete "<liveId>_*") but cannot be downloaded again here
        bool video = have.Any(m => m.S("kind") == "video");
        var msg = s.name + "\n<size=22>" + string.Join(", ", have.Select(m => m.S("kind") == "video" ? (UiStrings.Dic(120035) ?? "Video Clip") : (m.S("stage_name") ?? Dir(m))).ToArray()) + "</size>\n\nDelete "
            + (have.Count == 1 ? "this MV" : "these " + have.Count + " MVs") + "?\n<size=20>" + (video ? "Video clip MVs cannot be downloaded again in the player yet."
            : "You can download " + (have.Count == 1 ? "it" : "them") + " again with the Download button.") + "</size>";
        UiMessagePopup.Show("Delete Download", msg, UiStrings.Dic(132) ?? "OK", UiStrings.Dic(133) ?? "Cancel", () => { if (host != null) host.StartCoroutine(DeleteCo(s, done)); }, null);
    }

    static IEnumerator DeleteCo(SongSelectUi.Song s, Action done)
    {
        var lm = MvApp.Downloads;
        yield return UiLoading.Run(UiLoading.Show(UiLoading.Circle, null));
        bool fin = false; Exception err = null; int n = 0; long bytes = 0; List<string> keys = null;
        var th = new Thread(() =>
        {
            try { keys = lm.Delete(s.liveId.ToString(), out n, out bytes); lm.UpdateSuitsJson(); }   // Delete ends with its Gc
            catch (Exception e) { err = e; }
            fin = true;
        }) { IsBackground = true, Name = "SifasSongDelete" };
        th.Start();
        while (!fin) yield return null;
        yield return UiLoading.Run(UiLoading.Hide());
        if (err != null) Debug.LogError("[DL] delete song " + s.liveId + " failed: " + err);
        else Debug.Log("[DL] deleted song " + s.liveId + " (" + string.Join(",", keys.ToArray()) + "): " + n + " lib files, " + bytes + " bytes freed");
        if (done != null) done();
        if (err != null) UiMessagePopup.Show(UiStrings.Dic(373) ?? "Error", "The MV could not be deleted.\n<size=20>" + err.Message + "</size>", UiStrings.Dic(132) ?? "OK", null, null, null);
    }
}
