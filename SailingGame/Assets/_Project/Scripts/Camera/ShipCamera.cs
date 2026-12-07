using SailingGame.Combat;
using SailingGame.Core;
using SailingGame.Ocean;
using UnityEngine;

namespace SailingGame.CameraControl
{
    /// <summary>The camera's modes.</summary>
    public enum CameraMode { Free, Focus, Aim }

    /// <summary>
    /// Gameplay camera of the player's ship.
    /// Free: orbits your ship — wheel button + mouse: round / up-down (the cursor hides and comes back where it was);
    ///   wheel: distance; Shift + wheel: where the ship sits across the screen. Keeps its angle relative to the
    ///   ship's heading, following her turns a little late.
    /// Shakes a little with your own broadsides and harder when your ship is hit; never goes under the waves.
    /// </summary>
    [RequireComponent(typeof(Camera))]
    public class ShipCamera : MonoBehaviour
    {
        [Tooltip("The player's ship")]
        public Transform target;

        [SerializeField] CameraInput input = new CameraInput();
        [SerializeField] FreeMode free = new FreeMode();
        [SerializeField] CameraShake shake = new CameraShake();

        [Header("Water")]
        [Tooltip("Keep the camera at least this high above the waves, m")]
        public float minHeightAboveWater = 1.5f;

        /// <summary>The ship the camera follows.</summary>
        public Transform Target => target;
        public CameraMode Mode { get; private set; } = CameraMode.Free;
        /// <summary>The wheel button is held: the mouse looks round (aiming should hold still meanwhile).</summary>
        public bool IsLooking => input.Looking;

        readonly CameraContext ctx = new CameraContext();
        Camera cam;
        Transform boundShip;
        ShipCannons cannons;

        void OnEnable()
        {
            cam = GetComponent<Camera>();
            Bind();
            CannonballSystem.HitShip += OnHit;
        }

        void OnDisable()
        {
            CannonballSystem.HitShip -= OnHit;
            if (cannons != null) cannons.Fired -= OnFired;
            cannons = null;
            boundShip = null;
            input.Release();
        }

        void Bind()
        {
            ctx.Bind(cam, target);
            boundShip = target;
            var c = target != null ? target.GetComponent<ShipCannons>() : null;
            if (c != cannons)
            {
                if (cannons != null) cannons.Fired -= OnFired;
                cannons = c;
                if (cannons != null) cannons.Fired += OnFired;
            }
            if (target == null) return;
            // The picked enemy lives on the ship (aiming and the HUD read it too); scenes built before it get one here
            if (!target.TryGetComponent(out TargetSelector _)) target.gameObject.AddComponent<TargetSelector>();
            free.Reset(ctx);
        }

        void OnFired(Cannon c) => shake.OnGunFired();

        void OnHit(CannonballSystem.ShipHit h)
        {
            if (h.ship != null && target != null && h.ship.gameObject == target.gameObject && !h.exit) shake.OnShipHit();
        }

        void LateUpdate()
        {
            if (target == null) return;
            using var perf = PerfTimer.Measure("Camera");
            if (target != boundShip) Bind();
            float dt = Time.unscaledDeltaTime;

            CameraInputFrame frame = input.Read();
            CameraPose pose = free.Tick(ctx, frame, dt);

            KeepAboveWater(ref pose);
            transform.SetPositionAndRotation(pose.position, pose.rotation * shake.Tick(dt, 1f));
            cam.fieldOfView = pose.fov;
        }

        void KeepAboveWater(ref CameraPose pose)
        {
            var ocean = OceanFFT.Instance;
            if (ocean == null) return;
            pose.position.y = Mathf.Max(pose.position.y, ocean.GetWaterHeight(pose.position) + minHeightAboveWater);
        }

        /// <summary>Places the camera at its start place without smoothing (also usable in edit mode).</summary>
        public void SnapToConfigured()
        {
            if (cam == null) cam = GetComponent<Camera>();
            Bind();
            if (target == null) return;
            CameraPose pose = free.Tick(ctx, new CameraInputFrame { holdProgress = -1f }, 0f);
            transform.SetPositionAndRotation(pose.position, pose.rotation);
        }
    }
}
