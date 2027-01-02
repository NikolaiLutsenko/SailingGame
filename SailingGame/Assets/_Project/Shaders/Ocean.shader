Shader "SailingGame/Ocean"
{
    Properties
    {
        [Header(Water Color)]
        _DeepColor ("Deep Color", Color) = (0.01, 0.07, 0.16, 1)
        _ScatterColor ("Scatter Color (light inside water)", Color) = (0.0, 0.42, 0.42, 1)
        _BubbleColor ("Bubble Color", Color) = (0.0, 0.3, 0.32, 1)
        // These defaults are the game's numbers: Create Game Scene makes Ocean.mat anew from them, tuning kept only in the
        // .mat is lost. The scatters here and _SunWater: x0.8 on 2026-12-14 (the user, MECHANICS.md M8.10)
        _WavePeakScatter ("Wave Peak Scatter (backlit crests)", Range(0, 5)) = 2
        _FaceScatter ("Wave Face Scatter (turquoise crests)", Range(0, 3)) = 0.8
        _ViewScatter ("View Scatter (wave faces)", Range(0, 2)) = 0.36
        _BubbleDensity ("Bubble Density", Range(0, 1)) = 0.25
        _ScatterHeightScale ("Scatter Height Scale (m)", Float) = 1.5

        [Header(Transparency)]
        _Clarity ("Water Clarity (m)", Range(0.2, 20)) = 6
        _ObjectClarity ("Clarity For Things In The Water: hulls, wrecks (m)", Range(0.2, 20)) = 1.8
        _Absorption ("Absorption (per channel, red goes first)", Color) = (1.0, 0.32, 0.2, 1)
        _RefractionStrength ("Refraction Strength", Range(0, 0.2)) = 0.04

        [Header(Reflection and Sun)]
        _ReflectionStrength ("Sky Reflection Strength", Range(0, 2)) = 1
        _Roughness ("Roughness (near)", Range(0.01, 0.5)) = 0.06
        _RoughnessDistance ("Roughness Growth With Distance", Range(0, 0.002)) = 0.0004
        _SunSpecular ("Sun Specular", Range(0, 5)) = 1.5
        _GlitterWind ("Glitter Width By The Wind (1 = real sea)", Range(0.3, 2)) = 1
        _GlitterDistance ("Glitter Widens Over (m)", Range(50, 3000)) = 600

        [Header(Sunlit water)]
        _SunWaterColor ("Sunlight Coming Back Out Of The Water", Color) = (0.01, 0.036, 0.042, 1)
        _SunWater ("Sunlit Water Strength", Range(0, 4)) = 0.8
        _SkyWater ("... And Of The Sky's Light (shade too)", Range(0, 4)) = 1

        [Header(Foam)]
        _FoamColor ("Foam Color", Color) = (0.9, 0.95, 0.95, 1)
        _FoamCoverage ("Foam Coverage", Range(0, 1)) = 0.6
        _FoamScale ("Foam Contrast", Range(0.5, 10)) = 4.8
        _FoamFadeDistance ("Foam Fade Distance (m)", Float) = 900
        _FoamNoiseScale ("Foam Noise Scale", Float) = 0.6
        _ContactFoamWidth ("Rock Contact Foam Width (m)", Range(0, 4)) = 1.2
        _ContactFoamStrength ("Rock Contact Foam Strength", Range(0, 1)) = 0.85

        [Header(Shallows and Shore (map from World IslandMap))]
        _ShallowColor ("Shallow Water Color (light from a sandy floor)", Color) = (0.14, 0.70, 0.64, 1)
        _ShallowStrength ("Shallow Color Strength", Range(0, 3)) = 1
        _ShallowFade ("Shallow Color Fade Depth (m)", Range(0.5, 30)) = 9
        _SurfWidth ("Surf Width From The Shore (m)", Range(0, 120)) = 40
        _SurfSpacing ("Surf Line Spacing (m)", Range(2, 40)) = 11
        _SurfSpeed ("Surf Speed Toward The Shore (m/s)", Range(0, 6)) = 2.2
        _SurfStrength ("Surf Strength", Range(0, 1)) = 0.85
        _ShoalFoamDepth ("Foam Over Reefs Shallower Than (m)", Range(0, 4)) = 1.3
        _LandReflectColor ("Islands In The Mirror (lit colour)", Color) = (0.07, 0.11, 0.06, 1)
    }

    SubShader
    {
        // Transparent queue: drawn after opaques so it can read the scene colour/depth beneath it
        Tags { "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent-10" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "OceanCommon.hlsl"
        #include "OceanMirror.hlsl"
        #include "IceMask.hlsl"

        CBUFFER_START(UnityPerMaterial)
            half4 _DeepColor;
            half4 _ScatterColor;
            half4 _BubbleColor;
            half _WavePeakScatter;
            half _FaceScatter;
            half _Clarity;
            half _ObjectClarity;
            half4 _Absorption;
            half _RefractionStrength;
            half _ViewScatter;
            half _BubbleDensity;
            float _ScatterHeightScale;
            half _ReflectionStrength;
            half _Roughness;
            float _RoughnessDistance;
            half _SunSpecular;
            half _GlitterWind;
            float _GlitterDistance;
            half4 _SunWaterColor;
            half _SunWater;
            half _SkyWater;
            half4 _FoamColor;
            half _FoamCoverage;
            half _FoamScale;
            float _FoamFadeDistance;
            float _FoamNoiseScale;
            half _ContactFoamWidth;
            half _ContactFoamStrength;
            half4 _ShallowColor;
            half _ShallowStrength;
            float _ShallowFade;
            float _SurfWidth;
            float _SurfSpacing;
            float _SurfSpeed;
            half _SurfStrength;
            float _ShoalFoamDepth;
            half4 _LandReflectColor;
        CBUFFER_END
        float _OceanShoalFoam;   // global: the shoaling foam's coverage (IslandMap, SEA window; M8.12)
        // M19.26 (global, IslandMap.PushSeabedCut): x = the length of water (m) past which nothing of the sea floor
        // shows (0 = as before); the terrain does not draw the floor a little past it
        float4 _SeabedCut;
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile_fog
            // #118: the rain's code only while the weather's setting has rain (RainEffect); without it the shader is
            // small enough for weak cards (≈ 2 ms of GPU on a GTX 1050 Ti at 1080p, though the code did not run)
            #pragma multi_compile_fragment _ OCEAN_RAIN
            // #118: the sea's anisotropic filtering, the player's setting (GameSettings.SeaAniso; OceanCommon.hlsl)
            #pragma multi_compile_fragment _ OCEAN_ANISO_1 OCEAN_ANISO_2 OCEAN_ANISO_4 OCEAN_ANISO_8 OCEAN_ANISO_16

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"

            #include "WeatherFog.hlsl"
            #include "SunShadow.hlsl"
            #include "FarIslands.hlsl"
            #include "IceMirror.hlsl"
            #include "CloudsCommon.hlsl"
            #include "NightSky.hlsl"
            #include "NightGlow.hlsl"
            #include "OceanMirrorTrace.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float2 baseXZ     : TEXCOORD1;
                float  height     : TEXCOORD2;
                float  fogCoord   : TEXCOORD3;
                float  windH      : TEXCOORD4;   // #164: the wind waves' height over the long waves' base (crests' glow, foam)
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                o.positionWS = OceanDisplacedWorldPos(v.positionOS.xyz, o.baseXZ, o.height, o.windH);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.fogCoord = ComputeFogFactor(o.positionCS.z);
                o.positionCS = OceanPinToFarPlane(o.positionCS);
                return o;
            }

            float Ocean_D_GGX(float NdotH, float a)
            {
                float a2 = a * a;
                float d = NdotH * NdotH * (a2 - 1.0) + 1.0;
                return a2 / (PI * d * d + 1e-6);
            }

            float Ocean_G_SchlickGGX(float x, float a)
            {
                float k = a * 0.5;
                return x / (x * (1.0 - k) + k);
            }

            // Rain on the sea (Weather/RainEffect, MECHANICS.md M17.9)
            Texture2D<float4> _RainMap;   // r: weak; g: heavy; b: how far down heavy reaches
            float4 _RainSea;              // xy: downwind × the rain's slant; z, w: weak, heavy drawn (0 both — no rain)

            Texture2D<float4> _RainAround;   // one pixel, rgb: the haze's colour of all sides (Weather/RainPass)
            float4 _RainSeaLook;          // x: how much less the sea mirrors in the heaviest rain, 0..1; y, z: the map's
                                          // heavy and weak rain's extinction, 1/m; w: 1 — it is snow

            // How much rain hides what the sea mirrors along R, 0..1 (2026-12-10, the user: at sunset the sea below a
            // shower mirrored the orange sky as if there were no rain in the way)
            float RainInMirror(float3 pos, float3 R)
            {
                float base = max(_CloudLayer.x, 100.0), up = max(R.y, 0.12);   // (a rough sea mirrors no flatter)
                float len = min(base / up, 12000.0), od = 0.0;
                [unroll] for (int q = 0; q < 2; q++)
                {
                    float t = (q + 0.5) * 0.5 * len, f = saturate(up * t / base), down = 1.0 - f;
                    float2 uv = (pos.xz + R.xz * t + _RainSea.xy * (base * down * down) - _CloudMapRect.xy) * _CloudMapRect.z;
                    float4 m = all(abs(uv - 0.5) < 0.495) ? _RainMap.SampleLevel(cloud_linear_clamp_sampler, uv, 4.0) : 0.0;
                    float floorAt = 1.0 - m.b - 0.35 * m.b * m.b;
                    od += m.g * smoothstep(floorAt - 0.35, floorAt + 0.35, f) * _RainSeaLook.y + m.r * _RainSeaLook.z;
                }
                return 1.0 - exp(-1.5 * od * len * 0.5);
            }

            float3 RainHash(float3 p)
            {
                p = frac(p * float3(0.1031, 0.1030, 0.0973));
                p += dot(p, p.yxz + 33.33);
                return frac((p.xxy + p.yzz) * p.zyx);
            }

            // The slope of the rings the drops leave, two sizes of cells, a drop in each at its own time
            float2 RainRings(float2 xz, float amount)
            {
                float2 slope = 0.0;
                [unroll] for (int ring = 0; ring < 2; ring++)
                {
                    float2 g = xz * (ring == 0 ? 1.6 : 2.9) + ring * 17.3, cell = floor(g);
                    cell -= 289.0 * floor(cell / 289.0);
                    float clock = _OceanTime * 1.5 + RainHash(float3(cell, 3.0)).x * 7.0, life = frac(clock);
                    float3 r3 = RainHash(float3(cell, fmod(floor(clock), 97.0) + 11.0));
                    float2 d = frac(g) - (0.35 + 0.3 * r3.xy);
                    float r = length(d), wave = (r - life * 0.32) / 0.06;
                    slope += step(r3.z, amount) * d / max(r, 1e-3) * (wave * exp(-wave * wave) * (1.0 - life));
                }
                return slope;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float3 posWS = i.positionWS;
                clip(OceanInsideHull(posWS) ? -1.0 : 1.0);
                UNITY_BRANCH
                if (_IceMaskRect.w > 0.5) clip(ICE_SEA_ENDS - IceMaskDepth(sampler_LinearClamp, posWS.xz));
                float3 V = GetWorldSpaceNormalizeViewDir(posWS);
                float dist = distance(_WorldSpaceCameraPos, posWS);

                float4 turb;
                float4 wake = OceanWakeSample(i.baseXZ);
                // #118: the turbulence only where the crests' foam can be (it fades out by _FoamFadeDistance; the
                // undisplaced point is a few m off the drawn one, hence the margin)
                float3 N = OceanNormal(i.baseXZ, turb, _FoamFadeDistance + 25.0, 1.0 - wake.w);

                // Rain: rings by the camera; a rougher, duller mirror everywhere it falls
                // (snow leaves no mark on the sea, M17.13: it only hides the sun and the sky it mirrors)
                float rainHit = 0.0, rainMirror = 0.0, pitted = 0.0;
            #if defined(OCEAN_RAIN)
                [branch] if (_RainSea.z + _RainSea.w > 0.0)
                {
                    float2 ruv = (posWS.xz + _RainSea.xy * _CloudLayer.x - _CloudMapRect.xy) * _CloudMapRect.z;
                    [branch] if (all(abs(ruv - 0.5) < 0.495))
                    {
                        float4 rm = _RainMap.SampleLevel(cloud_linear_clamp_sampler, ruv, 1.0);
                        float down = smoothstep(0.3, 0.0, 1.0 - rm.b - 0.35 * rm.b * rm.b);   // virga ends above the sea
                        rainHit = max(0.3 * rm.r * _RainSea.z, pow(saturate(rm.g), 0.7) * smoothstep(0.02, 0.1, rm.g) * _RainSea.w * down);
                        rainHit = saturate(rainHit);   // by how strong the rain is (2026-12-10, the user)
                        pitted = rainHit * (1.0 - _RainSeaLook.w);
                    }
                    [branch] if (pitted > 0.02 && dist < 60.0)
                    {
                        float2 rings = RainRings(posWS.xz, pitted) * (0.9 * saturate((60.0 - dist) / 45.0));
                        N = normalize(N + float3(rings.x, 0.0, rings.y));
                    }
                }
            #endif

                // M8.5: past the shadows' reach URP answers "lit" only after all the soft shadow's taps: not taken there
                float4 shadowCoord = TransformWorldToShadowCoord(posWS);
                Light mainLight = GetMainLight();
                [branch] if (_OceanNoSkip > 0.5 || !(BEYOND_SHADOW_FAR(shadowCoord)))
                    mainLight.shadowAttenuation = SunShadowSoft(shadowCoord, posWS);
                mainLight.shadowAttenuation = min(mainLight.shadowAttenuation, LandShade(posWS));
                float3 L = mainLight.direction;
                half cloudShade = CloudShadow(posWS);
                // The ships' shadows on the sea 20% darker (2026-12-09, the user; the clouds' are darker by their own
                // strength, WeatherClouds.shadowStrength)
                half castShade = saturate(1.0h - (1.0h - mainLight.shadowAttenuation) * 1.2h);
                // Both shut out the same sun: the darker wins, they do not multiply. Under a cloud's full shadow the
                // ship's is gone (there is no sun left to cast it; 2026-12-09, the user); under a thin one it shows
                // only as far as it is darker
                half shadow = min(castShade, cloudShade);
                half3 lightColor = mainLight.color * CloudGapTint(cloudShade);

                // M19.18 (the user: the sea "too sharp, the farther from the ship the worse and less real"): far away
                // one pixel covers many ripples, and the real sea there is their average — a smooth, brighter mirror of
                // the sky by the horizon. Per pixel the bumpy normal flipped the Fresnel between the dark deep water and
                // the bright sky: a hard salt-and-pepper speckle. For the Fresnel and the sky's reflection the normal is
                // calmed toward up with distance (from 120 m, 55 % by 1.5 km); the sun's glitter keeps the full normal
                float farCalm = OceanFarCalm(dist);
                float3 Nv = normalize(lerp(N, float3(0.0, 1.0, 0.0), farCalm));
                float NdotV = max(dot(Nv, V), 1e-4);
                float NdotL = saturate(dot(N, L));
                float3 H = normalize(L + V);
                float NdotH = saturate(dot(N, H));

                float fresnel = 0.02 + 0.98 * pow(abs(1.0 - NdotV), 5.0);

                // --- Sky reflection
                float roughness = saturate(_Roughness + dist * _RoughnessDistance + 0.1 * pitted);
                float3 R = reflect(-V, Nv);
                R.y = abs(R.y);
                // The sky and the clouds in it (their undersides, from the cloud maps)
                half3 skyMirror = GlossyEnvironmentReflection(R, sqrt(roughness), 1.0);
                [branch] if (_NightSky.x > 0.0)   // the northern lights (M17.14)
                    skyMirror += AuroraLight(R, 1.0 + 4.0 * saturate(roughness * 3.0));
                half3 reflection = CloudReflectionMap(posWS, R, skyMirror) * _ReflectionStrength;   // #118: from the mirror maps
                // Under a cloud's shadow the sea's mirror dims a little too: far away the sea is almost all reflection,
                // and the clouds' shadows vanished there (2026-12-09; 0.6 before the clouds were mirrored)
                // (toward the sun more: the glow round it, mirrored at full in the shade, read as sunshine; 2026-12-10, the user)
                half glow = saturate(dot(R, L));
                glow *= glow;
                reflection *= lerp(1.0h, cloudShade, 0.35h + 0.3h * glow * glow);

                reflection *= 1.0 - 0.45 * _RainSeaLook.x * pitted;   // pitted by the drops

            #if defined(OCEAN_RAIN)
                [branch] if (_RainSea.z + _RainSea.w > 0.0 && _CloudReflect.a > 0.0 && fresnel > 0.05)
                {
                    rainMirror = RainInMirror(posWS, R);
                    reflection = lerp(reflection, (half3)_CloudReflect.rgb * (0.9 * _ReflectionStrength), rainMirror);
                }
            #endif

                // Islands in the mirror (2026-12-09, the user: a bright strip of sky under the island): the reflected
                // ray walks the island map's top — the ground and the crowns of the woods on it (IslandMap.AddCanopy;
                // the bare ground alone left the sky under every wood) — in steps growing ×1.25 from 10 m, to ~2.6 km,
                // then halves the last step four times for a clean edge; where it goes under, the mirror shows the
                // island — a dark green, fogged by the way there — instead of the sky
                // PLAN_Perf step 4 (2026-12-10; the mirror cost 0.28 ms of GPU at 3440×1440): the water map also holds the
                // distance to the shore (.y, m). Where it is far, the ray jumps that far at once (less a 15 m margin for
                // the blur and the crowns over the shore), so it cannot pass over land, and over the open sea it is done
                // in 2–3 steps instead of 26. The ×1.25 schedule and the reach (~2.6 km) are the old ones
                // The icebergs in the north: their models upside down, IceMirror.hlsl
                // #165, #169: the ships and the islands in the mirror take their own calmer normal (2026-12-14, the user:
                // "barely a silhouette"): with the full one every ripple sent each pixel's ray its own way and the picture
                // broke into specks. Towards up by _OceanShipMirrorCalm the swell still bends it into a wavy but whole one;
                // its Fresnel from the same normal, × _OceanShipMirrorBoost. The sky keeps the full normal
                float3 Nm = normalize(lerp(N, float3(0.0, 1.0, 0.0), _OceanShipMirrorCalm));
                // its Fresnel from the full normal (2026-12-14, the user: the mirror sat in a smooth patch with the ripples all
                // round it): the picture stays whole, its brightness ripples like the sea's
                half mirFresnel = (half)saturate(fresnel * _OceanShipMirrorBoost);

                // --- Subsurface scattering (Atlas, GDC 2019)
                half3 ambient = SampleSH(float3(0, 1, 0));
                // #164: the glow is for the wind's thin crests, not the swell's: the shorter cascades' height alone
                // (windH, from the vertex). Tried before: the long cascade blurred over ~60 m (left a fifth to a third of
                // the swell glowing), the swell's 16 strongest waves summed in the vertex (bands of foam and glow)
                float3 isle = OceanIslandSample(i.baseXZ);
                float h = max(0.0, i.windH) * 1.1 / max(_ScatterHeightScale, 0.01);   // ×1.1: the wind waves alone lost ~10% (#164)
                float k1 = _WavePeakScatter * h * pow(saturate(dot(L, -V)), 4.0) * pow(saturate(0.5 - 0.5 * dot(L, N)), 3.0);
                float k2 = _ViewScatter * pow(abs(NdotV), 2.0);
                float k3 = _BubbleDensity * NdotL;
                // Thin upper parts of the waves glow turquoise regardless of sun position
                float k4 = _FaceScatter * pow(saturate(h), 1.5) * saturate(dot(N, V)) * (0.35 + 0.65 * saturate(dot(N, L) * 0.5 + 0.5));
                half3 scatter = (k1 + k2 + k4) * _ScatterColor.rgb * lightColor * lerp(0.4, 1.0, shadow)
                              + k3 * _BubbleColor.rgb * lightColor * shadow
                              + _DeepColor.rgb * (ambient + lightColor * 0.15);

                // --- Shallows (PLAN_MapGen step 3, M19.5): sunlight comes back up from a near sea floor, so the water
                // over a shallow glows turquoise (bright over sand, dull over mud and rock) and fades with depth. It is
                // light inside the water: it shows where the bottom itself is already lost (deeper than ~3 m)
                float floorDepth = max(0.0, -isle.x);
                // The depth is read off the water by eye (the user, 2026-12-28): bright to 3 m, half by 5 m, and where every ship
                // passes (8.5 m, Trinidad) under a tenth is left
                float shoalFade = 1.6 / max(_ShallowFade, 0.1);
                half shallow = exp(-pow(floorDepth * shoalFade, 2.0)) * _ShallowStrength * lerp(0.35h, 1.0h, (half)isle.z);
                float2 farShoal = FarShoal(posWS.xz);   // past the terrain (M22.10)
                shallow = lerp(shallow, exp(-pow(farShoal.y * shoalFade, 2.0)) * _ShallowStrength * 0.6h, (half)farShoal.x);
                floorDepth += 10.0 * farShoal.x;   // no reef's foam there
                scatter += _ShallowColor.rgb * (ambient + lightColor * saturate(L.y) * lerp(0.35h, 1.0h, shadow)) * shallow;

                // --- Sun specular (GGX): sparkles near the camera, broad glitter far away
                // The path's width is the wind's (2026-12-10): the waves too small or too far to be seen one by one spread
                // the sun's mirror by their slopes, whose variance grows with the wind (Cox–Munk). A calm's path is narrow
                // and bright, a fresh wind's wide. (It only widened with the distance, up to no path at all from ~2 km)
                float slopeVar = 0.003 + 0.00512 * _OceanWindDir.z;
                float farAlpha = sqrt(2.0 * slopeVar) * _GlitterWind;
                float a = lerp(_Roughness, max(farAlpha, _Roughness), 1.0 - exp(-dist / max(_GlitterDistance, 1.0)));
                a = clamp(lerp(a, max(a, 0.4), pitted), 0.002, 1.0); // GGX alpha
                float spec = Ocean_D_GGX(NdotH, a) * Ocean_G_SchlickGGX(NdotL, a) * Ocean_G_SchlickGGX(NdotV, a) / (4.0 * NdotV);
                spec = min(spec, 200.0); // avoid fireflies
                // The glint's Fresnel by the angle between the view and the half vector (the microfacet that mirrors
                // the sun), not by N·V: far away N·V is near 0, that Fresnel ≈ 1, and the high sun's broad lobe lit
                // the whole far sea white (2026-12-09, the user: "why is the water overexposed"; at a 60° sun 0.77
                // against the right 0.05). Toward a low sun V·H is small too: the glitter path keeps its full shine
                float VdotH = saturate(dot(V, H));
                float fresnelSun = 0.02 + 0.98 * pow(1.0 - VdotH, 5.0);
                // No glint in a cloud's shade: the shadow is softened for the eye (shadowStrength), a fifth to two fifths of the
                // sun is left in it, but through a thick cloud there is no sun to mirror (2026-12-10, the user)
                half glintShade = min(castShade, cloudShade * smoothstep(0.1h, 0.7h, cloudShade));
                half3 specular = (lightColor + (half3)_LowSunPath.rgb * CloudGapTint(cloudShade)) * spec * fresnelSun * NdotL * glintShade * _SunSpecular * (1.0 - _RainSeaLook.x * rainHit);

                specular *= _NightSky.y > 0.0 ? _NightSky.z : 1.0;   // a low moon's path brighter; none by the northern lights

                // --- Transparency: what is under the surface, absorbed with depth (red first, then green)
                float2 screenUV = GetNormalizedScreenSpaceUV(i.positionCS);
                float waterEye = LinearEyeDepth(i.positionCS.z, _ZBufferParams);
                float sceneEyeFlat = LinearEyeDepth(SampleSceneDepth(screenUV), _ZBufferParams);
                // The edge of something standing before the sea (a rope, a palm, the hull): with MSAA the water fills only a
                // part of the pixel, and the depth texture holds the thing's depth, in front of the water. The water read as
                // 0 m thick, all contact foam: a whitish outline 1 px wide (2026-12-10, the user). What is under the water is
                // taken from the neighbour pixel that sees farthest
                bool edgePixel = sceneEyeFlat < waterEye;
                [branch] if (edgePixel)
                {
                    float2 px = _ScaledScreenParams.zw - 1.0;
                    float2 edgeUV = screenUV;
                    [unroll] for (int ey = -1; ey <= 1; ey++)
                    [unroll] for (int ex = -1; ex <= 1; ex++)
                    {
                        float2 uvN = edgeUV + float2(ex, ey) * px;
                        float eyeN = LinearEyeDepth(LoadSceneDepth(uint2(uvN * _ScaledScreenParams.xy)), _ZBufferParams);
                        if (eyeN > sceneEyeFlat) { sceneEyeFlat = eyeN; screenUV = uvN; }
                    }
                    edgePixel = sceneEyeFlat < waterEye;   // still nothing behind the water: taken as deep below
                }
                // #118: nothing under the water in the depth texture (the open sea, at the far plane), the horizon, or an
                // edge with nothing behind: the water is opaque there — the refracted reads, the floor's position, the
                // island map and the scene's colour are skipped (they came to transmittance 0 there anyway)
                float3 transmittance = 0.0;
                half3 underwater = scatter;
                [branch] if (!edgePixel && dist <= 5000.0 && sceneEyeFlat < _ProjectionParams.z * 0.99)
                {
                    float2 refractUV = screenUV + N.xz * _RefractionStrength * saturate((sceneEyeFlat - waterEye) * 0.5) / (1.0 + dist * 0.01);
                    float sceneRaw = SampleSceneDepth(refractUV);
                    float sceneEye = LinearEyeDepth(sceneRaw, _ZBufferParams);
                    if (sceneEye < waterEye) // refracted sample is in front of the water: don't refract
                    {
                        refractUV = screenUV;
                        sceneRaw = SampleSceneDepth(screenUV);
                        sceneEye = sceneEyeFlat;
                    }
                    float thickness = max(0.0, sceneEye - waterEye) * dist / max(waterEye, 1e-3);
                    // In a wave's trough the water over the sea floor is thinner along the view ray, and the bottom showed
                    // through for a moment (2026-12-09, the user): the path is at least the one from the MEAN sea level
                    // (the undisplaced surface) down to what is under the water, along the view
                    float3 underWS = ComputeWorldSpacePosition(refractUV, sceneRaw, UNITY_MATRIX_I_VP);
                    float meanDepth = max(0.0, (posWS.y - i.height) - underWS.y);
                    thickness = max(thickness, meanDepth / max(V.y, 0.25));
                    transmittance = exp(-thickness * _Absorption.rgb * (3.0 / max(_Clarity, 0.01)));
                    transmittance *= exp(-pow(meanDepth * shoalFade, 3.0));   // the floor goes with that light: 0.86 at 3 m, 0.03 at 8.5 m
                    // M8.8 (2026-12-12, the user: through the water the whole pale bottom of a hull showed, the ships read as
                    // "loaves"): what hangs in the water above the sea floor — a hull, a wreck — fades much sooner than the
                    // floor: its own clarity (_ObjectClarity), and the sunlight that lights it had to come down to it first
                    // (+ its depth below the mean surface). 1.8 m (1.25 -> 2.6 -> 1.8, 2026-12-12 the user: "the middle"): ~1 m of a hull shows, the keel is gone; the
                    // floor of the shallows keeps _Clarity. "Above the floor" by the island map at that point (+ 0.75…2 m)
                    float aboveFloor = underWS.y - OceanIslandSample(underWS.xz).x;
                    float inWater = smoothstep(0.75, 2.0, aboveFloor);
                    [branch] if (inWater > 0.0)
                    {
                        float3 objectT = exp(-(thickness + meanDepth) * _Absorption.rgb * (3.0 / max(_ObjectClarity, 0.01)));
                        transmittance = lerp(transmittance, objectT, inWater);
                    }
                    // M19.26: the last 1 % of the floor's light goes out smoothly over the last 30 % of that length — a
                    // sunlit floor is bright, and even 0.2 % of it showed on dark water as an edge where the terrain stops
                    transmittance *= _SeabedCut.x > 0.0 ? 1.0 - smoothstep(_SeabedCut.x * 0.7, _SeabedCut.x, thickness) : 1.0;
                    transmittance *= 1.0 - farShoal.x;   // the floor itself goes out before the terrain's edge
                    underwater = OceanSceneColorLod(refractUV) * transmittance + scatter * (1.0 - transmittance);
                }

                half3 color = lerp(underwater, reflection, fresnel);
                // #294, B: the islands, ships and smoke from the buffer, the light on this pixel's own ripples kept (Fresnel)
                half4 mirrored = 0.0h;   // the islands' and ships' part of this pixel: rgb their light, a how much
                // the islands past the terrain (M22.10): upside down under the water. They stand a degree over the horizon: far away
                // a ripple would throw the look past them, there the sea is the mean of many
                bool nearModels = _NearIslandMirrorModels > 0.5 && dist < MIRROR_NEAR.y;
                [branch] if (_FarInfo.w > 0.5 && (nearModels || V.y < _FarFlipInfo.x * length(V.xz)))
                {
                    half4 flipped = FarFlipped(posWS, reflect(-V, normalize(lerp(N, float3(0.0, 1.0, 0.0), lerp(_OceanShipMirrorCalm, 0.955, smoothstep(1200.0, 3500.0, dist))))));
                    flipped.rgb *= _ReflectionStrength;
                    flipped *= 1.0h - 0.85h * (half)rainMirror;   // the rain between hides them as upright; it is in the mirrored sky already
                    color = OceanLayMirror(color, underwater, flipped, mirFresnel);
                    mirrored = flipped * mirFresnel;
                }
                // the north's icebergs, upside down too (M21.6)
                [branch] if (_IceFlipInfo.x > 0.5 && V.y < _IceFlipInfo.y * length(V.xz))
                {
                    half4 ice = IceFlipped(posWS, reflect(-V, normalize(lerp(N, float3(0.0, 1.0, 0.0), lerp(_OceanShipMirrorCalm, 0.955, smoothstep(1200.0, 3500.0, dist))))), dist);
                    ice.rgb *= _ReflectionStrength;
                    ice *= 1.0h - 0.85h * (half)rainMirror;
                    color = OceanLayMirror(color, underwater, ice, mirFresnel);
                    mirrored = ice * mirFresnel + mirrored * (1.0h - ice.a);
                }
                [branch] if (_SeaMirrorOn != 0)
                {
                    half4 scene, smoke;
                    OceanReadMirror(i.positionCS.xy, posWS, V, Nm, scene, smoke);
                    color = OceanLayMirror(color, underwater, scene, mirFresnel);
                    color = OceanLayMirror(color, underwater, smoke * (1.0h - 0.4h * (half)pitted), OceanSmokeFresnel(fresnel));
                    mirrored = (scene * mirFresnel + mirrored * (1.0h - scene.a)) * (1.0h - smoke.a * (1.0h - 0.4h * (half)pitted));
                }

                // --- Sunlit water (2026-12-10, the user: not darker shadows but lighter water in the sun): sunlight that
                // comes back out of the depth, none under a cloud's or a ship's shadow; a little of the sky's everywhere.
                // Added on top of the mirror, so the sea is nowhere darker than before. Seen at grazing angles too: a rough
                // sea's facets lean toward the eye and mirror less than a flat one (mean Fresnel, Bruneton 2010)
                float slopeDev = sqrt(slopeVar);
                float seaMirror = 0.02 + 0.98 * pow(1.0 - saturate(dot(N, V)), 5.0 * exp(-2.69 * slopeDev)) / (1.0 + 22.7 * pow(slopeDev, 1.5));
                float sunIn = sqrt(saturate(lerp(L.y, NdotL, 0.6)));   // sqrt: a lower sun still lights it, the noon not twice as much
                half3 sunWater = _SunWaterColor.rgb * (lightColor * (sunIn * shadow * _SunWater) + ambient * _SkyWater);
                // Not over the shallows: their own glow is there already
                color += sunWater * (1.0 - seaMirror) * (1.0 - transmittance) * saturate(1.0 - shallow);

                float foam = 0.0;
                // --- Foam: turbulence (compression that recovers slowly) -> trailing foam streaks
                // Only large and medium cascades: foam comes from breaking waves, not from ripples
                float compression = (1.0 - turb.x) + 0.7 * (1.0 - turb.y);
                float2 fp = (i.baseXZ + _SeaFrom.xy) * _FoamNoiseScale;
                float threshold = lerp(1.0, 0.1, _FoamCoverage);
                float foamBase = saturate((compression - threshold) * _FoamScale);
                // Far away the foam texture averages into a white haze: fade it out instead
                // #118 (the user: whole foam out to the fade distance less 300 m, gone over those 300 m): smooth over the last
                // 300 m, to _FoamFadeDistance as before (was ^3 from the camera, M19.18)
                float foamFade = smoothstep(_FoamFadeDistance, _FoamFadeDistance - 300.0, dist);

                // Foam at a moving ship (2026-12-10, the user: no constant white line round the hull): the bow wave's broken
                // crest and a torn strip along the sides, by the ship's speed; none at rest. Every ship
                // #118: all of it only near a ship (one cheap loop for the rest of the sea, OceanNearHulls)
                float bowFoam = 0.0, sideFoam = 0.0, hitFoam = 0.0;
                [branch] if (dist < 800.0 && OceanNearHulls(posWS.xz))
                {
                    bowFoam = OceanHullWave(i.baseXZ).y * saturate((800.0 - dist) / 500.0);
                    sideFoam = OceanHullWave(posWS.xz).z * smoothstep(800.0, 500.0, dist);   // #118 (the user): whole to 500 m, gone by 800 (was 150 → 300)
                    // Waves breaking on the sides, at rest too (2026-12-10, the user)
                    [branch] if (dist < 500.0)
                        hitFoam = OceanHullHit(posWS.xz, posWS, i.height) * saturate((500.0 - dist) / 300.0);
                }
                // Foam churned up by the ship's own waves (bow wave, wake)
                float wakeFoam = wake.z;
                // Foam left along the ship's path: broken up into patches, thinner as it spreads
                float trailFoam = OceanTrailSample(i.baseXZ).y;
                // Surf: lines of broken water rolling in toward the shore, a steady white band at the waterline;
                // and foam where waves break over reef crests and banks just under the surface (M19.5)
                // M19.13 (the user: every coast, a closed lagoon too, ringed by the same thick double band): the surf
                // scales with how open the spot is to the sea, and its width wanders along the shore (≈ 150 m noise)
                float4 zone = OceanZones(i.baseXZ);   // openness, waves' shares, shoaling foam (M8.12)
                float exposure = zone.x;
                float shoalBand = zone.w * saturate(1.0 - dist / max(_FoamFadeDistance * 2.5, 1.0));
                // Foam ring where rocks by the shore cut through the surface: like the surf, by how open the sea is there
                float contactThickness = max(0.0, sceneEyeFlat - waterEye) * dist / max(waterEye, 1e-3);
                float contact = saturate(1.0 - contactThickness / max(_ContactFoamWidth, 0.01));
                float contactGate = _ContactFoamStrength * step(sceneEyeFlat, 5000.0) * (edgePixel ? 0.0 : 1.0)
                                  * exposure * smoothstep(25.0, 5.0, isle.y) * saturate((300.0 - dist) / 150.0);
                float shoalFoam = step(0.05, floorDepth) * saturate(1.0 - floorDepth / max(_ShoalFoamDepth, 0.05)) * saturate(0.5 + i.height);
                // M19.15 (the user's flat sand bank a metre under the sea, milky white with foam all over): waves break
                // where the floor rises — the edge of a bank or a reef — and on the open side, not over the whole flat
                {
                    float2 gx = float2(ddx(isle.x), ddy(isle.x));
                    float2 sx = float2(length(ddx(i.baseXZ)), length(ddy(i.baseXZ)));
                    float floorSlope = max(abs(gx.x) / max(sx.x, 1e-3), abs(gx.y) / max(sx.y, 1e-3));
                    shoalFoam *= saturate((floorSlope - 0.012) / 0.04) * lerp(0.25, 1.0, exposure);
                }
                float shoreFade = saturate(1.0 - dist / max(_FoamFadeDistance * 2.5, 1.0));
                float surfBase = max(_SurfWidth, 0.1) * lerp(0.6, 1.0, exposure);

                // M8.5: the three foam noises only where some foam can be. Each kind below is exactly 0 without its
                // source (the widest the surf gets is surfBase × 1.45, the most "wander" can be), so the rest of the sea
                // — most of it — skips them and gets the same 0
                [branch] if (_OceanNoSkip > 0.5 || foamBase * foamFade > 0.0 || bowFoam > 0.0 || sideFoam > 0.0 || hitFoam > 0.0
                             || wakeFoam > 0.0 || trailFoam > 0.0 || contact * contactGate > 0.0 || shoalBand > 0.01
                             || ((isle.y < surfBase * 1.45 || shoalFoam > 0.0) && shoreFade > 0.0))
                {
                    // --- Foam: turbulence (compression that recovers slowly) -> trailing foam streaks
                    // Only large and medium cascades: foam comes from breaking waves, not from ripples
                    float n = OceanFoamNoise(fp + _OceanTime * float2(0.03, 0.02));
                    foam = saturate(foamBase * (0.35 + 1.3 * n) - 0.15 * (1.0 - foamBase)) * foamFade;
                    foam = max(foam, saturate(bowFoam * (0.2 + 1.6 * n) - 0.25) * 0.9);
                    foam = max(foam, saturate(sideFoam * (0.1 + 1.8 * n) - 0.2) * 0.85);
                    foam = max(foam, saturate(hitFoam * (0.4 + 1.8 * n) - 0.12) * 0.95);
                    foam = max(foam, saturate(wakeFoam * (0.2 + 1.6 * n) - 0.2) * 0.9);
                    float trailNoise = OceanFoamNoise((i.baseXZ + _SeaFrom.xy) * 0.35 + 7.3);
                    foam = max(foam, saturate(trailFoam * (0.3 + 1.6 * trailNoise * n) - 0.12) * 0.85);
                    float harborSurf = OceanHarborSurf(i.baseXZ);
                    foam = max(foam, contact * contact * saturate(n * 1.5 + 0.1) * contactGate * harborSurf);
                    float wander = 0.65 + 0.8 * saturate(OceanFoamNoise((i.baseXZ + _SeaFrom.xy) * 0.0067 + 3.1));
                    float surfW = surfBase * wander;
                    float shore = saturate(1.0 - isle.y / surfW);
                    float phase = (isle.y + _OceanTime * _SurfSpeed) / max(_SurfSpacing, 0.5) * 6.2831853 + n * 2.5;
                    float surfLine = pow(saturate(sin(phase) * 0.5 + 0.5), 5.0);
                    float surf = shore * (shore * 0.55 + surfLine * 0.9 * lerp(0.4, 1.0, exposure)) * lerp(0.55, 1.0, exposure);
                    foam = max(foam, saturate(max(surf, shoalFoam) * (0.3 + 1.4 * n) - 0.1) * _SurfStrength * shoreFade * harborSurf);
                    // #164 (M8.12): waves breaking over the shelf — the same noise (no new reads), on the crests: the higher
                    // the water stands, the more breaks; patchy, drifting with the sea
                    // The swell's crests make the bands (the waves' lines are seen), the wind waves' crests and the noise
                    // tear them into patches (user, 2026-12-14: the whole height — wide bands too often; the wind waves
                    // alone — fine noise, no lines); the knob widens the patches (a lower threshold), it does not fade them
                    float longUp = saturate((i.height - i.windH) * 0.45 - 0.15);
                    float windUp = saturate(i.windH * 1.5);
                    float cover = shoalBand * _OceanShoalFoam;
                    float breaking = saturate((longUp * 0.75 + windUp * 0.35 + n * 0.4 - (1.05 - 0.3 * cover)) * 5.0);
                    foam = max(foam, breaking * saturate(shoalBand * 3.0) * 0.9 * harborSurf);
                }
                half3 foamLit = _FoamColor.rgb * (ambient + lightColor * (NdotL * 0.7 + 0.3) * lerp(0.5, 1.0, shadow));
                color = lerp(color, foamLit, foam);
                specular *= 1.0 - foam;

                // Lanterns, gun flashes and fires at night (M17.16): their paths on the waves, and a little light on the
                // foam and in the water. The mirror as the sun's (GGX), never too sharp: a lantern is no point
                [branch] if (_GlowCount > 0.5)
                {
                    float ag = max(a, 0.14);
                    half3 glowPath = 0.0h, glowLit = 0.0h;
                    [loop] for (int gk = 0; gk < (int)_GlowCount; gk++)
                    {
                        float3 gd = _GlowAt[gk].xyz - posWS;
                        float d2 = dot(gd, gd);
                        float3 lit = _GlowLight[gk].rgb * (_GlowLight[gk].w * GlowSeaSide(gk, posWS) / (d2 + 9.0));
                        [branch] if (lit.r > 1e-5)
                        {
                            float3 gl = gd * rsqrt(max(d2, 1e-4));
                            float3 gh = normalize(gl + V);
                            float gn = saturate(dot(N, gl));
                            float gs = Ocean_D_GGX(saturate(dot(N, gh)), ag) * Ocean_G_SchlickGGX(gn, ag) * Ocean_G_SchlickGGX(NdotV, ag) / (4.0 * NdotV);
                            float gf = 0.02 + 0.98 * pow(1.0 - saturate(dot(V, gh)), 5.0);
                            glowPath += (half3)(lit * (min(gs, 60.0) * gf * gn));
                            glowLit += (half3)(lit * gn);
                        }
                    }
                    specular += min(glowPath, 8.0h) * (1.0 - foam);
                    color += glowLit * (_FoamColor.rgb * foam + _ScatterColor.rgb * 0.15h);
                }

                // Fog: the sea fades into its own horizon. The sun's glitter is far brighter than the haze it shines
                // through: it is dimmed much less, so the glitter path reaches the horizon (it vanished in the fog)
                half3 fogColor = WeatherFogColor(V);
                // Before a shower and in it the haze is not lit by the sun behind it: the colour all round, not the sun's side
                [branch] if (max(rainMirror, rainHit) > 0.01)
                    fogColor = lerp(fogColor, (half3)_RainAround.Load(int3(0, 0, 0)).rgb * 0.85, 0.85 * max(rainMirror, rainHit));
                // #294: the mirrored islands and ships have the haze of their whole way already: laid on twice, a dark shore
                // against the sun glowed in the water
                fogColor = lerp(fogColor, fogColor * (1.0h - mirrored.a) + mirrored.rgb, (half)saturate(1.0 - foam));
                color = MixFogColor(color, fogColor, i.fogCoord);
            #if defined(FOG_LINEAR) || defined(FOG_EXP) || defined(FOG_EXP2)
                specular *= pow(abs(ComputeFogIntensity(i.fogCoord)), 0.3);
            #endif
                color += specular;
                return half4(color, 1);
            }
            ENDHLSL
        }

        // #294, B: what the sea mirrors (islands, ships, smoke) into a buffer of its own, at a part of the resolution
        // (Ocean/SeaMirrorPass.cs). A sparser mesh of the same sea, so every texel traces from the true surface
        Pass
        {
            Name "SeaMirror"
            Tags { "LightMode" = "SeaMirror" }

            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vertMirror
            #pragma fragment fragMirror
            #pragma multi_compile_fog
            #pragma multi_compile_fragment _ OCEAN_ANISO_1 OCEAN_ANISO_2 OCEAN_ANISO_4 OCEAN_ANISO_8 OCEAN_ANISO_16

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"
            #include "WeatherFog.hlsl"
            #include "CloudsCommon.hlsl"
            #include "OceanMirrorTrace.hlsl"

            float4 _SeaMirrorAmbient;   // SeaMirrorPass: SampleSH(up); a mesh drawn by hand is given no probe

            struct VaryingsMirror
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float2 baseXZ     : TEXCOORD1;
            };

            VaryingsMirror vertMirror(float4 positionOS : POSITION)
            {
                VaryingsMirror o;
                float height;
                o.positionWS = OceanDisplacedWorldPos(positionOS.xyz, o.baseXZ, height);
                o.positionCS = OceanPinToFarPlane(TransformWorldToHClip(o.positionWS));
                return o;
            }

            struct MirrorTargets
            {
                half4 scene : SV_Target0;   // the islands and ships, × how much they cover (a)
                half4 smoke : SV_Target1;   // the smoke, the same way
                float4 where : SV_Target2;  // x: how far along the ray (0: nothing, −1: no sea here), yz: the ray's normal's xz, w: the sea's depth, m
            };

            MirrorTargets fragMirror(VaryingsMirror i)
            {
                // hidden by a ship or the land in every pixel this texel stands for: not traced
                int side = _SeaMirrorDivisor;
                int2 first = int2(i.positionCS.xy) * side, last = int2(_ScaledScreenParams.xy) - 1;
                float seen = 0.0;
                [loop] for (uint k = 0; k < (uint)(side * side); k++)
                    seen = max(seen, LinearEyeDepth(LoadSceneDepth(uint2(min(first + int2(k % (uint)side, k / (uint)side), last))), _ZBufferParams));
                float3 posWS = i.positionWS;
                float eye = -TransformWorldToView(posWS).z;
                clip(seen > min(eye, _ProjectionParams.z * 0.99) - 0.5 ? 1.0 : -1.0);

                float3 V = GetWorldSpaceNormalizeViewDir(posWS);
                float dist = distance(_WorldSpaceCameraPos, posWS);
                float4 turb;
                float3 N = OceanNormal(i.baseXZ, turb, 0.0, 1.0 - OceanWakeSample(i.baseXZ).w);
                float3 up = float3(0.0, 1.0, 0.0);
                float3 Nv = normalize(lerp(N, up, OceanFarCalm(dist)));
                float fresnel = 0.02 + 0.98 * pow(abs(1.0 - max(dot(Nv, V), 1e-4)), 5.0);
                half mirSeen = OceanMirrorSeen((half)saturate(fresnel * _OceanShipMirrorBoost));
                float3 Nm = normalize(lerp(N, up, _OceanShipMirrorCalm));
                float3 Rm = reflect(-V, Nm);
                Rm.y = abs(Rm.y);

                Light sun = GetMainLight();
                half cloudShade = CloudShadow(posWS);
                half3 lightColor = sun.color * CloudGapTint(cloudShade);
                // The light the shapes in the mirror are lit by: the sun's brightness and only a quarter of its hue (2026-12-14,
                // the user: at sunset and dusk the mirrored sails came out pink — the low sun's full orange on white canvas;
                // "if their colour changes at all, only a little")
                half3 mirSun = lerp((half3)dot(lightColor, half3(0.2126h, 0.7152h, 0.0722h)), lightColor, 0.25h);
                half3 ambient = (half3)_SeaMirrorAmbient.rgb;
                half3 mirLight = ambient + mirSun * (0.3h + 0.5h * (half)saturate(sun.direction.y)) * cloudShade;

                float isleT, shipT, smokeT;
                half3 isleCol, shipCol;
                half isleMix, shipMix;
                OceanTraceScene(posWS, Rm, dist, mirSeen, mirLight, ambient, lightColor, sun.direction, isleT, isleCol, isleMix, shipT, shipCol, shipMix);
                MirrorTargets o;
                // laid one over the other here (the ships over the islands): the sea's pixel lays them on at once
                o.scene = half4(isleCol * isleMix * (1.0h - shipMix) + shipCol * shipMix, 1.0h - (1.0h - isleMix) * (1.0h - shipMix));
                o.smoke = OceanTraceSmoke(posWS, N, V, dist, mirSeen, ambient, mirSun * cloudShade, sun.direction, min(isleT, shipT), smokeT);
                float t = min(isleT, shipT);
                if (t > 1e8) t = o.smoke.a > 0.01h ? smokeT : 0.0;
                o.where = float4(t, Nm.xz, eye);
                return o;
            }
            ENDHLSL
        }

        // #294: this frame's mirror buffer steadied by the last one's: a ray for several pixels hits a thin thing in one
        // frame and misses it in the next
        Pass
        {
            Name "SeaMirrorSteady"
            Tags { "LightMode" = "SeaMirrorSteady" }

            Cull Off
            ZWrite Off
            ZTest Always

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vertSteady
            #pragma fragment fragSteady

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"
            #include "WeatherFog.hlsl"
            #include "CloudsCommon.hlsl"
            #include "OceanMirrorTrace.hlsl"

            Texture2D<float4> _MirrorNowScene, _MirrorNowSmoke, _MirrorNowWhere, _MirrorPastScene, _MirrorPastSmoke;
            float4x4 _MirrorNowVP, _MirrorPastVP;   // without the target's flip: uv = xy / w · 0.5 + 0.5

            float4 vertSteady(uint id : SV_VertexID) : SV_POSITION { return GetFullScreenTriangleVertexPosition(id); }

            float2 SteadyUV(float4x4 vp, float3 p)
            {
                float4 c = mul(vp, float4(p, 1.0));
                return c.w > 0.01 ? c.xy / c.w * 0.5 + 0.5 : -10.0;
            }

            struct SteadyTargets { half4 scene : SV_Target0; half4 smoke : SV_Target1; float4 hint : SV_Target2; };

            SteadyTargets fragSteady(float4 positionCS : SV_POSITION)
            {
                int2 at = int2(positionCS.xy), size;
                _MirrorNowWhere.GetDimensions(size.x, size.y);
                SteadyTargets o;
                float4 scene = _MirrorNowScene[at], smoke = _MirrorNowSmoke[at], v = _MirrorNowWhere[at];
                // what the neighbours have: the bounds for the last frame's colour, and the hint for the sea's pixels
                float4 lo = 1e9, hi = 0.0, loS = 1e9, hiS = 0.0, fill = 0.0;
                float3 lean = 0.0;
                float far = 0.0;
                int k;
                [unroll] for (k = 0; k < 9; k++)
                {
                    int2 n = clamp(at + int2(k % 3, k / 3) - 1, 0, size - 1);
                    float4 w = _MirrorNowWhere[n];
                    [branch] if (w.x >= 0.0)
                    {
                        float4 a = _MirrorNowScene[n], b = _MirrorNowSmoke[n];
                        lo = min(lo, a); hi = max(hi, a); loS = min(loS, b); hiS = max(hiS, b);
                        fill += b;
                        lean += float3(w.yz, 1.0);
                        far = max(far, w.x);
                    }
                }
                [unroll] for (k = 0; k < 4; k++)   // a little farther too: a thing that all of these have just missed
                    far = max(far, _MirrorNowWhere[clamp(at + int2(k & 1 ? 2 : -2, k > 1 ? 2 : -2), 0, size - 1)].x);
                [branch] if (v.x >= 0.0)
                {
                    // where the mirrored thing (as if under the water, t down the ray) was on the last frame's screen
                    float2 uv = (at + 0.5) / size;
                    float3 from, R;
                    OceanMirrorRay(uv, v, from, R);
                    float3 p = from + R * float3(1.0, -1.0, 1.0) * v.x;
                    float2 past = uv + SteadyUV(_MirrorPastVP, p) - SteadyUV(_MirrorNowVP, p);
                    [branch] if (all(past > 0.0) && all(past < 1.0))
                    {
                        // no further from now than the neighbours' colours: no trails
                        float4 was = _MirrorPastScene.SampleLevel(sampler_LinearClamp, past, 0);
                        // land that the last frame had not here (the window's change: FarFlipped had it) has no past: held to the
                        // neighbours it was the darkest of them, and the mirror blinked dark for 8 frames (#379)
                        scene = lerp(scene, clamp(was, lo, hi), 0.85 * saturate(was.a / max(lo.a, 1e-3)));
                        smoke = lerp(smoke, clamp(_MirrorPastSmoke.SampleLevel(sampler_LinearClamp, past, 0), loS, hiS), 0.85);
                    }
                }
                else smoke = fill / max(lean.z, 1.0);   // behind a hull: its neighbours', so that a smooth read has no dark rim there
                o.scene = (half4)scene;
                o.smoke = (half4)smoke;
                // far without a colour round it (two texels off): the pixel is still moved toward it
                float what = (hi.a > 0.004 || (far > 0.0 && hiS.a <= 0.004) ? 1.0 : 0.0) + (hiS.a > 0.004 ? 2.0 : 0.0);
                o.hint = float4(lean.xy / max(lean.z, 1.0), far, v.x < 0.0 ? -1.0 : what);
                return o;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }

            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vertDepth
            #pragma fragment fragDepth

            float4 vertDepth(float4 positionOS : POSITION) : SV_POSITION
            {
                float2 baseXZ; float height;
                return OceanPinToFarPlane(TransformWorldToHClip(OceanDisplacedWorldPos(positionOS.xyz, baseXZ, height)));
            }

            half fragDepth(float4 positionCS : SV_POSITION) : SV_Target
            {
                return positionCS.z;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }

            ZWrite On

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vertDN
            #pragma fragment fragDN
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT

            struct VaryingsDN
            {
                float4 positionCS : SV_POSITION;
                float2 baseXZ     : TEXCOORD0;
            };

            VaryingsDN vertDN(float4 positionOS : POSITION)
            {
                VaryingsDN o;
                float height;
                o.positionCS = OceanPinToFarPlane(TransformWorldToHClip(OceanDisplacedWorldPos(positionOS.xyz, o.baseXZ, height)));
                return o;
            }

            half4 fragDN(VaryingsDN i) : SV_Target
            {
                float4 turb;
                float3 n = OceanNormal(i.baseXZ, turb);
                #if defined(_GBUFFER_NORMALS_OCT)
                    float2 oct = PackNormalOctQuadEncode(n);
                    half3 packed = PackFloat2To888(saturate(oct * 0.5 + 0.5));
                    return half4(packed, 0);
                #else
                    return half4(n, 0);
                #endif
            }
            ENDHLSL
        }
    }

    FallBack Off
}
