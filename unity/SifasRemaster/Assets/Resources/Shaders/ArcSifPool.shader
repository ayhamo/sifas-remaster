// SIFAS floor pools in the arcade's look (SifArcLights.cs, setting Stage lights > Arcade / -arclights 1): a SIFAS spot pool
// (fx_spo_are*, AS/General/Transparent additive, tex_grs_spo_are_01: a soft disc, 0.95 at the centre, 0.49 at half radius,
// 0 at the quad edge) drawn the way ll3.exe lights its floor under a spot head. The arcade has no pool sprite: its
// SpotProjectionRenderer (spotlight.btx) never draws in play (hook on 25c720, notes/arcade_stage/README.md section 6); a head
// lights the stage through the light prepass (PS acaf3eaf, README "Spot prepass"):
//   t10 += max(N.L, 0) x att x f x C, f = saturate((dot(-L, dir) - cos outer) / (cos inner - cos outer)), and the lit stage
//   program multiplies t10 with the surface colour.
// On a floor under the head (N.L = 1, att 1 inside L) at radius rho from the spot centre, with the hooked cones (inner 0, outer
// 0.1309 rad, 1430) and cos x = 1 - x^2 / 2 at these angles: f = 1 - (rho / R)^2, R the footprint radius. Mapping: R = the
// SIFAS quad's half size (where its texture reaches 0), C = the SIFAS colour (_TintColor rgb x alpha, what the SIFAS pool adds
// at its centre), the surface colour = the floor as drawn (the SIFAS floor has no light prepass to multiply into):
//   pass 0  rgb = C x f, Blend DstColor One (frame += frame x C x f)
//   pass 1  rgb = C x f, Blend One One (SifArcLights' light target: where a light drew, for the arcade bloom's mask)
Shader "Hidden/SifasMV/ArcSifPool"
{
    Properties
    {
        _MainTex ("Main Texture (its placement only: the arcade profile replaces it)", 2D) = "white" {}
        _TintColor ("Tint Color", Color) = (1, 1, 1, 1)
    }
    CGINCLUDE
    #include "UnityCG.cginc"
    float4 _MainTex_ST, _TintColor;
    struct appdata { float4 vertex : POSITION; float2 uv0 : TEXCOORD0; };
    struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
    v2f vert (appdata v)
    {
        v2f o;
        o.pos = UnityObjectToClipPos(v.vertex);
        o.uv = v.uv0 * _MainTex_ST.xy + _MainTex_ST.zw;
        return o;
    }
    float4 frag (v2f i) : SV_Target
    {
        float rho = length(i.uv * 2.0 - 1.0);
        float f = saturate(1.0 - rho * rho);
        return float4(_TintColor.rgb * _TintColor.a * f, 0);
    }
    float _ArcLightPass;
    float4 fragLight (v2f i) : SV_Target
    {
        if (_ArcLightPass < 0.5) discard;   // the camera's own draw of pass 1 (see the pass)
        return frag(i);
    }
    ENDCG
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" "IgnoreProjector"="True" }
        Pass
        {
            Blend DstColor One, Zero One
            ZTest LEqual
            ZWrite Off
            Cull Off
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            ENDCG
        }
        // pass 1: the light target only (SifArcLights cb.DrawMesh pass 1, between its _ArcLightPass 1 and 0), as ArcSifLampMesh's:
        // Graphics.DrawMesh draws every pass, so the frame got C x f added on top of pass 0's frame x C x f
        Pass
        {
            Blend One One, Zero One
            ZTest LEqual
            ZWrite Off
            Cull Off
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragLight
            ENDCG
        }
    }
}
