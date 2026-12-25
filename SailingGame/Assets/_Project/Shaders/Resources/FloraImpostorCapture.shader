// Bakes a plant into its impostor atlas (World/FloraImpostors, MECHANICS.md M19.14): unlit, the material's own colour
// (base map × base colour, the leaf cut-out) with alpha 1 where the plant is: the background stays (0, 0, 0, 0), so mip
// levels average colour premultiplied by coverage; or (_Out 1) the mesh normal in object space (z, y, 0, x), the
// background a zero normal (0.5, 0.5, 0, 0.5).
Shader "Hidden/SailingGame/FloraImpostorCapture"
{
    Properties
    {
        _BaseMap ("Base map", 2D) = "white" {}
        _BaseColor ("Base colour", Color) = (1, 1, 1, 1)
        _Cutoff ("Cut-out", Float) = 0.45
        _Clip ("Cut out (0/1)", Float) = 0
        _Out ("0 colour, 1 normal", Float) = 0
    }
    SubShader
    {
        Pass
        {
            Cull Off ZWrite On ZTest LEqual

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"

            TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);
            float4 _BaseMap_ST;
            float4 _BaseColor;
            float _Cutoff, _Clip, _Out;
            // #333 (the user: "from afar this kind's trunks stand out"): 1 — a broadleaf's bark: toward the leaves' colour, less
            // shaded, and of a lower coverage, so the mips thin it with distance
            float _SoftWood;

            struct A { float4 positionOS : POSITION; float3 normalOS : NORMAL; float2 uv : TEXCOORD0; float4 color : COLOR; };
            struct V { float4 positionCS : SV_POSITION; float3 normalOS : TEXCOORD0; float2 uv : TEXCOORD1; half shade : TEXCOORD2; };

            V vert(A v)
            {
                V o;
                // the mesh is drawn at the origin of its own space: model = identity
                o.positionCS = mul(UNITY_MATRIX_VP, float4(v.positionOS.xyz, 1.0));
                o.normalOS = v.normalOS;
                o.shade = (half)v.color.r;   // #295: the crown's own shade (FloraMeshes.Shade), baked into the colour
                o.uv = v.uv * _BaseMap_ST.xy + _BaseMap_ST.zw;
                return o;
            }

            // one target a pass (colour, then normal): the same draws twice, no multiple render targets
            half4 frag(V i) : SV_Target
            {
                half4 c = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv) * (half4)_BaseColor;
                if (_Clip > 0.5) clip(c.a - _Cutoff);
                half wood = (half)_SoftWood, cover = 1.0h - 0.4h * wood;
                half shade = lerp(i.shade, max(i.shade, 0.65h), wood);
                c.rgb = lerp(c.rgb, half3(0.085h, 0.130h, 0.055h), 0.55h * wood);
                // x in alpha: BC3 codes alpha apart from the colour, so a block fits two axes with its colours, not three
                if (_Out > 0.5) { half3 n = (half3)normalize(i.normalOS) * 0.5h + 0.5h; return half4(n.z, n.y, shade * cover, n.x); }
                // gamma-encoded by hand into a plain (UNORM) target, decoded by FloraImpostor.shader: no dependence on how
                // a render texture's sRGB flag survives the copy into the array (it did not: the colour came out ≈ 3 × dark)
                return half4(LinearToSRGB(c.rgb * shade) * cover, cover);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
