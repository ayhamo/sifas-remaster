"""Turn SIFAS (Unity Timeline) clips into keyframes for arcade material animations.

A Unity track holds clips (start s, duration s, value). Where two clips overlap the timeline crossfades linearly from the
earlier to the later one; where no clip is active the track gives its default. Values are constant inside a clip, so
keys at every clip boundary (plus one just before each jump) reproduce the track exactly with linear interpolation.
"""
STEP = 1 / 60


def value_at(clips, t, default):
    act = [c for c in clips if c[0] <= t < c[0] + c[1]]
    if not act:
        return default
    act.sort(key=lambda c: c[0])
    v = act[0][2]
    for c in act[1:]:                     # each later clip fades in over its overlap with the one before
        prev_end = min(a[0] + a[1] for a in act if a[0] < c[0]) if any(a[0] < c[0] for a in act) else c[0]
        w = 1.0 if prev_end <= c[0] else min(1.0, (t - c[0]) / (prev_end - c[0]))
        v = tuple(a + (b - a) * w for a, b in zip(v, c[2]))
    return v


def integral_keys(clips, default, t0, t1, limit=64.0):
    """Keys of -integral(speed dt) for a 1-value speed track: a scroll position that moves at the clip speeds.
    Starts at an integer chosen so the whole run stays inside +-limit (texture repeat makes integers equivalent)."""
    times = [t for t, _ in clip_keys(clips, default, t0, t1)]
    pos = [0.0]
    for a, b in zip(times, times[1:]):
        pos.append(pos[-1] - value_at(clips, (a + b) / 2, default)[0] * (b - a))
    start = float(round(-min(pos) / 2 - max(pos) / 2))
    assert all(abs(p + start) <= limit for p in pos), "scroll range too long for the +-%g clamp" % limit
    return [(t, (p + start,)) for t, p in zip(times, pos)]


def clip_keys(clips, default, t0, t1):
    """clips = [(start, duration, value tuple)] -> [(time, value tuple)] covering t0..t1."""
    times = {t0, t1}
    for s, d, _ in clips:
        for x in (s, s + d):
            if t0 <= x <= t1:
                times.update((x, max(t0, x - STEP)))
    keys = []
    for t in sorted(times):
        v = value_at(clips, min(t, t1 - 1e-6), default)
        if len(keys) >= 2 and keys[-1][1] == v and keys[-2][1] == v:
            keys[-1] = (t, v)                 # drop the middle of a constant run
        else:
            keys.append((t, v))
    return keys
