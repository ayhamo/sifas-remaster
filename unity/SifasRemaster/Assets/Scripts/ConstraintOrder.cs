using System;
using System.Linq;
using UnityEngine;
using UnityEngine.LowLevel;

// CUSTOM (Unity 6 migration): the member prefabs carry engine constraints (PositionConstraint on the hair roots, source the
// upper arm; RotationConstraint on the skirt roots, source a swing bone). Unity 2018.4, which the game shipped on, evaluates
// them in PreLateUpdate.ConstraintManagerUpdate after ScriptRunBehaviourLateUpdate, so they see the pose our LateUpdate
// scripts leave (ArcDance arcade arms, SwingSim skirt bones). Unity 6 evaluates them earlier, before LateUpdate, against the
// SIFAS clip pose, which moved the hair roots up to several cm and raised the hair / skirt swing counts. This moves the
// constraint step back after LateUpdate. -constraintorder 0 keeps the Unity 6 order (A/B).
static class ConstraintOrder
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void Apply()
    {
        var args = CmdArgs.All; int i = Array.IndexOf(args, "-constraintorder");
        bool on = !(i >= 0 && i + 1 < args.Length && args[i + 1] == "0");
        var loop = PlayerLoop.GetCurrentPlayerLoop();
        var subs = loop.subSystemList;
        if (subs == null) { Debug.LogWarning("[CONSTRAINT] no player loop"); return; }
        string where = null;
        for (int s = 0; s < subs.Length; s++)
        {
            var list = subs[s].subSystemList; if (list == null) continue;
            int c = Array.FindIndex(list, x => x.type != null && x.type.Name.Contains("Constraint"));
            if (c < 0) continue;
            int lu = Array.FindIndex(list, x => x.type != null && x.type.Name == "ScriptRunBehaviourLateUpdate");
            where = subs[s].type.Name + ": " + string.Join(", ", list.Select(x => x.type != null ? x.type.Name : "?").ToArray());
            if (!on) break;
            if (lu < 0 || c > lu) { where += " (already after LateUpdate or no LateUpdate here)"; break; }
            var l = list.ToList(); var cm = l[c]; l.RemoveAt(c); l.Insert(l.FindIndex(x => x.type != null && x.type.Name == "ScriptRunBehaviourLateUpdate") + 1, cm);
            subs[s].subSystemList = l.ToArray(); loop.subSystemList = subs;
            PlayerLoop.SetPlayerLoop(loop);
            where += " -> constraints moved after ScriptRunBehaviourLateUpdate";
            break;
        }
        Debug.Log("[CONSTRAINT] " + (on ? "" : "(-constraintorder 0) ") + (where ?? "no constraint step in the player loop"));
    }
}
