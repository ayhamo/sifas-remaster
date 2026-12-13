// CUSTOM (roadmap 4.5, not in the game): camera modes in the spirit of the SIFAC MV viewer. Doc: library/docs/CAMERA_MODES.md.
//   Original (default)  the game's timeline camera, untouched
//   Free orbit          left-drag orbit, right/middle-drag pan, wheel zoom, R reset
//   Follow member       orbit around one member with "smart distance" (whole body framed, smoothed)
//   Fixed               static presets ([ / ]): front wide, front close, side left, side right, top
// Other keys: C / Shift+C cycle modes, 1-9 0 - = follow slot 1..12, Shift+same hide/show that member, M mirror,
// V all members / the game's shot culling (custom modes), Ctrl+wheel field of view, F1 help. Disabled with -originalui; keys do nothing while the pause menu is open.
// On screen (review 2026-11-28 change 4): the seek bar's camera button opens a menu with the same calls (MvSeekBar, Menu* below);
// the first MV of a session shows the hint "C camera · F1 keys". Every MV starts in the Original (SIFAS) camera with Mirror
// off, whatever was used before (user 12-02: showcase next / previous too); only the Follow member and the Fixed preset of
// the session are kept (static, never saved to disk), for when the user picks those modes again. The key bindings are unchanged.
//
// How it overrides the game camera without touching the game's writers:
//  - Update (order -1000, before every game script) puts back the game's camera state saved last frame (MainCamera pose,
//    lens fov, post DOF flag), so all game code always reads and writes the game's own values.
//  - LateUpdate (order -1000; the timeline/Animator has already posed the camera in PreLateUpdate) saves that pose and moves
//    /EntryPoint/Live/Cameras/MainCamera, the node the game treats as "the camera" (eye contact target 21, light-shaft
//    billboards), so the lens lands at the custom pose before the game's LateUpdates read it.
//  - Application.onBeforeRender (after every LateUpdate, incl. LiveCoreCameraWork's fov and LiveEffects' lens offset)
//    re-applies the pose exactly, writes the custom fov, turns the post DOF off and keeps the main view on in split-screen.
//  - Mirror: Camera.onPreCull/onPreRender/onPostRender flip the main and overlay camera projections (+ GL.invertCulling).
// With mode Original and mirror off no callback is registered and nothing is written (only key polling runs).
//
// TEST flag: -cammode "<t>:<cmd>[:args];..." runs the same code paths when the timeline reaches t seconds. Commands:
//   original | free | follow:<slot> | fixed[:<preset>] | next | prev | mirror | showall | hide:<slot> | orbit:<dyaw>:<dpitch>[:<zoom>]
//   | pan:<dx>:<dy> | fov:<deg> | reset | help | set:<yaw>:<pitch>:<distance>:<x>:<y>:<z> (free orbit, absolute)
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.Playables;
using LLAS.Scene.Live.Components;

[DefaultExecutionOrder(-1000)]
public class CameraModes : MonoBehaviour
{
    public enum Mode { Original, Free, Follow, Fixed }
    static readonly string[] ModeNames = { "Original", "Free orbit", "Follow member", "Fixed" };
    static readonly string[] PresetNames = { "Front wide", "Front close", "Side left", "Side right", "Top" };
    static CameraModes inst;
    // MvUi.IsTouchBegan: in the orbit modes the left button drags the camera; a click without drag pauses (see Mouse).
    public static bool CapturesMouse { get { return inst != null && inst.isActiveAndEnabled && (inst.mode == Mode.Free || inst.mode == Mode.Follow); } }

    Camera cam, present; Transform lens, rig;
    PlayableDirector director; MvUi ui; PostFX post; CameraAspectCorrector corrector;
    Dictionary<int, Transform> memberRoots; Dictionary<int, int> memberIds;
    readonly Dictionary<int, SkinnedMeshRenderer[]> bodies = new Dictionary<int, SkinnedMeshRenderer[]>();

    Mode mode = Mode.Original;
    bool mirror, help, hooked, mirrorHooked;
    // the session's Follow member and Fixed preset, carried to the next MV (Restore; the mode and Mirror are not: every MV starts
    // in the SIFAS camera); the first MV's key hint is shown once per session
    static int sessionSlot = -1, sessionPreset; static bool hintShown;
    int activeFrames; bool restored; float hintAt = float.MaxValue;
    bool showAll = true;   // custom modes: ignore the game's per-shot member culling (V toggles; PortCulling.ShowAll). Hidden members'
                           // bodies hold their last pose in the game's motion clips until shown again (-testposes)
    int followSlot = -1, preset;
    float fov = 30f;   // vertical fov before the aspect correction (the game's clipFov convention; Live3D lens default 30)

    class Orbit { public Vector3 target, pan; public float yaw, pitch, dist = 8f, zoom = 1f; }
    readonly Orbit free = new Orbit(), follow = new Orbit(), fixd = new Orbit();
    Vector3 followPos; float followDist; bool followInit;

    // game state saved for the next frame's restore
    bool posed, fovSet, dofSet; Vector3 savedPos; Quaternion savedRot; float savedFov; bool savedDof;
    Vector3 camPos; Quaternion camRot;   // the custom lens pose of this frame
    readonly MemberRimLimit rimLimit = new MemberRimLimit();   // without the arcade camera (MemberRimLimit.cs)
    // split-screen parts switched off in the custom modes
    readonly List<Camera> splitCams = new List<Camera>(); readonly List<MeshRenderer> splitMeshes = new List<MeshRenderer>(); bool splitOff;

    // HUD
    string hud = ""; float hudUntil; GUIStyle style; Texture2D bg; Font font; bool fontTried;
    // mouse
    Vector3 lastMouse, downMouse; float downTime; bool leftDown, dragged;
    // TEST script
    readonly List<KeyValuePair<double, string>> script = new List<KeyValuePair<double, string>>(); int scriptAt;
    static Dictionary<int, string> names;

    public static void Attach(GameObject host, Camera cam, PlayableDirector director, MvUi ui, PostFX post, CameraAspectCorrector corrector,
        Dictionary<int, Transform> memberRoots, Dictionary<int, int> memberIds)
    {
        if (MvSettings.OriginalUi || cam == null || cam.transform.parent == null) return;
        var c = host.AddComponent<CameraModes>();
        c.cam = cam; c.lens = cam.transform; c.rig = cam.transform.parent; c.director = director; c.ui = ui; c.post = post;
        c.corrector = corrector; c.memberRoots = memberRoots; c.memberIds = memberIds;
        var p = cam.transform.Find("PostPresent"); c.present = p != null ? p.GetComponent<Camera>() : null;
        // the session's Follow member / Fixed preset from the start (audit 12-03: set only at frame 3, a key in the first frames
        // ran Remember() on the -1 / 0 defaults and lost them for the session)
        c.followSlot = sessionSlot; c.preset = sessionPreset;
        c.ParseScript();
        inst = c;
    }

    void OnDestroy()
    {
        if (inst == this) inst = null;
        Hook(false); HookMirror(false);
        SplitOff(false);
        PortCulling.SetShowAll(false);
        if (bg != null) Destroy(bg);
    }

    bool InputActive { get { return ui != null && (ui.state == MvUi.State.Playing || ui.state == MvUi.State.Paused); } }

    // ---------------------------------------------------------------- frame
    void Update()
    {
        RestoreGame();
        if (InputActive)
        {
            // the session's Follow member / Fixed preset (the mode stays Original), a few frames into play
            if (++activeFrames == 1) hintAt = Time.unscaledTime + 2f;   // the hint after the start fade-in (MvUi.Begin, 2 s)
            if (!restored && activeFrames >= 3) { restored = true; Restore(); }
            if (!hintShown && Time.unscaledTime >= hintAt) { hintShown = true; ShowText(Hint); Debug.Log("[CAM] hint: " + Hint + " (t " + Time.unscaledTime.ToString("F1") + ")"); }
            Keys(); Mouse();
        }
        else leftDown = false;
        RunScript();
    }

    void LateUpdate()
    {
        if (mode == Mode.Original) return;
        savedPos = rig.localPosition; savedRot = rig.localRotation; posed = true;
        Compute(Mathf.Min(Time.unscaledDeltaTime, 0.1f));
        PlaceRig();
    }

    // ArcCam.LateUpdate (order -900) poses the camera after LateUpdate above (-1000) saved the game pose and placed the custom
    // one: the scripts after it (eye contact target 21, the arcade eye look, ArcShadow, ...) read the arcade pose under a custom
    // mode, and Front / RestoreGame had the SIFAS timeline pose (audit 12-05 Part 2 #4). The arcade pose becomes the game pose
    // and the custom one goes back on at once.
    public static void GameCameraMoved()
    {
        var c = inst;
        if (c == null || !c.isActiveAndEnabled || c.mode == Mode.Original || !c.posed) return;
        c.savedPos = c.rig.localPosition; c.savedRot = c.rig.localRotation;
        c.PlaceRig();
    }

    void BeforeRender()
    {
        if (mode == Mode.Original || !posed) return;
        PlaceRig();   // LiveEffects may have moved the lens (LiveCameraOffset) after LateUpdate
        if (!fovSet) { savedFov = cam.fieldOfView; fovSet = true; }
        cam.fieldOfView = LensFov;
        if (post != null) { if (!dofSet) { savedDof = post.dofOn; dofSet = true; } post.dofOn = false; }   // DOF focus follows the game's shots
        if (ArcCam.Live == null) rimLimit.Apply(cam, 0, true, null);   // the SIFAS rim is tuned for the SIFAS shots (the arcade camera limits it itself)
        if (PortSplitScreen.Enabled)
        {   // custom modes show the main view only (UpdateMainCameraStatus may have turned it off for a split shot)
            SplitOff(true);
            if (!cam.enabled) cam.enabled = true;
            if (present != null && !present.enabled) present.enabled = true;
        }
    }

    void RestoreGame()
    {
        if (posed) { rig.localPosition = savedPos; rig.localRotation = savedRot; posed = false; }
        if (fovSet) { cam.fieldOfView = savedFov; fovSet = false; }
        if (dofSet) { if (post != null) post.dofOn = savedDof; dofSet = false; }
    }

    void PlaceRig()
    {
        rig.rotation = camRot * Quaternion.Inverse(lens.localRotation);
        rig.position = camPos - rig.rotation * lens.localPosition;
    }

    float Correction { get { return corrector != null && corrector.Correction > 0f ? corrector.Correction : 1f; } }
    float LensFov { get { return Mathf.Clamp(fov / Correction, 1f, 170f); } }

    // ---------------------------------------------------------------- session carry-over
    const string Hint = "C camera · F1 keys";
    // User 12-02: every MV starts in the SIFAS camera (Original, no mirror), whatever camera the last MV used; the user can switch
    // after. Kept: the Follow member and the Fixed preset the session last picked (the modes start from them when picked again).
    void Restore()   // the follow slot / preset are set in Attach; this only logs the start (tests read the line)
    {
        if (mode != Mode.Original) return;   // a TEST -cammode command switched before the restore point
        Debug.Log("[CAM] MV starts in the SIFAS camera (Original, mirror " + (mirror ? "on" : "off") + "); session follow slot " + followSlot + ", fixed preset " + PresetNames[preset] + " (t " + Time.unscaledTime.ToString("F1") + ")");
    }
    void Remember() { sessionSlot = followSlot; sessionPreset = preset; }

    // ---------------------------------------------------------------- seek bar menu (MvSeekBar): the same calls as the keys
    public static bool Ready { get { return inst != null && inst.isActiveAndEnabled && inst.InputActive; } }
    public static Mode CurrentMode { get { return inst != null ? inst.mode : Mode.Original; } }
    // TEST (SkirtDrape -skirtdrapelog: what the camera sees): where the drawn view is taken from (a custom mode places the rig only
    // just before rendering again, so the transform can still hold the timeline shot at LateUpdate); null without a camera
    public static Vector3? ViewPos { get { if (inst == null || inst.cam == null) return null; return inst.mode != Mode.Original && inst.posed ? inst.camPos : inst.cam.transform.position; } }
    public static bool MirrorOn { get { return inst != null && inst.mirror; } }
    public static int FollowSlot { get { return inst != null ? inst.followSlot : -1; } }
    public static int PresetIndex { get { return inst != null ? inst.preset : 0; } }
    public static bool HelpOn { get { return inst != null && inst.help; } }
    public static string ModeName(Mode m) { return ModeNames[(int)m]; }
    public static string[] Presets { get { return PresetNames; } }
    // the slots this song has a member in, with her name (as the Follow HUD shows it)
    public static List<KeyValuePair<int, string>> Members()
    {
        var l = new List<KeyValuePair<int, string>>(); if (inst == null) return l;
        foreach (var k in inst.memberRoots.Keys.Where(inst.InSong).OrderBy(k => k)) l.Add(new KeyValuePair<int, string>(k, inst.MemberName(k)));
        return l;
    }
    public static void MenuMode(Mode m) { if (inst != null) inst.SetMode(m); }                     // C / Shift+C
    public static void MenuFollow(int slot) { if (inst != null) inst.Follow(slot); }              // 1-9, 0, -, =
    public static void MenuPreset(int p)                                                            // [ ]
    {
        if (inst == null) return;
        if (inst.mode != Mode.Fixed) { inst.preset = p; inst.SetMode(Mode.Fixed); } else inst.SetPreset(p);
    }
    public static void MenuMirror() { if (inst != null) inst.ToggleMirror(); }                    // M
    public static void MenuReset() { if (inst != null) inst.ResetView(); }                        // R
    public static void MenuHelp() { if (inst != null) { inst.help = !inst.help; inst.Show(); } }  // F1

    // ---------------------------------------------------------------- modes
    void SetMode(Mode m)
    {
        if (m == mode) { if (m != Mode.Original) Show(); return; }
        var prev = mode;
        mode = m;
        if (m == Mode.Original) { SplitOff(false); Hook(false); PortCulling.SetShowAll(false); rimLimit.Release(); }
        else
        {
            Hook(true);
            PortCulling.SetShowAll(showAll);
            if (prev == Mode.Original) fov = 30f;
            if (m == Mode.Free) EnterFree();
            if (m == Mode.Follow) { if (!InSong(followSlot)) followSlot = memberRoots.Keys.Where(InSong).OrderBy(k => k).FirstOrDefault(); followInit = false; }
            if (m == Mode.Fixed) SetPreset(preset);
        }
        Debug.Log("[CAM] mode " + ModeNames[(int)m] + (m == Mode.Follow ? " slot " + followSlot : "") + (m == Mode.Fixed ? " preset " + PresetNames[preset] : ""));
        Remember(); Show();
    }

    void Hook(bool on)
    {
        if (on == hooked) return;
        hooked = on;
        if (on) Application.onBeforeRender += BeforeRender; else Application.onBeforeRender -= BeforeRender;
    }

    // Free orbit starts where the game camera is, looking at the middle of the members.
    void EnterFree()
    {
        Bounds all; free.target = AllMembers(out all) ? all.center : new Vector3(0f, 1f, 0f);
        free.pan = Vector3.zero;
        var v = lens.position - free.target;
        float d = v.magnitude;
        if (d < 0.5f) { v = Front() * 8f; d = 8f; }
        free.dist = Mathf.Clamp(Mathf.Max(d, GroupFit() * 0.6f), 1f, 80f);   // the game's close-ups would start inside a member
        free.yaw = YawOf(v);
        free.pitch = Mathf.Clamp(Mathf.Asin(Mathf.Clamp(v.y / d, -1f, 1f)) * Mathf.Rad2Deg, -20f, 85f);
        free.zoom = 1f;
    }

    void Follow(int slot)
    {
        if (!memberRoots.ContainsKey(slot)) { ShowText("No member in slot " + slot); return; }
        if (!InSong(slot)) { ShowText("Slot " + slot + " is not in this song"); return; }
        followSlot = slot;
        if (mode != Mode.Follow) SetMode(Mode.Follow);
        else { Debug.Log("[CAM] follow slot " + slot); Remember(); Show(); }
    }

    void SetPreset(int p)
    {
        preset = (p % PresetNames.Length + PresetNames.Length) % PresetNames.Length;
        Bounds all; var front = Front();
        float fit = GroupFit(out all, front);
        float baseYaw = YawOf(front);
        fixd.target = all.center; fixd.pan = Vector3.zero; fixd.zoom = 1f;
        switch (preset)
        {
            case 0: fixd.yaw = baseYaw; fixd.pitch = 6f; fixd.dist = fit; break;
            case 1: fixd.yaw = baseYaw; fixd.pitch = 3f; fixd.dist = fit * 0.5f; fixd.target += Vector3.up * all.extents.y * 0.35f; break;
            case 2: fixd.yaw = baseYaw + 55f; fixd.pitch = 10f; fixd.dist = fit; break;
            case 3: fixd.yaw = baseYaw - 55f; fixd.pitch = 10f; fixd.dist = fit; break;
            default: fixd.yaw = baseYaw; fixd.pitch = 60f; fixd.dist = fit * 1.1f; break;
        }
        fixd.dist = Mathf.Max(fixd.dist, 1.5f);
        if (mode == Mode.Fixed) { Debug.Log("[CAM] fixed preset " + PresetNames[preset]); Remember(); Show(); }
    }

    float GroupFit() { Bounds all; return GroupFit(out all, Front()); }
    // distance from which the whole formation fits seen from `front`: vertical extent and spread across the view, 20 % margin
    float GroupFit(out Bounds all, Vector3 front)
    {
        if (!AllMembers(out all)) all = new Bounds(new Vector3(0f, 1f, 0f), new Vector3(4f, 2f, 2f));
        float vf = LensFov * 0.5f * Mathf.Deg2Rad, hf = Mathf.Atan(Mathf.Tan(vf) * Mathf.Max(0.5f, cam.aspect));
        float across = Mathf.Abs(Vector3.Dot(all.extents, new Vector3(Mathf.Abs(front.z), 0f, Mathf.Abs(front.x))));
        float depth = Mathf.Abs(Vector3.Dot(all.extents, new Vector3(Mathf.Abs(front.x), 0f, Mathf.Abs(front.z))));
        return Mathf.Max(all.extents.y * 1.2f / Mathf.Tan(vf), Mathf.Max(across, 0.5f) * 1.2f / Mathf.Tan(hf)) + depth;
    }

    void ResetView()
    {
        if (mode == Mode.Free) EnterFree();
        else if (mode == Mode.Follow) { follow.yaw = follow.pitch = 0f; follow.pan = Vector3.zero; follow.zoom = 1f; }
        else if (mode == Mode.Fixed) SetPreset(preset);
        else return;
        fov = 30f;
        Debug.Log("[CAM] reset view"); Show();
    }

    void ToggleMirror()
    {
        mirror = !mirror;
        HookMirror(mirror);
        Debug.Log("[CAM] mirror " + (mirror ? "on" : "off")); Remember(); Show();
    }

    void ToggleShowAll()
    {
        showAll = !showAll;
        if (mode != Mode.Original) PortCulling.SetShowAll(showAll);
        Debug.Log("[CAM] members in custom modes: " + (showAll ? "all" : "game shot culling")); Show();
    }

    void ToggleHide(int slot)
    {
        if (memberRoots.ContainsKey(slot) && !InSong(slot)) { ShowText("Slot " + slot + " is not in this song"); return; }
        bool h = !PortCulling.IsUserHidden(slot);
        if (!PortCulling.SetUserHidden(slot, h)) { ShowText("No member in slot " + slot); return; }
        Debug.Log("[CAM] member " + slot + (h ? " hidden" : " shown")); Show();
    }

    // ---------------------------------------------------------------- per-frame pose
    void Compute(float dt)
    {
        Orbit o; Vector3 target; float dist, yaw;
        if (mode == Mode.Follow)
        {
            o = follow;
            Vector3 aim; float need;
            if (!FrameMember(followSlot, out aim, out need)) { aim = followPos; need = followDist > 0f ? followDist : 4f; }
            aim += o.pan;
            if (!followInit) { followPos = aim; followDist = need; followInit = true; }
            followPos = Vector3.Lerp(followPos, aim, 1f - Mathf.Exp(-6f * dt));
            followDist = Mathf.Lerp(followDist, need, 1f - Mathf.Exp(-3f * dt));
            target = followPos; dist = followDist * o.zoom; yaw = YawOf(Front()) + o.yaw;
        }
        else
        {
            o = mode == Mode.Free ? free : fixd;
            target = o.target + o.pan; dist = o.dist * o.zoom; yaw = o.yaw;
        }
        camRot = Quaternion.Euler(o.pitch, yaw, 0f);
        camPos = target + camRot * Vector3.back * dist;
    }

    // Smart distance: the member's skinned bounds fill ~80 % of the view height (and fit its width); aim at the body centre.
    bool FrameMember(int slot, out Vector3 aim, out float need)
    {
        aim = Vector3.zero; need = 4f;
        Bounds b;
        if (!MemberBounds(slot, out b)) return false;
        aim = b.center;
        float vf = LensFov * 0.5f * Mathf.Deg2Rad, hf = Mathf.Atan(Mathf.Tan(vf) * Mathf.Max(0.5f, cam.aspect));
        float h = Mathf.Max(b.extents.y, 0.4f), w = Mathf.Max(Mathf.Max(b.extents.x, b.extents.z), 0.25f);
        need = Mathf.Max(h * 1.25f / Mathf.Tan(vf), w * 1.25f / Mathf.Tan(hf)) + w;
        return true;
    }

    // a slot the song has a member in: not one hidden as "not in this song" (borrowed stage, ArcDance.HiddenSlots)
    bool InSong(int slot) { Transform r; return memberRoots.TryGetValue(slot, out r) && r != null && !ArcDance.HiddenSlots.Contains(r); }

    bool MemberBounds(int slot, out Bounds b)
    {
        b = default(Bounds);
        Transform root; if (!memberRoots.TryGetValue(slot, out root) || root == null) return false;
        SkinnedMeshRenderer[] rs;
        if (!bodies.TryGetValue(slot, out rs)) { rs = root.GetComponentsInChildren<SkinnedMeshRenderer>(true); bodies[slot] = rs; }
        bool any = false;
        foreach (var r in rs)
        {
            if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
            if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds);
        }
        return any;
    }

    // the whole formation for the group framing: every animated member the user has not hidden. The game's shot culling
    // (LiveMemberCullerTrack) is ignored here: it swaps the visible sub-group every shot, which would make the framing jump.
    bool AllMembers(out Bounds all)
    {
        all = default(Bounds); bool any = false;
        foreach (var slot in memberRoots.Keys)
        {
            if (PortCulling.IsInitiallyCulled(slot) || PortCulling.IsUserHidden(slot) || !InSong(slot)) continue;
            Bounds b; if (!MemberBounds(slot, out b)) continue;
            if (!any) { all = b; any = true; } else all.Encapsulate(b);
        }
        return any;
    }

    // stage front: towards the audience point (LiveCoreStageModel.audiencesPoint, gaze target 22), else towards the game camera
    Vector3 Front()
    {
        Bounds all; var c = AllMembers(out all) ? all.center : Vector3.zero;
        Transform a;
        if (MemberFacial.GazeTargets.TryGetValue(22, out a) && a != null) { var d = a.position - c; d.y = 0f; if (d.sqrMagnitude > 0.01f) return d.normalized; }
        var g = (posed ? rig.parent.TransformPoint(savedPos) : lens.position) - c; g.y = 0f;
        return g.sqrMagnitude > 0.01f ? g.normalized : Vector3.forward;
    }

    // yaw whose orbit offset (Euler(0, yaw, 0) * back) points along dir
    static float YawOf(Vector3 dir) { return Mathf.Atan2(-dir.x, -dir.z) * Mathf.Rad2Deg; }

    // ---------------------------------------------------------------- split screen / mirror
    void SplitOff(bool off)
    {
        // PortSplitScreen only toggles the GameObjects (SetActive), so switching the components keeps its state intact
        if (off == splitOff) return;
        if (off && splitCams.Count == 0)
        {
            var e = GameObject.Find("/EntryPoint/Live/Cameras/SplitScreenEffect");
            if (e != null) { splitCams.AddRange(e.GetComponentsInChildren<Camera>(true)); splitMeshes.AddRange(e.GetComponentsInChildren<MeshRenderer>(true)); }
        }
        splitOff = off;
        foreach (var c in splitCams) if (c != null) c.enabled = !off;
        foreach (var r in splitMeshes) if (r != null) r.enabled = !off;
        if (off) Debug.Log("[CAM] split screen: main view only (" + splitCams.Count + " sub cameras off)");
    }

    void HookMirror(bool on)
    {
        if (on == mirrorHooked) return;
        mirrorHooked = on;
        if (on) { Camera.onPreCull += MirrorPreCull; Camera.onPreRender += MirrorPreRender; Camera.onPostRender += MirrorPostRender; }
        else
        {
            Camera.onPreCull -= MirrorPreCull; Camera.onPreRender -= MirrorPreRender; Camera.onPostRender -= MirrorPostRender;
            GL.invertCulling = false;
            if (cam != null) cam.ResetProjectionMatrix();
            if (PortSplitScreen.Overlay != null) PortSplitScreen.Overlay.ResetProjectionMatrix();
        }
    }
    bool Mirrored(Camera c) { return c != null && (c == cam || c == PortSplitScreen.Overlay); }
    void MirrorPreCull(Camera c)
    {
        if (!Mirrored(c)) return;
        c.ResetProjectionMatrix();
        c.projectionMatrix = c.projectionMatrix * Matrix4x4.Scale(new Vector3(-1f, 1f, 1f));
    }
    void MirrorPreRender(Camera c) { if (Mirrored(c)) GL.invertCulling = true; }
    void MirrorPostRender(Camera c) { if (Mirrored(c)) { GL.invertCulling = false; c.ResetProjectionMatrix(); } }

    // ---------------------------------------------------------------- input
    static readonly KeyCode[] SlotKeys = { KeyCode.Alpha1, KeyCode.Alpha2, KeyCode.Alpha3, KeyCode.Alpha4, KeyCode.Alpha5, KeyCode.Alpha6,
        KeyCode.Alpha7, KeyCode.Alpha8, KeyCode.Alpha9, KeyCode.Alpha0, KeyCode.Minus, KeyCode.Equals };
    static readonly KeyCode[] PadKeys = { KeyCode.Keypad1, KeyCode.Keypad2, KeyCode.Keypad3, KeyCode.Keypad4, KeyCode.Keypad5, KeyCode.Keypad6,
        KeyCode.Keypad7, KeyCode.Keypad8, KeyCode.Keypad9, KeyCode.Keypad0, KeyCode.KeypadMinus, KeyCode.KeypadPlus };

    void Keys()
    {
        bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
        if (Input.GetKeyDown(KeyCode.C)) Cycle(shift ? -1 : 1);
        if (Input.GetKeyDown(KeyCode.M)) ToggleMirror();
        if (Input.GetKeyDown(KeyCode.V)) ToggleShowAll();
        if (Input.GetKeyDown(KeyCode.R)) ResetView();
        if (Input.GetKeyDown(KeyCode.LeftBracket)) StepPreset(-1);
        if (Input.GetKeyDown(KeyCode.RightBracket)) StepPreset(1);
        if (Input.GetKeyDown(KeyCode.F1)) { help = !help; Show(); }
        for (int i = 0; i < SlotKeys.Length; i++)
            if (Input.GetKeyDown(SlotKeys[i]) || Input.GetKeyDown(PadKeys[i])) { if (shift) ToggleHide(i + 1); else Follow(i + 1); }
    }

    void Cycle(int dir) { SetMode((Mode)((((int)mode + dir) % 4 + 4) % 4)); }
    void StepPreset(int d) { if (mode != Mode.Fixed) { SetMode(Mode.Fixed); return; } SetPreset(preset + d); }

    void Mouse()
    {
        bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
        var mp = Input.mousePosition; var d = mp - lastMouse; lastMouse = mp;
        float wheel = Input.mouseScrollDelta.y;
        if (mode == Mode.Original) { leftDown = false; return; }
        if (wheel != 0f && ctrl) { fov = Mathf.Clamp(fov - wheel * 2f, 10f, 90f); ShowText("Field of view " + fov.ToString("F0", CultureInfo.InvariantCulture)); }
        if (mode == Mode.Fixed) { leftDown = false; return; }   // fixed: static view, a click pauses as in the game
        var o = mode == Mode.Free ? free : follow;
        if (wheel != 0f && !ctrl) o.zoom = Mathf.Clamp(o.zoom * Mathf.Pow(0.88f, wheel), mode == Mode.Free ? 0.05f : 0.25f, mode == Mode.Free ? 8f : 5f);
        if (Input.GetMouseButtonDown(0) && !MvSeekBar.HitsMouse) { leftDown = true; dragged = false; downMouse = mp; downTime = Time.unscaledTime; }
        if (leftDown && Input.GetMouseButton(0))
        {
            if (!dragged && (mp - downMouse).magnitude > 6f) dragged = true;
            if (dragged) Rotate(o, d.x * 0.25f, -d.y * 0.2f);
        }
        if (leftDown && Input.GetMouseButtonUp(0))
        {
            leftDown = false;
            // a click without drag = a tap as in MvUi.Update's custom mode (CameraModes is off with -originalui): Playing ->
            // paused, Paused -> resumed (the pause menu opens from Escape or the seek bar's menu button)
            if (!dragged && Time.unscaledTime - downTime < 0.4f && ui != null) { if (ui.state == MvUi.State.Playing) ui.PauseLiveMv(); else ui.ResumeFromPaused(); }
        }
        if (Input.GetMouseButton(1) || Input.GetMouseButton(2)) Pan(o, -d.x, -d.y);
    }

    void Rotate(Orbit o, float dyaw, float dpitch)
    {
        o.yaw = Mathf.Repeat(o.yaw + dyaw + 180f, 360f) - 180f;
        o.pitch = Mathf.Clamp(o.pitch + dpitch, mode == Mode.Follow ? -30f : -20f, 85f);
    }

    void Pan(Orbit o, float dx, float dy)
    {
        float dist = mode == Mode.Follow ? followDist * o.zoom : o.dist * o.zoom;
        float k = dist * 2f * Mathf.Tan(LensFov * 0.5f * Mathf.Deg2Rad) / Mathf.Max(1, Screen.height);   // world units per pixel at the target
        var r = Quaternion.Euler(o.pitch, mode == Mode.Follow ? YawOf(Front()) + o.yaw : o.yaw, 0f);
        o.pan += (r * Vector3.right * dx + r * Vector3.up * dy) * k;
    }

    // ---------------------------------------------------------------- TEST script (-cammode)
    void ParseScript()
    {
        var a = CmdArgs.All;
        int i = Array.IndexOf(a, "-cammode");
        if (i < 0 || i + 1 >= a.Length) return;
        foreach (var part in a[i + 1].Split(';'))
        {
            var p = part.Trim(); int c = p.IndexOf(':'); double t;
            if (p.Length == 0) continue;
            if (c < 0 || !double.TryParse(p.Substring(0, c), NumberStyles.Float, CultureInfo.InvariantCulture, out t)) { Debug.LogWarning("[CAM] bad -cammode entry " + p); continue; }
            script.Add(new KeyValuePair<double, string>(t, p.Substring(c + 1)));
        }
        script.Sort((x, y) => x.Key.CompareTo(y.Key));
        Debug.Log("[CAM] test script: " + script.Count + " commands");
    }

    void RunScript()
    {
        while (scriptAt < script.Count && director != null && director.time >= script[scriptAt].Key)
        {
            var cmd = script[scriptAt++].Value.Split(':');
            Func<int, float> F = k => k < cmd.Length ? float.Parse(cmd[k], CultureInfo.InvariantCulture) : 0f;
            Debug.Log("[CAM] test t=" + director.time.ToString("F2", CultureInfo.InvariantCulture) + " " + string.Join(":", cmd) + " (lens " + lens.position + ")");
            foreach (var slot in memberRoots.Keys.OrderBy(k => k))
            { Bounds b; bool ok = MemberBounds(slot, out b); Debug.Log("[CAM]   member " + slot + " culled=" + PortCulling.IsCulled(slot) + " bounds=" + (ok ? b.ToString() : "-")); }
            try
            {
                switch (cmd[0])
                {
                    case "original": SetMode(Mode.Original); break;
                    case "free": SetMode(Mode.Free); break;
                    case "follow": Follow((int)F(1)); break;
                    case "fixed": if (cmd.Length > 1) preset = (int)F(1); if (mode == Mode.Fixed) SetPreset(preset); else SetMode(Mode.Fixed); break;
                    case "next": Cycle(1); break;
                    case "prev": Cycle(-1); break;
                    case "mirror": ToggleMirror(); break;
                    case "showall": ToggleShowAll(); break;
                    case "hide": ToggleHide((int)F(1)); break;
                    case "orbit": if (mode == Mode.Free || mode == Mode.Follow) { var o = mode == Mode.Free ? free : follow; Rotate(o, F(1), F(2)); if (cmd.Length > 3) o.zoom *= F(3); } break;
                    case "pan": if (mode == Mode.Free || mode == Mode.Follow) Pan(mode == Mode.Free ? free : follow, F(1), F(2)); break;
                    // set:<yaw>:<pitch>:<distance>:<x>:<y>:<z> (free orbit, absolute: yaw / pitch degrees, the target in world
                    // metres; stage comparison views against the SIFAC viewer's free orbit, notes/arcade_stage/tools/capstages.sh)
                    case "set": if (mode == Mode.Free) { free.yaw = F(1); free.pitch = Mathf.Clamp(F(2), -89f, 89f); free.dist = Mathf.Max(0.1f, F(3)); free.zoom = 1f; free.pan = Vector3.zero; free.target = new Vector3(F(4), F(5), F(6)); } break;
                    case "fov": fov = Mathf.Clamp(F(1), 10f, 90f); break;
                    case "reset": ResetView(); break;
                    case "help": help = !help; Show(); break;
                    case "dumpvis": DumpVisible(); break;
                    // nodeoff:<name>: stop drawing every renderer with that exact name (which object is which, by removal)
                    case "nodeoff": foreach (var r in FindObjectsByType<Renderer>(FindObjectsSortMode.None)) if (r.name == cmd[1]) { r.forceRenderingOff = true; Debug.Log("[CAM] nodeoff " + r.name); } break;
                    default: Debug.LogWarning("[CAM] unknown test command " + cmd[0]); break;
                }
            }
            catch (Exception e) { Debug.LogWarning("[CAM] test command failed: " + e.Message); }
        }
    }

    // TEST dumpvis: every renderer drawn last frame (isVisible) inside the main camera's frustum, with its path, layer, shader
    // and screen rect (which object is on screen, by hook instead of by eye)
    void DumpVisible()
    {
        if (cam == null) return;
        var planes = GeometryUtility.CalculateFrustumPlanes(cam); var ci = CultureInfo.InvariantCulture;
        foreach (var r in FindObjectsByType<Renderer>(FindObjectsSortMode.InstanceID))
        {
            if (!r.enabled || r.forceRenderingOff || !r.isVisible || (cam.cullingMask & (1 << r.gameObject.layer)) == 0 || !GeometryUtility.TestPlanesAABB(planes, r.bounds)) continue;
            var path = r.name; for (var p = r.transform.parent; p != null; p = p.parent) path = p.name + "/" + path;
            var b = r.bounds; Vector3 lo = new Vector3(1e9f, 1e9f), hi = new Vector3(-1e9f, -1e9f);
            for (int k = 0; k < 8; k++)
            {
                var s = cam.WorldToScreenPoint(b.center + Vector3.Scale(b.extents, new Vector3((k & 1) * 2 - 1, (k & 2) - 1, (k & 4) / 2 - 1)));
                lo = Vector3.Min(lo, s); hi = Vector3.Max(hi, s);
            }
            var m = r.sharedMaterial;
            Debug.Log(string.Format(ci, "[CAM] vis {0} | layer {1} | {2} | {3} | queue {4} | screen {5:F0},{6:F0}..{7:F0},{8:F0}", path, r.gameObject.layer, r.GetType().Name,
                m != null && m.shader != null ? m.name + " / " + m.shader.name : "-", m != null ? m.renderQueue : 0, lo.x, Screen.height - hi.y, hi.x, Screen.height - lo.y));
        }
    }

    // ---------------------------------------------------------------- HUD (bottom-left, fades after 3 s; F1 keeps the help open)
    void Show() { ShowText(Status()); }
    void ShowText(string s) { hud = s; hudUntil = Time.unscaledTime + 3f; }

    string Status()
    {
        var s = "Camera: " + ModeNames[(int)mode];
        if (mode == Mode.Follow) s += "  -  " + followSlot + " " + MemberName(followSlot);
        if (mode == Mode.Fixed) s += "  -  " + PresetNames[preset];
        if (mirror) s += "   |   Mirror";
        if (mode != Mode.Original && !showAll) s += "   |   Game culling";
        var hidden = memberRoots.Keys.Where(PortCulling.IsUserHidden).OrderBy(k => k).ToArray();
        if (hidden.Length > 0) s += "   |   Hidden: " + string.Join(", ", hidden.Select(k => k.ToString()).ToArray());
        if (!help) s += "   (F1 help)";
        return s;
    }

    string MemberName(int slot)
    {
        int id; if (!memberIds.TryGetValue(slot, out id)) return "";
        if (names == null)
        {
            names = new Dictionary<int, string>();
            try
            {
                var f = Path.Combine(MvApp.UiDataDir, "members.json");
                if (File.Exists(f))
                    foreach (var m in MiniJson.Parse(File.ReadAllText(f)).L("members") ?? new List<object>())
                        names[(int)m.N("member_master_id")] = m.S("name");
            }
            catch (Exception e) { Debug.LogWarning("[CAM] members.json: " + e.Message); }
        }
        string n; return names.TryGetValue(id, out n) && n != null ? n : "member " + id;
    }

    const string HelpText =
        "C / Shift+C   camera mode (Original, Free orbit, Follow member, Fixed)\n" +
        "1-9, 0, -, =   follow member in slot 1-12\n" +
        "Shift + number   hide / show that member      V   all members / game shot culling\n" +
        "[  ]   fixed presets      R   reset view      M   mirror\n" +
        "Left-drag orbit, right/middle-drag pan, wheel zoom, Ctrl+wheel field of view\n" +
        "Click (no drag) pauses      F1   close help";

    void OnGUI()
    {
        if (ui == null || !InputActive) return;
        float a = help ? 1f : Mathf.Clamp01((hudUntil - Time.unscaledTime) / 0.5f);
        if (a <= 0f) return;
        if (style == null)
        {
            if (!fontTried) { fontTried = true; font = Resources.Load<Font>("UiFonts/FOT-SkipStd-B"); }
            style = new GUIStyle(GUI.skin.label) { wordWrap = false, richText = false, alignment = TextAnchor.UpperLeft };
            if (font != null) style.font = font;
            bg = new Texture2D(1, 1); bg.SetPixel(0, 0, new Color(0f, 0f, 0f, 0.55f)); bg.Apply();
        }
        GUI.depth = -5;
        float sc = Mathf.Max(0.6f, Screen.height / 1080f);
        style.fontSize = Mathf.RoundToInt(22 * sc);
        style.normal.textColor = Color.white;
        var text = help ? Status() + "\n\n" + HelpText : hud;
        var size = style.CalcSize(new GUIContent(text));
        float pad = 12f * sc, m = 20f * sc;
        float lift = MvSeekBar.Shown ? 90f * Mathf.Max(1f, Screen.height / 1080f) : 0f;   // above the seek bar and its time label (bottom-left too)
        var box = new Rect(m, Screen.height - m - lift - size.y - pad * 2f, size.x + pad * 2f, size.y + pad * 2f);
        var old = GUI.color; GUI.color = new Color(1f, 1f, 1f, a);
        GUI.DrawTexture(box, bg);
        GUI.Label(new Rect(box.x + pad, box.y + pad, size.x + 2f, size.y), text, style);
        GUI.color = old;
    }
}
