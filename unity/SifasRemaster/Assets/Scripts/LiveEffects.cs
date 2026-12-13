using System.Collections.Generic;
using System.Linq;
using LLAS.Components.Timeline;
using LLAS.Scene.Live;
using LLAS.Scene.Live.Components;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;

// Timeline-driven member lighting, stage lighting/LED colouring, overlay particles and post-FX parameters,
// re-implementing the game's LiveMixerBase mixers (re/SPEC_lighting_post.md). Every numeric field is a weighted sum
// from zero; bools/enums/ints come from the clip with the largest weight.
public partial class LiveEffects : MonoBehaviour
{
    static readonly Color White = Color.white, Clear = new Color(0, 0, 0, 0), WhiteA0 = new Color(1, 1, 1, 0);
    static readonly Color Invalid = new Color(-0.5f, -0.5f, -0.5f, -0.5f);   // UtilColor.InvalidColor (.cctor 0x2961028)
    static bool IsInvalid(Color c) { return c.a < 0f; }                         // UtilColor.IsInvalidColor 0x2960EA8

    PlayableDirector director;
    PostFX post;

    // One entry per member slot (LiveCoreMember): its LiveCoreMemberAmbient / LiveCoreMemberRimlight materials and the
    // member ambient / rimlight tracks bound to it as (output-track order, clips). The game runs one mixer per track on the
    // same member components, so the slot's base light, ambient and rim results compose on one shared state.
    class MemberLight
    {
        public int slot; public List<Material> ambMats, rimMats;
        public readonly List<KeyValuePair<int, TimelineClip[]>> amb = new List<KeyValuePair<int, TimelineClip[]>>(), rim = new List<KeyValuePair<int, TimelineClip[]>>();
    }
    class StageAmb { public TimelineClip[] clips; public List<Material> mats; public int order; }
    class Emissive { public TimelineClip[] clips; public List<Material> mats; }
    static readonly bool BeamDiag = System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-diag") >= 0;
    class Coloring { public TimelineClip[] clips; public Material mat; public List<Texture> shafts; public int texIndex = int.MinValue;
        public Texture basePal; public Dictionary<int, Texture2D> arcPal, spotPal; public int arcKey = -1; public string diag; }   // arc* / spot*: ArcDance.ArcPalettes (borrowed stage; spot: beam lights only)
    class Spawn { public TimelineClip clip; public CustomControlClip asset; public GameObject inst; public ParticleSystem[] ps; public bool active; }
    class Flare { public TimelineClip[] clips; public int index; }

    readonly List<MemberLight> members = new List<MemberLight>();
    readonly List<StageAmb> stageAmb = new List<StageAmb>();
    readonly List<Emissive> emissives = new List<Emissive>();
    readonly List<Coloring> colorings = new List<Coloring>();
    // LiveCoreStageDisplay runtime state (dump: materialIndex 0x38 = -1 in .ctor 0x2F72728, bgMaterial 0x40, bgTexSt 0x54).
    class Display { public TimelineClip[] clips; public LiveCoreStageDisplay comp; public int index = -1; public Material bg; public Vector4 st; }
    readonly List<Display> displays = new List<Display>();
    // LiveCoreStageEffect.Initialize 0x2F6F4C4 passes enableStageDisplayParticleMask to every display: the quality
    // setting stage_display (m_live_quality_setting, 1 at the Max preset this player reproduces).
    static bool StageDisplayParticleMask { get { return PortQualitySet.Current.StageDisplay; } }
    readonly List<Spawn> spawns = new List<Spawn>();
    readonly List<Flare> flares = new List<Flare>();
    TimelineClip[] baseLight = null;   // GlobalEffect BaseLight track (null = no track in this MV)
    int baseOrder = -1;                // its position among the output tracks (mixers run in output order)
    // LiveCoreStageAmbient receivers of ApplyBaseLightColor 0x2F5FAC0 (per stage: StageModel.ambient 0x20, StageModel.ambients[]
    // 0x28, StageEffect.ambient 0x18), as material lists. Filled only when a base light track exists.
    readonly List<List<Material>> stageBaseReceivers = new List<List<Material>>();
    // Base light values of the current frame (LiveBaseLightMixer, see LateUpdate). Read-only hook for ports that receive
    // ApplyBaseLightColor too (props, single ambients); BaseLightOn = the MV has a base light track.
    public bool BaseLightOn { get { return baseLight != null; } }
    public Color BaseAmbient { get; private set; }
    public Color BaseTint { get; private set; }
    public Color BaseRim { get; private set; }
    public float BaseRimIntensity { get; private set; }
    public float BaseRimSharpness { get; private set; }
    public Vector3 BaseRimDirection { get; private set; }
    TimelineClip[] bloom = new TimelineClip[0], dof = new TimelineClip[0], camOffset = new TimelineClip[0];
    float camOffsetSkipped;   // largest LiveCameraOffset skipped under the arcade camera (log only)
    class Scaling { public TimelineClip[] clips; public LiveCoreMemberNodeScaling node; }
    readonly List<Scaling> scalings = new List<Scaling>();
    // Game layer "Invisible" (TagManager 21); no game camera renders it. Hide/show itself is PortCulling.
    public static int InvisibleLayer { get { return PortCulling.InvisibleLayer; } }
    class Culler { public TimelineClip[] clips; public int slot; public bool culled; }
    readonly List<Culler> cullers = new List<Culler>();
    Transform lens;
    Dictionary<int, Transform> memberRoots;
    double lastT = -1;
    static bool Has(string f) { return System.Array.IndexOf(CmdArgs.All, f) >= 0; }
    static readonly bool donorScaleTest = CmdArgs.Value("-arcdonorscale") == "1";
    static readonly bool noEm = Has("-noemissive"), noAmb = Has("-nostageamb"), noCol = Has("-nocoloring"), noMem = Has("-nomemberlight");
    // An arcade stage replaces the SIFAS one (ArcStageModel.HidesDonor) for an arcade-danced song: the members are lit the arcade
    // way, by the stage's light_data.lgt rig alone (ArcShade on the arcade outfits; the SIFAS head / outfits keep the neutral member
    // light ResetMember writes). The SIFAS MV's member ambient / tint / rim tracks (for an arcade-only song a donor MV of another
    // song, re-timed) are not applied: the arcade has no per-shot character light. Captured on 1380 / st112 (arcade_ref/video/
    // 1380_st112.mp4, 47-48 s): the members are fully lit where those tracks made ours dark-teal silhouettes. SIFAS-only songs
    // on an arcade stage (ArcStageModel.SifasShow: SIFAS dance and camera, the show mapped from their own timeline) keep them.
    bool arcLit;

    // Diagnostic: the active stage clips and resulting values at time t.
    public void Dump(double t)
    {
        if (dumpTimeline != null)
            foreach (var tr in dumpTimeline.GetOutputTracks())
            {
                if (tr is AnimationTrack) continue;
                var path = tr.parent is TrackAsset ? ((TrackAsset)tr.parent).name + "/" + tr.name : tr.name;
                foreach (var c in tr.GetClips())
                {
                    float w = MemberFacial.Blend(c, t);
                    if (w <= 0f || c.asset is MemberLipSyncClip || c.asset is MemberGazeClip) continue;
                    Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[CLIP] t={0:F2} {1} [{2:F3}-{3:F3}] w={4:F3} {5}", t, path, c.start, c.end, w, JsonUtility.ToJson(c.asset)));
                }
            }
        foreach (var s in stageAmb) foreach (var kv in Active(s.clips, t)) { var a = (LiveStageAmbientClip)kv.Key.asset;
            Debug.Log(string.Format("[FXDUMP] t={0:F2} ambient w={1:F2} color={2} tint={3} blend={4} clip={5:F3}-{6:F3} blendIn={7} blendOut={8} easeIn={9} easeOut={10}", t, kv.Value, a.color, a.tintColor, a.blendColor,
            kv.Key.start, kv.Key.end, kv.Key.blendInDuration, kv.Key.blendOutDuration, kv.Key.easeInDuration, kv.Key.easeOutDuration)); }
        for (int i = 0; i < emissives.Count; i++) foreach (var kv in Active(emissives[i].clips, t)) { var a = (LiveStageEmissiveClip)kv.Key.asset;
            Debug.Log(string.Format("[FXDUMP] t={0:F2} emissive{1} w={2:F2} color={3} int={4} mats={5}", t, i + 1, kv.Value, a.color, a.intensity,
                string.Join(",", emissives[i].mats.Select(m => m.name + "/" + m.shader.name + " kw=" + string.Join(" ", m.shaderKeywords)).ToArray()))); }
        for (int i = 0; i < colorings.Count; i++) foreach (var kv in Active(colorings[i].clips, t)) { var a = (LiveColoringClip)kv.Key.asset;
            Debug.Log(string.Format("[FXDUMP] t={0:F2} coloring{1} w={2:F2} shift={3} tint={4} speed={5}", t, i + 1, kv.Value, a.shift, a.tintColor, a.speed)); }
        foreach (var r in FindObjectsByType<Renderer>(FindObjectsSortMode.InstanceID))
            if (r.enabled && r.gameObject.activeInHierarchy && r.sharedMaterials.Any(m => m != null && (m.shader.name.ToLower().Contains("shadow") || m.name.ToLower().Contains("shadow"))) )
                Debug.Log("[FXDUMP] shadow renderer " + r.name + " parent=" + (r.transform.parent ? r.transform.parent.name : "-") + " pos=" + r.transform.position + " mats=" + string.Join(",", r.sharedMaterials.Where(m => m).Select(m => m.name + "/" + m.shader.name).ToArray()));
        foreach (var s in stageAmb) Debug.Log("[FXDUMP] ambient clips: " + string.Join(" ", s.clips.Select(c => string.Format("[{0:F2}-{1:F2} bi={2:F2} bo={3:F2}]", c.start, c.end, c.blendInDuration, c.blendOutDuration)).ToArray()));
        foreach (var s in stageAmb) Debug.Log("[FXDUMP] stage ambient mats: " + string.Join(", ", s.mats.Select(m => m.name + "/" + m.shader.name).ToArray()));
    }

    static GameObject AsGo(Object o)
    {
        if (o is GameObject) return (GameObject)o;
        if (o is Component) return ((Component)o).gameObject;
        return null;
    }

    // m_member.theme_color (masterdata.db), RGBA8. INFERRED: LiveMemberInfo.Color is the member's theme colour.
    static readonly Dictionary<int, uint> ThemeColor = new Dictionary<int, uint> {
        {1, 0xffa336ff}, {2, 0x7aeeffff}, {3, 0xcebfbfff}, {4, 0x1769ffff}, {5, 0xfff832ff}, {6, 0xff503eff}, {7, 0xc455f6ff}, {8, 0x6ae673ff}, {9, 0xff4f91ff},
        {101, 0xff9547ff}, {102, 0xff9eacff}, {103, 0x27c1b7ff}, {104, 0xdb0839ff}, {105, 0x66c0ffff}, {106, 0xc1cad4ff}, {107, 0xffd010ff}, {108, 0xc252c6ff}, {109, 0xff6fbeff},
        {201, 0xffbfe0ff}, {202, 0xf5ff8aff}, {203, 0xbbedffff}, {204, 0x4a2fedff}, {205, 0xff8246ff}, {206, 0xbe82ffff}, {207, 0xf60e0eff}, {208, 0xb1f69cff},
        {209, 0xd0cee1ff}, {210, 0x24bd8bff}, {211, 0xd6d5caff}, {212, 0xf8c8c4ff} };
    Dictionary<int, int> memberIds = new Dictionary<int, int>();

    // LiveCoreMemberManager.CalculateMemberColor (Ghidra 0x2F6A270): 0 = the clip colour as is, 1 = clip colour x the
    // member's MemberInfo colour, 2 = clip colour x the member's original colour (also the theme colour here), else invalid.
    public Color CalcColor(int type, Color c, int memberPosition)
    {
        if (type == 0) return c;
        if (type == 1) return c * MemberColor(memberPosition - 1);                       // members[pos].MemberInfo.Color (deck member)
        if (type == 2) return c * MemberColor(memberPosition - 1, originalIds);          // LiveCoreMember.OriginalColor (original slot member)
        return Clear;
    }
    public Dictionary<int, int> originalIds = new Dictionary<int, int>();   // position -> m_live_member_mapping member
    List<LivePort> ports = new List<LivePort>();
    public Dictionary<int, Transform> MemberRoots { get { return memberRoots; } }   // timeline slot (1-based) -> member root
    public PlayableDirector Director { get { return director; } }

    Color MemberColor(int index, Dictionary<int, int> ids = null)   // index = position - 1
    {
        int id; uint c;
        if (!(ids ?? memberIds).TryGetValue(index + 1, out id) || !ThemeColor.TryGetValue(id, out c)) return Color.white;
        return new Color(((c >> 24) & 255) / 255f, ((c >> 16) & 255) / 255f, ((c >> 8) & 255) / 255f, (c & 255) / 255f);
    }

    // LiveCoreStageColoring.ApplyPaletteTexture + ApplyMemberColorToColorPalette (RVA 0x2F7134C / 0x2F717C0):
    // pixels with a < 0.51 are member slots: out = Lerp(Color(b,b,b), members[Clamp(floor(r*25.5)-1, 0, 11)].Color, g).
    // the member palettes made here and the ports' own render targets go with the MV (Unity keeps runtime textures until
    // destroyed)
    readonly List<Texture2D> palettes = new List<Texture2D>();
    void OnDestroy()
    {
        foreach (var t in palettes) if (t != null) Destroy(t);
        palettes.Clear();
        SmoothMemberLight = false;   // CUSTOM (LiveEffectsSmooth.cs): read by ArcDance.RimFix
        foreach (var p in ports) { var d = p as System.IDisposable; if (d != null) { try { d.Dispose(); } catch (System.Exception e) { Debug.LogException(e); } } }
    }

    // the palette's texels (row 0 = the texture's bottom row, as Texture2D.GetPixels) with the member slots filled as above; also
    // read by ArcSifShow (a SIFAS-only song's section colour from its coloring tracks)
    public Color[] PalettePixels(Texture src, out int slots)
    {
        var rt = RenderTexture.GetTemporary(src.width, src.height, 0, RenderTextureFormat.ARGB32);
        Graphics.Blit(src, rt);
        var prev = RenderTexture.active; RenderTexture.active = rt;
        var read = new Texture2D(src.width, src.height, TextureFormat.RGBA32, false);
        read.ReadPixels(new Rect(0, 0, src.width, src.height), 0, 0); read.Apply();
        RenderTexture.active = prev; RenderTexture.ReleaseTemporary(rt);
        var px = read.GetPixels();
        Destroy(read);
        slots = 0;
        for (int i = 0; i < px.Length; i++)
        {
            var p = px[i];
            if (p.a >= 0.51f) continue;
            int idx = Mathf.Clamp(Mathf.FloorToInt(p.r * 25.5f) - 1, 0, 11);
            px[i] = Color.Lerp(new Color(p.b, p.b, p.b), MemberColor(idx), p.g);
            slots++;
        }
        return px;
    }

    public Texture2D BuildPalette(Texture src) { Dictionary<int, Texture2D> unused, unused2; return BuildPalette(src, out unused, out unused2, false, false); }
    // arc: also the palette in each arcade light colour of a borrowed-stage song (ArcDance.ArcPalettes, stage colorings only);
    // beam: also in each arcade spot colour (beam lights only, ArcDance.ArcSpots)
    Texture2D BuildPalette(Texture src, out Dictionary<int, Texture2D> arcPal, out Dictionary<int, Texture2D> spotPal, bool arc, bool beam)
    {
        arcPal = null; spotPal = null;
        int slots;
        var px = PalettePixels(src, out slots);
        var dst = new Texture2D(src.width, src.height, TextureFormat.RGB24, false) { name = src.name + "_members" };
        dst.SetPixels(px); dst.Apply(false, true);   // GPU only (no CPU copy kept)
        palettes.Add(dst);
        if (arc) { arcPal = ArcDance.ArcPalettes(px, src.width, src.height, src.name); if (arcPal != null) palettes.AddRange(arcPal.Values); }
        if (arc && beam) { spotPal = ArcDance.ArcPalettes(px, src.width, src.height, src.name, true); if (spotPal != null) palettes.AddRange(spotPal.Values); }
        Debug.Log("[FX] palette " + src.name + " " + src.width + "x" + src.height + " member slots=" + slots);
        return dst;
    }

    TimelineAsset dumpTimeline;
    public void Init(PlayableDirector director, TimelineAsset timeline, PostFX post, Dictionary<int, Transform> memberRoots, Transform effectParent, Dictionary<int, int> memberIdByPosition)
    {
        dumpTimeline = timeline;
        if (memberIdByPosition != null) memberIds = memberIdByPosition;
        this.director = director; this.post = post; this.memberRoots = memberRoots;
        arcLit = ArcStageModel.HidesDonor && !ArcStageModel.SifasShow;
        if (arcLit) Debug.Log("[FX] arcade stage " + ArcStageModel.Requested + ": member ambient / rim tracks off (arcade character light: the stage's light rig)");
        ports = LivePort.CreateAll(this);
        Debug.Log("[PORT] " + string.Join(",", ports.Select(p => p.GetType().Name).ToArray()));
        // LiveCameraOffset of the main camera: MvPlayer adds it to EntryPoint/Live/Cameras/MainCamera (the lens's parent).
        var mainCamRoot = Camera.main != null ? Camera.main.transform.parent : null;
        int order = -1;
        foreach (var t in timeline.GetOutputTracks())
        {
            order++;
            if (t.muted) continue;   // muted by LiveQualityOperator (or authored): not compilable (get_compilable 0x35B8C00), no mixer
            var clips = t.GetClips().ToArray();
            if (clips.Length == 0) continue;
            var a0 = clips[0].asset;
            var go = AsGo(director.GetGenericBinding(t));
            string path = t.parent is TrackAsset ? ((TrackAsset)t.parent).name + "/" + t.name : t.name;
            bool claimed = false;
            foreach (var p in ports) { try { if (p.Bind(t, clips, go, path)) { claimed = true; break; } } catch (System.Exception e) { Debug.LogException(e); } }
            if (claimed) continue;
            if (a0 is LiveMemberAmbientClip || a0 is LiveRimlightClip)
            {
                // Bound to a LiveCoreMember; the slot's entry is shared by its ambient and rimlight tracks.
                int pos = LivePort.MemberSlot(go, t.name);
                Transform root; GameObject target = pos > 0 && memberRoots.TryGetValue(pos, out root) && root != null ? root.gameObject : go;
                if (target == null) { Debug.LogWarning("[FX] no member for " + path); continue; }
                var ml = MemberFor(pos, target);
                (a0 is LiveMemberAmbientClip ? ml.amb : ml.rim).Add(new KeyValuePair<int, TimelineClip[]>(order, clips));
                Debug.Log("[FX] " + path + " " + a0.GetType().Name + " x" + clips.Length + " slot=" + pos + " order=" + order + " mats=" + ml.ambMats.Count + "/" + ml.rimMats.Count);
                Debug.Log("[FX] " + path + " colorTypes=" + string.Join(",", clips.Select(c => c.asset is LiveRimlightClip ? ((LiveRimlightClip)c.asset).colorSpecifiedType : ((LiveMemberAmbientClip)c.asset).colorSpecifiedType).Distinct().Select(x => x.ToString()).ToArray()));
            }
            else if (a0 is LiveBaseLightClip) { baseLight = clips; baseOrder = order; Debug.Log("[FX] " + path + " base light x" + clips.Length + " order=" + order); }
            else if (a0 is LiveStageAmbientClip)
            {
                var mats = new List<Material>();
                // LiveMixerBase.ProcessFrame 0x2B3996C: a null binding exits at cbz x24, so an unbound track does nothing
                if (go == null) { Debug.LogWarning("[FX] " + path + " stage ambient: no binding, no-op"); continue; }
                var model = go.GetComponentInChildren<LiveCoreStageModel>(true);
                var effects = go.GetComponentsInChildren<LiveCoreStageEffect>(true);
                // LiveStageAmbientMixer.IsValidComponent 0x20F5D3C: targetModel = StageModel.Ambient, targetEffect = StageEffect.Ambient,
                // valid only when both are non-null; otherwise the mixer never touches anything.
                if (model == null || model.ambient == null || !effects.Any(fx => fx.ambient != null))
                {
                    Debug.LogWarning("[FX] " + path + " stage ambient: model/effect ambient missing (IsValidComponent false), no-op");
                    continue;
                }
                if (model.ambient.materials != null) mats.AddRange(model.ambient.materials.Where(m => m != null));
                foreach (var se in effects)
                    if (se.ambient != null && se.ambient.materials != null) mats.AddRange(se.ambient.materials.Where(m => m != null));
                stageAmb.Add(new StageAmb { clips = clips, mats = mats.Distinct().ToList(), order = order });
                Debug.Log("[FX] " + path + " stage ambient x" + clips.Length + " mats=" + mats.Count + " order=" + order);
            }
            else if (a0 is LiveStageEmissiveClip)
            {
                var em = go != null ? go.GetComponentInChildren<LiveCoreStageEmissive>(true) : null;
                var mats = em != null && em.materials != null ? em.materials.Where(m => m != null).ToList() : new List<Material>();
                emissives.Add(new Emissive { clips = clips, mats = mats });
                Debug.Log("[FX] " + path + " emissive x" + clips.Length + " mats=" + mats.Count + " bound=" + (go != null ? go.name : "null"));
            }
            else if (a0 is LiveColoringClip)
            {
                var col = go != null ? go.GetComponentInChildren<LiveCoreStageColoring>(true) : null;
                var mat = col != null ? col.material : null;
                Texture basePal = null; Dictionary<int, Texture2D> arcPal = null, spotPal = null;
                if (mat != null)
                {
                    Texture src = col.paletteTexture != null ? (Texture)col.paletteTexture : mat.GetTexture("_PaletteTex");
                    // beam lights: SIFAS names them mat_lit_* (LEDs mat_led_*), checked on all four borrowed-stage donors (ArcStage.cs ArcSpots)
                    bool beam = mat.name.StartsWith("mat_lit_");
                    if (src != null) { basePal = BuildPalette(src, out arcPal, out spotPal, true, beam); mat.SetTexture("_PaletteTex", basePal); }
                }
                colorings.Add(new Coloring { clips = clips, mat = mat, shafts = col != null ? col.lightShaftTextures : null, basePal = basePal, arcPal = arcPal, spotPal = spotPal });
                Debug.Log("[FX] " + path + " coloring shafts=" + (col != null && col.lightShaftTextures != null ? col.lightShaftTextures.Count : -1) + " texIdx=" + string.Join(",", clips.Select(c => ((LiveColoringClip)c.asset).textureIndex.ToString()).Distinct().ToArray()) + " x" + clips.Length + " mat=" + (mat != null ? mat.name + "/" + mat.shader.name : "null"));
            }
            else if (a0 is LiveDisplayClip)
            {
                var comp = go != null ? go.GetComponent<LiveCoreStageDisplay>() : null;
                if (comp == null) { Debug.LogWarning("[FX] " + path + " display: no LiveCoreStageDisplay on binding"); continue; }
                var d = new Display { clips = clips, comp = comp };
                // Initialize 0x2F71F20: a missing material2DReference forces the flag on; with the flag off the renderer gets
                // { material2DReference } and that is the material the ambient colour goes to (SetupDisable... 0x2F721D0).
                bool flag = StageDisplayParticleMask || comp.material2DReference == null;
                if (!flag)
                {
                    d.bg = comp.material2DReference;
                    var r = comp.renderer as Renderer; if (r != null) r.sharedMaterials = new[] { d.bg };
                    d.index = int.MinValue;   // ApplyMaterialIndex never runs without the flag
                }
                displays.Add(d);
                Debug.Log("[FX] " + path + " display x" + clips.Length + " refs=" + (comp.materialReferences != null ? comp.materialReferences.Count : 0)
                    + " idx=" + string.Join(",", clips.Select(c => ((LiveDisplayClip)c.asset).materialIndex.ToString()).Distinct().ToArray()));
            }
            else if (a0 is CustomControlClip)
            {
                // CustomControlClip.CreatePlayable 0x26E7CB0 -> PrefabControlPlayable.Initialize: every clip's prefab is instantiated
                // at graph build, at the scene root (parent null), inactive; ConnectPlayablesToMixer adds Offset to the WORLD position once.
                // The track binding is ignored. The particle seed/weight loop there runs on the inactive instance and finds nothing.
                // CUSTOM, arcade stage prototype (-arcstage): the donor's stage effects are not spawned
                if (ArcStageModel.HidesDonor) { Debug.Log("[FX] " + path + " custom control x" + clips.Length + ": off (-arcstage replaces the donor stage)"); continue; }
                foreach (var c in clips)
                {
                    var cc = (CustomControlClip)c.asset;
                    if (cc.prefabGameObject == null) continue;
                    var inst = Instantiate(cc.prefabGameObject, null, false);
                    inst.name = cc.prefabGameObject.name + " [Timeline]";
                    inst.SetActive(false);
                    inst.transform.position += cc.offset;
                    spawns.Add(new Spawn { clip = c, asset = cc, inst = inst, ps = inst.GetComponentsInChildren<ParticleSystem>(true) });
                }
                Debug.Log("[FX] " + path + " custom control x" + clips.Length +
                    " prefabs=" + string.Join(",", clips.Select(c => ((CustomControlClip)c.asset).prefabGameObject).Where(p => p != null).Select(p => p.name).Distinct().ToArray()));
            }
            else if (a0 is LiveCameraOffsetClip)
            {
                // LiveCameraOffsetMixer.PostProcess 0x2922DD8 drives the LiveCameraOffset (Reserve 0x29227EC, Apply 0x2922974, Clear 0x2922A6C)
                // LiveCameraOffset it is bound to; the main one sits on MainCamera (level35 target = MainCamera/Offset). Sub-camera
                // offsets are PortSplitScreen's; any other binding is not the main camera's.
                if (go == null || mainCamRoot == null || go.transform != mainCamRoot)
                { Debug.LogWarning("[FX] " + path + " camera offset bound to " + (go != null ? go.name : "null") + ": not MainCamera, no-op"); continue; }
                if (camOffset.Length > 0) Debug.LogWarning("[FX] " + path + " second MainCamera offset track; the last one is used");
                camOffset = clips;
                Debug.Log("[FX] " + path + " camera offset -> " + go.name + " x" + clips.Length);
            }
            else if (a0 is LiveMemberScalingClip)
            {
                int pos; Transform root;
                if (!int.TryParse(t.name.Replace("Member", ""), out pos) || !memberRoots.TryGetValue(pos, out root) || root == null) continue;
                var node = root.GetComponentInChildren<LiveCoreMemberNodeScaling>(true);
                if (node != null) scalings.Add(new Scaling { clips = clips, node = node });
            }
            else if (a0 is LiveMemberCullerClip)
            {
                // LiveMemberCullerTrack.CreateTrackMixer 0x292F924: member = director.GetGenericBinding(track) as LiveCoreMember.
                // Player: the binding is the member slot GameObject (substitute), so the slot comes from the bound object.
                int pos = 0;
                for (var p = go != null ? go.transform : null; p != null && pos == 0; p = p.parent)
                    foreach (var kv in memberRoots) if (kv.Value == p) { pos = kv.Key; break; }
                if (pos == 0 || !PortCulling.Has(pos)) { Debug.LogWarning("[FX] " + path + " culler bound to " + (go != null ? go.name : "null") + ": no member, no-op"); continue; }
                cullers.Add(new Culler { clips = clips, slot = pos });
                Debug.Log("[FX] " + path + " culler member " + pos + " x" + clips.Length + " ranges=" + string.Join(" ", clips.Select(c => c.start.ToString("F2") + "-" + c.end.ToString("F2")).ToArray()));
            }
            else if (a0 is LiveBloomClip) { bloom = clips; Debug.Log("[FX] bloom clips x" + clips.Length + " antiFlicker=" + clips.Count(c => ((LiveBloomClip)c.asset).antiFlicker != 0)); }
            else if (a0 is LiveDepthOfFieldClip) dof = clips;
            else if (a0 is LiveFlareClip)
            {
                // The mixer writes settings[index] of its bound LiveCoreCameraPostProcessFlare: Live3D (level35) MainCamera/Flares/Flare1,
                // Flare2, Flare3 with index 0, 1, 2. Track names vary per MV ("Live Flare Track (1)", ...), so the slot comes from the binding.
                int idx = go == null ? -1 : go.name == "Flare1" ? 0 : go.name == "Flare2" ? 1 : go.name == "Flare3" ? 2 : -1;
                if (idx < 0) { Debug.LogWarning("[FX] " + path + " flare track bound to " + (go != null ? go.name : "null") + ": no-op"); continue; }
                flares.Add(new Flare { clips = clips, index = idx });
            }
        }
        // LiveCoreStageDisplay.Initialize 0x2F71F20 runs for every display whether or not a track exists: with the flag off
        // (quality set 1, whose Display tracks are muted) the renderer gets { material2DReference } (0x2F721D0).
        if (!StageDisplayParticleMask)
        {
            var ms = GameObject.Find("MainStage");
            if (ms != null)
                foreach (var dp in ms.GetComponentsInChildren<LiveCoreStageDisplay>(true))
                {
                    if (dp.material2DReference == null) continue;   // flag forced on
                    var r = dp.renderer as Renderer; if (r != null) r.sharedMaterials = new[] { dp.material2DReference };
                    Debug.Log("[FX] display " + dp.name + ": 2D material " + dp.material2DReference.name + " (stage_display 0)");
                }
        }
        var cam = Camera.main; lens = cam != null ? cam.transform : null;
        var mainStage = GameObject.Find("MainStage");
        if (baseLight != null)
        {
            // LiveBaseLightReciever.ApplyBaseLightColor 0x2F5FAC0 reaches every member (Ambient + Rimlight), whether or not it
            // has its own ambient/rim track, and per stage StageModel.ambient, StageModel.ambients[] and StageEffect.ambient.
            foreach (var kv in memberRoots) if (kv.Value != null) MemberFor(kv.Key, kv.Value.gameObject);
            var recv = new HashSet<LiveCoreStageAmbient>();
            if (mainStage != null)
            {
                foreach (var m in mainStage.GetComponentsInChildren<LiveCoreStageModel>(true))
                {
                    if (m.ambient != null) recv.Add(m.ambient);
                    if (m.ambients != null) foreach (var a in m.ambients) if (a != null) recv.Add(a);
                }
                foreach (var se in mainStage.GetComponentsInChildren<LiveCoreStageEffect>(true)) if (se.ambient != null) recv.Add(se.ambient);
            }
            foreach (var r in recv) stageBaseReceivers.Add(r.materials != null ? r.materials.Where(m => m != null).ToList() : new List<Material>());
            Debug.Log("[FX] base light receivers: members=" + members.Count + " stageAmbients=" + stageBaseReceivers.Count);
        }
        foreach (var p in ports) { try { p.Setup(mainStage != null ? mainStage.transform : null, cam); } catch (System.Exception e) { Debug.LogException(e); } }
        foreach (var t in timeline.GetOutputTracks())
        {
            var c0 = t.GetClips().FirstOrDefault();
            Debug.Log("[TRACK] " + (t.parent is TrackAsset ? ((TrackAsset)t.parent).name + "/" : "") + t.name + " " + t.GetType().Name + " clips=" + t.GetClips().Count() + " asset=" + (c0 != null && c0.asset != null ? c0.asset.GetType().Name : "-")
                + (t.muted ? " MUTED" : "")
                + (t is ActivationTrack ? " active=" + string.Join(" ", t.GetClips().Select(c => c.start.ToString("F2") + "-" + c.end.ToString("F2")).ToArray()) : "")
                + (c0 != null && c0.asset is UnityEngine.Timeline.AnimationPlayableAsset && ((UnityEngine.Timeline.AnimationPlayableAsset)c0.asset).clip != null
                   ? " clip=" + ((UnityEngine.Timeline.AnimationPlayableAsset)c0.asset).clip.name : ""));
            if (t.parent is TrackAsset && ((TrackAsset)t.parent).name == "CameraMotion")
                Debug.Log("[CUTS] " + string.Join(" ", t.GetClips().Select(c => c.start.ToString("F4", System.Globalization.CultureInfo.InvariantCulture)).ToArray()));
        }
        Debug.Log(string.Format("[FX] camOffset={0} scaling={1}", camOffset.Length, scalings.Count));
        Debug.Log(string.Format("[FX] members={0} stageAmb={1} emissive={2} coloring={3} spawns={4} bloom={5} dof={6} flares={7}",
            members.Count, stageAmb.Count, emissives.Count, colorings.Count, spawns.Count, bloom.Length, dof.Length, flares.Count));
        try { SmoothInit(timeline); } catch (System.Exception e) { smooth = null; Debug.LogException(e); }   // CUSTOM Member lighting (LiveEffectsSmooth.cs)
    }

    static List<Material> MemberMats(GameObject go)
    {
        return go.GetComponentsInChildren<Renderer>(true).SelectMany(r => r.sharedMaterials).Where(m => m != null && m.HasProperty("_RimglightIntensity")).Distinct().ToList();
    }

    // The slot's entry (created on first use): materials of its LiveCoreMemberAmbient / LiveCoreMemberRimlight (CommonCoreMember
    // .get_Ambient / LiveCoreMember.get_Rimlight, the components both the base light and the member mixers write).
    MemberLight MemberFor(int slot, GameObject target)
    {
        if (slot > 0) foreach (var e in members) if (e.slot == slot) return e;
        var ml = new MemberLight { slot = slot };
        var ac = target.GetComponentInChildren<LiveCoreMemberAmbient>(true);
        var rc = target.GetComponentInChildren<LiveCoreMemberRimlight>(true);
        ml.ambMats = ac != null && ac.materials != null ? ac.materials.Where(m => m != null).ToList() : MemberMats(target);
        ml.rimMats = rc != null && rc.materials != null ? rc.materials.Where(m => m != null).ToList() : ml.ambMats;
        members.Add(ml);
        ResetMember(ml);
        return ml;
    }

    // the property id once per call, not once per material (user 12-09 audit, frame.md item 5: the string overloads hash the name
    // on every call; called for every member material each frame)
    static void SetC(List<Material> ms, string id, Color c) { int k = Shader.PropertyToID(id); foreach (var m in ms) m.SetColor(k, c); }
    static void SetF(List<Material> ms, string id, float f) { int k = Shader.PropertyToID(id); foreach (var m in ms) m.SetFloat(k, f); }
    static void SetV(List<Material> ms, string id, Vector4 v) { int k = Shader.PropertyToID(id); foreach (var m in ms) m.SetVector(k, v); }

    static void ResetMember(MemberLight ml)
    {
        SetC(ml.ambMats, "_AmbientColor", WhiteA0); SetC(ml.ambMats, "_TintColor", White);
        SetF(ml.rimMats, "_RimglightIntensity", 0f); SetF(ml.rimMats, "_RimglightPower", 2f);
        SetC(ml.rimMats, "_RimlightColor", Clear); SetV(ml.rimMats, "_RimlightDirection", new Vector4(0, 1, 0, 0));
        SetF(ml.rimMats, "_OutlineStencilComp", 8f);
    }

    // The clips the track's LiveMixerBase processes this frame, with their input weights (ProcessWithoutSeekV2, see LiveMixerV2).
    static IEnumerable<KeyValuePair<TimelineClip, float>> Active(TimelineClip[] clips, double t)
    {
        return LiveMixerV2.Active(clips);
    }

    void LateUpdate()
    {
        if (director == null) return;
        double t = director.time;
        Shader.SetGlobalFloat("_MusicTime", (float)t);
        // LiveBaseLightMixer (PreProcess 0x292176C, Process 0x2921858, PostProcess 0x2921C08): weighted sums, no normalisation;
        // no active clip -> Invalid / White / Invalid / 0 / 0 / zero. PostProcess always calls ApplyBaseLightColor 0x2F5FAC0, which
        // pushes them to every stage ambient, every member (ambient + rimlight) and every prop. Mixers run in output-track order:
        // a member/stage mixer after the base track composes on these bases; one before it is overwritten by the base calls
        // (they write every property those mixers write, except the stage _BlendColor). Without the track nothing calls it and
        // the component bases keep their .ctor values Invalid / White / Invalid / 0 / 0 / zero.
        Color bAmb = Invalid, bTint = White, bRim = Invalid; float bInt = 0f, bSharp = 0f; Vector3 bDir = Vector3.zero;
        bool bOn = baseLight != null;
        if (bOn)
        {
            bool bAny = false; Color sa = Clear, st = Clear, sr = Clear; float si = 0f, ss = 0f; Vector3 sd = Vector3.zero;
            foreach (var kv in Active(baseLight, t))
            {
                var b = (LiveBaseLightClip)kv.Key.asset; float w = kv.Value; bAny = true;
                sa += CalcColor(b.ambientColorType, b.ambientColor, b.ambientMemberPosition) * w;
                st += CalcColor(b.ambientColorType, b.ambientTintColor, b.ambientMemberPosition) * w;
                sr += CalcColor(b.rimlightColorType, b.rimlightColor, b.rimlightMemberPosition) * w;
                si += b.rimlightIntensity * w; ss += b.rimlightSharpness * w; sd += b.rimlightDirection * w;
            }
            if (bAny) { bAmb = sa; bTint = st; bRim = sr; bInt = si; bSharp = ss; bDir = sd; }
        }
        // CUSTOM Member lighting (LiveEffectsSmooth.cs): smoothK 0 = the game's per-shot keys (nothing below changes), 1 = smooth
        SmoothStep();
        Base authBase = default(Base), smoothBase = default(Base);
        if (smoothK > 0f)
        {
            authBase = new Base { on = bOn, amb = bAmb, tint = bTint, rim = bRim, inten = bInt, sharp = bSharp, dir = bDir };
            smoothBase = bOn ? EvalBase(t, true, null) : authBase;
            if (bOn) { var b = LerpBase(authBase, smoothBase, smoothK); bAmb = b.amb; bTint = b.tint; bRim = b.rim; bInt = b.inten; bSharp = b.sharp; bDir = b.dir; }
        }
        bool bAmbValid = !IsInvalid(bAmb), bRimValid = !IsInvalid(bRim);
        BaseAmbient = bAmb; BaseTint = bTint; BaseRim = bRim; BaseRimIntensity = bInt; BaseRimSharpness = bSharp; BaseRimDirection = bDir;

        // ApplyBaseLightColor, stage part: LiveCoreStageAmbient.ApplyBaseAmbientColor 0x2F601CC (_AmbientColor = invalid ?
        // defaultAmbientColor (.ctor: WhiteAlphaZero) : c) and ApplyBaseTintColor 0x2F60384 (_TintColor = c). Done before the
        // ports so PortSingleAmbient (StageModel.ambients[] with their own track) composes on top as its mixer does.
        if (bOn && !noAmb)
            foreach (var r in stageBaseReceivers) { SetC(r, "_AmbientColor", bAmbValid ? bAmb : WhiteA0); SetC(r, "_TintColor", bTint); }

        foreach (var p in ports) { try { p.Tick(t); } catch (System.Exception e) { Debug.LogException(e); } }

        if (!noMem && !arcLit && smoothK > 0f) SmoothMembers(t, authBase, smoothBase);
        else if (!noMem && !arcLit) foreach (var ml in members)
        {
            if (bOn)
            {
                // ApplyBaseLightColor, member part: LiveCoreMemberAmbient.ApplyBaseAmbientColor 0x2F604F0 (invalid ? defaultAmbientColor
                // WhiteAlphaZero : c), ApplyBaseTintColor 0x2F60A44 (c); LiveCoreMemberRimlight.ApplyBaseRimlightColor 0x2F606A8
                // (invalid ? defaultRimlightColor Clear : c), ApplyBaseIntensity 0x2F607FC (i, stencil 3 if i > 0 else 8),
                // ApplyBaseSharpness 0x2F608B4 (_RimglightPower = s + 1), ApplyBaseDirection 0x2F60964 ((d, 0)).
                SetC(ml.ambMats, "_AmbientColor", bAmbValid ? bAmb : WhiteA0);
                SetC(ml.ambMats, "_TintColor", bTint);
                SetC(ml.rimMats, "_RimlightColor", bRimValid ? bRim : Clear);
                SetF(ml.rimMats, "_RimglightIntensity", bInt);
                SetF(ml.rimMats, "_OutlineStencilComp", bInt > 0 ? 3f : 8f);
                SetF(ml.rimMats, "_RimglightPower", bSharp + 1f);
                SetV(ml.rimMats, "_RimlightDirection", new Vector4(bDir.x, bDir.y, bDir.z, 0));
            }
            foreach (var tr in ml.amb)
            {
                if (bOn && tr.Key < baseOrder) continue;   // runs before the base track: fully overwritten by the base calls
                Color col = Clear, inv = Clear; bool any = false;
                foreach (var kv in Active(tr.Value, t))
                {
                    var a = (LiveMemberAmbientClip)kv.Key.asset; any = true;
                    col += CalcColor(a.colorSpecifiedType, a.color, a.memberPosition) * kv.Value; inv += (White - a.tintColor) * kv.Value;
                }
                // LiveMemberAmbientMixer.PostProcess 0x292F3AC. Processed: ApplyAmbientColor 0x2F670CC (invalid base ? c : base*c),
                // tint = baseTint * (White - Σ(White - tint)*w) (ApplyTintColor 0x2F673CC, tail call at 0x292F4C8). Not processed:
                // ApplyDefaultAmbientColor 0x2F67268 writes defaultAmbientColor only when the base is invalid (a valid base stays),
                // ApplyDefaultTintColor 0x2F67530 (tail call at 0x292F51C) writes defaultTintColor (White).
                if (any) SetC(ml.ambMats, "_AmbientColor", bAmbValid ? bAmb * col : col);
                else if (!bAmbValid) SetC(ml.ambMats, "_AmbientColor", WhiteA0);
                SetC(ml.ambMats, "_TintColor", any ? bTint * (White - inv) : White);
            }
            foreach (var tr in ml.rim)
            {
                if (bOn && tr.Key < baseOrder) continue;   // runs before the base track: fully overwritten by the base calls
                Color col = Clear; float inten = 0, sharp = 0; Vector3 dir = Vector3.zero; bool any = false;
                foreach (var kv in Active(tr.Value, t))
                {
                    var a = (LiveRimlightClip)kv.Key.asset; float w = kv.Value; any = true;
                    col += CalcColor(a.colorSpecifiedType, a.color, a.memberPosition) * w; inten += a.intensity * w; sharp += a.sharpness * w; dir += a.direction * w;
                }
                // LiveRimlightMixer.PostProcess 0x20F41E8. Processed: ApplyRimlightColor 0x2F6C5B4 (invalid base ? c : base*c),
                // ApplyIntensity 0x2F6C788 (base + i), ApplySharpness 0x2F6C8CC (base + 1 + s), direction base + d (
                // ApplyDirection 0x2F6CBE8, tail call at 0x20F4334). Not processed: only ApplyIntensity(0) (tail call at 0x20F4360) = base intensity; colour, power and
                // direction keep their last written values (the base calls when the base track exists).
                if (any)
                {
                    SetC(ml.rimMats, "_RimlightColor", bRimValid ? bRim * col : col);
                    SetF(ml.rimMats, "_RimglightPower", bSharp + 1f + sharp);
                    SetV(ml.rimMats, "_RimlightDirection", new Vector4(bDir.x + dir.x, bDir.y + dir.y, bDir.z + dir.z, 0));
                }
                float iv = bInt + (any ? inten : 0f);
                SetF(ml.rimMats, "_RimglightIntensity", iv);
                SetF(ml.rimMats, "_OutlineStencilComp", iv > 0 ? 3f : 8f);
            }
        }

        if (!noAmb) foreach (var s in stageAmb)
        {
            Color amb = Clear, tint = Clear, blend = Clear; bool any = false;
            foreach (var kv in Active(s.clips, t))
            {
                var a = (LiveStageAmbientClip)kv.Key.asset; float w = kv.Value; any = true;
                // LiveStageAmbientMixer.Process: each colour goes through CalculateMemberColor(type, c, memberPosition)
                amb += CalcColor(a.colorSpecifiedType, a.color, a.memberPosition) * w;
                tint += CalcColor(a.colorSpecifiedType, a.tintColor, a.memberPosition) * w;
                blend += CalcColor(a.colorSpecifiedType, a.blendColor, a.memberPosition) * w;
            }
            // LiveStageAmbientMixer.PostProcess 0x20F5B64 on targetModel and targetEffect: LiveCoreStageAmbient ApplyAmbientColor
            // 0x2F703F8 / ApplyTintColor 0x2F70788 (base as for members); no clip: ApplyDefaultAmbientColor 0x2F70594 writes the
            // default only when the base is invalid, ApplyDefaultTintColor 0x2F708EC writes White, ApplyDefaultBlendColor 0x2F70BEC.
            // A stage ambient track before the base track keeps only its blend (the base calls overwrite ambient and tint).
            if (!(bOn && s.order < baseOrder))
            {
                if (any) SetC(s.mats, "_AmbientColor", bAmbValid ? bAmb * amb : amb);
                else if (!bAmbValid) SetC(s.mats, "_AmbientColor", WhiteA0);
                SetC(s.mats, "_TintColor", any ? bTint * tint : White);
            }
            SetC(s.mats, "_BlendColor", any ? blend : WhiteA0);
        }

        if (!noEm) foreach (var e in emissives)
        {
            Color col = Clear; float inten = 0;
            foreach (var kv in Active(e.clips, t)) { var a = (LiveStageEmissiveClip)kv.Key.asset; col += CalcColor(a.colorSpecifiedType, a.color, a.memberPosition) * kv.Value; inten += a.intensity * kv.Value; }
            SetC(e.mats, "_EmissiveColor", col); SetF(e.mats, "_EmissiveIntensity", inten);
        }

        if (!noCol) foreach (var c in colorings)
        {
            if (c.mat == null) continue;
            float maxW = 0, time = 0, speed = 0; int shift = 0, texIdx = 0; Color tint = Clear;
            foreach (var kv in Active(c.clips, t))
            {
                var a = (LiveColoringClip)kv.Key.asset;
                if (maxW < kv.Value) { maxW = kv.Value; time = (float)(kv.Key.ToLocalTime(t)); shift = a.shift; speed = a.speed; texIdx = a.textureIndex; }
                tint += a.tintColor * kv.Value;
            }
            if (c.arcPal != null || c.spotPal != null)   // CUSTOM borrowed stage: on beam lights the arcade's spot colour (ArcDance.ArcSpotKey),
            {                                            // else its light colour on this span (ArcColorKey), else the donor's
                int ks = c.spotPal != null ? ArcDance.ArcSpotKey(t) : -1, kc = c.arcPal != null ? ArcDance.ArcColorKey(t) : -1;
                int k = ks >= 0 ? 1000 + ks : kc; Texture2D p;
                if (k != c.arcKey)
                {
                    c.mat.SetTexture("_PaletteTex", ks >= 0 && c.spotPal.TryGetValue(ks, out p) ? p : kc >= 0 && c.arcPal.TryGetValue(kc, out p) ? (Texture)p : c.basePal);
                    c.arcKey = k;
                }
                if (c.spotPal != null && BeamDiag)   // -diag: when a beam light shows which arcade colour (visual checks)
                {
                    var st = maxW <= 0 ? "off" : ks >= 0 ? "spot " + ks : kc >= 0 ? "colour " + kc : "donor";
                    if (st != c.diag) { Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[STAGE] {0:F2} s beam {1}: {2}", t, c.mat.name, st)); c.diag = st; }
                }
            }
            c.mat.SetFloat("_Shift", shift);
            c.mat.SetColor("_TintColor", tint); c.mat.SetFloat("_SelfTime", time); c.mat.SetFloat("_Speed", speed);
            // LiveCoreStageColoring.ApplyTextureIndex: _MainTex = lightShaftTextures[index] when the array is non-empty and the index changed
            if (c.shafts != null && c.shafts.Count > 0 && c.texIndex != texIdx && texIdx >= 0 && texIdx < c.shafts.Count)
            { c.mat.SetTexture("_MainTex", c.shafts[texIdx]); c.texIndex = texIdx; }
        }

        // LiveDisplayMixer: PreProcess 0x2927FE8 zeroes scroll / Clear ambient / index 0; Process 0x2928068 sums scroll*w and
        // ambient*w, index = the last processed clip's materialIndex; PostProcess 0x29281BC: ApplyMaterialIndex, ApplyTime(director.time),
        // ApplyScrollSpeed, ApplyAmbientColor, then UpdateMaterial (flag only).
        foreach (var d in displays)
        {
            Vector2 scroll = Vector2.zero; Color amb = Clear; int idx = 0;
            foreach (var kv in Active(d.clips, t)) { var a = (LiveDisplayClip)kv.Key.asset; scroll += a.scrollSpeed * kv.Value; amb += a.ambientColor * kv.Value; idx = a.materialIndex; }
            var refs = d.comp.materialReferences;
            // ApplyMaterialIndex 0x2F72444: on change (and flag set) clamp to the array, renderer.sharedMaterials = { bg, logo },
            // bgTexSt = bg.GetVector(_MainTex_ST).
            if (d.index != int.MinValue && d.index != idx && refs != null && refs.Count > 0)
            {
                d.index = idx;
                var mr = refs[Mathf.Min(Mathf.Max(idx, 0), refs.Count - 1)];
                d.bg = mr.bgMaterial;
                var r = d.comp.renderer as Renderer; if (r != null) r.sharedMaterials = new[] { mr.bgMaterial, mr.logoMaterial };
                if (d.bg != null) d.st = d.bg.GetVector("_MainTex_ST");
            }
            if (d.bg == null) continue;
            d.bg.SetColor("_AmbientColor", amb);                                    // ApplyAmbientColor 0x2F72644
            if (d.index != int.MinValue)
            {   // UpdateMaterial 0x2F726AC: _MainTex_ST = (st.x, st.y, scroll * time)
                float time = (float)director.time;
                d.st.z = scroll.x * time; d.st.w = scroll.y * time;
                d.bg.SetVector("_MainTex_ST", d.st);
            }
        }

        bool seek = lastT < 0 || t < lastT - 0.01 || t > lastT + 0.5;   // first frame counts as a jump (start offset)
        // backward seek: CalcFocusDistance's focus transition keeps absolute start times; before them (time - start) / T is
        // negative, Lerp clamps it to 0 and the focus stayed at the old distance until play passed the old stamp (audit
        // 2026-11-28 #20). The state goes back to "no transition", as at the MV start (the game never seeks).
        if (lastT >= 0 && t < lastT - 0.01) { dofTransStart = -1; dofUnfinishedStart = -1; dofPrevPos = -1; }
        lastT = t;
        foreach (var s in spawns) UpdateSpawn(s, t, seek);

        // LiveCameraOffset: lens.localPosition = (0, Σ (HeightScale(member) - 1) * intensity * w, 0), zero when inactive.
        if (lens != null && camOffset.Length > 0)
        {
            float y = 0f;
            foreach (var kv in Active(camOffset, t))
            {
                var a = (LiveCameraOffsetClip)kv.Key.asset; Transform root;
                if (!memberRoots.TryGetValue(a.memberPosition, out root) || root == null) continue;   // (a slot destroyed mid-MV)
                var node = root.GetComponentInChildren<LiveCoreMemberNodeScaling>(true);
                if (node != null) y += (node.HeightScale - 1f) * a.intensity * kv.Value;
            }
            // The arcade camera (ArcCam) films its own shots: an offset timed for the SIFAS camera's shots moved the lens up and
            // down at that timeline's clip edges in mid-shot (Mi wa μ'sic no Mi, first 30 s, where the clips come from the
            // borrowed stage's MV). Skipped while ArcCam drives; the largest skipped offset is logged.
            if (ArcCam.Driving)
            {
                if (Mathf.Abs(y) > camOffsetSkipped + 0.005f) { camOffsetSkipped = Mathf.Abs(y); Debug.Log(string.Format("[FX] camera offset skipped (arcade camera): {0:F1} cm at t={1:F2}", y * 100f, t)); }
                y = 0f;
            }
            lens.localPosition = new Vector3(0f, y, 0f);
        }
        // LiveMemberScaling: Move node at ApplyHeightScale(1 - intensity * w); t = 1 when no clip is active.
        foreach (var sc in scalings)
        {
            // CUSTOM: not on a member the arcade dance drives, nor on one hidden as "not in this song". She keeps the load-time
            // t = 1 pose (MvPlayer ApplyScale(1)): her own height all song, as the arcade's girls keep theirs. The clips belong to
            // the SIFAS choreography: at intensity 1 they bring a member to the base height (t = 0) for a stretch of the song.
            // Borrowed stage: timed to the donor song (audit A-14). Song's own stage (12-13): timed to this song but not to the
            // arcade dance, so a girl changed height mid-dance (10001: members 1 / 3 / 4 at 26.4-47.3 s, 5 / 6 / 8 at 28.8-40.4 s;
            // Rina 0.92 grew 8 %, notes/height_1213). -arcdonorscale 1 (test only): the old behaviour, clips on, for A/B
            if ((!donorScaleTest && ArcDance.Drives(sc.node.transform)) || ArcDance.Hidden(sc.node.transform)) continue;
            float k = 1f; bool any = false;
            foreach (var kv in Active(sc.clips, t)) { k = 1f - ((LiveMemberScalingClip)kv.Key.asset).intensity * kv.Value; any = true; }
            sc.node.ApplyHeightScale(any ? k : 1f);
        }

        // LiveMemberCuller: OnBehaviourPlay 0x292F728 -> member.SetCulling(true) when a clip starts playing ([start, end)),
        // OnBehaviourPause 0x292F818 -> SetCulling(false) when it stops. Only transitions write (shared member state, last
        // writer wins). Pause guard (asm 0x292F828..0x292F838): bl 0x40E574C(&info) == 1 -> return. 0x40E574C is the unboxed
        // FrameData.get_effectivePlayState (ldr m_Flags [+0x28]; Delayed bit 0x10 -> 2, else Playing bit 0x20; same body as the
        // dumped 0x1F259D4 on the boxed +0x38), so: if (info.effectivePlayState == PlayState.Playing) return. A clip leaving its
        // range is paused by Timeline (effective state Paused) and shows the member; pause calls that arrive while the clip
        // playable still plays (graph or director paused/stopped) are ignored. The port only reacts to range exits, which matches.
        foreach (var cu in cullers)
        {
            bool on = false;
            foreach (var c in cu.clips) if (t >= c.start && t < c.end) { on = true; break; }
            if (on == cu.culled) continue;
            cu.culled = on;
            PortCulling.SetCulling(cu.slot, on);
        }

        if (post != null) UpdatePost(t);
    }

    // PrefabControlPlayable.OnBehaviourPlay/Pause: the instance is active exactly while the clip plays ([start, end));
    // systems with playOnAwake start at age 0 on activation and then run on Unity's normal clock. Nothing else drives them.
    void UpdateSpawn(Spawn s, double t, bool seek)
    {
        bool want = t >= s.clip.start && t < s.clip.end;
        if (want != s.active)
        {
            s.active = want;
            s.inst.SetActive(want);
            if (want && seek) Resim(s, t);     // player-only: entered mid-clip by a jump
        }
        else if (want && seek) Resim(s, t);    // player-only: the game has no seek
        if (want)                              // player-only pause handling (the game would deactivate instead)
        {
            bool playing = director.state == PlayState.Playing;
            foreach (var p in s.ps)
            {
                if (playing && p.isPaused) p.Play(false);
                else if (!playing && p.isPlaying) p.Pause(false);
            }
        }
    }

    // Emulates "enabled at clip.start and running since then" for exactly the systems OnEnable would start.
    void Resim(Spawn s, double t)
    {
        float local = (float)(t - s.clip.start);
        foreach (var p in s.ps)
        {
            if (!p.gameObject.activeInHierarchy || !p.main.playOnAwake) continue;
            p.Simulate(local, false, true, true);
            p.Play(false);
        }
    }

    void UpdatePost(double t)
    {
        // Bloom
        {
            bool en = false; float maxW = 0, inten = 0, thr = 0, knee = 0, rad = 0; bool af = false;
            foreach (var kv in Active(bloom, t))
            {
                var a = (LiveBloomClip)kv.Key.asset; float w = kv.Value; en = true;
                if (maxW < w) { maxW = w; af = a.antiFlicker != 0; }
                inten += a.intensity * w; thr += a.threshold * w; knee += a.softKnee * w; rad += a.radius * w;
            }
            if (smoothK > 0f) SmoothBloom(t, ref en, ref inten, ref thr, ref knee, ref rad);   // CUSTOM (LiveEffectsSmooth.cs)
            post.bloomOn = en; post.bloomIntensity = inten; post.bloomThreshold = thr; post.bloomSoftKnee = knee; post.bloomRadius = rad; post.antiFlicker = af;
        }
        // Depth of field
        {
            bool en = false; float maxW = 0, focus = 0, ap = 0, fl = 0; int kernel = 0; bool fov = false, aura = false;
            foreach (var kv in Active(dof, t))
            {
                var a = (LiveDepthOfFieldClip)kv.Key.asset; float w = kv.Value; en = true;
                if (maxW < w) { maxW = w; fov = a.useCameraFov != 0; aura = a.antiAura != 0; kernel = a.kernelSize; }
                float f = a.focusDistance;
                if (a.useMemberDistance != 0) f = CalcFocusDistance(a, (float)t);
                focus += f * w; ap += a.aperture * w; fl += a.focalLength * w;
            }
            post.dofOn = en; post.focusDistance = focus; post.aperture = ap; post.focalLength = fl; post.kernelSize = kernel; post.useCameraFov = fov; post.antiAura = aura;
        }
        // Flares
        for (int i = 0; i < 3; i++) post.flareIntensity[i] = 0f;
        // LiveFlareMixer.PostProcess 0x29288C0 runs every frame (clip or not) and first calls SetFlareEnabled(true) 0x2F63C18:
        // FlareModel.enabled goes true and stays true, so the uber pass runs from then on (PostFX.OnPostRender).
        if (flares.Count > 0) post.flareEnabled = true;
        foreach (var fl in flares)
        {
            float maxW = 0, inten = 0, sm = 0, rnd = 0; bool rounded = false; Color col = Clear; Vector2 ctr = Vector2.zero;
            foreach (var kv in Active(fl.clips, t))
            {
                var a = (LiveFlareClip)kv.Key.asset; float w = kv.Value;
                // CUSTOM: outside the SIFAS camera a flare composed for the shot fades out (LiveEffectsSmooth.cs). The fade scales the
                // intensity only: as a clip weight it also pulled the centre towards (0, 0), the smoothness and roundness towards 0 and
                // faded the colour and the intensity both, a squared fade (audit 12-05 1.7)
                float fade = screenK > 0f && !SongTimed(kv.Key) ? 1f - screenK : 1f;
                if (maxW < w) { maxW = w; rounded = a.rounded != 0; }
                col += CalcColor(a.colorSpecifiedType, a.color, a.memberPosition) * w; ctr += a.center * w; inten += a.intensity * w * fade; sm += a.smoothness * w; rnd += a.roundness * w;
            }
            int i = fl.index;
            post.flareColor[i] = col; post.flareCenter[i] = ctr; post.flareIntensity[i] = inten;
            post.flareSmoothness[i] = sm; post.flareRoundness[i] = rnd; post.flareRounded[i] = rounded;
        }
    }

    // LiveDepthOfFieldMixer.CalcFocusDistance (Ghidra 0x29237FC, re/decomp_dof_n.c).
    float dofTransStart = -1, dofPrevDist, dofPrevUnfinished, dofUnfinishedStart = -1; int dofPrevPos = -1;

    // BodyPartManager.GetPart: Head, HeadAll, Face, Hips, Neck.
    Transform BodyPart(int pos, int part)
    {
        Transform root; if (!memberRoots.TryGetValue(pos, out root) || root == null) return null;
        if (ArcDance.HiddenSlots.Contains(root)) return null;   // CUSTOM: hidden as "not in this song": nothing to focus on
        var bpm = root.GetComponentInChildren<LLAS.Components.Members.BodyPartManager>(true);
        if (bpm == null) return root;
        GameObject go = null;
        switch (part)
        {
            case 0: go = bpm.head; break; case 1: go = bpm.headAll; break;
            case 2: go = bpm.face != null ? bpm.face.gameObject : null; break;
            case 3: go = bpm.hips; break; case 4: go = bpm.neck; break;
        }
        return go != null ? go.transform : root;
    }

    // Fields 0x70 startTime, 0x74 prevPos, 0x78 prevDist, 0x7C prevUnfinished, 0x80 unfinishedStart; returns d + (-0.1).
    // Camera = LiveCoreCameraManager.MainCamera transform (our "MainCamera" node, the parent of the turned lens).
    // Members[i] = position i+1 (mode 0 indexes Members[memberPosition-1]), so positions are walked in ascending order.
    float CalcFocusDistance(LiveDepthOfFieldClip c, float time)
    {
        var cam = Camera.main; if (cam == null) return 2f;
        var camT = cam.transform.parent != null ? cam.transform.parent : cam.transform;
        Vector3 cp = camT.position;
        float d = 2f;
        if (c.cameraAutoDistanceMode == 0 || c.cameraAutoDistanceMode == 1)
        {
            Transform hr;   // CUSTOM: the clip's member hidden as "not in this song": the nearest shown member instead (mode 1)
            bool hiddenSubject = c.cameraAutoDistanceMode == 0 && memberRoots.TryGetValue(c.memberPosition, out hr) && ArcDance.HiddenSlots.Contains(hr);
            if (c.cameraAutoDistanceMode == 0 && !hiddenSubject)
            {
                var tr = BodyPart(c.memberPosition, c.bodyPart);
                if (tr != null) d = Vector3.Distance(tr.position, cp);
            }
            else
            {
                float best = float.PositiveInfinity;
                foreach (var pos in SortedPositions())
                {
                    var tr = BodyPart(pos, c.bodyPart); if (tr == null) continue;
                    float v = Vector3.Distance(tr.position, cp);
                    if (v < best) best = v;
                }
                if (!float.IsInfinity(best)) d = best;
            }
            dofPrevDist = dofPrevUnfinished = d; dofTransStart = -1; dofPrevPos = -1; dofUnfinishedStart = -1;   // 0x2924218
            return d - 0.1f;
        }
        // mode 2 FocusCenter: smallest Angle(-camT.forward, part - camPos)
        int bestPos = -1; float bestA = float.PositiveInfinity;
        foreach (var pos in SortedPositions())
        {
            var tr = BodyPart(pos, c.bodyPart); if (tr == null) continue;
            float v = Vector3.Angle(-camT.forward, tr.position - cp);
            if (v < bestA) { bestA = v; bestPos = pos; d = Vector3.Distance(tr.position, cp); }
        }
        float T = c.focusTransitionTime;   // raw: T = 0 gives inf/NaN, which fails f < 1 and snaps
        if (dofPrevPos >= 0)
        {
            if (dofPrevPos == bestPos)
            {
                if (dofUnfinishedStart <= 0f) return d - 0.1f;                      // 0x2924074: no state written
                float f = (time - dofUnfinishedStart) / T;
                if (f < 1f) { d = Mathf.Lerp(dofPrevUnfinished, d, f); dofTransStart = -1; dofPrevDist = d; return d - 0.1f; }
            }
            else
            {
                if (dofTransStart < 0f) dofTransStart = time;
                float f = (time - dofTransStart) / T;
                if (f < 1f) { d = Mathf.Lerp(dofPrevDist, d, f); dofPrevUnfinished = d; dofUnfinishedStart = time; return d - 0.1f; }
            }
        }
        dofPrevDist = dofPrevUnfinished = d; dofTransStart = -1; dofPrevPos = bestPos; dofUnfinishedStart = -1;   // 0x29242a8
        return d - 0.1f;
    }

    List<int> sortedPos;
    List<int> SortedPositions()
    {
        if (sortedPos == null || sortedPos.Count != memberRoots.Count) { sortedPos = new List<int>(memberRoots.Keys); sortedPos.Sort(); }
        return sortedPos;
    }
}
