// Arcade stage spot shafts (ArcStageSpots.cs, switch -arcstage, with the show): ll3 sh_custom light_volume_spot_shaft_billboard,
// drawn by the scene spot light's volume (FUN_14030f060; every type-3 light gets one, FUN_14030cd90 -> FUN_14030e530) into the
// HDR scene before the post chain. Trace: notes/arcade_stage/README.md "Spot shafts".
//   mesh   4 vertices (corner x, corner y, end) (1,-1,0) (-1,1,0) (1,-1,1) (-1,1,1), colour white, alpha 1 at end 0 and 0 at end 1;
//          indices 0 1 2 1 3 2. vShaftPos[0] = the light position, [1] = position + direction x L, w = r = tan(outer) x L.
//   vs     both ends to view space; offset = normalize((b - a).yx) x r x corner.yx in view xy, at end a or b.
//   ps     cone = saturate((dot(normalize(p - light), dir) - cos outer) / (cos inner 1 - cos outer)) ^ 1; att = saturate(scale
//          |p - light| ^ e + bias) (near L, far L + 1, e 1); view = saturate((1 - |dot(normalize(-p), dir)|) x 4);
//          rgb = cone att colour.rgb colour.w view; alpha = saturate(sceneZ distance - p distance) x saturate(p distance) (x vSpot
//          params 1 / 1) x vertex alpha; colour = the light colour x min(intensity, 1) on all four (FUN_14030f060).
//   state  blend SrcAlpha / One, alpha InvDestAlpha / One; depth test LESS_EQUAL, no write; cull none.
Shader "Hidden/SifasMV/ArcShaft"
{
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" "IgnoreProjector"="True" }
        Pass
        {
            Blend SrcAlpha One, OneMinusDstAlpha One
            ZTest LEqual
            ZWrite Off
            Cull Off
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            struct appdata
            {
                float4 vertex : POSITION;   // corner x, corner y, end
                float4 color : COLOR;       // vertex colour (white; alpha 1 / 0 by end)
                float4 a : TEXCOORD0;       // light position (world), w = r
                float4 b : TEXCOORD1;       // far end (world), w = cos outer
                float4 col : TEXCOORD2;     // light colour x min(intensity, 1), w = min(intensity, 1)
            };
            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 vp : TEXCOORD0;      // view position
                float4 color : TEXCOORD1;
                float4 sp : TEXCOORD2;      // screen position
                float3 lp : TEXCOORD3;      // view light position
                float4 dir : TEXCOORD4;     // view direction, w = L
                float4 col : TEXCOORD5;
                float cosO : TEXCOORD6;
            };
            v2f vert (appdata v)
            {
                v2f o;
                float3 a = mul(UNITY_MATRIX_V, float4(v.a.xyz, 1)).xyz;
                float3 b = mul(UNITY_MATRIX_V, float4(v.b.xyz, 1)).xyz;
                float2 d = normalize((b - a).yx) * v.a.w * v.vertex.yx;
                float3 p = (v.vertex.z > 0.5 ? b : a) + float3(d, 0);
                o.pos = mul(UNITY_MATRIX_P, float4(p, 1));
                o.vp = p;
                o.color = v.color;
                o.sp = ComputeScreenPos(o.pos);
                o.lp = a;
                float L = length(b - a);
                o.dir = float4((b - a) / max(L, 1e-6), L);
                o.col = v.col;
                o.cosO = v.b.w;
                return o;
            }
            float4 frag (v2f i) : SV_Target
            {
                float3 dir = i.dir.xyz;
                float cone = saturate((dot(normalize(i.vp - i.lp), dir) - i.cosO) / (1.0 - i.cosO));
                float near = i.dir.w, far = near + 1.0;
                float att = saturate(-1.0 / (far - near) * max(length(i.vp - i.lp), 0.0) + far / (far - near));
                float view = saturate((1.0 - abs(dot(normalize(-i.vp), dir))) * 4.0);
                float3 rgb = cone * att * i.col.rgb * i.col.w * view * i.color.rgb;
                float sceneD = LinearEyeDepth(SAMPLE_DEPTH_TEXTURE_PROJ(_CameraDepthTexture, UNITY_PROJ_COORD(i.sp)));
                float pd = -i.vp.z;
                float a = saturate(sceneD - pd) * saturate(pd) * i.color.a;
                return float4(rgb, a);
            }
            ENDCG
        }
    }
}
