"""vgmstream on the host (drun.sh / tools/pyhost/hostrun.py): the decoder and its path arguments.
The scripts were written for the Docker container, where /v/vgmstream-cli (a Linux binary) was copied to /tmp and run with
container paths. hostrun maps those paths in file calls only, not in subprocess arguments, and Windows cannot run the Linux
binary: here every path given to vgmstream goes through os.path.abspath (which hostrun maps to the host folder), and on
Windows the decoder is /v/vgmstream-cli.exe (tools/arcade/bin of the main checkout). Without it the call stops with that
path in the message: the Windows vgmstream-cli.exe is not in the project yet."""
import os, subprocess, sys

VG = os.path.abspath("/v/vgmstream-cli.exe" if os.name == "nt" else "/v/vgmstream-cli")


def need():
    if not os.path.isfile(VG):
        sys.exit(f"no vgmstream decoder at {VG}: put a Windows vgmstream-cli.exe (with its DLLs) in tools/arcade/bin")


def host(p):
    """a container path (/snd/..., /o/...) as the host path vgmstream must be given"""
    return os.path.abspath(p)


def run(args, **kw):
    """vgmstream-cli with these arguments; every argument that starts with '/' is a mapped path"""
    need()
    return subprocess.run([VG] + [host(a) if isinstance(a, str) and a.startswith("/") else a for a in args], **kw)
