"""PS4 costume effects -> ArcadeOutfits/_efx/: the offscreen effects of the Paint Memories costumes (Marine d160: ef_252,
Snow d260: ef_253, Sakura d360: ef_251), which the arcade's ef.pac does not have (efx_export.py marks them "missing").

The PS4 game's effects are Firehawk version 1.2.8.5, the arcade's (and ArcEfx.cs) 1.2.6.9. Each emitter is rewritten field
by field into the arcade layout. The offsets were found by comparing effects both games ship; every run first checks 29 field
blocks of ef_026, ef_081, ef_091 and ef_095 against the arcade files in <out dir> and stops on a difference.
Not taken over from the PS4 file: the emitter's draw flags (0x84, one constant), kidStart / stopMode (0) and the root
transform (identity).

usage: efx_ps4.py <folder with the PS4 ef.pac and ef_common.pac> <_efx folder written by efx_export.py>
Writes ef_251-253.efx, their textures (ef_NNN_tK.png) and their records in efx.json: "missing" is dropped, and the two
Saint Snow d260 outfits (c111 Sarah, c112 Leah), which are in no arcade pac, are added.
Two of ef_251's six textures (records 1 and 3) are in neither pac; no emitter uses them.
"""
import json
import os
import struct
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path[:0] = [HERE, (__import__("os").environ["ARCADE_ROOT"] + r"/ref/love-live-sif-pc/repository/tools")]
import efxa  # noqa: E402

EFFECTS = (251, 252, 253)
SELF_TEST = (26, 81, 91, 95)
SNOW = [{"key": k, "off": [{"eff": 253, "w": 512, "h": 512, "mats": ["outer_ef_mt"]}], "con": []} for k in ("c111_d260", "c112_d260")]


def parse_ps4_textures(p, q):
    rem = p[q:]
    ntex = (len(rem) - 40) // 560
    assert (len(rem) - 40) % 560 == 0, f'bad tail len {len(rem)}'
    names = []
    for i in range(ntex):
        rec = rem[40 + 560 * i : 40 + 560 * (i + 1)]
        nm = rec[4:68].split(b'\x00')[0].decode('cp932', 'replace')
        names.append(nm)
    return names

def convert_emitter_1285_to_1269(p, q, default_flags=0x01038000):
    em = bytearray(0x1530)
    # 1. Name (0x00..0x80)
    em[0x00:0x80] = p[q:q+0x80]
    # 2. draw (0x80) and flags (0x84)
    em[0x80] = 1
    struct.pack_into('<I', em, 0x84, default_flags)
    # 3. life, delay, interval, rate, preRun (arc 0x98..0x100 == ps4 0x84..0xec)
    em[0x98:0x100] = p[q+0x84:q+0xec]
    # kidStart (0x108) = 0 (nch is 0: no children), stopMode (0x10c) = 0
    struct.pack_into('<II', em, 0x108, 0, 0)
    # 4. shapeScl, angle, emitDir, shape, axis, radius, size, ang0..spawnRnd (arc 0x110..0x184 == ps4 0x114..0x188)
    em[0x110:0x184] = p[q+0x114:q+0x188]
    # 5. tr[0..8], trT[0..8], trMode[0..4], fPos..fCam (arc 0x33c..0x458 == ps4 0x248..0x364)
    em[0x33c:0x458] = p[q+0x248:q+0x364]
    # 6. w, h, d, scale (arc 0x45c..0x4bc == ps4 0x14ec..0x154c)
    em[0x45c:0x4bc] = p[q+0x14ec:q+0x154c]
    # 7. plife, space, renderer, planeAxis (arc 0x4b4..0x4e0 == ps4 0x418..0x444)
    em[0x4b4:0x4e0] = p[q+0x418:q+0x444]
    em[0x4e0:0x4e4] = p[q+0x444:q+0x448]  # layerCls
    em[0x4e4:0x4e8] = p[q+0x448:q+0x44c]  # prio
    em[0x4ec:0x4f0] = p[q+0x450:q+0x454]  # bbType
    # camPull, minSpeedKill, subFade (arc 0x4f0..0x514 == ps4 0x458..0x47c)
    em[0x4f0:0x514] = p[q+0x458:q+0x47c]
    # 8. Colors (arc 0x520..0x5bc == ps4 0x4ac..0x548)
    em[0x520:0x5bc] = p[q+0x4ac:q+0x548]
    # blend, flipU, flipV (arc 0x5b4..0x5c0 == ps4 0x560..0x56c)
    em[0x5b4:0x5c0] = p[q+0x560:q+0x56c]
    # 9. 8 Texture layers (arc 0x5c0 + 0x128*i, ps4 0x574 + 0x134*i)
    for i in range(8):
        ao = 0x5c0 + 0x128 * i
        po = q + 0x574 + 0x134 * i
        em[ao+0x00:ao+0x04] = p[po+0x00:po+0x04]  # tex
        em[ao+0x04:ao+0x48] = p[po+0x10:po+0x54]  # divU..seq
        em[ao+0x48:ao+0x50] = p[po+0x54:po+0x5c]  # rotMode, l1Mode
        em[ao+0x50:ao+0x54] = p[po+0x04:po+0x08]  # flags
        em[ao+0x54:ao+0xf8] = p[po+0x5c:po+0x100] # uvRotVel, amt1, rv68, uvRot, uofs, vofs, uvScale, uvPivot, filt/mip, wrapU/V, l1Lum
    # 10. Force fields (arc 0xf04..0x10bc == ps4 0x120c..0x13c4)
    em[0xf04:0x10bc] = p[q+0x120c:q+0x13c4]
    # 11. speed, radial, velScale, spdMin, spdMax (arc 0x10e0..0x1124 == ps4 0x1568..0x15ac)
    em[0x10e0:0x1124] = p[q+0x1568:q+0x15ac]
    # 12. rot, rotVel, pivot (arc 0x1124..0x11fc == ps4 0x1414..0x14ec)
    em[0x1124:0x11fc] = p[q+0x1414:q+0x14ec]
    # 13. atFunc, atRef (arc 0x1508..0x150c == ps4 0x17b0..0x17b4)
    em[0x1508:0x150c] = p[q+0x17b0:q+0x17b4]
    # 14. ncur, nch
    ncur = struct.unpack_from('<I', p, q + 0x80)[0]
    struct.pack_into('<II', em, 0x1528, ncur, 0)
    # 15. Curves
    out = bytearray(em)
    cq = q + 0x1858
    for c in range(ncur):
        mag = struct.unpack_from('<I', p, cq)[0]
        assert mag == 0xbeef3333, f'bad curve magic {hex(mag)} at {hex(cq)}'
        nk = struct.unpack_from('<I', p, cq + 0x30)[0]
        chdr = bytearray(0x20)
        chdr[0x00:0x1c] = p[cq:cq+0x1c]
        struct.pack_into('<I', chdr, 0x1c, nk)
        out.extend(chdr)
        out.extend(p[cq+0x40 : cq+0x40 + 16*nk])
        cq += 0x40 + 16 * nk
    return bytes(out), cq + 0x28

def convert_efx_1285_to_1269(p):
    ne = struct.unpack_from('<I', p, 0xbc)[0]
    fps = struct.unpack_from('<I', p, 0xe4)[0]
    hdr = bytearray(0x180)
    hdr[0:4] = b'\x01\x02\x06\x09'
    struct.pack_into('<I', hdr, 0x0c, fps)
    # Identity root transform (trans=0, rot=0, scale=1,1,1)
    struct.pack_into('<3f', hdr, 0xa8, 1.0, 1.0, 1.0)
    struct.pack_into('<I', hdr, 0xfc, ne)
    body = bytearray()
    q = 0x1f8
    for _ in range(ne):
        eb, q = convert_emitter_1285_to_1269(p, q)
        body.extend(eb)
    tex_names = parse_ps4_textures(p, q)
    struct.pack_into('<I', hdr, 0x100, len(tex_names))
    # Append minimal arcade texture records (0x230 bytes each so efxa.parse_efx also parses it cleanly!)
    tail = bytearray()
    for i, nm in enumerate(tex_names):
        rec = bytearray(0x230)
        nb = nm.encode('cp932', 'replace')[:63]
        rec[4:4+len(nb)] = nb
        tail.extend(rec)
    total = len(hdr) + len(body) + len(tail)
    struct.pack_into('<I', hdr, 0x08, total)
    return bytes(hdr + body + tail), tex_names


def self_test(by_id, out):
    checks = [
        ('life', 0x9c, 24), ('delay', 0xb4, 24), ('interval', 0xcc, 24), ('rate', 0xe4, 24),
        ('preRun', 0xfc, 4), ('shapeScl', 0x110, 12), ('angle', 0x128, 24),
        ('emitDir', 0x140, 12), ('shape..spawnRnd', 0x150, 48),
        ('tr[0..8]', 0x348, 216), ('trT', 0x420, 36), ('trMode', 0x444, 20),
        ('w..scale', 0x45c, 96), ('plife', 0x4bc, 24), ('space..planeAxis', 0x4d4, 12),
        ('bbType', 0x4ec, 4), ('col0..alpha', 0x520, 48), ('blend..flipV', 0x5b4, 12),
        ('L0.tex', 0x5c0, 4), ('L0.div..anim', 0x5c4, 16), ('L0.flags', 0x610, 4), ('L0.uvScale..wrapV', 0x688, 36),
        ('fields', 0x10b8, 4), ('speed', 0x10e0, 24), ('radial', 0x10f8, 24), ('rot', 0x1124, 72),
        ('rotVel', 0x116c, 72), ('pivot', 0x11b4, 72), ('atFunc/Ref', 0x1508, 4),
    ]
    for eid in SELF_TEST:
        a = open(os.path.join(out, f'ef_{eid:03d}.efx'), 'rb').read()[0x180:]
        c = convert_efx_1285_to_1269(efx_of(by_id[eid]))[0][0x180:]
        bad = [name for name, off, sz in checks if a[off:off+sz] != c[off:off+sz]]
        if bad: raise SystemExit(f'ef_{eid:03d}: converted fields differ from the arcade file: {bad}')
    print(f'self-test: {len(checks)} field blocks identical in', ', '.join(f'ef_{e:03d}' for e in SELF_TEST))


def efx_of(efxa_data):
    return next(e['data'] for e in efxa.arc(efxa_data)['entries'] if e['tag'] == 'efx')


def main():
    if len(sys.argv) != 3: raise SystemExit(__doc__)
    src, out = sys.argv[1:]
    by_id = {e['id']: e['data'] for e in efxa.arc(open(os.path.join(src, 'ef.pac'), 'rb').read())['entries'] if e['tag'] == 'efx'}
    common = {e['name'].lower(): e['data'] for e in efxa.arc(open(os.path.join(src, 'ef_common.pac'), 'rb').read())['entries'] if e['tag'] == 'tex'}
    self_test(by_id, out)
    index = os.path.join(out, 'efx.json')
    j = json.load(open(index, encoding='utf-8'))
    for eid in EFFECTS:
        local = {e['name'].lower(): e['data'] for e in efxa.arc(by_id[eid])['entries'] if e['tag'] == 'tex'}
        data, names = convert_efx_1285_to_1269(efx_of(by_id[eid]))
        open(os.path.join(out, f'ef_{eid:03d}.efx'), 'wb').write(data)
        tex = []
        for i, n in enumerate(names):
            btx = local.get(n.lower()) or common.get(n.lower())
            if btx is None: print(f'ef_{eid} texture {i} {n!r}: in neither pac, left out'); tex.append(''); continue
            tex.append(f'ef_{eid:03d}_t{i}.png'); efxa.btx_png(btx, os.path.join(out, tex[-1]))
        j['effects'] = [e for e in j['effects'] if e['id'] != eid] + [{'id': eid, 'file': f'ef_{eid:03d}.efx', 'tex': tex, 'texMips': [1] * len(tex), 'models': []}]
        print(f'ef_{eid:03d}.efx {len(data)} bytes, textures {tex}')
    j['effects'].sort(key=lambda e: e['id'])
    n = 0
    for o in j['outfits']:
        for r in o.get('off', []) + o.get('con', []):
            if r.get('eff') in EFFECTS and r.pop('missing', None): n += 1
    have = {o['key'] for o in j['outfits']}
    j['outfits'] += [o for o in SNOW if o['key'] not in have]
    with open(index + '.part', 'w', encoding='utf-8') as f: json.dump(j, f, separators=(',', ':'))
    os.replace(index + '.part', index)
    print(f'efx.json: {n} records no longer missing, {len(j["outfits"])} outfits')


if __name__ == '__main__': main()
