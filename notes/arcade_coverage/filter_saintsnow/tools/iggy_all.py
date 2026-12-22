"""Export the embedded bitmaps of every Iggy file inside the arcade's ui/*.pac (iggy_bitmaps.py layout).
usage: python -I -X utf8 iggy_all.py <game dir> <out dir> [max pixels]
Writes <out dir>/<pac stem>/<iggy stem>_<id>_<w>x<h>.png and <out dir>/index.txt."""
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, (__import__("os").environ["ARCADE_ROOT"] + r"/ref/love-live-sif-pc/repository/tools"))
from pac_list import parse_arc, unpack_cmp  # noqa: E402
from iggy_bitmaps import bitmaps, to_image  # noqa: E402


def walk(b, path, out):
    if b[:4] == b"cmp\0": b = unpack_cmp(b)
    if b[:4] != b"ARC\0":
        if b[:4] == b"Ig\x0a\xed": out.append((path, b))
        return
    for i, (tag, name, off, size, _h) in enumerate(parse_arc(b)):
        walk(b[off:off + size], path + "/" + (name or "%04d.%s" % (i, tag)), out)


game, dst = sys.argv[1], sys.argv[2]
maxpx = int(sys.argv[3]) if len(sys.argv) > 3 else 4_000_000
os.makedirs(dst, exist_ok=True)
with open(os.path.join(dst, "index.txt"), "w", encoding="utf-8") as idx:
    for n in sorted(os.listdir(os.path.join(game, "ui"))):
        if not n.endswith(".pac"): continue
        rows = []
        walk(open(os.path.join(game, "ui", n), "rb").read(), "", rows)
        for path, b in rows:
            stem = os.path.splitext(path.rsplit("/", 1)[1])[0]
            od = os.path.join(dst, n[:-4]); os.makedirs(od, exist_ok=True)
            k = 0
            for p, cid, w, h, raw in bitmaps(b):
                if w * h > maxpx: continue
                name = "%s_%d_%dx%d.png" % (stem, cid, w, h)
                to_image(w, h, raw).save(os.path.join(od, name))
                idx.write("ui/%s|%s|%d|%d|%dx%d\n" % (n, path, p, cid, w, h)); k += 1
            print(n, path, k, "bitmaps", "jpeg" if b"JFIF" in b else "", flush=True)
