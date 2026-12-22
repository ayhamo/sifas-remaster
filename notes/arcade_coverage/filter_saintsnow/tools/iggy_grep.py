"""Grep every Iggy file inside the arcade's ui/*.pac for ASCII / UTF-16 words (case-insensitive) and print the hits.
usage: python -I -X utf8 iggy_grep.py <game dir> <word> [word ...]"""
import os
import re
import sys

sys.path.insert(0, (__import__("os").environ["ARCADE_ROOT"] + r"/ref/love-live-sif-pc/repository/tools"))
from pac_list import parse_arc, unpack_cmp  # noqa: E402


def walk(b, path, out):
    if b[:4] == b"cmp\0": b = unpack_cmp(b)
    if b[:4] != b"ARC\0":
        out.append((path, b)); return
    for i, (tag, name, off, size, _h) in enumerate(parse_arc(b)):
        walk(b[off:off + size], path + "/" + (name or "%04d.%s" % (i, tag)), out)


game, words = sys.argv[1], sys.argv[2:]
pats = [re.compile(re.escape(w.encode()), re.I) for w in words] + \
       [re.compile(re.escape(w.encode("utf-16-le")), re.I) for w in words]
for n in sorted(os.listdir(os.path.join(game, "ui"))):
    if not n.endswith(".pac"): continue
    rows = []
    walk(open(os.path.join(game, "ui", n), "rb").read(), "", rows)
    for path, b in rows:
        hits = set()
        for p in pats:
            for m in p.finditer(b):
                s = b[max(0, m.start() - 40):m.end() + 40]
                hits.add(re.sub(rb"[^\x20-\x7e]", b".", s).decode())
        for h in sorted(hits)[:12]: print("ui/%s|%s|%s" % (n, path, h))
