using System.Collections.Generic;
using SailingGame.Combat;
using SailingGame.Core;
using SailingGame.Wind;
using UnityEngine;
using UnityEngine.Rendering;
using Time = SailingGame.Core.BattleTime;   // UnityEngine.Time, but the battle clock with the arena's roll seed (M20.12)

namespace SailingGame.Ship
{
    /// <summary>
    /// Fires burning on a ship — the look only, for now (spreading, damage and fighting them come next):
    /// each fire is a few overlapping flame billboards from the baked flipbook (moving with the ship, leaning with the
    /// apparent wind), a column of dark smoke the wind carries away (seen from far), embers and a flickering light.
    /// Any ship; the materials come from <see cref="FireFx"/>.
    /// </summary>
    [RequireComponent(typeof(ShipHull))]
    public class ShipFire : MonoBehaviour
    {
        [Header("Flames")]
        [Tooltip("Size of a fire's flame billboard at full strength, m (the baked fire is about this wide)")]
        public float flameSize = 4.5f;
        [Tooltip("A new flame billboard every this many seconds per fire (they overlap and fade into each other)")]
        public float flameInterval = 0.3f;
        public Vector2 flameLifetime = new Vector2(1.1f, 1.5f);
        [Tooltip("Flames spread this far around a fire's centre, m")]
        public float flameScatter = 0.6f;
        [Header("Glowing bed on the deck (seen from above)")]
        [Tooltip("A glowing patch every this many seconds per fire")]
        public float bedInterval = 0.12f;
        public Vector2 bedSize = new Vector2(1.2f, 2.2f);
        [Range(0f, 1f)] public float bedBrightness = 0.35f;
        [Header("Smoke column")]
        [Tooltip("Puffs per second per fire: many big ones, so they merge into one column")]
        public float smokePerSecond = 4f;
        public Vector2 smokeSize = new Vector2(5f, 8f);
        public Vector2 smokeLifetime = new Vector2(16f, 24f);
        [Tooltip("Speed the smoke leaves the fire upward, m/s (it slows down higher up)")]
        public float smokeRise = 4f;
        [Tooltip("Hot smoke keeps rising at about this speed, m/s")]
        public float smokeBuoyancy = 0.7f;
        [Tooltip("Each puff turns this fast, degrees per second (either way, at random)")]
        public Vector2 smokeSpin = new Vector2(3f, 12f);
        [Header("Embers")]
        public float embersPerSecond = 14f;
        [Header("Light")]
        public float lightIntensity = 6f;
        public float lightRange = 28f;
        public Color lightColor = new Color(1f, 0.55f, 0.22f);
        [Header("Test")]
        [Tooltip("A test fire burns this long, s, then dies down (only while it is smaller than 1: a bigger one burns on)")]
        public float testBurnTime = 90f;

        [Header("Growth and spread (MECHANICS.md M3.3)")]
        [Tooltip("A fire left alone grows this much a second (from 0.8 to 1.5 in ~35 s)")]
        public float fireGrowth = 0.02f;
        public float fireMaxSize = 3f;
        [Tooltip("Hands at it (Suppression 1) shrink a fire this much a second; at 0.2 it is out")]
        public float fireFightRate = 0.12f;
        [Tooltip("A fire this big sets another going nearby every fireSpreadEvery seconds")]
        public float fireSpreadSize = 1.5f;
        public float fireSpreadEvery = 20f;
        [Tooltip("...within this distance, m")]
        public float fireSpreadRadius = 4f;
        [Tooltip("...as long as fewer than this many burn")]
        public int maxFires = 6;

        class Fire { public Vector3 local; public float strength, size, start, burnTime, nextFlame, nextBed, nextSpread; public Mark mark; }

        // ------------------------------------------------------------------ burn marks
        // Each fire chars a box around it (deck, bulwark, the side by the hole, guns): the mark grows while it burns,
        // its cracks glow while it is alight, and it stays after the fire is out. Every mark is shaped differently
        // (its own random seed, _Seed), turned and sized at random; a fire near an old mark burns that one on.

        class Mark { public Transform t; public Renderer r; public float burn, glow, seed; }
        readonly List<Mark> marks = new List<Mark>();
        [Header("Burn marks")]
        public Vector2 markSize = new Vector2(2.6f, 3.8f);
        [Tooltip("Seconds of full fire to char a mark completely")]
        public float markBurnTime = 18f;
        public int maxMarks = 24;
        static readonly int BurnId = Shader.PropertyToID("_Burn"), GlowId = Shader.PropertyToID("_Glow"), SeedId = Shader.PropertyToID("_Seed");
        static Mesh cubeMesh;
        MaterialPropertyBlock markBlock;

        Mark MarkAt(Vector3 local, float size)
        {
            foreach (var m in marks)
                if (m.t != null && (m.t.localPosition - local).sqrMagnitude < 1.5f * 1.5f) return m;
            var fx = FireFx.Instance;
            if (fx == null || Looks.Off) return null;   // the arena: no burn marks (looks only, M20.2)
            if (fx.scorchMaterial == null)
            {
                // A scene built before burn marks existed: make the material here (the scene builder saves one)
                var shader = Shader.Find("SailingGame/ScorchMark");
                if (shader == null) return null;
                fx.scorchMaterial = new Material(shader) { name = "ScorchMark (runtime)", enableInstancing = true };
            }
            if (cubeMesh == null)
            {
                var tmp = GameObject.CreatePrimitive(PrimitiveType.Cube);
                cubeMesh = tmp.GetComponent<MeshFilter>().sharedMesh;
                Destroy(tmp);
            }
            Mark mark;
            if (marks.Count >= maxMarks) { mark = marks[0]; marks.RemoveAt(0); }
            else
            {
                var go = new GameObject("Burn Mark");
                go.transform.SetParent(transform, false);
                go.AddComponent<MeshFilter>().sharedMesh = cubeMesh;
                var r = go.AddComponent<MeshRenderer>();
                r.sharedMaterial = fx.scorchMaterial;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                r.receiveShadows = false;
                mark = new Mark { t = go.transform, r = r };
            }
            marks.Add(mark);
            mark.seed = Random.value;
            mark.r.rendererPriority = HitEffects.NextDecalPriority();
            mark.burn = 0f;
            mark.glow = 0f;
            float s = Random.Range(markSize.x, markSize.y) * Mathf.Lerp(0.8f, 1.2f, size);
            mark.t.localPosition = local + Vector3.up * s * 0.15f;   // it reaches up more than down
            mark.t.localRotation = Quaternion.AngleAxis(Random.Range(0f, 360f), Vector3.up);
            mark.t.localScale = new Vector3(s * Random.Range(0.8f, 1.2f), s, s * Random.Range(0.8f, 1.2f));
            PushMark(mark);
            return mark;
        }

        void PushMark(Mark m)
        {
            if (m?.r == null) return;
            markBlock ??= new MaterialPropertyBlock();
            markBlock.SetFloat(BurnId, m.burn);
            markBlock.SetFloat(GlowId, m.glow);
            markBlock.SetFloat(SeedId, m.seed);
            m.r.SetPropertyBlock(markBlock);
        }

        /// <summary>Removes every burn mark (the ship repaired).</summary>
        public void ClearMarks()
        {
            foreach (var m in marks) if (m.t != null) Destroy(m.t.gameObject);
            marks.Clear();
        }

        void FireOut(Fire f)
        {
            if (f.mark == null) return;
            f.mark.glow = 0f;
            PushMark(f.mark);
        }
        readonly List<Fire> fires = new List<Fire>();

        public int Count => fires.Count;
        /// <summary>Size of all the fires together (1 = one ordinary fire).</summary>
        public float TotalSize { get { float s = 0f; foreach (var f in fires) s += f.size; return s; } }
        /// <summary>0..1: how far the crew has beaten the fires down (ShipCrewOrders sets it while they fight them).</summary>
        public float Suppression { get; set; }
        /// <summary>How long the oldest fire has burned, s (0 = none).</summary>
        public float OldestAge { get { float a = 0f; foreach (var f in fires) a = Mathf.Max(a, Time.time - f.start); return a; } }
        /// <summary>Fire i: where it burns (world) and how strong it is now (0..1, times its size).</summary>
        public void GetFire(int i, out Vector3 world, out float strength)
        {
            world = transform.TransformPoint(fires[i].local);
            strength = fires[i].strength * fires[i].size;
        }

        /// <summary>Fire i: where it burns (ship space) and its size (1 = an ordinary fire, up to fireMaxSize).</summary>
        public void GetFireLocal(int i, out Vector3 local, out float size)
        {
            local = fires[i].local;
            size = fires[i].size;
        }

        /// <summary>The biggest fire burning (0 = none).</summary>
        public float BiggestFire { get { float s = 0f; foreach (var f in fires) s = Mathf.Max(s, f.size); return s; } }

        ShipHull hull;
        Rigidbody rb;
        ParticleSystem flames, smoke, embers, bed;
        ParticleSystemRenderer flameRenderer;
        ParticleSystem.ForceOverLifetimeModule smokeWind, emberWind;
        MaterialPropertyBlock block;
        Light glow;
        float smokeCarry, emberCarry;
        bool built;
        static readonly int WindId = Shader.PropertyToID("_Wind");
        const float SmokeDrag = 0.6f, EmberDrag = 1.2f;

        void Awake()
        {
            hull = GetComponent<ShipHull>();
            rb = GetComponent<Rigidbody>();
        }

        /// <summary>Lights a fire at a point on the ship (world space). Strength 0..1 sets its size.</summary>
        public void Ignite(Vector3 worldPoint, float size = 1f, float burnTime = -1f)
        {
            if (!SailingGame.Core.CombatTune.On(SailingGame.Core.Knob.Harm)) return;   // #117: "no damage" — no new fires
            Build();
            HitchLog.Event("fire");
            fires.Add(new Fire
            {
                local = transform.InverseTransformPoint(worldPoint),
                size = size,
                start = Time.time,
                burnTime = burnTime > 0f ? burnTime : testBurnTime,
                mark = MarkAt(transform.InverseTransformPoint(worldPoint), size),
                nextSpread = Time.time + fireSpreadEvery,
            });
            Debug.Log($"[Fire] {name}: fire at {transform.InverseTransformPoint(worldPoint)} ({fires.Count} burning)");
        }

        // Her throws (issue 96, MECHANICS.md M20.12): where a fire starts and spreads to, from her own streams (BattleRng)
        static readonly int RngDeckZ = BattleRng.Key("deck z"), RngDeckX = BattleRng.Key("deck x"), RngDeckSize = BattleRng.Key("deck size"),
                            RngSpreadDir = BattleRng.Key("spread dir"), RngSpreadFar = BattleRng.Key("spread far");
        ShipTeam team;
        /// <summary>Her side for BattleRng (ShipTeam.team; 0 without one).</summary>
        int RngShip => team != null || TryGetComponent(out team) ? team.team : 0;

        /// <summary>Lights a test fire somewhere on the upper deck (also the fires a magazine blast nearby starts, M3.11).</summary>
        public void IgniteRandomOnDeck()
        {
            float z = Mathf.Lerp(hull.zMin, hull.zMax, BattleRng.Range(RngShip, BattleRng.Src.Fire, 0.2f, 0.8f, RngDeckZ));
            float x = hull.centerX + hull.HalfWidthAt(z) * BattleRng.Range(RngShip, BattleRng.Src.Fire, -0.5f, 0.5f, RngDeckX);
            Vector3 top = transform.TransformPoint(new Vector3(x, hull.deckY + 6f, z));
            Vector3 point = transform.TransformPoint(new Vector3(x, hull.deckY, z));
            // The deck is not flat (sheer, raised quarterdeck): find it under the point
            foreach (var hit in Physics.RaycastAll(top, -transform.up, 12f, ~0, QueryTriggerInteraction.Ignore))
                if (hit.rigidbody == rb && hit.point.y > point.y - 3f) { point = hit.point; break; }
            Ignite(point, BattleRng.Range(RngShip, BattleRng.Src.Fire, 0.8f, 1.1f, RngDeckSize));
        }

        /// <summary>Hands at it: every fire burns out this many seconds sooner.</summary>
        public void BurnFaster(float seconds)
        {
            for (int i = 0; i < fires.Count; i++) fires[i].burnTime -= seconds;
        }

        public void ExtinguishAll()
        {
            foreach (var f in fires) FireOut(f);
            fires.Clear();
            if (glow != null) glow.enabled = false;
        }

        /// <summary>
        /// The ship repaired for a new battle (#75): the smoke, flames and embers already in the air are gone at once
        /// (<see cref="ExtinguishAll"/> alone lets the column drift off for its 16–24 s, right for fires beaten out in battle).
        /// </summary>
        public void ClearSmoke()
        {
            if (flames != null) flames.Clear();
            if (smoke != null) smoke.Clear();
            if (embers != null) embers.Clear();
            if (bed != null) bed.Clear();
            smokeCarry = emberCarry = 0f;
        }

        void Build()
        {
            if (built) return;
            var fx = FireFx.Instance;
            if (fx == null || Looks.Off) return;   // the arena: flames, smoke, embers and light are looks only (M20.2)
            built = true;
            block = new MaterialPropertyBlock();

            // Flames move with the ship (local), the frame's bottom at the fire
            flames = CreateSystem("Fire Flames", 400, fx.flameMaterial, ParticleSystemSimulationSpace.Local);
            if (flames != null)
            {
                flameRenderer = flames.GetComponent<ParticleSystemRenderer>();
                flameRenderer.renderMode = ParticleSystemRenderMode.VerticalBillboard;
                flameRenderer.sortMode = ParticleSystemSortMode.Distance;
                flameRenderer.SetActiveVertexStreams(new List<ParticleSystemVertexStream>
                {
                    ParticleSystemVertexStream.Position, ParticleSystemVertexStream.Color,
                    ParticleSystemVertexStream.UV, ParticleSystemVertexStream.UV2,
                    ParticleSystemVertexStream.AnimBlend, ParticleSystemVertexStream.Center,
                    ParticleSystemVertexStream.SizeXYZ, ParticleSystemVertexStream.StableRandomX,
                });
                var sheet = flames.textureSheetAnimation;
                sheet.enabled = true;
                sheet.mode = ParticleSystemAnimationMode.Grid;
                sheet.numTilesX = fx.flameGrid;
                sheet.numTilesY = fx.flameGrid;
                sheet.animation = ParticleSystemAnimationType.WholeSheet;
                // The baked fire lasts 4 s (64 frames); a flame lives ~1.3 s: it plays a third of it from a random frame.
                // The first ~20 frames still show the fire catching (a puff rising): skipped
                sheet.frameOverTime = new ParticleSystem.MinMaxCurve(0.33f, AnimationCurve.Linear(0f, 0f, 1f, 1f));
                int frames = fx.flameGrid * fx.flameGrid;
                sheet.startFrame = new ParticleSystem.MinMaxCurve(frames * 0.31f, frames * 0.66f);
                var color = flames.colorOverLifetime;
                color.enabled = true;
                var g = new Gradient();
                g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                          new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.3f), new GradientAlphaKey(1f, 0.65f), new GradientAlphaKey(0f, 1f) });
                color.color = g;
            }

            // Smoke: a column the wind carries away
            smoke = CreateSystem("Fire Smoke", 600, fx.smokeMaterial, ParticleSystemSimulationSpace.World);
            if (smoke != null)
            {
                var r = smoke.GetComponent<ParticleSystemRenderer>();
                r.sortMode = ParticleSystemSortMode.Distance;
                r.SetActiveVertexStreams(new List<ParticleSystemVertexStream>
                {
                    ParticleSystemVertexStream.Position, ParticleSystemVertexStream.Color,
                    ParticleSystemVertexStream.UV, ParticleSystemVertexStream.UV2,
                    ParticleSystemVertexStream.AnimBlend, ParticleSystemVertexStream.StableRandomX,
                    ParticleSystemVertexStream.AgePercent,
                });
                var sheet = smoke.textureSheetAnimation;
                sheet.enabled = true;
                sheet.mode = ParticleSystemAnimationMode.Grid;
                sheet.numTilesX = fx.smokeGrid;
                sheet.numTilesY = fx.smokeGrid;
                sheet.animation = ParticleSystemAnimationType.WholeSheet;
                // The fire's own billow: played whole over the puff's life. The gun smoke stand-in: skip its burst
                sheet.frameOverTime = fx.ownSmokeFlipbook
                    ? new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0f, 1f, 0.999f))
                    : new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0.5f, 1f, 0.999f));
                var main = smoke.main;
                main.gravityModifier = -smokeBuoyancy * SmokeDrag / Mathf.Max(Physics.gravity.magnitude, 0.1f);
                var size = smoke.sizeOverLifetime;
                size.enabled = true;
                // The column widens as it rises
                size.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(
                    new Keyframe(0f, 0.45f, 4f, 4f), new Keyframe(0.25f, 1.2f, 1.5f, 1.5f), new Keyframe(1f, 3.2f, 1.2f, 1.2f)));
                var color = smoke.colorOverLifetime;
                color.enabled = true;
                var g = new Gradient();
                // G: from the dark smoke right over the fire to grey higher up (GunSmoke: dust tint -> smoke tint);
                // dense near the fire, thinning out as it spreads
                g.SetKeys(new[] { new GradientColorKey(new Color(1f, 0f, 1f), 0f), new GradientColorKey(new Color(1f, 0.15f, 1f), 0.15f),
                                  new GradientColorKey(new Color(1f, 1f, 1f), 0.7f) },
                          new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(0.85f, 0.05f), new GradientAlphaKey(0.55f, 0.35f),
                                  new GradientAlphaKey(0.25f, 0.75f), new GradientAlphaKey(0f, 1f) });
                color.color = g;
                var limit = smoke.limitVelocityOverLifetime;
                limit.enabled = true;
                limit.drag = SmokeDrag;
                limit.multiplyDragByParticleSize = false;
                limit.multiplyDragByParticleVelocity = false;
                smokeWind = smoke.forceOverLifetime;
                smokeWind.enabled = true;
                smokeWind.space = ParticleSystemSimulationSpace.World;
                var noise = smoke.noise;
                noise.enabled = true;
                noise.strength = 0.6f;
                noise.frequency = 0.06f;
                noise.scrollSpeed = 0.1f;
                noise.damping = false;
            }

            // Embers: sparks that rise with the hot air and drift off
            embers = CreateSystem("Fire Embers", 500, fx.emberMaterial, ParticleSystemSimulationSpace.World);
            if (embers != null)
            {
                var r = embers.GetComponent<ParticleSystemRenderer>();
                r.renderMode = ParticleSystemRenderMode.Stretch;
                r.velocityScale = 0.03f;
                r.lengthScale = 1f;
                r.SetActiveVertexStreams(new List<ParticleSystemVertexStream>
                {
                    ParticleSystemVertexStream.Position, ParticleSystemVertexStream.Color,
                    ParticleSystemVertexStream.UV, ParticleSystemVertexStream.StableRandomX,
                    ParticleSystemVertexStream.AgePercent,
                });
                var limit = embers.limitVelocityOverLifetime;
                limit.enabled = true;
                limit.drag = EmberDrag;
                limit.multiplyDragByParticleSize = false;
                limit.multiplyDragByParticleVelocity = false;
                emberWind = embers.forceOverLifetime;
                emberWind.enabled = true;
                emberWind.space = ParticleSystemSimulationSpace.World;
                var noise = embers.noise;
                noise.enabled = true;
                noise.strength = 1.5f;
                noise.frequency = 0.5f;
                noise.damping = false;
                var color = embers.colorOverLifetime;
                color.enabled = true;
                var g = new Gradient();
                g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                          new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0.8f, 0.6f), new GradientAlphaKey(0f, 1f) });
                color.color = g;
            }

            // A glowing bed of burning wood under the flames: lies on the deck, seen best from above
            bed = CreateSystem("Fire Bed", 300, fx.emberMaterial, ParticleSystemSimulationSpace.Local);
            if (bed != null)
            {
                var r = bed.GetComponent<ParticleSystemRenderer>();
                r.renderMode = ParticleSystemRenderMode.HorizontalBillboard;
                r.SetActiveVertexStreams(new List<ParticleSystemVertexStream>
                {
                    ParticleSystemVertexStream.Position, ParticleSystemVertexStream.Color,
                    ParticleSystemVertexStream.UV, ParticleSystemVertexStream.StableRandomX,
                    ParticleSystemVertexStream.AgePercent,
                });
                var color = bed.colorOverLifetime;
                color.enabled = true;
                var g = new Gradient();
                g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                          new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.3f), new GradientAlphaKey(0f, 1f) });
                color.color = g;
            }

            var lightGo = new GameObject("Fire Light");
            lightGo.transform.SetParent(transform, false);
            glow = lightGo.AddComponent<Light>();
            glow.type = LightType.Point;
            glow.color = lightColor;
            glow.range = lightRange;
            glow.shadows = LightShadows.None;
            glow.enabled = false;
        }

        ParticleSystem CreateSystem(string systemName, int maxParticles, Material material, ParticleSystemSimulationSpace space)
        {
            if (material == null) return null;
            var go = new GameObject(systemName);
            go.transform.SetParent(transform, false);
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.playOnAwake = false;
            main.loop = false;
            main.simulationSpace = space;
            main.maxParticles = maxParticles;
            main.gravityModifier = 0f;
            var emission = ps.emission;
            emission.enabled = false;
            var shape = ps.shape;
            shape.enabled = false;
            var r = go.GetComponent<ParticleSystemRenderer>();
            r.renderMode = ParticleSystemRenderMode.Billboard;
            r.sharedMaterial = material;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            ps.Play();
            return ps;
        }

        void Update()
        {
            if (fires.Count == 0) { if (glow != null && glow.enabled) glow.enabled = false; return; }
            using var _ = PerfTimer.Measure("Fire");
            float now = Time.time, dt = Time.deltaTime;
            var wind = WindSystem.Instance;
            Vector3 windVel = wind != null ? wind.Velocity : Vector3.zero;
            Vector3 shipVel = rb != null ? rb.linearVelocity : Vector3.zero;

            float total = 0f;
            Vector3 lightAt = Vector3.zero;
            var ep = new ParticleSystem.EmitParams();
            int count0 = fires.Count;
            for (int i = fires.Count - 1; i >= 0; i--)
            {
                var f = fires[i];
                float age = now - f.start;
                // Left alone it grows; the hands at it beat it down, and at 0.2 it is out (M3.3)
                f.size = Mathf.Clamp(f.size + (fireGrowth * (1f - Suppression) - fireFightRate * SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.FireFight) * Suppression) * dt, 0f, fireMaxSize);
                if (f.size <= 0.2f && Suppression > 0f) { FireOut(f); fires.RemoveAt(i); continue; }
                // Catches over a few seconds, burns; a small one dies down over the last 10 s of its time, a big one burns on
                bool small = f.size < 1f;
                f.strength = Mathf.Clamp01(age / 4f) * (small ? Mathf.Clamp01((f.burnTime - age) / 10f) : 1f) * (1f - Suppression);
                if (small && age > f.burnTime) { FireOut(f); fires.RemoveAt(i); continue; }
                // A big fire spreads: a new one a few metres off
                if (f.size >= fireSpreadSize && now >= f.nextSpread)
                {
                    f.nextSpread = now + fireSpreadEvery;
                    if (count0 < maxFires) { SpreadFrom(f.local); count0++; }
                }
                float s = f.strength * f.size;
                if (f.mark != null)
                {
                    f.mark.burn = Mathf.Min(1f, f.mark.burn + dt * s / Mathf.Max(markBurnTime, 0.1f));
                    f.mark.glow = Mathf.Clamp01(s * 1.3f);
                    PushMark(f.mark);
                }
                total += s;
                lightAt += f.local * s;
                Vector3 world = transform.TransformPoint(f.local);
                Vector3 pointVel = rb != null ? rb.GetPointVelocity(world) : Vector3.zero;

                if (flames != null && now >= f.nextFlame && s > 0.05f)
                {
                    f.nextFlame = now + flameInterval * Random.Range(0.7f, 1.3f);
                    float size = flameSize * Mathf.Lerp(0.4f, 1f, s) * Random.Range(0.85f, 1.15f);
                    Vector2 jitter = Random.insideUnitCircle * flameScatter;
                    // The baked fire sits just above the frame's bottom edge (0.04 of its height)
                    ep = new ParticleSystem.EmitParams
                    {
                        position = f.local + new Vector3(jitter.x, size * 0.46f, jitter.y),
                        velocity = Vector3.zero,
                        startSize = size,
                        startLifetime = Random.Range(flameLifetime.x, flameLifetime.y),
                        startColor = Color.white,
                        applyShapeToPosition = false,
                    };
                    flames.Emit(ep, 1);
                }

                if (bed != null && now >= f.nextBed && s > 0.05f)
                {
                    f.nextBed = now + bedInterval * Random.Range(0.6f, 1.4f);
                    Vector2 j = Random.insideUnitCircle * flameScatter * 1.6f;
                    ep = new ParticleSystem.EmitParams
                    {
                        position = f.local + new Vector3(j.x, 0.12f, j.y),
                        velocity = Vector3.zero,
                        startSize = Random.Range(bedSize.x, bedSize.y) * Mathf.Lerp(0.5f, 1f, s),
                        startLifetime = Random.Range(0.6f, 1.1f),
                        startColor = new Color(bedBrightness, bedBrightness, bedBrightness, 1f),
                        applyShapeToPosition = false,
                    };
                    bed.Emit(ep, 1);
                }

                if (smoke != null)
                {
                    smokeCarry += smokePerSecond * s * dt;
                    while (smokeCarry >= 1f)
                    {
                        smokeCarry -= 1f;
                        ep = new ParticleSystem.EmitParams
                        {
                            position = world + Vector3.up * (flameSize * 0.55f * s) + Random.insideUnitSphere * 0.8f,
                            velocity = pointVel + Vector3.up * smokeRise * Random.Range(0.7f, 1.3f),
                            startSize = Random.Range(smokeSize.x, smokeSize.y) * Mathf.Lerp(0.6f, 1f, s),
                            startLifetime = Random.Range(smokeLifetime.x, smokeLifetime.y),
                            // Each puff turned its own way and slowly turning, so the column is not one billow repeated
                            // (the smoke shader turns its light maps with it)
                            rotation = Random.Range(0f, 360f),
                            angularVelocity = Random.Range(smokeSpin.x, smokeSpin.y) * (Random.value < 0.5f ? -1f : 1f),
                            // R: fire glow inside the young smoke; G: dark -> grey comes from the colour over lifetime
                            startColor = new Color(0.8f, 1f, 1f, 1f),
                        };
                        smoke.Emit(ep, 1);
                    }
                }

                if (embers != null)
                {
                    emberCarry += embersPerSecond * s * dt;
                    while (emberCarry >= 1f)
                    {
                        emberCarry -= 1f;
                        Vector2 j = Random.insideUnitCircle * flameScatter * 1.5f;
                        ep = new ParticleSystem.EmitParams
                        {
                            position = world + transform.rotation * new Vector3(j.x, Random.Range(0.3f, 2.5f), j.y),
                            velocity = pointVel + Vector3.up * Random.Range(3f, 7f) + Random.insideUnitSphere * 1.5f,
                            startSize = Random.Range(0.04f, 0.09f),
                            startLifetime = Random.Range(1.5f, 3.5f),
                            startColor = Color.white,
                        };
                        embers.Emit(ep, 1);
                    }
                }
            }

            // The wind: smoke and embers drift with it; flames lean with the apparent wind over the deck
            Vector3 apparent = windVel - shipVel;
            apparent.y = 0f;
            if (flameRenderer != null)
            {
                flameRenderer.GetPropertyBlock(block);
                block.SetVector(WindId, apparent);
                flameRenderer.SetPropertyBlock(block);
            }
            if (smoke != null) { smokeWind.x = windVel.x * SmokeDrag; smokeWind.y = 0f; smokeWind.z = windVel.z * SmokeDrag; }
            if (embers != null) { emberWind.x = windVel.x * EmberDrag; emberWind.y = 3f; emberWind.z = windVel.z * EmberDrag; }

            if (glow != null)
            {
                glow.enabled = total > 0.01f;
                if (glow.enabled)
                {
                    float flicker = 0.75f + 0.25f * Mathf.PerlinNoise(now * 7f, 0.3f) + 0.1f * Mathf.PerlinNoise(now * 23f, 2.1f);
                    glow.transform.localPosition = lightAt / total + Vector3.up * 2f;
                    glow.intensity = lightIntensity * Mathf.Sqrt(total) * flicker;
                    glow.range = lightRange * Mathf.Lerp(0.7f, 1.3f, Mathf.Clamp01(total / 3f));
                    GunSmoke.Instance?.AddPowderLight(glow, 0.75f);
                    SailingGame.Weather.NightGlow.Add(glow, 4f, 45f);   // sails, sea and smoke at night (M17.16)
                }
            }
        }

        void OnDisable() => ExtinguishAll();

        /// <summary>A new small fire within fireSpreadRadius of a big one, on the ship (M3.3).</summary>
        void SpreadFrom(Vector3 local)
        {
            Vector2 d = BattleRng.InsideUnitCircle(RngShip, BattleRng.Src.FireSpread, RngSpreadDir).normalized
                        * BattleRng.Range(RngShip, BattleRng.Src.FireSpread, fireSpreadRadius * 0.5f, fireSpreadRadius, RngSpreadFar);
            float z = Mathf.Clamp(local.z + d.y, hull.zMin + 1f, hull.zMax - 1f);
            float half = Mathf.Max(hull.HalfWidthAt(z) - 0.8f, 0.3f);
            float x = Mathf.Clamp(local.x + d.x, hull.centerX - half, hull.centerX + half);
            var at = new Vector3(x, local.y, z);
            Debug.Log($"[Fire] {name}: the fire spreads");
            Ignite(transform.TransformPoint(at), 0.6f);
        }
    }
}
