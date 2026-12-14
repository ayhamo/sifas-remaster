using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.Playables;

// Arcade (SIFAC ll3) dance + camera test, opt-in. Without these flags nothing here runs.
//   -arcdance <dir>     dir holds cNN.arcd (NN = SIFAS member id 1..9, the arcade cNN of the same girl), made by
//                       notes/arcade_test/dance_camera/export_arc.py. Each arcd has, per arcade frame (60 fps), the world rotation
//                       delta from the arcade bind pose D(t) of every mapped bone and the arcade hips world position (Unity space).
//                       Retarget: bone.rotation = D(t) * FromTo(sifasRestDir, arcadeBindDir) * sifasRestRotation (rest = prefab pose,
//                       captured before the timeline first evaluates), in hierarchy order, after the Animator and before
//                       FaceRig / SwingSim / shadows (execution order -600).
//   -arcoffset <s>      arcade dance clock = timeline time + s (default 17.917: arcade music starts at dance frame 865 and
//                       arcade music = SIFAS music + 3.50 s).
//   -arcpos arc|sifas   hips placement: arc = arcade formation (x/z = WorldScale x arcade + the offset fitted at load,
//                       ArcPlace.cs; y scaled by the member's height ratio),
//                       sifas = keep the SIFAS animated x/z, arcade height (feet slide). Default: arc.
//   -arcmembers 1,4     only these member ids (default all with a file).
//   -arcdiag            log foot height correction and horizontal foot error vs the arcade every 0.5 s ([ARCDIAG]).
//   -arccam <file>      0020.arcc: arcade BSCM camera (position, rotation, vertical fov per frame) drives the MainCamera rig
//                       instead of the SIFAS camera track (x/z placed like the hips, y times WorldScale). The arcade DOF
//                       cues play with it (ArcCam.BeforeRender; -arcdof 0 turns them off).
[DefaultExecutionOrder(-600)]
public partial class ArcDance : MonoBehaviour
{
    internal static string Arg(string n) { var a = CmdArgs.All; int i = System.Array.IndexOf(a, n); return i >= 0 ? (i + 1 < a.Length ? a[i + 1] : "") : null; }
    static float FArg(string n, float d) { float v; return float.TryParse(Arg(n) ?? "", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) ? v : d; }

    public static float WorldScale = 1f;   // mean SIFAS/arcade hips height ratio, shared with ArcCam
    // the arcade-to-SIFAS unit ratio: the mean SIFAS/arcade hips ratio measured for the μ's members (Snow halation); every
    // logged arcade song measures 1.0428-1.0436. Default world scale, and the scale of arcade HD girls on stand-in bodies (ArcHd)
    public const float UnitScale = 1.0429f;
    // Member roots the arcade dance drives this MV. SIFAS's own member IK (PortMemberIK: hand-holding / prop reach clips in the
    // SIFAS timeline) belongs to the SIFAS choreography and must not touch them: it runs after this LateUpdate, so on 90360 (stage
    // borrowed from 10046) it pulled every left arm 60-126 deg off the arcade from 107.7 s on (measure/work/delta_trace.py).
    public static readonly HashSet<Transform> Driven = new HashSet<Transform>();
    public static bool Drives(Transform t) { for (; t != null; t = t.parent) if (Driven.Contains(t)) return true; return false; }
    public static float Offset = 17.917f;

    // Which arcade parts are on, and where their data is. Player settings "Arcade dance" / "Arcade camera" (MvSettings), or flags:
    //   -arcade <dir>             both on, data from <dir> (-arcdance 0 / -arccam 0 turn one back off)
    //   -arcdance 1|0|<dir>       dance + arcade face (lip sync, expressions) on/off, optionally from another folder
    //   -arccam 1|0|<file.arcc>   arcade camera (+ its DOF windows; -arcdof 0 turns them off) on/off
    // Data folder without -arcade: <exe folder>/Arcade/<live id> (cNN.arcd, NNNN.arcc, face_*.txt, dofcue_*.txt, hd/).
    public static int LiveId;
    static string DataDir()
    {
        var a = Arg("-arcade"); if (!string.IsNullOrEmpty(a) && Directory.Exists(a)) return a;
        var d = Path.Combine(GameDir.Root, Path.Combine("Arcade", LiveId.ToString()));
        return Directory.Exists(d) ? d : null;
    }
    // The MV plays the arcade's own music (no-MV songs on a borrowed stage, later the Specials): the SIFAS dance and camera were
    // made for other music, so the arcade dance and camera stay on whatever the settings say (an explicit -arcdance 0 / -arccam 0
    // still wins). Set by MvPlayer from the manifest's bgm_path ("arcade_<music>", nomv_manifest.py); stage.txt marks it too.
    public static bool ArcadeAudio;
    internal static bool Borrowed { get { if (ArcadeAudio) return true; var d = DataDir(); return d != null && File.Exists(Path.Combine(d, "stage.txt")); } }
    // a song with its arcade version's data (the dance clock offset and the camera): it can play on an arcade stage (ArcStageModel.Eligible)
    internal static bool HasArcadeData { get { var d = DataDir(); return d != null && File.Exists(Path.Combine(d, "offset.txt")) && Directory.GetFiles(d, "*.arcc").Length > 0; } }
    static bool On(string flag, bool setting) { var v = Arg(flag); if (v == "0") return false; if (v != null) return true; return Arg("-arcade") != null || setting; }
    public static string DanceDir
    {
        get
        {
            // borrowed stage: the donor dance doesn't fit the song; a SIFAS song on an arcade stage (ArcStageModel.SifasOn): the
            // members dance where the arcade stage has its marks
            if (!On("-arcdance", MvSettings.ArcadeDance || Borrowed || ArcStageModel.SifasOn)) return null;
            var v = Arg("-arcdance"); if (!string.IsNullOrEmpty(v) && v != "1" && Directory.Exists(v)) return v;
            return DataDir();
        }
    }
    public static string CamFile
    {
        get
        {
            // an arcade-only song (borrowed stage, stage.txt) has no SIFAS camera of its own: the donor's camera films the donor
            // formation on the donor's timing, so the arcade camera stays on there whatever the setting (-arccam 0 still wins); a
            // SIFAS song on an arcade stage too: its own camera frames its own stage
            if (!On("-arccam", MvSettings.ArcadeCamera || Borrowed || ArcStageModel.SifasOn)) return null;
            var v = Arg("-arccam"); if (!string.IsNullOrEmpty(v) && v != "1" && File.Exists(v)) return v;
            var d = DataDir(); return d == null ? null : Directory.GetFiles(d, "*.arcc").FirstOrDefault();
        }
    }
    /// arcade face clips: -arcface <file>, else face_*.txt next to the dance (the face goes with the arcade dance, not the camera)
    public static string FaceFile
    {
        get
        {
            var f = Arg("-arcface"); if (!string.IsNullOrEmpty(f)) return f;
            var d = DanceDir; return d == null ? null : Directory.GetFiles(d, "face_*.txt").FirstOrDefault();
        }
    }

    class Bone { public Transform t; public Quaternion rest, align, alignArc; public bool clav; public int depth; public string name;
        public Vector3 dir, side; public float len; public Quaternion cur; }   // arcade bind dir / palm side (v3) / bind length (v5) of its segment; cur = this frame's arcade delta D
    class Member
    {
        public int slot, id, frames, nb; public float fps, arcLeg, arcHipsY, arcFootY, scale, legScale, restFootY, floorY;
        public bool arcLegs;   // an arcade outfit draws the arcade's own UpLeg / Leg pose (ArcHd.ArcK): Ground keeps the arcade's hips height
        public Transform footL, footR; public Vector3[] feet; float diagNext;
        public float DiagDue(double t) { if (t < diagNext) return -1f; diagNext = (float)t + 0.5f; return 1f; }
        public Transform hips, move; public Bone[] bones; public int[] order;   // move: the member's "Move" node above the hips (lights follow it)
        public Vector3[] hipsPos; public short[] q;
        // v4: arcade arm bind lengths (L clavicle, upper, fore, then R) and per-frame contact anchors (Head, LArm, RArm, LHand, RHand)
        public float[] armLen; public Vector3[] anc;
        public readonly List<KeyValuePair<Transform, Vector3>> stretch = new List<KeyValuePair<Transform, Vector3>>();
        public Transform head, armL, armR, foreL, foreR, handL, handR, rollL, rollR;
        public readonly Quaternion[] preIk = new Quaternion[8];   // ikMerge: Arm, ForeArm, Hand, ArmRoll local rotations (L, R) before Contact
        public Vector3 ctL, ctR; public bool preOk;               // ikMerge: Contact's wrist targets this frame, preIk valid
        public Vector3 csL, csR; public float cwL, cwR;           // Contact: this frame's wrists before it and its body weights (ContactPair)
        public int[] pairB; public bool pairOk;                   // ContactPair: .arcd rows per side (Hand, then Finger1..3 per finger), v5 lengths present
        public readonly Vector3[] pairJ = new Vector3[40]; public readonly bool[] pairJOk = new bool[2];   // ContactPair: this frame's arcade finger joints per side x finger x 4
        public float handSepAmt;   // HandSep: current eased separation of the two wrists (m)
        public double sepT = -1.0; // HandSep: dance time of the last update
        public readonly float[] bodyW = new float[2];   // Contact: largest body-anchor weight of each arcade wrist this frame (BodyW)
        public float backAmt; public Vector3 backN; public int backT;   // BackSep: eased push (m), the left hand's direction for it, the hand that moves (0 L, 1 R)
        public readonly float[] bendAmt = new float[5]; public int bendS; public double bendT = -1.0;   // BackBend: eased lift per finger (deg), the hand, dance time
        public float pressAmt;     // PalmPress: current eased bend-back of the fingers (deg)
        public double pressT = -1.0; // PalmPress: dance time of the last update
        public readonly float[] pressIdx = new float[2];   // PalmPress: eased index bend (deg) per side (kept off the thumb)
        public readonly float[] pressThb = new float[2];   // PalmPress: eased thumb turn along the index (deg) per side
        public Transform root;                              // the member's model root (SurfGap reads the glove meshes under it)
        public int[] gapB; public bool gapOk; public float[] gapRad;   // SurfGap: .arcd rows (per side: Hand, then 3 per finger), our finger radius (m) per side x finger x segment, resolved once
        public readonly Vector3[] gapR = new Vector3[10], gapV = new Vector3[10]; public double gapT = -1.0;   // SurfGap: per side x finger the eased Finger1 turn (rotation vector, deg, in its parent), its per-frame velocity, dance time
        public System.Threading.ManualResetEvent bakeEv;   // BakeHands: set when the worker thread is done
        public double contactNext, twistNext;
        public Side[] side;   // [0] Left, [1] Right: bones the per-frame fixes use, resolved once in Load (no lookups per frame)
        public Bone hipsB, sp0, sp1, sp2, neckB, headB;   // SpineSpread / NeckFix
        public Vector3 spRootLocal;                        // SpineRoot: SIFAS Spine's rest local position (on the hips)
        public Vector3 spDir;                             // SpineRoot: this frame's arcade pelvis direction, hips -> spine root (world; zero = none)
        public Transform upLegL, upLegR, legL, legR;      // LegSpacing
        public Vector3 armDropL, armDropR;                // ArmKeep: arcade-clavicle arm root minus the lowered one (Contact chest anchor)
        public Vector3[] outU = new Vector3[2], outL = new Vector3[2]; public int outFrame = -10;   // arcade outfit: drawn upper arm / forearm in the SIFAS Arm / ForeArm frames (OutfitArms)
        public Vector3[] vRoot = new Vector3[2]; public int vFrame = -10; public float vErrRoot, vErrHand;   // Contact: this frame's drawn arm roots (virtual arm), diag maxima
        public readonly Vector3[] cA = new Vector3[4], cS = new Vector3[4]; public Transform[] cT;   // Contact scratch: arcade / SIFAS body anchors, arm transforms (ikMerge)
        public Transform[] outDump; public string[] outDumpNames;   // arcade outfit points for -arcdumprig (OutfitDumpPoints)
        // LoadScale (cNN.arcs): the bones the arcade dance scales (finger segments), per frame its local scale (int16 / 16384,
        // frames x sN x 3), the weights that turn it into the SIFAS bone's own axes (3 per bone) and the bone's rest localScale
        public Bone[] sBone; public short[] sData; public int sN; public Vector3[] sW, sRest;
        // LoadTwist (cNN.arct): the arm twist helpers' own keyed rotation, per frame its local rotation in the .arch's axes
        // (int16 / 32767, frames x tN x 4) under the arcade node names; null without the sidecar. ci0 / ci1 / ca: this frame's
        // dance frames and blend (LateUpdate), for ArcHd's helpers (TwistCur)
        public string[] tName; public short[] tData; public int tN;
        // v2: per helper row its index into tsData's rows (-1: no scale track), local scale int16 / 16384 (frames x tsN x 3)
        public int[] tsOf; public short[] tsData; public int tsN;
        public int ci0, ci1; public float ca;
    }
    class Side
    {
        public Bone sh, arm, aroll, fa, froll, hand;
        public Transform h, i1, p1, m1;
        public readonly Transform[,] fj = new Transform[5, 5];   // [finger (fingers[]), knuckle 1..4]
        // BakeHands (null when the bake failed or both layers are off: then no finger / thumb layer): per arcade frame, the smoothed finger opening [finger][frame] (deg), the
        // thumb's smoothed turn as a vector in its (u, v) plane (deg: length = turn, angle = direction)
        public float[][] openS; public float[] thumbX, thumbY, thumbB, thumbA;   // thumbB: ThumbTip counter-bend at Thumb3 (deg); thumbA: the baked thumb aim (ThumbAimRaw / ThumbAimApply)
        // thumbZ (merge round 2, -arcthumbaxis): when not null, (thumbX, thumbY, thumbZ) is the turn as a rotation vector in
        // Thumb1's parent (hand) space (deg x axis), not a vector in the per-frame (u, v) plane
        public float[] thumbZ;
        public readonly bool[,] has = new bool[5, 5];   // fj[f, k] exists (read on worker threads, where Transform == null is not allowed)
        public bool palmOk;                              // h, i1, p1 exist
        public readonly Vector3[] hinge = new Vector3[5];   // joint-2 hinge axis per finger in joint 1's space, + = curl (zero = unknown)
        public Vector3 thumbHinge;                       // Thumb3's curl axis in Thumb2 space (NativeLimits swing y, + = curl; zero = unknown)
        public readonly Vector3[] snap = new Vector3[HP];   // live scratch (HandSnap)
        public float[] foreRef, armRef;   // BakeTwist: the arcade's wrist / arm twist per arcade frame, unwrapped over the song (deg)
    }
    static Side BuildSide(Member m, int s)
    {
        string S = sides[s]; var d = new Side();
        d.sh = FindBone(m, S + "Shoulder"); d.arm = FindBone(m, S + "Arm"); d.aroll = FindBone(m, S + "ArmRoll");
        d.fa = FindBone(m, S + "ForeArm"); d.froll = FindBone(m, S + "ForeArmRoll"); d.hand = FindBone(m, S + "Hand");
        d.h = FindUnder(m.hips, S + "Hand"); d.i1 = FindUnder(m.hips, S + "HandIndex1"); d.p1 = FindUnder(m.hips, S + "HandPinky1"); d.m1 = FindUnder(m.hips, S + "HandMiddle1");
        for (int f = 0; f < 5; f++) for (int k = 1; k <= 4; k++)
            {
                d.fj[f, k] = FindUnder(m.hips, S + "Hand" + fingers[f] + k); d.has[f, k] = d.fj[f, k] != null;
            }
        d.palmOk = d.h != null && d.i1 != null && d.p1 != null;
        // joint-2 hinge per finger, in Index1-style parent (joint 1) space: SIFAS's own dances bend joint 2 about local Z of the
        // table's mean rotation only (twist and the other swing within ~3 deg); flexion is the sign with the larger range.
        for (int f = 1; f < 5; f++)
        {
            float[] L;
            if (!NativeLimits.Table.TryGetValue(S + "Hand" + fingers[f] + "2", out L)) continue;
            var mean = new Quaternion(L[0], L[1], L[2], L[3]);
            d.hinge[f] = mean * Vector3.forward * (Mathf.Abs(L[8]) > Mathf.Abs(L[9]) ? -1f : 1f);
        }
        {   // the thumb's last joint bends about local y of its mean rotation (swing y range -78 .. +33 deg: flexion the larger side)
            float[] L;
            if (NativeLimits.Table.TryGetValue(S + "HandThumb3", out L)) d.thumbHinge = new Quaternion(L[0], L[1], L[2], L[3]) * Vector3.up * (Mathf.Abs(L[6]) > Mathf.Abs(L[7]) ? -1f : 1f);
        }
        return d;
    }
    // palm-side unit normal of the palm triangle (Hand, Index1, Pinky1): fingertips of a fist sit on its + side
    static Vector3 PalmN(Side d, int s) { var n = Vector3.Cross(d.i1.position - d.h.position, d.p1.position - d.h.position).normalized; return s == 1 ? -n : n; }
    readonly List<Member> members = new List<Member>();
    PlayableDirector director;
    bool posArc;

    // DOF auto-focus (ArcCam, record 106): a member's focus point by arcade id (cNN). The exe measures the 3D distance from the
    // camera to the live world position of her Bip001_Head node (FUN_140143da0 reads node character+0x416e, k = 5 of the d3500
    // name table): hooked 12-08 (notes/overnight/trc, trchook2 DOF106 on 70001, 2 cues): distance = |camera - Head| to 5
    // digits. No smoothing: the 80-frame moving average (d4d10, *(u32)(obj+0x38) = 80 traced) belongs to a separate path
    // baked at the dance start that the record 106 distance does not read. Here: the arcade Head track of her dance (.arcd v4
    // anchor 0, the arcade's own world Head position per frame), placed like the camera (PlaceXZ, height x WorldScale).
    static ArcDance focusOf;
    internal static bool FocusPoint(int id, out Vector3 p)
    {
        p = Vector3.zero; var d = focusOf; if (d == null) return false;
        foreach (var m in d.members)
            if (m.id == id && m.hips != null)
            {
                if (m.head != null) { p = m.head.position; return true; }
                var h = m.move != null ? m.move.position : m.hips.position;
                p = new Vector3(h.x, m.floorY, h.z); return true;
            }
        return false;
    }
    // the same point at dance clock `clock` (s): with the arcade formation (-arcpos arc, the default) her arcade Head track at
    // that clock, so a DOF cue replayed later measures where she was at its frame. With -arcpos sifas the x / z are the SIFAS
    // clip's, known only for the frame played now: her SIFAS head at this frame is used for any clock.
    internal static bool FocusPointAt(int id, double clock, out Vector3 p)
    {
        var d = focusOf; p = Vector3.zero; if (d == null) return false;
        if (!d.posArc) return FocusPoint(id, out p);
        foreach (var m in d.members)
            if (m.id == id && m.hips != null)
            {
                double fr = clock * m.fps; if (fr < 0) fr = 0; if (fr > m.frames - 1) fr = m.frames - 1;
                int i0 = (int)fr, i1 = Mathf.Min(i0 + 1, m.frames - 1);
                if (m.anc != null)
                {
                    var hd = Vector3.Lerp(m.anc[i0 * 5], m.anc[i1 * 5], (float)(fr - i0));
                    p = PlaceXZ(hd, hd.y * WorldScale); return true;
                }
                var hp = Vector3.Lerp(m.hipsPos[i0], m.hipsPos[i1], (float)(fr - i0));
                p = PlaceXZ(hp, m.floorY); return true;
            }
        return false;
    }

    public static void Attach(GameObject host, PlayableDirector director, Dictionary<int, Transform> memberRoots, Dictionary<int, int> memberIds,
        Transform camRig, LLAS.Scene.Live.Components.LiveCoreCameraWork camWork, PostFX post, Dictionary<int, int> slotIds = null)
    {
        // -arcade <dir>: the whole arcade version in one flag (dance cNN.arcd, camera *.arcc, face face_*.txt from that folder)
        ResetPerMv();   // before any early return
        var dir = DanceDir;
        var camFile = CamFile;
        WorldScale = UnitScale;   // camera without the arcade dance
        PlaceS = WorldScale; PlaceO = Vector2.zero;   // ArcPlace.cs: refitted below when the dance is loaded
        if (string.IsNullOrEmpty(dir) && string.IsNullOrEmpty(camFile)) return;
        PortCulling.SetArcade(true);   // the SIFAS per-shot culling assumes the SIFAS formation and SIFAS shots (own flag: camera modes can't undo it)
        Debug.Log("[ARC] dance " + (dir ?? "off") + ", camera " + (camFile ?? "off"));
        // dance clock = timeline + offset: offset.txt in the data folder (batch tool: music start frame / 60 + audio offset),
        // else 17.917 (Snow halation, measured); -arcoffset wins
        float fileOff = 17.917f; var dd = DataDir();
        if (dd != null && File.Exists(Path.Combine(dd, "offset.txt")))
        {
            if (!float.TryParse(File.ReadAllText(Path.Combine(dd, "offset.txt")).Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out fileOff))
            { fileOff = 17.917f; Debug.LogError("[ARC] unreadable offset.txt in " + dd + ", dance clock falls back to 17.917 s"); }
        }
        else if (!string.IsNullOrEmpty(dir) && Arg("-arcoffset") == null)
            Debug.LogError("[ARC] no offset.txt in " + (dd ?? "(no data folder)") + ", dance clock falls back to 17.917 s (Snow halation)");
        Offset = FArg("-arcoffset", fileOff);
        if (!string.IsNullOrEmpty(dir))
        {
            var d = host.AddComponent<ArcDance>(); focusOf = d;
            d.director = director; d.diag = Arg("-arcdiag") != null;
            // arcade formation by default with either camera: SIFAS's own hips x/z under the arcade legs made planted feet slide
            // (Bokutachi: 6.6% of planted arcade foot samples over 0.3 m/s vs 1.0% with the fitted arcade formation, foot_slide.py)
            d.posArc = (Arg("-arcpos") ?? "arc") == "arc";
            var only = Arg("-arcmembers");
            int oneId; var ids = string.IsNullOrEmpty(only) ? null : new HashSet<int>(only.Split(',').Where(x => int.TryParse(x.Trim(), out oneId)).Select(x => int.Parse(x.Trim())));   // (test flag: an unreadable id is left out)
            // every member's dance and finger-scale file unpacked in parallel first (PackedFile.Prefetch); the loop takes them in order
            PackedFile.Prefetch(memberRoots.Keys.Select(k => PartId(k, memberIds, slotIds)).Where(i => i != 0 && (ids == null || ids.Contains(i)))
                .SelectMany(i => new[] { "arcd", "arcs", "arct" }
                                    .Select(x => Path.Combine(dir, string.Format("c{0:00}.", i) + x))));
            foreach (var kv in memberRoots.OrderBy(k => k.Key))
            {
                // the part (cNN.arcd) is the slot's: its member in the MV as made, whoever the custom deck put there
                int id = PartId(kv.Key, memberIds, slotIds); if (id == 0) continue;
                if (ids != null && !ids.Contains(id)) continue;
                var f = Path.Combine(dir, string.Format("c{0:00}.arcd", id));
                if (!File.Exists(f))
                {
                    // borrowed stage (a song with no SIFAS MV of its own, played on a donor MV): a donor member who is not in
                    // the arcade song would dance the donor's own choreography to the wrong music, so she is not shown (solo,
                    // duo and sub-unit songs on a full-group donor). Renderers off rather than the object, so the timeline's
                    // own activation tracks cannot bring her back; her per-frame components are switched off (Inert).
                    if (Borrowed) { Inert(kv.Value); HiddenSlots.Add(kv.Value); Debug.Log("[ARC] member " + id + " not in this song: hidden"); }
                    else Debug.LogWarning("[ARC] no dance file " + f);
                    continue;
                }
                var m = d.Load(f, kv.Key, id, kv.Value);
                if (m != null) { d.BakeHands(m, Path.ChangeExtension(f, ".hands")); d.members.Add(m); Driven.Add(kv.Value); }
            }
            PackedFile.ClearPrefetch();   // files no member read (a load that failed part way) are not kept
            // arcade HD girls on stand-in bodies (Saint Snow, ArcHd.HdIds) are left out: a stand-in's hips are not the girl's
            var hd = ArcHd.HdIds();
            // (by the slot's member now: ArcHd builds the HD girl from that id)
            var own = d.members.Where(m => { int a; return !hd.Contains(memberIds.TryGetValue(m.slot, out a) ? a : m.id); }).ToList();
            if (own.Count > 0) WorldScale = own.Average(m => m.scale);
            if (d.posArc || camFile != null) FitPlacement(director, d.members, memberRoots.Values);   // ArcPlace.cs: SIFAS = s x arcade + offset, from the SIFAS timeline of this MV
            HideHandProps(memberRoots.Values);
            d.AttachProps(memberRoots);   // ArcProps.cs: the arcade hand props (fans, towels ...), after the SIFAS hand mics are hidden
            // hair also collides with the game's own upper-arm / thigh colliders where its strand starts clear of them (SwingSim.ArcExtra)
            SwingSim.ArcExtra = d.members.Count > 0;
            Debug.Log("[ARC] dance: " + d.members.Count + " members, offset " + Offset + " s, positions " + (d.posArc ? "arcade" : "sifas") + ", world scale " + WorldScale.ToString("F4"));
        }
        else if (!string.IsNullOrEmpty(camFile)) PlaceForCamera(director, memberRoots, memberIds, slotIds);   // ArcPlace.cs
        if (!string.IsNullOrEmpty(camFile)) ArcCam.Attach(host, director, camRig, camWork, post, camFile);
    }

    /// per-MV statics that hold the previous MV's (destroyed) transforms and renderers: MvPlayer.Start (also for the song select)
    /// and Attach clear them
    public static void ResetPerMv() { Driven.Clear(); HiddenSlots.Clear(); hidden.Clear(); fcache.Clear(); }

    /// the arcade part (cNN.arcd, face_*.txt c<id>) a slot plays: the slot's member in the MV as made (slotIds, before the custom
    /// deck), else (extra HD slots, ArcHd.AddSlots) the member now in it. 0 = no member.
    internal static int PartId(int slot, Dictionary<int, int> memberIds, Dictionary<int, int> slotIds)
    {
        int id; if (slotIds != null && slotIds.TryGetValue(slot, out id) && id != 0) return id;
        return memberIds != null && memberIds.TryGetValue(slot, out id) ? id : 0;
    }

    /// a transform under a slot hidden as "not in this song" (camera framing, DOF focus, diagnostics skip it)
    public static bool Hidden(Transform t) { if (HiddenSlots.Count == 0) return false; for (; t != null; t = t.parent) if (HiddenSlots.Contains(t)) return true; return false; }

    // a member hidden as "not in this song": renderers off, and her per-frame work too (SIFAS body animation, facial graph with
    // its eye-line renderers, hair / skirt swing, toe shadows), so nothing of her moves or is picked up by focus / framing
    static void Inert(Transform root)
    {
        foreach (var r in root.GetComponentsInChildren<Renderer>(true)) r.enabled = false;
        int n = 0;
        foreach (var b in root.GetComponentsInChildren<Behaviour>(true))
            if (b is Animator || b is MemberFacial || b is SwingSim || b is LLAS.Components.Members.ShadowComponent) { b.enabled = false; n++; }
        Debug.Log("[ARC] " + root.name + ": " + n + " components off (hidden)");
    }

    // The SIFAS hand microphones belong to the SIFAS choreography (the arcade dance has no hand mic and puts hands on the face,
    // so the mic ends up inside it). Hide every renderer attached to a hand/finger bone; -arcmic 1 keeps them.
    static readonly List<Renderer> hidden = new List<Renderer>();
    static bool preCullHooked;
    static void HideHandProps(IEnumerable<Transform> roots)
    {
        // the SIFAS timeline / prop ports may switch them back on: keep them off right before every camera renders
        hidden.Clear();   // renderers of the previous MV
        if (!preCullHooked) { preCullHooked = true; Camera.onPreCull += c => { foreach (var h in hidden) if (h != null) h.enabled = false; }; }
        // a member hidden as "not in this song" stays hidden the same way: her facial animation switches the display_OnOff
        // eye parts (LeftEyeWhiteLine / RightEyeWhiteLine) back on, which then floated by the soloist's face where the hidden
        // girl dances the donor choreography (91540: Chika's eye lines beside Mari's face at 0:29)
        foreach (var s in HiddenSlots) foreach (var r in s.GetComponentsInChildren<Renderer>(true)) { r.enabled = false; hidden.Add(r); }
        if (Arg("-arcmic") == "1") return;
        foreach (var root in roots)
        {
            if (root == null) continue;
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
            {
                string path = ""; bool hand = false;
                Transform anchor = r is SkinnedMeshRenderer && ((SkinnedMeshRenderer)r).rootBone != null ? ((SkinnedMeshRenderer)r).rootBone : r.transform;
                for (var t = anchor; t != null && t != root; t = t.parent)
                {
                    var n = t.name.ToLowerInvariant();
                    if (n.Contains("hand") || n.Contains("finger") || n.Contains("wrist") || n.Contains("mic")) hand = true;
                    path = t.name + "/" + path;
                }
                if (r.name.ToLowerInvariant().Contains("mic")) hand = true;
                if (Arg("-arcdiag") != null) Debug.Log("[ARCREND] " + root.name + ": " + r.GetType().Name + " " + r.name + " (" + path + ") mat " + (r.sharedMaterial != null ? r.sharedMaterial.name : "-"));
                if (!hand) continue;
                r.enabled = false; hidden.Add(r);
                Debug.Log("[ARC] hid hand prop " + root.name + ": " + r.name + " (" + path + ")");
            }
        }
    }

    static string RStr(BinaryReader r) { int n = r.ReadByte(); return new string(r.ReadChars(n)); }

    static Transform FindUnder(Transform root, string name)
    {
        var q = new Queue<Transform>(); q.Enqueue(root);
        while (q.Count > 0) { var t = q.Dequeue(); if (t.name == name) return t; foreach (Transform c in t) q.Enqueue(c); }
        return null;
    }

    Member Load(string file, int slot, int id, Transform root)
    {
        var all = root.GetComponentsInChildren<Transform>(true);
        var hips = all.FirstOrDefault(x => x.name == "Hips" && x.parent != null && x.parent.name == "Hips_Position") ?? all.FirstOrDefault(x => x.name == "Hips");
        if (hips == null) { Debug.LogError("[ARC] member " + slot + ": no Hips"); return null; }
        var m = new Member { slot = slot, id = id, hips = hips, root = root };
        for (var p = hips.parent; p != null && p != root; p = p.parent) if (p.name == "Move") { m.move = p; break; }
        // A damaged file (an export cut short, a bad header) is a load error with the file named (audit 2026-11-28 #2 / #18): a
        // file cut before its last block threw EndOfStreamException, one cut in it dropped the member, a bad frame or bone count
        // threw on an array allocation or (0 frames) indexed -1 every frame. MvPlayer.LoadFailed ends the MV with the message.
        try { return Load0(file, m, hips, root); }
        catch (EndOfStreamException) { throw new InvalidDataException("dance file " + file + " is truncated"); }
    }
    Member Load0(string file, Member m, Transform hips, Transform root)
    {
        int slot = m.slot, id = m.id;
        using (var r = new BinaryReader(PackedFile.OpenRead(file), System.Text.Encoding.ASCII))
        {
            int ver = new string(r.ReadChars(4)) == "ARCD" ? r.ReadInt32() : -1;
            if (ver < 2 || ver > 5) throw new InvalidDataException("dance file " + file + " is not an .arcd of version 2 to 5");
            m.frames = r.ReadInt32(); m.fps = r.ReadSingle(); m.arcLeg = r.ReadSingle(); m.arcHipsY = r.ReadSingle(); m.arcFootY = r.ReadSingle();
            if (ver >= 4) { m.armLen = new float[6]; for (int i = 0; i < 6; i++) m.armLen[i] = r.ReadSingle(); }
            m.nb = r.ReadInt32();
            // frames x (hips 12 + feet 24 + v4 anchors 60 + bones x 8) bytes follow the bone table: more than the file holds = damaged
            long left = r.BaseStream.Length - r.BaseStream.Position, perFrame = 12 + 24 + (ver >= 4 ? 60 : 0) + 8L * System.Math.Max(0, m.nb);
            // arcHipsY / arcLeg divide the SIFAS heights below (m.scale, legScale): 0 or NaN would put the hips and the camera at NaN
            if (m.frames <= 0 || m.nb <= 0 || m.nb > 4096 || !(m.fps > 0f) || !(m.arcHipsY > 0f) || !(m.arcLeg > 0f) || (long)m.frames * perFrame > left)
                throw new InvalidDataException(string.Format(System.Globalization.CultureInfo.InvariantCulture, "dance file {0} has a bad header ({1} frames at {2} fps, {3} bones, arcade hips height {5}, leg {6}, {4} bytes after it) or is truncated", file, m.frames, m.fps, m.nb, left, m.arcHipsY, m.arcLeg));
            m.bones = new Bone[m.nb];
            var missing = new List<string>();
            for (int i = 0; i < m.nb; i++)
            {
                string s = RStr(r), a = RStr(r), from = RStr(r), to = RStr(r);
                var dir = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                var side = ver >= 3 ? new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()) : Vector3.zero;
                float blen = ver >= 5 ? r.ReadSingle() : 0f;   // v5: arcade bind length of the segment
                var t = s == "Hips" ? hips : FindUnder(hips, s);
                var b = new Bone { t = t, name = s, align = Quaternion.identity, dir = dir, side = side, len = blen };
                if (t == null) { missing.Add(s); m.bones[i] = b; continue; }
                b.rest = t.rotation;
                for (var p = t; p != null && p != root; p = p.parent) b.depth++;
                if (from != "")
                {
                    var tf = from == "Hips" ? hips : FindUnder(hips, from); var tt = FindUnder(hips, to);
                    if (tf != null && tt != null && (tt.position - tf.position).sqrMagnitude > 1e-10)
                    {
                        var sd = (tt.position - tf.position).normalized;
                        b.align = Quaternion.FromToRotation(sd, dir);
                        // Collarbones: the arcade Biped clavicle points 23 deg higher than SIFAS's at every arm height (median of
                        // arcade minus SIFAS's own dances per arm-elevation bin: 22.6-24.7, measure/compare/clavicle.py), a skeleton
                        // difference, not a shrug. Copying its direction lifted SIFAS's shoulders all the time and pulled the
                        // armpit skin (Bokutachi 87.2 s; SIFAS has no shoulder helper bones). So the arcade clavicle direction is
                        // turned down by that offset first. The hands are kept where the arcade clavicle would put them (ArmKeep).
                        // -arcclavicle <deg> (default 23, 0 = old direction match).
                        // (A thumb base calibration, -arcthumbcal, was removed 2026-11-19: off since 2026-11-18, close-ups of the
                        // arcade model vs ours showed the calibrated thumb standing up out of the fist where the arcade lays it
                        // across the fingers; measure/work/hands/thumb_R.jpg, thumb_L.jpg.)
                        if (s.EndsWith("Shoulder") && clavDrop > 0f)
                        {
                            b.alignArc = b.align; b.clav = true;
                            b.align = Quaternion.FromToRotation(sd, Vector3.RotateTowards(dir, Vector3.down, clavDrop * Mathf.Deg2Rad, 0f));
                        }
                        // v3 hands/fingers: also match the twist around the bone with the palm side (Index1 -> Pinky1)
                        string S = s.StartsWith("Left") ? "Left" : "Right";
                        Transform i1 = side != Vector3.zero ? FindUnder(hips, S + "HandIndex1") : null, p1 = i1 != null ? FindUnder(hips, S + "HandPinky1") : null;
                        if (i1 != null && p1 != null)
                        {
                            var ss = p1.position - i1.position;
                            if (Vector3.Cross(sd, ss).sqrMagnitude > 1e-8 && Vector3.Cross(dir, side).sqrMagnitude > 1e-8)
                            {
                                var full = Quaternion.LookRotation(dir, side) * Quaternion.Inverse(Quaternion.LookRotation(sd, ss));
                                if (s == "LeftHand" || s == "LeftHandIndex1" || s == "LeftHandThumb1")
                                    Debug.Log(string.Format("[ARC] member {0} {1}: twist fix {2:F1} deg", slot, s, Quaternion.Angle(full, b.align)));
                                b.align = full;
                            }
                        }
                    }
                    else missing.Add(s + "(dir " + from + "->" + to + ")");
                }
                m.bones[i] = b;
            }
            m.hipsPos = new Vector3[m.frames];
            for (int f = 0; f < m.frames; f++) m.hipsPos[f] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            m.feet = new Vector3[m.frames * 2];
            for (int f = 0; f < m.frames * 2; f++) m.feet[f] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            if (ver >= 4)
            {
                m.anc = new Vector3[m.frames * 5];
                for (int f = 0; f < m.frames * 5; f++) m.anc[f] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            }
            var bytes = r.ReadBytes(m.frames * m.nb * 8);
            if (bytes.Length != m.frames * m.nb * 8 || r.BaseStream.Position != r.BaseStream.Length)   // truncated file or a format mismatch: refuse instead of playing garbage rotations
                throw new InvalidDataException(string.Format("dance file {0}: {1} rotation bytes, expected {2}, {3} bytes left over (version {4})", file, bytes.Length, m.frames * m.nb * 8, r.BaseStream.Length - r.BaseStream.Position, ver));
            m.q = new short[m.frames * m.nb * 4];
            System.Buffer.BlockCopy(bytes, 0, m.q, 0, bytes.Length);
            if (missing.Count > 0) Debug.LogWarning("[ARC] member " + slot + " missing SIFAS bones: " + string.Join(", ", missing.ToArray()));
        }
        m.order = Enumerable.Range(0, m.nb).Where(i => m.bones[i].t != null).OrderBy(i => m.bones[i].depth).ToArray();
        if (twistDiag)
        {
            Bone fa = FindBone(m, "LeftForeArm"), roll = FindBone(m, "LeftForeArmRoll"), hand = FindBone(m, "LeftHand");
            if (fa != null && roll != null && hand != null)
            {
                var seg = hand.t.position - fa.t.position;
                Debug.Log(string.Format("[TWIST] member {0}: ForeArmRoll parent {1}, at {2:F2} of the forearm; Hand parent {3}; roll children {4}",
                    slot, roll.t.parent.name, Vector3.Dot(roll.t.position - fa.t.position, seg) / seg.sqrMagnitude, hand.t.parent.name,
                    string.Join(",", roll.t.Cast<Transform>().Select(x => x.name).ToArray())));
            }
        }
        System.Func<string, float> leg = S =>
        {
            Transform u = FindUnder(hips, S + "UpLeg"), l = FindUnder(hips, S + "Leg"), f = FindUnder(hips, S + "Foot");
            return u != null && l != null && f != null ? Vector3.Distance(u.position, l.position) + Vector3.Distance(l.position, f.position) : 0f;
        };
        float sl = (leg("Left") + leg("Right")) / 2f;
        m.legScale = sl > 0f ? sl / m.arcLeg : 1f;
        float floor = root.position.y; m.floorY = floor;
        m.scale = (hips.position.y - floor) / m.arcHipsY;   // hips height ratio at rest (SIFAS A-pose / arcade T-pose, both standing)
        m.footL = FindUnder(hips, "LeftFoot"); m.footR = FindUnder(hips, "RightFoot");
        m.restFootY = m.footL != null && m.footR != null ? (m.footL.position.y + m.footR.position.y) / 2f - floor : 0f;
        var la = FindUnder(hips, "LeftArm"); var lf = FindUnder(hips, "LeftForeArm");
        float elev = la != null && lf != null ? Vector3.Angle(Vector3.down, lf.position - la.position) : -1f;
        m.head = FindUnder(hips, "Head"); m.armL = FindUnder(hips, "LeftArm"); m.armR = FindUnder(hips, "RightArm");
        m.foreL = FindUnder(hips, "LeftForeArm"); m.foreR = FindUnder(hips, "RightForeArm");
        m.handL = FindUnder(hips, "LeftHand"); m.handR = FindUnder(hips, "RightHand");
        m.rollL = FindUnder(hips, "LeftArmRoll"); m.rollR = FindUnder(hips, "RightArmRoll");
        m.side = new[] { BuildSide(m, 0), BuildSide(m, 1) };
        foreach (var b in m.bones)
        {
            if (b.t == null) continue;
            switch (b.name) { case "Hips": m.hipsB = b; break; case "Spine": m.sp0 = b; m.spRootLocal = b.t.localPosition; break; case "Spine1": m.sp1 = b; break; case "Spine2": m.sp2 = b; break; case "Neck": m.neckB = b; break; case "Head": m.headB = b; break; }
        }
        m.upLegL = FindUnder(hips, "LeftUpLeg"); m.upLegR = FindUnder(hips, "RightUpLeg"); m.legL = FindUnder(hips, "LeftLeg"); m.legR = FindUnder(hips, "RightLeg");
        DumpRest(m, root);   // -arcdumprig (ArcRigDump.cs): the rest pose as loaded, before ArmFit stretches the arms
        ArmFit(m);
        BakeTwist(m);
        // the finger scale sidecar is optional: one cut short or with bad counts leaves the dance unscaled, it does not end the MV.
        // IOException covers a cut plain file (EndOfStreamException) and a damaged packed one (PackedFile: bad header, short
        // deflate stream); InvalidDataException is the deflate stream's own error. Both loaders set the member's fields only at
        // their end, so a throw leaves no half-read state.
        try { LoadScale(m, file); }
        catch (System.Exception e) when (SidecarError(e))
        { Debug.LogError("[ARC] damaged finger scale file next to " + file + " (" + e.GetType().Name + ": " + e.Message + "): no finger scale"); }
        // the twist helper sidecar is optional too: a damaged one leaves the outfit's helpers on the fitted ratios (ArcHd.Twist)
        try { LoadTwist(m, file); }
        catch (System.Exception e) when (SidecarError(e))
        { Debug.LogError("[ARC] damaged twist helper file next to " + file + " (" + e.GetType().Name + ": " + e.Message + "): helpers on the fitted ratios"); }
        Debug.Log(string.Format("[ARC] member {0} (id {1}) {2}: {3} bones, {4} frames, leg SIFAS {5:F3} / arcade {6:F3} = {7:F3}, hips SIFAS {8:F3} / arcade {9:F3} = {10:F3}, foot y SIFAS {11:F3} arcade {12:F3}, rest L upper arm {13:F1} deg from down, hips fwd {14}",
            slot, id, Path.GetFileName(file), m.order.Length, m.frames, sl, m.arcLeg, m.legScale, hips.position.y - floor, m.arcHipsY, m.scale, m.restFootY, m.arcFootY, elev, hips.forward.ToString("F2")));
        return m;
    }

    bool diag;
    // Finger scale (notes/arcade_test/finger_scale/NOTES.md). The arcade dances scale the finger
    // segments of a curled finger (segment 1 z up to 1.10, segment 2 y / z down to 0.75 / 0.91, segment 3 x up to 1.33) and its
    // engine inherits the full matrix, so the finger gets thinner where it folds and segment 3, skewed by segment 2's squash,
    // points up to 8 deg (19 on 0070) off its rotation (fingertips up to 7.5 mm, 0020 Umi). Unity's transforms inherit the same
    // way (world matrix = parent world x TRS), so the scale goes on the SIFAS bone as a localScale: SIFAS bone frame = D x align x
    // rest = arcade frame (D x B) x K with K = B^-1 x align x rest, the arcade axis i shares SIFAS axis j by (K e_j)_i^2 (a
    // permutation when the rigs' axes agree: the log line gives the worst match). The sidecar is tools/arcade/batch/arc_dance.py's
    // cNN.arcs; no sidecar, no scale. It is applied after every hand layer (LateUpdate) and the hand bake does not see it:
    // those layers stay on the unscaled fingers they were measured on (NOTES.md: fed the scaled tips, they regressed).
    // what a damaged optional sidecar (.arcs / .arct, plain or packed) throws: a cut or unreadable file, a bad packed header or
    // deflate stream (IOException, EndOfStreamException included; InvalidDataException), bad counts (Overflow / Argument)
    internal static bool SidecarError(System.Exception e)
    { return e is IOException || e is InvalidDataException || e is System.OverflowException || e is System.ArgumentException; }
    static void LoadScale(Member m, string file)
    {
        var sf = file.Substring(0, file.Length - 5) + ".arcs";
        if (!File.Exists(sf)) return;
        using (var r = new BinaryReader(PackedFile.OpenRead(sf)))
        {
            if (new string(r.ReadChars(4)) != "ARCS" || r.ReadInt32() != 1) { Debug.LogError("[ARC] bad finger scale file " + sf); return; }
            int nfr = r.ReadInt32(), nb = r.ReadInt32();
            if (nfr != m.frames || nb != m.nb) { Debug.LogError(string.Format("[ARC] {0}: {1} frames / {2} bones, the .arcd has {3} / {4}: no finger scale", sf, nfr, nb, m.frames, m.nb)); return; }
            var B = new Quaternion[nb];
            for (int i = 0; i < nb; i++) B[i] = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            int ns = r.ReadInt32(); var rows = new int[ns];
            for (int k = 0; k < ns; k++) rows[k] = r.ReadInt32();
            var bytes = r.ReadBytes(nfr * ns * 6);
            if (bytes.Length != nfr * ns * 6 || r.BaseStream.Position != r.BaseStream.Length) { Debug.LogError("[ARC] truncated finger scale file " + sf); return; }
            var data = new short[nfr * ns * 3]; System.Buffer.BlockCopy(bytes, 0, data, 0, bytes.Length);
            var sb = new List<Bone>(); var sw = new List<Vector3>(); var sr = new List<Vector3>(); var keep = new List<int>();
            float worst = 1f; string worstN = "";
            for (int k = 0; k < ns; k++)
            {
                if (rows[k] < 0 || rows[k] >= nb) { Debug.LogError("[ARC] finger scale file " + sf + ": row " + rows[k] + " out of range"); return; }
                var b = m.bones[rows[k]];
                if (b.t == null) continue;   // a bone SIFAS lacks: nothing to scale
                keep.Add(k); sb.Add(b); sr.Add(b.t.localScale);
                var K = Quaternion.Inverse(B[rows[k]]) * b.align * b.rest;
                for (int j = 0; j < 3; j++)
                {
                    var e = K * (j == 0 ? Vector3.right : j == 1 ? Vector3.up : Vector3.forward);
                    sw.Add(Vector3.Scale(e, e));
                    float c = Mathf.Max(Mathf.Abs(e.x), Mathf.Abs(e.y), Mathf.Abs(e.z));
                    if (c < worst) { worst = c; worstN = b.name; }
                }
            }
            if (keep.Count == 0) return;
            int n = keep.Count; var d2 = new short[nfr * n * 3];
            for (int f = 0; f < nfr; f++) for (int j = 0; j < n; j++) for (int c = 0; c < 3; c++) d2[(f * n + j) * 3 + c] = data[(f * ns + keep[j]) * 3 + c];
            m.sBone = sb.ToArray(); m.sW = sw.ToArray(); m.sRest = sr.ToArray(); m.sData = d2; m.sN = n;
            Debug.Log(string.Format("[ARC] member {0}: finger scale on {1} bones, axes match cos >= {2:F3} ({3})", m.slot, n, worst, worstN));
        }
    }
    // Arm twist helpers (coverage item 17): the arcade outfits skin the arms to kataX_01..03 / armX_04 / 05 / handX_06, which every
    // arcade dance keys itself (pure twists about their x). tools/arcade/batch/arc_dance.py writes them to the sidecar cNN.arct
    // (v1: "ARCT", i32 1, i32 frames, i32 n, n x str arcade node, int16 frames x n x 4 / 32767 = the local rotation in the .arch's
    // Unity axes); ArcHd sets it as the outfit node's localRotation (TwistRow / TwistCur). v2 (a helper has a scale track): after
    // the names i32 ns, ns x i32 row, then the rotations, then int16 frames x ns x 3 / 16384 = that row's local scale (Unity
    // axes), ArcHd's localScale (TwistScale; ll3.exe scales the node's local matrix, NOTES of twist17). No sidecar (older
    // exports): the helpers stay on ArcHd's fitted ratios.
    static void LoadTwist(Member m, string file)
    {
        var tf = file.Substring(0, file.Length - 5) + ".arct";
        if (!File.Exists(tf)) return;
        using (var r = new BinaryReader(PackedFile.OpenRead(tf), System.Text.Encoding.ASCII))
        {
            int ver = new string(r.ReadChars(4)) == "ARCT" ? r.ReadInt32() : 0;
            if (ver != 1 && ver != 2) { Debug.LogError("[ARC] bad twist helper file " + tf); return; }
            int nfr = r.ReadInt32(), n = r.ReadInt32();
            if (nfr != m.frames || n <= 0 || n > 64) { Debug.LogError(string.Format("[ARC] {0}: {1} frames / {2} helpers, the .arcd has {3} frames: helpers on the fitted ratios", tf, nfr, n, m.frames)); return; }
            var names = new string[n];
            for (int k = 0; k < n; k++) names[k] = RStr(r);
            int ns = ver >= 2 ? r.ReadInt32() : 0;
            if (ns < 0 || ns > n) { Debug.LogError("[ARC] bad twist helper file " + tf); return; }
            var of = new int[n]; for (int k = 0; k < n; k++) of[k] = -1;
            for (int k = 0; k < ns; k++) { int row = r.ReadInt32(); if (row < 0 || row >= n || of[row] >= 0) { Debug.LogError("[ARC] bad twist helper file " + tf); return; } of[row] = k; }
            var bytes = r.ReadBytes(nfr * n * 8); var sb = r.ReadBytes(nfr * ns * 6);
            if (bytes.Length != nfr * n * 8 || sb.Length != nfr * ns * 6 || r.BaseStream.Position != r.BaseStream.Length) { Debug.LogError("[ARC] truncated twist helper file " + tf); return; }
            var data = new short[nfr * n * 4]; System.Buffer.BlockCopy(bytes, 0, data, 0, bytes.Length);
            m.tName = names; m.tData = data; m.tN = n;
            if (ns > 0) { var sd = new short[nfr * ns * 3]; System.Buffer.BlockCopy(sb, 0, sd, 0, sb.Length); m.tsOf = of; m.tsData = sd; m.tsN = ns; }
            Debug.Log("[ARC] member " + m.slot + ": " + n + " arm twist helpers from the dance's own tracks" + (ns > 0 ? ", " + ns + " with their scale" : ""));
        }
    }
    // the SIFAS localScale of scaled bone k at frames i0 / i1 blended by a
    static Vector3 ScaleAt(Member m, int k, int i0, int i1, float a)
    {
        int ns = m.sN; const float u = 1f / 16384f;
        int o0 = (i0 * ns + k) * 3, o1 = (i1 * ns + k) * 3;
        var S = Vector3.Lerp(new Vector3(m.sData[o0], m.sData[o0 + 1], m.sData[o0 + 2]), new Vector3(m.sData[o1], m.sData[o1 + 1], m.sData[o1 + 2]), a) * u;
        return Vector3.Scale(m.sRest[k], new Vector3(Vector3.Dot(m.sW[k * 3], S), Vector3.Dot(m.sW[k * 3 + 1], S), Vector3.Dot(m.sW[k * 3 + 2], S)));
    }
    static void ApplyScale(Member m, int i0, int i1, float a)
    {
        for (int k = 0; k < m.sN; k++) m.sBone[k].t.localScale = ScaleAt(m, k, i0, i1, a);
    }
    static readonly float clavDrop = FArg("-arcclavicle", 23f);
    // After the lowered clavicle: records how far the arm root dropped (the Contact chest anchor uses it).
    static void ArmKeep(Member m, Bone clav, Quaternion q)
    {
        bool left = clav.name.StartsWith("Left");
        Transform up = left ? m.armL : m.armR;
        if (up == null) return;
        var c = clav.t; var local = Quaternion.Inverse(c.rotation) * (up.position - c.position);
        var armArc = c.position + q * clav.alignArc * clav.rest * local;
        if (left) m.armDropL = armArc - up.position; else m.armDropR = armArc - up.position;
        // No IK back to the arcade wrist (removed 2026-11-19, was -arcarmik 1): measured against the arcade's own joint
        // positions (compare/motion_cmp.py, Bokutachi, 2026-11-18) it moved the forearm under a hand held at its world
        // rotation, so the wrist broke (elbow bend error mean 11.2 / p95 36.5 deg, wrist 3.4 / 9.5) where the plain direction
        // copy below the lowered shoulder matches the arcade (elbow 2.0 / 6.7, wrist 0.8 / 2.5).
    }

    // Spine: the arcade Biped has two spine joints (Spine, Spine1) for SIFAS's three (Spine, Spine1, Spine2), and the exporter
    // drives SIFAS Spine1 and Spine2 from the same arcade Spine1, so Spine2 never bent and the whole bend piled on the joints
    // below (Spine p99 43 deg vs SIFAS's 24, Spine1 25 vs 14). The chest (Spine2) keeps the arcade's world rotation; the bend
    // from the hips to it is shared out the way SIFAS's own dances share it (p95 of each joint: 16.6 / 9.8 / 9.6 deg ->
    // 46 / 27 / 27 %, measure/compare/CHANGES.md).
    // Share from the arcade's lower segment (2026-11-27): the share above was measured from the hips, so SIFAS's Spine took 46 %
    // of the whole hips -> chest bend whatever the arcade's own lower segment (Bip001_Spine -> Spine1, keyed by its own joint)
    // did. In the deep bends that segment carries nearly all of the bend (10003 c9 20.8 s: arcade Spine joint 79 deg, chest
    // joint 5) and SIFAS's lower spine stayed 13 deg behind it; on other frames it sat 4-5 deg forward (torso_lean.md). Now
    // SIFAS's Spine keeps the arcade lower segment's own direction (D_Spine x align, the base loop's rotation: the exporter's
    // mapping, arcade Spine -> SIFAS Spine), and only the arcade's chest joint (lower segment -> chest) is shared out above
    // it, Spine1 / Spine2 at 73 / 27 % as before (Spine2 keeps the share's top 27 %). Measured on the old build's dumps
    // (torso_tools/sim.py): putting the chest base exactly on the arcade's (lower chord Spine -> Spine2 on the arcade's lower
    // segment) needs Spine2 to take the whole chest joint: frame-to-frame steps > 3 deg on Spine2 in 2238 frames of 10003
    // (gate step>3.0: 104 -> 2288), pose_deliberate 117 -> 1192; this keeps both at the old values.
    static void SpineSpread(Member m)
    {
        if (m.hipsB == null || m.sp0 == null || m.sp1 == null || m.sp2 == null) return;
        var carry = m.hipsB.t.rotation * Quaternion.Inverse(m.hipsB.rest);   // the hips' turn, applied to the rest pose above it
        var w2 = m.sp2.t.rotation;
        var B = w2 * Quaternion.Inverse(carry * m.sp2.rest);                 // bend hips -> chest, world space
        var L = m.sp0.t.rotation * Quaternion.Inverse(carry * m.sp0.rest);   // bend hips -> arcade lower segment (Spine as the base loop set it)
        m.sp1.t.rotation = Quaternion.Slerp(L, B, 0.73f) * carry * m.sp1.rest;
        m.sp2.t.rotation = w2;
    }

    // Spine root: the arcade dances key a TRANSLATION on Bip001_Spine as well (the 3ds Max Biped's spine base swinging on the
    // pelvis: constant length, turned in the hips' sagittal plane by up to 47 deg; 10003 c09 1175 keys, 11001 c105 2867), and
    // the retarget copies rotations only, so SIFAS's spine root stayed rigid on its hips and the whole upper body leaned less
    // than the arcade's in those moves (11001 Chika 36.9 s: spine root turned 26.7 deg, our torso 8.5 deg behind, neck 5.8 cm;
    // physwork/round3/torso_lean.md). The arcade spine root is rebuilt from the file (Head anchor minus D * bind dir * bind
    // length of Neck, Spine1 and Spine; equals the arcade's own joint to 0.005 cm) and SIFAS's spine root is put on the
    // arcade's pelvis direction (hips -> spine root) at SIFAS's own pelvis length, turned about the hips joint. That is the
    // direction copy every other segment gets (align = FromTo(SIFAS dir, arcade dir)); the hips bone has no segment of its own
    // to align, so before this the SIFAS rest pelvis kept pointing 9.8 deg further forward than the arcade's on every frame,
    // and with the rest offset only turned by the arcade's turn (against the arcade Spine bind dir, 0.02 deg off the true bind
    // offset) that bias stayed (torso +2.4..3.0 deg, neck 2.3 cm forward). No bind direction is needed now: the target is the
    // arcade's own offset this frame. Every rotation stays as it is (the chest keeps the arcade's world rotation), the upper
    // body moves with the spine root. Needs v5 files.
    static void SpineRoot(Member m, int i0, int i1, float a)
    {
        Bone s0 = m.sp0, s1 = m.sp1, nk = m.neckB;
        m.spDir = Vector3.zero;
        if (s0 == null || s1 == null || nk == null || m.anc == null || s0.len <= 0f || s1.len <= 0f || nk.len <= 0f) return;
        var head = Vector3.Lerp(m.anc[i0 * 5], m.anc[i1 * 5], a);
        var spine = head - nk.cur * (nk.dir * nk.len) - s1.cur * (s1.dir * s1.len) - s0.cur * (s0.dir * s0.len);
        var off = spine - Vector3.Lerp(m.hipsPos[i0], m.hipsPos[i1], a);
        if (off.sqrMagnitude < 1e-10f) return;
        m.spDir = off.normalized;   // the arcade outfit skeleton puts its own spine root on it too (ArcHd.Retarget)
        s0.t.localPosition = m.spRootLocal;   // from SIFAS's own rest offset every frame, never from last frame's
        var hp = m.hips.position; var rig = s0.t.position - hp;
        s0.t.position = hp + Quaternion.FromToRotation(rig, off) * rig;
    }

    // Neck: the arcade neck reached 57 deg past rest where SIFAS's own dances stop at 44 (2.9% of samples outside SIFAS's
    // range + 5, review_fable/head.py). It is clamped to SIFAS's own range + 5 deg (NativeLimits, like the fingers); the head
    // keeps its world rotation (the arcade's gaze). Removing the neck's constant 18.6 deg offset instead (native_bias.py) was
    // measured and rejected: it moved the head ~2 cm toward the hands and hand-to-face samples went 36 -> 232 (HPT).
    static void NeckFix(Member m)
    {
        float[] L;
        if (m.neckB == null || m.headB == null || !NativeLimits.Table.TryGetValue("Neck", out L)) return;
        var hw = m.headB.t.rotation;
        m.neckB.t.localRotation = Limit(m.neckB.t.localRotation, L, 5f);
        m.headB.t.rotation = hw;
    }

    // Leg spacing: SIFAS's hip joints are 13.8 cm apart, the arcade's ~19.7 x scale, and only leg directions are copied, so
    // the feet landed ~6 cm closer than the arcade's (ankles < 6 cm apart in 2.4% of samples vs 0.06% in SIFAS's own dances,
    // review_fable/spine_feet.py). Each leg is bent (knee as a hinge, two-bone IK) so the feet keep their midpoint and height
    // but sit apart horizontally exactly as the arcade's feet do (scaled).
    void LegSpacing(Member m, int i0, int i1, float a)
    {
        if (m.footL == null || m.footR == null || m.upLegL == null || m.upLegR == null || m.legL == null || m.legR == null) return;
        var aL = Vector3.Lerp(m.feet[i0 * 2], m.feet[i1 * 2], a); var aR = Vector3.Lerp(m.feet[i0 * 2 + 1], m.feet[i1 * 2 + 1], a);
        var off = PlaceXZ(aL, 0f) - PlaceXZ(aR, 0f); off.y = 0f;
        Vector3 fL = m.footL.position, fR = m.footR.position, mid = 0.5f * (fL + fR);
        var tL = new Vector3(mid.x + 0.5f * off.x, fL.y, mid.z + 0.5f * off.z);
        var tR = new Vector3(mid.x - 0.5f * off.x, fR.y, mid.z - 0.5f * off.z);
        LegSwing(m.upLegL, m.footL, tL); LegSwing(m.upLegR, m.footR, tR);
    }
    // The feet only move sideways (a few cm), so the whole leg swings at the hip and the knee keeps the arcade's bend. The
    // two-bone IK used before (removed 2026-11-19, was -arclegik 1) also bent the knee for the small change of hip-to-foot
    // distance, and near a straight knee that bend wiggled: all knee flicks of the 7 gate songs (10013: 52 frames of
    // 1.5-2.7 deg added, 0 without leg spacing). The swing changes the foot height by under 1 mm for a 3 cm shift of an 80 cm leg.
    static void LegSwing(Transform up, Transform foot, Vector3 T)
    {
        var fr = foot.rotation; var A = up.position;
        up.rotation = Quaternion.FromToRotation(foot.position - A, T - A) * up.rotation;
        foot.rotation = fr;
    }

    Quaternion Q(Member m, int f, int b)
    {
        int k = (f * m.nb + b) * 4; const float s = 1f / 32767f;
        return new Quaternion(m.q[k] * s, m.q[k + 1] * s, m.q[k + 2] * s, m.q[k + 3] * s);
    }

    static readonly bool twistDiag = Arg("-arctwistdiag") != null;

    static Bone FindBone(Member m, string n) { foreach (var b in m.bones) if (b.t != null && b.name == n) return b; return null; }
    // twist of bone b against the forearm fa, about the forearm axis, compared with both at rest (degrees)
    static float TwistDeg(Bone fa, Bone b, Vector3 axisLocal)
    {
        return TwistQ(fa.t.rotation, fa.rest, b.t.rotation, b.rest, axisLocal);
    }
    // TwistDeg wraps at +-180, and the twist bones take a share of it (RollFix 0.5, ArmRollFix -0.48): a twist passing 180 flipped
    // the roll bone ~180 deg in one frame (full sweep v6: 91430 c103 RightArmRoll 342 deg at 46.03 s; the next largest twist
    // bone step in 118 songs is 6.6). The branch is taken from the arcade's own twist, unwrapped over the song at load
    // (BakeTwist): the live twist is put within 180 deg of it. No state, so a seek lands on the same branch as continuous play
    // (an unwrap against last frame's value, tried first, stayed 360 deg off for the rest of the song after a seek past 180:
    // REVIEW_FABLE2 2).
    static float TwistQ(Quaternion ra, Quaternion aRest, Quaternion rb, Quaternion bRest, Vector3 axisLocal)
    {
        var d = (Quaternion.Inverse(ra) * rb) * Quaternion.Inverse(Quaternion.Inverse(aRest) * bRest);
        return Mathf.DeltaAngle(0f, 2f * Mathf.Atan2(Vector3.Dot(new Vector3(d.x, d.y, d.z), axisLocal), d.w) * Mathf.Rad2Deg);
    }
    static float Branch(float tw, float[] r, int i0, int i1, float a)
    {
        if (r == null) return tw;
        float rf = Mathf.Lerp(r[i0], r[i1], a);
        return tw + 360f * Mathf.Round((rf - tw) / 360f);
    }
    Quaternion ArcWorld(Member m, int i, int b) { var bn = m.bones[b]; return Q(m, i, b) * bn.align * bn.rest; }
    void BakeTwist(Member m)
    {
        for (int s = 0; s < 2; s++)
        {
            var sd = m.side[s]; sd.foreRef = sd.armRef = null;
            int ifa = System.Array.IndexOf(m.bones, sd.fa), ih = System.Array.IndexOf(m.bones, sd.hand);
            int ish = System.Array.IndexOf(m.bones, sd.sh), iar = System.Array.IndexOf(m.bones, sd.arm);
            if (sd.fa != null && sd.hand != null && ifa >= 0 && ih >= 0)
            {
                var ax = (Quaternion.Inverse(sd.fa.t.rotation) * (sd.hand.t.position - sd.fa.t.position)).normalized;
                var r = new float[m.frames]; float prev = 0f;
                for (int i = 0; i < m.frames; i++)
                {
                    float tw = TwistQ(ArcWorld(m, i, ifa), sd.fa.rest, ArcWorld(m, i, ih), sd.hand.rest, ax);
                    prev = r[i] = i == 0 ? tw : prev + Mathf.DeltaAngle(prev, tw);
                }
                sd.foreRef = r;
            }
            if (sd.sh != null && sd.arm != null && sd.fa != null && ish >= 0 && iar >= 0)
            {
                var seg = Quaternion.Inverse(sd.arm.t.rotation) * (sd.fa.t.position - sd.arm.t.position);
                var r = new float[m.frames]; float prev = 0f;
                for (int i = 0; i < m.frames; i++)
                {
                    Quaternion rs = ArcWorld(m, i, ish), ra = ArcWorld(m, i, iar);
                    float tw = TwistQ(rs, sd.sh.rest, ra, sd.arm.rest, (Quaternion.Inverse(rs) * (ra * seg)).normalized);
                    prev = r[i] = i == 0 ? tw : prev + Mathf.DeltaAngle(prev, tw);
                }
                sd.armRef = r;
            }
        }
    }
    // A dance-time jump: a seek back, or more than 0.5 s ahead (a seek or a long pause). Shorter forward steps (a frame hitch)
    // ease by their own dt, which covers the distance the ease would have covered over those frames; snapping on them moved
    // PalmPress up to 15 deg and HandSep up to 6 cm in one frame (REVIEW_FABLE2 11).
    static bool Jump(double dt) { return dt < 0.0 || dt > 0.5; }
    static string TwistInfo(Member m, string S = "Left")
    {
        Bone fa = FindBone(m, S + "ForeArm"), roll = FindBone(m, S + "ForeArmRoll"), hand = FindBone(m, S + "Hand");
        Bone arm = FindBone(m, S + "Arm"), aroll = FindBone(m, S + "ArmRoll");
        if (fa == null || hand == null) return "-";
        var axis = (Quaternion.Inverse(fa.t.rotation) * (hand.t.position - fa.t.position)).normalized;
        string up = "";
        if (arm != null && aroll != null)
        {
            var ua = (Quaternion.Inverse(arm.t.rotation) * (fa.t.position - arm.t.position)).normalized;
            var sh = FindBone(m, S + "Shoulder");
            string armTw = "-";
            if (sh != null) { var sa = (Quaternion.Inverse(sh.t.rotation) * (fa.t.position - arm.t.position)).normalized; armTw = TwistDeg(sh, arm, sa).ToString("F0"); }
            up = string.Format(" | armroll {0:F0} arm-vs-shoulder {1}", TwistDeg(arm, aroll, ua), armTw);
        }
        return string.Format("roll {0:F0} hand {1:F0}{2}", roll != null ? TwistDeg(fa, roll, axis) : float.NaN, TwistDeg(fa, hand, axis), up);
    }

    // SIFAS forearm roll = half the wrist twist (measured on the SIFAS clips: roll/hand = 0.50 every frame). The arcade's own
    // twist bone (armX_05) also takes half, but of its wrist twist against ITS bind pose, which sits ~94 deg away, so copying
    // it twisted the SIFAS forearm skin against the wrist (pinched cuffs). Recompute it from the retargeted hand instead.
    static void RollFix(Member m, int s, int i0, int i1, float a)
    {
        var sd = m.side[s]; Bone fa = sd.fa, roll = sd.froll, hand = sd.hand;
        if (fa == null || roll == null || hand == null) return;
        var axis = (Quaternion.Inverse(fa.t.rotation) * (hand.t.position - fa.t.position)).normalized;
        float tw = Branch(TwistDeg(fa, hand, axis), sd.foreRef, i0, i1, a);
        roll.t.rotation = fa.t.rotation * Quaternion.AngleAxis(0.5f * tw, axis) * (Quaternion.Inverse(fa.rest) * roll.rest);
    }

    // B1: arcade arm proportions. The retarget copies world directions, so with the SIFAS upper arm 12 %
    // shorter and clavicle 10 % longer the wrist lands 4-6 cm off (fist through the chin, hands into the hips;
    // notes/arcade_test/options_review.md). Each arm segment (Shoulder->Arm, Arm->ForeArm, ForeArm->Hand) is set to the arcade
    // bind length x the member's hips ratio by scaling the local offsets on the path (and the twist bones beside it).
    static void ArmFit(Member m)
    {
        if (m.armLen == null) return;
        string[] chain = { "Shoulder", "Arm", "ForeArm", "Hand" };
        var log = new List<string>();
        for (int s = 0; s < 2; s++)
        {
            string S = s == 0 ? "Left" : "Right";
            for (int k = 0; k < 3; k++)
            {
                Transform a = FindUnder(m.hips, S + chain[k]), b = FindUnder(m.hips, S + chain[k + 1]);
                if (a == null || b == null || !b.IsChildOf(a)) { log.Add(S + chain[k] + ":-"); continue; }
                float cur = Vector3.Distance(a.position, b.position), want = m.armLen[s * 3 + k] * m.scale;
                if (cur < 1e-4f || want < 1e-4f) continue;
                float ratio = want / cur;
                var moved = new HashSet<Transform>();
                for (var t = b; t != a; t = t.parent) moved.Add(t);
                foreach (Transform c in a) if (c.name.Contains("Roll")) moved.Add(c);
                foreach (var t in moved) { var p = t.localPosition * ratio; t.localPosition = p; m.stretch.Add(new KeyValuePair<Transform, Vector3>(t, p)); }
                log.Add(string.Format("{0}{1} {2:F3}->{3:F3}", S, chain[k + 1], cur, want));
            }
        }
        Debug.Log("[ARC] member " + m.slot + " arm fit: " + string.Join(", ", log.ToArray()));
    }

    // B2: contact transfer. Near the head, chest, hips or the other hand, the arcade wrist's offset from that
    // anchor (world space, scaled) is put on the same SIFAS anchor; a two-bone IK on Arm/ForeArm reaches it, the hand keeps
    // its world rotation. Weights fade with the ARCADE distance, so far from any anchor nothing changes.
    static readonly float[] ancNear = { 0.20f, 0.15f, 0.20f, 0.10f }, ancFar = { 0.40f, 0.30f, 0.35f, 0.25f };   // head, chest, hips, other hand (arcade m)
    static Vector3 Lp(Vector3[] v, int i0, int i1, float a, int n, int k) { return Vector3.Lerp(v[i0 * n + k], v[i1 * n + k], a); }
    static Vector3 Target(Member m, Vector3 sW, Vector3 aW, Vector3[] sA, Vector3[] aA, out float wsum)
    {
        var sum = Vector3.zero; wsum = 0f;
        for (int k = 0; k < sA.Length; k++)
        {
            var off = aW - aA[k];
            float w = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(ancNear[k], ancFar[k], off.magnitude));
            if (w <= 0f) continue;
            sum += w * (sA[k] + off * m.scale - sW); wsum += w;
        }
        if (wsum <= 0f) return sW;
        return sW + Vector3.ClampMagnitude(sum / Mathf.Max(1f, wsum), 0.15f);
    }
    // largest Target weight of the body anchors (head, chest, hips) for an arcade wrist: BackSep leaves a hand above 0.5 alone
    static float BodyW(Vector3 aW, Vector3[] aA)
    {
        float w = 0f;
        for (int k = 0; k < 3; k++) w = Mathf.Max(w, 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(ancNear[k], ancFar[k], (aW - aA[k]).magnitude)));
        return w;
    }
    static readonly float ikDamp =Mathf.Max(1e-3f, FArg("-arcikdamp", 0.12f));   // m per rad of joint turn
    // hinge: +1 = elbow (SIFAS forearms bend toward local +y, 0..152 deg), -1 = knee (SIFAS shins bend toward local -y, 0..151)
    // vm (arcade outfit, Contact's virtual arm): the arm solved is the DRAWN one, rooted at vm.vRoot[vs] with the upper arm /
    // forearm vm.outU / outL in the SIFAS Arm / ForeArm frames (OutfitArms). The SIFAS bones are turned exactly as for their
    // own arm (the outfit copies their rotations), so the drawn wrist goes where the SIFAS one would have.
    static void TwoBone(Transform up, Transform lo, Transform hand, Transform roll, Vector3 T, float hinge = 1f, Member vm = null, int vs = 0)
    {
        var hr = hand.rotation;
        Vector3 A = vm != null ? vm.vRoot[vs] : up.position, B = vm != null ? A + up.rotation * vm.outU[vs] : lo.position, C = vm != null ? B + lo.rotation * vm.outL[vs] : hand.position;
        float l1 = (B - A).magnitude, l2 = (C - B).magnitude;
        if (l1 < 1e-4f || l2 < 1e-4f) return;
        // Bend only about the elbow's (knee's) own hinge (local y of the forearm / shin: SIFAS's own dances bend it 0..152
        // deg, never past straight). Bending in the plane the arm happened to be in folded the elbow backwards by up to 45 deg whenever the
        // arcade elbow sat a few degrees past straight (Bokutachi Rin 40.1 s; measure/work/elbow.py). The bend change is solved
        // on the shoulder-to-wrist distance (damped, below), between straight (or the arcade's own bend if it is already past
        // straight) and 150 deg.
        var w = lo.rotation * (hinge * Vector3.up);
        float bend0 = hinge * TwistSwing(lo.localRotation).y;
        // Straighten by at most half the arcade's own bend: a joint pushed fully straight stays there while the arcade's bend
        // keeps changing (song 10005: 36 elbow steps > 10 deg under the arcade's left after the eased reach above). Keeping
        // half its bend, the elbow still follows every arcade move at half size or more.
        // The 150 deg cap only stops the IK from bending further: an arcade bend already past it is kept, not forced back
        // (10003 c7 right 28.6 s: arcade 165 deg, the cap straightened it 15 deg for a 3 cm target and put the wrist 6 cm off).
        float thMin = bend0 > 0f ? -0.5f * bend0 : 0f, thMax = Mathf.Max(0f, 150f - bend0);
        // Damped least squares. A near-straight joint gains almost no reach from bending, so an exact solve (the bisection used
        // before, removed 2026-11-19) swung the elbow 5-20 deg for a 1 mm correction, in and out as the contact weight faded
        // (10013 c7 43.05 s: 0.09 cm -> 5.7 deg; 116.3 s, elbow 10 deg past straight: 0.02 cm -> 20 deg, landing on the far
        // solution). Here each step bends only as far as bending pays and the wrist is left a few mm short instead. The wrist
        // moves on a circle about the hinge: |A - wrist(x)|^2 = K - 2 (p + R cos(x - phi)), so f and its slope are exact. Fixed
        // 6 steps from x = 0: smooth in every input, no switch. Measured in Python on the pre-IK pose (measure/work/ik_sim.py,
        // 10013, all members): elbow flicks 328 -> 79, upper-arm 107 -> 4, wrist > 1 cm off its target 7 -> 9 frames.
        var wn = w.normalized; Vector3 u = A - B, v = C - B, vpar = wn * Vector3.Dot(v, wn), vperp = v - vpar;
        float K = u.sqrMagnitude + v.sqrMagnitude, p = Vector3.Dot(u, vpar), ca = Vector3.Dot(u, vperp), cb = Vector3.Dot(u, Vector3.Cross(wn, vperp));
        float R = Mathf.Sqrt(ca * ca + cb * cb), phi = Mathf.Atan2(cb, ca), want = (T - A).magnitude, lam2 = ikDamp * ikDamp, x = 0f;
        for (int it = 0; it < 6; it++)
        {
            float dd = Mathf.Sqrt(Mathf.Max(K - 2f * (p + R * Mathf.Cos(x - phi)), 1e-12f));
            float f = dd - want, g = R * Mathf.Sin(x - phi) / dd;
            x -= g * f / (g * g + lam2);
        }
        float th = Mathf.Clamp(x * Mathf.Rad2Deg, thMin, thMax);
        if (Mathf.Abs(th) > 1e-3f) lo.rotation = Quaternion.AngleAxis(th, w) * lo.rotation;
        var Cn = vm != null ? A + up.rotation * vm.outU[vs] + lo.rotation * vm.outL[vs] : hand.position;
        var q = Quaternion.FromToRotation(Cn - A, T - A);
        // a hand close to its own shoulder can ask for a huge swing (near 180 deg the axis is arbitrary): cap it at 45 deg
        float sw = Quaternion.Angle(Quaternion.identity, q);
        if (sw > 45f) q = Quaternion.Slerp(Quaternion.identity, q, 45f / sw);
        up.rotation = q * up.rotation;
        if (roll != null && !roll.IsChildOf(up)) roll.rotation = q * roll.rotation;
        hand.rotation = hr;
    }
    // Contact's arm solve for side s: the drawn arm under an arcade outfit (virtual, this frame), else the SIFAS arm
    static void ArmTo(Member m, int s, Vector3 T)
    {
        var vm = m.vFrame == Time.frameCount ? m : null;
        if (s == 0) TwoBone(m.armL, m.foreL, m.handL, m.rollL, T, 1f, vm, 0); else TwoBone(m.armR, m.foreR, m.handR, m.rollR, T, 1f, vm, 1);
    }
    // Arm, ForeArm, Hand, ArmRoll (L, R): the preIk order; made once (the transforms are set in Load0 only)
    static Transform[] ArmT(Member m) { return m.cT ?? (m.cT = new[] { m.armL, m.foreL, m.handL, m.rollL, m.armR, m.foreR, m.handR, m.rollR }); }
    // the wrist Contact moves for side s: the drawn one under an arcade outfit, else the SIFAS one
    static Vector3 WristOf(Member m, int s) { return m.vFrame == Time.frameCount ? DrawnHand(m, s) : (s == 0 ? m.handL : m.handR).position; }
    void Contact(Member m, int i0, int i1, float a, double t)
    {
        m.preOk = false;
        if (m.head == null || m.armL == null || m.armR == null || m.foreL == null || m.foreR == null || m.handL == null || m.handR == null) return;
        Vector3 aL = Lp(m.anc, i0, i1, a, 5, 3), aR = Lp(m.anc, i0, i1, a, 5, 4);
        var aA = m.cA;   // the member's scratch arrays (no allocation per member per frame); Target / BodyW only read them
        aA[0] = Lp(m.anc, i0, i1, a, 5, 0); aA[1] = (Lp(m.anc, i0, i1, a, 5, 1) + Lp(m.anc, i0, i1, a, 5, 2)) * 0.5f; aA[2] = Vector3.Lerp(m.hipsPos[i0], m.hipsPos[i1], a); aA[3] = (aL + aR) * 0.5f;
        // Under an arcade outfit the body that is drawn is the outfit's, and its spine and clavicles are the arcade's own pose
        // (ArcHd.ArcK) on the SIFAS hips at the member's scale, so its head, arm roots and hips are the arcade's anchors scaled
        // about the hips, this frame, exactly (ArcHd -arcdumprig diag: arm roots 0.00 cm). Before, the head anchor was the
        // outfit's head (ArcHd moves the SIFAS Head bone onto it) and the chest SIFAS's, two bodies ~4-5 cm apart about the
        // arcade's hand offsets (outfit 10003 c5 83.8 s: chest 3.0 cm off), and with the outfit spine copying SpineSpread its
        // hips sat up to 6.4 cm off the other two (c6 25.77 s). Now every body target is the same point, and the arm solved
        // is the drawn one (virtual arm, OutfitArms): the SIFAS arm under it is hidden, 1.4 cm (median) from the drawn wrist.
        // physwork/round3/outfit_mesh_chest.md.
        if (m.outFrame >= Time.frameCount - 1)
        {
            Vector3 hp = m.hips.position, ah = aA[2];
            m.vRoot[0] = hp + (Lp(m.anc, i0, i1, a, 5, 1) - ah) * m.scale; m.vRoot[1] = hp + (Lp(m.anc, i0, i1, a, 5, 2) - ah) * m.scale;
            m.vFrame = Time.frameCount;
        }
        bool drawn = m.vFrame == Time.frameCount;
        Vector3 sL = WristOf(m, 0), sR = WristOf(m, 1);
        // chest anchor = midpoint of the arm roots where the arcade clavicle would put them (ArmKeep), so the lowered SIFAS
        // shoulders do not drag hand-to-chest contacts 1-3.5 cm down (review_fable/wrist_roll.py)
        var sA = m.cS;
        if (drawn) { sA[0] = m.hips.position + (aA[0] - aA[2]) * m.scale; sA[1] = (m.vRoot[0] + m.vRoot[1]) * 0.5f; }
        else { sA[0] = m.head.position; sA[1] = (m.armL.position + m.armR.position + m.armDropL + m.armDropR) * 0.5f; }
        sA[2] = m.hips.position; sA[3] = (sL + sR) * 0.5f;
        float wl, wr;
        var tL = Target(m, sL, aL, sA, aA, out wl); var tR = Target(m, sR, aR, sA, aA, out wr);
        m.bodyW[0] = BodyW(aL, aA); m.bodyW[1] = BodyW(aR, aA);
        var tr = ArmT(m);
        for (int k = 0; k < 8; k++) m.preIk[k] = tr[k] != null ? tr[k].localRotation : Quaternion.identity;
        m.ctL = tL; m.ctR = tR; m.preOk = true;
        m.csL = sL; m.csR = sR; m.cwL = wl; m.cwR = wr;
    }
    // Contact, second half: the arm solves, after ContactPair has seen every member's targets
    void ContactApply(Member m, double t, float pwL, float pwR)
    {
        Vector3 tL = m.ctL, tR = m.ctR, sL = m.csL, sR = m.csR; float wl = m.cwL, wr = m.cwR;
        if (wl > 0f || pwL > 0f) ArmTo(m, 0, tL);
        if (wr > 0f || pwR > 0f) ArmTo(m, 1, tR);
        if (diag && t >= m.contactNext)
        {
            m.contactNext = t + 0.5;
            Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[ARCIK] t={0:F2} m{1} L w={2:F2} pair={8:F2} move={3:F3} miss={4:F3} | R w={5:F2} pair={9:F2} move={6:F3} miss={7:F3}",
                t, m.slot, wl, (tL - sL).magnitude, (WristOf(m, 0) - tL).magnitude, wr, (tR - sR).magnitude, (WristOf(m, 1) - tR).magnitude, pwL, pwR));
        }
    }
    // CUSTOM (12-14, notes/reports_1214/height.md): a hand touching another girl's hand (two-girl heart, 90600 120-123 s).
    // Contact moves each wrist by the offset of the SIFAS body from the arcade's (head / chest / hips / own other hand), and two
    // girls' bodies are off by different amounts (Hanayo's heart wrist 23 cm from her head, weight 0.92: moved 2.8 cm up;
    // Kotori's 34 cm, weight 0.20: 0.5 cm), so hands that touch in the arcade came 2.1 cm apart. Where the ARCADE hands touch,
    // the two wrists take the mean of their two Contact moves, so they keep the arcade's offset from each other (arcade
    // outfits move neither: nothing changes there). Touch = the arcade's own finger surfaces: the joints rebuilt as SurfGap does
    // (arcKnuckle x Hand bind length, then the v5 bind dir x length per segment, on this frame's arcade deltas), on the arcade
    // wrist anchors in arcade metres, centre-line distance of the 15 x 15 finger segments minus both arcRad radii. Weight 1 at a
    // gap <= 0, fading to 0 at pairFade: over all 106 multi-girl songs (notes/reports_1214/height_tools/gap_dist.py, 205,779
    // cross-girl hand samples) the gap is bimodal, touches peak at -0.75 cm and their density meets the background at the
    // histogram's minimum, +0.50..+0.75 cm; the fade ends at its low edge, 0.5 cm. -arcpair 0: off (A/B).
    static readonly bool pairOn = FArg("-arcpair", 1f) > 0f;
    static readonly float pairFade = 0.005f, pairReach = 0.35f;   // reach: wrists farther apart than two hands + fingers (2 x 15.5 cm) + radii cannot touch
    readonly List<Vector3> pairD = new List<Vector3>(); readonly List<float> pairW = new List<float>();
    static bool PairJoints(Member m, int s)
    {
        if (m.pairB == null)
        {
            m.pairB = new int[2 * 16]; m.pairOk = true;
            for (int ss = 0; ss < 2; ss++)
                for (int j = 0; j < 16; j++)
                {
                    string n = j == 0 ? sides[ss] + "Hand" : sides[ss] + "Hand" + fingers[(j - 1) / 3] + ((j - 1) % 3 + 1);
                    int b = System.Array.FindIndex(m.bones, x => x.name == n);
                    m.pairB[ss * 16 + j] = b;
                    if (b < 0 || m.bones[b].t == null || m.bones[b].len <= 0f) m.pairOk = false;   // before v5 / a bone the SIFAS model lacks: no touch test
                }
        }
        if (!m.pairOk) return false;
        var hb = m.bones[m.pairB[s * 16]]; var w = Lp(m.anc, m.ci0, m.ci1, m.ca, 5, 3 + s);
        for (int f = 0; f < 5; f++)
        {
            var k = arcKnuckle[f]; if (s == 1) k.x = -k.x;
            var v = hb.cur * (hb.len * k); int i = (s * 5 + f) * 4; m.pairJ[i] = w + v;
            for (int j = 1; j <= 3; j++) { var b = m.bones[m.pairB[s * 16 + 1 + f * 3 + j - 1]]; v += b.len * (b.cur * b.dir); m.pairJ[i + j] = w + v; }
        }
        return true;
    }
    // arcade finger surface gap (m) between hand s of m and hand q of o (this frame's PairJoints)
    static float PairGap(Member m, int s, Member o, int q)
    {
        float best = float.MaxValue;
        for (int f = 0; f < 5; f++) for (int j = 0; j < 3; j++)
        {
            int ia = (s * 5 + f) * 4 + j; float ra = arcRad[f * 3 + j] / 100f;
            for (int g = 0; g < 5; g++) for (int k = 0; k < 3; k++)
            {
                int ib = (q * 5 + g) * 4 + k;
                best = Mathf.Min(best, SegSeg(m.pairJ[ia], m.pairJ[ia + 1], o.pairJ[ib], o.pairJ[ib + 1]) - ra - arcRad[g * 3 + k] / 100f);
            }
        }
        return best;
    }
    void ContactPair()
    {
        int n = members.Count; pairD.Clear(); pairW.Clear();
        for (int i = 0; i < 2 * n; i++) { pairD.Add(Vector3.zero); pairW.Add(0f); }
        if (!pairOn) return;
        foreach (var m in members) { m.pairJOk[0] = m.pairJOk[1] = false; }
        for (int i = 0; i < n; i++)
        {
            var m = members[i]; if (m.anc == null || !m.preOk) continue;
            for (int j = i + 1; j < n; j++)
            {
                var o = members[j]; if (o.anc == null || !o.preOk) continue;
                for (int s = 0; s < 2; s++) for (int q = 0; q < 2; q++)
                {
                    Vector3 am = Lp(m.anc, m.ci0, m.ci1, m.ca, 5, 3 + s), ao = Lp(o.anc, o.ci0, o.ci1, o.ca, 5, 3 + q);
                    if ((am - ao).sqrMagnitude > pairReach * pairReach) continue;
                    if (!m.pairJOk[s]) { if (!PairJoints(m, s)) continue; m.pairJOk[s] = true; }
                    if (!o.pairJOk[q]) { if (!PairJoints(o, q)) continue; o.pairJOk[q] = true; }
                    float w = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0f, pairFade, PairGap(m, s, o, q)));
                    if (w <= 0f) continue;
                    Vector3 cm = s == 0 ? m.ctL - m.csL : m.ctR - m.csR, co = q == 0 ? o.ctL - o.csL : o.ctR - o.csR;
                    pairD[2 * i + s] += w * (co - cm); pairW[2 * i + s] += w;
                    pairD[2 * j + q] += w * (cm - co); pairW[2 * j + q] += w;
                }
            }
        }
        for (int i = 0; i < n; i++)
        {
            var m = members[i];
            for (int s = 0; s < 2; s++)
            {
                float w = pairW[2 * i + s]; if (w <= 0f) continue;
                var d = pairD[2 * i + s] * (0.5f / Mathf.Max(1f, w));
                if (s == 0) m.ctL += d; else m.ctR += d;
            }
        }
    }

    // -arcfingerdiag: fingertip depth against the palm plane (Hand, Index1, Pinky1; + = palm side, cm) and the thumb tip's
    // nearest distance to the index finger (cm), for the SIFAS clip pose and the arcade retarget of the same frame
    static readonly bool fingerDiag = Arg("-arcfingerdiag") != null;
    static readonly string[] fingers = { "Thumb", "Index", "Middle", "Ring", "Pinky" };
    // member roots hidden as "not in this song" (borrowed stage): ArcHd.AttachOutfits must not dress them, or her arcade
    // outfit stands on stage without a head (91540, a Mari solo: Ruby's saved outfit, user 2026-11-21)
    internal static readonly HashSet<Transform> HiddenSlots = new HashSet<Transform>();
    static readonly Dictionary<Transform, Dictionary<string, Transform>> fcache = new Dictionary<Transform, Dictionary<string, Transform>>();
    static Transform FT(Member m, string n)
    {
        Dictionary<string, Transform> d; if (!fcache.TryGetValue(m.hips, out d)) fcache[m.hips] = d = new Dictionary<string, Transform>();
        Transform t; if (!d.TryGetValue(n, out t)) d[n] = t = FindUnder(m.hips, n);
        return t;
    }
    static float SegDist(Vector3 p, Vector3 a, Vector3 b) { var ab = b - a; float k = Mathf.Clamp01(Vector3.Dot(p - a, ab) / Mathf.Max(1e-8f, ab.sqrMagnitude)); return Vector3.Distance(p, a + ab * k); }
    static string FingerInfo(Member m, string S)
    {
        Transform h = FT(m, S + "Hand"), i1 = FT(m, S + "HandIndex1"), p1 = FT(m, S + "HandPinky1");
        if (h == null || i1 == null || p1 == null) return "-";
        var n = Vector3.Cross(i1.position - h.position, p1.position - h.position).normalized; if (S == "Right") n = -n;
        var sb = new System.Text.StringBuilder();
        foreach (var fg in fingers)
        {
            var tip = FT(m, S + "Hand" + fg + "4") ?? FT(m, S + "Hand" + fg + "3");
            sb.Append(fg[0]).Append(tip != null ? (100f * Vector3.Dot(tip.position - h.position, n)).ToString("F1") : "-").Append(' ');
        }
        Transform t3 = FT(m, S + "HandThumb3"), t4 = FT(m, S + "HandThumb4");
        float best = float.MaxValue;
        for (int k = 1; k <= 3; k++)
        {
            Transform a = FT(m, S + "HandIndex" + k), b = FT(m, S + "HandIndex" + (k + 1));
            if (a == null || b == null) continue;
            foreach (var p in new[] { t3, t4 }) if (p != null) best = Mathf.Min(best, SegDist(p.position, a.position, b.position));
        }
        sb.Append("thumb-index ").Append(best < 1e5f ? (100f * best).ToString("F1") : "-");
        // nearest tip/last knuckle of index..pinky to the own palm triangle (cm)
        float self = float.MaxValue;
        foreach (var fg in fingers)
        {
            if (fg == "Thumb") continue;
            for (int k = 3; k <= 4; k++) { var j = FT(m, S + "Hand" + fg + k); if (j != null) self = Mathf.Min(self, Vector3.Distance(j.position, TriClosest(j.position, h.position, i1.position, p1.position))); }
        }
        sb.Append(" selfpalm ").Append(self < 1e5f ? (100f * self).ToString("F1") : "-");
        if (S == "Right") sb.Append(" palms ").Append((100f * PalmGap(m)).ToString("F1")).Append(" xhand ").Append((100f * Mathf.Min(CrossHand(m, "Left", "Right"), CrossHand(m, "Right", "Left"))).ToString("F1"));
        return sb.ToString();
    }
    // distance between the two palm centres (midpoint of Hand and Middle1), metres
    static Vector3 Palm(Member m, string S) { Transform h = FT(m, S + "Hand"), mid = FT(m, S + "HandMiddle1"); return h == null ? Vector3.zero : mid == null ? h.position : (h.position + mid.position) * 0.5f; }
    static Vector3 Palm(Member m, int s) { var d = m.side[s]; return d.h == null ? Vector3.zero : d.m1 == null ? d.h.position : (d.h.position + d.m1.position) * 0.5f; }
    static float PalmGap(Member m) { return Vector3.Distance(Palm(m, "Left"), Palm(m, "Right")); }
    // nearest finger joint (knuckles 2..4 of every finger) of hand A to the palm triangle (Hand, Index1, Pinky1) of hand B, metres
    static float CrossHand(Member m, string A, string Bs)
    {
        Transform h = FT(m, Bs + "Hand"), i1 = FT(m, Bs + "HandIndex1"), p1 = FT(m, Bs + "HandPinky1");
        if (h == null || i1 == null || p1 == null) return float.MaxValue;
        float best = float.MaxValue;
        foreach (var fg in fingers)
            for (int k = 2; k <= 4; k++)
            {
                var j = FT(m, A + "Hand" + fg + k); if (j == null) continue;
                best = Mathf.Min(best, Vector3.Distance(j.position, TriClosest(j.position, h.position, i1.position, p1.position)));
            }
        return best;
    }

    static void HandSnap(Side sd, Vector3[] P, int o, out Quaternion pr)
    {
        P[o] = sd.h.position; P[o + 1] = sd.i1.position; P[o + 2] = sd.p1.position;
        for (int f = 0; f < 5; f++)
        {
            for (int k = 1; k <= 4; k++)
            {
                var t = sd.fj[f, k];
                P[o + HJ(f, k)] = sd.has[f, k] ? t.position : k > 1 ? P[o + HJ(f, k - 1)] : P[o];
            }
            P[o + HA(f)] = sd.has[f, 1] && sd.hinge[f] != Vector3.zero ? sd.fj[f, 1].rotation * sd.hinge[f] : Vector3.zero;
        }
        P[o + HT] = sd.has[0, 2] && sd.thumbHinge != Vector3.zero ? sd.fj[0, 2].rotation * sd.thumbHinge : Vector3.zero;
        var t1 = sd.fj[0, 1];
        pr = sd.has[0, 1] && t1.parent != null ? t1.parent.rotation : Quaternion.identity;
    }
    // HandSnap for every arcade frame without Transforms (BakeHands, worker thread): the two hand subtrees copied once
    // (parents first: local position / rotation / scale, the fixed world pose of each hand's parent), the baked bones' world
    // rotation set as pose() sets it (Q x align x rest), positions composed parent to child. Built on the main thread.
    sealed class HandFk
    {
        Member m; int n; int[] par, drv, rootOf, ord; Vector3[] lp, ls; Quaternion[] lr, ar;
        Vector3[] rpos, rsc; Quaternion[] rrot;
        readonly int[,] sref = new int[2, 3]; readonly int[,,] fref = new int[2, 5, 5]; readonly int[] tpar = new int[2];
        public static HandFk Build(ArcDance d, Member m, int[] hb, System.Action<int> pose)
        {
            if (m.frames < 1) return null;
            var nodes = new List<Transform>(); var roots = new List<Transform>();
            foreach (var h in new[] { m.handL, m.handR }) { if (h == null) return null; roots.Add(h); nodes.AddRange(h.GetComponentsInChildren<Transform>(true)); }
            var idx = new Dictionary<Transform, int>(); for (int i = 0; i < nodes.Count; i++) if (!idx.ContainsKey(nodes[i])) idx[nodes[i]] = i;
            if (idx.Count != nodes.Count) return null;   // the two hands overlap: not a hand rig this copies
            var k = new HandFk { m = m, n = nodes.Count, par = new int[nodes.Count], drv = new int[nodes.Count], rootOf = new int[nodes.Count],
                lp = new Vector3[nodes.Count], ls = new Vector3[nodes.Count], lr = new Quaternion[nodes.Count], ar = new Quaternion[nodes.Count],
                rpos = new Vector3[2], rsc = new Vector3[2], rrot = new Quaternion[2] };
            for (int r = 0; r < 2; r++)
            {
                var p = roots[r].parent;
                k.rpos[r] = p != null ? p.position : Vector3.zero; k.rrot[r] = p != null ? p.rotation : Quaternion.identity; k.rsc[r] = p != null ? p.lossyScale : Vector3.one;
            }
            var drvOf = new Dictionary<Transform, int>(); foreach (int b in hb) drvOf[m.bones[b].t] = b;
            int split = nodes.IndexOf(roots[1]);   // the right hand's subtree starts here
            for (int i = 0; i < nodes.Count; i++)
            {
                var t = nodes[i]; int pi, b;
                k.par[i] = t.parent != null && idx.TryGetValue(t.parent, out pi) && pi < i ? pi : -1;
                k.rootOf[i] = i >= split ? 1 : 0;
                if (k.par[i] < 0 && t != roots[0] && t != roots[1]) return null;
                k.lp[i] = t.localPosition; k.ls[i] = t.localScale; k.lr[i] = t.localRotation;
                k.drv[i] = drvOf.TryGetValue(t, out b) ? b : -1;
                if (k.drv[i] >= 0) k.ar[i] = m.bones[b].align * m.bones[b].rest;
            }
            System.Func<Transform, int> at = t => { int i; return t != null && idx.TryGetValue(t, out i) ? i : -1; };
            for (int s = 0; s < 2; s++)
            {
                var sd = m.side[s]; if (!sd.palmOk) continue;
                k.sref[s, 0] = at(sd.h); k.sref[s, 1] = at(sd.i1); k.sref[s, 2] = at(sd.p1);
                if (k.sref[s, 0] < 0 || k.sref[s, 1] < 0 || k.sref[s, 2] < 0) return null;
                for (int f = 0; f < 5; f++) for (int j = 1; j <= 4; j++) { k.fref[s, f, j] = sd.has[f, j] ? at(sd.fj[f, j]) : -1; if (sd.has[f, j] && k.fref[s, f, j] < 0) return null; }
                k.tpar[s] = sd.has[0, 1] && sd.fj[0, 1].parent != null ? at(sd.fj[0, 1].parent) : -2;   // -2: no parent (identity, as HandSnap)
                if (k.tpar[s] == -1) return null;
            }
            // only the snapped transforms and their ancestors are composed per frame (the subtrees also hold outfit parts)
            var need = new bool[k.n];
            System.Action<int> mark = i => { for (; i >= 0 && !need[i]; i = k.par[i]) need[i] = true; };
            for (int s = 0; s < 2; s++)
            {
                if (!m.side[s].palmOk) continue;
                for (int j = 0; j < 3; j++) mark(k.sref[s, j]);
                for (int f = 0; f < 5; f++) for (int j = 1; j <= 4; j++) if (k.fref[s, f, j] >= 0) mark(k.fref[s, f, j]);
                if (k.tpar[s] >= 0) mark(k.tpar[s]);
            }
            k.ord = Enumerable.Range(0, k.n).Where(i => need[i]).ToArray();
            // check: the last frame both ways (pose() leaves the hands there, as the main-thread loop did)
            int L = m.frames - 1; pose(L);
            var P0 = new Vector3[HP]; var P1 = new Vector3[HP]; Quaternion r0, r1; float worst = 0f;
            var wp = new Vector3[k.n]; var wr = new Quaternion[k.n]; var wsc = new Vector3[k.n];
            k.Frame(L, wp, wr, wsc);
            for (int s = 0; s < 2; s++)
            {
                if (!m.side[s].palmOk) continue;
                HandSnap(m.side[s], P0, 0, out r0); k.Snap(s, wp, wr, P1, 0, out r1);
                for (int i = 0; i < HP; i++) worst = Mathf.Max(worst, (P0[i] - P1[i]).magnitude);
                worst = Mathf.Max(worst, Quaternion.Angle(r0, r1) * 1e-3f);
            }
            if (worst > 1e-4f) { Debug.LogWarning("[ARC] member " + m.slot + ": hand copy off by " + worst + " on the check frame, hands posed on the main thread"); return null; }
            Debug.Log("[ARC] member " + m.slot + ": hand poses on the worker thread (" + k.ord.Length + " of " + k.n + " hand transforms, check frame within " + worst.ToString("0.0e0") + ")");
            return k;
        }
        void Frame(int f, Vector3[] wp, Quaternion[] wr, Vector3[] wsc)
        {
            const float s = 1f / 32767f;
            foreach (int i in ord)
            {
                int p = par[i]; Vector3 pp, psc; Quaternion pr;
                if (p < 0) { pp = rpos[rootOf[i]]; pr = rrot[rootOf[i]]; psc = rsc[rootOf[i]]; } else { pp = wp[p]; pr = wr[p]; psc = wsc[p]; }
                if (drv[i] >= 0) { int q = (f * m.nb + drv[i]) * 4; wr[i] = Quaternion.Normalize(new Quaternion(m.q[q] * s, m.q[q + 1] * s, m.q[q + 2] * s, m.q[q + 3] * s) * ar[i]); }   // the rotation setter normalizes too
                else wr[i] = pr * lr[i];
                wp[i] = pp + pr * Vector3.Scale(psc, lp[i]);
                wsc[i] = Vector3.Scale(psc, ls[i]);
            }
        }
        void Snap(int s, Vector3[] wp, Quaternion[] wr, Vector3[] P, int o, out Quaternion pr)
        {
            var sd = m.side[s];
            P[o] = wp[sref[s, 0]]; P[o + 1] = wp[sref[s, 1]]; P[o + 2] = wp[sref[s, 2]];
            for (int f = 0; f < 5; f++)
            {
                for (int k = 1; k <= 4; k++) P[o + HJ(f, k)] = sd.has[f, k] ? wp[fref[s, f, k]] : k > 1 ? P[o + HJ(f, k - 1)] : P[o];
                P[o + HA(f)] = sd.has[f, 1] && sd.hinge[f] != Vector3.zero ? wr[fref[s, f, 1]] * sd.hinge[f] : Vector3.zero;
            }
            P[o + HT] = sd.has[0, 2] && sd.thumbHinge != Vector3.zero ? wr[fref[s, 0, 2]] * sd.thumbHinge : Vector3.zero;
            pr = tpar[s] >= 0 ? wr[tpar[s]] : Quaternion.identity;
        }
        public void Run(Vector3[][] PS, Quaternion[][] PR, Quaternion[][] PT, int F)   // worker thread; PT: Thumb1 world rotation (ThumbAimRaw)
        {
            var wp = new Vector3[n]; var wr = new Quaternion[n]; var wsc = new Vector3[n];
            for (int i = 0; i < F; i++)
            {
                Frame(i, wp, wr, wsc);
                for (int s = 0; s < 2; s++) if (PS[s] != null) { Snap(s, wp, wr, PS[s], i * HP, out PR[s][i]); PT[s][i] = m.side[s].has[0, 1] ? wr[fref[s, 0, 1]] : Quaternion.identity; }
            }
        }
    }
    static void ThumbClear(Member m, int s, int i0, int i1, float fa)
    {
        // baked only (BakeHands): the smoothed turn vector; no state. No bake = no thumb layer (the live eased search used
        // before, removed 2026-11-19, was what made the thumb twitch: thumb_jitter.py, bone_trace.py)
        var sd = m.side[s];
        if (sd.thumbX == null) return;
        if (sd.thumbA != null && sd.has[0, 1] && sd.has[0, 2] && sd.has[0, 3])
        {   // the baked aim first (ThumbAimRaw / ThumbAimApply), as the bake placed the thumb before its clearance search
            var tr = sd.fj[0, 1].parent; var apr = tr != null ? tr.rotation : Quaternion.identity;
            int o0 = i0 * 6, o1 = i1 * 6; var A = sd.thumbA;
            var v1 = Vector3.Lerp(new Vector3(A[o0], A[o0 + 1], A[o0 + 2]), new Vector3(A[o1], A[o1 + 1], A[o1 + 2]), fa);
            var l2 = Vector3.Lerp(new Vector3(A[o0 + 3], A[o0 + 4], A[o0 + 5]), new Vector3(A[o1 + 3], A[o1 + 4], A[o1 + 5]), fa);
            Quaternion r1 = sd.fj[0, 1].rotation, r2 = sd.fj[0, 2].rotation;   // Thumb3 follows Thumb2 (keeps the arcade local rotation)
            sd.fj[0, 1].rotation = AimQ(apr * v1) * r1;
            sd.fj[0, 2].rotation = sd.fj[0, 1].rotation * AimQ(l2) * Quaternion.Inverse(r1) * r2;   // l2: a turn in Thumb1's own space
        }
        float x = Mathf.Lerp(sd.thumbX[i0], sd.thumbX[i1], fa), y = Mathf.Lerp(sd.thumbY[i0], sd.thumbY[i1], fa);
        if (sd.thumbZ != null)
        {   // -arcthumbaxis: the turn baked as a rotation vector in the hand (Thumb1's parent), axis independent of this frame's thumb
            var tv = new Vector3(x, y, Mathf.Lerp(sd.thumbZ[i0], sd.thumbZ[i1], fa)); float ta = tv.magnitude;
            if (ta >= 1e-3f && sd.has[0, 1])
            {
                var tp = sd.fj[0, 1].parent; var tpr = tp != null ? tp.rotation : Quaternion.identity; var tax = tpr * (tv / ta);
                sd.fj[0, 1].rotation = Quaternion.AngleAxis(ta, tax) * sd.fj[0, 1].rotation;
            }
        }
        else
        {
            float amt = Mathf.Sqrt(x * x + y * y);
            if (amt < 1e-3f) return;
            Quaternion bpr; Vector3 bu, bv;
            HandSnap(sd, sd.snap, 0, out bpr);
            if (!ThumbFrameP(sd, sd.snap, 0, bpr, s, out bu, out bv)) return;
            sd.fj[0, 1].rotation = Quaternion.AngleAxis(amt, bpr * ((x * bu + y * bv) / amt)) * sd.fj[0, 1].rotation;
        }
        if (sd.thumbB == null || !sd.has[0, 3] || !sd.has[0, 2] || sd.thumbHinge == Vector3.zero) return;
        float b = Mathf.Lerp(sd.thumbB[i0], sd.thumbB[i1], fa);   // about an axis fixed in Thumb2: Thumb3's local turn = b's change
        if (b > 1e-3f) sd.fj[0, 3].rotation = Quaternion.AngleAxis(b, sd.fj[0, 2].rotation * sd.thumbHinge) * sd.fj[0, 3].rotation;
    }
    // -arcsepdiag <slot>: HandSep's need / push / gap per frame of that member in the log ([SEP])
    static readonly int sepDiag = (int)FArg("-arcsepdiag", -1f);
    // -arcsepcurve <slot, 0 = all>: [SEPC] lines in the log, per frame while the hands are within 10 cm: HandSep's push and target,
    // the gap (cm) over pushes 0..6 cm in 0.05 cm steps and per step whether it crosses the other palm. The gap is measured on
    // the arcade pose (HandSep has no feedback into it), so any push rule can be replayed offline on these curves
    // (thumb_fist/_k/sepsim.py reproduces the logged push to 0.001 cm mean; sepdp2.py is the lookahead bound, NOTES.md "agent K")
    static readonly int sepCurve = (int)FArg("-arcsepcurve", -1f);

    // Hand-through-hand (-archandgap <cm>, default 0.9, 0 = off). In clasps the arcade hands sit closer than the thicker SIFAS
    // gloves allow: finger joints within 5 mm of the other hand's palm in 140 samples vs 48 for SIFAS's own clips (Eli, 33 s).
    // When a finger joint of one hand is nearer than this to the other's palm triangle, both wrists move apart (two-bone IK,
    // hands keep their rotation) along the line between the two palm centres of the arcade pose, by an amount that eases
    // toward what is needed by at most handSepRate cm per frame and back to 0 when it is not. The old version pushed each
    // frame along the nearest finger-to-palm line, which flips side while the fingers interlock: the wrists jumped up to
    // 1.7 cm a frame (Mi wa μ's'ic no Mi Nico 29-32 s, measure/work/hand_jitter.py; 0.6 cm with it off).
    static readonly float handGap = FArg("-archandgap", 0.9f) / 100f;
    static readonly float handSepRate = FArg("-archandseprate", 0.3f) / 100f;
    static bool SepFill(Member m)
    {
        for (int s = 0; s < 2; s++)
        {
            Side A = m.side[s]; if (A.h == null || A.i1 == null || A.p1 == null) return false;
            sepP[3 * s] = A.h.position; sepP[3 * s + 1] = A.i1.position; sepP[3 * s + 2] = A.p1.position;
            for (int f = 0; f < 5; f++)
                for (int k = 2; k <= 4; k++)
                {
                    var j = A.fj[f, k]; int i = s * 15 + f * 3 + k - 2;
                    sepHas[i] = j != null; if (j != null) sepJ[i] = j.position;
                }
        }
        return true;
    }
    static float CrossGap(Member m)
    {
        float best = float.MaxValue;
        for (int s = 0; s < 2; s++)
        {
            Side A = m.side[s], B = m.side[1 - s];
            if (B.h == null || B.i1 == null || B.p1 == null) continue;
            Vector3 h = B.h.position, i1 = B.i1.position, p1 = B.p1.position;
            for (int f = 0; f < 5; f++)
                for (int k = 2; k <= 4; k++)
                {
                    var j = A.fj[f, k]; if (j == null) continue;
                    best = Mathf.Min(best, Vector3.Distance(j.position, TriClosest(j.position, h, i1, p1)));
                }
        }
        return best;
    }
    // Cross gap with the left hand moved x along dir relative to the right one (both keep their rotation, so its fingers move
    // rigidly with it): left fingers vs the right palm shift +x, right fingers vs the left palm -x. Joint positions in sepJ /
    // sepP (filled once per frame by HandSep).
    static readonly Vector3[] sepJ = new Vector3[2 * 15], sepP = new Vector3[6];
    static readonly bool[] sepHas = new bool[2 * 15];
    static float CrossGapAt(Vector3 dx)
    {
        float best = float.MaxValue;
        for (int s = 0; s < 2; s++)
        {
            var off = s == 0 ? dx : -dx; int o = 3 * (1 - s);
            for (int k = 0; k < 15; k++)
            {
                if (!sepHas[s * 15 + k]) continue;
                var p = sepJ[s * 15 + k] + off;
                best = Mathf.Min(best, Vector3.Distance(p, TriClosest(p, sepP[o], sepP[o + 1], sepP[o + 2])));
            }
        }
        return best;
    }
    // true if changing the push from 'from' by dx (left hand +, right -, rigid as in CrossGapAt) moves any finger joint across
    // the other hand's palm triangle on its way: the straight path of every joint against the triangle (Moller-Trumbore)
    static bool CrossesPalm(Vector3 from, Vector3 dx)
    {
        for (int s = 0; s < 2; s++)
        {
            var off = s == 0 ? dx : -dx; var at = s == 0 ? from : -from; int o = 3 * (1 - s);
            Vector3 a = sepP[o], e1 = sepP[o + 1] - a, e2 = sepP[o + 2] - a;
            var h = Vector3.Cross(off, e2); float det = Vector3.Dot(e1, h);
            if (Mathf.Abs(det) < 1e-12f) continue;   // path parallel to the palm: cannot go through it
            float inv = 1f / det;
            for (int k = 0; k < 15; k++)
            {
                if (!sepHas[s * 15 + k]) continue;
                // a joint already on the palm is what the push frees (arcade clasps, interlaced fingers): its way out may
                // cross the triangle (10011 c4/c6: 43/54 palm frames with it free, 267/208 when it blocks the push)
                var j0 = sepJ[s * 15 + k] + at;
                if (Vector3.Distance(j0, TriClosest(j0, sepP[o], sepP[o + 1], sepP[o + 2])) < handGap) continue;
                var q = j0 - a; float u = Vector3.Dot(q, h) * inv; if (u < 0f || u > 1f) continue;
                var qc = Vector3.Cross(q, e1); float v = Vector3.Dot(off, qc) * inv; if (v < 0f || u + v > 1f) continue;
                float tt = Vector3.Dot(e2, qc) * inv;
                if (tt > 1e-4f && tt <= 1f) return true;
            }
        }
        return false;
    }
    // The push to ease toward, searched from the current push p (not from 0): only pushes the hands can reach from where
    // they are now, without a finger crossing the other palm on the way (CrossesPalm) and without the gap getting smaller
    // than at p for more than one step (the ease moves about one step, 0.25-0.3 cm, per frame: at most one frame worse than
    // now; a far target behind a wide dip came with fingers 0.2 cm off the palm for 5+ frames, 10001 c7 46.1-46.5 s, and
    // never arrived before the pose changed). Of those, the smallest that reaches handGap, else the one with the largest gap.
    // Searched from 0, a hand already pushed to the clear far side of a clasp got a target of 0 when the way back crossed
    // the palm, and easing back held the stale push while the pose drifted into it (10011 c8 11.7-11.95 s: push held at
    // 1.82 cm, pinky 0.86 -> 0.22 cm off the palm, 0.92 cm with no push at all).
    static float SepSearch(Vector3 dir, float p)
    {
        const int N = 24; float dx = handSepMax / N;
        float gp = CrossGapAt(dir * p), lim = gp - 1e-4f;
        if (gp >= handGap && p <= 1e-5f) return 0f;
        float bestX = p, bestG = gp, clearX = gp >= handGap ? p : -1f, failBelow = -1f;
        // down from p: the last clear point met is the smallest clear one
        float a = p; int dip = 0;
        for (int i = Mathf.CeilToInt(p / dx - 1e-4f) - 1; i >= 0; i--)
        {
            float x = dx * i;
            if (CrossesPalm(dir * a, dir * (x - a))) break;
            float g = CrossGapAt(dir * x); if (g < lim) { if (++dip >= 3) break; } else dip = 0;
            if (g >= handGap) { clearX = x; failBelow = -1f; }
            else if (clearX >= 0f && failBelow < 0f) failBelow = x;
            if (g >= bestG - 1e-4f) { bestG = g; bestX = x; }
            a = x;
        }
        if (clearX >= 0f)
        {
            if (failBelow >= 0f) clearX = Bisect(dir, failBelow, clearX);
            return clearX;
        }
        // up from p: the first clear point, refined against the step below it
        a = p; dip = 0;
        for (int i = Mathf.FloorToInt(p / dx + 1e-4f) + 1; i <= N; i++)
        {
            float x = dx * i;
            if (CrossesPalm(dir * a, dir * (x - a))) break;
            float g = CrossGapAt(dir * x); if (g < lim) { if (++dip >= 3) break; } else dip = 0;
            if (g >= handGap) return Bisect(dir, a, x);
            if (g > bestG + 1e-4f) { bestG = g; bestX = x; }
            a = x;
        }
        return bestX;
    }
    // smallest push in (lo, hi] with CrossGapAt >= handGap, given lo below it and hi at or above it
    static float Bisect(Vector3 dir, float lo, float hi)
    {
        for (int it = 0; it < 8; it++) { float mid = 0.5f * (lo + hi); if (CrossGapAt(dir * mid) >= handGap) hi = mid; else lo = mid; }
        return hi;
    }
    static readonly float handSepMax = 0.06f;
    static readonly float backSepMax = 0.015f;
    // BackSep's push (m) for this frame and the left hand's direction for it (v); dx0 = HandSep's push already applied (left +).
    // 0 unless exactly one hand has finger joints within handGap of the other hand's back. The smallest push along the touched
    // hand's normal (up to backSepMax) that brings every cross gap (CrossGapAt) to handGap; 0 when none does.
    // The search stops where a finger would cross the other palm (CrossesPalm), as SepSearch's does.
    static float BackWant(Vector3 dx0, out Vector3 v, out int toucher)
    {
        v = Vector3.zero; toucher = 0; bool on0 = false, on1 = false;
        for (int s = 0; s < 2; s++)
        {
            var off = s == 0 ? dx0 : -dx0; int o = 3 * (1 - s);
            var n = Vector3.Cross(sepP[o + 1] - sepP[o], sepP[o + 2] - sepP[o]).normalized; if (s == 0) n = -n;   // palm side of hand 1-s (PalmN)
            for (int k = 0; k < 15; k++)
            {
                if (!sepHas[s * 15 + k]) continue;
                var p = sepJ[s * 15 + k] + off; var c = TriClosest(p, sepP[o], sepP[o + 1], sepP[o + 2]);
                if (Vector3.Distance(p, c) < handGap && Vector3.Dot(p - c, n) < 0f) { if (s == 0) on0 = true; else on1 = true; }
            }
        }
        if (on0 == on1) return 0f;
        int tch = on0 ? 0 : 1, ot = 3 * (1 - tch); toucher = tch;
        var np = Vector3.Cross(sepP[ot + 1] - sepP[ot], sepP[ot + 2] - sepP[ot]).normalized; if (tch == 0) np = -np;
        v = tch == 0 ? -np : np;   // the toucher leaves the touched hand's back (its -palm side); the left hand moves v
        // not while the palms face each other (more than 60 deg toward each other): in a palm-to-palm clasp the fingertips wrap
        // round to the other back too, and the push there brought the hands together (91430 c101 93.35 s, palms -0.90: wrists
        // 7.0 -> 5.7 cm, left fingers through the right palm, 11 palm frames). 91430 c107's hand wrapping the other from the
        // side has its palms at -0.2 (measure/work: palm normals at its 345 palm frames).
        int oo = 3 * tch;
        var nt = Vector3.Cross(sepP[oo + 1] - sepP[oo], sepP[oo + 2] - sepP[oo]).normalized; if (tch == 1) nt = -nt;   // toucher's palm side
        if (Vector3.Dot(nt, np) < -0.5f) return 0f;
        // at most backSepMax, and only a push that clears: a best-effort push up to handSepMax moved the hands off the arcade's
        // contacts (gate: 18 worse, contact_hand > 3 cm 10001 c7 44 -> 114, 10008 c6 0 -> 28)
        // The ease passes every smaller push on the way, so each must keep the gap at least what it is with none (10011 c4
        // 19.85 s, hands stacked: the index tip 0.74 -> 0.49 cm off the other palm on the way to a clear push, palm_added 4 -> 7).
        const int N = 12; float dx = backSepMax / N, g0 = CrossGapAt(dx0);
        for (int i = 1; i <= N; i++)
        {
            float x = dx * i;
            if (CrossesPalm(dx0 + v * (x - dx), v * dx)) break;   // as SepSearch: no finger through the other palm on the way
            float g = CrossGapAt(dx0 + v * x);
            if (g >= handGap) return x;
            if (g < g0 - 1e-4f) break;
        }
        return 0f;
    }
    // BackBend: where BackSep would move a hand off the other hand's back but both hands are on the body
    // (Contact weight > 0.5 on both, so neither may move: 91430 c107, both hands on the chest, the right ring tip 0.3 cm into
    // the back of the left hand), the touching hand's fingers lift off instead, as PalmPress bends rather than moving wrists:
    // each finger whose joints are within handGap of the other hand's palm triangle bends back at knuckle 1 about its own hinge
    // by the smallest angle that clears it (up to backBendMax), and only when every smaller angle on the way is no closer
    // than no bend (the ease passes through them). Eased at pressRate deg per 1/60 s of dance time (the flick line).
    const float backBendMax = 20f;
    static readonly float[] bendWant = new float[5];
    // gap (m) of finger f of side s, bent back th deg at knuckle 1, to the other hand's palm triangle (sepP); off = the side's
    // HandSep shift (left +dx0, right -dx0), as CrossGapAt
    static float BendGap(Side A, int s, int f, float th, Vector3 off)
    {
        int o = 3 * (1 - s); var ax = A.fj[f, 1].rotation * A.hinge[f]; var R = Quaternion.AngleAxis(-th, ax);
        Vector3 k1 = A.fj[f, 1].position; float best = float.MaxValue;
        for (int k = 2; k <= 4; k++)
        {
            if (!A.has[f, k]) continue;
            var p = k1 + R * (A.fj[f, k].position - k1) + off;
            best = Mathf.Min(best, Vector3.Distance(p, TriClosest(p, sepP[o], sepP[o + 1], sepP[o + 2])));
        }
        return best;
    }
    static void BackBend(Member m, double t, int s, Vector3 dx0)
    {
        var want = bendWant; System.Array.Clear(want, 0, 5);
        if (s >= 0 && s != m.bendS) { bool any = false; for (int f = 0; f < 5; f++) any |= m.bendAmt[f] > 1e-3f; if (any) s = -1; else m.bendS = s; }   // a change of hand eases out first
        if (s >= 0)
        {
            var A = m.side[s]; var off = s == 0 ? dx0 : -dx0;
            for (int f = 1; f < 5; f++)
            {
                if (!A.has[f, 1] || A.hinge[f] == Vector3.zero) continue;
                float g0 = BendGap(A, s, f, 0f, off); if (g0 >= handGap) continue;
                for (float th = 1f; th <= backBendMax; th += 1f)
                {
                    float g = BendGap(A, s, f, th, off);
                    if (g >= handGap) { float lo = th - 1f, hi = th; for (int it = 0; it < 5; it++) { float mid = 0.5f * (lo + hi); if (BendGap(A, s, f, mid, off) >= handGap) hi = mid; else lo = mid; } want[f] = hi; break; }
                    if (g < g0 - 1e-4f) break;
                }
            }
        }
        double dt = t - m.bendT; m.bendT = t;
        var B = m.bendS >= 0 ? m.side[m.bendS] : null;
        for (int f = 1; f < 5; f++)
        {
            m.bendAmt[f] = Jump(dt) ? want[f] : Mathf.MoveTowards(m.bendAmt[f], want[f], pressRate * (float)dt * 60f);
            if (B == null || m.bendAmt[f] <= 1e-3f || !B.has[f, 1] || B.hinge[f] == Vector3.zero) continue;
            var j1 = B.fj[f, 1]; j1.rotation = Quaternion.AngleAxis(-m.bendAmt[f], j1.rotation * B.hinge[f]) * j1.rotation;
        }
    }
    static void HandSep(Member m, double t)
    {
        if (m.armL == null || m.armR == null || m.foreL == null || m.foreR == null || m.handL == null || m.handR == null) return;
        var dir = Palm(m, 0) - Palm(m, 1);   // left palm minus right palm, arcade pose: the left hand moves this way
        float want = 0f;
        if (dir.sqrMagnitude > 1e-8f && dir.magnitude < 0.25f)
        {
            dir.Normalize();
            float best = CrossGap(m);
            // measured on the arcade pose (nothing applied yet), so the target follows that smooth pose with no feedback loop.
            // The push is the smallest that brings the gap up to handGap, found on the shifted joints (CrossGapAt), not a
            // fixed gain x the shortfall: along the palm-centre line a push can slide a finger ACROSS the other palm instead
            // of away from it (11060, hands side by side 13.7-17.4 s: 5 members' pinkies 0.1-0.3 cm from the other palm with
            // the push, clear without it; 805 palm frames vs 182 with HandSep off). No push up to handSepMax reaches the gap:
            // the push with the largest gap, 0 when pushing only makes it smaller. A push that carries a finger THROUGH the
            // other palm only clears on its far side, and the ease shows the finger inside the palm (10011 c2 113.4 s: wrists
            // pushed 12.4 cm apart, arcade 10.6, ring tip 0.0 cm in the palm), so it is not a candidate (SepSearch). The exact
            // path test alone lets a finger slide past the palm's edge (no triangle hit) to a far clear spot (10011 c3 palm
            // 9 -> 29), so a large dip of the gap also ends the search.
            double dts = t - m.sepT; float p = Jump(dts) ? 0f : Mathf.Min(m.handSepAmt, handSepMax);
            // Open: a fingertip lying on the BACK of the other hand (91430 c107: ring tip 0.3 cm off the back of the left hand,
            // the arcade's 1.0; 328 palm_added frames) only slides along it when the hands move along this line. Pushing along
            // the touched hand's normal instead (eased direction) took c107 to 7 frames but was gated 23 worse, and 12 worse
            // (10001 palm, contact_hand) even only for joints on the back side: interlaced clasps put fingertips there too.
            if ((best < handGap || p > 1e-5f) && SepFill(m)) want = SepSearch(dir, p);
        }
        else if (dir.sqrMagnitude > 1e-8f) dir.Normalize();
        float prev = m.handSepAmt;
        // handSepRate is per 1/60 s of dance time, not per rendered frame: the same speed at any display refresh rate (it was
        // 2.4x faster at 144 Hz). After a seek or a pause jump (Jump: dance time back, or > 0.5 s ahead) the stale amount is
        // dropped for this frame's need. Not baked like the fingers: with the ease made instant (-archandseprate 100) the hands
        // that stay through each other were the same (10001 palm_added 180 -> 179) and the wrists jittered more (0.3 cm
        // steps 265 -> 364), so a lookahead would not buy anything here.
        double dt = t - m.sepT; m.sepT = t;
        if (Jump(dt)) m.handSepAmt = want;
        else
        {
            m.handSepAmt = Mathf.MoveTowards(m.handSepAmt, want, handSepRate * (float)dt * 60f);
            // Easing a push back down can pass through push sizes that put a finger into the other palm (10001: after a clasp
            // opens, 3-9 frames with a fingertip at 0.0-0.2 cm where the unpushed pose is 0.5-1.5 cm clear; palm_added 195 with
            // HandSep off -> 222). A step down is taken only if it leaves the hands no closer than now (or than handGap);
            // else the push holds this frame, and lets go once the pose clears. It holds only while the held push is at least as
            // clear as the target: else the pose drifts into the held push (10011 c7 35.40-35.48 s: held at 2.53 cm, ring tip
            // 0.94 -> 0.25 cm off the palm, 1.37 cm with no push).
            if (m.handSepAmt < prev && dir.sqrMagnitude > 1e-8f && SepFill(m))
            {
                float gNow = CrossGapAt(dir * prev);
                if (gNow >= CrossGapAt(dir * want) - 1e-4f && CrossGapAt(dir * m.handSepAmt) < Mathf.Min(handGap, gNow)) m.handSepAmt = prev;
            }
        }
        // Back of the hand (BackSep): after the palm-centre push, a hand whose fingers still rest on the
        // BACK of the other hand while that hand's fingers are not on its own back (one-sided, 91430 c107) moves off along the
        // touched hand's normal. Interlaced clasps put the fingers of both hands on each other's backs (10001): left alone, as
        // a normal push there was gated 12-23 worse. Same ease rate as HandSep; a change of side eases out first.
        float bWant = 0f; Vector3 bV = Vector3.zero; int bT = 0;
        if (dir.sqrMagnitude > 1e-8f && SepFill(m)) bWant = BackWant(dir * m.handSepAmt, out bV, out bT);
        // a hand that is also on the body (Contact's head / chest / hips weight > 0.5, contact.py's line) stays where Contact puts
        // it (10011 c2 contact_chest > 3 cm 153 -> 156 with it moved): the other hand takes the push (the gap is relative), and
        // with both on the body there is none (91430 c107: the touching right hand is on the chest, the held left hand moves)
        int bendS = -1;
        if (bWant > 0f && m.preOk && m.bodyW[bT] > 0.5f) { if (m.bodyW[1 - bT] > 0.5f) { bWant = 0f; bendS = bT; } else bT = 1 - bT; }
        BackBend(m, t, bendS, dir.sqrMagnitude > 1e-8f ? dir * m.handSepAmt : Vector3.zero);
        if (bWant > 0f && m.backAmt > 1e-5f && (Vector3.Dot(bV, m.backN) < 0.5f || bT != m.backT)) bWant = 0f;
        else if (bWant > 0f) { m.backN = bV; m.backT = bT; }
        float bPrev = m.backAmt;
        m.backAmt = Jump(dt) ? bWant : Mathf.MoveTowards(m.backAmt, bWant, handSepRate * (float)dt * 60f);
        // easing down holds, as HandSep's push does, while the smaller push would put a finger nearer the other palm
        if (m.backAmt < bPrev && !Jump(dt) && SepFill(m))
        {
            var d0 = dir.sqrMagnitude > 1e-8f ? dir * m.handSepAmt : Vector3.zero;
            float gNow = CrossGapAt(d0 + m.backN * bPrev);
            if (gNow >= CrossGapAt(d0 + m.backN * bWant) - 1e-4f && CrossGapAt(d0 + m.backN * m.backAmt) < Mathf.Min(handGap, gNow)) m.backAmt = bPrev;
        }
        if (sepDiag == m.slot && dir.sqrMagnitude > 1e-8f && SepFill(m))
            Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[SEP] t {0:F3} gap0 {1:F2} want {2:F2} amt {3:F2} gap {4:F2} back {5:F2} cm",
                t, 100f * CrossGapAt(Vector3.zero), 100f * want, 100f * m.handSepAmt, 100f * CrossGapAt(dir * m.handSepAmt), 100f * m.backAmt));
        if (sepCurve >= 0 && (sepCurve == 0 || sepCurve == m.slot) && dir.sqrMagnitude > 1e-8f && SepFill(m) && CrossGapAt(Vector3.zero) < 0.1f)
        {
            // the gap over pushes 0..handSepMax in 0.05 cm steps and, per step, whether it crosses the other palm
            var sb = new System.Text.StringBuilder(); var ic = System.Globalization.CultureInfo.InvariantCulture;
            sb.AppendFormat(ic, "[SEPC] {0} t {1:F3} amt {2:F4} want {3:F4} g", m.slot, t, 100f * m.handSepAmt, 100f * want);
            const int NC = 120; float cx = handSepMax / NC;
            for (int i = 0; i <= NC; i++) sb.AppendFormat(ic, " {0:F3}", 100f * CrossGapAt(dir * (cx * i)));
            sb.Append(" x ");
            for (int i = 0; i < NC; i++) sb.Append(CrossesPalm(dir * (cx * i), dir * cx) ? '1' : '0');
            Debug.Log(sb.ToString());
        }
        bool sepOn = m.handSepAmt > 1e-5f && dir.sqrMagnitude > 1e-8f, backOn = m.backAmt > 1e-5f;
        if (!sepOn && !backOn) return;
        // HandSep moves both hands half each; BackSep moves only the hand whose fingers are on the other's back, so the held hand
        // keeps the arcade's contact (both halves: 10011 c2 contact_chest > 3 cm 153 -> 156)
        var half = sepOn ? dir * (m.handSepAmt * 0.5f) : Vector3.zero; var bk = backOn ? m.backN * m.backAmt : Vector3.zero;
        var step = half + (m.backT == 0 ? bk : Vector3.zero); var stepR = half + (m.backT == 1 ? bk : Vector3.zero);
        if (m.preOk)
        {
            // ikMerge (AUDIT_FABLE 3): one solve per arm from the pre-Contact pose to Contact's target + the push, instead of a
            // second solve on top of Contact's. TwoBone's limits (half the bend, 45 deg swing) are relative to the pose it is
            // given, so two solves could take 75 % of the elbow bend and swing 90 deg. The push was searched on the post-Contact
            // hands (the fingers are hand-local, so restoring the arm leaves them as they are).
            var tr = ArmT(m);
            for (int k = 0; k < 8; k++) if (tr[k] != null) tr[k].localRotation = m.preIk[k];
            ArmTo(m, 0, m.ctL + step);   // the drawn arm under an arcade outfit (Contact)
            ArmTo(m, 1, m.ctR - stepR);
            return;
        }
        ArmTo(m, 0, WristOf(m, 0) + step);
        ArmTo(m, 1, WristOf(m, 1) - stepR);
    }

    // Pressed palms (-arcpalmpress <cm>, finger centre lines, default 1.4 = two SIFAS finger radii; 0 = off). With the palms
    // pressed together the arcade keeps the two hands' finger centre lines 0.8-1.1 cm apart (91220 c104 / c109 13.2-16.5 s,
    // measure/work/finger_pair.py), which its thin fingers (radius 0.65-0.8 cm, measure/work/finger_radius.py) allow; SIFAS's
    // thicker fingers sink into each other there. Moving the wrists apart for it (in HandSep, twice) broke the hand contacts
    // everywhere (gate: contact_hand > 3 cm 26 -> 354-402 frames, 90360 c9), so the fingers bend back instead: index..pinky
    // of both hands by the same angle at knuckle 1 about the finger's own hinge, the smallest that gets every finger segment
    // of one hand pressGap from every one of the other (up to pressMax; pressMax when none reaches it: taking the bend with
    // the largest finger gap instead, 0 when none helps, was gated 33 worse, palm and contact_hand back up on the clasps,
    // 10001 c4 palm 14 -> 52, 10011 c4 contact_hand 0 -> 60: the full bend keeps the fingers off the other palm, so HandSep
    // need not push the hands apart, REVIEW_FABLE2 5). Only while the palms face each other within 8 cm (sweep.py
    // pressed_palms, where tip is judged with a wider line). Eased by pressRate deg per 1/60 s of dance time (under the gate's 1.5 deg flick line), dropped on a
    // seek. Runs BEFORE ThumbClear: ThumbIndexGap measures the thumb without its baked turn. Running after it (so the final
    // thumb is measured, REVIEW_FABLE2 7) was gated 4 worse (finger_pair 10011 c6 867 -> 882, c5, 90360 c1, 10001 c1).
    static readonly float pressGap = FArg("-arcpalmpress", 1.4f) / 100f;
    const float pressFace = -0.7f, pressDist = 0.08f, pressMax = 15f, pressRate = 0.6f;
    static readonly Vector3[] prP = new Vector3[2 * 5 * 4], prAx = new Vector3[2 * 5];
    static readonly bool[] prHas = new bool[2 * 5 * 4];
    static readonly Quaternion[] prR = new Quaternion[2 * 5];
    static float PressGapAt(float th)
    {
        float best = float.MaxValue;
        for (int i = 0; i < 10; i++) prR[i] = Quaternion.AngleAxis(-th, prAx[i]);
        for (int fa = 1; fa < 5; fa++)
            for (int ka = 0; ka < 3; ka++)
            {
                int ia = fa * 4 + ka; if (!prHas[fa * 4] || !prHas[ia] || !prHas[ia + 1]) continue;
                Vector3 r0 = prP[fa * 4], a0 = r0 + prR[fa] * (prP[ia] - r0), a1 = r0 + prR[fa] * (prP[ia + 1] - r0);
                for (int fb = 1; fb < 5; fb++)
                    for (int kb = 0; kb < 3; kb++)
                    {
                        int ib = 20 + fb * 4 + kb; if (!prHas[20 + fb * 4] || !prHas[ib] || !prHas[ib + 1]) continue;
                        Vector3 q0 = prP[20 + fb * 4], b0 = q0 + prR[5 + fb] * (prP[ib] - q0), b1 = q0 + prR[5 + fb] * (prP[ib + 1] - q0);
                        best = Mathf.Min(best, SegSeg(a0, a1, b0, b1));
                    }
            }
        return best;
    }
    const float pressThumbRate = 0.5f, pressThumbNear = 0.012f;   // deg per 1/60 s (gate flick line 1.5: 1.2 and 0.8 crossed it, 10001 c1 / c3 thumb 1.6); m
    // gap (m) between the own thumb tip (Thumb3 / 4), turned thT deg about ax at Thumb1, and the index bent back th deg at
    // knuckle 1 about ax
    static float ThumbIndexGap(Side A, Vector3 ax, float th, float thT)
    {
        Quaternion R = Quaternion.AngleAxis(-th, ax), RT = Quaternion.AngleAxis(-thT, ax);
        Vector3 i0 = A.fj[1, 1].position, t0 = A.has[0, 1] ? A.fj[0, 1].position : Vector3.zero; float best = float.MaxValue;
        for (int k = 3; k <= 4; k++)
        {
            if (!A.has[0, k]) continue;
            Vector3 p = t0 + RT * (A.fj[0, k].position - t0);
            for (int j = 1; j < 4; j++)
                if (A.has[1, j] && A.has[1, j + 1])
                    best = Mathf.Min(best, PtSeg(p, i0 + R * (A.fj[1, j].position - i0), i0 + R * (A.fj[1, j + 1].position - i0)));
        }
        return best;
    }
    static float PtSeg(Vector3 p, Vector3 a, Vector3 b)
    {
        Vector3 ab = b - a; float l = ab.sqrMagnitude;
        return Vector3.Distance(p, l < 1e-12f ? a : a + ab * Mathf.Clamp01(Vector3.Dot(p - a, ab) / l));
    }
    static float SegSeg(Vector3 p1, Vector3 q1, Vector3 p2, Vector3 q2)
    {
        Vector3 d1 = q1 - p1, d2 = q2 - p2, r = p1 - p2;
        float a = Vector3.Dot(d1, d1), e = Vector3.Dot(d2, d2), f = Vector3.Dot(d2, r), s, t;
        if (a < 1e-12f || e < 1e-12f) return Vector3.Distance(p1, p2);
        float c = Vector3.Dot(d1, r), b = Vector3.Dot(d1, d2), den = a * e - b * b;
        s = den > 1e-12f ? Mathf.Clamp01((b * f - c * e) / den) : 0f;
        t = (b * s + f) / e;
        if (t < 0f) { t = 0f; s = Mathf.Clamp01(-c / a); } else if (t > 1f) { t = 1f; s = Mathf.Clamp01((b - c) / a); }
        return Vector3.Distance(p1 + d1 * s, p2 + d2 * t);
    }
    static void PalmPress(Member m, double t)
    {
        Side L = m.side[0], R = m.side[1]; float want = 0f;
        if (L.palmOk && R.palmOk && L.m1 != null && R.m1 != null)
        {
            Vector3 nL = PalmN(L, 0), nR = PalmN(R, 1), d = Palm(m, 1) - Palm(m, 0);
            if (d.magnitude < pressDist && Vector3.Dot(nL, nR) < pressFace && Vector3.Dot(nL, d) > 0f && Vector3.Dot(nR, -d) > 0f)
            {
                for (int s = 0; s < 2; s++)
                {
                    var A = m.side[s];
                    for (int f = 0; f < 5; f++)
                    {
                        // index..pinky bend back about their hinge (the thumb: ThumbIndexGap below)
                        prAx[s * 5 + f] = f > 0 && A.has[f, 1] && A.hinge[f] != Vector3.zero ? A.fj[f, 1].rotation * A.hinge[f] : Vector3.zero;
                        for (int k = 1; k <= 4; k++) { int i = (s * 5 + f) * 4 + k - 1; prHas[i] = A.has[f, k]; if (A.has[f, k]) prP[i] = A.fj[f, k].position; }
                    }
                }
                if (PressGapAt(0f) < pressGap)
                {
                    want = pressMax;   // none reaches the gap: the most it may bend (see the comment above: not "for nothing")
                    float lo = 0f;
                    for (float th = 1f; th <= pressMax; th += 1f)
                    {
                        if (PressGapAt(th) >= pressGap) { float hi = th; for (int it = 0; it < 5; it++) { float mid = 0.5f * (lo + hi); if (PressGapAt(mid) >= pressGap) hi = mid; else lo = mid; } want = hi; break; }
                        lo = th;
                    }
                }
            }
        }
        double dt = t - m.pressT; m.pressT = t;
        m.pressAmt = Jump(dt) ? want :Mathf.MoveTowards(m.pressAmt, want, pressRate * (float)dt * 60f);
        // no bend: the per-side index / thumb amounts restart from 0 (left stale, the next press began at the old angle in one
        // frame: gate flick, Index1 4.4-5.0 deg, 10008 c1 / c2 / c7)
        if (m.pressAmt <= 1e-3f) { m.pressIdx[0] = m.pressIdx[1] = m.pressThb[0] = m.pressThb[1] = 0f; return; }
        for (int s = 0; s < 2; s++)
        {
            var A = m.side[s];
            // the own thumb against the bent-back index: (1) where the thumb lies along the index (praying hands; a pose ThumbClear
            // leaves alone as the arcade's own), the thumb turns along, about the index's hinge by the index's angle (without it:
            // gate thumb_near 1 -> 316 frames, 10011 c6); only when staying puts its tip (Thumb3 / 4) within pressThumbNear of the
            // bent index and turning keeps it further (always turning: 10008 c5 0 -> 60). (2) Then the index bends only as far as
            // keeps that gap at least min(unbent gap, pressThumbNear): where the thumb crosses the index's back, turning it does
            // not help (10008 c3 27.17 s 1.20 -> 0.69 cm). Both eased at pressThumbRate deg per 1/60 s (flick line).
            float idx = m.pressAmt, thb = 0f;
            if (A.has[1, 1] && A.hinge[1] != Vector3.zero && (A.has[0, 3] || A.has[0, 4]))
            {
                Vector3 ax = A.fj[1, 1].rotation * A.hinge[1];
                float need = Mathf.Min(ThumbIndexGap(A, ax, 0f, 0f), pressThumbNear);
                float stay = ThumbIndexGap(A, ax, idx, 0f);
                if (A.has[0, 1] && stay < pressThumbNear && ThumbIndexGap(A, ax, idx, idx) > stay) thb = 1f;
                if (ThumbIndexGap(A, ax, idx, idx * thb) < need)
                {
                    float lo = 0f, hi = idx;
                    for (int it = 0; it < 6; it++) { float mid = 0.5f * (lo + hi); if (ThumbIndexGap(A, ax, mid, mid * thb) >= need) lo = mid; else hi = mid; }
                    idx = lo;
                }
            }
            bool reset = Jump(dt); float stepD = pressThumbRate * (float)dt * 60f;
            m.pressIdx[s] = reset ? idx : Mathf.MoveTowards(m.pressIdx[s], idx, stepD);
            m.pressThb[s] = reset ? idx * thb : Mathf.MoveTowards(m.pressThb[s], idx * thb, stepD);
            // capped by the shared bend like the index: the thumb eases slower (0.5 vs 0.6 deg/frame), so on the way out it was
            // still turned when pressAmt hit 0 and the reset above snapped it (REVIEW_FABLE2 4)
            float tb = Mathf.Min(m.pressThb[s], m.pressAmt);
            if (tb > 1e-3f && A.has[0, 1])
            {
                var t1 = A.fj[0, 1]; t1.rotation = Quaternion.AngleAxis(-tb, A.fj[1, 1].rotation * A.hinge[1]) * t1.rotation;
            }
            for (int f = 1; f < 5; f++)
            {
                if (!A.has[f, 1] || A.hinge[f] == Vector3.zero) continue;
                float th = f == 1 ? Mathf.Min(m.pressIdx[s], m.pressAmt) : m.pressAmt;
                var j1 = A.fj[f, 1]; j1.rotation = Quaternion.AngleAxis(-th, j1.rotation * A.hinge[f]) * j1.rotation;
            }
        }
    }

    // Two-hand finger surface gap (12-10, user 12-09: "ours almost a heart", Kotori's fingers in the other glove; notes/overnight/
    // agents_1209/fix_1209.md). The arcade's rotations on SIFAS fingers put each tip 1.2-1.8 cm off the arcade's (other knuckle
    // points), and SIFAS fingers are thicker (gloves): where the arcade's hands touch fingertip to fingertip (Kinmirai 99.5 s
    // heart: index tips 1.6 cm) ours stayed 4.1 cm apart, and where the arcade keeps its fingers 1.7 cm off the other hand
    // (10011 Kotori 69.9 s) ours sat 0.7 cm off it, inside the glove. A first version aimed each tip at the arcade's tip
    // position (TipContact, finger/tipcontact.patch): it ignored the thickness and sank Kotori's fingers as before. This one
    // keeps the arcade's SURFACE gap: per finger, the tip segment (Finger3 -> Finger4) against every finger segment of the
    // other hand, centre-line distance less both radii, the smallest; the arcade's from its own joints (rebuilt from the .arcd
    // v5 bind data and the constant knuckle offsets, exact: finger/knuckles.py) and its own radii (d004 bind mesh, vertices to
    // their bone, median: finger/finger_radius3.py), ours from our joints and the radii of our own meshes (FingerRadii, per
    // outfit: gloves; 0.4-0.7 cm at the tip segment, about the arcade's 0.44-0.60). Where ours is SMALLER than the arcade's
    // and either is under gapFar, the finger swings away at its base knuckle (Finger1)
    // by the angle that makes our gap the arcade's (overlap included; bisection, at most gapCap): weight 1 under gapNear, 0 at gapFar
    // (smoothstep), less while PalmPress bends pressed palms (its own fingers rule there). Knuckles and the curl stay.
    // Only apart, never pulled in: where ours is wider (the heart) the knuckle turn cannot reach, the tips point at each other
    // so it only swings them sideways (You 99.5 s, index: 25 deg changed the gap 2.3 -> 2.4 cm), and opening Finger2 to
    // straight on top (76 deg) still left it 1.8 cm (the arcade's 0.5); that gap is the knuckle points', so only a wrist
    // move closes it. Pulling in also moved the other hand's fingers into the ones pushed out (Kotori R1). Eased
    // as a spring (GapEase: per 1/60 s the velocity heads for gapK x the remaining way, at most gapVmax deg, changing by at
    // most gapAcc), dropped on a seek: the TipContact rounds showed a plain rate limit flicks (2 deg a frame: 10001 flick
    // 67 -> 326) and a faster spring steps (vmax 2: 10011 step>3 8 -> 38). Fingers first, each against the other hand as it
    // stands then, each keeping its clearance from its own thumb (FingerThumbGap). The thumb does not turn here.
    static readonly float gapNear = FArg("-arcsurfnear", 0.5f) / 100f, gapFar = FArg("-arcsurffar", 1.5f) / 100f, gapCap = 25f, gapK = 0.2f, gapVmax = 1f, gapAcc = 0.15f;
    static readonly bool gapDbg = FArg("-arcsurfdbg", 0f) > 0f;   // log each engaged finger per frame
    static readonly Vector3[] arcKnuckle = { new Vector3(-0.42679f, -0.05523f, 0.33977f), new Vector3(-1.00926f, 0.10623f, 0.23062f),
        new Vector3(-0.99569f, 0.08789f, 0.02967f), new Vector3(-1.01835f, 0.04507f, -0.15810f), new Vector3(-0.93484f, -0.00153f, -0.34178f) };   // left hand, x Hand bind length; right: x mirrored
    static readonly float[] arcRad = { 0.87f, 0.67f, 0.53f, 0.69f, 0.65f, 0.60f, 0.79f, 0.71f, 0.60f, 0.75f, 0.65f, 0.51f, 0.65f, 0.55f, 0.44f };   // arcade finger radius (cm, its model) per finger x segment 1..3 (d004)
    static readonly Vector3[] gA = new Vector3[40]; static readonly float[] gW = new float[10], gT = new float[10]; static readonly bool[] gHas = new bool[10];
    static readonly int[] gapOrder = { 1, 2, 3, 4, 6, 7, 8, 9 };   // index..pinky; the thumb only as the other hand's segment (ThumbClear / ThumbTip keep it off the other hand; turned here too it went past the pose line: 10008 c1 RightHandThumb1 43 deg)
    static void GapEase(ref Vector3 cur, ref Vector3 vel, Vector3 target, float s)
    {
        var vd = Vector3.ClampMagnitude((target - cur) * gapK, gapVmax); vel += Vector3.ClampMagnitude(vd - vel, gapAcc * s); cur += vel * s;
    }
    static float FingerPalmGap(Side sd, int f, Side o, Vector3 pivot, Quaternion r)   // finger f's joints 2..4 turned by r about pivot, to the other hand's palm triangle (Hand, Index1, Pinky1)
    {
        if (!o.palmOk) return float.MaxValue;
        Vector3 a = o.h.position, b = o.i1.position, c = o.p1.position; float best = float.MaxValue;
        for (int k = 2; k <= 4; k++) { if (!sd.has[f, k]) continue; var q = pivot + r * (sd.fj[f, k].position - pivot); best = Mathf.Min(best, Vector3.Distance(q, TriClosest(q, a, b, c))); }
        return best;
    }
    static float FingerThumbGap(Side sd, int f, Vector3 pivot, Quaternion r)   // finger f turned by r about pivot: its segments to the own Thumb2..Thumb4 segments (centre lines)
    {
        float best = float.MaxValue;
        for (int j = 1; j < 4; j++)
        {
            if (!sd.has[f, j] || !sd.has[f, j + 1]) continue;
            Vector3 a = pivot + r * (sd.fj[f, j].position - pivot), b = pivot + r * (sd.fj[f, j + 1].position - pivot);
            for (int k = 2; k < 4; k++) if (sd.has[0, k] && sd.has[0, k + 1]) best = Mathf.Min(best, SegSeg(a, b, sd.fj[0, k].position, sd.fj[0, k + 1].position));
        }
        return best;
    }
    // closest points of two segments (c1 on p1-q1, c2 on p2-q2), their distance
    static float SegPts(Vector3 p1, Vector3 q1, Vector3 p2, Vector3 q2, out Vector3 c1, out Vector3 c2)
    {
        Vector3 d1 = q1 - p1, d2 = q2 - p2, r = p1 - p2;
        float a = Vector3.Dot(d1, d1), e = Vector3.Dot(d2, d2), f = Vector3.Dot(d2, r), s = 0f, t = 0f;
        if (a < 1e-12f && e < 1e-12f) { }
        else if (a < 1e-12f) t = Mathf.Clamp01(f / e);
        else
        {
            float c = Vector3.Dot(d1, r);
            if (e < 1e-12f) s = Mathf.Clamp01(-c / a);
            else
            {
                float b = Vector3.Dot(d1, d2), den = a * e - b * b;
                s = den > 1e-12f ? Mathf.Clamp01((b * f - c * e) / den) : 0f;
                t = (b * s + f) / e;
                if (t < 0f) { t = 0f; s = Mathf.Clamp01(-c / a); } else if (t > 1f) { t = 1f; s = Mathf.Clamp01((b - c) / a); }
            }
        }
        c1 = p1 + d1 * s; c2 = p2 + d2 * t; return Vector3.Distance(c1, c2);
    }
    // Our finger radius (m) per side x finger x segment 1..3, from the skinned meshes: the vertices whose largest weight is on
    // the segment's bone, their distance to the bone's segment at bind (the tip segment: the line on past Finger3 along
    // Finger2 -> Finger3, as finger_radius3.py measures the arcade's), median; over several meshes (a glove over the skin) the
    // largest. Not found: the arcade's radius at our scale (then the gap is the arcade's own).
    static float[] FingerRadii(Member m)
    {
        var rad = new float[30]; var idx = new Dictionary<Transform, int>(); var by = new Dictionary<int, List<int>>(); var d = new List<float>();
        foreach (var smr in m.root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (!smr.enabled || !smr.gameObject.activeInHierarchy) continue;
            var mesh = smr.sharedMesh; var bones = smr.bones;
            if (mesh == null || !mesh.isReadable || bones == null || bones.Length == 0) continue;
            var bp = mesh.bindposes; var bw = mesh.boneWeights; if (bp.Length != bones.Length || bw.Length == 0 || bw.Length != mesh.vertexCount) continue;
            idx.Clear(); for (int b = 0; b < bones.Length; b++) if (bones[b] != null && !idx.ContainsKey(bones[b])) idx[bones[b]] = b;
            Vector3[] vs = null; by.Clear(); float sc = Mathf.Abs(smr.transform.lossyScale.x);
            for (int s = 0; s < 2; s++)
                for (int f = 0; f < 5; f++)
                    for (int k = 1; k <= 3; k++)
                    {
                        var sd = m.side[s]; int bi, oi;
                        if (!sd.has[f, k] || !idx.TryGetValue(sd.fj[f, k], out bi)) continue;
                        if (k < 3) { if (!sd.has[f, k + 1] || !idx.TryGetValue(sd.fj[f, k + 1], out oi)) continue; }
                        else if (!sd.has[f, 2] || !idx.TryGetValue(sd.fj[f, 2], out oi)) continue;
                        if (vs == null)
                        {
                            vs = mesh.vertices;
                            for (int v = 0; v < bw.Length; v++) { if (bw[v].weight0 <= 0f) continue; List<int> l; if (!by.TryGetValue(bw[v].boneIndex0, out l)) by[bw[v].boneIndex0] = l = new List<int>(); l.Add(v); }
                        }
                        List<int> vl; if (!by.TryGetValue(bi, out vl) || vl.Count < 20) continue;
                        Vector3 a = bp[bi].inverse.GetColumn(3), o = bp[oi].inverse.GetColumn(3), e = k < 3 ? o : a + (a - o) * 3f;
                        d.Clear(); foreach (int v in vl) d.Add(PtSeg(vs[v], a, e)); d.Sort();
                        rad[(s * 5 + f) * 3 + k - 1] = Mathf.Max(rad[(s * 5 + f) * 3 + k - 1], d[d.Count / 2] * sc);
                    }
        }
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < 30; i++)
        {
            if (rad[i] <= 0f) rad[i] = arcRad[(i / 3) % 5 * 3 + i % 3] * m.scale / 100f;
            sb.Append(i % 15 == 0 ? (i == 0 ? " L" : " R") : i % 3 == 0 ? " |" : "").Append(' ').Append((rad[i] * 100f).ToString("F2", System.Globalization.CultureInfo.InvariantCulture));
        }
        Debug.Log("[ARC] member " + m.slot + ": finger radius cm (thumb, index, middle, ring, pinky x 3 segments)" + sb);
        return rad;
    }
    // smallest surface gap of a tip segment (a3 -> a4, radius r) to the other hand's finger segments (o: joints k = 1..4 per
    // finger, live when arc is false); c1 / c2: the closest points
    static float GapTo(Member m, int os, bool arc, Vector3 a3, Vector3 a4, float r, out Vector3 c1, out Vector3 c2)
    {
        float best = float.MaxValue; c1 = c2 = Vector3.zero; var sd = m.side[os];
        for (int f = 0; f < 5; f++)
        {
            if (!gHas[os * 5 + f]) continue;
            for (int k = 1; k <= 3; k++)
            {
                Vector3 p, q, x1, x2; float ro;
                if (arc) { p = gA[(os * 5 + f) * 4 + k - 1]; q = gA[(os * 5 + f) * 4 + k]; ro = arcRad[f * 3 + k - 1] * m.scale / 100f; }
                else { p = sd.fj[f, k].position; q = sd.fj[f, k + 1].position; ro = m.gapRad[(os * 5 + f) * 3 + k - 1]; }
                float g = SegPts(a3, a4, p, q, out x1, out x2) - r - ro;
                if (g < best) { best = g; c1 = x1; c2 = x2; }
            }
        }
        return best;
    }
    // the root of G between 0 (G(0) = g0) and e, bisected, or e when G does not cross zero there
    static float GapSolve(System.Func<float, float> G, float g0, float e)
    {
        float ge = G(e); if ((ge < 0f) == (g0 < 0f)) return e;
        float lo = 0f, hi = e;
        for (int it = 0; it < 12; it++) { float mid = 0.5f * (lo + hi); if ((G(mid) < 0f) == (g0 < 0f)) lo = mid; else hi = mid; }
        return 0.5f * (lo + hi);
    }
    static void SurfGap(Member m, double t)
    {
        var dbg = gapDbg ? new System.Text.StringBuilder() : null;
        if (m.gapB == null)
        {
            m.gapB = new int[2 * 16]; m.gapOk = true;
            for (int s = 0; s < 2; s++)
                for (int j = 0; j < 16; j++)
                {
                    string n = j == 0 ? sides[s] + "Hand" : sides[s] + "Hand" + fingers[(j - 1) / 3] + ((j - 1) % 3 + 1);
                    int b = System.Array.FindIndex(m.bones, x => x.name == n);
                    m.gapB[s * 16 + j] = b;
                    if (b < 0 || m.bones[b].len <= 0f) m.gapOk = false;   // .arcd before v5: no bind lengths
                }
            if (m.gapOk && m.side[0].palmOk && m.side[1].palmOk) m.gapRad = FingerRadii(m);
            else Debug.Log("[ARC] member " + m.slot + ": no two-hand finger gap (needs v5 .arcd finger bones)");
        }
        if (!m.gapOk || m.gapRad == null || !m.side[0].palmOk || !m.side[1].palmOk) return;
        for (int s = 0; s < 2; s++)
        {
            var sd = m.side[s]; var hb = m.bones[m.gapB[s * 16]]; var hp = sd.h.position;
            for (int f = 0; f < 5; f++)
            {
                int i = s * 5 + f; gHas[i] = sd.has[f, 1] && sd.has[f, 2] && sd.has[f, 3] && sd.has[f, 4];
                if (!gHas[i]) continue;
                var k = arcKnuckle[f]; if (s == 1) k.x = -k.x;
                var v = hb.cur * (hb.len * k); gA[i * 4] = hp + m.scale * v;
                for (int j = 1; j <= 3; j++) { var b = m.bones[m.gapB[s * 16 + 1 + f * 3 + j - 1]]; v += b.len * (b.cur * b.dir); gA[i * 4 + j] = hp + m.scale * v; }
            }
        }
        Vector3 c1, c2;
        for (int i = 0; i < 10; i++)
        {
            gW[i] = 0f; if (!gHas[i]) continue;
            int s = i / 5, f = i % 5; var sd = m.side[s];
            float ga = GapTo(m, 1 - s, true, gA[i * 4 + 2], gA[i * 4 + 3], arcRad[f * 3 + 2] * m.scale / 100f, out c1, out c2);
            float go = GapTo(m, 1 - s, false, sd.fj[f, 3].position, sd.fj[f, 4].position, m.gapRad[i * 3 + 2], out c1, out c2);
            gW[i] = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(gapNear, gapFar, Mathf.Min(ga, go)));
            gT[i] = ga;   // the arcade's own gap, overlap included (clasped hands: pushing to touching took the tips 3 cm off, gate tip_pressed 10001 c9 0 -> 48)
        }
        float pw = 1f - Mathf.Clamp01(m.pressAmt / pressMax);
        {   // the ARCADE's palms pressed together (PalmPress's rule on the arcade hands: the gate's tip_pressed mask): PalmPress's
            // fingers rule there, and the arcade's fingers overlap (gate: tips pushed 3.0-3.3 cm off, 10001 c9 tip_pressed 0 -> 48)
            Vector3 hL = m.side[0].h.position, hR = m.side[1].h.position;
            Vector3 nL = Vector3.Cross(gA[1 * 4] - hL, gA[4 * 4] - hL).normalized, nR = -Vector3.Cross(gA[6 * 4] - hR, gA[9 * 4] - hR).normalized;
            Vector3 d = (hR + gA[7 * 4]) * 0.5f - (hL + gA[2 * 4]) * 0.5f;
            if (gHas[1] && gHas[2] && gHas[4] && gHas[6] && gHas[7] && gHas[9] && Vector3.Dot(nL, nR) < pressFace && d.magnitude < pressDist && Vector3.Dot(nL, d) > 0f && Vector3.Dot(nR, -d) > 0f) pw = 0f;
        }
        double dt = t - m.gapT; m.gapT = t; bool jump = Jump(dt); float sc = Mathf.Clamp((float)dt * 60f, 0f, 4f);
        foreach (int i in gapOrder)
        {
            if (!gHas[i]) { m.gapR[i] = m.gapV[i] = Vector3.zero; continue; }
            int s = i / 5, f = i % 5; var sd = m.side[s]; var j1 = sd.fj[f, 1]; var pq = j1.parent != null ? j1.parent.rotation : Quaternion.identity;
            float w = gW[i] * pw, r = m.gapRad[i * 3 + 2]; var want = Vector3.zero;
            if (w > 1e-4f)
            {
                Vector3 p = j1.position, a3 = sd.fj[f, 3].position, a4 = sd.fj[f, 4].position;
                float tg = gT[i], g0 = GapTo(m, 1 - s, false, a3, a4, r, out c1, out c2) - tg;
                if (g0 < -1e-4f)   // closer than the arcade's gap; never pulled in (the reach is not there, see above)
                {
                    // the base knuckle turn away from the closest point of the other hand
                    var ax = Vector3.Cross(c1 - p, c1 - c2);   // a positive turn about ax takes c1 away from c2
                    float th0 = 0f;
                    if (ax.sqrMagnitude > 1e-14f)
                    {
                        ax.Normalize();
                        System.Func<float, float> G = th => { var q = Quaternion.AngleAxis(th, ax); Vector3 x1, x2; return GapTo(m, 1 - s, false, p + q * (a3 - p), p + q * (a4 - p), r, out x1, out x2) - tg; };
                        th0 = GapSolve(G, g0, gapCap);
                    }
                    else ax = Vector3.up;
                    float ang = w * th0;
                    if (Mathf.Abs(ang) > 1e-3f)
                    {
                        // not into the own thumb (gate: 10001 c7 45.6 s thumb_near 0 -> 43): keep min(now, thumbClear); not into the
                        // other hand's palm (10011 c1 palm 11 -> 14): keep min(now, handGap)
                        var os = m.side[1 - s];
                        float needT = Mathf.Min(FingerThumbGap(sd, f, p, Quaternion.identity), thumbClear), needP = Mathf.Min(FingerPalmGap(sd, f, os, p, Quaternion.identity), handGap);
                        System.Func<float, bool> ok = k => { var q = Quaternion.AngleAxis(ang * k, ax); return FingerThumbGap(sd, f, p, q) >= needT && FingerPalmGap(sd, f, os, p, q) >= needP; };
                        if (!ok(1f))
                        {
                            float a0 = 0f, a1 = 1f;
                            for (int it = 0; it < 8; it++) { float mid = 0.5f * (a0 + a1); if (ok(mid)) a0 = mid; else a1 = mid; }
                            ang *= a0;
                        }
                    }
                    want = Quaternion.Inverse(pq) * ax * ang;
                    if (dbg != null) dbg.AppendFormat(System.Globalization.CultureInfo.InvariantCulture, " | {0}{1} w {2:F2} arc {3:F2} ours {4:F2} turn {5:F1}", "LR"[s], f, w, tg * 100f, (g0 + tg) * 100f, ang);
                }
            }
            if (jump) { m.gapR[i] = want; m.gapV[i] = Vector3.zero; } else GapEase(ref m.gapR[i], ref m.gapV[i], want, sc);
            float rm = m.gapR[i].magnitude;
            if (rm > 1e-3f) j1.rotation = pq * Quaternion.AngleAxis(rm, m.gapR[i] / rm) * Quaternion.Inverse(pq) * j1.rotation;
            if (dbg != null && w > 1e-4f) { Vector3 x1, x2; dbg.AppendFormat(System.Globalization.CultureInfo.InvariantCulture, " now {0:F2}", GapTo(m, 1 - s, false, sd.fj[f, 3].position, sd.fj[f, 4].position, r, out x1, out x2) * 100f); }
        }
        if (dbg != null && dbg.Length > 0) Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[SURF] t {0:F2} m{1}", t, m.slot) + dbg);
    }


    // (A clamp of the finger / thumb joints to SIFAS's own range, -arcfingerlim, was removed 2026-11-19: off since 2026-11-18,
    // it was the only thing turning finger joints away from the arcade, 100-174 deg folds and 476 of 516 pops on 10003,
    // measure/work/pose_vs_arc.py. NativeLimits still clamps the neck, NeckFix. Its hinge path for finger joints, HingeFold,
    // was removed 2026-11-24 as dead code: the neck is never a hinge (typical spans 40 / 30 deg); git 70aee57 has it.)
    // r = swing * twist, twist about local x (the bone): returns (twist, swing rotation vector y, z) in degrees
    static Vector3 TwistSwing(Quaternion r)
    {
        if (r.w < 0f) r = new Quaternion(-r.x, -r.y, -r.z, -r.w);
        float tw = 2f * Mathf.Atan2(r.x, r.w) * Mathf.Rad2Deg;
        float tn = Mathf.Sqrt(r.x * r.x + r.w * r.w); if (tn < 1e-6f) return Vector3.zero;
        var s = r * Quaternion.Inverse(new Quaternion(r.x / tn, 0f, 0f, r.w / tn));
        if (s.w < 0f) s = new Quaternion(-s.x, -s.y, -s.z, -s.w);
        float a = 2f * Mathf.Acos(Mathf.Clamp(s.w, -1f, 1f)), sn = Mathf.Sqrt(Mathf.Max(1f - s.w * s.w, 1e-12f));
        return new Vector3(tw, s.y / sn * a * Mathf.Rad2Deg, s.z / sn * a * Mathf.Rad2Deg);
    }
    static Quaternion Limit(Quaternion local, float[] L, float m)
    {
        var mean = new Quaternion(L[0], L[1], L[2], L[3]);
        var r = Quaternion.Inverse(mean) * local;
        if (Mathf.Sqrt(r.x * r.x + r.w * r.w) < 1e-6f) return local;
        var ts = TwistSwing(r); float tw = ts.x, sy = ts.y, sz = ts.z;
        float tw2 = Mathf.Clamp(tw, L[4] - m, L[5] + m), sy2 = Mathf.Clamp(sy, L[6] - m, L[7] + m), sz2 = Mathf.Clamp(sz, L[8] - m, L[9] + m);
        if (tw2 == tw && sy2 == sy && sz2 == sz) return local;
        float sa = Mathf.Sqrt(sy2 * sy2 + sz2 * sz2);
        var sw = sa > 1e-4f ? Quaternion.AngleAxis(sa, new Vector3(0f, sy2 / sa, sz2 / sa)) : Quaternion.identity;
        return mean * (sw * Quaternion.AngleAxis(tw2, Vector3.right));
    }
    static void FingerClear(Member m, int s, int i0, int i1, float a)
    {
        // Baked only: the need of the whole song, widened and smoothed (BakeHands), so it is never less than the frame needs,
        // starts before the contact and changes no faster than the window allows. No state, same at any frame rate. No bake = no
        // finger layer (the live eased path used before, removed 2026-11-19, held a ring finger open for 3 frames and then let
        // it go 36 deg in one: Bokutachi c9 25.98 s, measure/work/bone_trace.py). A side with no opening at either neighbouring
        // frame is skipped before its snapshot (AUDIT_FABLE 8: the layer acts on very few frames; the result is the same).
        var sd = m.side[s];
        if (!sd.palmOk || sd.openS == null) return;
        bool any = false;
        for (int f = 1; f < 5 && !any; f++) any = sd.openS[f][i0] > 0f || sd.openS[f][i1] > 0f;
        if (!any) return;
        Quaternion pr; HandSnap(sd, sd.snap, 0, out pr);
        for (int f = 1; f < 5; f++)
        {
            Vector3 axis; float curl; var j2 = sd.fj[f, 2];
            float want = FingerNeedP(sd, sd.snap, 0, s, f, out axis, out curl);
            if (want < 0f) continue;
            float open = Mathf.Min(curl, Mathf.Lerp(sd.openS[f][i0], sd.openS[f][i1], a));
            if (open > 1e-3f) j2.rotation = Quaternion.AngleAxis(-open, axis) * j2.rotation;
        }
    }

    void BakeHands(Member m, string cacheFile)   // cacheFile: the bake cache (cNN.hands), null = none
    {
        if ((fingerClear <= 0f && thumbClear <= 0f) || m.handL == null || m.handR == null) return;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        // the hand bones and everything under them, in m.order (parents first); the same per-bone steps as LateUpdate
        var hb = m.order.Where(b => m.bones[b].t.IsChildOf(m.handL) || m.bones[b].t.IsChildOf(m.handR)).ToArray();
        var restL = hb.Select(b => m.bones[b].t.localRotation).ToArray();
        System.Action<int> pose = f =>
        {
            foreach (int b in hb) { var bn = m.bones[b]; bn.t.rotation = Q(m, f, b) * bn.align * bn.rest; }
        };
        int F = m.frames;
        var PS = new Vector3[2][]; var PR = new Quaternion[2][]; var PT = new Quaternion[2][];
        for (int s = 0; s < 2; s++) if (m.side[s].palmOk) { PS[s] = new Vector3[F * HP]; PR[s] = new Quaternion[F]; PT[s] = new Quaternion[F]; }
        // Loading (user 2026-11-21): the hand points of every arcade frame are computed on the worker thread from a copy of
        // the hand hierarchy (HandFk), which took ~150 ms per member here on the main thread (~1.3 s for nine). HandFk checks
        // itself against the Transforms on the last frame (left posed there, as before); a mismatch: as before.
        var fk = HandFk.Build(this, m, hb, pose);
        if (fk == null)
            for (int i = 0; i < F; i++)   // main thread: pose the hands on every arcade frame and keep the points
            {
                pose(i);
                for (int s = 0; s < 2; s++) if (PS[s] != null) { HandSnap(m.side[s], PS[s], i * HP, out PR[s][i]); PT[s][i] = m.side[s].has[0, 1] ? m.side[s].fj[0, 1].rotation : Quaternion.identity; }
            }
        // back to rest: the hands were left posed on the last frame, and ArcHd.InitRetarget (arcade outfits, right after
        // Attach) reads the SIFAS rest from these bones (it measured 40-61 deg thumb errors from the posed ones)
        for (int i = 0; i < hb.Length; i++) m.bones[hb[i]].t.localRotation = restL[i];
        long snapMs = sw.ElapsedMilliseconds;
        // main thread (merge round, agent D): BakeSource calls Resources.Load / Application.buildGUID, main-thread-only Unity
        // API; it was first read inside BakeKey on the bake workers (9 at once, no lock). Read once here, the workers get the
        // cached string. The cache folder needs Application.dataPath, also read here.
        if (BakeSource == null) throw new System.InvalidOperationException("no bake source");
        cacheFile = cacheFile == null ? null : BakeCachePath(cacheFile);
        // the math on a worker thread; LateUpdate waits on bakeEv before it first plays this member
        m.bakeEv = new System.Threading.ManualResetEvent(false);
        System.Threading.ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                if (fk != null) { long t0 = sw.ElapsedMilliseconds; fk.Run(PS, PR, PT, F); Debug.Log("[ARC] member " + m.slot + ": hand poses computed in " + (sw.ElapsedMilliseconds - t0) + " ms (worker)"); }
                byte[] key = BakeKey(m, PS, PR, PT, F); string cf = bakeCacheMode == "0" || cacheFile == null ? null : BakeSlot(cacheFile, key);
                if (cf != null && bakeCacheMode != "verify" && BakeLoad(m, cf, key, F))
                    Debug.Log(string.Format("[ARC] member {0}: hands from the bake cache in {1} ms (poses {2} ms on the main thread)", m.slot, sw.ElapsedMilliseconds, snapMs));
                else
                {
                    BakeHandsMath(m, PS, PR, PT, F, sw, snapMs);
                    if (cf != null && bakeCacheMode == "verify") Debug.Log("[ARC] member " + m.slot + ": bake cache verify: " + BakeVerify(m, cf, key, F));
                    else if (cf != null) BakeSave(m, cf, key, F);
                }
            }
            catch (System.Exception e) { Debug.LogError("[ARC] member " + m.slot + " hand bake failed, no finger / thumb layers: " + e); m.side[0].openS = m.side[1].openS = null; m.side[0].thumbX = m.side[1].thumbX = null; m.side[0].thumbZ = m.side[1].thumbZ = null; m.side[0].thumbB = m.side[1].thumbB = null; m.side[0].thumbA = m.side[1].thumbA = null; }
            finally { m.bakeEv.Set(); }
        });
    }

    static string BakeCachePath(string cacheFile)   // main thread (Application.dataPath)
    {
        var root = GameDir.Root;   // player: the exe's folder; editor: the project folder
        if (Application.isEditor) return Path.Combine(root, "Library", "BakeCache", Path.GetFileName(Path.GetDirectoryName(cacheFile)), Path.GetFileName(cacheFile));
        // player: <exe>/BakeCache, or %LOCALAPPDATA%\SifasRemaster\BakeCache when the exe folder cannot be written (user 12-09
        // audit, ship.md #5: under Program Files every write failed and the hands were baked again at every load)
        return Path.Combine(MvApp.WritableDir("BakeCache"), Path.GetFileName(Path.GetDirectoryName(cacheFile)), Path.GetFileName(cacheFile));
    }

    // Upper-arm twist bone (the arcade kataX_02 was copied before). SIFAS's own clips follow one rule:
    // ArmRoll twist against the arm = k x (arm twist against the shoulder) + c. The copied arcade bone was 11.6 deg rms off it
    // (max 24; Honoka L arm, Snow halation).
    // Fitted on all 9 members, both arms, SIFAS clips of Snow halation (slope -0.50, c -3.7 / +4.2) and WATER BLUE NEW WORLD
    // (-0.46, -6.1 / +5.3), ~2000 samples per arm, r 0.92-0.98. The constant flips sign on the right arm (mirror).
    static readonly float[] armRollK = { -0.48f, -0.48f }, armRollC = { -4.9f, 4.8f };   // [Left, Right]
    static void ArmRollFix(Member m, int s, int i0, int i1, float a)
    {
        var sd = m.side[s]; Bone sh = sd.sh, arm = sd.arm, roll = sd.aroll, fa = sd.fa;
        if (sh == null || arm == null || roll == null || fa == null) return;
        var seg = fa.t.position - arm.t.position;
        float tw = Branch(TwistDeg(sh, arm, (Quaternion.Inverse(sh.t.rotation) * seg).normalized), sd.armRef, i0, i1, a);
        var ua = (Quaternion.Inverse(arm.t.rotation) * seg).normalized;
        roll.t.rotation = arm.t.rotation * Quaternion.AngleAxis(armRollK[s] * tw + armRollC[s], ua) * (Quaternion.Inverse(arm.rest) * roll.rest);
    }

    bool[] ldTd = new bool[0], ldFd = new bool[0]; string[] ldS = new string[0];   // LateUpdate: per-member diag state between its two passes
    void LateUpdate()
    {
        if (director == null) return;
        double t = director.time;
        int nm = members.Count;
        if (ldTd.Length < nm) { ldTd = new bool[nm]; ldFd = new bool[nm]; ldS = new string[nm * 4]; }
        for (int mi = 0; mi < nm; mi++)
        {
            var m = members[mi];
            if (m.bakeEv != null) { m.bakeEv.WaitOne(); m.bakeEv.Close(); m.bakeEv = null; }   // BakeHands still running: wait once
            double fr = (t + Offset) * m.fps;
            if (fr < 0) fr = 0; if (fr > m.frames - 1) fr = m.frames - 1;
            int i0 = (int)fr, i1 = Mathf.Min(i0 + 1, m.frames - 1); float a = (float)(fr - i0);
            m.ci0 = i0; m.ci1 = i1; m.ca = a;
            var hp = Vector3.Lerp(m.hipsPos[i0], m.hipsPos[i1], a);
            if (posArc) m.hips.position = PlaceXZ(hp, hp.y * m.scale);
            else { var p = m.hips.position; m.hips.position = new Vector3(p.x, hp.y * m.scale, p.z); }
            // The member's "Move" node (what the stage's member spotlights and light shafts follow, PortSpotLight /
            // PortSpotLightShaft) stays on the SIFAS clip's path; with the arcade formation the lights stood where the clip's
            // member would be (on a borrowed stage another song's: Daydream Warrior 91370 19 s, a pink shaft on an empty spot).
            // Move goes under the hips (x / z), the hips keep their place.
            if (posArc && m.move != null)
            {
                var hw = m.hips.position; var mp = m.move.position;
                m.move.position = new Vector3(hw.x, mp.y, hw.z); m.hips.position = hw;
            }
            // -arctwistdiag: forearm roll and wrist twist (deg vs rest, about the forearm axis) of the first member's left arm,
            // as the SIFAS clip poses it (before the override) and as the arcade retarget leaves it, every 0.5 s
            bool td = twistDiag && t >= m.twistNext;
            string sif = td ? TwistInfo(m) : null, sifR = td ? TwistInfo(m, "Right") : null;
            bool fd = fingerDiag && Time.frameCount % 15 == 0;
            string fsL = fd ? FingerInfo(m, "Left") : null, fsR = fd ? FingerInfo(m, "Right") : null;
            foreach (var s in m.stretch) s.Key.localPosition = s.Value;   // B1 again, in case the SIFAS clip writes positions
            foreach (int b in m.order)
            {
                var bn = m.bones[b];
                var q = Quaternion.Slerp(Q(m, i0, b), Q(m, i1, b), a);
                bn.cur = q; bn.t.rotation = q * bn.align * bn.rest;
            }
            if (m.sBone != null) for (int k = 0; k < m.sN; k++) m.sBone[k].t.localScale = m.sRest[k];   // last frame's finger scale off (applied last, below)
            SpineSpread(m);   // chest world kept, so everything above it is unchanged
            SpineRoot(m, i0, i1, a);   // the arcade's spine-root translation: the upper body moves, no rotation changes
            NeckFix(m);
            foreach (int b in m.order)
                if (m.bones[b].clav) ArmKeep(m, m.bones[b], Quaternion.Slerp(Q(m, i0, b), Q(m, i1, b), a));
            Ground(m, i0, i1, a, t);
            LegSpacing(m, i0, i1, a);
            m.preOk = false;
            if (m.anc != null) Contact(m, i0, i1, a, t);
            ldTd[mi] = td; ldFd[mi] = fd; ldS[mi * 4] = sif; ldS[mi * 4 + 1] = sifR; ldS[mi * 4 + 2] = fsL; ldS[mi * 4 + 3] = fsR;
        }
        // every member's Contact targets are known: hands on another girl's hand share their moves (ContactPair), then the rest
        // of the chain runs per member as before
        ContactPair();
        for (int mi = 0; mi < nm; mi++)
        {
            var m = members[mi]; int i0 = m.ci0, i1 = m.ci1; float a = m.ca; double fr = (t + Offset) * m.fps;
            if (fr < 0) fr = 0; if (fr > m.frames - 1) fr = m.frames - 1;
            bool td = ldTd[mi], fd = ldFd[mi]; string sif = ldS[mi * 4], sifR = ldS[mi * 4 + 1], fsL = ldS[mi * 4 + 2], fsR = ldS[mi * 4 + 3];
            if (m.preOk) ContactApply(m, t, pairW.Count > 2 * mi ? pairW[2 * mi] : 0f, pairW.Count > 2 * mi + 1 ? pairW[2 * mi + 1] : 0f);
            // finger fixes are hand-local (a wrist move that keeps the hand's rotation does not change them), so they go first and
            // the hand-gap check sees the final fingers; the twist bones come after every IK move of Arm / ForeArm
            if (fingerClear > 0f) { FingerClear(m, 0, i0, i1, a); FingerClear(m, 1, i0, i1, a); }
            if (pressGap > 0f) PalmPress(m, t);
            if (thumbClear > 0f) { ThumbClear(m, 0, i0, i1, a); ThumbClear(m, 1, i0, i1, a); }
            if (gapNear > 0f) SurfGap(m, t);
            if (handGap > 0f) HandSep(m, t);
            ArmRollFix(m, 0, i0, i1, a); ArmRollFix(m, 1, i0, i1, a);
            RollFix(m, 0, i0, i1, a); RollFix(m, 1, i0, i1, a);
            // finger scale last: the layers above keep working on the unscaled SIFAS fingers they were measured and gated on
            // (finger_scale/NOTES.md: applied first, HandSep and the hand bake reacted to the reshaped tips, 11060 c108 palm
            // 9 -> 73, 10008 c8 pinky opened up to 43 deg more); the scale only reshapes the fingers they leave
            if (m.sBone != null) ApplyScale(m, i0, i1, a);
            DumpFrame(m, t, fr);   // -arcdumprig: the pose as finally applied this frame
            if (fd) Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[FINGER] t={0:F2} m{1} L sifas {2} | arc {3} || R sifas {4} | arc {5}", t, m.slot, fsL, FingerInfo(m, "Left"), fsR, FingerInfo(m, "Right")));
            if (td)
            {
                m.twistNext = t + 0.5;
                Debug.Log(string.Format("[TWIST] t {0:F1} m{3} L sifas {1} | arcade {2}", t, sif, TwistInfo(m), m.slot));
                Debug.Log(string.Format("[TWIST] t {0:F1} m{3} R sifas {1} | arcade {2}", t, sifR, TwistInfo(m, "Right"), m.slot));
            }
        }
    }

    void Ground(Member m, int i0, int i1, float a, double t)
    {
            if (m.footL == null || m.footR == null) return;
            // Grounding: the SIFAS legs differ in proportion, so after the rotations move the whole body
            // up/down until the lower foot sits as high above its rest height as the arcade's lower foot does (scaled).
            var aL = Vector3.Lerp(m.feet[i0 * 2], m.feet[i1 * 2], a); var aR = Vector3.Lerp(m.feet[i0 * 2 + 1], m.feet[i1 * 2 + 1], a);
            float arcLow = Mathf.Min(aL.y, aR.y), sifLow = Mathf.Min(m.footL.position.y, m.footR.position.y) - m.floorY;
            float target = m.restFootY + (arcLow - m.arcFootY) * m.scale, dy = target - sifLow;
            // Under an arcade outfit the drawn legs are the arcade's own pose (ArcHd.ArcK) hung from these hips (+ the shoe sole
            // lift), so the drawn feet stand on the floor exactly when the hips stay at the arcade's height x scale. Grounding the
            // hidden SIFAS legs (other proportions) moved the whole drawn outfit with them: Honoka d023 in 10025 (user 12-09,
            // heels in the floor) -2.2 .. +1.8 cm against the arcade, the same offset on hips, feet and toes
            // (notes/overnight/agents_1209/heel/sole.py)
            if (m.arcLegs) dy = m.floorY + Vector3.Lerp(m.hipsPos[i0], m.hipsPos[i1], a).y * m.scale - m.hips.position.y;
            m.hips.position += new Vector3(0f, dy, 0f);
            if (diag && m.DiagDue(t) > 0f)
            {
                // horizontal foot error against the arcade foot (scaled): what shows up as sliding when it changes while a foot is planted
                var pL = PlaceXZ(aL, 0f); var pR = PlaceXZ(aR, 0f);
                float eL = Vector2.Distance(new Vector2(m.footL.position.x, m.footL.position.z), new Vector2(pL.x, pL.z));
                float eR = Vector2.Distance(new Vector2(m.footR.position.x, m.footR.position.z), new Vector2(pR.x, pR.z));
                Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[ARCDIAG] t={0:F2} m{1} dy={2:F3} footErrXZ L={3:F3} R={4:F3} arcLowFoot={5:F3}", t, m.slot, dy, eL, eR, arcLow - m.arcFootY));
            }
    }
}

// -arccam: arcade BSCM camera on the MainCamera rig (the rig looks down -Z like the BSCM camera; the lens child is turned 180).
[DefaultExecutionOrder(-900)]
public class ArcCam : MonoBehaviour
{
    PlayableDirector director; Transform rig; LLAS.Scene.Live.Components.LiveCoreCameraWork work; PostFX post;
    int frames; float fps; float[] d;

    public static void Attach(GameObject host, PlayableDirector director, Transform rig, LLAS.Scene.Live.Components.LiveCoreCameraWork work, PostFX post, string file)
    {
        if (!File.Exists(file)) { Debug.LogError("[ARC] no camera file " + file); return; }
        // the file is read and checked before the component exists: a bad file used to leave an ArcCam with no data (and Live
        // set) until the end of the frame, and a negative frame count threw in ReadBytes (audit 2026-11-28 #18)
        int frames; float fps; float[] d; bool[] shotEnd = null;
        using (var r = new BinaryReader(File.OpenRead(file), System.Text.Encoding.ASCII))
        {
            long len = r.BaseStream.Length;
            int ver = len >= 16 && new string(r.ReadChars(4)) == "ARCC" ? r.ReadInt32() : -1;
            if (ver != 1 && ver != 2) { Debug.LogError("[ARC] bad camera file " + file); return; }
            frames = r.ReadInt32(); fps = r.ReadSingle();
            if (frames <= 0 || !(fps > 0f) || 32L * frames > len - r.BaseStream.Position) { Debug.LogError("[ARC] truncated or bad camera file " + file + " (" + frames + " frames)"); return; }
            var bytes = r.ReadBytes(frames * 8 * 4);
            d = new float[frames * 8];
            System.Buffer.BlockCopy(bytes, 0, d, 0, bytes.Length);
            long left = len - r.BaseStream.Position;
            if (ver == 2 && left >= 4)   // the arcade's own cut marks: last frame of each shot before a cut
            {
                int n = r.ReadInt32();
                if (n >= 0 && left - 4 >= 4L * n)
                {
                    shotEnd = new bool[frames];
                    for (int k = 0; k < n; k++) { int f = r.ReadInt32(); if (f >= 0 && f < frames) shotEnd[f] = true; }
                }
            }
            if (ver == 2 && shotEnd == null) Debug.LogWarning("[ARC] camera file " + file + ": cut marks missing or truncated, cuts found by thresholds");
        }
        var c = host.AddComponent<ArcCam>();
        c.director = director; c.rig = rig; c.work = work; c.post = post; Live = c;
        c.frames = frames; c.fps = fps; c.d = d; c.shotEnd = shotEnd;
        c.LoadDof(file);
        c.LoadInterest(file);
        c.FindCuts();
        Application.onBeforeRender += c.BeforeRender;
        Debug.Log("[ARC] camera: " + c.frames + " frames from " + Path.GetFileName(file) + ", offset " + ArcDance.Offset + " s, scale " + ArcDance.WorldScale.ToString("F4"));
    }

    void OnDestroy()
    {
        if (Live == this) Live = null; Application.onBeforeRender -= BeforeRender; if (camDump != null) { camDump.Close(); camDump = null; }
        foreach (var s in flareObj.Values) if (s.mesh != null) Destroy(s.mesh);
        foreach (var t in flareTex.Values) if (t != null) Destroy(t);
        foreach (var fm in flareMat.Values) if (fm != null) Destroy(fm);
    }
    // the arcade camera in charge (LiveEffects then skips the SIFAS timeline's LiveCameraOffset, which is made for SIFAS's own shots)
    public static ArcCam Live;
    public static bool Driving { get { return Live != null && Live.isActiveAndEnabled; } }

    // -arcdumpcam <file.csv>: the camera as applied, every rendered frame (director time, dance-clock frame, rig position,
    // rotation, vertical fov), to check the placement and that no frame is blended across a cut (measure/compare/cam_check.py)
    System.IO.StreamWriter camDump; bool camDumpTried;
    void DumpCam(double fr, Vector3 p, Quaternion q, float fov)
    {
        if (!camDumpTried)
        {
            camDumpTried = true; var f = ArcDance.Arg("-arcdumpcam");
            if (!string.IsNullOrEmpty(f))
                try { camDump = new System.IO.StreamWriter(f, false); camDump.WriteLine("t,frame,px,py,pz,qx,qy,qz,qw,fov,place_s,place_ox,place_oz,height_s"); }
                catch (System.Exception e) { Debug.LogError("[ARC] -arcdumpcam off: " + e.Message); camDump = null; }
        }
        if (camDump == null) return;
        var ic = System.Globalization.CultureInfo.InvariantCulture;
        camDump.WriteLine(string.Format(ic, "{0:R},{1:R},{2:R},{3:R},{4:R},{5:R},{6:R},{7:R},{8:R},{9:R},{10:R},{11:R},{12:R},{13:R}", director.time, fr, p.x, p.y, p.z, q.x, q.y, q.z, q.w, fov,
            ArcDance.PlaceS, ArcDance.PlaceO.x, ArcDance.PlaceO.y, ArcDance.WorldScale));
    }

    void LateUpdate()
    {
        if (director == null || rig == null) return;
        double fr = (director.time + ArcDance.Offset) * fps;
        if (fr < 0) fr = 0; if (fr > frames - 1) fr = frames - 1;
        int i0 = (int)fr, i1 = Mathf.Min(i0 + 1, frames - 1); float a = (float)(fr - i0);
        if (shotEnd != null && shotEnd[i0]) i1 = i0;   // the arcade shows whole frames at a cut: never blend into the next shot
        int k0 = i0 * 8, k1 = i1 * 8;
        var p = Vector3.Lerp(new Vector3(d[k0], d[k0 + 1], d[k0 + 2]), new Vector3(d[k1], d[k1 + 1], d[k1 + 2]), a);
        var q = Quaternion.Slerp(new Quaternion(d[k0 + 3], d[k0 + 4], d[k0 + 5], d[k0 + 6]), new Quaternion(d[k1 + 3], d[k1 + 4], d[k1 + 5], d[k1 + 6]), a);
        rig.position = ArcDance.PlaceXZ(p, p.y * ArcDance.WorldScale);   // same x/z transform as the formation (ArcPlace.cs), height by body scale
        rig.rotation = q;
        if (work != null) work.clipFov = Mathf.Lerp(d[k0 + 7], d[k1 + 7], a);   // LiveCoreCameraWork.LateUpdate (order 0) applies it
        DumpCam(fr, rig.position, rig.rotation, Mathf.Lerp(d[k0 + 7], d[k1 + 7], a));
        CameraModes.GameCameraMoved();   // a custom camera mode puts its own pose back on before the later scripts read the camera
        // -arcdiag shot log runs in BeforeRender: here the dance pose and the main camera are not final yet (it missed framed heads)
    }

    // -arcdiag: every 0.25 s, who the arcade camera frames (heads in view, nearest first) and who sings at that moment
    double shotNext;
    void ShotDiag()
    {
        double t = director.time; if (t < shotNext) return; shotNext = t + 0.25;
        var cam = Camera.main; if (cam == null) return;
        var faces = FindObjectsByType<MemberFacial>(FindObjectsSortMode.InstanceID).Where(f => !ArcDance.Hidden(f.transform)).ToArray();
        var inView = new List<KeyValuePair<float, MemberFacial>>();
        foreach (var f in faces)
        {
            if (f.EyeRoot == null) continue;
            var v = cam.WorldToViewportPoint(f.EyeRoot.position);
            if (v.z > 0.2f && v.x > 0.05f && v.x < 0.95f && v.y > 0.05f && v.y < 1.0f) inView.Add(new KeyValuePair<float, MemberFacial>(v.z, f));
        }
        var shown = string.Join(",", inView.OrderBy(x => x.Key).Select(x => x.Value.Position + ":" + x.Key.ToString("F1")).ToArray());
        var sing = string.Join(",", faces.Where(f => f.SingingAt(t)).Select(f => f.Position.ToString()).OrderBy(s => s).ToArray());
        Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[ARCSHOT] t={0:F2} shown={1} singing={2}", t, shown, sing));
    }

    // Arcade DOF: the camera timeline (scene_0020_000_default.btlb) switches a far blur on (record 105: far start, far full,
    // strength) and off (109) in camera frames. Records decoded in notes/arcade_test/stage_fx/0020_records.csv; the frames land
    // exactly on BSCM camera cuts (checked for 0020 and 1330: every on/off frame is a cut mark, except mid-shot re-records).
    // Played with the SIFAS DOF pass in its far-only mode (PostFX.arcFar): no blur before far start, linear in view depth to
    // the strength at far full (the exe's DOF runs in mode 1, view-space depth from mModelCameraProjInverse, FUN_140304270);
    // focus on a member: record 106, auto-focus below (2026-11-26).
    // ll3.exe (notes/arcade_decomp, FUN_140142c30 record switch -> FUN_140143ef0, FUN_140144b50 interpolator): 105 sets the
    // target (far start, far full, strength) reached over its duration with an easing curve, starting from the current values
    // (an unfinished ramp included); switching on from off takes the new start / full at once and ramps only the strength.
    // 109 ramps the strength to 0 over its own duration. The exe clamps far start above the near full (0.01 m default) and
    // far full above far start + 0.0001 m. Duration unit: frames [data: cues on 60 fps camera frames, 0020 f3005 40 frames].
    // Near DOF (2026-11-25): 107 = the same setter for the near side (FUN_140144280: near full, near start, strength, duration,
    // curve; its own from / current / target state), 111 = near off, 110 = far off, 109 = both off (cases 0x6f / 0x6e / 0x6d
    // in FUN_140142c30). The per-frame update FUN_140143680 hands the filter near full, near start, near strength, far start,
    // far full, far strength; FUN_140304270 clamps near full >= 0.0001, near start > near full, far start > near start, far
    // full > far start (near distances in front of far ones, blur full at near full and closer, none from near start on).
    // Auto-focus (2026-11-26): 106 = both setters on at once with distances taken from a member (case 0x6a: member id into
    // 0xf00, far offsets into 0xf08 / 0xf0c, near offset into 0xf10 / 0xf14, far strength, near strength, duration, curve).
    // FUN_140143da0 measures camera to the member's root-motion node (the node FUN_1400d3dc0 zeroes; here her Move node) and
    // adds the offsets; FUN_140143680 does it every frame: far target = (d + far a off, d + far b off), near target = (0,
    // d + near off); a running ramp keeps its start values and moves towards the tracked target, a finished one snaps to it. The
    // far setter takes the tracked distances at once when it switches on (FUN_140143ef0 calls FUN_140143da0 first), the near one
    // starts from 0 0. 105 / 107 / 109 end the tracking (0xf00 = 0), 110 / 111 keep it. Verb: auto (arc_dof.py).
    // dofcue_ verbs: on / off (far, 109 both), near / nearoff / faroff, auto, focus, nearclip, and the stage line (arc_dof.py).
    // Stage default DOF (2026-11-29, notes/arcade_coverage/camera): the song's fixed arcade stage gives the filter defaults
    // (light_data dofData, FUN_14025f570; 'stage' line), on from the song start. Per side FUN_140143680 hands the filter the
    // record's distances while that side's record is on (0xf4f near / 0xf50 far), else the stage's, and strength = stage k + record
    // k clamped 0..1. Each setter call (143ef0 far, 144280 near) fades that side's stage k linearly over the cue's duration, from its
    // previous target, to 0 (on) or back to the stage k (off); an off keeps the stage interpolator's elapsed time (only an on zeroes
    // it). A song without a stage line (stage picked by the player) has no stage DOF; a side's record distances then stay in use
    // after its off, as before.
    // Interest DOF (record 112, 'focus <on> <value>'): sets 0xf4e / 0xf48 and resets all four interpolators to the stage defaults
    // (FUN_140142000: record k 0, flags off). While on, fov >= 20 deg gives the stage defaults; else d = camera eye to the camera
    // .bmarc's Camera_Interest node (<music>.arci, arc_dance.py), s = min(1, (20 - fov) / 12) x value, near (0, d - 1, 0.7 s), far
    // (d + 1, d + 5, 0.7 s), strengths clamped 0..1 (s_camera_common_env_datas). No interest node: the filter keeps what it had.
    // Cues 105-111 met while it is on are wiped by the next 112's reset, so they are skipped here.
    struct DofCue { public int f; public bool on, near, both, auto, focus; public float a, b, k, dur; public int curve, mem; public float nOff, nk; }
    readonly List<DofCue> dofs = new List<DofCue>();
    float[] stageDof;   // near full, near start, near k, far start, far full, far k (arcade m); null = no fixed stage
    float[] interest;   // .arci: Camera_Interest per camera frame (x, y, z, Unity space, arcade m); null = none
    readonly List<KeyValuePair<int, float>> nearClips = new List<KeyValuePair<int, float>>();   // records 130 / 131 (frame, arcade m)
    float nearClipBase = -1f;
    readonly float[] dofVals = new float[6];   // BeforeRender scratch: the six filter values (FilterAt order)
    float dofLogAt;
    static readonly bool focusDiag = ArcDance.Arg("-arcfocusdiag") != null;   // TEST: [ARCFOCUS] once per auto cue
    readonly HashSet<int> focusLogged = new HashSet<int>();
    // FUN_1400c81f0 + table 0x5984c0: 0 linear, 1 ease-in (1 - cos), 2 ease-out (sin), 3 ease-in-out
    static float DofEase(float u, int curve)
    {
        u = Mathf.Clamp01(u); const float h = Mathf.PI * 0.5f;
        switch (curve)
        {
            case 1: return 1f - Mathf.Cos(u * h);
            case 2: return Mathf.Cos((1f - u) * h);
            case 3: return u < 0.5f ? (1f - Mathf.Cos(2f * u * h)) * 0.5f : Mathf.Cos((2f - 2f * u) * h) * 0.5f + 0.5f;
            default: return u;
        }
    }
    // one DOF side (near = false: far) at camera frame fr: that side's cues up to fr replayed (few per song). set = the side's
    // on flag (the exe's 0xf4f / 0xf50: the last setter call was an on); clamps are applied by the caller (BeforeRender)
    // Auto-focus distances are the member's distance at the frame the exe measures it (FocusDistAt, from the camera and dance
    // tracks): FUN_1401426e0 runs each frame's records first (FUN_140142850 -> the event timeline FUN_1402fe0d0 -> the record
    // switch) and then FUN_140143680, which re-targets a tracked side. So an auto cue's own setter and its first re-target use
    // its frame; a later cue finds the target of the frame before it (the last re-target), and a cue that ends the tracking
    // (105 / 107 / 109) leaves both sides' targets frozen there (audit 2026-11-30 #3; before, the near target was left at 0 0
    // for any later cue and the far one followed the member past the end of the tracking).
    // sk: that side's stage strength now (0 without a stage line); focus / focusV: record 112's on flag and value at fr.
    bool DofAt(double fr, bool near, out float a, out float b, out float k, out bool set, out float sk, out bool focus, out float focusV)
    {
        bool on = false; float fa = 0, fb = 0, fk = 0, ta = 0, tb = 0, tk = 0, t0 = 0, dur = 0; int curve = 0;
        int mem = 0; float oa = 0, ob = 0, dist;
        // the stage strength interpolator of this side (0xe00 near / 0xe40 far): from, to, duration, elapsed time at frame sAt
        float sK = stageDof != null ? stageDof[near ? 2 : 5] : 0f, sFrom = sK, sTo = sK, sDur = 0f, sTime = 0f; int sAt = 0;
        focus = false; focusV = 0f;
        foreach (var c in dofs)
        {
            if (c.f > fr) break;
            if (c.focus)
            {   // FUN_140142000: record sides back to off with strength 0, stage sides to the stage values, nothing running
                focus = c.on; focusV = c.k;
                on = false; fa = fb = ta = tb = fk = tk = 0f; t0 = c.f; dur = 0f; curve = 0;
                sFrom = sTo = sK; sDur = 0f; sTime = 0f; sAt = c.f;
                continue;
            }
            if (focus) continue;   // wiped by the next 112 (its reset), never seen by the filter
            if (c.both || c.auto || c.near == near)
            {   // this side's setter is called: the stage strength fades to 0 (on) or back (off), linear, from its last target
                float el = sDur > 0f ? Mathf.Min(sDur, sTime + (c.f - sAt)) : sTime;
                bool sOn = c.on;
                sFrom = sTo; sTo = sOn ? 0f : sK; sDur = Mathf.Max(0f, c.dur); sTime = sOn ? 0f : el; sAt = c.f;
            }
            // a tracked side's target as FUN_140143680 left it on the frame before this cue (far (d + far a off, d + far b off),
            // near (0, d + near off)); a running ramp keeps its start values, a finished one is at the target either way
            if (mem != 0 && FocusDistAt(mem, c.f - 1, out dist)) { ta = near ? 0f : dist + oa; tb = dist + ob; }
            // the tracked member (0xf00) is one field for both sides: 105 / 107 / 109 end the tracking of both, so this runs before
            // the side filter (a far-only on after an auto cue used to leave the near side tracking, audit 2026-11-28 #9)
            if (!c.auto && (c.on || c.both)) mem = 0;
            if (!c.both && !c.auto && c.near != near) continue;
            float u = dur > 0f ? DofEase((c.f - t0) / dur, curve) : 1f;   // the value where this cue finds it
            float ca = Mathf.Lerp(fa, ta, u), cb = Mathf.Lerp(fb, tb, u), ck = Mathf.Lerp(fk, tk, u);
            if (c.auto)
            {
                mem = c.mem; oa = near ? 0f : c.a; ob = near ? c.nOff : c.b;
                bool distOk = FocusDistAt(mem, c.f, out dist);
                if (focusDiag && focusLogged.Add(c.f))   // TEST: the record 106 distance at the cue frame (arcade m; the exe's 143da0 return value)
                    Debug.Log("[ARCFOCUS] auto cue frame " + c.f + " member " + mem + (distOk ? " distance " + dist.ToString("F5", System.Globalization.CultureInfo.InvariantCulture) + " arcade m" : " no point"));
                // case 0x6a calls both setters with 0 0. The far one (FUN_140143ef0) measures the member first and, switching on,
                // starts from those distances; the near one (FUN_140144280) starts from 0 0 when it switches on (else from where
                // it is). The same frame's FUN_140143680 then sets the targets from the member: far (d + a off, d + b off), near
                // (0, d + near off). No member found: the setters' own 0 0 stay.
                float na = near ? 0f : (distOk ? dist + oa : 0f), nb = near ? 0f : (distOk ? dist + ob : 0f);
                bool snap = !on || c.dur <= 0f;
                fa = snap ? na : ca; fb = snap ? nb : cb; fk = ck; tk = near ? c.nk : c.k; on = true;
                ta = na; tb = distOk ? dist + ob : 0f;
            }
            else
            {
                // (105 / 107 / 109 ended the tracking above; 110 / 111 keep it)
                if (c.on) { fa = on ? ca : c.a; fb = on ? cb : c.b; fk = ck; ta = c.a; tb = c.b; tk = c.k; on = true; }
                else { fa = ta; fb = tb; fk = ck; tk = 0f; on = false; }   // off: start / full snap to the last target, strength to 0
            }
            t0 = c.f; dur = c.dur; curve = c.curve;
        }
        float v = dur > 0f ? DofEase((float)(fr - t0) / dur, curve) : 1f;
        if (mem != 0)
        {   // FUN_140143680: the target follows the member every frame (a member not found leaves it where it was)
            if (FocusDistAt(mem, fr, out dist)) { ta = near ? 0f : dist + oa; tb = dist + ob; if (v >= 1f) { fa = ta; fb = tb; } }   // near target (0, d + near off)
        }
        a = Mathf.Lerp(fa, ta, v); b = Mathf.Lerp(fb, tb, v); k = Mathf.Lerp(fk, tk, v);   // record strength; the caller clamps the sum 0..1
        set = on;
        float st = sDur > 0f ? Mathf.Clamp(sTime + (float)(fr - sAt), 0f, sDur) : 0f;
        sk = sDur > 0f ? Mathf.Lerp(sFrom, sTo, st / sDur) : sTo;
        return k > 1e-4f;
    }

    // the camera at frame fr as LateUpdate places it (arcade m, Unity axes) and its vertical fov; never blended across a cut
    void CamAt(double fr, out int i0, out int i1, out float t, out Vector3 p, out float fov)
    {
        if (fr < 0) fr = 0; if (fr > frames - 1) fr = frames - 1;
        i0 = (int)fr; i1 = Mathf.Min(i0 + 1, frames - 1); t = (float)(fr - i0);
        if (shotEnd != null && shotEnd[i0]) i1 = i0;
        int k0 = i0 * 8, k1 = i1 * 8;
        p = Vector3.Lerp(new Vector3(d[k0], d[k0 + 1], d[k0 + 2]), new Vector3(d[k1], d[k1 + 1], d[k1 + 2]), t);
        fov = Mathf.Lerp(d[k0 + 7], d[k1 + 7], t);
    }

    // record 112 on (FUN_140143680, 0xf4e set): the six filter values from the Camera_Interest node, or the stage defaults at
    // fov >= 20 deg (s_camera_common_env_datas: 20, 8, 0.7, 0.7, 1, 5, -1). false = no interest node: the filter is left as it was.
    bool InterestDof(double fr, float value, float[] o)
    {
        if (interest == null) return false;
        int i0, i1; float t, fov; Vector3 eye; CamAt(fr, out i0, out i1, out t, out eye, out fov);
        if (fov >= 20f)
        {
            for (int j = 0; j < 6; j++) o[j] = stageDof != null ? stageDof[j] : 0f;
            return true;
        }
        var ip = Vector3.Lerp(new Vector3(interest[i0 * 3], interest[i0 * 3 + 1], interest[i0 * 3 + 2]), new Vector3(interest[i1 * 3], interest[i1 * 3 + 1], interest[i1 * 3 + 2]), t);
        float dd = Vector3.Distance(ip, eye);
        float s = Mathf.Min(1f, (20f - fov) / (20f - 8f)) * value;
        o[0] = 0f; o[1] = dd - 1f; o[2] = Mathf.Clamp01(0.7f * s);
        o[3] = dd + 1f; o[4] = dd + 5f; o[5] = Mathf.Clamp01(0.7f * s);
        return true;
    }

    // .arci (arc_dance.py export_interest): "ARCI", v1, frames, frames x 3 f32; must match the .arcc's frame count
    void LoadInterest(string camFile)
    {
        var f = Path.Combine(Path.GetDirectoryName(camFile), Path.GetFileNameWithoutExtension(camFile) + ".arci");
        if (!File.Exists(f)) return;
        using (var r = new BinaryReader(File.OpenRead(f), System.Text.Encoding.ASCII))
        {
            long len = r.BaseStream.Length;
            int ver = len >= 12 && new string(r.ReadChars(4)) == "ARCI" ? r.ReadInt32() : -1;
            int n = ver == 1 ? r.ReadInt32() : -1;
            if (ver != 1 || n != frames || len != 12 + 12L * n) { Debug.LogError("[ARC] bad interest file " + f + " (version " + ver + ", " + n + " frames, camera " + frames + ")"); return; }
            var bytes = r.ReadBytes(n * 12);
            interest = new float[n * 3];
            System.Buffer.BlockCopy(bytes, 0, interest, 0, bytes.Length);
        }
        Debug.Log("[ARC] camera interest node: " + frames + " frames");
    }

    // camera to the member's root point in arcade metres (x / z placed with PlaceS, height with WorldScale: ArcPlace.cs)
    // at camera frame fr: the camera as LateUpdate places it (CamAt) and the member's root point from her dance track at the
    // same clock (ArcDance.FocusPointAt), so a cue's distance does not depend on the frame played now (seek-safe)
    bool FocusDistAt(int id, double fr, out float dist)
    {
        dist = 0f; Vector3 p;
        if (fps <= 0f || !ArcDance.FocusPointAt(id, System.Math.Max(0.0, fr) / fps, out p)) return false;
        int i0, i1; float t, fov; Vector3 eye; CamAt(fr, out i0, out i1, out t, out eye, out fov);
        var w = ArcDance.PlaceXZ(eye, eye.y * ArcDance.WorldScale) - p;
        dist = new Vector3(w.x / ArcDance.PlaceS, w.y / ArcDance.WorldScale, w.z / ArcDance.PlaceS).magnitude;
        return true;
    }

    public static List<string> DofFor(string camFile)
    {
        // dofcue_ (arc_dof.py cue format); the older dof_ window files are for players built before it and are not read
        var f = Path.Combine(Path.GetDirectoryName(camFile), "dofcue_" + Path.GetFileNameWithoutExtension(camFile) + ".txt");
        return File.Exists(f) ? File.ReadAllLines(f).Where(l => l.Trim().Length > 0 && !l.StartsWith("#")).ToList() : new List<string>();
    }

    void LoadDof(string camFile)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var lines = DofFor(camFile);
        string texDir = Path.GetDirectoryName(camFile);
        // -arcstage: the song's stage DOF and flare lines (arc_dof.py, its catalog stage) give way to the chosen stage's
        // (ArcStageModel.DofLines, arc_stage_show.py: the stage's dofstage_<music>.txt, else stagelink.json + songs/dofsong_<music>.txt);
        // the camera's own DOF / focus / near clip cues stay
        List<string> ov; string ovDir, ovSrc;
        if (ArcStageModel.DofLines(Path.GetFileNameWithoutExtension(camFile), out ov, out ovDir, out ovSrc))
        {
            System.Func<string, bool> stageLinked = l => { var q = l.Split(new[] { ' ', '\t' }, System.StringSplitOptions.RemoveEmptyEntries);
                return q.Length > 0 && (q[0] == "stage" || q[0] == "flaretex" || q.Length > 1 && (q[1] == "flare" || q[1] == "flareoff")); };
            lines = lines.Where(l => !stageLinked(l)).Concat(ov).ToList();
            texDir = ovDir;
            Debug.Log("[ARCSTAGE] DOF / flare lines of the stage: " + ovSrc);
        }
        foreach (var l in lines)
        {
            // arc_dof.py: "<frame> on|near <start|full> <full|start> <strength> <duration> <curve>" / "<frame> off|nearoff|faroff <duration>"
            // (any run of spaces / tabs separates; a line that does not parse is skipped with an error, as an unknown verb is:
            // a double space or a short line used to throw and end the MV load, audit 2026-11-28 #2)
            var p = l.Split(new[] { ' ', '\t' }, System.StringSplitOptions.RemoveEmptyEntries);
            try
            {
                if (p.Length >= 7 && (p[1] == "on" || p[1] == "near"))
                    dofs.Add(new DofCue { f = int.Parse(p[0], inv), on = true, near = p[1] == "near", a = float.Parse(p[2], inv), b = float.Parse(p[3], inv), k = float.Parse(p[4], inv), dur = float.Parse(p[5], inv), curve = int.Parse(p[6], inv) });
                else if (p.Length >= 10 && p[1] == "auto")   // "<frame> auto c<id> <far a off> <far b off> <far k> <near off> <near k> <duration> <curve>"
                    dofs.Add(new DofCue { f = int.Parse(p[0], inv), on = true, auto = true, mem = int.Parse(p[2].TrimStart('c'), inv), a = float.Parse(p[3], inv), b = float.Parse(p[4], inv), k = float.Parse(p[5], inv),
                        nOff = float.Parse(p[6], inv), nk = float.Parse(p[7], inv), dur = float.Parse(p[8], inv), curve = int.Parse(p[9], inv) });
                else if (p.Length >= 3 && (p[1] == "off" || p[1] == "nearoff" || p[1] == "faroff"))
                    dofs.Add(new DofCue { f = int.Parse(p[0], inv), on = false, near = p[1] == "nearoff", both = p[1] == "off", dur = float.Parse(p[2], inv) });
                else if (p.Length >= 4 && p[1] == "focus")   // "<frame> focus <0|1> <value>" (record 112)
                    dofs.Add(new DofCue { f = int.Parse(p[0], inv), focus = true, on = int.Parse(p[2], inv) != 0, k = float.Parse(p[3], inv) });
                else if (p.Length >= 3 && p[1] == "nearclip")   // "<frame> nearclip <m>" (records 130 / 131)
                    nearClips.Add(new KeyValuePair<int, float>(int.Parse(p[0], inv), float.Parse(p[2], inv)));
                else if (p.Length >= 14 && p[1] == "flare")   // "<frame> flare <id> <tex> <RRGGBBAA> <strength> <x> <y> <deg> <hw> <hh> <mode> <scale> <fade>"
                {
                    uint rgba = System.Convert.ToUInt32(p[4], 16);
                    flareCues.Add(new FlareCue { f = int.Parse(p[0], inv), id = int.Parse(p[2], inv), tex = int.Parse(p[3], inv),
                        col = new Color((rgba >> 24) / 255f, ((rgba >> 16) & 0xff) / 255f, ((rgba >> 8) & 0xff) / 255f, (rgba & 0xff) / 255f),
                        strength = float.Parse(p[5], inv), x = float.Parse(p[6], inv), y = float.Parse(p[7], inv), deg = float.Parse(p[8], inv),
                        hw = float.Parse(p[9], inv), hh = float.Parse(p[10], inv), mode = int.Parse(p[11], inv), scale = float.Parse(p[12], inv), dur = float.Parse(p[13], inv) });
                }
                else if (p.Length >= 4 && p[1] == "flareoff")   // "<frame> flareoff <id> <duration>" (record 101)
                    flareCues.Add(new FlareCue { f = int.Parse(p[0], inv), off = true, id = int.Parse(p[2], inv), dur = float.Parse(p[3], inv) });
                else if (p.Length >= 3 && p[0] == "flaretex")   // "flaretex <tex> <png>"
                    flareTexFile[int.Parse(p[1], inv)] = Path.Combine(texDir, p[2]);
                else if (p.Length >= 7 && p[0] == "stage")   // "stage <near full> <near start> <near k> <far start> <far full> <far k>"
                {
                    var s = new float[6];
                    for (int j = 0; j < 6; j++) s[j] = float.Parse(p[j + 1], inv);
                    s[2] = Mathf.Clamp01(s[2]); s[5] = Mathf.Clamp01(s[5]);   // FUN_14025f570 clamps the stage strengths
                    stageDof = s;
                }
                else Debug.LogError("[ARC] bad DOF cue line (old window format? re-export with arc_dof.py): " + l);
            }
            catch (System.FormatException) { Debug.LogError("[ARC] unreadable DOF cue line, skipped: " + l); }
            catch (System.OverflowException) { Debug.LogError("[ARC] unreadable DOF cue line, skipped: " + l); }
        }
        // by frame, the file's order kept within a frame (arc_dof.py writes an off before an on, a 112 where the timeline has it)
        var sorted = dofs.Select((c, i) => new KeyValuePair<int, DofCue>(i, c)).OrderBy(x => x.Value.f).ThenBy(x => x.Key).Select(x => x.Value).ToList();
        dofs.Clear(); dofs.AddRange(sorted);
        nearClips.Sort((x, y) => x.Key.CompareTo(y.Key));
        var fs = flareCues.Select((c, i) => new KeyValuePair<int, FlareCue>(i, c)).OrderBy(x => x.Value.f).ThenBy(x => x.Key).Select(x => x.Value).ToList();
        flareCues.Clear(); flareCues.AddRange(fs);
        Debug.Log("[ARC] camera DOF cues: " + dofs.Count + (stageDof != null ? ", stage DOF " + string.Join(" ", stageDof.Select(x => x.ToString("0.###", inv)).ToArray()) : ", no stage DOF")
            + (nearClips.Count > 0 ? ", near clip cues " + nearClips.Count : "") + (flareCues.Count > 0 ? ", flare cues " + flareCues.Count : ""));
    }

    // Rim light under the arcade camera. SIFAS sets the member rim (colour, strength, sharpness, direction) per SIFAS shot,
    // tuned for its own camera; under arcade shots it changed mid-shot (at SIFAS cuts) and blew out on close/low shots (white
    // streaks on legs and skirts). Here the rim values the SIFAS timeline gives at the start of each ARCADE shot are held for
    // that whole shot, and the strength is lowered (MemberRimLimit.cs).
    readonly List<int> cuts = new List<int>();
    bool[] shotEnd;   // .arcc v2 cut marks; for a v1 file FindCuts fills it from the cuts it finds by thresholds
    void FindCuts()
    {
        cuts.Add(0);
        if (shotEnd != null)
        {
            for (int i = 0; i < frames - 1; i++) if (shotEnd[i]) cuts.Add(i + 1);
            Debug.Log("[ARC] camera cuts (arcade marks): " + cuts.Count);
            return;
        }
        for (int i = 1; i < frames; i++)
        {
            int a = (i - 1) * 8, b = i * 8;
            float dp = new Vector3(d[b] - d[a], d[b + 1] - d[a + 1], d[b + 2] - d[a + 2]).magnitude;
            float dr = Quaternion.Angle(new Quaternion(d[a + 3], d[a + 4], d[a + 5], d[a + 6]), new Quaternion(d[b + 3], d[b + 4], d[b + 5], d[b + 6]));
            if (dp > 0.25f || dr > 8f || Mathf.Abs(d[b + 7] - d[a + 7]) > 4f) cuts.Add(i);
        }
        // the found cuts also stop the camera blend (LateUpdate / CamAt read shotEnd): a v1 file, or a v2 file without its
        // marks, used to interpolate the frame before each cut halfway into the next shot (audit 12-05 DEEP 3.4; every shipped
        // .arcc is v2 with marks, so only such files change)
        shotEnd = new bool[frames];
        for (int j = 1; j < cuts.Count; j++) shotEnd[cuts[j] - 1] = true;
        Debug.Log("[ARC] camera cuts: " + cuts.Count);
    }
    int ShotAt(double fr) { int lo = 0, hi = cuts.Count - 1; while (lo < hi) { int m = (lo + hi + 1) / 2; if (cuts[m] <= fr) lo = m; else hi = m - 1; } return lo; }

    // the rim limit (MemberRimLimit.cs) with the arcade shots: the SIFAS rim of each shot's first frame held for the shot; under
    // Member lighting Smooth (LiveEffectsSmooth.cs) the member rim is already a song-time hold, so each write is taken instead
    readonly MemberRimLimit rimLimit = new MemberRimLimit();
    void RimFix()
    {
        if (director == null) return;
        int shot = ShotAt((director.time + ArcDance.Offset) * fps);
        rimLimit.Apply(Camera.main, shot, LiveEffects.SmoothMemberLight, ArcDance.Arg("-arcdiag") != null ? "shot " + shot + " t=" + director.time.ToString("F2") : null);
    }

    // What FUN_140143680 hands the filter at camera frame fr, a function of the frame (o: near full, near start, near k, far
    // start, far full, far k, arcade m, strengths clamped 0..1; nearSet: the near distances are real ones, a record's, the stage's
    // or record 112's). hold: resolve record 112 without an interest node (one level; the frame it falls back to has no 112 on).
    void FilterAt(double fr, float[] o, out bool nearSet, out bool focus, bool hold)
    {
        float a, b, k, na, nb, nk, sk, snk, fv; bool farSet;
        DofAt(fr, false, out a, out b, out k, out farSet, out sk, out focus, out fv);
        DofAt(fr, true, out na, out nb, out nk, out nearSet, out snk, out _, out _);
        if (focus)
        {   // record 112 on: the interest values (or the stage defaults at fov >= 20)
            nearSet = true;
            if (InterestDof(fr, fv, o)) return;
            // No interest node: while 0xf4e is set FUN_140143680 hands the filter nothing, so it keeps the values of the last
            // frame before: the frame before the 112 that began this run (FUN_1401426e0 runs a frame's records before 143680).
            // Replayed from that frame, not taken from the frame rendered before, so a seek into the run shows the same values
            // as playing through it (audit 2026-11-30 #7). A run from frame 0: nothing handed yet, taken as off.
            double s = FocusRunStart(fr);
            bool f2;
            if (hold && s >= 1) FilterAt(s - 1, o, out nearSet, out f2, false);
            else for (int j = 0; j < 6; j++) o[j] = 0f;
            return;
        }
        // FUN_140143680: per side the record's distances while its record is on, else the stage's; strength stage + record
        if (stageDof != null)
        {
            if (!nearSet) { na = stageDof[0]; nb = stageDof[1]; }
            if (!farSet) { a = stageDof[3]; b = stageDof[4]; }
            nearSet = true;   // the filter always has real near distances (the stage's), far start clamps past them
        }
        o[0] = na; o[1] = nb; o[2] = Mathf.Clamp01(nk + snk); o[3] = a; o[4] = b; o[5] = Mathf.Clamp01(k + sk);   // 143680 clamps both strengths
    }
    // the frame of the 112 on that began the run of 112 on at fr (a later 112 on inside the run resets the interpolators only)
    double FocusRunStart(double fr)
    {
        double s = -1; bool on = false;
        foreach (var c in dofs) { if (c.f > fr) break; if (!c.focus) continue; if (c.on && !on) s = c.f; on = c.on; }
        return s;
    }

    void BeforeRender()
    {
        RimFix();
        if (ArcDance.Arg("-arcdiag") != null) ShotDiag();
        double frd = director != null ? (director.time + ArcDance.Offset) * fps : -1;
        Flares(frd);
        if (post == null) return;
        // on unless -arcdof 0: the cues on the camera frame clock; off (no DOF pass at all) while the strength is 0
        NearClip(frd);
        float a = 0f, b = 0f, k = 0f, na = 0f, nb = 0f, nk = 0f; bool nearSet = false, focus = false;
        if (ArcDance.Arg("-arcdof") != "0")
        {
            var o = dofVals; FilterAt(frd, o, out nearSet, out focus, true);
            na = o[0]; nb = o[1]; nk = o[2]; a = o[3]; b = o[4]; k = o[5];
        }
        // the exe's clamps (FUN_140304270, mode 1): near full >= 0.0001, near start > near full, far start > near start (no stage
        // line and the near side off: the stage default near distances are not known, taken as 0.01 m as before), far full > far start
        na = Mathf.Max(na, 0.0001f); nb = Mathf.Max(nb, na + 0.0001f);
        a = Mathf.Max(a, nearSet ? nb + 0.0001f : 0.0101f); b = Mathf.Max(b, a + 0.0001f);
        bool far = k > 1e-4f, near = nk > 1e-4f, on = far || near;
        if (ArcDance.Arg("-arcdiag") != null && Time.unscaledTime >= dofLogAt)
        {   // TEST: the DOF in use and its distances in world m
            dofLogAt = Time.unscaledTime + 1f;
            Debug.Log("[ARCDOF] t=" + (director != null ? director.time.ToString("F2") : "-") + " frame " + (int)frd + (focus ? " focus" : "") + (!on ? " off" : " far " + (a * ArcDance.PlaceS).ToString("F2")
                + "-" + (b * ArcDance.PlaceS).ToString("F2") + " m, strength " + (far ? k : 0f).ToString("F2") + (near ? ", near " + (na * ArcDance.PlaceS).ToString("F2")
                + "-" + (nb * ArcDance.PlaceS).ToString("F2") + " m, strength " + nk.ToString("F2") : "")));
        }
        if (!on || Camera.main == null) { post.dofOn = false; post.arcFar = false; return; }
        // arcade metres to world: the camera's x/z (and with it the view distance) is placed with PlaceS (ArcPlace.cs)
        post.dofOn = true; post.arcFar = true; post.kernelSize = 1; post.antiAura = true;
        // CUSTOM SIFAS stage (user 12-04, photo 78 and Snow halation): the arcade blends lerp(sharp, blur, strength), and at the
        // cue strengths (0.3 - 0.8) a SIFAS stage's bright lamps and lit trees kept a sharp copy inside their own blurred copy:
        // a halo round each lamp and jagged sharp patches in the blurred trees. SIFAS's own DOF blends fully behind the focus
        // (SIFAS recording sifas-mv-poc/ref/snow_halation_ref.mp4: lamps are soft blobs). On SIFAS stages a cue that is on
        // blends fully; its distances and the arcade blur stay. Arcade stages keep the cue strengths.
        bool full = !ArcStageModel.Built;
        post.farStart = a * ArcDance.PlaceS; post.farFull = b * ArcDance.PlaceS; post.farK = far ? (full ? 1f : k) : 0f;
        post.nearFull = na * ArcDance.PlaceS; post.nearStart = nb * ArcDance.PlaceS; post.nearK = near ? (full ? 1f : nk) : 0f; post.nearSet = nearSet;
    }

    // records 130 / 131 (FUN_140142270): the camera's near clip plane in arcade m (0.1 = the arcade default, set at song start).
    // Played as v x PlaceS while a value other than the default is in force; the default gives the player's own near plane back.
    void NearClip(double fr)
    {
        if (nearClips.Count == 0) return;
        var cam = Camera.main; if (cam == null) return;
        if (nearClipBase < 0f) nearClipBase = cam.nearClipPlane;
        float v = 0.1f;
        foreach (var c in nearClips) { if (c.Key > fr) break; v = c.Value > 0f ? c.Value : 0.1f; }   // <= 0: 0.1 (142270)
        cam.nearClipPlane = Mathf.Approximately(v, 0.1f) ? nearClipBase : v * ArcDance.PlaceS;
    }

    // Flare bands (records 100 / 101, 2026-11-30, notes/arcade_coverage/REPORT.md row 19): ll3::FlareMesh (Task, 0x238 bytes).
    // 100 (FUN_140142c30 / 1401430f0 case 100): an id not yet made gets a FlareMesh (FUN_14011ae50) and a fade-in (FUN_14011b090:
    // fader from its current value to 1 over <fade> frames, at once for 0) and is shown; an id already made is only shown again
    // (no fade, colour and fader kept). 101 (FUN_14011b0e0): duration <= 0 hides it at once (fader kept); else a fade from the current
    // value to 0 over the duration, hidden when done (task update FUN_14011b120). Fader FUN_1400c98c0: time += step, clamped to the
    // duration, value = lerp(from, to, time / duration) (curve 0 = linear); duration 0 keeps the value. Step: the frame step, in
    // camera frames like the DOF durations [not seen: no stock song has a fade, every one has fade 0 and no 101].
    // Placement (FUN_14011b170, every frame): in the camera's frame at view depth 0.5 / tan(fov / 2), centre (x x 0.5 x 16 / 9,
    // y x 0.5): the visible view there is 0.5 high either side of the centre, so y = +-1 is the screen's top / bottom edge. Quad
    // (FUN_14011b890): corners (+-w, +-h, 0), w = scale x half w, h = scale x half h, turned by deg in the image plane, uv (0, 0) at
    // (-w, -h), (1, 1) at (+w, +h) (D3D rows: Unity's v is flipped). Colour (FUN_14011b4d0): stage RGB, alpha A x fade x strength.
    // Draw state and pixel: ArcFlare.shader. The arcade draws it in view 0, layer 9 (2f7fa0: key byte 0 = layer, byte 1 = sort
    // 0xff). bl::gfx::Screen (3091c0) has 17 layers drawn in index order (3097c0); 0..2 are pre-passes (pass bits 0x20 / 0x40 /
    // 0x10, the shadow-caster adds of 2eeaa0), the live scene submits at layer 6 (0x0c06, 119d70) and layer 11 (0x080b ..), so
    // layer 9 comes after layer 6. Night O (12-03, notes/arcade_coverage/night_o): these are the 2 sort-255 GeometryRenderers
    // night N hooked last in layer 9 (stghook mode 15, st104 / st101: the submit chain's caller is 11b586, the return of this
    // draw), after the laser beams (sort 192) and before layer 10 (the spot shafts). So queue FlareQueue = 3009: after the layer-9
    // queues 3000 .. 3002 (ArcStageOrder, ArcStageLasers), before the shafts at 3010 (ArcStageSpots); before PostFX (the post
    // filter is its own pass, 304cf0).
    const int FlareQueue = 3009;
    struct FlareCue { public int f, id, tex, mode; public bool off; public Color col; public float strength, x, y, deg, hw, hh, scale, dur; }
    readonly List<FlareCue> flareCues = new List<FlareCue>();
    readonly Dictionary<int, string> flareTexFile = new Dictionary<int, string>();
    readonly Dictionary<int, Texture2D> flareTex = new Dictionary<int, Texture2D>();
    class FlareState { public FlareCue c; public bool shown; public float from, cur, to, t, dur; public Mesh mesh; public MaterialPropertyBlock mpb; }
    readonly Dictionary<int, FlareState> flareObj = new Dictionary<int, FlareState>();
    readonly Dictionary<int, FlareState> flareLive = new Dictionary<int, FlareState>();   // Flares scratch: the ids made by frame fr
    bool flareOrigLogged = true;
    // one material per blend mode: Unity takes render state (BlendOp / Blend) from the material only, never from a property block
    readonly Dictionary<int, Material> flareMat = new Dictionary<int, Material>(); Shader flareShader; bool flareMatTried;
    // D3D11 rows of 0x140724fb0 (BlendOp, Src, Dst) for the modes DAT_140593790 gives (0, 2, 3, 4); alpha is ADD(INV_DEST_ALPHA, ONE)
    static readonly Dictionary<int, int[]> FlareBlend = new Dictionary<int, int[]> {
        { 0, new[] { (int)UnityEngine.Rendering.BlendOp.Add, (int)UnityEngine.Rendering.BlendMode.SrcAlpha, (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha } },
        { 2, new[] { (int)UnityEngine.Rendering.BlendOp.Add, (int)UnityEngine.Rendering.BlendMode.SrcAlpha, (int)UnityEngine.Rendering.BlendMode.One } },
        { 3, new[] { (int)UnityEngine.Rendering.BlendOp.ReverseSubtract, (int)UnityEngine.Rendering.BlendMode.SrcAlpha, (int)UnityEngine.Rendering.BlendMode.One } },
        { 4, new[] { (int)UnityEngine.Rendering.BlendOp.Add, (int)UnityEngine.Rendering.BlendMode.DstColor, (int)UnityEngine.Rendering.BlendMode.Zero } } };

    static void FlareStep(FlareState s, float dt)
    {
        if (s.dur != 0f)
        {
            s.t = Mathf.Clamp(s.t + dt, 0f, s.dur);
            s.cur = Mathf.Lerp(s.from, s.to, s.t / s.dur);
        }
        if (s.to <= 0f && s.dur <= s.t) s.shown = false;
    }

    void Flares(double fr)
    {
        if (flareCues.Count == 0) return;
        var cam = Camera.main; if (cam == null || fr < 0) return;
        // User 12-03 (91380 on st112, the 2 stage flare lines of dofstage_1380.txt seen as translucent rectangles in the Free
        // camera): the bands sit at fixed screen places framed for the arcade camera's shots, so like the SIFAS shot overlays
        // (LiveEffectsSmooth.ShotOverlays) they show only in the Original camera; Free / Follow / Fixed do not draw them. The cue
        // state below is replayed from the cues every frame, so they come back as they are when the user returns.
        bool orig = CameraModes.CurrentMode == CameraModes.Mode.Original;
        if (orig != flareOrigLogged) { flareOrigLogged = orig; Debug.Log("[ARC] flare bands " + (orig ? "on (Original camera)" : "off (camera " + CameraModes.ModeName(CameraModes.CurrentMode) + ")")); }
        if (!orig) return;
        // the state at frame fr, replayed from the cues (seeking stays right)
        foreach (var s in flareObj.Values) s.shown = false;
        var live = flareLive; live.Clear(); double last = 0;
        foreach (var c in flareCues)
        {
            if (c.f > fr) break;
            foreach (var s in live.Values) FlareStep(s, (float)(c.f - last));
            last = c.f;
            FlareState o;
            if (c.off)
            {
                if (!live.TryGetValue(c.id, out o)) continue;
                if (c.dur <= 0f) { o.shown = false; continue; }
                o.from = o.cur; o.to = 0f; o.t = 0f; o.dur = c.dur;
                continue;
            }
            if (live.TryGetValue(c.id, out o)) { o.shown = true; continue; }
            if (!flareObj.TryGetValue(c.id, out o)) flareObj[c.id] = o = new FlareState { mpb = new MaterialPropertyBlock() };
            o.c = c; o.cur = 0f; o.from = 0f; o.to = 1f; o.t = 0f; o.dur = c.dur; if (c.dur == 0f) o.cur = 1f;
            o.shown = true; live[c.id] = o;
        }
        foreach (var s in live.Values) FlareStep(s, (float)(fr - last));
        if (live.Count == 0) return;
        if (!flareMatTried)
        {
            flareMatTried = true;
            var sh = Resources.Load<Shader>("Shaders/ArcFlare") ?? Shader.Find("Hidden/SifasMV/ArcFlare");
            if (sh == null) Debug.LogError("[ARC] no ArcFlare shader: flare bands not drawn");
            flareShader = sh;
        }
        if (flareShader == null) return;
        int layer = 0; for (int b = 0; b < 32; b++) if ((cam.cullingMask & (1 << b)) != 0) { layer = b; break; }
        float d = 0.5f / Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad), S = ArcDance.PlaceS;
        foreach (var s in live.Values)
        {
            if (!s.shown) continue;
            var c = s.c; int[] bl;
            if (!FlareBlend.TryGetValue(c.mode, out bl)) continue;
            if (s.mesh == null)
            {
                float w = c.scale * c.hw, h = c.scale * c.hh, r = c.deg * 0.017453294f, sn = Mathf.Sin(r), cs = Mathf.Cos(r);
                System.Func<float, float, Vector3> rot = (x, y) => new Vector3(x * cs - y * sn, x * sn + y * cs, 0f);
                s.mesh = new Mesh { name = "ArcFlare" + c.id };
                s.mesh.vertices = new[] { rot(-w, -h), rot(w, -h), rot(-w, h), rot(w, h) };
                s.mesh.uv = new[] { new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, 0), new Vector2(1, 0) };   // D3D (0,0) (1,0) (0,1) (1,1)
                s.mesh.triangles = new[] { 0, 2, 1, 1, 2, 3 };
                s.mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 1e4f);
            }
            s.mpb.SetTexture("_MainTex", FlareTex(c.tex) ?? Texture2D.whiteTexture);
            s.mpb.SetVector("_Mod", new Vector4(c.col.r, c.col.g, c.col.b, c.col.a * s.cur * c.strength));
            Material mat;
            if (!flareMat.TryGetValue(c.mode, out mat))
            {
                flareMat[c.mode] = mat = new Material(flareShader) { name = "ArcFlare" + c.mode, renderQueue = FlareQueue };
                mat.SetFloat("_Op", bl[0]); mat.SetFloat("_Src", bl[1]); mat.SetFloat("_Dst", bl[2]);
            }
            // audit 12-03: 3009 places the bands inside the arcade stage's layer-9 queues (ArcStageOrder / lasers / shafts); a SIFAS
            // stage under the arcade camera has transparents above 3009 that would draw over them (ZTest Always), so there the
            // bands keep the old Overlay 4000 (drawn last).
            int fq = ArcStageOrder.Active ? FlareQueue : 4000;
            if (mat.renderQueue != fq) mat.renderQueue = fq;
            var m = cam.transform.localToWorldMatrix * Matrix4x4.TRS(new Vector3(c.x * 0.5f * 16f / 9f, c.y * 0.5f, d) * S, Quaternion.identity, Vector3.one * S);
            Graphics.DrawMesh(s.mesh, m, mat, layer, cam, 0, s.mpb, false, false);
        }
    }

    Texture2D FlareTex(int n)
    {
        Texture2D tx; if (flareTex.TryGetValue(n, out tx)) return tx;
        flareTex[n] = null; string fn;
        if (n < 0) return null;   // -1: untextured
        if (!flareTexFile.TryGetValue(n, out fn)) { Debug.LogError("[ARC] no flaretex line for flare texture " + n); return null; }
        tx = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        if (!File.Exists(fn) || !tx.LoadImage(File.ReadAllBytes(fn), true)) { Debug.LogError("[ARC] flare texture " + fn + " not read"); Destroy(tx); return null; }
        tx.wrapMode = TextureWrapMode.Clamp; tx.name = Path.GetFileNameWithoutExtension(fn);
        flareTex[n] = tx; return tx;
    }
}
