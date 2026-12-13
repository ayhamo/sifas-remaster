"""The arcade's key sampler (ll3.exe), shared by every exporter that samples arcade motion tracks: arc_dance.py (.arcd / .arcs /
.arct / .arcc / .arci), arc_props.py (prop .arch, trail .bin, the hand a prop hangs on) and
notes/arcade_test/hd_chars/scripts/hd_export.py (HD girl .arch). Dance bone rotation tracks (type 3) take slerp=True, everything
else (positions, scales, camera rotation) slerp=False, as arc_dance.py has always done."""
import numpy as np


def sample_track(keys, nfr, quat, slerp=False):
    """Values at frames 0..nfr-1, linear between keys, clamped at both ends. Quaternions: nlerp, and with slerp=True (dance
    bone rotations) the exe's rotation sampler 34de90: spans <= 1 frame nlerp (q1 negated when q0.q1 <= 0), longer spans
    3109a0: c = |q0.q1| (q0 negated if negative); t <= c -> weights 1-t, t (then normalised), else sin((1-t)a)/sin a,
    sin(t a)/sin a with a = acos c (notes/arcade_decomp/c/slerp_3109a0.c). The key interp byte (34de90: 2 = hold) is 0 on
    every dance key (notes/arcade_coverage/dance/tools/interp_flags.py)."""
    f = np.array([k[0] for k in keys], float); v = np.array([k[1] for k in keys], float)
    if quat:  # consecutive keys in one hemisphere (the exe's sign rule, same rotation as its per-span flip)
        for i in range(1, len(v)):
            if np.dot(v[i - 1], v[i]) <= 0: v[i] = -v[i]
    fr = np.arange(nfr, dtype=float)
    j = np.clip(np.searchsorted(f, fr, side="right") - 1, 0, len(f) - 1)
    j1 = np.minimum(j + 1, len(f) - 1)
    span = f[j1] - f[j]
    t = np.where(span > 0, np.clip((fr - f[j]) / np.where(span > 0, span, 1), 0, 1), 0)[:, None]
    out = v[j] + (v[j1] - v[j]) * t
    if quat and slerp:
        c = np.einsum("ij,ij->i", v[j], v[j1])   # >= 0 after the hemisphere pass
        tt = t[:, 0]
        s = (span > 1) & (tt > c)
        if s.any():
            a = np.arccos(np.clip(c[s], -1, 1)); sa = np.sin(a)
            out[s] = (np.sin((1 - tt[s]) * a) / sa)[:, None] * v[j][s] + (np.sin(tt[s] * a) / sa)[:, None] * v[j1][s]
    if quat: out /= np.linalg.norm(out, axis=1, keepdims=True)
    return out
