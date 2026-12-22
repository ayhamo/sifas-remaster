# dump every ll3model program variant of shader/sh_custom.pac (all groups, all keys) to notes/arcade_shading/shaders/<name>_<key>.asm
import sys, os, struct
sys.path.insert(0, (__import__("os").environ["SIFAS_DEV"] + r"/notes/arcade_coverage/render/scripts"))
from shlib import archives, groups, variants, disasm
D = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "shaders")
os.makedirs(D, exist_ok=True)
for arch in archives():
    for gi, g in enumerate(groups(arch)):
        for name, gb in g.items():
            if name not in (sys.argv[1:] or [name]) or not name.startswith(("ll3model", "fur_simple")):
                continue
            for n, d in variants(gb):
                if len(d) > 8 and d.find(b"DXBC") > 0:
                    k = struct.unpack_from("<I", d, 0)[0]
                    f = os.path.join(D, "%s_%x.asm" % (name, k))
                    if not os.path.exists(f):
                        open(f, "w").write(disasm(d))
                        print(arch, gi, name, hex(k))
