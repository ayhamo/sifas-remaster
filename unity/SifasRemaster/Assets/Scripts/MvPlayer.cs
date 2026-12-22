using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LLAS.Utils.Timeline;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.SceneManagement;
using UnityEngine.Timeline;

// Loads one decrypted SIFAS MV (bundles + manifest.json written by fetch_mv.py) and plays it.
// Command-line flags (all optional):
//   -mv <dir>            MV folder (default: <exe dir>/mv)
//   -start <sec>         start time in the timeline
//   -shots <s1,s2,...>   take screenshots at these timeline seconds
//   -shotdir <dir>       where screenshots go (default: <exe dir>/shots)
//   -record <n>          deterministic recording: fixed 60 fps clock (Time.captureFramerate), save every n-th frame
//   -recordhz <hz>       TEST: the -record clock at hz instead of 60 (e.g. 144: a 144 Hz display, deterministic)
//                        as rec_<timeline seconds>.png into -shotdir; -recordfrom / -recordto limit the range (seconds)
//   -quit                quit after the last screenshot (or at the end of the MV)
//   -nofixshaders        never swap in the SifasMV stand-in shaders (default on OpenGL, where the originals run)
//   -fixshaders          force the stand-in shaders even on OpenGL
//   -nofaces             skip face merging and facial animation
//   -force-d3d11         (Unity flag) run on Direct3D 11 with the stand-in shaders
//   -order <ids>         member id per position, comma separated (1..9)
//   -lineup <list>       custom deck: member[:suit[:view]] per position, comma separated (suit = m_suit.id; the outfit must be
//                        in the MV folder, see fetch_mv.py). Without a suit the member's original outfit (or any fetched one) is used.
//   -nopost              disable the post stack (bloom, depth of field, flares)
//   -nofx                disable timeline lighting / stage effects (LiveEffects)
//   -stagefrom <mv dir>  CUSTOM stage: this song on that MV's stage (CustomStage.cs; "own" = the song's own stage)
public partial class MvPlayer : MonoBehaviour
{
    [Serializable] class Entry { public string asset_path_hex; public string table; public string file; }
    [Serializable] class Member { public int position; public int deck_position; public int member_id; public string asset_path_hex; public int suit_id; }   // position = timeline slot (card_position); suit_id: SwingSim.skirtsafeDisable
    [Serializable] class Suit { public int suit_id; public int member_id; public string asset_path_hex; }
    [Serializable] class Role { public string role; public string asset_path_hex; }
    [Serializable] class Manifest { public int live_id, live_stage_id; public Entry[] assets; public Member[] members; public Suit[] suits; public Role[] roles; public string bgm_file, bgm_path; public bool is_movie, audio_only; public string movie_file, background_file, jacket; }

    string mvDir, shotDir;
    float startAt;
    List<float> shots = new List<float>();
    bool quitWhenDone, fixShaders = true;
    PlayableDirector director;
    public static double TraceTime { get { return inst != null && inst.director != null ? inst.director.time : -1; } }
    static MvPlayer inst;
    AudioSource music;
    LiveEffects effects;
    readonly List<AssetBundle> bundles = new List<AssetBundle>();

    // LiveMvScene.<OnStopLiveMv>b__19_0 / <OnBreakLiveMv>b__20_0: TransitionSceneCoroutine(NextSceneTransitionData = new
    // LiveMusicSelectScene.TransitionData). Started from the command line (-mv), the player just quits as before.
    void ExitMv()
    {
        // CUSTOM showcase: a natural end plays the next MV; Exit in the pause menu (Break) ends the showcase
        if (MvApp.FromUi && !quitWhenDone && Showcase.Active)
        {
            if (mvUi == null || !mvUi.Broke) { Debug.Log("[MV] finished -> showcase next"); Showcase.Step(1); return; }
            Showcase.Stop();
        }
        Debug.Log("[MV] finished -> " + (MvApp.FromUi ? "song select" : "exit"));
        if (MvApp.FromUi && !quitWhenDone) UiLoading.Run(ExitCo()); else Application.Quit();
    }
    // scene_transitions.md case (d): LoadingType 10 (character colours, particles); song select hides it after the reload
    static IEnumerator ExitCo()
    {
        yield return UiLoading.Show(UiLoading.Tips, UiLoading.CharacterColors());
        MvApp.ReturnToSelect();
    }

    // Every bundle of an MV, the stage scene bundle included, is unloaded when the next MV (or the song select) starts. Unity
    // 2018.4 could not reload a scene bundle once its scene had been loaded ("another AssetBundle with the same files is already
    // loaded"), so stage scene bundles used to stay loaded for the whole session; Unity 6 reloads them (tested 2026-11-21). The
    // pinned bundle kept its stage materials alive while their shader bundles (AS/Stage) were unloaded and loaded anew, so the
    // next MV on the same stage straight after (showcase) drew them with the error shader: bug 7, the magenta stage. It also
    // held every stage of a long showcase in memory.
    static AnisotropicFiltering? projectAniso;   // QualitySettings value before the custom AnisoMax first changed it

    // CUSTOM (user 2026-11-21, "photo 3, i though we would fix this non hd"; "the beams ... low res"): the stage's light
    // sprites, LED dots and beams (materials *_add_*) carry 64-512 px ETC2-crunched textures that the render scale blows up
    // into blurry blocks, speckle and 8-bit steps. Each one is drawn once through Hidden/Remaster/FxUpscale (deband, then
    // Catmull-Rom 4x up to 128x512 texels, 2x above) into a half-float, mipmapped, trilinear, 16x aniso RenderTexture that
    // replaces it on those materials. Off with -originalui or -nofxup. The copies are released when the MV ends.
    // [LOAD] timing of an MV start: the clock starts when the song is picked (MvApp.PlayMv) or, from the command line, at
    // MvPlayer.Start. One summary line per MV (total, then each step's own time); with -diag each mark is also logged as it
    // happens, with the total so far.
    static readonly System.Diagnostics.Stopwatch loadSw = new System.Diagnostics.Stopwatch();
    static long loadLast;
    static readonly System.Text.StringBuilder loadSteps = new System.Text.StringBuilder();
    static readonly bool LoadDiag = Array.IndexOf(Environment.GetCommandLineArgs(), "-diag") >= 0;
    public static void LoadClock() { loadSw.Reset(); loadSw.Start(); loadLast = 0; loadSteps.Length = 0; }
    public static void LoadMark(string what)
    {
        if (!loadSw.IsRunning) return;
        long t = loadSw.ElapsedMilliseconds;
        if (LoadDiag) Debug.Log("[LOAD] " + what + " " + (t - loadLast) + " ms (total " + t + " ms)");
        loadSteps.Append(loadSteps.Length > 0 ? ", " : "").Append(what).Append(' ').Append(t - loadLast);
        loadLast = t;
    }
    static void LoadDone()
    {
        if (!loadSw.IsRunning) return;
        loadSw.Stop();
        Debug.Log("[LOAD] " + loadSw.ElapsedMilliseconds + " ms: " + loadSteps);
    }

    // per player (an old player's OnDestroy must not free a new one's): source -> upscaled copy, and what was replaced where, so
    // ReleaseFxUp puts the original textures back before the copies are destroyed (a material or a coloring list that outlives
    // the MV never points at a destroyed texture), and FxCheck redraws a copy the driver dropped (device reset)
    readonly Dictionary<Texture2D, RenderTexture> fxUp = new Dictionary<Texture2D, RenderTexture>();
    readonly List<KeyValuePair<Material, Texture>> fxMats = new List<KeyValuePair<Material, Texture>>();
    readonly List<KeyValuePair<List<Texture>, Texture[]>> fxShafts = new List<KeyValuePair<List<Texture>, Texture[]>>();
    Material fxMat;
    static bool FxCandidate(Material m) { return m != null && m.name.IndexOf("_add_", StringComparison.OrdinalIgnoreCase) >= 0 && m.HasProperty("_MainTex"); }
    RenderTexture FxCopy(Texture tx)
    {
        var t2 = tx as Texture2D;
        if (t2 == null || t2.width > 1024 || t2.height > 1024) return null;
        RenderTexture rt;
        if (fxUp.TryGetValue(t2, out rt)) return rt;
        // 4x for the small ones (up to 128x512: beam cones, LED dots, penlights), 2x above; half float (see the shader)
        int k = t2.width * t2.height <= 128 * 512 ? 4 : 2;
        var fmt = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf) ? RenderTextureFormat.ARGBHalf : RenderTextureFormat.ARGB32;
        rt = new RenderTexture(t2.width * k, t2.height * k, 0, fmt, RenderTextureReadWrite.Default)
        { useMipMap = true, autoGenerateMips = true, wrapMode = t2.wrapMode, filterMode = FilterMode.Trilinear, anisoLevel = 16, name = t2.name + "_x" + k };
        FxDraw(t2, rt);
        fxUp[t2] = rt;
        var dump = Arg("-fxdump");   // TEST: the source texture as the GPU sees it (decompressed), for offline filter studies
        if (!string.IsNullOrEmpty(dump)) FxDump(t2, Path.Combine(dump, t2.name + ".png"));
        Debug.Log("[FX] upscaled " + t2.name + " " + t2.width + "x" + t2.height + " -> " + rt.width + "x" + rt.height);
        return rt;
    }
    void FxDraw(Texture2D t2, RenderTexture rt)
    {
        rt.Create();
        var clean = RenderTexture.GetTemporary(t2.width, t2.height, 0, rt.format, RenderTextureReadWrite.Default);
        clean.wrapMode = t2.wrapMode; clean.filterMode = FilterMode.Bilinear;
        Graphics.Blit(t2, clean, fxMat, 1);   // deband / denoise at the source size
        Graphics.Blit(clean, rt, fxMat, 0);   // bicubic upscale
        RenderTexture.ReleaseTemporary(clean);
    }
    void FxUpscale(Transform stage)
    {
        ReleaseFxUp();
        var sh = Resources.Load<Shader>("Shaders/RemasterFxUpscale") ?? Shader.Find("Hidden/Remaster/FxUpscale");
        if (sh == null || !sh.isSupported) { Debug.Log("[FX] upscale shader missing"); return; }
        fxMat = new Material(sh) { hideFlags = HideFlags.DontSave };
        int mats = 0, shafts = 0;
        var seen = new HashSet<Material>();
        foreach (var r in stage.GetComponentsInChildren<Renderer>(true))
            foreach (var m in r.sharedMaterials)
            {
                if (!FxCandidate(m) || !seen.Add(m)) continue;
                var tx = m.GetTexture("_MainTex");
                var rt = FxCopy(tx);
                if (rt == null) continue;
                fxMats.Add(new KeyValuePair<Material, Texture>(m, tx));
                m.SetTexture("_MainTex", rt); mats++;
            }
        // LiveCoreStageColoring swaps the beam texture from its lightShaftTextures during the MV (LiveEffects, ApplyTextureIndex):
        // those are the textures on screen, so they get the copies too (before LiveEffects.Init takes the lists)
        foreach (var col in stage.GetComponentsInChildren<LLAS.Scene.Live.Components.LiveCoreStageColoring>(true))
        {
            if (col.lightShaftTextures == null || col.lightShaftTextures.Count == 0 || !FxCandidate(col.material)) continue;
            var orig = col.lightShaftTextures.ToArray();
            bool any = false;
            for (int i = 0; i < orig.Length; i++) { var rt = FxCopy(orig[i]); if (rt != null) { col.lightShaftTextures[i] = rt; any = true; shafts++; } }
            if (any) fxShafts.Add(new KeyValuePair<List<Texture>, Texture[]>(col.lightShaftTextures, orig));
        }
        Debug.Log("[FX] upscaled " + fxUp.Count + " light textures on " + mats + " materials and " + shafts + " light shaft slots");
    }
    // a render texture's contents can be lost (device reset, display change): drawn again from its source
    bool fxLost;
    static readonly float FxLoseAt = float.TryParse(Arg("-testfxlose") ?? "", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out FxLoseTmp) ? FxLoseTmp : -1f;
    static float FxLoseTmp;
    void FxCheck()
    {
        // TEST (-testfxlose <s>): drop the copies' contents once at timeline s, as a device reset does
        if (!fxLost && FxLoseAt >= 0f && director != null && director.time >= FxLoseAt)
        { fxLost = true; foreach (var rt in fxUp.Values) rt.Release(); Debug.Log("[FX] TEST released " + fxUp.Count + " copies"); }
        foreach (var kv in fxUp)
            if (kv.Key != null && kv.Value != null && !kv.Value.IsCreated()) { FxDraw(kv.Key, kv.Value); Debug.Log("[FX] redrew lost " + kv.Value.name); }
    }
    // Song: the manifest's bgm_file (library: ../../lib/audio/<bgm>.awb, the SIFAS sheet as downloaded; arcade:
    // Arcade/<live>/<music>.hca), else <mv>/bgm.ogg / bgm.wav (AudioPaths.Resolve: a .wav name finds its kept .awb / .hca);
    // null when there is none. Decoded on a worker thread while the MV loads (AudioLoad).
    AudioLoad StartMusic(Manifest manifest, out string wav)
    {
        wav = new[] { manifest.bgm_file, "bgm.ogg", "bgm.wav" }.Where(f => !string.IsNullOrEmpty(f))
            .Select(f => SifasDownload.AudioPaths.Resolve(Path.GetFullPath(Path.Combine(mvDir, SifasDownload.AudioPaths.Native(f))))).FirstOrDefault(f => f != null);
        if (wav == null) return null;
        return pendingReq = AudioLoad.Start(wav);
    }
    // A-18: the song's request (disposed once read, aborted if the MV goes first) and clip (30-50 MB of PCM, destroyed with
    // the MV: the scene reload frees the AudioSource, not the clip)
    AudioLoad pendingReq; AudioClip ownClip;
    // file URL of an absolute path with every character escaped (a library folder with '#', '%' or spaces): "file:///" + path
    // took '#' as a fragment and '%' as an escape
    public static string FileUrl(string path) { return new Uri(Path.GetFullPath(path)).AbsoluteUri; }
    void OnClipReplaced(AudioClip old, AudioClip now) { if (old == ownClip) ownClip = now; }   // AudioDeviceWatch reloaded it after a reset
    void Awake() { AudioDeviceWatch.ClipReplaced += OnClipReplaced; }
    void DisposeReq() { if (pendingReq == null) return; pendingReq.Dispose(); pendingReq = null; }
    static void FxDump(Texture src, string file)
    {
        var tmp = RenderTexture.GetTemporary(src.width, src.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default);
        Graphics.Blit(src, tmp);
        var prev = RenderTexture.active; RenderTexture.active = tmp;
        var t = new Texture2D(src.width, src.height, TextureFormat.RGBA32, false);
        t.ReadPixels(new Rect(0, 0, src.width, src.height), 0, 0); t.Apply();
        RenderTexture.active = prev; RenderTexture.ReleaseTemporary(tmp);
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        File.WriteAllBytes(file, t.EncodeToPNG());
        UnityEngine.Object.Destroy(t);
    }
    // TEST (-memlog): memory at each MV's first frame, for showcase soaks (process private bytes, Unity's native and managed
    // heaps, live object counts by type, loaded bundles)
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct ProcMem { public uint cb, faults; public UIntPtr peakWs, ws, peakPagedPool, pagedPool, peakNonPaged, nonPaged, pagefile, peakPagefile, priv; }
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool K32GetProcessMemoryInfo(IntPtr process, out ProcMem pmc, uint cb);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    static void MemLog()
    {
        Func<Type, int> n = t => Resources.FindObjectsOfTypeAll(t).Length;
        var pm = new ProcMem(); long priv = 0;
        #if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        try { if (K32GetProcessMemoryInfo(GetCurrentProcess(), out pm, (uint)System.Runtime.InteropServices.Marshal.SizeOf(typeof(ProcMem)))) priv = (long)pm.priv.ToUInt64(); } catch (Exception) { }
#endif
        Debug.Log(string.Format("[MEM] private {10} MB, unity alloc {0} MB, reserved {1} MB, mono {2} MB, objects {3}, tex2d {4}, rt {5}, mat {6}, mesh {7}, clip {8}, bundles {9}",
            UnityEngine.Profiling.Profiler.GetTotalAllocatedMemoryLong() >> 20, UnityEngine.Profiling.Profiler.GetTotalReservedMemoryLong() >> 20, GC.GetTotalMemory(false) >> 20,
            n(typeof(UnityEngine.Object)), n(typeof(Texture2D)), n(typeof(RenderTexture)),
            n(typeof(Material)), n(typeof(Mesh)), n(typeof(AudioClip)), AssetBundle.GetAllLoadedAssetBundles().Count(), priv >> 20));
    }
    void ReleaseFxUp()
    {
        foreach (var kv in fxMats) if (kv.Key != null) kv.Key.SetTexture("_MainTex", kv.Value);
        foreach (var kv in fxShafts) for (int i = 0; i < kv.Value.Length && i < kv.Key.Count; i++) kv.Key[i] = kv.Value[i];
        foreach (var rt in fxUp.Values) if (rt != null) { rt.Release(); UnityEngine.Object.Destroy(rt); }
        fxUp.Clear(); fxMats.Clear(); fxShafts.Clear();
        if (fxMat != null) { UnityEngine.Object.Destroy(fxMat); fxMat = null; }
    }
    void OnDestroy() { ReleaseFxUp(); DisposeReq(); AudioDeviceWatch.ClipReplaced -= OnClipReplaced; if (ownClip != null) { UnityEngine.Object.Destroy(ownClip); ownClip = null; } }

    // Custom decks may pick any outfit already converted locally: library/win/suits.json (scripts/suitindex.py) lists each
    // suit's model and dependency bundles; bundles this MV already loaded are reused.
    readonly HashSet<string> loadedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    // suits.json (~650 KB) parsed once and kept while the file is unchanged (path + write time): it was read and parsed
    // again for every custom slot, nine times per MV (audit A-19, ~110 ms each).
    static string suitIndexKey; static object suitIndex;
    static object SuitIndex(string idx)
    {
        var key = idx + "|" + File.GetLastWriteTimeUtc(idx).Ticks;
        if (key != suitIndexKey)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            suitIndex = MiniJson.Parse(File.ReadAllText(idx)); suitIndexKey = key;
            Debug.Log("[MV] custom deck: " + idx + " read in " + sw.ElapsedMilliseconds + " ms");
        }
        return suitIndex;
    }
    // suits.json entry of a deck outfit (null: none for this member); win = the library's win/ folder it sits in
    object LocalSuitEntry(int suit, int view, int member, out string win, bool quiet = false)
    {
        // the library's win/ folder: two up from a library MV (win/mvs/<id>); an arcade-only song (<exe>/ArcadeMV/<id>, a stand-in
        // on a donor MV) is not under it, so the library's own win/ is used (else no deck outfit loaded there, user 2026-11-20)
        win = Path.GetFullPath(Path.Combine(mvDir, Path.Combine("..", "..")));
        if (!File.Exists(Path.Combine(win, "suits.json")) && !string.IsNullOrEmpty(MvApp.LibraryDir)) win = Path.Combine(MvApp.LibraryDir, "win");
        var idx = Path.Combine(win, "suits.json");
        if (!File.Exists(idx)) { if (!quiet) Debug.LogError("[MV] custom deck: no suits.json at " + idx); return null; }
        var e = SuitIndex(idx).O(suit + (view == 2 ? "_v2" : ""));   // view 2 = m_suit_view model (Rina-chan Board off), indexed as "<suit>_v2"
        return e == null || (int)e.N("member_id") != member ? null : e;
    }

    // The manifest's member model bundles that no position of the custom deck keeps: the same choices as the lineup block in
    // Load (member 0 keeps the slot's own, a suit from the manifest or from suits.json, suit 0 = the member's model in this MV).
    // Any entry it cannot read keeps everything.
    HashSet<string> UnusedMemberModels(Manifest manifest, string lineup)
    {
        var unused = new HashSet<string>();
        if (string.IsNullOrEmpty(lineup) || manifest.members == null) return unused;
        var original = new Dictionary<int, string>(); foreach (var m in manifest.members) original[m.member_id] = m.asset_path_hex;
        var suits = manifest.suits ?? new Suit[0];
        var entries = lineup.Split(',');
        var keep = new HashSet<string>();
        foreach (var m in manifest.members)
        {
            int di = (m.deck_position > 0 ? m.deck_position : m.position) - 1;
            if (di < 0 || di >= entries.Length) { keep.Add(m.asset_path_hex); continue; }
            var parts = entries[di].Split(':');
            int member, suit = 0, view = 1;
            if (!int.TryParse(parts[0].Trim(), out member) || (parts.Length > 1 && !int.TryParse(parts[1].Trim(), out suit)) || (parts.Length > 2 && !int.TryParse(parts[2].Trim(), out view)))
                return new HashSet<string>();
            if (member == 0) { keep.Add(m.asset_path_hex); continue; }
            string hex = null;
            if (suit != 0 && view == 1) { var su = suits.FirstOrDefault(x => x.suit_id == suit); if (su != null && su.member_id == member) hex = su.asset_path_hex; }
            if (hex == null && suit != 0) { string w; var e = LocalSuitEntry(suit, view, member, out w, true); if (e != null) hex = e.S("model_hex"); }
            if (hex == null && suit == 0 && !original.TryGetValue(member, out hex)) { var su = suits.FirstOrDefault(x => x.member_id == member); if (su != null) hex = su.asset_path_hex; }
            if (hex == null) { keep.Add(m.asset_path_hex); continue; }   // the lineup block logs it and keeps the slot's own model
            keep.Add(hex);
        }
        foreach (var m in manifest.members) if (!keep.Contains(m.asset_path_hex)) unused.Add(m.asset_path_hex);
        return unused;
    }

    // A member in an arcade outfit on her SIFAS head (ArcHd.SifasHeadOutfit) gets her default SIFAS suit as the model, as the deck
    // gives it (ArcHd.BaseSuit: members.json init suit, the school uniform, when local): only its head shows, and the song's own
    // suit puts SIFAS costume headwear under the arcade outfit (user 12-02: Kanan's co0026 hat on 91380 under d130's frill).
    // This covers every way an outfit comes without the deck's base suit: -arcoutfit, the saved per-member outfits, a -lineup /
    // PendingLineup with the picked suit, the untouched manifest (no lineup). Returns the lineup to load: the given one with
    // those entries changed, or, without one, "0" (the MV's own) everywhere but there. Arcade head: unchanged.
    string BaseSuitLineup(Manifest manifest, string lineup)
    {
        if (manifest.members == null || manifest.members.Length == 0 || ArcHd.OutfitChoices().Count == 0) return lineup;
        var suits = manifest.suits ?? new Suit[0];
        var originalSuit = new Dictionary<int, int>(); foreach (var x in manifest.members) originalSuit[x.member_id] = x.suit_id;
        var given = string.IsNullOrEmpty(lineup) ? null : lineup.Split(',');
        int n = manifest.members.Max(x => x.deck_position > 0 ? x.deck_position : x.position);
        var res = new string[given != null ? Math.Max(n, given.Length) : n];
        for (int i = 0; i < res.Length; i++) res[i] = given != null && i < given.Length ? given[i] : "0";
        bool changed = false;
        foreach (var m in manifest.members)
        {
            int di = (m.deck_position > 0 ? m.deck_position : m.position) - 1;
            if (di < 0 || (given != null && di >= given.Length)) continue;
            int member = m.member_id, suit = m.suit_id;
            if (given != null)
            {   // same reading as the lineup block in Load; an entry it cannot read stays as it is (that block logs it)
                var parts = given[di].Split(':'); int view = 1; suit = 0;
                if (!int.TryParse(parts[0].Trim(), out member) || (parts.Length > 1 && !int.TryParse(parts[1].Trim(), out suit)) || (parts.Length > 2 && !int.TryParse(parts[2].Trim(), out view))) continue;
                if (member == 0) continue;
                int sid; if (suit == 0) suit = originalSuit.TryGetValue(member, out sid) ? sid : suits.Where(x => x.member_id == member).Select(x => x.suit_id).FirstOrDefault();
            }
            var ser = ArcHd.SifasHeadOutfit(member);
            if (ser == null || suit == 0) continue;
            int b = ArcHd.BaseSuit(suit, ser, MvDeckUi.DefaultSuit(member));
            if (b == suit) continue;
            res[di] = member + ":" + b; changed = true;
            Debug.Log(string.Format("[ARCOUT] member {0} (position {1}) in arcade outfit {2} on the SIFAS head: default suit {3} instead of {4}", member, m.position, ser, b, suit));
        }
        return changed ? string.Join(",", res) : lineup;
    }

    string LoadLocalSuit(int suit, int view, int member, Dictionary<string, AssetBundle> byHex, Dictionary<string, GameObject> facePrefabs)
    {
        string win; var e = LocalSuitEntry(suit, view, member, out win);
        if (e == null) return null;
        foreach (var f in e.L("files") ?? new List<object>())
        {
            var full = Path.GetFullPath(Path.Combine(win, (string)f));
            if (!loadedFiles.Add(full)) continue;
            var b = D3DTextures.LoadBundle(full);
            if (b == null) { Debug.LogError("[MV] custom suit bundle failed " + f); continue; }
            bundles.Add(b);
            byHex[Path.GetFileNameWithoutExtension(full)] = b;
            // the new member's face prefab and expression tables (same scan as for the manifest's member bundles)
            if (b.GetAllAssetNames().Any(n => n.EndsWith("_facedynamic.prefab")))
                foreach (var go in b.LoadAllAssets<GameObject>()) if (go.name.EndsWith("_facedynamic")) facePrefabs[go.name.Substring(0, 6)] = go;
            if (b.GetAllAssetNames().Any(n => n.Contains("animationdata")))
                foreach (var t in b.LoadAllAssets<LLAS.Scene.Live.Components.MemberFacialAnimationDataTable>()) MemberFacial.Tables[t.name.ToLowerInvariant()] = t;
        }
        Debug.Log("[MV] custom deck: loaded local suit " + suit + " for member " + member);
        return e.S("model_hex");
    }

    // LiveSceneBindObjectFinder.Find 0x295D2E8 (Pattern "^/(.*?)/(.+)", .cctor 0x295D690): root = first root named group 1
    // (b__0 0x295D708); rel = group 2, with every "<PropSkeletonName>/" removed (after "\" -> "/") when it contains the name;
    // root.transform.Find(rel).
    static readonly System.Text.RegularExpressions.Regex LiveBindPattern = new System.Text.RegularExpressions.Regex("^/(.*?)/(.+)");
    static Transform FindLiveBindObject(GameObject[] roots, string path, string propSkeletonName)
    {
        var m = LiveBindPattern.Match(path ?? "");
        if (!m.Success) return null;
        var root = roots.FirstOrDefault(g => g.name == m.Groups[1].Value);
        if (root == null) return null;
        var rel = m.Groups[2].Value;
        if (!string.IsNullOrEmpty(propSkeletonName) && rel.Contains(propSkeletonName))
            rel = rel.Replace("\\", "/").Replace(propSkeletonName + "/", "");
        return root.transform.Find(rel);
    }

    // StageSceneBindObjectFinder.Find 0x295DA84 (Pattern "^/.*/MainStage/([^/]+)/?(.*)"): root = the stage scene root named
    // group 1, then Find(group 2) (the root itself when group 2 is empty).
    static readonly System.Text.RegularExpressions.Regex StageBindPattern = new System.Text.RegularExpressions.Regex("^/.*/MainStage/([^/]+)/?(.*)");
    static Transform FindStageBindObject(GameObject[] roots, string path)
    {
        var m = StageBindPattern.Match(path ?? "");
        if (!m.Success) return null;
        var root = roots.FirstOrDefault(g => g != null && g.name == m.Groups[1].Value);
        if (root == null) return null;
        return string.IsNullOrEmpty(m.Groups[2].Value) ? root.transform : root.transform.Find(m.Groups[2].Value);
    }

    // Number text in logs (audit 2026-11-28 #35): many log lines format floats with the thread culture ("x " + f, ToString("F2")),
    // which on a comma-decimal Windows prints "1,25" where the measure scripts (gate_check.py, sweep tools, ...) read "1.25".
    // Every data parse already names InvariantCulture; the process culture is set to it before any scene loads, so every
    // thread's default formatting (main, pool, bake threads) matches the parsers whatever the Windows region setting.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void InvariantNumbers()
    {
        var ic = System.Globalization.CultureInfo.InvariantCulture;
        System.Globalization.CultureInfo.DefaultThreadCurrentCulture = ic;
        System.Threading.Thread.CurrentThread.CurrentCulture = ic;
    }

    // A SIFAS-only song on an arcade stage (ArcStageModel.SifasShow, DESIGN.md section 8): ArcSifShow reads the song's light show
    // from the StageEffect tracks of its _03 MV (<live>_<live>03; _01 holds penlights only, _02 a generic hall). Playing another MV
    // of the song: that MV's timeline bundle is opened (its dependency bundles are the song's, already open) and put on an
    // inactive director that never plays; null (ArcSifShow takes the playing director) when _03 plays, is not in the library or
    // does not open. go / opened: what the caller destroys and unloads after ArcStageModel.Attach.
    PlayableDirector SifasShowSource(out GameObject go, out AssetBundle opened, out AssetBundle openedFx)
    {
        go = null; opened = null; openedFx = null;
        if (!ArcStageModel.SifasShow) return null;
        var full = Path.GetFullPath(mvDir).TrimEnd('\\', '/');
        var name = Path.GetFileName(full);
        if (name.Length < 3 || name.EndsWith("03", StringComparison.Ordinal)) return null;
        var name03 = name.Substring(0, name.Length - 2) + "03";
        var mf = Path.Combine(Path.Combine(Path.GetDirectoryName(full), name03), "manifest.json");
        if (!File.Exists(mf)) { Debug.LogWarning("[ARCSTAGE] SIFAS show: " + name03 + " not in the library: the show reads " + name + "'s timeline"); return null; }
        try
        {
            var m = JsonUtility.FromJson<Manifest>(File.ReadAllText(mf));
            var role = m.roles != null ? m.roles.FirstOrDefault(r => r.role == "timeline") : null;
            var e = role != null && m.assets != null ? m.assets.FirstOrDefault(a => a.table == "live_timeline" && a.asset_path_hex == role.asset_path_hex) : null;
            if (e == null || string.IsNullOrEmpty(e.file)) { Debug.LogWarning("[ARCSTAGE] SIFAS show: " + name03 + " has no timeline: the show reads " + name + "'s"); return null; }
            var path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(mf), e.file));
            var fn = Path.GetFileName(path);
            var b = AssetBundle.GetAllLoadedAssetBundles().FirstOrDefault(x => x != null && string.Equals(x.name, fn, StringComparison.OrdinalIgnoreCase));
            if (b == null && File.Exists(path)) { b = D3DTextures.LoadBundle(path); opened = b; }
            var tl = b != null ? b.LoadAllAssets<TimelineAsset>().FirstOrDefault() : null;
            if (tl == null && b != null) { var bi = b.LoadAllAssets<TimelineAssetBindingInfo>().FirstOrDefault(); if (bi != null) tl = bi.timelineAsset as TimelineAsset; }
            if (tl == null) { Debug.LogWarning("[ARCSTAGE] SIFAS show: " + name03 + "'s timeline " + path + " did not open: the show reads " + name + "'s"); if (opened != null) { opened.Unload(true); opened = null; } return null; }
            go = new GameObject("ArcSifShowSource"); go.SetActive(false);
            var pd = go.AddComponent<PlayableDirector>(); pd.playOnAwake = false; pd.timeUpdateMode = DirectorUpdateMode.Manual; pd.playableAsset = tl;
            int colBound = SifasShowColorings(m, mf, b, tl, pd, out openedFx);
            Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[ARCSTAGE] SIFAS show: the light show from {0}'s timeline ({1}, {2:F2} s; {3} plays; {4} coloring tracks bound to its stage effect)", name03, fn, tl.duration, name, colBound));
            return pd;
        }
        catch (Exception ex)
        {
            Debug.LogError("[ARCSTAGE] SIFAS show: " + name03 + ": " + ex);
            if (go != null) { Destroy(go); go = null; }
            if (opened != null) { opened.Unload(true); opened = null; }
            if (openedFx != null) { openedFx.Unload(true); openedFx = null; }
            return null;
        }
    }

    // ArcSifShow R2b reads the coloring tracks' palettes and colour ids from their LiveCoreStageColoring objects, all under
    // MainStage/Effect (the 960 coloring tracks of the 110 _03 MVs): the _03 MV's stage effect bundle is opened (its prefab is not
    // instantiated) and each coloring track of the source director is bound to its object in the prefab, by the timeline's binding
    // paths. The bundle goes with the timeline's after ArcStageModel.Attach. Returns the tracks bound.
    int SifasShowColorings(Manifest m, string mf, AssetBundle tb, TimelineAsset tl, PlayableDirector pd, out AssetBundle openedFx)
    {
        openedFx = null;
        var bi = tb.LoadAllAssets<TimelineAssetBindingInfo>().FirstOrDefault();
        var se = m.assets.FirstOrDefault(a => a.table == "stage_effect");
        if (bi == null || bi.bindingInfos == null || se == null || string.IsNullOrEmpty(se.file)) return 0;
        var path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(mf), se.file));
        var fn = Path.GetFileName(path);
        var fb = AssetBundle.GetAllLoadedAssetBundles().FirstOrDefault(x => x != null && string.Equals(x.name, fn, StringComparison.OrdinalIgnoreCase));
        if (fb == null && File.Exists(path)) { fb = D3DTextures.LoadBundle(path); openedFx = fb; }
        var all = fb != null ? fb.LoadAllAssets<GameObject>() : null;
        var prefab = all != null && all.Length > 0 ? all[0] : null;   // MvPlayer's stage effect: allAssets[0] -> MainStage/Effect
        if (prefab == null) { Debug.LogWarning("[ARCSTAGE] SIFAS show: stage effect " + path + " did not open: no coloring colours"); return 0; }
        var byPath = new Dictionary<string, TrackAsset>();
        foreach (var t in tl.GetOutputTracks()) { var k = TrackPath(t); if (!byPath.ContainsKey(k)) byPath.Add(k, t); }
        const string Fx = "/MainStage/Effect/";
        int n = 0;
        foreach (var info in bi.bindingInfos)
        {
            TrackAsset t;
            if (info.bindObjectPath == null || !byPath.TryGetValue(info.playableAssetPath, out t) || !t.GetClips().Any(c => c.asset is LLAS.Scene.Live.LiveColoringClip)) continue;
            int at = info.bindObjectPath.IndexOf(Fx, StringComparison.Ordinal);
            var tr = at >= 0 ? prefab.transform.Find(info.bindObjectPath.Substring(at + Fx.Length)) : null;
            if (tr == null) { Debug.LogWarning("[ARCSTAGE] SIFAS show: no stage effect object " + info.bindObjectPath + " for " + info.playableAssetPath); continue; }
            pd.SetGenericBinding(t, tr.gameObject); n++;
        }
        return n;
    }

    static string Arg(string name)
    {
        var a = CmdArgs.All;
        for (int i = 0; i < a.Length; i++)
            if (a[i] == name) return i + 1 < a.Length ? a[i + 1] : "";
        return null;
    }

    void ParseArgs()
    {
        string exeDir = GameDir.Root;
        mvDir = MvApp.PendingMv ?? Arg("-mv") ?? Path.Combine(exeDir, "mv");
        shotDir = Path.GetFullPath(Arg("-shotdir") ?? Path.Combine(exeDir, "shots"));   // ScreenCapture needs an absolute path
        float.TryParse(Arg("-start") ?? "0", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out startAt);
        var s = Arg("-shots");
        if (!string.IsNullOrEmpty(s))
            shots = s.Split(',').Select(x => float.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).OrderBy(x => x).ToList();
        quitWhenDone = Arg("-quit") != null;
        // On OpenGL (GLCore, or GLES on a phone) the game's original shaders run as-is; stand-ins are only needed on D3D.
        var dev = SystemInfo.graphicsDeviceType;
        bool gles = dev == UnityEngine.Rendering.GraphicsDeviceType.OpenGLCore || dev == UnityEngine.Rendering.GraphicsDeviceType.OpenGLES3;
        fixShaders = Arg("-nofixshaders") == null && (!gles || Arg("-fixshaders") != null);
        Debug.Log("[MV] graphics=" + SystemInfo.graphicsDeviceType + " " + SystemInfo.graphicsDeviceVersion + " fixShaders=" + fixShaders
            + " numbers=" + (System.Globalization.CultureInfo.CurrentCulture.Equals(System.Globalization.CultureInfo.InvariantCulture) ? "invariant" : System.Globalization.CultureInfo.CurrentCulture.Name));
    }

    // A failed MV load (audit 2026-11-28 #2): any exception in the load (a damaged manifest or .arcd, a bad stage.txt line, a
    // bad lineup, a movie MV's song that does not load) or an MV with no timeline used to end the load coroutine silently, behind
    // the loading screen or on a black screen with no way out. The load runs here step by step instead: an exception ends it
    // through LoadFailed (command line: quit with exit code 1; from the UI: back to the song select, which shows the error).
    // Nested load steps (RunMovie, MvMovie.Run) are stepped here too, so their exceptions arrive at the same catch.
    IEnumerator Start()
    {
        var stack = new Stack<IEnumerator>(); stack.Push(Load());
        while (stack.Count > 0)
        {
            object cur;
            try
            {
                if (!stack.Peek().MoveNext()) { stack.Pop(); continue; }
                cur = stack.Peek().Current;
            }
            catch (Exception e) { LoadFailed(e); yield break; }
            var nested = cur as IEnumerator;
            if (nested != null && !(cur is CustomYieldInstruction)) { stack.Push(nested); continue; }
            yield return cur;
        }
    }
    static string loadError;   // the last failed load's message, shown by the song select it returns to
    public static void ReportLoadError(string msg) { if (MvApp.FromUi && !Showcase.Active) loadError = msg; }   // MvMovie.Fail
    void LoadFailed(Exception e)
    {
        Debug.LogError("[MV] load failed, leaving the MV: " + e);
        if (loadSw.IsRunning) loadSw.Stop();
        ArcHd.Override = null;
        DisposeReq();
        if (music != null) music.Stop();
        if (!MvApp.FromUi || quitWhenDone) { Application.Quit(1); return; }   // command line (-mv): no UI to return to
        if (Showcase.Active) Showcase.Stop();
        loadError = e.Message;
        UiLoading.Run(FailExitCo());
    }
    // as ExitCo, over the loading screen that is still up when the load failed before the MV started
    static IEnumerator FailExitCo()
    {
        if (!UiLoading.Busy) yield return UiLoading.Show(UiLoading.Tips, UiLoading.CharacterColors());
        MvApp.ReturnToSelect();
    }
    // on the song select after a failed load: the error popup once the song select has taken its loading screen down
    IEnumerator ShowLoadError()
    {
        var msg = loadError; loadError = null;
        while (UiLoading.Busy) yield return null;
        UiMessagePopup.Show(UiStrings.Dic(373) ?? "Error", "This MV could not be played.\n<size=20>" + msg + "</size>", UiStrings.Dic(132) ?? "OK", null, null, null);
    }

    IEnumerator Load()
    {
        inst = this;
        // The game runs the live at 60 fps (Max quality) and steps hair physics once per frame (SwingBoneJob).
        // Enhancement (opt-in, -fps N): physics then stays at the game's 60 steps/s
        // and swing bones are interpolated between steps (SwingSim.Hz), so the motion matches 60 fps play.
        int fps; if (!int.TryParse(Arg("-fps") ?? "", out fps) || fps < 30) fps = 60;   // game-exact default; -fps 144 = enhancement (later)
        bool fpsArg = Arg("-fps") != null;
        // custom 4.4 FpsCap (no -fps given): n = n fps, on the -fps enhancement path
        // (physics at the game's 60 steps/s, swing bones interpolated), unlike Graphics Boost which steps per frame like the game.
        if (!fpsArg && MvSettings.FpsCap != 0)
        {
            fps = Mathf.Max(30, MvSettings.FpsCap);   // (the old -1 = display rate is read as Graphics Boost, MvSettings.Migrate)
            fpsArg = true;
        }
        // Live3DScene.<OnLoad>d__16 0x291FA80: set_FPS(refreshRateMode ? 0 : (frameRate60 ? 60 : 30)); Max 3D = 60.
        // Graphics Boost: display refresh rate + vSync 1. Swing bones then step once per rendered frame, as in the game.
        int displayHz = (int)((float)Screen.currentResolution.refreshRateRatio.value + 0.5f);
        if (!fpsArg && MvSettings.GraphicsBoost) MvSettings.SetFps(0);
        // CUSTOM FpsCap at or above the display rate: the display rate with vSync (even frame pacing, as Graphics Boost)
        else if (Arg("-fps") == null && MvSettings.FpsCap != 0 && displayHz > 0 && fps >= displayHz) { MvSettings.SetFps(0); fps = displayHz; }
        else { QualitySettings.vSyncCount = 0; Application.targetFrameRate = fps; }
        SwingSim.Hz = fps != 60 ? 60f : 0f;   // static: an earlier MV's custom FpsCap must not leave the 60 Hz path on (0 = game's per-frame step)
        SwingSim.ArcExtra = false;   // ArcDance turns it on for an arcade dance; an earlier MV must not leave it on
        float hs; SwingSim.HairStiff = float.TryParse(Arg("-hairstiff") ?? "", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out hs) && hs > 0f ? hs : Arg("-hairstiff") != null ? 1f : MvSettings.HairStiffness;
        SwingSim.ArcHairStep = Arg("-hairstiff") != null ? Arg("-hairstiff") == "arc" : MvSettings.HairArcade;   // -hairstiff arc: the arcade hair step on members in arcade outfits
        Debug.Log("[UI] style " + MvSettings.Style + " (settings), hair physics " + (SwingSim.ArcHairStep ? "arcade on arcade outfits" : "game"));   // the effective hair choice (-hairstiff wins)
        // CUSTOM softness (round3/hair_soft.md): -swingsoft <sigma 0..1> wins over settings.json swingSoft (MvSettings.SwingSoftLevel)
        float ss; SwingSim.SetSoft(float.TryParse(Arg("-swingsoft") ?? "", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out ss) ? ss : SwingSim.SoftLevels[MvSettings.SwingSoftLevel]);
        // ApplyLiveCameraMSAALevel 0x2F62234 -> MSAAUtility.SetCameraMSAALevel 0x295C75C: QualitySettings.antiAliasing = level
        // for every MV (backbuffer: overlay camera + UI). Level 1 = one sample = no MSAA, written as 0 (Unity's documented
        // values are 0/2/4/8). Without this the project's "Ultra" quality level left the backbuffer at 4x.
        QualitySettings.antiAliasing = PostFX.Msaa > 1 ? PostFX.Msaa : 0;
        Debug.Log("[MV] fps " + fps + " (target " + Application.targetFrameRate + ", vSync " + QualitySettings.vSyncCount + ", display " + Screen.currentResolution.refreshRateRatio.value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " Hz), ssaa " + PostFX.Ssaa + ", msaa " + PostFX.Msaa);
        // returning from an MV started in the UI (MvApp.Reload): the old MV's additive stage scene may still be unloading, and a
        // scene bundle cannot go while its scene is loaded (the next MV then failed to load its stage: "another AssetBundle with
        // the same files is already loaded", black stage). Wait for it, then unload everything.
        for (int i = 0; i < 300 && SceneManager.sceneCount > 1; i++)
        {
            for (int s = SceneManager.sceneCount - 1; s >= 0; s--) { var sc = SceneManager.GetSceneAt(s); if (sc != gameObject.scene && sc.isLoaded) SceneManager.UnloadSceneAsync(sc); }
            yield return null;
        }
        int dropped = MvApp.PendingMv != null ? UiBuilder.DropSongImages() : 0;   // an MV from the UI: the song select's images may go (below)
        int before = 0;
        foreach (var lb in AssetBundle.GetAllLoadedAssetBundles().ToList())
            if (lb != null) { lb.Unload(true); before++; }
        // the scene reload's own UnloadUnusedAssets ran while the old MV's bundles were still loaded: what only they held goes now
        if (before > 0 || dropped > 0) yield return Resources.UnloadUnusedAssets();
        Debug.Log("[MV] unloaded " + before + " bundles, scenes " + SceneManager.sceneCount);
        if (!loadSw.IsRunning && (MvApp.PendingMv != null || Arg("-mv") != null)) LoadClock();   // command line: from here
        LoadMark("scene reload and unload of the previous MV");
        // static caches that pointed into the bundles/scene just unloaded (the previous MV): refilled below for this MV
        MemberFacial.Tables.Clear(); MemberFacial.GazeTargets.Clear(); MemberFacial.ResetArc(); ArcDance.ResetPerMv();
        if (MvApp.PendingMv == null && Arg("-mv") == null && MvApp.HasUi)
        {
            // No MV given: the game's flow starts at the song select (LiveMusicSelect).
            MvSettings.ApplyMenuFps();   // menus: 30 fps, or the refresh rate with Graphics Boost (TitleScene.Apply 0x21366F4)
            UiTapSound.Ensure();
            gameObject.AddComponent<SongSelectUi>();
            if (loadError != null) StartCoroutine(ShowLoadError());
            yield break;
        }
        // No song select and no MV given (user 12-09 audit, ship.md #1): without library/ui the player fell through to the old
        // CLI default <exe>/mv, whose missing manifest ended the load with Application.Quit(1): the window opened and closed with
        // no word. Say where the library is looked for, then quit. A <exe>/mv folder that has its manifest still plays as before.
        if (MvApp.PendingMv == null && Arg("-mv") == null && !File.Exists(Path.Combine(Path.Combine(GameDir.Root, "mv"), "manifest.json")))
        {
            MvApp.LibraryMissing();
            yield break;
        }
        ParseArgs();
        Debug.Log("[MV] dir=" + mvDir);
        var manifest = JsonUtility.FromJson<Manifest>(File.ReadAllText(Path.Combine(mvDir, "manifest.json")));
        ArcDance.LiveId = manifest.live_id;   // remaster: arcade data folder <exe>/Arcade/<live id>
        SwingSim.SkirtSafeMode = SwingSim.SafeSwingBone(manifest.live_id);   // per MV (static): the live's safe_swing_bone (SwingSim.cs)
        ArcDance.ArcadeAudio = (manifest.bgm_path ?? "").StartsWith("arcade_");   // remaster: the arcade's own music (nomv_manifest.py): SIFAS dance/camera do not fit it
        if (manifest.is_movie) { yield return RunMovie(manifest); yield break; }   // stepped by Start (its exceptions end the load there)
        stageSrc = OpenStageSource(manifest);   // CUSTOM stage (CustomStage.cs): null = the song's own stage
        var byHex = new Dictionary<string, AssetBundle>();
        var timelineBundles = new List<AssetBundle>();
        AssetBundle stageBundle = null, stageEffectBundle = null, propSkeletonBundle = null;
        Scene stageScene = default(Scene);

        // Loading (user 2026-11-21, "more optimization for loading to be faster"): the song is requested now and decodes while
        // the scene is built (awaited before playback; it took 150-190 ms there). Opening the bundles with LoadFromFileAsync
        // all at once and preloading their assets with LoadAllAssetsAsync was measured too and gained nothing (Unity runs the
        // async loads one after another on its loading thread): kept synchronous.
        AudioLoad musicReq = null; string musicFile = null;
        if (Arg("-nomusic") == null) musicReq = StartMusic(manifest, out musicFile);
        // a custom deck replaces members: their own model bundles (2-2.4 MB of LZMA each) are not opened (load survey 2026-11-26,
        // notes/perf_load/LOAD_SURVEY.md: ~0.4-0.5 s for a full deck); the member loop opens one after all if it is needed
        var lineupArg = BaseSuitLineup(manifest, MvApp.FromUi ? MvApp.PendingLineup : (Arg("-lineup") ?? Arg("-order")));
        var unusedModels = UnusedMemberModels(manifest, lineupArg);
        var skippedModels = new Dictionary<string, string>();
        // an arcade-only stand-in (donor_mv) loads its donor MV's bundles from the library in use, not a path baked in (audit #34)
        { var donor = SifasDownload.LibraryManager.DonorOf(mvDir); if (donor != null) foreach (var e in manifest.assets) e.file = SifasDownload.LibraryManager.ResolveFile(mvDir, donor, MvApp.LibraryDir.Length > 0 ? MvApp.MvsDir : null, e.file); }
        foreach (var e in manifest.assets)
        {
            if (unusedModels.Contains(e.asset_path_hex)) { skippedModels[e.asset_path_hex] = Path.GetFullPath(Path.Combine(mvDir, e.file)); continue; }
            if (stageSrc != null && (e.table == "stage" || e.table == "stage_effect")) continue;   // custom stage: the song's own stage is not opened
            loadedFiles.Add(Path.GetFullPath(Path.Combine(mvDir, e.file)));
            var full = Path.GetFullPath(Path.Combine(mvDir, e.file));
            var b = D3DTextures.LoadBundle(full);
            if (b == null)
            {   // still loaded from before (see the unload above): reuse that one
                var fn = Path.GetFileName(e.file);
                b = AssetBundle.GetAllLoadedAssetBundles().FirstOrDefault(x => x != null && string.Equals(x.name, fn, StringComparison.OrdinalIgnoreCase));
                if (b == null) { Debug.LogError("[MV] failed to load bundle " + e.file); continue; }
                Debug.LogWarning("[MV] bundle " + e.file + " was still loaded: reused");
            }
            bundles.Add(b);
            byHex[e.asset_path_hex] = b;
            if (e.table == "stage") stageBundle = b;
            if (e.table == "stage_effect") stageEffectBundle = b;
            if (e.table == "live_prop_skeleton") propSkeletonBundle = b;
            if (e.table == "live_timeline") timelineBundles.Add(b);
        }
        if (stageSrc != null && !LoadStageSource(ref stageBundle, ref stageEffectBundle)) { stageSrc = null; OpenOwnStage(manifest, byHex, ref stageBundle, ref stageEffectBundle); }   // a custom stage that did not open: the song's own
        Debug.Log("[MV] loaded bundles: " + bundles.Count + (skippedModels.Count > 0 ? ", " + skippedModels.Count + " member models not opened (custom deck)" : ""));
        LoadMark("bundles opened");

        PortQualitySet.SetFromStage(stageBundle != null && stageBundle.isStreamedSceneAssetBundle ? stageBundle.GetAllScenePaths()[0] : null);   // quality set (m_live_3d_asset)
        // LiveStageAssetLoader.<LoadAsync>d__17.MoveNext 0x20F6308 (state 0, 0x20F6368-0x20F6370; same as SetupLightmapSettings
        // 0x20F6024): LightmapSettings.lightmapsMode = 0 (NonDirectional) before the stage scene and the stage effect start loading.
        LightmapSettings.lightmapsMode = LightmapsMode.NonDirectional;
        // Stage is a scene bundle.
        if (stageBundle != null && stageBundle.isStreamedSceneAssetBundle)
        {
            var scenePath = stageBundle.GetAllScenePaths()[0];
            Debug.Log("[MV] loading stage scene " + scenePath);
            yield return SceneManager.LoadSceneAsync(Path.GetFileNameWithoutExtension(scenePath), LoadSceneMode.Additive);
            stageScene = SceneManager.GetSceneByPath(scenePath);
            if (!stageScene.IsValid()) stageScene = SceneManager.GetSceneByName(Path.GetFileNameWithoutExtension(scenePath));
        }
        LoadMark("stage scene");

        // Hierarchy expected by the timeline bindings asset.
        var entry = new GameObject("EntryPoint");
        var live = Child(entry.transform, "Live");
        var cams = Child(live, "Cameras");
        var camGo = Child(cams, "MainCamera").gameObject;
        camGo.AddComponent<Animator>();
        // The clips animate a Maya-style camera that looks down -Z, so the actual lens is a child turned 180 degrees.
        var lens = Child(camGo.transform, "Lens");
        lens.localRotation = Quaternion.Euler(0f, Arg("-nocamflip") != null ? 0f : 180f, 0f);
        var cam = lens.gameObject.AddComponent<Camera>();
        cam.tag = "MainCamera";
        cam.nearClipPlane = 0.1f;   // Live3D.unity MainCamera/Offset/Camera: near 0.1, far 1000, fov 30, SolidColor (0,0,0,0)
        cam.farClipPlane = 1000f; cam.fieldOfView = 30f;
        cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = new Color(0f, 0f, 0f, 0f);
        cam.useOcclusionCulling = false;   // level35 MainCamera/Offset/Camera: m_OcclusionCulling 0 (Unity's default is on)
        mainCam = cam; cam.cullingMask = 0;   // black until playback has posed camera + stage (see Reveal)
        lens.gameObject.AddComponent<AudioListener>(); AudioDeviceWatch.ListenersChanged();
        var corrector = cam.gameObject.AddComponent<LLAS.Scene.Live.Components.CameraAspectCorrector>();
        mvUi = gameObject.AddComponent<MvUi>();
        mvUi.corrector = corrector; mvUi.screenRatio = Arg("-mvratio") != null || MvSettings.ScreenRatio;   // "Video Mode Screen Ratio" setting
        mvUi.liveId = manifest.live_id; mvUi.mvDirName = new DirectoryInfo(mvDir).Name;
        corrector.target = cam;   // mode Standard (ctor default): fov /= Clamp(aspect/16:9, 0.75, 1)
        var work = camGo.AddComponent<LLAS.Scene.Live.Components.LiveCoreCameraWork>();
        work.target = cam; work.aspectCorrector = corrector;
        AddComponentByName(camGo, "LLAS.Scene.Live.LiveCameraOffset");
        MemberFacial.GazeTargets[21] = camGo.transform;   // LiveCoreCameraManager.MainCamera transform (EyeContact Initialize @29978FC)
        var membersRoot = Child(live, "Members");
        var flares = Child(camGo.transform, "Flares"); Child(flares, "Flare1"); Child(flares, "Flare2"); Child(flares, "Flare3");   // level35: LiveCoreCameraPostProcessFlare index 0/1/2
        var post = cam.gameObject.AddComponent<PostFX>();
        if (Arg("-nopost") != null) post.disabled = true;
        var memberRoots = new Dictionary<int, Transform>();
        var memberIds = new Dictionary<int, int>();
        var originalMemberIds = new Dictionary<int, int>();

        // chXXXX_co0000_facedynamic prefabs: eyes, mouth and eye bones, merged into each member's head (see FaceRig.cs).
        var facePrefabs = new Dictionary<string, GameObject>();
        foreach (var e in manifest.assets.Where(x => x.table == "member_model"))
        {
            AssetBundle fb;
            if (!byHex.TryGetValue(e.asset_path_hex, out fb) || !fb.GetAllAssetNames().Any(n => n.EndsWith("_facedynamic.prefab"))) continue;
            foreach (var go in fb.LoadAllAssets<GameObject>())
                if (go.name.EndsWith("_facedynamic")) facePrefabs[go.name.Substring(0, 6)] = go;
        }
        foreach (var e in manifest.assets.Where(x => x.table == "member_model"))
        {
            AssetBundle tb;
            if (!byHex.TryGetValue(e.asset_path_hex, out tb)) continue;
            foreach (var t in tb.LoadAllAssets<LLAS.Scene.Live.Components.MemberFacialAnimationDataTable>())
                MemberFacial.Tables[t.name.ToLowerInvariant()] = t;
            if (MemberFacial.Tables.Count == 0 && tb.GetAllAssetNames().Any(n => n.Contains("animationdata")))
                Debug.LogWarning("[FACE] table bundle has no loadable MemberFacialAnimationDataTable: " + string.Join(",", tb.LoadAllAssets().Select(o => o == null ? "null" : o.GetType().Name + ":" + o.name).ToArray()));
        }
        Debug.Log("[FACE] expression tables: " + MemberFacial.Tables.Count + ", face prefabs: " + facePrefabs.Count);
        LoadMark("face prefabs and tables");
        var faces = new List<KeyValuePair<int, MemberFacial>>();
        var faceInfo = new Dictionary<MemberFacial, KeyValuePair<SifasStubTypes.MemberFaceData, Material>>();
        var faceChara = new Dictionary<MemberFacial, string>();
        var swings = new List<SwingSim>();
        float hz; if (float.TryParse(Arg("-swinghz") ?? "", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out hz) && hz > 1f) SwingSim.Hz = hz;
        bool noFaces = Arg("-nofaces") != null;

        // -order <id1,...,id9> / -lineup <member[:suit],...>: custom deck, one entry per position.
        foreach (var m in manifest.members) originalMemberIds[m.position] = m.member_id;
        var lineup = lineupArg;
        if (!string.IsNullOrEmpty(lineup))
        {
            // (indexer, not ToDictionary: two positions of one member in a manifest must not end the load; as UnusedMemberModels)
            var original = new Dictionary<int, string>(); foreach (var x in manifest.members) original[x.member_id] = x.asset_path_hex;
            var originalSuit = new Dictionary<int, int>(); foreach (var x in manifest.members) originalSuit[x.member_id] = x.suit_id;
            var suits = manifest.suits ?? new Suit[0];
            var entries = lineup.Split(',');
            foreach (var m in manifest.members)
            {
                // entry i = custom deck slot i = deck position i; it lands in timeline slot card_position (m.position)
                int di = (m.deck_position > 0 ? m.deck_position : m.position) - 1;
                if (di < 0 || di >= entries.Length) continue;
                var parts = entries[di].Split(':');
                int member, suit = 0, view = 1;
                if (!int.TryParse(parts[0].Trim(), out member) || (parts.Length > 1 && !int.TryParse(parts[1].Trim(), out suit)) || (parts.Length > 2 && !int.TryParse(parts[2].Trim(), out view)))
                { Debug.LogError("[MV] lineup: unreadable entry \"" + entries[di] + "\" for position " + m.position + ": the MV's own member kept"); continue; }
                if (member == 0) continue;   // 0: keep the MV's own member (a deck slot of an arcade HD girl, MvDeckUi.Lineup)
                string hex = null;
                if (suit != 0 && view == 1) { var su = suits.FirstOrDefault(x => x.suit_id == suit); if (su != null && su.member_id == member) hex = su.asset_path_hex; }
                if (hex == null && suit != 0) hex = LoadLocalSuit(suit, view, member, byHex, facePrefabs);   // custom deck outfit outside this MV's manifest
                if (hex == null && suit == 0 && !original.TryGetValue(member, out hex)) { var su = suits.FirstOrDefault(x => x.member_id == member); if (su != null) hex = su.asset_path_hex; }
                if (hex == null) { Debug.LogError("[MV] lineup: no fetched outfit for member " + member + (suit != 0 ? " suit " + suit : "") + " at position " + m.position); continue; }
                m.member_id = member; m.asset_path_hex = hex;
                int sid; m.suit_id = suit != 0 ? suit : originalSuit.TryGetValue(member, out sid) ? sid : suits.Where(x => x.member_id == member).Select(x => x.suit_id).FirstOrDefault();   // the outfit hex above came from this suit
            }
            LoadMark("lineup");
        }
        var attachByModel = new Dictionary<string, string>();   // model bundle hex -> m_suit_attach key of the position that uses it (SuitAttach)
        ArcHd.PrefetchOutfits(manifest.members.Select(x => x.member_id));   // the chosen arcade outfits load on worker threads from here (AttachOutfits builds them)
        foreach (var m in manifest.members.OrderBy(x => x.position))
        {
            AssetBundle mb; string late;
            if (!byHex.TryGetValue(m.asset_path_hex, out mb) && skippedModels.TryGetValue(m.asset_path_hex, out late))
            {   // UnusedMemberModels thought no position keeps it: open it now (not expected; the deck resolution differs)
                Debug.LogWarning("[MV] member model " + m.asset_path_hex + " was skipped but is used at position " + m.position + ": opened now");
                mb = D3DTextures.LoadBundle(late);
                if (mb != null) { bundles.Add(mb); loadedFiles.Add(late); byHex[m.asset_path_hex] = mb; skippedModels.Remove(m.asset_path_hex); }
            }
            if (mb == null) { Debug.LogError("[MV] member bundle missing " + m.position); continue; }
            var prefab = mb.LoadAllAssets<GameObject>().FirstOrDefault();
            var slot = Child(membersRoot, "Member" + m.position);
            memberRoots[m.position] = slot; memberIds[m.position] = m.member_id;
            if (prefab == null) { Debug.LogError("[MV] no prefab for member " + m.position); continue; }
            var model = Instantiate(prefab, slot);
            model.name = "Model";
            // m_suit_attach colour variant ("[P]" / "[B]" / "[Y]"): the original's model with the textures of its attach table
            // (SuitAttach.cs), before the face merge copies the head material. The swap is on the bundle's shared materials:
            // a second position on the same model bundle with another attach (or none) would show the same colours (logged).
            var attachKey = SuitAttach.KeyOf(m.suit_id); string otherKey;
            if (attachByModel.TryGetValue(m.asset_path_hex, out otherKey) && otherKey != attachKey)
                Debug.LogWarning("[SUIT] member " + m.position + " suit " + m.suit_id + ": model " + m.asset_path_hex + " is also used with attach " + (otherKey ?? "none") + ": the texture swap is on the shared materials, so both positions show the variant colours");
            attachByModel[m.asset_path_hex] = attachKey;
            SuitAttach.Apply(model, m.suit_id, m.position);
            var anim = model.GetComponent<Animator>() ?? model.GetComponentInChildren<Animator>();
            if (anim != null) { anim.applyRootMotion = false; anim.cullingMode = AnimatorCullingMode.AlwaysAnimate; }
            GameObject facePrefab;
            // Rina-chan Board: CommonCoreMemberHead.ExistsMask 0x27C3588 (Head_Face/mesh_facedots) comes before the face merge.
            var boardHead = model.GetComponentsInChildren<Transform>(true).FirstOrDefault(x => x.name == "Head_All" && x.Find("Head_Face/mesh_facedots") != null);
            if (!noFaces && boardHead != null)
            {
                var dots = boardHead.Find("Head_Face/mesh_facedots");
                dots.localPosition = Vector3.forward * 0.001f;                                   // BoardMaskOffset (UtilVector.Forword3 * 0.001)
                var ov = boardHead.Find("Head_Face/mesh_mask/Mask_DisplayOverlayparts"); if (ov != null) ov.localPosition = Vector3.forward * 0.001f;
                foreach (var r in dots.GetComponentsInChildren<MeshRenderer>()) r.enabled = r.name.Contains("neutral");   // DisableMaskDotRenderer 0x2F684CC
                var faceT = boardHead.Find("mesh_face");
                var fc = boardHead.gameObject.AddComponent<MemberFacial>();
                fc.board = true;
                faces.Add(new KeyValuePair<int, MemberFacial>(m.position, fc));
                var boardFace = faceT != null ? faceT.GetComponent<LLAS.Components.Members.MemberFace>() : null;
                faceInfo[fc] = new KeyValuePair<SifasStubTypes.MemberFaceData, Material>(boardFace != null ? boardFace.memberFaceData : null, null);
                faceChara[fc] = prefab.name.Substring(0, 6);
                Debug.Log("[FACE] " + prefab.name + ": Rina-chan Board (" + dots.GetComponentsInChildren<MeshRenderer>(true).Length + " face dot renderers)");
            }
            else if (!noFaces && facePrefabs.TryGetValue(prefab.name.Substring(0, 6), out facePrefab))
            {
                SifasStubTypes.MemberFaceData faceData; Material headMat;
                var headAll = FaceMerge.Merge(model, facePrefab, out faceData, out headMat);
                if (headAll != null)
                {
                    var fc = headAll.gameObject.AddComponent<MemberFacial>();
                    faces.Add(new KeyValuePair<int, MemberFacial>(m.position, fc));
                    faceInfo[fc] = new KeyValuePair<SifasStubTypes.MemberFaceData, Material>(faceData, headMat);
                    faceChara[fc] = prefab.name.Substring(0, 6);
                }
            }
            else if (!noFaces) Debug.LogWarning("[FACE] no facedynamic prefab for " + prefab.name);
            var eyeRootT = model.GetComponentsInChildren<Transform>(true).FirstOrDefault(x => x.name == "Eye_Root");
            // LiveMemberEyeContact.Initialize 0x29978FC: for i over Members, DeepFind "Eye_Root" (0x2997EBC), Dictionary.Add(i + 1, t)
            // (0x2997F38; a member without Eye_Root is skipped but i still advances). Members[i] is slot Member(i+1)
            // (LiveCoreMemberManager.Initialize 0x2F6887C), so i + 1 == m.position here.
            if (eyeRootT != null) MemberFacial.GazeTargets[m.position] = eyeRootT;
            // LiveCoreMember.Initialize: per-member body proportions before anything caches bone poses.
            var nodeScaling = model.GetComponentInChildren<LLAS.Scene.Live.Components.LiveCoreMemberNodeScaling>(true);
            if (nodeScaling != null && Arg("-noscaling") == null)
            {
                nodeScaling.Initialize();
                Debug.Log("[MV] member " + m.position + " node scaling: " + nodeScaling.ApplyScale(1f) + " nodes, heightScale=" + nodeScaling.HeightScale);
            }
            var swingMgr = model.GetComponentInChildren<LLAS.Components.Members.SwingBoneManager>(true);
            if (swingMgr != null && Arg("-noswing") == null)
            {
                var sim = model.AddComponent<SwingSim>();
                sim.Init(swingMgr, true, m.member_id);
                sim.skirtsafeDisable = SwingSim.SkirtsafeDisableSuit(m.suit_id);   // m_suit_custom3d.skirtsafe_disable (SwingSim.cs)
                swings.Add(sim);
                Debug.Log("[SWING] member " + m.position + ": " + sim.Count + " bones, " + sim.ExtraCount + " arcade extra hair colliders" + (SwingSim.ArcHairStep ? ", arcade hair step on arcade outfits" : ""));
            }
            Debug.Log(string.Format("[MV] member {0} (id {1}) prefab={2} animator={3} avatar={4}", m.position, m.member_id,
                prefab.name, anim != null, anim != null && anim.avatar != null ? anim.avatar.name : "-"));
        }

        // Stage hierarchy the timeline expects: /EntryPoint/Live/Stages/MainStage/{Model, Effect}
        // LiveStagePrefabSpawner.SpawnMain 0x20F6B04 -> Spawn 0x20F6B74: new GameObject("MainStage") under the stage manager
        // (/EntryPoint/Live/Stages) with LiveCoreStage, then SpawnModel and SpawnEffect.
        LoadMark("members (load, faces, scaling, swing)");
        var mainStage = Child(Child(live, "Stages"), "MainStage"); mainStageRoot = mainStage;
        // ModelInstance = GetStageModelRootObject 0x20F6030: the FIRST root of the stage scene whose name contains "mdl"
        // (<>c.b__19_0 0x20F628C, String.Contains; LoadAsync 0x20F6518). SpawnModel 0x20F6DE0 (isPrefab false) only renames it
        // to "Model" and leaves it at the stage-scene root; the bindings reach it through StageSceneBindObjectFinder
        // ("^/.*/MainStage/([^/]+)/?(.*)"). Player difference (kept): the port still moves it under MainStage (world position
        // kept, MainStage is at the origin, so the pose is the same and the live finder resolves the same paths), because
        // LiveEffects (GameObject.Find("MainStage"), LiveCoreStageDisplay) and the ports' Setup(stageRoot) look for the stage
        // model's components (LiveCoreStageModel, LightmapHolder, AxisBillboard, LiveCoreLossyScale, ...) under MainStage.
        if (stageScene.IsValid())
        {
            var modelRoot = stageScene.GetRootGameObjects().FirstOrDefault(g => g.name.Contains("mdl"));
            if (modelRoot != null) { modelRoot.transform.SetParent(mainStage, true); Debug.Log("[MV] stage model " + modelRoot.name + " -> MainStage/Model"); modelRoot.name = "Model"; }
        }
        // EffectPrefab (LiveStageAssetLoader+0x20, stored at LoadAsync 0x20F6578) = the result of StageEffectLoader.LoadAsync
        // 0x2B9EBC8 -> AssetBundleLoader.CacheAndLoadAllAsync<GameObject> (d__13.MoveNext 0x2AEB698 calls back with Result[0]),
        // whose asset loader takes AssetBundle.LoadAllAssetsAsync<GameObject>().allAssets[0] (LoadAsyncAction.AssetLoader
        // <>c__DisplayClass1_1.b__2 0x2AEC234: allAssets non-empty -> allAssets[0] as T). SpawnEffect 0x20F6EF8 then
        // instantiates only that object: InstantiatePrefab 0x296050C = Object.Instantiate(prefab, stage.transform), named
        // "Effect". The other roots of the bundle (fx_spo_sha_01, fx_spo_are_01, fx_spo_sha_02: prefabs the effect references)
        // are never instantiated.
        if (stageEffectBundle != null)
        {
            var all = stageEffectBundle.LoadAllAssets<GameObject>();
            var effectPrefab = all.Length > 0 ? all[0] : null;
            if (effectPrefab != null)
            {
                var inst = Instantiate(effectPrefab, mainStage);
                inst.name = "Effect";
                var container = stageEffectBundle.GetAllAssetNames().FirstOrDefault();
                Debug.Log("[MV] stage effect " + effectPrefab.name + " -> MainStage/Effect (bundle asset " + container + ", " + all.Length + " GameObjects)");
                if (container != null && Path.GetFileNameWithoutExtension(container) != effectPrefab.name.ToLowerInvariant())
                    Debug.LogWarning("[MV] stage effect allAssets[0] " + effectPrefab.name + " is not the bundle's asset " + container);
            }
            else Debug.LogWarning("[MV] stage_effect bundle has no GameObject");
        }

        // Timeline + bindings.
        TimelineAsset timeline = null; TimelineAssetBindingInfo bindings = null;
        foreach (var b in timelineBundles)
        {
            var all = b.LoadAllAssets();
            Debug.Log("[MV] timeline bundle " + b.name + " names=" + string.Join(";", b.GetAllAssetNames()) + " objects=" +
                string.Join(",", all.GroupBy(o => o == null ? "null" : o.GetType().FullName).Select(g => g.Key + "x" + g.Count()).ToArray()));
            var swTyped = System.Diagnostics.Stopwatch.StartNew();   // -diag: what the typed loads below cost (review 7D)
            var tls = b.LoadAllAssets<TimelineAsset>();   // once: the same call was made twice
            timeline = timeline ?? all.OfType<TimelineAsset>().FirstOrDefault() ?? tls.FirstOrDefault();
            bindings = bindings ?? b.LoadAllAssets<TimelineAssetBindingInfo>().FirstOrDefault();
            var gos = tls.Length > 0 ? b.LoadAllAssets<GameObject>() : new GameObject[0];
            if (LoadDiag) Debug.Log("[LOAD] timeline bundle " + b.name + ": typed loads " + swTyped.Elapsed.TotalMilliseconds.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + " ms");
            foreach (var go in gos)
                if (go.name.StartsWith("fx_") && stageSrc == null) { var fx = Instantiate(go, live); fx.name = go.name; }
        }
        // custom stage: the stage MV's timeline prefabs instead of the song's, as that MV places them (CustomStage.cs)
        if (stageSrc != null && stageSrc.timelineBundle != null)
            foreach (var go in stageSrc.timelineBundle.LoadAllAssets<GameObject>())
                if (go.name.StartsWith("fx_")) { var fx = Instantiate(go, live); fx.name = go.name; }
        if (timeline == null && bindings != null) timeline = bindings.timelineAsset as TimelineAsset;
        LoadMark("stage effect and timeline");
        if (timeline == null) throw new InvalidDataException("no TimelineAsset found (bindings ref: " + (bindings != null && bindings.timelineAsset != null ? bindings.timelineAsset.GetType().FullName : "null") + ", " + bundles.Count + " of " + manifest.assets.Length + " bundles loaded)");
        Debug.Log("[MV] timeline " + timeline.name + " duration=" + timeline.duration + " bindings=" + (bindings != null ? bindings.bindingInfos.Count : -1));

        // level35: the PlayableDirector sits on /EntryPoint/Live (m_InitialState 1, m_WrapMode 0, m_DirectorUpdateMode 1).
        // playOnAwake stays off: the game's director has no playableAsset at Awake either (BindTimeline assigns it later and
        // the live is started explicitly), so InitialState 1 plays nothing there.
        director = live.gameObject.AddComponent<PlayableDirector>();
        director.playOnAwake = false;
        director.timeUpdateMode = DirectorUpdateMode.UnscaledGameTime;   // Live3D.unity PlayableDirector#97: m_DirectorUpdateMode 1, m_WrapMode 0 (Hold)
        director.extrapolationMode = DirectorWrapMode.Hold;
        // Member prop skeleton (live_prop_skeleton bundle, prefab "ske_so<song>"): LiveCoreMemberManager.FindMemberPropSkeleton
        // 0x2F68D64 expects it as a child of the member manager (/EntryPoint/Live/Members). The timeline bindings name props through
        // it (Members/ske_so2024/Member1/.../RightHand/chp0002), so it is placed before the binding loop; PortMemberProps then
        // merges it into the members (MergeHierarchy 0x296058C) and the bound objects move with it.
        // Game: LivePropSkeletonAssetLoader 0x20F2488 loads m_live_3d_asset.live_prop_skeleton_asset_path, and at the end of
        // LiveDirector.SpawnObjectAsync 0x2926694 (0x2926A94-0x2926BB4) it is Instantiate(prefab, memberManager.transform, false)
        // with name = prefab.name; memberManager.Initialize (merge) runs later in PostprocessInitializeAsync 0x29264A4.
        if (propSkeletonBundle != null)
        {
            var ske = propSkeletonBundle.LoadAllAssets<GameObject>().FirstOrDefault(g => g.transform.parent == null && g.name.StartsWith("ske_"));
            if (ske != null) { var inst = Instantiate(ske, membersRoot, false); inst.name = ske.name; Debug.Log("[MV] prop skeleton " + ske.name + " under Members"); }
            else Debug.LogWarning("[MV] live_prop_skeleton bundle has no ske_* prefab");
        }
        PortSplitScreen.Build(cams, timeline, mainCam);   // OverlayCamera + SplitScreenEffect before the bindings (SubCameraN paths)
        director.playableAsset = timeline;
        // Live3D (level35) /EntryPoint/Live/Global: LiveBaseLightReciever and LiveMemberIKSynchronizer/{BasicIK,InteractiveIK}; the
        // synchronizers' Initialize (Basic 0x2996F28, Interactive 0x2999E44) adds one child per ikInfo entry, BasicIKEffector{i+1} /
        // InteractiveIKEffector{i+1} (SetupEffector 0x2997064 / 0x2999F5C), so the timeline bindings resolve. The behaviour is in
        // LiveEffects (base light) and PortMemberIK (effectors); these objects are the binding targets.
        {
            var global = Child(live, "Global");
            Child(global, "LiveBaseLightReciever");
            var ikSync = Child(global, "LiveMemberIKSynchronizer");
            var basicIK = Child(ikSync, "BasicIK"); var interIK = Child(ikSync, "InteractiveIK");
            var ik = bindings != null ? bindings.ikInfo : null;
            if (ik != null && ik.basicEffectorInfoList != null) for (int i = 0; i < ik.basicEffectorInfoList.Count; i++) Child(basicIK, "BasicIKEffector" + (i + 1));
            if (ik != null && ik.interactiveEffectorInfoList != null) for (int i = 0; i < ik.interactiveEffectorInfoList.Count; i++) Child(interIK, "InteractiveIKEffector" + (i + 1));
        }
        // LiveDirector.PostprocessInitializeAsync 0x292622C: MemberManager.Initialize (prop merge + skeleton Destroy) runs before
        // BindTimeline 0x292656C, which passes PropSkeletonName to the resolver.
        var propSkeletonName = PortMemberProps.Merge(membersRoot, memberRoots);
        PortCulling.Initialize(memberRoots);   // LiveCoreMember.Initialize 0x2F64160: culling cache after the merge, all on Character
        // TimelineAssetReferenceResolver.Resolve 0x295E9B8: track map keyed by GetTrackPath, first entry wins (ContainsKey,
        // TrackAssetReferenceResolver 0x295E65C).
        var trackByPath = new Dictionary<string, TrackAsset>();
        foreach (var t in timeline.GetOutputTracks()) { var k = TrackPath(t); if (!trackByPath.ContainsKey(k)) trackByPath.Add(k, t); }
        var liveRoots = entry.scene.GetRootGameObjects();
        var stageRoots = stageScene.IsValid() ? stageScene.GetRootGameObjects() : new GameObject[0];
        int bound = 0, viaFallback = 0, stageSkipped = 0;
        if (bindings != null)
            foreach (var bi in bindings.bindingInfos)
            {
                if (stageSrc != null && IsStageBinding(bi.bindObjectPath)) { stageSkipped++; continue; }   // custom stage: the song's stage objects are not loaded
                TrackAsset track;
                if (!trackByPath.TryGetValue(bi.playableAssetPath, out track)) { Debug.LogWarning("[MV] no track " + bi.playableAssetPath); continue; }
                // PlayableAssetReferenceResolverBase.Resolve 0x295D8F8: LiveSceneBindObjectFinder, then StageSceneBindObjectFinder.
                var tr = FindLiveBindObject(liveRoots, bi.bindObjectPath, propSkeletonName) ?? FindStageBindObject(stageRoots, bi.bindObjectPath);
                if (tr == null)
                {
                    // Player only: a few binding targets live elsewhere in the port's hierarchy; keep the old global lookup and count it.
                    var g = GameObject.Find(bi.bindObjectPath);
                    if (g != null) { tr = g.transform; viaFallback++; Debug.Log("[MV] binding via GameObject.Find (player fallback): " + bi.bindObjectPath); }
                }
                if (tr == null) { Debug.LogWarning("[MV] no object " + bi.bindObjectPath + " for " + bi.playableAssetPath); continue; }
                // ResolveImpl 0x295FCFC: GameObject type -> the GameObject, else GetComponent(type); null -> no binding.
                // Player substitute: the port's stand-in objects do not carry the game's runtime components (LiveCoreMember,
                // LiveCoreMemberNodeScaling on the slot, IK effectors, ...); the ports read the bound GameObject instead, so a
                // missing component binds the GameObject. Member Animators sit on the slot's "Model" child. (BindTarget)
                var target = BindTarget(tr.gameObject, bi.bindObjectTypeName);
                if (target == null) { Debug.Log("[MV] binding skipped, no " + bi.bindObjectTypeName.Split(',')[0] + " on " + bi.bindObjectPath); continue; }
                director.SetGenericBinding(track, target);
                bound++;
            }
        Debug.Log("[MV] bound " + bound + " tracks" + (viaFallback > 0 ? " (" + viaFallback + " via player fallback)" : "") + (stageSrc != null ? ", " + stageSkipped + " song stage bindings left out (custom stage)" : ""));
        PortQualitySet.Apply(director, timeline, PortSplitScreen.Enabled);   // LiveDirector.BindTimeline 0x2924B2C (call to ApplyLiveQualityToTimeline at 0x2924CDC): after the bindings, before the graph
        PortCulling.SetupMemberVisibility(director, timeline);               // PostprocessInitializeAsync @0x292657C, after BindTimeline
        ArcDance.StageRemap(director, timeline);   // remaster: arcade-only song on a borrowed stage (Arcade/<live>/stage.txt): effects re-timed to the arcade show
        if (stageSrc != null) { GraftStage(timeline, bindings, liveRoots, stageRoots, propSkeletonName); LoadMark("custom stage"); }   // CUSTOM stage: the stage MV's stage tracks (CustomStage.cs)
        // Timeline 1.8 (Unity 6) leaves every track under a muted GroupTrack out of the graph (TrackAsset.IsCompilable checks
        // mutedInHierarchy). The game's Timeline, like 2018's, checks only the track's own flag, and many MVs ship with the
        // Ambient / MemberAmbient groups muted while their tracks are live (10004_1000403: no stage or member ambient, the
        // opening stayed bright). A group is never compiled itself, so clearing the groups' flag gives back the 2018 graph.
        int unmuted = 0;
        System.Action<TrackAsset> unmute = null;
        unmute = tr => { if (tr is GroupTrack) { if (tr.muted) { tr.muted = false; unmuted++; } foreach (var c in tr.GetChildTracks()) unmute(c); } };
        foreach (var rt in timeline.GetRootTracks()) unmute(rt);
        if (unmuted > 0) Debug.Log("[MV] muted groups cleared (2018 Timeline ignores a group's mute): " + unmuted);
        // SetupFacialTrackMute (LiveDirector.InitializeMemberHead 0x2924D04) for every member slot, before the graph is built:
        // the Rina-chan Board's EyeRina / MouthRina tracks or the normal Eye / LipSync tracks, whatever the MV shipped
        int facialMutes = 0;
        foreach (var pos in memberRoots.Keys)
            facialMutes += MemberFacial.SetupFacialTrackMute(timeline, pos, faces.Any(f => f.Key == pos && f.Value.board));
        if (facialMutes > 0) Debug.Log("[MV] facial track mutes set (SetupFacialTrackMute): " + facialMutes);
        // Build the graph now: TimelinePlayable.CompileTrackList sorts every track's clips by start (TrackAsset.SortClips),
        // so the clip arrays the mixers read below are in mixer-input order, as in the game.
        director.RebuildGraph();
        LiveMixerV2.Bind(director, timeline);
        foreach (var s in swings) s.director = director;
        var stageModel = mainStage.GetComponentInChildren<LLAS.Scene.Live.Components.LiveCoreStageModel>(true);
        if (stageModel != null && stageModel.audiencesPoint != null) MemberFacial.GazeTargets[22] = stageModel.audiencesPoint.transform;
        foreach (var f in faces) f.Value.Init(director, timeline, f.Key, faceInfo[f.Value].Key, faceInfo[f.Value].Value, faceChara[f.Value], ArcDance.PartId(f.Key, memberIds, originalMemberIds));

        var stageFx = mainStage.GetComponentInChildren<LLAS.Scene.Live.Components.LiveCoreStageEffect>(true);
        var shadowPrefabs = stageFx != null ? stageFx.memberShadowPrefabs : null;
        int shadowCount = 0;
        foreach (var sc in membersRoot.GetComponentsInChildren<LLAS.Components.Members.ShadowComponent>(true)) { sc.Initialize(shadowPrefabs); shadowCount++; }
        Debug.Log("[MV] member shadows: " + shadowCount + " components, stage shadow prefabs: " + (shadowPrefabs != null ? string.Join(",", shadowPrefabs.Where(p => p != null).Select(p => p.name).ToArray()) : "none"));
        LoadMark("bindings, graph, faces, shadows");
        if (fixShaders) yield return null;
        if (fixShaders) ShaderFixer.FixAll();
        LoadMark("shader fix");
        if (Arg("-testtexinfo") != null)   // TEST: stage textures as loaded (format, mips, filter, aniso, bias)
            foreach (var r in mainStage.GetComponentsInChildren<Renderer>(true))
                foreach (var m in r.sharedMaterials) if (m != null)
                    foreach (var p in m.GetTexturePropertyNames()) { var tx = m.GetTexture(p) as Texture2D; if (tx != null)
                        Debug.Log(string.Format("[TEXINFO] {0} {1} {2} {3} {4}x{5} {6} mips={7} filter={8} aniso={9} bias={10}", r.name, m.name, p, tx.name, tx.width, tx.height, tx.format, tx.mipmapCount, tx.filterMode, tx.anisoLevel, tx.mipMapBias)); }
        if (!MvSettings.OriginalUi && Arg("-nofxup") == null) FxUpscale(mainStage);
        LoadMark("fx upscale");
        // CUSTOM 4.4 (MvSettings.AnisoMax, default on, off with -originalui): anisotropic filtering 16x on every mipmapped
        // texture of the stage, effects and members (the phone bundles carry aniso 1-8), so floors and walls at grazing angles
        // stay sharp. QualitySettings Enable = per-texture levels as set here. The global mode is put back to the project's
        // value when the option is off, so "Game" after a 16x MV in the same session matches a fresh start.
        if (projectAniso == null) projectAniso = QualitySettings.anisotropicFiltering;
        if (!MvSettings.AnisoMax) QualitySettings.anisotropicFiltering = projectAniso.Value;
        else
        {
            QualitySettings.anisotropicFiltering = AnisotropicFiltering.Enable;
            int n = 0;
            foreach (var tx in Resources.FindObjectsOfTypeAll<Texture2D>())
                if (tx.mipmapCount > 1 && tx.anisoLevel < 16) { tx.anisoLevel = 16; n++; }
            Debug.Log("[MV] anisotropic filtering 16x on " + n + " textures");
        }
        LoadMark("anisotropic filtering");
        if (Arg("-testposes") != null) StartCoroutine(TestPoses(memberRoots));   // TEST: per-member skeleton motion vs game culling
        if (Arg("-nofx") == null)
        {
            var effectRoot = mainStage.Find("Effect") ?? mainStage;
            effects = entry.AddComponent<LiveEffects>(); effects.originalIds = originalMemberIds; effects.Init(director, timeline, post, memberRoots, effectRoot, memberIds);
        }
        if (PostFX.Grade != null) Destroy(PostFX.Grade);   // static: an earlier MV's grade must not stay on (DontSave: destroyed, not dropped)
        PostFX.Grade = null;
        Remaster.Apply(entry, membersRoot, cam, post);   // remaster PoC (-remaster plus|lil|uts), after LiveEffects took its material lists
        RealShadows.Apply(entry, membersRoot, mainStage);   // CUSTOM real member shadows (Look > Shadows; off = the game's foot blobs)
        if (Arg("-nomembers") != null) membersRoot.gameObject.AddComponent<HideRenderers>();   // TEST: an empty stage (stage picker pictures)
        if (PostFX.Vivid && PostFX.Grade == null)   // CUSTOM lights study "colour" (PostFX.Vivid): the remaster grade, tuned toward the game recording
        {
            var g = Resources.Load<Shader>("Shaders/RemasterGrade");
            if (g != null && g.isSupported)
            {
                PostFX.Grade = new Material(g) { hideFlags = HideFlags.DontSave };
                PostFX.Grade.SetFloat("_Vibrance", 0.25f); PostFX.Grade.SetFloat("_Contrast", 0.30f); PostFX.Grade.SetFloat("_Lift", 0f);   // contrast 0.15 -> 0.30 (2026-11-28 GLOW_REVIEW.md, Vivid against the game recording)
            }
        }
        Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[LIGHT] look {0}: game scale {1}, glow x{2:F2} radius +{3:F1}, colour {4}", PostFX.LightLook, PostFX.PostScale, PostFX.GlowGain, PostFX.GlowRadius, PostFX.Grade != null && PostFX.Vivid));
        Debug.Log("[LIGHT] glow " + (PostFX.GlowMode == MvSettings.GlowSharp ? "sharp" : PostFX.GlowOn ? "game" : "off") + ", strength " + Mathf.RoundToInt(PostFX.GlowK * 100f) + " %, depth of field " + (PostFX.DofOn ? "on " + Mathf.RoundToInt(PostFX.DofK * 100f) + " %" : "off"));   // Look > Bloom / Bloom strength / Depth of field (-glow / -glowstrength / -dof)
        LoadMark("effects, remaster, grade");
        ArcHd.AddSlots(memberRoots, memberIds);   // arcade HD girls beyond the donor's slots (1380: Saint Snow), before the arcade dance
        ArcDance.Attach(entry, director, memberRoots, memberIds, camGo.transform, work, post, originalMemberIds);   // arcade dance/camera (-arcdance / -arccam), before the first Evaluate (rest pose)
        LoadMark("arcade HD slots and arcade dance");
        ArcHd.Attach(entry, director, memberRoots, memberIds, originalMemberIds);   // arcade HD outfit test (-archd, only with -arcade), also before the first Evaluate
        ArcHd.AttachOutfits(entry, director, memberRoots, memberIds, originalMemberIds);   // arcade outfits chosen per member (setting / -arcoutfit), any song, also before the first Evaluate
        LoadMark("arcade outfits");
        GameObject sifSrcGo; AssetBundle sifSrcBundle, sifSrcFx;
        ArcStageShow.SifasSource = SifasShowSource(out sifSrcGo, out sifSrcBundle, out sifSrcFx);   // SIFAS-only song: the _03 MV's timeline (and stage effect, for the coloring colours) for ArcSifShow
        ArcStageModel.Attach(entry, live, mainStage, memberRoots);   // arcade stage (-arcstage <id> / Custom Stage): replaces the donor or own stage, after the placement fit (SIFAS-only songs: placed under the formation)
        ArcStageShow.SifasSource = null;
        MemberShadowRecv.Attach(entry, live);   // CUSTOM the members' shadow on SIFAS outfits (arcade map on arcade stages, Look > Shadows Real elsewhere)
        SifArcLights.Attach(entry, mainStage, membersRoot, cam);   // CUSTOM Stage lights > Arcade: SIFAS stage beams / lamps in the arcade's look (not under an arcade stage)
        ArcStageDress.AttachSong(entry, director);   // outfit illumination (d106) by the song's dress events on any stage, unless the arcade stage show attached it
        if (sifSrcGo != null) Destroy(sifSrcGo);
        if (sifSrcBundle != null) sifSrcBundle.Unload(true);   // ArcSifShow made its records at Attach and keeps nothing of the asset
        if (sifSrcFx != null) sifSrcFx.Unload(true);

        // Pose the scene at the start time before the (slow) song load, so the first frames aren't the unevaluated stage
        // (no floor, T-pose) while the WAV decodes.
        director.time = startAt;
        director.Evaluate();
        LoadMark("first evaluate");

        // Song: started in Load (StartMusic: decoded on a worker thread meanwhile). The timeline starts at music t=0.
        if (Arg("-nomusic") == null)
        {
            string wav = musicFile; var req = musicReq;
            if (req != null)
            {
                while (!req.isDone) yield return null;
                var clip = req.Clip();   // registered with AudioDeviceWatch (reloaded after an audio reset)
                if (clip != null)
                {
                    music = entry.AddComponent<AudioSource>();
                    music.clip = ownClip = clip; music.playOnAwake = false; music.loop = false; AudioDeviceWatch.Watch(music);
                    music.volume = MvSettings.MusicVolume;   // CUSTOM volume (1 with -originalui); MvUi.Begin keeps it for its fades
                    Debug.Log("[MV] music " + Path.GetFileName(wav) + " " + clip.length + "s");
                }
                else Debug.LogWarning("[MV] could not load music " + wav + ": " + req.error);
                DisposeReq();
            }
        }

        LoadMark("music");
        if (UiLoading.Busy) UiLoading.Run(UiLoading.Hide());   // case (c): wipe out once the MV starts
        director.time = startAt;
        director.Play();
        if (music != null) { music.time = (float)startAt; music.Play(); }
        playStartRT = Time.realtimeSinceStartup; watchLen = Math.Max(0.0, Duration - startAt);   // the -quit watchdog (Update)
        mvUi.director = director; mvUi.music = music;
        mvUi.musicFinished = () => musicFinished;
        mvUi.onExit = ExitMv;   // LiveMvScene OnStopLiveMv / OnBreakLiveMv -> LiveMusicSelect
        mvUi.Begin();
        Lyrics.Attach(mvUi, () => director.time);   // custom 4.3: user LRC subtitles on the MV clock (nothing without a file)
        CameraModes.Attach(gameObject, mainCam, director, mvUi, post, corrector, memberRoots, memberIds);   // custom 4.5: camera modes (library/docs/CAMERA_MODES.md); off with -originalui
        MvSeekBar.Attach(gameObject, this, mvUi);   // custom: YouTube-style progress bar (off with -originalui)
        if (MvApp.FromUi) UiTest.Attach(this);
        float tp; if (float.TryParse(Arg("-testpause") ?? "", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out tp)) StartCoroutine(TestPause(tp));
        if (float.TryParse(Arg("-testpausereset") ?? "", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out tp)) StartCoroutine(TestPauseReset(tp));
        StartCoroutine(Reveal());
        if (PostFX.BloomTrace) { Time.captureFramerate = 60; director.timeUpdateMode = DirectorUpdateMode.GameTime; }   // TEST: fixed 60 fps clock
        int recEvery;
        if (int.TryParse(Arg("-record") ?? "", out recEvery) && recEvery > 0) StartCoroutine(Record(timeline, recEvery));
        else StartCoroutine(Screenshots(timeline));
    }

    IEnumerator Record(TimelineAsset timeline, int every)
    {
        // The fixed record clock (recK) and the frame names (musicMs) only move in SyncMusic, which runs only with a song: without
        // one every frame was saved as rec_000.000.png on the director's own clock (audit 2026-11-30 #3). Refused instead.
        if (music == null || music.clip == null)
        {
            Debug.LogError("[MV] -record needs the song (its fixed clock runs on the music sync): no music (-nomusic, or no bgm file loaded), nothing recorded");
            if (quitWhenDone) Application.Quit(1);
            yield break;
        }
        Directory.CreateDirectory(shotDir);
        float from = 0f, to = (float)timeline.duration;
        float.TryParse(Arg("-recordfrom") ?? "0", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out from);
        float tmp; if (float.TryParse(Arg("-recordto") ?? "", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out tmp)) to = tmp;
        // the clock stops at the song's end (SyncMusic: Min(t, MusicLength)); a borrowed stage's donor timeline runs longer
        // than the arcade song, so waiting for its end (or a -recordto past the song) never finished and never quit
        if (music != null && music.clip != null && to > music.clip.length - 1e-3f)
        {
            float end = Mathf.Min((float)timeline.duration, (int)(music.clip.length * 1000f) * 0.001f);
            if (end < to - 1e-3f) Debug.Log("[MV] -record: stops at the song's end " + end.ToString("F3") + " s (asked " + to.ToString("F3") + " s)");
            to = end;
        }
        // Same path as the real game under the oracle hook (library/oracle/RESULTS.md): frame k gets GetTimeSyncedWithAudio =
        // round(k*1000/60) ms through SyncMusic (director.time = ms/1000 + DeferredEvaluate), Time.deltaTime = 1/60 for physics
        // and particles; the director keeps its game update mode. Frames are labelled with the ms the timeline was given.
        int rh; recHz = int.TryParse(Arg("-recordhz") ?? "", out rh) && rh >= 30 ? rh : 60;   // -recordhz (TEST): the fixed clock at another rate
        Time.captureFramerate = recHz;
        if (Arg("-fast") != null) Application.targetFrameRate = -1;   // TEST (sweeps): no 60 fps cap; the fixed 60 fps capture clock keeps the frames identical
        if (music != null) music.mute = true;
        Debug.Log("[MV] -record: fixed particle seeds on " + FxSeeds.Apply() + " systems (FxSeeds.cs)");
        recording = true; recK = Mathf.RoundToInt(startAt * recHz);   // -start s under -record: the 60 fps clock starts at s (test aid: a shot at T from T-10 s is pixel-identical)
        int frame = 0, saved = 0;
        while (director.state == PlayState.Playing && director.time < to - 1e-4)
        {
            yield return new WaitForEndOfFrame();
            if (director.time >= from - 1e-4 && frame++ % every == 0)
            {
                PostFX.Save(Path.Combine(shotDir, string.Format(System.Globalization.CultureInfo.InvariantCulture, "rec_{0:000.000}.png", musicMs * 0.001)));
                saved++;
            }
        }
        Debug.Log("[MV] recorded " + saved + " frames " + from + "-" + to + "s");
        yield return null; yield return null;
        if (quitWhenDone) Application.Quit();
    }
    // TEST (-testposes): every 0.25 s of timeline, per member: summed local-rotation change of all bones since the last
    // sample (degrees; 0 = frozen pose) and the game's culling state.
    IEnumerator TestPoses(Dictionary<int, Transform> memberRoots)
    {
        var bones = new Dictionary<int, Transform[]>(); var last = new Dictionary<int, Quaternion[]>();
        foreach (var kv in memberRoots) { var b = kv.Value.GetComponentsInChildren<Transform>(true); bones[kv.Key] = b; last[kv.Key] = b.Select(x => x.localRotation).ToArray(); }
        double next = 0.25;
        while (true)
        {
            yield return new WaitForEndOfFrame();
            if (director == null || director.time < next) continue;
            next = director.time + 0.25;
            var sb = new System.Text.StringBuilder("[POSE] t=" + director.time.ToString("F2"));
            foreach (var kv in bones.OrderBy(k => k.Key))
            {
                var prev = last[kv.Key]; float sum = 0f;
                for (int i = 0; i < kv.Value.Length; i++) { if (kv.Value[i] == null) continue; var q = kv.Value[i].localRotation; sum += Quaternion.Angle(prev[i], q); prev[i] = q; }
                sb.Append(" m" + kv.Key + (PortCulling.IsCulled(kv.Key) ? "C" : "") + "=" + sum.ToString("F0"));
            }
            Debug.Log(sb.ToString());
        }
    }
    // TEST: pause with the menu open at timeline t for 1.5 s (screenshot pause.png), then resume; logs what moved.
    // TEST (-testpausereset <t>, audit A-17): at director time t pause, seek to 0 (the music paused at sample 0), reset the
    // audio (as an output device change does), resume, and log whether the MV plays on from 0
    IEnumerator TestPauseReset(float t)
    {
        while (director.time < t) yield return null;
        mvUi.SendMessage("OnBackKey"); mvUi.SendMessage("OnBackKey");
        yield return new WaitForSecondsRealtime(0.5f);
        SeekTo(0);
        yield return new WaitForSecondsRealtime(0.5f);
        Debug.Log(string.Format("[TEST] paused at 0: music {0} samples, playing {1}", music.timeSamples, music.isPlaying));
        AudioDeviceWatch.TestReset("-testpausereset");
        yield return new WaitForSecondsRealtime(0.5f);
        mvUi.ResumeLiveMv();
        for (int i = 0; i < 3; i++)
        {
            yield return new WaitForSecondsRealtime(1f);
            Debug.Log(string.Format("[TEST] after resume: director {0:F3}, music {1:F3}, playing {2}, finished {3}, state {4}, clip {5}, director {6}", director.time, music.time, music.isPlaying, musicFinished, mvUi.state, music.clip != null ? "set" : "null", director.state));
        }
    }
    IEnumerator TestPause(float t)
    {
        while (director.time < t) yield return null;
        mvUi.SendMessage("OnBackKey"); mvUi.SendMessage("OnBackKey");   // C6: Playing -> Paused, then Paused -> menu
        double d0 = director.time; float m0 = music != null ? music.time : 0f;
        yield return new WaitForSecondsRealtime(1.5f);
        yield return new WaitForEndOfFrame();
        { var shot = new Texture2D(Screen.width, Screen.height, TextureFormat.RGB24, false); shot.ReadPixels(new Rect(0, 0, Screen.width, Screen.height), 0, 0); shot.Apply();
          Directory.CreateDirectory(Path.GetFullPath(shotDir)); File.WriteAllBytes(Path.Combine(Path.GetFullPath(shotDir), "pause.png"), shot.EncodeToPNG()); Destroy(shot); }
        Debug.Log(string.Format("[TEST] paused: director {0:F3} -> {1:F3}, music {2:F3} -> {3:F3}, timeScale {4}, state {5}", d0, director.time, m0, music != null ? music.time : 0f, Time.timeScale, mvUi.state));
        double dp = director.time; float rt0 = Time.realtimeSinceStartup;
        mvUi.ResumeLiveMv();
        // the first frames after the resume: director step against the paused time and the wall clock (a stale music clock
        // showed as a first step of up to 71 ms past the wall clock, then steps of 0 until the audio caught up)
        for (int i = 0; i < 12; i++)
        {
            yield return null;
            Debug.Log(string.Format("[TEST] resume frame {0}: director +{1:F1} ms, wall +{2:F1} ms, music {3:F3}", i, (director.time - dp) * 1000.0, (Time.realtimeSinceStartup - rt0) * 1000f, music != null ? music.time : 0f));
        }
        yield return new WaitForSecondsRealtime(0.5f);
        Debug.Log(string.Format("[TEST] resumed: director {0:F3}, music {1:F3}, state {2}", director.time, music != null ? music.time : 0f, mvUi.state));
        if (Arg("-testexit") != null) { mvUi.SendMessage("OnBackKey"); yield return new WaitForSecondsRealtime(0.5f); mvUi.SendMessage("BreakLiveMv"); }   // TEST: pause menu Exit
    }
    // LiveMvScene.OnEnter: an m_live_movie row (and movie mode) -> LiveMvMovieScene instead of the 3D live
    IEnumerator RunMovie(Manifest manifest)
    {
        var ui = gameObject.AddComponent<MvUi>();
        ui.liveId = manifest.live_id; ui.mvDirName = new DirectoryInfo(mvDir).Name;
        mvUi = ui;
        AudioClip clip = null;
        var named = string.IsNullOrEmpty(manifest.bgm_file) ? null : Path.GetFullPath(Path.Combine(mvDir, SifasDownload.AudioPaths.Native(manifest.bgm_file)));
        var wav = SifasDownload.AudioPaths.Resolve(named);   // a .wav name finds its kept .awb
        if (wav != null)
        {
            var req = pendingReq = AudioLoad.Start(wav);
            while (!req.isDone) yield return null;
            // as the 3D path: a song that does not load leaves clip null (MvMovie.Run then leaves the MV)
            clip = ownClip = req.Clip();   // registered with AudioDeviceWatch
            if (clip == null) Debug.LogError("[MOVIE] could not load the song " + wav + ": " + req.error);
            DisposeReq();
        }
        else Debug.LogError("[MOVIE] no song file " + (named ?? "(manifest has no bgm_file)"));
        var src = gameObject.AddComponent<AudioSource>(); src.clip = clip; src.playOnAwake = false; src.loop = false;
        src.volume = MvSettings.MusicVolume;   // CUSTOM volume (1 with -originalui)
        if (startAt > 0f) src.time = startAt;
        var mv = gameObject.AddComponent<MvMovie>();
        mv.ui = ui; mv.music = src;
        playStartRT = Time.realtimeSinceStartup; watchLen = clip != null ? Math.Max(0.0, clip.length - startAt) : 0.0;   // the -quit watchdog (Update; the video load counts in its margin)
        Lyrics.Attach(ui, () => src.time);   // custom 4.3 (movie MVs: the music time)
        // CUSTOM audio-only song (2D-only lives, Planner.PlanSong): no movie; the jacket (songs.json path under ui/data) is shown
        string bg = !string.IsNullOrEmpty(manifest.background_file) ? Path.GetFullPath(Path.Combine(mvDir, SifasDownload.AudioPaths.Native(manifest.background_file)))
            : manifest.audio_only && !string.IsNullOrEmpty(manifest.jacket) ? Path.Combine(MvApp.UiDataDir, manifest.jacket) : "";
        if (manifest.audio_only) Debug.Log("[MOVIE] audio only: " + Path.GetFileName(wav ?? "-") + (clip != null ? " " + clip.length.ToString("F1") + " s" : " (no audio)") + ", jacket " + (File.Exists(bg) ? Path.GetFileName(bg) : "none"));
        yield return mv.Run(string.IsNullOrEmpty(manifest.movie_file) ? "" : Path.GetFullPath(Path.Combine(mvDir, SifasDownload.AudioPaths.Native(manifest.movie_file))),
            bg, ExitMv, manifest.audio_only);   // stepped by Start, as the rest of the load
        if (MvApp.FromUi && ui.state == MvUi.State.Playing) UiTest.Attach(this);   // TEST steps on a started movie MV too (not after a Fail)
        float tp; if (float.TryParse(Arg("-testpause") ?? "", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out tp))
        {
            while (src.time < tp) yield return null;
            ui.SendMessage("OnBackKey");
            yield return new WaitForSecondsRealtime(1f);
            ui.ResumeLiveMv();
        }
        if (shots.Count > 0) Directory.CreateDirectory(shotDir);   // File.WriteAllBytes below does not create it
        foreach (var t in shots)   // TEST: whole-screen captures at music times
        {
            while (src.time < t && src.isPlaying) yield return null;
            yield return new WaitForEndOfFrame();
            var vpc = GetComponent<UnityEngine.Video.VideoPlayer>();
            { var vpt = vpc != null ? vpc.targetTexture : null; var sp = Path.Combine(shotDir, string.Format("shot_{0:000.00}s.png", t));
              if (vpt != null) UiTest.SaveTexture(vpt, sp);
              else if (manifest.audio_only) ScreenCapture.CaptureScreenshot(sp);   // the jacket is OnGUI: the back buffer (UiTest screencap)
              else UiTest.SaveCameras(sp); }   // the video frame, not the window: black when minimized
            Debug.Log("[MOVIE] screenshot at music " + src.time.ToString("F3") + " video " + (vpc != null ? vpc.time.ToString("F3") : "-"));
            yield return null;
        }
        if (quitWhenDone && shots.Count > 0) { yield return new WaitForSecondsRealtime(0.5f); Application.Quit(); }
    }

    bool recording;
    MvUi mvUi;
    Camera mainCam;

    // The camera animation and stage state only exist once the timeline has played a frame; show the scene after that.
    IEnumerator Reveal()
    {
        LoadMark("rest of the start frame");
        yield return null; yield return new WaitForEndOfFrame();
        LoadMark("first frame (hand bake wait, first render)");
        LoadDone();
        if (Arg("-memlog") != null) MemLog();
        if (mainCam != null) mainCam.cullingMask = PortSplitScreen.MainMask;   // the game mask never has layer 20 (OverlayCamera draws it)
        if (mainCam != null && ArcStageModel.Built) mainCam.backgroundColor = ArcStageModel.ClearColour;   // arcade stage: white once the live runs
    }

    IEnumerator Screenshots(TimelineAsset timeline)
    {
        if (shots.Count > 0) Directory.CreateDirectory(shotDir);   // only when -shots asked for some: a normal play left an empty shots folder in the game folder
        foreach (var t in shots)
        {
            // keep waiting through a user pause (Paused / pause menu); stop only at the song's end
            while (director.time < t && (director.state == PlayState.Playing ||
                   (mvUi != null && (mvUi.state == MvUi.State.Paused || mvUi.state == MvUi.State.OpenedMenu)))) yield return null;
            var path = Path.Combine(shotDir, string.Format("shot_{0:000.00}s.png", t));
            if (Arg("-diag") != null) { Diag(); if (effects != null) effects.Dump(director.time); }
            if (Arg("-dumppost") != null) PostFX.DumpNext = Path.ChangeExtension(path, null);
            yield return new WaitForEndOfFrame();
            if (Arg("-screencap") != null) ScreenCapture.CaptureScreenshot(path);   // whole screen incl. overlays (dark filter, bars, popup)
            else PostFX.Save(path);
            Debug.Log("[MV] screenshot " + path + " at " + director.time);
            yield return null; yield return null;
        }
        if (quitWhenDone)
        {
            if (shots.Count == 0)
                while (director.time < timeline.duration - 0.05 && director.state == PlayState.Playing) yield return null;
            yield return new WaitForSeconds(0.5f);
            Application.Quit();
        }
    }

    float pauseAt = -1f;
    // test-mode watchdog (-quit, not -record): never hang. The limit is the MV's playable length from the playback start plus
    // 60 s (test pauses, shot writes), at least 240 s from the process start (load included; also the limit while loading). A
    // flat 240 s cut full-length songs and late shots and quit with code 0 (audit 2026-11-30 #4); a watchdog quit is exit code 2.
    float playStartRT = -1f; double watchLen; bool watchdogQuit;
    float WatchdogLimit() { return playStartRT < 0f ? 240f : Mathf.Max(240f, playStartRT + (float)watchLen + 60f); }
    void Update()
    {
        if (quitWhenDone && !recording && !watchdogQuit && Time.realtimeSinceStartup > WatchdogLimit())
        { watchdogQuit = true; Debug.LogError("[MV] watchdog quit at " + Time.realtimeSinceStartup.ToString("F0") + " s (limit " + WatchdogLimit().ToString("F0") + " s)"); Application.Quit(2); }
        if (fxUp.Count > 0) FxCheck();
        // CUSTOM showcase N / B (next / previous MV), only while the MV runs or is paused (not during the start load, with the
        // pause menu open or after the end, like MvSeekBar); before the director check, so video MVs (no director) skip too
        if (mvUi != null && Showcase.Active && (mvUi.state == MvUi.State.Playing || mvUi.state == MvUi.State.Paused) && (Input.GetKeyDown(KeyCode.N) || Input.GetKeyDown(KeyCode.B)))
        { mvUi.state = MvUi.State.Finalizing; Showcase.Step(Input.GetKeyDown(KeyCode.N) ? 1 : -1); }
        if (director == null) return;
        // TEST -pauseat <s>: pause (as a tap) once the timeline reaches s, to compare a frame with a reference video
        if (pauseAt < 0) { float pa; pauseAt = float.TryParse(Arg("-pauseat") ?? "", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out pa) ? pa : float.MaxValue; }
        if (mvUi != null && mvUi.state == MvUi.State.Playing && director.time >= pauseAt) { pauseAt = float.MaxValue; mvUi.PauseLiveMv(); Debug.Log("[MV] paused at " + director.time.ToString("F2")); }
        // CUSTOM arrow-key seek (MvSettings.SeekStep, default 5 s; kept with -originalui as a player tool, the game cannot seek),
        // in the same states as N / B above
        if (mvUi != null && (mvUi.state == MvUi.State.Playing || mvUi.state == MvUi.State.Paused))
        {
            if (Input.GetKeyDown(KeyCode.RightArrow)) SeekTo(director.time + MvSettings.SeekStep);
            if (Input.GetKeyDown(KeyCode.LeftArrow)) SeekTo(director.time - MvSettings.SeekStep);
        }
        if (music != null && music.clip != null) SyncMusic();
        // No playable song (user 12-09 audit, ship.md #3): a missing or undecodable .awb/.hca/.ogg left music null, so
        // musicFinished (set only in SyncMusic) never came and the MV froze on its last frame; a Showcase stopped advancing.
        // The director then runs on its own clock (Hold at the end): its end is the MV's end. -nomusic (test runs) keeps the
        // old behaviour (the run's own -shots/-quit ends it).
        else if (!musicFinished && director.time >= director.duration - 1e-3 && mvUi != null && mvUi.state == MvUi.State.Playing && Arg("-nomusic") == null)
        { musicFinished = true; Debug.LogWarning("[MV] no playable music: the MV ends at the timeline's end (" + director.duration.ToString("F2") + " s)"); }
        if (frameStats) FrameStats();
    }

    // Player-only seek (arrow keys ±5 s, MvSeekBar): moves the timeline and the music together (the game's
    // LiveTimeSynchronizer.SeekTime also moves both). A backward jump restarts the V2 mixer windows (LiveMixerV2.ResetAll);
    // a forward one is the mixers' own "maybe skipped" path. Culling, cameras, lights and spawned particles follow t.
    public static MvPlayer Current { get { return inst; } }
    // Duration: SyncMusic never lets the director pass the music's end (Min(MusicPlayingTime, MusicLength)), so the playable
    // length is the shorter of the two; a seek beyond the music would be pulled back by the next SyncMusic.
    public double Duration { get { return director == null ? 0 : music != null && music.clip != null ? Math.Min(director.duration, music.clip.length) : director.duration; } }
    public double PlayTime { get { return director != null ? director.time : 0; } }
    public static int SeekCount;   // every seek (ArcSwing starts the arcade cloth again at the new time, any seek distance)
    public void SeekTo(double t)
    {
        if (director == null) return;
        SeekCount++;
        t = Math.Max(0.0, Math.Min(Duration - 0.05, t));
        if (t < director.time) LiveMixerV2.ResetAll();
        director.time = t;
        if (music != null && music.clip != null && t < music.clip.length)
        {
            music.time = (float)t; musicFinished = false; musicMs = (int)(t * 1000.0); syncClock = -1; seekUs = (long)(t * 1e6);
            // the last played position is the new one: a seek back from the song's last second left it there, and one frame with
            // the source not yet playing then took the song for played to its end (SyncMusic, PlayedToEnd; audit 12-05 DEEP 4.1)
            musicLastSamples = (int)Math.Min((long)(t * music.clip.frequency), (long)music.clip.samples);
            if (!music.isPlaying && director.state == PlayState.Playing) music.Play();
        }
        // paused (or not started): nothing evaluates the graph (SyncMusic skips a paused director), so pose the new time now;
        // otherwise the camera and members keep the pre-seek pose until Resume
        if (director.state != PlayState.Playing) director.Evaluate();
        Debug.Log("[MV] seek " + t.ToString("F2"));
    }

    // TEST (UiTest mvexit): leave the MV like the pause menu's Exit
    // TEST (UiTest mvmenu): open the pause menu as the seek bar's menu button does
    public void TestMenu() { if (mvUi != null) mvUi.OpenMenuNow(); }
    public void TestExit() { if (mvUi != null) mvUi.Broke = true; ExitMv(); }   // Broke: a showcase stops, as with Exit

    // LiveMusicMachine.Update/UpdateMusic 0x299F3DC (script order 0) -> CallOnSyncMusicTime -> LiveTimeSynchronizer.SyncMusicPlayingTime
    // 0x20F7BD8, every frame:
    //   t = Sound.GetTimeSyncedWithAudio(playbackId) (int ms); if (t >= 1) MusicPlayingTime = t, where set_MusicPlayingTime
    //   0x299DCC0 stores Math.Min(t, MusicLength);
    //   if the player stopped: IsFinishedMusic = true, MusicPlayingTime = MusicLength (OnFinishMusic);
    //   director.time = Max(0, Min(MusicPlayingTime * 0.001, duration));
    //   if (IsFinishedMusic) director.DeferredEvaluate() (tail call 0x20F7CD0) else if (director.state != Paused)
    //   director.DeferredEvaluate() (0x20F7D08); DeferredEvaluate = PlayableDirector 0x52582E4.
    // The director itself keeps running on UnscaledGameTime between syncs. The game's clock is CRI's synced playback time;
    // here it is the AudioSource sample position.
    int musicMs; bool musicFinished;
    // -framestats: frame-time and director-step statistics every 10 s (pacing diagnostics, not game logic)
    bool frameStats = System.Environment.CommandLine.Contains("-framestats"); double fsLast = -1; float fsStart;
    readonly List<float> fsDt = new List<float>(); readonly List<double> fsStep = new List<double>();
    long fsMem = -1, fsAlloc; int fsAllocN, fsGc = -1;   // managed heap growth per frame (GC.GetTotalMemory; a frame with a collection adds 0)
    void FrameStats()
    {
        if (director.state != PlayState.Playing) { fsLast = -1; fsMem = -1; return; }
        long mem = GC.GetTotalMemory(false); if (fsMem >= 0) { if (mem > fsMem) fsAlloc += mem - fsMem; fsAllocN++; } fsMem = mem; if (fsGc < 0) fsGc = GC.CollectionCount(0);
        double t = director.time; if (fsLast >= 0) { fsDt.Add(Time.unscaledDeltaTime * 1000f); fsStep.Add((t - fsLast) * 1000.0); } fsLast = t;
        if (Time.realtimeSinceStartup - fsStart < 10f || fsDt.Count < 10) return;
        fsStart = Time.realtimeSinceStartup;
        System.Func<IEnumerable<double>, string> st = v => { var a = v.ToList(); double m = a.Average(); double sd = Math.Sqrt(a.Sum(x => (x - m) * (x - m)) / a.Count); return string.Format("mean {0:F2} sd {1:F2} min {2:F2} max {3:F2}", m, sd, a.Min(), a.Max()); };
        Debug.Log(string.Format("[FRAMES] t={0:F1} n={1} frame ms: {2} | director step ms: {3} | zero steps {4}, steps>25ms {5}", t, fsDt.Count, st(fsDt.Select(x => (double)x)), st(fsStep), fsStep.Count(x => x <= 0.01), fsStep.Count(x => x > 25)));
        int gc = GC.CollectionCount(0);
        Debug.Log(string.Format("[FRAMES] managed alloc {0:F1} KB/frame over {1} frames, {2} collections", fsAllocN > 0 ? fsAlloc / 1024.0 / fsAllocN : 0.0, fsAllocN, gc - fsGc));
        fsAlloc = 0; fsAllocN = 0; fsGc = gc; fsMem = -1;
        fsDt.Clear(); fsStep.Clear();
    }
    // Sound.GetTimeSyncedWithAudio 0x24DF974 = Max(0, CriAtomExPlayback.GetTimeSyncedWithAudio 0x1F1F4C8) -> native
    // criAtomExPlayback_GetTimeSyncedWithAudio (APK lib/arm64-v8a/libcri_ware_unity.so 0xAB100) = µs of 0xAB138 / 1000 when > 0.
    // 0xAB138 reads, under the server lock (0x75A68), est [s+0x78], stamp [s+0x80] and cap [s+0x98] and returns
    // min(est + (now - stamp), cap), or est alone while the playback is paused. The server tick 0x7541C (0x754F0..0x75870)
    // writes them, with pos = the voice's played samples * 1e6 / rate (0x78F78) and adv = pos - prevPos (+0x88):
    //   held at the top (tol +0x90 >= 1 and est == prevPos + tol, 0x757A0): if adv >= 1 { tol -= adv; anchorStamp = now };
    //     pos < anchor -> nothing is published this tick; else anchor = pos, tol = 71428 µs;
    //   first tick (anchorStamp +0x68 == 0): anchor +0x70 = pos, anchorStamp = now; else 2 * adv > tol -> tol = min(2 * adv, 71428);
    //   est = anchor + (now - anchorStamp); est > pos + tol -> est = pos + tol, re-anchored there; est < pos - tol -> est = pos,
    //   re-anchored there; cap = pos + tol.
    // The clock runs on the system timer and is only pulled back into the band around the audio position. Here tick and read
    // are merged at the read (CRI ticks on its own thread and the reader extrapolates from the last tick, capped), pos =
    // AudioSource.timeSamples (moves once per DSP block), now = a Stopwatch. Not modelled: the tick's other branch 0x7556C
    // (est += min(adv, elapsed), taken when the flags +0x31/+0x32 are set; what sets them was not traced).
    double syncClock = -1; long seekUs = -1, syncEst, syncPrevPos, syncAnchor, syncAnchorStamp, syncTol;
    static readonly System.Diagnostics.Stopwatch syncWatch = System.Diagnostics.Stopwatch.StartNew();
    int recK, recHz = 60;
    int SyncedWithAudio()
    {
        if (recording) return (int)Math.Round(++recK * 1000.0 / recHz);   // -record: the oracle's fixed 60 fps music clock
        long pos = (long)music.timeSamples * 1000000L / music.clip.frequency;
        long now = (long)(syncWatch.ElapsedTicks * (1000000.0 / System.Diagnostics.Stopwatch.Frequency));
        if (syncClock < 0 && seekUs >= 0 && music.isPlaying)
        {   // player-only seek while playing, or the resume after a pause (SyncMusic): the audio position stays at the seek point
            // until the mixer refills (a few frames), and a first tick with tol 0 would hold the clock there too (the same frames shown again). Start the clock at the
            // seek point on the timer instead, with CRI's full band (71428 µs) so it runs on until the audio moves.
            syncEst = syncAnchor = syncPrevPos = seekUs; syncAnchorStamp = now; syncTol = 71428;
        }
        else if (syncClock < 0 || !music.isPlaying)
        {   // start, pause: back to the audio position, next tick is a first tick
            syncEst = syncAnchor = syncPrevPos = pos; syncAnchorStamp = -1; syncTol = 0;
        }
        else
        {
            long adv = pos - syncPrevPos; bool publish = true;
            if (syncTol >= 1 && syncEst == syncPrevPos + syncTol)
            {   // 0x757A0
                if (adv >= 1) { syncTol -= adv; syncPrevPos = pos; syncAnchorStamp = now; }
                if (pos < syncAnchor) publish = false;
                else { syncAnchor = pos; syncTol = 71428; }
            }
            if (publish)
            {   // 0x757EC
                syncPrevPos = pos;
                if (syncAnchorStamp < 0) { syncAnchor = pos; syncAnchorStamp = now; }
                else if (2 * adv > syncTol) syncTol = Math.Min(2 * adv, 71428L);
                long est = syncAnchor + (now - syncAnchorStamp);
                if (est > pos + syncTol) { est = syncAnchor = pos + syncTol; syncAnchorStamp = now; }
                else if (est < pos - syncTol) { est = syncAnchor = pos; syncAnchorStamp = now; }
                syncEst = est;
            }
        }
        seekUs = -1;
        syncClock = syncEst / 1000.0;
        return (int)Math.Max(0L, syncEst / 1000);
    }

    int musicLastSamples; float musicRetryAt;   // the music's position at the last frame it played (SyncMusic: did it play to its end?)
    void SyncMusic()
    {
        if (director.state != PlayState.Playing && !musicFinished)
        {   // player-only pause: the game pauses the music machine too. The clock that ran before the pause is dropped here: the
            // resume puts the music back at the director's time (MvUi.FadeRoutine) and starts as a seek there (SyncedWithAudio),
            // otherwise the first tick extrapolated from the pre-pause anchor (est + the whole pause), clamped to pos + tol, and
            // then held at the top until the audio caught up (a jump of up to 71 ms, then a freeze; audit 2026-11-30 #1)
            if (syncClock >= 0) { syncClock = -1; seekUs = (long)(director.time * 1e6); }
            return;
        }
        // An audio reset (output device change) stops every source and unloads the clip (frequency 0, which threw in
        // SyncedWithAudio every frame while the director ran on unsynced) until AudioDeviceWatch has loaded it again: the
        // picture holds meanwhile, as it does with no output device (AudioDeviceWatch.Interrupted; audit A-17).
        if (!musicFinished && (AudioDeviceWatch.Interrupted || music.clip.loadState != AudioDataLoadState.Loaded || music.clip.frequency <= 0)) syncClock = -1;
        else if (!musicFinished)
        {
            int ms = SyncedWithAudio();
            int musicLength = (int)(music.clip.length * 1000f);   // MusicLength (LiveMusicMachine+0x40, ms); here the decoded clip's length
            if (ms > 0) musicMs = Math.Min(ms, musicLength);       // set_MusicPlayingTime 0x299DCC0: Min(t, MusicLength)
            if (music.isPlaying) musicLastSamples = music.timeSamples;
            else if (!recording)
            {
                // The song ends the MV only when it played to its end: any stop ended the MV and counted a play. Stopped
                // mid-song (UnPause does nothing on a source a reset stopped while paused): go on at the MV's time; a Play
                // that does not take (no audio output): hold the picture, retried once a second.
                if (AudioDeviceWatch.PlayedToEnd(music, musicLastSamples)) { musicFinished = true; musicMs = musicLength; }
                else if (Time.realtimeSinceStartup >= musicRetryAt)
                {
                    int at = (int)Math.Min((long)musicMs * music.clip.frequency / 1000, music.clip.samples - 1);
                    music.timeSamples = Math.Max(0, at); music.Play(); syncClock = -1;
                    Debug.Log("[MV] music stopped at " + (musicMs * 0.001).ToString("F2") + " s before its end: " + (music.isPlaying ? "restarted there" : "does not play (no audio output?), holding"));
                    if (!music.isPlaying) musicRetryAt = Time.realtimeSinceStartup + 1f;
                }
            }
        }
        director.time = Math.Max(0.0, Math.Min(musicMs * 0.001, director.duration));
        if (musicFinished || director.state == PlayState.Playing) director.DeferredEvaluate();
    }

    Transform mainStageRoot;   // TEST (-diag): the stage, for the [DIAGFX] list
    void Diag()
    {
        var cam = Camera.main ?? FindFirstObjectByType<Camera>();
        if (cam != null) Debug.Log(string.Format("[DIAG] t={0:F2} camera pos={1} rot={2} fov={3} cullingMask={4}", director.time, cam.transform.position, cam.transform.eulerAngles, cam.fieldOfView, cam.cullingMask));
        // the stage's lights on screen (non-member renderers drawn this frame), biggest screen area first: name, path, material, screen box
        if (cam != null && mainStageRoot != null)
        {
            var vis = new List<KeyValuePair<float, string>>();
            foreach (var r in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
            {
                if (!r.enabled || !r.isVisible || r.sharedMaterial == null || r is SkinnedMeshRenderer || !r.gameObject.activeInHierarchy) continue;
                var b = r.bounds; var mn = new Vector2(float.MaxValue, float.MaxValue); var mx = new Vector2(float.MinValue, float.MinValue); bool front = false;
                for (int i = 0; i < 8; i++)
                {
                    var p = cam.WorldToViewportPoint(b.center + Vector3.Scale(b.extents, new Vector3((i & 1) * 2 - 1, (i & 2) - 1, (i & 4) / 2 - 1)));
                    if (p.z > 0) front = true; mn = Vector2.Min(mn, p); mx = Vector2.Max(mx, p);
                }
                if (!front) continue;
                mn = Vector2.Max(mn, Vector2.zero); mx = Vector2.Min(mx, Vector2.one);
                float area = Mathf.Max(0, mx.x - mn.x) * Mathf.Max(0, mx.y - mn.y);
                if (area <= 0) continue;
                var path = r.name; for (var t = r.transform.parent; t != null; t = t.parent) path = t.name + "/" + path;
                vis.Add(new KeyValuePair<float, string>(area, string.Format("[DIAGFX] {0:F3} {1} mat={2} shader={3} box=({4:F2},{5:F2})-({6:F2},{7:F2})", area, path, r.sharedMaterial.name, r.sharedMaterial.shader.name, mn.x, mn.y, mx.x, mx.y)));
            }
            foreach (var kv in vis.OrderByDescending(k => k.Key).Take(60)) Debug.Log(kv.Value);
        }
        var members = GameObject.Find("/EntryPoint/Live/Members");
        if (members == null) return;
        foreach (Transform slot in members.transform)
        {
            var model = slot.Find("Model");
            if (model == null) continue;
            var anim = model.GetComponentInChildren<Animator>(true);
            var hips = anim != null && anim.isHuman ? anim.GetBoneTransform(HumanBodyBones.Hips) : null;
            var rs = model.GetComponentsInChildren<Renderer>(true);
            foreach (var r0 in rs.Take(2)) foreach (var m0 in r0.sharedMaterials)
                if (m0 != null && m0.HasProperty("_AmbientColor"))
                    Debug.Log(string.Format("[DIAG]    mat {0} shader={1} amb={2} tint={3} rimC={4} rimI={5} rimP={6} rimDir={7} kw={8}", m0.name, m0.shader.name, m0.GetColor("_AmbientColor"), m0.GetColor("_TintColor"),
                        m0.HasProperty("_RimlightColor") ? m0.GetColor("_RimlightColor").ToString() : "-", m0.HasProperty("_RimglightIntensity") ? m0.GetFloat("_RimglightIntensity") : -1f,
                        m0.HasProperty("_RimglightPower") ? m0.GetFloat("_RimglightPower") : -1f, m0.HasProperty("_RimlightDirection") ? m0.GetVector("_RimlightDirection").ToString() : "-", string.Join(" ", m0.shaderKeywords)));
            Debug.Log(string.Format("[DIAG] {0} active={1} layer={2} renderers={3} enabled={4} visible={5} hips={6} scale={7}",
                slot.name, model.gameObject.activeInHierarchy, model.gameObject.layer, rs.Length,
                rs.Count(r => r.enabled && r.gameObject.activeInHierarchy), rs.Count(r => r.isVisible),
                hips != null ? hips.position.ToString() : "-", model.lossyScale));
            foreach (var r in rs.Take(4))
                Debug.Log(string.Format("[DIAG]    {0} {1} active={2} enabled={3} layer={4} bounds={5} mat={6}", r.GetType().Name, r.name,
                    r.gameObject.activeInHierarchy, r.enabled, r.gameObject.layer, r.bounds, r.sharedMaterial != null ? r.sharedMaterial.shader.name : "null"));
        }
    }

    static string TrackPath(TrackAsset t)
    {
        var parts = new List<string>();
        for (PlayableAsset p = t; p is TrackAsset; p = ((TrackAsset)p).parent as PlayableAsset)
            parts.Insert(0, p.name);
        return "/" + string.Join("/", parts.ToArray());
    }

    static Transform Child(Transform parent, string name)
    {
        var t = parent.Find(name);
        if (t != null) return t;
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        return go.transform;
    }

    static void AddComponentByName(GameObject go, string fullName)
    {
        var type = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(fullName)).FirstOrDefault(x => x != null);
        if (type != null) go.AddComponent(type);
    }
}

// TEST (-nomembers): every renderer under the Members root off each frame after the timeline ran (activation tracks and member
// setup turn objects back on), so a frame shows the stage alone; used for the stage picker pictures of arcade stages the arcade
// has no thumbnail for (notes/arcade_stage/thumbs)
public class HideRenderers : MonoBehaviour
{
    void LateUpdate() { foreach (var r in GetComponentsInChildren<Renderer>(true)) r.enabled = false; }
}
