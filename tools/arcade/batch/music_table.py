"""Arcade s_music_datas (common.pac.arcade / live_datas.bin): per music id the dance frame where the music starts (+0x80).
Output /o/music_table.csv: music,leadin_frames. Record = 0xC8 bytes, +0 music id (found by probe_music.py)."""
import sys, struct, csv
sys.path.insert(0, "/tools")
exec(open("/t/probe_music.py").read().split("for tag, name, p in walk")[0])
for tag, name, p in walk(open("/g/common/common.pac.arcade", "rb").read()):
    if name.startswith("live_datas"):
        doff, dsz = syms(p)["s_music_datas"]; d = p[doff:doff + dsz]; break
rows = []
for k in range(0, len(d) - 0xC7, 0xC8):
    mid, mid2 = struct.unpack_from("<2i", d, k)
    if mid <= 0 or mid != mid2: continue
    rows.append(dict(music=mid, leadin_frames=struct.unpack_from("<f", d, k + 0x80)[0]))
with open("/o/music_table.csv", "w", newline="") as f:
    w = csv.DictWriter(f, fieldnames=["music", "leadin_frames"]); w.writeheader(); w.writerows(rows)
print(len(rows), "songs; 20 ->", [r for r in rows if r["music"] == 20])
