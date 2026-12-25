using SailingGame.Career;
using SailingGame.Weather;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// The weather dial of the career's paper map (MECHANICS.md M22.12), in the compass rose's place: a ship at sea under
    /// the weather of now, the sun and the moon going round the ring as a day's clock. The CareerDial shader mixes the
    /// drawings (Art/CareerDial); here is what of each there is. Everything goes over smoothly, whatever the climate does.
    /// </summary>
    sealed class CareerDial
    {
        /// <summary>The picture's half side, in the radii to the compass points' tips.</summary>
        public const float Half = 410f / 391f;
        const int Clouds = 11, Fogs = 6;
        const float Horizon = 41f;
        /// <summary>One moon goes over into the next in so many real seconds.</summary>
        const float MoonSeconds = 1.5f;

        // What the weather shows now, eased
        float level, speed, rain, downpour, thunder, mist, thickFog;
        bool begun;
        int moonShown = -1, moonWas;   // the moon's drawing, and the one it comes in place of
        float moonIn = 1f;             // how far it has, 0..1
        float course, fall, clock, drift, flash = 9f, boltSide = 1f, boltAt = 75f;

        Material mat;
        bool triedLoading;
        RenderTexture picture;
        readonly Vector4[] rects = new Vector4[Clouds], washes = new Vector4[Clouds], kinds = new Vector4[Clouds], fogRects = new Vector4[Fogs], fogOf = new Vector4[Fogs];

        /// <summary>A cloud's place in the drawing (its canvas 1024 wide, the horizon at 632).</summary>
        readonly struct Cloud
        {
            public readonly float x, y, w, h;
            public readonly bool light, mirrored;
            public Cloud(bool light, float x, float y, float w, float h = 0f, bool mirrored = false)
            {
                this.light = light; this.x = x - 512f; this.y = Horizon + (y - 632f) * 1.05f; this.w = w * 0.5f;
                this.h = (h > 0f ? h : w * (light ? 0.322f : 0.507f)) * 0.5f;
                this.mirrored = mirrored;
            }
        }
        // 0–2 fair weather's, 3–5 the squalls', 6–10 the lid of an overcast sky
        static readonly Cloud[] Sky =
        {
            new Cloud(false, 400, 520, 380), new Cloud(false, 690, 560, 250, 0, true), new Cloud(true, 580, 390, 200),
            new Cloud(false, 700, 555, 300, 0, true), new Cloud(false, 350, 470, 430), new Cloud(false, 640, 400, 420, 190, true),
            new Cloud(false, 620, 560, 520, 120), new Cloud(false, 330, 540, 480, 150, true), new Cloud(false, 690, 455, 560, 220),
            new Cloud(false, 360, 430, 600, 250, true), new Cloud(false, 560, 350, 620, 230),
        };
        // x, under the horizon, width, which bank, mirrored: two behind the ship, four before her
        static readonly (float x, float y, float w, int bank, bool mirrored)[] Fog =
        {
            (150, -34, 470, 0, false), (-160, -20, 430, 0, true), (130, 38, 480, 0, false), (-80, 92, 640, 1, true), (170, 160, 440, 0, true), (-130, 196, 400, 0, false),
        };

        // The four lights: night, dawn, day, sunset
        static Vector4 C(float r, float g, float b) => new Vector4(r, g, b, 0f);
        static readonly Vector4[]
            Zenith = { C(.13f, .17f, .32f), C(.56f, .66f, .82f), C(.36f, .62f, .80f), C(.55f, .50f, .70f) },
            Low = { C(.27f, .31f, .45f), C(1f, .80f, .64f), C(.72f, .87f, .88f), C(.98f, .62f, .36f) },
            GreyZenith = { C(.11f, .13f, .21f), C(.60f, .58f, .62f), C(.52f, .56f, .62f), C(.50f, .45f, .52f) },
            GreyLow = { C(.22f, .25f, .34f), C(.86f, .76f, .70f), C(.74f, .76f, .77f), C(.84f, .62f, .52f) },
            FogZenith = { C(.20f, .23f, .34f), C(.72f, .70f, .74f), C(.66f, .70f, .74f), C(.70f, .62f, .66f) },
            FogLow = { C(.36f, .40f, .50f), C(.95f, .84f, .74f), C(.86f, .84f, .80f), C(.92f, .74f, .62f) },
            Fair = { C(.46f, .50f, .64f), C(1f, .90f, .84f), C(.98f, .98f, .97f), C(1f, .86f, .76f) },
            Dark = { C(.30f, .34f, .49f), C(.70f, .66f, .70f), C(.66f, .70f, .75f), C(.62f, .54f, .60f) },
            Middle = { C(.43f, .47f, .61f), C(.86f, .77f, .74f), C(.76f, .79f, .82f), C(.88f, .69f, .60f) },
            OnWater = { C(.52f, .54f, .68f), C(1f, .94f, .95f), C(1f, 1f, 1f), C(1f, .78f, .86f) },
            OnFog = { C(.56f, .60f, .73f), C(1f, .95f, .92f), C(.96f, .98f, 1f), C(1f, .92f, .86f) },
            OnShip = { C(.80f, .83f, .93f), C(1f, .94f, .89f), C(1f, .98f, .94f), C(1f, .87f, .78f) },
            SunInk = { C(.38f, .31f, .24f), C(.36f, .15f, .07f), C(.36f, .17f, .05f), C(.34f, .10f, .04f) },
            SunWash = { C(.90f, .84f, .74f), C(1f, .66f, .36f), C(1f, .74f, .25f), C(.98f, .50f, .22f) },
            DullInk = { C(.38f, .31f, .24f), C(.36f, .20f, .14f), C(.40f, .30f, .20f), C(.36f, .20f, .14f) },
            DullWash = { C(.90f, .84f, .74f), C(.90f, .68f, .52f), C(.95f, .84f, .62f), C(.90f, .68f, .52f) };
        static readonly Vector4[] Water = { C(.40f, .74f, .76f), C(.32f, .62f, .70f), C(.26f, .58f, .76f), C(.27f, .39f, .48f) };
        static readonly float[] WaterInk = { .8f, .9f, .72f, 1f };
        /// <summary>The winds the four seas are drawn for, m/s.</summary>
        static readonly float[] SeaWind = { 2.2f, 4.5f, 8.5f, 12.5f };

        void LoadMaterial()
        {
            triedLoading = true;
            var shader = Resources.Load<Shader>("CareerDial");
            if (shader == null) { Debug.LogError("[Career] no CareerDial shader"); return; }
            var material = new Material(shader) { hideFlags = HideFlags.DontSave };
            foreach (var layer in new[] { "Canvas", "Waves", "Clouds", "Fog", "Sun", "Moons", "Ships", "Bolt" })
            {
                var texture = Resources.Load<Texture2D>("CareerDial/" + layer);
                if (texture == null)
                {
                    Debug.LogError($"[Career] missing weather dial layer: {layer}");
                    Object.Destroy(material);
                    return;
                }
                material.SetTexture(layer == "Sun" ? "_SunDisc" : "_" + layer, texture);
            }
            mat = material;
        }

        /// <summary>The next map frame binds its own layers again after the voyage's scene changes.</summary>
        public void ReleaseGraphics()
        {
            if (picture != null) { picture.Release(); Object.Destroy(picture); }
            if (mat != null) Object.Destroy(mat);
            picture = null;
            mat = null;
            triedLoading = false;
        }

        /// <summary>How much of the night there is at an hour, 0..1.</summary>
        public static float Night(float hour) => Lights(hour).x;

        /// <summary>Shares of the night, the dawn, the day and the sunset.</summary>
        static Vector4 Lights(float hour)
        {
            float dawn = Mathf.InverseLerp(4.8f, 6.2f, hour), day = Mathf.InverseLerp(6.2f, 8.5f, hour), late = Mathf.InverseLerp(15.8f, 17.8f, hour), dark = Mathf.InverseLerp(17.9f, 19.4f, hour);
            return hour < 12f ? new Vector4(1f - dawn, dawn - day, day, 0f) : new Vector4(dark, 0f, 1f - late, late - dark);
        }

        /// <summary>The moon's drawing at its age, 0…28 (Moons.png): new (asleep), a youth's crescent, the first quarter, full, the last quarter, an old man's crescent.</summary>
        static int Moon(int age) => age == 0 ? 0 : age < 6 ? 1 : age < 10 ? 2 : age < 20 ? 3 : age < 24 ? 4 : 5;

        /// <summary>The picture of this weather, moon (its age, days) and hour; <paramref name="side"/> — of its square on the screen, px.</summary>
        public Texture Draw(in CareerClimate now, int moonAge, float hour, float side, float dt)
        {
            if (!triedLoading) LoadMaterial();
            if (mat == null) return null;
            int size = side <= 420f ? 512 : 1024;
            if (picture == null || picture.width != size)
            {
                if (picture != null) { picture.Release(); Object.Destroy(picture); }
                picture = new RenderTexture(size, size, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
                {
                    name = "Career dial", hideFlags = HideFlags.DontSave, useMipMap = true, autoGenerateMips = true, filterMode = FilterMode.Trilinear, wrapMode = TextureWrapMode.Clamp,
                };
            }
            Ease(now, dt);
            int moon = Moon(moonAge);
            if (moonShown < 0) moonShown = moonWas = moon;
            else if (moon != moonShown && moonIn >= 1f) { moonWas = moonShown; moonShown = moon; moonIn = 0f; }
            moonIn = Mathf.Min(1f, moonIn + dt / MoonSeconds);
            Set(hour, size);
            Graphics.Blit(null, picture, mat);
            return picture;
        }

        /// <summary>A bolt now (the cabin's lightning, <see cref="CareerCabin"/>).</summary>
        public void Strike() { flash = 0f; boltSide = Random.value < 0.5f ? -1f : 1f; boltAt = Random.Range(60f, 190f); }

        void Ease(in CareerClimate now, float dt)
        {
            bool wet = PrecipitationRules.IsRain(now.fall), foggy = PrecipitationRules.IsFog(now.fall);
            float t = begun ? 1f - Mathf.Exp(-1.6f * dt) : 1f;
            begun = true;
            void To(ref float v, float to) => v = Mathf.Abs(to - v) < 0.002f ? to : Mathf.Lerp(v, to, t);
            To(ref level, now.clouds);
            To(ref speed, now.windSpeed);
            To(ref rain, !wet ? 0f : now.fall == Precipitation.LightRain ? 0.13f * now.force : now.fall == Precipitation.HeavyRain ? 0.55f * now.force : 0.42f * now.force);
            To(ref downpour, now.fall == Precipitation.HeavyRain ? 1f : now.fall == Precipitation.Thunderstorm ? 0.8f : 0f);
            To(ref thunder, now.fall == Precipitation.Thunderstorm ? 1f : 0f);
            To(ref mist, foggy ? 1f : 0f);
            To(ref thickFog, now.fall == Precipitation.HeavyFog ? 1f : 0f);

            float strength = Mathf.InverseLerp(1.5f, 14f, speed);
            clock += dt;
            course = (course + dt * Mathf.Lerp(0.7f, 2.0f, strength)) % (2000f * Mathf.PI);
            fall = (fall + dt * Mathf.Lerp(260f, 520f, downpour)) % 100000f;
            drift += dt * Mathf.Lerp(2f, 14f, strength);
            flash += dt;   // a bolt: two flickers, then it fades
        }

        void Set(float hour, int size)
        {
            Vector4 lights = Lights(hour);
            Vector4 Lit(Vector4[] of) => of[0] * lights.x + of[1] * lights.y + of[2] * lights.z + of[3] * lights.w;
            float night = lights.x, lid = Mathf.Max(Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(3.2f, 4.2f, level)), Mathf.Clamp01(rain * 12f));
            float squall = Mathf.InverseLerp(2f, 2.8f, level), fair = Mathf.InverseLerp(0.3f, 1.4f, level), clear = 1f - mist;
            float shine = flash < 0.09f || (flash > 0.16f && flash < 1.1f) ? thunder * (flash < 0.09f ? 1f : 1f - Mathf.InverseLerp(0.45f, 1.1f, flash)) : 0f;

            mat.SetFloat("_Px", 820f / size);
            mat.SetFloat("_Course", clock % 3600f);
            Vector4 zenith = Vector4.Lerp(Vector4.Lerp(Lit(Zenith), Lit(GreyZenith), lid), Lit(FogZenith), mist), low = Vector4.Lerp(Vector4.Lerp(Lit(Low), Lit(GreyLow), lid), Lit(FogLow), mist);
            zenith.w = Mathf.Lerp(0.8f, 1f, night);
            low.w = Mathf.Lerp(1f, Mathf.Lerp(0.25f, 0.6f, lid), night);
            mat.SetVector("_Sky0", zenith);
            mat.SetVector("_Sky1", low);
            mat.SetFloat("_Stars", night * night * (1f - lid) * clear);

            // The clouds: the fair ones sail over the ring from side to side, the lid only stirs
            Vector4 pen = Vector4.Lerp(C(.30f, .31f, .38f), C(.05f, .06f, .12f), night), wash0 = Lit(Fair), wash1 = Lit(Dark), wash2 = Lit(Middle);
            pen.w = Mathf.Lerp(0.78f, 0.95f, night);
            mat.SetVector("_CloudInk", pen);
            float gloom = 1f - 0.24f * downpour - 0.10f * thunder;
            for (int i = 0; i < Clouds; i++)
            {
                var c = Sky[i];
                float x = c.x, much;
                if (i < 6)
                {
                    float room = 340f + c.w;
                    x = Mathf.Repeat(x + drift * (0.7f + 0.13f * i) + room, 2f * room) - room;
                    much = i < 3 ? fair * (1f - squall) : squall;
                    much *= 1f - Mathf.InverseLerp(0.6f, 1f, lid);   // unseen behind the lid
                }
                else { x += 26f * Mathf.Sin(clock * 0.05f + i * 1.9f); much = lid; }
                rects[i] = new Vector4(x, c.y, c.mirrored ? -c.w : c.w, c.h);
                Vector4 wash = i < 4 ? wash0 : i == 4 || i == 6 || i == 7 ? wash2 * gloom : wash1 * gloom;
                wash.w = much * clear;
                washes[i] = wash;
                kinds[i] = new Vector4(c.light ? 1f : 0f, 0f);
            }
            mat.SetVectorArray("_CloudRect", rects);
            mat.SetVectorArray("_CloudWash", washes);
            mat.SetVectorArray("_CloudKind", kinds);

            mat.SetVector("_Rain", new Vector4(rain, Mathf.Lerp(2f, 2.8f, downpour), Mathf.Lerp(130f, 230f, downpour), fall));
            Vector4 streak = Vector4.Lerp(C(.30f, .34f, .44f), C(.62f, .66f, .78f), night);   // by day a pale wash, not ink (the user)
            streak.w = Mathf.Lerp(0.65f, 0.75f, downpour);
            mat.SetVector("_RainInk", streak);
            mat.SetVector("_Bolts", new Vector4(shine, boltSide, boltAt));

            // The sea: between the two drawings the wind lies between
            int n = 0;
            while (n < SeaWind.Length - 2 && speed > SeaWind[n + 1]) n++;
            float t = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(SeaWind[n], SeaWind[n + 1], speed));
            var seas = Vector4.zero;
            seas[n] = 1f - t;
            seas[n + 1] = t;
            Vector4 water = Vector4.Scale(Vector4.Lerp(Water[n], Water[n + 1], t), Lit(OnWater));
            float dull = Mathf.Max(lid, mist), mean = (water.x + water.y + water.z) / 3f;
            water = Vector4.Lerp(water, new Vector4(mean, mean, mean, 0f), 0.45f * dull);
            water.w = Mathf.Lerp(0.82f, 0.95f, night);
            float roll = Mathf.Lerp(1.2f, 7f, Mathf.InverseLerp(1.5f, 14f, speed));
            mat.SetVector("_SeaOf", seas);
            mat.SetVector("_Sea", water);
            mat.SetVector("_SeaShine", new Vector4(0.66f, 0.72f, 0.84f, 0.85f * night * (1f - 0.15f * dull)));
            mat.SetVector("_SeaLook", new Vector4(Mathf.Lerp(WaterInk[n], WaterInk[n + 1], t), 0.6f * Mathf.InverseLerp(5.5f, 8.5f, speed), roll, course));

            // The ship rides the swell that is under her; in a storm she heels and carries two topsails
            const float at = -42f;
            float limp = 1f - Mathf.InverseLerp(2.6f, 3.4f, speed), storm = Mathf.InverseLerp(10.6f, 11.6f, speed);
            float under = Mathf.Sin(at * 0.021f + course) + 0.5f * Mathf.Sin(at * 0.034f + course * 1.37f), slope = Mathf.Cos(at * 0.021f + course);
            float heel = (Mathf.Lerp(-2.5f * Mathf.InverseLerp(4f, 9f, speed), 7f, storm) + slope * roll * 0.55f) * -Mathf.Deg2Rad;
            mat.SetVector("_Ship", new Vector4(at, -under * roll * 0.8f, Mathf.Sin(heel), Mathf.Cos(heel)));
            mat.SetVector("_Sails", new Vector4(limp, (1f - limp) * (1f - storm), storm));
            Vector4 onShip = Lit(OnShip);
            mat.SetVector("_ShipTint", Vector4.Lerp(onShip, Vector4.one, shine * 0.7f));
            mat.SetVector("_ShipLift", C(.035f, .04f, .055f) * night + C(.10f, .10f, .12f) * shine);

            for (int i = 0; i < Fogs; i++)
            {
                var f = Fog[i];
                float half = f.w * 0.5f, much = mist * (i == 0 || i == 1 ? 0.8f : i < 4 ? 0.94f : 0.9f * thickFog);
                float w = i == 3 ? Mathf.Lerp(0.62f, 1f, thickFog) : 1f;   // the thick bank is a thin one in a light fog
                fogRects[i] = new Vector4(f.x + 22f * Mathf.Sin(clock * 0.11f + i * 2.1f), Horizon + f.y + 4f * Mathf.Sin(clock * 0.23f + i), (f.mirrored ? -half : half) * w, half * w * (f.bank == 0 ? 0.198f : 0.269f));
                fogOf[i] = new Vector4(f.bank, much);
            }
            mat.SetVectorArray("_FogRect", fogRects);
            mat.SetVectorArray("_FogOf", fogOf);
            mat.SetVector("_FogTint", Lit(OnFog));

            // The day's clock: the sun rises on the left at six, the moon is over against it
            float angle = (hour - 6f) * 15f * Mathf.Deg2Rad, up = Mathf.Sin(angle), x0 = -327f * Mathf.Cos(angle), y0 = -327f * up;
            float sunUp = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-0.2f, 0.1f, up)), moonUp = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.1f, -0.2f, up));
            mat.SetVector("_Sun", new Vector4(x0, y0, Mathf.Lerp(57f, 78f, sunUp)));
            mat.SetVector("_Moon", new Vector4(-x0, -y0, Mathf.Lerp(49f, 66f, moonUp), Mathf.SmoothStep(0f, 1f, moonIn)));
            Vector4 below = SunWash[0], belowInk = SunInk[0];
            mat.SetVector("_SunInk", Vector4.Lerp(belowInk, Vector4.Lerp(Lit(SunInk), Lit(DullInk), dull), sunUp));
            mat.SetVector("_SunWash", Vector4.Lerp(below, Vector4.Lerp(Lit(SunWash), Lit(DullWash), dull), sunUp));
            Moon("_MoonWasInk", "_MoonWasWash", moonWas);
            Moon("_MoonInk", "_MoonWash", moonShown);

            // The new moon sleeps under a slate wash with the same ink as the other phases. w: the drawing index
            void Moon(string ink, string wash, int which)
            {
                Vector4 pen = Vector4.Lerp(belowInk, C(.20f, .22f, .32f), moonUp);
                pen.w = which;
                mat.SetVector(ink, pen);
                mat.SetVector(wash, Vector4.Lerp(below, which == 0 ? C(.39f, .49f, .74f) : C(.90f, .93f, .97f), moonUp));
            }
        }
    }
}
