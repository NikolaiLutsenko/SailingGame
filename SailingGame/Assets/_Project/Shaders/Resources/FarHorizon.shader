// The far islands along the horizon (World/FarIslands, MECHANICS.md M22.10): a low band round the camera; each pixel looks
// through the ridges at its bearing, the nearest first. Drawn before the sea with the ridges' own depth: the water behind an
// island does not cover it, the water before it does. It covers the sky, the clouds and the sun's disc by itself.
Shader "Hidden/SailingGame/FarHorizon"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent-20" "RenderType" = "Transparent" }
        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            Cull Off
            ZWrite On
            Blend One OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "../WeatherFog.hlsl"
            #include "../FarIslands.hlsl"

            float4 _FarBand;   // x, y: the slopes of the band's lower and upper edges

            struct V2F { float4 pos : SV_POSITION; float3 way : TEXCOORD0; };

            V2F Vert(float3 v : POSITION)
            {
                V2F o;
                o.way = float3(v.x, _FarFlip > 0.5 ? lerp(_FarBand.x - _FarBand.y, 0.0, v.y) : lerp(_FarBand.x, _FarBand.y, v.y), v.z);
                o.pos = TransformWorldToHClip(_WorldSpaceCameraPos + o.way * 1000.0);
            #if UNITY_REVERSED_Z
                o.pos.z = 2e-7 * o.pos.w;
            #else
                o.pos.z = (1.0 - 2e-6) * o.pos.w;
            #endif
                return o;
            }

            float4 Look(Texture2D<float4> tex, float2 origin, float2 dir, float slope, float px, inout float first)
            {
                float2 S = _WorldSpaceCameraPos.xz - origin;
                // upside down (the sea's mirror): as from under the water, looking up as steeply
                float side = _FarFlip > 0.5 ? -1.0 : 1.0, eye = _WorldSpaceCameraPos.y * side, u = FarColumn(dir), aside = dot(S, float2(dir.y, -dir.x)) * (FAR_COLUMNS / 6.2831853), along = dot(S, dir);
                float4 o = 0.0;
                float hid = 0.0;
                [loop] for (int r = 0; r < FAR_RIDGES; r++)
                {
                    // where the bake saw what lies here: the camera has moved since
                    float4 v = FarRow(tex, u + aside / FarLayers[r], r);
                    if (v.x < -0.0035) continue;
                    float d = v.y * 1000.0;
                    float t = max(d - along, 300.0), shore = clamp(v.w * 1000.0 - along, 200.0, t);
                    float cover = saturate(((v.x * d - eye) / t - slope) / px + 0.5);
                    // its foot sharp: a half-seen row hid the sea behind it by its depth, and was a strip of sky along the shore.
                    // Upside down up to 2 rows past the water's line, for the ripples and the halved picture, but no more than it
                    // stands over it: of an island under the horizon there was a mirror and no island (#320)
                    float past = _FarFlip > 0.5 ? clamp((v.x * d - eye) / t + eye / shore, 0.0, 2.0 * px) : 0.0;
                    cover *= step(-past, slope + eye / shore);
                    // a low top before a farther island, both under the horizon: the same strip, the same cure
                    if (_FarFlip < 0.5 && slope < 0.0) cover = step(0.5, cover);
                    [branch] if (cover > 0.004)
                    {
                        float3 at = _WorldSpaceCameraPos + float3(dir.x, 0.0, dir.y) * t;
                        half shade = CloudShadow(at);
                        // up the slope from the shore (0) to the top (1)
                        float foot = -eye / shore, high = (v.x * d - eye) / t, tall = max(high - foot, 1e-4), up = saturate((slope - foot) / tall);
                        // a beach of 65 m, by its share of the pixel where it is thinner
                        float deep = max(t - shore, 200.0);
                        half sand = (half)saturate((65.0 - up * deep) / max(px / tall * deep, 30.0));
                        half3 c = FarLit(FarFace(at.xz, up * (v.x * d + d * d / 12720000.0), sand), (half)v.z, shade);
                        // its foot in the murk, as the models' (FarIsland.shader)
                        half mist = 0.6h * (half)_FarMurk.x * (1.0h - sand) * (half)(1.0 - smoothstep(0.0, 0.7, up));
                        c = LandVapour(lerp(c, FarMurk(), saturate(mist)), float3(at.x, up * (v.x * d + d * d / 12720000.0), at.z), true);
                        // in the mirror the haze is the mirrored sky's own: the land only fades into it, as the near islands' there
                        float clear = 1.0;
                        [branch] if (_FarFlip > 0.5) clear = FarClear(t);
                        else c = FarHaze(c, normalize(-float3(dir.x, slope, dir.y)), t);
                        if (hid < 0.01) first = min(first, shore);
                        o += float4(c, 1.0) * (clear * cover * (1.0 - hid));
                        hid += cover * (1.0 - hid);
                        if (hid > 0.99) break;
                    }
                }
                return o;
            }

            float4 Frag(V2F i, out float depth : SV_Depth) : SV_Target
            {
                float flat = length(i.way.xz), slope = i.way.y / flat * (_FarFlip > 0.5 ? -1.0 : 1.0), px = max(length(float2(ddx(slope), ddy(slope))), 1e-6), first = 1e6;
                float2 dir = i.way.xz / flat;
                float4 c = Look(_FarHorizon, _FarOrigin.xy, dir, slope, px, first);
                [branch] if (_FarInfo.y < 0.999) c = lerp(Look(_FarHorizonWas, _FarOrigin.zw, dir, slope, px, first), c, _FarInfo.y);
                clip(c.a - 0.004);
                float4 at = TransformWorldToHClip(_WorldSpaceCameraPos + float3(dir.x, _FarFlip > 0.5 ? -slope : slope, dir.y) * first);
                depth = FarDepth(at.z, at.w) / at.w;
                return c;
            }
            ENDHLSL
        }
    }
}
