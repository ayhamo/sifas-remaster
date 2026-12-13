// Extension point for ported LLAS track mixers / stage components. Every non-abstract LivePort subclass in the assembly is
// instantiated once per MV (reflection), so a feature port is one self-contained file.
// Order per frame (LiveEffects.LateUpdate): each port Tick (class-name order), then the built-in mixers.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;

public abstract class LivePort
{
    public LiveEffects Fx;                 // CalcColor(type, color, memberPosition), MemberRoots, Director
    // Called for every output track that has clips, before LiveEffects' own handling. Return true to claim the track.
    // boundGo = director.GetGenericBinding(track) as GameObject (or the Component's gameObject), may be null.
    public virtual bool Bind(TrackAsset track, TimelineClip[] clips, GameObject boundGo, string path) { return false; }
    // Called once after all tracks were offered. stageRoot = the instantiated MainStage (stage model + effect), cam = main camera.
    public virtual void Setup(Transform stageRoot, Camera cam) { }
    // Every frame (LateUpdate, after the timeline evaluated). t = director.time.
    public virtual void Tick(double t) { }

    // Clips the game's LiveMixerBase would Process this frame, with weights (same helper the built-in mixers use).
    protected static IEnumerable<KeyValuePair<TimelineClip, float>> Active(TimelineClip[] clips) { return LiveMixerV2.Active(clips); }

    // Member slot of a LiveCoreMember-bound track: the bound object's "MemberN" ancestor (Live/Members/MemberN), else the
    // track name's trailing number ("Member3", "MemberSpotLightShaft3"). 0 = unknown.
    public static int MemberSlot(GameObject boundGo, string trackName)
    {
        int n;
        for (var t = boundGo != null ? boundGo.transform : null; t != null; t = t.parent)
            if (t.name.StartsWith("Member") && int.TryParse(t.name.Substring(6), out n)) return n;
        var m = System.Text.RegularExpressions.Regex.Match(trackName ?? "", @"(\d+)$");
        return m.Success && int.TryParse(m.Groups[1].Value, out n) ? n : 0;
    }

    // TEST: -noport PortA,PortB disables those ports.
    static readonly string[] NoPort = Arg("-noport");
    static string[] Arg(string n) { var a = CmdArgs.All; int i = Array.IndexOf(a, n); return i >= 0 && i + 1 < a.Length ? a[i + 1].Split(',') : new string[0]; }

    public static List<LivePort> CreateAll(LiveEffects fx)
    {
        return typeof(LivePort).Assembly.GetTypes()
            .Where(t => t.IsSubclassOf(typeof(LivePort)) && !t.IsAbstract)
            .Where(t => !NoPort.Contains(t.Name))
            .OrderBy(t => t.Name)
            .Select(t => { var p = (LivePort)Activator.CreateInstance(t); p.Fx = fx; return p; })
            .ToList();
    }
}
