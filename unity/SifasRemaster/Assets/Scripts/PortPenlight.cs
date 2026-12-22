// Port of LLAS.Scene.Live.LivePenlightTrack / LivePenlightMixer / LivePenlightClip driving
// LLAS.Scene.Live.Components.LiveCoreStagePenlight (audience penlights). Spec + offset mapping: library/ports/PortPenlight.md.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using LLAS.Scene.Live;
using LLAS.Scene.Live.Components;
using SifasStubTypes;

public class PortPenlight : LivePort
{
    // LiveCoreStagePenlight..ctor 0x2F7648C, PropertyToID in field order 0x18..0x84 (real offsets, see .md)
    static readonly int ColorsId = Shader.PropertyToID("_Colors");                         // 0x18
    static readonly int ColorsLengthId = Shader.PropertyToID("_ColorsLength");             // 0x1C
    static readonly int TintColorId = Shader.PropertyToID("_TintColor");                   // 0x20
    static readonly int FogIntensityId = Shader.PropertyToID("_FogIntensity");             // 0x24
    static readonly int RandomBrightnessId = Shader.PropertyToID("_RandomBrightness");     // 0x28
    static readonly int SwingModeId = Shader.PropertyToID("_SWING_MODE");                  // 0x2C
    static readonly int BeatLengthId = Shader.PropertyToID("_BeatLength");                 // 0x30
    static readonly int BeatOffsetId = Shader.PropertyToID("_BeatOffset");                 // 0x34
    static readonly int RandomDelayId = Shader.PropertyToID("_RandomDelay");               // 0x38
    static readonly int RandomUpId = Shader.PropertyToID("_RandomUp");                     // 0x3C
    static readonly int RandomSwingIntensityId = Shader.PropertyToID("_RandomSwingIntensity"); // 0x40
    static readonly int BasicYZ_MoveY = Shader.PropertyToID("_BasicYZ_MoveY");             // 0x44
    static readonly int BasicYZ_MoveZ = Shader.PropertyToID("_BasicYZ_MoveZ");             // 0x48
    static readonly int BasicYZ_RotateZ = Shader.PropertyToID("_BasicYZ_RotateZ");         // 0x4C
    static readonly int BasicYZ_SwingBackZ = Shader.PropertyToID("_BasicYZ_SwingBackZ");   // 0x50
    static readonly int BasicYZ_SwingPowerZ = Shader.PropertyToID("_BasicYZ_SwingPowerZ"); // 0x54
    static readonly int GrowthYZ_MoveY = Shader.PropertyToID("_GrowthYZ_MoveY");           // 0x58
    static readonly int GrowthYZ_MoveZ = Shader.PropertyToID("_GrowthYZ_MoveZ");           // 0x5C
    static readonly int GrowthYZ_RotateZ = Shader.PropertyToID("_GrowthYZ_RotateZ");       // 0x60
    static readonly int GrowthYZ_SwingBackZ = Shader.PropertyToID("_GrowthYZ_SwingBackZ"); // 0x64
    static readonly int GrowthYZ_SwingPowerY = Shader.PropertyToID("_GrowthYZ_SwingPowerY"); // 0x68
    static readonly int GrowthYZ_SwingPowerZ = Shader.PropertyToID("_GrowthYZ_SwingPowerZ"); // 0x6C
    static readonly int GrowthYZ_SwingBottomZ = Shader.PropertyToID("_GrowthYZ_SwingBottomZ"); // 0x70
    static readonly int BasicX_RotateX = Shader.PropertyToID("_BasicX_RotateX");           // 0x74
    static readonly int BasicX_MoveX = Shader.PropertyToID("_BasicX_MoveX");               // 0x78
    static readonly int BasicX_MoveY = Shader.PropertyToID("_BasicX_MoveY");               // 0x7C
    static readonly int SimpleXZ_RotateX = Shader.PropertyToID("_SimpleXZ_RotateX");       // 0x80
    static readonly int SimpleXZ_RotateZ = Shader.PropertyToID("_SimpleXZ_RotateZ");       // 0x84
    // swingModeKeywords (0x88), indexed by SwingModeType Stop=0, BasicYZ=1, GrowthYZ=2, BasicX=3, SimpleXZ=4
    static readonly string[] SwingModeKeywords = { "_SWING_MODE_STOP", "_SWING_MODE_BASIC_YZ", "_SWING_MODE_GROWTH_YZ", "_SWING_MODE_BASIC_X", "_SWING_MODE_SIMPLE_XZ" };
    const int MaxColorsLength = 12;   // LiveCoreStagePenlight.MaxColorsLength; mixer ctor 0x20F0EEC allocates Color[12]

    class Entry { public TimelineClip[] clips; public LiveCoreStagePenlight comp; public string path; }
    readonly List<Entry> entries = new List<Entry>();
    // LiveCoreStagePenlight.currentPosition (0x90), per component; ctor 0x2F7648C sets Vector3.zero
    readonly Dictionary<LiveCoreStagePenlight, Vector3> currentPosition = new Dictionary<LiveCoreStagePenlight, Vector3>();
    readonly HashSet<LiveCoreStagePenlight> started = new HashSet<LiveCoreStagePenlight>();

    public override bool Bind(TrackAsset track, TimelineClip[] clips, GameObject boundGo, string path)
    {
        if (!(clips[0].asset is LivePenlightClip)) return false;
        // LiveMixerBase.ProcessFrame 0x2B3996C: playerData cast to TComponent = LiveCoreStagePenlight; null -> nothing runs.
        var comp = boundGo != null ? boundGo.GetComponent<LiveCoreStagePenlight>() : null;
        if (comp == null) { Debug.LogWarning("[PORT] Penlight " + path + ": no LiveCoreStagePenlight on binding, mixer inactive"); return true; }
        entries.Add(new Entry { clips = clips, comp = comp, path = path });
        Debug.Log("[PORT] Penlight " + path + " x" + clips.Length + " on " + comp.name
            + " mats=" + (comp.materials != null ? string.Join(",", comp.materials.Select(m => m != null ? m.name + "/" + m.shader.name : "null").ToArray()) : "null")
            + " swing=" + string.Join(",", clips.Select(c => ((LivePenlightClip)c.asset).swingMode.ToString()).Distinct().ToArray())
            + " memberColors=" + string.Join(",", clips.Select(c => { var l = ((LivePenlightClip)c.asset).memberColors; return (l != null ? l.Count : 0).ToString(); }).Distinct().ToArray()));
        return true;
    }

    public override void Setup(Transform stageRoot, Camera cam)
    {
        // LiveCoreStageEffect.Initialize 0x2F6F4C4: the penlights (0x60) loop only does the inlined
        // LiveCoreStagePenlight.Initialize 0x2F747F0 (ComponentReferer 0xA8 = componentReferer); here the referer's only
        // use (LiveCoreMemberManager.CalculateMemberColor) is Fx.CalcColor. Empty array -> LLogger.Warn only.
        var comps = new List<LiveCoreStagePenlight>();
        int listed = 0;
        if (stageRoot != null)
        {
            foreach (var se in stageRoot.GetComponentsInChildren<LiveCoreStageEffect>(true))
                if (se.penlights != null) listed += se.penlights.Count(p => p != null);
            comps.AddRange(stageRoot.GetComponentsInChildren<LiveCoreStagePenlight>(true));
        }
        foreach (var e in entries) if (!comps.Contains(e.comp)) comps.Add(e.comp);
        foreach (var c in comps) Start(c);
        Debug.Log("[PORT] Penlight setup: tracks=" + entries.Count + " stageEffect.penlights=" + listed + " components=" + comps.Count);
    }

    // LiveCoreStagePenlight.Start 0x2F762A4 (MonoBehaviour.Start; our stub has none, so it is run once here)
    void Start(LiveCoreStagePenlight c)
    {
        if (c == null || started.Contains(c)) return;
        started.Add(c);
        if (!currentPosition.ContainsKey(c)) currentPosition[c] = Vector3.zero;
        if (c.materials == null || c.materials.Count == 0)
            Debug.LogWarning("[PORT] Penlight " + c.gameObject.name + ": Materials not set (game: LLogger.Warn)");
        if (c.materials == null) return;
        foreach (var m in c.materials)
        {
            if (m == null) continue;
            m.SetFloat(ColorsLengthId, 12f);
            m.SetColorArray(ColorsId, new Color[MaxColorsLength]);   // fixes the array size at 12
        }
    }

    readonly Color[] colorsBuf = new Color[MaxColorsLength];
    // a position (1-based timeline slot) whose member is hidden as "not in this song" (borrowed stage, ArcDance.HiddenSlots)
    bool NotInSong(int position)
    {
        if (ArcDance.HiddenSlots.Count == 0) return false;
        Transform r; return Fx.MemberRoots.TryGetValue(position, out r) && r != null && ArcDance.HiddenSlots.Contains(r);
    }
    bool loggedKept;
    public override void Tick(double t)
    {
        foreach (var e in entries)
        {
            // PreProcess 0x20F0384 (all real offsets): maxWeight(0x54)=0, position(0x58)=zero, tintColor(0x64)=UtilColor.Clear,
            // colorsLength(0x74)=0, colors(0x78)[0..11]=UtilColor.Clear, fog/rb/swingMode/beatLength/beatOffset=0,
            // randomDelay=zero, randomUp=zero, memset(0xB0, 0, 0x48) -> randomSwingIntensity .. simpleXZRotateZ = 0.
            // (UtilColor.Clear = static 0xA0, set from Color.clear in UtilColor..cctor 0x2960EB8.)
            float maxWeight = 0f;
            Vector3 position = Vector3.zero;
            Color tintColor = Color.clear;
            int colorsLength = 0;
            var colors = colorsBuf;   // one buffer for every entry (SetColorArray copies it); was a new array per entry and frame
            for (int i = 0; i < colors.Length; i++) colors[i] = Color.clear;
            float fogIntensity = 0f, randomBrightness = 0f;
            int swingMode = 0; float beatLength = 0f, beatOffset = 0f;
            Vector3 randomDelay = Vector3.zero; Vector4 randomUp = Vector4.zero;
            float randomSwingIntensity = 0f;
            float bYZMoveY = 0f, bYZMoveZ = 0f, bYZRotateZ = 0f, bYZSwingBackZ = 0f, bYZSwingPowerZ = 0f;
            float gYZMoveY = 0f, gYZMoveZ = 0f, gYZRotateZ = 0f, gYZSwingBackZ = 0f, gYZSwingPowerY = 0f, gYZSwingPowerZ = 0f, gYZSwingBottomZ = 0f;
            float bXRotateX = 0f, bXMoveX = 0f, bXMoveY = 0f, sXZRotateX = 0f, sXZRotateZ = 0f;

            // Process 0x20F0534, per active clip (clip offsets in the .md)
            foreach (var kv in Active(e.clips))
            {
                var a = (LivePenlightClip)kv.Key.asset; float w = kv.Value;
                if (maxWeight < w)
                {   // heaviest clip wins (not blended): swingMode 0x44, beatLength 0x48, beatOffset 0x4C
                    swingMode = a.swingMode; beatLength = a.beatLength; beatOffset = a.beatOffset;
                    maxWeight = w;
                }
                position += a.position * w;          // clip 0x18
                tintColor += a.tintColor * w;        // clip 0x24
                int n = a.memberColors != null ? a.memberColors.Count : 0;   // clip 0x38
                // CUSTOM (tester 12-16): on a borrowed stage (an arcade-only song on a donor MV) the donor's clips list the donor's
                // performers; the member colours of positions whose member is not in the song (ArcDance.HiddenSlots) are left out,
                // as SIFAS's own MVs list only their performers (census of all 333 3D MVs: 61 solo MVs one position, the 3-member
                // unit songs 3, the full groups 9). Entries with a fixed colour (type 0) stay. Nothing hidden: the game's list.
                bool threw = false; int k = 0;
                for (int i = 0; i < n; i++)
                {
                    var mc = a.memberColors[i];
                    if (n > 1 && mc.colorSpecifiedType != 0 && NotInSong(mc.memberPosition)) continue;
                    if (k >= MaxColorsLength) { threw = true; break; }   // game: IndexOutOfRange on colors[i] ends Process
                    // ComponentReferer -> LiveCoreMemberManager.CalculateMemberColor(type 0x10, color 0x14, memberPosition 0x24)
                    colors[k++] += Fx.CalcColor(mc.colorSpecifiedType, mc.color, mc.memberPosition) * w;
                }
                if (k == 0 && n > 0) { for (int i = 0; i < n && i < MaxColorsLength; i++) { var mc = a.memberColors[i]; colors[i] += Fx.CalcColor(mc.colorSpecifiedType, mc.color, mc.memberPosition) * w; } k = Math.Min(n, MaxColorsLength); }
                colorsLength = Math.Max(colorsLength, k);                     // System.Math.Max(int,int) (game: the clip's count)
                if (!loggedKept && k != n) { loggedKept = true; Debug.Log("[PORT] Penlight " + e.path + ": borrowed stage, " + k + " of " + n + " member colours kept (members in the song)"); }
                if (threw) { Debug.LogWarning("[PORT] Penlight " + e.path + ": memberColors > 12 (game throws)"); continue; }
                fogIntensity += a.fogIntensity * w;                 // clip 0x34
                randomBrightness += a.randomBrightness * w;         // clip 0x40
                randomDelay += a.randomDelay * w;                   // clip 0x50
                randomUp += a.randomUp * w;                         // clip 0x5C
                randomSwingIntensity += a.randomSwingIntensity * w; // clip 0x6C
                bYZMoveY += a.basicYZMoveY * w;                     // clip 0x70
                bYZMoveZ += a.basicYZMoveZ * w;                     // 0x74
                bYZRotateZ += a.basicYZRotateZ * w;                 // 0x78
                bYZSwingBackZ += a.basicYZSwingBackZ * w;           // 0x7C
                bYZSwingPowerZ += a.basicYZSwingPowerZ * w;         // 0x80
                gYZMoveY += a.growthYZMoveY * w;                    // 0x84
                gYZMoveZ += a.growthYZMoveZ * w;                    // 0x88
                gYZRotateZ += a.growthYZRotateZ * w;                // 0x8C
                // 0x20F0B5C..0x20F0B70 (disassembly): mixer.growthYZSwingBackZ(0xD4) += mixer.growthYZSwingBackZ * w.
                // The clip's growthYZSwingBackZ (0x90) is never read, so the value stays 0 (game bug, reproduced).
                gYZSwingBackZ += gYZSwingBackZ * w;
                gYZSwingPowerY += a.growthYZSwingPowerY * w;        // 0x94
                gYZSwingPowerZ += a.growthYZSwingPowerZ * w;        // 0x98
                gYZSwingBottomZ += a.growthYZSwingBottomZ * w;      // 0x9C
                bXRotateX += a.basicXRotateX * w;                   // 0xA0
                bXMoveX += a.basicXMoveX * w;                       // 0xA4
                bXMoveY += a.basicXMoveY * w;                       // 0xA8
                sXZRotateX += a.simpleXZRotateX * w;                // 0xAC
                sXZRotateZ += a.simpleXZRotateZ * w;                // 0xB0
            }

            // PostProcess 0x20F0C34 (runs every frame, also with no active clip)
            var c = e.comp;
            if (c == null) continue;
            ApplyPosition(c, position);
            ApplyColors(c, colorsLength, colors, tintColor, fogIntensity, randomBrightness);
            ApplySwingCommon(c, swingMode, beatLength, beatOffset, randomDelay, randomUp, randomSwingIntensity);
            var mats = c.materials;
            if (mats == null) continue;
            switch (swingMode)
            {
                case 0: break;   // Stop
                case 1:          // BasicYZ: inlined ApplySwingBasicYZ 0x2F75CCC
                    foreach (var m in mats) { if (m == null) continue;
                        m.SetFloat(BasicYZ_MoveY, bYZMoveY); m.SetFloat(BasicYZ_MoveZ, bYZMoveZ); m.SetFloat(BasicYZ_RotateZ, bYZRotateZ);
                        m.SetFloat(BasicYZ_SwingBackZ, bYZSwingBackZ); m.SetFloat(BasicYZ_SwingPowerZ, bYZSwingPowerZ); }
                    break;
                case 2:          // GrowthYZ: inlined ApplySwingGrowthYZ 0x2F75E6C
                    foreach (var m in mats) { if (m == null) continue;
                        m.SetFloat(GrowthYZ_MoveY, gYZMoveY); m.SetFloat(GrowthYZ_MoveZ, gYZMoveZ); m.SetFloat(GrowthYZ_RotateZ, gYZRotateZ);
                        m.SetFloat(GrowthYZ_SwingBackZ, gYZSwingBackZ); m.SetFloat(GrowthYZ_SwingPowerY, gYZSwingPowerY);
                        m.SetFloat(GrowthYZ_SwingPowerZ, gYZSwingPowerZ); m.SetFloat(GrowthYZ_SwingBottomZ, gYZSwingBottomZ); }
                    break;
                case 3:          // BasicX: inlined ApplySwingBasicX 0x2F76084
                    foreach (var m in mats) { if (m == null) continue;
                        m.SetFloat(BasicX_RotateX, bXRotateX); m.SetFloat(BasicX_MoveX, bXMoveX); m.SetFloat(BasicX_MoveY, bXMoveY); }
                    break;
                case 4:          // SimpleXZ: inlined ApplySwingSimpleXZ 0x2F761AC
                    foreach (var m in mats) { if (m == null) continue;
                        m.SetFloat(SimpleXZ_RotateX, sXZRotateX); m.SetFloat(SimpleXZ_RotateZ, sXZRotateZ); }
                    break;
                default: break;  // game throws ArgumentOutOfRangeException after the common applies
            }
        }
    }

    // ApplyPosition 0x2F75758: if !UtilVector.Approximately(currentPosition, position) { transform.position = position; currentPosition = position; }
    // UtilVector.Approximately 0x2963E50: (a - b).sqrMagnitude, as double, < 9.99999943962493e-11.
    void ApplyPosition(LiveCoreStagePenlight c, Vector3 position)
    {
        Vector3 cur;
        if (!currentPosition.TryGetValue(c, out cur)) cur = Vector3.zero;
        if ((double)(cur - position).sqrMagnitude < 9.99999943962493e-11) return;
        c.transform.position = position;
        currentPosition[c] = position;
    }

    // ApplyColors 0x2F75834, per material
    static void ApplyColors(LiveCoreStagePenlight c, int colorsLength, Color[] colors, Color tintColor, float fogIntensity, float randomBrightness)
    {
        if (c.materials == null) return;
        foreach (var m in c.materials)
        {
            if (m == null) continue;
            m.SetFloat(ColorsLengthId, (float)colorsLength);
            m.SetColorArray(ColorsId, colors);
            m.SetColor(TintColorId, tintColor);
            m.SetFloat(FogIntensityId, fogIntensity);
            m.SetFloat(RandomBrightnessId, randomBrightness);
        }
    }

    // ApplySwingCommon 0x2F759E8, per material; keyword i enabled iff i == swingMode, others disabled
    static void ApplySwingCommon(LiveCoreStagePenlight c, int swingMode, float beatLength, float beatOffset, Vector3 randomDelay, Vector4 randomUp, float randomSwingIntensity)
    {
        if (c.materials == null) return;
        foreach (var m in c.materials)
        {
            if (m == null) continue;
            m.SetFloat(SwingModeId, (float)swingMode);
            m.SetFloat(BeatLengthId, beatLength);
            m.SetFloat(BeatOffsetId, beatOffset);
            m.SetVector(RandomDelayId, (Vector4)randomDelay);   // Vector4.op_Implicit(Vector3): w = 0
            m.SetVector(RandomUpId, randomUp);
            m.SetFloat(RandomSwingIntensityId, randomSwingIntensity);
            for (int i = 0; i < SwingModeKeywords.Length; i++)
                if (swingMode == i) m.EnableKeyword(SwingModeKeywords[i]); else m.DisableKeyword(SwingModeKeywords[i]);
        }
    }
}
