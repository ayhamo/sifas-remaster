using System.Collections.Generic;
using System.Linq;
using LLAS.Components.Members;
using LLAS.Components.Timeline;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using UnityEngine.Timeline;

// Face assembly, re-implemented from the game's IL2CPP code (see re/NOTES.md):
//   CommonCoreMember.MergeFace -> MergeAndCombineFaceMesh.MergeAndCombine
//     MergeFace       : move facedynamic parts into the member's Head_All (SetParent, worldPositionStays=false),
//                       give every face renderer the member's head material, destroy the facedynamic root
//     GetFaceRenderers: all SkinnedMeshRenderers under Head_All/mesh_face except "Eye"
//     RepairRootBone  : "Eye" gets rootBone = bones[0] = Head_All/Head_Face
//     CombineFace     : merge those meshes (blend shapes kept by name) into one "CombineFace" SkinnedMeshRenderer
// The facial clips animate "mesh_face/CombineFace" blend shapes and Head_Face/Face_Root/... eye bones, relative to Head_All.
public static class FaceMerge
{
    const string HeadFace = "Head_Face", MeshFace = "mesh_face", Eye = "Eye", Combined = "CombineFace";

    /// Returns the member's Head_All, or null when the model has no head to merge into.
    public static Transform Merge(GameObject memberModel, GameObject facePrefab, out SifasStubTypes.MemberFaceData faceData, out Material headMaterial)
    {
        faceData = null; headMaterial = null;
        var headAll = memberModel.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == "Head_All");
        if (headAll == null) { Debug.LogWarning("[FACE] no Head_All in " + memberModel.name); return null; }
        var memberMeshFace = headAll.Find(MeshFace);
        var memberHeadFace = headAll.Find(HeadFace);
        // Head material: CommonCoreMember.MergeFace 0x27C17F4 passes BodyParts.headMaterial (BodyPartManager@0x48, ldr at
        // 0x27C1988) into MergeAndCombine 0x2C94F0C.
        var bpm = memberModel.GetComponentInChildren<BodyPartManager>(true);
        headMaterial = bpm != null ? bpm.headMaterial : null;
        if (headMaterial == null)
        {
            // Port-only fallback (the game has no such path): the member's own *_head renderer material.
            var anyHead = headAll.GetComponentsInChildren<Renderer>(true).FirstOrDefault(r => r.sharedMaterial != null && r.sharedMaterial.name.EndsWith("_head"));
            headMaterial = anyHead != null ? anyHead.sharedMaterial : null;
            Debug.LogWarning("[FACE] " + memberModel.name + ": no BodyPartManager.headMaterial, using " + (headMaterial != null ? headMaterial.name : "null") + " (port fallback)");
        }
        if (memberMeshFace == null || memberHeadFace == null || headMaterial == null)
        { Debug.LogWarning("[FACE] incomplete head on " + memberModel.name); return null; }

        var face = Object.Instantiate(facePrefab, memberModel.transform);
        // the facedynamic's own MemberFaceData (eye / mouth tables, lip sync weight), taken now: the instance is destroyed below
        // and Unity then reports its component as null (audit 2026-11-28 #3: read after DestroyImmediate, so always the fallbacks)
        var mf = face.GetComponent<MemberFace>(); faceData = mf != null ? mf.memberFaceData : null;
        var moved = new List<Transform>();
        foreach (Transform part in face.transform.Cast<Transform>().ToList())
        {
            if (part.name == "display_OnOff")
            {
                part.SetParent(headAll, false); moved.Add(part);
                // LiveCoreMemberHead.InitializeDefault (0x2F67E18): SetChildRenderersEnable(child, false) for each child
                foreach (Transform c in part) foreach (var r in c.GetComponentsInChildren<Renderer>(true)) r.enabled = false;
            }
            else if (part.name == HeadFace)
                foreach (Transform c in part.Cast<Transform>().ToList())
                    if (c.name == "Face_Root") { c.SetParent(memberHeadFace, false); moved.Add(c); }
            if (part.name == MeshFace)
                foreach (Transform c in part.Cast<Transform>().ToList()) { c.SetParent(memberMeshFace, false); moved.Add(c); }
        }
        foreach (var t in moved)
            foreach (var r in t.GetComponentsInChildren<Renderer>(true)) r.sharedMaterial = headMaterial;

        // RepairRootBone (before the facedynamic's own Head_Face is destroyed)
        foreach (var smr in memberMeshFace.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (smr.name != Eye) continue;
            smr.rootBone = memberHeadFace;
            var bones = smr.bones;
            for (int i = 0; i < bones.Length; i++)
                if (i == 0 || (bones[i] != null && bones[i].name == HeadFace && bones[i].IsChildOf(face.transform))) bones[i] = memberHeadFace;
            smr.bones = bones;
        }
        Object.DestroyImmediate(face);

        var inputs = memberMeshFace.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r.name != Eye && r.sharedMesh != null).ToArray();
        // the head's member id (facedynamic "ch0101_facedynamic"): the arcade brow profiles are per character (AddBrowShapes)
        int memberId; int.TryParse(facePrefab.name.Length >= 6 && facePrefab.name.StartsWith("ch") ? facePrefab.name.Substring(2, 4) : "", out memberId);
        CombineFace(inputs, headMaterial, memberMeshFace, memberId);
        return headAll;
    }

    class Shape { public string name; public float weight; public Vector3[] dv, dn, dt; }

    // Brow-only moods for the arcade face (user 12-08, C1; NOT the game's: SIFAS has no brow-only shape). SIFAS Eye 15 Sad /
    // 16 Angry are one blend shape each on Eye_Around (eye_facial_015 / 016: the clips set only that shape at 100, 016 also
    // shrinks the pupils by bone scale), and they reshape the lids and eye whites as well as the brows, so mixed in for an arcade
    // brow mood the members glared. The brows are islands of their own in Eye_Around: on each side the eye surround is the largest
    // island and the brow is the side's other island with the highest top, when that top is above the surround's (You's brows
    // dip below the top of her eye surround, so "entirely above it" found none for her). Every SIFAS face has exactly two
    // (notes/overnight/face_1208/brow_survey.py over all 30 facedynamic bundles: 60-96 brow vertices, the largest delta on them
    // 5.3-20.1 mm for 015 and 7.1-26.3 mm for 016, against at most 7.7 / 8.2 mm elsewhere). ArcBrow.sad / ArcBrow.anger are those two
    // shapes on the brow islands only (the islands are separate meshes, so no falloff is needed); MemberFacial drives them with
    // the face file's B lines (the arcade brow clips 230-242, arc_face.py).
    // 12-09 (user: "eyebrows are incorrect", Kinmirai Happy End 98.5 s Ruby / 99.5 s You glared where the arcade brow only
    // tilts): the arcade brow clips move the brow differently in kind from 015 / 016 (anger_middle tilts it about its middle and
    // keeps its height; 016 also lowers it by ~0.15 brow spacing; c1m: one scale fits 15 of 54 member x clip pairs). So with
    // Arcade/brow_profiles.txt (tools/arcade/batch/brow_profiles.py) each clip gets its own shape ArcBrow.<clip>: the arcade's
    // movement of that member's brow (per side, 12 bins from the inner to the outer end, (outwards, up, forwards) / brow
    // spacing) carried onto the SIFAS brow island by place along it and scaled by the SIFAS brow spacing. ArcBrow.sad / .anger
    // (the 015 / 016 cut) stay for a head without a profile (no file, or a member outside 1-9 / 101-109).
    public const string BrowSad = "ArcBrow.sad", BrowAnger = "ArcBrow.anger", BrowClip = "ArcBrow.";
    // member id -> clip -> [side 0 = x < 0, 1 = x > 0] -> bins (outwards, up, forwards) / brow spacing
    static Dictionary<int, Dictionary<int, Vector3[][]>> browProfiles;
    public static void ResetBrowProfiles() { browProfiles = null; }
    static Dictionary<int, Vector3[][]> BrowProfiles(int memberId)
    {
        if (browProfiles == null)
        {
            var all = new Dictionary<int, Dictionary<int, Vector3[][]>>();
            var file = System.IO.Path.Combine(System.IO.Path.Combine(GameDir.Root, "Arcade"), "brow_profiles.txt");
            if (System.IO.File.Exists(file))
            {
                var inv = System.Globalization.CultureInfo.InvariantCulture; int ln = 0;
                foreach (var line in System.IO.File.ReadAllLines(file))
                {
                    ln++; var f = line.Split(' '); if (f.Length < 5 || f[0] != "P") continue;
                    try
                    {
                        int sid = int.Parse(f[1], inv), clip = int.Parse(f[2], inv), side = int.Parse(f[3], inv) > 0 ? 1 : 0, nb = int.Parse(f[4], inv);
                        if (nb <= 0 || f.Length != 5 + 3 * nb) throw new System.FormatException(f.Length + " fields for " + nb + " bins");
                        var p = new Vector3[nb];
                        for (int b = 0; b < nb; b++) p[b] = new Vector3(float.Parse(f[5 + 3 * b], inv), float.Parse(f[6 + 3 * b], inv), float.Parse(f[7 + 3 * b], inv));
                        Dictionary<int, Vector3[][]> bc; if (!all.TryGetValue(sid, out bc)) all[sid] = bc = new Dictionary<int, Vector3[][]>();
                        Vector3[][] sides; if (!bc.TryGetValue(clip, out sides)) bc[clip] = sides = new Vector3[2][];
                        sides[side] = p;
                    }
                    catch (System.FormatException e) { throw new System.IO.InvalidDataException(file + " line " + ln + ": " + e.Message, e); }
                }
                browProfiles = all;
            }
            else return null;
        }
        Dictionary<int, Vector3[][]> r; return browProfiles.TryGetValue(memberId, out r) ? r : null;
    }
    static void AddBrowShapes(Mesh mesh, Matrix4x4 m, int offset, int total, Dictionary<string, Shape> byName, List<Shape> shapes, string who, int memberId)
    {
        string s15 = null, s16 = null;
        for (int b = 0; b < mesh.blendShapeCount; b++)
        {
            var nm = mesh.GetBlendShapeName(b);
            if (nm.EndsWith("eye_facial_015")) s15 = nm; else if (nm.EndsWith("eye_facial_016")) s16 = nm;
        }
        if (s15 == null && s16 == null) return;
        int n = mesh.vertexCount; var v = mesh.vertices;
        var par = new int[n]; for (int i = 0; i < n; i++) par[i] = i;
        System.Func<int, int> find = null;
        find = x => { while (par[x] != x) { par[x] = par[par[x]]; x = par[x]; } return x; };
        System.Action<int, int> join = (a, c) => { int ra = find(a), rc = find(c); if (ra != rc) par[ra] = rc; };
        for (int s = 0; s < mesh.subMeshCount; s++)
        {
            var t = mesh.GetTriangles(s);
            for (int i = 0; i + 2 < t.Length; i += 3) { join(t[i], t[i + 1]); join(t[i + 1], t[i + 2]); }
        }
        var at = new Dictionary<Vector3Int, int>();   // vertices at one place (UV / normal seams) are one island
        for (int i = 0; i < n; i++)
        {
            var k = new Vector3Int(Mathf.RoundToInt(v[i].x * 1e5f), Mathf.RoundToInt(v[i].y * 1e5f), Mathf.RoundToInt(v[i].z * 1e5f));
            int j; if (at.TryGetValue(k, out j)) join(i, j); else at[k] = i;
        }
        var count = new Dictionary<int, int>(); var sumX = new Dictionary<int, float>(); var maxY = new Dictionary<int, float>();
        for (int i = 0; i < n; i++)
        {
            int r = find(i); int c; count.TryGetValue(r, out c); count[r] = c + 1;
            float y; sumX[r] = (sumX.TryGetValue(r, out y) ? y : 0f) + v[i].x;
            maxY[r] = maxY.TryGetValue(r, out y) ? Mathf.Max(y, v[i].y) : v[i].y;
        }
        var brows = new HashSet<int>();
        foreach (int sg in new[] { -1, 1 })
        {
            var side = count.Keys.Where(r => Mathf.Sign(sumX[r]) == sg).OrderByDescending(r => count[r]).ThenBy(r => r).ToList();
            if (side.Count < 2) continue;
            int cand = side.Skip(1).OrderByDescending(r => maxY[r]).First();
            if (maxY[cand] > maxY[side[0]]) brows.Add(cand);
        }
        int nb = 0; for (int i = 0; i < n; i++) if (brows.Contains(find(i))) nb++;
        if (brows.Count != 2)
        { Debug.LogWarning("[FACE] " + who + ": " + brows.Count + " brow islands (2 expected), no brow-only shapes"); return; }
        foreach (var pr in new[] { new KeyValuePair<string, string>(s15, BrowSad), new KeyValuePair<string, string>(s16, BrowAnger) })
        {
            Shape src;
            if (pr.Key == null || !byName.TryGetValue(pr.Key, out src) || byName.ContainsKey(pr.Value)) continue;
            var sh = new Shape { name = pr.Value, weight = src.weight, dv = new Vector3[total], dn = new Vector3[total], dt = new Vector3[total] };
            for (int s = 0; s < mesh.subMeshCount; s++)
                for (int i = 0, o = offset + s * n; i < n; i++)
                    if (brows.Contains(find(i))) { sh.dv[o + i] = src.dv[o + i]; sh.dn[o + i] = src.dn[o + i]; sh.dt[o + i] = src.dt[o + i]; }
            byName[pr.Value] = sh; shapes.Add(sh);
        }
        Debug.Log("[FACE] " + who + ": brow-only shapes from " + s15 + " / " + s16 + " on " + nb + " brow vertices (2 islands)");
        var prof = BrowProfiles(memberId);
        if (prof == null) { Debug.Log("[FACE] " + who + ": no arcade brow profile for member " + memberId + ", brow moods on the 015 / 016 cut"); return; }
        // per side (as brow_profiles.py, in this mesh's own space): the island's vertices, u = 0 at the inner end (smallest |x|)
        // to 1 at the outer end, forwards = +z when the inner end sits in front of the outer, D = spacing of the two centroids
        var idx = new List<int>[2] { new List<int>(), new List<int>() }; var cen = new Vector3[2];
        foreach (int root in brows)
        {
            int sd = sumX[root] > 0 ? 1 : 0;
            for (int i = 0; i < n; i++) if (find(i) == root) idx[sd].Add(i);
        }
        for (int sd = 0; sd < 2; sd++) { foreach (int i in idx[sd]) cen[sd] += v[i]; cen[sd] /= idx[sd].Count; }
        float D = (cen[0] - cen[1]).magnitude;
        var u = new float[n]; var fw = new float[2];
        for (int sd = 0; sd < 2; sd++)
        {
            float lo = idx[sd].Min(i => Mathf.Abs(v[i].x)), hi = idx[sd].Max(i => Mathf.Abs(v[i].x));
            foreach (int i in idx[sd]) u[i] = hi > lo ? (Mathf.Abs(v[i].x) - lo) / (hi - lo) : 0f;
            var inner = idx[sd].Where(i => u[i] < 0.25f).ToList(); var outer = idx[sd].Where(i => u[i] > 0.75f).ToList();
            fw[sd] = inner.Count > 0 && outer.Count > 0 && inner.Average(i => v[i].z) > outer.Average(i => v[i].z) ? 1f : -1f;
        }
        int made = 0; float largest = 0f;
        foreach (var kv in prof.OrderBy(x => x.Key))
        {
            var nm = BrowClip + kv.Key;
            if (byName.ContainsKey(nm) || kv.Value[0] == null || kv.Value[1] == null) continue;
            var sh = new Shape { name = nm, weight = 100f, dv = new Vector3[total], dn = new Vector3[total], dt = new Vector3[total] };
            for (int sd = 0; sd < 2; sd++)
            {
                var p = kv.Value[sd]; int nbin = p.Length; float sg = sd == 1 ? 1f : -1f;
                foreach (int i in idx[sd])
                {
                    // bins are means over [b / nbin, (b + 1) / nbin): their values sit at the bin centres, linear between them
                    float x = Mathf.Clamp(u[i] * nbin - 0.5f, 0f, nbin - 1); int b0 = Mathf.Min((int)x, nbin - 1), b1 = Mathf.Min(b0 + 1, nbin - 1);
                    var q = Vector3.Lerp(p[b0], p[b1], x - b0) * D;
                    var d = m.MultiplyVector(new Vector3(sg * q.x, q.y, fw[sd] * q.z));
                    largest = Mathf.Max(largest, d.magnitude);
                    for (int s = 0; s < mesh.subMeshCount; s++) sh.dv[offset + s * n + i] = d;
                }
            }
            byName[nm] = sh; shapes.Add(sh); made++;
        }
        Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "[FACE] {0}: {1} arcade brow shapes for member {2} (Arcade/brow_profiles.txt), brow spacing {3:F4}, sides {4} / {5} vertices, largest move {6:F4}",
            who, made, memberId, D, idx[0].Count, idx[1].Count, largest));
    }

    // Like the game's CombineFace, but meshes are combined in mesh_face's local space and blend-shape deltas are
    // rotated with them, so the result stays correct whatever pose the model is in when this runs.
    static void CombineFace(SkinnedMeshRenderer[] inputs, Material headMaterial, Transform meshFace, int memberId)
    {
        if (inputs.Length == 0) return;
        // CombineMeshes copies a mesh's whole vertex buffer for each of its submesh instances, so a mesh with k submeshes adds
        // k copies of its vertices; the blend-shape deltas are written for every copy (audit 2026-11-28 #21: total counted one)
        int total = inputs.Sum(r => r.sharedMesh.vertexCount * r.sharedMesh.subMeshCount);
        var shapes = new List<Shape>();
        var byName = new Dictionary<string, Shape>();
        var combines = new List<CombineInstance>();
        int offset = 0;
        foreach (var r in inputs)
        {
            var mesh = r.sharedMesh;
            var m = meshFace.worldToLocalMatrix * r.transform.localToWorldMatrix;
            if (mesh.subMeshCount != 1) Debug.LogWarning("[FACE] " + r.name + " has " + mesh.subMeshCount + " submeshes");
            for (int s = 0; s < mesh.subMeshCount; s++)
                combines.Add(new CombineInstance { mesh = mesh, subMeshIndex = s, transform = m });
            int n = mesh.vertexCount;
            var dv = new Vector3[n]; var dn = new Vector3[n]; var dt = new Vector3[n];
            for (int b = 0; b < mesh.blendShapeCount; b++)
            {
                var name = mesh.GetBlendShapeName(b);
                Shape sh;
                if (!byName.TryGetValue(name, out sh))
                {
                    sh = new Shape { name = name, weight = mesh.GetBlendShapeFrameWeight(b, 0), dv = new Vector3[total], dn = new Vector3[total], dt = new Vector3[total] };
                    byName[name] = sh; shapes.Add(sh);
                }
                mesh.GetBlendShapeFrameVertices(b, 0, dv, dn, dt);
                for (int s = 0; s < mesh.subMeshCount; s++)
                    for (int i = 0, o = offset + s * n; i < n; i++)
                    {
                        sh.dv[o + i] = m.MultiplyVector(dv[i]);
                        sh.dn[o + i] = m.MultiplyVector(dn[i]);
                        sh.dt[o + i] = m.MultiplyVector(dt[i]);
                    }
            }
            AddBrowShapes(mesh, m, offset, total, byName, shapes, r.name, memberId);
            offset += n * mesh.subMeshCount;
        }
        var combined = new Mesh { name = Combined };
        if (total > 65000) combined.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
        combined.CombineMeshes(combines.ToArray(), true, true);
        if (combined.vertexCount == total)
            foreach (var sh in shapes) combined.AddBlendShapeFrame(sh.name, sh.weight, sh.dv, sh.dn, sh.dt);
        else Debug.LogWarning("[FACE] vertex count mismatch after combine, blend shapes skipped");
        combined.RecalculateBounds();
        // AS/Member darkens a vertex to 0.35 where its colour's blue < 0.1: report the colours the combined face carries
        // (dark faces on an AMD Radeon iGPU, D3D11, 12-13; not on NVIDIA)
        System.Func<Mesh, string> colInfo = mm => {
            if (!mm.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Color)) return "none";
            var cs = mm.colors; int dark = 0; foreach (var c in cs) if (c.b < 0.1f) dark++;
            return dark + "/" + cs.Length + " blue<0.1"; };
        Debug.Log("[FACE] vertex colours: " + string.Join(", ", inputs.Select(r => r.name + " " + colInfo(r.sharedMesh)).ToArray()) + " -> combined " + colInfo(combined));

        var go = new GameObject(Combined);
        go.layer = inputs[0].gameObject.layer;
        go.transform.SetParent(meshFace, false);
        // CombineFace 0x2C95984, from 0x2C96240: renderer settings in the game's order. updateWhenOffscreen is never set.
        var smr = go.AddComponent<SkinnedMeshRenderer>();
        smr.renderingLayerMask = inputs[0].renderingLayerMask;                                  // 0x2C9629C/0x2C962B4 (inputs[0])
        smr.sharedMesh = combined;                                                              // 0x2C962C4
        smr.sharedMaterial = headMaterial;                                                      // 0x2C962D4
        smr.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;                        // 0x2C962E4 (0)
        smr.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;              // 0x2C962F4 (0)
        smr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;                    // 0x2C96304 (0)
        smr.receiveShadows = false;                                                             // 0x2C96314
        smr.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;              // 0x2C96324 (2)
        smr.skinnedMotionVectors = false;                                                       // 0x2C96334
        smr.allowOcclusionWhenDynamic = false;                                                  // 0x2C96428
        foreach (var r in inputs) Object.DestroyImmediate(r.gameObject);
        Debug.Log(string.Format("[FACE] combined {0} meshes, {1} verts, {2} blend shapes under {3}, material {4}", inputs.Length, total, shapes.Count, meshFace.parent.name, headMaterial.name));
    }
}

// Drives one member's face from the timeline's /MemberN/{Eye,Mouth,Cheek} tracks, the way the game's
// MemberEyeMixer / MemberLipSyncMixer / MemberCheekMixer do: per expression index, sum (clip blend x clip weight),
// and play the matching clips from the member's expression tables on Head_All's Animator. Weight left over
// (< 1) blends back to the rest pose (eyes open, mouth closed).
[DefaultExecutionOrder(-550)]   // game script order (globalgamemanagers MonoScript m_ExecutionOrder)
public class MemberFacial : MonoBehaviour
{
    // Enum.GetValues order (ascending) of MemberEyeClip.AnimationIndex / MemberLipSyncClip.AnimationIndex (dump.cs)
    static readonly int[] EyeAnimIndices = { 1, 2, 3, 4, 5, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 101, 102, 900, 999 };
    static readonly int[] LipAnimIndices = { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 101, 102, 999 };
    static readonly int[] AnimationForLipsync = { 1, 2, 3, 4, 5, 6 };   // LiveMemberLipSync..cctor @299A9CC (A I U E O N)

    // MemberFacialAnimationBase (CreateAnimationClip @27C39F4, ResetWeightAll @27C26F4, ProcessFrameDefault @27C5174)
    class FacialControl
    {
        class Info { public int clipIndex; public AnimationClipPlayable clip; public float length, weightRate; }
        public AnimationMixerPlayable mixer;
        readonly Dictionary<int, Info> infos = new Dictionary<int, Info>();
        public int Count { get { return infos.Count; } }
        public bool Has(int idx) { return infos.ContainsKey(idx); }

        public FacialControl(PlayableGraph graph, LLAS.Scene.Live.Components.MemberFacialAnimationDataTable table, int[] enumValues, System.Func<int, float> rateOf)
        {
            var datas = table != null && table.datas != null ? table.datas.ToList() : new List<SifasStubTypes.AnimationData>();
            mixer = AnimationMixerPlayable.Create(graph, datas.Count);            // LiveCoreMemberHead.InitializeDefault: normalizeWeights = true (no effect since Unity 2019, removed here)
            int clipIndex = 0;
            foreach (int idx in enumValues)                                              // first table entry whose index matches
            {
                var d = datas.FirstOrDefault(q => q != null && q.index == idx);
                if (d == null || d.clip == null) continue;
                var cp = AnimationClipPlayable.Create(graph, d.clip);
                cp.SetApplyFootIK(false);
                graph.Connect(cp, 0, mixer, clipIndex);
                mixer.SetInputWeight(clipIndex, 0f);
                infos.Add(idx, new Info { clipIndex = clipIndex, clip = cp, length = d.clip.length, weightRate = rateOf(idx) });
                clipIndex++;
            }
        }
        public void StartProcessFrame() { foreach (var i in infos.Values) mixer.SetInputWeight(i.clipIndex, 0f); }
        // LiveMemberAnimationMask.ProcessFrameMask 0x27C3E58 + UpdateAnimationMask 0x27C3F4C (minRateToActive 0.51, ctor 0x27C4038):
        // binary board; the last call with w >= 0.51 wins; an index without a clip leaves every weight 0 (default = neutral).
        public void ProcessFrameMask(int animationIndex, float weight)
        {
            if (0.51f > weight) return;
            Info r; bool found = infos.TryGetValue(animationIndex, out r) && r.clipIndex >= 0;
            StartProcessFrame();
            if (found) mixer.SetInputWeight(r.clipIndex, 1f);
        }
        public void ProcessFrame(int animationIndex, bool isSyncTimeToWeight, float weight, float animSpeed = 1f)
        {
            Info i;
            if (!infos.TryGetValue(animationIndex, out i)) return;
            mixer.SetInputWeight(i.clipIndex, i.weightRate * weight);
            if (isSyncTimeToWeight)
            {
                if (!Mathf.Approximately((float)i.clip.GetTime() - i.length * weight, 0f))
                { i.clip.SetSpeed(0); i.clip.SetTime(i.length * weight); }
            }
            else i.clip.SetSpeed(animSpeed);
        }
        // The game's head graph is played on GameTime: every clip playable advances by dt*speed whatever its weight.
        // This graph is evaluated manually, so advance the clocks by hand.
        public void AdvanceTime(float dt) { foreach (var i in infos.Values) Advance(i.clip, dt); }
        public static void Advance(Playable p, float dt) { p.SetTime(p.GetTime() + dt * p.GetSpeed()); }
    }

    // MemberCheekBase (Initialize @27C4A88, ApplyEnable @27C4C14, ApplyCheek @27C4CCC)
    class CheekControl
    {
        static Texture2DArray textureArray;
        static readonly int TexArrayIndexId = Shader.PropertyToID("_CheekTexArrayIndex"), IntensityId = Shader.PropertyToID("_CheekIntensity"), TexId = Shader.PropertyToID("_CheekTex");
        readonly Material mat; bool cheekEnabled; int lastIndex = -1; float lastIntensity = -1f;
        public CheekControl(Material m) { mat = m; }
        public void Initialize()
        {
            if (textureArray == null) textureArray = Resources.Load<Texture2DArray>("Live/Characters/facialAssets/cheek_array");
            if (textureArray != null) mat.SetTexture(TexId, textureArray);
            ApplyEnable(false, true);
            lastIndex = 0; lastIntensity = 0f;
            mat.SetFloat(TexArrayIndexId, 0f); mat.SetFloat(IntensityId, 0f);
        }
        public void ApplyEnable(bool enable, bool force = false)
        {
            if (cheekEnabled == enable && !force) return;
            cheekEnabled = enable;
            if (enable) mat.EnableKeyword("_CHEEK_ON"); else mat.DisableKeyword("_CHEEK_ON");
        }
        public void ApplyCheek(int index, float intensity)
        {
            if (lastIndex == index && Mathf.Approximately(intensity, lastIntensity)) return;
            lastIndex = index; lastIntensity = intensity;
            mat.SetFloat(TexArrayIndexId, index); mat.SetFloat(IntensityId, intensity);
        }
    }
    FacialControl eyeCtl, mouthCtl;
    // Rina-chan Board (library/ports/PortRinaBoard.md): LiveCoreMemberHead.InitializeMaskForRinaFacialTrack 0x2F677C0 /
    // InitializeMask 0x2F67AEC. Eye on layer 0, mouth on layer 1, rate 1, no gaze, no cheek. maskMode = board model in a slot
    // without isRinaFacial tracks (LiveMemberAnimationMask); otherwise LiveMemberAnimationForRinaTrack with InCutin false
    // (= ProcessFrameDefault, the normal rule). InCutin is only set by the skill cut-in buses: not in MVs.
    public bool board;
    bool maskMode;
    CheekControl cheekCtl;

    static int GetIndexFromParameterName(string p)   // MemberLipSyncMixer.GetIndexFromParameterName @26EAF58 (case-sensitive)
    {
        if (p == "a") return 1; if (p == "i") return 2; if (p == "u") return 3;
        if (p == "e") return 4; if (p == "o") return 5; if (p == "n") return 6; return 0;
    }

    // Arcade face (-arcade <dir> with face_*.txt, or -arcface <file>): the arcade facial module (tools/arcade/batch/arc_face.py,
    // arc_facesim.py: lip sync envelope, expression presets, blinks, eye look-at) already mapped to SIFAS indices replaces this
    // member's SIFAS Eye/Mouth/Cheek/Gaze tracks. Times on the SIFAS timeline clock; every line has 8 fields, key c<SIFAS id>:
    //   E <key> <start> <end> <eye index> <weight> <easeIn> <easeOut>     expression eye shape (ArcSums)
    //   M <key> <start> <end> <mouth index> <weight> <easeIn> <easeOut>   mouth clip of older files (ArcSums)
    //   L <key> <t0> <t1> <mouth index> <w0> <w1> 0                       mouth weight, linear over [t0, t1) (the arcade envelope)
    //   K <key> <t0> <t1> 1 <w0> <w1> 0                                   blink: the eyes close by w (the arcade blink generator)
    //   B <key> <t0> <t1> <1 sad | 2 anger> <w0> <w1> <clip> [k]          brow-only mood (arcade brow clips 230-242): FaceMerge
    //                                                                       ArcBrow.sad / ArcBrow.anger (user 12-08, C1); w already
    //                                                                       times k, the measured depth scale of that clip (c1m)
    //   H <key> <t0> <t1> <eye index 1 | 5> <w0> <w1> 0                   light lid (arcade blink10/20, smileblink10/20 x level):
    //                                                                       added to that SIFAS eye shape (user 12-08, C1)
    //   G <key> <t0> <t1> <mode> <target id> <part or point> <rate>       eye look-at window (type 21)
    //   S <key> <t0> <t1> <sensitivity> <rate> 0 0                        look sensitivity window (type 22)
    //   C <key> <pitch max> <pitch min> <yaw max> <gain> 0 0              the character's eye control data (radians)
    //   T <key> <t0> <t1> <speed> 0 0 0                                   teary eyes (type 17): ArcHd plays clip 400 (arcade head)
    struct ArcClip { public double s, e; public int idx; public float w, ein, eout; }
    struct ArcSeg { public double s, e; public int idx; public float w0, w1; }
    class ArcFace
    {
        public readonly List<ArcClip> eye = new List<ArcClip>(), mouth = new List<ArcClip>();
        public readonly List<ArcSeg> lip = new List<ArcSeg>(), blink = new List<ArcSeg>(), brow = new List<ArcSeg>(), lid = new List<ArcSeg>();
        public readonly List<ArcSeg> browClip = new List<ArcSeg>();   // the B lines by arcade clip (idx = 230-242), raw clip weight
        public readonly List<ArcEyeLook.Win> look = new List<ArcEyeLook.Win>(), sens = new List<ArcEyeLook.Win>();
        public float[] ctl;
        public readonly List<Teary> teary = new List<Teary>();
        public double lipMax, blinkMax, browMax, lidMax;   // longest piece: the lookup walks back that far from the binary search
        public readonly float[] browCap = { 1f, 1f, 1f };   // largest brow weight per shape: 1 x the largest k of its B lines
    }
    static Dictionary<int, ArcFace> arcFace;
    static readonly bool NoBrowLid = ArcDance.Arg("-arcbrow") == "0";
    // -arcbrowscale 0 (TEST): B weights divided by their k (9th field) = the brow weights before 12-08 c1m (no depth scale)
    static readonly bool NoBrowScale = ArcDance.Arg("-arcbrowscale") == "0";
    ArcFace arc;
    List<ArcClip> arcEye, arcMouth;
    public static void ResetArc() { arcFace = null; FaceMerge.ResetBrowProfiles(); ArcEyeLook.Nodes.Clear(); ArcEyeLook.HdNodes.Clear(); }   // per MV (MvPlayer): the setting or the song may change
    static void LoadArcFace()
    {
        if (arcFace != null) return;
        // built in a local and published whole: a bad line used to throw for the first member while the others then used the
        // half-filled static (audit 2026-11-28 #21). A bad line now ends the MV load with the file and line (MvPlayer.LoadFailed).
        var faces = new Dictionary<int, ArcFace>();
        var file = ArcDance.FaceFile;   // "Arcade dance" setting, -arcade, -arcdance or -arcface
        if (file == null || !System.IO.File.Exists(file)) { arcFace = faces; return; }
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        int ln = 0;
        foreach (var line in System.IO.File.ReadAllLines(file))
        {
            ln++;
            var f = line.Split(' '); if (f.Length < 8) continue;
            try
            {
                // key: SIFAS stage position (old files) or c<SIFAS character id> (batch files: a lineup chosen in the UI moves members)
                int pos = f[1].StartsWith("c") ? -int.Parse(f[1].Substring(1), inv) : int.Parse(f[1], inv);
                ArcFace l; if (!faces.TryGetValue(pos, out l)) faces[pos] = l = new ArcFace();
                System.Func<int, double> D = i => double.Parse(f[i], inv);
                System.Func<int, float> F = i => float.Parse(f[i], inv);
                System.Func<int, int> I = i => int.Parse(f[i], inv);
                switch (f[0])
                {
                    case "E": case "M":
                        (f[0] == "E" ? l.eye : l.mouth).Add(new ArcClip { s = D(2), e = D(3), idx = I(4), w = F(5), ein = F(6), eout = F(7) }); break;
                    case "L": case "K": case "B": case "H":
                        var g = new ArcSeg { s = D(2), e = D(3), idx = I(4), w0 = F(5), w1 = F(6) };
                        if (f[0] == "L") { l.lip.Add(g); l.lipMax = System.Math.Max(l.lipMax, g.e - g.s); }
                        else if (f[0] == "K") { l.blink.Add(g); l.blinkMax = System.Math.Max(l.blinkMax, g.e - g.s); }
                        else if (NoBrowLid) break;   // -arcbrow 0 (TEST): B / H lines ignored, the face as before 12-08
                        else if (f[0] == "B")
                        {
                            // k (c1m): the clip's measured depth scale, already in w0 / w1; files before c1m have no 9th field (k 1)
                            float k = f.Length > 8 ? F(8) : 1f;
                            if (k <= 0f) throw new System.FormatException("brow scale " + f[8]);
                            // the clip's own weight (w / k) for its arcade-shaped shape ArcBrow.<clip> (12-09), when the head has it
                            l.browClip.Add(new ArcSeg { s = g.s, e = g.e, idx = I(7), w0 = g.w0 / k, w1 = g.w1 / k });
                            if (NoBrowScale) { g.w0 /= k; g.w1 /= k; k = 1f; }
                            if (g.idx >= 1 && g.idx <= 2) l.browCap[g.idx] = Mathf.Max(l.browCap[g.idx], k);
                            l.brow.Add(g); l.browMax = System.Math.Max(l.browMax, g.e - g.s);
                        }
                        else { l.lid.Add(g); l.lidMax = System.Math.Max(l.lidMax, g.e - g.s); }
                        break;
                    case "G": l.look.Add(new ArcEyeLook.Win { s = D(2), e = D(3), mode = I(4), target = I(5), sub = I(6), rate = F(7), sens = 1f }); break;
                    case "S": l.sens.Add(new ArcEyeLook.Win { s = D(2), e = D(3), sens = F(4), rate = F(5) }); break;
                    case "C": l.ctl = new[] { F(2), F(3), F(4), F(5) }; break;
                    case "T": l.teary.Add(new Teary { s = D(2), e = D(3), speed = F(4) }); break;
                }
            }
            catch (System.FormatException e) { throw new System.IO.InvalidDataException("arcade face file " + file + " line " + ln + ": " + e.Message, e); }
            catch (System.OverflowException e) { throw new System.IO.InvalidDataException("arcade face file " + file + " line " + ln + ": " + e.Message, e); }
        }
        foreach (var l in faces.Values)
        {
            l.lip.Sort((x, y) => x.s.CompareTo(y.s)); l.blink.Sort((x, y) => x.s.CompareTo(y.s));
            l.brow.Sort((x, y) => x.s.CompareTo(y.s)); l.lid.Sort((x, y) => x.s.CompareTo(y.s)); l.browClip.Sort((x, y) => x.s.CompareTo(y.s));
            l.look.Sort((x, y) => x.s.CompareTo(y.s)); l.sens.Sort((x, y) => x.s.CompareTo(y.s));
        }
        arcFace = faces;
        Debug.Log("[ARC] face: " + arcFace.Count + " members from " + System.IO.Path.GetFileName(file));
    }
    // Sum of the linear pieces active at t (half-open [t0, t1): pieces of one index join end to start), per index.
    static void SegSums(List<ArcSeg> segs, double maxLen, double t, Dictionary<int, float> sums)
    {
        int lo = 0, hi = segs.Count;   // first piece starting after t
        while (lo < hi) { int m = (lo + hi) >> 1; if (segs[m].s <= t) lo = m + 1; else hi = m; }
        for (int i = lo - 1; i >= 0 && segs[i].s >= t - maxLen - 1e-6; i--)
        {
            var g = segs[i]; if (t >= g.e) continue;
            float u = g.e > g.s ? (float)((t - g.s) / (g.e - g.s)) : 0f;
            float cur; sums.TryGetValue(g.idx, out cur); sums[g.idx] = cur + g.w0 + (g.w1 - g.w0) * u;
        }
    }
    // The arcade head (ArcHd, style Arcade full) in an arcade outfit: its outfit file has no face clips (they are per outfit, not
    // per song), so the mouth stayed shut and the eyes never blinked (user 12-13, Steam Deck video). This member's arcade face of
    // the song (the face_*.txt this rig already plays) goes onto the arcade face morphs instead. The arcade head's 45 morphs are
    // the character's 45 facial clips in clip order (notes/arcade_test/faces/probe1.txt: mouth 000-011 = morphs 0-9, eyes
    // 100-125 = 10-27, brows 200-252 = 28-44; ArcHd's groups 0-9 / 10-27 / 28-44). The face file's SIFAS indices back to the
    // arcade clips they came from (tools/arcade/batch/arc_face.py VOWEL / MOUTH_PART / preset_eye / LID / BROW):
    //   mouth 1 a, 2 i, 3 u, 4 e, 5 o, 6 n, 7 smile, 8 laugh -> clips 1, 2, 4, 5, 6, 7, 10, 11
    //   eye 1 closed -> 115 blink100, 2 half (closed 0.3-0.9) -> 113 blink60, 4 open -> 101 eyeopen, 5 smile closed -> 125
    //   smileblink100 (the E weight carries the level), 12 / 13 winks -> 102 / 103; H lids: 1 -> 115, 5 -> 125 (w = level);
    //   K blinks -> 100 blink (shuts the eyes over the expression, as FaceRig does); B brow clips 230-242 -> their own morphs.
    // false when this rig has no arcade face (then ArcHd keeps the rest face).
    public static readonly int[] ArcHeadClips = { 0, 1, 2, 3, 4, 5, 6, 7, 10, 11, 100, 101, 102, 103, 104, 105, 110, 111, 112, 113, 114, 115,
        120, 121, 122, 123, 124, 125, 200, 201, 210, 211, 212, 220, 221, 222, 230, 231, 232, 240, 241, 242, 250, 251, 252 };
    static readonly Dictionary<int, int> arcHeadMorph = ArcHeadClips.Select((c, i) => new KeyValuePair<int, int>(c, i)).ToDictionary(kv => kv.Key, kv => kv.Value);
    static readonly Dictionary<int, int> sifMouthClip = new Dictionary<int, int> { { 1, 1 }, { 2, 2 }, { 3, 4 }, { 4, 5 }, { 5, 6 }, { 6, 7 }, { 7, 10 }, { 8, 11 } };
    static readonly Dictionary<int, int> sifEyeClip = new Dictionary<int, int> { { 1, 115 }, { 2, 113 }, { 4, 101 }, { 5, 125 }, { 12, 102 }, { 13, 103 } };
    // The 45 clip morphs by name, in clip order. Aqours heads carry 51 or 53 morphs: these 45 first, in this order, then their
    // extras (big_a, small_a, big_i, small_o, eye_R/L_Blink; Dia also eye_special, mouth_special); 12-13 Jingle Bells ga
    // Tomaranai log). A head whose first 45 do not match is left at rest instead of being driven by index.
    static readonly string[] ArcHeadMorphNames = { "default", "a", "i", "i_small", "u", "e", "o", "n", "mouth_smile", "mouth_happy",
        "eye_blink", "eye_open", "eye_r_wink", "eye_l_wink", "eye_r_smilewink", "eye_l_smilewink", "eye_blink10", "eye_blink20",
        "eye_blink40", "eye_blink60", "eye_blink80", "eye_blink100", "eye_smileblink10", "eye_smileblink20", "eye_smileblink40",
        "eye_smileblink60", "eye_smileblink80", "eye_smileblink100", "eyebrow_r_wink", "eyebrow_l_wink", "eyebrow_default_up",
        "eyebrow_default_middle", "eyebrow_default_down", "eyebrow_smile_up", "eyebrow_smile_middle", "eyebrow_smile_down",
        "eyebrow_sad_up", "eyebrow_sad_middle", "eyebrow_sad_down", "eyebrow_anger_up", "eyebrow_anger_middle", "eyebrow_anger_down",
        "eyebrow_straight_up", "eyebrow_straight_middle", "eyebrow_straight_down" };
    /// -1 when the head's first 45 morphs are the 45 clips in order, else the first index that is not
    public static int ArcHeadOrderMismatch(string[] names)
    {
        if (names == null || names.Length < ArcHeadMorphNames.Length) return 0;
        for (int i = 0; i < ArcHeadMorphNames.Length; i++)
        {
            var n = names[i].ToLowerInvariant(); var want = ArcHeadMorphNames[i];
            bool ok = n.EndsWith("_" + want) || (i == 0 && n.EndsWith("_defaul"));   // Kanan's default morph is cut to "Kanan_face_defaul"
            if (!ok) return i;
        }
        return -1;
    }
    readonly Dictionary<int, float> headSums = new Dictionary<int, float>();
    public bool ArcadeHeadWeights(double t, float[] mw)
    {
        if (arc == null || mw == null || mw.Length < ArcHeadClips.Length) return false;   // heads with more (51 / 53) keep their extras at 0
        int m;
        headSums.Clear();
        if (arcMouth != null) ArcSums(arcMouth, t, headSums);
        if (arc.lip.Count > 0) SegSums(arc.lip, arc.lipMax, t, headSums);
        foreach (var kv in headSums) { int c; if (sifMouthClip.TryGetValue(kv.Key, out c)) mw[arcHeadMorph[c]] += Mathf.Clamp01(kv.Value); }
        headSums.Clear();
        if (arcEye != null) ArcSums(arcEye, t, headSums, true);
        if (arc.lid.Count > 0) SegSums(arc.lid, arc.lidMax, t, headSums);
        foreach (var kv in headSums) { int c; if (sifEyeClip.TryGetValue(kv.Key, out c)) { m = arcHeadMorph[c]; mw[m] = Mathf.Min(1f, mw[m] + Mathf.Clamp01(kv.Value)); } }
        if (arc.blink.Count > 0)
        {
            headSums.Clear(); SegSums(arc.blink, arc.blinkMax, t, headSums);
            float b; headSums.TryGetValue(1, out b); b = Mathf.Clamp01(b);
            if (b > 0f) { for (int i = 10; i <= 27; i++) mw[i] *= 1f - b; m = arcHeadMorph[100]; mw[m] = Mathf.Min(1f, mw[m] + b); }
        }
        if (arc.browClip.Count > 0)
        {
            headSums.Clear(); SegSums(arc.browClip, arc.browMax, t, headSums);
            foreach (var kv in headSums) if (arcHeadMorph.TryGetValue(kv.Key, out m) && m >= 28) mw[m] = Mathf.Min(1f, mw[m] + Mathf.Clamp01(kv.Value));
        }
        return true;
    }

    // Arcade expression presets overlap (1:02 of 91370: a brow mood 59.8-62.8 s with "eyes closed" 61.9-62.8 s; 2400+ overlaps
    // over the ported songs). In the arcade they drive different parts (lid clips 100-125 vs brow clips 230-242) and stack;
    // a SIFAS eye index is a whole eye-region expression, so summing them gave a half-and-half face (half-lidded, uneven).
    // Here an eye clip fades out under one that started later (its ease-in is the cross-fade). Brow moods never reach the
    // eye track (arc_face.py maps only lid shapes: closed / smile / wink): they are B lines on brow-only shapes (12-08, C1).
    static readonly List<KeyValuePair<ArcClip, float>> arcActive = new List<KeyValuePair<ArcClip, float>>();
    static readonly List<int> arcKeys = new List<int>();
    static void ArcSums(List<ArcClip> clips, double t, Dictionary<int, float> sums, bool eye = false)
    {
        arcActive.Clear();
        foreach (var c in clips)
        {
            if (t < c.s || t > c.e) continue;
            // fade-in: one ease over the clip ramp / blend-in; fade-out: the preset blend-out of the arcade facial module,
            // curve 5 (weight (1 - u)^2 over the blend-out after it lets go, arc_facesim.py; 12-08 fx5: SmoothStep opened the
            // eyes 2-3 frames after the arcade capture, 11005 Hanamaru 22.4 s)
            float wi = 1f, wo = 1f;
            if (c.ein > 0 && t < c.s + c.ein) wi = (float)((t - c.s) / c.ein);
            if (c.eout > 0 && t > c.e - c.eout) wo = (float)((c.e - t) / c.eout);
            arcActive.Add(new KeyValuePair<ArcClip, float>(c, Mathf.Min(Mathf.SmoothStep(0f, 1f, wi), wo * wo)));
        }
        foreach (var a in arcActive)
        {
            var c = a.Key; float w = a.Value;
            if (eye)
            {
                float over = 0f;
                foreach (var b in arcActive)
                {
                    var d = b.Key; if (d.idx == c.idx) continue;
                    if (d.s > c.s) over = Mathf.Max(over, b.Value);
                }
                w *= 1f - over;
            }
            float cur; sums.TryGetValue(c.idx, out cur); sums[c.idx] = Mathf.Min(1f, cur + c.w * w);
        }
        // shapes cross-fading into each other must not add up past one full shape
        float total = 0f; foreach (var v in sums.Values) total += v;
        if (total > 1f) { arcKeys.Clear(); arcKeys.AddRange(sums.Keys); foreach (var k in arcKeys) sums[k] /= total; }
    }

    PlayableDirector director;
    PlayableGraph graph;
    AnimationMixerPlayable eyeMixer, mouthMixer, gazeMixer;
    TimelineClip[] eyeClips = new TimelineClip[0], mouthClips = new TimelineClip[0], cheekClips = new TimelineClip[0], gazeClips = new TimelineClip[0];
    /// LiveMemberEyeContact.gazingTargets (Initialize @29978FC): Members[i] Eye_Root -> key i+1, 21 = LiveCoreCameraManager.MainCamera
    /// transform, 22 = stage AudiencesPoint.
    public static Dictionary<int, Transform> GazeTargets = new Dictionary<int, Transform>();
    // LiveCoreCameraManager.IsSplitScreenEnabled 0x2F6163C (effect exists and is active = the timeline has a SplitScreen track)
    public static bool SplitScreenEnabled;
    Transform eyeRoot;
    // LiveMemberEyeContact PlayingData / gaze mixer port = GazeDirection: Right, Left, Up, Down, RightUp, LeftUp
    const int GRight = 0, GLeft = 1, GUp = 2, GDown = 3, GRightUp = 4, GLeftUp = 5;
    readonly float[] gazeWeight = new float[6];
    readonly bool[] gazeHasClip = new bool[6];
    // TimelineClipData[2] (TargetType, TransitionRate, GazePosition); TargetType 0 = empty slot
    struct GazeSlot { public int target; public float rate; public Vector3 pos; }
    readonly GazeSlot[] gazeSlots = new GazeSlot[2];
    Material headMaterial;

    /// Expression tables by asset name ("ch0001_MemberEyeAnimationData"), used when MemberFace's own references don't resolve.
    public static Dictionary<string, LLAS.Scene.Live.Components.MemberFacialAnimationDataTable> Tables =
        new Dictionary<string, LLAS.Scene.Live.Components.MemberFacialAnimationDataTable>();

    static string Describe(LLAS.Scene.Live.Components.MemberFacialAnimationDataTable t)
    {
        if (t == null) return "null";
        return t.name + " datas=" + (t.datas == null ? "null" : t.datas.Count + " clips=" + t.datas.Count(d => d.clip != null));
    }

    static bool IsRinaFacial(TrackAsset t) => (t is MemberEyeTrack && ((MemberEyeTrack)t).isRinaFacial != 0) || (t is MemberLipSyncTrack && ((MemberLipSyncTrack)t).isRinaFacial != 0);
    static IEnumerable<TrackAsset> FacialTracks(TimelineAsset timeline, int position) => timeline.GetOutputTracks()
        .Where(t => (t is MemberEyeTrack || t is MemberLipSyncTrack) && t.parent is TrackAsset && ((TrackAsset)t.parent).name == "Member" + position);
    // LiveDirector.ShouldUseRinaFacialTracks 0x2924ED4: head has mesh_facedots (board) && any Eye/LipSync track of the slot has isRinaFacial.
    public static bool UseRinaTracks(TimelineAsset timeline, int position, bool board) => board && FacialTracks(timeline, position).Any(IsRinaFacial);
    // LiveDirector.InitializeMemberHead 0x2924D04 -> SetupFacialTrackMute 0x29250D4, for every member slot: each Eye/LipSync track
    // of the slot gets muted = isRinaFacial != useRina (the serialized flag is overwritten). Called before the graph is built: a
    // muted track is not compiled, so it has no mixer and LiveMixerV2.Active hands its readers nothing. KAGAYAKI Don't forget!
    // (12128) ships EyeRina / MouthRina muted, and its board stayed on the neutral face until 12-16; 12010 ships them unmuted.
    // Returns the number of flags changed.
    public static int SetupFacialTrackMute(TimelineAsset timeline, int position, bool board)
    {
        bool useRina = UseRinaTracks(timeline, position, board); int n = 0;
        foreach (var t in FacialTracks(timeline, position)) { bool m = IsRinaFacial(t) != useRina; if (t.muted != m) { t.muted = m; n++; } }
        return n;
    }

    // partId: the member this slot has in the MV as made (before the custom deck); the arcade face (face_*.txt c<id>) is the
    // slot's part, like the arcade dance (ArcDance.PartId). 0 = the character's own id.
    public void Init(PlayableDirector director, TimelineAsset timeline, int position, SifasStubTypes.MemberFaceData data, Material headMaterial, string charaId, int partId = 0)
    {
        this.director = director; this.headMaterial = headMaterial; Position = position;
        Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[FACE] Member{0} {1}: data={2} eye={3} mouth={4} lipSync={5}", position, charaId, data != null,
            data != null ? Describe(data.animationTableEye) : "-", data != null ? Describe(data.animationTableMouth) : "-",
            data != null && data.lipSync != null ? data.lipSync.weight.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) : "-"));
        if (data == null) data = new SifasStubTypes.MemberFaceData();
        LLAS.Scene.Live.Components.MemberFacialAnimationDataTable tbl;
        if ((data.animationTableEye == null || data.animationTableEye.datas == null || data.animationTableEye.datas.Count == 0)
            && Tables.TryGetValue(charaId + "_membereyeanimationdata", out tbl)) data.animationTableEye = tbl;
        if ((data.animationTableMouth == null || data.animationTableMouth.datas == null || data.animationTableMouth.datas.Count == 0)
            && Tables.TryGetValue(charaId + "_membermouthanimationdata", out tbl)) data.animationTableMouth = tbl;
        Debug.Log(string.Format("[FACE] Member{0} using eye={1} mouth={2}", position, Describe(data.animationTableEye), Describe(data.animationTableMouth)));
        float weightRate = data.lipSync != null ? data.lipSync.weight : 1f;   // MemberFaceData.LipSync.Weight, used raw
        var group = "Member" + position;
        bool useRina = UseRinaTracks(timeline, position, board);   // the mutes were already set by SetupFacialTrackMute (MvPlayer)
        maskMode = board && !useRina;
        if (board) Debug.Log("[FACE] Member" + position + " Rina-chan Board: " + (useRina ? "Rina facial tracks (ForRinaTrack)" : "mask mode (LiveMemberAnimationMask)"));
        foreach (var t in timeline.GetOutputTracks())
        {
            var parent = t.parent as TrackAsset;
            if (parent == null || parent.name != group) continue;
            // The game picks the mixer by track type (each Member*Track.CreateTrackMixer, e.g. LiveTrackBase<MemberLipSyncMixer>.CreateTrackMixer 0x2B3A7D4);
            // track names differ between MVs ("Mouth" vs "LipSync").
            if (t is MemberEyeTrack) { if ((((MemberEyeTrack)t).isRinaFacial != 0) == useRina) eyeClips = t.GetClips().ToArray(); }
            else if (t is MemberLipSyncTrack) { if ((((MemberLipSyncTrack)t).isRinaFacial != 0) == useRina) mouthClips = t.GetClips().ToArray(); }
            else if (t is MemberCheekTrack) cheekClips = t.GetClips().ToArray();
            else if (t is MemberGazeTrack) gazeClips = t.GetClips().ToArray();
        }
        // batch tool (tools/arcade/batch): -dumplip <file> appends this member's SIFAS lip clips, used to measure the arcade lip
        // clock per song. Line: <charaId> <position> <start s> <duration s> <mouth index> <paramName>
        var dump = ArcDance.Arg("-dumplip");
        if (!string.IsNullOrEmpty(dump) && !board)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            System.IO.File.AppendAllText(dump, string.Concat(mouthClips.Select(c =>
            {
                var a = c.asset as MemberLipSyncClip; if (a == null) return "";
                int k = a.index; if (k == 0) k = GetIndexFromParameterName(a.paramName);
                return string.Format(inv, "{0} {1} {2:F3} {3:F3} {4} {5}\n", charaId, position, c.start, c.duration, k, string.IsNullOrEmpty(a.paramName) ? "-" : a.paramName);
            }).ToArray()));
        }
        LoadArcFace();
        int cid; int.TryParse(new string((charaId ?? "").Where(char.IsDigit).ToArray()), out cid);
        if (partId != 0) cid = partId;
        // a borrowed stage (song without a SIFAS MV of its own, played on a donor MV): the SIFAS blush track was timed to the
        // donor song, so it goes; the arcade has no blush track to replace it
        if (ArcDance.Borrowed) cheekClips = new TimelineClip[0];
        ArcId = cid;
        if (!board && (arcFace.TryGetValue(-cid, out arc) || arcFace.TryGetValue(position, out arc)))
        {
            // the face from the arcade: arcade expressions, lip sync, blinks and eye look-at, no SIFAS ones mixed in. The SIFAS
            // blush track stays on a song's own MV: it follows the music and the arcade has no blush track to replace it.
            arcEye = arc.eye; arcMouth = arc.mouth;
            eyeClips = new TimelineClip[0]; mouthClips = new TimelineClip[0]; gazeClips = new TimelineClip[0];
            Debug.Log(string.Format("[ARC] face Member{0}: {1} eye, {2} mouth clips, {3} lip / {4} blink pieces, {5} looks, eye control {6}",
                position, arcEye.Count, arcMouth.Count, arc.lip.Count, arc.blink.Count, arc.look.Count, arc.ctl != null));
        }
        eyeRoot = GetComponentsInChildren<Transform>(true).FirstOrDefault(x => x.name == "Eye_Root");
        if (arc != null && arc.brow.Count > 0)
        {
            browSmr = GetComponentsInChildren<SkinnedMeshRenderer>(true).FirstOrDefault(x => x.name == "CombineFace" && x.sharedMesh != null);
            if (browSmr != null)
            {
                browIdx[1] = browSmr.sharedMesh.GetBlendShapeIndex(FaceMerge.BrowSad); browIdx[2] = browSmr.sharedMesh.GetBlendShapeIndex(FaceMerge.BrowAnger);
                // arcade-shaped shapes (12-09): used when the head has one for every clip the B lines name, else the 015 / 016 cut
                browClipIdx.Clear();
                foreach (var c in arc.browClip.Select(g => g.idx).Distinct())
                    browClipIdx[c] = browSmr.sharedMesh.GetBlendShapeIndex(FaceMerge.BrowClip + c);
                if (browClipIdx.Values.Any(i => i < 0)) browClipIdx.Clear();
            }
            Debug.Log(string.Format("[ARC] face Member{0}: {1} brow pieces, {2} light-lid pieces, brow-only shapes {5} (sad {3} anger {4})",
                position, arc.brow.Count, arc.lid.Count, browIdx[1], browIdx[2],
                browClipIdx.Count > 0 ? "arcade clips " + string.Join(",", browClipIdx.Keys.OrderBy(c => c).Select(c => c.ToString()).ToArray()) : "015 / 016 cut"));
        }
        if (arc != null)
        {
            look = new ArcEyeLook(arc.look, arc.sens, arc.ctl, cid);
            if (eyeRoot != null) ArcEyeLook.Nodes[cid] = ArcEyeLook.NodesOf(transform, eyeRoot, null);
        }

        var anim = GetComponent<Animator>() ?? gameObject.AddComponent<Animator>();
        anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        graph = PlayableGraph.Create(name + "_Facial");
        graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
        if (board)
        {
            eyeCtl = new FacialControl(graph, data.animationTableEye, EyeAnimIndices, i => 1f);        // LiveMemberAnimationMask.Initialize 0x27C3928: rate 1
            mouthCtl = new FacialControl(graph, data.animationTableMouth, LipAnimIndices, i => 1f);
            eyeMixer = eyeCtl.mixer; mouthMixer = mouthCtl.mixer;
            var bl = AnimationLayerMixerPlayable.Create(graph, 2);
            graph.Connect(eyeMixer, 0, bl, 0); bl.SetInputWeight(0, 1f);       // layer 0 = eye
            graph.Connect(mouthMixer, 0, bl, 1); bl.SetInputWeight(1, 1f);     // layer 1 = mouth
            AnimationPlayableOutput.Create(graph, "Facial", anim).SetSourcePlayable(bl);
            Debug.Log(string.Format("[FACE] Member{0} board: eye clips {1}/{2} entries, mouth clips {3}/{4} entries", position, eyeClips.Length, eyeCtl.Count, mouthClips.Length, mouthCtl.Count));
            return;
        }
        mouthCtl = new FacialControl(graph, data.animationTableMouth, LipAnimIndices, i => System.Array.IndexOf(AnimationForLipsync, i) >= 0 ? weightRate : 1f);
        eyeCtl = new FacialControl(graph, data.animationTableEye, EyeAnimIndices, i => 1f);
        eyeMixer = eyeCtl.mixer; mouthMixer = mouthCtl.mixer;
        // arcade face: an index without a clip in this member's table plays nothing (ProcessFrame skips it = neutral face)
        if (arcEye != null)
        {
            var noEye = arcEye.Select(c => c.idx).Distinct().Where(i => !eyeCtl.Has(i)).ToArray();
            var noMouth = arcMouth.Select(c => c.idx).Concat(arc.lip.Select(c => c.idx)).Distinct().Where(i => !mouthCtl.Has(i)).ToArray();
            if (noEye.Length + noMouth.Length > 0)
                Debug.LogWarning(string.Format("[ARC] face Member{0} {1}: no table clip for eye [{2}] mouth [{3}] (plays neutral)", position, charaId,
                    string.Join(",", noEye.Select(i => i.ToString()).ToArray()), string.Join(",", noMouth.Select(i => i.ToString()).ToArray())));
            else Debug.Log(string.Format("[ARC] face Member{0} {1}: all arcade indices have table clips (eye {2}, mouth {3})", position, charaId,
                string.Join(",", arcEye.Select(c => c.idx).Distinct().OrderBy(i => i).Select(i => i.ToString()).ToArray()),
                string.Join(",", arcMouth.Select(c => c.idx).Concat(arc.lip.Select(c => c.idx)).Distinct().OrderBy(i => i).Select(i => i.ToString()).ToArray())));
        }
        // LiveMemberEyeContact gets its own mixer of the direction clips (GazeDirection -> eye table entry)
        gazeMixer = BuildGaze(data.animationTableEye);
        // LiveCoreMemberHead.InitializeDefault (Ghidra 0x2F67E18): AnimationLayerMixerPlayable, override layers at weight 1,
        // in order lip sync, eye expression, gaze. Gaze must be its own layer: summing it into the eye mixer over-drives the eye bones.
        var layers = AnimationLayerMixerPlayable.Create(graph, 3);
        graph.Connect(mouthMixer, 0, layers, 0); layers.SetInputWeight(0, 1f);
        graph.Connect(eyeMixer, 0, layers, 1); layers.SetInputWeight(1, 1f);
        graph.Connect(gazeMixer, 0, layers, 2); layers.SetInputWeight(2, 1f);
        var output = AnimationPlayableOutput.Create(graph, "Facial", anim);
        output.SetSourcePlayable(layers);
        if (headMaterial != null) { cheekCtl = new CheekControl(headMaterial); cheekCtl.Initialize(); }
        Debug.Log(string.Format("[FACE] Member{0}: eye clips {1}/{2} entries, mouth clips {3}/{4} entries, cheek clips {5}, lipSync rate {6}",
            position, eyeClips.Length, eyeCtl.Count, mouthClips.Length, mouthCtl.Count, cheekClips.Length, weightRate));
    }

    // LiveMemberEyeContact.Initialize @29978FC: 6-input normalized mixer; port i = GazeDirection i, clip = first eye table entry
    // whose clip name ends with "006".."011" (Right, Left, Up, Down, RightUp, LeftUp). The clips free-run on the graph's GameTime.
    AnimationMixerPlayable BuildGaze(LLAS.Scene.Live.Components.MemberFacialAnimationDataTable table)
    {
        var mixer = AnimationMixerPlayable.Create(graph, 6);   // normalizeWeights true had no effect (Unity 6: obsolete)
        var datas = table != null && table.datas != null ? table.datas.ToList() : new List<SifasStubTypes.AnimationData>();
        for (int i = 0; i < 6; i++)
        {
            string suffix = (6 + i).ToString("000");
            var d = datas.FirstOrDefault(q => q != null && q.clip != null && q.clip.name.EndsWith(suffix));
            if (d == null) continue;
            var cp = AnimationClipPlayable.Create(graph, d.clip);
            cp.SetApplyFootIK(false);
            graph.Connect(cp, 0, mixer, i);
            mixer.SetInputWeight(i, 0f);
            gazeHasClip[i] = true;
        }
        return mixer;
    }

    // Timeline-style blend weight of a clip at time t (ease/blend in and out). TimelineClip returns the serialized
    // blend/ease durations only for assets whose clipCaps include Blending (all LiveClipBase clips: get_clipCaps 0x2922F08).
    public static float Blend(TimelineClip c, double t)
    {
        if (t < c.start || t > c.end) return 0f;
        double inDur = c.blendInDuration > 0 ? c.blendInDuration : c.easeInDuration;
        double outDur = c.blendOutDuration > 0 ? c.blendOutDuration : c.easeOutDuration;
        float w = 1f;
        if (inDur > 1e-5 && t < c.start + inDur) w *= c.mixInCurve.Evaluate((float)((t - c.start) / inDur));
        if (outDur > 1e-5 && t > c.end - outDur) w *= c.mixOutCurve.Evaluate((float)(1.0 - (c.end - t) / outDur));
        return Mathf.Clamp01(w);
    }

    // Frame order in the game: the timeline mixers (eye, mouth, cheek, gaze) run inside the timeline evaluation, then the head graph
    // (GameTime, played) is evaluated by the animation system, then LiveMemberEyeContact.LateUpdate sets the gaze mixer weights,
    // which the head graph uses on the NEXT frame. Here the head graph is evaluated by hand in the same order.
    // Per-frame scratch, cleared and refilled (new ones every frame were 4 allocations per member per frame, A-20); a cleared
    // Dictionary enumerates in insertion order as a new one does, so the ProcessFrame order is unchanged.
    readonly Dictionary<int, float> eyeSums = new Dictionary<int, float>(), lipSums = new Dictionary<int, float>(), gazeSums = new Dictionary<int, float>(),
        blinkSums = new Dictionary<int, float>();
    readonly List<int> gazeKeys = new List<int>();
    SkinnedMeshRenderer browSmr; readonly int[] browIdx = { -1, -1, -1 };   // CombineFace, ArcBrow.sad (1) / ArcBrow.anger (2)
    readonly Dictionary<int, int> browClipIdx = new Dictionary<int, int>();   // arcade clip -> ArcBrow.<clip> shape (12-09)
    void LateUpdate()
    {
        if (director == null || !graph.IsValid()) return;
        // MemberEyeMixer Pre @26E97D4 / Process @26E9878 / Post @26E9B34: per-index sum of weight x clip blend
        var eyeSums = this.eyeSums; eyeSums.Clear();
        foreach (var kv in LiveMixerV2.Active(eyeClips))
        {
            var a = kv.Key.asset as MemberEyeClip; float w = kv.Value;
            if (a == null) continue;
            // MemberEyeMixer.Process 0x26E9878: splitScreenSetting replaces index/weight while split screen is enabled
            var es = a.splitScreenSetting; bool eu = es != null && es.UseSetting != 0 && SplitScreenEnabled;
            int ek = eu ? es.Index : a.index; float ew = eu ? es.Weight : a.weight;
            float cur; eyeSums.TryGetValue(ek, out cur); eyeSums[ek] = ew * w + cur;
        }
        if (arcEye != null)
        {
            ArcSums(arcEye, director.time, eyeSums, true);
            // light lids (H lines: the arcade's lid levels under 0.3) on top of the expression, on that SIFAS eye shape
            if (arc.lid.Count > 0)
            {
                blinkSums.Clear(); SegSums(arc.lid, arc.lidMax, director.time, blinkSums);
                foreach (var kv in blinkSums) { float c0; eyeSums.TryGetValue(kv.Key, out c0); eyeSums[kv.Key] = Mathf.Min(1f, c0 + Mathf.Clamp01(kv.Value)); }
                float tot = 0f; foreach (var v in eyeSums.Values) tot += v;
                if (tot > 1f) { arcKeys.Clear(); arcKeys.AddRange(eyeSums.Keys); foreach (var k in arcKeys) eyeSums[k] /= tot; }
            }
            // brow-only moods (B lines) on FaceMerge's brow shapes; they are not animated by the head graph, so they keep this value
            if (browSmr != null && browClipIdx.Count > 0)
            {
                // arcade-shaped shapes (12-09): each clip's own weight on its own shape, as the arcade's morphs add up
                blinkSums.Clear(); SegSums(arc.browClip, arc.browMax, director.time, blinkSums);
                foreach (var kv in browClipIdx)
                {
                    float bv; blinkSums.TryGetValue(kv.Key, out bv);
                    browSmr.SetBlendShapeWeight(kv.Value, Mathf.Clamp01(bv) * 100f);
                }
            }
            else if (browSmr != null)
            {
                blinkSums.Clear(); SegSums(arc.brow, arc.browMax, director.time, blinkSums);
                for (int k = 1; k <= 2; k++)
                {
                    if (browIdx[k] < 0) continue;
                    float bv; blinkSums.TryGetValue(k, out bv);
                    browSmr.SetBlendShapeWeight(browIdx[k], Mathf.Clamp(bv, 0f, arc.browCap[k]) * 100f);   // k > 1: past 100 (not clamped, ProjectSettings)
                }
            }
            // the arcade blink closes the eyes over whatever expression they have: the others give way, Eye 1 (close) takes it
            if (arc.blink.Count > 0)
            {
                blinkSums.Clear(); SegSums(arc.blink, arc.blinkMax, director.time, blinkSums);
                float b; blinkSums.TryGetValue(1, out b); b = Mathf.Clamp01(b);
                if (b > 0f)
                {
                    arcKeys.Clear(); arcKeys.AddRange(eyeSums.Keys); foreach (var k in arcKeys) eyeSums[k] *= 1f - b;
                    float c1; eyeSums.TryGetValue(1, out c1); eyeSums[1] = Mathf.Min(1f, c1 + b);
                }
            }
        }
        eyeCtl.StartProcessFrame();
        foreach (var kv in eyeSums) { if (maskMode) eyeCtl.ProcessFrameMask(kv.Key, kv.Value); else eyeCtl.ProcessFrame(kv.Key, true, kv.Value, 1f); }

        // MemberLipSyncMixer Pre @26EAD54 / Process @26EADF8 / Post @26EB070
        var lipSums = this.lipSums; lipSums.Clear();
        foreach (var kv in LiveMixerV2.Active(mouthClips))
        {
            var a = kv.Key.asset as MemberLipSyncClip; float w = kv.Value;
            if (a == null) continue;
            int key = a.index; if (key == 0) key = GetIndexFromParameterName(a.paramName);
            float cur; lipSums.TryGetValue(key, out cur); lipSums[key] = a.weight * w + cur;
        }
        if (arcMouth != null) ArcSums(arcMouth, director.time, lipSums);
        if (arc != null && arc.lip.Count > 0) SegSums(arc.lip, arc.lipMax, director.time, lipSums);   // the arcade envelope, as is
        mouthCtl.StartProcessFrame();
        foreach (var kv in lipSums) { if (maskMode) mouthCtl.ProcessFrameMask(kv.Key, kv.Value); else mouthCtl.ProcessFrame(kv.Key, false, kv.Value, 1f); }
        if (board) { float bdt = Time.deltaTime; eyeCtl.AdvanceTime(bdt); mouthCtl.AdvanceTime(bdt); graph.Evaluate(0f); return; }   // no cheek, no gaze

        // MemberCheekMixer Process @26E9214 / PostProcess @26E9344: last active clip wins; no clip -> keyword off only
        if (cheekCtl != null && cheekClips.Length > 0)
        {
            bool processed = false;
            foreach (var kv in LiveMixerV2.Active(cheekClips))
            {
                var a = kv.Key.asset as MemberCheekClip; float w = kv.Value;
                if (a == null) continue;
                processed = true;
                cheekCtl.ApplyEnable(true);
                cheekCtl.ApplyCheek(a.cheekType, a.intensity * w);
            }
            if (!processed) cheekCtl.ApplyEnable(false);
        }

        GazeMixerFrame();

        // head graph on GameTime: every clip playable advances by dt * speed, then it is evaluated
        float dt = Time.deltaTime;
        eyeCtl.AdvanceTime(dt); mouthCtl.AdvanceTime(dt);
        for (int i = 0; i < 6; i++) if (gazeHasClip[i]) FacialControl.Advance(gazeMixer.GetInput(i), dt);
        graph.Evaluate(0f);

        EyeContactLateUpdate();
    }

    // MemberGazeMixer PreProcess @26EA2DC (clear sums; StartProcessFrame -> ResetAllTimelineClipData @2998B9C), Process (per target
    // sum of weightForDirection x input weight, insertion order), PostProcess @26EA63C -> LiveMemberEyeContact.ProcessFrame @29982C0.
    void GazeMixerFrame()
    {
        for (int k = 0; k < 2; k++) { gazeSlots[k].target = 0; gazeSlots[k].rate = 0f; }   // GazePosition is kept
        if (arcEye != null) { ArcGaze(); return; }
        if (eyeRoot == null || gazeClips.Length == 0) return;
        var keys = gazeKeys; var sums = gazeSums; keys.Clear(); sums.Clear();
        foreach (var kv in LiveMixerV2.Active(gazeClips))
        {
            var a = kv.Key.asset as MemberGazeClip; if (a == null) continue;
            // MemberGazeMixer.Process: splitScreenSetting (Target 37..40 = SplitScreenCamera1..4) while split screen is enabled
            var gs = a.splitScreenSetting; bool gu = gs != null && gs.UseSetting != 0 && SplitScreenEnabled;
            int gk = gu ? gs.Target : a.target; float gw = gu ? gs.WeightForDirection : a.weightForDirection;
            float cur;
            if (!sums.TryGetValue(gk, out cur)) keys.Add(gk);
            sums[gk] = cur + gw * kv.Value;
        }
        foreach (int target in keys)
        {
            int k = gazeSlots[0].target == 0 ? 0 : gazeSlots[1].target == 0 ? 1 : -1;   // GetEmptyTimelineClipData @2998480
            if (k < 0) continue;
            gazeSlots[k].target = target; gazeSlots[k].rate = Mathf.Min(sums[target], 1f);
            if (target >= 31 && target <= 36) continue;
            Transform t;
            gazeSlots[k].pos = GazeTargets.TryGetValue(target, out t) && t != null ? t.position : eyeRoot.position + eyeRoot.forward;
        }
    }

    public int Position;
    /// SIFAS character id of the part this member plays (face file key c<id>)
    public int ArcId;
    public Transform EyeRoot { get { return eyeRoot; } }
    /// arcade mode: is this member singing at timeline time t (a vowel A..O open; not N, Smile 7, Laugh 8)
    public bool SingingAt(double t)
    {
        if (arc != null && arc.lip.Count > 0)
        {
            singSums.Clear(); SegSums(arc.lip, arc.lipMax, t, singSums);
            foreach (var kv in singSums) if (kv.Key >= 1 && kv.Key <= 5 && kv.Value > 0.05f) return true;
            return false;
        }
        return arcMouth != null && arcMouth.Any(c => t >= c.s && t <= c.e && c.idx >= 1 && c.idx <= 5);
    }
    readonly Dictionary<int, float> singSums = new Dictionary<int, float>();
    /// teary-eye windows of part id (face file T lines: the arcade's type 17 records; ArcHd plays clip 400 in them)
    public class Teary { public double s, e; public float speed; }
    public static List<Teary> ArcTeary(int id)
    {
        LoadArcFace();
        ArcFace f; return arcFace.TryGetValue(-id, out f) ? f.teary : null;
    }
    /// the arcade eye look-at data of part id (face file G / S / C lines), with its own state; null without a face file entry
    public static ArcEyeLook NewArcLook(int id)
    {
        LoadArcFace();
        ArcFace f; return arcFace.TryGetValue(-id, out f) ? new ArcEyeLook(f.look, f.sens, f.ctl, id) : null;
    }

    // Arcade eye look-at on the SIFAS head (ArcEyeLook): the head has no eye bones to turn, so the arcade angles (clamped by
    // the character's eye control data, times the sensitivity, eased at the arcade rate) drive its gaze direction clips like
    // LiveMemberEyeContact.CalcWeight (yaw / 45 deg, pitch / 30 deg). The arcade gain f3 scales the arcade eye bones and is
    // not used on SIFAS clips.
    ArcEyeLook look;
    float arcYaw, arcPitch;
    readonly Transform[] eyeArr = new Transform[1];
    void ArcGaze()
    {
        if (eyeRoot == null || look == null) return;
        float tgtYaw = 0f, tgtPitch = 0f;
        look.State(director.time);
        Vector3 p;
        eyeArr[0] = eyeRoot;
        if (look.Target(eyeArr, out p)) look.Angles(eyeRoot, p, out tgtYaw, out tgtPitch);
        float a = look.Seeked ? 1f : ArcEyeLook.Alpha(look.rate, Time.deltaTime);   // a seek: at the target at once
        arcYaw += (tgtYaw - arcYaw) * a; arcPitch += (tgtPitch - arcPitch) * a;
        // LiveMemberEyeContact.CalcWeight @29987C4 on the angles (EyeContactLateUpdate applies gazeWeight)
        float h = Mathf.Clamp(arcYaw * Mathf.Rad2Deg / 45f, -1f, 1f), pv = Mathf.Clamp(-arcPitch * Mathf.Rad2Deg / 30f, -1f, 1f);
        float s = Mathf.Abs(h) + Mathf.Abs(pv); if (s > 1f) { h /= s; pv /= s; }
        int H, V;
        if (pv >= 0f) { H = h < 0f ? GLeft : GRight; V = GUp; }
        else { H = h <= 0f ? GLeft : GRight; V = GDown; }
        gazeWeight[H] += Mathf.Abs(h);
        gazeWeight[V] += Mathf.Abs(pv);
    }

    // LiveMemberEyeContact.LateUpdate @29985B0: reset all gaze inputs, CalcWeight @29987C4 per filled slot, then
    // SetInputWeight(port, weight) for every non-zero weight (no clamp).
    void EyeContactLateUpdate()
    {
        if (eyeRoot == null) return;
        for (int i = 0; i < 6; i++) if (gazeHasClip[i]) gazeMixer.SetInputWeight(i, 0f);
        foreach (var slot in gazeSlots)
        {
            if (slot.target == 0) continue;
            switch (slot.target)
            {
                case 31: gazeWeight[GUp] += slot.rate; continue;
                case 32: gazeWeight[GDown] += slot.rate; continue;
                case 33: gazeWeight[GLeft] += slot.rate; continue;
                case 34: gazeWeight[GRight] += slot.rate; continue;
                case 35: gazeWeight[GLeftUp] += slot.rate; continue;
                case 36: gazeWeight[GRightUp] += slot.rate; continue;
            }
            // RotateEyeToTarget @2998C58: Mathf.Approximately(v.sqrMagnitude, 0) (0x2998D44 -> 0x440E158 sqrMagnitude, 0x2998D78)
            Vector3 v = slot.pos - eyeRoot.position;
            if (Mathf.Approximately(v.sqrMagnitude, 0f)) continue;
            v.Normalize();
            Vector3 l = eyeRoot.InverseTransformVector(v);
            float yaw = (Mathf.Abs(l.x) <= 0.001f && Mathf.Abs(l.z) <= 0.001f) ? 0f : Mathf.Atan2(l.x, l.z) * 57.29578f;
            float pitch = Mathf.Abs(l.y) > 0.001f ? Mathf.Atan2(l.y, new Vector2(l.x, l.z).magnitude) * 57.29578f : 0f;
            float h = Mathf.Clamp(yaw / 45f, -1f, 1f), p = Mathf.Clamp(pitch / 30f, -1f, 1f);
            float s = Mathf.Abs(h) + Mathf.Abs(p); if (s > 1f) { h /= s; p /= s; }
            int H, V;
            if (p >= 0f) { H = h < 0f ? GLeft : GRight; V = GUp; }
            else { H = h <= 0f ? GLeft : GRight; V = GDown; }
            gazeWeight[H] += Mathf.Abs(h) * slot.rate;
            gazeWeight[V] += Mathf.Abs(p) * slot.rate;
        }
        for (int i = 0; i < 6; i++)
            if (!Mathf.Approximately(gazeWeight[i], 0f)) { if (gazeHasClip[i]) gazeMixer.SetInputWeight(i, gazeWeight[i]); gazeWeight[i] = 0f; }
    }

    void OnDestroy()
    {
        Transform[] n; if (eyeRoot != null && ArcEyeLook.Nodes.TryGetValue(ArcId, out n) && n[0] == eyeRoot) ArcEyeLook.Nodes.Remove(ArcId);
        if (graph.IsValid()) graph.Destroy();
    }
}

/// The arcade eye look-at of one character (ll3.exe CharacterFacialModule ce410 / ce7f0; scene_chara records 21 / 22 started by
/// 12c3a0, ended by 12bc30; tools/arcade/batch/arc_face.py writes them as G / S / C lines). Per frame and eye: the look target
/// (type 21 mode 0 the camera, 1 another character's eyes (part 0) or right / left index finger tip (part 1 / 2), 2 one of 8
/// fixed points around the eyes) seen from the eye node gives a pitch (+ = down) and a yaw, clamped to the character's eye
/// control data (pitch [f1, f0], yaw [-f2, f2]) and multiplied by the sensitivity (type 22); the eye eases toward it with
/// cur += (tgt - cur) * rate per 60 fps frame. Rate 0.34 (flag 'e' 1.0, 'c' 0.08): a type 22 start sets it, a type 21 start
/// only when no look was on; either end sets 0.34 again (and a 22 end the sensitivity 1). No look window: target angles 0.
public class ArcEyeLook
{
    public struct Win { public double s, e; public int mode, target, sub; public float rate, sens; }
    readonly List<Win> look, sens;
    /// pitch max (down), pitch min (up), yaw max, gain; radians (data.pac facial_data.bin s_eye_control_data)
    public readonly float[] ctl;
    public readonly int id;
    public float rate = 0.34f, sensitivity = 1f;
    int li = -1, si = -1; double lastT = double.NaN;
    public ArcEyeLook(List<Win> look, List<Win> sens, float[] ctl, int id) { this.look = look; this.sens = sens; this.ctl = ctl; this.id = id; }
    /// look nodes by part id: [0] the eyes (SIFAS Eye_Root) or the first eye node, [1] the second eye node or null,
    /// [2] / [3] the right / left index finger tip. HD girls (ArcHd) in HdNodes, looked up first.
    public static readonly Dictionary<int, Transform[]> Nodes = new Dictionary<int, Transform[]>(), HdNodes = new Dictionary<int, Transform[]>();
    public static Transform[] NodesOf(Transform member, Transform eye0, Transform eye1)
    {
        // the member's own skeleton: the nearest ancestor that holds a hand (the stage holds every member's)
        Transform[] all = null;
        for (var a = member; a != null; a = a.parent)
        {
            all = a.GetComponentsInChildren<Transform>(true);
            if (all.Any(x => x.name == "RightHandIndex3" || x.name == "LeftHandIndex3")) break;
        }
        System.Func<string, Transform> tip = side => all == null ? null : all.FirstOrDefault(x => x.name == side + "HandIndex4") ?? all.FirstOrDefault(x => x.name == side + "HandIndex3");
        return new[] { eye0, eye1, tip("Right"), tip("Left") };
    }
    public static float Alpha(float rate, float dt) { return 1f - Mathf.Pow(1f - Mathf.Clamp01(rate), dt * 60f); }

    public bool Active { get { return li >= 0; } }
    /// the last State call was a seek (or the first call): the eased eye angles snap to their targets (audit 12-05 DEEP 3.5)
    public bool Seeked { get; private set; }
    public void State(double t)
    {
        Seeked = double.IsNaN(lastT) || System.Math.Abs(t - lastT) > 0.5;
        if (Seeked)
        {   // a seek either way: the state as played through to t, every window edge before t in order (a forward seek used to
            // keep the rate of the window it left; a seek back started at t from nothing)
            li = si = -1; rate = 0.34f; sensitivity = 1f;
            var edges = new List<double>();
            foreach (var w in look) { edges.Add(w.s); edges.Add(w.e); }
            foreach (var w in sens) { edges.Add(w.s); edges.Add(w.e); }
            edges.Sort();
            foreach (var b in edges) { if (b >= t) break; Step(b); }
        }
        int li0 = li, si0 = si; float r0 = rate;
        Step(t);
        if (Diag && (Seeked || li != li0 || si != si0 || rate != r0))   // TEST (-arcdiag): a seek lands on the state played through
            Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[ARCLOOK] c{0} t={1:F3}{2}: look {3}, sens {4}, rate {5:R}, sensitivity {6:R}",
                id, t, Seeked ? " seek" : "", li, si, rate, sensitivity));
        lastT = t;
    }
    static readonly bool Diag = ArcDance.Arg("-arcdiag") != null;
    void Step(double t)
    {
        int l = -1; for (int i = 0; i < look.Count && look[i].s <= t; i++) if (t < look[i].e) l = i;
        int s = -1; for (int i = 0; i < sens.Count && sens[i].s <= t; i++) if (t < sens[i].e) s = i;
        if (s != si)
        {
            if (s >= 0) { sensitivity = sens[s].sens; rate = sens[s].rate; } else { sensitivity = 1f; rate = 0.34f; }
            si = s;
        }
        if (l != li)
        {
            if (l >= 0) { if (li < 0) rate = look[l].rate; } else rate = 0.34f;
            li = l;
        }
    }

    // Mode 2: s_look_points (cf100), 8 points in the eye nodes' space (-Y forward), each transformed by both eye nodes and
    // the two averaged (ce410 mode 3: d3e60 on the nodes at +0x38 and +0x48, the two eye controllers ce7f0 turns). d3e60 with a
    // non-zero point = the node's world 4x4 (d4160 copies it from the model's matrix array) times the point (row-vector, row 3
    // = translation). The HD export converts every bone by conjugation (R' = M R M^T, t' = M t, M: (x, y, z) -> (-x, z, -y),
    // hd_export.py header), so Unity world = M (W_arc p) = W_unity (M p) = TransformPoint(u) exactly; our hips scale only scales
    // the point about the node origin (direction from the node unchanged). Traced 2026-11-29 (notes/arcade_decomp/c/face_d3e60.c,
    // face_d4160.c): hook H-face not needed for the axes.
    static readonly Vector3[] Points = { new Vector3(0, -0.1f, 1), new Vector3(1, -0.1f, 1), new Vector3(1, -0.1f, 0), new Vector3(1, -0.1f, -1),
                                         new Vector3(0, -0.1f, -1), new Vector3(-1, -0.1f, -1), new Vector3(-1, -0.1f, 0), new Vector3(-1, -0.1f, 1) };
    static Vector3 Mid(Transform[] n) { return n[1] != null ? (n[0].position + n[1].position) * 0.5f : n[0].position; }
    /// the world point the eyes look at now; false without a look window or without a direction (the own character)
    public bool Target(Transform[] eyes, out Vector3 p)
    {
        p = Vector3.zero;
        if (li < 0) return false;
        var g = look[li]; Transform tr;
        if (g.mode == 0)
        {
            if (!MemberFacial.GazeTargets.TryGetValue(21, out tr) || tr == null) return false;
            p = tr.position; return true;
        }
        if (g.mode == 1)
        {
            // the own character (a target not in the lineup falls back to her too, 12c3a0 c5cf0): no direction, eyes straight
            Transform[] n;
            if (g.target == id || !(HdNodes.TryGetValue(g.target, out n) || Nodes.TryGetValue(g.target, out n))) return false;
            if (g.sub == 1 || g.sub == 2) { tr = n[g.sub + 1]; if (tr == null) return false; p = tr.position; return true; }
            if (n[0] == null) return false;
            p = Mid(n); return true;
        }
        if (g.mode == 2)
        {
            var q = Points[Mathf.Clamp(g.sub, 0, 7)]; var u = new Vector3(-q.x, q.z, -q.y);
            int c = 0;
            foreach (var e in eyes) if (e != null) { p += e.TransformPoint(u); c++; }
            if (c == 0) return false;
            p /= c; return true;
        }
        return false;
    }
    /// target angles of the eye node (its forward = the arcade -Y, up = the arcade Z): yaw toward the node's +X, pitch + = down,
    /// clamped and times the sensitivity
    public void Angles(Transform eye, Vector3 p, out float yaw, out float pitch)
    {
        yaw = pitch = 0f;
        Vector3 v = p - eye.position; if (v.sqrMagnitude < 1e-10f) return;
        Vector3 l = eye.InverseTransformDirection(v.normalized);
        yaw = Mathf.Atan2(l.x, l.z); pitch = -Mathf.Atan2(l.y, new Vector2(l.x, l.z).magnitude);
        if (ctl != null) { pitch = Mathf.Clamp(pitch, ctl[1], ctl[0]); yaw = Mathf.Clamp(yaw, -ctl[2], ctl[2]); }
        yaw *= sensitivity; pitch *= sensitivity;
    }
}
