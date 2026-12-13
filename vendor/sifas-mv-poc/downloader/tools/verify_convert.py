"""Checks C#-converted bundles with UnityPy 1.10.18 (read-only on the inputs).
Usage: python -I verify_convert.py <raw_lib_dir> <win_lib_dir> <converted_dir>   (files matched by <table>/<hex>.unity3d)
For each converted bundle:
  - every serialized file has target platform 19
  - ASTC textures: now RGBA32, 1 mip, inline; pixels vs UnityPy's own decode of the source ASTC (max abs diff);
    object bytes vs the mvlib/retarget output in library/win (same decode -> should be identical)
  - other textures: format and image bytes unchanged
  - Shaders: no GLES3 platform left; decompressed program blobs + parsed form equal to library/win's (retarget.py)
  - every other object: bytes identical to the source
"""
import glob, os, sys, collections
import lz4.block
import numpy as np
import UnityPy

raw_dir, win_dir, conv_dir = sys.argv[1:4]
ASTC = set(range(48, 60))
tot = collections.Counter(); maxdiff = 0; problems = []


def objs(path):
    env = UnityPy.load(path)
    out, plats = {}, set()
    for f in env.files.values():
        for name, sf in getattr(f, "files", {}).items():
            if hasattr(sf, "objects"):
                plats.add(int(sf.target_platform))
                for pid, o in sf.objects.items():
                    out[(name, pid)] = o
    return out, plats


def shader_norm(t):
    blob = bytes(t["compressedBlob"])
    progs = [lz4.block.decompress(blob[t["offsets"][i]:t["offsets"][i] + t["compressedLengths"][i]], uncompressed_size=t["decompressedLengths"][i])
             for i in range(len(t["platforms"]))]
    t = dict(t)
    for k in ("compressedBlob", "offsets", "compressedLengths"):
        t.pop(k)
    return t, progs


for cf in sorted(glob.glob(conv_dir + "/**/*.unity3d", recursive=True)):
    rel = os.path.relpath(cf, conv_dir)
    src, srcp = objs(os.path.join(raw_dir, rel))
    cnv, cnvp = objs(cf)
    win, _ = objs(os.path.join(win_dir, rel)) if os.path.exists(os.path.join(win_dir, rel)) else ({}, None)
    if cnvp != {19}:
        problems.append(f"{rel}: platforms {cnvp}")
    if set(src) != set(cnv):
        problems.append(f"{rel}: object set differs"); continue
    for key, so in src.items():
        co = cnv[key]
        tn = so.type.name
        if tn == "Texture2D":
            st, ct = so.read(), co.read()
            fmt = int(st.m_TextureFormat)
            if fmt in ASTC:
                tot["astc"] += 1
                if int(ct.m_TextureFormat) != 4 or ct.m_MipCount != 1 or ct.m_StreamData.path:
                    problems.append(f"{rel} {key}: texture header {ct.m_TextureFormat} mips {ct.m_MipCount} stream {ct.m_StreamData.path!r}")
                a = np.asarray(st.image.convert("RGBA"), dtype=np.int16)
                b = np.asarray(ct.image.convert("RGBA"), dtype=np.int16)
                d = int(np.abs(a - b).max()) if a.shape == b.shape else 999
                maxdiff = max(maxdiff, d)
                if d: problems.append(f"{rel} {key}: ASTC pixel max diff {d} ({(a != b).any(axis=2).sum()} px)")
                if key in win:
                    same = win[key].get_raw_data() == co.get_raw_data()
                    tot["astc_obj_identical_to_mvlib" if same else "astc_obj_differs_from_mvlib"] += 1
            else:
                tot["tex_kept"] += 1
                if int(ct.m_TextureFormat) != fmt or so.get_raw_data() != co.get_raw_data():
                    problems.append(f"{rel} {key}: non-ASTC texture changed")
        elif tn == "Shader":
            s = so.read_typetree(); c = co.read_typetree()
            tot["shader"] += 1
            if 9 in c["platforms"]:
                problems.append(f"{rel} {key}: GLES3 still present")
            if key in win:
                w = win[key].read_typetree()
                cn, cp = shader_norm(c); wn, wp = shader_norm(w)
                if cn == wn and cp == wp: tot["shader_equal_to_mvlib"] += 1
                else: problems.append(f"{rel} {key}: shader differs from retarget.py output")
        else:
            tot["other"] += 1
            if so.get_raw_data() != co.get_raw_data():
                problems.append(f"{rel} {key}: {tn} bytes changed")
    tot["bundles"] += 1

print(dict(tot), "ASTC max pixel diff", maxdiff)
for p in problems[:40]:
    print("PROBLEM", p)
print("problems:", len(problems))
