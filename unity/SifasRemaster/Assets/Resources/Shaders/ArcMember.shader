// The arcade's model shader (ll3.exe "ll3model-ABCDEFGH" pixel programs, shader/sh_custom.pac) for HD arcade outfit meshes,
// used only with the arcShading switch (settings.json "arcShading": true, or -arcshading 1; ArcShade.cs). Port of the
// disassembled programs in notes/arcade_shading/shaders/ (key 0x10 = lighting on, key 0 = lighting off), see
// notes/arcade_shading/README.md. Feature digits of the program name, per material (ArcadeOutfits/<outfit>/arcshade.json):
//   A spec map (t2 rgb x vSpecularParamFs.rgb)   B normal map (t3)   C lightmap (1: t6 at uv0, 2: t6 inside the diffuse with
//   the normal gMeshDir, $Globals[0], one world direction per member: ArcMeshDir in ArcShade.cs)
//   D toon ramp (t8 cell, u = N.-L)   E env sphere map (t5)   F rim   G mask (t4: x env, y emission, z ssao weight)   H sdw (t1)
// Lighting (per pixel, world space here; the arcade works in view space, the dot products are the same): 3 directional lights
// (_ArcDir* = the direction the light travels, _ArcCol* = colour x intensity 1), ambient _ArcAmb (alpha 1). Point lights:
// the two vPointLights slots, unmasked (H1, 12-08: ArcPoint.cginc), on arcade stages only. SSAO (t9) is white, as in the arcade (ll3.exe switches its SSAO filter off and clears t9 to 1: notes/arcade_ssao/README.md), fog never reaches the characters (starts >= 40 m).
// Gamma colour space, like the arcade: the arithmetic is the programs' own.
Shader "Hidden/SifasMV/ArcMember"
{
    Properties
    {
        _MainTex ("tColorMap0", 2D) = "white" {}
        _SdwTex ("tSssTexture", 2D) = "white" {}
        _SpeTex ("tSpecularMap", 2D) = "white" {}
        _LgtTex ("tLightMap", 2D) = "white" {}
        _NrmTex ("tNormalMap", 2D) = "white" {}
        _MskTex ("tMaskMap", 2D) = "white" {}
        _EnvTex ("tEnvMap", 2D) = "black" {}
        _CellTex ("tCellLookAt", 2D) = "white" {}
        _FeatA ("spec map, normal map, lightmap mode, toon", Vector) = (0, 0, 0, 0)
        _FeatB ("env, rim, mask, sdw", Vector) = (0, 0, 0, 0)
        _Lit ("lighting (mad 0x10)", Float) = 1
        _Spec ("vSpecularParamFs", Vector) = (0, 0, 0, 20)
        _Emis ("gEmissionColor", Vector) = (0, 0, 0, 1)
        _RimC ("gRimLightColor", Vector) = (1, 1, 1, 1)
        _RimP ("gRimLightParameter", Vector) = (0, 1, 0, 0)
        _Test ("gTestParameter", Vector) = (1, 0, 0, 0)
        _EnvC ("gEnvironmentColor", Vector) = (1, 1, 1, 0)
        _Mod ("vModifierColor", Vector) = (1, 1, 1, 1)
        _MatEmis ("vEmissionColor", Vector) = (0, 0, 0, 0)
        _MeshDir ("gMeshDir (world, lightmap mode 2)", Vector) = (0, 0, 1, 0)
        _AlphaTest ("alpha test on", Float) = 0
        _Cutoff ("alpha ref (GREATER)", Float) = 0.5
        _SrcBlend ("src blend", Float) = 1
        _DstBlend ("dst blend", Float) = 0
        _ZWrite ("depth write", Float) = 1
        _Cull ("cull", Float) = 2
        _SifAmb ("SIFAS member ambient", Color) = (1, 1, 1, 0)
        _SifTint ("SIFAS member tint", Color) = (1, 1, 1, 1)
        _SifRimC ("SIFAS member rim colour", Color) = (0, 0, 0, 0)
        _SifRimP ("SIFAS member rim intensity, power", Vector) = (0, 1, 0, 0)
        _SifRimDir ("SIFAS member rim direction", Vector) = (0, 0, 0, 0)
        _ArcShId ("sShadowCastId (ArcShadow.cs)", Float) = 0
        _SifSkinMatch ("SIFAS head skin match (rgb gain, w on)", Vector) = (1, 1, 1, 0)
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" }
        Pass
        {
            Name "ARCMEMBER"
            Cull [_Cull]
            ZTest LEqual
            ZWrite [_ZWrite]
            Blend [_SrcBlend] [_DstBlend]
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #include "UnityCG.cginc"
            #include "ArcSifLight.cginc"
            #include "ArcShadow.cginc"
            #include "ArcPoint.cginc"
            float _ArcShId;
            float4 _SifSkinMatch;
            // the arcade's sampler for model textures: address CLAMP (mad texture record 01 01), filter 0x15 = trilinear
            Texture2D _MainTex, _SdwTex, _SpeTex, _LgtTex, _NrmTex, _MskTex, _EnvTex, _CellTex;
            SamplerState sampler_trilinear_clamp;
            float4 _FeatA, _FeatB, _Spec, _Emis, _RimC, _RimP, _Test, _EnvC, _Mod, _MatEmis, _MeshDir;
            float _Lit, _AlphaTest, _Cutoff;
            // per frame (ArcShade): character lights of the song's stage
            float4 _ArcAmb, _ArcDir0, _ArcDir1, _ArcDir2, _ArcCol0, _ArcCol1, _ArcCol2, _ArcProg;
            struct appdata { float4 vertex : POSITION; float3 normal : NORMAL; float4 tangent : TANGENT; float2 uv : TEXCOORD0; };
            struct v2f
            {
                float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float3 wp : TEXCOORD1; float3 n : TEXCOORD2;
                float4 t : TEXCOORD3;
            };
            v2f vert (appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.wp = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.n = UnityObjectToWorldNormal(v.normal);
                o.t = float4(UnityObjectToWorldDir(v.tangent.xyz), v.tangent.w * unity_WorldTransformParams.w);
                return o;
            }
            float4 T(Texture2D t, float2 uv) { return t.Sample(sampler_trilinear_clamp, uv); }
            // one directional light: diffuse and specular (ll3model PS, cb0[23..28])
            void Dir(float3 L, float3 C, float3 N, float3 V, float3 sc, inout float3 D, inout float3 S)
            {
                L = normalize(L);
                float ndl = dot(N, -L);
                float3 H = normalize(V - L);
                float sp = pow(max(dot(N, H), 0.0001), _Spec.w);
                // toon: cell(u = N.-L, v = 0) red, D3D v 0 = the top row = Unity v 1
                float k = _FeatA.w > 0.5 ? max(T(_CellTex, float2(ndl, 1.0)).r, 0.0) : max(ndl, 0.0);
                D += C * k;
                S += sp * sc * C * k;
            }
            // one directional light of the lightmap mode-2 programs (cb0[23..28]): k = max(n.l, 0),
            // D += C k + (C - C k) saturate(n.l + off) Lm (off 0.5 for the first light, 0.3 for the others), S += spec C n.l
            void Mesh2(float3 L, float3 C, float off, float3 N, float3 V, float3 sc, float3 Lm, inout float3 D, inout float3 S)
            {
                L = normalize(L);
                float ndl = dot(N, -L);
                float3 H = normalize(V - L);
                float sp = pow(max(dot(N, H), 0.0001), _Spec.w);
                float k = max(ndl, 0.0);
                D += C * k + (C - C * k) * saturate(ndl + off) * Lm;
                S += sp * sc * C * ndl;
            }
            fixed4 frag (v2f i) : SV_Target
            {
                float3 V = normalize(_WorldSpaceCameraPos - i.wp);
                float3 Nv = normalize(i.n);
                float3 N = Nv;
                if (_Lit > 0.5 && _FeatA.y > 0.5)
                {
                    // normal map: n.xy = (t.x * t.a, t.y), n.xy = test.x * (1 - 2 n.xy), N = T n.x + B n.y + N sqrt(1 - |n.xy|^2)
                    float4 nt = T(_NrmTex, i.uv);
                    float2 nx = float2(nt.x * nt.w, nt.y);
                    nx = nx * (-2.0 * _Test.x) + _Test.x;
                    float3 Tw = normalize(i.t.xyz);
                    float3 Bw = normalize(cross(Nv, Tw) * i.t.w);
                    N = normalize(Tw * nx.x + Bw * nx.y + Nv * sqrt(max(1.0 - dot(nx, nx), 0.0)));
                }
                float3 A = _ArcAmb.rgb * _ArcAmb.w;
                float3 D = 0, S = 0;
                float3 lm = _FeatA.z > 0.5 && _FeatA.z < 1.5 ? T(_LgtTex, i.uv).rgb : 1.0;
                if (_Lit > 0.5)
                {
                    float3 sc = _Spec.rgb * (_FeatA.x > 0.5 ? T(_SpeTex, i.uv).rgb : 1.0);
                    if (_FeatA.z > 1.5)
                    {
                        // lightmap mode 2 (ll3model-xx2xxxxx_10): N = gMeshDir (one direction per member, ArcMeshDir), the
                        // lightmap inside the diffuse, no toon ramp, spec x raw N.-L and not x lightmap
                        float3 Lm = T(_LgtTex, i.uv).rgb, Nm = normalize(_MeshDir.xyz);
                        float3 D0 = 0, S0 = 0;   // the *_18 receivers: light 0 (diffuse and specular) x the member shadow
                        Mesh2(_ArcDir0.xyz, _ArcCol0.rgb, 0.5, Nm, V, sc, Lm, D0, S0);
                        float shd = ArcShadow(i.wp, _ArcShId); D += D0 * shd; S += S0 * shd;
                        Mesh2(_ArcDir1.xyz, _ArcCol1.rgb, 0.3, Nm, V, sc, Lm, D, S);
                        Mesh2(_ArcDir2.xyz, _ArcCol2.rgb, 0.3, Nm, V, sc, Lm, D, S);
                        ArcPoints(i.wp, Nm, V, _Spec, sc, D, S);   // vPointLights on gMeshDir, after the lightmap terms (ArcPoint.cginc)
                    }
                    else
                    {
                        float3 D0 = 0, S0 = 0;   // the *_18 receivers: light 0 (diffuse and specular) x the member shadow
                        Dir(_ArcDir0.xyz, _ArcCol0.rgb, N, V, sc, D0, S0);
                        float shd = ArcShadow(i.wp, _ArcShId); D += D0 * shd; S += S0 * shd;
                        Dir(_ArcDir1.xyz, _ArcCol1.rgb, N, V, sc, D, S);
                        Dir(_ArcDir2.xyz, _ArcCol2.rgb, N, V, sc, D, S);
                        ArcPoints(i.wp, N, V, _Spec, sc, D, S);   // vPointLights: plain N.L, also on toon programs (ArcPoint.cginc)
                    }
                    S = max(S, 0.0);
                }
                else D = 1.0;   // key 0 programs: no light loop, no specular
                float3 lit = (saturate(D * lm + A) - A) * _ArcProg.y + A;
                float4 msk = _FeatB.z > 0.5 ? T(_MskTex, i.uv) : float4(1, 1, 0, 1);
                // SSAO t9 white (the arcade's SSAO is off, notes/arcade_ssao): (1 - ao) * (1 - mask.z) + ao = 1
                float3 env = 0;
                if (_FeatB.x > 0.5)
                {
                    // sphere map in view space: R = V - 2 (V.N) N, uv = R.xy * -0.5 + 0.5 (D3D v down: Unity v = 1 - v)
                    float3 Rv = mul((float3x3)UNITY_MATRIX_V, V - 2.0 * dot(V, N) * N);
                    float2 euv = Rv.xy * -0.5 + 0.5;
                    env = T(_EnvTex, float2(euv.x, 1.0 - euv.y)).rgb * _EnvC.rgb * lit * msk.x;
                }
                float4 col = T(_MainTex, i.uv) * _Mod;
                if (_AlphaTest > 0.5 && !(col.a > _Cutoff)) discard;
                float3 base;
                if (_SifSkinMatch.w > 0.5)
                {
                    // SIFAS head on arcade body (user report 12-21): match the arcade body skin's tone and lighting to the unlit
                    // SIFAS face so there is no warm/yellow seam at the neck, while keeping subtle achromatic 3D shading + ArcShadow
                    // and the shared SifLight() stage ambient/tint/rim below.
                    float luma = dot(lit, float3(0.299, 0.587, 0.114));
                    float refL = max(dot(saturate(_ArcAmb.rgb + _ArcCol0.rgb * 0.8 + _ArcCol1.rgb * 0.4), float3(0.299, 0.587, 0.114)), 0.5);
                    float soft = lerp(0.85, 1.0, saturate(luma / refL));
                    base = soft * (col.rgb * _SifSkinMatch.rgb);
                    S = 0;
                    env = 0;
                }
                else
                {
                    base = lit * col.rgb;
                    if (_FeatB.w > 0.5)
                    {
                        float3 s = T(_SdwTex, i.uv).rgb;
                        base *= lit * (1.0 - 2.0 * s) + 2.0 * s;
                    }
                }
                float3 o = base + env;
                if (_FeatB.y > 0.5)
                {
                    // rim on the vertex normal: a = pow(1 - |V.n|, max(0.01, p.x)), r = lerp(1, base, p.z) a rimColour,
                    // f = ((1 - p.w)(1 - max(V.n, 0))^5 + p.w) p.y saturate(view normal y)
                    float vn = dot(V, i.n);
                    float a = pow(max(1.0 - abs(vn), 1e-5), max(0.01, _RimP.x));
                    float3 r = lerp(1.0, base, _RimP.z) * a * _RimC.rgb;
                    float q = 1.0 - max(vn, 0.0);
                    float f = ((1.0 - _RimP.w) * q * q * q * q * q + _RimP.w) * _RimP.y * saturate(mul((float3x3)UNITY_MATRIX_V, i.n).y);
                    o += r * f;
                }
                // emission is not lit in the arcade program (added after lit x tex), so it goes on after the SIFAS member light,
                // which stands in for the lighting: dimming it with the MV's dark member tint left the d106 dress event's lit trims
                // a dull gold on night shots (11008 at 112 s, night A item 2)
                float3 em = (10.0 * _MatEmis.rgb + _Emis.rgb * _Emis.w) * _ArcProg.x * (_FeatB.z > 0.5 ? msk.y : 1.0);
                o += S * lm;
                o = SifLight(o, i.wp, i.n, true);   // the SIFAS member light (ArcSifLight.cginc)
                o += em;
                return fixed4(o, col.a);
            }
            ENDCG
        }
        // the arcade's output range on a stage without the arcade post chain (ArcSifLight.cginc ArcClampFrag): right after the
        // colour pass, min(frame, 1) on the pixels this mesh covers (the same pixels: depth LESS_EQUAL, alpha test, blend alpha > 0)
        Pass
        {
            Name "ARCCLAMP"
            Cull [_Cull]
            ZTest LEqual
            ZWrite Off
            BlendOp Min
            Blend One One
            ColorMask RGB
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #include "UnityCG.cginc"
            #include "ArcSifLight.cginc"
            Texture2D _MainTex; SamplerState sampler_trilinear_clamp;
            float4 _Mod; float _AlphaTest, _Cutoff, _SrcBlend;
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
            v2f vert (float4 v : POSITION, float2 uv : TEXCOORD0) { v2f o; o.pos = ArcClampSkip(UnityObjectToClipPos(v)); o.uv = uv; return o; }
            fixed4 frag (v2f i) : SV_Target
            {
                float a = (_MainTex.Sample(sampler_trilinear_clamp, i.uv) * _Mod).a;
                if (_AlphaTest > 0.5 && !(a > _Cutoff)) discard;
                return ArcClampFrag(_SrcBlend, a, 1.0);
            }
            ENDCG
        }
        // depth for the DOF (_CameraDepthTexture; queue <= 2500 only), like the SIFAS member's DEPTH pass; alpha-tested
        // materials discard the same pixels as the colour pass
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
            Texture2D _MainTex; SamplerState sampler_trilinear_clamp;
            float4 _Mod; float _AlphaTest, _Cutoff;
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
            v2f vert (float4 v : POSITION, float2 uv : TEXCOORD0) { v2f o; o.pos = UnityObjectToClipPos(v); o.uv = uv; return o; }
            fixed4 frag (v2f i) : SV_Target
            {
                if (_AlphaTest > 0.5 && !(_MainTex.Sample(sampler_trilinear_clamp, i.uv).a * _Mod.a > _Cutoff)) discard;
                return 0;
            }
            ENDCG
        }
    }
}
