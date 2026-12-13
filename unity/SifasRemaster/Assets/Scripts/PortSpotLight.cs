// Port of the member spot light AREA (LiveMemberSpotLightAreaTrack/Clip/Mixer + LiveCoreMemberSpotlightArea).
// Every behaviour below is traced in re/decomp; RVAs are libil2cpp. Field offsets are the real ones from re/dump/dump.cs
// (Ghidra's labels for LiveCoreMemberSpotlightArea are shifted by +8: label X == the real field 8 bytes earlier).
// The shaft, single ambient and member shadow tracks live in PortSpotLightShaft, PortSingleAmbient and PortMemberShadow.
// Spec: library/ports/PortSpotLight.md. DeepFind and CheckSame here are shared with PortSpotLightShaft.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using LLAS.Scene.Live;
using LLAS.Scene.Live.Components;
using SifasStubTypes;

public class PortSpotLight : LivePort
{
    // LiveCoreMemberSpotlightArea instance state (dump.cs TypeDefIndex 14835).
    class Area
    {
        public GameObject instance;   // 0x30 spotLightObjectInstance
        public Renderer renderer;     // 0x20 lightAreaRenderer = instance.GetComponent<Renderer>()      (Initialize 0x2F6E4B4)
        public Material material;     // 0x28 lightAreaMaterial = renderer ? renderer.material : null    (Initialize 0x2F6E4B4)
        public Color cachedColor = InvalidColor;   // 0x40 = UtilColor.InvalidColor (static +0xB0): .ctor 0x2F6E8CC (asm 0x2F6E93C..0x2F6E95C)
    }

    // .ctor 0x2F6E8CC: tintColorPropertyId (0x18) = Shader.PropertyToID("_TintColor")
    static readonly int TintColorId = Shader.PropertyToID("_TintColor");
    // UtilColor.cctor 0x2960EB8: InvalidColor (+0xB0) = Color(-0.5,-0.5,-0.5,-0.5) (asm 0x2961028..0x2961060)
    static readonly Color InvalidColor = new Color(-0.5f, -0.5f, -0.5f, -0.5f);

    // UtilColor.CheckSame 0x2960E4C: d = c1 - c2 (Color.op_Subtraction); d.r^2 + d.g^2 + d.b^2 + d.a^2 < 1e-5 (const 0x56F60FC,
    // fcmp + cset mi = strictly less).
    public static bool CheckSame(Color a, Color b)
    {
        var d = a - b;
        return d.r * d.r + d.g * d.g + d.b * d.b + d.a * d.a < 9.999999747378752e-06f;
    }

    // ComponentExtensions.DeepFind 0x28D7F2C (GameObject self, string name, bool includeInactive):
    //   self.GetComponentsInChildren<Transform>(includeInactive)       (0x28D7FC8: pre-order, includes self)
    //   .Where(c => c.gameObject != self)                              (<DeepFind>b__0 0x28D8E84: Object.op_Inequality)
    //   foreach t: t == self.transform -> next (0x28D8204); Regex.IsMatch(t.name, name) (static, 0x28D8254) -> return t.gameObject;
    //   none -> null.  The name is a regex pattern, so "Move" matches any name that contains "Move".
    public static GameObject DeepFind(GameObject self, string name, bool includeInactive)
    {
        if (self == null) return null;   // game: NRE
        var selfT = self.transform;
        foreach (var t in self.GetComponentsInChildren<Transform>(includeInactive))
        {
            if (t.gameObject == self) continue;
            if (t == selfT) continue;
            if (System.Text.RegularExpressions.Regex.IsMatch(t.name, name)) return t.gameObject;
        }
        return null;
    }

    readonly Dictionary<int, TimelineClip[]> tracks = new Dictionary<int, TimelineClip[]>();  // member slot -> clips
    readonly Dictionary<int, Area> areas = new Dictionary<int, Area>();

    public override bool Bind(TrackAsset track, TimelineClip[] clips, GameObject boundGo, string path)
    {
        if (clips == null || clips.Length == 0 || !(clips[0].asset is LiveMemberSpotLightAreaClip)) return false;
        // The track is bound to a LiveCoreMember; member-relative tracks are named "MemberN" (same convention as LiveEffects).
        int pos;
        pos = LivePort.MemberSlot(boundGo, track.name);
        if (pos <= 0) { Debug.LogWarning("[PORT] SpotLight area: unparsed track " + path); return true; }
        tracks[pos] = clips;
        Debug.Log("[PORT] SpotLight area bind " + path + " -> member " + pos + " (" + clips.Length + " clips)");
        return true;
    }

    public override void Setup(Transform stageRoot, Camera cam)
    {
        if (stageRoot == null || Fx == null || Fx.MemberRoots == null) return;
        var effect = stageRoot.GetComponentInChildren<LiveCoreStageEffect>(true);
        // LiveCoreStageEffect.Initialize 0x2F6F4C4: for each LiveCoreMember of memberManager.members.Take(memberInfos.Length):
        //   member.spotLightArea(0x70).SpotLightObjectInstance = spotLightAreaPrefab != null ? Instantiate<GameObject>(prefab) : null;
        //   member.spotLightArea.Initialize(referer, i).
        // Done for every member, independent of whether a track exists.
        if (effect == null || effect.spotLightAreaPrefab == null) return;
        if (ArcStageModel.HidesDonor) { Debug.Log("[PORT] SpotLight area: off (-arcstage replaces the donor stage)"); return; }   // CUSTOM, arcade stage prototype
        foreach (var kv in Fx.MemberRoots)
        {
            if (kv.Value == null) continue;
            var a = new Area { instance = UnityEngine.Object.Instantiate(effect.spotLightAreaPrefab) };
            Initialize(a, kv.Value);
            areas[kv.Key] = a;
        }
        Debug.Log("[PORT] SpotLight area: " + areas.Count + " instances of " + effect.spotLightAreaPrefab.name);
    }

    // LiveCoreMemberSpotlightArea.Initialize 0x2F6E4B4
    static void Initialize(Area a, Transform member)
    {
        if (a.instance == null) return;
        a.renderer = a.instance.GetComponent<Renderer>();
        a.material = a.renderer != null ? a.renderer.material : null;
        // members[index].gameObject.DeepFind("Move", false) (asm 0x2F6E6A0..0x2F6E6B4); instance.transform.SetParent(move.transform, false)
        var move = DeepFind(member.gameObject, "Move", false);
        if (move != null) a.instance.transform.SetParent(move.transform, false);
        else Debug.LogWarning("[PORT] SpotLight area: no Move node under " + member.name);   // game: NRE on move.transform
        // Initialize ends with a tail call to ResetColor 0x2F6663C (0x2F6E72C).
        ResetColor(a);
    }

    // LiveCoreMemberSpotlightArea.ResetColor 0x2F6663C: cachedColor(0x40) = UtilColor.InvalidColor (static +0xB0);
    // if (material) { material.SetColor(_TintColor, UtilColor.Clear (+0xA0)); renderer.enabled = false; }
    // (Renderer.set_enabled 0x40F229C; the game does not null-check the renderer.)
    static void ResetColor(Area a)
    {
        a.cachedColor = InvalidColor;
        if (a.material != null)
        {
            a.material.SetColor(TintColorId, Color.clear);
            if (a.renderer != null) a.renderer.enabled = false;
        }
    }

    public override void Tick(double t)
    {
        foreach (var kv in tracks)
        {
            Area a;
            if (!areas.TryGetValue(kv.Key, out a)) continue;   // IsValidComponent 0x20EB9AC: member.SpotLightArea != null
            // PreProcess 0x20EB6D8: color (mixer 0x54) = UtilColor.Clear (static +0xA0)
            Color color = Color.clear;
            // Process 0x20EB758: color += memberManager.CalculateMemberColor(clip.colorSpecifiedType 0x18, clip.color 0x1C,
            //                                                                  clip.memberPosition 0x2C) * weight
            foreach (var cw in Active(kv.Value))
            {
                var c = (LiveMemberSpotLightAreaClip)cw.Key.asset;
                color += Fx.CalcColor(c.colorSpecifiedType, c.color, c.memberPosition) * cw.Value;
            }
            // CUSTOM: a member hidden as "not in this song" (borrowed stage, ArcDance.HiddenSlots) keeps dancing the donor's
            // places unseen; her floor light would glow on an empty spot (91540, a solo: 9 floor lights, user 2026-11-21)
            Transform root;
            if (Fx.MemberRoots.TryGetValue(kv.Key, out root) && ArcDance.HiddenSlots.Contains(root)) color = Color.clear;
            // PostProcess 0x20EB958 -> member.SpotLightArea.ApplyColor(ref color) 0x2F6E730
            ApplyColor(a, color);
        }
    }

    // LiveCoreMemberSpotlightArea.ApplyColor 0x2F6E730
    static void ApplyColor(Area a, Color color)
    {
        if (a.material == null) return;                          // Object.op_Implicit(material) (0x2F6E7A0)
        if (CheckSame(color, a.cachedColor)) return;             // UtilColor.CheckSame 0x2960E4C (0x2F6E7D8)
        a.cachedColor = color;                                   // 0x40
        a.material.SetColor(TintColorId, color);                 // Material.SetColor (0x2F6E848)
        if (a.renderer != null) a.renderer.enabled = !Mathf.Approximately(color.a, 0f);   // Mathf.Approximately(a, 0) -> set_enabled(!b)
    }
}
