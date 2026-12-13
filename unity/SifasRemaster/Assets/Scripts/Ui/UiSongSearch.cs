// CUSTOM (not in the game; hidden with -originalui): song search box in the song-select top bar, left of the Settings button.
// Typing narrows the filtered/sorted list (UiSongFilter.Apply) to songs whose name or pronunciation contains the text
// (case-insensitive, ignoring spaces and punctuation). The list refreshes 0.35 s after the last key, or at once on Enter;
// Escape clears the box. The text is not saved.
using System;
using System.Linq;
using System.Text;
using UnityEngine;
using UnityEngine.UI;

public class UiSongSearch : MonoBehaviour
{
    public static UiSongSearch Current;
    // also true on the frame Escape cleared the box, so the song select does not treat that Escape as Back. The InputField
    // itself also handles Escape (cancel + deactivate) in the EventSystem's update, which may run before this and before the
    // song select: an Escape in the frame after a focused one still belongs to the box.
    public static bool Focused { get { return Current != null && Current.field != null && (Current.field.isFocused || Current.escFrame == Time.frameCount || Current.EscWhileFocused); } }
    int escFrame = -1, focusedFrame = -1;
    bool EscWhileFocused { get { return Input.GetKeyDown(KeyCode.Escape) && (field.isFocused || focusedFrame >= Time.frameCount - 1); } }
    void LateUpdate() { if (field != null && field.isFocused) focusedFrame = Time.frameCount; }
    public string Query { get { return field != null ? field.text : ""; } }

    // onChange: switches the song list to the new query; false = not now (a popup or the deck is up), tried again shortly
    InputField field; Func<bool> onChange; float due = -1f; string applied = "";

    public static UiSongSearch Create(Func<bool> onChange)
    {
        if (MvSettings.OriginalUi) return null;
        var screen = UiBuilder.LoadScreen("GlobalMenu");
        var canvas = UiBuilder.MakeCanvas("MenuSearch", 3, screen != null ? screen.O("canvas") : null, UiCams.Screen);
        var go = new GameObject("SearchField", typeof(RectTransform), typeof(Image), typeof(InputField));
        go.transform.SetParent(canvas.transform, false);
        var rt = (RectTransform)go.transform;
        rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(1, 1);
        rt.anchoredPosition = new Vector2(MvApp.Downloads != null ? -502 : -340, -12); rt.sizeDelta = new Vector2(330, 52);
        var img = go.GetComponent<Image>(); img.sprite = UiBuilder.GetSprite("ui_livepreparation_btn_01"); if (img.sprite == null) img.color = new Color(1, 1, 1, 0.95f);
        var font = UiBuilder.GetFont("FOT-SkipStd-B");
        var text = Label(go.transform, "Text", font, new Color(0.235f, 0.235f, 0.302f));
        var hint = Label(go.transform, "Placeholder", font, new Color(0.235f, 0.235f, 0.302f, 0.45f)); hint.text = "Search songs";
        var f = go.GetComponent<InputField>();
        f.textComponent = text; f.placeholder = hint; f.targetGraphic = img; f.lineType = InputField.LineType.SingleLine;
        f.characterLimit = 40; f.caretColor = text.color; f.customCaretColor = true;
        var cb = f.colors; cb.highlightedColor = Color.white; cb.pressedColor = Color.white; f.colors = cb;
        var s = canvas.gameObject.AddComponent<UiSongSearch>();
        s.field = f; s.onChange = onChange;
        f.onValueChanged.AddListener(_ => s.due = Time.unscaledTime + 0.35f);
        f.onEndEdit.AddListener(_ => { if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)) s.Fire(); });
        Current = s;
        return s;
    }

    static Text Label(Transform parent, string name, Font font, Color color)
    {
        var t = new GameObject(name, typeof(RectTransform)).AddComponent<Text>();
        t.transform.SetParent(parent, false);
        var r = (RectTransform)t.transform; r.anchorMin = Vector2.zero; r.anchorMax = Vector2.one; r.offsetMin = new Vector2(34, 4); r.offsetMax = new Vector2(-30, -4);
        t.font = font; t.fontSize = 22; t.alignment = TextAnchor.MiddleLeft; t.color = color; t.supportRichText = false; t.raycastTarget = false;
        return t;
    }

    void Update()
    {
        if (escFrame != Time.frameCount && EscWhileFocused) { escFrame = Time.frameCount; field.text = ""; field.DeactivateInputField(); Fire(); return; }
        if (due > 0 && Time.unscaledTime >= due) Fire();
    }

    void Fire()
    {
        due = -1f;
        if (Norm(field.text) == Norm(applied)) return;
        if (UiLoading.Busy) { due = Time.unscaledTime + 0.2f; return; }   // a list switch is running: retry when it ends
        var prev = applied; applied = field.text;   // Apply reads it while the list switches
        // the song select could not switch the list (a popup, the deck): the query stays unapplied, so the box and the list
        // never disagree; again in 0.2 s until it can
        if (onChange != null && !onChange()) { applied = prev; due = Time.unscaledTime + 0.2f; return; }
        Debug.Log("[UI] search \"" + applied + "\"");
    }

    void OnDestroy() { if (Current == this) Current = null; }

    // TEST (UiTest search:<text>): set the text and apply at once
    public static void Set(string q) { if (Current == null) return; Current.field.text = q ?? ""; Current.Fire(); }

    // Songs whose name or pronunciation contains the query (normalised: lower case, letters and digits only)
    public static System.Collections.Generic.List<SongSelectUi.Song> Apply(System.Collections.Generic.List<SongSelectUi.Song> cells)
    {
        if (Current == null) return cells;
        var q = Norm(Current.applied);
        if (q.Length == 0) return cells;
        return cells.Where(s => Norm(s.name).Contains(q) || Norm(s.raw.S("pronunciation")).Contains(q)).ToList();
    }

    static string Norm(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s.Normalize(NormalizationForm.FormKC).ToLowerInvariant()) if (char.IsLetterOrDigit(ch)) sb.Append(ch);
        return sb.ToString();
    }
}
