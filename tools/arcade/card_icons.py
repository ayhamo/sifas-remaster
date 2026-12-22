"""Outfit picker pictures from the arcade's own member card art: <out>/c<member>_<series>/icon_card.png per outfit folder.

Link (data, not by eye):
  * our outfit folder c<member>_d<series>: member 1-9 = arcade c01-c09, 101-109 = arcade c11-c19 (out_index.py), so the
    arcade dress id is <arcade char> * 1000 + <series> (c101_d050 -> 11050).
  * common/common.pac -> card.pac/member_card_datas.bin, s_member_card_datas (64-byte rows: card id, number, variant,
    dress, char, series, name ...): every card of that dress names the same dress id (2 rows per dress, variant 1 basic /
    2 Finale Focus; both show the same illustration). The installed common.pac also carries the PS4-only rows added by
    lovelivePS4/costume_port/add_cards.py; common.pac.arcade is the untouched arcade table.
  * ui/member_card/<series>/mbc<dress>.pac: the card illustration of that dress, textures mbc_<dress>_chara (the girl,
    672x1100 with alpha), mbc_<dress>_bg (the card's own background), mbc_<dress>_lam (foil mask, unused here).
Picture: chara over bg, a full-width square from just above her head (top of her alpha in the middle half of the card;
head down to about the waist),
resized to SIZE. The arcade's square character_uppers_<dress> (ui/character/<series>.pac) is not a crop of this art and
exists only for the arcade's own 70 series, so it is not used (see the report).

usage: python -I -X utf8 tools/arcade/card_icons.py <game dir> <ArcadeOutfits dir (read only)> <out dir> [sheet.png]
       [--keep-copies] [--tools <dir with pac_list.py and tex2png.py>]
Writes <out>/c<m>_<s>/icon_card.png for every outfit folder that has a card, a coverage line per missing one, and an
optional check sheet. A card that is only in the rebuilt table (PS4 rows) and whose art is pixel for pixel the card of an
arcade dress (the T-shirts d151-d156 = d110, the special colours d3xx / d4xx = d0xx / d1xx: costume_port gave them the
base card's art) is skipped, since it shows another outfit; ArcHd then keeps our icon.png. --keep-copies writes them too.
A card with an empty chara layer (the PS4 Paint Memories cards d160 / d260 / d360 draw the girl in bg over black) has no
card background and would show a black tile among the coloured ones: skipped always, so ArcHd keeps our icon.png.
<out> is a staging dir: an icon_card.png an earlier run left for a folder that is a MISS now is removed (STALE line).
Without common.pac.arcade the copy check cannot run: the script stops unless --keep-copies is given."""
import glob
import hashlib
import lzma
import os
import struct
import sys

args = sys.argv[1:]
TOOLS = (__import__("os").environ["ARCADE_ROOT"] + r"/ref/love-live-sif-pc/repository/tools")
KEEP_COPIES = "--keep-copies" in args
if KEEP_COPIES: args.remove("--keep-copies")
if "--tools" in args:
    i = args.index("--tools"); TOOLS = args[i + 1]; del args[i:i + 2]
sys.path.insert(0, TOOLS)
from PIL import Image  # noqa: E402
from pac_list import parse_arc, unpack_cmp  # noqa: E402
from tex2png import decode  # noqa: E402

SIZE = 384
MARGIN = 24   # card pixels kept above the top of her hair / headwear


def arc(b):
    if b[:4] == b"cmp\0" and b[4:8] == b"lzma":
        # unknown size (all ff): the rebuilt common.pac (add_cards.py, Python's lzma) ends its stream with an end marker,
        # which a stated size refuses; the arcade's own streams decode either way
        pk, us = struct.unpack_from("<II", b, 8); s = b[16:16 + pk]
        b = lzma.LZMADecompressor(lzma.FORMAT_ALONE).decompress(s[:5] + b"\xff" * 8 + s[5:])
        assert len(b) == us, (len(b), us)
    elif b[:4] == b"cmp\0":
        b = unpack_cmp(b)
    return {(n or t): b[o:o + s] for t, n, o, s, _h in parse_arc(b)}


def card_rows(common):
    """dress id -> [card ids] from member_card_datas.bin"""
    m = arc(arc(open(common, "rb").read())["card.pac"])["member_card_datas.bin"]
    p, tab = 12, None
    while m[p:p + 4] == b"SYM\0":
        _fl, do, no, _h, ds = struct.unpack_from("<IQQII", m, p + 8)
        if m[no:m.index(b"\0", no)] == b"s_member_card_datas": tab = (do, ds)
        p += 12 + struct.unpack_from("<I", m, p + 4)[0]
    out = {}
    for i in range(tab[1] // 64):
        cid, _num, _var, dress = struct.unpack_from("<4I", m, tab[0] + 64 * i)
        out.setdefault(dress, []).append(cid)
    return out


def card_textures(pac, dress):
    """(bg, chara) RGBA of a card pac. The PS4 Paint Memories cards (d160 / d260 / d360) draw the girl in bg and leave
    chara empty."""
    tex = {n: decode(d if d[:4] != b"cmp\0" else unpack_cmp(d)) for n, d in arc(open(pac, "rb").read()).items()}
    bg, ch = tex["mbc_%d_bg" % dress].convert("RGBA"), tex["mbc_%d_chara" % dress].convert("RGBA")
    assert bg.size == ch.size, (pac, bg.size, ch.size)
    return bg, ch


def art_key(bg, ch):
    return hashlib.md5(bg.tobytes() + ch.tobytes()).hexdigest()


def card_picture(bg, ch):
    w, h = ch.size
    # top of her head: the alpha in the middle half of the card only, so a raised arm does not count
    bb = ch.getchannel("A").crop((w // 4, 0, w - w // 4, h)).point(lambda v: 255 if v > 32 else 0).getbbox()
    top = min(max(0, (bb[1] if bb else 0) - MARGIN), h - w)
    bg = bg.copy(); bg.alpha_composite(ch)
    return bg.crop((0, top, w, top + w)).convert("RGB").resize((SIZE, SIZE), Image.LANCZOS)


_arcade_art = {}
_art_skipped = []   # (pac, error) of arcade card pacs that could not be read for the copy check


def arcade_art(game, a, orig):
    """art key -> dress, for every card pac of arcade char a whose dress is in the untouched arcade table"""
    if a not in _arcade_art:
        _arcade_art[a] = {}
        for pac in glob.glob(os.path.join(game, "ui", "member_card", "*", "mbc%d[0-9][0-9][0-9].pac" % a)):
            dress = int(os.path.basename(pac)[3:-4])
            if dress in orig and dress // 1000 == a:
                try:
                    _arcade_art[a].setdefault(art_key(*card_textures(pac, dress)), dress)
                except Exception as e:  # noqa: BLE001  (report it, keep going)
                    _art_skipped.append((pac, repr(e)))
    return _arcade_art[a]


def main():
    game, outfits, out = args[:3]
    sheet = args[3] if len(args) > 3 else None
    if os.path.normcase(os.path.abspath(out)) == os.path.normcase(os.path.abspath(outfits)):
        sys.exit("the out dir is a staging dir (it may remove stale icon_card.png): not the ArcadeOutfits dir")
    common = os.path.join(game, "common", "common.pac")
    rows = card_rows(common)
    if os.path.exists(common + ".arcade"):
        orig = card_rows(common + ".arcade")
    elif KEEP_COPIES:
        orig = rows   # only labels the rows here: --keep-copies skips the copy check
    else:
        sys.exit("%s.arcade (the untouched arcade card table) is missing: the PS4-only rows cannot be told apart, so the "
                 "copy check cannot run. Restore it, or pass --keep-copies to write every card." % common)
    made, miss, tiles = 0, [], []
    names = sorted(n for n in os.listdir(outfits) if n.startswith("c") and "_d" in n and os.path.isdir(os.path.join(outfits, n)))
    for n in names:
        m, ser = int(n[1:n.index("_")]), int(n[n.index("_d") + 2:])
        a = m if m < 100 else m - 90
        dress = a * 1000 + ser
        pac = os.path.join(game, "ui", "member_card", "%03d" % ser, "mbc%d.pac" % dress)
        if dress not in rows: miss.append((n, "no member_card_datas row for dress %d" % dress)); continue
        if not os.path.exists(pac): miss.append((n, "no card pac %s" % pac)); continue
        try:
            bg, ch = card_textures(pac, dress)
        except Exception as e:  # noqa: BLE001  (report it, keep going)
            miss.append((n, "card pac %s: %r" % (pac, e))); continue
        if ch.getchannel("A").getbbox() is None:
            # the PS4 Paint Memories cards (d160 / d260 / d360): the girl is drawn in bg over black and chara is empty, so
            # the card has no background of its own (a black tile); ArcHd then keeps our icon.png like the other PS4 outfits
            miss.append((n, "card %d has an empty chara layer (girl drawn in bg over black, no card background)" % dress)); continue
        if dress not in orig and not KEEP_COPIES:
            same = arcade_art(game, a, orig).get(art_key(bg, ch))
            if same: miss.append((n, "card art is a pixel copy of the arcade card of dress %d (not this outfit's own art)" % same)); continue
        img = card_picture(bg, ch)
        d = os.path.join(out, n); os.makedirs(d, exist_ok=True)
        img.save(os.path.join(d, "icon_card.png"), optimize=True); made += 1
        tiles.append(img.resize((128, 128), Image.LANCZOS))
        print(n, dress, "cards", rows[dress], "" if dress in orig else "(PS4 row, not in common.pac.arcade)")
    print("outfit folders %d, icon_card.png %d, missing %d" % (len(names), made, len(miss)))
    for n, why in miss: print("MISS", n, why)
    # a MISS now that got a picture in an earlier run: its old icon_card.png would be installed with the rest
    for n, _why in miss:
        f = os.path.join(out, n, "icon_card.png")
        if os.path.exists(f):
            os.remove(f)
            if not os.listdir(os.path.dirname(f)): os.rmdir(os.path.dirname(f))
            print("STALE removed", f)
    for pac, why in _art_skipped: print("SKIP arcade card pac (copy check without it)", pac, why)
    if sheet and tiles:
        k = 24; sh = Image.new("RGB", (k * 128, (len(tiles) + k - 1) // k * 128), (30, 30, 30))
        for i, t in enumerate(tiles): sh.paste(t, (i % k * 128, i // k * 128))
        sh.save(sheet)


if __name__ == "__main__":
    main()
