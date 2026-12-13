// Port of LLAS.Scene.Live.LiveDisplayCameraTrack / LiveDisplayCameraMixer / LiveDisplayCameraClip driving
// LLAS.Scene.Live.Components.LiveCoreStageDisplayCamera (the stage "display camera": a second Camera that renders a member
// close-up into a RenderTexture which is pushed into every LED-screen bg material as _AdditiveTex).
// Spec, offset mapping and the list of untraced parts: library/ports/PortDisplayCamera.md.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using LLAS.Scene.Live;
using LLAS.Scene.Live.Components;
using SifasStubTypes;

public class PortDisplayCamera : LivePort, IDisposable
{
    // LiveCoreStageDisplayCamera..ctor 0x2F74564: additiveTexId(0x18)=_AdditiveTex, tintColorId(0x1C)=_TintColor
    static readonly int AdditiveTexId = Shader.PropertyToID("_AdditiveTex");
    static readonly int TintColorId = Shader.PropertyToID("_TintColor");
    const int DefaultFPS = 30;   // const DefaultFPS (dump); LateUpdate 0x2F73DA4: dt = Time.deltaTime * 30

    // Enums (dump.cs TypeDefIndex 14893..14896)
    const int CullNone = 0, CullFull = 1, CullCharacterOnly = 2;
    const int NodeHead = 0, NodeLeftHand = 1, NodeRightHand = 2;

    // Runtime state of one LiveCoreStageDisplayCamera (real offsets from dump.cs).
    class Cam
    {
        public LiveCoreStageDisplayCamera comp;
        public bool initialized;
        public bool isPaused;              // 0x30 (only PauseMBus/OnPause 0x2F74550 sets it; no pause bus here -> stays false)
        public int? cullType;              // 0x34
        public int? memberId;              // 0x44
        public int? traceNode;             // 0x4C
        public int? traceType;             // 0x54
        public float fieldOfViewOffset;    // 0x5C
        public Vector3 cameraPositionOffset, tracePositionOffset;   // 0x60, 0x6C
        public Color tintColor;            // 0x78
        public Transform member;           // 0x90 LiveCoreMember (here: the BodyPartManager owner of slot memberId)
        public LLAS.Components.Members.BodyPartManager bpm;
        public Transform traceTarget;      // 0x98
        public LiveDisplayCameraTracePattern pattern;   // 0xA0
        public int characterMask;          // 0xA8
        public Vector3 tracePointPosition, cameraPosition;   // 0xAC, 0xB8
        public bool tracePointMoving, cameraMoving;          // 0xC4, 0xC5
        public Material[] displayMaterials;                  // 0xC8
        public RenderTexture displayTexture;                 // 0xD0
    }
    class TrackState { public TimelineClip[] clips; public Cam cam; public string path; }

    readonly Dictionary<LiveCoreStageDisplayCamera, Cam> cams = new Dictionary<LiveCoreStageDisplayCamera, Cam>();
    readonly List<TrackState> tracks = new List<TrackState>();
    Camera mainCam;

    // Thrown where the game throws (ApplyMemberId / ApplyTraceType / ApplyCullType): aborts the rest of that PostProcess.
    class GameThrow : Exception { public GameThrow(string m) : base(m) { } }

    Cam Get(LiveCoreStageDisplayCamera c)
    {
        Cam s; if (!cams.TryGetValue(c, out s)) { s = new Cam { comp = c }; cams[c] = s; }
        return s;
    }

    public override bool Bind(TrackAsset track, TimelineClip[] clips, GameObject boundGo, string path)
    {
        if (!(clips[0].asset is LiveDisplayCameraClip)) return false;
        // LiveMixerBase.ProcessFrame 0x2B3996C: playerData cast to LiveCoreStageDisplayCamera; null -> mixer never runs.
        var comp = boundGo != null ? boundGo.GetComponent<LiveCoreStageDisplayCamera>() : null;
        if (comp == null) { Debug.LogWarning("[PORT] DisplayCamera " + path + ": no LiveCoreStageDisplayCamera on binding, mixer inactive"); return true; }
        tracks.Add(new TrackState { clips = clips, cam = Get(comp), path = path });
        Debug.Log("[PORT] DisplayCamera bind " + path + " x" + clips.Length + " on " + comp.name
            + " cull=" + string.Join(",", clips.Select(c => ((LiveDisplayCameraClip)c.asset).cullType.ToString()).Distinct().ToArray())
            + " member=" + string.Join(",", clips.Select(c => ((LiveDisplayCameraClip)c.asset).memberId.ToString()).Distinct().ToArray())
            + " node=" + string.Join(",", clips.Select(c => ((LiveDisplayCameraClip)c.asset).traceNode.ToString()).Distinct().ToArray())
            + " type=" + string.Join(",", clips.Select(c => ((LiveDisplayCameraClip)c.asset).traceType.ToString()).Distinct().ToArray()));
        return true;
    }

    // BodyPartManager.Initialize 0x27C0170, run once when the member is set up: LeftHand(0x78) / RightHand(0x90) =
    // ComponentExtensions.DeepFindEqual(gameObject, "LeftHand" / "RightHand", includeInactive false, includeSelf false)
    // (asm 0x27C035C..0x27C037C / 0x27C03E0..0x27C0400). get_LeftHand 0x27C0130 / get_RightHand 0x27C0160 only return the fields,
    // so the hands are resolved once here and not again at trace time.
    readonly Dictionary<LLAS.Components.Members.BodyPartManager, GameObject[]> hands = new Dictionary<LLAS.Components.Members.BodyPartManager, GameObject[]>();
    GameObject[] Hands(LLAS.Components.Members.BodyPartManager bpm)
    {
        if (bpm == null) return null;
        GameObject[] h;
        if (!hands.TryGetValue(bpm, out h)) { h = new[] { DeepFindEqual(bpm, "LeftHand"), DeepFindEqual(bpm, "RightHand") }; hands[bpm] = h; }
        return h;
    }

    public override void Setup(Transform stageRoot, Camera cam)
    {
        mainCam = cam;
        if (Fx != null && Fx.MemberRoots != null)
            foreach (var root in Fx.MemberRoots.Values)
                if (root != null) Hands(root.GetComponentInChildren<LLAS.Components.Members.BodyPartManager>(true));

        int n = 0;
        if (stageRoot != null)
            foreach (var se in stageRoot.GetComponentsInChildren<LiveCoreStageEffect>(true))
            {
                // LiveCoreStageEffect.Initialize 0x2F6F4C4: displays(0x30) = GetComponentsInChildren<LiveCoreStageDisplay>(true),
                // displayCamera(0x38) = GetComponentInChildren<LiveCoreStageDisplayCamera>(true); if displayCamera != null:
                // displayCamera.Initialize(componentReferer, displayCameraRTSize(0x40), displays, enableStageDisplayParticleMask).
                var dc = se.GetComponentInChildren<LiveCoreStageDisplayCamera>(true);
                if (dc == null) continue;
                var displays = se.GetComponentsInChildren<LiveCoreStageDisplay>(true);
                // enableStageDisplayParticleMask: same flag LiveEffects.StageDisplayParticleMask (= true) uses for the displays.
                Initialize(Get(dc), se.displayCameraRTSize, displays, PortQualitySet.Current.StageDisplay);
                n++;
            }
        Debug.Log("[PORT] DisplayCamera setup: tracks=" + tracks.Count + " displayCameras=" + n
            + " nameToLayer(Character)=" + LayerMask.NameToLayer("Character")
            + string.Concat(cams.Values.Select(s => " [" + s.comp.name + " cam=" + (s.comp.displayCamera != null ? s.comp.displayCamera.name : "null")
                + " mats=" + (s.displayMaterials != null ? s.displayMaterials.Length : -1)
                + " rt=" + (s.displayTexture != null ? s.displayTexture.width + "x" + s.displayTexture.height : "null")
                + " patterns=" + (s.comp.traceSettings != null && s.comp.traceSettings.patterns != null ? s.comp.traceSettings.patterns.Count : -1) + "]").ToArray()));
    }

    // LiveCoreStageDisplayCamera.Initialize 0x2F7287C
    void Initialize(Cam s, int rtSize, LiveCoreStageDisplay[] dpList, bool enableDisplay)
    {
        s.isPaused = false; s.traceType = null; s.member = null; s.bpm = null; s.traceTarget = null;
        s.traceNode = null; s.memberId = null; s.cullType = null;
        int layer = LayerMask.NameToLayer("Character");
        s.characterMask = 1 << (layer & 31);   // TagManager has the game's layer names: Character = 16
        if (s.comp.displayCamera != null) s.comp.displayCamera.enabled = enableDisplay;
        if (enableDisplay)
        {
            // <>c.<Initialize>b__32_0 0x2F746F8: x.GetDisplayBgMaterials() ?? Empty; GetDisplayBgMaterials 0x2F722AC:
            // materialReferences(0x28) == null ? null : materialReferences.Select(r => r.bgMaterial).ToArray().
            // <Initialize>b__32_1 0x2F745DC: x != null && x.HasProperty(additiveTexId) (icall name string at 0x56fc318).
            s.displayMaterials = dpList
                .SelectMany(d => d.materialReferences != null ? d.materialReferences.Select(r => r != null ? r.bgMaterial : null) : Enumerable.Empty<Material>())
                .Where(m => m != null && m.HasProperty(AdditiveTexId)).ToArray();
            SetupRenderTexture(s, rtSize);
            // ConnectMBus 0x2F72CFC: SkillCutinWipeIn/Out, Pause, Resume buses -- not present in an MV (left out).
        }
        s.initialized = true;
        ApplyCullType(s, CullNone);   // Initialize ends with a tail call ApplyCullType(None) 0x2F73888 (0x2F72A68)
    }

    // the display cameras' render textures are made here, not by the scene: destroyed when the MV ends (LiveEffects.OnDestroy)
    static void FreeTexture(Cam s)
    {
        if (s.displayTexture == null) return;
        s.displayTexture.Release(); UnityEngine.Object.Destroy(s.displayTexture); s.displayTexture = null;
    }
    public void Dispose()
    {
        foreach (var s in cams.Values)
        {
            if (s.comp != null && s.comp.displayCamera != null) s.comp.displayCamera.targetTexture = null;
            FreeTexture(s);
        }
    }

    // SetupRenderTexture 0x2F72A6C
    static void SetupRenderTexture(Cam s, int rtSize)
    {
        var cam = s.comp.displayCamera;
        if (cam != null) cam.targetTexture = null;
        FreeTexture(s);
        int w, h;
        switch (rtSize)
        {
            case 0: w = 1024; h = 512; break;    // Size1024x512
            case 1: w = 512; h = 512; break;     // Size512x512
            case 2: w = 1024; h = 1024; break;   // Size1024x1024
            case 3: w = 640; h = 480; break;     // Size640x480
            case 4: w = 480; h = 270; break;     // Size480x270
            case 5: w = 960; h = 540; break;     // Size960x540
            case 6: w = 940; h = 400; break;     // Size940x400 (0x446b0000, 0x43c80000)
            case 7: w = 512; h = 256; break;     // Size512x256
            default: Debug.LogWarning("[PORT] DisplayCamera Unsupported render texture size: " + rtSize); return;   // game throws
        }
        // new RenderTexture(w, h, depth 0, format 0 = ARGB32)
        s.displayTexture = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32);
        if (cam != null) cam.targetTexture = s.displayTexture;
    }

    // ApplyCullType 0x2F73888 (reached from ApplyTraceSettings 0x2F72EC8 / ApplyDefaultTrace 0x2F72EC0 and Initialize)
    void ApplyCullType(Cam s, int t)
    {
        if (s.cullType.HasValue && s.cullType.Value == t) return;
        s.cullType = t;
        var cam = s.comp.displayCamera;
        int mask;
        if (t == CullNone) mask = 0;
        else if (t == CullCharacterOnly) mask = s.characterMask;
        else if (t == CullFull)
        {
            // componentReferer.CameraManager.MainCamera.cameraWork(0x18).cameraComponent(0x18).cullingMask, copied once.
            // Our main camera has mask 0 until MvPlayer.Reveal sets the game mask: use that value in that window.
            mask = mainCam != null ? mainCam.cullingMask : 0;
            if (mask == 0) mask = PortSplitScreen.MainMask;
        }
        else throw new GameThrow("CullType is invalid: " + t);
        if (cam != null) cam.cullingMask = mask;
    }

    // ApplyMemberId 0x2F72F60
    bool ApplyMemberId(Cam s, int id)
    {
        if (s.memberId.HasValue && s.memberId.Value == id) return false;
        s.memberId = id;
        // componentReferer.MemberManager.members(0x18)[id - 1]; 1 <= id <= Length else ArgumentOutOfRangeException.
        Transform root = null;
        if (id <= 0 || Fx == null || Fx.MemberRoots == null || !Fx.MemberRoots.TryGetValue(id, out root) || root == null)
            throw new GameThrow("invalid member id: " + id);
        s.member = root;
        s.bpm = root.GetComponentInChildren<LLAS.Components.Members.BodyPartManager>(true);
        if (s.traceNode.HasValue) ApplyTraceNode(s, s.traceNode.Value, true);
        return true;
    }

    // ApplyTraceNode 0x2F731BC
    bool ApplyTraceNode(Cam s, int n, bool forced)
    {
        if (s.traceNode.HasValue && s.traceNode.Value == n && !forced) return false;
        if (s.member == null) return false;
        s.traceNode = n;
        GameObject go;
        // member(0x90).BodyParts (CommonCoreMember.get_BodyParts 0x27C081C), then the switch at 0x2F732A4:
        var h = n == NodeLeftHand || n == NodeRightHand ? Hands(s.bpm) : null;
        if (n == NodeHead) go = s.bpm != null ? s.bpm.head : null;                              // get_Head 0x27C0070 (field 0x18)
        else if (n == NodeLeftHand) go = h != null ? h[0] : null;                               // get_LeftHand 0x27C0130 (field 0x78)
        else if (n == NodeRightHand) go = h != null ? h[1] : null;                              // get_RightHand 0x27C0160 (field 0x90)
        else throw new GameThrow("Invalid trace node: " + n);                                   // NotImplementedException (0x2F733EC)
        s.traceTarget = go != null ? go.transform : null;   // game: NRE on null GameObject
        return true;
    }

    // ComponentExtensions.DeepFindEqual 0x28D7B1C (includeInactive false, includeSelf false): children Transforms
    // (excluding self, closure <DeepFindEqual>b__0 0x28D8DE8 compares c.gameObject with self), first whose name.Equals(name).
    static GameObject DeepFindEqual(Component self, string name)
    {
        if (self == null) return null;
        foreach (var c in self.GetComponentsInChildren<Transform>(false))
            if (c.gameObject != self.gameObject && c.name.Equals(name)) return c.gameObject;
        return null;
    }

    // ApplyTraceType 0x2F7340C
    bool ApplyTraceType(Cam s, int t)
    {
        if (s.traceType.HasValue && s.traceType.Value == t) return false;
        s.traceType = t;
        var pats = s.comp.traceSettings != null ? s.comp.traceSettings.patterns : null;
        var p = pats != null ? pats.FirstOrDefault(x => x != null && x.traceType == t) : null;
        if (p == null) throw new GameThrow("No settings found with trace type: " + t);
        s.pattern = p;
        return true;
    }

    // ResetTrace 0x2F73648
    void ResetTrace(Cam s)
    {
        if (s.traceTarget == null || s.pattern == null) return;   // pattern null would NRE in the game
        s.tracePointPosition = s.traceTarget.position + s.tracePositionOffset;
        s.cameraPosition = s.tracePointPosition + s.pattern.cameraOffset + s.cameraPositionOffset;
        if (s.comp.displayCamera != null) s.comp.displayCamera.fieldOfView = s.pattern.fieldOfView;
        s.comp.transform.position = s.cameraPosition;
        s.comp.transform.LookAt(s.tracePointPosition, Vector3.up);
    }

    public override void Tick(double t)
    {
        foreach (var tr in tracks)
        {
            var s = tr.cam;
            // PreProcess 0x2927998: memberId/traceNode/traceType = null, cullType = None, fov = 0,
            // cameraPositionOffset = tracePositionOffset = UtilVector.Zero3 (0x48), tintColor = UtilColor.Clear (0xA0).
            int? mId = null, mNode = null, mType = null; int mCull = CullNone; float mFov = 0f;
            Vector3 mCamOff = Vector3.zero, mTraceOff = Vector3.zero; Color mTint = new Color(0f, 0f, 0f, 0f);
            bool processed = false;
            // Process 0x2927A70 per active clip: cullType/memberId/traceNode/traceType/offsets = clip's (last wins),
            // fieldOfViewOffset += clip.fov * w, tintColor += clip.tint * w.
            foreach (var kv in Active(tr.clips))
            {
                var a = (LiveDisplayCameraClip)kv.Key.asset; float w = kv.Value; processed = true;
                mCull = a.cullType; mId = a.memberId; mNode = a.traceNode; mType = a.traceType;
                mCamOff = a.cameraPositionOffset; mTraceOff = a.tracePositionOffset;
                mFov += a.fieldOfViewOffset * w;
                mTint += a.tintColor * w;
            }
            // PostProcess 0x2927C6C: IsProcessed -> ApplyTraceParameters 0x2F73AF0 (0x2927CFC), then a tail call to
            // ApplyTraceSettings 0x2F72EC8(cullType, memberId.Value, traceNode.Value, traceType.Value) (0x2927D84);
            // not processed -> tail call ApplyDefaultTrace 0x2F72EC0 = ApplyCullType(None) (0x2927DB0).
            try
            {
                int cull = CullNone;
                if (processed)
                {
                    // ApplyTraceParameters 0x2F73AF0
                    s.fieldOfViewOffset = mFov; s.cameraPositionOffset = mCamOff; s.tracePositionOffset = mTraceOff; s.tintColor = mTint;
                    cull = mCull;
                    // ApplyTraceSettings 0x2F72EC8: cullType == None -> memberId/traceNode/traceType = null (0x2F72F38..0x2F72F40);
                    // else ApplyMemberId, ApplyTraceNode(forced false), ApplyTraceType, any true -> ResetTrace 0x2F73648;
                    // then tail call ApplyCullType(cullType) (0x2F72F5C).
                    if (cull == CullNone) { s.memberId = null; s.traceNode = null; s.traceType = null; }
                    else
                    {
                        bool b1 = ApplyMemberId(s, mId.Value);
                        bool b2 = ApplyTraceNode(s, mNode.Value, false);
                        bool b3 = ApplyTraceType(s, mType.Value);
                        if (b1 || b2 || b3) ResetTrace(s);
                    }
                }
                ApplyCullType(s, cull);
            }
            catch (GameThrow e) { Debug.LogWarning("[PORT] DisplayCamera " + tr.path + ": " + e.Message); }
        }

        foreach (var s in cams.Values) if (s.initialized) LateUpdate(s);
    }

    // LiveCoreStageDisplayCamera.LateUpdate 0x2F73DA4 (runs after the timeline in the game too)
    void LateUpdate(Cam s)
    {
        if (!s.cullType.HasValue || s.cullType.Value == CullNone || s.isPaused) return;
        if (s.displayMaterials == null || s.displayMaterials.Length == 0) return;
        if (s.traceTarget == null || s.pattern == null) return;   // pattern null would NRE in the game
        var p = s.pattern;
        float dt = Time.deltaTime * DefaultFPS;
        var thTrace = s.tracePointMoving ? p.tracePointInMove : p.tracePointOutMove;   // 0x28 : 0x30
        var thCam = s.cameraMoving ? p.cameraInMove : p.cameraOutMove;                 // 0x40 : 0x48
        Vector3 tracePos = s.traceTarget.position + s.tracePositionOffset;
        Vector3 camTarget = tracePos + p.cameraOffset + s.cameraPositionOffset;
        s.tracePointMoving = CheckMoveState(tracePos, s.tracePointPosition, thTrace);
        s.cameraMoving = CheckMoveState(camTarget, s.cameraPosition, thCam);
        if (s.tracePointMoving)
        {   // spring.x drives XZ, spring.y drives Y
            float kxz = Mathf.Clamp01(dt * p.tracePointSpringStrength.x), ky = Mathf.Clamp01(dt * p.tracePointSpringStrength.y);
            s.tracePointPosition.x = Mathf.Lerp(s.tracePointPosition.x, tracePos.x, kxz);
            s.tracePointPosition.z = Mathf.Lerp(s.tracePointPosition.z, tracePos.z, kxz);
            s.tracePointPosition.y = Mathf.Lerp(s.tracePointPosition.y, tracePos.y, ky);
        }
        if (s.cameraMoving)
        {
            float kxz = Mathf.Clamp01(dt * p.cameraSpringStrength.x), ky = Mathf.Clamp01(dt * p.cameraSpringStrength.y);
            s.cameraPosition.x = Mathf.Lerp(s.cameraPosition.x, camTarget.x, kxz);
            s.cameraPosition.z = Mathf.Lerp(s.cameraPosition.z, camTarget.z, kxz);
            s.cameraPosition.y = Mathf.Lerp(s.cameraPosition.y, camTarget.y, ky);
        }
        if (s.tracePointMoving || s.cameraMoving)
        {
            s.comp.transform.position = s.cameraPosition;
            s.comp.transform.LookAt(s.tracePointPosition, Vector3.up);
        }
        if (s.comp.displayCamera != null) s.comp.displayCamera.fieldOfView = p.fieldOfView + s.fieldOfViewOffset;
        foreach (var m in s.displayMaterials)
        {
            if (m == null) continue;
            m.SetTexture(AdditiveTexId, s.displayTexture);
            m.SetColor(TintColorId, s.tintColor);
        }
    }

    // CheckMoveState 0x2F74380: d = target - current; d.y outside [minY, maxY] or UtilVector.GetSqLengthXZ(d)
    // (0x296237C: x*x + z*z) > distXZ^2.
    static bool CheckMoveState(Vector3 target, Vector3 current, LiveDisplayCameraTraceThreshold th)
    {
        if (th == null) return false;
        Vector3 d = target - current;
        if (th.maxY < d.y || d.y < th.minY) return true;
        return th.distXZ * th.distXZ < d.x * d.x + d.z * d.z;
    }
}
