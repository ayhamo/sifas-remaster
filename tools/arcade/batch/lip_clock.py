"""Lip clock from the arcade data + audio, without SIFAS lips. Args: <music> <SIFAS live id>.
The lip track (.btlb, frames) is the lyric .scd chart converted at the chart tempo with tick 0 = frame 0 (checked on 0020).
Where tick 0 sits in the arcade music is found from the rhythm-game note charts (same ticks, same tempo, notes placed on
the music): the note times of every difficulty are cross-correlated with the arcade stream's onset envelope
(/o/audio/arcade_env.npz, 100/s) -> c = music time of tick 0. Arcade music = SIFAS music + a (offsets.csv), so
SIFAS t = chart t + c - a, LAG = c - a. Prints JSON: c, score, margin (best minus best peak > 0.3 s away), lag."""
import sys, csv, json
M, LIVE = sys.argv[1], sys.argv[2]
sys.argv = [sys.argv[0], M, "/tmp/x", "1"]
exec(compile(open("/t/arc_dance.py").read().split("\ndef export_camera")[0], "arc_dance.py", "exec"))
sys.path.insert(0, "/t"); import scd
row = {r["sifas_live"]: r for r in csv.DictReader(open("/o/audio/offsets.csv"))}[LIVE]
env = np.load("/o/audio/arcade_env.npz")["s" + row["stream"]].astype(np.float64)
env = (env - env.mean()) / (env.std() + 1e-9)
times, tempo = [], None
for t, n, p in walk(open(SONGPAC, "rb").read()):
    if n.endswith("_ch1.scd") and "lyrics" not in n and "scene" not in n and n.startswith("score_"):
        c = scd.parse(p); tempo = tempo or c["tempo"]
        if c["tempo"] != tempo: print("tempo differs", n, file=sys.stderr)
        times += [scd.sec(r["tick"], c) for r in c["recs"] if r["type"] == 0]
times = np.unique(np.round(np.array(times), 3))
R = 100
best = None; scores = []
cs = np.arange(-5.0, 30.0, 0.01)
for c0 in cs:
    idx = np.round((times + c0) * R).astype(int); idx = idx[(idx >= 0) & (idx < len(env))]
    s = env[idx].mean() if len(idx) > 0.8 * len(times) else -9
    scores.append(s)
scores = np.array(scores); i = int(scores.argmax()); c = float(cs[i])
far = np.abs(cs - c) > 0.3
out = dict(music=M, live=LIVE, notes=len(times), tempo_us=tempo, c=round(c, 3), score=round(float(scores[i]), 3),
           margin=round(float(scores[i] - scores[far].max()), 3), a=float(row["offset_s"]), lag=round(c - float(row["offset_s"]), 3))
print(json.dumps(out))
