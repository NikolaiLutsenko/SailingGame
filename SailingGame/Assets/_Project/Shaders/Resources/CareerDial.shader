// The weather dial of the career's paper map (UI/CareerDial, MECHANICS.md M22.12): the user's ink drawings mixed as
// watercolour into one picture — sky, clouds, rain, lightning, the ship, the sea, fog, the sun and the moon on the ring.
// All sums are on the paper's own colours (sRGB numbers), as in the sketches; only the result goes to linear.
// Units: those of the drawings' canvas, 820 across, x right, y down, 0 — the dial's middle.
Shader "Hidden/SailingGame/CareerDial"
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

            #define CLOUDS 11
            static const float R = 326.0, H = 41.0;   // the ring's radius; the horizon under the middle
            static const float3 Paper = float3(0.933, 0.859, 0.698), Brown = float3(0.24, 0.15, 0.09);

            sampler2D _Canvas;    // r: the wash's grain, g: its slow stains, b: stars, a: the ring and the compass's points
            sampler2D _Waves;     // r: ink, g: water; four seas, the calmest on top
            sampler2D _Clouds, _Fog, _SunDisc, _Moons, _Bolt;   // r: ink (the bolt: itself), g: what hides things behind (the bolt: its glow)
            sampler2D _Ships;     // premultiplied, in their own colours; three sails, one over another
            float _Px;            // units in a pixel
            float4 _Sky0, _Sky1;  // rgb; w of the first: how dense, of the second: how even
            float4 _CloudInk;     // rgb; w: density of the clouds' paint
            float4 _CloudRect[CLOUDS];    // xy: the middle, zw: half its size, z < 0: mirrored
            float4 _CloudWash[CLOUDS];    // rgb; w: how much of it there is
            float4 _CloudKind[CLOUDS];    // x: 0 cumulus, 1 light
            float4 _Rain;         // x: how much, y: wide, z: from how high, w: its course
            float4 _RainInk;      // rgb, w: how strong
            float4 _Bolts;        // x: the flash, 0..1, y: mirrored (-1), z: to the side
            float4 _Sea;          // rgb; w: density
            float4 _SeaShine;   // rgb: the moonlight on the crests, w: how much of it
            float4 _SeaLook;      // x: the ink's strength, y: foam, z: how high it rolls, w: its course
            float4 _SeaOf;        // how much of each of the four seas
            float4 _Ship;         // x: its middle, y: up or down, zw: the sine and the cosine of its heel
            float4 _Sails;        // xyz: how much of each of the three ships
            float4 _ShipTint, _ShipLift;
            float4 _FogRect[6];   // as the clouds'; the first two behind the ship
            float4 _FogOf[6];     // x: which bank, y: how much
            float4 _FogTint;
            float4 _Sun, _Moon;   // xy: the middle, z: half its size; the moon's w: how far the drawing has come in place of the last one
            float4 _SunInk, _SunWash, _MoonInk, _MoonWash, _MoonWasInk, _MoonWasWash;   // the inks' w: which of the drawings
            float _Stars, _Course;

            float Lod(float texels) { return max(0.0, log2(texels * _Px)); }   // texels in a unit

            float Hash(float n) { return frac(sin(n * 127.1) * 43758.5453); }

            // One of the pictures lying one over another in a texture, first on top; at: 0..1, y down; nothing outside
            float4 Cell(sampler2D t, float2 at, float which, float count, float lod)
            {
                float4 c = tex2Dlod(t, float4(at.x, 1.0 - (saturate(at.y) + which) / count, 0, lod));
                return all(at > 0.004 && at < 0.996) ? c : float4(1, 0, 0, 0);
            }

            float2 In(float2 p, float4 rect) { return (p - rect.xy) / rect.zw * 0.5 + 0.5; }

            float3 Drawn(float3 under, float ink, float solid, float3 wash, float3 pen, float density, float grain, float much)
            {
                float3 body = Paper * (1.0 - saturate(density + grain * 0.13) * (1.0 - wash));
                return lerp(lerp(under, body, solid * much), pen, (1.0 - ink) * much);
            }

            // How far the sea's skin is off its place: long swells running to the left, larger near by
            float2 Swell(float x, float deep)
            {
                float a = _SeaLook.w, big = _SeaLook.z;
                return float2(sin(a * 0.45 + deep * 0.018) * 2.2, sin(x * 0.021 + a + deep * 0.03) + 0.5 * sin(x * 0.034 + a * 1.37 - deep * 0.02)) * big;
            }

            float2 Sea(float2 p)
            {
                float2 q = p + Swell(p.x, max(0.0, p.y - H)), s = 0;
                float2 uv = float2((q.x + 550.0) / 1100.0, clamp(q.y - H + 100.0, 2.0, 407.0) / 1640.0);
                float lod = min(Lod(1.0), 2.0);
                [unroll] for (int i = 0; i < 4; i++)
                    if (_SeaOf[i] > 0.0) s += tex2Dlod(_Waves, float4(uv.x, 1.0 - uv.y - i * 0.25, 0, lod)).rg * _SeaOf[i];
                return s;
            }

            float3 Fogged(float3 c, float2 p, int from, int to, float grain)
            {
                [loop] for (int i = from; i < to; i++)
                {
                    if (_FogOf[i].y <= 0.0) continue;
                    float4 f = Cell(_Fog, In(p, _FogRect[i]), _FogOf[i].x, 2.0, Lod(1.9));
                    c = lerp(c, Paper * _FogTint.rgb * lerp(float3(0.32, 0.36, 0.44), 1.0, f.r), max(f.g, 1.0 - f.r) * _FogOf[i].y);
                }
                return c;
            }

            float3 Disc(sampler2D t, float count, float texels, float3 c, inout float a, float2 p, float3 at, float4 ink, float3 wash, float grain)
            {
                float4 d = Cell(t, (p - at.xy) / at.z * 0.5 + 0.5, ink.w, count, Lod(texels * 0.5 / at.z));
                a = max(a, max(d.g, 1.0 - d.r));
                return Drawn(c, d.r, d.g, wash, ink.rgb, 0.92, grain, 1.0);
            }

            float4 Frag(v2f_img i) : SV_Target
            {
                float2 p = float2(i.uv.x - 0.5, 0.5 - i.uv.y) * 820.0;
                float4 canvas = tex2Dlod(_Canvas, float4(i.uv, 0, Lod(1.25)));
                float grain = (canvas.r - 0.5) / 0.15, stain = (canvas.g - 0.5) / 0.15, r = length(p);
                float inside = saturate((R - r) / _Px + 0.5);
                float3 paper = Paper * (1.0 + stain * 0.012), c = Brown;
                float a = canvas.a;

                if (inside > 0.0)
                {
                    // the sky
                    float3 sky = lerp(_Sky0.rgb, _Sky1.rgb, saturate((p.y + 327.0) / (H + 327.0)));
                    float d = _Sky0.w * (1.0 + (grain * 0.17 + stain * 0.14) * _Sky1.w);
                    d *= 1.0 - canvas.b * _Stars * (0.75 + 0.25 * sin(_Course * 1.7 + p.x * 0.31 + p.y * 0.17));
                    float3 s = paper * (1.0 - saturate(d) * (1.0 - sky));

                    float lod = Lod(3.0);
                    [loop] for (int k = 0; k < CLOUDS; k++)
                    {
                        if (_CloudWash[k].w <= 0.0) continue;
                        float4 t = Cell(_Clouds, In(p, _CloudRect[k]), _CloudKind[k].x, 2.0, lod);
                        s = Drawn(s, pow(t.r, 0.85), t.g, _CloudWash[k].rgb, _CloudInk.rgb, _CloudInk.w, grain, _CloudWash[k].w);
                    }

                    // the lightning: bare paper, a glow about it; the bolt's picture is 234 × 385
                    if (_Bolts.x > 0.0)
                    {
                        float2 at = float2((p.x - _Bolts.z) * _Bolts.y, p.y - H + 108.0) / float2(234.0, 385.0) + 0.5;
                        float4 b = all(at > 0.0 && at < 1.0) ? tex2Dlod(_Bolt, float4(at.x, 1.0 - at.y, 0, Lod(2.0))) : 0;
                        s = lerp(s, float3(0.80, 0.80, 0.86), saturate(b.g * (1.0 + grain * 0.22)) * 0.72 * _Bolts.x);
                        s = lerp(s, float3(1.0, 0.97, 0.86), b.r * _Bolts.x);
                    }

                    // the rain: strokes of the pen in slanted columns, each at its own pace
                    if (_Rain.x > 0.0)
                    {
                        float wet = 0.0;
                        [unroll] for (int l = 0; l < 2; l++)
                        {
                            float wide = l == 0 ? 7.0 : 11.0, across = (p.x + p.y * 0.35) / wide + l * 37.0, col = floor(across);
                            float h = Hash(col + 3.0), run = (p.y - _Rain.w * (0.8 + 0.5 * h)) / (74.0 + 40.0 * h) + h * 19.0;
                            float drop = Hash(col * 7.3 + floor(run)), len = 0.30 + 0.35 * drop, v = frac(run);
                            // soft along its edges and drawn out to points at both ends
                            float body = smoothstep(0.0, len * 0.45, v) * smoothstep(len, len * 0.6, v), soft = max(_Px, 0.9);
                            float pen = smoothstep(soft, -soft, abs(frac(across) - 0.5) * wide - _Rain.y * 0.5 * (0.35 + 0.65 * body)) * body;
                            wet = max(wet, pen * step(Hash(col * 3.1 + floor(run) * 1.7 + 5.0), _Rain.x) * (0.55 + 0.45 * drop));
                        }
                        s = lerp(s, _RainInk.rgb, wet * _RainInk.w * smoothstep(H - _Rain.z, H - _Rain.z * 0.72, p.y));
                    }

                    s = Fogged(s, p, 0, 2, grain);

                    // the sea
                    float2 w = Sea(p);
                    float3 water = paper * (1.0 - saturate(_Sea.w * (1.0 + grain * 0.17)) * (1.0 - _Sea.rgb));
                    s = lerp(s, water * lerp(float3(0.14, 0.17, 0.24), 1.0, 1.0 - (1.0 - w.r) * _SeaLook.x), w.g);
                    // by night the ink is as dark as the water: a thin light over each stroke and along the crests against the sky
                    if (_SeaShine.w > 0.0)
                    {
                        float2 below = Sea(p + float2(0.0, 3.0)), above = Sea(p - float2(0.0, 3.0));
                        float rim = saturate((w.r - below.r) * _SeaLook.x * 1.7) * below.g + 0.7 * saturate(w.g - above.g);
                        s = lerp(s, _SeaShine.rgb, saturate(rim) * w.g * _SeaShine.w);
                    }
                    s = lerp(s, paper, smoothstep(0.86, 0.97, w.r) * w.g * _SeaLook.y * smoothstep(H + 95.0, H + 60.0, p.y));

                    // the ship, 282 long: she turns about her waterline's middle
                    float2 o = p - float2(_Ship.x, H + 30.0 + _Ship.y);
                    o = float2(o.x * _Ship.w + o.y * _Ship.z, o.y * _Ship.w - o.x * _Ship.z);
                    float2 at = float2(o.x / 282.0 + 0.5, o.y / 229.0 + 0.91);
                    float4 ship = 0;
                    [unroll] for (int n = 0; n < 3; n++)
                        if (_Sails[n] > 0.0 && all(at > 0.004 && at < 0.996)) ship += tex2Dlod(_Ships, float4(at.x, 1.0 - (at.y + n) / 3.0, 0, Lod(2.72))) * _Sails[n];
                    float line0 = H + 30.0 + _Ship.y * 0.5 + 4.0 * sin(p.x / 13.0 + _SeaLook.w * 0.8);
                    ship *= smoothstep(1.5, -1.5, p.y - line0);
                    s = s * (1.0 - ship.a) + ship.rgb * _ShipTint.rgb + _ShipLift.rgb * ship.a;

                    s = Fogged(s, p, 2, 6, grain);
                    c = lerp(c, lerp(s, Brown, a), inside);
                    a = max(a, inside);
                }

                float was = a;
                float3 sky0 = c;
                c = Disc(_Moons, 6.0, 320.0, sky0, a, p, _Moon.xyz, _MoonInk, _MoonWash.rgb, grain);
                if (_Moon.w < 1.0)
                {
                    float3 last = Disc(_Moons, 6.0, 320.0, sky0, was, p, _Moon.xyz, _MoonWasInk, _MoonWasWash.rgb, grain);
                    c = lerp(last, c, _Moon.w);
                    a = lerp(was, a, _Moon.w);
                }
                c = Disc(_SunDisc, 1.0, 512.0, c, a, p, _Sun.xyz, _SunInk, _SunWash.rgb, grain);
                return float4(GammaToLinearSpace(saturate(c)), saturate(a));
            }
            ENDHLSL
        }
    }
}
