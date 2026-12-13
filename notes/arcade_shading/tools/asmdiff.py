# diff two arcade ll3model shader asm bodies: asmdiff.py <a> <b>  (names like 00010001_10); one name prints the body
import sys, difflib
import os
S = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "shaders") + "/"   # tools/shdump.py writes them
def body(n):
    t = open(S + ("ll3model-" + n if "-" not in n else n) + ".asm", "rb").read().decode("latin1").replace("\r", "")
    k = t.find("ps_5_0")
    if k < 0: k = t.find("vs_5_0")
    return t[k:].splitlines()
if len(sys.argv) == 2:
    print("\n".join(body(sys.argv[1]))); sys.exit()
for l in difflib.unified_diff(body(sys.argv[1]), body(sys.argv[2]), lineterm="", n=1): print(l)
