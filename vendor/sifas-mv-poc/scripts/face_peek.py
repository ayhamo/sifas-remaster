import UnityPy, json, os, sys
root=sys.argv[1]
man=json.load(open(os.path.join(root,'manifest.json')))
print('tables', sorted({a['table'] for a in man['assets']}))
[print('ASSET', a['table'], a['file'], a['size']) for a in man['assets'] if a['table']=='member_model']
m=[a for a in man['assets'] if a['asset_path_hex']==man['members'][0]['asset_path_hex']][0]
env=UnityPy.load(os.path.join(root,m['file']))
print('member bundle', m['asset_path'], 'container', list(env.container.keys())[:10])
objs={o.path_id:o for o in env.objects}
for o in env.objects:
    if o.type.name in ('SkinnedMeshRenderer','MeshRenderer'):
        t=o.read_typetree(); go=objs[t['m_GameObject']['m_PathID']].read_typetree()['m_Name']
        mats=[]
        for mp in t['m_Materials']:
            if mp['m_PathID'] in objs:
                mt=objs[mp['m_PathID']].read_typetree()
                sh=mp
                texs={k:(v['m_Texture']['m_PathID']!=0) for k,v in mt['m_SavedProperties']['m_TexEnvs']}
                mats.append((mt['m_Name'], mt['m_ShaderKeywords'], texs))
            else: mats.append(('EXTERNAL', mp))
        print(o.type.name, go, mats)
for o in env.objects:
    if o.type.name=='GameObject':
        n=o.read_typetree()['m_Name']
        if any(k in n.lower() for k in ('head','face','eye','mouth')): print('GO', n)
