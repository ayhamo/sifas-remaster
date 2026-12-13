using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Playables;

// Arcade dress event 16.1.70: the outfit illumination fade (the d106 HAPPY PARTY TRAIN trims light up for the song's dress events,
// on Aqours songs the last one runs to the song's end). Attached by ArcStageShow with the cues on an arcade stage, else by
// MvPlayer through AttachSong on any stage (notes/arcade_coverage/outfit_glow/DESIGN.md): the records are the song's, not the
// stage's (arc_stage_show.py song_cues reads them from the live pac's scene_stage BTL, track kind 16).
// ll3.exe (notes/arcade_stage/README.md "8. Dress event"): at costume load cbca0 reads dress_data s_illumination_data (8 material
// names; only the d106 outfits have it) and cc150 adds one fade entry per material, writing the material's gEmissionColor with
// alpha 0. Every frame cc410 (from bbbc0, the character's frame step) advances the fade (c98c0: linear, ease 0 of c81f0) and
// writes gEmissionColor = (r, g, b, a x value). StageCharacterController receive_dressEvent (13edd0 -> 13e1f0) sets every girl's
// entries that are not on to fade to 1 over payload s8 +0 frames, receive_dressEventFinished at the record's end (13ee10 ->
// 13e280) those that are on to 0 over s8 +1 frames; < 0 = 10 frames, 0 = at once. Data: cues_<live>.json "dress"
// (arc_stage_show.py), <arcstagedir>/dress_illum.json (gen/dress_illum.py).
// A cues file with an empty dress list (every mu's song): the entries stay at 0, the trims never light (as the arcade).
// No cues file (a SIFAS song without arcade data): AttachSong's OUR DESIGN rule. A cues file without a dress list (an old export):
// the materials keep their full gEmissionColor.
// The fade is one value for every girl: all entries start at 0 and every event addresses all of them (13e010, mask -1).
public class ArcStageDress : MonoBehaviour
{
    [System.Serializable] class DressRec { public double t, end; public int frame, len, fin, fout; }
    [System.Serializable] class SongDress { public DressRec[] dress; }
    [System.Serializable] class Outfit { public string key; public string[] mats; }
    [System.Serializable] class IllumFile { public int v; public Outfit[] outfits; }

    static readonly Dictionary<string, HashSet<string>> illum = new Dictionary<string, HashSet<string>>();
    static readonly List<KeyValuePair<Material, Vector4>> mats = new List<KeyValuePair<Material, Vector4>>();
    static readonly int EmisId = Shader.PropertyToID("_Emis");
    static ArcStageDress cur;
    static bool illumRead;

    struct Ev { public double t; public int target, frames; }
    readonly List<Ev> evs = new List<Ev>();
    PlayableDirector director;
    float applied = -1f;

    const double Tick = 1.0 / 60.0;

    static void ReadIllum()
    {
        if (illumRead) return;
        illumRead = true;
        var dir = ArcDance.Arg("-arcstagedir");
        if (string.IsNullOrEmpty(dir)) dir = Path.Combine(Path.GetDirectoryName(Application.dataPath), "ArcadeStages");
        var f = Path.Combine(dir, "dress_illum.json");
        if (!File.Exists(f)) { Debug.Log("[ARCSTAGE] no " + f + ": no outfit illumination (gen/dress_illum.py)"); return; }
        var j = JsonUtility.FromJson<IllumFile>(File.ReadAllText(f));
        if (j == null || j.outfits == null) return;
        foreach (var o in j.outfits) illum[o.key] = new HashSet<string>(o.mats ?? new string[0]);
    }

    // ArcShade.Apply, one made ArcMember material (outfit folder name, arcade material name); kept when the material is in the
    // outfit's s_illumination_data (any stage)
    public static void Register(string outfit, string mat, Material m)
    {
        if (m == null) return;
        ReadIllum();
        HashSet<string> s;
        if (!illum.TryGetValue(outfit, out s) || !s.Contains(mat)) return;
        mats.Add(new KeyValuePair<Material, Vector4>(m, m.GetVector(EmisId)));
        if (cur != null) cur.applied = -1f;   // written in the next LateUpdate (cc150: alpha 0 at load, the fade's value from then)
    }

    public static void Attach(GameObject host, string cuePath, PlayableDirector d)
    {
        var j = JsonUtility.FromJson<SongDress>(File.ReadAllText(cuePath));
        if (j == null || j.dress == null) { Debug.Log("[ARCSTAGE] " + cuePath + " has no dress list (re-export with arc_stage_show.py): illumination as before"); return; }
        ReadIllum();
        var c = host.AddComponent<ArcStageDress>();
        c.director = d;
        foreach (var r in j.dress)
        {
            c.evs.Add(new Ev { t = r.t, target = 1, frames = r.fin });
            c.evs.Add(new Ev { t = r.end, target = 0, frames = r.fout });
        }
        c.evs.Sort((a, b) => a.t.CompareTo(b.t));
        cur = c;
        Debug.Log("[ARCSTAGE] dress events " + j.dress.Length + ", illumination materials so far " + mats.Count);   // no ": " (gate_check reads "[ARCSTAGE] ...: " as an error line)
    }

    // MvPlayer, after ArcStageModel.Attach: the song's dress events when no arcade stage show attached them (the song's own or a
    // borrowed SIFAS stage, a SIFAS MV of a song with arcade data, a SIFAS-only song on an arcade stage)
    public static void AttachSong(GameObject host, PlayableDirector d)
    {
        if (host == null || d == null || host.GetComponent<ArcStageDress>() != null) return;
        var cuePath = Path.Combine(ArcStageModel.SongsDir, "cues_" + ArcDance.LiveId + ".json");
        if (File.Exists(cuePath))
        {
            try { Attach(host, cuePath, d); }
            catch (System.Exception e) { Debug.LogError("[ARCSTAGE] dress " + cuePath + ": " + e); }
            return;
        }
        // OUR DESIGN (no arcade data, so no dress record): the arcade's cues give every Aqours song (52 of 53 cues files with group
        // type Aqours; 11057 none) dress events whose last one runs past the song's end, starting at 42-100 % of its stage show
        // (median 53 %), and no mu's song (71 of 71) any. So a mu's song (live id 10xxx / 90xxx) gets none; any other group one event
        // from half the timeline's length to past its end, fade in and out over 10 frames (payload -1, the arcade's default).
        ReadIllum();
        var c = host.AddComponent<ArcStageDress>();
        c.director = d;
        bool muse = ArcDance.LiveId / 1000 % 10 == 0;
        if (!muse)
        {
            double t = d.duration * 0.5;
            c.evs.Add(new Ev { t = t, target = 1, frames = -1 });
            c.evs.Add(new Ev { t = d.duration + 10.0, target = 0, frames = -1 });
        }
        cur = c;
        Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[ARCSTAGE] dress events of live {0} (no cues file, OUR DESIGN) {1}, illumination materials so far {2}",
            ArcDance.LiveId, muse ? "mu's song, no event" : "one event from " + (d.duration * 0.5).ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + " s to the end", mats.Count));
    }

    void OnDestroy() { if (cur == this) cur = null; }

    // the arcade's 60 fps steps: an event runs in the first step at or after its time (as ArcStageShow's cues); the fade advances
    // by one frame in every step from that one on, the event's own step included (hooked, stghook on 1110 with d106: value 0.1
    // about 2 ms after 13e1f0 returned, then +0.1 per frame; receive_dressEventFinished 2040 frames = 33.98 s after the start)
    static long StepOf(double t) { return (long)System.Math.Ceiling(t / Tick - 1e-6); }

    float Value(double now)
    {
        long n = (long)System.Math.Floor(now / Tick + 1e-6);
        bool on = false; float val = 0f, from = 0f; int target = 0, frames = 0; long start = -1;
        foreach (var e in evs)
        {
            long s = StepOf(e.t);
            if (s > n) break;
            if ((e.target == 1) == on) continue;   // 13e1f0 / 13e280: entries already on / off are skipped
            if (start >= 0) val = At(from, target, frames, s - start + 1);
            on = e.target == 1; from = val; target = e.target; frames = e.frames < 0 ? 10 : e.frames; start = s;
        }
        return start < 0 ? 0f : At(from, target, frames, n - start + 1);
    }

    static float At(float from, int to, int frames, long k)
    {
        if (frames == 0) return to;
        return from + (to - from) * Mathf.Clamp01((float)k / frames);
    }

    void LateUpdate()
    {
        if (director == null) return;
        float v = Value(director.time);
        if (v == applied) return;
        applied = v;
        for (int i = mats.Count - 1; i >= 0; i--)
        {
            var m = mats[i].Key;
            if (m == null) { mats.RemoveAt(i); continue; }   // outfit destroyed
            var e = mats[i].Value; e.w *= v; m.SetVector(EmisId, e);
        }
    }
}
