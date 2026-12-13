# pixel diff of the same-named PNGs in two render folders: pngdiff.py <dir a> <dir b>
import sys, os
import numpy as np
from PIL import Image
a, b = sys.argv[1], sys.argv[2]
n_same = 0
for f in sorted(os.listdir(a)):
    if not f.endswith(".png") or not os.path.exists(os.path.join(b, f)):
        continue
    x = np.asarray(Image.open(os.path.join(a, f)).convert("RGB")).astype(int)
    y = np.asarray(Image.open(os.path.join(b, f)).convert("RGB")).astype(int)
    d = np.abs(x - y).max(2)
    n_same += int(d.max() == 0)
    print(f, "identical pixels" if d.max() == 0 else "max %d, %.3f %% of pixels differ" % (d.max(), 100.0 * (d > 0).mean()))
print("pixel-identical", n_same)
