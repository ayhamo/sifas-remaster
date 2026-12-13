using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using LLAS.Utils.Timeline;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;

// CUSTOM stage (user 2026-11-30, notes/arcade_coverage/custom_stage/DESIGN.md): a SIFAS song plays on another MV's stage. The
// song keeps its own MV (music, members, dance, cameras, member lighting, post); the stage comes from the chosen MV: its stage
// scene, its stage effect prefab and every stage track of its own timeline (ambient, coloring, emissive, displays, control
// effects, animations, activations: its stage switches), at that MV's own times on the song's clock.
//  - choice: -stagefrom <mv dir> (test; "own" = the song's stage), else settings.json stageFrom for the song's live
//    (MvSettings.StageFrom, deck screen Custom Stage toggle). Not for video MVs or arcade-only songs (their stage is re-timed to the
//    arcade show, ArcStage.cs).
//  - stage track = bound under /EntryPoint/Live/Stages/ (the stage scene / stage effect objects), or an unbound track of the
//    StageEffect group (CustomControl particle effects, whose binding the game ignores). Survey of all 330 library timelines:
//    DESIGN.md section 1. Camera-bound tracks (Post: bloom, DOF, flares) and member-bound ones stay the song's.
//  - the song's stage tracks are muted (their objects are not loaded); the stage MV's stage tracks move into the song's timeline
//    under a "CustomStage" root placed right after the song's StageEffect root (mixers run in output-track order), and are bound
//    with the stage MV's own binding info through the same finders as the song's.
//  - a song longer than the stage MV: after its end the stage's last state loops, the window from its last stage switch (an
//    activation change of a stage object) to its end, or from its show start (first Control clip) when it has no switch.
//  - penlight tempo: the stage's penlight clips take the beat (beatLength / beatOffset) of the song's own penlight clips.
public partial class MvPlayer
{
    // Showcase (user 2026-12-02, Stage = Random): a SIFAS stage for this MV only, not saved; cleared by Showcase.Stop
    public static int ShowcaseStageLive; public static string ShowcaseStageFrom;
    class StageSource
    {
        public string dir, name; public Manifest manifest;
        public readonly List<Entry> entries = new List<Entry>();   // its stage, stage_effect, shader and main timeline bundles
        public AssetBundle timelineBundle;
    }
    StageSource stageSrc;   // null: the song's own stage

    // stage track: see the header. bindPath = the track's TimelineAssetBindingInfo object path (null: no entry).
    static bool IsStageBinding(string bindPath) { return bindPath != null && bindPath.StartsWith("/EntryPoint/Live/Stages/", StringComparison.Ordinal); }
    // A group is never one: the bundles' GroupTracks are the Timeline2018 shim subclass, which the package's GetOutputTracks
    // lists (it skips only its own GroupTrack type), so the root StageEffect group would otherwise move whole, Post tracks and all.
    static bool IsStageTrack(TrackAsset t, string bindPath)
    {
        if (t is GroupTrack) return false;
        if (IsStageBinding(bindPath)) return true;
        if (bindPath != null) return false;
        TrackAsset root = t; while (root.parent is TrackAsset) root = (TrackAsset)root.parent;
        return root.name == "StageEffect";
    }

    static Dictionary<string, string> BindPaths(TimelineAssetBindingInfo b)
    {
        var d = new Dictionary<string, string>();
        if (b != null && b.bindingInfos != null) foreach (var bi in b.bindingInfos) if (!d.ContainsKey(bi.playableAssetPath)) d.Add(bi.playableAssetPath, bi.bindObjectPath);
        return d;
    }

    // the stage source of this MV, or null (own stage)
    StageSource OpenStageSource(Manifest manifest)
    {
        string v = Arg("-stagefrom"), from = "-stagefrom";
        if (v == null && !Showcase.Active) { v = MvSettings.StageFrom(manifest.live_id); from = "settings"; }   // a showcase MV: not the saved deck (user 12-03)
        if (v == null && ShowcaseStageLive == manifest.live_id && ShowcaseStageFrom != null) { v = ShowcaseStageFrom; from = "showcase"; }   // not saved: this MV only
        if (string.IsNullOrEmpty(v) || v == "own") return null;
        if (manifest.is_movie || manifest.audio_only) { Debug.Log("[STAGE] custom stage " + v + " (" + from + ") ignored: no 3D stage in this MV"); return null; }
        if (SifasDownload.LibraryManager.DonorOf(mvDir) != null || ArcDance.Borrowed)
        { Debug.LogWarning("[STAGE] custom stage " + v + " (" + from + ") ignored: an arcade-only song keeps its borrowed stage (re-timed to the arcade show)"); return null; }
        // the two choices exclude each other (the deck clears the other one on a pick); an arcade stage wins
        if (ArcStageModel.On) { Debug.LogWarning("[STAGE] custom stage " + v + " (" + from + ") ignored: arcade stage " + ArcStageModel.Requested + " chosen"); return null; }
        string dir = v;
        if (!Path.IsPathRooted(dir))
        {
            dir = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(mvDir).TrimEnd('\\', '/')), v);   // next to this MV (library win/mvs)
            if (!File.Exists(Path.Combine(dir, "manifest.json")) && MvApp.LibraryDir.Length > 0) dir = Path.Combine(MvApp.MvsDir, v);
        }
        dir = Path.GetFullPath(dir).TrimEnd('\\', '/');
        if (string.Equals(dir, Path.GetFullPath(mvDir).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)) { Debug.Log("[STAGE] custom stage " + v + " is this MV: own stage"); return null; }
        var mf = Path.Combine(dir, "manifest.json");
        if (!File.Exists(mf)) { Debug.LogWarning("[STAGE] custom stage " + v + " (" + from + ") not in the library (" + mf + "): own stage"); return null; }
        // a damaged stage MV manifest (user 12-09 audit, ship.md #4: truncated by a quit during a download or delete): the parse
        // threw into LoadFailed, and as the choice is saved per song, that song failed on every play. Own stage, as above.
        Manifest m; bool donor;
        try { m = JsonUtility.FromJson<Manifest>(File.ReadAllText(mf)); donor = SifasDownload.LibraryManager.DonorOf(dir) != null; }
        catch (Exception e) { Debug.LogWarning("[STAGE] custom stage " + v + " (" + from + "): its manifest " + mf + " is damaged (" + e.Message + "): own stage"); return null; }
        if (m == null || m.is_movie || m.audio_only || m.assets == null || donor)
        { Debug.LogWarning("[STAGE] custom stage " + v + " (" + from + ") is not a SIFAS 3D MV: own stage"); return null; }
        var tl = m.roles != null ? m.roles.FirstOrDefault(r => r.role == "timeline") : null;
        var src = new StageSource { dir = dir, name = Path.GetFileName(dir), manifest = m };
        foreach (var e in m.assets)
            if (e.table == "stage" || e.table == "stage_effect" || e.table == "shader" || (e.table == "live_timeline" && tl != null && e.asset_path_hex == tl.asset_path_hex)) src.entries.Add(e);
        if (tl == null || !src.entries.Any(e => e.table == "stage") || !src.entries.Any(e => e.table == "live_timeline"))
        { Debug.LogWarning("[STAGE] custom stage " + v + " (" + from + "): its manifest has no stage or timeline: own stage"); return null; }
        // every bundle it needs must be there (the song's own stage bundles are skipped when a custom stage is chosen)
        var gone = src.entries.Where(e => string.IsNullOrEmpty(e.file) || !File.Exists(Path.Combine(dir, e.file))).Select(e => e.table + " " + (e.file ?? "(no file)")).ToList();
        if (gone.Count > 0) { Debug.LogWarning("[STAGE] custom stage " + v + " (" + from + "): bundle missing (" + string.Join(", ", gone.ToArray()) + "): own stage"); return null; }
        Debug.Log("[STAGE] custom stage (" + from + "): " + src.name + " (live " + m.live_id + ", stage " + m.live_stage_id + ") on " + new DirectoryInfo(mvDir).Name + " (live " + manifest.live_id + ", stage " + manifest.live_stage_id + ")");
        return src;
    }

    // the stage MV's stage, stage effect, shader and timeline bundles (files the song already opened are reused). False when its
    // stage, timeline or (listed) stage effect bundle did not open (a corrupt file): what this opened is closed again, and the
    // caller opens the song's own stage instead (OpenOwnStage).
    bool LoadStageSource(ref AssetBundle stageBundle, ref AssetBundle stageEffectBundle)
    {
        int n = 0;
        var opened = new List<AssetBundle>(); var added = new List<string>();
        foreach (var e in stageSrc.entries)
        {
            var full = Path.GetFullPath(Path.Combine(stageSrc.dir, e.file));
            if (!loadedFiles.Add(full)) continue;   // the same file as one of the song's (shaders)
            added.Add(full);
            var b = D3DTextures.LoadBundle(full);
            if (b == null)
            {
                var fn = Path.GetFileName(e.file);
                b = AssetBundle.GetAllLoadedAssetBundles().FirstOrDefault(x => x != null && string.Equals(x.name, fn, StringComparison.OrdinalIgnoreCase));
                if (b == null) { Debug.LogError("[STAGE] custom stage bundle failed " + full); continue; }
            }
            else { bundles.Add(b); opened.Add(b); n++; }
            if (e.table == "stage") stageBundle = b;
            else if (e.table == "stage_effect") stageEffectBundle = b;
            else if (e.table == "live_timeline") stageSrc.timelineBundle = b;
        }
        Debug.Log("[STAGE] custom stage " + stageSrc.name + ": " + n + " bundles opened (stage " + (stageBundle != null) + ", effect " + (stageEffectBundle != null) + ", timeline " + (stageSrc.timelineBundle != null) + ")");
        bool effectOk = stageEffectBundle != null || !stageSrc.entries.Any(e => e.table == "stage_effect");
        if (stageBundle != null && stageSrc.timelineBundle != null && effectOk) return true;
        Debug.LogWarning("[STAGE] custom stage " + stageSrc.name + ": its " + (stageBundle == null ? "stage" : stageSrc.timelineBundle == null ? "timeline" : "stage effect") + " bundle did not open: own stage");
        foreach (var b in opened) { bundles.Remove(b); b.Unload(true); }
        foreach (var f in added) loadedFiles.Remove(f);
        stageBundle = null; stageEffectBundle = null; stageSrc.timelineBundle = null;
        return false;
    }

    // the song's own stage and stage effect bundles (as the bundle loop in Load opens them), after a custom stage failed to open
    void OpenOwnStage(Manifest manifest, Dictionary<string, AssetBundle> byHex, ref AssetBundle stageBundle, ref AssetBundle stageEffectBundle)
    {
        foreach (var e in manifest.assets)
        {
            if (e.table != "stage" && e.table != "stage_effect") continue;
            var full = Path.GetFullPath(Path.Combine(mvDir, e.file));
            if (!loadedFiles.Add(full)) continue;
            var b = D3DTextures.LoadBundle(full);
            if (b == null)
            {
                var fn = Path.GetFileName(e.file);
                b = AssetBundle.GetAllLoadedAssetBundles().FirstOrDefault(x => x != null && string.Equals(x.name, fn, StringComparison.OrdinalIgnoreCase));
                if (b == null) { Debug.LogError("[MV] failed to load bundle " + e.file); continue; }
                Debug.LogWarning("[MV] bundle " + e.file + " was still loaded: reused");
            }
            bundles.Add(b);
            byHex[e.asset_path_hex] = b;
            if (e.table == "stage") stageBundle = b; else stageEffectBundle = b;
        }
        Debug.Log("[STAGE] own stage opened (stage " + (stageBundle != null) + ", effect " + (stageEffectBundle != null) + ")");
    }

    static readonly MethodInfo AddChildM = typeof(TrackAsset).GetMethod("AddChild", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly MethodInfo RemoveSubTrackM = typeof(TrackAsset).GetMethod("RemoveSubTrack", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly PropertyInfo TrackObjectsP = typeof(TimelineAsset).GetProperty("trackObjects", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly MethodInfo InvalidateM = typeof(TimelineAsset).GetMethod("Invalidate", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly MethodInfo CreateClipM = typeof(TrackAsset).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
        .FirstOrDefault(m => m.Name == "CreateClipFromAsset" && m.GetParameters().Length == 1);
    static readonly FieldInfo BlendInF = typeof(TimelineClip).GetField("m_BlendInDuration", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldInfo BlendOutF = typeof(TimelineClip).GetField("m_BlendOutDuration", BindingFlags.Instance | BindingFlags.NonPublic);
    // loop copies: the clip's extrapolation modes (internal setters; the times are the track's, recomputed from the gaps) and its
    // animated parameters (one AnimationClip, read only, evaluated at the clip's local time: shared with the copy)
    static readonly FieldInfo PreExtraF = typeof(TimelineClip).GetField("m_PreExtrapolationMode", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldInfo PostExtraF = typeof(TimelineClip).GetField("m_PostExtrapolationMode", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldInfo CurvesF = typeof(TimelineClip).GetField("m_AnimationCurves", BindingFlags.Instance | BindingFlags.NonPublic);

    // The song's stage tracks muted, the stage MV's stage tracks moved in and bound (before the graph is built). Runs after the
    // song's bindings and quality set (MvPlayer.Load).
    void GraftStage(TimelineAsset tl, TimelineAssetBindingInfo songBindings, GameObject[] liveRoots, GameObject[] stageRoots, string propSkeletonName)
    {
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        var dtl = stageSrc.timelineBundle != null ? stageSrc.timelineBundle.LoadAllAssets<TimelineAsset>().FirstOrDefault() : null;
        var dbind = stageSrc.timelineBundle != null ? stageSrc.timelineBundle.LoadAllAssets<TimelineAssetBindingInfo>().FirstOrDefault() : null;
        if (dtl == null && dbind != null) dtl = dbind.timelineAsset as TimelineAsset;
        if (AddChildM == null || RemoveSubTrackM == null || TrackObjectsP == null || InvalidateM == null || CreateClipM == null)
            throw new MissingMethodException("[STAGE] Timeline internals (AddChild / RemoveSubTrack / trackObjects / Invalidate / CreateClipFromAsset) not found");
        double songLen = tl.duration;

        // 1 the song's own stage tracks: muted (its stage is not loaded); its penlight beat kept for the stage's penlights
        var songBinds = BindPaths(songBindings);
        var songPen = new List<TimelineClip>();
        int muted = 0;
        foreach (var t in tl.GetOutputTracks().ToList())
        {
            string bp; songBinds.TryGetValue(TrackPath(t), out bp);
            if (!IsStageTrack(t, bp)) continue;
            if (!t.muted) { muted++; songPen.AddRange(t.GetClips().Where(c => c.asset is LLAS.Scene.Live.LivePenlightClip)); }
            t.muted = true;
        }
        if (dtl == null) { Debug.LogError("[STAGE] custom stage " + stageSrc.name + ": no TimelineAsset in its timeline bundle; " + muted + " song stage tracks muted, the stage plays without its tracks"); return; }

        // the stage MV's length, read before its stage tracks move out (its duration is computed from the tracks it holds)
        double D = dtl.duration;

        // 2 the stage MV's stage tracks, bound to the stage just loaded with its own binding info (the song's finders)
        var dBinds = BindPaths(dbind);
        var moved = new List<TrackAsset>();
        int bound = 0, unbound = 0;
        foreach (var t in dtl.GetOutputTracks().ToList())
        {
            if (t.parent is AnimationTrack) continue;   // an override track goes with its parent
            string bp; dBinds.TryGetValue(TrackPath(t), out bp);
            if (!IsStageTrack(t, bp)) continue;
            moved.Add(t);
            if (bp == null) continue;   // CustomControl: the game ignores its binding
            var tr = FindLiveBindObject(liveRoots, bp, propSkeletonName) ?? FindStageBindObject(stageRoots, bp);
            if (tr == null) { var g = GameObject.Find(bp); if (g != null) tr = g.transform; }
            var bi = dbind.bindingInfos.First(x => x.playableAssetPath == TrackPath(t));
            var target = tr != null ? BindTarget(tr.gameObject, bi.bindObjectTypeName) : null;
            if (target == null) { unbound++; Debug.LogWarning("[STAGE] custom stage: no " + bi.bindObjectTypeName.Split(',')[0] + " at " + bp + " for " + TrackPath(t)); continue; }
            director.SetGenericBinding(t, target); bound++;
        }
        // the stage MV's quality set on its own tracks, as when it plays (PortQualitySet.Current is the loaded stage's)
        PortQualitySet.Apply(director, dtl, PortSplitScreen.Enabled);

        // 3 moved under CustomStage/<the stage MV's group path>, right after the song's StageEffect root
        var root = tl.CreateTrack(typeof(GroupTrack), null, "CustomStage");
        var groups = new Dictionary<string, TrackAsset>();
        foreach (var t in moved)
        {
            var chain = new List<string>();
            for (var p = t.parent as TrackAsset; p != null; p = p.parent as TrackAsset) chain.Insert(0, p.name);
            TrackAsset parent = root; string key = "";
            foreach (var n in chain)
            {
                key += "/" + n; TrackAsset g;
                if (!groups.TryGetValue(key, out g)) { g = tl.CreateTrack(typeof(GroupTrack), parent, n); groups[key] = g; }
                parent = g;
            }
            var old = t.parent as TrackAsset;
            if (old != null) RemoveSubTrackM.Invoke(old, new object[] { t });
            AddChildM.Invoke(parent, new object[] { t });
        }
        var list = (List<ScriptableObject>)TrackObjectsP.GetValue(tl, null);
        int at = list.FindIndex(o => o is TrackAsset && ((TrackAsset)o).name == "StageEffect");
        if (at >= 0) { list.Remove(root); list.Insert(at + 1, root); }
        InvalidateM.Invoke(tl, null);
        var all = new List<TrackAsset>();
        Action<TrackAsset> walk = null;
        walk = x => { if (!(x is GroupTrack)) all.Add(x); foreach (var c in x.GetChildTracks()) walk(c); };
        foreach (var t in moved) walk(t);

        // 4 penlight tempo: the song's beat (its penlight clip at the stage clip's start, else the nearest one)
        int pens = 0;
        if (songPen.Count > 0)
            foreach (var c in all.SelectMany(x => x.GetClips()).Where(k => k.asset is LLAS.Scene.Live.LivePenlightClip))
            {
                var s = songPen.OrderBy(x => x.start <= c.start && c.start < x.end ? 0.0 : Math.Min(Math.Abs(x.start - c.start), Math.Abs(x.end - c.start))).First();
                var a = (LLAS.Scene.Live.LivePenlightClip)c.asset; var sa = (LLAS.Scene.Live.LivePenlightClip)s.asset;
                a.beatLength = sa.beatLength; a.beatOffset = sa.beatOffset; pens++;
            }

        // 5 a song longer than the stage MV: the stage's last state loops from its last stage switch (or its show start)
        double S = 0; string why = "start";
        int copies = 0;
        if (songLen > D + 1e-3 && D < 5.0)   // no window to loop (an empty or very short stage timeline): its end state holds
            Debug.LogWarning(string.Format(ci, "[STAGE] custom stage {0}: its timeline is {1:F2} s long, too short to loop over the song's {2:F2} s: not looped", stageSrc.name, D, songLen));
        else if (songLen > D + 1e-3)
        {
            foreach (var t in all.OfType<ActivationTrack>())
                foreach (var c in t.GetClips())
                {
                    if (c.start > 0.05 && c.start < D - 0.05 && c.start > S) { S = c.start; why = "stage switch (" + t.name + ")"; }
                    if (c.end > 0.05 && c.end < D - 0.05 && c.end > S) { S = c.end; why = "stage switch (" + t.name + ")"; }
                }
            if (S == 0)
            {
                var ctl = all.Where(t => t.parent is TrackAsset && ((TrackAsset)t.parent).name == "Control").SelectMany(t => t.GetClips()).Where(c => c.start > 0.05).Select(c => c.start).DefaultIfEmpty(0).Min();
                if (ctl > 0) { S = ctl; why = "show start (first Control clip)"; }
            }
            if (D - S < 5.0) { S = 0; why = "start (window under 5 s)"; }   // D >= 5 here: the step D - S is at least 5 s
            int curvesLost = 0, markers = 0;
            foreach (var t in all)
            {
                var orig = t.GetClips().ToList();
                markers += t.GetMarkerCount();
                for (double a0 = D; a0 < songLen - 1e-3; a0 += D - S)
                {
                    double w0 = S, w1 = Math.Min(D, S + (songLen - a0));
                    foreach (var c in orig)
                    {
                        var asset = c.asset as PlayableAsset; if (asset == null) continue;
                        double cs = Math.Max(c.start, w0), ce = Math.Min(c.end, w1); if (ce - cs < 1e-3) continue;
                        var nc = (TimelineClip)CreateClipM.Invoke(t, new object[] { ScriptableObject.Instantiate(asset) });
                        nc.start = a0 + (cs - w0); nc.duration = ce - cs; nc.timeScale = c.timeScale;
                        nc.clipIn = c.clipIn + (cs - c.start) * c.timeScale; nc.displayName = c.displayName;
                        nc.easeInDuration = cs == c.start ? c.easeInDuration : 0; nc.easeOutDuration = ce == c.end ? c.easeOutDuration : 0;
                        if (BlendInF != null) BlendInF.SetValue(nc, cs == c.start ? c.blendInDuration : 0.0);
                        if (BlendOutF != null) BlendOutF.SetValue(nc, ce == c.end ? c.blendOutDuration : 0.0);
                        nc.mixInCurve = c.mixInCurve; nc.mixOutCurve = c.mixOutCurve;
                        nc.blendInCurveMode = c.blendInCurveMode; nc.blendOutCurveMode = c.blendOutCurveMode;
                        if (PreExtraF != null && PostExtraF != null) { PreExtraF.SetValue(nc, PreExtraF.GetValue(c)); PostExtraF.SetValue(nc, PostExtraF.GetValue(c)); }
                        if (c.curves != null) { if (CurvesF != null) CurvesF.SetValue(nc, c.curves); else curvesLost++; }
                        copies++;
                    }
                }
            }
            if (PreExtraF == null || PostExtraF == null) Debug.LogWarning("[STAGE] custom stage loop: TimelineClip extrapolation fields not found, the copies have no extrapolation");
            if (curvesLost > 0) Debug.LogWarning("[STAGE] custom stage loop: TimelineClip.m_AnimationCurves not found, " + curvesLost + " copies lost their animated parameters");
            if (markers > 0) Debug.LogWarning("[STAGE] custom stage loop: " + markers + " markers on the looped stage tracks are not copied into the loop");
        }
        // the song's length stays the timeline's (a longer stage MV would lengthen it)
        tl.durationMode = TimelineAsset.DurationMode.FixedLength; tl.fixedDuration = songLen;
        Debug.Log(string.Format(ci, "[STAGE] custom stage {0}: muted {1} song stage tracks; moved {2} stage tracks ({3} with sub-tracks, {4} clips) from {5}, bound {6}, unbound {7}; penlight beat from the song on {8} clips ({9} song clips); song {10:F2} s, stage MV {11:F2} s{12}",
            stageSrc.name, muted, moved.Count, all.Count, all.Sum(t => t.GetClips().Count()), dtl.name, bound, unbound, pens, songPen.Count, songLen, D,
            songLen > D + 1e-3 && D >= 5.0 ? string.Format(ci, ", loop {0:F2}-{1:F2} s from {2} ({3} clip copies)", S, D, why, copies) : ""));
        foreach (var t in moved)
            if (t is ActivationTrack)
                Debug.Log("[STAGE] stage switch track " + TrackPath(t) + ": " + string.Join(" ", t.GetClips().Select(c => c.start.ToString("F2", ci) + "-" + c.end.ToString("F2", ci)).ToArray()));
    }

    // ResolveImpl 0x295FCFC (as the binding loop in Load): GameObject type -> the GameObject, Animator -> the Animator on it or a
    // child, other types -> that component, or the GameObject when the port's stand-in lacks it (null only for a missing Animator)
    static UnityEngine.Object BindTarget(GameObject go, string bindObjectTypeName)
    {
        UnityEngine.Object target = go;
        var typeName = bindObjectTypeName.Split(',')[0];
        if (typeName == "UnityEngine.Animator") target = go.GetComponent<Animator>() ?? go.GetComponentInChildren<Animator>();
        else if (typeName != "UnityEngine.GameObject")
        {
            var c = go.GetComponent(typeName.Split('.').Last());
            if (c != null) target = c;
        }
        return target;
    }
}
