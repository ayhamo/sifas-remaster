"""Picture catalogue of the arcade outfits (OUTFITS.md): one sheet per group, rows = series, columns = members, each tile one
member alone in one outfit, from a player run with -arcoutfitshots (batch/out_catalog.sh).
Run: host venv via tools/pyhost/hostrun.py (--map /deps=; was Docker python:3.12-slim -I):
  out_catalog.py <group name> <shots dir> <catalog.json> <out png> <member ids comma separated>
<shots dir>/d<series>/out_<member id>.png = the shots of that series (600x900, full body, frontal)."""
import glob
import json
import os
import sys

sys.path[:0] = ["/deps"]
from PIL import Image, ImageDraw, ImageFont  # noqa: E402

group, src, cat, out = sys.argv[1:5]
ids = [int(x) for x in sys.argv[5].split(",")]
NAMES = {1: "Honoka", 2: "Eli", 3: "Kotori", 4: "Umi", 5: "Rin", 6: "Maki", 7: "Nozomi", 8: "Hanayo", 9: "Nico",
         101: "Chika", 102: "Riko", 103: "Kanan", 104: "Dia", 105: "You", 106: "Yoshiko", 107: "Hanamaru", 108: "Mari", 109: "Ruby"}
catj = json.load(open(cat, encoding="utf-8")); songs = catj["songs"]
costume = {x["series"]: x["name"] for c in catj["characters"] for x in c["costumes"]}   # series no song names
TW, TH, LW, HH = 180, 270, 310, 34
series = sorted(os.path.basename(d) for d in glob.glob(os.path.join(src, "d*")) if os.path.isdir(d))


def font(sz):
    f = "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf"
    return ImageFont.truetype(f, sz) if os.path.exists(f) else ImageFont.load_default()


sheet = Image.new("RGB", (LW + TW * len(ids), HH + (TH + 6) * len(series)), (24, 24, 30))
d = ImageDraw.Draw(sheet); f1, f2 = font(18), font(13)
d.text((8, 8), "Arcade outfits, %s: %d series" % (group, len(series)), fill=(240, 240, 240), font=f1)
for j, m in enumerate(ids):
    d.text((LW + j * TW + 6, 10), "%d %s" % (m, NAMES.get(m, "")), fill=(230, 230, 230), font=f2)
report = {}
for i, ser in enumerate(series):
    y = HH + i * (TH + 6); n = int(ser[1:])
    named = [s for s in songs if s.get("costumeSeries") == n]
    d.text((8, y + 8), ser, fill=(255, 120, 180), font=f1)
    d.text((8, y + 34), (named[0].get("costumeName") or "") if named else costume.get(n, ""), fill=(240, 240, 240), font=f2)
    d.text((8, y + 56), "songs that name it:", fill=(150, 150, 160), font=f2)
    yy = y + 74
    for s in named[:10]:
        d.text((8, yy), "%s (%d)" % (s["title"].replace("☆", " ")[:40], s["live"]), fill=(185, 185, 195), font=f2); yy += 17
    got = []
    for j, m in enumerate(ids):
        p = os.path.join(src, ser, "out_%d.png" % m)
        if os.path.exists(p):
            sheet.paste(Image.open(p).convert("RGB").resize((TW, TH), Image.LANCZOS), (LW + j * TW, y)); got.append(m)
        else:
            d.text((LW + j * TW + 40, y + TH // 2), "no shot", fill=(220, 80, 80), font=f2)
    report[ser] = got
sheet.save(out, optimize=True)
print(json.dumps(dict(group=group, sheet=os.path.basename(out), series=len(series), tiles={k: len(v) for k, v in report.items()})))
