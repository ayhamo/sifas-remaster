// The arcade's own lamp objects on SIFAS stages (SifArcLights.cs, setting Stage lights > Arcade / -arclights 1): the arcade lamp
// geometry (ArcSifLampAssets: lens disc, bulb, LED par front, bar light), placed by SifArcLights on each lit core of a SIFAS lamp
// sprite, in place of the sprite.
//   arcade  ll3model unlit (ArcStage.shader base path): out = tex x vcol x vModifierColor + 10 x vEmissionColor x mask.y (mask:
//           program 00000010 only), blend row 1 (ONE / ZERO), depth write, alpha test floor(a x 255.5) > aref where the material
//           has it. vEmissionColor of a lamp row = key x colour (motion.pac pid 10): _ArcEmis = 10 x key.
//   SIFAS   the colour of the sprite the lamp replaces, as its shader computes it without the sprite texture: _TintColor (x vertex
//           colour) x the palette (AS/Coloring: u from the uv1 colour id, v = -_Speed x time) or the flash mask cell (AS/FlashLight:
//           _TilingTex stepping by _Speed x time / _Length); the lamp unit's uv1 and vertex colour come in TEXCOORD1 / TEXCOORD2.
//           Its alpha is the sprite's intensity (SIFAS blend SrcAlpha / One): emission colour = C.rgb x C.a.
//   flat    (_ArcFlat, LED lights) rgb = C.rgb x C.a x level over the whole lamp front, soft rim, added (One / One); level = the sprite's
//           light spread over the discs, capped at the sprite's share of the SIFAS bloom (frag)
//   out     rgb = tex x vcol x _ArcMod + _ArcEmis x C.rgb x C.a x mask.y, blended over the frame with coverage
//           saturate(max(C.rgb) x C.a): an off SIFAS sprite shows nothing; depth test and write; in the sprite's place in the queue
//           (_ArcOpaque, the lens of an arcade moving-head fixture: coverage 1, 12-03)
// Pass 0: the frame. Pass 1: the same into SifArcLights' light target (no depth write: the camera's depth
// buffer is shared).
Shader "Hidden/SifasMV/ArcSifLampMesh"
{
    Properties
    {
        _ArcTex ("arcade colour map", 2D) = "white" {}
        _ArcMsk ("arcade mask (G: emission)", 2D) = "white" {}
        _ArcUseMsk ("mask program", Float) = 0
        _ArcMod ("vModifierColor", Vector) = (1, 1, 1, 1)
        _ArcATest ("alpha test", Float) = 0
        _ArcRef ("alpha ref", Float) = 127
        _ArcEmis ("10 x the arcade lamp emission key", Float) = 5.0196
        _PaletteTex ("Palette Texture", 2D) = "white" {}
        _ColorIdTex ("Color ID Texture", 2D) = "white" {}
        _TilingTex ("Mask Texture", 2D) = "white" {}
        _Shift ("Shift", Float) = 0
        _Speed ("Speed", Float) = 1
        _Length ("Length", Float) = 16
        _TintColor ("Tint Color", Color) = (1, 1, 1, 1)
        _ArcFlat ("flat lit face (LED lights, user 12-03)", Float) = 0
        _ArcOpaque ("the lens of an arcade fixture: coverage 1", Float) = 0
        _ArcSrc ("blend src", Float) = 5
        _ArcDst ("blend dst", Float) = 10
    }
    CGINCLUDE
    #include "UnityCG.cginc"
    sampler2D _ArcTex, _ArcMsk, _PaletteTex, _TilingTex, _ArcGlowTab, _ArcBgTex;
    float _ArcGlowRows, _ArcSifBloomThr, _ArcSifBloomKnee, _ArcLightPass, _ArcBgOn;
    float4 _ColorIdTex_ST, _TilingTex_ST, _TintColor, _ArcMod;
    float _Shift, _Speed, _SelfTime, _Length, _ArcEmis, _ArcUseMsk, _ArcATest, _ArcRef, _ArcFlat, _ArcOpaque;
    struct appdata
    {
        float4 vertex : POSITION;
        float4 color : COLOR;          // the arcade vertex colour
        float2 uv0 : TEXCOORD0;        // the arcade uv
        float2 uv1 : TEXCOORD1;        // the SIFAS sprite's uv1 at this lamp
        float4 scol : TEXCOORD2;       // the SIFAS sprite's vertex colour at this lamp
        float3 uv3 : TEXCOORD3;        // flat faces: area ratio, tail row, share (SifArcLights.GlowRow / StackedGroups)
    };
    struct v2f
    {
        float4 pos : SV_POSITION;
        float2 uv : TEXCOORD0;
        float2 u2 : TEXCOORD1;
        float4 col : TEXCOORD2;
        float4 acol : TEXCOORD3;
        float3 gl : TEXCOORD4;
        float4 sp : TEXCOORD5;
    };
    v2f vert (appdata v)
    {
        v2f o;
        o.pos = UnityObjectToClipPos(v.vertex);
        o.sp = ComputeScreenPos(o.pos);
        o.uv = v.uv0;
        o.gl = v.uv3;
        o.acol = v.color * _ArcMod;
        #if defined(_AUTO_PLAY_ON)
        float t = _Time.y;
        #else
        float t = _SelfTime;
        #endif
        o.u2 = 0;
        #if defined(_ARC_COLORING)
        // AS/Coloring/Transparent VS
        o.u2 = float2((floor((v.uv1.x * _ColorIdTex_ST.x + _ColorIdTex_ST.z) * 256.0) * 0.99609375 + _Shift + 0.5) * 0.00390625, -t * _Speed);
        #elif defined(_ARC_FLASH) && !defined(_FLASH_ALL_ON)
        // AS/FlashLight VS: the mask cell steps through _TilingTex by trunc(frac(speed t / length) x length)
        float x = _Speed * t / _Length;
        x = (x >= -x ? frac(abs(x)) : -frac(abs(x))) * _Length;
        x = trunc(x) / _TilingTex_ST.x;
        float fx = x >= -x ? frac(abs(x)) : -frac(abs(x));
        float row = (float)((int)x + 1);
        o.u2 = float2(trunc(fx * _TilingTex_ST.x) + v.uv1.x, _TilingTex_ST.y - row + v.uv1.y) / _TilingTex_ST.xy + _TilingTex_ST.zw;
        #endif
        o.col = _TintColor;
        #if defined(_VERTEX_COLOR_ON) && !defined(_ARC_FLASH)
        o.col *= v.scol;
        #endif
        return o;
    }
    // the SIFAS bloom prefilter's share of a frame colour v (SifasPost: ToLinear, Brightness, the soft knee)
    float BloomW(float3 v)
    {
        v = max(v, 0.0);
        float3 l = v * (v * (v * 0.305306011 + 0.682171111) + 0.012522878);
        float br = max(l.r, max(l.g, l.b)), k = _ArcSifBloomKnee, thr = _ArcSifBloomThr;
        float rq = clamp(br - thr + k, 0.0, 2.0 * k);
        return max(rq * rq * 0.25 / max(k, 1e-5), br - thr);
    }
    // ToLinear's inverse (Newton from the 2.2 power; the cubic rises steadily for v >= 0)
    float FromLinear(float l)
    {
        float v = pow(max(l, 1e-6), 1.0 / 2.2);
        for (int n = 0; n < 4; n++)
            v -= (v * (v * (v * 0.305306011 + 0.682171111) + 0.012522878) - l) / (v * (v * 0.915918033 + 1.364342222) + 0.012522878);
        return max(v, 0.0);
    }
    float4 frag (v2f i) : SV_Target
    {
        float4 c = i.col;
        #if defined(_ARC_COLORING)
        c *= tex2D(_PaletteTex, i.u2);
        #elif defined(_ARC_FLASH) && !defined(_FLASH_ALL_ON)
        c *= tex2D(_TilingTex, i.u2);
        #endif
        // CUSTOM flat lit face (LED lights, user 12-03 "flat them and let them over the whole hole"): a disc over the lamp socket
        // (ArcSifLampAssets.FlatDisc, uv.x = radius 0 .. 1), lit evenly in the SIFAS colour, added to the frame (blend One / One,
        // set by SifArcLights) like the SIFAS sprite it replaces: never darker than the frame, an off sprite adds nothing.
        // Level: the SIFAS sprite's own light spread flat, C x the sprite texture's mean over its glow (uv.y, SifArcLights.GlowScale:
        // the disc covers that glow, so the same light over the same area). Before (12-03 morning) the arcade emission
        // (_ArcEmis x C, peak capped at 1.25) turned every disc white once the blooms ran over it (bg0003 at 95 s: SIFAS core
        // (237, 182, 255), disc (255, 255, 255); 11001 pillar lamps white instead of cyan). Soft rim: the outer 20 %.
        // CUSTOM (12-03 item G2): no more for the SIFAS bloom than the sprite gives it. The sprite adds m x s per pixel (m =
        // max(C.rgb) x C.a, s its texture), the bloom prefilter keeps what lies over its threshold thr (PostFX, _ArcSifBloomThr):
        // the sprite rect x m x T(thr / m), T the tail table (SifArcLights.GlowRow); the discs give cover x (m L - thr), so
        // L <= thr / m + rect / cover x T(thr / m). Item F's level was set while the frame was clamped at 1 before the SIFAS post;
        // unclamped, a disc next to the camera bloomed into a frame-wide haze (bg0002 / 10003 and bg0023 / 10036 at 50 s).
        // The level itself: the sprite's light over its rect spread over the discs, rect / cover x T(0) (T(0) = the mean).
        if (_ArcFlat > 0.5)
        {
            float lvl = i.uv.y;
            float m = max(c.r, max(c.g, c.b)) * c.a;
            if (_ArcGlowRows > 0.5)
            {
                // a stack of quads over one lamp (StackedGroups): the table of their summed light, its range in .g, and this
                // disc's share (gl.z) of the stack's cap
                float rv = (i.gl.y + 0.5) / _ArcGlowRows;
                float2 t0 = tex2Dlod(_ArcGlowTab, float4(0.5 / 64.0, rv, 0, 0)).rg;   // r: T(0) = the sprite's mean, g: the range
                // the sprite's whole light (rect x m x mean), not only its glow's: item F's level (uv.y, the mean over the glow)
                // gave the discs 12 744 of the sprite's 27 054 on bg0002 at 50 s (-arcstagepostdump scene, max channel), the glow
                // holding about half; drawn twice (pass 1, see there) it had matched by chance
                lvl = i.gl.z * i.gl.x * t0.r;
                if (m > 1e-4)
                {
                    // What the bloom keeps of a pixel (SifasPost fragPrefilter, the game's): br = Brightness(ToLinear(v)) of the
                    // frame v, w(br) = max(clamp(br - thr + k, 0, 2k)^2 / 4k, br - thr) (thr, k: PostFX's linear threshold and
                    // knee). Under the lamp v = b + C x s: the frame (b, SifArcLights' copy before the transparent queue) plus the
                    // sprite (C = c.rgb x c.a, s its texture). The sprite's rect hands the bloom rect x G, G = the mean of w over
                    // its samples (the table's histogram .b), the discs cover x w(b + C L) (L flat); with the frame's own w(b)
                    // off both: w(b + C L) <= w(b) + rect / cover x (G - w(b)), solved for L through w's and ToLinear's inverses.
                    // bg0023 / 10036 at 50 s (thr 1.2 -> 1.49 linear, knee 0.45, b ~0.25 under the discs): capped against
                    // max(s - thr / m, 0) alone the discs sat in the knee and handed the prefilter 1.6 x the sprites' light
                    // (-bloomtrace pre mean over the frame without LEDs: 0.0224 against 0.0135).
                    float3 bg = _ArcBgOn > 0.5 ? tex2Dlod(_ArcBgTex, float4(i.sp.xy / i.sp.w, 0, 0)).rgb : 0.0;
                    float3 C = c.rgb * c.a;
                    float wb = BloomW(bg), G = 0.0;
                    for (int j = 0; j < 64; j++)
                    {
                        float p = tex2Dlod(_ArcGlowTab, float4((j + 0.5) / 64.0, rv, 0, 0)).b;
                        G += p * BloomW(bg + C * (t0.g * j / 63.0));
                    }
                    float tgt = wb + i.gl.x * max(G - wb, 0.0), k = _ArcSifBloomKnee, thr = _ArcSifBloomThr;
                    float br = tgt <= k ? thr - k + 2.0 * sqrt(k * tgt) : thr + tgt;   // w's inverse
                    float v = FromLinear(br);
                    float3 Lc = (v - bg) / max(C, 1e-5);
                    float Ls = min(Lc.r, min(Lc.g, Lc.b));   // the first channel to reach v
                    lvl = min(lvl, i.gl.z * max(Ls, 0.0));
                }
            }
            float3 e = c.rgb * c.a * lvl * _ArcEmis;   // _ArcEmis: 1 (SifArcLights LampMat)
            return float4(e * (1.0 - smoothstep(0.8, 1.0, i.uv.x)), 1);
        }
        float4 b = tex2D(_ArcTex, i.uv) * i.acol;
        if (_ArcATest > 0.5 && !(floor(saturate(b.a) * 255.5) > _ArcRef)) discard;
        float mk = _ArcUseMsk > 0.5 ? tex2D(_ArcMsk, i.uv).y : 1.0;
        // the lamp is there as much as the SIFAS sprite it replaces is lit: coverage saturate(max(C.rgb) x C.a), the arcade program as
        // the colour (night A 12-02: drawn opaque, an off or dark sprite left the grey lens / bulb body hanging in the air, 10005 at
        // 107 s; an additive draw summed the overlapping lamps of a row into a white-out, so the depth test and write stay)
        // the lens of an arcade fixture (SifArcLights.DrawFixtures): the arcade head's glass is always there, lit or not
        float3 col = b.rgb + _ArcEmis * c.rgb * c.a * mk;
        // CUSTOM (12-08, the lens / bulb double bloom: red_lamps_glow / spot_lamp_glow, a white lamp face inside two halos): the
        // arcade blooms this +5.02 face once (luminance_diff -> add5) and then stores the frame in its 8-bit target, so nothing after
        // its bloom sees more than 1 (ArcStagePost fragAdd, _AddCap). Here the frame went on to the SIFAS post in HDR and the SIFAS
        // bloom took the face a second time. The frame's copy (pass 0) is clipped to 1 as the arcade's target clips it; the light
        // target (pass 1, SifArcLights' cb) keeps the HDR face, and LightBloom's luminance_diff reads max(frame, light target)
        // (ArcStagePost fragLumMask), so the arcade bloom is the same as before. On screen the face clips at 1 either way.
        if (_ArcLightPass < 0.5) col = min(col, 1.0);
        return float4(col, _ArcOpaque > 0.5 ? 1.0 : saturate(max(c.r, max(c.g, c.b)) * c.a));
    }
    float4 fragLight (v2f i) : SV_Target
    {
        if (_ArcLightPass < 0.5) discard;   // the camera's own draw of pass 1 (see the pass)
        return frag(i);
    }
    ENDCG
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" "IgnoreProjector"="True" }
        Pass
        {
            Blend [_ArcSrc] [_ArcDst]
            ZTest LEqual
            ZWrite On
            Cull Off
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #pragma multi_compile _ARC_GENERAL _ARC_COLORING _ARC_FLASH
            #pragma multi_compile __ _VERTEX_COLOR_ON
            #pragma multi_compile __ _AUTO_PLAY_ON
            #pragma multi_compile __ _FLASH_ALL_ON
            ENDCG
        }
        // pass 1: the light target only (SifArcLights cb.DrawMesh, pass index 1, between its _ArcLightPass 1 and 0). Graphics.DrawMesh
        // draws every pass, so this one landed in the frame too, after pass 0: every lamp blended twice there (12-03 item G2,
        // bg0002 / 10003 at 50 s, -arcstagepostdump scene: the LED discs' peak 2.125 = 2 passes x 2 stacked discs x level 0.558 x
        // m 0.945; 1.062 with this pass out of the frame). A LightMode tag kept it out of the cb's draw as well (light target empty).
        Pass
        {
            Blend [_ArcSrc] [_ArcDst]
            ZTest LEqual
            ZWrite Off
            Cull Off
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragLight
            #pragma target 3.0
            #pragma multi_compile _ARC_GENERAL _ARC_COLORING _ARC_FLASH
            #pragma multi_compile __ _VERTEX_COLOR_ON
            #pragma multi_compile __ _AUTO_PLAY_ON
            #pragma multi_compile __ _FLASH_ALL_ON
            ENDCG
        }
    }
}
