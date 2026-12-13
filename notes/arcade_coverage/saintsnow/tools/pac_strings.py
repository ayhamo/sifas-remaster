"""Printable ASCII strings (>= 6 chars) of every unpacked entry of a pac, unique, filtered by an optional regex.
Run: bash run.sh pac_strings.py <pac> [regex]"""
import re, sys
sys.path[:0] = ["/t", "/tools"]
import pac_syms
rx = re.compile(sys.argv[2]) if len(sys.argv) > 2 else None
seen = set()
for tag, name, p in pac_syms.walk(open(sys.argv[1], "rb").read()):
    for m in re.finditer(rb"[\x20-\x7e]{6,}", p):
        s = m.group().decode()
        if s not in seen and (rx is None or rx.search(s)):
            seen.add(s); print(tag, name, s)
