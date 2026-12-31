using System.Collections.Generic;
using SailingGame.Core;
using SailingGame.Weather;
using SailingGame.World;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// The new battle window's list of the last maps (MECHANICS.md M19.38, #393), in the place of the big map: a click picks
    /// a map, ★ chooses it, ✎ names it, the chosen ones are dragged into order (the pad: ▲ ▼). What is kept: <see cref="MapHistory"/>.
    /// </summary>
    public partial class ShipSelectWindow
    {
        const float MapRowH = 56f, MapFootH = 22f, IconW = 26f;
        static readonly Color FrameColor = new Color(0.55f, 0.48f, 0.32f, 1f);
        static readonly int MapDragHint = "MapHistoryDrag".GetHashCode();

        bool mapsOpen;
        float mapsScroll;
        /// <summary>The mouse is down on this row; it is being dragged.</summary>
        string pressedMap;
        bool draggingMap;
        float pressedAt;
        /// <summary>The map being named, and the text so far.</summary>
        string namingMap;
        string nameDraft = "";
        bool focusName, dropFocus;
        Rect nameRect;
        GUIStyle mapTitle, mapTitleOn, mapIcon, mapIconOn;
        readonly Dictionary<string, Texture2D> mapPictures = new Dictionary<string, Texture2D>();

        void MapStyles()
        {
            if (mapTitle != null) return;
            mapTitle = new GUIStyle(popupRow) { fontSize = 15, padding = new RectOffset(0, 0, 0, 0) };
            mapTitleOn = new GUIStyle(popupRowOn) { fontSize = 15, padding = new RectOffset(0, 0, 0, 0) };
            mapIcon = new GUIStyle(small) { padding = new RectOffset(0, 0, 0, 0) };
            mapIconOn = new GUIStyle(mapIcon);
            mapIconOn.normal.textColor = mapIconOn.hover.textColor = Gold;
        }

        void ToggleMaps()
        {
            GUI.FocusControl(null);
            if (mapsOpen) { CloseMaps(); return; }
            MapHistory.Refresh();
            mapsOpen = true;
            mapsScroll = 0f;
        }

        /// <summary>The big map again; a name being typed is kept.</summary>
        void CloseMaps()
        {
            CommitName();
            mapsOpen = false;
            pressedMap = null;
            draggingMap = false;
            foreach (var t in mapPictures.Values) if (t != null) Destroy(t);
            mapPictures.Clear();
        }

        void CommitName()
        {
            if (namingMap == null) return;
            string key = namingMap;
            namingMap = null;
            dropFocus = true;
            var e = MapOf(key);
            if (e == null || (e.name ?? "") == nameDraft.Trim()) return;
            bool was = e.pinned;
            MapHistory.Rename(key, nameDraft);
            if (!was) KeepNow(key);
        }

        void CancelName()
        {
            namingMap = null;
            dropFocus = true;
        }

        void StartName(MapHistory.Entry e)
        {
            namingMap = e.Key;
            nameDraft = e.name ?? "";
            nameRect = default;
            focusName = true;
        }

        static MapHistory.Entry MapOf(string key)
        {
            foreach (var e in MapHistory.Maps) if (e.Key == key) return e;
            return null;
        }

        /// <summary>A map just chosen: whole on disk at once if it is the one shown.</summary>
        static void KeepNow(string key)
        {
            var e = MapOf(key);
            if (e != null && e.pinned && IslandMap.Instance != null) IslandMap.Instance.KeepNext(e.seed, e.ice);
        }

        Texture2D MapPicture(string key)
        {
            if (!mapPictures.TryGetValue(key, out var t)) mapPictures[key] = t = MapHistory.LoadPicture(key);
            return t;
        }

        /// <summary>The map shown is one of the list's; null if not.</summary>
        static MapHistory.Entry ShownMap(IslandMap islands) => MapHistory.Find(islands.NextSeed, islands.NextIce);

        /// <summary>The biome goes with the map's kind: the same seed gives other maps as islands and as ice.</summary>
        void FitMapBiome(bool ice, string name)
        {
            var db = WeatherSystem.Instance != null ? WeatherSystem.Instance.database : null;
            if (db == null || db.Biome != null && !db.Biome.openSea && IsNorth(db.Biome) == ice) return;
            WeatherBiome pick = null;
            foreach (var b in db.biomes)
            {
                if (b == null || b.openSea || IsNorth(b) != ice) continue;
                if (pick == null || b.name == name) pick = b;
            }
            if (pick == null) return;
            db.chosenBiome = pick;
            dials.FitBiome(pick);
        }

        void PickMap(MapHistory.Entry e)
        {
            CloseMaps();
            seedDirty = false;
            FitMapBiome(e.ice, e.biome);
            IslandMap.Instance.ChooseNext(e.seed, e.ice);
        }

        static string MapThemeName(MapHistory.Entry e)
        {
            string s = e.ice ? "льодові поля" : ThemeName((SailingGame.MapGen.MapTheme)e.theme);
            return char.ToUpper(s[0]) + s.Substring(1);
        }

        void MapList(Rect area, IslandMap islands)
        {
            MapStyles();
            var ev = Event.current;
            int id = GUIUtility.GetControlID(MapDragHint, FocusType.Passive);
            var maps = MapHistory.Maps;
            var view = new Rect(area.x, area.y, area.width, area.height - MapFootH);
            float maxScroll = Mathf.Max(0f, maps.Count * MapRowH - view.height);
            if (ev.type == EventType.ScrollWheel && view.Contains(ev.mousePosition))
            {
                mapsScroll += ev.delta.y * 12f;
                ev.Use();
            }
            mapsScroll = Mathf.Clamp(mapsScroll, 0f, maxScroll);

            Fill(new Rect(area.x - 1, area.y - 1, area.width + 2, area.height + 2), FrameColor);
            Fill(area, PanelBack);
            if (maps.Count == 0)
                GUI.Label(new Rect(view.x + 16, view.y, view.width - 32, view.height), "Тут з'являться мапи, на яких ти почнеш бій.", textCenter);

            GUI.BeginGroup(view);
            var seen = new Rect(0f, 0f, view.width, view.height);
            var mouse = ev.mousePosition;
            // what the row's buttons do waits for the end: it changes the list
            System.Action act = null;

            if (namingMap != null && ev.type == EventType.MouseDown && !nameRect.Contains(mouse))
            {
                CommitName();
                if (seen.Contains(mouse)) ev.Use();   // the rows may have moved under the click
                maps = MapHistory.Maps;
            }

            // the press ended out of our sight (another window, the focus lost)
            if (pressedMap != null && GUIUtility.hotControl != id) { pressedMap = null; draggingMap = false; }
            int pinned = 0;
            foreach (var e in maps) if (e.pinned) pinned++;
            int slot = Mathf.Clamp(Mathf.RoundToInt((mouse.y + mapsScroll) / MapRowH), 0, pinned);   // where the dragged one would go in
            if (pressedMap != null && GUIUtility.hotControl == id)
            {
                var held = MapOf(pressedMap);
                if (held == null) { GUIUtility.hotControl = 0; pressedMap = null; draggingMap = false; }
                else if (ev.type == EventType.MouseDrag)
                {
                    if (held.pinned && Mathf.Abs(mouse.y - pressedAt) > 6f) draggingMap = true;
                    ev.Use();
                }
                else if (ev.type == EventType.MouseUp)
                {
                    GUIUtility.hotControl = 0;
                    string key = pressedMap;
                    if (draggingMap)
                    {
                        int from = IndexOf(maps, key), to = slot > from ? slot - 1 : slot;
                        if (to != from) act = () => MapHistory.Move(key, to);
                    }
                    else
                    {
                        int i = Mathf.FloorToInt((mouse.y + mapsScroll) / MapRowH);
                        if (seen.Contains(mouse) && i >= 0 && i < maps.Count && maps[i].Key == key) act = () => PickMap(held);
                    }
                    pressedMap = null;
                    draggingMap = false;
                    ev.Use();
                }
                else if (draggingMap && ev.type == EventType.Repaint)   // at the edge the list goes on
                {
                    if (mouse.y < 16f) mapsScroll -= 300f * Time.unscaledDeltaTime;
                    else if (mouse.y > view.height - 16f) mapsScroll += 300f * Time.unscaledDeltaTime;
                    mapsScroll = Mathf.Clamp(mapsScroll, 0f, maxScroll);
                }
            }

            // a control scrolled out of sight takes no mouse, but the pad still finds its way to it
            Rect Hit(Rect r) => ev.type == EventType.Repaint ? r
                : r.Overlaps(seen) ? Rect.MinMaxRect(r.xMin, Mathf.Max(r.yMin, 0f), r.xMax, Mathf.Min(r.yMax, seen.height)) : default;

            for (int i = 0; i < maps.Count; i++)
            {
                var e = maps[i];
                string key = e.Key;
                int at = i;
                var row = new Rect(0f, i * MapRowH - mapsScroll, view.width - 6f, MapRowH);
                bool shown = !islands.NextOpenSea && e.seed == islands.NextSeed && e.ice == islands.NextIce;
                bool visible = row.Overlaps(seen);
                if (visible)
                {
                    if (shown) Fill(row, new Color(0.32f, 0.24f, 0.1f, 1f));
                    else if (!draggingMap && row.Contains(mouse)) Fill(row, new Color(0.22f, 0.23f, 0.27f, 1f));
                    if (ev.type == EventType.Repaint)
                    {
                        var pic = MapPicture(key);
                        var box = new Rect(4f, row.y + 4f, MapRowH - 8f, MapRowH - 8f);
                        if (pic != null) GUI.DrawTexture(box, pic, ScaleMode.StretchToFill, false);
                        else Fill(box, Back);
                    }
                }

                // the buttons at the right: ★, then the name and the cross (no cross on a chosen map), the pad: the order;
                // three places in every row, so that the signs stand in columns
                bool pad = PadInput.UsingPad;
                float bx = row.xMax - 3f * (IconW + 2f), by = row.y + (MapRowH - IconW) * 0.5f;
                float textW = bx - 60f - 4f;
                bool Icon(string sign, bool on)
                {
                    bool hit = PadNav.Button(Hit(new Rect(bx, by, IconW, IconW)), sign, on ? mapIconOn : mapIcon);
                    if (PadNav.LastFocused) ShowRow(at, view.height);
                    bx += IconW + 2f;
                    return hit;
                }
                if (Icon(e.pinned ? "★" : "☆", e.pinned))
                    act = () =>
                    {
                        bool on = !e.pinned;
                        MapHistory.Pin(key, on);
                        if (!on) return;
                        KeepNow(key);
                        if (!PadInput.UsingPad && string.IsNullOrEmpty(e.name)) { var now = MapOf(key); if (now != null) StartName(now); }
                    };
                if (pad && e.pinned)
                {
                    if (Icon("▲", false)) act = () => MapHistory.Move(key, at - 1);
                    if (Icon("▼", false)) act = () => MapHistory.Move(key, at + 1);
                }
                if (!pad && Icon("✎", namingMap == key)) act = () => StartName(e);
                if (!e.pinned && Icon("✕", false)) act = () => MapHistory.Delete(key);

                bool named = !string.IsNullOrEmpty(e.name);
                if (namingMap == key)
                {
                    var r = new Rect(58f, row.y + 3f, textW, 28f);
                    if (ev.type == EventType.Repaint) nameRect = r;
                    GUI.SetNextControlName("mapname");
                    nameDraft = GUI.TextField(Hit(r), nameDraft, MapHistory.MaxName, field);
                    if (focusName && ev.type == EventType.Repaint) { GUI.FocusControl("mapname"); focusName = false; }
                }
                else if (visible) GUI.Label(new Rect(60f, row.y + 3f, textW, 20f), named ? e.name : MapThemeName(e), shown ? mapTitleOn : mapTitle);
                if (visible)
                {
                    if (namingMap != key)
                        GUI.Label(new Rect(60f, row.y + 20f, textW, 20f), named ? $"{MapThemeName(e)} · {e.seed}" : e.seed.ToString(), noteLine);
                    GUI.Label(new Rect(60f, row.y + 35f, textW, 20f),
                        e.Stale ? new GUIContent("Могла змінитися після оновлення") : new GUIContent(new System.DateTime(e.played).ToString("dd.MM.yyyy HH:mm")), noteLine);
                }

                if (ev.type == EventType.MouseDown && ev.button == 0 && row.Contains(mouse) && seen.Contains(mouse) && namingMap != key)
                {
                    pressedMap = key;
                    pressedAt = mouse.y;
                    draggingMap = false;
                    GUIUtility.hotControl = id;
                    ev.Use();
                }
                if (PadNav.Button(Hit(row), GUIContent.none, GUIStyle.none)) act = () => PickMap(e);
                if (PadNav.LastFocused)
                {
                    ShowRow(at, view.height);
                    if (visible && ev.type == EventType.Repaint) Fill(new Rect(row.x, row.yMax - 2f, row.width, 2f), Gold);
                }
                if (draggingMap && pressedMap == key) Fill(row, new Color(0f, 0f, 0f, 0.45f));
            }
            if (draggingMap) Fill(new Rect(0f, Mathf.Clamp(slot * MapRowH - mapsScroll - 1f, 0f, view.height - 2f), view.width, 2f), Gold);
            GUI.EndGroup();

            if (maxScroll > 0f)
            {
                float bar = view.height * view.height / (maps.Count * MapRowH);
                Fill(new Rect(view.xMax - 4f, view.y + mapsScroll / maxScroll * (view.height - bar), 3f, bar), new Color(1f, 1f, 1f, 0.3f));
            }
            string foot = pinned >= MapHistory.Max ? "Усі місця зайняли обрані: нові мапи не записуються."
                : MapHistory.KeepFiles ? $"Обрані на диску: {MapHistory.KeptBytes / 1048576f:F0} МБ" : "Обрані мапи не зберігаються на диск.";
            GUI.Label(new Rect(area.x + 8f, view.yMax + 1f, area.width - 16f, MapFootH - 2f), foot, noteLine);

            act?.Invoke();
        }

        static int IndexOf(IReadOnlyList<MapHistory.Entry> maps, string key)
        {
            for (int i = 0; i < maps.Count; i++) if (maps[i].Key == key) return i;
            return -1;
        }

        /// <summary>The pad's focus is on this row: the list scrolls to it.</summary>
        void ShowRow(int i, float height)
        {
            if (Event.current.type != EventType.Repaint) return;
            if (i * MapRowH < mapsScroll) mapsScroll = i * MapRowH;
            else if ((i + 1) * MapRowH > mapsScroll + height) mapsScroll = (i + 1) * MapRowH - height;
        }

        /// <summary>Under the list: what the window begins with.</summary>
        void MapDefault(Rect r)
        {
            GUI.Label(new Rect(r.x, r.y, 116f, 30f), "За замовчуванням", noteLine);
            float w = (r.width - 116f - 6f) * 0.5f;
            bool top = MapHistory.TopFirst;
            if (PadNav.Button(new Rect(r.x + 116f, r.y, w, 30f), "Нова мапа", !top ? smallChosen : small) && top) MapHistory.TopFirst = false;
            if (PadNav.Button(new Rect(r.x + 122f + w, r.y, w, 30f), "Верхня", top ? smallChosen : small) && !top) MapHistory.TopFirst = true;
        }
    }
}
