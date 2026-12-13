"""Sheet: one Saint Snow outfit, the arcade capture (viewer, the girls' cards of that series) next to our render of the same
song with that outfit picked (-arcoutfit 111:<s>,112:<s>), at the same song times.
usage: ss_sheet.py <capture mp4> <render dir (rec_<t>.png)> <out png> <title> <t> [<t> ...]
The capture frame is taken at t + CAPOFS (env, s): the capture's lead-in, the viewer records before the music starts
(camera/c10008/capsync.py of the capture audio against the song's stream; an arcade song has no audio offset), scaled to the
render's height."""
import os, subprocess, sys
from PIL import Image, ImageDraw

cap, ren, out, title = sys.argv[1:5]
ts = [float(x) for x in sys.argv[5:]]; OFS = float(os.environ.get("CAPOFS", "0"))
H = 360; rows = []
tmp = os.path.join(os.path.dirname(os.path.abspath(out)), ".sheet_tmp"); os.makedirs(tmp, exist_ok=True)
for t in ts:
    f = os.path.join(tmp, "cap_%07.3f.png" % t)
    subprocess.run(["ffmpeg", "-loglevel", "error", "-y", "-ss", "%.3f" % (t + OFS), "-i", cap, "-frames:v", "1", f], check=True)
    a = Image.open(f).convert("RGB"); a = a.resize((int(a.width * H / a.height), H))
    r = Image.open(os.path.join(ren, "rec_%07.3f.png" % t)).convert("RGB"); r = r.resize((int(r.width * H / r.height), H))
    rows.append((t, a, r)); os.remove(f)
os.rmdir(tmp)
W = max(a.width + r.width for _, a, r in rows) + 16
sheet = Image.new("RGB", (W, 28 + len(rows) * (H + 6)), (24, 24, 24)); d = ImageDraw.Draw(sheet)
d.text((8, 8), title + "   left: arcade capture (ll3 via the MV viewer, the cards of this series)   right: our player", fill=(255, 255, 255))
y = 28
for t, a, r in rows:
    sheet.paste(a, (0, y)); sheet.paste(r, (a.width + 16, y)); d.text((6, y + 4), "%.0f s" % t, fill=(255, 255, 0)); y += H + 6
sheet.save(out)
print(out, len(rows), "rows")
