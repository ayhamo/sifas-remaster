using System.Collections.Generic;
using System.IO;
using UnityEngine;

// Arcade stage monitor movie / logo (ll3::movie; notes/arcade_coverage/st006/NOTES.md "Monitor movie", data
// notes/arcade_stage/tools/arc_monitor_export.py -> <ArcadeStages>/_monitor). Not the StageMonitor gimmick rows (ArcStageScreens).
// - 1407c0 (live load): the song's movie movie/monitor_%03d.usm, number = s_music_datas +0xa0 of the song; with the suffix
//   _%c, c = 'a' + byte +0x1f of the stage's s_stage_datas row, when that byte is not 0 (stage 6 only: _b, the 16:1 band).
// - 1409d0 (stage loaded): every stage material whose name starts with "monitor_" keeps its own texture and gEmissionColor.
// - Timeline records (12a8f0 -> event 7, 141220 / 14135c -> 140d30): 114 sub 0 (payload s16 +0 == 0) sets the mode = payload
//   s16 +2: 0 own texture and gEmissionColor, 1 the global texture bbba60 +0xf8 (not ported, warned), 2 the movie texture
//   and the own gEmissionColor, 3..9 the logo monitor_logo_%02d[_%c] (mode - 3) of ui/ui_monitor.pac with gEmissionColor 0
//   (b73320, .bss, never written). 114 sub 1 applies only while AppealTimeController +8 == 4 and sub 0 only otherwise (no
//   stock record has sub 1: not ported, warned). 115 (sub 2) fades the materials' record +0x58 to (value - 1) / 99 (1410b0;
//   every stock record has 100: not ported, warned for other values).
// Phase (stghook mode 13, notes/arcade_coverage/night_f/NOTES.md; hooked on 20001, 430001, 1020001, 1330001): the movie is
// opened at the live load and started (MoviePlayerSofdec 1f8900, state 4) by 1409d0 on event 9, the live start, when the live
// clock reads s_music_datas +0x7c / 1000 - tick0 x 1000 ms (-5549 on 20001, -2735 on 430001); Sofdec then plays it looping on
// the clock (CriManaFrameInfo frame_no 29.98 per clock second; the files are MPEG-1 at 30 fps, 150 or 600 frames). Frame k at
// song time t = floor((t - start) x fps) mod frames, start = ClockTime(+0x7c / 1000 - tick0 x 1000) - 1 / 60 s (the movie runs
// one 60 fps frame ahead of that clock value, measured over whole songs).
// Records: the frame-0 records play at the live start (event 7 right after event 9, before the clock runs); 14135c maps a value
// of 3..9 to mode 3 with the logo index value - 3 at monitor +0xd8, and 140d30 rebinds only when the mode (+0xd4) changes, so a
// logo index set while mode 3 is shown takes effect at the next switch into mode 3. A song with no record keeps the own texture.
public class ArcStageMovie : MonoBehaviour
{
    [System.Serializable] class JStage { public int id, v; }
    [System.Serializable] class JSong { public int music, movie; public double start; public int[] recs; }
    [System.Serializable] class JMovie { public string name, dir; public int frames, fps; }
    [System.Serializable] class JFile { public int v; public JStage[] stages; public JSong[] songs; public JMovie[] movies; public string[] logos; }
    class Rec { public double t; public int type, sub, val; }

    readonly List<Rec> recs = new List<Rec>();
    readonly List<KeyValuePair<Material, Vector4>> mats = new List<KeyValuePair<Material, Vector4>>();   // (material, own gEmissionColor)
    readonly Dictionary<Material, Texture> own = new Dictionary<Material, Texture>();
    readonly Dictionary<int, Texture2D> logos = new Dictionary<int, Texture2D>();
    readonly List<Object> made = new List<Object>();
    byte[][] frames; int fps = 30; double start; Texture2D movieTex; int movieFrame = -1;
    string movieName, suffix, folder;
    int shownMode = int.MinValue;
    static readonly int idTex = Shader.PropertyToID("_MainTex"), idEmis = Shader.PropertyToID("_Emis");

    // ArcStageModel.Build after the show: rends = (material name, renderer) of the stage meshes
    public static void Attach(GameObject host, string dir, List<KeyValuePair<string, Renderer>> rends)
    {
        var show = ArcStageShow.Current;
        if (show == null || show.Synthetic) return;   // no arcade cue file: no arcade song, no movie number and no records
        var root = Path.Combine(ArcStageModel.StagesRoot, "_monitor");
        var f = Path.Combine(root, "monitors.json");
        var found = new List<Material>();
        foreach (var kv in rends)
        {
            if (kv.Value == null) continue;
            var m = kv.Value.sharedMaterial;
            if (m != null && m.name.StartsWith("monitor_", System.StringComparison.Ordinal) && !found.Contains(m)) found.Add(m);
        }
        if (found.Count == 0) return;
        if (!File.Exists(f)) { Debug.Log("[ARCSTAGE] monitor movie off (no " + f + ", arc_monitor_export.py), " + found.Count + " monitor_ materials keep their texture"); return; }
        var j = JsonUtility.FromJson<JFile>(File.ReadAllText(f));
        JSong song = null;
        if (j.songs != null) foreach (var s in j.songs) if (s.music == show.Music) song = s;
        if (song == null) { Debug.Log("[ARCSTAGE] monitor movie off, music " + show.Music + " not in " + f); return; }
        var link = ArcStageModel.Link(dir);
        int sid = link != null ? link.Sid(show.Group) : -1, variant = 0;
        if (j.stages != null) foreach (var s in j.stages) if (s.id == sid) variant = s.v;
        var c = host.AddComponent<ArcStageMovie>();
        c.folder = root;
        c.suffix = variant != 0 ? "_" + (char)('a' + variant) : "";
        foreach (var m in found)
        {
            c.mats.Add(new KeyValuePair<Material, Vector4>(m, m.GetVector(idEmis)));
            c.own[m] = m.GetTexture(idTex);
        }
        // the live start (event 9): the movie starts, and the frame-0 records play (event 7 follows event 9 at once)
        if (j.v < 2) WarnOnce("monitors.json v" + j.v + " has no live start or frame rate (re-export with arc_monitor_export.py): movie phase from the song start");
        // hooked: the movie time leads that clock value by one 60 fps frame (median clock - frame_no / 30 at the frame changes:
        // -5566 vs -5549 on 20001, -2754 vs -2735 on 430001, steady over the whole song)
        c.start = j.v >= 2 ? show.ClockTime(song.start * 1000.0 - show.Tick0 * 1000.0) - 1.0 / 60.0 : 0.0;
        for (int i = 0; song.recs != null && i + 3 < song.recs.Length; i += 4)
            c.recs.Add(new Rec { t = song.recs[i] == 0 ? double.NegativeInfinity : show.RecordTime(song.recs[i]), type = song.recs[i + 1], sub = song.recs[i + 2], val = song.recs[i + 3] });
        // movie/monitor_%03d[_%c].usm (1407c0)
        c.movieName = string.Format("monitor_{0:D3}{1}", song.movie, c.suffix);
        JMovie mv = null;
        if (j.movies != null) foreach (var x in j.movies) if (x.name == c.movieName) mv = x;
        if (mv != null)
        {
            var md = Path.Combine(root, mv.dir);
            c.frames = new byte[mv.frames][];
            for (int k = 0; k < mv.frames; k++) { var p = Path.Combine(md, k.ToString("D3") + ".jpg"); c.frames[k] = File.Exists(p) ? File.ReadAllBytes(p) : null; }
            c.fps = j.v >= 2 && mv.fps > 0 ? mv.fps : 30;   // v1 files wrote 60 for every movie; all are MPEG-1 at 30 fps
        }
        var log = new System.Text.StringBuilder();
        foreach (var r in c.recs) log.Append(string.Format(System.Globalization.CultureInfo.InvariantCulture, " {0}@{1:F3}", r.type == 114 ? "mode" + r.val : "bright" + r.val, r.t));
        Debug.Log("[ARCSTAGE] monitor movie " + c.movieName + (mv != null ? " (" + mv.frames + " frames at " + c.fps + " fps)" : " (no such file)") + " starts at "
            + c.start.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + " s, stage id " + sid + " on " + found.Count + " materials, records" + log);
        foreach (var r in c.recs)
        {
            if (r.type == 114 && r.sub == 1) WarnOnce("monitor record 114 sub 1 (applies while AppealTimeController +8 == 4) not ported, skipped");
            if (r.type == 115 && r.val != 100) WarnOnce("monitor brightness record 115 value " + r.val + " (1410b0, material +0x58) not ported");
            if (r.type == 114 && r.sub == 0 && r.val == 1) WarnOnce("monitor mode 1 (the global texture bbba60 +0xf8) not ported, the previous texture stays");
        }
    }

    // what the monitor shows at song time t, from the sub-0 records 114 at or before t (14135c / 140d30): 0 own, 2 movie,
    // 3 + logo index (int.MinValue: none yet, the own texture). 14135c stores a value of 3..9 as the logo index (+0xd8) and calls
    // 140d30(3); 140d30 returns at once when the mode equals +0xd4 (0 at the start), so the logo index is read only on a switch.
    int ModeAt(double t) { double sw; return ModeAt(t, out sw); }
    // switched: the song time of the last 140d30 rebind at or before t (NaN: none yet)
    int ModeAt(double t, out double switched)
    {
        int mode = 0, logo = 0, shown = int.MinValue;
        switched = double.NaN;
        foreach (var r in recs)
        {
            if (r.t > t + 1e-9) break;
            if (r.type != 114 || r.sub != 0 || r.val == 1 || r.val > 9) continue;
            int m = r.val >= 3 ? 3 : r.val;
            if (r.val >= 3) logo = r.val - 3;
            if (m == mode) continue;
            mode = m;
            shown = m == 3 ? 3 + logo : m;
            switched = r.t;
        }
        return shown;
    }

    // st101 (the only stage whose "monitor_" materials are also StageMonitor row screens: monitor_001, monitor_001_floor,
    // monitor_004): 140d30, the row bind 263370 and the row restore 263450 (own texture, saved at the stage load) all write the
    // material's texture slot (2fa120), so the last write wins (stghook mode 13 on 1020001: restores at the load, binds / restores
    // at the row starts and stops). ArcStageScreens asks which texture the movie side last wrote and when.
    static readonly List<ArcStageMovie> all = new List<ArcStageMovie>();
    void Awake() { all.Add(this); }
    public static bool Holds(Material m, out Texture ownTex, out double switched)
    {
        foreach (var c in all)
            if (c != null && m != null && c.own.TryGetValue(m, out ownTex)) { c.ModeAt(ArcStageShow.Time, out switched); return true; }
        ownTex = null; switched = double.NaN;
        return false;
    }

    void LateUpdate()
    {
        double t = ArcStageShow.Time;
        int mode = ModeAt(t);
        if (mode == 2) ShowMovieFrame(t);
        if (mode == shownMode) return;
        shownMode = mode;
        Texture tex = null; bool emis0 = false;
        if (mode == 2) tex = movieTex;
        else if (mode >= 3) { tex = Logo(mode - 3); emis0 = true; }
        foreach (var kv in mats)
        {
            var m = kv.Key;
            if (m == null) continue;
            m.SetTexture(idTex, tex != null ? tex : own[m]);
            m.SetVector(idEmis, emis0 ? Vector4.zero : kv.Value);
        }
        Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[ARCSTAGE] monitor movie mode {0} at {1:F3} s ({2})", mode == int.MinValue ? "own" : mode.ToString(), t,
            mode == 2 ? movieName + (movieTex != null ? "" : " missing, own texture") : mode >= 3 ? "monitor_logo_" + (mode - 3).ToString("D2") + suffix + (tex != null ? "" : " missing, own texture") : "own texture"));
    }

    void ShowMovieFrame(double t)
    {
        if (frames == null || frames.Length == 0) return;
        // Sofdec's frame at the clock: floor((t - live start) x fps), looping; frame 0 before the live start (song time 1.65 s
        // on 430001, whose s_music_datas +0x7c is 1.5 s)
        int k = (int)(System.Math.Floor(System.Math.Max(0.0, t - start) * fps + 1e-6) % frames.Length);
        if (k == movieFrame || frames[k] == null) return;
        if (movieTex == null)
        {
            movieTex = new Texture2D(2, 2, TextureFormat.RGB24, false) { name = movieName, wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear };
            made.Add(movieTex);
            shownMode = int.MinValue + 1;   // bind the texture in this LateUpdate
        }
        movieTex.LoadImage(frames[k], false);
        movieFrame = k;
    }

    Texture2D Logo(int n)
    {
        if (logos.TryGetValue(n, out var t)) return t;
        var p = Path.Combine(folder, "monitor_logo_" + n.ToString("D2") + suffix + ".png");
        t = null;
        if (File.Exists(p))
        {
            t = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = Path.GetFileNameWithoutExtension(p) };
            if (t.LoadImage(File.ReadAllBytes(p), true)) { t.wrapMode = TextureWrapMode.Repeat; t.filterMode = FilterMode.Trilinear; made.Add(t); }
            else { Destroy(t); t = null; }
        }
        if (t == null) WarnOnce("monitor logo " + p + " missing");
        logos[n] = t;
        return t;
    }

    void OnDestroy()
    {
        all.Remove(this);
        foreach (var kv in mats) if (kv.Key != null) { kv.Key.SetTexture(idTex, own[kv.Key]); kv.Key.SetVector(idEmis, kv.Value); }
        foreach (var o in made) if (o != null) Destroy(o);
    }

    static readonly HashSet<string> warned = new HashSet<string>();
    static void WarnOnce(string s) { if (warned.Add(s)) Debug.LogWarning("[ARCSTAGE] " + s); }
}
