// Port of the prop lighting/colouring mixers (LivePropAmbientMixer, LivePropRimlightMixer, LivePropColoringMixer) and the
// per-frame logic of LiveMemberPropUmbrella / LiveMemberPropFan. Spec + RVAs: library/ports/PortProps.md.
// LivePropAmbient : LiveCoreMemberAmbient and LivePropRimlight : LiveCoreMemberRimlight (dump.cs), so the prop materials get
// the same property ids as members: ctor 0x2F67668 (_AmbientColor/_TintColor) and ctor 0x2F6CDB8 (_RIMLIGHT, _RimlightColor,
// _RimglightIntensity, _RimglightPower, _RimlightDirection, _OutlineStencilComp).
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using LLAS.Scene.Live;
using LLAS.Scene.Live.Components;
using SifasStubTypes;

public class PortProps : LivePort
{
    static readonly Color White = Color.white, Clear = new Color(0, 0, 0, 0), WhiteA0 = new Color(1, 1, 1, 0);
    static readonly Color Invalid = new Color(-0.5f, -0.5f, -0.5f, -0.5f);   // UtilColor.InvalidColor (.cctor 0x2961028)
    static bool IsInvalid(Color c) { return c.a < 0f; }                         // UtilColor.IsInvalidColor 0x2960EA8

    class Prop
    {
        public Component owner;                    // LivePropBasic (member props included: LiveMemberPropBase derives from it)
        public List<Material> amb = new List<Material>(), rim = new List<Material>();
        public TimelineClip[] ambClips, rimClips;
        public int ambOrder = -1, rimOrder = -1;   // position of the prop ambient / rimlight track among the tracks offered here
        // LiveCoreMemberRimlight state (ctor 0x2F6CDB8 / Initialize 0x2F64CA8): cachedActive 0x38 = 1, isLegacyShader 0x3C,
        // baseRimlightColor 0x50 = Invalid, baseRimlightIntensity 0x60 = 0, baseRimlightSharpness 0x64 = 0, baseRimlightDirection 0x68 = zero.
        public int active = 1; public bool legacy;
        public Color baseAmb = Invalid;            // LiveCoreMemberAmbient.baseAmbientColor 0x68 (ctor: Invalid)
        public Color baseRim = Invalid; public float baseInt, baseSharp; public Vector4 baseDir = Vector4.zero;
    }
    class Col { public LivePropColoring c; public TimelineClip[] clips; public int cur = int.MinValue; }

    readonly List<Prop> props = new List<Prop>();
    readonly List<Col> cols = new List<Col>();
    readonly List<LiveMemberPropUmbrella> umbrellas = new List<LiveMemberPropUmbrella>();
    readonly List<LiveMemberPropFan> fans = new List<LiveMemberPropFan>();
    readonly Dictionary<LiveMemberPropUmbrella, Material> umbMat = new Dictionary<LiveMemberPropUmbrella, Material>();
    readonly Dictionary<LiveMemberPropFan, Material> fanMat = new Dictionary<LiveMemberPropFan, Material>();
    readonly Dictionary<Component, Dictionary<string, Material>> inst = new Dictionary<Component, Dictionary<string, Material>>();
    TimelineClip[] baseLight;
    // Order of the mixers' PostProcess calls in a frame = order of the timeline output tracks (offered here in that order;
    // same rule as PortSingleAmbient). The decompile only fixes what each PostProcess writes, not the track order.
    int baseOrder = -1, offered;

    public override bool Bind(TrackAsset track, TimelineClip[] clips, GameObject boundGo, string path)
    {
        int order = offered++;
        var a0 = clips[0].asset;
        // LiveBaseLightClip: observed only (LiveEffects keeps it); ApplyBaseLightColor 0x2F5FAC0 also feeds every prop.
        if (a0 is LiveBaseLightClip) { baseLight = clips; baseOrder = order; return false; }
        if (a0 is LivePropAmbientClip || a0 is LivePropRimlightClip)
        {
            // LiveMixerBase<B, LivePropBasic>: the component is the track binding; IsValidComponent 0x20F15F4 / 0x20F2320 =
            // Ambient / Rimlight != null, otherwise the mixer does nothing.
            Prop p = boundGo != null ? GetProp(PropOwner(boundGo)) : null;
            if (p == null) { Debug.Log("[PORT] Props " + path + " " + a0.GetType().Name + " x" + clips.Length + ": no LivePropBasic bound"); return true; }
            if (a0 is LivePropAmbientClip) { p.ambClips = clips; p.ambOrder = order; } else { p.rimClips = clips; p.rimOrder = order; }
            Debug.Log("[PORT] Props " + path + " " + a0.GetType().Name + " x" + clips.Length + " on " + p.owner.name + " mats=" + p.amb.Count + "/" + p.rim.Count + " order=" + order);
            return true;
        }
        if (a0 is LivePropColoringClip)
        {
            var c = boundGo != null ? boundGo.GetComponent<LivePropColoring>() : null;
            if (c != null) cols.Add(new Col { c = c, clips = clips });
            Debug.Log("[PORT] Props " + path + " coloring x" + clips.Length + (c != null ? " on " + c.name : ": no LivePropColoring bound"));
            return true;
        }
        return false;
    }

    static Component PropOwner(GameObject go)
    {
        // LivePropBasic covers the member props too (LiveMemberPropBase derives from it, as in the game).
        // Explicit Unity null check (GetComponent may return a fake-null object in the editor, so no ??).
        Component c = go.GetComponent<LivePropBasic>();
        return c == null ? null : c;
    }

    Prop GetProp(Component owner)
    {
        if (owner == null) return null;
        var p = props.FirstOrDefault(x => x.owner == owner);
        if (p != null) return p;
        LivePropAmbient a = null; LivePropRimlight r = null;
        var pb = owner as LivePropBasic;   // also the member props (LiveMemberPropBase : LivePropBasic)
        if (pb != null) { a = pb.ambient; r = pb.rimlight; }
        p = new Prop { owner = owner };
        // LivePropBasic.Initialize 0x299ACE0: one material instance per material name (Dictionary<string, Material> matInstances),
        // replacing the entries of ambient.materials, rimlight.materials and every child renderer's sharedMaterials.
        var d = Instances(owner);
        if (a != null && a.materials != null) for (int i = 0; i < a.materials.Count; i++) if (a.materials[i] != null) a.materials[i] = Inst(d, a.materials[i]);
        if (r != null && r.materials != null) for (int i = 0; i < r.materials.Count; i++) if (r.materials[i] != null) r.materials[i] = Inst(d, r.materials[i]);
        foreach (var rend in owner.GetComponentsInChildren<Renderer>(true))
        {
            var ms = rend.sharedMaterials; bool ch = false;
            for (int i = 0; i < ms.Length; i++) { Material m; if (ms[i] != null && d.TryGetValue(ms[i].name, out m) && m != ms[i]) { ms[i] = m; ch = true; } }
            if (ch) rend.sharedMaterials = ms;
        }
        if (a != null && a.materials != null) p.amb = a.materials.Where(m => m != null).ToList();
        if (r != null && r.materials != null) p.rim = r.materials.Where(m => m != null).ToList();
        // LiveCoreMemberRimlight.Initialize 0x2F64CA8: isLegacyShader = materials.Length != 0 && materials[0].HasProperty(_RIMLIGHT)
        if (r != null && r.materials != null && r.materials.Count > 0 && r.materials[0] != null) p.legacy = r.materials[0].HasProperty("_RIMLIGHT");
        props.Add(p);
        return p;
    }

    Dictionary<string, Material> Instances(Component owner)
    {
        Dictionary<string, Material> d;
        if (!inst.TryGetValue(owner, out d)) { d = new Dictionary<string, Material>(); inst[owner] = d; }
        return d;
    }
    static Material Inst(Dictionary<string, Material> d, Material src)
    {
        Material m;
        if (!d.TryGetValue(src.name, out m)) { m = new Material(src); m.name = src.name; d[src.name] = m; }
        return m;
    }

    public override void Setup(Transform stageRoot, Camera cam)
    {
        // LiveCoreStageEffect.Initialize 0x2F6F4C4: Props (0x70) = GetComponentsInChildren<LivePropBasic>(true), each Initialize()d.
        if (stageRoot != null)
            foreach (var se in stageRoot.GetComponentsInChildren<LiveCoreStageEffect>(true))
                foreach (var pb in se.GetComponentsInChildren<LivePropBasic>(true)) GetProp(pb);
        // Member-held props (LiveCoreMember.Initialize 0x2F64160 collects them per member). Only picked up if something already
        // put them under a member root; attachment itself is not ported (see .md).
        var roots = new List<Transform>();
        if (stageRoot != null) roots.Add(stageRoot);
        if (Fx != null && Fx.MemberRoots != null) roots.AddRange(Fx.MemberRoots.Values.Where(x => x != null));
        foreach (var root in roots)
        {
            foreach (var u in root.GetComponentsInChildren<LiveMemberPropUmbrella>(true)) if (!umbrellas.Contains(u))
            {
                GetProp(u); umbrellas.Add(u);
                // LiveMemberPropUmbrella.Initialize 0x299CF78: material = instance of skinnedMeshRenderer.sharedMaterial (by name)
                if (u.skinnedMeshRenderer != null && u.skinnedMeshRenderer.sharedMaterial != null)
                { var m = Inst(Instances(u), u.skinnedMeshRenderer.sharedMaterial); u.skinnedMeshRenderer.sharedMaterial = m; umbMat[u] = m; }
            }
            foreach (var f in root.GetComponentsInChildren<LiveMemberPropFan>(true)) if (!fans.Contains(f))
            {
                GetProp(f); fans.Add(f);
                // LiveMemberPropFan.Initialize 0x299AB08: fanMaterial = instance of meshRenderer.sharedMaterial (by name)
                var mr = f.meshRenderer as Renderer;
                if (mr != null && mr.sharedMaterial != null) { var m = Inst(Instances(f), mr.sharedMaterial); mr.sharedMaterial = m; fanMat[f] = m; }
            }
            foreach (var s in root.GetComponentsInChildren<LiveMemberPropMicrophoneStand>(true)) GetProp(s);
        }
        Debug.Log(string.Format("[PORT] Props setup props={0} ambTracks={1} rimTracks={2} colorings={3} umbrellas={4} fans={5} baseLight={6} (order {7}; prop tracks before it: {8})",
            props.Count, props.Count(p => p.ambClips != null), props.Count(p => p.rimClips != null), cols.Count, umbrellas.Count, fans.Count, baseLight != null,
            baseOrder, baseLight == null ? 0 : props.Count(p => (p.ambClips != null && p.ambOrder < baseOrder) || (p.rimClips != null && p.rimOrder < baseOrder))));
    }

    static void SetC(List<Material> ms, string id, Color c) { foreach (var m in ms) m.SetColor(id, c); }
    static void SetF(List<Material> ms, string id, float f) { foreach (var m in ms) m.SetFloat(id, f); }
    static void SetV(List<Material> ms, string id, Vector4 v) { foreach (var m in ms) m.SetVector(id, v); }

    // LiveCoreMemberRimlight.ApplyBaseIntensity 0x2F607FC / ApplyIntensity 0x2F6C788 (both called from
    // LivePropRimlightMixer.PostProcess 0x20F21A4 / ApplyBaseLightColor): _RimglightIntensity = value; then
    // LiveCoreMemberRimlight.ApplyEnable 0x2F6C074: status 3 if value > 0 else 2, and on change:
    // legacy shader -> _RIMLIGHT_ON keyword + _RIMLIGHT 1/0; _OutlineStencilComp = 3 / 8.
    static void Intensity(Prop p, float v)
    {
        SetF(p.rim, "_RimglightIntensity", v);
        int st = v > 0f ? 3 : 2;
        if (st == p.active) return;
        p.active = st;
        foreach (var m in p.rim)
        {
            if (p.legacy) { if (st == 3) m.EnableKeyword("_RIMLIGHT_ON"); else m.DisableKeyword("_RIMLIGHT_ON"); m.SetFloat("_RIMLIGHT", st == 3 ? 1f : 0f); }
            m.SetFloat("_OutlineStencilComp", st == 3 ? 3f : 8f);
        }
    }

    // This frame's LiveBaseLightMixer result (PreProcess 0x292176C, Process 0x2921858, PostProcess 0x2921C08).
    Color bAmb = Invalid, bRim = Invalid; float bInt, bSharp; Vector3 bDir;

    // LiveBaseLightReciever.ApplyBaseLightColor 0x2F5FAC0, the part for one prop (stage effect Props 0x70 and each member's
    // props): Ambient.ApplyBaseAmbientColor, Rimlight.ApplyBaseRimlightColor / ApplyBaseIntensity / ApplyBaseSharpness /
    // ApplyBaseDirection. Props get NO ApplyBaseTintColor (members/stage do).
    void ApplyBase(Prop p)
    {
        // ApplyBaseAmbientColor 0x2F604F0: base = c; _AmbientColor = invalid(c) ? defaultAmbientColor (WhiteA0) : c
        p.baseAmb = bAmb; SetC(p.amb, "_AmbientColor", IsInvalid(bAmb) ? WhiteA0 : bAmb);
        // ApplyBaseRimlightColor 0x2F606A8: base = c; _RimlightColor = invalid(c) ? defaultRimlightColor (Clear) : c
        p.baseRim = bRim; SetC(p.rim, "_RimlightColor", IsInvalid(bRim) ? Clear : bRim);
        p.baseInt = bInt; Intensity(p, bInt);                                       // ApplyBaseIntensity 0x2F607FC
        p.baseSharp = bSharp; SetF(p.rim, "_RimglightPower", bSharp + 1f);          // ApplyBaseSharpness 0x2F608B4
        p.baseDir = new Vector4(bDir.x, bDir.y, bDir.z, 0f); SetV(p.rim, "_RimlightDirection", p.baseDir);   // ApplyBaseDirection 0x2F60964
    }

    // LivePropAmbientMixer (bound LivePropBasic; IsValidComponent 0x20F15F4 = Ambient != null)
    void MixAmbient(Prop p)
    {
        if (p.amb.Count == 0) return;
        {
                // LivePropAmbientMixer PreProcess 0x20F1154: color = inverseTintColor = Clear.
                // Process 0x20F11F0: color += CalculateMemberColor(type, clip.color, clip.memberPosition) * w;
                //                    inverseTintColor += (White - clip.tintColor) * w.   (clip: type 0x18, color 0x1C, tint 0x2C, pos 0x3C)
                Color col = Clear, inv = Clear; bool any = false;
                foreach (var kv in Active(p.ambClips))
                {
                    var a = (LivePropAmbientClip)kv.Key.asset; float w = kv.Value; any = true;
                    col += Fx.CalcColor(a.colorSpecifiedType, a.color, a.memberPosition) * w;
                    inv += (White - a.tintColor) * w;
                }
                // PostProcess 0x20F1480, IsProcessed: ApplyAmbientColor 0x2F670CC (invalid base ? c : base*c);
                // tint = White - inverseTintColor (Color.op_Subtraction), then a tail call to LiveCoreMemberAmbient.ApplyTintColor
                // 0x2F673CC (0x20F159C): baseTintColor 0x78 (stays White for props) * tint.
                // Not processed: ApplyDefaultAmbientColor 0x2F67268 (writes defaultAmbientColor WhiteA0 only if base is invalid,
                // else the ApplyBaseAmbientColor value stays), then a tail call to ApplyDefaultTintColor 0x2F67530 (0x20F15F0):
                // defaultTintColor 0x38 = White.
                if (any)
                {
                    SetC(p.amb, "_AmbientColor", IsInvalid(p.baseAmb) ? col : p.baseAmb * col);
                    SetC(p.amb, "_TintColor", White * (White - inv));
                }
                else
                {
                    if (IsInvalid(p.baseAmb)) SetC(p.amb, "_AmbientColor", WhiteA0);
                    SetC(p.amb, "_TintColor", White);
                }
        }
    }

    // LivePropRimlightMixer (bound LivePropBasic; IsValidComponent 0x20F2320 = Rimlight != null)
    void MixRimlight(Prop p)
    {
        if (p.rim.Count == 0) return;
        {
                // LivePropRimlightMixer PreProcess 0x20F1E54: color = Clear, intensity = sharpness = 0, direction = zero.
                // Process 0x20F1F08: color += CalculateMemberColor(type, clip.color, clip.memberPosition) * w; intensity += clip.intensity * w;
                // sharpness += clip.sharpness * w; direction += clip.direction * w.  (clip: type 0x18, color 0x1C, pos 0x2C, int 0x30, sharp 0x34, dir 0x38)
                Color col = Clear; float inten = 0f, sharp = 0f; Vector3 dir = Vector3.zero; bool any = false;
                foreach (var kv in Active(p.rimClips))
                {
                    var a = (LivePropRimlightClip)kv.Key.asset; float w = kv.Value; any = true;
                    col += Fx.CalcColor(a.colorSpecifiedType, a.color, a.memberPosition) * w;
                    inten += a.intensity * w; sharp += a.sharpness * w; dir += a.direction * w;
                }
                // PostProcess 0x20F21A4, IsProcessed: ApplyRimlightColor 0x2F6C5B4 (invalid base ? c : base*c), ApplyIntensity
                // 0x2F6C788 (base + i), ApplySharpness 0x2F6C8CC (_RimglightPower = base + 1 + s), then a tail call to
                // LiveCoreMemberRimlight.ApplyDirection 0x2F6CBE8 (0x20F22F0): _RimlightDirection = (base 0x68.xyz + dir, base.w 0x74).
                // Not processed: tail call ApplyIntensity(0) 0x2F6C788 (0x20F231C) only = base + 0.
                if (any)
                {
                    SetC(p.rim, "_RimlightColor", IsInvalid(p.baseRim) ? col : p.baseRim * col);
                    Intensity(p, p.baseInt + inten);
                    SetF(p.rim, "_RimglightPower", p.baseSharp + 1f + sharp);
                    SetV(p.rim, "_RimlightDirection", new Vector4(p.baseDir.x + dir.x, p.baseDir.y + dir.y, p.baseDir.z + dir.z, p.baseDir.w));
                }
                else Intensity(p, p.baseInt + 0f);
        }
    }

    public override void Tick(double t)
    {
        // LiveBaseLightMixer (PreProcess 0x292176C, Process 0x2921858, PostProcess 0x2921C08) as in LiveEffects: weighted sums,
        // no active clip -> Invalid / Invalid / 0 / 0 / zero; PostProcess -> ApplyBaseLightColor 0x2F5FAC0 every frame.
        if (baseLight != null)
        {
            bAmb = Invalid; bRim = Invalid; bInt = 0f; bSharp = 0f; bDir = Vector3.zero;
            bool any = false; Color sa = Clear, sr = Clear; float si = 0f, ss = 0f; Vector3 sd = Vector3.zero;
            foreach (var kv in Active(baseLight))
            {
                var b = (LiveBaseLightClip)kv.Key.asset; float w = kv.Value; any = true;
                sa += Fx.CalcColor(b.ambientColorType, b.ambientColor, b.ambientMemberPosition) * w;
                sr += Fx.CalcColor(b.rimlightColorType, b.rimlightColor, b.rimlightMemberPosition) * w;
                si += b.rimlightIntensity * w; ss += b.rimlightSharpness * w; sd += b.rimlightDirection * w;
            }
            if (any) { bAmb = sa; bRim = sr; bInt = si; bSharp = ss; bDir = sd; }
        }

        // Each mixer's PostProcess runs at its track's place in the timeline output order. The base write and the prop
        // mixers only touch that prop's own material instances, so per prop: base / ambient / rimlight sorted by track order.
        foreach (var p in props)
        {
            int ob = baseLight != null ? baseOrder : -1, oa = p.ambClips != null ? p.ambOrder : -1, orim = p.rimClips != null ? p.rimOrder : -1;
            bool db = ob < 0, da = oa < 0, dr = orim < 0;
            while (!(db && da && dr))
            {
                int next = Math.Min(db ? int.MaxValue : ob, Math.Min(da ? int.MaxValue : oa, dr ? int.MaxValue : orim));
                if (!db && ob == next) { db = true; ApplyBase(p); }
                else if (!da && oa == next) { da = true; MixAmbient(p); }
                else { dr = true; MixRimlight(p); }
            }
        }

        foreach (var c in cols)
        {
            var mat = c.c.material;
            if (mat == null) continue;
            // LivePropColoringMixer PreProcess 0x20F18C4: all zero / Clear. Process 0x20F1950: if maxWeight < w: time = clip playable
            // time, shift = clip.shift, speed = clip.speed, textureIndex = clip.textureIndex, maxWeight = w; tint += clip.tintColor * w.
            float maxW = 0f, time = 0f, speed = 0f; int shift = 0, texIdx = 0; Color tint = Clear;
            foreach (var kv in Active(c.clips))
            {
                var a = (LivePropColoringClip)kv.Key.asset;
                if (maxW < kv.Value) { maxW = kv.Value; time = (float)kv.Key.ToLocalTime(t); shift = a.shift; speed = a.speed; texIdx = a.textureIndex; }
                tint += a.tintColor * kv.Value;
            }
            // PostProcess 0x20F1AC0 -> LiveCoreStageColoring ApplyShift 0x2F715D0, ApplyTintColor 0x2F71618, ApplyTime 0x2F716C0,
            // ApplySpeed 0x2F71678 (ids from ctor: _Shift, _TintColor, _SelfTime, _Speed), then inline ApplyTextureIndex:
            // lightShaftTextures (0x40) non-empty and currentTextureIndex (0x50) != index -> material.SetTexture(_MainTex, textures[index]).
            mat.SetFloat("_Shift", shift); mat.SetColor("_TintColor", tint); mat.SetFloat("_SelfTime", time); mat.SetFloat("_Speed", speed);
            var tex = c.c.lightShaftTextures;
            if (tex != null && tex.Count > 0 && c.cur != texIdx && texIdx >= 0 && texIdx < tex.Count) { mat.SetTexture("_MainTex", tex[texIdx]); c.cur = texIdx; }
        }

        // LiveMemberPropBase.LateUpdate 0x299AAEC -> OnLateUpdate (fields are animated by the prop's own clips).
        foreach (var u in umbrellas)
        {
            Material m;
            if (u == null || !umbMat.TryGetValue(u, out m) || m == null) continue;   // OnLateUpdate 0x299D150 returns if material == null
            u.skinnedMeshRenderer.SetBlendShapeWeight(0, u.clipOpenWeight * 100f);
            m.SetColor("_MainTintColor", u.clipMainTintColor);                       // mainTintColorPropertyId (ctor 0x299D260)
        }
        foreach (var f in fans)
        {
            Material m;
            if (f == null || !fanMat.TryGetValue(f, out m) || m == null) continue;  // OnLateUpdate 0x299B5C8 returns if fanMaterial == null
            m.SetFloat("_UV2Angle", f.clipUV2Angle);                                  // fanAnglePropertyId (ctor 0x299B68C), float icall on the material
        }
    }
}
