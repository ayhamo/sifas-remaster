"""Add the new costume cards to the SIFAC MV Viewer's data/catalog.json (same formatting; self-checked).
Series already in the catalog are skipped, so it can be run again on an already extended catalog.
usage: python catalog_add.py IN_catalog.json OUT_catalog.json"""
import json, sys
# series: (English name, characters) - name None = the character's base costume name (series - 300) + " (Special Color)"
NEW = {160: ("Marine Paint Memories", range(11, 20)), 260: ("Snow Paint Memories", (21, 22)),
       360: ("Sakura Paint Memories", range(1, 10))}
NEW.update({d: (f"{n} Live Tshirt", range(11, 20)) for d, n in ((151, "1st"), (152, "2nd"), (153, "3rd"), (155, "5th"), (156, "6th"))})
NEW.update({b + 300: (None, range(1, 10)) for b in (3, 9, 23, 27, 50)})
NEW.update({b + 300: (None, range(11, 20)) for b in (105, 107, 109, 114, 115, 132)})
raw = open(sys.argv[1], "rb").read()
c = json.loads(raw.decode("utf-8"))
def dump(o):
    return json.dumps(o, ensure_ascii=False, indent=1).replace("\n", "\r\n").encode("utf-8")
assert dump(c) == raw.rstrip(b"\r\n") and raw[len(dump(c)):] in (b"", b"\r\n"), "catalog formatting differs, not touching it"
tail = raw[len(dump(c)):]
added = 0
for ch in c["characters"]:
    for series, (name, chars) in sorted(NEW.items()):
        if ch["id"] in chars and not any(x["series"] == series for x in ch["costumes"]):
            if name is None:
                name = [x["name"] for x in ch["costumes"] if x["series"] == series - 300][0] + " (Special Color)"
            new = [{"card": ch["id"] * 10000 + series * 10 + 1, "series": series, "variant": 1, "name": name},
                   {"card": ch["id"] * 10000 + series * 10, "series": series, "variant": 0, "name": name}]
            dummy = [i for i, x in enumerate(ch["costumes"]) if x["series"] == 999]
            at = dummy[0] if dummy else len(ch["costumes"])
            ch["costumes"][at:at] = new
            added += 2
            print(ch["name"], series, name)
print(added, "catalog entries added")
open(sys.argv[2], "wb").write(dump(c) + tail)
