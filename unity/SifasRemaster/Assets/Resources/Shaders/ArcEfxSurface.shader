// Outfit meshes whose material texture is an offscreen effect target (dress_data s_offscreen_ef_data, ArcEfx.cs), when the
// arcade costume shading (ArcShade) is off: the SIFAS member material cannot show the target (it is opaque and has no alpha
// test), so these meshes get this material instead. What the arcade material does with it (arcshade.json of
// ribbonA_mov_mt: type 2 blended SRC_ALPHA / INV_SRC_ALPHA, alpha test GREATER (+0x1f 6) with reference +0x1e (0x7f), depth
// write on) is kept; its lighting is not (APPROXIMATION, unlit: the target colour as it is). With ArcShade on, the ArcMember
// material shows the target and this shader is not used.
Shader "Hidden/SifasMV/ArcEfxSurface"
{
    Properties
    {
        _MainTex ("offscreen target", 2D) = "black" {}
        _Cutoff ("alpha reference", Float) = 0.498
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" "IgnoreProjector"="True" }
        Pass
        {
            Name "ARCEFXSURFACE"
            Blend SrcAlpha OneMinusSrcAlpha
            ZTest LEqual
            ZWrite On
            Cull Back
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _MainTex;
            float4 _MainTex_ST;
            float _Cutoff;
            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; };
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
            v2f vert (appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv * _MainTex_ST.xy + _MainTex_ST.zw;
                return o;
            }
            float4 frag (v2f i) : SV_Target
            {
                float4 c = tex2D(_MainTex, i.uv);
                clip(c.a > _Cutoff ? 1 : -1);
                return saturate(c);
            }
            ENDCG
        }
    }
}
