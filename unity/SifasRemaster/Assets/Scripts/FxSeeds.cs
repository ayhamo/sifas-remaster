using System.Collections.Generic;
using UnityEngine;

// -record only (player-only, the game does not do this): fixed particle seeds, so two recordings of the same build are
// pixel-identical. The SIFAS bundles ship most particle systems with autoRandomSeed on (10016: 95 of 2c7d47's systems and
// both so0016_wind systems of stage_effect 636249), and the game keeps it (PrefabControlPlayable's seed loop runs on the
// inactive instance and changes nothing, LiveEffects.cs CustomControlClip), so every play draws a new seed from Unity.
// Each system gets a seed from its scene path (FNV-1a of the names, and the sibling indices below the root): the same system gets
// the same seed in every run, and nothing outside -record changes. A system that is already running is restarted with the
// seed and simulated forward to the age it had (fixed time step, its own children are handled as their own entries), so
// only its random draws change, not its timing. Inactive systems (LiveEffects' clip instances, made at graph build) only
// get the seed; they start from it when their clip activates them.
public static class FxSeeds
{
    public static int Apply()
    {
        var all = new List<ParticleSystem>();
        foreach (var p in Resources.FindObjectsOfTypeAll<ParticleSystem>())
            if (p != null && p.gameObject.scene.IsValid()) all.Add(p);   // scene objects only, not prefab assets
        var age = new float[all.Count]; var run = new bool[all.Count]; var count = new int[all.Count];
        for (int i = 0; i < all.Count; i++)
        {
            var p = all[i];
            run[i] = p.isPlaying || p.isPaused || p.particleCount > 0;
            age[i] = p.time; count[i] = p.particleCount;
            if (run[i]) p.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
        }
        int n = 0;
        for (int i = 0; i < all.Count; i++)
        {
            var p = all[i];
            if (p.isPlaying) continue;   // Stop failed (should not happen): leave it as it was
            p.useAutoRandomSeed = false;
            p.randomSeed = Seed(p.transform);
            n++;
            if (run[i] && p.gameObject.activeInHierarchy)
            {
                p.Simulate(age[i], false, true, true);
                p.Play(false);
                if (Diag) { var m = p.main; Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[FXSEEDS] {0}: loop {1} prewarm {2} duration {3:F2} lifetime max {4:F2} time {5:F3} particles {6} -> {7} (realtime {8:F2})", Path(p.transform), m.loop, m.prewarm, m.duration, m.startLifetime.constantMax, age[i], count[i], p.particleCount, Time.realtimeSinceStartup)); }
            }
        }
        return n;
    }

    // TEST (-fxseedsdiag): one line per restarted system (its loop / prewarm settings, the age it is simulated to, its particle
    // count before the restart and after the simulation)
    static readonly bool Diag = System.Array.IndexOf(CmdArgs.All, "-fxseedsdiag") >= 0;
    static string Path(Transform t) { var s = t.name; for (t = t.parent; t != null; t = t.parent) s = t.name + "/" + s; return s; }

    static uint Seed(Transform t)
    {
        uint h = 2166136261u;
        for (; t != null; t = t.parent)
        {
            foreach (char c in t.name) { h ^= c; h *= 16777619u; }
            // sibling index below the root only: the order of root objects follows load order, which async loads may change
            // (two root instances of one prefab, e.g. two clips of one effect, then share a seed: still the same every run)
            if (t.parent != null) { h ^= (uint)t.GetSiblingIndex() + 0x9e37u; h *= 16777619u; }
        }
        return h == 0 ? 1u : h;
    }
}
