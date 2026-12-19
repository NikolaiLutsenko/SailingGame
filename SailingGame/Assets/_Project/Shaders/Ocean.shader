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
        _IceReflectColor ("Icebergs In The Mirror (lit colour)", Color) = (0.55, 0.68, 0.78, 1)
        _MirrorSteps ("Islands In The Mirror: march steps (0 = off; PerfSweep oceanMirror)", Float) = 26
    }

    SubShader
    {
        // Transparent queue: drawn after opaques so it can read the scene colour/depth beneath it
        Tags { "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent-10" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "OceanCommon.hlsl"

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
            half4 _IceReflectColor;
            float _MirrorSteps;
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
            #include "CloudsCommon.hlsl"
            #include "NightSky.hlsl"
            #include "NightGlow.hlsl"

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

            // #118: the scene's colour read at mip 0, usable inside a branch (SampleSceneColor takes gradients)
            half3 OceanSceneColorLod(float2 uv)
            {
                uv = ClampAndScaleUVForBilinear(UnityStereoTransformScreenSpaceTex(uv), _CameraOpaqueTexture_TexelSize.xy);
                return SAMPLE_TEXTURE2D_X_LOD(_CameraOpaqueTexture, sampler_CameraOpaqueTexture, uv, 0).rgb;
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
                float farCalm = saturate((dist - 120.0) / 1400.0) * 0.55;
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
                // The icebergs in the north the same way (#65, 2026-12-12): their own map of the ice's top and the
                // distance to the nearest berg (IslandMap.IceMirror), the same march (IslandMap.PushMirror picks the map)
                // #165, #169: the ships and the islands in the mirror take their own calmer normal (2026-12-14, the user:
                // "barely a silhouette"): with the full one every ripple sent each pixel's ray its own way and the picture
                // broke into specks. Towards up by _OceanShipMirrorCalm the swell still bends it into a wavy but whole one;
                // its Fresnel from the same normal, × _OceanShipMirrorBoost. The sky keeps the full normal
                float3 Nm = normalize(lerp(N, float3(0.0, 1.0, 0.0), _OceanShipMirrorCalm));
                float3 Rm = reflect(-V, Nm);
                Rm.y = abs(Rm.y);
                // its Fresnel from the full normal (2026-12-14, the user: the mirror sat in a smooth patch with the ripples all
                // round it): the picture stays whole, its brightness ripples like the sea's
                half mirFresnel = (half)saturate(fresnel * _OceanShipMirrorBoost);
                // The light the shapes in the mirror are lit by: the sun's brightness and only a quarter of its hue (2026-12-14,
                // the user: at sunset and dusk the mirrored sails came out pink — the low sun's full orange on white canvas;
                // "if their colour changes at all, only a little")
                half3 mirSun = lerp((half3)dot(lightColor, half3(0.2126h, 0.7152h, 0.0722h)), lightColor, 0.25h);
                half3 mirLight = SampleSH(float3(0, 1, 0)) + mirSun * (0.3h + 0.5h * (half)saturate(L.y)) * cloudShade;

                // #169 (2026-12-14): the levels of GameSettings.IslandMirror, as the ships': shape — the march's hit coloured
                // by what is there (OceanMirrorLandAlbedo; one dark green before); SSR — that hit point looked up on the
                // screen, and where the depth there is the same point, the island's own colour from the frame
                float isleT = 1e9;   // #165: how far the island in the mirror is (a ship before it hides it)
                half3 isleCol = 0.0h;
                half isleMix = 0.0h;
                [branch] if (_OceanIslandMirror > 0.5 && _MirrorMapInfo.x > 0.5 && Rm.y < 0.3 && _MirrorSteps > 0.5 && dist < 6000.0)
                {
                    float t = 10.0, tPrev = 0.0;
                    float hitT = -1.0;
                    int steps = (int)_MirrorSteps;
                    float invXZ = 1.0 / max(length(Rm.xz), 0.5);
                    [loop] for (int st = 0; st < steps; st++)
                    {
                        float3 q = posWS + Rm * t;
                        bool onMap;
                        float2 m = MirrorMapAt(q.xz, onMap);
                        if (!onMap) break;   // off the map: open sea from here on
                        if (m.x > q.y) { hitT = t; break; }
                        tPrev = t;
                        t = max(t * 1.25, t + (m.y - 15.0) * invXZ);
                        if (t > 2650.0) break;
                    }
                    if (hitT > 0.0)
                    {
                        [unroll] for (int b = 0; b < 4; b++)
                        {
                            float tm = 0.5 * (tPrev + hitT);
                            float3 qm = posWS + Rm * tm;
                            bool onMap;
                            if (MirrorMapAt(qm.xz, onMap).x > qm.y) hitT = tm; else tPrev = tm;
                        }
                        float3 qh = posWS + Rm * hitT;
                        half3 land = OceanMirrorLandAlbedo(qh, _IceReflectColor.rgb) * mirLight;
                    #if defined(FOG_EXP)
                        half seen = exp2(-unity_FogParams.x * hitT);   // as URP's ComputeFogIntensity
                    #elif defined(FOG_EXP2)
                        half seen = exp2(-unity_FogParams.x * unity_FogParams.x * hitT * hitT);
                    #else
                        half seen = 1.0h;
                    #endif
                        land = lerp(WeatherFogColor(-Rm), land, seen);
                        [branch] if (_OceanIslandMirror > 1.5)
                        {
                            float4 cs = TransformWorldToHClip(qh);
                            float4 sp = ComputeScreenPos(cs);
                            float2 uv = sp.xy / sp.w;
                            [branch] if (cs.w > 0.0 && all(uv > 0.0) && all(uv < 1.0))
                            {
                                float sceneEye = LinearEyeDepth(LoadSceneDepth(uint2(uv * _ScaledScreenParams.xy)), _ZBufferParams);
                                // Whatever land is seen there, not only the same point (2026-12-14, the user: flat grey and white
                                // patches): where a nearer slope hides it or the coarse map misses it, the frame's land there
                                // is far closer to it than the shape's flat colour. Not where the sky is
                                float near = sceneEye < cs.w + 6.0 + 0.04 * cs.w ? 1.0 : 0.0;   // not what lies behind it
                                // #207: and only land — what the frame has there must stand on an island (the mirror map:
                                // within 10 m of the shore, no higher than its top (ground and plants) + 15 m). A ship or
                                // her ensign in front of the island is over the water: the island's mirror took the flag
                                {
                                    float3 seenWS = _WorldSpaceCameraPos + (qh - _WorldSpaceCameraPos) * (sceneEye / cs.w);
                                    bool seenOn;
                                    float2 sm = MirrorMapAt(seenWS.xz, seenOn);
                                    near *= seenOn && sm.y < 10.0 && seenWS.y < max(sm.x, 0.0) + 15.0 ? 1.0 : 0.0;
                                }
                                float2 edge = saturate(min(uv, 1.0 - uv) / 0.06);
                                // not at the island's edge against the sky (the half-size colour took the sky there), as the ships'
                                float skyBy = 0.0;
                                [unroll] for (int k = 0; k < 4; k++)
                                {
                                    float2 o = float2(k == 0 ? 2.0 : k == 1 ? -2.0 : 0.0, k == 2 ? 2.0 : k == 3 ? -2.0 : 0.0);
                                    float2 pix = clamp(uv * _ScaledScreenParams.xy + o, 0.0, _ScaledScreenParams.xy - 1.0);
                                    skyBy += LinearEyeDepth(LoadSceneDepth(uint2(pix)), _ZBufferParams) > _ProjectionParams.z * 0.9 ? 0.25 : 0.0;
                                }
                                land = lerp(land, OceanSceneColorLod(uv), (half)(near * edge.x * edge.y * (1.0 - skyBy)));
                            }
                        }
                        isleCol = land * _ReflectionStrength;
                        isleMix = 1.0h;
                        isleT = hitT;
                    }
                }

                // The ships in the mirror (#165, GameSettings.ShipMirror; Ship/ShipMirror): only where the reflected ray goes
                // through a ship's box. Shape: her hull, masts and set sails traced as simple solids, lit flat. SSR: the
                // ray walks that span over the screen's depth and takes the colour of what it meets there — the ship as
                // she is drawn — and the shape where she is off the screen or the walk finds nothing. The waves bend R,
                // so the picture breaks up on them as a real ship's does
                // Their own calmer normal (2026-12-14, the user: "barely a silhouette, no detail of the ship"): with the
                // full one every ripple sent each pixel's ray its own way and the ship broke into specks. Towards up by
                // _OceanShipMirrorCalm, the swell still bends her into a wavy but whole picture; its Fresnel from the same
                half3 shipCol = 0.0h;
                half shipMix = 0.0h;
                float shipT = 1e9;
                [branch] if (_OceanShipMirror > 0.5 && _OceanMirrorHulls > 0.5 && dist < 2500.0)
                {
                    float2 span;
                    int sh = OceanMirrorShipBox(posWS, Rm, span);
                    [branch] if (sh >= 0 && span.x < isleT)
                    {
                        half3 shipSeen = 0.0h;
                        half shipA = 0.0h;
                        // SSR for the ships nearest to the camera, the shape for the rest; between the two it fades (ShipMirror.Rank)
                        half ssr = _OceanShipMirror > 1.5 ? (half)_OceanMirrorBoxMax[sh].w : 0.0h;
                        [branch] if (ssr > 0.0h)
                        {
                            // SSR: 20 steps through the box, then 5 halvings; a hit is a point just behind the depth there
                            float t0 = max(span.x, 0.05), t1 = min(span.y, t0 + 400.0);
                            float dt = (t1 - t0) / 20.0, tPrev = t0, hitT = -1.0;
                            float2 hitUV = 0.0;
                            [loop] for (int st = 1; st <= 20; st++)
                            {
                                float t = t0 + dt * st;
                                float4 cs = TransformWorldToHClip(posWS + Rm * t);
                                float4 sp = ComputeScreenPos(cs);
                                float2 uv = sp.xy / sp.w;
                                if (cs.w <= 0.0 || any(uv < 0.0) || any(uv > 1.0)) break;
                                float sceneEye = LinearEyeDepth(LoadSceneDepth(uint2(uv * _ScaledScreenParams.xy)), _ZBufferParams);
                                if (cs.w > sceneEye && cs.w - sceneEye < max(1.5, dt * 1.5)) { hitT = t; break; }
                                tPrev = t;
                            }
                            [branch] if (hitT > 0.0)
                            {
                                [unroll] for (int b = 0; b < 5; b++)
                                {
                                    float tm = 0.5 * (tPrev + hitT);
                                    float4 cs = TransformWorldToHClip(posWS + Rm * tm);
                                    float4 sp = ComputeScreenPos(cs);
                                    float2 uv = sp.xy / sp.w;
                                    float sceneEye = LinearEyeDepth(LoadSceneDepth(uint2(saturate(uv) * _ScaledScreenParams.xy)), _ZBufferParams);
                                    if (cs.w > sceneEye) hitT = tm; else tPrev = tm;
                                }
                                float4 cs = TransformWorldToHClip(posWS + Rm * hitT);
                                float4 sp = ComputeScreenPos(cs);
                                hitUV = sp.xy / sp.w;
                                // #207: a real hit touches the surface. The walk also stops where the ray passes a few metres
                                // BEHIND something thin in front (the ensign, a pennant, a rope): after the halvings the gap is
                                // still that far, and the mountains' mirror took the flag's colour. Such a "hit" is none
                                float gapEye = cs.w - LinearEyeDepth(LoadSceneDepth(uint2(saturate(hitUV) * _ScaledScreenParams.xy)), _ZBufferParams);
                                if (gapEye > max(0.75, dt * 0.15)) hitT = -1.0;
                            }
                            [branch] if (hitT > 0.0)
                            {
                                // fades out by the screen's edges, where the walk could no longer see her
                                float2 edge = saturate(min(hitUV, 1.0 - hitUV) / 0.06);
                                // and on a rope or a mast's edge with the sky round it: the scene's colour is at half size and
                                // took the sky there — orange specks round the rigging at sunset (2026-12-14); the shape then
                                float skyBy = 0.0;
                                [unroll] for (int k = 0; k < 4; k++)
                                {
                                    float2 o = float2(k == 0 ? 2.0 : k == 1 ? -2.0 : 0.0, k == 2 ? 2.0 : k == 3 ? -2.0 : 0.0);
                                    float2 pix = clamp(hitUV * _ScaledScreenParams.xy + o, 0.0, _ScaledScreenParams.xy - 1.0);
                                    skyBy += LinearEyeDepth(LoadSceneDepth(uint2(pix)), _ZBufferParams) > _ProjectionParams.z * 0.9 ? 0.25 : 0.0;
                                }
                                shipA = (half)(edge.x * edge.y * (1.0 - skyBy)) * ssr;
                                shipSeen = OceanSceneColorLod(hitUV);
                                if (shipA > 0.05h) shipT = hitT;
                            }
                        }
                        // The shape only where SSR has not the whole answer: traced for every pixel before, and thrown away
                        int what = -1;
                        float shapeT = -1.0;
                        [branch] if (shipA < 0.999h) shapeT = OceanMirrorShape(sh, posWS, Rm, span, what);
                        [branch] if (shapeT > 0.0)
                        {
                            // the shape lit flat: the sky's light and the sun's on her; the sails the canvas' colour. Not by
                            // this point's shadow: the ship's own shadow on the sea lies right where her mirror is, and the
                            // mirrored sails came out black (2026-12-14)
                            // #266 (the user: the black too deep, the sails too bright): set by the SSR picture of the same ships —
                            // the canvas has its own shade there and the hull its light strakes, the flat shape has neither
                            half3 albedo = what == 2 ? half3(0.37h, 0.35h, 0.30h) : what == 1 ? half3(0.10h, 0.075h, 0.05h) : half3(0.12h, 0.10h, 0.085h);
                            half3 lit = albedo * mirLight;
                        #if defined(FOG_EXP)
                            half seen = exp2(-unity_FogParams.x * shapeT);   // as the islands': the sea's own fog comes on top
                        #elif defined(FOG_EXP2)
                            half seen = exp2(-unity_FogParams.x * unity_FogParams.x * shapeT * shapeT);
                        #else
                            half seen = 1.0h;
                        #endif
                            lit = lerp(WeatherFogColor(-Rm), lit, seen);
                            half keep = 1.0h;
                            // #176: SSR — where the shape's point is on the screen, the frame knows better than the shape (one wide
                            // trapezoid a mast: white bands round every sail in the mirror). The ship there: her own colour;
                            // the sky, the sea or land far behind: no sail there, nothing drawn. Off the screen: the shape as it is
                            [branch] if (ssr > 0.0h)
                            {
                                float3 q = posWS + Rm * shapeT;
                                float4 cs = TransformWorldToHClip(q);
                                float4 sp = ComputeScreenPos(cs);
                                float2 uv = sp.xy / sp.w;
                                [branch] if (cs.w > 0.0 && all(uv > 0.0) && all(uv < 1.0))
                                {
                                    float2 edge = saturate(min(uv, 1.0 - uv) / 0.06);
                                    half on = (half)(edge.x * edge.y) * ssr;
                                    float sceneEye = LinearEyeDepth(LoadSceneDepth(uint2(uv * _ScaledScreenParams.xy)), _ZBufferParams);
                                    // the height of what the frame has there: under the sea it is the bottom, not the ship
                                    float sceneY = _WorldSpaceCameraPos.y + (q.y - _WorldSpaceCameraPos.y) * sceneEye / cs.w;
                                    // the sails' box reaches ahead of the canvas by the bracing (ShipMirror's depth): more slack
                                    bool gap = sceneEye > cs.w + (what == 2 ? 15.0 : 4.0) || sceneY < posWS.y - 1.0;
                                    float skyBy = 0.0;   // by the sky, as above: the half-size colour took it
                                    [unroll] for (int k = 0; k < 4; k++)
                                    {
                                        float2 o = float2(k == 0 ? 2.0 : k == 1 ? -2.0 : 0.0, k == 2 ? 2.0 : k == 3 ? -2.0 : 0.0);
                                        float2 pix = clamp(uv * _ScaledScreenParams.xy + o, 0.0, _ScaledScreenParams.xy - 1.0);
                                        skyBy += LinearEyeDepth(LoadSceneDepth(uint2(pix)), _ZBufferParams) > _ProjectionParams.z * 0.9 ? 0.25 : 0.0;
                                    }
                                    keep = gap ? 1.0h - on : 1.0h - on * (half)skyBy;
                                    if (!gap) lit = lerp(lit, OceanSceneColorLod(uv), on);
                                }
                            }
                            half rest = (1.0h - shipA) * keep;
                            if (rest > 0.05h) shipT = min(shipT, shapeT);
                            shipSeen = (shipSeen * shipA + lit * rest) / max(shipA + rest, 1e-3h);
                            shipA += rest;
                        }
                        shipCol = shipSeen * _ReflectionStrength;
                        shipMix = shipA * 0.88h;   // #266: a little of the sea through every ship's mirror, by SSR too
                    }
                }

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
                half shallow = exp(-floorDepth / max(_ShallowFade, 0.1)) * _ShallowStrength * lerp(0.35h, 1.0h, (half)isle.z);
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
                half3 specular = lightColor * spec * fresnelSun * NdotL * glintShade * _SunSpecular * (1.0 - _RainSeaLook.x * rainHit);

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
                    underwater = OceanSceneColorLod(refractUV) * transmittance + scatter * (1.0 - transmittance);
                }

                half3 color = lerp(underwater, reflection, fresnel);
                color = lerp(color, lerp(underwater, isleCol, mirFresnel), isleMix);   // #169: the islands in the mirror
                color = lerp(color, lerp(underwater, shipCol, mirFresnel), shipMix);   // #165: the ships in the mirror
                bool localSmokeMirror = (_GunSmokeOptimization & GUN_SMOKE_LOCAL_REFLECTION) != 0;
                const float smokeMirrorEnd = 1600.0;
                [branch] if (_PowderMirrorCount > 0 && _PowderSmokeMirrorMode > 0 && dist < smokeMirrorEnd
                    && (!localSmokeMirror || (all(posWS.xz >= _PowderMirrorWater.xy) && all(posWS.xz <= _PowderMirrorWater.zw))))
                {
                    float stop = min(450.0, min(isleT, shipT));
                    float smokeT, smokeRangeFade;
                    half smoke = (half)OceanMirrorPowder(posWS, Rm, stop, smokeT, smokeRangeFade);
                    half3 smokeLight = mirLight * (0.48h * _ReflectionStrength);
                    [branch] if (smoke > 0.001h && ((_GunSmokeOptimization & GUN_SMOKE_LOW_DETAIL) != 0 || _PowderSmokeMirrorMode == 1))
                        smokeLight = GunSmokeLowDiffuse(ambient, mainLight.color) * (0.65h * _ReflectionStrength);
                    [branch] if (_PowderSmokeMirrorMode == 2 && _PowderScreenSmokeEnabled != 0 && smoke > 0.001h)
                    {
                        float3 samplePosition = posWS + Rm * smokeT;
                        float detailRange = (_GunSmokeOptimization & GUN_SMOKE_DISTANCE_LOD) != 0
                            ? 1.0 - GunSmokeDistanceLod(samplePosition) : 1.0;
                        half4 screenSmoke = 0.0h;
                        [branch] if (detailRange > 0.0) screenSmoke = OceanScreenPowder(samplePosition);
                        screenSmoke.a *= (half)(smokeRangeFade * detailRange);
                        half detail = smoothstep(0.02h, 0.32h, screenSmoke.a);
                        smokeLight = lerp(smokeLight, screenSmoke.rgb * _ReflectionStrength, detail);
                        smoke = lerp(smoke, screenSmoke.a, detail * 0.75h);
                    }
                    smoke *= 1.0h - smoothstep(1200.0, smokeMirrorEnd, dist);
                    half smokeFresnel = saturate(mirFresnel * 1.65h);
                    color = lerp(color, lerp(underwater, smokeLight, smokeFresnel), smoke * (1.0h - 0.4h * pitted));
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
                float2 fp = i.baseXZ * _FoamNoiseScale;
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
                    float trailNoise = OceanFoamNoise(i.baseXZ * 0.35 + 7.3);
                    foam = max(foam, saturate(trailFoam * (0.3 + 1.6 * trailNoise * n) - 0.12) * 0.85);
                    foam = max(foam, contact * contact * saturate(n * 1.5 + 0.1) * contactGate);
                    float wander = 0.65 + 0.8 * saturate(OceanFoamNoise(i.baseXZ * 0.0067 + 3.1));
                    float surfW = surfBase * wander;
                    float shore = saturate(1.0 - isle.y / surfW);
                    float phase = (isle.y + _OceanTime * _SurfSpeed) / max(_SurfSpacing, 0.5) * 6.2831853 + n * 2.5;
                    float surfLine = pow(saturate(sin(phase) * 0.5 + 0.5), 5.0);
                    float surf = shore * (shore * 0.55 + surfLine * 0.9 * lerp(0.4, 1.0, exposure)) * lerp(0.55, 1.0, exposure);
                    foam = max(foam, saturate(max(surf, shoalFoam) * (0.3 + 1.4 * n) - 0.1) * _SurfStrength * shoreFade);
                    // #164 (M8.12): waves breaking over the shelf — the same noise (no new reads), on the crests: the higher
                    // the water stands, the more breaks; patchy, drifting with the sea
                    // The swell's crests make the bands (the waves' lines are seen), the wind waves' crests and the noise
                    // tear them into patches (user, 2026-12-14: the whole height — wide bands too often; the wind waves
                    // alone — fine noise, no lines); the knob widens the patches (a lower threshold), it does not fade them
                    float longUp = saturate((i.height - i.windH) * 0.45 - 0.15);
                    float windUp = saturate(i.windH * 1.5);
                    float cover = shoalBand * _OceanShoalFoam;
                    float breaking = saturate((longUp * 0.75 + windUp * 0.35 + n * 0.4 - (1.05 - 0.3 * cover)) * 5.0);
                    foam = max(foam, breaking * saturate(shoalBand * 3.0) * 0.9);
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
                color = MixFogColor(color, fogColor, i.fogCoord);
            #if defined(FOG_LINEAR) || defined(FOG_EXP) || defined(FOG_EXP2)
                specular *= pow(abs(ComputeFogIntensity(i.fogCoord)), 0.3);
            #endif
                color += specular;
                return half4(color, 1);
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
