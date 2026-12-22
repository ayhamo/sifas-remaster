// The members' shadow on SIFAS outfits (MemberShadowRecv.cs, user 12-04). The SIFAS member programs (AS/Member) are unlit and
// never read a shadow, so each outfit renderer is drawn once more after the opaques with this multiply (1 = untouched), as the
// arcade outfits receive the shadow in their lighting (ll3model-00010001_18: light 0's toon diffuse x shadow):
//   factor = saturate(A + D1 + D0 x s) / saturate(A + D1 + D0),  D0 = col0 x max(N.-L0, 0), D1 = col1 x max(N.-L1, 0)
// with the stage's character rig (arcshade_lights.json: amb, light 0, light 1). A surface facing away from light 0 keeps its
// colour (D0 = 0 there, as in the arcade), so only shadows cast by another part darken it, not the far side of the body.
// s: _MsrMode 1 Unity's screen-space shadow mask (RealShadows' light, copied after it is made), 2 the arcade map (ArcShadow).
Shader "Hidden/SifasMV/MemberShadowRecv"
{
    Properties
    {
        _CullMode ("Cull", Float) = 2
    }
    SubShader
    {
        Tags { "Queue" = "Geometry" }
        Pass
        {
            ZWrite Off ZTest LEqual Cull [_CullMode] Offset -1, -1
            Blend DstColor Zero
            Stencil
            {
                Ref 128
                ReadMask 128
                WriteMask 128
                Comp NotEqual
                Pass Replace
            }
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.0
            #include "UnityCG.cginc"
            #include "ArcShadow.cginc"
            sampler2D _MsrMask; float _MsrMode, _MsrNOff, _ArcShTexel;
            float4 _MsrAmb, _MsrCol0, _MsrDir0, _MsrCol1, _MsrDir1;
            struct v2f { float4 pos : SV_POSITION; float3 wp : TEXCOORD0; float3 n : TEXCOORD1; float4 sp : TEXCOORD2; };
            v2f vert(appdata_base v)
            {
                v2f o; o.pos = UnityObjectToClipPos(v.vertex); o.wp = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.n = UnityObjectToWorldNormal(v.normal); o.sp = ComputeScreenPos(o.pos); return o;
            }
            fixed4 frag(v2f i, fixed face : VFACE) : SV_Target
            {
                float3 N = normalize(i.n) * (face < 0 ? -1.0 : 1.0);
                float s = 1.0;
                if (_MsrMode > 1.5) s = ArcShadow(i.wp + N * (_MsrNOff * _ArcShTexel), 0.0);
                else if (_MsrMode > 0.5) s = tex2D(_MsrMask, i.sp.xy / i.sp.w).r;
                if (s > 0.999) return fixed4(1, 1, 1, 1);
                float3 d0 = _MsrCol0.rgb * max(dot(N, -_MsrDir0.xyz), 0.0), d1 = _MsrCol1.rgb * max(dot(N, -_MsrDir1.xyz), 0.0);
                float3 full = saturate(_MsrAmb.rgb + d1 + d0), lit = saturate(_MsrAmb.rgb + d1 + d0 * s);
                return fixed4(lit / max(full, 1e-4), 1);
            }
            ENDCG
        }
    }
}
