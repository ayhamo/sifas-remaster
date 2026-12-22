"""Regenerate every installed arcade face file (Arcade/<live>/face_<music>.txt) with arc_face.py.

usage (host venv, from the checkout whose tools to use):
  .venv/Scripts/python.exe -I -X utf8 tools/arcade/batch/face_all.py [--hd] <Arcade dir> <work dir> [live ...]
    <Arcade dir>  the installed song folders to update in place (e.g. unity/BuildFace/Arcade; never through a junction)
    <work dir>    where arc_face.py writes (one folder per music, face_check.json kept there)
    live ...      only these lives (default: every folder with a face_*.txt)
    --hd          also the face block of every hd/c<id>_<outfit>.arch (ArcHd girls): hd_export.py again (work/run_wt.sh of
                  this checkout, the song's face_check.json clocks, output in <checkout>/notes/arcade_test/hdface_tmp, removed
                  after), installed packed (szpack) only when the new file equals the old one up to the face events (same
                  body, dance, poses, eye nodes); the PNGs it writes again are not installed.
Lineup per live: v5_list.txt (songs with a SIFAS MV, by live) or inventory.csv (arcade-only songs, live 90000 + music).
Face file keys: a borrowed-stage song's stage.txt "lineup" ids (stand-ins of the HD girls included), else the SIFAS id of
each arcade id (arc_face.py sid).
Clock check: every installed E line (expression eye: key, start, index, weight) must start where one of arc_face.py's does
(the port changed their ends and eases and adds the zero-length records, not their starts), else the installed file stays
and the live is reported. A live without E lines in the installed file is reported as unchecked.
"""
import csv
import glob
import json
import os
import re
import shutil
import struct
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__)).replace("\\", "/")
MAIN = (__import__("os").environ["SIFAS_DEV"] + r"")
B = MAIN + "/notes/arcade_test/batch"
HD = "--hd" in sys.argv[1:3]
if HD: sys.argv.remove("--hd")
ARC, WORK = sys.argv[1], os.path.abspath(sys.argv[2]).replace("\\", "/")
ONLY = set(sys.argv[3:])
ROOT = os.path.dirname(os.path.dirname(os.path.dirname(HERE)))   # the checkout of these tools
sid = lambda a: a + 90 if a > 10 else a

v5 = {r[1]: (r[0], [int(x) for x in r[2].split(",")]) for r in (l.split() for l in open(B + "/v5_list.txt")) if len(r) >= 3}
inv = {int(r["music"]): [int(x) for x in r["lineup"].split()] for r in csv.DictReader(open(B + "/inventory.csv", encoding="utf-8"))}


def lineup(live, music):
    if live in v5 and v5[live][0] == music: return v5[live][1]
    if int(live) >= 90000 and int(music) in inv: return inv[int(music)]
    return None


def hd_keys(d, lu):
    """face keys in lineup order: a borrowed-stage song's stage.txt "lineup" line (the SIFAS ids arc_stage.py gave the
    lineup, stand-ins of the HD girls included), else the SIFAS id of each arcade id"""
    st = d + "/stage.txt"
    for l in (open(st) if os.path.exists(st) else []):
        f = l.split()
        if f and f[0] == "lineup" and len(f) - 1 == len(lu): return [int(x) for x in f[1:]]
    return [sid(a) for a in lu]


def face_block(b):
    """offset of a .arch v2+ face event block (i32 count, count x 24 bytes "<ffifff" t0 t1 morph w ein eout, then the two eye
    node ids at the end): the first count that matches and whose events all read as events (a float of an event can look
    like a small count)"""
    for ne in range(1, len(b) // 24):
        o = len(b) - 8 - 24 * ne - 4
        if o < 0: return None
        if struct.unpack_from("<i", b, o)[0] != ne: continue
        ev = [struct.unpack_from("<ffifff", b, o + 4 + 24 * i) for i in range(ne)]
        if all(0 <= m < 1000 and t1 >= t0 > -1e3 and t1 < 1e5 and 0 <= w <= 2 and 0 <= ei < 1e3 and 0 <= eo < 1e3 for t0, t1, m, w, ei, eo in ev):
            return o
    return None


def elines(p):
    return {(f[1], round(float(f[2]), 3), f[4], f[5]) for f in (l.split() for l in open(p)) if f and f[0] == "E"}


os.makedirs(WORK, exist_ok=True)
env = dict(os.environ, DRUN_T=HERE, DRUN_N=WORK)
done, kept, unchecked, failed, hdres = [], [], [], [], []
sys.path.insert(0, os.path.dirname(HERE))
import szpack as SZ  # noqa: E402  (tools/arcade/szpack.py)
for d in sorted(glob.glob(ARC + "/*/")):
    d = d.rstrip("/\\").replace("\\", "/"); live = os.path.basename(d)
    if ONLY and live not in ONLY: continue
    fs = glob.glob(d + "/face_*.txt")
    if len(fs) != 1: continue
    music = re.match(r"face_(\d+)\.txt", os.path.basename(fs[0])).group(1)
    lu = lineup(live, music)
    if lu is None: failed.append((live, "no lineup")); continue
    keys = hd_keys(d, lu)
    r = subprocess.run(["bash", HERE + "/drun.sh", "/t/arc_face.py", music, "/n/" + music, ",".join(map(str, lu)), "-", "char", live,
                        ",".join(map(str, keys))], env=env, capture_output=True, text=True)
    new = f"{WORK}/{music}/face_{music}.txt"
    if r.returncode or not os.path.exists(new): failed.append((live, (r.stderr or r.stdout).strip().splitlines()[-1:])); continue
    eo, en = elines(fs[0]), elines(new)
    # a preset whose eye part is only clip 100 (blink) plays as K lines since 12-09 (arc_face.py), no E line: the old E line
    # (key, start, index 1, weight 1) of such a preset is the one arc_face.py lists in face_check.json preset_blinks
    pbl = json.load(open(f"{WORK}/{music}/face_check.json")).get("preset_blinks", [])   # both rounded to 3 places: 1 ms apart at most
    eo = {e for e in eo if not (e not in en and e[2] == "1" and float(e[3]) == 1.0 and any(k == e[0] and abs(t - e[1]) <= 0.0011 for k, t in pbl))}
    if not eo <= en: kept.append((live, len(eo & en), len(eo), len(en))); continue
    c = json.load(open(f"{WORK}/{music}/face_check.json"))
    # a face file is installed only with a measured clock (arc_face.py writes none without one; a check here as well, and the
    # HD pass below needs both lags as numbers: a "not measured" used to end the whole loop half way)
    if not isinstance(c.get("lip_lag"), float) or (HD and not isinstance(c.get("expr_lag"), float)):
        failed.append((live, "no lip / expression clock: %r / %r" % (c.get("lip_lag"), c.get("expr_lag")))); continue
    if not eo: unchecked.append(live)
    open(fs[0], "w", newline="\n").write(open(new).read())
    done.append(live)
    print(live, music, "blinks", sum(c.get("blinks", {}).values()), "lines", {k: c.get(k) for k in ("eye_lines", "mouth_lines", "blink_lines", "look_lines")}, flush=True)
    if HD:
        for f in sorted(glob.glob(d + "/hd/c*_*.arch")):
            m = re.match(r"c(\d+)_(.+)\.arch$", os.path.basename(f)); key, outfit = int(m.group(1)), m.group(2)
            if key not in keys: hdres.append((live, os.path.basename(f), "id not in the lineup")); continue
            tmp = ROOT + "/notes/arcade_test/hdface_tmp/" + live
            e2 = dict(os.environ, HD_CHAR=str(lu[keys.index(key)]), HD_ID=str(key), HD_OUTFIT=outfit, HD_SONG=music,
                      HD_LAG=repr(float(c["lip_lag"])), HD_XLAG=repr(float(c["expr_lag"])), HD_OUT="/w/hdface_tmp/" + live, WT=ROOT)
            r = subprocess.run(["bash", ROOT + "/notes/arcade_test/hd_chars/work/run_wt.sh", "scripts/hd_export.py"], env=e2,
                               capture_output=True, text=True, cwd=ROOT)
            nf = tmp + "/" + os.path.basename(f)
            if r.returncode or not os.path.exists(nf):
                hdres.append((live, os.path.basename(f), "hd_export failed: " + " ".join((r.stderr or r.stdout).strip().splitlines()[-1:])))
            else:
                old, new = SZ.read_bytes(f), open(nf, "rb").read()
                bo, bn = face_block(old), face_block(new)
                if bo is None or bn is None or old[:bo] != new[:bn] or old[-8:] != new[-8:]:
                    hdres.append((live, os.path.basename(f), "kept: differs outside the face events"))
                else:
                    pk = SZ.pack_bytes(new, ".arch") if open(f, "rb").read(4) == SZ.MAGIC else new
                    if SZ.unpack_bytes(pk) != new: raise RuntimeError("szpack round trip failed: " + f)
                    open(f + ".part", "wb").write(pk); os.replace(f + ".part", f)
                    hdres.append((live, os.path.basename(f), [l for l in r.stdout.splitlines() if l.startswith("face:")][:1]))
            shutil.rmtree(tmp, ignore_errors=True)
        print("  hd:", [x for x in hdres if x[0] == live], flush=True)
print("updated", len(done), "| kept (E lines differ: clock or data changed)", kept, "| no E lines to check", unchecked, "| failed", failed)
if HD:
    shutil.rmtree(ROOT + "/notes/arcade_test/hdface_tmp", ignore_errors=True)
    print("hd .arch:", hdres)
