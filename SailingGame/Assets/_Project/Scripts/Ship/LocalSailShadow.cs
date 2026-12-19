using System.Collections.Generic;
using SailingGame.AI;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace SailingGame.Ship
{
    /// <summary>Ship-centred sun shadows for sail canvas, independent of the scene's cascades.</summary>
    internal static class LocalSailShadow
    {
        const float Width = 136f;
        const float BlendWidth = 50f;
        const float FadeStart = 1100f;
        const float FadeEnd = 1500f;
        const float RetainDistance = 10f;
        const int OffscreenRetainFrames = 20;
        // #250: the nearest map 1024, not 2048 to 200 m (the user, 2026-12-18): a quarter of the texels to fill and keep
        static readonly int[] Resolutions = { 1024, 512, 256, 128 };
        static readonly float[] BlendStarts = { 400f, 600f, 800f };
        // #250 (the maps cost the main thread 0.5 ms a frame in a duel, each caster a draw of its own): a ship's list of
        // casters is made again CasterPace times a second, not every frame; another ship's map past RedrawNear m is
        // drawn again every 2nd frame, past RedrawFar m every 3rd (the player's own ship: every frame). A map not drawn
        // is a few frames old and goes with the ship (Bind). It is bound to the sails every frame all the same:
        // ShipSails.PushShaderState sets their whole property block and wipes it (the shadows blinked, 2026-12-18)
        const float CasterPace = 5f, RedrawNear = 200f, RedrawFar = 600f;
        // #250 (a 10 on 10: 0.77 ms): in a fleet only the player's ship and the NearestCount others nearest the camera go by
        // the distances above; the rest are drawn every 2nd frame past FleetNear m, every 3rd past RedrawNear, every 6th past RedrawFar
        const int NearestCount = 2;
        const float FleetNear = 100f;
        static int shipCount;
        internal static bool EveryFrame, ShowInfo;
        internal static int FixedResolution { get; private set; }

        internal static void SetResolution(int resolution)
        {
            if (FixedResolution == resolution) return;
            FixedResolution = resolution;
            // Manual mode uses just slot zero, at any distance.
            foreach (var state in Ships.Values)
            {
                state.ClearReceiver();
                state.ReleaseMaps();
            }
        }

        static GUIStyle infoStyle;
        internal static void DrawInfo()
        {
            if (!ShowInfo || Event.current.type != EventType.Repaint) return;
            var camera = Camera.main;
            if (!camera) return;
            infoStyle ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter,
                fontStyle = FontStyle.Bold, padding = new RectOffset() };
            int size = infoStyle.fontSize = Mathf.Clamp(Screen.height / 75, 12, 24);
            foreach (var state in Ships.Values)
            {
                var origin = state.Ship.transform.position;
                var point = camera.WorldToScreenPoint(origin + Vector3.up * 42f);
                if (point.z <= 0 || point.y > Screen.height || point.y < 0)
                    point = camera.WorldToScreenPoint(origin);
                if (point.z <= 0 || point.x < 0 || point.x > Screen.width || point.y < 0 || point.y > Screen.height) continue;
                var rect = new Rect(Mathf.Clamp(point.x - 10 * size, 0, Screen.width - 20 * size),
                    Mathf.Clamp(Screen.height - point.y - size, 0, Screen.height - 2 * size), 20 * size, 2 * size);
                GUI.DrawTexture(rect, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f,
                    new Color(0f, 0f, 0f, 0.8f), 0f, 4f);
                GUI.Label(rect, $"{Vector3.Distance(camera.transform.position, origin):0} м  ·  {state.Info}", infoStyle);
            }
        }

        static readonly int CameraEnabledId = Shader.PropertyToID("_LocalSailShadowCameraEnabled");
        static readonly int MapId = Shader.PropertyToID("_LocalSailShadowMap");
        static readonly int MatrixId = Shader.PropertyToID("_LocalSailWorldToShadow");
        static readonly int ParamsId = Shader.PropertyToID("_LocalSailShadowParams");
        static readonly int FarMapId = Shader.PropertyToID("_LocalSailShadowFarMap");
        static readonly int FarMatrixId = Shader.PropertyToID("_LocalSailFarWorldToShadow");
        static readonly int DetailId = Shader.PropertyToID("_LocalSailShadowDetail");
        static readonly int LightDirectionId = Shader.PropertyToID("_LightDirection");
        static readonly int BiasId = Shader.PropertyToID("_ShadowBias");

        static readonly Dictionary<ShipSails, ShipShadow> Ships = new Dictionary<ShipSails, ShipShadow>();
        static readonly List<ShipShadow> Visible = new List<ShipShadow>();
        static readonly List<Material> Materials = new List<Material>();
        static readonly Plane[] Frustum = new Plane[6];
        static readonly MaterialPropertyBlock ReceiverBlock = new MaterialPropertyBlock();
        static readonly Pass LocalPass = new Pass();
        static BattleManager battle;

        /// <summary>PerfSweep step "localSailShadows" (#250): the ships' own sail shadow maps not drawn.</summary>
        internal static bool SweepOff;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void Initialize()
        {
            RenderPipelineManager.beginCameraRendering -= OnCamera;
            foreach (var state in Ships.Values) state.ReleaseMaps();
            Ships.Clear();
            Visible.Clear();
            Materials.Clear();
            battle = null;
            FixedResolution = 0;
            EveryFrame = ShowInfo = false;
            infoStyle = null;
            RenderPipelineManager.beginCameraRendering += OnCamera;
        }

        internal static void Register(ShipSails ship)
        {
            if (!Ships.ContainsKey(ship)) Ships.Add(ship, new ShipShadow(ship));
        }

        internal static void Unregister(ShipSails ship)
        {
            if (!Ships.TryGetValue(ship, out var state)) return;
            state.ClearReceiver();
            state.ReleaseMaps();
            Ships.Remove(ship);
        }

        static void OnCamera(ScriptableRenderContext context, Camera camera)
        {
            bool mainCamera = camera.cameraType == CameraType.Game && camera == Camera.main;
            var sun = RenderSettings.sun;
            bool enabled = mainCamera && sun != null && sun.isActiveAndEnabled && sun.type == LightType.Directional &&
                           sun.shadows != LightShadows.None && !SweepOff;
            Shader.SetGlobalFloat(CameraEnabledId, enabled ? 1f : 0f);
            if (!mainCamera) return;
            using var perf = SailingGame.Core.PerfTimer.Measure("SailShadow");   // #265: the receivers' binding and the maps' lists, on the main thread
            if (!enabled)
            {
                foreach (var state in Ships.Values)
                {
                    state.ClearReceiver();
                    state.ReleaseMaps();
                }
                return;
            }
            if (Ships.Count == 0) return;

            Visible.Clear();
            GeometryUtility.CalculateFrustumPlanes(camera, Frustum);
            Vector3 eye = camera.transform.position;
            Vector3 towardSun = -sun.transform.forward;
            if (battle == null) battle = Object.FindFirstObjectByType<BattleManager>();
            var player = battle != null ? battle.player : null;

            foreach (var state in Ships.Values)
            {
                state.Distance = Vector3.Distance(eye, state.Ship.transform.position);
                state.IsPlayer = player != null && player.transform == state.Ship.transform;
            }
            foreach (var state in Ships.Values)
            {
                int nearer = 0;
                foreach (var other in Ships.Values)
                    if (!other.IsPlayer && other.Distance < state.Distance) nearer++;
                state.InFleet = nearer >= NearestCount;
                bool seen;
                using (SailingGame.Core.PerfTimer.Measure("SailShadow.Seen"))
                    seen = state.Distance < FadeEnd && state.HasVisibleSails(camera.cullingMask);
                if (seen)
                {
                    if (state.KeepsItsMap()) { state.Bind(sun.shadowStrength); continue; }
                    if (state.PrepareCasters(towardSun))
                    {
                        Visible.Add(state);
                        continue;
                    }
                }
                state.ClearReceiver();
                if (state.Distance > FadeEnd + RetainDistance ||
                    Time.frameCount - state.LastVisibleFrame > OffscreenRetainFrames)
                    state.ReleaseMaps();
            }

            if (Visible.Count == 0) return;
            Visible.Sort(ComparePriority);
            foreach (var state in Visible)
                state.PrepareMaps(towardSun, sun.shadowStrength);
            camera.GetUniversalAdditionalCameraData().scriptableRenderer?.EnqueuePass(LocalPass);
        }

        static int ComparePriority(ShipShadow left, ShipShadow right)
        {
            if (left.IsPlayer != right.IsPlayer) return left.IsPlayer ? -1 : 1;
            return left.Distance.CompareTo(right.Distance);
        }

        static (int tier, float blend) SelectTier(float distance)
        {
            if (FixedResolution != 0) return (0, 0f);
            for (int tier = 0; tier < BlendStarts.Length; tier++)
            {
                float start = BlendStarts[tier];
                if (distance <= start) return (tier, 0f);
                if (distance < start + BlendWidth)
                    return (tier, Mathf.SmoothStep(0f, 1f, (distance - start) / BlendWidth));
            }
            return (Resolutions.Length - 1, 0f);
        }

        struct Caster
        {
            public Renderer renderer;
            public Material material;
            public int submesh, pass;
        }

        sealed class ShadowMap
        {
            public readonly RTHandle Texture;
            public readonly float Texel;
            public Matrix4x4 View, WorldToShadow;

            public ShadowMap(int resolution)
            {
                Texel = 1f / resolution;
                Texture = RTHandles.Alloc(resolution, resolution, depthBufferBits: DepthBits.Depth16,
                    filterMode: FilterMode.Bilinear, wrapMode: TextureWrapMode.Clamp, isShadowMap: true,
                    name: "Ship sail shadow map");
            }

            public void Place(Vector3 center, Vector3 towardSun)
            {
                View = ShadowView(center, towardSun, Width * Texel);
                WorldToShadow = ShadowTextureMatrix(View);
            }
        }

        sealed class ShipShadow
        {
            readonly ShadowMap[] maps = new ShadowMap[Resolutions.Length];
            Renderer[] shipParts;
            bool bound;
            public readonly ShipSails Ship;
            public readonly List<Caster> Casters = new List<Caster>();
            public float Distance;
            public bool IsPlayer, InFleet;   // InFleet: others are nearer, her map is drawn less often
            public int LastVisibleFrame;
            public Vector3 TowardSun;
            public ShadowMap MainMap { get; private set; }
            public ShadowMap FarMap { get; private set; }

            readonly int order = shipCount++;   // the ships take turns: not all redrawn in the same frame
            int drawnFrame = -1000, drawnTier = -1;
            bool drawnBlending;
            Matrix4x4 drawnPose;   // the ship's place when her map was drawn
            float castersAt = float.NegativeInfinity;

            int Interval
            {
                get
                {
                    if (EveryFrame || IsPlayer || Distance <= (InFleet ? FleetNear : RedrawNear)) return 1;
                    if (!InFleet) return Distance > RedrawFar ? 3 : 2;
                    return Distance > RedrawFar ? 6 : Distance > RedrawNear ? 3 : 2;
                }
            }
            public string Info
            {
                get
                {
                    if (!bound || MainMap == null) return "без локальної мапи";
                    string mapsText = MainMap.Texture.rt.width.ToString();
                    if (FarMap != null) mapsText += $" → {FarMap.Texture.rt.width}";
                    return mapsText + (Interval == 1 ? "  ·  щокадру" : $"  ·  кожен {Interval}-й кадр");
                }
            }

            public ShipShadow(ShipSails ship) => Ship = ship;

            /// <summary>Another ship far enough, her map drawn a frame or two ago for the same stretch of distance: not
            /// drawn this frame.</summary>
            public bool KeepsItsMap()
            {
                if (!bound || MainMap == null || Interval == 1) return false;
                var (tier, blend) = SelectTier(Distance);
                if (tier != drawnTier || blend > 0f != drawnBlending) return false;
                int every = Interval, frame = Time.frameCount;
                if (frame - drawnFrame >= every || (frame + order) % every == 0) return false;
                LastVisibleFrame = frame;
                return true;
            }

            public bool HasVisibleSails(int cullingMask)
            {
                foreach (var sail in Ship.SailRenderers)
                    if (sail != null && sail.enabled && sail.gameObject.activeInHierarchy &&
                        (cullingMask & (1 << sail.gameObject.layer)) != 0 && GeometryUtility.TestPlanesAABB(Frustum, sail.bounds))
                        return true;
                return false;
            }

            public bool PrepareCasters(Vector3 towardSun)
            {
                float now = Time.unscaledTime;
                if (Casters.Count > 0 && now >= castersAt && now - castersAt < 1f / CasterPace) return true;
                castersAt = now;
                Casters.Clear();
                float sailBottom = float.PositiveInfinity;
                foreach (var sail in Ship.SailRenderers)
                {
                    if (AddCaster(sail)) sailBottom = Mathf.Min(sailBottom, sail.bounds.min.y);
                }
                if (Casters.Count == 0) return false;

                if (shipParts == null)
                {
                    var group = Ship.GetComponentInChildren<LODGroup>(true);
                    shipParts = group != null && group.lodCount > 1
                        ? group.GetLODs()[1].renderers
                        : System.Array.FindAll<Renderer>(Ship.GetComponentsInChildren<MeshRenderer>(true),
                            part => part.shadowCastingMode == ShadowCastingMode.ShadowsOnly);
                }
                foreach (var part in shipParts)
                    if (part != null && (towardSun.y <= 0f || part.bounds.max.y >= sailBottom))
                        AddCaster(part);
                return true;
            }

            bool AddCaster(Renderer renderer)
            {
                if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy ||
                    renderer.shadowCastingMode == ShadowCastingMode.Off) return false;
                int first = Casters.Count;
                renderer.GetSharedMaterials(Materials);
                for (int submesh = 0; submesh < Materials.Count; submesh++)
                {
                    var material = Materials[submesh];
                    if (material == null || !material.GetShaderPassEnabled("ShadowCaster")) continue;
                    int pass = material.FindPass("ShadowCaster");
                    if (pass >= 0) Casters.Add(new Caster { renderer = renderer, material = material, submesh = submesh, pass = pass });
                }
                return Casters.Count != first;
            }

            public void PrepareMaps(Vector3 towardSun, float strength)
            {
                LastVisibleFrame = Time.frameCount;
                TowardSun = towardSun;
                var (tier, blend) = SelectTier(Distance);
                bool blending = blend > 0f;
                drawnFrame = Time.frameCount; drawnTier = tier; drawnBlending = blending;
                MainMap = maps[tier] ??= new ShadowMap(FixedResolution != 0 ? FixedResolution : Resolutions[tier]);
                FarMap = blending ? (maps[tier + 1] ??= new ShadowMap(Resolutions[tier + 1])) : null;

                Vector3 center = Ship.transform.position + Vector3.up * 25f;
                MainMap.Place(center, towardSun);
                FarMap?.Place(center, towardSun);
                drawnPose = Ship.transform.localToWorldMatrix;
                Bind(strength);

                if (FixedResolution != 0) return;
                // Keep maps near a boundary for reuse, but draw only the maps with weight this frame.
                for (int i = 0; i < maps.Length; i++)
                {
                    float start = i == 0 ? 0f : BlendStarts[i - 1];
                    float end = i == BlendStarts.Length ? FadeEnd : BlendStarts[i] + BlendWidth;
                    if (Distance < start - RetainDistance || Distance > end + RetainDistance)
                        ReleaseMap(i);
                }
            }

            /// <summary>Gives the sails her map, every frame. One drawn some frames ago is read where the ship was then: her
            /// way and her roll since are taken off, so the shadow stays on the canvas.</summary>
            public void Bind(float strength)
            {
                using var perf = SailingGame.Core.PerfTimer.Measure("SailShadow.Bind");
                float blend = SelectTier(Distance).blend;
                Matrix4x4 since = drawnFrame == Time.frameCount ? Matrix4x4.identity : drawnPose * Ship.transform.worldToLocalMatrix;
                float weight = Mathf.SmoothStep(1f, 0f, Mathf.InverseLerp(FadeStart, FadeEnd, Distance));
                foreach (var sail in Ship.SailRenderers)
                {
                    if (sail == null || !sail.enabled || !sail.gameObject.activeInHierarchy) continue;
                    sail.GetPropertyBlock(ReceiverBlock);
                    ReceiverBlock.SetTexture(MapId, MainMap.Texture.rt);
                    ReceiverBlock.SetMatrix(MatrixId, MainMap.WorldToShadow * since);
                    ReceiverBlock.SetVector(ParamsId, new Vector4(weight, MainMap.Texel, 1f / Width, strength));
                    ReceiverBlock.SetTexture(FarMapId, (FarMap ?? MainMap).Texture.rt);
                    if (FarMap != null) ReceiverBlock.SetMatrix(FarMatrixId, FarMap.WorldToShadow * since);
                    ReceiverBlock.SetVector(DetailId, new Vector4(FarMap?.Texel ?? 0f, blend, 0f, 0f));
                    sail.SetPropertyBlock(ReceiverBlock);
                }
                bound = true;
            }

            public void ClearReceiver()
            {
                if (!bound) return;
                foreach (var sail in Ship.SailRenderers)
                {
                    if (sail == null) continue;
                    sail.GetPropertyBlock(ReceiverBlock);
                    ReceiverBlock.SetVector(ParamsId, Vector4.zero);
                    sail.SetPropertyBlock(ReceiverBlock);
                }
                bound = false;
            }

            void ReleaseMap(int tier)
            {
                maps[tier]?.Texture.Release();
                maps[tier] = null;
            }

            public void ReleaseMaps()
            {
                for (int tier = 0; tier < maps.Length; tier++) ReleaseMap(tier);
                MainMap = FarMap = null;
            }
        }

        sealed class Pass : ScriptableRenderPass
        {
            readonly List<int> publishedMaps = new List<int>();
            sealed class PassData
            {
                public List<Caster> casters;
                public Matrix4x4 view, cameraView, cameraProjection;
                public Vector3 towardSun;
            }

            public Pass() => renderPassEvent = RenderPassEvent.AfterRenderingShadows;

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                var camera = frameData.Get<UniversalCameraData>();
                Matrix4x4 cameraView = camera.GetViewMatrix();
                Matrix4x4 cameraProjection = camera.GetProjectionMatrix();
                int slot = 0;
                foreach (var state in Visible)
                {
                    RecordMap(graph, state, state.MainMap, cameraView, cameraProjection, slot++);
                    if (state.FarMap != null)
                        RecordMap(graph, state, state.FarMap, cameraView, cameraProjection, slot++);
                }
            }

            void RecordMap(RenderGraph graph, ShipShadow state, ShadowMap map, Matrix4x4 cameraView,
                           Matrix4x4 cameraProjection, int slot)
            {
                var tex = graph.ImportTexture(map.Texture, new ImportResourceParams { clearOnFirstUse = true });
                using var builder = graph.AddRasterRenderPass<PassData>("Local sail shadow", out var data);
                data.casters = state.Casters;
                data.towardSun = state.TowardSun;
                data.view = map.View;
                data.cameraView = cameraView;
                data.cameraProjection = cameraProjection;
                builder.SetRenderAttachmentDepth(tex, AccessFlags.Write);
                // URP's draw passes track global graph resources. The receiver binds the same texture per sail.
                if (slot == publishedMaps.Count) publishedMaps.Add(Shader.PropertyToID($"_ShipSailShadowResource{slot}"));
                builder.SetGlobalTextureAfterPass(tex, publishedMaps[slot]);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc(static (PassData d, RasterGraphContext ctx) => Render(d, ctx.cmd));
            }

            static void Render(PassData data, RasterCommandBuffer cmd)
            {
                cmd.SetViewProjectionMatrices(data.view, ShadowProjection);
                cmd.SetGlobalVector(LightDirectionId, data.towardSun);
                cmd.SetGlobalVector(BiasId, new Vector4(-0.02f, -0.05f, 0f, 0f));
                cmd.SetGlobalDepthBias(1f, 2.5f);
                foreach (var draw in data.casters)
                    if (draw.renderer != null && draw.material != null)   // the list is up to 1 / CasterPace s old: a part may be gone
                        cmd.DrawRenderer(draw.renderer, draw.material, draw.submesh, draw.pass);
                cmd.SetGlobalDepthBias(0f, 0f);
                cmd.SetViewProjectionMatrices(data.cameraView, data.cameraProjection);
            }
        }

        static readonly Matrix4x4 ShadowProjection = Matrix4x4.Ortho(-Width / 2, Width / 2, -Width / 2, Width / 2, 1f, 199f);
        static readonly Matrix4x4 ToTexture = Matrix4x4.TRS(Vector3.one * 0.5f, Quaternion.identity, Vector3.one * 0.5f);

        static Matrix4x4 ShadowView(Vector3 center, Vector3 towardSun, float texel)
        {
            Vector3 upHint = Mathf.Abs(towardSun.y) > 0.98f ? Vector3.forward : Vector3.up;
            Vector3 right = Vector3.Cross(upHint, -towardSun).normalized;
            Vector3 up = Vector3.Cross(-towardSun, right);
            float x = Mathf.Round(Vector3.Dot(center, right) / texel) * texel;
            float y = Mathf.Round(Vector3.Dot(center, up) / texel) * texel;
            float z = Vector3.Dot(center, towardSun) + 100f;
            return new Matrix4x4(
                new Vector4(right.x, up.x, towardSun.x, 0f), new Vector4(right.y, up.y, towardSun.y, 0f),
                new Vector4(right.z, up.z, towardSun.z, 0f), new Vector4(-x, -y, -z, 1f));
        }

        static Matrix4x4 ShadowTextureMatrix(Matrix4x4 view)
        {
            var projection = ShadowProjection;
            if (SystemInfo.usesReversedZBuffer) projection.SetRow(2, -projection.GetRow(2));
            return ToTexture * projection * view;
        }
    }
}
