"""Download the BGM (CRI ACB + AWB) for one SIFAS live and write them unmodified.

Usage (step 1, fetch):
  MSYS_NO_PATHCONV=1 docker run --rm -v (__import__("os").environ["SIFAS_DEV"] + r"/vendor/sifas-mv-poc:/w") python:3.12-slim \
      python -I /w/scripts/fetch_audio.py 10011 /w/out/snow_halation_audio

Resolution: m_live.bgm_path (e.g. 'music_0011') -> m_asset_sound(sheet_name) gives acb/awb pack names
-> m_asset_package_mapping gives a byte range in a metapack on the CDN. Sound packs carry no key1/key2
and are NOT LCG-encrypted: the ACB starts with '@UTF', the AWB with 'AFS2'. Raw packs are cached in
data/packs/. Writes <out_dir>/<sheet>.acb, <sheet>.awb and sound.json.

Step 2, decode HCA -> WAV with vgmstream-cli (prebuilt linux release r2168, unpacked inside the
throwaway container). The HCA is encrypted; vgmstream's built-in key table has SIFAS
(see its src/meta/hca_keys.h), so no key file is needed.
Decode the AWB, not the ACB: the ACB only embeds a 92 ms prefetch copy of the intro ("[pre]").
  MSYS_NO_PATHCONV=1 docker run --rm -v (__import__("os").environ["SIFAS_DEV"] + r"/vendor/sifas-mv-poc:/w") python:3.12-slim sh -c '
    apt-get -qq update >/dev/null && apt-get -qq install -y curl unzip >/dev/null &&
    mkdir /v && cd /v && curl -sfL -o v.zip \
      https://github.com/vgmstream/vgmstream/releases/download/r2168/vgmstream-linux.zip &&
    unzip -q v.zip && cd /w/out/snow_halation_audio &&
    /v/vgmstream-cli -i -o bgm.wav music_0011.awb'
"""
import json, os, sqlite3, sys, urllib.request

ROOT = os.environ.get("POC_ROOT", "/w")
CDN = os.environ["SIFAS_CDN"]  # the community CDN base URL, ending in /static/
ASSET_DB = f"{ROOT}/data/db/asset_a_en.db"
MASTER_DB = f"{ROOT}/data/db/masterdata.db"
PACK_DIR = f"{ROOT}/data/packs"

live_id, out_dir = int(sys.argv[1]), sys.argv[2]
a = sqlite3.connect(f"file:{ASSET_DB}?mode=ro", uri=True)
m = sqlite3.connect(f"file:{MASTER_DB}?mode=ro", uri=True)

bgm, chorus = m.execute("select bgm_path, chorus_bgm_path from m_live where live_id=?", (live_id,)).fetchone()
sheet, acb_pack, awb_pack = a.execute(
    "select sheet_name, acb_pack_name, awb_pack_name from m_asset_sound where sheet_name=?", (bgm,)).fetchone()


def get_pack(pack):
    path = os.path.join(PACK_DIR, pack)
    size, meta, off = a.execute("select file_size, metapack_name, metapack_offset from m_asset_package_mapping "
                                "where pack_name=? limit 1", (pack,)).fetchone()
    if os.path.exists(path):
        return open(path, "rb").read(), meta, off, size
    if meta:
        req = urllib.request.Request(CDN + meta, headers={"Range": f"bytes={off}-{off + size - 1}"})
    else:
        req = urllib.request.Request(CDN + pack)
    req.add_header("User-Agent", "sifas-mv-poc")
    data = urllib.request.urlopen(req, timeout=120).read()
    if len(data) != size:
        raise RuntimeError(f"{pack}: got {len(data)} bytes, expected {size}")
    os.makedirs(PACK_DIR, exist_ok=True)
    open(path, "wb").write(data)
    return data, meta, off, size


os.makedirs(out_dir, exist_ok=True)
info = {"live_id": live_id, "bgm_path": bgm, "chorus_bgm_path": chorus, "files": []}
for ext, pack, magic in (("acb", acb_pack, b"@UTF"), ("awb", awb_pack, b"AFS2")):
    data, meta, off, size = get_pack(pack)
    if data[:4] != magic:
        raise RuntimeError(f"{pack}: magic {data[:4]!r}, expected {magic!r} (encrypted?)")
    fn = os.path.join(out_dir, f"{sheet}.{ext}")
    open(fn, "wb").write(data)
    info["files"].append({"file": os.path.basename(fn), "pack": pack, "metapack": meta,
                          "metapack_offset": off, "size": size})
    print(f"{ext}: {pack} ({meta}+{off}) {size:,d} bytes, magic {data[:4]!r}")
json.dump(info, open(os.path.join(out_dir, "sound.json"), "w"), indent=1)
