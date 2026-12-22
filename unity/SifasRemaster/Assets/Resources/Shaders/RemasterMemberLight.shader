// Remaster "plus" layer for SIFAS members: drawn on top of the untouched SIFAS member material (same mesh, extra
// material slot), so the game's painted texture, tint/ambient/rim timeline, outline and faces stay exactly as they are.
//   SHADE: multiply, soft pastel shading from a camera-relative key light (never a hard two-tone edge).
//   LIGHT: add, stage-coloured back light wrap (colour = the member's timeline rim colour) plus a broad soft sheen.
// Globals (Remaster.cs): _RmKeyDir, _RmBackDir (world, pointing towards the light), _RmKeyColor.
Shader "SifasRemaster/MemberLight"
{
    Properties
    {
        _ShadeColor ("Shade colour", Color) = (0.80, 0.78, 0.93, 1)
        _ShadeStrength ("Shade strength", Range(0, 1)) = 0.45
        _BackColor ("Back light colour (timeline rim)", Color) = (1, 1, 1, 1)
        _BackStrength ("Back light strength", Range(0, 2)) = 0.45
        _SheenStrength ("Sheen strength", Range(0, 1)) = 0
        _Tint ("Timeline tint (rgb, w = amount)", Color) = (1, 1, 1, 0)
        _Feather ("Shade edge softness", Range(0.01, 1)) = 0.12
        _ShadeOffset ("Shade edge position", Range(-1, 1)) = -0.1
        _CullMode ("Cull", Float) = 2
    }
    SubShader
    {
        Tags { "Queue" = "Geometry-99" "IgnoreProjector" = "True" }
        CGINCLUDE
        #include "UnityCG.cginc"
        float4 _RmKeyDir, _RmBackDir, _RmKeyColor;
        fixed4 _ShadeColor, _BackColor, _Tint;
        float _ShadeStrength, _BackStrength, _SheenStrength, _Feather, _ShadeOffset;
        struct v2f { float4 pos : SV_POSITION; float3 n : TEXCOORD0; float3 wp : TEXCOORD1; };
        v2f vert(appdata_base v)
        {
            v2f o; o.pos = UnityObjectToClipPos(v.vertex);
            o.n = UnityObjectToWorldNormal(v.normal); o.wp = mul(unity_ObjectToWorld, v.vertex).xyz; return o;
        }
        float3 N(v2f i, float face) { float3 n = normalize(i.n); return face > 0 ? n : -n; }
        ENDCG
        Pass
        {
            Name "SHADE"
            Cull [_CullMode] ZWrite Off ZTest LEqual Offset -1, -1
            Blend DstColor Zero
            Stencil
            {
                Ref 64
                ReadMask 64
                WriteMask 64
                Comp NotEqual
                Pass Replace
            }
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            fixed4 frag(v2f i, float face : VFACE) : SV_Target
            {
                float3 n = N(i, face);
                float ndl = dot(n, _RmKeyDir.xyz);
                // anime band: a narrow soft edge (_Feather) instead of a smooth CG gradient (that read as plastic)
                float lit = smoothstep(_ShadeOffset - _Feather, _ShadeOffset + _Feather, ndl);
                float3 shade = lerp(_ShadeColor.rgb, 1, lit);
                return fixed4(lerp(1, shade, _ShadeStrength), 1);
            }
            ENDCG
        }
        Pass
        {
            Name "LIGHT"
            Cull [_CullMode] ZWrite Off ZTest LEqual Offset -1, -1
            Blend One One
            Stencil
            {
                Ref 32
                ReadMask 32
                WriteMask 32
                Comp NotEqual
                Pass Replace
            }
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            fixed4 frag(v2f i, float face : VFACE) : SV_Target
            {
                float3 n = N(i, face);
                float3 v = normalize(_WorldSpaceCameraPos - i.wp);
                float fres = pow(1 - saturate(dot(n, v)), 3);
                float back = fres * smoothstep(-0.2, 0.6, dot(n, _RmBackDir.xyz));
                float3 h = normalize(_RmKeyDir.xyz + v);
                float sheen = pow(saturate(dot(n, h)), 18) * _SheenStrength;
                float3 tint = lerp(1, _Tint.rgb, _Tint.w);
                float3 c = (back * _BackStrength * _BackColor.rgb + sheen * _RmKeyColor.rgb) * tint;
                return fixed4(c, 1);
            }
            ENDCG
        }
        // members cast the remaster floor shadow through this layer (the SIFAS DEPTH pass is not a usable caster)
        Pass
        {
            Name "SHADOWCASTER"
            Tags { "LightMode" = "ShadowCaster" }
            Cull Off
            CGPROGRAM
            #pragma vertex vsc
            #pragma fragment fsc
            #pragma multi_compile_shadowcaster
            struct v2s { V2F_SHADOW_CASTER; };
            v2s vsc(appdata_base v) { v2s o; TRANSFER_SHADOW_CASTER_NORMALOFFSET(o) return o; }
            float4 fsc(v2s i) : SV_Target { SHADOW_CASTER_FRAGMENT(i) }
            ENDCG
        }
    }
}
