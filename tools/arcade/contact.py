import sys, glob, os
from PIL import Image, ImageDraw
d = sys.argv[1]; fs = sorted(glob.glob(d + "/rec_*.png"))
W, H, C = 320, 180, 10
rows = (len(fs) + C - 1) // C
im = Image.new("RGB", (W * C, H * rows))
for i, f in enumerate(fs):
    t = Image.open(f).convert("RGB").resize((W, H)); ImageDraw.Draw(t).text((4, 4), os.path.basename(f)[4:7], fill=(255, 255, 0))
    im.paste(t, ((i % C) * W, (i // C) * H))
im.save(sys.argv[2])
