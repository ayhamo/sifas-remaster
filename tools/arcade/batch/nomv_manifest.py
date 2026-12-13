"""Stand-in MV for an arcade song that has no SIFAS MV: the donor MV's manifest (stage, stage effect, timeline, members,
suits), its own live id (-> Arcade/<live id> data folder) and the arcade audio. The asset "file" paths stay as the donor
manifest has them, relative to the donor's folder: the player resolves them under <library>/win/mvs/<donor_mv> of the
library in use (LibraryManager.ResolveFile; its gc keeps them), so no library path is baked in. Stand-ins written before
2026-11-28 carry absolute paths into sifas-mv-poc/library; the player re-bases those the same way.
Args: <donor mv folder name, e.g. 10046_1004603> <live id, e.g. 90360> <music 4-digit>
Reads /slib/win/mvs/<donor>/manifest.json, writes /o/nomv/<live>/: manifest.json, jacket.jpg, chorus.json. Copy that folder
to <Build>/ArcadeMV/<live>. The player loads it with -mv <Build>\\ArcadeMV\\<live> or from the song list
(SongSelectUi.AddArcadeOnly); bgm_file is relative to that folder (<Build>/Arcade/<live>/<music>.hca).
Song-list data from the arcade: title, kana and preview window (ms) from the catalog (/cat/catalog.json), jacket from
ui/ui_music_thumbnail.pac (cd_cover_<music>, 376 px, scaled to the SIFAS 400 px jackets), chorus.json = the preview window
of the song (start sample and length in /o/songs/<music>/<music>.wav, the arcade audio, songs/ from run_all.sh; the player
decodes it from the installed <music>.hca, AudioPaths.cs)."""
import sys, json, os, wave
sys.path[:0] = ["/deps", "/tools"]
from PIL import Image

from pac_list import parse_arc, unpack_cmp   # noqa: E402  (ref tools, read only)
from tex2png import decode                     # noqa: E402
DONOR, LIVE, M = sys.argv[1], int(sys.argv[2]), sys.argv[3]
OUT = f"/o/nomv/{LIVE}"
song = next(s for s in json.load(open("/cat/catalog.json", encoding="utf-8"))["songs"] if s["music"] == int(M))
man = json.load(open(f"/slib/win/mvs/{DONOR}/manifest.json", encoding="utf-8"))
man.update(live_id=LIVE, bgm_file=f"..\\..\\Arcade\\{LIVE}\\{M}.hca", bgm_path=f"arcade_{M}", donor_mv=DONOR,
           title=song["title"], pronunciation=song["kana"])
os.makedirs(OUT, exist_ok=True)

def find(b, name):   # payload of the entry <name> in a (nested, maybe compressed) ARC archive
    if b[:4] == b"cmp\0": b = unpack_cmp(b)
    for _tag, n, off, size, _h in parse_arc(b):
        d = b[off:off + size]
        if n == name: return d
        if d[:4] in (b"ARC\0", b"cmp\0"):
            r = find(d, name)
            if r is not None: return r
    return None
pac = open("/g/ui/ui_music_thumbnail.pac", "rb").read()
tex = find(pac, f"cd_cover_{M}")
if tex is None and int(M) >= 6000: tex = find(pac, "cd_cover_%04d" % (int(M) - 6000))   # Special version: base song cover
if tex is None: sys.exit(f"music {M}: no cd_cover_{M} in ui_music_thumbnail.pac, no stand-in MV written")
decode(tex).convert("RGB").resize((400, 400), Image.LANCZOS).save(f"{OUT}/jacket.jpg", quality=92)

src = wave.open(f"/o/songs/{M}/{M}.wav", "rb"); r = src.getframerate(); a, b = song["preview"]
start = int(a * r / 1000); n = max(0, min(int((b - a) * r / 1000), src.getnframes() - start)); src.close()   # readframes clamped at the end
json.dump({"song": f"../../Arcade/{LIVE}/{M}.hca", "start": start, "samples": n}, open(f"{OUT}/chorus.json", "w", encoding="utf-8"))
# manifest.json last: the song list shows a stand-in MV by its manifest, so it appears only once jacket and chorus exist
json.dump(man, open(f"{OUT}/manifest.json", "w", encoding="utf-8"), indent=1, ensure_ascii=False)
print("stand-in MV", LIVE, song["title"], "from", DONOR, len(man["assets"]), "bundles, preview", a, b, "ms")
