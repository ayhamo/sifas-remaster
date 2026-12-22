"""The arcade stage table (common/common.pac.arcade -> stage_common.pac/stage_datas.bin, s_stage_datas, 56-byte rows: u32 id,
u32 file id, title*, phonetic*, u32 kind, ...; layout as lovelivePS4/stage_port/add_stage.py) and the song -> stage mapping.
usage: .venv/Scripts/python.exe -I -X utf8 notes/arcade_stage/gen/stage_table.py
Prints id -> stNNN file and title for every row."""
import struct, sys
sys.path[:0] = [(__import__("os").environ["ARCADE_ROOT"] + r"/ref/love-live-sif-pc/repository/tools"), (__import__("os").environ["SIFAS_DEV"] + r"/tools/arcade/stage_port")]
sys.path.insert(0, (__import__("os").environ["SIFAS_DEV"] + r"/tools/arcade/batch"))
import pac_syms

G = (__import__("os").environ["ARCADE_ROOT"] + r"/Love Live! School idol festival ~after school ACTIVITY~")


def table():
    for tag, name, p in pac_syms.walk(open(G + "/common/common.pac.arcade", "rb").read()):
        if name.endswith("stage_datas.bin"):
            s = pac_syms.syms(p)
            off, size = s["s_stage_datas"]
            cs = lambda o: p[o:p.index(b"\0", o)].decode("utf-8", "replace") if 0 < o < len(p) else ""
            rows = []
            for k in range(size // 56):
                r = p[off + 56 * k: off + 56 * k + 56]
                sid, fid = struct.unpack_from("<II", r)
                t, ph = struct.unpack_from("<QQ", r, 8)
                kind, light = struct.unpack_from("<II", r, 24)
                rows.append(dict(id=sid, file=fid, title=cs(t), kind=kind, light=light, rest=r[32:].hex()))
            return rows
    raise SystemExit("no stage_datas.bin")


def song_table(out=None):
    """the 65 borrowed SIFAS songs (census songs.json "borrowed") -> the arcade's own stage of the song: the live table's stage
    field (engine_tables.txt via the viewer catalog data/catalog.json "stage", the arcade's live data the viewer reads) through
    s_stage_datas (id -> file: 311 -> st111). The census' "inventory stage 0" is the SIFAS-side stage.txt, not the arcade's."""
    import json, os
    here = os.path.dirname(os.path.abspath(__file__))
    borrowed = json.load(open(os.path.join(here, "..", "census", "songs.json"), encoding="utf-8"))["borrowed"]
    cat = json.load(open((__import__("os").environ["ARCADE_ROOT"] + r"/viewer/SIFAC-MVViewer/data/catalog.json"), encoding="utf-8"))
    rows = table()
    files = {r["id"]: "st%03d" % r["file"] for r in rows}
    # stage 0: no stage of its own; the player picks one of the stage table rows of the song's kind (row +0x18: 0 mu's, 1 Aqours,
    # 2 Saint Snow; the viewer's Stage box offers the same set: "another stage of the same group")
    pick = {}
    for r in rows:
        pick.setdefault(r["kind"], []).append(r["id"])
    by_music = {}
    for s in cat["songs"]:
        by_music.setdefault(s["music"], []).append(s)
    lines =["music live stage-id stage-file group title"]
    for m in borrowed:
        for s in sorted(by_music.get(int(m), []), key=lambda s: s["live"]):
            f = files.get(s["stage"]) or "pick:" + ",".join(str(i) for i in pick.get(s["kind"], []))
            lines.append("%s %d %d %s %s %s" % (m, s["live"], s["stage"], f, s["group"], s["title"]))
        if int(m) not in by_music:
            lines.append("%s - - none - (not in the catalog)" % m)
    if out:
        open(out, "w", encoding="utf-8").write("\n".join(lines) + "\n")
    return lines


if __name__ == "__main__":
    if len(sys.argv) > 1 and sys.argv[1] == "songs":   # stage_table.py songs [out file]: the borrowed songs' stages
        print("\n".join(song_table(sys.argv[2] if len(sys.argv) > 2 else None)))
    else:
        for r in table():
            print(r["id"], "st%03d" % r["file"], r["kind"], r["light"], r["title"], r["rest"])
