"""Diagnostic: the lip clock from the chart header (note chart +0x14 = music ms of tick 0, minus the audio offset) vs the
SIFAS-lip vote. Args: <music> <SIFAS live> <lineup comma>. Prints header ms, data lag, vote lag, votes within 50 ms at each."""
import sys, csv, struct, io, contextlib
M, LIVE, LU = sys.argv[1], sys.argv[2], sys.argv[3]
sys.argv = [sys.argv[0], M, "/tmp/x", "1"]
exec(compile(open("/t/arc_dance.py").read().split("\ndef export_camera")[0], "arc_dance.py", "exec"))
hdr = {}
for t, n, p in walk(open(SONGPAC, "rb").read()):
    if n.endswith(".scd") and n.startswith("score_"): hdr[n] = struct.unpack_from("<i", p, 0x14)[0]
notes = sorted({v for n, v in hdr.items() if "lyrics" not in n and "scene" not in n and n.endswith("_ch1.scd")})
AOFF = float({r["sifas_live"]: r for r in csv.DictReader(open("/o/audio/offsets.csv"))}[LIVE]["offset_s"])
sys.argv = [sys.argv[0], M, "/tmp/x", LU, f"/o/songs/{M}/sifas_lip.txt", "char"]
with contextlib.redirect_stdout(io.StringIO()):
    exec(compile(open("/t/arc_face.py").read(), "arc_face.py", "exec"))
dl = notes[0] / 1000 - AOFF
print(M, "note-chart ms", notes, "lyric/scene hdr", sorted({v for n, v in hdr.items() if "lyrics" in n or "scene" in n}),
      "a", AOFF, "| data lag %.3f votes %d | vote lag %.3f votes %d | bg %d" % (dl, win(dl), check["lip_lag"], win(check["lip_lag"]), check["votes_50ms_median_elsewhere"]))
print("   votes at data lag + d:", " ".join("%+.2f:%d" % (d, win(dl + d)) for d in np.arange(-0.4, 0.41, 0.05)))
