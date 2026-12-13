"""The d260 outfit's own model motion (the BMA inside the model BMAR) and its meshes: which nodes it animates, with the
first / last scale and translation, and every mesh with its node and material. Looking for what hides the red `outer`.
Run: bash run.sh ss_outer.py <dress pac> [node regex]"""
import re, sys
sys.path[:0] = ["/o/work/deps", "/deps", "/t", "/dc", "/o/scripts", "/bp", "/ab"]
import export_arc as E
from pac_list import parse_arc, unpack_cmp

def arc(b):
    if b[:4] == b"cmp\0":
        b = unpack_cmp(b)
    return {n: (t, b[o:o + s]) for t, n, o, s, h in parse_arc(b)}

top = arc(open(sys.argv[1], "rb").read())
rx = re.compile(sys.argv[2] if len(sys.argv) > 2 else ".")
for n, (t, b) in top.items():
    if b[:4] != b"BMAR":
        continue
    m = E.B.parse_motion(b)
    print(n, "motion keys:", {k: v for k, v in m.items() if k != "tracks"} if isinstance(m, dict) else type(m))
    for node, tr in m["tracks"].items():
        if not rx.search(node):
            continue
        print(" ", node, {k: (len(v), v[0][1], v[-1][1]) for k, v in tr.items()})
