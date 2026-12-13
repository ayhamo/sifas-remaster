// The arcade's shadow caster pass (ArcShadow.cs; notes/arcade_coverage/st006/NOTES.md "Shadows"): every member mesh into the
// 6144 x 3072 R16G16_FLOAT shadow map with a D24S8 depth buffer (depth LESS_EQUAL, write on, cull NONE, no depth bias, solid).
// Caster PS 07183132: o.x = z/w + min(max(|ddx(z/w)|, |ddy(z/w)|), 0.1), o.y = float(sShadowCastId): _ArcShCastId, set by
// ArcShadow.cs before each member's draws to her slot number + 1 (the arcade's member bodies write 0: every receiver there
// passes castId 0, which counts any id, so the arcade receivers see the same; a receiver passing its own id would skip its
// texels: ArcShadow.cginc).
// _ArcShVP: Unity world -> the light's D3D clip space (x, y in [-1, 1], z in [0, 1], ortho w = 1). The map's rows follow D3D
// (row 0 = clip y +1); an OpenGL target's row 0 is clip y -1, so there y is written negated: on both APIs texel row R of the
// render texture is the arcade's row R, which the receiver loads directly (ArcStage.shader ArcShadow).
Shader "Hidden/SifasMV/ArcShadowCast"
{
    SubShader
    {
        Pass
        {
            Cull Off
            ZTest LEqual
            ZWrite On
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #include "UnityCG.cginc"
            float4x4 _ArcShVP; float _ArcShCastId;
            struct v2f { float4 pos : SV_POSITION; float z : TEXCOORD0; };
            v2f vert (float4 v : POSITION)
            {
                v2f o;
                float4 c = mul(_ArcShVP, float4(mul(unity_ObjectToWorld, v).xyz, 1.0));
                o.z = c.z / c.w;
                #if UNITY_REVERSED_Z
                    o.pos = float4(c.x, c.y, (1.0 - o.z) * c.w, c.w);   // reversed depth: ShaderLab's LEqual becomes GEqual
                #else
                    o.pos = float4(c.x, c.y, (2.0 * o.z - 1.0) * c.w, c.w);
                #endif
                #if !UNITY_UV_STARTS_AT_TOP
                    o.pos.y = -o.pos.y;   // OpenGL: arcade row R (clip y +1 = row 0) lands in texel row R
                #endif
                return o;
            }
            float2 frag (v2f i) : SV_Target
            {
                return float2(i.z + min(max(abs(ddx(i.z)), abs(ddy(i.z))), 0.1), _ArcShCastId);
            }
            ENDCG
        }
    }
}
