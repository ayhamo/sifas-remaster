import sys
from PIL import Image, ImageDraw
A, B = (sys.argv[3], sys.argv[4]) if len(sys.argv) > 4 else ("final_original", "final_arcade")
ts = [int(x) for x in sys.argv[2].split(",")]
W, H = 800, 450
im = Image.new("RGB", (W * 2, H * len(ts)))
for r, t in enumerate(ts):
    for c, n in enumerate((A, B)):
        p = Image.open(f"renders/{n}/rec_{t:03d}.000.png").convert("RGB").resize((W, H))
        d = ImageDraw.Draw(p); d.rectangle((0, 0, 170, 18), fill=(0, 0, 0)); d.text((4, 4), n + f"  {t} s", fill=(255, 255, 255))
        im.paste(p, (c * W, r * H))
im.save(sys.argv[1])
