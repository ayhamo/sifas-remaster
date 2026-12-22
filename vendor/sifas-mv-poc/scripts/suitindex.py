"""Index of member outfits that are already converted locally, for custom MV decks.

Output: library/win/suits.json = {"<suit_id>": {"member_id", "model_hex", "files": [lib-relative bundle files]}}
Only suits whose whole dependency closure exists under library/win/lib are listed. No network.

Run: MSYS_NO_PATHCONV=1 docker run --rm -v (__import__("os").environ["SIFAS_DEV"] + r"/vendor/sifas-mv-poc:/w") python:3.12-slim python -I /w/scripts/suitindex.py
"""
import json, os, sys

sys.dont_write_bytecode = True
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import mvlib

m, ROOT = mvlib.m, mvlib.ROOT
assets, deps, _ = mvlib.index()
out = {}
rows = m.execute("select id, member_m_id, model_asset_path from m_suit").fetchall()
try:
    rows += m.execute("select id, member_non_playable_m_id, model_asset_path from m_suit_non_playable").fetchall()
except Exception:
    pass
# m_suit_view (view_status 2 = Rina-chan Board off): same suit, other model; indexed as "<suit>_v2" (MvPlayer.LoadLocalSuit).
suit_member = {sid: mem for sid, mem, _ in rows}
rows = [(sid, mem, model, "") for sid, mem, model in rows]
rows += [(sid, suit_member.get(sid), model, "_v%d" % v) for sid, v, model in
         m.execute("select suit_master_id, view_status, model_asset_path from m_suit_view").fetchall()]
for sid, mem, model, suffix in rows:
    if not model or mem is None:
        continue
    seen, stack = set(), [model]
    while stack:
        p = stack.pop()
        if p not in seen:
            seen.add(p); stack.extend(deps.get(p, ()))
    files, ok = [], True
    for p in sorted(seen):
        if p not in assets:
            continue
        rel = f"lib/{assets[p][0]}/{p.encode('utf-8').hex()}.unity3d"
        if not os.path.exists(f"{ROOT}/win/{rel}"):
            ok = False; break
        files.append(rel)
    if ok and files:
        out[str(sid) + suffix] = {"member_id": mem, "model_hex": model.encode("utf-8").hex(), "files": files}
json.dump(out, open(f"{ROOT}/win/suits.json", "w"), indent=0)
print(f"suits with local models: {len(out)} of {len(rows)}")
