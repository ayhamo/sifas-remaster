# Contact sheet of test shots, run on the host venv (was Docker):
#   .venv/Scripts/python.exe -I -X utf8 tools/pyhost/hostrun.py --map /deps= --map /w=<dir> -- sheet.py ...
# Usage: sheet.py out.png cell cols crop path=label [path=label ...]
#   cell: cell size in px (square); crop: x0,y0,x1,y1 as fractions of each image, or "none"; path "-" leaves the cell empty
import sys
sys.path.insert(0, "/deps")
from PIL import Image, ImageDraw

out, cell, cols, crop = sys.argv[1], int(sys.argv[2]), int(sys.argv[3]), sys.argv[4]
items = [a.split("=", 1) if "=" in a else (a, "") for a in sys.argv[5:]]
rows = (len(items) + cols - 1) // cols
sheet = Image.new("RGB", (cell * cols, cell * rows), (20, 20, 24))
d = ImageDraw.Draw(sheet)
for n, (p, label) in enumerate(items):
    x, y = (n % cols) * cell, (n // cols) * cell
    if p != "-":
        im = Image.open(p).convert("RGB")
        if crop != "none":
            f = [float(v) for v in crop.split(",")]
            w, h = im.size
            im = im.crop((int(w * f[0]), int(h * f[1]), int(w * f[2]), int(h * f[3])))
        im.thumbnail((cell, cell))
        sheet.paste(im, (x + (cell - im.width) // 2, y + (cell - im.height) // 2))
    d.text((x + 3, y + 3), label, fill=(255, 255, 0))
sheet.save(out)
print(out, sheet.size)
