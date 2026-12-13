using System.IO;
using UnityEngine;

// The arcade light a member shadow follows (user 12-04, notes/arcade_coverage/shadow_tiles/NOTES.md "Shadow plan"):
//   arcade stage   that stage (ArcStageModel.Requested): ArcShadow draws the arcade's own shadow;
//   SIFAS stage    the song's own arcade stage (Arcade/song_table.json "stageFile": the arcade demo table's stage, else the
//                  first stage of its group in the stage select), else a group default by the live id for a SIFAS-only song
//                  (no arcade row): 10xxx µ's st001, 11xxx Aqours st102, everything else (12xxx Nijigasaki, specials) st001;
//                  Saint Snow songs are arcade songs (kind 2, st111 in the table).
// The floor darkness is the arcade floor's: a lit floor (normal up) under the stage light rig (arcstage.json "amb" / "dirs",
// 7 floats a light: direction, colour, w) loses light 0's diffuse in the shadow (ll3model *_218: D0 x shadow), per channel
// saturate(amb + d1) / saturate(amb + d0 + d1) (research 12-03: against ArcShadow on SIFAS stages IoU 0.93-0.97).
// -shadowrig <stage>: TEST, that stage's light for any song.
public static class ShadowRig
{
    public static string StageFor(int live, out string why)
    {
        var t = CmdArgs.Value("-shadowrig");
        if (!string.IsNullOrEmpty(t)) { why = "-shadowrig"; return t; }
        if (ArcStageModel.Built && ArcStageModel.Requested != null) { why = "arcade stage"; return ArcStageModel.Requested; }
        var e = MvDeckUi.SongTable(live);
        var s = e != null ? e.S("stageFile") : null;
        if (!string.IsNullOrEmpty(s)) { why = "song_table " + e.S("stageSource"); return s; }
        int g = live / 1000;
        why = "group default";
        return g == 11 ? "st102" : "st001";
    }

    // the floor's shadow colour (1 = no change) under the stage's light rig; false when the stage has no export
    public static bool FloorShadowColor(string stage, out Color c)
    {
        c = new Color(0.55f, 0.52f, 0.68f, 1f);
        var f = Path.Combine(ArcStageModel.DirOf(stage), "arcstage.json");
        if (!File.Exists(f)) return false;
        Rig r;
        try { r = JsonUtility.FromJson<Rig>(File.ReadAllText(f)); } catch (System.Exception) { return false; }
        if (r == null || r.amb == null || r.amb.Length < 3 || r.dirs == null || r.dirs.Length < 7) return false;
        var a = new Vector3(r.amb[0], r.amb[1], r.amb[2]);
        System.Func<int, Vector3> D = i => r.dirs.Length >= (i + 1) * 7
            ? new Vector3(r.dirs[i * 7 + 3], r.dirs[i * 7 + 4], r.dirs[i * 7 + 5]) * r.dirs[i * 7 + 6]
              * Mathf.Max(-new Vector3(r.dirs[i * 7], r.dirs[i * 7 + 1], r.dirs[i * 7 + 2]).normalized.y, 0f)
            : Vector3.zero;
        Vector3 lit = a + D(1), full = a + D(0) + D(1);
        System.Func<float, float, float> R = (l, u) => Mathf.Clamp01(l) / Mathf.Max(Mathf.Clamp01(u), 1e-4f);
        c = new Color(R(lit.x, full.x), R(lit.y, full.y), R(lit.z, full.z), 1f);
        return true;
    }

    [System.Serializable] class Rig { public float[] amb, dirs; }
}
