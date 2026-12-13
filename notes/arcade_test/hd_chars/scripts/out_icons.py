"""Outfit icons for the deck UI (OUTFITS.md): every outfit on the same backdrop, the member's own colour card (members.json
bg_color_top -> bg_color_bottom, as the deck draws behind her portrait), from the plain catalogue shots
(-arcoutfitshots <sec> -arcoutfitplain: each girl alone, once on black and once on white). The alpha comes from the two
shots (alpha = 1 - (white - black)), so it does not depend on the shader writing alpha.
Writes <ArcadeOutfits>/c<member>_<series>/icon.png (256x256, head to thigh) where that outfit folder exists, plus a check sheet.
Run: host venv via tools/pyhost/hostrun.py (--map /deps=; was Docker python:3.12-slim -I):
  out_icons.py <shots dir> <members.json> <ArcadeOutfits dir> <sheet png>
<shots dir>/<series>/out_<member>_k.png and _w.png (600x900). arc_members.py uses the same cut-out for Saint Snow."""
import glob
import json
import os
import sys

sys.path[:0] = ["/deps"]
from PIL import Image, ImageChops  # noqa: E402

S = 256


def colours(members):
    cols = {}
    for m in json.load(open(members, encoding="utf-8"))["members"]:
        t, b = m.get("bg_color_top"), m.get("bg_color_bottom")
        if t and b: cols[m["member_master_id"]] = (tuple(int(round(c * 255)) if max(t) <= 1 else int(c) for c in t[:3]),
                                                  tuple(int(round(c * 255)) if max(b) <= 1 else int(c) for c in b[:3]))
    return cols


def backdrop(top, bot, w=S, h=S):
    g = Image.new("RGB", (1, h))
    for y in range(h):
        f = y / (h - 1); g.putpixel((0, y), tuple(int(top[i] + (bot[i] - top[i]) * f) for i in range(3)))
    return g.resize((w, h))


def cutout(k, w):
    """The girl as RGBA from the black and the white shot: colour = black / alpha."""
    kb, wb = Image.open(k).convert("RGB"), Image.open(w).convert("RGB")
    alpha = ImageChops.subtract(wb, kb).convert("L").point(lambda v: 255 - v)   # white - black = 255 * (1 - alpha)
    a = alpha.point(lambda v: max(v, 1))
    chans = []
    for c in kb.split():
        px = [min(255, int(cv * 255 / av)) for cv, av in zip(c.getdata(), a.getdata())]
        ch = Image.new("L", c.size); ch.putdata(px); chans.append(ch)
    return Image.merge("RGBA", chans + [alpha])


def upper_box(girl, frac=0.58, above=0.03):
    """A square from just above her head, frac of her height (0.58: head to thigh), centred on her upper body."""
    full = girl.getchannel("A").point(lambda v: 255 if v > 55 else 0)
    bb = full.getbbox()
    if not bb: return (0, 27, 600, 627)
    h = bb[3] - bb[1]; side = int(h * frac); top = max(0, bb[1] - int(h * above))
    ub = full.crop((0, top, girl.width, top + side)).getbbox()
    cx = ((ub[0] + ub[2]) // 2) if ub else (bb[0] + bb[2]) // 2
    return (cx - side // 2, top, cx - side // 2 + side, top + side)


def on_card(girl, box, top, bot, size=S):
    out = backdrop(top, bot, size, size).convert("RGBA"); out.alpha_composite(girl.crop(box).resize((size, size), Image.LANCZOS))
    return out.convert("RGB")


if __name__ == "__main__":
    src, members, dst, sheet_out = sys.argv[1:5]
    cols = colours(members)
    made, tiles = 0, []
    for sd in sorted(glob.glob(os.path.join(src, "d*"))):
        ser = os.path.basename(sd)
        for k in sorted(glob.glob(os.path.join(sd, "out_*_k.png"))):
            m = int(os.path.basename(k).split("_")[1]); w = k[:-6] + "_w.png"
            if not os.path.exists(w): continue
            girl = cutout(k, w)
            top, bot = cols.get(m, ((235, 235, 240), (205, 205, 215)))
            out = on_card(girl, upper_box(girl), top, bot)
            d = os.path.join(dst, "c%d_%s" % (m, ser))
            if os.path.isdir(d): out.save(os.path.join(d, "icon.png"), optimize=True); made += 1
            tiles.append(out)
    if tiles:
        n = 9; rows = (len(tiles) + n - 1) // n; sh = Image.new("RGB", (n * 128, rows * 128), (30, 30, 30))
        for i, t in enumerate(tiles): sh.paste(t.resize((128, 128)), ((i % n) * 128, (i // n) * 128))
        sh.save(sheet_out)
    print("icons", made, "tiles", len(tiles))
