"""Export the inline images that TextView labels reference with <img src="Common/InlineImage/Icon/..."/> (Jigbox markup).

m_inline_image (masterdata) maps the src path -> texture asset path; the texture comes from asset_a_en.db and a cached pack.
Only icons (Common/InlineImage/Icon/) whose pack is already in data/packs are written (nothing is downloaded).

Output: <root>/ui/data/inline/<name>.png and <root>/ui/data/inline.json {src: "inline/<name>.png"}
Run:
  MSYS_NO_PATHCONV=1 docker run --rm -v (__import__("os").environ["SIFAS_DEV"] + r"/vendor/sifas-mv-poc:/w") python:3.12-slim python -I /w/scripts/inlineimg.py
"""
import json, os, sqlite3, sys

sys.dont_write_bytecode = True
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import mvlib

OUT = f"{mvlib.ROOT}/ui/data"
assets, _, _ = mvlib.index()
cached = set(os.listdir(mvlib.PACK_DIR)) if os.path.isdir(mvlib.PACK_DIR) else set()
db = sqlite3.connect(f"file:{mvlib.MASTER_DB}?mode=ro", uri=True)
out, skipped = {}, []
os.makedirs(f"{OUT}/inline", exist_ok=True)
for src, path in db.execute("select id, path from m_inline_image where id like 'Common/InlineImage/Icon/%' order by id"):
    a = assets.get(path)
    if a is None or a[1] not in cached:
        skipped.append(src); continue
    t, pack, head, size, k1, k2 = a
    with open(os.path.join(mvlib.PACK_DIR, pack), "rb") as f:
        f.seek(head); img = mvlib.decrypt(f.read(size), k1, k2)
    if img[:4] != b"\x89PNG":
        skipped.append(src); continue
    rel = "inline/" + src.rsplit("/", 1)[-1] + ".png"
    open(f"{OUT}/{rel}", "wb").write(img)
    out[src] = rel
json.dump(out, open(f"{OUT}/inline.json", "w"), indent=1, sort_keys=True)
print(f"inline icons: {len(out)} written, {len(skipped)} skipped (pack not cached or not PNG)")
for k in ("tex_inlineimage_icon_mv_01", "tex_inlineimage_icon_info_02"):
    print(k, any(s.endswith(k) for s in out))
