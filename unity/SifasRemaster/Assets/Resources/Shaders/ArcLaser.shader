// Arcade stage laser beams (ArcStageLasers.cs, switch -arcstage): ll3::LaserBeamRenderer's strips (25a860), texture laserbeam1
// (white, alpha across u) times the vertex colour. Untraced: the program and blend state of the CustomPrimitive draw (draw
// packet +0x68 = 1); here SrcAlpha / One (additive) with the alpha channel as ArcEfx, depth test on, no depth write, no fog.
Shader "Hidden/SifasMV/ArcLaser"
{
    Properties
    {
        _MainTex ("laserbeam1", 2D) = "white" {}
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" "IgnoreProjector"="True" }
        Pass
        {
            Blend SrcAlpha One, OneMinusDstAlpha One
            ZTest LEqual
            ZWrite Off
            Cull Off
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _MainTex;
            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; float4 color : COLOR; };
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float4 color : COLOR; };
            v2f vert (appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.color = v.color;
                return o;
            }
            fixed4 frag (v2f i) : SV_Target
            {
                return tex2D(_MainTex, i.uv) * i.color;
            }
            ENDCG
        }
    }
}
