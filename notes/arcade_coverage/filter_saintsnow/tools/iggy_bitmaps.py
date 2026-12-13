"""Export the embedded bitmaps of an arcade Iggy (.iggy, RAD Iggy 0x900, 64-bit) file as PNGs.

Layout (read from the arcade files, ui_entrance.pac / ui_setup.pac): a bitmap object starts with the marker ff04 (u16
04 ff) followed by its u16 character id; 0x20 bytes after the marker come u16 width, u16 height, 4 format bytes, two
1.0f, then at +0x48 u64 0x10 (data offset) and u64 the deflate size, and at +0x58 the zlib stream (78 da) of
width * height RGBA bytes (premultiplied alpha; un-premultiplied here). JPEG bitmaps (ff d8 ff) are not handled.
usage: python -I -X utf8 iggy_bitmaps.py <file.iggy> <out dir>
Writes <out dir>/<iggy name>_<id>_<w>x<h>.png and prints one line per bitmap."""
import os
import struct
import sys
import zlib

from PIL import Image


def bitmaps(b):
    """yield (offset, id, w, h, rgba bytes)"""
    p = 0
    while True:
        p = b.find(b"\x04\xff", p)
        if p < 0: return
        q = p + 0x58
        if p % 8 == 0 and q + 2 <= len(b) and b[q] == 0x78 and b[q + 1] in (0x01, 0x5e, 0x9c, 0xda) \
                and struct.unpack_from("<Q", b, p + 0x48)[0] == 0x10:
            cid = struct.unpack_from("<H", b, p + 2)[0]
            w, h = struct.unpack_from("<HH", b, p + 0x20)
            n = struct.unpack_from("<Q", b, p + 0x50)[0]
            try:
                raw = zlib.decompress(b[q:q + n])
            except zlib.error:
                raw = b""
            if w and h and len(raw) == w * h * 4:
                yield p, cid, w, h, raw
                p = q + n; continue
        p += 2


def to_image(w, h, raw):
    """premultiplied RGBA bytes -> straight-alpha image"""
    import numpy as np
    arr = np.asarray(Image.frombytes("RGBA", (w, h), raw)).astype(np.float32)
    al = arr[..., 3:4]
    rgb = np.where(al > 0, np.clip(arr[..., :3] * 255.0 / np.maximum(al, 1), 0, 255), 0)
    out = np.concatenate([rgb, al], axis=2).round().astype(np.uint8)
    return Image.fromarray(out, "RGBA")


def main():
    src, dst = sys.argv[1], sys.argv[2]
    os.makedirs(dst, exist_ok=True)
    b = open(src, "rb").read()
    stem = os.path.splitext(os.path.basename(src))[0]
    for p, cid, w, h, raw in bitmaps(b):
        name = "%s_%d_%dx%d.png" % (stem, cid, w, h)
        to_image(w, h, raw).save(os.path.join(dst, name))
        print("%08x id %d %dx%d %s" % (p, cid, w, h, name))


if __name__ == "__main__":
    main()
