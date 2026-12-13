import UnityPy, inspect
env = UnityPy.load("/s/member_model/793d.unity3d", "/s/member_model/7b23.unity3d")
tr = {}
for o in env.objects:
    if o.type.name == "Transform":
        d = o.read()
        tr[(o.assets_file.name, o.path_id)] = d
def name(t): return t.m_GameObject.read().m_Name
roots = [ (k,t) for k,t in tr.items() if t.m_Father.path_id == 0]
def rec(t, dep, f):
    go = t.m_GameObject.read()
    comps = [c.component.type.name if hasattr(c,'component') else '?' for c in go.m_Component] if hasattr(go,'m_Component') else []
    print("  "*dep + go.m_Name, [round(x,3) for x in (t.m_LocalPosition.X,t.m_LocalPosition.Y,t.m_LocalPosition.Z)], [c for c in comps if c!='Transform'])
    if dep < 4 or "Head" in go.m_Name or "Face" in go.m_Name or "Eye" in go.m_Name or "Mouth" in go.m_Name or "Neck" in go.m_Name or "Spine" in go.m_Name:
        for c in t.m_Children: rec(c.read(), dep+1, f)
for k, t in roots:
    print("ROOT in", k[0]); rec(t, 0, k[0])
