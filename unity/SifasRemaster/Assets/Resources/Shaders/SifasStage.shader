// PC stand-in for the game's "AS/Stage" shader: albedo x lightmap + emissive.
Shader "SifasMV/Stage"
{
    Properties
    {
        _MainTex ("Main", 2D) = "white" {}
        _Color ("Color", Color) = (1,1,1,1)
        _EmissiveTex ("Emissive", 2D) = "black" {}
        _EmissiveColor ("Emissive Color", Color) = (1,1,1,1)
        _EmissiveIntensity ("Emissive Intensity", Float) = 1
        _Cutoff ("Cutoff", Float) = 0.5
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        Cull Off
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile _ LIGHTMAP_ON
            #pragma multi_compile _ _ALPHATEST_ON
            #include "UnityCG.cginc"
            sampler2D _MainTex; float4 _MainTex_ST;
            sampler2D _EmissiveTex;
            float4 _Color, _EmissiveColor;
            float _EmissiveIntensity, _Cutoff;
            struct a2v { float4 vertex : POSITION; float2 uv : TEXCOORD0; float2 uv1 : TEXCOORD1; float4 color : COLOR; };
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float2 lm : TEXCOORD1; };
            v2f vert (a2v i)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(i.vertex);
                o.uv = TRANSFORM_TEX(i.uv, _MainTex);
                o.lm = i.uv1 * unity_LightmapST.xy + unity_LightmapST.zw;
                return o;
            }
            fixed4 frag (v2f i) : SV_Target
            {
                fixed4 c = tex2D(_MainTex, i.uv) * _Color;
                #ifdef _ALPHATEST_ON
                clip(c.a - _Cutoff);
                #endif
                float3 col = c.rgb;
                #ifdef LIGHTMAP_ON
                col *= DecodeLightmap(UNITY_SAMPLE_TEX2D(unity_Lightmap, i.lm));
                #endif
                col += tex2D(_EmissiveTex, i.uv).rgb * _EmissiveColor.rgb * _EmissiveIntensity;
                return fixed4(col, 1);
            }
            ENDCG
        }
        // AS/Stage's own DEPTH pass: ShadowCaster, default Cull Back / ZWrite On, discard only with _ALPHATEST_ON
        // (_MainTex alpha < _Cutoff, no _Color). Unity draws it into _CameraDepthTexture, which the game's DOF reads.
        Pass
        {
            Name "DEPTH"
            Tags { "LightMode"="ShadowCaster" }
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile _ _ALPHATEST_ON
            #include "UnityCG.cginc"
            sampler2D _MainTex; float4 _MainTex_ST; float _Cutoff;
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD1; };
            v2f vert (float4 v : POSITION, float2 uv : TEXCOORD0) { v2f o; o.pos = UnityObjectToClipPos(v); o.uv = uv * _MainTex_ST.xy + _MainTex_ST.zw; return o; }
            fixed4 frag (v2f i) : SV_Target
            {
                #ifdef _ALPHATEST_ON
                clip(tex2D(_MainTex, i.uv).a - _Cutoff);
                #endif
                return 0;
            }
            ENDCG
        }
    }
}
