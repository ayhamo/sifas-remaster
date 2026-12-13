// Port of stage component logic (no timeline tracks): LLAS.Components.AxisBillboard.AxisBillboard,
// LLAS.Scene.Live.Components.LiveCoreLossyScale, LLAS.Scene.Live.Components.LightmapHolder (diagnostic only).
// Spec + offsets + omissions: library/ports/PortStageComponents.md.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using LLAS.Scene.Live.Components;
using LLAS.Components.AxisBillboard;
using SifasStubTypes;

public class PortStageComponents : LivePort
{
    // AxisBillboard fields (dump): cacheTrans 0x18, cameraTargets 0x20, componentReferer 0x28 (none serialized).
    // cameraTargets lives on the component as AxisBillboard.portCameraTargets (hand-added to the stub partial, Assets/Stubs); cacheTrans is
    // the component's own transform (Start 0x27BF774); componentReferer is only read for the split-screen test (PortSplitScreen).
    readonly List<AxisBillboard> billboards = new List<AxisBillboard>();
    readonly List<LiveCoreLossyScale> lossyScales = new List<LiveCoreLossyScale>();

    // LiveCoreStageEffect.Initialize 0x2F6F4C4 builds ONE cameraTargets array and passes it to every AxisBillboard.Initialize
    // of the effect (asm 0x2F6FA1C..0x2F6FA84) and to every InitializeLightShaft 0x2F74800 (asm 0x2F6FCE4..0x2F6FCF4, x3):
    //   new Transform[2] {
    //     [0] componentReferer.CameraManager.MainCamera(0x2F615E0).cameraWork(LiveCoreCamera+0x18)
    //         .cameraComponent(LiveCoreCameraWork+0x18).transform                                 (asm 0x2F6F8DC..0x2F6F96C),
    //     [1] this.displayCamera(0x38) == null ? null : displayCamera.displayCamera(+0x20).transform (asm 0x2F6F970..0x2F6FA18) }
    // where displayCamera(0x38) = GetComponentInChildren<LiveCoreStageDisplayCamera>(true) on the effect (asm 0x2F6F530..0x2F6F548).
    // [0] = the player's main camera (the rendering lens). [1]: a null Camera at +0x20 is an NRE in the game; null here.
    public static Transform[] CameraTargets(LiveCoreStageEffect effect, Camera mainCam)
    {
        var dc = effect != null ? effect.GetComponentInChildren<LiveCoreStageDisplayCamera>(true) : null;
        Camera display = dc != null ? dc.displayCamera : null;
        return new Transform[] { mainCam != null ? mainCam.transform : null, display != null ? display.transform : null };
    }

    // AxisBillboard.OnWillRenderObject 0x27BF944, called by Unity on the real component (AxisBillboard stub partial) for each
    // camera that is about to draw the billboard's own renderer (after that camera's culling); current = Camera.get_current 0x42B3BF8.
    public static void OnWillRenderObject(Transform cacheTrans, Transform[] cameraTargets, Camera current)
    {
        if (cameraTargets == null || cameraTargets.Length == 0) return;          // 0x27BF980..0x27BF98C (never Initialize()d: null)
        if (current == null) return;                                               // game: NRE (0x27BF99C)
        Transform camT = current.transform;                                        // Component.get_transform (0x27BF9AC)
        for (int i = 0; i < cameraTargets.Length; i++)                             // first target with Object.op_Equality(camT, t)
            if (camT == cameraTargets[i]) { RunAxisBillboardY(cacheTrans, cameraTargets[i]); return; }   // 0x27BFA30 -> 0x27BFBEC
        // componentReferer.CameraManager.IsSplitScreenEnabled 0x2F6163C, then the same test against
        // CameraManager.SplitScreenEffect(0x2F6162C).SubCameraTransforms (0x29A1164 = cameras[i].transform, Initialize 0x29A1174).
        if (!PortSplitScreen.Enabled) return;
        var subs = PortSplitScreen.SubCameraTransforms;
        for (int i = 0; i < subs.Length; i++)
            if (camT == subs[i]) { RunAxisBillboardY(cacheTrans, subs[i]); return; }  // 0x27BFBE4 -> 0x27BFBEC
    }

    public override void Setup(Transform stageRoot, Camera cam)
    {
        // LiveCoreStage.Initialize 0x2F6F330 = LiveCoreStageModel.Initialize 0x2F6F3AC (stage ambients only, no billboards) then a
        // tail call to LiveCoreStageEffect.Initialize 0x2F6F4C4, which alone does axisBillboards(0x48) =
        // GetComponentsInChildren<AxisBillboard>(true) on the effect (asm 0x2F6F54C..0x2F6F568) and calls
        // AxisBillboard.Initialize 0x27BFF10(referer, cameraTargets) on each (asm 0x2F6FA1C..0x2F6FA84).
        int uninitialized = 0;
        if (stageRoot != null)
        {
            var effects = stageRoot.GetComponentsInChildren<LiveCoreStageEffect>(true);
            var inEffect = new HashSet<AxisBillboard>();
            foreach (var se in effects)
            {
                var targets = CameraTargets(se, cam);
                foreach (var ab in se.GetComponentsInChildren<AxisBillboard>(true))
                {
                    if (!inEffect.Add(ab)) continue;
                    Initialize(ab, targets);
                    billboards.Add(ab);
                    Start(ab);
                }
            }
            // AxisBillboards outside the stage effect are never Initialize()d: cameraTargets stays null (portCameraTargets is
            // [NonSerialized], so null on load), so OnWillRenderObject returns at 0x27BF984 and they never turn.
            // Start still runs if the serialized component is enabled.
            foreach (var ab in stageRoot.GetComponentsInChildren<AxisBillboard>(true))
                if (!inEffect.Contains(ab)) { uninitialized++; if (ab.enabled) Start(ab); }
        }

        if (stageRoot != null) lossyScales.AddRange(stageRoot.GetComponentsInChildren<LiveCoreLossyScale>(true));

        // LightmapHolder: Load 0x2F5E980 (-> LoadLightProbes 0x2F5ED04, ApplyRendererInfo 0x2F5EF9C, LightmapSettings.lightmaps)
        // has no caller in libil2cpp.so (no BL/B to 0x2F5E980, no LightmapHolder_TypeInfo / GetComponent<LightmapHolder> in
        // script.json), and the class has no Awake/Start/OnEnable. Save 0x2F5F0F4 is an editor-side baker
        // (FindObjectsOfType<MeshRenderer>). So the game never applies lightingScenariosData at runtime; the stage lighting
        // comes from the stage scene bundle itself, which MvPlayer already loads additively. Nothing applied here.
        var holders = stageRoot != null ? stageRoot.GetComponentsInChildren<LightmapHolder>(true) : new LightmapHolder[0];
        int holderMaps = holders.Sum(h => h.lightingScenariosData != null && h.lightingScenariosData.lightmaps != null ? h.lightingScenariosData.lightmaps.Count : 0);
        var active = LightmapSettings.lightmaps;

        Debug.Log("[PORT] StageComponents billboards=" + billboards.Count + " (outside the effect, never turned: " + uninitialized + ")"
            + " cameraTargets=" + string.Join(",", billboards.Select(b => b.portCameraTargets).Where(ts => ts != null).Distinct()
                .Select(ts => "[" + string.Join(",", ts.Select(x => x != null ? x.name : "null").ToArray()) + "]").ToArray())
            + " lossyScale=" + lossyScales.Count
            + " lightmapHolders=" + holders.Length + " (holder lightmaps=" + holderMaps + ", not applied: no runtime caller)"
            + " LightmapSettings.lightmaps=" + (active != null ? active.Length : 0) + " mode=" + LightmapSettings.lightmapsMode);
    }

    // AxisBillboard.Initialize 0x27BFF10 (asm: stp x2,x1,[x0,#0x20] = cameraTargets(0x20)=targets, componentReferer(0x28)=referer;
    // then Behaviour.set_enabled(targets != null && targets.Length != 0)). Used by LiveCoreStageEffect.Initialize (stage billboards)
    // and InitializeLightShaft 0x2F74A8C (shaft billboards).
    public static void Initialize(AxisBillboard ab, Transform[] targets)
    {
        ab.portCameraTargets = targets;
        ab.enabled = targets != null && targets.Length != 0;
    }

    // AxisBillboard.Start 0x27BF774: cacheTrans(0x18) = transform; then on the MeshFilter's sharedMesh:
    //   b = mesh.bounds; s = b.size; m = Mathf.Max(s.x, s.z); b.size = (m, s.y, m); mesh.bounds = b.
    // (Bounds.get_size thunk 0x1F27F2C -> 0x42AE538, set_size 0x1F27F34 -> 0x42AE5C4.)
    // Done once here instead of at the component's first enabled frame; the mesh change is idempotent.
    public static void Start(AxisBillboard ab)
    {
        var mf = ab.GetComponent<MeshFilter>();
        if (mf == null || mf.sharedMesh == null) return;
        var mesh = mf.sharedMesh;
        var b = mesh.bounds;
        var s = b.size;
        float m = Mathf.Max(s.x, s.z);
        b.size = new Vector3(m, s.y, m);
        mesh.bounds = b;
    }

    // Runs in LiveEffects.LateUpdate after the timeline evaluated. Billboards turn at render time in
    // AxisBillboard.OnWillRenderObject (per camera that draws them), not here.
    public override void Tick(double t)
    {
        // LiveCoreLossyScale.LateUpdate 0x2F63FA0: offsetScale at 0x18/0x1C/0x20 (x,y,z).
        //   lossy = transform.lossyScale; local = transform.localScale;
        //   transform.localScale = new Vector3(local.x/lossy.x + off.x, local.y/lossy.y + off.y, local.z/lossy.z + off.z)
        foreach (var ls in lossyScales)
        {
            if (ls == null || !ls.isActiveAndEnabled) continue;   // Unity only sends LateUpdate to active+enabled behaviours
            var tr = ls.transform;
            var lossy = tr.lossyScale;
            var local = tr.localScale;
            var off = ls.offsetScale;
            // CUSTOM (audit 12-05 DEEP 4.3): an axis whose lossy scale is 0 (a parent keyed to scale 0) keeps its local scale:
            // the game's divide gave an infinite scale there, and NaN (inf x 0) stuck on the node after the parent came back
            tr.localScale = new Vector3(lossy.x != 0f ? local.x / lossy.x + off.x : local.x, lossy.y != 0f ? local.y / lossy.y + off.y : local.y,
                                        lossy.z != 0f ? local.z / lossy.z + off.z : local.z);
        }
    }

    // AxisBillboard.RunAxisBillboardY 0x27BFC14
    public static void RunAxisBillboardY(Transform cacheTrans, Transform cameraTarget)
    {
        if (cameraTarget == null) return;                                    // Object.op_Equality(target, null)
        Vector3 up = cacheTrans.up;                                          // Transform.get_up
        Vector3 d = cameraTarget.position - cacheTrans.position;            // Vector3.op_Subtraction
        Vector3 x = Vector3.Cross(up, d).normalized;                         // Cross 0x440DB14, get_normalized thunk 0x1F286EC -> 0x440DF7C
        Vector3 z = Vector3.Cross(x, up).normalized;
        Matrix4x4 m = Matrix4x4.identity;                                    // get_identity 0x34ACA8C
        m.SetColumn(0, x);                                                   // SetColumn thunk 0x1F17700 -> 0x34AC848, Vector4 implicit (w=0)
        m.SetColumn(1, up);
        m.SetColumn(2, z);
        cacheTrans.rotation = ConvertMatrixToQuaternion(ref m);              // Transform.set_rotation
    }

    // AxisBillboard.ConvertMatrixToQuaternion 0x27BFF34 (Matrix4x4 column-major fields: m00 0x0, m10 0x4, m20 0x8, m01 0x10,
    // m11 0x14, m21 0x18, m02 0x20, m12 0x24, m22 0x28). No branch on the trace sign.
    static Quaternion ConvertMatrixToQuaternion(ref Matrix4x4 m)
    {
        // CUSTOM (audit 12-05 DEEP 4.3): at a half turn (the camera straight behind the billboard: 1 + trace = 0) the game's
        // formula takes the root of 0 (or of a rounding-negative value) and divides by it: a NaN / infinite rotation. There
        // the largest diagonal term gives the same rotation (Shepperd); every other case keeps the game's formula as it is.
        if (!(1f + m.m00 + m.m11 + m.m22 > 1e-4f))
        {
            float s;
            if (m.m00 >= m.m11 && m.m00 >= m.m22) { s = Mathf.Sqrt(Mathf.Max(1e-12f, 1f + m.m00 - m.m11 - m.m22)) * 2f; return new Quaternion(0.25f * s, (m.m01 + m.m10) / s, (m.m02 + m.m20) / s, (m.m21 - m.m12) / s); }
            if (m.m11 >= m.m22) { s = Mathf.Sqrt(Mathf.Max(1e-12f, 1f + m.m11 - m.m00 - m.m22)) * 2f; return new Quaternion((m.m01 + m.m10) / s, 0.25f * s, (m.m12 + m.m21) / s, (m.m02 - m.m20) / s); }
            s = Mathf.Sqrt(Mathf.Max(1e-12f, 1f + m.m22 - m.m00 - m.m11)) * 2f; return new Quaternion((m.m02 + m.m20) / s, (m.m12 + m.m21) / s, 0.25f * s, (m.m10 - m.m01) / s);
        }
        float w = Mathf.Sqrt(1f + m.m00 + m.m11 + m.m22) * 0.5f;
        float w4 = w * 4f;
        return new Quaternion((m.m21 - m.m12) / w4, (m.m02 - m.m20) / w4, (m.m10 - m.m01) / w4, w);   // Quaternion..ctor 0x40EAE54 (x,y,z,w)
    }
}
