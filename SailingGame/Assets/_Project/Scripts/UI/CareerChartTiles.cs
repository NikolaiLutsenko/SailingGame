using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SailingGame.MapGen;
using SailingGame.UI.Toolkit;
using UnityEngine;
using UnityEngine.UIElements;

namespace SailingGame.UI
{
    /// <summary>Draws the visible chart and warms the next level under the pointer with the same background worker.</summary>
    sealed class CareerChartTiles : IDisposable
    {
        const int Core = 512, Gutter = 8, Size = Core + 2 * Gutter;
        const int First = 2048, Last = 32768, Kept = 96;
        const float FadeSeconds = 0.10f;
        const float HoverSeconds = 0.16f;
        const int UploadsPerFrame = 4;
        const float FinerAt = 1.35f, CoarserAt = 0.60f;
        static readonly Rect PaperBounds = new Rect(0f, 0f, First, First);

        sealed class Tile
        {
            public Texture2D texture;
            public Image image;
            public int used;
            public float shownAt;
        }

        readonly WorldData world;
        readonly WorldMapPainter.Engraving[] engravings;
        readonly WorldMapPainter.Rose rose;
        readonly string overview;
        readonly Dictionary<(int level, int x, int y), Tile> tiles = new Dictionary<(int, int, int), Tile>();
        readonly HashSet<(int level, int x, int y)> failed = new HashSet<(int, int, int)>();
        readonly Dictionary<int, VisualElement> layers = new Dictionary<int, VisualElement>();
        readonly float since = Time.realtimeSinceStartup;
        VisualElement paper;
        WorldMapPainter.Tiles painter;  // only used by the worker, one task at a time
        Task<(byte[] packed, bool cached, double read, double prepare, double paint)> work;
        CancellationTokenSource stop;
        (int level, int x, int y) working;
        bool hasFirst, complete;
        int level;
        int restored;
        float levelSince;
        Vector2 hoverAt;
        float hoverSince;
        bool hasHover;

        public bool FirstViewPending => level > 0 && !complete && Time.realtimeSinceStartup - since < 4f;

        public CareerChartTiles(WorldData world, WorldMapPainter.Engraving[] engravings, WorldMapPainter.Rose rose, string overview)
        {
            this.world = world;
            this.engravings = engravings;
            this.rose = rose;
            this.overview = overview;
        }

        public void Attach(VisualElement view, Texture2D overviewTexture)
        {
            // Each tile keeps whole-pixel edges in this coordinate space. The entire paper moves and scales together.
            paper = Ui.Box(null);
            paper.usageHints = UsageHints.GroupTransform;
            paper.style.transformOrigin = new TransformOrigin(0f, 0f);
            paper.Place(PaperBounds);
            Ui.Picture(paper, overviewTexture).Place(PaperBounds);
            layers.Clear();
            for (int level = First; level <= Last; level *= 2) layers.Add(level, Ui.Box(paper));
            foreach (var entry in tiles) Attach(entry.Key, entry.Value);
            view.Add(paper);
        }

        void Attach((int level, int x, int y) key, Tile tile)
        {
            var image = Ui.Picture((VisualElement)null, tile.texture);
            image.uv = new Rect(Gutter / (float)Size, Gutter / (float)Size, Core / (float)Size, Core / (float)Size);
            image.Place(TileRect(PaperBounds, key));
            image.Show(false);
            layers[key.level].Add(image);
            tile.image = image;
        }

        public void Suspend()
        {
            hasHover = false;
            stop?.Cancel();
        }

        public void Dispose()
        {
            Suspend();
            if (work != null)
            {
                var canceled = stop;
                _ = work.ContinueWith(done => { _ = done.Exception; canceled.Dispose(); }, TaskScheduler.Default);
            }
            foreach (var tile in tiles.Values) Drop(tile);
            tiles.Clear();
        }

        static int LevelFor(int selected, int max, float side)
        {
            if (selected == 0 && side > CareerChartMaker.Size * FinerAt) selected = First;
            while (selected > 0 && selected < max && side > selected * FinerAt) selected *= 2;
            while (selected > 0 && side < selected * CoarserAt) selected = selected == First ? 0 : selected / 2;
            return selected;
        }

        // Start the disk reads as soon as the cache key is known, while the overview is still being made or shown.
        public static async Task WarmStart(Task<string> cacheFile, Rect paper, Rect screen, float worldSize)
        {
            string path;
            try { path = await cacheFile.ConfigureAwait(false); }
            catch (Exception) { return; }   // the overview job reports the failure
            if (path == null) return;
            int level = LevelFor(0, worldSize <= 200000f ? Last / 2 : Last, paper.width);
            if (level == 0) return;
            await Task.Run(() =>
            {
                var (x0, x1, y0, y1) = Visible(paper, screen, level);
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                        CareerChartFile.ReadTile(CareerChartFile.TilePath(path, Size, level, x, y), Size * Size / 2);
            }).ConfigureAwait(false);
        }

        public void Draw(Rect sheet, Rect target, Rect screen, Vector2? pointer)
        {
            paper.Move(sheet.x, sheet.y);
            float scale = sheet.width / PaperBounds.width;
            var transform = new Scale(new Vector3(scale, scale, 1f));
            if (paper.style.scale.value != transform) paper.style.scale = transform;

            int max = world.size <= 200000f ? Last / 2 : Last;
            int selected = LevelFor(level, max, target.width);
            float now = Time.realtimeSinceStartup;
            if (selected != level)
            {
                level = selected;
                levelSince = now;
                restored = 0;
                complete = false;
            }
            Rect focus = screen;
            var priority = pointer ?? screen.center;
            if (pointer.HasValue && screen.Contains(priority))
            {
                if (!hasHover || (hoverAt - priority).sqrMagnitude > 100f) hoverSince = now;
                hoverAt = priority;
                hasHover = true;
            }
            else hasHover = false;

            int prefetchLevel = 0;
            if (hasHover && now - hoverSince >= HoverSeconds)
            {
                prefetchLevel = level == 0 ? First : level < max ? level * 2 : 0;
                if (prefetchLevel > 0)
                {
                    float side = 2.2f * target.width * Core / prefetchLevel;
                    var around = new Rect(priority.x - side * 0.5f, priority.y - side * 0.5f, side, side);
                    focus = Rect.MinMaxRect(Mathf.Max(screen.xMin, around.xMin), Mathf.Max(screen.yMin, around.yMin),
                        Mathf.Min(screen.xMax, around.xMax), Mathf.Min(screen.yMax, around.yMax));
                }
            }

            var area = level > 0 ? Visible(target, screen, level) : default;
            var ahead = prefetchLevel > 0 ? Visible(target, focus, prefetchLevel) : default;
            bool wanted = Matches(working, level, area);
            bool nearby = Matches(working, prefetchLevel, ahead);
            if (work != null && !wanted && !nearby) stop.Cancel();
            int uploads = Take(now) ? 1 : 0;

            foreach (var entry in tiles)
            {
                var key = entry.Key;
                var tile = entry.Value;
                Rect rect = TileRect(sheet, key);
                bool substitute = level > 0 && key.level == level * 2 && !tiles.ContainsKey((level, key.x / 2, key.y / 2));
                bool visible = (key.level <= level || substitute) && rect.Overlaps(screen);
                tile.image.Show(visible);
                if (!visible) continue;
                float opacity = Mathf.Clamp01((now - tile.shownAt) / FadeSeconds);
                if (tile.image.style.opacity.value != opacity) tile.image.style.opacity = opacity;
                tile.used = Time.frameCount;
            }

            var next = Find(target, screen, sheet, priority, level, area, now, ref uploads, out int missing);
            if (level > 0 && missing == 0 && !complete)
            {
                complete = true;
                Debug.Log($"[Career] visible tiles at {level} ready in {(now - levelSince) * 1000f:F0} ms since zoom level changed ({restored} promoted from RAM)");
            }

            if (missing == 0 && prefetchLevel > 0)
                next = Find(target, screen, sheet, priority, prefetchLevel, ahead, now, ref uploads, out _);
            if (work != null)
            {
                // Render the current view before a prediction that is still in flight.
                if (!wanted && missing > 0) stop.Cancel();
            }
            else if (next.level != 0) Start(next, next.level != level);
        }

        (int level, int x, int y) Find(Rect target, Rect screen, Rect sheet, Vector2 priority, int tier,
            (int x0, int x1, int y0, int y1) area, float now, ref int uploads, out int missing)
        {
            missing = 0;
            if (tier == 0) return default;
            float best = float.PositiveInfinity;
            (int level, int x, int y) next = default;
            var (x0, x1, y0, y1) = area;
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    var key = (tier, x, y);
                    if (tiles.TryGetValue(key, out var tile))
                    {
                        tile.used = Time.frameCount;   // also protect the destination while zooming toward it
                        continue;
                    }
                    if (uploads < UploadsPerFrame && (work == null || key != working))
                    {
                        var packed = CareerChartFile.TileInRam(FileOf(key));
                        if (packed != null)
                        {
                            tile = Upload(key, packed, now - FadeSeconds, out _);
                            if (tier <= level && TileRect(sheet, key).Overlaps(screen)) tile.image.Show(true);
                            if (tier == level) restored++;
                            uploads++;
                            continue;
                        }
                    }
                    missing++;
                    if (failed.Contains(key)) continue;
                    float distance = (TileRect(target, key).center - priority).sqrMagnitude;
                    if (distance < best) { best = distance; next = key; }
                }
            return next;
        }

        static bool Matches((int level, int x, int y) key, int tier, (int x0, int x1, int y0, int y1) area) =>
            tier > 0 && key.level == tier && key.x >= area.x0 && key.x <= area.x1 && key.y >= area.y0 && key.y <= area.y1;

        static (int x0, int x1, int y0, int y1) Visible(Rect sheet, Rect bounds, int level)
        {
            int count = level / Core;
            float step = sheet.width / count;
            return (Mathf.Max(0, Mathf.FloorToInt((bounds.xMin - sheet.xMin) / step)),
                Mathf.Min(count - 1, Mathf.CeilToInt((bounds.xMax - sheet.xMin) / step) - 1),
                Mathf.Max(0, Mathf.FloorToInt((sheet.yMax - bounds.yMax) / step)),
                Mathf.Min(count - 1, Mathf.CeilToInt((sheet.yMax - bounds.yMin) / step) - 1));
        }

        string FileOf((int level, int x, int y) key) => CareerChartFile.TilePath(overview, Size, key.level, key.x, key.y);

        static Rect TileRect(Rect sheet, (int level, int x, int y) key)
        {
            float side = sheet.width * Core / key.level;
            return new Rect(sheet.xMin + key.x * side, sheet.yMax - (key.y + 1) * side, side, side);
        }

        void Start((int level, int x, int y) key, bool prefetch)
        {
            stop = new CancellationTokenSource();
            var token = stop.Token;
            working = key;
            work = Task.Run(() =>
            {
                var timer = System.Diagnostics.Stopwatch.StartNew();
                string path = FileOf(key);
                var packed = CareerChartFile.ReadTile(path, Size * Size / 2);
                double read = timer.Elapsed.TotalMilliseconds;
                if (packed != null) return (packed, true, read, 0d, 0d);
                int cores = prefetch ? MapThreads.Few : Math.Max(MapThreads.Few, Math.Min(4, MapThreads.Half));
                MapThreads.InBackground(new ParallelOptions { MaxDegreeOfParallelism = cores, CancellationToken = token });
                timer.Restart();
                painter ??= new WorldMapPainter.Tiles(world, engravings, rose);
                double prepare = timer.Elapsed.TotalMilliseconds;
                timer.Restart();
                packed = painter.PaintTile(key.level, key.x * Core - Gutter, key.y * Core - Gutter, Size);
                double paint = timer.Elapsed.TotalMilliseconds;
                token.ThrowIfCancellationRequested();
                CareerChartFile.WriteTile(path, packed);
                return (packed, false, read, prepare, paint);
            }, token);
        }

        bool Take(float now)
        {
            if (work == null || !work.IsCompleted) return false;
            var done = work;
            work = null;
            stop.Dispose();
            stop = null;
            if (done.IsCanceled) return false;
            if (done.IsFaulted)
            {
                failed.Add(working);
                Debug.LogException(done.Exception);
                return false;
            }
            var result = done.Result;
            Upload(working, result.packed, result.cached || working.level != level ? now - FadeSeconds : now, out double upload);
            Debug.Log($"[Career] chart tile {working.level}/{working.x}/{working.y} {(working.level == level ? "visible" : "ahead")} {(result.cached ? "cached" : "made")}: read {result.read:F1} ms, prepare {result.prepare:F0} ms, paint {result.paint:F0} ms, upload {upload:F1} ms");
            if (!hasFirst)
            {
                hasFirst = true;
                Debug.Log($"[Career] first worker chart tile ready in {(now - since) * 1000f:F0} ms since overview");
            }
            return true;
        }

        Tile Upload((int level, int x, int y) key, byte[] packed, float shownAt, out double upload)
        {
            if (tiles.Count >= Kept)
            {
                var oldest = key;
                int last = int.MaxValue;
                foreach (var entry in tiles)
                    if (entry.Value.used < last) { oldest = entry.Key; last = entry.Value.used; }
                Drop(tiles[oldest]);
                tiles.Remove(oldest);
            }
            var start = System.Diagnostics.Stopwatch.StartNew();
            var tile = new Tile
            {
                texture = new Texture2D(Size, Size, TextureFormat.DXT1, false)
                {
                    name = "Career chart tile", hideFlags = HideFlags.DontSave,
                    wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear,
                },
                used = Time.frameCount,
                shownAt = shownAt,
            };
            tile.texture.LoadRawTextureData(packed);
            tile.texture.Apply(false, true);
            upload = start.Elapsed.TotalMilliseconds;
            Attach(key, tile);
            tiles.Add(key, tile);
            return tile;
        }

        static void Drop(Tile tile)
        {
            tile.image.RemoveFromHierarchy();
            UnityEngine.Object.Destroy(tile.texture);
        }
    }
}
