"""Stage picker pictures of the arcade stages: <out>/stNNN/thumb.png for every stNNN folder of <stages dir> (read only).

  * the arcade's own picture: ui/ui_stage_thumbnail.pac texture stage_<NNN> (576x324), NNN = the s_stage_datas row id = the
    stage file id for rows 1-19 and 101-112 (gen/stage_table.py); the Saint Snow rows 301-312 use the files st101-st112, so
    those folders have the 101-112 picture. (The pack's stage_gimmick_<NNN> squares and stage_010 / stage_020, which have no
    stage file, are not used.)
  * the 6 stage files no table row names (st090, st091, st113, st190, st290, st300) have no arcade picture: a frame of the empty
    stage, rendered by the player (-nomembers, -arcstage stNNN, 91430 at 10 s with the arcade camera: its wide front shot),
    given as <frames dir>/thumb_stNNN/rec_010.000.png, scaled to 576x324. st113 (a sea of clouds) is all sky and cloud floor
    at 10 s; its 40 s frame shows the starry sky over the clouds (TIMES, frames dir thumb_st113/rec_040.000.png).
    st090 is a plain white backdrop and st190 / st290 plain green ones in every frame.

usage: .venv/Scripts/python.exe -I -X utf8 notes/arcade_stage/thumbs/stage_thumbs.py <stages dir> <frames dir> <out dir> [sheet.png]
Then copy <out>/stNNN/thumb.png into unity/Build/ArcadeStages/stNNN (UiDeckPopups.ArcStageThumb)."""
import os
import sys

sys.path[:0] = [(__import__("os").environ["ARCADE_ROOT"] + r"/ref/love-live-sif-pc/repository/tools"),
                os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "..", "tools", "arcade", "batch")]
from PIL import Image  # noqa: E402
import pac_syms  # noqa: E402
from tex2png import decode  # noqa: E402

G = (__import__("os").environ["ARCADE_ROOT"] + r"/Love Live! School idol festival ~after school ACTIVITY~")
SIZE = (576, 324)
TIMES = {"st113": "040.000"}   # the frame time per stage, default 010.000


def main():
    stages, frames, out = sys.argv[1:4]
    sheet = sys.argv[4] if len(sys.argv) > 4 else None
    tex = {name: p for tag, name, p in pac_syms.walk(open(G + "/ui/ui_stage_thumbnail.pac", "rb").read()) if tag == "tex"}
    made, miss = [], []
    for st in sorted(d for d in os.listdir(stages) if d.startswith("st") and os.path.isdir(os.path.join(stages, d))):
        key = "stage_" + st[2:]
        if key in tex:
            im, src = decode(tex[key]).convert("RGB"), key
        else:
            f = os.path.join(frames, "thumb_" + st, "rec_%s.png" % TIMES.get(st, "010.000"))
            if not os.path.exists(f):
                miss.append(st); continue
            im, src = Image.open(f).convert("RGB"), "frame"
        if im.size != SIZE:
            im = im.resize(SIZE, Image.LANCZOS)
        os.makedirs(os.path.join(out, st), exist_ok=True)
        im.save(os.path.join(out, st, "thumb.png"))
        made.append((st, src, im))
        print(st, src)
    print(len(made), "pictures,", sum(1 for m in made if m[1] == "frame"), "from frames; missing:", miss or "none")
    if sheet and made:
        tw, th, w = 288, 162, 6
        s = Image.new("RGB", (w * tw, ((len(made) + w - 1) // w) * th))
        for i, (_st, _src, im) in enumerate(made):
            s.paste(im.resize((tw, th)), ((i % w) * tw, (i // w) * th))
        s.save(sheet)
    if miss:
        raise SystemExit(1)


if __name__ == "__main__":
    main()
