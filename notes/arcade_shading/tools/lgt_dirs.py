# Directional light records of every stage's light_data.lgt (s_light_datas, 0x34 bytes: u32 group mask, u32 type, colA,
# f32 yaw, f32 pitch, ...), in file order. gMeshDir (FUN_1400d26f0) takes the scene's FIRST directional light
# (FUN_14011d570: dir list +0xa8 element 0); FUN_14025f570 adds every record (FUN_14011d6c0) or, with its +0x381 flag set,
# only records with group bit 0. Prints per stage: the dir records (index, group, yaw, pitch) and whether both rules give the
# same first light.  usage (hostrun, /g = game, /o = hd_chars): arcshade's walk() reads the stage packs.
import sys, os, re, struct
sys.path.insert(0, "/o/scripts")
import arcshade as A
same = diff = 0
for f in sorted(os.listdir(A.G + "/stage")):
    if not re.match(r"st\d+\.pac$", f):
        continue
    for q, d in A.walk(open(A.G + "/stage/" + f, "rb").read()):
        if not q.endswith("light_data.lgt"):
            continue
        p = 0x0C; off = size = None
        while d[p:p + 4] == b"SYM\0":
            _sz, _fl, doff, noff, _h, dsz = struct.unpack_from("<IIQQII", d, p + 4); p += 36
            if d[noff:d.index(b"\0", noff)] == b"s_light_datas":
                off, size = doff, dsz
        recs = [d[off + 52 * k: off + 52 * k + 52] for k in range(size // 52)]
        dirs = [(k, struct.unpack_from("<I", e, 0)[0], struct.unpack_from("<2f", e, 0xc)) for k, e in enumerate(recs)
                if struct.unpack_from("<I", e, 4)[0] == 0]
        a = dirs[0][0] if dirs else None
        b = next((k for k, g, _ in dirs if g & 1), None)
        same += a == b; diff += a != b
        print(f[:-4], "records", len(recs), "dirs", [(k, g, round(y, 1), round(pt, 1)) for k, g, (y, pt) in dirs],
              "| first", a, "first with group bit 0", b)
print("first dir light the same under both rules on", same, "stages, different on", diff)
