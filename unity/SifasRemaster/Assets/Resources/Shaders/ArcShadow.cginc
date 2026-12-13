// The arcade's member shadow lookup, shared by the receivers (ArcStage.shader, ArcMember.shader, ArcFur.shader; ArcShadow.cs
// fills the map; notes/arcade_coverage/st006/NOTES.md "Shadows"). Every receiving program (ll3model *_18 / *_118 / *_218,
// the members' toon / mode-2 programs, fur_simple-10001_18) runs the same code:
//   uv = (p x mWLVPB).xy / w (B: x 0.5 + 0.5 + 0.5/6144, y -0.5 + 0.5 + 0.5/3072, D3D rows), d = saturate(z / w) -
//   vShadowParam.y (0.001); 16 taps from uv - 1.5 vShadowParam.z (1/3072) at steps of 1/3072 in u and v, each a BILINEAR sample
//   of (depth, caster id) (s7 MIN_MAG_MIP_LINEAR, BORDER 1); a tap counts 1 when (id <= 0.5 or |id - sShadowCastId| > 0.5) and
//   depth >= d, and 1 when the id is the receiver's own (no self shadow); shadow = count / 16. It multiplies directional light 0
//   only (its diffuse and its specular). The stage draws with sShadowCastId 0.
// Texel row R of _ArcShMap is the arcade's row R on both APIs (ArcShadowCast.shader).
#ifndef ARC_SHADOW_INCLUDED
#define ARC_SHADOW_INCLUDED
// CUSTOM Look > Shadow quality (_ArcShQ, ArcShadow.cs): 0 Game = the arcade's lookup below; 1 High / 2 Ultra = ArcShadowPcf, a
// percentage-closer filter that compares each texel's own depth and weights the results bilinearly, N x N taps one texel
// apart (High 4, Ultra 6): (N + 1)^2 loads (25 / 49; the arcade's 16 bilinear taps load 64). Same bias, border and caster id
// rule as the arcade's.
Texture2D<float2> _ArcShMap; float4x4 _ArcShVP; float _ArcShOn, _ArcShQ;
float2 ArcShTex(int2 p)
{
    if (p.x < 0 || p.y < 0 || p.x >= 6144 || p.y >= 3072) return float2(1.0, 1.0);   // BORDER colour (1, 1, 1, 1)
    return _ArcShMap.Load(int3(p, 0));
}
float ArcShLit(int2 p, float d, float castId)
{
    float2 s = ArcShTex(p);
    return (s.y <= 0.5 || abs(s.y - castId) > 0.5) ? (s.x >= d ? 1.0 : 0.0) : 1.0;
}
// t: the receiver in texel units (texel k's centre at k: the caster's texel under the receiver, without the arcade's D3D9-era
// half-texel shift); n x n taps one texel apart, centred on t: (n + 1)^2 texels, weights 1 - f / 1 / f per axis (called with a
// literal n: unrolled after inlining)
float ArcShPcfN(float2 t, float d, float castId, int n)
{
    float2 b = t - (n - 1) * 0.5; float2 p0 = floor(b), f = b - p0; int2 ip = (int2)p0;
    float lit = 0;
    [unroll] for (int y = 0; y <= n; y++)
    {
        float row = 0;
        [unroll] for (int x = 0; x <= n; x++)
            row += (x == 0 ? 1.0 - f.x : (x == n ? f.x : 1.0)) * ArcShLit(ip + int2(x, y), d, castId);
        lit += (y == 0 ? 1.0 - f.y : (y == n ? f.y : 1.0)) * row;
    }
    return lit / (n * n);
}
float ArcShadowPcf(float4 c, float castId)
{
    float2 t = float2(c.x / c.w * 0.5 + 0.5, c.y / c.w * -0.5 + 0.5) * float2(6144.0, 3072.0) - 0.5;
    float d = saturate(c.z / c.w) - 0.001;
    float lit;
    [branch] if (_ArcShQ > 1.5) lit = ArcShPcfN(t, d, castId, 6);   // (HLSL's ?: would run both)
    else lit = ArcShPcfN(t, d, castId, 4);
    return lit;
}
float ArcShadow(float3 wp, float castId)
{
    if (_ArcShOn < 0.5) return 1.0;
    float4 c = mul(_ArcShVP, float4(wp, 1.0));
    [branch] if (_ArcShQ > 0.5) return ArcShadowPcf(c, castId);
    float2 uv = float2(c.x / c.w * 0.5 + 0.5 + 0.5 / 6144.0, c.y / c.w * -0.5 + 0.5 + 0.5 / 3072.0);
    float d = saturate(c.z / c.w) - 0.001;
    float st = 1.0 / 3072.0; uv -= 1.5 * st;
    float lit = 0;
    [unroll] for (int y = 0; y < 4; y++)
    [unroll] for (int x = 0; x < 4; x++)
    {
        float2 t = (uv + float2(x, y) * st) * float2(6144.0, 3072.0) - 0.5;
        int2 p = (int2)floor(t); float2 f = t - floor(t);
        float2 s = lerp(lerp(ArcShTex(p), ArcShTex(p + int2(1, 0)), f.x), lerp(ArcShTex(p + int2(0, 1)), ArcShTex(p + int2(1, 1)), f.x), f.y);
        bool other = s.y <= 0.5 || abs(s.y - castId) > 0.5;
        lit += other ? (s.x >= d ? 1.0 : 0.0) : 1.0;
    }
    return lit / 16.0;
}
#endif
