"""Arcade archive walking and BLBN symbol tables, importable (same code as probe_music.py's head, which other tools exec).
walk(bytes): every (tag, name, payload) in an ARC / BMAR / cmp archive, recursively. syms(payload): {symbol: (offset, size)}."""
import struct
from pac_list import parse_arc, unpack_cmp


def walk(b):
    if b[:4] == b"cmp\0": b = unpack_cmp(b)
    if b[:4] == b"BMAR": b = b[8:]
    if b[:4] != b"ARC\0": return
    try: L = parse_arc(b)
    except AssertionError: return
    for tag, name, off, size, h in L:
        p = b[off:off + size]
        if p[:4] == b"cmp\0": p = unpack_cmp(p)
        yield tag, name, p
        yield from walk(p)


def syms(b):
    p = 0x0C; out = {}
    while b[p:p + 4] == b"SYM\0":
        _sz, _fl, doff, noff, h, dsz = struct.unpack_from("<IIQQII", b, p + 4); p += 36
        out[b[noff:b.index(b"\0", noff)].decode()] = (doff, dsz)
    return out
