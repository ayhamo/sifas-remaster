using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.Video;

// Video-only MVs (LiveMvMovieScene, LiveMovieDirector, LiveMoviePlayer; see scratchpad mv_deck_rules.md §3).
// The game plays the CRI Mana movie with its own audio tracks off and the song from LiveMusicMachine (m_live.bgm_path);
// the movie is seeked to the music time (MusicTimeToMovieFrame, offset 0) when it starts and again after every pause,
// with no drift correction in between. Background = m_live_movie.stage_background_asset_path.
// Here: H.264 remuxed to MP4 (scripts/mvlib.py) on a Unity VideoPlayer. Layout (library/ui_probe/remaining_ui.md C): level91
// MovieSprite is a 28.5 x 16.2 world-unit quad; LiveMoviePlayer.SetSprite 0x20ED378 hides the background when its texture is
// <= 10 px high (all m_live_movie rows: 1x1 black) and sets LiveMovieCameraAspectCorrector full-size mode, where Resize
// 0x2919ED8 gives orthographicSize = aspect <= 16:9 ? 14.2222 / aspect : 8.
// End of movie: Setup(path, 0, isLoop false) (LiveMovieDirector.InitializeAsync) -> PlayMovie 0x20EE5C4 Player.Loop(false); nothing
// in LiveMoviePlayer reacts to the end (only PlayMovie's start calls Stop). In CRI's managed side, Player.InternalUpdate
// 0x37AA928 fetches frames only while nativeStatus == Playing(5) and ORs isFrameAvailable (+0x51) on; it is cleared only on
// Error(7) (0x37AAD54) or by Stop 0x37A7E3C (DisableInfos 0x37A7F68 inlined at 0x37A7EB0). So at PlayEnd CriManaMovieMaterial.Update 0x521531C keeps
// isMaterialAvailable (UpdateMaterial 0x37AAE84 = frame available && renderer resource bound && status != 9) and
// CriManaMovieController.OnMaterialAvailableChanged 0x5215528 never swaps the sprite back: the last frame stays on screen
// until the scene unloads. Here the non-looping VideoPlayer stops and its RenderTexture keeps the last frame, drawn while
// started: same result. (The renderer resource's native UpdateMaterial, vtable +0x1D8, was not followed into libcri_ware_unity.so.)
public class MvMovie : MonoBehaviour
{
    public MvUi ui;
    public AudioSource music;
    VideoPlayer vp;
    RenderTexture rt;
    Texture2D background;
    bool started;
    bool audioOnly;   // CUSTOM: a 2D-only song's full audio (Planner.PlanSong), background = the song's jacket

    public IEnumerator Run(string moviePath, string backgroundPath, System.Action onExit, bool audioOnly = false)
    {
        this.audioOnly = audioOnly;
        // as the 3D MV: -nomusic plays silent (the music still runs as the clock), and the "Video Mode Screen Ratio" setting
        // is the UI's state here too (MvPlayer.Start sets it for 3D)
        if (music != null && CmdArgs.Has("-nomusic")) { music.mute = true; Debug.Log("[MOVIE] -nomusic: the song runs muted as the clock"); }
        ui.screenRatio = CmdArgs.Has("-mvratio") || MvSettings.ScreenRatio;
        if (File.Exists(backgroundPath))
        {
            background = new Texture2D(2, 2);
            background.LoadImage(File.ReadAllBytes(backgroundPath));
        }
        var cam = new GameObject("MovieCamera").AddComponent<Camera>();
        cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = Color.black; cam.cullingMask = 0;
        // the song is the movie's clock and its end (MusicFinished): without it the MV "finished" at once, counted as played,
        // and never showed the video (audit 2026-11-28 #15). A missing or unloadable song leaves the MV as a missing video does.
        if (music == null || music.clip == null) { Fail("no song audio", onExit); yield break; }
        if (audioOnly)
        {
            ui.music = music;
            ui.onExit = onExit;
            if (UiLoading.Busy) UiLoading.Run(UiLoading.Hide());
            if (music != null) music.Play();
            started = true;
            ui.musicFinished = MusicFinished;
            ui.Begin();
            yield break;
        }
        // a missing or undecodable video ends the MV (back to the song select, or the showcase's next) instead of waiting
        // behind the loading screen for ever: no file, a VideoPlayer error, or no first frame within PrepareTimeout
        // -testmoviefail (TEST only): every video counts as missing, to exercise this exit from the UI
        if (string.IsNullOrEmpty(moviePath) || !File.Exists(moviePath) || CmdArgs.Has("-testmoviefail")) { Fail("no video file " + moviePath, onExit); yield break; }
        vp = gameObject.AddComponent<VideoPlayer>();
        vp.playOnAwake = false; vp.isLooping = false;
        vp.source = VideoSource.Url; vp.url = MvPlayer.FileUrl(moviePath);   // escaped ('#', '%', spaces in the library path)
        vp.audioOutputMode = VideoAudioOutputMode.None;              // enableMovieSound false: movie audio tracks off
        vp.renderMode = VideoRenderMode.RenderTexture;
        string error = null;
        vp.errorReceived += (p, msg) => { if (error == null) error = msg; };
        vp.Prepare();
        float waited = 0f;
        while (!vp.isPrepared && error == null && waited < PrepareTimeout) { waited += Time.unscaledDeltaTime; yield return null; }
        if (!vp.isPrepared) { Fail(error != null ? "video error: " + error : "video not prepared after " + PrepareTimeout + " s", onExit); yield break; }
        rt = new RenderTexture((int)vp.width, (int)vp.height, 0);
        vp.targetTexture = rt;
        Debug.Log("[MOVIE] " + Path.GetFileName(moviePath) + " " + vp.width + "x" + vp.height + " @ " + vp.frameRate + " fps, " + vp.frameCount + " frames");

        ui.music = music;
        ui.onPause += () => { if (vp != null) vp.Pause(); };
        ui.onResume += () => SeekToMusicAndPlay();                    // PauseCoroutine re-seeks to the music time, Resume plays
        ui.onExit = onExit;
        if (UiLoading.Busy) UiLoading.Run(UiLoading.Hide());   // scene_transitions.md case (c): wipe out once the movie starts
        if (music != null) music.Play();
        SeekToMusicAndPlay();
        started = true;
        ui.musicFinished = MusicFinished;
        ui.Begin();
    }

    const float PrepareTimeout = 20f;   // a local MP4 prepares in well under a second; this only catches a decoder that never answers

    void Fail(string why, System.Action onExit)
    {
        Debug.LogError("[MOVIE] " + why + ": leaving the MV");
        MvPlayer.ReportLoadError(why);   // from the UI: the song select shows it
        if (vp != null) { vp.Stop(); Destroy(vp); vp = null; }
        if (music != null) music.Stop();
        if (UiLoading.Busy) UiLoading.Run(FailExit(onExit));   // from the UI: the loading screen is up
        else if (onExit != null) onExit();                    // command line (-mv): no loading screen, no UI to start one
    }
    // the MV's loading screen goes first, then the exit (whose own loading screen must not start over a running wipe)
    static IEnumerator FailExit(System.Action onExit)
    {
        yield return UiLoading.Hide();
        if (onExit != null) onExit();
    }

    void SeekToMusicAndPlay()
    {
        if (vp == null) return;
        double t = music != null ? music.time : 0.0;
        vp.frame = (long)(vp.frameRate * t);                          // MusicTimeToMovieFrame: framerate * ms / 1000 + 0
        vp.Play();
    }

    void OnGUI()
    {
        GUI.depth = 10;   // under MvUi (dark filter, popup)
        if (Event.current.type != EventType.Repaint) return;
        if (audioOnly)
        {   // the jacket, square, 70 % of the screen height, centred on the black camera clear
            if (background == null) return;
            float side = Screen.height * 0.7f, jw = side * background.width / Mathf.Max(1, background.height);
            GUI.DrawTexture(new Rect((Screen.width - jw) * 0.5f, (Screen.height - side) * 0.5f, jw, side), background, ScaleMode.ScaleToFit);
            return;
        }
        bool fullSize = background == null || background.height <= 10;   // SetSprite: texture.height > 10 keeps the decoration sprite
        float aspect = (float)Screen.width / Screen.height, ortho, camY = 0f;
        if (fullSize) ortho = aspect <= 1.7777778f ? 14.2222f / aspect : 8f;   // Resize, full-size + spaceMode
        // Resize, not full size (no m_live_movie row uses it): aspect > 2 -> 23.703644 / aspect with the camera raised to
        // wideOffset.y = 10.321876 - ortho, else 18.35 / aspect at the origin
        else if (aspect > 2f) { ortho = 23.703644f / aspect; camY = 10.321876f - ortho; }
        else ortho = 18.35f / aspect;
        float px = Screen.height / (2f * ortho);   // pixels per world unit
        // not full size: SetSprite puts the stage sprite (ppu 100, pivot centre) on MovieBG (scale 2.75, z 10, behind MovieSprite
        // at z 5); x/y of both taken as 0 (remaining_ui.md C.1 lists only z)
        if (!fullSize) Quad(background.width * 0.0275f, background.height * 0.0275f, camY, px, background);
        if (rt != null && started) Quad(28.5f, 16.2f, camY, px, rt);   // MovieSprite quad 28.5 x 16.2, centred
    }

    static void Quad(float w, float h, float camY, float px, Texture tex)
    {
        GUI.DrawTexture(new Rect((Screen.width - w * px) * 0.5f, (Screen.height - h * px) * 0.5f + camY * px, w * px, h * px), tex, ScaleMode.StretchToFill);
    }

    // A-17: the song ended only when it stopped near the clip's end; an audio reset or a lost device stops it mid-song
    // (AudioDeviceWatch starts it again, and the video re-seeks to it on Restarted)
    int lastSamples;
    bool MusicFinished() { return started && music != null && !music.isPlaying && !ui.IsMusicFading && AudioDeviceWatch.PlayedToEnd(music, lastSamples); }
    void Update() { if (music != null && music.isPlaying) lastSamples = music.timeSamples; }
    void OnEnable() { AudioDeviceWatch.Restarted += OnAudioRestarted; }
    void OnDisable() { AudioDeviceWatch.Restarted -= OnAudioRestarted; }
    void OnAudioRestarted()
    {
        if (!started || vp == null || !vp.isPlaying) return;
        double was = vp.time; SeekToMusicAndPlay();
        Debug.Log("[MOVIE] audio restarted: video " + was.ToString("F2") + " s -> music " + (music != null ? music.time.ToString("F2") : "-") + " s");
    }

    void OnDestroy() { if (rt != null) { if (vp != null) vp.targetTexture = null; rt.Release(); Destroy(rt); } if (background != null) Destroy(background); }
}
