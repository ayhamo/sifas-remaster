"""Generate C# stub classes for the game's MonoBehaviour/ScriptableObject scripts from bundle typetrees.

Usage: python -I gen_stubs.py <mv_dir> [<mv_dir> ...] <out_cs_dir>   (mv_dir may be a glob, e.g. library/win/mvs/*;
every MV's bundles are read once, so the stubs cover all track/component types used anywhere)
For every MonoScript referenced by MonoBehaviours in the bundles, the serialized field layout is
taken from the object's embedded typetree. Base class is inferred (TrackAsset / PlayableAsset /
ScriptableObject / MonoBehaviour). Fields declared by those Unity base classes are skipped.
"""
import collections, json, os, re, sys
import UnityPy

import glob
out = sys.argv[-1]
roots = sorted({d for arg in sys.argv[1:-1] for d in glob.glob(arg) if os.path.isfile(os.path.join(d, "manifest.json"))})
files = []
for root in roots:
    for a in json.load(open(os.path.join(root, "manifest.json")))["assets"]:
        f = os.path.normpath(os.path.join(root, a["file"]))
        if f not in files:
            files.append(f)
print(f"{len(roots)} MVs, {len(files)} bundles")

BASE_FIELDS = {"m_GameObject", "m_Enabled", "m_Script", "m_Name", "m_EditorHideFlags", "m_EditorClassIdentifier"}
TRACK_FIELDS = {"m_Locked", "m_Muted", "m_CustomPlayableFullTypename", "m_Curves", "m_Parent", "m_Children",
                "m_Clips", "m_Version", "m_AnimClip", "m_Markers"}
PRIM = {"int": "int", "SInt32": "int", "UInt32": "uint", "float": "float", "double": "double", "bool": "bool",
        "UInt8": "byte", "SInt8": "sbyte", "SInt16": "short", "UInt16": "ushort", "SInt64": "long", "UInt64": "ulong",
        "string": "string", "char": "char", "unsigned int": "uint", "unsigned short": "ushort",
        "unsigned char": "byte", "long long": "long", "unsigned long long": "ulong", "short": "short",
        "Vector2f": "Vector2", "Vector3f": "Vector3", "Vector4f": "Vector4", "Quaternionf": "Quaternion",
        "ColorRGBA": "Color", "Rectf": "Rect", "AnimationCurve": "AnimationCurve", "Gradient": "Gradient",
        "Matrix4x4f": "Matrix4x4", "LayerMask": "LayerMask", "BitField": "LayerMask", "Hash128": "Hash128"}
PPTR_MAP = {"GameObject": "GameObject", "Transform": "Transform", "Material": "Material", "Texture2D": "Texture2D",
            "Texture": "Texture", "Mesh": "Mesh", "AnimationClip": "AnimationClip", "Animator": "Animator",
            "Renderer": "Renderer", "SkinnedMeshRenderer": "SkinnedMeshRenderer", "Camera": "Camera",
            "Light": "Light", "Shader": "Shader", "Object": "UnityEngine.Object", "Sprite": "Sprite",
            "AudioClip": "AudioClip", "Texture2DArray": "Texture2DArray", "Cubemap": "Cubemap",
            "MonoBehaviour": "MonoBehaviour", "Component": "Component", "ParticleSystem": "ParticleSystem",
            "Avatar": "Avatar", "RuntimeAnimatorController": "RuntimeAnimatorController"}

classes = {}          # full name -> dict(ns, name, fields(list), base, nested)
structs = {}          # struct type name -> fields
track_like, clip_refs = set(), set()

class _Node:
    def __init__(self, n):
        self.m_Name, self.m_Type, self.m_Children = n.m_Name, n.m_Type, []


def type_tree(o):
    """Root of the object's typetree. UnityPy < 1.10: serialized_type.node; 1.10: a flat node list with m_Level."""
    st = o.serialized_type
    if st is None:
        return None
    if hasattr(st, "node"):
        return st.node
    nodes = getattr(st, "nodes", None)
    if not nodes:
        return None
    root = _Node(nodes[0]); stack = [(nodes[0].m_Level, root)]
    for n in nodes[1:]:
        while stack and stack[-1][0] >= n.m_Level:
            stack.pop()
        node = _Node(n); stack[-1][1].m_Children.append(node); stack.append((n.m_Level, node))
    return root


def ctype(node, hint):
    t = node.m_Type
    if t in PRIM:
        return PRIM[t]
    m = re.match(r"PPtr<\$?(\w+)>", t)
    if m:
        return PPTR_MAP.get(m.group(1), f"@@PPTR:{m.group(1)}@@")
    if t in ("vector", "staticvector") or (node.m_Children and node.m_Children[0].m_Type == "Array"):
        arr = node.m_Children[0]
        return f"List<{ctype(arr.m_Children[1], hint + '_Item')}>"
    if t == "Array":
        return f"List<{ctype(node.m_Children[1], hint + '_Item')}>"
    # nested serializable struct/class
    name = re.sub(r"\W", "_", t)
    if name not in structs:
        structs[name] = None
        structs[name] = [(c.m_Name, ctype(c, name + "_" + c.m_Name)) for c in node.m_Children]
    return name

for f in files:
    env = UnityPy.load(f)
    for o in env.objects:
        if o.type.name != "MonoBehaviour":
            continue
        try:
            mb = o.read()
            sc = mb.m_Script.read()
        except Exception:
            continue
        full = f"{sc.m_Namespace}.{sc.m_ClassName}" if sc.m_Namespace else sc.m_ClassName
        if sc.m_AssemblyName != "Assembly-CSharp.dll":
            if sc.m_ClassName == "TimelineAsset":
                tt = o.read_typetree()
            continue
        node = type_tree(o)
        if node is None:
            if full not in classes:
                print("no typetree for", full)
            continue
        if full in classes:
            # Bundles built at different game versions serialize different field sets: keep the union (new fields appended;
            # Unity matches serialized fields by name, so a field absent from a bundle just keeps its default).
            c = classes[full]
            have = {n for n, _ in c["fields"]}
            skip = BASE_FIELDS | (TRACK_FIELDS if "TrackAsset" in c["base"] else set())
            for ch in node.m_Children:
                if ch.m_Name not in skip and ch.m_Name not in have:
                    c["fields"].append((ch.m_Name, ctype(ch, c["name"] + "_" + ch.m_Name))); have.add(ch.m_Name)
            continue
        tt = o.read_typetree()
        names = [c.m_Name for c in node.m_Children]
        is_go = tt["m_GameObject"]["m_PathID"] != 0
        if TRACK_FIELDS & set(names) >= {"m_Clips", "m_Children"}:
            base = "UnityEngine.Timeline.TrackAsset"
        elif is_go:
            base = "MonoBehaviour"
        else:
            base = "UnityEngine.Playables.PlayableAsset" if sc.m_ClassName.endswith("Clip") else "ScriptableObject"
        skip = BASE_FIELDS | (TRACK_FIELDS if "TrackAsset" in base else set())
        fields = [(c.m_Name, ctype(c, sc.m_ClassName + "_" + c.m_Name)) for c in node.m_Children if c.m_Name not in skip]
        classes[full] = dict(ns=sc.m_Namespace, name=sc.m_ClassName, base=base, fields=fields)

os.makedirs(out, exist_ok=True)
by_ns = collections.defaultdict(list)
for c in classes.values():
    by_ns[c["ns"]].append(c)
hdr = "// Auto-generated from SIFAS bundle typetrees by gen_stubs.py. Do not edit by hand.\n" \
      "using System;\nusing System.Collections.Generic;\nusing UnityEngine;\nusing UnityEngine.Playables;\nusing UnityEngine.Timeline;\nusing SifasStubTypes;\n\n"
known = {c["name"]: (f"{c['ns']}.{c['name']}" if c["ns"] else c["name"]) for c in classes.values()}
def resolve(t):
    return re.sub(r"@@PPTR:(\w+)@@", lambda m: known.get(m.group(1), "UnityEngine.Object"), t)
for c in classes.values():
    c["fields"] = [(n, resolve(t)) for n, t in c["fields"]]
for k, v in list(structs.items()):
    structs[k] = [(n, resolve(t)) for n, t in (v or [])]
def ident(n):
    return "@" + n if n in ("base", "object", "event", "default", "params", "operator", "fixed", "checked", "lock", "string", "out", "ref", "in", "is", "as") else n
for ns, cls in by_ns.items():
    lines = [hdr, f"namespace {ns}\n{{\n" if ns else ""]
    for c in sorted(cls, key=lambda c: c["name"]):
        if c["base"] == "UnityEngine.Playables.PlayableAsset":
            lines.append(f"    [Serializable] public partial class {c['name']} : PlayableAsset, ITimelineClipAsset\n    {{\n")
            # get_clipCaps in the game: LiveClipBase 0x2922F08 -> Blending; LiveMemberCullerClip 0x292F864 -> None;
            # CustomControlAsset 0x26E412C -> m_SupportLoop | ClipIn | SpeedMultiplier (m_SupportLoop is runtime-only, false here)
            caps = {"LiveMemberCullerClip": "ClipCaps.None", "CustomControlClip": "ClipCaps.ClipIn | ClipCaps.SpeedMultiplier"}.get(c["name"], "ClipCaps.Blending")
            lines.append("        public ClipCaps clipCaps { get { return " + caps + "; } }\n")
            lines.append("        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) { return CreateClipPlayable(graph, owner); }\n")
            lines.append("        partial void CreateClipPlayableImpl(PlayableGraph graph, GameObject owner, ref Playable result);\n")
            lines.append("        Playable CreateClipPlayable(PlayableGraph graph, GameObject owner) { var p = Playable.Null; CreateClipPlayableImpl(graph, owner, ref p); return p.IsNull() ? Playable.Create(graph) : p; }\n")
        else:
            lines.append(f"    [Serializable] public partial class {c['name']} : {c['base']}\n    {{\n")
        for fn, ft in c["fields"]:
            lines.append(f"        public {ft} {ident(fn)};\n")
        lines.append("    }\n\n")
    if ns:
        lines.append("}\n")
    open(os.path.join(out, f"{ns or 'Global'}.Stubs.cs"), "w").write("".join(lines))
s = [hdr, "namespace SifasStubTypes\n{\n"]
for name, fields in structs.items():
    s.append(f"    [Serializable] public class {name}\n    {{\n")
    for fn, ft in fields or []:
        s.append(f"        public {ft} {ident(fn)};\n")
    s.append("    }\n\n")
s.append("}\n")
open(os.path.join(out, "SifasStubTypes.cs"), "w").write("".join(s))
print(f"{len(classes)} classes in {len(by_ns)} namespaces, {len(structs)} nested types")
for c in sorted(classes.values(), key=lambda c: (c['base'], c['ns'], c['name'])):
    print(f"  {c['base']:36s} {c['ns']}.{c['name']} ({len(c['fields'])} fields)")
