// The arcade's fur shader (ll3.exe "fur_simple" programs, shader/sh_custom.pac) for HD arcade outfit meshes whose material
// has no ll3model pass, used only with the arcShading switch (ArcShade.cs). Port of notes/arcade_shading/shaders/
// fur_simple-0_0.asm (vertex) and fur_simple-1xxxx_10.asm (pixel, key 0x10 = lighting on; every fur material has mad v10 0x10).
// The shells are baked into the mesh: 11 copies of the surface with TEXCOORD2.x = h = 0, 0.1, .. 1 (tools/fur_probe.py), one
// draw, no instancing. Pixel program digits (arcshade.json "fur"): 10000 plain, 10001 + sdw (t3), 10101 + sdw + toon ramp (t8).
// Vertex, arcade world space (FUN_1400d2950 fills vVsFurVelocity, ArcFurVel in ArcShade.cs):
//   nW = normalize(mW n + h vVsFurVelocity.xyz), pos = mW p + h vFurParameter.x nW
// The arcade's world unit is the model unit; here the object-to-world scale s (arcade unit -> Unity, ArcHd root scale) is
// taken out of the normal and put on the offset. Pixel: n = tFurMap0(uv * vFsFurParamter.w), discard n.x < lerp(p.x, p.y, h);
// colour = tColorMap0 x vModifierColor, alpha = n.a x colour.a x (1 - h); 3 directional lights k = max(N.-L, 0) (toon: the
// cell texture's red at u = N.-L, v = 0), D += C k, S += pow(max(N.H, 1e-4), spec.w) spec.rgb C k; lit = saturate(D + ambient)
// (no gProgramParam term); sdw: x ((1 - lit)(2 s - 1) + 1); out = colour x lit (x sdw) + S. N is the view normal without the
// velocity. Point lights (the two vPointLights slots, ArcPoint.cginc) and fog (never reaches the characters) as in ArcMember.
// Gamma colour space, like the arcade.
Shader "Hidden/SifasMV/ArcFur"
{
    Properties
    {
        _MainTex ("tColorMap0", 2D) = "white" {}
        _ArcShId ("sShadowCastId (ArcShadow.cs)", Float) = 0
        _FurTex ("tFurMap0", 2D) = "white" {}
        _SdwTex ("tSssTexture", 2D) = "white" {}
        _CellTex ("tCellLookAt", 2D) = "white" {}
        _FurFeat ("sdw, toon", Vector) = (0, 0, 0, 0)
        _FurP ("vFurParameter", Vector) = (0.012, 10, 0, 0)
        _FurVel ("vVsFurVelocity (world)", Vector) = (0, 0, 0, 0)
        _FurFs ("vFsFurParamter", Vector) = (0, 1, 0, 8)
        _Spec ("vSpecularParamFs", Vector) = (0, 0, 0, 20)
        _Mod ("vModifierColor", Vector) = (1, 1, 1, 1)
        _Lit ("lighting (mad 0x10)", Float) = 1
        _SrcBlend ("src blend", Float) = 5
        _DstBlend ("dst blend", Float) = 10
        _ZWrite ("depth write", Float) = 1
        _Cull ("cull", Float) = 2
        _SifAmb ("SIFAS member ambient", Color) = (1, 1, 1, 0)
        _SifTint ("SIFAS member tint", Color) = (1, 1, 1, 1)
        _SifRimC ("SIFAS member rim colour", Color) = (0, 0, 0, 0)
        _SifRimP ("SIFAS member rim intensity, power", Vector) = (0, 1, 0, 0)
        _SifRimDir ("SIFAS member rim direction", Vector) = (0, 0, 0, 0)
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" }
        Pass
        {
            Name "ARCFUR"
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
            // sampler from the mad texture record (traced, README "Texture address modes"): bytes 0x1c / 0x1d = AddressU / V
            // through table 0x724f88 (0 WRAP, 1 CLAMP); bytes 0x1a / 0x1b = 05 01 -> filter 0x15 trilinear. Model textures
            // 01 01 = CLAMP, tFurMap0 00 00 = WRAP
            Texture2D _MainTex, _FurTex, _SdwTex, _CellTex;
            SamplerState sampler_trilinear_clamp, sampler_trilinear_repeat;
            float4 _FurFeat, _FurP, _FurVel, _FurFs, _Spec, _Mod;
            float _Lit;
            float4 _ArcAmb, _ArcDir0, _ArcDir1, _ArcDir2, _ArcCol0, _ArcCol1, _ArcCol2;
            struct appdata { float4 vertex : POSITION; float3 normal : NORMAL; float2 uv : TEXCOORD0; float2 h : TEXCOORD2; };
            struct v2f { float4 pos : SV_POSITION; float3 uvh : TEXCOORD0; float3 wp : TEXCOORD1; float3 n : TEXCOORD2; };
            v2f vert (appdata v)
            {
                v2f o;
                float h = v.h.x;
                float3 sx = unity_ObjectToWorld._m00_m10_m20;
                float s = length(sx);
                float3 nW = normalize(mul((float3x3)unity_ObjectToWorld, v.normal) / s + h * _FurVel.xyz);
                float3 wp = mul(unity_ObjectToWorld, v.vertex).xyz + h * _FurP.x * s * nW;
                o.pos = UnityWorldToClipPos(wp);
                o.wp = wp;
                o.uvh = float3(v.uv, h);
                o.n = UnityObjectToWorldNormal(v.normal);
                return o;
            }
            void Dir(float3 L, float3 C, float3 N, float3 V, inout float3 D, inout float3 S)
            {
                L = normalize(L);
                float ndl = dot(N, -L);
                float3 H = normalize(V - L);
                float sp = pow(max(dot(N, H), 0.0001), _Spec.w);
                // toon: cell(u = N.-L, v = 0) red, D3D v 0 = the top row = Unity v 1
                float k = _FurFeat.y > 0.5 ? max(_CellTex.Sample(sampler_trilinear_clamp, float2(ndl, 1.0)).r, 0.0) : max(ndl, 0.0);
                D += C * k;
                S += sp * _Spec.rgb * C * k;
            }
            fixed4 frag (v2f i) : SV_Target
            {
                float h = i.uvh.z;
                float2 uv = i.uvh.xy;
                // the fur noise at the D3D uv (hd_export flips v: 1 - v), times vFsFurParamter.w
                float2 duv = float2(uv.x, 1.0 - uv.y) * _FurFs.w;
                float4 nz = _FurTex.Sample(sampler_trilinear_repeat, float2(duv.x, 1.0 - duv.y));
                if (nz.x < lerp(_FurFs.x, _FurFs.y, h)) discard;
                float4 col = _MainTex.Sample(sampler_trilinear_clamp, uv) * _Mod;
                float a = nz.w * col.a * (1.0 - h);
                float3 lit = 1.0, S = 0;
                if (_Lit > 0.5)
                {
                    float3 N = normalize(i.n);
                    float3 V = normalize(_WorldSpaceCameraPos - i.wp);
                    float3 D = 0, D0 = 0, S0 = 0;   // fur_simple-10001_18: light 0 (diffuse and specular) x the member shadow
                    Dir(_ArcDir0.xyz, _ArcCol0.rgb, N, V, D0, S0);
                    float shd = ArcShadow(i.wp, _ArcShId); D += D0 * shd; S += S0 * shd;
                    Dir(_ArcDir1.xyz, _ArcCol1.rgb, N, V, D, S);
                    Dir(_ArcDir2.xyz, _ArcCol2.rgb, N, V, D, S);
                    ArcPoints(i.wp, N, V, _Spec, _Spec.rgb, D, S);   // vPointLights cb0[8..17] (ArcPoint.cginc)
                    lit = saturate(D + _ArcAmb.rgb);
                }
                float3 o = col.rgb * lit;
                if (_FurFeat.x > 0.5)
                {
                    float3 s = _SdwTex.Sample(sampler_trilinear_clamp, uv).rgb;
                    o *= (1.0 - lit) * (2.0 * s - 1.0) + 1.0;
                }
                return fixed4(SifLight(o + S, i.wp, i.n, true), a);   // the SIFAS member light (ArcSifLight.cginc)
            }
            ENDCG
        }
        // the arcade's output range without the arcade post chain (ArcSifLight.cginc ArcClampFrag): min(frame, 1) on the pixels
        // the shell fragment above covered (same vertex program, noise discard and alpha)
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
            Texture2D _MainTex, _FurTex;
            SamplerState sampler_trilinear_clamp, sampler_trilinear_repeat;
            float4 _FurP, _FurVel, _FurFs, _Mod;
            float _SrcBlend;
            struct appdata { float4 vertex : POSITION; float3 normal : NORMAL; float2 uv : TEXCOORD0; float2 h : TEXCOORD2; };
            struct v2f { float4 pos : SV_POSITION; float3 uvh : TEXCOORD0; };
            v2f vert (appdata v)
            {
                v2f o;
                float h = v.h.x;
                float3 sx = unity_ObjectToWorld._m00_m10_m20;
                float s = length(sx);
                float3 nW = normalize(mul((float3x3)unity_ObjectToWorld, v.normal) / s + h * _FurVel.xyz);
                float3 wp = mul(unity_ObjectToWorld, v.vertex).xyz + h * _FurP.x * s * nW;
                o.pos = ArcClampSkip(UnityWorldToClipPos(wp));   // ARCCLAMP: nothing drawn under the arcade post chain
                o.uvh = float3(v.uv, h);
                return o;
            }
            fixed4 frag (v2f i) : SV_Target
            {
                float h = i.uvh.z;
                float2 uv = i.uvh.xy;
                float2 duv = float2(uv.x, 1.0 - uv.y) * _FurFs.w;
                float4 nz = _FurTex.Sample(sampler_trilinear_repeat, float2(duv.x, 1.0 - duv.y));
                if (nz.x < lerp(_FurFs.x, _FurFs.y, h)) discard;
                float a = nz.w * (_MainTex.Sample(sampler_trilinear_clamp, uv) * _Mod).a * (1.0 - h);
                return ArcClampFrag(_SrcBlend, a, 1.0);
            }
            ENDCG
        }
    }
}
