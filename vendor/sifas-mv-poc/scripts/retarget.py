"""Copy decrypted MV bundles and mark them as built for Windows 64-bit (BuildTarget 19) so a PC player loads them.
Usage: python -I retarget.py <mv_dir> <out_dir>
Only the target-platform field in each serialized file header changes; the content is untouched.
"""
import json, os, shutil, sys
import UnityPy
from UnityPy.enums import TextureFormat

import re, struct
import lz4.block

GLES3, GLCORE = 9, 15  # ShaderCompilerPlatform
# ShaderGpuProgramType: GLES3 -> GLCore41, GLES31/GLES31AEP -> GLCore43
PROG_TYPE = {4: 7, 3: 8, 2: 8}


def _align(b, n=4):
    return b + b"\0" * (-len(b) % n)


def _patch_subprogram(sub):
    """One serialized GPU program (Unity 2018.4 layout): relabel GLES3 -> GLCore and fix the #version line."""
    p = 0
    version, ptype = struct.unpack_from("<ii", sub, 0); p = 8 + 12
    if version >= 201608170: p += 4
    n = struct.unpack_from("<i", sub, p)[0]; p += 4
    for _ in range(n):
        ln = struct.unpack_from("<i", sub, p)[0]; p += 4 + ln; p += -p % 4
    head = bytearray(sub[:p])
    struct.pack_into("<i", head, 4, PROG_TYPE.get(ptype, ptype))
    ln = struct.unpack_from("<i", sub, p)[0]
    code = sub[p + 4:p + 4 + ln]
    rest = sub[p + 4 + ln + (-(p + 4 + ln) % 4):]
    code = re.sub(rb"#version 300 es", b"#version 410", code)
    code = re.sub(rb"#version 31\d es", b"#version 430", code)
    return bytes(head) + struct.pack("<i", len(code)) + _align(code) + rest


def gles3_to_glcore(t):
    """Rewrite a Shader typetree so its GLES3 programs load on a desktop OpenGL (GLCore) device. Returns True if changed."""
    if GLES3 not in t["platforms"]:
        return False
    blob = bytes(t["compressedBlob"])
    new_blob, offs, clens, dlens = b"", [], [], []
    for i, plat in enumerate(t["platforms"]):
        raw = lz4.block.decompress(blob[t["offsets"][i]:t["offsets"][i] + t["compressedLengths"][i]], uncompressed_size=t["decompressedLengths"][i])
        if plat == GLES3:
            count = struct.unpack_from("<i", raw, 0)[0]
            entries = [struct.unpack_from("<ii", raw, 4 + 8 * k) for k in range(count)]
            subs = [_patch_subprogram(raw[o:o + l]) for o, l in entries]
            body, table, pos = b"", b"", 4 + 8 * count
            for s in subs:
                table += struct.pack("<ii", pos + len(body), len(s)); body += s
            raw = struct.pack("<i", count) + table + body
        comp = lz4.block.compress(raw, store_size=False)
        offs.append(len(new_blob)); clens.append(len(comp)); dlens.append(len(raw)); new_blob += comp
    t["platforms"] = [GLCORE if p == GLES3 else p for p in t["platforms"]]
    t["offsets"], t["compressedLengths"], t["decompressedLengths"] = offs, clens, dlens
    t["compressedBlob"] = list(new_blob)
    for ss in t["m_ParsedForm"]["m_SubShaders"]:
        for ps in ss["m_Passes"]:
            for k in ("progVertex", "progFragment", "progGeometry", "progHull", "progDomain"):
                for sp in ps.get(k, {}).get("m_SubPrograms", []):
                    sp["m_GpuProgramType"] = PROG_TYPE.get(sp["m_GpuProgramType"], sp["m_GpuProgramType"])
    return True


WIN64 = 19
PHONE_FORMATS = {34, 45, 46, 47} | set(range(48, 60)) | {64, 65}
CRUNCHED = {64, 65}  # ETC_RGB4Crunched, ETC2_RGBA8Crunched


def decode_mips(data, fmt, w, h, mips):
    """Decode every mip level of an ETC/ETC2/ASTC Texture2D to RGBA32, in Unity's level order and row order."""
    import texture2ddecoder as t2d
    if 48 <= fmt <= 59:  # ASTC_RGB_4x4..12x12 (48-53), ASTC_RGBA_4x4..12x12 (54-59)
        b = (4, 5, 6, 8, 10, 12)[(fmt - 48) % 6]; bw = bh = b; bpb = 16
        dec = lambda d, x, y: t2d.decode_astc(d, x, y, bw, bh)
    else:
        bw = bh = 4; bpb = 16 if fmt == 47 else 8
        dec = {34: t2d.decode_etc1, 45: t2d.decode_etc2, 46: t2d.decode_etc2a1, 47: t2d.decode_etc2a8}[fmt]
    out, off = bytearray(), 0
    for i in range(max(1, mips)):
        x, y = max(1, w >> i), max(1, h >> i)
        n = -(-x // bw) * -(-y // bh) * bpb
        if off + n > len(data):
            raise ValueError("mip %d of %dx%d fmt %d: data too short (%d > %d)" % (i, w, h, fmt, off + n, len(data)))
        bgra = dec(data[off:off + n], x, y); off += n
        rgba = bytearray(bgra); rgba[0::4] = bgra[2::4]; rgba[2::4] = bgra[0::4]
        out += rgba
    if off != len(data):
        raise ValueError("%dx%d fmt %d mips %d: %d bytes used of %d" % (w, h, fmt, mips, off, len(data)))
    return bytes(out)


def convert(src_file, out, converted=None):
    """Retarget one decrypted bundle to Windows: platform field, phone textures -> RGBA32, GLES3 shaders -> GLCore.
    Returns the number of shaders patched."""
    converted = {} if converted is None else converted
    shaders = 0
    env = UnityPy.load(src_file)
    for f in env.files.values():
        for sf in getattr(f, "files", {}).values():
            if hasattr(sf, "target_platform"):
                sf.target_platform = WIN64
                sf._m_target_platform = WIN64  # the field UnityPy actually writes on save
                # touch one object so UnityPy re-serializes this file (and its header) on save
                obj = next(iter(sf.objects.values()), None)
                if obj is not None:
                    obj.set_raw_data(obj.get_raw_data())
    # phone-only texture formats (ETC/ETC2/ASTC) -> uncompressed RGBA32 that any PC GPU reads, whole mip chain kept
    for obj in env.objects:
        if obj.type.name == "Shader":
            st = obj.read_typetree()
            if gles3_to_glcore(st):
                obj.save_typetree(st); shaders += 1
            continue
        if obj.type.name != "Texture2D":
            continue
        tex = obj.read()
        fmt = int(tex.m_TextureFormat)
        if fmt in CRUNCHED:
            continue  # Unity on PC unpacks crunched ETC/ETC2 itself, with its whole mip chain (STANDALONE_DOWNLOAD_TEST variant G)
        if fmt in PHONE_FORMATS:
            # Every mip level is decoded: the game samples these mip chains (trilinear/aniso); a level-0-only texture
            # aliases when minified (the Snow halation tree LEDs sparkled, library/docs/FLICKER_CHECK.md).
            raw = tex.get_image_data() if hasattr(tex, "get_image_data") else tex.image_data   # UnityPy 1.2x / 1.10
            data = decode_mips(bytes(raw), fmt, tex.m_Width, tex.m_Height, tex.m_MipCount)
            tex.image_data = data
            tex.m_CompleteImageSize = len(data)
            tex.m_TextureFormat = TextureFormat.RGBA32
            if tex.m_StreamData is not None:
                tex.m_StreamData.path = ""; tex.m_StreamData.offset = 0; tex.m_StreamData.size = 0
            tex.save()
            converted[fmt] = converted.get(fmt, 0) + 1
    os.makedirs(os.path.dirname(out), exist_ok=True)
    data = env.file.save(packer="lz4")
    tmp = out + ".part"
    open(tmp, "wb").write(data)
    check = UnityPy.load(tmp)
    tps = {str(sf.target_platform) for f in check.files.values() for sf in getattr(f, "files", {}).values() if hasattr(sf, "target_platform")}
    if tps != {"19"} and tps != {"BuildTarget.StandaloneWindows64"}:
        print("WARN", src_file, tps)
    os.replace(tmp, out)
    return shaders


if __name__ == "__main__":
    src, dst = sys.argv[1], sys.argv[2]
    man = json.load(open(os.path.join(src, "manifest.json")))
    os.makedirs(dst, exist_ok=True)
    shutil.copy(os.path.join(src, "manifest.json"), os.path.join(dst, "manifest.json"))
    converted, done, skipped, shaders_done = {}, 0, 0, 0
    for a in man["assets"]:
        out = os.path.join(dst, a["file"])
        if os.path.exists(out) and os.path.getmtime(out) >= os.path.getmtime(os.path.join(src, a["file"])):
            skipped += 1; continue   # already converted (re-runs after adding suits only touch new bundles)
        shaders_done += convert(os.path.join(src, a["file"]), out, converted)
        done += 1
    print("retargeted", done, "bundles (", skipped, "unchanged ); converted textures by source format:", converted, "; shaders GLES3->GLCore:", shaders_done)
