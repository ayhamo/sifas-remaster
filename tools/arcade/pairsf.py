"""pairsf.py out.png A B t1,t2,... (t as in rec_<t>.png, e.g. 086.400)"""
import sys
from PIL import Image, ImageDraw
out, A, B, ts = sys.argv[1], sys.argv[2], sys.argv[3], sys.argv[4].split(",")
W, H = 800, 450
im = Image.new("RGB", (W * 2, H * len(ts)))
for r, t in enumerate(ts):
    for c, n in enumerate((A, B)):
        p = Image.open(f"renders/{n}/rec_{t}.png").convert("RGB").resize((W, H))
        d = ImageDraw.Draw(p); d.rectangle((0, 0, 200, 18), fill=(0, 0, 0)); d.text((4, 4), f"{n} {t}", fill=(255, 255, 255))
        im.paste(p, (c * W, r * H))
im.save(out)
