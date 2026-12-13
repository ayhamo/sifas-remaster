using System.Collections.Generic;
using System.IO;
using UnityEngine;

// Arcade stage monitors (switch -arcstage, ArcStageModel): the type-6 gimmicks (ll3::stage::StageMonitor, notes/arcade_stage/README.md
// "Monitors"). Each gimmick row draws its effect (bl::efx, ArcEfx offscreen path) into its own w x h target; while the row runs, that
// target replaces the colour map of every stage material whose name contains the row's +0x38 string (263370; st104: "monitor" of
// mesh ef_monitor_stage, "mt_psylium" of the Cyalume row); off restores the material's own texture (2632f0 / 263450). Per
// material the running row started last wins (each start rebinds: st013 90360, the capture shows gate 4's notes at 10 s over the
// gate-2 rows 12 / 13 started before them, gate 5's triangles from 17 s; rows of one dispatch start in row order).
// Run state: the show's controller (ArcStageShow.Running): 0xD0 records through MonitorGimmickTraverser FUN_14013fd60 (rows whose
// sub, row +0x10, is 0 or payload[4]), a group's 0xCA / 0xCF records (all rows), stopped by the next record of the group or at the
// end of the record's on-time. RowStarted (0xD0): payload int 0 > 0 replaces the row's effect id (not used by 1430, logged),
// payload[5] the colour code (+0x100; kept when 1 or 11..19 (group type 0) / 11..21, else 0; not with row +0x6a keep = 1).
// Colour: s_imageColorMonitorEffect[code]; code 1 = the partner girl (FUN_140255640 via ArcStageShow.ColourIndex, the show's
// partner); the other codes index the table as they are.
// The effects are created and started at stage load (257e50, 263100) and frozen while their row does not run: the row reset
// 2632f0 sets inst+0x50 bit 0x10 and root+0x1bc bit 4 (no update), the row start 2558b0 clears them (no restart; hook fx_5340:
// ef_180 and ef_184 empty at their first show, ef_180's particle ages unchanged across a hidden stretch). ArcEfx.StagePause.
// Rows no record of this song can start are not created.
public class ArcStageScreens : MonoBehaviour
{
    [System.Serializable] class JMon { public int row, grp, sub, ef, w, h; public string name, key; public string[] mats; }
    [System.Serializable] class JFx { public int v; public JMon[] monitors; }

    class Row { public JMon j; public int id, code; public bool on; public RenderTexture rt; }
    readonly List<Row> rows = new List<Row>();
    readonly Dictionary<string, List<Renderer>> screens = new Dictionary<string, List<Renderer>>();   // material key -> renderers
    readonly Dictionary<string, Row> shown = new Dictionary<string, Row>();
    Vector4[] colours = new Vector4[0];
    MaterialPropertyBlock mpb;
    ArcEfx host;
    bool first = true;

    public static void Attach(GameObject go, string dir, List<KeyValuePair<string, Renderer>> rends)
    {
        if (!ArcStageShow.On) { Debug.Log("[ARCSTAGE] monitors off (no show: show.json / cues file)"); return; }
        var f = Path.Combine(dir, "arcfx.json");
        if (!File.Exists(f)) { Debug.Log("[ARCSTAGE] no " + f + ": monitors off"); return; }
        var txt = File.ReadAllText(f);
        var js = JsonUtility.FromJson<JFx>(txt);
        var c = go.AddComponent<ArcStageScreens>();
        c.colours = ReadColours(txt, "monitorColors");
        c.host = ArcEfx.StageHost(go, Path.Combine(dir, "efx"));
        if (c.host == null || js.monitors == null) { Destroy(c); return; }
        var log = new System.Text.StringBuilder("[ARCSTAGE] monitors:");
        int k = 0, nev = 0, n299 = 0;
        foreach (var m in js.monitors)
        {
            int id = ArcStageShow.RowIdAt(m.row);
            bool may = ArcStageShow.StartsOnLoad(id);
            foreach (var e in ArcStageShow.Events)
                if (m.grp >= 0 && e.slot == m.grp && (e.type != 0xD0 || m.sub == 0 || m.sub == e.args[4])) { may = true; if (e.type == 0xD0) nev++; }
            // record 299 (StageController FUN_14013f6e0): every row with gate2 (row +8) == payload int 0 and no group starts through
            // FUN_1402605c0 -> FUN_1402558b0, whose type-6 branch starts the monitor (263100, unpause, bind 263370) as for a 0xD0
            // record (the mu's stages' monitors: st014 wall monitor, st017 mainmonitor / ninecolorfall)
            int g2 = m.grp < 0 ? ArcStageEffects.Gate2(id) ?? -1 : -1;
            if (g2 >= 0)
                foreach (var e in ArcStageShow.Events)
                    if (e.type == 299 && e.args != null && e.args.Length >= 4 && System.BitConverter.ToInt32(e.args, 0) == g2) { may = true; n299++; }
            if (id < 0 || !may) continue;   // never started in this song
            var r = new Row { j = m, id = id, code = ArcStageShow.RowCode(id) };
            r.rt = c.host.StageScreen(m.ef, m.w, m.h, c.Colour(r.code), ++k);
            if (r.rt == null) { log.Append(" row " + id + " ef_" + m.ef + " failed;"); continue; }
            c.host.StagePause(r.rt, true);
            c.rows.Add(r);
            if (!c.screens.ContainsKey(m.key)) c.screens[m.key] = new List<Renderer>();
            log.Append(" row " + id + " grp " + m.grp + " sub " + m.sub + " ef_" + m.ef + " " + m.w + "x" + m.h + ";");
        }
        int nm = 0;
        foreach (var kv in rends)
            foreach (var key in c.screens.Keys)
                if (!string.IsNullOrEmpty(key) && kv.Key.Contains(key) && kv.Value != null)
                {
                    c.screens[key].Add(kv.Value); nm++;
                    // st104's main screen: ef_monitor_stage (material monitor) is the full 10 x 5 face at z -14.9521 plus side
                    // panels at depth -15.8076; st_window_center is only a frame, its front strips at z -14.9421 (1 cm nearer)
                    // around the monitor's border (x +-5.00 .. 5.09, y 2.00 .. 7.09), its side strips at -15.7959 (night N
                    // 12-03, night_n/tools/coplanar.py: no coplanar overlap, the depth test decides, not the draw order). The
                    // capture's main screen and ours match at 91380 22 / 26 / 28 / 70 s (night_n sheets/st104_plane.png). Kept
                    // for exports without draw order (ArcStageOrder sets every list-0 queue per camera otherwise): the screen
                    // after the other opaque stage meshes.
                    var sm = kv.Value.sharedMaterial;
                    if (sm != null && sm.renderQueue == 2000) sm.renderQueue = 2001;
                    break;
                }
        log.Append(" on " + nm + " meshes, " + nev + " 0xD0 records, " + n299 + " record-299 starts");
        Debug.Log(log.ToString());
        if (c.rows.Count == 0) { Destroy(c.host); Destroy(c); return; }
        c.mpb = new MaterialPropertyBlock();
        ArcStageShow.RowStarted += c.OnStart;
        ArcStageShow.Stepped += c.OnStep;
        ArcStageShow.Restarted += c.OnRestart;
    }

    // JsonUtility reads no nested arrays: the colour table rows by hand ("monitorColors": [[r, g, b, a], ...])
    internal static Vector4[] ReadColours(string txt, string name)
    {
        var l = new List<Vector4>();
        int i = txt.IndexOf("\"" + name + "\"");
        if (i < 0) return l.ToArray();
        i = txt.IndexOf('[', i) + 1;
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        while (true)
        {
            int a = txt.IndexOf('[', i), e = txt.IndexOf(']', i);
            if (a < 0 || e < a) break;
            int b = txt.IndexOf(']', a);
            var p = txt.Substring(a + 1, b - a - 1).Split(',');
            var v = new float[4];
            for (int n = 0; n < 4 && n < p.Length; n++) v[n] = float.Parse(p[n].Trim(), ci);
            l.Add(new Vector4(v[0], v[1], v[2], v[3]));
            i = b + 1;
        }
        return l.ToArray();
    }

    Vector4 Colour(int code)
    {
        if (code == 1) code = ArcStageShow.ColourIndex(1);
        return code >= 0 && code < colours.Length ? colours[code] : (colours.Length > 0 ? colours[0] : Vector4.one);
    }

    // a row passed MonitorGimmickTraverser (FUN_14013fd60) and started
    void OnStart(int id, ArcStageShow.GimmickEvent e)
    {
        if (e.type != 0xD0) return;
        var p = e.args;
        foreach (var r in rows)
        {
            if (r.id != id) continue;
            int ef = p.Length >= 4 ? System.BitConverter.ToInt32(p, 0) : 0;
            if (ef > 0) WarnOnce("0xD0 record replaces the effect id with " + ef + " (not ported: the row keeps its own)");
            int code = p.Length > 5 ? p[5] : 0;
            if (!(code == 1 || (code > 10 && code <= (ArcStageShow.GroupType == 0 ? 0x13 : 0x15)))) code = 0;
            if (!ArcStageShow.Keep(id)) r.code = code;   // row +0x6a (gimmick +0x13a) = 1 keeps the colour
            host.StageColour(r.rt, Colour(r.code));
            Row cur; if (shown.TryGetValue(r.j.key, out cur) && cur == r) bindT[r.j.key] = e.time;   // a start binds again (263370)
        }
    }

    void OnRestart()
    {
        foreach (var r in rows) { r.on = false; r.code = ArcStageShow.RowCode(r.id); host.StageColour(r.rt, Colour(r.code)); host.StagePause(r.rt, true); }
        shown.Clear(); bindT.Clear(); restoreT.Clear(); first = true;
    }

    // after every controller step: the bound row per material key (the running row started last)
    void OnStep(double t)
    {
        if (this == null) return;
        // a stopped row is reset to its own colour (255e30 restores the row; a 0xD0 start sets the record's again)
        foreach (var r in rows)
        {
            bool run = ArcStageShow.Running(r.id);
            if (r.on && !run && r.code != ArcStageShow.RowCode(r.id)) { r.code = ArcStageShow.RowCode(r.id); host.StageColour(r.rt, Colour(r.code)); }
            r.on = run;
            host.StagePause(r.rt, !run);
        }
        foreach (var kv in screens)
        {
            Row on = null;
            long seq = -1;
            foreach (var r in rows) if (r.j.key == kv.Key && ArcStageShow.Running(r.id) && ArcStageShow.StartSeq(r.id) > seq) { on = r; seq = ArcStageShow.StartSeq(r.id); }
            Row was; shown.TryGetValue(kv.Key, out was);
            if (!first && on == was) continue;
            shown[kv.Key] = on;
            if (on != null) bindT[kv.Key] = t; else if (was != null) restoreT[kv.Key] = t;   // the load's restores come first (-inf)
            Debug.Log("[ARCSTAGE] monitor " + kv.Key + " at " + t.ToString("F3") + " s: " + (on != null ? "row " + on.id + " ef_" + on.j.ef : "own texture"));
        }
        first = false;
        Apply();
    }

    // per material key the last writer of the texture slot (ArcStageMovie.Holds): the row's bind (263370), the row's restore
    // (263450: the own texture, also over a movie / logo the monitor showed) or ArcStageMovie's 140d30 switch
    readonly Dictionary<string, double> bindT = new Dictionary<string, double>(), restoreT = new Dictionary<string, double>();
    readonly Dictionary<Renderer, Texture> applied = new Dictionary<Renderer, Texture>();
    static readonly Texture NoOverride = null;
    void LateUpdate() { Apply(); }
    void Apply()
    {
        if (mpb == null) return;
        foreach (var kv in screens)
        {
            Row on; shown.TryGetValue(kv.Key, out on);
            double b, r; if (!bindT.TryGetValue(kv.Key, out b)) b = double.NegativeInfinity; if (!restoreT.TryGetValue(kv.Key, out r)) r = double.NegativeInfinity;
            foreach (var rd in kv.Value)
            {
                if (rd == null) continue;
                Texture own; double sw; bool movie = ArcStageMovie.Holds(rd.sharedMaterial, out own, out sw);
                if (double.IsNegativeInfinity(sw)) sw = double.MinValue;   // a frame-0 record: after the load's restores (-inf)
                Texture want;
                if (on != null && !(movie && sw > b)) want = on.rt;                               // the row's bind is the last write
                else if (movie && !double.IsNaN(sw) && sw > (on != null ? b : r)) want = NoOverride; // 140d30 wrote last: the movie / logo
                else want = movie ? own : NoOverride;                                            // the restore: the own texture
                Texture had; bool known = applied.TryGetValue(rd, out had);
                if (known && had == want) continue;
                applied[rd] = want;
                rd.GetPropertyBlock(mpb);
                if (want != null) mpb.SetTexture("_MainTex", want); else mpb.Clear();
                rd.SetPropertyBlock(mpb);
            }
        }
    }

    void OnDestroy()
    {
        ArcStageShow.RowStarted -= OnStart;
        ArcStageShow.Stepped -= OnStep;
        ArcStageShow.Restarted -= OnRestart;
    }

    static readonly HashSet<string> warned = new HashSet<string>();
    static void WarnOnce(string s) { if (warned.Add(s)) Debug.LogWarning("[ARCSTAGE] " + s); }
}
