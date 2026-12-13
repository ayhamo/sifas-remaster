"""Print a prefab hierarchy with components. Usage: hier.py <bundle> [maxdepth]"""
import UnityPy, sys
env=UnityPy.load(sys.argv[1]); maxd=int(sys.argv[2]) if len(sys.argv)>2 else 99
objs={o.path_id:o for o in env.objects}
tr={}; 
for o in env.objects:
    if o.type.name in ('Transform','RectTransform'): tr[o.path_id]=o.read_typetree()
def comps(goid):
    g=objs[goid].read_typetree(); out=[]
    for c in g['m_Component']:
        co=objs.get(c['component']['m_PathID'])
        if co is None: continue
        n=co.type.name
        if n=='MonoBehaviour':
            try: n='MB:'+co.read().m_Script.read().m_ClassName
            except Exception: pass
        if n in ('SkinnedMeshRenderer','MeshRenderer'):
            t=co.read_typetree(); ms=[objs[m['m_PathID']].read_typetree()['m_Name'] if m['m_PathID'] in objs else 'ext' for m in t['m_Materials']]
            n+=str(ms)
            if 'm_Bones' in t: n+=' bones=%d root=%s'%(len(t['m_Bones']), objs[tr[t['m_RootBone']['m_PathID']]['m_GameObject']['m_PathID']].read_typetree()['m_Name'] if t['m_RootBone']['m_PathID'] in tr else '-')
        if n!='Transform': out.append(n)
    return g['m_Name'], out
def walk(pid,d):
    t=tr[pid]; name,cs=comps(t['m_GameObject']['m_PathID'])
    if d<=maxd: print('  '*d+name, ' '.join(cs))
    for c in t['m_Children']: walk(c['m_PathID'],d+1)
for pid,t in tr.items():
    if t['m_Father']['m_PathID']==0: walk(pid,0)
