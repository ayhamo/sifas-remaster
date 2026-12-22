"""Staged song hd folder vs the installed one: every staged file is NEW (not installed), SAME (equal bytes; a packed .arch is
compared unpacked against the installed file unpacked; a PNG by its pixels) or DIFF; installed files the stage lacks are listed too.
usage: hd_diff.py <staged Arcade dir> <installed Arcade dir> <live> [<live> ...]   (prints NEW lines = what to stage)"""
import os, sys
sys.path.insert(0, (__import__("os").environ["SIFAS_DEV"] + r"/tools/arcade"))
from szpack import read_bytes  # noqa: E402
from PIL import Image  # noqa: E402


def px(f):
    im = Image.open(f); return im.mode, im.size, im.tobytes()

st, ins = sys.argv[1], sys.argv[2]
for live in sys.argv[3:]:
    a, b = os.path.join(st, live, "hd"), os.path.join(ins, live, "hd")
    got = {os.path.relpath(os.path.join(r, f), a).replace("\\", "/") for r, _, fs in os.walk(a) for f in fs}
    have = {os.path.relpath(os.path.join(r, f), b).replace("\\", "/") for r, _, fs in os.walk(b) for f in fs}
    n = {"NEW": 0, "SAME": 0, "DIFF": 0}
    for f in sorted(got):
        if f not in have: k = "NEW"
        elif read_bytes(os.path.join(a, f)) == read_bytes(os.path.join(b, f)): k = "SAME"
        elif f.endswith(".png") and px(os.path.join(a, f)) == px(os.path.join(b, f)): k = "SAME"   # same pixels, other encoder
        else: k = "DIFF"
        n[k] += 1
        if k != "SAME": print(k, live, "hd/" + f, os.path.getsize(os.path.join(a, f)))
    for f in sorted(have - got):
        print("NOTSTAGED", live, "hd/" + f)
    print("#", live, n, "installed files not in the stage:", len(have - got))
