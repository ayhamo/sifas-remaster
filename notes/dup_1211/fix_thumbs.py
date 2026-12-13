"""Mia / Lanzhu duplicate outfit tile (user 12-11): uidata.py writes thumbs/suit/<id>.png for the playable m_suit row and
again for the m_suit_non_playable row of the same id; the non-playable row (written second) carries the other outfit's
picture (Mia 102111001 -> I'm Still..., Lanzhu 102121001 -> Queendom). This writes the playable row's own picture back.
usage: python -I fix_thumbs.py <game library/ui/data> [--write]   (POC_ROOT=<this repo>/vendor/sifas-mv-poc, read-only DBs and packs)"""
import os, sys, json, hashlib
sys.path.insert(0, os.path.join(os.environ["POC_ROOT"], "scripts"))
import mvlib

data = sys.argv[1]; write = "--write" in sys.argv
idx = mvlib.index()
assets = idx[0] if isinstance(idx, tuple) else idx
j = json.load(open(os.path.join(data, "members.json"), encoding="utf-8"))
fix = {}
for mem in j["members"]:
    if mem.get("source") != "member": continue
    for s in mem.get("suits", []):
        fix.setdefault(s["suit_master_id"], (s.get("thumbnail_asset_path"), s.get("thumbnail")))
clash = {}
for mem in j["members"]:
    if mem.get("source") != "non_playable": continue
    for s in mem.get("suits", []):
        sid = s["suit_master_id"]
        if sid in fix and fix[sid][0] != s.get("thumbnail_asset_path"): clash[sid] = fix[sid]
print("suit ids whose non-playable row overwrote the playable picture:", sorted(clash))
for sid, (ap, rel) in sorted(clash.items()):
    t, pack, head, size, k1, k2 = assets[ap]
    with open(os.path.join(mvlib.PACK_DIR, pack), "rb") as f:
        f.seek(head); img = mvlib.decrypt(f.read(size), k1, k2)
    dst = os.path.join(data, rel)
    old = open(dst, "rb").read()
    print(sid, ap, rel, "pack", pack, "new", hashlib.md5(img).hexdigest(), "old", hashlib.md5(old).hexdigest(), img[:4])
    if write and img[:4] == b"\x89PNG":
        open(dst, "wb").write(img); print("  written")
