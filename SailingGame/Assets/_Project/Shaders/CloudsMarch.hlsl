// The clouds' march (issue #58: out of WeatherClouds.shader's March pass, shared with its Panorama pass): the light
// toward the sun and one ray through the layer. Included inside a pass after HEAT(x) is defined.
float3 HeatRamp(float x)   // blue, cyan, green, yellow, red
{
    x = saturate(x);
    return saturate(float3(1.5 - abs(4.0 * x - 3.0), 1.5 - abs(4.0 * x - 2.0), 1.5 - abs(4.0 * x - 1.0)));
}

// Henyey-Greenstein, × 4π (isotropic = 1)
float HG(float cosT, float g)
{
    float g2 = g * g;
    return (1.0 - g2) / pow(max(1.0 + g2 - 2.0 * g * cosT, 1e-4), 1.5);
}

float Phase(float cosT, float k)
{
    return lerp(HG(cosT, _CloudLight.x * k), HG(cosT, _CloudLight.y * k), _CloudLight.z);
}

float SunFull(float3 p, float h, float3 L, float k, float distance, float detailDistance)
{
    float c;
    float3 q = p + L * k;
    return CloudDensity(q, h + L.y * k, CloudMapAtDistance(q.xz, distance), detailDistance, c);
}

float SunMap(float3 p, float h, float3 L, float k, float distance)
{
    return CloudShape(CloudMapAtDistance(p.xz + L.xz * k, distance), h + L.y * k);
}

// The far light samples see a neighbouring cloud softly (sharpness 1.5, not the edge's 4) and in four steps,
// not two: a cloud crossing a sample switched the light in a step (2026-12-09; moving the samples every
// frame made grain per pixel, a whole cloud's light shake per frame)
float SunTail(float3 p, float h, float3 L, float distance)
{
    float od = 0.0;
    // ... and on to 2.6 km: a low sun crosses a whole cloud sideways, 1 km of it let the light through
    // the backs of big clouds (2026-12-09, the user: clouds against a low sun glowed, not dark)
    const float k[6] = { 330.0, 520.0, 760.0, 1050.0, 1500.0, 2150.0 };
    const float w[6] = { 200.0, 220.0, 260.0, 320.0, 450.0, 650.0 };
    [unroll] for (int i = 0; i < 6; i++)
        od += CloudShapeK(CloudMapAtDistance(p.xz + L.xz * k[i], distance), h + L.y * k[i], 1.5) * w[i];
    return od;
}

// Optical depth toward the sun from a point, by the distance (E1 step 2–3, 2026-12-09):
//   near — three short steps with every detail (20 / 60 / 130 m): neighbouring towers and billows shade
//     one another, the crevices between them go dark; then the map;
//   middle — one full step, one of the towers only, then the map (as E0);
//   far — the map alone (a pixel there is wider than a tower).
// Between them the two are blended, so no seam shows.
// Against the sun (within ~41° of it) a cloud is a dark silhouette with glowing edges: its balls' own shade
// hardly shows there — near, one detailed step (130 m) instead of three (2026-12-09: dawn against the sun
// through 40% cover, the dearest view, ~0.5 ms less; the user saw no difference)
float SunDepthLite(float3 p, float h, float3 L, float distance)
{
    float wNear = 1.0 - smoothstep(_CloudLod.x * 0.65, _CloudLod.x, distance);
    float n1 = 0.0, rest = 0.0;
    [branch] if (wNear > 0.0)
        n1 = SunFull(p, h, L, 130.0, distance, distance) * 180.0 * _CloudDetailLight.x + SunMap(p, h, L, 240.0, distance) * 140.0;
    [branch] if (wNear < 1.0)
        rest = SunMap(p, h, L, 40.0, distance) * 80.0 + SunMap(p, h, L, 160.0, distance) * 160.0;
    return (wNear * n1 + (1.0 - wNear) * rest + SunTail(p, h, L, distance)) * _CloudLayer.z;
}

float SunDepth(float3 p, float h, float3 L, float distance)
{
    float wNear = 1.0 - smoothstep(_CloudLod.x * 0.65, _CloudLod.x, distance);
    float wFar = smoothstep(_CloudLod.y, _CloudLod.y * 1.3, distance);
    float d = distance;
    float tail = SunTail(p, h, L, d);
    float od = 0.0;
    [branch] if (wNear > 0.0)
    {
        // The detailed steps count a little heavier: the balls' own shade (2026-12-09: × 3 made the
        // clouds grey and dirty; with a softer surface a milder one shapes them instead)
        // ... or two (issue #58, 2a): the 20 and 60 m steps as one at 40 m
        float n0 = 0.0;
        [branch] if (_CloudDetailLight.z > 2.5)
            n0 = SunFull(p, h, L, 20.0, d, d) * 40.0 + SunFull(p, h, L, 60.0, d, d) * 40.0;
        else
            n0 = SunFull(p, h, L, 40.0, d, d) * 80.0;
        float n = (n0 + SunFull(p, h, L, 130.0, d, d) * 100.0) * _CloudDetailLight.x
                + SunMap(p, h, L, 240.0, d) * 140.0;
        od += wNear * n;
    }
    [branch] if (wNear < 1.0 && wFar < 1.0)
    {
        float m = SunFull(p, h, L, 40.0, d, d) * 80.0
                + SunFull(p, h, L, 160.0, d, d * 4.0) * 160.0;   // towers only
        od += (1.0 - wNear) * (1.0 - wFar) * m * _CloudDetailLight.w;   // issue #58: × its own shade (midShadow)
    }
    [branch] if (wFar > 0.0)
        od += (1.0 - wNear) * wFar * (SunMap(p, h, L, 40.0, d) * 80.0 + SunMap(p, h, L, 160.0, d) * 160.0);
    return (od + tail) * _CloudLayer.z;
}

// A tower's shade on its anvil (step 2, 2026-12-09, the user: dawns matter): the map's clouds (only a
// cumulonimbus reaches up there) along the way to the sun, out to 9 km — a low sun crosses the tower
// sideways; a high one is above it after the first sample
float TowerOverAnvil(float3 p, float h, float3 L, float distance)
{
    const float k[5] = { 600.0, 1500.0, 3000.0, 5500.0, 9000.0 };
    const float w[5] = { 700.0, 1200.0, 2000.0, 3000.0, 4000.0 };
    float od = 0.0;
    [branch] if (h + L.y * k[0] < _CloudLayer.x + _CloudStorm.x)
    {
        [unroll] for (int i = 0; i < 5; i++)
            od += CloudShapeK(CloudMapAtDistance(p.xz + L.xz * k[i], distance), h + L.y * k[i], 1.5) * w[i];
    }
    return od;
}

// One ray through the clouds from the camera, between tFrom and tTo along it (issue #58: the screen's march to the
// panorama's distance, the panorama's from it on). hp: the pixel, for its steps' offset. T: what of the light behind
// comes through (with the far fade)
// frameShift: the steps' offset moved on every frame (the screen: its history averages the grain), or 0 (the panorama:
// the grain stands still, each texel right in one march)
// wDepth: the cloud's distance weighted by what each step hides, km (0: none) — the panorama's, to find its clouds
// again from where the camera is now (2026-12-12); unused by the screen's march, so compiled out of it
float4 MarchRay(float3 V, float2 hp, float tFrom, float tTo, float frameShift, out float depth, out float Tleft, out float wDepth)
{
    depth = 0.0;
    Tleft = 1.0;
    wDepth = 0.0;
    if (V.y < -0.01) return 0.0;                // below the horizon the layer is never reached

    float3 cam = _CloudCam.xyz;
    float hc = cam.y;
    float b = (EarthR + hc) * V.y;
    float tIn = ShellExit(b, hc, _CloudLayer.x - _CloudBase.x - _CloudBase.y);   // the lowest a base hangs
    float tOut = ShellExit(b, hc, _CloudLayer.x + _CloudStorm.x);   // the tallest top (a cumulonimbus's)
    float tMax = _CloudFar.z;   // past the near map (_CloudRay.x) the far one goes on to the horizon
    tIn = max(tIn, tFrom);
    if (tIn > min(tMax, tTo)) return 0.0;
    tOut = min(tOut, min(tMax, tTo));

    // The steps' offset: a hash per pixel, moved on every frame (the history averages it)
    uint2 px = uint2(hp);
    uint hsh = px.x * 1973u + px.y * 9277u + 89173u;
    hsh = (hsh ^ (hsh >> 13)) * 1274126177u;
    hsh ^= hsh >> 16;
    float jitter = frac((hsh & 0xFFFFu) / 65536.0 + frameShift);

    float3 L = _CloudSunDir.xyz;
    float3 sunCol = _CloudSunColor.rgb;
    float cosT = dot(V, L);
    bool lightAgainst = cosT > 0.75 || _CloudLightSimple > 0.5;   // within ~41° of the sun: the lighter light
    float3 ambTop = _CloudAmbient.rgb * _CloudLight.w;
    float3 ambLow = ambTop * 0.6;   // the base: lit by the sea and the sky round it, not a dark plate

    float T = 1.0, tFirst = -1.0, tSum = 0.0;
    float3 col = 0.0;
    // The sky behind, for the haze: each step sinks into it by its own distance (2026-12-09, the user: by the
    // first hit's alone, a far anvil seen through a near cloud's thin edge kept its own darker colour — a
    // dark rim round near clouds wherever an anvil stood behind them)
    float3 sky = SAMPLE_TEXTURECUBE_LOD(_WeatherSkyCube, sampler_WeatherSkyCube, V, 2).rgb;
    float skyScale = 1.0 / max(_WeatherSkyLook * _CloudRay.z, 1e-6);   // col is scaled by this at the end
    // Steps grow with the distance (a far pixel covers more): fine near, coarse at the horizon
    // Inside a cloud the step follows the distance too, finer than before near (12 m at 2 km, was 20):
    // the billows of the near clouds show
    float big = clamp(tIn * _CloudRay.w, 40.0, 800.0), small = clamp(tIn * _CloudLod.z, 12.0, 200.0);
    float t = tIn + big * jitter;
    int fine = 0;
    // The light toward the sun (the dearest part: up to 3 detailed and 7 map samples) changes slowly along
    // the ray: measured on every n-th step in a cloud and reused between (2026-12-09: 4–5 ms on thick cloud);
    // out of a cloud it is measured afresh
    float od = 0.0;
    int lightAge = 0;
    bool lightFresh = true;   // the first light in a cloud: the reuse run starts at a random point
    // (per pixel, moved every frame): with the same alignment everywhere the reuse showed as a faint grain
    float lightShift = frac(jitter * 7.31 + 0.37);
    float layerTop = _CloudLayer.x + _CloudLayer.y, lastBig = big;
    HEAT(int nSteps = 0; int nDens = 0; int nLight = 0; int why = 3;)   // why: 0 through, 1 opaque, 2 haze, 3 out of steps
    [loop] for (int s = 0; s < 256; s++)
    {
        if (t > tOut || T < 0.03) { HEAT(why = T < 0.03 ? 1 : 0;) break; }
        // ... or once what is left to see is sunk in the haze: the clouds further on are the sky's colour
        // already (2026-12-09, with the light above ~0.3–0.5 ms less at dawn against the sun)
        if (T * exp(-t / _CloudRay.y) < 0.03) { HEAT(why = 2;) break; }
        HEAT(nSteps++;)
        // Past the near map the steps grow faster: the very far clouds are a few pixels tall
        float farK = saturate((t - _CloudRay.x) / _CloudRay.x);
        big = clamp(t * _CloudRay.w, 40.0, lerp(800.0, 2000.0, farK));
        small = clamp(t * _CloudLod.z, 12.0, 200.0) * (1.0 + 2.0 * farK);
        float3 p = cam + V * t;
        float h = hc + V.y * t + t * t / (2.0 * EarthR);
        float4 m = CloudMapAtDistance(p.xz, t);
        // cheap: could the 3D levels (and a base hanging lower than the average — a tall cloud's up to
        // ~270 m lower in its lumps) reach here?
        float low = _CloudBase.y * 0.5 + 300.0 * (1.0 - CloudTallK(m));
        float shape = CloudShape(float4(m.x + CloudReachAt(m), m.yzw), h + low);
        // ... or an anvil (its map read only up where anvils hang)
        float4 an = 0.0;
        [branch] if (_CloudAnvilInfo.x > 0.0 && h > _CloudAnvilInfo.y) an = CloudAnvilAt(p.xz);
        bool anvilNear = CloudAnvilNear(an, h);
        if (shape <= 0.0 && !anvilNear)
        {
            lightAge = 0; lightFresh = true;
            // The march's ceiling is the tallest cumulonimbus's top, for every ray: above the base layer and
            // off any cumulonimbus only one can be up there (≥ 1.2 km wide), so the clear air there goes in
            // steps of ≥ 1 km (2026-12-09: one cumulonimbus anywhere made every ray climb to 10 km in
            // 40–800 m steps)
            lastBig = (h > layerTop && m.w <= 0.0 && m.z >= 0.99 && an.x <= 0.0) ? max(big, 1000.0) : big;
            t += fine > 0 ? small : lastBig;
            fine = max(fine - 1, 0);
            continue;
        }
        if (fine == 0)
        {
            // Hit with a big step: back up and cross the cloud in small ones
            t = max(tIn, t - lastBig) + small * jitter;
            fine = 8;
            continue;
        }
        fine = 8;
        float crevice = 0.0;
        float dens = shape > 0.0 ? CloudDensity(p, h, m, t, crevice) : 0.0;
        HEAT(if (shape > 0.0) nDens++;)
        // The anvil: where it is denser than the tower it is the anvil's point — its own light and steps
        float anvilDens = 0.0;
        [branch] if (anvilNear)   // its root only down to the tower's top here (300 m into it)
            anvilDens = CloudAnvilDensity(p, h, an, _CloudLayer.x + CloudTopShare(m.x) * CloudHeight(m) - 300.0);
        bool anvilPt = anvilDens > dens;
        dens = max(dens, anvilDens);
        // Only an anvil here: it is smooth and big, so long steps in it (the first round: a 30 km slab
        // crossed in fine steps cost most of a thunderstorm's 5–9 ms)
        float stepIn = shape <= 0.0 ? max(small * 3.0, min(400.0 + t * 0.01, 1500.0)) : small;
        // ... each step its own length (× 0.5–1.5, moved every frame; the history averages it): steps of one
        // length set the anvil's lumpy underside at the same heights in every pixel — copies of one outline
        // stacked up (2026-12-09, the user's screenshot); and half as long on its surface
        if (shape <= 0.0)
            stepIn *= (0.5 + frac(jitter + s * 0.618034)) * (anvilDens > 0.3 ? 1.0 : 0.5);
        // Thin cloud (issue #58: the haze and edges took 60–90 density samples a pixel, the solid ~10–20):
        // longer steps where the density is low — each its own length (× 0.5–1.5 of the lengthening, moved
        // every frame; the history averages it): one length for all drew horizontal lines on the clouds
        float thinW = _CloudThinEmpty > 0.5 ? (dens > 0.001 ? 0.0 : 1.0) : 1.0 - saturate(dens / 0.3);
        float thinK = 1.0 + (_CloudThinStep - 1.0) * thinW * (0.5 + frac(jitter * 3.17 + s * 0.618034));
        // ... up to 100 m a step: far, where the step is 90–200 m already, a longer one skipped through the
        // thin clouds at 15–40 km — they sparkled and striped (2026-12-12, the user)
        thinK = min(thinK, max(100.0 / small, 1.0));
        // ... and not on a cumulonimbus (its share in the map, as its coarse noise): its steps are long deep in
        // it already, even ×1.2 striped it faintly (the user). An anvil's steps (stepIn) are not lengthened
        thinK = lerp(thinK, 1.0, saturate(m.w * 5.0) * _CloudStorm.z);
        if (dens > 0.001)
        {
            if (tFirst < 0.0) tFirst = t;
            float sigma = dens * _CloudLayer.z;
            if (anvilPt)
            {
                // The anvil's light: through itself and the tower; measured afresh after it
                od = (CloudAnvilSunDepth(p, h, L) + TowerOverAnvil(p, h, L, t)) * _CloudLayer.z;
                HEAT(nLight++;)
                lightAge = 0; lightFresh = true;
            }
            else if (lightAge <= 0)
            {
                [branch] if (lightAgainst) od = SunDepthLite(p, h, L, t); else od = SunDepth(p, h, L, t);   // (HLSL's ?: runs both)
                od += CloudAnvilOver(p.xz, h, L) * _CloudLayer.z;   // an anvil above
                HEAT(nLight++;)
                lightAge = lightFresh ? 1 + (int)(lightShift * _CloudLightEvery) : (int)_CloudLightEvery;
                lightFresh = false;
            }
            if (!anvilPt) lightAge--;
            // Several scattering orders: each fainter, reaching deeper, less forward
            // Looking toward the sun the deep orders fade faster and reach less deep: a thick cloud against
            // the sun is a dark silhouette, only its thin edges glow (2026-12-09, the user)
            float back = smoothstep(0.2, 0.95, cosT);
            float kdStep = lerp(0.35, 0.6, back), aStep = lerp(0.5, 0.3, back);
            float lit = 0.0, a = 1.0, kd = 1.0, kg = 1.0;
            [unroll] for (int o = 0; o < 3; o++)
            {
                lit += a * exp(-od * kd) * Phase(cosT, kg);
                a *= aStep * (o == 0 ? _CloudDetailLight.y : 1.0); kd *= kdStep; kg *= 0.5;
            }
            float hf = saturate((h - _CloudLayer.x) / CloudHeight(m));
            float3 amb = lerp(ambLow, ambTop, hf) * exp(-CloudAbove(m, h) * _CloudLayer.z * 0.06);
            if (anvilPt)   // the anvil: its underside lit by the sky below, its top by the sky above
                amb = lerp(ambLow, ambTop, saturate((h - an.z) / max(an.y - an.z, 1.0)))
                    * exp(-max(an.y - h, 0.0) * 0.7 * _CloudLayer.z * 0.06);
            amb *= 1.0 - _CloudLod.w * crevice;   // the sky reaches into crevices less
            float3 S = (sunCol * lit + amb) * sigma;
            float Ts = exp(-sigma * (shape <= 0.0 ? stepIn : small * thinK));
            float haze = exp(-t / _CloudRay.y);
            col += T * lerp(sky * skyScale * (1.0 - Ts), (S - S * Ts) / max(sigma, 1e-6), haze);
            tSum += T * (1.0 - Ts) * t;
            T *= Ts;
        }
        else { lightAge = 0; lightFresh = true; }
        // A tall cloud's finest detail is its lumps, not billows: longer steps in it (× up to 2.5), only deep
        // inside, where the density is full (2026-12-09: on its surface they cut it into terraces, twice —
        // with a softer edge too, as horizontal lines)
        t += shape <= 0.0 ? stepIn : small * thinK * (1.0 + 1.8 * (1.0 - CloudTallK(m)) * saturate((dens - 0.6) * 2.5));
    }
#if defined(CLOUD_HEAT)
    {
        float3 c = _CloudHeat < 1.5 ? HeatRamp(nSteps / 256.0)
                 : _CloudHeat < 2.5 ? HeatRamp(nDens / 128.0)
                 : _CloudHeat < 3.5 ? HeatRamp(nLight / 48.0)
                 : why == 1 ? float3(1, 0.1, 0.1) : why == 2 ? float3(0.1, 1, 0.1) : why == 0 ? float3(0.1, 0.2, 1) : float3(1, 1, 1);
        depth = max(tFirst, 0.0) * 0.001;
        // as bright as the sky here, so it reads at any time of day
        return float4(c * max(dot(sky, float3(0.3, 0.5, 0.2)), 0.05) * 1.5 * _WeatherSkyLook * _CloudRay.z, 1.0);
    }
#endif
    if (tFirst < 0.0) return 0.0;

    col *= _WeatherSkyLook * _CloudRay.z;
    // Far clouds sink into the sky behind them (step by step, above), and fade out before the end of the march
    float alpha = 1.0 - T;
    float edge = saturate((tMax - tFirst) / (0.25 * tMax));
    depth = tFirst * 0.001;
    wDepth = tSum / max(alpha, 1e-4) * 0.001;
    Tleft = 1.0 - alpha * edge;
    return float4(col * edge, alpha * edge);   // premultiplied
}

