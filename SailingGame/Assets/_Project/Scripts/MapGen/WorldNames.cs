using System;
using System.Collections.Generic;
using SailingGame.Ship;

namespace SailingGame.MapGen
{
    /// <summary>
    /// Names of the career world (MECHANICS.md M22): invented, in Ukrainian, in the manner of the nation whose ports
    /// are nearest. A name is never used twice in a world and stays when a port changes hands.
    /// </summary>
    static class WorldNames
    {
        class Tongue { public string[] ports, islands, groups; }

        static readonly Dictionary<Nation, Tongue> Tongues = new Dictionary<Nation, Tongue>
        {
            [Nation.Spain] = new Tongue
            {
                ports = L("Сан-Тельмо,Пуерто-Альмендро,Санта-Ірена,Вілья-Сомбра,Пуерто-Кальма,Сан-Лоренсіо,Торре-Бланка"),
                islands = L("Ісла-Верде,Кабесуда,Ла-Перла,Тортухілья,Мадругада,Ла-Еспада,Санта-Лусена,Пальмарес,Соледад,Гавіота,Ла-Корона,Сан-Бріхо,Ескондіда,Ла-Сірена,Камарон,Наранхос,Ла-Вела,Монтесоль,Пелікано,Ла-Кампана,Есмеральда,Ріскаль"),
                groups = L("Лас-Естрельяс,Лос-Ерманос,Лас-Пальмітас,Лос-Вієнтос,Лас-Гарсас"),
            },
            [Nation.England] = new Tongue
            {
                ports = L("Форт-Рок,Порт-Гантлі,Кінгсгейвен,Сент-Олбріс,Вайтклей,Порт-Меріден,Олдбридж"),
                islands = L("Грейхілл,Лонг-Кей,Фокслі,Сент-Едвін,Галлз-Рест,Вестмур,Блекторн,Гемптон-Кей,Мейплтон,Рейвенскей,Оттер-Айл,Сторм-Гед,Брайтвотер,Шелкей,Гарроу,Дрейквуд,Тістл,Лоукей,Кресвелл,Бікон-Гілл,Пембрі,Сендклей"),
                groups = L("Острови Гарленда,Сестри Вінтер,Острови Мортон,Ківі-Кейс,Острови Фервезер"),
            },
            [Nation.France] = new Tongue
            {
                ports = L("Пор-Ройяль-де-Мер,Сен-Аврель,Фор-Лорен,Бельрив,Пор-Мірабо,Сент-Елоді,Шатоблан"),
                islands = L("Гранд-Коть,Сен-Мартель,Ла-Дезірель,Бель-Анс,Маренвіль,Іль-о-Шевр,Ла-Турмаліна,Монблер,Петіт-Рош,Сент-Одет,Лявандьєр,Коралін,Ла-Фалез,Ремуль,Вер-Мон,Іль-Перду,Ла-Бруйяр,Кап-Дорен,Сен-Жюст,Мінуї,Ла-Муетт,Обрі"),
                groups = L("Ле-Сен-Венсан,Іль-дю-Руа,Ле-Коральєр,Іль-де-Брюм,Ле-Сет-Фрер"),
            },
            // this one in plain words only (the user, 2026-12-23): no surnames, saints, empire or real places
            [Nation.Russia] = new Tongue
            {
                ports = L("Кам'яна Гавань,Східний Форт,Тиха Пристань,Соснова Бухта,Білий Мис,Нова Пристань,Глибока Гавань"),
                islands = L("Гранітний,Кедровий,Лебединий,Сторожовий,Орлиний,Туманний,Маячний,Вітряний,Довгий,Чаїний,Скелястий,Вовчий,Сосновий,Крутий,Рибальський,Підкова,Самотній,Срібний,Штормовий,Зелений,Ведмежий,Піщаний"),
                groups = L("Вітряні острови,Кам'яні острови,Далекі острови,Штурманські острови,Чаїні острови"),
            },
            [Nation.USA] = new Tongue
            {
                ports = L("Порт-Ліберті,Нью-Гартфілд,Форт-Франклін,Провіденс-Бей,Адамсвілл,Порт-Конкорд,Нью-Салем"),
                islands = L("Ігл-Рок,Гікорі,Індепенденс,Коппер-Кей,Брукфілд,Патріот,Літтл-Мейн,Сідар-Айл,Вейлерс-Рест,Джефферс,Пайн-Кей,Лантерн,Гудспід,Нантік,Вілмінгтон-Рок,Бостік,Сагамор,Трейдерс-Кей,Кінкейд,Медоу-Айл,Олд-Гікс,Редвуд"),
                groups = L("Острови Конгресу,Тринадцять Сестер,Острови Свободи,Острови Декейтера,Вейлерські острови"),
            },
            [Nation.Netherlands] = new Tongue
            {
                ports = L("Віллемсгавен,Ньїв-Дельфт,Форт-Оранье,Зеєбург,Маріндам,Ауд-Горн,Кастелвейк"),
                islands = L("Гроте-Ейланд,Зандберг,Схілдпад,Ньїв-Тессел,Роденбург,Меєвен,Влігенд,Корендейк,Синт-Барт,Ватерланд,Пеліканейланд,Бринкгорст,Зоутвейк,Дріберген,Клейн-Бонаре,Стормвейк,Гаудкуст,Анкервен,Ворендал,Дейкстра,Лаге-Занд,Тюльпенбург"),
                groups = L("Оранські острови,Острови Ван-Дорна,Занд-Ейланден,Компанійські острови,Острови Тасмена"),
            },
        };

        static string[] L(string s) => s.Split(',');

        public static void Give(WorldData w, ulong seed)
        {
            var rng = new MapRandom(seed);
            // each nation's lists shuffled once, then used from the top
            var left = new Dictionary<string, Queue<string>>();
            for (int k = 1; k <= 6; k++)
            {
                var t = Tongues[(Nation)k];
                left["p" + k] = Shuffled(t.ports, ref rng);
                left["i" + k] = Shuffled(t.islands, ref rng);
                left["g" + k] = Shuffled(t.groups, ref rng);
            }
            foreach (var p in w.ports) p.name = Take("p", p.firstOwner);
            foreach (var i in w.islands) i.name = Take("i", NationNear(w, i.x, i.z));
            foreach (var g in w.archipelagos)
            {
                float x = 0f, z = 0f;
                foreach (int i in g.islands) { x += w.islands[i].x; z += w.islands[i].z; }
                g.name = Take("g", NationNear(w, x / g.islands.Count, z / g.islands.Count));
            }

            string Take(string kind, Nation n)
            {
                // a list may run out where one nation's zone is crowded: then a neighbour's name
                for (int o = 0; o < 6; o++)
                {
                    var q = left[kind + (1 + ((int)n - 1 + o) % 6)];
                    if (q.Count > 0) return q.Dequeue();
                }
                return "Безіменний";
            }
        }

        static Nation NationNear(WorldData w, float x, float z)
        {
            float best = float.MaxValue;
            var n = Nation.Spain;
            foreach (var p in w.ports)
            {
                float dx = p.site.x - x, dz = p.site.z - z, d = dx * dx + dz * dz;
                if (d < best) { best = d; n = p.firstOwner; }
            }
            return n;
        }

        static Queue<string> Shuffled(string[] names, ref MapRandom rng)
        {
            var a = (string[])names.Clone();
            for (int k = a.Length - 1; k > 0; k--) { int o = rng.Range(0, k + 1); var t = a[k]; a[k] = a[o]; a[o] = t; }
            return new Queue<string>(a);
        }
    }
}
