"""Check the any-stage export (arc_stage_show.py song / stage forms) against the per-stage files: for every stage folder's
cues_<live>.json and dofstage_<music>.txt in <installed>, rebuild them from <staging>/songs/cues_<live>.json,
songs/dofsong_<music>.txt and <staging>/<stage>/stagelink.json the way the player composes them (ArcStageShow.Attach,
ArcStageModel.DofLines) and compare: the cues must equal byte for byte with the stage put back, the DOF lines line for line
(without the comment header). Read only.
usage: .venv/Scripts/python.exe -I -X utf8 notes/arcade_stage/gen/anystage_check.py <installed ArcadeStages> <staging dir>"""
import glob
import json
import os
import sys

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "tools"))
import arc_stage_show as ass  # noqa: E402


def main():
    inst, stg = sys.argv[1:3]
    n = bad = dn = dbad = miss = 0
    for f in sorted(glob.glob(os.path.join(inst, "st*", "cues_*.json"))):
        st = os.path.basename(os.path.dirname(f)); live = os.path.basename(f)[5:-5]
        g = os.path.join(stg, "songs", "cues_%s.json" % live)
        if not os.path.exists(g):
            print("no song file for", st, live); miss += 1; continue
        gen = json.load(open(g, encoding="utf-8"))
        song = {k: v for k, v in gen.items() if k not in ("group", "gate", "slots")}
        n += 1
        if json.dumps(ass.pair_file(song, st)) != open(f, encoding="utf-8").read():
            print("cues differ:", st, live); bad += 1
        music = "%04d" % gen["music"]
        d = os.path.join(inst, st, "dofstage_%s.txt" % music)
        lk = os.path.join(stg, st, "stagelink.json")
        if not os.path.exists(d):
            continue
        if not os.path.exists(lk):
            print("no stagelink for", st); miss += 1; continue
        link = json.load(open(lk, encoding="utf-8"))
        body = [l for l in open(os.path.join(stg, "songs", "dofsong_%s.txt" % music), encoding="utf-8").read().splitlines() if l and not l.startswith("#")]
        group = int(body[0].split()[1]); body = body[1:]
        tex = [l for l in body if l.startswith("flaretex ")]; body = [l for l in body if not l.startswith("flaretex ")]
        want = [l for l in open(d, encoding="utf-8").read().splitlines() if l.strip() and not l.startswith("#")]
        dn += 1
        if ass.compose_dof(link, group, tex, body) != want:
            print("dof differs:", st, music); dbad += 1
    print(f"cues: {n} compared, {bad} differ; dof: {dn} compared, {dbad} differ; {miss} missing inputs")


if __name__ == "__main__":
    main()
