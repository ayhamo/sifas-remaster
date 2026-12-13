"""Arcade reference stills (arcade_ref/index.csv, music time) next to our Arcade render at SIFAS t = music - 3.5."""
import sys, csv
from PIL import Image, ImageDraw
ref = [(float(r["music_s"]), r["file"]) for r in csv.DictReader(open("arcade_ref/index.csv"))]
ts = [int(x) for x in sys.argv[2].split(",")]
W, H = 640, 360
im = Image.new("RGB", (W * 2, H * len(ts)))
for i, t in enumerate(ts):
    m, f = min(ref, key=lambda x: abs(x[0] - (t + 3.5)))
    a = Image.open("arcade_ref/" + f).convert("RGB").crop((0, 150, 1192, 820)).resize((W, H))
    b = Image.open(f"renders/{sys.argv[3]}/rec_{t:03d}.000.png").convert("RGB").resize((W, H))
    for k, (p, lab) in enumerate(((a, f"ARCADE music {m:.2f}"), (b, f"OURS sifas {t} (music {t + 3.5})"))):
        d = ImageDraw.Draw(p); d.rectangle((0, 0, 230, 16), fill=(0, 0, 0)); d.text((4, 3), lab, fill=(255, 255, 0))
        im.paste(p, (k * W, i * H))
im.save(sys.argv[1])
