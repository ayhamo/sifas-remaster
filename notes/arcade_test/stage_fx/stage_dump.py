"""Dump an arcade stage's effect tables (read-only): gimmick rows, laser rows, lights, fog/diffusion, plus the
entry list of every sub-archive.
Usage (Docker, from the project root): DRUN_T=<abs>/notes/arcade_test/stage_fx DRUN_O=<abs>/notes/arcade_test/stage_fx \
  bash tools/arcade/batch/drun.sh stage_dump.py /g stNNN /o/OUT_TXT     (one stage, /g = the arcade game folder)
  ... stage_dump.py /g all /o/stage_gimmicks.json                         (gimmick rows of every stage/stNNN.pac, JSON)
Gimmick row (s_gimmick_datas, 112 bytes): +0 id, +4 gate1, +8 gate2, +0xC grp, +0x18 name, +0x20 type, +0x28 anim, +0x58 ef.
gate2 is the timeline gate (record 299) that switches the gimmick; gate1 0 = on all song (light box 1, confetti in st006)."""
import struct, sys, os, json
sys.path.insert(0, "/tools"); sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from pac_list import unpack_cmp
from arc import recs


def blbn_syms(m):   # copy of lovelivePS4/costume_port/add_cards.blbn_syms (that folder is not mounted by drun.sh)
    p, r = 12, {}
    while m[p:p + 4] == b"SYM\0":
        do, no, h, ds = struct.unpack_from("<QQII", m, p + 12)
        r[m[no:m.index(b"\0", no)].decode()] = (p, do, ds)
        p += 12 + struct.unpack_from("<I", m, p + 4)[0]
    return r


def un(b):
    return unpack_cmp(b) if b[:4] == b"cmp\0" else b


def cstr(m, p):
    if p <= 0 or p >= len(m):
        return ""
    return m[p:m.index(b"\0", p)].decode("latin1")


def gimmicks(m, syms):
    _, off, size = syms["s_gimmick_datas"]
    out = []
    for k in range(size // 112):
        r = m[off + 112 * k: off + 112 * (k + 1)]
        i = struct.unpack_from("<iiii", r, 0)
        out.append(dict(id=i[0], gate1=i[1], gate2=i[2], grp=i[3], type=struct.unpack_from("<i", r, 0x20)[0],
                        name=cstr(m, struct.unpack_from("<Q", r, 0x18)[0]), anim=cstr(m, struct.unpack_from("<Q", r, 0x28)[0]),
                        ef=struct.unpack_from("<i", r, 0x58)[0], raw=r.hex()))
    return out


def stage(game, st):
    top = un(open("%s/stage/%s.pac" % (game, st), "rb").read())
    subs = {}
    for n, p, z in recs(top):
        subs[n] = (un(top[p:p + z]), z)
    return subs


game, st, out = sys.argv[1:4]
if st == "all":
    table = {}
    for fn in sorted(os.listdir(game + "/stage")):
        if not fn.endswith(".pac"): continue
        s = fn[:-4]
        try:
            data = stage(game, s).get("data.pac")
        except Exception as e:
            table[s] = {"error": repr(e)}; continue
        if data is None:
            table[s] = {"error": "no data.pac"}; continue
        rows = []
        for n, p, z in recs(data[0]):
            m = un(data[0][p:p + z]); syms = blbn_syms(m)
            if "s_gimmick_datas" in syms:
                rows += [{k: v for k, v in g.items() if k != "raw"} for g in gimmicks(m, syms)]
        table[s] = {"gimmicks": rows}
    json.dump(table, open(out, "w"), indent=1)
    for s, t in table.items():
        print(s, t.get("error", ""), " ".join("%s:g%d/%d:t%d:ef%d" % (g["name"], g["gate1"], g["gate2"], g["type"], g["ef"]) for g in t.get("gimmicks", [])))
    sys.exit()
f = open(out, "w")
subs = stage(game, st)
for n, (b, z) in subs.items():
    names = [x[0] for x in recs(b)] if b[:4] == b"ARC\0" else []
    f.write("%s %d bytes: %s\n" % (n, z, " ".join(names[:400])))
data = subs["data.pac"][0]
for n, p, z in recs(data):
    m = un(data[p:p + z])
    syms = blbn_syms(m)
    f.write("\n== %s symbols: %s\n" % (n, {k: (v[1], v[2]) for k, v in syms.items()}))
    if "s_gimmick_datas" in syms:
        for k, g in enumerate(gimmicks(m, syms)):
            f.write("gmk %2d id/gate1/gate2/grp=%s type=%d name=%s anim=%s ef=%d raw=%s\n"
                    % (k, (g["id"], g["gate1"], g["gate2"], g["grp"]), g["type"], g["name"], g["anim"], g["ef"], g["raw"]))
    for sym in ("s_laser_datas", "s_light_datas", "diffusionData", "fogData", "colorCorrectionData", "dofData"):
        if sym in syms:
            _, off, size = syms[sym]
            raw = m[off:off + size]
            f.write("%s size %d\n" % (sym, size))
            step = 52 if sym == "s_light_datas" else (size if size <= 64 else 64)
            for k in range(0, min(size, 4096), step):
                f.write("  +%04x %s\n" % (k, raw[k:k + step].hex()))
f.close()
print(open(out).read()[:6000])
