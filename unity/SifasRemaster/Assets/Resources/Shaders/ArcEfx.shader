// Arcade costume effect particles (bl::efx, ArcEfx.cs). The arcade draws them with VS 0x100000b6 and PS 0x1200017d /
// 0x1200017f (live capture, efx_rt RUNTIME.md 11; notes/arcade_coverage/efx_rt/shaders/live_ps_7058c2d6.asm, 6629f47b):
//   t    = tex0(uv0); t.a *= saturate(luma(t.rgb) + ext[1].x)
//   rgb  = (lerp(t.rgb, 1, ext[0].w) * (t.rgb * COLOR0.rgb + (1 - t.rgb) * COLOR1.rgb) * packed.rgb + TC6.rgb) * TC6.a
//   a    = saturate(saturate((ext[3].z - view.z) * ext[3].w) * packed.a * t.a * COLOR0.a)
//   17f: discard when int(a * 255.5) <= vAtest.y (ED+0x1519)
// ext[] (material constant set, writer 3851c0, traced): ext[0].w = (ED+0x58c != 2) = 1, ext[1].x = (layer +0xf0 == 0) = 1,
// ext[3].zw = (100000, 100000) when ED+0x508 == ED+0x50c; for every exported effect (efx_port/work/extchk.py) that makes the
// white mix 1, the luminance bias saturate(luma + 1) = 1 and the fade 1, so the program reduces to
//   rgb = t.rgb * mul.rgb + (1 - t.rgb) * c1.rgb + add.rgb,   a = saturate(t.a * mul.a)
// with mul = COLOR0 * packed * TC6.a (alpha COLOR0.a * packed.a), c1 = COLOR1 * packed * TC6.a, add = TC6.rgb * TC6.a,
// computed per vertex on the CPU (ArcEfx.cs). Render state per emitter from its data (RUNTIME_render.md 2): blend row ED+0x5c4,
// depth test ED+0x94 bit24 (LESS_EQUAL; off in a screen-space list), depth write bit25, cull ED+0x1214 == 2.
// Billboards (renderer 3): POSITION is the particle centre, TEXCOORD0.zw the corner offset (x, y) in the billboard frame
// (rotated by the particle's z angle, scaled to Unity on the CPU); _Billboard 0 for plane / model particles. Stretched
// billboards (renderer 4, _Stretch): TEXCOORD0.zw = (across, along) extents in Unity metres, TEXCOORD4 = the direction
// (object space), the corner built here in the billboard frame. _BbPlane (renderers 3 / 4 with billboard type 1, 38dac0):
// TEXCOORD4 = the plane corner times the particle rotation (object space units times U), turned by the frame.
// Billboard frame (camera 2ecf00, efx_more/NOTES.md), _BbType = ED+0x4ec: 3 the camera (view axes), 2 the camera without
// roll (+0x2c0: yaw and pitch of the view direction), 1 yaw only (+0x300 / +0x240). The arcade world is the mirror-X of
// Unity's and its view frame (right-handed, -z forward) is Unity's view frame, so a frame row is mirrored into Unity world.
Shader "Hidden/SifasMV/ArcEfx"
{
    Properties
    {
        _MainTex ("layer 0 texture", 2D) = "white" {}
        _SrcBlend ("", Float) = 5
        _DstBlend ("", Float) = 10
        _SrcBlendA ("", Float) = 8
        _DstBlendA ("", Float) = 1
        _BlendOp ("", Float) = 0
        _BlendOpA ("", Float) = 0
        _ZTest ("", Float) = 4
        _ZWrite ("", Float) = 0
        _Cull ("", Float) = 0
        _ARef ("alpha test reference, -1 off", Float) = -1
        _BlendMode ("blend row ED+0x5c4 (4..6: the _bm program's output)", Float) = 0
        _Billboard ("", Float) = 1
        _Stretch ("renderer 4 stretched billboard", Float) = 0
        _BbType ("billboard frame ED+0x4ec (1 yaw, 2 yaw + pitch, 3 camera)", Float) = 3
        _BbPlane ("renderer 3 / 4 with billboard type 1: plane corner in TEXCOORD4", Float) = 0
        _Tint ("model particles: mul", Vector) = (1, 1, 1, 1)
        _Add ("model particles: emission (rgb, w scale)", Vector) = (0, 0, 0, 1)
        _Model ("renderer 5 model program", Float) = 0
        _L1 ("texture layer 1 (two-texture program)", Float) = 0
        _Tex1 ("layer 1 texture", 2D) = "black" {}
        _L1Mode ("layer 1 blend exti0.y = layer 1 +0x4c", Float) = 0
        _L1Lum ("layer 1 luminance bias ext[3].x", Float) = 1
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" "IgnoreProjector"="True" }
        CGINCLUDE
            #include "UnityCG.cginc"
            #include "ArcSifLight.cginc"
            sampler2D _MainTex, _Tex1;
            float _L1, _L1Mode, _L1Lum;
            float _ARef, _Billboard, _Model, _BlendMode, _Stretch, _BbType, _BbPlane;
            float4 _Tint, _Add;
            struct appdata { float4 vertex : POSITION; float4 uv : TEXCOORD0; float4 mul : TEXCOORD1; float4 c1 : TEXCOORD2; float4 add : TEXCOORD3; float4 dsp : TEXCOORD4; float4 uv1 : TEXCOORD5; };
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float4 mul : TEXCOORD1; float3 c1 : TEXCOORD2; float3 add : TEXCOORD3; float3 uv1 : TEXCOORD4; };
            v2f vert (appdata v)
            {
                v2f o;
                float4 vp = mul(UNITY_MATRIX_V, mul(unity_ObjectToWorld, float4(v.vertex.xyz, 1)));
                // the frame rows in view space: type 3 the view axes; types 1 / 2 from the view direction n (arcade space,
                // n = mirror of the Unity forward): yaw = atan2(-n.x, -n.z) (0 when |n.y| is 1), pitch = asin(n.y);
                // type 2 rows R0 = (cos y, 0, -sin y), R1 = (sin p sin y, cos p, sin p cos y), R2 = (cos p sin y, -sin p, cos p cos y);
                // type 1 R1 = (0, 1, 0), R2 = (sin y, 0, cos y); each mirrored to Unity (x negated), then into view space
                float3 F0 = float3(1, 0, 0), F1 = float3(0, 1, 0), F2 = float3(0, 0, 1);
                if (_BbType < 2.5)
                {
                    float3 f = -UNITY_MATRIX_V[2].xyz;
                    float3 n = normalize(float3(-f.x, f.y, f.z));
                    float yw = abs(abs(n.y) - 1) < 1e-7 ? 0 : atan2(-n.x, -n.z);
                    float sy = sin(yw), cy = cos(yw), sp = 0, cp = 1;
                    if (_BbType > 1.5) { float pt = asin(clamp(n.y, -1, 1)); sp = sin(pt); cp = cos(pt); }
                    float3x3 V3 = (float3x3)UNITY_MATRIX_V;
                    F0 = mul(V3, float3(-cy, 0, -sy));
                    F1 = mul(V3, float3(-sp * sy, cp, sp * cy));
                    F2 = mul(V3, float3(-cp * sy, -sp, cp * cy));
                }
                vp.xyz += (F0 * v.uv.z + F1 * v.uv.w) * _Billboard;
                if (_BbPlane > 0.5) vp.xyz += F0 * v.dsp.x + F1 * v.dsp.y + F2 * v.dsp.z;
                if (_Stretch > 0.5)
                {
                    // renderer 4 (38e160 type 4): the direction in the billboard frame, d normalised (3D), across =
                    // normalize(d.y, -d.x); corner = along * d + across * that, in the frame
                    float3 du = mul((float3x3)UNITY_MATRIX_V, mul((float3x3)unity_ObjectToWorld, v.dsp.xyz));
                    float3 a = float3(dot(du, F0), dot(du, F1), dot(du, F2));
                    float l = length(a); a = l > 0 ? a / l : float3(0, 0, 0);
                    float2 pp = float2(a.y, -a.x); float pl = length(pp); pp = pl > 0 ? pp / pl : float2(0, 0);
                    float3 off = a * v.uv.w + float3(pp, 0) * v.uv.z;
                    vp.xyz += F0 * off.x + F1 * off.y + F2 * off.z;
                }
                o.pos = mul(UNITY_MATRIX_P, vp);
                o.uv = v.uv.xy;
                o.uv1 = v.uv1.xyz;
                o.mul = v.mul * _Tint;
                o.c1 = v.c1.rgb * _Tint.rgb;
                o.add = v.add.rgb + _Add.rgb;
                return o;
            }
            float4 Shade (v2f i)
            {
                float4 t = tex2D(_MainTex, i.uv);
                if (_Model > 0.5)
                {
                    // renderer 5 (wings): the model material program, live capture (efx_port/hook, arcfxm.dll MDRW):
                    // c = saturate(tex * COLOR * vModifierColor); rgb = (c.rgb + vEmissionColor.rgb) * vEmissionColor.w;
                    // a = c.a; alpha test vAtest. Vertex colour of the wing model is white; vModifierColor = _Tint,
                    // vEmissionColor = _Add (38f3a0).
                    float4 c = saturate(t * _Tint);
                    if (_ARef >= 0) clip((int)(c.a * 255.5) > (int)_ARef ? 1 : -1);
                    return float4((c.rgb + _Add.rgb) * _Add.w, c.a);
                }
                // texture layer 1 (the two-texture variant of the program, hook st104_1090001_d PS id 0x12000181, efx_more/NOTES.md
                // 8): t1 = tex1(TEXCOORD0.zw); t1.a *= saturate(luma(t1.rgb) + ext[3].x); w = t1.a * amount (TEXCOORD5.x); switch
                // exti0.y: 1 t0 + t1 w, 2 t0 - t1 w, 3 t0 t1 amount, 4 lerp(t0, t1, amount) (alpha too), default lerp(t0, t1, w);
                // that replaces t in c = t * COLOR0, the (1 - t) COLOR1 term keeps t0
                float4 tc = t;
                if (_L1 > 0.5)
                {
                    float4 t1 = tex2D(_Tex1, i.uv1.xy);
                    t1.a *= saturate(dot(t1.rgb, float3(0.299, 0.587, 0.114)) + _L1Lum);
                    float w = t1.a * i.uv1.z;
                    if (_L1Mode > 0.5 && _L1Mode < 1.5) tc.rgb = t.rgb + t1.rgb * w;
                    else if (_L1Mode > 1.5 && _L1Mode < 2.5) tc.rgb = t.rgb - t1.rgb * w;
                    else if (_L1Mode > 2.5 && _L1Mode < 3.5) tc.rgb = t.rgb * t1.rgb * i.uv1.z;
                    else if (_L1Mode > 3.5 && _L1Mode < 5.5) tc = lerp(t, t1, i.uv1.z);
                    else tc.rgb = t.rgb * saturate(1 - i.uv1.z * t1.a) + t1.rgb * w;
                }
                float a = saturate(tc.a * i.mul.a);
                if (_ARef >= 0) clip((int)(a * 255.5) > (int)_ARef ? 1 : -1);
                float3 rgb = tc.rgb * i.mul.rgb + (1 - t.rgb) * i.c1 + i.add;
                // blend rows 4..6 draw with the _bm program (PS 0x12000284, hook fx_5340 PROG / DRAW, switch on cb0[8].x):
                // 4: rgb = 1 - (1 - rgb) * a, a = 1; 5 / 6: rgb *= COLOR0.a * packed.a, a = 1 - a
                if (_BlendMode > 3.5 && _BlendMode < 4.5) return float4(1 - (1 - rgb) * a, 1);
                if (_BlendMode > 4.5 && _BlendMode < 6.5) return float4(rgb * i.mul.a, 1 - a);
                return float4(rgb, a);
            }
        ENDCG
        Pass
        {
            Name "ARCEFX"
            Blend [_SrcBlend] [_DstBlend], [_SrcBlendA] [_DstBlendA]
            BlendOp [_BlendOp], [_BlendOpA]
            ZTest [_ZTest]
            ZWrite [_ZWrite]
            Cull [_Cull]
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float4 frag (v2f i) : SV_Target { return Shade(i); }
            ENDCG
        }
        // the arcade's output range without the arcade post chain (ArcSifLight.cginc ArcClampFrag): after each particle draw,
        // min(frame, 1) on the pixels it changed (same vertex program and alpha test; the source weight of its blend row > 0), so
        // overlapping particles end at most 1, as the arcade's 8-bit add5 target leaves them
        Pass
        {
            Name "ARCCLAMP"
            ZTest [_ZTest]
            ZWrite Off
            Cull [_Cull]
            BlendOp Min
            Blend One One
            ColorMask RGB
            CGPROGRAM
            #pragma vertex vertClamp
            #pragma fragment fragClamp
            float _SrcBlend;
            v2f vertClamp (appdata v) { v2f o = vert(v); o.pos = ArcClampSkip(o.pos); return o; }   // nothing drawn under the arcade post chain
            fixed4 fragClamp (v2f i) : SV_Target
            {
                float4 c = Shade(i);
                return ArcClampFrag(_SrcBlend, c.a, max(c.r, max(c.g, c.b)));
            }
            ENDCG
        }
    }
}
