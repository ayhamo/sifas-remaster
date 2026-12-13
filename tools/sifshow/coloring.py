"""The coloring tracks' palettes and colour ids of the `_03` MVs (read only, UnityPy over the converted library), for ArcSifShow's
R2b statistics in sections.py (notes/arcade_coverage/sifshow/DESIGN.md R2b). The player reads the same things at run time
(ArcSifShow.ReadColoring); this file only feeds the counts.

Per coloring track of census.py's raw file: its bound object under MainStage/Effect in the MV's stage effect prefab, the
LiveCoreStageColoring there (GetComponentInChildren), its material's palette (paletteTexture, else _PaletteTex) with the member
slots filled as LiveEffects.PalettePixels does (alpha < 0.51: lerp(grey b, member colour[clamp(floor(r * 25.5) - 1, 0, 11)], g),
the members of the MV's manifest, theme colours from LiveEffects.cs), _AUTO_PLAY_ON, and the colour ids of the meshes drawn with
the material: floor((uv1.x * _ColorIdTex_ST.x + _ColorIdTex_ST.z) * 256) with their vertex counts. Palette rows are stored
bottom-up (row 0 = v 0, as Texture2D.GetPixels), one hex string per row.

Usage:
  coloring.py scan <library win/mvs> <census raw.json> <out coloring.json>
  coloring.py sum  <coloring.json>                          shaders / palettes / ids summary
"""
import json, os, re, sys, collections

HERE = os.path.dirname(os.path.abspath(__file__))
LIVE_EFFECTS = os.path.join(HERE, "..", "..", "unity", "SifasRemaster", "Assets", "Scripts", "LiveEffects.cs")
FX = "/MainStage/Effect/"


def theme_colours():
    src = open(LIVE_EFFECTS, encoding="utf8").read()
    block = src[src.index("ThemeColor = new"):]
    block = block[:block.index("};")]
    return {int(a): int(b, 16) for a, b in re.findall(r"\{(\d+), 0x([0-9a-fA-F]{8})\}", block)}


def scan(mvs, raw, out):
    import UnityPy
    import numpy as np
    from UnityPy.helpers.MeshHelper import MeshHandler
    theme = theme_colours()
    res = json.load(open(raw, encoding="utf8"))
    outd = {"palettes": {}, "mvs": {}}
    stats = collections.Counter()
    for k in sorted(res):
        v = res[k]
        if not k.endswith("03") or "tracks" not in v:
            continue
        ctr = [t for t in v["tracks"] if t["cls"] == "LiveColoringTrack" and t["clips"]]
        if not ctr:
            continue
        man = json.load(open(os.path.join(mvs, k, "manifest.json"), encoding="utf8"))
        se = next((a for a in man["assets"] if a["table"] == "stage_effect"), None)
        if se is None:
            outd["mvs"][k] = {"error": "no stage_effect"}
            continue
        env = UnityPy.load(os.path.normpath(os.path.join(mvs, k, se["file"])))
        byid = {o.path_id: o for o in env.objects}
        # shader names, by (CAB file name, path id): the materials point into the MV's shader bundles
        shaders = {}
        for a in man["assets"]:
            if a["table"] == "shader":
                for o in UnityPy.load(os.path.normpath(os.path.join(mvs, k, a["file"]))).objects:
                    if o.type.name == "Shader":
                        try:
                            shaders[(o.assets_file.name.lower(), o.path_id)] = o.read().m_ParsedForm.m_Name
                        except Exception:
                            pass
        tts = {}

        def tt(pid):
            if pid not in tts:
                tts[pid] = byid[pid].read_typetree()
            return tts[pid]

        members = {}
        for m in man.get("members", []):
            c = theme.get(m.get("member_id"))
            if c is not None:
                members[m["position"]] = [((c >> 24) & 255) / 255, ((c >> 16) & 255) / 255, ((c >> 8) & 255) / 255]
        # hierarchy: GameObject -> its transform, components; transform -> parent / children
        go_tr, go_comps, tr_go = {}, collections.defaultdict(list), {}
        for o in env.objects:
            if o.type.name == "GameObject":
                d = tt(o.path_id)
                for c in d["m_Component"]:
                    pid = c["component"]["m_PathID"]
                    if pid in byid:
                        go_comps[o.path_id].append(pid)
                        if byid[pid].type.name in ("Transform", "RectTransform"):
                            go_tr[o.path_id] = pid
                            tr_go[pid] = o.path_id
        roots = [t for t, g in tr_go.items() if tt(t)["m_Father"]["m_PathID"] == 0]
        if not roots:
            outd["mvs"][k] = {"error": "no prefab root"}
            continue
        # MvPlayer instantiates LoadAllAssets<GameObject>()[0]; the bundle's container asset is that root
        cont = [o for o in env.objects if o.type.name == "AssetBundle"]
        root = roots[0]
        if cont:
            for name, info in tt(cont[0].path_id).get("m_Container", []):
                pid = info["asset"]["m_PathID"]
                if pid in go_tr:
                    root = go_tr[pid]
                    break

        def find(tr, rel):
            for part in rel.split("/"):
                nxt = None
                for ch in tt(tr)["m_Children"]:
                    cp = ch["m_PathID"]
                    if cp in tr_go and tt(tr_go[cp])["m_Name"] == part:
                        nxt = cp
                        break
                if nxt is None:
                    return None
                tr = nxt
            return tr

        def subtree(tr):
            yield tr
            for ch in tt(tr)["m_Children"]:
                if ch["m_PathID"] in tr_go:
                    yield from subtree(ch["m_PathID"])

        def comp(go, cname):
            for pid in go_comps[go]:
                o = byid[pid]
                if o.type.name == "MonoBehaviour":
                    try:
                        if o.read().m_Script.read().m_ClassName == cname:
                            return pid
                    except Exception:
                        pass
            return None

        rec = {}
        for t in ctr:
            b = t["bind"] or ""
            if FX not in b:
                rec[t["path"]] = {"error": "not under MainStage/Effect"}; stats["not under Effect"] += 1
                continue
            tr = find(root, b[b.index(FX) + len(FX):])
            if tr is None:
                rec[t["path"]] = {"error": "no object " + b}; stats["no object"] += 1
                continue
            cc = next((comp(tr_go[x], "LiveCoreStageColoring") for x in subtree(tr) if comp(tr_go[x], "LiveCoreStageColoring")), None)
            if cc is None:
                rec[t["path"]] = {"error": "no LiveCoreStageColoring"}; stats["no component"] += 1
                continue
            d = tt(cc)
            mp = d["material"]["m_PathID"]
            if d["material"]["m_FileID"] != 0 or mp not in byid:
                rec[t["path"]] = {"error": "material outside the bundle"}; stats["material elsewhere"] += 1
                continue
            md = tt(mp)
            env_t = dict(md["m_SavedProperties"]["m_TexEnvs"])
            pref = d["paletteTexture"] if d["paletteTexture"]["m_PathID"] else env_t.get("_PaletteTex", {}).get("m_Texture")
            if not pref or pref["m_FileID"] != 0 or pref["m_PathID"] not in byid:
                rec[t["path"]] = {"error": "no palette"}; stats["no palette"] += 1
                continue
            tex = byid[pref["m_PathID"]].read()
            px = np.asarray(tex.image.convert("RGBA")).astype(np.float64)[::-1] / 255.0   # bottom-up, as GetPixels
            slot = px[..., 3] < 0.51
            if slot.any():
                for y, x in zip(*np.nonzero(slot)):
                    r, g, bb, a = px[y, x]
                    idx = min(11, max(0, int(r * 25.5) - 1))
                    mc = members.get(idx + 1, [1.0, 1.0, 1.0])
                    px[y, x, :3] = [bb + (mc[i] - bb) * g for i in range(3)]
                stats["palettes with member slots"] += 1
            rows = ["".join("%02x%02x%02x" % tuple(int(round(c * 255)) for c in p[:3]) for p in row) for row in px]
            pkey = "%s|%s" % (tex.m_Name, json.dumps(members, sort_keys=True) if slot.any() else "")
            outd["palettes"].setdefault(pkey, {"w": tex.m_Width, "h": tex.m_Height, "rows": rows})
            st = env_t.get("_ColorIdTex", {"m_Scale": {"x": 1.0}, "m_Offset": {"x": 0.0}})
            ids = collections.Counter()
            for o in env.objects:
                if o.type.name not in ("MeshRenderer", "SkinnedMeshRenderer"):
                    continue
                rd = tt(o.path_id)
                if not any(m["m_PathID"] == mp and m["m_FileID"] == 0 for m in rd.get("m_Materials", [])):
                    continue
                if o.type.name == "SkinnedMeshRenderer":
                    mref = rd["m_Mesh"]
                else:
                    mf = next((pid for pid in go_comps[rd["m_GameObject"]["m_PathID"]] if byid[pid].type.name == "MeshFilter"), None)
                    mref = tt(mf)["m_Mesh"] if mf else None
                if not mref or mref["m_FileID"] != 0 or mref["m_PathID"] not in byid:
                    continue
                h = MeshHandler(byid[mref["m_PathID"]].read()); h.process()
                for u in (h.m_UV1 or []):
                    ids[int((u[0] * st["m_Scale"]["x"] + st["m_Offset"]["x"]) * 256 // 1)] += 1
            kw = md.get("m_ShaderKeywords", "") or ""
            sh = md["m_Shader"]
            if sh["m_FileID"] == 0:
                shader = shaders.get((byid[mp].assets_file.name.lower(), sh["m_PathID"]), "?")
            else:
                ext = byid[mp].assets_file.externals[sh["m_FileID"] - 1].path.split("/")[-1].lower()
                shader = shaders.get((ext, sh["m_PathID"]), "?")
            stats["shader " + shader] += 1
            pt = byid[pref["m_PathID"]].read().m_TextureSettings
            stats["palette wrap %d/%d filter %d" % (pt.m_WrapU, pt.m_WrapV, pt.m_FilterMode)] += 1
            rec[t["path"]] = {"object": b[b.index(FX) + len(FX):], "palette": pkey, "auto": "_AUTO_PLAY_ON" in kw, "shader": shader,
                              "ids": {str(i): n for i, n in sorted(ids.items())}}
            stats["tracks read"] += 1
            stats["tracks without ids"] += not ids
        outd["mvs"][k] = rec
        print(k, len(rec), flush=True)
    json.dump(outd, open(out, "w", encoding="utf8"))
    for s, n in sorted(stats.items()):
        print(f"  {s}: {n}")


def summary(path):
    d = json.load(open(path, encoding="utf8"))
    st = collections.Counter()
    for k, rec in d["mvs"].items():
        for p, r in rec.items() if isinstance(rec, dict) else []:
            st["error " + r["error"] if "error" in r else "tracks read"] += 1
    hs = collections.Counter(p["h"] for p in d["palettes"].values())
    print(dict(st)); print("palettes", len(d["palettes"]), "rows", sorted(hs.items()))


if __name__ == "__main__":
    if sys.argv[1] == "scan":
        scan(sys.argv[2], sys.argv[3], sys.argv[4])
    else:
        summary(sys.argv[2])
