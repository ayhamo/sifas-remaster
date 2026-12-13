# Arcade vs ours sheet of one stage: arcade frames from the capstages.sh orbit video (and the low-orbit one when given) next to
# our oursviews.sh renders. The viewer's orbit turns at autoRotate 12 (one turn per 30 s, hooked from the capture: the view at
# 5 s returns at 35 s); arcade frame k of a row is t0 + k * 3.75 s (45 degrees), t0 the frame whose view is our yaw 0.
# usage: stagesheet.py <out.png> <stage> <arcade orbit mp4> <our render dir> [--t0 <s>] [--low <arcade low mp4>] [--lowt0 <s>]
import os, subprocess, sys, tempfile
from PIL import Image, ImageDraw

def arg(n, d=None):
    return sys.argv[sys.argv.index(n) + 1] if n in sys.argv else d

out, st, mp4, ours = sys.argv[1:5]
t0 = float(arg("--t0", "15")); low = arg("--low"); lt0 = float(arg("--lowt0", "15"))
W, H = 320, 180
tmp = tempfile.mkdtemp(dir=os.path.dirname(os.path.abspath(out)))

def grab(v, t, k):
    p = os.path.join(tmp, "a%02d.png" % k)
    subprocess.run(["ffmpeg", "-loglevel", "error", "-y", "-ss", "%.3f" % t, "-i", v, "-frames:v", "1", p], check=True)
    return Image.open(p).convert("RGB").resize((W, H))

def our(t):
    p = os.path.join(ours, "rec_%03d.000.png" % t)
    return Image.open(p).convert("RGB").resize((W, H)) if os.path.exists(p) else Image.new("RGB", (W, H))

rows = [("arcade orbit", [grab(mp4, t0 + 3.75 * k, k) for k in range(8)]),
        ("ours yaw 0, 315 .. 45 pitch 12 d 30 (the viewer turns the other way)", [our(21 + 2 * ((8 - k) % 8)) for k in range(8)]),
        ("ours overhead 60 / 85", [our(37), our(39)])]
if low:
    rows += [("arcade low orbit", [grab(low, lt0 + 3.75 * k, 10 + k) for k in range(8)])]
rows += [("ours ground d 4 pitch -8, yaw 0, 315 .. 45", [our(41 + 2 * ((8 - k) % 8)) for k in range(8)])]
sh = Image.new("RGB", (8 * (W + 4) + 4, len(rows) * (H + 18) + 22), (24, 24, 24)); d = ImageDraw.Draw(sh)
d.text((4, 4), st, fill=(255, 255, 255))
for r, (lab, ims) in enumerate(rows):
    y = 22 + r * (H + 18)
    d.text((4, y), lab, fill=(220, 220, 220))
    for k, im in enumerate(ims): sh.paste(im, (4 + k * (W + 4), y + 14))
sh.save(out)
for f in os.listdir(tmp): os.remove(os.path.join(tmp, f))
os.rmdir(tmp)
print(out)
