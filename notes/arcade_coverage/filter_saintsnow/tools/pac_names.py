"""List every leaf entry name of the arcade .pac files under a game folder (recursively into nested ARC / cmp).
usage: python -I -X utf8 pac_names.py <game dir> <out txt> [subdir ...]
One line per leaf: <pac path relative to game>|<nested path>|<size>|<first 4 bytes hex>"""
import os
import sys

sys.path.insert(0, (__import__("os").environ["ARCADE_ROOT"] + r"/ref/love-live-sif-pc/repository/tools"))
from pac_list import parse_arc, unpack_cmp  # noqa: E402


def walk(b, path, out):
    if b[:4] == b"cmp\0":
        try:
            b = unpack_cmp(b)
        except Exception as e:  # noqa: BLE001
            out.append((path, -1, "cmp-error " + repr(e))); return
    if b[:4] != b"ARC\0":
        out.append((path, len(b), b[:4].hex())); return
    for i, (tag, name, off, size, _h) in enumerate(parse_arc(b)):
        walk(b[off:off + size], path + "/" + (name or "%04d.%s" % (i, tag)), out)


game, dst = sys.argv[1], sys.argv[2]
subs = sys.argv[3:] or ["."]
with open(dst, "w", encoding="utf-8") as f:
    for s in subs:
        for dp, _, names in os.walk(os.path.join(game, s)):
            for n in sorted(names):
                if not n.lower().endswith(".pac"): continue
                p = os.path.join(dp, n); rel = os.path.relpath(p, game).replace("\\", "/")
                rows = []
                walk(open(p, "rb").read(), "", rows)
                for path, size, m in rows: f.write("%s|%s|%s|%s\n" % (rel, path, size, m))
