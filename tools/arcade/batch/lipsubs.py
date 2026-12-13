"""Lip tracks of one song: sub number, clip count, first/last time (chart s) and which lineup character it would map to.
Args: <music> <lineup comma>. Diagnostic for 'face tracks all belong to lineup characters' failures."""
import sys
sys.argv = [sys.argv[0], sys.argv[1], "/tmp/x", sys.argv[2], "-", "char"]
src = open("/t/arc_face.py").read().split("# ---- lip clock")[0]
exec(compile(src, "arc_face.py", "exec"))
print("lineup", LINEUP, "character numbers", sorted(own))
for s in sorted(lipsubs):
    cl = lipsubs[s]
    t = [c[0] / FPS for c in cl]
    who = "everyone" if s == 1 else ("char %d%s" % (s - 1, "" if s - 1 in own else "  <-- not in lineup"))
    print("sub %2d  clips %4d  %6.1f .. %6.1f s  %s" % (s, len(cl), min(t) if t else 0, max(t) if t else 0, who))
