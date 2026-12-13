# before / after contact sheet: sheet.py <out.png> <title> <off dir> <on dir> <crop x0,y0,x1,y1 as fractions> [width per image]
# rows = the frames both folders have, left = switch off (SIFAS material), right = switch on (ArcMember)
import sys, os
from PIL import Image, ImageDraw
out, title, a, b, crop = sys.argv[1:6]
W = int(sys.argv[6]) if len(sys.argv) > 6 else 900
x0, y0, x1, y1 = [float(v) for v in crop.split(",")]
fr = sorted(f for f in os.listdir(a) if f.startswith("rec_") and f.endswith(".png") and os.path.exists(os.path.join(b, f)))
rows = []
for f in fr:
    ims = []
    for d in (a, b):
        im = Image.open(os.path.join(d, f)).convert("RGB")
        w, h = im.size
        im = im.crop((int(x0 * w), int(y0 * h), int(x1 * w), int(y1 * h)))
        ims.append(im.resize((W, int(W * im.size[1] / im.size[0])), Image.LANCZOS))
    rows.append((f, ims))
H = rows[0][1][0].size[1]
sheet = Image.new("RGB", (2 * W + 30, 40 + len(rows) * (H + 24)), (24, 24, 24))
d = ImageDraw.Draw(sheet)
d.text((10, 10), title + "   |   left: switch off (SIFAS member material)   right: arcShading on (ArcMember)", fill=(255, 255, 255))
for k, (f, ims) in enumerate(rows):
    y = 40 + k * (H + 24)
    d.text((10, y), f, fill=(200, 200, 200))
    sheet.paste(ims[0], (10, y + 16)); sheet.paste(ims[1], (20 + W, y + 16))
sheet.save(out)
print(out, len(rows), "rows")
