// The game's plants seen from above, for the far islands' textures (World/FarWoods, MECHANICS.md M22.10). Three targets:
// colour (linear) × cover, cover; the normal's x, z, the height and the crown's own shade, all × cover; the plant's
// place in the queue, 1 the first (drawn on top) … 0. The background is 0 in all, so smaller levels average only what is there.
Shader "Hidden/SailingGame/FarWoodsCapture"
{
    SubShader
    {
        Pass
        {
            Cull Off ZWrite On ZTest LEqual
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);
            float4 _BaseMap_ST, _BaseColor;
            float _Cutoff, _Clip, _Place;
            struct A { float4 pos : POSITION; float3 n : NORMAL; float2 uv : TEXCOORD0; float4 color : COLOR; };
            struct V2F { float4 pos : SV_POSITION; float3 n : TEXCOORD0; float2 uv : TEXCOORD1; float2 shadeUp : TEXCOORD2; };
            V2F Vert(A v)
            {
                V2F o;
                float3 at = mul(unity_ObjectToWorld, float4(v.pos.xyz, 1.0)).xyz;
                o.pos = mul(UNITY_MATRIX_VP, float4(at, 1.0));
                // the first in the queue over the others, within a plant the higher
                float near = 0.002 + 0.99 * (1.0 - _Place) + 0.003 * saturate(at.y / 40.0);
#if UNITY_REVERSED_Z
                o.pos.z = near * o.pos.w;
#else
                o.pos.z = (1.0 - 2.0 * near) * o.pos.w;
#endif
                o.n = mul((float3x3)unity_ObjectToWorld, v.n);
                o.uv = v.uv * _BaseMap_ST.xy + _BaseMap_ST.zw;
                o.shadeUp = float2(v.color.r, at.y / 40.0);
                return o;
            }
            void Frag(V2F i, out float4 colour : SV_Target0, out float4 shape : SV_Target1, out float4 queue : SV_Target2)
            {
                float4 c = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv) * _BaseColor;
                if (_Clip > 0.5) clip(c.a - _Cutoff);
                float3 n = normalize(i.n);
                colour = float4(c.rgb * i.shadeUp.x, 1.0);
                shape = float4(n.xz * 0.5 + 0.5, saturate(i.shadeUp.y), saturate(i.shadeUp.x));
                queue = float4((1.0 - _Place).xxx, 1.0);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
