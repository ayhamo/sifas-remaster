// The arcade's swing trail (ll3.exe bl::efx::Trace, drawn by its TraceRenderer = bl::gfx::GeometryRenderer), for ArcProps.
// The arcade's trail never loads its own "trace" program (0x1400c6b50 passes 0 at config +0xc, so 0x1402f4230 skips it): the
// renderer has no shader ids and the device picks its built-in program by state (0x140338ab0 -> 0x140366d70 / 0x140366a30;
// with one texture bound the pixel program at exe file offset 0x5a0b28): colour = saturate(tex0 * vertex colour * vModifierColor)
// + vEmissionColor.rgb, times vEmissionColor.w, alpha = tex0.a * vertex colour.a. The trail's own values: modifier white,
// emission (0, 0, 0, 1) (Trace +0x84..0x90), vertex colour white (0x140852f34 = 0xffffffff at both ends), so colour = tex0.
// Draw state (renderer block from 0x140334b60 changed by 0x1402f56e0, applied by 0x1403378b0): blend mode Trace +0x64 = 2 =
// table 0x140724fb0 row 2: colour ADD(SRC_ALPHA, ONE), alpha ADD(DEST_ALPHA, ONE); depth test LESS_EQUAL (0x1407250f0[5]),
// no depth write (flag 0x10 cleared), cull none (rasterizer index 0 -> 1), triangle strip.
Shader "Hidden/SifasMV/ArcTrace"
{
    Properties
    {
        _MainTex ("trace_%03d", 2D) = "white" {}
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" "IgnoreProjector"="True" }
        Pass
        {
            Name "ARCTRACE"
            Cull Off
            ZTest LEqual
            ZWrite Off
            Blend SrcAlpha One, DstAlpha One
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _MainTex;
            struct appdata { float4 vertex : POSITION; float4 color : COLOR; float2 uv : TEXCOORD0; };
            struct v2f { float4 pos : SV_POSITION; float4 col : COLOR; float2 uv : TEXCOORD0; };
            v2f vert (appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.col = v.color;
                o.uv = v.uv;
                return o;
            }
            fixed4 frag (v2f i) : SV_Target
            {
                return saturate(tex2D(_MainTex, i.uv) * i.col);
            }
            ENDCG
        }
    }
}
