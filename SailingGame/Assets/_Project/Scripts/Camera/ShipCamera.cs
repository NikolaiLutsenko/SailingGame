using SailingGame.Combat;
using SailingGame.Core;
using SailingGame.Ocean;
using UnityEngine;

namespace SailingGame.CameraControl
{
    /// <summary>The camera's modes.</summary>
    public enum CameraMode { Free, Focus, Aim, Fly }

    /// <summary>
    /// Gameplay camera of the player's ship.
    /// Free: orbits your ship — wheel button + mouse: round / up-down (the cursor hides and comes back where it was);
    ///   wheel: distance; Shift + wheel: where the ship sits across the screen. Keeps its angle relative to the
    ///   ship's heading, following her turns a little late.
    /// Focus (right button held 1.5 s on an enemy — again to switch or drop): behind and above your ship, looking
    ///   at the enemy; wheel: distance; Shift + wheel: swings round your ship — she to one edge, the enemy to the
    ///   other (the shift is shared with the free view); the wheel-button look swings back onto her when let go.
    /// Aim (right click; click again to go back — to focus if an enemy is picked): on your deck by the middle mast,
    ///   looking out over the side the camera faced, narrow view; wheel button: look within the side (it stays),
    ///   pushed on past its edge it turns over the deck to the other side; the wheel does nothing. A pick taken
    ///   here keeps the camera on deck.
    /// Fly (V; again V to come back): the camera leaves the ship and flies over the world (FlyMode, MECHANICS.md M10.4);
    ///   the ship's keys and guns are off meanwhile. Works in the active pause.
    /// Shakes with your own broadsides and when your ship is hit (harder on deck); never goes under the waves.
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
        [SerializeField] FlyMode fly = new FlyMode();
        [Tooltip("Seconds the camera glides between the free view and focus")]
        [SerializeField] float blendTime = 0.8f;
        [SerializeField] CameraShake shake = new CameraShake();

        [Header("Water")]
        [Tooltip("Keep the camera at least this high above the waves, m")]
        public float minHeightAboveWater = 1.5f;
        [Tooltip("In free flight keep the camera at least this high above the land, m")]
        public float minHeightAboveLand = 2f;

        /// <summary>The player's camera is in free flight (the ship's keys and guns are off).</summary>
        public static bool Flying { get; private set; }
        /// <summary>The free flight's cruising speed, m/s (for the HUD).</summary>
        public float FlySpeed => fly.Speed;

        /// <summary>The ship the camera follows.</summary>
        public Transform Target => target;
        /// <summary>
        /// Someone else directs the camera (the main menu's shots, M11.8): given the real seconds since the last frame,
        /// returns the pose; the player's input is not read meanwhile. The camera still keeps above the waves and the land.
        /// </summary>
        public System.Func<float, CameraPose> Director;
        float directorLift;
        /// <summary>The picked enemy (null = none).</summary>
        public Transform PickedEnemy => ctx.Target != null ? ctx.Target.transform : null;
        public CameraMode Mode { get; private set; } = CameraMode.Free;

        /// <summary>From the deck, over to a side (+1 the ship's +x side): the pad's wheel (#155), as a push past the edge.</summary>
        public void DeckSide(float side) => aim.FlipTo(side);

        /// <summary>The orbit over to look out on a side (+1 the ship's +x one): the pad's wheel (#155), gliding.</summary>
        public void FreeSide(float side) => free.LookSide(side);
        /// <summary>The wheel button is held: the mouse looks round (aiming should hold still meanwhile).</summary>
        public bool IsLooking => input.Looking;

        static readonly string[] ModeNames = System.Enum.GetNames(typeof(CameraMode));

        readonly CameraContext ctx = new CameraContext();
        Camera cam;
        Transform boundShip;
        ShipCannons cannons;
        TargetSelector selector;
        CameraPose lastPose, blendFrom;
        Vector3 blendFromOffset;
        float blendT = 1f;

        /// <summary>The scene's zero has moved.</summary>
        void Carry(Vector3 by)
        {
            lastPose.position += by;
            fly.Carry(by);
        }

        void OnEnable()
        {
            World.SceneZero.Moved += Carry;
            cam = GetComponent<Camera>();
            // A NaN or infinite pixel from any shader would be smeared by the bloom into a white block over half the
            // screen: the camera replaces such pixels before post-processing
            var urp = cam != null ? cam.GetComponent<UnityEngine.Rendering.Universal.UniversalAdditionalCameraData>() : null;
            if (urp != null) urp.stopNaN = true;
            if (GetComponent<RigSeeThrough>() == null) gameObject.AddComponent<RigSeeThrough>();
            Bind();
            CannonballSystem.HitShip += OnHit;
            SailingGame.Ship.ShipCollisions.Collided += OnCollided;
            SailingGame.Ship.ShipCollisions.HitShore += OnHitShore;
            SailingGame.Ship.ShipCollisions.Shoal += OnShoal;
            SailingGame.Ship.ShipDamage.MagazineExploded += OnBlast;
        }

        void OnDisable()
        {
            World.SceneZero.Moved -= Carry;
            CannonballSystem.HitShip -= OnHit;
            SailingGame.Ship.ShipCollisions.Collided -= OnCollided;
            SailingGame.Ship.ShipCollisions.HitShore -= OnHitShore;
            SailingGame.Ship.ShipCollisions.Shoal -= OnShoal;
            SailingGame.Ship.ShipDamage.MagazineExploded -= OnBlast;
            if (cannons != null) cannons.Fired -= OnFired;
            cannons = null;
            boundShip = null;
            input.Release();
            Flying = false;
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
            // The picked enemy lives on the ship (the scene builder puts it there with its HUD; aiming reads it too);
            // without it the camera can't pick, so a ship lacking it gets a bare one
            if (!target.TryGetComponent(out selector)) selector = target.gameObject.AddComponent<TargetSelector>();
            SetMode(CameraMode.Free);
            Flying = false;
            blendT = 1f;
            free.Reset(ctx);
        }

        void OnFired(Cannon c) => shake.OnGunFired();

        void OnHit(CannonballSystem.ShipHit h)
        {
            if (h.ship != null && target != null && h.ship.gameObject == target.gameObject && !h.exit) shake.OnShipHit();
        }

        /// <summary>Your ship ran into another or was run into: a jolt as hard as the blow.</summary>
        void OnCollided(SailingGame.Ship.ShipCollisions.Impact i)
        {
            if (target == null) return;
            var go = target.gameObject;
            if ((i.striker != null && i.striker.gameObject == go) || (i.struck != null && i.struck.gameObject == go))
                shake.OnCollision(i.energy);
        }

        /// <summary>A magazine blew up: the nearer the camera, the harder the jolt (M3.11).</summary>
        void OnBlast(SailingGame.Ship.ShipDamage ship, Vector3 at) =>
            shake.OnBlast(Mathf.Lerp(0.75f, 0.15f, Mathf.InverseLerp(30f, 400f, Vector3.Distance(transform.position, at))));

        /// <summary>Your ship struck the ground (M16.5): the same jolt, by the blow's energy.</summary>
        void OnHitShore(SailingGame.Ship.ShipCollisions.ShoreImpact i)
        {
            if (target != null && i.ship != null && i.ship.gameObject == target.gameObject) shake.OnCollision(i.energy);
        }

        /// <summary>Your big ship ran onto a shoal (M16.6): a jolt by her speed.</summary>
        void OnShoal(SailingGame.Ship.ShipCollisions.ShoalEvent e)
        {
            var c = SailingGame.Ship.ShipCollisions.Instance;
            if (e.on && c != null && e.speed >= c.shoalThudSpeed && target != null && e.ship != null && e.ship.gameObject == target.gameObject)
                shake.OnCollision(0.1f * e.speed * e.speed);
        }

        void LateUpdate()
        {
            if (target == null) return;
            using var perf = PerfTimer.Measure("Camera");
            if (target != boundShip) Bind();
            float dt = Time.unscaledDeltaTime;

            if (Director != null)
            {
                CameraPose dp = Director(dt);
                // above the waves, but calmly: a crest lifts it at once, it settles back over seconds (no bob, M11.8)
                float y0 = dp.position.y;
                KeepAboveWater(ref dp);
                KeepAboveLand(ref dp);
                directorLift = Mathf.Max(dp.position.y - y0, directorLift * Mathf.Exp(-dt / 3f));
                dp.position.y = y0 + directorLift;
                lastPose = dp;
                transform.SetPositionAndRotation(dp.position, dp.rotation);
                cam.fieldOfView = dp.fov;
                return;
            }

            if (input.FlyToggle())
            {
                if (Mode == CameraMode.Fly) LeaveFly();
                else EnterFly();
            }
            if (Mode == CameraMode.Fly)
            {
                CameraPose fp = fly.Tick(input.ReadFly(), dt);
                Vector3 before = fp.position;
                KeepAboveWater(ref fp);
                KeepAboveLand(ref fp);
                if (fp.position != before) fly.Correct(fp.position);
                lastPose = fp;
                transform.SetPositionAndRotation(fp.position, fp.rotation);
                cam.fieldOfView = fp.fov;
                return;
            }

            CameraInputFrame frame = input.Read();
            // the pad's ✕ (#155, M10.9): tapped — 40 → 165 → 260 → 40 m (on the deck: off it to 40 m); held — the deck and back
            if (frame.deck && GunLaying.KeysOn)
            {
                frame.click = true;   // held ✕: the deck, or off it back to the view as it was (angle, height, distance; #166)
            }
            else if (frame.zoomStep && GunLaying.KeysOn)
            {
                if (Mode == CameraMode.Aim) { frame.zoomStep = false; frame.click = true; free.PadNear(); }
            }
            UpdateTarget(frame);
            // Aim is entered and left by a click, sharply; free and focus follow the pick, gliding
            // In battle with GunLaying no focus view (user 2026-12-14): the pick stays (the lead, the arrow), the camera on her
            CameraMode orbit = ctx.Target != null && !GunLaying.KeysOn ? CameraMode.Focus : CameraMode.Free;
            if (frame.click)
            {
                input.Release();
                input.ResetButtons();
                frame.look = false;
                SwitchTo(Mode == CameraMode.Aim ? orbit : CameraMode.Aim, false);
            }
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
            if (frame.pickTarget) selector.Toggle(frame.cursor, cam);
            if (frame.nextTarget) selector.Next();               // the pad's ○ (#155)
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
            SetMode(mode);
        }

        void EnterFly()
        {
            Debug.Log($"[Camera] mode {Mode} → Fly", this);
            input.Release();
            selector.CancelHold();
            fly.Enter(lastPose);
            SetMode(CameraMode.Fly);
            Flying = true;
        }

        /// <summary>Back to the ship: glides from where the flight ended to the orbit (or the focus on the picked enemy).</summary>
        void LeaveFly()
        {
            input.Release();
            input.ResetButtons();
            Flying = false;
            Mode = CameraMode.Free;   // (SwitchTo logs the change from Free; the glide starts from the flight's last pose)
            SwitchTo(ctx.Target != null && !GunLaying.KeysOn ? CameraMode.Focus : CameraMode.Free, true);
            blendTime0 = blendTime;
            blendTime = flyReturnTime;
        }

        [Tooltip("Seconds the camera glides back to the ship after the free flight")]
        [SerializeField] float flyReturnTime = 1.2f;
        float blendTime0 = -1f;

        /// <summary>In free flight: never inside an island.</summary>
        void KeepAboveLand(ref CameraPose pose)
        {
            var map = SailingGame.World.IslandMap.Instance;
            if (map != null && map.GroundAt(pose.position, out float ground))
                pose.position.y = Mathf.Max(pose.position.y, ground + minHeightAboveLand);
        }

        /// <summary>The mode, also for the performance log (which shows how long each one held).</summary>
        void SetMode(CameraMode mode)
        {
            Mode = mode;
            PerfTimer.SetState("camera", ModeNames[(int)mode]);
        }

        CameraPose Blend(CameraPose pose, float dt)
        {
            if (blendT >= 1f) return pose;
            blendT = Mathf.Min(1f, blendT + dt / Mathf.Max(blendTime, 0.01f));
            if (blendT >= 1f && blendTime0 >= 0f) { blendTime = blendTime0; blendTime0 = -1f; }   // the long glide back from the flight is over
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

        /// <summary>
        /// The deck-aim capture (-captureDeckAim, IslandViewCapture): onto the deck looking over the side nearer
        /// <paramref name="facing"/> (world), the enemy <paramref name="pick"/> picked or none. Returns the spot's report.
        /// </summary>
        public string AimFromDeck(Vector3 facing, SailingGame.Ship.ShipTeam pick)
        {
            if (target == null) return "";
            if (target != boundShip) Bind();
            if (selector != null) selector.Set(pick);
            ctx.Target = selector != null ? selector.Current : pick;
            Debug.Log($"[Camera] mode {Mode} → {CameraMode.Aim} (capture)", this);
            blendT = 1f;
            aim.Enter(ctx, facing);
            SetMode(CameraMode.Aim);
            return aim.LastReport;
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
