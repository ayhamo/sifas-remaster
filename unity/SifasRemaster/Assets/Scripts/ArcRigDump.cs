// -arcdumprig <dir> [-arcdumpstep <s>]: measurement dump (notes/arcade_test/measure/SPEC.md, master side). Changes nothing in the pose.
//   rest_remaster_c<id>.json  every Transform under the member at load (the state ArcDance takes as the SIFAS rest pose), plus
//                             per mapped bone the rest and align rotations the retarget uses
//   motion_remaster_c<id>.bin float32 frames: t, dance frame, then per bone world position xyz, rotation xyzw, lossy scale xyz,
//                             sampled every -arcdumpstep s of timeline time (default 0.1) after every ArcDance fix of that frame
//   motion_remaster_c<id>.json the header for the .bin (bones, floats per frame, frame count), written when the MV ends
//   armdrop_remaster_c<id>.bin float32 frames, same frames as the motion .bin: t, dance frame, armDropL xyz, armDropR xyz (ArmKeep:
//                             arcade-clavicle arm root minus the lowered one, world m). Contact's chest anchor is the arm-root
//                             midpoint plus their mean (measure/compare/contact.py). Named in the header as "armdrop_bin".
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

public partial class ArcDance
{
    static string dumpDir;
    static float dumpStep = 0.1f;
    class Dump { public Transform[] t; public string[] names; public BinaryWriter w, wx, wo; public int frames, framesO; public double next; public string bin, binx, bino; public bool pending; public double pendT, pendFr; public Vector3 pendDL, pendDR; public Transform[] pendO; public string[] namesO; }
    readonly Dictionary<Member, Dump> dumps = new Dictionary<Member, Dump>();
    static readonly CultureInfo IC = CultureInfo.InvariantCulture;

    static string V(Vector3 v) { return string.Format(IC, "[{0:R},{1:R},{2:R}]", v.x, v.y, v.z); }
    static string Qs(Quaternion q) { return string.Format(IC, "[{0:R},{1:R},{2:R},{3:R}]", q.x, q.y, q.z, q.w); }
    static string Js(string s) { return "\"" + (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"") + "\""; }

    void DumpRest(Member m, Transform root)
    {
        dumpDir = dumpDir ?? Arg("-arcdumprig");
        if (string.IsNullOrEmpty(dumpDir)) return;
        // a bad path must not take the MV down with it (it aborted ArcDance.Load and the player waited out its timeout)
        try { DumpRestUnsafe(m, root); }
        catch (System.Exception e) { Debug.LogError("[ARC] -arcdumprig off: " + e.Message); dumpDir = ""; }
    }

    void DumpRestUnsafe(Member m, Transform root)
    {
        dumpStep = FArg("-arcdumpstep", 0.1f);
        Directory.CreateDirectory(dumpDir);
        var sb = new StringBuilder();
        sb.Append("{\"side\":\"remaster\",\"space\":\"Unity left-handed Y-up, world = the player's scene at ArcDance load\",");
        sb.AppendFormat(IC, "\"slot\":{0},\"id\":{1},\"root\":{2},\"arcLeg\":{3:R},\"arcHipsY\":{4:R},\"arcFootY\":{5:R},\"scale\":{6:R},\"legScale\":{7:R},",
            m.slot, m.id, Js(root.name), m.arcLeg, m.arcHipsY, m.arcFootY, m.scale, m.legScale);
        sb.Append("\"transforms\":[");
        bool first = true;
        foreach (var t in root.GetComponentsInChildren<Transform>(true))
        {
            if (!first) sb.Append(','); first = false;
            sb.Append("{\"name\":").Append(Js(t.name)).Append(",\"parent\":").Append(Js(t == root || t.parent == null ? null : t.parent.name))
              .Append(",\"local_pos\":").Append(V(t.localPosition)).Append(",\"local_rot\":").Append(Qs(t.localRotation))
              .Append(",\"local_scale\":").Append(V(t.localScale)).Append(",\"world_pos\":").Append(V(t.position))
              .Append(",\"world_rot\":").Append(Qs(t.rotation)).Append(",\"lossy_scale\":").Append(V(t.lossyScale)).Append('}');
        }
        sb.Append("],\"retarget\":[");
        first = true;
        foreach (var b in m.bones)
        {
            if (b.t == null) continue;
            if (!first) sb.Append(','); first = false;
            sb.Append("{\"bone\":").Append(Js(b.name)).Append(",\"rest\":").Append(Qs(b.rest)).Append(",\"align\":").Append(Qs(b.align)).Append('}');
        }
        // the game's swing setup: manager colliders (enum order) and per swing bone its radius and collider bits
        sb.Append("],\"swing_colliders\":[");
        var mgr = root.GetComponentInChildren<LLAS.Components.Members.SwingBoneManager>(true);
        first = true;
        if (mgr != null && mgr.colliders != null) foreach (var c in mgr.colliders)
        {
            if (!first) sb.Append(','); first = false;
            if (c == null) { sb.Append("null"); continue; }
            sb.Append("{\"name\":").Append(Js(c.name)).Append(",\"parent\":").Append(Js(c.transform.parent ? c.transform.parent.name : null))
              .AppendFormat(IC, ",\"radius\":{0:R},\"offset\":", c.radius).Append(V(c.offset)).Append(",\"sibling\":").Append(Js(c.sibling ? c.sibling.name : null)).Append('}');
        }
        sb.Append("],\"swing_bones\":[");
        first = true;
        if (mgr != null) foreach (var b in (mgr.bones ?? new List<LLAS.Components.Members.SwingBone>()).Concat(mgr.lodBones ?? new List<LLAS.Components.Members.SwingBone>()))
        {
            if (b == null) continue;
            if (!first) sb.Append(','); first = false;
            sb.Append("{\"name\":").Append(Js(b.name)).AppendFormat(IC, ",\"radius\":{0:R},\"bits\":{1},\"ids\":{2},\"lod\":{3}", b.radius, b.colliderBits,
                b.colliderIds != null ? b.colliderIds.Count : 0, b.enableLod).Append(",\"sibling\":").Append(Js(b.sibling ? b.sibling.name : null)).Append('}');
        }
        sb.Append("]}");
        File.WriteAllText(Path.Combine(dumpDir, string.Format("rest_remaster_c{0:00}.json", m.id)), sb.ToString());
        // per-frame set: every mapped bone, plus finger tips and anything else under the hands (tips are not mapped)
        var set = m.bones.Where(b => b.t != null).Select(b => b.t).ToList();
        foreach (var S in new[] { "Left", "Right" })
        {
            var h = FindUnder(m.hips, S + "Hand");
            if (h != null) foreach (var t in h.GetComponentsInChildren<Transform>(true)) if (!set.Contains(t)) set.Add(t);
        }
        // hair / skirt / ribbon swing bones (SwingSim), as SIFAS's own rig dumps have them
        foreach (var t in root.GetComponentsInChildren<Transform>(true)) if (t.name.Contains("_Dyna") && !set.Contains(t)) set.Add(t);
        var d = new Dump { t = set.ToArray(), names = set.Select(x => x.name).ToArray(), next = 0 };
        d.bin = Path.Combine(dumpDir, string.Format("motion_remaster_c{0:00}.bin", m.id));
        d.w = new BinaryWriter(File.Create(d.bin));
        d.binx = Path.Combine(dumpDir, string.Format("armdrop_remaster_c{0:00}.bin", m.id));
        d.wx = new BinaryWriter(File.Create(d.binx));
        dumps[m] = d;
        WriteHeader(m, d);   // now as well, so a killed run still has its header (frames = file size / frame size)
    }

    void WriteHeader(Member m, Dump d)
    {
        var sb = new StringBuilder("{\"side\":\"remaster\",\"bin\":").Append(Js(Path.GetFileName(d.bin)));
        sb.AppendFormat(IC, ",\"id\":{0},\"slot\":{1},\"offset_s\":{2:R},\"world_scale\":{3:R},\"step_s\":{4:R},\"frames\":{5},\"floats_per_frame\":{6},", m.id, m.slot, Offset, WorldScale, dumpStep, d.frames, 2 + 10 * d.t.Length);
        sb.Append("\"layout\":\"per frame: t (timeline s), dance frame, then per bone pos xyz, rot xyzw, lossy scale xyz (float32 LE)\",");
        sb.Append("\"armdrop_bin\":").Append(Js(Path.GetFileName(d.binx))).Append(",\"armdrop_layout\":\"per frame (same frames): t, dance frame, armDropL xyz, armDropR xyz (float32 LE)\",");
        if (d.wo != null)   // only under an arcade outfit
            sb.Append("\"outfit_bin\":").Append(Js(Path.GetFileName(d.bino))).AppendFormat(IC, ",\"outfit_frames\":{0}", d.framesO)
              .Append(",\"outfit_layout\":\"per frame from the first dressed one (t matches the motion frames): t, dance frame, per point pos xyz, rot xyzw (float32 LE)\",\"outfit_points\":[")
              .Append(string.Join(",", d.namesO.Select(Js).ToArray())).Append("],");
        sb.Append("\"bones\":[").Append(string.Join(",", d.names.Select(Js).ToArray())).Append("]}");
        File.WriteAllText(Path.ChangeExtension(d.bin, ".json"), sb.ToString());
    }

    // Called from LateUpdate; the sample is written at the END of the frame (after SwingSim's skirt-safe pass and every other
    // LateUpdate), i.e. the pose that is rendered, as SIFAS's own rig dumps sample it (WaitForEndOfFrame).
    bool eofRunning;
    void DumpFrame(Member m, double t, double fr)
    {
        Dump d; if (!dumps.TryGetValue(m, out d) || t < d.next) return;
        d.pending = true; d.pendT = t; d.pendFr = fr; d.pendDL = m.armDropL; d.pendDR = m.armDropR;   // as Contact used them this frame
        d.pendO = m.outDump; if (d.namesO == null && m.outDump != null) d.namesO = m.outDumpNames;
        if (!eofRunning) { eofRunning = true; StartCoroutine(DumpEof()); }
    }
    System.Collections.IEnumerator DumpEof()
    {
        var eof = new WaitForEndOfFrame();
        while (dumps.Count > 0)
        {
            yield return eof;
            foreach (var kv in dumps.ToList())
            {
                var d = kv.Value; if (!d.pending) continue; d.pending = false;
                try { DumpFrameUnsafe(d, d.pendT, d.pendFr); }
                catch (System.Exception e) { Debug.LogError("[ARC] -arcdumprig off for c" + kv.Key.id + ": " + e.Message); CloseAll(d); dumps.Remove(kv.Key); }
            }
        }
        eofRunning = false;
    }

    void DumpFrameUnsafe(Dump d, double t, double fr)
    {
        d.next = (System.Math.Floor(t / dumpStep + 1e-3) + 1) * dumpStep - 1e-4;   // next grid time (6.8/0.1 = 67.9999 must count as 68)
        d.w.Write((float)t); d.w.Write((float)fr);
        foreach (var x in d.t)
        {
            var p = x.position; var q = x.rotation; var s = x.lossyScale;
            d.w.Write(p.x); d.w.Write(p.y); d.w.Write(p.z); d.w.Write(q.x); d.w.Write(q.y); d.w.Write(q.z); d.w.Write(q.w); d.w.Write(s.x); d.w.Write(s.y); d.w.Write(s.z);
        }
        d.wx.Write((float)t); d.wx.Write((float)fr);
        d.wx.Write(d.pendDL.x); d.wx.Write(d.pendDL.y); d.wx.Write(d.pendDL.z); d.wx.Write(d.pendDR.x); d.wx.Write(d.pendDR.y); d.wx.Write(d.pendDR.z);
        d.frames++;
        // arcade outfit (ArcHd.OutfitDumpPoints): the drawn body's torso and arm points, from the first frame it is dressed
        if (d.pendO != null && d.namesO != null && d.pendO.Length == d.namesO.Length)
        {
            if (d.wo == null) { d.bino = Path.Combine(dumpDir, Path.GetFileName(d.bin).Replace("motion_", "outfit_")); d.wo = new BinaryWriter(File.Create(d.bino)); }
            d.wo.Write((float)t); d.wo.Write((float)fr);
            foreach (var x in d.pendO)
            {
                var p = x.position; var q = x.rotation;
                d.wo.Write(p.x); d.wo.Write(p.y); d.wo.Write(p.z); d.wo.Write(q.x); d.wo.Write(q.y); d.wo.Write(q.z); d.wo.Write(q.w);
            }
            d.framesO++;
        }
    }

    void OnDestroy()
    {
        if (focusOf == this) focusOf = null;   // ArcDance.FocusPoint (DOF auto-focus)
        if (probeInst == this) probeInst = null;
        foreach (var m in members) if (m.bakeEv != null) { try { m.bakeEv.WaitOne(); m.bakeEv.Close(); } catch { } m.bakeEv = null; }
        foreach (var kv in dumps)
        {   // each writer closed on its own: one failing Close used to leave the others open and the later members without a header
            CloseAll(kv.Value);
            try { WriteHeader(kv.Key, kv.Value); } catch (System.Exception e) { Debug.LogError("[ARC] -arcdumprig header of c" + kv.Key.id + ": " + e.Message); }
        }
        dumps.Clear();
    }
    static void CloseAll(Dump d)
    {
        foreach (var w in new[] { d.w, d.wx, d.wo })
            if (w != null) try { w.Close(); } catch (System.Exception e) { Debug.LogError("[ARC] -arcdumprig close: " + e.Message); }
    }
}
