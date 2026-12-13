// The arcade's model outline (ll3.exe bl::gfx::ModelOutlineRenderer, mode 2 = program set "outline_3" in outline.pac), for arcade
// outfit meshes (ArcHd). Port of the outline_3 vertex program (DXBC, $Globals mW / mWV / mWVP / vLineParam3 /
// vLineParam3_2 / vLineColor) and pixel program (vModifierColor / vDitherParam), and of the renderer's draw state
// (round3/outline_fix.md):
//  - the vertex moves along its model normal, scaled so the move is W "pixels" on screen (the normal's NDC length times
//    |vLineParam3.xy|), at most one normal length; W = vLineParam3.z * lerp(vLineParam3_2.y, 1, pow(clamp(vLineParam3.w / depth, 0, 1),
//    vLineParam3_2.x)); the move is weighted by the vertex colour alpha (vLineColor.w = 0); no depth bias.
//  - colour = the arcade vertex colour rgb, alpha = the distance factor; blended SrcAlpha / InvSrcAlpha, depth test LessEqual
//    with depth write, culling inverted against the material's (back-face materials: front faces culled).
//  - draw order: right after the member's own meshes, before the stage behind her (ArcHd sets the member material's queue;
//    the arcade draws it the same way, front to back in its opaque layer 8: trace in ArcHd.Build, 2026-11-30).
//  - no fog: the variant key's fog bit (4) is RenderDev byte +0x85c (key builder FUN_140366c00, state +0x834), which the
//    renderer's draw FUN_1402fd2f0 sets through slot 0x98 from its own byte +0xe8, 0 from the ctor FUN_1402fcd60 and never
//    written again; a hooked 90001 live on st004 (stage fog on) drew every outline with key 0x40000 (notes/overnight/agents_1208/outol.md).
//  - the depth in the width factor is in arcade units: Unity view depth x _ArcLineDepth (1 / the girl's world scale).
// The arcade vertex colour (u8x4, ArcadeOutfits/<outfit>/vcol.bin) comes in TEXCOORD3. Per-frame constants: _ArcLineParam
// (vLineParam3: 960, 540, 2, 1.5 / tan(vertical fov)) set by ArcHd before each camera renders.
Shader "Hidden/SifasMV/ArcOutline"
{
    Properties
    {
        _ArcLineParam2 ("vLineParam3_2", Vector) = (0.5, 0.2, 1, 1)
        _ArcLineColor ("vLineColor", Vector) = (0, 0, 0, 0)
        _ArcLineDepth ("view depth to arcade units (1 / the girl's world scale, ArcHd.ArcLineCam)", Float) = 1
        _SifAmb ("SIFAS member ambient", Color) = (1, 1, 1, 0)
        _SifTint ("SIFAS member tint", Color) = (1, 1, 1, 1)
        _SifRimC ("SIFAS member rim colour", Color) = (0, 0, 0, 0)
        _SifRimP ("SIFAS member rim intensity, power", Vector) = (0, 1, 0, 0)
        _SifRimDir ("SIFAS member rim direction", Vector) = (0, 0, 0, 0)
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" }
        Pass
        {
            Name "ARCOUTLINE"
            Cull Front
            ZTest LEqual
            ZWrite On
            Blend SrcAlpha OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            #include "ArcSifLight.cginc"
            float4 _ArcLineParam;    // vLineParam3 (global)
            float4 _ArcLineParam2;   // vLineParam3_2
            float4 _ArcLineColor;    // vLineColor
            float _ArcLineDepth;     // 1 / the girl's world scale: the view depth in arcade units, as the arcade's mWV gives it
            struct appdata { float4 vertex : POSITION; float3 normal : NORMAL; float4 acol : TEXCOORD3; };
            struct v2f { float4 pos : SV_POSITION; float4 col : COLOR; };
            v2f vert (appdata v)
            {
                v2f o;
                float3 p = v.vertex.xyz;
                // width weight: lerp(1, lerp(alpha, 1, vLineColor.w), vLineParam3_2.w)
                float wgt = lerp(1.0, lerp(v.acol.a, 1.0, _ArcLineColor.w), _ArcLineParam2.w);
                float4 cq = UnityObjectToClipPos(float4(p + v.normal * _ArcLineParam2.z, 1));
                float4 cp = UnityObjectToClipPos(float4(p, 1));
                bool okq = abs(cq.w) > 1e-4, okp = abs(cp.w) > 1e-4;
                float2 d = cp.xy / cp.w - cq.xy / cq.w;
                float L = length(length(d) * _ArcLineParam.xy);
                float vz = UnityObjectToViewPos(p).z * _ArcLineDepth;
                float s = pow(saturate(-_ArcLineParam.w / vz), _ArcLineParam2.x);
                float f = lerp(_ArcLineParam2.y, 1.0, s);
                float W = f * _ArcLineParam.z;
                float k = W < L ? W / L : 1.0;
                float4 c2 = UnityObjectToClipPos(float4(p + v.normal * _ArcLineParam2.z * k * wgt, 1));
                bool ok = okp && okq && abs(vz) > 1e-4;
                o.pos = ok ? c2 : cp;
                o.col = float4(lerp(v.acol.rgb, _ArcLineColor.rgb, _ArcLineColor.w), ok ? f : 1.0);
                return o;
            }
            // outline_3 pixel program: the colour as is; its 4x4 dither discard against vModifierColor.w (fade) never fires at w = 1
            // + the SIFAS member light, ambient and tint only, as AS/Member's own outline (Hidden_AS_Member_Outline: no rim)
            fixed4 frag (v2f i) : SV_Target { return fixed4(SifLight(i.col.rgb, 0, 0, false), i.col.a); }
            ENDCG
        }
    }
}
