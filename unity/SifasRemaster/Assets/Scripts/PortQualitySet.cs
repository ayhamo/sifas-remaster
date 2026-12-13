// Live quality sets at Max 3D (spec, RVAs and the untraced parts: library/ports/PortQualitySet.md).
//  - The set is m_live_3d_asset.quality_setitng_set_id (GetQualitySetId 0x2656C48): set 1 = bg0007_02_s1 / bg0007_10_s1,
//    set 2 = bg0008_01_s1 / bg0008_10_s1, set 3 = every song stage. The port reads it from the loaded stage scene name.
//  - LiveTrackCollector.Collect 0x24D0550 + LiveQualityOperator.ApplyLiveQualityToTimeline 0x20F3A00 (called from
//    LiveDirector.BindTimeline 0x2924B2C after the bindings, before the graph is built): mute/unmute the category tracks.
//  - posteffect 0: LiveCoreCameraPostProcess.Initialize 0x2F63744 disables the post behaviour (PostFX.PostEffect).
//  - stage_overlay_effect 0: OverlayCamera cullingMask loses OverlayEffect (LiveCoreCameraManager.Initialize 0x2F61710,
//    asm 0x2F61914..0x2F6198C: get_StageOverlayEffect, then cullingMask &= ~(1 << NameToLayer("OverlayEffect"))).
//  - stage_display: enableStageDisplayParticleMask (LiveCoreStageManager.Initialize 0x2F753D0).
//  - split_screen 0: CreateSplitScreenEffect 0x2F6206C not called.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;

public static class PortQualitySet
{
    // m_live_quality_setting rows at quality_mode 10 (Max 3D), PortQualitySet.md §0.
    public class Row
    {
        public int set;
        public bool BaseLight, StageAmbient, StageAnimation, StageColoring, StageControl, StageOverlayEffect, StageFlashLight,
            StageDisplay, PostEffect, StageEmissive, StageAudience, MemberAmbient, MemberRimLight, MemberSpotLightArea,
            PropAmbient, PropRimLight, SplitScreen;
    }
    static Row Make(int set)
    {
        bool s3 = set == 3, s2 = set == 2;
        return new Row
        {
            set = set, BaseLight = s3, StageAmbient = s3, StageAnimation = s3 || s2, StageColoring = s3 || s2, StageControl = s3,
            StageOverlayEffect = s3, StageFlashLight = s3, StageDisplay = s3 || s2, PostEffect = s3, StageEmissive = s3, StageAudience = true,
            MemberAmbient = s3, MemberRimLight = s3, MemberSpotLightArea = s3, PropAmbient = s3, PropRimLight = s3, SplitScreen = s3,
        };
    }

    public static Row Current = Make(3);

    // Stage scene path/name -> set (SQL over m_live_mv / m_live_3d_asset, PortQualitySet.md §0). -qualityset N overrides (test).
    public static void SetFromStage(string scenePath)
    {
        var n = (System.IO.Path.GetFileNameWithoutExtension(scenePath ?? "") ?? "").ToLowerInvariant();
        int set = n.StartsWith("bg0007_02_s1") || n.StartsWith("bg0007_10_s1") ? 1
                : n.StartsWith("bg0008_01_s1") || n.StartsWith("bg0008_10_s1") ? 2 : 3;
        var a = CmdArgs.All; int i = Array.IndexOf(a, "-qualityset"), v;
        if (i >= 0 && i + 1 < a.Length && int.TryParse(a[i + 1], out v) && v >= 1 && v <= 3) set = v;
        Current = Make(set);
        Debug.Log("[QUALITY] stage " + n + " -> quality set " + set + " (Max 3D): posteffect=" + Current.PostEffect + " display=" + Current.StageDisplay
            + " overlay=" + Current.StageOverlayEffect + " split=" + Current.SplitScreen);
    }

    // NormalizeTrackName 0x20F3060.
    static string Norm(string n) { return n.Replace(" ", "").ToLower(); }

    // LiveTrackCollector.Collect 0x24D0550 / CollectChildTracksFromDifficultyTrack 0x24D1664: grandchildren of the exact-named roots.
    static Dictionary<string, TrackAsset> Collect(TimelineAsset tl, string rootName)
    {
        var d = new Dictionary<string, TrackAsset>();
        foreach (var root in tl.GetRootTracks())
            if (root.name == rootName)
                foreach (var diff in root.GetChildTracks())
                    foreach (var t in diff.GetChildTracks())
                    {
                        var k = Norm(t.name);
                        if (d.ContainsKey(k)) Debug.LogWarning("[QUALITY] duplicate track key " + rootName + "/" + k + " (the game's Dictionary.Add would throw)");
                        else d.Add(k, t);
                    }
        return d;
    }

    // MotionMisc "splitscreen" group present (IsSplitScreenEnabled needs it: the not-found callback 0x20F3B90 deactivates the effect).
    public static bool HasSplitScreenGroup(TimelineAsset tl) { return tl != null && Collect(tl, "MotionMisc").ContainsKey("splitscreen"); }

    // ApplyLiveQualityToTimeline 0x20F3A00. Runs for every set (set 3: unmute-all and the OverlayEffect override rule).
    public static void Apply(PlayableDirector dir, TimelineAsset tl, bool splitScreenEnabled)
    {
        var q = Current;
        int changed = 0;
        Action<Dictionary<string, TrackAsset>, string[], bool[]> mute = (tracks, names, flags) =>
        {
            for (int i = 0; i < names.Length; i++)   // MuteTracks 0x20F28A0, insertion order
            {
                TrackAsset g;
                if (!tracks.TryGetValue(Norm(names[i]), out g) || g == null) continue;   // not-found: only MotionMisc has a callback (split screen, handled by PortSplitScreen)
                foreach (var t in g.GetChildTracks()) changed += MuteTrack(t, dir, !flags[i]) ? 1 : 0;   // ApplyMuteToChildTracks 0x20F348C: one level
            }
        };
        mute(Collect(tl, "MotionMisc"), new[] { "SplitScreen" }, new[] { q.SplitScreen });
        mute(Collect(tl, "GlobalEffect"), new[] { "BaseLight" }, new[] { q.BaseLight });
        var stage = Collect(tl, "StageEffect");
        mute(stage, new[] { "Post", "Ambient", "Animation", "Coloring", "Control", "Flash Light", "Display", "Audience", "Emissive", "OverlayEffect" },
            new[] { q.PostEffect, q.StageAmbient, q.StageAnimation, q.StageColoring, q.StageControl, q.StageFlashLight, q.StageDisplay, q.StageAudience, q.StageEmissive, q.StageOverlayEffect });
        // 0x20F2B70 extra rule: OverlayEffect on and no split screen -> mute the first override of the group's first AnimationTrack.
        TrackAsset ov;
        if (q.StageOverlayEffect && !splitScreenEnabled && stage.TryGetValue("overlayeffect", out ov) && ov != null)
        {
            var a = ov.GetChildTracks().FirstOrDefault();
            if (a is AnimationTrack)
            {
                var o = a.GetChildTracks().FirstOrDefault();
                if (o is AnimationTrack) { changed += MuteTrack(o, dir, true) ? 1 : 0; Debug.Log("[QUALITY] OverlayEffect override muted: " + a.name + "/" + o.name); }
            }
        }
        // 0x20F3164: the game drives "Member Spot Light Shaft" with the MemberSpotLightArea flag.
        mute(Collect(tl, "MemberEffect"), new[] { "Member Ambient", "Member Rim Light", "Member Spot Light Area", "Member Spot Light Shaft" },
            new[] { q.MemberAmbient, q.MemberRimLight, q.MemberSpotLightArea, q.MemberSpotLightArea });
        // 0x20F331C: "Prop Coloring" uses the StageColoring flag.
        mute(Collect(tl, "PropEffect"), new[] { "Prop Ambient", "Prop Rim Light", "Prop Coloring" }, new[] { q.PropAmbient, q.PropRimLight, q.StageColoring });
        Debug.Log("[QUALITY] set " + q.set + ": " + changed + " track mute states changed");
    }

    // ApplyMuteToTrack 0x20F30E8 (+ IgnoreCategoryMute 0x20F377C, RemainsInMuted 0x20F37FC, InactivateBindingObject 0x20F387C).
    static bool MuteTrack(TrackAsset t, PlayableDirector d, bool muted)
    {
        if (t == null) return false;
        if (muted)
        {
            if (t is ActivationTrack) return false;
            if (t is AnimationTrack)
            {
                var b = d.GetGenericBinding(t);
                var go = b as GameObject ?? (b is Component ? ((Component)b).gameObject : null);
                if (go != null) { go.SetActive(false); Debug.Log("[QUALITY] deactivated " + go.name + " (bound to muted " + t.name + ")"); }
            }
        }
        bool was = t.muted;
        t.muted = muted;
        if (was != muted) Debug.Log("[QUALITY] " + (t.parent != null ? t.parent.name + "/" : "") + t.name + (muted ? " muted" : " unmuted"));
        return was != muted;
    }
}
