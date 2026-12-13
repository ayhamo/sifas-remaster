"""Census of decrypted phone bundles (library/raw/lib): UnityFS header flags, block compression types,
SerializedFile versions, type tree presence, streamed textures. Read-only."""
import glob, os, struct, sys, collections
import lz4.block
root = sys.argv[1]
hdr = collections.Counter(); blk = collections.Counter(); sfv = collections.Counter(); n = 0
nodes_ct = collections.Counter()
for f in glob.glob(root + "/**/*.unity3d", recursive=True):
    b = open(f, "rb").read(); n += 1
    p = b.index(b"\0") + 1
    ver = struct.unpack_from(">I", b, p)[0]; p += 4
    q = b.index(b"\0", p); pv = b[p:q]; p = q + 1
    q = b.index(b"\0", p); rv = b[p:q]; p = q + 1
    size, csize, usize, flags = struct.unpack_from(">qIII", b, p); p += 20
    hdr[(ver, pv, rv, flags)] += 1
    if flags & 0x80: bi = b[len(b) - csize:]
    else: bi = b[p:p + csize]
    if flags & 0x3f == 2 or flags & 0x3f == 3: bi = lz4.block.decompress(bi, uncompressed_size=usize)
    elif flags & 0x3f: print("blocksinfo comp", flags & 0x3f, f); continue
    q = 16; nb = struct.unpack_from(">i", bi, q)[0]; q += 4
    for i in range(nb):
        us, cs, fl = struct.unpack_from(">IIH", bi, q); q += 10; blk[fl & 0x3f] += 1
    nn = struct.unpack_from(">i", bi, q)[0]; q += 4
    names = []
    for i in range(nn):
        off, sz, fl = struct.unpack_from(">qqI", bi, q); q += 20
        e = bi.index(b"\0", q); names.append((bi[q:e].decode(), fl)); q = e + 1
    nodes_ct[tuple(sorted(("resS" if nm.endswith(".resS") else "resource" if nm.endswith(".resource") else "sharedAssets" if nm.endswith(".sharedAssets") else "cab", fl) for nm, fl in names))] += 1
print(n, "bundles")
for k, v in hdr.most_common(): print("hdr", k, v)
for k, v in blk.most_common(): print("block comp", k, v)
for k, v in nodes_ct.most_common(12): print("nodes", k, v)
