"""BMD (mad) node groups of a dress pac: {u16 id, u16 n, u32 offset of n u16 node indices} at mad+0x20, count u16 at +0x0c
(arcshade.hidden_nodes). Run: bash run.sh ss_groups.py <pac> ..."""
import struct, sys
sys.path[:0] = ["/t", "/tools"]
import pac_syms
for pac in sys.argv[1:]:
    for tag, name, p in pac_syms.walk(open(pac, "rb").read()):
        if tag != "BMD" or p[:4] != b"mad\0":
            continue
        ng, og = struct.unpack_from("<H", p, 0xc)[0], struct.unpack_from("<I", p, 0x20)[0]
        gs = []
        for g in range(ng):
            gid, n, off = struct.unpack_from("<HHI", p, og + 8 * g)
            gs.append((gid, list(struct.unpack_from("<%dH" % n, p, off))))
        print(pac, name, ng, "groups:", gs)
