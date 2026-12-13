using System.Collections.Generic;
using System.Linq;
using LLAS.Components.Members;
using UnityEngine;
using UnityEngine.Playables;

// Hair / skirt / breast / belt physics, ported from the game's SwingBone.UpdateSwingBone (see re/SPEC_swing_gaze.md §1).
// The game steps once per rendered frame with no delta time (parameters are tuned per step), so we run fixed-rate
// steps in Update: one per frame by default (as the game), -swinghz N for a fixed rate, from the previous frame's final pose.
[DefaultExecutionOrder(-500)]   // game script order (globalgamemanagers MonoScript m_ExecutionOrder)
public class SwingSim : MonoBehaviour
{
    public static float Hz = 0f;   // 0 = one step per frame like the game; -swinghz N forces a fixed rate
    // CUSTOM (not in the game): stiffnessForce scale for hair bones (name contains "Hair"); 1 = the game. Settings "Hair physics" or -hairstiff f.
    public static float HairStiff = 1f;
    // CUSTOM: arcade hair physics (Settings "Hair physics" = Arcade, -hairstiff arc; physwork/round3/archead/arcade_hair.md section 8).
    // Only on a member in an arcade outfit: each SIFAS hair strand that ArcLink maps to an arcade hair unit (the strand groups)
    // runs the arcade's own step (ArcSwing.ArcStepOne's terms: f0730 / f0320 / eeab0 / eead0 / eec00 / ef240 / ef860 / ef710)
    // with the mapped arcade bone's per-bone values, in place of the game's Verlet spring and rotation limits (ArcHair below).
    // Members in SIFAS outfits, and strands with no arcade values (Dummy unit, no mapping), keep the game's physics.
    public static bool ArcHairStep;
    // CUSTOM softness (round3/hair_soft.md; -swingsoft <sigma 0..1>, settings popup Hair & skirt softness): SIFAS hair and skirt bones
    // (name contains "Hair" or "Skirt") run the game's step as if their own response were f = 1 - sigma / 2 times as fast. The
    // step is Verlet at 60 Hz with no delta time, so slowing a bone's dynamics by f in time is: per-step accelerations
    // (stiffnessForce, externalForce) x f^2, the per-step velocity loss (dragForce) x f. The rest shape (tan = external /
    // stiffness) is unchanged; a head motion then swings the bone further and longer. The rotation limits widen x 1 / f
    // Colliders are not touched. sigma 0 = the game's step, bit for bit (the soft branch is not taken).
    public static float Soft { get; private set; }
    static bool softOn; static float softK = 1f, softD = 1f, softL = 1f;
    public static void SetSoft(float sigma)
    {
        Soft = float.IsNaN(sigma) ? 0f : Mathf.Clamp01(sigma);
        softOn = Soft > 0f;
        float f = 1f - 0.5f * Soft;
        softK = f * f; softD = f;
        softL = 1f / f;
    }
    // MvSettings.SwingSoftLevel 0..1 (Game, Softer; its UI row is placed with the Style setting) = sigma 0, 2/3 (f = 1, 0.67).
    // Soft (1/3) and Softest (1) were dropped (user 2026-11-28); -swingsoft still takes any sigma.
    public static readonly float[] SoftLevels = { 0f, 2f / 3f };
    public PlayableDirector director;

    class State { public SwingBone b; public bool hair; public Transform tr, parent; public Quaternion bindLocal; public Vector3 initEuler; public float len; public Vector3 cur, prev; public int skirt; public bool adjusted; public Quaternion rotPrev, rotCur;
        public List<SwingCollider> extra;   // ArcExtra: upper-arm / thigh colliders this hair bone lacks and starts clear of
        public Panel panel;                  // ArcExtra: the skin vertices this skirt bone carries (SkirtClear)
        public List<SwingCollider> legs;    // ArcExtra: the thigh capsules (<Side>Leg) a skirt bone collides with, also tested against its panel
        public Vector3 snapPos; public Quaternion snapParentRot;   // job buffer @0x1C (position) / @0xC (cacheParent.rotation)
        public Transform anchor;     // the strand anchor (parent of the strand's first sim bone; InitBody)
        public State up;             // the parent sim bone
        public HairArc ah;           // ArcHairStep: this bone's tip runs the arcade step
        public string devKey;        // -swingdevlog: "<strand root> -> <arcade unit> d<depth>"
        public Vector3 off;          // the tip in this bone's frame at link (ArcHair's bind offset, -swingdevlog's animated tip)
        public bool skip;
        public Vector3 childBind; public bool lenSet;   // LenDraw: the child's bind local position, and whether this bone moved it
        public bool soft;      // Soft: a hair or skirt bone (the softness option scales its parameters)
        public int[] arc; }   // ArcHairColl: the arcade outfit's hair colliders this hair bone tests in place of the SIFAS body colliders   // SkipHidden: nothing visible hangs on this bone (ArcHd hid its renderer)

    // Skirt-safe switches (LiveCoreMemberManager.skirtSafeMode / SwingBoneManager.SkirtsafeDisable), set per MV by MvPlayer.
    // SkirtSafeMode: LiveMvVO..ctor 0x25EB2D0 SafeSwingBone = LiveVisibleDefinitionMaster.Get(live)?.SafeSwingBone ?? false
    // (m_live_visible_definition.safe_swing_bone) -> LiveDirectorBase.<InitializeAsync>d__34 -> SetSkirtSafeMode 0x2F69260.
    // skirtsafeDisable: Live3DDM.<>c__DisplayClass4_0.<GetMvLiveMember3DAssetVOs>b__1 0x2629608 (and GetLiveMember3DAssetVOs
    // 0x26265A0) = SuitCustom3dMaster.Get(suit)?.SkirtsafeDisable ?? false (m_suit_custom3d.skirtsafe_disable) -> LiveMemberInfo
    // -> LiveCoreMemberSwingBone.Initialize -> SwingBoneManager.SkirtsafeDisable. Both decompiled in notes/physfix/gamedec.
    public static bool SkirtSafeMode;
    public bool skirtsafeDisable;
    public int requestSkirtSafeCount;                 // RequestAllSafeCorrect sets 2: only SkillCutinDirector.OnSkillCutinWipeIn / Out (0x20FCAA0 / 0x20FCC8C), no cut-ins in an MV
    // the masterdata rows that are set (SIFAS ended service, the tables are final): m_live_visible_definition safe_swing_bone
    // 1 for 12007, 12008, 12056 (0 for 11013, 12034, NULL elsewhere); m_suit_custom3d skirtsafe_disable 1 for 402022003 only
    static readonly int[] SafeSwingLives = { 12007, 12008, 12056 }, SkirtsafeDisableSuits = { 402022003 };
    public static bool SafeSwingBone(int liveId) { return System.Array.IndexOf(SafeSwingLives, liveId) >= 0; }
    public static bool SkirtsafeDisableSuit(int suitId) { return System.Array.IndexOf(SkirtsafeDisableSuits, suitId) >= 0; }
    bool startupForce = true;                         // ResolveColliderPenetrating: AllSafeCorrect(true) once after setup
    Transform kneeL, kneeR;
    readonly List<State> states = new List<State>();
    readonly Dictionary<SwingBone, State> byBone = new Dictionary<SwingBone, State>();
    float acc; double lastTime = -1; int seenSeek = MvPlayer.SeekCount;
    List<SwingCollider> mgrColliders;   // SwingBoneManager.colliders, enum order (Hips, LUpLeg, ... RHand)

    // memberId: SIFAS member id (not used since the per-character medians went; the arcade values come from the outfit, ArcLink)
    public void Init(SwingBoneManager mgr, bool lod, int memberId = 0)
    {
        mgrColliders = mgr.colliders ?? new List<SwingCollider>();
        var list = new List<SwingBone>();
        if (mgr.bones != null) list.AddRange(mgr.bones);
        if (lod && mgr.lodBones != null) list.AddRange(mgr.lodBones);
        if (SoftLog) LogParams(list);
        foreach (var b in list)
        {
            if (b == null || b.child == null || byBone.ContainsKey(b)) continue;
            var s = new State { b = b, hair = b.name.IndexOf("Hair", System.StringComparison.Ordinal) >= 0, tr = b.transform, parent = b.transform.parent, skirt = SkirtData(b.name), bindLocal = b.transform.localRotation };
            s.soft = s.hair || b.name.IndexOf("Skirt", System.StringComparison.Ordinal) >= 0;
            s.initEuler = s.bindLocal.eulerAngles;   // job limit base: Quaternion.get_eulerAngles 0x40EBB80 of SwingBoneData.BaseLocalRotation@0xC
            s.cur = s.prev = b.child.position;
            s.rotPrev = s.rotCur = s.bindLocal;
            s.len = Vector3.Distance(s.tr.position, b.child.position);
            s.childBind = b.child.localPosition;
            states.Add(s); byBone[b] = s;
        }
        var byTr = states.ToDictionary(x => x.tr);
        foreach (var s in states)
        {
            var a = s.parent; State up;
            while (a != null && byTr.TryGetValue(a, out up)) a = up.parent;
            s.anchor = a;
            byTr.TryGetValue(s.parent ?? s.tr, out s.up); if (s.up == s) s.up = null;
        }
        // ArcExtra candidates. The game gives each hair strand only the colliders SIFAS's own choreography needs; the arcade
        // dances raise the arms past strands with no upper-arm collider (hair through the upper arm 2x SIFAS's own rate, over
        // 3 MVs x 9 members) and bend long hair onto the thighs. The game's capsules: <Side>ForeArm = forearm..upper arm,
        // <Side>Leg = knee..hip. Added only where the bone and its tip are clear of the capsule at load, so a strand that
        // rests against it keeps the game's look.
        var cand = mgrColliders.Where(c => c != null && c.sibling != null &&
            (c.name == "LeftForeArm" || c.name == "RightForeArm" || c.name == "LeftLeg" || c.name == "RightLeg")).ToList();
        foreach (var s in states)
        {
            string n = s.b.name;
            if (n.IndexOf("Hair", System.StringComparison.Ordinal) < 0 && n.IndexOf("HeadParts", System.StringComparison.Ordinal) < 0) continue;
            for (int k = 0; k < mgrColliders.Count && k < 32; k++)
            {
                var c = mgrColliders[k];
                if (c == null || !cand.Contains(c) || ((s.b.colliderBits >> k) & 1u) != 0) continue;
                Vector3 C = Point(c), D = Point(c.sibling);
                float clear = s.b.radius + Mathf.Max(c.radius, c.sibling.radius) + 0.01f;
                if (SegDist(s.tr.position, C, D) <= clear || SegDist(s.cur, C, D) <= clear) continue;
                (s.extra ?? (s.extra = new List<SwingCollider>())).Add(c);
            }
        }
        // ArcExtra skirt panels. The game tests a skirt bone's capsule against its sibling's tip only (the hem). Kneeling and
        // high-knee arcade moves push the thigh through the middle of the panel while the hem stays outside (91370 kneel at
        // 8 s: 5.4 cm deep, hem clear; physlab/tools/skirtleg.py). Bones that already collide with a <Side>Leg capsule also
        // test their panel against it (SkirtClear).
        foreach (var s in states)
        {
            if (s.b.name.IndexOf("Skirt", System.StringComparison.Ordinal) < 0 || s.b.sibling == null || !byBone.ContainsKey(s.b.sibling)) continue;
            for (int k = 0; k < mgrColliders.Count && k < 32; k++)
            {
                var c = mgrColliders[k];
                if (c == null || c.sibling == null || ((s.b.colliderBits >> k) & 1u) == 0 || (c.name != "LeftLeg" && c.name != "RightLeg")) continue;
                (s.legs ?? (s.legs = new List<SwingCollider>())).Add(c);
            }
        }
        // SwingBoneManager.SetupKneeInfo 0x2C9DC0C: last active transform whose name contains LeftUpLeg / RightUpLeg
        foreach (var t in mgr.GetComponentsInChildren<Transform>())
        {
            if (t.name.IndexOf("LeftUpLeg", System.StringComparison.Ordinal) >= 0) kneeL = t;
            if (t.name.IndexOf("RightUpLeg", System.StringComparison.Ordinal) >= 0) kneeR = t;
        }
        InitBody(transform);
        // the dress cloth no skirt bone can move, kept out of the thighs on arcade dances (SkirtDrape; idle while ArcExtra is off)
        gameObject.AddComponent<SkirtDrape>().Init(mgrColliders);
        // the 12-08 rework (KneeClear: the cloth inside a raised thigh tented out past the knee; TEST, off unless -kneeclear 1)
        gameObject.AddComponent<KneeClear>();
    }

    // -swingsoftlog (test aid): the SwingBone parameters of this member's hair / skirt / other bones, as loaded
    static readonly bool SoftLog = ArcDance.Arg("-swingsoftlog") != null;
    void LogParams(List<SwingBone> list)
    {
        var IC = System.Globalization.CultureInfo.InvariantCulture;
        System.Func<IEnumerable<float>, string> R = v => { var a = v.OrderBy(x => x).ToArray(); return a.Length == 0 ? "-" : string.Format(IC, "{0:G3}/{1:G3}/{2:G3}", a[0], a[a.Length / 2], a[a.Length - 1]); };
        foreach (var grp in new[] { "Hair", "Skirt", "other" })
        {
            var g = list.Where(b => b != null && b.child != null && (grp == "other" ? b.name.IndexOf("Hair", System.StringComparison.Ordinal) < 0 && b.name.IndexOf("Skirt", System.StringComparison.Ordinal) < 0
                : b.name.IndexOf(grp, System.StringComparison.Ordinal) >= 0)).Distinct().ToList();
            if (g.Count == 0) continue;
            Debug.Log(string.Format(IC, "[SWINGSOFT] {0} {1}: {2} bones (min/median/max) stiff {3} drag {4} ext {5} len {6} lowLim x {7} y {8} z {9} highLim x {10} y {11} z {12} radius {13}",
                name, grp, g.Count, R(g.Select(b => b.stiffnessForce)), R(g.Select(b => b.dragForce)), R(g.Select(b => b.externalForce.magnitude)),
                R(g.Select(b => Vector3.Distance(b.transform.position, b.child.position))),
                R(g.Select(b => b.lowRotationLimit.x)), R(g.Select(b => b.lowRotationLimit.y)), R(g.Select(b => b.lowRotationLimit.z)),
                R(g.Select(b => b.highRotationLimit.x)), R(g.Select(b => b.highRotationLimit.y)), R(g.Select(b => b.highRotationLimit.z)), R(g.Select(b => b.radius))));
            if (grp == "Hair")
                Debug.Log("[SWINGSOFT] " + name + " hair bones:" + string.Join("", g.Select(b => string.Format(IC, " {0}(k{1:G3} d{2:G3} L{3:F3} lo{4} hi{5}{6})", b.name, b.stiffnessForce, b.dragForce,
                    Vector3.Distance(b.transform.position, b.child.position), (Vector3Int.RoundToInt(b.lowRotationLimit)), Vector3Int.RoundToInt(b.highRotationLimit), b.sibling != null ? " sib" : "")).ToArray()));
        }
    }

    // SwingBone.SetupSkirtInfo 0x2C97368: bits 1 = left knee, 2 = right knee, 4 = front
    static int SkirtData(string n)
    {
        const System.StringComparison O = System.StringComparison.Ordinal;
        int i = n.IndexOf("Skirt", O);
        if (i < 0 || n.IndexOf("2_Dyna", O) >= 0) return 0;
        if (i == 0) return n.StartsWith("SkirtA1_Dyna", O) ? 7 : n.StartsWith("SkirtE1_Dyna", O) ? 3 : 0;
        if (n.StartsWith("LeftSkirt", O))
            return n.StartsWith("LeftSkirtB1_Dyna", O) || n.StartsWith("LeftSkirtC1_Dyna", O) || n.StartsWith("LeftSkirtD1_Dyna", O) ? 1 : 0;
        if (n.StartsWith("RightSkirt", O))
            return n.StartsWith("RightSkirtB1_Dyna", O) || n.StartsWith("RightSkirtC1_Dyna", O) || n.StartsWith("RightSkirtD1_Dyna", O) ? 2 : 0;
        return 0;
    }

    // LiveCoreMemberManager.LateUpdate 0x2F6A9A4 (+ the ResolveColliderPenetrating coroutine's one forced pass)
    void SkirtSafeLateUpdate()
    {
        // The forced pass is the game's setup-time fix (ResolveColliderPenetrating, once per live, on the SIFAS choreography's first
        // pose, where it moves little). It writes each moved skirt bone's child position, which then stays for the whole song.
        // On an arcade dance the first pose can be the arcade's kneel (91380 Awaken the power: Chika, Dia, Yoshiko, Hanamaru,
        // Mari kneel from 0 to ~22 s): the pass flipped skirts over the raised knee (the lining up, Chika / Hanamaru), and the
        // long coat panels of 401072010 / 401082009 stood out as a flat block until she stood (keeping the pass's rotations
        // without the child offset did the same; skipping only corrections past the bone's rotation limits did not catch them).
        // On an arcade dance the bones take the arcade's own song-start rule instead (ArcSwing.Settle, f6c60): steps on the
        // frozen first pose until they rest (Settle below); with neither, a first pose with a raised leg threw Ruby's skirt up
        // for 0.3 s. A seek reset on an arcade dance runs neither (the arcade settles at the song start only, as ArcSwing does);
        // on a SIFAS dance it runs the pass as before. -skirtstartsafe 1 / 0 (A/B): the forced pass always / nothing at setup.
        if (startupForce)
        {
            startupForce = false;
            // The start pass sets the bones on this frame's pose, so no step may reach back to an earlier one: the body snapshot
            // from before it is dropped (as a seek reset does). At 144 fps the first Update ran before the dance's first
            // Evaluate (the pre-dance line-up, heads up to 2 m from the dance spots), its snapshot stayed the "last pose", and the
            // next frame's tick (w = 0.05 of a 333 ms first-frame hitch) stepped the hair on a body 5 % of the way from the
            // line-up: every member's hair whipped 15-33 cm (Dia's to the front) for ~1 s.
            bodyHave = false;
            if (StartSafe == 1 || (StartSafe < 0 && !ArcExtra)) AllSafeCorrect(true);
            else if (StartSafe < 0) Settle();
            if (StartLogN > 0) Debug.Log("[SWINGSTART] " + name + " f=" + Time.frameCount + " start pass: " + (StartSafe == 1 || (StartSafe < 0 && !ArcExtra) ? "AllSafeCorrect" : StartSafe < 0 ? "Settle" : "none"));
        }
        int n = requestSkirtSafeCount;
        if (!SkirtSafeMode) { if (n < 1) return; AllSafeCorrect(true); }
        else { AllSafeCorrect(n > 0); if (n < 1) return; }
        requestSkirtSafeCount--;
    }

    // The arcade's song-start settle (ArcSwing.Settle, ll3.exe f6c60) for these bones on an arcade dance: up to 300 steps on the
    // frozen first pose, stopped after 15 steps in a row whose largest squared tip move is below 1e-6 m^2; then shown at the
    // settled pose. Bones on the arcade hair step (s.ah) are left to it (ArcHair resets at the start).
    void Settle()
    {
        int stable = 0, it;
        for (it = 1; it <= 300; it++)
        {
            Snapshot();
            float mx = 0f;
            foreach (var s in states) if (!s.skip && s.ah == null) { Step(s); float m = (s.cur - s.prev).sqrMagnitude; if (m > mx) mx = m; }
            if (mx < 1e-6f) { if (++stable >= 15) break; } else stable = 0;
        }
        foreach (var s in states) if (!s.skip && s.ah == null) { s.rotPrev = s.rotCur; s.tr.localRotation = s.rotCur; }
        if (ArcDance.Arg("-skirtclearlog") != null) Debug.Log("[SKIRTSETTLE] " + name + " settled in " + Mathf.Min(it, 300) + " steps");
    }

    // LiveCoreMemberManager.AllSafeCorrect 0x2F6AA14 + UpdateSwingBonePosition 0x2F6AD8C (one manager)
    void AllSafeCorrect(bool force)
    {
        if ((!skirtsafeDisable || force) && kneeL != null && kneeR != null)
        {
            Vector3 kl = kneeL.right, kr = kneeR.right;
            foreach (var s in states) if (!s.skip && SafeCorrect(s, kl, kr, force))
            {
                s.adjusted = true;
                if (ArcDance.Arg("-skirtclearlog") != null) Debug.Log("[SKIRTSAFE] " + name + " " + s.tr.name + (force ? " forced" : "") + " at " + (director != null ? director.time.ToString("F2") : "-"));
            }
        }
        foreach (var s in states)
            if (!s.skip && (force || s.adjusted)) { s.cur = s.prev = s.b.child.position; s.adjusted = false; }
    }

    // SwingBone.SafeCorrect 0x2C97624
    bool SafeCorrect(State s, Vector3 kneeLRight, Vector3 kneeRRight, bool force)
    {
        var b = s.b;
        if (s.skirt == 0 || b.skirtSafeEnable == 0 || s.parent == null) return false;
        Vector3 f = s.parent.forward;
        float r = 1f;
        if ((s.skirt & 1) != 0) r = Mathf.Min(1f, Vector3.Dot(f, kneeLRight));
        if ((s.skirt & 2) != 0) r = Mathf.Min(r, Vector3.Dot(f, kneeRRight));
        float ratio = 1f - Mathf.InverseLerp(b.skirtLimitDotMin, b.skirtLimitDotMax, r);   // skirtRotRatio
        Matrix4x4 m = s.parent.localToWorldMatrix * Matrix4x4.Rotate(Quaternion.Euler(0f, b.skirtRotDegMax * ratio, 0f));
        Vector3 p = m.inverse.MultiplyPoint(b.child.position);
        // 0x2C97978-0x2C979A0: force ? @0x104 : (skirtData & 4) ? @0xFC : @0x100, times skirtRotRatio@0x10C. The ctor defaults
        // 0.2 / 0.02 / 0.04 (SwingBone..ctor 0x2C99B90) live in Stubs/LLAS.Components.Members.Defaults.cs; assets may override.
        float lim = (force ? b.kneeSpaceOffsetForce : (s.skirt & 4) != 0 ? b.kneeSpaceOffsetFront : b.kneeSpaceOffsetOther) * ratio;
        if (!(p.z < lim)) return false;
        var v = new Vector3(-s.len, p.y, lim);
        v.Normalize();
        v *= s.len;
        Vector3 w = m.MultiplyPoint(v);
        Quaternion rot = s.tr.rotation;
        s.tr.rotation = Quaternion.FromToRotation(rot * b.boneAxis, w - s.tr.position) * rot;
        b.child.position = w;   // game behaviour: the job writes rotations only, so this child offset persists
        return true;
    }

    public int Count { get { return states.Count; } }
    public int ExtraCount { get { return states.Sum(s => s.extra != null ? s.extra.Count : 0); } }

    void ResetTips()
    {
        foreach (var s in states) if (s.lenSet) { s.b.child.localPosition = s.childBind; s.lenSet = false; }   // LenDraw: back to the bind length
        foreach (var s in states) { s.tr.localRotation = s.bindLocal; s.cur = s.prev = s.b.child.position; s.rotPrev = s.rotCur = s.bindLocal; }
        foreach (var s in states) if (s.ah != null) s.ah.Reset(s.b.child.rotation);   // every bone at its bind first: the child's frame is then the bind one
        nodeW.Clear();
    }

    // Game timing (live path): LiveCoreMemberManager.Update 0x2F6A708 -> IsSwingBoneUpdate 0x2F6A740 -> UpdateMultiThread 0x2F6A7B8
    // completes last frame's jobs, ApplyTransform 0x2F6AFB0 reads the bones as they are now (the previous frame's final pose), then
    // schedules SwingBoneGroupJob (Execute 0x1EE933C) + ApplySwingBoneResultJob (TransformAccess
    // set_rotation, world rotation), which land before this frame's animation. So the step runs in Update, not after animation.
    // The skirt-safe pass is LiveCoreMemberManager.LateUpdate (order -500) and stays in LateUpdate.
    bool steppedThisFrame;
    void LateUpdate()
    {
        if (!ArcSwing.PerfOnStat) { LateUpdate0(); return; }
        long t0 = ArcSwing.PerfT(); LateUpdate0(); ArcSwing.PerfSwing(this, ArcSwing.PerfT() - t0);   // -arcperf (test aid): the time per frame
    }
    void LateUpdate0()
    {
        if (states.Count == 0 || !steppedThisFrame) return;
        steppedThisFrame = false;
        SkirtSafeLateUpdate();
        if (ArcExtra) foreach (var s in states) if (s.legs != null && !s.skip) SkirtClear(s);
        if (StartLogN > 0 && startLogged < StartLogN) StartLog("late");
    }

    void Update()
    {
        if (!ArcSwing.PerfOnStat) { Update0(); return; }
        long t0 = ArcSwing.PerfT(); Update0(); ArcSwing.PerfSwing(this, ArcSwing.PerfT() - t0);   // -arcperf (test aid)
    }
    // Arcade hair colliders (physwork/round3/hair.md): a member wearing an arcade outfit. Her SIFAS hair bones test
    // the outfit's hair colliders (the arcade's collider slots 0..30: ArcSwingHair.cs) as well as their own SIFAS body colliders ("keep both")
    // (sized for the SIFAS costume, and absent on many strands the SIFAS costume never reached: the hair sank into fur
    // collars, puffed shoulders and high backs). Every SIFAS collider and the ArcExtra arm / leg capsules stay (the user's "keep both";
    // the arcade masks alone left strands worse than flag-off). HairUse leaves out the base pack's head-carried shapes (the SIFAS head
    // replaces that head). Strand groups (hair.md "Map by strand group"): each SIFAS strand (a hair bone whose parent bone is not a
    // hair bone, with the hair bones below it) takes the arcade hair unit (ArcSwing.HairGroups) with the chain nearest to it:
    // the least root distance plus tip distance, each measured from its own head (SIFAS Head, arcade Bip001_Head) in world space at link time. Each of its
    // bones then tests the colliders of that chain's arcade bone nearest in place along the chain (path length to the bone's tip
    // / the strand's length vs the arcade bone's path length / its chain's length). A strand whose unit names no collider here
    // (a Dummy unit, or masks without candidates) keeps its SIFAS colliders. Linking waits one frame after the outfit is found,
    // so that the class-set meshes it marks used have their frames.
    ArcSwing arcSw; int arcStage; List<int> arcCand; List<string> arcNames;
    void ArcLink()
    {
        if (arcStage == 0)
        {
            arcSw = ArcSwing.HairFor(transform);
            if (arcSw == null)
            {   // the outfits attach before the first Evaluate (ArcHd.AttachOutfits): none by the time the song plays is none at all
                if (director != null && director.state == PlayState.Playing) arcStage = 3;
                return;
            }
            arcCand = arcSw.HairUse(out arcNames); arcStage = arcCand.Count > 0 || ArcHairStep || DevLogOn ? 1 : 3;
            if (arcStage == 3) Debug.Log("[SWINGARC] " + name + ": arcade outfit without hair colliders, SIFAS colliders kept");
            return;
        }
        arcStage = 2;
        var IC = System.Globalization.CultureInfo.InvariantCulture;
        string note; var groups = arcSw.HairGroups(arcCand, out note); arcNote = note;
        Transform sh;
        if (headT == null) headT = transform.GetComponentsInChildren<Transform>(true).FirstOrDefault(x => x.name == "Head") ?? transform;
        sh = headT; var ah = arcSw.HairHead();
        if (groups.Count == 0 || ah == null)
        {
            Debug.Log("[SWINGARC] " + name + ": no arcade hair groups (" + (note ?? "no arcade head") + "), SIFAS colliders kept");
            return;
        }
        // strands: path length from the strand's root pivot to each bone's tip
        var cum = new Dictionary<State, float>(); var rootS = new Dictionary<State, State>();
        System.Func<State, float> Cum = null;
        Cum = st =>
        {
            float v; if (cum.TryGetValue(st, out v)) return v;
            if (st.up == null || !st.up.hair) { rootS[st] = st; return cum[st] = st.len; }
            v = Cum(st.up) + st.len; rootS[st] = rootS[st.up]; return cum[st] = v;
        };
        foreach (var s in states) if (s.hair) Cum(s);
        var sb = new System.Text.StringBuilder(); int linked = 0, kept = 0;
        foreach (var r in states.Where(x => x.hair && rootS[x] == x))
        {
            var mine = states.Where(x => x.hair && rootS[x] == r).ToList();
            float L = mine.Max(x => cum[x]);
            var tipS = mine.First(x => cum[x] == L);
            Vector3 P = r.tr.position - sh.position, T = tipS.tr.position + tipS.tr.TransformDirection(tipS.b.boneAxis).normalized * tipS.len - sh.position;
            ArcSwing.HairGroup bg = null; ArcSwing.HairChain bc = null; float bd = float.MaxValue;
            foreach (var g in groups) foreach (var c in g.chains)
            {   // root distance + tip distance: where the strand starts and where it hangs
                float d = Vector3.Distance(P, c.root.position - ah.position) + Vector3.Distance(T, c.segs[c.segs.Count - 1].t.position - ah.position);
                if (d < bd) { bd = d; bg = g; bc = c; }
            }
            sb.Append("\n  " + r.b.name + " -> " + (bg == null ? "-" : bg.unit + (bg.dummy ? " (Dummy)" : bg.replaced ? " (outfit unit)" : "") + " chain " + bc.root.name)
                + string.Format(IC, " d={0:F1}cm", bd * 100f) + (bc != null ? ", bones " + mine.Count + " particles " + bc.segs.Count(x => x.frac > 0f) : ""));
            var pick = new Dictionary<State, ArcSwing.HairSeg>();
            if (bc != null) foreach (var s in mine) { float f = L > 1e-6f ? cum[s] / L : 0f; pick[s] = bc.segs.OrderBy(x => Mathf.Abs(x.frac - f)).First(); }
            foreach (var s in mine)
            {
                s.off = Quaternion.Inverse(s.tr.rotation) * (s.b.child.position - s.tr.position);
                int dp = 0; for (var x = s; x != null && rootS.ContainsKey(x) && rootS[x] == r; x = x.up) dp++;
                s.devKey = r.b.name + " -> " + (bg == null ? "-" : bg.unit) + " d" + dp;
            }
            if (ArcHairStep) ArcHairInit(mine, bg, bc, cum, L, r, sb);
            if (bg == null || !bg.any || pick.Values.All(x => x.colls.Length == 0))
            {   // the group, or the arcade bones this strand takes, name no collider built here (only head shapes, which the SIFAS head replaces)
                foreach (var s in mine) s.arc = null; kept += mine.Count;
                sb.Append(bg != null && bg.any ? ": its arcade bones name no collider here, SIFAS colliders kept" : ": no arcade colliders, SIFAS colliders kept");
                continue;
            }
            // rest clearance, per strand: a collider is linked to none of the strand's bones when any bone tip of the strand, in its
            // animated pose at link time, lies inside it (plus that bone's radius). The arcade placed these shapes around its own hair;
            // a SIFAS point resting inside one is pushed out every frame, and the strand's bones move as one chain (sibling
            // capsules), so the push reaches the whole strand (Kotori's stand-off, Nico's HairC2 against c09_harm_r2: hair.md)
            var held = new HashSet<int>();
            foreach (var s in mine)
            {
                Vector3 tp = s.tr.position + s.tr.TransformDirection(s.b.boneAxis).normalized * s.len;
                foreach (var seg2 in bc.segs) foreach (int i in seg2.colls) { if (held.Contains(i)) continue; var p = tp; if (arcSw.HairHit(i, ref p, s.b.radius)) held.Add(i); }
            }
            foreach (var s in mine)
            {
                float f = L > 1e-6f ? cum[s] / L : 0f;
                var seg = pick[s];
                var use = new List<int>(); var rest = new List<string>();
                foreach (int i in seg.colls) { if (held.Contains(i)) rest.Add(arcSw.HairName(i)); else use.Add(i); }
                s.arc = use.ToArray(); linked++;
                sb.Append(string.Format(IC, "\n     {0} f={1:F2} -> {2} f={3:F2} ids [{4}]: {5}{6}", s.b.name, f, seg.t.name, seg.frac, seg.ids,
                    string.Join(" ", use.Select(i => arcSw.HairName(i)).ToArray()), rest.Count > 0 ? "; a strand tip rests inside, not linked: " + string.Join(" ", rest.ToArray()) : ""));
            }
        }
        foreach (var s in states) if (s.ah != null) s.ah.coll = s.b.colliderBits != 0u || (s.arc != null && s.arc.Length > 0) || (ArcExtra && s.extra != null && s.extra.Count > 0);   // efbf0's "has colliders", with the links above
        Debug.Log("[SWINGARC] " + name + ": " + note + "; " + linked + " hair bones on arcade colliders, " + kept + " keep SIFAS colliders (candidates: "
            + string.Join(" ", arcNames.ToArray()) + ")" + (ArcHairStep ? "; arcade hair step: " + ahBones + " bones in " + ahStrands + " strands, " + ahKept + " bones keep game physics" : "") + sb);
    }
    // efd10 contact model on the arcade hair step (12-08, overnight/agents_1208/hair.md item 1). A bone on the arcade step (s.ah) meets
    // the arcade colliders its mapped arcade bone lists (s.arc, the eb880 mask) the way an arcade particle does (ArcSwing.Efd10):
    // the contact record with priorities and exclusion, two passes around ef710, the carry on a mesh contact at the next step's
    // start (P+0x2c / 0x30 / 0x34), and efaf0's box bounds following the hit bits. Before, each listed collider simply pushed
    // the point out in turn, with no record, no second pass and no carry. The set stays the user's "keep both" (the SIFAS
    // colliders and ArcExtra still run on these bones, physwork/round3/hair.md); -archaircollonly 1 (A/B, test): the arcade
    // lists alone. Game-physics bones are unchanged.
    static readonly bool CollOnly = ArcDance.Arg("-archaircollonly") == "1";
    // -swingarclog <t> (test aid): per hair bone and arcade collider, the pushes (count, sum, max cm) in the 0.5 s before song
    // time t, logged once at t as [SWINGARCPUSH]
    // (TryParse: a float.Parse here threw in the type initializer for "-swingarclog" without a number and broke every SwingSim call)
    static readonly float ArcLogAt = ArcLogArg();
    static float ArcLogArg()
    {
        var a = ArcDance.Arg("-swingarclog"); float t;
        if (a == null) return -1f;
        if (float.TryParse(a, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out t)) return t;
        Debug.LogError("[SWINGARC] -swingarclog needs a song time in seconds (got \"" + a + "\"): off");
        return -1f;
    }
    Dictionary<string, float[]> arcPush = new Dictionary<string, float[]>(); bool arcPushDone;
    void ArcPush(State s, int i, float d)
    {
        double t = arcSw.HairTime; if (t < ArcLogAt - 0.5 || t >= ArcLogAt) return;
        string k = s.b.name + " " + arcSw.HairName(i); float[] v;
        if (!arcPush.TryGetValue(k, out v)) arcPush[k] = v = new float[3];
        v[0]++; v[1] += d * 100f; v[2] = Mathf.Max(v[2], d * 100f);
    }
    void ArcPushDump()
    {
        if (arcPushDone || arcSw == null || arcSw.HairTime < ArcLogAt) return;
        arcPushDone = true; var sb = new System.Text.StringBuilder();
        foreach (var kv in arcPush.OrderByDescending(x => x.Value[1]))
            sb.Append("\n  " + kv.Key + string.Format(System.Globalization.CultureInfo.InvariantCulture, " n={0} sum={1:F2}cm max={2:F2}cm", kv.Value[0], kv.Value[1], kv.Value[2]));
        Debug.Log("[SWINGARCPUSH] " + name + " t=" + ArcLogAt + sb);
    }
    Transform headT;

    void Update0()
    {
        if (states.Count == 0) return;
        if (arcStage < 2) ArcLink();
        if (ArcLogAt >= 0f && arcStage == 2) ArcPushDump();
        if (director != null)
        {
            double t = director.time;
            // a real seek is treated like startup: a time jump > 0.5 s, or any seek (MvPlayer.SeekCount, as ArcSwing): a short seek
            // otherwise carried the old tips and speed into the new pose (notes/skirt_glitch/REPORT.md, Kotori after a seek); on an
            // arcade dance without the forced skirt-safe pass (SkirtSafeLateUpdate: the arcade settles at the song start only)
            if ((lastTime >= 0 && System.Math.Abs(t - lastTime) > 0.5) || seenSeek != MvPlayer.SeekCount) { if (StartLogN > 0) Debug.Log("[SWINGSTART] " + name + " f=" + Time.frameCount + " reset (t " + lastTime + " -> " + t + ", seek " + seenSeek + " -> " + MvPlayer.SeekCount + ")"); ResetTips(); acc = 0; startupForce = !ArcExtra; bodyHave = false; ahAcc = 0f; ahReset = true; }
            lastTime = t; seenSeek = MvPlayer.SeekCount;
            if (director.state != PlayState.Playing) { bodyHave = false; if (StartLogN > 0 && startLogged < StartLogN) StartLog("idle"); return; }
        }
        // Game (LiveCoreMemberManager.Update 0x2F6A708 -> UpdateMultiThread 0x2F6A7B8 -> SwingBoneGroupJob 0x1EE933C): exactly one
        // Verlet step per rendered frame, no delta time. The old fixed-rate accumulator gave 0- or multi-step frames (hitches).
        if (Hz <= 0f && !ahAny) { frameSteps = 1; Snapshot(); foreach (var s in states) if (!s.skip) Step(s); }
        else if (Hz <= 0f) ArcTickFrame();
        else
        {
            float acc0 = acc, fdt = Time.deltaTime;
            acc += Time.deltaTime;
            float dt = 1f / Hz;
            int n = 0;
            { float a = acc; frameSteps = 0; while (a >= dt && frameSteps < 4) { a -= dt; frameSteps++; } }   // ArcHairStep: the node's w2 per step (NodeW2)
            SnapBody();
            bool canSub = bodyHave && fdt > 1e-6f, moved = false;
            while (acc >= dt && n < 4)
            {
                acc -= dt; n++;
                // each step on the body at its own tick (as ArcSwing's): tick n of this frame lies at
                // n dt - acc0, i.e. w of the way from the last frame's pose to this one's
                float w = canSub ? Mathf.Clamp01((n * dt - acc0) / fdt) : 1f;
                if (w < 1f - 1e-4f) { BodyAt(w); moved = true; } else if (moved) { BodyAt(1f); moved = false; }
                Snapshot(); foreach (var s in states) if (!s.skip) Step(s);
            }
            if (moved) BodyAt(1f);
            bodyHave = true;
            if (n == 4) acc = 0;
            // Show the pose between the last two steps (one step behind, like fixed-step interpolation), blending each
            // bone's LOCAL rotation so the chain stays attached to the moving body (blending world-space tips made skirts
            // trail and clip). Step resets each bone to bindLocal first, so this does not feed back into the simulation.
            float alpha = Mathf.Clamp01(acc / dt);
            foreach (var s in states) if (!s.skip) s.tr.localRotation = Quaternion.Slerp(s.rotPrev, s.rotCur, alpha);
        }
        steppedThisFrame = true;
        if (DevLogOn) DevLog();
        if (StartLogN > 0 && startLogged < StartLogN) StartLog("step");
    }
    // -swingstartlog <frames> (test aid): per frame from the first Update on, the frame, song time, delta time, the head's place,
    // whether the bones stepped, and per hair bone the drawn tip's distance (cm) from its bind direction under its parent
    static readonly int StartLogN = StartLogArg();
    static int StartLogArg() { int n; var a = ArcDance.Arg("-swingstartlog"); return a != null && int.TryParse(a, out n) ? n : 0; }
    int startLogged;
    void StartLog(string what)
    {
        startLogged++;
        var IC = System.Globalization.CultureInfo.InvariantCulture;
        if (headT == null) headT = transform.GetComponentsInChildren<Transform>(true).FirstOrDefault(x => x.name == "Head") ?? transform;
        var sb = new System.Text.StringBuilder(string.Format(IC, "[SWINGSTART] {0} f={1} t={2:F4} dt={3:F4} {4} head={5:F4},{6:F4},{7:F4} st={8}:", name, Time.frameCount,
            director != null ? director.time : -1.0, Time.deltaTime, what, headT.position.x, headT.position.y, headT.position.z, director != null ? director.state.ToString() : "-"));
        float mv = 0f, mc = 0f; foreach (var s in states) if (s.hair && !s.skip) { mv = Mathf.Max(mv, (s.cur - s.prev).magnitude); mc = Mathf.Max(mc, (s.cur - s.b.child.position).magnitude); }
        sb.Append(string.Format(IC, " vmax={0:F2} curchild={1:F2} start={2}", mv * 100f, mc * 100f, startupForce ? 1 : 0));
        foreach (var s in states) if (s.hair && !s.skip && s.parent != null)
        {
            Vector3 off = Quaternion.Inverse(s.tr.rotation) * (s.b.child.position - s.tr.position);
            sb.Append(string.Format(IC, " {0}={1:F1}", s.b.name, Vector3.Distance(s.b.child.position, s.tr.position + s.parent.rotation * s.bindLocal * off) * 100f));
        }
        Debug.Log(sb.ToString());
    }

    // ArcHairStep at Hz 0 (one game step per drawn frame, the game's rule for its own hair): the bones that run the arcade step
    // (s.ah) step on the arcade's tick instead, as the same member's arcade cloth does (ArcSwing.FrameSteps): one step per
    // 1/60 s of game time, at most one a frame, whole ticks behind dropped (ll3.exe loop 264be0, TRUTH.md (b)), the frame
    // that resets adds no time; each step on the body at its tick (SubPose); drawn one step behind, blended by the leftover
    // tick, on a frame shorter than the tick at a drawn rate above 60 (ArcSwing.BlendFrame). Before, Graphics Boost on a
    // 144 Hz display ran the arcade terms (inertia, decay, gain, force, the w2 clamp) 144 times a second. The game bones of
    // the member still step once per frame, first, on the frame's pose. At a 60 fps clock (-record, 60 fps cap) every frame
    // is one tick: as before.
    bool ahAny, ahReset; float ahAcc;
    void ArcTickFrame()
    {
        const float tick = 1f / 60f; float acc0 = ahAcc, fdt = Time.deltaTime; int n = 0;
        if (!ahReset) ahAcc += fdt;
        ahReset = false;
        if (ahAcc >= tick - 1e-5f) { ahAcc -= tick; n = 1; }
        if (ahAcc >= tick - 1e-5f) ahAcc %= tick;   // still behind after the one step: the rest is dropped
        frameSteps = n;   // NodeW2: the node's turn since its last step goes to this step
        SnapBody();
        Snapshot();
        float w = n > 0 && bodyHave && fdt > 1e-6f ? Mathf.Clamp01((tick - acc0) / fdt) : 1f;
        if (w >= 1f - 1e-4f) { foreach (var s in states) if (!s.skip && (s.ah == null || n > 0)) Step(s); }   // the game's bone order (a 60 fps clock: as before)
        else
        {   // the tick inside the frame: the game bones on the frame's pose, then the arcade ones on the body at the tick
            foreach (var s in states) if (!s.skip && s.ah == null) Step(s);
            BodyAt(w);
            foreach (var s in states) if (!s.skip && s.ah != null) Step(s);
            BodyAt(1f);
        }
        bodyHave = true;
        bool blend = ArcSwing.BlendFrame(fdt); float al = Mathf.Clamp01(ahAcc / tick);
        foreach (var s in states) if (!s.skip && s.ah != null) s.tr.localRotation = blend ? Quaternion.Slerp(s.rotPrev, s.rotCur, al) : s.rotCur;
    }

    // Hz > 0 only: the body the
    // hair hangs from and collides with (the strand anchors, the colliders and their siblings, with every ancestor up to the
    // member model) is taken between the last two frames' poses at each step's tick: local rotations slerped, positions and
    // scales lerped, the model root in world space; afterwards back to this frame's pose. Before, a 144 Hz frame's step saw 2
    // or 3 frames of head motion as one tick and a 45 fps frame's second step saw none (Nozomi's hair twitch; audit 3 2.2).
    // At one step per frame (Hz 0, the game) nothing changes.
    Transform bodyRootT; Transform[] bodyT; Vector3[] bpP, bcP, bpS, bcS; Quaternion[] bpR, bcR; Vector3 brpP, brcP; Quaternion brpR, brcR; bool bodyHave;
    void InitBody(Transform model)
    {
        var set = new HashSet<Transform>();
        System.Action<Transform> up = t => { for (var x = t; x != null && x != model && x.IsChildOf(model); x = x.parent) if (!set.Add(x)) break; };
        foreach (var s in states) if (s.anchor != null) up(s.anchor);
        foreach (var c in mgrColliders) if (c != null) { up(c.transform); if (c.sibling != null) up(c.sibling.transform); }
        var sim = new HashSet<Transform>(states.Select(s => s.tr));
        System.Func<Transform, int> depth = t => { int d = 0; for (var x = t; x != null; x = x.parent) d++; return d; };
        bodyT = set.Where(t => !sim.Contains(t)).OrderBy(depth).ToArray(); bodyRootT = model;
    }
    void SnapBody()
    {
        if (bodyT == null) return;
        if (bcP == null) { int n = bodyT.Length; bpP = new Vector3[n]; bcP = new Vector3[n]; bpS = new Vector3[n]; bcS = new Vector3[n]; bpR = new Quaternion[n]; bcR = new Quaternion[n]; }
        var tp = bpP; bpP = bcP; bcP = tp; var ts = bpS; bpS = bcS; bcS = ts; var tr = bpR; bpR = bcR; bcR = tr; brpP = brcP; brpR = brcR;
        for (int i = 0; i < bodyT.Length; i++) { var t = bodyT[i]; bcP[i] = t.localPosition; bcR[i] = t.localRotation; bcS[i] = t.localScale; }
        brcP = bodyRootT.position; brcR = bodyRootT.rotation;
    }
    void BodyAt(float w)
    {
        if (bodyT == null) return;
        if (w >= 1f) { bodyRootT.SetPositionAndRotation(brcP, brcR); for (int i = 0; i < bodyT.Length; i++) { var t = bodyT[i]; t.localPosition = bcP[i]; t.localRotation = bcR[i]; t.localScale = bcS[i]; } return; }
        bodyRootT.SetPositionAndRotation(Vector3.Lerp(brpP, brcP, w), Quaternion.Slerp(brpR, brcR, w));
        for (int i = 0; i < bodyT.Length; i++) { var t = bodyT[i]; t.localPosition = Vector3.Lerp(bpP[i], bcP[i], w); t.localRotation = Quaternion.Slerp(bpR[i], bcR[i], w); t.localScale = Vector3.Lerp(bpS[i], bcS[i], w); }
    }

    // ArcHd (arcade outfit) hides the SIFAS renderers it replaces before every camera. A swing bone that no renderer left
    // visible is skinned to (itself or any bone below it, or a renderer under it) changes nothing on screen: it is not
    // stepped (the hidden SIFAS skirt under an arcade outfit). Any other renderer counts as visible (inactive LODs too).
    public void ClearSkip() { foreach (var s in states) s.skip = false; }   // ArcHd.Discard: an outfit that failed to load undoes SkipHidden (skip is set only there)
    public int SkipHidden(ICollection<Renderer> hidden)
    {
        var model = transform; var seen = new HashSet<Transform>();
        foreach (var r in model.GetComponentsInChildren<Renderer>(true))
        {
            if (hidden.Contains(r)) continue;
            var smr = r as SkinnedMeshRenderer;
            if (smr != null && smr.bones != null) foreach (var b in smr.bones) if (b != null) seen.Add(b);
            for (var x = r.transform; x != null && x != model; x = x.parent) seen.Add(x);   // a renderer under a swing bone
        }
        int n = 0;
        foreach (var s in states)
        {
            bool vis = false;
            foreach (var t in s.tr.GetComponentsInChildren<Transform>(true)) if (seen.Contains(t)) { vis = true; break; }
            s.skip = !vis;
        }
        foreach (var s in states) { State sib; if (!s.skip && s.b.sibling != null && byBone.TryGetValue(s.b.sibling, out sib)) sib.skip = false; }   // a visible bone's capsule partner still steps
        foreach (var s in states) if (s.skip) n++;
        return n;
    }


    // LiveCoreMemberManager.ApplyTransform 0x2F6AFB0 fills the job buffers before any bone steps: position @0x1C and
    // cacheParent.rotation @0xC. Chained bones (parentIndex >= 0) then see stale values where the job reads them.
    void Snapshot()
    {
        foreach (var s in states) { s.snapPos = s.tr.position; s.snapParentRot = s.parent != null ? s.parent.rotation : Quaternion.identity; }
    }

    // P = the bone's fresh position this step (root: buffer @0x1C; chained: parent's new rotation/position), i.e. tr.position here.
    // ArcHair: the arcade particle keeps the length ef710 left it (0.9..1.0 of the bone), so no fixed-length re-projection
    void Reproject(State s) { if (s.ah != null) return; s.cur = (s.cur - s.tr.position).normalized * s.len + s.tr.position; }

    void Step(State s)
    {
        var b = s.b; var tr = s.tr;
        Vector3 prevPrev = s.prev;
        s.prev = s.cur;
        tr.localRotation = s.bindLocal;
        if (s.lenSet) { b.child.localPosition = s.childBind; s.lenSet = false; }   // LenDraw: the bind length before this step's aim
        if (s.ah != null) ArcHair(s, prevPrev);
        else if (softOn && s.soft)
        {   // Soft (see SetSoft): the same step with the parameters time-scaled by f
            Vector3 force = (tr.rotation * b.boneAxis) * ((s.hair ? b.stiffnessForce * HairStiff : b.stiffnessForce) * softK);
            force += (prevPrev - s.cur) * (b.dragForce * softD);
            force += b.externalForce * softK;
            s.cur = s.cur * 2f - prevPrev + force;
        }
        else
        {
            Vector3 force = (tr.rotation * b.boneAxis) * (s.hair ? b.stiffnessForce * HairStiff : b.stiffnessForce);
            force += (prevPrev - s.cur) * b.dragForce;
            force += b.externalForce;
            s.cur = s.cur * 2f - prevPrev + force;
        }
        Reproject(s);

        // SwingBoneGroupJob 0x2C9A3E0-0x2C9B4C8: walk the manager's colliders in enum order, test those whose bit is set in
        // colliderBits, stop after colliderIds.Length hits (the bone's own serialized list order is not used).
        int need = b.colliderIds != null ? b.colliderIds.Count : 0, hits = 0;
        bool ahE = s.ah != null, noColl = s.ah != null && (HairDiag & 4) != 0;
        bool sifOff = ahE && CollOnly;   // -archaircollonly 1 (A/B): the arcade's lists alone, no SIFAS / ArcExtra colliders
        Vector3 q0 = s.cur;
        for (int k = 0; k < mgrColliders.Count && k < 32 && !noColl && !sifOff; k++)
        {
            if (((b.colliderBits >> k) & 1u) == 0) continue;
            var c = mgrColliders[k];
            if (c != null)   // keep both (hair.md): a linked hair bone keeps every SIFAS collider and adds its arcade group's
            {
                State sib;
                bool capsuleBone = b.sibling != null && byBone.TryGetValue(b.sibling, out sib);
                if (!capsuleBone) { if (c.sibling == null) SphereSphere(s, c); else SphereCapsule(s, c); }
                else { if (c.sibling == null) CapsuleSphere(s, byBone[b.sibling], c); else CapsuleCapsule(s, byBone[b.sibling], c); }
            }
            if (++hits >= need) break;
        }
        bool sifHit = s.cur != q0;
        if (ahE)
        {   // efd10 on the arcade outfit's colliders the mapped arcade bone lists (ArcLink), as ArcSwing.Efd10: the contact record
            // reset (+0x1c4 = -1, +0x1c8 = -128), pass 1 over the list (hit bits +0x1a0; exclusion bits +0x1d4 &= them), then
            // only with a recorded contact ef710 and, after a push out to the shortest length, pass 2 over the colliders that
            // hit in pass 1; the carry weight for the next step's f0320 (HairContactEnd)
            var h = s.ah; var kk = h.k; kk.c = -1; kk.prio = -128; kk.tri = -1; kk.hit = 0ul;
            if (s.arc != null && arcSw != null && !noColl)
            {
                Vector3 p0 = s.cur;
                arcSw.HairPass(s.arc, kk, ref s.cur, b.radius, ~0ul); kk.ex &= kk.hit;
                bool p2 = kk.c >= 0 && HairLen(h, ref s.cur, h.Pu) < 0;
                if (p2) arcSw.HairPass(s.arc, kk, ref s.cur, b.radius, kk.hit);
                if (ArcLogAt >= 0f && kk.c >= 0) ArcPush(s, kk.c, (s.cur - p0).magnitude);
                arcSw.HairContactEnd(kk, h.p2c);
                if (DevLogOn) { efdN++; if (kk.hit != 0ul) efdHit++; if (kk.c >= 0) efdRec++; if (p2) efdP2++; if (kk.ex != 0ul) efdEx++; if (kk.w >= 0f) efdCarry++; }
            }
            else kk.w = -1f;
        }
        else if (s.arc != null && arcSw != null && !noColl)
            foreach (int i in s.arc) { Vector3 p0 = s.cur; if (arcSw.HairHit(i, ref s.cur, b.radius)) { if (ArcLogAt >= 0f) ArcPush(s, i, (s.cur - p0).magnitude); Reproject(s); } }
        Vector3 q1 = s.cur;
        if (ArcExtra && s.extra != null && !noColl && !sifOff)
            foreach (var c in s.extra)
            {
                State sib;
                if (b.sibling != null && byBone.TryGetValue(b.sibling, out sib)) CapsuleCapsule(s, sib, c); else SphereCapsule(s, c);
            }

        if (s.ah != null) { s.ah.hitAny = sifHit || s.cur != q1 || (ahE && s.ah.k.hit != 0ul); ArcHairEnd(s); }

        var aim = tr.TransformDirection(b.boneAxis);
        tr.rotation = Quaternion.FromToRotation(aim, s.cur - tr.position) * tr.rotation;
        Vector3 P = tr.position;
        s.snapPos = P;   // job: @0x1C = P once the bone has stepped (0x2C9B5D4)
        if (s.ah != null)
        {
            s.rotPrev = s.rotCur; s.rotCur = tr.localRotation;   // ArcHair: the arcade's limits (ef860) ran, not the game's
            // LenDraw (np 12-08, NOT_PORTED "Drawn hair length"): the arcade writes each particle's matrix to its bone (f0730 /
            // f1b10, as ArcSwing draws its strands: the bone at its particle), so a segment is drawn at the particle's distance,
            // 0.9-1.0 of the bone after ef710; the child bone goes to the particle (the next bone's Pu is this particle already,
            // ArcHair).
            b.child.position = s.cur; s.lenSet = true;
            return;
        }

        // Limit against the stale cacheParent.rotation snapshot @0xC (0x2C9B63C-0x2C9B688); on clamp rot = @0xC * Euler(lim),
        // tip = P + rot * (axis * Distance(P, tip)) (0x2C9B874-0x2C9B910).
        var e = (Quaternion.Inverse(s.snapParentRot) * tr.rotation).eulerAngles;
        Vector3 lo = b.lowRotationLimit, hi = b.highRotationLimit;
        if (softOn && s.soft) { lo *= softL; hi *= softL; }   // Soft: limits widened x 1 / f (a range past 180 deg is no limit)
        var lim = new Vector3(Lim(e.x, s.initEuler.x, lo.x, hi.x),
                              Lim(e.y, s.initEuler.y, lo.y, hi.y),
                              Lim(e.z, s.initEuler.z, lo.z, hi.z));
        if (lim != e)   // Vector3.op_Inequality (sqrMagnitude >= 9.999999e-11), SwingBoneGroupJob limit block
        {
            tr.rotation = s.snapParentRot * Quaternion.Euler(lim);
            s.cur = P + (tr.rotation * b.boneAxis) * Vector3.Distance(P, s.cur);
        }
        s.rotPrev = s.rotCur; s.rotCur = tr.localRotation;
    }

    static float Lim(float a, float baseA, float lo, float hi)
    {
        float d = Mathf.DeltaAngle(baseA, a);
        if (d < lo) return baseA + lo;
        if (d > hi) return baseA + hi;
        return a;
    }

    static Vector3 Point(SwingCollider c) { return c.transform.TransformPoint(c.offset); }
    public static bool ArcExtra;   // set by ArcDance (arcade dance on): hair also tests State.extra
    static float SegDist(Vector3 p, Vector3 a, Vector3 b)
    {
        var ab = b - a; float t = Mathf.Clamp01(Vector3.Dot(p - a, ab) / Mathf.Max(ab.sqrMagnitude, 1e-9f));
        return Vector3.Distance(p, a + ab * t);
    }

    static float Radius(float r, float sibR, bool hasSib, float t)
    {
        if (t <= 0f || !hasSib || sibR == r) return r;
        return r + (sibR - r) * Mathf.Clamp01(t);
    }

    void SphereSphere(State s, SwingCollider c)
    {
        var p = Point(c); float r = s.b.radius + c.radius;
        if (Vector3.Distance(s.cur, p) <= r) { s.cur = p + (s.cur - p).normalized * r; Reproject(s); }
    }

    void SphereCapsule(State s, SwingCollider c)
    {
        Vector3 C = Point(c), D = Point(c.sibling), CD = D - C;
        float m = CD.magnitude; if (m < 1e-6f) { SphereSphere(s, c); return; }
        float t = Mathf.Clamp01(Vector3.Dot(CD / m, s.cur - C) / m);
        var q = C + CD * t;
        float r = s.b.radius + Radius(c.radius, c.sibling.radius, true, t);
        if (Vector3.Distance(s.cur, q) <= r) { s.cur = q + (s.cur - q).normalized * r; Reproject(s); }
    }

    // Capsule pushes (0x2C9AD30-0x2C9B2C8): the sibling is re-projected around its own buffer position (Update snapshot, or
    // its P if it already stepped this frame) and keeps the pushed tip for its own step. The bone itself: around P after a
    // capsule-capsule push; after a capsule-sphere push the direction comes from P but the centre is its snapshot (0x2C9B0FC).
    void Push(State s, State sib, Vector3 n, bool ownAroundSnapshot)
    {
        s.cur += n;
        if (s.ah == null) { if (ownAroundSnapshot) s.cur = s.snapPos + (s.cur - s.tr.position).normalized * s.len; else Reproject(s); }
        sib.cur += n;
        if (sib.ah == null) sib.cur = sib.snapPos + (sib.cur - sib.snapPos).normalized * sib.len;
    }

    // ---- ArcHairStep (arcade_hair.md section 8): ArcSwing.ArcStepOne on a SIFAS strand ----
    // The particle is the bone's tip (State.cur); its parent particle is the parent sim bone's tip (that bone's arcade cur) or,
    // for the strand's first bone, the bone's own pivot. The parent frame Fu is the parent particle's arcade frame (edcc0 /
    // ede90 below) or, for the first bone, the bone at its bind under the posed body. Per-bone values P from the mapped arcade
    // bone (ArcLink: the strand's group and chain, the nearest bone along it). The limit box and the keep bits work in the
    // arcade bone's parent axes, carried onto the SIFAS frame by Cs (fixed at link). Physics node (gain, force frames): the
    // arcade bone retargeted from the strand root's parent (ArcHd.ArcPartner: Head -> Bip001_Head).
    class HairArc
    {
        public float ain, adc, ash, agn, afo, a18; public int afr, gi, klf, lflags; public bool aw2, rootW2, coll;
        public Transform node; public Vector3 bindDirN; public Quaternion nrotB;
        public float lenMin0, lenMin, lenMax, L; public Vector3 lmin0, lmax0, lmin, lmax;
        public Vector3 offLocal, backLocal; public Quaternion relBind, Cs;
        public State child;
        // live
        public Vector3 avel, fv, p0, Pu, T, pre; public Quaternion frame, rigid, Fu, Fl; public float w2;
        public Vector3 dFree; public int dLen;   // -swingarchairlog
        // efd10 (agents_1208/hair.md item 1): the contact record and hit / exclusion bits, the carry's P+0x2c / 0x30 / 0x34, the unit scale
        // (arcade metres -> world, ArcSwing.HairUScale) for the force and the kick; hitAny: some collider of the point's set moved
        // or hit it this step (efaf0's contact: the arcade's +0x1a0 bits, plus a SIFAS / ArcExtra push under "keep both")
        public ArcSwing.HairContact k = new ArcSwing.HairContact(); public float p2c = -1f, p30, p34, us = 1f; public bool hitAny;
        public void Reset(Quaternion f) { avel = fv = Vector3.zero; lenMin = lenMin0; lmin = lmin0; lmax = lmax0; frame = rigid = f; w2 = 0f; p0 = Vector3.zero; k = new ArcSwing.HairContact(); }
    }

    // ea630 per physics node: w2 = (heading change, clamped to +-10 deg)^2 + half the drop. The arcade skeleton moves once per
    // drawn frame (ArcHd, LateUpdate), so once per frame, each of the frame's steps taking 1 / n of the turn and the drop
    // (ArcSwing.GainW2's rule for a frame of n steps)
    class NodeW { public float yaw, w2; public Vector3 pos; public int frame = -1; public bool have; }
    readonly Dictionary<Transform, NodeW> nodeW = new Dictionary<Transform, NodeW>();
    int frameSteps = 1;
    float NodeW2(Transform n)
    {
        NodeW g; if (!nodeW.TryGetValue(n, out g)) nodeW[n] = g = new NodeW();
        int key = Time.frameCount; if (g.frame == key) return g.w2;
        float yaw = ArcSwing.HairYaw(n); Vector3 p = n.position; int sn = Mathf.Max(1, frameSteps);
        if (!g.have) g.w2 = 0f;
        else
        {
            float dy = Mathf.DeltaAngle(g.yaw * Mathf.Rad2Deg, yaw * Mathf.Rad2Deg) * Mathf.Deg2Rad, c = Mathf.Clamp(dy / sn, -0.17453295f, 0.17453295f);
            g.w2 = c * c; float drop = (p.y - g.pos.y) / sn; if (drop < 0f) g.w2 -= drop * 0.5f;
        }
        g.yaw = yaw; g.pos = p; g.frame = key; g.have = true; return g.w2;
    }

    // f0730 -> f0320 up to the collisions: eeab0 velocity + P+0x18 kick, eead0 gain, eec00 force, ef240 shape (keep bits),
    // efbf0 shortest-length growth, ef860 box, ef710 length. Step's collisions follow, then ArcHairEnd.
    void ArcHair(State s, Vector3 prevPrev)
    {
        var h = s.ah;
        bool upArc = s.up != null && s.up.ah != null;
        Vector3 Pu = upArc ? s.up.cur : s.tr.position;
        Quaternion Fu = upArc ? s.up.ah.frame : s.tr.rotation;   // first bone: Step has just set its bindLocal under the posed parent
        Quaternion Fl = Fu * h.Cs, Fli = Quaternion.Inverse(Fl);
        Vector3 T = Pu + Fu * h.offLocal, p;
        h.w2 = h.aw2 ? NodeW2(h.node) : upArc ? s.up.ah.w2 : h.rootW2 ? NodeW2(h.node) : 0f;   // f0730
        Vector3 Pu0 = upArc ? s.up.ah.p0 : Pu;
        h.us = arcSw != null ? arcSw.HairUScale : 1f;   // ArcSwing.Step: uScale per step
        if (h.ash >= 1f) { p = T; h.p0 = s.cur; h.avel = Vector3.zero; }   // shape 1: rigid
        else
        {
            Vector3 pc, cn;
            if (arcSw != null && arcSw.HairCarry(h.k, s.cur, out pc, out cn))
            {   // f0320 top: the carry (db2f0) of a point whose last step ended on a mesh; it starts this step from there
                if (h.ain > 0f) { Vector3 d = pc - s.cur; float dn = Vector3.Dot(d, cn); h.avel = (d - cn * dn) * h.p30 + cn * (dn * h.p34); }
                s.cur = s.prev = pc;   // ArcStepOne: prev = p0 = the carried point (the next step's motion is its own)
            }
            else if (h.ain > 0f) h.avel += s.cur - prevPrev;   // the last step's motion (collisions included)
            p = s.cur; h.p0 = s.cur;
            if (h.ain > 0f)   // eeab0
            {
                h.avel *= h.ain;
                if (h.a18 > 0f)
                {
                    Vector3 sg = h.p0 - Pu0;
                    if (h.child != null) { Vector3 c = h.child.cur - h.p0; if (Vector3.Dot(c, sg) > 0f) h.avel += c.normalized * (h.a18 * h.us); }
                    else if (Vector3.Dot(sg, Fl * Vector3.left) > 0f) h.avel += sg.normalized * (h.a18 * h.us);   // ArcStepOne: P+0x18 x uScale
                }
                p += h.avel;
            }
            if (h.agn > 0f)   // eead0
            {
                h.fv *= h.adc;
                Matrix4x4 N = ArcSwing.HairNodeM(h.node); Vector3 o = N.GetColumn(3), ax = ((Vector3)N.GetColumn(0)).normalized;
                Vector3 gp = T;
                h.fv += (gp - (o + ax * Vector3.Dot(gp - o, ax))) * (h.agn * h.w2);
                p += h.fv;
            }
            if (h.afo > 0f) p += ArcSwing.HairForce(h.afr, h.node, h.gi, h.bindDirN, h.nrotB, h.afo * h.us);   // eec00 (ArcForce: P+0x10 x uScale)
            if (h.ash > 0f)   // ef240
            {
                if ((h.klf & 0x888) == 0) p = Vector3.Lerp(p, T, h.ash);
                else if ((h.klf & 0x888) != 0x888)
                {
                    Vector3 l = ArcSwing.HairToArc(Fli * (p - T)); float k = 1f - h.ash;
                    if ((h.klf & 0x8) == 0) l.x *= k; if ((h.klf & 0x80) == 0) l.y *= k; if ((h.klf & 0x800) == 0) l.z *= k;
                    p = T + Fl * ArcSwing.HairFromArc(l);
                }
            }
        }
        if (h.coll) h.lenMin = h.lenMin0 * 0.05f + h.lenMin * 0.95f;   // efbf0
        Vector3 pFree = p;
        p = HairLimits(h, p, T, Fl, Fli);
        int lr = HairLen(h, ref p, Pu); if (lr != 0) p = HairLimits(h, p, T, Fl, Fli);
        if (HairLogW != null) { h.dFree = pFree; h.dLen = lr; }
        s.cur = h.pre = p; h.Pu = Pu; h.T = T; h.Fu = Fu; h.Fl = Fl;
    }
    // after Step's collisions: efaf0 bounds on the kept axes, the shortest length (efbf0), then edcc0 / ede90 frame
    void ArcHairEnd(State s)
    {
        var h = s.ah; Vector3 p = s.cur;
        if (h.coll)
        {
            bool hit = h.hitAny;   // efaf0: in contact this step (efd10: the arcade hit bits +0x1a0, or a SIFAS / ArcExtra push)
            if ((h.klf & 0x888) != 0)
            {
                Vector3 a = ArcSwing.HairToArc(Quaternion.Inverse(h.Fl) * (p - h.T));
                for (int k = 0; k < 3; k++)
                {
                    if ((h.klf & (0x8 << (4 * k))) == 0) continue;
                    if ((h.lflags & (1 << (2 * k))) != 0) h.lmin[k] = !hit || a[k] >= h.lmin0[k] ? h.lmin0[k] * 0.05f + h.lmin[k] * 0.95f : Mathf.Max(a[k], -h.L);
                    if ((h.lflags & (2 << (2 * k))) != 0) h.lmax[k] = hit && a[k] > h.lmax0[k] ? Mathf.Min(a[k], h.L) : h.lmax0[k] * 0.05f + h.lmax[k] * 0.95f;
                }
            }
            float dl = Vector3.Distance(p, h.Pu); if (dl < h.lenMin) h.lenMin = dl;
        }
        h.rigid = h.Fu * h.relBind;
        Vector3 b0 = h.rigid * h.backLocal, b = h.Pu - p;
        h.frame = b0.sqrMagnitude > 1e-12f && b.sqrMagnitude > 1e-12f ? Quaternion.FromToRotation(b0, b) * h.rigid : h.rigid;
        if (HairLogW != null && director != null && director.time >= HairLogW[0] && director.time <= HairLogW[1])
        {
            Vector3 a = ArcSwing.HairToArc(Quaternion.Inverse(h.Fl) * (p - h.T)) * 100f, aFree = ArcSwing.HairToArc(Quaternion.Inverse(h.Fl) * (h.dFree - h.T)) * 100f;
            float bend = Vector3.Angle(h.T - h.Pu, p - h.Pu), kink = s.up != null && s.up.ah != null ? Vector3.Angle(h.Pu - s.up.ah.Pu, p - h.Pu) : -1f;
            Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "[SWINGARCLOG] {0} t={1:F3} {2}: bend {3:F1} kink {4:F1} deg, len {5:F2}, arc offset ({6:F1},{7:F1},{8:F1}) free ({9:F1},{10:F1},{11:F1}) cm, box+len move {12:F2} cm (len {13}), collision push {14:F2} cm",
                s.devKey, director.time, s.b.name, bend, kink, Vector3.Distance(p, h.Pu) / h.L, a.x, a.y, a.z, aFree.x, aFree.y, aFree.z, Vector3.Distance(h.pre, h.dFree) * 100f, h.dLen, Vector3.Distance(p, h.pre) * 100f));
        }
    }
    // -swingarchairlog t0,t1 (test aid): per ArcHair bone and step in song time t0..t1, the bend from its bind direction under the
    // parent particle's frame, the kink against the parent bone, the offset from T in the box axes (after / before ef860+ef710),
    // the box + length correction and the collision push. -swingarchairskip a,b (test aid): strands whose root bone name
    // contains a or b keep the game's physics. -swingarchairdiag mask (test aid): 1 no box / keep bits, 2 force frame 0
    // (world down), 4 no collisions on ArcHair bones, 8 physics node = Head's partner (Bip001_Head), 16 a bone mapped onto the
    // chain's tip particle takes the particle before it (agents_1208/hair.md item 4, Kotori d051)
    static readonly float[] HairLogW = ParseW(ArcDance.Arg("-swingarchairlog"));
    static float[] ParseW(string a)
    {
        if (string.IsNullOrEmpty(a)) return null; var s = a.Split(','); float t0, t1; var IC = System.Globalization.CultureInfo.InvariantCulture;
        return s.Length == 2 && float.TryParse(s[0], System.Globalization.NumberStyles.Float, IC, out t0) && float.TryParse(s[1], System.Globalization.NumberStyles.Float, IC, out t1) ? new[] { t0, t1 } : null;
    }
    static readonly string[] HairSkip = string.IsNullOrEmpty(ArcDance.Arg("-swingarchairskip")) ? new string[0] : ArcDance.Arg("-swingarchairskip").Split(',');
    static readonly int HairDiag = ParseI(ArcDance.Arg("-swingarchairdiag"));
    static int ParseI(string a) { int v; return int.TryParse(a ?? "", out v) ? v : 0; }
    static Vector3 HairLimits(HairArc h, Vector3 p, Vector3 T, Quaternion Fl, Quaternion Fli)   // ef860
    {
        if (h.lflags == 0) return p;
        Vector3 a = ArcSwing.HairToArc(Fli * (p - T)), a0 = a;
        for (int k = 0; k < 3; k++)
        {
            if ((h.lflags & (1 << (2 * k))) != 0 && a[k] < h.lmin[k]) a[k] = h.lmin[k];
            if ((h.lflags & (2 << (2 * k))) != 0 && a[k] > h.lmax[k]) a[k] = h.lmax[k];
        }
        return a == a0 ? p : T + Fl * ArcSwing.HairFromArc(a);
    }
    static int HairLen(HairArc h, ref Vector3 p, Vector3 Pu)   // ef710
    {
        Vector3 d = p - Pu; float m = d.magnitude; if (m < 1e-9f) return 0;
        if (m < h.lenMin) { p = Pu + d / m * h.lenMin; return -1; }
        if (m > h.lenMax) { p = Pu + d / m * h.lenMax; return 1; }
        return 0;
    }

    // ArcLink, per strand mapped to group bg / chain bc: the arcade values for each bone (ec9d0 / ed650 at load). The whole strand
    // keeps the game's physics when the unit is a Dummy, the chain has no bone below its root, no physics node is found, or any
    // of its bones' arcade bones has no per-bone data.
    int ahStrands, ahBones, ahKept;
    // Strands mapped to these arcade units keep the game's physics (arcade_hair.md section 8, "Folds on the other members"):
    // the arcade's per-joint box and gravity, carried from a longer arcade chain onto two or three SIFAS bones (choices 1 and
    // 4), fold these strands at a joint that the arcade spreads over more particles. Kotori c03_hairB_IN (box holds bone 1 at
    // its edge, bone 2 bends 37-39 deg; -swingarchairdiag 4 / 8 / 2 leave it, diag 1 removes it), Umi c04_hairB_IN, Maki
    // c06_hairS_BF_L / _R, Hanamaru c17_hairB / c17_hairB_C2, Mari c18_hairS_A / _B: a joint over 30 deg from its bind
    // 11-96 % of the song against 0-4 % with the game's physics (10089 / 11001, whole song), and a fold or a strand standing
    // out seen on the 0.1 s sheets. No objective link-time rule separates them (particles per bone does not: Riko c12_hairB,
    // Nozomi c07_hairB_R, Dia c14_hairB at 2 particles per bone stay clean), so this is a measured list. The 12-08 rules
    // below (fewer particles than bones; free tip particle) come on top of it and leave it unchanged.
    // -swingarchairgame u1,u2 | none (test aid) replaces the list.
    // 12-08 (lead's decision for the user, overnight/agents_1208/hair.md item 4): a strand whose mapped arcade chain has fewer
    // particles than the strand has bones keeps the game's physics, in every outfit. Measured over all 157 hair signatures
    // (22 nine-member runs, -swingarchairgame none): these strands have no arcade value of their own for some bones (two or
    // three SIFAS bones take one particle's box and gravity), e.g. d109's outfit c12_hairB / c14_hairB / c16_hairB /
    // c18_hairB (one particle per chain for 55 cm strands) and Umi c04_d052 c04_hairB (1 particle, 3 bones); their joints
    // stood over 30 deg 37-60 % of the song against 0-6 % on the game's physics, with folds and fans on the 0.1 s frames.
    // -swingarchairfew 0 (test): the old behaviour (the arcade step on them).
    static readonly bool HairFewGame = ArcDance.Arg("-swingarchairfew") != "0";
    // 12-08 (same decision, item 4, Kotori c03_d051): a SIFAS bone whose tip fraction lands on the arcade chain's tip particle
    // takes the particle before it when that tip is left loose (shape P[2] = 0, no pull to rest: 99 of 12488 hair _end
    // particles). The arcade's loose tips carry its softest values for the last short segment, e.g.
    // c03_ktr_bon_hairP_DM_01_10_end: limit -60 deg, gain 0.2, force 0.002 against -45 / 0.15 / 0.004 on DM_01_09. On a
    // third of a 50 cm strand they kicked the strand end sideways (joint over 30 deg 54 % of the song, game physics 1 %; with
    // DM_01_09 32 % and no kick on the 0.1 s frames). The other strands it moves (Chika c11_hairB_KL / _P, Kanan c13_hairB,
    // Dia c14_hairB d111, Nozomi c07 d055) change by under 1 point. Any tip (-swingarchairdiag 16) was worse on Dia c14_hairB.
    // -swingarchairtip 0 (test): the old behaviour.
    static readonly bool HairFreeTip = ArcDance.Arg("-swingarchairtip") != "0";
    static readonly string[] HairGameUnits = ArcDance.Arg("-swingarchairgame") == null
        ? new[] { "c03_hairB_IN", "c04_hairB_IN", "c06_hairS_BF_L", "c06_hairS_BF_R", "c17_hairB", "c17_hairB_C2", "c18_hairS_A", "c18_hairS_B" }
        : ArcDance.Arg("-swingarchairgame") == "none" ? new string[0] : ArcDance.Arg("-swingarchairgame").Split(',');
    void ArcHairInit(List<State> mine, ArcSwing.HairGroup bg, ArcSwing.HairChain bc, Dictionary<State, float> cum, float L, State r, System.Text.StringBuilder sb)
    {
        var IC = System.Globalization.CultureInfo.InvariantCulture;
        string why = null; Transform node = null;
        var segs = bc != null ? bc.segs.Where(x => x.frac > 0f).ToList() : null;
        if (HairSkip.Any(x => x.Length > 0 && r.b.name.Contains(x))) why = "skipped (-swingarchairskip)";
        else if (bg == null || bc == null) why = "no group";
        else if (bg.dummy) why = "Dummy unit";
        else if (System.Array.IndexOf(HairGameUnits, bg.unit) >= 0) why = "unit listed in HairGameUnits (section 8: folds under the mapped arcade box)";
        else if (segs.Count == 0) why = "chain without bones below its root";
        else if (HairFewGame && segs.Count < mine.Count) why = "arcade chain has fewer particles (" + segs.Count + ") than the strand has bones (" + mine.Count + ")";
        // 12-08 (user's choice, notes/overnight/agents_1208/kotori_bangs ks_lock5.png): a one-bone strand on a longer arcade chain
        // keeps the game's physics, the other side of the rule above. Its one bone takes the particle nearest its tip fraction,
        // the chain's tip, which holds the arcade's softest values for a short end segment (Kotori d018 RightHairB1_Dyna on
        // c03_hairS_R: 3 particles, tip shape 0.05, gain 2.114): on a whole long SIFAS lock they swung it over her eye corner at
        // 90560 17.93-18.0 s, where the game's physics (and -swingarchairskip RightHairB) hangs it beside the eye.
        else if (mine.Count == 1 && segs.Count > 1) why = "one-bone strand on an arcade chain of " + segs.Count + " particles";
        else
        {
            var hd = arcSw.GetComponents<ArcHd>().FirstOrDefault(x => x.ArcRoot == arcSw.BodyRoot);
            node = hd != null && r.parent != null ? hd.ArcPartner(r.parent) : null;
            if ((HairDiag & 8) != 0 && hd != null && headT != null) node = hd.ArcPartner(headT);
            if (node == null) why = "no physics node";
        }
        var Ps = new Dictionary<State, float[]>(); var Sg = new Dictionary<State, ArcSwing.HairSeg>();
        if (why == null)
            foreach (var s in mine)
            {
                float f = L > 1e-6f ? cum[s] / L : 0f; var g = segs.OrderBy(x => Mathf.Abs(x.frac - f)).First();
                if ((HairDiag & 16) != 0 && segs.Count > 1 && g == segs[segs.Count - 1]) g = segs[segs.Count - 2];   // diag 16 (test): no bone on the chain's tip particle
                else if (HairFreeTip && segs.Count > 1 && g == segs[segs.Count - 1])
                {   // a loose tip (shape P[2] = 0) carries the arcade's softest values for its last short segment; a SIFAS bone
                    // spanning several particles takes the particle before it (HairFreeTip, agents_1208/hair.md item 4: Kotori d051)
                    var gp = arcSw.HairP(bg.unit, g.t.name); if (gp != null && gp[2] == 0f) g = segs[segs.Count - 2];
                }
                Sg[s] = g;
                var P = arcSw.HairP(bg.unit, g.t.name); if (P == null) { why = "no per-bone data for " + g.t.name; break; }
                Ps[s] = P;
            }
        if (why != null) { ahKept += mine.Count; sb.Append("\n     arcade step: none (" + why + "), game physics"); return; }
        int gi = ArcSwing.HairGi(node), lvl = arcSw.HairLevel(bg.unit);
        float[] rP = arcSw.HairP(bg.unit, bc.root.name); bool rootW2 = rP != null && rP[21] != 0f;
        var byTr = new Dictionary<Transform, State>(); foreach (var s in states) byTr[s.tr] = s;
        // Bind values. The arcade takes them when it builds the particles (ebdd0 +0x2ac, ec9d0 +0x158: physics module init f4480 ->
        // f49e0 / f5bb0 -> f5670 -> the unit ctors, at load; ArcSwing.Build takes the same at bind, before the first Evaluate).
        // This runs on the second played frame: the strand is taken at its bind under the posed anchor (bindLocal down the
        // chain, not the simulated rotations), and carried into the bind frame of the node by the node's turn since then (toB):
        // the member's yaw, bow and start time no longer enter the gain radius, the force direction or the axis map.
        Vector3 nPB; Quaternion nRB; bool nodeBind = arcSw.HairBind(node, out nPB, out nRB);
        Quaternion toB = nodeBind ? nRB * Quaternion.Inverse(node.rotation) : Quaternion.identity;   // link world -> bind world
        var bR = new Dictionary<State, Quaternion>(); var bP = new Dictionary<State, Vector3>();
        System.Func<State, Quaternion> BR = null;
        BR = x => { Quaternion q; if (bR.TryGetValue(x, out q)) return q; return bR[x] = (x.up != null ? BR(x.up) : x.parent != null ? x.parent.rotation : Quaternion.identity) * x.bindLocal; };
        System.Func<State, Vector3> BP = null;   // the bone's pivot (a strand root's: as posed, its own rotation does not move it)
        BP = x => { Vector3 p; if (bP.TryGetValue(x, out p)) return p; return bP[x] = mine.Contains(x.up) ? BP(x.up) + BR(x.up) * x.up.off : x.tr.position; };
        int bindMiss = nodeBind ? 0 : 1;
        foreach (var s in mine)
        {
            float[] P = Ps[s]; var seg = Sg[s]; float Ls = s.len;
            var h = new HairArc();
            h.ain = P[0]; h.adc = P[1]; h.ash = P[2]; h.agn = P[3]; h.afo = P[4]; h.afr = (int)P[15]; h.a18 = P[17]; h.aw2 = P[21] != 0f; h.rootW2 = rootW2;
            h.p2c = P[18]; h.p30 = P[19]; h.p34 = P[20];   // the carry (spec_b B: P+0x2c / 0x30 / 0x34, as ArcSwing.InitArcStep)
            h.node = node; h.gi = gi; h.L = Ls;
            Vector3 piv = BP(s), tip = piv + BR(s) * s.off;   // the strand at bind under the posed anchor
            Vector3 d = toB * (tip - node.position); float rr = new Vector2(d.x, d.z).magnitude;   // ebdd0: the XZ distance to the node at bind
            if (h.agn >= 0f) h.agn = rr > 1e-6f ? h.agn / rr : -1f;
            h.nrotB = nodeBind ? nRB : node.rotation; h.bindDirN = (toB * (tip - piv)).normalized;   // ec9d0 +0x158: self - parent at bind (world)
            h.lenMin0 = h.lenMin = P[5] * Ls; h.lenMax = P[6] * Ls;
            float[] mn = { P[7], P[8], P[9] }, mx = { P[10], P[11], P[12] };
            if (lvl > 0)   // ec9d0 (f83e0 level) on cloth-type units
            {
                int sel = (int)((((uint)P[13]) >> 16) & 3u); float[] lim = (sel & 1) != 0 ? mx : mn; int ax = (sel & 2) != 0 ? 2 : 1;
                int dp = 0; for (var x = s; x != null && x.hair && mine.Contains(x); x = x.up) dp++;
                float[] fl = lvl == 1 ? new[] { 0.5f } : lvl == 2 ? new[] { 0.25f, 0.5f } : lvl == 3 ? new[] { 0.125f, 0.25f, 0.5f } : lvl == 4 ? new[] { 0.0625f, 0.125f, 0.25f } : null;
                float gg = lvl == 2 ? 0.5f : lvl == 3 ? 0.25f : lvl == 4 ? 0.125f : 1f;
                if (fl != null && dp >= 1 && dp <= fl.Length) lim[ax] *= fl[dp - 1];
                if (h.agn >= 0f) h.agn *= gg;
                if (lvl == 5) { lim[ax] = 0f; h.adc = -1f; h.agn = -1f; }
            }
            if (mn[0] <= -90f) { int k = ((((uint)P[13]) >> 16) & 2) != 0 ? 2 : 1; float m = Mathf.Min(Mathf.Abs(mn[k]), Mathf.Abs(mx[k])); if (mn[0] < -m) mn[0] = -m; }
            h.lflags = 0;
            for (int a = 0; a < 3; a++)
            {
                if (mn[a] > -90f) { h.lflags |= 1 << (2 * a); h.lmin[a] = ArcSwing.HairBound(a, mn[a]) * Ls; }
                if (mx[a] < 90f) { h.lflags |= 2 << (2 * a); h.lmax[a] = ArcSwing.HairBound(a, mx[a]) * Ls; }
            }
            h.lmin0 = h.lmin; h.lmax0 = h.lmax;
            h.klf = P.Length > 28 && ArcSwing.HairMaskOk(P, P[22] != 0f) ? (P[26] != 0f ? 0x8 : 0) | (P[27] != 0f ? 0x80 : 0) | (P[28] != 0f ? 0x800 : 0) : 0;
            if ((HairDiag & 1) != 0) { h.lflags = 0; h.klf = 0; }
            if ((HairDiag & 2) != 0) h.afr = 0;
            // frames: the bone at its bind down the strand (BR: the posed anchor, then bindLocal; before, the simulated parent
            // bone's rotation entered every bone below the root); the child's bind local (the next sim bone's, else the child transform's)
            Quaternion Fb = BR(s);
            h.offLocal = s.off;
            State cs; h.relBind = byTr.TryGetValue(s.b.child, out cs) ? cs.bindLocal : s.b.child.localRotation;
            h.backLocal = Quaternion.Inverse(h.relBind) * -h.offLocal;
            // Cs: the arcade bone's parent axes, turned so its bind offset lies along this bone's, expressed in the SIFAS frame.
            // The arcade bones at their Build (bind) pose, carried to this frame by the node's turn (toB): Cs does not change
            // when every frame turns together, so the arcade side at bind under the posed node meets the SIFAS strand at bind.
            Transform at = seg.t, ap = at.parent; Quaternion Fa = ap != null ? ap.rotation : Quaternion.identity;
            Vector3 dA = at.position - (ap != null ? ap.position : at.position), dS = Fb * h.offLocal;
            Vector3 atPB, apPB; Quaternion atRB, apRB;
            if (nodeBind && ap != null && arcSw.HairBind(at, out atPB, out atRB) && arcSw.HairBind(ap, out apPB, out apRB))
            { Quaternion fromB = Quaternion.Inverse(toB); Fa = fromB * apRB; dA = fromB * (atPB - apPB); }
            else bindMiss++;
            h.Cs = Quaternion.Inverse(Fb) * (dA.sqrMagnitude > 1e-12f && dS.sqrMagnitude > 1e-12f ? Quaternion.FromToRotation(dA, dS) : Quaternion.identity) * Fa;
            h.coll = (s.b.colliderBits != 0u) || (s.arc != null && s.arc.Length > 0) || (s.extra != null && s.extra.Count > 0);
            h.Reset(s.b.child.rotation);
            s.ah = h; ahAny = true;
            sb.Append(string.Format(IC, "\n     arcade step {0} <- {1}: inertia {2:F3} shape {3:F3} gain/r {4:F3} force {5:F4} frame {6} len {7:F2}..{8:F2} keep {9:X}, axis map turn {10:F1} deg",
                s.b.name, seg.t.name, h.ain, h.ash, h.agn, h.afo, h.afr, P[5], P[6], h.klf, Vector3.Angle(dA, dS)));
        }
        foreach (var s in mine) if (s.up != null && s.up.ah != null && s.up.ah.child == null) s.up.ah.child = s;
        // the parent particle must step first (the arcade's order); the game's bone order is parents first
        int bad = mine.Count(s => s.up != null && s.up.ah != null && states.IndexOf(s.up) > states.IndexOf(s));
        ahStrands++; ahBones += mine.Count;
        sb.Append("\n     arcade step: unit " + bg.unit + " chain " + bc.root.name + ", node " + node.name + " (" + gi + ")" + (lvl >= 0 ? ", level " + lvl : "") + (rootW2 ? ", root w2" : "") + (bad > 0 ? ", " + bad + " bones before their parent" : "")
            + (bindMiss > 0 ? ", " + bindMiss + " bind poses missing (" + (nodeBind ? "arcade bones" : "node") + ": the pose at link used)" : ""));
    }

    // -swingdevlog (measure, test aid): per mapped strand and depth, how far the drawn tip sits from its animated place (the
    // bones at their bind under the strand root's parent), median / p99 / max over the played frames, printed at the end as
    // [SWINGDEV]. The same measure as ArcSwing's [ARCDEV] and notes/arcade_truth/tools/truth_dev.py.
    static readonly bool DevLogOn = ArcDance.Arg("-swingdevlog") != null;
    readonly Dictionary<string, List<float>> devs = new Dictionary<string, List<float>>();
    readonly Dictionary<State, Vector3> devP = new Dictionary<State, Vector3>(); readonly Dictionary<State, Quaternion> devR = new Dictionary<State, Quaternion>();
    void DevAnim(State s, out Vector3 p, out Quaternion q)
    {
        if (devR.TryGetValue(s, out q)) { p = devP[s]; return; }
        if (s.up != null && s.up.devKey != null) { Vector3 pu; Quaternion qu; DevAnim(s.up, out pu, out qu); p = pu + qu * s.up.off; q = qu * s.bindLocal; }
        else { p = s.tr.position; q = (s.parent != null ? s.parent.rotation : Quaternion.identity) * s.bindLocal; }
        devP[s] = p; devR[s] = q;
    }
    void DevLog()
    {
        devP.Clear(); devR.Clear();
        foreach (var s in states)
        {
            if (s.devKey == null || s.skip) continue;
            Vector3 p; Quaternion q; DevAnim(s, out p, out q);
            List<float> l; if (!devs.TryGetValue(s.devKey, out l)) devs[s.devKey] = l = new List<float>();
            l.Add(Vector3.Distance(s.b.child.position, p + q * s.off));
            if (s.up == null || s.up.devKey == null || s.parent == null) continue;
            // the joint: this bone's direction in its parent's frame against its bind direction there (twist-free; a fold shows here)
            float k = Vector3.Angle(s.bindLocal * s.off, Quaternion.Inverse(s.parent.rotation) * (s.b.child.position - s.tr.position));
            float[] kv; if (!kinks.TryGetValue(s.devKey, out kv)) kinks[s.devKey] = kv = new float[4 + 36];
            kv[0]++; kv[1] += k; if (k > kv[2]) { kv[2] = k; kv[3] = director != null ? (float)director.time : 0f; }
            kv[4 + Mathf.Min(35, (int)(k / 5f))]++;   // 5-degree bins
        }
    }
    readonly Dictionary<string, float[]> kinks = new Dictionary<string, float[]>();
    static float KinkQ(float[] kv, float q) { float c = 0f; for (int i = 0; i < 36; i++) { c += kv[4 + i]; if (c >= q * kv[0]) return (i + 1) * 5f; } return 180f; }
    // -swingdevlog: efd10 counts over the song, per member (bone steps on arcade colliders, steps with a hit, a recorded contact,
    // a second pass, an exclusion bit held, a mesh contact that carries the next step)
    int efdN, efdHit, efdRec, efdP2, efdEx, efdCarry; string arcNote;
    void OnDestroy()
    {
        if (DevLogOn && efdN > 0) Debug.Log("[SWINGEFD] " + name + " " + arcNote + ": bone steps " + efdN + ", hit " + efdHit + ", contact " + efdRec + ", pass 2 " + efdP2 + ", exclusion " + efdEx + ", carry " + efdCarry);
        if (!DevLogOn || devs.Count == 0) return;
        var sb = new System.Text.StringBuilder();
        foreach (var kv in devs.OrderBy(x => x.Key, System.StringComparer.Ordinal))
        {
            var v = kv.Value; v.Sort(); int n = v.Count;
            sb.Append(string.Format(System.Globalization.CultureInfo.InvariantCulture, "\n  {0}: n={1} median {2:F1} cm p99 {3:F1} cm max {4:F1} cm", kv.Key, n, v[n / 2] * 100f, v[Mathf.Min(n - 1, 99 * n / 100)] * 100f, v[n - 1] * 100f));
            float[] kk; if (kinks.TryGetValue(kv.Key, out kk) && kk[0] > 0)
                sb.Append(string.Format(System.Globalization.CultureInfo.InvariantCulture, "; joint mean {0:F1} p95 {1:F0} max {2:F1} deg at {3:F2} s, over 30 deg {4:F1}%",
                    kk[1] / kk[0], KinkQ(kk, 0.95f), kk[2], kk[3], 100f * (kk[0] - kk.Skip(4).Take(6).Sum()) / kk[0]));
        }
        Debug.Log("[SWINGDEV] " + name + (ArcHairStep ? " (arcade hair step)" : " (game hair)") + ":" + sb); devs.Clear();
    }

    // CUSTOM (ArcExtra, user bug 3): the skirt against the thighs. A SIFAS skirt is single bones in a ring and the game collides
    // only the hem (the segment between two bone tips) with the leg capsules, so in a kneel or a high knee the raised thigh goes
    // through the middle of a panel (91370 kneel: up to 7.5 cm deep, hem clear). After the body is posed (LateUpdate, after
    // ArcDance -600), the simulation and the game's rotation limits, each skirt bone near a <Side>Leg capsule turns about its root
    // until the skinned vertices it carries (exact linear skinning; below SkirtMinU of the bone, the top sits on the hips) are
    // outside the capsule + SkirtMargin, at most SkirtMaxDeg. Only the drawn pose changes: State.cur (the simulated tip) is left
    // alone, so the next step and the rotation limits run as before and cannot undo or bounce it.
    // Measured on 91370 (c104 Dia 6.5-7 s, c106 Yoshiko 8 s), skirt vertices inside the thigh mesh: the earlier in-step push
    // (the limits after it took back up to 9.9 cm) left 4.6-6.1 cm; this leaves only vertices skinned 100 % to Hips (up to 5 cm,
    // the top of the skirt next to the hip joint), which no skirt bone can move. The bone line alone is not enough: the panel's
    // vertices sit beside it, and most carry 0.57-0.73 skirt bone + Hips, so the bone has to turn depth / weight.
    class Panel { public Transform[] bones; public Matrix4x4[] bind; public Vector3[] v; public int[] bi; public float[] bw, own, rest; public int self; }
    const float SkirtMargin = 0.005f, SkirtMinU = 0.2f, SkirtMinW = 0.25f;
    static float SkirtMaxDeg = -1f;   // 75 by default; TEST -skirtmaxdeg <deg>
    static readonly bool ClearLim = ArcDance.Arg("-skirtclearlim") != "0";
    static readonly int StartSafe = ArcDance.Arg("-skirtstartsafe") == "1" ? 1 : ArcDance.Arg("-skirtstartsafe") == "0" ? 0 : -1;
    void SkirtClear(State s)
    {
        if (ClearLog < 0f) { float d0; ClearLog = float.TryParse(ArcDance.Arg("-skirtclearlog") ?? "", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d0) ? d0 : 0f; }
        if (SkirtMaxDeg < 0f) { float d1; SkirtMaxDeg = float.TryParse(ArcDance.Arg("-skirtmaxdeg") ?? "", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d1) ? d1 : 75f; }
        if (s.panel == null) s.panel = PanelVerts(s);
        var P = s.panel; int n = P.v.Length; if (n == 0) return;
        Vector3 R = s.tr.position; float L = s.len; if (L < 1e-5f) return;
        bool near = false;   // cheap reject: the bone far from both thigh capsules (a panel is narrower than the bone is long)
        foreach (var c in s.legs)
        {
            float u0, v0; Vector3 qa, qc;
            Closest(R, s.b.child.position, Point(c), Point(c.sibling), out u0, out v0, out qa, out qc);
            if (Vector3.Distance(qa, qc) < L + Mathf.Max(c.radius, c.sibling.radius)) near = true;
        }
        if (!near) return;
        Quaternion start = s.tr.rotation; firstWhy = null;
        var M = new Matrix4x4[P.bones.Length];
        for (int pass = 0; pass < 8; pass++)
        {
            for (int k = 0; k < M.Length; k++) M[k] = P.bones[k] != null ? P.bones[k].localToWorldMatrix * P.bind[k] : Matrix4x4.zero;
            Vector3 axis = (s.b.child.position - R).normalized;
            float bestA = 0f; Vector3 bOwn = Vector3.zero, bGoal = Vector3.zero; string why = null;
            for (int i = 0; i < n; i++)
            {
                Vector3 own = M[P.self].MultiplyPoint3x4(P.v[i]);
                if (Vector3.Dot(own - R, axis) < SkirtMinU * L) continue;   // the top of the panel sits on the hips
                Vector3 p = Vector3.zero;
                for (int j = 0; j < 4; j++) { float w = P.bw[i * 4 + j]; if (w > 0f) p += M[P.bi[i * 4 + j]].MultiplyPoint3x4(P.v[i]) * w; }
                for (int li = 0; li < s.legs.Count; li++)
                {
                    var c = s.legs[li];
                    Vector3 C = Point(c), CD = Point(c.sibling) - C; float e = Vector3.Dot(CD, CD); if (e < 1e-9f) continue;
                    float t = Mathf.Clamp01(Vector3.Dot(p - C, CD) / e);
                    Vector3 dv = p - (C + CD * t); float m = dv.magnitude; if (m < 1e-5f) continue;
                    // only what goes deeper than the vertex already sits in the leg capsule in the outfit's bind pose (PanelVerts
                    // rest): a long coat hangs inside the capsule + margin by design (Hanamaru 201073101: B1/C1 turned 30-70 deg on
                    // nearly every frame of 11060, the coat flared out like a bell; standing, it is not in the leg at all)
                    float depth = Radius(c.radius, c.sibling.radius, true, t) + SkirtMargin - m - (P.rest != null ? P.rest[i * s.legs.Count + li] : 0f); if (depth <= 0f) continue;
                    Vector3 goal = own + dv / m * (depth / P.own[i] + 0.001f);   // the bone's share must move depth / ownW
                    float ang = Vector3.Angle(own - R, goal - R);
                    // a vertex the turn cannot clear within SkirtMaxDeg (near the pivot, deep in the thigh) does not drive it: it
                    // only lifted the whole panel to the cap and stayed inside (Riko 310225 on 91380: v near u 0.3, 4-7 cm deep,
                    // wanting ~140 deg on nearly every frame, the skirt held at 75 deg)
                    if (ang + Quaternion.Angle(start, s.tr.rotation) > SkirtMaxDeg) continue;
                    if (ang > bestA) { bestA = ang; bOwn = own; bGoal = goal; if (ClearLog > 0f && pass == 0) why = string.Format(System.Globalization.CultureInfo.InvariantCulture, "v{0} u {1:F2} leg {2} t {3:F2} depth {4:F3} ownW {5:F2} rest {6:F3}", i, Vector3.Dot(own - R, axis) / L, c.name, t, depth, P.own[i], P.rest != null ? P.rest[i * s.legs.Count + li] : 0f); }
                }
            }
            if (why != null) firstWhy = why;
            if (bestA <= 0.01f) break;
            s.tr.rotation = Quaternion.FromToRotation(bOwn - R, bGoal - R) * s.tr.rotation;
        }
        float turned = Quaternion.Angle(start, s.tr.rotation);
        if (turned > SkirtMaxDeg) s.tr.rotation = Quaternion.Slerp(start, s.tr.rotation, SkirtMaxDeg / turned);
        // the drawn turn stays inside the bone's own rotation limits (SwingBone low / highRotationLimit about its base rotation, as
        // the step clamps it): a turn toward the thigh's side went past them (Mari 401082009 on 91380 kneeling: the front panel
        // SkirtA1 turned ~70 deg to her side, far past its y / z limits, a flat block standing out beside her with its black lining
        // showing). -skirtclearlim 0 (A/B): unclamped as before.
        if (ClearLim)
        {
            var e = s.tr.localRotation.eulerAngles; Vector3 lo = s.b.lowRotationLimit, hi = s.b.highRotationLimit;
            if (softOn && s.soft) { lo *= softL; hi *= softL; }
            var lim = new Vector3(Lim(e.x, s.initEuler.x, lo.x, hi.x), Lim(e.y, s.initEuler.y, lo.y, hi.y), Lim(e.z, s.initEuler.z, lo.z, hi.z));
            if (lim != e) s.tr.localRotation = Quaternion.Euler(lim);
        }
        // TEST -skirtclearlog <deg>: every turn above <deg>, with the member and the MV time (which bones this pass moves, how far)
        if (ClearLog > 0f && turned > ClearLog)   // ClearLog is read at the top of SkirtClear
        {
            if (clearDir == null) clearDir = FindFirstObjectByType<UnityEngine.Playables.PlayableDirector>();
            Transform m = s.tr; while (m != null && !m.name.StartsWith("Member", System.StringComparison.Ordinal)) m = m.parent;
            Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[SKIRTCLEAR] {0} {1} t={2:F2} turned {3:F1} first {4}",
                m != null ? m.name : "?", s.tr.name, clearDir != null ? clearDir.time : -1, turned, firstWhy));   // the turn it wanted (before the SkirtMaxDeg cap)
        }
    }
    static float ClearLog = -1f; static UnityEngine.Playables.PlayableDirector clearDir; static string firstWhy;

    // the skin vertices of the drawn mesh with at least SkirtMinW on this skirt bone
    Panel PanelVerts(State s)
    {
        var P = new Panel { v = new Vector3[0] };
        Transform root = s.tr; while (root.parent != null && root.name != "Model") root = root.parent;
        foreach (var smr in root.GetComponentsInChildren<SkinnedMeshRenderer>())   // the drawn mesh (active), not an inactive LOD
        {
            var mesh = smr.sharedMesh; if (mesh == null || !mesh.isReadable) continue;
            int self = System.Array.IndexOf(smr.bones, s.tr); if (self < 0) continue;
            var bw = mesh.boneWeights; var vs = mesh.vertices; if (bw.Length != vs.Length) continue;
            var used = new Dictionary<int, int>(); var vl = new List<Vector3>(); var il = new List<int>(); var wl = new List<float>(); var ol = new List<float>();
            System.Func<int, int> slot = k => { int x; if (!used.TryGetValue(k, out x)) { x = used.Count; used[k] = x; } return x; };
            slot(self);
            for (int i = 0; i < vs.Length; i++)
            {
                var w = bw[i];
                float wt = (w.boneIndex0 == self ? w.weight0 : 0f) + (w.boneIndex1 == self ? w.weight1 : 0f) + (w.boneIndex2 == self ? w.weight2 : 0f) + (w.boneIndex3 == self ? w.weight3 : 0f);
                if (wt < SkirtMinW) continue;
                vl.Add(vs[i]); ol.Add(wt);
                il.Add(slot(w.boneIndex0)); wl.Add(w.weight0); il.Add(slot(w.boneIndex1)); wl.Add(w.weight1);
                il.Add(slot(w.boneIndex2)); wl.Add(w.weight2); il.Add(slot(w.boneIndex3)); wl.Add(w.weight3);
            }
            P.bones = new Transform[used.Count]; P.bind = new Matrix4x4[used.Count];
            foreach (var kv in used) { P.bones[kv.Value] = smr.bones[kv.Key]; P.bind[kv.Value] = mesh.bindposes[kv.Key]; }
            P.self = 0; P.v = vl.ToArray(); P.bi = il.ToArray(); P.bw = wl.ToArray(); P.own = ol.ToArray();
            // bind-pose depth of each vertex in each leg capsule (mesh space: the capsule ends taken through their bone's bind
            // pose; world units through the mesh-to-world scale). A capsule whose bone the mesh does not skin keeps rest 0.
            int L = s.legs.Count; P.rest = new float[P.v.Length * L];
            var M0 = smr.bones[self].localToWorldMatrix * mesh.bindposes[self]; float sc = M0.MultiplyVector(Vector3.right).magnitude;
            System.Func<SwingCollider, Vector3?> bindPt = c =>
            {
                for (var b = c.transform; b != null; b = b.parent)
                {
                    int k = System.Array.IndexOf(smr.bones, b);
                    if (k >= 0) return mesh.bindposes[k].inverse.MultiplyPoint3x4(b.InverseTransformPoint(Point(c)));
                }
                return null;
            };
            for (int li = 0; li < L; li++)
            {
                var c = s.legs[li]; var a = bindPt(c); var b2 = bindPt(c.sibling); if (a == null || b2 == null) continue;
                Vector3 C = a.Value, CD = b2.Value - C; float e = Vector3.Dot(CD, CD); if (e < 1e-12f) continue;
                for (int i = 0; i < P.v.Length; i++)
                {
                    float t = Mathf.Clamp01(Vector3.Dot(P.v[i] - C, CD) / e);
                    float m = (P.v[i] - (C + CD * t)).magnitude * sc;
                    P.rest[i * L + li] = Mathf.Max(0f, Radius(c.radius, c.sibling.radius, true, t) + SkirtMargin - m);
                }
            }
            if (ClearLog > 0f)   // TEST (-skirtclearlog): what the bind measure found per panel
            {
                Transform mm = s.tr; while (mm != null && !mm.name.StartsWith("Member", System.StringComparison.Ordinal)) mm = mm.parent;
                int found = 0; for (int li = 0; li < L; li++) if (bindPt(s.legs[li]) != null && bindPt(s.legs[li].sibling) != null) found++;
                Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[SKIRTCLEAR] panel {0} {1} mesh {2}: {3} verts, {4}/{5} capsules in bind, max rest {6:F3} m, scale {7:F3}",
                    mm != null ? mm.name : "?", s.tr.name, smr.name, P.v.Length, found, L, P.rest.Length > 0 ? P.rest.Max() : 0f, sc));
            }
            break;
        }
        return P;
    }

    // closest points of segments AB and CD: parameters u on AB, v on CD
    static void Closest(Vector3 A, Vector3 B, Vector3 C, Vector3 D, out float u, out float v, out Vector3 qa, out Vector3 qc)
    {
        Vector3 AB = B - A, CD = D - C, r0 = A - C;
        float a = Vector3.Dot(AB, AB), e = Vector3.Dot(CD, CD), bb = Vector3.Dot(AB, CD), cc = Vector3.Dot(AB, r0), dd = Vector3.Dot(CD, r0);
        float den = a * e - bb * bb;
        u = den > 1e-9f ? Mathf.Clamp01((bb * dd - cc * e) / den) : 0f;
        v = e > 1e-9f ? Mathf.Clamp01(Vector3.Dot(CD, A + AB * u - C) / e) : 0f;
        u = a > 1e-9f ? Mathf.Clamp01(Vector3.Dot(AB, C + CD * v - A) / a) : 0f;   // re-project onto AB after clamping v
        qa = A + AB * u; qc = C + CD * v;
    }

    void CapsuleSphere(State s, State sib, SwingCollider c)
    {
        Vector3 A = s.cur, B = sib.cur, AB = B - A, P = Point(c);
        float m = AB.magnitude; if (m < 1e-6f) return;
        float t = Mathf.Clamp01(Vector3.Dot(AB / m, P - A) / m);
        var q = A + AB * t;
        float d = Vector3.Distance(P, q), r = Radius(s.b.radius, sib.b.radius, true, t) + c.radius;
        if (d <= r) Push(s, sib, (q - P).normalized * (r - d), true);
    }

    void CapsuleCapsule(State s, State sib, SwingCollider c)
    {
        Vector3 A = s.cur, AB = sib.cur - A, C = Point(c), CD = Point(c.sibling) - C, r0 = A - C;
        float a = Vector3.Dot(AB, AB), e = Vector3.Dot(CD, CD), bb = Vector3.Dot(AB, CD), cc = Vector3.Dot(AB, r0), dd = Vector3.Dot(CD, r0);
        float den = a * e - bb * bb;
        float sP = den > 1e-9f ? Mathf.Clamp01((bb * dd - cc * e) / den) : 0f;
        float tP = e > 1e-9f ? Mathf.Clamp01(Vector3.Dot(CD, (A + AB * sP) - C) / e) : 0f;
        Vector3 qb = A + AB * sP, qc = C + CD * tP;
        float d = Vector3.Distance(qb, qc);
        // SwingBoneGroupJob 0x2C9AAAC-0x2C9ABC8: the bone radius is sampled at the collider parameter and vice versa
        float r = Radius(s.b.radius, sib.b.radius, true, tP) + Radius(c.radius, c.sibling.radius, true, sP);
        if (d <= r) Push(s, sib, (qb - qc).normalized * (r - d), false);
    }
}
