using System.Collections;
using SailingGame.Core;
using SailingGame.UI.Toolkit;
using SailingGame.Wind;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SailingGame.World
{
    /// <summary>Loads the generated sea and islands alongside each new Game scene.</summary>
    [DefaultExecutionOrder(-2000)]
    public sealed class WorldSceneLoader : MonoBehaviour
    {
        public const string ScenePath = "Assets/_Project/Scenes/Generated/World.unity";
        static WorldSceneLoader loading;
        public static bool Pending => loading != null;

        void Awake()
        {
            if (UiKitGallery.IsRequested || SceneManager.GetSceneByPath(ScenePath).isLoaded) return;
            loading = this;
            GameTime.Hold(this);
            try
            {
                var operation = SceneManager.LoadSceneAsync(ScenePath, LoadSceneMode.Additive);
                StartCoroutine(Load(operation));
            }
            catch
            {
                Finish();
                throw;
            }
        }

        IEnumerator Load(AsyncOperation operation)
        {
            yield return operation;
            if (!SceneManager.GetSceneByPath(ScenePath).isLoaded || IslandMap.Instance == null)
                Debug.LogError($"[World] {ScenePath} did not finish loading.");
            else
                WindSystem.Instance?.RefreshOcean();
            Finish();
        }

        void OnDestroy() => Finish();

        void Finish()
        {
            if (loading == this) loading = null;
            GameTime.Release(this);
        }
    }
}
