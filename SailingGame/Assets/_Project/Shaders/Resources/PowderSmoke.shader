Shader "Hidden/SailingGame/PowderSmoke"
{
    HLSLINCLUDE
    #pragma target 4.5
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
    #define LAND_SHADE_SAMPLER sampler_LinearClamp
    #include "../WeatherFog.hlsl"

    #define MAX_REGIONS 24
    float4 _PowderRect[MAX_REGIONS];
    float4 _PowderCentre[MAX_REGIONS]; // xyz: world centre, w: box length
    float4 _PowderAxis[MAX_REGIONS];   // xyz: forward, w: height
    float4 _PowderGlow[MAX_REGIONS];   // xyz: local light, w: emitting side
    float4 _PowderExtra[MAX_REGIONS];  // closest hull, box width, close-view reach (zero for a full volume)
    float4x4 _PowderHullMatrix[4];
    float4 _PowderHullBox[4];
    float _PowderHullWidths[64];
    float4 _PowderAtlasScale; // per-region atlas depth, and half a voxel within a region
    float4 _PowderSize;
    float4 _PowderBounds;
    TEXTURE3D(_PowderDensity);
    SAMPLER(sampler_PowderDensity);
    TEXTURE2D(_PowderTex);

    struct RayVertex
    {
        float4 position : SV_POSITION;
        float2 uv : TEXCOORD0;
        nointerpolation uint jet : TEXCOORD1;
    };

    float2 RectClip(uint vertex, float4 rect)
    {
        const float2 corners[6] = { float2(0, 0), float2(1, 0), float2(0, 1),
                                    float2(0, 1), float2(1, 0), float2(1, 1) };
        float2 clip = lerp(rect.xy, rect.zw, corners[vertex]) * 2.0 - 1.0;
        clip.y *= _ProjectionParams.x;
        return clip;
    }

    float2 RectUV(float2 clip)
    {
        float2 uv = clip * 0.5 + 0.5;
    #if UNITY_UV_STARTS_AT_TOP
        uv.y = 1.0 - uv.y;
    #endif
        return uv;
    }

    RayVertex VolumeVert(uint vertex : SV_VertexID, uint instance : SV_InstanceID)
    {
        float2 clip = RectClip(vertex, _PowderRect[instance]);
        RayVertex output;
        output.position = float4(clip, UNITY_NEAR_CLIP_VALUE, 1.0);
        output.uv = RectUV(clip);
        output.jet = instance;
        return output;
    }

    float EyeDepth(float2 uv)
    {
        return LinearEyeDepth(SampleSceneDepth(uv), _ZBufferParams);
    }

    float OutsideHull(int hull, float3 p, float4 box, float side)
    {
        float along = (p.z - box.x) * box.y;
        if (along < 0.0 || along > 1.0 || p.y >= box.z) return 1.0;
        float f = along * 15.0;
        int j = min(14, (int)f);
        int i = hull * 16 + j;
        float width = lerp(_PowderHullWidths[i], _PowderHullWidths[i + 1], f - j);
        float offset = p.x - box.w;
        float wall = (side != 0.0 ? offset * side : abs(offset)) - width;
        float clearEnds = 1.0 - smoothstep(0.0, 0.028, min(along, 1.0 - along));
        // Fade into the shell from outside, keeping wisps that drift over the deck or beyond its ends.
        return max(clearEnds, max(smoothstep(-0.18, 0.88, wall), smoothstep(-0.62, 0.0, p.y - box.z)));
    }

    float DensityAt(float3 q, uint region)
    {
        float3 uv = q + 0.5;
        // Keep filtering inside one slice stack of the atlas. Outside the cache its density is zero.
        if (any(uv < 0.0) || any(uv > 1.0)) return 0.0;
        uv.z = (region + clamp(uv.z, _PowderAtlasScale.y, 1.0 - _PowderAtlasScale.y)) * _PowderAtlasScale.x;
        return SAMPLE_TEXTURE3D_LOD(_PowderDensity, sampler_PowderDensity, uv, 0).r;
    }

    float4 March(RayVertex input) : SV_Target
    {
        uint region = input.jet;
        float4 centre = _PowderCentre[region], axis = _PowderAxis[region];
        float closeReach = _PowderExtra[region].z;
        float3 along = axis.xyz, right = float3(along.z, 0.0, -along.x);
        float3 extent = float3(_PowderExtra[region].y, axis.w, centre.w);
        float3 dir = normalize(ComputeWorldSpacePosition(input.uv, 0.5, UNITY_MATRIX_I_VP) - _WorldSpaceCameraPos);
        float3 offset = _WorldSpaceCameraPos - centre.xyz;
        float3 origin = float3(dot(offset, right), offset.y, dot(offset, along)) / extent;
        float3 ray = float3(dot(dir, right), dir.y, dot(dir, along)) / extent;
        float3 invRay = lerp(-1.0, 1.0, step(0.0, ray)) / max(abs(ray), 1e-6);
        float3 a = (-0.5 - origin) * invRay, b = (0.5 - origin) * invRay;
        float3 entry = min(a, b), leave = max(a, b);
        float start = max(0.0, max(entry.x, max(entry.y, entry.z)));
        float end = min(leave.x, min(leave.y, leave.z));
        if (end <= start) return 0.0;
        end = min(end, EyeDepth(input.uv) / max(dot(dir, -UNITY_MATRIX_V[2].xyz), 0.01));
        if (dir.y < -1e-4 && _WorldSpaceCameraPos.y > 0.0)
            end = min(end, _WorldSpaceCameraPos.y / -dir.y);
        if (closeReach > 0.0) end = min(end, closeReach);
        if (end <= start) return 0.0;

        // Budget samples by the distance through the cache, regardless of the age of the smoke.
        float voxels = length(ray * float3(40.0, 24.0, 32.0)) * (end - start);
        int steps = (int)clamp(ceil(voxels * 0.53), 7.0, 20.0);
        float ds = (end - start) / steps;
        float3 stepQ = ray * ds;
        float dither = frac(52.9829189 * frac(dot(floor(input.position.xy), float2(0.06711056, 0.00583715))));
        float sampleStart = start + ds * lerp(0.23, 0.77, dither);
        float3 q = origin + ray * sampleStart;

        int hull = (int)_PowderExtra[region].x;
        float hullSide = _PowderGlow[region].w;
        float4 hullBox = 0.0;
        float3 hullPoint = 0.0, hullStep = 0.0;
        if (hull >= 0)
        {
            hullBox = _PowderHullBox[hull];
            hullStep = mul((float3x3)_PowderHullMatrix[hull], dir);
            hullPoint = mul(_PowderHullMatrix[hull], float4(_WorldSpaceCameraPos, 1.0)).xyz + hullStep * sampleStart;
            hullStep *= ds;
        }

        float optical = 0.0, weight = 0.0;
        float3 moment = 0.0;
        float distance = sampleStart;
        [loop] for (int i = 0; i < steps; i++)
        {
            float local = DensityAt(q, region);
            if (local > 0.0001 && hull >= 0) local *= OutsideHull(hull, hullPoint, hullBox, hullSide);
            if (closeReach > 0.0) local *= 0.72 * (1.0 - smoothstep(closeReach * 0.20, closeReach, distance));
            float stepOptical = local * ds;
            float shadeWeight = stepOptical / (1.0 + optical * 0.76);
            optical += stepOptical;
            weight += shadeWeight;
            moment += shadeWeight * q;
            if (optical >= 10.0) break;
            q += stepQ;
            hullPoint += hullStep;
            distance += ds;
        }
        if (optical < 0.001) return 0.0;

        // The same density both hides what is behind the smoke and puts its interior in shadow.
        Light sun = GetMainLight();
        float3 mean = moment / max(weight, 0.001);
        sun.color *= LandShade(centre.xyz + right * (mean.x * extent.x) + float3(0, mean.y * extent.y, 0) + along * (mean.z * extent.z));   // in a hill's shade
        float here = DensityAt(mean, region);
        float3 toSun = float3(dot(sun.direction, right), sun.direction.y, dot(sun.direction, along)) / extent;
        float shadowDistance = clamp(0.15 * min(extent.x, min(extent.y, extent.z)), 0.38, 2.1);
        float ahead = DensityAt(mean + toSun * shadowDistance, region);
        float direct = exp(-min(6.0, (here * 0.32 + ahead * 0.88) * shadowDistance));
        float boundaryLight = (here - ahead) / (0.24 + here + ahead);
        float lit = clamp(lerp(0.15, 0.77, direct) + boundaryLight * 0.43, 0.14, 0.89);
        float forward = pow(saturate(dot(dir, sun.direction)), 4.0);
        float3 sky = max(SampleSH(float3(0, 1, 0)), 0.0) * lerp(0.61, 0.93, saturate(mean.y + 0.5));
        float3 luminance = float3(0.2126, 0.7152, 0.0722);
        float3 sunColor = lerp(dot(sun.color, luminance), sun.color, 0.28);
        float3 skyColor = lerp(dot(sky, luminance), sky, 0.52);
        float3 color = float3(0.935, 0.95, 0.975) * (0.03 + skyColor * 0.61 + sunColor * (lit + forward * 0.10));
        color += _PowderGlow[region].rgb;
        optical = min(12.0, optical) * smoothstep(0.001, 0.016, optical);
        return float4(color * optical, optical);
    }

    struct ScreenVertex { float4 position : SV_POSITION; float2 uv : TEXCOORD0; };

    ScreenVertex CompositeVert(uint id : SV_VertexID)
    {
        float2 clip = RectClip(id, _PowderBounds);
        ScreenVertex output;
        output.position = float4(clip, UNITY_NEAR_CLIP_VALUE, 1.0);
        output.uv = RectUV(clip);
        return output;
    }

    float4 Composite(ScreenVertex input) : SV_Target
    {
        float2 px = input.uv * _PowderSize.xy - 0.5;
        float2 basePx = floor(px);
        float2 f = frac(px);
        const float2 corners[4] = { float2(0, 0), float2(1, 0), float2(0, 1), float2(1, 1) };
        float4 weights = float4((1.0 - f.x) * (1.0 - f.y), f.x * (1.0 - f.y), (1.0 - f.x) * f.y, f.x * f.y);
        float4 taps[4];
        [unroll] for (int i = 0; i < 4; i++)
        {
            int2 at = clamp(int2(basePx + corners[i]), 0, int2(_PowderSize.xy) - 1);
            taps[i] = LOAD_TEXTURE2D(_PowderTex, at);
        }
        if (max(max(taps[0].a, taps[1].a), max(taps[2].a, taps[3].a)) < 0.001) return 0.0;

        // Refuse to blend smoke from open sky across a nearby hull edge.
        float eye = EyeDepth(input.uv);
        float4 density = 0.0;
        float sum = 0.0;
        [unroll] for (int j = 0; j < 4; j++)
        {
            float2 uv = saturate((basePx + corners[j] + 0.5) * _PowderSize.zw);
            float tapEye = EyeDepth(uv);
            float delta = abs(tapEye - eye);
            float tolerance = max(0.25, eye * 0.028);
            float w = weights[j] * (1.0 - smoothstep(tolerance, tolerance * 2.4, delta));
            density += w * taps[j];
            sum += w;
        }
        density /= max(sum, 0.16);
        float opacity = 1.0 - exp(-density.a);
        return float4(density.rgb * (opacity / max(density.a, 0.001)), opacity);
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        Cull Off ZWrite Off ZTest Always

        Pass
        {
            Name "Optical depth"
            Blend One One
            HLSLPROGRAM
            #pragma vertex VolumeVert
            #pragma fragment March
            ENDHLSL
        }

        Pass
        {
            Name "Composite"
            Blend One OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma vertex CompositeVert
            #pragma fragment Composite
            ENDHLSL
        }
    }
}
