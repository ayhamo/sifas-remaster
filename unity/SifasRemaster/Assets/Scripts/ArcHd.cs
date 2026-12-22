using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.Playables;

// Arcade HD outfit test, opt-in: without -archd nothing here runs, except for a borrowed-stage song with an hd/ data folder
// (Saint Snow, see Attach). File v3 adds animated local scale.
//   -archd 1 | <dir>   only together with -arcade / -arcdance. For every member whose id has a cNN_*.arch file (in <dir>, or
//                      in <arcade dir>/hd for "1"), the arcade (SIFAC) body + outfit replaces the SIFAS body: the SIFAS Body
//                      renderer is hidden, the SIFAS head (hair, face, facial animation, hair swing bones) stays and is moved
//                      onto the arcade Bip001_Head every frame (face on the arcade face: SeatHead). Files are made by notes/arcade_test/hd_chars/scripts/hd_export.py.
//                      The arcade skeleton plays the arcade dance natively (all 83 animated arcade nodes, incl. the twist bones),
//                      no retarget. Placed so its hips are where ArcDance put the SIFAS hips (x/z), feet on the member's floor.
//   -archdscale <f>    uniform scale of the arcade body (default: SIFAS hips height / arcade hips height of that member, ~1.04).
//   -archdmat sifas|unlit   sifas (default): the SIFAS member's own body material (game toon shader, timeline tint / ambient /
//                      rim, outline) with the arcade colour map per renderer (MaterialPropertyBlock). unlit: plain colour map.
//   -archdhead arcade|sifas   arcade (default, file v2): the whole member is arcade: arcade head, hair, face, eyes and hair
//                      ornament; every SIFAS member renderer is hidden. The face plays the arcade's own data: lip sync
//                      (score_0020_lyrics), expression presets (scene_chara), blinks, played by the arcade facial module (arc_facesim.py) and cut into morph events by
//                      hd_export.py; partial blinks move the eye core / highlight nodes like the arcade clips do.
//                      sifas: the earlier mix (arcade body, SIFAS head moved onto the arcade neck).
// Arcade eyes look at their target as the arcade's do (ArcEyeLook in FaceRig.cs, from the face file's G / S / C lines: clamp,
// gain and rate of the character's eye control data).
// Arcade skirt / sleeve / hem / tie / hair swing bones: simulated by ArcSwing (phys.json / coll.json, the ported arcade solver);
// an outfit whose physics is off (or the three held rigid: c6_d016, c8_d008, c102_d101) keeps them at rest.
[DefaultExecutionOrder(-590)]   // after ArcDance (-600: SIFAS head rotation), before FaceRig (-550) / SwingSim (-500)
public partial class ArcHd : MonoBehaviour
{
    class Anim { public Transform t; public int pos = -1, scl = -1; }
    struct Ev { public float t0, t1, w, ein, eout; public int m; }
    class Pose { public int m; public Transform[] t; public Vector3[] p, s; public Quaternion[] q; }
    PlayableDirector director;
    Transform root, arcHips, arcHead, sifHips, sifHead, slot, footL, footR;
    int slotN; float nextH = -1e9f; bool noFramesLogged;
    Transform[] nodes;
    Anim[] anims;
    int frames, nPos, nScl; float fps, scale, soleLift; bool matchSifas, headArc;
    short[] q; float[] p, sc;
    readonly List<Renderer> hide = new List<Renderer>();
    readonly List<Object> made = new List<Object>();   // textures / meshes / materials this component made: destroyed with it
    // arcade face
    SkinnedMeshRenderer face; Ev[] evs; Pose[] poses; float[] mw; bool restEv;
    Transform[] eyeCtrl; Quaternion[] eyeRest;
    // partId: the arcade part this slot plays (ArcDance.PartId: the member the slot had in the MV as made); the face file
    // (c<id>) and the look targets are keyed by it, as MemberFacial.Init has them. memberId: the member now in the slot
    int memberId, partId; ArcEyeLook look; readonly float[] lookYaw = new float[2], lookPitch = new float[2];
    readonly Dictionary<Transform, KeyValuePair<Vector3, KeyValuePair<Quaternion, Vector3>>> poseRest = new Dictionary<Transform, KeyValuePair<Vector3, KeyValuePair<Quaternion, Vector3>>>();

    static string S(BinaryReader r) { int n = r.ReadByte(); return new string(r.ReadChars(n)); }
    // a count / a block of a .arch read on the main thread, checked against what is left of the file: a corrupt count fails at
    // once (IOException) instead of allocating / creating objects until the stream ends (review Q6 6D)
    static int Cnt(BinaryReader r) { int n = r.ReadInt32(); var s = r.BaseStream; if (n < 0 || n > s.Length - s.Position) throw new IOException("bad count " + n + " in .arch"); return n; }
    static byte[] Bytes(BinaryReader r, long n)
    {
        var s = r.BaseStream; if (n < 0 || n > s.Length - s.Position) throw new IOException("truncated .arch");
        var b = r.ReadBytes((int)n); if (b.Length != n) throw new IOException("truncated .arch"); return b;
    }

    // A borrowed-stage song with more girls than its donor MV has slots (1380 Awaken the power: 9 Aqours + Saint Snow on a
    // 9-member donor): every hd/c<id>_*.arch whose id is not in the lineup gets an extra slot, a copy of the first donor member
    // (its SIFAS body only hosts the arcade girl: ArcDance drives its skeleton from c<id>.arcd and places it in the arcade
    // formation, ArcHd hides every SIFAS renderer). The timeline does not animate the copy; nothing else needs it to.
    // Called by MvPlayer before ArcDance.Attach. -archd 0 turns it off.
    public static void AddSlots(Dictionary<int, Transform> memberRoots, Dictionary<int, int> memberIds)
    {
        var arc = ArcDance.DanceDir;
        extraOf.Clear();
        if (ArcDance.Arg("-archd") == "0" || string.IsNullOrEmpty(arc) || !File.Exists(Path.Combine(arc, "stage.txt"))) return;
        var dir = Path.Combine(arc, "hd");
        if (!Directory.Exists(dir)) return;
        var srcKv = memberRoots.OrderBy(k => k.Key)
                             .FirstOrDefault(k => k.Value != null && k.Value.GetComponentsInChildren<SkinnedMeshRenderer>(true).Any(x => x.name == "Body"));
        var src = srcKv.Value;
        if (src == null) return;
        foreach (var id in ArchIds(dir))
        {
            if (memberIds.ContainsValue(id)) continue;
            int slotNo = memberRoots.Keys.Max() + 1;
            var copy = Instantiate(src.gameObject, src.parent);
            copy.name = "Member" + slotNo;
            memberRoots[slotNo] = copy.transform; memberIds[slotNo] = id; extraOf[slotNo] = srcKv.Key;
            // The copy is made after the donor member was set up (culling cache, face, hair swing, toe shadows, stage lights),
            // and a copy carries none of that setup: its toe shadows never moved (4 blobs frozen at the stage centre on 1380),
            // its face / hair components ticked unbound, the copied member spotlights stood where the donor's were, and the
            // culling and the camera modes did not know the slot. Here it gets its own: culling (the donor's cache, same
            // paths), toe shadows that follow its own toes; the face, hair swing and the copied stage lights go (its SIFAS
            // head is hidden, ArcHd draws the arcade girl; no light track drives the copy).
            PortCulling.Register(slotNo, copy.transform, srcKv.Key);
            foreach (var c in copy.GetComponentsInChildren<SwingSim>(true)) DestroyImmediate(c);
            foreach (var c in copy.GetComponentsInChildren<MemberFacial>(true)) DestroyImmediate(c);
            int fx = 0;
            foreach (var t in copy.GetComponentsInChildren<Transform>(true).Where(t => t != null && t.name.StartsWith("fx_") && t.name.EndsWith("(Clone)")).ToArray())
                if (t != null) { DestroyImmediate(t.gameObject); fx++; }
            int sh = 0;
            foreach (var c in copy.GetComponentsInChildren<LLAS.Components.Members.ShadowComponent>(true)) { c.Initialize(null); sh++; }
            Debug.Log("[ARCHD] extra slot " + slotNo + " for member " + id + " (copy of " + src.name + "): culling registered, " + sh + " toe shadows following its toes, " + fx + " copied stage lights removed");
        }
    }

    public static void Attach(GameObject host, PlayableDirector director, Dictionary<int, Transform> memberRoots, Dictionary<int, int> memberIds, Dictionary<int, int> slotIds = null)
    {
        builtSlots.Clear();   // per MV: the members this MV builds on the -archd path (AttachOutfits leaves them alone)
        ArcTrack.Attach(host, director, memberRoots, memberIds);
        HandCam.Attach(host, memberRoots, memberIds);
        var v = ArcDance.Arg("-archd");
        var arc = ArcDance.DanceDir;
        // from the song list (no -archd): a borrowed-stage song (stage.txt, no SIFAS MV of its own) whose arcade data folder has
        // an hd/ folder plays its girls in full arcade HD (Saint Snow: no SIFAS models; stand-in member ids, see SAINT_SNOW.md).
        // -archd 0 turns it off.
        bool standIn = string.IsNullOrEmpty(v) && HdIds().Count > 0;
        if (standIn) v = "1";
        if (string.IsNullOrEmpty(v) || v == "0") return;
        if (string.IsNullOrEmpty(arc)) { Debug.LogWarning("[ARCHD] -archd needs the arcade dance (-arcade <dir> or the Arcade dance setting)"); return; }
        // "1" (the switch, and the stand-in path) is never a folder: a stray "1" folder in the working directory (an
        // -arcdumprig 1 dump, 2026-12-03) had taken the HD girls' place, and the Saint Snow songs played their stand-ins
        var dir = v != "1" && Directory.Exists(v) ? v : Path.Combine(arc, "hd");
        if (!Directory.Exists(dir)) { Debug.LogWarning("[ARCHD] no folder " + dir); return; }
        var built = new List<ArcHd>();
        foreach (var kv in memberRoots.OrderBy(k => k.Key))
        {
            int id; if (!memberIds.TryGetValue(kv.Key, out id)) continue;
            var f = HdFile(dir, id);
            if (f == null) continue;
            var c = host.AddComponent<ArcHd>();
            c.director = director; c.memberId = id; c.partId = ArcDance.PartId(kv.Key, memberIds, slotIds);
            // one broken file skips that member (logged), never the members after it
            try
            {
                if (!c.Build(f, kv.Key, kv.Value)) c.Discard();
                else
                {
                    built.Add(c); builtSlots.Add(kv.Value); PortCulling.AddTargets(kv.Key, c.root);
                    // A girl on a stand-in body (Saint Snow): the stand-in's hips say nothing about her (every Aqours stand-in has
                    // hips ~0.92 m: Leah on Ruby would get 1.110 and outgrow Sarah). She gets the arcade-to-SIFAS unit ratio
                    // instead, ArcDance.UnitScale: the SIFAS/arcade hips ratio every arcade song measures for its own members.
                    // The same factor for every girl and every song, so the arcade's own heights stay as they are (Sarah/Leah).
                    // -archdscale still wins. Set before ArcSwing.Attach: it measures the bind lengths and offsets in the world
                    // (HAIRARM.md 6: set after it, Leah's strands kept the hips scale 1.110, 6.5 % longer than the arcade's +0x18c)
                    // -archdscaleafter 1: set after the loop (before)
                    if (standIn && string.IsNullOrEmpty(ArcDance.Arg("-archdscale")) && ArcDance.Arg("-archdscaleafter") != "1") { c.scale = ArcDance.UnitScale; c.root.localScale = Vector3.one * c.scale / Mathf.Max(1e-6f, c.slot.lossyScale.y); }
                    // the same skirt / cape / ribbon / hair physics as an ArcadeOutfits outfit (ARC_PHYSICS.md): hd/<arch stem>/
                    // phys.json + coll.json (batch/hd_phys_export.sh: phys_export.py / coll_export.py of the girl's arcade
                    // dress); without that folder the outfit stays rigid as before (logged by ArcSwing.Attach)
                    ArcSwing.Attach(host, director, c.root, c.nodes, Path.Combine(dir, Path.GetFileNameWithoutExtension(f)), c.headArc, kv.Key, id, part: c.partId);
                }
            }
            catch (System.Exception e) { Debug.LogError("[ARCHD] member " + id + ": " + Path.GetFileName(f) + " not built (" + e.GetType().Name + ": " + e.Message + ")"); built.Remove(c); builtSlots.Remove(kv.Value); c.Discard(); }
        }
        if (built.Count == 0) Debug.LogWarning("[ARCHD] no member built from " + Path.GetFullPath(dir) + " (no c<id>_*.arch for this song's members there)");
        if (mirrors.Count > 0)
        {   // the extra slots' own materials follow the donor member's every frame (LatePass, after LiveEffects)
            if (host.GetComponent<ArcHdLate>() == null) host.AddComponent<ArcHdLate>();
            Debug.Log("[ARCHD] extra slots " + string.Join(", ", extraOf.Select(e => e.Key + " (lit as slot " + e.Value + ")").ToArray()) + ": " + mirrors.Count + " own materials");
        }
        if (standIn && string.IsNullOrEmpty(ArcDance.Arg("-archdscale")) && ArcDance.Arg("-archdscaleafter") == "1")
            foreach (var c in built) { c.scale = ArcDance.UnitScale; c.root.localScale = Vector3.one * c.scale / Mathf.Max(1e-6f, c.slot.lossyScale.y); }
        foreach (var c in built)   // bind pose (standing, before the timeline poses anything)
            Debug.Log(string.Format("[ARCHD] member {0}: final scale {1:F4}{2}, standing head {3:F3} m", c.slotN, c.scale,
                standIn ? " (stand-in: arcade-to-SIFAS unit ratio)" : "", c.arcHead.position.y - c.slot.position.y));
    }

    // ---- Arcade outfits on any song (OUTFITS.md) ----
    // A member with an arcade outfit chosen (setting MvSettings.ArcadeOutfits, or -arcoutfit <member id>:<series>,... which wins;
    // -arcoutfit 0 = none) gets <exe>/ArcadeOutfits/c<id>_<series>/c<id>_<series>.arch (hd_export.py with HD_SONG=-: outfit
    // only, no dance). Its arcade skeleton follows the SIFAS member's posed skeleton every frame (live retarget, the
    // OUTFITS_SIFAS_DANCE_TEST.md math), so it works the same with the SIFAS dance and with the arcade dance (ArcDance poses the
    // SIFAS skeleton first). Head: the SIFAS head (face, lip sync, hair physics as today) on the arcade neck by default
    // (PLACEHOLDER, a choice for the user: -archdhead arcade shows the arcade head, whose face has no animation data here).
    // The arcade swing-chain bones (*_DM_*, skirt / sleeve / ribbon) stay in the skeleton at bind, named as in the arcade,
    // for the physics pass to hook into later. Members already built by the -archd / Saint Snow path are left alone.
    public static string OutfitDir { get { return Path.Combine(GameDir.Root, "ArcadeOutfits"); } }
    static readonly HashSet<Transform> builtSlots = new HashSet<Transform>();

    // Showcase sets this per MV ("member:series,...", "" = none): its own outfit picks replace the per-member saved choice,
    // which would otherwise dress every song of the showcase alike (user 2026-11-21: 10003 showed two outfit sets for 9 girls).
    // null outside a showcase.
    public static string Override;

    public static Dictionary<int, string> OutfitChoices()
    {
        var res = new Dictionary<int, string>();
        var s = ArcDance.Arg("-arcoutfit") ?? Override ?? MvSettings.ArcadeOutfits;
        if (string.IsNullOrEmpty(s) || s == "0") return res;
        foreach (var e in s.Split(','))
        {
            var kv = e.Split(':'); int id;
            if (kv.Length == 2 && int.TryParse(kv[0].Trim(), out id) && kv[1].Trim().Length > 0) res[id] = kv[1].Trim();
        }
        return res;
    }

    // Suit popup (UiDeckPopups.OpenSuitChange): the outfits installed for a member (folders c<member>_<series>, series order),
    // the song title of a series (ArcadeOutfits/index.json, "d004": "Snow halation", written by the export batch from the
    // arcade catalogue), the saved choice (settings only, -arcoutfit is a test override) and setting it (null = SIFAS outfit).
    public static List<string> OutfitsOf(int member)
    {
        var l = new List<string>(); var pre = "c" + member + "_";
        if (!Directory.Exists(OutfitDir)) return l;
        foreach (var d in Directory.GetDirectories(OutfitDir))
        {
            var n = Path.GetFileName(d);
            if (n.StartsWith(pre) && File.Exists(Path.Combine(d, n + ".arch"))) l.Add(n.Substring(pre.Length));
        }
        l.Sort(string.CompareOrdinal); return l;
    }

    static Dictionary<string, object> outfitIndex;
    public static string OutfitTitle(string ser)
    {
        if (outfitIndex == null)
        {
            var f = Path.Combine(OutfitDir, "index.json");
            try { outfitIndex = (File.Exists(f) ? MiniJson.Parse(File.ReadAllText(f)) as Dictionary<string, object> : null) ?? new Dictionary<string, object>(); }
            catch (System.Exception e) { Debug.LogWarning("[ARCOUT] index.json: " + e.Message); outfitIndex = new Dictionary<string, object>(); }
        }
        object t; return outfitIndex.TryGetValue(ser, out t) && t is string ? (string)t : ser;
    }

    // Deck tile and suit popup picture of an outfit: c<member>_<series>/icon_card.png, the arcade's own member card art of
    // that dress (tools/arcade/card_icons.py: mbc<dress>.pac chara over bg, square head-to-waist crop), else icon.png, our
    // square head-to-thigh crop of the picture catalogue (hd_chars/scripts/out_icons.py). "-outfiticon made" uses icon.png
    // only (rollback). null when the folder has neither (the UI then shows text only).
    static readonly Dictionary<string, Texture2D> outfitIcons = new Dictionary<string, Texture2D>();
    public static Texture2D OutfitIcon(int member, string ser)
    {
        if (string.IsNullOrEmpty(ser)) return null;
        var n = "c" + member + "_" + ser; Texture2D tex;
        if (outfitIcons.TryGetValue(n, out tex)) return tex;
        var dir = Path.Combine(OutfitDir, n);
        var f = Path.Combine(dir, "icon_card.png");
        if (ArcDance.Arg("-outfiticon") == "made" || !File.Exists(f)) f = Path.Combine(dir, "icon.png");
        if (File.Exists(f)) { tex = new Texture2D(2, 2, TextureFormat.RGBA32, false); if (!tex.LoadImage(File.ReadAllBytes(f), true)) { Destroy(tex); tex = null; } }   // non-readable: no CPU copy kept
        outfitIcons[n] = tex; return tex;
    }

    // The SIFAS model a member in an arcade outfit is loaded with: only its head shows (hair, face), so it is her default
    // outfit (members.json init suit, MvDeckUi's DefaultSuit: the school uniform) when that is local. Any other suit put its
    // hats / headbands / crowns / earrings on the arcade outfit (Maki's Halloween bat headband on d031). outfit: her arcade
    // outfit series (null / "" = none: the suit as chosen). For the deck (Lineup) and the showcase, which pick the suits.
    public static int BaseSuit(int suit, string outfit, int defaultSuit)
    {
        if (string.IsNullOrEmpty(outfit) || defaultSuit == 0 || defaultSuit == suit) return suit;
        return MvDeckUi.SuitLocal(defaultSuit, false) ? defaultSuit : suit;
    }
    // MvPlayer.BaseSuitLineup: the arcade outfit series a member wears over her SIFAS head (head style "SIFAS head"), null when
    // she has none (no outfit chosen, its file missing, an arcade girl) or the arcade head is used (her SIFAS model is hidden)
    public static string SifasHeadOutfit(int member)
    {
        string ser;
        if (HeadArc(2, true, ArcDance.Arg("-archdhead")) || MvDeckUi.IsArcadeMember(member) || !OutfitChoices().TryGetValue(member, out ser)) return null;
        return File.Exists(OutfitFile(member, ser)) ? ser : null;
    }

    public static string SavedOutfit(int member)
    {
        foreach (var e in (MvSettings.ArcadeOutfits ?? "").Split(','))
        {
            var kv = e.Split(':'); int id;
            if (kv.Length == 2 && int.TryParse(kv[0].Trim(), out id) && id == member && kv[1].Trim().Length > 0) return kv[1].Trim();
        }
        return null;
    }

    public static void SetSavedOutfit(int member, string ser)
    {
        var keep = (MvSettings.ArcadeOutfits ?? "").Split(',').Where(e => { var kv = e.Split(':'); int id; return kv.Length == 2 && int.TryParse(kv[0].Trim(), out id) && id != member; }).ToList();
        if (!string.IsNullOrEmpty(ser)) keep.Add(member + ":" + ser);
        var v = string.Join(",", keep.ToArray());
        if (v == (MvSettings.ArcadeOutfits ?? "")) return;
        MvSettings.ArcadeOutfits = v;
        Debug.Log("[ARCOUT] saved outfits: " + (v.Length > 0 ? v : "(none)"));
    }

    public static void AttachOutfits(GameObject host, PlayableDirector director, Dictionary<int, Transform> memberRoots, Dictionary<int, int> memberIds, Dictionary<int, int> slotIds = null)
    {
        var ch = OutfitChoices();
        if (ch.Count == 0) { ReleaseJobs(); ArcOutfitShots.Attach(host, director, memberRoots, memberIds); ArcSwingShots.Attach(host, director, memberRoots, memberIds); return; }   // the catalogue shots also take the Saint Snow HD girls, the swing shots (-arcswingshotsall 1) every member
        // every member's outfit file is read, its mesh data parsed and its textures decoded on worker threads (ArchJob), usually
        // started by PrefetchOutfits right after the lineup; here each slot that will build one takes its share (users), so a
        // job shared by two slots stays until the second has taken it
        try
        {
            int nj = 0;
            foreach (var kv in memberRoots)
            {
                int id; string ser;
                if (!memberIds.TryGetValue(kv.Key, out id) || !ch.TryGetValue(id, out ser) || builtSlots.Contains(kv.Value) || ArcDance.HiddenSlots.Contains(kv.Value)) continue;
                var f = OutfitFile(id, ser);
                if (!File.Exists(f)) continue;
                var j = StartArch(f, HeadArc(2, true, ArcDance.Arg("-archdhead"))); if (j != null) { j.users++; nj++; }
                ArcSwing.Prefetch(Path.GetDirectoryName(f), jobCts.Token);
            }
            if (nj > 0) Debug.Log("[ARCOUT] " + nj + " outfit files read, parsed and their textures decoded on worker threads (" + prefetched + " started after the lineup)");
            AttachOutfits0(host, director, memberRoots, memberIds, ch, slotIds);
        }
        finally { ReleaseJobs(); }   // jobs no slot took (a member not in this song): cancelled, results dropped
    }
    static string OutfitFile(int id, string ser) { var n = string.Format("c{0}_{1}", id, ser); return Path.Combine(Path.Combine(OutfitDir, n), n + ".arch"); }

    // MvPlayer, right after the lineup is resolved (LOAD_SURVEY "Merge round, agent G", review 7B): the outfit files of the
    // chosen members start loading on worker threads while the members, the stage and the timeline load (~1.5 s), instead of
    // at AttachOutfits. Only reads files: what is built, and for which slot, is still decided in AttachOutfits.
    static int prefetched;
    public static void PrefetchOutfits(IEnumerable<int> memberIds)
    {
        ReleaseJobs();   // a load aborted before AttachOutfits left its jobs
        var ch = OutfitChoices();
        foreach (var id in memberIds.Distinct())
        {
            string ser; if (!ch.TryGetValue(id, out ser)) continue;
            var f = OutfitFile(id, ser);
            if (!File.Exists(f)) continue;
            if (StartArch(f, HeadArc(2, true, ArcDance.Arg("-archdhead"))) != null) prefetched++;
            ArcSwing.Prefetch(Path.GetDirectoryName(f), jobCts.Token);
        }
    }
    static void AttachOutfits0(GameObject host, PlayableDirector director, Dictionary<int, Transform> memberRoots, Dictionary<int, int> memberIds, Dictionary<int, string> ch, Dictionary<int, int> slotIds)
    {
        foreach (var kv in memberRoots.OrderBy(k => k.Key))
        {
            int id; string ser;
            if (!memberIds.TryGetValue(kv.Key, out id) || !ch.TryGetValue(id, out ser) || builtSlots.Contains(kv.Value)) continue;
            if (ArcDance.HiddenSlots.Contains(kv.Value)) { Debug.Log("[ARCOUT] member " + id + ": not in this song, no outfit"); continue; }
            var f = OutfitFile(id, ser);
            if (!File.Exists(f)) { Debug.LogWarning("[ARCOUT] member " + id + ": no outfit file " + f); continue; }
            var c = host.AddComponent<ArcHd>();
            c.director = director; c.rt = true; c.memberId = id; c.partId = ArcDance.PartId(kv.Key, memberIds, slotIds);
            // a broken outfit (file, texture, physics data) is skipped with an error and the member keeps her SIFAS outfit;
            // the members after her still load
            try
            {
                if (!c.Build(f, kv.Key, kv.Value) || !c.InitRetarget()) { c.Discard(); continue; }
                Debug.Log(string.Format("[ARCOUT] member {0} (slot {1}): outfit {2}, scale {3:F4}, {4} retarget bones, head {5}",
                    id, kv.Key, ser, c.scale, c.rtA.Length, c.headArc ? "arcade" : "SIFAS"));
                var swS = System.Diagnostics.Stopwatch.StartNew();
                ArcSwing.Attach(host, director, c.root, c.nodes, Path.GetDirectoryName(f), c.headArc, kv.Key, id, c.HairSwingJoints, c.partId);   // skirt / cape / ribbon physics (ARC_PHYSICS.md)
                Debug.Log("[ARCOUT] member " + id + ": physics setup " + swS.ElapsedMilliseconds + " ms");
                PortCulling.AddTargets(kv.Key, c.root);   // culled with her SIFAS head (a culled close-up left a headless arcade body)
            }
            catch (System.Exception e)
            {
                Debug.LogError("[ARCOUT] member " + id + ": outfit " + ser + " not loaded (" + e.GetType().Name + ": " + e.Message + "), SIFAS outfit kept");
                c.Discard();
            }
        }
        if (late.Count > 0 && host.GetComponent<ArcHdLate>() == null) host.AddComponent<ArcHdLate>();   // the pass after LiveEffects
        ArcOutfitShots.Attach(host, director, memberRoots, memberIds);
        ArcSwingShots.Attach(host, director, memberRoots, memberIds);
    }

    // retarget pairs (SIFAS bone, arcade bone, segment ends on each side), parents first: tools/arcade/batch/arc_dance.py
    // bone_map() reversed. The arcade Biped has 2 spine joints for SIFAS's 3: arcade Spine1 follows SIFAS Spine2 (the chest).
    // The roll helpers (kata_02, arm_05) and the other twist / swing bones keep their bind pose under their parents.
    static List<string[]> RtMap()
    {
        var L = new List<string[]>();
        System.Action<string, string, string, string, string, string> add = (s, a, s0, s1, a0, a1) => L.Add(new[] { s, a, s0, s1, a0, a1 });
        add("Hips", "Bip001_Hips", "", "", "", "");
        add("Spine", "Bip001_Spine", "Spine", "Spine1", "Bip001_Spine", "Bip001_Spine1");
        add("Spine2", "Bip001_Spine1", "Spine2", "Neck", "Bip001_Spine1", "Bip001_Neck");
        add("Neck", "Bip001_Neck", "Neck", "Head", "Bip001_Neck", "Bip001_Head");
        add("Head", "Bip001_Head", "", "", "", "");
        foreach (var S in new[] { "Left", "Right" })
        {
            var A = "Bip001_" + S;
            add(S + "Shoulder", A + "Shoulder", S + "Shoulder", S + "Arm", A + "Shoulder", A + "Arm");
            add(S + "Arm", A + "Arm", S + "Arm", S + "ForeArm", A + "Arm", A + "ForeArm");
            add(S + "ForeArm", A + "ForeArm", S + "ForeArm", S + "Hand", A + "ForeArm", A + "Hand");
            add(S + "Hand", A + "Hand", "", "", "", "");
            foreach (var fg in new[] { "Thumb", "Index", "Middle", "Ring", "Pinky" })
                for (int k = 1; k <= 3; k++)
                {
                    string n0 = S + "Hand" + fg + k, n1 = S + "Hand" + fg + (k + 1);
                    add(n0, "Bip001_" + n0, n0, n1, "Bip001_" + n0, "Bip001_" + n1);
                }
            add(S + "UpLeg", A + "UpLeg", S + "UpLeg", S + "Leg", A + "UpLeg", A + "Leg");
            add(S + "Leg", A + "Leg", S + "Leg", S + "Foot", A + "Leg", A + "Foot");
            string toe = S == "Left" ? "Bip001_LeftToebase_" : "Bip001_RightToeBase";
            add(S + "Foot", A + "Foot", S + "Foot", S + "ToeBase", A + "Foot", toe);
        }
        return L;
    }

    bool rt; Transform[] rtA, rtS; Quaternion[] rtK, rtBind;   // rtBind: arcade bind world (-arcoutdirect test)
    // SwingSim.ArcHairStep: the arcade bone that follows the SIFAS bone b, or the first of b's ancestors that has one (null: none)
    internal Transform ArcRoot { get { return root; } }
    internal Transform ArcPartner(Transform b)
    {
        if (!rt || rtS == null) return null;
        for (var x = b; x != null; x = x.parent) { int i = System.Array.IndexOf(rtS, x); if (i >= 0) return rtA[i]; }
        return null;
    }

    Transform ArcNode(string n)
    {
        var t = nodes.FirstOrDefault(x => x.name == n);
        if (t == null && n.EndsWith("_")) t = nodes.FirstOrDefault(x => x.name == n.TrimEnd('_'));   // Bip001_LeftToebase(_) spelling
        if (t == null && n == "Bip001_LeftToebase_") t = nodes.FirstOrDefault(x => x.name == "Bip001_LeftToeBase");
        return t;
    }

    // frame of a bone at rest: forward = its segment / main direction, up from a side vector (hips: right leg - left leg; hands:
    // pinky - index), the same construction on both skeletons, so the frame difference is the rest-pose difference
    static Quaternion Frame(Vector3 dir, Vector3 side) { return Quaternion.LookRotation(dir, Vector3.Cross(dir, side)); }

    // K = SIFAS rest^-1 * align * arcade bind: arcade world rotation = SIFAS world rotation * K, every frame. Both skeletons at
    // rest here (before the first Evaluate): SIFAS A-pose from the model, arcade bind from the file.
    bool InitRetarget()
    {
        Transform SB(string n) { return n == "Hips" ? sifHips : FindIn(sifHips, n); }
        var A = new List<Transform>(); var Sl = new List<Transform>(); var K = new List<Quaternion>(); var miss = new List<string>();
        foreach (var e in RtMap())
        {
            Transform s = SB(e[0]), a = ArcNode(e[1]);
            if (s == null || a == null) { miss.Add(e[0]); continue; }
            Quaternion align;
            if (e[0] == "Hips")
                align = Frame(SB("Spine").position - s.position, SB("RightUpLeg").position - SB("LeftUpLeg").position)
                      * Quaternion.Inverse(Frame(ArcNode("Bip001_Spine").position - a.position, ArcNode("Bip001_RightUpLeg").position - ArcNode("Bip001_LeftUpLeg").position));
            else if (e[0].EndsWith("Hand"))
            {
                string sd = e[0], ad = e[1];
                Transform sm = SB(sd + "Middle1"), si = SB(sd + "Index1"), sp = SB(sd + "Pinky1");
                Transform am = ArcNode(ad + "Middle1"), ai = ArcNode(ad + "Index1"), ap = ArcNode(ad + "Pinky1");
                align = sm == null || am == null || si == null || sp == null || ai == null || ap == null ? Quaternion.identity
                      : Frame(sm.position - s.position, sp.position - si.position) * Quaternion.Inverse(Frame(am.position - a.position, ap.position - ai.position));
            }
            else if (e[2] != "")
            {
                Transform s0 = SB(e[2]), s1 = SB(e[3]), a0 = ArcNode(e[4]), a1 = ArcNode(e[5]);
                align = s0 == null || s1 == null || a0 == null || a1 == null ? Quaternion.identity
                      : Quaternion.FromToRotation((a1.position - a0.position).normalized, (s1.position - s0.position).normalized);
                // fingers and thumbs: also the twist about the bone, with the palm side (Index1 -> Pinky1), the inverse of
                // ArcDance's v3 hand/finger align. The direction alone left each finger's roll free: curled fingers bent in
                // another plane and the Snow halation heart (106 s, Honoka + Umi) became flat pressed palms on arcade outfits.
                int h = e[0].IndexOf("Hand");
                if (s0 != null && s1 != null && a0 != null && a1 != null && h > 0 && !e[0].EndsWith("Hand"))
                {
                    string sd = e[0].Substring(0, h + 4), ad = "Bip001_" + sd;
                    Transform si = SB(sd + "Index1"), sp = SB(sd + "Pinky1"), ai = ArcNode(ad + "Index1"), ap = ArcNode(ad + "Pinky1");
                    if (si != null && sp != null && ai != null && ap != null)
                    {
                        Vector3 sdir = s1.position - s0.position, adir = a1.position - a0.position, ss = sp.position - si.position, sa = ap.position - ai.position;
                        if (Vector3.Cross(sdir, ss).sqrMagnitude > 1e-12f && Vector3.Cross(adir, sa).sqrMagnitude > 1e-12f)
                            align = Frame(sdir, ss) * Quaternion.Inverse(Frame(adir, sa));
                    }
                }
            }
            else align = Quaternion.identity;   // Head: both face +Z at rest
            A.Add(a); Sl.Add(s); K.Add(Quaternion.Inverse(s.rotation) * align * a.rotation);
        }
        if (miss.Count > 0) Debug.Log("[ARCOUT] member " + slotN + ": no retarget for " + string.Join(", ", miss.ToArray()));
        if (A.Count < 20) { Debug.LogError("[ARCOUT] member " + slotN + ": only " + A.Count + " retarget bones"); return false; }
        rtA = A.ToArray(); rtS = Sl.ToArray(); rtK = K.ToArray(); rtBind = A.Select(x => x.rotation).ToArray();
        for (var x = sifHips; x != null && x != slot; x = x.parent) if (x.name == "Move") { sifMove = x; move0 = x.localScale; break; }
        rootScale0 = root.localScale;
        late.Add(this);
        InitTwist(SB);
        builtSlots.Add(slot);
        return true;
    }

    // Arm twist helpers. The arcade outfits skin the upper arm only to kataX_01/02/03 (shoulder, mid, elbow end) and the forearm
    // to armX_04/05 (ForeArm carries no weight; Arm a little in some tops, c1_d004: 271 vertices, retargeted itself). On the arcade's own dance they are keyed pure twists
    // about their x (swing < 1 deg): kata_01/02 turn against the arm's twist, arm_05 takes most of the wrist's. Kept at their
    // bind under Arm / ForeArm (before 2026-11-21) the whole upper arm twisted with the arm right up to the shoulder and the
    // forearm stayed put under a turned hand: offline on 4 HD dances (notes/arcade_test/armfix) the helper-skinned vertices
    // sat p95 2.1-4.5 cm / max 4.3-11.2 cm off the arcade's own skinning (armpit, shoulder, wrist). The .arcd carries kata_02
    // and arm_05 (as ArmRoll / ForeArmRoll); the other three follow them by the ratio fitted on those dances (kata_01 1.232,
    // kata_03 0.631 x kata_02, arm_04 0.742 x arm_05): p95 0.6-1.7 cm, max 2.3-3.9. handX_06 (under Hand) stays at its bind: on the
    // arcade dances it is keyed on its own (pure twist, p95 6-31 deg; |r| <= 0.5 against the wrist twist on all 11 HD dances), and
    // at bind its vertices sit at most 2.4 mm off the arcade's own skinning (10011 Honoka, 91930 Sarah; 2026-11-21).
    // Without an arcade dance (SIFAS dance) the SIFAS ArmRoll / ForeArmRoll twists drive kata_02 / arm_05 the same way.
    // Own tracks (coverage item 17, 2026-11-30): a dance exported with the cNN.arct sidecar (tools/arcade/batch/arc_dance.py)
    // carries every helper's own keyed local rotation per frame, set directly as the outfit node's localRotation (twRow /
    // ArcDance.TwistCur) instead of the ratio, handX_06 included: the arcade plays the keys as the node's local rotation whatever
    // the outfit's bind (10013 c06 handR_06 is keyed 178 deg off its bind model's rest, so bind x delta would be wrong there).
    // Offline (notes/arcade_test/twist17/measure.py, every 10th frame), helper-skinned vertices off the arcade's own skinning:
    // the 11 HD dances p95 0.89 / max 3.94 cm with the ratios (hand_06 at bind: its vertices p95 0.06 / max 0.45 cm), four
    // installed outfits on their dances p95 1.05 / max 5.89 (hand_06 p95 0.70 / max 1.11), 0.00 / 0.00 with the tracks on all.
    // Scale keys on helpers (.arct v2; 6 parts, up to 2.0 on 90160 c09 handL_06) set the helper's localScale: ll3.exe scales the
    // node's local matrix and composes world = local x parent (notes/arcade_test/twist17/NOTES.md).
    // Older exports (no sidecar) and SIFAS dances: the ratios as above.
    static readonly string[] twName = { "kata{0}_01", "kata{0}_02", "kata{0}_03", "arm{0}_04", "arm{0}_05", "hand{0}_06" };
    static readonly float[] twRatio = { 1.232f, 1f, 0.631f, 0.742f, 1f, 0f };
    static readonly int[] twOf = { 0, 0, 0, 1, 1, -1 };   // source: 0 upper arm (kata_02), 1 forearm (arm_05), -1 none (only from its track)
    Transform[] twH; Quaternion[] twBindL; float[] twK; int[] twSrc;
    object twM; int[] twRow;   // the member's ArcDance handle and per helper its cNN.arct row (-1: the ratio / bind as before)
    // per source (side * 2 + upper/fore): arcade bind world x axis of kata_02 / arm_05, SIFAS parent / roll / segment end,
    // SIFAS roll rest local, sign SIFAS segment direction -> arcade +x, ArcDance handles (parent, roll)
    Vector3[] twAx; Transform[] twSp, twSr, twSe; Quaternion[] twSrest; float[] twSgn; object[] twDp, twDr;

    void InitTwist(System.Func<string, Transform> SB)
    {
        var H = new List<Transform>(); var BL = new List<Quaternion>(); var Kr = new List<float>(); var Src = new List<int>();
        twAx = new Vector3[4]; twSp = new Transform[4]; twSr = new Transform[4]; twSe = new Transform[4]; twSrest = new Quaternion[4];
        twSgn = new float[4]; twDp = new object[4]; twDr = new object[4];
        for (int s = 0; s < 2; s++)
        {
            string c = s == 0 ? "L" : "R", S = s == 0 ? "Left" : "Right";
            for (int u = 0; u < 2; u++)
            {
                int j = s * 2 + u;
                Transform src = ArcNode("Bip001_" + string.Format(twName[u == 0 ? 1 : 4], c));
                Transform a0 = ArcNode("Bip001_" + S + (u == 0 ? "Arm" : "ForeArm")), a1 = ArcNode("Bip001_" + S + (u == 0 ? "ForeArm" : "Hand"));
                Transform p = SB(S + (u == 0 ? "Arm" : "ForeArm")), r = SB(S + (u == 0 ? "ArmRoll" : "ForeArmRoll")), e = SB(S + (u == 0 ? "ForeArm" : "Hand"));
                if (src == null || a0 == null || a1 == null) continue;
                twAx[j] = src.rotation * Vector3.right;
                twSgn[j] = Vector3.Dot(twAx[j], a1.position - a0.position) < 0f ? -1f : 1f;
                if (p != null && r != null && e != null) { twSp[j] = p; twSr[j] = r; twSe[j] = e; twSrest[j] = Quaternion.Inverse(p.rotation) * r.rotation; }
            }
            for (int k = 0; k < twName.Length; k++)
            {
                var t = ArcNode("Bip001_" + string.Format(twName[k], c));
                if (t == null) continue;
                H.Add(t); BL.Add(t.localRotation); Kr.Add(twRatio[k]); Src.Add(twOf[k] < 0 ? -1 : s * 2 + twOf[k]);
            }
        }
        twH = H.ToArray(); twBindL = BL.ToArray(); twK = Kr.ToArray(); twSrc = Src.ToArray();
    }

    // twist angle (deg, -180..180) of q about the unit axis
    static float TwistAbout(Quaternion q, Vector3 axis)
    {
        float a = 2f * Mathf.Atan2(q.x * axis.x + q.y * axis.y + q.z * axis.z, q.w) * Mathf.Rad2Deg;
        return Mathf.Repeat(a + 180f, 360f) - 180f;
    }

    readonly float[] twAng = new float[4];
    void Twist()
    {
        if (twH == null) return;
        for (int j = 0; j < 4; j++)
        {
            float a = 0f;
            if (twDp[j] != null && twDr[j] != null)   // the arcade's own helper twist against its parent: D_parent^-1 D_roll about the bind x
                a = TwistAbout(Quaternion.Inverse(ArcDance.HandleCur(twDp[j])) * ArcDance.HandleCur(twDr[j]), twAx[j]);
            else if (twSr[j] != null)   // SIFAS roll bone's twist against its rest, about its segment, onto the arcade +x
            {
                var d = Quaternion.Inverse(twSrest[j]) * (Quaternion.Inverse(twSp[j].rotation) * twSr[j].rotation);
                a = twSgn[j] * TwistAbout(d, (Quaternion.Inverse(twSr[j].rotation) * (twSe[j].position - twSp[j].position)).normalized);
            }
            twAng[j] = a;
        }
        for (int i = 0; i < twH.Length; i++)
        {
            if (twRow != null && twRow[i] >= 0)
            {
                twH[i].localRotation = ArcDance.TwistCur(twM, twRow[i]);   // the dance's own keyed local rotation
                Vector3 sc; if (ArcDance.TwistScale(twM, twRow[i], out sc)) twH[i].localScale = sc;   // and its scale keys (.arct v2)
            }
            else if (twSrc[i] >= 0) twH[i].localRotation = twBindL[i] * Quaternion.AngleAxis(twK[i] * twAng[twSrc[i]], Vector3.right);
            // handX_06 without a track: never written, at its bind as before
        }
    }

    static Transform FindIn(Transform root, string name)
    {
        var q = new Queue<Transform>(); q.Enqueue(root);
        while (q.Count > 0) { var t = q.Dequeue(); if (t.name == name) return t; foreach (Transform c in t) q.Enqueue(c); }
        return null;
    }

    // -arcoutdiag <t> (test aid): once at song time t, per retarget bone, how far the arcade joint is from the SIFAS one (cm)
    // and the angle between their segment directions (deg)
    bool outDiagDone;
    void OutDiag()
    {
        float at; var a = ArcDance.Arg("-arcoutdiag");
        if (outDiagDone || a == null || !float.TryParse(a, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out at) || director.time < at) return;
        outDiagDone = true;
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < rtA.Length; i++)
        {
            string n = rtS[i].name; if (!n.Contains("Hand")) continue;
            int j = System.Array.FindIndex(rtS, x => x.parent == rtS[i] && (x.name.Contains("Middle1") || !n.EndsWith("Hand")));
            float ang = j < 0 ? -1f : Vector3.Angle(rtS[j].position - rtS[i].position, rtA[j].position - rtA[i].position);
            sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture, " {0}={1:F1}cm/{2:F0}deg", n, 100f * Vector3.Distance(rtS[i].position, rtA[i].position), ang);
        }
        Debug.Log("[ARCOUTDIAG] member " + slotN + " t=" + director.time.ToString("F2") + sb);
        // stance: feet apart (horizontal, cm), arcade outfit vs the SIFAS member under it (ArcDance sets the SIFAS feet to the
        // arcade's own spacing)
        Transform sfL = FindIn(sifHips, "LeftFoot"), sfR = FindIn(sifHips, "RightFoot");
        if (footL != null && footR != null && sfL != null && sfR != null)
        {
            System.Func<Vector3, Vector3, float> hd = (u, v) => 100f * new Vector2(u.x - v.x, u.z - v.z).magnitude;
            Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[ARCOUTDIAG] member {0} t={1:F2} feet apart: outfit {2:F1} cm, SIFAS {3:F1} cm",
                slotN, director.time, hd(footL.position, footR.position), hd(sfL.position, sfR.position)));
        }
        var posed = new HashSet<Transform>(rtA);
        foreach (var r in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            var odd = r.bones.Where(b => b != null && (b.name.Contains("Hand") || b.name.Contains("Finger")) && !posed.Contains(b)).Select(b => TPath(b)).Distinct().ToArray();
            var dup = r.bones.Where(b => b != null && b.name.Contains("HandIndex")).Select(b => b.name + (posed.Contains(b) ? "+" : "-")).Distinct().ToArray();
            Debug.Log("[ARCOUTDIAG] member " + slotN + " mesh " + r.name + " enabled " + r.enabled + ": hand bones not posed: " + odd.Length + " " + string.Join(" ", odd.Take(6).ToArray()) + " | index bones " + string.Join(" ", dup));
        }
    }

    // On an arcade dance, ArcDance poses SIFAS bone b as D * align_b * rest_b (D = the arcade's own world delta). K measured
    // here from the two rests (InitRetarget) is not that align's inverse: other segments (SIFAS Spine -> Spine1 here, ArcDance
    // Spine -> Spine2), the twist FromTo leaves free, the clavicle drop. The leftover turned the chest, so one shoulder came
    // forward and the Snow halation heart (106 s) closed into pressed palms. K = rest^-1 * align^-1 * arcade bind gives
    // the arcade bone D * bind, the arcade's own pose, plus whatever ArcDance changes on the SIFAS bone after that.
    // Done at the first LateUpdate (ArcDance, order -600, has loaded its members by then). SIFAS dances keep InitRetarget's K.
    bool rtArc; int[] rtLeg;   // rtLeg: UpLeg / Leg retarget indices driven as the arcade's own pose (ArcK)
    object[] rtSpD;   // per retarget index: the ArcDance bone whose D drives it as the arcade's own pose (outfit spine and legs), else null
    int[] rtFi, rtFhi; object[] rtFh, rtFhh;   // drawn fingers / thumbs: retarget index, its D handle, its hand's D handle and retarget index
    // Spine root (ArcDance.SpineRoot): the arcade dances also move Bip001_Spine on the hips, which a rotation copy loses, so the
    // outfit's own Bip001_Spine is put on the arcade's pelvis direction this frame as ArcDance puts the SIFAS spine root (its
    // rest offset on the outfit hips, turned about the hips joint; its own bind offset is the start, so no bind direction is
    // assumed). Null on a SIFAS dance: the outfit's spine root stays at bind.
    object spH; Transform arcSpine; Vector3 arcSpineLocal;
    void ArcK()
    {
        rtArc = true; int n = 0; float worst = 0f; string wn = "";
        spH = ArcDance.MemberHandle(sifHips); arcSpine = ArcNode("Bip001_Spine"); if (arcSpine != null) arcSpineLocal = arcSpine.localPosition;
        // Legs: ArcDance.LegSpacing swings the SIFAS thighs out so SIFAS's narrower hips (13.8 cm) stand as wide as the arcade's
        // feet. The arcade outfit has the arcade's own hips (~6 cm wider), so copying that swing stood her ~6 cm wider than
        // the arcade. UpLeg / Leg take the arcade's own pose instead, D x bind (what K gives before LegSpacing: nothing else
        // in ArcDance turns them).
        object[] rtLegH = null;
        {
            var li = new List<int>(); var lh = new List<object>();
            for (int i = 0; i < rtA.Length; i++)
            {
                var nm = rtS[i].name; if (nm != "LeftUpLeg" && nm != "RightUpLeg" && nm != "LeftLeg" && nm != "RightLeg") continue;
                var h = ArcDance.DriveHandle(rtS[i]); if (h != null) { li.Add(i); lh.Add(h); }
            }
            if (li.Count > 0) { rtLeg = li.ToArray(); rtLegH = lh.ToArray(); ArcDance.SetArcLegs(spH, true); }
        }
        // Spine: ArcDance.SpineSpread shares the hips-to-chest bend over SIFAS's three spine joints (46 / 73 %), so SIFAS's own
        // Spine carries part of it. The outfit has the arcade's two-joint spine; copying that SIFAS rotation bent its
        // Bip001_Spine -> Spine1 segment up to 32 deg off the arcade's (10003 median 6.7 deg), which put the drawn chest and
        // head up to 6.4 cm off the arcade's relative to the hips, and Contact's hips target that far from its head / chest
        // targets (physwork/round3/outfit_mesh_chest.md). Bip001_Spine and Bip001_Spine1 take the arcade's own pose, D x bind,
        // as the legs do. Only the rotation source changes: the spine root's turn about the hips (Retarget) stays as it is.
        {
            rtSpD = new object[rtA.Length]; int ns = 0;
            for (int i = 0; i < rtA.Length; i++)
                if (rtA[i].name == "Bip001_Spine" || rtA[i].name == "Bip001_Spine1") { rtSpD[i] = ArcDance.DriveHandle(rtS[i]); if (rtSpD[i] != null) ns++; }
            if (ns == 0) rtSpD = null;
            Debug.Log("[ARCOUT] member " + slotN + ": " + ns + " spine bones as the arcade's own pose");
        }
        // the legs go into the same per-index list, so Retarget sets them in hierarchy order before the feet under them. Set
        // after the loop (before 2026-11-30), UpLeg's change turned Leg and Foot with it, and Foot was not set again: every
        // drawn foot kept the inverse of LegSpacing's swing (10003, -arcoutdiag with fingers / spine copied: worst bone
        // LeftFoot / RightFoot in 204 of 204 samples, median 3.5 deg, max 4.8)
        if (rtLegH != null)
        {
            if (rtSpD == null) rtSpD = new object[rtA.Length];
            for (int j = 0; j < rtLeg.Length; j++) rtSpD[rtLeg[j]] = rtLegH[j];
        }
        // Fingers and thumbs: the hands bake shapes SIFAS's fingers for SIFAS's own hand (FingerClear opens its thicker fingers,
        // ThumbClear / ThumbTip clear its thumb, the thumb aim corrects its Thumb1 pivot, which sits on a long metacarpal from
        // near the wrist where the arcade's starts mid-palm). The drawn outfit hand is the arcade's own geometry, so those
        // corrections copied x K bent the arcade thumb off the arcade's: 10003 1-9:d001 thumb (drawn tip near the index with
        // a segment > 20 deg off the arcade's) 11 with the aim off -> 65 with it. Every drawn finger / thumb bone takes the
        // arcade's own pose relative to the arcade hand, (D_hand x bind_hand)^-1 x D x bind, under the drawn hand: the
        // arcade's hand-local finger pose, on the hand Contact / HandSep placed. 10003 1-9:d001: thumb 65 -> 0, the drawn thumb
        // near its index on as many frames as the arcade's own (thumb_near 5444; arcade FK 5491, per member within 12).
        // No finger scale here (ArcDance.LoadScale gives SIFAS's fingers the .arcs scale as a localScale): the outfit's finger
        // bones sit 5-15 deg (thumbs 48-55) off the arcade bind axes the scale is given in, relative to the hand, so a
        // localScale cannot carry it (it is a shear on the outfit's axes). Projected as LoadScale does, it stretched segments
        // whose length the arcade keeps (10003 c4 Middle3 2.61 cm -> up to 3.30) and selfpalm_added 791 -> 2654 / 5958;
        // without it the drawn joints are within 0.05 cm (median, p95 0.4-0.5) of the arcade's scaled ones.
        // -arcoutfingers 0 (test aid): copied as before; thumb: the thumbs only.
        var fo = ArcDance.Arg("-arcoutfingers");
        if (fo != "0")
        {
            var fi = new List<int>(); var fh = new List<object>(); var hh = new List<object>(); var hi = new List<int>();
            for (int i = 0; i < rtA.Length; i++)
            {
                var nm = rtS[i].name; int h = nm.IndexOf("Hand");
                if (h < 0 || nm.EndsWith("Hand") || (fo == "thumb" && !nm.Contains("Thumb"))) continue;
                string hn = nm.Substring(0, h + 4); int j = System.Array.FindIndex(rtS, x => x.name == hn);
                if (j < 0) continue;
                object a = ArcDance.DriveHandle(rtS[i]), b = ArcDance.DriveHandle(rtS[j]);
                if (a == null || b == null) continue;
                fi.Add(i); fh.Add(a); hh.Add(b); hi.Add(j);
            }
            if (fi.Count > 0) { rtFi = fi.ToArray(); rtFh = fh.ToArray(); rtFhh = hh.ToArray(); rtFhi = hi.ToArray(); }
            Debug.Log("[ARCOUT] member " + slotN + ": " + fi.Count + " finger / thumb bones as the arcade's own hand-local pose");
        }
        for (int i = 0; i < rtA.Length; i++)
        {
            Quaternion rest, al;
            if (!ArcDance.RestAlign(rtS[i], out rest, out al)) continue;
            var k = Quaternion.Inverse(rest) * Quaternion.Inverse(al) * rtBind[i];
            float d = Quaternion.Angle(rtS[i].rotation * rtK[i], rtS[i].rotation * k);
            if (d > worst) { worst = d; wn = rtS[i].name; }
            rtK[i] = k; n++;
        }
        if (n > 0) Debug.Log("[ARCOUT] member " + slotN + ": " + n + " bones on the arcade dance's own align, largest change " + worst.ToString("F1") + " deg (" + wn + ")");
        // arm twist helpers on the arcade dance: its own kata_02 / arm_05 (SIFAS ArmRoll / ForeArmRoll in the .arcd)
        int nh = 0;
        if (twSp != null)
            for (int j = 0; j < 4; j++)
            {
                if (twSp[j] == null) continue;
                twDp[j] = ArcDance.DriveHandle(twSp[j]); twDr[j] = ArcDance.DriveHandle(twSr[j]);
                if (twDp[j] == null || twDr[j] == null) twDp[j] = twDr[j] = null; else nh++;
            }
        // and their own tracks where the dance has the sidecar (cNN.arct): those helpers no longer follow the ratios
        int nt = 0;
        if (twH != null)
        {
            twM = ArcDance.MemberHandle(sifHips);
            var rows = twH.Select(t => ArcDance.TwistRow(twM, t.name)).ToArray();
            nt = rows.Count(x => x >= 0);
            if (nt > 0) twRow = rows;
        }
        int nr = twH != null ? twSrc.Count(x => x >= 0) : 0;
        Debug.Log("[ARCOUT] member " + slotN + ": arm twist helpers " + nr + (nh == 4 ? ", from the arcade dance" : nh > 0 ? ", " + nh + " of 4 from the arcade dance, the rest from SIFAS" : ", from the SIFAS roll bones")
            + (nt > 0 ? "; " + nt + " of " + twH.Length + " on the dance's own tracks" : ""));
    }

    // LiveMemberScaling (LiveEffects) scales the SIFAS member's Move node; the outfit hangs under the slot, above Move, so it
    // takes the same scale change (before: a scaled member had a scaled SIFAS head on an unscaled arcade body)
    Transform sifMove; Vector3 move0, rootScale0;
    void MoveScale()
    {
        if (sifMove == null) return;
        var s = sifMove.localScale;
        root.localScale = new Vector3(rootScale0.x * s.x / Mathf.Max(1e-6f, move0.x), rootScale0.y * s.y / Mathf.Max(1e-6f, move0.y), rootScale0.z * s.z / Mathf.Max(1e-6f, move0.z));
    }

    // Second pass after LiveEffects (order 0: PortMemberIK's arm / hand IK and LiveMemberScaling move the SIFAS member after
    // this component's own LateUpdate at -590, which must stay early for ArcSwing / FaceRig / SwingSim): the outfit follows
    // the member's final pose of this frame. The same pose gives the same result, so without IK / scaling nothing changes.
    static readonly List<ArcHd> late = new List<ArcHd>();
    // An extra slot (AddSlots: Sarah / Leah on 1380) is a copy of a donor member, and its renderers shared that member's
    // materials: the stage's ambient / rim tracks for that member are the only lighting the copy gets (no track drives a
    // slot the donor MV did not have), but on one shared material the rim hold (ArcDance.RimFix: rim strength by the
    // camera's distance to the nearest renderer using it) dimmed or lit all three girls by whichever stood closest. Each
    // extra slot draws with its own copy, which takes the donor member's track values every frame after LiveEffects.
    static readonly Dictionary<int, int> extraOf = new Dictionary<int, int>();   // extra slot -> the donor slot it copies (this MV)
    static readonly List<KeyValuePair<Material, Material>> mirrors = new List<KeyValuePair<Material, Material>>();
    Material Mirror(Material src, int slotNo)
    {
        if (src == null) return null;
        var m = new Material(src) { name = src.name + " (slot " + slotNo + ")" };
        made.Add(m); mirrors.Add(new KeyValuePair<Material, Material>(src, m));
        return m;
    }

    internal static void LatePass()
    {
        for (int i = mirrors.Count - 1; i >= 0; i--)
        {
            var p = mirrors[i];
            if (p.Key == null || p.Value == null) { mirrors.RemoveAt(i); continue; }
            p.Value.CopyPropertiesFromMaterial(p.Key);
        }
        foreach (var c in late)
        {
            if (c == null || c.root == null || c.director == null || c.rtA == null) continue;
            c.LateDiag();
            c.MoveScale();
            c.Retarget(); c.ContactAnchors();
            if (!c.headArc) c.SeatSifHead();
        }
    }

    // -arcoutdiag <t> (test aid), from t every 0.5 s: what the early pass left for the late one (worst bone off the member's
    // final pose, deg; neck seam, cm; SIFAS Move scale vs outfit scale), and the culling layers of SIFAS head and outfit
    double lateNext = -1;
    void LateDiag()
    {
        float at; var a = ArcDance.Arg("-arcoutdiag");
        if (a == null || !float.TryParse(a, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out at) || director.time < at || director.time < lateNext) return;
        lateNext = director.time + 0.5;
        float worst = 0f; string wn = "-";
        var legs = rtLeg != null ? new HashSet<int>(rtLeg) : new HashSet<int>();
        for (int i = 0; i < rtA.Length; i++) { if (legs.Contains(i)) continue; float d = Quaternion.Angle(rtA[i].rotation, rtS[i].rotation * rtK[i]); if (d > worst) { worst = d; wn = rtS[i].name; } }
        var hr = sifHead.GetComponentsInChildren<Renderer>(true).FirstOrDefault(); var orr = root.GetComponentsInChildren<Renderer>(true).FirstOrDefault();
        Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "[ARCOUTLATE] member {0} t={1:F2} before late pass: worst bone {2:F2} deg ({3}), neck seam {4:F2} cm, Move scale y {5:F4}, outfit scale ratio {6:F4}; layers SIFAS head {7} outfit {8} culled {9}",
            slotN, director.time, worst, wn, 100f * Vector3.Distance(sifHead.position, arcHead.position),
            sifMove != null ? sifMove.localScale.y / Mathf.Max(1e-6f, move0.y) : 1f, root.localScale.y / Mathf.Max(1e-6f, rootScale0.y),
            hr != null ? LayerMask.LayerToName(hr.gameObject.layer) : "-", orr != null ? LayerMask.LayerToName(orr.gameObject.layer) : "-", PortCulling.IsCulled(slotN)));
    }

    void Retarget()
    {
        // scale = SIFAS / arcade hips height, so the rest heights match; raised by the outfit's shoe sole as the arcade does
        arcHips.position = sifHips.position + Vector3.up * (soleLift * root.lossyScale.y);
        if (!rtArc) ArcK();
        // in hierarchy order, so a spine / leg bone driven as the arcade's own pose (rtSpD) is set before the bones under it
        if (rtSpD == null) for (int i = 0; i < rtA.Length; i++) rtA[i].rotation = rtS[i].rotation * rtK[i];
        else for (int i = 0; i < rtA.Length; i++) rtA[i].rotation = rtSpD[i] != null ? ArcDance.HandleCur(rtSpD[i]) * rtBind[i] : rtS[i].rotation * rtK[i];
        // fingers in hierarchy order (rtA is), each under its drawn hand as the arcade's own hand-local pose
        if (rtFi != null)
            for (int j = 0; j < rtFi.Length; j++)
            {
                int i = rtFi[j], h = rtFhi[j];
                rtA[i].rotation = rtA[h].rotation * Quaternion.Inverse(ArcDance.HandleCur(rtFhh[j]) * rtBind[h]) * ArcDance.HandleCur(rtFh[j]) * rtBind[i];
            }
        // -arcoutdirect <part> (test aid): bones whose name contains <part> are driven straight from the arcade dance data
        // (D * arcade bind), not copied through the SIFAS rig
        var dp = ArcDance.Arg("-arcoutdirect");
        if (dp != null) for (int i = 0; i < rtA.Length; i++) { Quaternion d; if (dp.Split(',').Any(x => rtS[i].name.Contains(x)) && ArcDance.ArcCur(rtS[i], out d)) rtA[i].rotation = d * rtBind[i]; }
        if (spH != null && arcSpine != null)
        {
            arcSpine.localPosition = arcSpineLocal;
            var d = ArcDance.SpineDir(spH);
            if (d != Vector3.zero) { var hp = arcHips.position; var rig = arcSpine.position - hp; arcSpine.position = hp + Quaternion.FromToRotation(rig, d) * rig; }
        }
        Twist();
    }

    // ArcDance.Contact under this outfit (ArcDance.OutfitArms), after the final retarget of the frame: the drawn arm's upper-arm
    // and forearm vectors in the SIFAS Arm / ForeArm frames (the outfit copies those rotations x K, so they stay fixed), for
    // Contact's solve of the drawn arm next frame. Arcade dances only (rtArc; on a SIFAS dance Contact does not run).
    object ctH; Transform[] ctA; bool ctInit;
    void ContactAnchors()
    {
        if (!rtArc) return;
        if (!ctInit)
        {
            ctInit = true; ctH = ArcDance.MemberHandle(sifHips);
            ctA = new[] { "Bip001_LeftArm", "Bip001_LeftForeArm", "Bip001_LeftHand", "Bip001_RightArm", "Bip001_RightForeArm", "Bip001_RightHand" }.Select(ArcNode).ToArray();
            if (ctA.Any(x => x == null)) ctA = null;
            if (ctH != null && dumpChest != null)
            {
                // -arcdumprig: the drawn body for measure/compare (sweep.py load_outfit): every outfit arm / hand bone under its
                // SIFAS name (Bip001_<name>), the torso for the chest check as Chest:<SIFAS name> (arcade Spine1 = the chest
                // joint as SIFAS Spine2, arcade Spine below it as SIFAS Spine1, the chest front points as the breast tips), and
                // the drawn head / hips as Outfit*. The legs too (UpLeg / Leg / Foot / Toe, same names on both rigs): rtLeg draws
                // the arcade's own UpLeg / Leg pose, so a check on the hidden SIFAS legs (flick / step) scored what is not shown
                var src = new List<Transform>(); var dst = new List<string>();
                foreach (var x in nodes)
                {
                    if (x == null || !x.name.StartsWith("Bip001_")) continue;
                    var sn = x.name.Substring(7);
                    if ((sn.StartsWith("Left") || sn.StartsWith("Right")) && (sn.Contains("Arm") || sn.Contains("Hand") || sn.Contains("Shoulder")
                        || sn.Contains("Leg") || sn.Contains("Foot") || sn.Contains("Toe"))) { src.Add(x); dst.Add(sn); }
                }
                src.AddRange(new[] { ArcNode("Bip001_Spine"), ArcNode("Bip001_Spine1"), ArcNode("Bip001_Neck"), dumpChest[0], dumpChest[1], ArcNode("Bip001_Hips"), arcHead });
                dst.AddRange(new[] { "Chest:Spine1", "Chest:Spine2", "Chest:Neck", "Chest:LeftBreast_End_Dyna", "Chest:RightBreast_End_Dyna", "OutfitHips", "OutfitHead" });
                if (src.All(x => x != null)) ArcDance.OutfitDumpPoints(ctH, src.ToArray(), dst.ToArray());
                else Debug.LogWarning("[ARCHD] member " + slotN + ": -arcdumprig outfit points incomplete, not dumped");
            }
        }
        if (ctH != null && ctA != null) ArcDance.OutfitArms(ctH, ctA, ArcDance.Arg("-arcdumprig") != null);
    }

    // -arcdumprig: the drawn chest front for sweep.py's chest check, at bind. SIFAS's check builds the torso from its breast
    // tips; the arcade skeleton has none, so on each side a ray is cast backwards (-forward) at the SIFAS breast tip's side
    // and height from the hips onto the outfit's skinned meshes (skinned exactly as drawn). The first surface hit from the
    // front is where the drawn body's front is at that point. It is kept as a child of the chest joint (Bip001_Spine1).
    // (The most forward chest vertex on each side, tried first, landed on the d001 bow at the midline, 3.2 cm apart.)
    Transform[] dumpChest;
    void MakeDumpChest()
    {
        var ch = ArcNode("Bip001_Spine1"); if (ch == null || arcHips == null || sifHips == null) return;
        var all = sifHips.GetComponentsInChildren<Transform>(true);
        var tips = new[] { all.FirstOrDefault(x => x.name == "LeftBreast_End_Dyna"), all.FirstOrDefault(x => x.name == "RightBreast_End_Dyna") };
        if (tips[0] == null || tips[1] == null) { Debug.LogWarning("[ARCHD] member " + slotN + ": no SIFAS breast tips, no chest front for -arcdumprig"); return; }
        Vector3 R = root.right, U = root.up, F = root.forward;
        var org = new Vector3[2]; var hit = new float[] { float.MaxValue, float.MaxValue };
        for (int s = 0; s < 2; s++)
        {
            var d = tips[s].position - sifHips.position;
            org[s] = arcHips.position + R * Vector3.Dot(d, R) + U * Vector3.Dot(d, U) + F * 1f;   // 1 m in front, cast along -F
        }
        foreach (var smr in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            var mesh = smr.sharedMesh; var bones = smr.bones; if (mesh == null || bones == null || bones.Length == 0) continue;
            var v = mesh.vertices; var bw = mesh.boneWeights; var bp = mesh.bindposes; var tri = mesh.triangles;
            if (bw.Length != v.Length) continue;
            var m = new Matrix4x4[bones.Length];
            for (int b = 0; b < bones.Length; b++) m[b] = bones[b] != null ? bones[b].localToWorldMatrix * bp[b] : Matrix4x4.zero;
            var p = new Vector3[v.Length];
            for (int k = 0; k < v.Length; k++)
            {
                var w = bw[k]; var q = Vector3.zero;
                if (w.weight0 > 0f) q += w.weight0 * m[w.boneIndex0].MultiplyPoint3x4(v[k]);
                if (w.weight1 > 0f) q += w.weight1 * m[w.boneIndex1].MultiplyPoint3x4(v[k]);
                if (w.weight2 > 0f) q += w.weight2 * m[w.boneIndex2].MultiplyPoint3x4(v[k]);
                if (w.weight3 > 0f) q += w.weight3 * m[w.boneIndex3].MultiplyPoint3x4(v[k]);
                p[k] = q;
            }
            for (int i = 0; i + 2 < tri.Length; i += 3)
                for (int s = 0; s < 2; s++)
                {
                    float tt = RayTri(org[s], -F, p[tri[i]], p[tri[i + 1]], p[tri[i + 2]]);
                    if (tt > 0f && tt < hit[s]) hit[s] = tt;
                }
        }
        if (hit[0] == float.MaxValue || hit[1] == float.MaxValue) { Debug.LogWarning("[ARCHD] member " + slotN + ": no chest front hit for -arcdumprig"); return; }
        dumpChest = new Transform[2];
        var lp = new Vector3[2];
        for (int s = 0; s < 2; s++)   // [0] at the SIFAS left breast tip, [1] at the right
        {
            var t = new GameObject(s == 0 ? "ArcDumpChestL" : "ArcDumpChestR").transform;
            t.SetParent(ch, false); t.position = org[s] - F * hit[s]; dumpChest[s] = t; lp[s] = t.localPosition;
        }
        Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[ARCHD] member {0}: -arcdumprig chest front L {1} R {2} (chest joint local), {3:F1} cm apart, {4:F1} / {5:F1} cm in front of the SIFAS breast tips",
            slotN, lp[0].ToString("F3"), lp[1].ToString("F3"), 100f * Vector3.Distance(dumpChest[0].position, dumpChest[1].position),
            100f * Vector3.Dot(dumpChest[0].position - arcHips.position - (tips[0].position - sifHips.position), F), 100f * Vector3.Dot(dumpChest[1].position - arcHips.position - (tips[1].position - sifHips.position), F)));
    }
    // Moller-Trumbore: distance along d (unit) from o to triangle abc, -1 if missed (both faces count)
    static float RayTri(Vector3 o, Vector3 d, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 e1 = b - a, e2 = c - a, pv = Vector3.Cross(d, e2); float det = Vector3.Dot(e1, pv);
        if (Mathf.Abs(det) < 1e-12f) return -1f;
        float inv = 1f / det; var tv = o - a; float u = Vector3.Dot(tv, pv) * inv; if (u < 0f || u > 1f) return -1f;
        var qv = Vector3.Cross(tv, e1); float w = Vector3.Dot(d, qv) * inv; if (w < 0f || u + w > 1f) return -1f;
        return Vector3.Dot(e2, qv) * inv;
    }

    // ids of the members a borrowed-stage song (stage.txt) plays as arcade HD girls on stand-in bodies (hd/c<id>_*.arch), when
    // played from the song list (no -archd). Empty otherwise. ArcDance leaves them out of its world scale.
    public static HashSet<int> HdIds()
    {
        var ids = new HashSet<int>();
        var arc = ArcDance.DanceDir;
        if (!string.IsNullOrEmpty(ArcDance.Arg("-archd")) || string.IsNullOrEmpty(arc) || !File.Exists(Path.Combine(arc, "stage.txt"))) return ids;
        var dir = Path.Combine(arc, "hd");
        if (Directory.Exists(dir)) foreach (var id in ArchIds(dir)) ids.Add(id);
        return ids;
    }

    // ---- Saint Snow outfits per song (notes/arcade_coverage/saintsnow/NOTES.md) ----
    // A song's hd folder holds one .arch per girl and outfit, c<file id>_<series>.arch (the girl's dance and face baked in, so
    // one per song). The arcade dresses Sarah and Leah in any of their cards on any song they sing (card table: d200, d217,
    // d260), so every song has all three. File ids below 111 are stand-in slots (the Saint Snow-only songs, Sarah on the lower
    // id), 111+ the girls themselves (91380). HdGirl: the girl (111 Sarah, 112 Leah) a file id plays.
    public static int HdGirl(string hdDir, int fileId)
    {
        var ids = ArchIds(hdDir).Distinct().OrderBy(x => x).ToList();
        if (ids.Count == 0 || ids[0] >= 111) return fileId;
        int k = ids.IndexOf(fileId); return k >= 0 ? 111 + k : fileId;
    }
    // the series of a file id in a song's hd folder, in series order
    public static List<string> HdSeries(string hdDir, int fileId)
    {
        var pre = string.Format("c{0:00}_", fileId);
        return Directory.Exists(hdDir) ? Directory.GetFiles(hdDir, pre + "*.arch").Select(f => Path.GetFileNameWithoutExtension(f).Substring(pre.Length)).OrderBy(s => s, System.StringComparer.Ordinal).ToList() : new List<string>();
    }
    public static string HdDirOf(int live) { return Path.Combine(Path.Combine(Path.Combine(GameDir.Root, "Arcade"), live.ToString()), "hd"); }
    // the outfits an arcade girl (111 / 112) can wear on a song: the series of her file id there (deck, suit popup)
    public static List<string> HdOutfitsOf(int live, int girl)
    {
        var dir = HdDirOf(live); if (!Directory.Exists(dir)) return new List<string>();
        foreach (var id in ArchIds(dir).Distinct()) if (HdGirl(dir, id) == girl) return HdSeries(dir, id);
        return new List<string>();
    }
    // the file a girl plays: the deck's pick (OutfitChoices: ArcHd.Override from the deck, -arcoutfit <girl>:<series>) when the
    // song has it, else the song's default (MvDeckUi.ArcDefaultOf: the arcade's own outfit of the song, else her first series)
    static string HdFile(string dir, int fileId)
    {
        var have = HdSeries(dir, fileId);
        if (have.Count == 0) return null;
        int girl = HdGirl(dir, fileId), live; string ser, why;
        if (OutfitChoices().TryGetValue(girl, out ser) && have.Contains(ser)) why = "picked";
        else
        {
            if (ser != null) Debug.LogWarning("[ARCHD] member " + girl + ": outfit " + ser + " not exported for this song (has " + string.Join(",", have.ToArray()) + ")");
            ser = int.TryParse(Path.GetFileName(Path.GetDirectoryName(Path.GetFullPath(dir))), out live) ? MvDeckUi.ArcDefaultOf(live, have) : have[0];
            why = "song default";
        }
        if (have.Count > 1) Debug.Log("[ARCHD] member " + girl + " (file id " + fileId + "): outfit " + ser + " (" + why + ", of " + string.Join(",", have.ToArray()) + ")");
        return Path.Combine(dir, string.Format("c{0:00}_{1}.arch", fileId, ser));
    }

    static IEnumerable<int> ArchIds(string dir)
    {
        foreach (var f in Directory.GetFiles(dir, "c*_*.arch").OrderBy(x => x))
        {
            var n = Path.GetFileName(f); int id;
            if (int.TryParse(n.Substring(1, n.IndexOf('_') - 1), out id)) yield return id;
        }
    }

    static readonly string RimArg = ArcDance.Arg("-archdrim");   // null: white (neutral); "sifas": the SIFAS mask; "black": test, no rim
    static readonly bool RimNeutral = RimArg != "sifas";

    // Arcade outline (round3/outline_fix.md): arcade outfit meshes get the arcade's own outline (Hidden/SifasMV/ArcOutline, the
    // outline_3 program of ll3.exe's ModelOutlineRenderer) instead of AS/Member's OUTLINE pass, whose width (COLOR.x) is set to 0
    // for them. Line colour and width weight are the arcade vertex colours (<outfit>/vcol.bin, hd_chars/scripts/out_vcol.py);
    // meshes without them keep the SIFAS outline.
    static Material arcLineMat;
    static bool arcLineHooked;
    static readonly int ArcLineParamId = Shader.PropertyToID("_ArcLineParam");
    // vLineParam3 per frame (FUN_1400d2540 -> FUN_1402fd1c0): the character's line parameters (FUN_1400d1ef0: 1920, 1080, 2, 1.5,
    // 0.5, 0.2, 1, 1) with x, y halved and w divided by tan(camera field +0x420, the full vertical field of view: FUN_140306ce0
    // builds the frustum from tan(+0x420 * 0.5))
    static void ArcLineCam(Camera c)
    {
        if (c == null) return;
        Shader.SetGlobalVector(ArcLineParamId, new Vector4(960f, 540f, 2f, 1.5f / Mathf.Tan(c.fieldOfView * Mathf.Deg2Rad)));
        // depth in arcade units: the outline_3 VS divides vLineParam3.w by the view depth of the arcade's own model (mWV, the
        // girl at arcade size); ours stands scaled by her root's world scale (c.scale, ~1.04: ArcDance.UnitScale / the hips
        // ratio), so the view depth is divided by it
        for (int i = lineDepth.Count - 1; i >= 0; i--)
        {
            var e = lineDepth[i];
            if (e.Key == null || e.Value == null) { lineDepth.RemoveAt(i); continue; }
            e.Key.SetFloat(ArcLineDepthId, 1f / Mathf.Max(1e-6f, e.Value.lossyScale.y));
        }
        if (!lineDepthLogged && lineDepth.Count > 0 && Time.timeSinceLevelLoad > 5f)
        {
            lineDepthLogged = true;
            Debug.Log("[ARCHD] outline depth: view depth / " + string.Join(", ", lineDepth.Select(e => e.Value.lossyScale.y.ToString("F4")).Distinct().ToArray()) + " (" + lineDepth.Count + " outline materials)");
        }
    }
    static bool lineDepthLogged;
    static readonly int ArcLineDepthId = Shader.PropertyToID("_ArcLineDepth");
    static readonly List<KeyValuePair<Material, Transform>> lineDepth = new List<KeyValuePair<Material, Transform>>();
    static Material ArcLineMaterial()
    {
        if (arcLineMat != null) return arcLineMat;
        var sh = Resources.Load<Shader>("Shaders/ArcOutline") ?? Shader.Find("Hidden/SifasMV/ArcOutline");
        if (sh == null) { Debug.LogError("[ARCHD] outline: no ArcOutline shader"); return null; }
        arcLineMat = new Material(sh) { name = "ArcOutline" };
        if (!arcLineHooked) { Camera.onPreCull += ArcLineCam; arcLineHooked = true; }
        return arcLineMat;
    }
    // Meshes the arcade draws without an outline (notes/overnight/agents_1208/outol.md item 1): the ModelOutlineRenderer ctor
    // FUN_1402fcd60 clears the enable bit of every material whose runtime +0x38 == 1, and its filter (vtable 74a8d8 slot 1 =
    // 2fd400) tests that bit by the draw's material index (draw item +0x52 = BML DRAW +8, FUN_140342b80). FUN_140341140 (mad
    // apply, run in the model load FUN_1402e5370 before the renderer exists) writes material +0x38 = mad material record byte
    // +0x28 (the material type) when record +8 bit 0 is set. arcshade.json keeps both per .arch mesh ("type", "m8").
    // 1119 meshes of 306 of the 648 outfits (mostly the "B" / "C" layers: topsB_mt, btmsB_mt, legsB_mt ...) are type 1. They get
    // neither the arcade outline nor AS/Member's hull.
    // Type 2 (blended) materials get none either (rig 12-08, notes/overnight/agents_1208/rig.md): an olhook capture of 90001 with
    // Hanayo in d008 drew the outline_3 program only for her type-0 meshes; btmsC / topsC / acceB / fur (type 2, record +8 bit 0
    // set, so +0x38 = 2) were drawn in colour and never outlined. All 1970 type-2 meshes of the 648 outfits have bit 0 set and
    // all type-0 meshes have it clear, so the rule is "+0x38 != 0". Their outline was an opaque inverted hull seen through the
    // translucent lace (Hanayo d008's grey "lining" under the skirt).
    [System.Serializable] class LineTypeRec { public int type, m8; }
    [System.Serializable] class LineTypeFile { public LineTypeRec[] meshes; }
    static bool[] ArcLineOff(string dir, string file, int expect)
    {
        // the same file ArcShade reads: <arch name>.arcshade.json in a song's hd folder, else <outfit>/arcshade.json
        var f = Path.Combine(dir, Path.GetFileNameWithoutExtension(file) + ".arcshade.json");
        if (!File.Exists(f)) f = Path.Combine(dir, "arcshade.json");
        if (!File.Exists(f)) { Debug.LogWarning("[ARCHD] outline: no " + f + ": outline on every mesh (material types unknown)"); return null; }
        LineTypeFile lf;
        try { lf = JsonUtility.FromJson<LineTypeFile>(File.ReadAllText(f)); }
        catch (System.Exception e) { Debug.LogError("[ARCHD] outline: " + f + ": " + e.Message + ": outline on every mesh"); return null; }
        if (lf == null || lf.meshes == null || lf.meshes.Length != expect) { Debug.LogError("[ARCHD] outline: " + f + ": " + (lf == null || lf.meshes == null ? 0 : lf.meshes.Length) + " meshes, .arch has " + expect + ": outline on every mesh"); return null; }
        var off = new bool[expect];
        for (int i = 0; i < expect; i++) { var m = lf.meshes[i]; off[i] = m != null && m.type != 0 && (m.m8 & 1) != 0; }
        return off;
    }
    // <arch name>.vcol.bin in a song's hd folder (several models there: Saint Snow's costumes; 12-16 tester: Sarah / Leah had no
    // outline, the folder had no vcol.bin), else <outfit>/vcol.bin, as ArcLineOff / ReadSkin8: per .arch mesh (same order) the
    // arcade u8x4 vertex colours, null where the file has none
    static Color32[][] ReadVcol(string dir, string file, int expect)
    {
        var f = Path.Combine(dir, Path.GetFileNameWithoutExtension(file) + ".vcol.bin");
        if (!File.Exists(f)) f = Path.Combine(dir, "vcol.bin");
        if (!File.Exists(f)) { Debug.LogWarning("[ARCHD] outline: no " + f + ", SIFAS outline kept"); return null; }
        // any read error (a cut in a name, a count or the header: S / Cnt / ReadInt32 throw) only drops the arcade outline,
        // never the outfit (hd audit 2026-11-30 #4: inside Build's try it discarded the whole outfit)
        try { return ReadVcol0(f, expect); }
        catch (System.Exception e) { Debug.LogError("[ARCHD] " + f + ": " + e.GetType().Name + ": " + e.Message + ", SIFAS outline kept"); return null; }
    }
    static Color32[][] ReadVcol0(string f, int expect)
    {
        using (var r = new BinaryReader(PackedFile.OpenRead(f), System.Text.Encoding.ASCII))
        {
            if (new string(r.ReadChars(4)) != "AVC1" || r.ReadInt32() != 1) { Debug.LogError("[ARCHD] bad " + f); return null; }
            int n = r.ReadInt32();
            if (n != expect) { Debug.LogError("[ARCHD] " + f + ": " + n + " meshes, .arch has " + expect); return null; }
            var res = new Color32[n][];
            for (int i = 0; i < n; i++)
            {
                S(r); int nv = Cnt(r);
                if (nv == 0) continue;
                // Cnt bounds the count by the bytes left, not by its 4 bytes per colour: a short file only drops the vertex colours
                // (it threw inside Build and dropped the whole outfit, audit 2026-11-28 #32)
                if (4L * nv > r.BaseStream.Length - r.BaseStream.Position) { Debug.LogError("[ARCHD] " + f + ": truncated, SIFAS outline kept"); return null; }
                var b = r.ReadBytes(nv * 4); var c = new Color32[nv];
                for (int k = 0; k < nv; k++) c[k] = new Color32(b[4 * k], b[4 * k + 1], b[4 * k + 2], b[4 * k + 3]);
                res[i] = c;
            }
            return res;
        }
    }

    bool Build(string file, int slotNo, Transform slotT)
    {
        slot = slotT; slotN = slotNo;
        var swT = System.Diagnostics.Stopwatch.StartNew(); long msTex = 0, msMesh = 0, msAnim = 0;   // [ARCHD] ... load ms (LOAD_SURVEY item 2)
        var all = slot.GetComponentsInChildren<Transform>(true);
        sifHips = all.FirstOrDefault(x => x.name == "Hips" && x.parent != null && x.parent.name == "Hips_Position") ?? all.FirstOrDefault(x => x.name == "Hips");
        sifHead = sifHips != null ? sifHips.GetComponentsInChildren<Transform>(true).FirstOrDefault(x => x.name == "Head") : null;
        var body = slot.GetComponentsInChildren<SkinnedMeshRenderer>(true).FirstOrDefault(x => x.name == "Body");
        if (sifHips == null || sifHead == null || body == null) { Debug.LogError("[ARCHD] member " + slotNo + ": no Hips / Head / Body"); return false; }
        bool unlit = ArcDance.Arg("-archdmat") == "unlit";
        var mat = body.sharedMaterial;
        if (unlit) { var sh = Shader.Find("Unlit/Texture"); if (sh != null) { mat = new Material(sh); made.Add(mat); } }
        else if (extraOf.ContainsKey(slotNo)) mat = Mirror(mat, slotNo);

        root = new GameObject("ArcHD_" + Path.GetFileNameWithoutExtension(file)).transform;
        root.SetParent(slot, false);
        var dir = Path.GetDirectoryName(file);
        // the file is read once, on a worker (ArchJob: mesh data parsed, textures decoding); the header and the dance are read
        // here from the bytes it kept (SplitStream), the meshes made from its arrays. Without a usable job (-archdmeshload main,
        // a worker error): the file itself, as before.
        long tw = swT.ElapsedMilliseconds;
        var ld = TakeArch(file, HeadArc(2, rt, ArcDance.Arg("-archdhead")));
        msMeshWait = swT.ElapsedMilliseconds - tw;
        ArchMeshes am = ld != null && ld.err == null ? ld.am : null;
        if (ld != null && ld.err != null) Debug.LogError("[ARCHD] outfit file " + file + ": " + ld.err + ", read on the main thread");
        try
        {
        using (var r = new BinaryReader(am != null ? (Stream)new SplitStream(ld) : PackedFile.OpenRead(file), System.Text.Encoding.ASCII))
        {
            int ver = new string(r.ReadChars(4)) == "ARCH" ? r.ReadInt32() : 0;
            if (ver < 1 || ver > 3) { Debug.LogError("[ARCHD] bad file " + file); DropRoot(); return false; }
            // arcade outfit (rt): -archdhead on the command line wins, else the "Head & hair" setting (MvSettings.ArcadeHead, Style)
            var hdArg = ArcDance.Arg("-archdhead");
            headArc = HeadArc(ver, rt, hdArg);
            var headSrc = slot.GetComponentsInChildren<Renderer>(true).FirstOrDefault(x => x.name == "Hair");
            var headMat = headSrc != null && !unlit ? (extraOf.ContainsKey(slotNo) ? Mirror(headSrc.sharedMaterial, slotNo) : headSrc.sharedMaterial) : mat;
            // AS/Member's outline pass reads the vertex colour (Hidden_AS_Member_Outline: COLOR.x outline width, COLOR.y depth push
            // (1-y)*0.0007, MAIN pass shades when COLOR.z < 0.1). Arcade meshes carry no SIFAS colours, so Unity's white gave every
            // arcade part the widest outline and no push: the hull won the depth test through the two-layer coats (dark specks,
            // round3/spots.md). They take the member's own SIFAS mesh mean (body for the outfit, hair for the head part), blue 1.
            bool setCol = !unlit;
            Color? bodyCol = setCol ? MeanCol(body.sharedMesh) : null;
            var hairSmr = headSrc as SkinnedMeshRenderer;
            Color? hairCol = setCol ? MeanCol(hairSmr != null ? hairSmr.sharedMesh : headSrc != null ? headSrc.GetComponent<MeshFilter>()?.sharedMesh : null) : null;
            if (setCol) Debug.Log("[ARCHD] member " + slotNo + " outline colour body " + bodyCol + " hair " + hairCol);
            int nn = Cnt(r);
            nodes = new Transform[nn];
            for (int i = 0; i < nn; i++)
            {
                var t = new GameObject(S(r)).transform;
                int par = r.ReadInt32();
                t.SetParent(par < 0 ? root : nodes[par], false);
                t.localPosition = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                t.localRotation = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                t.localScale = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                nodes[i] = t;
            }
            nodeBindL = nodes.Select(x => x.localRotation).ToArray();   // the file's bind (ArcBodyCheck: nodes without a bindpose)
            arcHips = nodes.First(x => x.name == "Bip001_Hips"); arcHead = nodes.First(x => x.name == "Bip001_Head");
            footL = nodes.FirstOrDefault(x => x.name == "Bip001_LeftFoot"); footR = nodes.FirstOrDefault(x => x.name == "Bip001_RightFoot");
            long t0 = swT.ElapsedMilliseconds;
            // textures: names now, decoded after the meshes, only those a built mesh shows (LoadTextures)
            int nt = Cnt(r);
            var tex = new Texture2D[nt]; var texUsed = new bool[nt]; var texName = new string[nt];
            for (int i = 0; i < nt; i++) texName[i] = S(r);
            var texOf = new List<KeyValuePair<Renderer, int>>();
            var shadeOf = ArcShade.On && !unlit ? new List<KeyValuePair<int, Renderer>>() : null;   // arcade costume shading (on; -arcshading 0 off)
            var efxOf = !unlit ? new List<KeyValuePair<int, Renderer>>() : null;   // arcade costume effects
            int nm = Cnt(r);
            var arcCols = !unlit ? ReadVcol(dir, file, nm) : null;
            var lineMat = arcCols != null ? ArcLineMaterial() : null;
            var lineOff = !unlit ? ArcLineOff(dir, file, nm) : null;   // type-1 / type-2 materials: no outline at all
            int lineOffN = 0;
            // one outline material per SIFAS material it is drawn beside (body / head, or an extra slot's mirror): it takes that
            // member's SIFAS ambient and tint (SifLight, ArcShade.cs), as AS/Member's own outline does
            var lineBy = new Dictionary<Material, Material>();
            int lined = 0, shown = 0;
            int verts = 0;
            // mesh data: parsed on a worker thread (ArchJob, usually started by PrefetchOutfits for every member at once); the
            // main thread only makes the Mesh objects from the ready arrays. -archdmeshload main: read here as before (A/B).
            long meshStart = r.BaseStream.Position;
            if (am != null && (am.ver != ver || am.hd != headArc || am.start != meshStart || am.m.Length != nm)) { Debug.LogError("[ARCHD] mesh parse " + file + " does not match the file header"); DropRoot(); return false; }   // same bytes: not expected
            BinaryReader rOld = null; int checkBad = 0, checkN = 0;
            if (MeshCheck && am != null) { rOld = new BinaryReader(PackedFile.OpenRead(file), System.Text.Encoding.ASCII); rOld.BaseStream.Position = meshStart; }
            var ds = new MeshData[nm]; var dOlds = new MeshData[nm];   // all first: the head part's skin decides what rides the arcade hair
            for (int i = 0; i < nm; i++) { ds[i] = am != null ? am.m[i] : ReadMesh(r, ver, headArc); dOlds[i] = rOld != null ? ReadMesh(rOld, ver, headArc) : null; }
            int skin8Read = ReadSkin8(ds, dir, file, nn), skin8N = 0;   // the arcade's full skin (8 influences) where the sidecar has it
            if (rOld != null) ReadSkin8(dOlds, dir, file, nn);
            if (!headArc) HideSifOrnaments(hairSmr, ds);   // before anything reads the SIFAS hair triangles (SetDownHeadAcce, MakeSifHair)
            var hairMove = headArc || HairAcceKeep ? null : HairJoints(ds, dir);
            if (!headArc && hairMove == null) { HairSwingJoints = new HashSet<Transform>(); HairJoints(ds, dir); }   // HairJoints sets HairSwingJoints
            if (!headArc) { SeatHead(ds, OutfitScale() / Mathf.Max(1e-6f, slot.lossyScale.y)); SeatNeck(ds, OutfitScale() / Mathf.Max(1e-6f, slot.lossyScale.y), dOlds); SeatFaceFront(ds, OutfitScale() / Mathf.Max(1e-6f, slot.lossyScale.y), dOlds, body, i => i >= 0 && i < nt ? TexFile(dir, texName[i]) : null); }
            SifHair sdHair = null; bool sdTried = false;   // audit 12-03: the set-down's SIFAS hair, reused for the hair-borne pieces
            if (!headArc && !HairAcceKeep)
            {   // head accessories onto the SIFAS hair (night G)
                var swSd = System.Diagnostics.Stopwatch.StartNew();
                sdHair = SetDownHeadAcce(ds, dir, body, OutfitScale() / Mathf.Max(1e-6f, slot.lossyScale.y), dOlds); sdTried = sdHair != null;
                Debug.Log("[ARCHD] member " + slotN + " setdown: " + swSd.ElapsedMilliseconds + " ms");
            }
            if (HairDump) DumpHairGeo(ds, headArc || HairAcceKeep ? HairJoints(ds, dir) : hairMove, body);
            int hairIsl = 0, hairVerts = 0, hairMeshes = 0, hairOn = 0, hairVOn = 0; SifHair sifHair = sdHair; bool sifHairTried = sdTried; HairCtx hairCtx = null;   // audit 12-03: sdHair
            for (int i = 0; i < nm; i++)
            {
                var d = ds[i];
                var dOld = dOlds[i];
                if (d.skip) continue;   // head part in the SIFAS-head mix: nothing is built
                if (hairMove != null && d.part == 0 && d.node < 0 && HairAcceHide)
                {
                    // outfit pieces that ride the arcade hair (Kotori d018's pansies on her braids): hidden with the arcade hair
                    int ni, nvh; var t2 = HairBorneCut(d, hairMove, out ni, out nvh);
                    if (t2 != null)
                    {
                        hairIsl += ni; hairVerts += nvh; hairMeshes++;
                        d = d.WithTri(t2); if (dOld != null) dOld = dOld.WithTri(t2);
                        if (t2.Length == 0) continue;
                    }
                }
                else if (hairMove != null && d.part == 0 && d.node < 0)
                {
                    // outfit pieces that ride the arcade hair: onto the SIFAS hair where it is near, else hidden (HairBorneAttach)
                    int[] pieceOf; var ps = HairBornePieces(d, hairMove, out pieceOf);
                    if (ps != null)
                    {
                        if (sifHair == null && !sifHairTried)
                        {
                            sifHairTried = true; sifHair = MakeSifHair(body, OutfitScale() / Mathf.Max(1e-6f, slot.lossyScale.y));
                            if (sifHair == null) Debug.LogWarning("[ARCHD] member " + slotNo + ": no SIFAS hair renderer, hair-borne pieces hidden");
                        }
                        int on = 0, off = 0, von = 0, voff = 0; var plog = new List<string>(); var clog = new List<string>();
                        if (sifHair != null)
                        {
                            var sh0 = sifHair; var dsAll = ds; var mv0 = hairMove;
                            System.Func<HairCtx> ctx = () => hairCtx ?? (hairCtx = MakeHairCtx(dsAll, mv0, sh0, body));
                            d = HairBorneAttach(d, ps, pieceOf, sifHair, ctx, plog, clog, HairAcceLog, out on, out off, out von, out voff);
                            if (dOld != null) { int o1, o2, o3, o4; dOld = HairBorneAttach(dOld, ps, pieceOf, sifHair, ctx, new List<string>(), null, false, out o1, out o2, out o3, out o4); }
                        }
                        else
                        {
                            off = ps.Count; foreach (var pq in ps) voff += pq.Length;
                            d = d.WithTri(KeepTri(d.tri, pieceOf, null)); if (dOld != null) dOld = dOld.WithTri(d.tri);
                        }
                        hairIsl += ps.Count; hairVerts += von + voff; hairMeshes++; hairOn += on; hairVOn += von;
                        Debug.Log("[ARCHD] member " + slotNo + " mesh " + d.name + ": " + ps.Count + " hair-borne pieces, " + on + " (" + von + " vertices) on the SIFAS hair, " + off + " (" + voff + " vertices) hidden");
                        if (HairAcceLog) for (int k = 0; k < plog.Count; k++) Debug.Log("[ARCHD]   piece " + k + ": " + plog[k]);
                        for (int k = 0; k < clog.Count; k++) Debug.Log("[ARCHD]   " + clog[k]);
                        if (d.tri.Length == 0) continue;
                    }
                }
                List<int[]> keptC;
                if (!headArc && sdHair != null && sdKeep.TryGetValue(i, out keptC) && d.node < 0)
                {   // C2: "hair differs" clusters kept at their arcade place, onto the nearest SIFAS hair bones (AttachKept)
                    string kInfo; d = AttachKept(d, keptC, sdHair, out kInfo);
                    if (dOld != null) { string o; dOld = AttachKept(dOld, keptC, sdHair, out o); }
                    Debug.Log("[ARCHD] member " + slotNo + " mesh " + d.name + ": hair-differs clusters at the arcade place: " + kInfo);
                }
                string name = d.name; int col = d.col, node = d.node, nv = d.nv, nsh = d.nsh, part = d.part;
                var vc = part == 1 || d.headX ? (hairCol ?? bodyCol) : bodyCol;
                var acol = arcCols != null ? arcCols[i] : null;
                if (acol != null && d.mid != null && acol.Length == nv - d.mid.Length / 2)
                {   // a split print (PrintSplit): the added vertices take their edge's mean colour (an edge may end at an earlier added one)
                    var e = new Color32[nv]; System.Array.Copy(acol, e, acol.Length);
                    for (int k = acol.Length; k < nv; k++) { Color32 p = e[d.mid[2 * (k - acol.Length)]], q = e[d.mid[2 * (k - acol.Length) + 1]]; e[k] = new Color32((byte)((p.r + q.r) / 2), (byte)((p.g + q.g) / 2), (byte)((p.b + q.b) / 2), (byte)((p.a + q.a) / 2)); }
                    acol = e;
                }
                var ac = lineMat != null && acol != null && acol.Length == nv ? acol : null;
                if (lineOff != null && lineOff[i])
                {   // the arcade draws this material without an outline: no arcade outline, and AS/Member's hull width 0 (COLOR.x)
                    ac = null; lineOffN++;
                    if (vc.HasValue) { var v0 = vc.Value; v0.r = 0f; vc = v0; } else vc = new Color(0f, 1f, 1f, 1f);
                }
                Vector4[] a4 = null;
                if (ac != null)
                {
                    // arcade outline: colours in TEXCOORD3 for ArcOutline; AS/Member's own hull gets width 0 (COLOR.x)
                    a4 = new Vector4[nv]; for (int k = 0; k < nv; k++) { var c = ac[k]; a4[k] = new Vector4(c.r / 255f, c.g / 255f, c.b / 255f, c.a / 255f); }
                    if (vc.HasValue) { var v0 = vc.Value; v0.r = 0f; vc = v0; } else vc = new Color(0f, 1f, 1f, 1f);
                }
                var mesh = MakeMesh(d, a4, vc, false);
                if (dOld != null)   // test: the same mesh made the old way (BinaryReader per value, the old setters), field by field
                {
                    var mo = MakeMesh(dOld, a4, vc, true);
                    var diff = MeshDiff(mesh, mo); checkN++;
                    if (diff != null) { checkBad++; Debug.Log("[ARCHD] meshcheck member " + slotNo + " mesh " + i + " " + name + ": differs (" + diff + ")"); }
                    Destroy(mo);
                }
                verts += nv;
                Renderer rend;
                var go = new GameObject(name);
                if (node < 0)
                {
                    bool u8 = Use8(d);
                    int nb = d.bones.Length, ne = u8 ? d.w8Nodes.Length : d.extra != null ? d.extra.Length : 0;
                    var bones = new Transform[nb + ne]; for (int k = 0; k < nb; k++) bones[k] = nodes[d.bones[k]];
                    for (int k = 0; k < ne; k++) bones[nb + k] = u8 ? nodes[d.w8Nodes[k]] : d.extra[k];   // the 5th..8th influences' bones (skin8), or SIFAS hair bones (hair-borne pieces)
                    if (u8) skin8N++;
                    go.transform.SetParent(root, false);
                    var smr = go.AddComponent<SkinnedMeshRenderer>();
                    smr.bones = bones; smr.rootBone = arcHips; smr.sharedMesh = mesh;
                    smr.quality = u8 ? SkinQuality.Auto : SkinQuality.Bone4; smr.updateWhenOffscreen = true;   // Auto: QualitySettings.skinWeights (Unlimited, ReadSkin8)
                    rend = smr;
                }
                else if (nsh > 0)
                {
                    // rigid mesh with morph targets (the face): bone-less SkinnedMeshRenderer under its node, like the SIFAS CombineFace
                    go.transform.SetParent(nodes[node], false);
                    var smr = go.AddComponent<SkinnedMeshRenderer>();
                    smr.sharedMesh = mesh; smr.updateWhenOffscreen = true;
                    rend = smr;
                    face = smr;
                }
                else
                {
                    go.transform.SetParent(nodes[node], false);
                    go.AddComponent<MeshFilter>().sharedMesh = mesh;
                    rend = go.AddComponent<MeshRenderer>();
                }
                made.Add(mesh); shown++;
                if (col >= 0 && col < nt) texUsed[col] = true;
                rend.sharedMaterial = part == 1 || d.headX ? headMat : mat;
                if (ac != null && rend.sharedMaterial != null)
                {
                    // second material on the one submesh: Unity draws the mesh again with it, after the main material's passes.
                    // Queue = the member material's (before the stage), as the arcade orders it (traced 2026-11-30, dumps
                    // notes/arcade_decomp/c/fxh_ol*.c): the outline is a custom renderer of the character's ModelRenderer
                    // (2ee8b0 from the character renderer d2650), drawn right after the character's meshes (2eed30); the
                    // character is submitted at Screen layer 8 sort 0x80 (key 0x80088008, d1ef0), the stage models at layer 8
                    // sort 0x80 too (Stage +0x318 = 0x8008, 25ed10; 0x81 only for stage 0x11, 25f1b0). Layer 8 sorts its
                    // passes ascending by sort << 40 + distance camera -> model bounds centre (35d840, 379af0, 2ee950):
                    // front to back, so stage parts behind the girl are drawn after her outline and do not show through
                    // it, as here. Under an arcade stage ArcStageOrder (night N) orders her whole list 0 (this outline with
                    // it) against the stage's per camera: the stage model's depth is its MDL sphere centre, not each part's.
                    // Not ported: the arcade clear colour (not traced).
                    var lsrc = rend.sharedMaterial; Material lm;
                    if (lsrc == null || !lineBy.TryGetValue(lsrc, out lm))
                    {
                        lm = new Material(lineMat) { name = "ArcOutline (" + (lsrc != null ? lsrc.name : "none") + ")" };
                        made.Add(lm); SifLight.Follow(lsrc, lm);
                        if (lsrc != null) lineBy[lsrc] = lm;
                        lineDepth.Add(new KeyValuePair<Material, Transform>(lm, root));
                    }
                    if (lsrc != null && lm.renderQueue != lsrc.renderQueue) lm.renderQueue = lsrc.renderQueue;
                    rend.sharedMaterials = new[] { lsrc, lm };
                    lined++;
                }
                if (col >= 0) texOf.Add(new KeyValuePair<Renderer, int>(rend, col));
                if (shadeOf != null) shadeOf.Add(new KeyValuePair<int, Renderer>(i, rend));
                if (efxOf != null) efxOf.Add(new KeyValuePair<int, Renderer>(i, rend));
                go.layer = body.gameObject.layer;
            }
            if (HairAcceLog && drifts.Count > 0)
            {
                if (isActiveAndEnabled) StartCoroutine(DriftCheck()); else Debug.LogWarning("[ARCHD] member " + slotNo + ": inactive, no hairacce drift check");
            }
            if (hairMove != null && hairMeshes > 0 && !HairAcceHide)
                Debug.Log("[ARCHD] member " + slotNo + ": " + hairIsl + " pieces (" + hairVerts + " vertices) of " + hairMeshes + " outfit meshes ride the arcade hair's swinging joints: "
                    + hairOn + " (" + hairVOn + " vertices) re-skinned onto the SIFAS hair, " + (hairIsl - hairOn) + " (" + (hairVerts - hairVOn) + " vertices) hidden, no SIFAS hair within "
                    + (HairNear * 100f).ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + " cm (-archdhairacce keep: on the arcade joints, hide: all hidden)");
            else if (hairMove != null && hairMeshes > 0)
                Debug.Log("[ARCHD] member " + slotNo + ": " + hairIsl + " pieces (" + hairVerts + " vertices) of " + hairMeshes + " outfit meshes ride the arcade hair's swinging joints: hidden with the arcade hair under the SIFAS head (-archdhairacce keep: shown)");
            if (am != null) r.BaseStream.Position = am.end;   // past the mesh data, to the dance
            if (rOld != null)
            {
                bool endOk = rOld.BaseStream.Position == r.BaseStream.Position; rOld.Dispose();
                Debug.Log("[ARCHD] meshcheck member " + slotNo + " " + Path.GetFileName(file) + ": " + (checkN - checkBad) + " of " + checkN + " built meshes identical, " + (nm - checkN) + " stepped over, end offset " + (endOk ? "same" : "DIFFERS"));
            }
            if (skin8Read > 0 || !skin8Logged) { skin8Logged = true; Debug.Log("[ARCHD] member " + slotNo + " skin8: " + skin8N + " built meshes with the full arcade skin (" + skin8Read + " in " + Path.GetFileNameWithoutExtension(file) + " skin8 data)"); }
            Debug.Log("[ARCHD] member " + slotNo + " outline: arcade outline on " + lined + " of " + shown + " built meshes (" + (nm - shown) + " head meshes under the SIFAS head not built, "
                + lineOffN + " without an outline: material type 1 / 2" + (lineOff == null ? ", types unknown" : "") + ")");
            msMesh = swT.ElapsedMilliseconds - t0 + msMeshWait; t0 = swT.ElapsedMilliseconds;   // the wait for the job counts as mesh time, as before
            // textures no built mesh shows (the shadow maps, the head textures under a SIFAS head) are never decoded
            int freed = 0; for (int i = 0; i < nt; i++) if (!texUsed[i]) freed++;
            if (!LoadTextures(dir, texName, texUsed, tex, ld != null ? ld.tex : null)) { DropRoot(); return false; }   // logged there
            foreach (var kv in texOf)
            {
                var rend = kv.Key; int col = kv.Value;
                {
                    var mpb = new MaterialPropertyBlock();
                    mpb.SetTexture("_MainTex", tex[col]);
                    mpb.SetVector("_MainTex_ST", new Vector4(1, 1, 0, 0));
                    // AS/Member multiplies its rim term by _RimlightTex.x at the mesh UVs (Hidden/AS/Member/Main, fragment:
                    // rim = pow(1 - dot(n, v'), _RimglightPower) * tex.x * _RimlightColor.w * _RimglightIntensity;
                    // sifas-mv-poc/out/shader_src). The SIFAS member's mask is authored for its own body UVs (white with
                    // mottled costume patches): at arcade UVs those patches land as smudges (Eli's red coat). The arcade
                    // files carry no rim mask (their _sdw is a shade colour map, not a mask), so the arcade parts get the
                    // shader's own default for the slot, "white" (AS/Member Properties: _RimlightTex = "white"): the rim of
                    // a material without a mask. -archdrim sifas: the SIFAS mask as before (A/B); -archdrim black: rim off (test)
                    if (RimNeutral && rend.sharedMaterial != null && rend.sharedMaterial.HasProperty("_RimlightTex")) mpb.SetTexture("_RimlightTex", RimArg == "black" ? Texture2D.blackTexture : Texture2D.whiteTexture);
                    rend.SetPropertyBlock(mpb);
                }
            }
            // ArcMember materials (the _MainTex block above stays); its own try: an error there keeps the SIFAS materials it
            // has not replaced yet, never drops the outfit (hd audit 2026-11-30 #5)
            if (shadeOf != null)
                try
                {
                    // a song's hd folder holds several .arch files (Arcade/91900/hd: c104_d260 Sarah, c108_d260 Leah), each with its
                    // own <arch name>.arcshade.json / .bin (arcshade.py outfit <folder> <arc id> "" <arch>); an outfit folder has one
                    // .arch and arcshade.json
                    var stem = Path.GetFileNameWithoutExtension(file) + ".arcshade";
                    if (!File.Exists(Path.Combine(dir, stem + ".json"))) stem = "arcshade";
                    ArcShade.Apply(dir, shadeOf, slotNo, made, stem, headArc, slot, root);
                }
                catch (System.Exception e) { Debug.LogError("[ARCSHADE] member " + slotNo + " " + Path.GetFileName(dir) + ": " + e.GetType().Name + ": " + e.Message + ", SIFAS materials kept"); }
            // her place in the screen layers (ArcStageOrder): the model sphere centre is her hips (st006 NOTES, FUN_1400d3c70)
            ArcStageOrder.AddMember(arcHips != null ? arcHips : sifHips, root.GetComponentsInChildren<Renderer>(true));
            // arcade costume effects (ArcEfx.cs): after the materials (an offscreen target replaces texture 0 of named materials);
            // its own try: an error there drops the effects, never the outfit
            if (efxOf != null)
                try
                {
                    // the outfit's efx.json key: its folder, or in a song's hd folder the girl the file id plays (104 / 108 are stand-in
                    // slots of Sarah / Leah) and the file's series; its arcshade.json as for ArcShade above
                    string efKey = Path.GetFileName(dir.TrimEnd('/', '\\')), efStem = Path.GetFileNameWithoutExtension(file); int efCut = efStem.IndexOf('_'), efId;
                    if (efKey == "hd" && efCut > 1 && int.TryParse(efStem.Substring(1, efCut - 1), out efId)) efKey = "c" + HdGirl(dir, efId) + efStem.Substring(efCut);
                    var efShade = Path.Combine(dir, efStem + ".arcshade.json"); if (!File.Exists(efShade)) efShade = Path.Combine(dir, "arcshade.json");
                    ArcEfx.Attach(efKey, efShade, root, nodes, efxOf, slotNo);
                }
                catch (System.Exception e) { Debug.LogError("[ARCEFX] member " + slotNo + " " + Path.GetFileName(dir) + ": " + e.GetType().Name + ": " + e.Message + ", no costume effects"); }
            msTex = swT.ElapsedMilliseconds - t0; t0 = swT.ElapsedMilliseconds;
            frames = r.ReadInt32(); fps = r.ReadSingle();
            int na = Cnt(r);
            anims = new Anim[na];
            for (int i = 0; i < na; i++) { anims[i] = new Anim { t = nodes[r.ReadInt32()] }; if (r.ReadByte() != 0) anims[i].pos = nPos++; }
            var qb = Bytes(r, (long)frames * na * 8); q = new short[frames * na * 4]; System.Buffer.BlockCopy(qb, 0, q, 0, qb.Length);
            var pb = Bytes(r, (long)frames * nPos * 12); p = new float[frames * nPos * 3]; System.Buffer.BlockCopy(pb, 0, p, 0, pb.Length);
            if (ver >= 3)   // v3: animated local scale (squash / stretch keys, e.g. the finger bones of the Saint Snow dances)
            {
                nScl = Cnt(r);
                for (int i = 0; i < nScl; i++) anims[r.ReadInt32()].scl = i;
                var sb = Bytes(r, (long)frames * nScl * 12); sc = new float[frames * nScl * 3]; System.Buffer.BlockCopy(sb, 0, sc, 0, sb.Length);
            }
            if (ver >= 2)
            {
                r.ReadInt32();   // face mesh index (the face is found by its morphs)
                int npo = Cnt(r);
                poses = new Pose[npo];
                for (int i = 0; i < npo; i++)
                {
                    int m = r.ReadInt32(), n = Cnt(r);
                    var po = new Pose { m = m, t = new Transform[n], p = new Vector3[n], q = new Quaternion[n], s = new Vector3[n] };
                    for (int k = 0; k < n; k++)
                    {
                        po.t[k] = nodes[r.ReadInt32()];
                        po.p[k] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                        po.q[k] = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                        po.s[k] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                        if (!poseRest.ContainsKey(po.t[k]))
                            poseRest[po.t[k]] = new KeyValuePair<Vector3, KeyValuePair<Quaternion, Vector3>>(po.t[k].localPosition, new KeyValuePair<Quaternion, Vector3>(po.t[k].localRotation, po.t[k].localScale));
                    }
                    poses[i] = po;
                }
                int ne = Cnt(r);
                evs = new Ev[ne];
                for (int i = 0; i < ne; i++) evs[i] = new Ev { t0 = r.ReadSingle(), t1 = r.ReadSingle(), m = r.ReadInt32(), w = r.ReadSingle(), ein = r.ReadSingle(), eout = r.ReadSingle() };
                restEv = evs.Any(e => e.m == 0);
                eyeCtrl = new[] { nodes[r.ReadInt32()], nodes[r.ReadInt32()] };
                eyeRest = eyeCtrl.Select(x => x.localRotation).ToArray();
                // the arcade eye look-at of this part (face file G / S / C lines); the eye nodes are look targets for the others
                look = headArc ? MemberFacial.NewArcLook(partId) : null;
                if (headArc) ArcEyeLook.HdNodes[partId] = ArcEyeLook.NodesOf(slot, eyeCtrl[0], eyeCtrl[1]);
                if (headArc) Debug.Log("[ARCHD] member " + memberId + " (part " + partId + ") eye look-at: " + (look == null ? "none (no face file entry)"
                    : look.ctl == null ? "no eye control data (no turn)" : string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "pitch {0:F3}..{1:F3} yaw +-{2:F3} rad, gain {3:F3}", look.ctl[1], look.ctl[0], look.ctl[2], look.ctl[3])));
                if (face != null) mw = new float[face.sharedMesh.blendShapeCount];
                if (headArc) TearySetup(Path.GetFileName(dir) == "hd" ? HdGirl(dir, memberId) : memberId);
                Debug.Log(string.Format("[ARCHD] member {0}: head {1}, face {2} morphs, {3} face clips, {4} eye-node poses ({5} turning an eye control)",
                    slotNo, headArc ? "arcade" : "SIFAS", mw != null ? mw.Length : 0, ne, npo, poses.Count(po => po.t.Contains(eyeCtrl[0]) || po.t.Contains(eyeCtrl[1]))));
            }
            if (!headArc) face = null;
            msAnim = swT.ElapsedMilliseconds - t0;
            Debug.Log(string.Format("[ARCHD] member {0}: {1} nodes, {2} meshes, {3} vertices, {4} textures ({9} unused, not decoded), dance {5} frames x {6} nodes ({7} with position, {8} with scale)",
                slotNo, nn, nm, verts, nt, frames, na, nPos, nScl, freed));
        }
        }
        catch (System.Exception e)   // a truncated / corrupt file: nothing of it is kept (the caller discards this component)
        {
            Debug.LogError("[ARCHD] member " + slotNo + ": " + file + " not loaded (" + e.GetType().Name + ": " + e.Message + ")");
            DropRoot(); return false;
        }
        // scale: SIFAS hips height / arcade bind hips height (both measured standing, before the timeline poses anything)
        float floor = slot.position.y;
        float sifHipsY = sifHips.position.y - floor, arcHipsY = arcHips.position.y - root.position.y;
        float fs; scale = float.TryParse(ArcDance.Arg("-archdscale") ?? "", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out fs) && fs > 0f ? fs : sifHipsY / arcHipsY;
        root.localScale = Vector3.one * scale / Mathf.Max(1e-6f, slot.lossyScale.y);
        // shoe sole (notes/shoe_sink/REPORT.md): every outfit has a root node shoe_sole at the costume's sole height (heels,
        // thick soles are only in the mesh; the skeleton is one per member). The arcade lifts the girl by -shoe_sole.y
        // (ll3.exe 0x1400cbca0); without it 156 outfits sank 0.5-3.6 cm and 15 floated. Arcade units, times the outfit scale
        // where applied.
        { var ss = ArcNode("shoe_sole"); soleLift = ss != null ?-(ss.position.y - root.position.y) / Mathf.Max(1e-6f, root.lossyScale.y) : 0f; }
        matchSifas = ArcDance.Arg("-archdpos") != "arc";
        // hide the SIFAS body (keep head, hair, face, facial parts); the timeline / culling may switch renderers back on
        hide.Add(body);
        // every SIFAS body mesh, not only the one named Body: the whole mesh_body group (never the head, which sits under the
        // skeleton's Head_All, nor the toe shadows / stage lights under the member)
        if (body.transform.parent != null && body.transform.parent.name == "mesh_body")
            foreach (var x in body.transform.parent.GetComponentsInChildren<Renderer>(true)) if (!hide.Contains(x)) hide.Add(x);
        if (headArc)   // the whole SIFAS member: every renderer with a member material (body, hair, face, facial parts, rose)
            foreach (var x in slot.GetComponentsInChildren<Renderer>(true))
                if (!x.transform.IsChildOf(root) && x.sharedMaterial != null && x.sharedMaterial.shader != null && x.sharedMaterial.shader.name.EndsWith("Member") && !hide.Contains(x)) hide.Add(x);
        Camera.onPreCull += HideBody;
        // the SIFAS swing bones nothing visible hangs on any more (the hidden skirt) are not stepped
        foreach (var sw in slot.GetComponentsInChildren<SwingSim>(true))
        {
            int k = sw.SkipHidden(hide); skippedSims.Add(sw);
            Debug.Log("[ARCHD] member " + slotNo + ": " + k + " of " + sw.Count + " SIFAS swing bones skinned only to hidden renderers, not stepped");
        }
        Debug.Log(string.Format("[ARCHD] member {0}: scale {1:F4} (SIFAS hips {2:F3} / arcade {3:F3}), shoe sole lift {7:F2} cm, material {4} / {5}, SIFAS head {6}",
            slotNo, scale, sifHipsY, arcHipsY, mat != null ? mat.name : "-", mat != null && mat.shader != null ? mat.shader.name : "-", TPath(sifHead), soleLift * 100f));
        if (rt && !string.IsNullOrEmpty(ArcDance.Arg("-arcdumprig"))) MakeDumpChest();
        Diag(body);
        Debug.Log(string.Format("[ARCHD] member {0}: load {1} ms (textures {2} of which {6} waiting for the decode, meshes {3} of which {7} waiting for the parse, dance and face data {4}, rest {5})",
            slotNo, swT.ElapsedMilliseconds, msTex, msMesh, msAnim, swT.ElapsedMilliseconds - msTex - msMesh - msAnim, msTexWait, msMeshWait));
        return true;
    }

    // Mean vertex colour of a SIFAS mesh, blue forced to 1 (MAIN pass unshaded as before); null when unreadable or colourless.
    static Color? MeanCol(Mesh m)
    {
        if (m == null) return null;
        if (!m.isReadable) { Debug.LogWarning("[ARCHD] " + m.name + " not readable: no outline colour"); return null; }
        var c = m.colors; if (c == null || c.Length == 0) return null;
        double rs = 0, gs = 0; foreach (var x in c) { rs += x.r; gs += x.g; }
        return new Color((float)(rs / c.Length), (float)(gs / c.Length), 1f, 1f);
    }
    // The outfit textures a built mesh shows (used[i]), into tex[i]. Unity's LoadImage only runs on the main thread (about 100 ms
    // of PNG decoding per outfit, LOAD_SURVEY item 2), so the files are read and decoded on worker threads (DecodePng) and the
    // main thread only uploads them, with Unity's own mip chain (Apply). A file DecodePng does not take falls back to LoadImage.
    // -archdtexload unity: LoadImage for every texture, as before (A/B).
    static readonly bool TexUnity = ArcDance.Arg("-archdtexload") == "unity";
    static readonly bool TexCheck = ArcDance.Arg("-archdtexcheck") != null;   // test: compare each decoded texture with LoadImage's
    // the arcade head or the SIFAS head on this outfit (arcade outfit rt: -archdhead on the command line wins, else the
    // "Head & hair" setting, MvSettings.ArcadeHead / Style)
    static bool HeadArc(int ver, bool rt, string hdArg) { return ver >= 2 && (rt ? (hdArg != null ? hdArg == "arcade" : MvSettings.ArcadeHead) : hdArg != "sifas"); }

    // A cursor over the bytes of a .arch: every read bounds-checked in 64 bits, so a corrupt count or size throws IOException
    // instead of overflowing an int offset (review Q6 6D). Thread-safe (no Unity calls).
    class ArchCur
    {
        readonly byte[] b; public int o;
        public ArchCur(byte[] b, int o) { this.b = b; this.o = o; }
        void Need(long n) { if (n < 0 || o + n > b.Length) throw new IOException("truncated .arch"); }
        public void Skip(long n) { Need(n); o += (int)n; }
        public int I32() { Need(4); int x = System.BitConverter.ToInt32(b, o); o += 4; return x; }
        public float F32() { Need(4); float x = System.BitConverter.ToSingle(b, o); o += 4; return x; }
        public int Count() { int n = I32(); if (n < 0 || n > b.Length) throw new IOException("bad count " + n + " in .arch"); return n; }
        public string Str() { Need(1); int n = b[o]; Need(1 + n); var s = System.Text.Encoding.ASCII.GetString(b, o + 1, n); o += 1 + n; return s; }
        public T[] Arr<T>(long n, int size) where T : struct
        {
            Need(n * size);   // n from Count (<= the file length): no overflow in 64 bits
            var a = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, T>(new System.ReadOnlySpan<byte>(b, o, (int)(n * size))).ToArray();
            o += (int)(n * size); return a;
        }
    }
    static ArchCur ArchStart(byte[] b, out int ver)
    {
        if (b.Length < 8 || System.Text.Encoding.ASCII.GetString(b, 0, 4) != "ARCH") throw new IOException("not an .arch file");
        var c = new ArchCur(b, 4); ver = c.I32();
        if (ver < 1 || ver > 3) throw new IOException("bad .arch version " + ver);
        return c;
    }

    // The texture files Build will decode for this .arch (the colour map of every mesh it builds, in first-use order): the same
    // fields Build reads, mesh data stepped over. Only to start the decodes early; LoadTextures decodes anything missing itself.
    static List<string> UsedTextures(byte[] b, bool hdV2)
    {
        var used = new List<string>(); int ver;
        var c = ArchStart(b, out ver);
        bool hd = ver >= 2 && hdV2;
        int nn = c.Count(); for (int i = 0; i < nn; i++) { c.Str(); c.Skip(4 + 40); }   // parent, position, rotation, scale
        int nt = c.Count(); var names = new string[nt]; for (int i = 0; i < nt; i++) names[i] = c.Str();
        var seen = new bool[nt];
        int nm = c.Count();
        for (int i = 0; i < nm; i++)
        {
            var mname = c.Str();
            int col = c.I32(); c.I32(); int node = c.I32(), nv = c.Count(), ni = c.Count();
            int part = ver >= 2 ? c.I32() : 0;
            c.Skip((long)nv * 32 + (long)ni * 4);
            int nsh = ver >= 2 ? c.Count() : 0;
            for (int k = 0; k < nsh; k++) { c.Str(); c.Skip((long)nv * 24); }
            if (node < 0) { int nb = c.Count(); c.Skip((long)nb * 68 + (long)nv * 32); }
            if ((part != 1 || hd || HeadExtra(mname)) && col >= 0 && col < nt && !seen[col]) { seen[col] = true; used.Add(names[col]); }
        }
        return used;
    }

    // .arch mesh data off the main thread. Reading it value by value with a BinaryReader cost most of the ~33 ms a member's
    // meshes took (LOAD_SURVEY item 2), so a worker thread copies each array out of the file's bytes whole (ArchJob,
    // ParseMeshes); Build only makes the Mesh objects (MakeMesh). -archdmeshload main: ReadMesh on the main thread as before (A/B).
    // -archdmeshcheck: Build also makes every mesh the old way and compares the two field by field (MeshDiff), [ARCHD] meshcheck.
    class MeshData
    {
        public string name; public int col, node, nv, nsh, part; public bool skip;
        public Vector3[] v, n; public Vector2[] uv; public int[] tri;
        public string[] shName; public Vector3[][] dv, dn;   // morph targets
        public int[] bones; public Matrix4x4[] bp; public BoneWeight[] bw;   // skin (node < 0)
        public int[] used;   // a skipped head mesh (skip): the nodes its vertices are weighted to (or its own node): HairJoints
        public Transform[] extra;   // skin bones after bones (bp / bw indices nb..): SIFAS hair bones of hair-borne pieces (HairBorneAttach)
        public bool faceFront;   // glasses: placed on the SIFAS face by SeatFaceFront, left out of the set-down clusters
        public bool headX;   // a head-part mesh that is no head geometry, built under the SIFAS head as an outfit mesh (HeadExtra)
        public int[] mid;   // vertices added by PrintSplit (the d116 prints): per added vertex the two it lies between (pairs)
        public MeshData WithTri(int[] t) { var c = (MeshData)MemberwiseClone(); c.tri = t; return c; }
        // the arcade's full skin (ReadSkin8, <arch stem>.skin8.bin): influences per vertex, all weights largest first (slots into
        // bones then w8Nodes), the extra bones' bindposes; w8For: the bw array it belongs to (a step that rewrites bw drops it)
        public int[] w8Nodes; public Matrix4x4[] w8Bp; public byte[] w8Cnt; public BoneWeight1[] w8W; public BoneWeight[] w8For;
    }
    // Skin weights, 8 influences (NOT_PORTED "Skin weights cut from 8 to 4", user 12-08): the arcade skins with up to 8 bones a
    // vertex; the .arch keeps the 4 largest renormalised (Unity 2018's limit), losing up to 15 % (skirts) / 27 % (jackets) of
    // the weight on some vertices. hd_export.py writes the full set into <arch stem>.skin8.bin beside the .arch (outfit folders:
    // skin8.bin); the mesh then gets it through Mesh.SetBoneWeights and the renderer SkinQuality.Auto with
    // QualitySettings.skinWeights Unlimited (ProjectSettings: Ultra = 255). Everything that reads bw on the CPU (seats, hair
    // pieces, neck, body check) keeps the 4-weight copy; a mesh whose bw such a step rewrote, or that carries hair-borne extra
    // bones, keeps the 4 weights.
    static bool skin8Logged;
    static bool Use8(MeshData d) { return d.node < 0 && d.w8W != null && ReferenceEquals(d.bw, d.w8For) && (d.extra == null || d.extra.Length == 0) && d.bp != null && d.bp.Length == d.bones.Length; }
    static int ReadSkin8(MeshData[] ds, string dir, string file, int nNodes)
    {
        var f = Path.Combine(dir, Path.GetFileNameWithoutExtension(file) + ".skin8.bin");
        if (!File.Exists(f)) f = Path.Combine(dir, "skin8.bin");
        if (!File.Exists(f)) return 0;
        int n = 0;
        try
        {
            using (var r = new BinaryReader(PackedFile.OpenRead(f)))
            {
                if (new string(r.ReadChars(4)) != "SKW8" || r.ReadInt32() != 1) { Debug.LogError("[ARCHD] " + f + ": not a skin8 file, 4 weights kept"); return 0; }
                int ne = r.ReadInt32();
                for (int e = 0; e < ne; e++)
                {
                    int mi = r.ReadInt32(), nv = r.ReadInt32(), nb = r.ReadInt32(), nx = r.ReadInt32();
                    var nodesX = new int[nx]; var bpX = new Matrix4x4[nx];
                    for (int k = 0; k < nx; k++)
                    {
                        nodesX[k] = r.ReadInt32(); var m = new Matrix4x4();
                        for (int a = 0; a < 4; a++) for (int b = 0; b < 4; b++) m[a, b] = r.ReadSingle();
                        bpX[k] = m;
                    }
                    var sl = new int[nv * 8]; for (int k = 0; k < sl.Length; k++) sl[k] = r.ReadInt32();
                    var wt = new float[nv * 8]; for (int k = 0; k < wt.Length; k++) wt[k] = r.ReadSingle();
                    if (mi < 0 || mi >= ds.Length || ds[mi] == null) continue;
                    var d = ds[mi];
                    if (d.node >= 0 || d.nv != nv || d.bones == null || d.bones.Length != nb || d.bw == null || nodesX.Any(x => x < 0 || x >= nNodes))
                    { Debug.LogError("[ARCHD] " + f + ": entry for mesh " + mi + " " + d.name + " does not match the .arch (nv " + nv + "/" + d.nv + ", bones " + nb + "/" + (d.bones != null ? d.bones.Length : -1) + "), 4 weights kept"); continue; }
                    var cnt = new byte[nv]; var w1 = new List<BoneWeight1>(nv * 5);
                    for (int v = 0; v < nv; v++)
                    {
                        byte c = 0;
                        for (int k = 0; k < 8; k++) { float w = wt[v * 8 + k]; if (w <= 0f) continue; w1.Add(new BoneWeight1 { boneIndex = sl[v * 8 + k], weight = w }); c++; }
                        if (c == 0) { w1.Add(new BoneWeight1 { boneIndex = 0, weight = 1f }); c = 1; }
                        cnt[v] = c;
                    }
                    d.w8Nodes = nodesX; d.w8Bp = bpX; d.w8Cnt = cnt; d.w8W = w1.ToArray(); d.w8For = d.bw; n++;
                }
            }
        }
        catch (System.Exception ex) { Debug.LogError("[ARCHD] " + f + ": " + ex.Message + ", 4 weights kept"); return 0; }
        if (n > 0 && QualitySettings.skinWeights != SkinWeights.Unlimited)
        { Debug.Log("[ARCHD] skin8: QualitySettings.skinWeights " + QualitySettings.skinWeights + " -> Unlimited"); QualitySettings.skinWeights = SkinWeights.Unlimited; }
        return n;
    }
    // Under the SIFAS head the arcade hair is not built and its swing chains are not simulated (ArcSwing skips the head
    // strands), but an outfit mesh can carry pieces skinned to those hair joints: Kotori d018 "Flower Tyrol" has the pansies tied
    // to the ends of her two braids in its acce mesh (c03_ktr_bon_hairB_A/B_DM_05-07). With no braid they hung at the braids'
    // bind place beside her (user report 2026-12-01). The arcade hair's swinging joints: the phys.json strand joints after the
    // root that skin a head-part mesh themselves (an outfit chain hung from a hair root, Yoshiko d128's wing, is not hair), and
    // every node under them. A piece (triangles sharing vertices) whose mean weight on them is over half goes with the arcade
    // hair, as the head ornaments on the face material already do (OUTFITS.md). -archdhairacce keep: shown (as before).
    static readonly bool HairAcceKeep = ArcDance.Arg("-archdhairacce") == "keep";
    // Under the SIFAS head ArcSwing skips only the head strands that are arcade hair (a joint after the root among these: the
    // strand joints that skin the head part, HairJoints before it adds their children); outfit chains under the head (Kanan
    // d130's back frill, head frill and earrings; a ribbon hung from a hair joint) swing as with the arcade head. They were all skipped (rigid at bind; 2026-12-01: 528 of 648 outfits
    // have such chains, earrings and ribbons now swing as on the arcade head). null: the arcade head (nothing skipped).
    internal HashSet<Transform> HairSwingJoints;
    // A head-part mesh that is the other half of an outfit mesh: the arcade model's mesh "<stem>_<k>" on a head material while
    // "<stem>_<j>" of the same stem is outfit (Aqours wedding d129: acce_frontribbonD_0 outfit, acce_frontribbonD_1 head part,
    // both skinned to the head_frill chain _29_Aqourswedding_bon_acce_frill_DM_0x). An ornament, not hair: the joints it skins
    // do not make hair joints (the frill chain hangs from Bip001_Head and swings as an outfit chain; the outfit half was hidden
    // as hair-borne, census 2026-12-01: Kanan / Dia / Mari d129, 162 pieces).
    static bool HeadOrnament(MeshData d, MeshData[] ds)
    {
        var m = System.Text.RegularExpressions.Regex.Match(d.name ?? "", @"^(.+)_\d+$");
        return m.Success && ds.Any(o => !o.skip && o.part == 0 && o.name != null && o.name != d.name && System.Text.RegularExpressions.Regex.IsMatch(o.name, "^" + System.Text.RegularExpressions.Regex.Escape(m.Groups[1].Value) + @"_\d+$"));
    }
    // Head extras (overnight 12-08, NOT_PORTED "Arcade head pieces under the SIFAS head"): the arcade model puts every mesh on a
    // head material in the head part (part 1), so the head part also carries meshes that are no head geometry. Census of the
    // 654 outfit .arch (notes/overnight/face_1208/c2/extras.py, 62 meshes): Honoka d004's snow hat (c01_Honoka_snow_acce, 3557 v,
    // on Bip001_Head and its fur / ribbon chains), Dia's side pins (Dia_acce, 9 outfits, on her side hair joints), Chika's
    // and Mari's hair clips (Chika_hair_acce 8 outfits, d128 included; mari_hair_acce 8), the d116 cheek prints
    // (*_miracle_face_print, 9 members, 20-24 v on a node of their own), the Aqours wedding d129 ribbon halves
    // (*_frontribbonD_1) and Yoshiko d122's omoi_acce_1, and skin pieces on the face texture (*_body_0 / _1, *_tops_1,
    // *_armA_1, Rin d020's Rin_legs_0, Hanayo d026's liveP_legs_1: 3-1080 v on the body). Under the SIFAS head the head part
    // is not built, so all of them were missing. Head geometry: a name with "_eye", ending in "_face" / "_face_<n>", or with
    // "hair" but not "acce" (Chika_hair, Ruby_hair_1, Riko_rock_hair_back_02, eli_hair001, ...); every other head-part mesh is
    // built under the SIFAS head as an outfit mesh (part 0, headX) with the head material, as the arcade head draws it, and
    // takes the outfit meshes' way: set down onto the SIFAS hair (SetDownHeadAcce), hair-borne pieces onto the SIFAS hair
    // (HairBorneAttach / Place), outfit chains swing (the snow hat's fur and ribbon chains were hair joints only because the
    // hat skinned them), the body pieces stay on the body, the prints on the SIFAS cheeks (SeatFacePrint). With Dia_acce
    // built, Dia's own SIFAS pins are hidden as for every other outfit (HideSifOrnaments: keepWith looks for a head-part
    // Dia_acce).
    static bool HeadExtra(string name)
    {
        if (name == null) return false;
        bool head = System.Text.RegularExpressions.Regex.IsMatch(name, @"_eye|_face(_\d+)?$|hair", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
                    && name.IndexOf("acce", System.StringComparison.OrdinalIgnoreCase) < 0;
        return !head;
    }
    bool[] HairJoints(MeshData[] ds, string dir)
    {
        var skin = new HashSet<int>();
        foreach (var d in ds) if (d.skip && d.used != null && !HeadOrnament(d, ds)) skin.UnionWith(d.used);
        if (skin.Count == 0) return null;
        var unitOf = new List<string>();
        var strands = ArcSwing.Strands(dir, unitOf);
        if (strands == null) return null;
        var byName = new Dictionary<string, int>(); var idx = new Dictionary<Transform, int>();
        for (int i = 0; i < nodes.Length; i++) { if (!byName.ContainsKey(nodes[i].name)) byName[nodes[i].name] = i; idx[nodes[i]] = i; }
        var move = new bool[nodes.Length]; int n = 0;
        // tip (for HairSwingJoints only: which head strands ArcSwing skips): a head strand whose joints after the root skin
        // no mesh here (a 2-joint hair tip, the end joint unweighted: Honoka's c01_hairF_D) turns only its root; it is hair
        // when that root skins the head part (allsw census 2026-12-01: 37 Honoka outfits swung c01_hairF_D otherwise)
        var used = new HashSet<int>(); foreach (var d in ds) if (d.used != null) used.UnionWith(d.used);
        var tip = new HashSet<int>();
        var hairUnit = new HashSet<string>(); var other = new List<KeyValuePair<int, List<int>>>(); var otherUnit = new List<string>();
        for (int si = 0; si < strands.Count; si++)
        {
            var s = strands[si];
            int r = -1; var later = new List<int>(); bool hair = false;
            for (int k = 0; k < s.Length; k++)
            {
                int j; if (!byName.TryGetValue(s[k], out j)) break;
                if (k == 0) { if (nodes[j] == arcHead || !nodes[j].IsChildOf(arcHead)) break; r = j; continue; }
                later.Add(j);
                if (skin.Contains(j) && !nodes[j].name.StartsWith("Bip001_")) { hair = true; if (!move[j]) { move[j] = true; n++; } }
            }
            if (r >= 0 && later.Count > 0 && skin.Contains(r) && !nodes[r].name.StartsWith("Bip001_") && !later.Any(used.Contains)) { hair = true; tip.UnionWith(later); if (HairAcceLog) Debug.Log("[ARCHD] member " + slotN + " hair tip strand " + nodes[r].name + " (joints after the root on no mesh) skipped as hair"); }
            if (hair) hairUnit.Add(unitOf[si]);
            else if (r >= 0 && later.Count > 0) { other.Add(new KeyValuePair<int, List<int>>(r, later)); otherUnit.Add(unitOf[si]); }
        }
        // np 12-08 (NOT_PORTED "Rin hairB2_C / hairB3_D"): a head strand of an arcade hair unit (a unit with a strand classed as hair
        // above) that moves no vertex (no node from its root down skins a mesh here) is the unit's hair as well: Rin's c05_hairB2_C /
        // c05_hairB3_D (36 outfits) skin nothing (their root neither), so they were classed as outfit chains and swung under the SIFAS
        // head while the other strands of the same unit were skipped. The arcade steps them in its own hair unit (unskinned_units.md);
        // with the arcade hair not built they move nothing either way, so this only drops their step.
        HashSet<int> skinAll = null;   // every node a mesh here moves (skipped head meshes, built meshes' 4 weights, rigid meshes' node)
        for (int k = 0; k < other.Count; k++)
        {
            if (!hairUnit.Contains(otherUnit[k])) continue;
            if (skinAll == null)
            {
                skinAll = new HashSet<int>(used);
                foreach (var d in ds)
                {
                    if (d.used != null) continue;
                    if (d.node >= 0) { skinAll.Add(d.node); continue; }
                    if (d.bones == null || d.bw == null) continue;
                    foreach (var b in d.bw)
                    {
                        if (b.weight0 > 0f && (uint)b.boneIndex0 < (uint)d.bones.Length) skinAll.Add(d.bones[b.boneIndex0]);
                        if (b.weight1 > 0f && (uint)b.boneIndex1 < (uint)d.bones.Length) skinAll.Add(d.bones[b.boneIndex1]);
                        if (b.weight2 > 0f && (uint)b.boneIndex2 < (uint)d.bones.Length) skinAll.Add(d.bones[b.boneIndex2]);
                        if (b.weight3 > 0f && (uint)b.boneIndex3 < (uint)d.bones.Length) skinAll.Add(d.bones[b.boneIndex3]);
                    }
                }
            }
            var rt = nodes[other[k].Key]; bool moves = false;
            foreach (int u in skinAll) if (u >= 0 && u < nodes.Length && nodes[u].IsChildOf(rt)) { moves = true; break; }
            if (moves) continue;
            tip.UnionWith(other[k].Value);
            Debug.Log("[ARCHD] member " + slotN + " strand " + rt.name + " of hair unit " + otherUnit[k] + " moves no vertex: skipped as hair");
        }
        if (!headArc) HairSwingJoints = new HashSet<Transform>(Enumerable.Range(0, nodes.Length).Where(i => move[i] || tip.Contains(i)).Select(i => nodes[i]));   // the hair joints themselves (and hair tips), not what hangs from them
        if (HairAcceLog) for (int i = 0; i < nodes.Length; i++) if (move[i])
            Debug.Log("[ARCHD] member " + slotN + " hair joint " + nodes[i].name + " skins head meshes " + string.Join(", ", ds.Where(d => d.skip && d.used != null && d.used.Contains(i)).Select(d => d.name).ToArray()));
        if (n == 0) return null;
        for (int i = 0; i < nodes.Length; i++)   // nodes are stored parents first
        {
            int p; var pt = nodes[i].parent;
            if (!move[i] && pt != null && idx.TryGetValue(pt, out p) && move[p]) move[i] = true;
        }
        return move;
    }
    // the outfit scale Build sets after the meshes (same formula, both skeletons standing as loaded)
    float OutfitScale()
    {
        float sifHipsY = sifHips.position.y - slot.position.y, arcHipsY = arcHips.position.y - root.position.y;
        float fs; return float.TryParse(ArcDance.Arg("-archdscale") ?? "", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out fs) && fs > 0f ? fs : sifHipsY / arcHipsY;
    }
    // the triangles of d without its pieces that ride the hair joints (move); null when it has none
    static int[] HairBorneCut(MeshData d, bool[] move, out int pieces, out int verts)
    {
        int[] pieceOf; var ps = HairBornePieces(d, move, out pieceOf);
        pieces = 0; verts = 0;
        if (ps == null) return null;
        pieces = ps.Count; foreach (var x in ps) verts += x.Length;
        return KeepTri(d.tri, pieceOf, null);
    }
    // the triangles of t kept: those in no piece (pieceOf of the first corner -1) and those of pieces with show true (show null: none)
    static int[] KeepTri(int[] t, int[] pieceOf, bool[] show)
    {
        var keep = new List<int>(t.Length);
        for (int k = 0; k + 2 < t.Length; k += 3)
        {
            int pc = pieceOf[t[k]];
            if (pc < 0 || (show != null && show[pc])) { keep.Add(t[k]); keep.Add(t[k + 1]); keep.Add(t[k + 2]); }
        }
        return keep.ToArray();
    }
    // the pieces of d that ride the hair joints (move): connected triangles whose mean weight on them is over half, each as its
    // vertices (first use in the triangle list); pieceOf: the piece of every vertex, -1 none. null when d has none.
    static List<int[]> HairBornePieces(MeshData d, bool[] move, out int[] pieceOf)
    {
        pieceOf = null;
        int nv = d.nv; var w = new float[nv]; bool any = false;
        System.Func<int, float, float> W = (b, x) => b >= 0 && b < d.bones.Length && d.bones[b] >= 0 && d.bones[b] < move.Length && move[d.bones[b]] ? x : 0f;
        for (int k = 0; k < nv; k++)
        {
            var b = d.bw[k];
            w[k] = W(b.boneIndex0, b.weight0) + W(b.boneIndex1, b.weight1) + W(b.boneIndex2, b.weight2) + W(b.boneIndex3, b.weight3);
            if (w[k] > 0f) any = true;
        }
        if (!any) return null;
        var p = new int[nv]; for (int k = 0; k < nv; k++) p[k] = k;
        System.Func<int, int> F = a => { while (p[a] != a) { p[a] = p[p[a]]; a = p[a]; } return a; };
        var t = d.tri;
        for (int k = 0; k + 2 < t.Length; k += 3) { int a = F(t[k]); p[F(t[k + 1])] = a; p[F(t[k + 2])] = a; }
        var sum = new Dictionary<int, double>(); var cnt = new Dictionary<int, int>(); var seen = new bool[nv];
        for (int k = 0; k < t.Length; k++)
        {
            int v = t[k]; if (seen[v]) continue; seen[v] = true;
            int r = F(v); double s0; sum.TryGetValue(r, out s0); sum[r] = s0 + w[v]; int c0; cnt.TryGetValue(r, out c0); cnt[r] = c0 + 1;
        }
        var cut = new Dictionary<int, int>(); var res = new List<List<int>>();
        var po = new int[nv]; for (int k = 0; k < nv; k++) po[k] = -1;
        var done = new bool[nv];
        for (int k = 0; k < t.Length; k++)
        {
            int v = t[k]; if (done[v]) continue; done[v] = true;
            int r = F(v); if (!(sum[r] / cnt[r] > 0.5)) continue;
            int pc; if (!cut.TryGetValue(r, out pc)) { pc = res.Count; cut[r] = pc; res.Add(new List<int>()); }
            res[pc].Add(v); po[v] = pc;
        }
        if (res.Count == 0) return null;
        pieceOf = po;
        return res.Select(x => x.ToArray()).ToList();
    }

    // Hair-borne pieces on the SIFAS hair (default; user 2026-12-01: "attach them to the SIFAS hair so they show and move with
    // her hair"). The arcade head and the SIFAS head share their position and turn together (arcade head = SIFAS head x K,
    // the rest pose difference, Retarget), so a piece left on the unmoving arcade hair joints sits at a fixed place in the head's
    // frame: where the arcade's own hair holds it at bind. That place is mapped into the SIFAS hair meshes' bind space through the
    // SIFAS head's bind (the hair renderer's Head bind pose) and compared with the SIFAS hair vertices there:
    //  - a piece that comes within HairNear of the SIFAS hair surface is re-skinned, whole, onto the bones of the SIFAS hair
    //    vertices nearest to it: one weight set for every vertex of the piece (the top 4 bones of the near hair vertices'
    //    weights, by 1 / (distance + 0.5 cm)), so it keeps its shape (no stretching between vertices) and moves as the SIFAS
    //    hair does where it sits (SwingSim, softness, -hairstiff arc alike). Its bind pose per SIFAS bone is that bone's own
    //    hair bind pose taken through the same mapping, so the piece is drawn exactly where its place on the hair is drawn.
    //  - a piece with no SIFAS hair within HairNear (a pansy at the end of an arcade braid the SIFAS head does not have) would
    //    float in the air where it is: it is moved onto the SIFAS hair or stays hidden (HairBornePlace, below).
    //  - pieces farther than HairNear (2026-12-01, round 2: "get the remaining pieces onto the SIFAS hair too, decided per
    //    outfit without eyeballing"): HairBornePlace below. An outfit whose pieces are all within HairNear takes the path
    //    above unchanged (same order, same bones, same vertices).
    // Design choice, not arcade data: the arcade never shows these pieces on the SIFAS head. The vertices are drawn at their
    // place at rest (arcade joints at rest x bind pose), arcade units and size (the outfit scale) kept.
    // -archdhairacce keep: on the unmoving arcade hair joints (before edbaade); hide: all hidden (edbaade).
    static readonly bool HairAcceHide = ArcDance.Arg("-archdhairacce") == "hide";
    static readonly bool HairAcceLog = ArcDance.Arg("-archdhairacce") == "log";   // attach as default, plus one line per piece / cluster, and the drift check
    const float HairNear = 0.02f;   // m: the piece's closest vertex to a SIFAS hair vertex, to count as sitting on the hair
    const float HairBand = 0.02f;   // m: vertices up to this much farther than the closest one give the weights

    // HairBornePlace: the pieces of an outfit mesh that some piece is farther than HairNear from the SIFAS hair. Measured on the
    // 16 such outfits (notes/arcade_test/hairacce/README section "round 2"; prototype place.py on -archdhairdump dumps):
    //  1. Clusters: pieces whose vertices come within HairLink of each other at rest are one rigid unit (a pansy is a dozen
    //     triangle groups, Umi's braid band ~95, a flower crown's petals): a unit is moved, skinned and judged as a whole.
    //  2. A cluster with at least half its pieces within HairNear stays where it is ("stay": Nozomi d010's scrunchie whose
    //     last petals miss the 2 cm by millimetres) and takes one weight set as a whole, so it no longer splits in motion.
    //  3. Any other cluster is moved rigidly ("near": its closest vertex within HairFar of the SIFAS hair: translation only,
    //     orientation in the head kept. "far": an arcade braid the SIFAS head does not have: the arcade strand it rides is
    //     followed to the same fraction of its length on the SIFAS hair chain of the same side whose start is nearest the
    //     strand's start, and the cluster is turned by the rotation taking the strand's direction there onto the chain's
    //     (FromToRotation) and put at the same place relative to the chain as to the strand: a pansy at 59 % of Kotori's
    //     braid goes to 59 % of the back hair strand on her side, the way the braid hangs at that point.) Then it is set
    //     down on the hair: its centre on a SIFAS hair vertex (candidates by distance from the centre, nearest first), and
    //     pushed along the outward direction there (from the body's vertical axis, or from the skull centre above it, through
    //     that vertex) until its deepest vertex is on the outermost hair surface (rays along -outward onto the hair
    //     triangles), HairEmbed into it. The first candidate that passes every test below is taken; none: hidden.
    //  4. Acceptance per cluster (all must hold), else it stays hidden (its pieces within HairNear stay on the hair as above):
    //     a. on the hair as on the arcade hair: it touched the arcade's own hair at rest (closest vertex within HairFree of
    //        the arcade hair surface; else it is a ribbon end that dangles free in the arcade too: Aqours wedding d129 frills,
    //        3 to 8 cm off the arcade hair), the median distance of its vertices to the SIFAS hair surface after placement is
    //        at most the median to the arcade hair at rest + HairGapTol (as close to the hair as it was; HairGapTol: the
    //        vertex spacing of the two hair meshes, ~1 cm), and at least HairSupport of its vertices have SIFAS hair under
    //        them along the push (it rests on the hair, not over its edge);
    //     b. no penetration: at most HairPen of its vertices behind the face / eye surfaces of the SIFAS head, the arcade
    //        outfit's own surfaces (body skin, tops, the other meshes; nearest vertex within 1.5 cm and 2 mm behind its
    //        normal), or within 2 mm of a piece already on the hair or an earlier cluster (HairPen 2 %: single vertices on
    //        thin parts that the nearest-vertex test misjudges, measured 0-1 % on the accepted ones);
    //     c. displacement (from its rest place; for "far" from the place on the SIFAS chain) at most its own size (box
    //        diagonal), clamped to 2..6 cm: it still touches its own footprint, at least the 2 cm the near rule already
    //        allows, never more than HairFar (beyond that it would sit on another hair feature);
    //     d. it moves with the hair it sits on: its one weight set (the contact hair vertices' bones as 01cb909 does)
    //        differs from each contact hair vertex's own weights by at most HairL1 in the mean (L1 over the bones; 0 =
    //        moves exactly with them). HairL1 0.6 = the 99th percentile of the pieces 01cb909 accepts (median 0.09, 95th
    //        0.57, 389 pieces), so no placed cluster swings off the hair more than an accepted piece; and it stays on the
    //        hair when the hair swings (Bend): every SIFAS *Hair*_Dyna bone turned HairBendDeg (20 deg) about its local x
    //        and z, both ways, its 6 deepest vertices move at most HairBend from the hair vertex under each.
    //        HairBend 3.5 cm = the 99th percentile of the 5251 pieces 01cb909 puts on the hair (median 0.7, 95th 2.7, max
    //        7.5 cm; -archdhairacce log prints it per piece). The test poses track the song: Nozomi d020's flower (bend
    //        6.6 cm at the tip of her tail) left the hair by 9.8 cm while dancing (DriftCheck), Kotori d018 (1.6) 3.3 cm.
    //        -archdhairacce log measures it in motion (drift lines, DriftCheck).
    //  5. Hung (OUR DESIGN, 2026-12-01; the arcade has no such step: its pieces ride its own hair joints): a hair joint A can
    //     carry an outfit chain of its own (joints under A that are not hair joints, HairSwingJoints: Kanan d132 / d432's
    //     back ribbons hang from the pigtail roots c13_Kanan_bon_hairPR / PL_DM_00_01, Nozomi d020's flower from her braid
    //     end c07_nzm_bon_hairB_A_DM_07). Such a cluster is a knot on A (vertices with at most half their weight on the
    //     chain) and tails (the rest). When the cluster fails 3 / 4 as a whole it is tried again with its knot alone (the
    //     same placement and tests; the tails are no part of the arcade hair contact) and the whole cluster moved as the
    //     knot must not enter the face (b). Placed, the cluster keeps its arcade skin and A follows the knot: each frame A =
    //     the knot's weight set x its bind x the knot's move x A at rest (HairBorneHung, after the late retarget), so the
    //     knot sits where it was placed and the tails swing from it (ArcSwing simulates the chain under the SIFAS head now).
    //     Conditions (else hidden as before, with the reason): the tails hang from one hair joint, 99 % of the knot's hair
    //     weight is under A, one knot per A (a second cluster on the same A, or one with no tails whose hair weight is 99 %
    //     under an A placed already, follows that A's move, face test only: d132 / d432's ties on the pigtail roots).
    //     Census 2026-12-01 (113 outfits): Kanan d132 / d432 (46 + 46 pieces) and Nozomi d020 (30) attached; drift in
    //     motion (head frame) 0.0 / 1.7 cm.
    const float HairLink = 0.003f, HairFar = 0.06f, HairFree = 0.02f, HairGapTol = 0.01f, HairSupport = 0.5f, HairPen = 0.02f;
    const float HairL1 = 0.6f, HairEmbed = 0.001f, HairSkull = 0.10f, HairDispMin = 0.02f, HairBendDeg = 20f;
    // -archdhairbend <cm> (TEST, calibration): another HairBend
    static readonly float HairBend = ArcDance.Arg("-archdhairbend") != null ? float.Parse(ArcDance.Arg("-archdhairbend"), System.Globalization.CultureInfo.InvariantCulture) * 0.01f : 0.035f;
    const int HairTries = 24;
    // a point set with a uniform grid: nearest point, points within a radius
    class PGrid
    {
        public Vector3[] p; readonly float cell; readonly Dictionary<long, List<int>> grid = new Dictionary<long, List<int>>();
        static long Key(int x, int y, int z) { return ((long)(x & 0x1FFFFF) << 42) | ((long)(y & 0x1FFFFF) << 21) | (long)(z & 0x1FFFFF); }
        public PGrid(Vector3[] pts, float cellSize)
        {
            p = pts; cell = cellSize;
            for (int i = 0; i < p.Length; i++) { var k = Key(Mathf.FloorToInt(p[i].x / cell), Mathf.FloorToInt(p[i].y / cell), Mathf.FloorToInt(p[i].z / cell)); List<int> l; if (!grid.TryGetValue(k, out l)) grid[k] = l = new List<int>(); l.Add(i); }
        }
        // nearest point to q within max, -1 when none
        public int Near(Vector3 q, float max, out float dist)
        {
            int cx = Mathf.FloorToInt(q.x / cell), cy = Mathf.FloorToInt(q.y / cell), cz = Mathf.FloorToInt(q.z / cell);
            int best = -1; float bd = max * max; int R = Mathf.CeilToInt(max / cell);
            for (int s = 0; s <= R; s++)
            {
                if (best >= 0 && (s - 1) * cell > Mathf.Sqrt(bd)) break;   // shell s is at least (s-1) cells away
                for (int x = -s; x <= s; x++) for (int y = -s; y <= s; y++) for (int z = -s; z <= s; z++)
                {
                    if (System.Math.Max(System.Math.Abs(x), System.Math.Max(System.Math.Abs(y), System.Math.Abs(z))) != s) continue;
                    List<int> l; if (!grid.TryGetValue(Key(cx + x, cy + y, cz + z), out l)) continue;
                    foreach (int i in l) { float d2 = (p[i] - q).sqrMagnitude; if (d2 < bd) { bd = d2; best = i; } }
                }
            }
            dist = best >= 0 ? Mathf.Sqrt(bd) : float.MaxValue;
            return best;
        }
        public void Within(Vector3 q, float max, List<int> res)
        {
            int R = Mathf.CeilToInt(max / cell), cx = Mathf.FloorToInt(q.x / cell), cy = Mathf.FloorToInt(q.y / cell), cz = Mathf.FloorToInt(q.z / cell);
            for (int x = -R; x <= R; x++) for (int y = -R; y <= R; y++) for (int z = -R; z <= R; z++)
            {
                List<int> l; if (!grid.TryGetValue(Key(cx + x, cy + y, cz + z), out l)) continue;
                foreach (int i in l) if ((p[i] - q).sqrMagnitude <= max * max) res.Add(i);
            }
        }
    }
    // triangles with their boxes: rays (first hit) and surface distance
    class TriSet
    {
        public Vector3[] p; public int[] t; Vector3[] lo, hi;
        public TriSet(Vector3[] pts, int[] tri)
        {
            p = pts; t = tri; int n = t.Length / 3; lo = new Vector3[n]; hi = new Vector3[n];
            for (int i = 0; i < n; i++) { Vector3 a = p[t[3 * i]], b = p[t[3 * i + 1]], c = p[t[3 * i + 2]]; lo[i] = Vector3.Min(a, Vector3.Min(b, c)); hi[i] = Vector3.Max(a, Vector3.Max(b, c)); }
        }
        public List<int> InBox(Vector3 bmin, Vector3 bmax)
        {
            var r = new List<int>();
            for (int i = 0; i < lo.Length; i++)
                if (lo[i].x <= bmax.x && hi[i].x >= bmin.x && lo[i].y <= bmax.y && hi[i].y >= bmin.y && lo[i].z <= bmax.z && hi[i].z >= bmin.z) r.Add(i);
            return r;
        }
        // first hit of the ray o + s dir (s >= 0) among tris (both faces): s, the triangle; -1 none
        public int Ray(Vector3 o, Vector3 dir, List<int> tris, out float hit)
        {
            hit = float.MaxValue; int best = -1;
            foreach (int i in tris)
            {
                Vector3 v0 = p[t[3 * i]], e1 = p[t[3 * i + 1]] - v0, e2 = p[t[3 * i + 2]] - v0;
                var pv = Vector3.Cross(dir, e2); float det = Vector3.Dot(e1, pv);
                if (System.Math.Abs(det) < 1e-12f) continue;
                float inv = 1f / det; var tv = o - v0; float u = Vector3.Dot(tv, pv) * inv; if (u < 0f || u > 1f) continue;
                var qv = Vector3.Cross(tv, e1); float v = Vector3.Dot(dir, qv) * inv; if (v < 0f || u + v > 1f) continue;
                float s = Vector3.Dot(e2, qv) * inv; if (s >= 0f && s < hit) { hit = s; best = i; }
            }
            return best;
        }
        public float Dist(Vector3 q, List<int> tris)
        {
            float best = float.MaxValue;
            foreach (int i in tris) { float d = (ClosestOnTri(q, p[t[3 * i]], p[t[3 * i + 1]], p[t[3 * i + 2]]) - q).sqrMagnitude; if (d < best) best = d; }
            return best < float.MaxValue ? Mathf.Sqrt(best) : float.MaxValue;
        }
        public static Vector3 ClosestOn(Vector3 q, Vector3 a, Vector3 b, Vector3 c) { return ClosestOnTri(q, a, b, c); }
        // Ericson, Real-Time Collision Detection 5.1.5
        static Vector3 ClosestOnTri(Vector3 q, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 ab = b - a, ac = c - a, ap = q - a;
            float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap); if (d1 <= 0f && d2 <= 0f) return a;
            var bp = q - b; float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp); if (d3 >= 0f && d4 <= d3) return b;
            float vc = d1 * d4 - d3 * d2; if (vc <= 0f && d1 >= 0f && d3 <= 0f) return a + ab * (d1 / (d1 - d3));
            var cp = q - c; float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp); if (d6 >= 0f && d5 <= d6) return c;
            float vb = d5 * d2 - d1 * d6; if (vb <= 0f && d2 >= 0f && d6 <= 0f) return a + ac * (d2 / (d2 - d6));
            float va = d3 * d6 - d5 * d4; if (va <= 0f && (d4 - d3) >= 0f && (d5 - d6) >= 0f) return b + (c - b) * ((d4 - d3) / ((d4 - d3) + (d5 - d6)));
            float den = 1f / (va + vb + vc); return a + ab * (vb * den) + ac * (vc * den);
        }
    }
    class SifHair
    {
        public SkinnedMeshRenderer[] r; public Matrix4x4[] G;   // per renderer: mesh (bind) space -> SIFAS head frame
        public Vector3[] p; public int[] ri; public BoneWeight[] bw;   // every hair vertex in the head frame
        public Vector3[] raw;   // the same vertex in its mesh (bind) space (drift check)
        public TriSet tris;     // the hair triangles among p (all three corners hair vertices)
        public Matrix4x4 Q;   // outfit root space at rest -> SIFAS head frame (the head placed on the arcade head)
        public float unit;   // metres per head-frame unit
        public PGrid grid;
        public Matrix4x4[][] bps; public Transform[] dyna;   // per renderer its bind poses; the swinging hair bones (*Hair*_Dyna) (Bend)
        public void Index() { grid = new PGrid(p, 0.02f / unit); }
        // nearest hair vertex to q within max (head-frame units), -1 when none
        public int Near(Vector3 q, float max, out float dist) { return grid.Near(q, max, out dist); }
    }
    // SIFAS head ornaments under an arcade outfit (SIFAS-head mix). The default suit's hair mesh carries the school-uniform
    // ties / bows / clips as triangle islands of its own (ArcSifOrnament, made by notes/arcade_coverage/head_ornaments/tools/
    // sifornament.py). In the arcade the head ornament comes with the outfit: no member's arcade hair mesh carries one
    // (archhairorn.py over all 654 outfits), so they are hidden: a copy of the Hair mesh without those triangles (vertices,
    // weights, blend shapes as they are), given back on teardown. keepWith: the outfit's arcade head part has the same
    // ornament as a mesh of its own (Dia_acce, her pins), so the SIFAS one stays. -archdsifornament 1: always kept (old look).
    static readonly bool SifOrnKeep = ArcDance.Arg("-archdsifornament") == "1";
    static readonly Dictionary<Mesh, Mesh> ornSource = new Dictionary<Mesh, Mesh>();   // copy -> the SIFAS mesh it was made from
    SkinnedMeshRenderer ornR; Mesh ornOrig, ornCopy;
    void HideSifOrnaments(SkinnedMeshRenderer r, MeshData[] ds)
    {
        if (SifOrnKeep || r == null || r.sharedMesh == null) return;
        int k = System.Array.FindIndex(ArcSifOrnament.Heads, x => x.member == memberId);
        if (k < 0) return;
        var e = ArcSifOrnament.Heads[k];
        if (e.keepWith != null && ds.Any(d => d.part == 1 && d.name == e.keepWith)) { Debug.Log("[ARCHD] member " + slotN + " SIFAS ornaments kept: the outfit's head part has " + e.keepWith); return; }
        Mesh src; if (!ornSource.TryGetValue(r.sharedMesh, out src)) src = r.sharedMesh;   // a copy left by an outfit not torn down yet
        if (!src.isReadable || src.vertexCount != e.verts) { Debug.LogWarning("[ARCHD] member " + slotN + " SIFAS hair " + src.name + " (" + src.vertexCount + " vertices, readable " + src.isReadable + ") is not the listed head (suit " + e.suit + ", " + e.verts + " vertices): ornaments kept"); return; }
        int nv = src.vertexCount; var p = new int[nv]; for (int i = 0; i < nv; i++) p[i] = i;
        System.Func<int, int> F = a => { while (p[a] != a) { p[a] = p[p[a]]; a = p[a]; } return a; };
        var subs = new int[src.subMeshCount][];
        for (int s = 0; s < subs.Length; s++)
        {
            var t = subs[s] = src.GetTriangles(s);
            for (int i = 0; i + 2 < t.Length; i += 3) { int a = F(t[i]); p[F(t[i + 1])] = a; p[F(t[i + 2])] = a; }
        }
        var size = new int[nv]; for (int i = 0; i < nv; i++) size[F(i)]++;
        var cut = new bool[nv]; int cutV = 0;
        for (int j = 0; j < e.seed.Length; j++)
        {
            int rt0 = e.seed[j] < nv ? F(e.seed[j]) : -1;
            if (rt0 < 0 || size[rt0] != e.count[j]) { Debug.LogWarning("[ARCHD] member " + slotN + " SIFAS hair " + src.name + ": island at " + e.seed[j] + " has " + (rt0 < 0 ? 0 : size[rt0]) + " vertices, listed " + e.count[j] + ": ornaments kept"); return; }
            if (!cut[rt0]) { cut[rt0] = true; cutV += size[rt0]; }
        }
        var m = Instantiate(src); m.name = src.name + "_noorn";
        int cutT = 0; var keep = new List<int>();
        for (int s = 0; s < subs.Length; s++)
        {
            var t = subs[s]; keep.Clear();
            for (int i = 0; i + 2 < t.Length; i += 3) { if (cut[F(t[i])]) { cutT++; continue; } keep.Add(t[i]); keep.Add(t[i + 1]); keep.Add(t[i + 2]); }
            m.SetTriangles(keep, s, false);
        }
        made.Add(m); ornSource[m] = src; ornR = r; ornOrig = src; ornCopy = m; r.sharedMesh = m;
        Debug.Log("[ARCHD] member " + slotN + " SIFAS ornaments hidden: " + e.seed.Length + " islands, " + cutV + " vertices, " + cutT + " triangles of " + src.name);
    }
    void RestoreSifOrnaments()
    {
        if (ornR != null && ornR.sharedMesh == ornCopy) ornR.sharedMesh = ornOrig;
        if (ornCopy != null) ornSource.Remove(ornCopy);
        ornR = null; ornOrig = ornCopy = null;
    }

    // the visible SIFAS hair of this member (skinned renderers outside the outfit with a *Hair* bone under the head, not the
    // hidden body group) in the SIFAS head frame; outfitScale: the root scale Build gives the outfit after its meshes
    SifHair MakeSifHair(SkinnedMeshRenderer body, float outfitScale)
    {
        var grp = body.transform.parent != null && body.transform.parent.name == "mesh_body" ? body.transform.parent : null;
        var rs = new List<SkinnedMeshRenderer>(); var Gs = new List<Matrix4x4>();
        var P = new List<Vector3>(); var RI = new List<int>(); var BW = new List<BoneWeight>(); var RAW = new List<Vector3>(); var TR = new List<int>();
        foreach (var r in slot.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (r.transform.IsChildOf(root) || (grp != null && r.transform.IsChildOf(grp)) || r == body) continue;
            var bones = r.bones; var m = r.sharedMesh;
            if (m == null || bones == null || bones.Length == 0 || !bones.Any(b => b != null && b != sifHead && b.IsChildOf(sifHead) && b.name.IndexOf("Hair", System.StringComparison.Ordinal) >= 0)) continue;
            if (!m.isReadable) { Debug.LogWarning("[ARCHD] member " + slotN + ": SIFAS hair " + r.name + " not readable"); continue; }
            var bp = m.bindposes; var v = m.vertices; var w = m.boneWeights;
            if (bp.Length != bones.Length || w.Length != v.Length) continue;
            int hi = System.Array.IndexOf(bones, sifHead);
            Matrix4x4 G;
            if (hi >= 0) G = bp[hi];   // the head's bind pose: mesh space -> head frame at bind
            else
            {   // no head bone in it: through its most used bone as it stands now (at rest, before the first step)
                var tot = new float[bones.Length];
                foreach (var x in w) { tot[x.boneIndex0] += x.weight0; tot[x.boneIndex1] += x.weight1; tot[x.boneIndex2] += x.weight2; tot[x.boneIndex3] += x.weight3; }
                int b0 = System.Array.IndexOf(tot, tot.Max());
                if (bones[b0] == null) continue;
                G = sifHead.worldToLocalMatrix * bones[b0].localToWorldMatrix * bp[b0];
                Debug.Log("[ARCHD] member " + slotN + ": SIFAS hair " + r.name + " has no Head bone, head frame through " + bones[b0].name);
            }
            int ri = rs.Count; rs.Add(r); Gs.Add(G);
            // hair vertices only: weighted to the head or *Hair* bones alone (Nico's hair mesh also carries her earrings, *Earring*_Dyna)
            var ok = bones.Select(b => b != null && (b == sifHead || b.name.IndexOf("Hair", System.StringComparison.Ordinal) >= 0)).ToArray();
            var at = new int[v.Length];
            for (int k = 0; k < v.Length; k++)
            {
                var x = w[k]; at[k] = -1;
                if ((x.weight0 > 0f && !ok[x.boneIndex0]) || (x.weight1 > 0f && !ok[x.boneIndex1]) || (x.weight2 > 0f && !ok[x.boneIndex2]) || (x.weight3 > 0f && !ok[x.boneIndex3])) continue;
                at[k] = P.Count; P.Add(G.MultiplyPoint3x4(v[k])); RI.Add(ri); BW.Add(x); RAW.Add(v[k]);
            }
            var t = m.triangles;
            for (int k = 0; k + 2 < t.Length; k += 3) if (at[t[k]] >= 0 && at[t[k + 1]] >= 0 && at[t[k + 2]] >= 0) { TR.Add(at[t[k]]); TR.Add(at[t[k + 1]]); TR.Add(at[t[k + 2]]); }
        }
        if (rs.Count == 0) return null;
        var h = new SifHair { r = rs.ToArray(), G = Gs.ToArray(), p = P.ToArray(), ri = RI.ToArray(), bw = BW.ToArray(), raw = RAW.ToArray() };
        h.tris = new TriSet(h.p, TR.ToArray());
        h.unit = Mathf.Max(1e-6f, sifHead.lossyScale.x);
        h.Q = HeadQ(outfitScale);
        h.Index();
        return h;
    }
    // outfit root space at rest -> SIFAS head frame with the SIFAS head where LateUpdate puts it: on the arcade head, moved by
    // the seat. outfitScale: the root scale Build gives the outfit after its meshes (the root is at scale 1 while they are made)
    Matrix4x4 HeadQ(float outfitScale)
    {
        var rootF = root.localToWorldMatrix * Matrix4x4.Scale(Vector3.one * outfitScale);
        var ah = rootF.MultiplyPoint3x4(root.InverseTransformPoint(arcHead.position));
        var sh = sifHead.localToWorldMatrix; sh.SetColumn(3, new Vector4(ah.x, ah.y, ah.z, 1f));
        return Matrix4x4.Translate(-seat) * sh.inverse * rootF;
    }

    // Seat of the SIFAS head on the arcade head (SIFAS head mix; user 12-02: "the d130 ruffle looks moved a little up at the
    // front compared to the arcade"). LateUpdate used to put the SIFAS head bone exactly on the arcade Bip001_Head. The two heads
    // do not sit alike on their head bones: measured on Kanan (co0002 head, d130, rest, SIFAS head frame, plainhead/seat.py)
    // the SIFAS eyes are 29 mm lower than the arcade eyes, the nose 29, the chin 21, the crown 40; so everything the arcade
    // head carries (outfit pieces on Bip001_Head and its chains: d130's ruffle, hats, ribbons) sat ~3 cm higher on the SIFAS
    // face than on the arcade face. seat (SIFAS head frame) = the arcade eyes' centre - the SIFAS eyes' centre at rest: the
    // SIFAS head is put there every frame (sifHead.position = arcHead.position + its TransformVector(seat)), so her face is
    // where the arcade face is and the arcade's head pieces sit on it as on the arcade face. Eyes: the arcade head part's
    // *_eye_R* / *_eye_L* meshes (highlights *_hi* left out), the SIFAS "Eye" renderer, both by box centre. None found (Rina
    // board, a head without eyes): no seat, the head bone on the arcade head.
    // A SkinnedMeshRenderer's BakeMesh(m, true) gives the vertices in the renderer's space with its scale already applied, so
    // they go to the world by its position and rotation only (as ArcSwing / SkirtDrape do). The full localToWorldMatrix scaled
    // them twice, about the renderer's origin: the SIFAS head renderers (Eye, CombineFace) have theirs at the model's feet,
    // 1.39 m from the head, so a head scale of 1.0025 (Yoshiko, node scaling) put the measured face 3.5 mm off along the body
    // axis: the d116 prints were seated on a face that is not where it is drawn and sank into the drawn cheek (12-08, -archdhide
    // probe: 13 of 21 Yoshiko print vertices inside CombineFace in play; seat, face-front, hair context and hair dump fixed).
    // Except a SkinnedMeshRenderer with no bones (CombineFace: blend shapes only): its BakeMesh(m, true) is the same as
    // BakeMesh(m, false), the renderer's scale is not in it, and the GPU draws it through the full localToWorldMatrix. Without
    // the scale the measured face sat 0.3-4 mm off the drawn one (12-08 wdg: [PRDUMP] bake difference = |scale - 1| x 1.39 m on
    // all 9 d116 members; -arcswingshotsdepth 1 drew Ruby's face in front of her print at the light wedge while the probe
    // measured +0.12 mm behind; seated on the drawn face, the wedge is gone).
    static Matrix4x4 BakedToWorld(Renderer r)
    {
        var smr = r as SkinnedMeshRenderer;
        if (smr != null && smr.bones.Length == 0) return r.transform.localToWorldMatrix;
        return Matrix4x4.TRS(r.transform.position, r.transform.rotation, Vector3.one);
    }
    Vector3 seat;
    void SeatSifHead() { sifHead.position = arcHead.position + sifHead.TransformVector(seat); }
    void SeatHead(MeshData[] ds, float outfitScale)
    {
        seat = Vector3.zero;
        var Q = HeadQ(outfitScale);
        var arc = new List<Vector3>();
        foreach (var d in ds)
        {
            if (d.part != 1 || d.v == null) continue;
            var n = d.name.ToLowerInvariant();
            if ((!n.Contains("_eye_r") && !n.Contains("_eye_l")) || n.Contains("_hi")) continue;
            Vector3[] nrm; var rp = RestOf(d, out nrm);
            if (rp != null) foreach (var p in rp) arc.Add(Q.MultiplyPoint3x4(p));
        }
        var eye = slot.GetComponentsInChildren<SkinnedMeshRenderer>(true).FirstOrDefault(x => x.name == "Eye" && !x.transform.IsChildOf(root) && x.sharedMesh != null);
        if (arc.Count == 0 || eye == null) { Debug.Log("[ARCHD] member " + slotN + ": head seat none (" + (arc.Count == 0 ? "no arcade eye meshes" : "no SIFAS Eye renderer") + ")"); return; }
        var bm = new Mesh(); eye.BakeMesh(bm, true);
        var L = sifHead.worldToLocalMatrix * BakedToWorld(eye);
        var sif = bm.vertices.Select(p => L.MultiplyPoint3x4(p)).ToList(); Destroy(bm);
        if (sif.Count == 0) return;
        System.Func<List<Vector3>, Vector3> Mid = ps => { var b = new Bounds(ps[0], Vector3.zero); foreach (var p in ps) b.Encapsulate(p); return b.center; };
        seat = Mid(arc) - Mid(sif);
        float u = 1000f * Mathf.Max(1e-6f, sifHead.lossyScale.x);
        Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[ARCHD] member {0}: head seat {1:F1} mm (head frame x {2:F1} y {3:F1} z {4:F1} mm; up = -x, face = z) from {5} arcade / {6} SIFAS eye vertices",
            slotN, seat.magnitude * u, seat.x * u, seat.y * u, seat.z * u, arc.Count, sif.Count));
    }
    // The neck under the seated head (user 12-03, 11078 Kanan d405: "her neck is flying", a dark band under the jaw). The body
    // skin mesh (the outfit's "<member>_body" skin, or a part-0 mesh on the arcade face's texture) carries the top of the neck
    // on Bip001_Head: in the arcade it runs up under the arcade chin, and that part of the face texture is the shaded underside of
    // the chin. SeatHead puts the SIFAS head `seat` away from the arcade head (Kanan d405: 19.4 mm, up 18.8, back 4.7), but the
    // neck top stayed on the arcade head, so under the SIFAS chin the shaded neck top showed as a ring (gone with
    // an unseated head: the SIFAS chin then covers it as the arcade chin does). The head-weighted vertices of the body skin now
    // move with the SIFAS head by the seat, each by its share of skin weight under the arcade head (SdHeadMove), so the neck
    // meets the SIFAS chin as it does unseated; the neck-weighted vertices stay on the body.
    static readonly bool SeatTops = ArcDance.Arg("-archdseattops") != "0";
    void SeatNeck(MeshData[] ds, float outfitScale, MeshData[] olds)
    {
        if (seat.sqrMagnitude < 1e-12f) return;
        var Q = HeadQ(outfitScale); var Mr = Q.inverse * Matrix4x4.Translate(seat) * Q; var w2r = root.worldToLocalMatrix;
        var inHead = new bool[nodes.Length]; for (int i = 0; i < nodes.Length; i++) inHead[i] = nodes[i] == arcHead || nodes[i].IsChildOf(arcHead);
        var none = new bool[nodes.Length];
        var faceCols = new HashSet<int>(ds.Where(x => x.part == 1 && (x.name ?? "").IndexOf("hair", System.StringComparison.OrdinalIgnoreCase) < 0).Select(x => x.col));
        for (int di = 0; di < ds.Length; di++)
        {
            var d = ds[di]; if (d.skip || d.part != 0 || d.v == null || d.node >= 0) continue;
            // the arcade "tops" part (choker, collar, neck band) wraps that neck: its head-weighted vertices move with it, or the
            // neck inside it moved up and back by the seat while the band stayed, and its inner rim showed above the neck
            // (Hanamaru d127 c17_hanamaru_MHR_topsacce, 91430 at 88.4 s: the band tilted open with her head; user report 12-14).
            // -archdseattops 0 (A/B): the tops pieces stay on the arcade head.
            bool tops = SeatTops && (d.name ?? "").IndexOf("tops", System.StringComparison.OrdinalIgnoreCase) >= 0;
            if ((!faceCols.Contains(d.col) || d.headX) && !tops && (d.name ?? "").IndexOf("body", System.StringComparison.OrdinalIgnoreCase) < 0) continue;   // a head extra: by name only
            int nMoved = 0, nPart = 0; float wu;
            MeshData nd = null, od = null; Vector3[] ov0 = null;
            for (int k = 0; k < d.nv; k++)
            {
                var x = d.bw[k]; bool head = false;
                int[] ix = { x.boneIndex0, x.boneIndex1, x.boneIndex2, x.boneIndex3 }; float[] wx = { x.weight0, x.weight1, x.weight2, x.weight3 };
                for (int j = 0; j < 4 && !head; j++) { int bn = ix[j] >= 0 && ix[j] < d.bones.Length ? d.bones[ix[j]] : -1; head = wx[j] > 0f && bn >= 0 && bn < nodes.Length && inHead[bn]; }
                if (!head) continue;
                if (nd == null) { nd = d.WithTri(d.tri); nd.v = (Vector3[])nd.v.Clone(); if (nd.n != null) nd.n = (Vector3[])nd.n.Clone(); ds[di] = nd; }   // never the parsed (cached) arrays
                float wh = SdHeadMove(nd, k, inHead, none, Mr, w2r, out wu);
                if (wh <= 0f) continue;
                nMoved++; if (wh < 1f) nPart++;
                if (olds != null && olds[di] != null)
                {
                    if (od == null) { ov0 = olds[di].v; od = olds[di].WithTri(olds[di].tri); od.v = (Vector3[])od.v.Clone(); if (od.n != null) od.n = (Vector3[])od.n.Clone(); olds[di] = od; }
                    SdHeadMove(od, k, inHead, none, Mr, w2r, out wu);
                }
            }
            // a tops piece moves as rigid islands: each connected part by the mean move of its vertices. Per vertex, the parts
            // whose head weight changes across them were stretched (Mari d113 c18_Mari_BM_topsA: the brooch drawn ~20% taller)
            int nIsl = 0;
            if (tops && nd != null) { nIsl = RigidIslands(d.v, nd); if (od != null && ov0 != null) RigidIslands(ov0, od); }
            if (nMoved > 0) Debug.Log("[ARCHD] member " + slotN + " neck: " + d.name + " " + nMoved + " head-weighted vertices moved with the seated head (" + nPart + " partly)" + (nIsl > 0 ? ", " + nIsl + " rigid islands" : ""));
        }
    }
    // Each connected part (by shared vertices of its triangles) of a moved mesh gets the mean move of its vertices: v = v0 + mean(v - v0).
    // Returns the number of parts that moved.
    static int RigidIslands(Vector3[] v0, MeshData m)
    {
        int n = m.v.Length; var par = new int[n]; for (int i = 0; i < n; i++) par[i] = i;
        System.Func<int, int> F = null; F = i => { while (par[i] != i) { par[i] = par[par[i]]; i = par[i]; } return i; };
        if (m.tri != null) for (int t = 0; t + 2 < m.tri.Length; t += 3) { int a = F(m.tri[t]), b = F(m.tri[t + 1]), c = F(m.tri[t + 2]); par[b] = a; par[F(c)] = a; }
        // vertices split at UV / normal seams share a position: welded, or every seam tore the piece apart (Mari's collar in strips)
        var at = new Dictionary<Vector3Int, int>();
        for (int i = 0; i < n; i++)
        {
            var key = new Vector3Int(Mathf.RoundToInt(v0[i].x * 1e5f), Mathf.RoundToInt(v0[i].y * 1e5f), Mathf.RoundToInt(v0[i].z * 1e5f)); int j;
            if (at.TryGetValue(key, out j)) { int a = F(j), b = F(i); if (a != b) par[b] = a; } else at[key] = i;
        }
        var sum = new Dictionary<int, Vector3>(); var cnt = new Dictionary<int, int>();
        for (int i = 0; i < n; i++) { int r = F(i); Vector3 s; sum.TryGetValue(r, out s); sum[r] = s + (m.v[i] - v0[i]); int c; cnt.TryGetValue(r, out c); cnt[r] = c + 1; }
        int moved = 0; foreach (var kv in sum) if (kv.Value.sqrMagnitude > 1e-14f) moved++;
        for (int i = 0; i < n; i++) { int r = F(i); m.v[i] = v0[i] + sum[r] / cnt[r]; }
        return moved;
    }
    // Glasses on the SIFAS face (user 12-03, Chika d432 "Maid in Residence (Special Color)": the glasses sit too close to the
    // face). Every d432 outfit has a *_megane mesh, rigid on Bip001_Head; it keeps its arcade rest place in the head frame (eye
    // seat, SeatHead). The two faces differ in depth: with the eyes seated, the SIFAS face around the eyes stands farther forward
    // than the arcade face, most at the nose bridge (gap along the face axis, 9 Aqours: under the glasses' bridge 2.2-6.5 mm
    // less than on the arcade face, under the rims 0.5-4.1 mm less), so the bridge sank into the SIFAS nose (Chika: arcade
    // bridge gap 3.9 mm, SIFAS -2.2; rims 5.5 / 3.0) and the rims sat on the lashes (maid_glasses/NOTES.md). Rule: a face-front
    // piece is an outfit mesh (part 0) whose vertices are all on the arcade head bone alone, with at least FfMin vertices in
    // front of the arcade face (a ray along the head's face axis, gap 0..FfReach) inside the arcade eyes' box grown by FfGrow,
    // on both sides of the eyes' middle. Glasses rest on the nose: the piece moves along the face axis by the median over its
    // bridge vertices (those within FfGrow of the eyes' middle) of (arcade face gap - SIFAS face gap), so its bridge keeps the
    // arcade's clearance over the SIFAS nose (the rims end up a little farther from the face than on the arcade: the SIFAS
    // face is flatter). The SIFAS face: the head's visible renderers outside the hair (as MakeHairCtx), baked as they stand.
    // A moved piece is left out of the set-down (SetDownHeadAcce): its temples run within SdLink of the headdress (acce), and
    // Dia's and Ruby's glasses had been clustered with it and moved by its fit onto the SIFAS hair (Dia 16.8 mm forward, Ruby
    // 5.6 mm and scale 1.023: Dia's lenses stood ~20 mm off her face). Logged: [ARCHD]
    // member N face-front ...
    const float FfGrow = 0.006f, FfReach = 0.03f, FfMove = 0.015f; const int FfMin = 20, FfBridgeMin = 8;
    void SeatFaceFront(MeshData[] ds, float outfitScale, MeshData[] olds, SkinnedMeshRenderer body, System.Func<int, string> texPath)
    {
        int hb =System.Array.IndexOf(nodes, arcHead); if (hb < 0) return;
        var Q = HeadQ(outfitScale); var Qi = Q.inverse; var w2r = root.worldToLocalMatrix;
        // arcade face and eyes at rest (head frame); eye box
        var AP = new List<Vector3>(); var AT = new List<int>(); var eye = new List<Vector3>();
        foreach (var d in ds)
        {
            if (d.part != 1 || d.v == null || d.tri == null) continue;
            var n = (d.name ?? "").ToLowerInvariant();
            bool isEye = (n.Contains("_eye_r") || n.Contains("_eye_l")) && !n.Contains("_hi");
            if (!isEye && !n.EndsWith("_face")) continue;
            Vector3[] nr; var rp = RestOf(d, out nr); if (rp == null) continue;
            int o = AP.Count; foreach (var p in rp) { var q = Q.MultiplyPoint3x4(p); AP.Add(q); if (isEye) eye.Add(q); }
            foreach (int i in d.tri) AT.Add(o + i);
        }
        if (eye.Count == 0 || AT.Count == 0) return;
        // SIFAS face (head frame, as it stands)
        var grp = body != null && body.transform.parent != null && body.transform.parent.name == "mesh_body" ? body.transform.parent : null;
        var SP = new List<Vector3>(); var ST = new List<int>(); var h2w = sifHead.worldToLocalMatrix;
        foreach (var r in slot.GetComponentsInChildren<Renderer>(true))
        {
            if (r.transform.IsChildOf(root) || (grp != null && r.transform.IsChildOf(grp)) || r == body || !r.enabled || !r.gameObject.activeInHierarchy) continue;
            var smr = r as SkinnedMeshRenderer; var mf = smr == null ? r.GetComponent<MeshFilter>() : null; var m = smr != null ? smr.sharedMesh : mf != null ? mf.sharedMesh : null;
            if (m == null || m.vertexCount <= 60) continue;
            if (smr != null && smr.bones != null && smr.bones.Any(b => b != null && b != sifHead && b.IsChildOf(sifHead) && b.name.IndexOf("Hair", System.StringComparison.Ordinal) >= 0)) continue;
            if (smr == null && !m.isReadable) continue;
            Vector3[] v; int[] t;
            if (smr != null) { var bm = new Mesh(); smr.BakeMesh(bm, true); v = bm.vertices; t = bm.triangles; Destroy(bm); } else { v = m.vertices; t = m.triangles; }
            var L = h2w * (smr != null ? BakedToWorld(r) : r.transform.localToWorldMatrix); int o = SP.Count;
            if (HideRx == "probe") Debug.Log("[ARCHD] member " + slotN + " probe: seat-time SIFAS face set: " + r.name + " (" + v.Length + " v" + (smr != null ? ", skinned, " + smr.bones.Length + " bones" : "") + ", in the head frame at " + (sifHead.InverseTransformPoint(r.transform.position) * 1000f).ToString("F2") + " mm turned " + (Quaternion.Inverse(sifHead.rotation) * r.transform.rotation).eulerAngles.ToString("F2") + ")");
            foreach (var p in v) SP.Add(L.MultiplyPoint3x4(p)); foreach (int i in t) ST.Add(o + i);
        }
        if (ST.Count == 0) return;
        var arcF = new TriSet(AP.ToArray(), AT.ToArray()); var sifF = new TriSet(SP.ToArray(), ST.ToArray());
        float u = Mathf.Max(1e-6f, sifHead.lossyScale.x), grow = FfGrow / u, reach = FfReach / u, mm = 1000f * u;
        Vector3 elo = eye[0], ehi = eye[0]; foreach (var p in eye) { elo = Vector3.Min(elo, p); ehi = Vector3.Max(ehi, p); }
        float ymid = 0.5f * (elo.y + ehi.y), far = 1f / u;
        // gap along the face axis (+z) from the front-most surface under q's (x, y); NaN: none
        System.Func<TriSet, Vector3, float> Gap = (ts, q) =>
        {
            var col = ts.InBox(new Vector3(q.x - 1e-4f, q.y - 1e-4f, -far), new Vector3(q.x + 1e-4f, q.y + 1e-4f, far));
            float s; return ts.Ray(new Vector3(q.x, q.y, far), Vector3.back, col, out s) < 0 ? float.NaN : q.z - (far - s);
        };
        var ic = System.Globalization.CultureInfo.InvariantCulture;
        SeatFacePrint(ds, olds, Q, Qi, w2r, arcF, sifF, mm, texPath);
        for (int di = 0; di < ds.Length; di++)
        {
            var d = ds[di]; if (d.skip || d.part != 0 || d.v == null || d.faceFront) continue;
            if (d.node >= 0 ? d.node != hb : d.bw == null || d.bones == null) continue;
            bool rigid = true;
            if (d.node < 0)
                for (int k = 0; k < d.nv && rigid; k++)
                {
                    var x = d.bw[k];
                    rigid = (x.weight0 <= 0f || d.bones[x.boneIndex0] == hb) && (x.weight1 <= 0f || d.bones[x.boneIndex1] == hb)
                         && (x.weight2 <= 0f || d.bones[x.boneIndex2] == hb) && (x.weight3 <= 0f || d.bones[x.boneIndex3] == hb);
                }
            if (!rigid) continue;
            Vector3[] nr; var rp = RestOf(d, out nr); if (rp == null) continue;
            var diff = new List<float>(); var bridge = new List<float>(); int nL = 0, nR = 0;
            for (int k = 0; k < rp.Length; k++)
            {
                var q = Q.MultiplyPoint3x4(rp[k]);
                if (q.x < elo.x - grow || q.x > ehi.x + grow || q.y < elo.y - grow || q.y > ehi.y + grow) continue;
                float ga = Gap(arcF, q); if (float.IsNaN(ga) || ga < 0f || ga > reach) continue;
                float gs = Gap(sifF, q); if (float.IsNaN(gs)) continue;
                diff.Add(ga - gs); if (q.y < ymid) nL++; else nR++;
                if (Mathf.Abs(q.y - ymid) < grow) bridge.Add(ga - gs);
            }
            if (diff.Count < FfMin || nL == 0 || nR == 0 || bridge.Count < FfBridgeMin) continue;
            float dz = Median(bridge.ToArray());
            if (Mathf.Abs(dz) > FfMove / u) { Debug.LogWarning(string.Format(ic, "[ARCHD] member {0} face-front: {1} would move {2:F1} mm, over {3:F0}: left", slotN, d.name, dz * mm, FfMove * 1000f)); continue; }
            var dr = Qi.MultiplyVector(new Vector3(0f, 0f, dz));   // root space
            System.Func<MeshData, MeshData> Move = s =>
            {
                var c = s.WithTri(s.tri); c.v = (Vector3[])s.v.Clone(); c.faceFront = true;   // never the parsed (cached) arrays
                if (c.node >= 0) { var dl = (w2r * nodes[c.node].localToWorldMatrix).inverse.MultiplyVector(dr); for (int k = 0; k < c.nv; k++) c.v[k] += dl; return c; }
                // rest = (sum of w_j J_j) v over the vertex's entries (RestOf), so the move in bind space is that blend's
                // inverse applied to dr (every d432 megane has one entry, Bip001_Head: then it is that bone's alone)
                var Jb = new Matrix4x4[c.bones.Length];
                for (int b = 0; b < Jb.Length; b++) Jb[b] = c.bones[b] >= 0 && c.bones[b] < nodes.Length ? w2r * nodes[c.bones[b]].localToWorldMatrix * c.bp[b] : c.bp[b];
                for (int k = 0; k < c.nv; k++)
                {
                    var x = c.bw[k]; int[] ix = { x.boneIndex0, x.boneIndex1, x.boneIndex2, x.boneIndex3 }; float[] wx = { x.weight0, x.weight1, x.weight2, x.weight3 };
                    var A = new Matrix4x4(); float ws = 0f;
                    for (int j = 0; j < 4; j++) if (wx[j] > 0f) { for (int e = 0; e < 16; e++) A[e] += wx[j] * Jb[ix[j]][e]; ws += wx[j]; }
                    if (ws <= 0f) continue; for (int e = 0; e < 16; e++) A[e] /= ws;
                    c.v[k] += A.inverse.MultiplyVector(dr);
                }
                return c;
            };
            ds[di] = Move(d);
            if (olds != null && olds[di] != null) olds[di] = Move(olds[di]);
            Debug.Log(string.Format(ic, "[ARCHD] member {0} face-front: {1} moved {2:F2} mm along the face (bridge {3} vertices; {4} in front of the eyes, {5}/{6} sides, their gap change median {7:F2} mm)", slotN, d.name, dz * mm, bridge.Count, diff.Count, nL, nR, Median(diff.ToArray()) * mm));
        }
    }
    // The d116 cheek prints on the SIFAS face (head extras, HeadExtra): *_miracle_face_print is a small mesh (20-24 v) on a node
    // of its own, drawn just over the arcade cheek (its own geometry and texture, not a part of the face texture). Kept at its
    // arcade place (eye seat) it would sink into or float over the SIFAS cheek, whose depth differs (SeatFaceFront: up to
    // 6.5 mm around the eyes). Each vertex moves off the SIFAS face (along the direction from its closest SIFAS face point)
    // by (arcade face gap - SIFAS face gap), so it keeps the arcade's clearance over the cheek point by point (the gap: signed
    // distance to the closest face point within SdNear); a vertex with no face point that near on either face takes the median
    // move of the others. Marked faceFront: not a set-down cluster. Logged: [ARCHD] member N face print ...
    // One print triangle (arcade corners pa, pb, pc in the head frame; seated = + oa, ob, oc; out: the corners' summed
    // off-the-face direction, for the normal's side): the largest shortfall of its clearance over the SIFAS face against the
    // arcade's at the same place (SeatFacePrint, the face against the triangles); NaN: no SIFAS face under it.
    // the arcade face's outward normal (turned to the face side, +z, as SeatFacePrint's gap) at its point closest to p within
    // near; zero when none
    static Vector3 ArcOut(TriSet arcF, Vector3 p, float near)
    {
        float best = near * near; Vector3 o = Vector3.zero;
        foreach (int i in arcF.InBox(p - Vector3.one * near, p + Vector3.one * near))
        {
            Vector3 a = arcF.p[arcF.t[3 * i]], b = arcF.p[arcF.t[3 * i + 1]], c = arcF.p[arcF.t[3 * i + 2]];
            float d2 = (TriSet.ClosestOn(p, a, b, c) - p).sqrMagnitude; if (d2 > best) continue;
            var n = Vector3.Cross(b - a, c - a); if (n.sqrMagnitude < 1e-20f) continue;
            best = d2; o = n.normalized; if (o.z < 0f) o = -o;
        }
        return o;
    }
    static float PrintTriShort(Vector3 pa, Vector3 pb, Vector3 pc, Vector3 oa, Vector3 ob, Vector3 oc, Vector3 outDir, Vector2 ua, Vector2 ub, Vector2 uc, System.Func<Vector2, bool> drawn, TriSet arcF, TriSet sifF, float near)
    {
        Vector3 sa = pa + oa, sb = pb + ob, sc = pc + oc;
        var n = Vector3.Cross(sb - sa, sc - sa); if (n.sqrMagnitude < 1e-20f) return float.NaN; n.Normalize();
        var na = Vector3.Cross(pb - pa, pc - pa).normalized;
        // the face side from the arcade face under the arcade triangle (ArcOut); the seated triangle has the same winding. The
        // corners' summed off-the-face direction only when no arcade face is that near: at the cheek edge it can point into the
        // face (closest points to the side) and turned the measure over (star 12-08: Mari 1.7 mm of face in front measured as 0)
        var ao = ArcOut(arcF, (pa + pb + pc) / 3f, near);
        float flip = ao.sqrMagnitude > 0.5f ? (Vector3.Dot(na, ao) < 0f ? -1f : 1f) : (Vector3.Dot(n, outDir) < 0f ? -1f : 1f); n *= flip; na *= flip;
        var e1 = (sb - sa).normalized; var e2 = Vector3.Cross(n, e1);
        System.Func<Vector3, Vector2> P2 = x => new Vector2(Vector3.Dot(x - sa, e1), Vector3.Dot(x - sa, e2));
        var T = new[] { P2(sa), P2(sb), P2(sc) };
        float area = (T[1].x - T[0].x) * (T[2].y - T[0].y) - (T[1].y - T[0].y) * (T[2].x - T[0].x); if (Mathf.Abs(area) < 1e-20f) return float.NaN;
        float sg = Mathf.Sign(area);
        Vector3 lo = Vector3.Min(sa, Vector3.Min(sb, sc)) - Vector3.one * near, hi = Vector3.Max(sa, Vector3.Max(sb, sc)) + Vector3.one * near;
        var arcCol = arcF.InBox(Vector3.Min(pa, Vector3.Min(pb, pc)) - Vector3.one * near, Vector3.Max(pa, Vector3.Max(pb, pc)) + Vector3.one * near);
        float best = float.NaN;
        foreach (int i in sifF.InBox(lo, hi))
        {
            Vector3 f0 = sifF.p[sifF.t[3 * i]], f1 = sifF.p[sifF.t[3 * i + 1]], f2 = sifF.p[sifF.t[3 * i + 2]];
            var F = new[] { P2(f0), P2(f1), P2(f2) }; float h0 = Vector3.Dot(f0 - sa, n), h1 = Vector3.Dot(f1 - sa, n), h2 = Vector3.Dot(f2 - sa, n);
            float fd = (F[1].x - F[0].x) * (F[2].y - F[0].y) - (F[1].y - F[0].y) * (F[2].x - F[0].x); if (Mathf.Abs(fd) < 1e-12f) continue;   // seen edge-on
            var poly = new List<Vector2>(F);
            for (int e = 0; e < 3 && poly.Count > 0; e++)
            {
                Vector2 ea = T[e], eb = T[(e + 1) % 3]; var o = new List<Vector2>();
                System.Func<Vector2, float> In = q => sg * ((eb.x - ea.x) * (q.y - ea.y) - (eb.y - ea.y) * (q.x - ea.x));
                for (int j = 0; j < poly.Count; j++)
                {
                    Vector2 p = poly[j], q = poly[(j + 1) % poly.Count]; float fp = In(p), fq = In(q);
                    if (fp >= 0f) o.Add(p);
                    if ((fp >= 0f) != (fq >= 0f)) o.Add(p + fp / (fp - fq) * (q - p));
                }
                poly = o;
            }
            foreach (var p in poly)
            {
                // the face's height over the print plane at p, and p's place in the print triangle
                float u = ((p.x - F[0].x) * (F[2].y - F[0].y) - (p.y - F[0].y) * (F[2].x - F[0].x)) / fd, v = ((F[1].x - F[0].x) * (p.y - F[0].y) - (F[1].y - F[0].y) * (p.x - F[0].x)) / fd;
                float h = h0 + u * (h1 - h0) + v * (h2 - h0);
                float wb = ((p.x - T[0].x) * (T[2].y - T[0].y) - (p.y - T[0].y) * (T[2].x - T[0].x)) / area, wc = ((T[1].x - T[0].x) * (p.y - T[0].y) - (T[1].y - T[0].y) * (p.x - T[0].x)) / area;
                if (drawn != null && !drawn((1f - wb - wc) * ua + wb * ub + wc * uc)) continue;   // a clear texel of the print: nothing drawn there
                var p0 = (1f - wb - wc) * pa + wb * pb + wc * pc;
                // the arcade's clearance there: along the arcade triangle's normal to the arcade face (first surface from near in front)
                float s; if (arcF.Ray(p0 + na * near, -na, arcCol, out s) < 0 || s > 2f * near) continue;   // no arcade face within near
                float req = Mathf.Max(0f, s - near), sh = req + h;   // clearance now = -h
                if (float.IsNaN(best) || sh > best) best = sh;
            }
        }
        return best;
    }
    // The print split (SeatFacePrint, star 12-08): edges are not split below PrintSplitMin mm, at most PrintSplitRounds rounds,
    // at most PrintSplitMaxV vertices a print (numeric limits of the split, not arcade values)
    const float PrintSplitMin = 0.5f; const int PrintSplitRounds = 8, PrintSplitMaxV = 512;
    // s with its triangles tri and the vertices mids adds (per added vertex the two it lies between, in order: an edge may end
    // at an earlier added vertex): position, normal and uv at the middle; a rigid mesh without blend shapes only (node >= 0)
    static MeshData PrintSplit(MeshData s, List<int> mids, int[] tri)
    {
        var c = s.WithTri(tri); int n0 = s.nv, n = mids.Count / 2; c.nv = n0 + n; c.mid = mids.ToArray();
        c.v = new Vector3[n0 + n]; System.Array.Copy(s.v, c.v, n0);
        if (s.n != null) { c.n = new Vector3[n0 + n]; System.Array.Copy(s.n, c.n, n0); }
        if (s.uv != null) { c.uv = new Vector2[n0 + n]; System.Array.Copy(s.uv, c.uv, n0); }
        for (int k = 0; k < n; k++)
        {
            int a = mids[2 * k], b = mids[2 * k + 1], m = n0 + k;
            c.v[m] = 0.5f * (c.v[a] + c.v[b]);
            if (c.n != null) c.n[m] = (c.n[a] + c.n[b]).normalized;
            if (c.uv != null) c.uv[m] = 0.5f * (c.uv[a] + c.uv[b]);
        }
        return c;
    }
    void SeatFacePrint(MeshData[] ds, MeshData[] olds, Matrix4x4 Q, Matrix4x4 Qi, Matrix4x4 w2r, TriSet arcF, TriSet sifF, float mm, System.Func<int, string> texPath)
    {
        var ic = System.Globalization.CultureInfo.InvariantCulture;
        for (int di = 0; di < ds.Length; di++)
        {
            var d = ds[di]; if (!d.headX || d.v == null || (d.name ?? "").IndexOf("face_print", System.StringComparison.OrdinalIgnoreCase) < 0) continue;
            Vector3[] nr; var rp = RestOf(d, out nr); if (rp == null) continue;
            var off = new Vector3[rp.Length]; var ok = new bool[rp.Length]; var got = new List<float>(); var gaps = new List<float>();
            // on the cheek: each gap is the signed distance to the closest face point within SdNear (the set-down's contact
            // rule), signed by that triangle's normal turned to the face side (+z). Two rounds measured along the face axis
            // instead and failed at the cheek edge, where the prints sit: from the front the ray met SIFAS side hair that is not on
            // Hair bones (Yoshiko d116: SIFAS gap -26 mm, the print pushed 15 mm off the cheek); from SdNear in front it missed the
            // narrower SIFAS cheek and met the face's side far behind (dz -34 / -43 mm, smoke 12-08). A vertex with no face point
            // within SdNear on either face (it overhangs the arcade face) takes the median move of the others.
            float near = SdNear * 1000f / mm; int nOver = 0;
            System.Func<TriSet, Vector3, Vector3[], float> G = (ts, q, nOut) =>
            {
                var col = ts.InBox(q - new Vector3(near, near, near), q + new Vector3(near, near, near));
                float best = near * near; int bi = -1; Vector3 bc = q;
                foreach (int i in col)
                {
                    var cpt = TriSet.ClosestOn(q, ts.p[ts.t[3 * i]], ts.p[ts.t[3 * i + 1]], ts.p[ts.t[3 * i + 2]]); float d2 = (cpt - q).sqrMagnitude;
                    if (d2 <= best) { best = d2; bi = i; bc = cpt; }
                }
                if (bi < 0) return float.NaN;
                var n = Vector3.Cross(ts.p[ts.t[3 * bi + 1]] - ts.p[ts.t[3 * bi]], ts.p[ts.t[3 * bi + 2]] - ts.p[ts.t[3 * bi]]).normalized; if (n.z < 0f) n = -n;
                var dv = q - bc; float g = Vector3.Dot(dv, n) >= 0f ? dv.magnitude : -dv.magnitude;
                if (nOut != null) nOut[0] = dv.magnitude > 1e-6f ? dv / g : n;   // unit, outward from the face
                return g;
            };
            var nb = new Vector3[1]; var nrm = new Vector3[rp.Length];
            for (int k = 0; k < rp.Length; k++)
            {
                var q = Q.MultiplyPoint3x4(rp[k]); float ga = G(arcF, q, null), gs = G(sifF, q, nb); nrm[k] = Vector3.forward;
                if (float.IsNaN(ga) || float.IsNaN(gs)) { nOver++; continue; }
                off[k] = nb[0] * (ga - gs); nrm[k] = nb[0]; ok[k] = true; got.Add(ga - gs); gaps.Add(ga);
            }
            if (got.Count == 0) { Debug.LogWarning("[ARCHD] member " + slotN + " face print " + d.name + ": no face within " + (SdNear * 1000f).ToString("F0", ic) + " mm, left at the arcade place"); continue; }
            var okI = Enumerable.Range(0, rp.Length).Where(k => ok[k]).ToArray();
            var medV = new Vector3(Median(okI.Select(k => off[k].x).ToArray()), Median(okI.Select(k => off[k].y).ToArray()), Median(okI.Select(k => off[k].z).ToArray()));
            for (int k = 0; k < rp.Length; k++) if (!ok[k]) off[k] = medV;
            // the print's texture alpha (bottom-up rows, as DecodePng gives them): only its drawn texels need the clearance (its
            // clear corners overhang the SIFAS cheek edge, where the face rises up to 2 mm over the plane of the star's arm tips)
            System.Func<Vector2, bool> drawn = null; string tf = texPath(d.col); int tw = 0, th = 0; byte[] px = null;
            if (tf != null && File.Exists(tf)) { try { px = DecodePng(File.ReadAllBytes(tf), out tw, out th); } catch (System.Exception) { px = null; } }
            if (px != null) drawn = uv => { int x = Mathf.Clamp((int)(Mathf.Repeat(uv.x, 1f) * tw), 0, tw - 1), y = Mathf.Clamp((int)(Mathf.Repeat(uv.y, 1f) * th), 0, th - 1); return px[(y * tw + x) * 4 + 3] > 0; };
            else Debug.LogWarning("[ARCHD] member " + slotN + " face print " + d.name + ": texture " + tf + " not read, every texel counts as drawn");
            System.Func<int, Vector2> UvAt = k => d.uv != null && k < d.uv.Length ? d.uv[k] : Vector2.zero;
            // whether a triangle (its uv corners) covers a drawn texel: its corners and centre, then every texel centre inside it
            System.Func<Vector2, Vector2, Vector2, bool> TriDrawn = (ua, ub, uc) =>
            {
                if (px == null || drawn(ua) || drawn(ub) || drawn(uc) || drawn((ua + ub + uc) / 3f)) return true;
                Vector2 A = new Vector2(ua.x * tw, ua.y * th), Bv = new Vector2(ub.x * tw, ub.y * th), C = new Vector2(uc.x * tw, uc.y * th);
                float den = (Bv.x - A.x) * (C.y - A.y) - (Bv.y - A.y) * (C.x - A.x); if (Mathf.Abs(den) < 1e-9f) return false;
                int x0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(A.x, Mathf.Min(Bv.x, C.x)))), x1 = Mathf.Min(tw - 1, Mathf.CeilToInt(Mathf.Max(A.x, Mathf.Max(Bv.x, C.x))));
                int y0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(A.y, Mathf.Min(Bv.y, C.y)))), y1 = Mathf.Min(th - 1, Mathf.CeilToInt(Mathf.Max(A.y, Mathf.Max(Bv.y, C.y))));
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                    {
                        float pxc = x + 0.5f, pyc = y + 0.5f;
                        float u = ((pxc - A.x) * (C.y - A.y) - (pyc - A.y) * (C.x - A.x)) / den, v = ((Bv.x - A.x) * (pyc - A.y) - (Bv.y - A.y) * (pxc - A.x)) / den;
                        if (u >= 0f && v >= 0f && u + v <= 1f && px[(y * tw + x) * 4 + 3] > 0) return true;
                    }
                return false;
            };
            // The arm toward the ear (star 12-08). The arcade draws the print as it is stored (hooked on Kanan, Dia, Hanamaru,
            // Mari, Ruby d116: the stored vertex and index counts, its own vertex buffer, a triangle list, no hull / domain /
            // geometry shader), with a plain LEqual depth test and no bias, about 0.10 mm over its own cheek: its flat triangles
            // fit the arcade cheek. The SIFAS cheek is wider at the star's arm toward the ear and curves there under one flat arm
            // triangle: the face rose 1.6-3.4 mm over the drawn texels of that arm (Kanan 3.4, Dia 2.6, Hanamaru 2.5, Mari 1.6;
            // Chika 1.2, Ruby 1.2, Riko 0.6, You 0.3; -archdhide probe dump with the texture alpha, -arcswingshotsdepth 1), and
            // the arm was cut at the cheek edge. Moving the arm's corners cannot bend a flat triangle
            // (12-08 ruby: up to 3.8 mm out, nothing gained). So where a triangle covers a drawn texel (TriDrawn) and falls short of
            // the arcade's clearance (PrintTriShort over the whole triangle: its exact maximum can sit in a clear corner next to the
            // drawn texels), its longest edge is split at the middle (both triangles on that edge, so no crack); the new vertex
            // takes the middle of the arcade place and of the uv and is seated as below; repeated until no such triangle is left,
            // the edges reach PrintSplitMin or the print PrintSplitMaxV vertices. The star then bends over the SIFAS cheek at the
            // arcade's clearance, as the arcade star lies on the arcade cheek. The first build of this seated the new vertices by
            // the vertex rule above (closest face point): at the cheek edge that point lies to the side and moved Yoshiko's new
            // arm vertices 5-9 mm sideways (star 12-08, run after1).
            int nv0 = rp.Length, splitRounds = 0; var mids = new List<int>();
            if (d.tri != null && d.node >= 0 && d.nsh == 0)
            {
                float tolS = 0.05f / mm, minEdge = PrintSplitMin / mm;
                var RP = new List<Vector3>(rp); var OFF = new List<Vector3>(off); var NRM = new List<Vector3>(nrm);
                var UV = Enumerable.Range(0, nv0).Select(k => UvAt(k)).ToList(); var T = new List<int>(d.tri);
                for (; splitRounds < PrintSplitRounds; splitRounds++)
                {
                    var cut = new SortedSet<long>();
                    for (int t = 0; t + 2 < T.Count; t += 3)
                    {
                        int a = T[t], b = T[t + 1], c3 = T[t + 2];
                        Vector3 qa = Q.MultiplyPoint3x4(RP[a]), qb = Q.MultiplyPoint3x4(RP[b]), qc = Q.MultiplyPoint3x4(RP[c3]);
                        if (!TriDrawn(UV[a], UV[b], UV[c3])) continue;   // all clear: nothing drawn to keep in front
                        float sh = PrintTriShort(qa, qb, qc, OFF[a], OFF[b], OFF[c3], NRM[a] + NRM[b] + NRM[c3], UV[a], UV[b], UV[c3], null, arcF, sifF, near);
                        if (float.IsNaN(sh) || sh <= tolS) continue;
                        float lab = (qb - qa).sqrMagnitude, lbc = (qc - qb).sqrMagnitude, lca = (qa - qc).sqrMagnitude;
                        int e0 = a, e1 = b; float lm = lab;
                        if (lbc > lm) { e0 = b; e1 = c3; lm = lbc; }
                        if (lca > lm) { e0 = c3; e1 = a; lm = lca; }
                        if (Mathf.Sqrt(lm) < minEdge) continue;
                        cut.Add(((long)Mathf.Min(e0, e1) << 32) | (long)Mathf.Max(e0, e1));
                    }
                    if (cut.Count == 0) break;
                    if (RP.Count + cut.Count > PrintSplitMaxV) { Debug.LogWarning(string.Format(ic, "[ARCHD] member {0} face print {1}: split stopped at {2} vertices (cap {3})", slotN, d.name, RP.Count, PrintSplitMaxV)); break; }
                    foreach (long e in cut)
                    {
                        int a = (int)(e >> 32), b = (int)(e & 0xffffffffL), m = RP.Count;
                        // the normals of the triangles on this edge, seated and arcade, turned to the off-the-face side
                        Vector3 ns = Vector3.zero, na = Vector3.zero, outD = NRM[a] + NRM[b];
                        for (int t = 0; t + 2 < T.Count; t += 3)
                        {
                            int hitN = (T[t] == a || T[t + 1] == a || T[t + 2] == a ? 1 : 0) + (T[t] == b || T[t + 1] == b || T[t + 2] == b ? 1 : 0); if (hitN < 2) continue;
                            Vector3 s0 = Q.MultiplyPoint3x4(RP[T[t]]), s1 = Q.MultiplyPoint3x4(RP[T[t + 1]]), s2 = Q.MultiplyPoint3x4(RP[T[t + 2]]);
                            var nA = Vector3.Cross(s1 - s0, s2 - s0).normalized; var nS = Vector3.Cross(s1 + OFF[T[t + 1]] - s0 - OFF[T[t]], s2 + OFF[T[t + 2]] - s0 - OFF[T[t]]).normalized;
                            var ao = ArcOut(arcF, (s0 + s1 + s2) / 3f, near);   // the face side as PrintTriShort takes it
                            float fl = ao.sqrMagnitude > 0.5f ? (Vector3.Dot(nA, ao) < 0f ? -1f : 1f) : (Vector3.Dot(nS, outD) < 0f ? -1f : 1f); ns += fl * nS; na += fl * nA;
                        }
                        ns.Normalize(); na.Normalize();
                        RP.Add(0.5f * (RP[a] + RP[b])); UV.Add(0.5f * (UV[a] + UV[b])); mids.Add(a); mids.Add(b);
                        // seated at the middle of its seated edge, then out along the seated surface's normal where the SIFAS face
                        // there is nearer than the arcade's clearance at the same place (PrintTriShort's rule: the arcade's along the
                        // arcade normal to the arcade face, never under 0; the SIFAS face's along the seated normal, first surface from
                        // near in front); never in: where the SIFAS cheek falls away the ray met its side far behind (star 12-08, the
                        // first build of this pulled Ruby's arm tip 10 mm in); no face that near on either: the middle of its edge
                        var am = Q.MultiplyPoint3x4(RP[m]); var sm = 0.5f * (Q.MultiplyPoint3x4(RP[a]) + OFF[a] + Q.MultiplyPoint3x4(RP[b]) + OFF[b]);
                        var om = 0.5f * (OFF[a] + OFF[b]); float sA, sS;
                        var colA = arcF.InBox(am - Vector3.one * (2f * near), am + Vector3.one * (2f * near)); var colS = sifF.InBox(sm - Vector3.one * (2f * near), sm + Vector3.one * (2f * near));
                        if (ns.sqrMagnitude > 0.5f && arcF.Ray(am + na * near, -na, colA, out sA) >= 0 && sA <= 2f * near && sifF.Ray(sm + ns * near, -ns, colS, out sS) >= 0 && sS <= 2f * near)
                            om += ns * Mathf.Max(0f, Mathf.Max(0f, sA - near) - (sS - near));
                        OFF.Add(om); NRM.Add(ns.sqrMagnitude > 0.5f ? ns : (NRM[a] + NRM[b]).normalized);
                        int nt0 = T.Count;
                        for (int t = 0; t + 2 < nt0; t += 3)
                            for (int s = 0; s < 3; s++)
                            {
                                int x = T[t + s], y = T[t + (s + 1) % 3], z = T[t + (s + 2) % 3];
                                if (!((x == a && y == b) || (x == b && y == a))) continue;
                                T[t] = x; T[t + 1] = m; T[t + 2] = z; T.Add(m); T.Add(y); T.Add(z);   // same winding
                                break;
                            }
                    }
                }
                if (mids.Count > 0)
                {
                    rp = RP.ToArray(); off = OFF.ToArray(); nrm = NRM.ToArray(); var tri2 = T.ToArray();
                    d = PrintSplit(d, mids, tri2); ds[di] = d;
                    if (olds != null && olds[di] != null) olds[di] = PrintSplit(olds[di], mids, tri2);
                }
            }
            else if (d.tri != null) Debug.LogWarning("[ARCHD] member " + slotN + " face print " + d.name + ": skinned or with blend shapes, not split");
            // between the vertices: the print's flat triangles span a cheek of another curvature, so inside a triangle the SIFAS
            // cheek can rise through it (You d116: the star showed in fragments, smoke 12-08). Each triangle is sampled (15 points,
            // barycentric steps of 1/4); where the moved print's gap to the SIFAS face is under the arcade's gap at that point, each
            // corner of that triangle with weight there moves out along its own off-the-face direction by the largest such
            // shortfall it touches (samples with a face point within SdNear on both faces); repeated (at most 8 rounds, until none
            // falls short by over 0.05 mm) while the sample responds: a sample counts again only if its shortfall dropped since the
            // round before. Without that rule a few samples whose closest face point jumps elsewhere never responded and drove
            // their corners to the 15 mm cap in 8 rounds; with one round only, the star centres (the fan centre over the cheek's
            // bulge) kept a small hole (Chika, Ruby, 12-08). The first version pushed the whole print along the face axis once: on the cheek's
            // side, where these prints sit, the face looks sideways, so a push along the axis gained only part of the clearance
            // and 15-30 % of the samples stayed up to 1.5 mm inside the drawn face (the stars in fragments, 12-08 -archdhide probe).
            float push = 0f; int rounds = 0; var tot = new float[rp.Length]; float lim = FfMove / mm * 1000f, tol = 0.05f / mm;
            var prev = new Dictionary<int, float>();   // a sample's shortfall in the round before (sample id: triangle start * 32 + grid point)
            if (d.tri != null)
                for (; rounds < 8; rounds++)
                {
                    var need = new float[rp.Length]; float worst = 0f; var cur = new Dictionary<int, float>();
                    for (int t = 0; t + 2 < d.tri.Length; t += 3)
                    {
                        int a = d.tri[t], b = d.tri[t + 1], c3 = d.tri[t + 2];
                        if (a >= rp.Length || b >= rp.Length || c3 >= rp.Length) continue;
                        Vector3 qa = Q.MultiplyPoint3x4(rp[a]), qb = Q.MultiplyPoint3x4(rp[b]), qc = Q.MultiplyPoint3x4(rp[c3]);
                        for (int i = 0; i <= 4; i++) for (int j = 0; i + j <= 4; j++)
                        {
                            float wa = i / 4f, wb = j / 4f, wc = 1f - wa - wb;
                            var p0 = wa * qa + wb * qb + wc * qc; var p1 = p0 + wa * off[a] + wb * off[b] + wc * off[c3];
                            float ga = G(arcF, p0, null), gs = G(sifF, p1, null);
                            if (float.IsNaN(ga) || float.IsNaN(gs)) continue;
                            float sh = ga - gs; if (sh <= tol) continue;
                            int sid = t * 32 + i * 5 + j; float sp; cur[sid] = sh;
                            if (rounds > 0 && (!prev.TryGetValue(sid, out sp) || sh > sp - tol)) continue;   // it did not respond to the last move
                            worst = Mathf.Max(worst, sh);
                            if (wa > 0f) need[a] = Mathf.Max(need[a], sh); if (wb > 0f) need[b] = Mathf.Max(need[b], sh); if (wc > 0f) need[c3] = Mathf.Max(need[c3], sh);
                        }
                    }
                    prev = cur; if (worst <= tol) break;
                    for (int k = 0; k < rp.Length; k++) { float m2 = Mathf.Min(need[k], lim - tot[k]); if (m2 > 0f) { off[k] += nrm[k] * m2; tot[k] += m2; } }
                }
            // The face against the print's triangles (12-08 ruby): the 15 samples per triangle miss where the SIFAS face rises
            // between them. Ruby d116: a face vertex 0.17 mm in front of the star's triangle (8, 7, 4), 7.5 mm from its centre,
            // drawn as a light spot; Hanamaru / Kanan / Dia had opaque spots up to 1.2 mm in front (-archdhide probe dump,
            // notes/overnight/ruby_1208). So each face triangle near a print triangle is clipped to that triangle's prism (in its
            // plane); the face height over the plane is linear on the clipped piece, so its highest point is a corner of it (a face
            // vertex inside, a face edge crossing a print edge, or a print corner): exact, no sampling. Where that point's clearance
            // is under the arcade's clearance at the same place of the arcade print (along the arcade triangle's normal to the
            // arcade face; never under 0: the arcade star shows whole), the triangle's corners move out along their off-the-face
            // directions by the shortfall (divided by that direction's share of the triangle normal); rounds and the response rule
            // as above.
            float xPush = 0f; int xRounds = 0; float xLeft = 0f;
            if (d.tri != null)
            {
                var xprev = new Dictionary<int, float>(); var xtot = new float[rp.Length];
                for (; xRounds < 8; xRounds++)
                {
                    var need = new float[rp.Length]; float worst = 0f; var cur = new Dictionary<int, float>(); xLeft = 0f;
                    for (int t = 0; t + 2 < d.tri.Length; t += 3)
                    {
                        int a = d.tri[t], b = d.tri[t + 1], c3 = d.tri[t + 2];
                        if (a >= rp.Length || b >= rp.Length || c3 >= rp.Length) continue;
                        float sh = PrintTriShort(Q.MultiplyPoint3x4(rp[a]), Q.MultiplyPoint3x4(rp[b]), Q.MultiplyPoint3x4(rp[c3]), off[a], off[b], off[c3], nrm[a] + nrm[b] + nrm[c3], UvAt(a), UvAt(b), UvAt(c3), drawn, arcF, sifF, near);
                        if (float.IsNaN(sh) || sh <= tol) continue;
                        xLeft = Mathf.Max(xLeft, sh); cur[t] = sh; float sp;
                        if (xRounds > 0 && (!xprev.TryGetValue(t, out sp) || sh > sp - tol)) continue;   // it did not respond to the last move
                        worst = Mathf.Max(worst, sh);
                        var sa = Q.MultiplyPoint3x4(rp[a]) + off[a]; var n = Vector3.Cross(Q.MultiplyPoint3x4(rp[b]) + off[b] - sa, Q.MultiplyPoint3x4(rp[c3]) + off[c3] - sa).normalized;
                        if (Vector3.Dot(n, nrm[a] + nrm[b] + nrm[c3]) < 0f) n = -n;
                        foreach (int k in new[] { a, b, c3 }) need[k] = Mathf.Max(need[k], sh / Mathf.Max(0.5f, Vector3.Dot(nrm[k], n)));
                    }
                    xprev = cur; if (worst <= tol) break;
                    for (int k = 0; k < rp.Length; k++) { float m2 = Mathf.Min(need[k], lim - tot[k]); if (m2 > 0f) { off[k] += nrm[k] * m2; tot[k] += m2; xtot[k] += m2; } }
                }
                xPush = xtot.Max(); xLeft = 0f;   // what is left after the last move
                for (int t = 0; t + 2 < d.tri.Length; t += 3)
                {
                    int a = d.tri[t], b = d.tri[t + 1], c3 = d.tri[t + 2];
                    if (a >= rp.Length || b >= rp.Length || c3 >= rp.Length) continue;
                    float sh = PrintTriShort(Q.MultiplyPoint3x4(rp[a]), Q.MultiplyPoint3x4(rp[b]), Q.MultiplyPoint3x4(rp[c3]), off[a], off[b], off[c3], nrm[a] + nrm[b] + nrm[c3], UvAt(a), UvAt(b), UvAt(c3), drawn, arcF, sifF, near);
                    if (!float.IsNaN(sh)) xLeft = Mathf.Max(xLeft, sh);
                }
            }
            push = tot.Max();
            if (push >= lim - 1e-6f) Debug.LogWarning(string.Format(ic, "[ARCHD] member {0} face print {1}: a corner reached the {2:F0} mm push cap", slotN, d.name, FfMove * 1000f));
            if (HideRx == "probe" && d.tri != null)
            {   // TEST: the seated print against the seat-time face, as the probe measures it in play
                var gl = new List<float>();
                for (int t = 0; t + 2 < d.tri.Length; t += 3)
                {
                    int a = d.tri[t], b = d.tri[t + 1], c3 = d.tri[t + 2]; if (a >= rp.Length || b >= rp.Length || c3 >= rp.Length) continue;
                    Vector3 qa = Q.MultiplyPoint3x4(rp[a]) + off[a], qb = Q.MultiplyPoint3x4(rp[b]) + off[b], qc = Q.MultiplyPoint3x4(rp[c3]) + off[c3];
                    for (int i = 0; i <= 4; i++) for (int j = 0; i + j <= 4; j++) { float wa = i / 4f, wb = j / 4f; float g = G(sifF, wa * qa + wb * qb + (1f - wa - wb) * qc, null); if (!float.IsNaN(g)) gl.Add(g * mm); }
                }
                gl.Sort();
                if (gl.Count > 0) Debug.Log(string.Format(ic, "[ARCHD] member {0} probe: seated print vs seat-time face: samples min {1:F2} median {2:F2} mm, {3} of {4} inside", slotN, gl[0], gl[gl.Count / 2], gl.Count(x => x < 0f), gl.Count));
                // TEST dump (head frame, mm): print vertices (arcade place, seated, uv), its triangles, and the SIFAS / arcade face
                // triangles within 6 mm of the print's box ([PRDUMP] lines, read by notes/overnight/ruby_1208 tools)
                Vector3 blo = Vector3.one * 1e9f, bhi = -blo;
                for (int k = 0; k < rp.Length; k++) { var q = Q.MultiplyPoint3x4(rp[k]); blo = Vector3.Min(blo, Vector3.Min(q, q + off[k])); bhi = Vector3.Max(bhi, Vector3.Max(q, q + off[k])); }
                var pad = Vector3.one * (6f / mm); blo -= pad; bhi += pad;
                System.Func<Vector3, string> F3 = x => string.Format(ic, "{0:F4} {1:F4} {2:F4}", x.x * mm, x.y * mm, x.z * mm);
                for (int k = 0; k < rp.Length; k++)
                    Debug.Log(string.Format(ic, "[PRDUMP] seat {0} P {1} {2} {3} {4}", slotN, k, F3(Q.MultiplyPoint3x4(rp[k])), F3(Q.MultiplyPoint3x4(rp[k]) + off[k]), d.uv != null && k < d.uv.Length ? d.uv[k].x.ToString("F5", ic) + " " + d.uv[k].y.ToString("F5", ic) : "- -"));
                for (int t = 0; t + 2 < d.tri.Length; t += 3) Debug.Log(string.Format(ic, "[PRDUMP] seat {0} T {1} {2} {3}", slotN, d.tri[t], d.tri[t + 1], d.tri[t + 2]));
                foreach (var fs in new[] { new KeyValuePair<string, TriSet>("S", sifF), new KeyValuePair<string, TriSet>("A", arcF) })
                    foreach (int i in fs.Value.InBox(blo, bhi))
                        Debug.Log(string.Format(ic, "[PRDUMP] seat {0} {1} {2} {3} {4}", slotN, fs.Key, F3(fs.Value.p[fs.Value.t[3 * i]]), F3(fs.Value.p[fs.Value.t[3 * i + 1]]), F3(fs.Value.p[fs.Value.t[3 * i + 2]])));
            }
            System.Func<MeshData, MeshData> Move = s =>
            {
                var c = s.WithTri(s.tri); c.v = (Vector3[])s.v.Clone(); c.faceFront = true;   // never the parsed (cached) arrays
                Matrix4x4[] Jb = null; Matrix4x4 Ni = Matrix4x4.identity;
                if (c.node >= 0) Ni = (w2r * nodes[c.node].localToWorldMatrix).inverse;
                else { Jb = new Matrix4x4[c.bones.Length]; for (int b = 0; b < Jb.Length; b++) Jb[b] = c.bones[b] >= 0 && c.bones[b] < nodes.Length ? w2r * nodes[c.bones[b]].localToWorldMatrix * c.bp[b] : c.bp[b]; }
                for (int k = 0; k < c.nv; k++)
                {
                    var dr = Qi.MultiplyVector(off[k]);   // root space
                    if (Jb == null) { c.v[k] += Ni.MultiplyVector(dr); continue; }
                    var x = c.bw[k]; int[] ix = { x.boneIndex0, x.boneIndex1, x.boneIndex2, x.boneIndex3 }; float[] wx = { x.weight0, x.weight1, x.weight2, x.weight3 };
                    var A = new Matrix4x4(); float ws = 0f;
                    for (int j = 0; j < 4; j++) if (wx[j] > 0f) { for (int e = 0; e < 16; e++) A[e] += wx[j] * Jb[ix[j]][e]; ws += wx[j]; }
                    if (ws <= 0f) continue; for (int e = 0; e < 16; e++) A[e] /= ws;
                    c.v[k] += A.inverse.MultiplyVector(dr);
                }
                return c;
            };
            ds[di] = Move(d);
            if (olds != null && olds[di] != null) olds[di] = Move(olds[di]);
            { var cs = Vector3.zero; for (int k = 0; k < rp.Length; k++) cs += Q.MultiplyPoint3x4(rp[k]) + off[k]; printSeatC = cs / rp.Length * mm; printSeatRel = Quaternion.Inverse(sifHead.rotation) * arcHead.rotation; }
            Debug.Log(string.Format(ic, "[ARCHD] member {0} face print: {1} {2} vertices moved off the face by {3:F2} mm (median; {4:F2} .. {5:F2}), arcade gap median {6:F2} mm, {7} with no face within {9:F0} mm (median move); corners pushed out up to {8:F2} mm in {10} rounds (clearance inside the triangles){11}",
                slotN, d.name, rp.Length, Median(got.ToArray()) * mm, got.Min() * mm, got.Max() * mm, Median(gaps.ToArray()) * mm, nOver, push * mm, SdNear * 1000f, rounds,
                string.Format(ic, "; face against the triangles: {0} rounds, corners out up to {1:F2} mm, largest shortfall left {2:F2} mm", xRounds, xPush * mm, xLeft * mm)
                + string.Format(ic, "; split {0} edges in {1} rounds: {2} -> {3} vertices, {4} triangles", mids.Count / 2, splitRounds, nv0, rp.Length, d.tri != null ? d.tri.Length / 3 : 0)));
        }
    }
    // What HairBornePlace measures against, once per member (head frame): the SIFAS face / eye surfaces, the arcade outfit at
    // rest (every built mesh, without its hair-borne vertices), the arcade hair at rest (the head part, not built), the arcade
    // nodes at rest and the SIFAS hair chains (polyline of each <name><k>_Dyna bone's vertex centre, k = 1, 2, ..)
    class HairCtx
    {
        public PGrid face, outfit; public Vector3[] faceN, outfitN;
        public TriSet arc; public Vector3[] node; public bool[] move;
        public List<KeyValuePair<string, Vector3[]>> chains = new List<KeyValuePair<string, Vector3[]>>();
    }
    // the rest place of every vertex of d in root space (arcade joints at rest x bind pose), normals when d has them
    Vector3[] RestOf(MeshData d, out Vector3[] nrm)
    {
        var w2r = root.worldToLocalMatrix; nrm = d.n != null ? new Vector3[d.nv] : null;
        var res = new Vector3[d.v.Length];
        if (d.node >= 0)
        {
            var M = w2r * nodes[d.node].localToWorldMatrix;
            for (int k = 0; k < res.Length; k++) { res[k] = M.MultiplyPoint3x4(d.v[k]); if (nrm != null) nrm[k] = M.MultiplyVector(d.n[k]); }
            return res;
        }
        if (d.bones == null || d.bw == null) return null;
        var Jm = new Matrix4x4[d.bones.Length];
        for (int b = 0; b < Jm.Length; b++) Jm[b] = d.bones[b] >= 0 && d.bones[b] < nodes.Length ? w2r * nodes[d.bones[b]].localToWorldMatrix * d.bp[b] : d.bp[b];
        for (int k = 0; k < res.Length; k++)
        {
            var x = d.bw[k]; Vector3 q = Vector3.zero, qn = Vector3.zero; float ws = 0f;
            int[] ix = { x.boneIndex0, x.boneIndex1, x.boneIndex2, x.boneIndex3 }; float[] wx = { x.weight0, x.weight1, x.weight2, x.weight3 };
            for (int j = 0; j < 4; j++) if (wx[j] > 0f) { q += wx[j] * Jm[ix[j]].MultiplyPoint3x4(d.v[k]); if (nrm != null) qn += wx[j] * Jm[ix[j]].MultiplyVector(d.n[k]); ws += wx[j]; }
            res[k] = ws > 0f ? q / ws : q; if (nrm != null) nrm[k] = qn;
        }
        return res;
    }
    HairCtx MakeHairCtx(MeshData[] ds, bool[] move, SifHair h, SkinnedMeshRenderer body)
    {
        var cx = new HairCtx { move = move };
        var Q = h.Q; var h2w = sifHead.worldToLocalMatrix; var w2r = root.worldToLocalMatrix;
        cx.node = nodes.Select(t => Q.MultiplyPoint3x4(w2r.MultiplyPoint3x4(t.position))).ToArray();
        var OP = new List<Vector3>(); var ON = new List<Vector3>(); var AP = new List<Vector3>(); var AT = new List<int>();
        foreach (var d in ds)
        {
            if (d.v == null || (d.skip && d.part != 1)) continue;
            Vector3[] nr; var rp = RestOf(d, out nr); if (rp == null) continue;
            if (d.skip)
            {   // the arcade hair (head part): triangles at rest
                int o = AP.Count; foreach (var x in rp) AP.Add(Q.MultiplyPoint3x4(x));
                foreach (int i in d.tri) AT.Add(o + i);
                continue;
            }
            if (d.part != 0) continue;
            for (int k = 0; k < rp.Length; k++)
            {
                if (d.node < 0 && move != null)
                {   // hair-borne vertices (more than half their weight on the arcade hair joints) are not outfit surface
                    var x = d.bw[k];
                    System.Func<int, float, float> Wm = (b, w) => w > 0f && b >= 0 && b < d.bones.Length && d.bones[b] >= 0 && d.bones[b] < move.Length && move[d.bones[b]] ? w : 0f;
                    if (Wm(x.boneIndex0, x.weight0) + Wm(x.boneIndex1, x.weight1) + Wm(x.boneIndex2, x.weight2) + Wm(x.boneIndex3, x.weight3) > 0.5f) continue;
                }
                OP.Add(Q.MultiplyPoint3x4(rp[k])); ON.Add(Q.MultiplyVector(nr[k]).normalized);
            }
        }
        cx.outfit = new PGrid(OP.ToArray(), 0.02f / h.unit); cx.outfitN = ON.ToArray();
        cx.arc = AP.Count > 0 ? new TriSet(AP.ToArray(), AT.ToArray()) : null;
        // face / eyes: the SIFAS head's visible renderers outside the hair, as they stand (rigid with the head)
        var grp = body.transform.parent != null && body.transform.parent.name == "mesh_body" ? body.transform.parent : null;
        var FP = new List<Vector3>(); var FN = new List<Vector3>();
        foreach (var r in slot.GetComponentsInChildren<Renderer>(true))
        {
            if (r.transform.IsChildOf(root) || (grp != null && r.transform.IsChildOf(grp)) || r == body || !r.enabled || !r.gameObject.activeInHierarchy) continue;
            var smr = r as SkinnedMeshRenderer; if (smr != null && h.r.Contains(smr)) continue;
            var mf = smr == null ? r.GetComponent<MeshFilter>() : null; var m = smr != null ? smr.sharedMesh : mf != null ? mf.sharedMesh : null;
            if (m == null || m.vertexCount <= 60) continue;   // the eye white lines, flat cards
            if (smr != null && smr.bones != null && smr.bones.Any(b => b != null && b != sifHead && b.IsChildOf(sifHead) && b.name.IndexOf("Hair", System.StringComparison.Ordinal) >= 0)) continue;
            Vector3[] v, n;
            if (smr != null) { var bm = new Mesh(); smr.BakeMesh(bm, true); v = bm.vertices; n = bm.normals; Destroy(bm); }
            else { if (!m.isReadable) continue; v = m.vertices; n = m.normals; }
            if (n.Length != v.Length) continue;
            var L = h2w * (smr != null ? BakedToWorld(r) : r.transform.localToWorldMatrix);
            for (int k = 0; k < v.Length; k++) { FP.Add(L.MultiplyPoint3x4(v[k])); FN.Add(L.MultiplyVector(n[k]).normalized); }
        }
        cx.face = new PGrid(FP.ToArray(), 0.02f / h.unit); cx.faceN = FN.ToArray();
        cx.chains = SifChains(h);
        return cx;
    }
    // the SIFAS hair chains of h (HairCtx.chains; also SetDownHeadAcce's strand start)
    static List<KeyValuePair<string, Vector3[]>> SifChains(SifHair h)
    {
        var chains = new List<KeyValuePair<string, Vector3[]>>();
        // SIFAS hair chains: per renderer, bones "<prefix><k>_Dyna" with Hair in the prefix; each bone's point: the mean of the
        // hair vertices more than half on it (at least 3), ends extended by half a segment (the strand's top and tip)
        var rx = new System.Text.RegularExpressions.Regex(@"^(.*Hair.*?)(\d+)_Dyna$");
        for (int ri = 0; ri < h.r.Length; ri++)
        {
            var bones = h.r[ri].bones; var by = new SortedDictionary<string, SortedDictionary<int, int>>(System.StringComparer.Ordinal);
            for (int b = 0; b < bones.Length; b++)
            {
                if (bones[b] == null) continue; var mt = rx.Match(bones[b].name); if (!mt.Success) continue;
                SortedDictionary<int, int> l; if (!by.TryGetValue(mt.Groups[1].Value, out l)) by[mt.Groups[1].Value] = l = new SortedDictionary<int, int>();
                l[int.Parse(mt.Groups[2].Value)] = b;
            }
            foreach (var kv in by)
            {
                var pts = new List<Vector3>();
                foreach (var b in kv.Value.Values)
                {
                    Vector3 s = Vector3.zero; int n = 0;
                    for (int k = 0; k < h.p.Length; k++)
                    {
                        if (h.ri[k] != ri) continue; var x = h.bw[k];
                        float wb = (x.boneIndex0 == b ? x.weight0 : 0f) + (x.boneIndex1 == b ? x.weight1 : 0f) + (x.boneIndex2 == b ? x.weight2 : 0f) + (x.boneIndex3 == b ? x.weight3 : 0f);
                        if (wb > 0.5f) { s += h.p[k]; n++; }
                    }
                    if (n >= 3) pts.Add(s / n);
                }
                if (pts.Count < 2) continue;
                pts.Insert(0, pts[0] - (pts[1] - pts[0]) * 0.5f); pts.Add(pts[pts.Count - 1] + (pts[pts.Count - 1] - pts[pts.Count - 2]) * 0.5f);
                chains.Add(new KeyValuePair<string, Vector3[]>(kv.Key, pts.ToArray()));
            }
        }
        return chains;
    }
    // closest point of the polyline to c: arc length there, the point, the unit direction; total length
    static float PolyProj(Vector3[] pts, Vector3 c, out Vector3 at, out Vector3 dir, out float total)
    {
        float best = float.MaxValue, s = 0f, cum = 0f; at = pts[0]; dir = Vector3.down;
        for (int i = 0; i + 1 < pts.Length; i++)
        {
            var seg = pts[i + 1] - pts[i]; float L = seg.magnitude;
            float u = Mathf.Clamp01(Vector3.Dot(c - pts[i], seg) / Mathf.Max(L * L, 1e-12f)); var q = pts[i] + u * seg; float dd = (c - q).magnitude;
            if (dd < best) { best = dd; s = cum + u * L; at = q; dir = seg / Mathf.Max(L, 1e-12f); }
            cum += L;
        }
        total = cum; return s;
    }
    static Vector3 PolyAt(Vector3[] pts, float s, out Vector3 dir)
    {
        float cum = 0f; int last = pts.Length - 2;
        for (int i = 0; i <= last; i++)
        {
            var seg = pts[i + 1] - pts[i]; float L = seg.magnitude;
            if (s <= cum + L || i == last) { dir = seg / Mathf.Max(L, 1e-12f); return pts[i] + seg * ((s - cum) / Mathf.Max(L, 1e-12f)); }
            cum += L;
        }
        dir = Vector3.down; return pts[0];
    }
    static float PolyLen(Vector3[] pts) { float L = 0f; for (int i = 0; i + 1 < pts.Length; i++) L += (pts[i + 1] - pts[i]).magnitude; return L; }

    // a contact pair for the drift check (-archdhairacce log): one vertex of a piece on the hair and the hair vertex under it,
    // both skinned as the GPU does; their offset at the first measured frame is the reference. The offset is taken in the SIFAS
    // head's frame: in world space a fixed offset turned with the head (a pair 4 cm apart, both on Head_Hair alone, read 2.0 cm
    // and a hung knot 6.7 cm on 11001, 2026-12-01), so only the piece leaving the hair counts
    class Drift
    {
        public string label; public Transform[] cb; public Matrix4x4[] cbp; public float[] cw; public Vector3 cv;
        public Transform[] hb; public Matrix4x4[] hbp; public float[] hw; public Vector3 hv;
        public bool has; public Vector3 off0; public float max;
    }
    readonly List<Drift> drifts = new List<Drift>();
    Drift MakeDrift(string label, BoneWeight pw, List<Transform> extraT, List<Matrix4x4> extraBp, int nb, Vector3 vRoot, SifHair h, int hvi)
    {
        var dr = new Drift { label = label, cv = vRoot, hv = h.raw[hvi], cb = new Transform[4], cbp = new Matrix4x4[4], cw = new float[4], hb = new Transform[4], hbp = new Matrix4x4[4], hw = new float[4] };
        int[] ci = { pw.boneIndex0, pw.boneIndex1, pw.boneIndex2, pw.boneIndex3 }; float[] cw = { pw.weight0, pw.weight1, pw.weight2, pw.weight3 };
        for (int j = 0; j < 4; j++) if (cw[j] > 0f && ci[j] >= nb) { dr.cb[j] = extraT[ci[j] - nb]; dr.cbp[j] = extraBp[ci[j] - nb]; dr.cw[j] = cw[j]; }
        var r = h.r[h.ri[hvi]]; var bones = r.bones; var bp = r.sharedMesh.bindposes; var x = h.bw[hvi];
        int[] hi = { x.boneIndex0, x.boneIndex1, x.boneIndex2, x.boneIndex3 }; float[] hw = { x.weight0, x.weight1, x.weight2, x.weight3 };
        for (int j = 0; j < 4; j++) if (hw[j] > 0f) { dr.hb[j] = bones[hi[j]]; dr.hbp[j] = bp[hi[j]]; dr.hw[j] = hw[j]; }
        return dr;
    }
    static Vector3 Skin(Transform[] b, Matrix4x4[] bp, float[] w, Vector3 v)
    {
        Vector3 s = Vector3.zero; for (int j = 0; j < 4; j++) if (w[j] > 0f && b[j] != null) s += w[j] * (b[j].localToWorldMatrix * bp[j]).MultiplyPoint3x4(v); return s;
    }
    System.Collections.IEnumerator DriftCheck()
    {
        var eof = new WaitForEndOfFrame(); float next = Time.realtimeSinceStartup + 5f; int frames = 0;
        while (true)
        {
            yield return eof;
            if (root == null) yield break;
            frames++;
            foreach (var dr in drifts)
            {
                var off = Quaternion.Inverse(sifHead != null ? sifHead.rotation : Quaternion.identity) * (Skin(dr.cb, dr.cbp, dr.cw, dr.cv) - Skin(dr.hb, dr.hbp, dr.hw, dr.hv));
                if (!dr.has) { dr.has = true; dr.off0 = off; } else dr.max = Mathf.Max(dr.max, (off - dr.off0).magnitude);
            }
            if (Time.realtimeSinceStartup >= next)
            {
                next = Time.realtimeSinceStartup + 5f;
                var by = drifts.GroupBy(x => x.label).Select(g => g.Key + " " + (100f * g.Max(x => x.max)).ToString("F1", System.Globalization.CultureInfo.InvariantCulture));
                Debug.Log("[ARCHD] member " + slotN + " hairacce drift after " + frames + " frames (t " + (director != null ? director.time.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) : "-") + "), max cm: " + string.Join(", ", by.ToArray()));
            }
        }
    }

    // d with its hair-borne pieces (pieceOf / ps) on the SIFAS hair where it is near, the rest cut; stats per piece to log;
    // ctx: what HairBornePlace measures against (made on first use); clog: one line per cluster (null: none kept)
    MeshData HairBorneAttach(MeshData d, List<int[]> ps, int[] pieceOf, SifHair h, System.Func<HairCtx> ctx, List<string> log, List<string> clog, bool drift, out int nOn, out int nOff, out int vOn, out int vOff)
    {
        nOn = nOff = vOn = vOff = 0;
        int nb = d.bones.Length;
        var Jm = new Matrix4x4[nb];   // arcade joint at rest x bind pose: mesh -> outfit root space, as the piece is drawn now
        var w2r = root.worldToLocalMatrix;
        for (int b = 0; b < nb; b++) Jm[b] = d.bones[b] >= 0 && d.bones[b] < nodes.Length ? w2r * nodes[d.bones[b]].localToWorldMatrix * d.bp[b] : d.bp[b];
        var show = new bool[ps.Count];
        Vector3[] v = null, n = null; BoneWeight[] bw = null;
        var extraKey = new List<long>(); var extraBp = new List<Matrix4x4>(); var extraT = new List<Transform>();
        float near = HairNear / h.unit, band = HairBand / h.unit, look = 0.06f / h.unit;
        var ic = System.Globalization.CultureInfo.InvariantCulture;
        int P = ps.Count;
        var RP = new Vector3[P][]; var RN = new Vector3[P][]; var QP = new Vector3[P][]; var HV = new int[P][]; var HD = new float[P][]; var DM = new float[P]; var ST = new string[P];
        for (int pc = 0; pc < P; pc++)
        {
            var pv = ps[pc];
            var rp = new Vector3[pv.Length]; var rn = new Vector3[pv.Length]; var qp = new Vector3[pv.Length];
            var hv = new int[pv.Length]; var hd = new float[pv.Length]; float dmin = float.MaxValue;
            for (int k = 0; k < pv.Length; k++)
            {
                int i = pv[k]; var x = d.bw[i]; Vector3 q = Vector3.zero, qn = Vector3.zero;
                if (x.weight0 > 0f) { q += x.weight0 * Jm[x.boneIndex0].MultiplyPoint3x4(d.v[i]); qn += x.weight0 * Jm[x.boneIndex0].MultiplyVector(d.n[i]); }
                if (x.weight1 > 0f) { q += x.weight1 * Jm[x.boneIndex1].MultiplyPoint3x4(d.v[i]); qn += x.weight1 * Jm[x.boneIndex1].MultiplyVector(d.n[i]); }
                if (x.weight2 > 0f) { q += x.weight2 * Jm[x.boneIndex2].MultiplyPoint3x4(d.v[i]); qn += x.weight2 * Jm[x.boneIndex2].MultiplyVector(d.n[i]); }
                if (x.weight3 > 0f) { q += x.weight3 * Jm[x.boneIndex3].MultiplyPoint3x4(d.v[i]); qn += x.weight3 * Jm[x.boneIndex3].MultiplyVector(d.n[i]); }
                float ws = x.weight0 + x.weight1 + x.weight2 + x.weight3; if (ws > 0f) q /= ws;
                rp[k] = q; rn[k] = qn.sqrMagnitude > 0f ? qn.normalized : d.n[i];
                qp[k] = h.Q.MultiplyPoint3x4(q);
                hv[k] = h.Near(qp[k], look, out hd[k]);
                if (hd[k] < dmin) dmin = hd[k];
            }
            var sorted = hd.Where(x => x < float.MaxValue).OrderBy(x => x).ToArray();
            ST[pc] = string.Format(ic, "{0} v, hair min {1} med {2} cm",
                pv.Length, dmin < float.MaxValue ? (100f * dmin * h.unit).ToString("F1", ic) : ">6",
                sorted.Length * 2 > pv.Length ? (100f * sorted[pv.Length / 2] * h.unit).ToString("F1", ic) : ">6");
            RP[pc] = rp; RN[pc] = rn; QP[pc] = qp; HV[pc] = hv; HD[pc] = hd; DM[pc] = dmin;
        }
        // one weight set (top 4 of acc) as a BoneWeight on the extra bones (added on first use, bind pose through the mapping)
        System.Func<Dictionary<long, float>, BoneWeight> Set = acc =>
        {
            var top = acc.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).Take(4).ToArray();
            float tw = top.Sum(kv => kv.Value);
            var idx = new int[4]; var wts = new float[4];
            for (int j = 0; j < top.Length; j++)
            {
                long key = top[j].Key; int e = extraKey.IndexOf(key);
                if (e < 0)
                {
                    int ri = (int)(key >> 32), b = (int)(key & 0xFFFFFFFF); var r = h.r[ri];
                    e = extraKey.Count; extraKey.Add(key); extraT.Add(r.bones[b]);
                    extraBp.Add(r.sharedMesh.bindposes[b] * h.G[ri].inverse * h.Q);   // outfit root space -> the hair bone at bind
                }
                idx[j] = nb + e; wts[j] = top[j].Value / tw;
            }
            return new BoneWeight { boneIndex0 = idx[0], weight0 = wts[0], boneIndex1 = idx[1], weight1 = wts[1], boneIndex2 = idx[2], weight2 = wts[2], boneIndex3 = idx[3], weight3 = wts[3] };
        };
        System.Func<BoneWeight, string> Names = x =>
        {
            var parts = new List<string>(); int[] ix = { x.boneIndex0, x.boneIndex1, x.boneIndex2, x.boneIndex3 }; float[] wx = { x.weight0, x.weight1, x.weight2, x.weight3 };
            for (int j = 0; j < 4; j++) if (wx[j] > 0f) { long key = extraKey[ix[j] - nb]; parts.Add(h.r[(int)(key >> 32)].bones[(int)(key & 0xFFFFFFFF)].name + " " + wx[j].ToString("F2", ic)); }
            return string.Join(" ", parts.ToArray());
        };
        System.Action Clone = () => { if (v == null) { v = (Vector3[])d.v.Clone(); n = (Vector3[])d.n.Clone(); bw = (BoneWeight[])d.bw.Clone(); } };
        var plog = new string[P];
        // 01cb909: the piece on the hair where it is, its own weight set from its nearest hair vertices
        System.Func<int, bool> Attach = pc =>
        {
            var pv = ps[pc]; var hv = HV[pc]; var hd = HD[pc]; float dmin = DM[pc];
            if (dmin > near) { plog[pc] = ST[pc] + ": hidden"; return false; }
            var acc = new Dictionary<long, float>();
            for (int k = 0; k < pv.Length; k++)
            {
                if (hv[k] < 0 || hd[k] > dmin + band) continue;
                float f = 1f / (hd[k] + 0.005f / h.unit); var x = h.bw[hv[k]]; long rk = (long)h.ri[hv[k]] << 32;
                System.Action<int, float> A = (b, wt) => { if (wt <= 0f) return; float o; acc.TryGetValue(rk | (uint)b, out o); acc[rk | (uint)b] = o + f * wt; };
                A(x.boneIndex0, x.weight0); A(x.boneIndex1, x.weight1); A(x.boneIndex2, x.weight2); A(x.boneIndex3, x.weight3);
            }
            if (acc.Count == 0 || acc.Values.Sum() <= 0f) { plog[pc] = ST[pc] + ": hidden (no weights)"; return false; }
            var nbw = Set(acc);
            Clone();
            for (int k = 0; k < pv.Length; k++) { v[pv[k]] = RP[pc][k]; n[pv[k]] = RN[pc][k]; bw[pv[k]] = nbw; }
            show[pc] = true;
            plog[pc] = ST[pc] + ": on " + Names(nbw);
            if (drift)
            {   // log only (the calibration of HairBend): never changes what is shown
                int kmin = System.Array.IndexOf(hd, dmin); drifts.Add(MakeDrift("piece", nbw, extraT, extraBp, nb, RP[pc][kmin], h, hv[kmin]));
                var kp = Enumerable.Range(0, pv.Length).Where(k => hv[k] >= 0).OrderBy(k => hd[k]).ThenBy(k => k).Take(6).ToArray();
                plog[pc] += string.Format(ic, " (bend {0:F1} cm)", 100f * Bend(h, acc, kp.Select(k => QP[pc][k]).ToArray(), kp.Select(k => hv[k]).ToArray()));
            }
            return true;
        };
        if (DM.All(x => x <= near))
            for (int pc = 0; pc < P; pc++) Attach(pc);   // every piece near: 01cb909 unchanged
        else
            HairBornePlace(d, ps, h, ctx(), RP, RN, QP, HV, HD, DM, ST, plog, show, Attach, Set, Names, Clone, () => v, () => n, () => bw, extraT, extraBp, nb, clog, drift);
        for (int pc = 0; pc < P; pc++)
        {
            log.Add(plog[pc]);
            if (show[pc]) { nOn++; vOn += ps[pc].Length; } else { nOff++; vOff += ps[pc].Length; }
        }
        // C2 (user 12-08: where the SIFAS hair differs, the arcade's head-relative place): a piece with no place on the SIFAS hair
        // (before: hidden, e.g. Kanan d132's nape ribbon, no SIFAS hair within 2 cm) stays where the arcade has it, on its arcade
        // hair joints, which do not move under the SIFAS head: it rides the head. -archdhairdiff fit: hidden (as before).
        if (HairDiffKeep && nOff > 0)
        {
            for (int pc = 0; pc < P; pc++) if (!show[pc]) { show[pc] = true; log[log.Count - P + pc] += " -> kept at the arcade place (on the head)"; }
            if (clog != null) clog.Add(string.Format(ic, "{0} pieces ({1} vertices) with no place on the SIFAS hair kept at the arcade place, on the head (C2)", nOff, vOff));
            nOff = 0; vOff = 0;
        }
        var c = d.WithTri(KeepTri(d.tri, pieceOf, show));
        if (v != null)
        {
            c.v = v; c.n = n; c.bw = bw;
            c.bp = d.bp.Concat(extraBp).ToArray(); c.extra = extraT.ToArray();
        }
        return c;
    }
    // C2 (user 12-08): the "hair differs" clusters the set-down keeps at their arcade place (SetDownHeadAcce, sdKeep) go onto the
    // SIFAS hair bones nearest to them, where they are: one weight set per cluster from the SIFAS hair vertices within HairNear of
    // it (the top 4 bones of those vertices' weights by 1 / (distance + 0.5 cm), as HairBorneAttach), so the cluster keeps its
    // shape and its place at rest and moves with the SIFAS hair there. No SIFAS hair within HairNear: it stays on the head.
    // Vertices already on SIFAS bones (hair-borne, HairBorneAttach) are left. Extra bones are appended after the mesh's own.
    MeshData AttachKept(MeshData d, List<int[]> ps, SifHair h, out string info)
    {
        var ic = System.Globalization.CultureInfo.InvariantCulture;
        int nb = d.bones.Length, nb0 = d.bp.Length; var ex0 = d.extra ?? new Transform[0];
        var w2r = root.worldToLocalMatrix; var Jm = new Matrix4x4[nb];
        for (int b = 0; b < nb; b++) Jm[b] = d.bones[b] >= 0 && d.bones[b] < nodes.Length ? w2r * nodes[d.bones[b]].localToWorldMatrix * d.bp[b] : d.bp[b];
        var extraKey = new List<long>(); var extraBp = new List<Matrix4x4>(); var extraT = new List<Transform>();
        float near = HairNear / h.unit, band = HairBand / h.unit, look = 0.06f / h.unit;
        Vector3[] v = null, n = null; BoneWeight[] bw = null; var parts = new List<string>();
        foreach (var pv0 in ps)
        {
            var pv = pv0.Where(i => { var x = d.bw[i]; return x.boneIndex0 < nb && x.boneIndex1 < nb && x.boneIndex2 < nb && x.boneIndex3 < nb; }).ToArray();
            if (pv.Length == 0) { parts.Add("on SIFAS bones already"); continue; }
            var rp = new Vector3[pv.Length]; var rn = new Vector3[pv.Length]; var hv = new int[pv.Length]; var hd = new float[pv.Length]; float dmin = float.MaxValue;
            for (int k = 0; k < pv.Length; k++)
            {
                int i = pv[k]; var x = d.bw[i]; Vector3 q = Vector3.zero, qn = Vector3.zero;
                int[] ix = { x.boneIndex0, x.boneIndex1, x.boneIndex2, x.boneIndex3 }; float[] wx = { x.weight0, x.weight1, x.weight2, x.weight3 };
                float ws = 0f;
                for (int j = 0; j < 4; j++) if (wx[j] > 0f) { q += wx[j] * Jm[ix[j]].MultiplyPoint3x4(d.v[i]); qn += wx[j] * Jm[ix[j]].MultiplyVector(d.n[i]); ws += wx[j]; }
                if (ws > 0f) q /= ws;
                rp[k] = q; rn[k] = qn.sqrMagnitude > 0f ? qn.normalized : d.n[i];
                hv[k] = h.Near(h.Q.MultiplyPoint3x4(q), look, out hd[k]); if (hd[k] < dmin) dmin = hd[k];
            }
            if (dmin > near) { parts.Add(string.Format(ic, "{0} v on the head (SIFAS hair {1})", pv.Length, dmin < float.MaxValue ? (100f * dmin * h.unit).ToString("F1", ic) + " cm away" : "over 6 cm away")); continue; }
            var acc = new Dictionary<long, float>();
            for (int k = 0; k < pv.Length; k++)
            {
                if (hv[k] < 0 || hd[k] > dmin + band) continue;
                float f = 1f / (hd[k] + 0.005f / h.unit); var x = h.bw[hv[k]]; long rk = (long)h.ri[hv[k]] << 32;
                System.Action<int, float> A = (b, wt) => { if (wt <= 0f) return; float o; acc.TryGetValue(rk | (uint)b, out o); acc[rk | (uint)b] = o + f * wt; };
                A(x.boneIndex0, x.weight0); A(x.boneIndex1, x.weight1); A(x.boneIndex2, x.weight2); A(x.boneIndex3, x.weight3);
            }
            if (acc.Count == 0 || acc.Values.Sum() <= 0f) { parts.Add(pv.Length + " v on the head (no hair weights)"); continue; }
            var top = acc.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).Take(4).ToArray(); float tw = top.Sum(kv => kv.Value);
            var idx = new int[4]; var wts = new float[4]; var nm = new List<string>();
            for (int j = 0; j < top.Length; j++)
            {
                long key = top[j].Key; int e = extraKey.IndexOf(key); int ri = (int)(key >> 32), b = (int)(key & 0xFFFFFFFF); var r = h.r[ri];
                if (e < 0) { e = extraKey.Count; extraKey.Add(key); extraT.Add(r.bones[b]); extraBp.Add(r.sharedMesh.bindposes[b] * h.G[ri].inverse * h.Q); }
                idx[j] = nb0 + e; wts[j] = top[j].Value / tw; nm.Add(r.bones[b].name + " " + wts[j].ToString("F2", ic));
            }
            var nbw = new BoneWeight { boneIndex0 = idx[0], weight0 = wts[0], boneIndex1 = idx[1], weight1 = wts[1], boneIndex2 = idx[2], weight2 = wts[2], boneIndex3 = idx[3], weight3 = wts[3] };
            if (v == null) { v = (Vector3[])d.v.Clone(); n = (Vector3[])d.n.Clone(); bw = (BoneWeight[])d.bw.Clone(); }
            for (int k = 0; k < pv.Length; k++) { v[pv[k]] = rp[k]; n[pv[k]] = rn[k]; bw[pv[k]] = nbw; }
            parts.Add(string.Format(ic, "{0} v on {1} (hair {2:F1} cm)", pv.Length, string.Join(" ", nm.ToArray()), 100f * dmin * h.unit));
        }
        info = string.Join("; ", parts.ToArray());
        if (v == null) return d;
        var c = d.WithTri(d.tri); c.v = v; c.n = n; c.bw = bw; c.bp = d.bp.Concat(extraBp).ToArray(); c.extra = ex0.Concat(extraT).ToArray();
        return c;
    }
    // the pieces of one mesh when some piece is not within HairNear: clusters, stay / near / far, acceptance (see above)
    void HairBornePlace(MeshData d, List<int[]> ps, SifHair h, HairCtx cx, Vector3[][] RP, Vector3[][] RN, Vector3[][] QP, int[][] HV, float[][] HD, float[] DM, string[] ST,
        string[] plog, bool[] show, System.Func<int, bool> Attach, System.Func<Dictionary<long, float>, BoneWeight> Set, System.Func<BoneWeight, string> Names, System.Action Clone,
        System.Func<Vector3[]> GV, System.Func<Vector3[]> GN, System.Func<BoneWeight[]> GW, List<Transform> extraT, List<Matrix4x4> extraBp, int nb, List<string> clog, bool drift)
    {
        var ic = System.Globalization.CultureInfo.InvariantCulture; float u = h.unit;
        float near = HairNear / u, link = HairLink / u, far = HairFar / u, band = HairBand / u;
        int P = ps.Count;
        // 1. clusters
        var par = new int[P]; for (int i = 0; i < P; i++) par[i] = i;
        System.Func<int, int> F = a => { while (par[a] != a) { par[a] = par[par[a]]; a = par[a]; } return a; };
        var lo = new Vector3[P]; var hi = new Vector3[P];
        for (int i = 0; i < P; i++) { lo[i] = QP[i][0]; hi[i] = QP[i][0]; foreach (var q in QP[i]) { lo[i] = Vector3.Min(lo[i], q); hi[i] = Vector3.Max(hi[i], q); } }
        for (int a = 0; a < P; a++)
            for (int b = a + 1; b < P; b++)
            {
                if (lo[a].x > hi[b].x + link || lo[b].x > hi[a].x + link || lo[a].y > hi[b].y + link || lo[b].y > hi[a].y + link || lo[a].z > hi[b].z + link || lo[b].z > hi[a].z + link) continue;
                if (F(a) == F(b)) continue;
                bool hit = false;
                foreach (var x in QP[a]) { foreach (var y in QP[b]) if ((x - y).sqrMagnitude <= link * link) { hit = true; break; } if (hit) break; }
                if (hit) par[F(a)] = F(b);
            }
        var groups = new List<List<int>>(); var gi = new Dictionary<int, int>();
        for (int i = 0; i < P; i++) { int r = F(i), g; if (!gi.TryGetValue(r, out g)) { gi[r] = g = groups.Count; groups.Add(new List<int>()); } groups[g].Add(i); }
        var order = Enumerable.Range(0, groups.Count).OrderByDescending(g => groups[g].Sum(i => ps[i].Length)).ThenBy(g => groups[g][0]).ToList();
        // obstacles: pieces that stay on the hair where they are, clusters placed so far
        var occ = new List<Vector3>();
        System.Func<List<int>, bool> AllNear = g => g.All(i => DM[i] <= near);
        foreach (var g in groups) if (AllNear(g)) foreach (int i in g) if (Attach(i)) occ.AddRange(QP[i]);
        var Qi = h.Q.inverse;
        System.Func<int, Dictionary<long, float>> Wh = hv => { var x = h.bw[hv]; long rk = (long)h.ri[hv] << 32; var m = new Dictionary<long, float>(); System.Action<int, float> A = (b, w) => { if (w <= 0f) return; float o; m.TryGetValue(rk | (uint)b, out o); m[rk | (uint)b] = o + w; }; A(x.boneIndex0, x.weight0); A(x.boneIndex1, x.weight1); A(x.boneIndex2, x.weight2); A(x.boneIndex3, x.weight3); return m; };
        // mean L1 distance between the weight set acc would give (top 4, normalised, as Set) and each contact hair vertex's own
        System.Func<Dictionary<long, float>, IEnumerable<int>, float> L1 = (acc, cont) =>
        {
            var top = acc.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).Take(4).ToArray(); float tw = top.Sum(kv => kv.Value);
            var pm = new Dictionary<long, float>(); foreach (var kv in top) pm[kv.Key] = kv.Value / tw;
            double s = 0; int c = 0;
            foreach (int hv in cont) { var m = Wh(hv); double l = 0; foreach (var kv in m) { float o; pm.TryGetValue(kv.Key, out o); l += System.Math.Abs(kv.Value - o); } foreach (var kv in pm) if (!m.ContainsKey(kv.Key)) l += kv.Value; s += l; c++; }
            return c > 0 ? (float)(s / c) : 0f;
        };
        // penetration fractions of X (head frame) into the face / the outfit, and overlap with occ
        System.Func<Vector3[], PGrid, Vector3[], float> Inside = (X, g, N) =>
        {
            if (g.p.Length == 0) return 0f; int c = 0;
            foreach (var x in X) { float dd; int o = g.Near(x, 0.015f / u, out dd); if (o >= 0 && Vector3.Dot(x - g.p[o], N[o]) < -0.002f / u) c++; }
            return (float)c / X.Length;
        };
        System.Func<Vector3[], float> Overlap = X =>
        {
            if (occ.Count == 0) return 0f; var g = new PGrid(occ.ToArray(), 0.02f / u); int c = 0;
            foreach (var x in X) { float dd; if (g.Near(x, 0.002f / u, out dd) >= 0) c++; }
            return (float)c / X.Length;
        };
        int cn = 0;
        var placedA = new Dictionary<int, Matrix4x4>();   // hung: hair joint -> its move in the head frame
        foreach (int gIdx in order)
        {
            var g = groups[gIdx];
            if (AllNear(g)) continue;
            cn++;
            var X = g.SelectMany(i => QP[i]).ToArray(); var XR = g.SelectMany(i => RP[i]).ToArray(); var XRN = g.SelectMany(i => RN[i]).ToArray();
            var HVc = g.SelectMany(i => HV[i]).ToArray(); var HDc = g.SelectMany(i => HD[i]).ToArray();
            var verts = g.SelectMany(i => ps[i]).ToArray();
            Vector3 c = Vector3.zero, bmin = X[0], bmax = X[0]; foreach (var x in X) { c += x; bmin = Vector3.Min(bmin, x); bmax = Vector3.Max(bmax, x); } c /= X.Length;
            float diam = (bmax - bmin).magnitude, cd = HDc.Min();
            int nNear = g.Count(i => DM[i] <= near);
            string head = string.Format(ic, "{0} pieces ({1} on hair) {2} v, size {3:F1} cm", g.Count, nNear, X.Length, 100f * diam * u);
            var reasons = new List<string>(); bool ok = false; BoneWeight pw = new BoneWeight(); Vector3[] XP = null, XN = null; string mode = "", detail = "";
            bool hungTry = false; int hungA = -1; Matrix4x4 Hm = Matrix4x4.identity;   // hung (step 5)
            var dpairs = new List<KeyValuePair<int, int>>();   // drift: (cluster vertex, hair vertex)
            if (nNear * 2 >= g.Count)
            {
                // 2. stay: one weight set from the nearest hair vertices of the whole cluster (as 01cb909 for one piece)
                mode = "stay";
                var acc = new Dictionary<long, float>(); var cont = new HashSet<int>();
                for (int k = 0; k < X.Length; k++)
                {
                    if (HVc[k] < 0 || HDc[k] > cd + band) continue;
                    cont.Add(HVc[k]); float f = 1f / (HDc[k] + 0.005f / u);
                    foreach (var kv in Wh(HVc[k])) { float o; acc.TryGetValue(kv.Key, out o); acc[kv.Key] = o + f * kv.Value; }
                }
                float pf = Inside(X, cx.face, cx.faceN), pb = Inside(X, cx.outfit, cx.outfitN);
                float l1 = acc.Count > 0 ? L1(acc, cont) : 9f;
                var kp = Enumerable.Range(0, X.Length).Where(k => HVc[k] >= 0).OrderBy(k => HDc[k]).ThenBy(k => k).Take(6).ToArray();
                float bend = Bend(h, acc, kp.Select(k => X[k]).ToArray(), kp.Select(k => HVc[k]).ToArray());
                if (pf > HairPen) reasons.Add(string.Format(ic, "face {0:F2}", pf));
                if (pb > HairPen) reasons.Add(string.Format(ic, "outfit {0:F2}", pb));
                if (l1 > HairL1) reasons.Add(string.Format(ic, "weights L1 {0:F2}", l1));
                if (bend > HairBend) reasons.Add(string.Format(ic, "bend {0:F1} > {1:F1} cm", 100f * bend, 100f * HairBend));
                detail = string.Format(ic, "face {0:F2} outfit {1:F2} L1 {2:F2} bend {3:F1} cm", pf, pb, l1, 100f * bend);
                ok = reasons.Count == 0;
                if (ok) { pw = Set(acc); XP = XR; XN = XRN; for (int k = 0; k < X.Length; k++) if (HVc[k] >= 0 && HDc[k] <= cd + 0.002f / u) dpairs.Add(new KeyValuePair<int, int>(k, HVc[k])); }
            }
            else
            {
              // 5. hung (see above): a cluster with vertices on an outfit chain hung from a hair joint that the rules leave hidden is
              // tried again with its knot alone; a cluster with no knot follows the knot placed before it on the same hair joint
              int[] knotSel; string hungWhy;
              HungSplit(verts, d, cx, out knotSel, out hungA, out hungWhy);
              var Xall = X; var XRNall = XRN; var vertsAll = verts; var HDall = HDc;
              string whole = null; Matrix4x4 Hrot = Matrix4x4.identity;
              if (knotSel != null && knotSel.Length == 0 && placedA.ContainsKey(hungA))
              {
                  hungTry = true; mode = "hung, follows " + nodes[hungA].name; Hm = placedA[hungA];
                  float pf = Inside(Xall.Select(x => Hm.MultiplyPoint3x4(x)).ToArray(), cx.face, cx.faceN);
                  detail = string.Format(ic, "face {0:F2}", pf);
                  if (pf > HairPen) reasons.Add(string.Format(ic, "hung: face {0:F2}", pf)); else ok = true;
              }
              else
              for (int att = 0; att < 2 && !ok; att++)
              {
                if (att == 1)
                {
                    // c. a cluster on a hair joint whose knot is placed already (its move weight 99 % under it) keeps its arcade place
                    // by that knot: it follows the same move (Kanan d132 / d432: the ties tight on the arcade pigtail roots)
                    int fa = knotSel != null && knotSel.Length > 0 && placedA.ContainsKey(hungA) ? hungA : knotSel == null && hungWhy == null ? FollowAnchor(verts, d, cx, placedA) : -1;
                    if (fa >= 0)
                    {
                        var Hf = placedA[fa]; float pf = Inside(Xall.Select(x => Hf.MultiplyPoint3x4(x)).ToArray(), cx.face, cx.faceN);
                        if (pf <= HairPen) { whole = mode + ": " + string.Join(", ", reasons.ToArray()); reasons = new List<string>(); ok = true; hungTry = true; hungA = fa; Hm = Hf; mode = "hung, follows " + nodes[fa].name; detail = string.Format(ic, "face {0:F2}; alone {1}", pf, whole); whole = null; }
                        else reasons.Add(string.Format(ic, "follows {0}: face {1:F2}", nodes[fa].name, pf));
                        break;
                    }
                    if (knotSel == null || knotSel.Length == 0 || placedA.ContainsKey(hungA)) { if (hungWhy != null) reasons.Add(hungWhy); break; }
                    hungTry = true; whole = mode + ": " + string.Join(", ", reasons.ToArray()) + (detail.Length > 0 ? " | " + detail : ""); reasons = new List<string>(); detail = "";
                    X = knotSel.Select(k => Xall[k]).ToArray(); XRN = knotSel.Select(k => XRNall[k]).ToArray(); verts = knotSel.Select(k => vertsAll[k]).ToArray(); HDc = knotSel.Select(k => HDall[k]).ToArray();
                    c = Vector3.zero; bmin = X[0]; bmax = X[0]; foreach (var x in X) { c += x; bmin = Vector3.Min(bmin, x); bmax = Vector3.Max(bmax, x); } c /= X.Length;
                    diam = (bmax - bmin).magnitude; cd = HDc.Min(); Hrot = Matrix4x4.identity;
                }
                // a. it must have touched the arcade's own hair
                var ga = new float[X.Length];
                if (cx.arc != null) { var tl = cx.arc.InBox(bmin - Vector3.one * (0.1f / u), bmax + Vector3.one * (0.1f / u)); for (int k = 0; k < X.Length; k++) ga[k] = cx.arc.Dist(X[k], tl); }
                float gaMin = ga.Min(), gaMed = Median(ga);
                mode = cd <= far ? "near" : "far";
                Vector3[] X1 = X; Vector3[] X1N = XRN.Select(x => h.Q.MultiplyVector(x).normalized).ToArray(); Vector3 c1 = c;
                if (gaMin > HairFree / u) reasons.Add(string.Format(ic, "free-hanging (arcade hair gap min {0:F1} med {1:F1} cm)", 100f * gaMin * u, 100f * gaMed * u));
                else if (mode == "far")
                {
                    // 3. far: along the arcade strand it rides to the same fraction of the SIFAS chain on its side
                    var wsum = new Dictionary<int, float>();
                    foreach (int vi in verts)
                    {
                        var x = d.bw[vi]; int[] ix = { x.boneIndex0, x.boneIndex1, x.boneIndex2, x.boneIndex3 }; float[] wx = { x.weight0, x.weight1, x.weight2, x.weight3 };
                        for (int j = 0; j < 4; j++) { if (wx[j] <= 0f) continue; int nd = d.bones[ix[j]]; if (nd < 0 || nd >= cx.move.Length || !cx.move[nd]) continue; float o; wsum.TryGetValue(nd, out o); wsum[nd] = o + wx[j]; }
                    }
                    int J = wsum.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).First().Key;
                    var nidx = new Dictionary<Transform, int>(); for (int i = 0; i < nodes.Length; i++) nidx[nodes[i]] = i;
                    System.Func<int, int> Par = i => { int p; return nodes[i].parent != null && nidx.TryGetValue(nodes[i].parent, out p) ? p : -1; };
                    var chain = new List<int> { J };
                    while (Par(chain[0]) >= 0 && cx.move[Par(chain[0])]) chain.Insert(0, Par(chain[0]));
                    int top = Par(chain[0]);
                    while (true) { int last = chain[chain.Count - 1], kid = -1; for (int i = 0; i < nodes.Length; i++) if (cx.move[i] && Par(i) == last) { kid = i; break; } if (kid < 0) break; chain.Add(kid); }
                    var Pa = (top >= 0 ? new[] { top } : new int[0]).Concat(chain).Select(i => cx.node[i]).ToArray();
                    Vector3 A, ta; float La; float s = PolyProj(Pa, c, out A, out ta, out La); float f = s / Mathf.Max(La, 1e-6f);
                    KeyValuePair<string, Vector3[]> best = default(KeyValuePair<string, Vector3[]>); float bd = float.MaxValue; float side = 0.03f / u;
                    foreach (var ch in cx.chains)
                    {
                        var Ps = ch.Value;
                        if (Mathf.Abs(Pa[0].y) > side && Mathf.Abs(Ps[1].y) > side && Mathf.Sign(Ps[1].y) != Mathf.Sign(Pa[0].y)) continue;
                        float dd = (Ps[1] - Pa[Mathf.Min(1, Pa.Length - 1)]).magnitude; if (dd < bd) { bd = dd; best = ch; }
                    }
                    if (best.Value == null) reasons.Add("no SIFAS hair chain on its side");
                    else
                    {
                        Vector3 ts; var Tp = PolyAt(best.Value, f * PolyLen(best.Value), out ts);
                        var R = Quaternion.FromToRotation(ta, ts);
                        X1 = X.Select(x => R * (x - A) + Tp).ToArray(); X1N = X1N.Select(x => R * x).ToArray();
                        Hrot = Matrix4x4.Translate(Tp) * Matrix4x4.Rotate(R) * Matrix4x4.Translate(-A);
                        c1 = Vector3.zero; foreach (var x in X1) c1 += x; c1 /= X1.Length;
                        mode = string.Format(ic, "far {0}@{1:F2}->{2}", nodes[J].name, f, best.Key);
                    }
                }
                if (reasons.Count == 0)
                {
                    // 3. set down on the hair: candidate anchors by distance from the centre
                    float bound = Mathf.Clamp(diam * u, HairDispMin, HairFar) / u; var refc = mode.StartsWith("far") ? c1 : c;
                    var cand = new List<int>(); h.grid.Within(c1, bound + 0.03f / u, cand);
                    cand = cand.OrderBy(k => (h.p[k] - c1).sqrMagnitude).ThenBy(k => k).ToList();
                    var tried = new List<Vector3>(); List<string> first = null; string firstDetail = ""; float L = 0.15f / u;
                    Vector3 xlo = Vector3.zero, xhi = Vector3.zero; foreach (var x in X1) { xlo = Vector3.Min(xlo, x - c1); xhi = Vector3.Max(xhi, x - c1); }
                    foreach (int ci in cand)
                    {
                        if (tried.Count >= HairTries) break;
                        var Hs = h.p[ci]; if (tried.Any(t => (t - Hs).magnitude < 0.008f / u)) continue; tried.Add(Hs);
                        var axis = new Vector3(Mathf.Max(Hs.x, -HairSkull / u), 0f, 0f); var nrm = (Hs - axis).normalized;
                        var sh = Hs - c1; var tl = h.tris.InBox(Hs + xlo - Vector3.one * (L + 0.01f / u), Hs + xhi + Vector3.one * (L + 0.01f / u));
                        var hgt = new float[X1.Length]; var tri = new int[X1.Length]; int hits = 0; float hmin = float.MaxValue;
                        for (int k = 0; k < X1.Length; k++)
                        {
                            float t; tri[k] = h.tris.Ray(X1[k] + sh + nrm * L, -nrm, tl, out t);
                            hgt[k] = tri[k] >= 0 ? L - t : float.NaN; if (tri[k] >= 0) { hits++; hmin = Mathf.Min(hmin, hgt[k]); }
                        }
                        var why = new List<string>(); string det;
                        if (hits == 0) { why.Add("no hair under it"); det = "support 0"; }
                        else
                        {
                            float delta = -hmin - HairEmbed / u; var mv = sh + nrm * delta;
                            var X2 = X1.Select(x => x + mv).ToArray(); var c2 = c1 + mv;
                            float support = (float)hits / X1.Length, disp = (c2 - refc).magnitude;
                            float pf = Inside(X2, cx.face, cx.faceN), pb = Inside(X2, cx.outfit, cx.outfitN), po = Overlap(X2);
                            var acc = new Dictionary<long, float>(); var cont = new HashSet<int>();
                            for (int k = 0; k < X1.Length; k++)
                            {
                                if (tri[k] < 0 || hgt[k] - hmin > band) continue;
                                float fw = 1f / (hgt[k] - hmin + 0.005f / u) / 3f;
                                for (int j = 0; j < 3; j++) { int hv = h.tris.t[3 * tri[k] + j]; cont.Add(hv); foreach (var kv in Wh(hv)) { float o; acc.TryGetValue(kv.Key, out o); acc[kv.Key] = o + fw * kv.Value; } }
                            }
                            float l1 = L1(acc, cont);
                            if (support < HairSupport) why.Add(string.Format(ic, "support {0:F2}", support));
                            if (pf > HairPen) why.Add(string.Format(ic, "face {0:F2}", pf));
                            if (pb > HairPen) why.Add(string.Format(ic, "outfit {0:F2}", pb));
                            if (po > HairPen) why.Add(string.Format(ic, "overlap {0:F2}", po));
                            if (disp > bound) why.Add(string.Format(ic, "moved {0:F1} > {1:F1} cm", 100f * disp * u, 100f * bound * u));
                            if (l1 > HairL1) why.Add(string.Format(ic, "weights L1 {0:F2}", l1));
                            float gs = -1f, bend = -1f;
                            // the 6 deepest vertices and the hair vertex under each (nearest corner of the hit triangle)
                            var byH = Enumerable.Range(0, X1.Length).Where(k => tri[k] >= 0).OrderBy(k => hgt[k]).ThenBy(k => k).Take(6).ToArray();
                            var hvH = byH.Select(k => { int hb = h.tris.t[3 * tri[k]]; float hd0 = float.MaxValue; for (int j = 0; j < 3; j++) { int hv = h.tris.t[3 * tri[k] + j]; float dd = (h.p[hv] - X2[k]).sqrMagnitude; if (dd < hd0) { hd0 = dd; hb = hv; } } return hb; }).ToArray();
                            if (why.Count == 0)
                            {
                                bend = Bend(h, acc, byH.Select(k => X2[k]).ToArray(), hvH);
                                if (bend > HairBend) why.Add(string.Format(ic, "bend {0:F1} > {1:F1} cm", 100f * bend, 100f * HairBend));
                            }
                            if (why.Count == 0)
                            {
                                var tg = h.tris.InBox(Hs + xlo + mv - sh - Vector3.one * (0.1f / u), Hs + xhi + mv - sh + Vector3.one * (0.1f / u));
                                gs = Median(X2.Select(x => h.tris.Dist(x, tg)).ToArray());
                                if (gs > gaMed + HairGapTol / u) why.Add(string.Format(ic, "gap med {0:F1} > arcade {1:F1} + {2:F1} cm", 100f * gs * u, 100f * gaMed * u, 100f * HairGapTol));
                            }
                            det = string.Format(ic, "anchor {0} of {1}, push {2:F1} moved {3:F1}/{4:F1} cm support {5:F2} face {6:F2} outfit {7:F2} overlap {8:F2} L1 {9:F2} bend {10} gap {11} arcade {12:F1} cm",
                                tried.Count, cand.Count, 100f * delta * u, 100f * disp * u, 100f * bound * u, support, pf, pb, po, l1, bend >= 0f ? (100f * bend).ToString("F1", ic) : "-", gs >= 0f ? (100f * gs * u).ToString("F1", ic) : "-", 100f * gaMed * u);
                            if (why.Count == 0)
                            {
                                ok = true; pw = Set(acc); detail = det; Hm = Matrix4x4.Translate(mv) * Hrot;
                                XP = X2.Select(x => Qi.MultiplyPoint3x4(x)).ToArray(); XN = X1N.Select(x => Qi.MultiplyVector(x).normalized).ToArray();
                                for (int j = 0; j < byH.Length; j++) dpairs.Add(new KeyValuePair<int, int>(byH[j], hvH[j]));
                                occ.AddRange(X2);
                                break;
                            }
                        }
                        if (first == null) { first = why; firstDetail = det; }
                    }
                    if (!ok)
                    {
                        if (first == null) reasons.Add(string.Format(ic, "no SIFAS hair vertex within {0:F1} cm", 100f * (bound * u + 0.03f)));
                        else { reasons.AddRange(first); detail = "nearest anchor: " + firstDetail; }
                    }
                }
              }
              if (hungTry && ok && whole != null)
              {   // the knot placed: the whole cluster (its tails at rest, moved as the knot) must not enter the face
                  float pf = Inside(Xall.Select(x => Hm.MultiplyPoint3x4(x)).ToArray(), cx.face, cx.faceN);
                  detail = "knot " + detail + string.Format(ic, ", whole cluster face {0:F2}", pf);
                  if (pf > HairPen) { ok = false; reasons.Add(string.Format(ic, "hung: whole cluster face {0:F2}", pf)); }
              }
              if (hungTry && whole != null)
              {
                  if (ok) mode = "hung from " + nodes[hungA].name + ", knot " + knotSel.Length + " v " + mode;
                  else { reasons.Insert(0, "whole cluster " + whole + " || knot " + knotSel.Length + " v " + mode + ":"); }
              }
            }
            if (ok && hungTry)
            {
                // the cluster keeps its arcade skin; its hair joint follows the knot's weight set (HungFollow), the tails swing (ArcSwing)
                if (!placedA.ContainsKey(hungA))
                {
                    placedA[hungA] = Hm;
                    if (clog != null) HungFollow(nodes[hungA], Qi * Hm * h.Q, pw, extraT, extraBp, nb);
                    if (drift && clog != null) foreach (var kv in dpairs) drifts.Add(HungDrift("hung " + d.name + "#" + cn, nodes[hungA], Qi * Hm * h.Q, XP[kv.Key], h, kv.Value));
                }
                foreach (int i in g) { show[i] = true; plog[i] = ST[i] + ": on (cluster " + cn + ", " + mode + ")"; }
            }
            else if (ok)
            {
                Clone(); var v = GV(); var n = GN(); var bw = GW();
                for (int k = 0; k < verts.Length; k++) { v[verts[k]] = XP[k]; n[verts[k]] = XN[k]; bw[verts[k]] = pw; }
                foreach (int i in g) { show[i] = true; plog[i] = ST[i] + ": on (cluster " + cn + ", " + mode + ") " + Names(pw); }
                if (drift) foreach (var kv in dpairs) drifts.Add(MakeDrift("cluster " + d.name + "#" + cn, pw, extraT, extraBp, nb, XP[kv.Key], h, kv.Value));
            }
            else
            {
                // hidden; its pieces within HairNear stay on the hair where they are (01cb909)
                foreach (int i in g) { if (DM[i] <= near && Attach(i)) { occ.AddRange(QP[i]); plog[i] += " (cluster " + cn + " hidden)"; } else plog[i] = ST[i] + ": hidden (cluster " + cn + ")"; }
            }
            if (clog != null) clog.Add("cluster " + cn + " " + head + ", " + mode + ": " + (ok ? "on " + Names(pw) : "hidden: " + string.Join(", ", reasons.ToArray())) + (detail.Length > 0 ? " | " + detail : ""));
        }
    }
    // hung (step 5): the cluster's vertices (verts) split by their weight on hung joints (hair-joint children that are not hair
    // joints themselves: outfit chains hung from a hair joint, HairSwingJoints): knot = positions in verts of the vertices with at
    // most half their weight on them; anchor = the hair joint the hung joints hang from (one for the cluster); knot null when the
    // cluster has no hung vertex or the rule cannot apply (why: the reason)
    void HungSplit(int[] verts, MeshData d, HairCtx cx, out int[] knot, out int anchor, out string why)
    {
        knot = null; anchor = -1; why = null;
        if (HairSwingJoints == null || cx.move == null) return;
        System.Func<int, bool> Hair = nd => nd >= 0 && nd < nodes.Length && HairSwingJoints.Contains(nodes[nd]);
        System.Func<int, bool> Hung = nd => nd >= 0 && nd < cx.move.Length && cx.move[nd] && !Hair(nd);
        var kn = new List<int>(); var anchors = new HashSet<int>(); var kw = new Dictionary<int, float>();
        for (int k = 0; k < verts.Length; k++)
        {
            var x = d.bw[verts[k]]; int[] ix = { x.boneIndex0, x.boneIndex1, x.boneIndex2, x.boneIndex3 }; float[] wx = { x.weight0, x.weight1, x.weight2, x.weight3 };
            float hw = 0f; int top = -1; float tw = 0f;
            for (int j = 0; j < 4; j++) { if (wx[j] <= 0f) continue; int nd = d.bones[ix[j]]; if (Hung(nd)) { hw += wx[j]; if (wx[j] > tw) { tw = wx[j]; top = nd; } } }
            if (hw > 0.5f)
            {
                var t = nodes[top]; while (t != null && !HairSwingJoints.Contains(t)) t = t.parent;
                anchors.Add(t != null ? System.Array.IndexOf(nodes, t) : -1);
            }
            else
            {
                kn.Add(k);
                for (int j = 0; j < 4; j++) { if (wx[j] <= 0f) continue; int nd = d.bones[ix[j]]; if (nd >= 0 && nd < cx.move.Length && cx.move[nd]) { float o; kw.TryGetValue(nd, out o); kw[nd] = o + wx[j]; } }
            }
        }
        if (anchors.Count == 0) return;
        if (anchors.Count > 1 || anchors.Contains(-1)) { why = "hung: tails on " + anchors.Count + " hair joints"; return; }
        anchor = anchors.First();
        var aT = nodes[anchor]; float inA = kw.Where(kv => nodes[kv.Key].IsChildOf(aT)).Sum(kv => kv.Value), all = kw.Values.Sum();
        if (all > 0f && inA < 0.99f * all) { why = string.Format(System.Globalization.CultureInfo.InvariantCulture, "hung: knot {0:F2} on its hair joint", inA / all); anchor = -1; return; }
        knot = kn.ToArray();
    }
    // the placed hair joint (placedA) that holds 99 % of the cluster's weight on the hair joints and their children under it; -1: none
    int FollowAnchor(int[] verts, MeshData d, HairCtx cx, Dictionary<int, Matrix4x4> placedA)
    {
        if (placedA.Count == 0 || cx.move == null) return -1;
        var kw = new Dictionary<int, float>();
        foreach (int i in verts)
        {
            var x = d.bw[i]; int[] ix = { x.boneIndex0, x.boneIndex1, x.boneIndex2, x.boneIndex3 }; float[] wx = { x.weight0, x.weight1, x.weight2, x.weight3 };
            for (int j = 0; j < 4; j++) { if (wx[j] <= 0f) continue; int nd = d.bones[ix[j]]; if (nd >= 0 && nd < cx.move.Length && cx.move[nd]) { float o; kw.TryGetValue(nd, out o); kw[nd] = o + wx[j]; } }
        }
        float all = kw.Values.Sum(); if (all <= 0f) return -1;
        foreach (var a in placedA.Keys) { var aT = nodes[a]; if (kw.Where(kv => nodes[kv.Key].IsChildOf(aT)).Sum(kv => kv.Value) >= 0.99f * all) return a; }
        return -1;
    }
    // the hair joint A follows its knot's weight set: each frame (HairBorneHung, before ArcSwing) A = sum of w x SIFAS bone x its
    // extra bind pose (outfit root space -> bone at bind, as Set) x place (the knot's move, outfit root space) x A at rest
    HairBorneHung hung;
    void HungFollow(Transform A, Matrix4x4 place, BoneWeight pw, List<Transform> extraT, List<Matrix4x4> extraBp, int nb)
    {
        if (hung == null) hung = gameObject.AddComponent<HairBorneHung>();
        var aRoot = root.worldToLocalMatrix * A.localToWorldMatrix;
        int[] ix = { pw.boneIndex0, pw.boneIndex1, pw.boneIndex2, pw.boneIndex3 }; float[] wx = { pw.weight0, pw.weight1, pw.weight2, pw.weight3 };
        var e = new HairBorneHung.Entry { a = A, b = new Transform[4], m = new Matrix4x4[4], w = new float[4] };
        for (int j = 0; j < 4; j++) if (wx[j] > 0f && ix[j] >= nb) { e.b[j] = extraT[ix[j] - nb]; e.m[j] = extraBp[ix[j] - nb] * place * aRoot; e.w[j] = wx[j]; }
        hung.entries.Add(e);
    }
    // drift pair of a hung knot vertex (outfit root space, placed) skinned rigidly by its hair joint A, and the hair vertex hvi
    Drift HungDrift(string label, Transform A, Matrix4x4 place, Vector3 vRoot, SifHair h, int hvi)
    {
        var dr = MakeDrift(label, new BoneWeight(), new List<Transform>(), new List<Matrix4x4>(), 0, vRoot, h, hvi);
        dr.cb[0] = A; dr.cbp[0] = (place * root.worldToLocalMatrix * A.localToWorldMatrix).inverse; dr.cw[0] = 1f;
        return dr;
    }
    // Bend (acceptance d, in motion): how far a piece's contact vertices leave the hair under them when the SIFAS hair swings.
    // The weight set acc (top 4, normalised, as Set) skins each contact point x (head frame) on the hair bones, the hair
    // vertex hv under it skins with its own weights; every swinging hair bone (*Hair*_Dyna) of the member is turned HairBendDeg
    // about its local x, then about its local z, both ways (4 test poses, restored at once; the physics has not run yet), and
    // the largest change of a pair's offset against the rest pose is returned in metres.
    float Bend(SifHair h, Dictionary<long, float> acc, IList<Vector3> xs, IList<int> hvs)
    {
        if (h.bps == null)
        {
            h.bps = h.r.Select(r => r.sharedMesh.bindposes).ToArray();
            var rx = new System.Text.RegularExpressions.Regex(@"Hair.*_Dyna$");
            h.dyna = h.r.SelectMany(r => r.bones).Where(b => b != null && rx.IsMatch(b.name)).Distinct().ToArray();
        }
        if (acc.Count == 0 || xs.Count == 0) return 0f;
        var top = acc.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).Take(4).ToArray(); float tw = top.Sum(kv => kv.Value);
        int n = xs.Count;
        var cb = new Transform[top.Length]; var cw = new float[top.Length]; var cp = new Vector3[n, top.Length];
        for (int j = 0; j < top.Length; j++)
        {
            int ri = (int)(top[j].Key >> 32), b = (int)(top[j].Key & 0xFFFFFFFF);
            cb[j] = h.r[ri].bones[b]; cw[j] = top[j].Value / tw; var M = h.bps[ri][b] * h.G[ri].inverse;
            for (int k = 0; k < n; k++) cp[k, j] = M.MultiplyPoint3x4(xs[k]);
        }
        var hb = new Transform[n, 4]; var hw = new float[n, 4]; var hp = new Vector3[n, 4];
        for (int k = 0; k < n; k++)
        {
            int hv = hvs[k], ri = h.ri[hv]; var x = h.bw[hv]; int[] ix = { x.boneIndex0, x.boneIndex1, x.boneIndex2, x.boneIndex3 }; float[] wx = { x.weight0, x.weight1, x.weight2, x.weight3 };
            for (int j = 0; j < 4; j++) if (wx[j] > 0f) { hb[k, j] = h.r[ri].bones[ix[j]]; hw[k, j] = wx[j]; hp[k, j] = h.bps[ri][ix[j]].MultiplyPoint3x4(h.raw[hv]); }
        }
        System.Func<Vector3[]> Off = () =>
        {
            var o = new Vector3[n];
            for (int k = 0; k < n; k++)
            {
                Vector3 s = Vector3.zero;
                for (int j = 0; j < cb.Length; j++) if (cb[j] != null) s += cw[j] * cb[j].localToWorldMatrix.MultiplyPoint3x4(cp[k, j]);
                for (int j = 0; j < 4; j++) if (hw[k, j] > 0f && hb[k, j] != null) s -= hw[k, j] * hb[k, j].localToWorldMatrix.MultiplyPoint3x4(hp[k, j]);
                o[k] = s;
            }
            return o;
        };
        var o0 = Off(); float worst = 0f;
        var keep = h.dyna.Select(t => t.localRotation).ToArray();
        foreach (var e in new[] { new Vector3(HairBendDeg, 0f, 0f), new Vector3(-HairBendDeg, 0f, 0f), new Vector3(0f, 0f, HairBendDeg), new Vector3(0f, 0f, -HairBendDeg) })
        {
            var q = Quaternion.Euler(e);
            for (int i = 0; i < h.dyna.Length; i++) h.dyna[i].localRotation = keep[i] * q;
            var o = Off();
            for (int k = 0; k < n; k++) worst = Mathf.Max(worst, (o[k] - o0[k]).magnitude);
            for (int i = 0; i < h.dyna.Length; i++) h.dyna[i].localRotation = keep[i];
        }
        return worst;
    }
    static float Median(float[] a) { if (a.Length == 0) return 0f; var s = (float[])a.Clone(); System.Array.Sort(s); return s[s.Length / 2]; }
    // Head accessories set down on the SIFAS hair (night G, 12-02; photos p12 You d115 star clip, p03 Kanan d090 hair tie).
    // Under the SIFAS head every outfit piece on the arcade head (Bip001_Head, its head-set nodes, the hair strands' roots and
    // joints, the outfit chains hanging there) keeps its arcade rest place in the head frame (eye seat, SeatHead). The arcade
    // places it on its own hair: You's star clip lies 4.4 mm (median) over the arcade hair, its pins 0.3 mm, Kanan's pony tie
    // band 4.3-4.7 mm around the arcade pony. The SIFAS hair has another shape, so at the same place 56-95 % of those vertices
    // were inside the SIFAS hair (night_g/NOTES.md, gaps.py / knot.py on -archdhairdump). The arcade has no SIFAS head, so the
    // rule is OUR DESIGN, measured against the arcade's own contact: each accessory cluster that sits on the arcade hair is moved
    // rigidly (translation, turn, uniform scale) so that its contact vertices have the same signed gap to the SIFAS hair as they
    // have to the arcade hair at rest:
    //  - pieces: connected triangles of an outfit mesh (part 0; not the body skin mesh, on the face texture or named *body*,
    //    whose head piece is the neck / nape skin) with more than half their vertices on a node under Bip001_Head
    //    (their most weighted node); clusters: pieces within SdLink of each other at rest over all outfit meshes (a clip and its pins, a tie and its
    //    ribbons).
    //  - on the hair: at least 3 vertices within SdNear of the arcade hair surface, and the cluster's median vertex nearer to the
    //    arcade hair than to the arcade face / skin (earrings on the ears, the body mesh's head-weighted skin stay).
    //  - fit: Gauss-Newton on the contact vertices (at most 160): residual = arcade gap - SIFAS gap (signed by the closest
    //    triangle's face normal, both meshes wound outward), parameters translation, turn about the cluster centre, scale about it;
    //    damped towards the arcade place (translation: only the hair normal is measured, so the cluster does not slide across
    //    the hair away from where the arcade has it), no turn and no scale (a flat clip fits by moving, a ring around a thicker
    //    pony by scale); 12 steps. A cluster still off (not accepted, or median residual over SdOff) gets a second start with
    //    weaker priors; the better accepted fit is kept.
    //  - accepted when the median |residual| drops by at least SdGain, or it grows by less than SdGain while the share of contact
    //    vertices inside the SIFAS hair beyond the arcade's own share drops by at least SdInGain (a piece pulled out of the hair to
    //    the arcade's side: Riko d130 2.3 -> 1.9 mm, inside 0.56 -> 0.23 with the arcade at 0.20); and the inside share is at most
    //    the arcade's share + SdInTol, or no more than before; moved at most SdMove, turned at most SdTurn, scale within SdScale. Else as before.
    //  - applied at rest: vertices on static nodes (Bip001_Head, head-set nodes, hair-strand joints, which do not swing under the
    //    SIFAS head) get the move in their own bind space; an outfit chain (an ArcSwing strand under the head that is no hair
    //    strand: Kanan d090's tie ribbons) gets its root node moved and turned (no scale) so the chain swings from the new
    //    place; a chain root used by more than one cluster is left (logged). Hair-borne pieces then go onto the SIFAS hair
    //    from their new rest place (HairBorneAttach).
    // Logged per cluster: [ARCHD] member N setdown ...
    const float SdLink = 0.003f, SdNear = 0.01f, SdMove = 0.06f, SdTurn = 30f, SdGain = 0.0005f, SdInTol = 0.15f, SdInGain = 0.1f, SdOff = 0.003f;
    // TEST -archdsdtops 1: pieces of the arcade "tops" part are set down onto the SIFAS hair like hair pieces (before 12-14)
    static readonly bool SdTops = ArcDance.Arg("-archdsdtops") == "1";
    static readonly Vector2 SdScale = new Vector2(0.8f, 1.5f);
    class SdSurf
    {
        // each triangle is listed in every grid cell its bounding box touches; a query walks cell rings outward from its own cell
        // and stops once the best distance is inside the rings walked (exact nearest, ~a few cells; the centroid grid with the
        // largest triangle's radius added to every query cost ~0.8 s a member, night_g PROGRESS 00:40)
        public Vector3[] p; public int[] t; public Vector3[] fn; readonly float cell;
        readonly Dictionary<long, List<int>> grid = new Dictionary<long, List<int>>(); readonly int[] stamp; int tick;
        static long Key(int x, int y, int z) { return ((long)(x & 0x1FFFFF) << 42) | ((long)(y & 0x1FFFFF) << 21) | (long)(z & 0x1FFFFF); }
        public SdSurf(Vector3[] pts, int[] tri, float cellSize)
        {
            p = pts; t = tri; cell = cellSize; int n = t.Length / 3; fn = new Vector3[n]; stamp = new int[n];
            for (int i = 0; i < n; i++)
            {
                Vector3 a = p[t[3 * i]], b = p[t[3 * i + 1]], c = p[t[3 * i + 2]];
                fn[i] = Vector3.Cross(b - a, c - a).normalized;
                Vector3 lo = Vector3.Min(a, Vector3.Min(b, c)), hi = Vector3.Max(a, Vector3.Max(b, c));
                int x0 = Mathf.FloorToInt(lo.x / cell), y0 = Mathf.FloorToInt(lo.y / cell), z0 = Mathf.FloorToInt(lo.z / cell);
                int x1 = Mathf.FloorToInt(hi.x / cell), y1 = Mathf.FloorToInt(hi.y / cell), z1 = Mathf.FloorToInt(hi.z / cell);
                for (int x = x0; x <= x1; x++) for (int y = y0; y <= y1; y++) for (int z = z0; z <= z1; z++)
                { var k = Key(x, y, z); List<int> l; if (!grid.TryGetValue(k, out l)) grid[k] = l = new List<int>(); l.Add(i); }
            }
        }
        // signed distance (face normal of the closest triangle) within reach, float.MaxValue when none; cp / n the closest point, normal
        public float Signed(Vector3 q, float reach, out Vector3 cp, out Vector3 n)
        {
            cp = q; n = Vector3.zero; tick++;
            int cx = Mathf.FloorToInt(q.x / cell), cy = Mathf.FloorToInt(q.y / cell), cz = Mathf.FloorToInt(q.z / cell);
            int R = Mathf.CeilToInt(reach / cell) + 1; float best = float.MaxValue; int bt = -1;
            for (int s = 0; s <= R; s++)
            {
                for (int x = -s; x <= s; x++) for (int y = -s; y <= s; y++) for (int z = -s; z <= s; z++)
                {
                    if (System.Math.Max(System.Math.Abs(x), System.Math.Max(System.Math.Abs(y), System.Math.Abs(z))) != s) continue;
                    List<int> l; if (!grid.TryGetValue(Key(cx + x, cy + y, cz + z), out l)) continue;
                    foreach (int i in l)
                    {
                        if (stamp[i] == tick) continue; stamp[i] = tick;
                        var c = TriSet.ClosestOn(q, p[t[3 * i]], p[t[3 * i + 1]], p[t[3 * i + 2]]); float d = (c - q).sqrMagnitude;
                        // the closest point on an edge or corner is shared by several triangles at the same distance; the one
                        // whose face faces q the most gives the sign (else the sign followed the order the triangles were met in)
                        float tol = 1e-5f * best + 1e-12f;
                        if (d < best - tol) { best = d; bt = i; cp = c; }
                        else if (d <= best + tol && bt >= 0 && Mathf.Abs(Vector3.Dot(q - c, fn[i])) > Mathf.Abs(Vector3.Dot(q - cp, fn[bt]))) { best = Mathf.Min(best, d); bt = i; cp = c; }
                    }
                }
                // a cell of ring s + 1 is at least s cells from q: nothing nearer is left
                if (bt >= 0 && best <= (s * cell) * (s * cell)) break;
            }
            if (bt < 0 || best > reach * reach) { cp = q; return float.MaxValue; }
            n = fn[bt]; float sd = Mathf.Sqrt(best); return Vector3.Dot(q - cp, n) >= 0f ? sd : -sd;
        }
    }
    static Vector3 RotVec(Quaternion q) { float a; Vector3 ax; q.ToAngleAxis(out a, out ax); if (a > 180f) a -= 360f; return float.IsNaN(ax.x) || float.IsInfinity(ax.x) || Mathf.Abs(a) < 1e-6f ? Vector3.zero : ax * (a * Mathf.Deg2Rad); }
    static bool Solve(double[,] A, double[] b)
    {
        int n = b.Length;
        for (int c = 0; c < n; c++)
        {
            int piv = c; for (int r = c + 1; r < n; r++) if (System.Math.Abs(A[r, c]) > System.Math.Abs(A[piv, c])) piv = r;
            if (System.Math.Abs(A[piv, c]) < 1e-15) return false;
            if (piv != c) { for (int k = 0; k < n; k++) { var x = A[c, k]; A[c, k] = A[piv, k]; A[piv, k] = x; } var y = b[c]; b[c] = b[piv]; b[piv] = y; }
            for (int r = c + 1; r < n; r++) { double f = A[r, c] / A[c, c]; if (f == 0) continue; for (int k = c; k < n; k++) A[r, k] -= f * A[c, k]; b[r] -= f * b[c]; }
        }
        for (int c = n - 1; c >= 0; c--) { double s = b[c]; for (int k = c + 1; k < n; k++) s -= A[c, k] * b[k]; b[c] = s / A[c, c]; }
        return true;
    }
    // Strand start (C2, user 12-08: "place each accessory exactly where the arcade puts it relative to the head / hair, 100 % on
    // SIFAS"; OUR DESIGN, the arcade has no SIFAS head). A cluster the set-down leaves off the arcade's contact (both starts:
    // not accepted, or a median residual over SdOff; the 231 "hair differs" outfits, night_g/NOTES.md) often is a tie on the
    // root of an arcade strand the SIFAS hair has elsewhere: Eli's ponytail bow sits on the base of the arcade ponytail, the
    // SIFAS ponytail starts lower, so a rigid fit near the arcade place cannot reach it. Where the arcade puts it relative to
    // the hair is then its place relative to that strand's root, so it is carried to the root of the matching SIFAS strand:
    //  - the arcade strand: the strand root (a node under the head whose child is a hair joint, HairSwingJoints) nearest the
    //    centre of the cluster's contact on the arcade hair, within SsNear (3 cm); none: no strand start (scalp pieces);
    //  - the SIFAS strand: the hair chains of the SIFAS hair renderers (bones "<prefix><k>_Dyna" with Hair in the prefix), each
    //    by its first two bones' pivots at bind (the hair bind poses through the head's bind, SifHair.G); the chain of the
    //    same side (as HairBornePlace's "far" step) whose first pivot is nearest the arcade root, within SdMove;
    //  - the cluster is turned about the arcade root by the rotation taking the arcade strand's first segment (root -> first
    //    hair joint) onto the SIFAS one (FromToRotation) and moved so the root goes to the SIFAS first pivot; from there the
    //    same fit (both starts) sets it down on the SIFAS hair. Taken only when that fit is accepted (Judge), reaches the
    //    arcade's contact (median residual at most SdOff) and is at least SdGain better than the best fit from the arcade
    //    place; else everything stays as before (an accepted cluster from the arcade place is never tried).
    // Logged on the cluster's setdown line: "| from the arcade place .. mm (ok / off) | strand <root> -> <SIFAS chain> ...:
    // fit .. mm in .., taken / not taken" or "| no strand start: <why>".
    const float SsNear = 0.03f;
    string StrandStart(List<int> cont, Vector3[] cA, SifHair h, Matrix4x4 Q, float u, out Matrix4x4 Hm)
    {
        var ic = System.Globalization.CultureInfo.InvariantCulture; Hm = Matrix4x4.identity;
        if (HairSwingJoints == null || HairSwingJoints.Count == 0) return "no strand start: no arcade hair joints";
        var w2r = root.worldToLocalMatrix;
        System.Func<int, Vector3> Pos = i => Q.MultiplyPoint3x4(w2r.MultiplyPoint3x4(nodes[i].position));
        Vector3 ca = Vector3.zero; foreach (int k in cont) ca += cA[k]; ca /= Mathf.Max(1, cont.Count);
        int R0 = -1, K0 = -1; float bd = SsNear / u;
        for (int i = 0; i < nodes.Length; i++)
        {
            if (HairSwingJoints.Contains(nodes[i]) || nodes[i] == arcHead || !nodes[i].IsChildOf(arcHead)) continue;
            int kid = -1; for (int j = 0; j < nodes.Length && kid < 0; j++) if (nodes[j].parent == nodes[i] && HairSwingJoints.Contains(nodes[j])) kid = j;
            if (kid < 0) continue;
            float d = (Pos(i) - ca).magnitude; if (d < bd) { bd = d; R0 = i; K0 = kid; }
        }
        if (R0 < 0) return string.Format(ic, "no strand start: no arcade strand root within {0:F0} mm of the contact", SsNear * 1000f);
        Vector3 A = Pos(R0), ta = (Pos(K0) - A).normalized;
        var rx = new System.Text.RegularExpressions.Regex(@"^(.*Hair.*?)(\d+)_Dyna$");
        string best = null; Vector3 P1 = Vector3.zero, P2 = Vector3.zero; float bs = SdMove / u, side = 0.03f / u;
        for (int ri = 0; ri < h.r.Length; ri++)
        {
            var bones = h.r[ri].bones; var bp = h.r[ri].sharedMesh.bindposes; var by = new Dictionary<string, SortedDictionary<int, int>>();
            for (int b = 0; b < bones.Length && b < bp.Length; b++)
            {
                if (bones[b] == null) continue; var mt = rx.Match(bones[b].name); if (!mt.Success) continue;
                SortedDictionary<int, int> l; if (!by.TryGetValue(mt.Groups[1].Value, out l)) by[mt.Groups[1].Value] = l = new SortedDictionary<int, int>();
                l[int.Parse(mt.Groups[2].Value)] = b;
            }
            foreach (var kv in by)
            {
                if (kv.Value.Count < 2) continue; var b2 = kv.Value.Values.Take(2).ToArray();
                Vector3 p1 = h.G[ri].MultiplyPoint3x4(bp[b2[0]].inverse.GetColumn(3)), p2 = h.G[ri].MultiplyPoint3x4(bp[b2[1]].inverse.GetColumn(3));
                if (Mathf.Abs(A.y) > side && Mathf.Abs(p1.y) > side && Mathf.Sign(p1.y) != Mathf.Sign(A.y)) continue;
                float d = (p1 - A).magnitude; if (d < bs) { bs = d; best = kv.Key; P1 = p1; P2 = p2; }
            }
        }
        if (best == null) return string.Format(ic, "no strand start: {0}: no SIFAS hair chain on its side within {1:F0} mm", nodes[R0].name, SdMove * 1000f);
        var R = Quaternion.FromToRotation(ta, (P2 - P1).normalized);
        Hm = Matrix4x4.Translate(P1) * Matrix4x4.Rotate(R) * Matrix4x4.Translate(-A);
        return string.Format(ic, "strand {0} -> {1} (root {2:F1} mm from the contact; moved {3:F1} mm, turned {4:F1} deg)", nodes[R0].name, best, 1000f * u * bd, 1000f * u * bs, Quaternion.Angle(Quaternion.identity, R));
    }
    static readonly bool HairDiffKeep = ArcDance.Arg("-archdhairdiff") != "fit";
    Dictionary<int, List<int[]>> sdKeep = new Dictionary<int, List<int[]>>();   // mesh index -> kept "hair differs" clusters' vertices (AttachKept)
    // user 12-09 audit (loading.md item 1): SetDownHeadAcce (ArcHdSetdownCache.cs) makes the SIFAS hair, then serves the result
    // below from the disk cache or computes it here (h: MakeSifHair's, with triangles; olds: -archdmeshcheck's old-way meshes,
    // set down with ds). Everything this computes reaches Build only through sdKeep, the ds entries it replaces, the chain-root
    // moves and its log lines; all four are recorded in sdOut (null: not recorded) for the cache.
    // A change to this function or a helper it calls (StrandStart, SdSurf, PGrid, Solve, Median, RotVec, SdHeadMove,
    // ArcSwing.Strands, MeshData.WithTri) must bump SdCacheVer.
    void SetDownCore(SifHair h, MeshData[] ds, string dir, MeshData[] olds)
    {
        var ic = System.Globalization.CultureInfo.InvariantCulture;
        float u = h.unit; var Q = h.Q; var Qi = Q.inverse; var w2r = root.worldToLocalMatrix; var r2w = root.localToWorldMatrix;
        var AP = new List<Vector3>(); var AT = new List<int>(); var KP = new List<Vector3>(); var KT = new List<int>();
        foreach (var d in ds)
        {
            if (!d.skip || d.part != 1 || d.v == null || d.tri == null) continue;
            Vector3[] nr; var rp = RestOf(d, out nr); if (rp == null) continue;
            bool hair = (d.name ?? "").IndexOf("hair", System.StringComparison.OrdinalIgnoreCase) >= 0;
            var P = hair ? AP : KP; var T = hair ? AT : KT; int o = P.Count;
            foreach (var x in rp) P.Add(Q.MultiplyPoint3x4(x)); foreach (int i in d.tri) T.Add(o + i);
        }
        if (AT.Count == 0) { SdLog("[ARCHD] member " + slotN + " setdown: no arcade hair mesh"); return; }
        float cell = 0.01f / u;
        var arc = new SdSurf(AP.ToArray(), AT.ToArray(), cell); var skin = KT.Count > 0 ? new SdSurf(KP.ToArray(), KT.ToArray(), cell) : null;
        var sif = new SdSurf(h.tris.p, h.tris.t, cell);
        // nodes under the arcade head; outfit chains (ArcSwing strands under it that are no hair strands): joint -> strand root
        var idx = new Dictionary<Transform, int>(); for (int i = 0; i < nodes.Length; i++) idx[nodes[i]] = i;
        var inHead = new bool[nodes.Length]; for (int i = 0; i < nodes.Length; i++) inHead[i] = nodes[i] == arcHead || nodes[i].IsChildOf(arcHead);
        var chainRoot = new int[nodes.Length]; for (int i = 0; i < nodes.Length; i++) chainRoot[i] = -1;
        var byName = new Dictionary<string, int>(); for (int i = 0; i < nodes.Length; i++) if (!byName.ContainsKey(nodes[i].name)) byName[nodes[i].name] = i;
        var strands = ArcSwing.Strands(dir);
        if (strands != null)
            foreach (var s in strands)
            {
                var js = new List<int>(); foreach (var nm in s) { int j; if (!byName.TryGetValue(nm, out j)) break; js.Add(j); }
                if (js.Count < 2) continue;
                if (HairSwingJoints != null && js.Any(j => HairSwingJoints.Contains(nodes[j]))) continue;   // a hair strand: rigid under the SIFAS head
                // audit 12-03: a foreign root (ArcSwing: the strand's first particle is
                // not the transform parent of its second, e.g. Riko d122 top_tie hangs from Bip001_Spine1) does not carry the chain
                // when it moves: the chain's own transform parent does, and the foreign root is no link of it. Before, js[0] was
                // taken as the root (moved without dragging the chain, its vertices skipped).
                int r0 = js[0];
                var pj1 = nodes[js[1]].parent;
                if (pj1 != nodes[js[0]]) { if (pj1 == null || !idx.TryGetValue(pj1, out r0)) continue; js.RemoveAt(0); js.Insert(0, r0); }
                if (!inHead[r0] || nodes[r0] == arcHead) continue;
                foreach (int j in js) if (chainRoot[j] < 0) chainRoot[j] = r0;
            }
        float near = SdNear / u, link = SdLink / u, reach = SdMove / u;
        var rootUse = new Dictionary<int, HashSet<int>>();   // chain root -> clusters with vertices on it
        // head pieces of every outfit mesh (part 0): connected triangles with more than half their vertices on a node under the head
        var mTop = new int[ds.Length][]; var mHp = new Vector3[ds.Length][];
        var faceCols = new HashSet<int>(ds.Where(x => x.part == 1 && (x.name ?? "").IndexOf("hair", System.StringComparison.OrdinalIgnoreCase) < 0).Select(x => x.col));
        var pcM = new List<int>(); var pcV = new List<int[]>();
        for (int di = 0; di < ds.Length; di++)
        {
            var d = ds[di]; if (d.skip || d.part != 0 || d.v == null || d.tri == null) continue;
            if (d.faceFront) { SdLog("[ARCHD] member " + slotN + " setdown: " + d.name + " is on the face (SeatFaceFront): not a cluster"); continue; }
            int nv = d.nv; var top = new int[nv];
            for (int k = 0; k < nv; k++)
            {
                if (d.node >= 0) { top[k] = d.node; continue; }
                var x = d.bw[k]; int bi = x.boneIndex0; float bw = x.weight0;
                if (x.weight1 > bw) { bi = x.boneIndex1; bw = x.weight1; } if (x.weight2 > bw) { bi = x.boneIndex2; bw = x.weight2; } if (x.weight3 > bw) { bi = x.boneIndex3; bw = x.weight3; }
                top[k] = bi >= 0 && bi < d.bones.Length ? d.bones[bi] : -1;
            }
            System.Func<int, bool> H = k => top[k] >= 0 && top[k] < nodes.Length && inHead[top[k]];
            if (!Enumerable.Range(0, nv).Any(H)) continue;
            // the body skin mesh: its head-weighted piece is the neck / nape skin under the hair, no accessory; it stays. Skin: on the
            // arcade face's texture (597 of the 643 head-weighted body meshes, night_g/tools/skincol.py) or named "<member>_body..."
            // (the other 46 have their own skin texture: d007, d015, d020, ...; no accessory mesh has "body" in its name)
            if ((faceCols.Contains(d.col) && !d.headX) || (d.name ?? "").IndexOf("body", System.StringComparison.OrdinalIgnoreCase) >= 0)   // a head extra (on the face material too): by name only
            { SdLog("[ARCHD] member " + slotN + " setdown: " + d.name + " is the body skin: its head piece stays"); continue; }
            var par = new int[nv]; for (int k = 0; k < nv; k++) par[k] = k;
            System.Func<int, int> F = a => { while (par[a] != a) { par[a] = par[par[a]]; a = par[a]; } return a; };
            for (int k = 0; k + 2 < d.tri.Length; k += 3) { int a = F(d.tri[k]); par[F(d.tri[k + 1])] = a; par[F(d.tri[k + 2])] = a; }
            var pcs = new Dictionary<int, List<int>>(); var used = new bool[nv]; foreach (int k in d.tri) used[k] = true;
            for (int k = 0; k < nv; k++) if (used[k]) { List<int> l; int r = F(k); if (!pcs.TryGetValue(r, out l)) pcs[r] = l = new List<int>(); l.Add(k); }
            bool any = false;
            foreach (var l in pcs.Values) if (l.Count(k => H(k)) * 2 > l.Count) { pcM.Add(di); pcV.Add(l.ToArray()); any = true; }
            if (!any) continue;
            Vector3[] nrm; var rest = RestOf(d, out nrm); if (rest == null) { while (pcM.Count > 0 && pcM[pcM.Count - 1] == di) { pcM.RemoveAt(pcM.Count - 1); pcV.RemoveAt(pcV.Count - 1); } continue; }
            mTop[di] = top; mHp[di] = rest.Select(x => Q.MultiplyPoint3x4(x)).ToArray();
        }
        int NP = pcM.Count; if (NP == 0) return;
        // clusters over all meshes: pieces within SdLink at rest (a tie and its ribbons in another mesh are one unit)
        var cp = new int[NP]; for (int i = 0; i < NP; i++) cp[i] = i;
        System.Func<int, int> G = a => { while (cp[a] != a) { cp[a] = cp[cp[a]]; a = cp[a]; } return a; };
        var allP = new List<Vector3>(); var owner = new List<int>();
        for (int i = 0; i < NP; i++) foreach (int k in pcV[i]) { allP.Add(mHp[pcM[i]][k]); owner.Add(i); }
        var grid = new PGrid(allP.ToArray(), link); var tmp = new List<int>();
        for (int i = 0; i < NP; i++) foreach (int k in pcV[i]) { tmp.Clear(); grid.Within(mHp[pcM[i]][k], link, tmp); foreach (int o in tmp) if (G(owner[o]) != G(i)) cp[G(owner[o])] = G(i); }
        var clusters = Enumerable.Range(0, NP).GroupBy(i => G(i)).Select(g => g.SelectMany(i => pcV[i].Select(k => new KeyValuePair<int, int>(pcM[i], k))).ToArray()).ToList();
        var movedRoots = new HashSet<int>(); var rootMoves = new List<System.Action>(); var underMoved = new bool[nodes.Length];   // audit 12-03 (lead), below
        var plans = new List<System.Action>(); var cloned = new bool[ds.Length]; var oCloned = new bool[ds.Length]; int cn = 0;
        // audit 12-03: every cluster's chain roots counted first, before the early-outs below. Before, only accepted clusters
        // registered theirs, so a root shared with a kept / skipped cluster counted once and moved, dragging that cluster's chain.
        var cRoots = new List<HashSet<int>>();
        for (int ci = 0; ci < clusters.Count; ci++)
        {
            var rs = new HashSet<int>();
            foreach (var x in clusters[ci]) { int tn = mTop[x.Key][x.Value]; if (tn >= 0 && tn < nodes.Length && chainRoot[tn] >= 0) rs.Add(chainRoot[tn]); }
            foreach (int ro in rs) { HashSet<int> s; if (!rootUse.TryGetValue(ro, out s)) rootUse[ro] = s = new HashSet<int>(); s.Add(ci + 1); }
            cRoots.Add(rs);
        }
        foreach (var cv in clusters)
        {
            int cid = ++cn;
            var meshNames = cv.Select(x => x.Key).Distinct().Select(di => ds[di].name).ToArray();
            string label = "cluster " + cid + " (" + string.Join(" + ", meshNames) + ")";
            // a piece of the arcade "tops" part (the upper garment: collar, choker, neck band; c17_hanamaru_MHR_topsacce, Maki
            // NTT_tops, Mari BM_topsA, the maid collars) is worn on the neck, not on the hair: its head-weighted back half lies
            // inside the arcade hair at the nape, so the fit took it for a hair piece and lifted it onto the SIFAS hair (Hanamaru
            // d127: the choker moved 28.6 mm, a black tab stood out behind the jaw and the cut neck under it showed; user report
            // 12-14). It stays where the arcade puts it, as with -archdhairacce keep. -archdsdtops 1 (A/B): set down as before.
            if (!SdTops && meshNames.All(nm => (nm ?? "").IndexOf("tops", System.StringComparison.OrdinalIgnoreCase) >= 0))
            { SdLog("[ARCHD] member " + slotN + " setdown " + label + ": " + cv.Length + " v, a tops piece (neck wear, not a hair piece): as before"); continue; }
            var hp = cv.Select(x => mHp[x.Key][x.Value]).ToArray();
            var sa = new float[cv.Length]; var cont = new List<int>(); float dHair = float.MaxValue, dSkin = float.MaxValue;
            var aH = new float[cv.Length]; var aK = new float[cv.Length];   // |distance| to the arcade hair / face-skin (2 cm when farther)
            var cA = new Vector3[cv.Length];   // the closest arcade hair point
            for (int k = 0; k < cv.Length; k++)
            {
                Vector3 c0, n0; sa[k] = arc.Signed(hp[k], 0.02f / u, out c0, out n0); aH[k] = aK[k] = 0.02f / u; cA[k] = c0;
                if (sa[k] < float.MaxValue) { aH[k] = Mathf.Abs(sa[k]); dHair = Mathf.Min(dHair, aH[k]); if (aH[k] <= near) cont.Add(k); }
                if (skin != null) { float s2 = skin.Signed(hp[k], 0.02f / u, out c0, out n0); if (s2 < float.MaxValue) { aK[k] = Mathf.Abs(s2); dSkin = Mathf.Min(dSkin, aK[k]); } }
            }
            // nearer to the face / skin than to the hair by the median vertex: a skin piece (the body mesh's head-weighted skin, an
            // ear) or an earring stays; one vertex touching the skin (a clip's pin end at the temple) does not decide it
            float mH = Median(aH), mK = Median(aK);
            if (cont.Count < 3 || mK < mH)
            {
                SdLog(string.Format(ic, "[ARCHD] member {0} setdown {1}: {2} v, not on the arcade hair ({3} within {4:F0} mm, nearest hair {5} mm, face / skin {6} mm, median {7:F1} / {8:F1} mm): as before",
                    slotN, label, cv.Length, cont.Count, SdNear * 1000f, dHair < float.MaxValue ? (1000f * u * dHair).ToString("F1", ic) : ">20", dSkin < float.MaxValue ? (1000f * u * dSkin).ToString("F1", ic) : ">20", 1000f * u * mH, 1000f * u * mK));
                continue;
            }
            if (cont.Count > 160) { int st = (cont.Count + 159) / 160; cont = cont.Where((k, i) => i % st == 0).ToList(); }
            Vector3 cc = Vector3.zero; foreach (var x in hp) cc += x; cc /= hp.Length;
            float L = 0f; foreach (var x in hp) L = Mathf.Max(L, (x - cc).magnitude); L = Mathf.Max(L, 0.005f / u);
            Vector3 tr = Vector3.zero; var rot = Quaternion.identity; float sc = 1f;
            System.Func<Vector3, Vector3> Mv = x => cc + tr + rot * ((x - cc) * sc);
            System.Func<float[]> Res = () =>
            {
                var r = new float[cont.Count];
                for (int i = 0; i < cont.Count; i++) { Vector3 c0, n0; float s = sif.Signed(Mv(hp[cont[i]]), reach, out c0, out n0); r[i] = s < float.MaxValue ? sa[cont[i]] - s : float.MaxValue; }
                return r;
            };
            System.Func<float[], float> MedAbs = r => Median(r.Where(x => x < float.MaxValue).Select(Mathf.Abs).DefaultIfEmpty(float.MaxValue).ToArray());
            System.Func<float[], float> InFrac = r => (float)r.Select((x, i) => x < float.MaxValue && sa[cont[i]] - x < 0f).Count(q => q) / cont.Count;
            var r0 = Res(); float m0 = MedAbs(r0), in0 = InFrac(r0);
            float inA = (float)cont.Count(k => sa[k] < 0f) / cont.Count;
            if (m0 == float.MaxValue)
            {   // audit 12-03: no contact vertex has SIFAS hair within reach; before, this left no line
                SdLog(string.Format(ic, "[ARCHD] member {0} setdown {1}: {2} v, {3} contact, no SIFAS hair within {4:F0} mm of any contact vertex: as before",
                    slotN, label, cv.Length, cont.Count, 1000f * u * reach));
                continue;
            }
            // the fit (12 Gauss-Newton steps from the arcade place) with prior weights scaled by kt / kr / ks
            System.Action<double, double, double> Fit = (kt, kr, ks) => { tr = Vector3.zero; rot = Quaternion.identity; sc = 1f;
            for (int it = 0; it < 12; it++)
            {
                var A = new double[7, 7]; var b = new double[7]; int m = 0;
                foreach (int k in cont)
                {
                    var x = Mv(hp[k]); Vector3 c0, n0; float s = sif.Signed(x, reach, out c0, out n0); if (s == float.MaxValue) continue;
                    float res = sa[k] - s; var lv = x - cc - tr; var jr = Vector3.Cross(lv, n0) / L; float js = Vector3.Dot(n0, lv) / L;
                    double[] J = { n0.x, n0.y, n0.z, jr.x, jr.y, jr.z, js };
                    for (int a = 0; a < 7; a++) { b[a] += J[a] * res; for (int c = 0; c < 7; c++) A[a, c] += J[a] * J[c]; }
                    m++;
                }
                if (m < 3) break;
                // priors towards the arcade place: translation (only the hair's normal direction is measured; across the hair the
                // cluster must stay where the arcade has it on the face), turn, scale; each against its accumulated value
                double lt = 0.05 * m * kt, lr = 0.3 * m * kr, ls = 3.0 * m * ks;
                for (int a = 0; a < 3; a++) { A[a, a] += lt; b[a] -= lt * tr[a]; }
                var wcur = RotVec(rot) * L; for (int a = 0; a < 3; a++) { A[3 + a, 3 + a] += lr; b[3 + a] -= lr * wcur[a]; }
                A[6, 6] += ls; b[6] -= ls * (sc - 1f) * L;
                if (!Solve(A, b)) break;
                tr += new Vector3((float)b[0], (float)b[1], (float)b[2]);
                var w = new Vector3((float)b[3], (float)b[4], (float)b[5]) / L;
                if (w.sqrMagnitude > 1e-12f) rot = Quaternion.AngleAxis(w.magnitude * Mathf.Rad2Deg, w.normalized) * rot;
                sc *= 1f + (float)b[6] / L;
            } };
            float m1 = 0f, in1 = 0f, ang = 0f; bool ok = false;
            System.Action Judge = () =>
            {
                var r1 = Res(); m1 = MedAbs(r1); in1 = InFrac(r1); ang = Quaternion.Angle(Quaternion.identity, rot);
                ok = (m1 <= m0 - SdGain / u || (m1 < m0 + SdGain / u && Mathf.Max(0f, in1 - inA) <= Mathf.Max(0f, in0 - inA) - SdInGain)) && in1 <= Mathf.Max(in0, inA + SdInTol) && tr.magnitude <= reach && ang <= SdTurn && sc >= SdScale.x && sc <= SdScale.y;
            };
            Fit(1, 1, 1); Judge();
            // still off the arcade's contact (not accepted, or a median residual over SdOff): a second start with priors a fifth /
            // a third / a tenth as strong, so a tie can slide and widen to where the SIFAS tail is (Nozomi's twin-tail ties, d016:
            // the strong priors stopped at 7 mm); the better accepted fit is kept
            if (!ok || m1 > SdOff / u)
            {
                var keep = new { tr, rot, sc, m1, in1, ang, ok };
                Fit(0.2, 0.3, 0.1); Judge();
                if (!ok || (keep.ok && keep.m1 <= m1)) { tr = keep.tr; rot = keep.rot; sc = keep.sc; m1 = keep.m1; in1 = keep.in1; ang = keep.ang; ok = keep.ok; }
            }
            // the strand start (C2, below): a cluster still off the arcade's contact
            var Hpre = Matrix4x4.identity; string start = "";
            if (!ok || m1 > SdOff / u)
            {
                Matrix4x4 Hm; string why = StrandStart(cont, cA, h, Q, u, out Hm);
                string from = string.Format(ic, " | from the arcade place {0:F1} mm ({1})", 1000f * u * m1, ok ? "ok" : "off");
                if (why.StartsWith("strand"))
                {
                    var keepS = new { tr, rot, sc, m1, in1, ang, ok, hp, cc, L };
                    hp = hp.Select(x => Hm.MultiplyPoint3x4(x)).ToArray();
                    cc = Vector3.zero; foreach (var x in hp) cc += x; cc /= hp.Length;
                    L = 0f; foreach (var x in hp) L = Mathf.Max(L, (x - cc).magnitude); L = Mathf.Max(L, 0.005f / u);
                    Fit(1, 1, 1); Judge();
                    if (!ok || m1 > SdOff / u)
                    {
                        var k1 = new { tr, rot, sc, m1, in1, ang, ok };
                        Fit(0.2, 0.3, 0.1); Judge();
                        if (!ok || (k1.ok && k1.m1 <= m1)) { tr = k1.tr; rot = k1.rot; sc = k1.sc; m1 = k1.m1; in1 = k1.in1; ang = k1.ang; ok = k1.ok; }
                    }
                    bool better = ok && m1 <= SdOff / u && (!keepS.ok || m1 < keepS.m1 - SdGain / u);
                    start = from + string.Format(ic, " | {0}: fit {1:F1} mm in {2:F2}{3}", why, 1000f * u * m1, in1, better ? ", taken" : ", not taken (" + (!ok ? "no fit" : m1 > SdOff / u ? "not on the contact: over " + (SdOff * 1000f).ToString("F0", ic) + " mm"
                        : "no gain over " + (1000f * u * keepS.m1).ToString("F1", ic) + " mm") + ")");
                    if (better) Hpre = Hm;
                    else { tr = keepS.tr; rot = keepS.rot; sc = keepS.sc; m1 = keepS.m1; in1 = keepS.in1; ang = keepS.ang; ok = keepS.ok; hp = keepS.hp; cc = keepS.cc; L = keepS.L; }
                }
                else start = from + " | " + why;
            }
            // hair shift: how far the SIFAS hair surface lies from the arcade hair under the contact vertices (median; 20 mm when
            // none within 2 cm). Large: the hair the arcade ties the piece to has no SIFAS counterpart there (a ponytail the SIFAS
            // head wears elsewhere or not at all): no rigid place can match the arcade's contact (sheet status "hair differs").
            var hsh = cont.Select(k => { Vector3 c1, n1; float s = sif.Signed(cA[k], 0.02f / u, out c1, out n1); return s < float.MaxValue ? Mathf.Abs(s) : 0.02f / u; }).ToArray();
            // hair-borne: vertices whose most weighted node is an arcade hair joint (HairSwingJoints): HairBorneAttach / HairBornePlace
            // (m9) put those pieces onto the SIFAS hair afterwards from the place set here, so their final place is m9's
            int nHB = HairSwingJoints == null ? 0 : cv.Count(x => { int tn = mTop[x.Key][x.Value]; return tn >= 0 && tn < nodes.Length && HairSwingJoints.Contains(nodes[tn]); });
            string line = string.Format(ic, "{0}: {1} v, {2} contact, arcade gap med {3:F1} mm (in {4:F2}) | SIFAS before med |res| {5:F1} mm in {6:F2} -> after {7:F1} mm in {8:F2} | move {9:F1} mm turn {10:F1} deg scale {11:F3} | hair shift med {12:F1} mm | hair-borne {13} v",
                label, cv.Length, cont.Count, 1000f * u * Median(cont.Select(k => sa[k]).ToArray()), inA, 1000f * u * m0, in0, 1000f * u * m1, in1, 1000f * u * tr.magnitude, ang, sc, 1000f * u * Median(hsh), nHB);
            // hair differs (user 12-08, C2: "exactly where the arcade puts it relative to the head / hair"; where the SIFAS hair
            // differs, the arcade's head-relative place, attached to the nearest SIFAS bones): no rigid place reaches the arcade
            // contact (the accepted fit, or the place itself when no fit is accepted, stays over SdOff), so the cluster keeps its
            // arcade place in the head frame (before: the accepted fit moved it up to SdMove towards a SIFAS hair of another shape,
            // Eli's ties 10-40 mm) and its head-weighted vertices go onto the SIFAS hair bones nearest to it (AttachKept), or stay
            // on the head when no SIFAS hair is within HairNear. -archdhairdiff fit: the accepted fit is applied (as before).
            if (HairDiffKeep && (ok ? m1 : m0) > SdOff / u)
            {
                int nKept = 0;
                foreach (var g in cv.GroupBy(x => x.Key))
                {
                    var dd = ds[g.Key]; if (dd.node >= 0) continue;   // a rigid mesh on its node: stays on it (the head)
                    var vs = g.Select(x => x.Value).Where(k => { int tn = mTop[g.Key][k]; return tn >= 0 && tn < nodes.Length && inHead[tn] && chainRoot[tn] < 0 && (HairSwingJoints == null || !HairSwingJoints.Contains(nodes[tn])); }).ToArray();
                    if (vs.Length == 0) continue;
                    List<int[]> l; if (!sdKeep.TryGetValue(g.Key, out l)) sdKeep[g.Key] = l = new List<int[]>(); l.Add(vs); nKept += vs.Length;
                }
                SdLog("[ARCHD] member " + slotN + " setdown " + line + string.Format(ic, ": kept at the arcade place (hair differs: {0} {1:F1} mm off the arcade contact; {2} vertices to the nearest SIFAS hair bones)", ok ? "the best fit stays" : "it lies", 1000f * u * (ok ? m1 : m0), nKept) + start);
                continue;
            }
            if (!ok) { SdLog("[ARCHD] member " + slotN + " setdown " + line + ": kept (no gain or out of limits)" + start); continue; }
            var Mh = Matrix4x4.Translate(cc + tr) * Matrix4x4.TRS(Vector3.zero, rot, Vector3.one * sc) * Matrix4x4.Translate(-cc) * Hpre;
            var Mh2 = Matrix4x4.Translate(cc + tr) * Matrix4x4.Rotate(rot) * Matrix4x4.Translate(-cc) * Hpre;
            var Mr = Qi * Mh * Q; var Mr2 = Qi * Mh2 * Q;
            var roots = cRoots[cid - 1];   // audit 12-03: registered for every cluster above
            foreach (int ro in roots) if (rootUse[ro].Count == 1) movedRoots.Add(ro);   // this accepted cluster moves them
            var cvv = cv; var ln = line; var st0 = start;
            plans.Add(() =>
            {
                var moveRoots = roots.Where(ro => rootUse[ro].Count == 1).ToList(); var shared = roots.Where(ro => rootUse[ro].Count > 1).ToList();
                int nvMoved = 0, nvPart = 0, nvUnder = 0;
                foreach (var x in cvv)
                {
                    int di = x.Key, k = x.Value, tn = mTop[di][k];
                    if (tn >= 0 && tn < nodes.Length && chainRoot[tn] >= 0) continue;   // rides an outfit chain: its root moves
                    if (!cloned[di]) { var nd = ds[di].WithTri(ds[di].tri); nd.v = (Vector3[])nd.v.Clone(); if (nd.n != null) nd.n = (Vector3[])nd.n.Clone(); ds[di] = nd; cloned[di] = true; }   // never the parsed (cached) arrays
                    var dd = ds[di]; float wu; float wh = SdHeadMove(dd, k, inHead, underMoved, Mr, w2r, out wu);
                    if (wu > 0f) nvUnder++;
                    if (wh <= 0f) continue;
                    if (olds != null && olds[di] != null)
                    {   // audit 12-03: -archdmeshcheck's old-way mesh gets the same set-down (before: it stayed at the arcade place, a false alarm)
                        if (!oCloned[di]) { var od = olds[di].WithTri(olds[di].tri); od.v = (Vector3[])od.v.Clone(); if (od.n != null) od.n = (Vector3[])od.n.Clone(); olds[di] = od; oCloned[di] = true; }
                        SdHeadMove(olds[di], k, inHead, underMoved, Mr, w2r, out wu);
                    }
                    nvMoved++; if (wh < 1f) nvPart++;
                }
                foreach (int ro in moveRoots)
                {   // audit 12-03 (lead): after every cluster's vertex move, so no vertex's skin frame (Am) reads a moved root
                    int r1 = ro;
                    rootMoves.Add(() => { var t = nodes[r1]; var W = r2w * (Mr2 * (w2r * t.localToWorldMatrix)); Vector3 wp = W.GetColumn(3); var wr = W.rotation; t.SetPositionAndRotation(wp, wr);
                        if (sdOut != null) { sdOut.ni.Add(r1); sdOut.np.Add(wp); sdOut.nr.Add(wr); } });   // user 12-09 audit: the cache replays this call
                }
                SdLog("[ARCHD] member " + slotN + " setdown " + ln + ": moved (" + nvMoved + " vertices" + (nvPart > 0 ? ", " + nvPart + " partly (head weight < 1)" : "") + (nvUnder > 0 ? ", " + nvUnder + " with weight under moved chain roots (not moved by it)" : "") + (moveRoots.Count > 0 ? ", chain roots " + string.Join(" ", moveRoots.Select(ro => nodes[ro].name).ToArray()) : "") + (shared.Count > 0 ? ", shared chain roots left: " + string.Join(" ", shared.Select(ro => nodes[ro].name).ToArray()) : "") + ")" + st0);
            });
        }
        // audit 12-03 (lead): nodes at or under a moved chain root follow it; a vertex's weight on them gets no vertex move of its
        // own (before: a node in no strand under a moved root, e.g. a rigid piece on the root, got its vertex move and the root's)
        foreach (int ro in movedRoots) for (int i = 0; i < nodes.Length; i++) if (nodes[i] == nodes[ro] || nodes[i].IsChildOf(nodes[ro])) underMoved[i] = true;
        foreach (var a in plans) a();
        foreach (var a in rootMoves) a();
        if (sdOut != null) for (int di = 0; di < ds.Length; di++) if (cloned[di]) { sdOut.mi.Add(di); sdOut.mv.Add(ds[di].v); sdOut.mn.Add(ds[di].n); }   // user 12-09 audit: the cache keeps these arrays
    }
    // audit 12-03: one set-down vertex: its bind-space position moved by the head-frame move Mr (outfit root space), weighted
    // by the share of its skin weight on nodes under the arcade head (a rigid mesh: its node). A piece with up to half its
    // vertices on Neck / Spine used to move every vertex by the full head move, the neck-weighted ones too (they follow the
    // neck, not the head, so the move tore them off the body). Returns the head weight (0: not moved).
    // underMoved (audit 12-03, lead): nodes at or under a chain root that moves; they carry their vertices with the root, so the
    // weight on them is left out of the vertex move (wu: that share of the vertex's weight)
    float SdHeadMove(MeshData dd, int k, bool[] inHead, bool[] underMoved, Matrix4x4 Mr, Matrix4x4 w2r, out float wu)
    {
        Matrix4x4 Am; float wh; wu = 0f;
        if (dd.node >= 0)
        {
            if (dd.node >= nodes.Length || !inHead[dd.node]) return 0f;
            if (underMoved[dd.node]) { wu = 1f; return 0f; }
            Am = w2r * nodes[dd.node].localToWorldMatrix; wh = 1f;
        }
        else
        {
            var bwk = dd.bw[k]; Am = new Matrix4x4(); float ws = 0f, hs = 0f, us = 0f;
            int[] ix = { bwk.boneIndex0, bwk.boneIndex1, bwk.boneIndex2, bwk.boneIndex3 }; float[] wx = { bwk.weight0, bwk.weight1, bwk.weight2, bwk.weight3 };
            for (int j = 0; j < 4; j++) if (wx[j] > 0f)
            {
                int bn = dd.bones[ix[j]]; bool nd = bn >= 0 && bn < nodes.Length;
                var Jm = nd ? w2r * nodes[bn].localToWorldMatrix * dd.bp[ix[j]] : dd.bp[ix[j]]; for (int e = 0; e < 16; e++) Am[e] += wx[j] * Jm[e]; ws += wx[j];
                if (nd && underMoved[bn]) us += wx[j]; else if (nd && inHead[bn]) hs += wx[j];
            }
            if (ws <= 0f) return 0f; for (int e = 0; e < 16; e++) Am[e] /= ws;
            wh = hs / ws; wu = us / ws;
        }
        if (wh <= 0f) return 0f;
        var Ai = Am.inverse; var q = Am.MultiplyPoint3x4(dd.v[k]);
        var qm = Mr.MultiplyPoint3x4(q);
        dd.v[k] = Ai.MultiplyPoint3x4(wh >= 1f ? qm : Vector3.LerpUnclamped(q, qm, wh));
        if (dd.n != null) { var n = Am.MultiplyVector(dd.n[k]); dd.n[k] = Ai.MultiplyVector(wh >= 1f ? Mr.MultiplyVector(n) : Vector3.LerpUnclamped(n, Mr.MultiplyVector(n), wh)).normalized; }
        return wh;
    }
    // -archdhairdump (test aid): the rest geometry around the hair-borne pieces into <-shotdir>/hairdump_<slot>.txt, in the SIFAS
    // head frame (head-frame units, U = metres per unit) as HairBorneAttach sees it: the arcade nodes (N, with the hair-joint flag),
    // every built arcade mesh (M: vertices with their 4 node weights, triangles), the SIFAS renderers of the member outside the
    // outfit and the hidden body group (S: hair through its head bind as MakeSifHair, the rest baked as they stand, bone names)
    static readonly bool HairDump = ArcDance.Arg("-archdhairdump") != null;
    void DumpHairGeo(MeshData[] ds, bool[] move, SkinnedMeshRenderer body)
    {
        var ic = System.Globalization.CultureInfo.InvariantCulture;
        var dir = Path.GetFullPath(ArcDance.Arg("-shotdir") ?? "shots"); Directory.CreateDirectory(dir);
        float outfitScale = OutfitScale() / Mathf.Max(1e-6f, slot.lossyScale.y);
        var Q = HeadQ(outfitScale); var w2r = root.worldToLocalMatrix; var h2w = sifHead.worldToLocalMatrix;
        var sb = new System.Text.StringBuilder();
        System.Func<float, string> F = x => x.ToString("G6", ic);
        System.Action<Vector3> V = p => sb.Append(F(p.x)).Append(' ').Append(F(p.y)).Append(' ').Append(F(p.z));
        sb.Append("I ").Append(slotN).Append(' ').Append(memberId).Append(' ').Append(root.name).Append(' ').Append(headArc ? 1 : 0).Append('\n');
        sb.Append("U ").Append(F(Mathf.Max(1e-6f, sifHead.lossyScale.x))).Append('\n');
        var nidx = new Dictionary<Transform, int>(); for (int i = 0; i < nodes.Length; i++) nidx[nodes[i]] = i;
        for (int i = 0; i < nodes.Length; i++)
        {
            int par; if (nodes[i].parent == null || !nidx.TryGetValue(nodes[i].parent, out par)) par = -1;
            sb.Append("N ").Append(i).Append(' ').Append(nodes[i].name).Append(' ').Append(par).Append(' ').Append(move != null && i < move.Length && move[i] ? 1 : 0).Append(' ');
            V(Q.MultiplyPoint3x4(w2r.MultiplyPoint3x4(nodes[i].position))); sb.Append('\n');
        }
        for (int i = 0; i < ds.Length; i++)
        {
            var d = ds[i]; if ((d.skip && d.part != 1) || d.v == null || d.tri == null) continue;   // the skipped arcade head part (its hair, face) too: part 1 lines (night G)
            sb.Append("M ").Append(i).Append(' ').Append(d.name).Append(' ').Append(d.part).Append(' ').Append(d.node).Append(' ').Append(d.nv).Append(' ').Append(d.tri.Length / 3).Append('\n');
            Matrix4x4[] Jm = null; Matrix4x4 M0 = Matrix4x4.identity;
            if (d.node < 0) { Jm = new Matrix4x4[d.bones.Length]; for (int b = 0; b < Jm.Length; b++) Jm[b] = d.bones[b] >= 0 && d.bones[b] < nodes.Length ? w2r * nodes[d.bones[b]].localToWorldMatrix * d.bp[b] : d.bp[b]; }
            else M0 = w2r * nodes[d.node].localToWorldMatrix;
            for (int k = 0; k < d.nv; k++)
            {
                Vector3 q = Vector3.zero, qn = Vector3.zero; int[] bi = { -1, -1, -1, -1 }; float[] bwt = { 1f, 0f, 0f, 0f };
                if (Jm != null)
                {
                    var x = d.bw[k]; int[] ix = { x.boneIndex0, x.boneIndex1, x.boneIndex2, x.boneIndex3 }; float[] wx = { x.weight0, x.weight1, x.weight2, x.weight3 };
                    float ws = 0f;
                    for (int j = 0; j < 4; j++) if (wx[j] > 0f) { q += wx[j] * Jm[ix[j]].MultiplyPoint3x4(d.v[k]); qn += wx[j] * Jm[ix[j]].MultiplyVector(d.n != null ? d.n[k] : Vector3.zero); ws += wx[j]; bi[j] = d.bones[ix[j]]; bwt[j] = wx[j]; }
                    if (ws > 0f) q /= ws;
                }
                else { q = M0.MultiplyPoint3x4(d.v[k]); qn = M0.MultiplyVector(d.n != null ? d.n[k] : Vector3.zero); bi[0] = d.node; }
                V(Q.MultiplyPoint3x4(q)); sb.Append(' '); V(Q.MultiplyVector(qn).normalized);
                for (int j = 0; j < 4; j++) sb.Append(' ').Append(bi[j]).Append(' ').Append(F(bwt[j]));
                sb.Append('\n');
            }
            for (int k = 0; k + 2 < d.tri.Length; k += 3) sb.Append(d.tri[k]).Append(' ').Append(d.tri[k + 1]).Append(' ').Append(d.tri[k + 2]).Append('\n');
        }
        var grp = body.transform.parent != null && body.transform.parent.name == "mesh_body" ? body.transform.parent : null;
        foreach (var r in slot.GetComponentsInChildren<Renderer>(true))
        {
            if (r.transform.IsChildOf(root) || (grp != null && r.transform.IsChildOf(grp)) || r == body) continue;
            var smr = r as SkinnedMeshRenderer; Mesh m = smr != null ? smr.sharedMesh : r.GetComponent<MeshFilter>() != null ? r.GetComponent<MeshFilter>().sharedMesh : null;
            if (m == null || !m.isReadable) continue;
            Vector3[] v, n; BoneWeight[] w = null; string[] bn = null; string mode;
            var bones = smr != null ? smr.bones : null;
            int hi = bones != null ? System.Array.IndexOf(bones, sifHead) : -1;
            bool hair = bones != null && bones.Any(b => b != null && b != sifHead && b.IsChildOf(sifHead) && b.name.IndexOf("Hair", System.StringComparison.Ordinal) >= 0);
            if (hair && hi >= 0 && m.bindposes.Length == bones.Length)
            {
                var G = m.bindposes[hi]; v = m.vertices.Select(p => G.MultiplyPoint3x4(p)).ToArray(); n = m.normals.Select(p => G.MultiplyVector(p).normalized).ToArray(); mode = "bind";
            }
            else
            {
                Matrix4x4 L;
                if (smr != null) { var bm = new Mesh(); smr.BakeMesh(bm, true); v = bm.vertices; n = bm.normals; Destroy(bm); L = h2w * BakedToWorld(r); mode = "baked"; }
                else { v = m.vertices; n = m.normals; L = h2w * r.transform.localToWorldMatrix; mode = "rigid"; }
                v = v.Select(p => L.MultiplyPoint3x4(p)).ToArray(); n = n.Length == v.Length ? n.Select(p => L.MultiplyVector(p).normalized).ToArray() : new Vector3[v.Length];
            }
            if (smr != null && bones != null) { w = m.boneWeights; bn = bones.Select(b => b != null ? b.name : "-").ToArray(); }
            var t = m.triangles;
            sb.Append("S ").Append(r.name).Append(' ').Append(mode).Append(' ').Append(r.enabled && r.gameObject.activeInHierarchy ? 1 : 0).Append(' ').Append(hair ? 1 : 0).Append(' ').Append(v.Length).Append(' ').Append(t.Length / 3).Append(' ').Append(bn != null ? bn.Length : 0).Append('\n');
            if (bn != null) sb.Append("B ").Append(string.Join(" ", bn)).Append('\n');
            for (int k = 0; k < v.Length; k++)
            {
                V(v[k]); sb.Append(' '); V(k < n.Length ? n[k] : Vector3.zero);
                if (w != null && k < w.Length) { var x = w[k]; sb.Append(' ').Append(x.boneIndex0).Append(' ').Append(F(x.weight0)).Append(' ').Append(x.boneIndex1).Append(' ').Append(F(x.weight1)).Append(' ').Append(x.boneIndex2).Append(' ').Append(F(x.weight2)).Append(' ').Append(x.boneIndex3).Append(' ').Append(F(x.weight3)); }
                sb.Append('\n');
            }
            for (int k = 0; k + 2 < t.Length; k += 3) sb.Append(t[k]).Append(' ').Append(t[k + 1]).Append(' ').Append(t[k + 2]).Append('\n');
        }
        var path = Path.Combine(dir, "hairdump_" + slotN + ".txt");
        File.WriteAllText(path, sb.ToString());
        Debug.Log("[ARCHD] member " + slotN + " -archdhairdump -> " + path);
    }
    // the nodes a skipped head mesh's vertices carry weight on, from its bone list and its 4 indices + 4 weights per vertex
    static int[] UsedNodes(int[] bones, int[] ji, float[] wi)
    {
        var s = new HashSet<int>();
        for (int k = 0; k < ji.Length; k++) if (wi[k] > 0f && ji[k] >= 0 && ji[k] < bones.Length) s.Add(bones[ji[k]]);
        return s.ToArray();
    }
    static BoneWeight[] Weights(int[] ji, float[] wi, int nv)
    {
        var bw = new BoneWeight[nv];
        for (int k = 0; k < nv; k++)
            bw[k] = new BoneWeight { boneIndex0 = ji[k * 4], boneIndex1 = ji[k * 4 + 1], boneIndex2 = ji[k * 4 + 2], boneIndex3 = ji[k * 4 + 3],
                                     weight0 = wi[k * 4], weight1 = wi[k * 4 + 1], weight2 = wi[k * 4 + 2], weight3 = wi[k * 4 + 3] };
        return bw;
    }
    class ArchMeshes { public int ver; public bool hd; public long start, end; public MeshData[] m; }
    static readonly bool MeshMain = ArcDance.Arg("-archdmeshload") == "main";
    static readonly bool MeshCheck = ArcDance.Arg("-archdmeshcheck") != null;
    long msMeshWait;

    // ---- outfit file jobs, worker threads (LOAD_SURVEY "Merge round, agent G") ----
    // One per .arch and head choice: the file read once, the decodes of the textures its built meshes show started (one task
    // each, DecodePng), the mesh data parsed (ParseMeshes); the header and dance bytes kept for Build (SplitStream), the mesh
    // bytes dropped. Started by PrefetchOutfits after the lineup, by AttachOutfits (each slot that builds one takes a share,
    // users) or by Build itself (the -archd path). Workers never throw: an error comes back in err / Decoded. The dictionary
    // is used on the main thread only; ReleaseJobs cancels the workers still running and drops every job.
    class Decoded { public byte[] px, file; public int w, h; public string readErr, decodeErr; }
    class ArchLoad
    {
        public string err; public ArchMeshes am; public byte[] head, tail; public long tailAt, len;
        public readonly Dictionary<string, System.Threading.Tasks.Task<Decoded>> tex = new Dictionary<string, System.Threading.Tasks.Task<Decoded>>();
    }
    class ArchJob { public System.Threading.Tasks.Task<ArchLoad> task; public int users; }
    static readonly Dictionary<string, ArchJob> archJobs = new Dictionary<string, ArchJob>();
    static System.Threading.CancellationTokenSource jobCts = new System.Threading.CancellationTokenSource();
    static string JobKey(string file, bool hdV2) { return file + (hdV2 ? "|arcade head" : "|SIFAS head"); }
    // hdV2: the head part is built for a v2+ file (HeadArc(2, ...)); a v1 file has no head part
    static ArchJob StartArch(string file, bool hdV2)
    {
        if (MeshMain && TexUnity) return null;   // nothing for a worker (A/B: everything on the main thread)
        ArchJob j; var key = JobKey(file, hdV2);
        if (archJobs.TryGetValue(key, out j)) return j;
        bool parse = !MeshMain, decode = !TexUnity; var ct = jobCts.Token;
        archJobs[key] = j = new ArchJob { task = System.Threading.Tasks.Task.Run(() => LoadArch(file, hdV2, parse, decode, ct)) };
        return j;
    }
    static ArchLoad LoadArch(string file, bool hdV2, bool parse, bool decode, System.Threading.CancellationToken ct)
    {
        var res = new ArchLoad();
        try
        {
            ct.ThrowIfCancellationRequested();
            var b = PackedFile.ReadAllBytes(file); res.len = b.Length;
            if (decode)
            {
                var dir = Path.GetDirectoryName(file);
                foreach (var n in UsedTextures(b, hdV2)) { var p = TexFile(dir, n); if (!res.tex.ContainsKey(p)) res.tex[p] = StartDecode(p, ct); }
            }
            ct.ThrowIfCancellationRequested();
            if (parse)
            {
                var am = ParseMeshes(b, hdV2);
                res.head = new byte[am.start]; System.Buffer.BlockCopy(b, 0, res.head, 0, res.head.Length);
                res.tailAt = am.end; res.tail = new byte[b.Length - am.end]; System.Buffer.BlockCopy(b, (int)am.end, res.tail, 0, res.tail.Length);
                res.am = am;
            }
        }
        catch (System.OperationCanceledException) { res.err = "cancelled"; }
        catch (System.Exception e) { res.err = e.GetType().Name + ": " + e.Message; }
        return res;
    }
    // Build's share of a job (started here when nobody started it): waits for it; the job goes when every slot that asked for
    // it has taken it. null: no job (-archdmeshload main with -archdtexload unity).
    static ArchLoad TakeArch(string file, bool hdV2)
    {
        var j = StartArch(file, hdV2); if (j == null) return null;
        var r = j.task.Result;   // never faults (LoadArch catches)
        if (--j.users <= 0) archJobs.Remove(JobKey(file, hdV2));
        return r;
    }
    static void ReleaseJobs()
    {
        jobCts.Cancel(); jobCts = new System.Threading.CancellationTokenSource();   // the old token stays valid for the workers that hold it
        archJobs.Clear(); prefetched = 0;
        ArcSwing.ReleaseJobs();
    }
    // The header and the dance of a .arch from the bytes the job kept: reading inside the mesh section (only ReadMesh would)
    // throws. Build reads it with a BinaryReader exactly as it read the file.
    class SplitStream : Stream
    {
        readonly byte[] head, tail; readonly long tailAt, len; long pos;
        public SplitStream(ArchLoad l) { head = l.head; tail = l.tail; tailAt = l.tailAt; len = l.len; }
        public override int Read(byte[] buf, int off, int count)
        {
            if (count <= 0) return 0;
            if (pos < head.Length) { int n = (int)System.Math.Min(count, head.Length - pos); System.Buffer.BlockCopy(head, (int)pos, buf, off, n); pos += n; return n; }
            if (pos < tailAt) throw new IOException("read inside the parsed mesh section");
            if (pos >= len) return 0;
            int m = (int)System.Math.Min(count, len - pos); System.Buffer.BlockCopy(tail, (int)(pos - tailAt), buf, off, m); pos += m; return m;
        }
        public override long Seek(long offset, SeekOrigin origin) { pos = origin == SeekOrigin.Begin ? offset : origin == SeekOrigin.Current ? pos + offset : len + offset; return pos; }
        public override bool CanRead { get { return true; } }
        public override bool CanSeek { get { return true; } }
        public override bool CanWrite { get { return false; } }
        public override long Length { get { return len; } }
        public override long Position { get { return pos; } set { pos = value; } }
        public override void Flush() { }
        public override void SetLength(long value) { throw new System.NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count) { throw new System.NotSupportedException(); }
    }

    // The mesh section of a .arch, the same fields in the same order as ReadMesh. Thread-safe (no Unity calls; Vector3 / Matrix4x4
    // / BoneWeight are plain structs). Arrays are copied as raw little-endian bytes, the same values BinaryReader returns.
    static ArchMeshes ParseMeshes(byte[] b, bool hdV2)
    {
        int ver; var c = ArchStart(b, out ver);
        var res = new ArchMeshes { ver = ver };
        res.hd = res.ver >= 2 && hdV2;
        int nn = c.Count(); for (int i = 0; i < nn; i++) { c.Str(); c.Skip(4 + 40); }   // nodes: name, parent, position, rotation, scale
        int nt = c.Count(); for (int i = 0; i < nt; i++) c.Str();                        // texture names
        int nm = c.Count();
        res.start = c.o; res.m = new MeshData[nm];
        for (int i = 0; i < nm; i++)
        {
            var d = res.m[i] = new MeshData { name = c.Str() };
            d.col = c.I32(); c.I32(); d.node = c.I32(); d.nv = c.Count(); int ni = c.Count();
            d.part = res.ver >= 2 ? c.I32() : 0;
            int nv = d.nv;
            if (d.part == 1 && !res.hd && HeadExtra(d.name)) { d.part = 0; d.headX = true; }   // built as an outfit mesh (HeadExtra)
            if (d.part == 1 && !res.hd)
            {
                // not built; its rest shape (positions, triangles, skin) is kept for the hair-borne pieces' arcade contact (HairCtx)
                d.skip = true; d.v = c.Arr<Vector3>(nv, 12); c.Skip((long)nv * 20); d.tri = c.Arr<int>(ni, 4);
                int nsk = res.ver >= 2 ? c.Count() : 0;
                for (int k = 0; k < nsk; k++) { c.Str(); c.Skip((long)nv * 24); }
                if (d.node < 0)
                {   // the skin is kept as the nodes it uses (HairJoints)
                    int nb = c.Count(); var bi = c.Arr<int>(nb, 4);
                    d.bones = bi; d.bp = new Matrix4x4[nb];
                    for (int k = 0; k < nb; k++) { var m = new Matrix4x4(); for (int e = 0; e < 16; e++) m[e / 4, e % 4] = c.F32(); d.bp[k] = m; }
                    var ji = c.Arr<int>((long)nv * 4, 4); var wi = c.Arr<float>((long)nv * 4, 4);
                    d.used = UsedNodes(bi, ji, wi); d.bw = Weights(ji, wi, nv);
                }
                else d.used = new[] { d.node };
                continue;
            }
            d.v = c.Arr<Vector3>(nv, 12); d.n = c.Arr<Vector3>(nv, 12);
            d.uv = c.Arr<Vector2>(nv, 8); d.tri = c.Arr<int>(ni, 4);
            d.nsh = res.ver >= 2 ? c.Count() : 0;
            d.shName = new string[d.nsh]; d.dv = new Vector3[d.nsh][]; d.dn = new Vector3[d.nsh][];
            for (int k = 0; k < d.nsh; k++) { d.shName[k] = c.Str(); d.dv[k] = c.Arr<Vector3>(nv, 12); d.dn[k] = c.Arr<Vector3>(nv, 12); }
            if (d.node < 0)
            {
                int nb = c.Count();
                d.bones = c.Arr<int>(nb, 4);
                d.bp = new Matrix4x4[nb];
                for (int k = 0; k < nb; k++) { var m = new Matrix4x4(); for (int e = 0; e < 16; e++) m[e / 4, e % 4] = c.F32(); d.bp[k] = m; }
                var ji = c.Arr<int>((long)nv * 4, 4); var wi = c.Arr<float>((long)nv * 4, 4);
                d.bw = new BoneWeight[nv];
                for (int k = 0; k < nv; k++)
                    d.bw[k] = new BoneWeight { boneIndex0 = ji[k * 4], boneIndex1 = ji[k * 4 + 1], boneIndex2 = ji[k * 4 + 2], boneIndex3 = ji[k * 4 + 3],
                                               weight0 = wi[k * 4], weight1 = wi[k * 4 + 1], weight2 = wi[k * 4 + 2], weight3 = wi[k * 4 + 3] };
            }
        }
        res.end = c.o;
        return res;
    }
    // One mesh of the .arch read value by value at r, as Build did before the worker-thread parse (A/B and -archdmeshcheck).
    static MeshData ReadMesh(BinaryReader r, int ver, bool headArc)
    {
        var d = new MeshData { name = S(r) };
        d.col = r.ReadInt32(); r.ReadInt32(); d.node = r.ReadInt32(); d.nv = Cnt(r); int ni = Cnt(r);
        d.part = ver >= 2 ? r.ReadInt32() : 0;
        int nv = d.nv, node = d.node;
        if (d.part == 1 && !headArc && HeadExtra(d.name)) { d.part = 0; d.headX = true; }   // as ParseMeshes
        if (d.part == 1 && !headArc)
        {
            // head part in the SIFAS-head mix: nothing is built, its bytes are stepped over (vertices, normals, uv, triangles,
            // morph targets, then skin: bone list, bind poses, 4 indices + 4 weights per vertex)
            // (positions, triangles and skin kept as ParseMeshes keeps them)
            d.skip = true;
            var bs = r.BaseStream; d.v = V3(r, nv); bs.Seek((long)nv * 20, SeekOrigin.Current);
            d.tri = new int[ni]; for (int k = 0; k < ni; k++) d.tri[k] = r.ReadInt32();
            int nsk = ver >= 2 ? Cnt(r) : 0;
            for (int k = 0; k < nsk; k++) { S(r); bs.Seek((long)nv * 24, SeekOrigin.Current); }
            if (node < 0)
            {   // the skin is kept as the nodes it uses (HairJoints)
                int nb = Cnt(r); var bi = new int[nb]; for (int k = 0; k < nb; k++) bi[k] = r.ReadInt32();
                d.bones = bi; d.bp = new Matrix4x4[nb];
                for (int k = 0; k < nb; k++) { var m = new Matrix4x4(); for (int e = 0; e < 16; e++) m[e / 4, e % 4] = r.ReadSingle(); d.bp[k] = m; }
                var ji = new int[nv * 4]; for (int k = 0; k < nv * 4; k++) ji[k] = r.ReadInt32();
                var wi = new float[nv * 4]; for (int k = 0; k < nv * 4; k++) wi[k] = r.ReadSingle();
                d.used = UsedNodes(bi, ji, wi); d.bw = Weights(ji, wi, nv);
            }
            else d.used = new[] { node };
            return d;
        }
        d.v = V3(r, nv); d.n = V3(r, nv);
        d.uv = new Vector2[nv]; for (int k = 0; k < nv; k++) d.uv[k] = new Vector2(r.ReadSingle(), r.ReadSingle());
        d.tri = new int[ni]; for (int k = 0; k < ni; k++) d.tri[k] = r.ReadInt32();
        d.nsh = ver >= 2 ? Cnt(r) : 0;
        d.shName = new string[d.nsh]; d.dv = new Vector3[d.nsh][]; d.dn = new Vector3[d.nsh][];
        for (int k = 0; k < d.nsh; k++) { d.shName[k] = S(r); d.dv[k] = V3(r, nv); d.dn[k] = V3(r, nv); }
        if (node < 0)
        {
            int nb = Cnt(r);
            d.bones = new int[nb]; for (int k = 0; k < nb; k++) d.bones[k] = r.ReadInt32();
            d.bp = new Matrix4x4[nb];
            for (int k = 0; k < nb; k++) { var m = new Matrix4x4(); for (int e = 0; e < 16; e++) m[e / 4, e % 4] = r.ReadSingle(); d.bp[k] = m; }
            d.bw = new BoneWeight[nv];
            var ji = new int[nv * 4]; for (int k = 0; k < nv * 4; k++) ji[k] = r.ReadInt32();
            var wi = new float[nv * 4]; for (int k = 0; k < nv * 4; k++) wi[k] = r.ReadSingle();
            for (int k = 0; k < nv; k++)
                d.bw[k] = new BoneWeight { boneIndex0 = ji[k * 4], boneIndex1 = ji[k * 4 + 1], boneIndex2 = ji[k * 4 + 2], boneIndex3 = ji[k * 4 + 3],
                                           weight0 = wi[k * 4], weight1 = wi[k * 4 + 1], weight2 = wi[k * 4 + 2], weight3 = wi[k * 4 + 3] };
        }
        return d;
    }
    // The Mesh of one .arch mesh: a4 the arcade outline colours (TEXCOORD3) or null, vc the vertex colour or null. old: the
    // setters Build used before (mesh.vertices = ..., SetUVs from a List), for -archdmeshcheck.
    static Mesh MakeMesh(MeshData d, Vector4[] a4, Color? vc, bool old)
    {
        var mesh = new Mesh { name = d.name };
        int nv = d.nv;
        if (old)
        {
            mesh.vertices = d.v; mesh.normals = d.n; mesh.uv = d.uv; mesh.triangles = d.tri;
            if (a4 != null) mesh.SetUVs(3, new List<Vector4>(a4));
            if (vc.HasValue) { var cols = new Color[nv]; for (int k = 0; k < nv; k++) cols[k] = vc.Value; mesh.colors = cols; }
        }
        else
        {
            mesh.SetVertices(d.v); mesh.SetNormals(d.n); mesh.SetUVs(0, d.uv);
            mesh.SetIndices(d.tri, MeshTopology.Triangles, 0, false);   // bounds once, below
            if (a4 != null) mesh.SetUVs(3, a4);
            if (vc.HasValue) { var cols = new Color[nv]; var c = vc.Value; for (int k = 0; k < nv; k++) cols[k] = c; mesh.SetColors(cols); }
        }
        for (int k = 0; k < d.nsh; k++) mesh.AddBlendShapeFrame(d.shName[k], 100f, d.dv[k], d.dn[k], null);
        if (d.node < 0 && Use8(d))
        {   // the full arcade skin (ReadSkin8): bones then the extra ones, weights largest first per vertex
            var bp = new Matrix4x4[d.bp.Length + d.w8Bp.Length]; d.bp.CopyTo(bp, 0); d.w8Bp.CopyTo(bp, d.bp.Length);
            mesh.bindposes = bp;
            using (var c = new Unity.Collections.NativeArray<byte>(d.w8Cnt, Unity.Collections.Allocator.Temp))
            using (var w = new Unity.Collections.NativeArray<BoneWeight1>(d.w8W, Unity.Collections.Allocator.Temp))
                mesh.SetBoneWeights(c, w);
        }
        else if (d.node < 0) { mesh.boneWeights = d.bw; mesh.bindposes = d.bp; }
        mesh.RecalculateBounds();
        return mesh;
    }
    // null when the two meshes hold the same data bit for bit, else the first field that differs
    static string MeshDiff(Mesh a, Mesh b)
    {
        if (a.vertexCount != b.vertexCount) return "vertex count";
        if (a.subMeshCount != b.subMeshCount || a.indexFormat != b.indexFormat || a.GetTopology(0) != b.GetTopology(0)) return "submeshes / index format";
        if (!Same(a.vertices, b.vertices)) return "vertices";
        if (!Same(a.normals, b.normals)) return "normals";
        if (!Same(a.tangents, b.tangents)) return "tangents";
        for (int ch = 0; ch < 8; ch++)
        {
            if (a.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.TexCoord0 + ch) != b.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.TexCoord0 + ch)) return "uv" + ch + " present";
            var ua = new List<Vector4>(); var ub = new List<Vector4>(); a.GetUVs(ch, ua); b.GetUVs(ch, ub);
            if (!Same(ua.ToArray(), ub.ToArray())) return "uv" + ch;
        }
        if (!Same(a.colors, b.colors)) return "colours";
        if (!Same(a.triangles, b.triangles)) return "triangles";
        if (!Same(a.boneWeights, b.boneWeights)) return "bone weights";
        if (!Same(a.bindposes, b.bindposes)) return "bind poses";
        var ba = a.bounds; var bb = b.bounds;
        if (!Same(new[] { ba.center, ba.extents }, new[] { bb.center, bb.extents })) return "bounds";
        if (a.blendShapeCount != b.blendShapeCount) return "morph count";
        var dva = new Vector3[a.vertexCount]; var dna = new Vector3[a.vertexCount]; var dta = new Vector3[a.vertexCount];
        var dvb = new Vector3[a.vertexCount]; var dnb = new Vector3[a.vertexCount]; var dtb = new Vector3[a.vertexCount];
        for (int s = 0; s < a.blendShapeCount; s++)
        {
            if (a.GetBlendShapeName(s) != b.GetBlendShapeName(s) || a.GetBlendShapeFrameCount(s) != b.GetBlendShapeFrameCount(s)) return "morph " + s + " name / frames";
            for (int f = 0; f < a.GetBlendShapeFrameCount(s); f++)
            {
                if (a.GetBlendShapeFrameWeight(s, f) != b.GetBlendShapeFrameWeight(s, f)) return "morph " + s + " weight";
                a.GetBlendShapeFrameVertices(s, f, dva, dna, dta); b.GetBlendShapeFrameVertices(s, f, dvb, dnb, dtb);
                if (!Same(dva, dvb) || !Same(dna, dnb) || !Same(dta, dtb)) return "morph " + s + " deltas";
            }
        }
        return null;
    }
    static bool Same<T>(T[] a, T[] b) where T : struct
    {
        if (a.Length != b.Length) return false;
        return System.MemoryExtensions.SequenceEqual(System.Runtime.InteropServices.MemoryMarshal.AsBytes(new System.ReadOnlySpan<T>(a)), System.Runtime.InteropServices.MemoryMarshal.AsBytes(new System.ReadOnlySpan<T>(b)));
    }

    // a texture file read and decoded on a worker; never throws: a read error in readErr, a decode error in decodeErr (px null,
    // the bytes kept for LoadImage)
    static System.Threading.Tasks.Task<Decoded> StartDecode(string f, System.Threading.CancellationToken ct)
    {
        return System.Threading.Tasks.Task.Run(() =>
        {
            var d = new Decoded();
            if (ct.IsCancellationRequested) { d.readErr = "cancelled"; return d; }
            try { d.file = File.ReadAllBytes(f); } catch (System.Exception e) { d.readErr = e.GetType().Name + ": " + e.Message; return d; }
            try { d.px = DecodePng(d.file, out d.w, out d.h); } catch (System.Exception e) { d.decodeErr = e.GetType().Name + ": " + e.Message; }
            if (d.px != null) d.file = null;   // kept only for the LoadImage fallback
            return d;
        });
    }
    // An outfit texture: <outfit>/<name>, else ArcadeOutfits/_shared/<name> (tools/arcade/szpack.py dedupe: a texture several
    // outfits carry byte for byte is kept once there; an outfit whose copy differs keeps its own). Thread-safe.
    static string TexFile(string dir, string name)
    {
        var p = Path.Combine(dir, name);
        if (File.Exists(p)) return p;
        var up = Path.GetDirectoryName(dir); var s = up != null ? Path.Combine(Path.Combine(up, "_shared"), name) : null;
        return s != null && File.Exists(s) ? s : p;
    }
    long msTexWait;
    // false: a texture could not be read or decoded at all (logged); the outfit is not built (the caller drops it)
    bool LoadTextures(string dir, string[] names, bool[] used, Texture2D[] tex, Dictionary<string, System.Threading.Tasks.Task<Decoded>> pre)
    {
        int n = names.Length; var swTex = System.Diagnostics.Stopwatch.StartNew(); msTexWait = 0;
        var dec = new Decoded[n];
        if (!TexUnity)
        {
            var jobs = new System.Threading.Tasks.Task<Decoded>[n];
            for (int i = 0; i < n; i++)
            {
                if (!used[i]) continue;
                var p = TexFile(dir, names[i]);
                if (pre == null || !pre.TryGetValue(p, out jobs[i])) jobs[i] = StartDecode(p, System.Threading.CancellationToken.None);   // not in the job's list
            }
            msTexWait = swTex.ElapsedMilliseconds;
            for (int i = 0; i < n; i++) if (jobs[i] != null) dec[i] = jobs[i].Result;   // never faults (StartDecode catches)
            msTexWait = swTex.ElapsedMilliseconds - msTexWait;
        }
        for (int i = 0; i < n; i++)
        {
            if (!used[i]) continue;
            var d = dec[i]; var path = TexFile(dir, names[i]);
            if (d != null && d.readErr != null) { Debug.LogError("[ARCHD] member " + slotN + ": texture " + path + " not readable (" + d.readErr + "), outfit not loaded"); return false; }
            Texture2D tx;
            if (d != null && d.px != null)
            {
                tx = new Texture2D(d.w, d.h, TextureFormat.RGBA32, true) { name = names[i], wrapMode = TextureWrapMode.Repeat, anisoLevel = 4 };
                tx.SetPixelData(d.px, 0);
                tx.Apply(true, !TexCheck);
                if (TexCheck)   // test: every mip level against LoadImage's, then made non-readable as above
                {
                    var u = new Texture2D(2, 2, TextureFormat.RGBA32, true); u.LoadImage(File.ReadAllBytes(path), false);
                    int bad = u.width != tx.width || u.height != tx.height || u.mipmapCount != tx.mipmapCount ? -1 : 0, nBad = 0, maxD = 0;
                    for (int m = 0; bad == 0 && m < tx.mipmapCount; m++)
                    {
                        var a = tx.GetPixels32(m); var c = u.GetPixels32(m);
                        for (int k = 0; k < a.Length; k++)
                        {   // user 12-09 audit: all differing texels of the first differing level counted, with the largest channel step
                            int dd = System.Math.Max(System.Math.Max(System.Math.Abs(a[k].r - c[k].r), System.Math.Abs(a[k].g - c[k].g)), System.Math.Max(System.Math.Abs(a[k].b - c[k].b), System.Math.Abs(a[k].a - c[k].a)));
                            if (dd > 0) { bad = m + 1; nBad++; maxD = System.Math.Max(maxD, dd); }
                        }
                    }
                    Debug.Log("[ARCHD] texcheck " + names[i] + " " + tx.width + "x" + tx.height + " mips " + tx.mipmapCount + " format " + u.format + ": " + (bad == 0 ? "identical" : bad < 0 ? "size differs" : "differs at mip " + (bad - 1) + " (" + nBad + " texels, max step " + maxD + ")"));
                    Destroy(u); tx.Apply(false, true);
                }
            }
            else
            {
                if (!TexUnity) Debug.LogWarning("[ARCHD] " + names[i] + ": not an 8-bit RGB / RGBA PNG" + (d != null && d.decodeErr != null ? " (" + d.decodeErr + ")" : "") + ", LoadImage");
                var bytes = d != null ? d.file : null;
                if (bytes == null)
                {
                    try { bytes = File.ReadAllBytes(path); }
                    catch (System.Exception e) { Debug.LogError("[ARCHD] member " + slotN + ": texture " + path + " not readable (" + e.GetType().Name + ": " + e.Message + "), outfit not loaded"); return false; }
                }
                tx = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = names[i], wrapMode = TextureWrapMode.Repeat, anisoLevel = 4 };
                if (!tx.LoadImage(bytes, true)) { Destroy(tx); Debug.LogError("[ARCHD] member " + slotN + ": texture " + path + " is not an image Unity reads, outfit not loaded"); return false; }
            }
            tex[i] = tx; made.Add(tx);
        }
        return true;
    }

    // PNG (8-bit RGBA or RGB, not interlaced: every hd_export.py texture) -> RGBA32 rows bottom-up, as Texture2D wants them;
    // null for anything else. Thread-safe (no Unity calls).
    static byte[] DecodePng(byte[] b, out int w, out int h)
    {
        w = h = 0;
        if (b.Length < 33 || b[0] != 0x89 || b[1] != (byte)'P' || b[2] != (byte)'N' || b[3] != (byte)'G') return null;
        System.Func<int, int> U32 = o => (b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3];
        int ct = -1;
        var idat = new MemoryStream();
        for (int o = 8; o + 8 <= b.Length;)
        {
            int len = U32(o); string type = System.Text.Encoding.ASCII.GetString(b, o + 4, 4); int d = o + 8;
            if (len < 0 || (long)d + len > b.Length) return null;   // 64-bit: a corrupt length near 2^31 must not wrap (review 6D)
            if (type == "IHDR" && len < 13) return null;
            if (type == "IHDR")
            {
                w = U32(d); h = U32(d + 4); ct = b[d + 9];
                if (b[d + 8] != 8 || (ct != 6 && ct != 2) || b[d + 12] != 0) return null;
            }
            else if (type == "IDAT") idat.Write(b, d, len);
            else if (type == "IEND") break;
            o = d + len + 4;
        }
        if (ct < 0 || w <= 0 || h <= 0 || idat.Length < 2) return null;
        if ((long)w * h * 4 > int.MaxValue || ((long)w * 4 + 1) * h > int.MaxValue) return null;   // a corrupt size: no int overflow below (review 6D)
        int bpp = ct == 6 ? 4 : 3, stride = w * bpp;
        var raw = new byte[(stride + 1) * h];
        using (var z = new System.IO.Compression.DeflateStream(new MemoryStream(idat.GetBuffer(), 2, (int)idat.Length - 2), System.IO.Compression.CompressionMode.Decompress))
        {
            int got = 0, k;
            while (got < raw.Length && (k = z.Read(raw, got, raw.Length - got)) > 0) got += k;
            if (got != raw.Length) return null;
        }
        var outp = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            int ro = y * (stride + 1), c = ro + 1, pv = ro - stride;   // this row's data, the previous row's data (recon in place)
            int f = raw[ro];
            for (int x = 0; x < stride; x++)
            {
                int a = x >= bpp ? raw[c + x - bpp] : 0, up = y > 0 ? raw[pv + x] : 0, ul = y > 0 && x >= bpp ? raw[pv + x - bpp] : 0, v = raw[c + x];
                switch (f)
                {
                    case 0: break;
                    case 1: v += a; break;
                    case 2: v += up; break;
                    case 3: v += (a + up) >> 1; break;
                    case 4: { int p = a + up - ul, pa = System.Math.Abs(p - a), pb = System.Math.Abs(p - up), pc = System.Math.Abs(p - ul); v += pa <= pb && pa <= pc ? a : pb <= pc ? up : ul; break; }
                    default: return null;
                }
                raw[c + x] = (byte)v;
            }
            int dst = (h - 1 - y) * w * 4;
            if (bpp == 4) System.Buffer.BlockCopy(raw, c, outp, dst, stride);
            else for (int x = 0; x < w; x++) { outp[dst + x * 4] = raw[c + x * 3]; outp[dst + x * 4 + 1] = raw[c + x * 3 + 1]; outp[dst + x * 4 + 2] = raw[c + x * 3 + 2]; outp[dst + x * 4 + 3] = 255; }
        }
        return outp;
    }

    static Vector3[] V3(BinaryReader r, int n) { var a = new Vector3[n]; for (int k = 0; k < n; k++) a[k] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()); return a; }
    static string TPath(Transform t) { var s = t.name; for (var x = t.parent; x != null; x = x.parent) s = x.name + "/" + s; return s; }

    void HideBody(Camera c) { foreach (var h in hide) if (h != null) h.enabled = false; }
    // A member whose outfit could not be built: everything Build / InitRetarget set up for it is undone now (the arcade objects,
    // the body hiding, the late pass, the SIFAS swing bones it stopped), so she plays in her SIFAS outfit. Load time only.
    readonly List<SwingSim> skippedSims = new List<SwingSim>();
    void DropRoot() { if (root != null) { root.gameObject.SetActive(false); Destroy(root.gameObject); root = null; } }
    void Discard()
    {
        Camera.onPreCull -= HideBody; late.Remove(this); enabled = false;
        foreach (var sw in skippedSims) if (sw != null) sw.ClearSkip();
        skippedSims.Clear(); hide.Clear();
        DropRoot();
        Destroy(this);
    }
    void OnDestroy()
    {
        Camera.onPreCull -= HideBody;
        late.Remove(this);
        if (rtLeg != null) ArcDance.SetArcLegs(spH, false);   // the SIFAS legs are drawn again: Ground grounds them
        Transform[] ln; if (eyeCtrl != null && ArcEyeLook.HdNodes.TryGetValue(partId, out ln) && ln[0] == eyeCtrl[0]) ArcEyeLook.HdNodes.Remove(partId);
        RestoreSifOrnaments();   // the SIFAS hair gets its own mesh back before the copy is destroyed
        foreach (var o in made) if (o != null) Destroy(o);   // native memory / VRAM: nothing else frees them between MVs
        made.Clear();
    }

    // one-time log of what the SIFAS member renders and what its body material / mesh carry (to match the arcade meshes)
    void Diag(SkinnedMeshRenderer body)
    {
        foreach (var r in slot.GetComponentsInChildren<Renderer>(true))
        {
            if (r.transform.IsChildOf(root)) continue;
            var smr = r as SkinnedMeshRenderer;
            Debug.Log("[ARCHD] SIFAS renderer " + r.GetType().Name + " " + TPath(r.transform) + " root " + (smr != null && smr.rootBone != null ? smr.rootBone.name : "-")
                + " mats " + string.Join(",", r.sharedMaterials.Where(x => x != null).Select(x => x.name + "/" + x.shader.name).ToArray()));
        }
        var mat = body.sharedMaterial;
        if (mat != null)
            Debug.Log("[ARCHD] body material textures: " + string.Join(", ", mat.GetTexturePropertyNames().Select(n => n + "=" + (mat.GetTexture(n) != null ? mat.GetTexture(n).name : "null")).ToArray())
                + " keywords: " + string.Join(" ", mat.shaderKeywords) + " passes " + mat.passCount + " queue " + mat.renderQueue);
        var m = body.sharedMesh;
        if (m != null)
        {
            var cols = m.colors; var tan = m.tangents;
            Debug.Log(string.Format("[ARCHD] SIFAS body mesh: {0} vertices, colors {1} (mean {2}), tangents {3} (mean w {4:F2}), uv2 {5}, uv3 {6}",
                m.vertexCount, cols.Length, cols.Length > 0 ? new Color(cols.Average(c => c.r), cols.Average(c => c.g), cols.Average(c => c.b), cols.Average(c => c.a)).ToString() : "-",
                tan.Length, tan.Length > 0 ? tan.Average(t => t.w) : 0f, m.uv2.Length, m.uv3.Length));
        }
    }

    // -archdskin <t> (test aid): once at song time t, every skinned arcade mesh of this member as skinned now (linear blend of
    // its bones, as the GPU does), vertex positions in the arcade hips' space (arcade units), into <-shotdir>/skin_<slot>_<mesh>.bin
    // (int n, n x float3). Compares the outfit retarget with the arcade's own playback (-archd) of the same dance offline.
    bool skinDone;
    void SkinDump()
    {
        float at; var a = ArcDance.Arg("-archdskin");
        if (skinDone || a == null || !float.TryParse(a, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out at) || director.time < at) return;
        skinDone = true;
        var dir = Path.GetFullPath(ArcDance.Arg("-shotdir") ?? "shots"); Directory.CreateDirectory(dir);
        foreach (var r in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            var m = r.sharedMesh; if (m == null || r.bones == null || r.bones.Length == 0) continue;
            var v = m.vertices; var bw = m.boneWeights; var bp = m.bindposes;
            var mats = new Matrix4x4[r.bones.Length];
            for (int i = 0; i < mats.Length; i++) mats[i] = r.bones[i] != null ? r.bones[i].localToWorldMatrix * bp[i] : Matrix4x4.zero;
            using (var w = new BinaryWriter(File.Create(Path.Combine(dir, "skin_" + slotN + "_" + m.name + ".bin"))))
            {
                w.Write(v.Length);
                for (int k = 0; k < v.Length; k++)
                {
                    var b = bw[k];
                    var p = mats[b.boneIndex0].MultiplyPoint3x4(v[k]) * b.weight0 + mats[b.boneIndex1].MultiplyPoint3x4(v[k]) * b.weight1
                          + mats[b.boneIndex2].MultiplyPoint3x4(v[k]) * b.weight2 + mats[b.boneIndex3].MultiplyPoint3x4(v[k]) * b.weight3;
                    var h = arcHips.InverseTransformPoint(p);
                    w.Write(h.x); w.Write(h.y); w.Write(h.z);
                }
            }
        }
        Debug.Log("[ARCHDSKIN] member " + slotN + " t=" + director.time.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + " -> " + dir);
    }

    // -archdhide <regex> (TEST): 2 s into the song, every renderer of the member's slot is logged ([ARCHD] member N hidetest:
    // path | material/shader/queue ... | enabled, active) and those whose path or material line matches are turned off
    // (forceRenderingOff, which the member culling does not undo); "" or "^$" only logs. For finding what draws over a piece.
    // -archdprobet <s> (TEST): the song time of that log / probe instead of 2 s (to match an -arcswingshots time)
    static readonly float ProbeT = float.TryParse(ArcDance.Arg("-archdprobet"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var probeT0) ? probeT0 : 2f;
    static readonly string HideRx = ArcDance.Arg("-archdhide"); bool hideDone; Vector3 printSeatC; Quaternion printSeatRel = Quaternion.identity;
    void HideTest(float t)
    {
        if (HideRx == null || hideDone || t < ProbeT || slot == null) return;
        hideDone = true; var rx = new System.Text.RegularExpressions.Regex(HideRx);
        if (HideRx == "probe") { StartCoroutine(ProbeAtFrameEnd()); return; }
        // "ol:<regex>" (TEST, wdg 12-08): only the outline of the matching renderers goes: AS/Member's OUTLINE pass by its own
        // stencil test (_OutlineStencilComp = Never) and any ArcOutline material slot; the colour passes keep drawing
        bool olOnly = HideRx.StartsWith("ol:"); if (olOnly) rx = new System.Text.RegularExpressions.Regex(HideRx.Substring(3));
        foreach (var r in slot.GetComponentsInChildren<Renderer>(true))
        {
            string path = r.name; for (var x = r.transform.parent; x != null && x != slot; x = x.parent) path = x.name + "/" + path;
            string mats = string.Join(", ", r.sharedMaterials.Select(m => m == null ? "null" : m.name + "/" + (m.shader != null ? m.shader.name : "?") + "/" + m.renderQueue + (m != null && m.HasProperty("_OutlineStencilComp") ? "/olcomp " + m.GetFloat("_OutlineStencilComp") : "")).ToArray());
            bool hit = HideRx.Length > (olOnly ? 3 : 0) && (rx.IsMatch(path) || rx.IsMatch(mats));
            if (hit && olOnly)
            {
                var ms = r.materials.Where(m => m == null || m.shader == null || m.shader.name.IndexOf("ArcOutline", System.StringComparison.Ordinal) < 0).ToArray();
                foreach (var m in ms) if (m != null && m.HasProperty("_OutlineStencilComp")) m.SetFloat("_OutlineStencilComp", (float)UnityEngine.Rendering.CompareFunction.Never);
                r.materials = ms;
            }
            else if (hit) r.forceRenderingOff = true;
            Debug.Log("[ARCHD] member " + slotN + " hidetest: " + (hit ? "HIDDEN " : "") + path + " | " + mats + " | enabled " + r.enabled + " active " + r.gameObject.activeInHierarchy);
        }
    }

    // -archdhide probe (TEST): the face print's vertices against the SIFAS face as drawn (every SkinnedMeshRenderer under the
    // slot named CombineFace / Face, baked as it stands and with its blend shapes at 0): signed distance (outward from the head
    // bone) of each print vertex to the closest face point, min / median / max in mm.
    // At the end of the frame (wdg 12-08), after every later LateUpdate (FaceRig -550, SwingSim, ArcHdLate) has posed the face and
    // the print, so the dump is the pose that frame was drawn with (-arcswingshots renders at the same point).
    System.Collections.IEnumerator ProbeAtFrameEnd() { yield return new WaitForEndOfFrame(); PrintProbe(); }
    void PrintProbe()
    {
        var ic = System.Globalization.CultureInfo.InvariantCulture;
        var pr = root.GetComponentsInChildren<Renderer>(true).FirstOrDefault(r => r.name.IndexOf("face_print", System.StringComparison.OrdinalIgnoreCase) >= 0);
        if (pr == null || sifHead == null) { Debug.Log("[ARCHD] member " + slotN + " probe: no print"); return; }
        System.Func<Renderer, bool, Vector3[][]> World = (r, zero) =>
        {
            var smr = r as SkinnedMeshRenderer; Mesh m; Matrix4x4 L;
            float[] w0 = null;
            if (smr != null)
            {
                int nb = smr.sharedMesh.blendShapeCount;
                if (zero) { w0 = new float[nb]; for (int b = 0; b < nb; b++) { w0[b] = smr.GetBlendShapeWeight(b); smr.SetBlendShapeWeight(b, 0f); } }
                m = new Mesh(); smr.BakeMesh(m, true); L = BakedToWorld(r);
                if (w0 != null) for (int b = 0; b < nb; b++) smr.SetBlendShapeWeight(b, w0[b]);
            }
            else { m = r.GetComponent<MeshFilter>().sharedMesh; L = r.transform.localToWorldMatrix; }
            var v = m.vertices; var t = m.triangles; var o = new Vector3[v.Length]; for (int i = 0; i < v.Length; i++) o[i] = L.MultiplyPoint3x4(v[i]);
            if (smr != null) Destroy(m);   // the bake copy (audit 12-08)
            return new[] { o, t.Select(x => new Vector3(x, 0, 0)).ToArray() };
        };
        var PW = World(pr, false); var P = PW[0]; var hc = sifHead.position;
        {   // the print's triangle interiors too (15 barycentric samples each, as SeatFacePrint's push)
            var PT = PW[1].Select(x => (int)x.x).ToArray(); var S = new List<Vector3>();
            for (int t = 0; t + 2 < PT.Length; t += 3) for (int i = 0; i <= 4; i++) for (int j = 0; i + j <= 4; j++) { float a = i / 4f, b = j / 4f; S.Add(a * P[PT[t]] + b * P[PT[t + 1]] + (1f - a - b) * P[PT[t + 2]]); }
            P = P.Concat(S).ToArray();
        }
        {   // the print against the SIFAS head now vs at seat time (SIFAS head frame, mm), and the arcade head's turn relative to it
            var cw = Vector3.zero; foreach (var p in P) cw += p; cw /= P.Length;
            var cNow = sifHead.InverseTransformPoint(cw) * 1000f * sifHead.lossyScale.x;
            var relNow = Quaternion.Inverse(sifHead.rotation) * arcHead.rotation;
            Debug.Log(string.Format(ic, "[ARCHD] member {0} probe: print centre in the SIFAS head frame now ({1:F1}, {2:F1}, {3:F1}) mm, at seat ({4:F1}, {5:F1}, {6:F1}), moved {7:F2} mm; arcade head turned {8:F2} deg against the SIFAS head since the seat",
                slotN, cNow.x, cNow.y, cNow.z, printSeatC.x, printSeatC.y, printSeatC.z, (cNow - printSeatC).magnitude, Quaternion.Angle(relNow, printSeatRel)));
        }
        foreach (var fr in slot.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (fr.name != "CombineFace" && fr.name != "Face") continue;
            {   // the face's bones under the print: each face vertex within 15 mm of the print centre, skinned now vs carried by
                // the head bone alone (bind pose), per dominant bone: vertices and the median displacement (mm)
                var bs = fr.bones; var bp = fr.sharedMesh.bindposes; var bw = fr.sharedMesh.boneWeights; var mv = fr.sharedMesh.vertices;
                int hb = System.Array.IndexOf(bs, sifHead);
                var cw = Vector3.zero; foreach (var p in P) cw += p; cw /= P.Length;
                var info = new List<string>();
                if (hb < 0) info.Add("head bone not among its " + bs.Length + " bones");
                else
                {
                    var Mh = bs[hb].localToWorldMatrix * bp[hb]; var per = new Dictionary<string, List<float>>();
                    for (int k = 0; k < mv.Length; k++)
                    {
                        var ph = Mh.MultiplyPoint3x4(mv[k]); if ((ph - cw).magnitude > 0.015f * sifHead.lossyScale.x / Mathf.Max(1e-6f, sifHead.lossyScale.x)) continue;
                        var x = bw[k]; var A = new Matrix4x4(); int[] ix = { x.boneIndex0, x.boneIndex1, x.boneIndex2, x.boneIndex3 }; float[] wx = { x.weight0, x.weight1, x.weight2, x.weight3 };
                        for (int j = 0; j < 4; j++) if (wx[j] > 0f && bs[ix[j]] != null) { var Mb = bs[ix[j]].localToWorldMatrix * bp[ix[j]]; for (int e = 0; e < 16; e++) A[e] += wx[j] * Mb[e]; }
                        string key = bs[ix[0]] != null ? bs[ix[0]].name : "?";
                        List<float> l; if (!per.TryGetValue(key, out l)) per[key] = l = new List<float>();
                        l.Add((A.MultiplyPoint3x4(mv[k]) - ph).magnitude * 1000f);
                    }
                    foreach (var kv in per.OrderByDescending(q => q.Value.Count)) { kv.Value.Sort(); info.Add(string.Format(ic, "{0} {1} v median {2:F2} max {3:F2} mm", kv.Key, kv.Value.Count, kv.Value[kv.Value.Count / 2], kv.Value[kv.Value.Count - 1])); }
                }
                Debug.Log("[ARCHD] member " + slotN + " probe: " + fr.name + " under the print, skinned now vs on the head bone: " + string.Join("; ", info.ToArray()));
            }
            Debug.Log("[ARCHD] member " + slotN + " probe: " + fr.name + " now in the head frame at " + (sifHead.InverseTransformPoint(fr.transform.position) * 1000f).ToString("F2") + " mm turned " + (Quaternion.Inverse(sifHead.rotation) * fr.transform.rotation).eulerAngles.ToString("F2") + ", local scale chain " + fr.transform.lossyScale.ToString("F4"));
            {   // (wdg 12-08) BakeMesh(useScale false) through the full localToWorldMatrix against what BakedToWorld does with
                // BakeMesh(true): 0 when BakedToWorld places the baked face where the GPU draws it
                var m1 = new Mesh(); fr.BakeMesh(m1, true); var m0 = new Mesh(); fr.BakeMesh(m0, false);
                var v1 = m1.vertices; var v0 = m0.vertices; var L1 = BakedToWorld(fr); var L0 = fr.transform.localToWorldMatrix; float dmax = 0f;
                for (int k = 0; k < v0.Length; k++) dmax = Mathf.Max(dmax, (L0.MultiplyPoint3x4(v0[k]) - L1.MultiplyPoint3x4(v1[k])).magnitude);
                Debug.Log(string.Format(ic, "[ARCHD] member {0} probe: {1} ({2} bones) BakeMesh(false) x localToWorld vs BakeMesh(true) x BakedToWorld: largest vertex difference {3:F3} mm", slotN, fr.name, fr.bones.Length, dmax * 1000f));
                Destroy(m1); Destroy(m0);
            }
            foreach (bool zero in new[] { false, true })
            {
                var fw = World(fr, zero); var V = fw[0]; var T = fw[1].Select(x => (int)x.x).ToArray(); var d = new List<float>();
                foreach (var p in P)
                {
                    float best = float.MaxValue; Vector3 bc = p, bn = Vector3.zero;
                    for (int i = 0; i + 2 < T.Length; i += 3)
                    {
                        var c = TriSet.ClosestOn(p, V[T[i]], V[T[i + 1]], V[T[i + 2]]); float q = (c - p).sqrMagnitude;
                        if (q < best) { best = q; bc = c; bn = Vector3.Cross(V[T[i + 1]] - V[T[i]], V[T[i + 2]] - V[T[i]]); }
                    }
                    if (Vector3.Dot(bn, bc - hc) < 0f) bn = -bn;
                    d.Add((Vector3.Dot(p - bc, bn) >= 0f ? 1f : -1f) * Mathf.Sqrt(best) * 1000f);
                }
                if (!zero)
                {   // TEST dump as drawn (SIFAS head frame, mm): the print's vertices and triangles, the face triangles near it
                    var PW0 = World(pr, false); var PV = PW0[0]; var PT0 = PW0[1].Select(x => (int)x.x).ToArray(); float s = 1000f * sifHead.lossyScale.x;
                    System.Func<Vector3, Vector3> H = x => sifHead.InverseTransformPoint(x) * s;
                    System.Func<Vector3, string> F3 = x => string.Format(ic, "{0:F4} {1:F4} {2:F4}", x.x, x.y, x.z);
                    Vector3 blo = Vector3.one * 1e9f, bhi = -blo;
                    for (int k = 0; k < PV.Length; k++) { var h = H(PV[k]); blo = Vector3.Min(blo, h); bhi = Vector3.Max(bhi, h); Debug.Log(string.Format(ic, "[PRDUMP] play {0} P {1} {2}", slotN, k, F3(h))); }
                    for (int t = 0; t + 2 < PT0.Length; t += 3) Debug.Log(string.Format(ic, "[PRDUMP] play {0} T {1} {2} {3}", slotN, PT0[t], PT0[t + 1], PT0[t + 2]));
                    blo -= Vector3.one * 6f; bhi += Vector3.one * 6f;
                    for (int i = 0; i + 2 < T.Length; i += 3)
                    {
                        Vector3 a = H(V[T[i]]), b = H(V[T[i + 1]]), c = H(V[T[i + 2]]); var lo = Vector3.Min(a, Vector3.Min(b, c)); var hi = Vector3.Max(a, Vector3.Max(b, c));
                        if (lo.x <= bhi.x && hi.x >= blo.x && lo.y <= bhi.y && hi.y >= blo.y && lo.z <= bhi.z && hi.z >= blo.z)
                            Debug.Log(string.Format(ic, "[PRDUMP] play {0} S {1} {2} {3} {4} {5} {6}", slotN, F3(a), F3(b), F3(c), T[i], T[i + 1], T[i + 2]));
                    }
                }
                d.Sort(); int nz = 0; for (int b = 0; b < fr.sharedMesh.blendShapeCount; b++) if (fr.GetBlendShapeWeight(b) > 0.01f) nz++;
                Debug.Log(string.Format(ic, "[ARCHD] member {0} probe: {1} vs {2} ({3}, {4} shapes on now): print vertices signed gap min {5:F2} median {6:F2} max {7:F2} mm, {8} of {9} inside",
                    slotN, pr.name, fr.name, zero ? "shapes at 0" : "as drawn", nz, d[0], d[d.Count / 2], d[d.Count - 1], d.Count(x => x < 0f), d.Count));
            }
        }
    }

    void LateUpdate()
    {
        if (director == null || root == null) return;
        HideTest((float)director.time);
        if (rt)   // arcade outfit: the skeleton follows the posed SIFAS member
        {
            MoveScale();
            Retarget(); ContactAnchors();
            OutDiag();
            SkinDump();
            if (!headArc) SeatSifHead();
            else if (face != null) Face((float)director.time);
            return;
        }
        if (frames <= 0) { if (!noFramesLogged) { noFramesLogged = true; Debug.LogError("[ARCHD] member " + slotN + ": the .arch has no dance frames, rest pose kept"); } return; }   // (index -1 every frame, audit 2026-11-28 #18)
        double fr = (director.time + ArcDance.Offset) * fps;
        if (fr < 0) fr = 0; if (fr > frames - 1) fr = frames - 1;
        int i0 = (int)fr, i1 = Mathf.Min(i0 + 1, frames - 1); float a = (float)(fr - i0);
        const float s = 1f / 32767f;
        int na = anims.Length;
        for (int i = 0; i < na; i++)
        {
            int k0 = (i0 * na + i) * 4, k1 = (i1 * na + i) * 4;
            var qa = new Quaternion(q[k0] * s, q[k0 + 1] * s, q[k0 + 2] * s, q[k0 + 3] * s);
            var qb = new Quaternion(q[k1] * s, q[k1 + 1] * s, q[k1 + 2] * s, q[k1 + 3] * s);
            anims[i].t.localRotation = Quaternion.Slerp(qa, qb, a);
            int si = anims[i].scl;
            if (si >= 0)
            {
                int s0 = (i0 * nScl + si) * 3, s1 = (i1 * nScl + si) * 3;
                anims[i].t.localScale = Vector3.Lerp(new Vector3(sc[s0], sc[s0 + 1], sc[s0 + 2]), new Vector3(sc[s1], sc[s1 + 1], sc[s1 + 2]), a);
            }
            int pi = anims[i].pos;
            if (pi < 0) continue;
            int p0 = (i0 * nPos + pi) * 3, p1 = (i1 * nPos + pi) * 3;
            anims[i].t.localPosition = Vector3.Lerp(new Vector3(p[p0], p[p0 + 1], p[p0 + 2]), new Vector3(p[p1], p[p1 + 1], p[p1 + 2]), a);
        }
        // placement: arcade formation scaled about the stage origin, feet on the member's floor; with "sifas" (default) shifted in
        // x/z so the arcade hips sit on the SIFAS hips (ArcDance already put those at the arcade formation in -arcade mode)
        root.position = new Vector3(0f, slot.position.y + soleLift * root.lossyScale.y, 0f);   // + the shoe sole lift (Build)
        if (matchSifas)
        {
            var d = sifHips.position - arcHips.position;
            root.position += new Vector3(d.x, 0f, d.z);
        }
        // SIFAS head on the arcade neck: ArcDance turned it like the arcade head already; only the position changes
        // -archdtrack (test aid): the girl's head height above her lower foot every 0.5 s of song time, in metres
        if (ArcDance.Arg("-archdtrack") != null && footL != null && footR != null && director.time >= nextH)
        {
            nextH = (float)director.time + 0.5f;
            Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[ARCHDH] member {0} t={1:F2} h={2:F4}",
                slotN, director.time, arcHead.position.y - Mathf.Min(footL.position.y, footR.position.y)));
        }
        SkinDump();
        if (!headArc) { SeatSifHead(); return; }
        if (face != null) Face((float)director.time);
    }

    // ---- Teary eyes (arcade facial clip 400 "eyehinoise" on the 6 Bip001_eyeHi_* nodes; ported 12-08, NOT_PORTED item). The
    // arcade plays anim 1400 from a scene_chara type 17 record (enableTearyEyes, ll3.exe 12c3a0 case 0x11 -> 13ddf0): clip time
    // 0, full weight at once, clip speed = the record's float, looping (its anim flag 0x20 is the player's loop byte: bbf9b /
    // cf440 / c9b90; c9b20 wraps the time at the clip length), gone at the record end (12c9b0 -> 13dec0: the nodes back to
    // their own pose). Windows: the face file's T lines (arc_face.py, keyed by the part); clip tracks: eyehinoise.txt
    // (tools/arcade/batch/eyehi_export.py: per character with the clip, Aqours and Saint Snow; the muse characters have no
    // clip 400, so the arcade plays nothing for them). -archdeyehi <file>: another eyehinoise.txt (test aid).
    class EyeHi { public Transform t; public bool hp, hq, hs; public Vector3[] p, s; public Quaternion[] q; public Vector3 rp, rs; public Quaternion rq; }
    static Dictionary<int, List<KeyValuePair<string, EyeHi>>> eyeHiData;
    static float eyeHiFps = 60f;
    EyeHi[] eyeHi; List<MemberFacial.Teary> teary; bool tearyOn;
    static void LoadEyeHi()
    {
        if (eyeHiData != null) return;
        eyeHiData = new Dictionary<int, List<KeyValuePair<string, EyeHi>>>();
        var a = ArcDance.Arg("-archdeyehi");
        var f = !string.IsNullOrEmpty(a) ? a : Path.Combine(OutfitDir, "eyehinoise.txt");
        if (!File.Exists(f)) { Debug.Log("[ARCHD] teary eyes: no " + f + " (eye highlights stay still)"); return; }
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var L = File.ReadAllLines(f);
        for (int i = 0; i < L.Length; i++)
        {
            var h = L[i].Split(' '); if (h.Length < 8 || h[0] != "N") continue;
            int id = int.Parse(h[1].Substring(1), inv), n = int.Parse(h[3], inv); eyeHiFps = float.Parse(h[4], inv);
            var e = new EyeHi { hp = h[5] == "1", hq = h[6] == "1", hs = h[7] == "1", p = new Vector3[n], q = new Quaternion[n], s = new Vector3[n] };
            for (int k = 0; k < n; k++)
            {
                var v = L[i + 1 + k].Split(' ').Select(x => float.Parse(x, inv)).ToArray();
                e.p[k] = new Vector3(v[0], v[1], v[2]); e.q[k] = new Quaternion(v[3], v[4], v[5], v[6]); e.s[k] = new Vector3(v[7], v[8], v[9]);
            }
            i += n;
            List<KeyValuePair<string, EyeHi>> l; if (!eyeHiData.TryGetValue(id, out l)) eyeHiData[id] = l = new List<KeyValuePair<string, EyeHi>>();
            l.Add(new KeyValuePair<string, EyeHi>(h[2], e));
        }
        Debug.Log("[ARCHD] teary eyes: clip 400 tracks for " + eyeHiData.Count + " characters from " + f);
    }
    void TearySetup(int chara)
    {
        LoadEyeHi();
        List<KeyValuePair<string, EyeHi>> l;
        teary = MemberFacial.ArcTeary(partId);
        if (!eyeHiData.TryGetValue(chara, out l)) { if (teary != null && teary.Count > 0) Debug.Log("[ARCHD] member " + memberId + ": " + teary.Count + " teary windows, no clip 400 for character " + chara + " (the arcade plays none either)"); teary = null; return; }
        var list = new List<EyeHi>();
        foreach (var kv in l)
        {
            var t = nodes.FirstOrDefault(x => x != null && x.name == kv.Key); if (t == null) continue;
            var e = kv.Value;
            list.Add(new EyeHi { t = t, hp = e.hp, hq = e.hq, hs = e.hs, p = e.p, q = e.q, s = e.s, rp = t.localPosition, rq = t.localRotation, rs = t.localScale });
        }
        eyeHi = list.ToArray();
        Debug.Log("[ARCHD] member " + memberId + " (part " + partId + ", character " + chara + "): teary eyes " + (teary == null ? 0 : teary.Count) + " windows on " + eyeHi.Length + " eye-highlight nodes");
        if (eyeHi.Length == 0 || teary == null || teary.Count == 0) teary = null;
    }
    void Teary(double now)
    {
        if (teary == null) return;
        MemberFacial.Teary w = null; foreach (var x in teary) if (now >= x.s && now < x.e) { w = x; break; }
        if (w == null)
        {
            // (audit 12-08) nodes a partial-blink pose owns were already reset / posed this frame by Face: leave them
            if (tearyOn) foreach (var e in eyeHi) { if (poseRest.ContainsKey(e.t)) continue; e.t.localPosition = e.rp; e.t.localRotation = e.rq; e.t.localScale = e.rs; }
            tearyOn = false; return;
        }
        tearyOn = true;
        foreach (var e in eyeHi)
        {
            int n = e.p.Length; if (n < 2) continue; float len = n - 1;   // frames 0..len, the time wraps at len (c9b20)
            float ft = (float)((now - w.s) * eyeHiFps * w.speed % len); if (ft < 0) ft += len;
            int k = Mathf.Min((int)ft, n - 2); float u = ft - k;
            if (e.hp) e.t.localPosition = Vector3.Lerp(e.p[k], e.p[k + 1], u);
            if (e.hq) e.t.localRotation = Quaternion.Slerp(e.q[k], e.q[k + 1], u);
            if (e.hs) e.t.localScale = Vector3.Lerp(e.s[k], e.s[k + 1], u);
        }
    }

    static readonly string[] FaceMorph = string.IsNullOrEmpty(ArcDance.Arg("-archdfacemorph")) ? null : ArcDance.Arg("-archdfacemorph").Split(',');
    KeyValuePair<int, float>[] faceMorphIdx;
    static float Env(Ev e, float t)
    {
        if (t < e.t0 || t >= e.t1) return 0f;   // half-open: the linear pieces of hd_export.py join end to start
        float a = e.ein > 0 ? (t - e.t0) / e.ein : 1f, b = e.eout > 0 ? (e.t1 - t) / e.eout : 1f;
        return Mathf.Clamp01(Mathf.Min(a, b)) * e.w;
    }

    static void Norm(float[] w, int a, int b)   // morphs of one group never sum past 100 %
    {
        float s = 0f; for (int i = a; i <= b && i < w.Length; i++) s += w[i];
        if (s > 1f) for (int i = a; i <= b && i < w.Length; i++) w[i] /= s;
    }

    // Arcade face from the exported clip list. Groups (arcade morph order): 0 default mouth, 1..9 vowels / smile / happy,
    // 10..27 eyes, 28..44 brows. The default mouth fills what the other mouth shapes leave.
    MemberFacial rigFace; bool rigFaceLogged, rigFaceNoArc; int rigFaceFrame0 = -1, rigFaceMismatch = -1;
    void Face(float t)
    {
        if (rigFaceFrame0 < 0) rigFaceFrame0 = Time.frameCount;
        System.Array.Clear(mw, 0, mw.Length);
        foreach (var e in evs) if (e.m < mw.Length && t >= e.t0 && t < e.t1) mw[e.m] += Env(e, t);
        // an outfit file has no face clips (they are per outfit, not per song): the song's arcade face that this member's FaceRig
        // plays drives the arcade morphs (FaceRig.ArcadeHeadWeights; user 12-13, mouths shut in Arcade full)
        if (evs.Length == 0)
        {
            if (rigFace == null && !rigFaceLogged)
            {
                rigFace = slot != null ? slot.GetComponentInChildren<MemberFacial>(true) : null;
                if (rigFace != null || Time.frameCount > rigFaceFrame0 + 120)
                {
                    rigFaceLogged = true;
                    var names = new string[mw.Length]; for (int i = 0; i < mw.Length; i++) names[i] = face.sharedMesh.GetBlendShapeName(i);
                    rigFaceMismatch = MemberFacial.ArcHeadOrderMismatch(names);
                    if (rigFaceMismatch >= 0) rigFace = null;   // not the 45 clip morphs in order: driving by index would pull the wrong shapes
                    Debug.Log("[ARCHD] member " + memberId + ": no face clips in the outfit file, face " + (rigFace != null ? "from the song's arcade face (FaceRig)"
                        : rigFaceMismatch >= 0 ? "at rest (morph " + rigFaceMismatch + " is not the clip morph expected there)" : "at rest (no FaceRig)")
                        + "; " + mw.Length + " morphs " + string.Join(",", names));
                }
            }
            if (rigFace != null && !rigFace.ArcadeHeadWeights(t, mw) && !rigFaceNoArc) { rigFaceNoArc = true; Debug.Log("[ARCHD] member " + memberId + ": FaceRig has no arcade face for this song (or the head has fewer than 45 morphs: " + mw.Length + "): face at rest"); }
        }
        Norm(mw, 1, 9); Norm(mw, 10, 27); Norm(mw, 28, 44);
        float mouth = 0f; for (int i = 1; i <= 9 && i < mw.Length; i++) mouth += mw[i];
        if (!restEv) mw[0] = Mathf.Clamp01(1f - mouth);   // files from the arcade facial module carry the rest mouth themselves
        if (FaceMorph != null)   // -archdfacemorph <name end>[:weight][,...] (test aid, C1 sheets): those arcade face morphs set
        {
            if (faceMorphIdx == null)
            {
                var fm = new List<KeyValuePair<int, float>>();
                foreach (var m in FaceMorph)
                {
                    var q = m.Split(':'); float w = q.Length > 1 ? float.Parse(q[1], System.Globalization.CultureInfo.InvariantCulture) : 1f;
                    for (int i = 0; i < face.sharedMesh.blendShapeCount; i++)
                        if (face.sharedMesh.GetBlendShapeName(i).EndsWith(q[0], System.StringComparison.OrdinalIgnoreCase)) fm.Add(new KeyValuePair<int, float>(i, w));
                }
                faceMorphIdx = fm.ToArray();
                Debug.Log("[ARCHD] member " + memberId + ": -archdfacemorph " + string.Join(",", faceMorphIdx.Select(kv => face.sharedMesh.GetBlendShapeName(kv.Key) + "=" + kv.Value).ToArray()));
            }
            foreach (var kv in faceMorphIdx) if (kv.Key < mw.Length) mw[kv.Key] = kv.Value;
        }
        for (int i = 0; i < mw.Length; i++) face.SetBlendShapeWeight(i, mw[i] * 100f);
        // partial blinks: eye core / highlight nodes toward the clip's end pose, by the strongest active clip
        foreach (var kv in poseRest) { kv.Key.localPosition = kv.Value.Key; kv.Key.localRotation = kv.Value.Value.Key; kv.Key.localScale = kv.Value.Value.Value; }
        Pose best = null; float bw = 0f;
        foreach (var po in poses) if (po.m < mw.Length && mw[po.m] > bw) { bw = mw[po.m]; best = po; }
        if (best != null)
            for (int k = 0; k < best.t.Length; k++)
            {
                var rest = poseRest[best.t[k]];
                best.t[k].localPosition = Vector3.Lerp(rest.Key, best.p[k], bw);
                best.t[k].localRotation = Quaternion.Slerp(rest.Value.Key, best.q[k], bw);
                best.t[k].localScale = Vector3.Lerp(rest.Value.Value, best.s[k], bw);
            }
        Teary(director.time);
        // the eye controls back to rest unless a partial-blink pose above already set them (poseRest resets those; resetting
        // here as well wiped the pose's turn of the control), then the arcade eye look-at turns them from there (ce7f0: per eye,
        // the eased angles times the gain f3, Rz(yaw) Rx(pitch) in the node's own space = Unity up / right)
        for (int k = 0; k < 2; k++) if (!poseRest.ContainsKey(eyeCtrl[k])) eyeCtrl[k].localRotation = eyeRest[k];
        if (look == null || look.ctl == null) return;
        look.State(director.time);
        Vector3 p; bool has = look.Target(eyeCtrl, out p);
        float a = look.Seeked ? 1f : ArcEyeLook.Alpha(look.rate, Time.deltaTime), g = look.ctl[3] * Mathf.Rad2Deg;   // a seek: at the target at once
        for (int k = 0; k < 2; k++)
        {
            float ty = 0f, tp = 0f;
            if (has) look.Angles(eyeCtrl[k], p, out ty, out tp);
            lookYaw[k] += (ty - lookYaw[k]) * a; lookPitch[k] += (tp - lookPitch[k]) * a;
            eyeCtrl[k].localRotation *= Quaternion.AngleAxis(lookYaw[k] * g, Vector3.up) * Quaternion.AngleAxis(lookPitch[k] * g, Vector3.right);
        }
    }
}

// -archdtrack <member id>: test aid for close-up sheets. Logs every frame where that member's head, hips and feet are on screen
// ([ARCTRACK] t, viewport x/y of Head, Hips, LeftFoot, RightFoot; y up). Works with or without -archd.
[DefaultExecutionOrder(3000)]
public class ArcTrack : MonoBehaviour
{
    PlayableDirector director; Transform[] pts;

    public static void Attach(GameObject host, PlayableDirector director, Dictionary<int, Transform> memberRoots, Dictionary<int, int> memberIds)
    {
        int id; if (!int.TryParse(ArcDance.Arg("-archdtrack") ?? "", out id)) return;
        foreach (var kv in memberRoots)
        {
            int mid; if (!memberIds.TryGetValue(kv.Key, out mid) || mid != id) continue;
            var all = kv.Value.GetComponentsInChildren<Transform>(true);
            var hips = all.FirstOrDefault(x => x.name == "Hips" && x.parent != null && x.parent.name == "Hips_Position") ?? all.FirstOrDefault(x => x.name == "Hips");
            if (hips == null) return;
            var under = hips.GetComponentsInChildren<Transform>(true);
            var c = host.AddComponent<ArcTrack>(); c.director = director;
            c.pts = new[] { "Head", "Hips", "LeftFoot", "RightFoot" }.Select(n => n == "Hips" ? hips : under.FirstOrDefault(x => x.name == n)).ToArray();
            return;
        }
    }

    void LateUpdate()
    {
        var cam = Camera.main; if (cam == null || director == null) return;
        var sb = new System.Text.StringBuilder();
        sb.Append(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[ARCTRACK] t={0:F3}", director.time));
        foreach (var t in pts)
        {
            if (t == null) { sb.Append(" -"); continue; }
            var v = cam.WorldToViewportPoint(t.position);
            sb.Append(string.Format(System.Globalization.CultureInfo.InvariantCulture, " {0:F4},{1:F4},{2:F2}", v.x, v.y, v.z));
        }
        Debug.Log(sb.ToString());
    }
}

// -arcoutfitshots <sec>: test aid for the outfit catalogue (OUTFITS.md). At that timeline time, each member wearing an arcade
// outfit is drawn alone (the other members' renderers off) by a camera 5 m in front of her (her front from the hip bones), full
// body, into <-shotdir>/out_<member id>.png (600x900, no post effects); then the player quits.
[DefaultExecutionOrder(3100)]
public class ArcOutfitShots : MonoBehaviour
{
    PlayableDirector director; float at; bool done;
    readonly Dictionary<int, Transform> roots = new Dictionary<int, Transform>();

    public static void Attach(GameObject host, PlayableDirector director, Dictionary<int, Transform> memberRoots, Dictionary<int, int> memberIds)
    {
        float t; if (!float.TryParse(ArcDance.Arg("-arcoutfitshots") ?? "", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out t)) return;
        var ch = ArcHd.OutfitChoices(); var c = host.AddComponent<ArcOutfitShots>(); c.director = director; c.at = t;
        // the arcade outfits chosen, and the arcade HD girls of a borrowed-stage song (Saint Snow, HdIds: their deck pictures)
        var hd = ArcHd.HdIds();
        foreach (var kv in memberRoots) { int id; if (memberIds.TryGetValue(kv.Key, out id) && (ch.ContainsKey(id) || hd.Contains(id))) c.roots[id] = kv.Value; }
    }

    void LateUpdate() { if (!done && director != null && director.time >= at) { done = true; StartCoroutine(Shoot()); } }

    System.Collections.IEnumerator Shoot()
    {
        yield return new WaitForEndOfFrame();
        var main = Camera.main; var dir = Path.GetFullPath(ArcDance.Arg("-shotdir") ?? "shots"); Directory.CreateDirectory(dir);
        var rt = RenderTexture.GetTemporary(600, 900, 24, RenderTextureFormat.ARGB32);
        var go = new GameObject("OutfitShotCam"); var cam = go.AddComponent<Camera>(); cam.enabled = false;
        if (main != null) cam.CopyFrom(main);
        cam.targetTexture = rt; cam.fieldOfView = 22f; cam.nearClipPlane = 0.1f; cam.farClipPlane = 200f;
        cam.cullingMask |= 1 << PortCulling.InvisibleLayer;   // a member the MV culls at that moment is drawn too
        var all = roots.ToDictionary(k => k.Key, k => k.Value.GetComponentsInChildren<Renderer>(true).Where(r => r.enabled).ToArray());
        // -arcoutfitplain: the girl alone, no stage: every other renderer off and two shots per girl, on black (out_<id>_k.png) and
        // on white (out_<id>_w.png), so the picture's alpha can be recovered without trusting the shader's alpha (out_icons.py
        // puts every outfit on the same backdrop)
        bool plain = ArcDance.Arg("-arcoutfitplain") != null;
        var mine = new HashSet<Renderer>(all.SelectMany(k => k.Value));
        var stage = plain ? FindObjectsByType<Renderer>(FindObjectsSortMode.None).Where(r => r.enabled && !mine.Contains(r)).ToArray() : new Renderer[0];
        foreach (var r in stage) r.enabled = false;
        foreach (var kv in roots)
        {
            var bones = kv.Value.GetComponentsInChildren<Transform>(true);
            var hips = bones.FirstOrDefault(x => x.name == "Hips" && x.parent != null && x.parent.name == "Hips_Position") ?? bones.FirstOrDefault(x => x.name == "Hips");
            var lu = bones.FirstOrDefault(x => x.name == "LeftUpLeg"); var ru = bones.FirstOrDefault(x => x.name == "RightUpLeg");
            if (hips == null) continue;
            foreach (var o in all) if (o.Key != kv.Key) foreach (var r in o.Value) r.enabled = false;
            var c = hips.position + Vector3.down * 0.08f;
            // her front: up x (left hip - right hip); else toward the MV camera
            var d = lu != null && ru != null ? Vector3.Cross(Vector3.up, lu.position - ru.position) : (main != null ? main.transform.position - c : Vector3.back);
            d.y = 0; if (d.sqrMagnitude < 1e-6f) d = Vector3.back;
            // -arcoutfitback: a second shot from behind (out_<id>_b.png; braid and ponytail pieces, notes/arcade_test/hairacce)
            foreach (var side in ArcDance.Arg("-arcoutfitback") != null ? new[] { 1f, -1f } : new[] { 1f })
            {
            go.transform.position = c + d.normalized * 5.0f * side + Vector3.up * 0.15f; go.transform.LookAt(c);
            foreach (var bg in plain ? new[] { Color.black, Color.white } : new Color[] { default(Color) })
            {
                if (plain) { cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = bg; }
                cam.Render();
                var prev = RenderTexture.active; RenderTexture.active = rt;
                var tex = new Texture2D(600, 900, TextureFormat.RGB24, false); tex.ReadPixels(new Rect(0, 0, 600, 900), 0, 0); tex.Apply();
                RenderTexture.active = prev;
                var name = "out_" + kv.Key + (plain ? (bg == Color.black ? "_k" : "_w") : "") + (side < 0 ? "_b" : "") + ".png";
                File.WriteAllBytes(Path.Combine(dir, name), tex.EncodeToPNG()); Destroy(tex);
            }
            }
            foreach (var o in all) foreach (var r in o.Value) r.enabled = true;
            Debug.Log("[ARCOUTSHOT] member " + kv.Key + " at " + director.time.ToString("F3", System.Globalization.CultureInfo.InvariantCulture));
        }
        foreach (var r in stage) if (r != null) r.enabled = true;
        cam.targetTexture = null; Destroy(go); RenderTexture.ReleaseTemporary(rt);
        Application.Quit();
    }
}

// ArcHd's second pass for arcade outfits, after LiveEffects (order 0: PortMemberIK, LiveMemberScaling), see ArcHd.LatePass
[DefaultExecutionOrder(10)]
public class ArcHdLate : MonoBehaviour
{
    void LateUpdate() { ArcHd.LatePass(); }
}
// Hung hair-borne clusters (ArcHd.HairBornePlace step 5): each hair joint A that carries a placed knot follows the knot's SIFAS
// hair weight set. After ArcHdLate (10: the late retarget puts the SIFAS head on the arcade head) and SwingSim (-500), so the
// knot sits on the hair as drawn this frame; the chains hung from A (ArcSwing, -580) see A's pose one frame late.
[DefaultExecutionOrder(11)]
public class HairBorneHung : MonoBehaviour
{
    internal class Entry { public Transform a; public Transform[] b; public Matrix4x4[] m; public float[] w; }
    internal readonly List<Entry> entries = new List<Entry>();
    void LateUpdate()
    {
        foreach (var e in entries)
        {
            if (e.a == null) continue;
            var W = new Matrix4x4(); float ws = 0f;
            for (int j = 0; j < 4; j++)
            {
                if (e.w[j] <= 0f || e.b[j] == null) continue;
                var M = e.b[j].localToWorldMatrix * e.m[j];
                for (int r = 0; r < 4; r++) for (int c = 0; c < 4; c++) W[r, c] += e.w[j] * M[r, c];
                ws += e.w[j];
            }
            if (ws <= 0f) continue;
            if (ws < 0.999f) for (int r = 0; r < 4; r++) for (int c = 0; c < 4; c++) W[r, c] /= ws;
            Vector3 fwd = W.GetColumn(2), up = W.GetColumn(1);
            if (fwd.sqrMagnitude < 1e-12f || up.sqrMagnitude < 1e-12f) continue;
            e.a.SetPositionAndRotation(W.GetColumn(3), Quaternion.LookRotation(fwd, up));
        }
    }
}
