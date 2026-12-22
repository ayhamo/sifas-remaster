"""Builds the download index the player ships with (no SQLite at runtime): downloader/index/sifas_dl_index.json.

Reads data/db/asset_a_en.db and data/db/masterdata.db read-only. Holds what scripts/mvlib.py fetch(), fetch_movie(),
audio(), fetch_suit_views() and scripts/suitindex.py read from the databases, for every MV the game has:
  tables      asset table names (index = "t" below)
  packs       [pack_name, file_size, metapack_name or "", metapack_offset]           (m_asset_package_mapping, last row wins like mvlib.index())
  assets      one node per asset path reachable from any MV / suit root:
              [path, table (-1 = in no asset table = "missing"), pack, head, size, key1, key2, [dep node ids]]
              (first asset table in sqlite_master order wins for duplicate paths, like mvlib.index() setdefault)
  lives       live_id -> {bgm, chorus, map, mvs: [[position, live_stage_master_id, live_3d_asset_master_id]], movie: [movie pack, background node] | null}
  a3d         m_live_3d_asset id -> [timeline, live_stage_master_id, stage_effect, prop_skeleton, shader_variant] (node ids, -1 = null/empty)
  stages      m_live_stage id -> stage_model node
  maps        m_live_member_mapping mapping_id -> [[card_position, member_master_id, suit_master_id or 0, position]]
  member_init m_member_init member_m_id -> suit_m_id
  suits       m_suit id -> [member_m_id, model node]
  suit_views  m_suit_view rows [suit_master_id, view_status, model node]
  sounds      m_asset_sound sheet -> [acb pack, awb pack] (bgm_path + chorus_bgm_path of every live)

Run (docker, read-only DB mount):
  MSYS_NO_PATHCONV=1 docker run --rm -v (__import__("os").environ["SIFAS_DEV"] + r"/vendor/sifas-mv-poc:/w:ro") \
     -v (__import__("os").environ["SIFAS_DEV"] + r"/vendor/sifas-mv-poc/downloader:/w/downloader") python:3.12-slim python -I /w/downloader/tools/make_index.py
"""
import gzip, json, os, sqlite3, sys

W = os.environ.get("POC_ROOT", "/w")
OUT = os.environ.get("INDEX_OUT", f"{W}/downloader/index")
CDN = os.environ["SIFAS_CDN"]  # the community CDN base URL, ending in /static/
a = sqlite3.connect(f"file:{W}/data/db/asset_a_en.db?mode=ro", uri=True)
m = sqlite3.connect(f"file:{W}/data/db/masterdata.db?mode=ro", uri=True)

# --- mvlib.index(), same iteration order ---
assets, deps, tables = {}, {}, []
for (t,) in a.execute("select name from sqlite_master where type='table'").fetchall():
    cols = [r[1] for r in a.execute(f'pragma table_info("{t}")')]
    if cols[:6] == ["asset_path", "pack_name", "head", "size", "key1", "key2"]:
        for p, pack, head, size, k1, k2 in a.execute(f'select * from "{t}"'):
            assets.setdefault(p, (t, pack, head, size, k1 & 0xFFFFFFFF, k2 & 0xFFFFFFFF))
    elif cols == ["asset_path", "dependency"]:
        for p, d in a.execute(f'select * from "{t}"'):
            deps.setdefault(p, set()).add(d)
packs_all = {pack: (size, meta, off) for pack, size, meta, off in a.execute(
    "select pack_name, file_size, metapack_name, metapack_offset from m_asset_package_mapping")}

# --- masterdata rows ---
lives = {}
for live_id, bgm, chorus, mapping in m.execute("select live_id, bgm_path, chorus_bgm_path, live_member_mapping_id from m_live"):
    lives[live_id] = {"bgm": bgm, "chorus": chorus, "map": mapping, "mvs": [], "movie": None}
for live_id, pos, stage, a3d in m.execute("select live_id, position, live_stage_master_id, live_3d_asset_master_id from m_live_mv order by live_id, position"):
    lives[live_id]["mvs"].append([pos, stage, a3d])
a3d_rows = m.execute("select id, timeline, live_stage_master_id, stage_effect_asset_path, live_prop_skeleton_asset_path, "
                     "shader_variant_asset_path from m_live_3d_asset").fetchall()
stage_rows = m.execute("select id, stage_model_asset_path from m_live_stage").fetchall()
map_rows = m.execute("select mapping_id, card_position, member_master_id, suit_master_id, position from m_live_member_mapping "
                     "order by mapping_id, card_position").fetchall()
member_init = {mem: suit for mem, suit in m.execute("select member_m_id, suit_m_id from m_member_init")}
suit_rows = m.execute("select id, member_m_id, model_asset_path from m_suit").fetchall()
view_rows = m.execute("select suit_master_id, view_status, model_asset_path from m_suit_view").fetchall()
movie_rows = m.execute("select live_id, movie_asset_path, stage_background_asset_path from m_live_movie where codec='h264'").fetchall()

# --- dependency closure of every root the player can ask for ---
roots = set()
for _, tl, _, se, prop, sv in a3d_rows:
    roots.update(x for x in (tl, se, prop, sv) if x)
roots.update(p for _, p in stage_rows if p)
roots.update(p for _, _, p in suit_rows if p)
roots.update(p for _, _, p in view_rows if p)
roots.update(bg for _, _, bg in movie_rows if bg)
seen, stack = set(), list(roots)
while stack:
    p = stack.pop()
    if p not in seen:
        seen.add(p); stack.extend(deps.get(p, ()))

paths = sorted(seen)
nid = {p: i for i, p in enumerate(paths)}
pack_ids, pack_list = {}, []


def pack_id(pk):
    if pk not in pack_ids:
        size, meta, off = packs_all[pk]
        pack_ids[pk] = len(pack_list); pack_list.append([pk, size, meta or "", off])
    return pack_ids[pk]


table_ids = {}
nodes = []
for p in paths:
    if p in assets:
        t, pk, head, size, k1, k2 = assets[p]
        if t not in table_ids:
            table_ids[t] = len(tables); tables.append(t)
        nodes.append([p, table_ids[t], pack_id(pk), head, size, k1, k2, sorted(nid[d] for d in deps.get(p, ()))])
    else:
        nodes.append([p, -1, -1, 0, 0, 0, 0, sorted(nid[d] for d in deps.get(p, ()))])


def n(p):
    return nid[p] if p else -1


for live_id, movie_path, bg in movie_rows:
    pk = a.execute("select pack_name from m_movie where pavement=?", (movie_path,)).fetchone()[0]
    lives[live_id]["movie"] = [pack_id(pk), n(bg)]

maps = {}
for mapping, cp, mem, suit, pos in map_rows:
    maps.setdefault(str(mapping), []).append([cp, mem, suit or 0, pos])

sounds = {}
for lv in lives.values():
    for sheet in (lv["bgm"], lv["chorus"]):
        if sheet and sheet not in sounds:
            r = a.execute("select acb_pack_name, awb_pack_name from m_asset_sound where sheet_name=?", (sheet,)).fetchone()
            if r:
                sounds[sheet] = [pack_id(r[0]) if r[0] else -1, pack_id(r[1]) if r[1] else -1]

index = {
    "v": 1, "cdn": CDN, "key3": 12345, "tables": tables, "packs": pack_list, "assets": nodes,
    "lives": {str(k): v for k, v in sorted(lives.items())},
    "a3d": {str(i): [n(tl), st, n(se), n(prop), n(sv)] for i, tl, st, se, prop, sv in a3d_rows},
    "stages": {str(i): n(p) for i, p in stage_rows},
    "maps": maps,
    "member_init": {str(k): v for k, v in member_init.items()},
    "suits": {str(i): [mem, n(p)] for i, mem, p in suit_rows},
    "suit_views": [[s, v, n(p)] for s, v, p in view_rows],
    "sounds": sounds,
}
os.makedirs(OUT, exist_ok=True)
raw = json.dumps(index, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
open(f"{OUT}/sifas_dl_index.json", "wb").write(raw)
gz = gzip.compress(raw, 9, mtime=0)   # size report only: the plain JSON is shipped (no GZipStream needed in the player)
print(f"index: {len(nodes)} asset nodes ({sum(1 for x in nodes if x[1] < 0)} missing), {len(pack_list)} packs, "
      f"{len(lives)} lives, {len(a3d_rows)} 3D assets, {len(suit_rows)} suits, {len(sounds)} sound sheets; "
      f"json {len(raw)/1e6:.2f} MB, gzip {len(gz)/1e6:.2f} MB")
