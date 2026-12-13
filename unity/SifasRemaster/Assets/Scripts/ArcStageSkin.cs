using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

// Skinned stage meshes (switch -arcstage: st003 seagull, st011 / st015 / st105 flags, st014 Box003 / 005), re-skinned on the CPU
// whenever ArcStageShow moves the nodes. The arcade's skinned vertex programs (keys 0x20 / 0x40 / 0x80: 1, 4 or 8 influences)
// read mPallet[256] (cb1 ModelSkinninBuffer, symbols set up in FUN_1402f0450): position = sum w Pallet[i] p, normal by the same
// matrices, then mW (the draw nodes of these meshes are the identity). Pallet[i] = node world x inverse bind (MTXP, as bmar_dump
// skins the characters); the node worlds are ArcStageShow's (motion.pac tracks over the rest TRS), mapped to Unity axes by Mc.
// Data: skin.bin from arc_stage_export.py (raw model-space positions and normals, 8 weights, bone names and inverse binds).
public class ArcStageSkin
{
    class Sk { public string name; public Mesh mesh; public int[] bone; public Matrix4x4[] inv, pal; public Vector3[] p, n, op, on; public float[] w; public byte[] bi; }
    readonly List<Sk> list = new List<Sk>();
    static readonly Matrix4x4 Mc = new Matrix4x4(new Vector4(-1, 0, 0, 0), new Vector4(0, 0, -1, 0), new Vector4(0, 1, 0, 0), new Vector4(0, 0, 0, 1));

    public static ArcStageSkin Load(string path, Transform[] meshT, Dictionary<string, int> nodeIx, Matrix4x4[] restW)
    {
        if (!File.Exists(path)) return null;
        var s = new ArcStageSkin();
        using (var br = new BinaryReader(File.OpenRead(path)))
        {
            if (new string(br.ReadChars(4)) != "ASKN") throw new System.Exception("skin.bin: bad magic");
            int ver = br.ReadInt32(), cnt = br.ReadInt32();
            if (ver != 1) throw new System.Exception("skin.bin: version " + ver);
            for (int e = 0; e < cnt; e++)
            {
                int mi = br.ReadInt32(), nb = br.ReadInt32(), nv = br.ReadInt32();
                var k = new Sk { bone = new int[nb], inv = new Matrix4x4[nb], pal = new Matrix4x4[nb] };
                for (int b = 0; b < nb; b++)
                {
                    var name = System.Text.Encoding.UTF8.GetString(br.ReadBytes(br.ReadInt32()));
                    if (!nodeIx.TryGetValue(name, out k.bone[b])) throw new System.Exception("skin.bin: bone " + name + " not in show.json");
                    var m = new Matrix4x4();
                    for (int r = 0; r < 4; r++) for (int c = 0; c < 4; c++) m[r, c] = br.ReadSingle();
                    k.inv[b] = m;
                }
                k.p = new Vector3[nv]; k.n = new Vector3[nv]; k.op = new Vector3[nv]; k.on = new Vector3[nv]; k.w = new float[nv * 8];
                for (int j = 0; j < nv; j++) k.p[j] = new Vector3(br.ReadSingle(), br.ReadSingle(), br.ReadSingle());
                for (int j = 0; j < nv; j++) k.n[j] = new Vector3(br.ReadSingle(), br.ReadSingle(), br.ReadSingle());
                for (int j = 0; j < nv * 8; j++) k.w[j] = br.ReadSingle();
                k.bi = br.ReadBytes(nv * 8);
                var mf = meshT[mi].GetComponent<MeshFilter>();
                k.mesh = mf.sharedMesh; k.name = meshT[mi].name;
                if (k.mesh.vertexCount != nv) throw new System.Exception("skin.bin: mesh " + k.name + " has " + k.mesh.vertexCount + " vertices, skin " + nv);
                s.list.Add(k);
            }
        }
        // check: skinned at the rest worlds, the exported (rest-baked) vertices come back
        float dev = 0;
        var before = new List<Vector3[]>();
        foreach (var k in s.list) before.Add(k.mesh.vertices);
        s.Apply(restW);
        for (int i = 0; i < s.list.Count; i++) for (int j = 0; j < before[i].Length; j++) dev = Mathf.Max(dev, (before[i][j] - s.list[i].op[j]).magnitude);
        int nvt = 0; foreach (var k in s.list) nvt += k.p.Length;
        Debug.Log(string.Format(CultureInfo.InvariantCulture, "[ARCSTAGE] skin: {0} skinned meshes, {1} vertices; rest check max |d| {2:G3}", s.list.Count, nvt, dev));
        return s;
    }

    public void Apply(Matrix4x4[] curW)
    {
        foreach (var k in list)
        {
            for (int b = 0; b < k.bone.Length; b++) k.pal[b] = Mc * curW[k.bone[b]] * k.inv[b];
            for (int j = 0; j < k.p.Length; j++)
            {
                Vector3 p = Vector3.zero, n = Vector3.zero;
                for (int i = 0; i < 8; i++)
                {
                    float w = k.w[j * 8 + i];
                    if (w == 0) continue;
                    var m = k.pal[k.bi[j * 8 + i]];
                    p += w * m.MultiplyPoint3x4(k.p[j]); n += w * m.MultiplyVector(k.n[j]);
                }
                k.op[j] = p; k.on[j] = n.normalized;
            }
            k.mesh.vertices = k.op; k.mesh.normals = k.on; k.mesh.RecalculateBounds();
        }
    }
}
