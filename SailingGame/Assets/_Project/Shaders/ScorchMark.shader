Shader "SailingGame/ScorchMark"
{
    // Where a fire burned: a box decal around it (ShipFire) that chars every surface inside: the deck, the bulwark, the
    // hull side by a shot hole, a gun carriage. The shape is 3D noise on the box's own position (so it runs on round a
    // corner from the deck up the bulwark) and every mark is different (seeded by where it is); it reaches higher
    // than wide (flames go up). From the middle out: charcoal with alligator cracks, scorched brown wood, soot.
    // Per mark (MaterialPropertyBlock): _Burn 0..1 grows while the fire burns; _Glow 0..1 = embers in the cracks
    // while it is alight. Drawn like ShotHole: back faces of a unit cube, the scene surface from the depth texture.
    Properties
    {
        _CharColor ("Charcoal", Color) = (0.025, 0.022, 0.02, 1)
        _ScorchColor ("Scorched Wood", Color) = (0.16, 0.09, 0.045, 1)
        _SootColor ("Soot", Color) = (0.05, 0.045, 0.04, 1)
        _Burn ("Burnt (0..1, per mark)", Range(0, 1)) = 1
        _Glow ("Embers (0..1, per mark)", Range(0, 1)) = 0
        _EmberIntensity ("Ember Brightness (HDR)", Range(0, 20)) = 6
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent-61" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        Pass
        {
            Name "ScorchMark"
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
            #include "FireCommon.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _CharColor;
                half4 _ScorchColor;
                half4 _SootColor;
                half _Burn;
                half _Glow;
                half _EmberIntensity;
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

            float Hash31(float3 p)
            {
                p = frac(p * 0.3183099 + 0.1);
                p *= 17.0;
                return frac(p.x * p.y * p.z * (p.x + p.y + p.z));
            }

            float Noise3(float3 x)
            {
                float3 i = floor(x), f = frac(x);
                f = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(lerp(Hash31(i), Hash31(i + float3(1, 0, 0)), f.x),
                                 lerp(Hash31(i + float3(0, 1, 0)), Hash31(i + float3(1, 1, 0)), f.x), f.y),
                            lerp(lerp(Hash31(i + float3(0, 0, 1)), Hash31(i + float3(1, 0, 1)), f.x),
                                 lerp(Hash31(i + float3(0, 1, 1)), Hash31(i + float3(1, 1, 1)), f.x), f.y), f.z);
            }

            float Fbm3(float3 p)
            {
                float v = 0.0, w = 0.5;
                [unroll] for (int o = 0; o < 5; o++)
                {
                    v += Noise3(p) * w;
                    p = p * 2.03 + 11.7;
                    w *= 0.5;
                }
                return v / 0.96875;
            }

            // Distance to the nearest crack of an alligator pattern (charred wood splits into blocks), 0 = on a crack
            float Cracks(float3 p, out float cellValue)
            {
                float3 i = floor(p), f = frac(p);
                float d1 = 8.0, d2 = 8.0;
                cellValue = 0.0;
                [unroll] for (int z = -1; z <= 1; z++)
                [unroll] for (int y = -1; y <= 1; y++)
                [unroll] for (int x = -1; x <= 1; x++)
                {
                    float3 g = float3(x, y, z);
                    float3 c = g + float3(Hash31(i + g), Hash31(i + g + 7.1), Hash31(i + g + 13.3)) - f;
                    float d = dot(c, c);
                    if (d < d1) { d2 = d1; d1 = d; cellValue = Hash31(i + g + 3.7); }
                    else if (d < d2) d2 = d;
                }
                return sqrt(d2) - sqrt(d1);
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
                float3 local = TransformWorldToObject(positionWS);   // -0.5..0.5 in the box, local Y = ship up
                clip(0.5 - abs(local));

                float seed = UNITY_ACCESS_INSTANCED_PROP(DecalProps, _Seed);
                float3 p = local * 2.0;    // -1..1
                // Flames go up: the mark reaches higher above the fire than below or sideways
                float3 q = float3(p.x, p.y > 0.0 ? p.y * 0.62 : p.y * 1.6, p.z);
                float r = length(q);
                // A ragged, lobed outline: big lobes + fine fraying, different for every mark
                float n = Fbm3(p * 1.7 + seed * 37.0);
                float burn = saturate(_Burn);
                float reach = lerp(0.3, 1.0, burn);
                float field = (1.0 - r / reach) + (n - 0.5) * 1.1;   // > 0 inside the mark
                float charA = smoothstep(0.32, 0.4, field);                     // charcoal core
                float scorchA = smoothstep(0.05, 0.2, field);                   // scorched brown band
                float sootA = smoothstep(-0.35, 0.1, field) * 0.75;             // soot fading out
                // Islands of unburnt wood inside, patches of soot outside (it is not a clean disc)
                float speck = Noise3(p * 7.0 + seed * 19.0);
                charA *= smoothstep(0.15, 0.35, speck + field * 0.6);
                sootA *= lerp(0.5, 1.0, Noise3(p * 4.0 - seed * 7.0));

                float cell;
                float crack = Cracks(local * 18.0 + seed * 5.0, cell);
                float crackLine = 1.0 - smoothstep(0.02, 0.09, crack);
                half3 charCol = _CharColor.rgb * lerp(0.7, 1.6, cell) * (1.0 - 0.6 * crackLine);
                half3 scorchCol = _ScorchColor.rgb * lerp(0.6, 1.2, Noise3(p * 11.0 + seed));

                // Composite (premultiplied): soot under the scorch under the charcoal
                half3 col = _SootColor.rgb * sootA;
                half a = sootA;
                col = lerp(col, scorchCol, scorchA); a = lerp(a, 1.0, scorchA);
                col = lerp(col, charCol, charA); a = lerp(a, 1.0, charA);
                float fade = saturate((0.5 - max(abs(local.x), max(abs(local.y), abs(local.z)))) * 10.0);
                a *= fade;
                col *= fade;
                clip(a - 0.003);

                // Light on the surface's own normal (deck, bulwark, side)
                float3 surfaceN = normalize(cross(ddy(positionWS), ddx(positionWS)));
                Light sun = GetMainLight(TransformWorldToShadowCoord(positionWS));
                half landShade = LandShade(positionWS);
                sun.shadowAttenuation = min(sun.shadowAttenuation, landShade);
                half3 light = sun.color * (saturate(dot(surfaceN, sun.direction)) * sun.shadowAttenuation) + LandSkyLight(SampleSH(surfaceN), surfaceN, landShade);
                half3 lit = col * light;
                // Embers glowing in the cracks of the charcoal while the fire is alight, breathing
                float flicker = 0.6 + 0.4 * Noise3(float3(p.xy * 3.0, _Time.y * 1.7) + seed * 3.0);
                lit += BlackbodyColor(lerp(900.0, 1400.0, cell)) * crackLine * charA * _Glow * flicker * _EmberIntensity * fade;
                float fog = ComputeFogFactor(TransformWorldToHClip(positionWS).z);
                lit = MixFog(lit, fog);
                return half4(lit, a);
            }
            ENDHLSL
        }
    }
}
