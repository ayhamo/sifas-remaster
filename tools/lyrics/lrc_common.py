"""Shared helpers for tools/lyrics: the player's LRC parse (Lyrics.cs rules) and the arcade lip tracks
(unity/Build/Arcade/<live>/face_*.txt, on the SIFAS MV clock)."""
import os, re, glob
import numpy as np

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
LYRICS_DIR = os.path.join(ROOT, "unity", "Build", "library", "lyrics")
RATE = 100

# File names (user 2026-12-01): "<live> <title>.<lang>.lrc", the title in Japanese where the song has one: the arcade's own
# title table for arcade lives (notes/arcade_test/batch/audio/music_stream_map.csv, music = live - 90000), else the wiki's
# Japanese title (raw/<live>.json), else the official title (songs.csv name; English-titled songs). Characters Windows does not
# allow in names become their full-width forms. The player also reads the old "<live>.<lang>.lrc" (Lyrics.cs Load).
_BAD = str.maketrans({"\\": "＼", "/": "／", ":": "：", "*": "＊", "?": "？", '"': "”", "<": "＜", ">": "＞", "|": "｜"})
_titles = None


def title(live):
    global _titles
    if _titles is None:
        import csv, json
        arc = {int(r["music"]): r["title"] for r in csv.DictReader(open(os.path.join(ROOT, "notes", "arcade_test", "batch", "audio",
                                                                                     "music_stream_map.csv"), encoding="utf-8"))}
        _titles = {}
        for r in csv.DictReader(open(os.path.join(ROOT, "notes", "lyrics", "songs.csv"), encoding="utf-8")):
            n, raw = int(r["live_id"]), os.path.join(ROOT, "notes", "lyrics", "raw", r["live_id"] + ".json")
            ja = (json.load(open(raw, encoding="utf-8")).get("wiki") or {}).get("ja_title") if os.path.exists(raw) else ""
            t = arc[n - 90000] if n >= 90000 and n - 90000 in arc else ja or r["name"]
            _titles[r["live_id"]] = re.sub(r"\s+", " ", t.translate(_BAD)).strip()
    return _titles[str(live)]


def lrc_path(live, lang):
    return os.path.join(LYRICS_DIR, "%s %s.%s.lrc" % (live, title(live), lang))


def parse_name(name):
    """(live, lang) of a lyrics file name as the player reads it, else None: <live>.lrc (lang ''), <live>.<lang>.lrc,
    <live> <title>.<lang>.lrc."""
    m = re.match(r"^(\d+)(?:\.(.+))?\.lrc$", name, re.I) or re.match(r"^(\d+) .*\.([^.\s]+)\.lrc$", name, re.I)
    return (m.group(1), (m.group(2) or "").lower()) if m else None


def lrc_files(live):
    """{lang: path} of a live's existing files, both name forms."""
    out = {}
    for f in glob.glob(os.path.join(LYRICS_DIR, "%s*.lrc" % live)):
        p = parse_name(os.path.basename(f))
        if p and p[0] == str(live): out.setdefault(p[1], []).append(f)
    return out

# Lyrics.cs: TimeTag ^\[([0-9]+):([0-9]{1,2}(?:[.:][0-9]{1,3})?)\], MetaTag ^\[([A-Za-z#]+):(.*)\]$
TIME_TAG = re.compile(r"^\[([0-9]+):([0-9]{1,2}(?:[.:][0-9]{1,3})?)\]")
META_TAG = re.compile(r"^\[([A-Za-z#]+):(.*)\]$")
WORD_TAG = re.compile(r"<([0-9]+):([0-9]{1,2}(?:[.:][0-9]{1,3})?)>")


def stamp(mn, sec):
    return float(mn) * 60.0 + float(sec.replace(":", "."))


def parse_player(path):
    """Lyrics.cs Parse: returns (lines [(time, text)] after offset, sorted stably, same-stamp lines merged), raw stamps in
    file order (before offset), offset ms, skipped line count. Raises UnicodeDecodeError on non-UTF-8."""
    data = open(path, "rb").read()
    txt = data.decode("utf-8")
    lines, raw_stamps, offset_ms, skipped = [], [], 0.0, 0
    for raw in txt.splitlines():
        s = raw.strip().lstrip("﻿")
        if not s: continue
        stamps = []
        while True:
            m = TIME_TAG.match(s)
            if not m: break
            stamps.append(stamp(m.group(1), m.group(2))); s = s[m.end():]
        if not stamps:
            m = META_TAG.match(s)
            if not m: skipped += 1; continue
            if m.group(1).lower() == "offset":
                try: offset_ms = float(m.group(2).strip())
                except ValueError: pass
            continue
        text = WORD_TAG.sub("", s).strip()
        for t in stamps:
            lines.append((t, text)); raw_stamps.append(t)
    off = offset_ms * 0.001
    lines = [(t - off, x) for t, x in lines]
    order = sorted(range(len(lines)), key=lambda i: (lines[i][0], i))
    merged = []
    for i in order:
        t, x = lines[i]
        if merged and abs(merged[-1][0] - t) < 1e-4:
            if not x: continue
            if not merged[-1][1]: merged[-1] = (t, x); continue
            merged[-1] = (t, merged[-1][1] + "\n" + x); continue
        merged.append((t, x))
    return merged, raw_stamps, offset_ms, skipped


def fmt(t):
    t = max(0.0, t)
    m = int(t // 60); s = t - 60 * m
    if s >= 59.995: m += 1; s = 0.0
    return "[%02d:%05.2f]" % (m, s)


def lip_track(live):
    """arcade lip clips on the SIFAS MV clock: sorted (start, end) list, or None. face_*.txt 'M' lines (the lip records,
    before 2026-11-29 23:17), else rebuilt from the 'L' lines that replaced them (7c246cd, arc_face.py: the facial
    module's per-frame mouth envelope as linear segments 'L char t0 t1 clip v0 v1 0'): a lip record starts where a clip
    rises from 0 and ends where it starts to fall (the fade-out after the record's end). Checked on the 115 songs scored
    with 'M' lines: the share near() gives moved by 0.06 on average (correlation 0.97, median 0.61 -> 0.67)."""
    f = sorted(glob.glob(os.path.join(ROOT, "unity", "Build", "Arcade", str(live), "face_*.txt")))
    if not f: return None
    clips, runs = [], {}
    for l in open(f[0], encoding="utf-8", errors="replace"):
        p = l.split()
        if len(p) >= 8 and p[0] == "M":
            clips.append((float(p[2]), float(p[3])))
        elif len(p) >= 8 and p[0] == "L":
            runs.setdefault((p[1], p[4]), []).append((float(p[2]), float(p[3]), float(p[5]), float(p[6])))
    if not clips:
        for segs in runs.values():
            segs.sort(); s0 = peak = None
            for ta, tb, va, vb in segs:
                if va <= 1e-6 and vb > 0: s0, peak = ta, None
                if s0 is not None and peak is None and vb < va: peak = ta
                if s0 is not None and vb <= 1e-6:
                    clips.append((s0, peak if peak is not None else tb)); s0 = None
            if s0 is not None: clips.append((s0, peak if peak is not None else segs[-1][1]))
    clips.sort()
    return clips or None


def lip_onsets(clips):
    """mouth clip starts after a gap >= 0.12 s (any member)"""
    on, end = [], -9.0
    for s, e in clips:
        if s - end >= 0.12: on.append(s)
        end = max(end, e)
    return np.array(on)


def sifas_onsets(live):
    """SIFAS lip-sync phrase starts on the game clock (notes/lyrics/sifas_lip.json, sifas_lip.py): per member, a clip
    that starts >= 0.12 s after the member's mouth clips so far have ended (the clips crossfade, so a gap is a pause);
    all members merged, starts within 0.2 s of the previous one dropped. None for songs without a SIFAS MV."""
    import json, collections
    p = os.path.join(ROOT, "notes", "lyrics", "sifas_lip.json")
    if not os.path.exists(p): return None
    d = json.load(open(p, encoding="utf-8")).get(str(live))
    if not d or not d["clips"]: return None
    by = collections.defaultdict(list)
    for m, s, e in d["clips"]: by[m].append((s, e))
    on = []
    for v in by.values():
        v.sort(); end = -9.0
        for s, e in v:
            if s - end >= 0.12: on.append(s)
            end = max(end, e)
    on.sort(); out = []
    for x in on:
        if not out or x - out[-1] > 0.2: out.append(x)
    return np.array(out)


def near(times, ref, tol=0.5):
    """share of times within tol of a ref time"""
    times = np.asarray(times, float)
    if not len(times): return None
    if not len(ref): return 0.0
    ref = np.sort(np.asarray(ref, float))
    i = np.searchsorted(ref, times)
    d = np.minimum(np.abs(ref[np.clip(i, 0, len(ref) - 1)] - times), np.abs(ref[np.clip(i - 1, 0, len(ref) - 1)] - times))
    return float((d <= tol).mean())


SEG_TOL = 0.3       # a line start matches a lip phrase start within this (s)
SEG_MISS = 0.25     # cost of a placed line that matches nothing, in matched lines
SEG_JUMP = 3.0      # cost of each jump, in matched lines
SEG_FIRST = 8.0     # first segment offset within +-this (the game intro is a little longer / shorter)
SEG_MINJ = 2.0      # a jump moves the source at least this far ahead (s)
SEG_GRID = 0.05     # offset grid (s)
SEG_BGRID = 0.5     # boundary grid (s)


def _seg_tables(t, on, wav_len):
    """offset grid, boundary grid, and S[o, j]: summed line score of lines 0..j-1 at offset o (line i at t[i] + o)"""
    offs = np.arange(-(t.max() + 1.0), SEG_FIRST + 1e-9, SEG_GRID)
    on = np.sort(on)
    m = t[None, :] + offs[:, None]
    i = np.searchsorted(on, m)
    d = np.minimum(np.abs(on[np.clip(i, 0, len(on) - 1)] - m), np.abs(on[np.clip(i - 1, 0, len(on) - 1)] - m))
    sc = np.where(d <= SEG_TOL, 1.0, -SEG_MISS)
    S = np.concatenate([np.zeros((len(offs), 1)), np.cumsum(sc, 1)], 1)
    bs = np.arange(SEG_BGRID, wav_len - SEG_BGRID / 2, SEG_BGRID)
    return offs, bs, S


SEG_MINLINES = 4    # each segment places at least this many lines (else a 'jump' past the source end just drops lines)


def _span(t, offs, S, a, b):
    """score of the lines placed in game time [a, b) at every offset: shape (len(offs), len(a)); -1e9 where the
    segment would place fewer than SEG_MINLINES lines"""
    ia = np.searchsorted(t, a[None, :] - offs[:, None]); ib = np.searchsorted(t, b[None, :] - offs[:, None])
    r = np.arange(len(offs))[:, None]
    return np.where(ib - ia >= SEG_MINLINES, S[r, ib] - S[r, ia], -1e9)


def seg_fit(t, on, wav_len, w=None):
    """Line starts t (source clock, sorted) onto lip phrase starts `on` (game clock) as 1 or 2 segments: game time
    [0, b) plays the source at offset o1 (|o1| <= SEG_FIRST), [b, end) at o2 <= o1 - SEG_MINJ (the game cut skips a
    part of the source). w: optional per-line weights (0 = left out, for the held-out check). Returns
    (score, [(start, end, offset)], ...) for K = 1 and K = 2: {1: (score, segs), 2: (score, segs)}."""
    t = np.asarray(t, float); on = np.asarray(on, float)
    if w is not None: keep = np.asarray(w, bool); t = t[keep]
    offs, bs, S = _seg_tables(t, on, wav_len)
    first = np.abs(offs) <= SEG_FIRST + 1e-9
    whole = _span(t, offs, S, np.array([0.0]), np.array([wav_len + 99]))[:, 0]
    whole = np.where(first, whole, -1e9); k1 = int(whole.argmax())
    out = {1: (float(whole[k1]), [(0.0, wav_len, float(offs[k1]))])}
    if len(bs):
        A = _span(t, offs, S, np.zeros(len(bs)), bs); A[~first] = -1e9
        B = _span(t, offs, S, bs, np.full(len(bs), wav_len + 99))
        PM = np.maximum.accumulate(B, 0)
        sh = int(round(SEG_MINJ / SEG_GRID))
        tot = A[sh:] + PM[:-sh]                          # o1 = offs[k], o2 <= offs[k - sh]
        k, j = np.unravel_index(int(tot.argmax()), tot.shape); k += sh
        o2 = int(B[: k - sh + 1, j].argmax())
        if tot[k - sh, j] > -1e8: out[2] =(float(tot[k - sh, j]) - SEG_JUMP, [(0.0, float(bs[j]), float(offs[k])), (float(bs[j]), wav_len, float(offs[o2]))])
    return out


def seg_apply(lines, segs, wav_len):
    """place source lines [(t, text)] by the segments: a line is in segment (a, b, o) when a <= t + o < b, and not in
    the last second before a jump (the audio jumps away before it is sung; 91530 showed its line twice); a clear is
    added at each jump when the next placed line starts more than 1 s after it"""
    out = []
    for n, (a, b, o) in enumerate(segs):
        end = b - 1.0 if n < len(segs) - 1 else b
        part = [(t + o, x) for t, x in lines if a <= t + o < end]
        if n and out and out[-1][1] and (not part or part[0][0] > a + 1.0): out.append((a, ""))
        out += part
    return out


def seg_heldout(t, on, wav_len, K, lines):
    """held-out share for a K-segment fit: fit on the even lines, score the odd ones (and the other way round), mean.
    lines: the [(t, text)] text lines t was made from (same order)"""
    hs = []
    for par in (0, 1):
        w = (np.arange(len(t)) % 2) == par
        rr = seg_fit(t, on, wav_len, w)
        if K not in rr: continue
        st = [a for a, x in seg_apply([l for i, l in enumerate(lines) if not w[i]], rr[K][1], wav_len) if x and a < wav_len - 0.3]
        if st: hs.append(near(st, on, 0.5))
    return float(np.mean(hs)) if hs else None


def lip_shift(starts, live):
    """constant shift (s) that puts the line starts on the arcade lip phrase starts: (shift, share at 0, share at shift,
    best share more than 1 s away) or None without a lip track. Accepted by fit.py only when clear (see ACCEPT there)."""
    clips = lip_track(live)
    if not clips or len(starts) < 4: return None
    on = lip_onsets(clips)
    offs = np.arange(-6.0, 6.0001, 0.05)
    sc = np.array([near(np.asarray(starts) + o, on, 0.3) for o in offs])
    k = int(sc.argmax())
    far = sc[np.abs(offs - offs[k]) > 1.0]
    return float(round(offs[k], 2)), near(starts, on, 0.3), float(sc[k]), float(far.max()) if len(far) else 0.0
