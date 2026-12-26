using System;

namespace SailingGame.Core
{
    public static class GraphicsPresets
    {
        public const int Free = 0, PresetsOnly = -1, Medium = 1, AboveMedium = 2, High = 3, Low = 4;
        public const string ResourceName = "SailingGameBuildQuality";
        public const string OceanShaderName = "SailingGame/Ocean";
        const string OceanAnisoPrefix = "OCEAN_ANISO_";

        public static bool IsPreset(int number) => number >= Medium && number <= Low;

        public static (string Name, int Aa, int Textures, int Sea, int OtherAniso, int Shadows, int SmokeReflection, bool Trees, int IslandMesh, int GroundPool) Get(int number) =>
            number switch
            {
                Medium => ("Середня", GameSettings.SmaaOnly, 2048, 2, 4, 1, GameSettings.SmokeMirrorShape, true, 8, 160),
                AboveMedium => ("Вище середньої", 2, 2048, 4, 4, 2, GameSettings.SmokeMirrorShape, true, 6, 320),
                High => ("Висока", 4, 4096, 8, 8, 2, GameSettings.SmokeMirrorShape, true, 4, 320),
                Low => ("Низька", 1, 1024, 1, 1, 0, GameSettings.SmokeMirrorOff, false, 10, 160),
                _ => throw new ArgumentOutOfRangeException(nameof(number)),
            };

        public static bool AllowsSeaAnisotropy(int buildQuality, int level)
        {
            if (buildQuality == Free) return true;
            if (IsPreset(buildQuality)) return Get(buildQuality).Sea == level;
            for (int number = Medium; number <= Low; number++)
                if (Get(number).Sea == level) return true;
            return false;
        }

        public static bool AllowsOceanKeyword(int buildQuality, string keyword) =>
            !keyword.StartsWith(OceanAnisoPrefix, StringComparison.Ordinal) ||
            !int.TryParse(keyword.AsSpan(OceanAnisoPrefix.Length), out int level) ||
            AllowsSeaAnisotropy(buildQuality, level);

        public static int ParseBuildQuality(string value) => value switch
        {
            "medium" => Medium,
            "above-medium" => AboveMedium,
            "high" => High,
            "low" => Low,
            "presets" => PresetsOnly,
            _ => Free,
        };
    }
}
