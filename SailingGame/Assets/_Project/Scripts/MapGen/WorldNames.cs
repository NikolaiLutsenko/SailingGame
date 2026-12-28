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
            if (w.version >= 2) { GiveMany(w, seed); return; }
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

        // ---------------------------------------------------------------- a world of version 2: 62 ports, some 400 islands

        /// <summary>More ports for whom the first lists are too short, and what the names of small islands are put together from.</summary>
        class More { public string[] ports, before, after; }

        static readonly Dictionary<Nation, More> Mores = new Dictionary<Nation, More>
        {
            [Nation.Spain] = new More
            {
                ports = L("Пуерто-Ескондідо,Санта-Марена,Вілья-Кораль,Сан-Адріано,Пуерто-Аренас,Торре-дель-Мар,Санта-Флора,Сан-Естебан,Пуерто-Гранде,Вілья-Нуева,Сан-Ісидро,Пуерто-Соль"),
                before = L("Кайо,Рока,Пунта"), after = L("Верде,Бланка,Ларга,Негра,Сола,Чіка,Роха,Альта,Дорада,Фрія,Бахо,Лімпія,Нуева,В'єха,Кальма,Брава,Луна,Маре,Аріба,Перла,Кораль,Сомбра,Палома,Вента"),
            },
            [Nation.England] = new More
            {
                ports = L("Порт-Ешфорд,Кінгсбрідж,Форт-Вентворт,Сент-Гілберт,Лонгпорт,Порт-Селвін,Редкліфф,Ньюгейвен-Бей,Порт-Дерсі,Стоунгейвен,Сент-Марлоу,Веллінг-Бей"),
                before = L("Ешкі,Блек,Вайт,Грін,Галл,Тернс,Крабс,Коттон,Біч,Скалл,Роуп,Сендбар,Веббс,Девіс,Оукс,Фінч,Гернс,Марш,Спрей,Пенні,Коббс,Роуен,Сілс,Ферн"), after = L("-Кей,-Рок,-Айлет"),
            },
            [Nation.France] = new More
            {
                ports = L("Пор-Сен-Клер,Фор-Дофен,Бель-Рад,Сен-Мало-де-Мер,Пор-Венсан,Монрепо,Сент-Адель,Порт-Кораль,Гавр-Неф,Сен-Кентен,Рошмар,Пор-Фелісіте"),
                before = L("Кай,Рош,Пуент"), after = L("-Бланш,-Нуар,-Вер,-Руж,-Гріз,-Лонг,-Рон,-Плат,-Доре,-Сабль,-Мует,-Крабе,-Тортю,-Сель,-о-Буа,-о-Ван,-дю-Нор,-дю-Сюд,-Перль,-Клер,-Мартен,-Луі,-Сомбр,-Дусе"),
            },
            [Nation.Russia] = new More
            {
                ports = L("Рибальська Пристань,Зелена Гавань,Вільний Берег,Затишна Бухта,Соляна Пристань,Чайчин Причал,Довга Коса,Біла Бухта,Крайня Гавань,Лоцманська,Дощова Пристань,Прихисток,Тепла Бухта,Старий Причал"),
                before = L("Сірий,Малий,Чорний,Білий,Рудий,Голий,Низький,Дальній,Тихий,Солоний,Кривий,Круглий,Мокрий,Ранковий,Вечірній,Забутий,Черепаший,Крабовий,Тюленячий,Бакланів,Пташиний,Порожній,Сонячний,Дощовий"), after = L(" Кай, Камінь, Острівець"),
            },
            [Nation.USA] = new More
            {
                ports = L("Порт-Індепенденс,Нью-Веймут,Гармоні,Форт-Гріслі,Брістол-Лендінг,Порт-Рівер,Нью-Конвей,Гоупвелл,Фрідом-Бей,Порт-Мейсон,Мілфорд-Лендінг,Юніон-Гарбор"),
                before = L("Сендпайпер,Піджен,Кловер,Чеснат,Каугорн,Мейпл,Рівер,Тімбер,Дженкінс,Маскет,Фармерс,Бівер,Вілсонс,Корнелл,Блуберрі,Гоук,Кеттл,Драмонд,Плімут,Салем,Крікет,Гарвест,Вітлі,Оттерс"), after = L("-Пойнт,-Ледж,-Кей"),
            },
            [Nation.Netherlands] = new More
            {
                ports = L("Компані-Гавен,Ньїв-Флісінген,Гаудгавен,Форт-Моріц,Зейпорт,Вестергавен,Ньїв-Зволле"),
                before = L("Дюйн,Кваль,Вінд,Краб,Стен,Гал,Рит,Зіль,Мос,Схелп,Вал,Нор,Зюйд,Ост,Вест,Кріл,Роб,Топ,Ланг,Брейд,Рон,Дроог,Вінтер,Зомер"), after = L("занд,ейланд,плат"),
            },
        };
        static readonly string[] Tribes = L("Аматао,Кеоа,Тавакі,Маруа,Оріноа,Саята");

        /// <summary>Who names a place: the havens and the plain-spoken folk in plain words.</summary>
        static Nation Tongue2(Port p) => p.firstOwner == Nation.None ? Nation.Russia : p.firstOwner;

        static void GiveMany(WorldData w, ulong seed)
        {
            var rng = new MapRandom(seed);
            var left = new Dictionary<string, Queue<string>>();
            for (int k = 1; k <= 6; k++)
            {
                var t = Tongues[(Nation)k];
                var m = Mores[(Nation)k];
                left["p" + k] = Shuffled(Together(t.ports, m.ports), ref rng);
                left["i" + k] = Shuffled(t.islands, ref rng);
                left["g" + k] = Shuffled(t.groups, ref rng);
                var small = new List<string>();
                bool apart = k == (int)Nation.Spain;
                foreach (string a in m.before) foreach (string b in m.after) small.Add(apart ? a + "-" + b : a + b);
                left["s" + k] = Shuffled(small.ToArray(), ref rng);
            }
            var tribes = Shuffled(Tribes, ref rng);
            foreach (var p in w.ports) p.name = p.faction == Faction.Natives && tribes.Count > 0 ? tribes.Dequeue() : Take("p", "i", (int)Tongue2(p));
            foreach (var g in w.archipelagos)
            {
                float x = 0f, z = 0f;
                foreach (int i in g.islands) { x += w.islands[i].x; z += w.islands[i].z; }
                g.name = Take("g", "i", (int)Tongue2(PortNear(w, x / g.islands.Count, z / g.islands.Count)));
            }
            // the large ones have names of their own, the rest are called by what they look like
            var bySize = new List<IslandPassport>(w.islands);
            bySize.Sort((a, b) => a.radius != b.radius ? b.radius.CompareTo(a.radius) : a.id.CompareTo(b.id));
            foreach (var i in bySize) i.name = Take(i.radius > 1200f ? "i" : "s", i.radius > 1200f ? "s" : "i", (int)Tongue2(PortNear(w, i.x, i.z)));

            string Take(string kind, string other, int tongue)
            {
                if (left[kind + tongue].Count > 0) return left[kind + tongue].Dequeue();
                if (left[other + tongue].Count > 0) return left[other + tongue].Dequeue();
                foreach (string k in new[] { kind, other })
                    for (int o = 1; o < 6; o++)
                    {
                        var q = left[k + (1 + (tongue - 1 + o) % 6)];
                        if (q.Count > 0) return q.Dequeue();
                    }
                return "Безіменний";
            }
        }

        static string[] Together(string[] a, string[] b)
        {
            var all = new string[a.Length + b.Length];
            a.CopyTo(all, 0); b.CopyTo(all, a.Length);
            return all;
        }

        static Port PortNear(WorldData w, float x, float z)
        {
            float best = float.MaxValue;
            Port at = w.ports[0];
            foreach (var p in w.ports)
            {
                float dx = p.site.x - x, dz = p.site.z - z, d = dx * dx + dz * dz;
                if (d < best) { best = d; at = p; }
            }
            return at;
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
