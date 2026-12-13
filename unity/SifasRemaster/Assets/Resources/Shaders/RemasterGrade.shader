// Remaster final grade on the composited frame: gentle vibrance, soft S-curve, lifted blacks. Keeps pastels.
Shader "Hidden/SifasRemaster/Grade"
{
    Properties { _MainTex ("", 2D) = "white" {} _Vibrance ("", Float) = 0.18 _Contrast ("", Float) = 0.10 _Lift ("", Float) = 0.015 }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _MainTex; float _Vibrance, _Contrast, _Lift;
            fixed4 frag(v2f_img i) : SV_Target
            {
                float3 c = tex2D(_MainTex, i.uv).rgb;
                float l = dot(c, float3(0.299, 0.587, 0.114));
                float sat = max(c.r, max(c.g, c.b)) - min(c.r, min(c.g, c.b));
                c = lerp(l, c, 1 + _Vibrance * (1 - sat));           // vibrance: boosts dull colours more than saturated ones
                float3 s = c * c * (3 - 2 * c);                        // smoothstep S-curve
                c = lerp(c, s, _Contrast);
                c = _Lift + c * (1 - _Lift);
                return fixed4(saturate(c), 1);
            }
            ENDCG
        }
    }
}
