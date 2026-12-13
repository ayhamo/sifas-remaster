"""Time known lyrics text on the game audio itself (forced alignment), for songs no timed source covers at game length.
For each live id:
1. text: the song's lines from Kugou (a full-length synced version, KUGOU_QUERY below: it has every sung line, also the
   call-and-response lines the wiki leaves out; credit lines dropped), else the wiki Kanji tab, or --text <live>=<file>.
2. vocals: the game wav (notes/lyrics/songs.csv 'audio') through Demucs htdemucs -> notes/lyrics/_cache/vocals/<live>.wav
3. transcript: Whisper large-v3 (stable-ts) on the vocals, Japanese, word stamps (cached in _cache/transcript/). The text
   lines are matched to it (both as romaji letters, pykakasi; rapidfuzz) and the best forward chain of matches gives the
   lines the game cut sings, in order (find_lines: lines the cut skips are not found; parts sung twice are found twice).
   Transcript stretches no line covers (>= FILL_MIN letters) become filler lines for step 4.
4. alignment: stable-ts align of the found lines and fillers (one segment each, transcript order) on the vocals ->
   each line's start. The fillers keep sung words that are not in the text from being pulled into a neighbouring line.
   Lines the transcript missed (fast rap, shouts) between found lines of one unbroken part of the song are added from the
   Kugou stamps + that part's offset (gap_lines) and aligned in a second pass (kept when within GAP_KEEP of the prediction).
5. start checks (line_starts): a found line the aligner started over LATE_FIX s before its transcript time starts at the
   transcript time; and a line cannot start while the vocals are silent: where the vocal stem stays below QUIET_DB
   (relative to its peak) for SNAP_QUIET s after a start (the aligner pulled the line into a pause, as it does when the
   singing before it is not in the text), the start moves to where the vocals come back (within the line's span).
6. raw/<live>.json keeps the result in 'align' (the LRC text, the matches, the transcript) and the Kugou lyric in 'kugou'.
   With --use it also becomes the song's 'chosen' source (source 'align', version 'short': timed on the game wav, used by
   fit.py as it is). Use it only after the check: fit.py on a copy or --dry output scored by check.py must reach the
   project's sync threshold (check.py POOR / SIFAS_POOR). The first raw file is kept in raw/_old/ for a rollback.
Then fit.py <live> writes the LRC files (romaji / English from the wiki tabs by text alignment), check.py scores them.
Models and caches live in notes/lyrics/_cache (git-ignored: torch / whisper / demucs weights, vocals, transcripts); set
TEMP / TMP to notes/lyrics/_cache/tmp when running (the libraries write temp files).
Run: .venv/Scripts/python.exe -I -X utf8 tools/lyrics/align.py [--dry | --use] [--text <live>=<file>] live_id ...
     --dry prints the transcript match and the timed lines without writing raw/."""
import os, sys, csv, json, re, time, shutil, unicodedata, base64
sys.path.insert(0, os.path.dirname(__file__))
import numpy as np
from lrc_common import ROOT, fmt

NOTES = os.path.join(ROOT, "notes", "lyrics")
RAW = os.path.join(NOTES, "raw")
CACHE = os.path.join(NOTES, "_cache")
os.environ.setdefault("TORCH_HOME", os.path.join(CACHE, "torch"))
os.environ.setdefault("HF_HOME", os.path.join(CACHE, "hf"))
WHISPER_DIR = os.path.join(CACHE, "whisper")
MODEL = "large-v3"
FIND_MIN = 62       # rapidfuzz score (0-100) for a line to count as sung at a place (see find_lines for the stricter cases)
FILL_MIN = 6        # transcript letters between found lines that become a filler line
GAP_CLEAR = 1.5     # a clear stamp after a line when the next one starts this much (s) after the line's end
QUIET_DB, SNAP_QUIET = -35.0, 0.2   # silence check: vocal level (dB re peak) and how long it must stay below after a start
# Kugou search words per song (the singer's name finds the right recording; titles alone return other songs)
KUGOU_QUERY = {"12003": "相良茉優 ダイアモンド", "12005": "久保田未夢 Starlight", "12009": "指出毬亜 Evergreen",
               "12025": "村上奈津実 楽しいの天才", "12034": "TOKIMEKI Runners スクスタストーリー17章挿入歌", "91490": "諏訪ななか さかなかなんだか"}
KUGOU_SKIP = re.compile(r"Inst|Off Vocal|伴奏|左右声道|翻自|Cover|cover", re.I)
CREDIT = re.compile(r"^\s*(作词|作曲|编曲|作詞|編曲|制作人|制作|演唱|歌|词|曲|Lyrics|Composer|Arranger|Vocal)\s*[:：]", re.I)

import pykakasi
KKS = pykakasi.kakasi()


def phon(s):
    """a text as plain romaji letters (Hepburn from pykakasi on the whole string, so compounds get their reading; Latin
    text stays): the space both the lyric lines and the transcript are compared in"""
    s = unicodedata.normalize("NFKC", s)
    return re.sub(r"[^a-z]", "", "".join(x["hepburn"] for x in KKS.convert(s)).lower())


def phon_timed(words):
    """transcript words [(start, end, text)] -> (romaji string, time of each letter, word index of each letter): the words
    joined and converted as one string; each converted item's letters spread over the times of its characters"""
    chars, ct, cw = "", [], []
    for n, (s, e, w) in enumerate(words):
        w = unicodedata.normalize("NFKC", w)
        for i, ch in enumerate(w): chars += ch; ct.append(s + (e - s) * i / max(1, len(w))); cw.append(n)
    T, tt, tw, pos = "", [], [], 0
    for it in KKS.convert(chars):
        n = len(it["orig"]); r = re.sub(r"[^a-z]", "", it["hepburn"].lower())
        t0 = ct[min(pos, len(ct) - 1)]; t1 = ct[pos + n] if pos + n < len(ct) else t0
        for j, ch in enumerate(r): T += ch; tt.append(t0 + (t1 - t0) * j / max(1, len(r))); tw.append(cw[min(pos, len(cw) - 1)])
        pos += n
    return T, tt, tw


# ---- Kugou (krcs.kugou.com / lyrics.kugou.com, the public lyric API of the Kugou player)
def _sjis_bad(s):
    """characters Shift-JIS cannot hold (simplified Chinese forms some uploads use: 爱 颜 梦 ...)"""
    n = 0
    for c in s:
        try: c.encode("shift_jis")
        except UnicodeEncodeError: n += 1
    return n


def kugou(live, wiki_ja):
    """Kugou synced lyrics of the song: dict(hash, title, duration, id, lines [[t, text]]) or None. The recording: the first
    search hit that is not an instrumental / cover; the lyric: of Kugou's candidates for it, the one without simplified
    Chinese characters and closest to the wiki text."""
    import requests
    from difflib import SequenceMatcher
    q = KUGOU_QUERY.get(live)
    if not q: return None
    S = requests.Session(); S.headers["User-Agent"] = "Mozilla/5.0"
    r = S.get("http://mobilecdn.kugou.com/api/v3/search/song", params=dict(format="json", keyword=q, page=1, pagesize=20), timeout=30).json()
    hits = [x for x in r["data"]["info"] if not KUGOU_SKIP.search(x["filename"])]
    if not hits: return None
    h = hits[0]
    c = S.get("http://krcs.kugou.com/search", params=dict(ver=1, man="yes", client="mobi", keyword="", duration=h["duration"] * 1000, hash=h["hash"]), timeout=30).json()
    ref = phon("".join(wiki_ja or []))
    best = None
    for k in c.get("candidates", []):
        time.sleep(0.5)
        d = S.get("http://lyrics.kugou.com/download", params=dict(ver=1, client="pc", id=k["id"], accesskey=k["accesskey"], fmt="lrc", charset="utf8"), timeout=30).json()
        txt = base64.b64decode(d.get("content", "")).decode("utf-8", "replace").lstrip("﻿")
        lines = []
        for l in txt.splitlines():
            m = re.match(r"^((?:\[[0-9]+:[0-9.]+\])+)(.*)$", l.strip())
            if not m: continue
            x = m.group(2).strip()
            if not x or CREDIT.match(x) or (" - " in x and len(lines) == 0): continue      # credits, 'title - singer'
            for st in re.findall(r"\[([0-9]+):([0-9.]+)\]", m.group(1)): lines.append([round(int(st[0]) * 60 + float(st[1]), 2), x])
        lines.sort(key=lambda a: a[0])
        if len(lines) < 8: continue
        body = "".join(x for _, x in lines)
        key = (_sjis_bad(body), "[kana:" in txt, -(SequenceMatcher(None, phon(body)[:600], ref[:600], autojunk=False).ratio() if ref else 0))
        if best is None or key < best[0]:
            best = (key, dict(hash=h["hash"], title=h["filename"], duration=h["duration"], id=k["id"], sjis_bad=key[0], sim=round(-key[2], 3), lines=lines))
    return best[1] if best else None


# ---- audio
def vocals(live, wav_path):
    out = os.path.join(CACHE, "vocals", live + ".wav")
    if os.path.exists(out): return out
    import torch, soundfile as sf, torchaudio
    from demucs.pretrained import get_model
    from demucs.apply import apply_model
    m = get_model("htdemucs"); m.eval()
    dev = "cuda" if torch.cuda.is_available() else "cpu"
    a, sr = sf.read(wav_path, dtype="float32", always_2d=True)
    x = torch.from_numpy(a.T.copy())
    if x.shape[0] == 1: x = x.repeat(2, 1)
    if sr != m.samplerate: x = torchaudio.functional.resample(x, sr, m.samplerate)
    ref = x.mean(0); mu, sd = ref.mean(), ref.std()
    with torch.no_grad():
        y = apply_model(m, ((x - mu) / sd)[None], device=dev, shifts=2, split=True, overlap=0.25)[0]
    v = (y[m.sources.index("vocals")] * sd + mu).mean(0).cpu().numpy()
    os.makedirs(os.path.dirname(out), exist_ok=True)
    sf.write(out, v, m.samplerate, subtype="FLOAT")
    return out


_model = [None]


def model():
    if _model[0] is None:
        import stable_whisper, torch
        _model[0] = stable_whisper.load_model(MODEL, device="cuda" if torch.cuda.is_available() else "cpu", download_root=WHISPER_DIR)
    return _model[0]


def transcribe(live, voc):
    out = os.path.join(CACHE, "transcript", live + ".json")
    if os.path.exists(out): return [tuple(w) for w in json.load(open(out, encoding="utf-8"))]
    # no conditioning on the previous text: a repeated call ('イエーイ!') otherwise loops over the next verse
    r = model().transcribe(voc, language="ja", word_timestamps=True, vad=False, regroup=False, verbose=None, temperature=0.0,
                           condition_on_previous_text=False)
    words = [(w.start, w.end, w.word) for s in r.segments for w in s.words]
    os.makedirs(os.path.dirname(out), exist_ok=True)
    json.dump(words, open(out, "w", encoding="utf-8"), ensure_ascii=False)
    return words


def _candidates(keys, T):
    """every place in T a line matches: [(start, end, score)], score = best rapidfuzz ratio of a key against T[p:p+n]
    (n = 0.8 / 1 / 1.2 x the key length) >= FIND_MIN, kept where it is the best within half a line"""
    from rapidfuzz import fuzz
    L = max(len(k) for k in keys)
    sc = np.zeros(len(T)); en = np.zeros(len(T), int)
    for p in range(len(T)):
        for k in keys:
            for n in sorted({int(len(k) * 0.8), len(k), int(len(k) * 1.2)}):
                if n < 2 or p + n > len(T) + n // 5: continue
                r = fuzz.ratio(k, T[p:p + n])
                if r > sc[p]: sc[p] = r; en[p] = min(len(T), p + n)
    out = []
    for p in np.nonzero(sc >= FIND_MIN)[0]:
        lo, hi = max(0, p - L // 2), min(len(T), p + L // 2 + 1)
        if sc[p] >= sc[lo:hi].max() and not (out and p - out[-1][0] <= L // 2 and out[-1][2] >= sc[p]):
            out.append((int(p), int(en[p]), float(sc[p])))
    return out


SKIP_MIN, BACK_MIN, BACK_COST, SKIP_COST = 75, 85, 40.0, 5.0


def find_lines(lines, words, alt=None):
    """lines: text lines (song order); alt: a line-parallel spelling (the wiki Romaji tab) or None. words: transcript
    [(start, end, text)]. Returns (found [(line index, transcript time, score, letter start, letter end)] in sung order,
    fillers [(letter start, first word, end word)]).
    Which lines the cut sings: the best chain of line matches (_candidates) that goes forward in the transcript, by the
    sum of matched letters (length x (score / 100)^2). Going to the next text line needs FIND_MIN; skipping text lines
    (the cut leaves a part out) needs SKIP_MIN; going back in the text (a part sung again) BACK_MIN and costs BACK_COST
    letters. The first line: FIND_MIN within the first three text lines, else SKIP_MIN.
    Fillers: transcript stretches of >= FILL_MIN letters outside every found line (the words there)."""
    T, tt, tw = phon_timed(words)
    keyed = []
    for i, x in enumerate(lines):
        keys = [k for k in {phon(x), phon(alt[i]) if alt and i < len(alt) else ""} if len(k) >= 4]
        if keys: keyed.append((i, keys))
    C = []                                       # (start, end, score, rank in keyed, line index, length)
    for r, (i, keys) in enumerate(keyed):
        L = max(len(k) for k in keys)
        C += [(p, q, sc, r, i, L) for p, q, sc in _candidates(keys, T)]
    C.sort()
    f = [None] * len(C); back = [None] * len(C)
    for c, (p, q, sc, r, i, L) in enumerate(C):
        w = L * (sc / 100.0) ** 2
        best, arg = (w if (r < 3 or sc >= SKIP_MIN) else None), None
        for d in range(c):
            pd, qd, scd, rd, idd, Ld = C[d]
            if f[d] is None or p < max(pd + Ld // 4, qd - Ld // 2): continue   # the next line starts in the last half of this one, or later
            if r == rd + 1: v = f[d] + w
            elif r > rd + 1: v = f[d] + w - SKIP_COST if sc >= SKIP_MIN else None
            else: v = f[d] + w - BACK_COST if sc >= BACK_MIN else None
            if v is not None and (best is None or v > best): best, arg = v, d
        f[c], back[c] = best, arg
    found = []
    if any(v is not None for v in f):
        c = max((c for c in range(len(C)) if f[c] is not None), key=lambda c: f[c])
        while c is not None:
            p, q, sc, r, i, L = C[c]; found.append((i, tt[min(p, len(tt) - 1)], round(sc, 1), p, q)); c = back[c]
        found.reverse()
    used = np.zeros(len(T), bool)
    for x in found: used[x[3]:x[4]] = True
    fillers, k = [], 0
    while k < len(T):
        if used[k]: k += 1; continue
        j = k
        while j < len(T) and not used[j]: j += 1
        if j - k >= FILL_MIN:
            fillers.append((k, tw[k], tw[j - 1] + 1))
        k = j
    return found, fillers


def vocal_db(voc, hop=0.01):
    """vocal stem level per 10 ms frame, dB relative to its peak"""
    import soundfile as sf
    a, sr = sf.read(voc, dtype="float32")
    if a.ndim > 1: a = a.mean(1)
    h = int(sr * hop); n = len(a) // h
    rms = np.sqrt((a[:n * h].reshape(n, h) ** 2).mean(1) + 1e-12)
    return 20 * np.log10(rms / rms.max())


def silence_snap(starts, ends, db, hop=0.01):
    """starts that sit in silence move to where the vocals come back (see step 5): (new starts, [(i, old, new)])"""
    out, moved = list(starts), []
    q = int(round(SNAP_QUIET / hop))
    for i, (s, e) in enumerate(zip(starts, ends)):
        k = int(s / hop)
        if k + q > len(db) or db[k:k + q].max() >= QUIET_DB: continue
        j = k + q
        while j < len(db) and db[j] < QUIET_DB: j += 1
        if j * hop < e - 0.1:
            out[i] = j * hop; moved.append((i, round(float(s), 2), round(j * hop, 2)))
    return out, moved


GAP_ACTIVE = 0.5    # gap lines: share of the predicted span where the vocals are above QUIET_DB
GAP_KEEP = 1.0      # gap lines: the aligned start is kept when within this (s) of the prediction, else the prediction


def _offset(anchors, kst, side):
    """offset (aligned start - text stamp) of the part next to a gap, from the 4 nearest anchors on that side: the median
    of those within 0.5 s of their median, when at least 3 of them (or all, with fewer anchors) are; else None (the text
    stamps are hand-set, +-0.3 s, and one can be off)"""
    o = [t - kst[i] for t, i in (anchors[:4] if side == "after" else anchors[-4:])]
    if len(o) < 2: return None
    m = float(np.median(o)); ok = [x for x in o if abs(x - m) <= 0.5]
    return float(np.median(ok)) if len(ok) >= min(3, len(o)) else None


def gap_lines(lines, kst, anchors, db, wav_len, hop=0.01):
    """Text lines the transcript missed (Whisper does not hear fast rap or shouted parts) before the first found line or
    between two found lines, placed from the timed text (Kugou stamps kst): anchors [(start, line index)] are the found
    lines in sung order (aligned, out of silence). A gap is filled when the part around it plays the song without a jump:
    the offset (start - stamp) of the anchors after the gap (_offset) agrees with that of the anchors before it (within
    1 s; the song's start has no anchors before it). A skipped line is placed at its stamp + that offset when this falls
    inside the gap and the vocals are active (GAP_ACTIVE) there. Not after the last found line (game cuts end with a jump
    to the outro). Returns [(predicted start, line index, span end)]."""
    out = []
    for g in range(len(anchors)):
        ib = anchors[g][1]; tb = anchors[g][0]
        ia, ta = (anchors[g - 1][1], anchors[g - 1][0]) if g else (-1, None)
        if ib - ia <= 1: continue
        ob = _offset(anchors[g:], kst, "after")
        oa = _offset(anchors[:g], kst, "before") if g else ob
        if ob is None or oa is None or abs(ob - oa) > 1.0: continue
        off = ob
        for j in range(ia + 1, ib):
            if not lines[j].strip(): continue
            p = kst[j] + off; e = min(p + 4.0, kst[j + 1] + off if j + 1 < len(kst) else p + 4.0, wav_len)
            if (ta is not None and p < ta + 0.3) or p > tb - 0.3 or p < 0 or e <= p: continue
            seg = db[int(p / hop):int(e / hop)]
            if len(seg) and (seg >= QUIET_DB).mean() >= GAP_ACTIVE: out.append((p, j, e))
    return out


def run_alignment(voc, lines, words, found, fillers, gaps, order=None):
    """align found lines, fillers and gap lines: [(kind, payload, source, start, end)] in sung order (kind 'line' with the
    line index and source = index in found, or -1 for a gap line; kind 'fill' with its text). Order: the transcript letter
    position (first pass), or `order` {('line', found index) / ('fill', filler index): time} from the first pass with the
    gap lines at their predicted times. Fillers drop the words inside a gap line's span (the transcript's garbled version)."""
    items = []
    for n, f in enumerate(found): items.append((order[("line", n)] if order else f[3], 0, "line", f[0], n))
    for p, j, e in gaps: items.append((p, 0, "line", j, -1))
    for n, (k, w0, w1) in enumerate(fillers):
        run = []
        for w in list(range(w0, w1)) + [None]:
            inside = w is not None and any(p - 0.3 <= words[w][0] < e for p, _, e in gaps)
            if w is None or inside:
                if run:
                    txt = "".join(words[x][2] for x in run).strip()
                    if len(phon(txt)) >= FILL_MIN or len(txt) >= 3:
                        key = (order[("fill", n)] + 0.01 * run[0] / max(1, w1)) if order else k + (run[0] - w0) * 1e-3
                        items.append((key, 1, "fill", txt, n))
                run = []
            else: run.append(w)
    items.sort(key=lambda it: (it[0], it[1]))
    texts = [lines[v].strip() if kind == "line" else v for _, _, kind, v, _ in items]
    segs = model().align(voc, "\n".join(texts), language="ja", original_split=True).segments
    if len(segs) != len(items): return None
    return [(kind, v, src, s.start, s.end) for (_, _, kind, v, src), s in zip(items, segs)]


LATE_FIX = 1.0      # a found line starts at its transcript time when the aligner put it this much (s) earlier


def line_starts(res, found, db):
    """the line starts of an alignment, corrected: (1) a found line the aligner started more than LATE_FIX s before the
    transcript has its first letter starts at the transcript time (the aligner pulled it over sung words the text does
    not have; the transcript's own first-word times are only ever early, after a pause, so a later transcript time is the
    sung one); (2) silence_snap. Returns (starts, ends, [(kind, line, old, new)])."""
    L = [(v, src, s, e) for kind, v, src, s, e in res if kind == "line"]
    starts, changed = [], []
    for v, src, s, e in L:
        if src >= 0 and found[src][1] - s > LATE_FIX:
            changed.append(("transcript", v, round(float(s), 2), round(float(found[src][1]), 2))); s = found[src][1]
        starts.append(s)
    ends = [max(e, s + 0.3) for (v, src, _, e), s in zip(L, starts)]
    starts, moved = silence_snap(starts, ends, db)
    changed += [("silence", L[i][0], a, b) for i, a, b in moved]
    return starts, ends, changed


def main():
    args = sys.argv[1:]
    dry, use = "--dry" in args, "--use" in args; args = [a for a in args if a not in ("--dry", "--use")]
    texts = {}
    while "--text" in args:
        k = args.index("--text"); live, _, p = args[k + 1].partition("="); texts[live] = p; del args[k:k + 2]
    rows = {r["live_id"]: r for r in csv.DictReader(open(os.path.join(NOTES, "songs.csv"), encoding="utf-8"))}
    for live in args:
        row = rows[live]; wav_len = float(row["wav_len"])
        raw_p = os.path.join(RAW, live + ".json")
        raw = json.load(open(raw_p, encoding="utf8")) if os.path.exists(raw_p) else dict(row=row, wiki=None, chosen=None, version="", candidates=[])
        wiki_ja = (raw.get("wiki") or {}).get("tabs", {}).get("ja")
        if "kugou" not in raw: raw["kugou"] = kugou(live, wiki_ja)
        kg = raw["kugou"]
        alt, kst = None, None
        if live in texts:
            lines = [l.strip() for l in open(texts[live], encoding="utf-8")]; text_src = os.path.relpath(texts[live], ROOT).replace("\\", "/")
        elif kg:
            lines = [x for _, x in kg["lines"]]; kst = [t for t, _ in kg["lines"]]; text_src = "Kugou %s lyric %s" % (kg["hash"], kg["id"])
        elif wiki_ja:
            lines = wiki_ja; text_src = "wiki Kanji tab"
            alt = raw["wiki"]["tabs"].get("romaji") if len(raw["wiki"]["tabs"].get("romaji", [])) == len(lines) else None
        else:
            print(live, "no text"); continue
        voc = vocals(live, os.path.join(ROOT, row["audio"]))
        words = transcribe(live, voc)
        db = vocal_db(voc)
        found, fillers = find_lines(lines, words, alt)
        print(live, row["name"], "| text: %s | transcript %d words | lines found %d of %d, fillers %d" % (
            text_src, len(words), len(found), sum(1 for l in lines if len(phon(l)) >= 4), len(fillers)), flush=True)
        for f in found: print("   %6.2f %5.1f  %s" % (f[1], f[2], lines[f[0]]))
        res = run_alignment(voc, lines, words, found, fillers, [])
        if res is None: print(live, "alignment failed"); continue
        gaps, gap_used = [], []
        if kst is not None:
            st, _, _ = line_starts(res, found, db)
            gaps = gap_lines(lines, kst, [(t, f[0]) for t, f in zip(st, found)], db, wav_len)
            if gaps:
                print("   gap lines from the text's stamps:", [(round(p, 2), lines[j]) for p, j, e in gaps])
                order, nl = {}, 0
                for kind, v, src, s, e in res:
                    if kind == "line": order[("line", src)] = st[nl]; nl += 1
                    else: order.setdefault(("fill", src), s)
                res2 = run_alignment(voc, lines, words, found, fillers, gaps, order)
                if res2 is None: print(live, "second alignment failed, gap lines left out"); gaps = []
                else:
                    res = res2
                    pred = {j: p for p, j, e in gaps}
                    for n, (kind, v, src, s, e) in enumerate(res):
                        if kind == "line" and src < 0:
                            keep = abs(s - pred[v]) <= GAP_KEEP
                            gap_used.append((v, round(pred[v], 2), round(float(s), 2), "aligned" if keep else "predicted"))
                            if not keep: res[n] = (kind, v, src, pred[v], max(e, pred[v] + 0.5))
                    print("   gap lines (line, predicted, aligned, used):", gap_used)
        for kind, v, src, s, e in res:
            if kind == "fill": print("          fill %6.2f-%6.2f (%s)" % (s, e, v))
        starts, ends, changed = line_starts(res, found, db)
        if changed: print("   starts changed:", changed)
        L = [(n, v) for n, (kind, v, src, s, e) in enumerate(res) if kind == "line"]
        sung_end = max(e for _, e, _ in words)      # the last line can stretch to the wav end in the alignment
        out = []
        for m, (n, v) in enumerate(L):
            out.append((starts[m], lines[v].strip()))
            e = ends[m]
            if m + 1 == len(L): e = min(e, max(sung_end, starts[m] + 2.0))
            if n + 1 < len(res) and res[n + 1][0] == "fill": e = min(e, max(res[n + 1][3], starts[m] + 0.3))
            nxt = starts[m + 1] if m + 1 < len(L) else wav_len
            if nxt - e > GAP_CLEAR: out.append((min(e + 0.3, wav_len - 0.05), ""))
        out.sort(key=lambda r: r[0])
        lrc = "\n".join("%s%s" % (fmt(t), x) for t, x in out)
        print("   timed:"); print("\n".join("     " + l for l in lrc.splitlines()), flush=True)
        if dry: continue
        old = os.path.join(RAW, "_old", live + ".json")
        if os.path.exists(raw_p) and not os.path.exists(old):
            os.makedirs(os.path.dirname(old), exist_ok=True); shutil.copy2(raw_p, old)
        if use:
            raw["chosen"] = dict(source="align", id="stable-ts %s" % MODEL, url="", title="%s (game audio; text: %s)" % (row["name"], text_src),
                                 artist="", duration=wav_len, text_sim=None, synced=lrc)
            raw["version"] = "short"
        raw["align"] = dict(text=text_src, model=MODEL, vocals="htdemucs", used=use, lrc=lrc, starts_changed=changed,
                            found=[dict(line=f[0], t=round(f[1], 2), score=f[2]) for f in found],
                            gap_lines=[dict(line=v, predicted=p, aligned=a, used=u) for v, p, a, u in gap_used],
                            items=[[kind, v if kind == "fill" else lines[v], round(s, 3), round(e, 3)] for kind, v, src, s, e in res],
                            words=[[round(s, 2), round(e, 2), w] for s, e, w in words], when=time.strftime("%Y-%m-%d %H:%M"))
        json.dump(raw, open(raw_p, "w", encoding="utf8"), ensure_ascii=False, indent=1)


if __name__ == "__main__":
    main()
