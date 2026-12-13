"""ArcadeMembers/members.json with the Saint Snow suit names arc_members.py now writes (the arcade card's dress name from
ArcadeOutfits/index.json instead of the songs that played the outfit: every song has every outfit now), without re-shooting
the pictures. Everything else is kept as it is.
usage: ss_members.py <installed members.json> <index.json> <out members.json>"""
import json, sys
m = json.load(open(sys.argv[1], encoding="utf-8")); ix = json.load(open(sys.argv[2], encoding="utf-8"))
for g in m["members"]:
    for s in g["suits"]:
        ser = "d%03d" % (s["suit_master_id"] % 1000)
        new = "%s (arcade): %s" % (g["name"], ix.get(ser, ser))
        print(g["member_master_id"], ser, repr(s["name"]), "->", repr(new))
        s["name"] = new
json.dump(m, open(sys.argv[3], "w", encoding="utf-8", newline="\n"), ensure_ascii=False, indent=1)
