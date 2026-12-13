// Port of the game's AS_UI/AsUITransitionCutOff (material TransitionMaterial: _MaskTex = transition_halftone, _Color black),
// translated line by line from its GLES3 program (library/ui/shaders/AS_UI_AsUITransitionCutOff/p0_vert_0.glsl).
// _Range (0..1) sweeps a threshold over the mask; _IsReverse inverts range and mask; _IsSoftness gives a soft edge;
// _IsVFlip/_IsHFlip mirror the mask UV. Render state: Blend SrcAlpha OneMinusSrcAlpha, ZTest [unity_GUIZTestMode],
// ZWrite Off, Cull Off, UI stencil properties.
Shader "AS_UI/AsUITransitionCutOff"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (0,0,0,1)
        _StencilComp ("Stencil Comparison", Float) = 8
        _Stencil ("Stencil ID", Float) = 0
        _StencilOp ("Stencil Operation", Float) = 0
        _StencilWriteMask ("Stencil Write Mask", Float) = 255
        _StencilReadMask ("Stencil Read Mask", Float) = 255
        _ColorMask ("Color Mask", Float) = 15
        _MaskTex ("Mask", 2D) = "white" {}
        _Range ("Range", Range(0, 1)) = 0
        _IsReverse ("Reverse", Int) = 0
        _IsSoftness ("Softness", Int) = 0
        _IsVFlip ("V Flip", Int) = 0
        _IsHFlip ("H Flip", Int) = 0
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
            #include "UnityCG.cginc"

            sampler2D _MainTex, _MaskTex;
            fixed4 _Color;
            float _Range;
            int _IsHFlip, _IsReverse, _IsSoftness, _IsVFlip;

            struct appdata { float4 vertex : POSITION; float4 color : COLOR; float2 uv : TEXCOORD0; };
            struct v2f { float4 pos : SV_POSITION; fixed4 color : COLOR; float2 uv0 : TEXCOORD0; float2 uv1 : TEXCOORD1; };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.color = v.color * _Color;
                float2 flip = float2(_IsVFlip, _IsHFlip);              // as in the program: x <- V flag, y <- H flag
                o.uv1 = flip * (v.uv * -2.0 + 1.0) + v.uv;
                o.uv0 = v.uv;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float r = _IsReverse != 0 ? 1.0 - _Range : _Range;
                float sgn = (0.0 < r ? 1.0 : 0.0) - (r < 0.0 ? 1.0 : 0.0);
                float m = tex2D(_MaskTex, i.uv1).x;
                float k = saturate(_IsReverse != 0 ? 1.0 - m : m);
                float hit = r >= k ? 1.0 : 0.0;
                float soft = r * 2.0 - 1.0 + (1.0 - k);
                float a = _IsSoftness != 0 ? soft : sgn * hit;
                return fixed4(tex2D(_MainTex, i.uv0).rgb * i.color.rgb, a);
            }
            ENDCG
        }
    }
}
