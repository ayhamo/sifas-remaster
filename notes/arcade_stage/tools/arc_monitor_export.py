"""Stage monitor movies and logos (ll3::movie, the "monitor_" stage materials) for ArcStageMovie.cs.

usage: .venv/Scripts/python.exe -I -X utf8 notes/arcade_stage/tools/arc_monitor_export.py <out dir>
       -> <out>/_monitor/monitors.json, <out>/_monitor/<movie>/NNN.jpg (one folder per distinct movie, frames in order),
          <out>/_monitor/monitor_logo_NN[_c].png
Read only on the game data (G); the out dir is a staging folder, never unity/Build itself (list the files for the user).

Traced (ll3.exe, notes/arcade_coverage/st006/NOTES.md "Monitor movie"):
  1407c0 (live load, from 13e830): opens movie/monitor_%03d.usm, or movie/monitor_%03d_%c.usm with c = 'a' + byte +0x1f of the
    s_stage_datas row of the stage (table b5c208 / b5c210, loaded by 261e30 from stage_datas.bin; only stage 6 has 1 -> '_b');
    the number is the music's s_music_datas +0xa0 (1..9, 51..53: the set of movie files).
  1409d0 (stage loaded, Stage +0x118 == 4): every material of the stage model whose name starts with "monitor_" (strstr == name)
    is remembered with its own texture and gEmissionColor; the movie texture is created at the movie's size.
  12a8f0: timeline record 114 -> event 7 sub (payload s16 +0 != 0), value s16 +2; record 115 -> event 7 sub 2, value s16 +0.
  141220 / 14135c: event 7 sub 0 / 1 (sub 0 applies unless AppealTimeController +8 == 4, sub 1 only then) -> 140d30(mode):
    0 own texture + own gEmissionColor, 1 the texture at GfxScene-ish global bbba60 +0xf8 (not exported), 2 the movie texture +
    own gEmissionColor, 3..9 the ui/ui_monitor.pac texture monitor_logo_%02d[_%c] (mode - 3) with gEmissionColor = b73320
    (.bss, never written: 0). Sub 2: brightness (value - 1) / 99 into the material record +0x58 (1410b0).
Census (every stock live pac): records 114 sub 0 with modes 2..6 only, 115 always 100.
"""
import hashlib
import json
import os
import struct
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.normpath(os.path.join(HERE, "..", "..", ".."))
sys.path[:0] = [(__import__("os").environ["ARCADE_ROOT"] + r"/ref/love-live-sif-pc/repository/tools"), (__import__("os").environ["SIFAS_DEV"] + r"/tools/arcade/stage_port"),
                os.path.join(ROOT, "notes", "arcade_test", "hd_chars", "scripts"), os.path.join(ROOT, "tools", "arcade", "batch"),
                os.path.join(HERE, "..", "gen")]
from arcshade import walk  # noqa: E402
from tex2png import decode  # noqa: E402
import btl  # noqa: E402
import pac_syms  # noqa: E402
import stage_table  # noqa: E402

G = (__import__("os").environ["ARCADE_ROOT"] + r"/Love Live! School idol festival ~after school ACTIVITY~")


def music_movies():
    """s_music_datas (0xC8 rows): music id -> (+0xa0 the monitor movie number, +0x7c us: the live clock reads +0x7c / 1000 -
    tick0 x 1000 ms at the live start, when the movie starts; hooked on 20001 / 430001 / 1020001 / 1330001, night_f NOTES.md)"""
    for tag, name, p in pac_syms.walk(open(G + "/common/common.pac.arcade", "rb").read()):
        if name.startswith("live_datas"):
            o, z = pac_syms.syms(p)["s_music_datas"]
            return {struct.unpack_from("<i", p, k)[0]: struct.unpack_from("<ii", p, k + 0xa0)[0:1] + struct.unpack_from("<i", p, k + 0x7c)
                    for k in range(o, o + z - 0xC7, 0xC8)}
    raise SystemExit("no s_music_datas")


def stage_variants():
    """s_stage_datas (0x38 rows): stage id -> byte +0x1f (the movie / logo name suffix 'a' + n when n != 0)"""
    for tag, name, p in pac_syms.walk(open(G + "/common/common.pac.arcade", "rb").read()):
        if name.endswith("stage_datas.bin"):
            o, z = pac_syms.syms(p)["s_stage_datas"]
            return {struct.unpack_from("<I", p, o + 56 * k)[0]: p[o + 56 * k + 0x1f] for k in range(z // 56)}
    raise SystemExit("no s_stage_datas")


def records(music):
    """the type-114 / 115 records of the song's stock pac (as arc_stage_show.song_cues: <music>.pac.arcade when kept)"""
    pac = f"{G}/live/{music}/{music}.pac"
    pac = pac + ".arcade" if os.path.exists(pac + ".arcade") else pac
    out = []
    for k, b in walk(open(pac, "rb").read()):
        if b[:4] != b"BTL\0":
            continue
        t = btl.parse(b)
        for tr in t["tracks"]:
            for fl, ri in tr["pairs"]:
                s, d, ty, pay, _z = t["recs"][ri]
                if fl != 1 or ty not in (114, 115):
                    continue
                a, c = struct.unpack_from("<hh", bytes(pay), 0)
                # 12a8f0: 114 -> sub (a != 0), value c; 115 -> sub 2, value a
                out.append([s, ty, int(a != 0) if ty == 114 else 2, c if ty == 114 else a])
    return sorted(out)


def usm_video(path):
    """the @SFV data chunks of a CRI USM (chunk: sig, size BE; +9 data offset, +10 padding BE16, +15 type & 3 == 0 data)"""
    b = open(path, "rb").read()
    p, out = 0, bytearray()
    while p + 8 <= len(b):
        size = struct.unpack_from(">I", b, p + 4)[0]
        if b[p:p + 4] == b"@SFV" and b[p + 15] & 3 == 0:
            out += b[p + 8 + b[p + 9]: p + 8 + size - struct.unpack_from(">H", b, p + 10)[0]]
        p += 8 + size
    return bytes(out)


def mpeg_fps(v):
    """the MPEG-1 sequence header's frame_rate_code (00 00 01 B3, byte 7 low nibble). Every monitor movie has 5 = 30 fps, the
    rate Sofdec plays them at (stghook mode 13, 12-02 night: CriManaFrameInfo framerate 30000 / 1000, frame_no 29.98 per
    song-clock second; notes/arcade_coverage/night_f/NOTES.md)"""
    i = v.find(b"\x00\x00\x01\xb3")
    rate = {2: 24, 3: 25, 5: 30, 6: 50, 8: 60}.get(v[i + 7] & 15) if i >= 0 else None
    if rate is None:
        raise SystemExit("unexpected MPEG frame rate code in a monitor movie")
    return rate


def main():
    out = os.path.join(sys.argv[1], "_monitor")
    os.makedirs(out, exist_ok=True)
    movies, folders = {}, {}
    for f in sorted(os.listdir(G + "/movie")):
        if not (f.startswith("monitor_") and f.endswith(".usm")):
            continue
        v = usm_video(G + "/movie/" + f)
        h = hashlib.sha256(v).hexdigest()[:12]
        name = f[:-4]
        if h not in folders:
            folders[h] = "mv_" + h
            dst = os.path.join(out, folders[h])
            os.makedirs(dst, exist_ok=True)
            tmp = os.path.join(out, "_tmp.m1v")
            open(tmp, "wb").write(v)
            # MPEG-1 (Sofdec), decoded frame by frame (no frame dropped or duplicated: -vsync 0), full quality JPEG
            subprocess.run(["ffmpeg", "-v", "error", "-y", "-i", tmp, "-fps_mode", "passthrough", "-q:v", "2", os.path.join(dst, "%03d.jpg")], check=True)
            os.remove(tmp)
            # ffmpeg numbers from 1: renumber from 0
            for k in sorted(os.listdir(dst), key=lambda s: int(s[:-4])):
                os.rename(os.path.join(dst, k), os.path.join(dst, "%03d.jpg" % (int(k[:-4]) - 1)))
        n = len(os.listdir(os.path.join(out, folders[h])))
        movies[name] = dict(dir=folders[h], frames=n, fps=mpeg_fps(v))
        print(name, folders[h], n)
    logos = []
    for k, b in walk(open(G + "/ui/ui_monitor.pac", "rb").read()):
        n = k.split("/")[-1]
        if b[:4] == b"btx\0" and n.startswith("monitor_logo_"):
            decode(b).save(os.path.join(out, n + ".png")); logos.append(n)
    mm = music_movies()
    songs = []
    for d in sorted(os.listdir(G + "/live")):
        if len(d) == 4 and d.isdigit() and os.path.exists(f"{G}/live/{d}/{d}.pac"):
            r = records(d)
            if r or int(d) in mm:
                mv, st = mm.get(int(d), (0, 0))
                songs.append(dict(music=int(d), movie=mv, start=st / 1e6, recs=[x for q in r for x in q]))
    # JsonUtility form: arrays of records; recs flat (frame, type, sub, value) x n
    j = dict(v=2, stages=[dict(id=k, v=v) for k, v in sorted(stage_variants().items())], songs=songs,
             movies=[dict(name=k, **v) for k, v in sorted(movies.items())], logos=sorted(logos))
    json.dump(j, open(os.path.join(out, "monitors.json"), "w"), indent=1)
    print("songs", len(songs), "movies", len(movies), "distinct", len(folders), "logos", len(logos))


if __name__ == "__main__":
    main()
