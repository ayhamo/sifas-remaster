// The arcade's moving-head fixture on SIFAS stages (SifArcLights.cs, Stage lights > Arcade / -arclights 1, 12-03): st104
// gk_move_head_001 (head), gk_move_head_arm_001 (yoke) and its gk_move_head_base_back box (ArcSifLampAssets.GetPart) in place of
// the SIFAS lit*_body / _handle / _base. Material move_head_01: ll3model unlit (ArcStage.shader's base path, program 00000000,
// no emission), a = tex x vcol x vModifierColor; blend row 1 (ONE / ZERO), depth test and write. Then the SIFAS body material's
// stage terms (AS/General/Opaque: lerp(tex, _AmbientColor.rgb, _AmbientColor.a) x _TintColor, per fixture from its SIFAS body,
// every frame) so the head sits in the SIFAS stage's haze as the SIFAS body did: out = lerp(a, ambient, ambient.a) x tint.
Shader "Hidden/SifasMV/ArcSifFixture"
{
    Properties
    {
        _ArcTex ("arcade colour map", 2D) = "white" {}
        _ArcMod ("vModifierColor", Vector) = (1, 1, 1, 1)
        _AmbientColor ("the SIFAS body's ambient (rgb, a = amount)", Color) = (1, 1, 1, 0)
        _TintColor ("the SIFAS body's tint", Color) = (1, 1, 1, 1)
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" }
        Pass
        {
            ZWrite On
            ZTest LEqual
            Cull Off
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _ArcTex; float4 _ArcMod, _AmbientColor, _TintColor;
            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; float4 color : COLOR; };
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float4 color : COLOR; };
            v2f vert (appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv; o.color = v.color;
                return o;
            }
            float4 frag (v2f i) : SV_Target
            {
                float3 a = (tex2D(_ArcTex, i.uv) * i.color * _ArcMod).rgb;
                return float4(lerp(a, _AmbientColor.rgb, _AmbientColor.a) * _TintColor.rgb, 1);
            }
            ENDCG
        }
    }
}
