// Port of how member-held props get attached to members: LiveCoreMemberManager.Initialize 0x2F6887C,
// FindMemberPropSkeleton 0x2F68D64, LiveCoreMember.Initialize 0x2F64160 (memberProp branch) and
// UnityObjectUtility.MergeHierarchy 0x296058C (read from the disassembly). Prop lighting / per-frame logic stays in
// PortProps.cs, which runs its Setup after this one (ports run in class-name order) and picks up the props under the
// member roots. Also the microphone stand's MemberPosition logic (PostInitialize 0x299B76C, OnLateUpdate 0x299BB88).
// Spec + what is NOT ported: library/ports/PortMisc.md.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using LLAS.Scene.Live;
using LLAS.Scene.Live.Components;
using SifasStubTypes;

public class PortMemberProps : LivePort
{
    const string MemberPropSkeletonPrefix = "ske_";   // LiveCoreMemberManager const (dump.cs TypeDefIndex 14828)

    public override void Setup(Transform stageRoot, Camera cam)
    {
        if (Fx == null || Fx.MemberRoots == null || Fx.MemberRoots.Count == 0) return;
        var slots = Fx.MemberRoots.Where(kv => kv.Value != null).OrderBy(kv => kv.Key).ToList();
        // Microphone stands: LiveMemberPropMicrophoneStand.Initialize 0x299B6EC (MemberPosition 0x48 = slot, scaler 0x58 =
        // GetComponent<LivePropScaler>()), then LiveCoreMember.PostInitialize 0x2F65B98 -> PostInitialize 0x299B76C.
        foreach (var kv in slots)
            foreach (var s in kv.Value.GetComponentsInChildren<LiveMemberPropMicrophoneStand>(true))
            {
                PostInitialize(s, kv.Key);
                var ns = kv.Value.GetComponentInChildren<LLAS.Scene.Live.Components.LiveCoreMemberNodeScaling>(true);
                stands.Add(new Stand { pos = kv.Key, scaler = s.GetComponent<LivePropScaler>(), scaling = ns });
            }
    }

    // PropSkeletonName of the current MV (null when there is no skeleton); LiveGlobalManager.PostInitailize 0x2F76CBC passes it
    // to the IK synchronizers (PortMemberIK.SetupBasic).
    public static string PropSkeletonName;

    // LiveCoreMemberManager.Initialize 0x2F6887C (the prop part). The game runs it in LiveDirector.PostprocessInitializeAsync
    // 0x292622C before BindTimeline 0x292656C, so MvPlayer calls this before its binding loop. Returns PropSkeletonName (0x98),
    // which the binding finder strips from the paths (LiveSceneBindObjectFinder.Find 0x295D2E8). Player stand-ins: manager =
    // the Members object, members = the "Member<N>" slots.
    public static string Merge(Transform manager, Dictionary<int, Transform> memberRoots)
    {
        PropSkeletonName = null;
        var slots = memberRoots.Where(kv => kv.Value != null).OrderBy(kv => kv.Key).ToList();
        if (manager == null || slots.Count == 0) return null;

        // The skeleton is already under the manager: LiveDirector.SpawnObjectAsync 0x2926694 (0x2926A94-0x2926BB4) instantiates
        // LiveAssetLoader.LivePropSkeleton.PropSkeletonPrefab (m_live_3d_asset.live_prop_skeleton_asset_path, loaded by
        // LivePropSkeletonAssetLoader 0x20F2488) under memberManager.transform, worldPositionStays false, name = prefab.name
        // (MvPlayer does this from the MV's live_prop_skeleton bundle). No prefab -> nothing to merge.
        var skeleton = FindMemberPropSkeleton(manager);
        if (skeleton == null) { Debug.Log("[PORT] PortMemberProps: no " + MemberPropSkeletonPrefix + "* prop skeleton"); return null; }
        string skeletonName = skeleton.name;

        // Initialize 0x2F6887C: Dictionary<string, Transform> of the skeleton's children by name (Dictionary.Add);
        // PropSkeletonName 0x98 = skeleton.name.
        var byName = new Dictionary<string, Transform>();
        for (int i = 0; i < skeleton.childCount; i++)
        {
            var c = skeleton.GetChild(i);
            if (byName.ContainsKey(c.name)) { Debug.LogError("[PORT] PortMemberProps: duplicate skeleton child " + c.name + " (the game's Dictionary.Add throws)"); continue; }
            byName.Add(c.name, c);
        }
        Debug.Log("[PORT] PortMemberProps setup: skeleton " + skeleton.name + " children=" + string.Join(",", byName.Keys.ToArray()) +
            " members=" + string.Join(",", slots.Select(kv => kv.Value.name).ToArray()));

        // For member i (memberPosition = i + 1): memberProp = TryGetValue(member.name); LiveCoreMember.Initialize:
        //   if (memberProp != null) MergeHierarchy(member.transform, memberProp, LayerMask.NameToLayer("Character"));
        //   MemberProps 0x90 = member.transform.GetComponentsInChildren<LivePropBasic>(true);
        //   LiveMemberPropBase -> Initialize(referer, memberPosition) (sets MemberPosition 0x48, then LivePropBasic.Initialize),
        //   else LivePropBasic.Initialize(referer); then LivePropBasic.SetCulling(true).
        // Player: Fx.MemberRoots[slot] stands in for the LiveCoreMember transform. The LivePropBasic.Initialize part and the
        // per-frame prop logic are PortProps.cs; MemberPosition is used by mic stands (Setup); SetCulling has no net effect (PortMisc.md).
        int layer = LayerMask.NameToLayer("Character");
        if (layer < 0) Debug.LogWarning("[PORT] PortMemberProps: no \"Character\" layer in this project; layers left unchanged");
        foreach (var kv in slots)
        {
            Transform prop;
            if (!byName.TryGetValue(kv.Value.name, out prop) || prop == null) continue;
            MergeHierarchy(kv.Value, prop, layer >= 0 ? (int?)layer : null);
            int n = kv.Value.GetComponentsInChildren<LivePropBasic>(true).Length;   // includes the LiveMemberPropBase subclasses
            Debug.Log("[PORT] PortMemberProps: merged " + prop.name + " into member " + kv.Key + " (" + n + " prop components)");
            foreach (var pb in kv.Value.GetComponentsInChildren<LivePropBasic>(true))
            {
                var rs = pb.GetComponentsInChildren<Renderer>(true);
                Debug.Log("[PORT] PortMemberProps:   prop " + pb.name + " under " + (pb.transform.parent != null ? pb.transform.parent.name : "-")
                    + " active=" + pb.gameObject.activeInHierarchy + " renderers=" + rs.Length
                    + " (" + string.Join(",", rs.Select(r => r.name + (r.enabled ? "" : "(off)") + ":" + (r.sharedMaterial != null ? r.sharedMaterial.shader.name : "nomat")).ToArray()) + ")"
                    + " localPos=" + pb.transform.localPosition.ToString("F3") + " scale=" + pb.transform.lossyScale.ToString("F2"));
            }
        }

        // Initialize 0x2F6887C, after every member: if (skeleton != null) Object.Destroy(skeleton.gameObject).
        UnityEngine.Object.Destroy(skeleton.gameObject);
        PropSkeletonName = skeletonName;
        return skeletonName;
    }

    class Stand { public int pos; public LivePropScaler scaler; public LLAS.Scene.Live.Components.LiveCoreMemberNodeScaling scaling; }
    readonly List<Stand> stands = new List<Stand>();

    // PostInitialize 0x299B76C: for i in colors: SetActive(i == MemberPosition - 1); on the active one only:
    //   mr = GetComponent<MeshRenderer>(); mat = colors[i].Material; if (mr != null && mat != null) { if (!matInstances (0x38)
    //   .ContainsKey(mat.name)) matInstances.Add(mat.name, new Material(mat)); inst = matInstances[mat.name];
    //   colors[i].Material = inst; mr.sharedMaterial = inst; } colors[i].Initialize(referer) (0x2F71344 -> ApplyPaletteTexture).
    void PostInitialize(LiveMemberPropMicrophoneStand s, int memberPosition)
    {
        if (s.colors == null) return;
        var matInstances = new Dictionary<string, Material>();
        for (int i = 0; i < s.colors.Count; i++)
        {
            var c = s.colors[i];
            if (c == null) continue;
            bool on = i == memberPosition - 1;
            c.gameObject.SetActive(on);
            if (!on) continue;
            var mr = c.GetComponent<MeshRenderer>(); var mat = c.material;
            if (mr != null && mat != null)
            {
                if (!matInstances.ContainsKey(mat.name)) matInstances.Add(mat.name, new Material(mat));
                var inst = matInstances[mat.name];
                c.material = inst; mr.sharedMaterial = inst;
            }
            // ApplyPaletteTexture 0x2F7134C (same port as the stage colorings, LiveEffects.BuildPalette)
            if (c.material != null)
            {
                Texture src = c.paletteTexture != null ? (Texture)c.paletteTexture : c.material.GetTexture("_PaletteTex");
                if (src != null) c.material.SetTexture("_PaletteTex", Fx.BuildPalette(src));
            }
            Debug.Log("[PORT] PortMemberProps: mic stand " + s.name + " member " + memberPosition + " colour " + c.name);
        }
    }

    // OnLateUpdate 0x299BB88: if (MemberPosition < 1 || scaler == null) return; y = Members[MemberPosition-1].Scaling.MoveScaleValue.y;
    // scaler.ApplyScale(new Vector3(y, y, y)) -> LivePropScaler.ApplyScale 0x299BB34: target.localScale = scale.
    public override void Tick(double t)
    {
        foreach (var s in stands)
        {
            if (s.pos < 1 || s.scaler == null || s.scaler.target == null) continue;
            float y = s.scaling != null ? s.scaling.MoveScaleValue.y : 1f;
            s.scaler.target.localScale = new Vector3(y, y, y);
        }
    }

    // FindMemberPropSkeleton 0x2F68D64: first child of the manager whose name StartsWith("ske_"), else null.
    static Transform FindMemberPropSkeleton(Transform manager)
    {
        if (manager == null) return null;
        for (int i = 0; i < manager.childCount; i++)
        {
            var c = manager.GetChild(i);
            if (c.name.StartsWith(MemberPropSkeletonPrefix)) return c;
        }
        return null;
    }

    // UnityObjectUtility.MergeHierarchy 0x296058C, instruction for instruction.
    static void MergeHierarchy(Transform to, Transform from, int? layer)
    {
        if (to == null || from == null) return;
        if (to.name != from.name) { Debug.LogError("Merge hierarchy failed because two GameObjects have different names"); return; }
        if (from.childCount == 0) return;
        // Snapshot of to's children (List<string> names + List<Transform>).
        var names = new List<string>(); var children = new List<Transform>();
        for (int i = 0; i < to.childCount; i++) { var c = to.GetChild(i); names.Add(c.name); children.Add(c); }
        // for (i = 0; i < from.childCount; i++) - childCount is re-read each pass, and a re-parented child shifts the
        // remaining siblings down, so the sibling right after a moved child is not visited (same as the game).
        for (int i = 0; i < from.childCount; i++)
        {
            var child = from.GetChild(i);
            int idx = names.IndexOf(child.name);
            if (idx >= 0) MergeHierarchy(children[idx], child, layer);
            else
            {
                child.SetParent(to, false);                                          // worldPositionStays = false
                if (layer.HasValue) SetLayerRecursively(child.gameObject, layer.Value);
            }
        }
    }

    // GameObjectExtension.SetLayerRecursively 0x28D96E8: gameObject.layer = layer; foreach child transform -> recurse.
    static void SetLayerRecursively(GameObject go, int layer)
    {
        go.layer = layer;
        foreach (Transform c in go.transform) SetLayerRecursively(c.gameObject, layer);
    }
}
