"""Write chosen leaf entries of an arcade .pac to a folder (nested ARC / cmp walked).
usage: python -I -X utf8 pac_get.py <pac> <out dir> <substring> [substring ...]
Every leaf whose nested path contains one of the substrings is written as <out dir>/<leaf name>."""
import os
import sys

sys.path.insert(0, (__import__("os").environ["ARCADE_ROOT"] + r"/ref/love-live-sif-pc/repository/tools"))
from pac_list import parse_arc, unpack_cmp  # noqa: E402


def walk(b, path, out):
    if b[:4] == b"cmp\0": b = unpack_cmp(b)
    if b[:4] != b"ARC\0": out.append((path, b)); return
    for i, (tag, name, off, size, _h) in enumerate(parse_arc(b)):
        walk(b[off:off + size], path + "/" + (name or "%04d.%s" % (i, tag)), out)


pac, dst, subs = sys.argv[1], sys.argv[2], sys.argv[3:]
os.makedirs(dst, exist_ok=True)
rows = []
walk(open(pac, "rb").read(), "", rows)
for p, b in rows:
    if any(s in p for s in subs):
        open(os.path.join(dst, p.rsplit("/", 1)[1]), "wb").write(b); print(p, len(b))
