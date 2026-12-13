// Port of LiveStageSingleAmbientTrack / Clip / Mixer (LiveMixerBase<LiveStageSingleAmbientBehaviour, LiveCoreStageAmbient>).
// The track binds ONE LiveCoreStageAmbient (the built-in LiveStageAmbientMixer binds LiveCoreStage and writes its
// targetModel/targetEffect ambients). This port only ever touches the materials of the bound component.
// Spec + RVAs: library/ports/PortMisc.md. Field offsets are the real ones from re/dump/dump.cs (Ghidra's labels for
// LiveCoreStageAmbient are shifted: label X == the real field 8 bytes earlier).
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using LLAS.Scene.Live;
using LLAS.Scene.Live.Components;
using SifasStubTypes;

public class PortSingleAmbient : LivePort
{
    // UtilColor statics (dump.cs TypeDefIndex 6354): White 0x0, WhiteAlphaZero 0x10, Clear 0xA0, InvalidColor 0xB0.
    static readonly Color White = new Color(1f, 1f, 1f, 1f);
    static readonly Color WhiteA0 = new Color(1f, 1f, 1f, 0f);
    static readonly Color Clear = new Color(0f, 0f, 0f, 0f);
    static readonly Color Invalid = new Color(-0.5f, -0.5f, -0.5f, -0.5f);   // UtilColor .cctor 0x2961028 (as LiveEffects.cs)
    static bool IsInvalid(Color c) { return c.a < 0f; }                       // UtilColor.IsInvalidColor 0x2960EA8 (as LiveEffects.cs)

    // LiveCoreStageAmbient .ctor 0x2F71154: ambientPropertyId 0x18, tintPropertyId 0x1C, blendPropertyId 0x20.
    static readonly int AmbientId = Shader.PropertyToID("_AmbientColor");
    static readonly int TintId = Shader.PropertyToID("_TintColor");
    static readonly int BlendId = Shader.PropertyToID("_BlendColor");

    // Per bound LiveCoreStageAmbient (TypeDefIndex 14887) - only the state the writes depend on.
    class Target
    {
        public string path;
        public int order;                 // position among the output tracks offered to this port
        public TimelineClip[] clips;
        public LiveCoreStageAmbient comp;
        public List<Material> mats;       // materials 0x40
        public bool baseReceiver;         // reached by LiveBaseLightReciever.ApplyBaseLightColor 0x2F5FAC0
        // Initialize 0x2F700A8: baseAmbientColor 0xA8 = UtilColor.InvalidColor, baseTintColor 0xB8 = UtilColor.White.
        public Color baseAmbient = Invalid;
        public Color baseTint = White;
    }

    readonly List<Target> targets = new List<Target>();
    TimelineClip[] baseLight;             // LiveBaseLightTrack clips (observed, never claimed)
    int baseOrder = -1;
    int offered;

    public override bool Bind(TrackAsset track, TimelineClip[] clips, GameObject boundGo, string path)
    {
        int order = offered++;
        if (clips == null || clips.Length == 0) return false;
        if (clips[0].asset is LiveBaseLightClip)
        {
            // Not claimed: LiveEffects keeps handling it. Recorded so the base colours that LiveBaseLightMixer pushes into
            // every stage ambient can be reproduced for the bound component.
            baseLight = clips; baseOrder = order;
            return false;
        }
        if (!(clips[0].asset is LiveStageSingleAmbientClip)) return false;
        // TrackBinding = LiveCoreStageAmbient (LiveMixerBase<..., LiveCoreStageAmbient>).
        var comp = boundGo != null ? boundGo.GetComponent<LiveCoreStageAmbient>() : null;
        if (comp == null)
        {
            Debug.LogWarning("[PORT] PortSingleAmbient " + path + ": no LiveCoreStageAmbient on binding " + (boundGo != null ? boundGo.name : "null"));
            return true;
        }
        var t = new Target { path = path, order = order, clips = clips, comp = comp };
        t.mats = comp.materials != null ? comp.materials.ToList() : new List<Material>();
        targets.Add(t);
        Debug.Log("[PORT] PortSingleAmbient bind " + path + " -> " + comp.name + " (" + clips.Length + " clips, " + t.mats.Count + " mats)");
        return true;
    }

    public override void Setup(Transform stageRoot, Camera cam)
    {
        // LiveBaseLightReciever.ApplyBaseLightColor 0x2F5FAC0 calls ApplyBaseAmbientColor/ApplyBaseTintColor on, per stage:
        // stageModel.ambient (model 0x20), every stageModel.ambients[] (model 0x28) and stageEffect.ambient (effect 0x18).
        var receivers = new HashSet<LiveCoreStageAmbient>();
        if (stageRoot != null)
        {
            foreach (var m in stageRoot.GetComponentsInChildren<LiveCoreStageModel>(true))
            {
                if (m.ambient != null) receivers.Add(m.ambient);
                if (m.ambients != null) foreach (var a in m.ambients) if (a != null) receivers.Add(a);
            }
            foreach (var e in stageRoot.GetComponentsInChildren<LiveCoreStageEffect>(true))
                if (e.ambient != null) receivers.Add(e.ambient);
        }
        foreach (var t in targets)
        {
            t.baseReceiver = receivers.Contains(t.comp);
            Debug.Log("[PORT] PortSingleAmbient setup " + t.path + ": baseReceiver=" + t.baseReceiver +
                " baseLight=" + (baseLight == null ? "none" : (baseOrder < t.order ? "before" : "after")));
        }
    }

    public override void Tick(double time)
    {
        if (targets.Count == 0) return;

        // LiveBaseLightMixer (exists only with a base light track). PreProcess 0x292176C: sums start at UtilColor.Clear;
        // Process 0x2921858: += CalculateMemberColor(ambientColorType 0x18, ambientColor 0x1C / ambientTintColor 0x2C,
        // ambientMemberPosition 0x3C) * weight; PostProcess 0x2921C08: not processed -> ambient = InvalidColor,
        // tint = White; then ApplyBaseLightColor every frame.
        Color bAmb = Invalid, bTint = White;
        if (baseLight != null)
        {
            Color sa = Clear, st = Clear; bool any = false;
            foreach (var kv in Active(baseLight))
            {
                var b = (LiveBaseLightClip)kv.Key.asset; float w = kv.Value; any = true;
                sa += Fx.CalcColor(b.ambientColorType, b.ambientColor, b.ambientMemberPosition) * w;
                st += Fx.CalcColor(b.ambientColorType, b.ambientTintColor, b.ambientMemberPosition) * w;
            }
            if (any) { bAmb = sa; bTint = st; }
        }

        foreach (var t in targets)
        {
            bool applyBase = baseLight != null && t.baseReceiver;
            if (applyBase && baseOrder < t.order) ApplyBase(t, bAmb, bTint);
            Mix(t);
            if (applyBase && baseOrder > t.order) ApplyBase(t, bAmb, bTint);
        }
    }

    // LiveCoreStageAmbient.ApplyBaseAmbientColor 0x2F601CC + ApplyBaseTintColor 0x2F60384.
    void ApplyBase(Target t, Color amb, Color tint)
    {
        t.baseAmbient = amb;                                       // baseAmbientColor 0xA8 = color
        Set(t, AmbientId, IsInvalid(amb) ? WhiteA0 : amb);         // invalid -> defaultAmbientColor 0x48 (.ctor: WhiteAlphaZero)
        t.baseTint = tint;                                         // baseTintColor 0xB8 = color
        Set(t, TintId, tint);
    }

    // LiveStageSingleAmbientMixer PreProcess 0x20F71F0 / Process 0x20F72A8 / PostProcess 0x20F75BC.
    void Mix(Target t)
    {
        // PreProcess: ambientColor 0x54, tintColor 0x64, blendColor 0x74 = UtilColor.Clear.
        Color amb = Clear, tint = Clear, blend = Clear; bool processed = false;
        foreach (var kv in Active(t.clips))
        {
            var c = (LiveStageSingleAmbientClip)kv.Key.asset; float w = kv.Value; processed = true;
            // Clip: colorSpecifiedType 0x18, color 0x1C, tintColor 0x2C, blendColor 0x3C, memberPosition 0x4C;
            // ComponentReferer.MemberManager.CalculateMemberColor(type, colour, memberPosition) * weight, summed.
            amb += Fx.CalcColor(c.colorSpecifiedType, c.color, c.memberPosition) * w;
            tint += Fx.CalcColor(c.colorSpecifiedType, c.tintColor, c.memberPosition) * w;
            blend += Fx.CalcColor(c.colorSpecifiedType, c.blendColor, c.memberPosition) * w;
        }
        if (processed)
        {
            // ApplyAmbientColor 0x2F703F8: base invalid ? color : baseAmbientColor * color
            Set(t, AmbientId, IsInvalid(t.baseAmbient) ? amb : t.baseAmbient * amb);
            // ApplyTintColor 0x2F70788: baseTintColor * color
            Set(t, TintId, t.baseTint * tint);
            // ApplyBlendColor 0x2F70AB4 (tail call from PostProcess, 0x20F76B0): color as is
            Set(t, BlendId, blend);
        }
        else
        {
            // ApplyDefaultAmbientColor 0x2F70594: only when baseAmbientColor is invalid -> defaultAmbientColor (WhiteAlphaZero);
            // with a valid base nothing is written (the material keeps ApplyBaseAmbientColor's value).
            if (IsInvalid(t.baseAmbient)) Set(t, AmbientId, WhiteA0);
            // ApplyDefaultTintColor 0x2F708EC: defaultTintColor (.ctor: White)
            Set(t, TintId, White);
            // ApplyDefaultBlendColor 0x2F70BEC (tail call from PostProcess, 0x20F76F8): defaultBlendColor (.ctor: WhiteAlphaZero)
            Set(t, BlendId, WhiteA0);
        }
    }

    // The game skips the loop when UtilColor.CheckSame(new, cached*) holds; with this port as the only writer of these
    // materials an unconditional write gives the same material state.
    static void Set(Target t, int id, Color c)
    {
        foreach (var m in t.mats) if (m != null) m.SetColor(id, c);
    }
}
