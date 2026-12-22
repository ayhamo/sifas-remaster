"""StaticTextLocalizer.textId -> English text  =>  library/ui/data/static_text.json

How the game resolves it (libil2cpp.so, re/dump/dump.cs; Global build):
  LLAS.Components.UI.StaticTextLocalizer  (TypeDefIndex 15572)
      fields: textGUID @0x18, textId @0x20, textView @0x28
      Awake() 0x2387E68 -> SetText() 0x2387C34
  SetText() 0x2387C34: ldr x0,[this+0x18]; ldp x1,..,[this+0x20]
      -> LLAS.DM.StaticTextDM.GetLocalizedText(textGUID, textId)  0x2636660  (TypeDefIndex 8097)
      -> ProductTextView.set_Text  0x2F209AC
  StaticTextDM.GetLocalizedText 0x2636660: mov x2,xzr; b 0x256EA2C
      -> DotUnder.Dic.GetStaticText(textGUID, textId)  0x256EA2C  (TypeDefIndex 17853)
  Dic.GetStaticText 0x256EA2C:
      Sqlite.GetDb(<dict db name>) 0x2164D30
      Sqlite.Prepare(db, sql) 0x2165D4C, sql literal (global-metadata.dat):
          "SELECT message FROM static_text WHERE textid = ? AND guid = ?"
      Sqlite.BindString(stmt, 1, textId) / BindString(stmt, 2, textGUID)  0x2165130
      Dic.GetString(stmt) 0x256E1CC; null -> exception "result is null"
  So it is NOT a hash and NOT m_dictionary: it is a direct lookup in table
  `static_text(textid, guid, message)` of the "s" dictionary, dictionary_en_s.db
  (elichika dictionary.go also skips "s" because it "has different structure").
  The table is checked at run time below.

Input:  library/ui/export/*.json (Text comps with numeric key + the StaticTextLocalizer
        Script comps' raw {textId, textGUID}), data/db/dictionary_en_s.db
        (arina999999997/harasho @aafc7d70, db/gl/dictionary_en_s.db).
Output: library/ui/data/static_text.json  {"<textId>": "<English text>"}

Run: MSYS_NO_PATHCONV=1 docker run --rm -v (__import__("os").environ["SIFAS_DEV"] + r"/vendor/sifas-mv-poc:/work") -w /work \
         python:3.12-slim python scripts/statictext.py
"""
import glob
import json
import os
import sqlite3
import sys

W = os.environ.get("W", "/work")
DB = sys.argv[1] if len(sys.argv) > 1 else f"{W}/data/db/dictionary_en_s.db"
OUT = f"{W}/library/ui/data/static_text.json"
EXAMPLES = ["1231865400", "795986826", "1820746902", "4873949135831627112"]


def walk(o):
    if isinstance(o, dict):
        yield o
        for v in o.values():
            yield from walk(v)
    elif isinstance(o, list):
        for v in o:
            yield from walk(v)


ids = set()                 # numeric Text keys (StaticTextLocalizer.textId)
guids = {}                  # textId -> set of textGUIDs seen on the localisers
for f in sorted(glob.glob(f"{W}/library/ui/export/*.json")):
    for d in walk(json.load(open(f, encoding="utf-8"))):
        if d.get("t") == "Text" and isinstance(d.get("key"), str) and d["key"].isdigit():
            ids.add(d["key"])
        if d.get("t") == "Script" and str(d.get("class", "")).endswith("StaticTextLocalizer"):
            r = d.get("raw") or {}
            if r.get("textId"):
                guids.setdefault(r["textId"], set()).add(r.get("textGUID") or "")

if not os.path.exists(DB):
    sys.exit(f"missing {DB}: get db/gl/dictionary_en_s.db from arina999999997/harasho (commit aafc7d70)")
db = sqlite3.connect(f"file:{DB}?mode=ro", uri=True)
cols = [r[1] for r in db.execute("PRAGMA table_info(static_text)")]
assert {"textid", "guid", "message"} <= set(cols), f"unexpected static_text schema: {cols}"

out, miss, multi = {}, [], 0
for tid in sorted(ids, key=int):
    msgs = []
    for g in sorted(guids.get(tid, ())):     # the game's exact query: textid AND guid
        r = db.execute("SELECT message FROM static_text WHERE textid = ? AND guid = ?", (tid, g)).fetchone()
        if r:
            msgs.append(r[0])
    if not msgs:                               # fallback: textid alone (guid not exported / mismatch)
        msgs = [r[0] for r in db.execute("SELECT message FROM static_text WHERE textid = ?", (tid,))]
    if not msgs:
        miss.append(tid)
        continue
    if len(set(msgs)) > 1:
        multi += 1
        print(f"note: textId {tid} has {len(set(msgs))} texts by guid; keeping the first: {msgs!r}")
    out[tid] = msgs[0]

os.makedirs(os.path.dirname(OUT), exist_ok=True)
with open(OUT, "w", encoding="utf-8") as fh:
    json.dump(out, fh, ensure_ascii=False, indent=1, sort_keys=True)
print(f"{len(ids)} textIds, {len(out)} resolved, {len(miss)} missing, {multi} ambiguous -> {OUT}")
if miss:
    print("missing:", miss[:40])
for e in EXAMPLES:
    print(f"  {e}: {out.get(e)!r}")
