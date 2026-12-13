// PC stand-in for the game's "AS/Member" toon shader. First pass: lit-ish toon with rim light.
Shader "SifasMV/Member"
{
    Properties
    {
        _MainTex ("Main", 2D) = "white" {}
        _Color ("Color", Color) = (1,1,1,1)
        _TintColor ("Tint", Color) = (1,1,1,1)
        _AmbientColor ("Ambient", Color) = (1,1,1,1)
        _RimlightTex ("Rim", 2D) = "black" {}
        _RimlightColor ("Rim Color", Color) = (1,1,1,1)
        _CullMode ("Cull", Float) = 2
        _Cutoff ("Cutoff", Float) = 0.5
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" }
        Cull [_CullMode]
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _MainTex; float4 _MainTex_ST;
            sampler2D _RimlightTex;
            float4 _Color, _TintColor, _AmbientColor, _RimlightColor;
            float _Cutoff;
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float3 n : TEXCOORD1; float3 v : TEXCOORD2; };
            v2f vert (appdata_base i)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(i.vertex);
                o.uv = TRANSFORM_TEX(i.texcoord, _MainTex);
                o.n = UnityObjectToWorldNormal(i.normal);
                o.v = normalize(WorldSpaceViewDir(i.vertex));
                return o;
            }
            fixed4 frag (v2f i) : SV_Target
            {
                fixed4 c = tex2D(_MainTex, i.uv);
                clip(c.a - 0.01);
                float3 n = normalize(i.n);
                float ndl = dot(n, normalize(float3(0.3, 0.8, -0.5)));
                float toon = lerp(0.82, 1.0, smoothstep(-0.05, 0.05, ndl));
                float rim = pow(1 - saturate(dot(n, normalize(i.v))), 4) * 0.35;
                float3 col = c.rgb * _Color.rgb * toon + rim * _RimlightColor.rgb;
                return fixed4(col, 1);
            }
            ENDCG
        }
        // The game's depth pass (UsePass Hidden/AS/Member/Depth/DEPTH): ShadowCaster, default Cull Back / ZWrite On, plain object->clip, no discard.
        // Unity draws it into _CameraDepthTexture, which the game's DOF reads.
        Pass
        {
            Name "DEPTH"
            Tags { "LightMode"="ShadowCaster" }
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            float4 vert (float4 v : POSITION) : SV_POSITION { return UnityObjectToClipPos(v); }
            fixed4 frag () : SV_Target { return 0; }
            ENDCG
        }
    }
}
