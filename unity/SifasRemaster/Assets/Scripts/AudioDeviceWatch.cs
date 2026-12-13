// Player-only (not game logic): a change of the Windows output device. Unity raises AudioSettings.OnAudioConfigurationChanged
// (deviceWasChanged = true) but stays on the old device until AudioSettings.Reset is called, and any reset stops every
// AudioSource, so the menu preview and the MV music went silent until a restart (reported 2026-11-20). Here the audio is
// reset onto the new default device and every source that was playing (or paused) when the change came is started again
// at the sample it had reached. -testaudioreset <s> forces the same reset once, <s> seconds after start (test only).
// A reset also unloads every clip loaded at run time (DownloadHandlerAudioClip: loadState Unloaded, frequency 0, and
// LoadAudioData does not bring it back; measured 2026-11-21), which is every clip here: the music, previews and songs went
// on silent (and MvPlayer's clock threw on frequency 0 every frame). The loaders register each clip's file (Origin); after
// a reset those clips are loaded again, put back on their sources and started at the saved sample (old clip destroyed,
// ClipReplaced tells the owner).
// A reset that fails (no output device left: AudioSettings.Reset returns false) leaves every source stopped: Lost is then
// true, the last state is kept and the reset is retried every 3 s and at the next device change. While the audio is lost
// or clips reload (Interrupted), players must not take their stopped song for a finished one (PlayedToEnd; audit A-17).
// -testaudiofail <s> <len> makes the reset at <s> seconds count as failed for <len> seconds (test only).
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

public class AudioDeviceWatch : MonoBehaviour
{
    struct Snap { public AudioSource a; public AudioClip clip; public int samples, freq; public bool paused; public float stoppedAt; }
    List<Snap> snaps = new List<Snap>(), prevSnaps = new List<Snap>();
    float testAt = -1f, failAt = -1f, failLen;

    // true while the audio has no output (the last reset failed); sources stay stopped until a reset works
    public static bool Lost { get; private set; }
    static int reloads;   // clips being loaded again after a reset
    // no output, or clips still reloading after a reset: a stopped song is not finished
    public static bool Interrupted { get { return Lost || reloads > 0; } }
    // raised once a reset restored the sources (all reloads done; the positions jump back by the reset's latency: a video
    // following the music re-seeks here)
    public static event Action Restarted;
    // (old clip, new clip): a clip unloaded by a reset was loaded again and put on its source; the old one is destroyed
    public static event Action<AudioClip, AudioClip> ClipReplaced;

    // A non-looping source that is not playing: did it play to its end (true), or was it stopped mid-song by an audio
    // reset or a lost device (false)? lastSamples = its timeSamples at the last frame it was playing.
    public static bool PlayedToEnd(AudioSource a, int lastSamples)
    {
        if (a == null || a.clip == null) return true;
        if (Interrupted || a.clip.loadState != AudioDataLoadState.Loaded) return false;
        return lastSamples >= a.clip.samples - a.clip.frequency;   // within 1 s of the end (frames and the DSP block move in steps)
    }

    // the file a run-time clip was loaded from (AudioLoad: a WAV / OGG, or a kept game file decoded at load), to load it again
    struct Src { public string path; }
    static readonly Dictionary<AudioClip, Src> origins = new Dictionary<AudioClip, Src>();
    public static void Origin(AudioClip clip, string path)
    {
        if (clip == null) return;
        if (origins.Count > 32) PruneOrigins();
        origins[clip] = new Src { path = path };
    }
    static readonly List<AudioClip> pruneScratch = new List<AudioClip>();
    static void PruneOrigins()
    {
        held.RemoveWhere(x => x == null);
        pruneScratch.Clear();
        foreach (var c in origins.Keys) if (c == null) pruneScratch.Add(c);   // destroyed
        foreach (var c in pruneScratch) origins.Remove(c);
    }

    // A player that paused its source says so (Hold true; false when it plays again): a reset then restores it paused even
    // when the pause came after the last snapshot: in the same frame as the reset, during an MV's 100 ms fade-out, or while
    // its clip was being loaded again (the snapshot said playing, and the song played on under a paused screen).
    static readonly HashSet<AudioSource> held = new HashSet<AudioSource>();
    public static void Hold(AudioSource a, bool paused) { if (a == null) return; if (paused) held.Add(a); else held.Remove(a); }
    static bool Paused(Snap s) { return s.paused || held.Contains(s.a); }

    static AudioDeviceWatch inst;
    // sources and listeners are found by a scan every 0.5 s, at a scene load and when a player says it added one: the per
    // frame FindObjectsByType of both (audit A-20) allocated and searched the whole scene every frame
    public static void Watch(AudioSource a) { if (inst != null && a != null && !inst.sources.Contains(a)) inst.sources.Add(a); }
    public static void ListenersChanged() { if (inst != null) inst.listenerScanAt = 0f; }
    public static void TestReset(string why) { if (inst != null) { Debug.Log("[AUDIO] test reset (" + why + "), " + inst.Describe()); inst.TryReset("test"); } }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Boot()
    {
        var g = new GameObject("AudioDeviceWatch"); DontDestroyOnLoad(g);
        var w = inst = g.AddComponent<AudioDeviceWatch>();
        float s; if (float.TryParse(CmdArgs.Value("-testaudioreset") ?? "", System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out s)) w.testAt = s;
        int i = Array.IndexOf(CmdArgs.All, "-testaudiofail");
        if (i >= 0 && i + 2 < CmdArgs.All.Length && float.TryParse(CmdArgs.All[i + 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out s)
            && float.TryParse(CmdArgs.All[i + 2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out w.failLen)) w.failAt = s;
    }

    void OnEnable() { AudioSettings.OnAudioConfigurationChanged += Changed; SceneManager.sceneLoaded += SceneLoaded; }
    void OnDisable() { AudioSettings.OnAudioConfigurationChanged -= Changed; SceneManager.sceneLoaded -= SceneLoaded; }
    void SceneLoaded(Scene s, LoadSceneMode m) { sourceScanAt = 0f; listenerScanAt = 0f; }

    // CUSTOM (user 2026-11-21, "no audio despite music on"): Unity mixes nothing without an active AudioListener, and only
    // the MV camera (MvPlayer Lens) carries one. Song select, the deck screen and audio-only songs had none: the previews
    // and songs played (time advancing, volume 1) but the output was silence (-testaudio: listeners=0, out peak 0).
    // This object's own listener is on whenever no other listener is active, and off while the MV camera's is (two
    // active listeners make Unity warn and pick one). The sources are all 2D (spatialBlend 0), so its position does not matter.
    // The other listener is kept: while it stays active nothing is searched; once it is gone or off the fallback is on at once.
    AudioListener fallback, other;
    float listenerScanAt;
    void Start() { fallback = gameObject.AddComponent<AudioListener>(); }
    void EnsureListener()
    {
        if (fallback == null) return;
        if (other != null && !other.isActiveAndEnabled) other = null;
        if (other == null && Time.unscaledTime >= listenerScanAt)
        {
            listenerScanAt = Time.unscaledTime + 0.5f;
            foreach (var l in FindObjectsByType<AudioListener>(FindObjectsSortMode.None))
                if (l != fallback && l.isActiveAndEnabled) { other = l; break; }
        }
        bool has = other != null;
        if (fallback.enabled == has) { fallback.enabled = !has; Debug.Log("[AUDIO] fallback listener " + (has ? "off (MV camera has one)" : "on")); }
    }

    readonly List<AudioSource> sources = new List<AudioSource>();
    float sourceScanAt, retryAt;
    // the state to restore is taken every frame: by the time the event comes the sources are already stopped. While the
    // audio is lost the last state is kept (the stopped sources would otherwise drop out of it).
    void LateUpdate()
    {
        EnsureListener();
        if (Time.unscaledTime >= sourceScanAt)
        {
            sourceScanAt = Time.unscaledTime + 0.5f;
            sources.Clear(); sources.AddRange(FindObjectsByType<AudioSource>(FindObjectsSortMode.None));
        }
        if (Lost) { if (Time.unscaledTime >= retryAt) TryReset("retry"); }
        else if (reloads > 0) { }   // keep the state taken before the reset until the clips are back
        else Snapshot();
        if (testAt >= 0f && Time.realtimeSinceStartup >= testAt)
        {
            testAt = -1f;
            Debug.Log("[AUDIO] test reset (-testaudioreset), " + Describe());
            TryReset("test");
        }
        if (failAt >= 0f && Time.realtimeSinceStartup >= failAt)
        {
            failAt = -1f; failUntil = Time.realtimeSinceStartup + failLen;
            Debug.Log("[AUDIO] test reset that fails for " + failLen + " s (-testaudiofail), " + Describe());
            TryReset("test, failing");
        }
    }

    void Snapshot()
    {
        var t = prevSnaps; prevSnaps = snaps; snaps = t; snaps.Clear();
        float now = Time.unscaledTime;
        for (int k = sources.Count - 1; k >= 0; k--)
        {
            var a = sources[k];
            if (a == null) { sources.RemoveAt(k); continue; }
            if (a.clip == null) continue;
            if (a.isPlaying) { snaps.Add(new Snap { a = a, clip = a.clip, samples = a.timeSamples, freq = a.clip.frequency, stoppedAt = -1f }); continue; }
            int ts = a.timeSamples;
            if (ts > 0) { snaps.Add(new Snap { a = a, clip = a.clip, samples = ts, freq = a.clip.frequency, paused = true, stoppedAt = -1f }); continue; }
            // timeSamples 0 and not playing: stopped, finished, or paused at 0 (Pause, then a seek to 0). One that was paused
            // stays paused, at 0 (the old test, timeSamples > 0, dropped it, and UnPause after the reset did nothing: audit
            // A-17). One that was playing is kept as it was for 1 s (a device can drop before its change event comes), unless
            // it played to its end.
            int p = -1;
            for (int j = 0; j < prevSnaps.Count; j++) if (prevSnaps[j].a == a && prevSnaps[j].clip == a.clip) { p = j; break; }
            if (p < 0) continue;
            var s = prevSnaps[p];
            if (s.paused) { s.samples = 0; snaps.Add(s); continue; }
            if (!a.loop && s.samples >= a.clip.samples - a.clip.frequency / 4) continue;   // finished
            if (s.stoppedAt < 0f) s.stoppedAt = now;
            if (now - s.stoppedAt <= 1f) snaps.Add(s);
        }
    }

    string Describe()
    {
        var parts = new List<string>();
        foreach (var s in snaps) if (s.a != null) parts.Add(s.a.gameObject.name + (s.paused ? " paused" : " playing") + " at " + (s.samples / (float)Mathf.Max(1, s.freq)).ToString("F3") + " s");
        return snaps.Count + " source(s)" + (parts.Count > 0 ? ": " + string.Join(", ", parts) : "");
    }

    float failUntil = -1f;
    bool Failing { get { return Time.realtimeSinceStartup < failUntil; } }
    void TryReset(string why)
    {
        bool ok = AudioSettings.Reset(AudioSettings.GetConfiguration()) && !Failing;
        if (ok) return;   // Changed(false) restores
        retryAt = Time.unscaledTime + 3f;
        if (!Lost) Debug.LogWarning("[AUDIO] audio reset failed (" + why + "): no output device? Sources stay stopped; retried every 3 s and at the next device change. " + Describe());
        Lost = true;
        if (Failing) foreach (var s in snaps) if (s.a != null) s.a.Stop();   // TEST: what a failed reset leaves
    }

    void Changed(bool deviceWasChanged)
    {
        if (deviceWasChanged)
        {
            // follow the new default device; this raises the event again with deviceWasChanged = false, which restores
            Debug.Log("[AUDIO] output device changed, resetting audio; " + Describe());
            TryReset("device change");
            return;
        }
        if (Failing) return;   // TEST: the failed reset restores nothing
        bool wasLost = Lost; Lost = false;
        int n = 0, r = 0;
        PruneOrigins();
        sources.Clear(); sources.AddRange(FindObjectsByType<AudioSource>(FindObjectsSortMode.None));
        // every source holding a run-time clip the reset unloaded, also an idle one (the UI tap sound): load it again
        var reloading = new HashSet<AudioClip>();
        foreach (var a in sources)
        {
            Src o;
            if (a == null || a.clip == null || !origins.TryGetValue(a.clip, out o)) continue;
            // a clip made from decoded samples (AudioLoad: AudioClip.Create, a kept .awb / .hca) still reports Loaded after a
            // reset, but its samples are gone (12-03: the song player took its song for finished, an MV stopped on its clock):
            // it is always decoded again
            bool made = SifasDownload.AudioPaths.Compressed(o.path);
            if (a.clip.loadState == AudioDataLoadState.Loaded && !made) continue;
            if (made) Debug.Log("[AUDIO] reset: decoded clip " + a.clip.name + " (" + a.clip.loadState + ", " + a.clip.samples + " samples, " + a.clip.frequency + " Hz): decoding it again");
            int si = -1; for (int j = 0; j < snaps.Count; j++) if (snaps[j].a == a && snaps[j].clip == a.clip) { si = j; break; }
            reloading.Add(a.clip);
            StartCoroutine(Reload(a, a.clip, o, si >= 0, si >= 0 ? snaps[si] : default(Snap))); r++;
        }
        foreach (var s in snaps)
        {
            if (s.a == null || s.a.clip != s.clip || s.a.isPlaying || s.clip.loadState != AudioDataLoadState.Loaded || reloading.Contains(s.clip)) continue;   // reloading
            s.a.timeSamples = Mathf.Min(s.samples, Mathf.Max(0, s.clip.samples - 1));
            s.a.Play();
            if (Paused(s)) s.a.Pause();
            n++;
        }
        Debug.Log("[AUDIO] audio reset" + (wasLost ? " (output back)" : "") + ", restarted " + n + " of " + snaps.Count + " source(s), reloading " + r + " clip(s) it unloaded");
        if (reloads == 0 && Restarted != null) Restarted();
    }

    System.Collections.IEnumerator Reload(AudioSource a, AudioClip old, Src o, bool restore, Snap s)
    {
        reloads++;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        AudioClip clip = null; string err = null;
        using (var ld = AudioLoad.Start(o.path))
        {
            while (!ld.isDone) yield return null;
            clip = ld.Clip(); err = ld.error;
        }
        reloads--;
        if (clip == null) Debug.LogWarning("[AUDIO] could not reload " + o.path + ": " + err);
        else if (a == null || a.clip != old) Destroy(clip);   // the source has moved on meanwhile
        else
        {
            clip.name = old.name; origins[clip] = o; a.clip = clip;
            if (restore)
            {
                a.timeSamples = Mathf.Min(s.samples, Mathf.Max(0, clip.samples - 1));
                a.Play();
                if (Paused(s)) a.Pause();
            }
            Debug.Log("[AUDIO] reloaded " + System.IO.Path.GetFileName(o.path) + " in " + sw.ElapsedMilliseconds + " ms" + (restore ? (Paused(s) ? ", paused" : ", playing") + " at " + (s.samples / (float)Mathf.Max(1, s.freq)).ToString("F3") + " s" : ""));
            if (ClipReplaced != null) ClipReplaced(old, clip);
            origins.Remove(old); Destroy(old);
        }
        if (reloads == 0 && !Lost && Restarted != null) Restarted();
    }

    // TEST (-testaudio): once a second, what reaches the output: listeners, AudioListener volume/pause, the mixed output's
    // peak (AudioListener.GetOutputData) and every playing source's clip, time, volume, mute and load state.
    static readonly bool TestAudio = CmdArgs.Has("-testaudio");
    float nextProbe;
    readonly float[] probe = new float[1024];
    void Update()
    {
        if (!TestAudio || Time.realtimeSinceStartup < nextProbe) return;
        nextProbe = Time.realtimeSinceStartup + 1f;
        var ls = FindObjectsByType<AudioListener>(FindObjectsSortMode.None);
        AudioListener.GetOutputData(probe, 0); float pk = 0f; foreach (var v in probe) pk = Mathf.Max(pk, Mathf.Abs(v));
        var cfg = AudioSettings.GetConfiguration();
        var parts = new List<string>();
        foreach (var a in FindObjectsByType<AudioSource>(FindObjectsSortMode.None))
            if (a.isPlaying) parts.Add(a.gameObject.name + " clip=" + (a.clip != null ? a.clip.name + "/" + a.clip.loadState + "/" + a.clip.channels + "ch/" + a.clip.frequency : "null")
                + " t=" + a.time.ToString("F2") + " vol=" + a.volume.ToString("F2") + " mute=" + a.mute + " spatial=" + a.spatialBlend + " en=" + a.enabled);
        Debug.Log("[AUDIO] listeners=" + ls.Length + (ls.Length > 0 ? "(" + string.Join(",", Array.ConvertAll(ls, l => l.gameObject.name + (l.isActiveAndEnabled ? "" : " off"))) + ")" : "")
            + " lvol=" + AudioListener.volume + " lpause=" + AudioListener.pause + " out peak=" + pk.ToString("F4")
            + " rate=" + cfg.sampleRate + " spk=" + cfg.speakerMode + " dsp=" + cfg.dspBufferSize + " | " + string.Join(" ; ", parts.ToArray()) + (Lost ? " | LOST" : ""));
    }
}
