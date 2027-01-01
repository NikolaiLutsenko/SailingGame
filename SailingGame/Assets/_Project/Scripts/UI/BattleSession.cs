using SailingGame.UI.Toolkit;
using System;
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

        const float MapMaxSeconds = 120f;
        string text = "Завантаження бою…";
        bool percent;   // the island's making is shown after the text

        internal static bool StartNew(int scene, QuickStart.Battle request, bool remember)
        {
            if (!Make(scene)) return false;
            transition.StartCoroutine(transition.Replace(scene, MapMaxSeconds, Ships(request), w => w.StartPrepared(request, remember), w => w.ShowStartFailure()));
            return true;
        }

        /// <summary>The career's ship at an island (M22.9), whose square is the next map already (IslandMap.StartPlace). It is
        /// waited for as long as it takes.</summary>
        internal static bool StartVoyage(int scene, SailingGame.Career.CareerState career, Action failed)
        {
            if (!Make(scene)) return false;
            transition.text = "Виходимо в плавання…";
            transition.percent = true;
            transition.StartCoroutine(transition.Replace(scene, float.PositiveInfinity, new[] { career.ActiveShip.shipClass }, w => w.StartVoyage(career), _ => failed()));
            return true;
        }

        /// <summary>From a battle, a replay, an island of the career or the map over it to the main menu, as at the game's start.</summary>
        internal static bool ToMenu(int scene)
        {
            if (!Make(scene)) return false;
            transition.text = "Завантаження…";
            transition.StartCoroutine(transition.Replace(scene, 0f, null, null, null));
            ReplayPlayer.Stop();   // the time is held already
            return true;
        }

        static bool Make(int scene)
        {
            if (Loading || scene < 0) return false;
            var go = new GameObject("Battle transition");
            DontDestroyOnLoad(go);
            transition = go.AddComponent<BattleSession>();
            return true;
        }

        static string[] Ships(QuickStart.Battle request)
        {
            var all = new System.Collections.Generic.List<string> { request.player, request.enemy };
            foreach (var side in new[] { request.mine, request.foes })
                if (side != null) foreach (var row in side) if (row != null) all.Add(row.ship);
            all.RemoveAll(string.IsNullOrEmpty);
            return all.ToArray();
        }

        /// <param name="ships">the types whose models are wanted, by title or class</param>
        /// <param name="start">what begins in the new scene; null: the main menu</param>
        IEnumerator Replace(int scene, float mapSeconds, string[] ships, Func<ShipSelectWindow, bool> start, Action<ShipSelectWindow> failed)
        {
            GameTime.Hold(this);
            bool previousHold = IslandMap.HoldFirstMap;
            try
            {
                var installMap = start != null ? IslandMap.Instance?.NextForNewScene() : null;
                MainMenu.LeaveForBattle();
                CannonballSystem.Instance?.ClearAll();
                BattleRecorder.Instance?.FinishSession();
                CannonballSystem.ForgetVolleyIds();
                ShipAI.ForgetSession();
                BattleRng.Rebase();
                IslandMap.HoldFirstMap = true;
                if (start == null) MainMenu.WantAgain();
                var load = SceneManager.LoadSceneAsync(scene, LoadSceneMode.Single);
                while (!load.isDone || WorldSceneLoader.Pending) yield return null;
                yield return null;   // scene components have run Start while the simulation is held

                if (start == null) { MainMenu.Create(); yield break; }
                var window = FindFirstObjectByType<ShipSelectWindow>();
                if (IslandMap.Instance != null) installMap?.Invoke(IslandMap.Instance);
                var models = window != null ? window.StartCoroutine(window.LoadShips(ships)) : null;
                float until = Time.realtimeSinceStartup + mapSeconds;
                while (!ShipSelectWindow.MapReady && Time.realtimeSinceStartup < until)
                {
                    Core.IdleCores.Hurry();
                    yield return null;
                }
                if (models != null) yield return models;
                if (window != null && start(window)) yield break;
                Debug.LogError("[Battle] the requested session could not start");
                if (window != null) failed(window);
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
            var style = new GUIStyle(UiKitGui.Label(UiTextRole.Caption)) { alignment = TextAnchor.MiddleCenter, fontSize = 24 };
            GUI.Label(new Rect(0, 0, Screen.width, Screen.height), percent && IslandMap.Instance != null && IslandMap.Instance.NextMap == null && IslandMap.Instance.NextProgress > 0f
                ? $"{text}\n{IslandMap.Instance.NextProgress * 100f:F0} %" : text, style);
        }
    }
}
