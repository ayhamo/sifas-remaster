# Stage dimmer evidence: every timeline record of type 0x3c (60) in every song pac, every btlb role, every track flag.
# FUN_14012a8f0 turns a type-60 record into StageEventHandler event 6 (p[3] = payload short, p[8] = rec[0], p[9] = rec[1]);
# FUN_140142a80 sets the dimmer target to clamp((p[3] - 1) / 99, 0, 1) (GfxScene+0x144 via the +0xf18 fade, FUN_1401426e0).
# Prints the value histogram; any value other than 100 (= 1.0) would make the dimmer move during a live.
import os, sys, struct, collections
P = __import__("os").environ["PROJECTS_DIR"]
sys.path.insert(0, P + "/lovelivePS4/ref/love-live-sif-pc/repository/tools"); sys.path.insert(0, P + "/sifas-remaster-dev/tools/arcade/stage_port")
from pac_list import parse_arc, unpack_cmp
import btl
G = P + "/lovelivePS4/Love Live! School idol festival ~after school ACTIVITY~"
def arc(b):
    if b[:4] == b"cmp\0": b = unpack_cmp(b)
    return [(n, b[o:o + s]) for t, n, o, s, h in parse_arc(b)]
vals = collections.Counter(); per = collections.Counter(); songs = set(); total = 0; nsong = 0
for s in sorted(d for d in os.listdir(G + "/live") if d.isdigit()):
    # stock data: <song>.pac.arcade where it exists (the original kept next to a modified .pac, notes/handoffs/
    # sifas_to_arcade_stages.md: 0020 / 1330 were rebuilt with SIFAS-stage records), else the .pac
    for p in [q for q in (f"{G}/live/{s}/{s}.pac.arcade", f"{G}/live/{s}/{s}.pac") if os.path.exists(q)][:1]:
        nsong += 1
        for n, b in arc(open(p, "rb").read()):
            if n != "timeline.pac": continue
            for n2, b2 in arc(b):
                if b2[:4] != b"BTL\0": continue
                t = btl.parse(b2)
                for ri, (st, d, k, pay, z) in enumerate(t["recs"]):
                    if k != 60: continue
                    v = struct.unpack_from("<h", pay)[0]
                    vals[v] += 1; per[(n2.split("_")[0] + "_" + n2.split("_")[1] if "_" in n2 else n2)] += 1; songs.add(s); total += 1
                    if v != 100: print("OTHER", s, n2, "start", st, "len", d, "value", v)
print(nsong, "song pacs;", total, "type-60 records in", len(songs), "songs; values", dict(vals), "; roles", dict(per))
