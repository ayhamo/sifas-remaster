"""Per arcade stage: the channels ArcSifShow finds in its show.json rows (the same classification as ArcSifShow.Build; read only).
Usage: vocab.py <ArcadeStages folder>"""
import json, os, sys

B = sys.argv[1]
print("| stage | kind | lights 0xC9 | base 0xCF | spots 0xD4 | accents 0xD4 | lasers 0xD2 | monitor heads | effects | gates light / laser / effect |")
print("|---|---|---|---|---|---|---|---|---|---|")
for st in sorted(os.listdir(B)):
    f = os.path.join(B, st, "show.json")
    if not os.path.exists(f):
        continue
    s = json.load(open(f, encoding="utf8"))
    lk = os.path.join(B, st, "stagelink.json")
    link = json.load(open(lk, encoding="utf8")) if os.path.exists(lk) else {}
    kind = link["rows"][0]["kind"] if link.get("rows") else 1
    by, gates = {}, {}
    for r in s["gimmicks"]:
        if r["group"] >= 0:
            by.setdefault(r["group"], []).append(r)
        elif 0 <= r["gate2"] < 7:
            gates.setdefault(r["gate2"], []).append(r)
    has = lambda g: g in by
    ht = lambda g, t: has(g) and any(r["type"] == t for r in by[g])
    allfx = lambda g: has(g) and all(r["type"] == 4 for r in by[g])
    light = [g for g in range(7) if has(g)]
    base = [g for g in range(12, 17) if has(g) and not allfx(g)]
    spot = [g for g in range(0x19, 0x1d) if ht(g, 3)]
    acc = [g for g in range(0x1d, 0x21) if ht(g, 3)]
    las = [g for g in range(0x11, 0x19) if ht(g, 2)]
    heads = sorted({r["head"] for r in by.get(11, []) if r["type"] == 6 and r["head"] > 0})
    fx = [g for g in [12, 13, 14, 15, 16, 8, 10, 0x21] + list(range(0x2d, 0x38)) if allfx(g)]
    gl = [v for v, l in sorted(gates.items()) if not any(r["type"] == 2 for r in l) and not all(r["type"] == 4 for r in l)]
    gz = [v for v, l in sorted(gates.items()) if any(r["type"] == 2 for r in l)]
    gf = [v for v, l in sorted(gates.items()) if all(r["type"] == 4 for r in l)]
    j = lambda l: " ".join(map(str, l)) or "-"
    print(f"| {st} | {kind} | {j(light)} | {j(base)} | {j(spot)} | {j(acc)} | {j(las)} | {len(heads)} | {j(fx)} | {j(gl)} / {j(gz)} / {j(gf)} |")
