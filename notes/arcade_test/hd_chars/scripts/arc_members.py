"""Saint Snow as deck members (MvDeckUi.ArcadeMembers): <exe>/ArcadeMembers/members.json and its pictures, from the plain
catalogue shots of the songs that play them (-arcoutfitshots <sec> -arcoutfitplain on 91930 / 91900 / 91380: the arcade HD
girls alone, once on black and once on white; out_icons.py cuts them out the same way as the arcade outfit icons).
  member_<id>.png        128x128 face on her colour card (Switch Video Members, member icons)
  standing_<id>.png      512x1024 transparent, head at the top quarter, cut at the thigh (deck portrait, SIFAS layout)
  suit_<id>_<series>.png 256x256 head to thigh on her colour card (deck outfit picture), one per arcade outfit
Shot ids: hd/c<id>_<series>.arch ids. Below 111 they are stand-in slots (Sarah on the lower id), 111/112 are the girls.
Suit name: the arcade card's dress name (ArcadeOutfits/index.json), else the titles of the songs that play that outfit
(ArcadeMV/<live>/manifest.json "title").
The 91380 shots used: Sarah at 45 s, Leah at 12 s (-arcoutfitshots; standing, eyes open: picked by eye from 8/12/20/30/45 s).
Run: host venv via tools/pyhost/hostrun.py (--map /deps=; was Docker python:3.12-slim -I):
  arc_members.py <shots dir> <exe dir> <sheet png>
<shots dir>/<live>/out_<id>_k.png and _w.png; writes <exe dir>/ArcadeMembers."""
import glob
import json
import os
import sys

sys.path[:0] = ["/deps", os.path.dirname(os.path.abspath(__file__))]
from PIL import Image  # noqa: E402
from out_icons import backdrop, cutout, on_card, upper_box  # noqa: E402

shots, exe, sheet_out = sys.argv[1:4]
# PLACEHOLDER colours (neither the SIFAS nor the arcade data has a colour card for them): pale cards in the SIFAS style,
# Sarah sky blue, Leah lavender
GIRLS = {111: ("Sarah Kazuno", (0.70, 0.86, 0.98), (0.89, 0.95, 1.0)), 112: ("Leah Kazuno", (0.85, 0.82, 0.97), (0.95, 0.94, 1.0))}
GROUP = {"id": 5, "name": "Saint Snow"}
out_dir = os.path.join(exe, "ArcadeMembers"); os.makedirs(out_dir, exist_ok=True)
rgb = lambda c: tuple(int(round(x * 255)) for x in c)

# live -> [(shot id, girl id, series)] from the hd folders; series -> song titles
plays, titles = {}, {}
for hd in sorted(glob.glob(os.path.join(exe, "Arcade", "*", "hd"))):
    live = os.path.basename(os.path.dirname(hd))
    ids = sorted((int(os.path.basename(f).split("_")[0][1:]), os.path.basename(f).split("_")[1].split(".")[0]) for f in glob.glob(os.path.join(hd, "c*_*.arch")))
    if not ids: continue
    # one file per girl and outfit (every Saint Snow outfit on every song, 2026-12-02): the girl is the file id's rank among
    # the distinct ids (ArcHd.HdGirl)
    rank = {i: n for n, i in enumerate(sorted({i for i, _ in ids}))}
    plays[live] = [(i, (111 + rank[i] if ids[0][0] < 111 else i), ser) for i, ser in ids]
    man = os.path.join(exe, "ArcadeMV", live, "manifest.json")
    t = json.load(open(man, encoding="utf-8")).get("title") if os.path.exists(man) else None
    for _, _, ser in plays[live]:
        if t and t not in titles.setdefault(ser, []): titles[ser].append(t)

# suit name: the arcade card's dress name of the series (ArcadeOutfits/index.json, out_index.py: d200 Believe again, d217
# Awaken the power, d260 Snow Paint Memories), not the songs that play it (every song has every outfit of theirs now)
_ix = os.path.join(exe, "ArcadeOutfits", "index.json")
dress = json.load(open(_ix, encoding="utf-8")) if os.path.exists(_ix) else {}
members, tiles = {}, []
for live, girls in sorted(plays.items()):
    for shot, gid, ser in girls:
        k = os.path.join(shots, live, "out_%d_k.png" % shot); w = k[:-6] + "_w.png"
        if gid not in GIRLS or not os.path.exists(k) or not os.path.exists(w): continue
        name, top, bot = GIRLS[gid]; top, bot = rgb(top), rgb(bot)
        m = members.setdefault(gid, {"member_master_id": gid, "source": "arcade", "name": name, "group": GROUP,
                                     "thumbnail": "member_%d.png" % gid, "standing_thumbnail": "standing_%d.png" % gid,
                                     "init_suit_master_id": 0, "live_start_se_non_playable": [],
                                     "bg_color_top": list(GIRLS[gid][1]) + [1.0], "bg_color_bottom": list(GIRLS[gid][2]) + [1.0], "suits": []})
        sid = 900000000 + gid * 1000 + int(ser.lstrip("d"))   # MvDeckUi.ArcSuit
        if any(s["suit_master_id"] == sid for s in m["suits"]): continue
        girl = cutout(k, w)
        suit = on_card(girl, upper_box(girl), top, bot); suit.save(os.path.join(out_dir, "suit_%d_%s.png" % (gid, ser)), optimize=True)
        tiles.append(suit)
        m["suits"].append({"suit_master_id": sid, "name": "%s (arcade): %s" % (name, dress.get(ser) or " / ".join(titles.get(ser, [ser]))),
                           "thumbnail": "suit_%d_%s.png" % (gid, ser), "model_local": False, "model_fetchable": False,
                           "view2_model_asset_path": None, "view2_model_local": None, "default": False})
        if m["init_suit_master_id"]: continue
        # first outfit (lowest live id): her member icon and standing picture
        m["init_suit_master_id"] = sid
        bb = girl.getchannel("A").point(lambda v: 255 if v > 55 else 0).getbbox(); h = bb[3] - bb[1]
        face = upper_box(girl, 0.27, 0.02)
        on_card(girl, face, top, bot, 128).save(os.path.join(out_dir, "member_%d.png" % gid), optimize=True)
        tiles.append(on_card(girl, face, top, bot))
        # standing: her height 1320 px (head to thigh fills the 512x1024 below a 230 px top margin, as the SIFAS ones)
        f = 1320.0 / h; g = girl.resize((int(girl.width * f), int(girl.height * f)), Image.LANCZOS)
        ub = upper_box(g); cx = (ub[0] + ub[2]) // 2
        st = Image.new("RGBA", (512, 1024), (0, 0, 0, 0)); st.paste(g, (256 - cx, 230 - int(bb[1] * f)))   # paste takes negative offsets
        st.save(os.path.join(out_dir, "standing_%d.png" % gid), optimize=True)
        card = backdrop(top, bot, 512, 1024).convert("RGBA"); card.alpha_composite(st); tiles.append(card.convert("RGB"))

json.dump({"groups": [dict(GROUP, display_order=4)], "members": [members[k] for k in sorted(members)]},
          open(os.path.join(out_dir, "members.json"), "w", encoding="utf-8"), ensure_ascii=False, indent=1)
if tiles:
    sh = Image.new("RGB", (len(tiles) * 130, 260), (30, 30, 30))
    for i, t in enumerate(tiles): sh.paste(t.resize((128, 256) if t.height > t.width else (128, 128)), (i * 130, 0))
    sh.save(sheet_out)
print("members", sorted(members), "suits", sum(len(m["suits"]) for m in members.values()))
