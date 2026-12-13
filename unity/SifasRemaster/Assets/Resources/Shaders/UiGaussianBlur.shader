// Port of the game's AS_UI/GaussianBlur (material BlurMaterial), translated from its GLES3 programs
// (library/ui/shaders/AS_UI_GaussianBlur/p0..p3_vert_0.glsl). Four passes, all Blend SrcAlpha OneMinusSrcAlpha, output alpha 1:
//   0: 11 taps along v (step _SampleSize texels), colour * _BlurColor     1: 11 taps along u
//   2: 5 taps along v, colour * _BlurColor                                3: 5 taps along u
// Weights come from _GaussianKernel[11] (set by the caller). The taps start at -5 (or -2) steps from the pixel.
Shader "AS_UI/GaussianBlur"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        _BlurColor ("Blur Color", Color) = (1,1,1,1)
    }
    CGINCLUDE
    #include "UnityCG.cginc"
    sampler2D _MainTex;
    float4 _MainTex_TexelSize;
    fixed4 _BlurColor;
    float _SampleSize;
    float _GaussianKernel[11];
    struct appdata { float4 vertex : POSITION; float4 color : COLOR; float2 uv : TEXCOORD0; };
    struct v2f { float4 pos : SV_POSITION; fixed4 color : COLOR; float2 uv : TEXCOORD0; float2 step : TEXCOORD1; };

    v2f vertV(appdata v, fixed4 tint)
    {
        v2f o; o.pos = UnityObjectToClipPos(v.vertex); o.color = v.color * tint; o.uv = v.uv;
        o.step = float2(0.0, _SampleSize * _MainTex_TexelSize.y);
        return o;
    }
    v2f vertU(appdata v)
    {
        v2f o; o.pos = UnityObjectToClipPos(v.vertex); o.color = v.color; o.uv = v.uv;
        o.step = float2(_SampleSize * _MainTex_TexelSize.x, 0.0);
        return o;
    }
    v2f vert0(appdata v) { return vertV(v, _BlurColor); }

    fixed4 blur(v2f i, int taps, float start)
    {
        float2 uv = -i.step * start + i.uv;
        float3 acc = 0;
        for (int k = 0; k < taps; k++)
        {
            acc = tex2D(_MainTex, uv).rgb * i.color.rgb * _GaussianKernel[k] + acc;
            uv += i.step;
        }
        return fixed4(acc, 1.0);
    }
    fixed4 frag11(v2f i) : SV_Target { return blur(i, 11, 5.0); }
    fixed4 frag5(v2f i) : SV_Target { return blur(i, 5, 2.0); }
    ENDCG

    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Blend SrcAlpha OneMinusSrcAlpha
        Pass { CGPROGRAM
            #pragma vertex vert0
            #pragma fragment frag11
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex vertU
            #pragma fragment frag11
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex vert0
            #pragma fragment frag5
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex vertU
            #pragma fragment frag5
            ENDCG }
    }
}
