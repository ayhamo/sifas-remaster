import sys; sys.path[:0] = ["/o/work/deps", "/t", "/dc"]
import export_arc as E
from pac_list import parse_arc
n, model = E.find("/g/chr/c01/d004/d004.pac", "mdl")
print("model", n)
nodes = E.arc_nodes(model)
print(len(nodes), "nodes")
dn, dp = E.find("/g/live/0020/c01_0020.pac", "mot")
mot = E.B.parse_motion(dp)
print("mot", dn, mot["frames"], mot["fps"], len(mot["tracks"]))
names = [x["name"] for x in nodes]
tr = mot["tracks"]
print("animated nodes in model:", sum(1 for x in names if x in tr))
print("tracks not in model:", [k for k in tr if k not in names][:40])
for x in nodes:
    t = tr.get(x["name"], {})
    print(f'{x["name"]:32} parent={x["pname"]:28} tracks={sorted(t.keys())} nkeys={[len(t[k]) for k in sorted(t)]}')
