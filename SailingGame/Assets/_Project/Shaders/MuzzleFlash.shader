Shader "SailingGame/MuzzleFlash"
{
    // Additive fire of a gun's discharge, coloured by temperature (black-body light): the hottest core is white-yellow,
    // then yellow, orange, red; as the flame lives it cools through the same colours smoothly and goes out.
    // The heat field is turbulent (domain-warped noise) with tongues licking outward. HDR, so Bloom picks it up.
    // A round billboard (fireball, glow in the smoke) or a stretched one (tongue of flame, sparks).
    // Particle vertex streams: Position, Color, UV (xy), StableRandomX (z), AgePercent (w).
    Properties
    {
        _Intensity ("Intensity (HDR)", Range(0, 40)) = 14
        _CoreTemperature ("Core Temperature (K)", Range(1500, 6000)) = 3400
        _EdgeTemperature ("Edge Temperature (K)", Range(500, 2000)) = 900
        _Cooling ("Cooling Over Life", Range(0, 1)) = 0.7
        _Turbulence ("Turbulence", Range(0, 1.5)) = 0.8
        _NearFade ("Fade Near The Camera (m)", Range(0, 6)) = 2.5
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent+10" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        Pass
        {
            Name "MuzzleFlash"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha One
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "FireCommon.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half _Intensity;
                half _CoreTemperature;
                half _EdgeTemperature;
                half _Cooling;
                half _Turbulence;
                half _NearFade;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                half4 color       : COLOR;
                float4 uv         : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4 color       : COLOR;
                float4 uv         : TEXCOORD0;
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.color = v.color;
                o.uv = v.uv;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float2 p = i.uv.xy * 2.0 - 1.0;
                float seed = i.uv.z;
                float age = i.uv.w;

                // Turbulent heat: warped noise that rushes outward as the flame lives
                float2 q = p * 1.8 + seed * 37.0;
                float2 warp = float2(FireFbm(q + float2(0.0, -age * 4.0)), FireFbm(q + float2(5.2, 1.3) - age * 3.0)) - 0.5;
                float n = FireFbm(q * 1.6 + warp * 2.2 * _Turbulence - float2(age * 5.0, 0.0));
                float r = length(p + warp * 0.35 * _Turbulence);
                // Tongues: the outline is pushed in and out by the noise
                float body = saturate(1.0 - r - (0.5 - n) * 0.9 * _Turbulence);
                float heat = body * body * (3.0 - 2.0 * body);
                heat *= lerp(0.75, 1.25, n);

                // Temperature: hot core, cooler edge; the whole flame cools as it lives
                float cool = 1.0 - _Cooling * age;
                float T = lerp(_EdgeTemperature, _CoreTemperature, saturate(heat)) * cool;
                float3 col = BlackbodyColor(T);
                // Brightness grows steeply with temperature (glowing bodies: ~T^4); normalised to the core
                float glow = pow(saturate((T - 700.0) / max(_CoreTemperature - 700.0, 1.0)), 3.0);

                half a = saturate(heat * 1.6) * i.color.a;
                // Hide where it would show through the hull (soft)
                float2 screenUV = GetNormalizedScreenSpaceUV(i.positionCS);
                float sceneEye = LinearEyeDepth(SampleSceneDepth(screenUV), _ZBufferParams);
                float particleEye = LinearEyeDepth(i.positionCS.z, _ZBufferParams);
                a *= saturate((sceneEye - particleEye) / 0.4);
                // Gone near the camera: one flying past the lens would fill half the screen
                a *= saturate((particleEye - _NearFade * 0.4) / max(_NearFade * 0.6, 1e-3));

                return half4(col * glow * _Intensity * i.color.rgb, a);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
