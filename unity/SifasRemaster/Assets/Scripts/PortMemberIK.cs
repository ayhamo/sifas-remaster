// Port of LLAS.Scene.Live.LiveMemberIKTrack / LiveMemberIKMixer / LiveMemberIKClip driving
// LLAS.Scene.Live.Components.LiveMemberBasicIKSynchronizer / LiveMemberInteractiveIKSynchronizer (their effectors) and the
// LiveMemberTwoBoneIK arm solver. Spec, offsets, ordering and the untraced parts: library/ports/PortMemberIK.md.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using LLAS.Scene.Live;
using LLAS.Scene.Live.Components;
using SifasStubTypes;

public class PortMemberIK : LivePort
{
    // ---------------------------------------------------------------- LiveMemberTwoBoneIK (LiveMemberIKBase)
    class TwoBoneIK
    {
        public Transform endJoint;                 // LiveMemberIKBase.endJoint 0x18
        public Vector3 offset = Vector3.zero;      // LiveMemberIKBase.offset 0x20; .ctor 0x2999464 = UtilVector.Zero3 (static 0x48)
        public Transform topJoint, midJoint;       // 0x30 / 0x38
        // .ctor 0x299DC50: cosMaxIKAngle(0x2C) = 0xBF7C1C5C = cos(MaxIKAngle 170 deg)
        const float CosMaxIKAngle = -0.98480775f;
        const float Rad2Deg = 57.29578f;           // literal @0x56F4B90 used by UpdateIK

        // ApplyJoints 0x2999AA0
        public void ApplyJoints(GameObject top, GameObject mid, GameObject end)
        { topJoint = top.transform; midJoint = mid.transform; endJoint = end.transform; }

        // get_EndJointOffset 0x29993FC: endJoint.TransformPoint(offset)
        public Vector3 EndJointOffset { get { return endJoint.TransformPoint(offset); } }

        // ApplyOffset 0x2999450 -> LiveMemberIKReferenceInfo.GetEndJointOffset 0x29300B4 writing into offset(0x20)
        public void ApplyOffset(int endJointType, Vector3 off)
        {
            if (endJointType == 2)      offset = new Vector3(off.x + -0.058f, off.y + 0.025f, off.z + -0.005f);   // RightPalm
            else if (endJointType == 1) offset = new Vector3(off.x + -0.058f, off.y + -0.025f, off.z + -0.005f);  // LeftPalm
            else                        offset = Vector3.zero;                                                     // UtilVector.Zero3
        }

        // Reachable 0x299D2D0 (override, slot 6). Clamps targetPosition onto the max-reach sphere; false when it had to.
        public bool Reachable(ref Vector3 targetPosition)
        {
            Vector3 top = topJoint.position, mid = midJoint.position, end = endJoint.position;
            Vector3 upper = mid - top;                       // sp+0x30
            Vector3 lower = end - mid;                       // sp+0x20
            Vector3 d = EndJointOffset - end;                // vtable 0x168 (get_EndJointOffset) - end
            Vector3 v = (targetPosition - d) - top;          // sp+0x10
            float maxSq = (upper.sqrMagnitude + lower.sqrMagnitude) + ((upper.magnitude * -2f) * lower.magnitude) * CosMaxIKAngle;
            float sq = v.sqrMagnitude;
            if (maxSq >= sq) return true;                    // fcmp / b.ge 0x299D508
            float s = Mathf.Sqrt(maxSq / sq);                // fsqrt (sqrtf fallback on NaN)
            targetPosition = (v * s + top) + d;
            return false;                                    // cset ge on (maxSq, sq)
        }

        // UpdateIK 0x299D5F4 (slot 7)
        public void UpdateIK(Effector effector)
        {
            Quaternion topRot = topJoint.rotation, midRot = midJoint.rotation, endRot = endJoint.rotation;
            Vector3 top = topJoint.position, mid = midJoint.position, end = endJoint.position;
            Vector3 ejo = EndJointOffset;                                  // vtable 0x168
            Vector3 goal = effector.position - (ejo - end);                // effectorBase.transform.position - (ejo - end)
            float w = effector.Weight;                                     // LiveMemberIKEffectorBase.Weight 0x18
            // UtilVector.NoClampLerp(Vector3) 0x2963BE8: (1-r)*base + next*r, per component
            Vector3 target = new Vector3((1f - w) * end.x + goal.x * w, (1f - w) * end.y + goal.y * w, (1f - w) * end.z + goal.z * w);
            Vector3 a = mid - top;        // sp+0x90
            Vector3 b = end - mid;        // sp+0x80
            Vector3 c = end - top;        // sp+0x70
            Vector3 t = target - top;     // sp+0x60
            float ang0 = TriangleAngle(c.magnitude, a, b);
            float ang1 = TriangleAngle(t.magnitude, a, b);
            Vector3 axis = Vector3.Cross(a, b).normalized;
            midJoint.rotation = Quaternion.AngleAxis((ang0 - ang1) * Rad2Deg, axis) * midRot;
            Vector3 c2 = endJoint.position - top;
            topJoint.rotation = Quaternion.FromToRotation(c2, t) * topRot;
            // end: FromToRotation(new EndJointOffset point, EndJointOffset point read at the start) * original end rotation
            endJoint.rotation = Quaternion.FromToRotation(EndJointOffset, ejo) * endRot;
        }

        // TriangleAngle 0x299DB7C: acosf(Clamp(((|v1|^2 + |v2|^2 - aLen^2) / (|v1||v2|)) * 0.5, -1, 1))  (tail call 0x1BFE2F0 = acosf)
        static float TriangleAngle(float aLen, Vector3 v1, Vector3 v2)
        {
            float m1 = v1.magnitude, m2 = v2.magnitude;
            return Mathf.Acos(Mathf.Clamp((((m1 * m1 + m2 * m2) - aLen * aLen) / (m1 * m2)) * 0.5f, -1f, 1f));
        }
    }

    // ---------------------------------------------------------------- effectors (LiveMemberIKEffectorBase + Basic / Interactive)
    class Effector
    {
        public string name;
        public bool interactive;
        public float Weight;          // 0x18
        public bool Sync;             // 0x1C
        public Vector3 position;      // effector GameObject's transform.position (only position is ever read/written)
        // Basic
        public LiveMemberIKInfo info; public string targetPath;     // 0x30 / 0x50
        public TwoBoneIK IK; public Transform Target;               // 0x20 / 0x28
        // Interactive
        public List<LiveMemberIKInfo> infos;                        // 0x28
        public List<TwoBoneIK> IKs = new List<TwoBoneIK>();         // 0x20

        // Basic.ApplyParameters 0x2F77690 / Interactive.ApplyParameters 0x2999B24
        public void ApplyParameters(float weight) { Weight = weight; Sync = !Mathf.Approximately(weight, 0f); }
    }

    class TrackEntry { public TimelineClip[] clips; public string fullPath; public Effector eff; }
    readonly List<TrackEntry> tracks = new List<TrackEntry>();
    readonly List<Effector> basic = new List<Effector>(), inter = new List<Effector>();
    readonly Dictionary<GameObject, TwoBoneIK> ikByGo = new Dictionary<GameObject, TwoBoneIK>();   // GetComponent<LiveMemberTwoBoneIK> on the ikPath GO

    public override bool Bind(TrackAsset track, TimelineClip[] clips, GameObject boundGo, string path)
    {
        if (!(clips[0].asset is LiveMemberIKClip)) return false;
        // The binding (/EntryPoint/Live/Global/LiveMemberIKSynchronizer/...) does not exist in the player; resolved in Setup.
        tracks.Add(new TrackEntry { clips = clips, fullPath = TrackPath(track) });
        Debug.Log("[PORT] MemberIK bind " + path + " x" + clips.Length + " weights=" + string.Join(",", clips.Select(c => ((LiveMemberIKClip)c.asset).weight.ToString("0.##")).Distinct().ToArray()));
        return true;
    }

    public override void Setup(Transform stageRoot, Camera cam)
    {
        var all = Resources.FindObjectsOfTypeAll<LLAS.Utils.Timeline.TimelineAssetBindingInfo>();
        var dir = Fx != null ? Fx.Director : null;
        var bindings = all.FirstOrDefault(b => dir != null && b.timelineAsset == dir.playableAsset) ?? all.FirstOrDefault();
        var refInfo = bindings != null ? bindings.ikInfo : null;
        if (refInfo == null) { Debug.Log("[PORT] MemberIK setup: no ikInfo (" + tracks.Count + " tracks inactive)"); return; }

        // LiveGlobalManager.PreInitialize 0x2F76BF4 -> Synchronizer.Initialize (Basic 0x2996F28, Interactive 0x2999E44):
        // one effector per info, named BasicIKEffector{i+1} / InteractiveIKEffector{i+1} (SetupEffector 0x2997064 / 0x2999F5C)
        if (refInfo.basicEffectorInfoList != null)
            for (int i = 0; i < refInfo.basicEffectorInfoList.Count; i++)
            {
                var ei = refInfo.basicEffectorInfoList[i];
                basic.Add(new Effector { name = "BasicIKEffector" + (i + 1), info = ei.ik, targetPath = ei.targetPath });   // Initialize 0x2F770E8
            }
        if (refInfo.interactiveEffectorInfoList != null)
            for (int i = 0; i < refInfo.interactiveEffectorInfoList.Count; i++)
                inter.Add(new Effector { name = "InteractiveIKEffector" + (i + 1), interactive = true,
                    infos = refInfo.interactiveEffectorInfoList[i].iks ?? new List<LiveMemberIKInfo>() });                 // Initialize 0x2999524

        // LiveGlobalManager.PostInitailize 0x2F76CBC -> SetupIK(propSkeletonName) on every effector
        foreach (var e in basic) SetupBasic(e);
        foreach (var e in inter) SetupInteractive(e);

        // Track binding (bindingInfos: playableAssetPath -> bindObjectPath .../BasicIK/BasicIKEffectorN or .../InteractiveIK/InteractiveIKEffectorN)
        int bound = 0;
        foreach (var tr in tracks)
        {
            var bi = bindings.bindingInfos != null ? bindings.bindingInfos.FirstOrDefault(x => x.playableAssetPath == tr.fullPath) : null;
            if (bi == null || string.IsNullOrEmpty(bi.bindObjectPath)) continue;
            string leaf = bi.bindObjectPath.Substring(bi.bindObjectPath.LastIndexOf('/') + 1);
            tr.eff = basic.Concat(inter).FirstOrDefault(e => e.name == leaf);
            if (tr.eff != null) bound++;
            else Debug.LogWarning("[PORT] MemberIK " + tr.fullPath + ": binding " + bi.bindObjectPath + " has no effector, mixer inactive");
        }
        Debug.Log("[PORT] MemberIK setup: basic=" + basic.Count + " (ik ok " + basic.Count(e => e.IK != null) + ", target ok " + basic.Count(e => e.Target != null)
            + ") interactive=" + inter.Count + " (iks " + inter.Sum(e => e.IKs.Count) + "/" + inter.Sum(e => e.infos.Count) + ") solvers=" + ikByGo.Count
            + " tracks=" + tracks.Count + " bound=" + bound);
    }

    public override void Tick(double t)
    {
        // LiveMemberIKMixer: PreProcess 0x292FF4C ikWeight(0x54)=0; Process 0x292FF54 ikWeight += clip.weight(0x18) * weight;
        // PostProcess 0x2930000 component.ApplyParameters(ikWeight) (vtable slot 5). Runs every frame, even with no active clip.
        // Several tracks bound to one effector: the last one processed wins (see .md).
        foreach (var tr in tracks)
        {
            if (tr.eff == null) continue;
            float ikWeight = 0f;
            foreach (var kv in Active(tr.clips)) ikWeight += ((LiveMemberIKClip)kv.Key.asset).weight * kv.Value;
            tr.eff.ApplyParameters(ikWeight);
        }

        // LiveMemberBasicIKSynchronizer.OnLateUpdate 0x29973E4 (via LiveMemberIKSynchronizerBase.LateUpdate 0x2999508)
        foreach (var e in basic)
        {
            if (!e.Sync) continue;
            // arcade-danced members: their arms follow the arcade, not SIFAS's IK clips (ArcDance.Driven)
            if (e.IK != null && ArcDance.Drives(e.IK.topJoint)) { e.Sync = false; continue; }
            if (e.IK != null) e.IK.ApplyOffset(e.info.ejType, e.info.offset);    // Basic.ApplyOffset 0x2F7772C
            // Basic.SyncPosition 0x2F7782C
            if (e.IK != null && e.Target != null && e.Sync)
            {
                e.Sync = false;
                e.position = e.Target.position;
                e.IK.UpdateIK(e);
            }
        }

        // LiveMemberInteractiveIKSynchronizer.OnLateUpdate 0x299A2B4
        foreach (var e in inter)
        {
            if (!e.Sync) continue;
            if (e.IKs.Any(ik => ArcDance.Drives(ik.topJoint))) { e.Sync = false; continue; }   // arcade-danced members (ArcDance.Driven)
            Vector3 pos = Vector3.zero;                                      // UtilVector.Zero3
            // ApplyOffsets 0x2999BB0: IKs[i].ApplyOffset(infos[i].EndJointType, infos[i].Offset) - paired by index
            for (int i = 0; i < e.IKs.Count; i++) e.IKs[i].ApplyOffset(e.infos[i].ejType, e.infos[i].offset);
            for (int i = 0; i < e.IKs.Count; i++) pos += e.IKs[i].EndJointOffset;
            pos = pos / (float)e.IKs.Count;
            for (int i = 0; i < e.IKs.Count; i++) if (!e.IKs[i].Reachable(ref pos)) break;   // tbnz w0 -> continue while reachable
            // SyncPosition 0x2999D14
            if (e.Sync)
            {
                e.Sync = false;
                e.position = pos;
                for (int i = 0; i < e.IKs.Count; i++) e.IKs[i].UpdateIK(e);
            }
        }
    }

    // Basic.SetupIK 0x2F770F8
    void SetupBasic(Effector e)
    {
        var go = GameObject.Find(e.info.ikPath);
        if (go == null) { Debug.LogError("[PORT] MemberIK IK gameObject not found by path: " + e.info.ikPath); return; }
        e.IK = GetOrCreateIK(go, e.info.ikType);
        // 0x2F77470-0x2F77510: targetPath containing PropSkeletonName -> Replace("\\", "/").Replace(name + "/", ""), written back.
        var ske = PortMemberProps.PropSkeletonName;
        if (!string.IsNullOrEmpty(ske) && e.targetPath != null && e.targetPath.Contains(ske))
            e.targetPath = e.targetPath.Replace("\\", "/").Replace(ske + "/", "");
        var target = GameObject.Find(e.targetPath);
        if (target != null) e.Target = target.transform;
        else Debug.LogError("[PORT] MemberIK IK target gameObject not found by path: " + e.targetPath);
    }

    // Interactive.SetupIK 0x299959C: IKs only get the found ones (index pairing with infos can then shift, as in the game)
    void SetupInteractive(Effector e)
    {
        foreach (var info in e.infos)
        {
            var go = GameObject.Find(info.ikPath);
            if (go == null) { Debug.LogError("[PORT] MemberIK IK gameObject not found by path: " + info.ikPath); continue; }
            var ik = GetOrCreateIK(go, info.ikType);
            if (ik != null) e.IKs.Add(ik);
        }
    }

    // GetComponent<LiveMemberTwoBoneIK> ?? AddComponent + ApplyJoints(BodyParts.{Left|Right}{Arm,ForeArm,Hand}) (only on creation)
    TwoBoneIK GetOrCreateIK(GameObject go, int ikType)
    {
        if (ikType != 1 && ikType != 2) { Debug.LogError("[PORT] MemberIK Invalid ik type: " + ikType); return null; }   // NotImplementedException in the game
        TwoBoneIK ik;
        if (ikByGo.TryGetValue(go, out ik)) return ik;
        // GetComponentInParent<LiveCoreMember>().BodyParts -> the member slot's BodyPartManager (as LiveEffects.BodyPart)
        var bpm = MemberBodyParts(go.transform);
        if (bpm == null) { Debug.LogError("[PORT] MemberIK no BodyPartManager above " + go.name); return null; }
        string side = ikType == 2 ? "Right" : "Left";
        GameObject top = DeepFindEqual(bpm.gameObject, side + "Arm"), mid = DeepFindEqual(bpm.gameObject, side + "ForeArm"), end = DeepFindEqual(bpm.gameObject, side + "Hand");
        if (top == null || mid == null || end == null) { Debug.LogError("[PORT] MemberIK missing " + side + " arm joints under " + bpm.name); return null; }
        ik = new TwoBoneIK();
        ik.ApplyJoints(top, mid, end);
        ikByGo[go] = ik;
        return ik;
    }

    LLAS.Components.Members.BodyPartManager MemberBodyParts(Transform tr)
    {
        if (Fx == null || Fx.MemberRoots == null) return null;
        foreach (var root in Fx.MemberRoots.Values)
            if (root != null && tr.IsChildOf(root)) return root.GetComponentInChildren<LLAS.Components.Members.BodyPartManager>(true);
        return null;
    }

    // BodyPartManager.Initialize 0x27C0170: ComponentExtensions.DeepFindEqual(gameObject, name, includeInactive:false, includeSelf:false)
    static GameObject DeepFindEqual(GameObject self, string name)
    {
        foreach (var c in self.GetComponentsInChildren<Transform>(false))
            if (c != self.transform && c.name == name) return c.gameObject;
        return null;
    }

    // Same as MvPlayer.TrackPath (the bindingInfos.playableAssetPath format)
    static string TrackPath(TrackAsset t)
    {
        var parts = new List<string>();
        for (PlayableAsset p = t; p is TrackAsset; p = ((TrackAsset)p).parent as PlayableAsset) parts.Insert(0, p.name);
        return "/" + string.Join("/", parts.ToArray());
    }
}
