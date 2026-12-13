using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;

// Port of LLAS.Scene.Live.LiveMixerBase<TBehaviour, TComponent>.ProcessWithoutSeekV2 0x2B3A224, the clip loop
// every live MV mixer runs: LiveMixerBase.OnPlayableCreate 0x20EC360 sets ProcessingMode = Live3DDM.GetLiveMixerBaseProcessingMode
// 0x210ED94 for live tracks (server LiveAssetDefinition value, unset = 2 = V2), and ProcessFrame 0x2B3996C dispatches 2 -> V2.
// A timeline is a live track when IsLiveTrack 0x20EC458 finds a root track named "StageEffect" in director.playableAsset;
// otherwise OnPlayableCreate sets EnableSeek = true (and ProcessingMode 1) and ProcessFrame runs ProcessWithSeek 0x2B39BE0:
// every input whose weight is not Mathf.Approximately 0, in input order.
// ProcessFrame 0x2B3996C returns at once while Paused (LiveMixerBase+0x20: set by OnBehaviourPause 0x20EC2C0, cleared by
// OnBehaviourPlay 0x20EC318), i.e. after director.Pause() until Resume/Play.
//
// It runs on the real Timeline graph: the track's mixer playable (inputs = clips in m_Clips order, which
// TimelinePlayable.CompileTrackList sorts with TrackAsset.SortClips by start time), its input weights, and the clip
// playables' local times, exactly what the game's mixer reads.
public class LiveMixerV2
{
    const int MaxClipBlend = 3;
    readonly Playable mixer;
    readonly TimelineClip[] clips;      // index = mixer input port
    int startedIndex = -1, completedIndex = -1;                 // .ctor 0x2B3A790
    bool maybeSkipped;
    int playingIndexInMaybeSkipped = -1, nextPlayingIndexInMaybeSkipped = int.MaxValue;
    double minDuration = -1.0, previousTime;
    readonly List<KeyValuePair<TimelineClip, float>> processed = new List<KeyValuePair<TimelineClip, float>>();

    readonly bool enableSeek;           // !IsLiveTrack 0x20EC458 (OnPlayableCreate 0x20EC360)
    readonly List<KeyValuePair<TimelineClip, float>> result = new List<KeyValuePair<TimelineClip, float>>();   // Active's copy of processed
    List<KeyValuePair<TimelineClip, float>> lastResult;   // what the mixer last processed (returned unchanged while Paused)
    double lastResultTime = double.NaN;                   // director time lastResult was processed at

    LiveMixerV2(Playable mixer, TimelineClip[] clips, bool enableSeek) { this.mixer = mixer; this.clips = clips; this.enableSeek = enableSeek; }

    // The inputs Process() would be called with this frame, in call order, with their input weights.
    public List<KeyValuePair<TimelineClip, float>> Process(double time)
    {
        processed.Clear();
        int count = mixer.GetInputCount();
        if (enableSeek)   // ProcessWithSeek 0x2B39BE0: for i in 0..count-1, skip Mathf.Approximately(weight, 0)
        {
            for (int i = 0; i < count; i++) { float w = mixer.GetInputWeight(i); if (!Mathf.Approximately(w, 0f)) processed.Add(new KeyValuePair<TimelineClip, float>(clips[i], w)); }
            return processed;
        }
        if (minDuration < 0.0)
        {
            minDuration = double.MaxValue;
            for (int i = 0; i < count; i++) minDuration = System.Math.Min(minDuration, mixer.GetInput(i).GetDuration());
        }
        int i0, last;
        if (time - previousTime <= minDuration)
        {
            i0 = completedIndex + 1;
            last = !maybeSkipped && playingIndexInMaybeSkipped == -1 ? Mathf.Min(completedIndex + MaxClipBlend, count - 1) : count - 1;
        }
        else
        {
            maybeSkipped = true; playingIndexInMaybeSkipped = -1; nextPlayingIndexInMaybeSkipped = int.MaxValue;
            i0 = completedIndex + 1; last = count - 1;
        }
        for (int i = i0; i <= last; i++)
        {
            float w = mixer.GetInputWeight(i);
            if (Mathf.Approximately(w, 0f))
            {
                if (i == completedIndex + 1)
                {
                    if (i <= startedIndex && (maybeSkipped || mixer.GetInput(i).GetTime() > 0.0))
                    {
                        completedIndex = i;
                        if (nextPlayingIndexInMaybeSkipped != int.MaxValue)
                        {
                            completedIndex = nextPlayingIndexInMaybeSkipped - 1;
                            playingIndexInMaybeSkipped = -1; nextPlayingIndexInMaybeSkipped = int.MaxValue;
                        }
                    }
                }
                else if (i <= startedIndex && !maybeSkipped && playingIndexInMaybeSkipped == -1 && mixer.GetInput(i).GetTime() > 0.0)
                    last = Mathf.Min(i + 2, count - 1);
            }
            else
            {
                startedIndex = Mathf.Max(startedIndex, i);
                if (playingIndexInMaybeSkipped != -1 && playingIndexInMaybeSkipped < i)
                    nextPlayingIndexInMaybeSkipped = Mathf.Min(nextPlayingIndexInMaybeSkipped, i);
                if (maybeSkipped)
                {
                    completedIndex = Mathf.Max(-1, Mathf.Max(completedIndex, startedIndex - 2));
                    maybeSkipped = false; playingIndexInMaybeSkipped = i; nextPlayingIndexInMaybeSkipped = int.MaxValue;
                }
                processed.Add(new KeyValuePair<TimelineClip, float>(clips[i], w));
            }
        }
        previousTime = time;
        return processed;
    }

    // Player-only: the game never seeks backwards; after the player's backward seek (MvPlayer Left arrow) start the window
    // over. The music clock itself never steps backward (SyncedWithAudio follows CRI's clamped band, MvPlayer), so only
    // the player's seek resets the window; the game has no reset.
    void Reset()
    {
        startedIndex = completedIndex = playingIndexInMaybeSkipped = -1; nextPlayingIndexInMaybeSkipped = int.MaxValue;
        maybeSkipped = false; previousTime = 0.0;
    }
    public static void ResetAll() { foreach (var v in byTrack.Values) v.Reset(); frameResult.Clear(); lastFrame = -1; }

    // ---- registry: one mixer state per track, looked up by any clip array taken from that track ----
    static readonly Dictionary<TrackAsset, LiveMixerV2> byTrack = new Dictionary<TrackAsset, LiveMixerV2>();
    static readonly Dictionary<TimelineClip, TrackAsset> clipTrack = new Dictionary<TimelineClip, TrackAsset>();
    static PlayableDirector director;
    static double lastTime;
    static int lastFrame = -1;
    static bool everPlayed;
    static readonly bool V2Check = System.Array.IndexOf(CmdArgs.All, "-v2check") >= 0;
    static int v2Checked, v2Mismatch;
    static readonly List<KeyValuePair<TimelineClip, float>> none = new List<KeyValuePair<TimelineClip, float>>();
    static readonly Dictionary<TrackAsset, List<KeyValuePair<TimelineClip, float>>> frameResult = new Dictionary<TrackAsset, List<KeyValuePair<TimelineClip, float>>>();

    // Call once after the graph exists (director.RebuildGraph / Play / Evaluate).
    public static void Bind(PlayableDirector d, TimelineAsset timeline)
    {
        director = d; byTrack.Clear(); clipTrack.Clear(); frameResult.Clear(); lastFrame = -1; everPlayed = false;
        // IsLiveTrack 0x20EC458: any root track of director.playableAsset named "StageEffect" (String.op_Equality)
        bool live = false;
        foreach (var rt in timeline.GetRootTracks()) if (rt != null && rt.name == "StageEffect") { live = true; break; }
        var g = d.playableGraph;
        int unsorted = 0, tracks = 0;
        for (int o = 0; o < g.GetOutputCount(); o++)
        {
            var output = g.GetOutput(o);
            var track = output.GetReferenceObject() as TrackAsset;
            if (track == null || track is AnimationTrack || byTrack.ContainsKey(track)) continue;
            var root = output.GetSourcePlayable();
            int port = output.GetSourceOutputPort();
            if (!root.IsValid() || port < 0 || port >= root.GetInputCount()) continue;
            var mix = root.GetInput(port);
            var cl = new List<TimelineClip>(track.GetClips()).ToArray();
            if (!mix.IsValid() || mix.GetInputCount() != cl.Length) { Debug.LogWarning("[V2] " + track.name + " mixer inputs " + (mix.IsValid() ? mix.GetInputCount() : -1) + " != clips " + cl.Length); continue; }
            for (int i = 1; i < cl.Length; i++) if (cl[i].start < cl[i - 1].start) { unsorted++; break; }
            byTrack[track] = new LiveMixerV2(mix, cl, !live);
            foreach (var c in cl) clipTrack[c] = track;
            tracks++;
        }
        Debug.Log("[V2] bound " + tracks + " track mixers, unsorted after compile: " + unsorted + ", live track (root StageEffect): " + live + " -> " + (live ? "ProcessWithoutSeekV2" : "ProcessWithSeek"));
        foreach (var t in timeline.GetOutputTracks())
            if (!(t is AnimationTrack) && !byTrack.ContainsKey(t) && t.hasClips)
                Debug.Log("[V2] no mixer: " + (t.parent is TrackAsset ? ((TrackAsset)t.parent).name + "/" : "") + t.name + " " + t.GetType().Name
                    + " clips=" + System.Linq.Enumerable.Count(t.GetClips()) + " muted=" + t.muted + " mutedInHierarchy=" + t.mutedInHierarchy);
    }

    // The clips this track's mixer processes this frame (cached per frame, so several readers of one track agree).
    public static List<KeyValuePair<TimelineClip, float>> Active(TimelineClip[] anyClipsOfTrack)
    {
        if (director == null || anyClipsOfTrack == null || anyClipsOfTrack.Length == 0) return none;
        TrackAsset track; LiveMixerV2 m;
        if (!clipTrack.TryGetValue(anyClipsOfTrack[0], out track) || !byTrack.TryGetValue(track, out m)) return none;
        // Paused gate (ProcessFrame 0x2B3996C, get_Paused 0x20EC288): after director.Pause() the game's mixers neither process
        // nor write, so their components keep the last values. The port's readers (LiveEffects, LivePorts, FaceRig) write every
        // LateUpdate, so the paused mixer hands back its last processed list unchanged (same values, window not advanced)
        // instead of an empty one, which would make them write the no-clip defaults. Before the first Play (the player's
        // start pose while the song loads) the director was never paused, so the mixers process normally.
        bool playing = director.state == PlayState.Playing;
        if (playing) everPlayed = true;
        // Player-only: an arrow-key seek while paused moves director.time; the game cannot seek while paused, so process
        // once at the new time rather than hand back clips from before the seek.
        else if (everPlayed && m.lastResult != null && director.time == m.lastResultTime) return m.lastResult;
        double t = director.time;
        if (Time.frameCount != lastFrame || t != lastTime)
        {
            frameResult.Clear(); lastFrame = Time.frameCount; lastTime = t;
        }
        List<KeyValuePair<TimelineClip, float>> r;
        if (!frameResult.TryGetValue(track, out r))
        {
            // the mixer's own result list, refilled (a new list per track and frame was ~90 allocations per frame, A-20): every
            // reader iterates it at once, and it only changes when this track is processed again (next frame or time)
            r = m.result; r.Clear(); r.AddRange(m.Process(t)); frameResult[track] = r; m.lastResult = r; m.lastResultTime = t;
            if (V2Check)   // TEST: compare with every input whose weight is not ~0 (ProcessWithSeek 0x2B39BE0)
            {
                int all = 0; for (int i = 0; i < m.mixer.GetInputCount(); i++) if (!Mathf.Approximately(m.mixer.GetInputWeight(i), 0f)) all++;
                if (all != r.Count) { v2Mismatch++; if (v2Mismatch <= 20) Debug.Log("[V2CHECK] t=" + t.ToString("F3") + " " + track.name + " v2=" + r.Count + " all=" + all); }
                v2Checked++;
                if (v2Checked % 20000 == 0) Debug.Log("[V2CHECK] checked " + v2Checked + " mismatches " + v2Mismatch);
            }
        }
        return r;
    }
}
