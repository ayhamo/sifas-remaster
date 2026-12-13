using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

// Arcade stage lasers (switch -arcstage, ArcStageModel): the type-2 gimmicks (ll3::LaserBeam 258f90 + LaserBeamRenderer 259b30,
// notes/arcade_stage/README.md "Lasers"). One LaserBeam per model node named with the row's +0x38 prefix (256da0), switched by
// Run state: the show's controller (ArcStageShow): 0xD2 records stop the group's rows (255e30: the beams' task bit cleared, no
// update, no draw), LaserGimmickTraverser 13ff90 (accepts all; here RowStarted: speed payload f32 +4, laser_data.lsb record payload
// int +8, blink override int +0xc, 11 colour codes by pattern byte +0x10 from +0x11..), on (2558b0: 257810 applies the record,
// 256ef0 the colours), 140090 (beam count 8 / 9 / 11 by the pattern; the controller starts sub motion payload[2], prefix + "01" /
// "02": the floor laser nodes' animation), off at the end of the on-time (the controller's expiry 256450).
// Beam start and axis: the node's current pose from the show (ArcStageShow.NodeWorld, after the model's motion step of the frame;
// that order against the beams' update is untraced), the exported rest pose without the node.
// Per arcade frame while on: 259470 (spin += speed * record spin, colour of the light object +0x240, 259d40 swing / travel),
// 259550 (blink, beam matrix from the node: start = node translation, axis = node Z row, frame = shortest arc (0,0,1) -> axis);
// draw 259fe0 (beam directions: cone modes 0 / 1 around the axis, fan modes 2 / 3 in the frame's XZ plane; camera fade
// min(d / 2, 1) within 2 units) and 25a860 (two crossed strips of 9 vertices per beam, texture laserbeam1, u across, v along).
// Space: arcade Y-up world (the export applies bml_axisNode), drawn under the stage root as Unity = (-x, y, z).
// Draw state (traced, ArcLaser.shader): LaserBeamRenderer ctor 259b30 sets blend row +0x40 = 2 on the CustomPrimitiveRenderer
// 2f7ea0 (depth test on, depth write off, lighting off, cull NONE, LESS_EQUAL); draw 2f7fa0: blend on, alpha test off; row 2 of
// table 724fb0 = ADD(SRC_ALPHA, ONE), alpha ADD(INV_DEST_ALPHA, ONE).
// Colours (traced): the beam list from 256ef0 (s_imageColorLaserbeam = DAT_140b4dc80, loader 1400bc5c0; index FUN_140255640 with
// the stage's group type Stage +0xf0 = s_stage_datas +0x18 by stage id, 25f1b0: 1 for st104, 2 for st304), each multiplied by
// the light object's colour (+0x240: null, the LaserBeam ctor 258f90 clears it and nothing stores it, so DAT_140b632b8 = white).
// The record colour (useRec +0x1e9) only while gimmick +0x148 > 0, which only the skill path writes (13f3a0 / 13f460 ->
// 260850 -> 2605c0 with param 6 = 1); 0 here. The renderer's raycast clip (+0x100 = Stage +0x378, built by 25f570 / 2610e0 from
// the stage's collision.pac): ArcStageCollision (collision.bin; only st001-007, 009, 017 have one, so st104 has no clip; bodies
// other than the stage mesh untraced). The used records (0, 1, 3, 4) have blink 0,
// modes 0 / 2 and spawn 1.0, so the shared random stream and the blink counter's start change nothing on st104 (own stream per
// beam set and a counter from song start here: untraced for other stages). Code 1 (the partner girl): FUN_140255640 through
// ArcStageShow.ColourIndex (the show's partner).
public class ArcStageLasers : MonoBehaviour
{
    [System.Serializable] class JNode { public string name; public float[] pos, z; }
    [System.Serializable] class JLaser { public int row, grp, rec = -1; public string key; public JNode[] nodes; }   // rec: row +0x40 (-1: an export before 2026-12-01)
    [System.Serializable] class JFx { public int v; public JLaser[] lasers; }

    // laser_data.lsb record (s_laser_datas, 84 bytes; 259760 field use)
    class Rec
    {
        public float tilt, spinSpd, spread, w0, w1, len, spin0, visP, tiltSpd, tiltMin, tiltMax, sprSpd, sprMin, sprMax, trav, spawn;
        public int count, blink, mode; public byte[] col = new byte[4]; public byte endA;
        public static Rec Parse(byte[] b)
        {
            System.Func<int, float> F = o => System.BitConverter.ToSingle(b, o);
            System.Func<int, int> I = o => System.BitConverter.ToInt32(b, o);
            return new Rec
            {
                tilt = F(0), spinSpd = F(4), count = System.BitConverter.ToUInt16(b, 8), spread = F(0xc), w0 = F(0x10), w1 = F(0x14),
                blink = I(0x18), col = new[] { b[0x1c], b[0x1d], b[0x1e], b[0x1f] }, endA = b[0x23], len = F(0x24), spin0 = F(0x28),
                mode = I(0x2c), visP = F(0x30), tiltSpd = F(0x34), tiltMin = F(0x38), tiltMax = F(0x3c), sprSpd = F(0x40),
                sprMin = F(0x44), sprMax = F(0x48), trav = F(0x4c), spawn = F(0x50)
            };
        }
        // 257810 static defaults (first use), the record copy is kept: an invalid index reuses the last record applied
        public static Rec Default()
        {
            return new Rec { tilt = 15f, spinSpd = 1f, count = 5, spread = 360f, w0 = 0.01f, w1 = 0.01f, blink = 0, col = new byte[] { 255, 255, 255, 255 },
                endA = 255, len = 50f, spin0 = 0f, mode = 0, visP = 0.5f, tiltSpd = 0f, tiltMin = 0f, tiltMax = 90f, sprSpd = 0f, sprMin = 0f, sprMax = 360f, trav = 0f, spawn = 1f };
        }
    }

    struct BeamE { public Vector3 d; public float alpha, mid, travel; public bool vis; }

    // one ll3::LaserBeam (fields named after their LaserBeam / renderer offsets)
    class Beam
    {
        public string node; public Vector3 pos, axis;              // node name; node translation, node Z row (arcade world)
        public bool on;                                            // +0x5c bit 0 (task)
        public float len = 50f;                                    // +0x158 = renderer +0x78
        public float tiltBase, tiltCur, tiltSpd = 1f, tiltVel = 1f, tiltMin, tiltMax = 90f;   // +0x7c / +0x80 / +0x84 / +0x88 / +0x8c / +0x90
        public float spin, spin0, spinSpd, speed = 1f;            // +0x174 (r +0x94), +0x178, +0x238, +0x23c
        public int count = 1;                                      // +0x17c (r +0x9c)
        public float sprBase = 360f, sprCur = 360f, sprSpd, sprVel, sprMin, sprMax = 360f;  // r +0xa0..+0xb4
        public float w0 = 0.01f, w1 = 0.01f, endA = 1f;           // r +0xb8 / +0xbc / +0xc0
        public int mode; public float visP = 0.5f, spawn = 0.1f, trav;   // r +0xc4 / +0xc8 / +0xcc / +0xd0
        public Color32 col = new Color32(0, 0, 0, 0);              // r +0x10c (record colour, then 256ef0's)
        public Color32[] list = new Color32[0];                    // r +0x130 (11 per-beam colours)
        public bool useRec;                                        // r +0x109
        public int blink, counter; public bool hidden;             // +0x248, +0x24c, +0x250
        public int fFrame = -1, fTicks, fShown; public float share = 1f;   // updates in the last frame that had any, of them shown
        public List<BeamE> e = new List<BeamE>();                  // r +0xd8
        public Rng rng;
        public int prep = -1; public bool prepOk; public Vector3 R0, R1, R2;   // Prep's frame, result and beam frame rows (per frame, not per camera)
        public Vector3 W(Vector3 v) { return v.x * R0 + v.y * R1 + v.z * R2 + pos; }   // beam frame -> arcade world
    }
    // rec = row +0x40 (gimmick +0x110 at the ctor 254d00 and every reset 255e30); blinkOvr = gimmick +0x21c: 0 from the ctor,
    // -1 after a reset (255e30 with the reset flag, which runs only on a running row), the 0xD2 payload +0xc after a traverser
    class Gimmick { public int row, id, grp, rec = -1, blinkOvr; public List<Beam> beams = new List<Beam>(); public bool on; public byte[] codes = new byte[11]; }

    struct Rng
    {
        public uint x, y, z, w;
        public static Rng Seed(uint s) { var r = new Rng { x = 0x9c4a45dc ^ s, y = 0xf9c35e97, z = 0x1dbd8466, w = 0xce69d241 }; for (int i = 0; i < 16; i++) r.U(); return r; }
        public float U() { uint t = x ^ (x << 11); x = y; y = z; z = w; w = w ^ (w >> 19) ^ t ^ (t >> 8); return (w >> 16) * 1.5258789e-05f; }
    }

    readonly List<Gimmick> gims = new List<Gimmick>();
    Rec[] recs = new Rec[0]; Rec last;
    Color32[] table = new Color32[0];
    int groupType = 1;
    Material mat; Mesh mesh; Texture2D tex;
    readonly List<Vector3> vp = new List<Vector3>(); readonly List<Color32> vc = new List<Color32>(); readonly List<Vector2> vu = new List<Vector2>(); readonly List<int> vi = new List<int>();
    static readonly short[] Idx = { 1, 0, 4, 4, 0, 3, 3, 0, 5, 5, 0, 2, 4, 3, 7, 7, 3, 6, 6, 3, 8, 8, 3, 5 };   // 0x140597438
    static readonly byte[] Mul = BuildMul();   // 0x140b632f0: [a << 8 | b] = (b * a) >> 8 (init at rva adf80)

    static byte[] BuildMul() { var m = new byte[65536]; for (int a = 0; a < 256; a++) for (int b = 0; b < 256; b++) m[a << 8 | b] = (byte)((b * a) >> 8); return m; }

    public static void Attach(GameObject go, string dir)
    {
        if (!ArcStageShow.On) { Debug.Log("[ARCSTAGE] lasers off (no show: show.json / cues file)"); return; }
        var f = Path.Combine(dir, "arcfx.json");
        if (!File.Exists(f)) { Debug.Log("[ARCSTAGE] no " + f + ": lasers off"); return; }
        var sh = Resources.Load<Shader>("Shaders/ArcLaser");
        if (sh == null || !sh.isSupported) { Debug.LogError("[ARCSTAGE] ArcLaser shader missing: lasers off"); return; }
        var tp = Path.Combine(dir, "laserbeam1.png");
        if (!File.Exists(tp)) { Debug.LogError("[ARCSTAGE] no " + tp + ": lasers off"); return; }
        var txt = File.ReadAllText(f);
        var js = JsonUtility.FromJson<JFx>(txt);
        var c = go.AddComponent<ArcStageLasers>();
        ArcStageCollision.Load(dir);   // beam clip against collision.pac (259fe0 25a545-25a6af)
        c.groupType = ArcStageShow.GroupType;
        c.recs = ReadRecs(txt);
        var lc = ReadByteRows(txt, "laserColors");
        c.table = new Color32[lc.Count]; for (int i = 0; i < lc.Count; i++) c.table[i] = new Color32(lc[i][0], lc[i][1], lc[i][2], lc[i][3]);
        int nb = 0;
        if (js.lasers != null)
            foreach (var l in js.lasers)
            {
                var g = new Gimmick { row = l.row, id = ArcStageShow.RowIdAt(l.row), grp = l.grp, rec = l.rec };
                if (l.nodes != null)
                    foreach (var n in l.nodes)
                        g.beams.Add(new Beam { node = n.name, pos = new Vector3(n.pos[0], n.pos[1], n.pos[2]), axis = new Vector3(n.z[0], n.z[1], n.z[2]), rng = Rng.Seed((uint)(l.row * 7919 + g.beams.Count + 1)) });
                c.gims.Add(g); nb += g.beams.Count;
            }
        // the arcade's laser texture and sampler (stghook laser_state at the laser draw, live 90001 on st017): t0 256 x 256
        // B8G8R8A8, 1 mip level; s0 filter 0x15 MIN_MAG_MIP_LINEAR, address U / V clamp, no anisotropy. So no mip chain here:
        // with one the 2 - 4 px wide strips sampled a box-averaged level (LOD log2(256 / width)), the flat 0.5 of the tent
        c.tex = new Texture2D(2, 2, TextureFormat.RGBA32, false) { name = "laserbeam1", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, anisoLevel = 0 };
        c.tex.LoadImage(File.ReadAllBytes(tp), true);
        c.tex.wrapMode = TextureWrapMode.Clamp; c.tex.filterMode = FilterMode.Bilinear;   // LoadImage keeps them; set again to be sure
        c.mat = new Material(sh) { name = "ArcLaser", hideFlags = HideFlags.DontSave, renderQueue = 3002 };   // screen layer 9 sort 192: after the sort-128 draws (ArcStageOrder)
        c.mat.SetTexture("_MainTex", c.tex);
        c.mesh = new Mesh { name = "ArcLaser" }; c.mesh.MarkDynamic();
        Camera.onPreCull += c.Draw;
        ArcStageShow.RowStarted += c.OnStart;
        ArcStageShow.Stepped += c.OnStep;
        ArcStageShow.Restarted += c.Restart;
        int nev = 0; foreach (var e in ArcStageShow.Events) if (e.type == 0xD2) nev++;
        Debug.Log("[ARCSTAGE] lasers: " + c.gims.Count + " rows, " + nb + " beam sets, " + c.recs.Length + " laser records, " + nev + " 0xD2 records, colour table " + c.table.Length + ", group type " + c.groupType);
    }

    // arcfx.json "lsb": rows [21 floats..., "hex of the 84 bytes"]
    static Rec[] ReadRecs(string txt)
    {
        var l = new List<Rec>();
        int i = txt.IndexOf("\"lsb\""), end = txt.IndexOf("\"laserColors\"");
        if (i < 0) return l.ToArray();
        while (true)
        {
            int q = txt.IndexOf('"', i + 5); if (q < 0 || (end > 0 && q > end)) break;
            int q2 = txt.IndexOf('"', q + 1);
            var hex = txt.Substring(q + 1, q2 - q - 1);
            if (hex.Length == 168)
            {
                var b = new byte[84]; for (int k = 0; k < 84; k++) b[k] = System.Convert.ToByte(hex.Substring(2 * k, 2), 16);
                l.Add(Rec.Parse(b));
            }
            i = q2;
        }
        return l.ToArray();
    }
    static List<byte[]> ReadByteRows(string txt, string name)
    {
        var o = new List<byte[]>();
        foreach (var v in ArcStageScreens.ReadColours(txt, name)) o.Add(new[] { (byte)v.x, (byte)v.y, (byte)v.z, (byte)v.w });
        return o;
    }

    static byte B(float f) { f = f <= 0f ? 0f : f >= 1f ? 1f : f; return (byte)Mathf.RoundToInt(f * 255f); }   // 11c0c0

    // ------------------------------------------------------------------ events
    // a row of the record's group passed LaserGimmickTraverser and started (the controller stopped the group's rows before)
    void OnStart(int id, ArcStageShow.GimmickEvent q)
    {
        if (q.type == 299) { OnGate(id); return; }
        if (q.type != 0xD2) return;
        var p = q.args;
        if (DiagTo > 0f) Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[ARCLASER] start t {0:F4} id {1} rec {2} speed {3:F3} pattern {4}",
            MvPlayer.TraceTime, id, System.BitConverter.ToInt32(p, 8), System.BitConverter.ToSingle(p, 4), p[0x10]));
        foreach (var g in gims)
        {
            if (g.id != id) continue;
            Off(g);
            // 13ff90: speed, record, blink; colour codes (140190 by pattern p[0x10]; kept: 1, or 11..0x13 (type 0) / 0x15)
            float speed = System.BitConverter.ToSingle(p, 4);
            int ri = System.BitConverter.ToInt32(p, 8), bo = System.BitConverter.ToInt32(p, 0xc);
            g.blinkOvr = bo;   // 13ff90: +0x21c
            byte pat = p[0x10];
            for (int i = 0; i < 11; i++)
            {
                int slot;
                switch (pat) { case 2: case 7: slot = i; break; case 3: slot = i / 3; break; case 4: slot = i % 3; break; case 5: slot = i >> 2; break; case 6: slot = i & 1; break; default: slot = 0; break; }
                if (slot > 10) slot = 0;
                byte b = 0x11 + slot < p.Length ? p[0x11 + slot] : (byte)0;
                g.codes[i] = (b == 1 || (b > 10 && b <= (groupType == 0 ? 0x13 : 0x15))) ? b : (byte)0;
            }
            // 2558b0 -> 257810: the record (static copy), blink override, speed
            Rec r;
            if (ri >= 0 && ri < recs.Length) last = r = recs[ri]; else r = last ?? (last = Rec.Default());
            foreach (var bm in g.beams)
            {
                bm.on = true;
                Apply(bm, r, bo >= 0 ? bo : r.blink);
                bm.speed = speed;
                Colours(g, bm);
                // 140090: beam count by the pattern (after the on)
                bm.count = pat == 5 || pat == 6 ? 8 : pat == 7 ? 11 : 9;
            }
            g.on = true;
        }
    }
    static void Off(Gimmick g) { if (g.on) g.blinkOvr = -1; g.on = false; foreach (var b in g.beams) b.on = false; }

    // record 299 (FUN_14013f6e0, the mu's stages' gate2 rows): stop with a reset (255e30, only when running) and start (2605c0 ->
    // 2558b0) without a traverser, so 257810 applies the gimmick's own fields: record +0x110 = row +0x40, blink override +0x21c,
    // colour codes +0x158.. all 0 (ctor 254d00 and reset 255e30), speed +0x220 = 1.0 (both); 140090 does not run, so the beam
    // count is the record's (257810 -> 259760).
    void OnGate(int id)
    {
        foreach (var g in gims)
        {
            if (g.id != id) continue;
            Off(g);
            if (g.rec < 0) { if (!warnedRec) { warnedRec = true; Debug.LogWarning("[ARCSTAGE] lasers: arcfx.json has no row record index (rec): re-export it (arc_stage_fx_export.py); gate rows stay off"); } continue; }
            Rec r;
            if (g.rec < recs.Length) last = r = recs[g.rec]; else r = last ?? (last = Rec.Default());
            for (int i = 0; i < 11; i++) g.codes[i] = 0;
            foreach (var bm in g.beams)
            {
                bm.on = true;
                Apply(bm, r, g.blinkOvr >= 0 ? g.blinkOvr : r.blink);
                bm.speed = 1f;
                Colours(g, bm);
            }
            g.on = true;
        }
    }
    bool warnedRec;

    // 259760
    void Apply(Beam b, Rec r, int blink)
    {
        b.tiltBase = r.tilt; b.spinSpd = r.spinSpd; b.speed = 1f; b.sprBase = r.spread; b.count = r.count;
        b.w0 = r.w0; b.w1 = r.w1;
        b.col = new Color32(r.col[0], r.col[1], r.col[2], r.col[3]); b.endA = r.endA / 255f;
        b.blink = blink; b.len = r.len;
        if (b.spin0 != r.spin0) { b.spin0 = r.spin0; b.spin = r.spin0; }
        if (b.mode != r.mode) { b.mode = r.mode; Reroll(b); }
        if (b.visP != r.visP) { b.visP = r.visP; Reroll(b); }
        if (b.tiltSpd != r.tiltSpd) { b.tiltSpd = r.tiltSpd; b.tiltVel = r.tiltSpd; }
        b.tiltMin = r.tiltMin; b.tiltMax = r.tiltMax;
        if (b.sprSpd != r.sprSpd) { b.sprSpd = r.sprSpd; b.sprVel = r.sprSpd; }
        b.sprMin = r.sprMin; b.sprMax = r.sprMax;
        // 25b670(spawn / 60, travel)
        float sp = r.spawn / 60f;
        if (sp != b.spawn || r.trav != b.trav)
        {
            b.spawn = sp; b.trav = r.trav;
            for (int i = 0; i < b.e.Count; i++) { var x = b.e[i]; x.travel = r.trav == 0f ? 1f : 0f; b.e[i] = x; }
        }
        b.useRec = false;
    }

    // 256ef0 (type 2): record colour <- s_imageColorLaserbeam[+0x140] (row +0x30 code 0 -> 0, 255640), per-beam list of 11
    void Colours(Gimmick g, Beam b)
    {
        var c0 = Tab(0);
        b.col = c0; b.endA = c0.a / 255f;
        if (b.list.Length != 11) b.list = new Color32[11];
        for (int i = 0; i < 11; i++)
        {
            b.list[i] = Tab(ArcStageShow.ColourIndex(g.codes[i]));   // FUN_140255640 (code 1: the partner)
        }
        b.useRec = false;   // +0x1e9 = gimmick +0x148 > 0: only the skill path (260850) sets it, 0 in the MV
    }
    Color32 Tab(int i) { return i >= 0 && i < table.Length && i < 0x17 ? table[i] : table.Length > 0 ? table[0] : new Color32(255, 255, 255, 255); }

    // 25b420
    static void Reroll(Beam b)
    {
        for (int i = 0; i < b.e.Count; i++)
        {
            var x = b.e[i];
            if (b.mode == 1 || b.mode == 3) { x.mid = b.rng.U() * 0.8f + 0.1f; x.vis = b.rng.U() < b.visP; }
            else { x.mid = 0.5f; x.vis = true; }
            b.e[i] = x;
        }
    }

    // ------------------------------------------------------------------ per arcade frame
    // after each controller step (60 fps): rows the controller stopped (next record of the group, expiry) go off, then the beams
    void OnStep(double t)
    {
        if (this == null) return;
        foreach (var g in gims) if (g.on && !ArcStageShow.Running(g.id)) Off(g);
        foreach (var g in gims)
            foreach (var b in g.beams)
            {
                if (!b.on) continue;
                // 259550: the beam matrix from the node's current world (animated by the controller's sub motions)
                Matrix4x4 w;
                if (ArcStageShow.NodeWorld(b.node, out w)) { b.pos = w.GetColumn(3); b.axis = w.GetColumn(2); }
                Resize(b);
                // 259470
                b.spin += b.speed * b.spinSpd;
                if (b.spin > 360f) b.spin -= 360f;
                if (b.spin < 0f) b.spin += 360f;
                b.counter++;
                // 259d40
                if (b.sprSpd == 0f) b.sprCur = b.sprBase;
                else
                {
                    b.sprCur += b.sprVel;
                    if (b.sprCur < b.sprMin) { b.sprCur = b.sprMin; b.sprVel = b.sprSpd; }
                    if (b.sprMax < b.sprCur) { b.sprCur = b.sprMax; b.sprVel = -b.sprSpd; }
                }
                if (b.tiltSpd == 0f) b.tiltCur = b.tiltBase;
                else
                {
                    b.tiltCur += b.tiltVel;
                    if (b.tiltCur < b.tiltMin) { b.tiltCur = b.tiltMin; b.tiltVel = b.tiltSpd; }
                    if (b.tiltMax < b.tiltCur) { b.tiltCur = b.tiltMax; b.tiltVel = -b.tiltSpd; }
                }
                if (b.trav > 0f)
                    for (int i = 0; i < b.e.Count; i++)
                    {
                        var x = b.e[i];
                        if (x.travel <= 0f) { if (b.rng.U() < b.spawn) x.travel = b.trav; }
                        else { x.travel += b.trav; if (b.len < x.travel) x.travel = 0f; }
                        b.e[i] = x;
                    }
                // 259550: blink
                if (b.blink < 1) b.hidden = false;
                else { b.hidden = (b.counter % (b.blink * 2)) >= b.blink; if (b.hidden) Reroll(b); }
                // the arcade draws once per update (60 Hz); a frame of ours that ran k >= 1 updates shows the beam with the share
                // of them it was shown in (blink 1 at 30 fps: half, as the arcade's 60 Hz on / off averages over a 30 fps frame;
                // at 60 fps one update per frame: on / off as the arcade); a frame with no update keeps the last share
                if (b.fFrame != Time.frameCount) { b.fFrame = Time.frameCount; b.fTicks = 0; b.fShown = 0; }
                b.fTicks++; if (!b.hidden) b.fShown++;
                b.share = (float)b.fShown / b.fTicks;
                if (DiagTo > 0f && t >= DiagFrom && t <= DiagTo)   // test aid: the blink counter per controller step (stghook mode 10: LaserBeam +0x24c)
                    Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[ARCLASER] step t {0:F4} node {1} blink {2} cnt {3} hidden {4}", t, b.node, b.blink, b.counter, b.hidden ? 1 : 0));
            }
    }
    // 25b7f0: new entries {alpha 1, mid 0, visible, travel 1}
    static void Resize(Beam b)
    {
        while (b.e.Count < b.count) b.e.Add(new BeamE { alpha = 1f, mid = 0f, vis = true, travel = 1f });
        if (b.e.Count > b.count) b.e.RemoveRange(b.count, b.e.Count - b.count);
    }

    void Restart()
    {
        foreach (var g in gims)
        {
            Off(g); g.blinkOvr = 0;   // replay from 0: the ctor's state
            for (int i = 0; i < g.beams.Count; i++)
            {
                var o = g.beams[i];
                g.beams[i] = new Beam { node = o.node, pos = o.pos, axis = o.axis, rng = Rng.Seed((uint)(g.row * 7919 + i + 1)) };
            }
        }
        last = null;
    }

    // ------------------------------------------------------------------ draw (Camera.onPreCull: the camera fade is per camera)
    void Draw(Camera cam)
    {
        if (this == null || mesh == null) return;
        var root = transform;
        if ((cam.cullingMask & (1 << root.gameObject.layer)) == 0) return;
        vp.Clear(); vc.Clear(); vu.Clear(); vi.Clear();
        var cl = root.InverseTransformPoint(cam.transform.position);
        var camA = new Vector3(-cl.x, cl.y, cl.z);   // root local (Unity) -> arcade
        if (DiagTo > 0f && MvPlayer.TraceTime >= DiagFrom && MvPlayer.TraceTime <= DiagTo)   // the camera the fade sees (stghook mode 10: view +0x3d4)
            Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[ARCLASER] cam t {0:F4} {1} {2:F4} {3:F4} {4:F4}", MvPlayer.TraceTime, cam.name, camA.x, camA.y, camA.z));
        foreach (var g in gims)
            foreach (var b in g.beams)
                if (b.on && b.share > 0f && b.count > 0) Build(b, camA);
        if (vi.Count == 0) return;
        mesh.Clear();
        mesh.SetVertices(vp); mesh.SetColors(vc); mesh.SetUVs(0, vu); mesh.SetTriangles(vi, 0, false);
        mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 100000f);
        Graphics.DrawMesh(mesh, root.localToWorldMatrix, mat, root.gameObject.layer, cam, 0, null, ShadowCastingMode.Off, false);
    }

    static Vector3 Rot(Vector3 v, Vector3 k, float rad)   // cdef0
    {
        float s = Mathf.Sin(rad), c = Mathf.Cos(rad), d = Vector3.Dot(k, v);
        return (v - k * d) * c + k * d + new Vector3(v.z * k.y - k.z * v.y, k.z * v.x - v.z * k.x, k.x * v.y - v.x * k.y) * s;
    }

    // per camera: the camera fade and the strips; the directions and their collision rays once per frame (Prep). Audit 12-05
    // part 3: every camera rebuilt them all (the stage display cameras too) and allocated a closure and two arrays per beam
    void Build(Beam b, Vector3 cam)
    {
        if (b.prep != Time.frameCount) { b.prep = Time.frameCount; b.prepOk = Prep(b); }
        if (!b.prepOk) return;
        int n = b.count;
        var start = b.pos;
        for (int i = 0; i < n; i++)
        {
            var x = b.e[i];
            // camera fade (2f2280 with radius 2): min(distance to the beam / 2, 1)
            var wd = b.W(x.d) - start;
            float ww = wd.sqrMagnitude, tcl = ww > 0f ? Mathf.Clamp01(Vector3.Dot(cam - start, wd) / ww) : 0f;
            float dist = (start + wd * tcl - cam).magnitude;
            x.alpha = dist <= 2f ? Mathf.Min(dist * 0.5f, 1f) : 1f;
            b.e[i] = x;
            Strip(b, i);
        }
        if (DiagTo > 0f && MvPlayer.TraceTime >= DiagFrom && MvPlayer.TraceTime <= DiagTo)
        {
            // test aid -arclaserdiag <from> <to> (song s): per beam the same fields stghook mode 10 logs on the arcade
            var sb = new System.Text.StringBuilder();
            sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture, "[ARCLASER] t {0:F4} node {1} pos {2:F4} {3:F4} {4:F4} axis {5:F5} {6:F5} {7:F5} len {8:F3} spin {9:F4} tilt {10:F4} spr {11:F4} count {12} mode {13} speed {14:F3} spinSpd {15:F3} e",
                MvPlayer.TraceTime, b.node, b.pos.x, b.pos.y, b.pos.z, b.axis.x, b.axis.y, b.axis.z, b.len, b.spin, b.tiltCur, b.sprCur, b.count, b.mode, b.speed, b.spinSpd);
            for (int i = 0; i < n; i++) sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture, " [{0:F4} {1:F4} {2:F4}]", b.e[i].d.x, b.e[i].d.y, b.e[i].d.z);
            Debug.Log(sb.ToString());
        }
    }

    // the beam's frame and directions this frame (collision included); false: nothing to draw
    bool Prep(Beam b)
    {
        Resize(b);
        // 259550 -> 259340 / 259240: start, end = start + axis * len; the length becomes |end - start| (unit axis: unchanged)
        var delta = b.axis * b.len;
        float L = delta.magnitude; if (L <= 0f) return false;
        var dn = delta / L;
        // 2fca00 shortest arc (0,0,1) -> dn, f4150 rows; frame rows R0..R2 (row vectors: p = x R0 + y R1 + z R2 + start)
        Vector4 q;
        float dt = dn.z;
        if (Mathf.Abs(dt) <= 0.99999f) { float X = dt + dt + 2f, r = 1f / Mathf.Sqrt(X); q = new Vector4(-dn.y * r, dn.x * r, 0f, X * 0.5f * r); }
        else if (dt <= 0f) q = new Vector4(0f, 1f, 0f, 0f);   // the 180 deg case of 2fca00 (axis (0, 1, 0) for (0, 0, 1))
        else q = new Vector4(0f, 0f, 0f, 1f);
        float qx = q.x, qy = q.y, qz = q.z, qw = q.w;
        var R0 = b.R0 = new Vector3(1f - 2f * (qz * qz + qy * qy), 2f * (qw * qz + qy * qx), 2f * (qz * qx - qw * qy));
        var R1 = b.R1 = new Vector3(2f * (qy * qx - qw * qz), 1f - 2f * (qz * qz + qx * qx), 2f * (qw * qx + qz * qy));
        var R2 = b.R2 = new Vector3(2f * (qw * qy + qz * qx), 2f * (qz * qy - qw * qx), 1f - 2f * (qy * qy + qx * qx));
        // 259fe0: directions
        int n = b.count;
        if (b.mode >= 0 && b.mode < 2)
        {
            float tr = b.tiltCur * 0.017453294f, s = Mathf.Sin(tr) * L, c = Mathf.Cos(tr) * L;
            var d0 = new Vector3(-1f, 1f, 0f).normalized * s + new Vector3(0f, 0f, c);
            d0 = Rot(d0, Vector3.forward, b.spin * 0.017453294f);
            float step = b.sprCur / n * 0.017453294f;
            for (int i = 0; i < n; i++) { var x = b.e[i]; x.d = i == 0 ? d0 : Rot(b.e[i - 1].d, Vector3.forward, step); b.e[i] = x; }
        }
        else if (b.mode >= 2 && b.mode < 4)
        {
            float a = 0f, step = 0f;
            if (n > 1) { a = b.sprCur * 0.5f * -0.017453294f; step = b.sprCur / (n - 1) * 0.017453294f; }
            for (int i = 0; i < n; i++) { var x = b.e[i]; x.d = Rot(Vector3.forward, Vector3.up, a) * L; a += step; b.e[i] = x; }
        }
        else return false;   // other modes keep their old directions in the arcade (none in the data)
        var start = b.pos;
        if (ArcStageCollision.Has)
            // 25a545-25a6af: ray start -> W(d) through the collision world; on a hit d = the hit in the beam frame (2f31d0 inverse)
            for (int i = 0; i < n; i++)
            {
                var x = b.e[i]; Vector3 h;
                if (!ArcStageCollision.Ray(start, b.W(x.d) - start, out h)) continue;
                var r = h - b.pos;
                x.d = new Vector3(Vector3.Dot(r, R0), Vector3.Dot(r, R1), Vector3.Dot(r, R2));
                b.e[i] = x;
            }
        return true;
    }
    static readonly float DiagFrom = DiagArg(0), DiagTo = DiagArg(1);
    static float DiagArg(int k)
    {
        var a = CmdArgs.All; int i = System.Array.IndexOf(a, "-arclaserdiag"); float v;
        return i >= 0 && i + 1 + k < a.Length && float.TryParse(a[i + 1 + k], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) ? v : -1f;
    }

    // 25a860: 18 vertices, 48 indices per beam
    readonly Vector3[] P9 = new Vector3[9];
    void Strip(Beam b, int i)
    {
        var x = b.e[i];
        var D = x.d;
        if (b.trav > 0f) D = D.normalized * x.travel;
        // colours: list colour (or the record colour), x the light object's colour (white = no change, 259aa0)
        var c = !b.useRec && i < b.list.Length ? b.list[i] : b.col;
        byte a0 = c.a, ae = (byte)Mathf.Min(b.endA * 255f, 255f);
        float f = x.alpha * b.share;
        if (f < 1f) { a0 = (byte)(c.a / 255f * f * 255f); ae = (byte)(ae / 255f * f * 255f); }
        var cs = new Color32(c.r, c.g, c.b, a0);
        var ce = new Color32(c.r, c.g, c.b, ae);
        float m = x.mid;
        var cm = new Color32((byte)((ce.r / 255f - cs.r / 255f) * m * 255f + cs.r), (byte)((ce.g / 255f - cs.g / 255f) * m * 255f + cs.g),
                             (byte)((ce.b / 255f - cs.b / 255f) * m * 255f + cs.b), (byte)(((ce.a - cs.a) / 255f * m + cs.a / 255f) * 255f));
        if (!x.vis) cs = ce = cm = new Color32(0, 0, 0, 0);   // 0x140b632e8
        var M = D * m;
        float wm = (b.mode == 1 || b.mode == 3) ? 0f : (b.w1 - b.w0) * m + b.w0;
        if (DiagTo > 0f && MvPlayer.TraceTime >= DiagFrom && MvPlayer.TraceTime <= DiagTo)   // against stghook mode 7's strip vertex dump
            Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[ARCLASER] strip t {0:F4} {1} beam {2} vis {3} cs {4} {5} {6} {7} cm {8} {9} {10} {11} ce {12} {13} {14} {15} mid {16:F3} w0 {17:F4} wm {18:F4} w1 {19:F4}",
                MvPlayer.TraceTime, b.node, i, x.vis, cs.r, cs.g, cs.b, cs.a, cm.r, cm.g, cm.b, cm.a, ce.r, ce.g, ce.b, ce.a, m, b.w0, wm, b.w1));
        int bs = vp.Count;
        for (int pl = 0; pl < 2; pl++)
        {
            var ax = pl == 0 ? Vector3.up : Vector3.right;   // plane 1 offsets along local Y, plane 2 along local X
            var P = P9;
            P[0] = Vector3.zero; P[1] = ax * b.w0; P[2] = -ax * b.w0; P[3] = M; P[4] = M + ax * wm; P[5] = M - ax * wm; P[6] = D; P[7] = D + ax * b.w1; P[8] = D - ax * b.w1;
            for (int k = 0; k < 9; k++)
            {
                var w = b.W(P[k]);
                vp.Add(new Vector3(-w.x, w.y, w.z));
                vc.Add(k < 3 ? cs : k < 6 ? cm : ce);
                vu.Add(new Vector2(k % 3 == 0 ? 0.5f : k % 3 == 1 ? 0f : 1f, 1f - (k < 3 ? 0f : k < 6 ? m : 1f)));
            }
            foreach (var s in Idx) vi.Add(bs + pl * 9 + s);
        }
    }

    void OnDestroy()
    {
        Camera.onPreCull -= Draw;
        ArcStageCollision.Clear();
        ArcStageShow.RowStarted -= OnStart;
        ArcStageShow.Stepped -= OnStep;
        ArcStageShow.Restarted -= Restart;
        if (mesh != null) Destroy(mesh);
        if (mat != null) Destroy(mat);
        if (tex != null) Destroy(tex);
    }
}
