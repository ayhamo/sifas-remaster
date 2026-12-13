// Port of LLAS.Scene.Live.LiveFlashLightTrack / LiveFlashLightMixer / LiveFlashLightClip driving
// LLAS.Scene.Live.Components.LiveCoreStageFlashLight. Spec + offset mapping: library/ports/PortFlashLight.md.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using LLAS.Scene.Live;
using LLAS.Scene.Live.Components;
using SifasStubTypes;

public class PortFlashLight : LivePort
{
    // LiveCoreStageFlashLight..ctor 0x2F752F4: tintColorPropertyId(0x18)=_TintColor, speedPropertyId(0x1C)=_Speed, timePropertyId(0x20)=_SelfTime
    static readonly int TintColorId = Shader.PropertyToID("_TintColor");
    static readonly int SpeedId = Shader.PropertyToID("_Speed");
    static readonly int TimeId = Shader.PropertyToID("_SelfTime");
    const string FlashAllKeyword = "_FLASH_ALL_ON";   // const FlashAllKeyword (dump)

    class Entry { public TimelineClip[] clips; public LiveCoreStageFlashLight comp; public string path; }
    readonly List<Entry> entries = new List<Entry>();

    public override bool Bind(TrackAsset track, TimelineClip[] clips, GameObject boundGo, string path)
    {
        if (!(clips[0].asset is LiveFlashLightClip)) return false;
        // LiveMixerBase.ProcessFrame 0x2B3996C: playerData (the track binding) cast to TComponent = LiveCoreStageFlashLight;
        // when it is null nothing runs (no PreProcess/Process/PostProcess). The track is still claimed.
        var comp = boundGo != null ? boundGo.GetComponent<LiveCoreStageFlashLight>() : null;
        if (comp == null) { Debug.LogWarning("[PORT] FlashLight " + path + ": no LiveCoreStageFlashLight on binding, mixer inactive"); return true; }
        entries.Add(new Entry { clips = clips, comp = comp, path = path });
        Debug.Log("[PORT] FlashLight " + path + " x" + clips.Length + " on " + comp.name
            + " mat=" + (comp.material != null ? comp.material.name + "/" + comp.material.shader.name : "null")
            + " renderer=" + (comp.renderer as Renderer != null ? comp.renderer.name : "null")
            + " status=" + string.Join(",", clips.Select(c => ((LiveFlashLightClip)c.asset).status.ToString()).Distinct().ToArray())
            + " colorTypes=" + string.Join(",", clips.Select(c => ((LiveFlashLightClip)c.asset).colorSpecifiedType.ToString()).Distinct().ToArray()));
        return true;
    }

    public override void Setup(Transform stageRoot, Camera cam)
    {
        // LiveCoreStageEffect.Initialize 0x2F6F4C4: the flashlights (0x28) loop only does the inlined
        // LiveCoreStageFlashLight.Initialize 0x2F747F8 (ComponentReferer 0x38 = componentReferer). No material / renderer
        // change, so components without a track keep their serialized state; nothing to do per frame for them.
        int n = 0;
        if (stageRoot != null)
            foreach (var se in stageRoot.GetComponentsInChildren<LiveCoreStageEffect>(true))
                if (se.flashlights != null) n += se.flashlights.Count(f => f != null);
        Debug.Log("[PORT] FlashLight setup: tracks=" + entries.Count + " stageEffect.flashlights=" + n + " (untracked ones left as authored)");
    }

    public override void Tick(double t)
    {
        foreach (var e in entries)
        {
            // PreProcess 0x2928BD0: maxWeight(0x54)=0, tintColor(0x58)=Color.clear, status(0x68)=Off, time(0x6C)=0, speed(0x70)=0
            float maxWeight = 0f; Color tint = Color.clear; int status = 0; float time = 0f, speed = 0f;
            // Process 0x2928C08, per active clip:
            foreach (var kv in Active(e.clips))
            {
                var a = (LiveFlashLightClip)kv.Key.asset; float w = kv.Value;
                if (maxWeight < w)
                {   // clip.status(0x30) and the clip playable's local time come from the heaviest clip
                    status = a.status;
                    time = (float)kv.Key.ToLocalTime(t);
                    maxWeight = w;
                }
                // ComponentReferer -> LiveCoreMemberManager.CalculateMemberColor(colorSpecifiedType 0x18, tintColor 0x1C, memberPosition 0x2C) * w
                tint += Fx.CalcColor(a.colorSpecifiedType, a.tintColor, a.memberPosition) * w;
                speed += a.speed * w;   // clip.speed 0x34
            }
            Apply(e.comp, tint, status, time, speed);
        }
    }

    // PostProcess 0x2928E64: ApplyTintColor 0x2F74B48, ApplyFlashStatus 0x2F751C0, ApplyTime 0x2F75178, then a tail call to
    // ApplySpeed 0x2F75130 (0x2928F38).
    static void Apply(LiveCoreStageFlashLight c, Color tint, int status, float time, float speed)
    {
        var mat = c.material;                 // real 0x28
        var r = c.renderer as Renderer;       // real 0x30 (MeshRenderer)
        if (mat != null) mat.SetColor(TintColorId, tint);          // ApplyTintColor 0x2F74B48
        // ApplyFlashStatus 0x2F751C0 (FlashStatus Off=0, On=1, All=2; other values: no-op)
        if (status == 2) { if (r != null) r.enabled = true; if (mat != null) mat.EnableKeyword(FlashAllKeyword); }
        else if (status == 1) { if (r != null) r.enabled = true; if (mat != null) mat.DisableKeyword(FlashAllKeyword); }
        else if (status == 0) { if (r != null) r.enabled = false; }
        if (mat != null) mat.SetFloat(TimeId, time);               // ApplyTime 0x2F75178 (Material.SetFloatImpl)
        if (mat != null) mat.SetFloat(SpeedId, speed);             // ApplySpeed 0x2F75130 (tail call from PostProcess)
    }
}
