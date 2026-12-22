"""Export SIFAS UI screens (APK scenes + Resources prefabs) to JSON + PNG + TTF for a runtime uGUI builder.

Reads  /work/re/apk/assets/bin/Data (read-only), MonoBehaviour layouts from /work/re/dump/DummyDll via
UnityPy's TypeTreeGenerator (the APK files carry no typetrees; see library/ui_probe/FINDINGS.md).
Writes /work/library/ui/export/{<Screen>.json, sprites/, sprites.json, textures/, textures.json,
       fonts/, fonts.json, materials.json, REPORT.md}.
Run (throwaway container, nothing installed on the host):
  MSYS_NO_PATHCONV=1 docker run --rm -v (__import__("os").environ["SIFAS_DEV"] + r"/vendor/sifas-mv-poc:/work") -w /work python:3.12-slim \
    bash -c "pip install -q UnityPy==1.25.4 TypeTreeGeneratorAPI && python -I scripts/uiexport.py [ScreenName ...]"
"""
import collections, io, json, os, struct, sys
import UnityPy
from UnityPy.helpers.TypeTreeGenerator import TypeTreeGenerator

ROOT = "/work"
D = f"{ROOT}/re/apk/assets/bin/Data"
OUT = f"{ROOT}/library/ui/export"
PROBE = f"{ROOT}/library/ui_probe"

PREFABS = [  # (short name, Resources path)
    ("LiveMvPause", "ui/prefabs/scenes/live/livemvpause"),
    ("BgCommon", "background/common"),          # BackgroundScene Common type (backgrounds.md 1.1)
    ("BasicPopupFrame", "ui/prefabs/common/basicpopupframe"),
    # PopupLiveDetail (song-select Info/Tips, library/ui_probe/remaining_ui.md A.2) and the cells it instantiates
    ("PopupLiveDetail", "ui/prefabs/common/popuplivedetail"),
    ("MusicGimmickCell", "ui/prefabs/common/musicgimmickcell"),
    ("AppealTimeGimmickTileViewCell", "ui/prefabs/common/appealtimegimmicktileviewcell"),
    ("AppealChanceGimmickTileViewCell", "ui/prefabs/common/appealchancegimmicktileviewcell"),
    ("NoteGimmickTileViewCell", "ui/prefabs/common/notegimmicktileviewcell"),
    ("LiveDetailDropContentThumbnailTileViewCell", "ui/prefabs/common/livedetaildropcontentthumbnailtileviewcell"),
    ("LiveDetailSuitBonusTileViewCell", "ui/prefabs/common/livedetailsuitbonustileviewcell"),
    ("ItemThumbnail", "ui/prefabs/common/itemthumbnail"),
    ("Jacket", "ui/prefabs/common/jacket"),
    ("LiveMusicSelectScrollCell", "ui/prefabs/scenes/livemusicselect/livemusicselectscrollcell"),
    ("LiveMvDeckMemberListParts", "ui/prefabs/common/livemvdeckmemberlistparts"),
    ("LiveMvDeckMemberParts", "ui/prefabs/common/livemvdeckmemberparts"),
    ("LiveMvDeckMemberSelectPopup", "ui/prefabs/scenes/livemvdeckselect/livemvdeckmemberselectpopup"),
    ("LiveMvDeckSelectMemberThumbnail", "ui/prefabs/scenes/livemvdeckselect/livemvdeckselectmemberthumbnail"),
    ("SuitChangePopup", "ui/prefabs/common/suitchangepopup"),
    ("SuitChangePopupSuitTileViewCell", "ui/prefabs/common/suitchangepopupsuittileviewcell"),
    ("HomePopupLiveSetting", "ui/prefabs/scenes/home/homepopuplivesetting"),   # CUSTOM settings popup (UiSettingsPopup): the game's Live Settings look
    ("CameraAspectMarginCover", "ui/prefabs/scenes/live/cameraaspectmargincover"),
]
SCENES = [("LiveMusicSelect", "level34"), ("LiveMvDeckSelect", "level42"), ("Loading", "level38"), ("GlobalMenu", "level12")]
LAYOUT = {"HorizontalLayoutGroup", "VerticalLayoutGroup", "GridLayoutGroup", "ContentSizeFitter", "LayoutElement",
          "AspectRatioFitter"}
SKIP_RAW = {"m_GameObject", "m_Script"}
NO_RAW_NATIVE = {"ParticleSystem", "ParticleSystemRenderer"}

gen = TypeTreeGenerator("2018.4.23f1")
gen.load_local_dll_folder(f"{ROOT}/re/dump/DummyDll")
env = UnityPy.Environment()
env.typetree_generator = gen
files = {}
unresolved = collections.defaultdict(list)  # screen -> [messages]
CUR = {"screen": None}


def note(msg):
    unresolved[CUR["screen"] or "(global)"].append(msg)


def get_file(name):
    name = os.path.basename(name)
    if name in files:
        return files[name]
    p = os.path.join(D, name)
    if os.path.exists(p):
        data = open(p, "rb").read()
    elif os.path.exists(p + ".split0"):
        data, i = b"", 0
        while os.path.exists(f"{p}.split{i}"):
            data += open(f"{p}.split{i}", "rb").read(); i += 1
    else:
        files[name] = None
        return None
    before = set(id(f) for f in env.files.values())
    env.load_file(io.BytesIO(data), name=name)
    new = [f for f in env.files.values() if id(f) not in before]
    files[name] = new[0] if new else None
    return files[name]


get_file("globalgamemanagers.assets")


def resolve(sf, p):
    """PPtr dict -> (file name, ObjectReader or None). (None, None) for a null PPtr."""
    fid, pid = p["m_FileID"], p["m_PathID"]
    if pid == 0:
        return None, None
    if fid == 0:
        return sf.name, sf.objects.get(pid)
    if fid - 1 >= len(sf.externals):
        return f"<bad fileid {fid}>", None
    path = sf.externals[fid - 1].path
    tf = get_file(path)
    if tf is None:
        return os.path.basename(path), None
    return tf.name, tf.objects.get(pid)


_tt = {}


def tt(o):
    k = (o.assets_file.name, o.path_id)
    if k not in _tt:
        _tt[k] = o.read_typetree()
    return _tt[k]


_cls = {}


def script_class(o):
    k = (o.assets_file.name, o.path_id)
    if k not in _cls:
        fid, pid = struct.unpack_from("<iq", o.get_raw_data(), 16)
        _, ms = resolve(o.assets_file, {"m_FileID": fid, "m_PathID": pid})
        if ms is None:
            _cls[k] = None
        else:
            d = ms.read_typetree()
            _cls[k] = (d.get("m_Namespace") + "." if d.get("m_Namespace") else "") + d["m_ClassName"]
    return _cls[k]


def okey(o):
    return (o.assets_file.name, o.path_id)


# ---------------------------------------------------------------- asset registries (sprites, textures, fonts, materials)
class Registry:
    def __init__(self):
        self.by_obj, self.names, self.meta = {}, collections.Counter(), {}

    def key(self, o, name):
        k = okey(o)
        if k in self.by_obj:
            return self.by_obj[k], False
        self.names[name] += 1
        key = name if self.names[name] == 1 else f"{name}__{self.names[name]}"
        self.by_obj[k] = key
        return key, True


SPR, TEX, FNT, MAT = Registry(), Registry(), Registry(), Registry()
for sub in ("sprites", "textures", "fonts"):
    os.makedirs(f"{OUT}/{sub}", exist_ok=True)


def safe(name):
    return "".join(c if c.isalnum() or c in "-_.()" else "_" for c in name)


def sprite_key(o):
    s = o.read()
    key, new = SPR.key(o, s.m_Name)
    if new:
        b = s.m_Border
        SPR.meta[key] = {"w": s.m_Rect.width, "h": s.m_Rect.height, "border": [b.x, b.y, b.z, b.w],
                         "pivot": [s.m_Pivot.x, s.m_Pivot.y], "ppu": s.m_PixelsToUnits}
        try:
            img = s.image
            W, H = int(round(s.m_Rect.width)), int(round(s.m_Rect.height))
            if img.size != (W, H):  # tight textureRect inside the sprite rect: pad back to the full rect
                from PIL import Image as PImage
                off = s.m_RD.textureRectOffset
                full = PImage.new("RGBA", (W, H), (0, 0, 0, 0))
                full.paste(img.convert("RGBA"), (int(round(off.x)), H - int(round(off.y)) - img.size[1]))
                note(f"sprite {key}: decoded {img.size} padded to rect {W}x{H} at textureRectOffset ({off.x},{off.y})")
                img = full
            img.save(f"{OUT}/sprites/{safe(key)}.png")
            SPR.meta[key]["file"] = f"sprites/{safe(key)}.png"
        except Exception as ex:
            SPR.meta[key]["file"] = None
            note(f"sprite {key}: image decode failed: {ex!r}")
    return key


def texture_key(o):
    t = o.read()
    key, new = TEX.key(o, t.m_Name)
    if new:
        TEX.meta[key] = {"w": t.m_Width, "h": t.m_Height, "format": int(t.m_TextureFormat)}
        ts = getattr(t, "m_TextureSettings", None)   # sampler state: wrap 0 Repeat / 1 Clamp / 2 Mirror / 3 MirrorOnce; filter 0 Point / 1 Bilinear / 2 Trilinear
        if ts is not None:
            TEX.meta[key]["wrapU"] = int(getattr(ts, "m_WrapU", getattr(ts, "m_WrapMode", 1)))
            TEX.meta[key]["wrapV"] = int(getattr(ts, "m_WrapV", getattr(ts, "m_WrapMode", 1)))
            TEX.meta[key]["filter"] = int(getattr(ts, "m_FilterMode", 1))
        try:
            t.image.save(f"{OUT}/textures/{safe(key)}.png")
            TEX.meta[key]["file"] = f"textures/{safe(key)}.png"
        except Exception as ex:
            TEX.meta[key]["file"] = None
            note(f"texture {key}: image decode failed: {ex!r}")
    return key


def font_key(o):
    d = tt(o)
    key, new = FNT.key(o, d["m_Name"])
    if new:
        data = d.get("m_FontData") or []
        if data:
            fn = f"{safe(key)}.ttf"
            open(f"{OUT}/fonts/{fn}", "wb").write(bytes(x & 0xFF for x in data))
            FNT.meta[key] = fn
        else:
            FNT.meta[key] = None
            note(f"font {key}: no m_FontData")
        fb = []
        for p in d.get("m_FallbackFonts") or []:
            fn_, fo = resolve(o.assets_file, p)
            if fo is not None:
                fb.append(font_key(fo))
            elif p["m_PathID"]:
                fb.append(None)
                note(f"font {key}: fallback unresolved {fn_}:{p['m_PathID']}")
        FONT_INFO[key] = {"fallbacks": fb, "fontNames": d.get("m_FontNames"), "fontSize": d.get("m_FontSize"),
                          "lineSpacing": d.get("m_LineSpacing"), "ascent": d.get("m_Ascent"),
                          "descent": d.get("m_Descent"), "file": o.assets_file.name}
    return key


FONT_INFO = {}


def shader_name(sf, p):
    fn, so = resolve(sf, p)
    if so is None:
        return None if p["m_PathID"] == 0 else f"<unresolved {fn}:{p['m_PathID']}>"
    try:
        return so.read().m_ParsedForm.m_Name
    except Exception:
        try:
            return tt(so)["m_ParsedForm"]["m_Name"]
        except Exception as ex:
            return f"<shader read failed {ex!r}>"


def material_key(o):
    d = tt(o)
    key, new = MAT.key(o, d["m_Name"])
    if new:
        sp = d.get("m_SavedProperties", {})

        def pairs(lst):
            return [(x[0], x[1]) if isinstance(x, (list, tuple)) else (x.get("first"), x.get("second")) for x in lst]
        texs = {}
        for name, te in pairs(sp.get("m_TexEnvs", [])):
            tfn, to = resolve(o.assets_file, te["m_Texture"])
            if to is not None and to.type.name == "Texture2D":
                tk = texture_key(to)
            elif to is not None:
                tk = f"<{to.type.name}> {to.peek_name()}"
                note(f"material {key}: texture {name} is a {to.type.name}, not exported")
            elif te["m_Texture"]["m_PathID"]:
                tk = None
                note(f"material {key}: texture {name} unresolved {tfn}")
            else:
                tk = None
            texs[name] = {"texture": tk,
                          "scale": [te["m_Scale"]["x"], te["m_Scale"]["y"]], "offset": [te["m_Offset"]["x"], te["m_Offset"]["y"]]}
        MAT.meta[key] = {"shader": shader_name(o.assets_file, d["m_Shader"]), "file": o.assets_file.name,
                         "keywords": d.get("m_ShaderKeywords"), "renderQueue": d.get("m_CustomRenderQueue"),
                         "floats": {n: v for n, v in pairs(sp.get("m_Floats", []))},
                         "colors": {n: [v["r"], v["g"], v["b"], v["a"]] for n, v in pairs(sp.get("m_Colors", []))},
                         "textures": texs}
    return key


def material_of(sf, p):
    fn, mo = resolve(sf, p)
    if mo is None:
        if p["m_PathID"] == 0:
            return None
        note(f"material unresolved: {fn} pathID {p['m_PathID']}")
        return None
    return material_key(mo)


# ---------------------------------------------------------------- tree export
class Ctx:
    def __init__(self, sf, root_tr):
        self.sf = sf
        self.paths = {}  # (file,pid) of GO / components -> (path, class)
        self.scene_paths = {}  # for out-of-tree refs in scenes
        self.ambiguous = set()
        self.amb_refs = set()
        self.null_sprite, self.null_tex, self.comp_count = [], [], collections.Counter()
        self.classes = collections.Counter()


def go_of(sf, tro):
    _, go = resolve(sf, tt(tro)["m_GameObject"])
    return go


def comp_class(o):
    t = o.type.name
    return script_class(o) if t == "MonoBehaviour" else t


def index_tree(ctx, tro, path, ipath=(), amb=False):
    """Assign node paths (relative to the exported root, '' for the root) to GOs and their components.
    ipath = child indices from the root; amb = some node on the path has a same-named sibling."""
    sf = ctx.sf
    go = go_of(sf, tro)
    god = tt(go)
    ctx.paths[okey(go)] = (path, "GameObject", list(ipath), amb)
    for c in god["m_Component"]:
        _, co = resolve(sf, c.get("component", c))
        if co is not None:
            ctx.paths[okey(co)] = (path, comp_class(co) or "?", list(ipath), amb)
    names = collections.Counter()
    kids = []
    for ch in tt(tro)["m_Children"]:
        _, cto = resolve(sf, ch)
        if cto is not None:
            n = tt(go_of(sf, cto))["m_Name"]
            names[n] += 1
            kids.append((cto, n))
    for i, (cto, n) in enumerate(kids):
        cp = n if path == "" else f"{path}/{n}"
        if names[n] > 1:
            ctx.ambiguous.add(cp)
        index_tree(ctx, cto, cp, ipath + (i,), amb or names[n] > 1)


def conv(ctx, v, sf):
    """Convert serialized values: PPtrs to refs/keys, colors kept as dicts (raw)."""
    if isinstance(v, dict):
        if set(v.keys()) == {"m_FileID", "m_PathID"}:
            return conv_pptr(ctx, v, sf)
        return {k: conv(ctx, x, sf) for k, x in v.items() if k not in SKIP_RAW}
    if isinstance(v, (list, tuple)):
        return [conv(ctx, x, sf) for x in v]
    if isinstance(v, (bytes, bytearray)):
        return v.hex()
    return v


def conv_pptr(ctx, p, sf):
    if p["m_PathID"] == 0:
        return None
    fn, o = resolve(sf, p)
    if o is None:
        note(f"PPtr unresolved: file {fn} pathID {p['m_PathID']}")
        return {"ext": f"<unresolved> {fn}:{p['m_PathID']}"}
    k = okey(o)
    if k in ctx.paths:
        path, cls, ipath, amb = ctx.paths[k]
        if amb:  # names alone do not identify the node: add child indices from the root
            ctx.amb_refs.add(path)
            return {"ref": path, "comp": cls, "ipath": ipath}
        return {"ref": path, "comp": cls}
    t = o.type.name
    if t == "Sprite":
        return sprite_key(o)
    if t == "Texture2D":
        return texture_key(o)
    if t == "Font":
        return font_key(o)
    if t == "Material":
        return {"ext": f"Material {material_key(o)}"}
    if k in ctx.scene_paths:
        path, cls = ctx.scene_paths[k][:2]
        return {"ext": f"{cls} {path}"}
    if t == "MonoBehaviour":
        cls = script_class(o)
        try:
            name = tt(o).get("m_Name") or ""
        except Exception:
            name = ""
        return {"ext": f"{cls} {name}".strip()}
    try:
        name = o.peek_name() or ""
    except Exception:
        name = ""
    return {"ext": f"{t} {name}".strip()}


def col(c):
    return [c["r"], c["g"], c["b"], c["a"]]


def v2(v):
    return [v["x"], v["y"]]


def export_comp(ctx, co, god_comps):
    sf = ctx.sf
    t = co.type.name
    if t in ("RectTransform", "Transform", "CanvasRenderer"):
        return None
    if t == "MonoBehaviour":
        cls = script_class(co)
        if cls is None:
            note(f"MonoBehaviour pathID {co.path_id}: script unresolved")
            return {"t": "Other", "type": "MonoBehaviour(missing script)"}
        d = tt(co)
        ctx.classes[cls] += 1
        short = cls.rsplit(".", 1)[-1]
        en = bool(d.get("m_Enabled", 1))
        raw = lambda: conv(ctx, d, sf)
        if "m_Sprite" in d and "m_FillMethod" in d:
            spr = conv_pptr(ctx, d["m_Sprite"], sf)
            c = {"t": "Image", "sprite": spr if isinstance(spr, str) or spr is None else None, "color": col(d["m_Color"]),
                 "type": d["m_Type"], "fillCenter": bool(d["m_FillCenter"]), "raycast": bool(d["m_RaycastTarget"]),
                 "preserveAspect": bool(d["m_PreserveAspect"]), "fillMethod": d["m_FillMethod"],
                 "fillAmount": d["m_FillAmount"], "fillOrigin": d["m_FillOrigin"],
                 "fillClockwise": bool(d["m_FillClockwise"]), "material": material_of(sf, d["m_Material"])}
            if spr is None:
                ctx.null_sprite.append(ctx.paths[okey(co)][0])
            if not (isinstance(spr, str) or spr is None):
                note(f"Image sprite is not a Sprite: {spr}")
            if cls != "UnityEngine.UI.Image":
                c["class"] = cls
                c["raw"] = raw()
        elif "m_Texture" in d and "m_UVRect" in d:
            tex = conv_pptr(ctx, d["m_Texture"], sf)
            r = d["m_UVRect"]
            c = {"t": "RawImage", "texture": tex if isinstance(tex, str) or tex is None else None, "color": col(d["m_Color"]),
                 "uv": [r["x"], r["y"], r["width"], r["height"]], "raycast": bool(d["m_RaycastTarget"]),
                 "material": material_of(sf, d["m_Material"])}
            if tex is None:
                ctx.null_tex.append(ctx.paths[okey(co)][0])
            if not (isinstance(tex, str) or tex is None):
                note(f"RawImage texture is not a Texture2D: {tex}")
            if cls != "UnityEngine.UI.RawImage":
                c["class"] = cls
                c["raw"] = raw()
        elif "text" in d and "font" in d and "fontSize" in d:
            fnt = conv_pptr(ctx, d["font"], sf)
            key = None
            for lc in god_comps:  # a localiser on this GameObject whose textView is this component and stores an id
                if lc.type.name == "MonoBehaviour" and "Localizer" in (script_class(lc) or ""):
                    ld = tt(lc)
                    tv = ld.get("textView") or {}
                    if tv.get("m_PathID") not in (None, co.path_id) or tv.get("m_FileID", 0) != 0:
                        continue
                    for fk, fv in ld.items():  # StaticTextLocalizer.textId (dictionary id); textGUID stays in its raw
                        if isinstance(fv, str) and fv and (fk == "textId" or "key" in fk.lower()):
                            key = fv
            c = {"t": "Text", "class": cls, "text": d["text"], "key": key, "font": fnt if isinstance(fnt, str) else None,
                 "size": d["fontSize"], "color": col(d["m_Color"]),
                 "align": {k: d[k] for k in ("alignment", "verticalAlignment", "justify") if k in d},
                 "material": material_of(sf, d["m_Material"]), "raw": raw()}
            if d["font"]["m_PathID"] and not isinstance(fnt, str):
                note(f"Text font unresolved: {fnt}")
        elif cls == "UnityEngine.UI.Mask":
            c = {"t": "Mask", "showGraphic": bool(d["m_ShowMaskGraphic"])}
        elif cls == "UnityEngine.UI.RectMask2D":
            c = {"t": "RectMask2D"}
        elif short in LAYOUT and cls.startswith("UnityEngine.UI."):
            c = {"t": "Layout", "class": short, "raw": raw()}
        else:
            c = {"t": "Script", "class": cls, "raw": raw()}
        c["enabled"] = en
        ctx.comp_count[c["t"]] += 1
        return c
    # native components
    d = tt(co) if t not in NO_RAW_NATIVE else {}
    ctx.classes["native:" + t] += 1
    if t == "CanvasGroup":
        return {"t": "CanvasGroup", "alpha": d["m_Alpha"], "interactable": bool(d["m_Interactable"]),
                "blocksRaycasts": bool(d["m_BlocksRaycasts"]), "enabled": bool(d.get("m_Enabled", 1))}
    c = {"t": "Other", "type": t}
    if t not in NO_RAW_NATIVE:
        c["raw"] = conv(ctx, d, sf)
    if "m_Enabled" in d:
        c["enabled"] = bool(d["m_Enabled"])
    return c


def export_node(ctx, tro):
    sf = ctx.sf
    td = tt(tro)
    go = go_of(sf, tro)
    god = tt(go)
    comps = []
    for c in god["m_Component"]:
        _, co = resolve(sf, c.get("component", c))
        if co is not None:
            comps.append(co)
        else:
            note(f"{god['m_Name']}: component unresolved {c}")
    n = {"name": god["m_Name"], "active": bool(god["m_IsActive"]), "layer": god["m_Layer"]}
    q = td["m_LocalRotation"]
    if tro.type.name == "RectTransform":
        s = td["m_LocalScale"]
        n["rt"] = {"amin": v2(td["m_AnchorMin"]), "amax": v2(td["m_AnchorMax"]), "pivot": v2(td["m_Pivot"]),
                   "pos": v2(td["m_AnchoredPosition"]), "size": v2(td["m_SizeDelta"]),
                   "scale": [s["x"], s["y"], s["z"]], "rot": [q["x"], q["y"], q["z"], q["w"]]}
        if td["m_LocalPosition"]["z"] != 0:
            n["rt"]["posz"] = td["m_LocalPosition"]["z"]
    else:
        p, s = td["m_LocalPosition"], td["m_LocalScale"]
        n["rt"] = None
        n["tpos"] = [p["x"], p["y"], p["z"]]
        n["tscale"] = [s["x"], s["y"], s["z"]]
        n["trot"] = [q["x"], q["y"], q["z"], q["w"]]
    n["comps"] = [x for x in (export_comp(ctx, co, comps) for co in comps) if x is not None]
    n["children"] = []
    for ch in td["m_Children"]:
        _, cto = resolve(sf, ch)
        if cto is None:
            note(f"{god['m_Name']}: child unresolved {ch}")
            continue
        n["children"].append(export_node(ctx, cto))
    return n


def go_comps(sf, go):
    out = []
    for c in tt(go)["m_Component"]:
        _, co = resolve(sf, c.get("component", c))
        if co is not None:
            out.append(co)
    return out


def canvas_info(sf, tro):
    """Canvas + CanvasScaler (or subclass) on this transform's GameObject -> canvas dict, or None."""
    canvas, scaler = None, None
    for co in go_comps(sf, go_of(sf, tro)):
        if co.type.name == "Canvas":
            canvas = tt(co)
        elif co.type.name == "MonoBehaviour":
            d = tt(co)
            if "m_ReferenceResolution" in d and "m_MatchWidthOrHeight" in d:
                scaler = d
    if canvas is None or scaler is None:
        return None
    return {"ref": v2(scaler["m_ReferenceResolution"]), "screenMatchMode": scaler["m_ScreenMatchMode"],
            "match": scaler["m_MatchWidthOrHeight"], "renderMode": canvas["m_RenderMode"],
            "uiScaleMode": scaler.get("m_UiScaleMode")}


def has(sf, tro, typename):
    return any(co.type.name == typename for co in go_comps(sf, go_of(sf, tro)))


def count_nodes(n):
    return 1 + sum(count_nodes(c) for c in n["children"])


def first_canvas(sf, tro):
    """Topmost transform in the subtree (BFS) having Canvas + scaler."""
    q = [tro]
    while q:
        t = q.pop(0)
        ci = canvas_info(sf, t)
        if ci:
            return ci
        for ch in tt(t)["m_Children"]:
            _, c = resolve(sf, ch)
            if c is not None:
                q.append(c)
    return None


def export_prefab(name, res_path):
    resmap = {k: (f, p) for k, f, p in json.load(open(f"{PROBE}/ggm.json"))["resources"]}
    fname, go_pid = resmap[res_path]
    sf = get_file(fname)
    go = sf.objects[go_pid]
    tro = None
    for co in go_comps(sf, go):
        if co.type.name in ("RectTransform", "Transform"):
            tro = co
            break
    ctx = Ctx(sf, tro)
    index_tree(ctx, tro, "")
    root = export_node(ctx, tro)
    out = {"name": name, "canvas": first_canvas(sf, tro), "root": root,
           "source": {"kind": "resources", "path": res_path, "file": fname}}
    return out, ctx, [root]


def export_scene(name, level):
    sf = get_file(level)
    trs = [o for o in sf.objects.values() if o.type.name in ("Transform", "RectTransform")]
    parent = {}
    for o in trs:
        for ch in tt(o)["m_Children"]:
            parent[(sf.name, ch["m_PathID"])] = o
    # scene-wide paths for out-of-tree refs
    ctx = Ctx(sf, None)
    roots = [o for o in trs if tt(o)["m_Father"]["m_PathID"] == 0]
    scene_ctx = Ctx(sf, None)
    for r in roots:
        index_tree(scene_ctx, r, tt(go_of(sf, r))["m_Name"])
    ctx.scene_paths = scene_ctx.paths

    def under_canvas(o):
        p = parent.get(okey(o))
        while p is not None:
            if has(sf, p, "Canvas"):
                return True
            p = parent.get(okey(p))
        return False
    canv = [o for o in trs if has(sf, o, "Canvas") and not under_canvas(o)]
    # keep scene order (depth-first from roots)
    order = {}

    def dfs(o):
        order[okey(o)] = len(order)
        for ch in tt(o)["m_Children"]:
            _, c = resolve(sf, ch)
            if c is not None:
                dfs(c)
    for r in roots:
        dfs(r)
    canv.sort(key=lambda o: order[okey(o)])
    cams = [scene_ctx.paths[okey(go_of(sf, o))][0] for o in trs if has(sf, o, "Camera")]
    # each canvas root gets its own index, so paths are relative to it; refs outside it become ext with scene path
    results = []
    for c in canv:
        cctx = Ctx(sf, c)
        cctx.scene_paths = scene_ctx.paths
        index_tree(cctx, c, "")
        node = export_node(cctx, c)
        rp = scene_ctx.paths[okey(go_of(sf, c))][0]
        ctx.classes.update(cctx.classes)
        ctx.ambiguous |= cctx.ambiguous
        ctx.amb_refs |= cctx.amb_refs
        ctx.null_sprite += [f"{rp}:{x}" for x in cctx.null_sprite]
        ctx.null_tex += [f"{rp}:{x}" for x in cctx.null_tex]
        ctx.comp_count.update(cctx.comp_count)
        results.append((canvas_info(sf, c), node, scene_ctx.paths[okey(go_of(sf, c))][0]))
    out = {"name": name, "canvas": results[0][0], "root": results[0][1],
           "source": {"kind": "scene", "file": level, "rootPath": results[0][2],
                      "sceneRoots": [tt(go_of(sf, r))["m_Name"] for r in roots],
                      "rootScripts": {scene_ctx.paths[okey(go_of(sf, r))][0]: [comp_class(co) for co in go_comps(sf, go_of(sf, r))
                                                                               if co.type.name not in ("Transform", "RectTransform")] for r in roots},
                      "cameras": cams},
           "extraRoots": [{"canvas": ci, "root": nd, "rootPath": rp} for ci, nd, rp in results[1:]]}
    return out, ctx, [r[1] for r in results]


# ---------------------------------------------------------------- probe tree comparison
def probe_count(name, kind, extra):
    if kind == "resources":
        fn = f"{PROBE}/out/tree_res_{extra.replace('/', '_')}.txt"
        if not os.path.exists(fn):
            return None   # no independent probe tree for this prefab (counted by hand in the spec instead)
        lines = open(fn, encoding="utf-8").read().splitlines()
        return [len([l for l in lines if l.strip()])]
    if not os.path.exists(f"{PROBE}/out/tree_scene_{name}.txt"):
        return None   # no independent probe tree for this scene
    lines = open(f"{PROBE}/out/tree_scene_{name}.txt", encoding="utf-8").read().splitlines()
    counts = []
    for rp in extra:
        parts = rp.split("/")
        # walk the indented text to the node at rootPath, then count its subtree
        idx, depth = -1, 0
        start = 0
        for d, part in enumerate(parts):
            for i in range(start, len(lines)):
                l = lines[i]
                ind = (len(l) - len(l.lstrip(" "))) // 2
                if ind == d and l.strip().split("  [")[0].replace(" (inactive)", "") == part:
                    idx, start = i, i + 1
                    break
        depth = len(parts) - 1
        n = 1
        for l in lines[idx + 1:]:
            if (len(l) - len(l.lstrip(" "))) // 2 <= depth:
                break
            n += 1
        counts.append(n)
    return counts


def main():
    only = set(sys.argv[1:])
    summary = []
    for name, res in PREFABS + SCENES:
        if only and name not in only:
            continue
        CUR["screen"] = name
        if res.startswith("level"):
            out, ctx, roots = export_scene(name, res)
            pc = probe_count(name, "scene", [out["source"]["rootPath"]] + [e["rootPath"] for e in out["extraRoots"]])
        else:
            out, ctx, roots = export_prefab(name, res)
            pc = probe_count(name, "resources", res)
        with open(f"{OUT}/{name}.json", "w", encoding="utf-8") as f:
            json.dump(out, f, ensure_ascii=False, indent=1)
        # verify: re-open and count
        back = json.load(open(f"{OUT}/{name}.json", encoding="utf-8"))
        rts = [back["root"]] + [e["root"] for e in back.get("extraRoots", [])]
        nc = [count_nodes(r) for r in rts]
        ok = nc == pc
        summary.append({"name": name, "nodes": nc, "probe": pc, "match": ok,
                        "classes": dict(sorted(ctx.classes.items())), "ambiguous": sorted(ctx.ambiguous),
                        "ambiguous_refs": sorted(ctx.amb_refs), "null_sprite": ctx.null_sprite,
                        "null_tex": ctx.null_tex, "comp_count": dict(ctx.comp_count), "source": out["source"]})
        print(name, "nodes", nc, "probe", pc, "OK" if ok else ("NO PROBE" if pc is None else "MISMATCH"), flush=True)
    for fn, reg in (("sprites.json", SPR), ("textures.json", TEX), ("materials.json", MAT)):
        old = {}
        if only and os.path.exists(f"{OUT}/{fn}"):
            old = json.load(open(f"{OUT}/{fn}", encoding="utf-8"))
        old.update(reg.meta)
        json.dump(old, open(f"{OUT}/{fn}", "w", encoding="utf-8"), ensure_ascii=False, indent=1)
    oldf = json.load(open(f"{OUT}/fonts.json", encoding="utf-8")) if only and os.path.exists(f"{OUT}/fonts.json") else {}
    oldf.update(FNT.meta)
    json.dump(oldf, open(f"{OUT}/fonts.json", "w", encoding="utf-8"), ensure_ascii=False, indent=1)
    oldi = json.load(open(f"{OUT}/fonts_info.json", encoding="utf-8")) if only and os.path.exists(f"{OUT}/fonts_info.json") else {}
    oldi.update(FONT_INFO)
    json.dump(oldi, open(f"{OUT}/fonts_info.json", "w", encoding="utf-8"), ensure_ascii=False, indent=1)
    if not only:
        write_report(summary)
    print("sprites", len(SPR.meta), "textures", len(TEX.meta), "fonts", len(FNT.meta), "materials", len(MAT.meta))
    for k, v in unresolved.items():
        print("UNRESOLVED", k, len(v), collections.Counter(v).most_common(8))


def write_report(summary):
    L = ["# UI export report", "",
         "Generated by `scripts/uiexport.py` from `re/apk/assets/bin/Data` (UnityPy 1.25.4 + TypeTreeGenerator over "
         "`re/dump/DummyDll`). Every value is read from the serialized data; what could not be resolved is listed below.", "",
         "## Screens", "",
         "| Screen | Source | Nodes (export / probe tree) | Image | RawImage | Text | Script | Other comps | Classes |",
         "|---|---|---|---|---|---|---|---|---|"]
    for s in summary:
        cc = s["comp_count"]
        src = s["source"]
        where = f"{src['file']} `{src.get('rootPath') or src.get('path')}`"
        other = sum(v for k, v in cc.items() if k not in ("Image", "RawImage", "Text", "Script"))
        L.append(f"| {s['name']} | {where} | {'+'.join(map(str, s['nodes']))} / {'+'.join(map(str, s['probe'])) if s['probe'] is not None else 'no probe'}"
                 f"{'' if s['match'] else ' MISMATCH'} | {cc.get('Image', 0)} | {cc.get('RawImage', 0)} | {cc.get('Text', 0)} | "
                 f"{cc.get('Script', 0)} | {other} | {len(s['classes'])} |")
    L += ["", f"Assets: {len(SPR.meta)} sprites (`sprites/`, `sprites.json`), {len(TEX.meta)} textures (`textures/`, `textures.json`), "
          f"{len(FNT.meta)} fonts (`fonts/`, `fonts.json`), {len(MAT.meta)} materials (`materials.json`).", "",
          "## Additions to the agreed format (all optional, safe to ignore)", "",
          "- Every comp has `enabled` (the component's m_Enabled). Text and RawImage also carry `material`.",
          "- `rt.posz` only when the local z position is non-zero; plain Transforms also get `trot` next to `tpos`/`tscale`.",
          "- `canvas.uiScaleMode` (1 = ScaleWithScreenSize). Top-level `source` says where the tree came from; scenes add "
          "`source.cameras` (camera GameObject paths, not exported), `source.sceneRoots` and `source.rootScripts` (components on the "
          "scene root above the canvas, e.g. the *Scene controller).",
          "- Scenes with more than one top-level Canvas put the others in `extraRoots: [{canvas, root, rootPath}]` (Loading: "
          "RendererImageCanvas). Refs from one canvas tree into another or to the scene root become `{\"ext\": \"<class> <scene path>\"}`.",
          "- In-tree refs whose path has a same-named sibling somewhere along it also get `ipath` (child indices from the root); "
          "use it instead of the name path there. Ref paths are relative to the exported root (`\"\"` = the root itself).",
          "- Other native components (Canvas, Animator, Camera, GraphicRaycaster is a Script) are `{\"t\":\"Other\",\"type\",\"raw\"}`; "
          "ParticleSystem/ParticleSystemRenderer have no raw.",
          "- Text `font` and raw font PPtrs are the key in `fonts.json`. `fonts_info.json` holds each Font's fallback chain "
          "(FOT-SkipStd-B -> FOTK-YOONGOTHIC760, DFT_YY6, Sarabun-Medium_Custom), font names, size, ascent/descent.",
          "- Text `key` = `StaticTextLocalizer.textId` (dictionary id string) when that localiser targets the TextView; "
          "`textGUID` stays in the localiser's raw. DynamicTextLocalizer has no key (text set by code): key null.",
          "- `sprites.json` entries also have `file`; `textures.json` = {key: {w, h, format (TextureFormat int), file}}. "
          "Material textures are exported to `textures/` too. `materials.json` also gives the source file, keywords and render queue.",
          "", "## Unresolved / null", ""]
    any_unres = False
    for s in summary:
        items = []
        if s["null_sprite"]:
            items.append(f"Image with no sprite (m_Sprite null in data): {', '.join('`' + x + '`' for x in s['null_sprite'])}")
        if s["null_tex"]:
            items.append(f"{len(s['null_tex'])} RawImage(s) with no texture (m_Texture null; set at runtime)")
        if s["ambiguous_refs"]:
            items.append(f"{len(s['ambiguous_refs'])} distinct ref targets under duplicate sibling names "
                         f"({', '.join('`' + a + '`' for a in s['ambiguous'])}); they carry `ipath`")
        for m, n in collections.Counter(unresolved.get(s["name"], [])).items():
            items.append(f"{m}" + (f" (x{n})" if n > 1 else ""))
        if items:
            any_unres = True
            L.append(f"- **{s['name']}**")
            L += [f"  - {x}" for x in items]
    for m in unresolved.get("(global)", []):
        L.append(f"- {m}")
    if not any_unres:
        L.append("- nothing")
    used = sorted({v["shader"] for v in MAT.meta.values()})
    L += ["", f"Shaders referenced by these trees: {', '.join(used)}. Of the 9 AS_UI shaders in FINDINGS, "
          f"{', '.join(x for x in ['AS_UI/FillColor', 'AS_UI/UvRectChangeShader'] if x not in used) or 'none'} are not referenced here.",
          "`Background` and `UIMask` sprites come from the APK's unity_builtin_extra copy (Unity's standard UI sprites).", "",
          "## Script classes per screen", ""]
    for s in summary:
        cls = [k for k in s["classes"] if not k.startswith("native:")]
        nat = [k[7:] for k in s["classes"] if k.startswith("native:")]
        L.append(f"- **{s['name']}** ({len(cls)}): "
                 + ", ".join(k.rsplit('.', 1)[-1] + (f" x{s['classes'][k]}" if s['classes'][k] > 1 else "") for k in cls)
                 + (f"; native: {', '.join(nat)}" if nat else ""))
    allc = sorted({k for s in summary for k in s["classes"] if not k.startswith("native:")})
    L += ["", f"All distinct script classes ({len(allc)}), full names:", "", ", ".join(f"`{k}`" for k in allc), ""]
    open(f"{OUT}/REPORT.md", "w", encoding="utf-8").write("\n".join(L))


if __name__ == "__main__":
    main()
