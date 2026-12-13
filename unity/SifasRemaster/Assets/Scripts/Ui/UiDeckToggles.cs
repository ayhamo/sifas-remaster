// CUSTOM (not in the game, user request 2026-11-21): two on/off buttons at the top right of the MV deck screen, left of the
// menu-music button, so the arcade dance and the arcade camera can be switched right before Play. They set the same saved
// settings as Settings > Look > Style = Custom (MvSettings.ArcadeDance / ArcadeCamera; a switch that leaves the preset's
// values makes Style read as Custom, MvSettings.Style). Styled like UiMuteButton. Children of the deck
// screen's canvas, so they go with it. Hidden with -originalui (game-exact UI).
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;

public static class UiDeckToggles
{
    // Only where the switches change what plays: a song with arcade data that has its own SIFAS 3D MV. An arcade-only song
    // (borrowed stage) always plays the arcade dance and camera (ArcDance.Borrowed), a video MV has no 3D, and a song without
    // arcade data has nothing to switch on.
    public static bool Meaningful(SongSelectUi.Song song, bool movie) { return song != null && song.HasArcade && !song.arcadeOnly && !movie; }

    // the labels on screen, refreshed when Settings > Look (Style or its Custom rows) changes the same settings (UiSettingsPopup)
    static readonly List<KeyValuePair<Text, System.Action>> labels = new List<KeyValuePair<Text, System.Action>>();
    public static void RefreshAll()
    {
        labels.RemoveAll(kv => kv.Key == null);
        foreach (var kv in labels) kv.Value();
    }

    // arcStage: the arcade stage the deck plays (a saved pick, or an arcade-only song's default, MvDeckUi.ArcDefault); null:
    // the saved pick only
    public static void Create(Transform deckCanvas, SongSelectUi.Song song, bool movie, System.Func<string> arcStage = null)
    {
        labels.RemoveAll(kv => kv.Key == null);   // the labels of deck screens closed since (one set per visit otherwise)
        if (MvSettings.OriginalUi || deckCanvas == null || !Meaningful(song, movie)) return;
        // an arcade stage picked for this song (Custom Stage, DESIGN.md section 7) plays the arcade dance and camera whatever the
        // settings (ArcStageModel.SifasOn): the buttons say "Stage" (on by the stage) and leave the settings alone while it is picked
        int live = song.liveId;
        System.Func<bool> forced = () => { var s = arcStage != null ? arcStage() : MvSettings.ArcStage(live); return s != null && ArcStageModel.Playable(s); };
        // right to left: the Music button (UiMuteButton) is 150 wide at -16
        Make(deckCanvas, "ArcadeCameraToggle", -178f, "Arcade camera", () => MvSettings.ArcadeCamera, v => MvSettings.ArcadeCamera = v, forced);
        Make(deckCanvas, "ArcadeDanceToggle", -178f - 262f, "Arcade dance", () => MvSettings.ArcadeDance, v => MvSettings.ArcadeDance = v, forced);
    }

    static void Make(Transform parent, string name, float x, string what, System.Func<bool> get, System.Action<bool> set, System.Func<bool> forced)
    {
        Text t = null;
        System.Action refresh = () => t.text = what + ": " + (forced() ? "Stage" : get() ? "On" : "Off");
        t = Button(parent, name, x, () =>
        {
            if (forced()) { Debug.Log("[UI] " + what.ToLowerInvariant() + ": on for the arcade stage (setting " + (get() ? "on" : "off") + " kept)"); return; }
            set(!get()); refresh(); Debug.Log("[UI] " + what.ToLowerInvariant() + " " + (get() ? "on" : "off"));
        });
        refresh();
        labels.Add(new KeyValuePair<Text, System.Action>(t, refresh));
    }

    // one 250x52 button at the top right of the deck canvas (x from the right edge); returns its label
    static Text Button(Transform parent, string name, float x, System.Action onClick)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
        go.transform.SetParent(parent, false);
        var rt = (RectTransform)go.transform;
        rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(1, 1); rt.anchoredPosition = new Vector2(x, -12); rt.sizeDelta = new Vector2(250, 52);
        var img = go.GetComponent<Image>(); img.sprite = UiBuilder.GetSprite("ui_livepreparation_btn_01"); if (img.sprite == null) img.color = new Color(1, 1, 1, 0.95f);
        var b = UiBuilder.NoTint(go.GetComponent<Button>()); b.targetGraphic = img;
        var t = new GameObject("Label", typeof(RectTransform)).AddComponent<Text>();
        t.transform.SetParent(go.transform, false);
        var trt = (RectTransform)t.transform; trt.anchorMin = Vector2.zero; trt.anchorMax = Vector2.one; trt.sizeDelta = new Vector2(-64, -8);   // inside the sprite's visible white (its edges are transparent)
        t.font = UiBuilder.GetFont("FOT-SkipStd-B"); t.fontSize = 20; t.alignment = TextAnchor.MiddleCenter; t.raycastTarget = false;
        // the deck canvas scales smaller than the song select's: shrink the label to the button instead of spilling over it
        t.resizeTextForBestFit = true; t.resizeTextMinSize = 10; t.resizeTextMaxSize = 20; t.horizontalOverflow = HorizontalWrapMode.Wrap;
        t.color = new Color(0.235f, 0.235f, 0.302f);
        b.onClick.AddListener(() => onClick());
        return t;
    }
}
