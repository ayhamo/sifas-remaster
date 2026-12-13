"""Counts for CENSUS.md / DESIGN.md: ArcSifShow's section and colour-source rules applied to every library MV of census.py's raw
file (read only; the player's rule is ArcSifShow.cs, this is the same rule for statistics: section starts = clips of 1 s or more
on the read stage tracks, merged within 2 s; colour source = ambient, else emissive, else the main display's ambient colour,
else penlights, else white; R2b: a section whose stage ambient has no colour (white / grey, not dark) or that has none takes
the coloring tracks' dominant emission-table entry when it is not white, from coloring.py's palettes and colour ids).
Usage: sections.py <census raw.json> [--coloring <coloring.json> <show.json>] [--03] [mv ...]
  (--coloring: apply R2b with that stage's emission table; --03: only the _03 MVs; with MV names: their sections)"""
import json, math, sys, collections, statistics

args = sys.argv[2:]
res = json.load(open(sys.argv[1], encoding="utf8"))
colr, table = None, None
if "--coloring" in args:
    i = args.index("--coloring")
    colr = json.load(open(args[i + 1], encoding="utf8"))
    table = json.load(open(args[i + 2], encoding="utf8"))["emission"]
    del args[i:i + 3]
only03 = "--03" in args
if only03:
    args.remove("--03")
only = args
READ = {"LiveStageAmbientClip", "LiveStageSingleAmbientClip", "LiveColoringClip", "LiveDisplayClip", "LiveFlashLightClip",
        "CustomControlClip", "LivePenlightClip"}


def norm(s):
    return s.replace(" ", "").lower()


def a_white_only(v, amb):
    # every stage ambient clip (single ambient too) neutral: (max - min) / max < 0.2, or no ambient clip at all
    return all(unit([c["r"], c["g"], c["b"]]) is None for _, _, c in amb)


nsec, srcs, per_mv_src, rec = [], collections.Counter(), collections.Counter(), collections.Counter()

# ---- R2b, the same rule as ArcSifShow.ColoringAt (DESIGN.md R2b)
def unit(c):
    mx, mn = max(c[:3]), min(c[:3])
    if mx <= 1e-4 or (mx - mn) / mx < 0.2:
        return None
    return [x / mx for x in c[:3]]


def nearest(c):
    v = unit(c)
    if v is None:
        return 0
    best, bd = 0, float("inf")
    for i in range(len(table) // 4):
        u = unit(table[i * 4:i * 4 + 3])
        if u is None:
            continue
        d = sum((a - b) ** 2 for a, b in zip(u, v))
        if d < bd:
            bd, best = d, i
    return best


PAL = {}


def palette(key):
    if key not in PAL:
        p = colr["palettes"][key]
        PAL[key] = (p["w"], p["h"], [[[int(r[i:i + 2], 16) / 255 for i in (j, j + 2, j + 4)] for j in range(0, len(r), 6)] for r in p["rows"]])
    return PAL[key]


VOTES = {}


def votes(rec, shift, tint):
    key = (rec["palette"], json.dumps(rec["ids"]), shift, tuple(round(x, 4) for x in tint))
    if key in VOTES:
        return VOTES[key]
    w, h, px = palette(rec["palette"])
    ids = [(int(i), n) for i, n in rec["ids"].items()]
    tot = sum(n for _, n in ids)
    nb, nt = h * 4, len(table) // 4
    out = [[[0.0, 0.0, 0.0, 0.0] for _ in range(nt)] for _ in range(nb)]
    for b in range(nb):
        y = (b + 0.5) / nb * h - 0.5
        y0 = math.floor(y); fy = y - y0
        for i, n in ids:
            x = (i * 0.99609375 + shift + 0.5) / 256 * w - 0.5
            x0 = math.floor(x); fx = x - x0
            p = lambda a, bb: px[bb % h][a % w]
            c = [((p(x0, y0)[q] * (1 - fx) + p(x0 + 1, y0)[q] * fx) * (1 - fy) + (p(x0, y0 + 1)[q] * (1 - fx) + p(x0 + 1, y0 + 1)[q] * fx) * fy) * tint[q] for q in range(3)]
            br = max(c)
            if br <= 0:
                continue
            wt = n / tot * br
            o = out[b][nearest(c)]
            o[0] += wt; o[1] += wt * c[0]; o[2] += wt * c[1]; o[3] += wt * c[2]
    VOTES[key] = out
    return out


def coloring_at(ctr, crec, t0, t1):
    nt = len(table) // 4
    tot = [0.0] * nt
    for t in ctr:
        rec = crec.get(t["path"])
        if not rec or "error" in rec or not rec["ids"]:
            continue
        h = palette(rec["palette"])[1]
        for c in t["clips"]:
            a, b = max(t0, c["s"]), min(t1, c["s"] + c["d"])
            if b <= a:
                continue
            p = c["p"]; tint = [p["tintColor"][q] for q in "rgb"]
            v = votes(rec, p["shift"], tint)
            nb = h * 4
            ns = max(1, math.ceil((b - a) * 60 - 1e-9))
            hits = [0.0] * nb
            for s in range(ns):
                if rec["auto"]:
                    vv = (s + 0.5) / ns
                else:
                    tt = a + (s + 0.5) * (b - a) / ns
                    vv = -p["speed"] * ((tt - c["s"]) * c.get("ts", 1.0) + c.get("ci", 0.0))
                hits[min(nb - 1, int((vv - math.floor(vv)) * nb))] += 1 / ns
            share = (b - a) / (t1 - t0)
            for bi in range(nb):
                if hits[bi]:
                    for q in range(nt):
                        tot[q] += hits[bi] * share * v[bi][q][0]
    if sum(tot) <= 0:
        return None
    best = max(range(nt), key=lambda q: tot[q])
    return best if best != 0 else None


white_mvs = []
for k, v in sorted(res.items()):
    if "tracks" not in v or (only and k not in only) or (only03 and not k.endswith("03")):
        continue
    L = v["length"]
    starts = [0.0]
    amb, emis, disp, pen = [], [], [], []
    rigs = 0; particles = 0; longp = 0; flash2 = 0; short_amb = 0
    main = None
    for t in v["tracks"]:
        cat = norm(t["cat"])
        if cat == "post":
            continue
        if t["cls"] == "LiveDisplayTrack" and main is None:
            main = t["path"]
        isrig = t["cls"] == "AnimationTrack" and cat == "animation"
        if isrig and t["clips"]:
            rigs += 1
        for c in t["clips"]:
            p = c["p"]; cl = p["cls"]; s, e = c["s"], c["s"] + c["d"]
            if cl in ("LiveStageAmbientClip", "LiveStageSingleAmbientClip"):
                amb.append((s, e, p["color"]))
                if c["d"] < 1:
                    short_amb += 1
            elif cl == "LiveStageEmissiveClip":
                emis.append((s, e, p["color"]))
                continue
            elif cl == "LiveDisplayClip" and t["path"] == main and p["ambientColor"]["a"] > 0:
                disp.append((s, e, p["ambientColor"]))
            elif cl == "LivePenlightClip":
                pen.append((s, e))
            elif cl == "LiveFlashLightClip" and p.get("status") == 2:
                flash2 += 1
            elif cl == "CustomControlClip" and cat == "control":
                n = p.get("prefabGameObject") or ""
                if "_par_" in n or "_ove_" in n or "_stg_" in n:
                    if c["d"] >= 1:
                        particles += 1
                    if c["d"] >= 8:
                        longp += 1
            if (cl in READ or (isrig and cl == "AnimationPlayableAsset")) and c["d"] >= 1.0:
                starts.append(s)
    sec = []
    for s in sorted(starts):
        if s < L and (not sec or s - sec[-1] >= 2.0):
            sec.append(max(0.0, s))

    def at(l, t, minlen):
        best = None
        for s, e, c in l:
            if s <= t + 0.5 and e > t and e - s >= minlen and (best is None or s >= best[0]):
                best = (s, e, c)
        return best

    used = collections.Counter()
    ctr = [t for t in v["tracks"] if t["cls"] == "LiveColoringTrack"]
    crec = colr["mvs"].get(k, {}) if colr else {}
    idx = []
    for j, t in enumerate(sec):
        t1 = sec[j + 1] if j + 1 < len(sec) else L
        a = at(amb, t, 1.0)
        dark = False
        if a:
            c = a[2]
            dark = max(c["r"], c["g"], c["b"]) < 0.3 and c["a"] >= 0.5
        cidx = None
        if colr and (not a or (not dark and unit([a[2]["r"], a[2]["g"], a[2]["b"]]) is None)):
            cidx = coloring_at(ctr, crec, t, t1)
        if cidx is not None:
            used["coloring"] += 1
            idx.append(cidx)
            continue
        if a:
            used["ambient"] += 1
            if table:
                idx.append(nearest([a[2]["r"], a[2]["g"], a[2]["b"]]))
            if dark:
                rec["dark sections (ambient max < 0.3, alpha >= 0.5)"] += 1
        elif at(emis, t, 0):
            used["emissive"] += 1
        elif at(disp, t, 0):
            used["display"] += 1
        elif pen:
            used["penlight"] += 1
        else:
            used["white"] += 1
    if table and a_white_only(v, amb):
        white_mvs.append((k, sum(1 for x in idx if x != 0), len(sec)))
    srcs.update(used)
    per_mv_src[max(used, key=used.get) if used else "none"] += 1
    nsec.append(len(sec))
    rec["MVs"] += 1
    rec["MVs with light rigs (spots per rig clip)"] += rigs > 0
    rec["MVs with control particles (lasers)"] += particles > 0
    rec["MVs with long particles (effects)"] += longp > 0
    rec["MVs with flash-all or short ambient (accents)"] += (flash2 + short_amb) > 0
    rec["MVs with a main display (monitors)"] += main is not None
    if only:
        print(k, "length", L, "sections", len(sec), [round(x, 2) for x in sec], dict(used), "rigs", rigs, "particles", particles, "long", longp)
if table:
    print("MVs whose stage ambient clips are all white (max - min) / max < 0.2:", len(white_mvs), "; with coloring colour in a section:",
          sum(1 for _, n, _ in white_mvs if n), "\n  " + " ".join(f"{k}:{n}/{m}" for k, n, m in white_mvs))
print("sections per MV: median", statistics.median(nsec), "min", min(nsec), "max", max(nsec))
print("section colour sources (all sections):", dict(srcs))
print("main colour source per MV:", dict(per_mv_src))
for k2, n in rec.items():
    print(f"  {k2}: {n}")
