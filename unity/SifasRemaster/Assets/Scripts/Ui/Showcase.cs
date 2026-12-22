// CUSTOM (not in the game; its button is hidden with -originalui): showcase mode. The song select's "Showcase" button plays
// every song of the current list (filter, sort and search applied) whose MV is on disk, in a random order, one after another.
// Each song plays on its best local 3D stage, the game's default (or its video when it has no 3D stage on disk). In the MV: N = next, B = previous
// (both wrap around), the pause menu's Exit ends the showcase and returns to the song select.
// Outfits (MvSettings, chosen in the Showcase popup):
//  - Original: every member wears the song's original outfit (the Original deck's mapping suits);
//  - Auto mix: every member gets a random outfit among their playable outfits on disk (never a download);
//    songs that have their own outfits (mapping rows with a suit) keep them unless "Songs with their own outfits" is Mix too;
//    the live-event T-shirts (SIFAS and arcade) and each member's default outfit are left out unless their rows say Include
//    (MvDeckUi.RandomPool, RandomArcPool).
// Random picks come from the outfits on disk only and a kept outfit is the MV's own (in its manifest), so a showcase never
// stops for a download.
// Rina-chan Board (member 209): On (the game's default view), Off (view 2: her board-off model, where the outfit has one on
// disk), or Random per MV. This is the showcase's own setting; the deck keeps its own (RinaBoard.View).
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

public static class Showcase
{
    class Entry { public SongSelectUi.Song song; public Dictionary<string, object> mv; }
    static List<Entry> list; static int pos; static bool stepping;
    // every random choice of the showcase (user 12-08, UiRandom): one generator seeded once per launch, a shuffle bag per choice
    static readonly UiRandom rnd = new UiRandom();

    public static bool Active { get { return list != null; } }
    public static string Status { get { return list == null ? "" : (pos + 1) + " / " + list.Count; } }

    static bool Local(SongSelectUi.Song s, Dictionary<string, object> mv)
    {
        var dir = mv.S("dir"); if (string.IsNullOrEmpty(dir)) return false;
        return s.arcadeOnly ? MvApp.StandInReady(dir) : File.Exists(Path.Combine(Path.Combine(MvApp.MvsDir, dir), "manifest.json"));
    }

    // false when no song of the list has an MV on disk
    public static bool Start(IEnumerable<SongSelectUi.Song> songs)
    {
        var l = Order(songs); if (l == null) return false;
        list = l; pos = 0;
        Debug.Log("[SHOWCASE] start: " + l.Count + " MVs, outfits " + (MvSettings.ShowcaseMix ? "auto mix" + (MvSettings.ShowcaseMixOwn ? " (own outfits too)" : "") + (MvSettings.RandomTshirts ? ", T-shirts in" : ", no T-shirts") + (MvSettings.RandomDefault ? ", default outfits in" : ", no default outfits") : "original")
            + ", Rina-chan Board " + new[] { "on", "off", "random" }[Mathf.Clamp(MvSettings.ShowcaseRinaBoard, 0, 2)]);
        Play();
        return true;
    }

    // TEST (UiTest scdry:<starts>:<picks>): the showcase's random choices without playing: <starts> orders of the list as Start
    // makes them (the first 12 live ids logged), then <picks> MVs of the last order as Play prepares them (lineup, outfits,
    // stage); nothing is played or saved, and the showcase state is cleared again (Stop)
    public static void TestDry(IEnumerable<SongSelectUi.Song> songs, int starts, int picks)
    {
        var cells = songs.ToList(); List<Entry> l = null;
        for (int r = 0; r < starts; r++)
        {
            l = Order(cells); if (l == null) return;
            Debug.Log("[SCDRY] order " + r + " of " + l.Count + ": " + string.Join(",", l.Take(12).Select(x => x.song.liveId.ToString()).ToArray()));
        }
        if (l == null) return;
        list = l;
        for (int i = 0; i < picks; i++) { pos = i % l.Count; Prepare(); }
        Stop();
    }

    // the list in a random order (Start); null when no song of the list has an MV on disk
    static List<Entry> Order(IEnumerable<SongSelectUi.Song> songs)
    {
        var l = new List<Entry>();
        foreach (var s in songs)
        {
            // the song's best stage: the last 3D stage on disk by position, which is the game's own default on the deck
            // (InitialSelectedStageIndex = LastOrDefault) and usually the song's special stage; else its video
            var mv = s.mvs.Where(m => m.S("kind") != "video" && Local(s, m)).OrderBy(m => m.N("position")).LastOrDefault()
                  ?? s.mvs.FirstOrDefault(m => m.S("kind") == "video" && Local(s, m));
            if (mv != null) l.Add(new Entry { song = s, mv = mv });
        }
        if (l.Count == 0) { Debug.Log("[SHOWCASE] no MV on disk in the current list"); return null; }
        // a uniform order (UiRandom.Shuffle), the MVs not yet shown this launch first (bag "mv", marked in Prepare; a new round
        // once every MV of the list was shown), so a restarted showcase does not open on the MVs just seen
        if (l.All(x => rnd.Used("mv", x.song.liveId.ToString()))) rnd.Reset("mv");
        rnd.Shuffle(l);
        l = l.Where(x => !rnd.Used("mv", x.song.liveId.ToString())).Concat(l.Where(x => rnd.Used("mv", x.song.liveId.ToString()))).ToList();
        var order = MvApp.Arg("-scorder");   // TEST: a fixed showcase of these live ids in this order (comma separated)
        if (!string.IsNullOrEmpty(order)) l = order.Split(',').Select(x => l.FirstOrDefault(en => en.song.liveId.ToString() == x.Trim())).Where(x => x != null).ToList();
        if (l.Count == 0) { Debug.Log("[SHOWCASE] -scorder: none of these lives is on disk"); return null; }
        return l;
    }

    public static void Stop() { if (list != null) Debug.Log("[SHOWCASE] stop"); list = null; stepping = false; ArcHd.Override = null; ArcStageModel.DeckStage = null; ArcStageModel.DeckLive = 0; MvPlayer.ShowcaseStageFrom = null; MvPlayer.ShowcaseStageLive = 0; }

    // CUSTOM Stage row (user 2026-12-02, MvSettings.ShowcaseStage), for this MV only (nothing saved):
    //  - Special only: the Special Stage (the stage the showcase always used before);
    //  - an arcade-only song, in Own stage and Random (user 12-08: "stages that have a stage built original are always picked,
    //    then for ones that do not have, it's random BUT ONLY ON THIS SONG'S STAGES (ie where light show and co would work)"):
    //    its own arcade stage when the arcade has one (MvDeckUi.ArcDemoStageOf: a demo row of Arcade/song_table.json, not the
    //    stage select's default of its group), else one of its stages with a show (UiDeckPopups.ArcStageList, as the deck's
    //    "This song's stages" and its random default, FindArcDefault), from a shuffle bag per song; the Special Stage or its
    //    borrowed SIFAS stage only when it has no stage with a show (Random: Special, Own stage: the borrowed one);
    //  - a SIFAS song, Own stage (user 12-04, photo 80 "in showcase we pick original stage from sifas"): its own SIFAS stage, as
    //    its deck opens on;
    //  - a SIFAS song, Random: Special, the song's arcade stage (when it has one, MvDeckUi.ArcStageOfSong) or a custom stage,
    //    each equally likely (a shuffle bag); a custom stage is one of the song's arcade stages as its Custom picker offers them,
    //    or another song's SIFAS stage.
    // A stage saved for the song on its deck is not used (user 12-03: the saved deck is for a song entered by hand only):
    // ArcStageModel.Saved and CustomStage skip the saved choice while a showcase runs.
    static string PickStage(Entry e)
    {
        ArcStageModel.DeckLive = 0; ArcStageModel.DeckStage = null; MvPlayer.ShowcaseStageLive = 0; MvPlayer.ShowcaseStageFrom = null;
        var s = e.song; int live = s.liveId;
        if (e.mv.S("kind") == "video") return "video";
        int mode = MvSettings.ShowcaseStage;
        if (mode == 1) return "Special";
        string tail = mode == 2 ? " (random)" : "";
        if (s.arcadeOnly && MvSettings.OriginalUi) return mode == 2 ? "Special (random)" : "own stage";   // (the showcase is hidden with -originalui)
        if (s.arcadeOnly)
        {
            var own = MvDeckUi.ArcDemoStageOf(s); string why;
            if (own != null) why = " (the song's own arcade stage)";
            else
            {
                HashSet<string> o, show; var shows = UiDeckPopups.ArcStageList(live, out o, out show).Where(show.Contains).ToList();
                if (shows.Count == 0) return (mode == 2 ? "Special" : "own stage") + " (no arcade stage with a show for the song)" + tail;
                own = rnd.Pick("show" + live, shows); why = " (one of the song's " + shows.Count + " stages with a show)";
            }
            ArcStageModel.DeckLive = live; ArcStageModel.DeckStage = own;
            return "arcade stage " + own + why + tail;
        }
        if (mode == 0) return "own stage";
        var arc = MvDeckUi.ArcStageOfSong(s); string pick = null;
        var arcs = UiDeckPopups.SifasArcStages(live);
        if (arcs.Count == 0) { int on, sh; var l = UiDeckPopups.SifasOnlyArcStages(live, s.group, out on, out sh); arcs = l.Take(on + sh).ToList(); }
        var sifas = UiDeckPopups.StageList().Where(x => x.liveId != live).Select(x => x.dir).ToList();
        int n = rnd.PickIndex(arc != null ? "kind3" : "kind2", arc != null ? 3 : 2);   // 0 Special, 1 custom, 2 the song's arcade stage
        if (n == 0) return "Special (random)";
        if (n == 2) pick = arc;
        else
        {
            bool useSifas = sifas.Count > 0 && (arcs.Count == 0 || rnd.PickIndex("custom", 2) == 0);
            if (useSifas) { MvPlayer.ShowcaseStageLive = live; MvPlayer.ShowcaseStageFrom = rnd.Pick("sifasstage", sifas); return "custom SIFAS stage " + MvPlayer.ShowcaseStageFrom + " (random)"; }
            pick = arcs.Count > 0 ? rnd.Pick("arcstage", arcs) : null;
            if (pick == null) return "Special (random, no other stage)";
        }
        ArcStageModel.DeckLive = live; ArcStageModel.DeckStage = pick;
        return "arcade stage " + pick + (pick == arc ? " (the song's)" : " (random custom)") + " (random)";
    }

    // next (+1) or previous (-1) MV, wrapping around
    public static void Step(int d)
    {
        if (list == null || stepping) return;
        pos = ((pos + d) % list.Count + list.Count) % list.Count;
        Play();
    }

    static void Play()
    {
        stepping = true;
        var e = list[pos];
        UiLoading.Run(PlayCo(e, Prepare()));
    }

    // the MV at pos: its outfits (ArcHd.Override) and stage chosen and logged; returns the lineup (Play, TestDry)
    static string Prepare()
    {
        var e = list[pos];
        rnd.Mark("mv", e.song.liveId.ToString());   // shown: later orders of this launch put it after the MVs not yet shown
        var arc = new List<string>();
        string outfits;
        var lineup = Lineup(e, arc, out outfits);
        ArcHd.Override = string.Join(",", arc.ToArray());
        var stage = PickStage(e);
        Debug.Log("[SHOWCASE] " + Status + " live " + e.song.liveId + " " + e.mv.S("dir") + " stage " + stage + " outfits " + outfits + " lineup " + (lineup ?? "(original)")
            + " arcade outfits " + (arc.Count > 0 ? ArcHd.Override : "(none)"));
        return lineup;
    }

    // as MvDeckUi.PlayCo after the centre voice: the music-information wipe (LoadingType 15), then the MV scene
    static IEnumerator PlayCo(Entry e, string lineup)
    {
        if (UiLoading.Busy) yield return UiLoading.Hide();
        yield return UiLoading.Show(UiLoading.MusicInfo, UiLoading.GroupColorsOf(e.song.group), e.song);
        MvApp.LastLiveId = e.song.liveId;
        stepping = false;
        MvApp.PlayMv(Path.Combine(MvApp.MvsDir, e.mv.S("dir")), lineup);
    }

    // the Original deck's mapping (MvDeckUi.Mapping), with the outfits chosen as above; null = the original lineup as is
    // arc receives the arcade outfit picks ("member:series"): in Auto mix a member's installed arcade outfits join her pool,
    // as on the deck's Random (MvDeckUi), but only for this MV; nothing is saved
    // CUSTOM Original outfits row (user 2026-12-02, MvSettings.ShowcaseOrig), with Outfits = Original only:
    //  - SIFAS: the song's SIFAS outfits (as before);
    //  - Arcade: the arcade's outfit of the song (Arcade/song_table.json costume, as the deck's Original Arcade) for every member
    //    who has it installed (the others keep their SIFAS outfit); a song the arcade names no outfit for gets a random mix of
    //    SIFAS and arcade outfits (as Auto mix, its own outfits included);
    //  - Both at random (user 12-10): a song with both a SIFAS and an arcade outfit set flips a coin per MV; a song with one
    //    set wears it; a song with none gets a random mix of SIFAS and arcade outfits (as Auto mix).
    // outfits: what this MV got, for the log
    static string Lineup(Entry e, List<string> arc, out string outfits)
    {
        outfits = MvSettings.ShowcaseMix ? "auto mix" : "SIFAS";
        string songArc = null; bool origMix = false;
        if (e.mv.S("kind") == "video") { outfits = "video"; return null; }
        var rows = (e.mv.L("original_lineup") ?? e.song.raw.L("original_lineup") ?? new List<object>())
            .OfType<Dictionary<string, object>>().OrderBy(d => d.N("position")).ToList();
        if (rows.Count == 0) return null;
        if (!MvSettings.ShowcaseMix && !MvSettings.OriginalUi)
        {
            int om = MvSettings.ShowcaseOrig;
            string own = MvDeckUi.SongCostumeOf(e.song.liveId);
            // Both at random (user 12-10): a song with a SIFAS outfit set ("mapping" rows; an arcade-only song's borrowed
            // "donor" outfits are no set) and an arcade one flips a coin per MV; a song with one set wears it; a song with none
            // gets random outfits (as Auto mix). Was a 2-value shuffle bag for every MV: SIFAS / Arcade strictly alternated,
            // and a song with one set got random outfits or its lineup's outfits on the other draw.
            bool sifSet = rows.Any(d => d.S("suit_source") == "mapping"), arcSet = own != null;
            bool useArc = om == 2 || (om == 0 && (arcSet && (!sifSet || rnd.Next(2) == 1)));
            if (om == 0 && !sifSet && !arcSet) { origMix = true; outfits = "random mix (no outfit set)"; }
            else if (useArc) { songArc = own; origMix = songArc == null; outfits = songArc != null ? "arcade " + songArc : "random mix (no arcade outfit of the song)"; }
            if (om == 0) outfits += sifSet && arcSet ? " (coin flip)" : " (the song's only set)";
            if (om == 0 && origMix) outfits = "random mix (no outfit set)";
        }
        bool changed = false; var parts = new List<string>();
        foreach (var d in rows)
        {
            int member = (int)d.N("member_master_id"), mapSuit = (int)d.N("suit_master_id"), suit = mapSuit;
            // an arcade girl's slot (Saint Snow) goes as 0, as on the deck (MvDeckUi.Lineup): the MV keeps its own member there
            // and ArcHd dresses her in the song's own arcade outfit
            if (MvDeckUi.IsArcadeMember(member)) { parts.Add("0"); continue; }
            // "mapping": the song's own outfits (an arcade-only song's donor outfits are "donor", SongSelectUi.AddArcadeOnly)
            bool own = d.S("suit_source") == "mapping";
            bool mix = origMix || (MvSettings.ShowcaseMix && (!own || MvSettings.ShowcaseMixOwn));
            int rb = MvSettings.ShowcaseRinaBoard;
            bool wantBoardOff = member == RinaBoard.Member && (rb == 1 || (rb == 2 && rnd.PickIndex("rina", 2) == 1));
            var local = wantBoardOff && mix ? MvDeckUi.BoardOffPool(member) : MvDeckUi.RandomPool(member);
            if (local.Count == 0 && wantBoardOff && mix) local = MvDeckUi.RandomPool(member);
            var arcs = mix && !wantBoardOff && !MvDeckUi.IsArcadeMember(member) ? MvDeckUi.RandomArcPool(member) : new List<string>();   // no arcade T-shirts unless RandomTshirts
            // a shuffle bag per member (UiRandom): her outfits come back only after the others of her pool were worn
            int k = mix ? Mathf.Max(0, rnd.PickIndex("outfit" + member, local.Count + arcs.Count, i => i < local.Count ? "s" + local[i] : "a" + arcs[i - local.Count])) : 0;
            // the SIFAS suit is then only her head and base model: her default suit when local (ArcHd.BaseSuit, as the deck)
            bool arcPick = k >= local.Count && arcs.Count > 0;
            if (arcPick) { arc.Add(member + ":" + arcs[k - local.Count]); suit = ArcHd.BaseSuit(suit, arcs[k - local.Count], MvDeckUi.DefaultSuit(member)); }
            // Original outfits = Arcade: the arcade's outfit of the song, where she has it installed
            if (songArc != null && ArcHd.OutfitsOf(member).Contains(songArc)) { arcPick = true; arc.Add(member + ":" + songArc); suit = ArcHd.BaseSuit(suit, songArc, MvDeckUi.DefaultSuit(member)); }
            // kept, the lineup's own suit always plays: the MV's manifest carries its mapping suits (as MvDeckUi.MissingSuits),
            // whatever the download index or members.json say about a separate local copy
            if (mix && k < local.Count) suit = local[k];
            // Rina-chan Board row: On = view 1 (game default), Off = view 2, Random = either, per MV; view 2 only where the
            // outfit has a board-off model on disk (as the deck, MvDeckUi.View2), else she keeps the board
            bool view2 = !arcPick && wantBoardOff && MvDeckUi.SuitLocal(suit, true);
            if (suit != mapSuit || view2) changed = true;
            parts.Add(member + ":" + suit + (view2 ? ":2" : ""));
        }
        return changed ? string.Join(",", parts.ToArray()) : null;
    }
}
