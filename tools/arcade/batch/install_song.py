"""Install one exported song into the player's data folder (<build>/Arcade/<live>): the one install step of song.sh,
nomv_song.sh and hd_song.sh. Host venv, plain host paths:
  install_song.py <export dir (songs/<music>)> <music 4-digit> <target dir (<build>/Arcade/<live>)> [--need stage.txt,...] [--hd]

What it does, on a copy of the installed folder (<target>.new), which replaces the installed one only when every step worked
(a failed copy leaves the installed song as it was):
  dance (arc_dance.py), always rewritten: every c*.arcd and its sidecars c*.arcs (finger scale) / c*.arct (twist helpers),
     <music>.arcc, <music>.arci (Camera_Interest; only when the camera has one), face_<music>.txt (arc_face.py),
     offset.txt (check_song.py). The installed c*.arcd / .arcs / .arct and <music>.arci the export does not have are
     removed (another lineup's member, a re-export without scale / twist / interest), so no sidecar of an older export is
     left beside a new .arcd.
  stage.txt, <music>.hca (arc_stage.py / arc_wav.py, borrowed-stage songs; the arcade's own HCA stream, decoded by the player): copied when the export has them (--need makes them
     required), else the installed ones are kept.
  hd/ (hd_export.py, --hd): the export's hd/ replaces the installed one.
  files of the other steps, copied only when the export has them and kept as installed otherwise:
     dofcue_<music>.txt (arc_dof.py) and the flare PNGs its 'flaretex' lines name;
     props_<music>.txt (arc_props.py) and what it names: 'prop' .arch files, the PNGs those .arch files name, '<key>/'
     folders (phys.json), 'trailfile' .bin, 'trailtex' PNGs.
     When the export rewrites one of these, the files the installed version named and the new one does not are removed.
Nothing else in the installed folder is touched. Refuses a target that is (or sits in) a link / junction: a test build links
Arcade (or single songs) to the installed unity/Build, and writing through it would change that build.
"""
import argparse
import glob
import os
import shutil
import struct
import sys

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
from szpack import read_bytes  # noqa: E402  (installed .arch files may be packed)


def is_link(p):
    return os.path.islink(p) or (hasattr(os.path, "isjunction") and os.path.isjunction(p))


def arch_textures(path):
    """PNG names an .arch (v1 / v2 / v3, plain or SZPK) lists: after the node table, i32 nTex, nTex x str."""
    b = read_bytes(path)
    if b[:4] != b"ARCH":
        raise ValueError(f"{path}: not an .arch")
    o = 8
    n = struct.unpack_from("<i", b, o)[0]; o += 4
    for _ in range(n):
        o += 1 + b[o]          # str name
        o += 4 + 40            # i32 parent, 3f pos, 4f rot, 3f scale
    nt = struct.unpack_from("<i", b, o)[0]; o += 4
    out = []
    for _ in range(nt):
        ln = b[o]; out.append(b[o + 1:o + 1 + ln].decode("ascii")); o += 1 + ln
    return out


def owned_dofcue(d, music):
    """dofcue_<music>.txt and its flare PNGs (relative names), [] when there is no file."""
    f = os.path.join(d, f"dofcue_{music}.txt")
    if not os.path.isfile(f):
        return []
    names = [os.path.basename(f)]
    for line in open(f, encoding="utf-8"):
        t = line.split()
        if len(t) >= 3 and t[0] == "flaretex":
            names.append(t[2])
    return names


def owned_props(d, music):
    """props_<music>.txt and every file / folder it names (relative names), [] when there is no file."""
    f = os.path.join(d, f"props_{music}.txt")
    if not os.path.isfile(f):
        return []
    names = [os.path.basename(f)]
    for line in open(f, encoding="utf-8"):
        t = line.split()
        if len(t) >= 3 and t[0] == "prop":
            names.append(t[2])
            if os.path.isfile(os.path.join(d, t[2])):
                names += arch_textures(os.path.join(d, t[2]))
            if os.path.isdir(os.path.join(d, t[1])):
                names.append(t[1])          # <key>/phys.json
        elif len(t) >= 4 and t[0] == "trailfile":
            names.append(t[3])
        elif len(t) >= 3 and t[0] == "trailtex":
            names.append(t[2])
    return list(dict.fromkeys(names))


def rm(p):
    if os.path.isdir(p) and not is_link(p):
        shutil.rmtree(p)
    elif os.path.lexists(p):
        os.remove(p)


def cp(src, dst):
    if os.path.isdir(src):
        shutil.copytree(src, dst)
    else:
        shutil.copy2(src, dst)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("src"); ap.add_argument("music"); ap.add_argument("dst")
    ap.add_argument("--need", default="", help="comma list of files the export must have (stage.txt, <music>.hca)")
    ap.add_argument("--hd", action="store_true", help="install the export's hd/ (HD girls, hd_export.py)")
    a = ap.parse_args()
    S, M, T = os.path.abspath(a.src), a.music, os.path.abspath(a.dst)
    for x in (T, os.path.dirname(T)):
        if is_link(x):
            sys.exit(f"{x} is a link (junction): install into the folder it points to instead")
    need = [f"{M}.arcc", f"face_{M}.txt", "offset.txt"] + [n for n in a.need.split(",") if n]
    dances = sorted(os.path.basename(p) for p in glob.glob(os.path.join(S, "c*.arcd")))
    missing = [n for n in need if not os.path.isfile(os.path.join(S, n))] + ([] if dances else ["c*.arcd"])
    if a.hd and not os.path.isdir(os.path.join(S, "hd")):
        missing.append("hd/")
    if missing:
        sys.exit(f"not installed: {S} has no " + ", ".join(missing))
    # the other steps' file sets, checked before anything is copied (a name the export lists but does not have stops here)
    groups = []
    for own in (owned_dofcue, owned_props):
        new = own(S, M)
        if new:
            lost = [n for n in new if not os.path.exists(os.path.join(S, n))]
            if lost:
                sys.exit(f"not installed: {new[0]} names files the export does not have: " + ", ".join(lost))
            groups.append((new, own(T, M) if os.path.isdir(T) else []))
    N = T + ".new"
    rm(N)
    try:
        if os.path.isdir(T):
            shutil.copytree(T, N, symlinks=True)
        else:
            os.makedirs(N)
        log = []
        # dance: the installed parts and sidecars go, the export's come in
        old = {os.path.basename(p) for e in ("arcd", "arcs", "arct") for p in glob.glob(os.path.join(N, f"c*.{e}"))}
        old |= {f"{M}.arci"} if os.path.exists(os.path.join(N, f"{M}.arci")) else set()
        new = {os.path.basename(p) for e in ("arcd", "arcs", "arct") for p in glob.glob(os.path.join(S, f"c*.{e}"))}
        new |= {f"{M}.arci"} if os.path.isfile(os.path.join(S, f"{M}.arci")) else set()
        for n in sorted(old):
            rm(os.path.join(N, n))
        for n in sorted(old - new):
            log.append("removed " + n)
        rm(os.path.join(N, f"{M}.wav"))   # a decoded song installed before 2026-12-03: the .hca replaces it
        for n in sorted(new) + need + [x for x in ("stage.txt", f"{M}.hca") if x not in need and os.path.isfile(os.path.join(S, x))]:
            cp(os.path.join(S, n), os.path.join(N, n))
        if a.hd:
            rm(os.path.join(N, "hd")); cp(os.path.join(S, "hd"), os.path.join(N, "hd"))
        for new_names, old_names in groups:
            for n in old_names:
                if n not in new_names:
                    rm(os.path.join(N, n)); log.append("removed " + n)
            for n in new_names:
                rm(os.path.join(N, n)); cp(os.path.join(S, n), os.path.join(N, n))
            log.append(f"{new_names[0]} + {len(new_names) - 1} file(s)")
        # swap: the old folder aside, the new one in, the old one deleted (a locked file fails the swap, the old song stays)
        O = T + ".old"
        rm(O)
        if os.path.isdir(T):
            os.rename(T, O)
        try:
            os.rename(N, T)
        except OSError:
            if os.path.isdir(O):
                os.rename(O, T)
            raise
        rm(O)
    except BaseException:
        rm(N)
        raise
    print(f"installed {S} -> {T}: {len(dances)} dance part(s), " + "; ".join(log) if log else
          f"installed {S} -> {T}: {len(dances)} dance part(s)")


if __name__ == "__main__":
    main()
