using System.Collections;
using SailingGame.AI;
using SailingGame.Combat;
using SailingGame.Core;
using SailingGame.World;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SailingGame.UI
{
    /// <summary>Owns the transition. Only the launch settings and prepared map data cross the scene boundary.</summary>
    sealed class BattleSession : MonoBehaviour
    {
        static BattleSession transition;
        public static bool Loading => transition != null;

        internal static bool StartNew(int scene, QuickStart.Battle request, bool remember)
        {
            if (Loading || scene < 0) return false;
            var go = new GameObject("Battle transition");
            DontDestroyOnLoad(go);
            transition = go.AddComponent<BattleSession>();
            transition.StartCoroutine(transition.Replace(scene, request, remember));
            return true;
        }

        IEnumerator Replace(int scene, QuickStart.Battle request, bool remember)
        {
            GameTime.Hold(this);
            bool previousHold = IslandMap.HoldFirstMap;
            try
            {
                var installMap = IslandMap.Instance?.NextForNewScene();
                MainMenu.LeaveForBattle();
                CannonballSystem.Instance?.ClearAll();
                BattleRecorder.Instance?.FinishSession();
                CannonballSystem.ForgetVolleyIds();
                ShipAI.ForgetSession();
                BattleRng.Rebase();
                IslandMap.HoldFirstMap = true;
                var load = SceneManager.LoadSceneAsync(scene, LoadSceneMode.Single);
                while (!load.isDone) yield return null;
                yield return null;   // scene components have run Start while the simulation is held

                var window = FindFirstObjectByType<ShipSelectWindow>();
                if (IslandMap.Instance != null) installMap?.Invoke(IslandMap.Instance);
                float until = Time.realtimeSinceStartup + 120f;
                while (!ShipSelectWindow.MapReady && Time.realtimeSinceStartup < until)
                {
                    MapGen.MapThreads.Hurry();
                    yield return null;
                }
                if (window != null && window.StartPrepared(request, remember)) yield break;
                Debug.LogError("[Battle] the requested session could not start");
                if (window != null) window.ShowStartFailure();
            }
            finally
            {
                IslandMap.HoldFirstMap = previousHold;
                GameTime.Release(this);
                Destroy(gameObject);
            }
        }

        void OnDestroy()
        {
            GameTime.Release(this);
            if (transition == this) transition = null;
        }

        void OnGUI()
        {
            using var guiPerf = SailingGame.Core.PerfTimer.Measure("GUI.BattleSession");   // #250: IMGUI is drawn inside the render pipeline
            GUI.depth = -1000;   // over everything, as BattleManager's loading screen that takes over from this one
            // white tinted black: Texture2D.blackTexture has no alpha, the empty new scene showed through it (#235)
            var colour = GUI.color;
            GUI.color = Color.black;
            GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), Texture2D.whiteTexture);
            GUI.color = colour;
            var style = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = 24 };
            GUI.Label(new Rect(0, 0, Screen.width, Screen.height), "Завантаження бою…", style);
        }
    }
}
