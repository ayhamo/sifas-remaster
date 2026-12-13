"""List entry names of one arcade live pac (nested). Args: <path under /g>"""
import sys
sys.path.insert(0, "/tools")
from pac_list import parse_arc, unpack_cmp
def walk(b, d=0):
    if b[:4] == b"cmp\0": b = unpack_cmp(b)
    if b[:4] != b"ARC\0": return
    for t, n, o, s, h in parse_arc(b):
        print("  " * d + n, s); walk(b[o:o + s], d + 1)
walk(open("/g/" + sys.argv[1], "rb").read())
