"""music.awb stream -> cue name (from music.acb in sound.pac), via vgmstream -m. Writes /o/audio/music_streams.csv
(stream,name). Run with drun.sh; /snd = arcade sound folder, /v = vgmstream."""
import sys, os, csv, re, shutil
sys.path.insert(0, "/tools")
from pac_list import parse_arc, unpack_cmp
import vgm
vgm.need()
b = open("/snd/sound.pac", "rb").read()
if b[:4] == b"cmp\0": b = unpack_cmp(b)
# vgmstream reads the cue names from the music.acb next to music.awb: both go into a per-process folder under /o/audio
# (a hard link to the .awb when the drive allows it, else a copy), removed at the end
M = f"/o/audio/_streams_{os.getpid()}"
os.makedirs(M, exist_ok=True)
try:
    for tag, name, off, size, h in parse_arc(b):
        if name == "music.acb": open(M + "/music.acb", "wb").write(b[off:off + size])
    try: os.link("/snd/music.awb", M + "/music.awb")
    except OSError: shutil.copyfile(vgm.host("/snd/music.awb"), vgm.host(M + "/music.awb"))
    info = vgm.run(["-m", M + "/music.awb"], capture_output=True, text=True).stdout
    total = int(info.split("stream count:")[1].split()[0]); rows = []
    for s in range(1, total + 1):
        o = vgm.run(["-m", "-s", str(s), M + "/music.awb"], capture_output=True, text=True).stdout
        m = re.search(r"stream name: (.*)", o); rows.append(dict(stream=s, name=m.group(1).strip() if m else ""))
finally:
    shutil.rmtree(vgm.host(M), ignore_errors=True)
with open("/o/audio/music_streams.csv", "w", newline="") as f:
    w = csv.DictWriter(f, fieldnames=["stream", "name"]); w.writeheader(); w.writerows(rows)
print(total, "streams;", rows[:3], [r for r in rows if r["stream"] in (112, 116, 74)])
