// A model of an island (or a part of it) past the terrain's edge (World/FarIslands, MECHANICS.md M22.10): coarse ground, its
// cover in the vertices, one texture of woods and no plants. What the terrain shows (_FarHole) and what is under the sea is cut away.
// In the depth texture: the sun's shafts and the rain end at it, else they lay on it whole as on the bare sky.
Shader "Hidden/SailingGame/FarIsland"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry+20" "RenderType" = "Opaque" }
        HLSLINCLUDE
        #pragma target 4.5
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
        #include "../WeatherFog.hlsl"
        #include "../FarIslands.hlsl"

        TEXTURE2D(_FarCrowns);
        SAMPLER(sampler_FarCrowns);
        float4 _FarHole;   // xy: the middle, world xz; z: half the side

        struct A { float3 pos : POSITION; float3 n : NORMAL; half4 cover : COLOR; };
        struct V2F { float4 pos : SV_POSITION; float3 at : TEXCOORD0; float3 n : TEXCOORD1; half4 cover : TEXCOORD2; };

        V2F Vert(A v)
        {
            V2F o;
            o.at = TransformObjectToWorld(v.pos);
            // at the terrain's edge down to its ground (the woods' height off), and on under it: no gap to look into
            float2 rim = abs(o.at.xz - _FarHole.xy);
            float past = max(rim.x, rim.y) - _FarHole.z;
            o.at.y -= 9.0 * (1.0 - max(v.cover.r, max(v.cover.g, v.cover.b))) * saturate(1.0 - past / 100.0) + 0.3 * clamp(-past, 0.0, 100.0);
            float2 off = o.at.xz - _WorldSpaceCameraPos.xz;
            o.at.y -= dot(off, off) / (2.0 * 6360000.0);   // the Earth's curve
            o.n = v.n;
            o.cover = v.cover;
            o.pos = TransformWorldToHClip(o.at);
            o.pos.z = FarDepth(o.pos.z, o.pos.w);
            return o;
        }

        void Cut(float3 at)
        {
            float2 off = abs(at.xz - _FarHole.xy);
            clip(max(off.x, off.y) < _FarHole.z - 60.0 ? -1.0 : at.y);
        }

        ENDHLSL

        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            ZWrite On
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            half4 Frag(V2F i) : SV_Target
            {
                Cut(i.at);
                float3 to = _WorldSpaceCameraPos - i.at;
                float way = length(to);
                // the woods from above (FarLand.CrownsTile): the crowns, and the same tile larger for groups of them, which
                // are still seen where the crowns are finer than a pixel
                float2 p = i.at.xz / 256.0;
                half4 a = SAMPLE_TEXTURE2D(_FarCrowns, sampler_FarCrowns, p), b = SAMPLE_TEXTURE2D(_FarCrowns, sampler_FarCrowns, float2(p.x * 0.8 + p.y * 0.6, p.y * 0.8 - p.x * 0.6) / 4.3);
                half rock = smoothstep(0.35h, 0.9h, i.cover.r + (0.5h - b.r) * 0.8h), woods = (1.0h - rock) * (1.0h - i.cover.g) * (1.0h - 0.6h * i.cover.b);
                half light = lerp(1.0h, a.r * 2.0h, woods) * lerp(1.0h, b.r * 2.0h, 0.35h + 0.35h * woods);
                float3 n = normalize(i.n);
                n = normalize(n / max(n.y, 0.2) * float3(1.25, 1.0, 1.25) + float3(a.g - 0.502, 0.0, a.b - 0.502) * 2.0 * woods);
                half3 c = FarLit(half3(rock, i.cover.g, i.cover.b), (half)saturate(dot(n, _MainLightPosition.xyz)), CloudShadow(i.at)) * light * i.cover.a;
                c *= lerp(half3(1, 1, 1), lerp(half3(0.9h, 0.97h, 1.0h), half3(1.18h, 1.05h, 0.85h), a.a), woods);
                return half4(FarHaze(c, to / way, way), 1.0h);
            }
            ENDHLSL
        }
        Pass
        {
            Tags { "LightMode" = "DepthOnly" }
            ColorMask R
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            half Frag(V2F i) : SV_Target { Cut(i.at); return i.pos.z; }
            ENDHLSL
        }
        Pass
        {
            Tags { "LightMode" = "DepthNormals" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            half4 Frag(V2F i) : SV_Target { Cut(i.at); return half4(NormalizeNormalPerPixel(i.n), 0.0h); }
            ENDHLSL
        }
    }
}
