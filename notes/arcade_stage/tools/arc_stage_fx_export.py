"""Monitor and laser data of an arcade (ll3) stage for the player (ArcStageScreens.cs / ArcStageLasers.cs, switch -arcstage).

usage: .venv/Scripts/python.exe -I -X utf8 notes/arcade_stage/tools/arc_stage_fx_export.py <stage, e.g. st104> <out dir>
The song's records that switch the monitors and lasers (0xD0 / 0xD2) and the group type come from arc_stage_show.py's
cues_<live>.json: the player's show controller (ArcStageShow) runs them.
Writes into <out dir>/<stage>/ (the folder arc_stage_export.py fills; run that one first):
  arcfx.json        monitors (type-6 gimmick rows), laser emitters (type-2 rows and their model nodes), laser_data.lsb records,
                    effect gimmicks (type-4 rows and their model nodes),
                    s_imageColorLaserbeam / s_imageColorMonitorEffect / s_imageColorParticleEmission (common character_params.bin)
  laserbeam1.png    the beam texture (common.pac common_tex.pac, named texture lookup 26c060 "laserbeam1")
  efx/              the monitor effects (efx_export.export_effect) + efx.json {"v":1,"effects":[...]} (ArcEfx.cs JEff list)
  collision.bin     the stage's collision.pac triangles in the arcade world ("ACOL", i32 count, count x 9 f32), for the beam
                    clip (ArcStageLasers); not written for a stage without collision.pac (st008, st011-016, st018-019, st1xx)
Read only on the game data. Never write into unity/Build.

Trace (ll3.exe RVAs; notes/arcade_stage/README.md "Monitors and lasers"):
  gimmick row (s_gimmick_datas, 0x70 bytes): +0x0c group, +0x10 u16 sub (monitor traverser 13fd60 compares it with the 0xD0
     payload byte 4), +0x20 type, +0x38 node prefix / material substring, +0x58 effect id, +0x5c / +0x60 target w / h
     (0 -> 0.5 * 1920 x 0.5 * 1080, StageMonitor ctor 262b90).
  laser emitters (type 2, 256da0): one LaserBeam per model node whose name starts with row +0x38 (strncmp, prefix length);
     the beam start = node world translation, the axis = node world Z row (259340 with length 50, then the record length).
     World = the model's runtime space: the bml_axisNode rotation applied (arcade Y-up world; Unity = (-x, y, z)).
"""
import json
import os
import struct
import sys

import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.normpath(os.path.join(HERE, "..", "..", ".."))
sys.path[:0] = [HERE, os.path.join(ROOT, "tools", "arcade", "efx"), (__import__("os").environ["SIFAS_DEV"] + r"/tools/arcade/stage_port")]
import arc_stage_export as ase  # noqa: E402
import efx_export  # noqa: E402
import efxa  # noqa: E402

G = ase.G


def syms(d):
    out, p = {}, 0x0C
    while d[p:p + 4] == b"SYM\0":
        _sz, _fl, doff, noff, _h, dsz = struct.unpack_from("<IIQQII", d, p + 4)
        p += 36
        out[d[noff:d.index(b"\0", noff)].decode()] = (doff, dsz)
    return out


def cstr(d, q):
    return d[q:d.index(b"\0", q)].decode("latin1") if 0 < q < len(d) else ""


def gimmicks(d):
    o, s = syms(d)["s_gimmick_datas"]
    assert s % 0x70 == 0, s
    rows = []
    for k in range(s // 0x70):
        r = d[o + 0x70 * k:o + 0x70 * (k + 1)]
        rows.append(dict(row=k, id=struct.unpack_from("<i", r, 0)[0], grp=struct.unpack_from("<i", r, 0xc)[0],
                         sub=struct.unpack_from("<H", r, 0x10)[0], type=struct.unpack_from("<i", r, 0x20)[0],
                         name=cstr(d, struct.unpack_from("<Q", r, 0x18)[0]), key=cstr(d, struct.unpack_from("<Q", r, 0x38)[0]),
                         ef=struct.unpack_from("<i", r, 0x58)[0], w=struct.unpack_from("<i", r, 0x5c)[0],
                         h=struct.unpack_from("<i", r, 0x60)[0], colour=r[0x30], b53=r[0x53],
                         rec=struct.unpack_from("<i", r, 0x40)[0]))
    return rows


def lsb_records(d):
    o, s = syms(d)["s_laser_datas"]
    assert s % 84 == 0, s
    return [list(struct.unpack_from("<21f", d, o + 84 * k)) + [d[o + 84 * k:o + 84 * (k + 1)].hex()] for k in range(s // 84)]


def common_entry(name, b=None):
    if b is None:
        b = open(efxa.COMMON, "rb").read()
    if b[:4] == b"cmp\0":
        b = efxa.unpack_cmp(b)
    for e in efxa.arc(b)["entries"]:
        if e["name"].split("/")[-1] == name:
            return e["data"]
        if e["data"][:4] in (b"ARC\0", b"cmp\0"):
            r = common_entry(name, e["data"])
            if r is not None:
                return r
    return None


def colour_tables():
    d = common_entry("character_params.bin")
    assert d is not None, "character_params.bin not in common"
    s = syms(d)
    o, n = s["s_imageColorLaserbeam"]
    laser = [list(d[o + 4 * i:o + 4 * i + 4]) for i in range(n // 4)]          # RGBA bytes (259760 / 256ef0 byte order)
    o, n = s["s_imageColorMonitorEffect"]
    mon = [list(struct.unpack_from("<4f", d, o + 16 * i)) for i in range(n // 16)]
    # the effect gimmicks' instance colour (256b40: inst +0x90..+0x9c = DAT_140b4dca0[255640(code)]; bc5c0 loads DAT_140b4dca0
    # from s_imageColorParticleEmission, float4 stride 0x10)
    o, n = s["s_imageColorParticleEmission"]
    part = [list(struct.unpack_from("<4f", d, o + 16 * i)) for i in range(n // 16)]
    return laser, mon, part


def lasers(rows, model, wm, b):
    names = [n["name"] for n in model["nodes"]]
    # world = axis turn @ model space; no bml_axisNode (st019): Rx(-90), the inverse of arc_stage_export.worlds' extra turn
    A = np.array(ase.local_matrix(model["nodes"][names.index("bml_axisNode")] if "bml_axisNode" in names else
                                  dict(t=(0.0, 0.0, 0.0), r=(-np.pi / 2, 0.0, 0.0), s=(1.0, 1.0, 1.0))))
    out = []
    for r in rows:
        if r["type"] != 2:
            continue
        nodes = []
        for i, n in enumerate(names):
            if not n.startswith(r["key"]):
                continue
            W = A @ wm[i]
            z = W[:3, 2]
            if abs(np.linalg.norm(z) - 1) > 1e-3:
                print("  laser node", n, "Z row length", np.linalg.norm(z), "(the beam length scales by it every frame, 259240)")
            nodes.append(dict(name=n, pos=[float(x) for x in W[:3, 3]], z=[float(x) for x in z]))
        # rec: row +0x40, the laser_data.lsb record a start without a 0xD2 traverser applies (gimmick +0x110 from the ctor
        # 254d00 / reset 255e30 -> 257810; record 299 starts on the mu's stages)
        out.append(dict(row=r["row"], grp=r["grp"], key=r["key"], rec=r["rec"], nodes=nodes))
        print("  laser row %d grp %d %s: %s" % (r["row"], r["grp"], r["key"], [(x["name"], np.round(x["pos"], 2).tolist(), np.round(x["z"], 3).tolist()) for x in nodes]))
    return out


def collision(files, dest):
    """collision.bin: 2610e0 builds the btBvhTriangleMeshShape (323a20, btTriangleMesh 329d20) of collision.pac's BMAR: per
    draw (primitive +0x24 == 1, +0x80 set) the triangles with vertices times the node's world matrix from the model's matrix
    palette (record +0x28 -> palette +0x40, 64 bytes), identity for a node without an instance record (static 0x598480);
    the palette is the load-time (rest) pose with bml_axisNode, the arcade world. LaserBeamRenderer 259fe0 (25a545-25a6af) casts
    each beam start -> end through that world (31f4f0: btCollisionWorld::rayTest, ClosestRayResultCallback) and ends the
    beam at the closest hit."""
    k = [k for k, v in files.items() if k.startswith("/collision.pac/") and v[:8] == b"BMAR104\0"]
    path = os.path.join(dest, "collision.bin")
    if not k:
        if os.path.exists(path):
            os.remove(path)
        print("  no collision.pac model: beams are not clipped")
        return 0
    b = files[k[0]]
    m = ase.parse(b)
    wm, _p = ase.worlds(b, m)
    names = [n["name"] for n in m["nodes"]]
    A = np.array(ase.local_matrix(m["nodes"][names.index("bml_axisNode")] if "bml_axisNode" in names else
                                  dict(t=(0.0, 0.0, 0.0), r=(-np.pi / 2, 0.0, 0.0), s=(1.0, 1.0, 1.0))))
    tris = []
    for node, mi, _ma in m["draws"]:
        me = m["meshes"][mi]
        lay = ase.layout(me["fmt"], me["extra4"])
        assert lay["stride"] == me["stride"], (me["name"], lay["stride"], me["stride"])
        vb = np.frombuffer(me["vb"], np.uint8).reshape(me["nvtx"], me["stride"])
        pos = ase.attr(vb, lay, "position", 3)
        P = (np.c_[pos, np.ones(len(pos))] @ (A @ wm[node]).T)[:, :3]
        tris.append(P[np.frombuffer(me["ib"], np.uint16).reshape(-1, 3).astype(np.int64)].reshape(-1, 9))
    t = np.concatenate(tris).astype("<f4")
    with open(path, "wb") as f:
        f.write(b"ACOL" + struct.pack("<i", len(t)) + t.tobytes())
    print("  collision %s: %d triangles, %d meshes" % (k[0].split("/")[-1], len(t), len(m["draws"])))
    return len(t)


def main():
    st, out = sys.argv[1], sys.argv[2]
    dest = os.path.join(out, st)
    assert "unity/build" not in os.path.abspath(dest).replace("\\", "/").lower(), "never write into unity/Build"
    assert os.path.exists(os.path.join(dest, "arcstage.json")), "run arc_stage_export.py first"
    files = dict(ase.walk(open(f"{G}/stage/{st}.pac", "rb").read()))
    _mk, b = ase.model_of(files)
    model = ase.parse(b)
    wm, _parts = ase.worlds(b, model)
    gk = [v for k, v in files.items() if k.endswith("/gimmick_data.gmk")]
    if not gk:
        raise SystemExit("no gimmick_data.gmk in %s.pac: no stage show (st090 / st190 / st290 have no s_stage_datas row; notes/arcade_stage/gen/stage_table.py)" % st)
    gk = gk[0]
    lk = [v for k, v in files.items() if k.endswith("/laser_data.lsb")][0]
    rows = gimmicks(gk)
    mats = [m for m, _t in model["materials"]]
    mons = []
    for r in rows:
        if r["type"] != 6:
            continue
        w = r["w"] or 960
        h = r["h"] or 540
        hit = [m for m in mats if r["key"] and r["key"] in m]
        mons.append(dict(row=r["row"], name=r["name"], grp=r["grp"], sub=r["sub"], ef=r["ef"], w=w, h=h, key=r["key"], mats=hit))
        print("  monitor row %d %s grp %d sub %d ef %d %dx%d on %s" % (r["row"], r["name"], r["grp"], r["sub"], r["ef"], w, h, hit))
    collision(files, dest)
    laser_col, mon_col, part_col = colour_tables()
    names = [n["name"] for n in model["nodes"]]
    effs = []
    for r in rows:
        if r["type"] != 4:
            continue
        # 256910: row +0x53 != 0 follows a member (no st104 row), else one instance per model node whose name starts with
        # row +0x38 (strncmp, prefix length), else (no key) one at the origin
        hit = [n for n in names if r["key"] and n.startswith(r["key"])]
        effs.append(dict(row=r["row"], name=r["name"], grp=r["grp"], sub=r["sub"], ef=r["ef"], key=r["key"], colour=r["colour"],
                         b53=r["b53"], nodes=hit))
        print("  effect row %d %s grp %d ef %d colour %d follow %d on %s" % (r["row"], r["name"], r["grp"], r["ef"], r["colour"],
                                                                         r["b53"], hit))
    js = dict(v=1, stage=st, monitors=mons, lasers=lasers(rows, model, wm, b), lsb=lsb_records(lk),
              laserColors=laser_col, monitorColors=mon_col, effects=effs, particleColors=part_col)
    with open(os.path.join(dest, "arcfx.json"), "w", encoding="utf-8") as f:
        json.dump(js, f, indent=1)
    tex = common_entry("laserbeam1")
    assert tex is not None and tex[:4] == b"btx\0", "laserbeam1 not found"
    efxa.btx_png(tex, os.path.join(dest, "laserbeam1.png"))
    w, h = struct.unpack_from("<HH", tex, 8)
    print("  laserbeam1 %dx%d format %d" % (w, h, tex[0x10]))
    ed = os.path.join(dest, "efx")
    os.makedirs(ed, exist_ok=True)
    effects = []
    for eid in sorted({m["ef"] for m in mons + effs if m["ef"] > 0}):
        e = efx_export.export_effect(ed, eid)
        if e is None:
            print("  ef_%03d not in ef.pac" % eid)
        else:
            effects.append(e)
    # a texture record found in neither its efxa nor ef_common.pac: the tex entry of that name of another effect the stage
    # loads (371f90 -> 30fa70 looks the ResTex up by name in the renderer's resource table, which every loaded efxa's tex
    # entries join; that the table is shared across effects is read from 30fa70's call, not hooked: marked in the README)
    # texFrom: per texture record the stage effects owning that name ("" for own / common): the table holds only the effects
    # loaded for the live, so the port binds such a texture only while one of them is loaded (hook efx_more st104_1090001_md:
    # ef_144's kousi / gura1 with no owner loaded are not bound, the draw samples the previous draw's texture)
    pool = {}
    owners = {}
    for e in effects:
        _n, data = efxa.efxa_by_id(e["id"])
        for t in efxa.parse_efxa(data)[1]["entries"]:
            if t["tag"] == "tex":
                pool.setdefault(t["name"].lower(), t["data"])
                owners.setdefault(t["name"].lower(), []).append(e["id"])
    for e in effects:
        eff, _a = efxa.parse_efxa(efxa.efxa_by_id(e["id"])[1])
        e["texFrom"] = [""] * len(e["tex"])
        for k, t in enumerate(eff["textures"]):
            if e["tex"][k] or t["name"].lower() not in pool:
                continue
            png = "ef_%03d_t%d.png" % (e["id"], k)
            efxa.btx_png(pool[t["name"].lower()], os.path.join(ed, png))
            e["tex"][k] = png
            e["texMips"][k] = pool[t["name"].lower()][0x12] + 1
            e["texFrom"][k] = ",".join(str(x) for x in owners[t["name"].lower()] if x != e["id"])
            print("  ef_%03d texture %d %s: from another stage effect's tex entry %s" % (e["id"], k, t["name"], e["texFrom"][k]))
        if "" in e["tex"]:
            print("  ef_%03d textures resolving nowhere: %s" % (e["id"], [t["name"] for k, t in enumerate(eff["textures"]) if not e["tex"][k]]))
    with open(os.path.join(ed, "efx.json"), "w", encoding="utf-8") as f:
        json.dump(dict(v=1, effects=effects, outfits=[]), f, indent=1)
    print(f"{st}: {len(mons)} monitors, {len(js['lasers'])} laser rows, {len(js['lsb'])} laser records, {len(effects)} effects")


if __name__ == "__main__":
    main()
