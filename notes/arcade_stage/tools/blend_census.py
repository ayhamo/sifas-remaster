# .mad blend bytes of every drawn stage material (all stage files): b1c = mad +0x1c..+0x1f (byte 1 = +0x1d, the blend code
# the exporter reads), with the material's type, v10 and pass programs. Read only on the game data.
# usage: .venv/Scripts/python.exe -I -X utf8 notes/arcade_stage/tools/blend_census.py [stNNN ...]
import collections, glob, os, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import arc_stage_export as X  # noqa: E402

sts = sys.argv[1:] or sorted(os.path.basename(p)[:-4] for p in glob.glob(X.G + "/stage/st*.pac"))
cnt = collections.Counter()
for st in sts:
    files = dict(X.walk(open(f"{X.G}/stage/{st}.pac", "rb").read()))
    mkey, b = X.model_of(files)
    model = X.parse(b)
    _, parts = X.worlds(b, model)
    mad = X.parse_mad(parts["BMD"])
    for mname, _ in model["materials"]:
        r = mad.get(mname)
        if r is None: continue
        b1c = bytes.fromhex(r["b1c"])
        cnt[b1c[1]] += 1
        if b1c[1] not in (0, 1):
            print(st, mname, "b1c", r["b1c"], "type", r["type"], "v10 %#x" % r["v10"], "passes", [p["sh"] for p in r["passes"]])
print("blend byte (+0x1d) counts over", len(sts), "stages:", dict(sorted(cnt.items())))
