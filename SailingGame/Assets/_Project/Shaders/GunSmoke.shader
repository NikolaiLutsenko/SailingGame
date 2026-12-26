Shader "SailingGame/GunSmoke"
{
    // Powder smoke from a baked flipbook with 6-way lighting (Tools/Blender/bake_gun_smoke.py).
    // The puff was rendered lit from each of 6 directions; here they are mixed by where the sun is relative to the
    // billboard, so the real simulated billows get a lit and a shaded side that follow our sun. Sky light uses the same maps.
    //   _MapA: R = lit from right, G = top, B = back (behind the puff), A = opacity
    //   _MapB: R = lit from left,  G = bottom, B = front (camera side)
    // Particles may be rotated (the maps' frame is taken from the sprite via screen derivatives); half are mirrored (swaps right and left).
    // Particle vertex streams: Position, Color, UV (xy), UV2 (zw), AnimBlend (TEXCOORD1.x), StableRandomX (TEXCOORD1.y), AgePercent (TEXCOORD1.z).
    // No sun shadow: on the smoke it flickered at dawn (long shadows across the drifting puffs, 2026-12-08).
    Properties
    {
        _MapA ("6-way A (right, top, back, alpha)", 2D) = "black" {}
        _MapB ("6-way B (left, bottom, front)", 2D) = "black" {}
        _Grid ("Flipbook Grid", Float) = 8
        _Tint ("Smoke Tint", Color) = (0.75, 0.7275, 0.69, 1)   // 0.75 of white: under the weather light it shone (2026-12-08)
        _DustTint ("Wood Dust Tint (vertex colour G = 0)", Color) = (0.7, 0.62, 0.52, 1)
        _SunScale ("Sun Strength", Range(0, 3)) = 1.3
        _SkyScale ("Sky Strength", Range(0, 3)) = 2.0
        _SunHue ("Sun Hue Toward Yellow (1 as is, lower more yellow)", Range(0.2, 1)) = 0.5
        _SunSaturation ("Sun Colour Saturation (lit side)", Range(0, 1)) = 0.8
        _LiftSaturation ("Shaded Side: Sun Colour Kept", Range(0, 1)) = 0
        _Opacity ("Opacity", Range(0, 3)) = 1.2
        _Softness ("Soft Particle Distance (m)", Range(0.01, 5)) = 1.5
        _NearFade ("Fade Near Camera (m)", Range(0.1, 5)) = 1.5
        _ShadowLift ("Lift Shadows Toward The Average", Range(0, 1)) = 0.3
        _YoungLift ("Extra Lift While Young", Range(0, 1)) = 0.3
        _GlowStrength ("Fire Glow Inside Young Smoke", Range(0, 20)) = 6
        _GlowTime ("Fire Glow Lasts (part of life)", Range(0.01, 0.3)) = 0.07
        _UnderGlow ("Lit From Below By Fire (vertex R)", Range(0, 10)) = 0
        _UnderGlowTime ("Lit From Below Lasts (part of life)", Range(0.01, 0.5)) = 0.12
        _ErodeStart ("Thinning Starts At Age", Range(0, 1)) = 0.04
        _ErodeMax ("Thinning Strength", Range(0, 1)) = 1
        [HideInInspector] _SingleJet ("Single Gun Smoke", Float) = 0
        [HideInInspector] _SingleJetExpansion ("Single Gun Expansion", Vector) = (0, 0, 0, 0)
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        Blend SrcAlpha OneMinusSrcAlpha
        ZWrite Off
        Cull Off

        HLSLINCLUDE
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "FireCommon.hlsl"
            #define LAND_SHADE_SAMPLER sampler_LinearClamp
            #include "WeatherFog.hlsl"
            #include "NightGlow.hlsl"
            #include "OceanCommon.hlsl"

            TEXTURE2D(_MapA); SAMPLER(sampler_MapA);
            TEXTURE2D(_MapB); SAMPLER(sampler_MapB);
            TEXTURE2D_X_FLOAT(_GunSmokeSceneDepth);
            TEXTURE2D(_GunSmokeLowColor);
            TEXTURE2D(_GunSmokeLowDepth);
            float4 _GunSmokeLowSize;
            int _GunSmokeConservativeDepth;
            float _GunSmokeSeaLevel;

            CBUFFER_START(UnityPerMaterial)
                float4 _MapA_ST;
                float _Grid;
                half4 _Tint;
                half4 _DustTint;
                half _SunScale;
                half _SkyScale;
                half _SunSaturation;
                half _LiftSaturation;
                half _SunHue;
                half _Opacity;
                half _Softness;
                half _NearFade;
                half _ShadowLift;
                half _YoungLift;
                half _GlowStrength;
                half _GlowTime;
                half _UnderGlow;
                half _UnderGlowTime;
                half _ErodeStart;
                half _ErodeMax;
                half _SingleJet;
                float4 _SingleJetExpansion;
            CBUFFER_END

            // #250: the jets drawn as GPU-instanced quads (GunSmoke.cs, InstanceJets): a particle is 64 bytes here instead
            // of four 60-byte vertices. The layout follows the renderer's streams: Color, AnimFrame, StableRandomX, AgePercent.
            struct SmokeInstanceData
            {
                float3x4 transform;
                uint color;
                float animFrame;
                float random;
                float age;
            };
            #define UNITY_PARTICLE_INSTANCE_DATA SmokeInstanceData
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/ParticlesInstancing.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                half4 color       : COLOR;
                float4 uv         : TEXCOORD0;   // xy = this frame, zw = next frame
                float4 extra      : TEXCOORD1;   // blend, random, age, size (jet only)
                float3 centerWS   : TEXCOORD2;   // particle centre (jet only)
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4 color       : COLOR;
                float4 uv         : TEXCOORD0;
                float4 extra      : TEXCOORD1;
                float3 positionWS : TEXCOORD2;
                float fogCoord    : TEXCOORD3;
                half3 glow        : TEXCOORD4;   // lanterns, flashes and fires at night
                float3 glowDir    : TEXCOORD5;   // where most of it comes from, × its brightness
                float4 tileRollAndThin : TEXCOORD6;
                nointerpolation float4 centerWS : TEXCOORD7;
                half landShade    : TEXCOORD8;   // 0 in a hill's shade
            };

            #if defined(UNITY_PARTICLE_INSTANCING_ENABLED)
            float2 SmokeTile(float frame, float2 uv)
            {
                return float2(fmod(frame, _Grid) + uv.x, _Grid - 1.0 - floor(frame / _Grid) + uv.y) / _Grid;
            }
            #endif

            Varyings vert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                #if defined(UNITY_PARTICLE_INSTANCING_ENABLED)
                {
                    // what the billboard's vertex streams carried, from the instance
                    SmokeInstanceData d = unity_ParticleInstanceData[unity_InstanceID];
                    v.color = half4(d.color & 255, (d.color >> 8) & 255, (d.color >> 16) & 255, (d.color >> 24) & 255) * (1.0 / 255.0);
                    float frame = floor(d.animFrame);
                    float2 quad = v.uv.xy;
                    v.uv = float4(SmokeTile(frame, quad), SmokeTile(min(frame + 1.0, _Grid * _Grid - 1.0), quad));
                    v.centerWS = float3(d.transform._14, d.transform._24, d.transform._34);
                    v.extra = float4(frac(d.animFrame), d.random, d.age, length(float3(d.transform._11, d.transform._21, d.transform._31)));
                }
                #endif
                o.positionWS = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.color = v.color;
                o.uv = v.uv;
                o.extra = v.extra;
                // A billboard corner must lie within its own size of the particle centre.
                float3 fromCenter = v.centerWS - o.positionWS;
                o.centerWS = float4(v.centerWS, dot(fromCenter, fromCenter) <= v.extra.w * v.extra.w * 1.25 ? 1.0 : 0.0);
                o.tileRollAndThin.w = 0.0;
                if (_SingleJet > 0.5h && (_GunSmokeOptimization & GUN_SMOKE_DISTANCE_LOD) != 0)
                {
                    o.tileRollAndThin.w = GunSmokeDistanceLod(o.centerWS.w > 0.5 ? v.centerWS : o.positionWS);
                    if (v.color.b > 0.2h && v.color.b < 0.8h) o.color.a *= 1.0h - (half)o.tileRollAndThin.w;
                }
                float roll = 0.0;
                if (_SingleJet > 0.5h)
                {
                    float direction = v.color.b > 0.5h ? 1.0 : -1.0;
                    float jetAge = v.extra.z * _SingleJetExpansion.z;
                    float size = 1.0 + _SingleJetExpansion.x * (1.0 - exp(-_SingleJetExpansion.y * jetAge));
                    roll = direction * lerp(1.9, 2.8, v.extra.y) * (1.0 - rcp(size));
                }
                sincos(roll, o.tileRollAndThin.x, o.tileRollAndThin.y);
                float thinningStart = _SingleJet > 0.5h ? 0.018 : _ErodeStart;
                float thinningRate = _SingleJet > 0.5h ? 2.65 : 1.6;
                float thin = saturate((v.extra.z - thinningStart) / max(1.0 - thinningStart, 1e-3));
                o.tileRollAndThin.z = lerp(1.0, pow(abs(1.0 - thin), thinningRate), _ErodeMax);
                o.fogCoord = ComputeFogFactor(o.positionCS.z);
                // Per vertex: a broadside's smoke is many layers deep, per pixel it would cost too much
                float3 glow = 0.0, dir = 0.0;
                int glowCount = (int)_GlowCount;
                [loop] for (int k = 0; k < glowCount; k++)
                {
                    float3 toLight;
                    float3 lit = GlowAt(k, o.positionWS, 12.0, toLight);
                    glow += lit;
                    dir += toLight * dot(lit, float3(0.3, 0.6, 0.1));
                }
                o.glow = (half3)min(glow, 12.0);
                o.glowDir = dir;
                o.landShade = LandShade(o.positionWS);
                return o;
            }

            // Mirror a flipbook uv inside its own tile
            float2 MirrorInTile(float2 uv)
            {
                float2 t = uv * _Grid;
                float2 cell = floor(t);
                float2 local = t - cell;
                local.x = 1.0 - local.x;
                return (cell + local) / _Grid;
            }

            float2 RollInTile(float2 uv, float2 rotation)
            {
                float2 cell = floor(uv * _Grid);
                float2 local = uv * _Grid - cell - 0.5;
                float2 turned = float2(local.x * rotation.y - local.y * rotation.x,
                                       local.x * rotation.x + local.y * rotation.y);
                return (cell + clamp(turned + 0.5, 0.001, 0.999)) / _Grid;
            }

            float HullCoverage(float3 positionWS, float4 centerWS)
            {
                float coverage = 1.0;
                [loop] for (uint m = OceanHullsAt(positionWS.xz); m != 0; m &= m - 1)
                {
                    int h = (int)firstbitlow(m);
                    if (_OceanHullsParams2[h].x < 0.5) continue;
                    // the box of OceanNearHulls first, the matrix only in it
                    float4 bow = _OceanHullsBow[h];
                    float2 rel = positionWS.xz - bow.xy;
                    float aft = -dot(rel, bow.zw);
                    if (aft < -18.0 || aft > _OceanHullsWave[h].w + 18.0 || abs(dot(rel, float2(bow.w, -bow.z))) > 42.0) continue;
                    float4 box = _OceanHullsParams[h], hull = _OceanHullsParams2[h];
                    float3 p = mul(_OceanHullsWorldToLocal[h], float4(positionWS, 1.0)).xyz;
                    float along = (p.z - box.x) / max(box.y - box.x, 0.01);
                    if (along <= 0.0 || along >= 1.0 || p.y >= hull.w + 1.15) continue;
                    float3 c = mul(_OceanHullsWorldToLocal[h], float4(centerWS.xyz, 1.0)).xyz;
                    float slice = along * 15.0;
                    int i = min((int)slice, 14);
                    float width = lerp(OceanHullWidthAtSlice(h, i), OceanHullWidthAtSlice(h, i + 1), slice - i);
                    float across = p.x - hull.y, centerAcross = c.x - hull.y;
                    // Always keep the exposed side of the puff intact. Only its crossing tail is masked.
                    float wall = abs(across) - width;
                    float centerSide = smoothstep(-0.45, 0.45, centerAcross);
                    float sameSide = centerWS.w > 0.5
                        ? lerp(smoothstep(-0.3, 0.3, -across), smoothstep(-0.3, 0.3, across), centerSide) : 1.0;
                    float clearWall = smoothstep(-0.25, 0.85, wall) * sameSide;
                    float aboveDeck = smoothstep(hull.w - 0.15, hull.w + 1.15, p.y);
                    float aroundEnds = 1.0 - smoothstep(0.0, 0.045, min(along, 1.0 - along));
                    coverage = min(coverage, max(max(aboveDeck, aroundEnds), clearWall));
                }
                return coverage;
            }

            float SmokeSceneEye(float2 uv)
            {
                uint2 pixel = uint2(clamp(uv * _ScaledScreenParams.xy, 0.0, _ScaledScreenParams.xy - 1.0));
                return LinearEyeDepth(LOAD_TEXTURE2D_X(_GunSmokeSceneDepth, pixel).r, _ZBufferParams);
            }

            float ConservativeSceneEye(float2 uv)
            {
                // The half-resolution raster can only reject what is hidden in every covered full pixel.
                float2 halfPixel = 0.5 / _ScaledScreenParams.xy;
                float a = SmokeSceneEye(uv - halfPixel);
                float b = SmokeSceneEye(uv + float2(halfPixel.x, -halfPixel.y));
                float c = SmokeSceneEye(uv + float2(-halfPixel.x, halfPixel.y));
                float d = SmokeSceneEye(uv + halfPixel);
                return max(max(a, b), max(c, d));
            }

            float SpriteSceneEye(float2 uv)
            {
                if (_GunSmokeConservativeDepth != 1) return SmokeSceneEye(uv);
                return LOAD_TEXTURE2D_X(_GunSmokeSceneDepth, uint2(uv * _GunSmokeLowSize.xy)).r;
            }

            half4 ShadeSmoke(Varyings i, bool lowRes)
            {
                // Reject transparent corners and occluded pixels before sampling the lighting flipbook.
                float2 local = frac(i.uv.xy * _Grid) - 0.5;
                float tileEdge = 1.0 - smoothstep(0.36, 0.49, length(local));
                float2 screenUV = lowRes ? i.positionCS.xy * _GunSmokeLowSize.zw : GetNormalizedScreenSpaceUV(i.positionCS);
                float sceneEye = (lowRes || _GunSmokeConservativeDepth == 2)
                    ? SpriteSceneEye(screenUV) : LinearEyeDepth(SampleSceneDepth(screenUV), _ZBufferParams);
                float particleEye = LinearEyeDepth(i.positionCS.z, _ZBufferParams);
                float coverage = tileEdge * i.color.a;
                coverage *= saturate((sceneEye - particleEye) / _Softness);
                coverage *= saturate((particleEye - _NearFade * 0.5) / _NearFade);
                if (_SingleJet > 0.5h)
                    coverage *= smoothstep(-0.25, 0.95, i.positionWS.y - _GunSmokeSeaLevel);
                bool mirrored = i.extra.y > 0.5;
                float2 frame0 = i.uv.xy, frame1 = i.uv.zw;
                if (_SingleJet > 0.5h)
                {
                    frame0 = RollInTile(frame0, i.tileRollAndThin.xy);
                    frame1 = RollInTile(frame1, i.tileRollAndThin.xy);
                }
                float2 uv0 = mirrored ? MirrorInTile(frame0) : frame0;
                float2 uv1 = mirrored ? MirrorInTile(frame1) : frame1;
                float2 gradX0 = ddx(uv0), gradY0 = ddy(uv0);
                float2 gradX1 = ddx(uv1), gradY1 = ddy(uv1);
                float3 dp1 = ddx(i.positionWS), dp2 = ddy(i.positionWS);
                float2 duv1 = ddx(frame0), duv2 = ddy(frame0);
                clip(coverage - 0.002);
                float age = _SingleJet > 0.5h ? i.extra.z * _SingleJetExpansion.z : i.extra.z;
                float thin = i.tileRollAndThin.z;
                // The atlas alpha is at most one, so a very faint fragment cannot survive later shading.
                coverage *= thin;
                clip(coverage - 0.002);
                if (_SingleJet > 0.5h)
                {
                    coverage *= HullCoverage(i.positionWS, i.centerWS);
                    clip(coverage - 0.002);
                }
                half4 a = lerp(SAMPLE_TEXTURE2D_GRAD(_MapA, sampler_MapA, uv0, gradX0, gradY0),
                               SAMPLE_TEXTURE2D_GRAD(_MapA, sampler_MapA, uv1, gradX1, gradY1), i.extra.x);

                float alpha = saturate(a.a * _Opacity) * coverage;
                clip(alpha - 0.002);
                alpha *= smoothstep(0.002, 0.014, alpha);
                float3 toCam = GetWorldSpaceNormalizeViewDir(i.positionWS);
                Light sun = GetMainLight();
                sun.color *= i.landShade;
                half3 tint = lerp(_DustTint.rgb, _Tint.rgb, i.color.g);
                [branch] if ((_GunSmokeOptimization & GUN_SMOKE_LOW_DETAIL) != 0 && _SingleJet > 0.5h)
                {
                    half relief = lerp(0.52h, 0.95h, saturate(a.g));
                    half3 color = GunSmokeLowDiffuse(SampleSH(float3(0, 1, 0)), sun.color) * relief;
                    color += _PowderSmokeLowTint.rgb * i.glow * 0.55h;
                    color += half3(1.0h, 0.61h, 0.30h) * (i.color.r * saturate(1.0h - age * 30.0h) * a.a * 0.32h);
                    return half4(MixFogColor(color, WeatherFogColor(toCam), i.fogCoord), alpha);
                }
                half3 sunHue = SunHueToYellow(sun.color, _SunHue);
                half3 liftColor = SunOnParticles(sunHue, _LiftSaturation);
                half cheap = 0.0h;
                half3 cheapColor = 0.0h;
                [branch] if (((_GunSmokeOptimization & GUN_SMOKE_SPRITE_LIGHTING) != 0 || i.tileRollAndThin.w > 0.0)
                    && _SingleJet > 0.5h)
                {
                    // Use a fixed half-resolution reference so a target resolution change cannot switch the lighting.
                    float2 referenceScale = lowRes ? (2.0 * _GunSmokeLowSize.xy / _ScaledScreenParams.xy) : 2.0;
                    float tilePixels = rcp(max(length(duv1) * referenceScale.x, length(duv2) * referenceScale.y) * _Grid + 1e-5);
                    float small = 1.0 - smoothstep(10.0, 22.0, tilePixels);
                    float faint = 1.0 - smoothstep(0.17, 0.43, i.color.a * thin);
                    float mature = smoothstep(0.12, 0.28, i.extra.z);
                    cheap = (half)max(max(i.tileRollAndThin.w, mature), max(small, faint) * smoothstep(0.11, 0.23, age));
                    [branch] if (cheap > 0.0h)
                    {
                        half3 ambient = max(SampleSH(float3(0, 1, 0)), 0.0h);
                        half relief = lerp(0.60h, 1.0h, saturate(a.g));
                        cheapColor = tint * (ambient * (0.55h * _SkyScale) + liftColor * (0.24h * _SunScale)) * relief;
                        cheapColor += tint * i.glow * 0.55h;
                        cheapColor = MixFogColor(cheapColor, WeatherFogColor(toCam), i.fogCoord);
                    }
                    [branch] if (cheap >= 0.999h) return half4(cheapColor, alpha);
                }
                half4 b = lerp(SAMPLE_TEXTURE2D_GRAD(_MapB, sampler_MapB, uv0, gradX0, gradY0),
                               SAMPLE_TEXTURE2D_GRAD(_MapB, sampler_MapB, uv1, gradX1, gradY1), i.extra.x);
                half right = mirrored ? b.r : a.r;
                half left = mirrored ? a.r : b.r;
                half top = a.g, bottom = b.g, back = a.b, front = b.b;

                // The light maps' frame: the texture's own right and up on the billboard (from the screen derivatives, so a
                // puff turned or flipped keeps its light from the right side), and toward the camera
                float3 dp2perp = cross(dp2, toCam), dp1perp = cross(toCam, dp1);
                float3 texRight = dp2perp * duv1.x + dp1perp * duv2.x;
                float3 texUp = dp2perp * duv1.y + dp1perp * duv2.y;
                texRight = dot(texRight, texRight) > 1e-20 ? normalize(texRight) : UNITY_MATRIX_V[0].xyz;
                texUp = dot(texUp, texUp) > 1e-20 ? normalize(texUp) : UNITY_MATRIX_V[1].xyz;
                // Squared weights add up to 1 for any direction
                #define SIX_WAY(D) (right * pow(saturate(dot(D, texRight)), 2) + left * pow(saturate(-dot(D, texRight)), 2)                                   + top * pow(saturate(dot(D, texUp)), 2) + bottom * pow(saturate(-dot(D, texUp)), 2)                                   + front * pow(saturate(dot(D, toCam)), 2) + back * pow(saturate(-dot(D, toCam)), 2))
                half sunLight = SIX_WAY(sun.direction);
                half litUp = SIX_WAY(float3(0, 1, 0)), litDown = SIX_WAY(float3(0, -1, 0));

                // White smoke scatters light many times inside: its shaded side is never black. Lift the shadows toward
                // the puff's average brightness; a young, dense puff glows a bit more (and the flash is still in it).
                half average = (right + left + top + bottom + front + back) / 6.0;
                half lift = saturate(_ShadowLift + _YoungLift * (1.0 - saturate(age / 0.3)));
                half liftLight = (max(sunLight, average * 1.1) - sunLight) * lift;

                // Sky: from above (top map), from below (bottom map, the sea), all round (sides)
                half sides = (right + left + front + back) * 0.25;
                half3 sky = SampleSH(float3(0, 1, 0)) * litUp * 0.45
                          + SampleSH(float3(0, -1, 0)) * litDown * 0.25
                          + SampleSH(normalize(float3(toCam.x, 0.0, toCam.z) + 1e-4)) * sides * 0.55;

                // The lit side in the sun's colour, a little greyed (_SunSaturation 0.8: at 1 pink at dusk); the lifted
                // shaded side weaker (_ShadowLift 0.3) and grey (_LiftSaturation 0): lifted in the sun's colour the whole
                // flat puff went pink at dusk (2026-12-08)
                // Its hue first moved toward yellow (_SunHue): the deep-red dusk sun made the smoke red (2026-12-08)
                half3 sunLit = SunOnParticles(sunHue, _SunSaturation);

                // Vertex colour G: 1 = powder smoke, 0 = dust and smoke from smashed wood (a hit)
                half3 color = tint * ((sunLit * sunLight + liftColor * liftLight) * _SunScale + sky * _SkyScale);
                // Keep the six-way pattern in the body and fill the thin rim with sky and sun.
                [branch] if (_SingleJet > 0.5h)
                {
                    half3 ambient = max(SampleSH(float3(0, 1, 0)), 0.0h);
                    half3 softLight = tint * (ambient * (0.31h * _SkyScale) + liftColor * (0.16h * _SunScale));
                    half rim = smoothstep(0.025h, 0.18h, a.a) * (1.0h - smoothstep(0.22h, 0.64h, a.a));
                    color = lerp(color, max(color, softLight), rim * 0.72h);
                    // Local differences in the baked lighting leave grey folds in the body.
                    half folds = saturate(0.5h + (max(top, max(right, front)) - sunLight) * 1.75h);
                    half body = smoothstep(0.24h, 0.72h, a.a);
                    color *= 1.0h - body * folds * 0.29h;
                }
                // Fire still burning inside the young smoke near the muzzle (vertex colour R = how hot this puff starts):
                // glows from its dense core, cools from yellow through orange to red, then it is just smoke
                float heat = i.color.r * (1.0 - smoothstep(0.0, _GlowTime, age));
                float T = lerp(800.0, 2600.0, heat * saturate(a.a * 1.3));
                float glow = pow(saturate((T - 800.0) / 1800.0), 2.0);
                color += BlackbodyColor(T) * glow * _GlowStrength * heat;
                // A fire under the smoke lights its underside orange (the bottom-lit map), fading as the puff rises
                half under = i.color.r * _UnderGlow * (1.0 - smoothstep(0.0, _UnderGlowTime, age));
                color += BlackbodyColor(1500.0) * litDown * under;
                [branch] if (_SingleJet > 0.5h)
                {
                    half flash = i.color.r * (1.0h - smoothstep(0.0h, 0.035h, age));
                    color += BlackbodyColor(2600.0) * flash * lerp(0.38h, 0.82h, saturate(a.a));
                }
                // Lit by flashes, fires and lanterns at night; half of it whatever the side (they burn inside the smoke too)
                [branch] if (i.glow.r > 1e-3)
                {
                    float dl = dot(i.glowDir, i.glowDir);
                    float3 gd = dl > 1e-10 ? i.glowDir * rsqrt(dl) : toCam;
                    half gl = SIX_WAY(gd);
                    color += tint * i.glow * (0.5h * gl + 0.5h * average);
                }
                color = MixFogColor(color, WeatherFogColor(toCam), i.fogCoord);
                return half4(lerp(color, cheapColor, cheap), alpha);
            }
        ENDHLSL

        Pass
        {
            Name "GunSmoke"
            Tags { "LightMode" = "UniversalForward" }
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma multi_compile_instancing
            #pragma instancing_options procedural:ParticleInstancingSetup
            #pragma fragment frag
            #pragma multi_compile_fog
            half4 frag(Varyings i) : SV_Target
            {
                return ShadeSmoke(i, false);
            }
            ENDHLSL
        }

        Pass
        {
            Name "GunSmokeForeground"
            Tags { "LightMode" = "GunSmokeForeground" }
            Blend One OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma multi_compile_instancing
            #pragma instancing_options procedural:ParticleInstancingSetup
            #pragma fragment frag
            #pragma multi_compile_fog
            half4 frag(Varyings i) : SV_Target
            {
                clip(_SingleJet - 0.5h);
                half4 smoke = ShadeSmoke(i, _GunSmokeLowSize.x > 0.0);
                return half4(smoke.rgb * smoke.a, smoke.a);
            }
            ENDHLSL
        }

        Pass
        {
            Name "GunSmokeWeightedDepth"
            Tags { "LightMode" = "GunSmokeWeightedDepth" }
            Blend One OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma multi_compile_instancing
            #pragma instancing_options procedural:ParticleInstancingSetup
            #pragma fragment frag
            #pragma multi_compile_fog
            struct SmokeTargets
            {
                half4 color : SV_Target0;
                float4 depth : SV_Target1;
            };

            SmokeTargets frag(Varyings i)
            {
                clip(_SingleJet - 0.5h);
                half4 smoke = ShadeSmoke(i, _GunSmokeLowSize.x > 0.0);
                float eye = LinearEyeDepth(i.positionCS.z, _ZBufferParams);
                SmokeTargets output;
                output.color = half4(smoke.rgb * smoke.a, smoke.a);
                output.depth = float4(eye * smoke.a, smoke.a, 0.0, smoke.a);
                return output;
            }
            ENDHLSL
        }

        Pass
        {
            Name "GunSmokeUpsample"
            Tags { "LightMode" = "GunSmokeUpsample" }
            Blend One OneMinusSrcAlpha
            ZTest Always
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex FullscreenVert
            #pragma fragment Upsample

            float4 FullscreenVert(uint vertex : SV_VertexID) : SV_Position
            {
                return GetFullScreenTriangleVertexPosition(vertex);
            }

            half4 Upsample(float4 position : SV_Position) : SV_Target
            {
                float2 uv = GetNormalizedScreenSpaceUV(position);
                [branch] if ((_GunSmokeOptimization & GUN_SMOKE_LOW_DETAIL) != 0)
                {
                    half4 smoke = SAMPLE_TEXTURE2D_LOD(_GunSmokeLowColor, sampler_LinearClamp, uv, 0);
                    if (smoke.a < 0.001h) return 0.0h;
                    float2 depth = SAMPLE_TEXTURE2D_LOD(_GunSmokeLowDepth, sampler_LinearClamp, uv, 0).rg;
                    float eye = SmokeSceneEye(uv);
                    float smokeEye = depth.x / max(depth.y, 0.0001);
                    return smoke * smoothstep(0.0, max(0.12, min(0.8, eye * 0.012)), eye - smokeEye)
                        * smoothstep(0.001h, 0.010h, smoke.a);
                }
                float2 px = uv * _GunSmokeLowSize.xy - 0.5;
                float2 basePx = floor(px);
                float2 blend = frac(px);
                const int2 corners[4] = { int2(0, 0), int2(1, 0), int2(0, 1), int2(1, 1) };
                float4 weights = float4((1.0 - blend.x) * (1.0 - blend.y), blend.x * (1.0 - blend.y),
                                       (1.0 - blend.x) * blend.y, blend.x * blend.y);
                half4 taps[4];
                int2 at[4];
                [unroll] for (int i = 0; i < 4; i++)
                {
                    at[i] = clamp(int2(basePx) + corners[i], 0, int2(_GunSmokeLowSize.xy) - 1);
                    taps[i] = LOAD_TEXTURE2D(_GunSmokeLowColor, at[i]);
                }
                if (max(max(taps[0].a, taps[1].a), max(taps[2].a, taps[3].a)) < 0.0001h) return 0.0h;
                float eye = SmokeSceneEye(uv);
                float tolerance = max(0.12, min(0.8, eye * 0.012));
                float4 front, hasSmoke;
                [unroll] for (int j = 0; j < 4; j++)
                {
                    float2 smokeDepth = LOAD_TEXTURE2D(_GunSmokeLowDepth, at[j]).rg;
                    float smokeEye = smokeDepth.x / max(smokeDepth.y, 0.0001);
                    front[j] = smoothstep(0.0, tolerance, eye - smokeEye);
                    hasSmoke[j] = smoothstep(0.0001, 0.012, smokeDepth.y);
                }
                float4 sum = 0.0;
                float total = 0.0;
                // For four occupied taps wholly in front of the opaque surface, depth agreement
                // cannot change their weights. Skip the scene depth reads needed at silhouettes.
                [branch] if ((_GunSmokeOptimization & GUN_SMOKE_COMPOSITE_FAST_PATH) != 0
                    && all(front >= 1.0) && all(hasSmoke >= 1.0))
                {
                    [unroll] for (int j = 0; j < 4; j++) sum += taps[j] * weights[j];
                    total = 1.0;
                }
                else
                {
                    [unroll] for (int j = 0; j < 4; j++)
                    {
                        float tapEye = SmokeSceneEye((at[j] + 0.5) * _GunSmokeLowSize.zw);
                        float agreement = 1.0 - smoothstep(tolerance, tolerance * 3.0, abs(tapEye - eye));
                        float weight = weights[j] * max(agreement, front[j] * hasSmoke[j]);
                        sum += taps[j] * (weight * front[j]);
                        total += weight;
                    }
                }
                half4 smoke = (half4)(sum / max(total, 0.20));
                return smoke * smoothstep(0.0001h, 0.008h, smoke.a);
            }
            ENDHLSL
        }

        Pass
        {
            Name "GunSmokeReduceDepth"
            Tags { "LightMode" = "GunSmokeReduceDepth" }
            Blend Off
            ZTest Always
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex FullscreenVert
            #pragma fragment ReduceDepth

            float4 FullscreenVert(uint vertex : SV_VertexID) : SV_Position
            {
                return GetFullScreenTriangleVertexPosition(vertex);
            }

            float _GunSmokeDepthReductionDivisor;

            float ReduceDepth(float4 position : SV_Position) : SV_Target
            {
                [branch] if ((_GunSmokeOptimization & GUN_SMOKE_LOW_DETAIL) != 0)
                {
                    float2 uv = position.xy * _GunSmokeLowSize.zw;
                    float2 offset = _GunSmokeLowSize.zw * 0.31;
                    float4 eye = float4(SmokeSceneEye(uv - offset), SmokeSceneEye(uv + float2(offset.x, -offset.y)),
                        SmokeSceneEye(uv + float2(-offset.x, offset.y)), SmokeSceneEye(uv + offset));
                    return max(SmokeSceneEye(uv), max(max(eye.x, eye.y), max(eye.z, eye.w)));
                }
                if (_GunSmokeDepthReductionDivisor < 2.5)
                    return ConservativeSceneEye(position.xy * _GunSmokeLowSize.zw);

                // Keep the farthest full-resolution depth over the complete footprint, including odd target sizes.
                uint2 full = (uint2)_ScaledScreenParams.xy, low = (uint2)_GunSmokeLowSize.xy;
                uint2 pixel = (uint2)position.xy;
                #if UNITY_REVERSED_Z
                    float farthest = 1.0;
                    #define KEEP_FARTHEST min
                #else
                    float farthest = 0.0;
                    #define KEEP_FARTHEST max
                #endif
                [branch] if (all(full == low * 3))
                {
                    uint2 first = pixel * 3;
                    [unroll] for (uint y = 0; y < 3; y++)
                        [unroll] for (uint x = 0; x < 3; x++)
                            farthest = KEEP_FARTHEST(farthest, LOAD_TEXTURE2D_X(_GunSmokeSceneDepth, first + uint2(x, y)).r);
                }
                else if (all(full == low * 5))
                {
                    uint2 first = pixel * 5;
                    [unroll] for (uint y = 0; y < 5; y++)
                        [unroll] for (uint x = 0; x < 5; x++)
                            farthest = KEEP_FARTHEST(farthest, LOAD_TEXTURE2D_X(_GunSmokeSceneDepth, first + uint2(x, y)).r);
                }
                else
                {
                    uint2 first = pixel * full / low;
                    uint2 end = min(full, ((pixel + 1) * full + low - 1) / low);
                    [loop] for (uint y = first.y; y < end.y; y++)
                        [loop] for (uint x = first.x; x < end.x; x++)
                            farthest = KEEP_FARTHEST(farthest, LOAD_TEXTURE2D_X(_GunSmokeSceneDepth, uint2(x, y)).r);
                }
                #undef KEEP_FARTHEST
                return LinearEyeDepth(farthest, _ZBufferParams);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
