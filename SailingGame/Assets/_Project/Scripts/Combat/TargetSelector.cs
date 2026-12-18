using System;
using System.Collections.Generic;
using SailingGame.Core;
using SailingGame.Ship;
using UnityEngine;

namespace SailingGame.Combat
{
    /// <summary>What a completed hold would do.</summary>
    public enum TargetAction { None, Focus, Switch, Release }

    /// <summary>
    /// The enemy the player has picked (the camera focuses on her, the aiming shows its range fans for her).
    /// Lives on the player's ship; knows nothing about cameras' modes or input — whoever reads the mouse tells it
    /// where the cursor is (<see cref="Hold"/>, <see cref="Commit"/>).
    /// Picking: an enemy whose screen box (hull ends, mast tops), grown by <see cref="reach"/> of the screen height,
    /// holds the cursor; several — the nearest to the cursor, about as near — the nearer to your ship.
    /// Nothing picked and none at the cursor: the enemy nearest the screen's centre. Picked: another enemy at the
    /// cursor switches to her; the same one or none drops the pick. A defeated enemy is dropped after
    /// <see cref="releaseDelay"/> (her object gone — at once).
    /// </summary>
    public class TargetSelector : MonoBehaviour
    {
        [Tooltip("An enemy counts as under the cursor this far outside its screen box, as part of the screen height")]
        [Range(0f, 0.3f)] public float reach = 0.09f;
        [Tooltip("Two enemies closer to the cursor than this apart (part of the reach) are as near: the nearer to " +
                 "your ship wins")]
        [Range(0f, 1f)] public float tie = 0.15f;
        [Tooltip("Height of the screen box over the deck when a ship has no measured masts, m")]
        public float fallbackMastHeight = 30f;
        [Tooltip("The picked enemy is dropped this long after it is defeated (struck or sinking), s")]
        public float releaseDelay = 5f;

        ShipTeam current, own;
        float defeatedFor;
        readonly Vector3[] corners = new Vector3[8];
        readonly Dictionary<ShipTeam, (float z, float top)> mastTop = new Dictionary<ShipTeam, (float, float)>();

        /// <summary>The picked enemy, or null. Becomes null if her object is gone.</summary>
        public ShipTeam Current => current != null && current.isActiveAndEnabled ? current : null;

        /// <summary>The pick was dropped because she was beaten, not by the player: the range fans stay (#254).</summary>
        bool keepFans;
        /// <summary>The range fans show: an enemy is picked, or was until she was beaten; dropped by the player — no (M10.2).</summary>
        public bool FansOn => Current != null || keepFans;

        /// <summary>The picked enemy changed (null = none).</summary>
        public event Action<ShipTeam> Changed;

        /// <summary>A hold in progress: 0..1; negative = none.</summary>
        public float HoldProgress { get; private set; } = -1f;
        /// <summary>What the hold in progress will do.</summary>
        public TargetAction HoldAction { get; private set; }
        /// <summary>The ship the hold in progress is about (the one to pick, or the picked one to drop).</summary>
        public ShipTeam HoldShip { get; private set; }
        /// <summary>Cursor of the hold in progress, pixels from the bottom-left.</summary>
        public Vector2 HoldCursor { get; private set; }

        void Awake() => own = GetComponent<ShipTeam>();

        void Update()
        {
            if (ReferenceEquals(current, null) || (current != null && current.Fighting))
            {
                defeatedFor = 0f;
                return;
            }
            defeatedFor += Time.deltaTime;
            if (current != null && defeatedFor < releaseDelay) return;
            Debug.Log($"[Target] Release (defeated) {(current != null ? current.name : "-")}", this);
            defeatedFor = 0f;
            current = null;
            keepFans = true;
            Changed?.Invoke(null);
        }

        public void Set(ShipTeam ship)
        {
            keepFans = false;
            if (ship == current) return;
            current = ship;
            Changed?.Invoke(ship);
        }

        /// <summary>A hold is under way: remember what it would do (the HUD shows it).</summary>
        public void Hold(float progress, Vector2 cursor, Camera cam)
        {
            HoldProgress = progress;
            HoldCursor = cursor;
            HoldAction = Preview(cursor, cam, out var ship);
            HoldShip = ship;
        }

        public void CancelHold()
        {
            HoldProgress = -1f;
            HoldAction = TargetAction.None;
            HoldShip = null;
        }

        /// <summary>The hold completed: pick, switch or drop.</summary>
        public TargetAction Commit(Vector2 cursor, Camera cam)
        {
            var action = Preview(cursor, cam, out var ship);
            CancelHold();
            if (action == TargetAction.Focus || action == TargetAction.Switch) Set(ship);
            else if (action == TargetAction.Release) Set(null);
            if (action != TargetAction.None) Debug.Log($"[Target] {action} {(ship != null ? ship.name : "-")}", this);
            return action;
        }

        /// <summary>
        /// Tab (GunLaying, M10.8): the enemy under the cursor is picked; none there — the pick is dropped; nothing picked —
        /// the enemy nearest your ship.
        /// </summary>
        public TargetAction Toggle(Vector2 cursor, Camera cam)
        {
            ShipTeam picked = Current, under = cam != null ? UnderCursor(cursor, cam) : null, ship;
            TargetAction action;
            if (under != null) { ship = under; action = under == picked ? TargetAction.None : picked != null ? TargetAction.Switch : TargetAction.Focus; }
            else if (picked != null) { ship = picked; action = TargetAction.Release; }
            else { ship = NearestEnemy(); action = ship != null ? TargetAction.Focus : TargetAction.None; }
            CancelHold();
            if (action == TargetAction.Focus || action == TargetAction.Switch) Set(ship);
            else if (action == TargetAction.Release) Set(null);
            if (action != TargetAction.None) Debug.Log($"[Target] Tab: {action} {(ship != null ? ship.name : "-")}", this);
            return action;
        }

        /// <summary>
        /// The pad's ○ (#155, M10.9): nothing picked — the nearest enemy; picked — the next one farther out; past the
        /// farthest — none.
        /// </summary>
        public void Next()
        {
            ShipTeam picked = Current, next = null;
            float from = picked != null ? (picked.transform.position - transform.position).sqrMagnitude : -1f, best = float.MaxValue;
            foreach (var t in ShipTeam.All)
            {
                if (!IsEnemy(t) || t == picked) continue;
                float d = (t.transform.position - transform.position).sqrMagnitude;
                if (d >= from && d < best) { best = d; next = t; }
            }
            CancelHold();
            Set(next);
            Debug.Log($"[Target] pad: {(next != null ? "Focus " + next.name : "Release")}", this);
        }

        ShipTeam NearestEnemy()
        {
            ShipTeam best = null;
            float bestD = float.MaxValue;
            foreach (var t in ShipTeam.All)
            {
                if (!IsEnemy(t)) continue;
                float d = (t.transform.position - transform.position).sqrMagnitude;
                if (d < bestD) { bestD = d; best = t; }
            }
            return best;
        }

        /// <summary>What a hold at this cursor would do, and on which ship.</summary>
        public TargetAction Preview(Vector2 cursor, Camera cam, out ShipTeam ship)
        {
            ship = null;
            if (cam == null) return TargetAction.None;
            using var perf = PerfTimer.Measure("Targeting");
            ShipTeam picked = Current;
            ShipTeam under = UnderCursor(cursor, cam);
            if (picked == null)
            {
                ship = under != null ? under : NearestToCentre(cam);
                return ship != null ? TargetAction.Focus : TargetAction.None;
            }
            if (under != null && under != picked) { ship = under; return TargetAction.Switch; }
            ship = picked;
            return TargetAction.Release;
        }

        bool IsEnemy(ShipTeam t) => t != null && t != own && t.Fighting && (own == null || t.team != own.team);

        ShipTeam UnderCursor(Vector2 cursor, Camera cam)
        {
            float grow = reach * cam.pixelHeight;
            ShipTeam best = null;
            float bestD = float.MaxValue, bestShipD = float.MaxValue;
            foreach (var t in ShipTeam.All)
            {
                if (!IsEnemy(t) || !TryGetScreenRect(t, cam, out Rect r)) continue;
                // Not Mathf.Max(a, b, c): that one allocates a params array
                float dx = Mathf.Max(Mathf.Max(r.xMin - cursor.x, cursor.x - r.xMax), 0f);
                float dy = Mathf.Max(Mathf.Max(r.yMin - cursor.y, cursor.y - r.yMax), 0f);
                float d = Mathf.Sqrt(dx * dx + dy * dy);
                if (d > grow) continue;
                float shipD = (t.transform.position - transform.position).sqrMagnitude;
                bool asNear = Mathf.Abs(d - bestD) < tie * grow;
                if (best == null || (asNear ? shipD < bestShipD : d < bestD))
                {
                    best = t;
                    bestD = d;
                    bestShipD = shipD;
                }
            }
            return best;
        }

        ShipTeam NearestToCentre(Camera cam)
        {
            Vector2 centre = new Vector2(cam.pixelWidth * 0.5f, cam.pixelHeight * 0.5f);
            ShipTeam best = null;
            float bestD = float.MaxValue;
            foreach (var t in ShipTeam.All)
            {
                if (!IsEnemy(t) || !TryGetScreenRect(t, cam, out Rect r)) continue;
                if (r.center.x < 0f || r.center.x > cam.pixelWidth || r.center.y < 0f || r.center.y > cam.pixelHeight) continue;
                float d = (r.center - centre).sqrMagnitude;
                if (d < bestD) { bestD = d; best = t; }
            }
            return best;
        }

        /// <summary>
        /// The ship's box on the screen (pixels from the bottom-left): hull ends at the waterline and the deck, her
        /// sides amidships and the highest mast top. False when any of it is behind the camera.
        /// </summary>
        public bool TryGetScreenRect(ShipTeam ship, Camera cam, out Rect rect)
        {
            rect = default;
            if (ship == null || cam == null) return false;
            ShipHull hull = ship.Hull;
            float zMin = hull != null ? hull.zMin : -20f, zMax = hull != null ? hull.zMax : 20f;
            float x = hull != null ? hull.centerX : 0f, deck = hull != null ? hull.deckY : 2f;
            float mid = (zMin + zMax) * 0.5f, half = hull != null ? hull.HalfWidthAt(mid) : 5f;
            var (mastZ, top) = MastTop(ship, mid, deck);
            Transform s = ship.transform;
            corners[0] = s.TransformPoint(new Vector3(x, 0f, zMin));
            corners[1] = s.TransformPoint(new Vector3(x, 0f, zMax));
            corners[2] = s.TransformPoint(new Vector3(x, deck, zMin));
            corners[3] = s.TransformPoint(new Vector3(x, deck, zMax));
            corners[4] = s.TransformPoint(new Vector3(x - half, deck, mid));
            corners[5] = s.TransformPoint(new Vector3(x + half, deck, mid));
            corners[6] = s.TransformPoint(new Vector3(x, top, mastZ));
            corners[7] = s.TransformPoint(new Vector3(x, 0f, mid));
            float xMin = float.MaxValue, xMax = float.MinValue, yMin = float.MaxValue, yMax = float.MinValue;
            foreach (var c in corners)
            {
                Vector3 p = cam.WorldToScreenPoint(c);
                if (p.z <= 0.1f) return false;
                xMin = Mathf.Min(xMin, p.x); xMax = Mathf.Max(xMax, p.x);
                yMin = Mathf.Min(yMin, p.y); yMax = Mathf.Max(yMax, p.y);
            }
            rect = Rect.MinMaxRect(xMin, yMin, xMax, yMax);
            return true;
        }

        /// <summary>The highest mast top (ship space), measured once per ship.</summary>
        (float z, float top) MastTop(ShipTeam ship, float mid, float deck)
        {
            if (mastTop.TryGetValue(ship, out var m)) return m;
            m = (mid, deck + fallbackMastHeight);
            if (ship.TryGetComponent(out ShipHitZones zones) && zones.Masts.Count > 0)
            {
                m = zones.Masts[0];
                foreach (var mast in zones.Masts)
                    if (mast.top > m.top) m = mast;
            }
            mastTop[ship] = m;
            return m;
        }
    }
}
