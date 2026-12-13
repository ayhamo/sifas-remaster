"""Arcade side of the SIFAS show census (read only): the record fields ArcSifShow writes as constants, counted over every
installed song cue file (ArcadeStages/songs/cues_<live>.json, arc_stage_show.py song form; track 1 and 2).
Usage: arc_records.py <ArcadeStages folder>"""
import json, sys, glob, collections, struct

B = sys.argv[1]
recs = collections.defaultdict(list)
n = 0
for f in sorted(glob.glob(B + "/songs/cues_*.json")):
    s = json.load(open(f, encoding="utf8"))
    n += 1
    for q in s["cues"]:
        recs[q["type"]].append(q["pay"])
print("song cue files:", n)


def f32(p, o):
    return round(struct.unpack("<f", bytes(p[o:o + 4]))[0], 4)


def i32(p, o):
    return struct.unpack("<i", bytes(p[o:o + 4]))[0]


def top(name, vals, k=4):
    c = collections.Counter(vals)
    tot = sum(c.values())
    print(f"  {name}: " + ", ".join(f"{v} {100 * m / tot:.0f}%" for v, m in c.most_common(k)))


for ty in sorted(recs):
    l = recs[ty]
    print(f"type {ty:#x}: {len(l)} records, payload lengths {dict(collections.Counter(len(p) for p in l))}")
    if ty == 0xC9:
        top("speed f32 [4]", [f32(p, 4) for p in l]); top("byte [3]", [p[3] for p in l])
    if ty == 0xD4:
        top("speed f32 [4]", [f32(p, 4) for p in l]); top("blink mode [8]", [p[8] for p in l]); top("beat [9]", [p[9] for p in l])
        top("period int [12]", [i32(p, 12) for p in l]); top("fade in [16]", [p[16] for p in l]); top("fade out [17]", [p[17] for p in l])
        top("pattern [18]", [p[18] for p in l]); top("sub motion [2]", [p[2] for p in l])
    if ty == 0xD2:
        top("speed f32 [4]", [f32(p, 4) for p in l]); top("record int [8]", [i32(p, 8) for p in l]); top("blink int [12]", [i32(p, 12) for p in l])
        top("pattern [16]", [p[16] for p in l]); top("sub motion [2]", [p[2] for p in l])
    if ty == 0xD0:
        top("effect id int [0]", [i32(p, 0) for p in l]); top("head [4]", [p[4] for p in l], 13); top("colour [5]", [p[5] for p in l])
    if ty in (0xCB, 0xCD, 0xCF):
        top("payload", [tuple(p) for p in l])
