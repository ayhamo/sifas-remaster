"""The outfits' illumination materials (dress event 16.1.70) -> <out>/dress_illum.json for ArcStageDress.cs (switch -arcstage).

ll3.exe cbca0 (costume load) reads the outfit's dress_data.bin: s_illumination_data is 8 x char* material names (64 bytes);
cc150 adds one 0x34-byte entry per name to the character's list (+0x30 of the object at character +0xb0): the material's
gEmissionColor (rgba) and a fade (from, value, to, time, frames, ease 0 = linear (c81f0), active, dirty), and writes the
material's gEmissionColor with alpha 0. cc410 (per frame, from bbbc0 with the character's frame step) advances the fade
(c98c0) and writes gEmissionColor = (r, g, b, a x value). The dress event turns the fade to 1 (13e1f0) or 0 (13e280).
Only the d106 outfits (HAPPY PARTY TRAIN, the nine Aqours girls) have the symbol.
usage: .venv/Scripts/python.exe -I -X utf8 notes/arcade_stage/gen/dress_illum.py <out dir>
Writes {"v": 1, "outfits": [{"key": "c<member>_<series>", "mats": [names]}]}; member as the outfit folders of ArcadeOutfits
(arcade c01-c09 as is, c11-c19 -> 101-109)."""
import glob
import json
import os
import struct
import sys

sys.path[:0] = [(__import__("os").environ["SIFAS_DEV"] + r"/notes/arcade_coverage/render/scripts")]
import arclib  # noqa: E402


def syms(m):
    """symbol table of a dress_data.bin (as tools/arcade/efx/efx_export.py syms)"""
    out, p = {}, 0x0C
    while m[p:p + 4] == b"SYM\0":
        _sz, _fl, doff, noff, _h, dsz = struct.unpack_from("<IIQQII", m, p + 4)
        p += 36
        out[m[noff:m.index(b"\0", noff)].decode()] = (doff, dsz)
    return out


def main():
    out = []
    for f in sorted(glob.glob(arclib.G + "/chr/c*/d*/d*.pac")):
        parts = f[len(arclib.G) + 1:].replace("\\", "/").split("/")
        arc_id, series = int(parts[1][1:]), parts[2]
        member = arc_id if arc_id < 10 else arc_id + 90 if 11 <= arc_id <= 19 else None
        if member is None:
            continue
        for p, _mg, _nn, d in arclib.tree(open(f, "rb").read()):
            if not p.endswith("dress_data.bin"):
                continue
            sy = syms(d)
            if "s_illumination_data" not in sy:
                continue
            off, size = sy["s_illumination_data"]
            assert size == 64, (f, size)
            mats = []
            for k in range(8):
                q = struct.unpack_from("<Q", d, off + 8 * k)[0]
                if 0 < q < len(d) and d[q]:
                    mats.append(d[q:d.index(b"\0", q)].decode("latin1"))
            out.append({"key": "c%d_%s" % (member, series), "mats": mats})
    dest = os.path.join(sys.argv[1], "dress_illum.json")
    assert "unity/build" not in os.path.abspath(dest).replace("\\", "/").lower(), "never write into unity/Build"
    with open(dest, "w", encoding="utf-8") as fo:
        json.dump({"v": 1, "outfits": out}, fo, indent=1)
    print(dest, len(out), "outfits:", " ".join(o["key"] for o in out))


if __name__ == "__main__":
    main()
