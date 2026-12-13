// CUSTOM (not in the game; off with -originalui): a YouTube-style progress bar for 3D MVs.
//  - Shows at the bottom when the mouse moves (inside or outside the window) and while dragging; fades out over 0.6 s and is
//    gone 5 s after the last move, paused or not; hidden during the start fade-in, the pause menu and the end. Kept faint.
//  - Thin bar (grows on hover) with the played part in red, a round handle on hover, "0:42 / 1:34" above it, and the time
//    under the pointer while hovering.
//  - Press and hold moves only the handle; the MV seeks once on release (MvPlayer.SeekTo, the same path as the arrow keys).
//    A press on the bar does not pause the MV (MvUi asks HitsMouse).
//  - Menu button ("i" in a circle) at the row's right end: pauses and opens the pause menu (MvUi.OpenMenuNow); a tap on
//    the MV itself only pauses / resumes (MvUi.Update).
//  - Buttons left of the time, above the bar: previous / play-pause / next. Previous and next only during a showcase
//    (Showcase.Step, as B / N); play-pause always (pause = MvUi.PauseLiveMv, play = MvUi.ResumeFromPaused, no pause menu).
//    A press on the button row never seeks; seeking needs the pointer on the bar strip itself.
//  - Camera button (review 2026-11-28 change 4), left of the menu button: opens a list above it with the camera modes
//    (CameraModes: Original, Free orbit, Follow member with this song's members, Fixed with its presets), Mirror, Reset view
//    and the key list (F1). Each entry makes the same call as its key. While the list is open the bar stays shown and every
//    press goes to the list (a press outside closes it), so the MV neither pauses nor orbits.
using System.Collections.Generic;
using UnityEngine;

public class MvSeekBar : MonoBehaviour
{
    public static MvSeekBar Current;
    MvPlayer player; MvUi ui;
    float lastMove = -10f, showUntil, readyAt; Vector3 lastMouse; bool dragging; double dragT;
    int trackFrame = -1, hitFrame = -1; bool hitCached;
    Texture2D white, shade, dot, tri, ring; GUIStyle label, tip; Font font;

    const float HideAfter = 5f, Margin = 24f, Zone = 68f;   // Zone: the button row's top (62 px) plus ButtonAt's 4 px pad
    const float FadeIn = 2f;   // MvUi.Begin: StartFade(1, 2 s), the start fade-in (Attach runs in the same frame)
    static readonly Color Red = new Color(1f, 0f, 0.2f, 0.85f), Track = new Color(1f, 1f, 1f, 0.2f);
    const float FadeOut = 0.6f;   // the bar fades over its last 0.6 s instead of vanishing
    float fade = 1f;
    Color A(Color x) { x.a *= fade; return x; }

    public static void Attach(GameObject host, MvPlayer player, MvUi ui)
    {
        if (MvSettings.OriginalUi || player == null) return;
        var b = host.AddComponent<MvSeekBar>(); b.player = player; b.ui = ui; Current = b;
        b.lastMouse = Input.mousePosition; b.readyAt = Time.unscaledTime + FadeIn;   // the pointer's start position is not a move
    }

    void OnDestroy()
    {
        if (Current == this) Current = null;
        foreach (var t in new[] { white, shade, dot, tri, ring }) if (t != null) Destroy(t);
    }

    bool Allowed { get { return ui != null && (ui.state == MvUi.State.Playing || ui.state == MvUi.State.Paused) && player.Duration > 0 && Time.unscaledTime >= readyAt; } }
    bool Visible { get { return Allowed && (camOpen || dragging || Time.unscaledTime - lastMove < HideAfter || Time.unscaledTime < showUntil); } }
    public static bool Shown { get { return Current != null && Current.Visible; } }   // CameraModes lifts its HUD above the bar

    // mouse movement, once per frame whichever script asks first
    void TrackMouse()
    {
        if (trackFrame == Time.frameCount) return;
        trackFrame = Time.frameCount;
        var m = Input.mousePosition;
        if ((m - lastMouse).sqrMagnitude > 0.5f) { lastMove = Time.unscaledTime; lastMouse = m; }
    }

    // pointer in the bar's zone (bottom of the screen) while the bar is shown: MvUi must not pause on this press, CameraModes
    // must not start an orbit drag. Decided once per frame from the state at the first ask, so every reader agrees even when
    // MvUi's own Update has already paused (which would otherwise show the bar and turn the same press into a seek too).
    public static bool HitsMouse { get { return Current != null && Current.Hit(); } }
    bool Hit()
    {
        if (hitFrame != Time.frameCount)
        {
            hitFrame = Time.frameCount; TrackMouse();
            var m = Input.mousePosition;
            hitCached = Visible && (camOpen || (m.y < Zone * Scale && m.y >= 0));   // the open camera list takes every press
        }
        return hitCached;
    }

    float Scale { get { return Mathf.Max(1f, Screen.height / 1080f); } }
    Rect BarRect { get { float s = Scale; return new Rect(Margin * s, Screen.height - 22f * s, Screen.width - 2f * Margin * s, 3f * s); } }

    double TimeAt(float x)
    {
        var r = BarRect; return Mathf.Clamp01((x - r.x) / r.width) * player.Duration;
    }

    // the button row (GUI coordinates, y down): previous / play-pause / next, then the time label
    const float Btn = 30f;
    bool ShowSkip { get { return Showcase.Active; } }
    Rect ButtonRect(int i) { float s = Scale; var r = BarRect; return new Rect(r.x + i * (Btn + 8f) * s, r.y - 40f * s, Btn * s, Btn * s); }
    int ButtonCount { get { return ShowSkip ? 3 : 1; } }
    // the pause-menu button at the row's right end
    const int MenuButton = 10;
    Rect MenuRect { get { float s = Scale; var r = BarRect; return new Rect(r.xMax - Btn * s, r.y - 40f * s, Btn * s, Btn * s); } }
    // the camera button, left of the menu button (only while CameraModes runs: 3D MVs, not with -originalui)
    const int CamButton = 11;
    bool ShowCam { get { return CameraModes.Ready; } }
    Rect CamRect { get { float s = Scale; var r = MenuRect; r.x -= (Btn + 12f) * s; return r; } }
    int ButtonAt(Vector2 gui)
    {
        for (int i = 0; i < ButtonCount; i++) { var b = ButtonRect(i); b.xMin -= 4f; b.xMax += 4f; b.yMin -= 4f; b.yMax += 4f; if (b.Contains(gui)) return i; }
        var mr = MenuRect; mr.xMin -= 4f; mr.xMax += 4f; mr.yMin -= 4f; mr.yMax += 4f; if (mr.Contains(gui)) return MenuButton;
        if (ShowCam) { var cr = CamRect; cr.xMin -= 4f; cr.xMax += 4f; cr.yMin -= 4f; cr.yMax += 4f; if (cr.Contains(gui)) return CamButton; }
        return -1;
    }

    // ---- the camera list: one entry per CameraModes call, the key that does the same on the right
    bool camOpen;
    class Entry { public string text, key; public bool on; public int indent; public System.Action act; }
    static string SlotKey(int slot) { return slot >= 1 && slot <= 9 ? slot.ToString() : slot == 10 ? "0" : slot == 11 ? "-" : slot == 12 ? "=" : ""; }
    List<Entry> Entries()
    {
        var l = new List<Entry>(); var cur = CameraModes.CurrentMode;
        foreach (CameraModes.Mode md in System.Enum.GetValues(typeof(CameraModes.Mode)))
        {
            var mm = md;
            l.Add(new Entry { text = CameraModes.ModeName(mm), key = "", on = cur == mm, act = () => CameraModes.MenuMode(mm) });
            if (mm == CameraModes.Mode.Follow && cur == mm)
                foreach (var kv in CameraModes.Members()) { int slot = kv.Key; l.Add(new Entry { text = slot + "  " + kv.Value, key = SlotKey(slot), on = CameraModes.FollowSlot == slot, indent = 1, act = () => CameraModes.MenuFollow(slot) }); }
            if (mm == CameraModes.Mode.Fixed && cur == mm)
                for (int i = 0; i < CameraModes.Presets.Length; i++) { int k = i; l.Add(new Entry { text = CameraModes.Presets[k], key = k == 0 ? "[ ]" : "", on = CameraModes.PresetIndex == k, indent = 1, act = () => CameraModes.MenuPreset(k) }); }
        }
        l.Add(new Entry { text = "Mirror", key = "M", on = CameraModes.MirrorOn, act = CameraModes.MenuMirror });
        if (cur != CameraModes.Mode.Original) l.Add(new Entry { text = "Reset view", key = "R", act = CameraModes.MenuReset });
        l.Add(new Entry { text = "All camera keys", key = "F1", on = CameraModes.HelpOn, act = CameraModes.MenuHelp });
        return l;
    }
    const float RowH = 34f, ListW = 320f, ListPad = 8f;
    Rect ListRect(int rows) { float s = Scale; var c = CamRect; float w = ListW * s, h = rows * RowH * s + 2f * ListPad * s; return new Rect(Mathf.Max(Margin * s, c.xMax - w), c.y - 10f * s - h, w, h); }
    Rect RowRect(Rect list, int i) { float s = Scale; return new Rect(list.x, list.y + ListPad * s + i * RowH * s, list.width, RowH * s); }
    int RowAt(Vector2 gui, int rows) { var lr = ListRect(rows); for (int i = 0; i < rows; i++) if (RowRect(lr, i).Contains(gui)) return i; return -1; }

    void Press(int i)
    {
        if (i == CamButton) { camOpen = !camOpen; Debug.Log("[UI] camera list " + (camOpen ? "open" : "closed")); return; }
        if (i == MenuButton) { ui.OpenMenuNow(); return; }
        int kind = ShowSkip ? i : 1;   // 0 previous, 1 play-pause, 2 next
        if (kind == 1) { if (ui.state == MvUi.State.Paused) ui.ResumeFromPaused(); else ui.PauseLiveMv(); return; }
        if (!Showcase.Active) return;
        ui.state = MvUi.State.Finalizing; Showcase.Step(kind == 0 ? -1 : 1);
    }

    void Update()
    {
        var m = Input.mousePosition;
        TrackMouse();
        if (!Allowed) { dragging = false; camOpen = false; return; }
        if (camOpen && !ShowCam) camOpen = false;
        float guiX = m.x;
        if (Input.GetMouseButtonDown(0) && HitsMouse)
        {
            var gui = new Vector2(m.x, Screen.height - m.y);
            int bi = ButtonAt(gui);
            if (camOpen)
            {
                // a press on an entry runs it (the list stays open: Follow / Fixed show their members / presets); any other
                // press closes the list, and a press on another seek-bar button also runs that button
                lastMove = Time.unscaledTime;
                var es = Entries(); int ri = RowAt(gui, es.Count);
                if (ri >= 0) { Debug.Log("[UI] camera list: " + es[ri].text); es[ri].act(); return; }
                camOpen = false;
                if (bi >= 0 && bi != CamButton) Press(bi);
                return;
            }
            if (bi >= 0) { Press(bi); return; }
            if (gui.y >= BarRect.y - 12f * Scale) { dragging = true; dragT = TimeAt(guiX); }
        }
        if (dragging)
        {
            // press and hold only moves the bar's handle (OnGUI draws dragT); the MV seeks once, on release
            lastMove = Time.unscaledTime;
            dragT = TimeAt(guiX);
            if (Input.GetMouseButtonUp(0) || !Input.GetMouseButton(0)) { dragging = false; player.SeekTo(dragT); }
        }
    }

    static string Fmt(double s) { int t = Mathf.Max(0, (int)s); return (t / 60) + ":" + (t % 60).ToString("00"); }

    void Init()
    {
        if (white != null) return;
        white = new Texture2D(1, 1); white.SetPixel(0, 0, Color.white); white.Apply();
        shade = new Texture2D(1, 64); for (int y = 0; y < 64; y++) shade.SetPixel(0, y, new Color(0, 0, 0, 0.35f * (1f - y / 63f) * (1f - y / 63f))); shade.Apply();
        shade.wrapMode = TextureWrapMode.Clamp;
        const int D = 32; dot = new Texture2D(D, D);
        for (int y = 0; y < D; y++) for (int x = 0; x < D; x++) { float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(D / 2f, D / 2f)); dot.SetPixel(x, y, new Color(1, 1, 1, Mathf.Clamp01(D / 2f - d))); }
        dot.Apply();
        // right-pointing triangle (play / skip icons), anti-aliased edges
        const int T = 64; tri = new Texture2D(T, T);
        for (int y = 0; y < T; y++) for (int x = 0; x < T; x++)
        {
            float u = (x + 0.5f) / T, v = (y + 0.5f) / T, half = 0.5f * (1f - u);   // apex at the right middle
            tri.SetPixel(x, y, new Color(1, 1, 1, Mathf.Clamp01((half - Mathf.Abs(v - 0.5f)) * T)));
        }
        tri.Apply();
        // ring (the menu button's "i" circle), anti-aliased, line width ~1/12 of the size
        const int RG = 64; ring = new Texture2D(RG, RG);
        for (int y = 0; y < RG; y++) for (int x = 0; x < RG; x++)
        {
            float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(RG / 2f, RG / 2f));
            ring.SetPixel(x, y, new Color(1, 1, 1, Mathf.Clamp01(RG / 24f - Mathf.Abs(d - (RG / 2f - RG / 24f - 1f)))));
        }
        ring.Apply();
        font =UiBuilder.GetFont("FOT-SkipStd-B");
        label = new GUIStyle { fontSize = 18, alignment = TextAnchor.MiddleLeft }; label.normal.textColor = Color.white; if (font != null) label.font = font;
        tip = new GUIStyle(label) { alignment = TextAnchor.MiddleCenter };
    }

    void OnGUI()
    {
        if (!Visible) return;
        Init();
        GUI.depth = -1;
        float s = Scale; int fs = Mathf.RoundToInt(18 * s); label.fontSize = tip.fontSize = fs;
        int W = Screen.width, H = Screen.height;
        fade = dragging || camOpen ? 1f : Mathf.Clamp01(Mathf.Max(HideAfter - (Time.unscaledTime - lastMove), showUntil - Time.unscaledTime) / FadeOut);
        var c = GUI.color;
        GUI.color = A(Color.white); GUI.DrawTexture(new Rect(0, H - 80f * s, W, 80f * s), shade);   // bottom shadow
        // bar hover (grow, handle, time tip) only over the bar strip, not over the button row above it
        var m = Input.mousePosition; bool hover = dragging || (m.y >= 0 && H - m.y >= BarRect.y - 12f * s);
        var r = BarRect;
        if (hover) { r.y -= 1.5f * s; r.height += 3f * s; }
        double t = dragging ? dragT : player.PlayTime, d = player.Duration;
        float k = Mathf.Clamp01((float)(t / d));
        GUI.color = A(Track); GUI.DrawTexture(r, white);
        if (hover && !dragging) { GUI.color = A(new Color(1, 1, 1, 0.35f)); GUI.DrawTexture(new Rect(r.x, r.y, Mathf.Clamp(m.x - r.x, 0, r.width), r.height), white); }
        GUI.color = A(Red); GUI.DrawTexture(new Rect(r.x, r.y, r.width * k, r.height), white);
        if (hover) { float hs = 14f * s; GUI.color = A(new Color(Red.r, Red.g, Red.b)); GUI.DrawTexture(new Rect(r.x + r.width * k - hs / 2, r.y + r.height / 2 - hs / 2, hs, hs), dot); }
        GUI.color = c;
        // previous / play-pause / next
        var gm = new Vector2(m.x, H - m.y); int hb = ButtonAt(gm);
        for (int i = 0; i < ButtonCount; i++)
        {
            var b = ButtonRect(i); int kind = ShowSkip ? i : 1;
            GUI.color = A(new Color(1, 1, 1, hb == i ? 1f : 0.7f));
            float u = b.width / 6f;
            if (kind == 1 && ui.state != MvUi.State.Paused) { GUI.DrawTexture(new Rect(b.x + u, b.y + u, u * 1.4f, b.height - 2 * u), white); GUI.DrawTexture(new Rect(b.xMax - u * 2.4f, b.y + u, u * 1.4f, b.height - 2 * u), white); }
            else if (kind == 1) GUI.DrawTexture(new Rect(b.x + u * 1.3f, b.y + u, b.width - 2 * u, b.height - 2 * u), tri);
            else
            {
                var tr2 = new Rect(b.x + u, b.y + u * 1.2f, b.width - 3 * u, b.height - 2.4f * u);
                if (kind == 0) { GUI.DrawTexture(new Rect(b.x + u, tr2.y, u * 0.8f, tr2.height), white); GUI.DrawTextureWithTexCoords(new Rect(b.x + u * 1.8f, tr2.y, tr2.width, tr2.height), tri, new Rect(1, 0, -1, 1)); }
                else { GUI.DrawTexture(new Rect(b.x + u * 0.6f, tr2.y, tr2.width, tr2.height), tri); GUI.DrawTexture(new Rect(b.x + u * 0.6f + tr2.width, tr2.y, u * 0.8f, tr2.height), white); }
            }
        }
        {   // the pause-menu button: an "i" in a circle
            var mb = MenuRect; float u = mb.width / 12f;
            GUI.color = A(new Color(1, 1, 1, hb == MenuButton ? 1f : 0.7f));
            GUI.DrawTexture(mb, ring);
            GUI.DrawTexture(new Rect(mb.center.x - u, mb.y + u * 3f, u * 2f, u * 2f), dot);
            GUI.DrawTexture(new Rect(mb.center.x - u * 0.9f, mb.y + u * 5.6f, u * 1.8f, u * 3.6f), white);
        }
        if (ShowCam)
        {   // the camera button: a camera body with its top bump and a dark lens; lit while its list is open
            var cb = CamRect; float u = cb.width / 12f;
            GUI.color = A(new Color(1, 1, 1, hb == CamButton || camOpen ? 1f : 0.7f));
            GUI.DrawTexture(new Rect(cb.x + u * 1f, cb.y + u * 3.4f, u * 10f, u * 7f), white);
            GUI.DrawTexture(new Rect(cb.x + u * 3.5f, cb.y + u * 1.8f, u * 3.6f, u * 1.8f), white);
            GUI.color = A(new Color(0, 0, 0, 0.8f));
            GUI.DrawTexture(new Rect(cb.center.x - u * 2.3f, cb.y + u * 4.6f, u * 4.6f, u * 4.6f), dot);
        }
        GUI.color = A(new Color(1, 1, 1, 0.85f));
        float lx =ButtonRect(ButtonCount - 1).xMax + 12f * s;
        GUI.Label(new Rect(lx, r.y - 40f * s, 400f * s, Btn * s), Fmt(t) + " / " + Fmt(d) + (Showcase.Active ? "    Showcase " + Showcase.Status : ""), label);
        if (hover)
        {
            double ht = dragging ? dragT : TimeAt(m.x);
            float tx = Mathf.Clamp(dragging ? r.x + r.width * k : m.x, r.x + 30f * s, r.xMax - 30f * s);
            var tr = new Rect(tx - 34f * s, r.y - 40f * s, 68f * s, 26f * s);
            GUI.color = A(new Color(0, 0, 0, 0.5f)); GUI.DrawTexture(tr, white); GUI.color = A(Color.white);
            GUI.Label(tr, Fmt(ht), tip);
        }
        if (camOpen && ShowCam) DrawList(gm);
        GUI.color = c;
    }

    // the camera list above the camera button: the chosen mode / member / preset and Mirror on get a red dot
    void DrawList(Vector2 gm)
    {
        float s = Scale; var es = Entries(); var lr = ListRect(es.Count);
        if (keyStyle == null) { keyStyle = new GUIStyle(label) { alignment = TextAnchor.MiddleRight }; }
        keyStyle.fontSize = label.fontSize;
        GUI.color = new Color(0, 0, 0, 0.78f); GUI.DrawTexture(lr, white);
        int hr = RowAt(gm, es.Count);
        for (int i = 0; i < es.Count; i++)
        {
            var rr = RowRect(lr, i); var e = es[i];
            if (i == hr) { GUI.color = new Color(1, 1, 1, 0.14f); GUI.DrawTexture(rr, white); }
            float x = rr.x + (16f + e.indent * 22f) * s;
            if (e.on) { float d = 10f * s; GUI.color = new Color(Red.r, Red.g, Red.b, 1f); GUI.DrawTexture(new Rect(x, rr.center.y - d / 2f, d, d), dot); }
            GUI.color = new Color(1, 1, 1, e.on ? 1f : 0.85f);
            GUI.Label(new Rect(x + 20f * s, rr.y, rr.xMax - x - 80f * s, rr.height), e.text, label);
            if (!string.IsNullOrEmpty(e.key)) { GUI.color = new Color(1, 1, 1, 0.5f); GUI.Label(new Rect(rr.xMax - 70f * s, rr.y, 56f * s, rr.height), e.key, keyStyle); }
        }
    }
    GUIStyle keyStyle;

    // TEST (UiTest cammenu:<0|1>): open / close the camera list (the bar stays shown while it is open)
    public static void TestCamMenu(bool open) { if (Current != null) { Current.camOpen = open; Current.lastMove = Time.unscaledTime; } }

    // TEST (UiTest seekbar:<sec>): keep the bar shown for a screenshot
    public static void TestShow(float sec) { if (Current != null) Current.showUntil = Time.unscaledTime + sec; }
}
