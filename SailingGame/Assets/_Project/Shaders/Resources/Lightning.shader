// The lightning's bolts (Weather/Lightning, drawn by Weather/LightningPass): a ribbon turned to the camera, a white HDR
// core (the bloom makes most of its glow) in a faint halo, violet under a low sun. MECHANICS.md M17.11.
Shader "Hidden/SailingGame/Lightning"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }

        Pass
        {
            Name "Bolt"
            ZWrite Off
            ZTest LEqual
            Cull Off
            // The brightest, not the sum: the ribbon folds over itself at its sharp bends
            BlendOp Max
            Blend One One
            ColorMask RGB

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            float4 _BoltLook;   // x: brightness now; y: × the branches'; z: the core's width, m
            float4 _FlashNear;  // rgb: the colour of the light by it (LightningLight.hlsl)
            float _BoltFar;     // no farther than this from the camera, m (inside the far plane)

            static const float Halo = 6.0;   // the ribbon's half width, in the core's

            struct Attributes
            {
                float3 positionWS : POSITION;
                float3 along      : NORMAL;
                float4 data       : TEXCOORD0;   // x: side −1/1; y: brightness; z: width; w: 1 — a branch
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 at         : TEXCOORD0;   // x: across −1..1; y: brightness
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                float3 eye = _WorldSpaceCameraPos;
                float3 to = v.positionWS - eye;
                float dist = max(length(to), 1.0);
                float pull = min(1.0, _BoltFar / dist);   // pulled in along the view: the same place on the screen
                float4 a = TransformWorldToHClip(eye + to * pull);
                float4 b = TransformWorldToHClip(eye + (to + v.along * 10.0) * pull);
                float2 size = _ScaledScreenParams.xy;
                float2 dir = (b.xy / max(b.w, 1e-3) - a.xy / max(a.w, 1e-3)) * size;
                dir = dot(dir, dir) > 1e-12 ? normalize(dir) : float2(0.0, 1.0);

                // The core's half width, pixels; a thinner one than ~a pixel is drawn that wide, but fainter
                float px = _BoltLook.z * v.data.z * 0.5 / dist * abs(UNITY_MATRIX_P._m11) * size.y * 0.5;
                float drawn = max(px, 0.9 * sqrt(max(v.data.z, 0.01)));
                float dim = clamp(px / drawn, 0.3, 1.0);
                a.xy += float2(-dir.y, dir.x) * (v.data.x * drawn * Halo * 2.0 * a.w) / size;

                o.positionCS = a;
                o.at = float2(v.data.x, v.data.y * dim * (v.data.w > 0.5 ? _BoltLook.y : 1.0));
                return o;
            }

            float4 frag(Varyings i) : SV_Target
            {
                float r = i.at.x * Halo;
                float core = exp(-r * r * 0.7);
                float edge = saturate(1.0 - i.at.x * i.at.x);
                float halo = 0.03 * edge * edge;
                float3 c = core * lerp(float3(1.0, 1.0, 1.0), _FlashNear.rgb, 0.1) + halo * _FlashNear.rgb;
                return float4(c * (_BoltLook.x * i.at.y), 1.0);
            }
            ENDHLSL
        }
    }
}
