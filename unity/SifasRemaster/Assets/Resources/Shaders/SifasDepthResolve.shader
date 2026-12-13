// Desktop-GL plumbing for the game's MSAA mode (not game code): Update3DCameraRenderTextures gives the depth RT
// antiAliasing = 2 like the colour RT. On the phone the driver hands DOF a single-sample depth; Unity 2018 on desktop GL
// resolves multisampled colour when sampled but not depth, so copy sample 0 into a plain RFloat target for _SceneDepth.
Shader "Hidden/SifasMV/DepthResolve"
{
    SubShader
    {
        ZTest Always Cull Off ZWrite Off
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            #include "UnityCG.cginc"
            Texture2DMS<float> _DepthMS;
            struct v2f { float4 pos : SV_POSITION; };
            v2f vert(appdata_img v) { v2f o; o.pos = UnityObjectToClipPos(v.vertex); return o; }
            float4 frag(v2f i) : SV_Target { return _DepthMS.Load(int2(i.pos.xy), 0).rrrr; }
            ENDCG
        }
    }
}
