"""Placement of an arcade formation on a borrowed SIFAS stage (BS-12, guesswork_review/followup_placement_exporter.md), shared by
arc_stage.py (the place line of stage.txt) and nomv_list.py (the donor choice). Paths are the drun.sh mounts.
The donor's place.txt offset fits the DONOR's arcade formation onto its SIFAS members; arcade formations do not share a z
origin (Takaramonozu songs: median hips z -0.4 .. +1.8 m). So:
  1 centre: the song's arcade formation centroid (median hips z over all members and the played frames) goes on the donor MV's
    SIFAS formation centroid, which the donor fit gives as pz + S x the donor's own arcade median hips z (within 0.11 m of the
    measured SIFAS heads on 10046, 10049 and 11060). x stays the donor's (every formation is centred).
  2 depth clamp: a song formation deeper than the donor's would, centred, put its front row past the donor members' front-most
    spot (91370 / 91380 on 11036: z 5.1 against 3.9, faces cut by close-ups). Front row = p90 of the song's z, back row = p10;
    the donor's front-most / back-most = max / min of its z over its played frames (SIFAS song length = its bgm). The shift
    keeps the front row at or behind the donor's front-most and the back row at or before its back-most, nearest to the
    centred z; when both cannot hold, the front wins.
cost = |shift| + what still sticks out behind: how badly the donor's spots fit the song (0 = centred and inside them)."""
import glob, json, os, struct, wave
from statistics import median

def _rb(path):
    """plain bytes of a data file, plain or packed (SZPK: tools/arcade/szpack.py, the player's PackedFile.cs format)"""
    b = open(path, "rb").read()
    if b[:4] != b"SZPK": return b
    import os, sys
    d = os.path.dirname(os.path.abspath(__file__))
    while not os.path.isfile(os.path.join(d, "tools", "arcade", "szpack.py")) and os.path.dirname(d) != d: d = os.path.dirname(d)
    sys.path.insert(0, os.path.join(d, "tools", "arcade")); import szpack
    return szpack.unpack_bytes(b)

S = 1.043   # WorldScale, the SIFAS/arcade hips height ratio the player computes per song (1.0414-1.0478 in its logs)


def hips_z(d, length=None):
    """sorted arcade hips z of every member and frame the player shows, from <d>/c*.arcd (the hips track of ArcPlace.cs
    ReadHips, versions 2-5): dance clock = SIFAS t + <d>/offset.txt, t from 0 to length (to the end of the dance without one).
    The frames before the offset are the arcade pre-roll, never played (91370: all 9 girls wait on the back line for it)"""
    off = float(open(f"{d}/offset.txt").read().split()[0])
    zs = []
    for fn in sorted(glob.glob(f"{d}/c*.arcd")):
        b = _rb(fn)
        if b[:4] != b"ARCD": continue
        ver, frames, fps = struct.unpack_from("<2if", b, 4); o = 12 + 16 + (24 if ver >= 4 else 0)
        if not 2 <= ver <= 5: continue
        nb, = struct.unpack_from("<i", b, o); o += 4
        for _ in range(nb):
            for _ in range(4): o += 1 + b[o]
            o += 12 + (12 if ver >= 3 else 0) + (4 if ver >= 5 else 0)
        i0, i1 = round(off * fps), frames if length is None else min(frames, round((off + length) * fps) + 1)
        zs += [struct.unpack_from("<f", b, o + 12 * i + 8)[0] for i in range(max(0, i0), i1)]
    return sorted(zs)


def wav_len(f):
    """audio length in s: a WAV read directly; any other stream (the library's .awb, an installed .hca; the decoded WAVs
    are gone since the 12-13 cleanup) from vgmstream's header metadata (-m: stream total samples / sample rate)"""
    if open(f, "rb").read(4) == b"RIFF":
        with wave.open(f) as w: return w.getnframes() / w.getframerate()
    import re, vgm
    m = vgm.run(["-m", f], capture_output=True, text=True, check=True).stdout
    n, r = re.search(r"stream total samples: (\d+)", m), re.search(r"sample rate: (\d+) Hz", m)
    if not n or not r: raise SystemExit(f"{f}: no length in the vgmstream metadata")
    return int(n.group(1)) / int(r.group(1))


def donor_z(donor_mv, donor_live, pz, inv):
    """(SIFAS centroid, back-most, front-most) z of a donor MV, from its own arcade dance (/o/songs/<music>) and place z"""
    dm = next(r["music"] for r in inv if r["sifas_live"] == str(donor_live) and int(r["music"]) < 6000)
    mv = f"/slib/win/mvs/{donor_mv}"
    # the export folder /o/songs/<music>, or (after the songs/ cleanup) the installed data folder of the donor live, mapped
    # at /b by regen_stage.sh (unity/Build/Arcade/<live>: the same c*.arcd and offset.txt)
    dd = next((d for d in ("/o/songs/%04d" % int(dm), f"/b/{donor_live}") if os.path.exists(f"{d}/offset.txt")), "/o/songs/%04d" % int(dm))
    zd = hips_z(dd, wav_len(f"{mv}/{json.load(open(mv + '/manifest.json', encoding='utf-8'))['bgm_file']}"))
    if not zd: raise SystemExit(f"no arcade hips for the donor {donor_live} (/o/songs/{int(dm):04d})")
    return pz + S * median(zd), pz + S * zd[0], pz + S * zd[-1]


def place_z(zs, donor):
    """song hips z (sorted, hips_z) on a donor (donor_z) -> (z, centred z, shift, cost, front wins)"""
    cd, dback, dfront = donor
    zc = cd - S * median(zs)
    front, back = zc + S * zs[9 * len(zs) // 10], zc + S * zs[len(zs) // 10]
    lo, hi = dback - back, dfront - front   # allowed shifts: >= lo keeps the back row, <= hi keeps the front row
    shift = hi if lo > hi else min(max(0.0, lo), hi)
    return zc + shift, zc, shift, abs(shift) + max(0.0, lo - shift), lo > hi
