using System.Collections.Generic;
using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>
    /// Simplified hull shape of a ship in its local space (measured from the mesh in the editor).
    /// Used by buoyancy and to hide the ocean surface inside the hull.
    /// Local axes: +Y up, ship length along Z, beam along X.
    /// </summary>
    [ExecuteAlways]
    public class ShipHull : MonoBehaviour
    {
        public const int Slices = 16;
        /// <summary>Mask width levels: keel, half draft, waterline, deck, then the hull shell above the deck at deck + 0,
        /// 1, 2, 3 m (<see cref="AboveDeckLevel"/>): water over the deck is hidden by these, so a wide stern or bow
        /// above a narrow waterline is covered too (MECHANICS.md -> M8.7).</summary>
        public const int Levels = 8;
        public const int AboveDeckLevel = 4, AboveDeckCount = 4;
        const int OldLevels = 4;   // scenes built before 2026-12-12: keel, half draft, waterline, deck

        [Tooltip("Which ship this is: the scene builder's profile name (HMSVictory, SantisimaTrinidad...); empty = unknown")]
        public string shipClass = "";
        [HideInInspector] public string ropeLeadsInput;
        [Tooltip("A ship of the line, not a frigate: four men at her wheel instead of two (ShipHelmsman)")]
        public bool shipOfTheLine;
        [Tooltip("Hull centerline offset along X (local)")]
        public float centerX;
        [Tooltip("Underwater hull extent along local Z")]
        public float zMin = -20f, zMax = 20f;
        [Tooltip("Lowest point of the keel (local Y)")]
        public float keelY = -4f;
        [Tooltip("Design waterline (local Y)")]
        public float waterlineY = -1f;
        [Tooltip("Main deck height (local Y). Water above this is not hidden")]
        public float deckY = 0.2f;
        [Tooltip("Half-width of the hull at the waterline, per slice from zMin to zMax")]
        public float[] halfWidths = new float[Slices];
        [Tooltip("+1 if the bow is toward local +Z, -1 if toward -Z")]
        public float bowSign = 1f;

        [Header("Ocean mask")]
        [Tooltip("This hull drives the ocean's wave shelter (one ship for now, the player's). The hull mask works for every ship")]
        public bool oceanGlobals = true;
        [Tooltip("Hide the ocean surface inside the hull")]
        public bool maskOcean = true;
        [Tooltip("Mask extent along Z (whole hull, including parts above the waterline)")]
        public float maskZMin = -22f, maskZMax = 22f;
        [Tooltip("Water is hidden inside the hull up to this height (local Y), above the bulwarks")]
        public float maskTopY = 6f;
        [Tooltip("Hull half-width per slice (maskZMin..maskZMax) and level (keel, half draft, waterline, deck, above deck +0/+1/+2/+3 m): index = slice * Levels + level")]
        public float[] maskHalfWidths = new float[Slices * Levels];
        [Tooltip("Along Z the over-deck levels reach only as far as the hull shell does (a stern balcony or carvings past the transom are not hull); max <= min: maskZMin..maskZMax")]
        public float maskShellZMin, maskShellZMax;
        const float BowWaveHeightScale = 3f;

        [Header("Bow wave (MECHANICS.md M8.3)")]
        [Tooltip("Base bow wave height before the shape scale, meters")]
        [Min(0f)] public float bowWaveHeight = 0.8f;
        [Tooltip("Ship speed (m/s) at which the bow wave and the foam along the sides are full")]
        [Min(0.1f)] public float bowWaveFullSpeed = 16f;
        [Header("Wave shelter")]
        [Tooltip("How much short waves are damped inside and downwind of the hull (0 = not at all)")]
        [Range(0f, 1f)] public float shelterStrength = 0.75f;
        [Tooltip("How far downwind the calm zone reaches, meters")]
        public float shelterLength = 70f;
        [Tooltip("The shelter is for a ship at rest: it fades out between these speeds (m/s); under way the trail (ShipTrail) takes over")]
        public Vector2 shelterFadeSpeed = new Vector2(1f, 4f);

        /// <summary>Shelter strength right now (fades out as the ship gets under way).</summary>
        public float EffectiveShelter { get; private set; }
        Rigidbody body;

        [Tooltip("Shrinks the mask so no gap appears along the hull side")]
        public float maskInset = 0.1f;

        public float Length => zMax - zMin;
        public float Draft => waterlineY - keelY;

        /// <summary>Conservative horizontal clearance from the spawn pivot, on any heading.</summary>
        internal float SpawnRadius
        {
            get
            {
                float halfBeam = 0f;
                if (halfWidths != null) foreach (float width in halfWidths) halfBeam = Mathf.Max(halfBeam, width);
                if (maskHalfWidths != null) foreach (float width in maskHalfWidths) halfBeam = Mathf.Max(halfBeam, width);
                var scale = transform.lossyScale;
                float x = (Mathf.Abs(centerX) + halfBeam) * Mathf.Abs(scale.x);
                float z = Mathf.Max(Mathf.Abs(zMin), Mathf.Abs(zMax), Mathf.Abs(maskZMin), Mathf.Abs(maskZMax)) * Mathf.Abs(scale.z);
                return Mathf.Sqrt(x * x + z * z) + 2f;
            }
        }

        /// <summary>Most ships the ocean knows at once — mask, bow wave, foam, mirror (OCEAN_MAX_HULLS in OceanCommon.hlsl):
        /// two whole teams (ShipSelectWindow.MaxTeam). With 4 the other ships of a fleet had none of it.</summary>
        public const int MaxMaskedHulls = 20;
        /// <summary>Most hulls the powder smoke flows round (the arrays in PowderSmoke.shader).</summary>
        public const int MaxSmokeHulls = 4;
        static readonly int MatrixId = Shader.PropertyToID("_OceanHullsWorldToLocal");
        static readonly int ParamsId = Shader.PropertyToID("_OceanHullsParams");
        static readonly int Params2Id = Shader.PropertyToID("_OceanHullsParams2");
        static readonly int Params3Id = Shader.PropertyToID("_OceanHullsParams3");
        static readonly int WidthsId = Shader.PropertyToID("_OceanHullsWidths");
        static readonly int BowId = Shader.PropertyToID("_OceanHullsBow");
        static readonly int WaveId = Shader.PropertyToID("_OceanHullsWave");
        static readonly int GridId = Shader.PropertyToID("_OceanHullGrid");
        static readonly int GridAtId = Shader.PropertyToID("_OceanHullGridAt");
        const int GridCells = 32;   // OCEAN_HULL_GRID in OceanCommon.hlsl
        static readonly int[] gridBits = new int[GridCells * GridCells];
        static readonly Vector4[] gridBuffer = new Vector4[GridCells * GridCells / 4];
        static readonly int ShipCenterId = Shader.PropertyToID("_OceanShipCenter");
        static readonly int ShipAxisId = Shader.PropertyToID("_OceanShipAxis");
        static readonly int ShipSizeId = Shader.PropertyToID("_OceanShipSize");
        static readonly float[] widthBuffer = new float[MaxMaskedHulls * Slices * Levels];
        static readonly Matrix4x4[] matrixBuffer = new Matrix4x4[MaxMaskedHulls];
        static readonly Vector4[] paramsBuffer = new Vector4[MaxMaskedHulls], params2Buffer = new Vector4[MaxMaskedHulls],
            params3Buffer = new Vector4[MaxMaskedHulls];
        static readonly Vector4[] bowBuffer = new Vector4[MaxMaskedHulls], waveBuffer = new Vector4[MaxMaskedHulls];
        static readonly System.Collections.Generic.List<ShipHull> active = new System.Collections.Generic.List<ShipHull>();
        internal static System.Collections.Generic.IReadOnlyList<ShipHull> ActiveHulls => active;
        static int pushedFrame = -1;
        // #165: her masts and sails for the sea's mirror (ShipMirror), looked up once
        bool mirrorLooked;
        ShipMasts mirrorMasts;
        ShipSails mirrorSails;
        internal float mirrorSsr = -1f;   // how much of SSR her mirror has now, 0 = the shape alone (ShipMirror.Push); -1 = not set yet

        /// <summary>
        /// CPU copy of OceanShelter() in OceanCommon.hlsl: 1 = open water, lower = short waves damped by this hull.
        /// </summary>
        public float ShelterAt(Vector2 xz, Vector3 windDir)
        {
            if (!enabled) return 1f;
            float beam = 0f;
            if (halfWidths != null) foreach (float hw in halfWidths) beam = Mathf.Max(beam, hw * 2f);
            Vector3 c3 = transform.TransformPoint(new Vector3(centerX, waterlineY, (zMin + zMax) * 0.5f));
            var w = new Vector2(windDir.x, windDir.z).normalized;
            var across = new Vector2(-w.y, w.x);
            var rel = xz - new Vector2(c3.x, c3.z);
            float u = Vector2.Dot(rel, w), v = Vector2.Dot(rel, across);
            Vector3 f = transform.forward;
            var ax = new Vector2(f.x, f.z).normalized;
            float s = Mathf.Abs(Vector2.Dot(ax, across)), c = Mathf.Abs(Vector2.Dot(ax, w));
            float halfV = s * Length * 0.5f + c * beam * 0.5f;
            float halfU = c * Length * 0.5f + s * beam * 0.5f;

            float Smooth(float a, float b, float x) { float t = Mathf.Clamp01((x - a) / (b - a)); return t * t * (3f - 2f * t); }
            float side = 1f - Smooth(halfV * 0.55f, halfV * 1.15f, Mathf.Abs(v));
            float start = Smooth(-halfU * 0.6f, halfU * 0.1f, u);
            float fade = Mathf.Exp(-Mathf.Max(0f, u - halfU * 0.1f) / Mathf.Max(shelterLength, 1f));
            float spread = 1f - Smooth(halfV * 0.55f + u * 0.15f, halfV * 1.15f + u * 0.3f, Mathf.Abs(v));
            float shelter = Mathf.Max(side, u >= 0f ? spread : 0f) * start * fade;
            return 1f - EffectiveShelter * Mathf.Clamp01(shelter);
        }

        public float HalfWidthAt(float z)
        {
            if (halfWidths == null || halfWidths.Length != Slices) return 0f;
            float t = Mathf.Clamp01((z - zMin) / Mathf.Max(Length, 0.01f)) * (Slices - 1);
            int i = Mathf.Min((int)t, Slices - 2);
            return Mathf.Lerp(halfWidths[i], halfWidths[i + 1], t - i);
        }

        internal float PowderHullTop => deckY + 0.35f;

        internal float PowderHalfWidth(int slice)
        {
            int stride = maskHalfWidths != null ? maskHalfWidths.Length / Slices : 0;
            if (stride == Levels || stride == OldLevels)
            {
                int first = slice * stride;
                // Use the measured deck and waterline profiles conservatively at the bow and stern.
                float width = Mathf.Min(maskHalfWidths[first + 2], maskHalfWidths[first + 3]);
                if (width > 0f) return Mathf.Max(0f, width - maskInset - 0.12f);
            }
            return HalfWidthAt(Mathf.Lerp(maskZMin, maskZMax, slice / (Slices - 1f)));
        }

        /// <summary>
        /// Parts too small or too thin for their shadow to show, that still cost a draw per shadow cascade each
        /// (MECHANICS.md -> M15.2): deck props and dressing, running rigging, mast caps, crosstrees, hoops, lanterns,
        /// companions. The hull, its details, deck fittings, masts, yards, shrouds and stays keep theirs.
        /// </summary>
        public static readonly string[] NoShadowParts =
            { "DeckProps", "DeckDressing", "Running", "Cap_", "Crosstrees_", "Hoops_", "TopLantern", "Companions", "HammockNets" };

        void Awake()
        {
            if (!Application.isPlaying) return;   // [ExecuteAlways]: the saved scene stays as built
            int off = 0;
            foreach (var r in GetComponentsInChildren<MeshRenderer>(true))
            {
                if (r.shadowCastingMode == UnityEngine.Rendering.ShadowCastingMode.Off) continue;
                string n = r.gameObject.name;
                foreach (var prefix in NoShadowParts)
                    if (n.StartsWith(prefix, System.StringComparison.Ordinal))
                    {
                        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                        off++;
                        break;
                    }
            }
            if (off > 0) Debug.Log($"[Shadows] {name}: {off} small parts cast no shadow");
            ShadowsFromLod();
        }

        /// <summary>
        /// The same for a ship with decimated copies of her own (Victory, Trinidad: a LODGroup, MECHANICS.md -> M15): while
        /// she is at LOD0 (the player's own ship, always close), each LOD0 part that has a "_LOD1" copy casts its shadow from
        /// that copy (30% of the triangles) through a shadow-only twin, and not itself. The twins join LOD0 of the group, so
        /// at LOD1 and LOD2 the copies cast the shadow as before and nothing is drawn twice.
        /// </summary>
        void ShadowsFromLodGroup(LODGroup group)
        {
            var lods = group.GetLODs();
            if (lods.Length < 2) return;
            var lod0 = new List<Renderer>(lods[0].renderers);
            var added = new List<Renderer>();
            long tris = 0, after = 0;
            foreach (var r in lods[0].renderers)
            {
                if (!(r is MeshRenderer) || r.shadowCastingMode != UnityEngine.Rendering.ShadowCastingMode.On) continue;
                var copy = r.transform.Find(r.gameObject.name + "_LOD1");
                var cf = copy != null ? copy.GetComponent<MeshFilter>() : null;
                var cr = copy != null ? copy.GetComponent<MeshRenderer>() : null;
                var mf = r.GetComponent<MeshFilter>();
                if (cf == null || cr == null || cf.sharedMesh == null || mf == null || mf.sharedMesh == null) continue;
                var go = new GameObject("ShadowLod");
                go.transform.SetParent(copy, false);
                go.layer = copy.gameObject.layer;
                go.AddComponent<MeshFilter>().sharedMesh = cf.sharedMesh;
                var sr = go.AddComponent<MeshRenderer>();
                sr.sharedMaterials = cr.sharedMaterials;
                sr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
                sr.receiveShadows = false;
                sr.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
                sr.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
                sr.renderingLayerMask = cr.renderingLayerMask;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                added.Add(sr);
                tris += Triangles(mf.sharedMesh);
                after += Triangles(cf.sharedMesh);
            }
            if (added.Count == 0) return;
            lod0.AddRange(added);
            lods[0].renderers = lod0.ToArray();
            group.SetLODs(lods);
            Debug.Log($"[Shadows] {name}: {added.Count} LOD0 parts cast their shadow from their LOD1 copies ({tris / 1000}k -> {after / 1000}k triangles a cascade)");
        }

        static long Triangles(Mesh m)
        {
            long t = 0;
            for (int s = 0; s < m.subMeshCount; s++) t += m.GetIndexCount(s) / 3;
            return t;
        }

        /// <summary>Mesh LOD level the shadow of a ship without a LODGroup is drawn from (MECHANICS.md -> M15.4)</summary>
        public const int ShadowMeshLod = 1;

        /// <summary>
        /// A ship without decimated copies of its own (no LODGroup: the frigates) has Unity mesh LODs (Editor/ShipMeshLods).
        /// Its shadow is drawn from a coarser level by a shadow-only twin of each part: the player's own frigate is close
        /// to the camera, so its view picks LOD0, and the shadow then drew all 414k triangles again in each of 3 cascades
        /// (PerfSweep 2026-12-10). The twin is a child of the part, so it hides and falls with it.
        /// </summary>
        void ShadowsFromLod()
        {
            // -noShadowLod: the old full-detail shadows, to compare (IslandViewCapture A/B)
            if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-noShadowLod") >= 0) return;
            var group = GetComponentInChildren<LODGroup>(true);
            if (group != null) { ShadowsFromLodGroup(group); return; }
            int twins = 0;
            long tris = 0, saved = 0;
            foreach (var r in GetComponentsInChildren<MeshRenderer>(true))
            {
                if (r.shadowCastingMode != UnityEngine.Rendering.ShadowCastingMode.On) continue;
                var mf = r.GetComponent<MeshFilter>();
                var mesh = mf != null ? mf.sharedMesh : null;
                if (mesh == null || mesh.lodCount <= ShadowMeshLod) continue;
                var go = new GameObject("ShadowLod");
                go.transform.SetParent(r.transform, false);
                go.layer = r.gameObject.layer;
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var sr = go.AddComponent<MeshRenderer>();
                sr.sharedMaterials = r.sharedMaterials;
                sr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
                sr.receiveShadows = false;
                sr.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
                sr.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
                sr.renderingLayerMask = r.renderingLayerMask;
                sr.forceMeshLod = (short)ShadowMeshLod;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                for (int s = 0; s < mesh.subMeshCount; s++)
                {
                    tris += mesh.GetLod(s, 0).indexCount / 3;
                    saved += (mesh.GetLod(s, 0).indexCount - mesh.GetLod(s, ShadowMeshLod).indexCount) / 3;
                }
                twins++;
            }
            if (twins > 0)
                Debug.Log($"[Shadows] {name}: {twins} parts cast their shadow from mesh LOD{ShadowMeshLod} ({tris / 1000}k -> {(tris - saved) / 1000}k triangles a cascade)");
        }

        void OnEnable()
        {
            if (!active.Contains(this)) active.Add(this);
            pushedFrame = -1;
            Push();
        }

        void LateUpdate() { using var perfTimer = SailingGame.Core.PerfTimer.Measure("Hull"); Push(); }

        void OnDisable()
        {
            active.Remove(this);
            pushedFrame = -1;
            PushMasks();
            if (!oceanGlobals) return;
            Shader.SetGlobalVector(ShipCenterId, Vector4.zero);
        }

        /// <summary>Where the bow is and how big a wave it pushes now (OceanHullWave in OceanCommon.hlsl).</summary>
        void BowWave(out Vector4 bow, out Vector4 wave)
        {
            float stemZ = bowSign > 0f ? zMax : zMin;
            Vector3 stem = transform.TransformPoint(new Vector3(centerX, waterlineY, stemZ));
            Vector3 f = transform.forward * bowSign;
            f.y = 0f;
            f = f.sqrMagnitude > 1e-6f ? f.normalized : Vector3.forward;
            if (body == null) body = GetComponent<Rigidbody>();
            float speed = body != null ? Mathf.Max(0f, Vector3.Dot(body.linearVelocity, f)) : 0f;   // none going astern
            float k = Mathf.Clamp01(speed / Mathf.Max(bowWaveFullSpeed, 0.1f));
            bow = new Vector4(stem.x, stem.z, f.x, f.z);
            wave = new Vector4(bowWaveHeight * BowWaveHeightScale * k * k, k, stemZ, Length);
        }

        /// <summary>Every enabled hull's water mask, sent once per frame (whichever hull updates first).</summary>
        static void PushMasks()
        {
            if (pushedFrame == Time.frameCount && Application.isPlaying) return;
            pushedFrame = Time.frameCount;
            int n = 0;
            bool mirror = !Core.Looks.Off && Core.GameSettings.ShipMirror > 0;
            foreach (var h in active)
            {
                if (n >= MaxMaskedHulls) break;
                if (h == null || !h.maskOcean || h.maskHalfWidths == null) continue;
                var mw = h.maskHalfWidths;
                if (mw.Length == Slices * Levels)
                {
                    for (int i = 0; i < Slices * Levels; i++)
                        widthBuffer[n * Slices * Levels + i] = Mathf.Max(0f, mw[i] - h.maskInset);
                }
                else if (mw.Length == Slices * OldLevels)
                {
                    // A scene from before the above-deck levels: over the deck as before, min(waterline, deck)
                    for (int s = 0; s < Slices; s++)
                    {
                        float above = Mathf.Min(mw[s * OldLevels + 2], mw[s * OldLevels + 3]);
                        for (int l = 0; l < Levels; l++)
                            widthBuffer[n * Slices * Levels + s * Levels + l] =
                                Mathf.Max(0f, (l < OldLevels ? mw[s * OldLevels + l] : above) - h.maskInset);
                    }
                }
                else continue;
                matrixBuffer[n] = h.transform.worldToLocalMatrix;
                paramsBuffer[n] = new Vector4(h.maskZMin, h.maskZMax, h.keelY - 1f, h.maskTopY);
                params2Buffer[n] = new Vector4(1f, h.centerX, h.waterlineY, h.deckY);
                bool shellRange = h.maskShellZMax > h.maskShellZMin && mw.Length == Slices * Levels;
                params3Buffer[n] = shellRange ? new Vector4(h.maskShellZMin, h.maskShellZMax, 0f, 0f)
                                              : new Vector4(h.maskZMin, h.maskZMax, 0f, 0f);
                h.BowWave(out bowBuffer[n], out waveBuffer[n]);
                // #165: her shape in the sea's mirror (only looks; the arena draws no sea)
                if (mirror && Application.isPlaying)
                {
                    if (!h.mirrorLooked) { h.mirrorLooked = true; h.TryGetComponent(out h.mirrorMasts); h.TryGetComponent(out h.mirrorSails); }
                    ShipMirror.Fill(n, h, h.mirrorMasts, h.mirrorSails);
                }
                n++;
            }
            if (mirror) ShipMirror.Push(Application.isPlaying ? n : 0);
            for (int k = n; k < MaxMaskedHulls; k++) params2Buffer[k] = Vector4.zero;
            Shader.SetGlobalMatrixArray(MatrixId, matrixBuffer);
            Shader.SetGlobalVectorArray(ParamsId, paramsBuffer);
            Shader.SetGlobalVectorArray(Params2Id, params2Buffer);
            Shader.SetGlobalVectorArray(Params3Id, params3Buffer);
            Shader.SetGlobalVectorArray(BowId, bowBuffer);
            Shader.SetGlobalVectorArray(WaveId, waveBuffer);
            Shader.SetGlobalFloatArray(WidthsId, widthBuffer);
            PushGrid(n);
        }

        /// <summary>
        /// Which hulls are near each cell of the sea (OceanHullsAt in OceanCommon.hlsl), from the bow buffers just filled: the
        /// sea's shader then asks only about those. The box is that of OceanNearHulls; a cell that touches it has the hull's
        /// bit (a float holds 24 bits exactly, MaxMaskedHulls is under that).
        /// </summary>
        static void PushGrid(int n)
        {
            const float Ends = 18.5f, Side = 42.5f;   // OceanNearHulls' 18 and 42 m, and a little for rounding
            System.Array.Clear(gridBits, 0, gridBits.Length);
            Vector4 at = Vector4.zero;
            if (n > 0)
            {
                Vector2 lo = Vector2.positiveInfinity, hi = Vector2.negativeInfinity;
                for (int h = 0; h < n; h++)
                {
                    Box(h, out Vector2 c, out Vector2 f, out float half);
                    var e = new Vector2(Mathf.Abs(f.x) * half + Mathf.Abs(f.y) * Side, Mathf.Abs(f.y) * half + Mathf.Abs(f.x) * Side);
                    lo = Vector2.Min(lo, c - e);
                    hi = Vector2.Max(hi, c + e);
                }
                Vector2 cell = (hi - lo) / GridCells;
                for (int h = 0; h < n; h++)
                {
                    Box(h, out Vector2 c, out Vector2 f, out float half);
                    var e = new Vector2(Mathf.Abs(f.x) * half + Mathf.Abs(f.y) * Side, Mathf.Abs(f.y) * half + Mathf.Abs(f.x) * Side);
                    int x0 = Mathf.Clamp(Mathf.FloorToInt((c.x - e.x - lo.x) / cell.x), 0, GridCells - 1);
                    int x1 = Mathf.Clamp(Mathf.FloorToInt((c.x + e.x - lo.x) / cell.x), 0, GridCells - 1);
                    int z0 = Mathf.Clamp(Mathf.FloorToInt((c.y - e.y - lo.y) / cell.y), 0, GridCells - 1);
                    int z1 = Mathf.Clamp(Mathf.FloorToInt((c.y + e.y - lo.y) / cell.y), 0, GridCells - 1);
                    // the cell's half-size along the ship and across her
                    float ca = 0.5f * (Mathf.Abs(f.x) * cell.x + Mathf.Abs(f.y) * cell.y), cs = 0.5f * (Mathf.Abs(f.y) * cell.x + Mathf.Abs(f.x) * cell.y);
                    for (int z = z0; z <= z1; z++)
                        for (int x = x0; x <= x1; x++)
                        {
                            float dx = lo.x + (x + 0.5f) * cell.x - c.x, dz = lo.y + (z + 0.5f) * cell.y - c.y;
                            if (Mathf.Abs(dx * f.x + dz * f.y) <= half + ca && Mathf.Abs(dx * f.y - dz * f.x) <= Side + cs)
                                gridBits[z * GridCells + x] |= 1 << h;
                        }
                }
                at = new Vector4(lo.x, lo.y, 1f / cell.x, 1f / cell.y);
            }
            for (int i = 0; i < gridBuffer.Length; i++)
                gridBuffer[i] = new Vector4(gridBits[i * 4], gridBits[i * 4 + 1], gridBits[i * 4 + 2], gridBits[i * 4 + 3]);
            Shader.SetGlobalVectorArray(GridId, gridBuffer);
            Shader.SetGlobalVector(GridAtId, at);

            static void Box(int h, out Vector2 c, out Vector2 f, out float half)
            {
                Vector4 bow = bowBuffer[h];
                float length = waveBuffer[h].w;
                f = new Vector2(bow.z, bow.w);
                c = new Vector2(bow.x, bow.y) - f * (0.5f * length);
                half = 0.5f * length + Ends;
            }
        }

        void Push()
        {
            PushMasks();
            if (!oceanGlobals) return;

            float beam = 0f;
            if (halfWidths != null) foreach (float w in halfWidths) beam = Mathf.Max(beam, w * 2f);
            Vector3 c = transform.TransformPoint(new Vector3(centerX, waterlineY, (zMin + zMax) * 0.5f));
            Vector3 f = transform.forward;
            var axis = new Vector2(f.x, f.z);
            axis = axis.sqrMagnitude > 1e-6f ? axis.normalized : Vector2.up;
            Shader.SetGlobalVector(ShipCenterId, new Vector4(c.x, c.z, enabled ? 1f : 0f, 0f));
            Shader.SetGlobalVector(ShipAxisId, new Vector4(axis.x, axis.y, 0f, 0f));
            if (body == null) body = GetComponent<Rigidbody>();
            Vector3 vel = body != null ? body.linearVelocity : Vector3.zero;
            vel.y = 0f;
            float underWay = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(shelterFadeSpeed.x, shelterFadeSpeed.y, vel.magnitude));
            EffectiveShelter = shelterStrength * (1f - underWay);
            Shader.SetGlobalVector(ShipSizeId, new Vector4(Length, beam, EffectiveShelter, shelterLength));
        }
    }
}
