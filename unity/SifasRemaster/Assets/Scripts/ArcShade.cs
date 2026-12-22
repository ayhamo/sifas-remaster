// Arcade costume shading (notes/arcade_shading/README.md, arcade coverage item 13): HD arcade outfit meshes drawn with the
// arcade's own model shader (Hidden/SifasMV/ArcMember, a port of ll3.exe's ll3model pixel programs) instead of the SIFAS
// member material. ON for every arcade outfit (user 2026-11-30); -arcshading 0 turns it off for A/B tests.
// Off (-arcshading 0), nothing here runs: ArcHd builds the outfits with the SIFAS member material.
// Data (hd_chars/scripts/arcshade.py): <outfit>/arcshade.json + arcshade.bin, in a song's hd folder <arch name>.arcshade.json / .bin (per .arch mesh: feature digits, mad states,
// params, pass textures, tangents for normal maps) and ArcadeOutfits/arcshade_lights.json (per stage the character lights,
// per song the stage). Light choice: the arcade stage being played (-arcstage / Custom Stage, ArcStageModel.On), else the song's
// fixed arcade stage when the inventory names one, else the rig most stages share ("default"); -arcshadestage stNNN picks one
// by hand.
// Light mask unverified (H1): the character draws are taken to use light group 2 (FUN_14011e0f0(..., 2), the HL_mt path);
// the per-draw mask match has not been checked against a constant buffer dump of the running game.
// Lightmap mode 2 (feature digit C = 2, "gMeshDir" programs): the normal is one world direction per member and frame,
// ArcMeshDir below (FUN_1400d26f0: normalized local Y axes of Bip001_Head and Bip001_Hips, weight 1 each, table 0x72ae50,
// minus half the scene's first directional light, normalized; copied to the pixel constant buffer $Globals[0] by
// FUN_1400d2af0). Fur (materials with fur_simple passes instead of ll3model, coverage item 14): Hidden/SifasMV/ArcFur, shell
// heights from arcshade.bin "FUR1" into uv channel 2, vVsFurVelocity from ArcFurVel below. Left on the SIFAS material:
// meshes with neither pass, fur meshes of folders exported before FUR1, mode-2 meshes whose lightmap is in no pack, and
// mode-2 meshes when arcshade_lights.json has no "md" (exported before it). The whole outfit stays on the SIFAS materials
// when arcshade.json has no meshes or arcshade_lights.json gives no usable stage; one record that does not read keeps its mesh.
using System.Collections.Generic;
using System.IO;
using UnityEngine;

public static class ArcShade
{
    static bool argRead; static bool? arg, logged;
    // Always on (user 2026-11-30: arcade outfits use the arcade shading, no option); -arcshading 0 turns it off (A/B tests).
    public static bool On
    {
        get
        {
            if (!argRead) { argRead = true; var a = CmdArgs.Value("-arcshading"); if (a != null) arg = a == "1"; }
            bool v = arg ?? true;
            if (logged != v) { logged = v; Debug.Log("[ARCSHADE] arcade costume shading " + (v ? "on" : "off")); }
            return v;
        }
    }

    [System.Serializable] class Rec
    {
        public string name, mat, sh, b1c, sdw, spe, lgt, nrm, msk, env, cell, fur, fmap, fadr;
        public int m8, mC, v10, type, dbl;   // dbl: BML MESH byte +0x5e set, the arcade draws the mesh with cull NONE (arcshade.py)
        public float[] mod, spec, emis, rimc, rimp, test, envc, furp, fsfur;
    }
    [System.Serializable] class RecFile { public int v; public Rec[] meshes; }
    [System.Serializable] class Song { public int live, music; public string stage; }

    static Shader shader;
    static readonly int[] DirId = { Shader.PropertyToID("_ArcDir0"), Shader.PropertyToID("_ArcDir1"), Shader.PropertyToID("_ArcDir2") };
    static readonly int[] ColId = { Shader.PropertyToID("_ArcCol0"), Shader.PropertyToID("_ArcCol1"), Shader.PropertyToID("_ArcCol2") };

    // the members' renderers of one outfit: index = .arch mesh index. Materials and textures made here go to made (ArcHd
    // destroys them with the outfit).
    public static void Apply(string dir, List<KeyValuePair<int, Renderer>> rends, int slotNo, List<Object> made, string stem = "arcshade", bool headArc = true, Transform slot = null, Transform root = null)
    {
        if (shader == null) shader = Resources.Load<Shader>("Shaders/ArcMember") ?? Shader.Find("Hidden/SifasMV/ArcMember");
        if (shader == null || !shader.isSupported) { Debug.LogError("[ARCSHADE] no usable ArcMember shader, SIFAS materials kept"); return; }
        var jf = Path.Combine(dir, stem + ".json");
        if (!File.Exists(jf)) { Debug.LogWarning("[ARCSHADE] member " + slotNo + ": no " + jf + " (re-export with arcshade.py), SIFAS materials kept"); return; }
        RecFile rf;
        try { rf = JsonUtility.FromJson<RecFile>(File.ReadAllText(jf)); }
        catch (System.Exception e) { Debug.LogError("[ARCSHADE] " + jf + ": " + e.Message + ", SIFAS materials kept"); return; }
        // an empty file gives null, a file without "meshes" a null list (hd audit 2026-11-30 #5: both threw below)
        if (rf == null || rf.meshes == null) { Debug.LogError("[ARCSHADE] member " + slotNo + ": " + jf + " has no meshes (re-export with arcshade.py), SIFAS materials kept"); return; }
        // no usable character lights: every ArcMember pixel would be black (ambient 0, light colours 0), so nothing is replaced
        // (hd audit 2026-11-30 #3: the outfits drew black)
        if (!SetLights()) { Debug.LogError("[ARCSHADE] member " + slotNo + ": no character lights (" + Path.Combine(ArcHd.OutfitDir, "arcshade_lights.json") + "), SIFAS materials kept"); return; }
        float[][] furH;
        var tan = ReadTangents(Path.Combine(dir, stem + ".bin"), rf.meshes.Length, out furH);
        var texs = new Dictionary<string, Texture2D>();
        int done = 0, kept = 0, md = 0, nfur = 0;
        var mdMats = new List<Material>();
        var furMats = new List<Material>();
        if (furShader == null) furShader = Resources.Load<Shader>("Shaders/ArcFur") ?? Shader.Find("Hidden/SifasMV/ArcFur");
        // the per-member gMeshDir (on the outfit root, destroyed with it); none: mode-2 meshes stay on SIFAS
        var mdHost = meshDirLight != null ? ArcMeshDir.For(rends, slotNo) : null;
        // SIFAS head on arcade body (user report 12-21): sample the SIFAS head's skin RGB once per member so body skin meshes
        // match the SIFAS face instead of picking up warm arcade directional tint + a different base skin tone.
        Color sifSkin = Color.clear;
        if (!headArc && slot != null) sifSkin = SampleSifHeadSkin(slot, root);
        // the materials go on only after every record was read, and a record that does not read (a non-hex "b1c", ...) keeps
        // its mesh on the SIFAS material: no error here drops the outfit or leaves it half replaced
        var assign = new List<KeyValuePair<Renderer, Material>>();
        foreach (var kv in rends)
        {
            int i = kv.Key; var rend = kv.Value;
            if (i >= rf.meshes.Length || rend == null || rf.meshes[i] == null) { kept++; continue; }
            var r = rf.meshes[i];
            try
            {
                if (string.IsNullOrEmpty(r.sh) && !string.IsNullOrEmpty(r.fur))
                {
                    var fm = Fur(r, rend, furH != null && i < furH.Length ? furH[i] : null, dir, texs, made);
                    if (fm != null) SifLight.Follow(rend.sharedMaterial, fm);
                    if (fm != null) { assign.Add(new KeyValuePair<Renderer, Material>(rend, fm)); furMats.Add(fm); nfur++; done++; ListRank(r, rend, i); } else kept++;
                    continue;
                }
                if (string.IsNullOrEmpty(r.sh) || r.sh.Length != 8) { kept++; continue; }
                // mode 2: its normal is gMeshDir; without the first-light direction or the lightmap it stays on SIFAS
                if (r.sh[2] == '2' && (mdHost == null || string.IsNullOrEmpty(r.lgt))) { kept++; continue; }
                var m = new Material(shader) { name = "ArcMember_" + r.mat };
                made.Add(m);
                // a feature whose texture is in no pack (arcshade.py "missing texture", 3 % of the outfits) is off for the mesh
                var sh = r.sh.ToCharArray();
                string[] slotTex = { r.spe, r.nrm, r.lgt, r.cell, r.env, null, r.msk, r.sdw };
                for (int k = 0; k < 8; k++) if (slotTex[k] != null && sh[k] != '0' && string.IsNullOrEmpty(slotTex[k])) sh[k] = '0';
                r.sh = new string(sh);
                // feature digits ABCDEFGH
                m.SetVector("_FeatA", new Vector4(D(r.sh, 0), D(r.sh, 1), D(r.sh, 2), D(r.sh, 3)));
                m.SetVector("_FeatB", new Vector4(D(r.sh, 4), D(r.sh, 5), D(r.sh, 6), D(r.sh, 7)));
                m.SetFloat("_Lit", (r.v10 & 0x10) != 0 ? 1f : 0f);   // mad 0x10 lighting: key 0x10 (lit) or 0 programs
                m.SetVector("_Spec", V4(r.spec)); m.SetVector("_Emis", V4(r.emis)); m.SetVector("_RimC", V4(r.rimc));
                m.SetVector("_RimP", V4(r.rimp)); m.SetVector("_Test", V4(r.test)); m.SetVector("_EnvC", V4(r.envc));
                m.SetVector("_Mod", V4(r.mod));
                // mad state (FUN_140341140): +0x1d == 1 blend off, else mode 0 = SRC_ALPHA / INV_SRC_ALPHA; v10 0x4 depth write;
                // v10 0x8 alpha test, function GREATER (+0x1f 6), reference byte +0x1e; type +0x28: 0 opaque, 1 alpha test, 2 blended
                int b1d = Hex(r.b1c, 1), aref = Hex(r.b1c, 2);
                bool blend = b1d != 1;
                m.SetFloat("_SrcBlend", blend ? (float)UnityEngine.Rendering.BlendMode.SrcAlpha : (float)UnityEngine.Rendering.BlendMode.One);
                m.SetFloat("_DstBlend", blend ? (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha : (float)UnityEngine.Rendering.BlendMode.Zero);
                m.SetFloat("_ZWrite", (r.v10 & 0x4) != 0 ? 1f : 0f);
                m.SetFloat("_AlphaTest", (r.v10 & 0x8) != 0 ? 1f : 0f);
                m.SetFloat("_Cutoff", aref / 255f);
                // the arcade's colour-pass cull per mesh (FUN_140321c10: runtime mesh +0x18 = (BML MESH +0x5e == 0), 0 NONE / 1 BACK;
                // outol hook 90001: cull NONE on the double-sided member meshes): the inner faces of puff sleeves and folds are drawn
                // and hide the outline behind them (the stray strokes, round3/outline_fix.md "Unresolved" 1). Data
                // without "dbl" reads 0 (Back)
                m.SetFloat("_Cull", (float)(r.dbl != 0 ?UnityEngine.Rendering.CullMode.Off : UnityEngine.Rendering.CullMode.Back));
                var old = rend.sharedMaterial;
                SifLight.Follow(old, m);
                if (!headArc && IsBodySkinMesh(r))
                {
                    Vector3 gain = Vector3.one;
                    if (sifSkin.a > 0.5f && old != null && old.mainTexture != null)
                    {
                        var arcSkin = SampleSkinRgb(old.mainTexture);
                        if (arcSkin.a > 0.5f)
                        {
                            gain = new Vector3(
                                Mathf.Clamp(sifSkin.r / Mathf.Max(arcSkin.r, 0.05f), 0.72f, 1.38f),
                                Mathf.Clamp(sifSkin.g / Mathf.Max(arcSkin.g, 0.05f), 0.72f, 1.38f),
                                Mathf.Clamp(sifSkin.b / Mathf.Max(arcSkin.b, 0.05f), 0.72f, 1.38f));
                        }
                    }
                    m.SetVector("_SifSkinMatch", new Vector4(gain.x, gain.y, gain.z, 1f));
                }
                m.renderQueue = r.type == 2 ? 3000 : r.type == 1 ? 2450 : (old != null ? old.renderQueue : 2000);
                if (r.type == 2) m.SetOverrideTag("RenderType", "Transparent");
                Tex(m, "_SdwTex", dir, r.sdw, D(r.sh, 7) > 0, texs, made);
                Tex(m, "_SpeTex", dir, r.spe, D(r.sh, 0) > 0, texs, made);
                Tex(m, "_LgtTex", dir, r.lgt, D(r.sh, 2) > 0, texs, made);
                Tex(m, "_NrmTex", dir, r.nrm, D(r.sh, 1) > 0, texs, made);
                Tex(m, "_MskTex", dir, r.msk, D(r.sh, 6) > 0, texs, made);
                Tex(m, "_EnvTex", dir, r.env, D(r.sh, 4) > 0, texs, made);
                Tex(m, "_CellTex", dir, r.cell, D(r.sh, 3) > 0, texs, made);
                if (D(r.sh, 1) > 0)
                {
                    var mesh = rend is SkinnedMeshRenderer ? ((SkinnedMeshRenderer)rend).sharedMesh : rend.GetComponent<MeshFilter>()?.sharedMesh;
                    if (mesh != null && tan != null && i < tan.Length && tan[i] != null && tan[i].Length == mesh.vertexCount) mesh.tangents = tan[i];
                    else { m.SetVector("_FeatA", new Vector4(D(r.sh, 0), 0f, D(r.sh, 2), D(r.sh, 3))); Debug.LogWarning("[ARCSHADE] " + r.name + ": no tangents, normal map off"); }
                }
                assign.Add(new KeyValuePair<Renderer, Material>(rend, m));
                ListRank(r, rend, i);
                ArcStageDress.Register(Path.GetFileName(dir), r.mat, m);   // dress event fade (switch -arcstage; else nothing)
                if (r.sh[2] == '2') { mdMats.Add(m); md++; }
                done++;
            }
            catch (System.Exception e) { Debug.LogError("[ARCSHADE] member " + slotNo + " " + r.name + ": " + e.GetType().Name + ": " + e.Message + ", kept on the SIFAS material"); kept++; }
        }
        foreach (var a in assign) { var ms = a.Key.sharedMaterials; ms[0] = a.Value; a.Key.sharedMaterials = ms; }   // an arcade outline (second material) stays
        if (mdHost != null) mdHost.mats = mdMats.ToArray();
        if (furMats.Count > 0) { var fv = ArcFurVel.For(rends, slotNo); if (fv != null) fv.mats = furMats.ToArray(); }
        Debug.Log("[ARCSHADE] member " + slotNo + " " + Path.GetFileName(dir) + ": arcade shading on " + done + " meshes (" + md + " lightmap mode 2, " + nfur + " fur_simple), " + kept + " kept on the SIFAS material (no ll3model / fur pass, no lightmap), stage lights " + lightStage);
    }

    static readonly Dictionary<int, Color> skinRgbCache = new Dictionary<int, Color>();

    static bool IsBodySkinMesh(Rec r)
    {
        var n = (r.name ?? "").ToLowerInvariant();
        if (n.Contains("body")) return true;
        var sdw = (r.sdw ?? "").ToLowerInvariant();
        if (sdw.Contains("body_sdw") && !n.Contains("acce") && !n.Contains("tops") && !n.Contains("btms") && !n.Contains("ribbon") && !n.Contains("frill"))
            if (n.Contains("leg") || n.Contains("arm") || n.Contains("hand") || n.Contains("foot") || n.Contains("neck") || n.Contains("skin")) return true;
        return false;
    }

    static Color SampleSifHeadSkin(Transform slot, Transform root)
    {
        foreach (var r in slot.GetComponentsInChildren<Renderer>(true))
        {
            if (r == null || (root != null && r.transform.IsChildOf(root))) continue;
            var rn = r.name.ToLowerInvariant();
            bool isFace = rn.Contains("face") || rn.Contains("head");
            foreach (var m in r.sharedMaterials)
            {
                if (m == null || m.mainTexture == null) continue;
                var mn = m.name.ToLowerInvariant();
                if (!isFace && !mn.Contains("_head") && !mn.Contains("face")) continue;
                if (mn.Contains("eye") || mn.Contains("hair") || mn.Contains("shadow")) continue;
                var c = SampleSkinRgb(m.mainTexture);
                if (c.a > 0.5f) return c;
            }
        }
        return Color.clear;
    }

    static Color SampleSkinRgb(Texture tex)
    {
        if (tex == null) return Color.clear;
        int id = tex.GetInstanceID();
        Color cached;
        if (skinRgbCache.TryGetValue(id, out cached)) return cached;
        const int N = 64;
        var rt = RenderTexture.GetTemporary(N, N, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        var prev = RenderTexture.active;
        Texture2D tmp = null;
        try
        {
            Graphics.Blit(tex, rt);
            RenderTexture.active = rt;
            tmp = new Texture2D(N, N, TextureFormat.RGBA32, false, false);
            tmp.ReadPixels(new Rect(0, 0, N, N), 0, 0, false);
            var px = tmp.GetPixels32();
            var rs = new List<byte>(px.Length); var gs = new List<byte>(px.Length); var bs = new List<byte>(px.Length);
            for (int k = 0; k < px.Length; k++)
            {
                byte r = px[k].r, g = px[k].g, b = px[k].b;
                // light warm skin pixels; exclude dark hair/outlines, pure white eyes/teeth, and saturated clothing
                if (r < 175 || g < 130 || b < 110) continue;
                if (r > 246 && g > 246 && b > 246) continue;
                if (r < g || r - b > 85) continue;
                rs.Add(r); gs.Add(g); bs.Add(b);
            }
            if (rs.Count < 16) { skinRgbCache[id] = Color.clear; return Color.clear; }
            rs.Sort(); gs.Sort(); bs.Sort();
            int mid = rs.Count / 2;
            var col = new Color(rs[mid] / 255f, gs[mid] / 255f, bs[mid] / 255f, 1f);
            skinRgbCache[id] = col;
            return col;
        }
        catch { return Color.clear; }
        finally
        {
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);
            if (tmp != null) Object.Destroy(tmp);
        }
    }

    static Shader furShader;
    static readonly int FurVelId = Shader.PropertyToID("_FurVel");

    // fur_simple (ArcFur.shader): the shell height h per vertex goes to TEXCOORD2 (uv channel 2) of the outfit's own mesh
    // (ArcHd made it for this outfit). Mad state as ArcMember (every fur material: v10 0x117 = the default 0x17 + 0x100:
    // depth write, lighting, no alpha test; +0x1d 0 = SRC_ALPHA / INV_SRC_ALPHA; type 2 = blended, queue 3000).
    static Material Fur(Rec r, Renderer rend, float[] h, string dir, Dictionary<string, Texture2D> texs, List<Object> made)
    {
        if (furShader == null || !furShader.isSupported) { Debug.LogError("[ARCSHADE] no usable ArcFur shader, " + r.name + " kept on the SIFAS material"); return null; }
        var mesh = rend is SkinnedMeshRenderer ? ((SkinnedMeshRenderer)rend).sharedMesh : rend.GetComponent<MeshFilter>()?.sharedMesh;
        if (mesh == null || h == null || h.Length != mesh.vertexCount || r.fur == null || r.fur.Length != 5)
        { Debug.LogWarning("[ARCSHADE] " + r.name + ": no fur shell heights for its " + (mesh != null ? mesh.vertexCount : 0) + " vertices, kept on the SIFAS material"); return null; }
        var uv = new List<Vector2>(h.Length); foreach (var x in h) uv.Add(new Vector2(x, 0f));
        mesh.SetUVs(2, uv);
        var m = new Material(furShader) { name = "ArcFur_" + r.mat };
        made.Add(m);
        bool sdw = r.fur[4] == '1' && !string.IsNullOrEmpty(r.sdw), toon = r.fur[2] == '1' && !string.IsNullOrEmpty(r.cell);
        m.SetVector("_FurFeat", new Vector4(sdw ? 1f : 0f, toon ? 1f : 0f, 0f, 0f));
        m.SetVector("_FurP", V4(r.furp)); m.SetVector("_FurFs", V4(r.fsfur)); m.SetVector("_Spec", V4(r.spec)); m.SetVector("_Mod", V4(r.mod));
        m.SetVector(FurVelId, Vector4.zero);
        m.SetFloat("_Lit", (r.v10 & 0x10) != 0 ? 1f : 0f);
        int b1d = Hex(r.b1c, 1);
        bool blend = b1d != 1;
        m.SetFloat("_SrcBlend", blend ? (float)UnityEngine.Rendering.BlendMode.SrcAlpha : (float)UnityEngine.Rendering.BlendMode.One);
        m.SetFloat("_DstBlend", blend ? (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha : (float)UnityEngine.Rendering.BlendMode.Zero);
        m.SetFloat("_ZWrite", (r.v10 & 0x4) != 0 ? 1f : 0f);
        m.SetFloat("_Cull", (float)UnityEngine.Rendering.CullMode.Back);
        var old = rend.sharedMaterial;
        m.renderQueue = r.type == 2 ? 3000 : r.type == 1 ? 2450 : (old != null ? old.renderQueue : 2000);
        Tex(m, "_FurTex", dir, r.fmap, true, texs, made);
        Tex(m, "_SdwTex", dir, r.sdw, sdw, texs, made);
        Tex(m, "_CellTex", dir, r.cell, toon, texs, made);
        return m;   // put on by Apply with the others
    }

    // a type-2 (list 1) mesh's place in the member's draw list (ArcStageOrder, "A member's list 1"): key = material prio << 8 |
    // node prio, prio = .mad +0x1c (b1c byte 0) when m8 bit 0x20 (341140 -> material +0x85), else 128; node prio 128 (no outfit
    // pack has a node prio entry on a drawn node, sortcensus.txt); ties in .arch mesh order (= DRAW order). Sorted once (344a80).
    static void ListRank(Rec r, Renderer rend, int meshIndex)
    {
        if (r.type != 2) return;
        int prio = (r.m8 & 0x20) != 0 ? Hex(r.b1c, 0) : 128;
        ArcStageOrder.SetListRank(rend, prio << 8 | 128, meshIndex);
    }

    static float D(string sh, int k) { return sh[k] - '0'; }
    static int Hex(string s, int k) { return s != null && s.Length >= 2 * k + 2 ? System.Convert.ToInt32(s.Substring(2 * k, 2), 16) : 0; }
    static Vector4 V4(float[] a) { return a != null && a.Length >= 4 ? new Vector4(a[0], a[1], a[2], a[3]) : Vector4.zero; }

    static void Tex(Material m, string prop, string dir, string name, bool used, Dictionary<string, Texture2D> cache, List<Object> made)
    {
        if (!used || string.IsNullOrEmpty(name)) return;
        Texture2D t;
        if (!cache.TryGetValue(name, out t))
        {
            var p = Path.Combine(dir, name);
            if (!File.Exists(p)) { var s = Path.Combine(Path.Combine(Path.GetDirectoryName(dir), "_shared"), name); if (File.Exists(s)) p = s; }
            if (File.Exists(p))
            {
                t = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = name };
                if (t.LoadImage(File.ReadAllBytes(p), true)) { t.wrapMode = TextureWrapMode.Clamp; t.filterMode = FilterMode.Trilinear; made.Add(t); }
                else { Object.Destroy(t); t = null; Debug.LogError("[ARCSHADE] texture " + p + " not readable"); }
            }
            else Debug.LogError("[ARCSHADE] no texture " + name + " in " + dir + " or _shared");
            cache[name] = t;
        }
        if (t != null) m.SetTexture(prop, t);
    }

    // "ASB1" tangents, then (arcshade.py with fur) "FUR1": per mesh the fur shell height of every vertex
    static Vector4[][] ReadTangents(string f, int n, out float[][] furH)
    {
        furH = null;
        if (!File.Exists(f)) return null;
        try
        {
            using (var r = new BinaryReader(File.OpenRead(f)))
            {
                if (new string(r.ReadChars(4)) != "ASB1" || r.ReadInt32() != n) { Debug.LogError("[ARCSHADE] " + f + " does not match arcshade.json"); return null; }
                var res = new Vector4[n][];
                for (int i = 0; i < n; i++)
                {
                    int nt = r.ReadInt32(); if (nt == 0) continue;
                    // a cut file: ReadBytes returns what is left, which zero-filled the tail of the last mesh's tangents
                    if (nt < 0 || 16L * nt > r.BaseStream.Length - r.BaseStream.Position) { Debug.LogError("[ARCSHADE] " + f + ": truncated, normal maps off"); return null; }
                    var b = r.ReadBytes(nt * 16); var fl = new float[nt * 4]; System.Buffer.BlockCopy(b, 0, fl, 0, b.Length);
                    var t = new Vector4[nt]; for (int k = 0; k < nt; k++) t[k] = new Vector4(fl[4 * k], fl[4 * k + 1], fl[4 * k + 2], fl[4 * k + 3]);
                    res[i] = t;
                }
                if (r.BaseStream.Position + 8 <= r.BaseStream.Length)
                {
                    if (new string(r.ReadChars(4)) != "FUR1" || r.ReadInt32() != n) Debug.LogError("[ARCSHADE] " + f + ": fur section does not match arcshade.json");
                    else
                    {
                        furH = new float[n][];
                        for (int i = 0; i < n; i++)
                        {
                            int nh = r.ReadInt32(); if (nh == 0) continue;
                            if (nh < 0 || 4L * nh > r.BaseStream.Length - r.BaseStream.Position) { Debug.LogError("[ARCSHADE] " + f + ": fur section truncated, fur kept on the SIFAS material"); furH = null; break; }
                            var b = r.ReadBytes(nh * 4); var h = new float[nh]; System.Buffer.BlockCopy(b, 0, h, 0, b.Length);
                            furH[i] = h;
                        }
                    }
                }
                return res;
            }
        }
        catch (System.Exception e) { Debug.LogError("[ARCSHADE] " + f + " not readable: " + e.Message); return null; }
    }

    // ---- lights: ArcadeOutfits/arcshade_lights.json, chosen once per song
    [System.Serializable] class LightFile { public int v; public string @default; public Song[] songs; }   // stages: ParseStage
    static string lightStage, lightReq; static int lightLive = int.MinValue; static bool lightsOk;
    internal static Vector3? meshDirLight;   // Unity world direction the stage's first directional light travels (gMeshDir)

    // false: no usable stage (file missing or unreadable, neither the chosen stage nor the default in it); Apply then keeps the
    // SIFAS materials. Chosen once per song, the failure too.
    static bool SetLights()
    {
        var req = ArcStageModel.On ? ArcStageModel.Requested : "";   // the same live replayed on another arcade stage: chosen again
        if (lightLive == ArcDance.LiveId && lightReq == req && lightStage != null) return lightsOk;
        skinRgbCache.Clear();
        lightLive = ArcDance.LiveId; lightReq = req;
        var f = Path.Combine(ArcHd.OutfitDir, "arcshade_lights.json");
        string stage = null; float[] amb = null, md = null; var dirs = new List<float[]>();
        try
        {
            // JsonUtility cannot read nested arrays: the file is small, its "dirs" rows are read with a plain scan
            var txt = File.ReadAllText(f);
            var lf = JsonUtility.FromJson<LightFile>(txt);
            stage = CmdArgs.Value("-arcshadestage");
            // an arcade stage plays (-arcstage / Custom Stage): its own lights. The arcade loads light_data.lgt of the stage it
            // plays on (FUN_14025f570 from the stage file, FUN_14011d0f0 per record) and lights the characters with it, whichever
            // stage the player picked; the song table below only stands in when the stage is the borrowed SIFAS one (no lgt).
            if (stage == null && ArcStageModel.On) stage = ArcStageModel.Requested;
            if (stage == null && lf.songs != null)
            {
                int music = MusicId();
                foreach (var s in lf.songs) if ((s.live != 0 && s.live == ArcDance.LiveId) || (music > 0 && s.music == music)) { stage = s.stage; break; }
            }
            if (stage == null) stage = lf.@default;
            ParseStage(txt, stage, out amb, dirs, out md);
            if (amb == null) { Debug.LogWarning("[ARCSHADE] stage " + stage + " not in " + f + ", default " + lf.@default); stage = lf.@default; ParseStage(txt, stage, out amb, dirs, out md); }
        }
        catch (System.Exception e) { Debug.LogError("[ARCSHADE] " + f + " not readable: " + e.Message); amb = null; }
        lightsOk = amb != null;
        if (amb == null) { amb = new float[] { 0f, 0f, 0f }; stage = "none"; }
        lightStage = stage;
        // gMeshDir's light: the stage's first directional light (any group; all zero = the stage has none, the arcade then adds
        // nothing: FUN_14011d570 finds no light)
        meshDirLight = md != null && md.Length == 3 ? new Vector3(md[0], md[1], md[2]) : (Vector3?)null;
        if (meshDirLight == null && lightsOk) Debug.LogWarning("[ARCSHADE] " + f + " has no \"md\" (re-export with arcshade.py lights): lightmap mode-2 meshes stay on the SIFAS material");
        Shader.SetGlobalVector("_ArcAmb", new Vector4(amb[0], amb[1], amb[2], 1f));   // vAmbientColor, alpha 1
        Shader.SetGlobalVector("_ArcProg", new Vector4(1f, 1f, 0f, 0f));   // gProgramParam at dimmer g = 1 (x: HL_mt g(1-v)+v, v = 0)
        for (int k = 0; k < 3; k++)
        {
            var d = k < dirs.Count ? dirs[k] : null;
            Shader.SetGlobalVector(DirId[k], d != null ? new Vector4(d[0], d[1], d[2], 0f) : new Vector4(0f, -1f, 0f, 0f));
            Shader.SetGlobalVector(ColId[k], d != null ? new Vector4(d[3], d[4], d[5], 1f) : Vector4.zero);   // unused slots: colour 0
        }
        Debug.Log("[ARCSHADE] live " + ArcDance.LiveId + ": character lights of " + stage + " (ambient " + amb[0] + " " + amb[1] + " " + amb[2] + ", " + dirs.Count + " directional)");
        return lightsOk;
    }

    // the arcade music id of the song: the <music>.arcc file name in Arcade/<live id>
    static int MusicId()
    {
        try
        {
            var d = ArcDance.DanceDir;
            if (string.IsNullOrEmpty(d) || !Directory.Exists(d)) return 0;
            foreach (var p in Directory.GetFiles(d, "*.arcc")) { int m; if (int.TryParse(Path.GetFileNameWithoutExtension(p), out m)) return m; }
        }
        catch (System.Exception) { }
        return 0;
    }

    // the stage's first character directional light (Unity axes): the shadow light of ArcShadow (hooked on st006: the ShadowCaster
    // entry's light, [[b4cdc8] + 0x2d8][entry + 0xc] +0x28, is this light, arcade (0.150, -0.5, -0.853))
    internal static bool CharLight0(string stage, out Vector3 dir)
    {
        dir = Vector3.down;
        try
        {
            float[] amb, md; var dirs = new List<float[]>();
            ParseStage(File.ReadAllText(Path.Combine(ArcHd.OutfitDir, "arcshade_lights.json")), stage, out amb, dirs, out md);
            if (dirs.Count == 0) return false;
            dir = new Vector3(dirs[0][0], dirs[0][1], dirs[0][2]);
            return dir.sqrMagnitude > 1e-8f;
        }
        catch (System.Exception) { return false; }
    }

    // the stage's character rig (arcshade_lights.json, Unity axes): ambient and the first two directional lights (direction the
    // light travels, colour); a missing second light is black. For the shadow receive layer on SIFAS outfits (MemberShadowRecv)
    internal static bool CharRig(string stage, out Vector3 amb, out Vector3 dir0, out Vector3 col0, out Vector3 dir1, out Vector3 col1)
    {
        amb = col0 = col1 = Vector3.zero; dir0 = dir1 = Vector3.down;
        try
        {
            float[] a, md; var dirs = new List<float[]>();
            ParseStage(File.ReadAllText(Path.Combine(ArcHd.OutfitDir, "arcshade_lights.json")), stage, out a, dirs, out md);
            if (a == null || dirs.Count == 0) return false;
            amb = new Vector3(a[0], a[1], a[2]);
            dir0 = new Vector3(dirs[0][0], dirs[0][1], dirs[0][2]); col0 = new Vector3(dirs[0][3], dirs[0][4], dirs[0][5]);
            if (dirs.Count > 1) { dir1 = new Vector3(dirs[1][0], dirs[1][1], dirs[1][2]); col1 = new Vector3(dirs[1][3], dirs[1][4], dirs[1][5]); }
            return dir0.sqrMagnitude > 1e-8f;
        }
        catch (System.Exception) { return false; }
    }

    // "id": "<stage>" ... "amb": [r, g, b], "dirs": [[x, y, z, r, g, b], ...], "md": [x, y, z] of one stage block
    static void ParseStage(string txt, string stage, out float[] amb, List<float[]> dirs, out float[] md)
    {
        amb = null; md = null; dirs.Clear();
        int k = txt.IndexOf("\"id\": \"" + stage + "\"", System.StringComparison.Ordinal);
        if (k < 0) return;
        int end = txt.IndexOf("\"id\":", k + 6, System.StringComparison.Ordinal); if (end < 0) end = txt.Length;
        var blk = txt.Substring(k, end - k);
        int a = blk.IndexOf("\"amb\"", System.StringComparison.Ordinal), di = blk.IndexOf("\"dirs\"", System.StringComparison.Ordinal);
        if (a < 0 || di < 0) return;
        amb = Nums(blk.Substring(a, di - a));
        if (amb.Length < 3) { amb = null; return; }   // a short "amb": the stage is not usable (SetLights: the default, else none)
        var rows = blk.Substring(di + 6);
        int depth = 0, start = -1;
        for (int i = 0; i < rows.Length; i++)
        {
            char c = rows[i];
            if (c == '[') { depth++; if (depth == 2) start = i; }
            else if (c == ']') { if (depth == 2 && start >= 0) { var v = Nums(rows.Substring(start, i - start + 1)); if (v.Length == 6) dirs.Add(v); } depth--; if (depth == 0) break; }
        }
        int mi = blk.IndexOf("\"md\"", System.StringComparison.Ordinal);
        if (mi >= 0) { int e = blk.IndexOf(']', mi); if (e > mi) md = Nums(blk.Substring(mi + 4, e - mi - 3)); }
    }

    static float[] Nums(string s)
    {
        var res = new List<float>(); var cur = new System.Text.StringBuilder();
        foreach (char c in s + " ")
        {
            if (char.IsDigit(c) || c == '-' || c == '.' || c == 'e' || c == 'E' || c == '+') cur.Append(c);
            else if (cur.Length > 0) { float f; if (float.TryParse(cur.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out f)) res.Add(f); cur.Length = 0; }
        }
        return res.ToArray();
    }
}

// gMeshDir of one member (lightmap mode 2), every frame after the outfit's nodes are posed (ArcHdLate: order 10).
// FUN_1400d26f0 (per character, FUN_1400c6fa0 -> FUN_1400d2540): for each entry {node, weight} of table 0x72ae50
// ((5, 1.0) = Bip001_Head, (1, 1.0) = Bip001_Hips: the +0x4164 node table filled by name, FUN_1400d3500) add weight x the
// normalized row 1 of the node's world matrix (its local Y axis); then, when the scene has a light (FUN_14011d570: first
// directional), add -0.5 x its direction; normalize, w = 0. The arcade Y axis is Unity -Z here (hd_export: (x, y, z) ->
// (-x, z, -y)), so the local Y axis in Unity world = rotation * (0, 0, -1). The pixel programs take it to view space with the
// view matrix (a world direction): the materials get it in world space, as ArcMember works.
[DefaultExecutionOrder(3000)]
public class ArcMeshDir : MonoBehaviour
{
    internal Material[] mats;
    Transform head, hips;
    static readonly int Id = Shader.PropertyToID("_MeshDir");

    internal static ArcMeshDir For(List<KeyValuePair<int, Renderer>> rends, int slotNo)
    {
        Transform root = null;
        foreach (var kv in rends)
        {
            if (kv.Value == null) continue;
            for (var t = kv.Value.transform; t != null; t = t.parent) if (t.name.StartsWith("ArcHD_")) { root = t; break; }
            if (root != null) break;
        }
        if (root == null) { Debug.LogWarning("[ARCSHADE] member " + slotNo + ": no outfit root, lightmap mode-2 meshes stay on the SIFAS material"); return null; }
        Transform head = null, hips = null;
        foreach (var t in root.GetComponentsInChildren<Transform>(true))
        {
            if (head == null && t.name == "Bip001_Head") head = t;
            if (hips == null && t.name == "Bip001_Hips") hips = t;
        }
        if (head == null || hips == null) { Debug.LogWarning("[ARCSHADE] member " + slotNo + ": no Bip001_Head / Bip001_Hips node, lightmap mode-2 meshes stay on the SIFAS material"); return null; }
        var c = root.gameObject.AddComponent<ArcMeshDir>(); c.head = head; c.hips = hips;
        return c;
    }

    void LateUpdate()
    {
        if (mats == null || mats.Length == 0 || head == null || hips == null) return;
        var v = (head.rotation * new Vector3(0f, 0f, -1f)).normalized + (hips.rotation * new Vector3(0f, 0f, -1f)).normalized;
        if (ArcShade.meshDirLight.HasValue) v += -0.5f * ArcShade.meshDirLight.Value;
        var d = new Vector4(v.x, v.y, v.z, 0f).normalized;
        foreach (var m in mats) if (m != null) m.SetVector(Id, d);
    }
}

// vVsFurVelocity of one member's fur materials, every frame after the outfit is posed (ArcHdLate: order 10).
// FUN_1400d2950 (per character, from FUN_1400d2540 once per 60 fps frame): P = world translation of node table entry 1
// (Bip001_Hips), v = -(P - P_old) x 1000 + (0, -0.5, 0), normalized when |v| > 1, P_old = P; FUN_1400d2af0 copies v into
// every fur material's vVsFurVelocity. Here P is in arcade units (Unity world / the outfit root scale; the X mirror between
// the two worlds cancels: v is mirrored back) and the step is scaled to one 60 fps frame (x (1/60) / deltaTime). First frame:
// the arcade starts from P_old = 0 (one frame of a velocity towards the origin); here it starts at zero motion.
[DefaultExecutionOrder(3000)]
public class ArcFurVel : MonoBehaviour
{
    internal Material[] mats;
    Transform hips, root;
    Vector3 last; bool has;
    static readonly int Id = Shader.PropertyToID("_FurVel");

    internal static ArcFurVel For(List<KeyValuePair<int, Renderer>> rends, int slotNo)
    {
        Transform root = null;
        foreach (var kv in rends)
        {
            if (kv.Value == null) continue;
            for (var t = kv.Value.transform; t != null; t = t.parent) if (t.name.StartsWith("ArcHD_")) { root = t; break; }
            if (root != null) break;
        }
        Transform hips = null;
        if (root != null) foreach (var t in root.GetComponentsInChildren<Transform>(true)) if (t.name == "Bip001_Hips") { hips = t; break; }
        if (hips == null) { Debug.LogWarning("[ARCSHADE] member " + slotNo + ": no Bip001_Hips node, fur without velocity"); return null; }
        var c = root.gameObject.AddComponent<ArcFurVel>(); c.hips = hips; c.root = root;
        return c;
    }

    void LateUpdate()
    {
        if (mats == null || hips == null) return;
        var p = hips.position / Mathf.Max(1e-6f, root.lossyScale.y);
        float dt = Time.deltaTime;
        if (!has || dt <= 0f) { last = p; has = true; return; }
        var v = -(p - last) * (1000f * (1f / 60f) / dt) + new Vector3(0f, -0.5f, 0f);
        last = p;
        if (v.magnitude > 1f) v.Normalize();
        var w = new Vector4(v.x, v.y, v.z, 0f);
        foreach (var m in mats) if (m != null) m.SetVector(Id, w);
    }
}

// The SIFAS member light on the arcade-shaded outfit materials (ArcSifLight.cginc says what the shaders do with it). Each
// arcade material follows the SIFAS material it replaced on its renderer (ArcHd: the member's body / head material, or an
// extra slot's mirror of the donor's): that is the material LiveEffects writes the member's ambient / tint / rim tracks to
// (MemberFor's lists) and ArcDance.RimFix holds the rim on, so the outfit gets the same values as the SIFAS head and body.
// Copied once per frame, before the first camera of the frame culls: Application.onBeforeRender arms the copy for this frame
// (it runs after every LateUpdate: LiveEffects' track writes, ArcHd.LatePass's mirror copy), and the first Camera.onPreCull
// after it copies (onPreCull comes after every onBeforeRender callback, so after ArcDance's RimFix too). A camera rendered by
// hand before onBeforeRender (in an Update or LateUpdate) does not copy; one rendered later in the frame (shot tools after
// WaitForEndOfFrame) sees this frame's copy. Before: a copy on every camera's onPreCull.
public static class SifLight
{
    static readonly List<KeyValuePair<Material, Material>> pairs = new List<KeyValuePair<Material, Material>>();
    static bool hooked;
    static readonly int SAmb = Shader.PropertyToID("_AmbientColor"), STint = Shader.PropertyToID("_TintColor"),
        SRimC = Shader.PropertyToID("_RimlightColor"), SRimI = Shader.PropertyToID("_RimglightIntensity"),
        SRimP = Shader.PropertyToID("_RimglightPower"), SRimD = Shader.PropertyToID("_RimlightDirection");
    static readonly int DAmb = Shader.PropertyToID("_SifAmb"), DTint = Shader.PropertyToID("_SifTint"),
        DRimC = Shader.PropertyToID("_SifRimC"), DRimP = Shader.PropertyToID("_SifRimP"), DRimD = Shader.PropertyToID("_SifRimDir");
    // -archdrim black (test): the arcade parts' rim mask is black (ArcHd), so their SIFAS rim is off here too
    static readonly bool rimOff = ArcDance.Arg("-archdrim") == "black";

    public static void Follow(Material src, Material dst)
    {
        if (src == null || dst == null || !src.HasProperty(SAmb)) return;   // not an AS/Member material: dst keeps the neutral defaults
        pairs.Add(new KeyValuePair<Material, Material>(src, dst));
        if (!hooked) { Application.onBeforeRender += Arm; Camera.onPreCull += PreCull; hooked = true; }
        CopyOne(src, dst);
    }

    static int armed = -1;   // the frame whose copy is due (set in onBeforeRender, taken by that frame's first onPreCull)
    static void Arm() { armed = Time.frameCount; }
    static void PreCull(Camera c)
    {
        if (armed != Time.frameCount) return;
        armed = -1;
        Copy();
    }

    static void CopyOne(Material s, Material d)
    {
        d.SetColor(DAmb, s.GetColor(SAmb));
        d.SetColor(DTint, s.HasProperty(STint) ? s.GetColor(STint) : Color.white);
        bool rim = !rimOff && s.HasProperty(SRimI);
        d.SetColor(DRimC, rim ? s.GetColor(SRimC) : Color.clear);
        d.SetVector(DRimP, rim ? new Vector4(s.GetFloat(SRimI), s.GetFloat(SRimP), 0f, 0f) : new Vector4(0f, 1f, 0f, 0f));
        d.SetVector(DRimD, rim ? s.GetVector(SRimD) : Vector4.zero);
    }

    static void Copy()
    {
        for (int i = pairs.Count - 1; i >= 0; i--)
        {
            var s = pairs[i].Key; var d = pairs[i].Value;
            if (s == null || d == null) { pairs.RemoveAt(i); continue; }
            CopyOne(s, d);
        }
    }
}
