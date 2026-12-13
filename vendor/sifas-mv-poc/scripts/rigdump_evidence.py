"""Toggle-diff evidence for stage objects: the same -record frame rendered with and without one object (-righide).
Pixels that change are exactly what that object puts on screen.
  python -I rigdump_evidence.py <evidence dir> <out dir> <mv>:<tag> [...]
  <evidence dir>/<mv>_base/rec_*.png vs <evidence dir>/<mv>_<tag>/rec_*.png
  -> <out dir>/evidence_sifas_<mv>_<tag>.png (rendered | hidden | changed pixels in red) + evidence_sifas.json"""
import glob, json, os, sys
import numpy as np
from PIL import Image

EV, OUT, JOBS = sys.argv[1], sys.argv[2], sys.argv[3:]
THR = 12          # per-channel difference (0-255) that counts as changed; below this is render noise
res = {"threshold": "pixel counts as changed when any channel differs by more than %d/255" % THR, "items": []}
for job in JOBS:
    mv, tag = job.split(":")
    a_p = sorted(glob.glob(os.path.join(EV, mv + "_base", "rec_*.png")))[0]
    b_p = sorted(glob.glob(os.path.join(EV, mv + "_" + tag, "rec_*.png")))[0]
    assert os.path.basename(a_p) == os.path.basename(b_p), (a_p, b_p)
    a = np.asarray(Image.open(a_p).convert("RGB")).astype(np.int16); b = np.asarray(Image.open(b_p).convert("RGB")).astype(np.int16)
    m = np.abs(a - b).max(2) > THR
    hl = a.copy(); hl[m] = (hl[m] * 0.3 + np.array([255, 0, 0]) * 0.7).astype(np.int16)
    panel = np.concatenate([a, b, hl], 1).clip(0, 255).astype(np.uint8)
    im = Image.fromarray(panel); im = im.resize((im.width // 2, im.height // 2), Image.LANCZOS)
    name = "evidence_sifas_%s_%s.png" % (mv, tag); im.save(os.path.join(OUT, name))
    ys, xs = np.nonzero(m)
    hidden = [l.split("] ", 1)[1].strip() for l in open(os.path.join(EV, mv + "_" + tag, "log.txt"), encoding="utf-8", errors="replace") if "-righide:" in l]
    res["items"].append({"mv": mv, "tag": tag, "frame": os.path.basename(a_p), "image": name, "hidden": hidden,
                         "changed_frac": round(float(m.mean()), 5),
                         "changed_bbox_frac_xyxy": None if not m.any() else [round(xs.min() / m.shape[1], 3), round(ys.min() / m.shape[0], 3),
                                                                             round(xs.max() / m.shape[1], 3), round(ys.max() / m.shape[0], 3)]})
    print(mv, tag, res["items"][-1]["changed_frac"], res["items"][-1]["changed_bbox_frac_xyxy"], hidden)
json.dump(res, open(os.path.join(OUT, "evidence_sifas.json"), "w"), indent=1)
