"""Arcade .scd chart reader (MIDI-like). Header: 'Scor', size, record count, tempo (us per beat), ticks per beat (480).
Records from 0x60, 32 bytes: u16 index, u16 type, u32 tick, 8 bytes, u32 duration ticks, 12 bytes payload.
Checked on 0020: lyric tick 17280 at 346820 us/beat = frame 749.2, the first record of the matching .btlb lip track."""
import struct
def parse(p):
    _, size, n, tempo, tpb = struct.unpack_from("<4sIIII", p, 0)
    recs = []
    for k in range(n):
        o = 0x60 + 32 * k
        if o + 32 > len(p): break
        idx, typ, tick = struct.unpack_from("<HHI", p, o); dur = struct.unpack_from("<I", p, o + 16)[0]
        recs.append(dict(idx=idx, type=typ, tick=tick, dur=dur, pay=p[o + 8:o + 16] + p[o + 20:o + 32]))
    return dict(tempo=tempo, tpb=tpb, n=n, recs=recs)
def sec(tick, c): return tick * c["tempo"] / c["tpb"] / 1e6
