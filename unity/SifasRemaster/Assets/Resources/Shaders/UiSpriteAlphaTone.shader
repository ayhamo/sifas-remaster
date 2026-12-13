// Port of the game's AS_UI/SpriteAlphaTone(beta) (material BasicPopupTransition), variant AS_UI_FULLSCREEN_TEX,
// translated line by line from its GLES3 program (library/ui/shaders/AS_UI_SpriteAlphaTone(beta)/p0_vert_1.glsl).
// The vertex colour alpha drives a halftone dissolve: dot pattern (_DotTex, rotated by _Angle, aspect-corrected)
// plus a fade ramp (_FadeTex) sampled at the dot cell centre.
// Render state from the parsed form: Blend SrcAlpha OneMinusSrcAlpha, ColorMask [_ColorMask], ZTest [unity_GUIZTestMode],
// ZWrite Off, Cull Off, UI stencil properties.
Shader "AS_UI/SpriteAlphaTone(beta)"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _StencilComp ("Stencil Comparison", Float) = 8
        _Stencil ("Stencil ID", Float) = 0
        _StencilOp ("Stencil Operation", Float) = 0
        _StencilWriteMask ("Stencil Write Mask", Float) = 255
        _StencilReadMask ("Stencil Read Mask", Float) = 255
        _ColorMask ("Color Mask", Float) = 15
        _DotTex ("Dot", 2D) = "white" {}
        _FadeTex ("Fade", 2D) = "white" {}
        _Angle ("Angle", Float) = 45
        _CutoffContlast ("Cutoff Contrast", Float) = 1
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "IgnoreProjector"="True" "RenderType"="Transparent" "PreviewType"="Plane" "CanUseSpriteAtlas"="True" }
        Stencil
        {
            Ref [_Stencil]
            Comp [_StencilComp]
            Pass [_StencilOp]
            ReadMask [_StencilReadMask]
            WriteMask [_StencilWriteMask]
        }
        Cull Off
        ZWrite Off
        ZTest [unity_GUIZTestMode]
        Blend SrcAlpha OneMinusSrcAlpha
        ColorMask [_ColorMask]
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile __ UNITY_UI_ALPHACLIP
            #include "UnityCG.cginc"

            sampler2D _MainTex, _DotTex, _FadeTex;
            float4 _MainTex_ST, _DotTex_ST;
            fixed4 _Color, _TextureSampleAdd;
            float _Angle, _CutoffContlast;

            struct appdata { float4 vertex : POSITION; float4 color : COLOR; float2 uv : TEXCOORD0; };
            struct v2f { float4 pos : SV_POSITION; fixed4 color : COLOR; float2 uv0 : TEXCOORD0; float2 uv2 : TEXCOORD2; float2 uv3 : TEXCOORD3; };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.color = v.color * _Color;
                float2 uv0 = v.uv * _MainTex_ST.xy + _MainTex_ST.zw;
                o.uv0 = uv0;
                float2 dotuv = v.uv * _DotTex_ST.xy + _DotTex_ST.zw;
                float2 halfScale = _DotTex_ST.xy * 0.5;
                float2 asp = _ScreenParams.xy / ((_ScreenParams.y + _ScreenParams.x) * 0.5);
                dotuv = dotuv * asp - halfScale;
                float a = _Angle * 0.0174532924;
                float4 r = float4(cos(a), sin(a), sin(-a), cos(-a));          // u_xlat3 = (x, y, z, w)
                o.uv2 = float2(dot(dotuv.xy, r.xy), dot(dotuv.yx, r.xz));
                float2 u0 = uv0 * asp - 0.5;
                float2 u1 = float2(dot(u0.xy, r.xy), dot(u0.yx, r.xz));
                u0 = floor(u1 * _DotTex_ST.xy) / _DotTex_ST.xy;
                u1 = float2(dot(u0.yx, r.zw), dot(u0.xy, r.yw));
                o.uv3 = (u1 + 0.5) / asp;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float f = tex2D(_FadeTex, i.uv3).x - 0.5;
                float d = tex2D(_DotTex, i.uv2).x;
                float a = f * _CutoffContlast + d;
                a = (i.color.a - 0.5) * 3.0 * _CutoffContlast + a;
                a = a - i.color.a;
                a = saturate(a * 20.0 + i.color.a);
                fixed4 m = tex2D(_MainTex, i.uv0) + _TextureSampleAdd;
                fixed4 o = fixed4(m.rgb * i.color.rgb, a * m.a);
                #ifdef UNITY_UI_ALPHACLIP
                clip(o.a - 0.001);              // the Mask (stencil write) variant: only passing dots are written
                #endif
                return o;
            }
            ENDCG
        }
    }
}
