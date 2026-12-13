# contact sheet of render folders: grid.py <out.png> <cols> <width per image> <dir>[=label] [<dir>[=label] ...]
# one row per folder when cols is 0 (every rec_*.png of the folder in that row), else the frames of all folders in a cols-wide grid
import sys, os
from PIL import Image, ImageDraw
out, cols, W = sys.argv[1], int(sys.argv[2]), int(sys.argv[3])
groups = []
for a in sys.argv[4:]:
    d, _, lab = a.partition("=")
    fr = sorted(f for f in os.listdir(d) if f.startswith("rec_") and f.endswith(".png"))
    groups.append((lab or os.path.basename(d.rstrip("/\\")), [(os.path.join(d, f), f) for f in fr]))
cells = []
if cols == 0:
    rows = [[(p, lab + " " + f[4:-4]) for p, f in fr] for lab, fr in groups]
else:
    allc = [(p, lab + " " + f[4:-4]) for lab, fr in groups for p, f in fr]
    rows = [allc[i:i + cols] for i in range(0, len(allc), cols)]
n = max(len(r) for r in rows)
H = None
for r in rows:
    for p, _ in r:
        im = Image.open(p); H = int(W * im.size[1] / im.size[0]); break
    if H: break
sheet = Image.new("RGB", (n * (W + 6) + 6, len(rows) * (H + 20) + 6), (24, 24, 24))
dr = ImageDraw.Draw(sheet)
for y, r in enumerate(rows):
    for x, (p, lab) in enumerate(r):
        im = Image.open(p).convert("RGB").resize((W, H), Image.LANCZOS)
        sheet.paste(im, (6 + x * (W + 6), 20 + y * (H + 20)))
        dr.text((6 + x * (W + 6), 5 + y * (H + 20)), lab, fill=(230, 230, 230))
sheet.save(out)
print(out, sum(len(r) for r in rows), "frames")
