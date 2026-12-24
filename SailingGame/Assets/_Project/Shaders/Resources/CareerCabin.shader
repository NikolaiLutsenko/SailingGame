// The light in the captain's cabin over the career's paper map (UI/CareerCabin, MECHANICS.md M22.13): one layer laid over
// the whole map, counted at half the screen's size and smoothly enlarged. It can only darken and tint: where the light falls it is clear.
// Units: the table's heights, x right, y down, 0 — the table's middle.
Shader "Hidden/SailingGame/CareerCabin"
{
    SubShader
    {
        Pass
        {
            ZTest Always ZWrite Off Cull Off Blend Off

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment Frag
            #include "UnityCG.cginc"

            // Everything lies on the table: 0 = its middle, 1 = its height. The view only comes nearer.
            float _Aspect;
            float4 _View;       // xy: the table's middle on the screen, z: its height there, w: how much sharper the light's edges are kept near by
            float4 _Shade;      // rgb: the dark's colour (linear), w: how dark where no light falls
            float4 _Lamp;       // xy: where its light falls, z: how bright, w: its pool's radius
            float4 _Window;     // xy: where the light comes in, zw: its course over the table
            float4 _Sun;        // x: how bright, y: the patch's length, z: blur, w: how much of the frames is seen
            float4 _Sky;        // x: the sky's even light from the window, y: rain on the glass, z: its course, w: lightning
            sampler2D _Heights; // what stands on the table, 1 = _Table.w
            float4 _Table;      // xy: its middle, z: its height (0: not seen, no shadows), w: the highest thing, in its heights
            float4 _Candles;    // where the two on the table stand, xy and zw
            float4 _Flame;      // x: how they burn, yz: how the flames lean
            float4 _SunFrom;    // xy: towards the window, z: how steeply the light falls
            static const float2 Wall = float2(0.94, -0.34);   // the window's wall
            static const float Wide = 0.95, Near = 0.22, Columns = 4.0, Rows = 3.0;

            float Hash(float2 n) { return frac(sin(dot(n, float2(127.1, 311.7))) * 43758.5453); }

            // The light through the window's panes, 0..1
            float Panes(float2 p)
            {
                float2 o = p - _Window.xy, d = _Window.zw;
                float det = Wall.x * d.y - Wall.y * d.x;
                float2 q = float2(o.x * d.y - o.y * d.x, Wall.x * o.y - Wall.y * o.x) / det;   // along the wall, along the light
                float2 at = float2(q.x / Wide + 0.5, (q.y - Near) / _Sun.y);
                float blur = (_Sun.z + 0.022 * max(0.0, q.y)) * _View.w;   // the farther from the window, the softer
                float2 soft = blur / float2(Wide, _Sun.y);
                float2 edge = smoothstep(-soft, soft, at) * smoothstep(-soft, soft, 1.0 - at);

                float2 cell = at * float2(Columns, Rows), in01 = abs(frac(cell) - 0.5), s = max(soft * float2(Columns, Rows), 0.02);
                float2 bar = 1.0 - smoothstep(0.455 - s, 0.455 + s, in01);
                float glass = 0.90 + 0.10 * Hash(floor(cell));   // no two old panes alike
                // water running down the glass: wavering shadows
                float col = at.x * 34.0 + 0.35 * sin(at.y * 21.0 + at.x * 9.0), run = at.y * 2.2 - _Sky.z * (0.5 + Hash(float2(floor(col), 3.0)));
                float drop = smoothstep(0.5, 0.1, abs(frac(col) - 0.5)) * smoothstep(0.35, 1.0, frac(run + Hash(float2(floor(col), 7.0))));
                float frames = lerp(0.80, bar.x * bar.y * glass, _Sun.w) * (1.0 - 0.38 * _Sky.y * drop);
                return edge.x * edge.y * frames;
            }

            // blur: over how wide a spot
            float Height(float2 p, float blur)
            {
                float2 t = (p - _Table.xy) / _Table.z;
                return tex2Dlod(_Heights, float4(t.x / 2.4 + 0.5, 0.5 - t.y, 0, log2(max(1.0, 640.0 * blur)))).r * _Table.z * _Table.w;
            }

            // The shadow of the things on the table, 0..1: from the point towards the light, rise — how much the ray climbs in a unit
            float Shadow(float2 p, float2 to, float rise)
            {
                // the map's edges are smooth: beside a thing the table seems to stand half as high, so a step away from it is asked too
                float from = min(Height(p, 0.0), Height(p - to * 0.0028, 0.0)), far = (_Table.z * _Table.w - from) / rise, hit = 0.0;
                [unroll] for (int k = 1; k <= 14; k++)
                {
                    float s = far * k * k / 196.0;   // closer steps near the point
                    float up = Height(p + to * s, 0.0025 + 0.30 * s) - from;   // the farther the thing, the softer its shadow
                    hit = max(hit, saturate((up - rise * s - 0.0008) / (0.003 + 0.55 * max(up, 0.0))));
                }
                return hit;
            }

            float4 Frag(v2f_img i) : SV_Target
            {
                float2 p = (float2((i.uv.x - 0.5) * _Aspect, 0.5 - i.uv.y) - _View.xy) / _View.z;
                float panes = _Sun.x + _Sky.w > 0.002 ? Panes(p) : 0.0;
                float2 fromWindow = p - _Window.xy;
                float fromLamp = length(p - _Lamp.xy) / _Lamp.w;
                float sky = 1.0 / (1.0 + dot(fromWindow, fromWindow) * 0.9);
                // the shade over the lamp throws a round pool with a clear edge; past it a weak light dies away to full darkness
                const float rim = 0.075;
                float spill = saturate((1.85 - fromLamp) / 0.85);
                float lamp = _Lamp.z * (smoothstep(1.0 + rim, 1.0 - rim, fromLamp) * (1.0 - 0.22 * fromLamp * fromLamp)
                                        + 0.20 * spill * spill);
                float sun = panes * _Sun.x;
                if (_Table.z > 0.0)
                {
                    if (_Lamp.z > 0.01)
                    {
                        float2 to = _Lamp.xy - p;
                        float off = max(length(to), 0.02);
                        lamp *= 1.0 - 0.85 * Shadow(p, to / off, 0.95 / off);
                    }
                    if (_Sun.x + _Sky.x > 0.01)
                    {
                        float shade = Shadow(p, _SunFrom.xy, _SunFrom.z);
                        sun *= 1.0 - 0.9 * shade;
                        sky *= 1.0 - 0.55 * shade;
                    }
                }
                // the candles on the table: a small light of their own, a halo and the flame
                float3 halo = 0.0;
                if (_Flame.x > 0.0)
                    [unroll] for (int n = 0; n < 2; n++)
                    {
                        float2 q = (p - (n == 0 ? _Candles.xy : _Candles.zw));
                        float d2 = dot(q, q), near2 = 1.0 + d2 / 0.0225;
                        lamp += 0.95 * _Flame.x / (near2 * near2);
                        float2 f = (q - _Flame.yz) / float2(0.0060, 0.0085);
                        halo += _Flame.x * (float3(1.0, 0.50, 0.16) * 0.34 * exp(-sqrt(d2) / 0.030) + float3(1.0, 0.86, 0.52) * exp(-dot(f, f)));
                    }
                float glow = saturate(max(halo.r, max(halo.g, halo.b)));
                float bolt = _Sky.w * (0.35 * sky + 0.85 * panes);

                float dark = _Shade.w * (1.0 - saturate(sun + _Sky.x * sky + lamp + bolt));
                // no tint here: at half the resolution its colour would bleed into the shadows' edges as bright lines (CareerCabin.Tint)
                float a = 1.0 - (1.0 - dark) * (1.0 - glow);
                float3 c = (_Shade.rgb * dark * (1.0 - glow) + min(halo, 1.0)) / max(a, 1e-4);
                a += (Hash(i.uv * 917.0) - 0.5) / 255.0;   // no bands in the soft light
                return float4(c, saturate(a));
            }
            ENDHLSL
        }

        // Twice as large, smooth (a cubic B-spline in 4 reads): stretched plainly, the shadows' edges are seen as squares
        Pass
        {
            ZTest Always ZWrite Off Cull Off Blend Off

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment Frag
            #include "UnityCG.cginc"

            sampler2D _Half;
            float4 _HalfSize;   // px, 1 / px

            float4 Frag(v2f_img i) : SV_Target
            {
                float2 at = i.uv * _HalfSize.xy - 0.5, f = frac(at), g = 1.0 - f;
                at -= f;
                float2 w0 = g * g * g / 6.0, w1 = 2.0 / 3.0 - 0.5 * f * f * (2.0 - f), w3 = f * f * f / 6.0, w2 = 1.0 - w0 - w1 - w3;
                float2 lo = w0 + w1, hi = w2 + w3;
                float2 a = (at - 0.5 + w1 / lo) * _HalfSize.zw, b = (at + 1.5 + w3 / hi) * _HalfSize.zw;
                return (tex2D(_Half, a) * lo.x + tex2D(_Half, float2(b.x, a.y)) * hi.x) * lo.y
                     + (tex2D(_Half, float2(a.x, b.y)) * lo.x + tex2D(_Half, b) * hi.x) * hi.y;
            }
            ENDHLSL
        }
    }
}
