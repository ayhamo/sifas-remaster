// Stand-in for Unity's built-in "Mobile/Unlit (Supports Lightmap)" used by the game's AS_SplitScreenMask material
// (library/ports/PortSplitScreen.md 3.1): opaque, _MainTex RGB only, ZWrite on. No lightmap is ever bound to the masks.
// UNTRACED: the built-in shader's cull mode (Back by default); Off here so the mask winding cannot hide a piece.
Shader "Hidden/SifasMV/SplitMask"
{
    Properties { _MainTex ("Base (RGB)", 2D) = "white" {} }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        LOD 100
        Pass
        {
            ZWrite On ZTest LEqual Cull Off
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _MainTex; float4 _MainTex_ST;
            float _GradeOn, _Vibrance, _Contrast, _Lift;   // CUSTOM: PostFX.Grade's values (PortSplitScreen.Tick), 0 = off
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
            v2f vert (appdata_base v) { v2f o; o.pos = UnityObjectToClipPos(v.vertex); o.uv = TRANSFORM_TEX(v.texcoord, _MainTex); return o; }
            fixed4 frag (v2f i) : SV_Target
            {
                float3 c = tex2D(_MainTex, i.uv).rgb;
                if (_GradeOn > 0.5)
                {   // same maths as RemasterGrade.shader (the grade the main picture gets when presented)
                    float l = dot(c, float3(0.299, 0.587, 0.114));
                    float sat = max(c.r, max(c.g, c.b)) - min(c.r, min(c.g, c.b));
                    c = lerp(l, c, 1 + _Vibrance * (1 - sat));
                    float3 s = c * c * (3 - 2 * c);
                    c = lerp(c, s, _Contrast);
                    c = saturate(_Lift + c * (1 - _Lift));
                }
                return fixed4(c, 1);
            }
            ENDCG
        }
    }
}
