// The sea among the ice (World/IceRenderer, MECHANICS.md M21.6): dirty slush and little bits of ice between the floes, and
// far off the floes themselves, as a picture (the same floes as the slabs near the camera). A second material on the
// sea's own mesh, moved by the same function: it lies exactly on the sea. Not in the sea's own shader: tried in #28, it made
// all the northern water dearer, the open one too (up to 5 ms; MECHANICS.md M21.6).
Shader "SailingGame/IceSlush"
{
    SubShader
    {
        Tags { "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent-9" }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull Back
            ZWrite Off
            ZTest LEqual
            Offset 0, -2
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "../OceanCommon.hlsl"
            #include "../WeatherFog.hlsl"
            #include "../SunShadow.hlsl"
            #include "../NightGlow.hlsl"
            #include "../IceOnSea.hlsl"

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 baseFog    : TEXCOORD1;   // xy: the place before the waves moved it
            };

            Varyings vert(float4 positionOS : POSITION)
            {
                Varyings o;
                float height;
                o.positionWS = OceanDisplacedWorldPos(positionOS.xyz, o.baseFog.xy, height);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.baseFog.z = ComputeFogFactor(o.positionCS.z);
                o.positionCS = OceanPinToFarPlane(o.positionCS);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float3 posWS = i.positionWS;
                float2 xz = i.baseFog.xy;
                float sheet = IceMaskDepth(sampler_LinearClamp, posWS.xz);
                half4 look, ice = IceOnSea(xz, sheet, look);
                clip(min(ice.a - 0.01, ICE_SEA_ENDS - sheet));
                clip(OceanInsideHull(posWS) ? -1.0 : 1.0);

                float4 turb;
                float3 N = OceanNormal(xz, turb, 0.0, 1.0 - OceanWakeSample(xz).w), V = GetWorldSpaceNormalizeViewDir(posWS);      // the ice lies on the waves
                float4 shadowCoord = TransformWorldToShadowCoord(posWS);
                Light sun = GetMainLight();
                [branch] if (!(BEYOND_SHADOW_FAR(shadowCoord))) sun.shadowAttenuation = SunShadowSoft(shadowCoord, posWS);
                half cloudShade = CloudShadow(posWS), shade = min(min(sun.shadowAttenuation, LandShade(posWS)), cloudShade);
                ice.rgb = IceOnSeaLit(ice.rgb, look, N, V, sun.direction, sun.color * CloudGapTint(cloudShade) * shade) + ice.rgb * IceGlow(posWS, N);
                return half4(LandFog(ice.rgb, V, InitializeInputDataFog(float4(posWS, 1.0), i.baseFog.z)), ice.a);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
