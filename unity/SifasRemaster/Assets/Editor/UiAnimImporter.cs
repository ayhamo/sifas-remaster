// Build step: turns the game's UI animations exported by scripts/uianim.py (library/ui/export/anim/*.json) back into
// Unity assets, so the player runs the game's own curves and state machines:
//   <ctrl>.json      -> Assets/Resources/UiAnim/<ctrl>/<ctrl>.controller + <clip>.anim (states, parameters, transitions as in the data)
//   clip_<name>.json -> Assets/Resources/UiAnim/clips/<name>.anim   (clips that AnimatorTrigger plays through a PlayableGraph)
// Binding types: Transform / RectTransform / CanvasGroup / GameObject as in the data; "Script:<class>" maps to uGUI
// (Image, RawImage, Text for Jigbox/LLAS text views) or to a port class of the same short name in Assembly-CSharp.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.UI;

public static class UiAnimImporter
{
    const string OutDir = "Assets/Resources/UiAnim";

    public static void Import()
    {
        // UI_ANIM_DIR: <library>/ui/export/anim (notes/arcade_test/batch/buildwin.sh sets it). Without it the player would build
        // with no UI controller or clip (popups and buttons without their animations) and still report success: fail instead.
        var src = Environment.GetEnvironmentVariable("UI_ANIM_DIR");
        if (string.IsNullOrEmpty(src) || !Directory.Exists(src)) Fail("UI_ANIM_DIR " + (string.IsNullOrEmpty(src) ? "not set" : "missing: " + src));
        if (Directory.Exists(OutDir)) AssetDatabase.DeleteAsset(OutDir);
        Directory.CreateDirectory(OutDir);
        int nc = 0, nclip = 0;
        foreach (var f in Directory.GetFiles(src, "*.json").OrderBy(x => x))
        {
            var j = MiniJson.Parse(File.ReadAllText(f)) as Dictionary<string, object>;
            if (j == null) continue;
            var name = j.S("name");
            if (Path.GetFileName(f).StartsWith("clip_"))
            {
                Directory.CreateDirectory(OutDir + "/clips");
                SaveClip(MakeClip(name, j.O("clip")), OutDir + "/clips/" + name + ".anim"); nclip++;
                continue;
            }
            var dir = OutDir + "/" + name; Directory.CreateDirectory(dir);
            var clips = new Dictionary<string, AnimationClip>();
            foreach (var kv in j.O("clips"))
            {
                var c = MakeClip(kv.Key, kv.Value as Dictionary<string, object>);
                SaveClip(c, dir + "/" + kv.Key + ".anim"); clips[kv.Key] = c; nclip++;
            }
            MakeController(j, dir + "/" + name + ".controller", clips); nc++;
        }
        AssetDatabase.SaveAssets(); AssetDatabase.Refresh();
        Debug.Log("[UIANIM] controllers " + nc + ", clips " + nclip);
        if (nc == 0 || nclip == 0) Fail("no UI controllers or clips in " + src);
    }

    // a batch build ends here with exit code 1 (no player is written); in the editor UI it is an exception
    static void Fail(string why)
    {
        Debug.LogError("[UIANIM] " + why + ": build stopped");
        if (Application.isBatchMode) EditorApplication.Exit(1);
        throw new InvalidOperationException("[UIANIM] " + why);
    }

    static void SaveClip(AnimationClip c, string path) { AssetDatabase.CreateAsset(c, path); }

    static Type BindingType(string type, string prop)
    {
        switch (type)
        {
            case "Transform": return typeof(Transform);
            case "RectTransform": return typeof(RectTransform);
            case "CanvasGroup": return typeof(CanvasGroup);
            case "GameObject": return typeof(GameObject);
        }
        if (type == null || !type.StartsWith("Script:")) return null;
        var cls = type.Substring(7);
        if (cls == "UnityEngine.UI.Image") return typeof(Image);
        if (cls == "UnityEngine.UI.RawImage") return typeof(RawImage);
        if (cls.EndsWith("TextView")) return typeof(Text);          // Jigbox TextView / LLAS ProductTextView -> uGUI Text (m_Color)
        var shortName = cls.Substring(cls.LastIndexOf('.') + 1);
        var t = typeof(UiBuilder).Assembly.GetType(shortName);
        return t;
    }

    static AnimationClip MakeClip(string name, Dictionary<string, object> c)
    {
        var clip = new AnimationClip { name = name, frameRate = (float)c.N("sampleRate", 60) };
        foreach (var co in c.L("curves"))
        {
            var cu = co as Dictionary<string, object>;
            var prop = cu.S("prop"); var type = cu.S("type"); var path = cu.S("path");
            var t = BindingType(type, prop);
            if (t == null || prop == null || path == null) { Debug.LogWarning("[UIANIM] " + name + ": skipped curve " + type + " " + prop + " @" + path); continue; }
            var keys = new List<Keyframe>();
            foreach (var ko in cu.L("keys"))
            {
                var k = ko as List<object>;
                keys.Add(new Keyframe(F(k[0]), F(k[1]), F(k[2]), F(k[3])));
            }
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(path, t, prop), new AnimationCurve(keys.ToArray()));
        }
        var st = AnimationUtility.GetAnimationClipSettings(clip);
        st.loopTime = c.B("loop", false);
        st.startTime = (float)c.N("start", 0); st.stopTime = (float)c.N("stop", clip.length);
        AnimationUtility.SetAnimationClipSettings(clip, st);
        return clip;
    }

    static float F(object o)
    {
        if (o == null) return float.PositiveInfinity;                 // stepped tangent (json null / Infinity)
        if (o is string) { var s = (string)o; return s.Contains("Inf") ? (s.StartsWith("-") ? float.NegativeInfinity : float.PositiveInfinity) : float.Parse(s, System.Globalization.CultureInfo.InvariantCulture); }
        return Convert.ToSingle(o);
    }

    static void MakeController(Dictionary<string, object> j, string path, Dictionary<string, AnimationClip> clips)
    {
        var ac = AnimatorController.CreateAnimatorControllerAtPath(path);
        foreach (var po in j.L("parameters"))
        {
            var p = po as Dictionary<string, object>;
            ac.AddParameter(p.S("name"), (AnimatorControllerParameterType)(int)p.N("type", 9));
        }
        var layers = j.L("layers");
        for (int li = 0; li < layers.Count; li++)
        {
            var L = layers[li] as Dictionary<string, object>;
            if (li > 0) ac.AddLayer(L.S("name"));
            var layer = ac.layers[li];
            var sm = layer.stateMachine;
            var states = new List<AnimatorState>();
            foreach (var so in L.L("states"))
            {
                var s = so as Dictionary<string, object>;
                var st = sm.AddState(s.S("name"));
                AnimationClip clip; if (s.S("clip") != null && clips.TryGetValue(s.S("clip"), out clip)) st.motion = clip;
                st.speed = (float)s.N("speed", 1); st.writeDefaultValues = s.B("writeDefaults", true);
                states.Add(st);
            }
            int def = (int)L.N("defaultState", 0);
            if (def >= 0 && def < states.Count) sm.defaultState = states[def];
            var sl = L.L("states");
            for (int i = 0; i < sl.Count; i++)
                foreach (var to in (sl[i] as Dictionary<string, object>).L("transitions"))
                {
                    var t = to as Dictionary<string, object>; int d = (int)t.N("dest", -1);
                    var tr = d >= 0 && d < states.Count ? states[i].AddTransition(states[d]) : states[i].AddExitTransition();
                    Setup(tr, t);
                }
            foreach (var to in L.L("anyTransitions"))
            {
                var t = to as Dictionary<string, object>; int d = (int)t.N("dest", -1);
                if (d < 0 || d >= states.Count) continue;
                var tr = sm.AddAnyStateTransition(states[d]);
                Setup(tr, t);
                tr.canTransitionToSelf = t.B("canToSelf", true);
            }
            if (li > 0) { var ls = ac.layers; ls[li].defaultWeight = (float)L.N("defaultWeight", 0); ac.layers = ls; }
        }
        EditorUtility.SetDirty(ac);
    }

    static void Setup(AnimatorStateTransition tr, Dictionary<string, object> t)
    {
        tr.duration = (float)t.N("duration", 0); tr.offset = (float)t.N("offset", 0);
        tr.exitTime = (float)t.N("exitTime", 0); tr.hasExitTime = t.B("hasExitTime", false);
        tr.hasFixedDuration = t.B("fixedDuration", true);
        tr.interruptionSource = (TransitionInterruptionSource)(int)t.N("interruption", 0);
        tr.orderedInterruption = t.B("orderedInterruption", true);
        foreach (var co in t.L("conditions"))
        {
            var c = co as Dictionary<string, object>;
            tr.AddCondition((AnimatorConditionMode)(int)c.N("mode", 1), (float)c.N("threshold", 0), c.S("param"));
        }
    }
}
