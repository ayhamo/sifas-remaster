"""SIFAS screen overlay (OverlayEffect AnimationClip, sampled by scratch/extra/_scripts/clip.py) -> arcade camera flare blobs.

The SIFAS overlay is an additive rig drawn by an ortho camera (size 5: screen = +-8.89 x +-5 units). The arcade's only
screen-space layer is the camera "flare" quad (camera timeline type 100/101, texture 1 = soft radial blob), and a flare's
strength / place cannot change after it is created. So every element becomes a chain of blobs: at each knot of a
piecewise-linear fit of the element's state, the next blob fades in while the previous one fades out over the same
span, which sums to a linear ramp of brightness (and a cross-dissolve between positions).

Element spec: name, the object's base half size in its local units, and a list of "parts" (sub-blobs) in the object's
local plane: (u, v, radius, rgb, gain), u/v in -0.5..0.5 of the object's quad (v up), radius relative to the quad width.
"""
import json, math

SCREEN_W, SCREEN_H = 5.0 * 16 / 9, 5.0      # ortho half extents


def load(path, clip):
    d = json.load(open(path))[clip]
    return d["times"], d["curves"]


def _get(curves, obj, prop, i, default=0.0):
    v = curves.get("%s:%s" % (obj, prop))
    return v[i] if v else default


def states(times, curves, obj):
    """Per sample: (active, x, y, sx, sy, mirror, r, g, b, a). Object quad lies in local XZ (rotated X+90): local x ->
    screen x (scale.x), local z -> screen y (scale.z). Euler z = 180 mirrors the quad horizontally."""
    out = []
    for i in range(len(times)):
        act = _get(curves, obj, "m_IsActive", i, 1.0) > 0.5
        x = _get(curves, obj, "m_LocalPosition.x", i)
        y = _get(curves, obj, "m_LocalPosition.y", i)
        sx = _get(curves, obj, "m_LocalScale.x", i, 1.0)
        sz = _get(curves, obj, "m_LocalScale.z", i, 1.0)
        rz = _get(curves, obj, "localEulerAnglesRaw.z", i) % 360
        mir = 90 < rz < 270
        rgba = [_get(curves, obj, "material._TintColor." + c, i, 1.0) for c in "rgba"]
        if sx < 0:                                   # negative scale = mirror (Cull Off)
            sx, mir = -sx, not mir
        out.append((act, x, y, sx, abs(sz), mir, *rgba) if act else (False, x, y, sx, abs(sz), mir, *rgba[:3], 0.0))
    return out


def knots(times, st, tol_a=0.06, tol_p=0.6, max_gap=1.0):
    """Indices where a new blob starts: alpha off a linear fit by > tol_a, place/scale/mirror off by > tol_p units
    (or a mirror flip), or max_gap seconds passed while visible."""
    ks = [0]
    for i in range(1, len(times)):
        k = ks[-1]
        a0, a1 = st[k][9], st[i][9]
        bad = False
        for j in range(k + 1, i):
            f = (times[j] - times[k]) / (times[i] - times[k])
            if abs(st[j][9] - (a0 + (a1 - a0) * f)) > tol_a:
                bad = True; break
        moved = any(abs(st[i - 1][n] - st[k][n]) > tol_p for n in (1, 2, 3, 4)) or st[i - 1][5] != st[k][5]
        if bad or moved or (times[i] - times[k] > max_gap and (a0 > 0.01 or a1 > 0.01)):
            ks.append(i - 1 if i - 1 > k else i)
    if ks[-1] != len(times) - 1:
        ks.append(len(times) - 1)
    return sorted(set(ks))


def blobs(times, st, parts, gain=1.0, max_strength=1.5, **kw):
    """-> list of blobs (t_on, fade_in_s, t_fade_out or None = hold to the end, fade_out_s, x, y, hw, hh, rgb bytes,
    strength) in SIFAS seconds and arcade screen units (+-1 = screen edge).
    One blob per part per knot."""
    ks = knots(times, st, **kw)
    out = []
    for n, k in enumerate(ks):
        s = st[k]
        if s[9] <= 0.01:
            continue
        prev_t = times[ks[n - 1]] if n else times[k]
        next_t = times[ks[n + 1]] if n + 1 < len(ks) else None
        _, x, y, sx, sy, mir, r, g, b, a = s
        for (u, v, rad, rgb, pg) in parts:
            uu = -u if mir else u
            px, py = x + uu * sx, y + v * sy
            col = [min(1.0, c * k2) for c, k2 in zip((r, g, b), rgb)]
            peak = max(col) or 1e-6
            strength = min(max_strength, a * peak * pg * gain)
            if strength < 0.02:
                continue
            out.append((prev_t, times[k] - prev_t, times[k] if next_t else None, (next_t - times[k]) if next_t else 0,
                        px / SCREEN_W, py / SCREEN_H, rad * sx / SCREEN_W, rad * sy / SCREEN_H,
                        bytes(round(255 * c / peak) for c in col), strength))
    return out
