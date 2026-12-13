// SIFAS stage beams in the arcade's look (SifArcLights.cs, setting Stage lights > Arcade / -arclights 1): a SIFAS moving-head beam
// (lit*_bilcone, AS/Coloring/Transparent or AS/General/Transparent, an AxisBillboard quad x +-r, y 0..L) or member follow shaft
// (spotlight_0x, AS/General/Transparent with vertex colour, an AxisBillboard cut cone, drawn as a quad over its height with the
// light at the cone's apex, SifArcLights.Follow) drawn with ll3.exe's
// light_volume_spot_shaft_billboard (ArcShaft.shader; trace notes/arcade_stage/README.md "Spot shafts") instead of its
// greyscale beam texture. Kept from SIFAS: placement (the quad's apex, axis and length, and the card itself as its AxisBillboard
// turns it: the program is drawn on the SIFAS card, 12-03 item G, where the arcade draws a screen-facing quad round the axis) and
// colour / timing (the SIFAS material's palette x _TintColor (x vertex colour), copied from the SIFAS material every frame). The
// cone (_ArcCone, per beam from SifArcLights.ShaftCone): moving-head beams as wide as the SIFAS beam's own light (its texture's
// spread over the quad, SifArcLights.BeamProfile), carrying the SIFAS beam's light (_ArcGain); 12-02 .. 12-03 the 7.5 deg cone
// itself (a wide wash that hid the beam edges), before 12-02 the narrow cone without the gain (a needle). The rest:
//   vs     the SIFAS card's vertices (at least 1.5 pixels across); vertex alpha 1 at the apex, 0 at the far end
//   ps     cone = saturate((dot(normalize(p - light), dir) - cos outer) / (1 - cos outer)); att = saturate(-|p - light| / (far -
//          near) + far / (far - near)) (near L, far L + 1, exponent 1); view = saturate((1 - |dot(normalize(-p), dir)|) x 4);
//          rgb = cone att view c.rgb c.w, c = colour x min(intensity, 1) on all four (intensity = the SIFAS colour's alpha;
//          here taken once, not squared: the SIFAS alpha is a linear brightness, 12-03); x _ArcGain (moving-head beams:
//          the SIFAS beam's light over its quad / the shaft's, SifArcLights.ShaftCone, 12-03; 1 for the member follow shafts);
//          alpha = saturate(scene depth - p depth) x saturate(p depth) x vertex alpha
//   state  blend SrcAlpha / One, alpha InvDestAlpha / One; depth test LESS_EQUAL, no write; cull none
Shader "Hidden/SifasMV/ArcSifShaft"
{
    Properties
    {
        _MainTex ("Main Texture (unused: the arcade profile replaces it)", 2D) = "white" {}
        _ColorIdTex ("Color ID Texture", 2D) = "white" {}
        _PaletteTex ("Palette Texture", 2D) = "white" {}
        _Shift ("Shift", Float) = 0
        _Speed ("Speed", Float) = 1
        _TintColor ("Tint Color", Color) = (1, 1, 1, 1)
        _ArcBox ("quad centre x, near end y, far end y, half width", Vector) = (0, 0, 1, 0.1)
        _ArcApex ("light (cone apex) y", Float) = 0
        _ArcCone ("cos outer, tan outer, 1 - cos outer", Vector) = (0.991379, 0.131652, 0.008621, 0)
        _ArcGain ("gain", Float) = 1
        _ArcProfTex ("row profile (moving-head beams)", 2D) = "black" {}
        _ArcUseProf ("use the row profile", Float) = 0
        _ArcCard ("drawn on the SIFAS card (moving-head beams)", Float) = 0
    }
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
            #pragma multi_compile __ _ARC_COLORING
            #pragma multi_compile __ _VERTEX_COLOR_ON
            #pragma multi_compile __ _AUTO_PLAY_ON
            #include "UnityCG.cginc"
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            sampler2D _PaletteTex, _MainTex, _ArcProfTex; float _ArcUseProf, _ArcCard;
            float4 _MainTex_ST; float _ArcDbgId;
            float4 _ColorIdTex_ST, _TintColor, _ArcBox;
            float _Shift, _Speed, _SelfTime, _ArcApex, _ArcSifShaftDbg, _ArcGain;
            float4 _ArcCone;   // x = cos outer (the exe's table cosine), y = tan outer, z = 1 - cos outer
            // one pixel's size at view depth z (world units), and the angle it subtends seen from the light at the distance along
            float PixelSize(float z) { return 2.0 * max(z, 0.0) / (UNITY_MATRIX_P[1][1] * _ScreenParams.y); }
            float PixelAngle(float z, float along) { return PixelSize(z) / along; }
            struct appdata
            {
                float4 vertex : POSITION;
                float4 color : COLOR;
                float2 uv0 : TEXCOORD0;
                float2 uv1 : TEXCOORD1;
            };
            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 vp : TEXCOORD0;      // view position
                float4 sp : TEXCOORD1;      // screen position
                float3 lp : TEXCOORD2;      // view light position (the apex)
                float4 dir : TEXCOORD3;     // view direction, w = L
                float4 col : TEXCOORD4;     // SIFAS colour (palette x tint (x vertex colour))
                float2 pu : TEXCOORD5;      // palette uv (AS/Coloring/Transparent VS)
                float2 ca : TEXCOORD6;      // x = cos outer, y = vertex alpha
                float2 mu : TEXCOORD7;      // debug 6: the SIFAS beam texture uv
            };
            v2f vert (appdata v)
            {
                v2f o;
                // the SIFAS quad: near end at (centre x, _ArcBox.y), far end at (centre x, _ArcBox.z); the light (the arcade's
                // cone apex) at (centre x, _ArcApex): the near end for the moving-head beams, above the near end for the member
                // follow shafts (a cut cone: the apex where its sides meet); corner side and end from the vertex
                float3 bw = mul(unity_ObjectToWorld, float4(_ArcBox.x, _ArcBox.z, 0, 1)).xyz;
                float3 lw = mul(unity_ObjectToWorld, float4(_ArcBox.x, _ArcApex, 0, 1)).xyz;
                float3 b = mul(UNITY_MATRIX_V, float4(bw, 1)).xyz;
                float3 l = mul(UNITY_MATRIX_V, float4(lw, 1)).xyz;
                float L = length(b - l);
                // CUSTOM (12-03, item G): the shaft program runs on the SIFAS card itself (the beam quad as its AxisBillboard turned
                // it to this camera, SifArcLights.TurnBillboards), not on the arcade's screen-facing quad round the same axis. The
                // two agree when the beam is seen across; near its axis (a beam running past or behind the camera) the screen-facing
                // quad filled the frame where the SIFAS card shows a thin sliver (bg0010 / 11009 at 20 s: litD_01 / 02 with their far
                // ends 1.4 m in front of and 1.5 m behind the camera, +28 G / +29 B over the frame, SIFAS beams +0), and a card seen
                // face on near the camera washes the frame in Game (bg0027 / 10089 at 42.5 / 65 s) as it does here. The cone (axis
                // distance), attenuation, view term and gain are per pixel as before; the card is wider than the cone (beamR <= its
                // half width), so the cone sets the shaft's width.
                // At least 1.5 pixels across (a SIFAS laser card far off is thinner than a pixel; the fragment keeps its light,
                // PixelAngle): the card's half width widened in its own x
                // Member follow shafts (_ArcCard 0) keep the arcade's screen-facing quad round the axis (item F): their quad is
                // SifArcLights.FollowShape's cut cone, not the SIFAS card, and on the card the 12-03 sheets washed bg0020 / 11013
                // at 42.5 s white (frame mean 207 vs Game 96; -arclightskeep follow: 98)
                float3 p;
                float cav;
                if (_ArcCard > 0.5)
                {
                    float3 xw = mul((float3x3)unity_ObjectToWorld, float3(1, 0, 0));
                    float3 pv0 = UnityObjectToViewPos(v.vertex.xyz);
                    float dx = v.vertex.x - _ArcBox.x;
                    float hw = max(abs(dx), 1.5 * PixelSize(-pv0.z) / max(length(xw), 1e-6));
                    p = UnityObjectToViewPos(float3(_ArcBox.x + (dx >= 0.0 ? hw : -hw), v.vertex.y, v.vertex.z));
                    // vertex alpha: the arcade's 1 at the apex, 0 at the far end, linear along the shaft (by the vertex's place)
                    cav = saturate(1.0 - (v.vertex.y - _ArcApex) / max(_ArcBox.z - _ArcApex, 1e-6));
                }
                else
                {
                    float3 aw = mul(unity_ObjectToWorld, float4(_ArcBox.x, _ArcBox.y, 0, 1)).xyz;
                    float s = v.vertex.x >= _ArcBox.x ? 1.0 : -1.0;
                    float e = abs(v.vertex.y - _ArcBox.z) < abs(v.vertex.y - _ArcBox.y) ? 1.0 : 0.0;
                    float3 a = mul(UNITY_MATRIX_V, float4(aw, 1)).xyz;
                    // the arcade head's cone (FUN_14030f060: w = r = tan(outer) x L), at least 1.5 pixels wide at this end
                    float3 pe = e > 0.5 ? b : a;
                    float r = max(_ArcCone.y * L, 1.5 * PixelSize(-pe.z));
                    float2 d = normalize((b - a).yx) * r * float2(-s, s);   // ArcShaft corner (s, -s)
                    p = pe + float3(d, 0);
                    // the near end of a cut cone takes the value at its distance from the apex
                    cav = e > 0.5 ? 0.0 : saturate(1.0 - length(a - l) / max(L, 1e-6));
                }
                o.pos = mul(UNITY_MATRIX_P, float4(p, 1));
                o.vp = p;
                o.sp = ComputeScreenPos(o.pos);
                o.lp = l;
                o.dir = float4((b - l) / max(L, 1e-6), L);
                o.ca = float2(_ArcCone.x, cav);
                // SIFAS colour: AS/Coloring/Transparent VS (palette u from the colour id, v from the time), AS/General/Transparent tint
                float u = floor((v.uv1.x * _ColorIdTex_ST.x + _ColorIdTex_ST.z) * 256.0) * 0.99609375 + _Shift + 0.5;
                #if defined(_AUTO_PLAY_ON)
                o.pu = float2(u * 0.00390625, -_Time.y * _Speed);
                #else
                o.pu = float2(u * 0.00390625, -_SelfTime * _Speed);
                #endif
                o.mu = TRANSFORM_TEX(v.uv0, _MainTex);
                o.col = _TintColor;
                #if defined(_VERTEX_COLOR_ON)
                o.col *= v.color;
                #endif
                return o;
            }
            float4 frag (v2f i) : SV_Target
            {
                float4 c = i.col;
                #if defined(_ARC_COLORING)
                c *= tex2D(_PaletteTex, i.pu);
                #endif
                float k = min(c.a, 1.0);
                float3 dir = i.dir.xyz;
                float cosO = i.ca.x;
                // the arcade's (dot(normalize(p - light), dir) - cos outer) / (1 - cos outer) = 1 - (1 - cos t) / (1 - cos outer), in a form
                // that holds for the thin SIFAS beams (outer down to 0.01 deg, where 1 - cos is below the float step at 1): 1 - cos t =
                // q^2 / (h (h + along)), q the distance off the axis, h the distance to the light; 1 - cos outer from SifArcLights (z)
                float3 pl = i.vp - i.lp;
                float al = dot(pl, dir), h = length(pl);
                float3 q = pl - al * dir;
                float omcO = _ArcCone.z > 0.0 ? _ArcCone.z : 1.0 - cosO;
                // CUSTOM (12-03, item F): a cone thinner than a pixel (the SIFAS laser beams far off: 0.04 deg) is drawn one pixel wide
                // with its light kept (x its width / a pixel's), as a line is anti-aliased; else it breaks into dots
                float omcPx = 0.5 * PixelAngle(-i.vp.z, max(al, 1e-4)) * PixelAngle(-i.vp.z, max(al, 1e-4));
                float thin = omcPx > omcO ? sqrt(omcO / omcPx) : 1.0;
                omcO = max(omcO, omcPx);
                float cone = al > 0.0 ? saturate(1.0 - dot(q, q) / max(h * (h + al), 1e-12) / omcO) * thin : 0.0;
                float near = i.dir.w, far = near + 1.0;
                float att = saturate(-1.0 / (far - near) * length(i.vp - i.lp) + far / (far - near));
                float view = saturate((1.0 - abs(dot(normalize(-i.vp), dir))) * 4.0);
                // CUSTOM (12-03, item F): the SIFAS colour's alpha is the beam's brightness, linear (SIFAS blend SrcAlpha / One); the
                // arcade's c = colour x min(I, 1) on all four then x c.w gives I^2 for a colour alpha of 1. Taken once, so a SIFAS beam
                // at alpha 0.29 (11001 litB) keeps its SIFAS strength instead of 0.29^2 = 0.09 (it all but vanished, 11001 at 33 s)
                // CUSTOM (12-03, item F): the moving-head beams carry the SIFAS beam's light (_ArcGain) but no pixel brighter than the
                // SIFAS beam's brightest texel (_ArcCone.w, 0: no cap): the level cone x gain x vertex alpha, capped, then x att x view
                // CUSTOM (12-03, item G): moving-head beams light the cone row by row with the SIFAS beam's own light along its
                // length (_ArcProfTex at t = along / L, SifArcLights.BeamProfile: the row's light over the cone's row width), so the
                // shaft is dark where the SIFAS texture is (bg0010's far ends next to the camera); member follow shafts as before
                float lvl = _ArcUseProf > 0.5 ? cone * tex2D(_ArcProfTex, float2(saturate(al / max(i.dir.w, 1e-6)), 0.5)).r : cone * _ArcGain * i.ca.y;
                if (_ArcCone.w > 0.0) lvl = min(lvl, _ArcCone.w);
                float3 rgb = lvl * att * view * c.rgb * k;
                float sceneD = LinearEyeDepth(SAMPLE_DEPTH_TEXTURE_PROJ(_CameraDepthTexture, UNITY_PROJ_COORD(i.sp)));
                float pd = -i.vp.z;
                float a = saturate(sceneD - pd) * saturate(pd);   // the vertex alpha is in lvl
                if (_ArcSifShaftDbg > 0.5)   // -arclightsdbg (SifArcLights): the terms on their own
                    return _ArcSifShaftDbg < 1.5 ? float4(1, 0, 1, 1) : _ArcSifShaftDbg < 2.5 ? float4(cone, att, view, 1) : _ArcSifShaftDbg < 3.5 ? float4(k, i.ca.y, saturate(sceneD - pd) * saturate(pd), 1)
                        : _ArcSifShaftDbg < 4.5 ? float4(0, 0, 0, 0) : _ArcSifShaftDbg < 5.5 ? float4(c.rgb, 1)
                        : _ArcSifShaftDbg < 6.5 ? float4(c.rgb * c.a * tex2D(_MainTex, i.mu).rgb * tex2D(_MainTex, i.mu).a, 1) : float4(frac(_ArcDbgId * float3(0.37, 0.61, 0.83)) + 0.1, 1);
                return float4(rgb, a);
            }
            ENDCG
        }
    }
}
