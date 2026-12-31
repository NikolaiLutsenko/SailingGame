// The ground under a palm on the sand (World/FloraMeshes.GroundPatch, MECHANICS.md M19.15; the user: a palm standing
// on bare yellow sand catches the eye — under a real one lie roots, dry leaves and darker earth, "not the same each
// time"). A flat ragged disc laid over the terrain, blended over the sand (soft edge, no hard outline): the terrain's own
// litter layer and its dark forest floor (the terrain arrays, in the terrain's coordinates, as IslandCliff), mixed by a
// noise and a hash of the patch's place, with dark roots running out from the middle. Instanced by IslandFlora.
Shader "SailingGame/GroundPatch"
{
    Properties
    {
        _LitterLayer ("Litter layer (terrain array slice)", Float) = 15
        _DarkLayer ("Dark earth layer (slice)", Float) = 2
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent-100" "RenderPipeline" = "UniversalPipeline" }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Off
            Offset -2, -2

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "../WeatherFog.hlsl"
            #include "../IslandPBR.hlsl"

            TEXTURE2D_ARRAY(_IslandAlbedoArr); SAMPLER(sampler_IslandAlbedoArr);
            TEXTURE2D_ARRAY(_IslandNormalArr); SAMPLER(sampler_IslandNormalArr);
            float4 _IslandLayerST[16];
            float4 _IslandLayerTint[16];
            float4 _IslandMapOrigin, _LandWorld, _SceneWorld;
            TEXTURE2D(_IslandAOTex); SAMPLER(sampler_IslandAOTex);
            float4 _IslandAOParams;
            CBUFFER_START(UnityPerMaterial)
            float _LitterLayer, _DarkLayer;
            CBUFFER_END
            float _GroundPatchDebug;   // -patchDebug: solid magenta, coverage as is

            struct Attributes
            {
                float4 positionOS : POSITION;
                float4 color      : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float2 os         : TEXCOORD1;   // the patch's own plane, ≈ −1 … 1
                half edge         : TEXCOORD2;
                half fogFactor    : TEXCOORD3;
                nointerpolation float4 rnd : TEXCOORD4;   // per patch
            };

            float Hash21(float2 p) { p = frac(p * float2(0.1031, 0.1030)); p += dot(p, p.yx + 33.33); return frac((p.x + p.y) * p.x); }
            #include "../CellHash.hlsl"
            float ValueNoise(float2 p)
            {
                float2 c = floor(p), f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(CellHash(c), CellHash(c + float2(1, 0)), f.x), lerp(CellHash(c + float2(0, 1)), CellHash(c + float2(1, 1)), f.x), f.y);
            }

            Varyings vert(Attributes v)
            {
                UNITY_SETUP_INSTANCE_ID(v);
                Varyings o = (Varyings)0;
                VertexPositionInputs pos = GetVertexPositionInputs(v.positionOS.xyz);
                // the terrain's own LOD lifts and drops its surface by decimetres far off: the patch's depth is taken
                // nearer the camera (0.3 m + 0.4 % of the distance), so it is never lost under the sand
                float3 toCam = _WorldSpaceCameraPos - pos.positionWS;
                float dcam = length(toCam);
                float4 csNear = TransformWorldToHClip(pos.positionWS + toCam / max(dcam, 1e-3) * (0.3 + dcam * 0.004));
                o.positionCS = float4(pos.positionCS.xy, csNear.z / csNear.w * pos.positionCS.w, pos.positionCS.w);
                o.positionWS = pos.positionWS;
                o.os = v.positionOS.xz;
                o.edge = (half)v.color.a;
                o.fogFactor = ComputeFogFactor(pos.positionCS.z);
                float2 org = float2(UNITY_MATRIX_M._m03, UNITY_MATRIX_M._m23);
                if (_SceneWorld.w > 0.5) org = floor((org + _SceneWorld.xz) * 2.0) * 0.5;   // the same in every piece of the world (#354)
                o.rnd = float4(Hash21(org * 0.37), Hash21(org * 0.71 + 5.3), Hash21(org * 1.13 + 9.1), Hash21(org * 0.53 + 2.7));
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float3 onMap = i.positionWS - _IslandMapOrigin.xyz, p = onMap + _LandWorld.xyz;
                float dist = distance(_WorldSpaceCameraPos, i.positionWS);
                uint ll = (uint)_LitterLayer, dl = (uint)_DarkLayer;
                half4 litter = SAMPLE_TEXTURE2D_ARRAY(_IslandAlbedoArr, sampler_IslandAlbedoArr, p.xz * _IslandLayerST[ll].x, ll);
                half4 dark = SAMPLE_TEXTURE2D_ARRAY(_IslandAlbedoArr, sampler_IslandAlbedoArr, p.xz * _IslandLayerST[dl].x, dl);
                litter.rgb *= (half3)_IslandLayerTint[ll].rgb;
                dark.rgb *= (half3)_IslandLayerTint[dl].rgb;
                // dry leaves (yellow-brown) on most of it, darker earth near the foot, the mix differing patch to patch
                // (first try: the litter as it is — it read the sand's own colour and the patch vanished)
                // brown, not the layers' own green: the forest floor's green read as the palm's shadow and the patch was lost;
                // the layers give the grain, the colour is dry leaves and earth
                half lumL = dot(litter.rgb, half3(0.3h, 0.59h, 0.11h)), lumD = dot(dark.rgb, half3(0.3h, 0.59h, 0.11h));
                // M19.18 (the user: the roots patch "a little less saturated"): (1.45, 1.05, 0.6) / (1.1, 0.78, 0.5) → greyer browns
                half3 dryLeaves = lumL * half3(1.27h, 1.04h, 0.78h);
                dark.rgb = lumD * half3(1.02h, 0.85h, 0.68h);
                float r = length(i.os);
                float mixD = saturate(0.3 + 0.6 * i.rnd.x * (1.0 - r) + 0.6 * (ValueNoise(p.xz / 1.3 + i.rnd.y * 40.0) - 0.5));
                half3 albedo = lerp(dryLeaves, dark.rgb, (half)mixD);

                // roots: 6–11 dark lines running out from the middle, wavering, thinning
                float n = 6.0 + floor(i.rnd.z * 6.0);
                float ang = atan2(i.os.y, i.os.x) / 6.2831853 + 0.5;
                float wav = 0.35 * (ValueNoise(float2(r * 4.0, ang * n) + i.rnd.w * 31.0) - 0.5);
                float lane = abs(frac(ang * n + wav) - 0.5) * 6.2831853 * r / n;   // across the root, in patch units
                float width = lerp(0.045, 0.012, saturate(r / 0.8));
                half root = (half)(saturate(1.0 - lane / width) * smoothstep(0.85, 0.35, r) * smoothstep(0.06, 0.12, r)
                                   * step(0.25, ValueNoise(float2(ang * n * 3.0, r * 2.0) + i.rnd.x * 13.0)));
                albedo = lerp(albedo, half3(0.1h, 0.08h, 0.065h), root);

                // coverage: the soft edge, broken into tufts and bare spots by a noise; the roots stay solid
                half cover = i.edge * (half)saturate(0.7 + 1.0 * (ValueNoise(p.xz / 0.7 + i.rnd.w * 23.0) - 0.4));
                half alpha = saturate(max(cover * 0.9h, root * i.edge * 1.5h));
                alpha *= (half)(1.0 - smoothstep(450.0, 650.0, dist));   // gone before IslandFlora stops drawing it

                SurfaceData sd = (SurfaceData)0;
                half ao = _IslandAOParams.x > 0.0 ? SAMPLE_TEXTURE2D(_IslandAOTex, sampler_IslandAOTex, onMap.xz * _IslandAOParams.x).r : 1.0h;
                albedo *= lerp(1.0h, ao, (half)_IslandAOParams.z);
                sd.albedo = albedo;
                sd.smoothness = 0.05h;
                sd.occlusion = lerp(1.0h, ao, (half)_IslandAOParams.y);
                sd.alpha = 1.0h;

                half2 tn = (SAMPLE_TEXTURE2D_ARRAY(_IslandNormalArr, sampler_IslandNormalArr, p.xz * _IslandLayerST[ll].x, ll).rg * 2.0h - 1.0h) * 0.6h;
                InputData d = (InputData)0;
                d.positionWS = i.positionWS;
                d.positionCS = i.positionCS;
                d.normalWS = normalize(half3(tn.x, 1.0h, tn.y));
                d.viewDirectionWS = GetWorldSpaceNormalizeViewDir(i.positionWS);
                d.shadowCoord = TransformWorldToShadowCoord(i.positionWS);
                d.fogCoord = InitializeInputDataFog(float4(i.positionWS, 1.0), i.fogFactor);
                d.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.positionCS);
                d.bakedGI = SampleSH(d.normalWS);
                d.shadowMask = half4(1, 1, 1, 1);

                half4 color = TerrainFragmentPBR(d, sd);
                color.rgb = LandFog(LandVapour(color.rgb, d.positionWS), d.viewDirectionWS, d.fogCoord);   // M19.18: the land's haze (WeatherFog.hlsl)
                if (_GroundPatchDebug > 2.5) return half4(color.rgb, 1.0h);
                if (_GroundPatchDebug > 1.5) return half4(albedo, 1.0h);
                if (_GroundPatchDebug > 0.5) return half4(1, 0, 1, alpha);
                return half4(color.rgb, alpha);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
