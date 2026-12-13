// CUSTOM (user 2026-11-21, "for 2d songs, just play the preview, and if i hit play, it would show a simple player with
// progress bar, and stop, and i can seek with it ... not loading just to play it"): a 2D-only song's full audio played
// right in song select. Play Song loads <mvs>/<live>_audio's bgm_file (the same file the movie player's audio mode used)
// and shows a progress bar with the time above the song buttons; the button reads "Stop Song" while it plays, with Pause / Resume next to it (user 2026-11-24; Space does the same). A click or
// drag on the bar seeks. Picking another song, or leaving song select, stops it; the preview of the picked song plays as before.
// Volume: Settings > Playback > MV song, not Song previews (the song-select previews only).
using System.IO;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public class UiSongPlayer : MonoBehaviour
{
    [System.Serializable] class Manifest { public string bgm_file; }

    public SongSelectUi.Song Song { get; private set; }
    public bool Active { get { return Song != null; } }
    public System.Action onChanged;   // the owner re-labels its Play Song button
    public System.Action onFinished;  // played to its end (not Stop): the owner goes back to the song's preview, as after "Stop Song"

    AudioSource src;
    RectTransform bar; Image fill; Text timeText;
    Coroutine loadCo;

    public static UiSongPlayer Create(GameObject host)
    {
        var p = host.AddComponent<UiSongPlayer>();
        p.src = host.AddComponent<AudioSource>(); p.src.loop = false; p.src.playOnAwake = false;
        return p;
    }

    public static string WavOf(string songDir)
    {
        try
        {
            var m = JsonUtility.FromJson<Manifest>(File.ReadAllText(Path.Combine(songDir, "manifest.json")));
            if (m == null || string.IsNullOrEmpty(m.bgm_file)) return null;
            return SifasDownload.AudioPaths.Resolve(Path.GetFullPath(Path.Combine(songDir, m.bgm_file)));   // a .wav name finds its kept .awb
        }
        catch (System.Exception e) { Debug.LogWarning("[UI] song player: manifest unreadable in " + songDir + ": " + e.Message); return null; }
    }

    // anchor: the bar spans from left's left edge to right's right edge, 24 px above them
    public void Play(SongSelectUi.Song s, string wav, RectTransform left, RectTransform right)
    {
        Stop();
        Song = s;
        Build(left, right);
        if (onChanged != null) onChanged();
        loadCo = StartCoroutine(Load(wav));
    }

    // A-18: the load request is disposed once read and aborted when a Stop cancels the load; the song's clip (30-50 MB of
    // PCM) is destroyed when it is dropped
    AudioLoad loadReq;
    void DropReq() { if (loadReq == null) return; loadReq.Dispose(); loadReq = null; }
    public void Stop()
    {
        if (loadCo != null) { StopCoroutine(loadCo); loadCo = null; }
        DropReq();
        bool was = Song != null;
        paused = false; lastSamples = 0; AudioDeviceWatch.Hold(src, false);
        if (src != null) { if (src.isPlaying) Debug.Log("[UI] song player stopped at " + src.time.ToString("F1") + " s"); src.Stop(); var c = src.clip; src.clip = null; if (c != null) Destroy(c); }
        Song = null;
        if (bar != null) bar.gameObject.SetActive(false);
        if (was && onChanged != null) onChanged();
    }

    System.Collections.IEnumerator Load(string wav)
    {
        if (timeText != null) timeText.text = "Loading…";
        var req = loadReq = AudioLoad.Start(wav);
        while (!req.isDone) yield return null;
        // a failed load has no clip: null, so loadCo and the request are cleared below as for any failure
        var clip = req.Clip();   // registered with AudioDeviceWatch (reloaded after an audio reset)
        DropReq();
        loadCo = null;
        Debug.Log("[UI] song player " + Path.GetFileName(wav) + (clip != null ? " " + clip.length.ToString("F1") + " s" : " failed"));
        if (clip == null) { Stop(); yield break; }
        src.clip = clip; src.time = 0f; src.Play();
    }

    // fraction 0-1 of the song (UiTest songseek:<f>, and the bar)
    public void Seek(float f)
    {
        if (src == null || src.clip == null) return;
        f = Mathf.Clamp01(f);
        src.time = Mathf.Min(f * src.clip.length, src.clip.length - 0.05f);
        if (paused) { paused = false; src.UnPause(); AudioDeviceWatch.Hold(src, false); if (onChanged != null) onChanged(); }
        if (!src.isPlaying) src.Play();
        Debug.Log("[UI] song player seek to " + src.time.ToString("F1") + " s");
    }

    void Update()
    {
        if (src == null) return;
        src.volume = MvSettings.MusicVolume;
        if (Song == null || src.clip == null) return;
        // a clicked button stays selected and Space "submits" it: the Play Song button would stop the song on every Space. A
        // text field keeps its selection (deselecting it every frame ended every edit: the search box could not be typed in).
        var es = EventSystem.current; var sel = es != null ? es.currentSelectedGameObject : null;
        if (sel != null && sel.GetComponent<InputField>() == null) es.SetSelectedGameObject(null);
        // user 2026-11-21: Space pauses / continues, unless it is typed into the search box or belongs to a popup or a
        // loading screen over the song select
        if (Input.GetKeyDown(KeyCode.Space) && SpaceIsMine) TogglePause();
        // played to the end only when it stopped near the clip's end: an audio reset or a lost device stops it mid-song and
        // AudioDeviceWatch starts it again (A-17)
        if (src.isPlaying) lastSamples = src.timeSamples;
        if (!paused && !src.isPlaying && loadCo == null && src.time <= 0f && AudioDeviceWatch.PlayedToEnd(src, lastSamples)) { Debug.Log("[UI] song player finished"); Stop(); if (onFinished != null) onFinished(); return; }   // played to the end
        float len = src.clip.length, t = src.time;
        if (fill != null) fill.fillAmount = len > 0 ? t / len : 0f;
        if (timeText != null) timeText.text = Clock(t) + " / " + Clock(len) + (paused ? "   Paused (Space)" : "");
    }

    public static bool SpaceIsMine { get { return !UiSongSearch.Focused && !UiPopup.AnyOpen && !UiLoading.Busy; } }

    bool paused;
    public bool Paused { get { return paused; } }
    int lastSamples;   // the song's timeSamples at the last frame it played (AudioDeviceWatch.PlayedToEnd)
    public void TogglePause()
    {
        if (src == null || src.clip == null) return;
        paused = !paused;
        if (paused) src.Pause(); else { src.UnPause(); if (!src.isPlaying) src.Play(); }   // a reset while paused leaves it stopped
        AudioDeviceWatch.Hold(src, paused);   // a reset in this frame, or while the clip reloads, restores it as it is now
        Debug.Log("[UI] song player " + (paused ? "paused" : "resumed") + " at " + src.time.ToString("F1") + " s");
        if (onChanged != null) onChanged();   // the Pause button reads Resume / Pause
    }

    void OnDisable() { Stop(); }

    static string Clock(float s) { int x = Mathf.Max(0, Mathf.FloorToInt(s)); return (x / 60) + ":" + (x % 60).ToString("00"); }

    void Build(RectTransform left, RectTransform right)
    {
        var parent = (RectTransform)left.parent;
        if (bar == null)
        {
            var go = new GameObject("CustomSongPlayer", typeof(RectTransform));
            bar = (RectTransform)go.transform; bar.SetParent(parent, false);
            // track: a click or drag anywhere on it seeks
            var track = new GameObject("Track", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            track.transform.SetParent(bar, false); track.color = new Color(0.82f, 0.83f, 0.88f);
            var trt = (RectTransform)track.transform; trt.anchorMin = new Vector2(0f, 0f); trt.anchorMax = new Vector2(1f, 0f); trt.pivot = new Vector2(0.5f, 0f);
            trt.sizeDelta = new Vector2(0f, 14f); trt.anchoredPosition = Vector2.zero;
            fill = new GameObject("Fill", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            fill.transform.SetParent(trt, false); fill.color = new Color(0.98f, 0.45f, 0.62f); fill.raycastTarget = false;
            var tex = Texture2D.whiteTexture;
            fill.sprite = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f));
            fill.type = Image.Type.Filled; fill.fillMethod = Image.FillMethod.Horizontal; fill.fillOrigin = 0; fill.fillAmount = 0f;
            var frt = (RectTransform)fill.transform; frt.anchorMin = Vector2.zero; frt.anchorMax = Vector2.one; frt.sizeDelta = Vector2.zero;
            track.raycastPadding = new Vector4(0f, -14f, 0f, -14f);   // a thin bar, an easier target: clicks 14 px above and below count
            var drag = track.gameObject.AddComponent<UiSeekDrag>(); drag.track = trt; drag.onSeek = Seek;
            // time, above the track on the left
            timeText = new GameObject("Time", typeof(RectTransform)).AddComponent<Text>();
            timeText.transform.SetParent(bar, false);
            var xrt = (RectTransform)timeText.transform; xrt.anchorMin = new Vector2(0f, 0f); xrt.anchorMax = new Vector2(1f, 0f); xrt.pivot = new Vector2(0.5f, 0f);
            xrt.sizeDelta = new Vector2(0f, 30f); xrt.anchoredPosition = new Vector2(0f, 20f);
            timeText.font = UiBuilder.GetFont("FOT-SkipStd-B"); timeText.fontSize = 22; timeText.alignment = TextAnchor.LowerLeft;
            timeText.color = new Color(0.235f, 0.235f, 0.302f); timeText.raycastTarget = false;
        }
        bar.gameObject.SetActive(true);
        // span: left button's left edge to right button's right edge, in the parent's space
        var a = new Vector3[4]; left.GetWorldCorners(a); var b = new Vector3[4]; right.GetWorldCorners(b);
        Vector2 l = parent.InverseTransformPoint(a[0]), r = parent.InverseTransformPoint(b[3]), top = parent.InverseTransformPoint(a[1]);
        bar.anchorMin = bar.anchorMax = new Vector2(0.5f, 0.5f); bar.pivot = new Vector2(0f, 0f);
        bar.sizeDelta = new Vector2(r.x - l.x, 50f);
        bar.anchoredPosition = new Vector2(l.x - parent.rect.center.x, top.y - parent.rect.center.y + 24f);
        if (fill != null) fill.fillAmount = 0f;
    }
}

// the song player's track: pointer down or drag seeks to the pointer's fraction of the track
public class UiSeekDrag : MonoBehaviour, IPointerDownHandler, IDragHandler
{
    public RectTransform track; public System.Action<float> onSeek;
    public void OnPointerDown(PointerEventData e) { At(e); }
    public void OnDrag(PointerEventData e) { At(e); }
    void At(PointerEventData e)
    {
        Vector2 p;
        if (track == null || !RectTransformUtility.ScreenPointToLocalPointInRectangle(track, e.position, e.pressEventCamera, out p)) return;
        var r = track.rect; if (onSeek != null) onSeek((p.x - r.xMin) / r.width);
    }
}
