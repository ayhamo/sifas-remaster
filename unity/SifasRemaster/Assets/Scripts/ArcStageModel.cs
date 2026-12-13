using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

// Arcade stage prototype (switch -arcstage <id>, e.g. st104; off by default): the arcade stage's static model in place of the
// donor SIFAS stage of a borrowed song (ArcDance.Borrowed), or of a SIFAS song's own stage when the song has arcade data
// (Eligible; its show from songs/cues_<live>.json, exported with that live's audio offset). Data: notes/arcade_stage/tools/arc_stage_export.py writes
// <dir>/<id>/arcstage.json + arcstage.bin + PNGs (-arcstagedir <dir>, default <exe dir>/ArcadeStages). Materials: ArcStage.shader
// (the ll3model programs), lights: light_data.lgt group 1 (3 directional, 2 point, ambient), fog: the lgt fogData.
// Show: ArcStageShow (arc_stage_show.py's show.json + cues_<live>.json): the gimmick controller driven by the song's stage cues,
// stage / material animation, spots. Monitors and lasers: ArcStageScreens / ArcStageLasers from arc_stage_fx_export.py's files,
// following the controller's monitor / laser rows (0xD0 / 0xD2 dispatch). Effects (ef_*) and the rest: notes/arcade_stage/README.md.
// Placement: the export is in arcade units, Unity axes (X mirrored); the root is at the arcade origin with the dance's scale
// (ArcDance.WorldScale, PlaceO = 0: ArcStage.StageRemap drops the donor's "place" offset when this switch is on).
// The donor stage (MainStage/Model, MainStage/Effect and the timeline's fx_* roots under Live) is hidden every frame.
public class ArcStageModel : MonoBehaviour
{
    // The arcade stage of this play: -arcstage <id> (test switch, wins; "-arcstage" with no id = none), else the Custom Stage
    // picked on the deck screen for the live being played (MvSettings.ArcStage, songs that may take one: Eligible), counted
    // only when its export is there. Read per play (ArcDance.LiveId is the MV being loaded), not once per process.
    public static string Requested
    {
        get
        {
            var a = ArcDance.Arg("-arcstage");
            if (a != null) return a.Length > 0 ? a : null;
            var s = Saved;
            return s != null && HasExport(DirOf(s)) ? s : null;
        }
    }
    // a showcase MV ignores the deck's saved stage (user 12-03: saved only for a song entered by hand): its own pick only
    static string Saved { get { if (!Eligible) return null; var s = Showcase.Active ? null : MvSettings.ArcStage(ArcDance.LiveId); return s ?? (DeckLive == ArcDance.LiveId ? DeckStage : null); } }
    // the deck's default for the play it starts (MvDeckUi.ArcDefault, user 12-03: an arcade-only song's arcade stage,
    // Arcade/song_table.json, else a random arcade stage picked per deck visit, when the user saved no stage choice for it; a
    // song with its own SIFAS MV has none) or the Showcase's pick: not saved; cleared by the song select (Showcase.Stop), so a command-line
    // run (-mv, the gate) never takes it
    public static int DeckLive; public static string DeckStage;
    // the arcade stage the next play of this live takes (Requested for a live not loaded yet: -arcstage, the saved choice outside
    // a showcase, the deck's default / the showcase's pick), with its export; null: none. For the texts shown before the MV
    // loads (the music-information loading screen, user 12-03)
    public static string PlannedFor(int live)
    {
        var a = ArcDance.Arg("-arcstage");
        var s = a != null ? (a.Length > 0 ? a : null) : (Showcase.Active ? null : MvSettings.ArcStage(live)) ?? (DeckLive == live ? DeckStage : null);
        return s != null && HasExport(DirOf(s)) ? s : null;
    }
    static string SavedSource { get { return Showcase.Active ? "showcase pick" : MvSettings.ArcStage(ArcDance.LiveId) != null ? "settings" : "deck default, not saved: the arcade-only song's arcade stage or a random one"; } }
    // the song may take an arcade stage: an arcade-only song (its borrowed SIFAS stage, ArcDance.Borrowed), or a SIFAS song with
    // arcade data (Arcade/<live>: the arcade dance, camera and offset.txt, ArcDance.HasArcadeData), whose own SIFAS stage the
    // arcade stage then replaces (notes/arcade_coverage/custom_stage/DESIGN.md section 7)
    // A SIFAS song without arcade data (SifasOnly, DESIGN.md section 8) is eligible too: its own dance and camera stay, the
    // arcade stage is placed under its formation (ArcDance.SifasStagePlace) and the show runs from its own SIFAS stage timeline
    // (ArcSifShow), not from arcade cues.
    public static bool Eligible { get { return ArcDance.Borrowed || ArcDance.HasArcadeData || SifasOnly; } }
    // a SIFAS song with neither a borrowed stage (stage.txt) nor arcade data (offset.txt + camera): no arcade dance, camera or cues
    public static bool SifasOnly { get { return !ArcDance.Borrowed && !ArcDance.HasArcadeData; } }
    // an arcade stage plays this MV: requested, its model export there, and the song eligible
    public static bool On { get { var r = Requested; return r != null && Eligible && HasExport(DirOf(r)); } }
    // a SIFAS song with arcade data (not borrowed) on an arcade stage: ArcDance forces the arcade dance and camera on (the SIFAS
    // camera frames the SIFAS stage and its formation), StageRemap puts the dance at the arcade origin, CustomStage refuses a
    // SIFAS stage choice
    public static bool SifasOn { get { return !ArcDance.Borrowed && ArcDance.HasArcadeData && On; } }
    // a SIFAS-only song on an arcade stage (DESIGN.md section 8): SIFAS dance and camera, the stage placed under the formation,
    // the show from the song's own timeline (ArcSifShow); CustomStage refuses a SIFAS stage choice, the SIFAS stage is hidden
    public static bool SifasShow { get { return SifasOnly && On; } }

    // the folder of the arcade stage exports: -arcstagedir, else <exe dir>/ArcadeStages
    public static string StagesRoot
    {
        get { var dir = ArcDance.Arg("-arcstagedir"); return string.IsNullOrEmpty(dir) ? Path.Combine(Path.GetDirectoryName(Application.dataPath), "ArcadeStages") : dir; }
    }
    public static string DirOf(string id) { return Path.Combine(StagesRoot, id); }
    // the deck's stage picker: an arcade stage plays when its model export is there (show.json and the song's cues_<live>.json
    // are optional: without them the stage is static, ArcStageShow)
    public static bool Playable(string id) { return HasExport(DirOf(id)); }

    [System.Serializable] class Mat
    {
        public string name, col, vs, ps, env, msk, nrm;
        public int lit, atest, aref, blend, blendRow, zwrite, type, v10, mskWrap, nrmWrap;   // blendRow: arcstage.json v >= 2
        public int prio;   // draw priority (.mad +0x1c, material +0x85), with meshes[].np / sc (exports from 12-03 on): ArcStageOrder
        public float[] spec, emis, envc, test, mod, memis;
        // the other stage programs (arc_stage_export.py: prog ll3model / nofog / monitor / water / sea / fur / nopass)
        public string prog, envt, nrm2, spm, lmp, sdw, fur;
        public int envMode, rim, envtWrap, spmWrap, lmpWrap, sdwWrap, furWrap, nrm2Wrap;
        public float[] rimc, rimp, @base, nscr, mscr, nadj, nadj2, nscr2, cubep, cubes, furp, furv, furfs;
        public float[] uv;   // ll3model UV transform [ofs.x, ofs.y, scl.x, scl.y] (MATE +0x38 / +0x30), only when not identity
    }
    [System.Serializable] class MeshRec { public string name, node; public int mat, flip, skin, dbl, np; public float[] bb, sc, rw; }   // dbl: arcade cull none (export BML MESH +0x5e); bb: billboard (ArcStageBillboard); np / sc: draw order (ArcStageOrder); rw: node-local (v5)

    // arcstage.bin version 5 (arc_stage_export.py, notes/arcade_coverage/st001_floor): a mesh with "rw" is stored node-local
    // (Unity axes) and drawn with its node's world matrix, rw = Mc W Mc^-1 at the rest pose (row-major); ArcStageShow writes
    // Mc W Mc^-1 for the current pose. As in the arcade, two meshes with the same local data on nodes with equal matrices get
    // bit-equal depths (st001 Glow_Floor_A / _B: baked at their rest worlds they were 1.3e-7 apart once moved together and
    // z-fought). Meshes without "rw" (v4 exports, skinned, billboards, singular / mirrored / sheared rest nodes, st019) stay baked
    // at the rest world under an identity transform.
    public static bool RestMatrix(float[] rw, out Matrix4x4 m)
    {
        m = Matrix4x4.identity;
        if (rw == null || rw.Length != 16) return false;
        for (int r = 0; r < 4; r++) for (int c = 0; c < 4; c++) m[r, c] = rw[r * 4 + c];
        return true;
    }
    [System.Serializable] class StageFile
    {
        public int v; public string stage, model;
        public float[] amb, dirs, points, fog, mdl;   // mdl: the BML MDL sphere (centre, radius; ArcStageOrder screen layers)
        public Mat[] mats; public MeshRec[] meshes;
    }

    readonly List<Object> made = new List<Object>();
    readonly List<GameObject> hidden = new List<GameObject>();
    readonly List<GameObject> switchedOff = new List<GameObject>();   // what Hide() turned off (Undo turns only these back on)
    Transform live, mainStage;

    static string Dir() { return DirOf(Requested); }
    static bool HasExport(string dir) { return File.Exists(Path.Combine(dir, "arcstage.json")) && File.Exists(Path.Combine(dir, "arcstage.bin")); }

    // the arcade stage replaces the donor's (or the SIFAS song's own): the SIFAS stage's effects (LiveEffects control prefabs,
    // PortSpotLight floor areas, PortSpotLightShaft shafts) are not spawned (asked by their setup, which runs before Attach)
    public static bool HidesDonor { get { return On; } }

    // the stage-linked DOF / flare lines for the -arcstage stage: the stage's own dofstage_<music>.txt (arc_stage_show.py pair
    // form: light_data dofData, the stage's flare colours, flaretex PNGs in the same folder), else the same composed from the
    // stage's stagelink.json and the song's songs/dofsong_<music>.txt (arc_stage_show.py stage / song forms, compose_dof: the
    // stage line, the song's flaretex lines, its flare records with the colour of the stage id for the song's group). False when
    // the switch is off or neither is there. texDir: where the flaretex PNGs are; source: the file(s) used, for the log.
    public static bool DofLines(string music, out List<string> lines, out string texDir, out string source)
    {
        lines = null; texDir = null; source = null;
        if (!HidesDonor) return false;
        var f = Path.Combine(Dir(), "dofstage_" + music + ".txt");
        if (File.Exists(f))
        {
            lines = new List<string>();
            foreach (var l in File.ReadAllLines(f)) if (l.Trim().Length > 0 && !l.StartsWith("#")) lines.Add(l);
            texDir = Path.GetDirectoryName(f); source = f;
            return true;
        }
        var link = Link(Dir());
        var sf = Path.Combine(SongsDir, "dofsong_" + music + ".txt");
        if (link == null || !File.Exists(sf)) return false;
        int group = -1;
        var body = new List<string>();
        foreach (var l in File.ReadAllLines(sf))
        {
            if (l.Trim().Length == 0 || l.StartsWith("#")) continue;
            var p = l.Split(' ');
            if (p.Length == 2 && p[0] == "group") { group = int.Parse(p[1], CultureInfo.InvariantCulture); continue; }
            body.Add(l);
        }
        lines = new List<string>();
        if (!string.IsNullOrEmpty(link.dof)) lines.Add(link.dof);
        int sid = link.Sid(group);
        foreach (var l in body)
        {
            var p = l.Split(' ');
            if (p.Length > 4 && p[1] == "flare") { p[4] = link.FlareColour(sid, int.Parse(p[2], CultureInfo.InvariantCulture)); lines.Add(string.Join(" ", p)); }
            else lines.Add(l);
        }
        texDir = SongsDir; source = Path.Combine(Dir(), "stagelink.json") + " + " + sf + " (stage id " + sid + ", group " + group + ")";
        return true;
    }

    // ---- any song on any stage (arc_stage_show.py song / stage forms): songs/ holds one cues file and one flare file per song,
    // each stage folder a stagelink.json with what of the show depends on the stage (README "Any song on any stage")
    public static string SongsDir { get { return Path.Combine(StagesRoot, "songs"); } }
    // a stage's own cues_<live>.json (pair form) wins; else songs/cues_<live>.json; null when neither is there
    public static string CuesFile(string stageDir, int live)
    {
        var f = Path.Combine(stageDir, "cues_" + live + ".json");
        if (File.Exists(f)) return f;
        f = Path.Combine(SongsDir, "cues_" + live + ".json");
        return File.Exists(f) ? f : null;
    }
    [System.Serializable] public class LinkRow { public int id, kind; }
    [System.Serializable] public class LinkFlare { public int id; public string first; public int[] fids; public string[] cols; }
    // stagelink.json: rows (stage table id, kind), dof (the "stage ..." line or null), flare colours per stage id, gate (rows record
    // 299 starts), slots (the groups the stage's slot rows answer)
    public class StageLink
    {
        public string stage, dof; public LinkRow[] rows; public int gate; public int[] slots;
        public Dictionary<int, KeyValuePair<string, Dictionary<int, string>>> flare = new Dictionary<int, KeyValuePair<string, Dictionary<int, string>>>();
        // the stage id for a song of this group: the row of that kind, else the file's first row (a group the arcade never pairs
        // with this file), -1 for a file without a row (st091, st113, st300)
        public int Sid(int group)
        {
            if (rows == null || rows.Length == 0) return -1;
            foreach (var r in rows) if (r.kind == group) return r.id;
            return rows[0].id;
        }
        // FUN_140142c30 case 100: the flare id's colour in the stage id's row, else the row's first; an unlisted id 0xffffffff
        public string FlareColour(int sid, int fid)
        {
            KeyValuePair<string, Dictionary<int, string>> r;
            if (!flare.TryGetValue(sid, out r)) return "ffffffff";
            string c; return r.Value.TryGetValue(fid, out c) ? c : r.Key;
        }
        public bool HasKind(int kind) { if (rows != null) foreach (var r in rows) if (r.kind == kind) return true; return false; }
    }
    [System.Serializable] class LinkJson { public string stage, dof; public LinkRow[] rows; public LinkFlare[] flare; public int gate; public int[] slots; }
    static readonly Dictionary<string, StageLink> links = new Dictionary<string, StageLink>();
    // the stage folder's stagelink.json (cached per path), null when it is not there or unreadable
    public static StageLink Link(string stageDir)
    {
        var f = Path.Combine(stageDir, "stagelink.json");
        StageLink l;
        if (links.TryGetValue(f, out l)) return l;
        l = null;
        if (File.Exists(f))
        {
            try
            {
                var j = JsonUtility.FromJson<LinkJson>(File.ReadAllText(f));
                l = new StageLink { stage = j.stage, dof = j.dof, rows = j.rows ?? new LinkRow[0], gate = j.gate, slots = j.slots ?? new int[0] };
                if (j.flare != null)
                    foreach (var fr in j.flare)
                    {
                        var cols = new Dictionary<int, string>();
                        for (int i = 0; fr.fids != null && fr.cols != null && i < fr.fids.Length && i < fr.cols.Length; i++)
                            if (!cols.ContainsKey(fr.fids[i])) cols[fr.fids[i]] = fr.cols[i];   // first match, as link_colour's next()
                        l.flare[fr.id] = new KeyValuePair<string, Dictionary<int, string>>(fr.first, cols);
                    }
            }
            catch (System.Exception e) { Debug.LogError("[ARCSTAGE] " + f + ": " + e.Message); l = null; }
        }
        links[f] = l;
        return l;
    }

    public static void Attach(GameObject host, Transform live, Transform mainStage, Dictionary<int, Transform> memberRoots = null)
    {
        Built = false;
        Shader.SetGlobalFloat("_ArcPtOn", 0f);   // members' vPointLights (ArcPoint.cginc): off until this song's stage is built
        if (Requested == null)
        {   // a saved Custom Stage whose export is gone: said, the borrowed stage plays (the choice is kept for when it is back)
            var s = ArcDance.Arg("-arcstage") == null ? Saved : null;
            if (s != null) Debug.LogWarning("[ARCSTAGE] custom stage " + s + " (" + SavedSource + ") of live " + ArcDance.LiveId + ": no arcstage.json / arcstage.bin in " + DirOf(s) + ": the borrowed stage stays");
            return;
        }
        if (!Eligible) { Debug.LogWarning("[ARCSTAGE] -arcstage " + Requested + " ignored: the song has no borrowed stage (stage.txt) and no arcade data (Arcade/" + ArcDance.LiveId + " with offset.txt and a camera)"); return; }
        if (ArcDance.Arg("-arcstage") == null) Debug.Log("[ARCSTAGE] custom stage " + Requested + " (" + SavedSource + ") of live " + ArcDance.LiveId);
        if (SifasOn) Debug.Log("[ARCSTAGE] SIFAS song " + ArcDance.LiveId + " on arcade stage " + Requested + ": its own stage hidden, arcade dance and camera on, dance clock offset " + ArcDance.Offset.ToString("F3", CultureInfo.InvariantCulture) + " s");
        if (SifasOnly)
        {   // the stage goes under the SIFAS formation (ArcPlace.cs SifasStagePlace); the SIFAS dance and camera stay
            ArcDance.SifasStagePlace(live != null ? live.GetComponent<UnityEngine.Playables.PlayableDirector>() : null, memberRoots, Requested);
            Debug.Log("[ARCSTAGE] SIFAS-only song " + ArcDance.LiveId + " on arcade stage " + Requested + ": its own stage hidden, SIFAS dance and camera kept, show from its own timeline (ArcSifShow)");
        }
        var dir = Dir();
        if (!HasExport(dir)) { Debug.LogError("[ARCSTAGE] no arcstage.json / arcstage.bin in " + dir + ": the donor stage stays"); return; }
        var c = host.AddComponent<ArcStageModel>();
        c.live = live; c.mainStage = mainStage;
        try { c.Build(dir); Built = true; }
        catch (System.Exception e) { Debug.LogError("[ARCSTAGE] " + dir + ": " + e + "\n[ARCSTAGE] the stage failed to build: the donor stage is shown again"); c.Undo(); Destroy(c); }
        if (Built) ArcShadow.Attach(host, live, Requested);   // the members' shadow on the stage (ArcShadow.cs)
        // H1 (12-08, live 20001 st006, the member receivers' cb0 hooked): the members' programs take the two vPointLights slots
        // (_StL*: the lgt points, then the enabled scene spot lights) with no group mask.
        if (Built) Shader.SetGlobalFloat("_ArcPtOn", 1f);
    }

    // The arcade's scene clear colour: the scene target (R16G16B16A16_FLOAT, 8x MSAA) is cleared through 3097c0 -> 309f80 ->
    // 3316b0 -> 3320b0 with the colour at target +0xc, which SetClearColor FUN_14011ceb0 (rgba8 through the n / 255 table
    // b73350) writes: FUN_14011c970 (scene setup) black (0x852f30), FUN_1401f3aa0 (state +0x68 = 5, the live running) white
    // ff ff ff ff (0x852f34). Hooked (stghook mode 8, st009 / st017): 37 / 50 black clears at load, then white on every frame
    // of the live (4177 / 4130); no stage data takes part. So gaps no stage mesh covers are white (MvPlayer.Reveal).
    public static bool Built;
    public static readonly Color ClearColour = Color.white;

    void Build(string dir)
    {
        var ci = CultureInfo.InvariantCulture;
        var sf = JsonUtility.FromJson<StageFile>(File.ReadAllText(Path.Combine(dir, "arcstage.json")));
        var sh = Resources.Load<Shader>("Shaders/ArcStage");
        if (sh == null || !sh.isSupported) throw new System.Exception("ArcStage shader missing or unsupported");
        var shW = Resources.Load<Shader>("Shaders/ArcStageWater");   // water / sea programs
        if (shW == null || !shW.isSupported) throw new System.Exception("ArcStageWater shader missing or unsupported");
        float sc = ArcDance.WorldScale; var o = ArcDance.PlaceO;
        // the arcade origin in the scene: (PlaceO, 0) under the arcade dance; for a SIFAS-only song ArcDance.SifasOrigin (ArcPlace.cs,
        // the SIFAS formation's centre and the stage's floor height). org.x / org.z are PlaceO.x / .y on the old paths (y 0)
        var org = SifasOnly ? ArcDance.SifasOrigin : new Vector3(o.x, 0, o.y);
        o = new Vector2(org.x, org.z);
        var root = new GameObject("ArcadeStage").transform;   // scene root (world scale exact), destroyed with this component
        root.position = org; root.localScale = Vector3.one * sc;
        made.Add(root.gameObject);

        var tex = new Dictionary<string, Texture2D>();
        System.Func<string, bool, Texture2D> Tex = (name, wrap) =>
        {
            if (string.IsNullOrEmpty(name)) return null;
            var key = name + (wrap ? "|w" : "|c");
            if (tex.TryGetValue(key, out var t)) return t;
            var p = Path.Combine(dir, name + ".png");
            t = null;
            if (File.Exists(p))
            {
                t = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = name };
                if (t.LoadImage(File.ReadAllBytes(p), true)) { t.wrapMode = wrap ? TextureWrapMode.Repeat : TextureWrapMode.Clamp; t.filterMode = FilterMode.Trilinear; made.Add(t); }
                else { Destroy(t); t = null; }
            }
            if (t == null) Debug.LogError("[ARCSTAGE] texture " + p + " missing or unreadable");
            tex[key] = t; return t;
        };
        var envs = new Dictionary<string, Texture2DArray>();
        System.Func<string, Texture2DArray> Env = name =>
        {
            if (string.IsNullOrEmpty(name)) return null;
            if (envs.TryGetValue(name, out var a)) return a;
            a = null; var faces = new Texture2D[6];
            for (int f = 0; f < 6; f++)
            {
                var p = Path.Combine(dir, name + "_f" + f + ".png");
                if (!File.Exists(p)) { Debug.LogError("[ARCSTAGE] cube face " + p + " missing"); faces = null; break; }
                faces[f] = new Texture2D(2, 2, TextureFormat.RGBA32, true);
                faces[f].LoadImage(File.ReadAllBytes(p), false);
            }
            if (faces != null)
            {
                int w = faces[0].width, mips = faces[0].mipmapCount;
                a = new Texture2DArray(w, w, 6, TextureFormat.RGBA32, true) { name = name, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear };
                for (int f = 0; f < 6; f++) for (int m = 0; m < mips; m++) a.SetPixels32(faces[f].GetPixels32(m), f, m);
                a.Apply(false, true); made.Add(a);
            }
            if (faces != null) foreach (var f in faces) Destroy(f);
            envs[name] = a; return a;
        };

        var mats = new Material[sf.mats.Length];
        int nLit = 0;
        for (int i = 0; i < mats.Length; i++)
        {
            var r = sf.mats[i];
            bool water = r.prog == "water" || r.prog == "sea";
            var m = new Material(water ? shW : sh) { name = r.name, hideFlags = HideFlags.DontSave };
            // colour map: WRAP (untraced; the stage UVs run to 42, the default sampler desc would clamp), mask / normal map: their
            // TXTR address bytes (0000 wrap, 0101 clamp)
            var ct = Tex(r.col, true); if (ct != null) m.SetTexture("_MainTex", ct);
            var mt = Tex(r.msk, r.mskWrap != 0); if (mt != null) m.SetTexture("_MskTex", mt);
            var nt = Tex(r.nrm, r.nrmWrap != 0); if (nt != null) m.SetTexture("_NrmTex", nt);
            var et = Env(r.env); if (et != null) m.SetTexture("_EnvArr", et);
            // vertex program ll3model-A..: A = 1 vertex colour; pixel ll3model-0B00E0G0: E = 3 cube env, G mask, B normal map
            bool vcol = r.vs.Length > 0 && r.vs[0] == '1';
            bool env = r.ps.Length == 8 && r.ps[4] == '3' && et != null;
            bool msk = r.ps.Length == 8 && r.ps[6] != '0' && mt != null;
            bool nrm = r.ps.Length == 8 && r.ps[1] != '0' && nt != null;
            m.SetVector("_Feat", new Vector4(vcol ? 1 : 0, env ? 1 : 0, msk ? 1 : 0, nrm ? 1 : 0));
            m.SetVector("_Wrap", new Vector4(1, r.mskWrap, r.nrmWrap, 0));
            m.SetFloat("_Lit", r.lit); if (r.lit != 0) nLit++;
            m.SetVector("_Spec", V(r.spec)); m.SetVector("_Emis", V(r.emis)); m.SetVector("_EnvC", V(r.envc));
            m.SetVector("_Test", V(r.test)); m.SetVector("_Mod", V(r.mod)); m.SetVector("_MatEmis", V(r.memis));
            m.SetVector("_UVOfs", r.uv != null && r.uv.Length == 4 ? V(r.uv) : new Vector4(0, 0, 1, 1));   // vTexCoordOfs / vTexCoordScl
            m.SetFloat("_AlphaTest", r.atest); m.SetFloat("_ARef", r.aref);
            SetBlend(m, r.blend != 0, sf.v >= 2 ? r.blendRow : (r.blend != 0 ? 0 : 1));
            m.SetFloat("_ZWrite", r.zwrite);
            m.SetFloat("_Cull", (float)CullMode());
            SetProgram(m, r, Tex, water);
            m.renderQueue = r.type == 2 ? 3000 : r.type == 1 ? 2450 : 2000;   // exports before 12-03 (no draw order fields)
            mats[i] = m; made.Add(m);
        }
        // the arcade's draw order (ArcStageOrder): every mesh has its node's sphere centre (sc)
        bool order = Arg("-arcstagenoorder") == null && sf.meshes.Length > 0 && System.Array.TrueForAll(sf.meshes, x => x.sc != null && x.sc.Length == 3);
        var oR = new List<Renderer>(); var oC = new List<Vector3>(); var oK = new List<int>(); var oL = new List<int>();

        int nv = 0, nm = 0, nDbl = 0, nLocal = 0;
        var matsNone = new Material[mats.Length];   // the cull-none copy of a material, for meshes the arcade draws double-sided
        bool cullArg = Arg("-arcstagecull") != null;
        var rends = new List<KeyValuePair<string, Renderer>>();   // (material name, renderer) for the monitors
        using (var br = new BinaryReader(File.OpenRead(Path.Combine(dir, "arcstage.bin"))))
        {
            if (new string(br.ReadChars(4)) != "ASTG") throw new System.Exception("arcstage.bin: bad magic");
            int ver = br.ReadInt32(), n = br.ReadInt32();
            if (ver < 1 || ver > 5 || n != sf.meshes.Length) throw new System.Exception("arcstage.bin: version " + ver + ", " + n + " meshes, json " + sf.meshes.Length);
            for (int k = 0; k < n; k++)
            {
                int cnt = br.ReadInt32(), ni = br.ReadInt32(), hasTan = br.ReadInt32(), hasH = ver >= 2 ? br.ReadInt32() : 0;
                var pos = new Vector3[cnt]; var nor = new Vector3[cnt]; var uv = new Vector2[cnt]; var col = new Color32[cnt];
                for (int j = 0; j < cnt; j++) pos[j] = new Vector3(br.ReadSingle(), br.ReadSingle(), br.ReadSingle());
                for (int j = 0; j < cnt; j++) nor[j] = new Vector3(br.ReadSingle(), br.ReadSingle(), br.ReadSingle());
                for (int j = 0; j < cnt; j++) uv[j] = new Vector2(br.ReadSingle(), br.ReadSingle());
                for (int j = 0; j < cnt; j++) { var b = br.ReadBytes(4); col[j] = new Color32(b[0], b[1], b[2], b[3]); }
                Vector4[] tan = null;
                if (hasTan != 0) { tan = new Vector4[cnt]; for (int j = 0; j < cnt; j++) tan[j] = new Vector4(br.ReadSingle(), br.ReadSingle(), br.ReadSingle(), br.ReadSingle()); }
                Vector2[] hv = null;   // fur shell height (TEXCOORD2.x)
                if (hasH != 0) { hv = new Vector2[cnt]; for (int j = 0; j < cnt; j++) hv[j] = new Vector2(br.ReadSingle(), 0); }
                var idx = new int[ni]; for (int j = 0; j < ni; j++) idx[j] = br.ReadInt32();
                // version 3: the cube env's normal as the arcade's vertex program passes it (mW x normal, not unit: st006's floor
                // 0.654), TEXCOORD3 for ArcStage.shader; older exports get the unit normal (the reflection as before)
                var envn = new List<Vector3>(cnt);
                if (ver >= 3) for (int j = 0; j < cnt; j++) envn.Add(new Vector3(br.ReadSingle(), br.ReadSingle(), br.ReadSingle()));
                else envn.AddRange(nor);
                // version 4: the second UV set (TEXCOORD1), the lightmap's UV where the mesh has one (arc_stage_export.py); a
                // lightmapped mesh without it reads the lightmap at TEXCOORD0 as the arcade's vertex program does (o3.zw = o3.xy)
                Vector2[] uv1 = null;
                if (ver >= 4 && br.ReadInt32() != 0) { uv1 = new Vector2[cnt]; for (int j = 0; j < cnt; j++) uv1[j] = new Vector2(br.ReadSingle(), br.ReadSingle()); }
                var rec = sf.meshes[k];
                // the exporter re-derives the winding from the normals (flip = 1: reversed); the arcade culls back faces on the
                // stored winding (hooked on 1430), so flipped meshes get it back. Meshes whose BML MESH byte 0x5e is set (rec.dbl)
                // the arcade draws with cull none (hooked on 29 stages, arc_stage_export.py): they get a cull-off material copy
                if (rec.flip != 0) for (int j = 0; j + 2 < ni; j += 3) { int x = idx[j]; idx[j] = idx[j + 2]; idx[j + 2] = x; }
                var mesh = new Mesh { name = rec.name, indexFormat = cnt > 65535 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16 };
                mesh.vertices = pos; mesh.normals = nor; mesh.uv = uv; mesh.colors32 = col;
                if (tan != null) mesh.tangents = tan;
                // TEXCOORD2. A fur mesh exported without shell heights (st008 BG_jimen: one unshifted layer, drawn once by the
                // arcade, solid in the capture) gets h = 0: without the channel our player did not read 0 there, and the fur
                // discard (n.x < lerp(fs.x, fs.y, h)) cut holes in the ground
                if (hv == null && sf.mats[rec.mat].prog == "fur") hv = new Vector2[cnt];
                if (hv != null) mesh.uv3 = hv;
                mesh.SetUVs(3, envn);
                if (uv1 == null && !string.IsNullOrEmpty(sf.mats[rec.mat].lmp)) uv1 = uv;
                if (uv1 != null) mesh.uv2 = uv1;
                mesh.SetTriangles(idx, 0); mesh.RecalculateBounds();
                if (rec.skin != 0) mesh.MarkDynamic(); else mesh.UploadMeshData(true);   // skinned: ArcStageShow re-skins it (skin.bin)
                made.Add(mesh);
                var go = new GameObject(rec.name);
                go.transform.SetParent(root, false);
                if (ver >= 5 && RestMatrix(rec.rw, out var rwm))
                {
                    // v5 node-local mesh: placed at its node's rest world (ArcStageShow moves it from there)
                    go.transform.localPosition = rwm.GetColumn(3); go.transform.localRotation = rwm.rotation; go.transform.localScale = rwm.lossyScale;
                    nLocal++;
                }
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                ArcStageBillboard.Attach(go, rec.bb);   // .mad billboard node (mode != 0)
                var mr = go.AddComponent<MeshRenderer>();
                var mat = mats[rec.mat];
                if (rec.dbl != 0 && !cullArg)
                {
                    if (matsNone[rec.mat] == null)
                    {
                        matsNone[rec.mat] = new Material(mat) { name = mat.name };
                        matsNone[rec.mat].SetFloat("_Cull", (float)UnityEngine.Rendering.CullMode.Off);
                        made.Add(matsNone[rec.mat]);
                    }
                    mat = matsNone[rec.mat]; nDbl++;
                }
                if (order)
                {   // its own copy: the render queue is the mesh's rank
                    mat = new Material(mat) { name = mat.name }; made.Add(mat);
                    var tp = sf.mats[rec.mat].type;
                    oR.Add(mr); oC.Add(new Vector3(rec.sc[0], rec.sc[1], rec.sc[2])); oK.Add((sf.mats[rec.mat].prio & 0xff) << 8 | (rec.np & 0xff)); oL.Add(tp == 2 ? 1 : tp == 3 ? 2 : 0);
                }
                mr.sharedMaterial = mat;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; mr.receiveShadows = false;
                mr.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off; mr.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
                rends.Add(new KeyValuePair<string, Renderer>(mat.name, mr));
                nv += cnt; nm++;
            }
        }

        if (order) ArcStageOrder.Attach(root.gameObject, oR, oC, oK, oL, sf.mdl, sf.stage);
        else Debug.Log("[ARCSTAGE] draw order: queues by .mad type (this export has no node spheres, arc_stage_export.py before 12-03" + (Arg("-arcstagenoorder") != null ? ", or -arcstagenoorder" : "") + ")");
        // group-1 light rig and fog (globals: the arcade sets them per scene, as the cb0 light block)
        Shader.SetGlobalFloat("_StScale", sc);
        Shader.SetGlobalVector("_StOrg", org);   // the arcade origin in Unity (planar / box env)
        t0 = Time.time; Shader.SetGlobalFloat("_StTime", 0f);
        Shader.SetGlobalVector("_StAmb", new Vector4(sf.amb[0], sf.amb[1], sf.amb[2], 1));
        for (int i = 0; i < 3; i++)
        {
            bool on = sf.dirs != null && sf.dirs.Length >= (i + 1) * 7;
            Shader.SetGlobalVector("_StDir" + i, on ? new Vector4(sf.dirs[i * 7], sf.dirs[i * 7 + 1], sf.dirs[i * 7 + 2], 0) : new Vector4(0, -1, 0, 0));
            Shader.SetGlobalVector("_StCol" + i, on ? new Vector4(sf.dirs[i * 7 + 3], sf.dirs[i * 7 + 4], sf.dirs[i * 7 + 5], sf.dirs[i * 7 + 6]) : Vector4.zero);
        }
        // the light prepass takes every lgt point light (_StPPos0..4: ArcStage.shader PrePoint); the two vPointLights slots (_StL*,
        // the 0x1x variants: fur_simple lit, water) take the local lights in registration order: these lgt points first, then the
        // enabled scene spot lights (ArcStageSpots fills the free slots and feeds the spot prepass, _StSp*)
        Shader.SetGlobalFloat("_StSpN", 0f);
        for (int i = 0; i < 5; i++)
        {
            if (i < 2) { Shader.SetGlobalVector("_StLDir" + i, Vector4.zero); Shader.SetGlobalVector("_StLCone" + i, Vector4.zero); }   // points: no cone (FUN_14033c720 uploads zeros, spot factor 1)
            bool on = sf.points != null && sf.points.Length >= (i + 1) * 10;
            if (!on)
            {
                Shader.SetGlobalVector("_StPPos" + i, Vector4.zero); Shader.SetGlobalVector("_StPCol" + i, Vector4.zero); Shader.SetGlobalVector("_StPAtt" + i, new Vector4(1, 0, 0, 0));
                if (i < 2) { Shader.SetGlobalVector("_StLPos" + i, Vector4.zero); Shader.SetGlobalVector("_StLCol" + i, Vector4.zero); Shader.SetGlobalVector("_StLAtt" + i, new Vector4(1, 0, 0, 0)); }
                continue;
            }
            int b = i * 10;
            // position: arcade units -> Unity (scale + placement); w = c31.w distance offset: bl::gfx::Light +0x24, 0 (ctor
            // FUN_14030cd90, uploaded by FUN_14033c720, never written)
            Shader.SetGlobalVector("_StPPos" + i, new Vector4(sf.points[b] * sc + o.x, sf.points[b + 1] * sc + org.y, sf.points[b + 2] * sc + o.y, 0));
            Shader.SetGlobalVector("_StPCol" + i, new Vector4(sf.points[b + 3], sf.points[b + 4], sf.points[b + 5], sf.points[b + 6]));
            // FUN_14030d050(near, far, exp): scale -1 / (far^e - near^e), bias far^e / (far^e - near^e)
            double ne = System.Math.Pow(sf.points[b + 7], sf.points[b + 9]), fe = System.Math.Pow(sf.points[b + 8], sf.points[b + 9]);
            Shader.SetGlobalVector("_StPAtt" + i, new Vector4(sf.points[b + 9], (float)(-1.0 / (fe - ne)), (float)(fe / (fe - ne)), 0));
            if (i < 2)
                foreach (var lk in new[] { "Pos", "Col", "Att" }) Shader.SetGlobalVector("_StL" + lk + i, Shader.GetGlobalVector("_StP" + lk + i));
        }
        var fg = sf.fog;
        Shader.SetGlobalVector("_StFog0", new Vector4(fg[0], fg[1], fg[2], fg[3]));
        Shader.SetGlobalVector("_StFog1", new Vector4(fg[4], fg[5], fg[6], fg[7]));
        Shader.SetGlobalVector("_StFogP", Arg("-arcstagenofog") != null ? new Vector4(0, 1, 0, 0) : new Vector4(fg[8], fg[9], fg[10], 0));

        Hide();
        Debug.Log(string.Format(ci, "[ARCSTAGE] {0} from {1}: {2} meshes, {3} vertices, {4} materials ({5} lit), {6} textures, scale {7:F4}, origin ({8:F3}, {9:F3}), cull {10} ({12} meshes cull none); donor stage hidden ({11} roots); {13} node-local meshes (arcstage.bin v5)",
            sf.stage, dir, nm, nv, mats.Length, nLit, tex.Count + envs.Count, sc, o.x, o.y, CullMode(), hidden.Count, nDbl, nLocal));
        ArcStageShow.Attach(gameObject, root, dir, live);   // gimmicks, stage animation, spots (show.json + cues_<live>.json, if exported)
        ArcStageSpots.Attach(gameObject, root, dir);        // the spot heads' scene lights in the free point / spot slots (needs the show)
        ArcStagePost.Attach(dir);                           // the stage's post chain (bloom, diffusion; PostFX runs it)
        // monitors, lasers and effects (arc_stage_fx_export.py output in the same folder), run by the show's controller: without the show
        // (no show.json / cues file) they stay off
        // the monitor_ materials' movie / logo (ll3::movie, the song's records 114). Only st101 has both these materials and
        // gimmick monitor rows on them: there the row's target (a property block) shows while the row runs, the movie state
        // otherwise (the arcade's order of the two texture writes there is not traced: st006/NOTES.md, open)
        ArcStageMovie.Attach(root.gameObject, dir, rends);
        ArcStageScreens.Attach(root.gameObject, dir, rends);
        ArcStageLasers.Attach(root.gameObject, dir);
        ArcStageEffects.Attach(root.gameObject, dir);   // effect gimmicks (type-4 rows: bubbles, confetti, sparklers, fog)
    }

    // Colour blend of a stage material: mad +0x1d is the row of the blend table 0x140724fb0 ({Op, Src, Dst}, D3D11; rows
    // notes/arcade_coverage/efx_rt/RUNTIME_render.md): 0 ADD(SRC_ALPHA, INV_SRC_ALPHA), 1 ADD(ONE, ZERO), 2 ADD(SRC_ALPHA, ONE),
    // 3 REV_SUBTRACT(SRC_ALPHA, ONE), 4 ADD(DEST_COLOR, ZERO), 5 ADD(ONE, SRC_ALPHA), 6 REV_SUBTRACT(ONE, SRC_ALPHA), 7 ADD(ONE, ONE).
    // Hooked (stghook mode 7, st112 on 1380): sky_grad_mt (row 4) draws DEST_COLOR / ZERO, the row-0 materials SRC_ALPHA /
    // INV_SRC_ALPHA. Before (arcstage.json v 1, no blendRow) every row but 1 was drawn as row 0: st112's sky gradient (row 4,
    // a multiply that darkens the sky towards the hills) became a grey band over the hills. The alpha channel keeps the factors
    // the port always used (SRC_ALPHA / INV_SRC_ALPHA when blended; the arcade's ADD(INV_DEST_ALPHA, ONE) alpha is not ported:
    // nothing here reads the target's alpha after the stage).
    static readonly int[,] BlendRows = {
        { (int)BlendOp.Add, (int)BlendMode.SrcAlpha, (int)BlendMode.OneMinusSrcAlpha },
        { (int)BlendOp.Add, (int)BlendMode.One, (int)BlendMode.Zero },
        { (int)BlendOp.Add, (int)BlendMode.SrcAlpha, (int)BlendMode.One },
        { (int)BlendOp.ReverseSubtract, (int)BlendMode.SrcAlpha, (int)BlendMode.One },
        { (int)BlendOp.Add, (int)BlendMode.DstColor, (int)BlendMode.Zero },
        { (int)BlendOp.Add, (int)BlendMode.One, (int)BlendMode.SrcAlpha },
        { (int)BlendOp.ReverseSubtract, (int)BlendMode.One, (int)BlendMode.SrcAlpha },
        { (int)BlendOp.Add, (int)BlendMode.One, (int)BlendMode.One } };
    static void SetBlend(Material m, bool blended, int row)
    {
        if (!blended || row < 0 || row >= BlendRows.GetLength(0)) row = blended ? 0 : 1;
        if (blended && row == 1) row = 0;   // a blended material on the opaque row: not in the data (census), kept as before
        m.SetFloat("_BlendOp", BlendRows[row, 0]); m.SetFloat("_SrcBlend", BlendRows[row, 1]); m.SetFloat("_DstBlend", BlendRows[row, 2]);
        m.SetFloat("_SrcBlendA", blended ? (float)BlendMode.SrcAlpha : (float)BlendMode.One);
        m.SetFloat("_DstBlendA", blended ? (float)BlendMode.OneMinusSrcAlpha : (float)BlendMode.Zero);
    }

    static string Arg(string n) { return ArcDance.Arg(n); }
    static Vector4 V(float[] a) { return a != null && a.Length >= 4 ? new Vector4(a[0], a[1], a[2], a[3]) : Vector4.zero; }
    // cull: back faces on the stored winding (hooked on 1430: D3D11_CULL_BACK, FrontCounterClockwise 0, at 3 s and 35 s), cull
    // none for the meshes marked dbl (above); test override -arcstagecull off|back|front (every mesh)
    static UnityEngine.Rendering.CullMode CullMode()
    {
        var a = Arg("-arcstagecull");
        return a == "off" ? UnityEngine.Rendering.CullMode.Off : a == "front" ? UnityEngine.Rendering.CullMode.Front : UnityEngine.Rendering.CullMode.Back;
    }

    // the donor stage: its model and effect under MainStage, the timeline's fx_* prefabs under Live; checked every frame (the
    // timeline's activation tracks may switch them back on)
    void Hide()
    {
        hidden.Clear();
        if (mainStage != null) foreach (Transform t in mainStage) hidden.Add(t.gameObject);
        if (live != null) foreach (Transform t in live) if (t.name.StartsWith("fx_")) hidden.Add(t.gameObject);
        switchedOff.Clear();
        foreach (var g in hidden) if (g != null && g.activeSelf) { g.SetActive(false); switchedOff.Add(g); }
    }

    float t0;
    // vTimeCount.x (water / sea scroll): seconds. Traced: 2def40 binds [this+0x58]+0x28+0x3dc = +0x404, 2dfe90 adds 1/60 per
    // frame from process start (hook mode3 on 1430: not reset at stage load), so its value at a song start is the time the exe
    // ran before it (menus); no song-fixed phase exists. Here the stage load is the origin. The add wraps the count into
    // [0, 100000] (2dfe90: while < 0 add 100000, while > 100000 add -100000; 752fe8 / 7530b4; np 12-08).
    void LateUpdate()
    {
        foreach (var g in hidden) if (g != null && g.activeSelf) g.SetActive(false);
        float t = Time.time - t0;
        while (t > 100000f) t -= 100000f;
        Shader.SetGlobalFloat("_StTime", t);
    }

    // program state beyond the ll3model base (ArcStage.shader _Prog / _Feat2 / _EnvMode, ArcStageWater.shader _Mode / _WFeat)
    static void SetProgram(Material m, Mat r, System.Func<string, bool, Texture2D> Tex, bool water)
    {
        if (water)
        {
            var nt = Tex(r.nrm, true); if (nt != null) m.SetTexture("_NrmTex", nt);
            var n2 = Tex(r.nrm2, true); if (n2 != null) m.SetTexture("_Nrm2Tex", n2);
            var st = Tex(r.spm, r.spmWrap != 0); if (st != null) m.SetTexture("_SpeTex", st);
            var mt = Tex(r.msk, r.mskWrap != 0); if (mt != null) m.SetTexture("_MskTex", mt);
            bool env = !string.IsNullOrEmpty(r.env) && m.GetTexture("_EnvArr") != null;
            m.SetFloat("_Mode", r.prog == "water" ? 0 : r.ps == "1011" && env ? 2 : 1);
            m.SetVector("_WFeat", new Vector4(st != null ? 1 : 0, mt != null ? 1 : 0, env ? 1 : 0, 0));
            m.SetVector("_Base", V(r.@base)); m.SetVector("_RimC", V(r.rimc)); m.SetVector("_RimP", V(r.rimp));
            m.SetVector("_NScr", V(r.nscr)); m.SetVector("_NScr2", V(r.nscr2)); m.SetVector("_MScr", V(r.mscr));
            m.SetVector("_NAdj", V(r.nadj)); m.SetVector("_NAdj2", V(r.nadj2)); m.SetVector("_CubeP", V(r.cubep)); m.SetVector("_CubeS", V(r.cubes));
            return;
        }
        // nopass: the exe's built-in default programs (hooked on 1900, stghook mode 4): ArcStage.shader _Prog 4
        float prog = r.prog == "monitor" ? 1 : r.prog == "nofog" ? 2 : r.prog == "fur" ? 3 : r.prog == "nopass" ? 4 : 0;
        m.SetFloat("_Prog", prog);
        if (prog == 3)
        {
            var ft = Tex(r.fur, r.furWrap != 0); if (ft != null) m.SetTexture("_FurTex", ft);
            m.SetFloat("_FurWrap", r.furWrap); m.SetVector("_FurP", V(r.furp)); m.SetVector("_FurVel", V(r.furv)); m.SetVector("_FurFs", V(r.furfs));
            return;
        }
        var sp = Tex(r.spm, r.spmWrap != 0); if (sp != null) m.SetTexture("_SpeTex", sp);
        var lm = Tex(r.lmp, r.lmpWrap != 0); if (lm != null) m.SetTexture("_LgtTex", lm);
        var sd = Tex(r.sdw, r.sdwWrap != 0); if (sd != null) m.SetTexture("_SdwTex", sd);
        var e2 = Tex(r.envt, r.envtWrap != 0); if (e2 != null) m.SetTexture("_EnvTex", e2);
        m.SetVector("_Feat2", new Vector4(sp != null ? 1 : 0, lm != null ? 1 : 0, r.rim, sd != null ? 1 : 0));
        m.SetVector("_Wrap2", new Vector4(r.spmWrap, r.lmpWrap, r.sdwWrap, r.envtWrap));
        m.SetFloat("_EnvMode", e2 != null && (r.envMode == 1 || r.envMode == 2) ? r.envMode : 0);
        m.SetVector("_RimC", V(r.rimc)); m.SetVector("_RimP", V(r.rimp));
    }

    void Clear() { foreach (var x in made) if (x != null) Destroy(x); made.Clear(); }
    // A Build that threw (user 12-09 audit, ship.md #2: a truncated lasers.json / screens.txt / movie.json / effects.json, or
    // any other damaged file of the stage): Hide() had already switched the donor stage off, and only the made objects went, so
    // the members danced in a void. The show and spot components it had added to the host (they point into the destroyed
    // root) and the post chain go too, and the donor stage is shown again: the MV plays on its normal stage. Only this path
    // re-shows: OnDestroy at the MV's end keeps the donor hidden as before.
    void Undo()
    {
        foreach (var s in GetComponents<ArcStageShow>()) Destroy(s);
        foreach (var s in GetComponents<ArcStageSpots>()) Destroy(s);
        ArcStagePost.Detach();
        Clear();
        foreach (var g in switchedOff) if (g != null && !g.activeSelf) g.SetActive(true);
        switchedOff.Clear(); hidden.Clear();   // LateUpdate must not hide them again before Destroy takes this component
    }
    void OnDestroy() { Clear(); ArcStagePost.Detach(); }
}
