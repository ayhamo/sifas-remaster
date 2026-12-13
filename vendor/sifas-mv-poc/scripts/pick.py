import sqlite3
m = sqlite3.connect("file:/data/db/masterdata.db?mode=ro", uri=True)
d = sqlite3.connect("file:/data/db/dictionary_en_k.db?mode=ro", uri=True)
print([r for r in d.execute("select name from sqlite_master")])
tbl = d.execute("select name from sqlite_master where type='table'").fetchone()[0]
cols = [r[1] for r in d.execute(f"pragma table_info({tbl})")]; print(cols)
def name(k):
    k = k[2:] if k.startswith("k.") else k
    r = d.execute(f"select {cols[1]} from {tbl} where {cols[0]}=?", (k,)).fetchone()
    return r[0] if r else k
print([r[1] for r in m.execute("pragma table_info(m_live_3d_asset)")])
rows = m.execute("""select l.live_id, l.name, l.member_group, mv.live_3d_asset_master_id, a.timeline, a.live_stage_master_id, a.stage_effect_asset_path, a.live_prop_skeleton_asset_path, a.shader_variant_asset_path
from m_live l join m_live_mv mv on mv.live_id=l.live_id join m_live_3d_asset a on a.id=mv.live_3d_asset_master_id order by l.live_id""").fetchall()
for r in rows[:400]:
    print(r[0], r[2], name(r[1]), "| 3d", r[3], "| tl", r[4], "| stage", r[5], r[6], r[7], r[8])
