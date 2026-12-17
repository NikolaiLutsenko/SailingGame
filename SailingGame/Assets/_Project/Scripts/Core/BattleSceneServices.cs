using SailingGame.Ship;
using SailingGame.Weather;
using SailingGame.World;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SailingGame.Core
{
    /// <summary>Runtime world objects belong to the scene whose weather, ships and physics they serve.</summary>
    static class BattleSceneServices
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Register()
        {
            SceneManager.sceneLoaded -= Create;
            SceneManager.sceneLoaded += Create;
        }

        static void Create(Scene scene, LoadSceneMode mode)
        {
            if (IslandMap.Instance == null || IslandMap.Instance.gameObject.scene != scene) return;

            Add<ShipCollisions>(scene, "ShipCollisions");
            var ice = Add<IceField>(scene, "IceField");
            // Rain and fog also carry the chosen precipitation for the battle record.
            Add<RainEffect>(scene, "Rain");
            Add<FogEffect>(scene, "Sea Fog");
            if (Looks.Off) return;

            ice.gameObject.AddComponent<IceRenderer>();
            Add<WetSurfaces>(scene, "Wet Surfaces");
            Add<SunShafts>(scene, "Sun Shafts");
            Add<WeatherClouds>(scene, "Weather Clouds");
            Add<Lightning>(scene, "Lightning").gameObject.AddComponent<LightningLate>();
        }

        static T Add<T>(Scene scene, string name) where T : Component
        {
            var go = new GameObject(name);
            SceneManager.MoveGameObjectToScene(go, scene);
            return go.AddComponent<T>();
        }
    }
}
