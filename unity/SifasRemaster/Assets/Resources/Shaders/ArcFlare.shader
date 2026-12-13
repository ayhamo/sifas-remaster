// The arcade's camera flare band (ll3.exe ll3::FlareMesh, camera records 100 / 101), for ArcCam (ArcDance.cs).
// Its renderer (ll3::FlareMeshRenderer on bl::gfx::CustomPrimitiveRenderer, 0x1402f7fa0) loads no program of its own: the device
// picks its built-in pair by state (0x140338ab0 -> 0x140366d70 / 0x140366a30). Non-skinned StandardVertex vertex program (e.g. exe
// file offset 0x634628, $Globals vModifierColor c20, vEmissionColor c21, vTexCoordOfs c22, vTexCoordScl c23): colour = vertex
// colour x vModifierColor (all four channels), uv = (u + ofs.x) x scl.x, 1 - (1 - (v + ofs.y)) x scl.y. Pixel program with one
// texture (file offset 0x5a0b28, vkd3d + spirv-cross): c = saturate(tex0 x colour); rgb = (c.rgb + vEmissionColor.rgb) x
// vEmissionColor.w; a = c.a. The flare's values: vertex colour white (0x140852f34 = 0xffffffff), uv offset 0 / scale 1 (the
// renderer defaults), emission (0, 0, 0, 1) (renderer +0x1c from 0x140b73320, set from 0x1407535b0 at start-up), modifier =
// the flare colour (FUN_14011b4d0: stage RGB / 255, A / 255 x fade x strength), so the pixel = saturate(tex0 x _Mod).
// Draw state (0x1402f7fa0 -> draw item, applied by 0x1403378b0): blend on, mode = renderer +0x40 = DAT_140593790[blend index],
// a row of 0x140724fb0 (0x14032f140: BlendOp, Src, Dst, BlendOpAlpha, SrcAlpha, DstAlpha, D3D11 values), set by ArcCam on one
// material per mode (render state comes from the material, not a property block):
// mode 0 ADD(SRC_ALPHA, INV_SRC_ALPHA), 2 ADD(SRC_ALPHA, ONE), 3 REV_SUBTRACT(SRC_ALPHA, ONE), 4 ADD(DEST_COLOR, ZERO); alpha
// ADD(INV_DEST_ALPHA, ONE) in all four. Depth test and write off (FlareMeshRenderer ctor 0x14011b5a0 clears +0x33 / +0x34: draw
// flags 0x8 / 0x10), no cull (+0x35 / +0x32 off), triangle strip of 4 vertices.
Shader "Hidden/SifasMV/ArcFlare"
{
    Properties
    {
        _MainTex ("flare_transparent_%02d", 2D) = "white" {}
        _Mod ("vModifierColor", Vector) = (1, 1, 1, 1)
        [Enum(UnityEngine.Rendering.BlendOp)] _Op ("BlendOp", Float) = 0
        [Enum(UnityEngine.Rendering.BlendMode)] _Src ("Src", Float) = 5
        [Enum(UnityEngine.Rendering.BlendMode)] _Dst ("Dst", Float) = 10
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent+9" "IgnoreProjector"="True" }   // 3009: screen layer 9 sort 255 (ArcDance FlareQueue); audit 12-03: ArcDance sets the material queue per draw (4000 without an arcade stage draw order)
        Pass
        {
            Name "ARCFLARE"
            Cull Off
            ZTest Always
            ZWrite Off
            BlendOp [_Op], Add
            Blend [_Src] [_Dst], OneMinusDstAlpha One
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _MainTex;
            float4 _Mod;
            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; };
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
            v2f vert (appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                return o;
            }
            fixed4 frag (v2f i) : SV_Target
            {
                return saturate(tex2D(_MainTex, i.uv) * _Mod);
            }
            ENDCG
        }
    }
}
