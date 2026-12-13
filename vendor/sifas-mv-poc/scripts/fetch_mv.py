"""Resolve, download and decrypt every asset one SIFAS 3D MV needs.

Usage: python -I fetch_mv.py <live_id> <live_3d_asset_id> <out_dir> [suit_id ...]
Extra suit ids (m_suit.id) add those outfits' models (and their face/expression dependencies) for custom lineups;
they are listed in manifest.json "suits". Re-running adds to an existing out_dir; files already there are kept.
Reads /data/db/{asset_a_en,masterdata}.db, caches raw pack bytes in /data/packs,
writes decrypted Unity bundles to <out_dir>/<table>/<safe_name>.unity3d plus manifest.json.
"""
import json, os, sqlite3, sys, urllib.request

CDN = os.environ["SIFAS_CDN"]  # the community CDN base URL, ending in /static/
ASSET_DB = "/data/db/asset_a_en.db"
MASTER_DB = "/data/db/masterdata.db"
PACK_DIR = "/data/packs"
KEY3 = 12345

live_id, asset3d_id, out_dir = int(sys.argv[1]), int(sys.argv[2]), sys.argv[3]
extra_suits = [int(x) for x in sys.argv[4:]]
a = sqlite3.connect(f"file:{ASSET_DB}?mode=ro", uri=True)
m = sqlite3.connect(f"file:{MASTER_DB}?mode=ro", uri=True)

# --- index every asset table (those with pack_name/head/size/key1/key2) ---
tables = [r[0] for r in a.execute("select name from sqlite_master where type='table'")]
assets, deps = {}, {}
for t in tables:
    cols = [r[1] for r in a.execute(f'pragma table_info("{t}")')]
    if cols[:6] == ["asset_path", "pack_name", "head", "size", "key1", "key2"]:
        for p, pack, head, size, k1, k2 in a.execute(f'select * from "{t}"'):
            assets.setdefault(p, (t, pack, head, size, k1 & 0xFFFFFFFF, k2 & 0xFFFFFFFF))
    elif cols == ["asset_path", "dependency"]:
        for p, d in a.execute(f'select * from "{t}"'):
            deps.setdefault(p, set()).add(d)
pack_map = {}
for pack, size, meta, off in a.execute(
        "select pack_name, file_size, metapack_name, metapack_offset from m_asset_package_mapping"):
    pack_map[pack] = (size, meta, off)

# --- roots for this MV ---
row = m.execute("select timeline, live_stage_master_id, stage_effect_asset_path, "
                "live_prop_skeleton_asset_path, shader_variant_asset_path from m_live_3d_asset where id=?",
                (asset3d_id,)).fetchone()
timeline, stage_id, stage_effect, prop, shader_variant = row
stage_model = m.execute("select stage_model_asset_path from m_live_stage where id=?", (stage_id,)).fetchone()[0]
mapping_id, bgm = m.execute("select live_member_mapping_id, bgm_path from m_live where live_id=?", (live_id,)).fetchone()
members = m.execute("""select mm.position, mm.member_master_id, s.model_asset_path
    from m_live_member_mapping mm join m_suit s on s.id = mm.suit_master_id
    where mm.mapping_id=? order by mm.position""", (mapping_id,)).fetchall()
roots = {"timeline": timeline, "stage_model": stage_model, "stage_effect": stage_effect,
         "prop_skeleton": prop, "shader_variant": shader_variant}
for pos, mem, model in members:
    roots[f"member_pos{pos}_m{mem}"] = model
# every suit this MV dir carries: the original lineup's plus the requested extra ones (kept across runs)
old_man = os.path.join(out_dir, "manifest.json")
suit_ids = set(extra_suits) | {s for (s,) in m.execute(
    "select suit_master_id from m_live_member_mapping where mapping_id=?", (mapping_id,))}
if os.path.exists(old_man):
    suit_ids |= {x["suit_id"] for x in json.load(open(old_man)).get("suits", [])}
suits = []
for sid in sorted(suit_ids):
    r = m.execute("select member_m_id, model_asset_path from m_suit where id=?", (sid,)).fetchone()
    if not r:
        print("unknown suit", sid); continue
    suits.append((sid, r[0], r[1]))
    roots[f"suit_{sid}"] = r[1]
roots = {k: v for k, v in roots.items() if v}

# --- dependency closure ---
seen, stack = set(), list(roots.values())
while stack:
    p = stack.pop()
    if p in seen:
        continue
    seen.add(p)
    stack.extend(deps.get(p, ()))
missing = sorted(p for p in seen if p not in assets)

# --- download (whole pack, or a byte range out of its metapack) ---
def get_pack(pack):
    path = os.path.join(PACK_DIR, pack)
    if os.path.exists(path):
        return open(path, "rb").read()
    size, meta, off = pack_map[pack]
    if meta:
        req = urllib.request.Request(CDN + meta, headers={"Range": f"bytes={off}-{off + size - 1}"})
    else:
        req = urllib.request.Request(CDN + pack)
    req.add_header("User-Agent", "sifas-mv-poc")
    data = urllib.request.urlopen(req, timeout=120).read()
    if len(data) != size:
        raise RuntimeError(f"{pack}: got {len(data)} bytes, expected {size}")
    open(path, "wb").write(data)
    return data

def decrypt(buf, k1, k2, k3=KEY3):
    out = bytearray(buf)
    M = 0xFFFFFFFF
    for i in range(len(out)):
        out[i] ^= ((k1 >> 24) ^ (k2 >> 24) ^ (k3 >> 24)) & 0xFF
        k1 = (k1 * 0x343FD + 0x269EC3) & M
        k2 = (k2 * 0x343FD + 0x269EC3) & M
        k3 = (k3 * 0x343FD + 0x269EC3) & M
    return bytes(out)

os.makedirs(PACK_DIR, exist_ok=True)
manifest, total = [], 0
for p in sorted(seen - set(missing)):
    t, pack, head, size, k1, k2 = assets[p]
    raw = get_pack(pack)[head:head + size]
    dec = decrypt(raw, k1, k2)
    safe = p.encode("utf-8").hex()
    os.makedirs(os.path.join(out_dir, t), exist_ok=True)
    fn = os.path.join(out_dir, t, safe + ".unity3d")
    if not (os.path.exists(fn) and os.path.getsize(fn) == len(dec)):
        open(fn, "wb").write(dec)
    total += size
    manifest.append({"asset_path": p, "asset_path_hex": safe, "table": t, "pack": pack, "size": size,
                     "file": os.path.relpath(fn, out_dir), "magic": dec[:8].decode("latin1")})
    print(f"{t:22s} {size:>10,d}  {dec[:7]!r}")

roles = {v: k for k, v in roots.items()}
json.dump({"live_id": live_id, "live_3d_asset_id": asset3d_id, "bgm_path": bgm,
           "roots": {k: v.encode().hex() for k, v in roots.items()}, "missing": missing,
           "roles": [{"role": k, "asset_path_hex": v.encode().hex()} for k, v in roots.items()],
           "members": [{"position": pos, "member_id": mem, "asset_path_hex": model.encode().hex()}
                       for pos, mem, model in members],
           "suits": [{"suit_id": sid, "member_id": mem, "asset_path_hex": model.encode().hex()} for sid, mem, model in suits],
           "assets": manifest}, open(os.path.join(out_dir, "manifest.json"), "w"), indent=1)
print(f"\n{len(manifest)} assets, {total/1e6:.1f} MB decrypted, {len(missing)} missing from asset DB")
print("members:", [(pos, mem) for pos, mem, _ in members])
