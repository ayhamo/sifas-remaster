# Arcade draw sequence (stghook mode 7) against a stage export: which stage meshes the arcade draws in its colour pass, in
# which order and with which blend / depth state, and which exported meshes it never draws.
# usage: drawseq.py <stage export dir (arcstage.json + arcstage.bin)> <stghook.log> [--order <window>] [--json <out>]
# Draws are matched to meshes by (vertex count, index count) (vertex buffer 0 size / stride: the stage meshes have their own
# buffers). The colour pass is render target format 10 (R16G16B16A16_FLOAT) at the full frame size; the normal pass is fmt 24
# (R10G10B10A2), the light prepass 26, the shadow map 34. Per window (stghook: 8 windows of 5000 draws, 12 .. 47 s after the
# stage load) the stage block of the colour pass is the run from the first to the last matched draw of one frame; draws
# inside it that match no exported mesh are listed as "unmatched" (arcade parts we may lack, or effects drawn between).
# A (vertex, index) pair several meshes share counts for each of them (listed as ambiguous). The cull line: the rasterizer
# cull mode of each unambiguous matched mesh (its most common one), counted per mode.
import sys, json, struct, re, collections

BL = {1: "ZERO", 2: "ONE", 3: "SRC_COLOR", 4: "INV_SRC_COLOR", 5: "SRC_ALPHA", 6: "INV_SRC_ALPHA", 7: "DEST_ALPHA", 8: "INV_DEST_ALPHA",
      9: "DEST_COLOR", 10: "INV_DEST_COLOR"}
ROWS = {0: (5, 6), 2: (5, 2), 3: (5, 2), 4: (9, 1), 5: (2, 5), 6: (2, 5), 7: (2, 2)}   # 724fb0 (src, dst); 3 / 6 REV_SUBTRACT

def meshes(d):
    js = json.load(open(d + "/arcstage.json", encoding="utf-8"))
    out = []
    with open(d + "/arcstage.bin", "rb") as f:
        assert f.read(4) == b"ASTG"
        ver, n = struct.unpack("<ii", f.read(8))
        for k in range(n):
            cnt, ni, tan = struct.unpack("<iii", f.read(12)); h = struct.unpack("<i", f.read(4))[0] if ver >= 2 else 0
            f.seek(cnt * (12 + 12 + 8 + 4) + (cnt * 16 if tan else 0) + (cnt * 4 if h else 0) + ni * 4 + (cnt * 12 if ver >= 3 else 0), 1)
            if ver >= 4 and struct.unpack("<i", f.read(4))[0]: f.seek(cnt * 8, 1)   # audit 12-03: v4 uv1 block (flag, cnt x 2 f32), as ArcStageModel.cs
            m = js["meshes"][k]; mat = js["mats"][m["mat"]]
            out.append((m["name"], mat["name"], cnt, ni, mat))
    return out

R = re.compile(r"seq (\d) #(\d+) (\w+) idx (\d+) start (\d+) base (-?\d+) vb (\d+) stride (\d+) verts (\d+) \| blend (\d) (\d+) (\d+) \| depth (-?\d) (-?\d) (-?\d+) \| cull (-?\d) \| rt0 (\S+) (\d+)x(\d+) fmt (\d+)")

def draws(log):
    out = collections.defaultdict(list)
    for line in open(log, encoding="utf-8", errors="replace"):
        m = R.search(line)
        if m:
            g = m.groups()
            out[int(g[0])].append(dict(n=int(g[1]), idx=int(g[3]), start=int(g[4]), verts=int(g[8]), blend=(int(g[9]), int(g[10]), int(g[11])),
                                       depth=(int(g[12]), int(g[13]), int(g[14])), cull=int(g[15]), w=int(g[17]), h=int(g[18]), fmt=int(g[19])))
    return out

def frame_block(ds, key):
    """the stage block of the first whole colour-pass frame of a window: [(draw, candidates)]"""
    W = max((x["w"] for x in ds if x["fmt"] == 10), default=0)
    # colour-pass draws, split into frames where another pass (normal fmt 24 / shadow 34) intervenes after colour draws
    frames, cur, last_col = [], [], False
    for x in ds:
        col = x["fmt"] == 10 and x["w"] == W
        if col: cur.append(x)
        elif x["fmt"] in (24, 34) and last_col and cur: frames.append(cur); cur = []
        last_col = col if (col or x["fmt"] in (24, 34)) else last_col
    if cur: frames.append(cur)
    best = None
    for fr in frames[1:-1] or frames:   # whole frames only when there are more than two
        # block bounds: matches of meshes with more than 4 vertices (a 4-vertex quad matches sprites / character parts too)
        hits = [k for k, x in enumerate(fr) if (x["verts"], x["idx"]) in key and x["verts"] > 4]
        if hits and (best is None or len(hits) > best[0]): best = (len(hits), fr, hits[0], hits[-1])
    if best is None: return []
    _, fr, a, b = best
    return [(x, key.get((x["verts"], x["idx"]), [])) for x in fr[a:b + 1]]

def main():
    d, log = sys.argv[1], sys.argv[2]
    order = int(sys.argv[sys.argv.index("--order") + 1]) if "--order" in sys.argv else None
    jout = sys.argv[sys.argv.index("--json") + 1] if "--json" in sys.argv else None
    ms = meshes(d)
    key = collections.defaultdict(list)
    for name, mat, v, i, _ in ms: key[(v, i)].append(name)
    key = dict(key)
    wins = draws(log)
    seen = collections.Counter(); state = {}; unmatched = collections.Counter(); culls = collections.defaultdict(collections.Counter)
    for w in sorted(wins):
        blk = frame_block(wins[w], key)
        for j, (x, c) in enumerate(blk):
            for nm in c: seen[nm] += 1; state.setdefault(nm, (x["blend"], x["depth"])); culls[nm][x["cull"]] += 1
            if not c: unmatched[(x["verts"], x["idx"], x["blend"], x["depth"][1])] += 1
            if order == w:
                print("%4d %s v%-6d i%-6d blend %d %s %s zw %d  %s" % (j, "  " if c else "--", x["verts"], x["idx"], x["blend"][0], BL.get(x["blend"][1], x["blend"][1]),
                      BL.get(x["blend"][2], x["blend"][2]), x["depth"][1], " | ".join(c)))
    print("%s: %d windows, %d exported meshes" % (d.rstrip("/\\").split("/")[-1].split("\\")[-1], len(wins), len(ms)))
    res = dict(drawn=[], never=[], unmatched=[], blend_mismatch=[])
    for name, mat, v, i, r in ms:
        amb = len(key[(v, i)]) > 1
        if seen[name] == 0:
            res["never"].append(dict(mesh=name, mat=mat, prog=r["prog"], type=r["type"], blend=r["blend"], ambiguous=amb))
            print("  never drawn  %-30s %-24s v%d i%d prog %s type %s%s" % (name, mat, v, i, r["prog"], r["type"], " (v/i shared)" if amb else ""))
        else:
            res["drawn"].append(name)
            (be, bs, bd), (de, dw, df) = state[name]
            row = r.get("blendRow", 1 if not r["blend"] else 0)
            want = ROWS.get(row) if r["blend"] else None
            got = (bs, bd) if be else None
            if not amb and want != got:
                res["blend_mismatch"].append(dict(mesh=name, mat=mat, row=row, arcade=[be, bs, bd]))
                print("  blend differs %-30s %-24s ours row %s %s, arcade %s" % (name, mat, row, want, "off" if not be else (BL.get(bs), BL.get(bd))))
    # rasterizer cull of the matched draws (D3D11_CULL_MODE 1 none, 2 front, 3 back), unambiguous meshes only
    cm = collections.Counter(); res["cull"] = {}
    for name, mat, v, i, r in ms:
        if seen[name] and len(key[(v, i)]) == 1:
            c = culls[name].most_common(1)[0][0]; cm[c] += 1; res["cull"][name] = c
    print("  cull of the matched meshes (1 none, 2 front, 3 back): %s" % dict(sorted(cm.items())))
    for (v, i, bl, dw), n in sorted(unmatched.items(), key=lambda kv: -kv[1]):
        res["unmatched"].append(dict(verts=v, idx=i, blend=list(bl), zwrite=dw, n=n))
    print("  %d of %d exported meshes never drawn in the windows; %d unmatched draw kinds inside the stage block" % (len(res["never"]), len(ms), len(unmatched)))
    for u in res["unmatched"][:12]: print("    unmatched v%(verts)d i%(idx)d blend %(blend)s zw %(zwrite)d x%(n)d" % u)
    if jout: json.dump(res, open(jout, "w", encoding="utf-8"), indent=1)

if __name__ == "__main__": main()
