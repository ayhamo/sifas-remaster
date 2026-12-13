"""Arcade outline colours for an exported outfit (outline_fix.md, -arcoutline): writes <outfit dir>/vcol.bin with the arcade's own
u8x4 vertex colour of every mesh in the outfit's .arch, in .arch order. The arcade outline shader (outline.pac, program set
"outline_3") takes its line colour from COLOR.rgb and its width weight from COLOR.a; hd_export.py keeps the arcade vertex order
1:1 (only triangles are re-wound), so the stream is copied as is. Meshes are matched by name and vertex count.

File: "AVC1" i32 version 1, i32 mesh count, per .arch mesh: u8 name length + ascii name, i32 vertex count (0 = no match:
no colours), then count x RGBA8.
usage (host venv via tools/pyhost/hostrun.py, --map as batch/out_vcol.sh: /g game, /t tools, /dc dance_camera, /deps=):
  out_vcol.py <arcade char, e.g. c02> <series, e.g. d031> <outfit dir with c<id>_<series>.arch>
"""
import os, struct, sys
sys.path[:0] = ["/deps", "/t", "/dc"]
import numpy as np
import export_arc as E
from bmar_dump import parse, layout
# installed outfit folders hold packed files (SZPK, tools/arcade/szpack.py): read_bytes gives the plain .arch either way
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "..", "..", "tools", "arcade"))
from szpack import read_bytes  # noqa: E402


def arch_meshes(fn):
    b = read_bytes(fn); o = [4]
    if b[:4] != b"ARCH": raise ValueError(f"{fn}: not an .arch (magic {b[:4]!r})")
    def i(n=1):
        v = struct.unpack_from(f"<{n}i", b, o[0]); o[0] += 4 * n; return v if n > 1 else v[0]
    def s():
        n = b[o[0]]; v = b[o[0] + 1:o[0] + 1 + n].decode(); o[0] += 1 + n; return v
    def skip(nbytes): o[0] += nbytes
    ver = i()
    for _ in range(i()): s(); i(); skip(40)
    for _ in range(i()): s()
    out = []
    for _ in range(i()):
        name = s(); col, sdw, node, nv, ni = i(5)
        if ver >= 2: i()
        skip(nv * 32 + ni * 4)
        for _ in range(i() if ver >= 2 else 0): s(); skip(nv * 24)
        if node < 0:
            nb = i(); skip(nb * 4 + nb * 64 + nv * 32)
        out.append((name, nv))
    return out


cc, ser, d = sys.argv[1], sys.argv[2], sys.argv[3]
arch = [f for f in os.listdir(d) if f.endswith(".arch")]
assert len(arch) == 1, arch
_n, b = E.find(f"/g/chr/{cc}/{ser}/{ser}.pac", "mdl")
m = parse(b)
cols = {}
for _node, mi, _mat in m["draws"]:
    me = m["meshes"][mi]; lay = layout(me["fmt"], me["extra4"])
    if "color" not in lay: continue
    vb = np.frombuffer(me["vb"], np.uint8).reshape(me["nvtx"], me["stride"])
    cols.setdefault((me["name"], me["nvtx"]), np.ascontiguousarray(vb[:, lay["color"]:lay["color"] + 4]))
res = bytearray(b"AVC1" + struct.pack("<i", 1))
ms = arch_meshes(os.path.join(d, arch[0]))
res += struct.pack("<i", len(ms))
miss = 0
for name, nv in ms:
    c = cols.get((name, nv))
    nb = name.encode()
    res += struct.pack("<B", len(nb)) + nb
    if c is None:
        miss += 1; res += struct.pack("<i", 0); print("  no colour", name, nv); continue
    res += struct.pack("<i", nv) + c.tobytes()
    u = np.unique(c, axis=0)
    print(f"  {name:34} {nv:6} vtx, {len(u)} colours, first {tuple(int(x) for x in u[0])}")
open(os.path.join(d, "vcol.bin"), "wb").write(res)
print(f"{os.path.basename(d)} vcol.bin: {len(ms)} meshes, {miss} without colour")
