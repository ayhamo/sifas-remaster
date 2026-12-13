"""Arcade song timeline (.btlb, magic BTL\0) reader/writer.

Layout (u32 little endian unless noted):
  0x00 'BTL\0', ntracks, npairs, nrecs, unk (kept), name_off (relative to 0x14)
  0x18 tracks: ntracks x (i32 kind, u32 sub, u32 npairs_in_track, u32 byte offset into the pair table)
       pairs : npairs x (u32 flag 1 = clip start / 0 = clip end, u32 record offset from the record area)
       records: nrecs x (u32 start_frame, u32 length_frames, u16 type, u16 payload_size, u32 0, payload)
       name  : NUL-terminated source path (offset 0x14 + name_off)
Times are frames at 60 fps. Track (3,1) / (3,2) carry stage-gimmick events (types 0xC9..0xD4 go to
StageGimmickController::receive_gimmickEvent; sub 1 = normal, sub 2 = the alternate mode).
"""
import struct


def parse(b):
    assert b[:4] == b"BTL\0"
    nt, npair, nrec, unk, name_off = struct.unpack_from("<5I", b, 4)
    tracks = [list(struct.unpack_from("<iIII", b, 0x18 + 16 * i)) for i in range(nt)]
    pbase = 0x18 + 16 * nt
    pairs = [struct.unpack_from("<II", b, pbase + 8 * i) for i in range(npair)]
    rbase = p = pbase + 8 * npair
    recs, at = [], {}
    for i in range(nrec):
        s, d, k, sz, z = struct.unpack_from("<IIHHI", b, p)
        at[p - rbase] = i
        recs.append([s, d, k, b[p + 16:p + 16 + sz], z]); p += 16 + sz
    name = b[0x14 + name_off:]
    out = []
    for kind, sub, n, off in tracks:
        tp = [(fl, at[ro]) for fl, ro in pairs[off // 8: off // 8 + n]]
        out.append({"kind": kind, "sub": sub, "pairs": tp})
    return {"unk": unk, "tracks": out, "recs": recs, "name": name, "rec_end": p}


def build(t):
    recs = t["recs"]; offs = []; body = bytearray()
    for s, d, k, pay, z in recs:
        offs.append(len(body)); body += struct.pack("<IIHHI", s, d, k, len(pay), z) + pay
    pairs = bytearray(); th = bytearray(); n = 0
    for tr in t["tracks"]:
        th += struct.pack("<iIII", tr["kind"], tr["sub"], len(tr["pairs"]), 8 * n)
        for fl, ri in tr["pairs"]:
            pairs += struct.pack("<II", fl, offs[ri]); n += 1
    head = b"BTL\0" + struct.pack("<5I", len(t["tracks"]), n, len(recs), t["unk"], 0)
    out = bytearray(head + th + pairs + body)
    struct.pack_into("<I", out, 0x14, len(out) - 0x14)
    return bytes(out + t["name"])


def event_time(rec, flag):
    return rec[0] + (0 if flag else rec[1])


def add_clip(t, kind, sub, start, length, typ, payload):
    """Append a record and put its start/end pairs into the track (kind, sub), keeping the pair list in time order
    (ties: new entries go after existing ones with the same time)."""
    tr = next(x for x in t["tracks"] if x["kind"] == kind and x["sub"] == sub)
    t["recs"].append([start, length, typ, payload, 0]); ri = len(t["recs"]) - 1
    for fl in (1, 0):
        tm = event_time(t["recs"][ri], fl)
        i = 0
        while i < len(tr["pairs"]) and event_time(t["recs"][tr["pairs"][i][1]], tr["pairs"][i][0]) <= tm:
            i += 1
        tr["pairs"].insert(i, (fl, ri))
