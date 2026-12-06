using System.Collections.Generic;
using SailingGame.Core;
using SailingGame.Ocean;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;

namespace SailingGame.Combat
{
    /// <summary>
    /// Player aiming for any ship with <see cref="ShipCannons"/>: the mouse points at the water, the side facing that
    /// point is aimed at that range (each gun lays itself for it when it fires).
    /// Shown: the band on the water where the broadside's balls fall (the spread = the "±"), the aimed line in it,
    /// one dashed flight arc, range and flight time; rings where this ship's balls hit the water.
    /// A side that is reloading is faint; beyond the longest range — red.
    /// Left mouse fires the aimed side (Q / E still fire their own side at its last aim).
    /// </summary>
    [RequireComponent(typeof(ShipCannons))]
    public class ShipAiming : MonoBehaviour
    {
        public Material overlayMaterial;
        public bool fireWithLeftMouse = true;

        [Header("Look")]
        public Color readyColor = new Color(1f, 0.85f, 0.4f, 1f);
        public Color reloadingColor = new Color(0.75f, 0.8f, 0.85f, 1f);
        public Color outOfRangeColor = new Color(1f, 0.35f, 0.25f, 1f);
        [Range(0f, 1f)] public float fillAlpha = 0.14f;
        [Range(0f, 1f)] public float outlineAlpha = 0.55f;
        [Range(0f, 1f)] public float aimLineAlpha = 0.9f;
        [Range(0f, 1f)] public float arcAlpha = 0.6f;
        [Tooltip("How much fainter everything is while the side reloads")]
        [Range(0f, 1f)] public float reloadingFade = 0.45f;
        public float outlinePixels = 1.5f;
        public float aimLinePixels = 2.5f;
        public float arcPixels = 2f;
        [Tooltip("Dash and gap of the flight arc, m")]
        public Vector2 arcDash = new Vector2(6f, 4f);
        [Tooltip("Drawn this high above the water, m")]
        public float heightAboveWater = 0.25f;

        [Header("Hits")]
        [Tooltip("A ring on the water where each of this ship's balls hits, for this many seconds")]
        public float hitMarkTime = 2.5f;
        public Vector2 hitMarkRadius = new Vector2(1.5f, 7f);
        public Color hitMarkColor = new Color(1f, 1f, 1f, 0.9f);

        public bool HasAim { get; private set; }
        public Broadside AimedSide { get; private set; }

        struct HitMark { public Vector3 pos; public float time; public bool skip; }

        ShipCannons cannons;
        Mesh zoneMesh, arcMesh;
        Material zoneMaterial;
        readonly List<Vector3> verts = new List<Vector3>(2048);
        readonly List<Color> colors = new List<Color>(2048);
        readonly List<int> tris = new List<int>(4096);
        readonly List<Vector3> path = new List<Vector3>(256);
        readonly List<Vector3> line = new List<Vector3>(256);
        readonly List<int> sideGuns = new List<int>(32);
        readonly List<HitMark> hits = new List<HitMark>(64);
        Vector3 aimPoint, aimLocal;
        Vector3 labelLeft, labelRight, labelNear;   // far corners of the zone (range / time above them), its near edge (reload below)
        Transform aimTarget;   // the ship under the cursor, if any
        AmmoType aimAmmo;      // what the aimed side has loaded
        // The last solution of the flights (reused while nothing moves)
        Vector3 zoneOrigin, zoneAcross, zoneDepth, solvedAim, solvedShipPos;
        Vector2 zoneMin, zoneMax;
        bool zoneFlat;
        float zoneY;
        readonly Vector2[] corners = new Vector2[4];
        float solvedTime = float.NegativeInfinity, solvedShipYaw;
        Broadside solvedSide = Broadside.Other;
        bool solvedOnShip;
        int solvedGuns = -1;
        float[] elevationHint = new float[0];   // per gun: its last elevation (a starting point for the next)
        float aimStop = float.PositiveInfinity;   // aiming at a ship: the flight ends at her side, this far along the line of fire
        readonly RaycastHit[] rayHits = new RaycastHit[16];
        float range, flightTime, maxRange;
        bool outOfRange;
        Cannon aimReference;   // the middle gun of the aimed side
        float aimElevation, aimYaw;
        GUIStyle labelStyle;
        Camera cam;
        float pixelSize;   // world size of one pixel at 1 m from the camera

        void OnEnable()
        {
            cannons = GetComponent<ShipCannons>();
            elevationHint = new float[cannons.cannons.Length];
            System.Array.Fill(elevationHint, float.NaN);
            zoneMesh = new Mesh { name = "Aim Zone", indexFormat = IndexFormat.UInt32 };
            arcMesh = new Mesh { name = "Aim Arc", indexFormat = IndexFormat.UInt32 };
            zoneMesh.MarkDynamic();
            arcMesh.MarkDynamic();
            if (overlayMaterial != null)
            {
                // The marks on the water are drawn over the waves (a wave crest must not cut the band into patches)
                zoneMaterial = new Material(overlayMaterial) { name = "Aim Zone (over water)" };
                zoneMaterial.SetFloat("_ZTest", (float)CompareFunction.Always);
                zoneMaterial.SetFloat("_HiddenAlpha", 0f);
            }
            CannonballSystem.Impact += OnImpact;
        }

        void OnDisable()
        {
            CannonballSystem.Impact -= OnImpact;
            if (zoneMesh != null) Destroy(zoneMesh);
            if (arcMesh != null) Destroy(arcMesh);
            if (zoneMaterial != null) Destroy(zoneMaterial);
        }

        void OnImpact(Object owner, Vector3 pos, bool skip)
        {
            if (owner == cannons) hits.Add(new HitMark { pos = pos, time = Time.time, skip = skip });
        }

        void Update()
        {
            HasAim = false;
            cam = Camera.main;
            if (cam == null || cannons == null) return;
            using var perf = PerfTimer.Measure("Aiming");
            pixelSize = 2f * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) / Mathf.Max(1, Screen.height);
            var ocean = OceanFFT.Instance;

            verts.Clear(); colors.Clear(); tris.Clear();
            Aim(ocean);
            AddHitMarks(ocean);
            Draw(zoneMesh, zoneMaterial);

            // The arc goes into the depth-tested mesh (hidden behind the hull and sails)
            verts.Clear(); colors.Clear(); tris.Clear();
            if (HasAim) AddArc();
            Draw(arcMesh, overlayMaterial);
        }

        void Aim(OceanFFT ocean)
        {
            var mouse = Mouse.current;
            if (mouse == null || cannons.cannons.Length == 0) return;

            // While the right button orbits the camera the aim stays where it was.
            // Over another ship the aim is the point on her (side, mast) under the cursor, not the water behind her
            float sea = ocean != null ? ocean.SeaLevel : 0f;
            if (!mouse.rightButton.isPressed)
            {
                Ray ray = cam.ScreenPointToRay(mouse.position.ReadValue());
                aimTarget = null;
                if (ShipHitZones.All.Count > 1)
                {
                    ShipHitZones.SyncAll();
                    int n = Physics.RaycastNonAlloc(ray, rayHits, 3000f, ~0, QueryTriggerInteraction.Ignore);
                    float nearest = float.MaxValue;
                    for (int i = 0; i < n; i++)
                    {
                        if (rayHits[i].distance >= nearest) continue;
                        if (!ShipHitZones.Lookup(rayHits[i].collider, out var ship, out _, out _)) continue;
                        if (ship.gameObject == gameObject) continue;
                        nearest = rayHits[i].distance;
                        aimPoint = rayHits[i].point;
                        aimTarget = ship.transform;
                    }
                }
                if (aimTarget == null)
                {
                    if (ray.direction.y > -1e-4f) return;   // above the horizon
                    aimPoint = ray.origin + ray.direction * ((sea - ray.origin.y) / ray.direction.y);
                }
                else aimLocal = aimTarget.InverseTransformPoint(aimPoint);
            }
            else if (aimTarget != null) aimPoint = aimTarget.TransformPoint(aimLocal);
            bool onShip = aimTarget != null && aimPoint.y > sea;

            // Which side faces the point
            Vector3 toAim = aimPoint - transform.position;
            float best = float.NegativeInfinity;
            Broadside side = Broadside.Port;
            for (int s = 0; s < 2; s++)
            {
                Vector3 d = Vector3.zero;
                foreach (var c in cannons.cannons)
                    if ((int)c.side == s && c.pivot != null) d += cannons.FireLine(c);
                if (d.sqrMagnitude < 1e-6f) continue;
                float dot = Vector3.Dot(toAim, d.normalized);
                if (dot > best) { best = dot; side = (Broadside)s; }
            }
            if (float.IsNegativeInfinity(best)) return;

            sideGuns.Clear();
            for (int i = 0; i < cannons.cannons.Length; i++)
                if (cannons.cannons[i].side == side && cannons.cannons[i].pivot != null && !cannons.IsDestroyed(i)) sideGuns.Add(i);
            if (sideGuns.Count == 0) return;   // every gun on that side is wrecked
            Vector3 fwd = transform.forward;
            sideGuns.Sort((a, b) => Vector3.Dot(cannons.cannons[b].pivot.position, fwd).CompareTo(Vector3.Dot(cannons.cannons[a].pivot.position, fwd)));
            Cannon reference = aimReference = cannons.cannons[sideGuns[sideGuns.Count / 2]];

            // The guns turn toward the point (a few degrees) and rise for its distance
            cannons.SetAimPoint(side, aimPoint, onShip ? aimTarget : null);
            AimedSide = side;
            HasAim = true;
            var ammo = cannons.LoadedAmmo(side);
            float reload = cannons.ReloadRemaining(side);
            Color baseColor = outOfRange ? outOfRangeColor : reload > 0f ? reloadingColor : readyColor;

            // The flights are worked out again only when something moved enough to show (it is the costly part):
            // at most ~30 times a second, and at least 10 (the ship rides the waves)
            float now = Time.time;
            float yaw = transform.eulerAngles.y;
            bool changed = side != solvedSide || ammo != aimAmmo || onShip != solvedOnShip || sideGuns.Count != solvedGuns;
            bool moved = (aimPoint - solvedAim).sqrMagnitude > 0.09f || (transform.position - solvedShipPos).sqrMagnitude > 0.09f ||
                         Mathf.Abs(Mathf.DeltaAngle(yaw, solvedShipYaw)) > 0.2f;
            if (changed || (moved && now - solvedTime > 1f / 30f) || now - solvedTime > 0.1f)
            {
                if (changed) System.Array.Fill(elevationHint, float.NaN);
                solvedSide = side; solvedOnShip = onShip; solvedGuns = sideGuns.Count;
                solvedAim = aimPoint; solvedShipPos = transform.position; solvedShipYaw = yaw; solvedTime = now;
                aimAmmo = ammo;
                Solve(reference, ammo, onShip, sea);
                baseColor = outOfRange ? outOfRangeColor : reload > 0f ? reloadingColor : readyColor;
            }
            float fade = reload > 0f ? reloadingFade : 1f;
            zoneFlat = !onShip;
            zoneY = sea + heightAboveWater;
            DrawZone(zoneMin.x, zoneMax.x, zoneMin.y, zoneMax.y, baseColor, fade);
            if (fireWithLeftMouse && mouse.leftButton.wasPressedThisFrame) cannons.Fire(side);
        }

        /// <summary>Works out the flights: the middle gun's (range, time, arc) and where every gun's ball lands (the zone).</summary>
        void Solve(Cannon reference, AmmoType ammo, bool onShip, float sea)
        {
            Vector3 muzzle = reference.MuzzlePosition;
            int refIndex = System.Array.IndexOf(cannons.cannons, reference);
            cannons.LayFor(reference, ammo, aimPoint, out aimElevation, out aimYaw, elevationHint[refIndex]);
            elevationHint[refIndex] = aimElevation;
            float want = Vector3.Dot(aimPoint - muzzle, cannons.FireLine(reference, aimYaw));
            float topElevation = cannons.ElevationLimits(ammo).y;
            maxRange = cannons.RangeAt(reference, ammo, topElevation, 0f, aimYaw);
            outOfRange = onShip
                ? cannons.HeightAtRange(reference, ammo, topElevation, aimYaw, want) < aimPoint.y - 0.5f
                : want > maxRange + 1f;
            aimStop = onShip ? want : float.PositiveInfinity;

            // Spread, from the reference gun. On the water: up / down spread → short / long, left / right → sideways.
            // On a ship's side: up / down and sideways on a plane across the line of fire
            cannons.Predict(reference, ammo, aimElevation, 0f, aimYaw, out Vector3 hit, out flightTime, null, 0.08f, aimStop);
            range = Vector3.Dot(hit - muzzle, cannons.FireLine(reference, aimYaw));
            Vector2 disp = ammo.dispersion + Vector2.one * ammo.pelletSpread;   // grapeshot: the pellets' cone too
            float far, near;
            if (onShip)
            {
                far = near = Mathf.Max(0.5f, range * Mathf.Tan(disp.y * Mathf.Deg2Rad));
            }
            else
            {
                far = Mathf.Max(1f, cannons.RangeAt(reference, ammo, aimElevation, -disp.y, aimYaw) - range);
                near = Mathf.Max(1f, range - cannons.RangeAt(reference, ammo, aimElevation, disp.y, aimYaw));
            }
            float lateral = Mathf.Max(1f, range * Mathf.Tan(disp.x * Mathf.Deg2Rad));

            // Where each gun's ball falls (or meets the ship), laid the way it will be when it fires; the zone is one
            // rounded rectangle around all of them plus the spread: flat at sea level drawn over the waves, or upright
            // on the target ship's side
            Vector3 v = Vector3.Cross(Vector3.up, cannons.FireLine(reference, aimYaw));   // across
            Vector3 u = onShip ? Vector3.up : cannons.FireLine(reference, aimYaw);       // depth along the shot / up the side
            Vector3 o = onShip ? hit - cannons.FireLine(reference, aimYaw) * 0.3f : new Vector3(hit.x, sea, hit.z);
            float vMin = float.MaxValue, vMax = float.MinValue, uMin = float.MaxValue, uMax = float.MinValue;
            foreach (int gi in sideGuns)
            {
                var c = cannons.cannons[gi];
                cannons.LayFor(c, ammo, aimPoint, out float e, out float y, elevationHint[gi]);
                elevationHint[gi] = e;
                float stop = onShip ? Vector3.Dot(aimPoint - c.MuzzlePosition, cannons.FireLine(c, y)) : float.PositiveInfinity;
                cannons.Predict(c, ammo, e, 0f, y, out Vector3 h, out _, null, 0.08f, stop);
                float dv = Vector3.Dot(h - o, v), du = Vector3.Dot(h - o, u);
                vMin = Mathf.Min(vMin, dv); vMax = Mathf.Max(vMax, dv);
                uMin = Mathf.Min(uMin, du); uMax = Mathf.Max(uMax, du);
            }
            vMin -= lateral; vMax += lateral; uMin -= near; uMax += far;
            zoneOrigin = o; zoneAcross = v; zoneDepth = u;
            zoneMin = new Vector2(vMin, uMin); zoneMax = new Vector2(vMax, uMax);

            // The arc of the middle gun
            path.Clear();
            cannons.Predict(aimReference, ammo, aimElevation, 0f, aimYaw, out _, out _, path, 0.02f, aimStop);
        }

        /// <summary>The zone on the water (or on the target's side), from the last solution; rebuilt every frame (it faces the camera).</summary>
        Vector3 At(float a, float b)
        {
            Vector3 p = zoneOrigin + zoneAcross * a + zoneDepth * b;
            if (zoneFlat) p.y = zoneY;
            return p;
        }

        void DrawZone(float vMin, float vMax, float uMin, float uMax, Color baseColor, float fade)
        {
            // Outline: rounded rectangle
            float rc = 0.45f * Mathf.Min(vMax - vMin, uMax - uMin);
            line.Clear();
            const int CornerSteps = 6;
            corners[0] = new Vector2(vMax - rc, uMax - rc); corners[1] = new Vector2(vMin + rc, uMax - rc);
            corners[2] = new Vector2(vMin + rc, uMin + rc); corners[3] = new Vector2(vMax - rc, uMin + rc);
            for (int k = 0; k < 4; k++)
                for (int j = 0; j <= CornerSteps; j++)
                {
                    float a = (k + j / (float)CornerSteps) * Mathf.PI * 0.5f;
                    line.Add(At(corners[k].x + Mathf.Cos(a) * rc, corners[k].y + Mathf.Sin(a) * rc));
                }

            // Soft fill: a fan from the middle, stronger inside, fading to the edge
            int centre = verts.Count;
            verts.Add(At(0.5f * (vMin + vMax), 0.5f * (uMin + uMax)));
            colors.Add(WithAlpha(baseColor, fillAlpha * fade));
            int ring = verts.Count;
            Color edge = WithAlpha(baseColor, fillAlpha * fade * 0.35f);
            foreach (var p in line) { verts.Add(p); colors.Add(edge); }
            for (int k = 0; k < line.Count; k++)
            {
                tris.Add(centre); tris.Add(ring + k); tris.Add(ring + (k + 1) % line.Count);
            }
            AddRibbon(line, true, outlinePixels, WithAlpha(baseColor, outlineAlpha * fade));

            // The aimed line across the zone, at the middle gun's fall
            line.Clear();
            line.Add(At(vMin + rc * 0.3f, 0f));
            line.Add(At(vMax - rc * 0.3f, 0f));
            AddRibbon(line, false, aimLinePixels, WithAlpha(baseColor, aimLineAlpha * fade));
            labelLeft = At(vMin + rc * 0.3f, uMax);
            labelRight = At(vMax - rc * 0.3f, uMax);
            labelNear = At(0f, uMin);
        }

        /// <summary>One dashed flight arc, from the middle gun of the aimed side, faint near the ship.</summary>
        void AddArc()
        {
            float reload = cannons.ReloadRemaining(AimedSide);
            Color baseColor = outOfRange ? outOfRangeColor : reload > 0f ? reloadingColor : readyColor;
            float fade = reload > 0f ? reloadingFade : 1f;

            // Cut into dashes by length
            float total = 0f;
            for (int i = 1; i < path.Count; i++) total += Vector3.Distance(path[i - 1], path[i]);
            float period = arcDash.x + arcDash.y, run = 0f;
            line.Clear();
            for (int i = 1; i < path.Count; i++)
            {
                Vector3 a = path[i - 1], b = path[i];
                float len = Vector3.Distance(a, b);
                float s = 0f;
                while (s < len)
                {
                    float phase = (run + s) % period;
                    bool on = phase < arcDash.x;
                    float step = Mathf.Min(len - s, (on ? arcDash.x : period) - phase);
                    if (on)
                    {
                        if (line.Count == 0) line.Add(Vector3.Lerp(a, b, s / len));
                        line.Add(Vector3.Lerp(a, b, (s + step) / len));
                        if (phase + step >= arcDash.x - 1e-4f)
                        {
                            float t = (run + s) / Mathf.Max(total, 1f);
                            AddRibbon(line, false, arcPixels, WithAlpha(baseColor, arcAlpha * fade * Mathf.Lerp(0.15f, 1f, t)));
                            line.Clear();
                        }
                    }
                    s += Mathf.Max(step, 1e-3f);
                }
                run += len;
            }
            if (line.Count > 1) AddRibbon(line, false, arcPixels, WithAlpha(baseColor, arcAlpha * fade));
        }

        void AddHitMarks(OceanFFT ocean)
        {
            float now = Time.time;
            float sea = ocean != null ? ocean.SeaLevel : 0f;
            for (int i = hits.Count - 1; i >= 0; i--)
            {
                float age = (now - hits[i].time) / hitMarkTime;
                if (age >= 1f) { hits.RemoveAt(i); continue; }
                float k = 1f - (1f - age) * (1f - age);   // fast out, then slow
                float radius = Mathf.Lerp(hitMarkRadius.x, hitMarkRadius.y, k) * (hits[i].skip ? 0.6f : 1f);
                line.Clear();
                for (int j = 0; j < 20; j++)
                {
                    float a = j / 20f * Mathf.PI * 2f;
                    Vector3 p = hits[i].pos + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * radius;
                    p.y = sea + heightAboveWater;
                    line.Add(p);
                }
                AddRibbon(line, true, hits[i].skip ? 1.5f : 2.5f, WithAlpha(hitMarkColor, hitMarkColor.a * (1f - age)));
            }
        }

        void Draw(Mesh mesh, Material material)
        {
            mesh.Clear();
            if (verts.Count == 0 || material == null) return;
            mesh.SetVertices(verts);
            mesh.SetColors(colors);
            mesh.SetTriangles(tris, 0, false);
            mesh.RecalculateBounds();
            Graphics.RenderMesh(new RenderParams(material) { shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false },
                mesh, 0, Matrix4x4.identity);
        }

        void OnGUI()
        {
            if (!HasAim || cam == null || Event.current.type != EventType.Repaint) return;
            Vector3 a = cam.WorldToScreenPoint(labelLeft), b = cam.WorldToScreenPoint(labelRight), n = cam.WorldToScreenPoint(labelNear);
            if (a.z <= 0f || b.z <= 0f) return;
            labelStyle ??= new GUIStyle(GUI.skin.label) { fontSize = 16, fontStyle = FontStyle.Bold };
            // GUI space: y down
            float ax = Mathf.Min(a.x, b.x), bx = Mathf.Max(a.x, b.x);
            float top = Screen.height - Mathf.Max(a.y, b.y);
            float mid = 0.5f * (ax + bx);
            if (bx - ax < 150f) { ax = mid - 75f; bx = mid + 75f; }   // a narrow zone: keep the two numbers apart
            Color main = outOfRange ? outOfRangeColor : Color.white;
            if (outOfRange)
                Shadowed(new Rect(mid - 200f, top - 26f, 400f, 24f), $"OUT OF RANGE (max {maxRange:F0} m)", TextAnchor.LowerCenter, main);
            else
            {
                // Range on the left, flight time on the right, above the far edge of the zone
                Shadowed(new Rect(ax, top - 26f, 200f, 24f), $"{range:F0} m", TextAnchor.LowerLeft, main);
                Shadowed(new Rect(bx - 200f, top - 26f, 200f, 24f), $"{flightTime:F1} s", TextAnchor.LowerRight, main);
            }
            // Reloading: under the zone
            float reload = cannons.ReloadRemaining(AimedSide);
            if (reload > 0f && n.z > 0f)
                Shadowed(new Rect(n.x - 150f, Screen.height - n.y + 4f, 300f, 24f), $"reloading {reload:F0} s", TextAnchor.UpperCenter,
                         new Color(0.85f, 0.88f, 0.92f, 0.95f));
        }

        void Shadowed(Rect r, string text, TextAnchor anchor, Color color)
        {
            labelStyle.alignment = anchor;
            labelStyle.normal.textColor = new Color(0f, 0f, 0f, 0.7f);
            GUI.Label(new Rect(r.x + 1f, r.y + 1f, r.width, r.height), text, labelStyle);
            labelStyle.normal.textColor = color;
            GUI.Label(r, text, labelStyle);
        }

        Vector3 OnWater(Vector3 p, OceanFFT ocean)
        {
            p.y = (ocean != null ? ocean.GetWaterHeight(p, 1) : p.y) + heightAboveWater;
            return p;
        }

        /// <summary>A line of constant on-screen width, facing the camera.</summary>
        void AddRibbon(List<Vector3> pts, bool closed, float pixels, Color color)
        {
            int n = pts.Count;
            if (n < 2) return;
            Vector3 camPos = cam.transform.position;
            int start = verts.Count;
            for (int i = 0; i < n; i++)
            {
                Vector3 p = pts[i];
                Vector3 prev = i > 0 ? pts[i - 1] : closed ? pts[n - 1] : p;
                Vector3 next = i < n - 1 ? pts[i + 1] : closed ? pts[0] : p;
                Vector3 toCam = camPos - p;
                Vector3 side = Vector3.Cross(next - prev, toCam);
                float half = 0.5f * pixels * pixelSize * toCam.magnitude;
                side = side.sqrMagnitude > 1e-10f ? side.normalized * half : Vector3.zero;
                verts.Add(p - side); verts.Add(p + side);
                colors.Add(color); colors.Add(color);
            }
            int segs = closed ? n : n - 1;
            for (int i = 0; i < segs; i++)
            {
                int a = start + i * 2, b = start + ((i + 1) % n) * 2;
                tris.Add(a); tris.Add(b); tris.Add(a + 1);
                tris.Add(a + 1); tris.Add(b); tris.Add(b + 1);
            }
        }

        static Color WithAlpha(Color c, float a) { c.a = a; return c; }
    }
}
