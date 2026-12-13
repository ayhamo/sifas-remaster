// Port of AS_UI/UvRectChangeShader (gles3 program in re/decomp_curl/AS_UI_UvRectChangeShader.txt):
// per-vertex uv = clamp(uv, _RectSize.xy, _RectSize.zw), colour = tex.rgb with alpha 1. ZTest Always, ZWrite Off, Cull Off.
Shader "Sifas/UiUvRectChange" {
    Properties { _MainTex ("Texture", 2D) = "white" {} _RectSize ("Rect", Vector) = (0,0,1,1) }
    SubShader {
        ZTest Always ZWrite Off Cull Off
        Pass {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _MainTex; float4 _RectSize;
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
            v2f vert (appdata_img v) { v2f o; o.pos = UnityObjectToClipPos(v.vertex); o.uv = min(max(v.texcoord.xy, _RectSize.xy), _RectSize.zw); return o; }
            fixed4 frag (v2f i) : SV_Target { return fixed4(tex2D(_MainTex, i.uv).rgb, 1); }
            ENDCG
        }
    }
}
