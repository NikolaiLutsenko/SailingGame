// A model of an island (or a part of it) past the terrain's edge (World/FarIslands, MECHANICS.md M22.10): coarse ground, its
// cover in the vertices; the woods are the game's plants photographed from above (World/FarWoods), the rock, grass and sand
// the terrain's own layers. What the terrain shows (_FarHole) and what is under the sea is cut away.
// In the depth texture: the sun's shafts and the rain end at it, else they lay on it whole as on the bare sky.
Shader "Hidden/SailingGame/FarIsland"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry+20" "RenderType" = "Opaque" }
        HLSLINCLUDE
        #pragma target 4.5
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
        #include "../WeatherFog.hlsl"
        #include "../FarIslands.hlsl"

        TEXTURE2D_ARRAY(_FarWoods); SAMPLER(sampler_FarWoods);        // thick woods, trees far apart, palms: colour × cover, cover
        TEXTURE2D_ARRAY(_FarWoodsShape);                              // normal x, z and height, × cover, cover
        TEXTURE2D_ARRAY(_IslandAlbedoArr); SAMPLER(sampler_IslandAlbedoArr);
        float4 _IslandLayerST[16], _IslandLayerTint[16], _IslandLayerAlt[16], _IslandAltTint[16];
        float4 _FoliageParams;   // IslandFlora (x: the sun through the leaves)
        float4 _FarLayers;   // the terrain's layers of the island's rock and sand

        struct A { float3 pos : POSITION; float3 n : NORMAL; half4 cover : COLOR; float2 wet : TEXCOORD0; };
        // centroid: with MSAA a small triangle's values were taken outside of it — sand over 1, bright blinking squares (2026-12-23)
        struct V2F { float4 pos : SV_POSITION; centroid float3 at : TEXCOORD0; centroid float3 n : TEXCOORD1; centroid half4 cover : TEXCOORD2; centroid half wet : TEXCOORD3; centroid float under : TEXCOORD4; };

        V2F Vert(A v)
        {
            V2F o;
            o.at = TransformObjectToWorld(v.pos);
            // at the terrain's edge down to its ground (the woods' height off), and on under it: no gap to look into
            float2 rim = abs(o.at.xz - _FarHole.xy);
            float past = max(rim.x, rim.y) - _FarHole.z;
            if (_FarFlip < 0.5) o.at.y -= 9.0 * (1.0 - max(v.cover.r, max(v.cover.g, v.cover.b))) * saturate(1.0 - past / 100.0) + 0.3 * clamp(-past, 0.0, 100.0);
            float2 off = o.at.xz - _WorldSpaceCameraPos.xz;
            float drop = dot(off, off) / (2.0 * 6360000.0);   // the Earth's curve
            o.at.y -= drop;
            // how far under the water it is still drawn: a little, or a pale strip shows along the shore; no more than the land
            // round here stands over it — of an island under the horizon there was a mirror and no island (#320)
            o.under = clamp(v.wet.y - drop, 0.0, 0.002 * length(off));
            o.n = v.n;
            o.cover = v.cover;
            o.wet = (half)v.wet.x;
            o.pos = TransformWorldToHClip(_FarFlip > 0.5 ? float3(o.at.x, -o.at.y, o.at.z) : o.at);
            o.pos.z = FarDepth(o.pos.z, o.pos.w);
            return o;
        }

        void Cut(float3 at, float under)
        {
            float2 off = abs(at.xz - _FarHole.xy);
            // upside down with the terrain's part too
            clip(_FarFlip < 0.5 && max(off.x, off.y) < _FarHole.z - 60.0 ? -1.0 : at.y + under);
        }

        float Lumps(float2 p) { return FarPatch(p); }

        // A layer of the terrain, the tile 1 / scale times larger as the terrain draws it far away
        half3 Layer(uint l, float2 xz, float scale)
        {
            return SAMPLE_TEXTURE2D_ARRAY(_IslandAlbedoArr, sampler_IslandAlbedoArr, xz * _IslandLayerST[l].x * scale, l).rgb * (half3)_IslandLayerTint[l].rgb;
        }

        half3 GrassToo(float2 xz)
        {
            float a = _IslandLayerAlt[1].x;
            bool has = a >= 0.0;
            return SAMPLE_TEXTURE2D_ARRAY(_IslandAlbedoArr, sampler_IslandAlbedoArr, xz * _IslandLayerST[1].x * 0.2317, has ? a : 1.0).rgb * (half3)(has ? _IslandAltTint[((uint)a - 16u) & 15u].rgb : _IslandLayerTint[1].rgb);
        }

            half4 Lit(V2F i) : SV_Target
            {
                Cut(i.at, i.under);
                float3 to = _WorldSpaceCameraPos - i.at;
                float way = length(to);
                float px = max(length(fwidth(i.at.xz)), 0.01);
                float2 xz = i.at.xz;
                float n1 = Lumps(xz / 45.0), n2 = Lumps(xz / 210.0 + 7.3), n3 = Lumps(xz / 620.0 + 3.1);
                half ragged = (half)(n1 * 0.6 + n2 * 0.4) - 0.5h;

                // what grows where: grass between the rock and the woods, palms at the back of the beach
                half sand = smoothstep(0.4h, 0.6h, i.cover.g + ragged * 0.5h);
                half rock = smoothstep(0.35h, 0.75h, i.cover.r + ragged * 0.9h) * (1.0h - sand);
                half open = saturate(i.cover.b + 2.0h * i.cover.r * (1.0h - i.cover.r) + 1.2h * i.cover.g + ragged * 0.6h);
                half sparse = smoothstep(0.3h, 0.6h, open), green = (1.0h - rock) * (1.0h - sand);
                half3 grow = half3(green * (1.0h - sparse), green * sparse + rock * 0.35h * (1.0h - i.cover.r), sand * smoothstep(1.0h, 0.8h, i.cover.g + ragged * 0.3h));

                // the ground
                half3 ground = 0.0h;
                [branch] if (sand > 0.01h) ground += Layer((uint)_FarLayers.y, xz, 1.0) * sand;
                [branch] if (rock > 0.01h) ground += lerp(Layer((uint)_FarLayers.x, xz, 0.2317), Layer((uint)_FarLayers.x, xz, 0.05), 0.5) * rock * (half)(0.8 + 0.4 * n2);
                [branch] if (green > 0.01h)
                {
                    half3 grass = lerp(Layer(1u, xz, 0.2317), GrassToo(xz), 0.5h * smoothstep(0.45h, 0.65h, (half)(n3 * 0.6 + n2 * 0.4)));
                    // straw where it is dry, dark where it is wet: as the terrain (M19.29)
                    half wet = i.wet + 0.16h * (half)(n1 - 0.5);
                    half3 tone = lerp(half3(1, 1, 1), half3(1.42h, 1.12h, 0.6h), saturate((0.5h - wet) * 2.4h)) * lerp(half3(1, 1, 1), half3(0.74h, 0.9h, 0.78h), saturate((wet - 0.5h) * 2.4h));
                    // under the woods the crowns' own colour, as the terrain paints it past 900 m; grass on the meadows only
                    half3 crown = half3(0.063h, 0.112h, 0.038h) * (half)(0.75 + 0.45 * Lumps(xz / 9.0));
                    half meadow = smoothstep(0.75h, 0.95h, i.cover.b + ragged * 0.3h);
                    ground += lerp(lerp(Layer(2u, xz, 0.2317), crown, 0.85h), grass, meadow) * tone * green * (half)(0.85 + 0.3 * n2);
                }

                // the plants on it
                float2 p = xz / 256.0;
                half4 plants = 0.0h, shape = 0.0h;
                half beyond = 0.0h;
                float flat = max(length(_MainLightPosition.xz), 1e-3), rise = _MainLightPosition.y / flat;
                float2 sunward = _MainLightPosition.xz / flat * (5.0 / 256.0);
                [unroll] for (int s = 0; s < 3; s++)
                    [branch] if (grow[s] > 0.01h)
                    {
                        plants += SAMPLE_TEXTURE2D_ARRAY(_FarWoods, sampler_FarWoods, p, s) * grow[s];
                        shape += SAMPLE_TEXTURE2D_ARRAY(_FarWoodsShape, sampler_FarWoods, p, s) * grow[s];
                        beyond += SAMPLE_TEXTURE2D_ARRAY(_FarWoodsShape, sampler_FarWoods, p + sunward, s).b * grow[s];
                    }
                half3 albedo = ground * (1.0h - plants.a) + plants.rgb;
                float3 n = normalize(i.n);
                n = normalize(n / max(n.y, 0.2) * float3(1.15, 1.0, 1.15) + float3(shape.r - 0.5 * shape.a, 0.0, shape.g - 0.5 * shape.a) * 2.4);
                // the crown 5 m towards the sun over this one: its shade; finer than a pixel — the mean of it
                half shut = (half)saturate(((beyond - shape.b) * 25.0 - 5.0 * rise) / 5.0);
                shut = lerp(shut, (half)saturate(0.55 - 0.3 * rise) * plants.a, (half)saturate(px / 8.0 - 0.4));
                // the hollows between the crowns see less of the sky
                half hollow = lerp(1.0h, 0.45h + 0.55h * saturate(shape.b * 25.0h / 7.0h), grow.x);
                // a crown stands up out of its slope: its side takes a low sun where the ground under it is turned away
                float2 bend = (shape.rg - 0.5 * shape.a) * 2.0 / max(shape.a, 0.05h);
                half crownSun = (half)saturate(dot(normalize(float3(bend.x, 0.6, bend.y)), _MainLightPosition.xyz));
                half faced = lerp((half)saturate(dot(n, _MainLightPosition.xyz)), crownSun, 0.5h * plants.a);
                half reached = FarSunShade(i.at + float3(0, 6, 0)), through = (1.0h - shut) * reached;
                half sun = faced * (1.0h - 0.85h * shut) * reached;
                half cloud = CloudShadow(i.at);
                half3 c = albedo * 0.96h * (_MainLightColor.rgb * CloudGapTint(cloud) * (cloud * sun) + FarSH((half3)n) * hollow) * i.cover.a;
                // the sun through the leaves, as FloraImpostor.shader
                half toSun = (half)saturate(dot(-to / way, _MainLightPosition.xyz));
                toSun *= toSun;
                c += plants.rgb * _MainLightColor.rgb * half3(1.0h, 1.05h, 0.55h) * ((half)_FoliageParams.x * 0.55h * toSun * toSun * through * cloud);
                // the murk over the woods (the user, 2026-12-23: not a fog — dark, damp, unevenly warmed air): in the hollows and low
                // down, thicker on the wet side and with a low sun, in slow drifting patches; none at the terrain's edge, whole 1.5 km past it
                float2 rim = abs(xz - _FarHole.xy);
                half past = (half)saturate((max(rim.x, rim.y) - _FarHole.z) / 1500.0);
                float2 drift = xz + _Time.y * float2(1.5, 0.9);
                half patches = (half)(Lumps(drift / 420.0) * 0.65 + Lumps(drift / 140.0 + 5.7) * 0.35);
                half mist = smoothstep(0.2h, 0.85h, patches) * (0.3h + 0.7h * saturate((1.0h - i.cover.a) * 3.0h)) * (half)exp(-max(i.at.y, 0.0) / 160.0);
                mist *= (half)_FarMurk.x * past * (0.5h + i.wet) * (1.0h - 0.6h * sand) * lerp(1.0h, 0.6h, (half)saturate(_MainLightPosition.y * 1.5)) * (1.5h - (half)abs(to.y) / (half)way);
                c = LandVapour(lerp(c, FarMurk(), saturate(mist)), i.at);
                return half4(FarHaze(c, to / way, way), 1.0h);
            }
        ENDHLSL

        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            ZWrite On
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Lit
            ENDHLSL
        }
        // upside down, for the sea's mirror (FarIslands.Flip)
        Pass
        {
            Name "Flipped"
            Tags { "LightMode" = "FarFlipped" }
            Cull Front
            ZWrite On
            HLSLPROGRAM
            #pragma vertex VertFlipped
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"
            // the light of the horizon's silhouettes, no plants or layers; near by the frame's own colour over it (Frag)
            V2F VertFlipped(A v)
            {
                V2F o = Vert(v);
                o.wet = (half)saturate(dot(normalize(o.n), _MainLightPosition.xyz)) * FarSunShade(o.at + float3(0, 6, 0));   // sunlit
                return o;
            }
            half4 Frag(V2F i) : SV_Target
            {
                Cut(i.at, i.under);
                i.cover = saturate(i.cover);
                i.wet = saturate(i.wet);
                float way = distance(i.at, _WorldSpaceCameraPos);
                // the same place upright in the frame, with its woods and rocks: smooth, it stood out beside the near land's
                // mirror (the user, 2026-12-23). Farther than a few km the shape is enough
                half known = 0.0h;
                half3 seen = 0.0h;
                [branch] if (way < 8000.0)
                {
                    float4 cs = TransformWorldToHClip(i.at);
                    float2 uv = ComputeScreenPos(cs).xy / max(cs.w, 1e-3);
                    [branch] if (cs.w > 0.0 && all(uv > 0.0) && all(uv < 1.0))
                    {
                        // a ship before it, or a nearer slope: not this land. The model is coarse, so with room to spare
                        float eye = LinearEyeDepth(SampleSceneDepth(uv), _ZBufferParams);
                        float2 toEdge = saturate(min(uv, 1.0 - uv) / 0.06);
                        known = (half)(saturate(3.0 - abs(eye - cs.w) / (15.0 + 0.04 * cs.w)) * toEdge.x * toEdge.y * smoothstep(8000.0, 4000.0, way));
                        seen = SampleSceneColor(uv);
                    }
                }
                half3 c = 0.0h;
                [branch] if (known < 0.99h)
                {
                    half spots = (half)(0.7 + 0.35 * Lumps(i.at.xz / 14.0 + i.at.y / 9.0) + 0.25 * Lumps(i.at.xz / 60.0));
                    c = LandVapour(FarLit(i.cover.rgb, i.wet, CloudShadow(i.at)) * lerp(spots, 1.0h, i.cover.g), i.at);
                }
                return lerp(half4(c, 1.0h) * FarClear(way), half4(seen, 1.0h), known);   // the haze: the mirrored sky's own
            }
            ENDHLSL
        }
        Pass
        {
            Tags { "LightMode" = "DepthOnly" }
            ColorMask R
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            half Frag(V2F i) : SV_Target { Cut(i.at, i.under); return i.pos.z; }
            ENDHLSL
        }
        Pass
        {
            Tags { "LightMode" = "DepthNormals" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            half4 Frag(V2F i) : SV_Target { Cut(i.at, i.under); return half4(NormalizeNormalPerPixel(i.n), 0.0h); }
            ENDHLSL
        }
    }
}
