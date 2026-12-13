// The arcade's water and sea programs for STAGE meshes (switch -arcstage, ArcStageModel.cs; arc_stage_export.py "prog" water /
// sea). Port of shader/sh_custom.pac "water" + "water-XY" and "sea" + "sea-1000" / "sea-1011" (dumps: notes/arcade_stage/work/
// shaders, notes/arcade_stage/README.md "Stage programs"). The arcade runs them in view space; here in Unity world space (dot
// products and the view normal's y are the same; the arcade world is Unity's with X mirrored, divided by _StScale).
// water (every key; lights and ambient only for lit materials, _Lit): normal map at uv + vTimeCount.x gNormalScroll.xy, n.xy = (t.x t.a, t.y), n.xy = test.x (1 - 2 n.xy),
//   N = T nx + B ny + N sqrt(1 - |n.xy|^2); 3 directional + 2 point lights (diffuse max(N.-L, 0), specular pow(max(N.H, 1e-4),
//   spec.w) spec.rgb (x tSpecularMap, X = 1) x colour x N.-L); lit = saturate(D + ambient); base = tex x vModifierColor x
//   gBaseColor; env = cube(reflect(-V, N)) x gEnvironmentColor x lit (x mask.z, Y = 1, mask at uv + vTimeCount.x gMaskScroll);
//   rim term r = lerp(1, lit base, rimP.z) rimColour pow(max(1 - |V.N|, 0), max(rimP.x, 0.01)); fresnel f = (1 - rimP.w)
//   (1 - max(V.N, 0))^5 + rimP.w; out = lit base + r f rimP.y saturate(view N.y) + env f + (10 vEmission + gEmission.rgb w)
//   (x mask.x) + S; fog; alpha = base.a + (0.9 view n.y)^5 (the interpolated vertex normal).
//   Point lights: the two vPointLights slots (_StL*: the lgt points, then the enabled scene spot lights, ArcStageSpots); the
//   program's spot cone (cb0[32..33] / [37..38]) is 1 when cone.y <= 0 (the lgt type-2 records carry no cone).
// sea-1000 (lit): two normal maps, uv_k = (uv + vTimeCount.x gNormalScrollK) x gNormalUvAdjustK.xy + gNormalUvAdjustK.wz;
//   n1 = test.x (1 - 2 (t.x t.a, t.y)), N1 = T n1x + B n1y + N sqrt(1 - |n1|^2); n2 = test.y (1 - 2 (t.x t.a, t.y)) (the
//   second map read the same way), N = normalize(N1 sqrt(1 - |n2|^2) + T n2x + B n2y); 2 directional lights (the
//   first two slots) + the light prepass (t10 diffuse, t11 specular: PrePoint, the lgt point lights; PreSpot, the scene
//   spot lights); lit =
//   saturate(D + ambient); out = lit base + S + gEmission.rgb w; fog. sea-1011: + box-projected cube env (vCubePos / vCubeSize,
//   x gEnvironmentColor x lit) and the rim / fresnel as water (env x f is not applied: the sea adds lit env, rim x f).
// vTimeCount.x: seconds (FUN_1402dfe90 adds the frame timer's +0x40 = 1/60 s each frame, hooked on 1900; wrap 100000); its
//   origin is the process start (2def40 binds the same +0x404 field; hooked on 1430: no reset at stage load), so the arcade's
//   phase at a song start depends on how long the exe ran before; here the stage's own clock (_StTime, seconds since load).
Shader "Hidden/SifasMV/ArcStageWater"
{
    Properties
    {
        _MainTex ("tColorMap0", 2D) = "white" {}
        _NrmTex ("tNormalMap", 2D) = "bump" {}
        _Nrm2Tex ("tNormalMap2", 2D) = "bump" {}
        _SpeTex ("tSpecularMap", 2D) = "white" {}
        _MskTex ("tMaskMap", 2D) = "white" {}
        _EnvArr ("tEnvMap (6 faces)", 2DArray) = "" {}
        _Mode ("0 water, 1 sea-1000, 2 sea-1011", Float) = 0
        _WFeat ("spec map, mask, env", Vector) = (0, 0, 0, 0)
        _Lit ("lighting (mad v10 0x10)", Float) = 1
        _Spec ("vSpecularParamFs", Vector) = (0, 0, 0, 20)
        _Emis ("gEmissionColor", Vector) = (0, 0, 0, 1)
        _Test ("gTestParameter", Vector) = (1, 1, 0, 0)
        _EnvC ("gEnvironmentColor", Vector) = (1, 1, 1, 0)
        _Mod ("vModifierColor", Vector) = (1, 1, 1, 1)
        _MatEmis ("vEmissionColor", Vector) = (0, 0, 0, 0)
        _Base ("gBaseColor", Vector) = (1, 1, 1, 1)
        _RimC ("gRimLightColor", Vector) = (0, 0, 0, 0)
        _RimP ("gRimLightParameter", Vector) = (0, 1, 0, 0)
        _NScr ("gNormalScroll", Vector) = (0, 0, 0, 0)
        _NScr2 ("gNormalScroll2", Vector) = (0, 0, 0, 0)
        _MScr ("gMaskScroll", Vector) = (0, 0, 0, 0)
        _NAdj ("gNormalUvAdjust", Vector) = (1, 1, 0, 0)
        _NAdj2 ("gNormalUvAdjust2", Vector) = (1, 1, 0, 0)
        _CubeP ("vCubePos", Vector) = (0, 0, 0, 0)
        _CubeS ("vCubeSize", Vector) = (0, 0, 0, 0)
        _UVOfs ("UV offset", Vector) = (0, 0, 0, 0)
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
        Tags { "RenderType"="Transparent" "Queue"="Transparent" }
        Pass
        {
            Name "ARCSTAGEWATER"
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
            Texture2D _MainTex, _NrmTex, _Nrm2Tex, _SpeTex, _MskTex;
            Texture2DArray _EnvArr;
            SamplerState sampler_trilinear_clamp, sampler_trilinear_repeat;
            float4 _WFeat, _Spec, _Emis, _Test, _EnvC, _Mod, _MatEmis, _Base, _RimC, _RimP, _NScr, _NScr2, _MScr, _NAdj, _NAdj2, _CubeP, _CubeS, _UVOfs;
            float _Mode, _Lit;
            float4 _StAmb, _StDir0, _StDir1, _StDir2, _StCol0, _StCol1, _StCol2;
            float4 _StPPos0, _StPPos1, _StPCol0, _StPCol1, _StPAtt0, _StPAtt1;
            float4 _StPPos2, _StPPos3, _StPPos4, _StPCol2, _StPCol3, _StPCol4, _StPAtt2, _StPAtt3, _StPAtt4;
            float4 _StLPos0, _StLPos1, _StLCol0, _StLCol1, _StLAtt0, _StLAtt1, _StLDir0, _StLDir1, _StLCone0, _StLCone1;
            float4 _StFog0, _StFog1, _StFogP, _StOrg;
            float _StScale, _StTime;
            struct appdata { float4 vertex : POSITION; float3 normal : NORMAL; float4 tangent : TANGENT; float2 uv : TEXCOORD0; };
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float3 wp : TEXCOORD1; float3 n : TEXCOORD2; float4 t : TEXCOORD3; };
            v2f vert (appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv + _UVOfs.xy;   // + vTexCoordOfs (VS)
                o.wp = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.n = UnityObjectToWorldNormal(v.normal);
                o.t = float4(UnityObjectToWorldDir(v.tangent.xyz), v.tangent.w * unity_WorldTransformParams.w);
                return o;
            }
            // D3D v (row 0 = top, the arcade UVs and their scroll / adjust math) -> Unity v (LoadImage: row 0 = bottom)
            float4 Wr(Texture2D t, float2 uv) { return t.Sample(sampler_trilinear_repeat, float2(uv.x, 1.0 - uv.y)); }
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
                float ndl = max(dot(N, -L), 0.0);
                D += C * ndl;
                S += pow(max(dot(N, normalize(V - L)), 0.0001), _Spec.w) * sc * C * ndl;
            }
            // vPointLights slots 0 / 1 (_StL*: the lgt points, then the enabled scene spot lights, as ArcStage.shader Point)
            void Point(float4 P4, float4 C4, float4 att, float4 dir, float4 cone, float3 wp, float3 N, float3 V, float3 sc, inout float3 D, inout float3 S)
            {
                float3 Lv = P4.xyz - wp; float d = length(Lv) / _StScale; float3 L = Lv / max(length(Lv), 1e-6);
                float3 C = C4.rgb * C4.w; float ndl = dot(N, L);
                float k = saturate(att.y * pow(max(d - P4.w, 0.0), att.x) + att.z);
                if (cone.y > 0.0) k *= saturate((dot(-L, dir.xyz) - cone.y) / (cone.x - cone.y));
                D += C * max(ndl, 0.0) * k;
                S += pow(max(dot(N, normalize(L + V)), 0.0001), _Spec.w) * sc * C * ndl * k;
            }
            // the light prepass lights (as ArcStage.shader PrePoint, hooked on 1900): d += max(N.L, 0) att C, s += (N.H, N.L >= 0 ?
            // (N.H)^5 : 0) att C.r, with the normal pass's vertex normal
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
            float3 Bump(float4 nt, float tx, float3 N, float3 Tw, float3 Bw, out float2 nx)
            {
                nx = float2(nt.x * nt.w, nt.y) * (-2.0 * tx) + tx;
                return Tw * nx.x + Bw * nx.y + N * sqrt(max(1.0 - dot(nx, nx), 0.0));
            }
            fixed4 frag (v2f i) : SV_Target
            {
                float3 E = _WorldSpaceCameraPos - i.wp;
                float3 V = normalize(E);
                float3 Nv = normalize(i.n);
                float3 Tw = normalize(i.t.xyz), Bw = normalize(cross(Nv, Tw) * i.t.w);
                float3 N; float2 n1;
                float4 base = Wr(_MainTex, i.uv) * _Mod * _Base;
                float3 sc = _Spec.rgb, D = 0, S = 0, A = _StAmb.rgb * _StAmb.w;
                float3 o;
                float4 mk = 1;
                if (_Mode < 0.5)
                {
                    N = normalize(Bump(Wr(_NrmTex, i.uv + _StTime * _NScr.xy), _Test.x, Nv, Tw, Bw, n1));
                    if (_WFeat.x > 0.5) sc *= Wr(_SpeTex, i.uv).rgb;
                    if (_WFeat.y > 0.5) mk = Wr(_MskTex, i.uv + _StTime * _MScr.xy);
                    // an unlit material (.mad v10 bit 0x10 clear: st006 water01-03) gets vAmbientColor (0, 0, 0, 1) and zero light
                    // colours in vDirLights / vPointLights (hooked: stghook mode 11, st006 55 s; the stage's lit draws in the same
                    // frame carry the stage ambient), so lit = 0 and only the emission, rim and alpha terms remain
                    if (_Lit > 0.5)
                    {
                        Dir(_StDir0, _StCol0, N, V, sc, D, S); Dir(_StDir1, _StCol1, N, V, sc, D, S); Dir(_StDir2, _StCol2, N, V, sc, D, S);
                        Point(_StLPos0, _StLCol0, _StLAtt0, _StLDir0, _StLCone0, i.wp, N, V, sc, D, S);
                        Point(_StLPos1, _StLCol1, _StLAtt1, _StLDir1, _StLCone1, i.wp, N, V, sc, D, S);
                    }
                    else A = 0;
                    float3 lit = saturate(D + A);
                    float3 R = normalize(N * (2.0 * dot(V, N)) - V);
                    float3 env = Cube(float3(-R.x, R.y, -R.z)) * _EnvC.rgb * lit * (_WFeat.y > 0.5 ? mk.z : 1.0);
                    float vn = dot(V, N);
                    float rp = pow(max(1.0 - abs(vn), 0.0), max(_RimP.x, 0.01));
                    float3 rr = (_RimP.z * (lit * base.rgb - 1.0) + 1.0) * rp * _RimC.rgb;
                    float q = 1.0 - max(vn, 0.0);
                    float f = (1.0 - _RimP.w) * q * q * q * q * q + _RimP.w;
                    o = lit * base.rgb + rr * (f * _RimP.y * saturate(mul((float3x3)UNITY_MATRIX_V, N).y)) + env * f;
                    o += (10.0 * _MatEmis.rgb + _Emis.rgb * _Emis.w) * (_WFeat.y > 0.5 ? mk.x : 1.0);
                    o += S;
                    float vy = 0.9 * mul((float3x3)UNITY_MATRIX_V, i.n).y;
                    base.a += vy * vy * vy * vy * vy;
                }
                else
                {
                    float2 u1 = (i.uv + _StTime * _NScr.xy) * _NAdj.xy + _NAdj.wz;
                    float2 u2 = (i.uv + _StTime * _NScr2.xy) * _NAdj2.xy + _NAdj2.wz;
                    float3 N1 = normalize(Bump(Wr(_NrmTex, u1), _Test.x, Nv, Tw, Bw, n1));
                    float4 t2 = Wr(_Nrm2Tex, u2);
                    float2 n2 = float2(t2.x * t2.w, t2.y) * (-2.0 * _Test.y) + _Test.y;
                    N = normalize(N1 * sqrt(max(1.0 - dot(n2, n2), 0.0)) + Tw * n2.x + Bw * n2.y);
                    // the first two directional slots (cb0[32..35]); prepass: D += t10, S += spec pow(max(t11, 1e-4), power)
                    Dir(_StDir0, _StCol0, N, V, sc, D, S); Dir(_StDir1, _StCol1, N, V, sc, D, S);
                    float3 PD = 0; float PS = 0;
                    PrePoint(_StPPos0, _StPCol0, _StPAtt0, i.wp, Nv, V, PD, PS); PrePoint(_StPPos1, _StPCol1, _StPAtt1, i.wp, Nv, V, PD, PS);
                    PrePoint(_StPPos2, _StPCol2, _StPAtt2, i.wp, Nv, V, PD, PS); PrePoint(_StPPos3, _StPCol3, _StPAtt3, i.wp, Nv, V, PD, PS);
                    PrePoint(_StPPos4, _StPCol4, _StPAtt4, i.wp, Nv, V, PD, PS);
                    [loop] for (int j = 0; j < (int)_StSpN; j++) PreSpot(j, i.wp, Nv, V, PD, PS);
                    D += PD; S += _Spec.rgb * pow(max(PS, 1e-4), _Spec.w);
                    float3 lit = saturate(D + A);
                    o = lit * base.rgb + S + _Emis.rgb * _Emis.w;
                    if (_Mode > 1.5)
                    {
                        // box projection: R in arcade world, P = arcade position; t = min over axes of the distance to the box
                        // (vCubePos +- vCubeSize / 2 along R), lookup direction P + R t - vCubePos
                        float3 R = normalize(N * (2.0 * dot(V, N)) - V); R.x = -R.x;
                        float3 P = (i.wp - _StOrg.xyz) / _StScale; P.x = -P.x;
                        float3 h = (_CubeS.xyz - _CubeP.xyz) * 0.5;
                        float3 tp = (h - P) / R, tn = (-h - P) / R;
                        float3 tt = R > 0 ? tp : tn;
                        float tm = min(min(tt.x, tt.y), tt.z);
                        float3 dir = P + R * tm - _CubeP.xyz;
                        float3 env = Cube(float3(dir.x, dir.y, -dir.z)) * _EnvC.rgb;
                        float vn = dot(V, N);
                        float rp = pow(max(1.0 - abs(vn), 0.0), max(_RimP.x, 0.01));
                        float3 rr = (_RimP.z * (lit * base.rgb - 1.0) + 1.0) * rp * _RimC.rgb;
                        float q = 1.0 - max(vn, 0.0);
                        float f = ((1.0 - _RimP.w) * q * q * q * q * q + _RimP.w) * _RimP.y * saturate(mul((float3x3)UNITY_MATRIX_V, N).y);
                        o += rr * f + lit * env;
                    }
                }
                float fd = length(E) / _StScale;
                float ff = saturate((fd - _StFogP.x) / max(_StFogP.y - _StFogP.x, 1e-6)) * _StFogP.z;
                o = lerp(o, lerp(_StFog0.rgb, _StFog1.rgb, ff), ff);
                return fixed4(o, base.a);
            }
            ENDCG
        }
    }
}
