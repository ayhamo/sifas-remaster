using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;
using UnityEngine.Playables;

// Arcade stage show (with -arcstage, on top of ArcStageModel's static model): the stage's gimmick controller driven by the song's
// stage cues, the motion.pac clips it starts (node and material animation) and the spot intensity (fades, blink).
// Data: notes/arcade_stage/tools/arc_stage_show.py writes <dir>/<stage>/show.json and cues_<live>.json next to arcstage.json.
// Port of ll3.exe ll3::stage::StageGimmickController (Ghidra, notes/arcade_stage/README.md "Show"; function names below):
//   receive_gimmickEvent FUN_14013f8b0 -> FUN_140260730: every gimmick whose group (row +0xc) is the cue's slot is stopped and
//     reset to its row (FUN_140255e30), the type's traverser filter decides (and sets speed / colour / spot params), the passing
//     ones start (FUN_1402605c0 / FUN_1402558b0, duration) and move to the end of the active list, then the traverser's apply.
//   update FUN_14025f3a0: per active gimmick FUN_140255440 (expiry FUN_140256450, spot fade FUN_1400c98c0 and blink
//     FUN_140254c60 / FUN_140257770, motion steps), then per gimmick FUN_1402556b0 -> FUN_140257290 (main motion evaluated, tint).
//   motions: bmarc keys FUN_140365f50 / FUN_14031cdf0 (linear, step = previous key), materials FUN_14031d2c0 (single-key tracks
//     at every evaluation on the stage: player +0x61 = 1, see Eval), 120 frames per song second (two steps of the 60 fps
//     frame); a removed motion leaves its last values (FUN_1402e6550 only unlinks it).
// Handled here: 0xC9 light (LightGimmickTraverser FUN_14013fc80), 0xCA / 0xCF motion (Stage::GimmickTraverser: all), 0xD4 spot
// (SpotLightGimmickTraverser FUN_1401402b0 / FUN_140140430), rows of type 1 (animation) and 3 (spot: main motion, sub motions,
// intensity), 0xD0 monitor (MonitorGimmickTraverser FUN_14013fd60) and 0xD2 laser (LaserGimmickTraverser FUN_14013ff90 /
// FUN_140140090: sub motions of the type-2 rows) as the controller's part; their renderers (ArcStageScreens, ArcStageLasers) follow
// the rows' run state (Running) and the hooks RowStarted / Stepped / Restarted; 0xCB-0xCE effects (EffectGimmickTraverser
// FUN_14013fd60, EffectFollowGimmickTraverser FUN_14013fe50, EffectFallGimmickTraverser FUN_14013fef0: effect id and colour code)
// and the effect rows (type 4) the 0xCF records start, drawn by ArcStageEffects (RowStarted, EffectId, CodeIndex); record 299
// (gate2 rows, Gate2). Exposed, not rendered: Intensity for the spot-volume renderers.
// Frame order (hooked): gimmick updates, the model's motion step, tint (see Step). UV offset: ll3model's VS adds vTexCoordOfs to
// TEXCOORD0 (scale 1, as hooked on the st104 draws), the same as ArcStage.shader. Onload rows: not started in a live (see LateUpdate).
// Spot rows (FUN_140257a20): one ll3::VolumeLight per head node. With row byte 0x52 != 1 (every st104 row) it takes a scene spot
// light (FUN_14011d0f0(3, 3, 0), a growing list, never -1) and FUN_14025d630 builds no cone mesh (only when that index is < 0), so
// st104 draws no VolumeLight cones; the scene spot lights' lit term and their shafts (the light's own volume, FUN_14030f060):
// ArcStageSpots (slots of ArcStage.shader, ArcShaft.shader).
// Clip tracks whose node is not in the stage model (st104: 150, moving heads / par lights / laser machines numbered past the
// model's) are skipped; the material binder FUN_1402e6140 returns 0xffff and skips the same way, and so does the node binder (SkeletonAnimator ctor
// FUN_14034e0d0: name hash + strcmp lookup FUN_1402e5f40, first match, 0xffff -> no channel for that clip entry). st104 has no
// ANVS (node visibility) track.
public class ArcStageShow : MonoBehaviour
{
    // ---- show.json / cues_<live>.json (arc_stage_show.py)
    [Serializable] class NodeRec { public string name; public int parent, axis; public float[] t, q, s; }
    [Serializable] class TrackRec { public string target; public int pid, n; public float[] f, v; public int[] step, bez; public float[] h; }
    [Serializable] class ClipRec { public string name; public float frames; public TrackRec[] nodes, mats, vis; }
    [Serializable] class RowRec
    {
        public int id, gate1, gate2, group, head, sub, type, color, tint, ef, mode, onload, keep;
        public string name, anim, attach; public float[] vol; public int[] volb;
    }
    [Serializable] class ShowFile
    {
        public int v; public string stage; public NodeRec[] nodes; public ClipRec[] clips; public RowRec[] gimmicks;
        public float[] emission, spot, laser, image; public int[] matModel, order; public string[] modelMats;
    }
    [Serializable] class CueRec { public double t; public float dur; public int type, frame, len, track; public int[] pay; }
    [Serializable] class AppealRec { public double t; public int frame, slot, len; }
    [Serializable] class SongFile
    {
        public int v, music, live, group, threshold, partner, muse, appealStep, appealNeed; public string stage; public double tick0, offset, bpm;
        public CueRec[] cues; public AppealRec[] appeals;
    }
    [Serializable] class MeshRec { public string name, node; public int mat; public float[] rw; }   // rw: node-local mesh (arcstage.bin v5, ArcStageModel.RestMatrix)
    [Serializable] class StageMeshes { public MeshRec[] meshes; }

    // ---- public API (monitor / laser / effect renderers)
    public struct GimmickEvent
    {
        public double time;      // song seconds (director time)
        public float duration;   // seconds (FUN_14013f8b0: length above the threshold + 34 ms)
        public int type;         // record type 0xC9..0xD4
        public int slot;         // gimmick group it addresses (receive_gimmickEvent)
        public byte[] args;      // record payload
        public int track;        // scene_stage timeline track (kind 3) sub: 1, or 2 (played once the controller flag +0x1d is set)
        public int frame1;       // the arcade record's frame + 1 (its start ms, see LenUs); 0: not an arcade record (the time is used)
    }
    static readonly List<GimmickEvent> events = new List<GimmickEvent>();
    public static IReadOnlyList<GimmickEvent> Events { get { return events; } }
    // raised once per cue as playback passes it (also while catching up after a seek, with the cue's own time)
    public static event Action<GimmickEvent> Dispatched;
    public static bool On { get { return cur != null; } }
    // renderer hooks: a monitor / laser row passed its traverser and started (after the traverser's apply; the renderer sets its own
    // fields from the record), the controller finished one 60 fps step (song seconds), the controller replays from 0 (backward seek)
    public static event Action<int, GimmickEvent> RowStarted;
    public static event Action<double> Stepped;
    public static event Action Restarted;
    // the song's group type for the colour codes (FUN_140255640: 0 = muse, 1 = Aqours / Nijigasaki), and code -> colour table index
    public static int GroupType { get { return cur != null && cur.song.muse != 0 ? 0 : 1; } }
    public static int ColourIndex(int code) { return cur != null ? cur.ColorIndex(code) : 0; }
    // a node's current world matrix in the arcade Y-up world (bml_axisNode applied: (x, y, z) -> (x, z, -y) of the model space), as
    // arc_stage_fx_export.py writes the laser nodes' rest pose; from the current local poses (valid inside Stepped)
    public static bool NodeWorld(string name, out Matrix4x4 w)
    {
        w = Matrix4x4.identity;
        int n; if (cur == null || !cur.nodeIx.TryGetValue(name, out n)) return false;
        var m = Matrix4x4.identity;
        for (int i = n; i >= 0; i = cur.parent[i]) if (!cur.axis[i]) m = Matrix4x4.TRS(cur.nT[i], cur.nQ[i], cur.nS[i]) * m;
        w = Ay * m;
        return true;
    }
    static readonly Matrix4x4 Ay = new Matrix4x4(new Vector4(1, 0, 0, 0), new Vector4(0, 0, -1, 0), new Vector4(0, 1, 0, 0), new Vector4(0, 0, 0, 1));
    public static double Time { get { return cur != null ? cur.simT : 0; } }
    // gimmick row ids of a slot (row +0xc group), in table order
    public static int[] SlotRows(int slot)
    {
        var l = new List<int>(); if (cur != null) foreach (var g in cur.gims) if (g.row.group == slot) l.Add(g.row.id);
        return l.ToArray();
    }
    // the id (row +0) of the gimmick table's row at an index (table order, as arc_stage_fx_export.py numbers its rows); -1 if none
    public static int RowIdAt(int index) { return cur != null && index >= 0 && index < cur.gims.Count ? cur.gims[index].row.id : -1; }
    // the row's own colour code (+0x30)
    public static int RowCode(int rowId) { var g = cur != null ? cur.Find(rowId) : null; return g != null ? g.row.color : 0; }
    // row +0x6a (gimmick +0x13a) = 1: the traversers leave the row's colour as it is
    public static bool Keep(int rowId) { var g = cur != null ? cur.Find(rowId) : null; return g != null && g.row.keep == 1; }
    // the row starts with the stage in the offscreen renderer (onload flag; in a live never, only with -arcstageonload: see LateUpdate)
    public static bool StartsOnLoad(int rowId) { var g = cur != null ? cur.Find(rowId) : null; return g != null && OnLoad && g.row.onload == 1; }
    public static bool Running(int rowId) { var g = cur != null ? cur.Find(rowId) : null; return g != null && g.state != 0; }
    // the order of the row's last start (0: never started): later starts bind later (ArcStageScreens)
    public static long StartSeq(int rowId) { var g = cur != null ? cur.Find(rowId) : null; return g != null ? g.startSeq : 0; }
    long startN;
    // effect rows (type 4): the effect id (+0x128) and the colour table index of the colour code (+0x100 through FUN_140255640)
    public static int EffectId(int rowId) { var g = cur != null ? cur.Find(rowId) : null; return g != null ? g.ef : 0; }
    public static int CodeIndex(int rowId) { var g = cur != null ? cur.Find(rowId) : null; return g != null && g.code != 0 ? cur.ColorIndex(g.code) : -1; }
    // the stage model's node names that start with a prefix (strncmp with the prefix length), in node order
    public static List<string> NodesStarting(string prefix)
    {
        var l = new List<string>(); if (cur == null || string.IsNullOrEmpty(prefix)) return l;
        foreach (var n in cur.sf.nodes) if (n.name.StartsWith(prefix, StringComparison.Ordinal) && !l.Contains(n.name)) l.Add(n.name);
        return l;
    }
    // spot intensity (+0x230, the volume / projection strength, FUN_140257290 -> sub object +0x310)
    public static float Intensity(int rowId) { var g = cur != null ? cur.Find(rowId) : null; return g != null && g.state != 0 ? g.fVal : 0; }
    // the row's colour (+0x140 index into s_imageColorSpotlight / Laserbeam / Emission, FUN_140256ef0 / FUN_140257290)
    public static Color RowColor(int rowId, string table)
    {
        var g = cur != null ? cur.Find(rowId) : null; if (g == null) return Color.white;
        var a = table == "spot" ? cur.sf.spot : table == "laser" ? cur.sf.laser : table == "image" ? cur.sf.image : cur.sf.emission;
        int i = g.colorIdx < 23 ? g.colorIdx : 0;
        return new Color(a[i * 4], a[i * 4 + 1], a[i * 4 + 2], a[i * 4 + 3]);
    }
    public static int Slot(int type, byte[] p)
    {
        switch (type)
        {
            // FUN_14013f8b0 drops 0xC9 with payload[0] > 6, 0xCA with payload[0] outside 1..11, 0xCC with payload[4] outside 1..11
            // and 0xCF with payload[0] outside 1..5 (the record payload starts at record +0x10)
            case 0xC9: return p[0] > 6 ? -1 : p[0];
            case 0xCA: return p[0] < 1 || p[0] > 11 ? -1 : p[0] + 0x3c;
            case 0xCB: return 8;
            case 0xCC: return p[4] < 1 || p[4] > 11 ? -1 : p[4] + 0x2c;
            case 0xCD: return 10;
            case 0xCE: return 0x21;
            case 0xCF: return p[0] < 1 || p[0] > 5 ? -1 : p[0] + 0xb;
            case 0xD0: return 11;
            // FUN_14013f8b0: 0xD2 / 0xD4 records with payload[0] > 1 or payload[1] > 3 are dropped
            case 0xD2: return p[0] > 1 || p[1] > 3 ? -1 : 0x11 + p[1] + 4 * p[0];
            case 0xD4: return p[0] > 1 || p[1] > 3 ? -1 : 0x19 + p[1] + 4 * p[0];
        }
        return -1;
    }

    static ArcStageShow cur;
    const float Dt = 1f;                 // controller step: one 60 fps frame
    const double Tick = 1.0 / 60.0;

    class Track { public bool mat; public int target, pid, n; public float[] f, v, h; public bool[] step, bez; public int k; }
    class Clip { public string name; public float frames; public Track[] tracks; public bool hasMat; }
    // restore: motion +0x60 (FUN_1402f2600 from the create params +0x24): FUN_140260db0's r9b, 1 for the sub motions and a type-3
    // row's prefix + "04", else (FUN_140260c10) row +0x68 mode 0 or 3. On an unlink with it set, the animators' detach slots put the
    // channels back: SkeletonAnimator 34e7a0 the bound nodes' rest T / R / S, MaterialAnimator 31d590 (pid 4..10 tracks) the
    // material's own values (FUN_1402fac60)
    class Motion { public Clip clip; public float time, speed = 1; public bool loop, restore; }
    class Gim
    {
        public RowRec row; public int state; public double rem; public bool timed;
        public float speed = 1, fadeIn, fadeOut = 8; public int period, blinkMode, code, colorIdx;
        public int mode, ef;   // ef: +0x128, the effect id (row +0x58, the 0xCB-0xCE traversers replace it)
        public long startSeq;   // order of the last start (StartG): a monitor row binds its target at each start (263370)
        public Clip mainClip; public Clip[] subClips = new Clip[4]; public bool main04;   // main04: the type-3 prefix + "04" clip
        public Motion main; public Motion[] subs = new Motion[4]; public bool[] subOn = new bool[4]; public bool mainOn;
        public float fFrom = 1, fVal = 1, fTo = 1, fTime, fDur; public bool fChanged = true, fFirst = true;   // +0x22c fade
        public int bMode, bCount, bPeriod, bHead; public bool bOn, bChanged, bFirst;                       // +0x200 blink
        public List<int[]> mainMats = new List<int[]>();   // (pid, model material, base modifier rgba) of the main clip (+0x1b8)
    }
    class MatState { public Vector2 uv, scl = Vector2.one; public byte[] mod = new byte[4]; public Vector4 emis; public bool dirty = true; }   // scl: MATE +0x30 (ArcStageModel _UVOfs.zw)

    ShowFile sf; SongFile song;
    PlayableDirector director;
    readonly List<Gim> gims = new List<Gim>();
    readonly List<Gim> active = new List<Gim>();       // +0x2c8: started order (a start moves the gimmick to the end)
    readonly List<Motion> anim = new List<Motion>();   // the model's motion list (add order)
    readonly Dictionary<string, Clip> clips = new Dictionary<string, Clip>();
    readonly Dictionary<string, int> nodeIx = new Dictionary<string, int>();
    // nodes
    Vector3[] nT, nS, rT, rS; Quaternion[] nQ, rQ; Matrix4x4[] restW, curW; int[] parent; bool[] axis, moved;
    ArcStageSkin skin;
    bool nodesDirty;
    // materials
    MatState[] ms; MatState[] baseMs; List<Material>[] unityMats;
    // meshes
    Transform[] meshT; int[] meshNode; bool[] meshMoves, meshLocal;   // meshLocal: node-local vertices (v5 "rw"), else baked at the rest world
    Matrix4x4[] meshRw;   // a v5 mesh whose node name resolves to another node (st108's two kanban_01): its own rest matrix, see Build
    int cueIx; double simT; long tickN; bool started;
    double lastDir = -1;
    static readonly Matrix4x4 Mc = new Matrix4x4(new Vector4(-1, 0, 0, 0), new Vector4(0, 0, -1, 0), new Vector4(0, 1, 0, 0), new Vector4(0, 0, 0, 1));
    static readonly Matrix4x4 McI = Mc.transpose;   // Mc: arcade model space -> Unity axes, u = (-x, z, -y) (arc_stage_export.py M)
    static readonly int idMod = Shader.PropertyToID("_Mod"), idEmis = Shader.PropertyToID("_MatEmis"), idUv = Shader.PropertyToID("_UVOfs");

    // by row id, the first row of an id (as the scan of the table was); the renderers ask per row and frame (audit 12-05 part 3)
    readonly Dictionary<int, Gim> byId = new Dictionary<int, Gim>();
    Gim Find(int id) { Gim g; return byId.TryGetValue(id, out g) ? g : null; }

    // ArcStageModel.Build, last step: root = the "ArcadeStage" root (mesh objects in arcstage.json meshes order)
    public static void Attach(GameObject host, Transform root, string dir, Transform live)
    {
        var showPath = Path.Combine(dir, "show.json");
        if (!File.Exists(showPath)) { Debug.Log("[ARCSTAGE] no show.json in " + dir + ": static stage only"); return; }
        // the song's cues: the stage's own cues_<live>.json, else the song's songs/cues_<live>.json (the same cues for every stage:
        // the arcade dispatches the song's records through the chosen stage's gimmick table; README "Any song on any stage")
        // a SIFAS-only song (ArcStageModel.SifasShow, DESIGN.md section 8) has no arcade cues: the controller starts with none and
        // ArcSifShow adds the records it makes from the song's own SIFAS stage timeline (AddCue)
        bool sif = ArcStageModel.SifasShow;
        var cuePath = sif ? null : ArcStageModel.CuesFile(dir, ArcDance.LiveId);
        if (cuePath == null && !sif) { Debug.LogWarning("[ARCSTAGE] no cues_" + ArcDance.LiveId + ".json in " + dir + " or " + ArcStageModel.SongsDir + ": static stage only (arc_stage_show.py song <music> " + ArcDance.LiveId + ")"); return; }
        var d = live != null ? live.GetComponent<PlayableDirector>() : null;
        if (d == null) { Debug.LogError("[ARCSTAGE] show: no PlayableDirector on Live"); return; }
        var c = host.AddComponent<ArcStageShow>();
        c.stageDir = dir;
        try
        {
            var sng = sif ? SifasSong(dir) : JsonUtility.FromJson<SongFile>(File.ReadAllText(cuePath));
            c.Build(showPath, sng, sif ? "the SIFAS timeline (ArcSifShow)" : cuePath, Path.Combine(dir, "arcstage.json"), root, d); cur = c;
        }
        catch (Exception e) { Debug.LogError("[ARCSTAGE] show " + dir + ": " + e); Destroy(c); return; }
        if (sif)
        {
            // the mapping SIFAS stage timeline -> this stage's rows, before ArcStageSpots / Screens / Lasers / Effects attach (they
            // read Events at their Attach); its timeline: the _03 MV's (SifasSource, set by MvPlayer), else the playing one
            try { ArcSifShow.Attach(c, ArcDance.LiveId, SifasSource != null ? SifasSource : d); }
            catch (Exception e) { Debug.LogError("[ARCSTAGE] SIFAS show of live " + ArcDance.LiveId + " on " + dir + ": " + e); }
            return;
        }
        try { ArcStageDress.Attach(host, cuePath, d); }   // dress event 16.1.70 (outfit illumination fade)
        catch (Exception e) { Debug.LogError("[ARCSTAGE] dress " + cuePath + ": " + e); }
    }

    // ---- SIFAS-only songs (DESIGN.md section 8): the song record without cues, as the file
    // {"v":1,"music":0,"live":N,"tick0":0,"offset":0,"threshold":10,"bpm":0,"partner":0,"muse":0,"cues":[]}: group type 1, partner 0
    // (code 1 -> colour index 0), bpm 0 (no beat period: see Accept 0xD4) until ArcSifShow sets them (SetGroupType / SetPartner /
    // SetSong); no appeals, so the branch never turns (track 1 only)
    static SongFile SifasSong(string dir)
    {
        return new SongFile { v = 1, music = 0, live = ArcDance.LiveId, tick0 = 0, offset = 0, threshold = 10, partner = 0, muse = 0, bpm = 0, cues = new CueRec[0], appeals = null };
    }
    // the director whose timeline ArcSifShow reads for a SIFAS-only song: the _03 MV's (only _03 carries the song's own light
    // show; _01 has penlights, _02 a generic hall), set by MvPlayer around ArcStageModel.Attach when another MV plays, else null
    // (the playing director). Never played.
    public static PlayableDirector SifasSource;

    // ---- API for ArcSifShow (records made at runtime; the controller is the same as for the arcade's own cues)
    // the running show (null without one)
    public static ArcStageShow Current { get { return cur; } }
    // the stage folder (stagelink.json, show.json, arcfx.json there)
    public string StageDir { get { return stageDir; } }
    string stageDir;
    // true when the show was built without a cue file (a SIFAS-only song): only then are the calls below meant to be used
    public bool Synthetic { get { return song != null && song.music == 0; } }
    // the cue file's song: arcade music id, group (s_music_datas +0x10), and the clock of its records (cue t = frame / 60 +
    // tick0 - offset; arc_stage_show.py song_cues) for record lists read from other files (ArcStageMovie)
    public int Music { get { return song != null ? song.music : 0; } }
    public int Group { get { return song != null ? song.group : 0; } }
    public double RecordTime(int frame) { return song != null ? frame / 60.0 + song.tick0 - song.offset : frame / 60.0; }
    // the song time of a live clock value (Context [6] +8, ms; record frame f plays at clock f x 1000 / 60) and the score's tick0
    // (s): the clock reads s_music_datas +0x7c / 1000 - tick0 x 1000 at the live start (ArcStageMovie, stghook mode 13)
    public double ClockTime(double ms) { return song != null ? ms / 1000.0 + song.tick0 - song.offset : ms / 1000.0; }
    public double Tick0 { get { return song != null ? song.tick0 : 0; } }
    // the song's colour parameters: partner = the colour table index code 1 stands for (FUN_140255640: Context +0x308; the
    // arcade's chara id, 1..9 muse / 11..19 Aqours, is the table index), muse = group type 0 (codes 11..19 -> indices 1..9;
    // else 11..19 as is, 20 / 21 -> 21 / 22), bpm = the blink period base of 0xD4 records with a negative period (3600 / bpm
    // frames per beat; bpm <= 0 keeps the current one). Replays the show from 0 (colours are resolved at starts).
    public void SetSong(int partner, bool muse, double bpm)
    {
        song.partner = partner; song.muse = muse ? 1 : 0; if (bpm > 0) song.bpm = bpm;
        Restart(); lastDir = -1;
    }
    public int Partner { get { return song.partner; } }
    public bool Muse { get { return song.muse != 0; } }
    // adds one record (the arcade's stage record: type 0xC9..0xD4 with its payload bytes from record +0x10, or 299 with payload
    // int 0 = the gate2 value), started at song time t (director seconds) for dur seconds (<= 0: no end, as an untimed start);
    // track 1 (track 2 plays only after the branch, which a SIFAS song never takes). Records stay in time order (one at the same
    // time as others goes after them). A record at or before the controller's time replays the show from 0. The payload is
    // padded with zeros to 30 bytes (the traversers read up to [29]).
    public void AddCue(double t, float dur, int type, byte[] pay, int track = 1)
    {
        var p = pay ?? new byte[0];
        if (p.Length < 30) { var q = new byte[30]; Array.Copy(p, q, p.Length); p = q; }
        var e = new GimmickEvent { time = t, duration = dur, type = type, slot = Slot(type, p), args = p, track = track };
        int i = events.Count; while (i > 0 && events[i - 1].time > t) i--;
        events.Insert(i, e);
        if (started && t <= simT + 1e-9) { Restart(); lastDir = -1; }
    }
    // adds records (slot as given), each after the records already at its time (a stable merge by time); replays from 0 when
    // the controller has started and one of them is at or before its time
    public void AddCues(IList<GimmickEvent> cues)
    {
        if (cues == null || cues.Count == 0) return;
        var add = new List<GimmickEvent>(cues.Count);   // stable insertion sort by time (the given order within a time)
        foreach (var e in cues) { int j = add.Count; while (j > 0 && add[j - 1].time > e.time) j--; add.Insert(j, e); }
        var all = new List<GimmickEvent>(events.Count + add.Count);
        int a = 0;
        foreach (var e in events) { while (a < add.Count && add[a].time < e.time) all.Add(add[a++]); all.Add(e); }
        while (a < add.Count) all.Add(add[a++]);
        events.Clear(); events.AddRange(all);
        if (started && add[0].time <= simT + 1e-9) { Restart(); lastDir = -1; }
    }
    // the colour-code group type (FUN_140255640's Stage +0xf0: 0 = muse, codes 11..19 -> 1..9; else 11..19 as is, 20 / 21 ->
    // 21 / 22) in place of the song's muse flag; colours are resolved at starts, so a started show replays from 0
    public void SetGroupType(int type)
    {
        song.muse = type == 0 ? 1 : 0;
        if (started) { Restart(); lastDir = -1; }
    }
    // the colour table index code 1 resolves to (Context +0x308) for the starts from now on (rows already lit keep theirs)
    public void SetPartner(int colourIndex) { song.partner = colourIndex; }
    // removes every record (the show replays from 0)
    public void ClearCues() { events.Clear(); Restart(); lastDir = -1; }
    // the stage's gimmick rows (show.json gimmicks, table order): what a record can address (group = the slot a 0xC9..0xD4
    // record reaches through Slot(type, payload); gate2 >= 0 with group -1 = the rows record 299 with that value starts)
    public struct RowInfo
    {
        public int id, type, group, gate1, gate2, sub, head, color, tint, mode, onload, keep, ef;
        public string name, anim, attach;
    }
    public RowInfo[] Rows()
    {
        var l = new RowInfo[gims.Count];
        for (int i = 0; i < l.Length; i++)
        {
            var r = gims[i].row;
            l[i] = new RowInfo { id = r.id, type = r.type, group = r.group, gate1 = r.gate1, gate2 = r.gate2, sub = r.sub, head = r.head, color = r.color, tint = r.tint,
                mode = r.mode, onload = r.onload, keep = r.keep, ef = r.ef, name = r.name, anim = r.anim, attach = r.attach };
        }
        return l;
    }
    // a colour of the stage's tables (show.json emission / spot / laser / image, 23 RGBA entries each)
    public Color TableColor(string table, int index)
    {
        var a = table == "spot" ? sf.spot : table == "laser" ? sf.laser : table == "image" ? sf.image : sf.emission;
        if (a == null || index < 0 || index * 4 + 3 >= a.Length) return Color.white;
        return new Color(a[index * 4], a[index * 4 + 1], a[index * 4 + 2], a[index * 4 + 3]);
    }
    // the table index a colour code resolves to under the song's group type and partner (FUN_140255640)
    public int CodeToIndex(int code) { return ColorIndex(code); }

    void OnDestroy() { if (cur == this) { cur = null; events.Clear(); RowStarted = null; Stepped = null; Restarted = null; Dispatched = null; } }

    void Build(string showPath, SongFile songFile, string cuePath, string stagePath, Transform root, PlayableDirector d)
    {
        var ci = CultureInfo.InvariantCulture;
        director = d;
        sf = JsonUtility.FromJson<ShowFile>(File.ReadAllText(showPath));
        song = songFile;
        // a stage's own cues file names its stage; the song's cues file (songs/) has none and fits every stage
        if (!string.IsNullOrEmpty(song.stage) && song.stage != sf.stage) throw new Exception("cues are for " + song.stage + ", show is " + sf.stage);
        var sm = JsonUtility.FromJson<StageMeshes>(File.ReadAllText(stagePath));
        if (root.childCount != sm.meshes.Length) throw new Exception("stage root has " + root.childCount + " meshes, arcstage.json " + sm.meshes.Length);

        // nodes: rest local TRS, rest world (bml_axisNode as identity: the export's model space)
        int nn = sf.nodes.Length;
        nT = new Vector3[nn]; nS = new Vector3[nn]; nQ = new Quaternion[nn]; rT = new Vector3[nn]; rS = new Vector3[nn]; rQ = new Quaternion[nn];
        restW = new Matrix4x4[nn]; curW = new Matrix4x4[nn]; parent = new int[nn]; axis = new bool[nn]; moved = new bool[nn];
        nodeIx.Clear();
        for (int i = 0; i < nn; i++)
        {
            var r = sf.nodes[i];
            rT[i] = nT[i] = new Vector3(r.t[0], r.t[1], r.t[2]); rS[i] = nS[i] = new Vector3(r.s[0], r.s[1], r.s[2]);
            rQ[i] = nQ[i] = new Quaternion(r.q[0], r.q[1], r.q[2], r.q[3]);
            parent[i] = r.parent; axis[i] = r.axis != 0;
            if (!nodeIx.ContainsKey(r.name)) nodeIx[r.name] = i;
        }
        Worlds(restW, rT, rQ, rS);
        // materials: the model's, state from the player's materials (MATE values set by ArcStageModel)
        int nmm = sf.modelMats.Length;
        ms = new MatState[nmm]; baseMs = new MatState[nmm]; unityMats = new List<Material>[nmm];
        for (int i = 0; i < nmm; i++) { ms[i] = new MatState(); unityMats[i] = new List<Material>(); }
        var byUnity = new List<KeyValuePair<int, Material>>();   // (json material, Unity material): a cull-none mesh has its own copy
        meshT = new Transform[sm.meshes.Length]; meshNode = new int[sm.meshes.Length]; meshMoves = new bool[sm.meshes.Length]; meshLocal = new bool[sm.meshes.Length];
        for (int k = 0; k < sm.meshes.Length; k++)
        {
            meshT[k] = root.GetChild(k);
            meshLocal[k] = ArcStageModel.RestMatrix(sm.meshes[k].rw, out _);
            meshNode[k] = nodeIx.TryGetValue(sm.meshes[k].node, out var ni) ? ni : -1;
            var mr = meshT[k].GetComponent<MeshRenderer>();
            if (mr != null && mr.sharedMaterial != null && !byUnity.Exists(p => p.Value == mr.sharedMaterial)) byUnity.Add(new KeyValuePair<int, Material>(sm.meshes[k].mat, mr.sharedMaterial));
        }
        foreach (var kv in byUnity)
        {
            int mm = sf.matModel[kv.Key];
            unityMats[mm].Add(kv.Value);
            var mo = kv.Value.GetVector(idMod); var em = kv.Value.GetVector(idEmis);
            ms[mm].mod = new[] { B(mo.x), B(mo.y), B(mo.z), B(mo.w) }; ms[mm].emis = em;
            var uvv = kv.Value.GetVector(idUv); ms[mm].uv = new Vector2(uvv.x, uvv.y); ms[mm].scl = new Vector2(uvv.z, uvv.w);
        }
        for (int i = 0; i < nmm; i++) baseMs[i] = Copy(ms[i]);
        var firstMat = new Dictionary<string, int>();
        for (int i = 0; i < nmm; i++) if (!firstMat.ContainsKey(sf.modelMats[i])) firstMat[sf.modelMats[i]] = i;   // FUN_1402e6140: first match

        // clips
        var animatedNodes = new HashSet<int>();
        int nTracks = 0, unbound = 0, vis = 0;
        foreach (var c in sf.clips)
        {
            var tl = new List<Track>();
            foreach (var t in c.nodes)
            {
                if (!nodeIx.TryGetValue(t.target, out var ni)) { unbound++; continue; }
                tl.Add(Mk(t, false, ni)); animatedNodes.Add(ni);
            }
            bool hasMat = false;
            foreach (var t in c.mats)
            {
                hasMat = true;   // +0x24e: the clip has material animators (counted before the name lookup, FUN_140254d00)
                if (!firstMat.TryGetValue(t.target, out var mi)) { unbound++; continue; }
                tl.Add(Mk(t, true, mi));
            }
            vis += c.vis != null ? c.vis.Length : 0;
            nTracks += tl.Count;
            clips[c.name] = new Clip { name = c.name, frames = c.frames, tracks = tl.ToArray(), hasMat = hasMat };
        }
        if (vis > 0) Debug.LogWarning("[ARCSTAGE] show: " + vis + " visibility (ANVS) tracks not ported");
        // meshes that move: their node or an ancestor is animated
        for (int k = 0; k < meshNode.Length; k++)
            for (int n = meshNode[k]; n >= 0; n = parent[n]) if (animatedNodes.Contains(n)) { meshMoves[k] = true; break; }
        // check: the node-local meshes' exported rest matrices (rw) against this node chain's rest worlds (the moving ones are drawn
        // with the latter)
        // A mesh whose node name is shared by several nodes (st108: two kanban_01) resolves to the first one by name here, not to its
        // own node: it keeps v4's motion, the resolved node's delta on its exported rest matrix (Mc W W_rest^-1 Mc^-1 rw).
        int nLoc = 0, nOwn = 0; float rwDev = 0f;
        meshRw = new Matrix4x4[meshNode.Length];
        for (int k = 0; k < meshNode.Length; k++)
        {
            if (!meshLocal[k] || meshNode[k] < 0 || !ArcStageModel.RestMatrix(sm.meshes[k].rw, out var rw)) continue;
            var mine = Mc * restW[meshNode[k]] * McI; float dev = 0f;
            for (int i = 0; i < 16; i++) dev = Mathf.Max(dev, Mathf.Abs(mine[i] - rw[i]));
            if (dev > 1e-3f) { meshLocal[k] = false; meshRw[k] = rw; nOwn++; } else { nLoc++; rwDev = Mathf.Max(rwDev, dev); }
        }
        if (nLoc + nOwn > 0) Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[ARCSTAGE] show: {0} node-local meshes, rest matrix check max |d| {1:G3}; {2} on a node name shared with another node (own rest matrix, v4 motion)", nLoc, rwDev, nOwn));
        skin = ArcStageSkin.Load(Path.Combine(Path.GetDirectoryName(stagePath), "skin.bin"), meshT, nodeIx, restW);   // skinned meshes (none: null)

        // gimmicks (FUN_140254d00): main motion = the anim name, type 3: prefix + "04" (FUN_140260c10) when the stage has that clip,
        // else the anim name itself as for the other types (260d02: a null motion from 260db0 falls through to 260d36; st005's
        // spot_mot_LR / spot_mot_roof have no "04" clip: their heads stood at the rest pose, 30 deg low against the stghook mode 7
        // spot directions at 84 s, and lit an orange band on the floor); types 2 and 3: sub motions
        // prefix + "01".."03" (FUN_14025f570: row type - 2 < 2); the main clip's material tracks with the material's modifier at
        // construction (+0x1b8)
        foreach (var r in sf.gimmicks)
        {
            var g = new Gim { row = r, code = r.color };
            if (!string.IsNullOrEmpty(r.anim))
            {
                g.main04 = r.type == 3 && clips.TryGetValue(r.anim + "04", out g.mainClip);
                if (!g.main04) clips.TryGetValue(r.anim, out g.mainClip);
                if (r.type == 2 || r.type == 3) for (int s = 1; s <= 3; s++) clips.TryGetValue(r.anim + s.ToString("00"), out g.subClips[s]);
            }
            if (g.mainClip != null)
                foreach (var t in g.mainClip.tracks) if (t.mat) g.mainMats.Add(new[] { t.pid, t.target, Pack(baseMs[t.target].mod) });
            gims.Add(g);
            if (!byId.ContainsKey(g.row.id)) byId[g.row.id] = g;
        }
        events.Clear();
        branchAt = BranchOverride != null ? BranchOverride.Value : DefaultBranch(song);
        int nLoad = 0;   // frame-0 records repeated at the load (below), in record order
        foreach (var q in song.cues)
        {
            int tk = q.track == 0 ? 1 : q.track;   // files before the track field: track 1 only
            if (tk != 1 && (tk != 2 || branchAt < 0)) continue;   // track 2 only when the flag can turn 1 (see Dispatch)
            var p = new byte[q.pay.Length]; for (int i = 0; i < p.Length; i++) p[i] = (byte)q.pay[i];
            events.Add(new GimmickEvent { time = q.t, duration = q.dur, type = q.type, slot = Slot(q.type, p), args = p, track = tk, frame1 = q.frame + 1 });
            // a frame-0 record also plays at the stage's first update, before the song's lead-in (hooked, stghook mode 5 on st013
            // 360001: the gate-2 record 299 of frame 0 started rows 5, 6, 7, 12, 13 at controller clock -3096 ms (the load, song
            // time 0; duration the record's own 13.967 s), then again at clock 0 (song time tick0); 1430: rows 0, 1, 17, 18 at load)
            if (q.frame == 0 && q.t > 1e-6)
                events.Insert(nLoad++, new GimmickEvent { time = 0, duration = q.dur, type = q.type, slot = Slot(q.type, p), args = p, track = tk, frame1 = 1 });
        }
        int moving = 0; foreach (var b in meshMoves) if (b) moving++;
        // cues that address at least one row of this stage (a slot record: a row of its group, FUN_140260730; record 299: a row with
        // that gate2 and group -1, FUN_14013f6e0); 0 = the song's records find nothing here (another group's vocabulary)
        int addressed = 0;
        foreach (var e in events)
            foreach (var g in gims)
                if (e.type == 299 ? e.args != null && e.args.Length >= 4 && g.row.group == -1 && g.row.gate2 == BitConverter.ToInt32(e.args, 0) : e.slot >= 0 && g.row.group == e.slot) { addressed++; break; }
        Debug.Log(string.Format(ci, "[ARCSTAGE] show {0} live {1}: {2} clips ({3} tracks bound, {4} unbound), {5} gimmicks, {6} cues ({12} address a row), {7} of {8} meshes on animated nodes; partner colour {9}, group type {10}, branch {11}; cues from {13}",
            sf.stage, song.live, clips.Count, nTracks, unbound, gims.Count, events.Count, moving, meshT.Length, song.partner, song.muse != 0 ? "0 (muse)" : "1 (aqours)",
            branchAt < 0 ? "never" : branchAt.ToString("F3", ci) + " s" + (BranchOverride != null ? " (-arcstagebranch)" : ""), addressed, cuePath));
        Restart();
        lastDir = -1;
    }

    static Track Mk(TrackRec t, bool mat, int target)
    {
        var st = new bool[t.f.Length]; for (int i = 0; i < st.Length; i++) st[i] = t.step != null && i < t.step.Length && t.step[i] != 0;
        bool[] bz = null;   // bezier keys (st019): FUN_14031d5e0 / FUN_14031cdf0, handles [in n, out n] per key in t.h
        if (t.bez != null && t.h != null && t.h.Length == 2 * t.n * t.f.Length) { bz = new bool[t.f.Length]; for (int i = 0; i < bz.Length && i < t.bez.Length; i++) bz[i] = t.bez[i] != 0; }
        return new Track { mat = mat, target = target, pid = t.pid, n = t.n, f = t.f, v = t.v, step = st, bez = bz, h = bz != null ? t.h : null };
    }
    static byte B(float x) { return (byte)Mathf.Clamp(Mathf.RoundToInt(x * 255f), 0, 255); }   // the materials' own bytes back (exact)
    // FUN_14011c0c0 float -> byte: clamp to [0, 1], then the low byte of the float x * 0.99609375 + 32768 (one unit in the last
    // place = 1 / 256 there: round half to even of x * 255 in single precision)
    public static byte FloatByte(float x)
    {
        float c = x < 0f ? 0f : x > 1f ? 1f : x;
        float m = c * 0.99609375f;
        float v = m + 32768f;
        return (byte)(System.BitConverter.ToInt32(System.BitConverter.GetBytes(v), 0) & 0xff);
    }
    static int Pack(byte[] b) { return b[0] | (b[1] << 8) | (b[2] << 16) | (b[3] << 24); }
    static MatState Copy(MatState m) { return new MatState { uv = m.uv, scl = m.scl, mod = (byte[])m.mod.Clone(), emis = m.emis }; }

    void Restart()
    {
        for (int i = 0; i < nT.Length; i++) { nT[i] = rT[i]; nQ[i] = rQ[i]; nS[i] = rS[i]; }
        nodesDirty = true;
        for (int i = 0; i < ms.Length; i++) { ms[i] = Copy(baseMs[i]); ms[i].dirty = true; }
        active.Clear(); anim.Clear();
        foreach (var g in gims)
        {
            g.state = 0; g.speed = 1; g.fadeIn = 0; g.fadeOut = 8; g.period = 0; g.blinkMode = 0; g.code = g.row.color; g.ef = g.row.ef;
            g.main = g.mainClip != null ? new Motion { clip = g.mainClip, restore = g.main04 || g.row.mode == 0 || g.row.mode == 3 } : null;
            for (int s = 0; s < 4; s++) { g.subs[s] = g.subClips[s] != null ? new Motion { clip = g.subClips[s], restore = true } : null; g.subOn[s] = false; }
            g.mainOn = false; g.fFrom = g.fVal = g.fTo = 1; g.fTime = g.fDur = 0; g.fChanged = g.fFirst = true;
            g.bMode = g.bCount = g.bPeriod = g.bHead = 0; g.bOn = g.bChanged = g.bFirst = false;
            g.colorIdx = ColorIndex(g.code);
        }
        cueIx = 0; simT = 0; tickN = 0; started = false; branch = false;
        var hr = Restarted; if (hr != null) hr();
    }

    // ---- per frame
    void LateUpdate()
    {
        double t = director.time;
        if (t < simT - TickSlack - 1e-6 || !started)
        {
            if (started) Restart();
            // onload rows: FUN_140263b10 starts the rows with +0x139 == 1 (show.json onload) when it builds the stage, but it is
            // slot 5 of ll3::stage::StageOffscreenRenderer (vtable 0x73fe10), not the live: in a live the StageController builds
            // the stage (FUN_14013ebf0: FUN_14025f570 at 13ed08, then FUN_140141c30 / FUN_1401409d0) and starts no row; rows start only by
            // their cues. Hooked on 1430 (whole song): 13ed08 hit once at the stage load, 263b10 never; at load only rows 0, 1,
            // 17, 18 start (dispatch 2607de, a group-14 cue). So nothing darkens them: they are not running until their first
            // cue, as the capture shows. -arcstageonload (test) starts them as the offscreen renderer does.
            if (OnLoad) for (int i = 0; i < gims.Count; i++) if (gims[i].row.onload == 1) StartG(gims[i], 0);
            started = true;
        }
        int steps = 0;
        while ((tickN + 1) * Tick <= t + TickSlack + 1e-9)
        {
            tickN++; simT = tickN * Tick;
            Step(simT);
            steps++;
        }
        if (steps > 0 || lastDir < 0) Apply();
        if (Diag && (int)t != (int)lastDir) Log(t);
        lastDir = t;
    }

    // The controller runs one update per arcade frame (60 Hz; dt 16667 / 16667 / 16666 us, night K), and per-update counters
    // (laser blink 259550: LaserBeam +0x24c ++ in 259470, the row blink +0x200) toggle on update parity. Our clock is the song
    // in ms (the -record clock gives frame k round(k x 1000 / 60) ms, as the game's audio-synced clock): tick n is due once the
    // clock reaches n / 60 within the ms rounding (TickSlack), else 60 fps frames got 1, 0, 2, 1, 0, 2 updates (33 ms < 33.33
    // ms) and blink-1 lasers (st002 rows 53 / 54, lsb rec 5) showed 3 frames on, 3 off where the arcade toggles every frame
    // (night M). Event times and the update clock stay on the n / 60 grid (simT); only the frame a tick lands on changes.
    const double TickSlack = 0.0005;
    // test switch -arcstageshowdiag: once per song second, the running rows (id state intensity colour main-time)
    static readonly bool Diag = ArcDance.Arg("-arcstageshowdiag") != null;
    static readonly bool OnLoad = ArcDance.Arg("-arcstageonload") != null;
    // test override -arcstagebranch <song seconds> | off: the controller flag +0x1d turns 1 at the first record from that time on,
    // or never (track 1 only, the show before the branch port); without it the song's appeals decide (DefaultBranch)
    static readonly double? BranchOverride = ParseBranch(ArcDance.Arg("-arcstagebranch"));
    static double? ParseBranch(string s)
    {
        if (s == null) return null;
        if (s == "off") return -1;
        double v; return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : (double?)null;
    }
    double branchAt = -1;
    bool branch;
    // song time of the final appeal's success (AppealTimeController 1282f0 -> kind 4; the same condition as the branch), -1 never
    public static double FinalAppealAt { get { return cur != null ? cur.branchAt : -1; } }

    // FUN_14013f8b0's condition, hooked on the real arcade (stagetrace on 1430001, notes/arcade_stage/README.md "Timeline branch"):
    // Context +0x60 is the AppealTimeController, +0x2c != 0 from the final appeal's start (chart channel 5, slot 9; 1430 frame
    // 4971); Context +0x28 is the Scorer, +0xa0 grows by s_CommonParam +0x118 (1) per member appeal (FUN_140134fe0 -> 1352d0, the
    // judgement of the appeal's note with flag 0x400 for the participant with +0x38 == 1), Context +0x8 -> +0x11c is
    // s_CommonParam's threshold (9). On 1430 the counter was 9 at 79.29 s and the flag turned 1 at the final appeal's frame, the
    // first track-2 record (88.56 s). The viewer plays every note (auto-play: one step per member appeal), so every member appeal
    // starting before the final one counts here, as in the capture.
    static double DefaultBranch(SongFile s)
    {
        if (s.appeals == null || s.appeals.Length == 0) return -1;   // files before the appeal export: track 1 only
        AppealRec fin = null;
        foreach (var a in s.appeals) if (a.slot == 9 && (fin == null || a.frame < fin.frame)) fin = a;
        if (fin == null) return -1;
        int n = 0;
        foreach (var a in s.appeals) if (a.slot != 9 && a.frame < fin.frame) n++;
        return (long)n * s.appealStep >= s.appealNeed ? fin.t : -1;
    }
    void Log(double t)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(string.Format(CultureInfo.InvariantCulture, "[ARCSTAGE] show t {0:F2} cue {1}:", t, cueIx));
        foreach (var g in active)
            if (g.state != 0)
                sb.Append(string.Format(CultureInfo.InvariantCulture, " {0}s{1}i{2:F2}c{3}m{4:F1}", g.row.id, g.state, g.fVal, g.colorIdx,
                    g.main != null ? g.main.time : -1f));
        // material UV offsets in use (the vTexCoordOfs value of the material's draws)
        for (int i = 0; i < ms.Length; i++)
            if (ms[i].uv != Vector2.zero)
                sb.Append(string.Format(CultureInfo.InvariantCulture, " uv:{0}={1:F4},{2:F4}", sf.modelMats[i], ms[i].uv.x, ms[i].uv.y));
        // vModifierColor alpha byte where it differs from the MATE value (material alpha tracks; the arcade's is material +0x5b)
        for (int i = 0; i < ms.Length; i++)
            if (ms[i].mod[3] != baseMs[i].mod[3]) sb.Append(" a:" + sf.modelMats[i] + "=" + ms[i].mod[3]);
        Debug.Log(sb.ToString());
    }

    void Step(double T)
    {
        // cues (order within the frame untraced: before the model and the controller)
        while (cueIx < events.Count && events[cueIx].time <= T + 1e-9)
        {
            var e = events[cueIx++];
            stepT = T;
            Dispatch(e);
            var h = Dispatched; if (h != null) h(e);
        }
        // controller (FUN_14025f3a0, hooked on 1430): first every active gimmick's update (FUN_140255440, no motion evaluated
        // inside), then the stage model's motion step (the +0x268 loop: FUN_140262630 -> the model's motion player 2e6638 evaluates
        // every linked motion, skeleton and material animators), then the tint pass (FUN_1402556b0 -> FUN_140257290 re-evaluates
        // the main motion)
        for (int i = 0; i < active.Count; i++) Update1(active[i]);
        foreach (var m in anim) { Advance(m); Eval(m); }
        for (int i = 0; i < active.Count; i++) Tint(active[i]);
        // the monitor / laser renderers' frame (their objects' own update; its order against the controller is untraced)
        var hs = Stepped; if (hs != null) hs(T);
    }

    // ---- dispatch (FUN_140260730)
    void Dispatch(GimmickEvent e)
    {
        int ty = e.type;
        // FUN_14013f8b0: the controller flag +0x1d, while 0, is set again at every record: 1 when Context +0x60 -> +0x2c != 0
        // and Context +0x28 -> +0xa0 >= Context +0x8 -> +0x11c (DefaultBranch: the final appeal has started and the member
        // appeals reached the threshold). Track 1 records play while it is 0, track 2 records once it is 1 (records of the same
        // frame as the final appeal already see it: hooked, the first track-2 record at 4971 played). 1430's track 2 starts at
        // 88.56 s: its lasers use code 1 (one partner colour for all beams) where track 1 has member colours. Record 299 follows
        // the same track switch (the exporter's sub-1 / sub-2 split, stghook mode 2).
        if (!branch && branchAt >= 0 && e.time >= branchAt - 1e-9) branch = true;
        if (e.track == 2 ? !branch : branch) return;
        if (ty == 299) { Gate2(e); return; }
        if (ty < 0xC9 || ty > 0xD4 || e.slot < 0) return;
        var p = e.args;
        int durUs = LenUs(e);
        for (int i = 0; i < gims.Count; i++)
        {
            var g = gims[i];
            if (g.row.group != e.slot) continue;
            Stop(g, true);
            if (!Filter(g, ty, p)) continue;
            StartG(g, durUs);
            if (ty == 0xD4)
            {
                // FUN_140140430: stop sub motions 1 and 2, start sub motion payload[2]
                StopSub(g, 1); StopSub(g, 2);
                if (p[2] != 0) StartSub(g, p[2]);
            }
            else if (ty == 0xD2)
            {
                // FUN_140140090 (beam count by the pattern: the renderer), stop sub motions 1 and 2, start sub motion payload[2]
                StopSub(g, 1); StopSub(g, 2);
                if (p[2] != 0) StartSub(g, p[2]);
            }
            // renderer hook: monitor / laser records, and every start of an effect row (type 4: 0xCB-0xCF)
            if (ty == 0xD0 || ty == 0xD2 || g.row.type == 4) { var hb = RowStarted; if (hb != null) hb(g.row.id, e); }
        }
    }

    // the row length of a record started at controller step T (FUN_14013f8b0 13f9d4..13fa17 for the slot records, FUN_14013f6e0
    // 13f7d8..13f805 for record 299): the length in ms (int(len / 60 * 1000), 0 under the threshold: the exporter's dur - 34 ms)
    // loses the time the frame clock (Context +0x30 -> +8, ms) is past the record's start (int(frame / 60 * 1000), f32), at least
    // 1 ms when it was cut; then + 34 ms, in us. Hooked on st001 360001 (stghook mode 10 + stghook.dt, 256450): laser A's gate-0
    // record of frame 836 (13933 ms) started at clock 13946 with 12404000 us (12383 + 34 - 13 ms), so it ran 744 updates where
    // the full length gave ours 745 and its blink ran a frame ahead. A frame-0 record at the load (clock -3096) is never late.
    double stepT;
    int LenUs(GimmickEvent e)
    {
        // audit 12-03: the late cut is the arcade's rule for its own records only. ArcSifShow records (frame1 == 0) sit at SIFAS
        // section times off the 1/60 grid with no +34 ms slack, so the cut ended a row one update before the next section's
        // record restarted it (a one-frame blink at each boundary); they keep their full length.
        if (e.frame1 <= 0) return (int)Math.Round(e.duration * 1e6);
        int ms = (int)Math.Round(e.duration * 1000.0) - 34;
        double ck = stepT - song.tick0 + song.offset;   // the frame clock: song seconds less the lead-in (arc_stage_show.py: t = frame / 60 + tick0 - offset)
        int cue = e.frame1 > 0 ? (int)((float)(e.frame1 - 1) / 60f * 1000f) : (int)Math.Floor((e.time - song.tick0 + song.offset) * 1000.0 + 1e-6);
        int clock = (int)Math.Floor(ck * 1000.0 + 1e-6);
        if (e.time > 1e-9 && cue < clock) { ms += cue - clock; if (ms <= 0) ms = 1; }
        return (ms + 34) * 1000;
    }

    // record 299 (ExtraEventController FUN_14012a8f0 -> kind-2 event, StageController FUN_14013f6e0): payload int 0 = gate value v
    // (0..6); every row with gate2 (row +8) == v and no group (row +0xc == -1) is stopped with a reset (FUN_140255e30) and started
    // for the record's duration (FUN_1402605c0, the same length rule as FUN_14013f8b0); no traverser filter
    void Gate2(GimmickEvent e)
    {
        if (e.args == null || e.args.Length < 4) return;
        int v = BitConverter.ToInt32(e.args, 0);
        if ((uint)v >= 7) return;
        int durUs = LenUs(e);
        foreach (var g in gims)
        {
            if (g.row.gate2 != v || g.row.group != -1) continue;
            Stop(g, true);
            StartG(g, durUs);
            // FUN_1402605c0 -> FUN_1402558b0 starts the row's effect (type 4) or laser (type 2, 257810 with the gimmick's own
            // fields) as for a slot record: the renderer hook (before 2026-12-01 only the slot records raised it, so the mu's
            // stages' gate effects and lasers never drew)
            if (g.row.type == 4 || g.row.type == 2) { var hb = RowStarted; if (hb != null) hb(g.row.id, e); }
        }
    }

    bool Filter(Gim g, int ty, byte[] p)
    {
        if (ty == 0xC9)
        {
            // FUN_14013fc80: sub filter +0xe2, speed payload f32 [4], colour payload[2]
            if (g.row.sub != 0 && g.row.sub != p[1]) return false;
            g.speed = BitConverter.ToSingle(p, 4);
            if (g.row.keep != 1) g.code = Accept(p[2]);
            return true;
        }
        if (ty == 0xD4)
        {
            // FUN_1401402b0
            int code = SpotCode(g.row.head, p[18], p);
            if (g.row.keep != 1) g.code = Accept(code);
            g.speed = BitConverter.ToSingle(p, 4);
            g.fadeIn = Mathf.Max(0f, (sbyte)p[16]);
            float fo = (sbyte)p[17]; g.fadeOut = fo < 0 ? 8f : fo;
            int per = BitConverter.ToInt32(p, 12);
            if (per < 0)
            {
                int k = p[9] == 1 ? 2 : p[9] == 2 ? 4 : 1;
                // bpm 0 only in a SIFAS-only show without a bpm (SifasSong; every cues file has bpm > 0): no beat period (ours)
                per = song.bpm > 0 ? (int)Math.Round(k * 3600.0 / song.bpm, MidpointRounding.AwayFromZero) : 0;
            }
            g.period = per;
            g.blinkMode = p[8] >= 1 && p[8] <= 3 ? p[8] : 0;
            return true;
        }
        if (ty == 0xD0)
        {
            // FUN_14013fd60: a row with a sub (+0xe0 = row +0x10, the head field) other than payload[4] does not start; the effect id
            // (payload int 0 > 0 -> +0x128) and the colour (payload[5] -> +0x100) are the renderer's (RowStarted)
            return g.row.head == 0 || g.row.head == p[4];
        }
        if (ty >= 0xCB && ty <= 0xCE)
        {
            // 0xCB EffectGimmickTraverser (vtable 72e888 -> FUN_14013fd60, the monitor traverser's code): the head filter as 0xD0;
            // all four: payload int 0 > 0 -> the effect id (+0x128); the colour code (+0x100) from payload[5] (0xCB / 0xCC
            // EffectFollowGimmickTraverser FUN_14013fe50) or payload[4] (0xCD / 0xCE EffectFallGimmickTraverser FUN_14013fef0),
            // codes other than 1 / 11..19 (group type 0) / 11..21 become 0, left alone on rows with +0x13a (keep) = 1
            if (ty == 0xCB && g.row.head != 0 && g.row.head != p[4]) return false;
            int id = BitConverter.ToInt32(p, 0);
            if (id > 0) g.ef = id;
            if (g.row.keep != 1) g.code = Accept(ty <= 0xCC ? p[5] : p[4]);
            return true;
        }
        return true;   // 0xCA / 0xCF: Stage::GimmickTraverser accepts all, sets nothing; 0xD2: FUN_14013ff90 accepts all
    }

    int Accept(int code)
    {
        // codes 1 (partner) and 11..19 (group type 0) / 11..21 (group types 1, 2) pass, others become 0
        if (code == 1) return 1;
        if (code > 10 && code <= (song.muse != 0 ? 0x13 : 0x15)) return code;
        return 0;
    }

    static int SpotCode(int head, int pattern, byte[] p)
    {
        // FUN_1401404a0: codes payload[19..29] by the head index and the pattern
        if (head == 0) return p[19];
        uint u = (uint)(head - 1);
        if (pattern == 2) { }
        else if (pattern == 4) u %= 3;
        else if (pattern == 6) u &= 1;
        else if (pattern == 7) { }
        else u = 0;
        if (u > 10) return p[19];
        return u >= 1 && u <= 10 ? p[19 + (int)u] : p[19];
    }

    int ColorIndex(int code)
    {
        // FUN_140255640: 1 -> the partner (Context +0x308); group type 0: 11..19 -> 1..9; types 1, 2: 11..19 as is, 20 / 21 -> 21 / 22
        if (code == 1) return song.partner;
        if (song.muse != 0) return code >= 11 && code <= 19 ? code - 10 : 0;
        if (code >= 11 && code <= 19) return code;
        if (code == 20 || code == 21) return code + 1;
        return 0;
    }

    // ---- start (FUN_1402558b0)
    void StartG(Gim g, int durUs)
    {
        g.state = 1; g.timed = durUs > 0; g.rem = durUs; g.startSeq = ++startN;
        g.mode = g.row.mode > 3 ? 0 : g.row.mode;
        StartMain(g);
        g.colorIdx = ColorIndex(g.code);
        if (g.row.type == 3)
        {
            g.fVal = 0; g.fTo = 0; g.fFrom = 0; g.fTime = 0; g.fDur = 0; g.fChanged = g.fFirst = true;
            if (g.blinkMode == 0)
            {
                g.fFrom = 0; g.fTo = 1; g.fTime = 0; g.fDur = g.fadeIn;
                if (g.fadeIn == 0) g.fVal = 1;
                g.fChanged = g.fFirst = true;
            }
            g.bMode = g.blinkMode; g.bPeriod = g.period; g.bHead = g.row.head; g.bOn = g.blinkMode == 0; g.bChanged = true; g.bFirst = true;
            g.bCount = 0;
        }
        active.Remove(g); active.Add(g);
    }

    void StartMain(Gim g)
    {
        // FUN_140256640
        if (g.mainOn || g.main == null) return;   // +0x24f started / no motion: nothing (the fade stays)
        var m = g.main;
        m.speed = g.speed;
        m.loop = g.mode != 0;
        if (g.mode == 0) m.time = 0;
        bool linked = anim.Contains(m);
        if (linked && m.loop && !m.clip.hasMat) { Unlink(m); linked = false; }
        if (!linked) anim.Add(m);
        g.fFrom = g.fVal = g.fTo = 1; g.fTime = g.fDur = 0; g.fChanged = g.fFirst = true;
        foreach (var e in g.mainMats)
        {
            var s = ms[e[1]]; int b = e[2];
            s.mod[0] = (byte)b; s.mod[1] = (byte)(b >> 8); s.mod[2] = (byte)(b >> 16); s.mod[3] = (byte)(b >> 24); s.dirty = true;
        }
        g.mainOn = true;
    }

    void StartSub(Gim g, int s)
    {
        // FUN_140256320
        if (s < 0 || s > 3 || g.subs[s] == null) return;
        var m = g.subs[s];
        if (anim.Contains(m)) return;
        m.speed = g.speed; m.loop = true; m.time = 0;
        anim.Add(m); g.subOn[s] = true;
    }

    void StopSub(Gim g, int s)
    {
        // FUN_1402563e0
        if (g.subs[s] == null || !g.subOn[s]) return;
        Unlink(g.subs[s]); g.subOn[s] = false;
    }

    // ---- stop (FUN_140255e30, reset = restore the row)
    void Stop(Gim g, bool reset)
    {
        if (g.state == 0) return;
        g.state = 0;
        // the sub motions (+0x178, linked ones) are unlinked (FUN_1402e6550); the main motion by FUN_140256820 (only if started,
        // +0x24f): a loop motion without a material animator (+0x1c set, +0x24e clear) stays linked with speed 0 (holds its frame),
        // any other is unlinked
        for (int s = 0; s < 4; s++) if (g.subOn[s]) { Unlink(g.subs[s]); g.subOn[s] = false; }
        if (g.main != null && g.mainOn)
        {
            if (g.main.loop && !g.main.clip.hasMat) g.main.speed = 0;
            else Unlink(g.main);
        }
        g.mainOn = false;
        if (reset) { g.speed = 1; g.fadeIn = 0; g.fadeOut = 8; g.code = g.row.color; g.period = -1; g.ef = g.row.ef; }
    }

    // FUN_1402e6550 -> 347eb0: the motion leaves the model's list; with its restore flag (+0x60) every animator's detach slot runs
    void Unlink(Motion m)
    {
        if (!anim.Remove(m) || !m.restore) return;
        foreach (var t in m.clip.tracks)
        {
            if (!t.mat)
            {
                // SkeletonAnimator 34e7a0: per track (kind +0x54) the node's rest translation / rotation / scale from its BML record
                int n = t.target;
                if (t.pid == 0) nT[n] = rT[n];
                else if (t.pid == 2) nS[n] = rS[n];
                else if (t.pid == 1 || t.pid == 3) nQ[n] = rQ[n];
                else continue;
                moved[n] = true; nodesDirty = true;
            }
            else if (t.pid >= 4 && t.pid <= 10)
            {
                // MaterialAnimator 31d590: tracks with pid 4..10 reset their material from its file record (FUN_1402fac60)
                ms[t.target] = Copy(baseMs[t.target]); ms[t.target].dirty = true;
            }
        }
    }

    // ---- update (FUN_140255440)
    void Update1(Gim g)
    {
        if (g.state == 0) return;
        int ci = ColorIndex(g.code);
        if (ci != g.colorIdx) g.colorIdx = ci;
        if (g.state == 1) Expiry(g);
        else if (g.state == 2)
        {
            Fade(g);
            if (g.main != null && !g.main.loop && !(g.main.time < g.main.clip.frames)) Stop(g, true);
        }
        else if (g.state == 3)
        {
            Fade(g);
            if (g.main != null && g.mainOn) g.main.time = g.fVal;
            if (!(g.fTime < g.fDur)) Stop(g, true);
        }
        if (g.state != 0)
        {
            if (g.main != null) Advance(g.main);
            for (int s = 0; s < 4; s++) if (g.subOn[s]) Advance(g.subs[s]);
        }
    }

    void Expiry(Gim g)
    {
        // FUN_140256450
        if (g.row.type == 3)
        {
            Fade(g);
            Blink(g);
            if (g.bChanged) SetOn(g, g.bOn);
            if (g.main != null && g.mainOn && g.main.clip.hasMat) g.main.time = g.fVal;
        }
        if (!g.timed) return;
        if (g.rem > 0) g.rem -= 1e6 * Tick;
        if (g.rem >= 1) return;
        if (g.row.type == 3)
        {
            if (g.row.group != -1 || g.row.gate1 != 0)
            {
                g.state = 3;
                g.fFrom = g.fTo; g.fTo = 0; g.fTime = 0; g.fDur = g.fadeOut;
                if (g.fadeOut == 0) g.fVal = 0;
                g.fChanged = g.fFirst = true;
                return;
            }
        }
        else if (g.main != null && g.mainOn && (!g.main.loop || g.mode == 2))
        {
            g.main.loop = false;
            g.state = 2;
            g.fFrom = g.fTo; g.fTo = 0; g.fTime = 0; g.fDur = g.fadeOut;
            if (g.fadeOut == 0) g.fVal = 0;
            g.fChanged = g.fFirst = true;
            return;
        }
        Stop(g, true);
    }

    void Fade(Gim g)
    {
        // FUN_1400c98c0 (60 fps frames); ease table entry 0 (PTR_FUN_1405984c0[0] = FUN_1402de9c0, 'ret 0': FUN_1400c81f0 tail-jumps
        // into it with xmm0 = t, so the eased value is t): linear
        if (g.fDur == 0) { if (!g.fFirst) g.fChanged = false; else g.fFirst = false; return; }
        float old = g.fTime, t = Mathf.Clamp(g.fTime + Dt, 0, g.fDur);
        g.fTime = t;
        if (old == t && !g.fFirst) { g.fChanged = false; return; }
        float e = t <= 0 ? 0 : t >= g.fDur ? 1 : t / g.fDur;
        g.fVal = (g.fTo - g.fFrom) * e + g.fFrom;
        g.fChanged = true; g.fFirst = false;
    }

    void Blink(Gim g)
    {
        // FUN_140254c60
        float c = Dt + g.bCount; g.bCount = (int)c; int cnt = (int)c, P = g.bPeriod;
        if (P < 1) { if (!g.bFirst) g.bChanged = false; else g.bFirst = false; return; }
        bool on = true;
        if (g.bMode == 1) on = cnt % (P * 2) < P;
        else if (g.bMode == 2) { int r = cnt % (P * 2); on = r < P; if ((g.bHead & 1) != 0) on = P <= r; }
        else if (g.bMode == 3) on = g.bHead * P <= cnt;
        if (g.bOn == on && !g.bFirst) { g.bChanged = false; return; }
        g.bOn = on; g.bChanged = true; g.bFirst = false;
    }

    void SetOn(Gim g, bool on)
    {
        // FUN_140257770
        if (!on) { g.fFrom = g.fTo; g.fTo = 0; g.fTime = 0; g.fDur = g.fadeOut; if (g.fadeOut == 0) g.fVal = 0; }
        else { g.fFrom = g.fVal; g.fTo = 1; g.fTime = 0; g.fDur = g.fadeIn; if (g.fadeIn == 0) g.fVal = 1; }
        g.fChanged = g.fFirst = true;
    }

    // ---- tint (FUN_140257290)
    void Tint(Gim g)
    {
        if (g.state == 0) return;
        if (g.main != null)
        {
            Eval(g.main);   // FUN_1402f2b20: the main motion's animators at its time
            int i = g.colorIdx < 23 ? g.colorIdx : 0;
            var a = sf.emission;
            var col = new Vector4(a[i * 4], a[i * 4 + 1], a[i * 4 + 2], a[i * 4 + 3]);
            int tm = g.row.tint;
            foreach (var e in g.mainMats)
            {
                var s = ms[e[1]];
                if (tm == 0 || tm == 2)
                {
                    if (e[0] == 10) { s.emis = Vector4.Scale(s.emis, col); s.dirty = true; }
                }
                if (tm == 1 || tm == 2)
                {
                    // FUN_14011c0c0 float4 -> bytes
                    s.mod[0] = FloatByte(col.x); s.mod[1] = FloatByte(col.y); s.mod[2] = FloatByte(col.z); s.mod[3] = FloatByte(col.w); s.dirty = true;
                }
            }
        }
        if (g.fChanged)
            foreach (var e in g.mainMats)
                if (e[0] == 6) { var s = ms[e[1]]; s.mod[3] = (byte)(long)(s.mod[3] / 255f * g.fVal * 255f); s.dirty = true; }
    }

    // ---- motions
    static void Advance(Motion m)
    {
        m.time += m.speed * Dt;
        float L = m.clip.frames;
        if (L <= 0) { m.time = 0; return; }
        if (m.loop) { m.time %= L; if (m.time < 0) m.time += L; }
        else m.time = Mathf.Clamp(m.time, 0, L);
    }

    void Eval(Motion m)
    {
        foreach (var t in m.clip.tracks)
        {
            // FUN_14031d2c0 / 34e4e0 evaluate a track with one key only while the animator's flag +0x20 bit 0 (set at the link) is
            // on, and clear it after the pass unless the player's byte +0x61 is set (arg 6, 2f2b20). The player copies +0x61 from
            // its params +0x25 (ctor 2f2600), and both stage creators pass 1 (260db0: params +0x25 = 1 at 260ede; 262158: word
            // 0x100 at +0x24, 2623a7), so on the stage the flag stays on and single-key tracks are written at every evaluation
            // (also the tint pass's, 257290). Before 12-08 they were written once per link: the tint then multiplied an emission
            // (pid 10) or alpha (pid 6) it had already multiplied (audit 12-05 1.2), and a single-key node pose of a running
            // motion stayed overwritten by a later unlink's restore.
            if (!t.mat)
            {
                int n = t.target;
                if (t.pid == 0) nT[n] = V3(t, m.time);
                else if (t.pid == 2) nS[n] = V3(t, m.time);
                else if (t.pid == 3) nQ[n] = Q(t, m.time);
                moved[n] = true; nodesDirty = true;
                continue;
            }
            var s = ms[t.target];
            switch (t.pid)
            {
                case 4: s.uv.x = Wrap64(F(t, m.time, 0)); break;
                case 5: s.uv.y = Wrap64(F(t, m.time, 0)); break;
                case 6: case 7: s.mod[3] = (byte)(long)F(t, m.time, 0); break;
                case 9: s.mod[0] = (byte)(long)F(t, m.time, 0); s.mod[1] = (byte)(long)F(t, m.time, 1); s.mod[2] = (byte)(long)F(t, m.time, 2); break;
                case 10: s.emis.x = F(t, m.time, 0); s.emis.y = F(t, m.time, 1); s.emis.z = F(t, m.time, 2); break;
                default: continue;   // 8 (+0x6c rgb), 0xd / 0xe (UV scale): not in st104 (the VS: u = (u + ofs.x) scl.x, v = 1 - (1 - (v + ofs.y)) scl.y)
            }
            s.dirty = true;
        }
    }

    static float Wrap64(float x)
    {
        // FUN_1402f9d00(v, -64, 64)
        if (x >= 64f || x < -64f) { x = (x + 64f) % 128f; if (x < 0) x += 128f; x -= 64f; }
        return x;
    }

    // key search (FUN_140365f50) and value (FUN_14031cdf0): before the first key the first value, after the last the last; between
    // k0 and k1 linear unless k0 is a step key
    static void Seg(Track t, float time, out int k0, out int k1, out float u)
    {
        var f = t.f; int n = f.Length;
        if (n == 1 || time <= f[0]) { k0 = k1 = 0; u = 0; return; }
        if (time >= f[n - 1]) { k0 = k1 = n - 1; u = 0; return; }
        int k = t.k; if (k < 0 || k >= n - 1 || f[k] > time) k = 0;
        while (k < n - 2 && f[k + 1] <= time) k++;
        t.k = k; k0 = k; k1 = k + 1;
        u = (time - f[k0]) / (f[k1] - f[k0]);
        if (t.step[k0]) u = 0;
    }
    static float F(Track t, float time, int c)
    {
        Seg(t, time, out int a, out int b, out float u);
        float x = t.v[a * t.n + c], y = t.v[b * t.n + c];
        if (u <= 0) return x;
        // bezier key (FUN_14031d5e0): cubic in the normalized key time with P1 = key a's out handle, P2 = key b's in handle; keys
        // <= 1 frame apart lerp
        if (t.bez != null && t.bez[a] && t.f[b] - t.f[a] > 1f)
        {
            float p1 = t.h[(a * 2 + 1) * t.n + c], p2 = t.h[b * 2 * t.n + c], w = 1f - u;
            return w * w * w * x + u * 3f * w * w * p1 + u * u * 3f * w * p2 + u * u * u * y;
        }
        return x + (y - x) * u;
    }
    static Vector3 V3(Track t, float time) { return new Vector3(F(t, time, 0), F(t, time, 1), F(t, time, 2)); }
    static Quaternion Q(Track t, float time)
    {
        Seg(t, time, out int a, out int b, out float u);
        var qa = new Quaternion(t.v[a * 4], t.v[a * 4 + 1], t.v[a * 4 + 2], t.v[a * 4 + 3]);
        if (u <= 0) return qa;
        var qb = new Quaternion(t.v[b * 4], t.v[b * 4 + 1], t.v[b * 4 + 2], t.v[b * 4 + 3]);
        if (t.f[b] - t.f[a] > 1f) return Quaternion.Slerp(qa, qb, u);   // FUN_14034de90: slerp (FUN_1403109a0) for interp 0 and 1
        // keys <= 1 frame apart: nlerp on the near hemisphere (FUN_14034de90 -> FUN_1402fc1a0)
        float d = qa.x * qb.x + qa.y * qb.y + qa.z * qb.z + qa.w * qb.w, s1 = d > 0 ? u : -u, s0 = 1f - u;
        var r = new Vector4(qa.x * s0 + qb.x * s1, qa.y * s0 + qb.y * s1, qa.z * s0 + qb.z * s1, qa.w * s0 + qb.w * s1).normalized;
        return new Quaternion(r.x, r.y, r.z, r.w);
    }

    void Worlds(Matrix4x4[] w, Vector3[] t, Quaternion[] q, Vector3[] s)
    {
        for (int k = 0; k < w.Length; k++)
        {
            int i = sf.order != null && sf.order.Length == w.Length ? sf.order[k] : k;   // parents first (show.json "order")
            if (axis[i]) { w[i] = Matrix4x4.identity; continue; }
            var l = Matrix4x4.TRS(t[i], q[i], s[i]);   // bmar local = T Rz Ry Rx S (rest), quaternion tracks
            w[i] = parent[i] < 0 ? l : w[parent[i]] * l;
        }
    }

    // A non-uniform animated scale under a rotation (st106 splash, st008 kaeru, st013 Box002, st014 sails, st017 spots) gives a
    // sheared mesh matrix, as the arcade draws it (the full node matrix product); one Transform cannot hold a shear, so such a
    // mesh gets a parent: m = U S V^T (SVD), the parent holds T U S, the mesh V^T (Unity multiplies the hierarchy's matrices).
    Transform[] shearT;
    static bool Sheared(Matrix4x4 m)
    {
        Vector3 a = ((Vector3)m.GetColumn(0)).normalized, b = ((Vector3)m.GetColumn(1)).normalized, c = ((Vector3)m.GetColumn(2)).normalized;
        return Mathf.Abs(Vector3.Dot(a, b)) > 1e-4f || Mathf.Abs(Vector3.Dot(a, c)) > 1e-4f || Mathf.Abs(Vector3.Dot(b, c)) > 1e-4f;
    }
    void SetSheared(int k, Matrix4x4 m)
    {
        if (shearT[k] == null)
        {
            var w = new GameObject(meshT[k].name + " (shear)").transform;
            w.SetParent(meshT[k].parent, false);
            meshT[k].SetParent(w, false);
            shearT[k] = w;
        }
        // V, s^2: eigen of the symmetric M^T M (cyclic Jacobi); U = M V / s, both turned into rotations (a reflection goes to s)
        var A = new float[3, 3]; var V = new float[3, 3];
        for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) { float s = 0; for (int r = 0; r < 3; r++) s += m[r, i] * m[r, j]; A[i, j] = s; V[i, j] = i == j ? 1 : 0; }
        for (int sweep = 0; sweep < 12; sweep++)
            for (int p = 0; p < 2; p++)
                for (int q = p + 1; q < 3; q++)
                {
                    if (Mathf.Abs(A[p, q]) < 1e-12f) continue;
                    float th = 0.5f * Mathf.Atan2(2 * A[p, q], A[q, q] - A[p, p]), c = Mathf.Cos(th), s = Mathf.Sin(th);
                    for (int r = 0; r < 3; r++) { float x = A[r, p], y = A[r, q]; A[r, p] = c * x - s * y; A[r, q] = s * x + c * y; }
                    for (int r = 0; r < 3; r++) { float x = A[p, r], y = A[q, r]; A[p, r] = c * x - s * y; A[q, r] = s * x + c * y; }
                    for (int r = 0; r < 3; r++) { float x = V[r, p], y = V[r, q]; V[r, p] = c * x - s * y; V[r, q] = s * x + c * y; }
                }
        var v = new Vector3[3]; var u = new Vector3[3]; var sg = new float[3];
        for (int i = 0; i < 3; i++) v[i] = new Vector3(V[0, i], V[1, i], V[2, i]);
        if (Vector3.Dot(Vector3.Cross(v[0], v[1]), v[2]) < 0) v[2] = -v[2];
        for (int i = 0; i < 3; i++)
        {
            sg[i] = Mathf.Sqrt(Mathf.Max(0, A[i, i]));
            var mv = (Vector3)(m * new Vector4(v[i].x, v[i].y, v[i].z, 0));
            u[i] = sg[i] > 1e-8f ? mv / sg[i] : Vector3.zero;
        }
        for (int i = 0; i < 3; i++) if (u[i] == Vector3.zero) u[i] = Vector3.Cross(u[(i + 1) % 3], u[(i + 2) % 3]).normalized;
        if (Vector3.Dot(Vector3.Cross(u[0], u[1]), u[2]) < 0) { u[2] = -u[2]; sg[2] = -sg[2]; }
        var U = Matrix4x4.identity; var Vt = Matrix4x4.identity;
        for (int i = 0; i < 3; i++) { U.SetColumn(i, u[i]); Vt.SetRow(i, v[i]); }
        shearT[k].localPosition = m.GetColumn(3);
        shearT[k].localRotation = U.rotation;
        shearT[k].localScale = new Vector3(sg[0], sg[1], sg[2]);
        meshT[k].localPosition = Vector3.zero;
        meshT[k].localRotation = Vt.rotation;
        meshT[k].localScale = Vector3.one;
    }

    // ---- write the state to the scene
    void Apply()
    {
        if (nodesDirty)
        {
            Worlds(curW, nT, nQ, nS);
            if (skin != null) skin.Apply(curW);
            for (int k = 0; k < meshT.Length; k++)
            {
                if (!meshMoves[k]) continue;
                int n = meshNode[k];
                // vertices baked at the rest world (Unity axes): local = Mc W W_rest^-1 Mc^-1; node-local vertices (v5): the node's
                // world itself, Mc W Mc^-1, so nodes with equal matrices draw equal positions (st001 Glow_Floor_A / _B, as the arcade)
                var m = meshLocal[k] ? Mc * curW[n] * McI : Mc * curW[n] * restW[n].inverse * McI;
                if (meshRw[k].m33 != 0f) m = m * meshRw[k];
                if (shearT == null) shearT = new Transform[meshT.Length];
                if (shearT[k] == null && !Sheared(m))
                {
                    meshT[k].localPosition = m.GetColumn(3);
                    meshT[k].localRotation = m.rotation;
                    meshT[k].localScale = m.lossyScale;
                }
                else SetSheared(k, m);
            }
            nodesDirty = false;
        }
        for (int i = 0; i < ms.Length; i++)
        {
            var s = ms[i];
            if (!s.dirty) continue;
            s.dirty = false;
            foreach (var mat in unityMats[i])
            {
                mat.SetVector(idMod, new Vector4(s.mod[0] / 255f, s.mod[1] / 255f, s.mod[2] / 255f, s.mod[3] / 255f));
                mat.SetVector(idEmis, s.emis);
                mat.SetVector(idUv, new Vector4(s.uv.x, s.uv.y, s.scl.x, s.scl.y));
            }
        }
    }
}
