using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

// SIFAS hair against the arcade outfit's hair colliders (round 3 hair item, physwork/round3/hair.md).
// The arcade gives its hair the collider slots 0..30 of the character's collider table (f5c40: one slot per record id; the
// base pack's collision_data_cNN_*_hair_00 fills them and an outfit's own collision file may refill a slot, e.g. c6_d004's
// neck_L / neck_R / face / back2 for its fur collar; slot 31 is the ground, outfit cloth uses 32+). coll.json lists those
// records (where base and outfit share an id the outfit's record is used: f4480 loads the outfit pack first and f5ce0's second
// pass skips filled slots; ArcSwing itself loads both). The candidates are those built here
// (hoops / UpperArm, ellipsoids, the one-sided meshes Front2 / Back / Back2 / Shoulders / Flat3), except the base pack's
// shapes carried by the arcade Head bone (head / face / ear / brow / neck sized to the arcade head the SIFAS head replaces;
// SIFAS keeps its own colliders on its head). Head-carried shapes the outfit's own collision file writes stay: they are the
// outfit's (c6_d004's neck_L / neck_R are its fur collar). SwingSim maps each SIFAS strand to an arcade hair unit (HairGroups) and
// links each bone to its arcade bone's mask, on top of its SIFAS colliders ("keep both"). This file: the registry, the strand groups, the collider frames for an outfit whose cloth is rigid (ArcSwing then
// only keeps its colliders up to date) and the point tests with the SIFAS bone's radius added (the arcade particle is a
// point, a SIFAS hair bone a sphere of SwingBone.radius).
public partial class ArcSwing
{
    // 12-08 (overnight/agents_1208/hair.md items 1, 2, 5): the efd10 contact model on the arcade hair step (SwingSim), GenHit meshes among
    // the hair candidates, the unit scale on the step's force and kick.
    bool hairNeed;   // some SIFAS hair links this component's colliders: frame them each frame even while the cloth is rigid
    internal double HairTime { get { return director != null ? director.time : -1.0; } }   // -swingarclog (test aid)
    internal string HairName(int i) { return colls[i].name + "#" + colls[i].id + ":" + colls[i].cls; }

    // the ArcSwing of the member whose SIFAS model is (or holds) `model`
    internal static ArcSwing HairFor(Transform model)
    {
        foreach (var a in live)
        {
            if (a == null || a.bodyRoot == null) continue;
            var slot = a.bodyRoot.parent;
            if (a.bodyRoot.IsChildOf(model) || (slot != null && model.IsChildOf(slot))) return a;
        }
        return null;
    }

    // Strand groups (hair.md, "Map by strand group"): the arcade's hair units of this character from hairlinks.json (the base
    // pack's link masks, eb880 merged per bone; hairlinks_export.py), an outfit unit of the same name in coll.json links
    // replacing it (f5670 second pass skips the base unit; type 0xff Dummy: the group has no particles). Per unit its chains
    // (bones present in the arcade skeleton, a chain root = a bone whose parent is not in the unit), per bone its place along
    // the chain (path length from the chain root / the chain's length) and the hair collider candidates its mask names.
    internal string hairDir;   // the outfit folder (set in Attach)
    internal class HairSeg { public Transform t; public float frac; public int[] colls; public string ids; }
    internal class HairChain { public Transform root; public List<HairSeg> segs = new List<HairSeg>(); }
    internal class HairGroup { public string unit; public bool dummy, replaced, any; public List<HairChain> chains = new List<HairChain>(); }
    static Dictionary<string, object> hairLinks; static string hairLinksFile;
    internal Transform HairHead() { return HairBone("Bip001_Head"); }
    // the outfit skeleton by name for the hair (Build's byName): NodeBone's map is set by LoadColl only, so an outfit without a
    // coll.json had no arcade head here and its SIFAS hair silently kept the game's step under ArcHairStep
    Dictionary<string, Transform> hairNames;
    Transform HairBone(string n) { Transform t; return hairNames != null && hairNames.TryGetValue(n, out t) ? t : null; }

    // 12-08 (overnight/agents_1208/hair.md item 4): a branched unit (a tree under one root, e.g. Kotori d051's ponytail
    // c03_hairP_02: trunk DM_00, branches DM_01 / DM_02 / DM_03) was one chain of all its bones sorted by path length, so a
    // SIFAS strand took its bones' values from different branches (HairC1 <- DM_00_02, HairC2 <- DM_03_06, HairC3 <- DM_01_10_end)
    // and the arcade tip of the longest branch for the match. The arcade steps each branch as its own particle line under the
    // shared trunk; each root-to-tip path is now a chain of its own (the trunk in every path), and the strand takes the path
    // that matches it. Unbranched units are unchanged. -archairbranch 0 (test): one chain per root, as before.
    internal static readonly bool HairBranchPaths = ArcDance.Arg("-archairbranch") != "0";
    static List<HairChain> BranchPaths(List<HairChain> chains)
    {
        var res = new List<HairChain>();
        foreach (var c in chains)
        {
            var inSet = new HashSet<Transform>(c.segs.Select(s => s.t));
            var leaves = c.segs.Where(s => !c.segs.Any(o => o.t != s.t && o.t.parent == s.t)).ToList();
            if (leaves.Count <= 1) { res.Add(c); continue; }
            var byT = c.segs.ToDictionary(s => s.t);
            foreach (var lf in leaves)
            {
                var path = new List<HairSeg>();
                for (var t = lf.t; t != null && inSet.Contains(t); t = t.parent) { var s = byT[t]; path.Add(new HairSeg { t = s.t, frac = s.frac, colls = s.colls, ids = s.ids }); }
                path.Reverse(); res.Add(new HairChain { root = c.root, segs = path });
            }
        }
        return res;
    }
    internal List<HairGroup> HairGroups(List<int> cand, out string note)
    {
        var groups = new List<HairGroup>(); note = null;
        string f = Path.Combine(Path.GetDirectoryName(hairDir ?? "") ?? "", "hairlinks.json");
        if (hairLinksFile != f)
        {
            hairLinksFile = f; hairLinks = null;
            try { if (File.Exists(f)) hairLinks = MiniJson.Parse(File.ReadAllText(f)) as Dictionary<string, object>; }
            catch (System.Exception e) { Debug.LogWarning("[SWINGARC] " + f + ": " + e.Message); }
        }
        if (hairLinks == null) { note = "no " + f; return groups; }
        // the character: the key whose unit bones the arcade skeleton holds most of
        Dictionary<string, object> units = null; int bestN = 0; string key = null;
        foreach (var kv in hairLinks)
        {
            var us = kv.Value as Dictionary<string, object>; if (us == null) continue; int n = 0;
            foreach (var u in us.Values) foreach (var b in ((Dictionary<string, object>)((Dictionary<string, object>)u)["bones"]).Keys) if (HairBone(b) != null) n++;
            if (n > bestN) { bestN = n; units = us; key = kv.Key; }
        }
        if (units == null) { note = "no arcade hair bones in the skeleton"; return groups; }
        var outfitLinks = new Dictionary<string, Dictionary<string, object>>();
        if (collData != null && collData.ContainsKey("links"))
            foreach (var o in (List<object>)collData["links"]) { var d = (Dictionary<string, object>)o; outfitLinks[(string)d["unit"]] = d; }
        var byId = new Dictionary<int, List<int>>();
        foreach (int i in cand) { List<int> l; if (!byId.TryGetValue(colls[i].id, out l)) byId[colls[i].id] = l = new List<int>(); l.Add(i); }
        var IC = System.Globalization.CultureInfo.InvariantCulture;
        foreach (var kv in units.OrderBy(x => x.Key, System.StringComparer.Ordinal))
        {
            var g = new HairGroup { unit = kv.Key };
            var masks = new Dictionary<string, List<int>>();
            Dictionary<string, object> ol;
            if (outfitLinks.TryGetValue(kv.Key, out ol))
            {
                g.replaced = true;
                if ((System.Convert.ToInt64(ol["type"], IC) & 0xffffff) == 0xff)
                {   // the base unit's bones still mark where the group is; no particle tests anything
                    g.dummy = true;
                    foreach (var b in ((Dictionary<string, object>)((Dictionary<string, object>)kv.Value)["bones"]).Keys) masks[b] = new List<int>();
                }
                else foreach (var b in (Dictionary<string, object>)ol["merged_masks"])
                    masks[b.Key] = ((Dictionary<string, object>)b.Value).Keys.Select(x => int.Parse(x, IC)).ToList();
            }
            else foreach (var b in (Dictionary<string, object>)((Dictionary<string, object>)kv.Value)["bones"])
                masks[b.Key] = ((List<object>)b.Value).Select(x => System.Convert.ToInt32(x, IC)).ToList();
            var set = new Dictionary<Transform, List<int>>();
            foreach (var m in masks) { var t = HairBone(m.Key); if (t != null) set[t] = m.Value; }
            // chain root, path length from it
            var rootOf = new Dictionary<Transform, Transform>(); var cum = new Dictionary<Transform, float>();
            System.Func<Transform, float> Cum = null;
            Cum = t =>
            {
                float v; if (cum.TryGetValue(t, out v)) return v;
                if (t.parent == null || !set.ContainsKey(t.parent)) { rootOf[t] = t; return cum[t] = 0f; }
                v = Cum(t.parent) + Vector3.Distance(t.parent.position, t.position); rootOf[t] = rootOf[t.parent]; return cum[t] = v;
            };
            foreach (var t in set.Keys) Cum(t);
            var chains = new Dictionary<Transform, HairChain>();
            foreach (var t in set.Keys.OrderBy(x => cum[x]))
            {
                HairChain c; var r = rootOf[t]; if (!chains.TryGetValue(r, out c)) { chains[r] = c = new HairChain { root = r }; g.chains.Add(c); }
                var ci = new List<int>(); foreach (int id in set[t]) { List<int> l; if (byId.TryGetValue(id, out l)) ci.AddRange(l); }
                c.segs.Add(new HairSeg { t = t, frac = cum[t], colls = ci.ToArray(), ids = string.Join(" ", set[t].Select(x => x.ToString(IC)).ToArray()) });
                if (ci.Count > 0) g.any = true;
            }
            if (HairBranchPaths) g.chains = BranchPaths(g.chains);
            foreach (var c in g.chains) { float L = c.segs.Max(s => s.frac); foreach (var s in c.segs) s.frac = L > 1e-6f ? s.frac / L : 0f; }
            if (g.chains.Count > 0 || g.dummy) groups.Add(g);
        }
        note = key + ", " + groups.Count + " groups";
        return groups;
    }

    // the hair collider candidates (indices into colls) and their names; marks the class-set meshes used (Back2 / Shoulders
    // are framed only when used)
    internal List<int> HairUse(out List<string> names)
    {
        var l = new List<int>(); names = new List<string>();
        var head = NodeBone("Bip001_Head");
        // f4480 reads the outfit pack (+0x118) first and the base hair pack (+0xb8) second; in the second pass f5ce0 skips a
        // record whose slot is already filled (param_3 == 1) and f5670 a unit whose name is loaded: the outfit's record of an id
        // (Dummy included: c101_d127 empties its hair slots) wins over the base pack's (hair.md, duplicate ids)
        var ownIds = new HashSet<int>();
        // no coll.json (a missing or unreadable file): no outfit records (HairGroups checks the same; the
        // null dereference here threw every frame and stopped the member's SIFAS swing bones, audit 2026-11-28 #12)
        if (collData != null && collData.ContainsKey("colliders"))
        foreach (var o in (List<object>)collData["colliders"])
        {
            var d = (Dictionary<string, object>)o;
            if (d.ContainsKey("id") && d.ContainsKey("source") && !System.Convert.ToString(d["source"]).StartsWith("base:"))
                ownIds.Add(System.Convert.ToInt32(d["id"], System.Globalization.CultureInfo.InvariantCulture));
        }
        for (int i = 0; i < colls.Count; i++)
        {
            var c = colls[i];
            if (c.id < 0 || c.id >= 31) continue;
            if (!c.own && ownIds.Contains(c.id)) continue;   // the outfit's record of this id wins
            // meshes: Front2 / Back / Back2 / Shoulders (11), Flat3 / Flat3S (12) and, since 12-08, the GenHit units (10: the type 7
            // unit's grid over cloth particles, e.g. c16_back_ex_hit, c7_d011 cape_mant_hit; 9 outfits' hair units list one). Before,
            // a GenHit a hair unit listed was left out, so the SIFAS hair went through it (agents_1208/hair.md item 2)
            bool mesh = (c.kind == 10 || c.kind == 11 || c.kind == 12) && c.gt != null && c.gw != null;
            if (!(c.kind == 1 && !c.inside) && c.kind != 2 && !mesh) continue;
            if (!mesh && !c.own && c.bone != null && head != null && c.bone.IsChildOf(head)) continue;   // the base pack's shape of the arcade head: the SIFAS head replaces it
            c.used = true; l.Add(i); names.Add(c.name + "#" + c.id + ":" + c.cls);
        }
        hairNeed = l.Count > 0;
        return l;
    }

    // Begin with the cloth rigid (off): this frame's collider frames as CollPass0 builds them, without the cloth GenHit meshes
    void HairFrame()
    {
        if (!hairNeed || colls.Count == 0) return;
        PortBTrackers();
        // audit 12-03: on a running cloth (FrameSteps' call: a frame with no step or a last sub-step, any clock but exactly
        // 60 fps) the ManualHit colliders keep their slot build of the last step, as CollPass0 holds them; before, this framed
        // them from the animated bones (night I's pre-fix pose) on such frames. Off (rigid cloth, Begin's call): no hold.
        hitHold = mhits.Count > 0 && init && !off;
        CollFrame();
        hitHold = false;
        foreach (var c in colls) { if (PortBFrame(c)) continue; if (c.kind == 11) TorsoFrame(c); else if (c.kind == 12) GenFrame(c, false); }
        // a GenHit mesh the hair uses, on a rigid cloth (no cloth step frames it): on its bones as animated (d99b0 on the
        // animated pose, as CollPass0 after a reset). On a running cloth CollPass0 frames it every tick from the particles;
        // framing it again here would move its centroid record (+0x54, the cloth's own carry), so it is left to the cloth.
        if (off) foreach (var c in colls) if (c.kind == 10 && c.used) GenFrame(c, false);
    }

    // the SIFAS hair point p with radius r against collider i: out of it (plus r) along the shape's own normal; true when moved
    internal bool HairHit(int i, ref Vector3 p, float r) { int tri; Vector3 loc; return HairHit(i, ref p, r, out tri, out loc); }
    // tri / loc: a mesh hit's triangle and the moved point in that triangle's frame (d9bc0: the carry's contact record, da2f0's
    // projected point at height r); -1 for the other shapes
    bool HairHit(int i, ref Vector3 p, float r, out int tri, out Vector3 loc)
    {
        var c = colls[i]; tri = -1; loc = Vector3.zero;
        switch (c.kind)
        {
            case 1:   // hoop / UpperArm: tapered elliptic capsule in its frame (X the axis), r taken into the frame by its X scale
            {
                float s = ((Vector3)c.W.GetColumn(0)).magnitude; if (s < 1e-7f) return false;
                float rl = r / s;
                Vector3 q = c.Wi.MultiplyPoint3x4(p); float xc = Mathf.Clamp(q.x, c.xmin, c.xmax), R = Mathf.Max(0f, c.a + xc * c.tanc) + rl;
                bool mid = q.x > c.xmin && q.x < c.xmax;
                Vector3 ctr = new Vector3(mid ? q.x : xc, 0f, 0f), d = q - ctr; float m = d.magnitude;
                if (m >= R || m < 1e-7f) return false;
                p = c.W.MultiplyPoint3x4(ctr + d / m * R); return true;
            }
            case 2:   // ellipsoid (W = bone * offset * Scale(radii)): the radii grown by r in the bone's scale
            {
                // DEEP audit 3.6: a zero radius (with r = 0) gave 0 / 0 below. No exported ellipsoid has one (3700 of 3700 in the
                // installed outfits and song-hd folders, overnight/hair_1208/tools/q4.py), and its W would be singular anyway: no hit
                if (Mathf.Abs(c.radii.x) < 1e-7f || Mathf.Abs(c.radii.y) < 1e-7f || Mathf.Abs(c.radii.z) < 1e-7f) return false;
                float s = ((Vector3)c.W.GetColumn(0)).magnitude / Mathf.Max(1e-7f, Mathf.Abs(c.radii.x)); if (s < 1e-7f) return false;
                float rl = r / s;
                Vector3 q = c.Wi.MultiplyPoint3x4(p);
                Vector3 g = new Vector3(c.radii.x / (c.radii.x + rl), c.radii.y / (c.radii.y + rl), c.radii.z / (c.radii.z + rl));   // unit ball of the grown radii
                Vector3 u = Vector3.Scale(q, g); float m = u.magnitude;
                if (m >= 1f || m < 1e-7f) return false;
                u /= m; p = c.W.MultiplyPoint3x4(new Vector3(u.x / g.x, u.y / g.y, u.z / g.z)); return true;
            }
            default:   // one-sided mesh (decode_A_torso.md 4, da2f0 face case): the triangle whose prism holds p, nearest along
            {          // its normal; p behind its plane moved by r goes onto that plane plus r. Edges are not used. The arcade's
                       // per-test move limit (|move|^2 <= 0.0025) bounds the move.
                if (c.gt == null || c.gw == null || !GBox(p, c.gmn, c.gmx, r)) return false;
                float best = float.MaxValue; int cand = -1; Vector3 L = Vector3.zero;
                for (int k = 0; k < c.gt.Length; k++)
                {
                    var T = c.gt[k];
                    if (!T.valid || !GBox(p, T.mn, T.mx, r)) continue;
                    Vector3 l = GLocal(T, p); if (GRegion(T, l.x, l.y) >= 0) continue;
                    if (Mathf.Abs(l.z) < best) { best = Mathf.Abs(l.z); cand = k; L = l; }
                }
                if (cand < 0 || L.z >= r) return false;
                float mv = r - L.z; if (mv * mv > 0.0025000002f) return false;
                tri = cand; loc = new Vector3(L.x, L.y, r);
                p = GWorld(c.gt[cand], loc); return true;
            }
        }
    }

    // ---- efd10 contact model on the SIFAS hair (Hair physics = Arcade; agents_1208/hair.md item 1) ----
    // The arcade particle's contact record (+0x1ac..: collider, priority, triangle, point in the triangle frame, carry weight
    // +0x1a8) and its exclusion / hit bits (+0x1d4 / +0x1a0), as ArcSwing.Joint keeps them (cColl / cPrio / cTri / cLoc / cW /
    // cEx / cHit). c: index into colls (-1: none). cen: the triangle's centroid when the contact was recorded (the carry's
    // centroid motion +0x54 is taken against it: the SIFAS hair steps on its own clock, not on this component's step count).
    internal class HairContact { public int c = -1, tri = -1, prio = -128; public Vector3 loc, cen; public float w = -1f; public ulong ex, hit; }
    // f6e40 over the point's linked colliders in id order (ids: the mapped arcade bone's eb880 mask, ArcLink), with
    // CollPass's contact record and exclusion (da8b0 / d66b0 / e1250): a collider of the mesh family or Sphere2 / Hip that
    // hits while the recorded priority is higher sets its exclusion bit and does not move the point; while its bit is set it
    // never moves it (it still reports the hit). only: efd10's second pass tests the colliders that hit in the first.
    internal bool HairPass(int[] ids, HairContact k, ref Vector3 p, float r, ulong only)
    {
        bool any = false;
        foreach (int i in ids)
        {
            var c = colls[i]; ulong bit = c.id >= 0 && c.id < 64 ? 1ul << c.id : 0ul; if (bit != 0ul && (only & bit) == 0ul) continue;
            int tri; Vector3 loc;
            if (bit != 0ul && HasExcl(c))
            {
                Vector3 q = p;
                if (!HairHit(i, ref q, r, out tri, out loc)) continue;
                any = true; k.hit |= bit;
                if ((k.ex & bit) != 0ul) continue;
                if (c.prio < k.prio) { k.ex |= bit; continue; }
                p = q;
            }
            else
            {
                if (!HairHit(i, ref p, r, out tri, out loc)) continue;
                any = true; k.hit |= bit;
            }
            if (k.c < 0 || c.prio > k.prio || i == k.c) { k.c = i; k.prio = c.prio; k.tri = tri; k.loc = loc; }
        }
        return any;
    }
    // efd10's end: +0x1a8 = min(P+0x2c + the collider's +0x54, 1) for a mesh contact (+0x54 = 0 for the mesh ctors), else -1
    // (Hoop / Sphere2 contacts: -2 + P+0x2c, never >= 0 with P+0x2c <= 1)
    internal void HairContactEnd(HairContact k, float p2c)
    {
        var c = k.c >= 0 ? colls[k.c] : null;
        k.w = c != null && c.kind >= 10 && c.kind <= 12 && k.tri >= 0 && c.gt != null && k.tri < c.gt.Length ? Mathf.Min(p2c, 1f) : -1f;
        if (k.w >= 0f) k.cen = c.gt[k.tri].c;
    }
    // f0320 top, the carry (db2f0, spec_b B) of a particle whose last step ended in a mesh contact: w >= 1: the contact point in
    // the triangle's frame now; 0 < w < 1: blended with pos + the centroid motion; w <= 0: pos + the motion. n: the triangle's
    // normal now (the caller replaces the velocity by (d - n (d.n)) P+0x30 + n (d.n) P+0x34)
    internal bool HairCarry(HairContact k, Vector3 cur, out Vector3 pc, out Vector3 n)
    {
        pc = cur; n = Vector3.zero;
        if (k.w < 0f || k.c < 0) return false;
        var c = colls[k.c]; if (c.gt == null || k.tri < 0 || k.tri >= c.gt.Length) return false;
        var T = c.gt[k.tri]; Vector3 lw = GWorld(T, k.loc), mv = T.c - k.cen;
        pc = k.w >= 1f ? lw : k.w > 0f ? (cur + mv) * (1f - k.w) + lw * k.w : cur + mv;
        n = T.n; return true;
    }
    // the arcade units' world scale (ArcSwing.Step's uScale: the outfit space root's scale): the force
    // P+0x10 and the kick P+0x18 are arcade metres per step (DEEP audit 3.6: SwingSim.ArcHair took them unscaled)
    internal float HairUScale { get { return spaceRoot != null ? spaceRoot.lossyScale.y : 1f; } }

    // ---- SwingSim.ArcHairStep (Settings Hair physics = Arcade, -hairstiff arc; round3/archead/arcade_hair.md section 8): the
    // arcade hair step on the SIFAS hair of a member in an arcade outfit. These hand SwingSim the outfit's per-bone values and
    // the arcade frames; the step itself is SwingSim.ArcHair (ArcStepOne's terms on a SIFAS strand).
    Dictionary<string, Unit> hairUnits;     // every phys.json unit by name (an outfit unit replaces the base pack's: f5670)
    internal float[] HairP(string unit, string bone)
    {
        Unit u; float[] P;
        return hairUnits != null && hairUnits.TryGetValue(unit, out u) && u.bones != null && u.bones.TryGetValue(bone, out P) && P.Length >= 22 ? P : null;
    }
    internal int HairLevel(string unit) { Unit u; return hairUnits != null && hairUnits.TryGetValue(unit, out u) ? ClothLimitLevel(u, dressId) : -1; }
    internal Transform BodyRoot { get { return bodyRoot; } }
    // every arcade bone's world position and rotation at Build: the bind pose, before the first Evaluate (ArcHd.AttachOutfits),
    // the pose the arcade's own particles take their load values from (ebdd0 +0x2ac, ec9d0 +0x158, as Build's j.agn / bindDirN)
    readonly Dictionary<Transform, KeyValuePair<Vector3, Quaternion>> bindW = new Dictionary<Transform, KeyValuePair<Vector3, Quaternion>>();
    internal bool HairBind(Transform t, out Vector3 p, out Quaternion q)
    {
        var v = default(KeyValuePair<Vector3, Quaternion>); bool ok = t != null && bindW.TryGetValue(t, out v);
        p = ok ? v.Key : Vector3.zero; q = ok ? v.Value : Quaternion.identity; return ok;
    }
    internal static int HairGi(Transform n) { return n != null ? System.Array.IndexOf(GainNodes, n.name) : -1; }
    internal static float HairBound(int axis, float deg) { return Bound(axis, deg); }
    internal static Vector3 HairToArc(Vector3 v) { return ToArc(v); }
    internal static Vector3 HairFromArc(Vector3 a) { return FromArc(a); }
    internal static bool HairMaskOk(float[] P, bool pinned) { return MaskOk(P, pinned); }
    internal static Matrix4x4 HairNodeM(Transform n) { return n.localToWorldMatrix * Mc; }   // the node's arcade frame (eead0: origin, X axis)
    static readonly RM[] hairF = new RM[7];
    // eec00 for frame afr on node n (tracker gi): ArcForce with the ea780 frames built now (no per-step cache: SwingSim steps
    // on its own clock)
    internal static Vector3 HairForce(int afr, Transform n, int gi, Vector3 bindDirN, Quaternion nrotB, float afo)
    {
        if (afr == 0) return Vector3.down * afo;
        if (afr == 1) return n.rotation * Quaternion.Inverse(nrotB) * bindDirN * afo;
        RM M; float X, Y, Z; TrkBuild(gi < 0 ? 0 : gi, n, hairF, 0, out M, out X, out Y, out Z);
        return Mx(hairF[Mathf.Clamp(afr, 2, 8) - 2].V(Mx(bindDirN))) * afo;
    }
    // ea630's heading of node n (GainW2: local Z of the arcade frame, atan2(x, z))
    internal static float HairYaw(Transform n) { Vector3 z = (n.localToWorldMatrix * Mc).MultiplyVector(Vector3.forward); return Mathf.Atan2(z.x, z.z); }
}
