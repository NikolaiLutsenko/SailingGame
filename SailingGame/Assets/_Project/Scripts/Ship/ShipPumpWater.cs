using System.Collections.Generic;
using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>
    /// Water the pumps bring up runs off the deck through the scuppers: streams pouring out of both sides at deck level,
    /// as strong as the pumps work (<see cref="ShipDamage.PumpFlow"/>). Shows at a glance that a ship is taking water and
    /// her crew is pumping. Any ship; uses the spray droplet material.
    /// </summary>
    [RequireComponent(typeof(ShipDamage), typeof(ShipHull))]
    public class ShipPumpWater : MonoBehaviour
    {
        [Tooltip("Scuppers along each side")]
        public int scuppersPerSide = 6;
        [Tooltip("Droplets per second for each m³/s pumped, over the whole ship")]
        public float dropletsPerFlow = 900f;
        [Tooltip("Speed the water leaves a scupper, m/s")]
        public Vector2 outSpeed = new Vector2(1.5f, 3.5f);
        public Vector2 dropletSize = new Vector2(0.08f, 0.18f);

        ShipDamage damage;
        ShipHull hull;
        Rigidbody rb;
        ParticleSystem ps;
        float carry;

        void Awake()
        {
            damage = GetComponent<ShipDamage>();
            hull = GetComponent<ShipHull>();
            rb = GetComponent<Rigidbody>();
            var splashes = GetComponent<ShipSplashes>();
            var material = splashes != null ? splashes.dropletMaterial : null;
            if (material == null) return;

            var go = new GameObject("Pump Water");
            go.transform.SetParent(transform, false);
            ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.playOnAwake = false;
            main.loop = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = 1500;
            main.gravityModifier = 1f;
            var emission = ps.emission;
            emission.enabled = false;
            var shape = ps.shape;
            shape.enabled = false;
            var color = ps.colorOverLifetime;
            color.enabled = true;
            var g = new Gradient();
            g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                      new[] { new GradientAlphaKey(0.9f, 0f), new GradientAlphaKey(0.7f, 0.7f), new GradientAlphaKey(0f, 1f) });
            color.color = g;
            var r = go.GetComponent<ParticleSystemRenderer>();
            r.renderMode = ParticleSystemRenderMode.Stretch;
            r.velocityScale = 0.08f;
            r.lengthScale = 1.5f;
            r.sharedMaterial = material;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            r.SetActiveVertexStreams(new List<ParticleSystemVertexStream>
            {
                ParticleSystemVertexStream.Position, ParticleSystemVertexStream.Color,
                ParticleSystemVertexStream.UV, ParticleSystemVertexStream.StableRandomX,
            });
            ps.Play();
        }

        void Update()
        {
            if (ps == null || damage.PumpFlow <= 0.001f) { carry = 0f; return; }
            carry += damage.PumpFlow * dropletsPerFlow * Time.deltaTime;
            int count = Mathf.Min((int)carry, 200);
            carry -= count;
            if (count == 0) return;
            var ep = new ParticleSystem.EmitParams();
            int n = Mathf.Max(1, scuppersPerSide);
            float midZ = (hull.zMin + hull.zMax) * 0.5f, span = (hull.zMax - hull.zMin) * 0.55f;
            for (int i = 0; i < count; i++)
            {
                int side = Random.value < 0.5f ? -1 : 1;
                int k = Random.Range(0, n);
                float z = midZ + span * ((k + 0.5f) / n - 0.5f);
                float half = hull.HalfWidthAt(z);
                Vector3 local = new Vector3(hull.centerX + side * (half + 0.05f), hull.deckY - 0.1f, z);
                Vector3 pos = transform.TransformPoint(local);
                Vector3 outward = transform.TransformDirection(new Vector3(side, 0f, 0f));
                ep.position = pos + Random.insideUnitSphere * 0.08f;
                ep.velocity = (rb != null ? rb.GetPointVelocity(pos) : Vector3.zero) +
                              outward * Random.Range(outSpeed.x, outSpeed.y) + Vector3.down * Random.Range(0f, 0.8f);
                ep.startSize = Random.Range(dropletSize.x, dropletSize.y);
                ep.startLifetime = Random.Range(0.5f, 0.9f);
                ep.startColor = Color.white;
                ps.Emit(ep, 1);
            }
        }
    }
}
