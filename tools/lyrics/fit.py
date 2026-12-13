"""Write unity/Build/library/lyrics/<live_id> <title>.<lang>.lrc (lrc_common.lrc_path) from the fetched lyrics (notes/lyrics/raw/<live>.json, fetch.py).
- 'short' version (game / TV size, length within 8 s of the game wav): its timing is used as it is.
- 'full' version: the game cut usually is the song's first part with an earlier end, so the lines after the game wav's
  end are dropped and a clear stamp ends the last line at the wav end. Game cuts that skip a verse and jump to the last
  chorus show the wrong text after the jump; such songs are flagged 'full (cut at end)' in fit.csv and the report.
- Shift: where an arcade lip track exists (unity/Build/Arcade/<live>/face_*.txt, MV clock), one constant shift (-6..+6 s)
  that puts the line starts on the lip phrase starts is applied when it is clear (ACCEPT_MIN / ACCEPT_MARGIN); the
  game intro is often a little longer or shorter than the source's. Without a lip track the stamps are not shifted.
- Romaji / English: from the Love Live wiki tabs (line-parallel with the wiki Kanji tab), stamped from the Japanese lines
  by a character alignment of the wiki Kanji text with the LRC text (positions inside a line interpolate to the next
  stamp); the YouTube upload's own subtitles only when the wiki has no such tab.
Outputs: the LRC files, notes/lyrics/sources.csv (one row per file), notes/lyrics/fit.csv (one row per song).
No audio analysis. Run: .venv/Scripts/python.exe -I -X utf8 tools/lyrics/fit.py [live_id ...]"""
import os, sys, csv, json, re, unicodedata
from difflib import SequenceMatcher
sys.path.insert(0, os.path.dirname(__file__))
import numpy as np
from lrc_common import (ROOT, LYRICS_DIR, lrc_path, lrc_files, fmt, lip_shift, lip_track, lip_onsets, sifas_onsets, near, seg_fit, seg_apply,
                        seg_heldout, SEG_MINLINES)

RAW = os.path.join(ROOT, "notes", "lyrics", "raw")
NOTES = os.path.join(ROOT, "notes", "lyrics")
FIT_FIELDS = ["live_id", "kind", "name", "wav_len", "status", "version", "source", "source_id", "source_duration", "shift",
              "lip_before", "lip_after", "fit", "segments", "heldout", "sifas_before", "sifas_after", "langs", "en_romaji_from",
              "wiki_cover", "note"]
# a lip-track shift is applied only when clear: best share >= 0.45 and >= 0.15 above the best share more than 1 s away
ACCEPT_MIN, ACCEPT_MARGIN = 0.45, 0.15
# choose_segments (2026-11-29): held-out share needed, gain over the current timing (K=1), extra gain for a jump (K=2),
# and the largest drop on the independent SIFAS lip sync that is tolerated. Picked on the 115 songs with an arcade lip
# track: of the changed songs that have a SIFAS lip track too, 6 of 7 rose on it by > 0.1 and one fell (now refused).
SEG_ACCEPT, SEG_GAIN1, SEG_GAIN2, SIFAS_DROP = 0.40, 0.10, 0.08, 0.05
# or, where the held-out test is not clear: the SIFAS share of the arcade fit reaches SIFAS_ACCEPT and gains SIFAS_GAIN
# (a correct file scores about 0.42 on SIFAS phrase starts, the same lines +-1.5 s about 0.10)
SIFAS_ACCEPT, SIFAS_GAIN = 0.40, 0.15
# SIFAS songs without an arcade lip track: fitted on the SIFAS lip sync, held-out share >= SIFAS_FIT_ACCEPT and
# >= the current share + SIFAS_FIT_GAIN
SIFAS_FIT_ACCEPT, SIFAS_FIT_GAIN = 0.40, 0.12


def parse_src(synced):
    out = []
    for l in synced.splitlines():
        s = l.strip(); st = []
        while True:
            m = re.match(r"^\[([0-9]+):([0-9]{1,2}(?:[.:][0-9]{1,3})?)\]", s)
            if not m: break
            st.append(float(m.group(1)) * 60 + float(m.group(2).replace(":", "."))); s = s[m.end():]
        for t in st: out.append((t, s.strip()))
    out.sort(key=lambda x: x[0])
    return out


def is_japanese(text):
    return len(re.findall(r"[぀-ヿ一-鿿]", text)) > 0.15 * max(1, len(re.sub(r"\s", "", text)))


def norm_chars(s):
    s = unicodedata.normalize("NFKC", s).lower()
    return re.sub(r"[\s\W_]", "", s)


def parallel(ja, other):
    """pairs (index in ja, text) of a wiki tab that is line-parallel with the Kanji tab: same lines; else same non-empty
    lines; else stanza by stanza (blank-line separated) where a stanza has the same number of lines. None if unusable."""
    ja = [x.strip() for x in ja]; other = [x.strip() for x in other]
    if len(ja) == len(other): return list(enumerate(other))
    jn = [i for i, x in enumerate(ja) if x]; on = [x for x in other if x]
    if len(jn) == len(on): return list(zip(jn, on))
    def stanzas(lines):
        out, cur = [], []
        for i, x in enumerate(lines):
            if x: cur.append((i, x))
            elif cur: out.append(cur); cur = []
        if cur: out.append(cur)
        return out
    sj, so = stanzas(ja), stanzas(other)
    if len(sj) != len(so): return None
    pairs = []
    for a, b in zip(sj, so):
        if len(a) == len(b): pairs += [(i, y) for (i, _), (_, y) in zip(a, b)]
    return pairs if len(pairs) >= 0.7 * len(jn) else None


def map_wiki(ja_lines, tab_ja, tabs_other):
    """ja_lines: [(time, text)] game-timed Japanese lines incl. clears. Returns {lang: [(time, text)]} for romaji/en,
    stamped from the character alignment of the wiki Kanji tab with the LRC text."""
    txt_lines = [(t, x) for t, x in ja_lines if x]
    if not txt_lines: return {}, 0.0
    a_chars, a_pos = [], []      # LRC chars -> (line index, char index in normalized line)
    for li, (t, x) in enumerate(txt_lines):
        n = norm_chars(x)
        for ci, ch in enumerate(n): a_chars.append(ch); a_pos.append((li, ci, len(n)))
    b_chars, b_line = [], []
    for wi, x in enumerate(tab_ja):
        for ch in norm_chars(x): b_chars.append(ch); b_line.append(wi)
    sm = SequenceMatcher(None, "".join(b_chars), "".join(a_chars), autojunk=False)
    b2a = {}
    for blk in sm.get_matching_blocks():
        for k in range(blk.size): b2a[blk.a + k] = blk.b + k
    # times of every lyric line of the whole game cut, including clears, to find the next stamp after a text line
    all_t = [t for t, _ in ja_lines]
    stamps = {}
    first_char = {}
    for bi, wl in enumerate(b_line): first_char.setdefault(wl, []).append(bi)
    covered = set()
    for wl, idxs in first_char.items():
        hit = [b2a[i] for i in idxs if i in b2a]
        if len(hit) < max(1, 0.5 * len(idxs)): continue
        li, ci, ln = a_pos[hit[0]]
        covered.update(a_pos[h][0] for h in hit)
        t = txt_lines[li][0]
        nxt = [u for u in all_t if u > t + 1e-6]
        if ci > 0 and nxt: t = t + (nxt[0] - t) * ci / max(1, ln)
        stamps[wl] = round(t, 2)
    out = {}
    for lang, lines in tabs_other.items():
        pairs = parallel(tab_ja, lines)
        if pairs is None: continue
        res = [(stamps[i], x) for i, x in pairs if i in stamps and x]
        # clears: same as the Japanese clear stamps
        res += [(t, "") for t, x in ja_lines if not x]
        res.sort(key=lambda r: (r[0], r[1] == ""))
        dedup = []
        for r in res:
            if dedup and abs(dedup[-1][0] - r[0]) < 1e-3 and r[1] == "": continue
            dedup.append(r)
        out[lang] = dedup
    return out, len(covered) / len(txt_lines)   # share of the game cut's Japanese lines the wiki text covers


def write_lrc(path, lines, offset_ms=0, header=None):
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        for k, v in (header or {}).items(): f.write("[%s:%s]\n" % (k, v))
        if offset_ms: f.write("[offset:%+d]\n" % offset_ms)
        for t, x in lines: f.write("%s%s\n" % (fmt(t), x))


def cut(lines, wav_len):
    """lines [(t, text)] -> the ones the game wav plays: stamps in [0, wav_len - 0.3); a clear stamp at the wav end when
    the last kept line is text (the full version continues past the cut)"""
    keep = [(max(0.0, t), x) for t, x in lines if t < wav_len - 0.3]
    # lines before 0 (YouTube lead-in can make none; LRC stamps cannot be negative) are already clamped
    while keep and not keep[0][1]: keep.pop(0)
    out = []
    for t, x in keep:
        if not x and out and not out[-1][1]: continue
        out.append((t, x))
    while out and not out[-1][1] and len(out) > 1 and not out[-2][1]: out.pop()
    if out and out[-1][1]:
        dropped = len(keep) < len(lines)
        if dropped: out.append((wav_len - 0.05, ""))
    return out


def choose_segments(src, live, wav_len, cur, rec):
    """Re-time from the arcade lip track when it clearly helps (lrc_common.seg_fit): one constant offset over the whole
    cut (K=1), or two parts where the game cut skips a part of the source (K=2: [0, b) at o1, [b, end) at o2 <= o1 - 2 s).
    Chosen by the HELD-OUT share (fit on half the lines, scored on the other half): K=1 replaces the current timing when
    it reaches SEG_ACCEPT and beats the current share by SEG_GAIN1; K=2 when it reaches SEG_ACCEPT and beats the best so
    far by SEG_GAIN2. Where the SIFAS MV's own lip sync exists (sifas_lip.json, independent of the arcade track), a
    change that lowers its share by more than SIFAS_DROP is not taken. Returns the segments or None (keep `cur`)."""
    clips = lip_track(live); S = sifas_onsets(live)
    if not clips and S is None: return None
    tl = []
    for a, x in src:
        if x and not (tl and abs(tl[-1][0] - a) < 1e-3): tl.append((a, x))
    if len(tl) < 2 * SEG_MINLINES: return None
    t = np.array([a for a, _ in tl])
    def sc(lines, on):
        st = [a for a, x in lines if x and a < wav_len - 0.3]
        return near(st, on, 0.5) if st and on is not None else None
    if not clips:
        # SIFAS songs without an arcade lip track: fit on the SIFAS lip sync itself, held-out only (checked on the 55
        # songs that have both tracks: the changes this rule makes raised the arcade share in 8 of 11, lowered it in none)
        fits = seg_fit(t, S, wav_len); s0 = sc(cur, S); best = ("current", None, s0)
        for K in (1, 2):
            if K not in fits: continue
            h = seg_heldout(t, S, wav_len, K, tl)
            if h is not None and h >= SIFAS_FIT_ACCEPT and h >= best[2] + (SIFAS_FIT_GAIN if best[0] == "current" else SEG_GAIN2):
                best = (K, fits[K][1], h)
        rec["sifas_before"] = round(s0, 3) if s0 is not None else ""
        if best[0] == "current": rec["sifas_after"] = rec["sifas_before"]; return None
        rec["fit"] = "SIFAS lip, %s; accepted by held-out" % ("one offset" if best[0] == 1 else "two parts (the game cut skips a part)")
        rec["segments"] = " ".join("%.1f-%.1f@%+.2f" % s for s in best[1]); rec["heldout"] = round(best[2], 3)
        rec["sifas_after"] = round(sc(seg_apply(tl, best[1], wav_len), S), 3); rec["shift"] = ""
        return best[1]
    A = lip_onsets(clips)
    fits = seg_fit(t, A, wav_len)
    cand = [("current", None, sc(cur, A), sc(cur, S))]
    for K in (1, 2):
        if K not in fits: continue
        pl = seg_apply(tl, fits[K][1], wav_len)
        cand.append((K, fits[K][1], seg_heldout(t, A, wav_len, K, tl), sc(pl, S)))
    best = cand[0]; s0 = cand[0][3]; by = ""
    for c in cand[1:]:
        if c[2] is None or c[2] < SEG_ACCEPT: continue
        if c[2] < best[2] + (SEG_GAIN1 if best[0] == "current" else SEG_GAIN2): continue
        if s0 is not None and c[3] is not None and c[3] < s0 - SIFAS_DROP: continue
        best = c; by = "held-out"
    if best[0] == "current" and s0 is not None:
        # the arcade fit, confirmed on the SIFAS lip sync it was not fitted on (the best of K=1 / K=2 there)
        ok = [c for c in cand[1:] if c[3] is not None and c[3] >= SIFAS_ACCEPT and c[3] >= s0 + SIFAS_GAIN]
        if ok: best = max(ok, key=lambda c: (c[3], -c[0])); by = "SIFAS lip sync"
    rec["sifas_before"] = round(s0, 3) if s0 is not None else ""
    if best[0] == "current":
        rec["sifas_after"] = rec["sifas_before"]; return None
    rec["fit"] = "arcade lip, %s; accepted by %s" % ("one offset" if best[0] == 1 else "two parts (the game cut skips a part)", by)
    rec["segments"] = " ".join("%.1f-%.1f@%+.2f" % s for s in best[1])
    rec["heldout"] = round(best[2], 3) if best[2] is not None else ""; rec["sifas_after"] = round(best[3], 3) if best[3] is not None else ""
    rec["shift"] = ""
    return best[1]


def main():
    rows = list(csv.DictReader(open(os.path.join(NOTES, "songs.csv"), encoding="utf-8")))
    want = set(sys.argv[1:])
    if want: rows = [r for r in rows if r["live_id"] in want]
    fit_path, src_path = os.path.join(NOTES, "fit.csv"), os.path.join(NOTES, "sources.csv")
    fits = {r["live_id"]: r for r in csv.DictReader(open(fit_path, encoding="utf-8"))} if os.path.exists(fit_path) and want else {}
    srcs = [r for r in csv.DictReader(open(src_path, encoding="utf-8"))] if os.path.exists(src_path) and want else []
    for r in rows:
        live = r["live_id"]
        srcs = [s for s in srcs if s["live_id"] != live]
        for lang in ("ja", "romaji", "en"):   # both name forms (lrc_common.lrc_path: "<live> <title>.<lang>.lrc")
            for p in lrc_files(live).get(lang, []): os.remove(p)
        wav_len = float(r["wav_len"])
        rec = dict(live_id=live, kind=r["kind"], name=r["name"], wav_len=r["wav_len"], status="", version="", source="", source_id="",
                   source_duration="", shift="", lip_before="", lip_after="", fit="", segments="", heldout="", sifas_before="",
                   sifas_after="", langs="", en_romaji_from="", wiki_cover="", note="")
        fits[live] = rec
        raw_p = os.path.join(RAW, live + ".json")
        if not os.path.exists(raw_p): rec["status"] = "not fetched"; continue
        raw = json.load(open(raw_p, encoding="utf8"))
        c, wiki = raw.get("chosen"), raw.get("wiki")
        if not c:
            rec["status"] = "missing"
            rec["note"] = "no synced lyrics found (wiki has unsynced text)" if wiki and wiki.get("tabs") else "no lyrics found"
            if raw.get("align") and raw["align"].get("not_used"): rec["note"] = raw["align"]["not_used"]   # align.py result left out
            continue
        rec.update(version="short" if raw["version"] == "short" else "full (cut at end)", source=c["source"], source_id=c["id"],
                   source_duration=round(c["duration"], 2))
        src = parse_src(c["synced"])
        lang0 = "ja" if is_japanese("\n".join(x for _, x in src)) else "romaji"
        # constant shift from the arcade lip track (the game intro is longer / shorter than the source's)
        shift = 0.0
        ls = lip_shift([t for t, x in src if x and t < wav_len + 6], live)
        if ls:
            o, before, after, far = ls
            rec["lip_before"], rec["lip_after"] = round(before, 3), round(after, 3)
            if after >= ACCEPT_MIN and after - far >= ACCEPT_MARGIN and abs(o) >= 0.1: shift = o
            elif after - before >= 0.15: rec["note"] = "lip track suggests %+.2f s, not clear enough to apply" % o
        rec["shift"] = shift
        sh = lambda ls: [(t + shift, x) for t, x in ls]
        segs = choose_segments(src, live, wav_len, cut(sh(src), wav_len), rec)
        if segs: sh = lambda ls: seg_apply(ls, segs, wav_len)
        out = {lang0: cut(sh(src), wav_len)}
        # YouTube English / romaji subtitles only without wiki tabs (uploads often mix romaji into the English lines)
        has_wiki = bool(wiki and wiki.get("tabs", {}).get("ja"))
        if c.get("synced_en") and not (has_wiki and "en" in wiki["tabs"]): out["en"] = cut(sh(parse_src(c["synced_en"])), wav_len)
        if c.get("synced_romaji") and lang0 != "romaji" and not (has_wiki and "romaji" in wiki["tabs"]):
            out["romaji"] = cut(sh(parse_src(c["synced_romaji"])), wav_len)
        if out.get("en") or out.get("romaji"): rec["en_romaji_from"] = "youtube subtitles"
        if wiki and wiki.get("tabs") and lang0 == "ja" and "ja" in wiki["tabs"]:
            others = {k: v for k, v in wiki["tabs"].items() if k in ("romaji", "en") and k not in out}
            if others:
                mapped, cov = map_wiki(out["ja"], wiki["tabs"]["ja"], others)
                rec["wiki_cover"] = round(cov, 3)
                for k, v in mapped.items():
                    if any(x for _, x in v):
                        out[k] = v
                        rec["en_romaji_from"] = (rec["en_romaji_from"] + ", " if rec["en_romaji_from"] else "") + "wiki " + k
        written = []
        for lang, ls in out.items():
            if not any(x for _, x in ls): continue
            p = lrc_path(live, lang)
            write_lrc(p, ls)
            written.append(lang)
            from_wiki = lang != lang0 and not (c["source"] == "youtube" and c.get("synced_" + lang))
            if from_wiki:
                srcs.append(dict(live_id=live, lang=lang, file=os.path.basename(p), source="love-live.fandom.com", source_id=wiki["title"],
                                 url="https://love-live.fandom.com/wiki/" + wiki["title"].replace(" ", "_"), source_title=wiki["title"],
                                 source_duration="", version=rec["version"],
                                 timing="from %s (%s %s) by text alignment" % (os.path.basename(lrc_path(live, lang0)), c["source"], c["id"])))
            else:
                srcs.append(dict(live_id=live, lang=lang, file=os.path.basename(p), source=c["source"], source_id=c["id"], url=c["url"],
                                 source_title=c["title"], source_duration=round(c["duration"], 2), version=rec["version"],
                                 timing="source stamps" + (", arcade lip fit %s" % rec["segments"] if segs else (" %+.2f s (lip track)" % shift if shift else "")) + ("" if rec["version"] == "short" else ", lines after the wav end dropped")))
        rec["langs"] = ",".join(sorted(written, key=lambda l: ("ja", "romaji", "en").index(l) if l in ("ja", "romaji", "en") else 9))
        rec["status"] = "written" if written else "empty after cut"
        print(live, r["name"], "|", rec["version"], c["source"], round(c["duration"], 1), "vs wav %.1f" % wav_len, "| shift %+.2f" % shift,
              "lip %s -> %s" % (rec["lip_before"], rec["lip_after"]), "|", rec["langs"], rec["note"], flush=True)
    with open(fit_path, "w", newline="", encoding="utf-8") as f:
        w = csv.DictWriter(f, fieldnames=FIT_FIELDS, extrasaction="ignore", restval=""); w.writeheader()
        for k in sorted(fits, key=int): w.writerow(fits[k])
    with open(src_path, "w", newline="", encoding="utf-8") as f:
        w = csv.DictWriter(f, fieldnames=["live_id", "lang", "file", "source", "source_id", "url", "source_title", "source_duration", "version", "timing"], extrasaction="ignore", restval="")
        w.writeheader()
        for s in sorted(srcs, key=lambda s: (int(s["live_id"]), s["lang"])): w.writerow(s)


if __name__ == "__main__":
    main()
