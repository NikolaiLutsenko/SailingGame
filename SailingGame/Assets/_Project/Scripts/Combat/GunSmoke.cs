using System.Collections.Generic;
using SailingGame.Core;
using SailingGame.Wind;
using UnityEngine;
using UnityEngine.Rendering;

namespace SailingGame.Combat
{
    /// <summary>
    /// What a gun throws out of its muzzle (one system for every ship): the flash (fireball + tongue of flame + sparks + a blink
    /// of light) and a thick cloud of powder smoke. The smoke is blown out of the muzzle, the air brakes it quickly,
    /// then the wind carries it away while it swells and thins out; a broadside leaves the ship's side hidden in it.
    /// </summary>
    public class GunSmoke : MonoBehaviour
    {
        public static GunSmoke Instance { get; private set; }

        public Material smokeMaterial;
        public Material flashMaterial;

        [Header("Smoke")]
        [Tooltip("Puffs blown out of the muzzle per shot: together they make one jet of smoke")]
        public int puffsPerShot = 14;
        [Tooltip("Frames across / down in the smoke flipbook (must match the baked atlas)")]
        public int flipbookGrid = 8;
        [Tooltip("How much of a flipbook frame the fully grown puff fills: sprite size = wanted width / this")]
        public float puffFill = 0.5f;
        [Tooltip("How far the jet reaches from the muzzle, m (its head)")]
        public float jetLength = 8.25f;
        [Tooltip("Width of the jet at the muzzle and at its head, m")]
        public Vector2 jetWidth = new Vector2(0.83f, 3.6f);
        [Tooltip("Speed of the blast front, m/s: puffs appear along the jet as it passes")]
        public float blastFrontSpeed = 90f;
        [Tooltip("Outward drift of the puffs after they appear, m/s (muzzle end, head)")]
        public Vector2 puffDrift = new Vector2(1.5f, 6f);
        [Tooltip("How fast the air stops the smoke, 1/s: the jet forms in about 1/drag seconds, then the smoke moves with the wind")]
        public float airDrag = 3f;
        [Tooltip("Seconds the smoke drifts with the wind and fades after the jet has formed (min, max)")]
        public Vector2 lifetime = new Vector2(1.5f, 2.5f);
        [Tooltip("Seconds the jet holds together before it starts to drift and dissolve (added to the lifetime)")]
        public float jetTime = 0.3f;
        [Tooltip("Gun smoke puffs: size times this (2026-12-07: +15%, then +15% again)")]
        public float smokeScale = 1.32f;
        [Tooltip("Gun smoke puffs: lifetime times this (2026-12-07: x1.7, it lingers and spreads)")]
        public float smokeLifetimeScale = 1.7f;
        [Tooltip("How much a puff has grown by the end of its life (it spreads out as it thins)")]
        public float smokeGrowth = 6f;
        [Tooltip("Smoke drifts with the wind times this")]
        public float windScale = 1f;
        [Tooltip("Slow swirling of the cloud")]
        public float turbulence = 0.3f;

        [Header("Flash")]
        public float flashSize = 2.6f;
        [Tooltip("Length of the tongue of flame out of the muzzle, m")]
        public float flameLength = 3f;
        [Tooltip("Glowing patches of fire inside the smoke near the muzzle, per shot")]
        public int firePuffsPerShot = 6;
        public int sparksPerShot = 14;
        [Tooltip("Peak intensity of the light blink")]
        public float lightIntensity = 40f;
        public float lightRange = 14f;
        public float lightTime = 0.12f;
        [Tooltip("At most this many lights blink at once (the rest of a broadside reuses them)")]
        public int maxLights = 6;

        ParticleSystem smoke, flash, flame, sparks;

        struct Puff { public float shotTime, time, size, lifetime, heat, powder; public Vector3 position, velocity, shipVelocity; }
        readonly List<Puff> pendingPuffs = new List<Puff>(256);
        ParticleSystem.ForceOverLifetimeModule smokeWind;

        class Blink { public Light light; public float start; public Vector3 toward; }
        readonly List<Blink> lights = new List<Blink>();
        int nextLight;

        void OnEnable()
        {
            Instance = this;
            smoke = CreateSystem("Gun Smoke", 2000, smokeMaterial, false, ParticleSystemSortMode.Distance, SmokeStreams);
            if (smoke != null)
            {
                var main = smoke.main;
                main.gravityModifier = -0.012f;   // warm smoke rises a little
                // Each puff turned at random (and turning slowly) so no two look alike: the shader takes the light maps'
                // frame from the sprite itself, so the light still comes from the right side
                // The baked puff grows by itself through the flipbook: the burst plays fast while the jet forms, then slowly
                var sheet = smoke.textureSheetAnimation;
                sheet.enabled = true;
                sheet.mode = ParticleSystemAnimationMode.Grid;
                sheet.numTilesX = flipbookGrid;
                sheet.numTilesY = flipbookGrid;
                sheet.animation = ParticleSystemAnimationType.WholeSheet;
                sheet.cycleCount = 1;
                // Starts from an already billowing puff (the first frames are a tiny ball), bursts open, then evolves slowly
                sheet.frameOverTime = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(
                    new Keyframe(0f, 0.14f, 2.5f, 2.5f), new Keyframe(0.12f, 0.35f, 1.1f, 1.1f), new Keyframe(1f, 0.999f, 0.6f, 0.6f)));
                var size = smoke.sizeOverLifetime;
                size.enabled = true;
                // Spreads all its life, to the very end: fast while the blast is fresh, then steadily as it drifts off
                size.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(
                    new Keyframe(0f, 1f, 3f, 3f), new Keyframe(0.3f, Mathf.Lerp(1f, smokeGrowth, 0.42f), 1.3f, 1.3f),
                    new Keyframe(1f, smokeGrowth, 1f, 1f)));
                var color = smoke.colorOverLifetime;
                color.enabled = true;
                var g = new Gradient();
                g.SetKeys(
                    new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 0.25f), new GradientColorKey(Color.white, 1f) },
                    // Small and thick at first; the more it spreads the thinner it is, till it is gone. The fade itself is
                    // the shader's (GunSmoke: age, eased out); this only makes sure the last of it goes to nothing
                    new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 0.8f), new GradientAlphaKey(0f, 1f) });
                color.color = g;
                var limit = smoke.limitVelocityOverLifetime;
                limit.enabled = true;
                limit.drag = airDrag;
                limit.multiplyDragByParticleSize = false;
                limit.multiplyDragByParticleVelocity = false;
                // Wind: a force of drag × wind against the drag above makes the smoke settle at exactly the wind's
                // velocity (dv/dt = drag · (wind − v)): light smoke goes wherever the air goes, as fast as it blows
                smokeWind = smoke.forceOverLifetime;
                smokeWind.enabled = true;
                smokeWind.space = ParticleSystemSimulationSpace.World;
                var noise = smoke.noise;
                noise.enabled = turbulence > 0f;
                noise.strength = turbulence;
                noise.frequency = 0.08f;
                noise.scrollSpeed = 0.1f;
                noise.damping = false;
                noise.quality = ParticleSystemNoiseQuality.Medium;
            }

            flash = CreateSystem("Muzzle Fireball", 300, flashMaterial, false, ParticleSystemSortMode.None);
            if (flash != null)
            {
                var size = flash.sizeOverLifetime;
                size.enabled = true;
                size.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(new Keyframe(0f, 0.5f), new Keyframe(0.3f, 1f), new Keyframe(1f, 0.7f)));
                FadeOut(flash);
            }
            flame = CreateSystem("Muzzle Flame", 300, flashMaterial, true, ParticleSystemSortMode.None);
            if (flame != null)
            {
                FadeOut(flame);
                flame.GetComponent<ParticleSystemRenderer>().velocityScale = 0.15f;   // long tongue from a modest speed
            }
            sparks = CreateSystem("Muzzle Sparks", 1500, flashMaterial, true, ParticleSystemSortMode.None);
            if (sparks != null)
            {
                var main = sparks.main;
                main.gravityModifier = 1f;
                var limit = sparks.limitVelocityOverLifetime;
                limit.enabled = true;
                limit.drag = 1.2f;
                limit.multiplyDragByParticleSize = false;
                limit.multiplyDragByParticleVelocity = false;
                FadeOut(sparks);
            }

            for (int i = 0; i < maxLights; i++)
            {
                var go = new GameObject("Gun Light " + i);
                go.transform.SetParent(transform, false);
                var l = go.AddComponent<Light>();
                l.type = LightType.Point;
                l.color = new Color(1f, 0.72f, 0.4f);
                l.range = lightRange;
                l.intensity = 0f;
                l.shadows = LightShadows.None;
                l.enabled = false;
                lights.Add(new Blink { light = l, start = -1f });
            }
        }

        void OnDisable()
        {
            if (Instance == this) Instance = null;
        }

        /// <summary>A new battle (#75): the last battle's powder smoke, flashes and blinks are gone at once.</summary>
        public void ClearAll()
        {
            pendingPuffs.Clear();
            if (smoke != null) smoke.Clear();
            if (flash != null) flash.Clear();
            if (flame != null) flame.Clear();
            if (sparks != null) sparks.Clear();
            foreach (var b in lights) { b.start = -1f; if (b.light != null) { b.light.intensity = 0f; b.light.enabled = false; } }
        }

        static void FadeOut(ParticleSystem ps)
        {
            var color = ps.colorOverLifetime;
            color.enabled = true;
            var g = new Gradient();
            g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0.8f, 0.4f), new GradientAlphaKey(0f, 1f) });
            color.color = g;
        }

        /// <summary>
        /// Dust and smoke thrown out where a ball smashed into wood or canvas: <paramref name="count"/> puffs
        /// around <paramref name="at"/>, blown out along <paramref name="dir"/>; <paramref name="powder"/> 0 = brown wood dust, 1 = white.
        /// <paramref name="carrier"/> is the velocity of the ship that was hit (the dust starts moving with it).
        /// </summary>
        public void Dust(Vector3 at, Vector3 dir, Vector3 carrier, float size, int count, float powder = 0f)
        {
            if (SailingGame.Core.Looks.Off) return;   // the arena: looks only (M20.2)
            float now = Time.time;
            for (int i = 0; i < count; i++)
            {
                float t = (i + Random.value) / Mathf.Max(count, 1);
                Vector3 axis = (dir + Random.insideUnitSphere * 0.6f).normalized;
                pendingPuffs.Add(new Puff
                {
                    shotTime = now,
                    time = now + t * 0.06f,
                    position = at + axis * Mathf.Lerp(0.2f, 1.6f, t) * size,
                    shipVelocity = carrier,
                    velocity = axis * Mathf.Lerp(6f, 2f, t) + Vector3.up * 0.5f,
                    size = size * Random.Range(0.7f, 1.3f) / Mathf.Max(puffFill, 0.05f),
                    lifetime = Random.Range(lifetime.x, lifetime.y) * 0.8f,
                    heat = 0f,
                    powder = powder,
                });
            }
        }

        /// <summary>
        /// A ball smashing into timber: a short hot flash (iron on oak, the burning wad that came with it) and a spray
        /// of sparks off the hole. Not realistic in strength, but it is what makes each hit of a broadside readable.
        /// </summary>
        public void Impact(Vector3 at, Vector3 outward, Vector3 carrier, float scale, int sparkCount)
        {
            if (SailingGame.Core.Looks.Off) return;   // the arena: looks only (M20.2)
            var ep = new ParticleSystem.EmitParams { rotation = 0f };
            if (flash != null)
            {
                ep.position = at + outward * 0.4f;
                ep.velocity = carrier + outward * 2f;
                ep.startSize = flashSize * 0.75f * scale * Random.Range(0.8f, 1.2f);
                ep.startLifetime = Random.Range(0.07f, 0.12f);
                ep.startColor = Color.white;
                flash.Emit(ep, 1);
            }
            if (sparks != null)
            {
                for (int i = 0; i < sparkCount; i++)
                {
                    ep.position = at + outward * 0.15f;
                    ep.velocity = carrier + (outward + Random.insideUnitSphere * 0.9f + Vector3.up * 0.3f).normalized * Random.Range(6f, 22f);
                    ep.startSize = Random.Range(0.04f, 0.08f);
                    ep.startLifetime = Random.Range(0.25f, 0.7f);
                    ep.startColor = Color.white;
                    sparks.Emit(ep, 1);
                }
            }
        }

        /// <summary>A gun fired: muzzle position, bore direction, the ship's velocity at the muzzle, muzzle radius.</summary>
        public void Shot(Vector3 muzzle, Vector3 dir, Vector3 shipVelocity, float muzzleRadius)
        {
            if (SailingGame.Core.Looks.Off) return;   // the arena: looks only (M20.2)
            using var _ = PerfTimer.Measure("GunSmoke");
            var ep = new ParticleSystem.EmitParams();
            float bore = Mathf.Clamp(muzzleRadius / 0.15f, 0.5f, 2f);   // bigger guns, bigger blast

            if (smoke != null)
            {
                // A jet along the bore (like the reference photo): narrow at the muzzle, a big billowing head at the far end.
                // Each puff is placed at its spot in the jet when the blast front gets there (so the jet shoots out of the
                // muzzle in a tenth of a second), then drifts on slowly while the air stops it and the wind takes over.
                float reach = jetLength * Mathf.Sqrt(bore);
                for (int i = 0; i < puffsPerShot; i++)
                {
                    float t = (i + Random.Range(0.15f, 0.85f)) / puffsPerShot;
                    float dist = Mathf.Lerp(0.5f, reach, Mathf.Pow(t, 0.9f));
                    float width = Mathf.Lerp(jetWidth.x, jetWidth.y, t * t * (3f - 2f * t)) * Mathf.Sqrt(bore) * Random.Range(0.85f, 1.15f);
                    // The jet fans out a little; the head rolls over and spreads more
                    Vector3 side = Random.insideUnitSphere * Mathf.Lerp(0.03f, 0.1f, t);
                    Vector3 axis = (dir + side).normalized;
                    pendingPuffs.Add(new Puff
                    {
                        shotTime = Time.time,
                        time = Time.time + dist / Mathf.Max(blastFrontSpeed, 1f),
                        position = muzzle + axis * dist + Vector3.up * Random.Range(-0.1f, 0.3f) * width,
                        shipVelocity = shipVelocity,
                        velocity = axis * Mathf.Lerp(puffDrift.x, puffDrift.y, t),
                        size = width / Mathf.Max(puffFill, 0.05f) * smokeScale,
                        lifetime = (jetTime + Random.Range(lifetime.x, lifetime.y)) * smokeLifetimeScale,
                        heat = Mathf.Clamp01(1f - t * 1.7f),   // the first part of the jet is still burning
                        powder = 1f,
                    });
                }
            }
            ep.rotation = 0f;
            if (flash != null)
            {
                for (int i = 0; i < 3; i++)
                {
                    ep.position = muzzle + dir * Random.Range(0.3f, 1.5f) * bore;
                    ep.velocity = shipVelocity + dir * Random.Range(2f, 6f);
                    ep.startSize = flashSize * Random.Range(0.7f, 1.2f) * bore;
                    ep.startLifetime = Random.Range(0.08f, 0.15f);
                    ep.startColor = Color.white;
                    flash.Emit(ep, 1);
                }
            }
            if (flame != null)
            {
                for (int i = 0; i < 3; i++)
                {
                    // A stretched billboard centred on its position, length = speed × velocityScale (0.15)
                    float len = flameLength * bore * Random.Range(0.8f, 1.15f);
                    Vector3 fdir = (dir + Random.insideUnitSphere * 0.08f).normalized;
                    ep.position = muzzle + fdir * (len * 0.5f);
                    ep.velocity = shipVelocity + fdir * (len / 0.15f);
                    ep.startSize = flashSize * 0.55f * bore;
                    ep.startLifetime = Random.Range(0.08f, 0.13f);
                    ep.startColor = Color.white;
                    flame.Emit(ep, 1);
                }
                // Fire glowing inside the first metres of the smoke
                for (int i = 0; i < firePuffsPerShot; i++)
                {
                    float t = (i + Random.value) / Mathf.Max(firePuffsPerShot, 1);
                    ep.position = muzzle + dir * Mathf.Lerp(0.5f, 3.8f, t) * bore + Random.insideUnitSphere * 0.25f;
                    ep.velocity = shipVelocity + dir * Random.Range(1f, 4f);
                    ep.startSize = Mathf.Lerp(0.9f, 1.9f, t) * bore;
                    ep.startLifetime = Random.Range(0.16f, 0.3f);
                    ep.startColor = new Color(1f, 1f, 1f, Mathf.Lerp(0.85f, 0.45f, t));
                    flame.Emit(ep, 1);
                }
            }
            if (sparks != null)
            {
                for (int i = 0; i < sparksPerShot; i++)
                {
                    ep.position = muzzle + dir * 0.3f;
                    ep.velocity = shipVelocity + (dir + Random.insideUnitSphere * 0.5f).normalized * Random.Range(10f, 35f);
                    ep.startSize = Random.Range(0.04f, 0.09f);
                    ep.startLifetime = Random.Range(0.3f, 0.9f);
                    ep.startColor = Color.white;
                    sparks.Emit(ep, 1);
                }
            }
            if (lights.Count > 0)
            {
                var b = lights[nextLight];
                nextLight = (nextLight + 1) % lights.Count;
                b.light.transform.position = muzzle + dir * 1.5f;
                b.start = Time.time;
                b.toward = dir;
                b.light.enabled = true;
            }
        }

        void Update()
        {
            if (SailingGame.Core.Looks.Off) return;   // the arena: looks only (M20.2)
            if (smoke != null && pendingPuffs.Count > 0)
            {
                float now = Time.time;
                var ep = new ParticleSystem.EmitParams();
                for (int i = pendingPuffs.Count - 1; i >= 0; i--)
                {
                    var p = pendingPuffs[i];
                    if (p.time > now) continue;
                    // The muzzle moved with the ship since the shot: so did the blast
                    ep.position = p.position + p.shipVelocity * (now - p.shotTime);
                    ep.velocity = p.velocity + p.shipVelocity * 0.3f;
                    ep.startSize = p.size;
                    ep.startLifetime = p.lifetime;
                    ep.rotation = Random.Range(0f, 360f);
                    ep.angularVelocity = Random.Range(-12f, 12f);
                    ep.startColor = new Color(p.heat, p.powder, 1f, 1f);   // R = heat for the shader's fire glow, G = powder smoke (0 = wood dust)
                    smoke.Emit(ep, 1);
                    pendingPuffs.RemoveAt(i);
                }
            }
            if (smoke != null)
            {
                var wind = WindSystem.Instance;
                Vector3 w = (wind != null ? wind.Velocity * windScale : Vector3.zero) * airDrag;
                smokeWind.x = w.x;
                smokeWind.y = 0f;
                smokeWind.z = w.z;
                PerfTimer.SetValue("smoke", smoke.particleCount);
            }
            foreach (var b in lights)
            {
                if (!b.light.enabled) continue;
                float u = (Time.time - b.start) / Mathf.Max(lightTime, 0.01f);
                if (u >= 1f) { b.light.enabled = false; continue; }
                b.light.intensity = lightIntensity * (1f - u) * (1f - u) * Random.Range(0.8f, 1f);
                SailingGame.Weather.NightGlow.Add(b.light, 1.5f, 50f, 1f, b.toward);   // sails, sea and smoke at night (M17.16)
            }
        }

        static readonly List<ParticleSystemVertexStream> DefaultStreams = new List<ParticleSystemVertexStream>
        {
            ParticleSystemVertexStream.Position,
            ParticleSystemVertexStream.Color,
            ParticleSystemVertexStream.UV,
            ParticleSystemVertexStream.StableRandomX,
            ParticleSystemVertexStream.AgePercent,
        };

        // GunSmoke shader: TEXCOORD0 = uv (xy) + next frame uv (zw), TEXCOORD1 = blend, random, age
        static readonly List<ParticleSystemVertexStream> SmokeStreams = new List<ParticleSystemVertexStream>
        {
            ParticleSystemVertexStream.Position,
            ParticleSystemVertexStream.Color,
            ParticleSystemVertexStream.UV,
            ParticleSystemVertexStream.UV2,
            ParticleSystemVertexStream.AnimBlend,
            ParticleSystemVertexStream.StableRandomX,
            ParticleSystemVertexStream.AgePercent,
        };

        ParticleSystem CreateSystem(string systemName, int maxParticles, Material material, bool stretched, ParticleSystemSortMode sort,
                                    List<ParticleSystemVertexStream> streams = null)
        {
            if (material == null) return null;
            var go = new GameObject(systemName);
            go.transform.SetParent(transform, false);
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.playOnAwake = false;
            main.loop = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = maxParticles;
            main.gravityModifier = 0f;
            var emission = ps.emission;
            emission.enabled = false;
            var shape = ps.shape;
            shape.enabled = false;

            var renderer = go.GetComponent<ParticleSystemRenderer>();
            if (stretched)
            {
                renderer.renderMode = ParticleSystemRenderMode.Stretch;
                renderer.velocityScale = 0.025f;
                renderer.lengthScale = 1f;
            }
            else
            {
                renderer.renderMode = ParticleSystemRenderMode.Billboard;
            }
            renderer.sortMode = sort;
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.SetActiveVertexStreams(streams ?? DefaultStreams);
            ps.Play();
            return ps;
        }
    }
}
