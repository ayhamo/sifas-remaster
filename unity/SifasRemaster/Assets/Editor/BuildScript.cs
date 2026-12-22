using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Batch build entry points, run by notes/arcade_test/batch/buildwin.sh (Windows Unity editor, hidden, on a project copy
// .il2cpp/p_<tag>): Unity.exe -batchmode -nographics -quit -projectPath <copy> -executeMethod BuildScript.BuildWindowsIl2cpp
// (BuildScript.BuildWindows with MONO=1). Environment: BUILD_OUT (output folder, required), UI_ANIM_DIR (UiAnimImporter,
// required), BUILD_PRODUCT (optional product name).
public static class BuildScript
{
    const string ScenePath = "Assets/Scenes/Main.unity";

    static void MakeScene()
    {
        Directory.CreateDirectory("Assets/Scenes");
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        new GameObject("MvPlayer").AddComponent<MvPlayer>();
        EditorSceneManager.SaveScene(scene, ScenePath);
    }

    // Remaster PoC: template materials in Resources so the toon shaders (and the variants they need) ship in the build;
    // Remaster.cs copies them per SIFAS body material at runtime.
    static void MakeRemasterMaterials()
    {
        Directory.CreateDirectory("Assets/Resources/Remaster");
        var lil = Shader.Find("Hidden/lilToonOutline");
        if (lil == null) Debug.LogError("[BUILD] lilToon shader not found");
        else
        {
            var m = new Material(lil);
            // lilToon declares its render states as `Int` properties (Unity 2021+ type). This copy started on Unity 2018.4,
            // where their defaults were not applied (ColorMask 0 = invisible); every Int default is still copied from the
            // shader source, so the material is the same on Unity 6.
            int nInt = 0;
            foreach (var line in File.ReadAllLines("Assets/Vendor/lilToon/Shader/lts_o.shader"))
            {
                var mm = System.Text.RegularExpressions.Regex.Match(line, @"\s(_\w+)\s*\(""[^""]*"",\s*Int\)\s*=\s*(-?[\d.]+)");
                if (mm.Success) { m.SetFloat(mm.Groups[1].Value, float.Parse(mm.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture)); nInt++; }
            }
            Debug.Log("[BUILD] lilToon Int defaults applied: " + nInt + " ColorMask=" + m.GetFloat("_ColorMask") + " OutlineColorMask=" + (m.HasProperty("_OutlineColorMask") ? m.GetFloat("_OutlineColorMask") : -1));
            m.SetFloat("_UseShadow", 1); m.SetColor("_ShadowColor", new Color(0.84f, 0.81f, 0.95f, 1f));
            m.SetFloat("_ShadowBorder", 0.45f); m.SetFloat("_ShadowBlur", 0.35f); m.SetFloat("_ShadowStrength", 0.6f);
            m.SetFloat("_UseRim", 1); m.SetColor("_RimColor", new Color(1, 1, 1, 0)); m.SetFloat("_RimBorder", 0.6f); m.SetFloat("_RimBlur", 0.4f);
            m.SetFloat("_OutlineWidth", 0.06f); m.SetColor("_OutlineColor", new Color(0.35f, 0.28f, 0.32f, 1f));
            m.SetFloat("_LightMinLimit", 0.6f); m.SetFloat("_LightMaxLimit", 1f);
            AssetDatabase.CreateAsset(m, "Assets/Resources/Remaster/lil.mat");
        }
        AssetDatabase.SaveAssets();
        foreach (var n in new[] { "Hidden/lilToonOutline", "Hidden/ltspass_opaque", "lilToon" })
        {
            var s = Shader.Find(n);
            if (s == null) { Debug.Log("[BUILD] shader " + n + " NOT FOUND"); continue; }
            Debug.Log("[BUILD] shader " + n + " supported=" + s.isSupported + " props=" + s.GetPropertyCount());
        }
    }

    // Hand bake cache key (ArcDance.BakeKey): SHA-256 of the files that hold the whole bake (BakeSourceFiles), line endings
    // normalised. A rebuild with no change there keeps every song's cached hands; the per-build GUID re-baked each song once
    // per build (0.7-1.6 s on its first play, notes/perf_load/LOAD_SURVEY.md item 6). Written into the build's project copy.
    // 12-10: was all of ArcDance.cs (~4000 lines, edited often: every edit there baked every song again); the bake and
    // everything it calls now live in ArcDanceBake.cs.
    // !!! ANYTHING THE BAKE CALLS OR READS MUST LIVE IN THESE FILES (see the top of ArcDanceBake.cs). Code the bake runs
    // !!! from any other file is invisible to the key: changing it would serve stale hands from the cache. Check with
    // !!! notes/audit_1209/scratch_bake/closure.py after editing the bake; a new bake file must be added to this list.
    static readonly string[] BakeSourceFiles = { "Assets/Scripts/ArcDanceBake.cs" };
    static void MakeBakeSource()
    {
        Directory.CreateDirectory("Assets/Resources");
        // each file as "<path>\n<length>\n<text>" so that moving text between two listed files changes the hash too
        var src = new System.Text.StringBuilder();
        foreach (var f in BakeSourceFiles)
        {
            var t = File.ReadAllText(f).Replace("\r\n", "\n");
            src.Append(f).Append('\n').Append(t.Length).Append('\n').Append(t);
        }
        using (var h = System.Security.Cryptography.SHA256.Create())
        {
            var hash = System.BitConverter.ToString(h.ComputeHash(System.Text.Encoding.UTF8.GetBytes(src.ToString()))).Replace("-", "").ToLowerInvariant();
            File.WriteAllText("Assets/Resources/bake_src.txt", hash);
            Debug.Log("[BUILD] hand bake source hash " + hash.Substring(0, 12));
        }
        AssetDatabase.ImportAsset("Assets/Resources/bake_src.txt");
    }

    public static void BuildWindows()
    {
        PlayerSettings.SetScriptingBackend(UnityEditor.Build.NamedBuildTarget.Standalone, ScriptingImplementation.Mono2x);
        Build(BuildTarget.StandaloneWindows64);
    }

    static void Build(BuildTarget target)
    {
        // the old Docker default /root/Build is no folder on Windows: without BUILD_OUT the build stops here
        var outDir = System.Environment.GetEnvironmentVariable("BUILD_OUT");
        if (string.IsNullOrEmpty(outDir)) { Debug.LogError("[BUILD] result: BUILD_OUT not set"); EditorApplication.Exit(1); return; }
        UiAnimImporter.Import();
        MakeScene();
        MakeRemasterMaterials();
        MakeBakeSource();
        PlayerSettings.companyName = "local";
        // BUILD_PRODUCT (test builds only): another product name gives the player its own settings.json (LocalLow/local/<name>)
        // and PlayerPrefs (HKCU\Software\local\<name>), so settings tests never touch the real ones
        PlayerSettings.productName = System.Environment.GetEnvironmentVariable("BUILD_PRODUCT") ?? "SifasRemaster";
        PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
        PlayerSettings.defaultScreenWidth = 1600;
        PlayerSettings.defaultScreenHeight = 900;
        PlayerSettings.resizableWindow = true;
        PlayerSettings.runInBackground = true;
        PlayerSettings.colorSpace = ColorSpace.Gamma;
        PlayerSettings.stripEngineCode = false;
        PlayerSettings.SetApiCompatibilityLevel(UnityEditor.Build.NamedBuildTarget.Standalone, ApiCompatibilityLevel.NET_4_6);
        QualitySettings.antiAliasing = 4;
        // Desktop OpenGL first: retarget.py relabels the game's GLES3 shader programs as GLCore, so they run unmodified.
        // Direct3D11 stays as a fallback (run with -force-d3d11, uses the SifasMV stand-in shaders).
        // Linux (SteamOS, user 12-13): OpenGL Core only (Vulkan would not run the relabelled GLES3 programs).
        // macOS (user 12-13): Metal only (Unity 6 has no OpenGL on macOS); the game's GLES3 programs do not run there, so
        // ShaderFixer swaps in the HLSL translations (Resources/ShadersD3D, compiled for d3d11 and metal) and D3DTextures
        // decodes the ETC textures (Plugins/macOS/libSifasTexDecode.dylib), as on D3D11.
        PlayerSettings.SetUseDefaultGraphicsAPIs(target, false);
        PlayerSettings.SetGraphicsAPIs(target, target == BuildTarget.StandaloneLinux64
            ? new[] { UnityEngine.Rendering.GraphicsDeviceType.OpenGLCore }
            : target == BuildTarget.StandaloneOSX ? new[] { UnityEngine.Rendering.GraphicsDeviceType.Metal }
            : new[] { UnityEngine.Rendering.GraphicsDeviceType.OpenGLCore, UnityEngine.Rendering.GraphicsDeviceType.Direct3D11 });

        var opts = new BuildPlayerOptions
        {
            scenes = new[] { ScenePath },
            locationPathName = Path.Combine(outDir, target == BuildTarget.StandaloneLinux64 ? "SifasRemaster.x86_64" : target == BuildTarget.StandaloneOSX ? "SifasRemaster.app" : "SifasRemaster.exe"),
            target = target,
            options = BuildOptions.None,
        };
        var report = BuildPipeline.BuildPlayer(opts);
        Debug.Log("[BUILD] result: " + report.summary.result + " size=" + report.summary.totalSize + " errors=" + report.summary.totalErrors);
        if (report.summary.result != UnityEditor.Build.Reporting.BuildResult.Succeeded) EditorApplication.Exit(1);
    }

    // IL2CPP player (about 2x faster physics than Mono). Needs the Windows editor with the IL2CPP module and the VS C++
    // build tools: notes/arcade_test/batch/buildwin.sh (its default; MONO=1 runs BuildWindows, the Mono player).
    public static void BuildWindowsIl2cpp()
    {
        PlayerSettings.SetScriptingBackend(UnityEditor.Build.NamedBuildTarget.Standalone, ScriptingImplementation.IL2CPP);
        PlayerSettings.SetIl2CppCompilerConfiguration(UnityEditor.Build.NamedBuildTarget.Standalone, Il2CppCompilerConfiguration.Master);   // Master (user 12-10 audit): faster at run time, slower to build (was Release)
        Build(BuildTarget.StandaloneWindows64);
    }

    // Linux / SteamOS IL2CPP player (user 12-13), built in Docker with the unityci/editor Linux IL2CPP image:
    // notes/linux/buildlinux.sh. Same settings as the Windows player; plugin Plugins/x86_64/libSifasTexDecode.so
    // (tools/d3d11/texdecode/build_linux.sh) is the ETC decoder D3DTextures uses on Mesa.
    public static void BuildLinuxIl2cpp()
    {
        PlayerSettings.SetScriptingBackend(UnityEditor.Build.NamedBuildTarget.Standalone, ScriptingImplementation.IL2CPP);
        PlayerSettings.SetIl2CppCompilerConfiguration(UnityEditor.Build.NamedBuildTarget.Standalone, Il2CppCompilerConfiguration.Master);
        Build(BuildTarget.StandaloneLinux64);
    }

    // macOS player (user 12-13), one universal app for Intel and Apple Silicon, built on a Mac: notes/macos/build_on_mac.sh.
    // Mono by default; MAC_IL2CPP=1 (the script's IL2CPP=1) builds IL2CPP, which needs the IL2CPP module and Xcode on that
    // Mac. The game folders sit next to SifasRemaster.app (GameDir.Root).
    public static void BuildMac()
    {
        bool il2cpp = System.Environment.GetEnvironmentVariable("MAC_IL2CPP") == "1";
        PlayerSettings.SetScriptingBackend(UnityEditor.Build.NamedBuildTarget.Standalone, il2cpp ? ScriptingImplementation.IL2CPP : ScriptingImplementation.Mono2x);
        if (il2cpp) PlayerSettings.SetIl2CppCompilerConfiguration(UnityEditor.Build.NamedBuildTarget.Standalone, Il2CppCompilerConfiguration.Master);
        // UnityEditor.OSXStandalone.UserBuildSettings.architecture without a compile-time reference to the Mac module
        EditorUserBuildSettings.SetPlatformSettings("Standalone", "OSXUniversal", "Architecture", "x64ARM64");
        PlayerSettings.SetApplicationIdentifier(UnityEditor.Build.NamedBuildTarget.Standalone, "local.SifasRemaster");
        Build(BuildTarget.StandaloneOSX);
    }
}
