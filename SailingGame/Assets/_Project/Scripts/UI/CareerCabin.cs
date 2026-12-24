using SailingGame.Audio;
using SailingGame.Career;
using SailingGame.Weather;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// The captain's cabin round the career's paper map (MECHANICS.md M22.13): the window's light by day, the swinging lamp
    /// by night, lightning, and the weather heard through the planks. The day's hour comes from the career; the swinging,
    /// the rain on the glass and the sound go on while she lies still.
    /// </summary>
    sealed class CareerCabin
    {
        readonly Material mat;
        RenderTexture light;
        /// <summary>The picture's sides, and the paper's in its heights (Tools/Blender/CaptainTable/table.py).</summary>
        public const float TableWide = 2.4f, PaperOnTable = 0.86f;
        const float Highest = 0.10f;   // what is white in its heights
        /// <summary>The candles in it, from its middle, y up, in its heights.</summary>
        static readonly Vector2 Right = new Vector2(0.868f, -0.235f), Left = new Vector2(-0.605f, -0.235f);
        public static Texture2D Table => Resources.Load<Texture2D>("CareerCabin/Table");

        // The weather, eased
        float wind, clouds, patter, pour, thunder;
        bool begun;
        float rolling, pitching, run, puffs;   // courses
        /// <summary>The lamp's own swing: a pendulum on a hook 0.35 m long, T = 2π√(L/g), s. Aslant it goes a little slower, so its path turns.</summary>
        const float Swing = 1.19f, SwingAslant = 1.26f;
        float swinging, aslant;
        float flash = 9f, flashOf, nextBolt = 2f;

        /// <summary>There was a bolt in this frame.</summary>
        public bool Struck { get; private set; }

        public CareerCabin()
        {
            var shader = Resources.Load<Shader>("CareerCabin");
            if (shader == null) { Debug.LogError("[Career] no CareerCabin shader"); return; }
            mat = new Material(shader) { hideFlags = HideFlags.DontSave };
            mat.SetTexture("_Heights", Resources.Load<Texture2D>("CareerCabin/TableHeight"));
        }

        public void Dispose()
        {
            if (light != null) { light.Release(); Object.Destroy(light); }
            if (mat != null) Object.Destroy(mat);
            light = null;
        }

        /// <param name="sailing">she is under way</param>
        public void Tick(in CareerClimate now, bool sailing, float dt)
        {
            bool wet = PrecipitationRules.IsRain(now.fall), storm = now.fall == Precipitation.Thunderstorm, heavy = storm || now.fall == Precipitation.HeavyRain;
            float t = begun ? 1f - Mathf.Exp(-1.2f * dt) : 1f;
            begun = true;
            wind = Mathf.Lerp(wind, now.windSpeed, t);
            clouds = Mathf.Lerp(clouds, PrecipitationRules.IsFog(now.fall) ? 5f : now.clouds, t);
            patter = Mathf.Lerp(patter, !wet ? 0f : heavy ? 0.4f : Mathf.Min(1f, 0.8f * now.force), t);
            pour = Mathf.Lerp(pour, heavy ? Mathf.Min(1f, (storm ? 0.75f : 0.85f) * now.force) : 0f, t);
            thunder = Mathf.Lerp(thunder, storm ? 1f : 0f, t);

            rolling = Mathf.Repeat(rolling + dt * 2f * Mathf.PI / 6.8f, 200f * Mathf.PI);
            pitching = Mathf.Repeat(pitching + dt * 2f * Mathf.PI / 4.3f, 200f * Mathf.PI);
            swinging = Mathf.Repeat(swinging + dt * 2f * Mathf.PI / Swing, 2f * Mathf.PI);
            aslant = Mathf.Repeat(aslant + dt * 2f * Mathf.PI / SwingAslant, 2f * Mathf.PI);
            run = Mathf.Repeat(run + dt * 0.55f, 1000f);
            puffs = Mathf.Repeat(puffs + dt * 0.23f, 1000f);

            Struck = false;
            flash += dt;
            if (thunder > 0.5f && (nextBolt -= dt) <= 0f)
            {
                nextBolt = Random.Range(2.5f, 6f);
                flash = 0f;
                Struck = true;
                // most are far: the dial shows them all, the cabin is lit by the near ones only
                bool near = Random.value < 0.35f;
                flashOf = near ? Random.Range(0.6f, 1f) : 0f;
                if (near || Random.value < 0.4f) GameAudio.CabinThunder(near);
            }

            float gust = 1f + 0.5f * (Mathf.PerlinNoise(puffs, 0.5f) - 0.5f);
            GameAudio.Cabin(new GameAudio.CabinWeather { wind = wind, gust = wind * gust, patter = patter, pour = pour, way = sailing ? Mathf.InverseLerp(1f, 9f, wind) : 0f });
        }

        /// <summary>The colour of the light, to lie under <see cref="Draw"/>'s layer.</summary>
        public Color Tint { get; private set; }

        /// <summary>The light's layer for the whole screen at this hour.</summary>
        /// <param name="table">the table's place on the screen, px: the light lies on it and grows with it</param>
        /// <param name="bare">the table is seen round the sheet: its things throw shadows</param>
        public Texture Draw(float hour, Rect table, bool bare)
        {
            if (mat == null) return null;
            int w = Mathf.Max(16, Screen.width / 2), h = Mathf.Max(16, Screen.height / 2);
            if (light == null || light.width != Screen.width || light.height != Screen.height)
            {
                if (light != null) { light.Release(); Object.Destroy(light); }
                light = new RenderTexture(Screen.width, Screen.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
                {
                    name = "Career cabin light", hideFlags = HideFlags.DontSave, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp,
                };
            }

            float night = CareerDial.Night(hour), up = Mathf.Sin((hour - 6f) * 15f * Mathf.Deg2Rad), noon = Mathf.Clamp01(up);
            float lid = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(2f, 4f, clouds)), low = 1f - Mathf.InverseLerp(0.1f, 0.7f, up);
            // fair clouds pass over the sun
            float passing = 1f - 0.45f * Mathf.InverseLerp(0.4f, 2f, clouds) * Mathf.SmoothStep(0f, 1f, Mathf.PerlinNoise(puffs * 0.45f, 7.3f));
            float sun = Mathf.InverseLerp(0.02f, 0.3f, up) * Mathf.Lerp(passing, 0.16f, lid);
            float flick = flash < 0.09f ? 1f : flash > 0.16f && flash < 0.9f ? 0.8f * (1f - Mathf.InverseLerp(0.25f, 0.9f, flash)) : 0f;

            // The whole hull rolls slowly and the window's patch creeps with it; the lamp swings on its hook, kept going by the roll
            float sea = Mathf.InverseLerp(1.5f, 15f, wind), sway = Mathf.Lerp(0.012f, 0.055f, sea), wide = Mathf.Lerp(0.030f, 0.13f, sea);
            float roll = Mathf.Sin(rolling) + 0.35f * Mathf.Sin(rolling * 0.61f + 1.7f), pitch = Mathf.Sin(pitching) + 0.4f * Mathf.Sin(pitching * 0.73f + 0.6f);
            // wider and narrower as the rolls push it or check it
            float push = 0.65f + 0.35f * Mathf.Sin(rolling * 0.83f + 0.9f), lampX = wide * push * Mathf.Sin(swinging) + roll * sway * 0.5f, lampY = wide * (0.35f + 0.25f * Mathf.Sin(pitching * 0.61f)) * Mathf.Sin(aslant);
            float flicker = 1f - 0.025f * Mathf.PerlinNoise(puffs * 26f, 2.1f);

            float aspect = (float)Screen.width / Screen.height, course = Mathf.Lerp(24f, 74f, Mathf.InverseLerp(6f, 18f, hour)) * Mathf.Deg2Rad;
            mat.SetFloat("_Aspect", aspect);
            Color shade = Color.Lerp(new Color(0.022f, 0.020f, 0.022f), new Color(0.003f, 0.002f, 0.003f), night);
            // the table's sides are dark at night (the user); near by the eye gets used to it, or the sheet's corners could not be read
            float near = table.height / Screen.height, far = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(1f, 2.5f, near));
            shade.a = Mathf.Lerp(Mathf.Lerp(0.30f, 0.36f, lid), Mathf.Lerp(0.72f, 0.99f, far), night);
            mat.SetVector("_Shade", shade);
            mat.SetVector("_Lamp", new Vector4(lampX, lampY, 1.12f * night * flicker, 0.51f));
            mat.SetVector("_Window", new Vector4(-0.36f * aspect + roll * sway, -0.66f + pitch * sway * 0.5f, Mathf.Cos(course), Mathf.Sin(course)));
            mat.SetVector("_Sun", new Vector4(sun, Mathf.Lerp(0.75f, 1.10f, low), Mathf.Lerp(0.006f, 0.05f, lid), 1f - 0.35f * lid));
            Vector4 warm = Vector4.Lerp(new Vector4(1f, 0.80f, 0.50f, 0.008f), new Vector4(1f, 0.42f, 0.14f, 0.035f), low);   // hardly any: more makes the whole picture look like an old photograph (the user)
            warm.w *= 1f - 0.8f * lid;
            // the light's own colour, a thin even wash under the dark: seen only where it is lit
            Vector4 wash = Vector4.Lerp(new Vector4(warm.x, warm.y, warm.z, warm.w * sun), new Vector4(1f, 0.52f, 0.17f, 0.055f), night);
            wash = Vector4.Lerp(wash, new Vector4(0.70f, 0.82f, 1f, 0.09f), Mathf.Clamp01(thunder * flick * flashOf));
            Color tint = new Color(wash.x, wash.y, wash.z).gamma;
            tint.a = wash.w;
            Tint = tint;
            mat.SetVector("_Sky", new Vector4((1f - night) * Mathf.Lerp(0.35f, 0.85f, lid) * Mathf.Lerp(0.6f, 1f, noon), 0.5f * Mathf.Clamp01(patter + pour), run, thunder * flick * flashOf));
            float tall = Screen.height;
            mat.SetVector("_Table", new Vector4(0f, 0f, bare ? 1f : 0f, Highest));
            mat.SetVector("_View", new Vector4((table.center.x - Screen.width * 0.5f) / tall, table.center.y / tall - 0.5f, near, 1f / Mathf.Sqrt(near)));
            mat.SetVector("_Candles", new Vector4(Right.x, -Right.y, Left.x, -Left.y));
            float draught = Mathf.PerlinNoise(puffs * 9f, 4.4f) - 0.5f;
            mat.SetVector("_Flame", new Vector4(night * (0.9f + 0.1f * Mathf.PerlinNoise(puffs * 34f, 9.2f)), -roll * sway * 0.08f + draught * 0.004f, -pitch * sway * 0.06f));
            mat.SetVector("_SunFrom", new Vector4(-Mathf.Cos(course), -Mathf.Sin(course), Mathf.Lerp(0.9f, 0.45f, low), 0f));
            var half = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            half.filterMode = FilterMode.Bilinear;
            half.wrapMode = TextureWrapMode.Clamp;
            Graphics.Blit(null, half, mat, 0);
            mat.SetTexture("_Half", half);
            mat.SetVector("_HalfSize", new Vector4(w, h, 1f / w, 1f / h));
            Graphics.Blit(null, light, mat, 1);
            RenderTexture.ReleaseTemporary(half);
            return light;
        }
    }
}
