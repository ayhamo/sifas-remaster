// The two vPointLights slots (cb0[31..40]) of the members' programs (ll3model toon / plain / lightmap mode 2, fur_simple lit),
// shared by ArcMember.shader and ArcFur.shader. H1 (notes/overnight/agents_1208/trc.md item 6, live 20001 on st006, member
// receivers' whole cb0 hooked): the members take the stage's local lights in these slots with no group mask (the light query
// 0x107, as the stage programs: ArcStageSpots.cs), st006: lgt record 2 (group 1, point) at (0, 5, -8), near 7 / far 11, colour
// colB + (colA - colB) x dimmer. ArcStageModel fills _StL* (the lgt points, then the enabled scene spot lights) and sets
// _ArcPtOn when an arcade stage is built; a borrowed SIFAS stage has no lgt, no point light. Per slot (ll3model-00010001_10,
// 00210001_10, fur_simple-10001_10): L = P - p, d = |L| (arcade units), k = saturate(att.y max(d - P.w, 0)^att.x + att.z)
// x spot (cone.y > 0: saturate((-L.dir - cone.y) / (cone.x - cone.y))), D += C max(N.L, 0) k (no toon ramp, not x the
// lightmap, no shadow), S += pow(max(N.H, 1e-4), spec.w) spec.rgb C (N.L) k, H = normalize(L + V).
#ifndef ARC_POINT_INCLUDED
#define ARC_POINT_INCLUDED
float4 _StLPos0, _StLPos1, _StLCol0, _StLCol1, _StLAtt0, _StLAtt1, _StLDir0, _StLDir1, _StLCone0, _StLCone1;
float _StScale, _ArcPtOn;
void ArcPointOne(float4 P4, float4 C4, float4 att, float4 dir, float4 cone, float3 wp, float3 N, float3 V, float4 spec, float3 sc,
                 inout float3 D, inout float3 S)
{
    float3 Lv = P4.xyz - wp;
    float dl = max(length(Lv), 1e-6);
    float d = dl / max(_StScale, 1e-6);
    float3 L = Lv / dl;
    float3 C = C4.rgb * C4.w;
    float ndl = dot(N, L);
    float sp = pow(max(dot(N, normalize(L + V)), 0.0001), spec.w);
    float k = saturate(att.y * pow(max(d - P4.w, 1e-5), att.x) + att.z);
    if (cone.y > 0.0) k *= saturate((dot(-L, dir.xyz) - cone.y) / (cone.x - cone.y));
    D += C * max(ndl, 0.0) * k;
    S += sp * sc * C * max(ndl, 0.0) * k;
}
// both slots; sc = the specular colour the program uses (vSpecularParamFs.rgb, x the spec map where it has one)
void ArcPoints(float3 wp, float3 N, float3 V, float4 spec, float3 sc, inout float3 D, inout float3 S)
{
    if (_ArcPtOn < 0.5) return;
    ArcPointOne(_StLPos0, _StLCol0, _StLAtt0, _StLDir0, _StLCone0, wp, N, V, spec, sc, D, S);
    ArcPointOne(_StLPos1, _StLCol1, _StLAtt1, _StLDir1, _StLCone1, wp, N, V, spec, sc, D, S);
}
#endif
