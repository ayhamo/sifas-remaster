"""Packed player data files (SZPK): lossless, the player's PackedFile.cs reads them and the plain files alike.

Format (little endian), the same name as the plain file (c01.arcd, c101_d090.arch, ...):
  "SZPK" i32 version 1, i64 raw length, i32 filter (0 none, 1 column delta)
  filter 1: i32 head length, i32 order (1 or 2), i32 rows, i32 sections, per section i32 element size (2 or 4), i32 columns
  then a raw deflate stream of the filtered bytes (raw length of them)
Filter 1 keeps the first <head length> bytes, then per section (rows x columns integers, row-major, exactly to the end of the
file) stores the order-th difference along the rows (wrapping integer arithmetic, floats as their bit patterns), split into
byte planes (byte 0 of every element, then byte 1, ...). The inverse is exact.

  .arch, vcol.bin (outfits)   filter 0
  .arcd (dances)    filter 1 order 2: hips (rows x 3 float), feet (x 6), v4+ anchors (x 15), rotations (rows x bones*4 int16)
  .arcs (finger scale) filter 1 order 2: scales (rows x scaled*3 int16)
  .arct (twist helpers) filter 1 order 2: rotations (rows x helpers*4 int16), v2 scales (rows x scaled*3 int16)

usage:
  szpack.py pack <src dir> <dst dir> [--kinds arch,arcd,arcs,arct] [--jobs 8]   copy src to dst (new folder), packing those kinds
  szpack.py verify <src dir> <dst dir>      every dst file, unpacked, equals the src file byte for byte (and no file is missing)
  szpack.py unpack <file> <out file>        one file back to its plain bytes
  szpack.py stat <file>                     what a file is
  szpack.py packin <dir> [--names vcol.bin] [--kinds arch]   pack those files in place (a copy, never the installed data)
  szpack.py dedupe <outfits dir>           textures several outfits share byte for byte -> <outfits>/_shared (in place: a copy)
  szpack.py png <dir> [--jobs 8]            lossless PNG re-encode in place (oxipng, colour type kept; a copy)
  szpack.py verifytex <src> <dst>           plain outfits vs packed + deduped + re-encoded: pixels / bytes equal, none missing
In Python tools: from szpack import read_bytes (plain or packed file -> plain bytes).
"""
import argparse, os, shutil, struct, sys, zlib
from concurrent.futures import ProcessPoolExecutor

import numpy as np

MAGIC = b"SZPK"


# ---------------- filter 1
def _diff(x, order):
    for _ in range(order): x = np.concatenate([x[:1], x[1:] - x[:-1]])   # wraps in the integer dtype
    return x


def _integ(x, order):
    for _ in range(order): x = np.cumsum(x, axis=0, dtype=x.dtype)
    return x


def _planes(x):
    k = x.dtype.itemsize
    return np.frombuffer(np.ascontiguousarray(x).tobytes(), np.uint8).reshape(-1, k).T.tobytes()


def _unplanes(b, dt, n):
    k = np.dtype(dt).itemsize
    return np.frombuffer(np.frombuffer(b, np.uint8).reshape(k, n).T.tobytes(), dt)


def sections(b, ext):
    """(head length, rows, [(element size, columns), ...]) of a plain file, or None: no filter for it."""
    if ext == ".arcd":
        if b[:4] != b"ARCD": return None
        ver, frames = struct.unpack_from("<ii", b, 4); o = 12 + 16 + (24 if ver >= 4 else 0)
        nb = struct.unpack_from("<i", b, o)[0]; o += 4
        for _ in range(nb):
            for _ in range(4): o += 1 + b[o]
            o += 12 + (12 if ver >= 3 else 0) + (4 if ver >= 5 else 0)
        secs = [(4, 3), (4, 6)] + ([(4, 15)] if ver >= 4 else []) + [(2, nb * 4)]
        if o + frames * sum(k * c for k, c in secs) != len(b): return None
        return o, frames, secs
    if ext == ".arcs":
        if b[:4] != b"ARCS": return None
        nfr, nb = struct.unpack_from("<ii", b, 8); o = 16 + nb * 16
        ns = struct.unpack_from("<i", b, o)[0]; o += 4 + ns * 4
        if o + nfr * ns * 6 != len(b): return None
        return o, nfr, [(2, ns * 3)]
    if ext == ".arct":
        if b[:4] != b"ARCT": return None
        ver, nfr, n = struct.unpack_from("<iii", b, 4); o = 16
        for _ in range(n): o += 1 + b[o]
        ns = 0
        if ver >= 2: ns = struct.unpack_from("<i", b, o)[0]; o += 4 + ns * 4
        if o + nfr * (n * 8 + ns * 6) != len(b): return None
        return o, nfr, [(2, n * 4)] + ([(2, ns * 3)] if ns else [])
    return None


def pack_bytes(b, ext, order=2, level=9):
    s = sections(b, ext)
    if s is None:
        hdr = MAGIC + struct.pack("<iqi", 1, len(b), 0); body = b
    else:
        head, rows, secs = s; parts = [b[:head]]; o = head
        for k, c in secs:
            dt = np.int16 if k == 2 else np.int32
            x = np.frombuffer(b, dt, rows * c, o).reshape(rows, c); o += rows * c * k
            parts.append(_planes(_diff(x.copy(), order)))
        body = b"".join(parts)
        hdr = MAGIC + struct.pack("<iqi", 1, len(b), 1) + struct.pack("<4i", head, order, rows, len(secs)) + b"".join(struct.pack("<2i", k, c) for k, c in secs)
    co = zlib.compressobj(level, zlib.DEFLATED, -15, 9)
    return hdr + co.compress(body) + co.flush()


def unpack_bytes(p):
    if p[:4] != MAGIC: return p
    ver, raw, filt = struct.unpack_from("<iqi", p, 4); o = 20
    if ver != 1: raise ValueError("SZPK version %d" % ver)
    secs = []
    if filt == 1:
        head, order, rows, ns = struct.unpack_from("<4i", p, o); o += 16
        for _ in range(ns): secs.append(struct.unpack_from("<2i", p, o)); o += 8
    body = zlib.decompress(p[o:], -15)
    if len(body) != raw: raise ValueError("SZPK: %d bytes, header says %d" % (len(body), raw))
    if filt == 0: return body
    out = [body[:head]]; o = head
    for k, c in secs:
        dt = np.int16 if k == 2 else np.int32; n = rows * c
        out.append(_integ(_unplanes(body[o:o + n * k], dt, n).reshape(rows, c).copy(), order).tobytes()); o += n * k
    r = b"".join(out)
    if len(r) != raw: raise ValueError("SZPK: sections give %d bytes of %d" % (len(r), raw))
    return r


def read_bytes(path):
    with open(path, "rb") as f: return unpack_bytes(f.read())


# ---------------- folders
def _pack_one(args):
    src, dst, ext = args
    b = open(src, "rb").read()
    if b[:4] == MAGIC: shutil.copy2(src, dst); return len(b), len(b)
    p = pack_bytes(b, ext)
    if unpack_bytes(p) != b: raise RuntimeError("round trip failed: " + src)
    if len(p) >= len(b): shutil.copy2(src, dst); return len(b), len(b)
    with open(dst + ".part", "wb") as f: f.write(p)
    os.replace(dst + ".part", dst); shutil.copystat(src, dst)
    return len(b), len(p)


def _files(root):
    for d, ds, fs in os.walk(root):
        ds.sort()
        for f in sorted(fs): yield os.path.relpath(os.path.join(d, f), root)


def cmd_pack(a):
    kinds = {"." + k.strip(".") for k in a.kinds.split(",")}
    if os.path.exists(a.dst) and os.listdir(a.dst): sys.exit("pack: %s exists and is not empty" % a.dst)
    jobs, tot = [], {}
    for rel in _files(a.src):
        s, d = os.path.join(a.src, rel), os.path.join(a.dst, rel); os.makedirs(os.path.dirname(d), exist_ok=True)
        ext = os.path.splitext(rel)[1].lower()
        if ext in kinds: jobs.append((s, d, ext))
        else: shutil.copy2(s, d)
    with ProcessPoolExecutor(a.jobs) as ex:
        for (s, d, ext), (n0, n1) in zip(jobs, ex.map(_pack_one, jobs, chunksize=4)):
            t = tot.setdefault(ext, [0, 0, 0]); t[0] += n0; t[1] += n1; t[2] += 1
    for ext, (n0, n1, c) in sorted(tot.items()):
        print("%-6s %5d files %8.3f GB -> %8.3f GB (%.1f %%)" % (ext, c, n0 / 2 ** 30, n1 / 2 ** 30, 100 * n1 / max(n0, 1)))


def _packin_one(args):
    p, ext = args
    b = open(p, "rb").read()
    if b[:4] == MAGIC: return len(b), len(b)
    c = pack_bytes(b, ext)
    if unpack_bytes(c) != b: raise RuntimeError("round trip failed: " + p)
    if len(c) >= len(b): return len(b), len(b)
    st = os.stat(p)
    with open(p + ".part", "wb") as f: f.write(c)
    os.replace(p + ".part", p); os.utime(p, ns=(st.st_atime_ns, st.st_mtime_ns))
    return len(b), len(c)


def cmd_packin(a):
    """pack the files named <name> (e.g. vcol.bin) or of the given kinds under dir in place (a copy: never the installed data)"""
    kinds = {"." + k.strip(".") for k in a.kinds.split(",")} if a.kinds else set(); names = set(a.names.split(",")) if a.names else set()
    jobs = [(os.path.join(a.dir, r), os.path.splitext(r)[1].lower()) for r in _files(a.dir) if os.path.basename(r) in names or os.path.splitext(r)[1].lower() in kinds]
    with ProcessPoolExecutor(a.jobs) as ex: r = list(ex.map(_packin_one, jobs, chunksize=8))
    print("packin: %d files %.3f GB -> %.3f GB" % (len(jobs), sum(x for x, _ in r) / 2 ** 30, sum(y for _, y in r) / 2 ** 30))


def _verify_one(args):
    s, d = args
    return read_bytes(d) == read_bytes(s)   # a source file that is already packed was copied as it is


def cmd_verify(a):
    rs, rd = sorted(_files(a.src)), sorted(_files(a.dst))
    if rs != rd: sys.exit("verify: file lists differ: only in src %s, only in dst %s" % (sorted(set(rs) - set(rd))[:10], sorted(set(rd) - set(rs))[:10]))
    with ProcessPoolExecutor(a.jobs) as ex:
        ok = list(ex.map(_verify_one, [(os.path.join(a.src, r), os.path.join(a.dst, r)) for r in rs], chunksize=8))
    bad = [r for r, k in zip(rs, ok) if not k]
    packed = sum(1 for r in rd if open(os.path.join(a.dst, r), "rb").read(4) == MAGIC)
    print("verify: %d files, %d packed, %d differ%s" % (len(rs), packed, len(bad), (": " + ", ".join(bad[:10])) if bad else ""))
    sys.exit(1 if bad else 0)


# ---------------- outfit textures
def cmd_dedupe(a):
    """<outfits>/<outfit>/<name>.png that several outfits carry byte for byte (the most common content of that name) ->
    one copy in <outfits>/_shared/<name>.png, the outfit copies removed (ArcHd.TexFile falls back to _shared). icon.png stays."""
    import collections, hashlib
    sh = os.path.join(a.dir, "_shared"); os.makedirs(sh, exist_ok=True)
    byname = collections.defaultdict(list)
    for o in sorted(os.listdir(a.dir)):
        d = os.path.join(a.dir, o)
        if o == "_shared" or not os.path.isdir(d): continue
        for f in sorted(os.listdir(d)):
            if f.lower().endswith(".png") and f != "icon.png": byname[f].append(os.path.join(d, f))
    freed = moved = 0
    for n, ps in sorted(byname.items()):
        if len(ps) < 2 or os.path.exists(os.path.join(sh, n)): continue
        h = {p: hashlib.sha1(open(p, "rb").read()).hexdigest() for p in ps}
        k, c = collections.Counter(h.values()).most_common(1)[0]
        if c < 2: continue
        same = [p for p in ps if h[p] == k]
        shutil.copy2(same[0], os.path.join(sh, n))
        for p in same: freed += os.path.getsize(p); os.remove(p)
        freed -= os.path.getsize(os.path.join(sh, n)); moved += 1
    print("dedupe: %d names into _shared, %.3f GB freed" % (moved, freed / 2 ** 30))


def _png_one(p):
    import io, oxipng
    from PIL import Image
    b = open(p, "rb").read()
    c = oxipng.optimize_from_memory(b, level=4, strip=oxipng.StripChunks.safe(), optimize_alpha=False, bit_depth_reduction=False,
                                    color_type_reduction=False, palette_reduction=False, grayscale_reduction=False, interlace=None)
    if len(c) >= len(b): return len(b), len(b)
    x, y = Image.open(io.BytesIO(b)), Image.open(io.BytesIO(c)); x.load(); y.load()
    if x.mode != y.mode or x.size != y.size or x.tobytes() != y.tobytes() or y.info.get("interlace", 0): raise RuntimeError("oxipng changed " + p)
    with open(p + ".part", "wb") as f: f.write(c)
    os.replace(p + ".part", p)
    return len(b), len(c)


def cmd_png(a):
    """every .png under dir re-encoded losslessly (oxipng: same colour type and bit depth, not interlaced, pixels checked)"""
    ps = [os.path.join(a.dir, r) for r in _files(a.dir) if r.lower().endswith(".png")]
    with ProcessPoolExecutor(a.jobs) as ex: r = list(ex.map(_png_one, ps, chunksize=8))
    print("png: %d files %.3f GB -> %.3f GB" % (len(ps), sum(x for x, _ in r) / 2 ** 30, sum(y for _, y in r) / 2 ** 30))


def _pix_one(args):
    from PIL import Image
    s, d = args
    x, y = Image.open(s), Image.open(d); x.load(); y.load()
    return x.mode == y.mode and x.size == y.size and x.tobytes() == y.tobytes() and not y.info.get("interlace", 0)


def cmd_verifytex(a):
    """every png of the plain outfits folder against its packed counterpart (own copy, else _shared/<name>): same pixels and
    PNG mode; every other file byte for byte (packed ones unpacked); nothing missing"""
    rs = list(_files(a.src)); jobs = []; bad = []; missing = []
    for r in rs:
        s, d = os.path.join(a.src, r), os.path.join(a.dst, r)
        if not os.path.exists(d) and r.lower().endswith(".png"):
            d = os.path.join(a.dst, "_shared", os.path.basename(r))
        if not os.path.exists(d): missing.append(r); continue
        jobs.append((r, s, d))
    with ProcessPoolExecutor(a.jobs) as ex:
        px = list(ex.map(_pix_one, [(s, d) for r, s, d in jobs if r.lower().endswith(".png")], chunksize=16))
        by = list(ex.map(_verify_one, [(s, d) for r, s, d in jobs if not r.lower().endswith(".png")], chunksize=8))
    bad = [r for (r, s, d), k in zip([j for j in jobs if j[0].lower().endswith(".png")], px) if not k] + \
          [r for (r, s, d), k in zip([j for j in jobs if not j[0].lower().endswith(".png")], by) if not k]
    print("verifytex: %d files (%d png by pixels, %d by bytes), %d missing, %d differ %s" % (len(rs), len(px), len(by), len(missing), len(bad), (missing + bad)[:10]))
    sys.exit(1 if bad or missing else 0)


def main():
    ap = argparse.ArgumentParser(); sp = ap.add_subparsers(dest="cmd", required=True)
    p = sp.add_parser("dedupe"); p.add_argument("dir")
    p = sp.add_parser("packin"); p.add_argument("dir"); p.add_argument("--names"); p.add_argument("--kinds"); p.add_argument("--jobs", type=int, default=8)
    p = sp.add_parser("png"); p.add_argument("dir"); p.add_argument("--jobs", type=int, default=8)
    p = sp.add_parser("verifytex"); p.add_argument("src"); p.add_argument("dst"); p.add_argument("--jobs", type=int, default=8)
    p = sp.add_parser("pack"); p.add_argument("src"); p.add_argument("dst"); p.add_argument("--kinds", default="arch,arcd,arcs,arct"); p.add_argument("--jobs", type=int, default=8)
    p = sp.add_parser("verify"); p.add_argument("src"); p.add_argument("dst"); p.add_argument("--jobs", type=int, default=8)
    p = sp.add_parser("unpack"); p.add_argument("file"); p.add_argument("out")
    p = sp.add_parser("stat"); p.add_argument("file")
    a = ap.parse_args()
    if a.cmd in ("dedupe", "png", "verifytex", "packin"): {"dedupe": cmd_dedupe, "png": cmd_png, "verifytex": cmd_verifytex, "packin": cmd_packin}[a.cmd](a)
    elif a.cmd == "pack": cmd_pack(a)
    elif a.cmd == "verify": cmd_verify(a)
    elif a.cmd == "unpack": open(a.out, "wb").write(read_bytes(a.file))
    else:
        b = open(a.file, "rb").read()
        if b[:4] != MAGIC: print("plain, %d bytes" % len(b))
        else:
            ver, raw, filt = struct.unpack_from("<iqi", b, 4); print("SZPK v%d filter %d: %d bytes packed, %d raw (%.1f %%)" % (ver, filt, len(b), raw, 100 * len(b) / raw))


if __name__ == "__main__":
    main()
