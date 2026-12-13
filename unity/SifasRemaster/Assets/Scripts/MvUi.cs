using System.Collections;
using UnityEngine;
using UnityEngine.Playables;

// MV-mode scene logic around the 3D live, ported from LLAS.Scene.Live.Mv (see scratchpad mv_deck_rules.md §3-4):
//  - LiveMvManager states / pause flow (PauseLiveMv 0x20F90C8, OpenMenu 0x20F9178, ResumeLiveMv 0x20F93E4, OnBackKey 0x20F98A4,
//    FinishLiveMv 0x20F94B4, BreakLiveMv 0x20F96E0) and LiveMvPausePopup (Exit / Hide UI / Resume MV; back key = Resume).
//  - Pause effects: LiveTimeScaleChanger.Pause/Resume (Time.timeScale 0 / 1), LiveDirectorBase (timeline), LiveMusicMachine
//    FadeOutPauseMusic / FadeInResumeMusic with MConstant LiveMusicFadeMsec (m_constant_int 182 = 100 ms).
//  - LiveMvDarkFilterField (0x20F8898..0x20F8CA0): black overlay, alpha = 1 - brightness; start: brightness 0 -> 1 over 2 s,
//    natural end: -> 0.5 over 0.25 s. Exit (Break) does not dim.
//  - CameraAspectMarginCover (Initialize 0x2F5E2CC, SetDraw 0x2F5E718) when the "Video Mode Screen Ratio" setting is on:
//    corrector forced to Standard, black bars around CameraAspectCorrector.GetStandardRect (0x2F5E088) + 1 px each.
// The popup is drawn with IMGUI until the game's own UI prefabs are ported.
public class MvUi : MonoBehaviour
{
    public enum State { Initializing = 0, Playing = 1, Paused = 2, OpenedMenu = 3, Finalizing = 4 }
    public State state = State.Initializing;
    public PlayableDirector director;
    public AudioSource music;
    public LLAS.Scene.Live.Components.CameraAspectCorrector corrector;
    public bool screenRatio;                 // LiveSettingVO.LiveMvScreenRatio (unset = false)
    public System.Func<bool> musicFinished;
    public System.Action onExit;             // after FinishMv: the game transitions to LiveMusicSelectScene
    public bool Broke;                       // CUSTOM showcase: the MV ended by Exit (BreakLiveMv), not at its end
    public System.Action onPause, onResume;  // other PauseMBus / ResumeMBus listeners (LiveMovieDirector)
    public bool IsMusicFading { get { return musicFade != null; } }

    const float MusicFadeSec = 0.1f;          // m_constant_int 182 LiveMusicFadeMsec = 100
    float fadeFrom, fadeTo, fadeLen, fadeTime, brightness;   // dark filter
    bool filterOn;
    Texture2D black;
    float musicVolume = 1f;
    Coroutine musicFade;

    void Awake()
    {
        black = new Texture2D(1, 1); black.SetPixel(0, 0, Color.black); black.Apply();
        filterOn = true; brightness = 0f; fadeFrom = fadeTo = 0f; fadeLen = 0f;   // Initialize: black until the start message
    }

    void OnDestroy() { if (black != null) Destroy(black); }

    // LiveStartEffectBegin -> OnInitializeMessage: settingBrightness = 1, StartFade(1, 2 s)
    public void Begin()
    {
        if (music != null) musicVolume = music.volume;
        if (screenRatio && corrector != null) corrector.mode = LLAS.Scene.Live.Components.CameraAspectCorrector.CorrectionMode.Standard;
        state = State.Playing;
        StartFade(1f, 2f);
        float tp; if (float.TryParse(CmdArgs.Value("-testpausesame") ?? "", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out tp)) StartCoroutine(TestPauseSame(tp));
    }

    // TEST (-testpausesame <s>): at music time s, pause and reset the audio in the same frame (an output device change
    // right as the user pauses), log whether the song stays paused, then resume and log whether it plays on
    IEnumerator TestPauseSame(float at)
    {
        while (music == null || music.time < at) yield return null;
        PauseLiveMv();
        AudioDeviceWatch.TestReset("-testpausesame");
        for (int i = 0; i < 3; i++)
        {
            yield return new WaitForSecondsRealtime(1f);
            Debug.Log(string.Format("[TEST] paused + reset: music playing {0}, at {1:F3} s, state {2}", music.isPlaying, music.time, state));
        }
        OpenMenu(); ResumeLiveMv();
        yield return new WaitForSecondsRealtime(1.5f);
        Debug.Log(string.Format("[TEST] after resume: music playing {0}, at {1:F3} s, state {2}", music.isPlaying, music.time, state));
    }

    void StartFade(float to, float len) { fadeFrom = brightness; fadeTo = to; fadeLen = len; fadeTime = 0f; filterOn = true; }

    void Update()
    {
        // LiveMvDarkFilterField.Update: Lerp(from, to, Clamp01(InverseLerp(0, len, t))); renderer off once faded to > 0.999
        if (filterOn)
        {
            fadeTime += Time.unscaledDeltaTime;
            brightness = Mathf.Lerp(fadeFrom, fadeTo, fadeLen > 0f ? Mathf.Clamp01(Mathf.InverseLerp(0f, fadeLen, fadeTime)) : 1f);
            if (fadeLen > 0f && fadeTime >= fadeLen && fadeTo > 0.999f) filterOn = false;
        }
        // ProcessInput 0x20F99EC: GetKeyDown(Escape) -> OnBackKey; else if Playing/Paused and IsTouchBegan 0x20F9A78:
        // Paused -> OpenMenu, Playing -> PauseLiveMv (paused, no menu until the next tap)
        // CUSTOM (not with -originalui; only where the seek bar exists, i.e. not in video MVs, which keep the game's tap so
        // the pause menu stays reachable by mouse): a tap pauses / resumes like a video player, and the pause menu opens from
        // the seek bar's menu button or Escape (from Playing too)
        bool tapToggles = !MvSettings.OriginalUi && MvSeekBar.Current != null;
        if (Input.GetKeyDown(KeyCode.Escape)) { if (tapToggles && state == State.Playing) OpenMenuNow(); else OnBackKey(); }
        // CUSTOM (user 2026-11-21, "make space pause ... and continue"; not with -originalui): Space pauses / resumes, no menu
        else if (!MvSettings.OriginalUi && Input.GetKeyDown(KeyCode.Space) && (state == State.Playing || state == State.Paused)) SpaceToggle();
        else if ((state == State.Playing || state == State.Paused) && IsTouchBegan())
        {
            if (state == State.Playing) PauseLiveMv();
            else if (tapToggles) ResumeFromPaused();
            else OpenMenu();
        }
        if (state == State.Playing && musicFinished != null && musicFinished()) FinishLiveMv();
    }

    // IsTouchBegan 0x20F9A78: mouse (no touch support, mouse present) -> GetMouseButtonDown(0); touch -> any touch with phase Began
    static bool IsTouchBegan()
    {
        if (Input.GetMouseButtonDown(0) && !CameraModes.CapturesMouse && !MvSeekBar.HitsMouse) return true;   // CUSTOM (both false with -originalui): orbit modes own the left drag (a click still pauses, CameraModes); a press on the seek bar seeks, it does not pause
        for (int i = 0; i < Input.touchCount; i++) if (Input.GetTouch(i).phase == TouchPhase.Began) return true;
        return false;
    }

    // OnBackKey 0x20F98A4 (44 bytes): state 1 Playing -> PauseLiveMv only (b 0x20f90c8); state 2 Paused -> OpenMenu
    // (b 0x20f9178); any other state -> ret. With the menu open the back key belongs to the popup: LiveMvPausePopup.Order
    // 0x20F9320 sets BackKeyTargetButton = Positive (Nullable(0), set_BackKeyTargetButton at 0x20f93cc), registered by
    // BasicPopupFrame.OnCompleteOpen 0x2BA58E4: it presses Resume MV, i.e. the Out transition then ResumeLiveMv.
    void OnBackKey()
    {
        if (state == State.Playing) PauseLiveMv();
        else if (state == State.Paused) OpenMenu();
        else if (state == State.OpenedMenu) PressResume();
    }

    // the popup's Positive button (Resume MV); a ProductButton press, so the shared cool time applies (BasicPopupFrame.json)
    void PressResume()
    {
        if (popupT == null) { if (popup == null) ResumeLiveMv(); return; }   // IMGUI fallback: no transition
        if (popupT.IsTransitioning || !UiSubmitLock.TryLock()) return;
        ClosePopup(ResumeLiveMv);
    }

    public void PauseLiveMv()
    {
        if (state != State.Playing && state != State.Paused && state != State.OpenedMenu) return;
        bool wasPlaying = state == State.Playing;
        state = State.Paused;
        if (!wasPlaying) return;
        Time.timeScale = 0f;                                     // LiveTimeScaleChanger.Pause
        if (director != null) { director.Pause(); pausedAt = director.time; }   // LiveDirectorBase
        else if (music != null) pausedAt = music.time;           // movie MV: the music is the clock
        if (music != null) { AudioDeviceWatch.Hold(music, true); FadeMusic(false); }   // LiveMusicMachine.FadeOutPauseMusic(100 ms)
        if (onPause != null) onPause();
    }

    void OpenMenu() { if (state == State.Paused) { state = State.OpenedMenu; ShowPopup(); } }
    // CUSTOM (seek bar menu button, Escape): pause if playing, then the pause menu
    public void OpenMenuNow() { if (state == State.Playing) PauseLiveMv(); OpenMenu(); }

    // LiveMvPausePopup.Order (0x20F9320) in the game's BasicPopupFrame: Negative = Exit (Break), Optional = Hide UI (back to
    // Paused), Positive = Resume MV; OnApply 0x20FAE88 fills jacket, name, author and stage name (stage row hidden when Is2dOnly).
    // Texts (LiveMvPauseVO ctor 0x25EB988): PopupTitle dic 52 "Pause", Break dic 53 "Exit", Hide dic 54 (live_pose_l_p103: an
    // inline <img> tex_inlineimage_icon_fullscreen_2 + "Hide UI"), Resume dic 55 "Resume MV". Stage = m_live_mv
    // .live_3d_asset_master_id -> m_live_3d_asset.live_stage_master_id -> m_live_stage.stage_name (0x25ebb40..0x25ebbdc), i.e.
    // the rendered stage, which differs from the m_live_mv stage for 10004/10009/10068/11022/11072/12096 position 3.
    public int liveId; public string stageName, mvDirName; public bool is2dOnly;
    GameObject popup;
    void ShowPopup()
    {
        HidePopup();
        if (!MvApp.HasUi || !UiBuilder.Init(MvApp.UiExportDir)) return;   // IMGUI fallback in OnGUI
        UiStrings.Load(System.IO.Path.Combine(MvApp.UiDataDir, "strings.json"));
        var body = UiBuilder.LoadScreen("LiveMvPause"); if (body == null) return;
        UiTree ft;
        popupT = UiPopup.Create("LiveMvPausePopup", 10, false, out ft);   // the MV pause sets IsBlurBackground = false (0x20FAC80)
        if (popupT == null) return;
        popup = popupT.gameObject;
        var canvas = popup.GetComponent<Canvas>();
        // the frame prefab carries its own Camera/UICanvas: keep UICanvas' children on our canvas
        var content = ft.Find("Window/Background/Content") ?? ft.Find("Content");
        var bt = UiBuilder.Build(body, content != null ? content.transform : canvas.transform);
        ft.SetText("Window/Background/Header/TitleText", UiStrings.Dic(52) ?? "Pause");
        SetButton(ft, "ButtonNegativeM", UiStrings.DicRaw(53) ?? "Exit", () => ClosePopup(BreakLiveMv));
        SetButton(ft, "ButtonOptionalM", UiStrings.DicRaw(54) ?? "Hide UI", () => ClosePopup(() => { state = State.Paused; }));
        SetButton(ft, "ButtonPositiveM", UiStrings.DicRaw(55) ?? "Resume MV", () => ClosePopup(ResumeLiveMv));
        var song = MvApp.HasUi ? SongSelectUi.LoadSongs().Find(x => x.liveId == liveId) : null;
        // CUSTOM (user 12-03): an arcade-only song names the stage it plays on (an arcade stage, else the borrowed SIFAS stage)
        var arcSt = song != null && song.arcadeOnly && ArcStageModel.On ? ArcStageModel.Requested : null;
        if (song != null)
        {
            bt.SetText("NameText", song.name);
            bt.SetText("MusicInformationText", SongSelectUi.AuthorLine(song, arcSt));   // OnApply: author (m_live copyright text)
            var jk = bt.Find("Jacket");
            if (jk != null && !string.IsNullOrEmpty(song.jacket))
            {
                var ri = jk.GetComponent<UnityEngine.UI.RawImage>() ?? jk.AddComponent<UnityEngine.UI.RawImage>();
                ri.texture = UiBuilder.LoadTexture(System.IO.Path.Combine(MvApp.UiDataDir, song.jacket));
            }
        }
        if (stageName == null && song != null && mvDirName != null)
        {   // by folder name: an arcade-only song's dir is an absolute path (SongSelectUi.AddArcadeOnly), mvDirName is the folder
            var mv = song.mvs.Find(m => m.S("dir") != null && System.IO.Path.GetFileName(m.S("dir").TrimEnd('\\', '/')) == mvDirName);
            if (mv != null) stageName = RenderedStageName(mv);
        }
        if (song != null) is2dOnly = song.is2dOnly;
        // a SIFAS song on an arcade stage (Showcase Random, its Arcade Stage toggle) names that stage, not its own (user 12-04, photo 79)
        var sifasOnArc = song != null && !song.arcadeOnly && !MvSettings.OriginalUi && ArcStageModel.On ? ArcStageModel.Requested : null;
        bt.SetText("StageText", SongSelectUi.ArcadeOnlyStageName(song, arcSt) ?? (sifasOnArc != null ? UiDeckPopups.ArcStageName(sifasOnArc) : null) ?? stageName ?? "");
        var st = bt.Find("StageText"); if (st != null) st.SetActive(!is2dOnly);
        popupT.Open();
    }

    // m_live_stage.stage_name of the rendered stage (songs.json rendered_stage_id): the export's rendered_stage_name when present,
    // else the stage_name of any m_live_mv row of any song with that stage id, else the m_live_mv stage (same name in EN today)
    static string RenderedStageName(System.Collections.Generic.Dictionary<string, object> mv)
    {
        var n = mv.S("rendered_stage_name"); if (n != null) return n;
        var rid = mv.S("rendered_stage_id");
        if (rid != null && rid != mv.S("stage_id"))
            foreach (var s in SongSelectUi.LoadSongs())
                foreach (var m in s.mvs)
                    if (m.S("stage_id") == rid && m.S("stage_name") != null) return m.S("stage_name");
        return mv.S("stage_name");
    }

    // raw: the dic text with its markup; a leading inline <img> becomes a UiInlineImage (dic 54's fullscreen icon)
    void SetButton(UiTree t, string n, string raw, System.Action a)
    {
        var g = t.Find(n); if (g == null) return;
        g.SetActive(true);
        foreach (var tx in g.GetComponentsInChildren<UnityEngine.UI.Text>(true)) { tx.text = UiStrings.Clean(raw).Trim(); UiInlineImage.Attach(tx, raw); }
        // BasicPopupFrame.json footer buttons: colleague {group 0, coolTime 0.2}
        t.OnClick(n, () => { if (popupT != null && popupT.IsTransitioning) return; if (UiSubmitLock.TryLock()) a(); });
    }

    UiPopup popupT;
    void HidePopup() { if (popup != null) Destroy(popup); popup = null; popupT = null; }
    // BasicPopupFrame close: the Out transition runs, then the button action (ProductBasicPopupTransition.Close(onClosed))
    void ClosePopup(System.Action then)
    {
        if (popupT == null) { HidePopup(); then(); return; }
        if (popupT.IsTransitioning) return;
        var p = popupT; popupT = null;
        p.Close(() => { if (popup == p.gameObject) popup = null; then(); });
    }

    // CUSTOM (Space, UiTest mvspace): pause / resume without the menu
    public void SpaceToggle()
    {
        if (state == State.Playing) PauseLiveMv(); else if (state == State.Paused) ResumeFromPaused(); else return;
        Debug.Log("[UI] space: " + (state == State.Playing ? "resumed" : "paused") + (music != null ? " at " + music.time.ToString("F3") : "") + (director != null ? ", director " + director.time.ToString("F3") : ""));
    }

    // CUSTOM (MvSeekBar play button): resume straight from Paused, without the pause menu (the game resumes only from it)
    public void ResumeFromPaused()
    {
        if (state != State.Paused) return;
        state = State.OpenedMenu; ResumeLiveMv();
    }

    public void ResumeLiveMv()
    {
        if (state != State.OpenedMenu) return;
        HidePopup();
        state = State.Playing;
        Time.timeScale = 1f;                                     // LiveTimeScaleChanger.Resume
        if (music != null) { AudioDeviceWatch.Hold(music, false); FadeMusic(true); }   // FadeInResumeMusic(100 ms)
        if (director != null) director.Resume();
        if (onResume != null) onResume();
    }

    void FadeMusic(bool fadeIn)
    {
        if (musicFade != null) StopCoroutine(musicFade);
        musicFade = StartCoroutine(FadeRoutine(fadeIn));
    }

    // The picture stops at once on pause while the song fades out for 100 ms, so the song is 0.1 s further on when it stops
    // (the game's LiveMusicMachine does the same). Resume puts it back where the picture stopped (the director's time, which
    // also follows a seek made while paused; a movie MV's music time at the pause), so pause + resume skips nothing. A seek
    // during the fade-out (director time moved) ends the fade at once, so the song does not run on past the seek point.
    double pausedAt = -1;
    IEnumerator FadeRoutine(bool fadeIn)
    {
        if (fadeIn)
        {
            double back = director != null ? director.time : pausedAt;
            if (back >= 0 && music.clip != null && back < music.clip.length) music.time = (float)back;
            pausedAt = -1;
            music.volume = 0f; music.UnPause();
        }
        float t = 0f;
        while (t < MusicFadeSec)
        {
            if (!fadeIn && director != null && director.time != pausedAt) break;   // seeked while fading out
            t += Time.unscaledDeltaTime;
            float k = Mathf.Clamp01(t / MusicFadeSec);
            music.volume = musicVolume * (fadeIn ? k : 1f - k);
            yield return null;
        }
        music.volume = fadeIn ? musicVolume : 0f;
        if (!fadeIn) music.Pause();
        Debug.Log("[UI] music " + (fadeIn ? "resumed" : "paused") + " after " + t.ToString("F3") + " s at " + music.time.ToString("F3"));
        musicFade = null;
    }

    // FinishLiveMv: Playing -> Finalizing, LiveEndEffect (dark filter to 0.5 over 0.25 s), StopWait(1 s), then FinishMv -> next scene
    void FinishLiveMv()
    {
        state = State.Finalizing;
        if (liveId > 0 && !MvSettings.OriginalUi) MvSettings.AddPlay(liveId);   // custom 4.6 play count: an MV counts when it plays to its end (not on Exit)
        StartFade(0.5f, 0.25f);   // StartFade(settingBrightness * 0.5, 0.25 s), settingBrightness = 1
        StartCoroutine(StopWait(1f));
    }

    // BreakLiveMv: from Playing or OpenedMenu -> Finalizing, LiveBreakEffect (no dim), StopWait(0)
    void BreakLiveMv()
    {
        if (state != State.Playing && state != State.OpenedMenu) return;
        state = State.Finalizing; Broke = true;
        StartCoroutine(StopWait(0f));
    }

    IEnumerator StopWait(float sec)
    {
        float t = 0f;
        while (t < sec) { t += Time.unscaledDeltaTime; yield return null; }
        Time.timeScale = 1f;
        if (onExit != null) onExit();
    }

    void OnGUI()
    {
        GUI.depth = 0;
        int W = Screen.width, H = Screen.height;
        // dark filter (renderQueue 1900, LiveUI sorting layer: over the 3D view)
        if (filterOn && brightness < 0.999f)
        {
            var c = GUI.color; GUI.color = new Color(0, 0, 0, 1f - brightness);
            GUI.DrawTexture(new Rect(0, 0, W, H), black); GUI.color = c;
        }
        if (screenRatio && corrector != null && state != State.Initializing) DrawMarginCover(W, H);
        if (state == State.OpenedMenu && popup == null) DrawPopup(W, H);
    }

    // CameraAspectMarginCover.Initialize: bars between the screen and GetStandardRect, each 1 px larger
    void DrawMarginCover(int W, int H)
    {
        // GetEverythingRect 0x2F5DF84 / GetStandardRect 0x2F5E088 (Standard mode: correction = Clamp(aspect/16:9, 0.75, 1))
        float aspect = (float)W / H, corr = Mathf.Clamp(aspect / 1.7777778f, 0.75f, 1f);
        float ew = corr * (2.1653333f / aspect) * W;
        float w = ew / 1.218f, h = w * 0.5625f, x = (W - w) * 0.5f, y = (H - h) * 0.5f;
        var r = new Rect(x, y, w, h);
        if (r.yMin > 0f) GUI.DrawTexture(new Rect(0, 0, W, r.yMin + 1f), black);                       // top
        if (r.yMax < H) GUI.DrawTexture(new Rect(0, r.yMax - 1f, W, H - r.yMax + 1f), black);            // bottom
        if (r.xMin > 0f) GUI.DrawTexture(new Rect(0, 0, r.xMin + 1f, H), black);                       // left
        if (r.xMax < W) GUI.DrawTexture(new Rect(r.xMax - 1f, 0, W - r.xMax + 1f, H), black);            // right
    }

    // LiveMvPausePopup: title "Pause"; Negative = Exit (Break), Optional = Hide UI (back to Paused), Positive = Resume MV
    void DrawPopup(int W, int H)
    {
        var c = GUI.color; GUI.color = new Color(0, 0, 0, 0.5f); GUI.DrawTexture(new Rect(0, 0, W, H), black); GUI.color = c;
        float pw = Mathf.Min(520f, W * 0.8f), ph = 170f;
        var box = new Rect((W - pw) * 0.5f, (H - ph) * 0.5f, pw, ph);
        GUI.Box(box, "Pause");
        float bw = (pw - 40f) / 3f, by = box.y + ph - 60f;
        if (GUI.Button(new Rect(box.x + 10f, by, bw, 44f), "Exit")) BreakLiveMv();
        if (GUI.Button(new Rect(box.x + 20f + bw, by, bw, 44f), "Hide UI")) state = State.Paused;
        if (GUI.Button(new Rect(box.x + 30f + 2 * bw, by, bw, 44f), "Resume MV")) ResumeLiveMv();
    }
}
