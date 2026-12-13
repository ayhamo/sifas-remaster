"""Run a tools/notes script that was written for the Docker mounts (/g, /o, /m ...) on the host venv, without Docker.

usage: .venv/Scripts/python tools/pyhost/hostrun.py [--map /g=D:/x ...] [--cwd /t] [--env K=V ...] -- script.py [args]

Every absolute path that starts with a mapped prefix is rewritten to the host folder, in file calls (open, os.*, os.path.*,
numpy.fromfile), in sys.path entries (an import path hook) and in the script's argv. A prefix with no folder
(e.g. /deps, which held Linux wheels) maps to nothing: imports then come from the venv.
Not mapped: ndarray.tofile (a method of numpy's C type, it cannot be wrapped): write with open(path, "wb").write(a.tobytes())
instead (np.save / np.savez open their file through Python's open, which is mapped).
"""
import builtins, io, os, sys, runpy

MAP = []  # (prefix, host) longest prefix first


def host(p):
    if isinstance(p, bytes):
        r = host(os.fsdecode(p)); return os.fsencode(r)
    if not isinstance(p, str):
        if hasattr(p, "__fspath__"):
            q = os.fspath(p)
            return host(q) if isinstance(q, (str, bytes)) else p
        return p
    s = p.replace("\\", "/") if p[:1] in "/\\" else p
    for pre, h in MAP:
        if s == pre or s.startswith(pre + "/"):
            return h + s[len(pre):]
    return p


def wrap1(mod, name):
    f = getattr(mod, name, None)
    if f is None:
        return
    def g(path, *a, **k):
        return f(host(path), *a, **k)
    g.__wrapped__ = f
    setattr(mod, name, g)


def wrap2(mod, name):
    f = getattr(mod, name, None)
    if f is None:
        return
    def g(a1, a2, *a, **k):
        return f(host(a1), host(a2), *a, **k)
    setattr(mod, name, g)


def lf_open(f):
    # text files written with LF line ends, as in the Linux container (Windows would write CRLF)
    def g(file, mode="r", buffering=-1, encoding=None, errors=None, newline=None, closefd=True, opener=None):
        if "b" not in mode and newline is None and any(c in mode for c in "wax+"):
            newline = "\n"
        return f(host(file), mode, buffering, encoding, errors, newline, closefd, opener)
    return g


def install():
    builtins.open = lf_open(builtins.open); io.open = builtins.open
    for s in (sys.stdout, sys.stderr):
        try:
            s.reconfigure(newline="\n")
        except Exception:
            pass
    for n in ("open", "stat", "lstat", "listdir", "scandir", "mkdir", "makedirs", "remove", "unlink", "rmdir", "chdir",
              "access", "utime", "chmod", "truncate", "removedirs", "walk", "readlink", "startfile"):
        wrap1(os, n)
    for n in ("rename", "replace", "link", "symlink"):
        wrap2(os, n)
    for n in ("exists", "isfile", "isdir", "islink", "getsize", "getmtime", "getctime", "getatime", "abspath",
              "realpath", "samefile", "lexists"):
        wrap1(os.path, n)
    import shutil
    for n in ("rmtree", "copytree", "copy", "copy2", "copyfile", "move", "disk_usage", "make_archive"):
        f = getattr(shutil, n, None)
        if f is not None:
            setattr(shutil, n, (lambda f: lambda a, *r, **k: f(host(a), *[host(x) if isinstance(x, str) else x for x in r], **k))(f))
    # imports from mapped sys.path entries ("/tools", "/m/compare" ...)
    from importlib._bootstrap_external import _get_supported_file_loaders, FileFinder
    det = _get_supported_file_loaders()

    def hook(path):
        h = host(path)
        if h is path or h == path:
            raise ImportError
        if not os.path.isdir(h):
            raise ImportError
        return FileFinder(h, *det)
    sys.path_hooks.insert(0, hook)
    sys.path_importer_cache.clear()
    # numpy reads/writes with its own C file calls
    try:
        import numpy as np
        f0 = np.fromfile
        np.fromfile = lambda file, *a, **k: f0(host(file), *a, **k)
    except ImportError:
        pass


def main():
    a = sys.argv[1:]; cwd = None
    while a and a[0] != "--":
        if a[0] == "--map":
            pre, h = a[1].split("=", 1)
            MAP.append((pre.rstrip("/"), h.replace("\\", "/").rstrip("/") if h else os.path.join(os.path.dirname(sys.executable), "_unmapped").replace("\\", "/")))
            a = a[2:]
        elif a[0] == "--cwd":
            cwd = a[1]; a = a[2:]
        elif a[0] == "--env":
            k, v = a[1].split("=", 1); os.environ[k] = v; a = a[2:]
        else:
            sys.exit("hostrun: unknown option " + a[0])
    a = a[1:]
    if not a:
        sys.exit("hostrun: no script")
    MAP.sort(key=lambda x: -len(x[0]))
    install()
    if cwd:
        os.chdir(cwd)
    script = host(a[0])
    argv = [script] + a[1:]
    sys.argv = argv
    sys.path.insert(0, os.path.dirname(os.path.abspath(script)))
    runpy.run_path(script, run_name="__main__")


if __name__ == "__main__":
    main()
