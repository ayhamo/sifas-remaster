// Real member shadows on a SIFAS floor that has a transparent layer on top (RealShadows.cs, 10089's animated flower floor
// dis_01/main + mat_dis_logo_gen_alb_00 at queue 3000; notes/shadows/REPORT.md). SifasRemaster/FloorShadow multiplies at
// Geometry+10 with Unity's screen-space shadow, so a floor layer drawn later in the transparent queue covers it, and Unity
// gives no shadow to a receiver past queue 2500. This receiver reads the members-only map RealShadows already makes for the
// outfits (ArcShadow.AttachLight: the same light direction) in world space, so it can draw after the floor layer: RealShadows
// sets its queue to that layer's + 1 and uses it instead of FloorShadow on such a floor. Same darkening as FloorShadow:
// lerp(1, shadow colour, (1 - shadow) x strength x fade).
Shader "SifasRemaster/FloorShadowArc"
{
    Properties
    {
        _ShadowColor ("Shadow colour", Color) = (0.55, 0.52, 0.68, 1)
        _Strength ("Strength", Range(0, 1)) = 1
        _FadeRadius ("Fade radius from centre (m)", Float) = 14
        _Center ("Fade centre (world, set by RealShadows)", Vector) = (0, 0, 0, 0)
    }
    SubShader
    {
        Tags { "Queue" = "Transparent+1" "IgnoreProjector" = "True" }
        Pass
        {
            ZWrite Off ZTest LEqual Cull Off
            Blend DstColor Zero
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.0
            #include "UnityCG.cginc"
            #include "ArcShadow.cginc"
            fixed4 _ShadowColor; float _Strength, _FadeRadius; float4 _Center;
            struct v2f { float4 pos : SV_POSITION; float3 wp : TEXCOORD0; };
            v2f vert(appdata_base v)
            {
                v2f o; o.pos = UnityObjectToClipPos(v.vertex); o.wp = mul(unity_ObjectToWorld, v.vertex).xyz; return o;
            }
            fixed4 frag(v2f i) : SV_Target
            {
                float2 d = i.wp.xz - _Center.xz;
                float fade = 1 - smoothstep(_FadeRadius * 0.7, _FadeRadius, length(d));
                float s = (1 - ArcShadow(i.wp, 0.0)) * _Strength * fade;
                return fixed4(lerp(1, _ShadowColor.rgb, s), 1);
            }
            ENDCG
        }
    }
}
