using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using LLAS.Components.Timeline;
using LLAS.Scene.Live;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;

// A SIFAS song with no arcade data on an arcade stage: its arcade stage show is made from its own SIFAS stage timeline.
// OUR DESIGN, not arcade data (notes/arcade_coverage/sifshow/DESIGN.md; census of the SIFAS stage tracks: CENSUS.md). The rules read
// the song's StageEffect tracks (ambient, coloring, display, flash light, control particles, light-rig animations, penlights) from the
// director's timeline and write arcade stage records (0xC9 lights, 0xCF base, 0xD4 spots, 0xD2 lasers, 0xD0 monitors, 0xCB-0xCF
// effects, record 299 gates) for the gimmick rows the chosen stage has (its show.json). The records then run through ArcStageShow's
// ported controller (dispatch FUN_140260730, the traversers' filters, the colour tables), so every arcade behaviour and colour stays
// the traced one; only which record comes when, and the colour index of code 1, are ours.
//   - sections: starts of the SIFAS stage clips of 1 s or more, merged within 2 s;
//   - the section colour (SIFAS stage ambient; a white / grey or no ambient: the coloring tracks' dominant palette colour (R2b,
//     ColoringAt); else emissive, else the main display's ambient, else the penlights' member colours in
//     turn, else white) -> the nearest entry of the stage's emission table -> the colour of code 1 (the partner colour, Context
//     +0x308) from the section's start; lights, spots and lasers ask for code 1, accents code 0 (white), monitors and effects code
//     0 as every arcade record of theirs does; a dark section (dark stage ambient) starts no light / spot;
//   - lights (groups 0..6, 0xC9) every section; base (0xCF groups with other than effect rows) from the first penlight clip (after a
//     dark opening) to the end; moving spots (0xD4, payload[0] 0) per section while the SIFAS light rigs play; lasers (0xD2) per SIFAS control
//     particle clip; accent spots (0xD4, payload[0] 1) per SIFAS flash-all clip and short ambient clip; monitors (0xD0) per main
//     display clip; effects per long control particle clip; gate stages (record 299): light / laser / effect gates in turn.
// Entry: Attach(show, liveId, director), once, right after ArcStageShow.Attach and before ArcStageScreens / Lasers / Effects attach
// (they look at ArcStageShow.Events to decide which rows they build).
public static class ArcSifShow
{
    // ---- show.json (arc_stage_show.py): the gimmick rows and the emission colour table
    [Serializable] class RowRec { public int id, gate1, gate2, group, head, sub, type, color, keep; public string name; }
    [Serializable] class ShowRows { public string stage; public RowRec[] gimmicks; public float[] emission; }

    const int MarkType = 0x51F0;        // not an arcade record type: ArcStageShow.Dispatch ignores it; raises Dispatched (colour change)
    const double MinClip = 1.0;         // clips shorter than this are accents, not section starts
    const double MinGap = 2.0;          // section starts closer than this to the previous one are merged into it
    const double LongParticle = 8.0;    // a control particle clip at least this long also starts an effect row
    const float WhiteSat = 0.2f;        // a colour with (max - min) / max below this is white (table index 0)
    const float DarkMax = 0.3f, DarkA = 0.5f;   // a stage ambient colour with max(r, g, b) below DarkMax and alpha at least DarkA: dark section
    static readonly bool Log = ArcDance.Arg("-sifshowlog") != null;
    static readonly bool Off = ArcDance.Arg("-sifshow") == "0";

    class Span { public double s, e; public int track; public string name; public Color c; public bool hasC; public int mat, status; }

    public static void Attach(ArcStageShow show, int liveId, PlayableDirector director)
    {
        if (Off) { Debug.Log("[SIFSHOW] off (-sifshow 0)"); return; }
        if (show == null || director == null) { Debug.LogWarning("[SIFSHOW] live " + liveId + ": no show or director"); return; }
        try { Build(show, liveId, director); }
        catch (Exception e) { Debug.LogError("[SIFSHOW] live " + liveId + ": " + e); }
    }

    static string Norm(string n) { return (n ?? "").Replace(" ", "").ToLowerInvariant(); }

    static void Build(ArcStageShow show, int liveId, PlayableDirector director)
    {
        var ci = CultureInfo.InvariantCulture;
        var tl = director.playableAsset as TimelineAsset;
        if (tl == null) { Debug.LogWarning("[SIFSHOW] live " + liveId + ": the director has no timeline"); return; }
        var stage = ArcStageModel.Requested;
        var dir = ArcStageModel.DirOf(stage);
        var rows = JsonUtility.FromJson<ShowRows>(File.ReadAllText(Path.Combine(dir, "show.json")));
        var link = ArcStageModel.Link(dir);
        // the stage's group type (FUN_140255640 reads Stage +0xf0 = s_stage_datas +0x18, the table row's kind; the port keeps it as
        // the song's muse flag): kind 0 = muse; a file without a table row (st091 / st113 / st300) answers slot records, kind 1
        int kind = link != null && link.rows != null && link.rows.Length > 0 ? link.rows[0].kind : 1;
        var fx = UnityEngine.Object.FindFirstObjectByType<LiveEffects>();
        double end = director.duration;

        // ---- read the SIFAS stage tracks: root StageEffect / difficulty / category / track (PortQualitySet.Collect's levels);
        // muted or not (the arcade stage mutes or hides the SIFAS stage; the quality set's mutes are not followed)
        var amb = new List<Span>(); var emis = new List<Span>(); var disp = new List<Span>(); var flash = new List<Span>();
        var particle = new List<Span>(); var penl = new List<Span>(); var starts = new List<double>();
        var rigs = new List<List<Span>>(); var penCols = new List<List<Color>>(); var cols = new List<ColTrack>();
        int mainDisplay = -1, nTracks = 0, nDisplay = 0;
        foreach (var root in tl.GetRootTracks())
        {
            if (root.name != "StageEffect") continue;
            foreach (var diff in root.GetChildTracks())
                foreach (var cat in diff.GetChildTracks())
                {
                    var cn = Norm(cat.name);
                    if (cn == "post") continue;   // DOF / bloom / flare: the song's camera post, not the stage
                    foreach (var t in Leaves(cat))
                    {
                        nTracks++;
                        List<Span> rig = null; ColTrack colTrack = null;
                        foreach (var c in t.GetClips())
                        {
                            var sp = new Span { s = c.start, e = c.end, name = "" };
                            double len = c.end - c.start;
                            var a = c.asset;
                            if (a is LiveStageAmbientClip)
                            {
                                var x = (LiveStageAmbientClip)a; sp.c = Col(fx, x.colorSpecifiedType, x.color, x.memberPosition); sp.hasC = true; amb.Add(sp);
                            }
                            else if (a is LiveStageSingleAmbientClip)
                            {
                                var x = (LiveStageSingleAmbientClip)a; sp.c = Col(fx, x.colorSpecifiedType, x.color, x.memberPosition); sp.hasC = true; amb.Add(sp);
                            }
                            else if (a is LiveStageEmissiveClip)
                            {
                                var x = (LiveStageEmissiveClip)a; sp.c = Col(fx, x.colorSpecifiedType, x.color, x.memberPosition); sp.hasC = true; emis.Add(sp);
                                continue;   // beat flashes (median 0.43 s): no section starts
                            }
                            else if (a is LiveDisplayClip)
                            {
                                if (mainDisplay < 0) mainDisplay = nDisplay;   // the first display track is the main one
                                var x = (LiveDisplayClip)a; sp.mat = x.materialIndex; sp.c = x.ambientColor; sp.hasC = x.ambientColor.a > 0; sp.track = nDisplay;
                                if (nDisplay == mainDisplay) disp.Add(sp);
                            }
                            else if (a is LiveFlashLightClip)
                            {
                                var x = (LiveFlashLightClip)a; sp.status = x.status; if (x.status > 0) flash.Add(sp);
                            }
                            else if (a is CustomControlClip)
                            {
                                var x = (CustomControlClip)a; sp.name = x.prefabGameObject != null ? x.prefabGameObject.name : "";
                                // the control category's particle prefabs (fx_par_* / fx_ove_* / fx_stg_*); fx_flo_* (floor lights) and the
                                // display category's fx_dis_* (display content) only start sections
                                if (cn == "control" && (sp.name.Contains("_par_") || sp.name.Contains("_ove_") || sp.name.Contains("_stg_"))) particle.Add(sp);
                            }
                            else if (a is LivePenlightClip)
                            {
                                var x = (LivePenlightClip)a; penl.Add(sp);
                                var l = new List<Color>();
                                if (x.memberColors != null) foreach (var m in x.memberColors) l.Add(Col(fx, m.colorSpecifiedType, m.color, m.memberPosition));
                                penCols.Add(l);
                            }
                            else if (a is AnimationPlayableAsset && cn == "animation")
                            {
                                if (rig == null) rig = new List<Span>();
                                rig.Add(sp);
                            }
                            else if (a is LiveColoringClip)
                            {
                                if (colTrack == null) { colTrack = new ColTrack { track = t }; cols.Add(colTrack); }
                                colTrack.clips.Add(c);
                            }
                            else continue;   // activations, overlay / control animations: not read
                            if (len >= MinClip) starts.Add(c.start);
                        }
                        if (rig != null) rigs.Add(rig);
                        if (t is LiveDisplayTrack) nDisplay++;
                    }
                }
        }
        Sort(amb); Sort(emis); Sort(disp); Sort(flash); Sort(particle);
        // penlights: clip order by start with their colour lists
        var penIx = Enumerable.Range(0, penl.Count).OrderBy(i => penl[i].s).ToList();

        // ---- sections
        starts.Add(0);
        starts.Sort();
        var sec = new List<double>();
        foreach (var s in starts) if (s < end && (sec.Count == 0 || s - sec[sec.Count - 1] >= MinGap)) sec.Add(Math.Max(0, s));
        if (sec.Count == 0) sec.Add(0);

        // ---- the section colours -> emission table index (the colour of code 1)
        var table = rows.emission;
        int nTab = table != null ? table.Length / 4 : 0;
        var secIdx = new int[sec.Count]; var secSrc = new string[sec.Count]; var secCol = new Color[sec.Count]; var dark = new bool[sec.Count];
        Func<int, double> secEnd = i => i + 1 < sec.Count ? sec[i + 1] : end;
        // the coloring tracks' palettes and colour ids (R2b), read once from the bound LiveCoreStageColoring objects
        var watch = System.Diagnostics.Stopwatch.StartNew();
        foreach (var k in cols) ReadColoring(director, k, fx);
        watch.Stop();
        if (cols.Count > 0)
            Debug.Log(string.Format(ci, "[SIFSHOW] coloring: {0} tracks, {1} read in {2:F1} ms:{3}", cols.Count, cols.Count(k => k.ok), watch.Elapsed.TotalMilliseconds,
                string.Join("", cols.Select(k => " " + (k.name ?? k.track.name) + (k.ok ? string.Format(ci, " (palette {0}x{1}, {2} slots, ids {3}, {4} vertices{5})", k.w, k.h, k.slots, k.ids.Length, k.verts, k.auto ? ", auto play" : "") : " (" + k.why + ")") + ";").ToArray())));
        int penTurn = 0;
        for (int i = 0; i < sec.Count; i++)
        {
            double t = sec[i];
            Color c, cc; string src, csrc; int idx = -1, cidx;
            bool hasAmb = At(amb, t, MinClip, out c);
            bool darkAmb = hasAmb && Mathf.Max(c.r, Mathf.Max(c.g, c.b)) < DarkMax && c.a >= DarkA;
            Vector3 unused;
            // R2b: a stage ambient with no colour (white / grey, not dark) or none: the coloring tracks' dominant colour, if any
            if ((!hasAmb || (!darkAmb && !Unit(new Vector3(c.r, c.g, c.b), out unused))) && ColoringAt(cols, t, secEnd(i), table, nTab, out cc, out cidx, out csrc))
            { c = cc; idx = cidx; src = csrc; }
            else if (hasAmb) src = "ambient";
            else if (At(emis, t, 0, out c)) src = "emissive";
            else if (At(disp.Where(d => d.hasC).ToList(), t, 0, out c)) src = "display";
            else if (PenColour(penl, penIx, penCols, t, penTurn, out c)) { src = "penlight"; penTurn++; }
            else { c = Color.white; src = "white"; }
            secCol[i] = c; secSrc[i] = src; secIdx[i] = idx >= 0 ? idx : Nearest(table, nTab, c);
            dark[i] = src == "ambient" && darkAmb;
        }

        // ---- the stage's vocabulary (show.json rows)
        var byGroup = new Dictionary<int, List<RowRec>>();
        var gates = new SortedDictionary<int, List<RowRec>>();
        foreach (var r in rows.gimmicks)
        {
            if (r.group >= 0) { if (!byGroup.ContainsKey(r.group)) byGroup[r.group] = new List<RowRec>(); byGroup[r.group].Add(r); }
            else if (r.gate2 >= 0 && r.gate2 < 7) { if (!gates.ContainsKey(r.gate2)) gates[r.gate2] = new List<RowRec>(); gates[r.gate2].Add(r); }
        }
        Func<int, bool> has = g => byGroup.ContainsKey(g);
        Func<int, int, bool> hasType = (g, ty) => has(g) && byGroup[g].Any(r => r.type == ty);
        Func<int, bool> allFx = g => has(g) && byGroup[g].All(r => r.type == 4);
        var lightG = Enumerable.Range(0, 7).Where(has).ToList();                                   // 0xC9 payload[0] = group
        var baseG = Enumerable.Range(12, 5).Where(g => has(g) && !allFx(g)).ToList();               // 0xCF payload[0] = group - 0xb
        var spotG = Enumerable.Range(0x19, 4).Where(g => hasType(g, 3)).ToList();                  // 0xD4 payload[0] 0
        var accentG = Enumerable.Range(0x1d, 4).Where(g => hasType(g, 3)).ToList();                // 0xD4 payload[0] 1
        var laserG = Enumerable.Range(0x11, 8).Where(g => hasType(g, 2)).ToList();                 // 0xD2
        var heads = has(11) ? byGroup[11].Where(r => r.type == 6 && r.head > 0).Select(r => r.head).Distinct().OrderBy(h => h).ToList() : new List<int>();
        var fxG = new List<int>();                                                                  // effect channels, in this order
        foreach (var g in new[] { 12, 13, 14, 15, 16, 8, 10, 0x21 }) if (allFx(g)) fxG.Add(g);
        for (int g = 0x2d; g <= 0x37; g++) if (allFx(g)) fxG.Add(g);
        var gLight = gates.Where(kv => !kv.Value.Any(r => r.type == 2) && !kv.Value.All(r => r.type == 4)).Select(kv => kv.Key).ToList();
        var gLaser = gates.Where(kv => kv.Value.Any(r => r.type == 2)).Select(kv => kv.Key).ToList();
        var gFx = gates.Where(kv => kv.Value.All(r => r.type == 4)).Select(kv => kv.Key).ToList();

        // ---- records
        var ev = new List<KeyValuePair<int, ArcStageShow.GimmickEvent>>();   // (priority within a time, event)
        var count = new Dictionary<string, int>();
        Action<string, double, double, int, byte[], int> add = (what, t0, t1, type, p, prio) =>
        {
            if (t1 - t0 <= 0 || t0 >= end) return;
            var e = new ArcStageShow.GimmickEvent { time = t0, duration = (float)(Math.Min(t1, end) - t0), type = type, slot = type == 299 || type == MarkType ? -1 : ArcStageShow.Slot(type, p), args = p, track = 1 };
            ev.Add(new KeyValuePair<int, ArcStageShow.GimmickEvent>(prio, e));
            count[what] = (count.ContainsKey(what) ? count[what] : 0) + 1;
        };

        for (int i = 0; i < sec.Count; i++)
        {
            add("colour", sec[i], secEnd(i), MarkType, new[] { (byte)secIdx[i] }, 0);
            if (dark[i]) continue;   // a dark SIFAS stage: no light, light gate or section spot starts (the arcade rows are off until a record)
            // R1 lights: every light group, code 1, its subs in turn (FUN_14013fc80: a row with a sub other than payload[1] stays off)
            foreach (var g in lightG)
            {
                var subs = byGroup[g].Where(r => r.sub != 0).Select(r => r.sub).Distinct().OrderBy(x => x).ToList();
                int sub = subs.Count > 0 ? subs[i % subs.Count] : 0;
                add("light", sec[i], secEnd(i), 0xC9, Light(g, sub, 1), 1);
            }
            if (gLight.Count > 0) add("gate", sec[i], secEnd(i), 299, Gate(gLight[i % gLight.Count]), 1);
            // R3 moving spots: spot group k when SIFAS light-rig track k (in turn) plays a clip at the section's start (+0.5 s), every
            // spot group when the MV has no light-rig track
            for (int k = 0; k < spotG.Count; k++)
                if (rigs.Count == 0 || rigs[k % rigs.Count].Any(c => c.s <= sec[i] + 0.5 && c.e > sec[i]))
                    add("spot", sec[i], secEnd(i), 0xD4, Spot(spotG[k], 1), 1);
        }
        // R2 base: from the first penlight clip (the audience comes on) to the end
        double baseFrom = penl.Count > 0 ? penl.Min(p => p.s) : 0;
        for (int i = 0; i < sec.Count && dark[i]; i++) baseFrom = Math.Max(baseFrom, secEnd(i));   // not in the dark opening
        foreach (var g in baseG) add("base", baseFrom, end, 0xCF, new byte[] { (byte)(g - 0xb), 0, 0, 0 }, 1);
        // R4 lasers: each control particle clip, the laser groups (or laser gates) in turn
        int n = 0;
        foreach (var c in particle)
        {
            if (c.e - c.s < MinClip) continue;
            if (laserG.Count > 0) add("laser", c.s, c.e, 0xD2, Laser(laserG[n % laserG.Count], 1), 2);
            if (gLaser.Count > 0) add("gate", c.s, c.e, 299, Gate(gLaser[n % gLaser.Count]), 2);
            n++;
        }
        // R5 accents (white, code 0): SIFAS flash-all clips (status 2) and the short stage ambient clips
        if (accentG.Count > 0)
        {
            foreach (var c in flash) if (c.status == 2) foreach (var g in accentG) add("accent", c.s, c.e, 0xD4, Spot(g, 0), 3);
            foreach (var c in amb) if (c.e - c.s < MinClip) foreach (var g in accentG) add("accent", c.s, c.e, 0xD4, Spot(g, 0), 3);
        }
        // R6 monitors: each main display clip, head = the clip's material index over the stage's monitor heads
        if (heads.Count > 0)
            foreach (var c in disp) add("monitor", c.s, c.e, 0xD0, new byte[] { 0, 0, 0, 0, (byte)heads[Math.Max(0, c.mat) % heads.Count], 0, 0, 0 }, 2);
        // R7 effects: each long control particle clip, the effect rows (or effect gates) in turn
        n = 0;
        foreach (var c in particle)
        {
            if (c.e - c.s < LongParticle) continue;
            if (fxG.Count > 0) add("effect", c.s, c.e, Fx(fxG[n % fxG.Count], byGroup), FxPay(fxG[n % fxG.Count], byGroup), 2);
            if (gFx.Count > 0) add("gate", c.s, c.e, 299, Gate(gFx[n % gFx.Count]), 2);
            n++;
        }

        var mine = ev.Select((kv, i) => new { kv, i }).OrderBy(x => x.kv.Value.time).ThenBy(x => x.kv.Key).ThenBy(x => x.i).Select(x => x.kv.Value).ToList();
        Inject(show, mine, kind);

        Debug.Log(string.Format(ci, "[SIFSHOW] live {0} on {1} (kind {2}): {3} SIFAS stage tracks (ambient {4}, emissive {5}, main display {6}, flash {7}, particles {8}, light rigs {9}, penlights {10}); {11} sections; vocabulary lights [{12}] base [{13}] spots [{14}] accents [{15}] lasers [{16}] monitor heads {17} effects [{18}] gates light [{19}] laser [{20}] effect [{21}]; records {22}",
            liveId, stage, kind, nTracks, amb.Count, emis.Count, disp.Count, flash.Count, particle.Count, rigs.Count, penl.Count, sec.Count,
            J(lightG), J(baseG), J(spotG), J(accentG), J(laserG), heads.Count, J(fxG), J(gLight), J(gLaser), J(gFx),
            string.Join(" ", count.OrderBy(kv => kv.Key).Select(kv => kv.Key + " " + kv.Value).ToArray())));
        var sb = new System.Text.StringBuilder("[SIFSHOW] sections:");
        for (int i = 0; i < sec.Count; i++)
            sb.Append(string.Format(ci, " {0:F2} {1}({2:F2},{3:F2},{4:F2},{5:F2})->{6}{7};", sec[i], secSrc[i], secCol[i].r, secCol[i].g, secCol[i].b, secCol[i].a, secIdx[i], dark[i] ? " dark" : ""));
        Debug.Log(sb.ToString());
        if (Log)
            foreach (var e in mine)
                Debug.Log(string.Format(ci, "[SIFSHOW] rec t {0:F3} dur {1:F3} type {2:X} slot {3} pay {4}", e.time, e.duration, e.type, e.slot, string.Join(",", e.args.Select(b => b.ToString()).ToArray())));
    }

    static string J(List<int> l) { return string.Join(" ", l.Select(x => x.ToString()).ToArray()); }
    static void Sort(List<Span> l) { l.Sort((a, b) => a.s.CompareTo(b.s)); }

    // non-group tracks under a category group (an AnimationTrack's override children are not walked)
    static IEnumerable<TrackAsset> Leaves(TrackAsset t)
    {
        if (!(t is GroupTrack)) { yield return t; yield break; }
        foreach (var c in t.GetChildTracks()) foreach (var x in Leaves(c)) yield return x;
    }

    // LiveEffects.CalcColor (CalculateMemberColor 0x2F6A270): type 1 / 2 = the clip colour x the member's colour at that position
    static Color Col(LiveEffects fx, int type, Color c, int pos) { return fx != null ? fx.CalcColor(type, c, pos) : c; }

    // the colour of the clip that starts the section: the latest start up to t + 0.5 s among the clips still running at t
    static bool At(List<Span> l, double t, double minLen, out Color c)
    {
        c = Color.white; Span best = null;
        foreach (var s in l) if (s.hasC && s.s <= t + 0.5 && s.e > t && s.e - s.s >= minLen && (best == null || s.s >= best.s)) best = s;
        if (best == null) return false;
        c = best.c; return true;
    }

    // ---- R2b: the colour of the stage's coloring tracks (LiveColoringClip on a LiveCoreStageColoring: LEDs, light bars, beams)
    // How the game draws it (shader AS/Coloring/Transparent, the only shader of the 988 coloring materials of the 110 _03 MVs; its
    // GLCore vertex program, converted in Assets/ShadersD3DInc/AS_Coloring_Transparent/v_04ac5ea3a737.hlsl):
    //   id = floor((uv1.x * _ColorIdTex_ST.x + _ColorIdTex_ST.z) * 256)        the vertex's colour id
    //   u  = (id * 0.99609375 + _Shift + 0.5) / 256                            the palette column (+ the clip's shift)
    //   v  = -_Speed * _SelfTime   (_AUTO_PLAY_ON: -_Speed * _Time.y)          the palette row scrolls with the clip's local time
    // fragment: palette(u, v) * _TintColor * _MainTex (* vertex colour): the palettes are 256 wide, 2-256 rows, wrap Repeat, bilinear
    // (census of the bundles, tools/sifshow/coloring.py). _SelfTime = the clip's local time, _Shift / _Speed / _TintColor the clip's
    // (LivePropColoringMixer.Process 0x20F1950 -> LiveCoreStageColoring.Apply* 0x2F715D0.., PortProps.cs / LiveEffects.cs).
    // The palette's member slots are filled as the player does (LiveEffects.PalettePixels).
    // OUR DESIGN: the section takes the emission-table entry that is brightest-dominant over the section: every (colour id, time)
    // sample of every coloring clip in the section votes for the table entry nearest to its colour (palette x tint; white / grey
    // -> 0) with weight = the id's share of the track's vertices x the colour's brightness (max channel) x the clip's share of
    // the section; the entry with the most weight wins. White winning (or no light) gives no coloring colour.
    class ColTrack
    {
        public TrackAsset track; public readonly List<TimelineClip> clips = new List<TimelineClip>();
        public bool ok, auto; public string name, why;
        public Color[] pal; public int w, h, slots, verts;
        public int[] ids; public float[] idW;   // the colour ids the track's meshes use and each one's share of their vertices
        public readonly Dictionary<string, float[]> votes = new Dictionary<string, float[]>();   // per (shift, tint): [bin][index] weight, then colour
    }
    const int BinsPerRow = 4;   // the palette's v sampled at quarter-texel steps
    const double ColStep = 1.0 / 60;   // time step of the row phase (one frame at 60 fps)

    static void ReadColoring(PlayableDirector director, ColTrack k, LiveEffects fx)
    {
        try
        {
            var b = director.GetGenericBinding(k.track);
            var go = b is GameObject ? (GameObject)b : b is Component ? ((Component)b).gameObject : null;
            if (go == null) { k.why = "no binding"; return; }
            k.name = go.name;
            var cc = go.GetComponentInChildren<LLAS.Scene.Live.Components.LiveCoreStageColoring>(true);
            var mat = cc != null ? cc.material : null;
            if (mat == null) { k.why = "no LiveCoreStageColoring material"; return; }
            Texture src = cc.paletteTexture != null ? (Texture)cc.paletteTexture : mat.HasProperty("_PaletteTex") ? mat.GetTexture("_PaletteTex") : null;
            if (src == null) { k.why = "no palette"; return; }
            if (fx == null) { k.why = "no LiveEffects (member slots)"; return; }
            int slots; k.pal = fx.PalettePixels(src, out slots); k.w = src.width; k.h = src.height; k.slots = slots;
            k.auto = mat.IsKeywordEnabled("_AUTO_PLAY_ON");
            Vector2 sc = mat.HasProperty("_ColorIdTex") ? mat.GetTextureScale("_ColorIdTex") : Vector2.one;
            Vector2 of = mat.HasProperty("_ColorIdTex") ? mat.GetTextureOffset("_ColorIdTex") : Vector2.zero;
            // the meshes drawn with the material: under the stage effect root (MainStage/Effect, or the prefab's root)
            var root = go.transform;
            while (root.parent != null && root.parent.name != "MainStage") root = root.parent;
            var hist = new Dictionary<int, int>(); string err = null;
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
            {
                if (!r.sharedMaterials.Contains(mat)) continue;
                Mesh m = r is SkinnedMeshRenderer ? ((SkinnedMeshRenderer)r).sharedMesh : r.GetComponent<MeshFilter>() != null ? r.GetComponent<MeshFilter>().sharedMesh : null;
                if (m == null) continue;
                var xs = Uv1X(m, out err);
                if (xs == null) continue;
                foreach (var x in xs) { int id = Mathf.FloorToInt((x * sc.x + of.x) * 256f); int n; hist.TryGetValue(id, out n); hist[id] = n + 1; }
            }
            if (hist.Count == 0) { k.why = "no colour ids" + (err != null ? " (" + err + ")" : ""); return; }
            k.verts = hist.Values.Sum();
            k.ids = hist.Keys.OrderBy(x => x).ToArray();
            k.idW = k.ids.Select(x => hist[x] / (float)k.verts).ToArray();
            k.ok = true;
        }
        catch (Exception e) { k.why = e.GetType().Name + ": " + e.Message; }
    }

    // uv1.x of every vertex; a mesh from a bundle is not CPU-readable: its GPU vertex buffer is read back
    static float[] Uv1X(Mesh m, out string err)
    {
        err = null;
        var at = UnityEngine.Rendering.VertexAttribute.TexCoord1;
        if (!m.HasVertexAttribute(at)) { err = m.name + " has no uv1"; return null; }
        int n = m.vertexCount;
        if (m.isReadable) { var l = new List<Vector2>(); m.GetUVs(1, l); return l.Select(v => v.x).ToArray(); }
        int s = m.GetVertexAttributeStream(at), off = m.GetVertexAttributeOffset(at), stride = m.GetVertexBufferStride(s);
        var fmt = m.GetVertexAttributeFormat(at);
        using (var gb = m.GetVertexBuffer(s))
        {
            if (gb == null) { err = m.name + ": no vertex buffer"; return null; }
            var bytes = new byte[gb.count * gb.stride];
            gb.GetData(bytes);
            var xs = new float[n];
            for (int i = 0; i < n; i++)
            {
                int p = i * stride + off;
                if (p + 4 > bytes.Length) { err = m.name + ": short vertex buffer"; return null; }
                switch (fmt)
                {
                    case UnityEngine.Rendering.VertexAttributeFormat.Float32: xs[i] = BitConverter.ToSingle(bytes, p); break;
                    case UnityEngine.Rendering.VertexAttributeFormat.Float16: xs[i] = Mathf.HalfToFloat(BitConverter.ToUInt16(bytes, p)); break;
                    case UnityEngine.Rendering.VertexAttributeFormat.UNorm16: xs[i] = BitConverter.ToUInt16(bytes, p) / 65535f; break;
                    case UnityEngine.Rendering.VertexAttributeFormat.UNorm8: xs[i] = bytes[p] / 255f; break;
                    default: err = m.name + ": uv1 format " + fmt; return null;
                }
            }
            return xs;
        }
    }

    // the palette as the shader samples it (bilinear, wrap Repeat) at texel coordinates (x, y) = (u * w - 0.5, v * h - 0.5)
    static Color Sample(ColTrack k, double x, double y)
    {
        int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
        float fx = (float)(x - x0), fy = (float)(y - y0);
        Func<int, int, Color> px = (a, b) => k.pal[(((b % k.h) + k.h) % k.h) * k.w + (((a % k.w) + k.w) % k.w)];
        return Color.Lerp(Color.Lerp(px(x0, y0), px(x0 + 1, y0), fx), Color.Lerp(px(x0, y0 + 1), px(x0 + 1, y0 + 1), fx), fy);
    }

    // per v bin (BinsPerRow per palette row): the weight of each emission-table entry and the weighted colour sums
    static float[] Votes(ColTrack k, LiveColoringClip a, float[] tab, int nTab)
    {
        var key = a.shift + "|" + a.tintColor.ToString("F4");
        float[] v;
        if (k.votes.TryGetValue(key, out v)) return v;
        int nb = k.h * BinsPerRow, stride = nTab * 4;
        v = new float[nb * stride];
        for (int bin = 0; bin < nb; bin++)
        {
            double y = (bin + 0.5) / nb * k.h - 0.5;
            for (int j = 0; j < k.ids.Length; j++)
            {
                double x = (k.ids[j] * 0.99609375 + a.shift + 0.5) / 256.0 * k.w - 0.5;
                var c = Sample(k, x, y) * a.tintColor;
                float br = Mathf.Max(c.r, Mathf.Max(c.g, c.b));
                if (br <= 0) continue;
                int idx = Nearest(tab, nTab, c);
                float wt = k.idW[j] * br; int o = bin * stride + idx * 4;
                v[o] += wt; v[o + 1] += wt * c.r; v[o + 2] += wt * c.g; v[o + 3] += wt * c.b;
            }
        }
        k.votes[key] = v;
        return v;
    }

    static bool ColoringAt(List<ColTrack> cols, double t0, double t1, float[] tab, int nTab, out Color c, out int idx, out string src)
    {
        c = Color.white; idx = 0; src = null;
        if (tab == null || nTab == 0 || t1 <= t0) return false;
        var tot = new float[nTab * 4];
        var byTrack = new Dictionary<string, float[]>();
        foreach (var k in cols)
        {
            if (!k.ok) continue;
            foreach (var clip in k.clips)
            {
                double a = Math.Max(t0, clip.start), b = Math.Min(t1, clip.end);
                if (b <= a) continue;
                var asset = (LiveColoringClip)clip.asset;
                var v = Votes(k, asset, tab, nTab);
                int nb = k.h * BinsPerRow, stride = nTab * 4;
                // the share of the clip's frames in each v bin (auto play: _Time.y has no phase tied to the song, every bin alike)
                var hits = new float[nb];
                int ns = Math.Max(1, (int)Math.Ceiling((b - a) / ColStep));
                for (int s = 0; s < ns; s++)
                {
                    double vv = k.auto ? (s + 0.5) / ns : -asset.speed * clip.ToLocalTime(a + (s + 0.5) * (b - a) / ns);
                    double f = vv - Math.Floor(vv);
                    hits[Math.Min(nb - 1, (int)(f * nb))] += 1f / ns;
                }
                float share = (float)((b - a) / (t1 - t0));
                float[] tr; var nm = k.name ?? k.track.name;
                if (!byTrack.TryGetValue(nm, out tr)) byTrack[nm] = tr = new float[nTab];
                for (int bin = 0; bin < nb; bin++)
                {
                    if (hits[bin] == 0) continue;
                    float hw = hits[bin] * share;
                    for (int q = 0; q < stride; q++) tot[q] += hw * v[bin * stride + q];
                    for (int q = 0; q < nTab; q++) tr[q] += hw * v[bin * stride + q * 4];
                }
            }
        }
        float sum = 0, best = 0; idx = 0;
        for (int q = 0; q < nTab; q++) { sum += tot[q * 4]; if (tot[q * 4] > best) { best = tot[q * 4]; idx = q; } }
        if (sum <= 0 || idx == 0) return false;   // no coloring light, or white / grey dominates
        c = new Color(tot[idx * 4 + 1] / best, tot[idx * 4 + 2] / best, tot[idx * 4 + 3] / best, 1);
        int win = idx; var top = byTrack.OrderByDescending(kv => kv.Value[win]).First().Key;
        src = string.Format(CultureInfo.InvariantCulture, "coloring[{0} {1:F2}]", top.Replace(" ", "_"), best / sum);
        return true;
    }

    // no stage colour: the member colours of the penlight clip running at t (else the first clip), in turn per such section
    static bool PenColour(List<Span> penl, List<int> order, List<List<Color>> cols, double t, int turn, out Color c)
    {
        c = Color.white;
        if (order.Count == 0) return false;
        int k = order[0];
        foreach (var i in order) if (penl[i].s <= t + 0.5 && penl[i].e > t) k = i;
        var l = cols[k];
        if (l.Count == 0) return false;
        c = l[turn % l.Count]; return true;
    }

    // nearest entry of the stage's emission table (s_imageColorEmission, show.json "emission") by the colours' hue: both scaled
    // to max 1; colours with saturation below WhiteSat -> index 0 (white)
    static int Nearest(float[] tab, int n, Color c)
    {
        Vector3 v; if (!Unit(new Vector3(c.r, c.g, c.b), out v)) return 0;
        int best = 0; float bd = float.MaxValue;
        for (int i = 0; i < n; i++)
        {
            Vector3 u; if (!Unit(new Vector3(tab[i * 4], tab[i * 4 + 1], tab[i * 4 + 2]), out u)) continue;
            float d = (u - v).sqrMagnitude;
            if (d < bd) { bd = d; best = i; }
        }
        return best;
    }
    static bool Unit(Vector3 x, out Vector3 u)
    {
        float mx = Mathf.Max(x.x, Mathf.Max(x.y, x.z)), mn = Mathf.Min(x.x, Mathf.Min(x.y, x.z));
        u = Vector3.zero;
        if (mx <= 1e-4f || (mx - mn) / mx < WhiteSat) return false;
        u = x / mx; return true;
    }

    // ---- record payloads (fields as the port's traversers read them, ArcStageShow.Filter / ArcStageLasers.OnStart; the constant
    // fields are the most common values of the arcade songs' records of that type, CENSUS.md "Arcade records")
    static readonly byte[] One = BitConverter.GetBytes(1f);   // speed 1.0 (00 00 80 3f)
    // 0xC9 (FUN_14013fc80): [0] group, [1] sub, [2] colour code, [4..7] speed
    static byte[] Light(int g, int sub, int code) { return new byte[] { (byte)g, (byte)sub, (byte)code, 0, One[0], One[1], One[2], One[3] }; }
    // 0xD4 (FUN_1401402b0): [0] / [1] slot, [2] sub motion 0, [4..7] speed, [8] blink mode 0, [9] beat 0, [12..15] period 0, [16] fade in
    // -1 (0), [17] fade out -1 (8 frames), [18] pattern 1 (every head the code at [19]), [19] code
    static byte[] Spot(int g, int code)
    {
        var p = new byte[32]; int s = g - 0x19; p[0] = (byte)(s / 4); p[1] = (byte)(s % 4);
        Array.Copy(One, 0, p, 4, 4); p[16] = 0xff; p[17] = 0xff; p[18] = 1; p[19] = (byte)code; return p;
    }
    // 0xD2 (FUN_14013ff90, ArcStageLasers.OnStart): [0] / [1] slot, [2] sub motion 0, [4..7] speed, [8..11] laser record 0,
    // [12..15] blink -1 (the record's), [16] pattern 1 (every beam the code at [17]), [17] code
    static byte[] Laser(int g, int code)
    {
        var p = new byte[28]; int s = g - 0x11; p[0] = (byte)(s / 4); p[1] = (byte)(s % 4);
        Array.Copy(One, 0, p, 4, 4); p[12] = p[13] = p[14] = p[15] = 0xff; p[16] = 1; p[17] = (byte)code; return p;
    }
    // record 299 (FUN_14013f6e0): int 0 = the gate value
    static byte[] Gate(int v) { return new byte[] { (byte)v, 0, 0, 0 }; }
    // effect rows: 0xCF [0] = group - 0xb; 0xCB [4] head, [5] code; 0xCC [4] = group - 0x2c, [5] code; 0xCD / 0xCE [4] code
    // (payload int 0 = 0 keeps the row's effect id)
    static int Fx(int g, Dictionary<int, List<RowRec>> by)
    {
        if (g >= 12 && g <= 16) return 0xCF;
        if (g == 8) return 0xCB;
        if (g == 10) return 0xCD;
        if (g == 0x21) return 0xCE;
        return 0xCC;
    }
    static byte[] FxPay(int g, Dictionary<int, List<RowRec>> by)
    {
        if (g >= 12 && g <= 16) return new byte[] { (byte)(g - 0xb), 0, 0, 0 };
        if (g == 8) return new byte[] { 0, 0, 0, 0, (byte)by[g][0].head, 0, 0, 0 };
        if (g == 10 || g == 0x21) return new byte[] { 0, 0, 0, 0, 0, 0, 0, 0 };
        return new byte[] { 0, 0, 0, 0, (byte)(g - 0x2c), 0, 0, 0 };
    }

    // ---- into ArcStageShow (its public API since 68088ff: SetGroupType, AddCues, SetPartner; OnDestroy clears Dispatched)
    static void Inject(ArcStageShow show, List<ArcStageShow.GimmickEvent> mine, int kind)
    {
        show.SetGroupType(kind);   // 0 = muse
        show.AddCues(mine);
        // section colour changes: the marker record (MarkType, ignored by Dispatch) sets the colour code 1 index from then on
        ArcStageShow.Dispatched += e => { if (e.type == MarkType && e.args != null && e.args.Length > 0) show.SetPartner(e.args[0]); };
    }
}
