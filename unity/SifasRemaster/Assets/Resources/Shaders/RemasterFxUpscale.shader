// CUSTOM (user 2026-11-21, "photo 3 ... fix this non hd"; "the beams, they are also low effort low res"): the stage's light
// sprites and beams are phone textures (64-512 px, ETC2 crunched, bilinear). FxUpscale (MvPlayer) redraws each one once:
//   pass 1: deband / denoise at the source size into a half-float target. An edge-preserving (bilateral) 7x7 mean: texels
//           that differ by about the compression noise (1-3 levels in dark glows, ~4% in bright ones) are averaged, so the
//           crunch speckle and the 8-bit steps of the dim halos and beam tails become smooth ramps; real edges (the sparkle
//           rays, the LED dots, the beam streaks: tens of levels) get no weight across them and stay as they are.
//   pass 0: Catmull-Rom (bicubic) 2x / 4x resample of that, which keeps edges and dot patterns instead of the bilinear
//           stair-steps the render scale magnifies. Output clamped to the source range (Catmull-Rom overshoots).
// Half float keeps the smoothed ramps finer than 8 bits all the way into the HDR scene buffer (RGB111110Float).
Shader "Hidden/Remaster/FxUpscale"
{
    Properties { _MainTex ("Source", 2D) = "white" {} }
    SubShader
    {
        ZTest Always Cull Off ZWrite Off
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"
            sampler2D _MainTex; float4 _MainTex_TexelSize;
            // 9-tap Catmull-Rom from 4x4 texels using bilinear taps (Jorge Jimenez's formulation)
            float4 frag (v2f_img i) : SV_Target
            {
                float2 sp = i.uv * _MainTex_TexelSize.zw;
                float2 tc = floor(sp - 0.5) + 0.5;
                float2 f = sp - tc;
                float2 w0 = f * (-0.5 + f * (1.0 - 0.5 * f));
                float2 w1 = 1.0 + f * f * (-2.5 + 1.5 * f);
                float2 w2 = f * (0.5 + f * (2.0 - 1.5 * f));
                float2 w3 = f * f * (-0.5 + 0.5 * f);
                float2 w12 = w1 + w2;
                float2 o12 = w2 / w12;
                float2 t0 = (tc - 1.0) * _MainTex_TexelSize.xy;
                float2 t3 = (tc + 2.0) * _MainTex_TexelSize.xy;
                float2 t12 = (tc + o12) * _MainTex_TexelSize.xy;
                float4 c = 0;
                c += tex2Dlod(_MainTex, float4(t0.x, t0.y, 0, 0)) * w0.x * w0.y;
                c += tex2Dlod(_MainTex, float4(t12.x, t0.y, 0, 0)) * w12.x * w0.y;
                c += tex2Dlod(_MainTex, float4(t3.x, t0.y, 0, 0)) * w3.x * w0.y;
                c += tex2Dlod(_MainTex, float4(t0.x, t12.y, 0, 0)) * w0.x * w12.y;
                c += tex2Dlod(_MainTex, float4(t12.x, t12.y, 0, 0)) * w12.x * w12.y;
                c += tex2Dlod(_MainTex, float4(t3.x, t12.y, 0, 0)) * w3.x * w12.y;
                c += tex2Dlod(_MainTex, float4(t0.x, t3.y, 0, 0)) * w0.x * w3.y;
                c += tex2Dlod(_MainTex, float4(t12.x, t3.y, 0, 0)) * w12.x * w3.y;
                c += tex2Dlod(_MainTex, float4(t3.x, t3.y, 0, 0)) * w3.x * w3.y;
                return saturate(c);
            }
            ENDCG
        }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"
            sampler2D _MainTex; float4 _MainTex_TexelSize;
            // bilateral: spatial sigma 2 texels, range sigma max(0.012, 4% of the texel's brightest channel); taps at texel centres
            float4 frag (v2f_img i) : SV_Target
            {
                float2 ts = _MainTex_TexelSize.xy;
                float2 cuv = (floor(i.uv * _MainTex_TexelSize.zw) + 0.5) * ts;
                float4 c = tex2Dlod(_MainTex, float4(cuv, 0, 0));
                float sr = max(0.012, 0.04 * max(c.r, max(c.g, c.b)));
                float k = -0.5 / (sr * sr);
                float4 acc = 0; float ws = 0;
                [unroll] for (int y = -3; y <= 3; y++)
                [unroll] for (int x = -3; x <= 3; x++)
                {
                    float4 n = tex2Dlod(_MainTex, float4(cuv + float2(x, y) * ts, 0, 0));
                    float4 d4 = abs(n - c); float d = max(max(d4.r, d4.g), max(d4.b, d4.a));
                    float w = exp(-(x * x + y * y) / 8.0 + d * d * k);
                    acc += n * w; ws += w;
                }
                return acc / ws;
            }
            ENDCG
        }
    }
}
