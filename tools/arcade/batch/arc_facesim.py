"""The arcade's facial module (ll3.exe ll3::character::CharacterFacialModule), ported for the face exporters (arc_face.py for
the SIFAS head, hd_export.py for the arcade HD head). Ghidra decompiles in notes/arcade_coverage/faces/c (dec1.c, dec2.c);
the functions are named by their rva below. One Facial per character; Song runs them all on one 60 fps clock.

What it reproduces, all from the exe:
- clip list of active anims (cffa0 play, d1450 init, cf7c0 remove), per anim a weight fade (c98c0: w = w0 + (target - w0) *
  curve(elapsed / duration), curves c81f0 table 0x5984c0: 5 = 1-(1-u)^2 (2f73c0), 6 = ease in-out quad (2f7370)) and a state
  (1 on, 2 fading out -> 5 removed, 3 fading in -> 1, 4 dipping to 0 over 6 frames then back in over 6 with curve 6: d1390).
- clip data s_facial_anim_datas (notes/arcade_test/faces/facial_datas.bin, bsearch'd by cf440): id -> group, mask, flags.
  mask bits: 1 = the mouth group (0) is muted (smile 1010, happy 1011, mouthspecial 1051), 2 = the blink group (1) is muted
  and the blink timer held at 0 (eyeopen 1101, blink10-100 1110-1115, smileblink 1120-1125, eyespecial 1050); flags 0x10 =
  never muted, 4 = removed at once instead of fading out, 8 = full weight at once (cf760, cfdd0, d04b0, d1450).
- lip sync (d0680 setLipSync, d08d0 rest mouth): a new vowel fades in over 16 frames (curve 5) while every mouth clip that
  was on fades out over 12 and the rest mouth (1000) fades out over 12; the same vowel again re-fades to 1 over 6 frames (from
  full weight: dips to 0 and back, state 4); at the record end setLipSync(-1) fades every mouth clip out over 12 and fades the
  rest mouth back in over 16. Mouth clips of the expression presets (vowels 1-7, smile 10, happy 11, 300-303) go the same way
  at full weight (d0160 / d0540). At most 4 mouth clips, sorted by weight (d1510: greater), normalised to sum <= 1 (cfaf0).
- blink (cf870 / cfa10): timer += dt (frames) while blinking is on (type 20 windows turn it off, 13dd00: the window start
  deletes the blink group at once) and no anim with mask 2 is in the list, else 0. At the threshold: clip 100 (or the one-eye
  1305 / 1304 while an R / L wink 1102, 1104 / 1103, 1105 is in the list) at speed 0.8, weight 1, no fade; next threshold =
  clamp(r * (A - B) + B - (old - (A + B) / 2), B, A), A = 300, B = 60 (cf100), r = the top 16 bits of the global xorshift128 /
  65536, first threshold 300. Blinking is turned on at the live start (13db10 / 13d800 set +0x1e55).
  The arcade xorshift is one generator for the whole game (also used elsewhere), so its sequence here is our own: Marsaglia's
  seed, drawn by the characters in lineup order. The interval rule is the exe's; which exact frames blink is not reproducible.
Not here: the timeline clock (callers pass SIFAS-clock event times) and the eye look-at (type 21/22, played by the player)."""
import struct

FPS = 60.0
A_BLINK, B_BLINK = 300.0, 60.0
LIP_CLIPS = set(range(1, 8)) | {10, 11, 300, 301, 302, 303}   # d0160 / d0540: these preset clips go through setLipSync


def anim_table(blob):
    """s_facial_anim_datas of facial_datas.bin: id -> (group, mask, flags)"""
    p = 0x0C
    while blob[p:p + 4] == b"SYM\0":
        _sz, _fl, doff, noff, _h, dsz = struct.unpack_from("<IIQQII", blob, p + 4); p += 36
        if blob[noff:blob.index(b"\0", noff)].decode() == "s_facial_anim_datas":
            return {i: (g, m, f) for i, g, m, f in struct.iter_unpack("<4I", blob[doff:doff + dsz])}
    raise KeyError("s_facial_anim_datas")


def curve(c, u):
    if c == 5: return 1.0 - (1.0 - u) * (1.0 - u)          # 2f73c0
    if c == 6:                                              # 2f7370
        f = u + u
        if u < 0.5: return f * f * 0.5
        f = 1.0 - (f - 1.0); return (1.0 - f * f) * 0.5 + 0.5
    raise ValueError("curve %d not ported" % c)


def c81f0(el, dur, c):
    if dur <= 0: return 1.0
    if el <= 0: return 0.0
    if el < dur: return curve(c, el / dur)
    return 1.0


class Anim:
    __slots__ = ("id", "group", "mask", "flags", "w0", "w", "tgt", "el", "dur", "curve", "force", "state", "time", "speed",
                 "norm", "out", "born")

    def __init__(self, id, data):
        self.id = id; self.group, self.mask, self.flags = data
        self.w0 = self.w = self.tgt = self.el = self.dur = 0.0; self.curve = 5; self.force = False
        self.state = 0; self.time = 0.0; self.speed = 1.0; self.norm = 1.0; self.out = 0.0; self.born = 0


class Facial:
    """one character's CharacterFacialModule. pool: the facial clip ids (1000 + clip number) this character has (cf440 loads
    a pool slot per facial motion of the character; a clip it lacks plays nothing, e.g. 1304 / 1305 for the muse girls)."""

    def __init__(self, table, pool, clip_len, rng=None):
        self.table, self.pool, self.clip_len, self.rng = table, pool, clip_len, rng
        self.list = []; self.mask = 0; self.lip = -1
        self.blink_on = True; self.timer = 0.0; self.thr = A_BLINK
        self.frame = 0
        self.blinks = []          # [frame, clip id, Anim] of every blink played

    # ---- list helpers
    def _remove(self, a):
        a.w = a.tgt = a.w0 = a.el = a.dur = 0.0; a.force = True; a.norm = 0.0; a.state = 0
        self.list.remove(a)

    def _fade_out(self, a, frames):            # the state-2 block repeated in d0680 / d0540 / cfdd0 (12 frames there)
        if a.flags & 4:
            a.w = a.tgt = a.w0 = a.el = a.dur = 0.0; a.force = True; a.state = 5
        elif a.state != 2:
            a.state = 2; a.w0 = a.w; a.tgt = 0.0; a.el = 0.0; a.dur = frames; a.force = True; a.curve = 5

    def _init(self, a, flags, fade, ctime):    # d1450
        if not flags & 1 and not a.flags & 8:
            a.w0 = a.w; a.tgt = 1.0; a.el = 0.0; a.dur = fade
            if fade == 0: a.w = 1.0
            a.force = True; a.curve = 5
            if flags & 2: a.time = ctime
        else:
            a.tgt = 1.0; a.el = 0.0; a.dur = 0.0; a.w = a.w0 = 1.0; a.force = True
            a.time = self.clip_len.get(a.id, 0.0)   # +0x30: the clip's end
        a.state = 1; a.out = a.w; a.speed = 1.0; a.norm = 1.0

    def play(self, id, ctime, flags, fade):     # cffa0
        self.cf7c0()
        for a in self.list:
            if a.id == id and a.state != 0:
                if a.state == 2:
                    self._init(a, flags & ~2, fade, ctime); self.cfdd0()
                return a
        if id not in self.pool or id not in self.table: return None
        a = Anim(id, self.table[id]); a.born = self.frame
        self._init(a, flags, fade, ctime)
        self.list.append(a); self.cfdd0()
        return a

    def cf7c0(self):
        for a in [x for x in self.list if x.state == 5]:
            if a in self.list:
                self._remove(a); self.cfdd0()

    def cfdd0(self):
        old = self.mask
        self.mask = 0
        for a in self.list: self.mask |= a.mask
        ch = self.mask ^ old
        if ch & 2 and self.mask & 2:
            for a in [x for x in self.list if x.group == 1 and not x.flags & 0x10]: self._remove(a)
            self.cfdd0(); self.timer = 0.0
        if ch & 1 and self.mask & 1:
            rest = True
            for a in self.list:
                if a.group != 0: continue
                if not a.flags & 0x10:
                    if a.state in (1, 3, 4): self._fade_out(a, 12.0)
                else: rest = False
            self.cfdd0()
            if rest: self.d08d0()

    def d04b0(self, id, fade):
        for a in self.list:
            if a.id == id and a.state in (1, 3, 4):
                if fade <= 0 or a.flags & 4:
                    a.w = a.tgt = a.w0 = a.el = a.dur = 0.0; a.force = True; a.state = 5
                elif a.state != 2:
                    a.state = 2; a.w0 = a.w; a.dur = fade; a.tgt = 0.0; a.el = 0.0; a.force = True; a.curve = 5
        self.cfdd0()

    def d08d0(self):
        for a in self.list:
            if a.id == 1000 and a.state != 0:
                a.state = 3; a.w0 = a.w; a.tgt = 1.0; a.el = 0.0; a.dur = 16.0; a.force = True; a.curve = 5
                return
        self.play(1000, 0.0, 2, 16.0)

    def _fade_mouth(self):
        for a in self.list:
            if a.group == 0 and a.state in (1, 3, 4): self._fade_out(a, 12.0)

    def set_lip(self, v):                       # d0680 setLipSync; v = 1000 + clip, -1 = off
        self.cf7c0()
        if v != -1:
            for a in self.list:
                if a.id == v:
                    if a.w < 1.0: a.state = 3; a.tgt = 1.0
                    else: a.state = 4; a.tgt = 0.0
                    a.el = 0.0; a.curve = 5; a.force = True; a.dur = 6.0; a.w0 = a.w
                    self.d04b0(1000, 12.0)
                    self.lip = v
                    return
        self.lip = v
        if v == -1:
            self._fade_mouth(); self.cfdd0(); self.d08d0(); return
        self.d04b0(1000, 12.0)
        if any(a.group == 0 and a.state == 1 for a in self.list):
            self._fade_mouth(); self.cfdd0()
        self.play(v, 0.0, 2, 16.0)

    def preset_start(self, clips, e_flag, blend_in, speed):   # 13d920 -> d0160: clip time 0, weight = the preset's, its speed
        for c, w in clips:
            if c in LIP_CLIPS: self.set_lip(1000 + c); continue
            a = self.play(1000 + c, 0.0, (1 if e_flag else 0) + 2, float(blend_in))
            if a is not None: a.tgt = w; a.speed = speed

    def preset_end(self, clips, blend_out):                             # 13d9f0 -> d0540
        for c, w in clips:
            if c in LIP_CLIPS:
                self.cf7c0(); self.lip = -1; self._fade_mouth(); self.cfdd0(); self.d08d0()
            else:
                self.d04b0(1000 + c, float(blend_out))

    def suppress_blink(self, on):              # 13dd00 (type 20 start: on, end: off)
        if self.blink_on == (not on): return
        self.blink_on = not on
        if on:                                  # d0310(group 1): the blink anims go at once
            for a in [x for x in self.list if x.group == 1]: self._remove(a)
            self.cfdd0()

    def _blink(self, dt):                       # cf870 / cfa10
        if not self.blink_on or self.mask & 2:
            self.timer = 0.0; return
        self.timer += dt
        if self.thr > self.timer: return
        for i in (1100, 1304, 1305):            # d03f0: earlier blinks go
            for a in [x for x in self.list if x.id == i]: self._remove(a)
            self.cfdd0()
        clip = 1100
        if any(a.id in (1102, 1104) and a.state != 0 for a in self.list): clip = 1305
        elif any(a.id in (1103, 1105) and a.state != 0 for a in self.list): clip = 1304
        a = self.play(clip, 0.0, 2, 0.0)
        if a is not None:
            a.w = a.tgt = a.w0 = 1.0; a.el = a.dur = 0.0; a.force = True; a.speed = 0.8
            self.blinks.append([self.frame, clip, a])
        self.timer = 0.0
        r = self.rng.next16() / 65536.0
        old = self.thr
        t = r * (A_BLINK - B_BLINK) + (B_BLINK - (old - (A_BLINK + B_BLINK) * 0.5))
        self.thr = min(max(t, B_BLINK), A_BLINK)

    def cfaf0(self):
        g = [a for a in self.list if a.group == 0]
        if len(g) > 4:
            g.sort(key=lambda a: -a.w)          # d1510 (std::sort, greater on +0x4c)
            for a in g[4:]: a.norm = 0.0
            g = g[:4]
        s = sum(a.w for a in g)
        n = 1.0 if s <= 0 else (1.0 / s if s > 1.0 else 1.0)
        for a in g: a.norm = n

    def update(self, dt=1.0, blink=True):      # cf6d0
        self.cf7c0()
        if blink: self._blink(dt)
        for a in self.list:                     # c98c0
            if a.dur == 0:
                a.force = False; continue
            old = a.el; el = min(max(old + dt, 0.0), a.dur); a.el = el
            if old == el and not a.force: continue
            a.force = False
            a.w = a.w0 + (a.tgt - a.w0) * c81f0(el, a.dur, a.curve)
        self.cfaf0()
        for a in self.list:                     # cf760 -> d1390
            mute = not a.flags & 0x10 and (self.mask >> a.group) & 1
            if a.state == 2:
                if a.dur <= a.el: a.state = 5
            elif a.state == 3:
                if a.dur <= a.el: a.state = 1
            elif a.state == 4:
                if a.dur <= a.el:
                    a.state = 3; a.w0 = a.w; a.tgt = 1.0; a.el = 0.0; a.dur = 6.0; a.force = True; a.curve = 6
            elif a.state != 1:
                continue
            a.out = (0.0 if mute else 1.0) * a.w * a.norm
            a.time += dt * a.speed
        self.frame += 1


def order_events(E):
    """sorts one character's facial events (time, order, kind, arg) in place: by time, then order (0 = end before 1 = start).
    Lip events carry arg (1000 + vowel or -1, lyric sub): at one time the arcade runs the lyric timeline track by track in
    sub order (sub 1 = everyone, then the member's own sub cno + 1), ends before starts inside a track. Hooked 12-08 (fx5,
    setLipSync d0680 / record start 13df20): 1080 at the chorus (frame 3085) every module gets sub 1's start, then Kanan's
    module the end of her own sub-4 record -> her mouth stays shut for the whole sub-1 'a'; 0030 at 105.14 s nine sub-1
    starts, then six own-sub ends. So among same-time lip events (sub, order) decides; other events keep their places."""
    E.sort(key=lambda e: (e[0], e[1]))
    i = 0
    while i < len(E):
        j = i
        while j < len(E) and E[j][0] == E[i][0]: j += 1
        at = [k for k in range(i, j) if E[k][2] == "lip"]
        for k, e in zip(at, sorted((E[k] for k in at), key=lambda e: (e[3][1], e[1]))): E[k] = e
        i = j
    return E


class XorShift128:                              # cfa10: the state update and the top 16 bits of the new last word
    def __init__(self, s=(123456789, 362436069, 521288629, 88675123)): self.s = list(s)

    def next16(self):
        x, y, z, w = self.s
        t = (x ^ (x << 11)) & 0xFFFFFFFF
        nw = ((((w >> 11) ^ t) >> 8) ^ w ^ t) & 0xFFFFFFFF
        self.s = [y, z, w, nw]
        return nw >> 16


def clip_value(keys, t):
    """a facial clip's morph value at clip time t (frames): its keys, linear between them, held past the ends"""
    if t <= keys[0][0]: return keys[0][1]
    for (t0, v0), (t1, v1) in zip(keys, keys[1:]):
        if t <= t1: return v0 + (v1 - v0) * (t - t0) / (t1 - t0) if t1 > t0 else v1
    return keys[-1][1]


def facial_curves(motion_pac, arc, chunks, parse_arc):
    """clip number -> ([(frame, value)], length) of the character's facial morph clips (motion.pac, BMA ANHD / ANMS). Clips
    without a morph (Saint Snow 400, some 000 default) are left out (they play no morph)."""
    out = {}
    for n, (_t, b) in arc(motion_pac).items():
        if "_facial_" not in n or b[:4] != b"BMAR": continue
        clip = int(n.split("_facial_")[1][:3])
        p = {tag: b[8 + o:8 + o + s] for tag, _x, o, s, _h in parse_arc(b[8:])}["BMA"]
        body = dict(chunks(p))
        ln = struct.unpack_from("<f", body["ANHD"], 8)[0] if "ANHD" in body else 0.0
        if "ANMS" not in body:
            out[clip] = (None, ln); continue
        tbl, cnt = struct.unpack_from("<QH", body["ANMS"], 0)
        _nm, ch, _h, _x, morph = struct.unpack_from("<QQIHH", p, tbl)
        ko, vo, nk, st = struct.unpack_from("<QQII", p, ch)
        out[clip] = ([(struct.unpack_from("<f", p, ko + st * k)[0], struct.unpack_from("<f", p, vo + struct.unpack_from("<I", p, ko + st * k + 4)[0])[0])
                      for k in range(nk)], ln)
    return out


def segments(vals, t0, dt, tol=0.004, top=1.0):
    """per-frame values (frame k at t0 + k * dt) -> continuous linear pieces [(ta, tb, va, vb)], every frame within tol of
    them (swing door: the slopes that keep all frames since the piece start within tol); all-zero runs are left out (a piece
    ends on an exact 0 where the values reach 0); piece ends stay within 0..top (a weight's 0..1)"""
    out = []; n = len(vals); i = 0
    while i < n:
        if vals[i] <= 1e-6 and (i + 1 >= n or vals[i + 1] <= 1e-6):
            i += 1; continue
        if i + 1 >= n: break                     # the last frame: no piece starts there
        va = 0.0 if vals[i] <= 1e-6 else vals[i]
        lo, hi = -1e9, 1e9; j = i + 1; last = None
        while j < n:
            d = j - i
            nlo, nhi = max(lo, (vals[j] - tol - va) / d), min(hi, (vals[j] + tol - va) / d)
            if nlo > nhi: break
            lo, hi = nlo, nhi; last = j
            if vals[j] <= 1e-6: break            # reached 0: end here, exactly
            j += 1
        if last is None:                         # next frame alone is out of reach: a one-frame piece
            last = i + 1; lo = hi = (vals[last] - va)
        vb = 0.0 if vals[last] <= 1e-6 else max(0.0, min(max(va + (lo + hi) * 0.5 * (last - i), vals[last] - tol), vals[last] + tol, top))
        out.append((t0 + i * dt, t0 + last * dt, va, vb))
        if vb <= 1e-6: i = last
        else:
            vals[last] = vb; i = last            # the next piece starts where this one ended (continuous)
    return out
