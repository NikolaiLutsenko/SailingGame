Shader "SailingGame/ShipFire"
{
    // A burning patch on a ship, from a baked flipbook (Tools/Blender/bake_fire.py): R = heat of the flame, G = opacity
    // of its smoke. The flame glows in black-body colours (HDR: Bloom picks it up); the smoke is dark brown, lit by the
    // sun and sky and by the fire under it. Upright billboards; the top leans with the apparent wind (_Wind, m/s, set per
    // ship by ShipFire). Premultiplied: the smoke covers what is behind, the flame adds light.
    // Particle vertex streams: Position, Color, UV (TEXCOORD0.xy), UV2 (TEXCOORD0.zw), AnimBlend (TEXCOORD1.x),
    // Center (TEXCOORD1.yzw), SizeXYZ (TEXCOORD2.xyz), StableRandomX (TEXCOORD2.w).
    Properties
    {
        _MainTex ("Flipbook (R heat, G smoke)", 2D) = "black" {}
        _Intensity ("Flame Intensity (HDR)", Range(0, 40)) = 9
        _CoreTemperature ("Core Temperature (K)", Range(1500, 6000)) = 2600
        _EdgeTemperature ("Edge Temperature (K)", Range(500, 2000)) = 1000
        _SmokeColor ("Smoke Colour", Color) = (0.13, 0.11, 0.095, 1)
        _SmokeOpacity ("Smoke Opacity", Range(0, 2)) = 1.0
        _FireLight ("Fire Light On Its Smoke", Range(0, 10)) = 2.5
        _Lean ("Lean Per m/s Of Wind", Range(0, 0.2)) = 0.05
        _MaxLean ("Max Lean (part of height)", Range(0, 1.5)) = 0.7
        _Softness ("Soft Particle Distance (m)", Range(0.01, 3)) = 0.5
        _Grid ("Flipbook Grid", Float) = 8
        _FaceStart ("Turn To Face A High Camera From (deg)", Range(0, 90)) = 30
        _FaceFull ("Faces It Fully From (deg)", Range(0, 90)) = 65
        _EdgeFade ("Fade Toward The Frame's Edges", Range(0.01, 0.5)) = 0.22
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent+5" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        Pass
        {
            Name "ShipFire"
            Tags { "LightMode" = "UniversalForward" }
            Blend One OneMinusSrcAlpha
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "FireCommon.hlsl"
            #define LAND_SHADE_SAMPLER sampler_LinearClamp
            #include "WeatherFog.hlsl"

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);

            CBUFFER_START(UnityPerMaterial)
                float4 _MainTex_ST;
                half _Intensity;
                half _CoreTemperature;
                half _EdgeTemperature;
                half4 _SmokeColor;
                half _SmokeOpacity;
                half _FireLight;
                half _Lean;
                half _MaxLean;
                half _Softness;
                float _Grid;
                half _EdgeFade;
                half _FaceStart;
                half _FaceFull;
            CBUFFER_END
            float3 _Wind;   // apparent wind over this ship, m/s (MaterialPropertyBlock)

            struct Attributes
            {
                float4 positionOS : POSITION;
                half4 color       : COLOR;
                float4 uv         : TEXCOORD0;
                float4 data       : TEXCOORD1;
                float4 data2      : TEXCOORD2;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4 color       : COLOR;
                float4 uv         : TEXCOORD0;
                float blend       : TEXCOORD1;
                float fogCoord    : TEXCOORD2;
                half landShade    : TEXCOORD3;
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                float3 p = v.positionOS.xyz;   // particles come in world space
                float3 center = v.data.yzw;
                float height = max(v.data2.y, 0.01);
                // 0 at the bottom of the frame, 1 at the top: the top leans downwind
                float h = saturate((p.y - center.y) / height + 0.5);

                // Seen from above an upright billboard is a thin line: the higher the camera, the more it turns into a
                // billboard facing the camera (the whole fire seen from above, floating over the deck, not cut by it)
                float3 toCam = _WorldSpaceCameraPos - center;
                float elevation = degrees(atan2(toCam.y, max(length(toCam.xz), 1e-3)));
                float face = smoothstep(_FaceStart, _FaceFull, elevation);
                float3 camRight = UNITY_MATRIX_V[0].xyz;
                float3 camUp = UNITY_MATRIX_V[1].xyz;
                float3 rightH = normalize(float3(camRight.x, 0.0, camRight.z) + float3(1e-5, 0.0, 0.0));
                float3 rel = p - center;
                float3 facing = center + camRight * dot(rel, rightH) + camUp * rel.y;
                p = lerp(p, facing, face);
                float2 w = _Wind.xz;
                float speed = length(w);
                float lean = min(speed * _Lean, _MaxLean);
                lean *= 1.0 - face;
                p.xz += (speed > 1e-3 ? w / speed : 0) * lean * height * h * h;
                p.y -= lean * 0.35 * height * h * h;   // leaning, it gets lower
                o.positionCS = TransformWorldToHClip(p);
                o.color = v.color;
                o.uv = v.uv;
                o.blend = v.data.x;
                o.fogCoord = ComputeFogFactor(o.positionCS.z);
                o.landShade = LandShade(p);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                half2 a = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv.xy).rg;
                half2 b = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv.zw).rg;
                half2 s = lerp(a, b, i.blend);
                half heat = s.r;
                // The smoke fills the frame by the end: fade it toward the frame's top and sides (no square edges)
                float2 f = frac(i.uv.xy * _Grid);
                half edge = smoothstep(0.0, _EdgeFade, f.x) * smoothstep(0.0, _EdgeFade, 1.0 - f.x) *
                            smoothstep(0.0, _EdgeFade * 1.6, 1.0 - f.y);
                half smoke = saturate(s.g * _SmokeOpacity) * i.color.a * edge;
                heat *= edge;

                // Soft where it meets the deck and the hull
                float2 screenUV = GetNormalizedScreenSpaceUV(i.positionCS);
                float sceneEye = LinearEyeDepth(SampleSceneDepth(screenUV), _ZBufferParams);
                float particleEye = LinearEyeDepth(i.positionCS.z, _ZBufferParams);
                half soft = saturate((sceneEye - particleEye) / _Softness);
                smoke *= soft;

                // Smoke: dark, lit by the sun and the sky, and from below by the flame (where it is hot)
                Light sun = GetMainLight();
                sun.color *= i.landShade;
                half3 sky = SampleSH(half3(0, 1, 0));
                half3 smokeCol = _SmokeColor.rgb * (sun.color * 0.6 + sky);
                smokeCol += BlackbodyColor(1400.0) * _FireLight * saturate(heat * 3.0) * _SmokeColor.rgb;
                smokeCol = MixFog(smokeCol, i.fogCoord);

                // Flame: black-body colour by heat, brightness grows steeply with it
                float T = lerp(_EdgeTemperature, _CoreTemperature, saturate(heat));
                half glow = pow(saturate(heat), 1.6) * _Intensity;
                half3 fire = BlackbodyColor(T) * glow * i.color.a * soft * i.color.rgb;

                return half4(smokeCol * smoke + fire, smoke);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
