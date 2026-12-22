"""Export the PopupLiveDetail (song-select Info button) data for every live in songs.json.

Output: <root>/ui/data/live_detail.json, plus item/accessory thumbnails under ui/data/thumbs/{content,accessory}/
Images come only from packs already in data/packs (no network); the ones not cached are listed in
live_detail.json "missing_images". Every rule is traced in library/ui_probe/live_detail_data.md (RVAs inline).

Run (stdlib only; mvlib is imported for the DB handles, the asset index and decrypt):
  MSYS_NO_PATHCONV=1 docker run --rm -v (__import__("os").environ["SIFAS_DEV"] + r"/vendor/sifas-mv-poc:/w") python:3.12-slim python -I /w/scripts/livedetail.py
"""
import html, json, os, re, sys, time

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
missing_images = {}   # kind -> {ident: asset_path}
images = {}           # data-relative path -> asset_path (written this run)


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
        missing_images.setdefault(kind, {})[str(ident)] = {"asset_path": asset_path, "pack": None}; return None
    t, pack, head, size, k1, k2 = assets[asset_path]
    if pack not in CACHED:   # pack not downloaded: listed for the caller to fetch (no network here)
        missing_images.setdefault(kind, {})[str(ident)] = {"asset_path": asset_path, "pack": pack}; return None
    with open(os.path.join(mvlib.PACK_DIR, pack), "rb") as f:
        f.seek(head); buf = f.read(size)
    img = mvlib.decrypt(buf, k1, k2)
    ext = ".jpg" if img[:2] == b"\xff\xd8" else ".png" if img[:4] == b"\x89PNG" else ".bin"
    rel = rel_noext + ext
    os.makedirs(os.path.dirname(f"{OUT}/{rel}"), exist_ok=True)
    open(f"{OUT}/{rel}", "wb").write(img)
    images[rel] = asset_path
    return rel


def fmt(text, v):
    """.NET String.Format(text, v) for the placeholders these keys use: {0} and {0:#,0} (thousands commas)."""
    def rep(mo):
        spec = mo.group(1)
        if spec is None:
            return str(v)
        if spec == "#,0":
            return f"{int(v):,}"
        raise ValueError(f"unhandled format {mo.group(0)!r} in {text!r}")
    return re.sub(r"\{0(?::([^}]*))?\}", rep, text)


def dic(table, ident):
    """DicMaster/DicIntMaster/DicStrMaster/DicLongMaster.Get(id).Text -> EN text (m_dic*.text is a 'k.' key)."""
    r = m.execute(f"select text from {table} where id=?", (ident,)).fetchone()
    return en(r[0]) if r else None


def q(sql, *a):
    return m.execute(sql, a).fetchall()


# ---- popup-level strings --------------------------------------------------------------------------------
POPUP = {
    "title": dic("m_dic", 74),                    # LiveMusicSelectDM.GetPopupLiveDetailTitle 0x20AD2B4
    "tab_song_info": dic("m_dic", 311019),        # PopupLiveDetail tab 1
    "tab_reward_info": dic("m_dic", 311020),      # PopupLiveDetail tab 2
    "suit_bonus_category": dic("m_dic", 4000002), # LiveGameStageDetailVO ctor 0x2853E30
    "can_change_difficulty": False,               # PopupLiveDetailDM.GetCanChangeDifficulty 0x2334500 (chapter 20-43 only)
}
GAME_OVER_TEXT = dic("m_dic", 388)               # 0x184, shown only when lose_at_death
LP_TEXT = dic("m_dic_str", 57)                   # "Cost: {0} LP"
POWER_TEXT = dic("m_dic_int", 82)                # "Suggested Show Power: {0:#,0}"
STAMINA_TEXT = dic("m_dic_int", 143)             # "Suggested Stamina: {0:#,0}"
COMMA_TEXT = dic("m_dic_long", 1)                # "{0:#,0}"  DynamicTextDM.GetCommaSeparated 0x20E76E4
AMOUNT_TEXT = dic("m_dic_str", 58)               # "×{0}"     TextDM.GetMultiply
SUIT_UNTIL_TEXT = dic("m_dic_str", 90)           # "Until {0}"

# LiveDM.GetDifficultyMissionText 0x235894C: mission target_type -> (table, id, value source)
MISSION_TEXT = {2: ("m_dic_int", 34, "target"), 3: ("m_dic_int", 35, "target"),
                4: ("m_dic_int", 128, "s"), 5: ("m_dic_int", 129, "a"), 6: ("m_dic_int", 130, "b"),
                7: ("m_dic_int", 131, "c"), 8: ("m_dic_int", 194, "target"), 9: ("m_dic", 170042, None),
                10: ("m_dic_int", 195, "target"), 11: ("m_dic_int", 196, "target"), 12: ("m_dic_int", 197, "target"),
                13: ("m_dic_int", 198, "target"), 14: ("m_dic_int", 199, "pct"), 15: ("m_dic_int", 200, "target")}


def mission_text(ttype, target, diff):
    table, ident, src = MISSION_TEXT.get(ttype, ("m_dic_int", 33, "target"))
    t = dic(table, ident)
    if src is None:
        return t
    v = {"target": target, "pct": int(target / 100), "s": diff["evaluation_s_score"], "a": diff["evaluation_a_score"],
         "b": diff["evaluation_b_score"], "c": diff["evaluation_c_score"]}[src]
    return fmt(t, v)


# ContentDM.GetItemVO 0x2202D34 (jump table 0x56F23B8): content type -> thumbnail source
UI_TEXTURE = {1: 3, 4: 9, 10: 10}   # SnsCoin, CardExp, GameMoney -> UiTextureMaster.Get(n).AssetPath
ITEM_TABLE = {12: "m_training_material", 13: "m_grade_upper", 21: "m_exchange_event_point",
              24: "m_accessory_level_up_item"}   # IItemMaster.ThumbnailAssetPath (slot 1) -> ItemVO+0x18


def content(ctype, cid, amount, show_amount):
    """ContentDM.BuildIContentVO(type, id, amount) 0x2202524 -> what ItemThumbnail shows."""
    if ctype == 23:   # BuildAccessoryThumbnailVO 0x2202AEC -> AccessoryThumbnailVO ctor 0x2A2CEA8
        r = m.execute("select thumbnail_asset_path, rarity_type, attribute from m_accessory where id=?", (cid,)).fetchone()
        path = r[0]
        out = {"vo": "AccessoryThumbnailVO", "content_type": ctype, "content_id": cid, "amount": amount,
               "thumbnail_asset_path": path, "thumbnail": image(path, f"thumbs/accessory/{cid}", "accessory", cid),
               "accessory_rarity_type": r[1], "accessory_attribute": r[2]}
    else:
        if ctype in UI_TEXTURE:
            path = m.execute("select asset_path from m_ui_texture where id=?", (UI_TEXTURE[ctype],)).fetchone()[0]
        elif ctype in ITEM_TABLE:
            path = m.execute(f"select thumbnail_asset_path from {ITEM_TABLE[ctype]} where id=?", (cid,)).fetchone()[0]
        else:
            raise ValueError(f"content type {ctype} not mapped (UNTRACED)")
        out = {"vo": "ContentItemThumbnailVO", "content_type": ctype, "content_id": cid, "amount": amount,
               "thumbnail_asset_path": path, "thumbnail": image(path, f"thumbs/content/{ctype}_{cid}", "item", f"{ctype}_{cid}")}
    out["show_amount"] = show_amount
    out["amount_text"] = fmt(AMOUNT_TEXT, f"{amount:,}") if show_amount else None
    return out


def element_index(attr):
    """GetElementIndex 0x28D9368."""
    if 1 <= attr <= 6:
        return attr - 1
    if attr == 9:
        return 6
    raise ValueError(f"attribute {attr} throws in GetElementIndex")


def color_index(t):
    """GetDifficultyColor 0x23C29BC -> difficultyColors[i] (colours live in the prefab)."""
    return {10: 0, 20: 1, 35: 3, 37: 4, 40: 5}.get(t, 2 if t < 31 else None)


COLS = [c[1] for c in m.execute("pragma table_info(m_live_difficulty)")]


def difficulties(live_id):
    """Rows the song-select cells expose per type (lowest live_difficulty_id per type)."""
    rows = [dict(zip(COLS, r)) for r in q("select * from m_live_difficulty where live_id=? order by live_difficulty_id", live_id)]
    out = {}
    for r in rows:
        t, up = r["live_difficulty_type"], r["unlock_pattern"]
        ok = (t < 35 and up not in (3, 5, 6, 7, 8, 9, 10)) or (t in (35, 37) and up in (7, 1, 4))
        if ok and t not in out:
            out[t] = r
    return out


NOW = int(time.time())
SUIT_BONUS = []   # informational: every m_suit_bonus period and whether it is live at NOW
for sb_id, btype, start, end in q("select id, bonus_type, start_at, end_at from m_suit_bonus order by id"):
    SUIT_BONUS.append({"id": sb_id, "bonus_type": btype, "start_at": start, "end_at": end,
                       "active_now": start <= NOW < end,
                       "live_ids": [r[0] for r in q("select live_master_id from m_suit_bonus_live where suit_bonus_master_id=? order by live_master_id", sb_id)],
                       "suit_ids": [r[0] for r in q("select s.id from m_suit_bonus_suit b join m_suit s on s.id=b.suit_master_id where b.suit_bonus_master_id=? order by s.display_order, s.member_m_id", sb_id)]})


def suit_bonus(live_id):
    """LiveGameStageDetailVO ctor: first m_suit_bonus with start_at <= now < end_at that lists this live."""
    for sb in SUIT_BONUS:
        if sb["active_now"] and live_id in sb["live_ids"]:
            effect = en(m.execute("select description from m_suit_bonus_type_setting where bonus_type=?", (sb["bonus_type"],)).fetchone()[0])
            suits = []
            for sid in sb["suit_ids"]:
                path = m.execute("select thumbnail_image_asset_path from m_suit where id=?", (sid,)).fetchone()[0]
                suits.append({"suit_id": sid, "thumbnail_asset_path": path, "thumbnail": image(path, f"thumbs/suit/{sid}", "suit_thumb", sid), "show_amount": False})
            return {"category_text": POPUP["suit_bonus_category"], "effect_text": effect,
                    "end_text_raw_end_at_minus_1": sb["end_at"] - 1,   # TimeDM.ToLocalDateTimeText(end_at-1, 1): format UNTRACED
                    "end_text_template": SUIT_UNTIL_TEXT, "suits": suits}
    return None


def detail(live, diff):
    did = diff["live_difficulty_id"]
    t = diff["live_difficulty_type"]
    label_key = m.execute("select text from m_live_difficulty_type_setting where live_difficulty_type=?", (t,)).fetchone()[0]
    missions = [None, None, None]
    for pos, ttype, tval, ctype, cid, amt in q("select position, target_type, target_value, content_type, content_id, content_amount "
                                               "from m_live_difficulty_mission where live_difficulty_master_id=? order by position", did):
        missions[pos - 1] = {"position": pos, "target_type": ttype, "target_value": tval,
                             "text": mission_text(ttype, tval, diff), "cleared": False,
                             "reward": content(ctype, cid, amt, True)}
    # LiveCampaignDM.GetDropContentVOs 0x23484E4 (no campaign offline): group -> drop groups -> distinct (type,id)
    groups = [r[0] for r in q("select drop_content_group_id from m_live_drop_group where group_id=?", diff["drop_content_group_id"])]
    drops = {}
    if groups:
        for _id, ctype, cid in q(f"select id, content_type, content_id from m_live_drop_content where drop_content_group_id in "
                                 f"({','.join('?' * len(groups))}) order by id", *groups):
            drops.setdefault((ctype, cid), _id)
    drop_vos = [content(ct, ci, 0, False) for ct, ci in sorted(drops)]   # b__13_4 passes amount 0; VO sorts type, id
    music = [{"title": en(n), "detail": en(ds)} for n, ds in
             q("select name, description from m_live_difficulty_gimmick where live_difficulty_master_id=? order by id", did)]
    seen, appeal_time = set(), []
    for skill, n, ds in q("select skill_master_id, name, description from m_live_difficulty_note_gimmick where live_difficulty_id=? order by note_id", did):
        if skill not in seen:   # GroupBy skill_master_id (b__68_4) -> First (b__68_5)
            seen.add(skill); appeal_time.append({"title": en(n), "detail": en(ds)})
    appeal_chance = [{"title": en(n), "detail": en(ds)} for n, ds in
                     q("select name, description from m_live_note_wave_gimmick_group where live_difficulty_id=? order by wave_id", did)]
    lose = bool(diff["lose_at_death"])
    sb = suit_bonus(live["live_id"])
    return {
        "live_difficulty_id": did,
        "music_name": en(live["name"]),
        "music_information": en(live["copyright"]),
        "element_attribute": diff["default_attribute"],
        "element_index": element_index(diff["default_attribute"]),
        "difficulty_type": t,
        "difficulty_label": en(label_key),
        "difficulty_color_index": color_index(t),
        "recommended_score_text": fmt(POWER_TEXT, diff["recommended_score"]),
        "recommended_stamina_text": fmt(STAMINA_TEXT, diff["recommended_stamina"]),
        "consumed_lp_text": fmt(LP_TEXT, diff["consumed_lp"]),
        "target_score_text": fmt(COMMA_TEXT, diff["evaluation_s_score"]),
        "display_live_member_num": m.execute("select count(*) from m_live_member_mapping where mapping_id=?", (live["live_member_mapping_id"],)).fetchone()[0],
        "game_over": {"is_game_over_condition": lose, "text": GAME_OVER_TEXT if lose else None},
        "missions": missions,
        "drops": drop_vos,
        "music_gimmicks": music,
        "appeal_time_gimmicks": appeal_time,
        "appeal_chance_gimmicks": appeal_chance,
        "note_gimmick_icons": [],   # LiveGameStageDetailVO always sets new Texture2DPathVO[0]
        "suit_bonus": sb,
        "containers": {"game_over": lose, "drop": bool(drop_vos), "music_gimmick": bool(music),
                       "appeal_time_gimmick": bool(appeal_time), "appeal_chance_gimmick": bool(appeal_chance),
                       "note_gimmick": False, "suit_bonus": bool(sb and sb["suits"])},
    }


songs = json.load(open(f"{OUT}/songs.json", encoding="utf-8"))["songs"]
LCOLS = [c[1] for c in m.execute("pragma table_info(m_live)")]
lives = {}
for s in songs:
    live = dict(zip(LCOLS, m.execute("select * from m_live where live_id=?", (s["live_id"],)).fetchone()))
    lives[str(s["live_id"])] = {"live_id": s["live_id"],
                                "difficulties": {str(t): detail(live, r) for t, r in sorted(difficulties(s["live_id"]).items())}}

doc = {
    "source": "PopupLiveDetail via LiveMusicDetailVO 0x2855778 + LiveGameStageDetailVO 0x2853E30; traces in library/ui_probe/live_detail_data.md",
    "generated_at": NOW,
    "default_difficulty_type": 10,   # LiveMusicSelectScene.OnEnter d__12: no last-played id offline -> Basic -> 10
    "difficulty_color_index_by_type": {"10": 0, "20": 1, "30": 2, "35": 3, "37": 4, "40": 5},
    "popup": POPUP,
    "suit_bonus_periods": SUIT_BONUS,
    "lives": lives,
    "images": dict(sorted(images.items())),
    "missing_images": {k: dict(sorted(v.items())) for k, v in sorted(missing_images.items())},
}
with open(f"{OUT}/live_detail.json", "w", encoding="utf-8") as f:
    json.dump(doc, f, ensure_ascii=False, indent=1)
n = sum(len(v["difficulties"]) for v in lives.values())
print(f"live_detail.json: {len(lives)} lives, {n} difficulties, {len(images)} images written, "
      f"missing {sum(len(v) for v in missing_images.values())}")
