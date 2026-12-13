"""MV library: download, convert for PC, list and delete SIFAS MVs, sharing files between MVs.

Layout under <root> (default /w/library):
  raw/lib/<table>/<hex>.unity3d     decrypted phone bundles (kept so conversion can be redone)
  raw/mvs/<live>_<asset3d>/manifest.json
  win/lib/<table>/<hex>.unity3d     PC bundles (retarget.convert)
  win/lib/audio/<bgm_path>.wav      song audio (decoded once per song)
  win/lib/movie/<live>.mp4          video-only MVs (H.264 from the CRI USM, remuxed untouched)
  win/lib/texture/<hex>.jpg|png     plain images ("texture" asset table)
  win/mvs/<live>_<asset3d>/manifest.json   what the player opens (-mv <this dir>); file paths are relative
  win/mvs/<live>_movie/manifest.json       ("../../lib/..."); "bgm_file" points at the wav.
Bundles and audio are shared, so a member model or stage used by many MVs is stored once.

Commands (run with scripts/mvlib_docker.sh: python:3.12-slim + UnityPy==1.10.18, lz4, wannacri, ffmpeg, vgmstream):
  fetch <live_id> [asset3d_id|stage_pos ...] [--suits id,id]   default: every stage of the live
  fetch-all [--skip live,live]                                  every live with a 3D MV, every stage
  fetch-previews                                                song-select chorus previews (m_live.chorus_bgm_path)
  fetch-suit-views                                              m_suit_view outfit models (Rina-chan Board off) -> extras/suit_views
  fetch-movie <live_id> | fetch-movies [--skip live,live]       video-only MVs (m_live_movie)
  delete <live_id>[_<asset3d_id>|_movie]                        remove MV(s), then drop files no MV uses
  gc                                                            drop library files no MV references
  list
"""
import glob, json, os, shutil, sqlite3, subprocess, sys, tempfile, urllib.request

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
W = os.environ.get("POC_ROOT", "/w")
ROOT = os.environ.get("MVLIB_ROOT", f"{W}/library")
CDN = os.environ["SIFAS_CDN"]  # the community CDN base URL, ending in /static/
ASSET_DB, MASTER_DB, PACK_DIR = f"{W}/data/db/asset_a_en.db", f"{W}/data/db/masterdata.db", f"{W}/data/packs"
VGM = os.environ.get("VGMSTREAM", "/v/vgmstream-cli")
KEY3 = 12345

a = sqlite3.connect(f"file:{ASSET_DB}?mode=ro", uri=True)
m = sqlite3.connect(f"file:{MASTER_DB}?mode=ro", uri=True)
_index = None


def index():
    global _index
    if _index is None:
        assets, deps = {}, {}
        for (t,) in a.execute("select name from sqlite_master where type='table'").fetchall():
            cols = [r[1] for r in a.execute(f'pragma table_info("{t}")')]
            if cols[:6] == ["asset_path", "pack_name", "head", "size", "key1", "key2"]:
                for p, pack, head, size, k1, k2 in a.execute(f'select * from "{t}"'):
                    assets.setdefault(p, (t, pack, head, size, k1 & 0xFFFFFFFF, k2 & 0xFFFFFFFF))
            elif cols == ["asset_path", "dependency"]:
                for p, d in a.execute(f'select * from "{t}"'):
                    deps.setdefault(p, set()).add(d)
        packs = {pack: (size, meta, off) for pack, size, meta, off in a.execute(
            "select pack_name, file_size, metapack_name, metapack_offset from m_asset_package_mapping")}
        _index = (assets, deps, packs)
    return _index


def get_pack(pack):
    path = os.path.join(PACK_DIR, pack)
    if os.path.exists(path):
        return open(path, "rb").read()
    size, meta, off = index()[2][pack]
    req = urllib.request.Request(CDN + (meta or pack), headers={"User-Agent": "sifas-mv-poc"})
    if meta:
        req.add_header("Range", f"bytes={off}-{off + size - 1}")
    data = urllib.request.urlopen(req, timeout=180).read()
    if len(data) != size:
        raise RuntimeError(f"{pack}: got {len(data)} bytes, expected {size}")
    os.makedirs(PACK_DIR, exist_ok=True)
    tmp = path + ".part"; open(tmp, "wb").write(data); os.replace(tmp, path)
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


def stages(live_id):
    """m_live_mv rows of a live, by position: [(position, live_stage_master_id, live_3d_asset_id)]."""
    return m.execute("select position, live_stage_master_id, live_3d_asset_master_id from m_live_mv where live_id=? "
                     "order by position", (live_id,)).fetchall()


def mv_key(live_id, asset3d):
    return f"{live_id}_{asset3d}"


def write_manifest(key, man):
    for side in ("raw", "win"):
        d = f"{ROOT}/{side}/mvs/{key}"
        os.makedirs(d, exist_ok=True)
        json.dump(man, open(os.path.join(d, "manifest.json.part"), "w"), indent=1)
        os.replace(os.path.join(d, "manifest.json.part"), os.path.join(d, "manifest.json"))


def fetch(live_id, asset3d, extra_suits=()):
    import retarget
    assets, deps, _ = index()
    row = m.execute("select timeline, live_stage_master_id, stage_effect_asset_path, live_prop_skeleton_asset_path, "
                    "shader_variant_asset_path from m_live_3d_asset where id=?", (asset3d,)).fetchone()
    timeline, stage_id, stage_effect, prop, shader_variant = row
    stage_model = m.execute("select stage_model_asset_path from m_live_stage where id=?", (stage_id,)).fetchone()[0]
    mapping_id, bgm = m.execute("select live_member_mapping_id, bgm_path from m_live where live_id=?", (live_id,)).fetchone()
    # GetSuitMasterIdByPos (original deck, no user deck): mapping suit_master_id, else m_member_init.suit_m_id.
    # (m_live_override_member_mapping has no rows for MV lives.)
    # Timeline slot MemberN = the row with card_position N (Live3DDM.GetSortedMembers 0x210DCE0 re-indexes the deck's
    # position-ordered list by card_position; LiveCoreMemberManager.Initialize 0x2F6887C fills Member i+1 from entry i).
    # "position" below is that slot; "deck_position" is the deck/UI position (custom deck slot i = deck_position i).
    members = m.execute("""select mm.card_position, mm.member_master_id, s.model_asset_path, s.id, mm.position
        from m_live_member_mapping mm left join m_member_init mi on mi.member_m_id = mm.member_master_id
        join m_suit s on s.id = coalesce(mm.suit_master_id, mi.suit_m_id)
        where mm.mapping_id=? order by mm.card_position""", (mapping_id,)).fetchall()
    roots = {"timeline": timeline, "stage_model": stage_model, "stage_effect": stage_effect,
             "prop_skeleton": prop, "shader_variant": shader_variant}
    for pos, mem, model, *_ in members:
        roots[f"member_pos{pos}_m{mem}"] = model
    key = mv_key(live_id, asset3d)
    suit_ids = set(extra_suits) | {r[3] for r in members}
    old = f"{ROOT}/win/mvs/{key}/manifest.json"
    if os.path.exists(old):
        suit_ids |= {x["suit_id"] for x in json.load(open(old)).get("suits", [])}
    suits = []
    for sid in sorted(suit_ids):
        r = m.execute("select member_m_id, model_asset_path from m_suit where id=?", (sid,)).fetchone()
        if r:
            suits.append((sid, r[0], r[1])); roots[f"suit_{sid}"] = r[1]
    roots = {k: v for k, v in roots.items() if v}
    seen, stack = set(), list(roots.values())
    while stack:
        p = stack.pop()
        if p not in seen:
            seen.add(p); stack.extend(deps.get(p, ()))
    missing = sorted(p for p in seen if p not in assets)
    entries, total, new = [], 0, 0
    for p in sorted(seen - set(missing)):
        t, pack, head, size, k1, k2 = assets[p]
        safe = p.encode("utf-8").hex()
        rel = f"lib/{t}/{safe}.unity3d"
        rf, wf = f"{ROOT}/raw/{rel}", f"{ROOT}/win/{rel}"
        if not os.path.exists(rf):
            dec = decrypt(get_pack(pack)[head:head + size], k1, k2)
            os.makedirs(os.path.dirname(rf), exist_ok=True)
            open(rf + ".part", "wb").write(dec); os.replace(rf + ".part", rf)
        if not os.path.exists(wf):
            retarget.convert(rf, wf); new += 1
        total += size
        entries.append({"asset_path": p, "asset_path_hex": safe, "table": t, "pack": pack, "size": size,
                        "file": "../../" + rel})
    wav = audio(bgm)
    write_manifest(key, {
        "live_id": live_id, "live_3d_asset_id": asset3d, "live_stage_id": stage_id, "bgm_path": bgm,
        "bgm_file": "../../" + wav if wav else None,
        "roots": {k: v.encode().hex() for k, v in roots.items()}, "missing": missing,
        "roles": [{"role": k, "asset_path_hex": v.encode().hex()} for k, v in roots.items()],
        "members": [{"position": pos, "deck_position": dpos, "member_id": mem, "asset_path_hex": model.encode().hex(),
                     "suit_id": sid} for pos, mem, model, sid, dpos in members],
        "suits": [{"suit_id": sid, "member_id": mem, "asset_path_hex": model.encode().hex()} for sid, mem, model in suits],
        "assets": entries})
    print(f"[mvlib] {key}: {len(entries)} bundles ({new} new), {total/1e6:.1f} MB, missing {len(missing)}, audio {'ok' if wav else 'MISSING'}", flush=True)
    return key


def fetch_movie(live_id):
    """Video-only MV (LiveMvMovieScene): m_live_movie row with codec "h264" (Codec.CodecName when H.264 is supported).
    The CRI USM's H.264 stream (not encrypted) is remuxed, untouched, into an MP4 at the USM header frame rate.
    Audio comes from m_live.bgm_path like the game (the movie's own audio tracks are switched off)."""
    row = m.execute("select movie_asset_path, stage_background_asset_path from m_live_movie where live_id=? and codec='h264'",
                    (live_id,)).fetchone()
    if not row:
        print("[mvlib] no h264 movie for", live_id); return None
    movie_path, bg_path = row
    pack = a.execute("select pack_name from m_movie where pavement=?", (movie_path,)).fetchone()[0]
    rel = f"lib/movie/{live_id}.mp4"
    out = f"{ROOT}/win/{rel}"
    if not os.path.exists(out):
        from wannacri.usm import Usm
        tmp = tempfile.mkdtemp()
        usm = os.path.join(tmp, "m.usm"); open(usm, "wb").write(get_pack(pack))
        v = Usm.open(usm).videos[0]
        h = {k: (x.val if hasattr(x, "val") else x) for k, x in v.header_page.dict.items()}
        if h.get("mpeg_codec") != 5:
            raise RuntimeError(f"{live_id}: codec {h.get('mpeg_codec')} is not H.264")
        subprocess.run(["wannacri", "extractusm", usm, "-o", os.path.join(tmp, "x")], check=True,
                       stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        es = glob.glob(os.path.join(tmp, "x", "**", "videos", "*"), recursive=True)[0]
        fps = f"{h['framerate_n']}/{h['framerate_d']}"
        os.makedirs(os.path.dirname(out), exist_ok=True)
        subprocess.run(["ffmpeg", "-hide_banner", "-loglevel", "error", "-y", "-r", fps, "-i", es, "-c", "copy",
                        "-movflags", "+faststart", out + ".part.mp4"], check=True)
        os.replace(out + ".part.mp4", out); shutil.rmtree(tmp)
        print(f"[mvlib] movie {live_id}: {h['width']}x{h['height']} @ {fps}, {h['total_frames']} frames")
    # m_live_movie.stage_background_asset_path is a "texture" table entry: a plain image file after decryption
    t, pk, head, size, k1, k2 = index()[0][bg_path]
    img = decrypt(get_pack(pk)[head:head + size], k1, k2)
    ext = ".jpg" if img[:2] == b"\xff\xd8" else ".png" if img[:4] == b"\x89PNG" else ".bin"
    bg_rel = f"lib/texture/{bg_path.encode().hex()}{ext}"
    for side in ("raw", "win"):
        f = f"{ROOT}/{side}/{bg_rel}"; os.makedirs(os.path.dirname(f), exist_ok=True); open(f, "wb").write(img)
    bgm = m.execute("select bgm_path from m_live where live_id=?", (live_id,)).fetchone()[0]
    wav = audio(bgm)
    key = f"{live_id}_movie"
    write_manifest(key, {"live_id": live_id, "is_movie": True, "bgm_path": bgm, "bgm_file": "../../" + wav if wav else None,
                         "movie_file": "../../" + rel, "background_file": "../../" + bg_rel,
                         "members": [], "suits": [], "roles": [], "assets": []})
    print(f"[mvlib] {key}: movie + background {ext}, audio {'ok' if wav else 'MISSING'}", flush=True)
    return key


def audio(bgm):
    """Decode the song (m_asset_sound sheet -> AWB, HCA) to win/lib/audio/<bgm>.wav. Returns the lib-relative path."""
    rel = f"lib/audio/{bgm}.wav"
    out = f"{ROOT}/win/{rel}"
    if os.path.exists(out):
        return rel
    r = a.execute("select acb_pack_name, awb_pack_name from m_asset_sound where sheet_name=?", (bgm,)).fetchone()
    if not r or not os.path.exists(VGM):
        print("[mvlib] audio unavailable", bgm, "(no sheet)" if not r else "(no vgmstream)"); return None
    awb = get_pack(r[1])
    os.makedirs(os.path.dirname(out), exist_ok=True)
    tmp_awb = out + ".awb"
    open(tmp_awb, "wb").write(awb)
    subprocess.run([VGM, "-i", "-o", out + ".part.wav", tmp_awb], check=True, stdout=subprocess.DEVNULL)
    os.replace(out + ".part.wav", out); os.remove(tmp_awb)
    return rel


def fetch_suit_views():
    """Alternate outfit models from m_suit_view (view_status 2 = Rina-chan Board off; GetMvLiveMember3DAssetVOs b__1
    0x2629608 swaps the suit model for this row's model_asset_path). Downloads + converts each model's dependency closure
    and records it in <side>/extras/suit_views/manifest.json so gc keeps the files; scripts/suitindex.py indexes them
    as "<suit>_v2"."""
    import retarget
    assets, deps, _ = index()
    rows = m.execute("select suit_master_id, view_status, model_asset_path from m_suit_view").fetchall()
    seen, stack = set(), [r[2] for r in rows if r[2]]
    while stack:
        p = stack.pop()
        if p not in seen:
            seen.add(p); stack.extend(deps.get(p, ()))
    entries, new = [], 0
    for p in sorted(seen):
        if p not in assets:
            continue
        t, pack, head, size, k1, k2 = assets[p]
        rel = f"lib/{t}/{p.encode('utf-8').hex()}.unity3d"
        rf, wf = f"{ROOT}/raw/{rel}", f"{ROOT}/win/{rel}"
        if not os.path.exists(rf):
            dec = decrypt(get_pack(pack)[head:head + size], k1, k2)
            os.makedirs(os.path.dirname(rf), exist_ok=True)
            open(rf + ".part", "wb").write(dec); os.replace(rf + ".part", rf)
        if not os.path.exists(wf):
            retarget.convert(rf, wf); new += 1
        entries.append({"asset_path": p, "table": t, "file": "../../" + rel})
    man = {"suit_views": [{"suit_id": s, "view_status": v, "asset_path_hex": p.encode().hex()} for s, v, p in rows],
           "assets": entries}
    for side in ("raw", "win"):
        d = f"{ROOT}/{side}/extras/suit_views"
        os.makedirs(d, exist_ok=True)
        json.dump(man, open(f"{d}/manifest.json.part", "w"), indent=1); os.replace(f"{d}/manifest.json.part", f"{d}/manifest.json")
    print(f"[mvlib] suit views: {len(rows)} rows, {len(entries)} bundles ({new} new)")


def referenced():
    refs = set()
    for side in ("raw", "win"):
        for f in glob.glob(f"{ROOT}/{side}/mvs/*/manifest.json") + glob.glob(f"{ROOT}/{side}/extras/*/manifest.json"):
            man = json.load(open(f))
            files = [e["file"] for e in man["assets"]] + [man.get(k) for k in ("bgm_file", "movie_file", "background_file")]
            for x in files:
                if x:
                    refs.add(os.path.normpath(os.path.join(os.path.dirname(f), x)))
    return refs


def gc():
    refs, removed, freed = referenced(), 0, 0
    for side in ("raw", "win"):
        for f in glob.glob(f"{ROOT}/{side}/lib/**/*", recursive=True):
            if f.endswith("_SABI.wav") or os.path.basename(f).startswith("se_"):   # song-select previews and UI sounds belong to no MV
                continue
            if os.path.isfile(f) and os.path.normpath(f) not in refs:
                freed += os.path.getsize(f); os.remove(f); removed += 1
    print(f"[mvlib] gc: removed {removed} files, {freed/1e6:.1f} MB")


def fetch_previews():
    """Song-select chorus previews: m_live.chorus_bgm_path (music_XXXX_SABI) of every listed song -> win/lib/audio/<path>.wav
    (LiveMusicSelectController.OnAdjustCell 0x2221CE4 plays it; library/ui_probe/preview_back.md 1)."""
    songs = json.load(open(f"{ROOT}/ui/data/songs.json", encoding="utf-8"))
    songs = songs if isinstance(songs, list) else songs.get("songs", [])
    paths = sorted({s["chorus_bgm_path"] for s in songs if s.get("chorus_bgm_path")})
    ok = 0
    for i, p in enumerate(paths):
        try:
            if audio(p): ok += 1
        except Exception as e:
            print("[mvlib] preview failed", p, e)
        if i % 20 == 0: print(f"[mvlib] previews {i + 1}/{len(paths)}", flush=True)
    print(f"[mvlib] previews: {ok}/{len(paths)} available")


def delete(spec):
    keys = [os.path.basename(d) for d in glob.glob(f"{ROOT}/win/mvs/{spec}*")
            if os.path.basename(d) == spec or os.path.basename(d).startswith(spec + "_")]
    for k in keys:
        for side in ("raw", "win"):
            shutil.rmtree(f"{ROOT}/{side}/mvs/{k}", ignore_errors=True)
        print("[mvlib] deleted", k)
    gc()


def main():
    args = sys.argv[1:]
    cmd = args.pop(0) if args else "list"
    skip = set()
    if "--skip" in args:
        i = args.index("--skip"); skip = {int(x) for x in args[i + 1].split(",")}; del args[i:i + 2]
    if cmd == "fetch":
        suits = []
        if "--suits" in args:
            i = args.index("--suits"); suits = [int(x) for x in args[i + 1].split(",")]; del args[i:i + 2]
        live = int(args.pop(0))
        st = stages(live)
        sel = [int(x) for x in args] or [s[2] for s in st]
        for x in sel:
            fetch(live, st[x - 1][2] if x <= len(st) else x, suits)
    elif cmd == "fetch-previews":
        fetch_previews()
    elif cmd == "fetch-suit-views":
        fetch_suit_views()
    elif cmd == "fetch-all":
        lives = [r[0] for r in m.execute("select distinct live_id from m_live_mv order by live_id")]
        todo = [(l, s[2]) for l in lives if l not in skip for s in stages(l)]
        print(f"[mvlib] {len(todo)} MVs from {len([l for l in lives if l not in skip])} lives, skipping {sorted(skip)}", flush=True)
        for i, (l, s) in enumerate(todo):
            if os.path.exists(f"{ROOT}/win/mvs/{mv_key(l, s)}/manifest.json"):
                continue
            try:
                print(f"[mvlib] {i + 1}/{len(todo)}", end=" ", flush=True); fetch(l, s)
            except Exception as e:
                print(f"[mvlib] FAILED {l}_{s}: {e!r}", flush=True)
    elif cmd == "refetch-empty":   # 3D MVs written before the null-suit / card_position fixes
        for p in sorted(glob.glob(f"{ROOT}/win/mvs/*/manifest.json")):
            man = json.load(open(p))
            if not man.get("is_movie") and (not man["members"] or "deck_position" not in man["members"][0]):
                fetch(man["live_id"], man["live_3d_asset_id"])
    elif cmd == "fetch-movie":
        fetch_movie(int(args[0]))
    elif cmd == "fetch-movies":
        for (l,) in m.execute("select distinct live_id from m_live_movie order by live_id").fetchall():
            if l not in skip and not os.path.exists(f"{ROOT}/win/mvs/{l}_movie/manifest.json"):
                try:
                    fetch_movie(l)
                except Exception as e:
                    print(f"[mvlib] FAILED movie {l}: {e!r}", flush=True)
    elif cmd == "delete":
        delete(args[0])
    elif cmd == "gc":
        gc()
    elif cmd == "list":
        for f in sorted(glob.glob(f"{ROOT}/win/mvs/*/manifest.json")):
            man = json.load(open(f))
            print(os.path.basename(os.path.dirname(f)), man["bgm_path"], "movie" if man.get("is_movie") else f"{len(man['assets'])} bundles")


if __name__ == "__main__":
    main()
