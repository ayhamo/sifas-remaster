"""Which object paths do LiveFacial clips animate (relative to Head_All)? Matches binding path CRC32s against candidates."""
import UnityPy, sys, zlib, collections, os
root = sys.argv[1]
def paths(bundle, start_names):
    env = UnityPy.load(bundle); objs = {o.path_id: o for o in env.objects}
    tr = {o.path_id: o.read_typetree() for o in env.objects if o.type.name == 'Transform'}
    name = lambda pid: objs[tr[pid]['m_GameObject']['m_PathID']].read_typetree()['m_Name']
    out = set()
    def walk(pid, prefix):
        for c in tr[pid]['m_Children']:
            p = (prefix + '/' if prefix else '') + name(c['m_PathID']); out.add(p); walk(c['m_PathID'], p)
    for pid in tr:
        if name(pid) in start_names: walk(pid, '')
    return out, env
face_paths, _ = paths(os.path.join(root, 'member_model/7b23.unity3d'), {'ch0001_co0000_facedynamic'})
head_paths, env = paths(os.path.join(root, 'member_model/793d.unity3d'), {'Head_All'})
cands = face_paths | head_paths | {'mesh_face/CombineFace', 'CombineFace', ''}
lut = {zlib.crc32(p.encode()): p for p in cands}
hits = collections.Counter(); miss = collections.Counter()
clip_objs = [o for b in ('member_model/5139.unity3d', 'member_model/6145.unity3d') for o in UnityPy.load(os.path.join(root, b)).objects]
for o in clip_objs:
    if o.type.name == 'AnimationClip':
        t = o.read_typetree()
        if 'LiveFacial' not in t['m_Name']: continue
        for b in t['m_ClipBindingConstant']['genericBindings']:
            (hits if b['path'] in lut else miss)[(lut.get(b['path'], b['path']), b['typeID'])] += 1
print('HITS'); [print(' ', k, v) for k, v in sorted(hits.items(), key=lambda x: -x[1])[:30]]
print('MISS'); [print(' ', k, v) for k, v in sorted(miss.items(), key=lambda x: -x[1])[:10]]
