// The arcade's post chain for the arcade stage (switch -arcstage, ArcStagePost.cs, run by PostFX): ports of the ll3.exe built-in
// post programs (zlib ARC sh_custom.pac at file offset 0x6bd220; dumps by notes/arcade_stage/work/postsh.py):
//   0 luminance_diff  c x blightness.x x saturate((Y - blightness.y) / max(Y, 0.001)), Y = dot(c, (0.299, 0.587, 0.114)), a kept
//   1 downsample2     mean of 4 taps at (-1, -1), (+1, -1), (-1, +1), (+1, +1) source texels (rcpFrame of the PS: the source)
//   2 gaus_x_5        0.405405 c + 0.227027 (+-1.384615 texels) + 0.070270 (+-3.230769 texels), rcpFrame of the VS: the target
//   3 gaus_y_5        the same in y
//   4 add5            t1 + t2 + t3 + t4 + t0 (rgb), a of t0
//   5 diffusion_pass1 sum over i = -7..7 of tex(uv + i textureStep.x) w[|i|] / (1 + 2 sum w[1..7]), w[0] = 1; uv + 0.5 rcpFrame
//   6 diffusion_pass2 the same in y
//   7 diffusion_pass3 s = t0, b = t1 (blurred); g = pow(max(s, 0), p2.x); r = b + g - g b; r = r C + r (r - r C) (C =
//                     diffusionParam.rgb); out = s + p.w (max(s, r) - s); uv + 0.5 rcpFrame
//   8 dof_viewpos     sharp (1 - near - far) + blur (near + far), blur = downsample2 / gaus_x_5 / gaus_y_5 at width >> 2
// rcpFrame: the VS constant is 1 / the target size (FUN_140306470), the PS one 1 / the input size (FUN_1403063d0).
Shader "Hidden/SifasMV/ArcStagePost"
{
    Properties { _MainTex ("", 2D) = "black" {} }
    CGINCLUDE
    #include "UnityCG.cginc"
    sampler2D _MainTex, _L0, _L1, _L2, _L3, _Blur;
    float4 _MainTex_TexelSize;
    float4 _Bright;        // blightness
    float4 _TgtRcp;        // 1 / target size (the VS rcpFrame)
    float4 _Step;          // textureStep
    float4 _W[8];          // weightTable (x)
    float4 _DP, _DP2;      // diffusionParam, diffusionParam2
    float _AddCap;         // add5 capped at 1 over an LDR frame pixel (LightBloom, HDR target)
    float _BloomK;         // CUSTOM Look > Bloom strength: the levels' sum x k (ArcStagePost.BloomChain; 1 = the arcade)
    struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
    v2f vert(appdata_img v) { v2f o; o.pos = UnityObjectToClipPos(v.vertex); o.uv = v.texcoord.xy; return o; }
    // the arcade's + 0.5 rcpFrame is in D3D uv (v down); Unity's blit uv has v up, so the half texel is (+0.5, -0.5) here
    // (2026-12-01: numpy chain on the port's own scene dump: (+0.5, +0.5) put the diffusion 1 px off, mean 1.4-4.3 levels,
    // (+0.5, -0.5) 0.1 levels, as the same model against the arcade's own targets)
    v2f vertHalf(appdata_img v)
    {
        v2f o; o.pos = UnityObjectToClipPos(v.vertex);
        float sy = -0.5;
    #if UNITY_UV_STARTS_AT_TOP
        if (_MainTex_TexelSize.y < 0) sy = 0.5;
    #endif
        o.uv = v.texcoord.xy + _TgtRcp.xy * float2(0.5, sy);
        return o;
    }
    float4 fragLum(v2f i) : SV_Target
    {
        float4 c = tex2D(_MainTex, i.uv);
        float y = dot(c.rgb, float3(0.299, 0.587, 0.114));
        float k = saturate((y - _Bright.y) / max(y, 0.001));
        return float4(c.rgb * _Bright.x * k, c.a);
    }
    // CUSTOM (SifArcLights, SIFAS stages with Stage lights > Arcade): luminance_diff on the frame only where a stage light drew
    // its arcade emission (_LightTex: the lamps' added emission and the beams, drawn again into their own target), so the bloom
    // comes from the lights and not from the rest of the SIFAS frame (its own bloom handles that)
    sampler2D _LightTex;
    float4 fragLumMask(v2f i) : SV_Target
    {
        float4 c = tex2D(_MainTex, i.uv);
        float3 lt = tex2D(_LightTex, i.uv).rgb;
        float m = saturate(dot(lt, float3(0.299, 0.587, 0.114)));
        // 12-08: the lens / bulb faces are clipped to 1 in the frame (ArcSifLampMesh pass 0, the arcade's 8-bit frame after its
        // bloom) and keep their HDR in the light target: the bloom reads the larger of the two. The additive lights (LED discs,
        // shafts) add the same light to the frame, so there the frame is the larger and nothing changes
        c.rgb = max(c.rgb, lt);
        float y = dot(c.rgb, float3(0.299, 0.587, 0.114));
        float k = saturate((y - _Bright.y) / max(y, 0.001));
        return float4(c.rgb * _Bright.x * k * m, c.a);
    }
    float4 fragDown(v2f i) : SV_Target
    {
        float2 r = _MainTex_TexelSize.xy;
        float2 a = i.uv - r;
        return (tex2D(_MainTex, a + float2(2 * r.x, 0)) + tex2D(_MainTex, a + float2(0, 2 * r.y)) + tex2D(_MainTex, a)
            + tex2D(_MainTex, a + 2 * r)) * 0.25;
    }
    float4 Gaus(float2 uv, float2 d)
    {
        float4 c = (tex2D(_MainTex, uv - d * 1.384615) + tex2D(_MainTex, uv + d * 1.384615)) * 0.227027;
        c += tex2D(_MainTex, uv) * 0.405405;
        return c + (tex2D(_MainTex, uv - d * 3.230769) + tex2D(_MainTex, uv + d * 3.230769)) * 0.070270;
    }
    float4 fragGx(v2f i) : SV_Target { return Gaus(i.uv, float2(_TgtRcp.x, 0)); }
    float4 fragGy(v2f i) : SV_Target { return Gaus(i.uv, float2(0, _TgtRcp.y)); }
    float4 fragAdd(v2f i) : SV_Target
    {
        float3 s = tex2D(_L0, i.uv).rgb + tex2D(_L1, i.uv).rgb + tex2D(_L2, i.uv).rgb + tex2D(_L3, i.uv).rgb;
        [branch] if (_BloomK != 1.0) s *= _BloomK;
        float4 c = tex2D(_MainTex, i.uv);
        // CUSTOM (_AddCap 1: SifArcLights' LightBloom into an HDR target, 12-03 item G2): the arcade bloom adds as into its 8-bit
        // target, up to 1, while the SIFAS frame's own HDR stays for the SIFAS post: max(frame, min(frame + bloom, 1)). The plain
        // sum (the arcade never had a glow over 1) put the arcade glow round each LED disc over the SIFAS bloom threshold
        // (bg0002 / 10003 at 50 s: frame mean 66.5 / 90.0 / 102.0 against 54.1 / 71.8 / 83.6 with the cap, Game 38.6 / 50.8 /
        // 63.0); the 8-bit sum clamped the frame's own HDR too (bg0038's green lines)
        if (_AddCap > 0.5) return float4(max(c.rgb, min(s + c.rgb, 1.0)), c.a);
        return float4(s + c.rgb, c.a);
    }
    float4 Diff(float2 uv, float2 d)
    {
        float4 c = tex2D(_MainTex, uv);
        float n = 1;
        [unroll] for (int k = 1; k < 8; k++)
        {
            c += (tex2D(_MainTex, uv + d * k) + tex2D(_MainTex, uv - d * k)) * _W[k].x;
            n += 2 * _W[k].x;
        }
        return c / n;
    }
    float4 fragD1(v2f i) : SV_Target { return Diff(i.uv, float2(_Step.x, 0)); }
    float4 fragD2(v2f i) : SV_Target { return Diff(i.uv, float2(0, _Step.y)); }
    float4 fragD3(v2f i) : SV_Target
    {
        float4 b = tex2D(_Blur, i.uv), s = tex2D(_MainTex, i.uv);
        float4 g = float4(exp2(log2(max(s.rgb, 1e-5)) * _DP2.x), s.a);
        float4 r = b + g - g * b;
        r.rgb = r.rgb * _DP.rgb + r.rgb * (r.rgb - r.rgb * _DP.rgb);
        return s + _DP.w * (max(s, r) - s);
    }
    // 8 dof_viewpos (mode 1): rgb = sharp (1 - near - far) + blur (near + far) on the stored values, a = 1; near / far: the
    // linear ramps in planar eye depth (notes/arcade_decomp/DOF_FALLOFF.md; PostFX's clamped record distances)
    sampler2D _SceneDepth;
    float _Distance, _DofFarFull, _DofFarK, _DofNearFull, _DofNearStart, _DofNearK;
    // CUSTOM Look > Depth of field strength (PostFX.DofK): the blend weight x k (1 = the arcade's); _DofWeighted: SIFAS stage
    // (ArcStagePost.Dof weighted), the blur holds premultiplied background colour (rgb) and its weight (a), see fragDownW
    float _DofK, _DofWeighted;
    float2 DofUV(float2 uv)
    {
    #if UNITY_UV_STARTS_AT_TOP
        if (_MainTex_TexelSize.y < 0) uv.y = 1 - uv.y;   // a flipped blit source; the depth texture is not (SifasPost DepthUV)
    #endif
        return uv;
    }
    float DofNearFar(float2 duv)
    {
        float d = LinearEyeDepth(tex2D(_SceneDepth, duv).r);
        float far = saturate((d - _Distance) / (_DofFarFull - _Distance)) * _DofFarK;
        float near = _DofNearK > 0 ? saturate((_DofNearStart - d) / (_DofNearStart - _DofNearFull)) * _DofNearK : 0;
        return near + far;
    }
    float4 fragDof(v2f i) : SV_Target
    {
        float w = DofNearFar(DofUV(i.uv));
        float3 s = tex2D(_MainTex, i.uv).rgb;
        float4 b = tex2D(_Blur, i.uv);
        if (_DofWeighted > 0.5)
        {   // the background's own blur; where no blurred pixel lies near (b.a 0) the sharp pixel stays
            w *= saturate(b.a * 8.0);
            b.rgb /= max(b.a, 1e-4);
        }
        [branch] if (_DofK != 1.0) w *= _DofK;
        return float4(s * (1 - w) + b.rgb * w, 1);
    }
    // 10 CUSTOM (SIFAS stage under the arcade camera, ArcStagePost.Dof weighted): downsample2 with each tap weighted by whether it
    // is blurred at all (near / far ramp > 0), out (sum c w, sum w) / 4. The SIFAS game builds its DOF blur from the blurred
    // pixels only ("Before Blur", SifasPost pass 4, the clips' antiAura): the members in focus do not spread into the
    // background around them. The arcade blur took them in: a bright glow round every member edge on SIFAS stages, moving with
    // them (user 12-08). Premultiplied, so the gaus passes keep the weight and fragDof divides it out (no dark fringe).
    float4 fragDownW(v2f i) : SV_Target
    {
        float2 r = _MainTex_TexelSize.xy;
        float2 a = i.uv - r;
        float2 u0 = a + float2(2 * r.x, 0), u1 = a + float2(0, 2 * r.y), u2 = a, u3 = a + 2 * r;
        float w0 = DofNearFar(DofUV(u0)) > 0 ? 1 : 0, w1 = DofNearFar(DofUV(u1)) > 0 ? 1 : 0;
        float w2 = DofNearFar(DofUV(u2)) > 0 ? 1 : 0, w3 = DofNearFar(DofUV(u3)) > 0 ? 1 : 0;
        float3 c = tex2D(_MainTex, u0).rgb * w0 + tex2D(_MainTex, u1).rgb * w1 + tex2D(_MainTex, u2).rgb * w2 + tex2D(_MainTex, u3).rgb * w3;
        return float4(c, w0 + w1 + w2 + w3) * 0.25;
    }
    ENDCG
    SubShader
    {
        ZTest Always Cull Off ZWrite Off
        Pass { CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragLum
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragDown
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragGx
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragGy
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragAdd
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex vertHalf
            #pragma fragment fragD1
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex vertHalf
            #pragma fragment fragD2
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex vertHalf
            #pragma fragment fragD3
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragDof
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragLumMask
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragDownW
            ENDCG }
    }
}
