"""Arcade audio of one song -> /o/songs/<music>/<music>.wav (decoded: the export tools read it) and <music>.hca (the stream as
the arcade has it: what install_song.py installs; the player decodes it, AudioPaths.cs) (music.awb stream from /o/audio/music_stream_map.csv,
music_streams_match.py: the music.acb cue whose CueId is the music id, else by name; a Special version (music >= 6000) plays
its base song's audio, music - 6000).
Args: <music 4-digit>. Run with drun.sh (/snd sound folder, /v vgmstream). Refuses a name match below 0.8."""
import sys, csv, os
import vgm
M = sys.argv[1]; base = int(M) - 6000 if int(M) >= 6000 else int(M)
row = next((r for r in csv.DictReader(open("/o/audio/music_stream_map.csv", encoding="utf-8")) if int(r["music"]) == base), None)
if row is None or float(row["score"]) < 0.8: sys.exit(f"music {M}: no reliable audio stream ({row})")


def awb_stream(path, index):
    """subsong `index` (1-based) of an AFS2 archive: its bytes (the game's Awb.Locate, Download/Hca.cs)"""
    import struct
    with open(path, "rb") as f:
        h = f.read(16)
        if h[:4] != b"AFS2": sys.exit(f"{path}: not an AFS2 archive")
        off_size, id_align, count, align = h[5], struct.unpack_from("<H", h, 6)[0], struct.unpack_from("<I", h, 8)[0], struct.unpack_from("<H", h, 12)[0]
        if not 1 <= index <= count: sys.exit(f"{path}: no subsong {index} of {count}")
        f.seek(0x10 + count * id_align + (index - 1) * off_size)
        t = f.read(2 * off_size); fmt = "<I" if off_size == 4 else "<H"
        start, nxt = struct.unpack_from(fmt, t, 0)[0], struct.unpack_from(fmt, t, off_size)[0]
        start += -start % align
        f.seek(0, 2); end = f.tell()
        if nxt < end: nxt += -nxt % align
        f.seek(start); d = f.read(nxt - start)
    if d[:4] != b"HCA\0": sys.exit(f"{path}: subsong {index} is not a bare HCA stream")
    return d


out = f"/o/songs/{M}/{M}.wav"; part = out + ".part.wav"   # decoded to .part, moved on success: no half WAV left behind
try:
    vgm.run(["-o", part, "-s", row["stream"], "/snd/music.awb"], check=True, capture_output=True)
    os.replace(part, out)
    hca = out[:-4] + ".hca"; open(hca + ".part", "wb").write(awb_stream("/snd/music.awb", int(row["stream"]))); os.replace(hca + ".part", hca)
finally:
    if os.path.exists(part): os.remove(part)
print(M, "audio stream", row["stream"], row["cue"], "score", row["score"])
