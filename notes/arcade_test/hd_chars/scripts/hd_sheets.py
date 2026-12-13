"""Close-up sheets for the -archd test. Rows = render timestamps; columns = SIFAS-body Arcade mode crop | HD-body crop |
HD full frame | nearest arcade reference still (if one is within 0.4 s). Crops follow member 1 using the [ARCTRACK] lines
(-archdtrack 1) in each render's log (viewport points of Head, Hips, feet).
Run: bash work/run.sh scripts/hd_sheets.py <base render> <hd render> <out prefix> [rows per sheet]
     (renders under dance_camera/renders, sheets to hd_chars/renders/sheets)"""
import csv
import os
import re
import sys

sys.path[:0] = ["/o/work/deps", "/dc/../../../tools"]
from PIL import Image, ImageDraw  # noqa: E402

R = "/dc/renders"
OUT = "/o/renders/sheets"
base, hd, prefix = sys.argv[1:4]
per = int(sys.argv[4]) if len(sys.argv) > 4 else 6
T = 360  # tile height


def track(name):
    rows = []
    for line in open(f"{R}/{name}/log.txt", encoding="utf-8", errors="replace"):
        if not line.startswith("[ARCTRACK]"):
            continue
        p = line.split()
        t = float(p[1][2:])
        pts = []
        for s in p[2:6]:
            if s == "-":
                continue
            x, y, z = map(float, s.split(","))
            if z > 0:
                pts.append((x, y))
        rows.append((t, pts))
    return rows


def at(rows, t):
    best = min(rows, key=lambda r: abs(r[0] - t)) if rows else None
    return best[1] if best and abs(best[0] - t) < 0.05 else []


def label(img, text):
    d = ImageDraw.Draw(img)
    d.rectangle((0, 0, 7 * len(text) + 12, 18), fill=(0, 0, 0))
    d.text((6, 3), text, fill=(255, 255, 255))


def crop(img, pts, aspect=0.75):
    W, H = img.size
    on = [(x * W, (1 - y) * H) for x, y in pts if -0.3 < x < 1.3 and -0.3 < y < 1.5]
    if len(on) < 2:
        return None
    xs, ys = [p[0] for p in on], [p[1] for p in on]
    h = max(ys) - min(ys)
    cy = (max(ys) + min(ys)) / 2 - h * 0.25
    h = max(h * 1.6, 160)
    w = h * aspect
    cx = sum(xs) / len(xs)
    box = (int(cx - w / 2), int(cy - h / 2), int(cx + w / 2), int(cy + h / 2))
    if box[0] >= W or box[2] <= 0 or box[1] >= H or box[3] <= 0:
        return None
    c = Image.new("RGB", (box[2] - box[0], box[3] - box[1]), (30, 30, 30))
    ib = (max(0, box[0]), max(0, box[1]), min(W, box[2]), min(H, box[3]))
    if ib[2] - ib[0] < 20 or ib[3] - ib[1] < 20:
        return None
    c.paste(img.crop(ib), (max(0, -box[0]), max(0, -box[1])))
    return c.resize((round(T * aspect), T), Image.LANCZOS)


refs = [(float(r["music_s"]) - 3.5, r["file"]) for r in csv.DictReader(open("/dc/arcade_ref/index.csv"))]
tb, th = track(base), track(hd)
names = sorted(f for f in os.listdir(f"{R}/{hd}") if f.startswith("rec_") and f.endswith(".png"))
if os.environ.get("TIMES"):
    want = [float(x) for x in os.environ["TIMES"].split(",")]
    names = [n for n in names if float(n[4:-4]) in want]
os.makedirs(OUT, exist_ok=True)
CW = round(T * 0.75)
FW = round(T * 1280 / 720)
RW = round(T * 1192 / 972)
for k in range(0, len(names), per):
    part = names[k:k + per]
    sheet = Image.new("RGB", (CW * 2 + FW + RW, T * len(part)), (40, 40, 40))
    for y, n in enumerate(part):
        t = float(re.findall(r"[\d.]+", n)[0].rstrip("."))
        for x, (mode, tr) in enumerate(((base, tb), (hd, th))):
            p = f"{R}/{mode}/{n}"
            if not os.path.exists(p):
                continue
            c = crop(Image.open(p).convert("RGB"), at(tr, t))
            if c is not None:
                label(c, os.environ.get("L1" if x == 0 else "L2", "SIFAS body" if x == 0 else "HD body") + f" t={t:g}")
                sheet.paste(c, (x * CW, y * T))
        full = Image.open(f"{R}/{hd}/{n}").convert("RGB").resize((FW, T), Image.LANCZOS)
        label(full, os.environ.get("L2", "HD") + f" full frame t={t:g}")
        sheet.paste(full, (CW * 2, y * T))
        near = min(refs, key=lambda r: abs(r[0] - t))
        if abs(near[0] - t) < 0.4:
            im = Image.open(f"/dc/arcade_ref/{near[1]}").convert("RGB").resize((RW, T), Image.LANCZOS)
            label(im, f"arcade ref t={near[0]:.2f}")
            sheet.paste(im, (CW * 2 + FW, y * T))
    fn = f"{OUT}/{prefix}_{k // per + 1:02d}.png"
    sheet.save(fn)
    print(fn, sheet.size)
