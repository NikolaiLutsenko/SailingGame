using SailingGame.Ship;
using UnityEngine;

namespace SailingGame.Combat
{
    /// <summary>
    /// A powder magazine blowing up (MECHANICS.md M3.11) — a TEMPORARY look made of what the game already has: a white
    /// flash of light, a burst of wreckage thrown high, a ring of water thrown up round the hull, the ship's own fire
    /// systems at full size (flames, a column of smoke, embers) and a deep boom. A proper effect comes later.
    /// </summary>
    public class MagazineBlastFx : MonoBehaviour
    {
        Light flash;
        float start;
        const float FlashTime = 1.6f, Life = 3f;

        public static void Spawn(ShipDamage ship, Vector3 at)
        {
            if (SailingGame.Core.Looks.Off) return;   // the arena: looks only (M20.2)
            var go = new GameObject("Magazine Blast");
            go.transform.position = at + Vector3.up * 4f;
            var fx = go.AddComponent<MagazineBlastFx>();
            fx.start = Time.time;
            fx.flash = go.AddComponent<Light>();
            fx.flash.type = LightType.Point;
            fx.flash.color = new Color(1f, 0.85f, 0.6f);
            fx.flash.range = 160f;
            fx.flash.intensity = 60f;
            fx.flash.shadows = LightShadows.None;

            // Wreckage thrown high and wide
            var hit = HitEffects.Instance;
            if (hit != null)
                for (int i = 0; i < 6; i++)
                    hit.Splinters(at + Vector3.up * 2f, (Vector3.up + Random.insideUnitSphere * 0.6f).normalized, Vector3.zero, 80, 1.4f);

            // A ring of water thrown up round her
            var balls = CannonballSystem.Instance;
            var hull = ship != null ? ship.GetComponent<ShipHull>() : null;
            float r = hull != null ? hull.Length * 0.45f : 15f;
            float sea = SailingGame.Ocean.OceanFFT.Instance != null ? SailingGame.Ocean.OceanFFT.Instance.SeaLevel : 0f;
            if (balls != null)
                for (int i = 0; i < 14; i++)
                {
                    float a = i / 14f * Mathf.PI * 2f;
                    Vector3 p = new Vector3(at.x + Mathf.Cos(a) * r * Random.Range(0.8f, 1.3f), sea, at.z + Mathf.Sin(a) * r * Random.Range(0.8f, 1.3f));
                    balls.Splash(p, Vector3.down * 60f, Random.Range(1.8f, 2.6f));
                }

            // Her own fires at their fullest: flames, a column of smoke, embers
            var fire = ship != null ? ship.GetComponent<ShipFire>() : null;
            if (fire != null)
                for (int i = 0; i < 3; i++)
                    fire.Ignite(at + Vector3.up * (hull != null ? hull.deckY - hull.waterlineY + 1f : 3f) +
                                (ship.transform.forward * Random.Range(-0.3f, 0.3f) * r), 3f, 120f);

            var audio = SailingGame.Audio.GameAudio.Instance;
            if (audio != null)
            {
                audio.Play("cannon_broadside", at, 1f, 0.45f);
                audio.Play("cannon_fire_distant", at, 1f, 0.5f, 0.15f);
            }
        }

        void Update()
        {
            float t = Time.time - start;
            if (flash != null) flash.intensity = 60f * Mathf.Clamp01(1f - t / FlashTime) * (0.8f + 0.2f * Mathf.PerlinNoise(t * 20f, 0.5f));
            if (flash != null && flash.intensity > 0.01f) SailingGame.Weather.NightGlow.Add(flash, 12f, 200f);   // M17.16
            if (t > Life) Destroy(gameObject);
        }
    }
}
