"""Bake SIFAS stage effect geometry + motion for the postfx d3d11 hook (postfx/postfx.cpp, ANALYSIS.md "Hook route").
The hook draws each group in arcade stage space (Z up) with the game's camera and depth, additive, on the song clock.

Lasers: the 12 laser groups (scratch/wb/props/props.json laser_NN, Unity space) with their slot node tracks and
visibility (stage_port/sifas_data/scenes/so1060_nodes.json, SIFAS time, arcade space).
Light rigs (optional LIT.json from sifas_litbake.py): local-space quads, full world keys, colour keys, axis billboard.

usage: python sifas_fxbake.py PROPS.json LAYOUT.json NODES.json TEX_DIR LASER_TEX OUT.bin [OFFSET] [LIT.json]
File (little endian): "PFX2", u32 ntex, per texture: u32 w, h, w*h u8 luminance; u32 groups; per group: u32 nv, ni,
nT, nR, nS, nV, nC, tex, flags (1 axis billboard around local Z, 2 laser gain); f32 rgba; nv x (x y z u v); ni x u32;
nT x (t x y z); nR x (t x y z w); nS x (t x y z); nV x (t v); nC x (t r g b).
"""
import json, os, struct, sys
from PIL import Image

LASER_RGBA = (0.3, 1.0, 1.2, 1.0)        # SIFAS LaserBeam colour (clip_par_so1060_01); alpha strobe is in the vis keys


def arcade(v, s=1.0):
    x, y, z = v
    return (-x * s, -z * s, y * s)


def lum(path):
    """Greyscale additive texture: rgb x alpha (laser atlas: plain luminance, as before)."""
    im = Image.open(path).convert("RGBA")
    r, g, b, a = im.split()
    L = im.convert("RGB").convert("L")
    return Image.composite(L, Image.new("L", im.size, 0), a) if a.getextrema()[0] < 255 and "lit" in path else L


def main():
    props_p, layout_p, nodes_p, tex_dir, laser_tex, out = sys.argv[1:7]
    off = float(sys.argv[7]) if len(sys.argv) > 7 else 0.0
    lit_p = sys.argv[8] if len(sys.argv) > 8 else None
    P = json.load(open(props_p)); L = json.load(open(layout_p)); N = json.load(open(nodes_p))
    slot_group = {e["slot"]: e for e in L["props"]}
    nodes = dict((n, t) for n, t in N["nodes"]); vis = dict((n, k) for n, k in N["vis"])
    texs = [laser_tex]
    groups = []
    for slot in N["laser_slots"]:
        e = slot_group[slot]; scale = e.get("scale", 1.0)
        V, U, I = [], [], []
        for g in e["groups"]:
            G = P[g]; base = len(V)
            V += [arcade(v, scale) for v in G["V"]]; U += G["U0"]; I += [base + i for tri in G["I"] for i in (tri if isinstance(tri, list) else [tri])]
        tr = nodes[slot]
        keys = {pid: [(t + off, v) for t, v in tr.get(pid, [])] for pid in ("0", "3", "2")}
        vk = [(t + off, v) for t, v in vis.get(slot, [])]
        groups.append((V, U, I, keys, vk, [], 0, 2, LASER_RGBA))
    if lit_p:
        for g in json.load(open(lit_p))["groups"]:
            if g["tex"] not in texs:
                texs.append(g["tex"])
            keys = {"0": [(t + off, v) for t, v in g["T"]], "3": [(t + off, v) for t, v in g["R"]],
                    "2": [(t + off, v) for t, v in g["S"]]}
            groups.append((g["V"], g["U"], g["I"], keys, [(t + off, v) for t, v in g["vis"]],
                           [(t + off, v) for t, v in g["col"]], texs.index(g["tex"]), g["flags"], (1.0, 1.0, 1.0, 1.0)))
    with open(out, "wb") as f:
        f.write(b"PFX2" + struct.pack("<I", len(texs)))
        for name in texs:
            im = lum(os.path.join(tex_dir, name + ".png"))
            f.write(struct.pack("<II", im.width, im.height) + im.tobytes())
        f.write(struct.pack("<I", len(groups)))
        for V, U, I, keys, vk, col, tex, flags, rgba in groups:
            f.write(struct.pack("<9I", len(V), len(I), len(keys["0"]), len(keys["3"]), len(keys["2"]), len(vk), len(col), tex, flags))
            f.write(struct.pack("<4f", *rgba))
            for (x, y, z), (u, v) in zip(V, U):
                f.write(struct.pack("<5f", x, y, z, u, v))
            f.write(struct.pack("<%dI" % len(I), *I))
            for pid, n in (("0", 3), ("3", 4), ("2", 3)):
                for t, v in keys[pid]:
                    f.write(struct.pack("<%df" % (n + 1), t, *v[:n]))
            for t, v in vk:
                f.write(struct.pack("<2f", t, v))
            for t, v in col:
                f.write(struct.pack("<4f", t, *v[:3]))
    print("wrote", out, len(texs), "textures", len(groups), "groups", sum(len(g[0]) for g in groups), "vertices")


if __name__ == "__main__":
    main()
