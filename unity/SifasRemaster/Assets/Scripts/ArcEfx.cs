using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

// Arcade costume effects (bl::efx of ll3.exe) on arcade outfits: the effects the outfit's dress_data attaches (efx_port:
// tools/arcade/efx/efx_export.py writes ArcadeOutfits/_efx/: efx.json, the raw efx entries, textures, models).
//   constraint effects (s_constraint_ef_data): an effect instance that follows a skeleton node (d017 wrist / ankle trails 81,
//     d026 wings 23 / 24, d028 bubbles 26), drawn in the scene;
//   offscreen effects (s_offscreen_ef_data): an effect drawn every frame into a w x h target that replaces texture 0 of the
//     named materials (d017 ribbons: cyber effects 91..99).
// Every formula is the exe's (RVAs in ll3.exe; notes/arcade_coverage/efx_rt/RUNTIME.md, RUNTIME_render.md and
// notes/arcade_coverage/efx_port/PORT.md, which lists what is traced, what is a documented deviation and what is open).
// -arcefxdir <dir>: data
// folder (default ArcadeOutfits/_efx). -arcefxdump <dir> <tick[,tick...]>: write every offscreen target as PNG at those ticks (test aid).
// -arcringlog <file> <tick0> <tick1>: the ring renderer's vertices (local, before the particle matrix) per tick (test aid).
// Time: one arcade frame per 1/60 s of the MV clock (MvPlayer.TraceTime, dt = 1.0 per frame as live, RUNTIME.md 2); pause =
// no step; a seek or a jump of more than 30 frames restarts the effects (fresh random stream) and pre-rolls 120 frames at the
// current pose (deviation: the arcade runs them from costume load). Each instance has its own copy of the shared bl::efx
// random stream, started from the traced initial state and decorrelated per instance (deviation: the arcade's one shared
// stream depends on every effect in the scene, RUNTIME.md 3), so -record runs are deterministic.
[DefaultExecutionOrder(3200)]
public class ArcEfx : MonoBehaviour
{
    static string DataDir { get { var d = CmdArgs.Value("-arcefxdir"); return !string.IsNullOrEmpty(d) ? d : Path.Combine(ArcHd.OutfitDir, "_efx"); } }

    // ---------------------------------------------------------------- efx.json
    [Serializable] class JModel { public string name, file; }
    // texFrom (arc_stage_fx_export.py): per texture record, "" when the effect's own efxa or ef_common.pac has it, else the ids
    // of the stage effects whose tex entry of that name the exporter took ("145,146"); absent in older exports
    // texMips (efx_export.py): per texture record the btx mip level count (0: no texture); absent in older exports (level 0 only)
    [Serializable] class JEff { public int id; public string file; public string[] tex; public int[] texMips; public string[] texFrom; public JModel[] models; }
    [Serializable] class JOff { public int eff, w, h; public string[] mats; public bool missing; }
    [Serializable] class JCon { public int eff; public string node; public int[] rgb; public float[] f; public bool missing; }
    [Serializable] class JOutfit { public string key; public JOff[] off; public JCon[] con; }
    [Serializable] class JIndex { public int v; public JEff[] effects; public JOutfit[] outfits; }
    [Serializable] class JShadeMesh { public string name, mat; }
    [Serializable] class JShade { public int v; public JShadeMesh[] meshes; }

    static JIndex index; static bool indexTried;
    // loaded effects by folder and id (EffKey). Before 12-08 the key was id for DataDir and ~id for every other folder, so the
    // stage folders and _ctrl/efx shared one key per id (audit 12-05 1.4; the exported files of a shared id are byte-identical
    // today, but each folder resolves its own textures and texFrom owners)
    static readonly Dictionary<string, Effect> effects = new Dictionary<string, Effect>();
    static string EffKey(string dir, int id) { return id.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" + dir; }
    static readonly HashSet<string> warned = new HashSet<string>();
    static void WarnOnce(string s) { if (warned.Add(s)) Debug.LogWarning("[ARCEFX] " + s); }

    // ---------------------------------------------------------------- data (file offsets = in-memory ED offset - 0x10)
    struct RV { public float b, a; public uint fl; public float mn, mx; }
    class Curve { public int id, tmode, period, layer; public bool en; public float[] t, v; public int[] ease; }
    class Layer
    {
        public int tex, divU, divV, anim; public uint flags;
        public int animFps, seqLen; public sbyte[] seq;   // +0x10 frames per second (modes 2-4), +0x1c / +0x20 frame order (372490)
        // UV transform (372300 / 372960 / 372860): uv scale +0xc8 and its pivot +0xd0, offsets RV +0x98 / +0xb0 (curves
        // 0x204 / 0x205), sampler words +0xd8 filter / +0xdc mip / +0xe4 / +0xe8 address (see LoadEffect), scroll +0x14 / +0x18
        // and uv rotation velocity +0x54 (the per-update UV step 377730; Check logs them)
        public Vector2 uvScale = Vector2.one, uvPivot = new Vector2(0.5f, 0.5f); public RV uofs, vofs; public int wrapU, wrapV, filt, mip;
        public float scrollU, scrollV;
        public float uvRotVel;   // +0x54: UV rotation velocity (curve 0x203 scales it); 0 in every stage effect with the curve
        public RV rv68, uvRot;   // +0x68 (instance +0xe0) and the UV rotation RV +0x80 (instance +0xb0, degrees, 372960)
        public int rotMode;      // +0x48: 2 = the rotation sign drawn at spawn (372300: -1 when U > 0.5)
    }
    class ED
    {
        public string name; public bool draw; public uint flags;
        public RV life, delay, interval, rate, angle;
        public float distLo, distHi, spawnRnd;
        public int shape, axis; public float radius, inner, ang0, ang1, cone0, cone1; public Vector3 size, shapeScl;
        public RV w, h, d, scale, plife;
        public int space, renderer, planeAxis, bbType; public float minSpeedKill, camPull;
        public Vector3 col0, col1, col2; public RV alpha, rv55c, rv59c; public int colorMode, u57c; public uint colorFlags;
        public int c1Mode; public Vector3 c1A, c1B;   // COLOR1 block (file 0x580 mode, 0x584 / 0x590 colours; 3756f0, 375db0)
        public int blend, flipU, flipV; public Layer[] layers = new Layer[8];
        public uint gravFlags; public Vector3 gravDir; public RV gravForce;
        public Vector3 randAmp; public float randInterval; public RV randForce; public uint fields;
        public int spinAxis, spinCM; public float spinOuter, spinR0, spinR, spinBase, spinMin; public RV spinRV;   // spin field 8 (file 0xf98)
        public RV speed, radial; public Vector3 velScale; public float spdMin, spdMax;
        public RV[] rot = new RV[3], rotVel = new RV[3], pivot = new RV[3];
        public int u11fc, dirAlign, cull; public float sbm;
        public int atFunc, atRef;
        public RV[] tr = new RV[9]; public int[] trMode = new int[5];
        public float[] trT = new float[9];   // file 0x420..0x443: position / rotation (deg) / scale targets of curves 0x400..0x402 (386810)
        public Curve[] curves; public ED[] kids;
        public int texIndex = -1;   // layer 0 texture record
        public string model;        // renderer 5 model name
        public int animSlots;       // renderer 5 model animation slots (none in the exported effects; curve 0x10c modelanimprog drives them)
        public Mesh mesh;           // renderer 5 model, arcade space
        public Material mat;        // per emitter draw state
        public uint memFlags;       // ED+0x94 after the loader fix-up 371b00
        public int layerCls;        // ED+0x4f0 (file +0x4e0): screen layer class, 3735c0 -> emitter+0x594, 374980: < 2 -> layer 8, 2 -> 9, 3 -> 10
        public int stopMode;        // ED+0x11c (Stop 373ac0: 1 / 2 stop emitting)
        // emit direction ED+0x150 (file 0x140) -> emitter+0x57c (cb500 normalise) -> orientation emitter+0x544 (3735c0:
        // identity when it is exactly (0, 0, 1), else 2fcbf0 rotation of Z onto it, not renormalised)
        public Vector3 emitDir; public Vector4 q544 = QId;
        // emitter transform follow modes (386430, called from 3740b0 with emitter+0x28, whose first word 385c60 sets to the
        // transform block ED+0x358): ED+0x454 / 0x458 / 0x45c position / rotation / scale of the parent, ED+0x464 == 1 camera
        // position; file 0x444 / 0x448 / 0x44c / 0x454 (see Parent). File 0x450 (fNone) 4..6: no parent matrix at all.
        public int fPos, fRot, fScl, fCam, fNone;
        public int kidStart;              // ED+0x118 (file 0x108): a child emitter starts at its particle's birth (1, 378940) or death (0, 376770)
        public int preRun;                // ED+0x10c (file 0xfc): frames run when the emitter starts (373a00 -> 353570)
        public int prio;                  // ED+0x4f4 (file 0x4e4): draw priority (sort key 396700)
        public RV accMul, accAdd, accC;   // Accel field (bit 0): 3825e0 / 382640 / 389160
        // Wind field (bit 4, module 74e8b0: 382860 / 382870): flags file 0xf74 (0x100: into the field velocity, else straight
        // onto the position), direction 0xf78 (cb500), force 0xf84, mode 0xf88 (1 / 2 mix in root +0x1c..: root flag 4)
        public uint windFlags; public Vector3 windDir; public float windForce; public int windMode;
        // Reflection field (bit 0x10, module 74e8d8: 383320 / 3834c0): flags file 0xfcc (0x100 rotation factor, 0x200 normal
        // through the space matrix, 0x400 kill on contact), plane point 0xfd0, plane angles 0xfdc (deg), bounce 0xfe8 / 0xfec
        public uint reflFlags; public Vector3 reflPt, reflAng; public float reflK1, reflK2;
        public float lenMin, lenMax;      // ED+0x1244 / 0x1248 (file 0x1234 / 0x1238): stretched billboard length clamp (38e160 type 4)
        public float subFade;             // ED+0x51c (file 0x50c): the emitter's own fade at Stop (373ac0); 0 in every stage effect
        public Texture2D texW;            // layer 0 texture with this emitter's sampler words (LoadEffect)
        // texture layer 1 (two-texture program, 384c30 / 3851c0, efx_more/NOTES.md 8): drawn when it has a texture and flags bit 0
        public bool l1; public Texture2D tex1W; public float amt1, l1Lum; public int l1Mode;
        // ring renderer (renderer 1; 3903f0 / 390c60, particle init 3787f0), ED memory offset = file offset + 0x10:
        // +0x13e4 segments, +0x13e8 rows, +0x13ec angle (deg), +0x13f0 u repeat, +0x13f4 / +0x13f8 radius in / out,
        // +0x13fc v start, +0x1400 v repeat, +0x1404 / +0x1408 height in / out, +0x1414 / +0x1424 / +0x1434 colour in / out /
        // middle (rgba floats), +0x1444 axis mode, +0x1f9c multi-layer vertex
        public int rSeg, rRows, rAxis, rML; public float rAng, rURep, rR0, rR1, rVStart, rVRep, rH0, rH1;
        public Color32 rcIn, rcOut, rcMid;
        // trail renderer (renderer 6; 3897b0 / 389d20 / 3898c0 / 38b190), file offsets: 0x1438 mode, 0x143c subdivisions,
        // 0x1440 v length (flags 0x200000), 0x1444 strips, 0x1448 v start, 0x144c / 0x145c end / start colour (rgba floats)
        public int tMode, tSub, tSeg; public float tVLen, tVStart; public Color32 tcEnd, tcStart;
    }
    class Effect
    {
        public int id, fps; public ED[] em; public Texture2D[] tex; public JEff j; public bool bad; public M34 rd = M34.Id;
        public string dir; public bool own;   // data folder; loaded from a folder other than DataDir (a stage folder)
        public readonly Dictionary<long, Texture2D> wk = new Dictionary<long, Texture2D>();   // TexW variants
    }

    static float F(byte[] b, int o) { return BitConverter.ToSingle(b, o); }
    static int I(byte[] b, int o) { return BitConverter.ToInt32(b, o); }
    static sbyte[] Seq(byte[] b, int o) { var r = new sbyte[32]; for (int i = 0; i < 32; i++) r[i] = (sbyte)b[o + i]; return r; }
    static RV R(byte[] b, int o) { return new RV { b = F(b, o), a = F(b, o + 4), fl = (uint)I(b, o + 12), mn = F(b, o + 16), mx = F(b, o + 20) }; }
    static Vector3 V(byte[] b, int o) { return new Vector3(F(b, o), F(b, o + 4), F(b, o + 8)); }
    // 11c0c0: rgba floats -> RGBA8, each channel the low byte of float(clamp(f, 0, 1) * 0.99609375 + 32768)
    static byte Byte8(float f) { return (byte)(BitConverter.SingleToInt32Bits(f * 0.99609375f + 32768f) & 0xff); }
    static Color32 Pack4(byte[] b, int o)
    {
        return new Color32(Byte8(Mathf.Min(Mathf.Max(F(b, o), 0f), 1f)), Byte8(Mathf.Min(Mathf.Max(F(b, o + 4), 0f), 1f)),
            Byte8(Mathf.Min(Mathf.Max(F(b, o + 8), 0f), 1f)), Byte8(Mathf.Min(Mathf.Max(F(b, o + 12), 0f), 1f)));
    }
    // 259aa0 (2f7510): bytewise (a * b) >> 8, a white side returns the other
    static Color32 ByteMul(Color32 a, Color32 b)
    {
        if (a.r == 255 && a.g == 255 && a.b == 255 && a.a == 255) return b;
        if (b.r == 255 && b.g == 255 && b.b == 255 && b.a == 255) return a;
        return new Color32((byte)(a.r * b.r >> 8), (byte)(a.g * b.g >> 8), (byte)(a.b * b.b >> 8), (byte)(a.a * b.a >> 8));
    }

    static ED ParseEmitter(byte[] d, ref int q, int eid)
    {
        int p = q; var e = new ED();
        int n0 = Array.IndexOf<byte>(d, 0, p, 0x80); e.name = System.Text.Encoding.ASCII.GetString(d, p, Math.Max(0, (n0 < 0 ? p + 0x80 : n0) - p));
        e.draw = d[p + 0x80] != 0; e.flags = (uint)I(d, p + 0x84);
        e.life = R(d, p + 0x9c); e.delay = R(d, p + 0xb4); e.interval = R(d, p + 0xcc); e.rate = R(d, p + 0xe4);
        e.stopMode = I(d, p + 0x10c);   // ED+0x11c (runtime ED = file + 0x10): the emitter's stop mode (373ac0)
        e.distLo = F(d, p + 0x100); e.distHi = F(d, p + 0x104); e.shapeScl = V(d, p + 0x110); e.angle = R(d, p + 0x128);
        e.shape = I(d, p + 0x150); e.axis = I(d, p + 0x154); e.radius = F(d, p + 0x158); e.size = V(d, p + 0x15c);
        e.ang0 = F(d, p + 0x168); e.ang1 = F(d, p + 0x16c); e.cone0 = F(d, p + 0x170); e.cone1 = F(d, p + 0x174);
        e.inner = F(d, p + 0x178); e.spawnRnd = F(d, p + 0x17c);
        for (int i = 0; i < 9; i++) e.tr[i] = R(d, p + 0x348 + 0x18 * i);
        for (int i = 0; i < 5; i++) e.trMode[i] = I(d, p + 0x444 + 4 * i);
        for (int i = 0; i < 9; i++) e.trT[i] = F(d, p + 0x420 + 4 * i);
        e.w = R(d, p + 0x45c); e.h = R(d, p + 0x474); e.d = R(d, p + 0x48c); e.scale = R(d, p + 0x4a4); e.plife = R(d, p + 0x4bc);
        e.space = I(d, p + 0x4d4); e.renderer = I(d, p + 0x4d8); e.planeAxis = I(d, p + 0x4dc); e.bbType = I(d, p + 0x4ec); e.prio = I(d, p + 0x4e4);
        e.camPull = F(d, p + 0x4f0); e.minSpeedKill = F(d, p + 0x508);
        e.layerCls = I(d, p + 0x4e0);
        e.col0 = V(d, p + 0x520); e.col1 = V(d, p + 0x52c); e.alpha = R(d, p + 0x538); e.col2 = V(d, p + 0x550); e.rv55c = R(d, p + 0x55c);
        e.colorMode = I(d, p + 0x574); e.colorFlags = (uint)I(d, p + 0x578); e.u57c = I(d, p + 0x57c); e.rv59c = R(d, p + 0x59c);
        e.c1Mode = I(d, p + 0x580); e.c1A = V(d, p + 0x584); e.c1B = V(d, p + 0x590);
        e.blend = I(d, p + 0x5b4); e.flipU = I(d, p + 0x5b8); e.flipV = I(d, p + 0x5bc);
        for (int i = 0; i < 8; i++)
        {
            int lo = p + 0x5c0 + 0x128 * i;
            e.layers[i] = new Layer { tex = I(d, lo), divU = I(d, lo + 4), divV = I(d, lo + 8), anim = I(d, lo + 0xc), flags = (uint)I(d, lo + 0x50),
                animFps = I(d, lo + 0x10), seqLen = I(d, lo + 0x1c), seq = Seq(d, lo + 0x20),
                uvScale = new Vector2(F(d, lo + 0xc8), F(d, lo + 0xcc)), uvPivot = new Vector2(F(d, lo + 0xd0), F(d, lo + 0xd4)),
                uofs = R(d, lo + 0x98), vofs = R(d, lo + 0xb0), wrapU = I(d, lo + 0xe4), wrapV = I(d, lo + 0xe8), filt = I(d, lo + 0xd8), mip = I(d, lo + 0xdc),
                scrollU = F(d, lo + 0x14), scrollV = F(d, lo + 0x18), uvRotVel = F(d, lo + 0x54),
                rv68 = R(d, lo + 0x68), uvRot = R(d, lo + 0x80), rotMode = I(d, lo + 0x48) };
        }
        e.emitDir = V(d, p + 0x140);
        {
            float l = e.emitDir.magnitude, k = l > 0f ? 1f / l : 0f;
            var n = e.emitDir * k;
            if (n.x == 0f && n.y == 0f && n.z == 1f) e.q544 = QId;
            else if (n.z > 0.99999f) e.q544 = QId;
            else if (n.z < -0.99999f) e.q544 = new Vector4(0f, 1f, 0f, 0f);
            else { float x2 = n.z + n.z + 2f, r = 1f / Mathf.Sqrt(x2); e.q544 = new Vector4(-(r * n.y), r * n.x, 0f, x2 * 0.5f * r); }
        }
        e.fPos = I(d, p + 0x444); e.fRot = I(d, p + 0x448); e.fScl = I(d, p + 0x44c); e.fCam = I(d, p + 0x454); e.fNone = I(d, p + 0x450); e.kidStart = I(d, p + 0x108); e.preRun = I(d, p + 0xfc);
        e.accMul = R(d, p + 0xf04); e.accAdd = R(d, p + 0xf1c); e.accC = R(d, p + 0xf34);
        e.windFlags = (uint)I(d, p + 0xf74); e.windDir = V(d, p + 0xf78); e.windForce = F(d, p + 0xf84); e.windMode = I(d, p + 0xf88);
        e.reflFlags = (uint)I(d, p + 0xfcc); e.reflPt = V(d, p + 0xfd0); e.reflAng = V(d, p + 0xfdc); e.reflK1 = F(d, p + 0xfe8); e.reflK2 = F(d, p + 0xfec);
        e.lenMin = F(d, p + 0x1234); e.lenMax = F(d, p + 0x1238); e.subFade = F(d, p + 0x50c);
        e.gravFlags = (uint)I(d, p + 0xf4c); e.gravDir = V(d, p + 0xf50); e.gravForce = R(d, p + 0xf5c);
        e.randAmp = V(d, p + 0x1050); e.randInterval = F(d, p + 0x105c); e.randForce = R(d, p + 0x1060); e.fields = (uint)I(d, p + 0x10b8);
        e.spinAxis = BitConverter.ToInt16(d, p + 0xf9c); e.spinCM = BitConverter.ToInt16(d, p + 0xf9e); e.spinOuter = F(d, p + 0xfa0); e.spinR0 = F(d, p + 0xfa4);
        e.spinR = F(d, p + 0xfa8); e.spinBase = F(d, p + 0xfac); e.spinMin = F(d, p + 0xfb0); e.spinRV = R(d, p + 0xfb4);
        e.speed = R(d, p + 0x10e0); e.radial = R(d, p + 0x10f8); e.velScale = V(d, p + 0x1110); e.spdMin = F(d, p + 0x111c); e.spdMax = F(d, p + 0x1120);
        for (int i = 0; i < 3; i++) { e.rot[i] = R(d, p + 0x1124 + 0x18 * i); e.rotVel[i] = R(d, p + 0x116c + 0x18 * i); e.pivot[i] = R(d, p + 0x11b4 + 0x18 * i); }
        e.u11fc = I(d, p + 0x11fc); e.dirAlign = I(d, p + 0x1200); e.cull = I(d, p + 0x1204); e.sbm = F(d, p + 0x1230);
        e.atFunc = d[p + 0x1508]; e.atRef = d[p + 0x1509];
        if (e.renderer == 1)
        {
            e.rSeg = I(d, p + 0x13d4); e.rRows = I(d, p + 0x13d8); e.rAng = F(d, p + 0x13dc); e.rURep = F(d, p + 0x13e0);
            e.rR0 = F(d, p + 0x13e4); e.rR1 = F(d, p + 0x13e8); e.rVStart = F(d, p + 0x13ec); e.rVRep = F(d, p + 0x13f0);
            e.rH0 = F(d, p + 0x13f4); e.rH1 = F(d, p + 0x13f8);
            e.rcIn = Pack4(d, p + 0x1404); e.rcOut = Pack4(d, p + 0x1414); e.rcMid = Pack4(d, p + 0x1424);
            e.rAxis = I(d, p + 0x1434);
        }
        if (e.renderer == 6)
        {
            e.tMode = I(d, p + 0x1438); e.tSub = I(d, p + 0x143c); e.tVLen = F(d, p + 0x1440); e.tSeg = I(d, p + 0x1444);
            e.tVStart = F(d, p + 0x1448); e.tcEnd = Pack4(d, p + 0x144c); e.tcStart = Pack4(d, p + 0x145c);
        }
        int n1 = Array.IndexOf<byte>(d, 0, p + 0x1354, 0x80); e.model = System.Text.Encoding.ASCII.GetString(d, p + 0x1354, Math.Max(0, (n1 < 0 ? p + 0x1354 + 0x80 : n1) - p - 0x1354));
        int ncur = I(d, p + 0x1528), nch = I(d, p + 0x152c);
        q = p + 0x1530;
        e.curves = new Curve[ncur];
        for (int c = 0; c < ncur; c++)
        {
            // curve record (efxa.py parse_curve): 0x04 enabled, 0x0c id, 0x14 time mode, 0x18 period, 0x1c key count, keys 16 bytes {magic, t, v, easing}
            var cv = new Curve { en = d[q + 4] != 0, layer = d[q + 5], id = I(d, q + 0xc), tmode = I(d, q + 0x14), period = I(d, q + 0x18) };
            int nk = I(d, q + 0x1c);
            cv.t = new float[nk]; cv.v = new float[nk]; cv.ease = new int[nk];
            for (int k = 0; k < nk; k++) { int ko = q + 0x20 + 16 * k; cv.t[k] = F(d, ko + 4); cv.v[k] = F(d, ko + 8); cv.ease[k] = I(d, ko + 12); }
            q += 0x20 + 16 * nk;
            e.curves[c] = cv;
        }
        if (e.renderer == 5)
        {
            int en = I(d, q), mask = I(d, q + 4); q += 0x10;
            if (en != 0) for (int k = 0; k < 8; k++) if ((mask >> k & 1) != 0) { q += 0x110; e.animSlots++; WarnOnce("ef_" + eid + " " + e.name + ": model animation slot " + k + " (not ported)"); }
        }
        e.kids = new ED[nch];
        for (int c = 0; c < nch; c++) e.kids[c] = ParseEmitter(d, ref q, eid);
        // loader fix-up 371b00 on the in-memory flags: bit4 (orientation by quaternion) unless renderer 3/4 without children and
        // billboard type != 1; bit5 (rotation velocity) when a rotation-velocity RV is not zero (base, or amount without flag 1)
        uint m = e.flags;
        bool r34 = e.renderer == 3 || e.renderer == 4;
        if (r34 && nch <= 0 && e.bbType != 1) m &= ~0x10u; else m |= 0x10u;
        bool rv = false;
        for (int i = 0; i < 3; i++) if (e.rotVel[i].b != 0f || ((e.rotVel[i].fl & 1) == 0 && e.rotVel[i].a != 0f)) rv = true;
        if (rv) m |= 0x20u; else m &= ~0x20u;
        e.memFlags = m;
        e.texIndex = e.layers[0].tex >= 0 && (e.layers[0].flags & 1) != 0 ? e.layers[0].tex : -1;
        // ED+0x1f9c (renderer state +0x8c, not a file field): 384c30 ORs table 0x725500's bit of every used layer (texture >= 0,
        // flags bit 0): layers 2 / 4 / 5 -> 1, 6 / 7 -> 2, 3 -> 4; layers 0 / 1 none. Not 0: the multi-layer vertex path and the
        // "_ml" programs (384d60)
        e.rML = 0;
        for (int i = 2; i < 8; i++) if (e.layers[i].tex >= 0 && (e.layers[i].flags & 1) != 0) e.rML |= i == 3 ? 4 : i >= 6 ? 2 : 1;
        // texture layer 1: a second bound texture (texture count 2) selects the program variant with t1 (hook st104_1090001_d,
        // ef_144 LOGO kirari: PS id 0x12000181, blob work: two samplers, switch on exti0.y). 3851c0: exti0.y = layer 1 +0x4c
        // (blend), ext[3].x = (layer 1 +0xf0 == 0) (luminance bias); the amount TEXCOORD5.x = layer state +0xd8 (372300: file
        // layer +0x58; curve 0x208 on the layer, 376e00 table 377490)
        {
            int l1 = p + 0x5c0 + 0x128;
            e.l1 = e.layers[1].tex >= 0 && (e.layers[1].flags & 1) != 0;
            e.amt1 = F(d, l1 + 0x58); e.l1Mode = I(d, l1 + 0x4c); e.l1Lum = I(d, l1 + 0xf0) == 0 ? 1f : 0f;
        }
        Check(e, eid);
        return e;
    }

    // what the port does not implement: logged once, never silently ignored
    static void Check(ED e, int eid)
    {
        string w = "ef_" + eid + " " + e.name + ": ";
        if ((e.fields & ~0x9fu) != 0) WarnOnce(w + "force fields 0x" + e.fields.ToString("x") + " (only accel 1, gravity 2, wind 4, spin 8, reflection 0x10 and random 0x80 ported)");
        if ((e.fields & 8) != 0 && e.spinCM != 0) WarnOnce(w + "spin centre mode " + e.spinCM + " (quaternion about a matrix axis, 2fc240: not ported)");
        if ((e.fields & 4) != 0 && e.windMode != 0) WarnOnce(w + "wind mode " + e.windMode + " (root wind vector: not ported)");
        if ((e.fields & 0x10) != 0 && (e.reflFlags & 0x200) != 0) WarnOnce(w + "reflection normal through the space matrix (not ported)");
        if (e.subFade > 0f) WarnOnce(w + "emitter fade " + e.subFade + " at stop (ED+0x51c, not ported: no stage effect has one)");
        if (e.stopMode != 0 && e.stopMode != 1 && e.stopMode != 2) WarnOnce(w + "stop mode " + e.stopMode + " (not ported)");
        if (e.renderer < 0 || e.renderer > 6) WarnOnce(w + "renderer " + e.renderer + " (not ported, not drawn)");
        if (e.renderer == 6)
        {
            if (e.tMode != 0) WarnOnce(w + "trail mode " + e.tMode + " (3898c0 modes 1-4: not ported, not drawn)");
            if (e.tSub != 0) WarnOnce(w + "trail subdivisions " + e.tSub + " (Catmull-Rom 31dc10: not ported, not drawn)");
            if ((e.flags & 0x400000) != 0) WarnOnce(w + "trail strips doubled (flags 0x400000: not ported, not drawn)");
            if (e.rML != 0) WarnOnce(w + "trail multi-layer vertices (not ported, not drawn)");
            if (e.space != 0) WarnOnce(w + "trail in space mode " + e.space + " (not ported, not drawn)");
        }
        if (e.renderer == 1)
        {
            if (e.rAxis != 0) WarnOnce(w + "ring axis mode " + e.rAxis + " (not ported: 378cf0 flags 1 + 2fbcf0)");
            if (e.rML != 0) WarnOnce(w + "ring multi-layer vertices (not ported)");
            if (e.rRows > 2) WarnOnce(w + "ring rows " + e.rRows + " (390c60 reads a fourth colour pointer: not ported)");
            if (e.rSeg < 1 || e.rRows < 1) WarnOnce(w + "ring with " + e.rSeg + " segments, " + e.rRows + " rows (not drawn)");
        }
        if ((e.renderer == 3 || e.renderer == 4) && e.bbType != 1 && e.bbType != 2 && e.bbType != 3) WarnOnce(w + "billboard type " + e.bbType + " (not ported: drawn as type 3)");
        if (e.shape != 0 && e.shape != 1 && e.shape != 2 && e.shape != 3) WarnOnce(w + "emitter shape " + e.shape + " (not ported: point)");
        if (e.space > 1) WarnOnce(w + "space mode " + e.space + " (not ported)");
        // 378cf0 turns a direction-aligned particle by arc(normalize(p+0x5c)) (its velocity): nothing without speed
        if (e.kidStart != 0 && e.kidStart != 1) WarnOnce(w + "child start mode " + e.kidStart + " (not ported: never started)");
        if (e.layers[0].wrapU == 6 || e.layers[0].wrapV == 6 || e.layers[0].wrapU < 0 || e.layers[0].wrapU > 6 || e.layers[0].wrapV < 0 || e.layers[0].wrapV > 6)
            WarnOnce(w + "layer 0 address words " + e.layers[0].wrapU + "," + e.layers[0].wrapV + " (border / unknown: clamp)");
        if (!(e.layers[0].filt == 0 && e.layers[0].mip == 0) && !(e.layers[0].filt == 1 && e.layers[0].mip == 1))
            WarnOnce(w + "layer 0 filter words " + e.layers[0].filt + "," + e.layers[0].mip + " (only point 0,0 and linear 1,1 ported: bilinear)");
        if (e.fCam == 1) WarnOnce(w + "camera position as the parent position (follow mode 0x454 = 1, not ported)");
        if (e.fNone >= 4 && e.fNone <= 6) WarnOnce(w + "no parent matrix (0x450 = " + e.fNone + ", not ported)");
        if (e.camPull != 0f) WarnOnce(w + "camera pull " + e.camPull + " (not ported)");
        if (e.u57c != 0 && e.c1Mode > 4) WarnOnce(w + "COLOR1 colour mode " + e.c1Mode + " at spawn (not ported: colour A)");
        if (e.flipU != 0 || e.flipV != 0) WarnOnce(w + "uv flip (not ported)");
        foreach (var c in e.curves)
        {
            if (!c.en) continue;
            bool lay = c.id >= 0x204 && c.id <= 0x208;   // 0x208: the layer amount +0xd8 (377490 table), read only for layer 1 (TEXCOORD5)
            if (c.id == 0x203 && e.layers[0].uvRotVel != 0f) WarnOnce(w + "curve 0x203 with uv rotation velocity " + e.layers[0].uvRotVel + " (not ported)");
            // 0x10c modelanimprog (376e00 -> particle +0x58c, init 1.0 at 37649e): the model animation progress; nothing to animate
            // without a model animation slot (every exported effect with the curve has none)
            if (c.id == 0x10c && e.animSlots == 0) continue;
            if (c.id != 0x000 && !(c.id >= 0x400 && c.id <= 0x40b) && c.id != 0x119 && c.id != 0x118 && c.id != 0x11f && !(c.id >= 0x104 && c.id <= 0x109) && c.id != 0x100 && c.id != 0x101 && c.id != 0x102 && c.id != 0x103 && c.id != 0x10a && c.id != 0x10b && c.id != 0x203 && (c.id < 0x115 || c.id > 0x117) && !lay && (c.id < 0x300 || c.id > 0x30a)
                && !(e.renderer == 1 && c.id >= 0x10d && c.id <= 0x113))
                WarnOnce(w + "curve 0x" + c.id.ToString("x") + " (not ported)");
            // 3768e0 runs a layer's UV step (372960 / 372860, where the 0x204..0x207 curves of that layer act) only for a layer
            // with a texture (>= 0) and flags bit 0: a curve on an unused layer (ef_210's 0x206 / 0x207 on layer 2) does nothing
            if (lay && CurveLayer(c) >= 2 && CurveLayer(c) < 8 && e.layers[CurveLayer(c)].tex >= 0 && (e.layers[CurveLayer(c)].flags & 1) != 0) WarnOnce(w + "curve 0x" + c.id.ToString("x") + " on texture layer " + CurveLayer(c) + " (not ported)");
            for (int k = 1; k < c.ease.Length; k++) if (c.ease[k] != 0 && float.IsNaN(Ease(c.ease[k], 0.5f))) WarnOnce(w + "curve 0x" + c.id.ToString("x") + " easing " + c.ease[k] + " (not ported: linear)");
        }
        // layer 1 sets no multi-layer bit (384c30 table 0x725500): the base program's two-texture variant draws it (ParseEmitter);
        // layers >= 2 would take the multi-layer path
        if (e.l1)
        {
            var L1 = e.layers[1];
            if (e.renderer != 2 && e.renderer != 3 && e.renderer != 4) WarnOnce(w + "texture layer 1 on renderer " + e.renderer + " (not ported: layer 0 only)");
            if (e.l1Mode == 5) WarnOnce(w + "texture layer 1 blend 5 (depth lerp, not ported: blend 4)");
            if (L1.divU * L1.divV >= 2) WarnOnce(w + "texture layer 1 cells " + L1.divU + "x" + L1.divV + " (not ported: whole texture)");
            if (L1.uvRot.b != 0f || L1.uvRot.a != 0f || L1.uvRotVel != 0f) WarnOnce(w + "texture layer 1 uv rotation (not ported)");
        }
        for (int i = 0; i < 8; i++)
        {
            var l = e.layers[i];
            if (i >= 2 && l.tex >= 0 && (l.flags & 1) != 0) WarnOnce(w + "texture layer " + i + " (not ported)");
            if (i == 0 && (l.flags & ~3u) != 0) WarnOnce(w + "layer 0 flags 0x" + l.flags.ToString("x") + " (not ported)");
            if (i == 0 && l.anim > 4 && l.divU * l.divV >= 2) WarnOnce(w + "layer 0 animation mode " + l.anim + " (not ported: frame 0)");
        }
    }

    // dir: the data folder (null: DataDir, the outfit effects); each folder's effects are cached apart (EffKey)
    static Effect LoadEffect(JEff j, string dir = null)
    {
        Effect ef;
        if (dir == null) dir = DataDir;
        var ck = EffKey(dir, j.id);
        if (effects.TryGetValue(ck, out ef)) return ef.bad ? null : ef;
        ef = new Effect { id = j.id, j = j, own = dir != DataDir };
        effects[ck] = ef;
        ef.dir = dir;
        try
        {
            var d = File.ReadAllBytes(Path.Combine(dir, j.file));
            ef.fps = I(d, 0xc);
            // effect header root transform (file = RD offsets): translation 0x90, rotation 0x9c (degrees), scale 0xa8. 352c10:
            // unless all are identity (|x| < 1e-5, scale exactly 1), root+0x1bc bit 1 and root+0x94 = cb630(scale, rotation x
            // pi / 180, translation); 353710 then sets the root world +0x114 = root+0x94 x the instance matrix +0xd4 (cba00), and
            // the axis scales root+0x160 = +0x154 x the header scale. ef_210 scale 0.5 (hook: world 0.128 / 0.125 / 0.5, pre-run
            // particles 0.5); ef_132 translation y 100 (hook efx_more st017_90001: root+0x94 row 3 (0, 100, 0), BG world y
            // -220 + 0.5 x 50 = -195); ef_019 / ef_034 / ef_036 ... rotation x -90 (hook st011_30001: Drop_sakura's world rows).
            {
                var rr = new Vector3(F(d, 0x9c), F(d, 0xa0), F(d, 0xa4));
                ef.rd = rr != Vector3.zero ? Euler(rr.x * 0.017453294f, rr.y * 0.017453294f, rr.z * 0.017453294f) : M34.Id;
                ef.rd.r0 *= F(d, 0xa8); ef.rd.r1 *= F(d, 0xac); ef.rd.r2 *= F(d, 0xb0);
                ef.rd.t = new Vector3(F(d, 0x90), F(d, 0x94), F(d, 0x98));
            }
            int ne = I(d, 0xfc), q = 0x180;
            ef.em = new ED[ne];
            for (int i = 0; i < ne; i++) ef.em[i] = ParseEmitter(d, ref q, j.id);
            ef.tex = new Texture2D[j.tex != null ? j.tex.Length : 0];
            for (int i = 0; i < ef.tex.Length; i++)
            {
                if (string.IsNullOrEmpty(j.tex[i])) continue;
                var t = LoadTex(ef, i, j.tex[i]); t.wrapMode = TextureWrapMode.Clamp; t.filterMode = t.mipmapCount > 1 ? FilterMode.Trilinear : FilterMode.Bilinear;
                ef.tex[i] = t;
            }
            // Layer 0 sampler words (396550 -> renderer slot +0x1a0.., 3967e0 -> texture +0x6c.. with dirty byte +0x68, 3686d0 ->
            // sampler cache 338230 -> SamplerCoreImpl 36bb20 -> CreateSamplerState): +0xd8 filter and +0xdc mip select the D3D11
            // filter from table 725128 (filter * 2 + ((1 << mip) & 0xd ? 0 : 1)): 0,0 MIN_MAG_MIP_POINT, 1,1 MIN_MAG_MIP_LINEAR;
            // +0xe4 / +0xe8 address u / v through table 724f88: 0 WRAP, 1 CLAMP, 2 CLAMP, 3 WRAP, 4 MIRROR, 5 MIRROR_ONCE, 6 BORDER
            // (W always WRAP). Stage effects use 0,0 (bands, ef_184 mosaic: point, the band seams) and 1,1 with 0 / 4; every
            // outfit layer is 1,1 / 0,0 (wrap, linear). Each texture is loaded once per (filter, u, v).
            if (ef.tex.Length > 0)
            {
                foreach (var e in Walk(ef.em))
                    if (e.texIndex >= 0 && e.texIndex < ef.tex.Length && ef.tex[e.texIndex] != null) e.texW = TexW(ef, e.texIndex, e.layers[0]);
                // texture layer 1: its own texture with its own sampler words (396550 binds every used layer's texture)
                foreach (var e in Walk(ef.em))
                {
                    if (!e.l1) continue;
                    var L1 = e.layers[1];
                    if (L1.tex >= ef.tex.Length || ef.tex[L1.tex] == null) { WarnOnce("ef_" + j.id + " " + e.name + ": layer 1 texture " + L1.tex + " unresolved (layer 1 not drawn)"); e.l1 = false; continue; }
                    if (j.texFrom != null && L1.tex < j.texFrom.Length && !string.IsNullOrEmpty(j.texFrom[L1.tex]))
                        WarnOnce("ef_" + j.id + " " + e.name + ": layer 1 texture " + L1.tex + " from another effect (bound as exported; the unbound case is ported for layer 0 only)");
                    e.tex1W = TexW(ef, L1.tex, L1);
                }
            }
            else foreach (var e in Walk(ef.em)) e.l1 = false;
            foreach (var e in Walk(ef.em))
                if (e.renderer == 5)
                {
                    JModel jm = null;
                    if (j.models != null) foreach (var x in j.models) if (x.name == e.model) jm = x;
                    if (jm == null) WarnOnce("ef_" + j.id + " " + e.name + ": model " + e.model + " not exported (not drawn)");
                    else e.mesh = LoadModel(Path.Combine(dir, jm.file));
                }
            Debug.Log("[ARCEFX] loaded ef_" + j.id + ": " + ne + " emitters, renderers " + string.Join(",", Array.ConvertAll(ef.em, x => x.renderer.ToString())) + ", textures " + ef.tex.Length);
            return ef;
        }
        catch (Exception x)
        {
            ef.bad = true; Debug.LogError("[ARCEFX] ef_" + j.id + ": " + x.GetType().Name + ": " + x.Message);
            // the effect stays marked bad (never used): what it loaded before the error goes now
            if (ef.tex != null) foreach (var t in ef.tex) if (t != null) Destroy(t);
            if (ef.em != null) foreach (var e in Walk(ef.em)) { if (e.mesh != null) Destroy(e.mesh); e.texW = null; e.tex1W = null; }
            foreach (var t in ef.wk.Values) if (t != null) Destroy(t);
            ef.wk.Clear(); ef.tex = null; ef.em = null;
            return null;
        }
    }

    // texture <ti> of <ef> with one layer's sampler words (filter, address u / v), loaded once per (texture, point, u, v); loaded
    // again from the file (the textures in ef.tex are not readable, a copy of one has no pixels). Filter 0,0 MIN_MAG_MIP_POINT
    // -> Point; 1,1 MIN_MAG_MIP_LINEAR (hook st104_1090001_md: sampler filter 0x15) -> Trilinear (blends the levels)
    static Texture2D TexW(Effect ef, int ti, Layer L)
    {
        bool point = L.filt == 0 && L.mip == 0;
        long k = ((long)ti << 33) | (point ? 1L << 32 : 0L) | ((long)(L.wrapU & 0xffff) << 16) | (long)(L.wrapV & 0xffff);
        Texture2D tw;
        if (ef.wk.TryGetValue(k, out tw)) return tw;
        tw = LoadTex(ef, ti, ef.j.tex[ti] + "_w" + L.wrapU + L.wrapV + (point ? "p" : ""));
        tw.filterMode = point ? FilterMode.Point : tw.mipmapCount > 1 ? FilterMode.Trilinear : FilterMode.Bilinear;
        tw.wrapModeU = Wrap(L.wrapU); tw.wrapModeV = Wrap(L.wrapV);
        ef.wk[k] = tw;
        return tw;
    }

    // the texture file of record <ti> with the arcade's mip levels (texMips: the btx header's level count, efx_export.py; 0 / 1 /
    // absent: level 0 only). The arcade keeps the stored chain (hook st104_1090001_md: grad / spark_144 / spark_white SRVs with
    // 4 levels), and each stored level is a 2 x 2 box of the level above within the block-compression error (work/mipcheck.py,
    // efx_more NOTES 12): rebuilt here by Apply's box filter (gamma colour space: the stored values are averaged, as there)
    static Texture2D LoadTex(Effect ef, int ti, string name)
    {
        int mips = ef.j.texMips != null && ti < ef.j.texMips.Length ? ef.j.texMips[ti] : 1;
        var src = new Texture2D(2, 2, TextureFormat.RGBA32, false) { name = name };
        src.LoadImage(File.ReadAllBytes(Path.Combine(ef.dir, ef.j.tex[ti])), mips <= 1);
        if (mips <= 1) return src;
        int full = 1; for (int s = Math.Max(src.width, src.height); s > 1; s >>= 1) full++;
        var t = new Texture2D(src.width, src.height, TextureFormat.RGBA32, Math.Min(mips, full), false) { name = name };
        t.SetPixels32(src.GetPixels32()); t.Apply(true, true);
        Destroy(src);
        return t;
    }

    // Does the arcade bind layer-0 texture <ti> of <ef>? 371f90 -> 30fa70 looks a texture record up by name in the resources of
    // the loaded effects; a record in neither the effect's own efxa nor ef_common.pac resolves only through another loaded
    // effect's tex entry (texFrom: the stage effects that have one). Hook efx_more st104_1090001_md (efx_more/NOTES.md 8a):
    // ef_144's kousi / gura1 (owners ef_145 / 146 / 180-185 / 188, none loaded for live 1090001: monitor subs 8 / 11) are
    // not bound: the draws (モニタードット #119, エミッタ#01 #113) sample the texture the previous draw left in slot t0.
    static bool Bound(Effect ef, int ti)
    {
        if (ti < 0) return true;   // the built-in white (396550)
        if (ef.tex == null || ti >= ef.tex.Length || ef.tex[ti] == null) return false;
        var from = ef.j.texFrom != null && ti < ef.j.texFrom.Length ? ef.j.texFrom[ti] : null;
        if (string.IsNullOrEmpty(from)) return true;
        foreach (var s in from.Split(','))
        {
            int id; Effect o;
            if (int.TryParse(s, out id) && effects.TryGetValue(EffKey(ef.dir, id), out o) && !o.bad) return true;
        }
        return false;
    }

    static TextureWrapMode Wrap(int w) { return w == 0 || w == 3 ? TextureWrapMode.Repeat : w == 4 ? TextureWrapMode.Mirror : w == 5 ? TextureWrapMode.MirrorOnce : TextureWrapMode.Clamp; }
    static IEnumerable<ED> Walk(ED[] a) { foreach (var e in a) { if (e == null) continue; yield return e; if (e.kids != null) foreach (var k in Walk(e.kids)) yield return k; } }

    // EFM1 (efx_export.py write_model): arcade model space, D3D uv (v down)
    static Mesh LoadModel(string path)
    {
        using (var r = new BinaryReader(File.OpenRead(path)))
        {
            if (new string(r.ReadChars(4)) != "EFM1") throw new Exception("bad model " + path);
            int ns = r.ReadInt32();
            var pos = new List<Vector3>(); var uv = new List<Vector4>(); var idx = new List<int>();
            for (int s = 0; s < ns; s++)
            {
                int nv = r.ReadInt32(), ni = r.ReadInt32(), b = pos.Count;
                for (int i = 0; i < nv; i++) pos.Add(new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()));
                for (int i = 0; i < nv; i++) { float u = r.ReadSingle(), v = r.ReadSingle(); uv.Add(new Vector4(u, 1f - v, 0f, 0f)); }
                for (int i = 0; i < ni; i++) idx.Add(b + r.ReadInt32());
            }
            var white = new List<Vector4>(); var zero = new List<Vector4>();
            for (int i = 0; i < pos.Count; i++) { white.Add(Vector4.one); zero.Add(Vector4.zero); }
            var m = new Mesh { name = Path.GetFileNameWithoutExtension(path) };
            m.SetVertices(pos); m.SetUVs(0, uv); m.SetUVs(1, white); m.SetUVs(2, zero); m.SetUVs(3, zero);
            m.SetTriangles(idx, 0, true);
            return m;
        }
    }

    // ---------------------------------------------------------------- random (RUNTIME.md 3)
    struct Rng
    {
        public uint x, y, z, w;
        public static Rng Sys() { return new Rng { x = 0x9c4a45dc, y = 0xf9c35e97, z = 0x1dbd8466, w = 0xce69d241 }; }
        public static Rng Seed(uint s)
        {
            uint a = (s ^ (s >> 30)) * 0x6c078965u, b = (a ^ (a >> 30)) * 0x6c078965u + 1, c = (b ^ (b >> 30)) * 0x6c078965u + 2, d = (c ^ (c >> 30)) * 0x6c078965u + 3;
            return new Rng { x = a, y = b, z = c, w = d };
        }
        public float U() { uint t = x ^ (x << 11); x = y; y = z; z = w; w = w ^ (w >> 19) ^ t ^ (t >> 8); return (w >> 16) * 1.5258789e-05f; }
        public float S() { return U() * 2f - 1f; }
    }

    // 373250: value of an RV with a fresh draw (no draw and no clamp when the amount is 0)
    static float RVal(ref RV v, ref Rng g, float bas)
    {
        if (v.a == 0f) return bas;
        float r = g.S();
        float x = bas + ((v.fl & 1) != 0 ? v.a * bas * 0.01f : v.a) * r;
        if ((v.fl & 2) != 0 && x < v.mn) x = v.mn;
        if ((v.fl & 4) != 0 && x > v.mx) x = v.mx;
        return x;
    }
    // 371c40 / 371cc0: a per-particle instance {base, r}; r drawn at init when the amount is not 0, evaluation with clamps
    struct Inst { public float b, r; }
    static void IInit(ref Inst i, ref RV v, ref Rng g) { i.b = v.b; i.r = v.a != 0f ? g.S() : 0f; }
    static void IRedraw(ref Inst i, ref RV v, ref Rng g) { if (v.a != 0f) i.r = g.S(); }
    static float IEval(ref Inst i, ref RV v)
    {
        float x = i.b + ((v.fl & 1) != 0 ? v.a * i.b * 0.01f : v.a) * i.r;
        if ((v.fl & 2) != 0 && x < v.mn) x = v.mn;
        if ((v.fl & 4) != 0 && x > v.mx) x = v.mx;
        return x;
    }

    // 3731e0 + 3730e0 + c81f0: curve value at the particle's age
    static float CurveAt(Curve c, float age, float life)
    {
        float t;
        if (c.tmode == 1) t = c.period > 0 ? age / c.period : 0f;
        else if (c.tmode == 2) t = c.period > 0 ? (float)((int)age % c.period) / c.period : 0f;
        else t = life > 0f ? age / life : 0f;
        return CurveT(c, t);
    }
    static int CurveLayer(Curve c) { return c.layer; }
    // Signed parameters: 3730e0 clamps the value to >= 0 unless byte +0xc of the parameter's descriptor is set. The curve
    // node's descriptor (387690: +0x50 = *(725870 + group * 16) + param * 0x30, static .rdata) read from the binary: signed
    // are group 0 velcoef / radiantcoef / rotvelcoef (0x004..0x006); group 1 velocityscale_x..velocityscale, rotationvelocity_x
    // ..rotationvelocity, modelanimprog (0x104..0x10c), ring_h0 / ring_h1 (0x10f / 0x110), rotationangle_x..z, gravity, wind,
    // spin, spinouter, homing (0x115..0x11c); group 2 velocity_u / _v, uvrotate, uvrotatevelocity, uofs, vofs (0x200..0x205),
    // texextend0 (0x208); group 4 position_x..z, rotation_x..z (0x403..0x408). All others (scale / size, ring radius and
    // alpha, uscl / vscl, colour, alpha, ...) are clamped to >= 0.
    static bool Signed(int id)
    {
        return (id >= 0x004 && id <= 0x006) || (id >= 0x104 && id <= 0x10c) || id == 0x10f || id == 0x110 || (id >= 0x115 && id <= 0x11c)
            || (id >= 0x200 && id <= 0x205) || id == 0x208 || (id >= 0x403 && id <= 0x408);
    }
    // c81f0 easing table 5984c0 (efxa.py EASING order), the segment's end key: 0 linear 2de9c0, 1 sine_in 2f74e0
    // (1 - cos(t pi/2), 31da80), 2 sine_out (cos((1 - t) pi/2)), 3 sine_inout, 10 expo_in (stage-fx, same table), 4 quad_in 2f73e0, 5 quad_out 2f73c0, 6 quad_inout 2f7370, 7 cubic_in 2f7360, 8 cubic_out
    // 2f7330, 9 cubic_inout 2f72e0, 11 expo_out 2f7140, 12 expo_inout 2f7080, 25 step 2f6d00 (0 below 1), 16 / 17 circ_in / _out, 22 back_in. Others: NaN (Check
    // logs them, evaluated linear).
    static float Ease(int k, float t)
    {
        switch (k)
        {
            case 0: return t;
            case 1: return 1f - Mathf.Cos(t * 1.5707964f);
            case 2: return Mathf.Cos((1f - t) * 1.5707964f);   // sine_out
            case 3: return t < 0.5f ? (1f - Mathf.Cos(t * 3.1415927f)) * 0.5f : Mathf.Cos((2f - (t + t)) * 1.5707964f) * 0.5f + 0.5f;   // sine_inout
            case 4: return t * t;
            case 5: return 1f - (1f - t) * (1f - t);
            case 6: { float a = t + t; if (t < 0.5f) return a * a * 0.5f; a = 1f - (a - 1f); return (1f - a * a) * 0.5f + 0.5f; }
            case 7: return t * t * t;
            case 8: { float a = 1f - t; return 1f - a * a * a; }
            case 9: { float a = t + t; if (t < 0.5f) return a * a * a * 0.5f; a = 1f - (a - 1f); return (1f - a * a * a) * 0.5f + 0.5f; }
            case 10: return t != 0f ? Mathf.Pow(2f, (t - 1f) * 10f) : 0f;   // expo_in
            case 11: { float a = 1f - t; return 1f - (a != 0f ? Mathf.Pow(2f, (a - 1f) * 10f) : 0f); }
            case 12:
                {
                    float a = t + t;
                    if (t < 0.5f) return (a != 0f ? Mathf.Pow(2f, (a - 1f) * 10f) : 0f) * 0.5f;
                    float b = 1f - (a - 1f);
                    return (1f - (b != 0f ? Mathf.Pow(2f, (b - 1f) * 10f) : 0f)) * 0.5f + 0.5f;
                }
            case 16: return 1f - Mathf.Sqrt(1f - t * t);   // circ_in 2f72a0 (sqrtf)
            case 17: { float a = 1f - t; return 1f - (1f - Mathf.Sqrt(1f - a * a)); }   // circ_out 2f7260
            case 22: return t * t * (t * 2.70158f - 1.70158f);   // back_in 2f6ee0
            case 25: return t < 1f ? 0f : 1f;
        }
        return float.NaN;   // not ported (Check logs it): linear
    }
    static float CurveT(Curve c, float t)
    {
        int n = c.t.Length; if (n == 0) return 0f;
        float v;
        if (t <= 0f) v = c.v[0];
        else if (t >= 1f) v = c.v[n - 1];
        else
        {
            v = 1f;   // 3730e0: past the last key but below 1 -> 1.0
            for (int k = 1; k < n; k++)
                if (t < c.t[k])
                {
                    float t0 = c.t[k - 1], t1 = c.t[k];
                    float s = t <= t0 ? 0f : t >= t1 ? 1f : (t - t0) / (t1 - t0);
                    if (s > 0f && s < 1f && c.ease[k] != 0) { float es = Ease(c.ease[k], s); if (!float.IsNaN(es)) s = es; }
                    v = c.v[k - 1] + (c.v[k] - c.v[k - 1]) * s;
                    break;
                }
        }
        return v < 0f && !Signed(c.id) ? 0f : v;
    }

    // sin / cos table 31df20 (257 entries of the float of sin / cos(i / 256 * 2pi), lookup by the fixed-point angle)
    static float[] tS, tC;
    static void Table()
    {
        if (tS != null) return;
        tS = new float[257]; tC = new float[257];
        for (int i = 0; i <= 256; i++) { double a = i / 256.0 * 2 * Math.PI; tS[i] = (float)Math.Sin(a); tC[i] = (float)Math.Cos(a); }
    }
    static void SinCos(float rad, out float s, out float c)
    {
        long x = (long)(rad * 683565248f);
        int i = (int)((ulong)x >> 24 & 0xff); float f = (x & 0xffffff) * 5.9604645e-08f;
        s = tS[i] + f * (tS[i + 1] - tS[i]); c = tC[i] + f * (tC[i + 1] - tC[i]);
    }
    // 31de40 / 31dc10: 4-point spline (Hermite with Catmull-Rom tangents) through a 4097-entry table
    static float[] hT;
    static Vector3 Spline(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
    {
        if (hT == null)
        {
            hT = new float[4097 * 4];
            for (int i = 0; i < 4097; i++)
            {
                float u = i * 0.000244141f, u2 = u * u, u3 = u2 * u;
                hT[i * 4] = (u3 + u3) - u2 * 3f + 1f; hT[i * 4 + 1] = u2 * 3f - (u3 + u3); hT[i * 4 + 2] = (u3 - (u2 + u2)) + u; hT[i * 4 + 3] = u3 - u2;
            }
        }
        int k = (int)(uint)(long)(t * 4096f + 0.5f) * 4;
        float h0 = hT[k], h1 = hT[k + 1], h2 = hT[k + 2] * 0.5f, h3 = hT[k + 3] * 0.5f;
        return h0 * p1 + h1 * p2 + h2 * (p2 - p0) + h3 * (p3 - p1);
    }

    // ---------------------------------------------------------------- 3x4 row-vector matrices (arcade convention: v' = v * M)
    struct M34
    {
        public Vector3 r0, r1, r2, t;
        public static readonly M34 Id = new M34 { r0 = new Vector3(1, 0, 0), r1 = new Vector3(0, 1, 0), r2 = new Vector3(0, 0, 1) };
        public Vector3 P(Vector3 v) { return v.x * r0 + v.y * r1 + v.z * r2 + t; }
        public Vector3 D(Vector3 v) { return v.x * r0 + v.y * r1 + v.z * r2; }
        public static M34 Mul(M34 a, M34 b) { return new M34 { r0 = b.D(a.r0), r1 = b.D(a.r1), r2 = b.D(a.r2), t = b.P(a.t) }; }   // a then b
    }
    // ca000 / cdd50: euler (radians) rows
    static M34 Euler(float rx, float ry, float rz)
    {
        float sx = Mathf.Sin(rx), cx = Mathf.Cos(rx), sy = Mathf.Sin(ry), cy = Mathf.Cos(ry), sz = Mathf.Sin(rz), cz = Mathf.Cos(rz);
        return new M34
        {
            r0 = new Vector3(cz * cy, sz * cy, -sy),
            r1 = new Vector3(cz * sx * sy - sz * cx, sz * sx * sy + cz * cx, cy * sx),
            r2 = new Vector3(cz * cx * sy + sz * sx, sz * cx * sy - cz * sx, cy * cx)
        };
    }
    // f4150: quaternion (x, y, z, w) rows (DirectXMath convention, disassembled)
    static M34 QMat(Vector4 q)
    {
        float x = q.x, y = q.y, z = q.z, w = q.w;
        return new M34
        {
            r0 = new Vector3(1f - 2f * (y * y + z * z), 2f * (x * y + w * z), 2f * (x * z - w * y)),
            r1 = new Vector3(2f * (x * y - w * z), 1f - 2f * (z * z + x * x), 2f * (z * y + w * x)),
            r2 = new Vector3(2f * (x * z + w * y), 2f * (z * y - w * x), 1f - 2f * (y * y + x * x))
        };
    }
    // 2fc4f0: euler -> quaternion (roll / pitch / yaw, half angles)
    static Vector4 QEuler(Vector3 a)
    {
        float sx = Mathf.Sin(a.x * 0.5f), cx = Mathf.Cos(a.x * 0.5f), sy = Mathf.Sin(a.y * 0.5f), cy = Mathf.Cos(a.y * 0.5f), sz = Mathf.Sin(a.z * 0.5f), cz = Mathf.Cos(a.z * 0.5f);
        return new Vector4(sx * cy * cz + cx * sy * sz, cx * sy * cz - sx * cy * sz, cx * cy * sz - sx * sy * cz, cx * cy * cz + sx * sy * sz);
    }
    // 2fc3a0 (disassembled, sinf / cosf of the half angles): the spawn cone's euler -> quaternion (signs differ from 2fc4f0)
    static Vector4 QEulerS(Vector3 a)
    {
        float sx = Mathf.Sin(a.x * 0.5f), cx = Mathf.Cos(a.x * 0.5f), sy = Mathf.Sin(a.y * 0.5f), cy = Mathf.Cos(a.y * 0.5f), sz = Mathf.Sin(a.z * 0.5f), cz = Mathf.Cos(a.z * 0.5f);
        return new Vector4(sx * cy * cz - cx * sy * sz, cx * sy * cz + sx * cy * sz, cx * cy * sz - sx * sy * cz, cx * cy * cz + sx * sy * sz);
    }
    // rotation q1 then q2 (DirectXMath XMQuaternionMultiply(q1, q2); 2fc060(out, a, b) = QMul(b, a))
    static Vector4 QMul(Vector4 q1, Vector4 q2)
    {
        return new Vector4(
            q2.w * q1.x + q2.x * q1.w + q2.y * q1.z - q2.z * q1.y,
            q2.w * q1.y - q2.x * q1.z + q2.y * q1.w + q2.z * q1.x,
            q2.w * q1.z + q2.x * q1.y - q2.y * q1.x + q2.z * q1.w,
            q2.w * q1.w - q2.x * q1.x - q2.y * q1.y - q2.z * q1.z);
    }
    static readonly Vector4 QId = new Vector4(0, 0, 0, 1);
    // 2fcbf0: the rotation that turns Z onto the unit vector n (not renormalised)
    static Vector4 Arc(Vector3 n)
    {
        if (n.z > 0.99999f) return QId;
        if (n.z < -0.99999f) return new Vector4(0f, 1f, 0f, 0f);
        float x2 = n.z + n.z + 2f, r = 1f / Mathf.Sqrt(x2);
        return new Vector4(-(r * n.y), r * n.x, 0f, x2 * 0.5f * r);
    }

    // ---------------------------------------------------------------- runtime objects
    class Particle
    {
        public int state;                   // +0x14: 1 alive, 2 dying
        public float dt, life, age, remain, t; public bool dead;   // age block +0x84
        public Vector3 pos, dir, v68, disp; public float speed, spdMul = 1f; public Vector3 vscale, s270;
        public Inst scaleI, wI, hI, dI, alphaI, i55c, i59c; public Inst[] rotVelI = new Inst[3];
        public float s2c0, s2bc;
        public Vector3 rot, rot0, rotAcc, sign; public uint fl488; public Vector4 q244, q254;
        public Vector3 pivot;
        public Vector3 crgb, c1rgb; public float alpha; public float c1a;
        public M34 space;
        public float gAcc, gRate;          // gravity module
        public float windF;                // wind module force +0x318 (382860: ED wind_force; curve 0x119 per update)
        public Inst randI; public float rTimer; public int rCount; public Vector3 rp0, rp1, rp2, rp3, rPrev;   // random module
        public Inst spinI;                                      // spin module +0x18 (3831c0: RV ED+0xfc4)
        public Particle par; public ED ped;                     // the particle whose child emitter made this one, and its ED (colour flags 0x6000)
        public int cell = -1, cyc; public float u0, v0, u1 = 1f, v1 = 1f;
        public Inst accMul, accAdd, accC;                       // Accel field
        public float uofs, vofs, uscl = 1f, vscl = 1f;          // layer 0 UV state (+0x38 / +0x50 / +0x2c / +0x30 of the layer)
        public float su, sv;                                    // layer 0 scroll sums +0x24 / +0x28 (372490), added to the offsets
        public Inst i68, uvRotI; public float uvRotAcc, uvRotSign = 1f;   // layer 0 +0xe0 / +0xb0 instances, rotation sum +0xcc, sign +0xd4
        public float uofs1, vofs1, uscl1 = 1f, vscl1 = 1f, su1, sv1, amt1;  // layer 1 UV state (as layer 0) and its amount +0xd8
        public List<Emitter> kids;                              // child emitters (particle +0x5e0, 378940)
        public bool held;                                       // life over, kept while its child emitters live (3788c0)
        public Vector3 ang, angV;                               // rotation angle curves 0x115..0x117 (+0x20c, its change +0x218)
        public float rotF = 1f, rotC = 1f;                      // rotation factors +0x80 (reflection) and +0x23c (curve 0x10b)
        public float rk0, rk1, rk2; public Vector3 reflN;       // reflection module state (383320: 1, 1, 1; plane normal)
        public float rR0, rR1, rH0, rH1; public Color32 rcIn, rcOut, rcMid;   // ring +0x520..+0x52c, colours +0x530 / +0x534 / +0x538
    }
    class Emitter
    {
        public ED ed; public bool emitting = true;
        public float delayLeft, life, age, remain; public bool lifeInf;
        public float intervalLeft, rate, perFrame, acc; public int intervals; public Inst rateI;
        public M34 world; public Vector3 prevT; public bool havePrev; public Vector3 vel;
        public M34 frameR; public bool hasFR;   // a child emitter: its parent particle's rotation part (KidFrame)
        public List<Particle> ps = new List<Particle>(); public Stack<Particle> pool = new Stack<Particle>();
        // draw buffers
        public Mesh mesh; public Vector3[] vp = new Vector3[0]; public Vector4[] uv, mul, c1, add, dsp, uv1; public int[] idx;
        public MaterialPropertyBlock mpb;   // offscreen draw: slot t0 left by the previous draw (DrawOffscreen, Bound)
        public List<Mesh> mdl = new List<Mesh>();   // renderer 5: one copy of the model per drawn particle (own sort centre)
        public int nQuads;
        public bool kid, started = true;   // a child emitter of a particle (378940); started at its particle's birth or death (378ad0)
        public Particle owner;             // that particle (378bf0 hands its colour block +0xa8 as context +0x18)
        public Vector3 scl = Vector3.one;  // emitter scale +0x214 (row lengths of the world matrix)
        // transform block (emitter +0x28): instance bases +0xf0 + 0x18 i (385c60: the ED values) and the taken position /
        // rotation (deg here, rad there) / scale +0x1c8 / +0x1d4 / +0x1e0, which the curves 0x400..0x40b set (386810)
        public float[] trB = new float[9], trO = new float[9];
        public Inst[] trI = new Inst[9];   // 385c60: the 9 transform value instances (+0xf0 + 0x18 i), r drawn at the emitter's creation
        public int nUpd;                  // +0x588: emitting updates so far (3740b0 zeroes the age at the first)
        public Vector3 pP, pS = Vector3.one; public M34 pR = M34.Id; public int latch;   // the parent's taken position / rotation / scale (+0xc8 / +0xd4 / +0xe0), latched bits +0x210
    }
    class Inst_
    {
        public Effect ef; public Emitter[] em; public Rng sys;
        public bool offscreen; public int w, h; public RenderTexture rt; public CommandBuffer cb;
        public Transform node; public M34 local; public Color32 packed = new Color32(255, 255, 255, 255); public Vector4 fmul = Vector4.one;
        public M34 rootWorld, prevRoot; public bool havePrevRoot, posed;
        public uint seed; public string label; public float U = 1f;
        public Dictionary<ED, Material> l8;   // layer-8 emitters' own material copies (their queue is this instance's place, LayerMat)
        public Color clear = new Color(0.5f, 0.5f, 0.5f, 0f);   // target clear colour (OffscreenEf 11f300: RT object +0xc; stage monitors: 0)
        public MaterialPropertyBlock mpb = new MaterialPropertyBlock();
        public bool stage, paused;   // a stage monitor's effect; frozen while its row does not run (StagePause)
        public Stack<Mesh> meshPool = new Stack<Mesh>();   // child emitters' meshes
        // stage scene instance (StageEffect): world matrix set by its owner every frame; Stop(fade) state 2 (2fb570 / 2fb760)
        public bool sfx, stopping, gone, preRunDue; public M34 stageWorld = M34.Id; public float fFrom, fVal = 1f, fTime, fDur;
    }

    readonly List<Inst_> insts = new List<Inst_>();
    readonly List<UnityEngine.Object> own = new List<UnityEngine.Object>();
    Transform root; long lastTick = long.MinValue; int seenSeek; string key; int slot;
    static Shader shader, surfShader;
    // The scene effects are drawn per camera (Camera.onPreCull, DrawScenes) on the live layer of the member's outfit renderers,
    // and only while one of them is switched on and on a layer that camera renders: a member the MV culls or the user hides
    // (PortCulling moves her renderers to the Invisible layer) takes her effects with her, a member built while culled gets
    // them back when she is shown, and the outfit shot tool (ArcOutfitShots switches the other members' renderers off around
    // its own Render) leaves the other members' effects out too. Before: the body's layer at build time, kept for good.
    // The simulation and the offscreen targets keep running while she is hidden: her effects come back where they would be
    // (no restart, no pre-roll), and an offscreen target is only seen through her own outfit materials, hidden with her.
    Renderer[] outfit = new Renderer[0];
    bool hasScene; int shownLogged = -1;
    static readonly List<ArcEfx> live = new List<ArcEfx>();
    static bool preCullHooked;
    void OnEnable() { if (!live.Contains(this)) live.Add(this); if (!preCullHooked) { preCullHooked = true; Camera.onPreCull += DrawScenes; } }
    void OnDisable() { live.Remove(this); }

    // ---------------------------------------------------------------- attach (ArcHd.Build, after the materials)
    // key: the efx.json outfit, c<girl>_<series>; shade: its material list (arcshade.json). A song's hd folder (Arcade/<live>/hd)
    // holds several models, so neither follows from the folder (tester 12-22: Saint Snow's Snow Paint Memories stayed white)
    public static void Attach(string key, string shade, Transform root, Transform[] nodes, List<KeyValuePair<int, Renderer>> rends, int slotNo)
    {
        if (!indexTried)
        {
            indexTried = true;
            var f = Path.Combine(DataDir, "efx.json");
            if (File.Exists(f)) { index = JsonUtility.FromJson<JIndex>(File.ReadAllText(f)); Debug.Log("[ARCEFX] " + f + ": " + index.effects.Length + " effects, " + index.outfits.Length + " outfits"); }
            else Debug.Log("[ARCEFX] no " + f + ": costume effects off");
        }
        if (index == null) return;
        JOutfit o = null;
        foreach (var x in index.outfits) if (x.key == key) o = x;
        if (o == null) return;
        if (shader == null) shader = Resources.Load<Shader>("Shaders/ArcEfx") ?? Shader.Find("Hidden/SifasMV/ArcEfx");
        if (surfShader == null) surfShader = Resources.Load<Shader>("Shaders/ArcEfxSurface") ?? Shader.Find("Hidden/SifasMV/ArcEfxSurface");
        if (shader == null) { Debug.LogError("[ARCEFX] no ArcEfx shader: costume effects off"); return; }
        Table();
        var c = root.gameObject.AddComponent<ArcEfx>();
        c.root = root; c.key = key; c.slot = slotNo; c.seenSeek = MvPlayer.SeekCount;
        var ol = new List<Renderer>(); foreach (var kv in rends) if (kv.Value != null) ol.Add(kv.Value);
        c.outfit = ol.ToArray();
        var log = new System.Text.StringBuilder("[ARCEFX] member " + slotNo + " " + key + ":");
        int k = 0;
        // one record at a time, validated first; an instance joins insts only once its record's fields are set, and an error
        // in one record drops that record and what it made (never a half-built instance that LateUpdate throws on every frame)
        if (o.con != null)
            foreach (var r in o.con)
            {
                k++;
                if (r.missing) { log.Append(" ef_" + r.eff + " not in ef.pac;"); continue; }
                if (r.rgb == null || r.rgb.Length < 3 || r.f == null || r.f.Length < 11)
                {
                    log.Append(" ef_" + r.eff + " record incomplete (skipped);");
                    Debug.LogError("[ARCEFX] member " + slotNo + " " + key + ": ef_" + r.eff + " record has " + (r.rgb != null ? r.rgb.Length : 0) + " rgb and " + (r.f != null ? r.f.Length : 0) + " float values (3 and 11 needed), skipped");
                    continue;
                }
                Transform n = null;
                foreach (var t in nodes) if (t != null && t.name == r.node) { n = t; break; }
                if (n == null) { log.Append(" ef_" + r.eff + " node " + r.node + " not found (skipped, as the arcade);"); continue; }   // cbca0 skips a record whose node is not found
                Inst_ it = null;
                try
                {
                    it = c.Make(r.eff, key, k); if (it == null) continue;
                    it.node = n;
                    it.packed = new Color32((byte)r.rgb[0], (byte)r.rgb[1], (byte)r.rgb[2], 255);
                    it.fmul = new Vector4(r.f[0], r.f[1], r.f[2], r.f[3]);
                    // record +0x24 offset, +0x30 rotation (deg), +0x3c scale: L = S * R * T(offset) (cd260 mode 3)
                    var L = Euler(r.f[7] * Mathf.Deg2Rad, r.f[8] * Mathf.Deg2Rad, r.f[9] * Mathf.Deg2Rad);
                    float s = r.f[10]; if (s != 1f) { L.r0 *= s; L.r1 *= s; L.r2 *= s; }
                    L.t = new Vector3(r.f[4], r.f[5], r.f[6]);
                    it.local = L;
                    c.insts.Add(it); c.hasScene = true;
                    log.Append(" ef_" + r.eff + "@" + r.node + ";");
                }
                catch (Exception x)
                {
                    c.Drop(it); log.Append(" ef_" + r.eff + " failed (skipped);");
                    Debug.LogError("[ARCEFX] member " + slotNo + " " + key + ": ef_" + r.eff + "@" + r.node + ": " + x.GetType().Name + ": " + x.Message + ", skipped");
                }
            }
        if (o.off != null)
            foreach (var r in o.off)
            {
                k++;
                if (r.missing) { log.Append(" offscreen ef_" + r.eff + " not in ef.pac (material keeps its texture);"); continue; }
                if (r.w <= 0 || r.h <= 0 || r.mats == null)
                {
                    log.Append(" offscreen ef_" + r.eff + " record incomplete (skipped);");
                    Debug.LogError("[ARCEFX] member " + slotNo + " " + key + ": offscreen ef_" + r.eff + " record " + r.w + "x" + r.h + (r.mats == null ? " without materials" : "") + ", skipped");
                    continue;
                }
                Inst_ it = null;
                try
                {
                    it = c.Make(r.eff, key, k); if (it == null) continue;
                    it.offscreen = true; it.w = r.w; it.h = r.h;
                    it.rt = new RenderTexture(r.w, r.h, 0, RenderTextureFormat.ARGBHalf) { name = "ArcEfx_" + key + "_" + r.eff, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
                    it.rt.Create(); c.own.Add(it.rt);
                    it.cb = new CommandBuffer { name = it.rt.name };
                    // root world = translate(w/2, -h/2, 0) in pixels (11f300)
                    it.local = M34.Id; it.local.t = new Vector3(r.w * 0.5f, -r.h * 0.5f, 0f);
                    int hit = c.Bind(shade, rends, r.mats, it.rt);
                    c.insts.Add(it);
                    log.Append(" offscreen ef_" + r.eff + " " + r.w + "x" + r.h + " on " + hit + " meshes (" + string.Join(",", r.mats) + ");");
                }
                catch (Exception x)
                {
                    c.Drop(it); log.Append(" offscreen ef_" + r.eff + " failed (skipped);");
                    Debug.LogError("[ARCEFX] member " + slotNo + " " + key + ": offscreen ef_" + r.eff + ": " + x.GetType().Name + ": " + x.Message + ", skipped");
                }
            }
        Debug.Log(log.ToString());
        if (c.insts.Count == 0) { c.enabled = false; Destroy(c); }
    }

    // ---------------------------------------------------------------- stage monitors (ArcStageScreens.cs, switch -arcstage)
    // A host of offscreen effects that belongs to no outfit: its own effect list and data folder (arc_stage_fx_export.py efx/).
    JEff[] ownList; string ownDir;
    public static ArcEfx StageHost(GameObject go, string efxDir)
    {
        var f = Path.Combine(efxDir, "efx.json");
        if (!File.Exists(f)) { Debug.LogError("[ARCEFX] stage: no " + f); return null; }
        if (shader == null) shader = Resources.Load<Shader>("Shaders/ArcEfx") ?? Shader.Find("Hidden/SifasMV/ArcEfx");
        if (shader == null) { Debug.LogError("[ARCEFX] no ArcEfx shader: stage effects off"); return null; }
        Table();
        var c = go.AddComponent<ArcEfx>();
        c.root = go.transform; c.key = "stage"; c.slot = -1; c.seenSeek = MvPlayer.SeekCount;
        c.ownDir = efxDir; c.ownList = JsonUtility.FromJson<JIndex>(File.ReadAllText(f)).effects ?? new JEff[0];
        return c;
    }
    // StageMonitor (262b90 / 263100): effect <eff> drawn every frame into a w x h target. 11a970 flags 0x20: colour format code 0
    // (724f00[0] = 0x57, B8G8R8A8_UNORM), cleared to (0, 0, 0, 0): the hook's read-back of these targets (arcmon RTPX, capture
    // rtpx1 of 1430: D3D11 format 87, every pixel no layer covers is 0, 0, 0, 0, also behind the moving psyllium of ef_210, so
    // the target is cleared each frame; the OffscreenEf targets of the costume effects clear to (0.5, 0.5, 0.5, 0)); instance
    // matrix scale(w / 1920, h / 1080, 1) then translate(w / 2, -h / 2, 0) (the effects are made for a 1920 x 1080 screen);
    // instance colour inst+0x90 = s_imageColorMonitorEffect[code] (2558b0). Returns the target, or null when the effect failed.
    public RenderTexture StageScreen(int eff, int w, int h, Vector4 colour, int k)
    {
        Inst_ it = null;
        try
        {
            it = Make(eff, key, k); if (it == null) return null;
            it.offscreen = true; it.w = w; it.h = h; it.fmul = colour; it.clear = new Color(0f, 0f, 0f, 0f);
            it.rt = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32) { name = "ArcEfx_stage_" + eff + "_" + k, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Repeat };   // 262d20: the target texture's address words +0x78 / +0x7c = 0 (wrap)
            it.rt.Create(); own.Add(it.rt);
            it.cb = new CommandBuffer { name = it.rt.name };
            it.local = M34.Id; it.local.r0 *= w / 1920f; it.local.r1 *= h / 1080f; it.local.t = new Vector3(w * 0.5f, -h * 0.5f, 0f);
            it.stage = true;   // runs until StagePause freezes it
            insts.Add(it);
            return it.rt;
        }
        catch (Exception x)
        {
            Drop(it);
            Debug.LogError("[ARCEFX] stage: offscreen ef_" + eff + ": " + x.GetType().Name + ": " + x.Message + ", skipped");
            return null;
        }
    }
    // the instance colour of the screen that draws into rt (the row's colour code at its switch-on, 2558b0)
    public void StageColour(RenderTexture rt, Vector4 colour) { foreach (var it in insts) if (it.rt == rt) it.fmul = colour; }
    // A monitor effect is made and started at load (263100) and frozen while its row does not show it: 2632f0 sets inst+0x50
    // bit 0x10 and root+0x1bc bit 4 (no update), 2558b0 clears them when the row starts again (no restart: hook fx_5340,
    // ef_180 particle ages 499 at frame 1897 and 500 at 4642 across a hidden stretch). paused: no simulation step.
    public void StagePause(RenderTexture rt, bool paused) { foreach (var it in insts) if (it.rt == rt) it.paused = paused; }

    // ---------------------------------------------------------------- stage effect gimmicks (ArcStageEffects.cs, switch -arcstage)
    // A scene instance of effect <eff> on this stage host (256b40: created, colour inst +0x90 = <colour>, Start 2fb490), drawn on
    // the host's layer; its owner sets the world matrix every frame (StagePose: SetMatrix 2fb560) and stops it (StageStop).
    // Returns an opaque handle, null when the effect failed.
    bool stageHost;
    public object StageEffect(int eff, Vector4 colour, int k)
    {
        Inst_ it = null;
        try
        {
            it = Make(eff, key, k); if (it == null) return null;
            it.sfx = true; it.fmul = colour; it.local = M34.Id;
            Restart(it);
            PoseRoot(it); it.prevRoot = it.rootWorld; it.havePrevRoot = true;
            insts.Add(it); hasScene = true; stageHost = true;
            return it;
        }
        catch (Exception x)
        {
            Drop(it);
            Debug.LogError("[ARCEFX] stage: ef_" + eff + ": " + x.GetType().Name + ": " + x.Message + ", skipped");
            return null;
        }
    }
    // the instance's world matrix in arcade space (Unity = Scale(-U, U, U) * m, U = the host's scale)
    public void StagePose(object h, Matrix4x4 m)
    {
        var it = h as Inst_; if (it == null) return;
        it.stageWorld = new M34 { r0 = m.GetColumn(0), r1 = m.GetColumn(1), r2 = m.GetColumn(2), t = m.GetColumn(3) };
        // the first pose is also the previous one: StageEffect posed the root before its owner gave the node matrix (zero), and
        // the first update's sub-frame lerp from that zero pose put the first particles half way to the origin, shrunk
        if (!it.posed) { it.posed = true; PoseRoot(it); it.prevRoot = it.rootWorld; it.havePrevRoot = true; }
    }
    // Stop(fade) 2fb570 (state 1 only; traced): every emitter 373ac0 (StageStopEmitters), root+0x210 = 0, then the emitters
    // with ED+0x118 == 0 that pass the event mask 375190 (root+0x214 0: mask root+0x1a4 = -1 from the ctor 3527d0) start
    // (373a00); fade > 0: the instance alpha (inst +0x8f, the alpha byte of the colour 2fb870 multiplies in) goes from its value
    // to 0 over <fade> frames (fade struct inst +0xb4 {from +0xbc, to 0, time, duration}, ease +0xc8 = 0: linear, flags 0x101,
    // state 2), then state 4 (not drawn) and the instance is freed. The stage only stops with fade 30 (255e30); fade 0 here is
    // the owner's seek / restart housekeeping (the instance is dropped at once).
    public void StageStop(object h, float fade)
    {
        var it = h as Inst_; if (it == null) return;
        if (it.stopping) { if (fade <= 0f) it.gone = true; return; }   // (a second stop only drops it: the owner's backward seek)
        it.stopping = true;
        StageStopEmitters(it);
        it.fFrom = it.packed.a / 255f; it.fVal = it.fFrom; it.fTime = 0f; it.fDur = fade;
        if (fade <= 0f) it.gone = true;
    }
    // 373ac0 per emitter: stop mode ED+0x11c 1 stops emitting, 2 also runs 376770 on every live particle (Kill); the emitter's
    // own fade (only when emitter +0x4a5 and ED+0x51c > 0) is in no stage effect (census: ED+0x51c 0 everywhere, Check logs
    // one). Then 373a00 for the ED+0x118 == 0 emitters (none in the stage effects: every one has 1).
    void StageStopEmitters(Inst_ it)
    {
        foreach (var e in it.em)
        {
            if (e.ed.stopMode == 1 || e.ed.stopMode == 2) e.emitting = false;
            if (e.ed.stopMode == 2) foreach (var p in e.ps) Kill(p);
        }
        foreach (var e in it.em)
            if (e.ed.kidStart == 0 && !e.started) { e.started = true; if (e.ed.preRun > 0) PreRunAt(it, e, it.rootWorld); }
    }
    // Start 2fb490 -> 3531c0 runs 373a00 on the emitters with ED+0x118 == 1 (the event) after 256b40's SetMatrix (352fc0 ->
    // 353710: the root world is the node's): their pre-run (ED+0x10c) runs in the posed world, so a stage scene instance's
    // pre-run waits for its first pose (LateUpdate)
    void SfxPreRun(Inst_ it)
    {
        it.preRunDue = false;
        foreach (var e in it.em) if (e.started && e.ed.preRun > 0) PreRunAt(it, e, it.rootWorld);
    }
    void PreRunAt(Inst_ it, Emitter e, M34 world)
    {
        var g = it.sys;
        float ff = 60f / Math.Max(1, it.ef.fps);
        for (float n = e.ed.preRun; n > 0f; n -= ff) { Age(it, e, ff); Emit(it, e, world, ff, ff, ref g); }
    }
    // false once the instance is freed (faded out)
    // diagnostics (-arcstageshowdiag): per emitter its live particles (+ child emitters' particles) and the instance root position
    public string StageInfo(object h)
    {
        var it = h as Inst_; if (it == null) return "none";
        var sb = new System.Text.StringBuilder("root " + it.rootWorld.t.ToString("F2") + " em");
        foreach (var e in it.em)
        {
            int k = 0; foreach (var p in e.ps) if (p.kids != null) foreach (var ke in p.kids) k += ke.ps.Count;
            float yMax = float.NegativeInfinity; foreach (var p in e.ps) yMax = Mathf.Max(yMax, p.pos.y);
            sb.Append(" " + e.ps.Count + (k > 0 ? "+" + k : "") + (e.ps.Count > 0 ? "@" + e.ps[0].pos.ToString("F1") + " v " + e.ps[0].speed.ToString("F2") + " ymax " + yMax.ToString("F1") : ""));
            // the children of the oldest particle with children: per child emitter n, the age range and the spread around it
            foreach (var p in e.ps)
            {
                if (p.kids == null || p.kids.Count == 0) continue;
                foreach (var ke in p.kids)
                {
                    if (ke.ps.Count == 0) continue;
                    float dmin = float.PositiveInfinity, dmax = float.NegativeInfinity, sum = 0f, hs = 0f, amin = float.PositiveInfinity, amax = 0f; int up = 0;
                    foreach (var q in ke.ps)
                    {
                        float dy = q.pos.y - p.pos.y; dmin = Mathf.Min(dmin, dy); dmax = Mathf.Max(dmax, dy); sum += dy; if (dy > 0f) up++;
                        hs += new Vector2(q.pos.x - p.pos.x, q.pos.z - p.pos.z).magnitude; amin = Mathf.Min(amin, q.age); amax = Mathf.Max(amax, q.age);
                    }
                    int n = ke.ps.Count;
                    sb.Append(string.Format(System.Globalization.CultureInfo.InvariantCulture, " [kid n {0} age {1:F0}..{2:F0} dy {3:F2}..{4:F2} mean {5:F2} up {6:F2} horiz {7:F2}]",
                        n, amin, amax, dmin, dmax, sum / n, up / (float)n, hs / n));
                }
                break;
            }
        }
        return sb.ToString();
    }
    public bool StageAlive(object h) { var it = h as Inst_; return it != null && !it.gone && insts.Contains(it); }
    // 2fb760 state 2: one fade step per frame (dt 1), alpha byte = (char)(long)(val * 255), done -> state 4
    void StageFade(Inst_ it, float dt)
    {
        if (!it.stopping || it.gone) return;
        it.fTime += dt;
        float f = it.fDur > 0f ? Mathf.Clamp01(it.fTime / it.fDur) : 1f;
        it.fVal = it.fFrom + (0f - it.fFrom) * f;
        it.packed.a = (byte)(long)(it.fVal * 255f);
        if (it.fTime >= it.fDur) it.gone = true;
    }
    void StageSweep()
    {
        for (int i = insts.Count - 1; i >= 0; i--) if (insts[i].sfx && insts[i].gone) { Drop(insts[i]); insts.RemoveAt(i); }
    }

    // what a record that failed half way made: Make's meshes, the offscreen target and its command buffer
    void Drop(Inst_ it)
    {
        if (it == null) return;
        if (it.cb != null) it.cb.Release();
        if (it.rt != null) { own.Remove(it.rt); Destroy(it.rt); }
        if (it.em != null) foreach (var e in it.em) if (e != null && e.mesh != null) { own.Remove(e.mesh); Destroy(e.mesh); }
        // audit 12-03: the instance's layer-8 material copies (LayerMat) and per-particle model copies went only at OnDestroy
        if (it.l8 != null) { foreach (var m in it.l8.Values) if (m != null) { own.Remove(m); Destroy(m); } it.l8 = null; }
        if (it.em != null) foreach (var e in it.em) if (e != null) { foreach (var mm in e.mdl) if (mm != null) { own.Remove(mm); Destroy(mm); } e.mdl.Clear(); }
    }

    // a new instance of effect <eff>; the caller adds it to insts once its record's fields are set
    Inst_ Make(int eff, string key, int k)
    {
        JEff j = null;
        foreach (var x in ownList ?? index.effects) if (x.id == eff) j = x;
        if (j == null) { WarnOnce("ef_" + eff + " listed for " + key + " but not exported"); return null; }
        var ef = LoadEffect(j, ownDir); if (ef == null) return null;
        var it = new Inst_ { ef = ef, label = key + "/ef_" + eff + "#" + k };
        uint h = 2166136261u; foreach (char ch in it.label) { h ^= ch; h *= 16777619u; }
        it.seed = h == 0 ? 1u : h;
        it.em = new Emitter[ef.em.Length];
        try
        {
            for (int i = 0; i < it.em.Length; i++)
            {
                var e = new Emitter { ed = ef.em[i] };
                for (int q = 0; q < 9; q++) e.trB[q] = e.trO[q] = ef.em[i].tr[q].b;   // 385c60 (before the first Restart)
                e.mesh = new Mesh { name = "ArcEfx_" + it.label + "_" + i }; e.mesh.MarkDynamic(); own.Add(e.mesh);
                e.mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 100000f);
                it.em[i] = e;
                if (ef.em[i].mat == null) ef.em[i].mat = MakeMat(ef, ef.em[i]);
            }
            // child emitters' materials, as the top-level ones (every renderer: stretched 4 and model 5 children draw in scene effects)
            foreach (var x in Walk(ef.em)) if (x.mat == null) x.mat = MakeMat(ef, x);
        }
        catch { Drop(it); throw; }
        return it;
    }

    // per emitter render state (RUNTIME_render.md 2): blend row ED+0x5c4 (table 724fb0), depth test bit24, depth write
    // bit25, alpha test bit27 (PS 0x1200017f, reference ED+0x1519), cull ED+0x1214 == 2 -> BACK
    static readonly int[,] BlendRows = {
        // op, src, dst (Unity enums)
        { (int)BlendOp.Add, (int)BlendMode.SrcAlpha, (int)BlendMode.OneMinusSrcAlpha },
        { (int)BlendOp.Add, (int)BlendMode.One, (int)BlendMode.Zero },
        { (int)BlendOp.Add, (int)BlendMode.SrcAlpha, (int)BlendMode.One },
        { (int)BlendOp.ReverseSubtract, (int)BlendMode.SrcAlpha, (int)BlendMode.One },
        { (int)BlendOp.Add, (int)BlendMode.DstColor, (int)BlendMode.Zero },
        { (int)BlendOp.Add, (int)BlendMode.One, (int)BlendMode.SrcAlpha },
        { (int)BlendOp.ReverseSubtract, (int)BlendMode.One, (int)BlendMode.SrcAlpha },
        { (int)BlendOp.Add, (int)BlendMode.One, (int)BlendMode.One } };
    static Material MakeMat(Effect ef, ED e)
    {
        var m = new Material(shader) { name = "ArcEfx_ef" + ef.id + "_" + e.name };
        int b = e.blend >= 0 && e.blend < 8 ? e.blend : 0;
        if (b != e.blend) WarnOnce("ef_" + ef.id + " " + e.name + ": blend mode " + e.blend + " (row 0 used)");
        m.SetFloat("_BlendOp", BlendRows[b, 0]); m.SetFloat("_SrcBlend", BlendRows[b, 1]); m.SetFloat("_DstBlend", BlendRows[b, 2]);
        if (b == 1) { m.SetFloat("_BlendOpA", (int)BlendOp.Add); m.SetFloat("_SrcBlendA", (int)BlendMode.One); m.SetFloat("_DstBlendA", (int)BlendMode.Zero); }
        else { m.SetFloat("_BlendOpA", (int)BlendOp.Add); m.SetFloat("_SrcBlendA", (int)BlendMode.OneMinusDstAlpha); m.SetFloat("_DstBlendA", (int)BlendMode.One); }
        m.SetFloat("_ZTest", (e.memFlags & 0x1000000) != 0 ? (int)CompareFunction.LessEqual : (int)CompareFunction.Always);
        m.SetFloat("_ZWrite", (e.memFlags & 0x2000000) != 0 ? 1 : 0);
        m.SetFloat("_Cull", e.cull == 2 ? (int)CullMode.Back : (int)CullMode.Off);
        m.SetFloat("_ARef", (e.memFlags & 0x8000000) != 0 ? e.atRef : -1);
        // 38c770: renderers 3 / 4 with billboard type 1 take the plane path 38dac0 (frame camera +0x240); others the billboard
        // frame of their type (ArcEfx.shader _BbType)
        bool bbPlane = (e.renderer == 3 || e.renderer == 4) && e.bbType == 1;
        m.SetFloat("_Billboard", e.renderer == 3 && !bbPlane ? 1 : 0);
        m.SetFloat("_Stretch", e.renderer == 4 && !bbPlane ? 1 : 0);
        m.SetFloat("_BbPlane", bbPlane ? 1 : 0);
        m.SetFloat("_BbType", e.bbType == 1 || e.bbType == 2 ? e.bbType : 3);
        m.SetFloat("_Model", e.renderer == 5 ? 1 : 0);
        bool l1 = e.l1 && e.tex1W != null && (e.renderer == 2 || e.renderer == 3 || e.renderer == 4);
        m.SetFloat("_L1", l1 ? 1 : 0);
        if (l1) { m.SetTexture("_Tex1", e.tex1W); m.SetFloat("_L1Mode", e.l1Mode); m.SetFloat("_L1Lum", e.l1Lum); }
        m.SetFloat("_BlendMode", b);
        Texture2D t = e.texW != null ? e.texW : e.texIndex >= 0 && e.texIndex < ef.tex.Length ? ef.tex[e.texIndex] : null;
        // layer 0 texture >= 0 that the data does not resolve (ef_145 'logo_CYaRon': in no ef.pac entry): 396550 finds the
        // fallback handle Sys+0x30 = -1 (hooked, efx_more/NOTES.md) and binds nothing (texture count 0). ef_145's LOGO is
        // renderer 0 (no draw; hook st104_1070001_d: no DRAW record for it). A draw that binds nothing samples the texture the
        // previous draw left in t0 (hook st104_1090001_md, see Bound): ported for the offscreen targets (DrawOffscreen); a
        // scene draw (Unity sorts those itself) is drawn white here (no exported scene emitter has one)
        if (t == null && e.texIndex >= 0 && e.renderer != 0) WarnOnce("ef_" + ef.id + " " + e.name + ": layer 0 texture " + e.texIndex + " unresolved (offscreen: the previous draw's texture; scene: white)");
        // a layer with tex -1 (ef_140 背景, the ef_180 rings): 396550 binds the built-in texture 33b560(ED+0x1fa0 ? 4 : 0);
        // ED+0x1fa0 (shader-state byte +0x90 of ED+0x1f10) is set by 384d60 only for a slot-2 layer with a texture and flag
        // 0x100 (none in the 222 stock effects), so it is 0 = "_builtin_white", made by 33af80 as 2 x 2 texels 0xffffffff
        m.SetTexture("_MainTex", t != null ? (Texture)t : Texture2D.whiteTexture);
        m.renderQueue = 3000;
        return m;
    }

    // offscreen target onto the meshes whose arcade material is named in the record (2fa120: texture slot 0)
    int Bind(string jf, List<KeyValuePair<int, Renderer>> rends, string[] mats, RenderTexture rt)
    {
        if (!File.Exists(jf)) { WarnOnce(key + ": no " + jf + ", offscreen target not bound"); return 0; }
        var js = JsonUtility.FromJson<JShade>(File.ReadAllText(jf));
        int hit = 0;
        foreach (var kv in rends)
        {
            if (kv.Key < 0 || kv.Key >= js.meshes.Length || Array.IndexOf(mats, js.meshes[kv.Key].mat) < 0) continue;
            var rend = kv.Value; if (rend == null) continue;
            var ms = rend.sharedMaterials;
            if (ms.Length == 0 || ms[0] == null) continue;
            if (!ms[0].shader.name.Contains("ArcMember"))
            {
                // SIFAS member material (opaque, no alpha test): the arcade material's blend and alpha test on this mesh instead
                // (ArcEfxSurface: type 2 SRC_ALPHA / INV_SRC_ALPHA, alpha GREATER 0x7f, depth write), unlit (approximation)
                if (surfShader == null) { WarnOnce("no ArcEfxSurface shader"); continue; }
                var sm = new Material(surfShader) { name = "ArcEfxSurface_" + js.meshes[kv.Key].mat, renderQueue = 3000 };
                own.Add(sm); ms[0] = sm; rend.sharedMaterials = ms;
            }
            var mpb = new MaterialPropertyBlock(); rend.GetPropertyBlock(mpb);
            mpb.SetTexture("_MainTex", rt); rend.SetPropertyBlock(mpb);
            hit++;
        }
        return hit;
    }

    // ---------------------------------------------------------------- per frame
    long gcSum, gcFrames;   // test aid (-arcefxdump <dir> all): managed heap growth inside LateUpdate, summed per 600 frames
    void LateUpdate()
    {
        long gc0 = DumpAll ? GC.GetTotalMemory(false) : 0;
        double tt = MvPlayer.TraceTime;
        long tick = tt >= 0 ? (long)Math.Floor(tt * 60.0 + 1e-6) : Time.frameCount;
        bool seek = MvPlayer.SeekCount != seenSeek; seenSeek = MvPlayer.SeekCount;
        long n = tick - lastTick;
        curTick = tick;
        foreach (var it in insts) PoseRoot(it);
        foreach (var it in insts) if (it.preRunDue) SfxPreRun(it);
        if (lastTick == long.MinValue || seek || n < 0 || n > 30)
        {
            // a stage monitor's effect starts at load (263100) without the 120-frame pre-roll (only its emitters' own pre-run, PreRun)
            foreach (var it in insts)
            {
                Restart(it);
                if (it.preRunDue) SfxPreRun(it);
                if (it.sfx && it.stopping) StageStopEmitters(it);
                if (!it.stage) for (int i = 0; i < 120; i++) Step(it, 1f, 1f);
            }
            n = 0;
        }
        for (long s = 1; s <= n; s++)
            foreach (var it in insts) { if (!it.paused) Step(it, 1f, (float)s / n); if (it.sfx) StageFade(it, 1f); }
        if (stageHost) StageSweep();
        lastTick = tick;
        // offscreen targets drawn now; the scene draws' quads built now and submitted per camera (DrawScenes)
        foreach (var it in insts) { it.prevRoot = it.rootWorld; it.havePrevRoot = true; if (it.offscreen) DrawOffscreen(it); else BuildScene(it); }
        if (hasScene && !stageHost)
        {
            int shown = Shown();
            if (shown != shownLogged)
            {
                if (shownLogged >= 0 || shown == 0) Debug.Log("[ARCEFX] member " + slot + " " + key + ": scene effects " + (shown == 1 ? "drawn" : "hidden (outfit on layer Invisible or switched off)") + " at tick " + tick);
                shownLogged = shown;
            }
        }
        if (DumpAll)
        {
            long gcd = GC.GetTotalMemory(false) - gc0; if (gcd > 0) gcSum += gcd;
            if (++gcFrames % 600 == 0) { Debug.Log("[ARCEFX] managed heap growth in the last 600 frames: " + gcSum + " bytes"); gcSum = 0; }
        }
        if (DumpDir != null) Dump(tick);
        if (ringW != null) ringW.Flush();
    }
    // -arcringlog <file> <tick0> <tick1> (test aid): BuildRing writes every vertex as the arcade's ParticleVertex fields
    static readonly string RingLog = RingArg(1);
    static readonly long RingT0 = RingArg(2) != null ? long.Parse(RingArg(2)) : 0, RingT1 = RingArg(3) != null ? long.Parse(RingArg(3)) : -1;
    static string RingArg(int k) { int i = Array.IndexOf(CmdArgs.All, "-arcringlog"); return i >= 0 && i + 3 < CmdArgs.All.Length ? CmdArgs.All[i + k] : null; }
    static StreamWriter ringW;
    long curTick;
    // -arcefxdump <dir> <tick|all>, read once
    static readonly string DumpDir = DumpArg(1), DumpWhen = DumpArg(2);
    static readonly bool DumpAll = DumpWhen == "all";
    static string DumpArg(int k) { int i = Array.IndexOf(CmdArgs.All, "-arcefxdump"); return i >= 0 && i + 2 < CmdArgs.All.Length ? CmdArgs.All[i + k] : null; }

    // 1 when the member's outfit is drawn by the game cameras (an outfit renderer on and not on the Invisible layer), else 0
    // (log only; what a camera draws is decided per camera in DrawScene)
    int Shown()
    {
        int inv = PortCulling.InvisibleLayer;
        foreach (var r in outfit) if (r != null && r.enabled && r.gameObject.activeInHierarchy && r.gameObject.layer != inv) return 1;
        return 0;
    }

    // the instance matrix this frame (cd260 mode 3: L * node, every frame), in arcade space = mirror X of Unity / UnitScale
    void PoseRoot(Inst_ it)
    {
        if (it.offscreen) { it.rootWorld = M34.Mul(it.ef.rd, it.local); it.U = 1f; return; }
        if (it.sfx) { float su = root.lossyScale.y; it.U = su < 1e-6f ? 1f : su; it.rootWorld = M34.Mul(M34.Mul(it.ef.rd, it.local), it.stageWorld); return; }
        float U = root.lossyScale.y; if (U < 1e-6f) U = 1f; it.U = U;
        var m = it.node.localToWorldMatrix;
        // Unity node frame = C * arcade node frame (hd_export.py u = (-x, z, -y), R' = M R M^T): arcade rows = F * M_u * C e_i
        Vector3 X = m.GetColumn(0), Y = m.GetColumn(1), Z = m.GetColumn(2), T = m.GetColumn(3);
        float iu = 1f / U;
        var N = new M34 { r0 = Fx(-X) * iu, r1 = Fx(-Z) * iu, r2 = Fx(Y) * iu, t = Fx(T) * iu };
        it.rootWorld = M34.Mul(M34.Mul(it.ef.rd, it.local), N);
    }
    static Vector3 Fx(Vector3 v) { return new Vector3(-v.x, v.y, v.z); }

    void Restart(Inst_ it)
    {
        it.sys = Rng.Sys();
        // per-instance decorrelation of the shared stream (deviation, see header): advance by the instance hash
        for (uint i = 0, c = it.seed & 0x3ff; i < c; i++) it.sys.U();
        var g = it.sys;
        float ff = 60f / Math.Max(1, it.ef.fps);
        foreach (var e in it.em)
        {
            foreach (var p in e.ps) { ReleaseKids(it, p); e.pool.Push(p); }
            e.ps.Clear();
            TrDraw(e, ref g);   // 3735c0: 385c60 before 373d40
            InitEmitter(e, ff, ref g);
        }
        it.sys = g; it.havePrevRoot = false;
        if (it.sfx)
        {
            // a stage scene instance: Start 2fb490 starts the emitters whose ED+0x118 is 1; the pre-run waits for the pose
            foreach (var e in it.em) e.started = e.ed.kidStart == 1;
            it.preRunDue = true;
            return;
        }
        foreach (var e in it.em) if (e.ed.preRun > 0) PreRun(it, e, ff);
    }
    // 373a00: an emitter whose ED+0x10c (file +0xfc) is > 0 runs that many frames when it starts. 353570: per frame 374ce0 then
    // 3740b0 with dt = root+0x1a0 until the count is used up, on a copy of the root's random stream (root+0x200, not written
    // back), in the world made from the root's position / rotation / scale fields (+0x144 / +0x160): identity for the monitor
    // effects (hook fx_5340 ef_185 frame 1898: run counters +0x4c8 850 for the bands and 500 for the stars, emitter world
    // identity, band particles at x -700 = local x, s270 1). No outfit effect has a count.
    void PreRun(Inst_ it, Emitter e, float ff)
    {
        var g = it.sys;
        for (float n = e.ed.preRun; n > 0f; n -= ff) { Age(it, e, ff); Emit(it, e, it.ef.rd, ff, ff, ref g); }   // world before SetMatrix: identity x header scale (353710)
    }

    // 373d40
    static void InitEmitter(Emitter e, float ff, ref Rng g)
    {
        var ed = e.ed;
        e.life = RVal(ref ed.life, ref g, ed.life.b) * ff; e.lifeInf = e.life <= 0f; e.remain = e.life; e.age = 0f;
        e.delayLeft = RVal(ref ed.delay, ref g, ed.delay.b) * ff;
        e.rateI.b = ed.rate.b; IRedraw(ref e.rateI, ref ed.rate, ref g);
        e.acc = 0.50000101f; e.intervalLeft = 0f; e.intervals = 0; e.emitting = true; e.havePrev = false; e.nUpd = 0;
        for (int i = 0; i < 9; i++) e.trB[i] = e.trO[i] = IEval(ref e.trI[i], ref ed.tr[i]);   // 3861f0: 371cc0 of each instance
        if (ed.spawnRnd != 0f) g.S();
    }
    // 385c60 (np 12-08, NOT_PORTED "ef_214 emitter placement"): the emitter's constructor 3735c0 inits the 9 transform value
    // instances in order (371c40: r drawn when the amount is not 0, from the value's own stream when its seed is set, else the
    // shared one), before 373d40; 3861f0 (in 373d40) evaluates them (371cc0) into the taken position / rotation / scale, the r
    // kept for the emitter's life. Census (np_1208/tools/efx_tr.py, 266 stage and costume .efx): only ef_214's child emitter
    // (st019 cracker trail) has amounts (position x / y / z: base 0.7 / -0.7 / 0.7, amount 0.4, seed 0), so each child emitter a
    // particle makes sits up to 0.4 off.
    static void TrDraw(Emitter e, ref Rng g)
    {
        for (int i = 0; i < 9; i++) { e.trI[i] = default(Inst); IInit(ref e.trI[i], ref e.ed.tr[i], ref g); }
    }

    // ---------------------------------------------------------------- child emitters (stage effects)
    // 378940: when a particle is made, one emitter per child record of its emitter (a drawn parent, a drawn child), made with
    // 3735c0; 378ad0 starts the ones whose ED+0x118 is 1 now, 376770 the ones with 0 when the particle starts dying.
    void MakeKids(Inst_ it, Particle p, ED ed, float ff, ref Rng g)
    {
        if (ed.kids == null || ed.kids.Length == 0 || !ed.draw) return;
        if (p.kids == null) p.kids = new List<Emitter>(); else p.kids.Clear();
        foreach (var k in ed.kids)
        {
            if (k == null || !k.draw) continue;
            if (k.preRun > 0) WarnOnce("ef_" + it.ef.id + " " + k.name + ": child emitter pre-run " + k.preRun + " (not ported)");
            var e = new Emitter { ed = k, kid = true, owner = p };
            e.mesh = it.meshPool.Count > 0 ? it.meshPool.Pop() : null;
            if (e.mesh == null) { e.mesh = new Mesh { name = "ArcEfx_" + it.label + "_kid" }; e.mesh.MarkDynamic(); own.Add(e.mesh); }
            e.mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 100000f);
            TrDraw(e, ref g);   // 3735c0: 385c60 before 373d40
            InitEmitter(e, ff, ref g);
            e.started = k.kidStart == 1;
            p.kids.Add(e);
        }
    }
    static void StartKids(Particle p, int mode)
    {
        if (p.kids == null) return;
        foreach (var k in p.kids) if (!k.started && k.ed.kidStart == mode) k.started = true;
    }
    // 3788c0 (untraced detail): a child emitter lives while it has not started, still emits or has particles
    static bool KidsAlive(Particle p)
    {
        if (p.kids == null) return false;
        foreach (var k in p.kids) if (!k.started || k.emitting || k.ps.Count > 0) return true;
        return false;
    }
    void ReleaseKids(Inst_ it, Particle p)
    {
        p.held = false;
        if (p.kids == null) return;
        foreach (var k in p.kids)
        {
            foreach (var q in k.ps) ReleaseKids(it, q);
            k.ps.Clear();
            if (k.mesh != null) { k.mesh.Clear(); it.meshPool.Push(k.mesh); k.mesh = null; }
        }
        p.kids.Clear();
    }
    // 372fb0: the frame a particle hands its children: the particle matrix (378cf0 flags 4) translation, its rotation (c9e60
    // normalised, cb810 euler), scale (w, h, d) * s2bc * the emitter's scale +0x214; the child's world = its local transform
    // times cb630(scale, rotation, translation) (386430, Parent: the child's follow modes pick which parts it takes; ef_180's
    // 1, 1, 1 as the hook shows (fx_5340, frame 4642: emitter +0xf0 / +0xfc / +0x108 equal the parent's current values)).
    // The rotation part R is handed over on its own (out): the children's follow modes take it from the parts, not from the
    // scaled matrix, so a parent whose size is 0 at its death (ef_14 emitter_01: scale curve 0x100 ends at 0) still gives
    // its children a rotation (hook efx_more st006_20001: the child emitters' world rows have length 1, scale 1; before, the
    // zero rows left エミッタ#01 without an emit direction: no speed, bursts of radius 1.4 instead of 6.7).
    static M34 KidFrame(Particle p, Emitter pe, out M34 R)
    {
        var ed = pe.ed;
        var M = PMat(p, ed, false, pe);
        var s = new Vector3(IEval(ref p.wI, ref ed.w) * p.s2bc * pe.scl.x, IEval(ref p.hI, ref ed.h) * p.s2bc * pe.scl.y, IEval(ref p.dI, ref ed.d) * p.s2bc * pe.scl.z);
        R = new M34 { r0 = Nrm(M.r0), r1 = Nrm(M.r1), r2 = Nrm(M.r2) };
        var F = new M34 { r0 = R.r0 * s.x, r1 = R.r1 * s.y, r2 = R.r2 * s.z, t = M.t };
        return F;
    }
    static Vector3 Nrm(Vector3 v) { float l = v.magnitude; return l > 0f ? v / l : v; }

    // root update 353240 with dt frames; f: where this step lies between the previous and this frame's pose
    void Step(Inst_ it, float dt, float f)
    {
        var g = it.sys; uint w0 = g.w;
        float ff = 60f / Math.Max(1, it.ef.fps);
        var rw = it.rootWorld;
        if (f < 1f && it.havePrevRoot) rw = Lerp(it.prevRoot, it.rootWorld, f);
        foreach (var e in it.em) Age(it, e, dt);
        foreach (var e in it.em) Emit(it, e, rw, dt, ff, ref g);
        // 3754c0: the shared stream is re-seeded from the root's stream when it moved
        it.sys = g.w != w0 ? Rng.Seed(g.w) : g;
    }
    static M34 Lerp(M34 a, M34 b, float f) { return new M34 { r0 = Vector3.Lerp(a.r0, b.r0, f), r1 = Vector3.Lerp(a.r1, b.r1, f), r2 = Vector3.Lerp(a.r2, b.r2, f), t = Vector3.Lerp(a.t, b.t, f) }; }

    // 386430 (disassembled, efx_check/work/d386430.txt): the parent matrix +0x48 = cb630(scale +0xe0, rotation +0xd4, position
    // +0xc8), each part taken from the parent (root or particle frame) by its follow mode: position (file 0x444) 1 every update,
    // 4 zero, else once (latch bit 1); rotation (0x448) 1 / 2 / >= 5 every update (euler, quaternion 2fc640, matrix: the same
    // rotation), 0 / 3 once (bit 2), 4 none; scale (0x44c) 1 every update, 4 (1, 1, 1) (.rdata 852ef0), else once (bit 4).
    // "Once" is the first update with the emitter emitting and its delay over (3740b0 r8b). The latch bits are set by 385c60's
    // block (construction) only: a Restart keeps them.
    static M34 Parent(Emitter e, M34 rw, bool take)
    {
        var ed = e.ed;
        if (ed.fPos == 1 && ed.fRot == 1 && ed.fScl == 1) { e.pP = rw.t; e.pS = new Vector3(rw.r0.magnitude, rw.r1.magnitude, rw.r2.magnitude); return rw; }
        if (ed.fPos == 4) e.pP = Vector3.zero;
        else if (ed.fPos == 1 || ((e.latch & 1) == 0 && take)) { e.pP = rw.t; if (ed.fPos != 1) e.latch |= 1; }
        if (ed.fRot == 4) e.pR = M34.Id;
        else if (ed.fRot == 1 || ed.fRot == 2 || ed.fRot >= 5 || ((e.latch & 2) == 0 && take))
        { e.pR = e.hasFR ? e.frameR : new M34 { r0 = Nrm(rw.r0), r1 = Nrm(rw.r1), r2 = Nrm(rw.r2) }; if (ed.fRot == 0 || ed.fRot == 3) e.latch |= 2; }
        if (ed.fScl == 4) e.pS = Vector3.one;
        else if (ed.fScl == 1 || ((e.latch & 4) == 0 && take)) { e.pS = new Vector3(rw.r0.magnitude, rw.r1.magnitude, rw.r2.magnitude); if (ed.fScl != 1) e.latch |= 4; }
        return new M34 { r0 = e.pR.r0 * e.pS.x, r1 = e.pR.r1 * e.pS.y, r2 = e.pR.r2 * e.pS.z, t = e.pP };
    }

    // 375000 (tail 386810): the emitter's curves at its age block (+0x4bc age, +0x4b8 life), every update before the transform
    // 386430. Group 0 (list ED+0x1580): 0x000 ejection = the rate instance base +0x4f8 (taken at the next interval, 37421d).
    // Group 4 (list ED+0x1600, transform block emitter +0x28): 0x400 / 0x401 / 0x402 position / rotation / scale = the
    // instance bases x (1 - v) + the file target (0x420 / 0x42c / 0x438) x v; 0x403..0x40b position_x .. scale_z = that
    // instance base (+0xf0 + 0x18 i, evaluated by 371cc0: the base, random amounts not ported as elsewhere).
    static void ECurves(Emitter e)
    {
        var ed = e.ed;
        foreach (var c in ed.curves)
        {
            if (!c.en) continue;
            if (c.id == 0x000) e.rateI.b = CurveAt(c, e.age, e.life);
            else if (c.id >= 0x400 && c.id <= 0x402)
            {
                float v = CurveAt(c, e.age, e.life); int k = (c.id - 0x400) * 3;
                for (int j = k; j < k + 3; j++) e.trO[j] = e.trB[j] * (1f - v) + ed.trT[j] * v;
            }
            else if (c.id >= 0x403 && c.id <= 0x40b) { int k = c.id - 0x403; e.trB[k] = e.trO[k] = CurveAt(c, e.age, e.life); }
        }
    }

    // 38edc0
    static bool AgeBlock(ref float bdt, ref float age, ref float remain, ref float t, float life, float dt)
    {
        bdt = dt; age += dt;
        if (life > 0f && t < 1f)
        {
            remain -= dt; t = (life - remain) / life;
            if (t >= 1f) { t = 1f; remain = 0f; return true; }
        }
        return false;
    }

    // 374ce0: age, dying (state 2, one frame), freed
    // A particle with child emitters is kept (held: not drawn, not moved) while they live (3788c0, see KidsAlive).
    void Age(Inst_ it, Emitter e, float dt)
    {
        for (int i = 0; i < e.ps.Count; i++)
        {
            var p = e.ps[i];
            if (p.held) { if (!KidsAlive(p)) p.state = 0; continue; }
            if (p.state == 2) { if (KidsAlive(p)) p.held = true; else p.state = 0; continue; }
            if (AgeBlock(ref p.dt, ref p.age, ref p.remain, ref p.t, p.life, dt)) p.dead = true;
            if (p.state == 1 && p.dead) { p.state = 2; StartKids(p, 0); }
        }
        int k = 0;
        for (int i = 0; i < e.ps.Count; i++) { var p = e.ps[i]; if (p.state != 0) e.ps[k++] = p; else { ReleaseKids(it, p); e.pool.Push(p); } }
        e.ps.RemoveRange(k, e.ps.Count - k);
    }

    // 3740b0
    void Emit(Inst_ it, Emitter e, M34 rw, float dt, float ff, ref Rng g)
    {
        var ed = e.ed;
        bool emitting = e.emitting, now = false;
        if (!e.started || !emitting || dt <= 0f) { }
        else if (e.delayLeft <= 0f)
        {
            float bdt = 0f, t = 0f;
            if (!e.lifeInf && AgeBlock(ref bdt, ref e.age, ref e.remain, ref t, e.life, dt)) emitting = false;
            else if (e.lifeInf) e.age += dt;
            if (e.nUpd++ == 0) e.age = 0f;   // 374137: the first emitting update runs at age 0
            now = true;
        }
        else e.delayLeft -= dt;
        ECurves(e);
        // 386430 / 386810: emitter world = cb630(scale, rotation (deg -> rad, euler rows), translation) * root; velocity =
        // translation delta per update
        var o = e.trO;
        var loc = o[3] != 0f || o[4] != 0f || o[5] != 0f ? Euler(o[3] * 0.017453294f, o[4] * 0.017453294f, o[5] * 0.017453294f) : M34.Id;
        loc.t = new Vector3(o[0], o[1], o[2]);
        var sc = new Vector3(o[6], o[7], o[8]);
        loc.r0 *= sc.x; loc.r1 *= sc.y; loc.r2 *= sc.z;
        var par = Parent(e, rw, e.started && e.emitting && e.delayLeft <= 0f);   // 3741a2: r8b = emitting (+0x4a4) and no delay left
        e.world = M34.Mul(loc, par);
        // emitter scale +0x214 = the transform block's local scale (signed) x the parent's taken scale, component-wise (386430:
        // emitter+0x28+0x1ec = +0x1e0.. x +0xe0..); ef_184_2 has local scale y -1 (the hook's vertices: y negated)
        e.scl = new Vector3(sc.x * e.pS.x, sc.y * e.pS.y, sc.z * e.pS.z);
        e.vel = e.havePrev ? e.world.t - e.prevT : Vector3.zero;
        e.prevT = e.world.t; e.havePrev = true;
        if (!e.started) return;   // a child emitter waiting for its particle's death (373a00 not called yet)
        if (now && dt > 0f)
        {
            float step = dt;
            if (!e.lifeInf && e.remain < dt) step = e.remain;
            if (e.intervalLeft <= 0f)
            {
                e.rate = IEval(ref e.rateI, ref ed.rate);
                float iv = RVal(ref ed.interval, ref g, ed.interval.b) * ff;
                e.intervalLeft = iv;
                e.perFrame = iv <= 0f ? e.rate : e.rate / (iv + 1f) + 1e-06f;
                IRedraw(ref e.rateI, ref ed.rate, ref g);
                if (e.intervals == 0) e.acc = Mathf.Ceil(e.perFrame) - e.perFrame * step;
                e.intervals++;
            }
            if (e.intervalLeft > 0f) e.intervalLeft -= dt;
            if ((ed.flags & 8) != 0)
            {
                // distance-scaled emission (ED+0x94 bit3): only while the node moves
                float lo = ed.distLo, span = ed.distHi - lo;
                if (span >= 0f)
                {
                    float v = e.vel.magnitude, k;
                    if (span == 0f) k = v < lo ? 0f : 1f;
                    else { k = (v - lo) / span; if (k <= 0f) k = 0f; if (k >= 1f) k = 1f; }
                    e.perFrame *= k;
                }
            }
            float add = step * e.perFrame; if (add <= 0f) add = 0f;
            e.acc += add;
            if (e.acc >= 1f)
            {
                float nf = Mathf.Floor(e.acc); e.acc -= nf;
                int n = (int)nf;
                if (n > 0 && ed.draw) for (int i = 0; i < n; i++) Spawn(it, e, ff, ref g);
            }
        }
        // 374e40: every particle (the new ones too, with dt 0), then its child emitters (378bf0, with this update's dt)
        for (int i = 0; i < e.ps.Count; i++)
        {
            var p = e.ps[i];
            if (p.state == 0) continue;
            if (!p.held) Tick(it, e, p, ref g);
            if (p.kids != null && p.kids.Count > 0)
            {
                M34 R; var F = KidFrame(p, e, out R);
                foreach (var k in p.kids) { Age(it, k, dt); k.frameR = R; k.hasFR = true; Emit(it, k, F, dt, ff, ref g); }
            }
        }
        e.emitting = emitting;
    }

    // 3744c0 + 376660
    void Spawn(Inst_ it, Emitter e, float ff, ref Rng g)
    {
        var ed = e.ed;
        Vector3 sp = Shape(ed, ref g);
        sp = new Vector3(sp.x * ed.shapeScl.x, sp.y * ed.shapeScl.y, sp.z * ed.shapeScl.z);
        var p = e.pool.Count > 0 ? e.pool.Pop() : new Particle();
        p.pos = ed.space == 1 ? sp : e.world.P(sp);   // space mode 1: emitter space (378cf0 applies the emitter matrix at draw)
        // spawn rotation 3744c0: angle a = RV ED+0x138 (file 0x128); when not 0 one draw u for the azimuth: the spawn
        // orientation is 2fc060(emitter +0x544, 2fc3a0(a deg, 0, u * 2pi)) = QMul(QEulerS(..), q544) (the cone turn first,
        // then the emit direction's), handed to 377960 (QMat f4150 -> the direction row below)
        float ang = RVal(ref ed.angle, ref g, ed.angle.b);
        Vector4 qc = ed.q544;
        if (ang != 0f) { float az = g.U() * 6.2831855f; qc = QMul(QEulerS(new Vector3(ang * 0.017453294f, 0f, az)), ed.q544); }
        // 376660: life
        p.life = RVal(ref ed.plife, ref g, ed.plife.b) * ff;
        p.dt = 0f; p.age = 0f; p.remain = p.life; p.t = 0f; p.dead = false; p.state = 1; p.par = e.owner; p.ped = ed;
        // 3774c0: layer RVs (the outfit effects' are 0: no draws). Layer 0 UV state: offsets +0x98 / +0xb0, scale +0xc8 (bit 2 of
        // the layer flags: one scale for both)
        {
            var L0 = ed.layers[0];
            p.uofs = RVal(ref L0.uofs, ref g, L0.uofs.b); p.vofs = RVal(ref L0.vofs, ref g, L0.vofs.b); p.su = p.sv = 0f;
            p.uscl = L0.uvScale.x; p.vscl = (L0.flags & 2) != 0 ? L0.uvScale.x : L0.uvScale.y;
            p.ang = Vector3.zero; p.angV = Vector3.zero;
            // 372300 (disassembled, efx_more/NOTES.md): after the offsets the +0x68 and rotation +0x80 instances, then with mode
            // +0x48 == 2 one draw: sign +0xd4 = -1 when U > 0.5 (the pooled layer object starts at +0xcc 0, +0xd4 1: 35c320)
            p.uvRotAcc = 0f; p.uvRotSign = 1f;
            if (L0.tex >= 0 && (L0.flags & 1) != 0)
            {
                IInit(ref p.i68, ref L0.rv68, ref g); IInit(ref p.uvRotI, ref L0.uvRot, ref g);
                if (L0.rotMode == 2 && g.U() > 0.5f) p.uvRotSign = -1f;
            }
            // layer 1 (3774c0 runs 372300 for it too): offsets, scale, amount +0xd8 = file +0x58
            if (ed.l1)
            {
                var L1 = ed.layers[1];
                p.uofs1 = RVal(ref L1.uofs, ref g, L1.uofs.b); p.vofs1 = RVal(ref L1.vofs, ref g, L1.vofs.b); p.su1 = p.sv1 = 0f;
                p.uscl1 = L1.uvScale.x; p.vscl1 = (L1.flags & 2) != 0 ? L1.uvScale.x : L1.uvScale.y; p.amt1 = ed.amt1;
            }
        }
        // 3756f0: colour
        IInit(ref p.alphaI, ref ed.alpha, ref g);
        p.alpha = IEval(ref p.alphaI, ref ed.alpha);
        IInit(ref p.i55c, ref ed.rv55c, ref g); IInit(ref p.i59c, ref ed.rv59c, ref g);
        p.crgb = ed.col0; p.c1a = 1f;
        // 3756f0 (375a19): ED u57c != 0 starts the COLOR1 colour state +0x44 at colour A (mode 0; other modes: Check), else
        // it stays 0 (375560); 375c40 copies it to +0x54 (the vertex COLOR1 rgb, 38cff4) every update only when u57c != 0
        p.c1rgb = ed.u57c != 0 ? ed.c1A : Vector3.zero;
        if (ed.colorMode == 1) { var c = Find(ed, 0x301); if (c != null) p.crgb = Vector3.Lerp(ed.col0, ed.col1, CurveT(c, 0f)); }
        else if (ed.colorMode == 2) p.crgb = Vector3.Lerp(ed.col0, ed.col1, g.U());
        else if (ed.colorMode == 4)
        {
            float u = g.U();
            var cr = Find(ed, 0x302); var cg = Find(ed, 0x303); var cb = Find(ed, 0x304);
            p.crgb = new Vector3(cr != null ? CurveT(cr, u) : ed.col0.x, cg != null ? CurveT(cg, u) : ed.col0.y, cb != null ? CurveT(cb, u) : ed.col0.z);
        }
        // 375a42 (disassembled, efx_check/work/d3756f0.txt): COLOR1 by mode after the main colour: 1 lerp(A, B, curve 0x307 at
        // t 0), 2 lerp(A, B, U), 4 per channel curve 0x308 / 0x309 / 0x30a at U (missing channels stay A); 0 / 3 keep A
        if (ed.u57c != 0)
        {
            if (ed.c1Mode == 1) { var c = Find(ed, 0x307); if (c != null) p.c1rgb = Vector3.Lerp(ed.c1A, ed.c1B, CurveT(c, 0f)); }
            else if (ed.c1Mode == 2) p.c1rgb = Vector3.Lerp(ed.c1A, ed.c1B, g.U());
            else if (ed.c1Mode == 4)
            {
                float u = g.U();
                foreach (var c in ed.curves)
                    if (c.en && c.id == 0x308) p.c1rgb.x = CurveT(c, u); else if (c.en && c.id == 0x309) p.c1rgb.y = CurveT(c, u); else if (c.en && c.id == 0x30a) p.c1rgb.z = CurveT(c, u);
            }
        }
        // 377960: rotation, rotation velocity, pivot, signs, sizes, speed, direction, fields, space matrix
        p.rot0 = new Vector3(RVal(ref ed.rot[0], ref g, ed.rot[0].b), RVal(ref ed.rot[1], ref g, ed.rot[1].b), RVal(ref ed.rot[2], ref g, ed.rot[2].b)) * 0.017453294f;
        p.rot = p.rot0; p.rotAcc = Vector3.zero;
        for (int i = 0; i < 3; i++) IInit(ref p.rotVelI[i], ref ed.rotVel[i], ref g);
        p.pivot = new Vector3(RVal(ref ed.pivot[0], ref g, ed.pivot[0].b), RVal(ref ed.pivot[1], ref g, ed.pivot[1].b), RVal(ref ed.pivot[2], ref g, ed.pivot[2].b));
        p.sign = Vector3.one;
        if ((ed.memFlags & 0x8000) != 0 && g.U() > 0.5f) p.sign.x = -1f;
        if ((ed.memFlags & 0x10000) != 0 && g.U() > 0.5f) p.sign.y = -1f;
        if ((ed.memFlags & 0x20000) != 0 && g.U() > 0.5f) p.sign.z = -1f;
        p.fl488 = 0;
        if ((ed.memFlags & 0x10) != 0) p.fl488 |= 4;
        if ((ed.memFlags & 0x20) != 0) p.fl488 |= 3;
        IInit(ref p.wI, ref ed.w, ref g); IInit(ref p.hI, ref ed.h, ref g); IInit(ref p.dI, ref ed.d, ref g); IInit(ref p.scaleI, ref ed.scale, ref g);
        p.s2c0 = 1f; p.s2bc = IEval(ref p.scaleI, ref ed.scale) * p.s2c0;
        // 3778e0: size multipliers = the emitter's scale +0x214 (space modes 0 / 2 unless ED+0x120c is 2), else 1
        p.s270 = (ed.space == 0 || ed.space == 2) && ed.u11fc != 2 ? e.scl : Vector3.one;
        p.q244 = p.rot0 == Vector3.zero ? QId : QEuler(p.rot0); p.q254 = QId;
        p.spdMul = 1f;
        float spd = RVal(ref ed.speed, ref g, ed.speed.b);
        p.vscale = ed.velScale;
        // 377960. E = the emitter rotation (rows normalised), Q = the emit direction's orientation +0x544, C = Q * E unless
        // ED+0x94 bit 0. Direction (cb500 normalised) = Z row of C (space modes 0 / 2) or of Q, times speed; radial term from the
        // emitter position (space 0) or the origin; space matrix +0x27c: direction aligned (ED+0x1210 1) -> arc(s270 * dir),
        // or C when the particle has no velocity; else E.
        var sp3 = e.world; sp3.t = Vector3.zero;
        if (sp3.r0.sqrMagnitude > 0f) sp3.r0.Normalize(); if (sp3.r1.sqrMagnitude > 0f) sp3.r1.Normalize(); if (sp3.r2.sqrMagnitude > 0f) sp3.r2.Normalize();
        var Q = qc == QId ? M34.Id : QMat(qc);
        var C = (ed.memFlags & 1) == 0 ? M34.Mul(Q, sp3) : Q;
        Vector3 d0 = ed.space == 0 || ed.space == 2 ? C.r2 : Q.r2;
        if (Q.r2 != new Vector3(0f, 0f, 1f)) d0 = Nrm(d0);   // (an identity Q leaves the normalised E row as it is)
        Vector3 v = d0 * spd;
        float rad = RVal(ref ed.radial, ref g, ed.radial.b);
        if (Mathf.Abs(rad) > 1e-05f)
        {
            var dd = p.pos - (ed.space == 0 ? e.world.t : Vector3.zero);
            v += (dd.sqrMagnitude > 0f ? dd.normalized : Vector3.zero) * rad;
        }
        p.speed = v.magnitude; p.dir = p.speed > 0f ? v / p.speed : Vector3.zero;
        if (ed.dirAlign == 1) p.space = p.speed > 0f ? QMat(Arc(Nrm(Vector3.Scale(p.s270, p.dir)))) : C;
        else p.space = sp3;
        // 382000: force field modules in bit order (gravity 2, random 0x80)
        p.v68 = Vector3.zero; p.disp = Vector3.zero;
        if ((ed.fields & 1) != 0) { IInit(ref p.accMul, ref ed.accMul, ref g); IInit(ref p.accAdd, ref ed.accAdd, ref g); IInit(ref p.accC, ref ed.accC, ref g); }
        if ((ed.fields & 2) != 0) { p.gAcc = 0f; p.gRate = RVal(ref ed.gravForce, ref g, ed.gravForce.b); }
        if ((ed.fields & 4) != 0) p.windF = ed.windForce;   // 382860
        if ((ed.fields & 8) != 0) IInit(ref p.spinI, ref ed.spinRV, ref g);   // 3831c0 (bit order: after wind, before random)
        if ((ed.fields & 0x80) != 0) { IInit(ref p.randI, ref ed.randForce, ref g); p.rTimer = 0f; p.rCount = 0; p.rPrev = Vector3.zero; }
        // wind 4: no state (382860 keeps the force); reflection 0x10 (383320): factors 1, normal = row 1 of the plane angles' euler
        p.rotF = 1f; p.rotC = 1f;
        if ((ed.fields & 0x10) != 0)
        {
            p.rk0 = p.rk1 = p.rk2 = 1f;
            var ra = ed.reflAng * 0.017453294f;
            p.reflN = ra == Vector3.zero ? new Vector3(0f, 1f, 0f) : Euler(ra.x, ra.y, ra.z).r1;
        }
        p.cell = -1; p.u0 = 0f; p.v0 = 0f; p.u1 = 1f; p.v1 = 1f;
        // 3787f0 (ED+0x4e8 renderer 1): the ring's radius / height pair and its three colours from the ED
        if (ed.renderer == 1) { p.rR0 = ed.rR0; p.rR1 = ed.rR1; p.rH0 = ed.rH0; p.rH1 = ed.rH1; p.rcIn = ed.rcIn; p.rcOut = ed.rcOut; p.rcMid = ed.rcMid; }
        e.ps.Add(p);   // appended at the tail: drawn oldest first
        MakeKids(it, p, ed, ff, ref g);
    }
    static Curve Find(ED e, int id) { foreach (var c in e.curves) if (c.en && c.id == id) return c; return null; }

    // 3880d0 (shapes 1 circle / arc, 2 sphere / cone and 3 box surface; 0 point: no draw)
    static Vector3 Shape(ED e, ref Rng g)
    {
        float inner = e.inner * 0.01f, outer = 1f - inner;
        if (e.shape == 1)
        {
            // angle draw first, then the radius draw; axis ED+0x164 (file 0x154) picks the plane, other values: the origin
            float a = (g.U() * (e.ang1 - e.ang0) + e.ang0) * 0.017453294f, sn, cs; SinCos(a, out sn, out cs);
            float r = Mathf.Sqrt(g.U() * outer + inner) * e.radius;
            if (e.axis == 0) return new Vector3(0f, r * cs, r * sn);
            if (e.axis == 1) return new Vector3(r * cs, 0f, r * sn);
            if (e.axis == 2) return new Vector3(r * cs, r * sn, 0f);
            return Vector3.zero;
        }
        if (e.shape == 3)
        {
            float a = g.U() - 0.5f, b = g.U() - 0.5f;
            float sg = g.U() > 0.5f ? -0.5f : 0.5f;
            float c = (g.U() * outer + inner) * sg;
            int face = (int)(g.U() * 3f);
            if (face == 0) return new Vector3(c * e.size.x, a * e.size.y, b * e.size.z);
            if (face == 1) return new Vector3(a * e.size.x, c * e.size.y, b * e.size.z);
            return new Vector3(a * e.size.x, b * e.size.y, c * e.size.z);
        }
        if (e.shape == 2)
        {
            float cz;
            if (e.cone1 - e.cone0 < 180f)
            {
                float c1 = Mathf.Cos(e.cone1 * 0.017453294f);
                if (e.cone0 > 0f) { float u = g.U(); float c0 = Mathf.Cos(e.cone0 * 0.017453294f); cz = c1 - (c1 - c0) * u; }
                else cz = 1f - g.U() * (1f - c1);
            }
            else { float u = g.U(); cz = 1f - (u + u); }
            float th = (float)Math.Acos(cz), st, ct; SinCos(th, out st, out ct);
            float phi = ((e.ang1 - e.ang0) * g.U() + e.ang0) * 0.017453294f, sp, cp; SinCos(phi, out sp, out cp);
            var d = new Vector3(sp * st, ct, cp * st);
            d = d.sqrMagnitude > 0f ? d.normalized : d;
            float rr = Mathf.Sqrt(g.U() * outer + inner) * e.radius;
            return d * rr;
        }
        return Vector3.zero;
    }

    // 3768e0
    void Tick(Inst_ it, Emitter e, Particle p, ref Rng g)
    {
        var ed = e.ed;
        // 376e00 particle curves, 375db0 colour curves
        foreach (var c in ed.curves)
        {
            if (!c.en) continue;
            switch (c.id)
            {
                case 0x100: p.scaleI.b = CurveAt(c, p.age, p.life); break;
                case 0x101: p.wI.b = CurveAt(c, p.age, p.life); break;
                case 0x102: p.hI.b = CurveAt(c, p.age, p.life); break;
                case 0x103: p.dI.b = CurveAt(c, p.age, p.life); break;
                // 376e00: velocityscale_x / _y / _z +0x4c / +0x50 / +0x54 (377960: ED file 0x1110) and velocityscale +0x58 (1 at
                // 376100), the move's factors (382360: dir * (+0x4c, +0x50, +0x54) * +0x58 * speed +0x48)
                case 0x104: p.vscale.x = CurveAt(c, p.age, p.life); break;
                case 0x105: p.vscale.y = CurveAt(c, p.age, p.life); break;
                case 0x106: p.vscale.z = CurveAt(c, p.age, p.life); break;
                case 0x107: p.spdMul = CurveAt(c, p.age, p.life); break;
                case 0x108: p.rotVelI[0].b = CurveAt(c, p.age, p.life); p.fl488 |= 3; break;   // rotationvelocity_x +0x1b8
                case 0x109: p.rotVelI[1].b = CurveAt(c, p.age, p.life); p.fl488 |= 3; break;   // rotationvelocity_y +0x1d0
                case 0x10a: p.rotVelI[2].b = CurveAt(c, p.age, p.life); p.fl488 |= 3; break;
                case 0x118: p.gRate = CurveAt(c, p.age, p.life); break;   // gravity_force: gravity module (+0x2f0) +0x14 (382690)
                case 0x11f: p.randI.b = CurveAt(c, p.age, p.life); break;   // randforce: random module (+0x3e8) instance +0x10 (3841b0)
                case 0x10b: p.rotC = CurveAt(c, p.age, p.life); break;   // rotation velocity factor +0x23c (376aa0)
                case 0x119: p.windF = CurveAt(c, p.age, p.life); break;   // wind_force: the wind module's force +0x318 (382870 reads module +0x10)
                case 0x203: break;   // layer UV rotation velocity factor: the velocity (+0x54) is 0 wherever it is used (Check)
                case 0x115: case 0x116: case 0x117:
                    {
                        // +0x20c.. = value (deg) * sign, +0x218.. = its change / dt, flag 2 (the orientation quaternion takes the
                        // change, 376aa0). At dt 0 (the update that makes the particle) the arcade divides by 0; here the angle is
                        // left for the first update with time (untraced).
                        if (p.dt <= 0f) break;
                        int a = c.id - 0x115;
                        float nv = CurveAt(c, p.age, p.life) * 0.017453294f * p.sign[a];
                        p.angV[a] = (nv - p.ang[a]) / p.dt; p.ang[a] = nv; p.fl488 |= 2;
                        break;
                    }
                // 376e00: ring radius / height (+0x520..+0x52c) and the alpha byte of the ring colours (+0x533 / +0x537 / +0x53b,
                // low byte of float(v * 0.99609375 + 32768), not clamped)
                case 0x10d: p.rR0 = CurveAt(c, p.age, p.life); break;
                case 0x10e: p.rR1 = CurveAt(c, p.age, p.life); break;
                case 0x10f: p.rH0 = CurveAt(c, p.age, p.life); break;
                case 0x110: p.rH1 = CurveAt(c, p.age, p.life); break;
                case 0x111: p.rcIn.a = Byte8(CurveAt(c, p.age, p.life)); break;
                case 0x112: p.rcOut.a = Byte8(CurveAt(c, p.age, p.life)); break;
                case 0x113: p.rcMid.a = Byte8(CurveAt(c, p.age, p.life)); break;
                case 0x204: if (CurveLayer(c) == 0) p.uofs = CurveAt(c, p.age, p.life); else if (CurveLayer(c) == 1) p.uofs1 = CurveAt(c, p.age, p.life); break;
                case 0x205: if (CurveLayer(c) == 0) p.vofs = CurveAt(c, p.age, p.life); else if (CurveLayer(c) == 1) p.vofs1 = CurveAt(c, p.age, p.life); break;
                case 0x206:
                    if (CurveLayer(c) == 0) { p.uscl = CurveAt(c, p.age, p.life); if ((ed.layers[0].flags & 2) != 0) p.vscl = p.uscl; }
                    else if (CurveLayer(c) == 1) { p.uscl1 = CurveAt(c, p.age, p.life); if ((ed.layers[1].flags & 2) != 0) p.vscl1 = p.uscl1; }
                    break;
                case 0x207:
                    if (CurveLayer(c) == 0 && (ed.layers[0].flags & 2) == 0) p.vscl = CurveAt(c, p.age, p.life);
                    else if (CurveLayer(c) == 1 && (ed.layers[1].flags & 2) == 0) p.vscl1 = CurveAt(c, p.age, p.life);
                    break;
                case 0x208: if (CurveLayer(c) == 1) p.amt1 = CurveAt(c, p.age, p.life); break;
                case 0x300: p.alphaI.b = CurveAt(c, p.age, p.life); p.alpha = IEval(ref p.alphaI, ref ed.alpha); break;
                case 0x301: if (ed.colorMode == 1) p.crgb = Vector3.Lerp(ed.col0, ed.col1, CurveAt(c, p.age, p.life)); break;
                case 0x302: if (ed.colorMode == 3) p.crgb.x = CurveAt(c, p.age, p.life); break;
                case 0x303: if (ed.colorMode == 3) p.crgb.y = CurveAt(c, p.age, p.life); break;
                case 0x304: if (ed.colorMode == 3) p.crgb.z = CurveAt(c, p.age, p.life); break;
                // 375db0: 0x305 / 0x306 set the base of the colour-state instances +0x78 / +0x90 (RV ED+0x56c / +0x5ac, here
                // i55c / i59c); the hook's TEXCOORD6.w of ef_184_4 follows the 0x305 keys (0 .. 0.225)
                case 0x305: p.i55c.b = CurveAt(c, p.age, p.life); break;
                case 0x306: p.i59c.b = CurveAt(c, p.age, p.life); break;
                // 375db0: COLOR1 colour state +0x44: 0x307 lerps colour A -> B (mode 1), 0x308..0x30a per channel (mode 3)
                case 0x307: if (ed.c1Mode == 1) p.c1rgb = Vector3.Lerp(ed.c1A, ed.c1B, CurveAt(c, p.age, p.life)); break;
                case 0x308: if (ed.c1Mode == 3) p.c1rgb.x = CurveAt(c, p.age, p.life); break;
                case 0x309: if (ed.c1Mode == 3) p.c1rgb.y = CurveAt(c, p.age, p.life); break;
                case 0x30a: if (ed.c1Mode == 3) p.c1rgb.z = CurveAt(c, p.age, p.life); break;
            }
        }
        // 377730 / 372490 (disassembled, efx_check/work/a372490.txt): layer 0 cell, per update for a layer with >= 2 cells.
        // n = anim_seq_len when > 0, else cols x rows; f = int(fps x age / 60) (age in 60 Hz frames, particle +0x90):
        // mode 0 one random frame at the first update; 1 min(int(n x t), n - 1) while life > 0, else 0; 2 f % n; 3 min(f, n - 1);
        // 4 a random frame at the first update and whenever f % n changes (only while dt > 0). The frame indexes anim_seq when
        // its length is > 0; column = frame % cols, row = frame / cols.
        var L = ed.layers[0];
        if (ed.texIndex >= 0 && L.divU * L.divV >= 2)
        {
            int frames = L.divU * L.divV, n = L.seqLen > 0 ? L.seqLen : frames, fr = p.cell;
            int fc = (int)((float)L.animFps * p.age * 0.016666668f);
            switch (L.anim)
            {
                case 0: if (fr < 0) fr = n > 1 ? (int)(g.U() * n) : 0; break;
                case 1: fr = p.life > 0f ? Math.Min((int)(n * p.t), n - 1) : 0; break;
                case 2: fr = fc % n; break;
                case 3: fr = Math.Min(fc, n - 1); break;
                case 4:
                    {
                        int k = fc % n;
                        if (fr < 0) { p.cyc = k; fr = (int)(g.U() * n); }
                        else if (p.cyc != k) { p.cyc = k; if (p.dt > 0f) fr = (int)(g.U() * n); }
                        break;
                    }
                default: if (fr < 0) fr = 0; break;
            }
            if (fr != p.cell)
            {
                p.cell = fr;
                int idx = L.seqLen > 0 ? L.seq[Math.Max(0, Math.Min(31, fr))] : fr;
                int cu = idx % L.divU, cv = idx / L.divU;
                float iu = 1f / L.divU, iv = 1f / L.divV;
                p.u0 = cu * iu; p.u1 = (cu + 1) * iu; p.v0 = cv * iv; p.v1 = (cv + 1) * iv;
            }
        }
        // 372490 tail: with a scroll velocity (layer +0x1c / +0x20 = file +0x14 / +0x18), the sums +0x24 / +0x28 grow by
        // velocity x dt and the offsets +0x68 / +0x6c = the offset instances + the sums, clamped to +-512 (2f9d00; the draw clamps)
        // (372300: the velocities are the file values / 60; the step is velocity x dt in frames). The rotation sum +0xcc grows by
        // +0xc8 (file +0x54 / 60) x dt the same way.
        if (ed.texIndex >= 0 && (L.scrollU != 0f || L.scrollV != 0f)) { p.su += L.scrollU * 0.016666668f * p.dt; p.sv += L.scrollV * 0.016666668f * p.dt; }
        if (ed.texIndex >= 0 && L.uvRotVel != 0f) p.uvRotAcc += L.uvRotVel * 0.016666668f * p.dt;
        if (ed.l1 && (ed.layers[1].scrollU != 0f || ed.layers[1].scrollV != 0f)) { p.su1 += ed.layers[1].scrollU * 0.016666668f * p.dt; p.sv1 += ed.layers[1].scrollV * 0.016666668f * p.dt; }
        // 375c40: COLOR1 alpha, TC6 alpha
        p.c1a = IEval(ref p.i59c, ref ed.rv59c);
        // scale
        p.s2bc = IEval(ref p.scaleI, ref ed.scale) * p.s2c0;
        if (ed.u11fc == 0 && (ed.space == 0 || ed.space == 2)) p.s270 = e.scl;   // 3778e0 every update (ED+0x120c 0)
        else if (ed.u11fc == 0) p.s270 = Vector3.one;
        if (p.dt > 0f) Move(e, p, ref g);
    }

    // 376aa0 + 382360
    void Move(Emitter e, Particle p, ref Rng g)
    {
        var ed = e.ed;
        if ((p.fl488 & 3) != 0)
        {
            Vector3 rv = Vector3.zero;
            if ((p.fl488 & 1) != 0)
            {
                rv = new Vector3(IEval(ref p.rotVelI[0], ref ed.rotVel[0]), IEval(ref p.rotVelI[1], ref ed.rotVel[1]), IEval(ref p.rotVelI[2], ref ed.rotVel[2])) * 0.017453294f;
                if ((ed.memFlags & 0x38000) != 0) rv = Vector3.Scale(rv, p.sign);
            }
            float f8 = p.rotC * p.rotF * (1f / 60f);   // +0x23c (curve 0x10b) * +0x80 (reflection) * +0x240 (emitter +0x51c / 60)
            float f3 = f8 * p.dt;
            p.rotAcc += rv * f3;
            p.rot = p.rot0 + p.ang + p.rotAcc;
            if ((p.fl488 & 4) != 0)
            {
                if ((p.fl488 & 2) != 0) { p.q254 = QEuler(rv * f8 + p.angV); p.angV = Vector3.zero; p.fl488 &= ~2u; }
                if (p.q254 != QId)
                {
                    var q = QMul(p.q244, p.q254);
                    float a = p.dt, b = 1f - a;
                    var r = new Vector4(q.x * a + b * p.q244.x, q.y * a + b * p.q244.y, b * p.q244.z + q.z * a, b * p.q244.w + q.w * a);
                    float l = Mathf.Sqrt(r.x * r.x + r.y * r.y + r.z * r.z + r.w * r.w);
                    p.q244 = l > 0f ? r / l : QId;
                }
            }
        }
        // 382360
        float p88 = p.dt / 60f;
        p.v68 = Vector3.zero;
        if ((ed.fields & 1) != 0)
        {
            // accel field (3825e0 / 382640 / 389160, efx_rt notes): speed = mul * (c + 1) * speed + add * (c + 1), int(dt) times
            float cc = IEval(ref p.accC, ref ed.accC) + 1f, am = IEval(ref p.accMul, ref ed.accMul) * cc, ab = IEval(ref p.accAdd, ref ed.accAdd) * cc;
            for (int n = (int)p.dt; n > 0; n--) p.speed = am * p.speed + ab;
        }
        if ((ed.fields & 2) != 0)
        {
            if ((ed.gravFlags & 0x100) != 0) { p.gAcc = p88 * p.gRate + p.gAcc; p.v68 += ed.gravDir * (p.gAcc * p.dt); }
            else
            {
                var gd = ed.gravDir.sqrMagnitude > 0f ? ed.gravDir.normalized : Vector3.zero;
                var v = p.dir * p.speed + gd * (p88 * p.gRate);
                p.speed = v.magnitude;
                if (Mathf.Abs(p.speed) > 1e-05f) p.dir = v / p.speed;
            }
        }
        if ((ed.fields & 4) != 0) Wind(ed, p, p88);
        if ((ed.fields & 8) != 0) Spin(e, p, p88);
        if ((ed.fields & 0x80) != 0 && ed.randInterval > 0f) Random(ed, p, ref g);
        if (p.speed != 0f || p.v68 != Vector3.zero)
        {
            float s = Mathf.Clamp(p.speed, ed.spdMin, ed.spdMax); p.speed = s;
            float f = p.spdMul * s * p88;
            var d = new Vector3(p.dir.x * p.vscale.x * p.s270.x, p.dir.y * p.vscale.y * p.s270.y, p.dir.z * p.vscale.z * p.s270.z) * f + p.v68;
            if ((ed.fields & 0x10) != 0) d = Reflect(ed, p, d);   // module slot 2 (+0x10) before the move
            p.pos += d; p.disp = d;
        }
        if (ed.minSpeedKill > 0f) { float k = ed.minSpeedKill * p88; if (p.disp.sqrMagnitude <= k * k && p.state == 1) { p.state = 2; StartKids(p, 0); } }
    }

    // 383200 / 382a60 spin (disassembled, efx_more/NOTES.md): the position relative to the centre (space 0: the emitter's world
    // translation, else the origin) turned about axis ED+0xf9c (0 x, 1 y, 2 z) by a = RV(ED+0xfb4) * dt/60, with a falloff
    // between r0 (file 0xfa4) and R (0xfa8): k = clamp((R - d) / (R - r0)), a = (a - base/60) * k + base/60 (d = distance from
    // the axis, only when R > 0, R > r0 and d > r0); an outer push (0xfa0; > 0: max(outer * k, min 0xfb0)) scales the turned
    // vector by 1 + outer * dt/60 / |v|. The change (axis component 0) goes into the field velocity.
    static void Spin(Emitter e, Particle p, float p88)
    {
        var ed = e.ed;
        var c0 = ed.space == 0 ? e.world.t : Vector3.zero;
        var r = p.pos - c0;
        float a = IEval(ref p.spinI, ref ed.spinRV) * p88, k = 1f;
        if (ed.spinR > 0f && ed.spinR > ed.spinR0)
        {
            float d2 = ed.spinAxis == 0 ? r.y * r.y + r.z * r.z : ed.spinAxis == 1 ? r.x * r.x + r.z * r.z : r.x * r.x + r.y * r.y;
            if (d2 > ed.spinR0 * ed.spinR0)
            {
                float d = Mathf.Sqrt(d2), b = ed.spinBase * 0.016666668f;
                k = Mathf.Max(Mathf.Min((ed.spinR - d) / (ed.spinR - ed.spinR0), 1f), 0f);
                a = (a - b) * k + b;
            }
        }
        float s, c; SinCos(a, out s, out c);
        Vector3 n, o;
        if (ed.spinAxis == 0) { n = new Vector3(0f, r.y * c + r.z * s, r.z * c - r.y * s); o = new Vector3(0f, r.y, r.z); }
        else if (ed.spinAxis == 1) { n = new Vector3(r.x * c - r.z * s, 0f, r.z * c + r.x * s); o = new Vector3(r.x, 0f, r.z); }
        else { n = new Vector3(r.x * c + r.y * s, r.y * c - r.x * s, 0f); o = new Vector3(r.x, r.y, 0f); }
        float outer = ed.spinOuter, l2 = n.sqrMagnitude;
        if (outer != 0f && l2 > 0f)
        {
            if (outer > 0f) outer = Mathf.Max(outer * k, ed.spinMin);
            n *= 1f + outer * p88 / Mathf.Sqrt(l2);
        }
        p.v68 += n - o;
    }
    // 382870 wind: normalize(direction) * force (module +0x10 = particle +0x318) * dt/60, into the field velocity (flags 0x100) or straight onto the position
    static void Wind(ED ed, Particle p, float p88)
    {
        var w = Nrm(ed.windDir) * p.windF * p88;
        if ((ed.windFlags & 0x100) != 0) p.v68 += w; else p.pos += w;
    }
    // 3834c0 reflection (disassembled): a displacement that crosses the plane (point ED+0xfe0, normal N) going against N
    // bounces: D' = mirror of D, normal part * k1 (*= file 0xfe8), tangent part * k2 (*= file 0xfec); dir = normalize(D''),
    // speed = r * |D''| * 60 (r = |D''| / |D|), k0 *= r, +0x80 *= r with flags 0x100; without k0 or length the move is 0.
    // Flags 0x400: 376770 after a contact. (+0x300 cleared there: not used by the port; child event 378ad0(p, 2): no stage
    // effect's child starts on it.)
    static Vector3 Reflect(ED ed, Particle p, Vector3 d)
    {
        if (Mathf.Abs(d.x) < 1e-05f && Mathf.Abs(d.y) < 1e-05f && Mathf.Abs(d.z) < 1e-05f) return d;
        var N = p.reflN;
        float d0 = -Vector3.Dot(ed.reflPt, N);
        if (Vector3.Dot(d, N) >= 0f) return d;
        if (Vector3.Dot(p.pos + d, N) + d0 >= 0f) return d;
        float len = d.magnitude;
        if (p.rk0 > 1e-05f && len > 1e-05f)
        {
            var r1 = d - N * (2f * Vector3.Dot(d, N));
            float dn = Vector3.Dot(r1, N);
            p.rk1 *= ed.reflK1; p.rk2 *= ed.reflK2;
            var r2 = (r1 - N * dn) * p.rk2 + N * (dn * p.rk1);
            d = r2; p.dir = Nrm(r2);
            float len2 = r2.magnitude, r = len2 / len;
            p.speed = r * len2 / 0.016666668f; p.rk0 *= r;
            if ((ed.reflFlags & 0x100) != 0) { p.rotF *= r; p.fl488 |= 2; }
        }
        else { d = Vector3.zero; p.rk0 = 0f; }
        if ((ed.reflFlags & 0x400) != 0) Kill(p);
        return d;
    }
    // 376770: dying now (remaining 0, t 1, state 2; freed by the next ageing pass) and its children told (378ad0 mode 0)
    static void Kill(Particle p)
    {
        if (p.state == 2) return;
        p.remain = 0f; p.t = 1f; p.state = 2; StartKids(p, 0);
    }

    // 3841f0: random field (4-point spline through random points, every interval a new point)
    static void Random(ED ed, Particle p, ref Rng g)
    {
        p.rTimer += p.dt;
        if (p.rCount == 0)
        {
            p.rp0 = Vector3.zero; p.rCount = 1;
            float f = IEval(ref p.randI, ref ed.randForce) * 0.016666668f;
            for (int k = 0; k < 3; k++)
            {
                float uy = g.U() - 0.5f, ux = g.U() - 0.5f, uz = g.U() - 0.5f;
                var q = new Vector3((ux + ux) * f * ed.randAmp.x, (uy + uy) * f * ed.randAmp.y, (uz + uz) * f * ed.randAmp.z);
                if (k == 0) p.rp1 = q; else if (k == 1) p.rp2 = q; else p.rp3 = q;
                p.rCount++;
            }
        }
        float span = 60f / 60f * ed.randInterval;   // root+0x1a0 (60 / fps, 1 here) * interval
        float t = p.rTimer / span; if (t >= 1f) t = 1f;
        var s = Spline(p.rp0, p.rp1, p.rp2, p.rp3, t);
        p.v68 += s - p.rPrev; p.rPrev = s;
        if (span <= p.rTimer)
        {
            p.rTimer = 0f;
            float f = IEval(ref p.randI, ref ed.randForce) * 0.016666668f;
            float u1 = g.U(), u2 = g.U(), u3 = g.U();
            p.rp0 = p.rp1; p.rp1 = p.rp2; p.rp2 = p.rp3;
            p.rp3 = new Vector3(((u3 - 0.5f) * 2f) * f * ed.randAmp.x, ed.randAmp.y * ((u2 - 0.5f) * 2f) * f, ed.randAmp.z * ((u1 - 0.5f) * 2f) * f);
        }
    }

    // ---------------------------------------------------------------- draw
    static readonly Vector2[] Corner = { new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 1), new Vector2(1, 1) };

    // Draw order. The arcade draws the costume effects from pass list layer 9 (emitter+0x594 2 -> 9), sorted by 35d560 in
    // list mode 2: stable, descending by pass+0x28 = (255 - sort byte) << 40 + float key of the renderer's depth (379af0),
    // depth = |root+0x144..0x14c - camera+0x3d4..0x3dc| + ED+0x504 (396700 / 38f230; ED+0x504 = ED+0x4f4 = 0 in all
    // exported effects). Live (efx_port/hook, arcfxm.dll, live 270001 with d017 x7, d026, d028): layer 9 is mode 2 on every
    // frame (no mode change), every efx pass there has sort byte 128 and the depth key. So instances draw far to near and the
    // passes of one instance (same root, same key) in submission order: emitters in order, a model emitter's particles in
    // order. Unity sorts transparent draws (queue 3000) by the camera distance of the draw's bounds centre, so each draw gets
    // the centre root (Unity) + view forward * SortEps * (passes after it in the instance): far to near between instances,
    // submission order inside one. Offscreen effects draw into their own target in submission order (layer 6, no depth key,
    // all keys equal).
    // Screen layer by emitter class (night N 12-03, notes/arcade_coverage/night_n; stghook mode 15): ED+0x4f0 < 2 puts the
    // emitter's passes in layer 8 with the members' and the stage's list-0 models, sorted near first by the same depth key, not
    // in layer 9. In the exported effects only ef_202 Injection_01 (confetti machines, st018 / 102 / 103 / 104 / 108 / 111 /
    // 300) and ef_029 Drop_orange / Drop_pink (st110) are class 1 (ef_147 BG is class 0 but offscreen: layer 6), all blend row
    // 1 (ONE / ZERO) with z test, z write and alpha test. Each instance gets its own copy of such an emitter's material, its
    // queue the instance's place in this camera's layer 8 (ArcStageOrder.Layer8Queue, depth |root - camera| + ED+0x504 = 0).
    Material LayerMat(Inst_ it, ED ed, Camera cam)
    {
        if (ed.layerCls >= 2) return ed.mat;
        if (it.l8 == null) it.l8 = new Dictionary<ED, Material>();
        Material m;
        if (!it.l8.TryGetValue(ed, out m)) { m = new Material(ed.mat) { name = ed.mat.name + "_l8" }; it.l8[ed] = m; own.Add(m); }
        int q = ArcStageOrder.Layer8Queue(cam, Vector3.Distance(sortRoot, cam.transform.position));
        if (m.renderQueue != q) m.renderQueue = q;
        return m;
    }
    const float SortEps = 1e-5f;   // Unity metres per pass; the passes of one instance span < 1 mm
    Vector3 sortRoot, sortFwd; int sortLeft;
    Vector3 SortCentreLocal(Matrix4x4 toWorldInv)
    {
        var c = sortRoot + sortFwd * (SortEps * sortLeft--);
        return toWorldInv.MultiplyPoint3x4(c);
    }

    // an offscreen effect into its target (LateUpdate, every frame, whether the member is shown or not)
    void DrawOffscreen(Inst_ it)
    {
        var cb = it.cb; cb.Clear();
        cb.SetRenderTarget(it.rt);
        cb.ClearRenderTarget(false, true, it.clear);
        cb.SetViewProjectionMatrices(Matrix4x4.identity, Matrix4x4.Ortho(0f, it.w, -it.h, 0f, -1000f, 1000f));
        offList.Clear();
        for (int i = 0; i < it.em.Length; i++) if (Skip == null || Array.IndexOf(Skip, it.ef.id + ":" + i) < 0) CollectOff(it.em[i]);
        // the pass list of a screen-space list is ordered by the renderer key renderer+0x20 (RUNTIME_render.md 1, 396700),
        // highest first: table[ED+0x4f4 + 10] (bb6a10: 21 floats filled by the static initialiser ae9a0, table[i] = (10 - i) /
        // 10 * 0.005, the same values as the hook's TABS record; the hook's DRAW keys: priority 1 -> -0.0005), so the key is
        // -priority * 0.0005; renderers with the same key
        // keep their submission order (emitter order, an emitter's children after it). So ascending priority, stable.
        for (int i = 1; i < offList.Count; i++)
        {
            var x = offList[i]; int j = i - 1;
            while (j >= 0 && offList[j].ed.prio > x.ed.prio) { offList[j + 1] = offList[j]; j--; }
            offList[j + 1] = x;
        }
        // slot t0 (Bound): a draw whose layer-0 texture the arcade does not bind samples what the previous draw left there,
        // through its own sampler words (hook st104_1090001_md: s0 is set per draw); the built-in white for tex -1
        int lastTi = int.MinValue;
        foreach (var e in offList)
        {
            Build(it, e);
            if (e.nQuads <= 0) continue;
            int ti = e.ed.texIndex;
            if (e.ed.renderer != 0 && !Bound(it.ef, ti))
            {
                if (lastTi == int.MinValue) WarnOnce("ef_" + it.ef.id + " " + e.ed.name + ": layer 0 texture " + ti + " not bound and no earlier draw in the target (own texture used)");
                else
                {
                    if (e.mpb == null) e.mpb = new MaterialPropertyBlock();
                    e.mpb.SetTexture("_MainTex", lastTi < 0 ? (Texture)Texture2D.whiteTexture : TexW(it.ef, lastTi, e.ed.layers[0]));
                    cb.DrawMesh(e.mesh, Matrix4x4.identity, OffMat(e.ed), 0, 0, e.mpb);
                    continue;
                }
            }
            else lastTi = ti;
            cb.DrawMesh(e.mesh, Matrix4x4.identity, OffMat(e.ed), 0, 0);
        }
        Graphics.ExecuteCommandBuffer(cb);
    }
    readonly List<Emitter> offList = new List<Emitter>();
    // submission order (374980): an emitter, then the child emitters of its particles (particle order, child record order)
    // -arcefxskip <id:index,...> (test aid): the offscreen draw leaves out these top-level emitters (record order), e.g. 184:4
    static readonly string[] Skip = SkipArg();
    static string[] SkipArg() { int i = Array.IndexOf(CmdArgs.All, "-arcefxskip"); return i >= 0 && i + 1 < CmdArgs.All.Length ? CmdArgs.All[i + 1].Split(',') : null; }
    void CollectOff(Emitter e)
    {
        var ed = e.ed;
        if (ed.draw && e.ps.Count > 0 && ed.mat != null && (ed.renderer == 1 || ed.renderer == 2 || ed.renderer == 3 || ed.renderer == 6)) offList.Add(e);   // models: scene only (DrawModels)
        if (ed.kids == null || ed.kids.Length == 0) return;
        foreach (var p in e.ps) if (p.kids != null) foreach (var k in p.kids) CollectOff(k);
    }

    // a scene effect's quads for this frame (LateUpdate); an emitter with nothing to draw has none, so no camera draws a stale mesh
    // (the child emitters of the particles too: 374980 submits them after their emitter, in scene lists as in offscreen ones)
    void BuildScene(Inst_ it)
    {
        sceneList.Clear();
        foreach (var e in it.em) CollectScene(e);
        foreach (var e in sceneList)
        {
            var ed = e.ed;
            if (ed.draw && e.ps.Count > 0 && ed.mat != null && (ed.renderer == 1 || ed.renderer == 2 || ed.renderer == 3 || ed.renderer == 4 || ed.renderer == 6)) Build(it, e);
            else e.nQuads = 0;
        }
    }
    // submission order (374980): an emitter, then the child emitters of its particles (particle order, child record order)
    readonly List<Emitter> sceneList = new List<Emitter>();
    void CollectScene(Emitter e)
    {
        sceneList.Add(e);
        if (e.ed.kids == null || e.ed.kids.Length == 0) return;
        foreach (var p in e.ps) if (p.kids != null) foreach (var k in p.kids) CollectScene(k);
    }

    // Camera.onPreCull: every member's scene effects for this camera
    static void DrawScenes(Camera cam)
    {
        for (int i = live.Count - 1; i >= 0; i--)
        {
            var c = live[i];
            if (c == null) { live.RemoveAt(i); continue; }
            if (c.hasScene) c.DrawScene(cam);
        }
    }

    // the scene effects on the layer of the first outfit renderer that is on and on a layer this camera renders; none: hidden
    // for this camera (culled / user-hidden member on Invisible, renderers switched off)
    void DrawScene(Camera cam)
    {
        int layer = -1, mask = cam.cullingMask;
        // a stage host (StageEffect) has no outfit: its scene instances are drawn on the host's layer
        if (stageHost && (mask & (1 << root.gameObject.layer)) != 0) layer = root.gameObject.layer;
        foreach (var r in outfit)
            if (r != null && r.enabled && r.gameObject.activeInHierarchy && (mask & (1 << r.gameObject.layer)) != 0) { layer = r.gameObject.layer; break; }
        if (layer < 0) return;
        sortFwd = cam.transform.forward;
        foreach (var it in insts)
        {
            if (it.offscreen) continue;
            var toUnity = Matrix4x4.Scale(new Vector3(-it.U, it.U, it.U));
            sortRoot = new Vector3(-it.U * it.rootWorld.t.x, it.U * it.rootWorld.t.y, it.U * it.rootWorld.t.z);
            sceneList.Clear();
            foreach (var e in it.em) CollectScene(e);
            sortLeft = 0;
            foreach (var e in sceneList) sortLeft += e.ed.renderer == 5 ? e.ps.Count : 1;
            foreach (var e in sceneList)
            {
                var ed = e.ed;
                if (!ed.draw || e.ps.Count == 0 || ed.mat == null) continue;
                if (ed.renderer == 5) { DrawModels(it, e, toUnity, layer, cam); continue; }
                if (e.nQuads == 0) continue;
                var b = e.mesh.bounds; b.center = SortCentreLocal(toUnity.inverse); e.mesh.bounds = b;
                Graphics.DrawMesh(e.mesh, toUnity, LayerMat(it, ed, cam), layer, cam, 0, null, ShadowCastingMode.Off, false);
            }
        }
    }

    // a screen-space list (offscreen effects, renderer+0x24 bit 0x100) has no depth test
    static readonly Dictionary<Material, Material> offMats = new Dictionary<Material, Material>();
    static Material OffMat(ED ed)
    {
        Material m;
        if (!offMats.TryGetValue(ed.mat, out m)) { m = new Material(ed.mat) { name = ed.mat.name + "_off" }; m.SetFloat("_ZTest", (int)CompareFunction.Always); m.SetFloat("_ZWrite", 0); m.SetFloat("_BbType", 3); offMats[ed.mat] = m; }
        return m;
    }

    void Grow(Emitter e, int n)
    {
        if (e.vp.Length >= n * 4) return;
        int cap = Math.Max(64, Math.Max(n, e.vp.Length / 2) * 2);
        e.vp = new Vector3[cap * 4]; e.uv = new Vector4[cap * 4]; e.dsp = new Vector4[cap * 4]; e.uv1 = new Vector4[cap * 4]; e.mul = new Vector4[cap * 4]; e.c1 = new Vector4[cap * 4]; e.add = new Vector4[cap * 4];
        e.idx = new int[cap * 6];
        for (int i = 0; i < cap; i++) { int b = i * 4, o = i * 6; e.idx[o] = b; e.idx[o + 1] = b + 1; e.idx[o + 2] = b + 2; e.idx[o + 3] = b + 1; e.idx[o + 4] = b + 3; e.idx[o + 5] = b + 2; }
    }

    // vertex colours (PS 0x1200017d reduced, see ArcEfx.shader): mul = COLOR0 * packed * TC6.a, c1 = COLOR1 * packed * TC6.a,
    // add = TC6.rgb * TC6.a; TC6 = (ED colour 2 * instance float rgb, RV(rv_55c) * instance float alpha) (375c40)
    void Colours(Inst_ it, ED ed, Particle p, out Vector4 mul, out Vector4 c1, out Vector4 add)
    {
        float pr = it.packed.r / 255f, pg = it.packed.g / 255f, pb = it.packed.b / 255f, pa = it.packed.a / 255f;
        float a6 = IEval(ref p.i55c, ref ed.rv55c) * it.fmul.w;
        var cc = Col0(p, ed);
        mul = new Vector4(cc.x * pr * a6, cc.y * pg * a6, cc.z * pb * a6, cc.w * pa);
        // COLOR1 rgb: colour state +0x54 (38cff4), = +0x44 every update when ED u57c != 0 (375c40), else 0
        c1 = ed.u57c != 0 ? new Vector4(p.c1rgb.x * pr * a6, p.c1rgb.y * pg * a6, p.c1rgb.z * pb * a6, 0f) : Vector4.zero;
        add = new Vector4(ed.col2.x * it.fmul.x * a6, ed.col2.y * it.fmul.y * a6, ed.col2.z * it.fmul.z * a6, 0f);
    }

    // 375c40: COLOR0 (+0xdc..+0xe8) = the colour state (+0xcc..+0xd8) times the parent particle's COLOR0 (context +0x18 = the
    // parent's block +0xa8, 378bf0) on ED colour flags 0x2000 (rgb) / 0x4000 (alpha)
    static Vector4 Col0(Particle p, ED ed)
    {
        var c = new Vector4(p.crgb.x, p.crgb.y, p.crgb.z, p.alpha);
        if ((ed.colorFlags & 0x6000) != 0 && p.par != null && p.par.ped != null)
        {
            var q = Col0(p.par, p.par.ped);
            if ((ed.colorFlags & 0x2000) != 0) { c.x *= q.x; c.y *= q.y; c.z *= q.z; }
            if ((ed.colorFlags & 0x4000) != 0) c.w *= q.w;
        }
        return c;
    }

    // ---------------------------------------------------------------- ring renderer (renderer 1)
    // 3903f0 per particle: geometry matrix 378cf0 (flags 4; ED+0x1444 != 0: flags 1 + 2fbcf0, not ported), then 390c60
    // (decompiled with angr, work/a390c60.c; the ParticleVertex path, ED+0x1f9c 0) writes rows x (segments + 1) vertex pairs
    // (inner, outer) drawn as one strip (primitive code 4, no index stream):
    //   size  sx, sy, sz = RV w / h / d * s2bc * s270 (371cc0 on +0x4a8 / +0x4c0 / +0x4d8)
    //   row k radius r = +0x520 + k * (+0x524 - +0x520) / rows (inner) and the next step (outer); height z = sz * +0x528 +
    //   k * (sz * +0x52c - sz * +0x528) / rows
    //   pair j at angle a = j * (ED angle * pi / 180 / segments): x = r sx sin a, y = r sy cos a (pair 0: x 0, y r sy); sin / cos
    //   from the 256-entry table 31df20 (sinf / cosf of i * 2 pi / 256 and the step to the next entry), indexed by the top
    //   8 bits of (long)(a * 683565248) and interpolated by the low 24 bits
    //   u of pair j = layer u0 + (j + 1) * du, du = (u1 - u0 + ED u repeat - 1) / segments (the arcade adds du before the
    //   first pair); v inner = ED v start + layer v0 + k * dv, outer + dv, dv = (ED v repeat - 1 + v1 - (v start + v0)) / rows
    //   packed colour (TEXCOORD7) = ring colour (inner: +0x530; outer: +0x538 when rows > 1, else +0x534) (x) the particle's
    //   packed colour (2f7510 = 259aa0); COLOR0 / COLOR1 / TEXCOORD6 as the other renderers
    // The second UV set (layer 1, +0x158), TEXCOORD4 (+0x180 RV) and TEXCOORD5 are written too; the reduced shader does not
    // read them (ring emitters here have no layer 1 texture).
    static float[] ringTab;
    static void RingTable()
    {
        if (ringTab != null) return;
        var t = new float[257 * 4];
        for (int i = 0; i < 257; i++)
        {
            float a0 = (float)(i * 0.00390625 * 6.2831854820251465), a1 = (float)((i + 1) * 0.00390625 * 6.2831854820251465);
            float s0 = (float)Math.Sin(a0), c0 = (float)Math.Cos(a0);
            t[i * 4] = s0; t[i * 4 + 1] = (float)Math.Sin(a1) - s0; t[i * 4 + 2] = c0; t[i * 4 + 3] = (float)Math.Cos(a1) - c0;
        }
        ringTab = t;
    }
    static void RingSinCos(float a, out float s, out float c)
    {
        uint v = (uint)(long)(a * 683565248f);
        int k = (int)(v >> 24) * 4;
        float f = (float)(double)(v & 0xffffff) * 5.960464477539063e-08f;
        s = f * ringTab[k + 1] + ringTab[k]; c = f * ringTab[k + 3] + ringTab[k + 2];
    }
    static string F4(float f) { return f.ToString("R", System.Globalization.CultureInfo.InvariantCulture); }
    static string Pk(Color32 c) { return c.r.ToString("x2") + c.g.ToString("x2") + c.b.ToString("x2") + c.a.ToString("x2"); }
    static Vector4 PkMul(Vector3 crgb, float alpha, float a6, Color32 pk)
    {
        return new Vector4(crgb.x * (pk.r / 255f) * a6, crgb.y * (pk.g / 255f) * a6, crgb.z * (pk.b / 255f) * a6, alpha * (pk.a / 255f));
    }
    void BuildRing(Inst_ it, Emitter e)
    {
        RingTable();
        var ed = e.ed; int n = e.ps.Count;
        int seg = ed.rSeg, rows = ed.rRows;
        if (seg < 1 || rows < 1) { e.nQuads = 0; return; }
        int per = (seg + 1) * rows * 2, nv = 0;
        foreach (var p in e.ps) if (!p.held) nv += per;
        if (e.vp.Length < nv || e.idx == null || e.idx.Length < Math.Max(0, nv - 2) * 3)
        {
            int cap = Math.Max(nv, e.vp.Length);
            e.vp = new Vector3[cap]; e.uv = new Vector4[cap]; e.mul = new Vector4[cap]; e.c1 = new Vector4[cap]; e.add = new Vector4[cap];
            e.idx = new int[Math.Max(1, cap - 2) * 3];
        }
        var L0 = ed.layers[0];
        bool uvx = LayerUV(ed);
        float invSeg = 1f / seg, invRows = 1f / rows;
        float step = ed.rAng * 0.017453294f * invSeg;
        int b = 0, ni = 0;
        foreach (var p in e.ps)
        {
            if (p.held) continue;
            float sx = IEval(ref p.wI, ref ed.w) * p.s2bc * p.s270.x, sy = IEval(ref p.hI, ref ed.h) * p.s2bc * p.s270.y, sz = IEval(ref p.dI, ref ed.d) * p.s2bc * p.s270.z;
            float u0 = p.u0, u1 = p.u1, v0 = p.v0, v1 = p.v1;
            if (uvx)
            {
                float su = p.uscl - 1f, sv = p.vscl - 1f;
                u0 = u0 - L0.uvPivot.x * su; u1 = u1 - L0.uvPivot.x * su + su;
                v0 = v0 - L0.uvPivot.y * sv; v1 = v1 - L0.uvPivot.y * sv + sv;
                float ou = Mathf.Clamp(p.uofs + p.su, -512f, 512f), ov = Mathf.Clamp(p.vofs + p.sv, -512f, 512f);
                u0 += ou; u1 += ou; v0 += ov; v1 += ov;
            }
            Vector4 mul, c1, add; Colours(it, ed, p, out mul, out c1, out add);
            float a6 = IEval(ref p.i55c, ref ed.rv55c) * it.fmul.w;
            var pIn = PkMul(p.crgb, p.alpha, a6, ByteMul(p.rcIn, it.packed));
            var pMid = PkMul(p.crgb, p.alpha, a6, ByteMul(rows > 1 ? p.rcMid : p.rcOut, it.packed));
            var pOut = PkMul(p.crgb, p.alpha, a6, ByteMul(p.rcOut, it.packed));
            var M = PMat(p, ed, false, e);
            bool log = RingLog != null && curTick >= RingT0 && curTick <= RingT1;
            if (log && ringW == null) ringW = new StreamWriter(RingLog, false);
            if (log)
                ringW.WriteLine("P " + curTick + " " + it.label + " " + ed.name + " " + e.ps.IndexOf(p) + "/" + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(e) + "/" + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(p) + " crgb " + F4(p.crgb.x) + " " + F4(p.crgb.y) + " " + F4(p.crgb.z)
                    + " a " + F4(p.alpha) + " a6 " + F4(a6) + " pk " + Pk(ByteMul(p.rcIn, it.packed)) + " " + Pk(ByteMul(rows > 1 ? p.rcMid : p.rcOut, it.packed)) + " " + Pk(ByteMul(p.rcOut, it.packed)));
            float dr = (p.rR1 - p.rR0) * invRows, rIn = p.rR0, rOut = dr + p.rR0;
            float zIn = sz * p.rH0, dz = (sz * p.rH1 - zIn) * invRows, zOut = zIn + dz;
            float du = (u1 - u0 + (ed.rURep - 1f)) * invSeg;
            float vIn = ed.rVStart + v0, dv = ((ed.rVRep - 1f) + v1 - vIn) * invRows, vOut = dv + vIn;
            for (int k = 0; k < rows; k++)
            {
                var cIn = k == 0 ? pIn : k == 1 ? pMid : pOut;
                var cOut = k == 0 ? pMid : pOut;
                float u = u0;
                for (int j = 0; j <= seg; j++)
                {
                    float s = 0f, c = 1f;
                    if (j > 0) RingSinCos(j == 1 ? step : (float)j * step, out s, out c);
                    u += du;
                    var pi = j == 0 ? new Vector3(0f, rIn * sy, zIn) : new Vector3(rIn * sx * s, rIn * sy * c, zIn);
                    var po = j == 0 ? new Vector3(0f, rOut * sy, zOut) : new Vector3(rOut * sx * s, rOut * sy * c, zOut);
                    if (log) { ringW.WriteLine("V " + F4(pi.x) + " " + F4(pi.y) + " " + F4(pi.z) + " " + F4(u) + " " + F4(vIn)); ringW.WriteLine("V " + F4(po.x) + " " + F4(po.y) + " " + F4(po.z) + " " + F4(u) + " " + F4(vOut)); }
                    e.vp[b] = M.P(pi); e.uv[b] = new Vector4(u, 1f - vIn, 0f, 0f); e.mul[b] = cIn; e.c1[b] = c1; e.add[b] = add; b++;
                    e.vp[b] = M.P(po); e.uv[b] = new Vector4(u, 1f - vOut, 0f, 0f); e.mul[b] = cOut; e.c1[b] = c1; e.add[b] = add; b++;
                }
                rIn += dr; rOut += dr; zIn += dz; zOut += dz; vIn += dv; vOut += dv;
            }
        }
        // one strip over all vertices (primitive code 4, 3903f0): triangle i = (i, i + 1, i + 2), every second one turned
        for (int i = 0; i + 2 < b; i++)
        {
            if ((i & 1) == 0) { e.idx[ni++] = i; e.idx[ni++] = i + 1; e.idx[ni++] = i + 2; }
            else { e.idx[ni++] = i + 1; e.idx[ni++] = i; e.idx[ni++] = i + 2; }
        }
        e.nQuads = ni / 3;
        var m = e.mesh;
        m.Clear(true);
        m.SetVertices(e.vp, 0, b, MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);
        m.SetUVs(0, e.uv, 0, b, MeshUpdateFlags.DontRecalculateBounds);
        m.SetUVs(1, e.mul, 0, b, MeshUpdateFlags.DontRecalculateBounds);
        m.SetUVs(2, e.c1, 0, b, MeshUpdateFlags.DontRecalculateBounds);
        m.SetUVs(3, e.add, 0, b, MeshUpdateFlags.DontRecalculateBounds);
        m.SetIndices(e.idx, 0, ni, MeshTopology.Triangles, 0, false);
        m.bounds = new Bounds(Vector3.zero, Vector3.one * 100000f);
    }

    // ---------------------------------------------------------------- trail renderer (renderer 6)
    // 3897b0: drawn only with more than one particle. 389d20 (mode 0, subdivisions 0, single-layer path; Check warns otherwise):
    //   points: the particles oldest -> newest (list +0x450 from the head), the first always, each next one only when it is
    //   more than 1e-5 from the last point taken; then the emitter's world translation (+0x60) when the emitter is endless
    //   (+0x4cc) or emitting (+0x4a4), else the newest particle, as one more point (with the last point's particle data) when
    //   more than 1e-5 from the last point. Point (3898c0): the raw particle position, width = RV w * s2bc * s270.x, segment
    //   length, running length; total length < 1e-5: nothing drawn.
    //   v of a point = v start (file 0x1448; flags 0x200000 with file 0x1440 > 0: total / file 0x1440) * (1 - run / total);
    //   packed colour = lerp(colour 0x145c, colour 0x144c, run / total) (11c170) (x) the particle's (2f7510)
    //   direction d = normalize(next - this) (the last point: the one before); side 0 = normalize(d.y - d.z, d.z - d.x, d.x -
    //   d.y) * width; side k = side 0 turned about d by k * pi / strips (cdef0)
    // 38b190 (stride 0x70): per strip k one triangle strip (38ac50 -> 334320 primitive 4) over the points, vertex pair
    // (pos - side k, u = layer u0; pos + side k, u = u1), v = lerp(layer v0, v1, point v); the layer UV state is the first
    // point's particle's; COLOR0 / COLOR1 / TEXCOORD6 per point's particle as the other renderers
    struct TrailPt { public Vector3 pos; public Particle p; public float len, run; }
    readonly List<TrailPt> trail = new List<TrailPt>();
    void BuildTrail(Inst_ it, Emitter e)
    {
        var ed = e.ed; e.nQuads = 0;
        if (e.ps.Count <= 1 || ed.tMode != 0 || ed.tSub != 0 || (ed.flags & 0x400000) != 0 || ed.rML != 0 || ed.space != 0 || ed.tSeg < 1) return;
        trail.Clear();
        float run = 0f;
        Particle last = null;
        foreach (var p in e.ps)
        {
            if (trail.Count == 0) { trail.Add(new TrailPt { pos = p.pos, p = p, len = 0f, run = 0f }); continue; }
            float l = (p.pos - trail[trail.Count - 1].pos).magnitude;
            if (l <= 1e-05f) continue;
            run += l; trail.Add(new TrailPt { pos = p.pos, p = p, len = l, run = run }); last = p;
        }
        if (last != null)
        {
            var fp = e.lifeInf || e.emitting ? e.world.t : e.ps[e.ps.Count - 1].pos;
            float l = (fp - trail[trail.Count - 1].pos).magnitude;
            if (l > 1e-05f) { run += l; trail.Add(new TrailPt { pos = fp, p = last, len = l, run = run }); }
        }
        if (run < 1e-05f || trail.Count < 2) return;
        int n = trail.Count, strips = ed.tSeg, nv = n * 2 * strips;
        if (e.vp.Length < nv || e.idx == null || e.idx.Length < Math.Max(0, nv - 2) * 3)
        {
            int cap = Math.Max(nv, e.vp.Length);
            e.vp = new Vector3[cap]; e.uv = new Vector4[cap]; e.mul = new Vector4[cap]; e.c1 = new Vector4[cap]; e.add = new Vector4[cap];
            e.idx = new int[Math.Max(1, cap - 2) * 3];
        }
        float vStart = ed.tVStart;
        if ((ed.flags & 0x200000) != 0 && ed.tVLen > 0f) vStart = run / ed.tVLen;
        // layer UV of the first point's particle (as the quad renderers)
        var p0 = trail[0].p; var L0 = ed.layers[0];
        float u0 = p0.u0, u1 = p0.u1, v0 = p0.v0, v1 = p0.v1;
        if (LayerUV(ed))
        {
            float su = p0.uscl - 1f, sv = p0.vscl - 1f;
            u0 = u0 - L0.uvPivot.x * su; u1 = u1 - L0.uvPivot.x * su + su;
            v0 = v0 - L0.uvPivot.y * sv; v1 = v1 - L0.uvPivot.y * sv + sv;
            float ou = Mathf.Clamp(p0.uofs + p0.su, -512f, 512f), ov = Mathf.Clamp(p0.vofs + p0.sv, -512f, 512f);
            u0 += ou; u1 += ou; v0 += ov; v1 += ov;
        }
        float step = Mathf.PI / strips;
        int b = 0, ni = 0;
        Vector3 d = Vector3.forward;
        for (int k = 0; k < strips; k++)
        {
            int sb = b;
            for (int i = 0; i < n; i++)
            {
                var t = trail[i]; var p = t.p;
                if (i + 1 < n) d = (trail[i + 1].pos - t.pos).normalized;
                float w = IEval(ref p.wI, ref ed.w) * p.s2bc * p.s270.x;
                var s0 = new Vector3(d.y - d.z, d.z - d.x, d.x - d.y).normalized * w;
                Vector3 side = s0;
                if (k > 0) { float s, c; SinCos(k * step, out s, out c); side = s0 * c + Vector3.Cross(d, s0) * s; }
                float f = t.run / run, v = vStart * (1f - f);
                float vv = v0 + (v1 - v0) * v;
                Vector4 mul, c1, add; Colours(it, ed, p, out mul, out c1, out add);
                var lc = new Color32((byte)(ed.tcStart.r + (ed.tcEnd.r - ed.tcStart.r) * f), (byte)(ed.tcStart.g + (ed.tcEnd.g - ed.tcStart.g) * f),
                    (byte)(ed.tcStart.b + (ed.tcEnd.b - ed.tcStart.b) * f), (byte)(ed.tcStart.a + (ed.tcEnd.a - ed.tcStart.a) * f));
                if (lc.r != 255 || lc.g != 255 || lc.b != 255 || lc.a != 255)
                    mul = new Vector4(mul.x * lc.r / 255f, mul.y * lc.g / 255f, mul.z * lc.b / 255f, mul.w * lc.a / 255f);
                e.vp[b] = t.pos - side; e.uv[b] = new Vector4(u0, 1f - vv, 0f, 0f); e.mul[b] = mul; e.c1[b] = c1; e.add[b] = add; b++;
                e.vp[b] = t.pos + side; e.uv[b] = new Vector4(u1, 1f - vv, 0f, 0f); e.mul[b] = mul; e.c1[b] = c1; e.add[b] = add; b++;
            }
            // one strip per side (primitive code 4): triangle i = (i, i + 1, i + 2), every second one turned
            for (int i = 0; i + 2 < 2 * n; i++)
            {
                if ((i & 1) == 0) { e.idx[ni++] = sb + i; e.idx[ni++] = sb + i + 1; e.idx[ni++] = sb + i + 2; }
                else { e.idx[ni++] = sb + i + 1; e.idx[ni++] = sb + i; e.idx[ni++] = sb + i + 2; }
            }
        }
        e.nQuads = ni / 3;
        var m = e.mesh;
        m.Clear(true);
        m.SetVertices(e.vp, 0, b, MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);
        m.SetUVs(0, e.uv, 0, b, MeshUpdateFlags.DontRecalculateBounds);
        m.SetUVs(1, e.mul, 0, b, MeshUpdateFlags.DontRecalculateBounds);
        m.SetUVs(2, e.c1, 0, b, MeshUpdateFlags.DontRecalculateBounds);
        m.SetUVs(3, e.add, 0, b, MeshUpdateFlags.DontRecalculateBounds);
        m.SetIndices(e.idx, 0, ni, MeshTopology.Triangles, 0, false);
        m.bounds = new Bounds(Vector3.zero, Vector3.one * 100000f);
    }

    void Build(Inst_ it, Emitter e)
    {
        if (e.ed.renderer == 1) { BuildRing(it, e); return; }
        if (e.ed.renderer == 6) { BuildTrail(it, e); return; }
        var ed = e.ed; int n = e.ps.Count;
        Grow(e, n);
        int q = 0;
        float U = it.U;
        bool bbPlane = (ed.renderer == 3 || ed.renderer == 4) && ed.bbType == 1;
        float cw = 1f, ch = 1f;
        if (ed.space == 1 && (ed.renderer == 3 || ed.renderer == 4) && !bbPlane)
        {
            cw = new Vector3(e.world.r0.x, e.world.r1.x, e.world.r2.x).magnitude; ch = new Vector3(e.world.r0.y, e.world.r1.y, e.world.r2.y).magnitude;
        }
        var L0 = ed.layers[0];
        bool uvx = LayerUV(ed);
        for (int i = 0; i < n; i++)
        {
            var p = e.ps[i];
            if (p.held) continue;
            float sx = IEval(ref p.wI, ref ed.w) * p.s2bc * p.s270.x * cw, sy = IEval(ref p.hI, ref ed.h) * p.s2bc * p.s270.y * ch;
            float px = p.pivot.x, py = p.pivot.y;
            Vector4 mul, c1, add; Colours(it, ed, p, out mul, out c1, out add);
            int b = q * 4;
            float u0 = p.u0, u1 = p.u1, v0 = p.v0, v1 = p.v1;
            if (uvx)
            {
                // 372960: scale about the pivot, then the offset (372860: layer +0x68 / +0x6c, clamped to +-512). The offset
                // taken is the layer's current value (+0x38 / +0x50, curves 0x204 / 0x205); the per-update step 377730
                // between them is untraced.
                float su = p.uscl - 1f, sv = p.vscl - 1f;
                u0 = u0 - L0.uvPivot.x * su; u1 = u1 - L0.uvPivot.x * su + su;
                v0 = v0 - L0.uvPivot.y * sv; v1 = v1 - L0.uvPivot.y * sv + sv;
                float ou = Mathf.Clamp(p.uofs + p.su, -512f, 512f), ov = Mathf.Clamp(p.vofs + p.sv, -512f, 512f);
                u0 += ou; u1 += ou; v0 += ov; v1 += ov;
            }
            QuadUV(ed, p, u0, u1, v0, v1);
            if (ed.l1 && e.uv1 != null)
            {
                // 38d674 (one-layer vertex, stride 0x70): TEXCOORD0.zw = layer 1's corner UV (layer state +0x158: +0x80 / +0x84 ..),
                // TEXCOORD5 = (layer 1 amount +0xd8, 0, 0, 0); layer 1's corners as layer 0's (372960: scale about the pivot, offset)
                var L1 = ed.layers[1];
                float a0 = 0f, a1 = 1f, b0 = 0f, b1 = 1f, s1 = p.uscl1 - 1f, t1 = p.vscl1 - 1f;
                a0 -= L1.uvPivot.x * s1; a1 = a1 - L1.uvPivot.x * s1 + s1; b0 -= L1.uvPivot.y * t1; b1 = b1 - L1.uvPivot.y * t1 + t1;
                float o1 = Mathf.Clamp(p.uofs1 + p.su1, -512f, 512f), o2 = Mathf.Clamp(p.vofs1 + p.sv1, -512f, 512f);
                a0 += o1; a1 += o1; b0 += o2; b1 += o2;
                for (int k = 0; k < 4; k++) e.uv1[b + k] = new Vector4((k & 1) == 0 ? a0 : a1, 1f - ((k & 2) == 0 ? b0 : b1), p.amt1, 0f);
            }
            if (ed.renderer == 4 && !bbPlane) { Stretch(e, p, b, sx, sy, px, py, U); }
            else if (ed.renderer == 3 && !bbPlane)
            {
                // 38e160 type 3: corners around the centre, turned by the z angle (+0x1b4) when |a| > 1e-5
                float x0 = -px * sx, x1 = (1f - px) * sx, y0 = py * sy, y1 = (py - 1f) * sy;
                float a = p.rot.z, s = 0f, c = 1f; bool turn = Mathf.Abs(a) > 1e-05f;
                if (turn) SinCos(a, out s, out c);
                for (int k = 0; k < 4; k++)
                {
                    float x = (k & 1) == 0 ? x0 : x1, y = (k & 2) == 0 ? y0 : y1;
                    if (turn) { float xr = x * c - y * s; y = x * s + y * c; x = xr; }
                    e.vp[b + k] = ed.space == 1 ? e.world.P(p.pos) : p.pos;
                    e.uv[b + k] = new Vector4(qu[k], 1f - qv[k], x * U, y * U);
                }
            }
            else
            {
                // 38dac0 plane (ED+0x4dc: 0 YZ, 1 XZ, 2 XY), then the particle matrix 378cf0 (flags 4); renderers 3 / 4 with
                // billboard type 1 then 2fbcf0 mode 1: rotation times the camera's yaw frame +0x240, the particle's translation
                // (the corner times the rotation goes in TEXCOORD4, the shader turns it by the frame)
                float A = sx * px, B = A - sx, C = sy * py, E = C - sy;
                var M = PMat(p, ed, false, e);
                for (int k = 0; k < 4; k++)
                {
                    Vector3 v;
                    float hu = (k & 1) == 0 ? B : A, hv = (k & 2) == 0 ? C : E;
                    if (ed.planeAxis == 0) v = new Vector3(0f, hu, hv);
                    else if (ed.planeAxis == 1) v = new Vector3((k & 1) == 0 ? A : B, 0f, hv);
                    else v = new Vector3(hu, hv, 0f);
                    if (bbPlane) { e.vp[b + k] = M.t; var dv = M.D(v) * U; e.dsp[b + k] = new Vector4(dv.x, dv.y, dv.z, 0f); }
                    else e.vp[b + k] = M.P(v);
                    e.uv[b + k] = new Vector4(qu[k], 1f - qv[k], 0f, 0f);
                }
            }
            for (int k = 0; k < 4; k++) { e.mul[b + k] = mul; e.c1[b + k] = c1; e.add[b + k] = add; }
            q++;
        }
        e.nQuads = q;
        var m = e.mesh;
        m.Clear(true);
        m.SetVertices(e.vp, 0, q * 4, MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);
        m.SetUVs(0, e.uv, 0, q * 4, MeshUpdateFlags.DontRecalculateBounds);
        m.SetUVs(1, e.mul, 0, q * 4, MeshUpdateFlags.DontRecalculateBounds);
        m.SetUVs(2, e.c1, 0, q * 4, MeshUpdateFlags.DontRecalculateBounds);
        m.SetUVs(3, e.add, 0, q * 4, MeshUpdateFlags.DontRecalculateBounds);
        if (ed.renderer == 4 || bbPlane) m.SetUVs(4, e.dsp, 0, q * 4, MeshUpdateFlags.DontRecalculateBounds);
        if (ed.l1 && e.uv1 != null) m.SetUVs(5, e.uv1, 0, q * 4, MeshUpdateFlags.DontRecalculateBounds);
        m.SetIndices(e.idx, 0, q * 6, MeshTopology.Triangles, 0, false);
        m.bounds = new Bounds(Vector3.zero, Vector3.one * 100000f);
    }
    // 38e160 type 4 (renderer 4, stretched billboard; ED+0x1210 == 1: direction = centre - previous centre = +0x5c): in the
    // billboard (view) frame d = normalize(disp), across = normalize(d.y, -d.x); length = height, times |d| * particle +0x2c4
    // (= ED+0x1240, file 0x1230, set at spawn 377ec9) with ED+0x94 bit 19, clamped to [ED+0x1244, ED+0x1248]; corners
    // along {py * len, (py - 1) * len} x across {-px * w, (1 - px) * w}. The view frame is the camera's, so the shader builds
    // the corners (ArcEfx.shader _Stretch): TEXCOORD0.zw = (across, along) in Unity metres, TEXCOORD4 = the displacement.
    // 372960 tail: the layer 0 rotation angle (RV +0x80 instance + the sum +0xcc) x sign +0xd4, degrees; when not 0 the four corners
    // turn about the pivot point lerp(corner 0, corner 3, layer pivot +0xd0 / +0xd4): u' = c.u + du cos - dv sin, v' = c.v + du sin
    // + dv cos (sin / cos from the 31df20 table)
    static readonly float[] qu = new float[4], qv = new float[4];
    static void QuadUV(ED ed, Particle p, float u0, float u1, float v0, float v1)
    {
        qu[0] = u0; qv[0] = v0; qu[1] = u1; qv[1] = v0; qu[2] = u0; qv[2] = v1; qu[3] = u1; qv[3] = v1;
        var L0 = ed.layers[0];
        if (L0.tex < 0 || (L0.flags & 1) == 0) return;
        float a = (IEval(ref p.uvRotI, ref L0.uvRot) + p.uvRotAcc) * p.uvRotSign;
        if (a == 0f) return;
        float cu = (1f - L0.uvPivot.x) * u0 + L0.uvPivot.x * u1, cv = (1f - L0.uvPivot.y) * v0 + L0.uvPivot.y * v1;
        float s, c; SinCos(a * 0.017453294f, out s, out c);
        for (int k = 0; k < 4; k++)
        {
            float du = qu[k] - cu, dv = qv[k] - cv;
            qu[k] = cu + (du * c - dv * s); qv[k] = cv + (du * s + dv * c);
        }
    }
    void Stretch(Emitter e, Particle p, int b, float sx, float sy, float px, float py, float U)
    {
        var ed = e.ed;
        Vector3 dir;
        if (ed.dirAlign == 1) dir = ed.space != 0 ? e.world.D(p.disp) : p.disp;
        else
        {
            var S = ed.space == 0 ? p.space : e.world;
            dir = Euler(p.rot.x, p.rot.y, p.rot.z).D(Inv3(S).r2);
        }
        float len = sy;
        if ((ed.memFlags & 0x80000) != 0) len = dir.magnitude * ed.sbm * sy;
        len = len < ed.lenMin ? ed.lenMin : len > ed.lenMax ? ed.lenMax : len;
        float a0 = py * len, a1 = (py - 1f) * len, c0 = -px * sx, c1 = (1f - px) * sx;
        var dv = new Vector4(dir.x, dir.y, dir.z, 0f);
        for (int k = 0; k < 4; k++)
        {
            e.vp[b + k] = ed.space == 1 ? e.world.P(p.pos) : p.pos;
            e.uv[b + k] = new Vector4(qu[k], 1f - qv[k], ((k & 1) == 0 ? c0 : c1) * U, ((k & 2) == 0 ? a0 : a1) * U);
            e.dsp[b + k] = dv;
        }
    }

    // c9e60 (rotation part): inverse of the 3x3
    static M34 Inv3(M34 m)
    {
        Vector3 a = m.r0, b = m.r1, c = m.r2;
        var x = Vector3.Cross(b, c); float det = Vector3.Dot(a, x);
        if (Mathf.Abs(det) < 1e-30f) return M34.Id;
        float k = 1f / det; var y = Vector3.Cross(c, a); var z = Vector3.Cross(a, b);
        return new M34 { r0 = new Vector3(x.x, y.x, z.x) * k, r1 = new Vector3(x.y, y.y, z.y) * k, r2 = new Vector3(x.z, y.z, z.z) * k };
    }
    // 378cf0: rotation (euler +0x1ac.. or the orientation quaternion +0x244 when flag 4), [scale (flag 2)], times the space
    // matrix +0x27c (space mode 0), translation = position
    // the layer 0 UV transform changes something (stage effects; the outfit effects' layers are identity)
    static bool LayerUV(ED ed)
    {
        var L = ed.layers[0];
        return L.uvScale != Vector2.one || L.scrollU != 0f || L.scrollV != 0f || L.uofs.b != 0f || L.uofs.a != 0f || L.vofs.b != 0f || L.vofs.a != 0f
            || Find(ed, 0x204) != null || Find(ed, 0x205) != null || Find(ed, 0x206) != null || Find(ed, 0x207) != null;
    }
    // space mode 1: no space matrix, translation = position, then times the emitter matrix (emitter +0x30)
    static M34 PMat(Particle p, ED ed, bool scale, Emitter e = null)
    {
        M34 M;
        if ((p.fl488 & 4) == 0) M = Euler(p.rot.x, p.rot.y, p.rot.z);
        else M = p.q244 != QId ? QMat(p.q244) : M34.Id;
        // ED+0x1210 == 1 (calls without flag 1): a particle that moved (265d00: a displacement component >= 1e-5) is turned by
        // arc(normalize(+0x5c)) after its rotation, and then the space matrix is left out
        bool aligned = false;
        if (ed.dirAlign == 1 && (Mathf.Abs(p.disp.x) >= 1e-05f || Mathf.Abs(p.disp.y) >= 1e-05f || Mathf.Abs(p.disp.z) >= 1e-05f))
        {
            M = M34.Mul(M, QMat(Arc(Nrm(p.disp)))); aligned = true;
        }
        if (scale)
        {
            float sx = IEval(ref p.wI, ref ed.w) * p.s2bc * p.s270.x, sy = IEval(ref p.hI, ref ed.h) * p.s2bc * p.s270.y, sz = IEval(ref p.dI, ref ed.d) * p.s2bc * p.s270.z;
            M.r0 *= sx; M.r1 *= sy; M.r2 *= sz;
        }
        if (ed.space == 1 && e != null) { M.t = p.pos; return M34.Mul(M, e.world); }
        if (!aligned) M = M34.Mul(M, p.space);
        M.t = p.pos;
        return M;
    }

    // ModelRenderer 38f060 / 38fc30: the particle's model with matrix flags 6, drawn with the model material program (live
    // capture, ArcEfx.shader _Model): vModifierColor = model+0x298 = packed * COLOR0 rgb * TC6.a, alpha * COLOR0.a (= mul),
    // vEmissionColor = material colour (TC6.rgb * TC6.a, TC6.a) (38f3a0)
    void DrawModels(Inst_ it, Emitter e, Matrix4x4 toUnity, int layer, Camera cam)
    {
        var ed = e.ed; if (ed.mesh == null) return;
        int k = 0;
        for (int i = 0; i < e.ps.Count; i++)
        {
            var p = e.ps[i];
            if (p.alpha == 0f) { sortLeft--; continue; }
            var M = PMat(p, ed, true, e);
            var m = new Matrix4x4();
            m.SetColumn(0, new Vector4(M.r0.x, M.r0.y, M.r0.z, 0f)); m.SetColumn(1, new Vector4(M.r1.x, M.r1.y, M.r1.z, 0f));
            m.SetColumn(2, new Vector4(M.r2.x, M.r2.y, M.r2.z, 0f)); m.SetColumn(3, new Vector4(M.t.x, M.t.y, M.t.z, 1f));
            // row-vector v * M == column-vector m * v with m's columns = M's rows
            var w = toUnity * m;
            float det = w.determinant;
            if (!(Mathf.Abs(det) > 1e-30f)) { sortLeft--; continue; }   // zero scale: nothing to draw
            // the draw order needs its own bounds centre per particle (see Draw): one copy of the model per drawn particle
            if (k == e.mdl.Count) { var cp = Instantiate(ed.mesh); cp.name = ed.mesh.name + "_" + k; e.mdl.Add(cp); own.Add(cp); }
            var mesh = e.mdl[k++];
            var b = ed.mesh.bounds; b.center = SortCentreLocal(w.inverse); b.extents = Vector3.one * 100000f; mesh.bounds = b;
            Vector4 mul, c1, add; Colours(it, ed, p, out mul, out c1, out add);
            add.w = IEval(ref p.i55c, ref ed.rv55c) * it.fmul.w;
            it.mpb.Clear(); it.mpb.SetVector("_Tint", mul); it.mpb.SetVector("_Add", add);
            Graphics.DrawMesh(mesh, w, LayerMat(it, ed, cam), layer, cam, 0, it.mpb, ShadowCastingMode.Off, false);
        }
    }

    void Dump(long tick)
    {
        if (DumpDir == null) return;
        bool all = DumpAll;   // -arcefxdump <dir> all: the particle counts every frame, no images
        if (!all && Array.IndexOf(DumpWhen.Split(','), tick.ToString()) < 0) return;
        foreach (var it in insts)
        {
            if (!it.offscreen || all) continue;
            var prev = RenderTexture.active; RenderTexture.active = it.rt;
            var t = new Texture2D(it.w, it.h, TextureFormat.RGBAFloat, false); t.ReadPixels(new Rect(0, 0, it.w, it.h), 0, 0); t.Apply();
            RenderTexture.active = prev;
            var px = t.GetPixels(); var o = new Texture2D(it.w, it.h, TextureFormat.RGBA32, false);
            for (int k = 0; k < px.Length; k++) { var c = px[k]; px[k] = new Color(Mathf.Clamp01(c.r), Mathf.Clamp01(c.g), Mathf.Clamp01(c.b), Mathf.Clamp01(c.a)); }
            o.SetPixels(px); o.Apply();
            Directory.CreateDirectory(DumpDir);
            var f = Path.Combine(DumpDir,it.label.Replace('/', '_').Replace('#', '_') + "_t" + tick + ".png");
            File.WriteAllBytes(f, o.EncodeToPNG()); Destroy(t); Destroy(o);
            Debug.Log("[ARCEFX] dump " + f);
        }
        // particle counts per instance (test aid)
        foreach (var it in insts)
        {
            var sb = new System.Text.StringBuilder("[ARCEFX] tick " + tick + " " + it.label + " particles");
            foreach (var e in it.em) sb.Append(" " + e.ps.Count);
            Debug.Log(sb.ToString());
            if (all || !(it.stage || it.sfx)) continue;
            foreach (var e in it.em)
                if (e.ps.Count > 0)
                {
                    var p = e.ps[0];
                    Debug.Log("[ARCEFX]   " + e.ed.name + " q" + e.nQuads + " pos " + p.pos + " rot " + p.rot + " crgb " + p.crgb + " a " + p.alpha
                        + " s2bc " + p.s2bc + " s270 " + p.s270 + " uv " + p.u0 + "," + p.v0 + "-" + p.u1 + "," + p.v1 + " held " + p.held);
                    // the same numbers as the arcade hook (efxmon_stats.py): emitter translation, mean position / displacement
                    Vector3 mp = Vector3.zero, md = Vector3.zero;
                    foreach (var q in e.ps) { mp += q.pos; md += q.disp; }
                    Debug.Log("[ARCEFX]   " + e.ed.name + " world " + e.world.t.ToString("F2") + " r0 " + e.world.r0.ToString("F2") + " n " + e.ps.Count
                        + " mean pos " + (mp / e.ps.Count).ToString("F2") + " mean disp " + (md / e.ps.Count).ToString("F4"));
                    // spread and size (hook: efxmon_stats.py spread): position std per axis, mean / std of s2bc x s270.x and of
                    // the quad width w x s2bc x s270.x
                    {
                        Vector3 m = mp / e.ps.Count, v2 = Vector3.zero; float ss = 0f, ss2 = 0f, ws = 0f;
                        foreach (var q in e.ps)
                        {
                            var dq = q.pos - m; v2 += Vector3.Scale(dq, dq);
                            float s = q.s2bc * q.s270.x; ss += s; ss2 += s * s; ws += IEval(ref q.wI, ref e.ed.w) * s;
                        }
                        int nq = e.ps.Count; float sm = ss / nq;
                        Debug.Log("[ARCEFX]   " + e.ed.name + " spread std (" + Mathf.Sqrt(v2.x / nq).ToString("F3") + ", " + Mathf.Sqrt(v2.y / nq).ToString("F3") + ", " + Mathf.Sqrt(v2.z / nq).ToString("F3")
                            + ") scale mean " + sm.ToString("F4") + " std " + Mathf.Sqrt(Mathf.Max(0f, ss2 / nq - sm * sm)).ToString("F4") + " width mean " + (ws / nq).ToString("F4"));
                    }
                    // child emitters with particles: mean distance from the child emitter's origin and mean |disp| by age (hook:
                    // efxmon_read.py parts)
                    foreach (var q in e.ps)
                        if (q.kids != null)
                            foreach (var k in q.kids)
                                if (k.ps.Count > 0)
                                {
                                    float dsum = 0f, vsum = 0f, amin = 1e9f, amax = 0f;
                                    foreach (var c in k.ps) { dsum += (c.pos - k.world.t).magnitude; vsum += c.disp.magnitude; amin = Mathf.Min(amin, c.age); amax = Mathf.Max(amax, c.age); }
                                    Debug.Log("[ARCEFX]     kid " + k.ed.name + " world " + k.world.t.ToString("F2") + " scl " + k.scl.ToString("F2") + " n " + k.ps.Count + " age " + amin.ToString("F0") + ".." + amax.ToString("F0")
                                        + " mean dist " + (dsum / k.ps.Count).ToString("F3") + " mean |disp| " + (vsum / k.ps.Count).ToString("F4"));
                                }
                }
        }
    }

    void OnDestroy()
    {
        foreach (var it in insts) if (it.cb != null) it.cb.Release();
        foreach (var o in own) if (o != null) Destroy(o);
        insts.Clear(); own.Clear();
    }
}
