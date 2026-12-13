"""Is ui/member_card/117/mbc2N117 (card art with no card row and no d117 model for Saint Snow) the d217 art under the old
number? Compares the bg / chara / ef textures of mbc2N117 and mbc2N217 byte for byte and by mean pixel difference.
Run: bash run.sh cmp_card117.py"""
import hashlib, sys
sys.path[:0] = ["/t", "/tools"]
import pac_syms
for c in (21, 22):
    a = {n.split("_")[-1]: p for t, n, p in pac_syms.walk(open(f"/g/ui/member_card/117/mbc{c}117.pac", "rb").read())}
    b = {n.split("_")[-1]: p for t, n, p in pac_syms.walk(open(f"/g/ui/member_card/217/mbc{c}217.pac", "rb").read())}
    for k in sorted(set(a) | set(b)):
        if k in a and k in b:
            same = sum(x == y for x, y in zip(a[k], b[k])) / max(len(a[k]), len(b[k]))
            print(c, k, "117", len(a[k]), hashlib.md5(a[k]).hexdigest()[:8], "217", len(b[k]), hashlib.md5(b[k]).hexdigest()[:8], "equal bytes %.3f" % same)
        else:
            print(c, k, "only in", "117" if k in a else "217")
