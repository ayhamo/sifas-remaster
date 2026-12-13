import UnityPy, json, os, sys
root=sys.argv[1]
for a in json.load(open(os.path.join(root,'manifest.json')))['assets']:
    env=UnityPy.load(os.path.join(root,a['file']))
    for o in env.objects:
        if o.type.name!='Shader': continue
        t=o.read_typetree()
        print(a['table'], t['m_ParsedForm']['m_Name'], {k:(v if not isinstance(v,(list,bytes,dict)) or len(v)<10 else type(v).__name__+str(len(v))) for k,v in t.items() if k!='m_ParsedForm'})
        sp=t['m_ParsedForm']['m_SubShaders'][0]['m_Passes'][0]['progVertex']['m_SubPrograms']
        print('  subprograms', len(sp), sp[:1])
        sys.exit()
