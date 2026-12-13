"""List every entry (tag, name, size, first 4 bytes) of an arcade pac, recursively. Run through drun.sh: ls_pac.py <pac>"""
import sys
sys.path[:0] = ["/t", "/tools"]
import pac_syms
for tag, n, p in pac_syms.walk(open(sys.argv[1], "rb").read()):
    print(tag, n, len(p), p[:4])
