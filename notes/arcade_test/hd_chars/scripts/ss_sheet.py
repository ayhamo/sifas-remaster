"""Contact sheet + log checks for one player render of an arcade-HD song (Saint Snow, SAINT_SNOW.md).
Run: host venv via tools/pyhost/hostrun.py (--map /deps=; was Docker python:3.12-slim -I): ss_sheet.py <render dir> <out png> [tiles, default 12]
Render dir = a player -record run (rec_*.png + log.txt, made with -archdtrack <id>). Prints one JSON line of checks:
HD girls built, their final scale and standing head height, the median head-above-feet height over the song ([ARCHDH]), exceptions, frames, and from [ARCTRACK] the share of samples with the tracked girl's head
on screen and her head-above-feet height in the frame (both only describe the camera, not errors)."""
import glob
import json
import os
import re
import sys

sys.path[:0] = ["/deps", "/o/work/deps"]
from PIL import Image, ImageDraw  # noqa: E402

src, out = sys.argv[1], sys.argv[2]
n = int(sys.argv[3]) if len(sys.argv) > 3 else 12
log = open(os.path.join(src, "log.txt"), encoding="utf-8", errors="replace").read()
pngs = sorted(glob.glob(os.path.join(src, "rec_*.png")))
pick = [pngs[round(i * (len(pngs) - 1) / max(1, n - 1))] for i in range(min(n, len(pngs)))]
W, H, C = 640, 360, 4
sheet = Image.new("RGB", (W * C, (H + 22) * ((len(pick) + C - 1) // C)), (20, 20, 24))
d = ImageDraw.Draw(sheet)
for k, p in enumerate(pick):
    x, y = (k % C) * W, (k // C) * (H + 22)
    sheet.paste(Image.open(p).convert("RGB").resize((W, H), Image.LANCZOS), (x, y + 22))
    d.text((x + 6, y + 5), os.path.basename(p)[4:-4] + " s", fill=(230, 230, 230))
sheet.save(out, optimize=True)
on, span = 0, []
tr = re.findall(r"\[ARCTRACK\] t=([\d.]+) (\S+) (\S+) (\S+) (\S+)", log)
for _t, head, _hips, lf, rf in tr:
    try:
        hx, hy, hz = map(float, head.split(","))
        fy = min(float(lf.split(",")[1]), float(rf.split(",")[1]))
    except ValueError:
        continue
    if 0 <= hx <= 1 and 0 <= hy <= 1 and hz > 0:
        on += 1
        span.append(hy - fy)
span.sort()


def hmed(m):   # [ARCHDH]: the girl's head height above her lower foot (m), every 0.5 s of the song
    h = sorted(float(x) for x in re.findall(r"\[ARCHDH\] member %s t=[\d.]+ h=([-\d.]+)" % m, log))
    return round(h[len(h) // 2], 4) if h else None
print(json.dumps(dict(
    render=os.path.basename(src.rstrip("/")), frames=len(pngs), sheet=os.path.basename(out),
    hd_members=re.findall(r"\[ARCHD\] member (\d+): \d+ nodes", log),
    scaled_bones=re.findall(r"with position, (\d+) with scale", log),
    final_scale=re.findall(r"member \d+: final scale ([\d.]+)", log),
    standing_head_m=re.findall(r"standing head ([\d.]+) m", log),
    dance_head_above_feet_median_m={m: hmed(m) for m in sorted(set(re.findall(r"\[ARCHDH\] member (\d+) ", log)))},
    hidden_donors=len(re.findall(r"not in this song: hidden", log)),
    exceptions=log.count("Exception"), errors=len(re.findall(r"^\S*Error", log, re.M)),
    track_samples=len(tr), head_on_screen=round(on / max(1, len(tr)), 3),
    head_above_feet_median=round(span[len(span) // 2], 3) if span else None)))
