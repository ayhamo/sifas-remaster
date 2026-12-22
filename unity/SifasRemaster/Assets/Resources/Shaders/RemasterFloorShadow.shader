// Real member shadows receiver (RealShadows.cs): a big invisible plane just above the stage floor, or a copy of each opaque
// stage mesh drawn again with a depth offset (-shadowrecv stage), that only darkens where the remaster shadow
// light's shadow map says a member blocks the light (multiply blend; 1 = untouched). The SIFAS stage shaders are unlit
// and never read Unity shadows, so the shadow is laid on top instead of changing them.
Shader "SifasRemaster/FloorShadow"
{
    Properties
    {
        _ShadowColor ("Shadow colour", Color) = (0.55, 0.52, 0.68, 1)
        _Strength ("Strength", Range(0, 1)) = 0.55
        _FadeRadius ("Fade radius from centre (m)", Float) = 14
        _Center ("Fade centre (world, set by RealShadows)", Vector) = (0, 0, 0, 0)
        _OffF ("Depth offset factor", Float) = 0
        _OffU ("Depth offset units", Float) = 0
        _StencilWrite ("Stencil write mask (64 for multi-mesh stage recv, 0 for single plane)", Float) = 0
    }
    SubShader
    {
        // after the stage, before transparent effects; ZTest keeps it behind members and stage objects in front of the floor
        Tags { "Queue" = "Geometry+10" "IgnoreProjector" = "True" }
        Pass
        {
            Tags { "LightMode" = "ForwardBase" }
            ZWrite Off ZTest LEqual Cull Off Offset [_OffF], [_OffU]
            Blend DstColor Zero
            Stencil
            {
                Ref 64
                ReadMask 64
                WriteMask [_StencilWrite]
                Comp NotEqual
                Pass Replace
            }
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fwdbase
            #include "UnityCG.cginc"
            #include "AutoLight.cginc"
            fixed4 _ShadowColor; float _Strength, _FadeRadius; float4 _Center;
            struct v2f { float4 pos : SV_POSITION; float3 wp : TEXCOORD0; SHADOW_COORDS(1) };
            v2f vert(appdata_base v)
            {
                v2f o; o.pos = UnityObjectToClipPos(v.vertex); o.wp = mul(unity_ObjectToWorld, v.vertex).xyz;
                TRANSFER_SHADOW(o); return o;
            }
            fixed4 frag(v2f i) : SV_Target
            {
                float a = SHADOW_ATTENUATION(i);
                float2 d = i.wp.xz - _Center.xz;   // members' centre (RealShadows), not the object origin: stage meshes receive too
                float fade = 1 - smoothstep(_FadeRadius * 0.7, _FadeRadius, length(d));
                float s = (1 - a) * _Strength * fade;
                return fixed4(lerp(1, _ShadowColor.rgb, s), 1);
            }
            ENDCG
        }
        // depth for the camera depth texture (screen-space shadows read the floor's depth from it); the renderer itself
        // has shadow casting off, so it never shadows anything
        Pass
        {
            Tags { "LightMode" = "ShadowCaster" }
            CGPROGRAM
            #pragma vertex vsc
            #pragma fragment fsc
            #pragma multi_compile_shadowcaster
            #include "UnityCG.cginc"
            struct v2s { V2F_SHADOW_CASTER; };
            v2s vsc(appdata_base v) { v2s o; TRANSFER_SHADOW_CASTER_NORMALOFFSET(o) return o; }
            float4 fsc(v2s i) : SV_Target { SHADOW_CASTER_FRAGMENT(i) }
            ENDCG
        }
    }
}
