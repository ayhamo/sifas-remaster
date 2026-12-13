// Arcade hand props (fans, towels, whistle, card, mic) in the arcade dance: props_<music>.txt and its .arch files in the dance
// folder (tools/arcade/batch/arc_props.py). The arcade attaches them with its accessory commands 24-29 (ll3.exe 0x1400c7100,
// arc_props.py has the trace): a model on a body node (right / left hand, Nozomi's right middle finger) at a local pose, with the
// prop's own motion on the dance clock (fan opening, towel swing, whistle scale), until a detach or a re-attach to the other hand.
// Here each span of the file shows one prop instance under:
//   - the HD outfit's own node of that name (ArcHd: a child "ArcHD_*" of the slot), the arcade skeleton itself, local pose as is;
//   - else the SIFAS bone of that name without "Bip001_", through a frame object that turns the arcade node frame into the SIFAS
//     bone's (node-local direction to the first child bone or from the parent, and the palm side Index1 -> Pinky1, from the file's
//     "node" lines) and scales arcade metres by the member's hips-height scale (ArcDance Member.scale).
// State is a function of the dance frame only (correct on seek). The fan swing trails (commands 26-28: "trail", "trailfile",
// "trailtex" lines) are drawn by ArcPropsTrail.cs. A prop with physics (an acc "dyn" record, the 0540 mic's fur: <key>/phys.json)
// swings through ArcSwing, as the exe builds it with the outfits' unit builder (Swing below).
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.Playables;

public partial class ArcDance
{
    // called at the end of Attach (after HideHandProps, so the props are not taken for SIFAS hand mics)
    void AttachProps(Dictionary<int, Transform> memberRoots)
    {
        var dir = DanceDir; if (string.IsNullOrEmpty(dir)) return;
        var who = new List<ArcProps.Who>();
        foreach (var m in members) { Transform r; if (memberRoots.TryGetValue(m.slot, out r) && r != null) who.Add(new ArcProps.Who { id = m.id, root = r, scale = m.scale }); }
        ArcProps.Attach(gameObject, director, dir, who);
    }
}

[DefaultExecutionOrder(-400)]   // after ArcDance (-600) / ArcHd (-590) / SwingSim (-500): only the props' own nodes are posed here
public partial class ArcProps : MonoBehaviour
{
    public class Who { public int id; public Transform root; public float scale; }
    class NodeFrame { public string child; public Vector3 c, p, s; }
    class Span { public int slot, f0, f1; public string key, node; public Vector3 pos; public Quaternion rot; }
    class Model
    {
        public string[] names; public int[] par; public Vector3[] p, s; public Quaternion[] q;
        public Texture2D[] tex; public Mesh[] mesh; public int[] meshNode, meshCol; public int[][] bones;
        public int frames; public float fps; public int[] an, anPos, anScl; public short[] aq; public float[] ap, asc; public int nPos, nScl;
    }
    class Inst { public Model mdl; public Transform root; public Transform[] nodes; public bool on; public int slot; public string key; public ArcSwing swing; }
    class Mem
    {
        public Who who; public List<Span> spans = new List<Span>(); public Dictionary<string, NodeFrame> frames = new Dictionary<string, NodeFrame>();
        public Dictionary<string, Inst> inst = new Dictionary<string, Inst>(); public Transform hd; public bool hdChecked;
        public Dictionary<string, Transform> anchors = new Dictionary<string, Transform>(); public List<GameObject> made = new List<GameObject>();
        public HashSet<string> noAnchor = new HashSet<string>();   // nodes Anchor failed on (logged once), cleared with anchors on an outfit change
        public Material mat; public Color? col; public int layer;
        public Dictionary<Mesh, Mesh> colMesh = new Dictionary<Mesh, Mesh>();   // a model's mesh -> this member's copy with her outline colour
        public readonly Dictionary<int, Span> want = new Dictionary<int, Span>();   // LateUpdate scratch: slot -> span at this frame
        public Dictionary<int, Trail> trails = new Dictionary<int, Trail>();   // slot -> swing trail (ArcPropsTrail.cs)
    }

    PlayableDirector director;
    string dir;
    readonly List<Mem> mems = new List<Mem>();
    readonly Dictionary<string, string> files = new Dictionary<string, string>();
    readonly Dictionary<string, Model> models = new Dictionary<string, Model>();
    readonly List<Object> assets = new List<Object>();

    public static void Attach(GameObject host, PlayableDirector director, string dir, List<Who> who)
    {
        var f = Directory.GetFiles(dir, "props_*.txt").FirstOrDefault(); if (f == null) return;
        var c = host.AddComponent<ArcProps>(); c.director = director; c.dir = dir;
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        System.Func<string, float> F = x => float.Parse(x, ci);
        int nSpan = 0;
        try
        {
            var byId = new Dictionary<int, Mem>();
            foreach (var w in who) if (!byId.ContainsKey(w.id)) { var m = new Mem { who = w }; byId[w.id] = m; c.mems.Add(m); }
            foreach (var raw in File.ReadAllLines(f))
            {
                var t = raw.Split(new[] { ' ' }, System.StringSplitOptions.RemoveEmptyEntries);
                if (t.Length == 0 || t[0].StartsWith("#")) continue;
                Mem m;
                if (t[0] == "prop") c.files[t[1]] = t[2];
                else if (t[0] == "node" && byId.TryGetValue(int.Parse(t[1]), out m))
                    m.frames[t[2]] = new NodeFrame { child = t[3], c = new Vector3(F(t[4]), F(t[5]), F(t[6])), p = new Vector3(F(t[7]), F(t[8]), F(t[9])), s = new Vector3(F(t[10]), F(t[11]), F(t[12])) };
                else if (t[0] == "trailtex") c.trailTexFile[int.Parse(t[1])] = t[2];
                else if (t[0] == "trailfile" && byId.TryGetValue(int.Parse(t[1]), out m)) TrailOf(m, int.Parse(t[2])).file = t[3];
                else if (t[0] == "trail" && byId.TryGetValue(int.Parse(t[1]), out m))
                    TrailOf(m, int.Parse(t[2])).ev.Add(new TrailEv { f = int.Parse(t[3]), cmd = int.Parse(t[4]), b = Hex(t[5]) });
                else if (t[0] == "span" && byId.TryGetValue(int.Parse(t[1]), out m))
                {
                    m.spans.Add(new Span { slot = int.Parse(t[2]), f0 = int.Parse(t[3]), f1 = int.Parse(t[4]), key = t[5], node = t[6],
                        pos = new Vector3(F(t[7]), F(t[8]), F(t[9])), rot = new Quaternion(F(t[10]), F(t[11]), F(t[12]), F(t[13])) });
                    nSpan++;
                }
            }
        }
        catch (System.Exception e) { Debug.LogError("[ARCPROP] " + f + " not read (" + e.Message + "): no props"); Destroy(c); return; }
        c.mems.RemoveAll(m => m.spans.Count == 0);
        Debug.Log("[ARCPROP] " + Path.GetFileName(f) + ": " + c.files.Count + " props, " + nSpan + " spans, " + c.mems.Count + " members with props");
        if (c.mems.Count == 0) Destroy(c);
    }

    static string S(BinaryReader r) { return new string(r.ReadChars(r.ReadByte())); }
    static Vector3 V(BinaryReader r) { return new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()); }

    Model Load(string key)
    {
        Model md; if (models.TryGetValue(key, out md)) return md;
        models[key] = null;   // a failed load is not retried every frame
        string fn; if (!files.TryGetValue(key, out fn)) { Debug.LogError("[ARCPROP] no prop line for " + key); return null; }
        var path = Path.Combine(dir, fn);
        int made0 = assets.Count;   // every texture / mesh made below goes into assets at once: a failed load destroys them again
        try
        {
            using (var r = new BinaryReader(PackedFile.OpenRead(path), System.Text.Encoding.ASCII))
            {
                int ver = new string(r.ReadChars(4)) == "ARCH" ? r.ReadInt32() : 0;
                if (ver != 1 && ver != 3) { Debug.LogError("[ARCPROP] bad file " + path); return null; }
                md = new Model();
                int nn = r.ReadInt32();
                md.names = new string[nn]; md.par = new int[nn]; md.p = new Vector3[nn]; md.q = new Quaternion[nn]; md.s = new Vector3[nn];
                for (int i = 0; i < nn; i++)
                {
                    md.names[i] = S(r); md.par[i] = r.ReadInt32(); md.p[i] = V(r);
                    md.q[i] = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle()); md.s[i] = V(r);
                    // Build makes the nodes in file order under their parent: a parent must come before its child
                    if (md.par[i] < -1 || md.par[i] >= i) throw new IOException("node " + i + " has parent " + md.par[i]);
                }
                int nt = r.ReadInt32(); md.tex = new Texture2D[nt];
                for (int i = 0; i < nt; i++)
                {
                    var tp = Path.Combine(dir, S(r));
                    var tx = new Texture2D(2, 2, TextureFormat.RGBA32, true); assets.Add(tx);
                    if (!tx.LoadImage(PackedFile.ReadAllBytes(tp), true)) { Debug.LogError("[ARCPROP] texture " + tp + " not decoded"); assets.Remove(tx); Destroy(tx); tx = null; }
                    else tx.name = Path.GetFileNameWithoutExtension(tp);
                    md.tex[i] = tx;
                }
                int nm = r.ReadInt32();
                md.mesh = new Mesh[nm]; md.meshNode = new int[nm]; md.meshCol = new int[nm]; md.bones = new int[nm][];
                for (int i = 0; i < nm; i++)
                {
                    var mesh = new Mesh { name = S(r) }; assets.Add(mesh);
                    md.meshCol[i] = r.ReadInt32(); r.ReadInt32(); md.meshNode[i] = r.ReadInt32(); int nv = r.ReadInt32(), ni = r.ReadInt32();
                    if (md.meshNode[i] < -1 || md.meshNode[i] >= nn) throw new IOException("mesh " + i + " on node " + md.meshNode[i] + " of " + nn);
                    if (ver >= 2) r.ReadInt32();   // part
                    var v = new Vector3[nv]; var n = new Vector3[nv]; var uv = new Vector2[nv]; var tri = new int[ni];
                    for (int k = 0; k < nv; k++) v[k] = V(r);
                    for (int k = 0; k < nv; k++) n[k] = V(r);
                    for (int k = 0; k < nv; k++) uv[k] = new Vector2(r.ReadSingle(), r.ReadSingle());
                    for (int k = 0; k < ni; k++) { tri[k] = r.ReadInt32(); if ((uint)tri[k] >= (uint)nv) throw new IOException("mesh " + i + ": index " + tri[k] + " of " + nv + " vertices"); }
                    if (ver >= 2 && r.ReadInt32() != 0) throw new IOException("morph targets in a prop");
                    mesh.SetVertices(v); mesh.SetNormals(n); mesh.SetUVs(0, uv); mesh.SetIndices(tri, MeshTopology.Triangles, 0, false);
                    if (md.meshNode[i] < 0)
                    {
                        int nb = r.ReadInt32(); md.bones[i] = new int[nb];
                        for (int k = 0; k < nb; k++) { md.bones[i][k] = r.ReadInt32(); if ((uint)md.bones[i][k] >= (uint)nn) throw new IOException("mesh " + i + ": bone node " + md.bones[i][k] + " of " + nn); }
                        var bp = new Matrix4x4[nb];
                        for (int k = 0; k < nb; k++) { var m = new Matrix4x4(); for (int e = 0; e < 16; e++) m[e / 4, e % 4] = r.ReadSingle(); bp[k] = m; }
                        var ji = new int[nv * 4]; for (int k = 0; k < nv * 4; k++) { ji[k] = r.ReadInt32(); if ((uint)ji[k] >= (uint)nb) throw new IOException("mesh " + i + ": joint " + ji[k] + " of " + nb); }
                        var wi = new float[nv * 4]; for (int k = 0; k < nv * 4; k++) wi[k] = r.ReadSingle();
                        var bw = new BoneWeight[nv];
                        for (int k = 0; k < nv; k++)
                            bw[k] = new BoneWeight { boneIndex0 = ji[k * 4], boneIndex1 = ji[k * 4 + 1], boneIndex2 = ji[k * 4 + 2], boneIndex3 = ji[k * 4 + 3],
                                                     weight0 = wi[k * 4], weight1 = wi[k * 4 + 1], weight2 = wi[k * 4 + 2], weight3 = wi[k * 4 + 3] };
                        mesh.boneWeights = bw; mesh.bindposes = bp;
                    }
                    mesh.RecalculateBounds(); mesh.UploadMeshData(false);
                    md.mesh[i] = mesh;
                }
                md.frames = r.ReadInt32(); md.fps = r.ReadSingle(); int na = r.ReadInt32();
                if (float.IsNaN(md.fps) || float.IsInfinity(md.fps)) throw new IOException("motion at " + md.fps + " fps");   // Pose would index frame int.MinValue
                md.an = new int[na]; md.anPos = new int[na]; md.anScl = new int[na];
                for (int i = 0; i < na; i++)
                {
                    md.an[i] = r.ReadInt32(); md.anPos[i] = r.ReadByte() != 0 ? md.nPos++ : -1; md.anScl[i] = -1;
                    if ((uint)md.an[i] >= (uint)nn) throw new IOException("motion row " + i + " on node " + md.an[i] + " of " + nn);
                }
                md.aq = new short[md.frames * na * 4]; var qb = r.ReadBytes(md.aq.Length * 2); System.Buffer.BlockCopy(qb, 0, md.aq, 0, qb.Length);
                md.ap = new float[md.frames * md.nPos * 3]; var pb = r.ReadBytes(md.ap.Length * 4); System.Buffer.BlockCopy(pb, 0, md.ap, 0, pb.Length);
                bool cut = qb.Length != md.aq.Length * 2 || pb.Length != md.ap.Length * 4;
                if (ver >= 3 && !cut)
                {
                    md.nScl = r.ReadInt32(); if (md.nScl < 0 || md.nScl > na) throw new IOException(md.nScl + " scale rows for " + na + " motion rows");
                    for (int i = 0; i < md.nScl; i++)
                    {
                        int row = r.ReadInt32();
                        if ((uint)row >= (uint)na || md.anScl[row] >= 0) throw new IOException("scale row " + i + " on motion row " + row + " of " + na);
                        md.anScl[row] = i;
                    }
                    md.asc = new float[md.frames * md.nScl * 3]; var sb = r.ReadBytes(md.asc.Length * 4); System.Buffer.BlockCopy(sb, 0, md.asc, 0, sb.Length);
                    cut = sb.Length != md.asc.Length * 4;   // a cut scale block used to leave zeros: the scaled nodes went to scale 0
                }
                if (cut) throw new IOException("truncated motion");
                Debug.Log("[ARCPROP] " + fn + ": " + nn + " nodes, " + nm + " meshes, " + nt + " textures, motion " + md.frames + " frames x " + na + " nodes (" + md.nPos + " position, " + md.nScl + " scale)");
            }
        }
        catch (System.Exception e)
        {
            Debug.LogError("[ARCPROP] " + path + " not loaded (" + e.GetType().Name + ": " + e.Message + ")");
            for (int i = made0; i < assets.Count; i++) if (assets[i] != null) Destroy(assets[i]);   // this model's textures and meshes
            assets.RemoveRange(made0, assets.Count - made0);
            return null;
        }
        models[key] = md;
        return md;
    }

    // the member's SIFAS Body material and outline colour (as ArcHd gives its arcade meshes: the body mesh's mean vertex colour, blue 1)
    void Look(Mem m)
    {
        if (m.mat != null) return;
        var body = m.who.root.GetComponentsInChildren<SkinnedMeshRenderer>(true).FirstOrDefault(x => x.name == "Body");
        if (body == null) { Debug.LogError("[ARCPROP] member " + m.who.id + ": no Body renderer, props without the member material"); m.mat = new Material(Shader.Find("Unlit/Texture")); assets.Add(m.mat); return; }
        m.mat = body.sharedMaterial; m.layer = body.gameObject.layer;
        var me = body.sharedMesh;
        if (me != null && me.isReadable) { var c = me.colors; if (c != null && c.Length > 0) { double rs = 0, gs = 0; foreach (var x in c) { rs += x.r; gs += x.g; } m.col = new Color((float)(rs / c.Length), (float)(gs / c.Length), 1f, 1f); } }
    }

    // The model (and its meshes) is shared by every member holding that prop; the outline colour is the member's own, so a member
    // with a colour draws her own copy of the mesh with it (made once per member and mesh), the model's mesh stays without
    // colours (before, the first member to build a prop wrote hers into the shared mesh and every later member drew with it).
    Mesh MeshFor(Mem m, Mesh src)
    {
        if (!m.col.HasValue) return src;
        Mesh c; if (m.colMesh.TryGetValue(src, out c) && c != null) return c;
        c = Instantiate(src); c.name = src.name; assets.Add(c);
        var cols = new Color[c.vertexCount]; for (int k = 0; k < cols.Length; k++) cols[k] = m.col.Value;
        c.SetColors(cols); c.UploadMeshData(false);
        m.colMesh[src] = c;
        return c;
    }

    Inst Build(Mem m, string key)
    {
        var md = Load(key); if (md == null) return null;
        Look(m);
        var it = new Inst { mdl = md, root = new GameObject("ArcProp_" + key).transform, nodes = new Transform[md.names.Length] };
        for (int i = 0; i < md.names.Length; i++)
        {
            var t = new GameObject(md.names[i]).transform;
            t.SetParent(md.par[i] < 0 ? it.root : it.nodes[md.par[i]], false);
            t.localPosition = md.p[i]; t.localRotation = md.q[i]; t.localScale = md.s[i];
            it.nodes[i] = t;
        }
        for (int i = 0; i < md.mesh.Length; i++)
        {
            var mesh = MeshFor(m, md.mesh[i]);
            var go = new GameObject(mesh.name); go.layer = m.layer;
            Renderer rend;
            if (md.meshNode[i] < 0)
            {
                go.transform.SetParent(it.root, false);
                var smr = go.AddComponent<SkinnedMeshRenderer>();
                smr.bones = md.bones[i].Select(b => it.nodes[b]).ToArray(); smr.rootBone = it.root; smr.sharedMesh = mesh;
                smr.quality = SkinQuality.Bone4; smr.updateWhenOffscreen = true; rend = smr;
            }
            else
            {
                go.transform.SetParent(it.nodes[md.meshNode[i]], false);
                go.AddComponent<MeshFilter>().sharedMesh = mesh; rend = go.AddComponent<MeshRenderer>();
            }
            rend.sharedMaterial = m.mat;
            int col = md.meshCol[i];
            if (col >= 0 && col < md.tex.Length && md.tex[col] != null)
            {
                var mpb = new MaterialPropertyBlock();
                mpb.SetTexture("_MainTex", md.tex[col]); mpb.SetVector("_MainTex_ST", new Vector4(1, 1, 0, 0));
                if (m.mat != null && m.mat.HasProperty("_RimlightTex")) mpb.SetTexture("_RimlightTex", Texture2D.whiteTexture);   // as ArcHd: no rim mask
                rend.SetPropertyBlock(mpb);
            }
        }
        it.root.gameObject.SetActive(false);
        return it;
    }

    static Transform Find(Transform root, string name, Transform skip)
    {
        foreach (var t in root.GetComponentsInChildren<Transform>(true)) if (t.name == name && (skip == null || !t.IsChildOf(skip))) return t;
        return null;
    }

    // where a prop on this arcade node goes: the HD outfit's node, else a frame object under the SIFAS bone
    Transform Anchor(Mem m, string node)
    {
        Transform a;
        if (m.anchors.TryGetValue(node, out a) && a != null) return a;
        if (m.noAnchor.Contains(node)) return null;   // failed before on this skeleton: no search and no error line every frame
        if (m.hd != null && (a = Find(m.hd, node, null)) != null) { m.anchors[node] = a; return a; }
        string sn = node.StartsWith("Bip001_") ? node.Substring(7) : node;
        var bone = Find(m.who.root, sn, m.hd);
        NodeFrame fr;
        if (bone == null || !m.frames.TryGetValue(node, out fr)) { Debug.LogError("[ARCPROP] member " + m.who.id + ": no SIFAS bone " + sn + " / frame line for " + node); m.noAnchor.Add(node); return null; }
        string side = node.Contains("Left") ? "Left" : "Right";
        var i1 = Find(m.who.root, side + "HandIndex1", m.hd); var p1 = Find(m.who.root, side + "HandPinky1", m.hd);
        Transform ch = fr.child != "-" ? Find(bone, fr.child.StartsWith("Bip001_") ? fr.child.Substring(7) : fr.child, null) : null;
        Vector3 cs, ca;
        if (ch != null) { cs = bone.InverseTransformDirection(ch.position - bone.position); ca = fr.c; }
        else { cs = bone.InverseTransformDirection(bone.position - bone.parent.position); ca = fr.p; }
        if (i1 == null || p1 == null || cs.sqrMagnitude < 1e-12f) { Debug.LogError("[ARCPROP] member " + m.who.id + ": no palm frame for " + sn); m.noAnchor.Add(node); return null; }
        var ss = bone.InverseTransformDirection(p1.position - i1.position);
        var C = Quaternion.LookRotation(cs, ss) * Quaternion.Inverse(Quaternion.LookRotation(ca, fr.s));
        var ls = bone.lossyScale; float k = m.who.scale / Mathf.Max(1e-6f, (Mathf.Abs(ls.x) + Mathf.Abs(ls.y) + Mathf.Abs(ls.z)) / 3f);
        var go = new GameObject("ArcPropFrame_" + node); m.made.Add(go);
        go.transform.SetParent(bone, false); go.transform.localPosition = Vector3.zero; go.transform.localRotation = C; go.transform.localScale = Vector3.one * k;
        Debug.Log("[ARCPROP] member " + m.who.id + ": " + node + " on SIFAS " + sn + " (" + (ch != null ? "child " + ch.name : "parent") + " frame, turn " +
            Quaternion.Angle(Quaternion.identity, C).ToString("F1") + " deg, scale " + k.ToString("F4") + ")");
        m.anchors[node] = go.transform;
        return go.transform;
    }

    void LateUpdate()
    {
        if (director == null) return;
        double clock = director.time + ArcDance.Offset;
        double fr = clock * 60.0;   // the accessory commands' frames: the dance clock at 60 fps
        foreach (var m in mems)
        {
            if (m.who.root == null) continue;
            // the HD outfit's skeleton when the slot has one (built after the dance, rebuilt on an outfit change)
            Transform hd = null;
            foreach (Transform c in m.who.root) if (c.name.StartsWith("ArcHD_") && c.gameObject.activeInHierarchy) { hd = c; break; }
            if (hd != m.hd || !m.hdChecked)
            {
                m.hd = hd; m.hdChecked = true; m.anchors.Clear(); m.noAnchor.Clear();
                // its nodes go with the old frames; a prop held right now is moved onto the new frame below on this same frame
                // (before the old frame is destroyed), so it is marked off here: the re-attach builds its physics again
                foreach (var it in m.inst.Values) if (it != null) { Unswing(it); it.on = false; }
                foreach (var g in m.made) if (g != null) Destroy(g);
                m.made.Clear();
                Debug.Log("[ARCPROP] member " + m.who.id + ": props on " + (hd != null ? "the HD outfit " + hd.name : "the SIFAS skeleton"));
            }
            var want = m.want; want.Clear();   // slot -> the span holding it at this frame (spans are few)
            foreach (var sp in m.spans) if (fr >= sp.f0 && fr < sp.f1) want[sp.slot] = sp;
            foreach (var it in m.inst.Values)
            {
                if (it == null || it.root == null || !it.on) continue;
                Span sp; if (!want.TryGetValue(it.slot, out sp) || sp.key != it.key) { it.root.gameObject.SetActive(false); it.on = false; Unswing(it); }
            }
            foreach (var kv in want)
            {
                var sp = kv.Value; string ik = sp.slot + ":" + sp.key;
                Inst it;
                if (!m.inst.TryGetValue(ik, out it) || (it != null && it.root == null))   // (destroyed with an old outfit's node: again)
                { if (it != null) Unswing(it); it = Build(m, sp.key); if (it != null) { it.slot = sp.slot; it.key = sp.key; } m.inst[ik] = it; }
                if (it == null) continue;
                var a = Anchor(m, sp.node); if (a == null) continue;
                if (it.root.parent != a) it.root.SetParent(a, false);
                it.root.localPosition = sp.pos; it.root.localRotation = sp.rot; it.root.localScale = Vector3.one;
                if (!it.on) { it.root.gameObject.SetActive(true); it.on = true; Swing(m, it); }
                Pose(it, clock);
            }
            foreach (var tr in m.trails.Values)
            {
                Span sp; Inst it = null;
                if (want.TryGetValue(tr.slot, out sp)) m.inst.TryGetValue(sp.slot + ":" + sp.key, out it);
                DrawTrail(m, tr, it != null && it.on ? it : null, fr);
            }
        }
    }

    // the prop's own physics (an acc "dyn" record, the 0540 mic's fur): ll3.exe 0x1400c66e0 hands it with the model to f49e0 ->
    // f5bb0 -> f5670, the unit builder of the outfits' physics, in the member's physics list; here the prop's nodes go to
    // ArcSwing with <key>/phys.json (arc_props.py). Built on each attach (the exe builds it in the attach and frees it with the
    // prop), so a seek or a new span starts from the prop's bind pose; ArcSwing resets on a seek itself.
    void Swing(Mem m, Inst it)
    {
        var pd = Path.Combine(dir, it.key);
        if (it.swing != null || !File.Exists(Path.Combine(pd, "phys.json"))) return;
        var had = new HashSet<ArcSwing>(gameObject.GetComponents<ArcSwing>());
        ArcSwing.Attach(gameObject, director, it.root, it.nodes, pd, false, it.slot, m.who.id);
        it.swing = gameObject.GetComponents<ArcSwing>().FirstOrDefault(s => !had.Contains(s));
        Debug.Log("[ARCPROP] member " + m.who.id + ": " + it.key + " physics " + (it.swing != null ? "on (ArcSwing)" : "not built (ArcSwing log above)"));
    }
    static void Unswing(Inst it) { if (it.swing != null) { it.swing.enabled = false; Destroy(it.swing); } it.swing = null; }   // disabled now: off ArcSwing's live list before its next step

    static void Pose(Inst it, double clock)
    {
        var md = it.mdl; int na = md.an.Length; if (na == 0 || md.frames <= 0) return;
        double f = clock * md.fps; if (f < 0) f = 0; if (f > md.frames - 1) f = md.frames - 1;
        int i0 = (int)f, i1 = Mathf.Min(i0 + 1, md.frames - 1); float a = (float)(f - i0);
        const float S = 1f / 32767f;
        for (int k = 0; k < na; k++)
        {
            var t = it.nodes[md.an[k]];
            int o0 = (i0 * na + k) * 4, o1 = (i1 * na + k) * 4;
            var q0 = new Quaternion(md.aq[o0] * S, md.aq[o0 + 1] * S, md.aq[o0 + 2] * S, md.aq[o0 + 3] * S);
            var q1 = new Quaternion(md.aq[o1] * S, md.aq[o1 + 1] * S, md.aq[o1 + 2] * S, md.aq[o1 + 3] * S);
            t.localRotation = Quaternion.Slerp(q0.normalized, q1.normalized, a);
            int pi = md.anPos[k];
            if (pi >= 0) { int p0 = (i0 * md.nPos + pi) * 3, p1 = (i1 * md.nPos + pi) * 3; t.localPosition = Vector3.Lerp(new Vector3(md.ap[p0], md.ap[p0 + 1], md.ap[p0 + 2]), new Vector3(md.ap[p1], md.ap[p1 + 1], md.ap[p1 + 2]), a); }
            int si = md.anScl[k];
            if (si >= 0) { int s0 = (i0 * md.nScl + si) * 3, s1 = (i1 * md.nScl + si) * 3; t.localScale = Vector3.Lerp(new Vector3(md.asc[s0], md.asc[s0 + 1], md.asc[s0 + 2]), new Vector3(md.asc[s1], md.asc[s1 + 1], md.asc[s1 + 2]), a); }
        }
    }

    void OnDestroy()
    {
        foreach (var m in mems) { foreach (var kv in m.inst) if (kv.Value != null) Unswing(kv.Value); foreach (var kv in m.inst) if (kv.Value != null && kv.Value.root != null) Destroy(kv.Value.root.gameObject); foreach (var g in m.made) if (g != null) Destroy(g); }
        foreach (var o in assets) if (o != null) Destroy(o);
    }
}
