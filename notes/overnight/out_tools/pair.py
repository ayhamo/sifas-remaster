# out: side-by-side sheet of render folders (rows = times, columns = folders). usage: pair.py <out.png> <scale> <t,t,...> <dir> [dir ...]
import sys
from PIL import Image
out, sc, ts, dirs = sys.argv[1], float(sys.argv[2]), sys.argv[3].split(","), sys.argv[4:]
R = (__import__("os").environ["SIFAS_DEV"] + r"/notes/arcade_test/dance_camera/renders/")
ims = [[Image.open(R + d + "/rec_%s.png" % t) for d in dirs] for t in ts]
w, h = int(ims[0][0].width * sc), int(ims[0][0].height * sc)
S = Image.new("RGB", (w * len(dirs), h * len(ts)))
for i, row in enumerate(ims):
    for j, im in enumerate(row): S.paste(im.resize((w, h)), (j * w, i * h))
S.save(out)
