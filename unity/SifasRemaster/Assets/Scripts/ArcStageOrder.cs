using System.Collections.Generic;
using System.Linq;
using UnityEngine;

// Arcade stage draw order (switch -arcstage; night J 12-03, notes/arcade_coverage/night_j). The arcade draws a model's items (one
// per BML DRAW) from three lists (344790: material +0x8d -> list 2, +0x8c -> list 1, else list 0; the .mad loader 341140 sets
// +0x8c = (type == 2), +0x8d = (type == 3)). The dispatcher 2e6fb0 sorts the lists every frame (model flag 0x4000 -> 3448d0, stable
// merge sorts 344c30 / 344e10) by key = material +0x85 << 8 | node +0xfd ascending (.mad +0x1c / node table +0x20, default 128:
// arcstage.json mats[].prio, meshes[].np), then by item +0xa8, the distance from the camera to the draw node's world bounding sphere
// centre (BML NODE +0x4c, meshes[].sc): list 0 near first, lists 1 / 2 far first. Hooked on st014: the draws follow the list in that
// order (26 of 26), +0xa8 = |camera - centre| (fit residual 0.002), the per-frame lists sorted by (key, +0xa8). So the "lovelive"
// letters (Plane009, type 1, REV_SUBTRACT, z write on, 13.8 away) draw before the deck under them (14.5 away).
//
// Screen layers (night N 12-03, notes/arcade_coverage/night_n; stghook mode 15 on st104 and st101): the screen loop 3097c0 draws
// its layer lists in index order (35d560 each), each list sorted by its mode +0x38 (1: ascending pass+0x20 = sort << 40 + depth,
// 2: descending pass+0x28 = (255 - sort) << 40 + depth; 379af0). A ModelRenderer's depth is |camera - renderer+0x90| (2ee950), the
// model's sphere centre: the stage's BML MDL centre (arcstage.json "mdl"), a member's hips. The ModelRenderer submits (2eeaa0) its
// list 0 to the main layer 8, list 1 to layer 9 and list 2 to layer 10; each layer draws the lists its flags +0x34 pick (2eed30).
//   layer 4  (ascending): the spot prepass volumes (30d840)
//   layer 8  (ascending, near first): every member's list 0 (one block each, at her hips), the stage's list 0 (one block, at the
//            MDL centre) and the efx emitters of class < 2 (ArcEfx.LayerMat), all sort 128 (the stage 0x81 on stage 0x11 = st017,
//            Stage +0x318, 25f1b0)
//   layer 9  (descending, far first): the stage's list 1 (one block), every member's list 1 (her type-2 materials, one block
//            each), the class-2 efx (stage and costume effects, ArcEfx.SortCentreLocal), all sort 128 (stage: 0x81 on st017, so
//            after them); then the laser beams (sort 192, 2f7fa0 from the LaserBeam draw 2596c0) and the 2 camera flare
//            bands (sort 255; ll3::FlareMesh draw 11b4d0, key 0xff09; night O: N's "Character +0x7250" was a stale stack slot,
//            that is the CharacterAccessoryModule) -> ArcCam queue 3009 (ArcDance FlareQueue)
//   layer 10 (descending): list 2 (no stage has one) and the spot shafts (30f060)
// Hooked: st104 clock 25005 layer 8 = 9 members then the stage (stage depth 1153), layer 9 = the stage's list 1 then the 2 flare
// bands; st101 clock 52004 layer 8 = 11 members (4.3 .. 6.4) then the stage (38.3), layer 9 = the stage, 6 members far to
// near, 4 laser beams, the 2 flare bands (per frame; the batch renderers alternate between two buffers from frame to frame).
// Here, per camera before it culls:
//   layer 8 -> queues 2000 .. 2449: the blocks ascending by (sort, depth), each after one free queue for the class < 2 effects
//            that sort before it; a member takes two queues (her ArcShade type 0 / SIFAS materials and outlines, then type 1),
//            the stage one per list-0 mesh in its own (key, near first) order.
//   layer 9 -> queue 3000 (3001 for the stage on st017), Unity's back-to-front sort by the bounds centre's camera distance: the
//            stage's list-1 meshes get a centre on the camera ray at the MDL centre's distance (+ a rank step: key ascending,
//            then far first), each member's type-2 renderers one block on the camera ray through her hips, at her hips'
//            distance, inside it in her list-1 order (below); the effects already sort by their root (ArcEfx). Lasers 3002
//            (ArcStageLasers), flare bands 3009 (ArcCam), spot shafts 3010 (ArcStageSpots).
// Exports without "mdl" (before night N) keep the old fixed queues: members 2000 / 2450 / 3000, stage list 0 2001 .. 2449.
//
// A member's list 1 (Dia d409 bow, user 12-10): a character model never gets the per-frame distance sort. Model flag 0x4000
// (2e6fb0 -> 3448d0) is clear at creation (2e4680: +0x16c = 0x10000460) and the .mad loader sets it only from the record at
// mad header +0x10 (341010 -> mad +0x38; 341140: record +4 mask bit 0 -> 0x4000 = record +8 bit 0): every outfit pack has
// mask 0x6 there (692 of 692, notes/audit_1209/dia/sortcensus.txt; the stages 0x2d / 0x3d), and the other setters (25f570
// stage, 3787f0 / 456df0) are not character code. So 2e6fb0 runs only the one-time key sort 344a80 (flag 0x20): list 1 in
// key order (material prio << 8 | node prio; prio = .mad +0x1c when m8 bit 0x20, else 128; no outfit has a drawn node prio),
// ties in DRAW order (= .arch mesh order), the same every frame. Unity's own sort by each renderer's posed bounds centre
// flipped stacked layers from frame to frame: Dia d409's two sheer bow layers (topsF z write on, topsG z write off, sphere
// centres 0.5 mm apart) and the lace under them (topsC / D / E) changed colour every few frames. ArcShade gives the ranks
// (SetListRank); members without them (-arcshading 0) keep their own centres' order. Without an arcade stage draw order
// (SIFAS stages, exports without "mdl") the same block goes on the hips' ray per camera (MemberPreCull).
public class ArcStageOrder : MonoBehaviour
{
    struct Item { public Renderer r; public Transform t; public Material m; public Vector3 c; public int key, list; public float d; }
    Item[] items;
    int[] l0;   // list 0 in the current order (persistent: ties keep the previous frame's order, as the arcade's stable sort)
    int[] l1;   // list 1 in the current order (key ascending, then far first)
    const int Q0 = 2001, Q0Max = 2449, Q1 = 3000, L8 = 2000;
    Vector3 mdlLocal; bool hasMdl; int stageSort = 0x80;
    Camera lastCam; int lastFrame = -1;
    static ArcStageOrder cur;

    // members (ArcHd, after ArcShade): hips and outfit renderers
    // ord: her renderers in list-1 draw order (ranked ones by (key, mesh index), then the unranked ones); ranked[k]: ord[k] has
    // an ArcShade rank
    class Mem { public Transform hips; public Renderer[] rends; public float d; public int idx; public Renderer[] ord; public bool[] ranked; }
    // list-1 rank of an outfit renderer (ArcShade.Apply, before AddMember takes it): key << 16 | .arch mesh index
    static readonly Dictionary<Renderer, long> listRank = new Dictionary<Renderer, long>();
    public static void SetListRank(Renderer r, int key, int meshIndex) { if (r != null) listRank[r] = ((long)key << 16) | (uint)meshIndex; }
    // audit 12-03: one reused list for the renderers' materials (GetSharedMaterials), not a sharedMaterials copy per renderer per
    // camera per frame; read live, not cached at AddMember, as ArcEfx.Attach swaps outfit materials (ArcEfxSurface) after it
    static readonly List<Material> tmpMats = new List<Material>();
    static readonly List<Mem> mems = new List<Mem>();
    static readonly Dictionary<Material, int> matCls = new Dictionary<Material, int>();   // 0: list 0, 1: type 1, 2: list 1
    // layer-8 slots before each block: (sort, depth) of the block, queue
    readonly List<int> gapSort = new List<int>(); readonly List<float> gapD = new List<float>(); readonly List<int> gapQ = new List<int>();
    readonly List<Mem> blk = new List<Mem>();
    // audit 12-03: the bounds overrides (SetCentre) of the camera that set them, undone after it renders (Camera.onPostRender), so
    // Update / LateUpdate readers of Renderer.bounds (CameraModes Follow framing, ArcDance rim distance, RealShadows) see the real
    // bounds; ovLive false: undone, put back if the same camera renders again this frame (Sort returns early then)
    readonly List<Renderer> ovR = new List<Renderer>(); readonly List<Bounds> ovB = new List<Bounds>();
    Camera ovCam; bool ovLive;
    // audit 12-03: the member materials' queues before MemberQueues moved them (restored in OnDestroy)
    static readonly Dictionary<Material, int> matQ = new Dictionary<Material, int>();
    // audit 12-03: an arcade stage draw order is live (ArcDance: flare band queue 3009 inside its layer 9, else Overlay)
    public static bool Active { get { return cur != null; } }
    static readonly HashSet<System.Type> boundsChecked = new HashSet<System.Type>();   // one read-back per renderer type

    // meshes: (renderer, its own material, sphere centre in the renderer's local space, key, list) in DRAW order; mdl: the model's
    // MDL sphere (Unity space under the stage root, radius) or null; stage: the arcstage.json stage id
    public static ArcStageOrder Attach(GameObject host, List<Renderer> rs, List<Vector3> centres, List<int> keys, List<int> lists, float[] mdl, string stage)
    {
        var c = host.AddComponent<ArcStageOrder>();
        int n = rs.Count;
        c.items = new Item[n];
        var o0 = new List<int>(); var o1 = new List<int>();
        var k1 = new SortedSet<int>();
        for (int i = 0; i < n; i++)
        {
            c.items[i] = new Item { r = rs[i], t = rs[i].transform, m = rs[i].sharedMaterial, c = centres[i], key = keys[i], list = lists[i] };
            if (lists[i] == 0) o0.Add(i); else { k1.Add(keys[i]); if (lists[i] == 1) o1.Add(i); }
        }
        // the static sort after the list build (344a80): key ascending, stable on the DRAW order
        o0.Sort((a, b) => keys[a] != keys[b] ? keys[a].CompareTo(keys[b]) : a.CompareTo(b));
        o1.Sort((a, b) => keys[a] != keys[b] ? keys[a].CompareTo(keys[b]) : a.CompareTo(b));
        c.l0 = o0.ToArray(); c.l1 = o1.ToArray();
        c.hasMdl = mdl != null && mdl.Length >= 3;
        if (c.hasMdl) c.mdlLocal = new Vector3(mdl[0], mdl[1], mdl[2]);
        if (stage == "st017") c.stageSort = 0x81;
        var kr = new List<int>(k1);
        for (int i = 0; i < n; i++)
            if (lists[i] != 0)
                c.items[i].m.renderQueue = c.hasMdl && lists[i] == 1 ? (c.stageSort == 0x80 ? Q1 : Q1 + 1) : Q1 + (lists[i] - 1) * 10 + Mathf.Min(9, kr.IndexOf(keys[i]));
        cur = c;
        Debug.Log("[ARCSTAGE] draw order: " + o0.Count + " list-0 meshes sorted per camera (key, near first), " + (n - o0.Count) + " list-1/2 meshes far first; " +
            (c.hasMdl ? "screen layers by the MDL centre (" + c.mdlLocal.x.ToString("F2") + ", " + c.mdlLocal.y.ToString("F2") + ", " + c.mdlLocal.z.ToString("F2") + "), stage sort 0x" + c.stageSort.ToString("x") +
                ": layer 8 = members / stage / class<2 effects near first in queues " + L8 + "..." + Q0Max + ", layer 9 = queue " + Q1 + " by distance"
                : "no MDL sphere in this export: fixed queues (members first, stage list 0 " + Q0 + "..., list 1 " + Q1 + "+key rank)"));
        return c;
    }

    // a member's outfit (ArcHd, after ArcShade.Apply): her hips (the arcade model's sphere centre, st006 NOTES: FUN_1400d3c70 =
    // the Bip001_Hips world translation) and her renderers
    public static void AddMember(Transform hips, IEnumerable<Renderer> rends)
    {
        if (hips == null) return;
        var l = new List<Renderer>();
        foreach (var r in rends) if (r != null && !l.Contains(r)) l.Add(r);
        mems.RemoveAll(x => x.hips == null || x.hips == hips);
        // no stage order live: the class cache of destroyed materials (earlier MVs, MemberPreCull's HasCls) is dropped here
        if (cur == null) { foreach (var k in matCls.Keys.Where(k => k == null).ToList()) { matCls.Remove(k); matQ.Remove(k); } }
        // list-1 order: ranked renderers by rank (stable), then the rest in their order; the ranks are taken out of the map
        var rk = new long[l.Count]; var has = new bool[l.Count]; var ix = new int[l.Count];
        for (int i = 0; i < l.Count; i++) { ix[i] = i; long v; has[i] = listRank.TryGetValue(l[i], out v); rk[i] = v; listRank.Remove(l[i]); }
        System.Array.Sort(ix, (a, b) => has[a] != has[b] ? (has[a] ? -1 : 1) : has[a] && rk[a] != rk[b] ? rk[a].CompareTo(rk[b]) : a.CompareTo(b));
        var m = new Mem { hips = hips, rends = l.ToArray(), ord = new Renderer[l.Count], ranked = new bool[l.Count] };
        for (int k = 0; k < ix.Length; k++) { m.ord[k] = l[ix[k]]; m.ranked[k] = has[ix[k]]; }
        mems.Add(m);
        var nm = new List<string>();
        for (int k = 0; k < m.ord.Length; k++) if (m.ranked[k]) nm.Add(m.ord[k].name + " " + (rk[ix[k]] >> 16 >> 8) + "/" + (rk[ix[k]] & 0xffff));
        if (nm.Count > 0) Debug.Log("[ARCSTAGE] member list 1 of " + (m.ord[0].transform.parent != null ? m.ord[0].transform.parent.name : hips.name) + ", " + nm.Count + " type-2 renderers in draw order (prio/mesh) = " + string.Join(", ", nm.ToArray()));
        listRank.Clear();   // ranks of renderers never added (an outfit dropped after ArcShade) are not kept
        if (!preCullHooked) { preCullHooked = true; Camera.onPreCull += MemberPreCull; Camera.onPostRender += MemberPostRender; }
    }

    // queue of a layer-8 effect pass at this depth for this camera (ArcEfx.LayerMat)
    public static int Layer8Queue(Camera cam, float depth)
    {
        if (cur == null || !cur.hasMdl) return 2450;
        cur.Sort(cam);
        if (cur.gapQ.Count == 0) return 2450;
        for (int i = 0; i < cur.gapQ.Count - 1; i++)
            if (0x80 < cur.gapSort[i] || (0x80 == cur.gapSort[i] && depth < cur.gapD[i])) return cur.gapQ[i];
        return cur.gapQ[cur.gapQ.Count - 1];
    }

    void OnEnable() { Camera.onPreCull += Sort; Camera.onPostRender += AfterRender; }
    void OnDisable() { Camera.onPreCull -= Sort; Camera.onPostRender -= AfterRender; Undo(); if (cur == this) cur = null; }

    // audit 12-03: the overrides last only for the camera that set them (same cameras as onPreCull: all)
    void AfterRender(Camera cam) { if (cam != null && cam == ovCam) Undo(); }
    void Undo()
    {
        if (!ovLive) return;
        for (int i = 0; i < ovR.Count; i++) if (ovR[i] != null) ovR[i].ResetBounds();
        ovLive = false;
    }

    // audit 12-03: the stage leaves (or the MV ends): the member materials get their queues back, the static caches are emptied
    // (matCls is keyed by this MV's materials; a later Cls of a moved queue would misread its class), dead members dropped
    void OnDestroy()
    {
        Undo(); ovR.Clear(); ovB.Clear();
        foreach (var kv in matQ) if (kv.Key != null) kv.Key.renderQueue = kv.Value;
        matQ.Clear(); matCls.Clear();
        mems.RemoveAll(x => x.hips == null);
        if (cur == this) cur = null;
    }

    void Sort(Camera cam)
    {
        if (cam == null || items == null) return;
        // a camera that draws nothing (PostFX's PostPresent: culling mask 0) needs no order: its re-sort and bounds reset every
        // frame were wasted (user 12-09 audit, frame.md item 8); the stage camera's own sort and overrides are untouched
        if (cam.cullingMask == 0) return;
        if (cam == lastCam && Time.frameCount == lastFrame)
        {
            // audit 12-03: the same camera again this frame after its render undid the overrides: put them back
            if (!ovLive && ovCam == cam && ovR.Count > 0) { for (int i = 0; i < ovR.Count; i++) if (ovR[i] != null) ovR[i].bounds = ovB[i]; ovLive = true; }
            return;
        }
        lastCam = cam; lastFrame = Time.frameCount;
        Undo(); ovR.Clear(); ovB.Clear(); ovCam = cam;   // audit 12-03: this camera's overrides start empty
        var cp = cam.transform.position;
        for (int k = 0; k < l0.Length; k++)
        {
            int i = l0[k];
            items[i].d = items[i].t != null ? (cp - items[i].t.TransformPoint(items[i].c)).sqrMagnitude : float.MaxValue;
        }
        // stable insertion sort of the previous order by (key, distance): the order changes little from frame to frame
        for (int k = 1; k < l0.Length; k++)
        {
            int v = l0[k], j = k - 1;
            while (j >= 0 && Later(l0[j], v)) { l0[j + 1] = l0[j]; j--; }
            l0[j + 1] = v;
        }
        if (!hasMdl)
        {
            for (int k = 0; k < l0.Length; k++) SetQ(items[l0[k]].m, Mathf.Min(Q0Max, Q0 + k));
            return;
        }
        Layers(cam, cp);
    }

    void Layers(Camera cam, Vector3 cp)
    {
        var cs = transform.TransformPoint(mdlLocal);
        float ds = Vector3.Distance(cp, cs);
        // ---- layer 8: blocks ascending by (sort, depth), stable (the stage first, then the members in load order)
        mems.RemoveAll(x => x.hips == null);
        blk.Clear();
        for (int i = 0; i < mems.Count; i++) { mems[i].d = Vector3.Distance(cp, mems[i].hips.position); mems[i].idx = i; blk.Add(mems[i]); }
        blk.Sort((a, b) => a.d != b.d ? a.d.CompareTo(b.d) : a.idx.CompareTo(b.idx));
        gapSort.Clear(); gapD.Clear(); gapQ.Clear();
        int q = L8, bi = 0;
        bool stageDone = false;
        while (bi < blk.Count || !stageDone)
        {
            // the stage block goes before member bi when its key is lower (sort, then depth; ties: the stage first)
            bool stageNow = !stageDone && (bi >= blk.Count || stageSort < 0x80 || (stageSort == 0x80 && ds <= blk[bi].d));
            if (stageNow)
            {
                Gap(stageSort, ds, q++);
                for (int k = 0; k < l0.Length; k++) SetQ(items[l0[k]].m, Mathf.Min(Q0Max, q + k));
                q = Mathf.Min(Q0Max, q + l0.Length);
                stageDone = true;
            }
            else
            {
                var m = blk[bi++];
                Gap(0x80, m.d, q++);
                MemberQueues(m, Mathf.Min(Q0Max, q), Mathf.Min(Q0Max, q + 1));
                q += 2;
            }
        }
        Gap(0x100, float.MaxValue, Mathf.Min(Q0Max, q));
        // ---- layer 9: the stage's list 1 as one block at the MDL centre's distance, far first inside it
        if (l1.Length > 0)
        {
            for (int k = 0; k < l1.Length; k++)
            {
                int i = l1[k];
                items[i].d = items[i].t != null ? (cp - items[i].t.TransformPoint(items[i].c)).sqrMagnitude : 0f;
            }
            for (int k = 1; k < l1.Length; k++)
            {
                int v = l1[k], j = k - 1;
                while (j >= 0 && Later1(l1[j], v)) { l1[j + 1] = l1[j]; j--; }
                l1[j + 1] = v;
            }
            var dir = ds > 1e-6f ? (cs - cp) / ds : cam.transform.forward;
            float eps = Mathf.Max(1e-4f, ds * 4e-6f);
            for (int k = 0; k < l1.Length; k++)
            {
                var r = items[l1[k]].r; if (r == null) continue;
                SetCentre(r, cp + dir * (ds + eps * (l1.Length - k)), true);
            }
        }
        // each member's type-2 renderers as one block at her hips' distance, in her list-1 order
        if (setMember == null) setMember = (r, p) => SetCentre(r, p, false);
        foreach (var m in mems) PlaceList1(m, cam, cp, setMember);
    }
    System.Action<Renderer, Vector3> setMember;   // one delegate, not one per camera per frame

    // a member's type-2 renderers at her hips' distance m.d: the ranked ones on the camera ray through her hips, far first in
    // her list-1 order (first drawn = farthest, steps of eps); unranked ones as before (their own centre's offset, scaled down)
    static void PlaceList1(Mem m, Camera cam, Vector3 cp, System.Action<Renderer, Vector3> set)
    {
        if (m.ord == null) return;
        var hd = m.hips.position - cp;
        var hdir = m.d > 1e-6f ? hd / m.d : cam.transform.forward;
        float eps = Mathf.Max(1e-4f, m.d * 4e-6f);
        int n = m.ord.Length;
        for (int k = 0; k < n; k++)
        {
            var r = m.ord[k];
            if (r == null || !HasCls(r, 2)) continue;
            r.ResetBounds();
            if (m.ranked[k]) { set(r, cp + hdir * (m.d + eps * (n - k))); continue; }
            var c0 = r.bounds.center; float own = Vector3.Distance(cp, c0);
            var dir = own > 1e-6f ? (c0 - cp) / own : cam.transform.forward;
            set(r, cp + dir * (m.d + (own - m.d) * 1e-3f));
        }
    }

    // ---- no arcade stage draw order (SIFAS stages; a stage export without "mdl"): the members' list-1 blocks alone, per camera,
    // undone after it renders (as Sort / AfterRender)
    static bool preCullHooked;
    static readonly List<Renderer> mR = new List<Renderer>(); static readonly List<Bounds> mB = new List<Bounds>();
    static Camera mCam; static int mFrame = -1; static bool mLive;
    static void MemberPreCull(Camera cam)
    {
        if (cam == null || cam.cullingMask == 0) return;
        if (cur != null && cur.hasMdl && cur.isActiveAndEnabled) { MemberUndo(); return; }   // Layers places them
        mems.RemoveAll(x => x.hips == null);
        if (mems.Count == 0) { MemberUndo(); return; }
        if (cam == mCam && Time.frameCount == mFrame)
        {
            if (!mLive && mR.Count > 0) { for (int i = 0; i < mR.Count; i++) if (mR[i] != null) mR[i].bounds = mB[i]; mLive = true; }
            return;
        }
        MemberUndo(); mR.Clear(); mB.Clear(); mCam = cam; mFrame = Time.frameCount;
        var cp = cam.transform.position;
        foreach (var m in mems)
        {
            m.d = Vector3.Distance(cp, m.hips.position);
            PlaceList1(m, cam, cp, MemberSet);
        }
    }
    static readonly System.Action<Renderer, Vector3> MemberSet = (r, p) =>
    {
        // as SetCentre for members: the box grown to still hold the renderer's own bounds (culling unchanged)
        var b = r.bounds;
        var nb = new Bounds(p, b.size + Vector3.one * (2f * Vector3.Distance(p, b.center)));
        r.bounds = nb; mR.Add(r); mB.Add(nb); mLive = true;
    };
    static void MemberPostRender(Camera cam) { if (cam != null && cam == mCam) MemberUndo(); }
    static void MemberUndo()
    {
        if (!mLive) return;
        for (int i = 0; i < mR.Count; i++) if (mR[i] != null) mR[i].ResetBounds();
        mLive = false;
    }

    void Gap(int sort, float d, int q) { gapSort.Add(sort); gapD.Add(d); gapQ.Add(Mathf.Min(Q0Max, q)); }

    static void SetQ(Material m, int q) { if (m != null && m.renderQueue != q) m.renderQueue = q; }

    static int Cls(Material m)
    {
        int c;
        if (!matCls.TryGetValue(m, out c)) { c = m.renderQueue >= 2500 ? 2 : m.renderQueue == 2450 ? 1 : 0; matCls[m] = c; matQ[m] = m.renderQueue; }
        return c;
    }

    static bool HasCls(Renderer r, int cls)
    {
        r.GetSharedMaterials(tmpMats);   // audit 12-03: no allocation
        foreach (var m in tmpMats) if (m != null && Cls(m) == cls) return true;
        return false;
    }

    static void MemberQueues(Mem m, int q0, int q1)
    {
        foreach (var r in m.rends)
        {
            if (r == null) continue;
            r.GetSharedMaterials(tmpMats);   // audit 12-03: the reused list, no sharedMaterials copy per call
            foreach (var mt in tmpMats)
            {
                if (mt == null) continue;
                int c = Cls(mt);
                if (c == 0) SetQ(mt, q0); else if (c == 1) SetQ(mt, q1);
            }
        }
    }

    // the bounds centre Unity's transparent sort measures (stage meshes: never culled, as the arcade draws its list whole;
    // members: the box grown to still hold the renderer's own bounds)
    void SetCentre(Renderer r, Vector3 p, bool stage)
    {
        var b = r.bounds;
        var nb = stage ? new Bounds(p, Vector3.one * 200000f) : new Bounds(p, b.size + Vector3.one * (2f * Vector3.Distance(p, b.center)));
        r.bounds = nb;
        ovR.Add(r); ovB.Add(nb); ovLive = true;   // audit 12-03: undone after this camera renders (AfterRender)
        if (boundsChecked.Add(r.GetType()))
        {
            if ((r.bounds.center - p).sqrMagnitude > 1e-6f) Debug.LogError("[ARCSTAGE] draw order: the bounds override did not take on " + r.GetType().Name + " " + r.name);
            else Debug.Log("[ARCSTAGE] draw order: bounds override on " + r.GetType().Name + " " + r.name + " ok");
        }
    }

    bool Later(int a, int b) { var x = items[a]; var y = items[b]; return x.key != y.key ? x.key > y.key : x.d > y.d; }
    bool Later1(int a, int b) { var x = items[a]; var y = items[b]; return x.key != y.key ? x.key > y.key : x.d < y.d; }
}
