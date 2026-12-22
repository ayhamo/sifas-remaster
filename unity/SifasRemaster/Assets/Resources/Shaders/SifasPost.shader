// Re-implementation of the game's trimmed Unity PostProcessing v1 stack (re/SPEC_lighting_post.md §3):
// Bloom (stock v1 math), Depth of Field (game v1 variant: reduced-image box pyramid, no bokeh), 3-slot "classic" flare,
// composited like the game's Uber shader: gamma->linear, DOF, bloom, flares, saturate, linear->sRGB (the conversions only
// under UNITY_COLORSPACE_GAMMA, set by OnPostRender 0x2CD1AEC when activeColorSpace != Linear; here _ColorSpaceGamma).
// The uber pass runs only when DOF/bloom/flare is active or on the first frame (PostFX.OnPostRender, 0x2CD1858).
Shader "Hidden/SifasMV/Post"
{
    Properties { _MainTex ("", 2D) = "black" {} }
    CGINCLUDE
    #include "UnityCG.cginc"
    sampler2D _MainTex; float4 _MainTex_TexelSize;
    sampler2D _BaseTex; float4 _BaseTex_TexelSize;
    sampler2D _BloomTex; float4 _BloomTex_TexelSize;
    sampler2D _DofTex; float4 _DofTex_TexelSize;
    sampler2D _SceneDepth;
    // _Curve must be float4: as float3 packed right after a float, the 4-component SetVector upload overwrote _Threshold
    // with _Curve.x on OpenGL (threshold 0.32 instead of 0.79 = bloom ~8x too strong).
    float4 _Curve; float _Threshold; float _SampleScale; float _PrefilterOffs; float _AntiFlicker, _FirstDown;
    float4 _Bloom_Settings;                 // x sampleScale, y intensity, z enabled
    float _Distance, _LensCoeff, _MaxCoC, _RcpMaxCoC, _DofOn;
    float _DofK;                            // CUSTOM Look > Depth of field strength: the blend weight x k (PostFX.DofK; 1 = the game)
    float _DofFarFull, _DofFarK;            // arcade camera far blur (PostFX.farFull/farK); _DofFarFull 0 = the game's lens model
    float _DofNearFull, _DofNearStart, _DofNearK;   // arcade camera near blur (PostFX.nearFull/nearStart/nearK); _DofNearK 0 = none
    float4 _Flare_Colors[3]; float4 _Flare_Centers[3]; float4 _Flare_Settings[3]; float _FlareOn[3];
    float _ColorSpaceGamma;                 // 1 = UNITY_COLORSPACE_GAMMA keyword on the uber material (0x2CD1B1C)
    float _RmHdr;                           // remaster: bloom pyramid in ARGBHalf (no RGBM) + highlight roll-off instead of clipping

    struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
    v2f vert(appdata_img v) { v2f o; o.pos = UnityObjectToClipPos(v.vertex); o.uv = v.texcoord; return o; }

    half3 ToLinear(half3 c) { return c * (c * (c * 0.305306011 + 0.682171111) + 0.012522878); }
    // pow base kept above 0 (pow(0, y) is exp2(y * -inf)); below 1e-4 the result is 0 either way
    half3 ToSRGB(half3 c) { c = max(c, 1e-4); return max(1.055 * pow(c, 0.416666667) - 0.055, 0); }
    // a NaN or negative texel of the scene (any shader can write one into the float target) would spread through the whole
    // bloom pyramid: comparisons with NaN are false, so it becomes 0; +inf is capped at the half range as before
    half3 SafeHdr(half3 c) { return c >= 0 ? min(c, 65504) : 0; }
    half Brightness(half3 c) { return max(max(c.r, c.g), c.b); }
    half3 Median(half3 a, half3 b, half3 c) { return a + b + c - min(min(a, b), c) - max(max(a, b), c); }
    // Game GLES3 Bloom/Uber (mobile): pyramid stored as RGBM in ARGB32. Encode: rgb/8, m = ceil(max(rgb, 1e-6)*255)/255.
    half4 EncodeHDR(float3 rgb)
    {
        if (_RmHdr > 0.5) return half4(min(rgb, 8.0), 1);   // RGBM caps at 8: keep the game's bloom energy, lose only the banding
        rgb *= 0.125;
        float m = max(max(rgb.r, rgb.g), max(rgb.b, 1e-6));
        m = ceil(m * 255.0) * 0.00392156886;
        return half4(rgb / m, m);
    }
    half3 T(sampler2D t, float2 uv) { half4 c = tex2D(t, uv); return _RmHdr > 0.5 ? c.rgb : c.rgb * c.a * 8.0; }   // DecodeHDR

    half3 Down4(sampler2D t, float2 uv, float2 ts)
    {
        float4 d = ts.xyxy * float4(-1, -1, 1, 1);
        return (T(t, uv + d.xy) + T(t, uv + d.zy) + T(t, uv + d.xw) + T(t, uv + d.zw)) * 0.25;
    }
    half3 Up9(sampler2D t, float2 uv, float2 ts, float scale)   // 9-tap tent
    {
        float4 d = ts.xyxy * float4(1, 1, -1, 0) * scale;
        half3 s = T(t, uv - d.xy) + T(t, uv - d.wy) * 2 + T(t, uv - d.zy)
                + T(t, uv + d.zw) * 2 + T(t, uv) * 4 + T(t, uv + d.xw) * 2
                + T(t, uv + d.zy) + T(t, uv + d.wy) * 2 + T(t, uv + d.xy);
        return s * (1.0 / 16);
    }

    // 0: bloom prefilter (scene is gamma-encoded LDR; work in linear like v1 with UNITY_COLORSPACE_GAMMA)
    half4 fragPrefilter(v2f i) : SV_Target
    {
        // game prefilter: tap at uv + texel * _PrefilterOffs, clamped to half range (HDR source);
        // ANTI_FLICKER variant: median of that tap and its 4 neighbours at +-1 texel
        float2 uv = i.uv + _MainTex_TexelSize.xy * _PrefilterOffs;
        half3 m = SafeHdr(tex2D(_MainTex, uv).rgb);
        if (_AntiFlicker > 0.5)
        {
            float3 d = _MainTex_TexelSize.xyx * float3(1, 1, 0);
            half3 s1 = SafeHdr(tex2D(_MainTex, uv - d.xz).rgb), s2 = SafeHdr(tex2D(_MainTex, uv + d.xz).rgb);
            half3 s3 = SafeHdr(tex2D(_MainTex, uv - d.zy).rgb), s4 = SafeHdr(tex2D(_MainTex, uv + d.zy).rgb);
            m = Median(Median(m, s1, s2), s3, s4);
        }
        m = ToLinear(m);
        half br = Brightness(m);
        half rq = clamp(br - _Curve.x, 0, _Curve.y);
        rq = _Curve.z * rq * rq;
        m *= max(rq, br - _Threshold) / max(br, 1e-5);
        return EncodeHDR(m);
    }
    // 1: bloom downsample. Game pass 1 (first level) has an ANTI_FLICKER variant: Karis average, weights 1/(Brightness+1)
    half4 fragDown(v2f i) : SV_Target
    {
        if (_AntiFlicker > 0.5 && _FirstDown > 0.5)
        {
            float4 d = _MainTex_TexelSize.xyxy * float4(-1, -1, 1, 1);
            half3 s1 = T(_MainTex, i.uv + d.xy), s2 = T(_MainTex, i.uv + d.zy);
            half3 s3 = T(_MainTex, i.uv + d.xw), s4 = T(_MainTex, i.uv + d.zw);
            half w1 = 1 / (Brightness(s1) + 1), w2 = 1 / (Brightness(s2) + 1), w3 = 1 / (Brightness(s3) + 1), w4 = 1 / (Brightness(s4) + 1);
            return EncodeHDR((s1 * w1 + s2 * w2 + s3 * w3 + s4 * w4) / (w1 + w2 + w3 + w4));
        }
        return EncodeHDR(Down4(_MainTex, i.uv, _MainTex_TexelSize.xy));
    }
    // 2: bloom upsample + combine with the matching downsample level
    half4 fragUp(v2f i) : SV_Target
    {
        return EncodeHDR(T(_BaseTex, i.uv) + Up9(_MainTex, i.uv, _MainTex_TexelSize.xy, _SampleScale));
    }
    // Per-pixel DOF blend weight (game DOF pass 8 and Uber): smoothstep of |CoC|; 333.33 = 1/0.003
    // Direct3D: a blit source can arrive upside down (_MainTex_TexelSize.y < 0, Unity's flipped render-texture case) while the
    // depth texture is not; the depth is then read at the flipped v (Unity's documented pattern). OpenGL: no change.
    float2 DepthUV(float2 uv)
    {
    #if UNITY_UV_STARTS_AT_TOP
        if (_MainTex_TexelSize.y < 0) uv.y = 1 - uv.y;
    #endif
        return uv;
    }
    half DofBlurWeight(float2 uv)
    {
        float d = LinearEyeDepth(tex2D(_SceneDepth, DepthUV(uv)).r);
        // arcade blur (the blend weight itself, strengths included): far 0 up to far start (_Distance), linear to _DofFarK at far
        // full; near (record 107) _DofNearK at near full and closer, linear to 0 at near start; the sides do not overlap (ll3
        // FUN_140304270 clamps near start < far start), the larger one counts
        if (_DofFarFull > 0)
        {
            half w = saturate((d - _Distance) / (_DofFarFull - _Distance)) * _DofFarK;
            if (_DofNearK > 0) w = max(w, saturate((_DofNearStart - d) / (_DofNearStart - _DofNearFull)) * _DofNearK);
            return w;
        }
        float coc = (d - _Distance) * _LensCoeff / (d + 1e-5);
        float n = saturate(coc * _RcpMaxCoC * 0.5 + 0.5);
        half x = saturate(abs(n - 0.5) * _MaxCoC * 333.333344);
        return x * x * (3 - 2 * x);
    }
    // tap weight of the "Before Blur" pass: the game's blend weight; with the arcade ramps every tap with any blur (behind far start,
    // in front of near start) counts
    // fully (the ramp weight there would darken the blurred image across the whole ramp, not only at foreground edges)
    half DofTapWeight(float2 uv) { half w = DofBlurWeight(uv); return _DofFarFull > 0 ? (w > 0 ? 1 : 0) : w; }
    // 3: game DOF pass 2 "Downsample and Prefilter": 4-tap box, gamma->linear, alpha passthrough
    half4 fragDofPrefilter(v2f i) : SV_Target
    {
        float4 o = _MainTex_TexelSize.xyxy * float4(-0.5, -0.5, 0.5, 0.5);
        half4 c = (tex2D(_MainTex, i.uv + o.xy) + tex2D(_MainTex, i.uv + o.zy)
                 + tex2D(_MainTex, i.uv + o.xw) + tex2D(_MainTex, i.uv + o.zw)) * 0.25;
        return half4(ToLinear(c.rgb), c.a);
    }
    // 4: game DOF pass 8 "Before Blur" (antiAura): each tap weighted by its own blur weight, alpha 1
    half4 fragDofBeforeBlur(v2f i) : SV_Target
    {
        float4 o = _MainTex_TexelSize.xyxy * float4(-0.5, -0.5, 0.5, 0.5);
        float2 u0 = i.uv + o.xy, u1 = i.uv + o.zy, u2 = i.uv + o.xw, u3 = i.uv + o.zw;
        half3 s = ToLinear(tex2D(_MainTex, u0).rgb) * DofTapWeight(u0) + ToLinear(tex2D(_MainTex, u1).rgb) * DofTapWeight(u1)
                + ToLinear(tex2D(_MainTex, u2).rgb) * DofTapWeight(u2) + ToLinear(tex2D(_MainTex, u3).rgb) * DofTapWeight(u3);
        return half4(s * 0.25, 1);
    }
    // 5: game DOF pass 7 "Postfilter": 4-tap box (used for both pyramid directions)
    half4 fragPost(v2f i) : SV_Target
    {
        float4 d = _MainTex_TexelSize.xyxy * float4(-0.5, -0.5, 0.5, 0.5);
        return (tex2D(_MainTex, i.uv + d.xy) + tex2D(_MainTex, i.uv + d.zy) + tex2D(_MainTex, i.uv + d.xw) + tex2D(_MainTex, i.uv + d.zw)) * 0.25;
    }
    // 7: TEST depth probe: r = eye depth of _SceneDepth, g = DOF blend weight, b = raw depth
    float4 fragDepthDbg(v2f i) : SV_Target { float r = tex2D(_SceneDepth, DepthUV(i.uv)).r; return float4(LinearEyeDepth(r), DofBlurWeight(i.uv), r, 1); }
    // 8: arcade stage only (PostFX with ArcStagePost on): the uber's DOF step alone, before the arcade diffusion (the arcade's
    // frame FUN_140119d70 runs bloom, DOF, diffusion in that order); out in the source's space, unclamped, pixels without blur as is
    float4 fragDofComp(v2f i) : SV_Target
    {
        float4 src = tex2D(_MainTex, i.uv);
        half w = DofBlurWeight(i.uv);
        [branch] if (_DofK != 1.0) w *= _DofK;
        if (w <= 0) return src;
        half3 col = _ColorSpaceGamma > 0.5 ? ToLinear(src.rgb) : src.rgb;
        col = lerp(col, tex2D(_DofTex, i.uv).rgb, w);
        return float4(_ColorSpaceGamma > 0.5 ? ToSRGB(col) : col, src.a);
    }
    // 6: uber composite
    half4 fragUber(v2f i) : SV_Target
    {
        half3 col = tex2D(_MainTex, i.uv).rgb;
        if (_ColorSpaceGamma > 0.5) col = ToLinear(col);
        if (_DofOn > 0.5)
        {
            half dw = DofBlurWeight(i.uv);
            [branch] if (_DofK != 1.0) dw *= _DofK;   // CUSTOM Depth of field strength
            col = lerp(col, tex2D(_DofTex, i.uv).rgb, dw);   // Uber DEPTH_OF_FIELD (arcade: strengths in the weight)
        }
        if (_Bloom_Settings.z > 0.5)
        {
            // game Uber: 4-tap box at +-0.5*sampleScale texels, * intensity * 0.25
            float4 d = _BloomTex_TexelSize.xyxy * float4(1, -1, -1, 1) * (_Bloom_Settings.x * 0.5);
            half3 b = T(_BloomTex, i.uv + d.zy) + T(_BloomTex, i.uv + d.xy)
                    + T(_BloomTex, i.uv + d.zw) + T(_BloomTex, i.uv + d.xw);
            col += b * (_Bloom_Settings.y * 0.25);
        }
        for (int k = 0; k < 3; k++)
        {
            if (_FlareOn[k] < 0.5) continue;
            float2 d = i.uv - _Flare_Centers[k].xy;
            d.x *= _Flare_Settings[k].w * (_ScreenParams.x / _ScreenParams.y - 1) + 1;
            d = pow(max(abs(d), 1e-5), _Flare_Settings[k].z);   // z = 1..6 (roundness), never 0
            // y = smoothness * 5 may be 0 (a hard-edged flare): outside the ellipse the base is 0 and pow(0, 0) is NaN on
            // the GPU (exp2(0 * -inf)); there the flare adds nothing, as for every y > 0
            half fb = 1 - min(dot(d, d), 1);
            half m = fb > 0 ? pow(fb, _Flare_Settings[k].y) * _Flare_Settings[k].x : 0;
            col += _Flare_Colors[k].rgb * m;
        }
        if (_RmHdr > 0.5)
        {
            // remaster: per-channel soft shoulder above 0.8 (linear); mid-tones untouched. Behaves like the game's clip
            // (hot cores still go towards white) but rolls off smoothly instead of a hard flat edge.
            const half k = 0.8;
            half3 o = col - k;
            col = col < k ? col : k + (1 - k) * (1 - exp(-o / (1 - k)));
        }
        col = saturate(col);
        return half4(_ColorSpaceGamma > 0.5 ? ToSRGB(col) : col, 1);
    }
    ENDCG
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass { CGPROGRAM
#pragma vertex vert
#pragma fragment fragPrefilter
ENDCG }
        Pass { CGPROGRAM
#pragma vertex vert
#pragma fragment fragDown
ENDCG }
        Pass { CGPROGRAM
#pragma vertex vert
#pragma fragment fragUp
ENDCG }
        Pass { CGPROGRAM
#pragma vertex vert
#pragma fragment fragDofPrefilter
ENDCG }
        Pass { CGPROGRAM
#pragma vertex vert
#pragma fragment fragDofBeforeBlur
#pragma target 3.0
ENDCG }
        Pass { CGPROGRAM
#pragma vertex vert
#pragma fragment fragPost
ENDCG }
        Pass { CGPROGRAM
#pragma vertex vert
#pragma fragment fragUber
#pragma target 3.0
ENDCG }
            Pass { CGPROGRAM
#pragma vertex vert
#pragma fragment fragDepthDbg
#pragma target 3.0
ENDCG }
            Pass { CGPROGRAM
#pragma vertex vert
#pragma fragment fragDofComp
#pragma target 3.0
ENDCG }
    }
}
