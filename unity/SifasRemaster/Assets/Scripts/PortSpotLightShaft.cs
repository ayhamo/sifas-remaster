// Port of the member spot light SHAFT: LiveMemberSpotLightShaftTrack/Clip/Mixer + LiveCoreMemberSpotLightShaft
// + LiveCoreStageEffect.InitializeLightShaft 0x2F74800 (incl. the AxisBillboard it adds to each shaft).
// Every behaviour below is traced in re/decomp or disassembled from re/libil2cpp.so; RVAs are libil2cpp.
// Field offsets are the real ones from re/dump/dump.cs (Ghidra's LiveCoreMemberSpotLightShaft labels name the wrong field:
// the label at Ghidra offset X is the real field at offset X, e.g. label "lightShaftRenderer" (0x30) = lookAtCameraTransform).
// Spec, offsets and omissions: library/ports/PortSpotLightShaft.md.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using LLAS.Scene.Live;
using LLAS.Scene.Live.Components;
using LLAS.Components.AxisBillboard;
using SifasStubTypes;

public class PortSpotLightShaft : LivePort
{
    // LiveCoreMemberSpotLightShaft instance state (dump.cs TypeDefIndex 14836). No stub type exists, so the state lives here.
    class Shaft
    {
        public Transform followMemberTransform;      // 0x20
        public Transform lightShaftTransform;        // 0x28
        public Transform lookAtCameraTransform;      // 0x30
        public Renderer lightShaftRenderer;          // 0x38
        public Material lightShaftMaterial;          // 0x40
        public GameObject[] lightShaftObjects;       // 0x48
        public Transform[] lightShaftCacheTrans;     // 0x50
        public Renderer[] lightShaftCacheRenderer;   // 0x58
        public Material[] lightShaftCacheMaterial;   // 0x60
        // .ctor 0x2F6E310 (asm): targetPosition/lastPosition/moveVelocity = Vector3.zero, moveSmoothTime = 0x3E99999A (0.3f),
        // cachedColor = UtilColor.InvalidColor (static +0xB0). currentDrawIndex/paused/forceUpdate are not written (= 0/false).
        public Vector3 targetPosition;               // 0x68
        public Vector3 lastPosition;                 // 0x74
        public Vector3 moveVelocity;                 // 0x80
        public float moveSmoothTime = 0.3f;          // 0x8C
        public int currentDrawIndex;                 // 0x90
        public bool paused;                          // 0x94 (Pause 0x2F6E090 / Resume 0x2F6E09C via PauseMBus/ResumeMBus: never sent here)
        public bool forceUpdate;                     // 0x95
        public Color cachedColor = InvalidColor;     // 0x98
        // Not a game field: the AxisBillboards InitializeLightShaft added (for the setup log only; they turn by themselves).
        public readonly List<AxisBillboard> billboards = new List<AxisBillboard>();
    }

    // .ctor 0x2F6E310: tintColorPropertyId (0x18) = Shader.PropertyToID("_TintColor")
    static readonly int TintColorId = Shader.PropertyToID("_TintColor");
    // UtilColor.cctor 0x2960EB8: Clear (+0xA0) = Color.clear; InvalidColor (+0xB0) = Color(-0.5,-0.5,-0.5,-0.5) (asm 0x2961028..0x2961060)
    static readonly Color InvalidColor = new Color(-0.5f, -0.5f, -0.5f, -0.5f);
    // UtilVector.cctor 0x2964000: Up3 (+0x60) = Vector3.up (asm 0x29641AC..0x29641C0); One3 (+0x54) used by PreProcess.
    static readonly Vector3 Up3 = Vector3.up;

    readonly Dictionary<int, TimelineClip[]> tracks = new Dictionary<int, TimelineClip[]>();  // member slot -> clips
    readonly Dictionary<int, Shaft> shafts = new Dictionary<int, Shaft>();

    public override bool Bind(TrackAsset track, TimelineClip[] clips, GameObject boundGo, string path)
    {
        if (clips == null || clips.Length == 0 || !(clips[0].asset is LiveMemberSpotLightShaftClip)) return false;
        // Track binding type is LiveCoreMember; member-relative tracks are named "MemberN" (same convention as PortSpotLight).
        int pos;
        pos = LivePort.MemberSlot(boundGo, track.name);
        if (pos <= 0) { Debug.LogWarning("[PORT] SpotLightShaft: unparsed track " + path); return true; }
        tracks[pos] = clips;
        Debug.Log("[PORT] SpotLightShaft bind " + path + " -> member " + pos + " (" + clips.Length + " clips)");
        return true;
    }

    public override void Setup(Transform stageRoot, Camera cam)
    {
        if (stageRoot == null || Fx == null || Fx.MemberRoots == null) return;
        var effect = stageRoot.GetComponentInChildren<LiveCoreStageEffect>(true);
        var prefabs = effect != null ? effect.spotLightShaftPrefabs : null;
        // LiveCoreStageEffect.Initialize 0x2F6F4C4 calls InitializeLightShaft(referer, member, cameraTargets) for every member of
        // memberManager.members.Take(memberInfos.Length), whether or not the member has a shaft track.
        // InitializeLightShaft 0x2F74800: only when spotLightShaftPrefabs (0x58) != null && Length != 0.
        if (prefabs == null || prefabs.Count == 0) { Debug.Log("[PORT] SpotLightShaft: no spotLightShaftPrefabs"); return; }
        // The cameraTargets argument is the effect's shared array {main camera, display camera} (see PortStageComponents.CameraTargets).
        var cameraTargets = PortStageComponents.CameraTargets(effect, cam);
        // lookAtCameraTransform (0x30) = componentReferer.CameraManager.MainCamera.transform (asm 0x2F74950 get_MainCamera 0x2F615E0
        // = cameras(0x38)[0], a LiveCoreCamera; 0x2F74968 Component.get_transform; stored at 0x2F74AFC). LiveCoreCamera sits on
        // /EntryPoint/Live/Cameras/MainCamera, the PARENT of the lens (game: MainCamera/Offset/Camera; port: MainCamera/Lens,
        // MvPlayer.cs camGo). Not the lens: LiveCameraOffset moves the lens (port: lens.localPosition.y, LiveEffects.cs), so with
        // a tilted camera the lens x/z differs from the root's.
        Transform lookAt = cam != null ? cam.transform.parent : null;
        foreach (var kv in Fx.MemberRoots)
        {
            if (kv.Value == null) continue;
            var s = new Shaft();
            if (InitializeLightShaft(s, kv.Value, prefabs, lookAt, cameraTargets)) shafts[kv.Key] = s;
        }
        Debug.Log("[PORT] SpotLightShaft setup: " + shafts.Count + " members x " + prefabs.Count + " prefabs ("
            + string.Join(",", prefabs.Select(p => p != null ? p.name : "null").ToArray()) + "), tracks=" + tracks.Count
            + " billboards=" + shafts.Values.Sum(sh => sh.billboards.Count(b => b != null && b.enabled))
            + " cameraTargets=[" + string.Join(",", cameraTargets.Select(x => x != null ? x.name : "null").ToArray()) + "]"
            + " lookAt=" + (lookAt != null ? lookAt.name : "null"));
        // CUSTOM: an arcade-only song on a borrowed SIFAS stage. The shaft tracks are the donor song's solo spotlights, timed
        // to its solos, so they light whoever stands in that slot at a meaningless moment (91370 at 19 s: a pink column on
        // member 8). The shafts stay hidden (InitializeLightShaft leaves every renderer off).
        if (ArcDance.Borrowed && tracks.Count > 0) { Debug.Log("[PORT] SpotLightShaft: borrowed stage, " + tracks.Count + " donor shaft track(s) off"); tracks.Clear(); }
        // CUSTOM: a SIFAS song on an arcade stage: the shafts are the SIFAS stage effect's light columns; the arcade stage has its
        // own spots (ArcStageSpots)
        else if (ArcStageModel.HidesDonor && tracks.Count > 0) { Debug.Log("[PORT] SpotLightShaft: arcade stage, " + tracks.Count + " SIFAS shaft track(s) off"); tracks.Clear(); }
    }

    // LiveCoreStageEffect.InitializeLightShaft 0x2F74800
    bool InitializeLightShaft(Shaft s, Transform member, List<GameObject> prefabs, Transform camT, Transform[] cameraTargets)
    {
        // member.spotLightShaft(0x78).SetupLightShaftInstanceArray(prefabs.Length)
        SetupLightShaftInstanceArray(s, prefabs.Count);
        // move = member.gameObject.DeepFind("Move", false) (asm 0x2F748AC..0x2F748C4; ComponentExtensions.DeepFind 0x28D7F2C)
        var moveGo = PortSpotLight.DeepFind(member.gameObject, "Move", false);
        if (moveGo == null) { Debug.LogWarning("[PORT] SpotLightShaft: no Move node under " + member.name); return false; }  // game: NRE
        var move = moveGo.transform;
        // camT = componentReferer.CameraManager.MainCamera (LiveCoreCamera).transform = the MainCamera root (see Setup)
        for (int i = 0; i < prefabs.Count; i++)
        {
            if (prefabs[i] == null) continue;                                           // game: Instantiate throws
            // Object.Instantiate<GameObject>(prefab, member.transform)  (parent overload, instantiateInWorldSpace = false)
            var go = UnityEngine.Object.Instantiate(prefabs[i], member, false);
            // go.GetComponentInChildren<MeshRenderer>().gameObject.AddComponent<AxisBillboard>().Initialize(referer, cameraTargets)
            // (asm 0x2F74A24..0x2F74A8C: GetComponentInChildren<MeshRenderer> 0x2F74A34, get_gameObject 0x2F74A4C,
            //  AddComponent<AxisBillboard> 0x2F74A6C, Initialize 0x27BFF10 at 0x2F74A8C with x1 = referer, x2 = x19 = cameraTargets).
            // Unity then calls the component's OnWillRenderObject 0x27BF944 per camera that draws the shaft (see the AxisBillboard
            // partial in Stubs). Its Start 0x27BF774 (mesh bounds) is done right away by PortStageComponents.Start.
            var mr = go.GetComponentInChildren<MeshRenderer>();
            if (mr != null)                                                             // game: NRE
            {
                var ab = mr.gameObject.AddComponent<AxisBillboard>();
                PortStageComponents.Initialize(ab, cameraTargets);
                PortStageComponents.Start(ab);
                s.billboards.Add(ab);
            }
            // spotLightShaft.AssignLightShaftInstance(go, i); spotLightShaft.Initialize(referer, move.transform)
            AssignLightShaftInstance(s, go, i);
            Initialize(s, move);
            // spotLightShaft.lookAtCameraTransform (0x30) = mainCamera.transform  (set after Initialize, every iteration)
            s.lookAtCameraTransform = camT;
        }
        return true;
    }

    // SetupLightShaftInstanceArray 0x2F6CF9C
    static void SetupLightShaftInstanceArray(Shaft s, int count)
    {
        if (count > 0 && s.lightShaftObjects == null)
        {
            s.lightShaftObjects = new GameObject[count];
            s.lightShaftCacheTrans = new Transform[count];
            s.lightShaftCacheRenderer = new Renderer[count];
            s.lightShaftCacheMaterial = new Material[count];
        }
    }

    // AssignLightShaftInstance 0x2F6D05C
    static void AssignLightShaftInstance(Shaft s, GameObject go, int index)
    {
        if (s.lightShaftObjects == null || index >= s.lightShaftObjects.Length) return;
        s.lightShaftObjects[index] = go;
        s.lightShaftCacheRenderer[index] = go.GetComponentInChildren<Renderer>();
        s.lightShaftCacheTrans[index] = go.transform;
        var r = s.lightShaftCacheRenderer[index];
        if (r != null)
        {
            r.enabled = false;
            s.lightShaftCacheMaterial[index] = r.material;
        }
    }

    // Initialize 0x2F6D954 (PauseMBus/ResumeMBus Connect left out: no pause in the player)
    static void Initialize(Shaft s, Transform followTransform)
    {
        ResetColor(s);
        s.followMemberTransform = followTransform;
        if (s.lightShaftObjects != null)
        {
            int i = s.currentDrawIndex;
            s.lightShaftRenderer = s.lightShaftCacheRenderer[i];
            s.lightShaftMaterial = s.lightShaftCacheMaterial[i];
            s.lightShaftTransform = s.lightShaftCacheTrans[i];
        }
    }

    // ResetColor 0x2F66798
    static void ResetColor(Shaft s)
    {
        s.cachedColor = InvalidColor;
        if (s.lightShaftMaterial)
        {
            s.lightShaftMaterial.SetColor(TintColorId, Color.clear);
            if (s.lightShaftRenderer != null) s.lightShaftRenderer.enabled = false;   // icall 0x5710B7D = Renderer::set_enabled(false) (game: no null check)
        }
    }

    // SetEnableLightShaftRender 0x2F6DC9C
    static void SetEnableLightShaftRender(Shaft s, bool isEnable)
    {
        if (s.lightShaftRenderer != null)
        {
            s.lightShaftRenderer.enabled = isEnable;
            s.forceUpdate = isEnable;
        }
    }

    // ApplyDrawObjectIndex 0x2F6DFE0: currentDrawIndex(0x90) == index -> return; cachedColor(0x98) = UtilColor.InvalidColor;
    // tail call ChangeDrawLightShaftObject(index) 0x2F6DB5C (0x2F6E08C).
    static void ApplyDrawObjectIndex(Shaft s, int index)
    {
        if (s.currentDrawIndex == index) return;
        s.cachedColor = InvalidColor;
        ChangeDrawLightShaftObject(s, index);
    }

    // ChangeDrawLightShaftObject 0x2F6DB5C: SetEnableLightShaftRender(false); lightShaftObjects(0x48).Length <= index -> return
    // (signed b.le); currentDrawIndex = index; renderer 0x38 / material 0x40 / transform 0x28 from the cache arrays 0x58/0x60/0x50;
    // tail call SetEnableLightShaftRender(true).
    static void ChangeDrawLightShaftObject(Shaft s, int index)
    {
        SetEnableLightShaftRender(s, false);
        if (s.lightShaftObjects == null || index >= s.lightShaftObjects.Length) return;   // game: NRE on a null array
        if (index < 0) return;                     // game: IndexOutOfRange on the following array read
        s.currentDrawIndex = index;
        s.lightShaftRenderer = s.lightShaftCacheRenderer[index];
        s.lightShaftMaterial = s.lightShaftCacheMaterial[index];
        s.lightShaftTransform = s.lightShaftCacheTrans[index];
        SetEnableLightShaftRender(s, true);
    }

    // ApplyColor 0x2F6DD48
    static void ApplyColor(Shaft s, Color color)
    {
        if (s.lightShaftMaterial == null || s.lightShaftRenderer == null) return;
        if (CheckSame(color, s.cachedColor)) return;
        s.cachedColor = color;
        SetEnableLightShaftRender(s, 0.01f <= color.a);
        s.lightShaftMaterial.SetColor(TintColorId, color);
    }

    // UtilColor.CheckSame 0x2960E4C (asm): d = c1 - c2; d.r^2 + d.g^2 + d.b^2 + d.a^2 < 1e-5 (const at 0x56F60FC)
    static bool CheckSame(Color a, Color b)
    {
        var d = a - b;
        return d.r * d.r + d.g * d.g + d.b * d.b + d.a * d.a < 9.999999747378752e-06f;
    }

    // ApplyShaftTransform 0x2F6DEC8 (tail call at the end of the mixer's PostProcess 0x20EC06C, 0x20EC148)
    static void ApplyShaftTransform(Shaft s, Vector3 scale, float height, float smoothTime)
    {
        if (!s.lightShaftTransform) return;
        var lp = s.lightShaftTransform.localPosition;
        lp.y = height;
        s.lightShaftTransform.localPosition = lp;
        s.lightShaftTransform.localScale = scale;
        s.moveSmoothTime = smoothTime;
    }

    // UtilVector.GetSqDistance(ref Vector3, ref Vector3) 0x29625B8 (asm): squared distance
    static float GetSqDistance(Vector3 a, Vector3 b) { var d = b - a; return d.x * d.x + d.y * d.y + d.z * d.z; }

    // IsCharaMovedInternal 0x2F6D8D0: GetSqDistance(lastPosition, targetPosition) >= 1 (CameraMoveDist = 1)
    static bool IsCharaMovedInternal(Shaft s) { return 1f <= GetSqDistance(s.lastPosition, s.targetPosition); }

    // LateUpdate 0x2F6D370: if (!paused) UpdateSpotlightShaft();   UpdateSpotlightShaft 0x2F6D380 (asm)
    static void UpdateSpotlightShaft(Shaft s)
    {
        if (s.lightShaftRenderer == null) return;                         // 0x38 op_Equality null
        if (s.followMemberTransform == null) return;                      // 0x20 op_Equality null
        if (!s.lightShaftRenderer.enabled) return;
        if (s.lookAtCameraTransform == null || s.lightShaftTransform == null) return;   // game: NRE
        Vector3 cam = s.lookAtCameraTransform.position;                   // 0x30
        Vector3 shaftPos = s.lightShaftTransform.position;                // 0x28
        // LookAt((cam.x, shaft.y, cam.z), UtilVector.Up3)
        s.lightShaftTransform.LookAt(new Vector3(cam.x, shaftPos.y, cam.z), Up3);
        Vector3 mem = s.followMemberTransform.position;
        s.targetPosition = new Vector3(mem.x, shaftPos.y, mem.z);         // stp s8(shaft.y), s10 @0x6C; str s9 @0x68
        if (!s.forceUpdate && !IsCharaMovedInternal(s))
        {
            // SmoothDamp(shaft.position, targetPosition, ref moveVelocity(0x80), moveSmoothTime(0x8C)) -> lastPosition -> position
            s.lastPosition = Vector3.SmoothDamp(s.lightShaftTransform.position, s.targetPosition, ref s.moveVelocity, s.moveSmoothTime);
            s.lightShaftTransform.position = s.lastPosition;
            return;
        }
        // forceUpdate or moved >= 1: snap
        s.lightShaftTransform.position = s.targetPosition;
        s.forceUpdate = false;
        s.lastPosition = s.targetPosition;
    }

    public override void Tick(double t)
    {
        // 1) Timeline: LiveMixerBase.ProcessFrame 0x2B3996C -> Pre/Process/PostProcess every frame, also with no active clip.
        foreach (var kv in tracks)
        {
            Shaft s;
            if (!shafts.TryGetValue(kv.Key, out s)) continue;            // IsValidComponent 0x20EC14C: member.SpotLightShaft != null
            // PreProcess 0x20EBCCC: color = UtilColor.Clear, scale = UtilVector.One3, height = 0, smoothTime = 0,
            //                       drawIndex = shaft.CurrentDrawIndex
            Color color = Color.clear;
            Vector3 scale = Vector3.one;
            float height = 0f, smoothTime = 0f;
            int drawIndex = s.currentDrawIndex;
            // Process 0x20EBDC8
            foreach (var cw in Active(kv.Value))
            {
                var c = (LiveMemberSpotLightShaftClip)cw.Key.asset;
                float w = cw.Value;
                color += Fx.CalcColor(c.colorSpecifiedType, c.color, c.memberPosition) * w;   // CalculateMemberColor(0x18,0x1C,0x2C)
                scale += c.scale * w;                                        // clip 0x30
                height += c.offsetHeight * w;                                // clip 0x3C
                smoothTime += c.smoothTime * w;                              // clip 0x40
                drawIndex = c.drawObjectIndex;                               // clip 0x44
            }
            // PostProcess 0x20EC06C: ApplyDrawObjectIndex 0x2F6DFE0, ApplyColor 0x2F6DD48, tail call ApplyShaftTransform 0x2F6DEC8
            ApplyDrawObjectIndex(s, drawIndex);
            ApplyColor(s, color);
            ApplyShaftTransform(s, scale, height, smoothTime);
        }

        // 2) LiveCoreMemberSpotLightShaft.LateUpdate 0x2F6D370 for every instance (also members without a track).
        foreach (var s in shafts.Values)
            if (!s.paused) UpdateSpotlightShaft(s);

        // 3) The billboards turn at render time, per camera: AxisBillboard.OnWillRenderObject (component added in InitializeLightShaft).
    }
}
