"""Saint Snow's deck pictures (MvDeckUi.ArcadeMembers) from the arcade's own member card art, in place of the 3D catalogue shots
arc_members.py cut out. Same file names and sizes, so members.json stays as it is.

Art (searched: the arcade game dir ui/member_card, ui/character, chr/c21 / c22, sd_chr, talk, memorial_card, the live c21_1380
folder; the SIFAS library has no Saint Snow card): ui/member_card/<series>/mbc<dress>.pac, dress = (member - 90) * 1000 + series
(111 Sarah = arcade c21, 112 Leah = c22; card_icons.py reads the pac). d200 / d217 carry the girl in mbc_<dress>_chara
(672x1100 with alpha) over mbc_<dress>_bg; d260 is a PS4 Paint Memories card that draws her in bg and leaves chara empty.
  suit_<id>_<series>.png 256x256  the card (chara over bg), a full-width square from just above her head (card_icons.card_picture,
                                  the outfit picker's icon_card.png framing); d260: the top square of the card
  standing_<id>.png      512x1024 transparent: the chara of her first outfit (members.json init_suit_master_id), card width -> 512,
                                  the top of her head at y 230 as the old standing pictures (arc_members.py); the card's bottom cut
                                  stays at the bottom edge
  member_<id>.png        128x128  her face from that chara on her colour card (members.json bg_color_top -> bottom)

usage: python -I -X utf8 tools/arcade/arc_member_cards.py <game dir> <ArcadeMembers dir (read only)> <out dir> [sheet.png]
Writes <out>/<picture>.png plus a copy of members.json (unchanged), ready to replace the folder's pictures."""
import json
import os
import shutil
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path[:0] = [HERE, os.path.join(HERE, "..", "..", "notes", "arcade_test", "hd_chars", "scripts")]
from PIL import Image  # noqa: E402
from card_icons import card_picture, card_textures  # noqa: E402
from out_icons import backdrop  # noqa: E402

game, members_dir, out = sys.argv[1:4]
sheet_out = sys.argv[4] if len(sys.argv) > 4 else None
os.makedirs(out, exist_ok=True)
rgb = lambda c: tuple(int(round(x * 255)) for x in c[:3])
HEAD_Y, FACE_SIDE, FACE_ABOVE = 230, 440, 24   # standing head top (arc_members.py); face square side / margin above her hair (card px)


def head_top(ch):
    """top of her hair / headwear: the alpha in the middle half of the card (card_icons.card_picture); None for an empty chara"""
    w, h = ch.size
    bb = ch.getchannel("A").crop((w // 4, 0, w - w // 4, h)).point(lambda v: 255 if v > 32 else 0).getbbox()
    return bb[1] if bb else None


def card(member, ser):
    dress = (member - 90) * 1000 + ser
    pac = os.path.join(game, "ui", "member_card", "%03d" % ser, "mbc%d.pac" % dress)
    return pac, card_textures(pac, dress)


meta = json.load(open(os.path.join(members_dir, "members.json"), encoding="utf-8"))
tiles = []
for m in meta["members"]:
    gid = m["member_master_id"]; top_c, bot_c = rgb(m["bg_color_top"]), rgb(m["bg_color_bottom"])
    for s in m["suits"]:
        ser = int(s["thumbnail"].rsplit("_d", 1)[1][:-4])
        pac, (bg, ch) = card(gid, ser)
        pic = card_picture(bg, ch).resize((256, 256), Image.LANCZOS)
        pic.save(os.path.join(out, s["thumbnail"]), optimize=True); tiles.append(pic)
        print(s["thumbnail"], "<-", pac, "chara" if ch.getchannel("A").getbbox() else "bg only")
    init = m["init_suit_master_id"] % 1000
    pac, (bg, ch) = card(gid, init)
    top = head_top(ch)
    assert top is not None, (pac, "no chara")
    w, h = ch.size
    # member icon: a FACE_SIDE square from FACE_ABOVE above her head, centred on the card (both d217 cards centre her head),
    # on her colour card
    x0 = (w - FACE_SIDE) // 2; y0 = max(0, top - FACE_ABOVE)
    face = backdrop(top_c, bot_c, 128, 128).convert("RGBA")
    face.alpha_composite(ch.crop((x0, y0, x0 + FACE_SIDE, y0 + FACE_SIDE)).resize((128, 128), Image.LANCZOS))
    face = face.convert("RGB"); face.save(os.path.join(out, m["thumbnail"]), optimize=True); tiles.append(face)
    # standing: card width -> 512, head top at HEAD_Y
    f = 512.0 / w; g = ch.resize((512, int(round(h * f))), Image.LANCZOS)
    st = Image.new("RGBA", (512, 1024), (0, 0, 0, 0)); st.paste(g, (0, HEAD_Y - int(round(top * f))))
    st.save(os.path.join(out, m["standing_thumbnail"]), optimize=True)
    c = backdrop(top_c, bot_c, 512, 1024).convert("RGBA"); c.alpha_composite(st); tiles.append(c.convert("RGB"))
    print(m["thumbnail"], m["standing_thumbnail"], "<-", pac, "head top", top)
shutil.copyfile(os.path.join(members_dir, "members.json"), os.path.join(out, "members.json"))
if sheet_out:
    sh = Image.new("RGB", (len(tiles) * 130, 260), (30, 30, 30))
    for i, t in enumerate(tiles): sh.paste(t.resize((128, 256) if t.height > t.width else (128, 128)), (i * 130, 0))
    sh.save(sheet_out)
