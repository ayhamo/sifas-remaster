"""Side-by-side comparison sheets.  Run in a throwaway container:
  docker run --rm -v <this repo>:/p python:3.12-slim sh -c "pip -q install pillow && python -I /p/tools/sheet.py /p/renders <out.png> <modeA> <modeB> ..."
Each mode folder holds shot_<t>.png files (same names across modes). One row per timestamp, one column per mode.
Also: python sheet.py contact <dir> <out.png> [cols]  -> contact sheet of every png in <dir>, labelled.
"""
import os
import sys
from PIL import Image, ImageDraw


def label(img, text):
    d = ImageDraw.Draw(img)
    d.rectangle((0, 0, 9 * len(text) + 12, 22), fill=(0, 0, 0))
    d.text((6, 5), text, fill=(255, 255, 255))


def compare(root, out, modes, width=960):
    names = sorted(f for f in os.listdir(os.path.join(root, modes[0])) if f.endswith(".png"))
    rows = []
    for n in names:
        tiles = []
        for m in modes:
            p = os.path.join(root, m, n)
            if not os.path.exists(p):
                continue
            im = Image.open(p).convert("RGB")
            im = im.resize((width, round(im.height * width / im.width)), Image.LANCZOS)
            label(im, "%s  %s" % (m, n[:-4]))
            tiles.append(im)
        rows.append(tiles)
    h = max(t.height for r in rows for t in r)
    sheet = Image.new("RGB", (width * len(modes), h * len(rows)), (40, 40, 40))
    for y, r in enumerate(rows):
        for x, t in enumerate(r):
            sheet.paste(t, (x * width, y * h))
    sheet.save(out)


def contact(d, out, cols=8, width=320):
    names = sorted(f for f in os.listdir(d) if f.endswith(".png"))
    ims = []
    for n in names:
        im = Image.open(os.path.join(d, n)).convert("RGB")
        im = im.resize((width, round(im.height * width / im.width)))
        label(im, n[4:-4] if n.startswith("rec_") else n[:-4])
        ims.append(im)
    h = ims[0].height
    rows = (len(ims) + cols - 1) // cols
    sheet = Image.new("RGB", (cols * width, rows * h))
    for i, im in enumerate(ims):
        sheet.paste(im, ((i % cols) * width, (i // cols) * h))
    sheet.save(out)


if __name__ == "__main__":
    if sys.argv[1] == "contact":
        contact(sys.argv[2], sys.argv[3], int(sys.argv[4]) if len(sys.argv) > 4 else 8)
    else:
        compare(sys.argv[1], sys.argv[2], sys.argv[3:])
