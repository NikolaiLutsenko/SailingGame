// The skybox: the sky baked by Weather/WeatherSky into a cubemap (Hidden/SailingGame/SkyBake) plus the sun's disc,
// drawn here only — the cubemap also lights the scene (ambient, reflections) and a disc in it would be a second sun.
// Everything comes from globals, so the material asset never changes at runtime.
Shader "SailingGame/Sky"
{
    SubShader
    {
        Tags { "Queue" = "Background" "RenderType" = "Background" "PreviewType" = "Skybox" }
        Cull Off ZWrite Off
        Pass
        {
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURECUBE(_WeatherSkyCube);
            SAMPLER(sampler_WeatherSkyCube);
            float4 _WeatherSunDir;      // xyz: toward the sun
            float4 _WeatherSunDisc;     // rgb: the disc's radiance; w: its angular radius as a sine

            struct A { float4 vertex : POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct V { float4 pos : SV_POSITION; float3 dir : TEXCOORD0; UNITY_VERTEX_OUTPUT_STEREO };

            V Vert(A v)
            {
                V o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = TransformObjectToHClip(v.vertex.xyz);
                o.dir = v.vertex.xyz;
                return o;
            }

            half4 Frag(V i) : SV_Target
            {
                float3 d = normalize(i.dir);
                float3 c = SAMPLE_TEXTURECUBE_LOD(_WeatherSkyCube, sampler_WeatherSkyCube, d, 0).rgb;
                // The disc: soft edge, darker limb
                float3 sun = _WeatherSunDir.xyz;
                float r = max(_WeatherSunDisc.w, 1e-5);
                float s = length(cross(d, sun)) / r;   // 0 at the centre, 1 at the edge
                if (dot(d, sun) > 0.0 && s < 1.0)
                {
                    float limb = 1.0 - 0.6 * (1.0 - sqrt(saturate(1.0 - s * s)));
                    c += _WeatherSunDisc.rgb * limb * (1.0 - smoothstep(0.92, 1.0, s));   // a crisp edge
                }
                return half4(c, 1.0);
            }
            ENDHLSL
        }
    }
}
