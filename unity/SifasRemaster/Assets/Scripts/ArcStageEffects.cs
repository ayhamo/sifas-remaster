using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

// Arcade stage effect gimmicks (with -arcstage, run by ArcStageShow): the type-4 rows of the stage's gimmick table (st104: bubble,
// bubble_all, Confetti, Confetti_all, fireFlower01_Skill, Sparkular, Fog_Machine), bl::efx effects on stage nodes (ArcEfx).
// Started by the slot records 0xCB-0xCF (slot = row group) and by record 299 (rows with group -1 and gate2 = its value: the
// mu's stages st001-019, ArcStageShow.Gate2). Data: arc_stage_fx_export.py, arcfx.json "effects" (row, effect id, node prefix, model nodes it matches) and "particleColors"
// (s_imageColorParticleEmission), efx/ (the effects). Port of ll3.exe (notes/arcade_stage/README.md "Effects"):
//   start FUN_1402558b0 type 4: when the row's first instance handle (+0x1d8) is still valid nothing happens, else FUN_140256910:
//     row +0x53 != 0: one instance that follows the member whose +0x68 is that id (not ported: no st104 row has it);
//     no node prefix (row +0x38): one instance at the origin; else one per model node whose name starts with the prefix
//     (strncmp, prefix length), FUN_140256b40 each: the effect (+0x128, the row's +0x58 unless a 0xCB-0xCE record replaced it)
//     from ef.pac, colour code +0x100 != 0 -> instance colour +0x90..+0x9c = s_imageColorParticleEmission[FUN_140255640(code)]
//     (DAT_140b4dca0, loader FUN_1400bc5c0), SetMatrix (node world), Start, flags +0x48 = 0x8009.
//   every frame FUN_1402556b0 (tint pass, type 4): SetMatrix from the node's current world matrix.
//   stop FUN_140255e30 type 4 (the row stopped: its time ran out, or a record for its group arrived): every instance Stop(30.0)
//     (vtable +0x18, FUN_1402fb570: ArcEfx.StageStop), the handles are released; the instances fade out on their own.
//   sound +0x134 > 0 (DAT_140bbbbf8): not played (no st104 effect row has one).
// Also the StageController's own ef_004 kiraloop from the final appeal on (AttachCtrl; ArcadeStages/_ctrl/efx).
// Time: the instances run on ArcEfx's 60 fps clock; a seek or a jump restarts them with ArcEfx's 120-frame pre-roll (deviation,
// ArcEfx header), a backward seek drops them (the show replays from 0 and starts the rows again).
public class ArcStageEffects : MonoBehaviour
{
    [Serializable] class JEff { public int row, grp, sub, ef, colour, b53; public string name, key; public string[] nodes; }
    [Serializable] class JFx { public int v; public JEff[] effects; }

    class Row { public JEff j; public int id; public List<object> live = new List<object>(); public List<string> on = new List<string>(); }
    readonly List<Row> rows = new List<Row>();
    readonly List<object> fading = new List<object>();
    ArcEfx host; Vector4[] colours; int made;
    static readonly Matrix4x4 F = Matrix4x4.Scale(new Vector3(-1, 1, 1));   // arcade Y-up world -> the stage root's frame (-x, y, z)

    public static void Attach(GameObject go, string dir)
    {
        if (!ArcStageShow.On) return;
        var c = go.AddComponent<ArcStageEffects>();
        c.AttachRows(go, dir);
        c.AttachCtrl(go);
        if (c.host == null && c.ctrl == null) { Destroy(c); return; }
        ArcStageShow.RowStarted += c.OnStart;
        ArcStageShow.Stepped += c.OnStep;
        ArcStageShow.Restarted += c.OnRestart;
    }

    // The StageController's own effect (NOTES efx_more 13, traced and hooked with kirahook on 220001 / 1090001 / 1940001): the
    // AppealTimeController (1281c0, chart channel 5) runs 1282f0 at the final appeal (slot 9); when the member appeals reached
    // s_CommonParam +0x11c and the clock is at the appeal's frame it sends kind 4 (128350; sticky), and StageController slot 14
    // (13ef60) starts efx 4 (ef_004_kiraloop, 13f5c0: flags 0x8009, no SetMatrix, no colour) and keeps it to the live's end.
    // The time is ArcStageShow.FinalAppealAt (the branch condition, DefaultBranch). Data: ArcadeStages/_ctrl/efx
    // (efx_ctrl_export.py). Seek / restart: as the rows (a backward seek drops it, it starts again at the time).
    ArcEfx ctrl; object kira;
    void AttachCtrl(GameObject go)
    {
        var cd = Path.Combine(ArcStageModel.StagesRoot, "_ctrl", "efx");
        if (!File.Exists(Path.Combine(cd, "efx.json"))) { Debug.Log("[ARCSTAGE] no " + cd + ": the final appeal's ef_004 is off"); return; }
        ctrl = ArcEfx.StageHost(go, cd);
    }
    void StepCtrl(double t)
    {
        if (ctrl == null) return;
        double at = ArcStageShow.FinalAppealAt;
        if (kira == null && at >= 0 && t >= at - 1e-9)
        {
            kira = ctrl.StageEffect(4, Vector4.one, ++made);
            if (kira == null) { ctrl = null; return; }
            Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[ARCSTAGE] final appeal t {0:F3}: ef_004 kiraloop at the origin", at));
        }
        if (kira != null) Pose(ctrl, kira, null);
    }

    void AttachRows(GameObject go, string dir)
    {
        var f = Path.Combine(dir, "arcfx.json");
        if (!File.Exists(f)) return;
        var txt = File.ReadAllText(f);
        var js = JsonUtility.FromJson<JFx>(txt);
        if (ArcDance.Arg("-arcefxcheckall") != null) CheckAll(go, dir);   // test aid: every effect of the stage's efx/ through ArcEfx.Check
        if (js.effects == null || js.effects.Length == 0) return;
        var log = new System.Text.StringBuilder("[ARCSTAGE] effects:");
        var c = this;
        c.colours = ArcStageScreens.ReadColours(txt, "particleColors");
        foreach (var e in js.effects)
        {
            int id = ArcStageShow.RowIdAt(e.row);
            bool may = ArcStageShow.StartsOnLoad(id);
            foreach (var q in ArcStageShow.Events) if (e.grp >= 0 && q.slot == e.grp) may = true;
            // record 299 (FUN_14013f6e0): a row with no group and gate2 == the record's value (the mu's stages' effect rows)
            int g2 = e.grp < 0 ? Gate2(id) ?? -1 : -1;
            if (g2 >= 0)
                foreach (var q in ArcStageShow.Events)
                    if (q.type == 299 && q.args != null && q.args.Length >= 4 && BitConverter.ToInt32(q.args, 0) == g2) may = true;
            if (id < 0 || !may) continue;   // never started in this song
            if (e.b53 != 0) { log.Append(" row " + id + " " + e.name + ": follows member " + e.b53 + " (not ported), skipped;"); continue; }
            c.rows.Add(new Row { j = e, id = id });
            log.Append(" row " + id + " " + e.name + " grp " + e.grp + " ef_" + e.ef + " on " + (e.nodes != null && e.nodes.Length > 0 ? string.Join(",", e.nodes) : "origin") + ";");
        }
        if (c.rows.Count == 0) { log.Append(" none in this song"); Debug.Log(log.ToString()); return; }
        c.host = ArcEfx.StageHost(go, Path.Combine(dir, "efx"));
        if (c.host == null) { c.rows.Clear(); return; }
        Debug.Log(log.ToString());
    }

    // -arcefxcheckall (test aid): load every ef_NNN.efx of the stage's efx/ once (ArcEfx.Check logs each feature not ported),
    // then drop the instances; the census of the stage effects (notes/arcade_coverage/efx_check)
    static void CheckAll(GameObject go, string dir)
    {
        var ed = Path.Combine(dir, "efx");
        if (!Directory.Exists(ed)) return;
        var h = ArcEfx.StageHost(go, ed); if (h == null) return;
        var ids = new List<int>();
        foreach (var f in Directory.GetFiles(ed, "ef_*.efx"))
            if (int.TryParse(Path.GetFileNameWithoutExtension(f).Substring(3), out int id)) ids.Add(id);
        ids.Sort();
        foreach (var id in ids) { var x = h.StageEffect(id, Vector4.one, 900000 + id); if (x != null) h.StageStop(x, 0f); }
        Debug.Log("[ARCSTAGE] checkall: " + ids.Count + " effects of " + ed + ": " + string.Join(",", ids));
        Destroy(h);
    }

    // the row's gate2 (row +8; -1 = none)
    internal static int? Gate2(int id)
    {
        var cur = ArcStageShow.Current; if (cur == null) return null;
        foreach (var r in cur.Rows()) if (r.id == id) return r.group == -1 ? r.gate2 : -1;
        return null;
    }

    void OnStart(int id, ArcStageShow.GimmickEvent e)
    {
        foreach (var r in rows)
        {
            if (r.id != id) continue;
            // FUN_140260730 stopped the row before its traverser (FUN_140255e30: Stop(30), handles released), then FUN_1402558b0
            // finds no valid handle and makes new instances
            StopRow(r);
            int ef = ArcStageShow.EffectId(id);
            int ci = ArcStageShow.CodeIndex(id);
            var col = ci >= 0 && ci < colours.Length ? colours[ci] : ci >= 0 && colours.Length > 0 ? colours[0] : Vector4.one;
            var targets = new List<string>();
            if (!string.IsNullOrEmpty(r.j.key)) targets.AddRange(ArcStageShow.NodesStarting(r.j.key));
            else targets.Add(null);
            foreach (var n in targets)
            {
                var h = host.StageEffect(ef, col, ++made);
                if (h == null) continue;
                r.live.Add(h); r.on.Add(n);
                Pose(host, h, n);
            }
            if (Diag) Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[ARCSTAGE] effect row {0} {1} start t {2:F2} type 0x{3:X2} ef_{4} colour {5}: {6} instances",
                id, r.j.name, e.time, e.type, ef, ci, r.live.Count));
        }
    }

    void StopRow(Row r)
    {
        foreach (var h in r.live) { host.StageStop(h, 30f); fading.Add(h); }
        r.live.Clear(); r.on.Clear();
    }

    void OnStep(double t)
    {
        StepCtrl(t);
        foreach (var r in rows)
        {
            if (r.live.Count == 0) continue;
            if (!ArcStageShow.Running(r.id))
            {
                if (Diag) Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[ARCSTAGE] effect row {0} {1} stop t {2:F2}", r.id, r.j.name, t));
                StopRow(r); continue;
            }
            for (int i = 0; i < r.live.Count; i++) Pose(host, r.live[i], r.on[i]);   // FUN_1402556b0
            if (Diag && Math.Floor(t) != Math.Floor(t - 1.0 / 60.0) && ((int)Math.Floor(t)) % 2 == 0)
                Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[ARCSTAGE] effect row {0} t {1:F1}: {2}", r.id, t, host.StageInfo(r.live[0])));
        }
        for (int i = fading.Count - 1; i >= 0; i--) if (!host.StageAlive(fading[i])) fading.RemoveAt(i);
    }

    // the node's world matrix in ArcEfx's arcade space: Unity = Scale(-U, U, U) * A and Unity = root * F * W
    void Pose(ArcEfx host, object h, string node)
    {
        Matrix4x4 w = Matrix4x4.identity;
        if (node != null && !ArcStageShow.NodeWorld(node, out w)) return;
        var root = transform;
        float u = root.lossyScale.y; if (u < 1e-6f) u = 1f;
        var s = Matrix4x4.Scale(new Vector3(-1f / u, 1f / u, 1f / u));
        host.StagePose(h, s * root.localToWorldMatrix * F * w);
    }

    void OnRestart()
    {
        foreach (var r in rows) { foreach (var h in r.live) host.StageStop(h, 0f); r.live.Clear(); r.on.Clear(); }
        foreach (var h in fading) host.StageStop(h, 0f);
        fading.Clear();
        if (kira != null) { ctrl.StageStop(kira, 0f); kira = null; }
    }

    static readonly bool Diag = ArcDance.Arg("-arcstageshowdiag") != null;

    void OnDestroy()
    {
        ArcStageShow.RowStarted -= OnStart;
        ArcStageShow.Stepped -= OnStep;
        ArcStageShow.Restarted -= OnRestart;
    }
}
