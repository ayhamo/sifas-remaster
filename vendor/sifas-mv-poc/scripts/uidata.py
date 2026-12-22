"""Export the data the in-player song select and MV deck screens need (JSON + images; the C# player has no sqlite).

Output: <root>/ui/data/{songs,members,strings}.json, jackets/<live_id>.jpg, thumbs/..., REPORT.md
Images are written only when their pack is already in data/packs, unless UIDATA_FETCH lists their kind.
Rules come from library/ui_probe/song_select_ui.md and mv_deck_rules.md (RVAs cited inline).

Run (stdlib only; mvlib is imported for the DB handles, the asset index and decrypt):
  MSYS_NO_PATHCONV=1 docker run --rm -v (__import__("os").environ["SIFAS_DEV"] + r"/vendor/sifas-mv-poc:/w") python:3.12-slim python -I /w/scripts/uidata.py
"""
import html, json, os, re, shutil, sys, wave

sys.dont_write_bytecode = True   # leave no __pycache__ behind
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import mvlib
import sqlite3

m, ROOT = mvlib.m, mvlib.ROOT
OUT = f"{ROOT}/ui/data"
d = sqlite3.connect(f"file:{mvlib.W}/data/db/dictionary_en_k.db?mode=ro", uri=True)
DIC = dict(d.execute("select id, message from m_dictionary"))
assets, deps, _ = mvlib.index()
CACHED = set(os.listdir(mvlib.PACK_DIR)) if os.path.isdir(mvlib.PACK_DIR) else set()
missing_images = {}   # kind -> [ids]
# UIDATA_FETCH=jacket,stage_thumb,... downloads the packs of those image kinds (default: none, local packs only)
FETCH = set(filter(None, os.environ.get("UIDATA_FETCH", "").split(",")))


def raw(key):
    """'k.xxx' -> dictionary text as stored (Jigbox TextView markup and HTML entities kept)."""
    if not key:
        return None
    return DIC.get(key[2:] if key.startswith("k.") else key)


def en(key):
    t = raw(key)
    return html.unescape(t) if t is not None else None


def image(asset_path, rel_noext, kind, ident):
    """Decrypt a 'texture' table image from a locally cached pack. Returns the data-relative path or None."""
    if not asset_path or asset_path not in assets:
        missing_images.setdefault(kind, set()).add(ident); return None
    t, pack, head, size, k1, k2 = assets[asset_path]
    if pack not in CACHED and kind in FETCH:
        try:
            mvlib.get_pack(pack); CACHED.add(pack)   # same CDN path mvlib uses for MVs
        except Exception as e:
            print("fetch failed", kind, ident, e)
    if pack not in CACHED:
        missing_images.setdefault(kind, set()).add(ident); return None
    with open(os.path.join(mvlib.PACK_DIR, pack), "rb") as f:
        f.seek(head); buf = f.read(size)
    img = mvlib.decrypt(buf, k1, k2)
    ext = ".jpg" if img[:2] == b"\xff\xd8" else ".png" if img[:4] == b"\x89PNG" else ".bin"
    rel = rel_noext + ext
    os.makedirs(os.path.dirname(f"{OUT}/{rel}"), exist_ok=True)
    open(f"{OUT}/{rel}", "wb").write(img)
    return rel


def model_state(model_path):
    """local: the converted PC bundles of the model and all its deps exist in library/win/lib (same rule as suitindex.py,
    which the player loads from); fetchable: they are all in the asset index."""
    if not model_path or model_path not in assets:
        return False, False
    seen, stack = set(), [model_path]
    while stack:
        p = stack.pop()
        if p not in seen:
            seen.add(p); stack.extend(deps.get(p, ()))
    local = all(os.path.exists(f"{ROOT}/win/lib/{assets[p][0]}/{p.encode().hex()}.unity3d") for p in seen if p in assets)
    return local, all(p in assets for p in seen)


def wav_ms(bgm):
    p = f"{ROOT}/win/lib/audio/{bgm}.wav"
    if not os.path.exists(p):
        return None
    try:
        with wave.open(p) as w:
            return round(w.getnframes() * 1000 / w.getframerate())
    except Exception:
        return None


# ---------------------------------------------------------------- lookups
GROUPS = {g: {"id": g, "name": en(n), "display_order": o}
          for g, n, o in m.execute("select member_group, group_name, display_order from m_member_group")}
UNITS = {u: {"id": u, "name": en(n)} for u, n in m.execute("select member_unit, unit_name from m_member_unit")}
UNITS[99] = {"id": 99, "name": en("k.m_filter_condition_pattern_member_group_and_unit_other")}  # filter "Other" = unit 99
ATTR = {i: DIC.get(f"card_attribute_name_{i}") for i in (1, 2, 3, 4, 5, 6, 9)}
INIT_SUIT = dict(m.execute("select member_m_id, suit_m_id from m_member_init"))
FIRST_NP_SUIT = {}
for sid, mem in m.execute("select id, member_m_id from m_suit_non_playable order by id"):
    FIRST_NP_SUIT.setdefault(mem, sid)
STAGES = {sid: (name, thumb) for sid, name, thumb in
          m.execute("select id, stage_name, stage_thumbnail_asset_path from m_live_stage")}


def rgba(v):
    """ColorVO(uint) @0x2A3AE1C reads 0xRRGGBBAA; written as [r, g, b, a] floats."""
    v = int(v) & 0xFFFFFFFF
    return [round((v >> 24) / 255, 4), round(((v >> 16) & 255) / 255, 4), round(((v >> 8) & 255) / 255, 4), round((v & 255) / 255, 4)]


# CellVO.Colors (.ctor @0x25E3C84) = m_member_group (music_select_dark/light/title_color); UpdateCellColor @0x25CC020
GROUP_COLORS = {g: {"dark": rgba(a), "light": rgba(b), "title": rgba(c)} for g, a, b, c in m.execute(
    "select member_group, music_select_dark_color, music_select_light_color, music_select_title_color from m_member_group")}
# BackgroundDM.GetLiveDifficultyStageBackgroundVO @0x2175430 (library/ui_probe/backgrounds.md 2.1)
STAGE_BG = dict(m.execute("select id, stage_background_asset_path from m_live_stage"))
STAGE2D_BG = dict(m.execute("select live_difficulty_type, result_background_asset_path from m_live_stage_2d"))


def deck_background(live):
    """LiveMvDeckSelectScene.OnEnter: the Expert difficulty (LiveDifficultyIds[30]) stage background."""
    row = m.execute("select live_difficulty_id, live_3d_asset_master_id, live_difficulty_type from m_live_difficulty "
                    "where live_id=? and live_difficulty_type=30 and unlock_pattern not in (3,5,6,7,8,9,10) "
                    "order by live_difficulty_id", (live,)).fetchone()
    if not row:
        return None, None
    ld, a3d, dtype = row
    if a3d:
        st = m.execute("select live_stage_master_id from m_live_3d_asset where id=?", (a3d,)).fetchone()
        path = STAGE_BG.get(st[0]) if st else None
    else:
        path = STAGE2D_BG.get(dtype)
    return path, (image(path, f"backgrounds/{path.encode().hex()}", "deck_background", live) if path else None)


def original_lineup(mapping_id):
    """GetMemberMasterIdByPos @0x2681828 / GetSuitMasterIdByPos @0x268285C, Original deck, no user deck rows.
    Member: m_live_member_mapping overlaid by m_live_override_member_mapping (null member -> member_non_playable_master_id).
    Suit: mapping/override suit (ownership assumed) -> m_member_init.suit_m_id -> first m_suit_non_playable of the member.
    (The override's suit_non_playable_master_id is not in the noted chain; it is exported as a separate field.)"""
    rows = {pos: dict(position=pos, member_master_id=mem, is_center=bool(c), card_position=cp, suit=s, np_suit=None)
            for pos, mem, c, cp, s in m.execute(
                "select position, member_master_id, is_center, card_position, suit_master_id from m_live_member_mapping "
                "where mapping_id=?", (mapping_id,))}
    for pos, mem, npm, c, cp, s, nps in m.execute(
            "select position, member_master_id, member_non_playable_master_id, is_center, card_position, suit_master_id, "
            "suit_non_playable_master_id from m_live_override_member_mapping where mapping_id=?", (mapping_id,)):
        rows[pos] = dict(position=pos, member_master_id=mem if mem is not None else npm, is_center=bool(c),
                         card_position=cp, suit=s, np_suit=nps, overridden=True)
    out = []
    for pos in sorted(rows):
        r = rows[pos]
        mem = r["member_master_id"]
        if r["suit"] is not None:
            suit, src = r["suit"], "mapping"
        elif mem in INIT_SUIT:
            suit, src = INIT_SUIT[mem], "m_member_init"
        elif mem in FIRST_NP_SUIT:
            suit, src = FIRST_NP_SUIT[mem], "m_suit_non_playable"
        else:
            suit, src = None, None
        e = {"position": pos, "member_master_id": mem, "suit_master_id": suit, "suit_source": src,
             "card_position": r["card_position"], "is_center": r["is_center"]}
        if r.get("overridden"):
            e["override"] = True; e["override_suit_non_playable_master_id"] = r["np_suit"]
        out.append(e)
    return out


# ---------------------------------------------------------------- songs
BASIC = {l for (l,) in m.execute("select distinct live_id from m_live_difficulty "
                                 "where live_difficulty_type < 35 and unlock_pattern not in (3,5,6,7,8,9,10)")}
mv_lives = {l for (l,) in m.execute("select distinct live_id from m_live_mv")}
movie_lives = {l for (l,) in m.execute("select distinct live_id from m_live_movie where codec='h264'")}
excluded = sorted(l for l in mv_lives | movie_lives if l == 9999)   # test row: unlock_pattern 3 only, never listed by GetBasic
lives = m.execute(
    "select live_id, name, pronunciation, member_group, member_unit, live_member_mapping_id, jacket_asset_path, bgm_path, "
    "chorus_bgm_path, is_2d_live, display_order, copyright, source from m_live where live_id in (%s) "
    "order by display_order, live_id" % ",".join(str(x) for x in sorted((BASIC | mv_lives | movie_lives) - set(excluded)))).fetchall()   # GetBasic: every Basic live is listed, 2D-only ones with the MV button disabled

songs, n_mv, n_dl = [], 0, 0
for (live, name, pron, grp, unit, mapping, jacket, bgm, chorus, is2d, order, copyright_, source) in lives:
    count = m.execute("select count(*) from m_live_member_mapping where mapping_id=?", (mapping,)).fetchone()[0]
    # attribute: default_attribute of the Basic-category Expert (type 30) difficulty (CellVO.LiveDifficultyIds[30]);
    # attributes: the default_attribute of every difficulty in CellVO.LiveDifficultyIds (CellVO ctor 0x25E3C84 @0x25E4500:
    # the GetBasic group rows keyed by type), i.e. the Basic rows: SQL 'WHERE unlock_pattern NOT IN (?, ?)' = (9, 8)
    # @0x20A799C, b__20_0 0x25E17CC type < 35, b__1 0x25E3B84 unlock not in {3,5,6,7,8,10} (InitializeArray @0x20A787C).
    # The Attribute filter (GetExcludedLiveIdsFromAttribute 0x20AA658, b__7 0x25E6EDC / b__9 0x25E6FB0) reads only these.
    ex = m.execute("select default_attribute from m_live_difficulty where live_id=? and live_difficulty_type=30 and "
                   "unlock_pattern not in (3,5,6,7,8,9,10) order by live_difficulty_id", (live,)).fetchone()
    attrs = sorted({a for (a,) in m.execute("select distinct default_attribute from m_live_difficulty where live_id=? "
                                            "and live_difficulty_type < 35 and unlock_pattern not in (3,5,6,7,8,9,10)", (live,))})
    jrel = image(jacket, f"jackets/{live}", "jacket", live)
    s = {"live_id": live, "music_id": None, "name": en(name), "name_key": name, "pronunciation": en(pron),
         "display_order": order, "category": "basic" if live in BASIC else None,
         "member_group": {"id": grp, "name": GROUPS.get(grp, {}).get("name")},
         "unit": ({"id": unit, "name": UNITS.get(unit, {}).get("name")} if unit is not None else None),
         "member_count": count, "is_2d_live": bool(is2d), "is_movie_live": live in movie_lives,
         "attribute": ({"id": ex[0], "name": ATTR.get(ex[0])} if ex else None),
         "attributes": [{"id": a, "name": ATTR.get(a)} for a in attrs],
         "copyright": en(copyright_), "source": en(source),
         "jacket": jrel, "jacket_asset_path": jacket,
         "colors": GROUP_COLORS.get(grp),
         "deck_background_asset_path": None, "deck_background": None,
         "bgm_path": bgm, "chorus_bgm_path": chorus, "duration_ms": wav_ms(bgm),
         "mvs": []}
    s["music_id"] = m.execute("select music_id from m_live where live_id=?", (live,)).fetchone()[0]
    # LiveMvDeckSelect DeckNameTextView on the Original tab: m_live.original_deck_name (deck_customize.md 1)
    s["original_deck_name"] = en(m.execute("select original_deck_name from m_live where live_id=?", (live,)).fetchone()[0])
    s["deck_background_asset_path"], s["deck_background"] = deck_background(live)
    if live in mv_lives and live not in movie_lives:
        lineup = original_lineup(mapping)
        st = mvlib.stages(live)
        for i, (pos, stage_id, asset3d) in enumerate(st):
            rendered = m.execute("select live_stage_master_id from m_live_3d_asset where id=?", (asset3d,)).fetchone()[0]
            sname, sthumb = STAGES.get(stage_id, (None, None))
            key = mvlib.mv_key(live, asset3d)
            dl = os.path.exists(f"{ROOT}/win/mvs/{key}/manifest.json")
            thumb = image(sthumb, f"thumbs/stage/{stage_id}", "stage_thumb", stage_id) if sthumb else None
            s["mvs"].append({"live_3d_asset_id": asset3d, "kind": "3d", "position": pos, "stage_id": stage_id,
                             "stage_name": en(sname), "rendered_stage_id": rendered,
                             "rendered_stage_name": en(STAGES[rendered][0]) if rendered in STAGES else None,
                             "stage_thumbnail": thumb, "stage_thumbnail_asset_path": sthumb,
                             "initial": i == len(st) - 1, "downloaded": dl, "dir": key,
                             "original_lineup": lineup})
            n_mv += 1; n_dl += dl
    if live in movie_lives:
        key = f"{live}_movie"
        dl = os.path.exists(f"{ROOT}/win/mvs/{key}/manifest.json")
        s["mvs"].append({"live_3d_asset_id": None, "kind": "video", "position": None, "stage_id": None,
                         "stage_name": None, "initial": True, "downloaded": dl, "dir": key, "original_lineup": None})
        n_mv += 1; n_dl += dl
    songs.append(s)

# ---------------------------------------------------------------- members (GetLiveMvMemberGroupVOs @0x25EC9C4)
members = []
MEMBER_NAME_KEY = dict(m.execute("select id, name from m_member"))
gorder = {g: v["display_order"] for g, v in GROUPS.items()}
rows = [("member", i, g, n, t, st) for i, g, n, t, st in m.execute(
    "select id, member_group, name, thumbnail_image_asset_path, standing_thumbnail_image_asset_path from m_member")]
rows += [("non_playable", i, g, None, t, st) for i, g, t, st in m.execute(
    "select id, member_group, thumbnail_image_asset_path, standing_thumbnail_image_asset_path from m_member_non_playable")]
rows.sort(key=lambda r: ((gorder.get(r[2]) is not None, gorder.get(r[2]) or 0), r[1], r[0] != "member"))
# LiveMvDeckMemberParts gradation (DeckMember*VO MemberBgColorTop/Bottom): standing_thumbnail_background_upper/bottom_color
STAND_COLORS = {("member", i): (rgba(u), rgba(b)) for i, u, b in m.execute(
    "select id, standing_thumbnail_background_upper_color, standing_thumbnail_background_bottom_color from m_member")}
STAND_COLORS.update({("non_playable", i): (rgba(u), rgba(b)) for i, u, b in m.execute(
    "select id, standing_thumbnail_background_upper_color, standing_thumbnail_background_bottom_color from m_member_non_playable")})
SUIT_VIEW2 = dict(m.execute("select suit_master_id, model_asset_path from m_suit_view where view_status=2"))
n_suits = n_suit_local = n_suit_fetch = 0
for src, mid, grp, name, thumb, sthumb in rows:
    nm = en(name or MEMBER_NAME_KEY.get(mid))   # non-playable 210-212 share m_member ids (m_dic_member_name_211 is not Mia)
    if src == "member":   # GetMemberSuitVOs @0x25F14B8: m_suit WHERE member_m_id ORDER BY display_order (owned filter dropped)
        srows = m.execute("select id, name, thumbnail_image_asset_path, model_asset_path from m_suit where member_m_id=? "
                          "order by display_order, id", (mid,)).fetchall()
    else:                 # non-playable: all m_suit_non_playable rows ORDER BY id
        srows = m.execute("select id, name, thumbnail_image_asset_path, model_asset_path from m_suit_non_playable "
                          "where member_m_id=? order by id", (mid,)).fetchall()
    suits = []
    for sid, sname, sth, model in srows:
        local, fetch = model_state(model)
        # m_suit_view (GetMvLiveMember3DAssetVOs b__1 0x2629608): view-status 2 model (Rina-chan Board off), member 209 only
        v2 = SUIT_VIEW2.get(sid) if src == "member" else None
        v2_local = model_state(v2)[0] if v2 else None
        n_suits += 1; n_suit_local += local; n_suit_fetch += fetch
        suits.append({"suit_master_id": sid, "name": en(sname), "thumbnail_asset_path": sth,
                      "thumbnail": image(sth, f"thumbs/suit/{sid}", "suit_thumb", sid) if sth else None,
                      "model_local": local, "model_fetchable": fetch,
                      "view2_model_asset_path": v2, "view2_model_local": v2_local,
                      "default": INIT_SUIT.get(mid) == sid if src == "member" else FIRST_NP_SUIT.get(mid) == sid})
    members.append({"member_master_id": mid, "source": src, "name": nm,
                    "group": {"id": grp, "name": GROUPS.get(grp, {}).get("name")},
                    "thumbnail_asset_path": thumb, "standing_thumbnail_asset_path": sthumb,
                    "thumbnail": image(thumb, f"thumbs/member/{src}_{mid}", "member_thumb", mid) if thumb else None,
                    "standing_thumbnail": image(sthumb, f"thumbs/member_standing/{src}_{mid}", "member_standing_thumb", mid)
                    if sthumb else None,
                    "init_suit_master_id": INIT_SUIT.get(mid) if src == "member" else FIRST_NP_SUIT.get(mid),
                    # centre voice cues (GetCenterVoiceSoundCueVO 0x25ED8E8): m_live_start_se (member_id, love_level <= user's)
                    # on the playable row, m_live_start_se_non_playable on the non-playable row (MvDeckUi merges both per id)
                    "live_start_se": [{"love_level": lv, "voice_asset_path": v} for lv, v in m.execute(
                        "select love_level, voice_asset_path from m_live_start_se where member_id=? order by love_level",
                        (mid,))] if src == "member" else [],
                    "live_start_se_non_playable": [v for (v,) in m.execute(
                        "select voice_asset_path from m_live_start_se_non_playable where member_id=?", (mid,))]
                    if src == "non_playable" else [],
                    "bg_color_top": STAND_COLORS.get((src, mid), (None, None))[0], "bg_color_bottom": STAND_COLORS.get((src, mid), (None, None))[1],
                    "suits": suits})
# ORDER BY display_order (SQLite puts NULL first), empty groups dropped
groups_out = [dict(v) for v in sorted(GROUPS.values(), key=lambda v: (v["display_order"] is not None, v["display_order"] or 0, v["id"]))
              if any(x["group"]["id"] == v["id"] for x in members)]

# ---------------------------------------------------------------- strings
FAMILIES = r"^(live_music_select|live_mv|live_pose|live_option|live_resum|live_before_popup|live_set|common_l|common_ls|" \
           r"download|exception_l|maintenance|warning_l|tips_|m_dic_group_name|m_dic_unit_name|m_dic_stage_name|" \
           r"m_dic_member_name|m_dic_member_face_board|m_filter|m_sorter|song_name|song_pronunciation|song_copyright|song_source|suit_name|" \
           r"card_attribute_name|m_live_music_select|global|menu|help_detail_(text|topc)_13$|tower_l_p1107$)"
strings_en = {k: v for k, v in DIC.items() if re.match(FAMILIES, k)}
dic_ids = {str(i): t[2:] if t and t.startswith("k.") else t for i, t in m.execute("select id, text from m_dic")}
for t in dic_ids.values():   # numeric m_dic ids (e.g. 200017, 690011) used by the screens' code
    if t in DIC:
        strings_en.setdefault(t, DIC[t])
strings = {"note": "keys without the 'k.' prefix; text as stored (Jigbox TextView markup, HTML entities like &apos;)",
           "en": dict(sorted(strings_en.items())), "dic_ids": dic_ids}

# ---------------------------------------------------------------- filters (library/ui_probe/song_filter.md 2.4/2.5)
# m_filter WHERE filter_scene=2 ORDER BY display_order; conditions ORDER BY display_index; titles m_filter_category_setting.
# Enum names (persistence format, 4.9) from re/dump/dump.cs: FilterCategory, FilterCondition*, SorterConditionMusic, SortOrder.
FILTER_TABLES = {2: "card_attribute", 7: "live_clear_status", 8: "live_challenge_status", 12: "member_group_and_unit",
                 34: "play_list", 36: "live_category"}
FILTER_ENUM = {
    2: {1: "Attribute1", 2: "Attribute2", 3: "Attribute3", 4: "Attribute4", 5: "Attribute5", 6: "Attribute6", 8: "All",
        9: "NoAttribute"},
    7: {1: "Cleared", 2: "NotCleared", 3: "All"}, 8: {1: "Achieved", 2: "NotAchieved", 3: "All"},
    12: {1: "Muse", 2: "Aqours", 3: "Niji", 4: "Printemps", 5: "Bibi", 6: "LilyWhite", 7: "Cyaron", 8: "Azalea",
         9: "GuiltyKiss", 10: "Solo", 11: "Other", 12: "All", 13: "Azuna", 14: "DiverDiva", 15: "Qu4rtz", 16: "Liella",
         17: "NijiUnit4"},
    34: {1: "All", 2: "One", 3: "Two", 4: "Three"}, 36: {1: "Live3d", 2: "Live2d", 3: "All"}}
CATEGORY_ENUM = {2: "CardAttribute", 7: "LiveClearStatus", 8: "LiveChallengeStatus", 12: "MemberGroupAndUnit",
                 34: "PlayList", 36: "LiveCategory"}
CAT_TITLE = dict(m.execute("select filter_category, title from m_filter_category_setting"))
filters = []
for cat, pat, order, btype, bstyle, cols, sel in m.execute(
        "select filter_category, pattern_id, display_order, button_type, button_style, column_constraint, select_type "
        "from m_filter where filter_scene=2 order by display_order").fetchall():
    conds = []
    for c, data, img, text, tc, toc, idx, dflt in m.execute(
            f"select condition, condition_data, image_asset_path, text, text_color, text_outline_color, display_index, "
            f"is_default from m_filter_condition_pattern_{FILTER_TABLES[cat]} where pattern_id=? order by display_index",
            (pat,)).fetchall():
        conds.append({"condition": c, "name": FILTER_ENUM[cat].get(c), "data": data, "text": en(text),
                      "text_color": rgba(tc) if tc is not None else None,
                      "text_outline_color": rgba(toc) if toc is not None else None,
                      "image_asset_path": img,
                      "image": image(img, f"filter/{cat}_{c}", "filter_condition", f"{cat}_{c}") if img else None,
                      "display_index": idx, "is_default": bool(dflt), "is_all": FILTER_ENUM[cat].get(c) == "All"})
    filters.append({"category": cat, "name": CATEGORY_ENUM[cat], "title": en(CAT_TITLE.get(cat)), "pattern_id": pat,
                    "display_order": order, "button_type": btype, "button_style": bstyle, "column_constraint": cols,
                    "select_type": sel, "conditions": conds})
srow = m.execute("select sorter_category, pattern_id, default_order, button_type, button_style, column_constraint "
                 "from m_sorter where sorter_scene=2").fetchone()
sorter = {"category": srow[0], "name": "Music", "pattern_id": srow[1], "default_order": srow[2], "button_type": srow[3],
          "button_style": srow[4], "column_constraint": srow[5],
          "conditions": [{"condition": c, "name": {1: "Default", 2: "MusicName", 3: "RecommendedScore"}.get(c),
                          "text": en(t), "display_index": i, "is_default": bool(dflt)} for c, t, i, dflt in m.execute(
              "select condition, text, display_index, is_default from m_sorter_condition_pattern_music where pattern_id=? "
              "order by display_index", (srow[1],)).fetchall()]}
filters_out = {"source": "m_filter/m_sorter scene 2 (FilterDM/SorterDM; library/ui_probe/song_filter.md)",
               "storage_key_show_filter_first": m.execute(
                   "select storage_key from m_filter_sorter_setting where filter_scene=2 and sorter_scene=2").fetchone()[0],
               "filters": filters, "sorter": sorter}

# ---------------------------------------------------------------- write
os.makedirs(OUT, exist_ok=True)
for fn, obj in (("songs.json", {"source": "m_live (+m_live_mv, m_live_movie), default sort m_live.display_order asc",
                                "songs": songs}),
                ("members.json", {"groups": groups_out, "members": members}),
                ("backgrounds.json", {"source": "m_member background_upper_left/bottom_right_color (GetCommonBackgroundCharacterColorVOs @0x217526C)",
                                      "members": {str(i): {"upper_left": rgba(a), "bottom_right": rgba(b)} for i, a, b in m.execute(
                                          "select id, background_upper_left_color, background_bottom_right_color from m_member")}}),
                ("filters.json", filters_out),
                ("strings.json", strings)):
    with open(f"{OUT}/{fn}.part", "w", encoding="utf-8") as f:
        json.dump(obj, f, ensure_ascii=False, indent=1)
    os.replace(f"{OUT}/{fn}.part", f"{OUT}/{fn}")

stats = {"songs": len(songs), "songs_basic": sum(s["category"] == "basic" for s in songs),
         "songs_video": sum(s["is_movie_live"] for s in songs), "mvs": n_mv, "mvs_downloaded": n_dl,
         "excluded": excluded, "jackets_written": sum(1 for s in songs if s["jacket"]),
         "duration_known": sum(1 for s in songs if s["duration_ms"]),
         "members": len(members), "suits": n_suits, "suits_model_local": n_suit_local, "suits_model_fetchable": n_suit_fetch,
         "strings_en": len(strings_en), "dic_ids": len(dic_ids),
         "strings_bytes": os.path.getsize(f"{OUT}/strings.json"),
         "images_missing": {k: len(v) for k, v in missing_images.items()},
         "jackets_missing_live_ids": sorted(missing_images.get("jacket", []))}

print(json.dumps(stats, indent=1))

# ---------------------------------------------------------------- REPORT.md
not_dl = [mv["dir"] for s in songs for mv in s["mvs"] if not mv["downloaded"]]
jk = sorted(s["live_id"] for s in songs if s["jacket"])
thumbs_written = sorted(os.path.relpath(os.path.join(p, f), OUT) for p, _, fs in os.walk(f"{OUT}/thumbs") for f in fs) \
    if os.path.isdir(f"{OUT}/thumbs") else []
report = f"""# UI data export (scripts/uidata.py)

Run: `MSYS_NO_PATHCONV=1 docker run --rm -v (__import__("os").environ["SIFAS_DEV"] + r"/vendor/sifas-mv-poc:/w") python:3.12-slim python -I /w/scripts/uidata.py`
(stdlib only; imports `mvlib` for the DB handles, the asset index and `decrypt`). No network: images are written only
when their pack is already in `data/packs`.

## Sources
| Output | Tables / columns | Rule (library/ui_probe notes) |
|---|---|---|
| song list | every Basic live (GetBasic) plus lives with `m_live_mv` rows or an `m_live_movie` h264 row; 2D-only lives get the disabled MV button | |
| order | `m_live.display_order` ASC, tie `live_id` | `m_sorter` scene 2: default_order 1 (Asc), condition Default (is_default) = display_order (SortLiveMusicVOs 0x20A9A1C) |
| name, pronunciation, copyright, source | `m_live` keys -> `dictionary_en_k.db m_dictionary` (key without `k.`), HTML-unescaped | |
| category | `basic` if in GetBasic (0x20A7800): `m_live_difficulty` type < 35, unlock_pattern NOT IN (3,5,6,7,8,9,10) | |
| member_group / unit | `m_member_group.group_name`, `m_member_unit.unit_name`; unit 99 = filter "Other" text | |
| attribute | `default_attribute` of the Basic Expert (type 30) difficulty (CellVO.LiveDifficultyIds[30]); `attributes` = the Basic difficulties' attributes, all the Attribute filter reads (type < 35, unlock_pattern NOT IN (3,5,6,7,8,9,10), GetExcludedLiveIdsFromAttribute 0x20AA658); empty for non-Basic lives; names `card_attribute_name_N` | |
| jacket | `m_live.jacket_asset_path` -> asset DB `texture` -> decrypted JPEG | |
| bgm / chorus | `m_live.bgm_path`, `chorus_bgm_path` (song-select preview cue) | |
| duration_ms | length of `library/win/lib/audio/<bgm_path>.wav` (not in master data) | |
| mvs (3d) | `m_live_mv` ORDER BY position; `stage_name` = `m_live_stage.stage_name` of `m_live_mv.live_stage_master_id`; `rendered_stage_id` = `m_live_3d_asset.live_stage_master_id`; `initial` = last position | GetSelectableStageVOs 0x25EF5F4, LiveMvDeckSelectVO 0x25EC500 |
| mvs (video) | dir `<live>_movie`, no stages, `original_lineup` null (no deck tab) | GetTabVOs 0x25EF21C |
| downloaded | `library/win/mvs/<dir>/manifest.json` exists | |
| original_lineup | `m_live_member_mapping` (+ `m_live_override_member_mapping`); suit = mapping suit -> `m_member_init.suit_m_id` -> first `m_suit_non_playable`; plus card_position, is_center, suit_source | GetMemberMasterIdByPos 0x2681828, GetSuitMasterIdByPos 0x268285C (no user deck, ownership assumed). Identical for every stage of a live (mapping is per live) |
| members | `m_member` + `m_member_non_playable`, grouped by `m_member_group` ORDER BY display_order (empty groups dropped), id order in group | GetLiveMvMemberGroupVOs 0x25EC9C4 |
| suits | playable: `m_suit` ORDER BY display_order (owned filter dropped); non-playable: `m_suit_non_playable` ORDER BY id; `model_local` = PC bundle in `library/win/lib`; `model_fetchable` = model + deps in the asset index | GetMemberSuitVOs 0x25F14B8 |
| strings.json `en` | families live_music_select*, live_mv*, live_pose* (pause popup), live_option*, live_resum*, live_before_popup*, live_set*, common_l/ls, download*, exception_l, maintenance*, warning_l, tips_*, m_dic_group/unit/stage/member_name*, m_filter*, m_sorter*, song_*, suit_name*, card_attribute_name*, global*, menu*, plus every text a numeric `m_dic` id points at. Raw text (TextView markup, HTML entities) | |
| strings.json `dic_ids` | masterdata `m_dic(id, text)` -> dictionary key (690011 -> live_mv_deck_select_l_203 "Customize") | |

## Counts
- Songs: {stats['songs']} = {stats['songs_basic']} Basic + {stats['songs_video']} video-only (category not traced; they sort last by display_order).
- MVs: {stats['mvs']}; downloaded {stats['mvs_downloaded']}. Not downloaded: {', '.join(not_dl) or 'none'}.
- duration_ms known for {stats['duration_known']} songs.
- Members: {stats['members']}; suits {stats['suits']} (model local {stats['suits_model_local']}, fetchable {stats['suits_model_fetchable']}).
- strings.json: {stats['strings_en']} EN entries + {stats['dic_ids']} dic ids, {stats['strings_bytes'] / 1e6:.2f} MB.

## Missing / gaps
- Excluded: {stats['excluded']} (test live; all its difficulties are unlock_pattern 3, so GetBasic never lists it).
- Jackets written (pack cached): {', '.join(map(str, jk))}. Need the CDN ({len(stats['jackets_missing_live_ids'])}): {', '.join(map(str, stats['jackets_missing_live_ids']))}.
- Thumbnails written: {', '.join(thumbs_written) or 'none'}. Not local (all in the asset `texture` table, fetchable), unique ids: {stats['images_missing']}.
- Not in master data: chorus start/end ms, song duration (wav length used), Japanese names (no JA dictionary locally, so no `name_ja`).
- No MV live uses `m_live_override_member_mapping`, so `override` never appears in a lineup.
- Non-playable 210-212 reuse the playable m_member ids; their names come from `m_member.name` (`m_dic_member_name_211` is Lanzhu). 991-995 (group 4) have no names or thumbnails. Group 4's dictionary name is "Joint".
- `m_suit_view` (view-status model variants) not exported. Which thumbnail column the member picker uses was not traced; both keys are given.
"""
open(f"{OUT}/REPORT.md", "w", encoding="utf-8").write(report)
