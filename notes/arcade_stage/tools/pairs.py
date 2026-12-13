# side-by-side pairs of two render folders (same rec_*.png names): pairs.py <out.png> <pairs per row> <width per image> <dirA> <dirB> [labelA labelB]
import sys, os
from PIL import Image, ImageDraw
out, per, W, a, b = sys.argv[1], int(sys.argv[2]), int(sys.argv[3]), sys.argv[4], sys.argv[5]
la, lb = (sys.argv[6], sys.argv[7]) if len(sys.argv) > 7 else ("A", "B")
fr = sorted(f for f in os.listdir(a) if f.startswith("rec_") and f.endswith(".png") and os.path.exists(os.path.join(b, f)))
im0 = Image.open(os.path.join(a, fr[0])); H = int(W * im0.size[1] / im0.size[0])
rows = (len(fr) + per - 1) // per
sh = Image.new("RGB", (per * (2 * W + 16) + 6, rows * (H + 20) + 6), (24, 24, 24)); d = ImageDraw.Draw(sh)
for k, f in enumerate(fr):
    x0 = 6 + (k % per) * (2 * W + 16); y0 = 20 + (k // per) * (H + 20)
    for j, dd in enumerate((a, b)):
        sh.paste(Image.open(os.path.join(dd, f)).convert("RGB").resize((W, H), Image.LANCZOS), (x0 + j * (W + 2), y0))
    d.text((x0, y0 - 15), f[4:-4] + "  " + la + " | " + lb, fill=(230, 230, 230))
sh.save(out); print(out, len(fr), "pairs")
