"""Rename the installed lyrics from <live>.<lang>.lrc to <live> <title>.<lang>.lrc (lrc_common.lrc_path; the player reads both
forms since c3007d9, older players only the first). Idempotent; a target that exists already is left alone and reported. The
player's test file (<live>.test*.lrc) and a default <live>.lrc keep their names (a titled name must carry its language).
Run: .venv/Scripts/python.exe -I -X utf8 tools/lyrics/rename_titled.py [--dry]"""
import os, sys
sys.path.insert(0, os.path.dirname(__file__))
from lrc_common import LYRICS_DIR, lrc_path, parse_name


def main():
    dry = "--dry" in sys.argv
    moved = kept = clash = 0
    for f in sorted(os.listdir(LYRICS_DIR)):
        p = parse_name(f)
        if p is None or not p[1] or p[1].startswith("test"):
            continue
        live, lang = p
        dst = lrc_path(live, lang)
        if os.path.basename(dst) == f:
            kept += 1; continue
        if os.path.exists(dst):
            clash += 1; print("exists, left:", f, "->", os.path.basename(dst)); continue
        if not dry:
            os.rename(os.path.join(LYRICS_DIR, f), dst)
        moved += 1
    print("%s %d, already titled %d, clashes %d" % ("would rename" if dry else "renamed", moved, kept, clash))


if __name__ == "__main__":
    main()
