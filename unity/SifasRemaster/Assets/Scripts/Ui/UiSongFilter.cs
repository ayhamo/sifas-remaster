// Song-select filter and sort (FilterScene/SorterScene MusicSelect = 2), library/ui_probe/song_filter.md:
//  data       library/ui/data/filters.json (m_filter / m_sorter rows of scene 2, scripts/uidata.py)
//  predicates LiveMusicSelectDM.FilterAndSortLiveMusicCellVOs 0x20A89A0 -> FilteringLiveMusicVOs 0x20A9758 (AND of excluded
//             sets, input order kept) -> SortLiveMusicVOs 0x20A9A1C
//  storage    ASLocalStorage.FilterMusicSelect (Save 0x293925C / Read 0x2938A40), SorterMusicSelect (Save 0x26998A8 /
//             Read 0x2633124), PlayerPrefs FilterMusicSelectShowFilterFirst (m_filter_sorter_setting); enum NAMES as values
//  selection  FilterCategoryController.OnConditionClick 0x2696F8C (rules in 2.7), Reset 0x2693F0C, sorter Reset 0x2699A80
// Offline there is no user model: playlists are empty, no difficulty is cleared, no achievement is complete. The predicates
// run against that empty model exactly as the game would (song_filter.md 6), no special case.
// Group/unit bases: Constant.FilterConditionMemberGroupAndUnitGroupBase (0x278) = 1000 and ...UnitBase (0x27C) = 2000, set by
// Constant.cctor 0x3715930 (@0x37164DC-0x37164F4); FilterDM.IsGroup 0x23015D4 = 1000 < c < 2000, GetGroup 0x2301678 = c % 1000,
// GetUnit 0x2301774 = c % 2000.
// UNTRACED (song_filter.md 7): the ASLocalStorage backend (PlayerPrefs here).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

public class UiSongFilter
{
    public class Cond
    {
        public int condition, data, displayIndex; public bool hasData, isDefault, isAll; public string name, text, image;
        public Color? textColor, outlineColor; public bool selected;
    }
    public class Category
    {
        public int category, buttonType, buttonStyle, columns, selectType; public string name, title; public List<Cond> conds = new List<Cond>();
        public bool Unique { get { return selectType == 2; } }                 // FilterSelectType Normal 1 / Unique 2
        public Cond All { get { return conds.FirstOrDefault(c => c.isAll); } }  // b__19_0
    }
    public class SortCond { public int condition, displayIndex; public string name, text; public bool isDefault, selected; }

    public const int Asc = 1, Desc = 2;                                         // SortOrder
    public List<Category> categories = new List<Category>();
    public List<SortCond> sortConds = new List<SortCond>();
    public int sortOrder, defaultOrder, sorterButtonStyle, sorterColumns;
    public string showFilterFirstKey = "FilterMusicSelectShowFilterFirst";
    // CUSTOM: -uitest runs keep the filter, sorter and tab in their own PlayerPrefs keys (UiTest_*), as the deck does
    // (MvDeckUi.KeyPrefix), so a test never reads or writes the user's stored filter
    public static string KeyPrefix { get { return string.IsNullOrEmpty(UiTest.ArgValue("-uitest")) ? "" : "UiTest_"; } }
    static string FilterKey { get { return KeyPrefix + "FilterMusicSelect"; } }
    static string SorterKey { get { return KeyPrefix + "SorterMusicSelect"; } }
    public static string[] TestKeys { get { return new[] { FilterKey, SorterKey, KeyPrefix + "FilterMusicSelectShowFilterFirst" }; } }

    // ---------------------------------------------------------------- master
    public static UiSongFilter Load()
    {
        var f = new UiSongFilter();
        var path = Path.Combine(MvApp.UiDataDir, "filters.json");
        var j = MiniJson.ParseFile(path) as Dictionary<string, object>;
        if (j == null) { Debug.LogWarning("[UI] filters.json missing"); return f; }
        f.showFilterFirstKey = KeyPrefix + (j.S("storage_key_show_filter_first") ?? f.showFilterFirstKey);
        foreach (var o in j.L("filters") ?? new List<object>())
        {
            var d = o as Dictionary<string, object>; if (d == null) continue;
            var c = new Category { category = (int)d.N("category"), name = d.S("name"), title = d.S("title"), buttonType = (int)d.N("button_type"),
                buttonStyle = (int)d.N("button_style"), columns = (int)d.N("column_constraint"), selectType = (int)d.N("select_type") };
            foreach (var co in d.L("conditions") ?? new List<object>())
            {
                var cd = co as Dictionary<string, object>; if (cd == null) continue;
                c.conds.Add(new Cond { condition = (int)cd.N("condition"), name = cd.S("name"), text = cd.S("text"), image = cd.S("image"),
                    hasData = cd.ContainsKey("data") && cd["data"] != null, data = (int)cd.N("data"), displayIndex = (int)cd.N("display_index"),
                    isDefault = cd.B("is_default"), isAll = cd.B("is_all"), textColor = Col(cd.L("text_color")), outlineColor = Col(cd.L("text_outline_color")) });
            }
            f.categories.Add(c);
        }
        var s = j.O("sorter");
        if (s != null)
        {
            f.defaultOrder = (int)s.N("default_order", Asc); f.sorterButtonStyle = (int)s.N("button_style"); f.sorterColumns = (int)s.N("column_constraint", 1);
            foreach (var o in s.L("conditions") ?? new List<object>())
            {
                var d = o as Dictionary<string, object>; if (d == null) continue;
                f.sortConds.Add(new SortCond { condition = (int)d.N("condition"), name = d.S("name"), text = d.S("text"), displayIndex = (int)d.N("display_index"), isDefault = d.B("is_default") });
            }
        }
        if (!MvSettings.OriginalUi) Customize(f);
        f.Read();
        return f;
    }

    // ---------------------------------------------------------------- CUSTOM (roadmap; -originalui keeps the game's list)
    // Drops Partner (34, PlayList: no playlists offline, any choice but All hides every song), Attribute (2), Song Clear
    // Status (7) and Achievement Reward (8), which mean nothing offline. A stored value of a dropped category is not read
    // (Read walks the categories left) and stays in the stored string (Save merges, as the game does).
    // Adds three radios (same look as "live show type"): "Times Played", fed by MvSettings.PlayCountOf (MVs played to the
    // end); "Arcade dance" (Song.HasArcade or an arcade-only song / SIFAS only); "Downloaded" (Song.AnyDownloaded / not).
    // Adds the sorts Times Played, Song Length and Group after Default and Song Name (SortCustom).
    // Adds "Saint Snow" to Member Group and Unit (12) in the free place after Guilty Kiss (display index 9, the end of the
    // Aqours row of 5): an image cell like the other groups when library/ui/data/filter/12_101.png is there (the arcade's own
    // Saint Snow logo, ef_147 logo_SS, made by notes/arcade_coverage/filter_saintsnow/tools/ss_filter_logo.py), else a text
    // cell like Solo / Other (SIFAS has no Saint Snow logo). Its songs are the arcade songs with Sarah or Leah in the lineup
    // (SaintSnowKind; notes/arcade_coverage/filter_saintsnow/NOTES.md).
    public const int SaintSnowCondition = 101; public const string SaintSnowName = "SaintSnow";
    public const string SaintSnowImage = "filter/12_101.png";
    public const int TimesPlayedCategory = 1001, ArcadeDanceCategory = 1002, DownloadedCategory = 1003;
    static readonly string[][] TimesPlayed = { new[] { "All", "All" }, new[] { "Never", "Not played" }, new[] { "Once", "Played" },
        new[] { "Five", "5+ times" }, new[] { "Ten", "10+ times" } };
    static readonly string[][] ArcadeDance = { new[] { "All", "All" }, new[] { "Arcade", "Arcade dance" }, new[] { "SifasOnly", "SIFAS only" } };
    static readonly string[][] Downloaded = { new[] { "All", "All" }, new[] { "Downloaded", "Downloaded" }, new[] { "NotDownloaded", "Not downloaded" } };
    // sorter conditions 3-5 (stored by name: "Music=PlayCount,Desc"; an unknown stored name falls back to Default in Read)
    static readonly string[][] CustomSorts = { new[] { "PlayCount", "Times Played" }, new[] { "SongLength", "Song Length" }, new[] { "Group", "Group" } };
    static void Customize(UiSongFilter f)
    {
        f.categories.RemoveAll(c => c.category == 34 || c.category == 2 || c.category == 7 || c.category == 8);
        var look = f.categories.FirstOrDefault(c => c.category == 36);
        Radio(f, look, TimesPlayedCategory, "TimesPlayed", "Times Played", TimesPlayed);
        Radio(f, look, ArcadeDanceCategory, "ArcadeDance", "Arcade dance", ArcadeDance);
        Radio(f, look, DownloadedCategory, "Downloaded", "Downloaded", Downloaded);
        int next = f.sortConds.Count == 0 ? 1 : f.sortConds.Max(x => x.condition) + 1, place = f.sortConds.Count == 0 ? 0 : f.sortConds.Max(x => x.displayIndex) + 1;
        foreach (var s in CustomSorts) f.sortConds.Add(new SortCond { condition = next++, name = s[0], text = s[1], displayIndex = place++ });
        var grp = f.categories.FirstOrDefault(c => c.category == 12);
        var solo = grp != null ? grp.conds.FirstOrDefault(x => x.name == "Solo") : null;
        if (grp != null && !grp.conds.Any(x => x.displayIndex == 9))
        {
            var ss = new Cond { condition = SaintSnowCondition, name = SaintSnowName, text = "Saint Snow", displayIndex = 9,
                textColor = solo != null ? solo.textColor : new Color(0.2863f, 0.2863f, 0.2863f, 1f), outlineColor = solo != null ? solo.outlineColor : null };
            // the logo when installed: no text, like the game's logo conditions (text / colours null in filters.json)
            if (File.Exists(Path.Combine(MvApp.UiDataDir, SaintSnowImage))) { ss.image = SaintSnowImage; ss.text = null; ss.textColor = null; ss.outlineColor = null; }
            int at = grp.conds.FindIndex(x => x.displayIndex > 9); if (at < 0) at = grp.conds.Count;   // the popup lays cells out in list order
            grp.conds.Insert(at, ss);
        }
    }
    // CUSTOM: a radio category in the look of "live show type" (36), 3 cells a row, the first one All (default)
    static void Radio(UiSongFilter f, Category look, int id, string name, string title, string[][] conds)
    {
        var c = new Category { category = id, name = name, title = title, selectType = 2,
            buttonType = look != null ? look.buttonType : 3, buttonStyle = look != null ? look.buttonStyle : 6, columns = 3 };
        for (int i = 0; i < conds.Length; i++)
            c.conds.Add(new Cond { condition = i + 1, name = conds[i][0], text = conds[i][1], displayIndex = i, isDefault = i == 0, isAll = i == 0 });
        f.categories.Add(c);
    }
    static int MinPlays(string name) { return name == "Once" ? 1 : name == "Five" ? 5 : name == "Ten" ? 10 : 0; }

    static Color? Col(List<object> l) { return l != null && l.Count == 4 ? new Color((float)(double)l[0], (float)(double)l[1], (float)(double)l[2], (float)(double)l[3]) : (Color?)null; }

    public UiSongFilter Clone()
    {
        var f = (UiSongFilter)MemberwiseClone();
        f.categories = categories.Select(c => { var n = (Category)c.MemberwiseCloneCategory(); return n; }).ToList();
        f.sortConds = sortConds.Select(c => new SortCond { condition = c.condition, displayIndex = c.displayIndex, name = c.name, text = c.text, isDefault = c.isDefault, selected = c.selected }).ToList();
        return f;
    }

    // ---------------------------------------------------------------- storage (4.9)
    void Read()
    {
        // Filter: "Category=Cond,Cond;..." (enum names). Missing category or no valid name -> master defaults (is_default).
        var stored = ParseFilter(Prefs(FilterKey));
        foreach (var c in categories)
        {
            HashSet<string> names; var valid = stored.TryGetValue(c.name, out names) ? c.conds.Where(x => names.Contains(x.name)).ToList() : null;
            bool useStored = valid != null && valid.Count > 0;
            foreach (var x in c.conds) x.selected = useStored ? valid.Contains(x) : x.isDefault;
        }
        // Sorter: "Music=Condition,SortOrder"; parse failure / unknown condition -> is_default + m_sorter.default_order
        string sc = null, so = null;
        var sv = Prefs(SorterKey);
        if (sv != null)
        {
            var eq = sv.Split('='); if (eq.Length == 2 && eq[0] == "Music") { var p = eq[1].Split(','); if (p.Length == 2) { sc = p[0]; so = p[1]; } }
        }
        var hit = sortConds.FirstOrDefault(x => x.name == sc);
        bool ok = hit != null && (so == "Asc" || so == "Desc");
        foreach (var x in sortConds) x.selected = ok ? x == hit : x.isDefault;
        sortOrder = ok ? (so == "Asc" ? Asc : Desc) : defaultOrder;
    }

    static string Prefs(string k) { return PlayerPrefs.HasKey(k) ? PlayerPrefs.GetString(k) : null; }

    static Dictionary<string, HashSet<string>> ParseFilter(string s)
    {
        var d = new Dictionary<string, HashSet<string>>();
        if (string.IsNullOrEmpty(s)) return d;
        foreach (var part in s.Split(';'))
        {
            var eq = part.Split('='); if (eq.Length != 2 || eq[0].Length == 0) continue;
            d[eq[0]] = new HashSet<string>(eq[1].Split(',').Where(x => x.Length > 0));
        }
        return d;
    }

    // FilterDM.SaveFilterQuery: categories absent from the new query keep their old stored string (merge)
    public void Save()
    {
        var old = ParseFilter(Prefs(FilterKey)).ToDictionary(kv => kv.Key, kv => string.Join(",", kv.Value.ToArray()));
        foreach (var c in categories) old[c.name] = string.Join(",", c.conds.Where(x => x.selected).Select(x => x.name).ToArray());
        PlayerPrefs.SetString(FilterKey, string.Join(";", old.Select(kv => kv.Key + "=" + kv.Value).ToArray()));
        var sel = sortConds.FirstOrDefault(x => x.selected);
        if (sel != null) PlayerPrefs.SetString(SorterKey, "Music=" + sel.name + "," + (sortOrder == Asc ? "Asc" : "Desc"));
        PlayerPrefs.Save();
    }

    public bool ShowFilterFirst { get { return PlayerPrefs.HasKey(showFilterFirstKey) && PlayerPrefs.GetInt(showFilterFirstKey) != 0; } }
    public void SaveShowFilterFirst(bool filter) { PlayerPrefs.SetInt(showFilterFirstKey, filter ? 1 : 0); PlayerPrefs.Save(); }

    // ---------------------------------------------------------------- popup selection rules (2.7, 2.8)
    // The click lambda toggles IsSelected first, then OnConditionClick sees the toggled state.
    public static void Click(Category c, Cond x)
    {
        x.selected = !x.selected;
        if (c.Unique)
        {
            if (x.selected) foreach (var o in c.conds) if (o != x) o.selected = false;
            x.selected = true;                                                   // a radio cannot be cleared
            return;
        }
        var all = c.All;
        if (x == all)
        {
            if (x.selected) foreach (var o in c.conds) if (o != x) o.selected = false;
            x.selected = true;
        }
        else if (x.selected) { if (all != null) all.selected = false; }
        else if (c.conds.All(o => !o.selected) && all != null) all.selected = true;   // b__19_1
    }

    // SorterCategoryController.OnConditionClick 0x269AC88: a selected tapped item clears IsSelected on every other item, then
    // the tapped one is forced to true (radio, one selected at a time)
    public void ClickSort(SortCond x) { foreach (var o in sortConds) o.selected = o == x; }

    public void Reset()   // OnOptional 0x26999D8: sorter.ResetSorter + every ResetCategory; no save, no close
    {
        foreach (var c in categories) foreach (var x in c.conds) x.selected = x.isDefault;
        foreach (var x in sortConds) x.selected = x.isDefault;
        sortOrder = defaultOrder;
    }

    // ---------------------------------------------------------------- state (3.3)
    // IsFilterSorterDefault 0x22214C0: every category Any(IsDefault && IsSelected) and the sorter too; SortOrder ignored
    public bool IsFilterSorterDefault { get { return categories.All(c => c.conds.Any(x => x.isDefault && x.selected)) && IsSorterDefault; } }
    public bool IsSorterDefault { get { return sortConds.Any(x => x.isDefault && x.selected); } }       // 0x22213B0

    // ---------------------------------------------------------------- apply (4.1 - 4.8)
    public List<SongSelectUi.Song> Apply(List<SongSelectUi.Song> cells)
    {
        var excluded = new HashSet<int>();
        foreach (var c in categories)
        {
            if (c.conds.Any(x => x.selected && x.isAll)) continue;                // every GetExcludedLiveIds*: All selected -> none
            foreach (var id in Excluded(c, cells)) excluded.Add(id);
        }
        var kept = cells.Where(s => !excluded.Contains(s.liveId)).ToList();
        return Sort(kept);
    }

    IEnumerable<int> Excluded(Category c, List<SongSelectUi.Song> cells)
    {
        var unselected = c.conds.Where(x => !x.selected && !x.isAll).ToList();
        var selected = c.conds.Where(x => x.selected).ToList();
        switch (c.category)
        {
            case 12:   // MemberGroupAndUnit 0x20A9E68
            {
                // CUSTOM Saint Snow: its songs leave the game's rows (they are copies of an Aqours donor song: group Aqours, no
                // unit, 9 members, so the Aqours row held them); a song with Aqours too (1380 Awaken the power) stays in the
                // Aqours row as well and is hidden only when both rows are unselected
                var snow = c.conds.FirstOrDefault(x => x.name == SaintSnowName);
                var plain = snow == null ? cells : cells.Where(s => SaintSnowKind(s) == 0).ToList();
                foreach (var x in unselected)
                {
                    if (x == snow) continue;
                    foreach (var s in plain.Where(s => GroupHit(x, s))) yield return s.liveId;
                }
                if (snow != null)
                    foreach (var s in cells)
                    {
                        int k = SaintSnowKind(s); if (k == 0 || snow.selected) continue;
                        if (k == 2 && c.conds.Any(x => x.selected && x != snow && GroupHit(x, s))) continue;
                        yield return s.liveId;
                    }
                break;
            }
            case 2:    // GetExcludedLiveIdsFromAttribute 0x20AA658: unselected conditions skipped (get_IsSelected @0x20AAD7C);
                       // liveIds += cells.Where(b__7 0x25E6EDC: LiveDifficultyIds.Values.Any(b__9 0x25E6FB0: attribute == selected))
                       // per selected attribute (AddRange @0x20AAF50); excluded = cells.Where(b__5 0x25E6E48: !liveIds.Contains).
                       // LiveDifficultyIds = the Basic difficulties only (songs.json attributes, scripts/uidata.py).
                var good = new HashSet<int>(selected.Where(x => x.hasData && !x.isAll).Select(x => x.data));
                foreach (var s in cells) if (!Attributes(s).Any(good.Contains)) yield return s.liveId;
                break;
            case 36:   // LiveCategory 0x20AC45C
                if (selected.Any(x => x.name == "Live3d")) foreach (var s in cells) if (s.is2dOnly) yield return s.liveId;     // 34_3
                if (selected.Any(x => x.name == "Live2d")) foreach (var s in cells) if (!s.is2dOnly) yield return s.liveId;    // 34_5
                break;
            case 34:   // PlayList 0x20ABC28: keep only cells in the union of the selected playlists (no playlists offline)
                foreach (var s in cells) yield return s.liveId;
                break;
            case TimesPlayedCategory:   // CUSTOM: radio; "Not played" keeps 0 plays, the others keep >= their minimum
            {
                var sel = selected.FirstOrDefault(); if (sel == null) break;
                if (sel.name == "Never") { foreach (var s in cells) if (MvSettings.PlayCountOf(s.liveId) > 0) yield return s.liveId; }
                else { int min = MinPlays(sel.name); foreach (var s in cells) if (MvSettings.PlayCountOf(s.liveId) < min) yield return s.liveId; }
                break;
            }
            case ArcadeDanceCategory:   // CUSTOM: radio; "Arcade dance" keeps the songs with an arcade dance (Arcade/<live> or arcade-only)
            {
                var sel = selected.FirstOrDefault(); if (sel == null) break;
                bool want = sel.name == "Arcade";
                foreach (var s in cells) if ((s.HasArcade || s.arcadeOnly) != want) yield return s.liveId;
                break;
            }
            case DownloadedCategory:    // CUSTOM: radio; "Downloaded" keeps the songs whose MV can play now (Song.AnyDownloaded)
            {
                var sel = selected.FirstOrDefault(); if (sel == null) break;
                bool want = sel.name == "Downloaded";
                foreach (var s in cells) if (s.AnyDownloaded != want) yield return s.liveId;
                break;
            }
            case 7:    // LiveClearStatus 0x20AB084: no UserLiveDifficulty -> every live is "not cleared"
            case 8:    // LiveChallengeStatus 0x20AB55C: achievement counts 0 -> every live is "incomplete"
                bool notSet = unselected.Any(x => x.condition == 2);                 // unselected NotCleared / NotAchieved
                if (notSet) foreach (var s in cells) yield return s.liveId;           // (unselected Cleared/Achieved excludes the rest: none)
                break;
        }
    }

    // SortLiveMusicVOs 0x20A9A1C: Default = m_live.display_order, MusicName = TitlePronunciation (kana); stable OrderBy.
    // The name sort calls IEnumerableExtension.OrderBy<CellVO, string> 0x2BF2128, which tail-calls Enumerable.OrderBy /
    // OrderByDescending(source, selector) with no comparer: Comparer<string>.Default, a culture-sensitive compare (Mono's
    // managed collation, not code-point order). InvariantCulture uses the same collation tables as an English device and does
    // not depend on the PC's locale.
    List<SongSelectUi.Song> Sort(List<SongSelectUi.Song> cells)
    {
        var cond = sortConds.FirstOrDefault(x => x.selected) ?? sortConds.FirstOrDefault(x => x.isDefault);
        bool asc = sortOrder == Asc;
        if (cond == null) return cells.OrderBy(s => s.raw.N("display_order")).ToList();
        if (cond.name == "MusicName")
            return (asc ? cells.OrderBy(s => s.raw.S("pronunciation") ?? "", StringComparer.InvariantCulture)
                        : cells.OrderByDescending(s => s.raw.S("pronunciation") ?? "", StringComparer.InvariantCulture)).ToList();
        var custom = SortCustom(cond.name, cells, asc); if (custom != null) return custom;
        return (asc ? cells.OrderBy(s => s.raw.N("display_order")) : cells.OrderByDescending(s => s.raw.N("display_order"))).ToList();
    }

    // CUSTOM sorts (CustomSorts): Asc smallest first, as the game's; ties keep display_order (ascending in both orders)
    static List<SongSelectUi.Song> SortCustom(string name, List<SongSelectUi.Song> cells, bool asc)
    {
        if (name == "PlayCount") return Ordered(cells, s => MvSettings.PlayCountOf(s.liveId), asc).ToList();
        if (name == "Group") return Ordered(cells, GroupOrder, asc).ToList();
        if (name != "SongLength") return null;
        var len = cells.ToDictionary(s => s.liveId, LengthMs);   // a song of unknown length goes last in both orders
        return Ordered(cells.Where(s => len[s.liveId] >= 0), s => len[s.liveId], asc)
            .Concat(cells.Where(s => len[s.liveId] < 0).OrderBy(s => s.raw.N("display_order"))).ToList();
    }
    static IEnumerable<SongSelectUi.Song> Ordered(IEnumerable<SongSelectUi.Song> cells, Func<SongSelectUi.Song, double> key, bool asc)
    {
        return (asc ? cells.OrderBy(key) : cells.OrderByDescending(key)).ThenBy(s => s.raw.N("display_order"));
    }

    // CUSTOM Group sort: mu's, Aqours, Niji (member_group 1-3), then the Saint Snow songs (SaintSnowKind != 0: the filter's
    // Saint Snow cell; 1380 Awaken the power, Aqours and Saint Snow, counts here), then any other group
    static double GroupOrder(SongSelectUi.Song s) { return SaintSnowKind(s) != 0 ? 4 : s.group >= 1 && s.group <= 3 ? s.group : 5; }

    // CUSTOM Song Length (ms) of the audio the MV plays. SIFAS songs: songs.json duration_ms (the length of
    // library/win/lib/audio/<bgm_path> when the data was built, library/ui/data/REPORT.md); without it (93 rows: the audio was
    // not fetched then) the HCA header of that file now, the one MvPlayer.StartMusic resolves. Arcade-only songs: the header of
    // their manifest's bgm_file (Arcade/<live>/<music>.hca, the arcade song MvPlayer plays); their duration_ms is the donor's
    // (copied by SongSelectUi.AddArcadeOnly), not theirs. -1: unknown (the file is not there yet).
    static readonly Dictionary<int, int> lengthMs = new Dictionary<int, int>();
    static int LengthMs(SongSelectUi.Song s)
    {
        int ms; if (lengthMs.TryGetValue(s.liveId, out ms)) return ms;
        string file = null; object d;
        if (s.arcadeOnly)
        {
            var dir = s.mvs.Count > 0 ? s.mvs[0].S("dir") : null;
            var man = dir != null ? MiniJson.ParseFile(Path.Combine(dir, "manifest.json")) as Dictionary<string, object> : null;
            var bgm = man != null ? man.S("bgm_file") : null; if (bgm != null) file = Path.GetFullPath(Path.Combine(dir, SifasDownload.AudioPaths.Native(bgm)));
        }
        else if (s.raw.TryGetValue("duration_ms", out d) && d is double) { ms = (int)(double)d; lengthMs[s.liveId] = ms; return ms; }
        else { var bgm = s.raw.S("bgm_path"); if (bgm != null) file = Path.Combine(Path.Combine(Path.Combine(Path.Combine(MvApp.LibraryDir, "win"), "lib"), "audio"), bgm + ".awb"); }
        file = SifasDownload.AudioPaths.Resolve(file);
        ms = file != null ? SifasDownload.AudioPaths.LengthMs(file) : -1;
        if (ms >= 0) lengthMs[s.liveId] = ms;   // a missing file is looked for again at the next sort (fetched meanwhile)
        return ms;
    }

    // the game's rule of one condition of 12 (27_0 .. 27_2)
    static bool GroupHit(Cond x, SongSelectUi.Song s)
    {
        if (x.name == "Solo") return MemberCount(s) == 1;                                                       // 27_0 b__1
        if (x.name == "Other") return Unit(s) == 99;                                                            // 27_0 b__3
        if (!x.hasData) return false;
        if (x.data > 1000 && x.data < 2000) return s.group == x.data % 1000 && Unit(s) == null && MemberCount(s) != 1;   // 27_1 b__5
        return Unit(s) == x.data % 2000;                                                                         // 27_2 b__7
    }

    // CUSTOM: 0 no Saint Snow member in the song's lineups, 1 Saint Snow only, 2 Saint Snow and others. Saint Snow members are
    // the arcade members of group "Saint Snow" (ArcadeMembers/members.json: 111 Sarah, 112 Leah), put in the lineup by
    // SongSelectUi.ArcadeLineup from the song's Arcade/<live>/hd outfits.
    static readonly Dictionary<int, int> saintSnowKind = new Dictionary<int, int>();
    static int SaintSnowKind(SongSelectUi.Song s)
    {
        int k; if (saintSnowKind.TryGetValue(s.liveId, out k)) return k;
        bool snow = false, other = false;
        foreach (var mv in s.mvs)
            foreach (var r in (mv.L("original_lineup") ?? new List<object>()).OfType<Dictionary<string, object>>())
            {
                int id = (int)r.N("member_master_id"); if (id <= 0) continue;
                var m = MvDeckUi.IsArcadeMember(id) ? MvDeckUi.Member(id) : null; var g = m != null ? m.O("group") : null;
                if (g != null && g.S("name") == "Saint Snow") snow = true; else other = true;
            }
        k = !snow ? 0 : other ? 2 : 1;
        saintSnowKind[s.liveId] = k; return k;
    }

    static int MemberCount(SongSelectUi.Song s) { return (int)s.raw.N("member_count"); }
    static int? Unit(SongSelectUi.Song s)
    {
        object u; if (!s.raw.TryGetValue("unit", out u) || u == null) return null;
        var d = u as Dictionary<string, object>; if (d != null) return (int)d.N("id");
        return u is double ? (int)(double)u : (int?)null;
    }
    static IEnumerable<int> Attributes(SongSelectUi.Song s)
    {
        var l = s.raw.L("attributes"); if (l == null) yield break;
        foreach (var o in l) { var d = o as Dictionary<string, object>; if (d != null) yield return (int)d.N("id"); else if (o is double) yield return (int)(double)o; }
    }
}

static class UiSongFilterExt
{
    public static UiSongFilter.Category MemberwiseCloneCategory(this UiSongFilter.Category c)
    {
        var n = new UiSongFilter.Category { category = c.category, buttonType = c.buttonType, buttonStyle = c.buttonStyle, columns = c.columns,
            selectType = c.selectType, name = c.name, title = c.title };
        foreach (var x in c.conds)
            n.conds.Add(new UiSongFilter.Cond { condition = x.condition, data = x.data, displayIndex = x.displayIndex, hasData = x.hasData,
                isDefault = x.isDefault, isAll = x.isAll, name = x.name, text = x.text, image = x.image, textColor = x.textColor,
                outlineColor = x.outlineColor, selected = x.selected });
        return n;
    }
}
