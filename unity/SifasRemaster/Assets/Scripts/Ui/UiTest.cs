// TEST: scripted UI run for screenshots, e.g.
//   -uitest "shot:select,live:10011,mv,shot:deck,stage:1,shot:deck2,back,quit"
// Steps run on the screen they belong to: song select steps (live:<id>, mv, shot:<name>, quit) and deck steps (stage:<i>,
// play, back, shot:<name>). Each shot is a full-screen capture into -shotdir.
using System.Collections;
using System.IO;
using System.Linq;
using UnityEngine;

public static class UiTest
{
    static string[] steps; static int pos;

    // TEST screenshot (call after WaitForEndOfFrame): every camera that draws to the screen, by depth, into a texture. A
    // minimized test window has no backbuffer to read (ScreenCapture gives black), and a hidden one leaks every unshown frame
    // in the GL driver. IMGUI (seek bar, OnGUI overlays) is not included.
    public static void SaveCameras(string path)
    {
        int sw = Screen.width, sh = Screen.height;
        var rt = RenderTexture.GetTemporary(sw, sh, 24, RenderTextureFormat.ARGB32);
        var prev = RenderTexture.active; Graphics.SetRenderTarget(rt); GL.Clear(true, true, Color.black);
        var cams = Camera.allCameras; System.Array.Sort(cams, (a, b) => a.depth.CompareTo(b.depth));
        foreach (var c in cams) { if (c.targetTexture != null) continue; c.targetTexture = rt; c.Render(); c.targetTexture = null; }
        // screen-space overlay canvases (the MV's pause menu) are drawn by no camera: render each, by sorting order, through a
        // temporary camera, then put the canvas back
        var overlays = Object.FindObjectsByType<Canvas>(FindObjectsSortMode.InstanceID).Where(c => c.isRootCanvas && c.isActiveAndEnabled && c.renderMode == RenderMode.ScreenSpaceOverlay).OrderBy(c => c.sortingOrder).ToList();
        if (overlays.Count > 0)
        {
            var go = new GameObject("ShotOverlayCam"); var oc = go.AddComponent<Camera>();
            oc.clearFlags = CameraClearFlags.Nothing; oc.orthographic = true; oc.targetTexture = rt; oc.enabled = false;
            foreach (var cv in overlays)
            {
                oc.cullingMask = 1 << cv.gameObject.layer;
                cv.renderMode = RenderMode.ScreenSpaceCamera; cv.worldCamera = oc; cv.planeDistance = 10;
                Canvas.ForceUpdateCanvases(); oc.Render();
                cv.renderMode = RenderMode.ScreenSpaceOverlay; cv.worldCamera = null;
            }
            oc.targetTexture = null; Object.Destroy(go);
        }
        RenderTexture.active = rt;
        var t = new Texture2D(sw, sh, TextureFormat.RGB24, false);
        t.ReadPixels(new Rect(0, 0, sw, sh), 0, 0); t.Apply();
        RenderTexture.active = prev; RenderTexture.ReleaseTemporary(rt);
        File.WriteAllBytes(path, t.EncodeToPNG()); Object.Destroy(t);
    }

    // TEST screenshot of one render texture (the video MV's frame: MvMovie draws it with OnGUI, which SaveCameras misses)
    public static void SaveTexture(RenderTexture src, string path)
    {
        var prev = RenderTexture.active; RenderTexture.active = src;
        var t = new Texture2D(src.width, src.height, TextureFormat.RGB24, false);
        t.ReadPixels(new Rect(0, 0, src.width, src.height), 0, 0); t.Apply();
        RenderTexture.active = prev;
        File.WriteAllBytes(path, t.EncodeToPNG()); Object.Destroy(t);
    }

    static string Arg(string name)
    {
        var a = CmdArgs.All;
        for (int i = 0; i < a.Length; i++) if (a[i] == name) return i + 1 < a.Length ? a[i + 1] : "";
        return null;
    }
    public static string ArgValue(string name) { return Arg(name); }

    public static void Attach(MonoBehaviour screen)
    {
        if (steps == null) { var s = Arg("-uitest"); if (string.IsNullOrEmpty(s)) return; steps = s.Split(','); pos = 0; }
        if (pos >= steps.Length) return;
        screen.StartCoroutine(Run(screen));
    }

    // a real EventSystem click (raycast, down, up, click) at a screenshot pixel; logs the hit stack
    static void ClickXY(float x, float y)
    {
        var es = UnityEngine.EventSystems.EventSystem.current; if (es == null) { Debug.Log("[CLICKXY] no EventSystem"); return; }
        var ev = new UnityEngine.EventSystems.PointerEventData(es) { position = new Vector2(x, Screen.height - y), button = UnityEngine.EventSystems.PointerEventData.InputButton.Left };
        var hits = new System.Collections.Generic.List<UnityEngine.EventSystems.RaycastResult>(); es.RaycastAll(ev, hits);
        var stack = new System.Text.StringBuilder(); foreach (var h in hits) stack.Append(h.gameObject.name + "<" + (h.gameObject.transform.parent ? h.gameObject.transform.parent.name : "") + " ");
        if (hits.Count == 0) { Debug.Log("[CLICKXY] " + x + "," + y + " nothing hit"); return; }
        var go = hits[0].gameObject; ev.pointerCurrentRaycast = ev.pointerPressRaycast = hits[0];
        UnityEngine.EventSystems.ExecuteEvents.ExecuteHierarchy(go, ev, UnityEngine.EventSystems.ExecuteEvents.pointerDownHandler);
        var press = UnityEngine.EventSystems.ExecuteEvents.GetEventHandler<UnityEngine.EventSystems.IPointerClickHandler>(go); ev.pointerPress = press; ev.rawPointerPress = go; ev.eligibleForClick = true;
        UnityEngine.EventSystems.ExecuteEvents.Execute(press, ev, UnityEngine.EventSystems.ExecuteEvents.pointerUpHandler);
        UnityEngine.EventSystems.ExecuteEvents.Execute(press, ev, UnityEngine.EventSystems.ExecuteEvents.pointerClickHandler);
        Debug.Log("[CLICKXY] " + x + "," + y + " click=" + (press != null ? press.name : "none") + " stack: " + stack);
    }

    static IEnumerator Run(MonoBehaviour screen)
    {
        var dir = Path.GetFullPath(Arg("-shotdir") ?? Path.Combine(GameDir.Root, "shots"));
        Directory.CreateDirectory(dir);
        yield return new WaitForSecondsRealtime(1.0f);
        while (pos < steps.Length && screen != null)
        {
            var st = steps[pos++].Trim(); var p = st.Split(':'); var arg = p.Length > 1 ? p[1] : "";
            Debug.Log("[UITEST] " + st + " now " + Time.unscaledTime.ToString("F3"));
            var sel = screen as SongSelectUi; var deck = screen as MvDeckUi; var mvp = screen as MvPlayer;
            switch (p[0])
            {
                // MV steps (an MV started from the UI): seek:<sec>, seekbar:<sec shown>, mvexit (back to the song select, which continues)
                case "seek": if (mvp != null) mvp.SeekTo(double.Parse(arg, System.Globalization.CultureInfo.InvariantCulture)); yield return new WaitForSecondsRealtime(0.3f); break;
                case "seekbar": MvSeekBar.TestShow(float.Parse(arg, System.Globalization.CultureInfo.InvariantCulture)); yield return null; break;
                case "mvmenu": if (mvp != null) mvp.TestMenu(); yield return new WaitForSecondsRealtime(0.8f); break;   // pause menu (seek bar menu button)
                case "cammenu": MvSeekBar.TestCamMenu(arg == "1"); yield return null; break;   // the seek bar's camera list open (1) / closed (0)
                case "cam":   // a camera list entry (the same calls as the keys): cam:original|free|follow:<slot>|fixed:<preset>|mirror|reset
                    switch (arg)
                    {
                        case "original": CameraModes.MenuMode(CameraModes.Mode.Original); break;
                        case "free": CameraModes.MenuMode(CameraModes.Mode.Free); break;
                        case "follow": CameraModes.MenuFollow(p.Length > 2 ? int.Parse(p[2]) : 1); break;
                        case "fixed": CameraModes.MenuPreset(p.Length > 2 ? int.Parse(p[2]) : 0); break;
                        case "mirror": CameraModes.MenuMirror(); break;
                        case "reset": CameraModes.MenuReset(); break;
                        default: Debug.LogWarning("[UITEST] unknown cam entry " + arg); break;
                    }
                    yield return new WaitForSecondsRealtime(0.3f); break;
                case "mvexit": if (mvp != null) { mvp.TestExit(); yield break; } break;
                case "cams":   // TEST: every active camera and every active renderer on layers other than the main ones near members
                    foreach (var c in Camera.allCameras)
                    {
                        var ct = c.transform; var path = ct.name; while ((ct = ct.parent) != null) path = ct.name + "/" + path;
                        Debug.Log("[CAMS] " + path + " depth=" + c.depth + " mask=" + c.cullingMask + " clear=" + c.clearFlags + " rt=" + (c.targetTexture != null ? c.targetTexture.name : "-") + " pos=" + c.transform.position + " fov=" + c.fieldOfView + " ortho=" + c.orthographic);
                    }
                    yield return null; break;
                case "shot":
                {
                    yield return new WaitForEndOfFrame();
                    SaveCameras(Path.Combine(dir, "ui_" + arg + ".png"));
                    yield return new WaitForSecondsRealtime(0.2f); break;
                }
                // TEST: the whole back buffer, IMGUI included (the seek bar, the movie frame), which "shot" leaves out
                case "screencap": ScreenCapture.CaptureScreenshot(Path.Combine(dir, "cap_" + arg + ".png")); yield return new WaitForSecondsRealtime(0.5f); break;
                case "uitree": DumpTree(arg); yield return null; break;   // TEST: rects / active / alpha of every UI node under each object named <arg>
                case "wait": yield return new WaitForSecondsRealtime(float.Parse(arg, System.Globalization.CultureInfo.InvariantCulture)); break;
                case "quit": Application.Quit(); yield break;
                // what the Escape key does on this screen (song select / deck), then one frame; esc:<s> waits <s> seconds after it
                case "esc": if (sel != null) sel.EscKey(); else if (deck != null) deck.EscKey();
                    if (arg.Length > 0) yield return new WaitForSecondsRealtime(float.Parse(arg, System.Globalization.CultureInfo.InvariantCulture)); else yield return null; break;
                case "live": if (sel != null) sel.SelectByLive(int.Parse(arg)); yield return new WaitForSecondsRealtime(0.5f); break;
                case "mv": if (sel != null) { sel.OnMusicVideoBtn(); yield break; } break;          // deck screen continues
                case "stage": if (deck != null) deck.SelectStage(int.Parse(arg)); yield return new WaitForSecondsRealtime(0.3f); break;
                case "back": if (deck != null) { deck.Back(); yield break; } break;              // song select continues (re-attached below)
                case "play": if (deck != null) { deck.Play(); yield break; } break;
                case "dtab": if (deck != null) deck.SelectTab(int.Parse(arg)); yield return new WaitForSecondsRealtime(0.2f); break;   // deck tab 0 Custom, 1 Original (SIFAS), 2 Original Arcade
                case "dedit": if (deck != null) deck.EditButton(); yield return new WaitForSecondsRealtime(0.3f); break;
                case "rinaview": RinaBoard.View = int.Parse(arg); yield return null; break;   // TEST: Rina-chan Board view (1 on, 2 off) under the -uitest key only   // the EditButton of the tab (Random Costumes / SIFAS / Arcade)
                case "dmem": if (deck != null) deck.OpenMemberPopup(int.Parse(arg)); break;   // member picker for slot (0-based)
                case "dsuit": if (deck != null) deck.OpenSuitPopup(int.Parse(arg)); break;    // suit picker for slot (0-based)
                case "scrollend": foreach (var sr in Object.FindObjectsByType<UnityEngine.UI.ScrollRect>(FindObjectsSortMode.None)) sr.verticalNormalizedPosition = 0f; yield return null; break;   // every scroll view to its end (the suit picker's arcade tiles)
                case "scrollv": foreach (var sr in Object.FindObjectsByType<UnityEngine.UI.ScrollRect>(FindObjectsSortMode.None)) sr.verticalNormalizedPosition = float.Parse(arg, System.Globalization.CultureInfo.InvariantCulture); yield return null; break;   // every scroll view to that place (1 top, 0 end)
                // decks under -uitest live in their own PlayerPrefs keys (MvDeckUi.KeyPrefix "UiTestDeck_"): dreset / dclean delete
                // those, never the user's saved decks
                case "dreset": if (deck != null) { deck.TestCleanKeys(); deck.SelectTab(0); } break;
                case "dclean": if (deck != null) deck.TestCleanKeys(); yield return null; break;
                case "ddump": if (deck != null) deck.LogDecks(); yield return null; break;                         // both decks, lineup, arcade picks, toggles
                case "darc": if (deck != null) deck.TestArc(int.Parse(arg), p.Length > 2 && p[2].Length > 0 ? p[2] : null); yield return new WaitForSecondsRealtime(0.2f); break;   // darc:<slot>:<series> (empty = none), Custom deck
                case "pools": MvDeckUi.LogPools(); yield return null; break;                                       // random pools without T-shirts (SIFAS and arcade) and uniforms
                case "dauto": if (deck != null) deck.AutoButton(); yield return new WaitForSecondsRealtime(0.3f); break;   // Auto (original) of the tab (Original SIFAS / Original Arcade)
                case "dset": if (deck != null) deck.OpenOutfitSets(); break;   // Select outfit set (Original Arcade): the set picker opens (In transition 0.3 s)
                case "dsetpick": UiDeckPopups.TestOutfitSetPick(arg); yield return new WaitForSecondsRealtime(0.6f); break;   // a tap on that set's picture in the open set picker
                case "dsetclick": { var sb = GameObject.Find("OutfitSetButton"); var b = sb != null ? sb.GetComponent<UnityEngine.UI.Button>() : null;   // a tap on the deck's Select outfit set button
                    if (b != null) b.onClick.Invoke(); else Debug.LogWarning("[UITEST] no OutfitSetButton"); yield return null; break; }
                case "arcaudit": MvDeckUi.ArcadeAudit(); yield return null; break;                                  // every arcade song's Original Arcade outfits and fallbacks
                case "dtoggles": { var dt = GameObject.Find("ArcadeDanceToggle"); var ct = GameObject.Find("ArcadeCameraToggle");
                    Debug.Log("[UITEST] deck toggles: dance " + (dt != null ? dt.GetComponentInChildren<UnityEngine.UI.Text>().text : "none") + ", camera " + (ct != null ? ct.GetComponentInChildren<UnityEngine.UI.Text>().text : "none")); yield return null; break; }
                case "dstage": { var sb = GameObject.Find("CustomStageToggleButton"); var b = sb != null ? sb.GetComponent<UnityEngine.UI.Button>() : null;   // CUSTOM stage: a tap on the deck's Custom Stage toggle (the stage picker opens)
                    if (b != null) b.onClick.Invoke(); else Debug.LogWarning("[UITEST] no CustomStageToggleButton"); yield return new WaitForSecondsRealtime(0.5f); break; }
                case "darcstage": { var sb = GameObject.Find("ArcadeStageToggleButton"); var b = sb != null ? sb.GetComponent<UnityEngine.UI.Button>() : null;   // CUSTOM stage: a tap on the deck's Arcade Stage toggle
                    if (b != null) b.onClick.Invoke(); else Debug.LogWarning("[UITEST] no ArcadeStageToggleButton"); yield return new WaitForSecondsRealtime(0.5f); break; }
                case "dstagepick": UiDeckPopups.TestStagePick(arg); yield return new WaitForSecondsRealtime(0.5f); break;   // a tap on the open stage picker's tile (<mv dir> or stNNN)
                case "dstagesec": UiDeckPopups.TestStageSection(arg); yield return new WaitForSecondsRealtime(0.5f); break;   // a tap on the open stage picker's section header (start of its title)
                case "dstagelog": if (deck != null) deck.LogStageToggles(); yield return null; break;   // the stage toggles, the Custom Stage label and the saved choices
                case "searchclick":   // a real EventSystem click on the search box (as the mouse), then 0.5 s of frames
                {
                    var sf = GameObject.Find("SearchField"); var rt = sf != null ? sf.transform as RectTransform : null; var cv = sf != null ? sf.GetComponentInParent<Canvas>() : null;
                    if (rt != null) { var sp = RectTransformUtility.WorldToScreenPoint(cv != null && cv.renderMode != RenderMode.ScreenSpaceOverlay ? cv.worldCamera : null, rt.TransformPoint(rt.rect.center)); ClickXY(sp.x, Screen.height - sp.y); }
                    yield return new WaitForSecondsRealtime(0.5f); break;
                }
                case "focus": { var es = UnityEngine.EventSystems.EventSystem.current; Debug.Log("[UITEST] search focused " + UiSongSearch.Focused + ", selected " + (es != null && es.currentSelectedGameObject != null ? es.currentSelectedGameObject.name : "none") + ", space toggles the song " + UiSongPlayer.SpaceIsMine + ", popup open " + UiPopup.AnyOpen); yield return null; break; }
                case "mvclock": { var mu = Object.FindAnyObjectByType<MvUi>(); if (mu != null) Debug.Log("[UITEST] clock: director " + (mu.director != null ? mu.director.time.ToString("F3") : "-") + ", music " + (mu.music != null ? mu.music.time.ToString("F3") : "-") + ", state " + mu.state
                    + (mu.GetComponent<UnityEngine.Video.VideoPlayer>() != null ? ", video " + mu.GetComponent<UnityEngine.Video.VideoPlayer>().time.ToString("F3") : "")); yield return null; break; }
                case "lkey": Lyrics.TestKey(); yield return null; break;                                   // what the L key does (lyrics on / off)
                case "areset": AudioDeviceWatch.TestReset("uitest areset"); yield return new WaitForSecondsRealtime(0.5f); break;   // an audio device reset now
                case "drandom": if (deck != null) deck.RandomCostumes(); yield return new WaitForSecondsRealtime(0.3f); break;   // Customize: Random Costumes
                case "options": if (deck != null) deck.OpenOptions(); break;                                       // the popup In transition runs 0.3 s
                case "entry": if (sel != null) sel.StartCoroutine(sel.StartEntryAnim()); break;
                case "tap": if (sel != null) sel.TapLive(int.Parse(arg)); break;
                case "loading": { int lt = int.Parse(arg); var ls = SongSelectUi.Songs != null && p.Length > 2 ? SongSelectUi.Songs.Find(x => x.liveId == int.Parse(p[2])) : null;   // show a LoadingType (loading:<type>[:<live>], default the first song)
                    UiLoading.Run(UiLoading.Show(lt, lt == UiLoading.MusicInfo ? UiLoading.GroupColorsOf(ls != null ? ls.group : 1) : UiLoading.CharacterColors(), ls ?? (SongSelectUi.Songs != null && SongSelectUi.Songs.Count > 0 ? SongSelectUi.Songs[0] : null))); break; }
                case "loadhide": UiLoading.Run(UiLoading.Hide()); break;
                // filter / sort popup (UiFilterSorterPopup): sort opens it; fclear drops the stored filter, sorter and tab
                case "sort": if (sel != null) sel.OnSortBtn(); break;
                case "tips": if (sel != null) UiLiveDetailPopup.Open(MvApp.LastLiveId, arg.Length > 0 ? int.Parse(arg) : 0); break;   // PopupLiveDetail at a difficulty type (10..37)
                case "ltab": UiLiveDetailPopup.Tab(int.Parse(arg)); break;                                                                 // PopupLiveDetail tab 0 Song Info, 1 Reward
                case "lclose": UiLiveDetailPopup.Close(); break;
                case "lscroll": UiLiveDetailPopup.ScrollTo(float.Parse(arg, System.Globalization.CultureInfo.InvariantCulture)); break;   // 1 top, 0 bottom
                case "hit": if (sel != null) sel.LogHits(arg); break;   // log the UI raycast hits at a node centre (input debugging)
                case "click": if (sel != null) sel.Click(arg); break;   // a real EventSystem click at a node centre
                case "hitgrid": if (sel != null) sel.HitGrid(arg); break;
                case "clickxy": ClickXY(float.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture), float.Parse(p[2], System.Globalization.CultureInfo.InvariantCulture)); break;   // x:y from the top-left (screenshot pixels)
                // downloads (Download/Ui/UiDownloads.cs): dl = deck DownloadButton, popok / popno = the top message popup's
                // OK / Cancel, dlwait[:<s>] = wait until the running download ends (default 900 s), dlcancel, manage = the
                // song select's download manager, mdel:<mv dir> = its Delete (opens the confirmation), mclose
                case "dl": if (deck != null) deck.OnDownloadButton(); yield return new WaitForSecondsRealtime(0.5f); break;
                case "popok": UiMessagePopup.PressTop(true); yield return new WaitForSecondsRealtime(0.5f); break;
                case "popno": UiMessagePopup.PressTop(false); yield return new WaitForSecondsRealtime(0.5f); break;
                case "dlwait":
                {
                    float lim = arg.Length > 0 ? float.Parse(arg, System.Globalization.CultureInfo.InvariantCulture) : 900f, t0 = Time.realtimeSinceStartup;
                    yield return new WaitForSecondsRealtime(0.5f);
                    while ((UiDownloadJob.Running != null || UiLoading.Busy) && Time.realtimeSinceStartup - t0 < lim) yield return new WaitForSecondsRealtime(0.25f);
                    Debug.Log("[UITEST] dlwait done after " + (Time.realtimeSinceStartup - t0).ToString("F1") + " s, running=" + (UiDownloadJob.Running != null));
                    break;
                }
                case "search": UiSongSearch.Set(arg); yield return new WaitForSecondsRealtime(1.5f); break;   // CUSTOM song search text
                case "songdl": if (sel != null) sel.TestSongDownload(); yield return new WaitForSecondsRealtime(0.5f); break;    // per-song Download
                case "songdel": if (sel != null) sel.TestSongDelete(); yield return new WaitForSecondsRealtime(0.5f); break;     // per-song Delete
                case "playsong": if (sel != null) sel.TestPlaySong(); yield return new WaitForSecondsRealtime(0.5f); break;    // 2D song "Play Song" / "Stop Song"
                case "songpause": if (sel != null) sel.TestSongPause(); break;   // 2D song player: what Space does
                case "mvspace": { var mu = Object.FindAnyObjectByType<MvUi>(); if (mu != null) mu.SpaceToggle(); } break;   // MV: what Space does
                case "songseek": if (sel != null) sel.TestSongSeek(float.Parse(arg, System.Globalization.CultureInfo.InvariantCulture)); break;   // 2D song player: seek to fraction <0-1>
                case "sv": if (UiSettingsPopup.Current != null) foreach (var r in UiSettingsPopup.Current.GetComponentsInChildren<UnityEngine.UI.ScrollRect>()) if (r.isActiveAndEnabled) r.verticalNormalizedPosition = float.Parse(arg, System.Globalization.CultureInfo.InvariantCulture); yield return new WaitForSecondsRealtime(0.3f); break;   // settings scroll to <0 bottom - 1 top>
                case "dlcancel": if (UiDownloadJob.Running != null) UiDownloadJob.Running.Cancel(); break;
                case "fnone": if (sel != null) sel.TestUnfiltered(); yield return new WaitForSecondsRealtime(2.5f); break;   // unfiltered list, not saved
                case "manage": if (sel != null) sel.OpenDownloads(); yield return new WaitForSecondsRealtime(0.6f); while (UiDownloadManager.Scanning) yield return null; break;   // the list is built once the scan (worker) is done
                case "mdel": UiDownloadManager.RequestDelete(arg); yield return new WaitForSecondsRealtime(0.5f); break;
                case "mclose": UiDownloadManager.Close(); yield return new WaitForSecondsRealtime(0.5f); break;
                case "mtab": UiDownloadManager.SetTab(int.Parse(arg)); yield return new WaitForSecondsRealtime(0.5f); break;   // 0 MVs, 1 Outfits
                case "dlsuits": UiDownloadManager.RequestAllOutfits(); yield return new WaitForSecondsRealtime(0.5f); break;   // "Download all outfits" (confirm popup)
                case "dlsuit": UiDownloadManager.RequestSuit(arg); yield return new WaitForSecondsRealtime(0.5f); break;     // one outfit: <id> or smallest
                case "settings": if (sel != null) sel.OpenSettings(); yield return new WaitForSecondsRealtime(0.6f); break;
                case "showcase": if (sel != null) { sel.StartShowcase(); yield break; } break;   // CUSTOM showcase with the stored outfit choice; the MVs continue
                case "scdry": if (sel != null) sel.TestShowcaseDry(int.Parse(arg), int.Parse(p[2])); yield return null; break;   // TEST scdry:<starts>:<picks>: the showcase's random orders and per-MV picks, nothing played (Showcase.TestDry)
                // playdir:<mvs dir>: an MV the list cannot reach (the movie lives 92997-92999 are not Basic), started as the deck and
                // the showcase start one (music-information loading screen, then MvApp.PlayMv); the MV continues
                case "playdir": if (sel != null) { UiLoading.Run(PlayDirCo(arg)); yield break; } break;
                case "scpopup": if (sel != null) sel.OpenShowcase(); yield return new WaitForSecondsRealtime(0.6f); break;
                case "scstep": if (mvp != null) { Showcase.Step(int.Parse(arg)); yield break; } break;   // showcase next (1) / previous (-1), as N / B
                case "sclose": UiSettingsPopup.Close(); yield return new WaitForSecondsRealtime(0.5f); break;
                case "scycle": UiSettingsPopup.Cycle(int.Parse(arg)); yield return new WaitForSecondsRealtime(0.2f); break;   // next value of option row <n> of the tab on screen
                case "stab": UiSettingsPopup.Tab(int.Parse(arg)); yield return new WaitForSecondsRealtime(0.3f); break;       // settings popup tab <n> (0 Picture, 1 Playback, 2 Outfits; 12-08)
                case "fclear": foreach (var k in UiSongFilter.TestKeys) PlayerPrefs.DeleteKey(k); PlayerPrefs.Save(); break;   // the -uitest keys (UiSongFilter.KeyPrefix), never the user's
                case "ftab": if (sel != null && sel.FilterPopup != null) sel.FilterPopup.TestTab(arg == "filter"); break;
                case "fcond": if (sel != null && sel.FilterPopup != null) sel.FilterPopup.TestCond(int.Parse(arg), int.Parse(p[2])); break;   // fcond:<category>:<condition>
                case "fsort": if (sel != null && sel.FilterPopup != null) sel.FilterPopup.TestSort(int.Parse(arg)); break;
                case "forder": if (sel != null && sel.FilterPopup != null) sel.FilterPopup.TestOrder(arg == "desc" ? UiSongFilter.Desc : UiSongFilter.Asc); break;
                case "fscroll": if (sel != null && sel.FilterPopup != null) sel.FilterPopup.TestScroll(float.Parse(arg, System.Globalization.CultureInfo.InvariantCulture)); break;   // filter list 1 top, 0 bottom
                case "fok": if (sel != null && sel.FilterPopup != null) sel.FilterPopup.TestOk(); break;
                case "freset": if (sel != null && sel.FilterPopup != null) sel.FilterPopup.TestReset(); break;
                case "fcancel": if (sel != null && sel.FilterPopup != null) sel.FilterPopup.TestCancel(); break;
            }
        }
    }

    static void DumpTree(string name)
    {
        foreach (var t in Resources.FindObjectsOfTypeAll<RectTransform>())
            if (t.name == name && t.gameObject.scene.IsValid()) DumpNode(t, 0);
    }
    static void DumpNode(RectTransform t, int depth)
    {
        if (depth > 6) return;
        var g = t.GetComponent<UnityEngine.UI.Graphic>(); var cr = t.GetComponent<CanvasRenderer>();
        Debug.Log("[UITREE] " + new string(' ', depth * 2) + t.name + " act=" + t.gameObject.activeSelf + "/" + t.gameObject.activeInHierarchy
            + " rect=" + t.rect + " pos=" + t.anchoredPosition + " anch=" + t.anchorMin + t.anchorMax + " piv=" + t.pivot + " scale=" + t.localScale
            + " world=" + t.position + (t.parent != null ? " parent=" + t.parent.name : "")
            + (t.GetComponent<UnityEngine.UI.ScrollRect>() != null ? " vnorm=" + t.GetComponent<UnityEngine.UI.ScrollRect>().verticalNormalizedPosition : "")
            + (g != null ? " " + g.GetType().Name + " a=" + g.color.a + " en=" + g.enabled + " mat=" + (g.materialForRendering != null ? g.materialForRendering.name + "/" + g.materialForRendering.shader.name : "null") : "")
            + (g is UnityEngine.UI.Text ? " text=\"" + ((UnityEngine.UI.Text)g).text + "\" chars=" + ((UnityEngine.UI.Text)g).cachedTextGenerator.characterCount + " quads=" + ((UnityEngine.UI.Text)g).cachedTextGenerator.verts.Count / 4 : "")
            + (cr != null ? " cull=" + cr.cull + " cra=" + cr.GetAlpha() + " depth=" + cr.absoluteDepth + " mats=" + cr.materialCount : "")
            + " comps=" + string.Join("|", t.GetComponents<Component>().Select(c => c == null ? "null" : c.GetType().Name).ToArray()));
        foreach (Transform c in t) if (c is RectTransform) DumpNode((RectTransform)c, depth + 1);
    }

    static IEnumerator PlayDirCo(string dir)
    {
        yield return UiLoading.Show(UiLoading.MusicInfo, UiLoading.GroupColorsOf(1), SongSelectUi.Songs != null && SongSelectUi.Songs.Count > 0 ? SongSelectUi.Songs[0] : null);
        MvApp.PlayMv(Path.Combine(MvApp.MvsDir, dir), null);
    }

    // song select after the deck screen closed: continue the script there
    public static void Resume(MonoBehaviour screen) { Attach(screen); }
}
