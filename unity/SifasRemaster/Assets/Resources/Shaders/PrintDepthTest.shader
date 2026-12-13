// TEST (wdg 12-08, -arcswingshotsdepth 1): view depth in metres as drawn (GPU skinning and blend shapes included), into an RFloat
// target, for comparing the SIFAS face's drawn depth with the d116 print's at each pixel of the print close-ups (ArcSwing).
Shader "Hidden/SifasMV/PrintDepthTest"
{
    SubShader
    {
        Pass
        {
            Cull Off ZTest LEqual ZWrite On
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            // star 12-08: with the global _PrintDepthClip = 1 (the print pass) only its drawn texels (the _MainTex alpha > 0) write
            sampler2D _MainTex; float _PrintDepthClip;
            struct v2f { float4 pos : SV_POSITION; float d : TEXCOORD0; float2 uv : TEXCOORD1; };
            v2f vert (float4 v : POSITION, float2 uv : TEXCOORD0) { v2f o; o.pos = UnityObjectToClipPos(v); o.d = -UnityObjectToViewPos(v.xyz).z; o.uv = uv; return o; }
            float4 frag (v2f i) : SV_Target { if (_PrintDepthClip > 0.5) clip(tex2D(_MainTex, i.uv).a - 0.5 / 255.0); return float4(i.d, 0, 0, 1); }
            ENDCG
        }
    }
}
