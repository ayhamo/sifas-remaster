"""Arcade (SIFAC) lives vs SIFAS library: which songs share a dance, which are arcade-only.
Mounts: /cat = SIFAC-MVViewer/data (catalog.json), /slib = sifas-remaster/library, /g = arcade root, /w = output dir.
Output: /w/inventory.csv  arcade_live,music,title,group,lineup,costume,stage,has_pac,sifas_live,sifas_3d,sifas_local_mvs"""
import json, os, re, unicodedata, csv
cat = json.load(open("/cat/catalog.json", encoding="utf-8"))["songs"]
sif = json.load(open("/slib/ui/data/songs.json", encoding="utf-8"))["songs"]
def norm(s):
    s = unicodedata.normalize("NFKC", s).lower()
    s = s.replace("♡", "").replace("☆", "").replace("μ", "u")
    return re.sub(r"[^a-z0-9ぁ-んァ-ン一-龯]", "", s)
by = {}
for s in sif:
    by.setdefault(norm(s["name"]), []).append(s)
    if s.get("pronunciation"): by.setdefault("k:" + norm(s["pronunciation"]), []).append(s)
local = {}
for d in os.listdir("/slib/win/mvs"):
    local.setdefault(int(d.split("_")[0]), []).append(d)
rows = []
for c in cat:
    m = by.get("k:" + norm(c.get("kana", "")), []) or by.get(norm(c["title"]), [])
    s3d = [s for s in m if not s.get("is_2d_live") and not s.get("is_movie_live")]
    pick = (s3d or m or [None])[0]
    folder = "%04d" % c["music"]
    # lineup = the catalogue's members, plus any character with her own dance in the live folder (c<NN>_<music>.pac) that
    # the catalogue leaves out (1380 Awaken the power: the 9 Aqours in the catalogue, the folder also dances Saint Snow
    # c21/c22, whose lip and expression tracks are in its timeline too). Checked over all 276 live folders: that is the only one.
    d = "/g/live/%s" % folder
    danced = sorted(int(x.group(1)) for x in (re.fullmatch(r"c(\d\d)_%s\.pac" % folder, f) for f in (os.listdir(d) if os.path.isdir(d) else [])) if x)
    members = list(c["members"]) + [a for a in danced if a not in c["members"]]
    rows.append(dict(arcade_live=c["live"], music=c["music"], title=c["title"], group=c["group"],
        lineup=" ".join(map(str, members)), costume=c.get("costumeName", ""), stage=c.get("stage", ""),
        has_pac=os.path.exists("/g/live/%s/%s.pac" % (folder, folder)),
        sifas_live=pick["live_id"] if pick else "", sifas_3d=bool(s3d),
        sifas_local_mvs=len(local.get(pick["live_id"], [])) if pick else 0))
with open("/w/inventory.csv", "w", newline="", encoding="utf-8") as f:
    w = csv.DictWriter(f, fieldnames=list(rows[0])); w.writeheader(); w.writerows(rows)
n = len(rows); shared = [r for r in rows if r["sifas_3d"]]; two = [r for r in rows if r["sifas_live"] and not r["sifas_3d"]]
print("arcade lives", n, "| music folders with pac", len({r["music"] for r in rows if r["has_pac"]}))
print("shared with a SIFAS 3D MV", len(shared), "(music ids", len({r["music"] for r in shared}), ") | of those downloaded locally", len({r["music"] for r in shared if r["sifas_local_mvs"]}))
print("SIFAS 2D/movie only", len({r["music"] for r in two}), "| arcade only", len({r["music"] for r in rows if not r["sifas_live"]}))
