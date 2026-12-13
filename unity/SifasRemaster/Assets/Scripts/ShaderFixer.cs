using System.Collections.Generic;
using UnityEngine;

// The game's shaders are compiled for GLES3 only (relabelled GLCore by the converter), so on Direct3D they can't render.
// Every material whose shader is not supported is switched to the D3D11 translation of the same game shader
// (Resources/ShadersD3D, "SifasD3D/<name>", generated from the bundles' GLSL by tools/d3d11/gen_d3d_shaders.py: same
// properties, keywords, passes and render state). The hand-written stand-ins (Resources/Shaders, SifasMV/*) are only the
// fallback for a shader that has no translation. Material assets loaded from the bundles are switched too, so effects
// instantiated later during the song come up with the D3D shader.
public static class ShaderFixer
{
    public const string Prefix = "SifasD3D/";
    static readonly Dictionary<string, string> Map = new Dictionary<string, string>
    {
        { "AS/Member", "SifasMV/Member" },
        { "AS/Stage", "SifasMV/Stage" },
        { "AS/General/Opaque", "SifasMV/Opaque" },
        { "Unlit/Texture", "SifasMV/Opaque" },
        { "AS/General/Transparent", "SifasMV/Transparent" },
        { "AS/Coloring/Transparent", "SifasMV/Transparent" },
        { "Unlit/Transparent", "SifasMV/Transparent" },
    };
    static readonly Dictionary<string, Shader> found = new Dictionary<string, Shader>();

    static Shader Translated(string name)
    {
        Shader s;
        if (!found.TryGetValue(name, out s))
        {
            s = Shader.Find(Prefix + name);
            if (s != null && !s.isSupported) { Debug.LogError("[MV] D3D shader " + Prefix + name + " is not supported"); s = null; }
            found[name] = s;
        }
        return s;
    }

    public static void FixAll()
    {
        var seen = new HashSet<Material>();
        var unknown = new Dictionary<string, int>();
        int translated = 0, standIn = 0;
        System.Action<Material> fix = m =>
        {
            // by name: a game shader from a bundle still reports isSupported on D3D (Unity draws it with its error shader)
            if (m == null || !seen.Add(m) || m.shader == null || m.shader.name.StartsWith(Prefix) || m.shader.name.StartsWith("SifasMV/")) return;
            string orig = m.shader.name;
            int q = m.renderQueue, sq = m.shader.renderQueue;
            var s = Translated(orig);
            if (s != null)
            {
                var kw = m.shaderKeywords;
                m.shader = s;
                m.shaderKeywords = kw;   // the same keyword names (multi_compile groups of the original variants)
                // only a material's own queue is kept: the unsupported original reports 2000 on D3D whatever its Queue tag, so
                // copying m.renderQueue pinned every transparent material without its own queue (the 10089 smoke) to 2000;
                // without one the translation's Queue tag (the original's) applies
                if (q != sq) m.renderQueue = q;
                translated++;
                return;
            }
            string target;
            if (Map.TryGetValue(orig, out target))
            {
                s = Shader.Find(target);
                if (s == null) { Debug.LogError("[MV] missing replacement shader " + target); return; }
                m.shader = s;
                // Unlit/Texture shares SifasMV/Opaque but has no ShadowCaster pass in the game, so it is not in _CameraDepthTexture.
                if (orig == "Unlit/Texture") m.SetShaderPassEnabled("ShadowCaster", false);
                if (q >= 2450) m.renderQueue = q; // keep the original sorting for cutout/transparent
                standIn++;
                return;
            }
            int n; unknown.TryGetValue(orig, out n); unknown[orig] = n + 1;
        };
        foreach (var r in Resources.FindObjectsOfTypeAll<Renderer>())
            if (r.gameObject.scene.IsValid()) foreach (var m in r.sharedMaterials) fix(m);
        var sceneUnknown = new Dictionary<string, int>(unknown);
        foreach (var m in Resources.FindObjectsOfTypeAll<Material>()) fix(m);   // bundle assets: later instances, effects
        unknown = sceneUnknown;   // warn only for what scene renderers use (the asset scan also sees Unity's and the project's own)
        foreach (var t in Resources.FindObjectsOfTypeAll<Texture2D>())   // ETC left over: D3DTextures did not see its bundle
            if (t.format == TextureFormat.ETC_RGB4 || t.format == TextureFormat.ETC2_RGBA8 || t.format == TextureFormat.ETC2_RGB || t.format == TextureFormat.ETC2_RGBA1
                || t.format == TextureFormat.ETC_RGB4Crunched || t.format == TextureFormat.ETC2_RGBA8Crunched)
                Debug.LogWarning("[MV] ETC texture left on D3D: " + t.name + " " + t.format + " " + t.width + "x" + t.height);
        Debug.Log("[MV] shaders fixed on " + (translated + standIn) + " materials (" + translated + " D3D translations, " + standIn + " stand-ins)");
        foreach (var kv in unknown) Debug.LogWarning("[MV] unmapped shader " + kv.Key + " x" + kv.Value);
    }
}
