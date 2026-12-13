import sys; sys.path[:0] = ["/o/work/deps", "/t", "/dc", "/o/scripts"]
import numpy as np
import export_arc as E
from bmar_dump import parse
from PIL import Image
import os
_n, d4 = E.find("/g/chr/c01/d004/d004.pac", "mdl")
m = parse(d4)
names = [n["name"] for n in m["nodes"]]
for node, mi, ma in m["draws"]:
    ms = m["meshes"][mi]
    if not ms["name"].startswith(("Honoka_hair","Honoka_face","Honoka_eye","c01_Honoka_snow_acce")): continue
    mn, tn = m["materials"][ma]
    p = None
    for d in ["/o/arcade/tex/raw/d004/d004.pac/texture.texs", "/o/arcade/tex/raw/c01.pac/model.pac/texture.texs"]:
        if os.path.exists(f"{d}/{tn}.png"): p = f"{d}/{tn}.png"
    al = None
    if p:
        im = np.array(Image.open(p).convert("RGBA")); al = (im[...,3].min(), (im[...,3] < 250).mean().round(3))
    print(ms["name"], ms["nvtx"], "node", names[node], "mat", mn, "tex", tn, "alpha(min,frac<250)", al, "fmt %x" % ms["fmt"])
