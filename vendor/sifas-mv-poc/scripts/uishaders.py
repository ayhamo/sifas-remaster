"""Dump the GLSL of the game's UI shaders (the materials in library/ui/export/materials.json) for porting.

Writes library/ui/shaders/<safe shader name>/:
  form.json                     parsed ShaderLab form (properties, passes, render state, keywords per subprogram)
  p<pass>_<vert|frag>_<i>.glsl  each GLES3 subprogram's source (one file per keyword variant)
Run (throwaway container):
  MSYS_NO_PATHCONV=1 docker run --rm -v (__import__("os").environ["SIFAS_DEV"] + r"/vendor/sifas-mv-poc:/work") -w /work python:3.12-slim \
    bash -c "pip install -q UnityPy==1.25.4 TypeTreeGeneratorAPI lz4 && python -I scripts/uishaders.py"
"""
import json, os, re, struct, sys
import lz4.block
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import uiexport as U

OUT = f"{U.ROOT}/library/ui/shaders"
GLES3 = 9


def subprograms(t):
    """GLES3 blob -> list of raw subprogram bytes (index = m_BlobIndex)."""
    i = t["platforms"].index(GLES3)
    blob = bytes(t["compressedBlob"])
    raw = lz4.block.decompress(blob[t["offsets"][i]:t["offsets"][i] + t["compressedLengths"][i]],
                               uncompressed_size=t["decompressedLengths"][i])
    count = struct.unpack_from("<i", raw, 0)[0]
    return [raw[o:o + l] for o, l in (struct.unpack_from("<ii", raw, 4 + 8 * k) for k in range(count))]


def glsl(sub):
    """Unity 2018.4 serialized program: version, type, 3 ints, [int], keywords, then the code string."""
    p = 0
    version, ptype = struct.unpack_from("<ii", sub, 0); p = 8 + 12
    if version >= 201608170: p += 4
    n = struct.unpack_from("<i", sub, p)[0]; p += 4
    kws = []
    for _ in range(n):
        ln = struct.unpack_from("<i", sub, p)[0]; kws.append(sub[p + 4:p + 4 + ln].decode()); p += 4 + ln; p += -p % 4
    ln = struct.unpack_from("<i", sub, p)[0]
    return kws, sub[p + 4:p + 4 + ln].decode("utf-8", "replace")


def plain(v):
    if isinstance(v, dict): return {k: plain(x) for k, x in v.items()}
    if isinstance(v, list): return [plain(x) for x in v]
    if isinstance(v, (bytes, bytearray)): return v.hex()
    return v


def main():
    mats = json.load(open(f"{U.OUT}/materials.json", encoding="utf-8"))
    done = set()
    for mname, m in mats.items():
        sf = U.get_file(m["file"])
        if sf is None:
            print("no file", m["file"]); continue
        mo = next((o for o in sf.objects.values() if o.type.name == "Material" and o.peek_name() == mname), None)
        if mo is None:
            print("no material", mname); continue
        fn, so = U.resolve(sf, U.tt(mo)["m_Shader"])
        if so is None:
            print("no shader for", mname); continue
        t = U.tt(so)
        name = t["m_ParsedForm"]["m_Name"]
        if name in done:
            continue
        done.add(name)
        d = f"{OUT}/{re.sub(r'[^A-Za-z0-9_.()-]', '_', name)}"
        os.makedirs(d, exist_ok=True)
        subs = subprograms(t) if GLES3 in t["platforms"] else []
        form = plain(t["m_ParsedForm"])
        for ss in form["m_SubShaders"]:
            for pi, ps in enumerate(ss["m_Passes"]):
                for k, tag in (("progVertex", "vert"), ("progFragment", "frag")):
                    for vi, sp in enumerate(ps.get(k, {}).get("m_SubPrograms", [])):
                        if sp["m_BlobIndex"] < len(subs):
                            kws, code = glsl(subs[sp["m_BlobIndex"]])
                            sp["file"] = f"p{pi}_{tag}_{vi}.glsl"; sp["keywords_in_blob"] = kws
                            open(f"{d}/{sp['file']}", "w", encoding="utf-8").write(code)
        json.dump(form, open(f"{d}/form.json", "w", encoding="utf-8"), indent=1)
        print(mname, "->", name, "subprograms", len(subs))


if __name__ == "__main__":
    main()
