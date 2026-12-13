"""F self-check for the -dumprig output: project the dumped joints with the dumped camera (pinhole, Unity conventions,
written out here independently of Unity), compare with Unity's own Camera.WorldToScreenPoint from the same frame, and draw
the joints onto the player's render of that frame.  python -I rigdump_check.py <shot json> <render png> <arc_dance.py> <out dir>"""
import ast, json, math, os, sys
import numpy as np
from PIL import Image, ImageDraw

SHOT, PNG, ARC, OUT = sys.argv[1:5]
src = open(ARC, encoding="utf-8").read()
fn = next(n for n in ast.parse(src).body if isinstance(n, ast.FunctionDef) and n.name == "bone_map")
ns = {}; exec(compile(ast.Module(body=[fn], type_ignores=[]), ARC, "exec"), ns)
CANON = set(r[0] for r in ns["bone_map"]())

d = json.load(open(SHOT)); cam = d["camera"]; W, H = d["pixel_w"], d["pixel_h"]
x, y, z, w = cam["rotation"]
R = np.array([[1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
              [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
              [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)]])   # local -> world (Unity quaternion)
C = np.array(cam["position"]); th = math.tan(math.radians(cam["fov"]) / 2); asp = cam["aspect"]

def project(p):
    q = R.T @ (np.array(p) - C)                      # camera space: +Z forward, +Y up, +X right (Unity camera)
    if q[2] <= 1e-6: return None
    return ((q[0] / q[2]) / (th * asp) * 0.5 + 0.5) * W, ((q[1] / q[2]) / th * 0.5 + 0.5) * H, q[2]

rows, errs = [], []
for j in d["joints"]:
    pr = project(j["world"]); u = j["screen"]
    if pr is None or u[2] <= 0: continue
    on = 0 <= u[0] < W and 0 <= u[1] < H
    e = math.hypot(pr[0] - u[0], pr[1] - u[1]); rows.append((j, pr, on))
    if on: errs.append(e)
im = Image.open(PNG).convert("RGB"); sx, sy = im.width / W, im.height / H
dr = ImageDraw.Draw(im)
n = 0
for j, pr, on in rows:
    if not on or j["bone"] not in CANON: continue
    px, py = pr[0] * sx, (H - pr[1]) * sy                 # screen origin bottom-left -> image top-left
    r = 3 if "Hand" not in j["bone"] else 2
    dr.ellipse((px - r, py - r, px + r, py + r), outline=(255, 40, 40) if "Left" in j["bone"] else (40, 200, 255), width=1); n += 1
os.makedirs(OUT, exist_ok=True)
im.save(os.path.join(OUT, "check_sifas_overlay.png"))
res = {"frame": {"director_time": d["director_time"], "music_ms": d["music_ms"], "render": os.path.basename(PNG), "render_size": [im.width, im.height], "camera_pixels": [W, H]},
       "joints_on_screen": len(errs), "canonical_joints_drawn": n,
       "independent_vs_unity_px": {"max": max(errs) if errs else None, "mean": float(np.mean(errs)) if errs else None}}
json.dump(res, open(os.path.join(OUT, "check_sifas_numbers.json"), "w"), indent=1)
print(json.dumps(res))
