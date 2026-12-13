// CUSTOM (not in the game, user request 2026-11-12): a menu-music mute toggle at the top right of the song select and the
// MV deck screen. It mutes the song-select chorus preview only (MV audio is untouched) and is saved in settings.json
// (MvSettings.MenuMusicMuted). Since 2026-11-28 it is the same control as Settings > Playback > "Song previews" (0 =
// off; on again at the last volume, MvSettings.ToggleMenuMusic). Styled from the song select's own Jump button: Simple image ui_livepreparation_btn_01, label
// FOT-SkipStd-B colour (0.235, 0.235, 0.302). Run with -originalui to hide it (game-exact UI).
using UnityEngine;
using UnityEngine.UI;

public class UiMuteButton : MonoBehaviour
{
    Text label;

    public static UiMuteButton Create()
    {
        if (MvSettings.OriginalUi) return null;
        var screen = UiBuilder.LoadScreen("GlobalMenu");   // same canvas setup as the back button (1334x750 reference)
        var canvas = UiBuilder.MakeCanvas("MenuMute", 3, screen != null ? screen.O("canvas") : null, UiCams.Screen);
        var go = new GameObject("MuteButton", typeof(RectTransform), typeof(Image), typeof(Button));
        go.transform.SetParent(canvas.transform, false);
        var rt = (RectTransform)go.transform;
        rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(1, 1); rt.anchoredPosition = new Vector2(-16, -12); rt.sizeDelta = new Vector2(150, 52);
        var img = go.GetComponent<Image>(); img.sprite = UiBuilder.GetSprite("ui_livepreparation_btn_01"); if (img.sprite == null) img.color = new Color(1, 1, 1, 0.95f);
        var b = UiBuilder.NoTint(go.GetComponent<Button>()); b.targetGraphic = img;
        var t = new GameObject("Label", typeof(RectTransform)).AddComponent<Text>();
        t.transform.SetParent(go.transform, false);
        var trt = (RectTransform)t.transform; trt.anchorMin = Vector2.zero; trt.anchorMax = Vector2.one; trt.sizeDelta = Vector2.zero;
        t.font = UiBuilder.GetFont("FOT-SkipStd-B"); t.fontSize = 20; t.alignment = TextAnchor.MiddleCenter; t.raycastTarget = false;
        t.color = new Color(0.235f, 0.235f, 0.302f);
        var me = canvas.gameObject.AddComponent<UiMuteButton>(); me.label = t; me.Refresh();
        b.onClick.AddListener(() => { MvSettings.ToggleMenuMusic(); me.Refresh(); var s = FindFirstObjectByType<SongSelectUi>(); if (s != null) s.ApplyMenuVolume(); Debug.Log("[UI] menu music " + (MvSettings.MenuMusicOff ? "muted" : "on, " + MvSettings.MenuPreviewStep * 10)); });
        return me;
    }

    void Refresh() { label.text = MvSettings.MenuMusicOff ? "Music: Off" : "Music: On"; }
}
