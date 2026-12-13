using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LLAS.Components.Timeline;
using LLAS.Scene.Live;
using LLAS.Scene.Live.Components;
using UnityEngine;
using UnityEngine.Timeline;

// CUSTOM (not in the game): Member lighting setting, Auto (default) / Per shot / Smooth (MvSettings.MemberLight). Research and
// measurements: notes/arcade_coverage/smooth_light/RESEARCH.md, implementation notes and checks: IMPLEMENT.md there.
//
// SIFAS keys most member ambient / rim (and base light) clips on the SIFAS camera's cuts, often only for the members the shot
// shows. Under the SIFAS camera the change hides behind the hard cut; in a still view (Free / Follow / Fixed, the arcade camera)
// half the group turns grey while nothing else moves. Smooth replaces those cut-locked keys with one section hold shared by all
// members, and keeps every key timed to the music:
//  - a clip is song-timed when it starts after 0 s and more than SmoothCutWindow from every cut (/CameraMotion clip start);
//    the others (on a cut, or the opening clip at 0 s) are cut-locked;
//  - member light (ambient, rim, base light): song-timed clips play as authored, per member, with their own blend weights; the
//    remaining weight (1 - their sum, a gap included) takes the hold. Cut-locked clips are replaced by the hold. (A first
//    version held song-timed clips of 4 s and more as RESEARCH.md's mock did: 10001's staggered light-ups at 0-12 s, clips
//    of 5-9 s, became one shared level. IMPLEMENT.md);
//  - sections: split at song-timed member light clips of 1 s or more and at stage section changes (stage ambient / coloring /
//    display / flash light / control / penlight clips of 1 s or more under StageEffect, merged within 2 s), at least 4 s apart;
//  - the hold of a section: the median authored state (normalised mixer sums of the held clips, a gap = the "no clip" state)
//    over every member track and every 1/30 s sample of the section, i.e. a time-weighted median over all members, taken by
//    light level as one whole sample (colour, tint, intensity, sharpness, direction together); 0.5 s cross-fade at bounds;
//  - built once at load from the clips alone, so the hold at a time does not depend on how playback got there (seek-safe);
//  - bloom: cut-locked clips take the same kind of hold, song-timed ones play;
//  - outside the SIFAS camera (every member-lighting mode, user 12-02): cut-locked flare clips fade out, song-timed flares stay,
//    and the stage's OverlayEffect layer (screen-space quads composed per shot) is not drawn (ShotOverlays).
// The base-light hold goes through BaseAmbient / BaseTint / BaseRim* too, so props and stage ambients match the members.
// smoothK 0 (Per shot, or Auto under the SIFAS camera) runs the game's code unchanged; mode switches cross-fade over 0.5 s.
public partial class LiveEffects
{
    public const double SmoothCutWindow = 2.5 / 60.0;   // library: 94 % of keys within 1 frame of a cut are hard switches, 9 % beyond 2.5 frames
    const double SmoothMinSection = 4.0, SmoothFade = 0.5, SmoothSongBound = 1.0, SmoothStageMerge = 2.0, SmoothHz = 30.0;
    const float SmoothModeFade = 0.5f;

    class Hold { public int dim; public float[][] val; }
    class SmoothData
    {
        public double length;
        public readonly List<double> cuts = new List<double>();
        public double[] bounds;
        public readonly HashSet<TimelineClip> songTimed = new HashSet<TimelineClip>();   // > window from every cut, start > 0
        public readonly HashSet<TimelineClip> own = new HashSet<TimelineClip>();         // member light clips that play as authored
        public Hold amb, rim, bas, bloom;
    }
    struct Base { public bool on; public Color amb, tint, rim; public float inten, sharp; public Vector3 dir; }
    struct MState { public Color amb, tint, rim; public float inten, power; public Vector3 dir; }
    class MemberSmooth { public MState auth, sm; public bool synced; }

    SmoothData smooth;
    float smoothK, screenK; bool smoothKSet, overlayOff; int smoothLogged = -1;
    readonly Dictionary<MemberLight, MemberSmooth> memberSmooth = new Dictionary<MemberLight, MemberSmooth>();
    List<Renderer> overlayRenderers;
    readonly float[] hbuf = new float[17];
    // this frame's member materials were written by the smooth path (ArcDance.RimFix then takes them every frame, no shot hold)
    public static bool SmoothMemberLight { get; private set; }
    // the SIFAS timeline camera is the one rendering (no custom camera mode, no arcade camera)
    public static bool SifasCameraActive { get { return CameraModes.CurrentMode == CameraModes.Mode.Original && !ArcCam.Driving; } }
    // User 12-02 (NIGHT_1202 B2): the overlays composed for one SIFAS shot (OverlayEffect layer quads, cut-locked LiveFlare clips)
    // show only while that shot is what the screen shows: the SIFAS camera, not mirrored. Hidden in Free / Follow / Fixed, under
    // Mirror and under the arcade camera, in every member-lighting mode; back when the user returns to the SIFAS camera. Not per
    // shot, so not here: the arcade's flare bands (ArcDance.Flares: every cue of the 34 songs and the stage lines is at frame 0
    // and lasts the song, the stage's top / bottom screen bands). They follow the arcade camera instead: drawn in the Original
    // camera mode (arcade or SIFAS camera, mirrored too), not in Free / Follow / Fixed (user 12-03, 91380 on st112).
    public static bool ShotOverlays { get { return SifasCameraActive && !CameraModes.MirrorOn; } }

    bool SongTimed(TimelineClip c) { return smooth != null && smooth.songTimed.Contains(c); }

    static double Near(List<double> cuts, double x)
    {
        int i = cuts.BinarySearch(x); if (i >= 0) return 0;
        i = ~i; double d = double.MaxValue;
        if (i < cuts.Count) d = cuts[i] - x;
        if (i > 0) d = System.Math.Min(d, x - cuts[i - 1]);
        return d;
    }

    static string RootName(TrackAsset t) { var p = t; while (p.parent is TrackAsset) p = (TrackAsset)p.parent; return p.name; }

    // ---------------------------------------------------------------- load
    void SmoothInit(TimelineAsset timeline)
    {
        var sd = new SmoothData { length = timeline.duration };
        var stage = new List<double>();
        foreach (var t in timeline.GetOutputTracks())
        {
            if (t.parent is TrackAsset && ((TrackAsset)t.parent).name == "CameraMotion")
                foreach (var c in t.GetClips()) if (c.start > 1e-4) sd.cuts.Add(c.start);
            if (t.muted || RootName(t) != "StageEffect") continue;
            foreach (var c in t.GetClips())
            {
                var a = c.asset;
                if ((a is LiveStageAmbientClip || a is LiveStageSingleAmbientClip || a is LiveColoringClip || a is LiveDisplayClip || a is LiveFlashLightClip
                     || a is CustomControlClip || a is LivePenlightClip) && c.duration >= SmoothSongBound && c.start > 1e-4) stage.Add(c.start);
            }
        }
        sd.cuts.Sort(); for (int i = sd.cuts.Count - 1; i > 0; i--) if (sd.cuts[i] - sd.cuts[i - 1] < 1e-6) sd.cuts.RemoveAt(i);
        stage.Sort();
        var cand = new List<double>(); double lastStage = double.NegativeInfinity;
        foreach (var x in stage) if (x - lastStage > SmoothStageMerge) { cand.Add(x); lastStage = x; }

        // the member light tracks the mixers run (one before the base track is overwritten by it), base light, bloom, flares
        var ambT = members.SelectMany(m => m.amb).Where(tr => !(baseLight != null && tr.Key < baseOrder)).Select(tr => tr.Value).ToList();
        var rimT = members.SelectMany(m => m.rim).Where(tr => !(baseLight != null && tr.Key < baseOrder)).Select(tr => tr.Value).ToList();
        var memClips = ambT.Concat(rimT).SelectMany(x => x).Concat(baseLight ?? new TimelineClip[0]).ToList();
        int nSong = 0, nOwn = 0, nHeld = 0;
        foreach (var c in memClips.Concat(bloom).Concat(flares.SelectMany(f => f.clips)))
        {
            // a clip StageRemap re-timed (arcade-only song on a borrowed stage) is judged at its donor start: the cuts are the kept
            // donor camera's, at donor times (91430 on so1036: 574 of 706 member light clips looked song-timed at their new times
            // and played per shot under the arcade camera, the members flipping between dark and lit every 0.5-1 s). A piece that
            // begins mid-clip at a remap window start (-1) starts on a hard switch like a cut: held too.
            double k; if (!ArcDance.RemapSource.TryGetValue(c, out k)) k = c.start;
            if (k > 1e-4 && Near(sd.cuts, k) > SmoothCutWindow) sd.songTimed.Add(c);
        }
        foreach (var c in memClips)
        {
            if (!sd.songTimed.Contains(c)) { nHeld++; continue; }
            nSong++;
            sd.own.Add(c); nOwn++;
            if (c.duration >= SmoothSongBound) cand.Add(c.start);
        }
        cand.Sort();
        var b = new List<double> { 0 };
        foreach (var x in cand) if (x - b[b.Count - 1] >= SmoothMinSection && sd.length - x >= SmoothMinSection) b.Add(x);
        b.Add(sd.length);
        sd.bounds = b.ToArray();
        smooth = sd;   // BuildHold reads the bounds
        sd.amb = BuildHold(ambT, 8, ParAmb, c => !sd.own.Contains(c), DefAmb, KeyAmb);
        sd.rim = BuildHold(rimT, 9, ParRim, c => !sd.own.Contains(c), DefRim, KeyRim);
        sd.bas = baseLight != null ? BuildHold(new List<TimelineClip[]> { baseLight }, 17, ParBase, c => !sd.own.Contains(c), null, KeyBase) : null;
        sd.bloom = bloom.Length > 0 ? BuildHold(new List<TimelineClip[]> { bloom }, 4, ParBloom, c => !sd.songTimed.Contains(c), DefBloom, KeyBloom) : null;
        var ci = CultureInfo.InvariantCulture;
        Debug.Log(string.Format(ci, "[FX] member lighting smooth: {0} cuts, {1} sections ({2}), member light clips {3}: song-timed {4} (own {5}), held {6}; base {7}, bloom {8} (song-timed {9}), flares song-timed {10} of {11}",
            sd.cuts.Count, sd.bounds.Length - 1, string.Join(" ", sd.bounds.Select(x => x.ToString("F2", ci)).ToArray()), memClips.Count, nSong, nOwn, nHeld,
            baseLight != null ? baseLight.Length : 0, bloom.Length, bloom.Count(c => sd.songTimed.Contains(c)),
            flares.SelectMany(f => f.clips).Count(c => sd.songTimed.Contains(c)), flares.Sum(f => f.clips.Length)));
        var curve = CmdArgs.Value("-memberlightcurve");
        if (!string.IsNullOrEmpty(curve)) WriteCurve(curve);
    }

    float[] ParAmb(TimelineClip c)
    {
        var a = (LiveMemberAmbientClip)c.asset; var col = CalcColor(a.colorSpecifiedType, a.color, a.memberPosition); var inv = White - a.tintColor;
        return new[] { col.r, col.g, col.b, col.a, inv.r, inv.g, inv.b, inv.a };
    }
    float[] ParRim(TimelineClip c)
    {
        var a = (LiveRimlightClip)c.asset; var col = CalcColor(a.colorSpecifiedType, a.color, a.memberPosition);
        return new[] { col.r, col.g, col.b, col.a, a.intensity, a.sharpness, a.direction.x, a.direction.y, a.direction.z };
    }
    float[] ParBase(TimelineClip c)
    {
        var a = (LiveBaseLightClip)c.asset;
        var sa = CalcColor(a.ambientColorType, a.ambientColor, a.ambientMemberPosition); var st = CalcColor(a.ambientColorType, a.ambientTintColor, a.ambientMemberPosition);
        var sr = CalcColor(a.rimlightColorType, a.rimlightColor, a.rimlightMemberPosition);
        return new[] { sa.r, sa.g, sa.b, sa.a, st.r, st.g, st.b, st.a, sr.r, sr.g, sr.b, sr.a, a.rimlightIntensity, a.rimlightSharpness, a.rimlightDirection.x, a.rimlightDirection.y, a.rimlightDirection.z };
    }
    static float[] ParBloom(TimelineClip c) { var a = (LiveBloomClip)c.asset; return new[] { a.intensity, a.threshold, a.softKnee, a.radius }; }

    // Per section: the median state of the held clips over every member track and 1/30 s sample (normalised mixer sums), taken
    // as the sample whose light level (key) is the median, all its parameters together. A per-parameter median mixed states:
    // 12001's rim took its intensity from keyed samples and its sharpness 0 from gap samples, a power-1 rim that turned the
    // members into white cut-outs (first build, sheets/sheet_12001 before the fix, IMPLEMENT.md).
    // A track with no clip playing (a gap: the mixer's "not processed" defaults, e.g. 10011 89-110 s, no ambient = fully lit) counts
    // as the default parameters def, so the hold keeps that state; the weight of the clips that play as authored is left out.
    // def null (base light: "no clip" gives invalid colours, no weighted-sum equivalent): gaps are left out.
    static readonly float[] DefAmb = { 1, 1, 1, 0, 0, 0, 0, 0 };          // col WhiteA0 (the mixer's "no clip": alpha 0 keeps the texel; alpha 1 would paint it white), inv 0: tint White
    static readonly float[] DefRim = { 1, 1, 1, 1, 0, 0, 0, 0, 0 };       // intensity 0: no rim of its own (the base's only)
    static readonly float[] DefBloom = { 0, 0, 0, 0 };                    // bloom off: intensity 0
    // light level keys (cutlock.py's L / R on a white texel)
    static float KeyAmb(float[] v)
    {
        float r = 1 + (v[0] - 1) * v[3], g = 1 + (v[1] - 1) * v[3], b = 1 + (v[2] - 1) * v[3];
        float ta = 1 - v[7];   // tint = White - inv
        r += (r * (1 - v[4]) - r) * ta; g += (g * (1 - v[5]) - g) * ta; b += (b * (1 - v[6]) - b) * ta;
        return 0.2126f * r + 0.7152f * g + 0.0722f * b;
    }
    static float KeyRim(float[] v) { return v[4] * v[3] * (0.2126f * v[0] + 0.7152f * v[1] + 0.0722f * v[2]); }
    static float KeyBase(float[] v)
    {
        var amb = new[] { v[0], v[1], v[2], v[3], 1 - v[4], 1 - v[5], 1 - v[6], 1 - v[7] };
        return KeyAmb(amb) + v[12] * v[11] * (0.2126f * v[8] + 0.7152f * v[9] + 0.0722f * v[10]);
    }
    static float KeyBloom(float[] v) { return v[0]; }
    Hold BuildHold(List<TimelineClip[]> tracks, int dim, System.Func<TimelineClip, float[]> par, System.Func<TimelineClip, bool> held, float[] def, System.Func<float[], float> key)
    {
        var bounds = smooth.bounds; int ns = bounds.Length - 1;
        int N = (int)(smooth.length * SmoothHz) + 1;
        var buckets = new List<KeyValuePair<float, float[]>>[ns];
        for (int i = 0; i < ns; i++) buckets[i] = new List<KeyValuePair<float, float[]>>();
        var sw = new float[N]; var so = new float[N]; var sp = new float[N * dim];
        foreach (var tr in tracks)
        {
            System.Array.Clear(sw, 0, N); System.Array.Clear(so, 0, N); System.Array.Clear(sp, 0, sp.Length);
            foreach (var c in tr)
            {
                bool hc = held(c);
                var p = hc ? par(c) : null;
                int i0 = Mathf.Max(0, (int)System.Math.Ceiling(c.start * SmoothHz)), i1 = Mathf.Min(N - 1, (int)System.Math.Floor(c.end * SmoothHz));
                for (int i = i0; i <= i1; i++)
                {
                    float w = MemberFacial.Blend(c, i / SmoothHz); if (w <= 0f) continue;
                    if (!hc) { so[i] += w; continue; }
                    sw[i] += w; for (int d = 0; d < dim; d++) sp[i * dim + d] += w * p[d];
                }
            }
            int s = 0;
            for (int i = 0; i < N; i++)
            {
                float gw = def != null ? Mathf.Max(0f, 1f - sw[i] - so[i]) : 0f, tot = sw[i] + gw;
                if (tot <= 1e-3f) continue;
                double t = i / SmoothHz; while (s + 1 < ns && t >= bounds[s + 1]) s++;
                var v = new float[dim];
                for (int d = 0; d < dim; d++) v[d] = (sp[i * dim + d] + gw * (def != null ? def[d] : 0f)) / tot;
                buckets[s].Add(new KeyValuePair<float, float[]>(key(v), v));
            }
        }
        var h = new Hold { dim = dim, val = new float[ns][] };
        for (int s = 0; s < ns; s++)
        {
            var l = buckets[s]; if (l.Count == 0) continue;
            l.Sort((x, y) => x.Key.CompareTo(y.Key));   // stable enough: equal keys are equal states in practice
            h.val[s] = l[(l.Count - 1) / 2].Value;
        }
        return h;
    }

    // the hold at song time t (0.5 s cross-fade centred on each section boundary); false: no held clip in this section
    bool HoldAt(Hold h, double t, float[] dst)
    {
        if (h == null) return false;
        var bounds = smooth.bounds; int ns = h.val.Length;
        int lo = 0, hi = ns - 1;
        while (lo < hi) { int m = (lo + hi + 1) / 2; if (bounds[m] <= t) lo = m; else hi = m - 1; }
        int i = lo; var v = h.val[i];
        float[] a = null, bb = null; float f = 0f;
        if (v != null && i > 0 && t - bounds[i] < SmoothFade * 0.5 && h.val[i - 1] != null) { a = h.val[i - 1]; bb = v; f = (float)(0.5 + (t - bounds[i]) / SmoothFade); }
        else if (v != null && i + 1 < ns && bounds[i + 1] - t < SmoothFade * 0.5 && h.val[i + 1] != null) { a = v; bb = h.val[i + 1]; f = (float)(0.5 - (bounds[i + 1] - t) / SmoothFade); }
        if (a != null) { f = Mathf.Clamp01(f); for (int d = 0; d < h.dim; d++) dst[d] = a[d] + (bb[d] - a[d]) * f; return true; }
        if (v == null) return false;
        System.Array.Copy(v, dst, h.dim); return true;
    }

    // ---------------------------------------------------------------- per frame
    void SmoothStep()
    {
        int set = MvSettings.MemberLight; bool sifas = SifasCameraActive;
        float target = smooth == null || set == MvSettings.MemberLightPerShot ? 0f : set == MvSettings.MemberLightSmooth ? 1f : sifas ? 0f : 1f;
        float screen = ShotOverlays ? 0f : 1f;   // user 12-02: every member-lighting mode (was Auto / Smooth only)
        if (!smoothKSet) { smoothK = target; screenK = screen; smoothKSet = true; }
        else
        {
            float step = Mathf.Min(Time.unscaledDeltaTime, 0.1f) / SmoothModeFade;
            smoothK = Mathf.MoveTowards(smoothK, target, step); screenK = Mathf.MoveTowards(screenK, screen, step);
        }
        int code = (target > 0f ? 1 : 0) + (screen > 0f ? 2 : 0);
        if (code != smoothLogged)
        {
            smoothLogged = code;
            Debug.Log("[FX] member lighting " + (set == 0 ? "Auto" : set == 1 ? "Per shot" : "Smooth") + ", " + (sifas ? (CameraModes.MirrorOn ? "SIFAS camera mirrored" : "SIFAS camera") : "other camera") + ": member light "
                + (target > 0f ? "smooth" : "per shot") + ", overlay / shot flares " + (screen > 0f ? "off" : "on") + (director != null ? " (t " + director.time.ToString("F2", CultureInfo.InvariantCulture) + ")" : ""));
        }
        if (smoothK <= 0f) { SmoothMemberLight = false; foreach (var ms in memberSmooth.Values) ms.synced = false; }
        // the OverlayEffect layer's renderers (stage fx_ove_* quads, not the split-screen panes): not drawn while off. Switched,
        // not faded: the change comes with the camera mode change, whose own view jump hides it.
        bool off = screenK >= 0.5f;
        if (off != overlayOff)
        {
            overlayOff = off;
            if (overlayRenderers == null)
            {
                overlayRenderers = new List<Renderer>();
                foreach (var r in FindObjectsByType<Renderer>(FindObjectsInactive.Include, FindObjectsSortMode.InstanceID))
                {
                    if (r.gameObject.layer != PortSplitScreen.OverlayLayer) continue;
                    bool cam = false; for (var p = r.transform; p != null && !cam; p = p.parent) cam = p.name == "Cameras";
                    if (!cam) overlayRenderers.Add(r);
                }
                Debug.Log("[FX] overlay effect renderers: " + overlayRenderers.Count);
            }
            foreach (var r in overlayRenderers) if (r != null) r.forceRenderingOff = off;
        }
    }

    static Base LerpBase(Base a, Base b, float k)
    {
        var r = a;
        r.amb = IsInvalid(a.amb) != IsInvalid(b.amb) ? (k < 0.5f ? a.amb : b.amb) : Color.LerpUnclamped(a.amb, b.amb, k);
        r.rim = IsInvalid(a.rim) != IsInvalid(b.rim) ? (k < 0.5f ? a.rim : b.rim) : Color.LerpUnclamped(a.rim, b.rim, k);
        r.tint = Color.LerpUnclamped(a.tint, b.tint, k); r.inten = Mathf.LerpUnclamped(a.inten, b.inten, k);
        r.sharp = Mathf.LerpUnclamped(a.sharp, b.sharp, k); r.dir = Vector3.LerpUnclamped(a.dir, b.dir, k);
        return r;
    }

    // weights: the real mixers' (Active) at play time; MemberFacial.Blend for the load-time curve
    delegate IEnumerable<KeyValuePair<TimelineClip, float>> Weights(TimelineClip[] clips, double t);
    static IEnumerable<KeyValuePair<TimelineClip, float>> BlendWeights(TimelineClip[] clips, double t)
    {
        foreach (var c in clips) { float w = MemberFacial.Blend(c, t); if (w > 0f) yield return new KeyValuePair<TimelineClip, float>(c, w); }
    }

    // LiveBaseLightMixer as LateUpdate; smooth: own clips with their weights, the hold for the rest of the weight
    Base EvalBase(double t, bool sm, Weights W)
    {
        var b = new Base { on = baseLight != null, amb = Invalid, tint = White, rim = Invalid };
        if (!b.on) return b;
        bool any = false; float ws = 0f; Color sa = Clear, st = Clear, sr = Clear; float si = 0f, ss = 0f; Vector3 sd = Vector3.zero;
        foreach (var kv in W != null ? W(baseLight, t) : Active(baseLight, t))
        {
            if (sm && !smooth.own.Contains(kv.Key)) continue;
            var a = (LiveBaseLightClip)kv.Key.asset; float w = kv.Value; any = true; ws += w;
            sa += CalcColor(a.ambientColorType, a.ambientColor, a.ambientMemberPosition) * w;
            st += CalcColor(a.ambientColorType, a.ambientTintColor, a.ambientMemberPosition) * w;
            sr += CalcColor(a.rimlightColorType, a.rimlightColor, a.rimlightMemberPosition) * w;
            si += a.rimlightIntensity * w; ss += a.rimlightSharpness * w; sd += a.rimlightDirection * w;
        }
        float hw = Mathf.Clamp01(1f - ws);
        if (sm && hw > 0f && HoldAt(smooth.bas, t, hbuf))
        {
            any = true; var h = hbuf;
            sa += new Color(h[0], h[1], h[2], h[3]) * hw; st += new Color(h[4], h[5], h[6], h[7]) * hw; sr += new Color(h[8], h[9], h[10], h[11]) * hw;
            si += h[12] * hw; ss += h[13] * hw; sd += new Vector3(h[14], h[15], h[16]) * hw;
        }
        if (any) { b.amb = sa; b.tint = st; b.rim = sr; b.inten = si; b.sharp = ss; b.dir = sd; }
        return b;
    }

    // the member part of LateUpdate (same maths and order) into a state instead of the materials; s holds the values the
    // materials had (the rim mixer keeps colour, power and direction while no clip plays)
    void EvalMember(MemberLight ml, double t, bool sm, Base B, ref MState s, Weights W)
    {
        bool ambValid = !IsInvalid(B.amb), rimValid = !IsInvalid(B.rim);
        if (B.on)
        {
            s.amb = ambValid ? B.amb : WhiteA0; s.tint = B.tint; s.rim = rimValid ? B.rim : Clear;
            s.inten = B.inten; s.power = B.sharp + 1f; s.dir = B.dir;
        }
        foreach (var tr in ml.amb)
        {
            if (B.on && tr.Key < baseOrder) continue;
            Color col = Clear, inv = Clear; bool any = false; float ws = 0f;
            foreach (var kv in W != null ? W(tr.Value, t) : Active(tr.Value, t))
            {
                if (sm && !smooth.own.Contains(kv.Key)) continue;
                var a = (LiveMemberAmbientClip)kv.Key.asset; any = true; ws += kv.Value;
                col += CalcColor(a.colorSpecifiedType, a.color, a.memberPosition) * kv.Value; inv += (White - a.tintColor) * kv.Value;
            }
            float hw = Mathf.Clamp01(1f - ws);
            if (sm && hw > 0f && HoldAt(smooth.amb, t, hbuf))
            { any = true; col += new Color(hbuf[0], hbuf[1], hbuf[2], hbuf[3]) * hw; inv += new Color(hbuf[4], hbuf[5], hbuf[6], hbuf[7]) * hw; }
            if (any) s.amb = ambValid ? B.amb * col : col;
            else if (!ambValid) s.amb = WhiteA0;
            s.tint = any ? B.tint * (White - inv) : White;
        }
        foreach (var tr in ml.rim)
        {
            if (B.on && tr.Key < baseOrder) continue;
            Color col = Clear; float inten = 0, sharp = 0, ws = 0f; Vector3 dir = Vector3.zero; bool any = false;
            foreach (var kv in W != null ? W(tr.Value, t) : Active(tr.Value, t))
            {
                if (sm && !smooth.own.Contains(kv.Key)) continue;
                var a = (LiveRimlightClip)kv.Key.asset; float w = kv.Value; any = true; ws += w;
                col += CalcColor(a.colorSpecifiedType, a.color, a.memberPosition) * w; inten += a.intensity * w; sharp += a.sharpness * w; dir += a.direction * w;
            }
            float hw = Mathf.Clamp01(1f - ws);
            if (sm && hw > 0f && HoldAt(smooth.rim, t, hbuf))
            {
                any = true; col += new Color(hbuf[0], hbuf[1], hbuf[2], hbuf[3]) * hw; inten += hbuf[4] * hw; sharp += hbuf[5] * hw;
                dir += new Vector3(hbuf[6], hbuf[7], hbuf[8]) * hw;
            }
            if (any) { s.rim = rimValid ? B.rim * col : col; s.power = B.sharp + 1f + sharp; s.dir = B.dir + dir; }
            s.inten = B.inten + (any ? inten : 0f);
        }
    }

    static MState ResetState() { return new MState { amb = WhiteA0, tint = White, rim = Clear, inten = 0f, power = 2f, dir = new Vector3(0, 1, 0) }; }
    static MState ReadState(MemberLight ml)
    {
        var s = ResetState();
        var am = ml.ambMats.Count > 0 ? ml.ambMats[0] : null; var rm = ml.rimMats.Count > 0 ? ml.rimMats[0] : null;
        if (am != null) { s.amb = am.GetColor("_AmbientColor"); s.tint = am.GetColor("_TintColor"); }
        if (rm != null) { s.rim = rm.GetColor("_RimlightColor"); s.inten = rm.GetFloat("_RimglightIntensity"); s.power = rm.GetFloat("_RimglightPower"); s.dir = rm.GetVector("_RimlightDirection"); }
        return s;
    }

    void SmoothMembers(double t, Base authBase, Base smoothBase)
    {
        SmoothMemberLight = true;
        foreach (var ml in members)
        {
            MemberSmooth ms;
            if (!memberSmooth.TryGetValue(ml, out ms)) memberSmooth[ml] = ms = new MemberSmooth();
            if (!ms.synced) { ms.auth = ReadState(ml); ms.sm = ms.auth; ms.synced = true; }   // from the game path's last writes
            EvalMember(ml, t, false, authBase, ref ms.auth, null);
            EvalMember(ml, t, true, smoothBase, ref ms.sm, null);
            float k = smoothK; var a = ms.auth; var b = ms.sm;
            var amb = Color.LerpUnclamped(a.amb, b.amb, k); var tint = Color.LerpUnclamped(a.tint, b.tint, k); var rim = Color.LerpUnclamped(a.rim, b.rim, k);
            float inten = Mathf.LerpUnclamped(a.inten, b.inten, k), power = Mathf.LerpUnclamped(a.power, b.power, k); var dir = Vector3.LerpUnclamped(a.dir, b.dir, k);
            SetC(ml.ambMats, "_AmbientColor", amb); SetC(ml.ambMats, "_TintColor", tint);
            SetC(ml.rimMats, "_RimlightColor", rim); SetF(ml.rimMats, "_RimglightIntensity", inten); SetF(ml.rimMats, "_OutlineStencilComp", inten > 0 ? 3f : 8f);
            SetF(ml.rimMats, "_RimglightPower", power); SetV(ml.rimMats, "_RimlightDirection", new Vector4(dir.x, dir.y, dir.z, 0));
        }
    }

    // LiveBloomMixer's sums with the cut-locked clips' weight on the hold, blended with the authored sums by smoothK
    void SmoothBloom(double t, ref bool en, ref float inten, ref float thr, ref float knee, ref float rad)
    {
        bool any = false; float ws = 0f, i2 = 0f, t2 = 0f, k2 = 0f, r2 = 0f;
        foreach (var kv in Active(bloom, t))
        {
            if (!SongTimed(kv.Key)) continue;
            var a = (LiveBloomClip)kv.Key.asset; float w = kv.Value; any = true; ws += w;
            i2 += a.intensity * w; t2 += a.threshold * w; k2 += a.softKnee * w; r2 += a.radius * w;
        }
        float hw = Mathf.Clamp01(1f - ws);
        if (hw > 0f && HoldAt(smooth != null ? smooth.bloom : null, t, hbuf)) { any = true; i2 += hbuf[0] * hw; t2 += hbuf[1] * hw; k2 += hbuf[2] * hw; r2 += hbuf[3] * hw; }
        float k = smoothK;
        if (!any && !en) return;
        if (!any) { i2 = 0f; t2 = thr; k2 = knee; r2 = rad; }        // smooth side off: intensity to 0
        if (!en) { inten = 0f; thr = t2; knee = k2; rad = r2; }       // authored side off
        en = k >= 1f ? any : en || any;
        inten = Mathf.LerpUnclamped(inten, i2, k); thr = Mathf.LerpUnclamped(thr, t2, k); knee = Mathf.LerpUnclamped(knee, k2, k); rad = Mathf.LerpUnclamped(rad, r2, k);
    }

    // ---------------------------------------------------------------- TEST: -memberlightcurve <file.csv>
    // The member light level L and rim strength R per member at 30 Hz over the whole song, authored (per shot) and smooth, from
    // the same EvalBase / EvalMember code with timeline clip weights (MemberFacial.Blend); L / R as cutlock.py (white texel,
    // ArcSifLight.cginc: x = lerp(1, amb.rgb, amb.a), x = lerp(x, x * tint.rgb, tint.a), L = luminance(x); R = intensity * rim.a *
    // luminance(rim.rgb)). Header lines: cuts and section bounds.
    static float Lum(Color c) { return 0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b; }
    static float LevelL(MState s)
    {
        var x = new Color(1 + (s.amb.r - 1) * s.amb.a, 1 + (s.amb.g - 1) * s.amb.a, 1 + (s.amb.b - 1) * s.amb.a);
        x = new Color(x.r + (x.r * s.tint.r - x.r) * s.tint.a, x.g + (x.g * s.tint.g - x.g) * s.tint.a, x.b + (x.b * s.tint.b - x.b) * s.tint.a);
        return Lum(x);
    }
    static float LevelR(MState s) { return s.inten * s.rim.a * Lum(s.rim); }

    void WriteCurve(string path)
    {
        var ci = CultureInfo.InvariantCulture;
        var ms = members.OrderBy(m => m.slot).ToList();
        var sa = ms.Select(m => ResetState()).ToArray(); var ss = ms.Select(m => ResetState()).ToArray();
        var sb = new System.Text.StringBuilder();
        sb.Append("# cuts ").Append(string.Join(" ", smooth.cuts.Select(x => x.ToString("F4", ci)).ToArray())).Append('\n');
        sb.Append("# bounds ").Append(string.Join(" ", smooth.bounds.Select(x => x.ToString("F3", ci)).ToArray())).Append('\n');
        foreach (var kv in new[] { new KeyValuePair<string, Hold>("amb", smooth.amb), new KeyValuePair<string, Hold>("rim", smooth.rim), new KeyValuePair<string, Hold>("base", smooth.bas), new KeyValuePair<string, Hold>("bloom", smooth.bloom) })
            if (kv.Value != null)
                for (int s = 0; s < kv.Value.val.Length; s++)
                    sb.Append("# hold ").Append(kv.Key).Append(' ').Append(s).Append(' ').Append(kv.Value.val[s] == null ? "-" : string.Join(" ", kv.Value.val[s].Select(x => x.ToString("F3", ci)).ToArray())).Append('\n');
        sb.Append("t"); foreach (var m in ms) sb.Append(",La").Append(m.slot).Append(",Ls").Append(m.slot).Append(",Ra").Append(m.slot).Append(",Rs").Append(m.slot);
        sb.Append('\n');
        int N = (int)(smooth.length * SmoothHz);
        Weights W = BlendWeights;
        for (int i = 0; i < N; i++)
        {
            double t = i / SmoothHz;
            var ba = EvalBase(t, false, W); var bs = EvalBase(t, true, W);
            sb.Append(t.ToString("F4", ci));
            for (int j = 0; j < ms.Count; j++)
            {
                EvalMember(ms[j], t, false, ba, ref sa[j], W); EvalMember(ms[j], t, true, bs, ref ss[j], W);
                sb.Append(',').Append(LevelL(sa[j]).ToString("F4", ci)).Append(',').Append(LevelL(ss[j]).ToString("F4", ci))
                  .Append(',').Append(LevelR(sa[j]).ToString("F4", ci)).Append(',').Append(LevelR(ss[j]).ToString("F4", ci));
            }
            sb.Append('\n');
        }
        try { System.IO.File.WriteAllText(path, sb.ToString()); Debug.Log("[FX] member light curve: " + path + " (" + N + " samples, " + ms.Count + " members)"); }
        catch (System.Exception e) { Debug.LogWarning("[FX] member light curve not written: " + e.Message); }
    }
}
