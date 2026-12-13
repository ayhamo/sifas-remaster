// Member culling (hide/show), ported from the game. Spec: library/ports/TraceInvisible.md.
// The game hides a member by moving every Renderer GameObject to layer "Invisible" (21, which no game camera renders) and
// shows it by writing layer "Character" (16), never the original layer:
//   CommonCoreMemberCuller.Initialize 0x27C0E04 (layers by name), GetRenderLayerObject 0x27C3040
//   (GetComponentsInChildren<Renderer>(true) -> gameObjects), SetLayerToTargets 0x27C2F04, CommonCoreMember.SetCulling 0x27C0D58.
// One shared state per member; every caller (SetupMemberVisibility, LiveMemberCullerTrack, skill cut-ins) writes it, last
// writer wins. Custom player options that hide members should call SetCulling here too.
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;

public static class PortCulling
{
    public static int InvisibleLayer { get { int l = LayerMask.NameToLayer("Invisible"); return l >= 0 ? l : 21; } }
    public static int CharacterLayer { get { int l = LayerMask.NameToLayer("Character"); return l >= 0 ? l : 16; } }

    // userHidden / extra: CUSTOM (CameraModes "hide member", library/docs/CAMERA_MODES.md). Never set by the game's paths; while false
    // Apply behaves exactly as the game's SetLayerToTargets.
    class Member { public Transform root; public GameObject[] targets; public bool initialCulled, culled, userHidden; public Dictionary<GameObject, int> extra; }
    static readonly Dictionary<int, Member> members = new Dictionary<int, Member>();

    // CommonCoreMember.Awake (SetCulling(true)) + LiveCoreMember.Initialize 0x2F64160: hide, merge the props (PortMemberProps.Merge,
    // already done), hide the props, UpdateCullingCache @0x2F649A4 (so the prop renderers are in the cache), then show everything
    // @0x2F64A64. Net effect: every renderer under the member is on layer Character and the member is shown.
    public static void Initialize(Dictionary<int, Transform> memberRoots)
    {
        members.Clear(); ShowAll = false; Arcade = false;
        foreach (var kv in memberRoots.Where(x => x.Value != null))
        {
            var m = new Member { root = kv.Value };
            Cache(m);
            members[kv.Key] = m;
            Apply(m, true);
            Apply(m, false);
        }
    }

    // LiveDirector.SetupMemberVisibility 0x2925328 (called @0x292657C, after BindTimeline): for each member,
    //   InitialCulled = !TimelineUtility.ContainsTrack<AnimationTrack>(director, { BodyParts.gameObject, BodyParts.Animator });
    //   SetCulling(InitialCulled). ContainsTrack 0x3F73878 compares GetGenericBinding instance IDs.
    // Player: BodyParts = the slot's "Model" (the Animator the body tracks bind to).
    public static void SetupMemberVisibility(PlayableDirector director, TimelineAsset timeline)
    {
        var anims = timeline.GetOutputTracks().OfType<AnimationTrack>().Select(t => director.GetGenericBinding(t)).Where(b => b != null)
            .Select(b => b.GetInstanceID()).ToList();
        foreach (var kv in members.OrderBy(x => x.Key))
        {
            var anim = kv.Value.root.GetComponentInChildren<Animator>(true);
            bool has = anim != null && (anims.Contains(anim.GetInstanceID()) || anims.Contains(anim.gameObject.GetInstanceID()));
            kv.Value.initialCulled = !has;
            SetCulling(kv.Key, !has);
            if (!has) Debug.Log("[PORT] Culling: member " + kv.Key + " has no bound AnimationTrack, hidden (SetupMemberVisibility)");
        }
    }

    public static bool Has(int slot) { return members.ContainsKey(slot); }
    public static bool IsCulled(int slot) { Member m; return members.TryGetValue(slot, out m) && m.culled; }

    // CommonCoreMember.SetCulling 0x27C0D58 -> SetLayerToTargets 0x27C2F04 on the cached targets.
    public static void SetCulling(int slot, bool culled)
    {
        Member m;
        if (members.TryGetValue(slot, out m)) Apply(m, culled);
    }

    // LiveCoreMemberManager.ResetToInitialCulling 0x2F6A5E4: SetCulling 0x27C0D58 (InitialCulled@0x98) for every member
    // (the per-member LiveCoreMember.ResetToInitialCulling 0x2F660FC does the same for one member).
    public static void ResetToInitialCulling()
    {
        foreach (var m in members.Values) Apply(m, m.initialCulled);
    }

    // CUSTOM (remaster): renderers made under a member after Initialize that belong to her body (ArcHd's arcade outfit / HD
    // meshes under <under>) join her cache and take her current state, so a culled member hides whole (before: the SIFAS
    // head went to Invisible and the arcade body stayed). Only those: the game's cache stays as it is (the member shadows,
    // made later, are not in it). Register: a slot made after Initialize (ArcHd.AddSlots), shown like a member with a body
    // track.
    public static void AddTargets(int slot, Transform under)
    {
        Member m;
        if (under == null || !members.TryGetValue(slot, out m)) return;
        var add = under.GetComponentsInChildren<Renderer>(true).Select(r => r.gameObject);
        m.targets = m.targets.Concat(add).Distinct().ToArray();
        Apply(m, m.culled);
    }
    // <root> is a copy of slot <like>'s member: its cache is the copy's counterpart of <like>'s (same paths), so the renderers
    // made after the game's cache (shadows) stay out of it here too
    public static void Register(int slot, Transform root, int like)
    {
        if (root == null) return;
        var m = new Member { root = root };
        Member src;
        if (members.TryGetValue(like, out src))
            m.targets = src.targets.Where(g => g != null && g.transform.IsChildOf(src.root)).Select(g => Counterpart(src.root, root, g.transform))
                                   .Where(t => t != null).Select(t => t.gameObject).Distinct().ToArray();
        else Cache(m);
        members[slot] = m;
        Apply(m, false);
    }
    static Transform Counterpart(Transform srcRoot, Transform dstRoot, Transform t)
    {
        var path = new List<int>();
        for (var x = t; x != srcRoot; x = x.parent) path.Add(x.GetSiblingIndex());
        var d = dstRoot;
        for (int i = path.Count - 1; i >= 0 && d != null; i--) d = path[i] < d.childCount ? d.GetChild(path[i]) : null;
        return d;
    }

    static void Cache(Member m)
    {
        m.targets = m.root.GetComponentsInChildren<Renderer>(true).Select(r => r.gameObject).Distinct().ToArray();
    }

    // CUSTOM: the user's "hide member" (CameraModes). The game's culling state (culled) is kept and still written by every game
    // caller; the member is drawn only when neither hides it. Renderers outside the game's cache (member shadows, spawned after
    // Initialize) are moved to Invisible too and get their own layer back on show.
    // ShowAll (custom camera modes): the game's per-shot culling (LiveMemberCullerTrack etc.) is still recorded in m.culled but not
    // drawn, so every animated member stays visible around a free camera; members without a body track (InitialCulled) stay hidden.
    // Turning it off re-applies the game's current state.
    public static bool ShowAll { get; private set; }
    public static void SetShowAll(bool on)
    {
        if (ShowAll == on) return;
        ShowAll = on;
        foreach (var m in members.Values) Apply(m, m.culled);
    }
    // Arcade (remaster, ArcDance): the arcade dance/camera puts the members in the arcade formation and films arcade shots, so the
    // SIFAS per-shot culling never fits it. Same effect as ShowAll but its own flag, so the camera-mode switch (CameraModes sets
    // ShowAll false on going back to Original) cannot turn the SIFAS culling back on under the arcade camera. Reset per MV.
    public static bool Arcade { get; private set; }
    public static void SetArcade(bool on)
    {
        if (Arcade == on) return;
        Arcade = on;
        foreach (var m in members.Values) Apply(m, m.culled);
    }
    public static bool IsInitiallyCulled(int slot) { Member m; return members.TryGetValue(slot, out m) && m.initialCulled; }
    public static bool IsUserHidden(int slot) { Member m; return members.TryGetValue(slot, out m) && m.userHidden; }
    public static bool SetUserHidden(int slot, bool hidden)
    {
        Member m;
        if (!members.TryGetValue(slot, out m) || m.userHidden == hidden) return m != null;
        m.userHidden = hidden;
        if (hidden)
        {
            m.extra = new Dictionary<GameObject, int>();
            var cached = new HashSet<GameObject>(m.targets.Where(g => g != null));
            foreach (var r in m.root.GetComponentsInChildren<Renderer>(true))
                if (!cached.Contains(r.gameObject) && !m.extra.ContainsKey(r.gameObject)) { m.extra[r.gameObject] = r.gameObject.layer; r.gameObject.layer = InvisibleLayer; }
        }
        else if (m.extra != null) { foreach (var kv in m.extra) if (kv.Key != null) kv.Key.layer = kv.Value; m.extra = null; }
        Apply(m, m.culled);
        return true;
    }

    static void Apply(Member m, bool culled)
    {
        m.culled = culled;
        int layer = m.userHidden || (culled && !((ShowAll || Arcade) && !m.initialCulled)) ? InvisibleLayer : CharacterLayer;
        foreach (var g in m.targets) if (g != null) g.layer = layer;
    }
}
