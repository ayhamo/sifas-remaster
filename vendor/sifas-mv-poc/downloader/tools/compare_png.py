"""Pixel diff of screenshot pairs. Usage: python -I compare_png.py <a.png> <b.png> [...pairs]"""
import sys
import numpy as np
from PIL import Image

args = sys.argv[1:]
for a, b in zip(args[::2], args[1::2]):
    x = np.asarray(Image.open(a).convert("RGB"), dtype=np.int16); y = np.asarray(Image.open(b).convert("RGB"), dtype=np.int16)
    d = np.abs(x - y).max(axis=2)
    print(f"{b}: size {x.shape[1]}x{x.shape[0]}, identical px {100*np.count_nonzero(d == 0)/d.size:.2f}%, "
          f"px diff>8 {100*np.count_nonzero(d > 8)/d.size:.2f}%, px diff>32 {100*np.count_nonzero(d > 32)/d.size:.2f}%, "
          f"mean abs {float(np.abs(x - y).mean()):.3f}, max {int(d.max())}")
