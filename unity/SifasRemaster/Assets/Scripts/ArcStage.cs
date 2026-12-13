using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;

// Arcade songs with no SIFAS MV, played on a borrowed SIFAS stage (notes/arcade_test/no_mv_test.md). The stand-in MV is the
// donor MV's manifest with the arcade audio (tools/arcade/batch/nomv_manifest.py); the arcade data folder holds stage.txt
// (tools/arcade/batch/arc_stage.py): the song length and the arcade's gimmick gates (lasers, light boxes, fireworks...), or
// for the newer songs that have no gates (every Aqours / Saint Snow arcade song) the spans where their lasers, spotlights
// and coloured lights are on ("light" lines).
// No arcade effect is ported. The donor's own lights and effects are re-timed to the arcade show instead:
//   1 the arcade song is cut into sections where its set of open gates changes; each section has a show level (weighted gates)
//   2 the donor timeline has a show level too: active CustomControl clips of its Control group (lasers, confetti, flash...)
//   3 each arcade section takes the donor window of the same length whose level matches best, starting where the donor's
//     lighting changes (a clip start on Control / Coloring / Ambient), so a section reads like an authored SIFAS passage
//   4 every lighting/effect track is rebuilt from those windows (clips cut and shifted, animation clips keep their place in
//     the source animation through clipIn), so all tracks stay in step with each other as the donor authored them
// Not re-timed: tracks the arcade data drives (camera, member motion, faces), per-member setup (scale, culling, IK) and DOF.
// Lens flares are muted: they are placed for the donor's camera shots. The timeline gets the arcade song's length.
// Display effects made for the donor song (its banners, lyrics, logos on the stage screens) are muted too (SongDisplay).
// stage.txt "place <x> <z>": fixed arcade -> SIFAS stage offset for this stage (the donor song's own placement fit; a fit
// against the donor song's member paths means nothing for another song's formation, ArcPlace.cs).
// stage.txt "lineup <id> ...": the girls of the song (cNN.arcd ids); a mismatch with the files is logged as an error (BS-15).
// stage.txt "hide <path> [alpha]": a donor stage object (path under MainStage) hidden all song, or with an alpha (0-1) faded to
// that share of its colour alpha (StageHide below).
public partial class ArcDance
{
    public static Vector2? StagePlace;
    // Re-timed clip -> start of the donor clip it was cut from, in donor time, or -1 for a piece that begins at a window start
    // in the middle of its donor clip (its start is the remap's own hard switch, not one the donor authored). The kept tracks
    // (CameraMotion: the donor's shot cuts) stay at donor times, so whether a re-timed clip was keyed on a donor cut is judged at
    // its donor start (LiveEffects.SmoothInit): at its new start nearly every cut-locked member light clip looked song-timed.
    public static readonly Dictionary<TimelineClip, double> RemapSource = new Dictionary<TimelineClip, double>();

    // arcade gate -> weight in the show level. stage.txt "gate <id> <t0> <t1> <w>" carries it (arc_stage.py: the gate's
    // gimmicks on the 18 gated arcade stages, laser / firework 1, other 0.5, averaged over the stages the song may play on).
    // Only for a stage.txt without w: the st006 gimmicks (0 laser A, 1 light box 2 + fireFlower, 2 light box 3,
    // 3 laser D, 4 fireworks, 5 fountain)
    static readonly float[] GateW = { 1f, 0.5f, 0.5f, 1f, 1f, 0.5f };
    // stage.txt "light <kind> <t0> <t1>" (no-gate songs) -> weight, on the gate scale: 210 laser = a laser gate (1), 212
    // spotlight and 201 coloured stage light = a light box gate (0.5)
    static float LightW(int kind) { return kind == 210 ? 1f : 0.5f; }
    static float GateWeight(int gate) { return gate >= 0 && gate < GateW.Length ? GateW[gate] : 0.5f; }
    // donor time counts as dark when its stage light (DonorLight) is under this share of the donor's median light
    const float DarkShare = 0.5f;

    // Stage light of the donor timeline every 0.25 s (see the BS-05 note in StageRemap).
    static List<float> DonorLight(List<TrackAsset> tracks, double dur)
    {
        var live = tracks.Where(t => !t.muted).ToList();
        var baseClips = live.SelectMany(t => t.GetClips()).Where(c => c.asset is LLAS.Scene.Live.LiveBaseLightClip).ToList();
        var amb = live.Select(t => t.GetClips().Where(c => c.asset is LLAS.Scene.Live.LiveStageAmbientClip).ToList()).Where(l => l.Count > 0).ToList();
        Func<Color, float> lum = c => Mathf.Max(0f, 0.299f * c.r + 0.587f * c.g + 0.114f * c.b);
        var outL = new List<float>();
        for (double t = 0; t < dur; t += 0.25)
        {
            Color bA = Color.white, bT = Color.white;
            var bc = baseClips.Where(c => c.start <= t && t < c.end).ToList();
            if (bc.Count > 0)
            {
                bA = Color.clear; bT = Color.clear;
                foreach (var c in bc) { var b = (LLAS.Scene.Live.LiveBaseLightClip)c.asset; bA += b.ambientColor / bc.Count; bT += b.ambientTintColor / bc.Count; }
            }
            float sum = 0f;
            foreach (var tr in amb)
            {
                var ac = tr.Where(c => c.start <= t && t < c.end).ToList();
                Color a = Color.white, ti = Color.white;
                if (ac.Count > 0) { a = Color.clear; ti = Color.clear; foreach (var c in ac) { var s = (LLAS.Scene.Live.LiveStageAmbientClip)c.asset; a += s.color / ac.Count; ti += s.tintColor / ac.Count; } }
                sum += lum(bA * a) * lum(bT * ti);
            }
            outL.Add(amb.Count > 0 ? sum / amb.Count : lum(bA) * lum(bT));
        }
        return outL;
    }

    // stage.txt "color <t0> <t1> <girl> <r> <g> <b>" (BS-07 tier 2, no-gate songs): the colour the arcade's 201 records give the
    // stage lights on that span (arc_stage.py: one girl's s_imageColor per moment, white spans left out). The arcade lights its
    // own stage in it (captures 2026-11-24, notes/arcade_test/stage_fx: 1320 green 0-23 s, orange 26-33 s, pink 33-38 s on the
    // back lights and haze). On the borrowed stage the donor's coloured stage lights (LiveColoringClip palettes: LEDs, light
    // beams) take that hue at their own brightness while a span is on; the donor's own palette plays in between.
    struct ArcColor { public double a, b; public int girl; public Color c; }
    static readonly List<ArcColor> ArcColors = new List<ArcColor>();
    // stage.txt "spot <t0> <t1> <girl> <r> <g> <b>" (BS-07 tier 2, 212 records): the arcade's spotlight colour on that span, her
    // s_imageColorSpotlight (arc_stage.py; notes/arcade_test/stage_fx/bs07_212.md). The arcade's spots are fixed moving heads
    // on its stage, none follows a girl (so not the SIFAS member spot shafts, which stay off on a borrowed stage). On the donor
    // they colour its beam lights (LiveColoringClip with a mat_lit_* material: so1060 litB / litC, so1008 litC; the LED panels
    // and lights are mat_led_*), over the 201 colour. The rule is the material name only, on every donor.
    static readonly List<ArcColor> ArcSpots = new List<ArcColor>();

    // the girl whose colour is on at song time t, or -1 (donor colours)
    public static int ArcColorKey(double t)
    {
        foreach (var c in ArcColors) if (c.a <= t && t < c.b) return c.girl;
        return -1;
    }
    public static int ArcSpotKey(double t)
    {
        foreach (var c in ArcSpots) if (c.a <= t && t < c.b) return c.girl;
        return -1;
    }

    // A stage colouring palette (after LiveEffects.BuildPalette's member slots) in each arcade light colour of the song: every
    // texel keeps its brightness (max channel) and takes the colour's hue, c / max(c) x brightness. Null without colours.
    // spot: the spot colours instead (ArcSpots, beam lights only).
    public static Dictionary<int, Texture2D> ArcPalettes(Color[] px, int w, int h, string name, bool spot = false)
    {
        var list = spot ? ArcSpots : ArcColors;
        if (list.Count == 0) return null;
        var outP = new Dictionary<int, Texture2D>();
        foreach (var g in list.GroupBy(c => c.girl))
        {
            var c = g.First().c; float m = Mathf.Max(1e-3f, Mathf.Max(c.r, Mathf.Max(c.g, c.b)));
            var q = new Color[px.Length];
            for (int i = 0; i < px.Length; i++) { float v = Mathf.Max(px[i].r, Mathf.Max(px[i].g, px[i].b)); q[i] = new Color(c.r / m * v, c.g / m * v, c.b / m * v, 1f); }
            var t = new Texture2D(w, h, TextureFormat.RGB24, false) { name = name + (spot ? "_spot" : "_arc") + g.Key };
            t.SetPixels(q); t.Apply(false, true);
            outP[g.Key] = t;
        }
        Debug.Log("[STAGE] palette " + name + " in " + outP.Count + (spot ? " arcade spot colours" : " arcade light colours"));
        return outP;
    }

    static readonly string[] KeepGroups ={ "CameraMotion", "CameraOffset", "MemberMotion", "MemberScale", "MemberCulling", "BasicIK" };

    struct Snap { public double s, e, clipIn, scale, easeIn, easeOut, blendIn, blendOut; public PlayableAsset asset; public string name; }

    static string GroupOf(TrackAsset t) { return t.parent is TrackAsset ? ((TrackAsset)t.parent).name : ""; }

    // Tracks kept at the donor's times by clip type (the game binds and mixes tracks by type; group names vary per MV):
    // camera offset, DOF, per-member setup (IK, scale, culling) and face tracks. By group name alone, so1036 / so1060
    // (donors of 21 borrowed songs) had their "InteractiveIK" member IK and so1060 an ungrouped MemberEyeClip track re-timed
    // ([STAGE] tracks log, 6 donors, 2026-11-22). Animation tracks (camera / member motion vs stage animation) share one
    // clip type, so for them the group decides.
    static bool KeptType(PlayableAsset a)
    {
        return a is LLAS.Scene.Live.LiveCameraOffsetClip || a is LLAS.Scene.Live.LiveDepthOfFieldClip || a is LLAS.Scene.Live.LiveMemberIKClip
            || a is LLAS.Scene.Live.LiveMemberScalingClip || a is LLAS.Scene.Live.LiveMemberCullerClip
            || a is LLAS.Components.Timeline.MemberCheekClip || a is LLAS.Components.Timeline.MemberEyeClip
            || a is LLAS.Components.Timeline.MemberGazeClip || a is LLAS.Components.Timeline.MemberLipSyncClip;
    }

    static bool Remapped(TrackAsset t)
    {
        if (t.GetClips().Any(c => KeptType(c.asset as PlayableAsset))) return false;
        var g = GroupOf(t);
        if (KeepGroups.Contains(g) || t.name == "DOF" || t is GroupTrack) return false;
        if (g.StartsWith("Member") && g.Length <= 7 + 1 && char.IsDigit(g[g.Length - 1])) return false;   // Member1..9 face tracks
        return true;
    }

    public static void StageRemap(PlayableDirector director, TimelineAsset timeline)
    {
        StagePlace = null;
        RemapSource.Clear();
        ArcColors.Clear(); ArcSpots.Clear();
        var dir = DataDir(); if (dir == null) return;
        var file = Path.Combine(dir, "stage.txt");
        if (!File.Exists(file))
        {
            // a SIFAS song on an arcade stage (ArcStageModel.SifasOn): its own stage is replaced, so the dance sits at the arcade
            // origin as on a borrowed song's (no fit to the SIFAS stage's formation, ArcPlace.FitPlacement); its timeline is its own
            // song's, nothing to re-time
            if (ArcStageModel.SifasOn) { StagePlace = Vector2.zero; Debug.Log("[STAGE] arcade stage " + ArcStageModel.Requested + " on the SIFAS song " + LiveId + ": place 0 (arcade origin)"); }
            return;
        }
        var ci = CultureInfo.InvariantCulture;
        double length = 0; var gates = new List<KeyValuePair<float, Vector2>>(); var lights = new List<KeyValuePair<float, Vector2>>(); var hide = new List<KeyValuePair<string, float>>();
        HashSet<int> lineup = null;
        foreach (var raw in File.ReadAllLines(file))
        {
            var f = raw.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (f.Length == 0 || f[0].StartsWith("#")) continue;
            // a line too short for its verb: skipped with an error (f[1].. f[3] used to throw IndexOutOfRange and end the MV load)
            int need = f[0] == "length" || f[0] == "lineup" ? 2 : f[0] == "place" ? 3 : f[0] == "gate" || f[0] == "light" ? 4 : 1;
            if (f.Length < need) { Debug.LogError("[STAGE] " + file + ": short line skipped: " + raw); continue; }
            if (f[0] == "length") length = double.Parse(f[1], ci);
            else if (f[0] == "place") StagePlace = new Vector2(float.Parse(f[1], ci), float.Parse(f[2], ci));
            else if (f[0] == "gate") gates.Add(new KeyValuePair<float, Vector2>(f.Length > 4 ? float.Parse(f[4], ci) : GateWeight(int.Parse(f[1])), new Vector2(float.Parse(f[2], ci), float.Parse(f[3], ci))));
            else if (f[0] == "light") lights.Add(new KeyValuePair<float, Vector2>(LightW(int.Parse(f[1])), new Vector2(float.Parse(f[2], ci), float.Parse(f[3], ci))));
            else if (f[0] == "hide" && f.Length > 1) hide.Add(new KeyValuePair<string, float>(f[1], f.Length > 2 ? float.Parse(f[2], ci) : 0f));
            else if (f[0] == "lineup") lineup = new HashSet<int>(f.Skip(1).Select(x => int.Parse(x, ci)));
            else if (f[0] == "color" && f.Length > 6) ArcColors.Add(new ArcColor { a = double.Parse(f[1], ci), b = double.Parse(f[2], ci), girl = int.Parse(f[3], ci),
                c = new Color(int.Parse(f[4], ci) / 255f, int.Parse(f[5], ci) / 255f, int.Parse(f[6], ci) / 255f) });
            else if (f[0] == "spot" && f.Length > 6) ArcSpots.Add(new ArcColor { a = double.Parse(f[1], ci), b = double.Parse(f[2], ci), girl = int.Parse(f[3], ci),
                c = new Color(int.Parse(f[4], ci) / 255f, int.Parse(f[5], ci) / 255f, int.Parse(f[6], ci) / 255f) });
        }
        // arcade stage prototype (ArcStageModel, -arcstage): the arcade stage sits at the arcade origin, so the dance does too
        // (the "place" offset fits the girls onto the donor stage)
        if (ArcStageModel.Requested != null && StagePlace.HasValue) { Debug.Log("[STAGE] arcade stage " + ArcStageModel.Requested + ": place " + StagePlace.Value.ToString("F3") + " -> 0 (arcade origin)"); StagePlace = Vector2.zero; }
        if (hide.Count > 0) StageHide.Setup(hide);
        if (Arg("-stagescan") != null) StageScan.Setup(director);
        // stage.txt "lineup <id> ...": the girls who dance this song (arc_stage.py, from the inventory). ArcDance hides a donor
        // member with no cNN.arcd as "not in this song"; a listed girl without her file would vanish silently, a file of a girl
        // not listed would dance where the song has nobody (BS-15). Either is a broken export: an error, not a guess.
        if (lineup != null)
        {
            var files = new HashSet<int>();
            foreach (var p in Directory.GetFiles(dir, "c*.arcd")) { int id; if (int.TryParse(Path.GetFileNameWithoutExtension(p).Substring(1), NumberStyles.Integer, ci, out id)) files.Add(id); }
            foreach (var id in lineup.Where(i => !files.Contains(i))) Debug.LogError(string.Format("[STAGE] lineup girl {0} has no c{0:00}.arcd in {1}: she is not shown", id, dir));
            foreach (var id in files.Where(i => !lineup.Contains(i))) Debug.LogError(string.Format("[STAGE] c{0:00}.arcd in {1} but girl {0} is not in the song's lineup", id, dir));
        }
        else Debug.LogWarning("[STAGE] no lineup line in " + file + ": members without a cNN.arcd are hidden unchecked");
        double dur = timeline.duration;
        if (length <= 0) length = dur;
        // the show cues: the gates, or for a song with none the light spans (arc_stage.py writes light lines only then)
        var cues = gates.Count > 0 ? gates : lights;
        Debug.Log(string.Format(ci, "[STAGE] {0}: song {1:F2} s on donor timeline {2} ({3:F2} s), {4} gates, {6} light spans, place {5}", file, length, timeline.name, dur, gates.Count,
            StagePlace.HasValue ? StagePlace.Value.ToString("F3") : "fitted", lights.Count));
        var donorId = timeline.name.Split('_')[0];
        if (!AuditedDonors.Contains(donorId))
            Debug.LogWarning("[STAGE] donor " + timeline.name + " is not in the BS-11 display audit: check its stage displays for song content (notes/arcade_test/bs11_audit/audit.py)");

        // 1 arcade sections
        var cuts = new SortedSet<double> { 0, length };
        foreach (var g in cues) { if (g.Value.x > 0 && g.Value.x < length) cuts.Add(g.Value.x); if (g.Value.y > 0 && g.Value.y < length) cuts.Add(g.Value.y); }
        var cl = cuts.ToList();
        Func<double, float> arcLevel = t => cues.Where(g => g.Value.x <= t && t < g.Value.y).Sum(g => g.Key);
        float aMax = Mathf.Max(1e-3f, cl.Take(cl.Count - 1).Select((t, i) => arcLevel(0.5 * (cl[i] + cl[i + 1]))).DefaultIfEmpty(0f).Max());   // (one cut: length 0)

        // 2 donor show level and lighting change points
        var tracks = timeline.GetOutputTracks().ToList();
        var ctl = tracks.Where(t => GroupOf(t) == "Control" && !t.muted && !(t is AnimationTrack)).ToList();
        Func<double, float> donorLevel = t => ctl.Sum(tr => tr.GetClips().Count(c => c.start <= t && t < c.end));
        float dMax = 1e-3f; for (double t = 0; t < dur; t += 0.25) dMax = Mathf.Max(dMax, donorLevel(t));
        var starts = new SortedSet<double> { 0 };
        foreach (var t in tracks.Where(t => !t.muted && (GroupOf(t) == "Control" || GroupOf(t) == "Coloring" || GroupOf(t) == "Ambient")))
            foreach (var c in t.GetClips()) if (c.start > 0 && c.start < dur) starts.Add(Math.Round(c.start, 2));
        double showStart = ctl.SelectMany(tr => tr.GetClips()).Select(c => Math.Round(c.start, 2)).DefaultIfEmpty(0).Min();
        Debug.Log(string.Format(ci, "[STAGE] donor intro 0-{0:F2} s (first Control effect)", showStart));
        // Donor stage light (review BS-05): the Control count says nothing about how lit the stage is; so0025's opening has
        // Control clips over a dark stage (90410 at 7-21 s). Light(t) from the donor's own lighting data, as LiveEffects mixes
        // it into the stage materials: _AmbientColor = base ambient (BaseLight track, white without one) x stage ambient, _TintColor
        // = base tint x stage tint, light = luminance(ambient) x luminance(tint), averaged over the stage ambient tracks. Clips
        // overlapping in a blend are averaged; member-colour clips (type 1/2) count with their own colour.
        var lightCurve = DonorLight(tracks, dur);
        var sortedL = lightCurve.OrderBy(x => x).ToList();
        float lMed = sortedL.Count > 0 ? sortedL[sortedL.Count / 2] : 0f;
        Func<double, bool> dark = t => lightCurve.Count > 0 && lightCurve[Mathf.Clamp((int)(t / 0.25), 0, lightCurve.Count - 1)] < DarkShare * lMed;
        {
            var spans = new List<string>(); double ds = -1;
            for (int k = 0; k <= lightCurve.Count; k++)
            {
                bool dk = k < lightCurve.Count && lightCurve[k] < DarkShare * lMed;
                if (dk && ds < 0) ds = k * 0.25; else if (!dk && ds >= 0) { spans.Add(string.Format(ci, "{0:F2}-{1:F2}", ds, k * 0.25)); ds = -1; }
            }
            Debug.Log(string.Format(ci, "[STAGE] donor light: median {0:F3}, min {1:F3}, max {2:F3}; dark (< {3} x median): {4}", lMed,
                sortedL.Count > 0 ? sortedL[0] : 0f, sortedL.Count > 0 ? sortedL[sortedL.Count - 1] : 0f, DarkShare, spans.Count > 0 ? string.Join(" ", spans.ToArray()) : "none"));
        }

        // A song with no cues (no gate and no light data) says nothing about its show: it gets the donor's own
        // mean level, so it plays the donor's typical passages, not its darkest (a target of 0 picked the quietest window).
        float noGateWant = 0f; int nMean = 0;
        if (cues.Count == 0) { for (double t = 0; t < dur; t += 0.25) { noGateWant += donorLevel(t) / dMax; nMean++; } noGateWant /= Math.Max(1, nMean); }
        // A section longer than the donor timeline is cut into whole donor lengths plus a rest, and each piece gets its own window:
        // the whole donor show plays, then the rest takes the best-matching passage. One window ran past the donor's end and
        // looped from 0 (91540: 126 s on a 112.45 s donor, the last 13.55 s on the donor's quiet intro).
        for (int i = 0; i + 1 < cl.Count; i++)
        {
            int n = dur > 0.05 ? (int)Math.Ceiling((cl[i + 1] - cl[i]) / dur - 1e-6) : 1;
            if (n <= 1) continue;
            double a0 = cl[i];
            for (int k = 1; k < n; k++) cl.Insert(i + k, a0 + k * dur);
            i += n - 1;
        }

        // 3 donor window per arcade section
        var segs = new List<double[]>();   // a0, a1, d0
        var used = new Dictionary<double, int>();
        for (int i = 0; i + 1 < cl.Count; i++)
        {
            double a0 = cl[i], a1 = cl[i + 1], L = a1 - a0; if (L < 0.05) continue;
            float want = cues.Count == 0 ? noGateWant : arcLevel(0.5 * (a0 + a1)) / aMax;
            double best = 0, bestScore = double.MaxValue, bestDark = double.MaxValue;
            // dark donor time (light under DarkShare x the donor median) is avoided first, the level match second: a section
            // after the song start takes the least dark window, so a dark passage only where no lit one fits (BS-05)
            // the donor's intro (before its first Control effect) belongs to the song start only: a later section that took
            // a window there replayed the donor's dark opening mid-song (90410 at 10 s, review BS-08). Whole-donor pieces
            // and a song with no window after the intro keep it.
            bool noIntro = a0 > 0.05 && starts.Any(d => d >= showStart && d + Math.Min(L, dur) <= dur + 1e-6);
            foreach (var d0 in starts)
            {
                if (d0 + Math.Min(L, dur) > dur + 1e-6) continue;
                if (noIntro && d0 < showStart) continue;
                double err = 0; int n = 0, nd = 0;
                for (double t = d0; t < d0 + Math.Min(L, dur); t += 0.25) { err += Math.Abs(donorLevel(t) / dMax - want); n++; if (dark(t)) nd++; }
                double darkShare = a0 > 0.05 ? nd / (double)Math.Max(1, n) : 0;
                int u; used.TryGetValue(d0, out u);
                double score = err / Math.Max(1, n) + 0.05 * u;   // small push to other passages, so repeats are not identical
                if (darkShare < bestDark - 1e-9 || (darkShare < bestDark + 1e-9 && score < bestScore)) { bestDark = darkShare; bestScore = score; best = d0; }
            }
            int uu; used.TryGetValue(best, out uu); used[best] = uu + 1;
            segs.Add(new[] { a0, a1, best });
            Debug.Log(string.Format(ci, "[STAGE] section {0,7:F2}-{1,7:F2} level {2:F2} -> donor {3,7:F2}-{4,7:F2} (mean error {5:F2}, dark {6:P0})", a0, a1, want, best, best + L, bestScore, bestDark));
        }

        // 4 rebuild the tracks
        // CreateClipFromAsset (Timeline 1.0, internal): adds a clip holding the given asset. The public CreateClip<T> /
        // CreateClipOfType check the track's TrackClipType attributes, which the LLAS clip stubs (Assets/Stubs) do not carry.
        var create = typeof(TrackAsset).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .FirstOrDefault(m => m.Name == "CreateClipFromAsset" && m.GetParameters().Length == 1);
        var fBlendIn = typeof(TimelineClip).GetField("m_BlendInDuration", BindingFlags.Instance | BindingFlags.NonPublic);
        var fBlendOut = typeof(TimelineClip).GetField("m_BlendOutDuration", BindingFlags.Instance | BindingFlags.NonPublic);
        if (create == null) { Debug.LogError("[STAGE] TrackAsset.CreateClipFromAsset not found: stage effects left at the donor's times"); return; }
        // which tracks are re-timed and which keep the donor's times, by group and clip type (the group decides, Remapped)
        Debug.Log("[STAGE] tracks: " + string.Join("; ", tracks.Where(t => !t.muted && t.GetClips().Any())
            .GroupBy(t => (Remapped(t) ? "re-time " : "keep ") + GroupOf(t) + "/" + (t.GetClips().First().asset != null ? t.GetClips().First().asset.GetType().Name : "null"))
            .OrderBy(g => g.Key).Select(g => g.Key + " x" + g.Count()).ToArray()));
        StageAssets(director, tracks);
        int nTracks = 0, nClips = 0, nMuted = 0, nDisp = 0;
        foreach (var tr in tracks)
        {
            if (tr.muted) continue;
            if (tr.GetClips().Any(c => c.asset is LLAS.Scene.Live.LiveFlareClip)) { tr.muted = true; nMuted++; continue; }   // by clip type: track names vary per MV
            if (tr.GetClips().Any(c => SongDisplay(c.asset)))
            {
                tr.muted = true; nDisp++;
                Debug.Log("[STAGE] muted donor song display " + GroupOf(tr) + "/" + tr.name + ": " + string.Join(",", tr.GetClips().Where(c => SongDisplay(c.asset))
                    .Select(c => ((LLAS.Components.Timeline.CustomControlClip)c.asset).prefabGameObject.name).Distinct().ToArray()));
                continue;
            }
            if (!Remapped(tr)) continue;
            var orig = tr.GetClips().ToList(); if (orig.Count == 0) continue;
            var snaps = orig.Select(c => new Snap { s = c.start, e = c.end, clipIn = c.clipIn, scale = c.timeScale, easeIn = c.easeInDuration, easeOut = c.easeOutDuration,
                blendIn = c.blendInDuration, blendOut = c.blendOutDuration, asset = c.asset as PlayableAsset, name = c.displayName }).ToList();
            foreach (var seg in segs)
            {
                double a0 = seg[0], L = seg[1] - seg[0], d0 = seg[2], t = 0;
                while (t < L - 1e-3)
                {
                    double w0 = t == 0 ? d0 : 0;   // a section longer than the rest of the donor loops from 0
                    double span = Math.Min(L - t, dur - w0); if (span < 0.01) break;
                    double w1 = w0 + span;
                    foreach (var c in snaps)
                    {
                        if (c.asset == null) continue;   // a clip without a playable asset plays nothing (Instantiate(null) threw mid-remap)
                        double cs = Math.Max(c.s, w0), ce = Math.Min(c.e, w1); if (ce - cs < 1e-3) continue;
                        var nc = (TimelineClip)create.Invoke(tr, new object[] { ScriptableObject.Instantiate(c.asset) });
                        nc.start = a0 + t + (cs - w0); nc.duration = ce - cs; nc.timeScale = c.scale;
                        nc.clipIn = c.clipIn + (cs - c.s) * c.scale; nc.displayName = c.name;
                        nc.easeInDuration = cs == c.s ? c.easeIn : 0; nc.easeOutDuration = ce == c.e ? c.easeOut : 0;
                        if (fBlendIn != null) fBlendIn.SetValue(nc, cs == c.s ? c.blendIn : 0.0);
                        if (fBlendOut != null) fBlendOut.SetValue(nc, ce == c.e ? c.blendOut : 0.0);
                        RemapSource[nc] = cs > c.s ? -1.0 : c.s;
                        nClips++;
                    }
                    t += w1 - w0;
                }
            }
            foreach (var c in orig) timeline.DeleteClip(c);
            nTracks++;
        }
        timeline.durationMode = TimelineAsset.DurationMode.FixedLength;
        timeline.fixedDuration = length;
        Debug.Log(string.Format(ci, "[STAGE] re-timed {0} tracks ({1} clips), muted {2} flare tracks and {3} song display tracks, timeline {4:F2} s",
            nTracks, nClips, nMuted, nDisp, timeline.duration));
    }

    // Display content made for the donor song is muted on a borrowed stage: an explicit list from the BS-11 audit
    // (notes/arcade_test/bs11_audit/BS11_AUDIT.md, 2026-11-27: every CustomControlClip prefab and screen material of the 8
    // donors, offline from their bundles and from player runs, textures viewed). The only song content on any donor's stage is
    // fx_dis_so1036_02, the song's call words ("Yeah!" / "Oh"). The old name rule (^fx_dis_so####) also muted the 11008 star /
    // train / sparkle effects and 11060's "LoveLive!" wordmark streaks (franchise name, not the song: kept, as on the 11060
    // screens' own backgrounds); the screen "logo" slot is an LED dot / bunting overlay on every donor, so screens are not changed.
    static readonly HashSet<string> SongDisplayPrefabs = new HashSet<string> { "fx_dis_so1036_02" };
    // donor timelines the audit covered (song asset id of the timeline, e.g. so1036_expert): another donor gets a warning
    static readonly HashSet<string> AuditedDonors = new HashSet<string> { "so0025", "so0043", "so0046", "so0049", "so1008", "so1009", "so1036", "so1060" };
    static bool SongDisplay(UnityEngine.Object asset)
    {
        var cc = asset as LLAS.Components.Timeline.CustomControlClip;
        return cc != null && cc.prefabGameObject != null && SongDisplayPrefabs.Contains(cc.prefabGameObject.name);
    }

    // Inventory of what the donor timeline puts on stage (review BS-11: the SongDisplay rule checked against every donor):
    // every CustomControlClip prefab with its track and whether SongDisplay mutes it, and every LiveDisplayClip track's
    // screen materials (bg / logo per materialIndex, with their main textures) and the indices the clips use.
    static void StageAssets(PlayableDirector director, List<TrackAsset> tracks)
    {
        var ccs = new SortedDictionary<string, string>();
        foreach (var t in tracks)
            foreach (var c in t.GetClips())
            {
                var cc = c.asset as LLAS.Components.Timeline.CustomControlClip;
                if (cc == null) continue;
                var n = cc.prefabGameObject != null ? cc.prefabGameObject.name : "(none)";
                ccs[n] = GroupOf(t) + "/" + t.name + (t.muted ? " muted" : "") + (SongDisplay(cc) ? " SONG" : "");
            }
        Debug.Log("[STAGE] control prefabs: " + string.Join("; ", ccs.Select(kv => kv.Key + " (" + kv.Value + ")").ToArray()));
        Func<Material, string> mt = m => m == null ? "-" : m.name + "[" + (m.HasProperty("_MainTex") && m.mainTexture != null ? m.mainTexture.name : "") + "]";
        foreach (var t in tracks)
        {
            var dc = t.GetClips().Select(c => c.asset as LLAS.Scene.Live.LiveDisplayClip).Where(a => a != null).ToList();
            if (dc.Count == 0) continue;
            var go = director.GetGenericBinding(t) as GameObject;
            if (go == null) { var cm = director.GetGenericBinding(t) as Component; if (cm != null) go = cm.gameObject; }
            var comp = go != null ? go.GetComponent<LLAS.Scene.Live.Components.LiveCoreStageDisplay>() : null;
            var refs = comp != null ? comp.materialReferences : null;
            Debug.Log("[STAGE] display " + GroupOf(t) + "/" + t.name + " on " + (go != null ? go.name : "null") + " idx " + string.Join(",", dc.Select(a => a.materialIndex.ToString()).Distinct().ToArray())
                + " 2D " + (comp != null ? mt(comp.material2DReference) : "-") + " refs: "
                + (refs == null ? "none" : string.Join("; ", refs.Select((r, i) => i + " bg " + mt(r.bgMaterial) + " logo " + mt(r.logoMaterial)).ToArray())));
        }
    }
}

// -stagescan (diagnostic, review BS-13/14): which donor stage objects the arcade camera sits inside or looks through to the
// girls. Every frame (after the cameras moved) each enabled renderer under MainStage is tested against the main camera:
// "inside" = its world bounds hold the camera, "blocks" = its bounds cut the line from the camera to a shown girl's body
// centre (not counting bounds that hold the girl too: floors, domes, the stage itself). On quit: the renderers inside / in
// the way for the most frames, with the share of frames and the first / last song time. Candidates for stage.txt "hide";
// bounds are boxes, so a hit is a lead to look at in a render, not a proof.
[DefaultExecutionOrder(200)]
public class StageScan : MonoBehaviour
{
    class Hit { public int inside, block; public double t0 = -1, t1; }
    PlayableDirector director; Transform stage;
    readonly Dictionary<Renderer, Hit> hits = new Dictionary<Renderer, Hit>();
    int frames; Renderer[] rends;
    readonly List<Vector3> girls = new List<Vector3>();

    public static void Setup(PlayableDirector d)
    {
        var ms = GameObject.Find("MainStage");
        if (ms == null) { Debug.LogWarning("[SCAN] no MainStage"); return; }
        var s = ms.AddComponent<StageScan>(); s.director = d; s.stage = ms.transform;
        Debug.Log("[SCAN] stage scan on");
    }

    void LateUpdate()
    {
        var cam = Camera.main; if (cam == null || director == null || director.time <= 0) return;
        if (rends == null || frames % 120 == 0) rends = stage.GetComponentsInChildren<Renderer>();
        girls.Clear();
        foreach (var m in ArcDance.Driven)
        {
            if (m == null || ArcDance.Hidden(m)) continue;
            Bounds b = default(Bounds); bool any = false;
            foreach (var r in m.GetComponentsInChildren<SkinnedMeshRenderer>()) { if (!r.enabled) continue; if (any) b.Encapsulate(r.bounds); else { b = r.bounds; any = true; } }
            if (any) girls.Add(b.center);
        }
        var c = cam.transform.position; frames++;
        foreach (var r in rends)
        {
            if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
            var b = r.bounds; bool inside = b.Contains(c), block = false;
            if (!inside)
                foreach (var g in girls)
                {
                    if (b.Contains(g)) continue;
                    var d = g - c; float dist;
                    if (b.IntersectRay(new Ray(c, d), out dist) && dist < d.magnitude) { block = true; break; }
                }
            if (!inside && !block) continue;
            Hit h; if (!hits.TryGetValue(r, out h)) hits[r] = h = new Hit();
            if (inside) h.inside++; if (block) h.block++;
            if (h.t0 < 0) h.t0 = director.time; h.t1 = director.time;
        }
    }

    string PathOf(Transform t) { var p = t.name; for (t = t.parent; t != null && t != stage; t = t.parent) p = t.name + "/" + p; return p; }

    void OnDestroy()
    {
        if (frames == 0) return;
        var ci = CultureInfo.InvariantCulture;
        foreach (var kind in new[] { "inside", "blocks" })
            foreach (var kv in hits.Where(k => k.Key != null).OrderByDescending(k => kind == "inside" ? k.Value.inside : k.Value.block).Take(15))
            {
                int n = kind == "inside" ? kv.Value.inside : kv.Value.block; if (n == 0) break;
                var e = kv.Key.bounds.extents * 2;
                Debug.Log(string.Format(ci, "[SCAN] {0} {1:P1} {2,7:F2}-{3,7:F2} s size {4:F1}x{5:F1}x{6:F1} {7} ({8})", kind, n / (float)frames, kv.Value.t0, kv.Value.t1,
                    e.x, e.y, e.z, PathOf(kv.Key.transform), kv.Key.GetType().Name));
            }
        Debug.Log("[SCAN] " + frames + " frames, " + hits.Count + " renderers hit");
    }
}

// stage.txt "hide" objects (arc_stage.py HIDE, e.g. the WBNW cloud bank the arcade cameras sit in). Alpha 0: renderers switched
// off and particle systems stopped every LateUpdate, after the timeline, since the donor's animation and control clips may turn
// them back on. Alpha > 0: the renderers stay and every colour property their shader multiplies in (_Color, _TintColor,
// _BaseColor) gets its alpha scaled, through a property block each LateUpdate. The value scaled is the material's own, or the
// one the donor's animation wrote into the block this frame (it differs from what was written here last frame), so a cloud
// fade the timeline animates still plays, at that share.
[DefaultExecutionOrder(100)]   // LateUpdate after LiveEffects (0), whose display / coloring writes could turn a hidden object back on
public class StageHide : MonoBehaviour
{
    class Fade { public Renderer r; public float a; public string[] props; public Color[] baseCol, wrote; }
    static readonly string[] ColorProps = { "_Color", "_TintColor", "_BaseColor" };
    Renderer[] rends = new Renderer[0];
    ParticleSystem[] parts = new ParticleSystem[0];
    Fade[] fades = new Fade[0];
    MaterialPropertyBlock mpb;

    public static void Setup(List<KeyValuePair<string, float>> paths)
    {
        var ms = GameObject.Find("MainStage");
        if (ms == null) { Debug.LogWarning("[STAGE] hide: no MainStage, " + paths.Count + " objects left visible"); return; }
        var h = ms.GetComponent<StageHide>(); if (h == null) h = ms.AddComponent<StageHide>();   // no ??: Unity's fake null
        var r = new List<Renderer>(); var p = new List<ParticleSystem>(); var fd = new List<Fade>();
        foreach (var kv in paths)
        {
            var t = ms.transform.Find(kv.Key);
            if (t == null) { Debug.LogWarning("[STAGE] hide: MainStage/" + kv.Key + " not found"); continue; }
            if (kv.Value <= 0f) { r.AddRange(t.GetComponentsInChildren<Renderer>(true)); p.AddRange(t.GetComponentsInChildren<ParticleSystem>(true)); continue; }
            foreach (var rr in t.GetComponentsInChildren<Renderer>(true))
            {
                var m = rr.sharedMaterial; var pr = new List<string>(); var bc = new List<Color>();
                // All three, present or not: ShaderFixer later swaps the shader (AS/General/Transparent has _TintColor, its PC
                // replacement SifasMV/Transparent multiplies _Color), and a block value the shader lacks costs nothing.
                if (m == null) { r.Add(rr); continue; }   // nothing to fade: hidden instead
                foreach (var n in ColorProps) { pr.Add(n); bc.Add(m.HasProperty(n) ? m.GetColor(n) : Color.white); }
                Debug.Log(string.Format("[STAGE] fade {0} to {1:F2}: shader {2}", kv.Key, kv.Value, m.shader != null ? m.shader.name : "none"));
                fd.Add(new Fade { r = rr, a = kv.Value, props = pr.ToArray(), baseCol = bc.ToArray(), wrote = new Color[pr.Count] });
            }
        }
        h.rends = r.ToArray(); h.parts = p.ToArray(); h.fades = fd.ToArray();
        Debug.Log("[STAGE] hide: " + paths.Count + " objects, " + h.rends.Length + " renderers hidden, " + h.fades.Length + " faded, " + h.parts.Length + " particle systems");
    }

    void LateUpdate()
    {
        foreach (var r in rends) if (r != null && r.enabled) r.enabled = false;
        foreach (var p in parts) if (p != null && (p.isPlaying || p.particleCount > 0)) p.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
        if (fades.Length == 0) return;
        if (mpb == null) mpb = new MaterialPropertyBlock();
        foreach (var f in fades)
        {
            if (f.r == null) continue;
            f.r.GetPropertyBlock(mpb);
            for (int i = 0; i < f.props.Length; i++)
            {
                var cur = mpb.GetColor(f.props[i]);
                if (!mpb.isEmpty && cur != f.wrote[i] && cur != Color.clear) f.baseCol[i] = cur;   // the animation set it this frame
                var c = f.baseCol[i]; c.a *= f.a; mpb.SetColor(f.props[i], c); f.wrote[i] = c;
            }
            f.r.SetPropertyBlock(mpb);
        }
    }
}
