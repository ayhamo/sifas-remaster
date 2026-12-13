"""Fetch lyrics for every row of notes/lyrics/songs.csv -> notes/lyrics/raw/<live_id>.json (fetch cache, read by fit.py).
Sources:
- Love Live! wiki (love-live.fandom.com, MediaWiki API): finds the song page among Category:Lyrics by its romaji title
  (SIFAS name and the romanized kana reading), checks it with the page's Japanese title read as kana, and keeps its
  Kanji / Romaji / English lyrics tabs (unsynced, line-parallel) and the Japanese title.
- LRCLIB (lrclib.net/api/search): synced lyrics, searched by the Japanese title (and the romaji / SIFAS names); the
  candidate whose text best matches the wiki's Kanji lyrics wins (without a wiki page: exact title and a Love Live artist).
- NetEase (music.163.com public API) and YouTube (uploaded subtitles of game / TV size uploads, via yt-dlp, no video
  download) when LRCLIB has no version as long as the game wav (+-8 s).
A short version (game / TV size, length within 8 s of the game wav) is preferred; else the full version (fit.py cuts it).
One request at a time with a delay. Cached: a song with a raw file is skipped unless named on the command line.
Run: .venv/Scripts/python.exe -I -X utf8 tools/lyrics/fetch.py [live_id ...]
     .venv/Scripts/python.exe -I -X utf8 tools/lyrics/fetch.py --deep live_id ...   (extra short-version search; raw replaced only on a find)"""
import os, sys, csv, json, re, time, shutil, unicodedata
from difflib import SequenceMatcher
import requests
import pykakasi

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
RAW = os.path.join(ROOT, "notes", "lyrics", "raw")
WIKI = "https://love-live.fandom.com/api.php"
LRCLIB = "https://lrclib.net/api/search"
UA = {"User-Agent": "sifas-remaster-lyrics/1.0 (personal LRC fetcher)"}
DELAY = 0.6
KKS = pykakasi.kakasi()
S = requests.Session(); S.headers.update(UA)
_last = [0.0]


def get(url, params):
    for attempt in range(4):
        wait = DELAY - (time.time() - _last[0])
        if wait > 0: time.sleep(wait)
        _last[0] = time.time()
        try:
            r = S.get(url, params=params, timeout=30)
            if r.status_code == 200: return r.json()
            if r.status_code == 404: return None
        except (requests.RequestException, ValueError):
            pass
        time.sleep(3 * (attempt + 1))
    raise RuntimeError("request failed: %s %s" % (url, params))


def romaji(s):
    return "".join(x["hepburn"] for x in KKS.convert(s))


def hira(s):
    return "".join(x["hira"] for x in KKS.convert(s))


def norm_latin(s):
    s = unicodedata.normalize("NFKC", s).lower()
    s = re.sub(r"\(.*?\)", "", s)
    s = s.replace("ō", "ou").replace("ū", "uu").replace("ā", "aa")
    return re.sub(r"[^a-z0-9]", "", s)


def norm_kana(s):
    s = unicodedata.normalize("NFKC", s)
    s = hira(s)
    s = re.sub(r"[ー〜~・\s!！?？、。,.'’\"「」『』()（）☆★♡♪*＊…:：/／&＆-]", "", s)
    return s.lower()


def norm_text(s):
    """lyrics text for comparison: NFKC, no spaces or punctuation, lower case"""
    s = unicodedata.normalize("NFKC", s).lower()
    return re.sub(r"[\s\W_]", "", s)


def ratio(a, b):
    return SequenceMatcher(None, a, b, autojunk=False).ratio() if a and b else 0.0


# ---------------- wiki ----------------
def wiki_index():
    p = os.path.join(RAW, "_wiki_index.json")
    if os.path.exists(p): return json.load(open(p, encoding="utf8"))
    titles, cont = [], {}
    while True:
        j = get(WIKI, dict(action="query", list="categorymembers", cmtitle="Category:Lyrics", cmlimit=500, cmnamespace=0, format="json", **cont))
        titles += [m["title"] for m in j["query"]["categorymembers"]]
        if "continue" not in j: break
        cont = {"cmcontinue": j["continue"]["cmcontinue"]}
    json.dump(titles, open(p, "w", encoding="utf8"), ensure_ascii=False)
    return titles


def clean_wiki(t):
    t = re.sub(r"<ref[^>]*/>|<ref[^>]*>.*?</ref>", "", t, flags=re.S)
    t = re.sub(r"<br\s*/?>", "\n", t)
    t = re.sub(r"<[^>]+>", "", t)
    for _ in range(3): t = re.sub(r"\{\{(?:[^{}|]*\|)*([^{}|]*)\}\}", r"\1", t)
    t = re.sub(r"\[\[(?:[^\]|]*\|)?([^\]]*)\]\]", r"\1", t)
    t = t.replace("'''", "").replace("''", "")
    t = t.replace("&nbsp;", " ").replace("&amp;", "&")
    return t


def wiki_page(title):
    j = get(WIKI, dict(action="parse", page=title, prop="wikitext", format="json", formatversion=2, redirects=1))
    if not j or "parse" not in j: return None
    w = j["parse"]["wikitext"]
    # the song's own Nihongo template: the one whose romaji part matches the page title (others name albums etc.)
    page = norm_latin(j["parse"]["title"])
    ja_title, best = "", 0.0
    for m in re.finditer(r"\{\{\s*Nihongo\s*\|([^|}]*)\|([^|}]*)", w):
        r = ratio(norm_latin(clean_wiki(m.group(1))), page)
        if r > best: best, ja_title = r, clean_wiki(m.group(2)).strip()
    if best < 0.8: ja_title = ""
    artist = ""
    m = re.search(r"\|\s*Artist\s*=\s*([^\n]*)", w)
    if m: artist = clean_wiki(m.group(1)).strip()
    i = re.search(r"==\s*Lyrics\s*==", w)
    tabs = {}
    if i:
        sec = w[i.end():]
        e = re.search(r"\n==[^=]", sec)
        if e: sec = sec[:e.start()]
        for name, body in re.findall(r"(?:^|\|-\|)\s*([^=<>\n|]{2,30})=\s*<poem>(.*?)</poem>", sec, flags=re.S | re.M):
            key = norm_latin(name)
            lang = "romaji" if key.startswith(("rom", "roum")) else "ja" if key.startswith(("kanji", "japanese")) else "en" if key.startswith(("english", "translation")) else key
            lines = [l.strip() for l in clean_wiki(body).split("\n")]
            if lang not in tabs: tabs[lang] = lines
    return dict(title=j["parse"]["title"], ja_title=ja_title, artist=artist, tabs=tabs)


def find_wiki(row, index):
    keys = [norm_latin(row["name"]), norm_latin(romaji(row["pronunciation"]))]
    kana = norm_kana(row["pronunciation"])
    scored = []
    for t in index:
        nt = norm_latin(t)
        scored.append((max(ratio(k, nt) for k in keys), t))
    scored.sort(reverse=True)
    best = None
    for s, t in scored[:4]:
        if s < 0.6: break
        p = wiki_page(t)
        if not p: continue
        ks = ratio(kana, norm_kana(p["ja_title"])) if p["ja_title"] else 0
        total = max(s, ks) if ks >= 0.6 else s * 0.9
        if best is None or total > best[0]: best = (total, s, ks, p)
        if s > 0.97 and ks > 0.85: break
    if best and best[0] >= 0.8:
        return dict(score_title=round(best[1], 3), score_kana=round(best[2], 3), **best[3])
    return None


# ---------------- LRCLIB ----------------
LL_ARTISTS = ["μ's", "µ's", "muse", "aqours", "虹ヶ咲", "nijigasaki", "liella", "saint snow", "saintaqours", "printemps", "lily white",
              "bibi", "cyaron", "guilty kiss", "azalea", "diverdiva", "a・zu・na", "azuna", "qu4rtz", "r3birth", "cv.", "cv:", "（cv", "(cv",
              "高坂穂乃果", "絢瀬絵里", "南ことり", "園田海未", "星空凛", "西木野真姫", "東條希", "小泉花陽", "矢澤にこ"]


GROUP_JA = {"Nijigasaki High School Idol Club": "虹ヶ咲学園スクールアイドル同好会"}


NETEASE_SEARCH = "https://music.163.com/api/search/get"
NETEASE_LYRIC = "https://music.163.com/api/song/lyric"
SHORT_TOL = 8.0       # a version within this many seconds of the game wav counts as the short (game / TV size) version
CREDIT = re.compile(r"^\s*(作词|作曲|编曲|作詞|編曲|制作人|制作|演唱|歌|词|曲|Lyrics|Composer|Arranger|Vocal)\s*[:：]", re.I)
STAMP = re.compile(r"^(\[[0-9]+:[0-9.:]+\])+")


def clean_synced(synced):
    """keep stamped lines only, drop credit lines (NetEase '作词 : ...')"""
    out = []
    for l in synced.splitlines():
        l = l.strip()
        if not STAMP.match(l): continue
        if CREDIT.match(STAMP.sub("", l)): continue
        out.append(l)
    return "\n".join(out)


def lrclib_candidates(names, artists):
    seen, out = set(), []
    queries = [{"q": "%s %s" % (n, a)} for n in names for a in artists] + [{"track_name": n} for n in names] + [{"q": n} for n in names]
    for q in queries:
        for r in get(LRCLIB, q) or []:
            if r["id"] in seen or not r.get("syncedLyrics") or not r.get("duration"): continue
            seen.add(r["id"])
            out.append(dict(source="lrclib", id=r["id"], url="https://lrclib.net/api/get/%s" % r["id"], title=r["trackName"],
                            artist=r["artistName"], duration=float(r["duration"]), synced=clean_synced(r["syncedLyrics"])))
    return out


def base_title(t):
    return re.sub(r"[\(（\[【].*?[\)）\]】]", "", t)


def netease_candidates(names, wav, want_full):
    """NetEase songs whose base title matches; lyrics fetched for the short-length ones (and full ones when want_full)"""
    seen, out = set(), []
    tn = [t for n in names for t in (norm_kana(base_title(n)), norm_latin(base_title(n))) if t]
    for n in names[:2]:
        j = get(NETEASE_SEARCH, {"s": n, "type": 1, "limit": 30})
        for x in ((j or {}).get("result") or {}).get("songs") or []:
            if x["id"] in seen: continue
            seen.add(x["id"])
            dur = x.get("duration", 0) / 1000.0
            b = base_title(x["name"])
            sim = max([ratio(norm_kana(b), t) for t in tn] + [ratio(norm_latin(b), t) for t in tn] + [0])
            if sim < 0.8: continue
            if abs(dur - wav) > SHORT_TOL and not want_full: continue
            ly = get(NETEASE_LYRIC, {"id": x["id"], "lv": 1, "tv": -1}) or {}
            lrc = clean_synced((ly.get("lrc") or {}).get("lyric") or "")
            if len(lrc.splitlines()) < 4: continue
            out.append(dict(source="netease", id=x["id"], url="https://music.163.com/#/song?id=%s" % x["id"], title=x["name"],
                            artist=", ".join(a["name"] for a in x.get("artists", [])), duration=dur, synced=lrc))
            if len(out) >= 6: return out
    return out


def fmt_stamp(t):
    m = int(t // 60); s = t - 60 * m
    return "[%02d:%05.2f]" % (m, s)


def vtt_to_lrc(vtt, kind):
    """WebVTT cues -> LRC. kind 'main': all text of a cue; 'en': lines outside [brackets]; 'romaji': [bracketed] lines.
    A gap between cues gets an empty (clearing) stamp; the last cue's end clears too."""
    cues = []
    for blk in re.split(r"\n\s*\n", vtt.replace("\r", "")):
        m = re.search(r"(\d+):(\d+):(\d+)[.,](\d+)\s*-->\s*(\d+):(\d+):(\d+)[.,](\d+)", blk)
        if not m: continue
        g = [int(x) for x in m.groups()]
        t0 = g[0] * 3600 + g[1] * 60 + g[2] + g[3] / 1000; t1 = g[4] * 3600 + g[5] * 60 + g[6] + g[7] / 1000
        lines = [re.sub(r"<[^>]+>", "", l).strip() for l in blk[m.end():].strip().split("\n")]
        lines = [l for l in lines if l]
        if kind == "en": lines = [l for l in lines if not (l.startswith("[") and l.endswith("]"))]
        elif kind == "romaji": lines = [l[1:-1].strip() for l in lines if l.startswith("[") and l.endswith("]")]
        if lines: cues.append((t0, t1, " ".join(lines)))
    res = []
    for i, (t0, t1, x) in enumerate(cues):
        res.append(fmt_stamp(t0) + x)
        nxt = cues[i + 1][0] if i + 1 < len(cues) else None
        if nxt is None or nxt - t1 > 0.3: res.append(fmt_stamp(t1))
    return "\n".join(res)


def youtube_candidates(names, group, wav):
    """YouTube uploads of the game / TV size (length within SHORT_TOL) with uploaded (not automatic) Japanese
    subtitles; metadata and subtitle text only, no video download"""
    import yt_dlp
    o = dict(quiet=True, no_warnings=True, skip_download=True, noplaylist=True, cachedir=False)
    out, seen, hits = [], set(), []
    name = names[0] if names else ""
    with yt_dlp.YoutubeDL(dict(o, extract_flat=True)) as y:
        for q in ("%s %s ゲームサイズ" % (name, group), "%s TVサイズ 歌詞" % name, "%s スクスタ 歌詞" % name):
            time.sleep(DELAY)
            try: r = y.extract_info("ytsearch10:" + q, download=False)
            except Exception: continue
            for e in r.get("entries") or []:
                if not e.get("id") or e["id"] in seen or not e.get("duration"): continue
                seen.add(e["id"])
                if abs(e["duration"] - wav) <= SHORT_TOL: hits.append(e)
    with yt_dlp.YoutubeDL(o) as y:
        for e in hits[:8]:
            time.sleep(DELAY)
            try: info = y.extract_info("https://www.youtube.com/watch?v=" + e["id"], download=False)
            except Exception: continue
            subs = info.get("subtitles") or {}
            ja = next((k for k in subs if k.startswith("ja")), None)
            if not ja: continue

            def text(k):
                f = next((x for x in subs[k] if x.get("ext") == "vtt"), None)
                if not f: return ""
                time.sleep(DELAY)
                try: return S.get(f["url"], timeout=30).text
                except requests.RequestException: return ""
            lrc = vtt_to_lrc(text(ja), "main")
            if len(lrc.splitlines()) < 4: continue
            c = dict(source="youtube", id=info["id"], url="https://www.youtube.com/watch?v=" + info["id"], title=info.get("title", ""),
                     artist=info.get("channel", ""), duration=float(info.get("duration") or 0), synced=lrc)
            en = next((k for k in subs if k.startswith("en")), None)
            if en:
                ven = text(en)
                e_l = vtt_to_lrc(ven, "en"); r_l = vtt_to_lrc(ven, "romaji")
                if len(e_l.splitlines()) >= 4: c["synced_en"] = e_l
                if len(r_l.splitlines()) >= 4: c["synced_romaji"] = r_l
            out.append(c)
    return out


def lrc_text(synced):
    return "\n".join(STAMP.sub("", l).strip() for l in synced.splitlines())


def score(cands, names, wiki):
    ref = norm_text("\n".join(wiki["tabs"].get("ja", []))) if wiki else ""
    ref_ro = norm_text("\n".join(wiki["tabs"].get("romaji", []))) if wiki else ""
    tnames = [t for n in names for t in (norm_kana(base_title(n)), norm_latin(base_title(n))) if t]
    for c in cands:
        if "ok" in c: continue
        txt = norm_text(lrc_text(c["synced"]))
        b = base_title(c["title"])
        c["title_sim"] = round(max([ratio(norm_kana(b), t) for t in tnames] + [ratio(norm_latin(b), t) for t in tnames] + [0]), 3)
        # the opening 300 characters: a short version starts like the full one
        c["text_sim"] = round(max(ratio(txt[:300], ref[:300]), ratio(txt[:300], ref_ro[:300])), 3) if (ref or ref_ro) else None
        c["ll_artist"] = any(a in c["artist"].lower() for a in LL_ARTISTS)
        c["ok"] = (c["text_sim"] >= 0.45) if c["text_sim"] is not None else (c["title_sim"] >= 0.9 and c["ll_artist"])
    return cands


def choose(cands, wav):
    ok = [c for c in cands if c["ok"]]
    short = [c for c in ok if abs(c["duration"] - wav) <= SHORT_TOL]
    if short:
        order = {"lrclib": 0, "netease": 1, "youtube": 2}
        # closest length (whole seconds), then text match, then source order
        short.sort(key=lambda c: (round(abs(c["duration"] - wav)), -(c["text_sim"] or 0), order[c["source"]]))
        return short[0], "short"
    full = [c for c in ok if c["duration"] > wav + SHORT_TOL]
    if full:
        top = max((c["text_sim"] or 0) for c in full)
        near = [c for c in full if (c["text_sim"] or 0) >= top - 0.05]
        near.sort(key=lambda c: (c["source"] == "lrclib", c["ll_artist"], c["title_sim"], c["duration"]), reverse=True)
        return near[0], "full"
    return None, ""


def fetch_song(row, wiki):
    wav = float(row["wav_len"])
    names = ([wiki["ja_title"], wiki["title"]] if wiki else []) + [row["name"]]
    names = list(dict.fromkeys(n for n in names if n))
    artists = [row["unit"], row["group"], GROUP_JA.get(row["group"], "")]
    if wiki and wiki.get("artist"): artists.append(wiki["artist"].replace("’", "'"))
    artists = list(dict.fromkeys(a for a in artists if a))
    cands = score(lrclib_candidates(names, artists), names, wiki)
    best, kind = choose(cands, wav)
    if kind != "short":
        cands += netease_candidates(names, wav, want_full=best is None)
        best, kind = choose(score(cands, names, wiki), wav)
    if kind != "short":
        cands += youtube_candidates(names, GROUP_JA.get(row["group"], row["group"]), wav)
        best, kind = choose(score(cands, names, wiki), wav)
    return best, kind, cands


SHORT_WORDS = ["TVサイズ", "ゲームサイズ", "TV size", "game size", "short ver"]


def deep_short(row, wiki):
    """--deep: extra searches for a short (game / TV size) version only: every title variant with size words on LRCLIB,
    NetEase and YouTube (more results checked). Returns (best, kind, candidates) like fetch_song, kind 'short' or ''."""
    wav = float(row["wav_len"])
    names = ([wiki["ja_title"], wiki["title"]] if wiki else []) + [row["name"]]
    names = list(dict.fromkeys(n for n in names if n))
    cands, seen = [], set()
    for n in names:
        for w in SHORT_WORDS[:3]:
            for r in get(LRCLIB, {"q": "%s %s" % (n, w)}) or []:
                if r["id"] in seen or not r.get("syncedLyrics") or not r.get("duration"): continue
                seen.add(r["id"])
                cands.append(dict(source="lrclib", id=r["id"], url="https://lrclib.net/api/get/%s" % r["id"], title=r["trackName"],
                                  artist=r["artistName"], duration=float(r["duration"]), synced=clean_synced(r["syncedLyrics"])))
    # NetEase: every name and the first name with size words (netease_candidates searches the first two of its list)
    for chunk in [names[i:i + 2] for i in range(0, len(names), 2)] + [["%s %s" % (names[0], w) for w in SHORT_WORDS[:2]]]:
        for c in netease_candidates(chunk + [x for x in names if x not in chunk], wav, want_full=False):
            if ("netease", c["id"]) not in seen: seen.add(("netease", c["id"])); cands.append(c)
    import yt_dlp
    o = dict(quiet=True, no_warnings=True, skip_download=True, noplaylist=True, cachedir=False)
    hits = []
    grp = GROUP_JA.get(row["group"], row["group"])
    queries = ["%s %s" % (n, w) for n in names for w in ("ゲームサイズ", "TVサイズ 歌詞", "game size lyrics", "SIFAS lyrics", "スクスタ 歌詞")]
    queries.append("%s %s 歌詞" % (names[0], grp))
    with yt_dlp.YoutubeDL(dict(o, extract_flat=True)) as y:
        for q in queries:
            time.sleep(DELAY)
            try: r = y.extract_info("ytsearch20:" + q, download=False)
            except Exception: continue
            for e in r.get("entries") or []:
                if not e.get("id") or ("yt", e["id"]) in seen or not e.get("duration"): continue
                seen.add(("yt", e["id"]))
                if abs(e["duration"] - wav) <= SHORT_TOL: hits.append(e)
    if hits:
        # reuse youtube_candidates' subtitle reader on these ids
        cands += _yt_subs([e["id"] for e in hits[:20]])
    best, kind = choose(score(cands, names, wiki), wav)
    return (best, kind, cands) if kind == "short" else (None, "", cands)


def _yt_subs(ids):
    import yt_dlp
    o = dict(quiet=True, no_warnings=True, skip_download=True, noplaylist=True, cachedir=False)
    out = []
    with yt_dlp.YoutubeDL(o) as y:
        for vid in ids:
            time.sleep(DELAY)
            try: info = y.extract_info("https://www.youtube.com/watch?v=" + vid, download=False)
            except Exception: continue
            subs = info.get("subtitles") or {}
            ja = next((k for k in subs if k.startswith("ja")), None)
            if not ja: continue

            def text(k):
                f = next((x for x in subs[k] if x.get("ext") == "vtt"), None)
                if not f: return ""
                time.sleep(DELAY)
                try: return S.get(f["url"], timeout=30).text
                except requests.RequestException: return ""
            lrc = vtt_to_lrc(text(ja), "main")
            if len(lrc.splitlines()) < 4: continue
            c = dict(source="youtube", id=info["id"], url="https://www.youtube.com/watch?v=" + info["id"], title=info.get("title", ""),
                     artist=info.get("channel", ""), duration=float(info.get("duration") or 0), synced=lrc)
            en = next((k for k in subs if k.startswith("en")), None)
            if en:
                ven = text(en)
                e_l = vtt_to_lrc(ven, "en"); r_l = vtt_to_lrc(ven, "romaji")
                if len(e_l.splitlines()) >= 4: c["synced_en"] = e_l
                if len(r_l.splitlines()) >= 4: c["synced_romaji"] = r_l
            out.append(c)
    return out


def main():
    rows = list(csv.DictReader(open(os.path.join(ROOT, "notes", "lyrics", "songs.csv"), encoding="utf-8")))
    deep = "--deep" in sys.argv
    want = set(a for a in sys.argv[1:] if a != "--deep")
    if deep:
        # deep search for a short version; the cached raw file is replaced only when one is found
        os.makedirs(RAW, exist_ok=True)
        index = wiki_index()
        for r in [r for r in rows if r["live_id"] in want]:
            dst = os.path.join(RAW, r["live_id"] + ".json")
            wiki = find_wiki(r, index)
            best, kind, cands = deep_short(r, wiki)
            if best:
                # keep the old file for a rollback (raw/ is not in git); the caller compares and deletes _old
                old = os.path.join(RAW, "_old", r["live_id"] + ".json")
                if os.path.exists(dst) and not os.path.exists(old):
                    os.makedirs(os.path.dirname(old), exist_ok=True)
                    shutil.copy2(dst, old)
                json.dump(dict(row=r, wiki=wiki, chosen=best, version=kind,
                               candidates=[{k: v for k, v in c.items() if not k.startswith("synced")} for c in cands],
                               fetched=time.strftime("%Y-%m-%d %H:%M") + " (deep)"), open(dst, "w", encoding="utf8"), ensure_ascii=False, indent=1)
            print(r["live_id"], r["name"], "| wav %.1f" % float(r["wav_len"]), "| deep:",
                  best and (best["source"], best["id"], best["title"], round(best["duration"], 1), best["text_sim"]) or "no short version (raw kept)",
                  "of", len(cands), flush=True)
        return
    if want: rows = [r for r in rows if r["live_id"] in want]
    os.makedirs(RAW, exist_ok=True)
    index = wiki_index()
    for r in rows:
        dst = os.path.join(RAW, r["live_id"] + ".json")
        if os.path.exists(dst) and not want: continue
        wiki = find_wiki(r, index)
        best, kind, cands = fetch_song(r, wiki)
        json.dump(dict(row=r, wiki=wiki, chosen=best, version=kind,
                       candidates=[{k: v for k, v in c.items() if not k.startswith("synced")} for c in cands],
                       fetched=time.strftime("%Y-%m-%d %H:%M")), open(dst, "w", encoding="utf8"), ensure_ascii=False, indent=1)
        print(r["live_id"], r["name"], "| wav %.1f" % float(r["wav_len"]), "| wiki:", wiki and wiki["title"],
              "| %s:" % (kind or "NONE"), best and (best["source"], best["id"], best["title"], round(best["duration"], 1), best["text_sim"]),
              "of", len(cands), flush=True)


if __name__ == "__main__":
    main()
