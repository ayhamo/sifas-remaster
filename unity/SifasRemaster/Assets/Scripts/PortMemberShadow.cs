// Port of LiveMemberShadowTrack / Clip / Mixer (LiveMixerBase<LiveMemberShadowBehaviour, LiveCoreMemberManager>).
// Drives the existing ShadowComponent port (unity/.../Scripts/MemberShadow.cs: ApplyShadowIndex / ApplyShadowScale).
// Read from the libil2cpp disassembly (Ghidra's field labels for this mixer are shifted). Spec: library/ports/PortMisc.md.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using LLAS.Scene.Live;
using LLAS.Scene.Live.Components;
using SifasStubTypes;

public class PortMemberShadow : LivePort
{
    readonly List<TimelineClip[]> tracks = new List<TimelineClip[]>();
    List<LLAS.Components.Members.ShadowComponent> shadows;

    public override bool Bind(TrackAsset track, TimelineClip[] clips, GameObject boundGo, string path)
    {
        if (clips == null || clips.Length == 0 || !(clips[0].asset is LiveMemberShadowClip)) return false;
        // Binding is the LiveCoreMemberManager: the mixer always writes every member, so the bound object is not needed.
        tracks.Add(clips);
        Debug.Log("[PORT] PortMemberShadow bind " + path + " (" + clips.Length + " clips)");
        return true;
    }

    public override void Setup(Transform stageRoot, Camera cam)
    {
        if (tracks.Count == 0) return;
        Resolve();
        Debug.Log("[PORT] PortMemberShadow setup: " + tracks.Count + " track(s), " + shadows.Count + " ShadowComponent(s)");
    }

    // LiveCoreMemberManager.ApplyShadowParameters 0x2F6B7A4 walks members 0x18 (= members.Take(memberInfos.Length),
    // Initialize 0x2F6887C) and uses member.shadow 0x80. LiveCoreMember.Initialize 0x2F64160:
    // shadow = shadow != null ? shadow : GetComponentInChildren<ShadowComponent>()  (includeInactive = false).
    // Fx.MemberRoots (slot 1..N) stands in for the member array.
    void Resolve()
    {
        shadows = new List<LLAS.Components.Members.ShadowComponent>();
        if (Fx == null || Fx.MemberRoots == null) return;
        foreach (var kv in Fx.MemberRoots.OrderBy(k => k.Key))
        {
            if (kv.Value == null) continue;
            var s = kv.Value.GetComponentInChildren<LLAS.Components.Members.ShadowComponent>();
            if (s != null) shadows.Add(s);
        }
    }

    public override void Tick(double t)
    {
        if (tracks.Count == 0) return;
        if (shadows == null || shadows.Count == 0) Resolve();
        foreach (var clips in tracks)
        {
            // PreProcess 0x20EB2C4: maxWeight 0x54, shadowIndex 0x58, shadowScaleX 0x5C, shadowScaleZ 0x60 = 0.
            float maxWeight = 0f, scaleX = 0f, scaleZ = 0f; int index = 0; bool processed = false;
            foreach (var kv in Active(clips))
            {
                var c = (LiveMemberShadowClip)kv.Key.asset; float w = kv.Value; processed = true;
                // Process 0x20EB2D0: if (maxWeight < weight) { shadowIndex = clip.shadowIndex 0x18; maxWeight = weight; }
                if (maxWeight < w) { index = c.shadowIndex; maxWeight = w; }
                scaleX += c.shadowScaleX * w;   // clip 0x1C
                scaleZ += c.shadowScaleZ * w;   // clip 0x20
            }
            // PostProcess 0x20EB3F0: IsProcessed ? ApplyShadowParameters(shadowIndex, scaleX, scaleZ)
            //                                    : ApplyShadowParameters(0, 1, 1)
            if (!processed) { index = 0; scaleX = 1f; scaleZ = 1f; }
            foreach (var s in shadows)
            {
                if (s == null) continue;
                s.ApplyShadowIndex(index);
                s.ApplyShadowScale(scaleX, scaleZ);
            }
        }
    }
}
