Shader "SailingGame/Spray"
{
    // Procedural water spray particle: soft blob broken up by noise, lit by sun + sky,
    // soft-faded where it meets geometry. No texture needed.
    Properties
    {
        _Color ("Color", Color) = (0.92, 0.96, 1, 1)
        _Softness ("Soft Particle Distance (m)", Range(0.01, 3)) = 0.6
        _Breakup ("Noise Breakup", Range(0, 1)) = 0.6
        _EdgeSharpness ("Edge Sharpness (0 soft mist, 1 crisp droplet)", Range(0, 1)) = 0
        _ForwardScatter ("Glow Toward The Sun", Range(0, 4)) = 1.5
        _GlowCap ("Glow Toward The Sun: soft cap (x sun)", Range(0.5, 10)) = 3
        _NearFade ("Fade Near The Camera (m)", Range(0, 6)) = 2.5
        _SunSaturation ("Sun Colour Saturation", Range(0, 1)) = 0.45
        [HideInInspector] _Stretch ("Instanced: stretch along the velocity (x per m/s, y lengths)", Vector) = (0, 0, 0, 0)
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        Pass
        {
            Name "Spray"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma multi_compile_instancing
            #pragma instancing_options procedural:ParticleInstancingSetup
            #pragma fragment frag
            #pragma multi_compile_fog
            #pragma multi_compile_vertex _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #define LAND_SHADE_SAMPLER sampler_LinearClamp
            #include "WeatherFog.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                half _Softness;
                half _Breakup;
                half _EdgeSharpness;
                half _ForwardScatter;
                half _NearFade;
                half _GlowCap;
                half _SunSaturation;
                float4 _Stretch;
            CBUFFER_END

            // #250: the particles drawn as GPU-instanced quads (CannonballSystem.InstanceSpray): a particle is 68 bytes here
            // instead of four vertices. The layout follows the renderer's streams: Color, StableRandomX, Velocity.
            struct SprayInstanceData
            {
                float3x4 transform;
                uint color;
                float random;
                float3 velocity;
            };
            #define UNITY_PARTICLE_INSTANCE_DATA SprayInstanceData
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/ParticlesInstancing.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                half4 color       : COLOR;
                float4 uv         : TEXCOORD0; // xy = uv, zw = custom (z = random seed)
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4 color       : COLOR;
                float3 uvSeed     : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                float fogCoord    : TEXCOORD2;
                half shadow       : TEXCOORD3;   // the sun's shadow, once per corner: a coarse edge, cheap
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                o.positionWS = TransformObjectToWorld(v.positionOS.xyz);
                #if defined(UNITY_PARTICLE_INSTANCING_ENABLED)
                {
                    // what the billboard's vertex streams carried, from the instance
                    SprayInstanceData d = unity_ParticleInstanceData[unity_InstanceID];
                    v.color = half4(d.color & 255, (d.color >> 8) & 255, (d.color >> 16) & 255, (d.color >> 24) & 255) * (1.0 / 255.0);
                    v.uv.z = d.random;
                    // The engine's Stretch mode, which instancing lacks: the head at the particle, the tail behind it
                    // along the velocity, size x _Stretch.y + speed x _Stretch.x long; as wide as the particle, facing the camera
                    float speed = length(d.velocity);
                    if (_Stretch.y > 0.0 && speed > 1e-4)
                    {
                        float3 center = float3(d.transform._14, d.transform._24, d.transform._34);
                        float size = length(float3(d.transform._11, d.transform._21, d.transform._31));
                        float3 dir = d.velocity / speed;
                        float3 across = cross(dir, _WorldSpaceCameraPos - center);
                        float acrossLength = length(across);
                        if (acrossLength > 1e-5)
                            o.positionWS = center + across * (v.positionOS.x * size / acrossLength)
                                + dir * ((v.positionOS.y - 0.5) * (size * _Stretch.y + speed * _Stretch.x));
                    }
                }
                #endif
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.color = v.color;
                o.uvSeed = float3(v.uv.xy, v.uv.z);
                o.fogCoord = ComputeFogFactor(o.positionCS.z);
                half rt = MainLightRealtimeShadow(TransformWorldToShadowCoord(o.positionWS));
            #if defined(MAIN_LIGHT_CALCULATE_SHADOWS)
                o.shadow = lerp(rt, 1.0, GetMainLightShadowFade(o.positionWS));
            #else
                o.shadow = rt;
            #endif
                o.shadow = min(o.shadow, LandShade(o.positionWS));
                return o;
            }

            float Hash21(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            float Noise(float2 p)
            {
                float2 i = floor(p), f = frac(p);
                float a = Hash21(i), b = Hash21(i + float2(1, 0)), c = Hash21(i + float2(0, 1)), d = Hash21(i + 1);
                float2 u = f * f * (3 - 2 * f);
                return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
            }

            half4 frag(Varyings i) : SV_Target
            {
                float2 p = i.uvSeed.xy * 2.0 - 1.0;
                float r = length(p);
                float soft = saturate(1.0 - r);
                soft *= soft;
                float crisp = 1.0 - smoothstep(0.55, 0.95, r);
                float blob = lerp(soft, crisp, _EdgeSharpness);

                float2 np = i.uvSeed.xy * 4.0 + i.uvSeed.z * 17.0;
                float n = Noise(np) * 0.6 + Noise(np * 2.7) * 0.4;
                float alpha = blob * lerp(1.0, saturate(n * 1.8 - 0.3), _Breakup);

                // soft particles
                float2 screenUV = GetNormalizedScreenSpaceUV(i.positionCS);
                float sceneEye = LinearEyeDepth(SampleSceneDepth(screenUV), _ZBufferParams);
                float particleEye = LinearEyeDepth(i.positionCS.z, _ZBufferParams);
                alpha *= saturate((sceneEye - particleEye) / _Softness);
                // Gone near the camera: one flying past the lens would fill half the screen
                alpha *= saturate((particleEye - _NearFade * 0.4) / max(_NearFade * 0.6, 1e-3));

                // The sun only where it reaches: spray in the shadow of the hull and the sails gets the sky's light alone
                // (without the shadow it glowed under the ship, orange at dusk). The shadow comes from the vertices
                Light mainLight = GetMainLight();
                half3 ambient = SampleSH(float3(0, 1, 0));
                // Water droplets scatter light strongly forward: they glow when backlit by the sun. Softly capped near
                // _GlowCap x the sun (the phase peak gave ~12x: a lamp at dusk)
                float3 V = GetWorldSpaceNormalizeViewDir(i.positionWS);
                float cosTheta = dot(-V, mainLight.direction);
                const float g = 0.7;
                float phase = (1.0 - g * g) / pow(max(1.0 + g * g - 2.0 * g * cosTheta, 1e-3), 1.5) * 0.25;
                float glow = _ForwardScatter * phase;
                glow /= 1.0 + glow / max(_GlowCap, 0.1);
                // Its colour half greyed (_SunSaturation): the full low sun made the spray pink at dusk
                half3 sun = SunOnParticles(mainLight.color, _SunSaturation) * i.shadow;
                half3 lit = _Color.rgb * (ambient * 0.9 + sun * (0.5 + glow));
                half3 color = lit * i.color.rgb;
                color = MixFogColor(color, WeatherFogColor(V), i.fogCoord);
                return half4(color, saturate(alpha * i.color.a * _Color.a));
            }
            ENDHLSL
        }
    }
    FallBack Off
}
