"""Count the ACGP / ACMD tags anywhere in the unpacked bytes of cNN.pac and of each per-song dance pack of a member
(live/<m>/cNN_<m>.pac). Run: bash run.sh grep_acgp.py c21 c22 c11 c01"""
import os, sys
sys.path[:0] = ["/t", "/tools"]
import pac_syms
for cc in sys.argv[1:]:
    fs = [f"/g/chr/{cc}/{cc}.pac"] + [f"/g/live/{m}/{cc}_{m}.pac" for m in sorted(os.listdir("/g/live")) if os.path.exists(f"/g/live/{m}/{cc}_{m}.pac")]
    tot = {b"ACGP": 0, b"ACMD": 0}
    for f in fs:
        n = {b"ACGP": 0, b"ACMD": 0}
        for tag, name, p in pac_syms.walk(open(f, "rb").read()):
            for k in n:
                n[k] += p.count(k)
        for k in n:
            tot[k] += n[k]
        if any(n.values()):
            print(cc, os.path.basename(f), n)
    print(cc, "files", len(fs), "total", tot)
