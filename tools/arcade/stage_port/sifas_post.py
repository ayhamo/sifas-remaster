"""SIFAS Post tracks (Bloom, Live Flare 1-3) -> postfx timeline text for the d3d11 hook (postfx/, ANALYSIS.md
"Hook route"). One clip per line, arcade song time (SIFAS + OFFSET):
  0 start dur intensity threshold softKnee radius antiFlicker            (Bloom)
  K start dur r g b cx cy intensity smoothness roundness rounded         (Live Flare K, K = 1..3)
usage: python sifas_post.py SCENE.json OUT.txt [OFFSET]
"""
import json, sys


def main():
    scene, out = sys.argv[1], sys.argv[2]
    off = float(sys.argv[3]) if len(sys.argv) > 3 else 0.0
    tracks = json.load(open(scene))["tracks"]
    rows = []
    for name, tr in tracks.items():
        clips = tr["clips"] if isinstance(tr, dict) else tr
        if name.endswith("/Post/Bloom"):
            for c in clips:
                f = c["fields"]
                rows.append((0, c["start"], c["duration"], f["intensity"], f["threshold"], f["softKnee"], f["radius"],
                             f["antiFlicker"]))
        for k in (1, 2, 3):
            if name.endswith(f"/Post/Live Flare{k} Track"):
                for c in clips:
                    f = c["fields"]; col = f["color"]; ctr = f["center"]
                    rows.append((k, c["start"], c["duration"], col["r"], col["g"], col["b"], ctr["x"], ctr["y"],
                                 f["intensity"], f["smoothness"], f["roundness"], f["rounded"]))
    rows.sort(key=lambda r: (r[0], r[1]))
    with open(out, "w", newline="\n") as fo:
        fo.write("# SIFAS post timeline (sifas_post.py); arcade time = SIFAS + %.3f s\n" % off)
        for r in rows:
            fo.write("%d %.4f %.4f %s\n" % (r[0], r[1] + off, r[2], " ".join("%.6g" % v for v in r[3:])))
    print("wrote", out, len(rows), "clips")


if __name__ == "__main__":
    main()
