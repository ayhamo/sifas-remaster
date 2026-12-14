"""D3D11 versions of the game's shaders, generated from the GLSL programs in the library's bundles.

The phone bundles carry GLES3 programs only (BundleConverter relabels them GLCore), so on Direct3D 11 every game shader
is "not supported". This tool reads each Shader object (UnityPy), rebuilds its ShaderLab state from the serialized form
(blend / cull / ztest / zwrite / stencil / colormask / offset, with [_Property] references kept), and translates every
GLSL variant (Unity hlslcc output) back to HLSL. Each pass gets one CGPROGRAM whose multi_compile groups come from the
variants' keyword sets; each variant's vertex / fragment code goes to its own include file (deduplicated by content),
picked by an #if chain on the keywords. The generated shaders are named "SifasD3D/<game name>"; ShaderFixer swaps a
material to that shader on D3D and on Metal (macOS player, 12-13). GL never uses them (#pragma only_renderers d3d11 metal).

usage (the project venv, which has UnityPy):
  .venv/Scripts/python.exe -I gen_d3d_shaders.py <out Assets dir> <bundle or dir> [<bundle or dir> ...]
writes <out>/Resources/ShadersD3D/*.shader and <out>/ShadersD3DInc/<shader>/*.hlsl (both folders are replaced).
"""
import sys, os, re, hashlib, shutil, collections
import UnityPy
from UnityPy.export.ShaderConverter import ShaderProgram
from UnityPy.helpers import CompressionHelper
from UnityPy.streams import EndianBinaryReader

PREFIX = 'SifasD3D/'
INC_ROOT = 'ShadersD3DInc'
DROP_KEYWORDS = {'PROCEDURAL_INSTANCING_ON'}   # particle GPU instancing reads a raw SSBO; without the keyword Unity draws the particles one by one

# names declared by UnityShaderVariables.cginc / HLSLSupport.cginc (auto-included in CGPROGRAM): never redeclared
BUILTIN = set('''_CosTime _LightPositionRange _LightProjectionParams _LightShadowData _LightSplitsFar _LightSplitsNear _ProjectionParams
_ScreenParams _SinTime _Time _WorldSpaceCameraPos _WorldSpaceLightPos0 _ZBufferParams glstate_lightmodel_ambient glstate_matrix_projection
glstate_matrix_transpose_modelview0 unity_4LightAtten0 unity_4LightPosX0 unity_4LightPosY0 unity_4LightPosZ0 unity_AmbientEquator
unity_AmbientGround unity_AmbientSky unity_CameraInvProjection unity_CameraProjection unity_CameraToWorld unity_CameraWorldClipPlanes
unity_DeltaTime unity_DynamicLightmapST unity_FogColor unity_FogParams unity_HalfStereoSeparation unity_IndirectSpecColor unity_LODFade
unity_LightAtten unity_LightColor unity_LightPosition unity_LightShadowBias unity_LightmapST unity_MatrixInvV unity_MatrixV unity_MatrixVP
unity_ObjectToWorld unity_OcclusionMaskSelector unity_OrthoParams unity_ProbeVolumeMin unity_ProbeVolumeParams unity_ProbeVolumeSizeInv
unity_ProbeVolumeWorldToObject unity_ProbesOcclusion unity_RenderingLayer unity_SHAb unity_SHAg unity_SHAr unity_SHBb unity_SHBg unity_SHBr
unity_SHC unity_ShadowColor unity_ShadowFadeCenterAndType unity_ShadowSplitSpheres unity_ShadowSplitSqRadii unity_SpecCube0_BoxMax
unity_SpecCube0_BoxMin unity_SpecCube0_HDR unity_SpecCube0_ProbePosition unity_SpecCube1_BoxMax unity_SpecCube1_BoxMin unity_SpecCube1_HDR
unity_SpecCube1_ProbePosition unity_SpotDirection unity_StereoEyeIndex unity_WorldToCamera unity_WorldToObject unity_WorldToShadow
unity_WorldTransformParams'''.split())
# built-in textures declared by UnityShaderVariables.cginc: name -> its sampler
BUILTIN_TEX = {'unity_Lightmap': 'samplerunity_Lightmap', 'unity_LightmapInd': 'samplerunity_Lightmap', 'unity_ShadowMask': 'samplerunity_ShadowMask',
               'unity_DynamicLightmap': 'samplerunity_DynamicLightmap', 'unity_DynamicDirectionality': 'samplerunity_DynamicLightmap',
               'unity_DynamicNormal': 'samplerunity_DynamicLightmap', 'unity_SpecCube0': 'samplerunity_SpecCube0',
               'unity_SpecCube1': 'samplerunity_SpecCube0', 'unity_ProbeVolumeSH': 'samplerunity_ProbeVolumeSH'}

BLEND = ['Zero', 'One', 'DstColor', 'SrcColor', 'OneMinusDstColor', 'SrcAlpha', 'OneMinusSrcColor', 'DstAlpha', 'OneMinusDstAlpha',
         'SrcAlphaSaturate', 'OneMinusSrcAlpha']
BLENDOP = ['Add', 'Sub', 'RevSub', 'Min', 'Max']
CMP = ['Always', 'Never', 'Less', 'Equal', 'LEqual', 'Greater', 'NotEqual', 'GEqual', 'Always']   # 0 = disabled -> Always
CULL = ['Off', 'Front', 'Back']
SOP = ['Keep', 'Zero', 'Replace', 'IncrSat', 'DecrSat', 'Invert', 'IncrWrap', 'DecrWrap']

class Unsupported(Exception): pass

def g(o, k, d=None):
    return getattr(o, k, d) if not isinstance(o, dict) else o.get(k, d)

def sval(v, names, fmt=None):
    """a SerializedShaderFloatValue: [_Prop] when bound to a property, else the constant (through names when given)"""
    n = g(v, 'name')
    if n and n != '<noninit>': return '[' + n + ']'
    x = g(v, 'val')
    if names is None: return fmt(x) if fmt else ('%g' % x)
    i = int(round(x)); return names[i] if 0 <= i < len(names) else str(i)

def spass(o):
    v = getattr(o, 'pass', None)
    return v if v is not None else getattr(o, 'pass_')

def is_default(v, val):
    n = g(v, 'name'); return (not n or n == '<noninit>') and abs(g(v, 'val') - val) < 1e-6

def colmask(v):
    n = g(v, 'name')
    if n and n != '<noninit>': return '[' + n + ']'
    m = int(round(g(v, 'val')))
    if m == 15: return None
    if m == 0: return '0'
    return ''.join(c for c, b in (('R', 8), ('G', 4), ('B', 2), ('A', 1)) if m & b)

# Unity stores some tag names upper-cased (QUEUE, LIGHTMODE, IGNOREPROJECTOR, SHADOWSUPPORT); ShaderLab source must spell
# them as documented, else "QUEUE" is an unknown tag (the smoke of 10089 drew in the opaque queue 2000 instead of 3000)
TAG_NAMES = {n.upper(): n for n in ('Queue', 'RenderType', 'LightMode', 'IgnoreProjector', 'ShadowSupport', 'DisableBatching',
                                     'ForceNoShadowCasting', 'CanUseSpriteAtlas', 'PreviewType', 'PerformanceChecks', 'RequireOptions',
                                     'PassFlags', 'RenderPipeline')}

def tags(tm, indent):
    t = g(tm, 'tags') or []
    if not t: return ''
    return indent + 'Tags { ' + ' '.join('"%s" = "%s"' % (TAG_NAMES.get(k.upper(), k), v) for k, v in t) + ' }\n'

def state_text(st):
    out = []
    if g(st, 'm_LOD'): out.append('  LOD %d' % g(st, 'm_LOD'))
    b = g(st, 'rtBlend0')
    if b is not None:
        if not (is_default(b.srcBlend, 1) and is_default(b.destBlend, 0) and is_default(b.srcBlendAlpha, 1) and is_default(b.destBlendAlpha, 0)):
            out.append('  Blend %s %s, %s %s' % (sval(b.srcBlend, BLEND), sval(b.destBlend, BLEND), sval(b.srcBlendAlpha, BLEND), sval(b.destBlendAlpha, BLEND)))
        if not (is_default(b.blendOp, 0) and is_default(b.blendOpAlpha, 0)):
            out.append('  BlendOp %s, %s' % (sval(b.blendOp, BLENDOP), sval(b.blendOpAlpha, BLENDOP)))
        cm = colmask(b.colMask)
        if cm is not None: out.append('  ColorMask ' + cm)
    if g(st, 'alphaToMask') is not None and not is_default(st.alphaToMask, 0): out.append('  AlphaToMask ' + sval(st.alphaToMask, ['Off', 'On']))
    if g(st, 'zClip') is not None and not is_default(st.zClip, 1): out.append('  ZClip ' + sval(st.zClip, ['False', 'True']))
    out.append('  ZTest ' + sval(st.zTest, CMP))
    out.append('  ZWrite ' + sval(st.zWrite, ['Off', 'On']))
    out.append('  Cull ' + sval(st.culling, CULL))
    if not (is_default(st.offsetFactor, 0) and is_default(st.offsetUnits, 0)):
        out.append('  Offset %s, %s' % (sval(st.offsetFactor, None), sval(st.offsetUnits, None)))
    # stencil: on when any value differs from the defaults (Ref 0, masks 255, Always / Keep)
    ops = [('', st.stencilOp), ('Front', st.stencilOpFront), ('Back', st.stencilOpBack)]
    def opdef(o): return is_default(o.comp, 8) and is_default(spass(o), 0) and is_default(o.fail, 0) and is_default(o.zFail, 0)
    dflt = is_default(st.stencilRef, 0) and is_default(st.stencilReadMask, 255) and is_default(st.stencilWriteMask, 255) and all(opdef(o) for _, o in ops)
    if not dflt:
        s = ['  Stencil {', '   Ref ' + sval(st.stencilRef, None), '   ReadMask ' + sval(st.stencilReadMask, None), '   WriteMask ' + sval(st.stencilWriteMask, None)]
        same = all(opdef(o) for _, o in ops[1:])
        for suf, o in (ops[:1] if same else ops[1:]):
            s += ['   Comp%s %s' % (suf, sval(o.comp, CMP)), '   Pass%s %s' % (suf, sval(spass(o), SOP)),
                  '   Fail%s %s' % (suf, sval(o.fail, SOP)), '   ZFail%s %s' % (suf, sval(o.zFail, SOP))]
        s.append('  }'); out += s
    return '\n'.join(out) + '\n'

def prop_text(p):
    name, desc = p.m_Name, (p.m_Description or p.m_Name).replace('"', "'")
    t = p.m_Type
    dv = getattr(p, 'm_DefValue', None) or [getattr(p, 'm_DefValue_%d_' % i) for i in range(4)]
    if t == 0: return '  %s ("%s", Color) = (%g,%g,%g,%g)' % (name, desc, dv[0], dv[1], dv[2], dv[3])
    if t == 1: return '  %s ("%s", Vector) = (%g,%g,%g,%g)' % (name, desc, dv[0], dv[1], dv[2], dv[3])
    if t == 2: return '  %s ("%s", Float) = %g' % (name, desc, dv[0])
    if t == 3: return '  %s ("%s", Range(%g, %g)) = %g' % (name, desc, dv[1], dv[2], dv[0])
    if t == 4:
        dim = {2: '2D', 3: '3D', 4: 'Cube', 5: '2DArray', 6: 'CubeArray'}.get(p.m_DefTexture.m_TexDim, '2D')
        return '  %s ("%s", %s) = "%s" {}' % (name, desc, dim, p.m_DefTexture.m_DefaultName or 'white')
    if t == 5: return '  %s ("%s", Int) = %d' % (name, desc, int(dv[0]))
    return None

# ---------------------------------------------------------------- GLSL (hlslcc) -> HLSL
TYPE_RE = [(re.compile(r'\bvec([234])\b'), r'float\1'), (re.compile(r'\bivec([234])\b'), r'int\1'), (re.compile(r'\buvec([234])\b'), r'uint\1'),
           (re.compile(r'\bbvec([234])\b'), r'bool\1'), (re.compile(r'\bmat([234])\b'), r'float\1x\1')]
PREC = re.compile(r'\b(highp|mediump|lowp)\s+')
SCALAR_T = {'float', 'int', 'uint', 'bool'}
RENAME = {'mix': 'lerp', 'fract': 'frac', 'inversesqrt': 'rsqrt', 'dFdx': 'ddx', 'dFdy': 'ddy', 'roundEven': 'round',
          'uintBitsToFloat': 'asfloat', 'intBitsToFloat': 'asfloat', 'floatBitsToUint': 'asuint', 'floatBitsToInt': 'asint', 'mod': 'glsl_mod'}
CMPF = {'lessThan': '<', 'greaterThan': '>', 'lessThanEqual': '<=', 'greaterThanEqual': '>=', 'equal': '==', 'notEqual': '!='}
IDENT = re.compile(r'[A-Za-z_][A-Za-z0-9_]*')

def conv_types(s):
    s = PREC.sub('', s)
    for r, t in TYPE_RE: s = r.sub(t, s)
    return s

def split_args(s, i):
    """s[i] == '(' : returns (args, index after ')')"""
    depth, args, cur, j = 0, [], [], i + 1
    while j < len(s):
        c = s[j]
        if c in '([': depth += 1
        elif c in ')]':
            if depth == 0: args.append(''.join(cur)); return args, j + 1
            depth -= 1
        elif c == ',' and depth == 0: args.append(''.join(cur)); cur = []; j += 1; continue
        cur.append(c); j += 1
    raise Unsupported('unbalanced parens')

def bracket(s, i):
    depth, j = 0, i
    while j < len(s):
        if s[j] == '[': depth += 1
        elif s[j] == ']':
            depth -= 1
            if depth == 0: return s[i + 1:j], j + 1
        j += 1
    raise Unsupported('unbalanced brackets')

class Ctx:
    def __init__(self, stage):
        self.stage = stage; self.samplers = {}; self.mats = {}

def rw(s, ctx):
    """rewrites function calls / constructors / matrix arrays in an expression or statement (types already converted)"""
    out, i = [], 0
    while i < len(s):
        m = IDENT.match(s, i)
        if not m or (i > 0 and (s[i - 1].isalnum() or s[i - 1] in '_.')):
            out.append(s[i]); i += 1; continue
        name = m.group(0); j = m.end()
        if name.startswith('hlslcc_mtx4x4') and j < len(s) and s[j] == '[':
            base = name[len('hlslcc_mtx4x4'):]; idx, k = bracket(s, j); idx = rw(idx, ctx)
            n = ctx.mats.get(base, 4)
            if n <= 4: out.append('transpose(%s)[%s]' % (base, idx))
            else: out.append('transpose(%s[(%s) / 4])[(%s) %% 4]' % (base, idx, idx))
            i = k; continue
        k = j
        while k < len(s) and s[k] == ' ': k += 1
        if k < len(s) and s[k] == '(':
            args, e = split_args(s, k); a = [rw(x, ctx) for x in args]
            out.append(call(name, a, ctx)); i = e; continue
        if k < len(s) and s[k] == '[' and re.match(r'(float|int|uint|bool)[234]?$', name):
            # array constructor T[n](...)
            _, k2 = bracket(s, k)
            if k2 < len(s) and s[k2] == '(':
                args, e = split_args(s, k2); out.append('{' + ', '.join(rw(x, ctx) for x in args) + '}'); i = e; continue
        out.append(name); i = j
    return ''.join(out)

def call(name, a, ctx):
    A = ', '.join(a)
    if re.match(r'(float|int|uint|bool|half)([234])?$', name):
        if len(a) == 1: return '((%s)(%s))' % (name, a[0])
        return '%s(%s)' % (name, A)
    if name in CMPF: return '((%s) %s (%s))' % (a[0], CMPF[name], a[1])
    if name == 'not': return '(!(%s))' % a[0]
    if name == 'atan' and len(a) == 2: return 'atan2(%s)' % A
    if name in RENAME: return '%s(%s)' % (RENAME[name], A)
    if name == 'bitfieldExtract': raise Unsupported('bitfieldExtract')
    if name in ('texture', 'textureLod', 'texelFetch', 'textureGrad', 'textureOffset', 'textureLodOffset', 'textureProj', 'textureSize'):
        smp = a[0].strip()
        if smp not in ctx.samplers: raise Unsupported('texture call on ' + smp)
        typ, sname, smp = ctx.samplers[smp]
        if typ == 'shadow':
            if name in ('texture', 'textureLod'): return '%s.SampleCmpLevelZero(%s, (%s).xy, (%s).z)' % (smp, sname, a[1], a[1])
            raise Unsupported(name + ' on shadow sampler')
        if typ == 'shadowcube':
            if name in ('texture', 'textureLod'): return '%s.SampleCmpLevelZero(%s, (%s).xyz, (%s).w)' % (smp, sname, a[1], a[1])
            raise Unsupported(name + ' on shadow sampler')
        if name == 'texture':
            if ctx.stage == 'v': return '%s.SampleLevel(%s, %s, 0)' % (smp, sname, a[1])
            if len(a) == 3: return '%s.SampleBias(%s, %s, %s)' % (smp, sname, a[1], a[2])
            return '%s.Sample(%s, %s)' % (smp, sname, a[1])
        if name == 'textureLod': return '%s.SampleLevel(%s, %s, %s)' % (smp, sname, a[1], a[2])
        if name == 'textureGrad': return '%s.SampleGrad(%s, %s, %s, %s)' % (smp, sname, a[1], a[2], a[3])
        if name == 'texelFetch':
            n = {'2d': 2, '2darray': 3, '3d': 3}.get(typ)
            if n is None: raise Unsupported('texelFetch on ' + typ)
            return '%s.Load(int%d((%s), (%s)))' % (smp, n + 1, a[1], a[2])
        raise Unsupported(name)
    return '%s(%s)' % (name, A)

DECL = re.compile(r'^(?:layout\s*\(([^)]*)\)\s*)?(flat\s+|noperspective\s+|centroid\s+)*(?:(uniform|in|out|const)\s+)?([A-Za-z_][A-Za-z0-9_]*)\s+([A-Za-z_][A-Za-z0-9_]*)\s*(\[\s*(\d+)\s*\])?\s*(=.*)?;\s*$')
SAMPLER_T = {'sampler2D': ('2d', 'Texture2D', 2), 'samplerCube': ('cube', 'TextureCube', 3), 'sampler3D': ('3d', 'Texture3D', 3),
             'sampler2DArray': ('2darray', 'Texture2DArray', 3), 'sampler2DShadow': ('shadow', 'Texture2D', 2), 'samplerCubeShadow': ('shadowcube', 'TextureCube', 3)}
WIDTH = {'float': 1, 'int': 1, 'uint': 1, 'bool': 1}
def tinfo(t):
    m = re.match(r'(float|int|uint|bool)([234])?$', t)
    if not m: raise Unsupported('varying type ' + t)
    return m.group(1), int(m.group(2) or 1)

def parse_stage(code, stage):
    """-> dict(uniforms, textures, inputs, outputs, statics, body) of one hlslcc stage"""
    ctx = Ctx(stage)
    lines = code.replace('\r', '').split('\n')
    res = {'uniforms': [], 'textures': [], 'inputs': {}, 'outputs': {}, 'statics': [], 'body': [], 'targets': {}, 'depth': False}
    in_func = 0; pending = []
    # first pass: declarations (to know samplers / matrices before rewriting code)
    raw = []
    for ln in lines:
        s = ln.strip()
        if not s or s.startswith('#version') or s.startswith('#extension') or s.startswith('precision '): continue
        raw.append(ln)
    depth = 0; body = []
    # a shadow map sampled both with compare (hlslcc_zcmp<name>) and without: the compare sampler takes sampler<name>,
    # the plain reads an inline linear/clamp sampler
    shadow_objs = set(re.findall(r'sampler(?:2D|Cube)Shadow\s+hlslcc_zcmp(\w+)', code))
    tex_decl = {}
    for ln in raw:
        s = conv_types(ln.strip())
        if depth == 0 and not s.startswith('#'):
            m = DECL.match(s)
            if m and '(' not in re.sub(r'^layout\s*\([^)]*\)\s*', '', s).split('=')[0]:
                layout, interp, qual, typ, name, _, arr, init = m.groups()
                arrn = int(arr) if arr else None
                if typ in SAMPLER_T:
                    kind, tt, _ = SAMPLER_T[typ]
                    obj = name[len('hlslcc_zcmp'):] if name.startswith('hlslcc_zcmp') else name
                    if kind.startswith('shadow'): sname, stype = 'sampler' + obj, 'SamplerComparisonState'
                    elif obj in shadow_objs: sname, stype = 'sifas_linear_clamp_sampler', 'SamplerState'
                    else: sname, stype = BUILTIN_TEX.get(obj, 'sampler' + obj), 'SamplerState'
                    ctx.samplers[name] = (kind, sname, obj)
                    if obj not in BUILTIN_TEX:
                        if obj not in tex_decl: tex_decl[obj] = 1; res['textures'].append('%s %s;' % (tt, obj))
                        if sname not in tex_decl: tex_decl[sname] = 1; res['textures'].append('%s %s;' % (stype, sname))
                    continue
                if qual == 'uniform':
                    if name.startswith('hlslcc_mtx4x4'):
                        base = name[len('hlslcc_mtx4x4'):]; ctx.mats[base] = arrn or 4
                        if base not in BUILTIN:
                            res['uniforms'].append('float4x4 %s%s;' % (base, '[%d]' % (arrn // 4) if arrn and arrn > 4 else ''))
                    elif name.startswith('hlslcc_mtx'): raise Unsupported('matrix ' + name)
                    elif name not in BUILTIN:
                        res['uniforms'].append('%s %s%s;' % (typ, name, '[%d]' % arrn if arrn else ''))
                    continue
                if qual == 'in' and stage == 'v': res['inputs'][name] = typ; continue
                if qual == 'in' and stage == 'f': res['inputs'][name] = (typ, bool(interp and 'flat' in interp)); continue
                if qual == 'out' and stage == 'v': res['outputs'][name] = (typ, bool(interp and 'flat' in interp)); continue
                if qual == 'out' and stage == 'f':
                    loc = 0
                    if layout:
                        lm = re.search(r'location\s*=\s*(\d+)', layout); loc = int(lm.group(1)) if lm else 0
                    res['targets'][name] = (typ, loc); continue
                if qual == 'const':
                    res['statics'].append('static const %s %s%s %s;' % (typ, name, '[%d]' % arrn if arrn else '', rw(init, ctx))); continue
                if qual is None and init is None:
                    res['statics'].append('static %s %s%s;' % (typ, name, '[%d]' % arrn if arrn else '')); continue
            if re.match(r'^(layout\s*\(.*\)\s*)?(readonly\s+|writeonly\s+)*buffer\b', s) or re.match(r'^uniform\s+\w+\s*\{?$', s):
                raise Unsupported('buffer/uniform block')
        if s.startswith('#'):
            body.append(s); continue
        depth += s.count('{') - s.count('}')
        body.append(s)
    out = []
    for s in body:
        if s.startswith('#'): out.append(s); continue
        s = s.replace('gl_Position', 'glsl_Position').replace('gl_FragDepth', 'glsl_FragDepth')
        if 'gl_' in s: raise Unsupported('builtin ' + re.search(r'gl_\w+', s).group(0))
        s = re.sub(r'\bvoid\s+main\s*\(\s*\)', 'void glsl_main()', s)
        out.append(rw(s, ctx))
    res['body'] = out
    res['depth'] = any('glsl_FragDepth' in x for x in out)
    return res

def split_glsl(code):
    code = code.replace('\r', '')
    a = code.find('#ifdef VERTEX\n'); b = code.find('#ifdef FRAGMENT\n')
    if a < 0 or b < a: raise Unsupported('no VERTEX/FRAGMENT sections')
    v = code[a + len('#ifdef VERTEX\n'):b]; f = code[b + len('#ifdef FRAGMENT\n'):]
    v = v[:v.rstrip().rfind('#endif')]; f = f[:f.rstrip().rfind('#endif')]
    return v, f

IN_SEM = {'in_POSITION0': 'POSITION', 'in_NORMAL0': 'NORMAL', 'in_TANGENT0': 'TANGENT', 'in_COLOR0': 'COLOR', 'in_BLENDWEIGHTS0': 'BLENDWEIGHTS',
          'in_BLENDINDICES0': 'BLENDINDICES'}
def in_sem(n):
    if n in IN_SEM: return IN_SEM[n]
    m = re.match(r'in_TEXCOORD(\d+)$', n)
    if m: return 'TEXCOORD' + m.group(1)
    raise Unsupported('vertex input ' + n)

def widen(t, w):
    b, n = tinfo(t); return b + (str(w) if w > 1 else '')

def pad_to(expr, t_from, t_to):
    b, n = tinfo(t_from); b2, n2 = tinfo(t_to)
    if n == n2: return '(%s)(%s)' % (t_to, expr) if b != b2 else expr
    return '%s(%s%s)' % (t_to, expr, ', 0' * (n2 - n))

def sw(expr, n_from, n_to):
    return expr if n_from == n_to else expr + '.' + 'xyzw'[:n_to]

# ---------------------------------------------------------------- per shader
def sanitize(n): return re.sub(r'[^A-Za-z0-9_]+', '_', n).strip('_')

# The GLSL was compiled for OpenGL: clip z in [-w, w] (near -w) and no projection flip for render textures, and some
# programs rely on it (the member outline pushes clip z back by a constant). The translated code therefore runs in GL
# clip space: it sees the GL form of Unity's D3D projection (y flip undone, reversed z [w, 0] mapped back to [-w, w])
# and _ProjectionParams.x = 1 as on GL, and its gl_Position is mapped to D3D clip space at the end of the vertex
# program. GL.GetGPUProjectionMatrix on D3D: row1 *= -1 when flipped (_ProjectionParams.x = -1), row2 = 0.5 (row3 - row2).
GL_CONV = '''static float glsl_flip;
static float4x4 glsl_MatrixVP, glsl_MatrixP;
static float4 glsl_ProjectionParams;
float4x4 glsl_proj_to_gl(float4x4 m) {
  m[1] *= glsl_flip;
#if defined(UNITY_REVERSED_Z)
  m[2] = m[3] - 2.0 * m[2];
#else
  m[2] = 2.0 * m[2] - m[3];
#endif
  return m;
}
float4 glsl_clip_to_api(float4 p) {
#if defined(UNITY_REVERSED_Z)
  return float4(p.x, p.y * glsl_flip, 0.5 * (p.w - p.z), p.w);
#else
  return float4(p.x, p.y * glsl_flip, 0.5 * (p.w + p.z), p.w);
#endif
}
void glsl_setup() {
  glsl_flip = _ProjectionParams.x;
  glsl_MatrixVP = glsl_proj_to_gl(unity_MatrixVP);
  glsl_MatrixP = glsl_proj_to_gl(UNITY_MATRIX_P);
  glsl_ProjectionParams = float4(1.0, _ProjectionParams.yzw);
}
#define unity_MatrixVP glsl_MatrixVP
#define _ProjectionParams glsl_ProjectionParams'''.split('\n')

def gen_pass(shader_name, pi, ps, progs, inc_dir, inc_rel, report):
    """CGPROGRAM text of one normal pass"""
    variants = []   # (global kws, local kws, vs dict, fs dict)
    seen = set(); fails = collections.Counter()
    for sp in ps.progVertex.m_SubPrograms:
        if sp.m_BlobIndex in seen: continue
        seen.add(sp.m_BlobIndex)
        sub = progs.m_SubPrograms[sp.m_BlobIndex]
        kws = list(sub.m_Keywords) + list(sub.m_LocalKeywords or [])
        if any(k in DROP_KEYWORDS for k in kws): continue
        try:
            v, f = split_glsl(bytes(sub.m_ProgramCode).decode('utf8'))
            variants.append((set(sub.m_Keywords), set(sub.m_LocalKeywords or []), parse_stage(v, 'v'), parse_stage(f, 'f')))
        except Unsupported as e: fails[str(e)] += 1
    if fails: report.append('  %s pass %d: %d variants skipped: %s' % (shader_name, pi, sum(fails.values()), dict(fails)))
    if not variants: raise Unsupported('no translatable variant')
    allk = set(); localk = set()
    for gk, lk, _, _ in variants: allk |= gk | lk; localk |= lk
    sets = [frozenset(gk | lk) for gk, lk, _, _ in variants]
    # keyword groups: keywords that never appear together share one multi_compile line
    groups = []
    for k in sorted(allk):
        for gr in groups:
            if all(not (k in s and o in s) for o in gr for s in sets): gr.append(k); break
        else: groups.append([k])
    pragmas = []
    for gr in groups:
        none = any(not (set(gr) & s) for s in sets)
        loc = '_local' if all(k in localk for k in gr) else ''
        pragmas.append('#pragma multi_compile%s %s%s' % (loc, '__ ' if none else '', ' '.join(gr)))
    # union structs
    vin, vary, targ = {}, {}, {}
    for _, _, vs, fs in variants:
        for n, t in vs['inputs'].items():
            b, w = tinfo(t); ob = vin.get(n); vin[n] = (b, max(w, ob[1] if ob else 0))
        for n, (t, fl) in list(vs['outputs'].items()) + list(fs['inputs'].items()):
            b, w = tinfo(t); ob = vary.get(n); vary[n] = (b, max(w, ob[1] if ob else 0), fl or (ob[2] if ob else False))
        for n, (t, loc) in fs['targets'].items(): targ[n] = (t, loc)
    depth = any(fs['depth'] for _, _, _, fs in variants)
    # one $Globals layout for the whole pass: Unity's D3D11 backend fills one $Globals buffer for the vertex and the fragment
    # stage, so uniforms declared per stage (each stage at its own offsets) read each other's values (AS/General/Transparent:
    # the vertex _MainTex_ST got the fragment _TintColor (2,2,2,1), the 11060 glow sampled the wrong atlas cell). All uniforms
    # of all variants and both stages are declared once in the .shader, in one order, and not in the includes.
    unis = {}
    for _, _, vs, fs in variants:
        for u in vs['uniforms'] + fs['uniforms']:
            m = re.match(r'^(\w+) (\w+)(?:\[(\d+)\])?;$', u)
            if not m: raise Unsupported('uniform %r' % u)
            t, n, k = m.group(1), m.group(2), int(m.group(3) or 0)
            o = unis.get(n)
            if o and o[0] != t: raise Unsupported('uniform %s declared as %s and %s' % (n, o[0], t))
            unis[n] = (t, max(k, o[1] if o else 0))
    uni_decl = ['%s %s%s;' % (t, n, '[%d]' % k if k else '') for n, (t, k) in sorted(unis.items())]
    sname = sanitize(shader_name) + '_p%d' % pi
    st = ['struct %s_in {' % sname] + ['  %s%s %s : %s;' % (b, w if w > 1 else '', n, in_sem(n)) for n, (b, w) in sorted(vin.items())] + ['};']
    st += ['struct %s_v2f {' % sname, '  float4 glsl_pos : SV_POSITION;']
    for i, (n, (b, w, fl)) in enumerate(sorted(vary.items())):
        st.append('  %s%s%s %s : TEXCOORD%d;' % ('nointerpolation ' if fl or b != 'float' else '', b, w if w > 1 else '', n, i))
    st.append('};')
    st += ['struct %s_out {' % sname] + ['  %s %s : SV_Target%d;' % (t, n, loc) for n, (t, loc) in sorted(targ.items(), key=lambda x: x[1][1])]
    if depth: st.append('  float glsl_FragDepth : SV_Depth;')
    st.append('};')
    # include files, deduplicated
    def write(kind, d):
        if kind == 'v':
            ent = ['%s_v2f vert(%s_in glsl_v) {' % (sname, sname)]
            for n, t in d['inputs'].items():
                b, w = tinfo(t); ent.append('  %s = %s;' % (n, sw('glsl_v.' + n, vin[n][1], w)))
            ent += ['  glsl_setup();', '  glsl_main();', '  %s_v2f o = (%s_v2f)0;' % (sname, sname), '  o.glsl_pos = glsl_clip_to_api(glsl_Position);']
            for n, (t, fl) in d['outputs'].items():
                ent.append('  o.%s = %s;' % (n, pad_to(n, t, vary[n][0] + (str(vary[n][1]) if vary[n][1] > 1 else ''))))
            ent += ['  return o;', '}']
            decl = ['static %s %s;' % (t, n) for n, t in d['inputs'].items()] + ['static %s %s;' % (t, n) for n, (t, _) in d['outputs'].items()]
            decl.append('static float4 glsl_Position;')
        else:
            ent = ['%s_out frag(%s_v2f glsl_i) {' % (sname, sname)]
            for n, (t, fl) in d['inputs'].items():
                b, w = tinfo(t); ent.append('  %s = %s;' % (n, sw('glsl_i.' + n, vary[n][1], w)))
            ent += ['  glsl_setup();', '  glsl_main();', '  %s_out o = (%s_out)0;' % (sname, sname)]
            for n in d['targets']: ent.append('  o.%s = %s;' % (n, n))
            if d['depth']: ent.append('  o.glsl_FragDepth = glsl_FragDepth;')
            ent += ['  return o;', '}']
            decl = ['static %s %s;' % (t, n) for n, (t, _) in d['inputs'].items()] + ['static %s %s;' % (t, n) for n, (t, _) in d['targets'].items()]
            if d['depth']: decl.append('static float glsl_FragDepth;')
        text = '\n'.join(d['textures'] + decl + d['statics'] + d['body'] + ent) + '\n'
        # the projection goes by the name glsl_MatrixP in the includes instead of a #define in the .shader: Unity's shader
        # upgrader rewrites glstate_matrix_projection to UNITY_MATRIX_P in .shader files on import (not in includes), which
        # broke that #define and left the includes on the raw D3D projection (AS/SoftParticleBillboard y-mirrored, z wrong)
        text = re.sub(r'\bglstate_matrix_projection\b', 'glsl_MatrixP', text)
        h =hashlib.sha1(text.encode()).hexdigest()[:12]
        fn = '%s_%s.hlsl' % (kind, h)
        p = os.path.join(inc_dir, fn)
        if not os.path.exists(p): open(p, 'w', newline='\n').write(text)
        return inc_rel + '/' + fn
    chain_v, chain_f = [], []
    for gk, lk, vs, fs in sorted(variants, key=lambda x: -len(x[0] | x[1])):
        ks = sorted(gk | lk)
        cond = ' && '.join('defined(%s)' % k for k in ks) or '1'
        chain_v.append((cond, write('v', vs))); chain_f.append((cond, write('f', fs)))
    def chain(c):
        t = []
        # the last entry (fewest keywords) is the #else: a keyword combination with no variant of its own still compiles
        for i, (cond, inc) in enumerate(c):
            if len(c) > 1 and i == len(c) - 1: t.append('#else')
            else: t.append(('#if ' if i == 0 else '#elif ') + cond)
            t.append('#include "%s"' % inc)
        t.append('#endif'); return t
    body = ['CGPROGRAM', '#pragma vertex vert', '#pragma fragment frag', '#pragma target 4.0', '#pragma only_renderers d3d11 metal'] + pragmas
    body += ['#define glsl_mod(x, y) ((x) - (y) * floor((x) / (y)))'] + st + uni_decl + GL_CONV
    body += ['#if defined(SHADER_STAGE_VERTEX)'] + chain(chain_v) + ['#elif defined(SHADER_STAGE_FRAGMENT)'] + chain(chain_f) + ['#endif', 'ENDCG']
    report.append('  %s pass %d: %d variants, keyword groups %s' % (shader_name, pi, len(variants), ' | '.join(' '.join(gr) for gr in groups) or '-'))
    return '\n'.join(body) + '\n'

def gen_shader(sh, assets, report, known):
    pf = sh.m_ParsedForm; name = pf.m_Name
    blob = bytes(sh.compressedBlob)
    def entry(a, i): x = a[i]; return x[0] if isinstance(x, list) else x
    plat = list(sh.platforms)
    if 15 not in plat: raise Unsupported('no GLCore programs (platforms %s)' % plat)
    i = plat.index(15)
    data = CompressionHelper.decompress_lz4(blob[entry(sh.offsets, i):entry(sh.offsets, i) + entry(sh.compressedLengths, i)], entry(sh.decompressedLengths, i))
    progs = ShaderProgram(EndianBinaryReader(data, endian='<'), sh.object_reader.version)
    inc_rel = 'Assets/%s/%s' % (INC_ROOT, sanitize(name))
    inc_dir = os.path.join(assets, INC_ROOT, sanitize(name)); os.makedirs(inc_dir, exist_ok=True)
    out = ['// generated by tools/d3d11/gen_d3d_shaders.py from the game shader "%s" (GLCore programs); do not edit' % name,
           'Shader "%s%s" {' % (PREFIX, name), 'Properties {']
    for p in pf.m_PropInfo.m_Props:
        t = prop_text(p)
        if t: out.append(t)
    out.append('}')
    for si, ss in enumerate(pf.m_SubShaders):
        out.append('SubShader {')
        if g(ss, 'm_LOD'): out.append(' LOD %d' % ss.m_LOD)
        out.append(tags(ss.m_Tags, ' ').rstrip('\n'))
        for pi, ps in enumerate(ss.m_Passes):
            if ps.m_Type == 1:   # UsePass
                out.append(' UsePass "%s%s"' % (PREFIX, ps.m_UseName)); continue
            if ps.m_Type == 2:
                out.append(' GrabPass { %s}' % ('"%s" ' % ps.m_TextureName if ps.m_TextureName else '')); continue
            st = ps.m_State
            out.append(' Pass {')
            if st.m_Name: out.append('  Name "%s"' % st.m_Name)
            out.append(tags(st.m_Tags, '  ').rstrip('\n'))
            out.append(state_text(st).rstrip('\n'))
            out.append(gen_pass(name, pi, ps, progs, inc_dir, inc_rel, report))
            out.append(' }')
        out.append('}')
    fb = pf.m_FallbackName
    if fb and fb in known: out.append('Fallback "%s%s"' % (PREFIX, fb))
    out.append('}')
    return name, '\n'.join(x for x in out if x != '') + '\n'

def main():
    assets = sys.argv[1]; files = []
    for a in sys.argv[2:]:
        if os.path.isdir(a): files += [os.path.join(a, f) for f in sorted(os.listdir(a))]
        else: files.append(a)
    shaders = {}
    for f in files:
        env = UnityPy.load(f)
        for o in env.objects:
            if o.type.name != 'Shader': continue
            sh = o.read()
            if sh.m_ParsedForm.m_Name not in shaders: shaders[sh.m_ParsedForm.m_Name] = sh
    outdir = os.path.join(assets, 'Resources', 'ShadersD3D')
    for d in (outdir, os.path.join(assets, INC_ROOT)):
        if os.path.isdir(d): shutil.rmtree(d)
    os.makedirs(outdir)
    report, ok, bad = [], [], []
    for name in sorted(shaders):
        try:
            n, text = gen_shader(shaders[name], assets, report, set(shaders))
            open(os.path.join(outdir, sanitize(n) + '.shader'), 'w', newline='\n').write(text); ok.append(n)
        except Unsupported as e:
            bad.append((name, str(e)))
    print('\n'.join(report))
    print('generated %d shaders' % len(ok))
    for n, e in bad: print('NOT GENERATED', n, ':', e)

if __name__ == '__main__':
    main()
