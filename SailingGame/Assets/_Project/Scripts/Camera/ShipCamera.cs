using SailingGame.Combat;
using SailingGame.Core;
using SailingGame.Ocean;
using SailingGame.UI;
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
    /// Focus (right button held 1.5 s on an enemy — again to switch or drop): behind and above your ship, looking
    ///   at the enemy; the same controls, the wheel-button look swings back onto her when let go.
    /// Aim (right click; click again to go back — to focus if an enemy is picked): on your deck at the rail, looking
    ///   out over the side the camera faced, narrow view; wheel button: look within the side, push on past its edge
    ///   to flip sides; the wheel does nothing. A pick taken here keeps the camera on deck.
    /// Shakes a little with your own broadsides and harder when your ship is hit; never goes under the waves.
    /// </summary>
    [RequireComponent(typeof(Camera))]
    public class ShipCamera : MonoBehaviour
    {
        [Tooltip("The player's ship")]
        public Transform target;

        [SerializeField] CameraInput input = new CameraInput();
        [SerializeField] FreeMode free = new FreeMode();
        [SerializeField] FocusMode focus = new FocusMode();
        [SerializeField] DeckAimMode aim = new DeckAimMode();
        [Tooltip("Seconds the camera glides between the free view and focus")]
        [SerializeField] float blendTime = 0.8f;
        [SerializeField] CameraShake shake = new CameraShake();

        [Header("Water")]
        [Tooltip("Keep the camera at least this high above the waves, m")]
        public float minHeightAboveWater = 1.5f;

        /// <summary>The ship the camera follows.</summary>
        public Transform Target => target;
        /// <summary>The picked enemy (null = none).</summary>
        public Transform PickedEnemy => ctx.Target != null ? ctx.Target.transform : null;
        public CameraMode Mode { get; private set; } = CameraMode.Free;
        /// <summary>The wheel button is held: the mouse looks round (aiming should hold still meanwhile).</summary>
        public bool IsLooking => input.Looking;

        readonly CameraContext ctx = new CameraContext();
        Camera cam;
        Transform boundShip;
        ShipCannons cannons;
        TargetSelector selector;
        CameraPose lastPose, blendFrom;
        Vector3 blendFromOffset;
        float blendT = 1f;

        void OnEnable()
        {
            cam = GetComponent<Camera>();
            // A NaN or infinite pixel from any shader would be smeared by the bloom into a white block over half the
            // screen: the camera replaces such pixels before post-processing
            var urp = cam != null ? cam.GetComponent<UnityEngine.Rendering.Universal.UniversalAdditionalCameraData>() : null;
            if (urp != null) urp.stopNaN = true;
            if (GetComponent<RigSeeThrough>() == null) gameObject.AddComponent<RigSeeThrough>();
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
            // The picked enemy and its HUD live on the ship (aiming reads the pick too); scenes built before them
            // get them here
            if (!target.TryGetComponent(out selector)) selector = target.gameObject.AddComponent<TargetSelector>();
            if (!target.TryGetComponent(out TargetingHud _)) target.gameObject.AddComponent<TargetingHud>();
            Mode = CameraMode.Free;
            blendT = 1f;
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
            UpdateTarget(frame);
            // Aim is entered and left by a click, sharply; free and focus follow the pick, gliding
            CameraMode orbit = ctx.Target != null ? CameraMode.Focus : CameraMode.Free;
            if (frame.click) SwitchTo(Mode == CameraMode.Aim ? orbit : CameraMode.Aim, false);
            else if (Mode != CameraMode.Aim && orbit != Mode) SwitchTo(orbit, true);

            CameraPose pose = Mode switch
            {
                CameraMode.Focus => focus.Tick(ctx, frame, dt),
                CameraMode.Aim => aim.Tick(ctx, frame, dt),
                _ => free.Tick(ctx, frame, dt),
            };
            pose = Blend(pose, dt);
            KeepAboveWater(ref pose);
            lastPose = pose;
            float shakeScale = Mode == CameraMode.Aim ? aim.shakeScale : 1f;
            transform.SetPositionAndRotation(pose.position, pose.rotation * shake.Tick(dt, shakeScale));
            cam.fieldOfView = pose.fov;
        }

        /// <summary>Right button held: the selector previews what the hold will do, and acts when it completes.</summary>
        void UpdateTarget(in CameraInputFrame frame)
        {
            if (frame.holdDone) selector.Commit(frame.cursor, cam);
            else if (frame.holdProgress >= 0f) selector.Hold(frame.holdProgress, frame.cursor, cam);
            else selector.CancelHold();
            ctx.Target = selector.Current;
        }

        void SwitchTo(CameraMode mode, bool glide)
        {
            Debug.Log($"[Camera] mode {Mode} → {mode}", this);
            // Glide from where the camera is now, kept relative to your ship so the glide doesn't lag behind her
            blendFrom = lastPose;
            blendFromOffset = lastPose.position - target.position;
            blendT = glide ? 0f : 1f;
            if (mode == CameraMode.Focus) focus.Enter(ctx);
            else if (mode == CameraMode.Aim) aim.Enter(ctx, lastPose.rotation * Vector3.forward);
            else free.Resume(ctx);
            Mode = mode;
        }

        CameraPose Blend(CameraPose pose, float dt)
        {
            if (blendT >= 1f) return pose;
            blendT = Mathf.Min(1f, blendT + dt / Mathf.Max(blendTime, 0.01f));
            CameraPose from = blendFrom;
            from.position = target.position + blendFromOffset;
            return CameraPose.Lerp(from, pose, Mathf.SmoothStep(0f, 1f, blendT));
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
            lastPose = pose;
            transform.SetPositionAndRotation(pose.position, pose.rotation);
        }
    }
}
