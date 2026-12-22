"""Converts the game's decoded WAV audio back to the games' own compressed files (AudioPaths.cs, 2026-12-03).
  stage [N]  writes the kept files into notes/audio_hca/stage/ (mirrors unity/Build): SIFAS sheets lib/audio/<sheet>.awb
             (the AWB pack: sifas-remaster-dev/vendor/sifas-mv-poc/data/packs cache, read only, else the download index's CDN), arcade songs
             Arcade/<live>/<music>.hca (cut from the arcade's sound/music.awb by HcaTest extract), arcade previews
             ArcadeMV/<live>/chorus.json (the window of the song chorus.wav holds, found sample-exact). N: only the first N
             of each kind (smoke test). Writes stage/verify.tsv.
  verify     HcaTest verify stage/verify.tsv: each kept file decoded by the game's AudioPaths.Decode == its WAV's samples.
  apply      only after verify passed: moves each verified WAV into notes/audio_hca/hold/ (same tree), copies the kept file into
             unity/Build, rewrites the manifests' bgm_file (originals kept in hold/manifests/). Writes hold/applied.tsv.
  restore    puts every held WAV and manifest back and removes the kept files apply copied.
  drop       deletes hold/ (after the game was checked with the kept files).
Python: .venv, -I -X utf8."""
import sys, os, json, csv, shutil, subprocess, urllib.request, wave, glob

ROOT = (__import__("os").environ["SIFAS_DEV"] + r"")
BUILD = f"{ROOT}/unity/Build"
LIB = f"{BUILD}/library"
HERE = f"{ROOT}/notes/audio_hca"
STAGE, HOLD = f"{HERE}/stage", f"{HERE}/hold"
CACHE = (__import__("os").environ["SIFAS_DEV"] + r"/vendor/sifas-mv-poc/data/packs")
MUSIC_AWB = (__import__("os").environ["ARCADE_ROOT"] + r"/Love Live! School idol festival ~after school ACTIVITY~/sound/music.awb")
STREAMS = f"{ROOT}/notes/arcade_test/batch/audio/music_stream_map.csv"
DOTNET = "D:/Program Files/Unity/6000.3.28f1/Editor/Data/NetCoreRuntime/dotnet.exe"
HARNESS = f"{HERE}/bin/HcaTest.dll"


def rel(p): return os.path.relpath(p, BUILD).replace("\\", "/")


def awb_pack(index, sheet):
    name, size, meta, off = index["packs"][index["sounds"][sheet][1]]
    c = os.path.join(CACHE, name)
    if os.path.exists(c) and os.path.getsize(c) == size: return open(c, "rb").read(), "cache"
    h = {"User-Agent": "sifas-mv-poc"}
    if meta: h["Range"] = f"bytes={off}-{off + size - 1}"
    d = urllib.request.urlopen(urllib.request.Request(index["cdn"] + (meta or name), headers=h), timeout=120).read()
    if len(d) != size: raise RuntimeError(f"{sheet}: got {len(d)} bytes, expected {size}")
    return d, "cdn"


def frames(path):
    w = wave.open(path, "rb"); p = (w.getnchannels(), w.getsampwidth(), w.getframerate()); d = w.readframes(w.getnframes()); w.close()
    return p, d


def stage(limit):
    os.makedirs(STAGE, exist_ok=True)
    index = json.load(open(f"{LIB}/sifas_dl_index.json", encoding="utf-8"))
    rows = []
    # SIFAS sheets
    sheets = sorted(f for f in glob.glob(f"{LIB}/win/lib/audio/*.wav"))
    sheets = [f for f in sheets if os.path.basename(f)[:-4] in index["sounds"] and index["sounds"][os.path.basename(f)[:-4]][1] >= 0]
    for f in sheets[:limit]:
        sheet = os.path.basename(f)[:-4]; out = f"{STAGE}/{rel(f)[:-4]}.awb"
        if not os.path.exists(out):
            d, src = awb_pack(index, sheet); os.makedirs(os.path.dirname(out), exist_ok=True); open(out + ".part", "wb").write(d); os.replace(out + ".part", out)
            print("sifas", sheet, src, len(d))
        rows.append((out, f))
    # arcade songs
    smap = {int(r["music"]): r for r in csv.DictReader(open(STREAMS, encoding="utf-8"))}
    songs = sorted(glob.glob(f"{BUILD}/Arcade/*/*.wav"))
    for f in songs[:limit]:
        m = int(os.path.basename(f)[:-4]); base = m - 6000 if m >= 6000 else m
        r = smap.get(base)
        if r is None or float(r["score"]) < 0.8: sys.exit(f"{f}: no reliable stream for music {base}")
        out = f"{STAGE}/{rel(f)[:-4]}.hca"
        if not os.path.exists(out):
            os.makedirs(os.path.dirname(out), exist_ok=True)
            subprocess.run([DOTNET, HARNESS, "extract", MUSIC_AWB, r["stream"], out], check=True)
        rows.append((out, f))
    # arcade previews: a sample-exact window of the song (nomv_manifest.py cut it from <music>.wav)
    for f in sorted(glob.glob(f"{BUILD}/ArcadeMV/*/chorus.wav"))[:limit]:
        d = os.path.dirname(f); man = json.load(open(f"{d}/manifest.json", encoding="utf-8"))
        song_wav = os.path.normpath(os.path.join(d, man["bgm_file"].replace("\\", "/")))
        (pc, dc), (ps, ds) = frames(f), frames(song_wav)
        if pc != ps: sys.exit(f"{f}: format {pc} != song {ps}")
        fs = pc[0] * pc[1]
        i = ds.find(dc[:65536])
        while i >= 0 and (i % fs or ds[i:i + len(dc)] != dc): i = ds.find(dc[:65536], i + 1)
        if i < 0: sys.exit(f"{f}: not a window of {song_wav}")
        song_rel = os.path.relpath(song_wav[:-4] + ".hca", d).replace("\\", "/")
        out = f"{STAGE}/{rel(f)[:-4]}.json"; os.makedirs(os.path.dirname(out), exist_ok=True)
        json.dump({"song": song_rel, "start": i // fs, "samples": len(dc) // fs}, open(out, "w", encoding="utf-8"))
        rows.append((out, f))
    with open(f"{STAGE}/verify.tsv", "w", encoding="utf-8") as t:
        for a, b in rows: t.write(f"{a}\t{b}\n")
    print(len(rows), "files staged")


def verify():
    r = subprocess.run([DOTNET, HARNESS, "verify", f"{STAGE}/verify.tsv"], capture_output=True, text=True)
    open(f"{STAGE}/verify.out", "w", encoding="utf-8").write(r.stdout + r.stderr)
    print("\n".join(l for l in r.stdout.splitlines() if not l.startswith("ok   ")))
    if r.returncode: sys.exit("verify failed")
    open(f"{STAGE}/verified", "w").write("ok\n")


def manifests():
    return glob.glob(f"{LIB}/win/mvs/*/manifest.json") + glob.glob(f"{BUILD}/ArcadeMV/*/manifest.json")


def apply():
    if not os.path.exists(f"{STAGE}/verified"): sys.exit("verify first")
    done = []
    for line in open(f"{STAGE}/verify.tsv", encoding="utf-8"):
        kept, wav = line.rstrip("\n").split("\t")
        dst = f"{BUILD}/{rel(wav)[:-4]}{os.path.splitext(kept)[1]}"
        hold = f"{HOLD}/{rel(wav)}"
        os.makedirs(os.path.dirname(hold), exist_ok=True)
        shutil.copyfile(kept, dst + ".part"); os.replace(dst + ".part", dst)
        os.replace(wav, hold)
        done.append((dst, wav))
    with open(f"{HOLD}/applied.tsv", "a", encoding="utf-8") as t:
        for a, b in done: t.write(f"{a}\t{b}\n")
    n = 0
    for mf in manifests():
        txt = open(mf, encoding="utf-8").read(); man = json.loads(txt); b = man.get("bgm_file")
        if not b or not b.lower().endswith(".wav"): continue
        d = os.path.dirname(mf); full = os.path.normpath(os.path.join(d, b.replace("\\", "/")))
        for ext in (".awb", ".hca"):
            if os.path.exists(full[:-4] + ext):
                hm = f"{HOLD}/manifests/{rel(mf)}"
                os.makedirs(os.path.dirname(hm), exist_ok=True)
                if not os.path.exists(hm): shutil.copyfile(mf, hm)
                open(mf, "w", encoding="utf-8").write(txt.replace(json.dumps(b)[1:-1], json.dumps(b[:-4] + ext)[1:-1], 1))
                assert json.load(open(mf, encoding="utf-8"))["bgm_file"] == b[:-4] + ext, mf
                n += 1; break
    print(len(done), "files applied,", n, "manifests rewritten")


def restore():
    for line in open(f"{HOLD}/applied.tsv", encoding="utf-8"):
        dst, wav = line.rstrip("\n").split("\t")
        h = f"{HOLD}/{rel(wav)}"
        if os.path.exists(h): os.replace(h, wav)
        if os.path.exists(dst) and os.path.exists(wav): os.remove(dst)
    for hm in glob.glob(f"{HOLD}/manifests/**/manifest.json", recursive=True):
        shutil.copyfile(hm, f"{BUILD}/{os.path.relpath(hm, HOLD + '/manifests').replace(os.sep, '/')}")
    shutil.rmtree(HOLD); print("restored")


if __name__ == "__main__":
    c = sys.argv[1]
    if c == "stage": stage(int(sys.argv[2]) if len(sys.argv) > 2 else None)
    elif c == "verify": verify()
    elif c == "apply": apply()
    elif c == "restore": restore()
    elif c == "drop": shutil.rmtree(HOLD); print("hold dropped")
