// The arcade's model shader for STAGE meshes (arcade-stage prototype, switch -arcstage, ArcStageModel.cs): the stage side of
// ArcMember.shader. Port of the ll3model programs the stock stages use (disassembly: notes/arcade_stage/README.md, dumps by
// notes/arcade_stage/work/shd.py; key 0 unlit, key 0x10 lit, key 0x100 alpha test, keys 0x8 / 0x800000 change no arithmetic):
//   vertex  ll3model-ABC: A = 1 vertex colour (COLOR x vModifierColor, else vModifierColor alone), B = 3 world position and
//           world normal out (cube env), C = 1 tangent / binormal out (normal map)
//   pixel   ll3model-0B00E0G0: B normal map (lit programs only), E = 3 world cube env map, G mask (y: emission, z: ssao weight)
// Unlit (mad v10 0x10 clear, most stage materials): lit = saturate(1 + A) = 1. Lit: 3 directional lights and 2 point lights
// (diffuse max(N.L, 0), specular pow(max(N.H, 1e-4), power) x spec x colour x N.L, points x attenuation
// saturate(scale pow(max(d - w, 0), exp) + bias), FUN_14030d050: scale -1 / (far^e - near^e), bias far^e / (far^e - near^e)),
// lit = saturate(D + A), + S. Then out = lit x tex x vcol + env x gEnvironmentColor x lit + (10 vEmissionColor +
// gEmissionColor.rgb x w) (x mask.y), then fog on every program: f = saturate((d - start) / (end - start)) x density, d = view
// distance, colour lerp(fog0, fog1, f), out = lerp(out, colour, f). SSAO (t9) white, as ArcMember (the arcade's SSAO is off: notes/arcade_ssao/README.md).
// Cube env (E = 3): R = reflect(-(cam - P), n) in arcade world, sampled at (R.x, R.y, -R.z) (D3D cube). Here the 6 faces are a
// Texture2DArray and the D3D face table picks face and (u, v) (v = 0 the top row: Unity v = 1 - v), so no engine cube
// convention is involved. Arcade world = Unity world with X mirrored, divided by _StScale (ArcDance.WorldScale).
// Distances (fog, point lights) are in arcade units: Unity distance / _StScale.
// The other stage program families (all 36 stages; arc_stage_export.py "prog", _Prog; _Prog 0 with the new features 0 is the
// program above unchanged). Pixel digits ll3model-ABCDEFGH: A spec map (tSpecularMap t2, x the specular), C lightmap (tLightMap
// t6: lit saturate(D x lm + A), S x lm; unlit saturate(lm + A)), E 1 sphere env (view-space normal, x mask.x) / 2 planar env
// (c = camera, or normalize(c) x envc.w when envc.w > 0.1; I = normalize(c - P), R = I - 2 (I.n) n, uv = (0.5 - R.x, 1 + R.y),
// 0 outside [0, 1]; x envc.rgb x lit) / 3 cube, F rim (ArcMember's formula on the unlit base), G mask, H shadow (tSssTexture:
// base x (lit (1 - 2 s) + 2 s)). D (toon) is on no stage: not ported.
//   _Prog 1 ll3monitor: tex x vModifierColor (x the members' shadow when lit) + 10 vEmission + gEmission.rgb x w, fog.
//           _Prog 2 ll3model_nofog: no fog.
//   _Prog 3 fur_simple: baked shells, h = TEXCOORD2.x; vertex P += h x furP.x x normalize(n + h x vel); discard when
//           furmap(uv x fs.w).x < lerp(fs.x, fs.y, h); alpha = n.a x c.a x (1 - h); the lit variant 3 directional + 2 points.
//   _Prog 4 no-pass materials (.mad pass count 0): the exe's built-in default programs (VS 95c25e24, PS 466ab75b lit /
//           bb6bd394 unlit, hooked on 1900 by stghook mode 4), see the branch in frag.
// Traced since (stghook mode 4 on 1900, notes/arcade_stage/README.md): the lit stage draws run the 0x2xx variants: two
// directional lights (vDirLights[0..3]) and the point and spot lights through the light prepass (t10 / t11, PrePoint; PreSpot:
// the scene spot lights, hooked on 1430); fur_simple lit reads the two vPointLights slots (Point, _StL*); texture rows are
// D3D (v = 0 the top row), so every sample reads (u, 1 - v) while the mesh UVs stay raw; skin deformation is CPU side
// (ArcStageSkin.cs). Water and sea programs: ArcStageWater.shader.
Shader "Hidden/SifasMV/ArcStage"
{
    Properties
    {
        _MainTex ("tColorMap0", 2D) = "white" {}
        _MskTex ("tMaskMap", 2D) = "white" {}
        _NrmTex ("tNormalMap", 2D) = "white" {}
        _EnvArr ("tEnvMap (6 faces)", 2DArray) = "" {}
        _Feat ("vertex colour, env, mask, normal map", Vector) = (0, 0, 0, 0)
        _Wrap ("wrap: colour, mask, normal", Vector) = (1, 0, 0, 0)
        _Lit ("lighting (mad v10 0x10)", Float) = 0
        _Spec ("vSpecularParamFs", Vector) = (0, 0, 0, 20)
        _Emis ("gEmissionColor", Vector) = (0, 0, 0, 1)
        _Test ("gTestParameter", Vector) = (1, 0, 0, 0)
        _EnvC ("gEnvironmentColor", Vector) = (1, 1, 1, 0)
        _Mod ("vModifierColor", Vector) = (1, 1, 1, 1)
        _MatEmis ("vEmissionColor", Vector) = (0, 0, 0, 0)
        _UVOfs ("UV offset xy (material +0x20, ArcStageShow pid 4 / 5), scale zw (MATE +0x30)", Vector) = (0, 0, 1, 1)
        // the other stage programs (arc_stage_export.py "prog", notes/arcade_stage/README.md "Stage programs"): ll3model digits
        // A spec map, C lightmap, E 1 sphere / 2 planar env, F rim, H sdw; ll3monitor, ll3model_nofog, fur_simple
        _Prog ("program: 0 ll3model, 1 ll3monitor, 2 ll3model_nofog, 3 fur_simple, 4 built-in no-pass", Float) = 0
        _SpeTex ("tSpecularMap", 2D) = "white" {}
        _LgtTex ("tLightMap", 2D) = "white" {}
        _SdwTex ("tSssTexture", 2D) = "white" {}
        _EnvTex ("tEnvMap (2D: sphere / planar)", 2D) = "black" {}
        _FurTex ("tFurMap0", 2D) = "white" {}
        _Feat2 ("spec map, lightmap, rim, sdw", Vector) = (0, 0, 0, 0)
        _Wrap2 ("wrap: spec map, lightmap, sdw, env 2D", Vector) = (0, 0, 0, 0)
        _EnvMode ("env 2D mode: 1 sphere, 2 planar", Float) = 0
        _RimC ("gRimLightColor", Vector) = (0, 0, 0, 0)
        _RimP ("gRimLightParameter", Vector) = (0, 1, 0, 0)
        _FurP ("vFurParameter", Vector) = (0, 0, 0, 0)
        _FurVel ("vVsFurVelocity", Vector) = (0, 0, 0, 0)
        _FurFs ("vFsFurParamter", Vector) = (0, 1, 0, 1)
        _FurWrap ("tFurMap0 wrap", Float) = 1
        _AlphaTest ("alpha test on", Float) = 0
        _ARef ("alpha ref byte (GREATER)", Float) = 127
        _SrcBlend ("src blend", Float) = 1
        _DstBlend ("dst blend", Float) = 0
        _BlendOp ("blend op (mad +0x1d row of 0x140724fb0)", Float) = 0
        _SrcBlendA ("src blend alpha", Float) = 1
        _DstBlendA ("dst blend alpha", Float) = 0
        _ZWrite ("depth write", Float) = 1
        _Cull ("cull", Float) = 2
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" }
        Pass
        {
            Name "ARCSTAGE"
            Cull [_Cull]
            ZTest LEqual
            ZWrite [_ZWrite]
            BlendOp [_BlendOp], Add
            Blend [_SrcBlend] [_DstBlend], [_SrcBlendA] [_DstBlendA]
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #include "UnityCG.cginc"
            Texture2D _MainTex, _MskTex, _NrmTex;
            Texture2DArray _EnvArr;
            SamplerState sampler_trilinear_clamp, sampler_trilinear_repeat;
            float4 _Feat, _Wrap, _Spec, _Emis, _Test, _EnvC, _Mod, _MatEmis, _UVOfs;
            float _Lit, _AlphaTest, _ARef;
            // ll3model VS: u = (u + vTexCoordOfs.x) scl.x, v = 1 - (1 - (v + ofs.y)) scl.y (D3D v; sampled at 1 - v below);
            // _UVOfs.zw = vTexCoordScl (MATE +0x30, arcstage.json "uv"; (1, 1) unless set: fur_simple has no UV transform)
            float2 ArcUV(float2 uv) { return float2((uv.x + _UVOfs.x) * _UVOfs.z, 1.0 - (1.0 - (uv.y + _UVOfs.y)) * _UVOfs.w); }
            // per stage (ArcStageModel): group-1 light_data.lgt rig, fog, arcade scale
            float4 _StAmb, _StDir0, _StDir1, _StDir2, _StCol0, _StCol1, _StCol2;
            float4 _StPPos0, _StPPos1, _StPCol0, _StPCol1, _StPAtt0, _StPAtt1;
            float4 _StPPos2, _StPPos3, _StPPos4, _StPCol2, _StPCol3, _StPCol4, _StPAtt2, _StPAtt3, _StPAtt4;
            float4 _StLPos0, _StLPos1, _StLCol0, _StLCol1, _StLAtt0, _StLAtt1, _StLDir0, _StLDir1, _StLCone0, _StLCone1;
            float4 _StFog0, _StFog1, _StFogP;
            float _StScale;
            Texture2D _SpeTex, _LgtTex, _SdwTex, _EnvTex, _FurTex;
            float4 _Feat2, _Wrap2, _RimC, _RimP, _FurP, _FurVel, _FurFs, _StOrg;
            float _Prog, _EnvMode, _FurWrap;
            struct appdata { float4 vertex : POSITION; float3 normal : NORMAL; float4 tangent : TANGENT; float2 uv : TEXCOORD0; float2 uv1 : TEXCOORD1; float4 color : COLOR; float2 uv2 : TEXCOORD2; float3 envn : TEXCOORD3; };
            struct v2f
            {
                float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float3 wp : TEXCOORD1; float3 n : TEXCOORD2;
                float4 t : TEXCOORD3; float4 col : TEXCOORD4; float h : TEXCOORD5; float3 nr : TEXCOORD6; float2 luv : TEXCOORD7;
            };
            v2f vert (appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = ArcUV(v.uv);
                o.luv = ArcUV(v.uv1);   // the lightmap UV: TEXCOORD1 with the same transform (ll3model-x_800 o3.zw; ArcStageModel fills it)
                o.wp = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.n = UnityObjectToWorldNormal(v.normal);   // unit length per vertex (mW n of a rotation), interpolated as is
                o.t = float4(UnityObjectToWorldDir(v.tangent.xyz), v.tangent.w * unity_WorldTransformParams.w);
                // the cube env's normal: mW x normal as the ll3model vertex program passes it (TEXCOORD8 / 9), not unit (st006's
                // floor 0.654: ArcStageModel's TEXCOORD3, arc_stage_export.py version 3); its length kept, the direction to Unity world
                float nl = length(v.envn);
                o.nr = nl > 0.0 ? UnityObjectToWorldDir(v.envn) * nl : 0.0;
                o.col = (_Feat.x > 0.5 || _Prog > 3.5 ? v.color : 1.0) * _Mod;   // the built-in no-pass VS: COLOR x vModifierColor always
                o.h = 0;
                if (_Prog > 2.5 && _Prog < 3.5)
                {
                    // fur_simple-0: h = TEXCOORD2.x (shells baked into the mesh), nW = normalize(mW n + h vVsFurVelocity),
                    // pos = mW p + h vFurParameter.x nW (arcade units: x _StScale; the velocity is the mad value, arcade axes)
                    float h = v.uv2.x;
                    float3 nW = normalize(o.n + h * float3(-_FurVel.x, _FurVel.y, _FurVel.z));
                    o.wp += h * _FurP.x * _StScale * nW;
                    o.pos = mul(UNITY_MATRIX_VP, float4(o.wp, 1.0));
                    o.h = h;
                }
                return o;
            }
            // planar env (ll3model-xxxx2xxx): camera c = mVI row 3 (arcade world), or normalize(c) gEnvironmentColor.w when that
            // is > 0.1; I = normalize(c - P), R = I - 2 (I.n) n with n the world normal, uv = (0.5 - R.x, 1 + R.y), zero outside
            // [0, 1] (D3D v: Unity v = 1 - v); arcade world = (Unity - _StOrg) / _StScale with X mirrored
            float3 Planar(float3 wp, float3 n)
            {
                float3 c = (_WorldSpaceCameraPos - _StOrg.xyz) / _StScale; c.x = -c.x;
                float3 P = (wp - _StOrg.xyz) / _StScale; P.x = -P.x;
                float3 na = normalize(float3(-n.x, n.y, n.z));
                if (_EnvC.w > 0.1) c = normalize(c) * _EnvC.w;
                float3 I = normalize(c - P);
                float3 R = normalize(I - 2.0 * dot(I, na) * na);
                float2 uv = float2(0.5 - R.x, 1.0 + R.y);
                if (uv.x < 0 || uv.x > 1 || uv.y < 0 || uv.y > 1) return 0;
                float3 e = _Wrap2.w > 0.5 ? _EnvTex.Sample(sampler_trilinear_repeat, float2(uv.x, 1.0 - uv.y)).rgb
                                          : _EnvTex.Sample(sampler_trilinear_clamp, float2(uv.x, 1.0 - uv.y)).rgb;
                return e * _EnvC.rgb;
            }
            float4 T(Texture2D t, float2 uv, float wrap)
            {
                uv = float2(uv.x, 1.0 - uv.y);   // D3D v (row 0 = top, the arcade UVs) -> Unity v (LoadImage: row 0 = bottom)
                return wrap > 0.5 ? t.Sample(sampler_trilinear_repeat, uv) : t.Sample(sampler_trilinear_clamp, uv);
            }
            // D3D cube lookup of direction d (major axis, face, sc / tc; the face images' first row is tc = -1)
            float3 Cube(float3 d)
            {
                float3 a = abs(d); float face; float2 st; float ma;
                if (a.x >= a.y && a.x >= a.z) { ma = a.x; face = d.x >= 0 ? 0 : 1; st = d.x >= 0 ? float2(-d.z, -d.y) : float2(d.z, -d.y); }
                else if (a.y >= a.z) { ma = a.y; face = d.y >= 0 ? 2 : 3; st = d.y >= 0 ? float2(d.x, d.z) : float2(d.x, -d.z); }
                else { ma = a.z; face = d.z >= 0 ? 4 : 5; st = d.z >= 0 ? float2(d.x, -d.y) : float2(-d.x, -d.y); }
                float2 uv = (st / max(ma, 1e-6) + 1.0) * 0.5;
                return _EnvArr.Sample(sampler_trilinear_clamp, float3(uv.x, 1.0 - uv.y, face)).rgb;
            }
            void Dir(float4 L4, float4 C4, float3 N, float3 V, float3 sc, inout float3 D, inout float3 S)
            {
                float3 L = normalize(L4.xyz), C = C4.rgb * C4.w;
                float ndl = dot(N, -L);
                float sp = pow(max(dot(N, normalize(V - L)), 0.0001), _Spec.w);
                D += C * max(ndl, 0.0);
                S += sp * sc * C * max(ndl, 0.0);
            }
            // vPointLights slots 0 / 1 (the 0x1x variants: fur_simple lit): the local lights in registration order, the lgt points
            // then the enabled scene spot lights (_StL*: ArcStageModel, ArcStageSpots); spot factor saturate((dot(-L, dir) -
            // cos outer) / (cos inner - cos outer)), 1 when cos outer is not > 0 (a point light uploads zeros)
            void Point(float4 P4, float4 C4, float4 att, float4 dir, float4 cone, float3 wp, float3 N, float3 V, float3 sc, inout float3 D, inout float3 S)
            {
                float3 Lv = P4.xyz - wp;
                float d = length(Lv) / _StScale;
                float3 L = Lv / max(length(Lv), 1e-6);
                float3 C = C4.rgb * C4.w;
                float ndl = dot(N, L);
                float sp = pow(max(dot(N, normalize(L + V)), 0.0001), _Spec.w);
                float k = saturate(att.y * pow(max(d - P4.w, 0.0), att.x) + att.z);
                if (cone.y > 0.0) k *= saturate((dot(-L, dir.xyz) - cone.y) / (cone.x - cone.y));
                D += C * max(ndl, 0.0) * k;
                S += sp * sc * C * ndl * k;
            }
            // light prepass (hooked on 1900, stghook mode 4): the stage's lit ll3model draws run the 0x2xx variants (ll3model-*_g0_210
            // / _218), whose point lights come only from t10 / t11, screen-size R11G11B10 / R16 targets that the exe's point light
            // volume program (vPointLight[5]: view position, colour x w, att = exp, scale, bias) fills from the normal pass's
            // VERTEX normal: per light d += max(N.L, 0) att C, s += (N.H >= 0 and N.L >= 0 ? (N.H)^5 : 0) att C.r (H = normalize(L + V));
            // the material adds d to D and max(pow(clamp(s, 1e-4, 1), power) x spec, 0) to S. The lgt group-1 point light is that
            // light (st111: 646e8c, near 20, far 50, exp 2 = scale -1 / 2100, bias 2500 / 2100, as hooked).
            void PrePoint(float4 P4, float4 C4, float4 att, float3 wp, float3 N, float3 V, inout float3 PD, inout float PS)
            {
                float3 Lv = P4.xyz - wp; float dl = length(Lv);
                float d = dl / _StScale; float3 L = Lv / max(dl, 1e-6);
                float3 C = C4.rgb * C4.w;
                float ndl = dot(N, L), ndh = dot(N, normalize(L + V));
                float k = saturate(att.y * pow(max(d - P4.w, 0.0), att.x) + att.z);
                PD += max(ndl, 0.0) * k * C;
                float s5 = ndh * ndh; s5 *= s5; s5 *= ndh;
                PS += (ndh >= 0.0 && ndl >= 0.0 ? s5 : 0.0) * k * C.r;
            }
            // spot light prepass (PS acaf3eaf, vSpotLight[5]; hooked on 1430 with the scene spot lights' volumes,
            // notes/arcade_stage/README.md "Spot prepass"): the point program's terms x the cone factor f = saturate((dot(-L, dir) -
            // cos outer) / (cos inner - cos outer)), 1 when cos outer is not > 0; att = saturate(scale d^exp + bias), no w offset.
            // One volume per enabled scene spot light (ArcStageSpots: _StSpN entries, Unity world position / direction, colour
            // with the intensity in w)
            float4 _StSpPos[64], _StSpCol[64], _StSpAtt[64], _StSpDir[64], _StSpCone[64];
            float _StSpN;
            void PreSpot(int j, float3 wp, float3 N, float3 V, inout float3 PD, inout float PS)
            {
                float3 Lv = _StSpPos[j].xyz - wp; float dl = length(Lv);
                float d = dl / _StScale; float3 L = Lv / max(dl, 1e-6);
                float4 c = _StSpCone[j], att = _StSpAtt[j];
                float f = c.y > 0.0 ? saturate((dot(-L, _StSpDir[j].xyz) - c.y) / (c.x - c.y)) : 1.0;
                float3 C = _StSpCol[j].rgb * _StSpCol[j].w;
                float ndl = dot(N, L), ndh = dot(N, normalize(L + V));
                float k = saturate(att.y * pow(d, att.x) + att.z) * f;
                PD += max(ndl, 0.0) * k * C;
                float s5 = ndh * ndh; s5 *= s5; s5 *= ndh;
                PS += (ndh >= 0.0 && ndl >= 0.0 ? s5 : 0.0) * k * C.r;
            }
            // the members' shadow (ArcShadow.cginc): the stage receivers (ll3model *_18 / *_118 / *_218) draw with castId 0
            #include "ArcShadow.cginc"
            // REMASTER, not the arcade (user decision 12-08 A: "we have a different shadow system than the arcade"): the members'
            // shadow shows on lit floor tiles too. The arcade adds the emission after the shadow and never shadows it, so where a
            // glowing tile clips the shadowed and the unshadowed colour are the same white and the shadow vanishes (st001 Glow_Floor,
            // notes/arcade_coverage/shadow_tiles/NOTES.md "Lit tiles"). Where the material emits, the shadowed pixel is kept no
            // brighter than the unshadowed colour (clipped to what the screen shows) x the darkening the shadow gives the lit part
            // (r = lit / lit unshadowed): the same relative shadow as on the unlit tile next to it. Pixels without emission, and
            // every pixel out of the shadow, are the arcade's. w ramps in with the emission (full from 0.05), so there is no edge
            // where a tile starts to glow.
            float3 ArcShTile(float3 o, float3 oF, float3 r, float3 em)
            {
                float w = saturate(dot(em, float3(0.299, 0.587, 0.114)) * 20.0);
                return lerp(o, min(o, saturate(oF) * r), w);
            }
            fixed4 frag (v2f i) : SV_Target
            {
                float3 E = _WorldSpaceCameraPos - i.wp;
                float3 V = normalize(E);
                float3 Nv = normalize(i.n);
                float3 lit = 1.0, S = 0;
                float fogOn = _Prog > 1.5 && _Prog < 2.5 ? 0.0 : 1.0;   // ll3model_nofog: no fog lines
                float fd = length(E) / _StScale;
                float ff = saturate((fd - _StFogP.x) / max(_StFogP.y - _StFogP.x, 1e-6)) * _StFogP.z * fogOn;
                if (_Prog > 0.5 && _Prog < 1.5)
                {
                    // ll3monitor: tex x vModifierColor + (10 vEmissionColor + gEmissionColor.rgb x w) gProgramEmissionParam.x
                    // (1: no .mad sets it; the ShaderSymbolUniform ctor 36e800 copies the RDEF default (1, 0, 0, 0)), fog; no
                    // lighting, no SSAO
                    float4 mc = T(_MainTex, i.uv, _Wrap.x) * i.col;
                    if (_AlphaTest > 0.5 && !(floor(saturate(mc.a) * 255.5) > _ARef)) discard;
                    // the members' shadow on a LIT monitor material (mad v10 0x10): the receiving variant ll3monitor_8 / _108
                    // (st101 floor monitor_001_floor, PS ef40d23b, cb 176 with vShadowParam / sShadowCastId) multiplies
                    // tex x vcol by lerp(vShadowParam.x = 0.8, 1, shadow) before the emission; an unlit monitor draws the
                    // variant without t7 (st001 monitor_001, PS f22d314d, cb 144). stghook mode 11, 12-03:
                    // notes/arcade_coverage/shadow_tiles/NOTES.md "st101 / st113"
                    float msh = _Lit > 0.5 ? lerp(0.8, 1.0, ArcShadow(i.wp, 0.0)) : 1.0;
                    float3 mem = 10.0 * _MatEmis.rgb + _Emis.rgb * _Emis.w;
                    float3 mo = mc.rgb * msh + mem;
                    if (msh < 0.9999) mo = ArcShTile(mo, mc.rgb + mem, msh, mem);   // lit LED floor (st101): REMASTER, see ArcShTile
                    return fixed4(lerp(mo, lerp(_StFog0.rgb, _StFog1.rgb, ff), ff), mc.a);
                }
                if (_Prog > 3.5)
                {
                    // no-pass materials (.mad pass count 0): the exe's built-in default programs (hooked on 1900, stghook mode 4:
                    // FragmentShaderImplDX11 +0x118 bytecode in the exe image; VS 95c25e24, PS lit 466ab75b / unlit bb6bd394 by the
                    // mad lit flag). VS: c = COLOR x vModifierColor, e = vEmissionColor, uv (+ vTexCoordOfs, x vTexCoordScl: 0 / 1
                    // as hooked). Unlit: o = saturate(tex x c), o.rgb = (o.rgb + e.rgb) e.w. Lit: one directional light
                    // (vDirLights[0..1]), H = normalize(V - L), s = pow(max(N.H, 1e-4), p) (p + 2) / 2 pi x C x vSpecularParam.rgb
                    // (MATE +0x1c colour, +0x24 power: a1a1a1, 16 on st111 trs, as hooked), S = s (N.-L) + prepass specular;
                    // D = C max(N.-L, 0) + prepass diffuse + vAmbientColor; o = saturate(D c x tex), o.rgb = (o.rgb + e.rgb) e.w + S.
                    // No fog, no SSAO.
                    float4 tx = T(_MainTex, i.uv, _Wrap.x);
                    float4 nc;
                    if (_Lit > 0.5)
                    {
                        float3 L = normalize(_StDir0.xyz), C = _StCol0.rgb * _StCol0.w;
                        float ndl = dot(Nv, -L), p = _Spec.w;
                        float sp = pow(max(dot(Nv, normalize(V - L)), 0.0001), p) * (p + 2.0) * 0.159155;
                        float3 PD = 0; float PS = 0;
                        PrePoint(_StPPos0, _StPCol0, _StPAtt0, i.wp, Nv, V, PD, PS);
                        PrePoint(_StPPos1, _StPCol1, _StPAtt1, i.wp, Nv, V, PD, PS);
                        PrePoint(_StPPos2, _StPCol2, _StPAtt2, i.wp, Nv, V, PD, PS);
                        PrePoint(_StPPos3, _StPCol3, _StPAtt3, i.wp, Nv, V, PD, PS);
                        PrePoint(_StPPos4, _StPCol4, _StPAtt4, i.wp, Nv, V, PD, PS);
                        [loop] for (int j = 0; j < (int)_StSpN; j++) PreSpot(j, i.wp, Nv, V, PD, PS);
                        float3 Sn = sp * C * _Spec.rgb * ndl + pow(max(PS, 1e-4), p) * _Spec.rgb;
                        float3 Dn = C * max(ndl, 0.0) + PD + _StAmb.rgb * _StAmb.w;
                        nc = saturate(float4(Dn * i.col.rgb, i.col.a) * tx);
                        nc.rgb = (nc.rgb + _MatEmis.rgb) * _MatEmis.w + Sn;
                    }
                    else
                    {
                        nc = saturate(tx * i.col);
                        nc.rgb = (nc.rgb + _MatEmis.rgb) * _MatEmis.w;
                    }
                    if (_AlphaTest > 0.5 && !(floor(saturate(nc.a) * 255.5) > _ARef)) discard;
                    return fixed4(nc.rgb, nc.a);
                }
                if (_Prog > 2.5 && _Prog < 3.5)
                {
                    // fur_simple-1xxxx: n = tFurMap0(uv vFsFurParamter.w), discard n.x < lerp(p.x, p.y, h); colour = tex x
                    // vModifierColor; lit (key 0x10): directional + point lights, lit = saturate(D + ambient), out = colour lit + S;
                    // alpha = n.a x colour.a x (1 - h); fog
                    float2 fu = i.uv * _FurFs.w; fu.y = 1.0 - fu.y;   // D3D v -> Unity v
                    float4 fn = _FurWrap > 0.5 ? _FurTex.Sample(sampler_trilinear_repeat, fu) : _FurTex.Sample(sampler_trilinear_clamp, fu);
                    if (fn.x < lerp(_FurFs.x, _FurFs.y, i.h)) discard;
                    float4 fc = T(_MainTex, i.uv, _Wrap.x) * i.col;
                    float3 FD = 0, FS = 0;
                    if (_Lit > 0.5)
                    {
                        Dir(_StDir0, _StCol0, Nv, V, _Spec.rgb, FD, FS);
                        Dir(_StDir1, _StCol1, Nv, V, _Spec.rgb, FD, FS);
                        Dir(_StDir2, _StCol2, Nv, V, _Spec.rgb, FD, FS);
                        Point(_StLPos0, _StLCol0, _StLAtt0, _StLDir0, _StLCone0, i.wp, Nv, V, _Spec.rgb, FD, FS);
                        Point(_StLPos1, _StLCol1, _StLAtt1, _StLDir1, _StLCone1, i.wp, Nv, V, _Spec.rgb, FD, FS);
                    }
                    else FD = 1.0;
                    float3 fo = fc.rgb * saturate(FD + _StAmb.rgb * _StAmb.w) + max(FS, 0.0) * (_Lit > 0.5 ? 1.0 : 0.0);
                    return fixed4(lerp(fo, lerp(_StFog0.rgb, _StFog1.rgb, ff), ff), fn.a * fc.a * (1.0 - i.h));
                }
                float3 sc = _Spec.rgb * (_Feat2.x > 0.5 ? T(_SpeTex, i.uv, _Wrap2.x).rgb : 1.0);   // A: spec map
                float3 lm = _Feat2.y > 0.5 ? T(_LgtTex, i.luv, _Wrap2.y).rgb : 1.0;             // C = 1: lightmap (at TEXCOORD4.zw)
                if (_Lit < 0.5) lit = saturate(lm + _StAmb.rgb * _StAmb.w);   // key 0: D = 1 (x lightmap)
                float shd = 1.0; float3 litF = lit, SF = 0;   // shd < 1: litF / SF the light and specular without the shadow (ArcShTile)
                if (_Lit > 0.5)
                {
                    float3 N = Nv;
                    if (_Feat.w > 0.5)
                    {
                        // normal map (ll3model-01xxxxxx lit): n.xy = (t.x t.a, t.y), n.xy = test.x (1 - 2 n.xy), N = T nx + B ny + N sqrt(1 - |n.xy|^2)
                        float4 nt = T(_NrmTex, i.uv, _Wrap.z);
                        float2 nx = float2(nt.x * nt.w, nt.y) * (-2.0 * _Test.x) + _Test.x;
                        float3 Tw = normalize(i.t.xyz), Bw = normalize(cross(Nv, Tw) * i.t.w);
                        N = normalize(Tw * nx.x + Bw * nx.y + Nv * sqrt(max(1.0 - dot(nx, nx), 0.0)));
                    }
                    float3 D = 0, D0 = 0, S0 = 0;
                    Dir(_StDir0, _StCol0, N, V, sc, D0, S0);   // the 0x2xx variants read vDirLights[0..3]: two directional lights
                    shd = ArcShadow(i.wp, 0.0);                // light 0 only, diffuse and specular (the *_218 receivers)
                    D += D0 * shd; S += S0 * shd;
                    float3 dD = D0 * (1.0 - shd), dS = S0 * (1.0 - shd);
                    Dir(_StDir1, _StCol1, N, V, sc, D, S);
                    float3 PD = 0; float PS = 0;   // the light prepass (vertex normal)
                    PrePoint(_StPPos0, _StPCol0, _StPAtt0, i.wp, Nv, V, PD, PS);
                    PrePoint(_StPPos1, _StPCol1, _StPAtt1, i.wp, Nv, V, PD, PS);
                    PrePoint(_StPPos2, _StPCol2, _StPAtt2, i.wp, Nv, V, PD, PS);
                    PrePoint(_StPPos3, _StPCol3, _StPAtt3, i.wp, Nv, V, PD, PS);
                    PrePoint(_StPPos4, _StPCol4, _StPAtt4, i.wp, Nv, V, PD, PS);
                    [loop] for (int j = 0; j < (int)_StSpN; j++) PreSpot(j, i.wp, Nv, V, PD, PS);
                    D += PD;
                    S += max(pow(clamp(PS, 1e-4, 1.0), _Spec.w) * sc, 0.0);
                    SF = max(S + dS, 0.0) * lm;
                    S = max(S, 0.0) * lm;   // C = 1: specular x lightmap
                    lit = saturate(D * lm + _StAmb.rgb * _StAmb.w);
                    litF = saturate((D + dD) * lm + _StAmb.rgb * _StAmb.w);
                }
                float4 col = T(_MainTex, i.uv, _Wrap.x) * i.col;
                if (_AlphaTest > 0.5 && !(floor(saturate(col.a) * 255.5) > _ARef)) discard;
                float3 o = lit * col.rgb;
                // oF: the same colour without the members' shadow (ArcShTile; equal to o where shd = 1)
                float3 oF = litF * col.rgb;
                if (_Feat2.w > 0.5)
                {
                    // H: sdw (tSssTexture) base x (lit (1 - 2 s) + 2 s)
                    float3 s = T(_SdwTex, i.uv, _Wrap2.z).rgb;
                    o *= lit * (1.0 - 2.0 * s) + 2.0 * s;
                    oF *= litF * (1.0 - 2.0 * s) + 2.0 * s;
                }
                float3 base = o, baseF = oF;
                if (_Feat.y > 0.5)
                {
                    // R = I - 2 (I.n) n (I = P - camera) with the interpolated raw normal (not unit, not renormalized: ll3model
                    // 214bd86c / 1637f89c); a short normal keeps the reflection near level, so the floor shows the cube's horizon (the
                    // streaks under the st006 light boxes). Unity -> arcade x -1, then the D3D lookup (R.x, R.y, -R.z)
                    float3 R = normalize(i.nr * (2.0 * dot(E, i.nr)) - E);
                    float3 ce = Cube(float3(-R.x, R.y, -R.z)) * _EnvC.rgb;
                    o += ce * lit; oF += ce * litF;
                }
                float4 mk = _Feat.z > 0.5 ? T(_MskTex, i.uv, _Wrap.y) : float4(1, 1, 0, 1);
                if (_EnvMode > 0.5 && _EnvMode < 1.5)
                {
                    // E = 1 sphere map in view space: R = V - 2 (V.N) N, uv = R.xy * -0.5 + 0.5 (D3D v down), x env colour x lit
                    // x mask.x (ArcMember.shader, the same program family)
                    float3 Rv = mul((float3x3)UNITY_MATRIX_V, V - 2.0 * dot(V, Nv) * Nv);
                    float2 euv = Rv.xy * -0.5 + 0.5;
                    float3 se = T(_EnvTex, float2(euv.x, 1.0 - euv.y), _Wrap2.w).rgb * _EnvC.rgb;
                    o += se * lit * mk.x; oF += se * litF * mk.x;
                }
                else if (_EnvMode > 1.5) { float3 pe = Planar(i.wp, Nv); o += pe * lit; oF += pe * litF; }   // E = 2 planar
                if (_Feat2.z > 0.5)
                {
                    // F: rim on the vertex normal: a = pow(1 - |V.n|, max(0.01, p.x)), r = lerp(1, base, p.z) a rimColour,
                    // f = ((1 - p.w)(1 - max(V.n, 0))^5 + p.w) p.y saturate(view normal y)
                    float vn = dot(V, i.n);
                    float ra = pow(max(1.0 - abs(vn), 0.0), max(0.01, _RimP.x));
                    float3 rr = lerp(1.0, base, _RimP.z) * ra * _RimC.rgb;
                    float q = 1.0 - max(vn, 0.0);
                    float rk = ((1.0 - _RimP.w) * q * q * q * q * q + _RimP.w) * _RimP.y * saturate(mul((float3x3)UNITY_MATRIX_V, i.n).y);
                    o += rr * rk;
                    oF += lerp(1.0, baseF, _RimP.z) * ra * _RimC.rgb * rk;
                }
                float em = mk.y;
                float3 emT = (10.0 * _MatEmis.rgb + _Emis.rgb * _Emis.w) * em;
                o += emT;
                o += S;
                if (shd < 0.9999) o = ArcShTile(o, oF + emT + SF, litF > 1e-4 ? lit / litF : 1.0, emT);   // REMASTER: lit tiles
                o = lerp(o, lerp(_StFog0.rgb, _StFog1.rgb, ff), ff);
                return fixed4(o, col.a);
            }
            ENDCG
        }
        // depth for the DOF (_CameraDepthTexture), as ArcMember's DEPTH pass
        Pass
        {
            Name "DEPTH"
            Tags { "LightMode"="ShadowCaster" }
            Cull [_Cull]
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #include "UnityCG.cginc"
            Texture2D _MainTex, _FurTex; SamplerState sampler_trilinear_repeat, sampler_trilinear_clamp;
            float4 _Mod, _Wrap, _Feat, _UVOfs, _FurP, _FurVel, _FurFs; float _AlphaTest, _ARef, _Prog, _FurWrap, _StScale;
            float2 ArcUV(float2 uv) { return float2((uv.x + _UVOfs.x) * _UVOfs.z, 1.0 - (1.0 - (uv.y + _UVOfs.y)) * _UVOfs.w); }   // as the colour pass
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float a : TEXCOORD1; float h : TEXCOORD2; };
            // fur_simple (_Prog 3): the arcade's DOF reads the scene depth buffer (DOF_FALLOFF.md: t2, the depth-buffer value), and
            // the fur materials draw with depth write (mad v10 0x4; st007 / st008 opaque, type 0), so their depth is the offset
            // shells that pass the fur-map discard: the same vertex offset and discard as the colour pass
            v2f vert (float4 v : POSITION, float3 n : NORMAL, float2 uv : TEXCOORD0, float4 c : COLOR, float2 uv2 : TEXCOORD2)
            {
                v2f o; o.pos = UnityObjectToClipPos(v); o.uv = ArcUV(uv); o.a = (_Feat.x > 0.5 ? c.a : 1.0) * _Mod.a; o.h = 0;
                if (_Prog > 2.5 && _Prog < 3.5)
                {
                    float h = uv2.x;
                    float3 nW = normalize(UnityObjectToWorldNormal(n) + h * float3(-_FurVel.x, _FurVel.y, _FurVel.z));
                    float3 wp = mul(unity_ObjectToWorld, v).xyz + h * _FurP.x * _StScale * nW;
                    o.pos = mul(UNITY_MATRIX_VP, float4(wp, 1.0)); o.h = h;
                }
                return o;
            }
            fixed4 frag (v2f i) : SV_Target
            {
                if (_Prog > 2.5 && _Prog < 3.5)
                {
                    float2 fu = i.uv * _FurFs.w; fu.y = 1.0 - fu.y;   // D3D v -> Unity v
                    float4 fn = _FurWrap > 0.5 ? _FurTex.Sample(sampler_trilinear_repeat, fu) : _FurTex.Sample(sampler_trilinear_clamp, fu);
                    if (fn.x < lerp(_FurFs.x, _FurFs.y, i.h)) discard;
                    return 0;
                }
                float2 mu = float2(i.uv.x, 1.0 - i.uv.y);   // D3D v -> Unity v
                float a = (_Wrap.x > 0.5 ? _MainTex.Sample(sampler_trilinear_repeat, mu) : _MainTex.Sample(sampler_trilinear_clamp, mu)).a * i.a;
                if (_AlphaTest > 0.5 && !(floor(saturate(a) * 255.5) > _ARef)) discard;
                return 0;
            }
            ENDCG
        }
    }
}
