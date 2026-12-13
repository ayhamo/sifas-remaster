using System.Collections.Generic;
using UnityEngine;

// The SIFAS foot blob shadows (ShadowComponent's toe shadows, MemberShadow.cs: the default meshes or the stage effect's
// memberShadowPrefabs, instanced under shadowL / shadowR) are hidden while a whole-body member shadow is drawn on the floor:
// RealShadows (Look > Shadows Real) or ArcShadow (the arcade shadow, on every arcade stage). User 2026-12-03: "when shadow is
// on, just hide foot blobs, we do not need it in any case". Each such system registers itself (Want); while one is registered,
// every blob renderer gets forceRenderingOff (never .enabled, which the game and ArcDance own), and the last one leaving shows
// them again. The blobs are found by structure, not by material name: every renderer under a ShadowComponent's shadowL / shadowR
// (also the HD stand-in copies and any instance made later: rescanned every second, re-applied every frame).
public static class MemberBlobs
{
    static readonly List<Object> owners = new List<Object>();
    static readonly List<Renderer> blobs = new List<Renderer>();
    static readonly HashSet<Renderer> set = new HashSet<Renderer>();
    static float nextScan; static int lastFrame = -1;

    public static void Want(Object owner, bool on)
    {
        owners.RemoveAll(o => o == null);
        if (on) { if (!owners.Contains(owner)) { owners.Add(owner); nextScan = 0f; } }
        else owners.Remove(owner);
        if (owners.Count == 0) Show();
        else Sync();
    }

    public static bool IsBlob(Renderer r) { return r != null && set.Contains(r); }

    // the owners call this every LateUpdate (once a frame does the work)
    public static void Sync()
    {
        if (Time.frameCount == lastFrame) return;
        owners.RemoveAll(o => o == null);
        if (owners.Count == 0) { Show(); return; }
        lastFrame = Time.frameCount;
        if (Time.unscaledTime >= nextScan) { nextScan = Time.unscaledTime + 1f; Scan(); }
        foreach (var b in blobs) if (b != null && !b.forceRenderingOff) b.forceRenderingOff = true;
    }

    static void Scan()
    {
        foreach (var sc in Object.FindObjectsByType<LLAS.Components.Members.ShadowComponent>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            foreach (var t in new[] { sc.shadowL, sc.shadowR })
                if (t != null)
                    foreach (var r in t.GetComponentsInChildren<Renderer>(true))
                        if (set.Add(r)) blobs.Add(r);
        blobs.RemoveAll(r => r == null);
        set.RemoveWhere(r => r == null);
    }

    static void Show()
    {
        foreach (var b in blobs) if (b != null) b.forceRenderingOff = false;
        blobs.Clear(); set.Clear(); lastFrame = -1;
    }
}
