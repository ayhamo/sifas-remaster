// Split screen: LiveSplitScreenTrack / LiveSplitScreenMixer / LiveSplitScreenEffect, plus the Live3D OverlayCamera.
// Spec, RVAs and the untraced parts: library/ports/PortSplitScreen.md (9 MVs: 12056_*, 12085_*, 12087_*).
//  - Build (MvPlayer, before the binding loop): /EntryPoint/Live/Cameras/OverlayCamera always (Live3D scene object), and
//    /EntryPoint/Live/Cameras/SplitScreenEffect only when the timeline has a SplitScreen track (OnTrackNotFound 0x20F3B90
//    deactivates it otherwise, so IsSplitScreenEnabled 0x2F6163C is false).
//  - Mixer (Pre 0x20F4A48 / Process 0x20F4AF0 / Post 0x20F4E0C): the highest-weight clip decides everything (strict >).
//  - Effect: UpdateMainCameraStatus 0x29A223C, UpdateStatus 0x29A18EC, UpdateMesh 0x29A1AA0, UpdateRenderTexture 0x29A1C40,
//    UpdateMaxRenderTextureSize 0x29A1728; sub cameras render into ARGB32 RTs drawn by the OverlayCamera through the masks.
//  - SubCameraOffsetN (LiveCameraOffset on SubCameraN, target SubCameraN/Offset): same maths as the main camera's (LiveEffects).
//  - Gaze targets 37..40 = SubCameraN roots (LiveMemberEyeContact.Initialize 0x29978FC); AxisBillboard faces a rendering sub camera
//    (PortStageComponents.OnWillRenderObject reads SubCameraTransforms; also used for the light-shaft billboards).
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Timeline;
using LLAS.Scene.Live;
using LLAS.Scene.Live.Components;

public class PortSplitScreen : LivePort, IDisposable
{
    public const int OverlayLayer = 20;          // "OverlayEffect"
    const float StandardRatio = 0.75f, StandardHeight = 1080f;
    public static Camera Overlay;                // LiveCoreCameraManager.OverlayCamera
    static CameraAspectCorrector overlayCorr;
    public static bool Enabled;                  // IsSplitScreenEnabled
    static Camera mainCam;
    static readonly Transform[] roots = new Transform[4], offsets = new Transform[4];
    static readonly Camera[] cams = new Camera[4];
    // LiveSplitScreenEffect.SubCameraTransforms (0x18, get 0x29A1164): cameras[i].transform, filled by Initialize 0x29A1174
    // (asm 0x29A1384..0x29A1430). Read by AxisBillboard.OnWillRenderObject 0x27BF944 when IsSplitScreenEnabled.
    public static readonly Transform[] SubCameraTransforms = new Transform[4];
    static readonly MeshFilter[] filters = new MeshFilter[4];
    static readonly GameObject[] renderers = new GameObject[4];
    static readonly Material[] mats = new Material[4];
    static readonly RenderTexture[] rts = new RenderTexture[4];
    static float maxRenderTextureSize, lastCorr; static int aaLevel = 1, lastW, lastH, lastAa, lastColorH;

    static readonly int GradeOnId = Shader.PropertyToID("_GradeOn"), VibranceId = Shader.PropertyToID("_Vibrance"), ContrastId = Shader.PropertyToID("_Contrast"), LiftId = Shader.PropertyToID("_Lift");
    static readonly bool SplitLog =Array.IndexOf(CmdArgs.All, "-splitlog") >= 0;   // TEST
    TimelineClip[] clips;
    readonly TimelineClip[][] offsetClips = new TimelineClip[4][];

    // CameraAspectCorrectorApplier.LateUpdate 0x2F5E218: corrector.Correct() every frame
    class CorrectorApplier : MonoBehaviour { public CameraAspectCorrector corrector; void LateUpdate() { if (corrector != null) corrector.Correct(); } }

    // the sub cameras' render textures and the mask materials are made here, not by the scene: destroyed when the MV ends
    // (LiveEffects.OnDestroy -> Dispose) and before the next MV builds its own
    static void FreeTargets()
    {
        for (int i = 0; i < 4; i++)
        {
            if (rts[i] != null) { if (cams[i] != null) cams[i].targetTexture = null; rts[i].Release(); UnityEngine.Object.Destroy(rts[i]); rts[i] = null; }
            if (mats[i] != null) { UnityEngine.Object.Destroy(mats[i]); mats[i] = null; }
        }
    }
    public void Dispose() { FreeTargets(); }

    public static void Build(Transform camsRoot, TimelineAsset timeline, Camera main)
    {
        // statics survive between MVs (song select -> MV -> back): reset them
        FreeTargets();
        for (int i = 0; i < 4; i++) { roots[i] = offsets[i] = null; cams[i] = null; SubCameraTransforms[i] = null; filters[i] = null; renderers[i] = null; MemberFacial.GazeTargets.Remove(37 + i); }
        mainCam = main;
        // Live3D level35 /EntryPoint/Live/Cameras/OverlayCamera (3.2)
        var og = new GameObject("OverlayCamera"); og.layer = OverlayLayer;
        og.transform.SetParent(camsRoot, false); og.transform.localPosition = new Vector3(0f, 200f, -10f);
        Overlay = og.AddComponent<Camera>();
        Overlay.orthographic = true; Overlay.orthographicSize = 5f; Overlay.nearClipPlane = 1f; Overlay.farClipPlane = 40f;
        Overlay.depth = 20; Overlay.clearFlags = CameraClearFlags.Nothing;   // Live3D level35 OverlayCamera m_ClearFlags 4
        Overlay.cullingMask = 1 << OverlayLayer;
        if (!PortQualitySet.Current.StageOverlayEffect) Overlay.cullingMask &= ~(1 << OverlayLayer);   // LiveCoreCameraManager.Initialize 0x2F61710, asm 0x2F61914..0x2F6198C (quality sets 1/2)
        Overlay.allowHDR = false; Overlay.useOcclusionCulling = false;
        overlayCorr = og.AddComponent<CameraAspectCorrector>(); overlayCorr.target = Overlay;   // mode Standard
        og.AddComponent<CorrectorApplier>().corrector = overlayCorr;
        if (Array.IndexOf(CmdArgs.All, "-nooverlay") >= 0) Overlay.enabled = false;   // TEST

        // CreateSplitScreenEffect only with q.SplitScreen (0x2F6206C); the MotionMisc "splitscreen" group must exist (not-found callback 0x20F3B90).
        Enabled = PortQualitySet.Current.SplitScreen && PortQualitySet.HasSplitScreenGroup(timeline);
        MemberFacial.SplitScreenEnabled = Enabled;
        if (!Enabled) return;

        // Resources/Live/SplitScreen/SplitScreenEffect (3.1), instantiated under the camera manager (3.3)
        var effect = new GameObject("SplitScreenEffect").transform; effect.SetParent(camsRoot, false);
        var camsT = new GameObject("Cameras").transform; camsT.SetParent(effect, false);
        var meshesT = new GameObject("Meshes").transform; meshesT.SetParent(effect, false);
        var sh = Resources.Load<Shader>("Shaders/SifasSplitMask") ?? Shader.Find("Hidden/SifasMV/SplitMask");
        aaLevel = PostFX.Msaa;
        overlayCorr.UpdateCorrection();
        for (int i = 0; i < 4; i++)
        {
            var root = new GameObject("SubCamera" + (i + 1)).transform; root.SetParent(camsT, false);
            root.gameObject.AddComponent<Animator>();
            var off = new GameObject("Offset").transform; off.SetParent(root, false);
            var cg = new GameObject("Camera"); cg.transform.SetParent(off, false);
            cg.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);
            cg.tag = "MainCamera";
            var c = cg.AddComponent<Camera>();
            c.clearFlags = CameraClearFlags.SolidColor; c.backgroundColor = new Color(0f, 0f, 0f, 0f);
            c.fieldOfView = 30f; c.nearClipPlane = 0.1f; c.farClipPlane = 1000f; c.depth = 0;
            c.cullingMask = MainMask; c.allowHDR = true; c.useOcclusionCulling = false;
            // MSAAUtility.SetCameraMSAALevel 0x295C75C: QualitySettings.antiAliasing = level (0x295C778), then per camera
            // allowMSAA = level != Off(1) (0x295C7C4..0x295C7D4). The global write is left to the camera manager's own call
            // (ApplyLiveCameraMSAALevel 0x2F62234, same level, runs for every MV); the sub cameras render into RTs with their own
            // antiAliasing, which QualitySettings.antiAliasing does not change.
            c.allowMSAA = aaLevel != 1;
            cg.SetActive(false);
            var work = root.gameObject.AddComponent<LiveCoreCameraWork>(); work.target = c; work.aspectCorrector = null;   // no aspect correction
            AddByName(root.gameObject, "LLAS.Scene.Live.LiveCameraOffset");
            roots[i] = root; offsets[i] = off; cams[i] = c; SubCameraTransforms[i] = c.transform;
            MemberFacial.GazeTargets[37 + i] = root;   // GetSubCameraTransform 0x29981E8 = cameraOffsets[i].transform (the root)

            var mg = new GameObject("Mesh" + (i + 1)); mg.layer = OverlayLayer; mg.transform.SetParent(meshesT, false);
            mg.transform.localPosition = new Vector3(0f, 200f, 0f);
            float s = overlayCorr.DefaultOrthographicSize / StandardRatio;   // Initialize: 5 / 0.75
            mg.transform.localScale = new Vector3(s, s, 1f);
            filters[i] = mg.AddComponent<MeshFilter>();
            var mr = mg.AddComponent<MeshRenderer>();
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; mr.receiveShadows = false;
            mats[i] = new Material(sh); mr.sharedMaterial = mats[i];
            renderers[i] = mg; mg.SetActive(false);
        }
        UpdateMaxRenderTextureSize();
        lastW = Screen.width; lastH = Screen.height; lastAa = aaLevel; lastCorr = overlayCorr.Correction; lastColorH = PostFX.ColorHeight;
        Debug.Log("[PORT] SplitScreen effect built: maxRT=" + maxRenderTextureSize + " aa=" + aaLevel);
    }

    // The game's main 3D camera mask, level35 MainCamera: 202096659 = layers 0,1,4,14,15,16,17,19,26,27 (no 20 OverlayEffect,
    // no 21 Invisible). LiveCoreCameraManager.Initialize 0x2F61710 (asm 0x2F61914..0x2F6198C) changes only the overlay camera.
    public const int MainMask = 202096659;

    static void AddByName(GameObject go, string fullName)
    {
        var type = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(fullName)).FirstOrDefault(x => x != null);
        if (type != null) go.AddComponent(type);
    }

    public override bool Bind(TrackAsset track, TimelineClip[] c, GameObject boundGo, string path)
    {
        if (!Enabled) return false;
        if (c[0].asset is LiveSplitScreenClip) { clips = c; Debug.Log("[PORT] SplitScreen " + path + " x" + c.Length); return true; }
        if (c[0].asset is LiveCameraOffsetClip && boundGo != null)
            for (int i = 0; i < 4; i++)
                if (boundGo.transform == roots[i]) { offsetClips[i] = c; Debug.Log("[PORT] SplitScreen offset " + path + " -> SubCamera" + (i + 1)); return true; }
        return false;
    }

    static readonly bool OverlayDiag = Array.IndexOf(CmdArgs.All, "-overlaydiag") >= 0; static bool overlayLogged;   // TEST
    static void LogOverlay()
    {
        foreach (var r in UnityEngine.Object.FindObjectsByType<Renderer>(FindObjectsSortMode.InstanceID))
        {
            if (r.gameObject.layer != OverlayLayer || !r.enabled || !r.gameObject.activeInHierarchy) continue;
            var p = r.transform; var path = p.name; while ((p = p.parent) != null) path = p.name + "/" + path;
            var ms = r.sharedMaterials.Where(m => m != null).Select(m =>
                m.name + "|" + (m.shader != null ? m.shader.name : "none") + "|q" + m.renderQueue
                + (m.HasProperty("_Color") ? "|c" + m.GetColor("_Color") : "")
                + (m.HasProperty("_TintColor") ? "|t" + m.GetColor("_TintColor") : "")
                + (m.mainTexture != null ? "|tex " + m.mainTexture.name : "")).ToArray();
            Debug.Log("[OVL] " + path + " " + r.GetType().Name + " bounds=" + r.bounds + " mats=" + string.Join(";", ms));
        }
    }

    public override void Tick(double t)
    {
        if (OverlayDiag && !overlayLogged && t > 5.4) { overlayLogged = true; LogOverlay(); }
        if (!Enabled) return;
        // CUSTOM final grade (Glow & colour "colour", -remaster): the main picture is graded when presented (PostFX.Present), the
        // OverlayCamera draws the panes after that, so each mask applies the same grade (SifasSplitMask, RemasterGrade's maths)
        var g = PostFX.Grade;
        for (int i = 0; i < 4; i++)
        {
            if (mats[i] == null) continue;
            mats[i].SetFloat(GradeOnId, g != null ? 1f : 0f);
            if (g != null) { mats[i].SetFloat(VibranceId, g.GetFloat(VibranceId)); mats[i].SetFloat(ContrastId, g.GetFloat(ContrastId)); mats[i].SetFloat(LiftId, g.GetFloat(LiftId)); }
        }
        // Player difference (audit 2026-11-28 #29): the size also follows its other inputs, the overlay's aspect correction and
        // the colour buffer height. Both are written in other LateUpdates with no set order, so on a resize they could still
        // hold the old values here and the panes kept a stale size until the next resize.
        float corr = overlayCorr != null ? overlayCorr.Correction : 1f; int colorH = PostFX.ColorHeight;
        if (Screen.width != lastW || Screen.height != lastH || PostFX.Msaa != lastAa || corr != lastCorr || colorH != lastColorH)
        {   // LiveCoreCameraManager.Update 0x2F62D20 -> UpdateRenderTextures 0x29A2170
            lastW = Screen.width; lastH = Screen.height; lastAa = aaLevel = PostFX.Msaa; lastCorr = corr; lastColorH = colorH;
            foreach (var cam in cams) cam.allowMSAA = aaLevel != 1;   // ApplyCameraMSAALevel 0x29A1710 -> SetCameraMSAALevel 0x295C75C
            // UpdateRenderTextures 0x29A2170: UpdateMaxRenderTextureSize, then per unit UpdateRenderTexture(i, unit.filter.mesh)
            // (the game's instancing getter; sharedMesh here, see UpdateMesh: the same mesh and bounds).
            UpdateMaxRenderTextureSize();
            if (SplitLog) Debug.Log("[SPLIT] max RT size " + maxRenderTextureSize + " (screen " + lastW + "x" + lastH + ", colour height " + colorH + ", correction " + corr + ")");
            for (int i = 0; i < 4; i++) UpdateRenderTexture(i, filters[i].sharedMesh);
        }
        // mixer
        bool main = true; float maxWeight = 0f; var en = new bool[4]; var mesh = new Mesh[4];
        if (clips != null)
            foreach (var kv in Active(clips))
            {
                if (!(maxWeight < kv.Value)) continue;
                var a = (LiveSplitScreenClip)kv.Key.asset;
                main = a.mainCamera != 0;
                en[0] = a.subCamera1 != 0; en[1] = a.subCamera2 != 0; en[2] = a.subCamera3 != 0; en[3] = a.subCamera4 != 0;
                mesh[0] = a.mask1; mesh[1] = a.mask2; mesh[2] = a.mask3; mesh[3] = a.mask4;
                maxWeight = kv.Value;
            }
        if (SplitLog) Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[SPLIT] t={0:F4} main={1} w={2:F3} en={3}{4}{5}{6} n={7}", t, main, maxWeight, en[0] ? 1 : 0, en[1] ? 1 : 0, en[2] ? 1 : 0, en[3] ? 1 : 0, clips == null ? -1 : Active(clips).Count()));
        if (mainCam != null) mainCam.enabled = main;   // UpdateMainCameraStatus
        for (int i = 0; i < 4; i++)
        {   // UpdateStatus
            UpdateMesh(i, mesh[i]);
            if (cams[i].gameObject.activeSelf != en[i]) cams[i].gameObject.SetActive(en[i]);
            if (renderers[i].activeSelf != en[i]) renderers[i].SetActive(en[i]);
        }
        // SubCameraOffsetN: LiveCameraOffsetMixer Process 0x2922D00 / PostProcess 0x2922DD8 (zero when no clip is active)
        for (int i = 0; i < 4; i++)
        {
            float y = 0f;
            if (offsetClips[i] != null)
                foreach (var kv in Active(offsetClips[i]))
                {
                    var a = (LiveCameraOffsetClip)kv.Key.asset; Transform root;
                    if (!Fx.MemberRoots.TryGetValue(a.memberPosition, out root) || root == null) continue;   // (a slot destroyed mid-MV)
                    var node = root.GetComponentInChildren<LiveCoreMemberNodeScaling>(true);
                    if (node != null) y += (node.HeightScale - 1f) * a.intensity * kv.Value;
                }
            offsets[i].localPosition = new Vector3(0f, y, 0f);
        }
    }

    static void UpdateMaxRenderTextureSize()
    {
        float corr = overlayCorr.Correction;
        float h = PostFX.ColorHeight;   // BeforePostprocessingBuffer.height
        float m = aaLevel == 1 ? Mathf.Min(StandardHeight, h) : Mathf.Max(StandardHeight, h);
        maxRenderTextureSize = m / (StandardRatio / corr);
    }

    // UpdateMesh 0x29A1AA0: mesh == null -> return (0x29A1B10); units[i].filter(+0x18).mesh (MeshFilter.get_mesh 0x34B1268, the
    // instancing getter, not sharedMesh) == mesh -> return (0x29A1BA4); filter.mesh = mesh (set_mesh 0x34B12D4, 0x29A1C1C);
    // tail call UpdateRenderTexture(i, mesh) (0x29A1C3C).
    // Player difference (audit 2026-11-28 #29): the instancing getter never returns the mask asset just set (it hands out a
    // copy), so the game's early return never fires: every frame of a split clip made a new Mesh copy (never destroyed) and
    // a new RT per pane. Comparing sharedMesh, the mesh the filter draws, keeps the same picture (same mesh and bounds, the
    // RT is drawn each frame anyway) and rebuilds only when the mask changes.
    static void UpdateMesh(int i, Mesh mesh)
    {
        if (mesh == null) return;
        if (filters[i].sharedMesh == mesh) return;
        filters[i].sharedMesh = mesh;
        UpdateRenderTexture(i, mesh);
    }

    // UpdateRenderTexture 0x29A1C40: mesh == null -> return (0x29A1CC4); w/h = Math.Round(maxRenderTextureSize * bounds.extents.x/y)
    // (banker's rounding, 0x29A1D3C..0x29A1E58); w == 0 or h == 0 -> return; ReleaseRenderTexture 0x29A2030; new RenderTexture.
    static void UpdateRenderTexture(int i, Mesh mesh)
    {
        if (mesh == null) return;
        var e = mesh.bounds.extents;
        int w = (int)Math.Round((double)(maxRenderTextureSize * e.x)), h = (int)Math.Round((double)(maxRenderTextureSize * e.y));
        if (w == 0 || h == 0) return;
        if (rts[i] != null) { cams[i].targetTexture = null; rts[i].Release(); UnityEngine.Object.Destroy(rts[i]); rts[i] = null; }
        // Game: new RenderTexture(w, h, 0, ARGB32) (ctor 0x40F114C, w3 = depth 0, w4 = format 0 at 0x29A1E84), filterMode
        // Bilinear, antiAliasing = aaLevel (+0x60), Create. The sub cameras are allowHDR and the game's GraphicsSettings
        // (APK globalgamemanagers) has useHDR = true, hdrMode = 2 (R11G11B10) on tiers 1-3, so Unity 2018.4 renders them into
        // an HDR intermediate with its own depth buffer and resolves into this RT. The port's default tier settings also
        // have HDR on, so the result is the same; the 24-bit depth here only keeps depth testing if that intermediate is
        // ever skipped. Engine detail not traced in libunity.so: the intermediate's depth format; the port's intermediate is
        // FP16 (Unity default tier) instead of R11G11B10 (the mask shader reads RGB only, so only the precision differs).
        var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32) { filterMode = FilterMode.Bilinear, antiAliasing = aaLevel, name = "SplitScreen" + (i + 1) };
        rt.Create();
        rts[i] = rt; mats[i].SetTexture("_MainTex", rt); cams[i].targetTexture = rt;
        if (SplitLog) Debug.Log("[SPLIT] RT" + (i + 1) + " " + w + "x" + h + " mesh=" + mesh.name + " frame=" + Time.frameCount);   // TEST
    }

    // Recorder: while the main camera is off, the screen is the overlay composite (PostFX.Save calls this).
    // Recorder / screenshots: the screen = the post result (or black while the main camera is off) + the OverlayCamera on top.
    public static bool SaveComposite(string path, Texture under)
    {
        if (Overlay == null || !Overlay.enabled) return false;
        bool mainOn = mainCam == null || mainCam.enabled;
        int w = under != null ? under.width : PostFX.ColorWidth, h = under != null ? under.height : PostFX.ColorHeight;
        var tmp = RenderTexture.GetTemporary(w, h, 24, RenderTextureFormat.ARGB32);
        var prevAct = RenderTexture.active; RenderTexture.active = tmp; GL.Clear(true, true, Color.black);
        if (mainOn && under != null) Graphics.Blit(under, tmp);
        var prevT = Overlay.targetTexture; Overlay.targetTexture = tmp; Overlay.Render(); Overlay.targetTexture = prevT;
        var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
        RenderTexture.active = tmp; tex.ReadPixels(new Rect(0, 0, w, h), 0, 0); tex.Apply(); RenderTexture.active = prevAct;
        System.IO.File.WriteAllBytes(path, tex.EncodeToPNG());
        UnityEngine.Object.Destroy(tex); RenderTexture.ReleaseTemporary(tmp);
        return true;
    }
}
