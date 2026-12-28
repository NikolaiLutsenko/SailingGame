using SailingGame.AI;
using SailingGame.Career;
using SailingGame.Combat;
using SailingGame.Core;
using SailingGame.MapGen;
using SailingGame.Ocean;
using SailingGame.Ship;
using SailingGame.UI.Toolkit;
using SailingGame.Weather;
using SailingGame.World;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace SailingGame.UI
{
    /// <summary>
    /// The career's ship up close at an island (MECHANICS.md M22.9, #306): keeps her place, course and the time in the
    /// <see cref="CareerState"/>, has the button back to the paper map by the minimap, and brings her back there by itself
    /// at the terrain's edge. Under the map the scene waits for her while she is over its terrain (<see cref="Kept"/>, #326).
    /// Made by ShipSelectWindow.StartVoyage, goes with its scene or its terrain (<see cref="Unload"/>).
    /// </summary>
    public sealed class CareerVoyage : MonoBehaviour
    {
        static CareerVoyage instance;
        /// <summary>This scene is an island of the career, not a battle (also while the paper map lies over it).</summary>
        public static bool Active => instance != null;

        /// <summary>The island's terrain is there and the career's ship is over it: she goes between it and the map with nothing loaded.</summary>
        internal static bool Kept => instance != null && instance.ship != null && instance.ship.Fighting &&
            instance.OffMiddle(instance.PlaceX, instance.PlaceZ) < instance.half;

        /// <summary>From the middle of the window over the world to a place in the scene, along the farther axis, m.</summary>
        float OffMiddle(float x, float z)
        {
            Vector3 middle = IslandMap.Instance != null ? IslandMap.Instance.Offset : Vector3.zero;
            return Mathf.Max(Mathf.Abs(x - middle.x), Mathf.Abs(z - middle.z));
        }

        // the career's place in the scene, m
        float PlaceX => (float)(career.x - middleX);
        float PlaceZ => (float)(career.z - middleZ);

        /// <summary>Further than this from where she was left, she has sailed on the map, m.</summary>
        const float Moved = 1f;

        /// <summary>From the map back into the scene under it: she is as she was left or, sailed on within the terrain, on the
        /// nearest good water to her place there. False: there is none.</summary>
        internal static bool Resume()
        {
            if (!Kept) return false;
            var v = instance;
            var at = v.ship.transform.position;
            float x = v.PlaceX, z = v.PlaceZ;
            if (new Vector2(x - at.x, z - at.z).sqrMagnitude > Moved * Moved)
            {
                if (!IslandMap.Instance.SeaSpot(ref x, ref z, v.hull.Draft)) return false;
                v.Put(x, z);
            }
            v.career.atIsland = true;
            v.held = 0f;
            var ws = WeatherSystem.Instance;
            if (v.career.time - v.weatherAt > 1.0 / 1440.0 && (ws == null || !ws.Fixed))   // time has gone on the map: its weather (#311)
            {
                Debug.Log("[Career] the weather" + SetWeather(v.career));
                v.weatherAt = v.career.time;
            }
            return true;
        }

        /// <summary>Nothing would pop in: the plants and the horizon are those of where she was put.</summary>
        internal static bool Settled
        {
            get
            {
                var flora = IslandMap.Instance != null ? IslandMap.Instance.GetComponent<IslandFlora>() : null;
                return (flora == null || flora.Ready) && FarIslands.Settled;
            }
        }

        /// <summary>The ship set down elsewhere, on her course and with her way; what she left in the water and the air is gone.</summary>
        void Put(float x, float z)
        {
            var place = new Vector3(x, -hull.waterlineY, z);
            Vector3 bow = Quaternion.Euler(0f, career.heading, 0f) * Vector3.forward;
            var turn = Quaternion.LookRotation(bow * hull.bowSign, Vector3.up);
            ship.transform.SetPositionAndRotation(place, turn);
            if (body != null)
            {
                body.position = place;
                body.rotation = turn;
                if (!body.isKinematic)
                {
                    body.linearVelocity = bow * Mathf.Max(career.speed, 0f);
                    body.angularVelocity = Vector3.zero;
                }
            }
            if (ship.Damage != null) ship.Damage.SetHome(place, turn);
            if (ship.TryGetComponent(out ShipCrewOrders crew) && crew.Duty == CrewDuty.Refloat) crew.ResetDuty();   // she is afloat
            if (ship.TryGetComponent(out ShipPennants flags)) flags.Settle();
            if (ship.TryGetComponent(out ShipFire fire)) fire.ClearSmoke();
            foreach (var p in ship.GetComponentsInChildren<ParticleSystem>()) p.Clear(false);
            // their grids begin anew under her
            if (ship.TryGetComponent(out ShipWake wake) && wake.enabled) { wake.enabled = false; wake.enabled = true; }
            if (ship.TryGetComponent(out ShipTrail trail) && trail.enabled) { trail.enabled = false; trail.enabled = true; }
            CannonballSystem.Instance?.ClearAll();
            GunSmoke.Instance?.ClearAll();
            var eye = FindFirstObjectByType<CameraControl.ShipCamera>(FindObjectsInactive.Include);
            if (eye != null) eye.SnapToConfigured();
            FarIslands.Jump();
            Debug.Log($"[Career] put at {x:F0}, {z:F0} in the terrain already loaded");
        }

        /// <summary>She has left the terrain, or is lost: it goes from under the map.</summary>
        internal static void Unload()
        {
            if (instance == null) return;
            var gone = instance;
            instance = null;
            Destroy(gone.gameObject);
            FarIslands.End();
            if (IslandMap.Instance != null) IslandMap.Instance.ClosePlace();
            Debug.Log("[Career] the island's terrain let go");
        }

        /// <summary>The way back is told this far from the terrain's edge, m.</summary>
        const float WarnFrom = 500f;
        /// <summary>A lost ship is looked at this long before the map, s; the pad's △ is held this long.</summary>
        const float LostFor = 6f, HoldFor = 0.6f;

        CareerState career;
        ShipTeam ship;
        ShipHull hull;
        Rigidbody body;
        ShipSails sails;
        double middleX, middleZ;
        double weatherAt;   // the career's time she was last here: the scene keeps its weather meanwhile
        float half, lost, held;
        int frames;
        bool resumed;
        VisualElement box, tip;
        Image icon;
        static Texture2D picture;
        Label label, warning;
        Rect button;

        internal static void Begin(CareerState career, ShipTeam ship, bool resumed)
        {
            var v = new GameObject("Career voyage").AddComponent<CareerVoyage>();
            var st = IslandMap.Instance.settings;
            instance = v;
            v.career = career;
            v.ship = ship;
            v.hull = ship.GetComponent<ShipHull>();
            v.body = ship.GetComponent<Rigidbody>();
            v.sails = ship.GetComponent<ShipSails>();
            v.middleX = WorldTerrain.X(career.Place, st);
            v.middleZ = WorldTerrain.Z(career.Place, st);
            v.half = IslandMap.Instance.Map.size * 0.5f;
            v.resumed = resumed;
            IslandMap.Instance.Follow(ship.transform);
            v.gameObject.AddComponent<SceneZero>().ship = ship.transform;
            v.weatherAt = career.time;
            if (OceanFFT.Instance != null) SeaReach.Begin(career.world, OceanFFT.Instance.windDirection);
            FarIslands.Begin(career.Place, st);
        }

        void OnEnable() => HudRoot.Late(Tick);

        void OnDisable()
        {
            HudRoot.Unlate(Tick);
            button = Rect.zero;
            if (box == null) return;
            box.Show(false);
            tip.Show(false);
            warning.Show(false);
        }

        void Awake() => SceneZero.Moved += Carry;

        void Carry(Vector3 by)
        {
            middleX -= by.x;
            middleZ -= by.z;
        }

        void OnDestroy()
        {
            SceneZero.Moved -= Carry;
            SeaReach.End();
            box?.RemoveFromHierarchy();
            tip?.RemoveFromHierarchy();
            warning?.RemoveFromHierarchy();
            if (instance == this) instance = null;
        }

        /// <summary>The button takes this click: the guns do not fire (mouse px, y up).</summary>
        public static bool Blocks(Vector2 mouseScreen) =>
            instance != null && instance.button.Contains(new Vector2(mouseScreen.x, Screen.height - mouseScreen.y));

        /// <summary>An enemy is about: no leaving to the map.</summary>
        bool Fight
        {
            get
            {
                foreach (var t in ShipTeam.All) if (t != null && t.team != ship.team && t.Fighting) return true;
                return false;
            }
        }

        /// <summary>From the rim of the terrain, m.</summary>
        float ToEdge => half - OffMiddle(ship.transform.position.x, ship.transform.position.z);

        static bool WindowOver => GameMenu.IsOpen || SettingsWindow.IsOpen || StatsWindow.IsOpen || WeatherOverlay.Typing;

        void Update()
        {
            if (career == null || ship == null || BattleSession.Loading) return;
            if (frames < 3)
            {
                // under the loading screen, when her parts have woken: as she was left
                if (++frames == 3 && resumed)
                {
                    if (sails != null) sails.SetNow(career.sails);
                    if (body != null && !body.isKinematic) body.linearVelocity = Bow * career.speed;
                }
                return;
            }
            if (BattleManager.Loading) return;
            Keep(Time.deltaTime);

            if (!ship.Fighting) { if ((lost += Time.deltaTime) > LostFor) ToMap("Корабель втрачено біля острова. На мапі він знову цілий."); return; }
            if (ToEdge <= 0f) { ToMap(""); return; }
            if (WindowOver || Fight) { held = 0f; return; }
            var kb = Keyboard.current;
            var mouse = Mouse.current;
            var pad = PadInput.UsingPad && !PadNav.Active ? PadInput.Pad : null;
            held = pad != null && pad.buttonNorth.isPressed ? held + Time.unscaledDeltaTime : 0f;
            if (held >= HoldFor || (kb != null && kb.nKey.wasPressedThisFrame) ||
                (mouse != null && !PadInput.UsingPad && mouse.leftButton.wasPressedThisFrame && Blocks(mouse.position.ReadValue()))) ToMap("");
        }

        Vector3 Bow
        {
            get
            {
                Vector3 bow = ship.transform.forward * (hull != null ? hull.bowSign : 1f);
                bow.y = 0f;
                return bow.normalized;
            }
        }

        /// <summary>Her place and the time into the career, every frame: a save at any moment has them.</summary>
        void Keep(float seconds)
        {
            Vector3 p = ship.transform.position, bow = Bow;
            career.x = middleX + p.x;
            career.z = middleZ + p.z;
            if (IslandMap.Instance != null && IslandMap.Instance.PlaceNow is WorldPlace now) career.Place = now;   // the window goes with her (#347)
            career.heading = Mathf.Repeat(Mathf.Atan2(bow.x, bow.z) * Mathf.Rad2Deg, 360f);
            weatherAt = career.time += seconds / DayLasts;
            KeepWeather(seconds);
            if (OceanFFT.Instance != null) SeaReach.Tick(middleX, middleZ, OceanFFT.Instance.windDirection, seconds);
            career.sails = sails != null ? sails.Tier : 0;
            career.speed = body != null && !body.isKinematic ? Vector3.Dot(body.linearVelocity, bow) : 0f;
        }

        internal static void ToMap(string say)
        {
            instance.career.atIsland = false;
            bool saved = CareerSaves.Save();
            CareerScreen.ShowMap(say, saved);
        }

        /// <summary>The game menu's «Вийти в головне меню»: saved here, gone on with here. Not saved: to the map, whose menu says so.</summary>
        internal static void ToMainMenu()
        {
            if (CareerSaves.Close())
            {
                QuickStart.CareerPlayed = 0;
                BattleSession.ToMenu(instance.gameObject.scene.buildIndex);
            }
            else ToMap("");
        }

        void Tick()
        {
            if (box == null)
            {
                var layer = HudRoot.Layer(HudLayer.Minimap);
                if (layer == null) return;
                box = Ui.Box(layer, null, "To the map");
                icon = Ui.Picture(box, picture != null ? picture : picture = PaintIcon());
                tip = Ui.Box(layer, new Color(0.05f, 0.06f, 0.08f, 0.85f));
                label = Ui.Text(tip, 14, false, TextAnchor.MiddleCenter);
                warning = Ui.Text(HudRoot.Layer(HudLayer.Center), 24, true, TextAnchor.MiddleCenter);
                warning.Shadow(2f, new Color(0f, 0f, 0f, 0.8f));
            }
            bool shown = career != null && ship != null && !BattleManager.Loading && !BattleSession.Loading && !WindowOver;
            box.Show(shown);
            float edge = shown ? ToEdge : WarnFrom;
            warning.Show(edge < WarnFrom);
            if (!shown) { button = Rect.zero; tip.Show(false); return; }
            // a small icon under the minimap's right corner; the minimap hidden (M) — in the screen's; what it does — told under the mouse
            float u = Mathf.Max(1f, Screen.height / 1080f), size = Mathf.Round(26f * u), inset = Mathf.Round(4f * u);
            var map = BattleMinimap.ScreenRect;
            button = map.width > 0f ? new Rect(map.xMax + 3f - size, map.yMax + 8f, size, size) : new Rect(Screen.width - 12f - size, 12f, size, size);
            bool can = !Fight, pad = PadInput.UsingPad;
            var mouse = Mouse.current;
            bool over = mouse != null && !pad && Blocks(mouse.position.ReadValue());
            box.Place(button);
            box.Fill(new Color(0.05f, 0.06f, 0.08f, over ? 0.85f : 0.45f));
            icon.Place(inset, inset, size - 2f * inset, size - 2f * inset);
            icon.Tint(!can ? new Color(1f, 1f, 1f, 0.25f) : over || held > 0f ? new Color(1f, 0.8f, 0.36f) : new Color(1f, 1f, 1f, 0.8f));
            bool told = over || held > 0f;
            tip.Show(told);
            if (told)
            {
                string text = !can ? "На мапу не можна: поруч ворог" : pad ? "На мапу (△ тримати)" : "На мапу (N)";
                int px = Mathf.RoundToInt(14f * u);
                float w = Mathf.Round(Ui.TextWidth(text, px, false) + 16f * u);
                tip.Place(button.x - 4f - w, button.y, w, size);
                label.Size(px);
                label.Place(0f, 0f, w, size);
                label.Set(text, new Color(1f, 1f, 1f, 0.95f));
            }
            if (edge >= WarnFrom) return;
            warning.Size(Mathf.RoundToInt(24f * u));
            warning.Place(0f, Mathf.Round(Screen.height * 0.16f), Screen.width, Mathf.Round(36f * u));
            warning.Set(HudText.Num("Вихід у відкрите море: на мапу за ", Mathf.CeilToInt(Mathf.Max(0f, edge) / 10f) * 10, " м").text, new Color(1f, 0.85f, 0.4f));
        }

        // ------------------------------------------------------------------ the weather there

        static WeatherBiome caribbean;

        /// <summary>The game has no Caribbean of its own yet: the temperate sea under the sun of 16° north.</summary>
        internal static WeatherBiome Caribbean(WeatherDatabase db)
        {
            if (caribbean != null) return caribbean;
            var like = System.Array.Find(db.biomes, b => b != null && b.name == "Temperate");
            if (like == null) return null;
            caribbean = Instantiate(like);
            caribbean.name = caribbean.displayName = "Caribbean";
            caribbean.latitude = 16f;
            caribbean.nights = caribbean.stormyNights = true;
            caribbean.hideFlags = HideFlags.DontSave;
            return caribbean;
        }

        /// <summary>A day of the career close up, s at ×1 (#328, the user: an hour; she makes as many miles a day as on the map, <see cref="CareerMap"/>).</summary>
        internal static float DayLasts = 3600f;
        /// <summary>One kind of rain or fog goes over into another in this long, s of the game.</summary>
        const float FallTurns = 40f;
        /// <summary>The weather's numbers are worked out anew this often, s; the sun moves every frame.</summary>
        const float WeatherEvery = 0.25f;
        float worked;
        bool followed;

        /// <summary>F11: the weather fixed by hand goes by the clock again, from what it is there now.</summary>
        internal static void FreeWeather()
        {
            if (instance == null || instance.career == null) return;
            Debug.Log("[Career] the weather let go" + SetWeather(instance.career));
        }

        /// <summary>The weather goes on with the career's clock (M17.19), a battle or not; changed in F11, it is left alone.</summary>
        internal static bool SweepStill;   // PerfSweep: the weather and the sun stand

        void KeepWeather(float seconds)
        {
            if (SweepStill) return;
            var ws = WeatherSystem.Instance;
            if (ws == null || seconds <= 0f) return;
            RainEffect rain = RainEffect.Instance;
            FogEffect fog = FogEffect.Instance;
            if (!ws.Following)
            {
                if (!followed) return;
                followed = false;
                if (rain != null) rain.Put(rain.mode, rain.force);
                if (fog != null) fog.turn = 2f;
                return;
            }
            followed = true;
            ws.FollowSun((float)career.Hour);
            if (Time.unscaledTime - worked >= WeatherEvery)
            {
                worked = Time.unscaledTime;
                now = career.Climate;
                ws.Follow(Numbers(career, now, ws.database, ws.Selection.biome, out var numbers), numbers);
            }
            if (rain != null) rain.Step(PrecipitationRules.Rain(now.fall, ws.Selection.biome), now.force, seconds / FallTurns);
            if (fog != null)
            {
                fog.level = PrecipitationRules.Fog(now.fall);
                fog.force = Mathf.MoveTowards(fog.force, now.force, seconds / FallTurns);
                fog.turn = FallTurns / Mathf.Max(Time.timeScale, 0.1f);
            }
        }
        CareerClimate now;

        static WeatherSelection Numbers(CareerState career, in CareerClimate now, WeatherDatabase db, WeatherBiome biome, out WeatherSnapshot numbers)
        {
            var sel = WeatherResolver.Between(db, biome, now.windFrom + 180f, now.windSpeed, now.clouds, (float)career.Hour, out numbers);
            numbers.moon = career.Moon;
            numbers.clouds.cellSize = CloudCells;
            return sel;
        }

        /// <summary>One for every weather of the career, m: another size lays the clouds out anew, they would slide over the sky.</summary>
        const float CloudCells = 2200f;

        /// <summary>The career's weather and hour into the scene, at once (M22.11); what it is, for the log.</summary>
        internal static string SetWeather(CareerState career)
        {
            var ws = WeatherSystem.Instance;
            if (ws == null || ws.database == null) return "";
            var biome = Caribbean(ws.database);
            if (biome == null) return "";
            var now = career.Climate;
            var sel = Numbers(career, now, ws.database, biome, out var numbers);
            // the clouds' and the fog's own places: the same all day, so also after a load
            ws.Begin(1 + ((career.world.seed ^ career.Day * 7919) & 0x7FFFFF), sel, numbers);
            if (instance != null) instance.now = now;
            if (RainEffect.Instance != null) RainEffect.Instance.Put(PrecipitationRules.Rain(now.fall, biome), now.force);
            if (FogEffect.Instance != null)
            {
                FogEffect.Instance.level = PrecipitationRules.Fog(now.fall);
                FogEffect.Instance.force = now.force;
                FogEffect.Instance.Settle();
            }
            return System.FormattableString.Invariant($", career day {career.time + 1:F2}: {sel}, clouds {now.clouds:F1}, {now.fall} ×{now.force:F2}, moon {numbers.moon:F2}");
        }

        // ------------------------------------------------------------------ the button's picture

        /// <summary>A folded map in outline, white; painted once.</summary>
        static Texture2D PaintIcon()
        {
            const int n = 64, ss = 4;
            const float line = 0.045f;
            var px = new Color32[n * n];
            for (int j = 0; j < n; j++)
                for (int i = 0; i < n; i++)
                {
                    int hit = 0;
                    for (int q = 0; q < ss * ss; q++)
                    {
                        float x = (i + (q % ss + 0.5f) / ss) / n, y = (j + (q / ss + 0.5f) / ss) / n;
                        float f = (x - 0.08f) / 0.28f, fold = Mathf.PingPong(f, 1f);   // three leaves, up and down by turns
                        if (x < 0.08f - line || x > 0.92f + line) continue;
                        float low = 0.12f + 0.12f * fold, high = low + 0.64f, near = Mathf.Abs(f - Mathf.Round(f)) * 0.28f;
                        if (y < low - line || y > high + line) continue;
                        if (near < line || y < low + line || y > high - line) hit++;
                    }
                    px[j * n + i] = new Color32(255, 255, 255, (byte)(255 * hit / (ss * ss)));
                }
            var t = new Texture2D(n, n, TextureFormat.RGBA32, true) { name = "To the map", hideFlags = HideFlags.DontSave, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, ignoreMipmapLimit = true };
            t.SetPixels32(px);
            t.Apply(true, true);
            return t;
        }
    }
}
