"""Add or remove the experimental SIFAS stage in the viewer's data/catalog.json (same formatting; self-checked).
usage: python catalog_stage.py add|remove IN_catalog.json OUT_catalog.json [ID:KIND:GROUP[:SONG|SONG...]]
(default: stage 91, kind 0, mu's, no songs; songs listed here make the viewer pick this stage for them)"""
import json, sys
STAGE = {"id": 91, "kind": 0, "group": "μ's", "songs": []}
mode, src, dst = sys.argv[1:4]
if len(sys.argv) > 4:
    _f = sys.argv[4].split(":", 3)
    STAGE = {"id": int(_f[0]), "kind": int(_f[1]), "group": _f[2], "songs": _f[3].split("|") if len(_f) > 3 and _f[3] else []}
raw = open(src, "rb").read()
c = json.loads(raw.decode("utf-8"))
def dump(o):
    return json.dumps(o, ensure_ascii=False, indent=1).replace("\n", "\r\n").encode("utf-8")
assert dump(c) == raw.rstrip(b"\r\n") and raw[len(dump(c)):] in (b"", b"\r\n"), "catalog formatting differs, not touching it"
tail = raw[len(dump(c)):]
c["stages"] = [s for s in c["stages"] if s["id"] != STAGE["id"]]
if mode == "add":
    at = max(i for i, s in enumerate(c["stages"]) if s["kind"] == STAGE["kind"] and s["id"] < STAGE["id"]) + 1
    c["stages"].insert(at, STAGE)
print(mode, "stage", STAGE["id"], "->", len(c["stages"]), "stages")
open(dst, "wb").write(dump(c) + tail)
