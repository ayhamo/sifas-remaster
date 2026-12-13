using System.Collections.Generic;
using System.Linq;
using UnityEngine;

// Remaster PoC switch: -remaster plus|lil|uts  (no flag = Original, untouched).
//   plus: keeps every SIFAS member material and adds a light layer on top (SifasRemaster/MemberLight: soft pastel
//         shading + stage-coloured back light + sheen), plus a bloom lift and a final grade. Faces included.
//   lil:  body materials -> lilToon (Hidden/lilToonOutline), faces stay SIFAS.
//   uts:  body materials -> Unity-Chan Toon Shader 2 (Toon_DoubleShadeWithFeather), faces stay SIFAS.
// The timeline keeps writing tint/ambient/rim into the original SIFAS materials (LiveEffects holds them); this
// component copies those values onto the replacement/overlay materials every frame, after LiveEffects.LateUpdate.
// Extra flags: -rmgrade 0, -rmhdr 0, -rmbloom 1, -rmshade <0..1> (0.3), -rmfeather <0.01..1> (0.12), -rmsheen <0..1> (0),
//   -rmback <0..2> (0.35), -rmshadows 0 (shadows off: plus, the real floor shadows; lil / uts, the key light's; the shadow
//   flags are in RealShadows.cs).
[DefaultExecutionOrder(1000)]
public class Remaster : MonoBehaviour
{
    public static string Mode;
    class Pair { public Material src, dst; }
    readonly List<Pair> pairs = new List<Pair>();
    Camera cam; PostFX post; Light key;
    float lastIn = -1, lastThr = -1, outIn, outThr;
    bool bloomLift = true;
    static readonly Color White = Color.white;

    // as every other Arg helper: "" when the flag is the last argument (a trailing -frametimelog / -shadowdump was ignored, audit 12-05 Part 2 #8)
    static string Arg(string n) { return CmdArgs.After(n); }
    static float FArg(string n, float d) { float v; return float.TryParse(Arg(n) ?? "", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) ? v : d; }
    static bool IsMember(Material m) { return m != null && (m.shader.name == "AS/Member" || m.shader.name == ShaderFixer.Prefix + "AS/Member" || m.shader.name == "SifasMV/Member"); }
    static bool IsFace(Material m) { return m.name.EndsWith("_head") || m.name.Contains("_head ") || m.IsKeywordEnabled("_CHEEK_ON") || m.name.ToLower().Contains("face") || m.name.ToLower().Contains("eye"); }

    // a stand-in dictionary key per SIFAS material, so face renderers get their own overlay material
    readonly Dictionary<Material, Material> faceKeys = new Dictionary<Material, Material>();
    Material FaceKey(Material src) { Material k; if (!faceKeys.TryGetValue(src, out k)) faceKeys[src] = k = new Material(src) { hideFlags = HideFlags.DontSave }; return k; }

    // the materials made here (face keys are DontSave, never unloaded by Unity) go with the MV
    void OnDestroy()
    {
        foreach (var k in faceKeys.Values) if (k != null) Destroy(k);
        foreach (var p in pairs) if (p.dst != null) Destroy(p.dst);
        faceKeys.Clear(); pairs.Clear();
    }

    public static Remaster Apply(GameObject host, Transform members, Camera cam, PostFX post)
    {
        Mode = Arg("-remaster");
        if (string.IsNullOrEmpty(Mode)) return null;
        var r = host.AddComponent<Remaster>();
        r.cam = cam; r.post = post; r.bloomLift = Arg("-rmbloom") == "1";
        r.Setup(members);
        if (Arg("-rmgrade") != "0" && Mode != "none")
        {
            var g = Resources.Load<Shader>("Shaders/RemasterGrade");
            if (g != null && g.isSupported) PostFX.Grade = new Material(g) { hideFlags = HideFlags.DontSave };
            else Debug.LogError("[RM] grade shader missing/unsupported");
        }
        return r;
    }

    void Setup(Transform members)
    {
        var made = new Dictionary<Material, Material>();
        int rends = 0, multi = 0, faces = 0;
        Material lilT = null, utsT = null; Shader overlay = null;
        if (Mode == "lil") { lilT = Resources.Load<Material>("Remaster/lil"); if (lilT == null) { Debug.LogError("[RM] lilToon template missing"); return; } }
        if (Mode == "uts") { utsT = Resources.Load<Material>("Remaster/uts"); if (utsT == null) { Debug.LogError("[RM] UTS2 template missing"); return; } }
        if (Mode == "plus") { overlay = Resources.Load<Shader>("Shaders/RemasterMemberLight"); if (overlay == null || !overlay.isSupported) { Debug.LogError("[RM] overlay shader missing/unsupported"); return; } }
        // defaults after "looks like plastic" feedback: banded soft shade at lower strength, no sheen, softer back light
        float shade = FArg("-rmshade", 0.3f), back = FArg("-rmback", 0.35f), sheen = FArg("-rmsheen", 0f), feather = FArg("-rmfeather", 0.12f);
        sheenS = sheen; featherS = feather;

        foreach (var r in members.GetComponentsInChildren<Renderer>(true))
        {
            var mats = r.sharedMaterials;
            if (!mats.Any(IsMember)) continue;
            rends++;
            if (Mode == "plus")
            {
                var mesh = r is SkinnedMeshRenderer ? ((SkinnedMeshRenderer)r).sharedMesh : (r.GetComponent<MeshFilter>() ? r.GetComponent<MeshFilter>().sharedMesh : null);
                int sub = mesh != null ? mesh.subMeshCount : 1;
                if (sub != 1 || mats.Length != 1) { multi++; continue; }   // an extra slot only re-draws the last submesh
                var src = mats[0];
                // face skin: realistic mesh normals give a muddy nose/cheek shade, so faces get no remaster light at all
                // (anime faces need painted or SDF face shadows, not N.L)
                string rn = r.name.ToLower();
                bool faceMesh = rn.Contains("face") || rn.Contains("eye") || rn.Contains("mouth") || rn.Contains("cheek") || rn.Contains("brow") || rn.Contains("teeth") || rn.Contains("tongue");
                Material dst;
                var keyMat = faceMesh ? FaceKey(src) : src;
                if (!made.TryGetValue(keyMat, out dst))
                {
                    dst = new Material(overlay) { name = src.name + (faceMesh ? " (rm light face)" : " (rm light)") };
                    // no back light on face, eyes or mouth either: in backlit silhouette shots (end of Snow halation) it made
                    // the eyes glow out of the dark faces. Hair and body keep their rim.
                    dst.SetFloat("_ShadeStrength", faceMesh ? 0f : shade); dst.SetFloat("_BackStrength", faceMesh ? 0f : back);
                    dst.SetFloat("_SheenStrength", faceMesh ? 0f : sheenS); dst.SetFloat("_Feather", featherS);
                    made[keyMat] = dst; pairs.Add(new Pair { src = src, dst = dst });
                    if (src.HasProperty("_CullMode")) dst.SetFloat("_CullMode", src.GetFloat("_CullMode"));
                }
                if (faceMesh) faces++;
                r.sharedMaterials = new[] { src, dst };
                continue;
            }
            for (int i = 0; i < mats.Length; i++)
            {
                var src = mats[i];
                if (!IsMember(src)) continue;
                if (IsFace(src)) { faces++; continue; }
                Material dst;
                if (!made.TryGetValue(src, out dst))
                {
                    dst = new Material(Mode == "lil" ? lilT : utsT) { name = src.name + " (" + Mode + ")" };
                    var tex = src.GetTexture("_MainTex");
                    dst.SetTexture("_MainTex", tex);
                    if (Mode == "uts") { dst.SetTexture("_1st_ShadeMap", tex); dst.SetTexture("_2nd_ShadeMap", tex); }
                    if (src.HasProperty("_CullMode")) dst.SetFloat("_Cull", src.GetFloat("_CullMode"));
                    if (src.HasProperty("_CullMode")) dst.SetFloat("_CullMode", src.GetFloat("_CullMode"));
                    made[src] = dst; pairs.Add(new Pair { src = src, dst = dst });
                }
                mats[i] = dst;
            }
            r.sharedMaterials = mats;
        }
        if (Mode == "lil" || Mode == "uts")
        {
            var go = new GameObject("RemasterKeyLight");
            key = go.AddComponent<Light>();
            key.type = LightType.Directional; key.color = new Color(1f, 0.98f, 0.96f); key.intensity = 1f;
            key.shadows = Arg("-rmshadows") != "0" ? LightShadows.Soft : LightShadows.None;
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.55f, 0.55f, 0.62f);
        }
        // real floor shadows: RealShadows.cs (on in plus mode unless -rmshadows 0)
        Debug.Log("[RM] mode=" + Mode + " renderers=" + rends + " materials=" + pairs.Count + " skipped(multi-submesh)=" + multi + " faces kept=" + faces);
        foreach (var p in pairs.Take(40)) Debug.Log("[RM]   " + p.src.name + " -> " + p.dst.shader.name + " supported=" + p.dst.shader.isSupported + " passes=" + p.dst.passCount + " queue=" + p.dst.renderQueue
            + (p.dst.HasProperty("_Color") ? " _Color=" + p.dst.GetColor("_Color") : "") + " keywords=" + string.Join(" ", p.dst.shaderKeywords));
    }

    float sheenS, featherS;

    void LateUpdate()
    {
        if (cam == null) cam = Camera.main;
        if (cam != null)
        {
            // camera-relative key: from above, slightly left, from behind the camera (anime MV style, faces stay lit)
            var t = cam.transform;
            var keyDir = (t.rotation * new Vector3(0.35f, 0.55f, -0.75f)).normalized;    // towards the light
            var backDir = (t.rotation * new Vector3(-0.25f, 0.35f, 1f)).normalized;      // behind the subject
            Shader.SetGlobalVector("_RmKeyDir", keyDir);
            Shader.SetGlobalVector("_RmBackDir", backDir);
            Shader.SetGlobalColor("_RmKeyColor", new Color(1f, 0.97f, 0.94f));
            if (key != null) key.transform.rotation = Quaternion.LookRotation(-keyDir);
        }
        foreach (var p in pairs) Bridge(p.src, p.dst);
        if (bloomLift && post != null) LiftBloom();
    }

    static Color C(Material m, string n, Color d) { return m.HasProperty(n) ? m.GetColor(n) : d; }
    static float F(Material m, string n, float d) { return m.HasProperty(n) ? m.GetFloat(n) : d; }

    void Bridge(Material s, Material d)
    {
        var tint = C(s, "_TintColor", White); var amb = C(s, "_AmbientColor", new Color(1, 1, 1, 0));
        var rimC = C(s, "_RimlightColor", Color.clear); float rimI = F(s, "_RimglightIntensity", 0f), rimP = F(s, "_RimglightPower", 3f);
        // the SIFAS colour path: lerp(tex, ambient, amb.a) then lerp(x, x * tint, tint.a)
        var mul = Color.Lerp(White, new Color(tint.r, tint.g, tint.b, 1), tint.a);
        if (Mode == "plus")
        {
            d.SetColor("_Tint", new Color(mul.r, mul.g, mul.b, 1));
            // back light takes the stage colour from the timeline rim (falls back to a warm white)
            var bc = rimC.a > 0.01f && rimI > 0.01f ? new Color(rimC.r, rimC.g, rimC.b) : new Color(1f, 0.95f, 0.9f);
            d.SetColor("_BackColor", bc);
            return;
        }
        var baseCol = Color.Lerp(mul, new Color(amb.r, amb.g, amb.b, 1), amb.a * 0.5f);   // ambient approximated as a colour shift
        var rim = new Color(rimC.r, rimC.g, rimC.b, 1) * Mathf.Clamp01(rimC.a * rimI);
        if (Mode == "lil")
        {
            d.SetColor("_Color", baseCol);
            d.SetColor("_RimColor", new Color(rim.r, rim.g, rim.b, rimC.a * rimI > 0.01f ? 1 : 0));
            d.SetFloat("_RimFresnelPower", Mathf.Clamp(rimP, 1f, 10f));
        }
        else
        {
            d.SetColor("_BaseColor", baseCol);
            d.SetColor("_RimLightColor", rim);
            d.SetFloat("_RimLight", rimC.a * rimI > 0.01f ? 1 : 0);
        }
    }

    void LiftBloom()
    {
        // the SIFAS bloom track still decides when; the remaster makes the same bloom a bit wider and brighter
        if (post.bloomOn)
        {
            if (post.bloomIntensity != outIn || post.bloomThreshold != outThr) { lastIn = post.bloomIntensity; lastThr = post.bloomThreshold; }
            outIn = lastIn * 1.35f; outThr = lastThr * 0.9f;
            post.bloomIntensity = outIn; post.bloomThreshold = outThr;
        }
    }
}
