// Custom (roadmap 4.3, not in the game: SIFAS MVs show no lyrics). Subtitle overlay for user-supplied LRC files.
// The player reads <library>/lyrics/<live_id>.lrc, <live_id>.<lang>.lrc and <live_id> <title>.<lang>.lrc
// (format and naming: library/lyrics/README.md).
//  - Up to 2 lines, one per language: MvSettings.LyricsLangs (comma list; "default" = <live_id>.lrc), or -lyricslangs <list>
//    for this run only; "" = all files found in the order default, ja, romaji, en, others A-Z. Languages starting with
//    "test" are only used when listed explicitly.
//  - Standard LRC: [mm:ss.xx] text (several stamps per line), [offset:+/-ms] (+ = lyrics sooner), empty text = clear.
//    Enhanced word stamps <mm:ss.xx> colour the sung words (karaoke fill by word).
//  - Clock: the MV clock given by MvPlayer (director.time, which SyncMusic sets from the audio-synced time; the movie
//    MVs pass the music time), so pause, seeking and resume stay in sync. Fades are computed from that clock.
//  - L toggles (persisted as MvSettings.Lyrics). Hidden under the pause popup (OpenedMenu), kept with "Hide UI" (Paused).
//  - Not created at all with -originalui or when no lyrics file is found (then nothing is drawn).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.UI;

public class Lyrics : MonoBehaviour
{
    class Seg { public double time; public string text; }
    class Line { public double time; public string text; public List<Seg> words; }   // words: enhanced LRC segments or null
    class Track { public string lang; public List<Line> lines = new List<Line>(); }

    const float Fade = 0.15f;                // line fade in/out and toggle fade (s)
    const int MaxSlots = 2;
    const int CanvasOrder = 5;               // over the MV, under the pause popup (UiPopup sort order 10)
    const string SungColor = "#FFA8D8";      // karaoke fill
    static readonly string[] Preferred = { "", "ja", "romaji", "en" };

    public static string LyricsDir { get { var l = MvApp.LibraryDir; return string.IsNullOrEmpty(l) ? "" : Path.Combine(l, "lyrics"); } }

    MvUi ui; Func<double> clock; List<Track> tracks;
    Text[] texts; CanvasGroup[] groups; int[] shownKey; CanvasGroup master; RectTransform box; Canvas canvas;
    Text toast; CanvasGroup toastGroup; float toastTime = -1f;

    // MvPlayer hook: call once the MV has started. Returns null (and adds nothing) when there is no lyrics file.
    public static Lyrics Attach(MvUi ui, Func<double> clock)
    {
        if (ui == null || clock == null || MvSettings.OriginalUi) return null;
        List<Track> loaded;
        try { loaded = Load(ui.liveId); }
        catch (Exception e) { Debug.LogWarning("[LYR] lyrics not loaded: " + e.Message); return null; }
        if (loaded.Count == 0) return null;
        var l = ui.gameObject.AddComponent<Lyrics>();
        l.ui = ui; l.clock = clock; l.tracks = loaded;
        l.Build();
        Debug.Log("[LYR] live " + ui.liveId + ": " + string.Join(", ", loaded.Select(t => (t.lang == "" ? "default" : t.lang) + " (" + t.lines.Count + " lines)").ToArray()) +
                  (MvSettings.Lyrics ? "" : " - turned off (L)"));
        return l;
    }

    // ---------------- files ----------------
    static string Arg(string name)
    {
        var a = CmdArgs.All;
        for (int i = 0; i < a.Length; i++) if (a[i] == name) return i + 1 < a.Length ? a[i + 1] : "";
        return null;
    }

    static int Rank(string lang) { int i = Array.IndexOf(Preferred, lang); return i < 0 ? Preferred.Length : i; }

    static List<Track> Load(int liveId)
    {
        var result = new List<Track>();
        var dir = LyricsDir;
        if (liveId <= 0 || dir == "" || !Directory.Exists(dir)) return result;
        string id = liveId.ToString(CultureInfo.InvariantCulture);
        var found = new Dictionary<string, string>();   // lang -> file
        foreach (var f in Directory.GetFiles(dir, id + "*.lrc"))
        {
            var n = Path.GetFileName(f);
            if (!n.EndsWith(".lrc", StringComparison.OrdinalIgnoreCase)) continue;   // Windows "*.lrc" also matches *.lrcx
            string lang = null;
            if (n.Equals(id + ".lrc", StringComparison.OrdinalIgnoreCase)) lang = "";
            else if (n.StartsWith(id + ".", StringComparison.OrdinalIgnoreCase) && n.Length > id.Length + 5)
                lang = n.Substring(id.Length + 1, n.Length - id.Length - 5).ToLowerInvariant();
            else if (n.StartsWith(id + " ", StringComparison.Ordinal))
            {   // "<id> <title>.<lang>.lrc" (user 2026-12-01: files named with the song title); the language is the part after the
                // title's last dot and must be given (a title can hold dots, "Mermaid festa vol.1", so "<id> <title>.lrc" is not read)
                var stem = n.Substring(0, n.Length - 4);
                int dot = stem.LastIndexOf('.');
                if (dot > id.Length + 1 && dot < stem.Length - 1 && stem.IndexOf(' ', dot) < 0) lang = stem.Substring(dot + 1).ToLowerInvariant();
            }
            if (lang == null) continue;
            if (found.ContainsKey(lang)) { Debug.LogWarning("[LYR] live " + id + ": two files for " + (lang == "" ? "default" : lang) + ", using " + Path.GetFileName(found[lang]) + ", not " + n); continue; }
            found[lang] = f;
        }
        if (found.Count == 0) return result;
        string want = (Arg("-lyricslangs") ?? MvSettings.LyricsLangs ?? "").Trim();
        List<string> order;
        if (want.Length > 0)
            order = want.Split(',').Select(s => s.Trim().ToLowerInvariant()).Where(s => s.Length > 0)
                        .Select(s => s == "default" || s == "-" ? "" : s).Distinct().ToList();
        else
            order = found.Keys.Where(k => !k.StartsWith("test")).OrderBy(Rank).ThenBy(k => k, StringComparer.Ordinal).ToList();
        foreach (var lang in order)
        {
            if (result.Count >= MaxSlots) break;
            string file; if (!found.TryGetValue(lang, out file)) continue;
            var t = Parse(lang, file);
            if (t.lines.Count > 0) result.Add(t);
        }
        return result;
    }

    // ---------------- LRC ----------------
    // [0-9], not \d (which matches any Unicode digit, that the parse then refused); minutes are read as a double, so a huge
    // value cannot overflow: one bad stamp used to throw and drop every lyrics language of the MV (audit 2026-11-28 #30)
    static readonly Regex TimeTag = new Regex(@"^\[([0-9]+):([0-9]{1,2}(?:[.:][0-9]{1,3})?)\]");
    static readonly Regex MetaTag = new Regex(@"^\[([A-Za-z#]+):(.*)\]$");
    static readonly Regex WordTag = new Regex(@"<([0-9]+):([0-9]{1,2}(?:[.:][0-9]{1,3})?)>");

    static double Stamp(string min, string sec)
    {
        return double.Parse(min, NumberStyles.None, CultureInfo.InvariantCulture) * 60.0 + double.Parse(sec.Replace(':', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
    }

    static Track Parse(string lang, string path)
    {
        var tr = new Track { lang = lang };
        double offsetMs = 0; int skipped = 0;
        foreach (var raw in File.ReadAllLines(path, Encoding.UTF8))
        {
            var s = raw.Trim().TrimStart('﻿');
            if (s.Length == 0) continue;
            var stamps = new List<double>(); Match m;
            while ((m = TimeTag.Match(s)).Success) { stamps.Add(Stamp(m.Groups[1].Value, m.Groups[2].Value)); s = s.Substring(m.Length); }
            if (stamps.Count == 0)
            {
                m = MetaTag.Match(s);
                if (!m.Success) { skipped++; continue; }
                double v;
                if (m.Groups[1].Value.Equals("offset", StringComparison.OrdinalIgnoreCase) &&
                    double.TryParse(m.Groups[2].Value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) offsetMs = v;
                continue;   // other tags (ar, ti, al, by, length, ...) are ignored
            }
            foreach (var t in stamps) tr.lines.Add(MakeLine(t, s.Trim()));
        }
        // [offset]: + makes the lyrics appear sooner (applies to the whole file wherever the tag is)
        double off = offsetMs * 0.001;
        foreach (var l in tr.lines) { l.time -= off; if (l.words != null) foreach (var w in l.words) w.time -= off; }
        // stable sort; lines sharing one stamp are shown together
        var sorted = tr.lines.Select((l, i) => new { l, i }).OrderBy(x => x.l.time).ThenBy(x => x.i).Select(x => x.l).ToList();
        tr.lines = new List<Line>();
        foreach (var l in sorted)
        {
            var prev = tr.lines.Count > 0 ? tr.lines[tr.lines.Count - 1] : null;
            if (prev != null && Math.Abs(prev.time - l.time) < 1e-4)
            {
                if (l.text.Length == 0) continue;
                if (prev.text.Length == 0) { tr.lines[tr.lines.Count - 1] = l; continue; }
                if (prev.words != null || l.words != null)
                {
                    var w = prev.words ?? new List<Seg> { new Seg { time = prev.time, text = prev.text } };
                    w.Add(new Seg { time = l.time, text = "\n" });
                    w.AddRange(l.words ?? new List<Seg> { new Seg { time = l.time, text = l.text } });
                    prev.words = w;
                }
                prev.text += "\n" + l.text;
                continue;
            }
            tr.lines.Add(l);
        }
        if (skipped > 0) Debug.Log("[LYR] " + Path.GetFileName(path) + ": ignored " + skipped + " line(s) without a time tag");
        return tr;
    }

    static Line MakeLine(double t, string text)
    {
        var line = new Line { time = t, text = text };
        var ms = WordTag.Matches(text);
        if (ms.Count == 0) return line;
        var segs = new List<Seg>();
        int pos = 0; double segTime = t;
        foreach (Match m in ms)
        {
            if (m.Index > pos) segs.Add(new Seg { time = segTime, text = text.Substring(pos, m.Index - pos) });
            segTime = Stamp(m.Groups[1].Value, m.Groups[2].Value);
            pos = m.Index + m.Length;
        }
        if (pos < text.Length) segs.Add(new Seg { time = segTime, text = text.Substring(pos) });
        if (segs.Count > 0) { segs[0].text = segs[0].text.TrimStart(); segs[segs.Count - 1].text = segs[segs.Count - 1].text.TrimEnd(); }
        segs.RemoveAll(x => x.text.Length == 0);
        line.text = string.Concat(segs.Select(x => x.text).ToArray()).Trim();
        line.words = line.text.Length > 0 && segs.Count > 1 ? segs : null;
        return line;
    }

    // ---------------- display ----------------
    static Font PickFont(IEnumerable<string> texts, int size)
    {
        var chars = new string(string.Concat(texts.ToArray()).Where(c => !char.IsWhiteSpace(c)).Distinct().ToArray());
        var game = Resources.Load<Font>("UiFonts/FOT-SkipStd-B");   // the game's UI font (copied in by build.sh)
        if (game != null)
        {
            game.RequestCharactersInTexture(chars, size);
            CharacterInfo ci; bool all = true;
            foreach (var c in chars) if (!game.GetCharacterInfo(c, out ci, size)) { all = false; break; }
            if (all) return game;
        }
        // characters the game font lacks: Windows' Japanese fonts (Unity falls back along the list per glyph); a new Font each
        // time, destroyed with this component (OnDestroy)
        return Font.CreateDynamicFontFromOSFont(new[] { "Yu Gothic UI", "Meiryo", "MS Gothic", "Arial Unicode MS", "Arial" }, size);
    }

    void Build()
    {
        var go = new GameObject("LyricsCanvas"); go.layer = 5;
        go.transform.SetParent(transform, false);
        canvas = go.AddComponent<Canvas>(); canvas.renderMode = RenderMode.ScreenSpaceOverlay; canvas.sortingOrder = CanvasOrder;
        var sc = go.AddComponent<CanvasScaler>();   // scales with the screen height (1080 reference)
        sc.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize; sc.referenceResolution = new Vector2(1920, 1080);
        sc.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight; sc.matchWidthOrHeight = 1f;

        var bgo = new GameObject("Lines", typeof(RectTransform)); bgo.layer = 5;
        box = (RectTransform)bgo.transform; box.SetParent(go.transform, false);
        box.anchorMin = box.anchorMax = new Vector2(0.5f, 0f); box.pivot = new Vector2(0.5f, 0f);
        master = bgo.AddComponent<CanvasGroup>(); master.alpha = 0f; master.blocksRaycasts = false; master.interactable = false;
        var vl = bgo.AddComponent<VerticalLayoutGroup>();
        vl.childAlignment = TextAnchor.LowerCenter; vl.spacing = 4f;
        vl.childControlWidth = vl.childControlHeight = true; vl.childForceExpandWidth = true; vl.childForceExpandHeight = false;
        bgo.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        int n = tracks.Count;
        texts = new Text[n]; groups = new CanvasGroup[n]; shownKey = new int[n];
        for (int i = 0; i < n; i++)
        {
            int size = i == 0 ? 46 : 38;   // first language larger
            var tgo = new GameObject("Line" + i, typeof(RectTransform)); tgo.layer = 5;
            tgo.transform.SetParent(box, false);
            var t = tgo.AddComponent<Text>();
            t.font = PickFont(tracks[i].lines.Select(x => x.text), size);
            t.fontSize = size; t.alignment = TextAnchor.LowerCenter; t.color = Color.white;
            t.horizontalOverflow = HorizontalWrapMode.Wrap; t.verticalOverflow = VerticalWrapMode.Overflow;
            t.raycastTarget = false; t.supportRichText = false; t.lineSpacing = 0.85f;
            t.text = " ";   // keeps the slot's height so lines don't jump
            var o = tgo.AddComponent<Outline>(); o.effectColor = new Color(0f, 0f, 0f, 0.85f); o.effectDistance = new Vector2(2.5f, -2.5f);
            var sh = tgo.AddComponent<Shadow>(); sh.effectColor = new Color(0f, 0f, 0f, 0.5f); sh.effectDistance = new Vector2(3.5f, -4f);
            groups[i] = tgo.AddComponent<CanvasGroup>(); groups[i].alpha = 0f;
            texts[i] = t; shownKey[i] = int.MinValue;
        }

        var togo = new GameObject("Toast", typeof(RectTransform)); togo.layer = 5;
        var tr = (RectTransform)togo.transform; tr.SetParent(go.transform, false);
        tr.anchorMin = tr.anchorMax = tr.pivot = new Vector2(1f, 1f); tr.sizeDelta = new Vector2(500f, 60f); tr.anchoredPosition = new Vector2(-40f, -32f);
        toast = togo.AddComponent<Text>();
        toast.font = texts[0].font; toast.fontSize = 30; toast.alignment = TextAnchor.UpperRight; toast.color = Color.white; toast.raycastTarget = false;
        var to = togo.AddComponent<Outline>(); to.effectColor = new Color(0f, 0f, 0f, 0.85f); to.effectDistance = new Vector2(2f, -2f);
        toastGroup = togo.AddComponent<CanvasGroup>(); toastGroup.alpha = 0f;
        Layout();
    }

    // bottom centre, inside the safe area and above the "Video Mode Screen Ratio" bars (MvUi.DrawMarginCover draws them over us)
    void Layout()
    {
        int W = Screen.width, H = Screen.height;
        float bottom = Screen.safeArea.yMin, left = Screen.safeArea.xMin, right = W - Screen.safeArea.xMax, width = W;
        if (ui.screenRatio && ui.corrector != null && ui.state != MvUi.State.Initializing)
        {
            float aspect = (float)W / H, corr = Mathf.Clamp(aspect / 1.7777778f, 0.75f, 1f);
            float w = corr * (2.1653333f / aspect) * W / 1.218f, h = w * 0.5625f;
            if (h < H) bottom = Mathf.Max(bottom, (H - h) * 0.5f);
            if (w < W) width = w;
        }
        width = Mathf.Min(width, W - left - right);
        float k = canvas.scaleFactor > 0f ? 1f / canvas.scaleFactor : 1f;
        box.anchoredPosition = new Vector2((left - right) * 0.5f * k, bottom * k + 1080f * 0.055f);
        box.sizeDelta = new Vector2(width * k * 0.88f, box.sizeDelta.y);
    }

    static int LineIndex(List<Line> lines, double t)   // last line with time <= t, -1 before the first
    {
        int lo = 0, hi = lines.Count - 1, r = -1;
        while (lo <= hi) { int mid = (lo + hi) >> 1; if (lines[mid].time <= t) { r = mid; lo = mid + 1; } else hi = mid - 1; }
        return r;
    }

    void ShowToast(string s) { toast.text = s; toastTime = 0f; }

    // L only while the MV shows (playing or paused without the menu): with the pause menu open it belongs to the menu
    void LKey()
    {
        if (ui.state != MvUi.State.Playing && ui.state != MvUi.State.Paused) return;
        MvSettings.Lyrics = !MvSettings.Lyrics;
        ShowToast(MvSettings.Lyrics ? "Lyrics: On" : "Lyrics: Off");
        Debug.Log("[LYR] lyrics " + (MvSettings.Lyrics ? "on" : "off"));
    }
    // TEST (UiTest lkey): what the L key does, on the MV's lyrics (none without a lyrics file)
    public static void TestKey()
    {
        var l = FindAnyObjectByType<Lyrics>();
        if (l == null || l.ui == null) { Debug.Log("[UITEST] lkey: no lyrics on this MV"); return; }
        bool before = MvSettings.Lyrics; l.LKey();
        Debug.Log("[UITEST] lkey: state " + l.ui.state + ", lyrics " + (before ? "on" : "off") + " -> " + (MvSettings.Lyrics ? "on" : "off"));
    }

    void OnDestroy()
    {
        var game = Resources.Load<Font>("UiFonts/FOT-SkipStd-B");
        if (texts != null) foreach (var f in texts.Where(x => x != null).Select(x => x.font).Distinct()) if (f != null && f != game) Destroy(f);
    }

    void Update()
    {
        if (ui == null) return;
        if (Input.GetKeyDown(KeyCode.L)) LKey();
        if (toastTime >= 0f)
        {
            toastTime += Time.unscaledDeltaTime;
            toastGroup.alpha = toastTime < 1.2f ? 1f : Mathf.Clamp01(1f - (toastTime - 1.2f) / 0.3f);
            if (toastTime > 1.5f) toastTime = -1f;
        }
        bool show = MvSettings.Lyrics && (ui.state == MvUi.State.Playing || ui.state == MvUi.State.Paused);
        master.alpha = Mathf.MoveTowards(master.alpha, show ? 1f : 0f, Time.unscaledDeltaTime / Fade);
        if (master.alpha <= 0f) return;
        Layout();
        double now = clock();
        for (int i = 0; i < tracks.Count; i++)
        {
            var lines = tracks[i].lines;
            int k = LineIndex(lines, now);
            if (k < 0 || lines[k].text.Length == 0) { groups[i].alpha = 0f; continue; }   // keeps the old text (and height) invisible
            var line = lines[k];
            double end = k + 1 < lines.Count ? lines[k + 1].time : double.MaxValue;
            double f = Math.Min(Fade, (end - line.time) * 0.5);
            groups[i].alpha = f <= 0 ? 1f : Mathf.Clamp01((float)Math.Min((now - line.time) / f, (end - now) / f));
            int sung = 0;
            if (line.words != null) foreach (var w in line.words) if (now >= w.time) sung++;
            int key = k * 1024 + sung;
            if (key == shownKey[i]) continue;
            shownKey[i] = key;
            texts[i].supportRichText = line.words != null;
            texts[i].text = line.words == null ? line.text : Karaoke(line.words, now);
        }
    }

    // each segment coloured by its own stamp: lines merged under one time stamp (Parse) keep their own word times, so the
    // segments are not in time order and a prefix of "sung" segments coloured the wrong words (audit 2026-11-28 #8). The
    // count of sung segments above still keys the redraw: it changes whenever any segment's state does.
    static string Karaoke(List<Seg> words, double now)
    {
        var sb = new StringBuilder(); bool open = false;
        foreach (var w in words)
        {
            bool s = now >= w.time;
            if (s && !open) { sb.Append("<color=").Append(SungColor).Append('>'); open = true; }
            else if (!s && open) { sb.Append("</color>"); open = false; }
            sb.Append(w.text);
        }
        if (open) sb.Append("</color>");
        return sb.ToString();
    }
}
