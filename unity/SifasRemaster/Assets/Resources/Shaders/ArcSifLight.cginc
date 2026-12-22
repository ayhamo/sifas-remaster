// The SIFAS member light on arcade-shaded outfits (ArcMember, ArcFur, ArcOutline; player-only, user 2026-11-30: the arcade
// shading lights the outfit with the arcade stage lights only, so on dark stages such as Snow halation it stayed bright while
// the SIFAS head beside it was dimmed by the MV's member light). The values are the member's own SIFAS material values
// (LiveEffects: base light, MemberAmbient, Rimlight tracks; ArcDance.RimFix under the arcade camera), copied every frame by
// ArcShade.SifLight. The steps are AS/Member's fragment program after its texture fetch
// (ShadersD3DInc/Hidden_AS_Member_Main/f_839a016800bd.hlsl):
//   c = lerp(c, _AmbientColor.rgb, _AmbientColor.a); c = lerp(c, c * _TintColor.rgb, _TintColor.a);
//   out = max(c + rim * _RimlightColor.rgb, 0), rim = pow(1 - saturate(dot(v', n)), _RimglightPower) * mask.x * _RimlightColor.a * _RimglightIntensity
// with n the view-space normal and v' = normalize(view-space (camera - vertex) - _RimlightDirection) (v_cd7179db8efe.hlsl:29-55).
// Mask: white, the arcade parts' rim mask (ArcHd -archdrim, RimNeutral). With the neutral member light (LiveEffects.ResetMember:
// ambient alpha 0, tint white, rim intensity 0) the colour is unchanged. Own property names, so that LiveEffects' fallback
// material scan and ArcDance.RimFix (both look for _RimglightIntensity) never write these materials themselves.
float4 _SifAmb, _SifTint, _SifRimC, _SifRimP, _SifRimDir;   // _SifRimP: x intensity, y power

// The arcade's output range (ARCCLAMP passes of ArcMember, ArcFur, ArcEfx). The arcade programs write values above 1 (specular
// x 10, costume effects x 5: ArcEfx TC6.a) into its RGBA16F scene; its post chain is the only reader: bloom from the excess
// over luminance 1 (0.6 saturate((Y - 1.001) / Y)), then add5 into a B8G8R8A8_UNORM target, so on screen every arcade pixel
// ends at most 1 (notes/arcade_stage/README.md "Post", hooked on 1430). With the arcade stage that chain runs (ArcStagePost,
// _ArcHdr = 1, PostFX.OnPreRender) and the values stay. On a SIFAS stage the frame goes to the SIFAS bloom instead (threshold
// 0.75..1.0, intensity up to 3, made for member materials that stay within 0..1), which turned the arcade's highlights and
// effects into large glows (11-30 report: Cyber Girl wrists / ankles, gold beads). There each arcade draw is followed by its
// ARCCLAMP pass: min(frame, 1) on the pixels the draw covered (BlendOp Min with 1), i.e. the arcade's 8-bit clamp of the
// composite, applied before the SIFAS post; the halo then comes from the SIFAS bloom of those pixels as for its own members.
float _ArcHdr;   // global: 1 = the arcade post chain reads this frame (ArcStagePost.On), 0 = clamp
// ARCCLAMP vertex programs end with this (user 12-09 audit, frame.md item 4): with the arcade post chain on, every fragment of
// the pass is discarded anyway (ArcClampFrag), so the vertices go behind the near plane at one point and nothing is rasterised:
// the same picture without the second fill of every arcade mesh
float4 ArcClampSkip(float4 pos) { return _ArcHdr > 0.5 ? float4(0, 0, -2, 1) : pos; }

// a: the fragment's alpha, contrib: its colour weight for blend factor One. Covered = the draw changes the pixel: SrcAlpha (5)
// with a > 0, One (1) with contrib > 0, any other source factor always.
fixed4 ArcClampFrag(float srcBlend, float a, float contrib)
{
    if (_ArcHdr > 0.5) discard;
    if (abs(srcBlend - 5.0) < 0.5 && a <= 0.0) discard;
    if (abs(srcBlend - 1.0) < 0.5 && contrib <= 0.0) discard;
    return fixed4(1, 1, 1, 1);
}

float3 SifLight(float3 c, float3 wp, float3 nWorld, bool rim)
{
    c = lerp(c, _SifAmb.rgb, _SifAmb.a);
    c = lerp(c, c * _SifTint.rgb, _SifTint.a);
    if (rim)
    {
        float3 n = mul((float3x3)UNITY_MATRIX_V, nWorld);
        float3 e = mul((float3x3)UNITY_MATRIX_V, _WorldSpaceCameraPos - wp);
        float3 v = normalize(e - _SifRimDir.xyz);
        float r = exp2(log2(max(1.0 - saturate(dot(v, n)), 1e-5)) * _SifRimP.y) * _SifRimC.a * _SifRimP.x;
        c += r * _SifRimC.rgb;
    }
    return max(c, 0.0);
}
