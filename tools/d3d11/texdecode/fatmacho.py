"""Joins thin Mach-O files (one architecture each) into one universal ("fat") file, as Apple's lipo -create does.
Usage: python -I fatmacho.py <out> <thin1> <thin2> ...   (used by build_macos.sh; lipo only exists on a Mac / in LLVM)"""
import struct, sys

MH_MAGIC_64 = 0xFEEDFACF
ALIGN = 14   # 2^14 = 16 KiB, the page size of arm64 Macs (lipo's default alignment for arm64 and x86_64)

def main(out, thins):
    parts = []
    for f in thins:
        b = open(f, "rb").read()
        magic, cputype, cpusub = struct.unpack("<III", b[:12])
        if magic != MH_MAGIC_64: sys.exit(f + ": not a 64-bit little-endian Mach-O file")
        parts.append((cputype, cpusub, b))
    if len({p[0] for p in parts}) != len(parts): sys.exit("two inputs have the same CPU type")
    head = struct.pack(">II", 0xCAFEBABE, len(parts))
    off = 1 << ALIGN; table = b""; body = b""; pos = off
    for cputype, cpusub, b in parts:
        table += struct.pack(">IIIII", cputype, cpusub, pos, len(b), ALIGN)
        pad = (-(pos + len(b))) % (1 << ALIGN)
        body += b + b"\0" * pad; pos += len(b) + pad
    data = head + table
    open(out, "wb").write(data + b"\0" * (off - len(data)) + body)
    print("universal", out, ", ".join("cpu 0x%x: %d bytes" % (p[0], len(p[2])) for p in parts))

if __name__ == "__main__":
    if len(sys.argv) < 4: sys.exit(__doc__)
    main(sys.argv[1], sys.argv[2:])
