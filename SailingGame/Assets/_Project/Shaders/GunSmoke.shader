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

        Pass
        {
            Name "GunSmoke"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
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
            #include "WeatherFog.hlsl"
            #include "NightGlow.hlsl"

            TEXTURE2D(_MapA); SAMPLER(sampler_MapA);
            TEXTURE2D(_MapB); SAMPLER(sampler_MapB);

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

            struct Attributes
            {
                float4 positionOS : POSITION;
                half4 color       : COLOR;
                float4 uv         : TEXCOORD0;   // xy = this frame, zw = next frame
                float4 extra      : TEXCOORD1;   // x = blend to next frame, y = random, z = age 0..1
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
                float2 tileRoll   : TEXCOORD6;
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                o.positionWS = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.color = v.color;
                o.uv = v.uv;
                o.extra = v.extra;
                float roll = 0.0;
                if (_SingleJet > 0.5h)
                {
                    float direction = v.color.b > 0.5h ? 1.0 : -1.0;
                    float size = 1.0 + _SingleJetExpansion.x * (1.0 - exp(-_SingleJetExpansion.y * v.extra.z));
                    roll = direction * lerp(1.9, 2.8, v.extra.y) * (1.0 - rcp(size));
                }
                sincos(roll, o.tileRoll.x, o.tileRoll.y);
                o.fogCoord = ComputeFogFactor(o.positionCS.z);
                // Per vertex: a broadside's smoke is many layers deep, per pixel it would cost too much
                float3 glow = 0.0, dir = 0.0;
                [loop] for (int k = 0; k < (int)_GlowCount; k++)
                {
                    float3 toLight;
                    float3 lit = GlowAt(k, o.positionWS, 12.0, toLight);
                    glow += lit;
                    dir += toLight * dot(lit, float3(0.3, 0.6, 0.1));
                }
                o.glow = (half3)min(glow, 12.0);
                o.glowDir = dir;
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

            half4 frag(Varyings i) : SV_Target
            {
                bool mirrored = i.extra.y > 0.5;
                float2 frame0 = i.uv.xy, frame1 = i.uv.zw;
                if (_SingleJet > 0.5h)
                {
                    frame0 = RollInTile(frame0, i.tileRoll);
                    frame1 = RollInTile(frame1, i.tileRoll);
                }
                float2 uv0 = mirrored ? MirrorInTile(frame0) : frame0;
                float2 uv1 = mirrored ? MirrorInTile(frame1) : frame1;
                half4 a = lerp(SAMPLE_TEXTURE2D(_MapA, sampler_MapA, uv0), SAMPLE_TEXTURE2D(_MapA, sampler_MapA, uv1), i.extra.x);
                half4 b = lerp(SAMPLE_TEXTURE2D(_MapB, sampler_MapB, uv0), SAMPLE_TEXTURE2D(_MapB, sampler_MapB, uv1), i.extra.x);
                half right = mirrored ? b.r : a.r;
                half left = mirrored ? a.r : b.r;
                half top = a.g, bottom = b.g, back = a.b, front = b.b;

                // Thinning: the whole puff grows more and more see-through as it spreads (it keeps its size and
                // outline: nothing is eaten away from the edges, so it never shrinks to a core)
                float age = i.extra.z;
                // Fastest at first and easing off: no long dense spell, no sudden end — a long faint tail
                float thinningStart = _SingleJet > 0.5h ? 0.018 : _ErodeStart;
                float thinningRate = _SingleJet > 0.5h ? 2.65 : 1.6;
                float thin = saturate((age - thinningStart) / max(1.0 - thinningStart, 1e-3));
                thin = lerp(1.0, pow(abs(1.0 - thin), thinningRate), _ErodeMax);
                // The late frames of the flipbook reach the edges of their tile: fade out round the middle of the
                // frame, so the sprite's square (and the next frame bleeding in at its border) never shows
                float2 local = frac(i.uv.xy * _Grid) - 0.5;
                float tileEdge = 1.0 - smoothstep(0.36, 0.49, length(local));
                float density = saturate(a.a * _Opacity) * thin * tileEdge;
                float alpha = density * i.color.a;
                float2 screenUV = GetNormalizedScreenSpaceUV(i.positionCS);
                float sceneEye = LinearEyeDepth(SampleSceneDepth(screenUV), _ZBufferParams);
                float particleEye = LinearEyeDepth(i.positionCS.z, _ZBufferParams);
                alpha *= saturate((sceneEye - particleEye) / _Softness);
                alpha *= saturate((particleEye - _NearFade * 0.5) / _NearFade);
                clip(alpha - 0.002);

                // The light maps' frame: the texture's own right and up on the billboard (from the screen derivatives, so a
                // puff turned or flipped keeps its light from the right side), and toward the camera
                float3 toCam = GetWorldSpaceNormalizeViewDir(i.positionWS);
                float3 dp1 = ddx(i.positionWS), dp2 = ddy(i.positionWS);
                float2 duv1 = ddx(frame0), duv2 = ddy(frame0);
                float3 dp2perp = cross(dp2, toCam), dp1perp = cross(toCam, dp1);
                float3 texRight = dp2perp * duv1.x + dp1perp * duv2.x;
                float3 texUp = dp2perp * duv1.y + dp1perp * duv2.y;
                texRight = dot(texRight, texRight) > 1e-20 ? normalize(texRight) : UNITY_MATRIX_V[0].xyz;
                texUp = dot(texUp, texUp) > 1e-20 ? normalize(texUp) : UNITY_MATRIX_V[1].xyz;
                Light sun = GetMainLight();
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
                half3 sunHue = SunHueToYellow(sun.color, _SunHue);
                half3 sunLit = SunOnParticles(sunHue, _SunSaturation);
                half3 liftColor = SunOnParticles(sunHue, _LiftSaturation);

                // Vertex colour G: 1 = powder smoke, 0 = dust and smoke from smashed wood (a hit)
                half3 tint = lerp(_DustTint.rgb, _Tint.rgb, i.color.g);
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
                return half4(color, alpha);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
