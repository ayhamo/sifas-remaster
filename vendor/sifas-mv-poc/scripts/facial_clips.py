import UnityPy, json, os, sys, collections
root=sys.argv[1]; man=json.load(open(os.path.join(root,'manifest.json')))
seen={}
for a in man['assets']:
    if a['table']!='live_timeline': continue
    env=UnityPy.load(os.path.join(root,a['file']))
    for o in env.objects:
        if o.type.name!='MonoBehaviour': continue
        try: cn=o.read().m_Script.read().m_ClassName
        except Exception: continue
        if cn in ('MemberLipSyncClip','MemberEyeClip','MemberGazeClip','MemberCheekClip'):
            t=o.read_typetree(); t={k:v for k,v in t.items() if not k.startswith('m_')}
            seen.setdefault(cn, collections.Counter())[json.dumps(t,sort_keys=True)]+=1
    break
for cn,c in seen.items():
    print(cn, len(c), 'distinct'); [print('   ',k,v) for k,v in c.most_common(8)]
for b in ('member_model/5139.unity3d','member_model/6145.unity3d'):
    env=UnityPy.load(os.path.join(root,b)); objs={o.path_id:o for o in env.objects}
    for o in env.objects:
        if o.type.name=='MonoBehaviour':
            t=o.read_typetree()
            if 'datas' in t:
                print(t['m_Name'], [(d['index'],d['summary'],d['clip']['m_FileID'], (lambda c: (c.read_typetree()['m_Name'], round(c.read_typetree()['m_MuscleClip']['m_StopTime'],3)))(objs[d['clip']['m_PathID']]) if d['clip']['m_PathID'] in objs else d['clip']['m_PathID']) for d in t['datas']][:40])
