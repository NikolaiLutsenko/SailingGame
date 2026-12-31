using System.Collections.Generic;
using SailingGame.AI;
using SailingGame.CameraControl;
using SailingGame.Combat;
using SailingGame.Core;
using SailingGame.Ship;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// F11 → "Бій" (#117): the combat's knobs (CombatTune) with their presets on the left, and beside them how many hits
    /// each part of the player's ship and of the enemy in focus still takes (HitForecast). MECHANICS.md M17.18.
    /// </summary>
    public sealed class CombatOverlay
    {
        public const float PageWidth = 1340f;   // the whole F11 window with this page: left of the check's chat at 1920

        const float Lh = 22f, LabelW = 190f, ValueW = 150f, ResetW = 30f, Gap = 24f, LeftW = 540f;
        static readonly Color Gold = new Color(1f, 0.85f, 0.45f), Dim = new Color(0.55f, 0.6f, 0.66f),
                              Mine = new Color(0.55f, 0.85f, 1f), Hers = new Color(1f, 0.6f, 0.5f), Panel = new Color(0.10f, 0.11f, 0.14f, 1f);
        static readonly string[] ShotNames = { "Ядро", "Книпель", "Картеч" };

        GUIStyle text, bold, right, button, field;
        AmmoKind shot = AmmoKind.Round;
        string presetName = "";
        bool ownDistance;
        float distance = 200f;

        ShipDamage me, foe;
        ShipCamera cam;
        readonly List<HitForecast.Row> myRows = new List<HitForecast.Row>(), foeRows = new List<HitForecast.Row>();
        float nextForecast;

        static float lastEdit = -10f;
        static bool toRecord;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void Follow()
        {
            CombatTune.Changed -= OnChanged;
            CombatTune.Changed += OnChanged;
        }
        static void OnChanged() { lastEdit = Time.unscaledTime; toRecord = true; }

        /// <summary>Every frame, open or not: the battle's record is marked once the knobs have been still for half a second.</summary>
        public static void Tick()
        {
            if (!toRecord || Time.unscaledTime - lastEdit < 0.5f) return;
            toRecord = false;
            string now = CombatTune.Describe();
            Debug.Log($"[Tune] combat knobs{(CombatTune.PresetName.Length > 0 ? $" (preset \"{CombatTune.PresetName}\")" : "")}: {(now.Length > 0 ? now : "all x1")}");
            BattleRecorder.Instance?.TuneEdited();
        }

        /// <summary>The page from (x, y); <paramref name="scrolled"/>: how far its scroll view is down (the reckoning stays in sight).</summary>
        public float Draw(float x, float y, float width, float scrolled)
        {
            if (text == null)
            {
                text = new GUIStyle(GUI.skin.label) { fontSize = 13, wordWrap = false, alignment = TextAnchor.MiddleLeft, padding = new RectOffset(0, 0, 0, 0) };
                bold = new GUIStyle(text) { fontStyle = FontStyle.Bold };
                right = new GUIStyle(text) { alignment = TextAnchor.MiddleRight };
                button = new GUIStyle(GUI.skin.button) { fontSize = 13, padding = new RectOffset(6, 6, 2, 2) };
                field = new GUIStyle(GUI.skin.textField) { fontSize = 13, alignment = TextAnchor.MiddleLeft };
            }
            if (Event.current.type == EventType.Layout || Time.unscaledTime >= nextForecast) Refresh();

            float bottom = DrawKnobs(x, y, LeftW);
            float side = DrawForecast(x + LeftW + Gap, y + scrolled, width - LeftW - Gap);
            return Mathf.Max(bottom, side - scrolled);
        }

        // ------------------------------------------------------------------ knobs

        float DrawKnobs(float x, float y, float w)
        {
            DrawPresets(x, ref y, w);
            var cannons = me != null ? me.GetComponent<ShipCannons>() : null;
            var helm = me != null ? me.GetComponent<ShipHelmControl>() : null;
            var orders = me != null ? me.GetComponent<ShipCrewOrders>() : null;
            var ammo = Shot(cannons);
            int k = (int)shot;

            Section(x, ref y, w, "Міцність (число — мій корабель)");
            Slider(x, ref y, w, "Броня борту", Knob.ArmourSide, me != null ? $"{me.ArmourMax(ShipDamage.HullPart.Port):F0} HP" : "");
            Slider(x, ref y, w, "Броня носа", Knob.ArmourBow, me != null ? $"{me.ArmourMax(ShipDamage.HullPart.Bow):F0} HP" : "");
            Slider(x, ref y, w, "Броня корми", Knob.ArmourStern, me != null ? $"{me.ArmourMax(ShipDamage.HullPart.Stern):F0} HP" : "");
            Slider(x, ref y, w, "Структура", Knob.Structure, me != null ? $"{me.StructureMax:F0} HP" : "");
            Slider(x, ref y, w, "Щогли й реї", Knob.Spars, me != null ? $"{me.sectionHP * CombatTune.Get(Knob.Spars):F0} HP" : "");
            Slider(x, ref y, w, "Вітрила", Knob.Canvas);
            Slider(x, ref y, w, "Гармати", Knob.Guns);
            Slider(x, ref y, w, "Стерно", Knob.Rudder);

            Section(x, ref y, w, "Дамаг");
            Switch(x, y, w * 0.5f, "Без шкоди (нікому й нічим)", Knob.Harm, true);
            Switch(x + w * 0.5f, y, w * 0.5f, "Вибух порохового погреба", Knob.Magazine, false);
            y += Lh + 2f;
            Slider(x, ref y, w, "Увесь", Knob.Damage);
            Slider(x, ref y, w, "По екіпажу", Knob.CrewKills);
            Slider(x, ref y, w, "У структуру крізь броню", Knob.Through, $"{ShipDamage.ThroughShare * 100f:F0}%");
            Slider(x, ref y, w, "Шанс пожежі", Knob.FireChance);
            Slider(x, ref y, w, "Таран", Knob.Ram);
            Slider(x, ref y, w, "Швидкість підтоплення", Knob.Flood);

            Section(x, ref y, w, "Снаряд");
            DrawShots(x, ref y, w);
            Slider(x, ref y, w, "Дамаг", Knob.RoundDamage + k);
            Slider(x, ref y, w, "Дальність пострілу", Knob.RoundRange + k, ammo != null ? $"{ammo.LevelReach:F0} м" : "");
            Slider(x, ref y, w, "Сила падіння шкоди", Knob.RoundFall + k);
            Slider(x, ref y, w, "Розтяг кривої шкоди", Knob.RoundStretch + k);
            Slider(x, ref y, w, "Розкид", Knob.RoundSpread + k, ammo != null ? $"Ø{ammo.SpreadCircle(distance):F1} м" : "");
            Slider(x, ref y, w, "Ріст розкиду далі", Knob.RoundSpreadGrowth + k, ammo != null ? $"з {ammo.effectiveShare * ammo.spreadRange:F0} м" : "");
            if (ammo != null) DrawCurve(x, ref y, w, ammo);

            Section(x, ref y, w, "Зведення");
            Slider(x, ref y, w, "Час зведення", Knob.ConvergeTime, cannons != null ? $"{cannons.convergeTime * CombatTune.Get(Knob.ConvergeTime):F1} с" : "");
            Slider(x, ref y, w, "Втрата від руху прицілу", Knob.AimLoss);
            Slider(x, ref y, w, "Рух прицілу без втрати", Knob.AimFreeRate, cannons != null ? $"{cannons.bloomRateAllowed * CombatTune.Get(Knob.AimFreeRate):F1}°/с" : "");
            Slider(x, ref y, w, "Розкид незведеного борту", Knob.Unconverged, cannons != null ? $"до ×{cannons.SpreadScaleAt(1f):F1}" : "");

            Section(x, ref y, w, "Швидкість процесів (×2 — удвічі швидше)");
            Slider(x, ref y, w, "Перезарядка", Knob.Reload, cannons != null && ammo != null ? $"{cannons.ReloadTime * ammo.reloadMultiplier:F1} с" : "");
            Slider(x, ref y, w, "Ремонт", Knob.Repair);
            Slider(x, ref y, w, "Помпи й латання", Knob.Pumps);
            Slider(x, ref y, w, "Гасіння пожежі", Knob.FireFight);
            Slider(x, ref y, w, "Зняття з мілини", Knob.Refloat, orders != null ? $"{orders.RefloatTime:F0} с" : "");
            Slider(x, ref y, w, "Вітрила й реї", Knob.SailWork);
            Slider(x, ref y, w, "Перекладання стерна", Knob.Helm, helm != null ? $"{helm.RudderTime:F1} с" : "");
            Slider(x, ref y, w, "Стерно до центру", Knob.HelmEase, helm != null ? $"{helm.RudderEaseTime(helm.Speed):F1} с" : "");
            Slider(x, ref y, w, "До центру: вплив ходу", Knob.HelmEaseWay);

            Section(x, ref y, w, "Хід і поворот");
            Slider(x, ref y, w, "Стиснення часу", Knob.Pace, helm != null && helm.polar != null ? $"{helm.polar.gameSpeedMultiplier * CombatTune.Get(Knob.Pace):F1} від справжнього" : "");
            Slider(x, ref y, w, "Швидкість", Knob.Speed);
            Slider(x, ref y, w, "Розгін і гальмування", Knob.Acceleration);
            Slider(x, ref y, w, "Радіус повороту", Knob.TurnRadius, helm != null ? $"{helm.TurnRadius:F0} м зараз" : "");
            Slider(x, ref y, w, "Межа швидкості повороту", Knob.TurnRate, helm != null ? $"{helm.TurnRateNow:F1}°/с зараз" : "");
            Slider(x, ref y, w, "Інерція повороту", Knob.TurnInertia, helm != null ? $"{1f / helm.SwingGain(helm.Speed):F1} с зараз" : "");
            Slider(x, ref y, w, "Точка обертання", Knob.Pivot, helm != null ? $"{helm.PivotAhead:F0} м до носа" : "");
            Section(x, ref y, w, "Вітрила гравця: найгостріший кут до вітру");
            Slider(x, ref y, w, "Косі", Knob.ForeAftAngle, $"від {SailingGame.Wind.SailPolar.ForeAftFrom * CombatTune.Get(Knob.ForeAftAngle):F0}°");
            Slider(x, ref y, w, "Прямі", Knob.SquareAngle, $"від {SailingGame.Wind.SailPolar.SquareFrom * CombatTune.Get(Knob.SquareAngle):F0}°");
            Slider(x, ref y, w, "Прямі бушприта", Knob.SpritAngle, $"від {SailingGame.Wind.SailPolar.SpritFrom * CombatTune.Get(Knob.SpritAngle):F0}°");
            Slider(x, ref y, w, "Задня тяга прямих", Knob.SternWay);
            Slider(x, ref y, w, "Відвал носа без ходу", Knob.LeeFall, $"{RealSea.LeeFall * CombatTune.Get(Knob.LeeFall):F1}°/с");
            return y;
        }

        void DrawPresets(float x, ref float y, float w)
        {
            Section(x, ref y, w, CombatTune.IsDefault ? "Пресети · усе ×1" : CombatTune.PresetName.Length > 0 ? $"Пресети · {CombatTune.PresetName}" : "Пресети · змінено вручну");
            const float saveW = 90f, resetW = 130f;
            presetName = GUI.TextField(new Rect(x, y, w - saveW - resetW - 12f, Lh), presetName, 40, field);
            bool named = presetName.Trim().Length > 0;
            GUI.enabled = named;
            if (PadNav.Button(new Rect(x + w - saveW - resetW - 6f, y, saveW, Lh), "Зберегти", button) && named)
            {
                CombatTune.Save(presetName);
                GUIUtility.keyboardControl = 0;
            }
            GUI.enabled = true;
            if (PadNav.Button(new Rect(x + w - resetW, y, resetW, Lh), "Скинути все до ×1", button)) CombatTune.Reset();
            y += Lh + 4f;

            CombatTune.Preset load = null, drop = null;
            const float loadW = 100f, dropW = 30f, startW = 200f;
            foreach (var p in CombatTune.Presets)
            {
                Label(new Rect(x, y, w - loadW - dropW - startW - 18f, Lh), p.name, p.name == CombatTune.PresetName ? bold : text, p.name == CombatTune.PresetName ? Gold : Color.white);
                GUI.color = Color.white;
                bool starts = CombatTune.StartWith == p.name;
                bool now = PadNav.Toggle(new Rect(x + w - loadW - dropW - startW - 12f, y, startW, Lh), starts, "Запускати з цим пресетом", GUI.skin.toggle);
                if (now != starts) CombatTune.StartWith = now ? p.name : "";
                if (PadNav.Button(new Rect(x + w - loadW - dropW - 6f, y, loadW, Lh), "Завантажити", button)) load = p;
                if (PadNav.Button(new Rect(x + w - dropW, y, dropW, Lh), new GUIContent(HudIcons.Trash, "Видалити"), button)) drop = p;
                y += Lh + 2f;
            }
            if (load != null) { CombatTune.Load(load); presetName = load.name; }
            if (drop != null) CombatTune.Delete(drop);
        }

        void DrawShots(float x, ref float y, float w)
        {
            float bw = (w - 8f) / 3f;
            for (int i = 0; i < 3; i++)
            {
                GUI.color = (int)shot == i ? Gold : Color.white;
                if (PadNav.Button(new Rect(x + i * (bw + 4f), y, bw, Lh), ShotNames[i], button) && (int)shot != i) { shot = (AmmoKind)i; nextForecast = 0f; }
            }
            GUI.color = Color.white;
            y += Lh + 4f;
        }

        /// <summary>A switch of the presets; <paramref name="ticksOff"/>: a tick means it is off.</summary>
        void Switch(float x, float y, float w, string name, Knob knob, bool ticksOff)
        {
            bool on = CombatTune.On(knob), tick = on != ticksOff;
            GUI.color = on ? Color.white : Gold;
            bool now = PadNav.Toggle(new Rect(x, y, w - 6f, Lh), tick, name, GUI.skin.toggle);
            GUI.color = Color.white;
            if (now != tick) CombatTune.Set(knob, now != ticksOff ? 1f : 0f);
        }

        /// <summary>One knob: ×1 in the middle of the track, steps of 0.05, a button back to ×1.</summary>
        void Slider(float x, ref float y, float w, string name, Knob knob, string real = "")
        {
            float v = CombatTune.Raw(knob), min = CombatTune.Min(knob), max = CombatTune.Max(knob);
            Label(new Rect(x, y, LabelW, Lh), name, text, v == 1f ? Dim : Color.white);
            Label(new Rect(x + w - ValueW - ResetW, y, ValueW, Lh), real.Length > 0 ? $"×{v:0.##} · {real}" : $"×{v:0.##}", text, v == 1f ? Color.white : Gold);
            GUI.color = Color.white;
            float at = v <= 1f ? 0.5f * Mathf.InverseLerp(min, 1f, v) : 0.5f + 0.5f * Mathf.InverseLerp(1f, max, v);
            float now = PadNav.Slider(new Rect(x + LabelW, y + Lh * 0.3f, w - LabelW - ValueW - ResetW - 8f, Lh), at, 0f, 1f);
            if (Mathf.Abs(now - at) > 1e-4f)
            {
                float next = now <= 0.5f ? Mathf.Lerp(min, 1f, now * 2f) : Mathf.Lerp(1f, max, now * 2f - 1f);
                next = Mathf.Abs(now - 0.5f) < 0.015f ? 1f : Mathf.Clamp(Mathf.Round(next * 20f) / 20f, min, max);
                CombatTune.Set(knob, next);
                nextForecast = 0f;
            }
            if (v != 1f && PadNav.Button(new Rect(x + w - ResetW, y, ResetW, Lh - 2f), "×1", button)) { CombatTune.Set(knob, 1f); nextForecast = 0f; }
            y += Lh + 2f;
        }

        /// <summary>Damage by the distance flown: the balance (dim), with the knobs (gold), the distance reckoned with (a line).</summary>
        void DrawCurve(float x, ref float y, float w, AmmoType ammo)
        {
            const float high = 90f, foot = 18f;
            float reach = Mathf.Max(ammo.LevelReach, 100f), tune = AmmoType.DamageTune(ammo.kind);
            var box = new Rect(x, y + 2f, w, high);
            Fill(box, Panel);
            float top = 1f;
            const int steps = 110;
            for (int i = 0; i <= steps; i++) top = Mathf.Max(top, ammo.DistanceForce(reach * i / steps) * tune);
            top *= 1.05f;
            Curve(box, steps, i => ammo.DistanceForcePlain(reach * i / steps) / top, Dim);
            Curve(box, steps, i => ammo.DistanceForce(reach * i / steps) * tune / top, Gold);
            if (distance <= reach) Fill(new Rect(box.x + box.width * distance / reach, box.y, 1f, high), Hers);
            Label(new Rect(x, box.yMax, w * 0.7f, foot), $"шкода за відстанню · на {distance:F0} м: ×{ammo.DistanceForce(distance) * tune:F2}", text, Dim);
            Label(new Rect(x + w - 80f, box.yMax, 80f, foot), $"{reach:F0} м", right, Dim);
            y = box.yMax + foot + 4f;
        }

        static void Curve(Rect box, int steps, System.Func<int, float> at, Color c)
        {
            float step = box.width / steps, was = box.yMax - at(0) * box.height;
            for (int i = 1; i <= steps; i++)
            {
                float now = box.yMax - at(i) * box.height;
                Fill(new Rect(box.x + (i - 1) * step, Mathf.Min(was, now), step + 0.5f, Mathf.Max(Mathf.Abs(now - was), 2f)), c);
                was = now;
            }
        }

        // ------------------------------------------------------------------ how many hits

        void Refresh()
        {
            if (Time.unscaledTime < nextForecast) return;
            nextForecast = Time.unscaledTime + 0.25f;
            if (cam == null && Camera.main != null) Camera.main.TryGetComponent(out cam);
            me = cam != null && cam.Target != null ? cam.Target.GetComponent<ShipDamage>() : null;
            foe = cam != null && cam.PickedEnemy != null ? cam.PickedEnemy.GetComponent<ShipDamage>() : null;
            if (!ownDistance && me != null && foe != null)
            {
                Vector3 to = foe.transform.position - me.transform.position;
                to.y = 0f;
                distance = Mathf.Max(to.magnitude, 1f);
            }
            var ammo = Shot(me != null ? me.GetComponent<ShipCannons>() : null);
            HitForecast.For(me, ammo, distance, foe != null ? foe.transform : null, myRows);
            HitForecast.For(foe, ammo, distance, me != null ? me.transform : null, foeRows);
        }

        AmmoType Shot(ShipCannons cannons) => cannons != null ? cannons.Ammo((int)shot) : null;

        float DrawForecast(float x, float y, float w)
        {
            Section(x, ref y, w, "Скільки влучань витримає");
            if (me == null)
            {
                Label(new Rect(x, y, w, Lh), "Розрахунок буде доступний у бою.", text, Dim);
                return y + Lh;
            }
            DrawShots(x, ref y, w);
            bool own = PadNav.Toggle(new Rect(x, y, 130f, Lh), ownDistance, "Своя відстань", GUI.skin.toggle);
            if (own != ownDistance) { ownDistance = own; nextForecast = 0f; }
            if (ownDistance || foe == null)
            {
                float d = PadNav.Slider(new Rect(x + 140f, y + Lh * 0.3f, w - 220f, Lh), distance, 10f, 800f);
                if (Mathf.Abs(d - distance) > 0.5f) { ownDistance = true; distance = Mathf.Round(d / 10f) * 10f; nextForecast = 0f; }
            }
            Label(new Rect(x + w - 70f, y, 70f, Lh), $"{distance:F0} м", right, Color.white);
            y += Lh + 2f;

            var ammo = Shot(me.GetComponent<ShipCannons>());
            if (ammo != null && distance > ammo.LevelReach)
            {
                Label(new Rect(x, y, w, Lh), $"Далі за дальність снаряда ({ammo.LevelReach:F0} м)", text, Hers);
                y += Lh;
            }

            if (!CombatTune.On(Knob.Harm))
            {
                Label(new Rect(x, y, w, Lh), "Увімкнено «Без шкоди»: зараз влучання нічого не знімають", text, Hers);
                y += Lh;
            }

            const float nameW = 178f;
            float colW = (w - nameW) / 2f;
            Label(new Rect(x + nameW, y, colW, Lh), $"Я ({me.name})", bold, Mine);
            Label(new Rect(x + nameW + colW, y, colW, Lh), foe != null ? $"Ворог ({foe.name})" : "Ворог: вибери ціль", bold, foe != null ? Hers : Dim);
            y += Lh;
            // A broadside's balls: mine go into the enemy, the enemy's into me
            float myBalls = Balls(me, ammo), foeBalls = Balls(foe, ammo);
            int rows = Mathf.Max(myRows.Count, foeRows.Count);
            // Ships with another number of masts: hers are matched by the row's name, not by its place
            for (int i = 0; i < rows; i++)
            {
                if (i >= myRows.Count) break;
                var r = myRows[i];
                if ((i & 1) == 0) Fill(new Rect(x - 4f, y, w + 8f, Lh), Panel);
                Label(new Rect(x, y, nameW, Lh), r.name, text, Color.white);
                Cell(new Rect(x + nameW, y, colW, Lh), r, foeBalls, Mine);
                if (TryFind(foeRows, r.name, out var f)) Cell(new Rect(x + nameW + colW, y, colW, Lh), f, myBalls, Hers);
                y += Lh;
            }
            foreach (var f in foeRows)
            {
                if (TryFind(myRows, f.name, out _)) continue;
                Label(new Rect(x, y, nameW, Lh), f.name, text, Color.white);
                Cell(new Rect(x + nameW + colW, y, colW, Lh), f, myBalls, Hers);
                y += Lh;
            }
            y += 4f;
            foreach (var line in Notes) { Label(new Rect(x, y, w, Lh - 4f), line, text, Dim); y += Lh - 4f; }
            return y;
        }

        static readonly string[] Notes =
        {
            "Влучань лишилось / з цілого · ≈ залпів усім бортом · % влучань зведеного борту.",
            "Кожне влучання прямо, без рикошетів, хвиль і помилок прицілу: у бою піде більше.",
            "Кольоровий борт повернутий до супротивника. Картеч — окремими кулями (9 на гармату).",
            "На нулі щогла падає у ~95% випадків, верхівка може зламатись раніше.",
        };

        static bool TryFind(List<HitForecast.Row> rows, string name, out HitForecast.Row row)
        {
            foreach (var r in rows) if (r.name == name) { row = r; return true; }
            row = default;
            return false;
        }

        static float Balls(ShipDamage d, AmmoType ammo)
        {
            if (d == null || ammo == null || !d.TryGetComponent(out ShipCannons c)) return 0f;
            return Mathf.Max(c.FirableCount(Broadside.Port), c.FirableCount(Broadside.Starboard)) * ammo.pellets;
        }

        void Cell(Rect r, in HitForecast.Row row, float balls, Color facing)
        {
            if (float.IsInfinity(row.full)) { Label(r, "—", text, Dim); return; }
            string s = $"{row.left:F0} / {row.full:F0}";
            if (row.left <= 0f) s += row.note == "збита" ? " · збита" : " · 0";
            else if (row.share > 0f)
            {
                float salvos = balls > 0f ? row.left / (balls * row.share) : 0f;
                if (salvos > 0f) s += salvos < 100f ? $" · ≈{salvos:0.#} зал." : " · >100 зал.";
                s += $" · {row.share * 100f:F0}%";
            }
            Label(r, s, text, row.left <= 0f ? Dim : row.facing ? facing : Color.white);
        }

        // ------------------------------------------------------------------ drawing

        void Section(float x, ref float y, float width, string name)
        {
            y += 4f;
            Label(new Rect(x, y, width, Lh), name, bold, Gold);
            y += Lh;
        }

        static void Label(Rect r, string s, GUIStyle style, Color c)
        {
            GUI.color = c;
            GUI.Label(r, s, style);
            GUI.color = Color.white;
        }

        static void Fill(Rect r, Color c)
        {
            GUI.color = c;
            GUI.DrawTexture(r, HudIcons.White);
            GUI.color = Color.white;
        }
    }
}
