Shader "SailingGame/ShotHole"
{
    // A shot hole in the hull: a box decal. The unit cube (local -0.5..0.5) is drawn with its back faces; each pixel
    // finds the scene surface under it from the depth texture and, if that surface is inside the box (and faces the
    // way the box projects, local +Z = into the side), paints the hole on it:
    //   a dark ragged hole, a ring of torn raw wood with splinter spikes, a smudge of soot/dirt fading outward.
    // Lit by the sun (with shadows) and the sky. Every hole is different (random from its position).
    Properties
    {
        _HoleColor ("Hole", Color) = (0.012, 0.01, 0.008, 1)
        _WoodColor ("Torn Wood", Color) = (0.62, 0.48, 0.33, 1)
        _SootColor ("Soot / Dirt", Color) = (0.07, 0.06, 0.05, 1)
        _HoleRadius ("Hole Radius (of the box)", Range(0.05, 0.5)) = 0.17
        _TornWidth ("Torn Ring Width", Range(0, 0.6)) = 0.1
        _SpikeLength ("Splinter Spikes", Range(0, 1)) = 0.42
        _SootAmount ("Soot Amount", Range(0, 1)) = 0.6
        _FacingCutoff ("Skip Surfaces Turned Away", Range(0, 1)) = 0.25
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent-60" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        Pass
        {
            Name "ShotHole"
            Tags { "LightMode" = "UniversalForward" }
            Blend One OneMinusSrcAlpha
            ZWrite Off
            ZTest GEqual
            Cull Front

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #pragma multi_compile_instancing
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #define LAND_SHADE_SAMPLER sampler_LinearClamp
            #include "WeatherFog.hlsl"
            #include "LandSky.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _HoleColor;
                half4 _WoodColor;
                half4 _SootColor;
                half _HoleRadius;
                half _TornWidth;
                half _SpikeLength;
                half _SootAmount;
                half _FacingCutoff;
            CBUFFER_END

            // Each mark's own random pattern, set once when it is placed (DecalSeed). Not taken from where the mark is in
            // the world: the ship moves every frame, and the pattern would boil.
            UNITY_INSTANCING_BUFFER_START(DecalProps)
                UNITY_DEFINE_INSTANCED_PROP(float, _Seed)
            UNITY_INSTANCING_BUFFER_END(DecalProps)

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_TRANSFER_INSTANCE_ID(v, o);
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                return o;
            }

            float Hash11(float x) { return frac(sin(x * 127.1) * 43758.5453); }

            // Smooth 1D value noise, periodic over [0, period)
            float Noise1(float x, float period)
            {
                float i = floor(x), f = frac(x);
                float a = Hash11(fmod(i, period)), b = Hash11(fmod(i + 1.0, period));
                return lerp(a, b, f * f * (3.0 - 2.0 * f));
            }

            float Hash21(float2 p) { return frac(sin(dot(p, float2(12.9898, 78.233))) * 43758.5453); }
            float Noise2(float2 p)
            {
                float2 i = floor(p), f = frac(p);
                float2 u = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(Hash21(i), Hash21(i + float2(1, 0)), u.x),
                            lerp(Hash21(i + float2(0, 1)), Hash21(i + float2(1, 1)), u.x), u.y);
            }

            half4 frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                float2 screenUV = GetNormalizedScreenSpaceUV(i.positionCS);
                float rawDepth = SampleSceneDepth(screenUV);
                #if !UNITY_REVERSED_Z
                rawDepth = lerp(UNITY_NEAR_CLIP_VALUE, 1, rawDepth);
                #endif
                float3 positionWS = ComputeWorldSpacePosition(screenUV, rawDepth, UNITY_MATRIX_I_VP);
                float3 local = TransformWorldToObject(positionWS);
                clip(0.5 - abs(local));

                // Only surfaces facing the way the hole was shot (not the far side, not the deck seen edge-on)
                float3 surfaceN = normalize(cross(ddy(positionWS), ddx(positionWS)));
                float3 holeN = -normalize(TransformObjectToWorldDir(float3(0, 0, 1)));
                float facing = dot(surfaceN, holeN);
                clip(facing - _FacingCutoff);

                float seed = UNITY_ACCESS_INSTANCED_PROP(DecalProps, _Seed);
                float2 p = local.xy * 2.0;           // -1..1 across the box
                float r = length(p);
                float ang = atan2(p.y, p.x) / (2.0 * PI) + 0.5;   // 0..1 round the hole

                // Hole: ragged outline
                float rough = Noise1(ang * 7.0 + seed * 7.0, 7.0) * 0.6 + Noise1(ang * 19.0 + seed * 19.0, 19.0) * 0.4;
                float holeR = _HoleRadius * 2.0 * (0.8 + 0.4 * rough);
                float hole = 1.0 - smoothstep(holeR - 0.015, holeR + 0.015, r);

                // Torn wood: a ring around the hole, with long splinter spikes (wood splits along the grain: local X)
                float spikeN = Noise1(ang * 31.0 + seed * 31.0, 31.0);
                float spikes = pow(abs(spikeN), 4.0) * _SpikeLength * 2.0;
                float grain = pow(abs(cos(ang * 2.0 * PI)), 3.0);   // longer along the grain
                float tornR = holeR + _TornWidth * 2.0 * (0.6 + 0.6 * rough) + spikes * (0.4 + 0.8 * grain);
                float torn = 1.0 - smoothstep(tornR - 0.02, tornR + 0.02, r);
                float streak = Noise2(float2(local.x * 40.0, local.y * 6.0) + seed * 13.0);
                half3 wood = _WoodColor.rgb * lerp(0.55, 1.15, streak) * lerp(0.75, 1.0, saturate((r - holeR) / max(tornR - holeR, 1e-3)));

                // Soot and dirt: a blotchy smudge fading out to the box edge
                float blot = Noise2(p * 3.5 + seed * 17.0) * 0.6 + Noise2(p * 9.0 - seed * 5.0) * 0.4;
                float soot = _SootAmount * saturate(1.0 - smoothstep(0.25, 1.0, r + (blot - 0.5) * 0.5)) * lerp(0.4, 1.0, blot);

                // Composite (premultiplied): soot under torn wood under the hole
                half3 col = _SootColor.rgb * soot;
                half a = soot;
                col = lerp(col, wood, torn); a = lerp(a, 1.0, torn);
                col = lerp(col, _HoleColor.rgb, hole); a = lerp(a, 1.0, hole);
                // Fade at the box's depth ends so nothing is cut off sharply
                float fade = saturate((0.5 - abs(local.z)) * 8.0);
                a *= fade;
                col *= fade;
                clip(a - 0.003);

                // Light: sun with shadows plus sky, on the hull side's normal
                Light sun = GetMainLight(TransformWorldToShadowCoord(positionWS));
                half landShade = LandShade(positionWS);
                sun.shadowAttenuation = min(sun.shadowAttenuation, landShade);
                half3 light = sun.color * (saturate(dot(holeN, sun.direction)) * sun.shadowAttenuation) + LandSkyLight(SampleSH(holeN), holeN, landShade);
                half3 lit = col * light;
                float fog = ComputeFogFactor(TransformWorldToHClip(positionWS).z);
                lit = MixFog(lit, fog);
                return half4(lit, a);
            }
            ENDHLSL
        }
    }
}
