"""Arcade music track + audio offset per SIFAS song, found automatically (arcade music = SIFAS music + offset).
Run with drun.sh plus the arcade sound folder at /snd and vgmstream at /v:
  audio_offset.py index            decode every music.awb stream once -> /o/audio/arcade_env.npz (onset envelopes, 100/s)
  audio_offset.py match LIVE...    SIFAS live ids (library manifest bgm_file) -> /o/audio/offsets.csv (appends/replaces rows)
Method (same as lovelivePS4/scratch/wb/offset.py, which found 0020 = stream 73, +3.50 s): log-RMS onset envelope at 100 Hz,
full cross-correlation against every arcade stream; best stream and lag win. Check columns: score (peak correlation) and
margin (best score minus the best OTHER stream's score); a real match has a clear margin."""
import sys, os, glob, json, wave, csv, time, atexit, posixpath
sys.path.insert(0, "/deps")
import numpy as np
import vgm

RATE = 100
os.makedirs("/o/audio", exist_ok=True)
TMP = "/o/audio/_decode_%d.wav" % os.getpid()   # one decode file per process: parallel runs do not share it
atexit.register(lambda: os.path.exists(TMP) and os.remove(TMP))


def env_wav(path):
    w = wave.open(path); n = w.getnframes(); sr = w.getframerate(); ch = w.getnchannels(); sw = w.getsampwidth()
    raw = w.readframes(n)
    a = (np.frombuffer(raw, np.int16).astype(np.float32) if sw == 2 else np.frombuffer(raw, np.float32)).reshape(-1, ch).mean(1)
    hop = sr // RATE
    e = np.log1p(np.sqrt((a[:len(a) // hop * hop].reshape(-1, hop) ** 2).mean(1)))
    d = np.diff(e, prepend=e[0]); d[d < 0] = 0
    return ((d - d.mean()) / (d.std() + 1e-9)).astype(np.float32)


def pcm16(path):
    """a wav that env_wav reads as it is: 16-bit integer PCM (the wave module refuses float / extensible formats)"""
    try:
        with wave.open(path) as w: return w.getsampwidth() == 2 and w.getcomptype() == "NONE"
    except (wave.Error, EOFError):
        return False


def decode(src, stream=None):
    # the SIFAS bgm (library manifest bgm_file) is a 16-bit PCM wav already: env_wav reads it as it is. Only the arcade
    # music.awb (index) and a wav in another format need vgmstream, so match runs on Windows without the decoder once
    # arcade_env.npz exists (2026-11-30, 10009); without it vgm.run stops with the decoder path in the message
    if stream is None and src.lower().endswith(".wav") and pcm16(src): return src
    if os.path.exists(TMP): os.remove(TMP)
    cmd = ["-o", TMP] + (["-s", str(stream)] if stream else []) + [src]
    return TMP if vgm.run(cmd, capture_output=True).returncode == 0 else None


if sys.argv[1] == "index":
    info = vgm.run(["-m", "/snd/music.awb"], capture_output=True, text=True).stdout
    total = int(info.split("stream count:")[1].split()[0])
    envs = {}
    for k in range(1, total + 1):
        f = decode("/snd/music.awb", k)
        if f: envs["s%d" % k] = env_wav(f)
    np.savez_compressed("/o/audio/arcade_env.npz", **envs)
    print("indexed", len(envs), "of", total, "streams")
    sys.exit()

A = dict(np.load("/o/audio/arcade_env.npz"))
path = "/o/audio/offsets.csv"
new = {}
failed = []


def match(live):
    mv = sorted(glob.glob("/slib/win/mvs/%s_*/manifest.json" % live))
    if not mv: print(live, "no SIFAS MV in library"); return
    # posixpath: os.path.normpath on Windows turns /slib/... into \slib\..., which vgm.run no longer maps (vgm.host)
    bgm = posixpath.normpath(posixpath.join(posixpath.dirname(mv[0].replace("\\", "/")), json.load(open(mv[0]))["bgm_file"]))
    f = decode(bgm) if os.path.exists(bgm) else None
    if not f: print(live, "bgm not decoded", bgm); return
    s = env_wav(f)
    res = []
    for k, a in A.items():
        if len(a) < len(s) * 0.6: continue
        n = 1 << int(np.ceil(np.log2(len(a) + len(s))))   # FFT cross-correlation (np.correlate full is O(n*m))
        c = np.fft.irfft(np.fft.rfft(a, n) * np.conj(np.fft.rfft(s, n)), n) / len(s)
        c = np.concatenate([c[-(len(s) - 1):], c[:len(a)]])   # lags -(len(s)-1) .. len(a)-1, same order as np.correlate full
        i = int(c.argmax()); res.append((float(c[i]), k, (i - (len(s) - 1)) / RATE))
    res.sort(reverse=True)
    best = res[0]; other = next((r for r in res[1:] if r[1] != best[1]), (0, "", 0))
    new[live] = dict(sifas_live=live, stream=best[1][1:], offset_s="%.2f" % best[2], score="%.3f" % best[0],
                     margin="%.3f" % (best[0] - other[0]), runner_up=other[1][1:])
    print(live, new[live], flush=True)


# one live that fails (bad manifest, unreadable wav, decoder stop) is reported; the rows of the others are still written
for live in sys.argv[2:]:
    try:
        match(live)
    except (Exception, SystemExit) as e:  # noqa: BLE001  (vgm.need() stops with sys.exit)
        failed.append(live); print(live, "FAILED:", repr(e), flush=True)
# offsets.csv is shared with parallel runs and with the line appends of nomv_song.sh / hd_song.sh: all of them hold the
# folder lock offsets.csv.lock; the file is read again under the lock (rows appended meanwhile stay), written to .part, moved
lock = path + ".lock"
for _ in range(600):
    try: os.mkdir(lock); break
    except FileExistsError: time.sleep(0.5)
else: sys.exit(f"{lock} held for 5 minutes (a stale lock from a killed run: remove it)")
try:
    rows = {r["sifas_live"]: r for r in csv.DictReader(open(path))} if os.path.exists(path) else {}
    rows.update(new)
    with open(path + ".part", "w", newline="") as fo:
        w = csv.DictWriter(fo, fieldnames=["sifas_live", "stream", "offset_s", "score", "margin", "runner_up"]); w.writeheader()
        w.writerows(sorted(rows.values(), key=lambda r: int(r["sifas_live"])))
    os.replace(path + ".part", path)
finally:
    os.rmdir(lock)
if failed: sys.exit("failed (no row written for them): " + " ".join(failed))
