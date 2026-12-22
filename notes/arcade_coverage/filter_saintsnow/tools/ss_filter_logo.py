"""The song filter's Saint Snow logo (Member Group and Unit, condition 101) from the arcade's own Saint Snow logo.

Source: common/common.pac.arcade -> ef.pac -> ef_147_mon_saintsnow.efxa (the Saint Snow monitor effect of stage st111,
effect id 147), its tex entry "logo_SS" (960x560, the coloured logo: black / red heart, white snowflake, black "Saint Snow"
with a soft white glow). The same effect family holds the coloured Guilty Kiss / AZALEA / Aqours / CYaRon! monitor logos.
The arcade menus' other Saint Snow logos are white only (ui_entrance.pac entrance_mode_select_btn.iggy bitmap 56, the
white mode-select sticker) and would not read on the filter's light grey cell.

Fit like the game's filter logos (library/ui/data/filter/12_*.png: 168x56, centred, at most 160 wide; a tall logo uses
the full height like 12_4 Printemps, rows 0-56, so the small "Saint Snow" lettering stays as big as the cell allows):
crop to the alpha bounds (alpha > 8: the last faint glow pixels left out), resize premultiplied (LANCZOS) to fit 160x56,
centre on a transparent 168x56.

usage: .venv/Scripts/python.exe -I -X utf8 ss_filter_logo.py <out root> [common.pac]
Writes <out root>/library/ui/data/filter/12_101.png (the path under unity/Build). Reads the game data only."""
import io
import os
import sys

from PIL import Image

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.normpath(os.path.join(HERE, "..", "..", "..", ".."))
sys.path[:0] = [os.path.join(ROOT, "tools", "arcade", "efx"), (__import__("os").environ["ARCADE_ROOT"] + r"/ref/love-live-sif-pc/repository/tools")]
import efxa  # noqa: E402
from tex2png import decode  # noqa: E402

EFFECT, TEX = 147, "logo_SS"
W, H, BOX_W, BOX_H = 168, 56, 160, 56


def logo(common):
    name, data = efxa.efxa_by_id(EFFECT, common)
    assert name.lower().startswith("ef_147_mon_saintsnow"), name
    tex = [e["data"] for e in efxa.parse_efxa(data)[1]["entries"] if e["tag"] == "tex" and e["name"] == TEX]
    assert len(tex) == 1, "tex %s not found once in %s" % (TEX, name)
    return decode(tex[0]).convert("RGBA")


def fit(im):
    box = im.getchannel("A").point(lambda v: 255 if v > 8 else 0).getbbox()
    im = im.crop(box)
    s = min(BOX_W / im.width, BOX_H / im.height)
    size = (max(1, round(im.width * s)), max(1, round(im.height * s)))
    im = im.convert("RGBa").resize(size, Image.LANCZOS).convert("RGBA")
    out = Image.new("RGBA", (W, H), (0, 0, 0, 0))
    out.paste(im, ((W - size[0]) // 2, (H - size[1]) // 2))
    return out, box, size


def main():
    root = sys.argv[1]
    common = sys.argv[2] if len(sys.argv) > 2 else efxa.COMMON
    src = logo(common)
    out, box, size = fit(src)
    dst = os.path.join(root, "library", "ui", "data", "filter", "12_101.png")
    os.makedirs(os.path.dirname(dst), exist_ok=True)
    buf = io.BytesIO(); out.save(buf, "PNG", optimize=True)
    open(dst, "wb").write(buf.getvalue())
    print("%s %s %dx%d, crop %s -> %dx%d in %dx%d: %s" % (os.path.basename(common), TEX, src.width, src.height, box, size[0], size[1], W, H, dst))


if __name__ == "__main__":
    main()
