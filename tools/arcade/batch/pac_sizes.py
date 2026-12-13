"""Sizes of the parts inside one arcade .pac (after cmp unpacking). Args: <pac path under /g>. Diagnostic only."""
import sys
sys.path.insert(0, "/tools")
from pac_list import parse_arc, unpack_cmp


def walk(b, depth=0):
    if b[:4] == b"cmp\0": b = unpack_cmp(b)
    if b[:4] == b"BMAR": b = b[8:]
    if b[:4] != b"ARC\0": return
    try:
        L = parse_arc(b)
    except AssertionError:
        return
    for tag, name, off, size, h in L:
        p = b[off:off + size]
        packed = len(p)
        if p[:4] == b"cmp\0": p = unpack_cmp(p)
        print("  " * depth + f"{tag:6} {packed:>10} {len(p):>10}  {name}")
        walk(p, depth + 1)


walk(open(sys.argv[1], "rb").read())
