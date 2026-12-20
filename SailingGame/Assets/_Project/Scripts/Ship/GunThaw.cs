using SailingGame.Combat;
using UnityEngine;
using Time = SailingGame.Core.BattleTime;   // UnityEngine.Time, but the battle clock with the arena's roll seed (M20.12)

namespace SailingGame.Ship
{
    /// <summary>
    /// Guns that have fired thaw the frost round them (ShipSurfaceInput.hlsl, ApplyShipFrost, _GunThaw*): each side in eight
    /// stretches fore and aft; a stretch starts to thaw half a second after its gun fires and is thawed in two, so a
    /// ripple from bow to stern thaws as it goes; it frosts over again in a minute. Set on the ship's own materials
    /// (ShipDamage) and on her instanced guns (CannonInstancer). Added by ShipCannons, not on the arena. MECHANICS.md M14.8.
    /// </summary>
    public class GunThaw : MonoBehaviour
    {
        const int Stretches = 8;
        const float Delay = 0.5f, Melt = 2f, Refreeze = 60f;   // s

        static readonly int ThawId = Shader.PropertyToID("_GunThaw"),
            M0 = Shader.PropertyToID("_GunThawM0"), M1 = Shader.PropertyToID("_GunThawM1"),
            P0 = Shader.PropertyToID("_GunThawP0"), P1 = Shader.PropertyToID("_GunThawP1");

        ShipCannons cannons;
        ShipDamage damage;
        Vector4 line;                                            // gun line |x|, top guns' y, first gun's z, 7 / length
        readonly float[] heat = new float[2 * Stretches];        // -x side, then +x side
        readonly float[] meltAt = new float[2 * Stretches];      // when the stretch starts to thaw; 0 — not thawing
        readonly Vector4[] now = new Vector4[4], shown = new Vector4[4];
        bool dirty = true;

        void Awake()
        {
            cannons = GetComponent<ShipCannons>();
            damage = GetComponentInParent<ShipDamage>();
            float x = float.MaxValue, y = float.MinValue, z0 = float.MaxValue, z1 = float.MinValue;
            foreach (var c in cannons.cannons)
            {
                if (c?.pivot == null || c.side == Broadside.Other) continue;   // chasers stand near the middle
                Vector3 p = transform.InverseTransformPoint(c.pivot.position);
                x = Mathf.Min(x, Mathf.Abs(p.x)); y = Mathf.Max(y, p.y);
                z0 = Mathf.Min(z0, p.z); z1 = Mathf.Max(z1, p.z);
            }
            if (y == float.MinValue) { enabled = false; return; }
            line = new Vector4(x, y, z0, (Stretches - 1) / Mathf.Max(z1 - z0, 1f));
        }

        const float Every = 0.05f;   // s between two steps of the heat
        float owed;

        void OnEnable() { owed = Mathf.Repeat(GetInstanceID() * 0.618f, 1f) * Every; if (cannons != null) cannons.Fired += OnFired; }
        void OnDisable() { if (cannons != null) cannons.Fired -= OnFired; }

        void OnFired(Cannon c)
        {
            if (c?.pivot == null || c.side == Broadside.Other) return;
            Vector3 p = transform.InverseTransformPoint(c.pivot.position);
            int i = Mathf.Clamp(Mathf.RoundToInt((p.z - line.z) * line.w), 0, Stretches - 1) + (p.x < 0f ? 0 : Stretches);
            if (meltAt[i] == 0f) meltAt[i] = Time.time + Delay;
        }

        /// <summary>For the instanced guns' property block.</summary>
        public void Apply(MaterialPropertyBlock b)
        {
            b.SetVector(ThawId, line);
            b.SetVector(M0, now[0]); b.SetVector(M1, now[1]); b.SetVector(P0, now[2]); b.SetVector(P1, now[3]);
        }

        void LateUpdate()
        {
            // #250: 20 times a second (the heat is shown in steps of 2% and takes Melt s), each ship in its own frames
            owed += Time.deltaTime;
            if (owed < Every && !dirty) return;
            using var perfTimer = SailingGame.Core.PerfTimer.Measure("GunThaw");
            float t = Time.time, dt = owed;
            owed = 0f;
            for (int i = 0; i < heat.Length; i++)
            {
                if (meltAt[i] > 0f && t >= meltAt[i])
                {
                    heat[i] = Mathf.Min(heat[i] + dt / Melt, 1f);
                    if (heat[i] >= 1f) meltAt[i] = 0f;
                }
                else if (meltAt[i] == 0f) heat[i] = Mathf.Max(heat[i] - dt / Refreeze, 0f);
                var v = now[i >> 2];
                v[i & 3] = Mathf.Ceil(heat[i] * 50f) / 50f;   // in steps of 2%: the materials set seldom
                now[i >> 2] = v;
            }
            bool same = !dirty;
            for (int k = 0; k < 4 && same; k++) same = now[k] == shown[k];
            if (same || damage == null) return;
            dirty = false;
            for (int k = 0; k < 4; k++) shown[k] = now[k];
            foreach (var m in damage.OwnedMaterials)
            {
                if (m == null) continue;
                m.SetVector(ThawId, line);
                m.SetVector(M0, now[0]); m.SetVector(M1, now[1]); m.SetVector(P0, now[2]); m.SetVector(P1, now[3]);
            }
        }
    }
}
