using Unity.Burst;
using UnityEngine;

namespace SailingGame.World
{
    // #379 (the user: a turn of the camera halved the FPS): what a gather does plant by plant, compiled by Burst. No jobs: it is called
    // from the worker of IslandFlora.Gather. Assets/csc.rsp allows the pointers.
    public partial class IslandFlora
    {
        /// <summary>One run of plants for Burst: what it reads, then the lists it adds to.</summary>
        internal unsafe struct Work
        {
            public Instance* items;
            public byte* inner;
            public float* slope;      // Horizon; null: the hills are not looked at
            public int* ringOf;
            public int rings;
            public int start, end, drawn, proto, slice;
            public int plant, single, bush, strip;   // 0 or 1; strip: 0 the woods past the terrain, 1 those going under the new window
            public Vector3 offset, eye, toSun;
            public Vector4 side0, side1, side2, side3;
            public Vector2 focus;
            public float woodsFrom, woodsFull;
            public Vector2 newMiddle;
            public float newFrom, newHalf, grownNow, shownHalf;
            public Vector2 middle;    // of the window, scene xz
            public Vector3 lod;       // lodDist
            public float castTo, spare, boxR, boxY, tall, phase, flex, most;
            public float* sunk;       // by prototype: how deep a tree past the terrain stands in the ground
            public int* slices;

            public Vector4* cpu, cast;
            public ushort* band;
            public int count, castCount;
            public int* codes;        // plant × 8 + level × 2 + bare
            public int codeCount;
        }

        [BurstCompile]
        internal static unsafe class Fast
        {
            static bool InView(in Work w, Vector3 at, float r, Vector3 sweep) => Side(w.side0, at, r, sweep) && Side(w.side1, at, r, sweep) && Side(w.side2, at, r, sweep) && Side(w.side3, at, r, sweep);
            static bool Side(Vector4 s, Vector3 at, float r, Vector3 sweep)
            {
                float d = s.x * at.x + s.y * at.y + s.z * at.z + s.w;
                return d >= -r || d - (s.x * sweep.x + s.y * sweep.y + s.z * sweep.z) >= -r;
            }

            static bool BehindHill(in Work w, float x, float top, float z)
            {
                if (w.slope == null) return false;
                float dx = x - w.eye.x, dz = z - w.eye.z, d = Mathf.Sqrt(dx * dx + dz * dz);
                int ring = w.ringOf[Mathf.Min(w.rings - 1, (int)(d / RingStep))];
                if (ring < 0) return false;
                float a = Mathf.Atan2(dz, dx);
                if (a < 0f) a += 2f * Mathf.PI;
                return (top - w.eye.y) / d < w.slope[ring * Azimuths + Mathf.Min(Azimuths - 1, (int)(a * (Azimuths / (2f * Mathf.PI))))];
            }

            /// <summary>How much of the wood stands at a place of the scene, 0…1 (as WoodsPictured, IslandGround.hlsl).</summary>
            static float Grown(in Work w, float x, float z) => w.newFrom <= 0f ? 1f
                : Mathf.Clamp01((w.grownNow - (Mathf.Max(Mathf.Abs(x - w.newMiddle.x), Mathf.Abs(z - w.newMiddle.y)) - w.newHalf)) / GrowSoft);

            /// <summary>#295, #333: is this far plant kept, and how much of it is seen; the same ones for any camera at that distance.</summary>
            static bool FarKeep(in Work w, uint index, float dist, float x, float z, bool bush, byte ridge, float grown, out float seen)
            {
                seen = 1f;
                if (dist <= (bush ? BushFadeFrom : ThinFrom)) return true;
                float keep;
                if (bush) keep = Mathf.Clamp01((BushFar - dist) / (BushFar - BushFadeFrom));
                else
                {
                    float off = Mathf.Sqrt((x - w.focus.x) * (x - w.focus.x) + (z - w.focus.y) * (z - w.focus.y));   // from the ship
                    keep = Mathf.Max(ThinMin, ThinFrom / dist);
                    if (off >= w.woodsFrom) return false;
                    if (off > w.woodsFull) keep *= Left((w.woodsFrom - off) / (w.woodsFrom - w.woodsFull), ridge);   // WoodsFromAbove.hlsl (WoodsGone) has the same
                }
                if (bush) grown = 1f;
                if (keep >= 1f && grown >= 1f) return true;
                uint h = KeepHash(index);
                if (keep < 1f) seen = Mathf.Clamp01((1.25f * keep - (h & 0xFFFF) * (1f / 65536f)) * 4f);
                // the wave over the new land shows the wood as thick as it is so far off, in an order of its own: the two are not one change
                if (grown < 1f) seen = Mathf.Min(seen, Mathf.Clamp01((1.25f * grown - (h >> 16) * (1f / 65536f)) * 4f));
                return seen > 0f;
            }

            static void Picture(ref Work w, float x, float y, float z, float scale, float yaw, int slice, float flex, float seen)
            {
                w.band[w.count] = (ushort)FloraImpostors.BandOf(x - w.eye.x, y - w.eye.y, z - w.eye.z);
                w.cpu[w.count * 2] = new Vector4(x, y, z, scale);
                w.cpu[w.count * 2 + 1] = new Vector4(yaw * Mathf.Deg2Rad, slice, seen, flex);
                w.count++;
            }

            /// <summary>A square near enough to hold more than one level (#137), plant by plant; stones and corals too.</summary>
            [BurstCompile]
            internal static void Near(ref Work w)
            {
                bool bush = w.bush != 0, one = w.single != 0;
                for (int q = w.start; q < w.end; q++)
                {
                    ref var it = ref w.items[q];
                    if (it.share > w.drawn) continue;
                    float x = it.x + w.offset.x, z = it.z + w.offset.z;
                    float dx = x - w.eye.x, dy = it.y - w.eye.y, dz = z - w.eye.z, d = Mathf.Sqrt(dx * dx + dy * dy + dz * dz);
                    if (w.plant == 0)
                    {
                        // #355: a stone in the wood; a stone or a coral under ≈ 3 px
                        bool stone = w.proto >= RockBase && w.proto < CliffBase;
                        if (stone && w.inner[q] != 0 || (stone || w.proto >= ReefBase) && d > StoneSeen * it.scale) continue;
                        int lv = d < w.lod.x ? 0 : d < w.lod.y ? 1 : d < w.lod.z ? 2 : -1;
                        if (lv >= 0) w.codes[w.codeCount++] = q * 8 + lv * 2;
                        continue;
                    }
                    // #333 (the user): deep in the wood no bush and no trunk is drawn past InnerFrom
                    bool deep = w.inner[q] != 0 && d > InnerFrom && d > InnerFrom * (1f + 0.25f * Hash01(it.id, 334));
                    if (deep && bush) continue;
                    // a tree twice as big changes twice as far: as many pixels on the screen (the shaders: FloraFade)
                    float size = it.scale * SizeOf(it.id, w.proto), farBy = Mathf.Clamp(size, 1f, Reach), midBy = Mathf.Clamp(size, 1f, MidReach);
                    float de = d / farBy, dm = d / midBy, spareFar = w.spare / farBy, spareMid = w.spare / midBy;   // #355: the spare in the plant's own units: metres × its size sent 32–52 m of meshes already gone
                    // #333: plant by plant against the view (a 400 m chunk with one corner in it was drawn whole)
                    var mid = new Vector3(x, it.y + w.boxY * size, z);
                    float r = w.boxR * size;
                    if (d < w.castTo && InView(w, mid, r, w.toSun * (3f * r / Mathf.Max(w.toSun.y, 0.15f))))
                    {
                        w.cast[w.castCount * 2] = new Vector4(x, it.y, z, size);
                        w.cast[w.castCount * 2 + 1] = new Vector4(it.yaw * Mathf.Deg2Rad, w.slice, 1f, w.flex);
                        w.castCount++;
                    }
                    if (!InView(w, mid, r, Vector3.zero) || BehindHill(w, mid.x, mid.y + r, mid.z)) continue;
                    // #333: in a dissolve both levels are drawn, the shader shares the pixels between them. The plant's own place in the
                    // bands (the shaders: FloraFade): a level all dissolved is not sent at all, its vertices were paid for nothing. By the
                    // hash's wrap a rounding could differ: the whole band
                    float h = Mathf.Repeat(x * 0.1370f + z * 0.0713f + w.phase, 1f);
                    bool sure = h > 0.01f && h < 0.99f;
                    float inAt = sure ? h * 0.85f : 0f, outAt = sure ? h * 0.85f + 0.15f : 1f;
                    float midAt = (bush ? BushMidFrom : MidFrom) - MidHalf, farAt = FarFrom - FarHalf;
                    if (de >= farAt + 2f * FarHalf * inAt - spareFar && d < w.lod.z && FarKeep(w, it.id, d, x, z, bush, it.ridge, Grown(w, x, z), out float seen))
                        Picture(ref w, x, it.y, z, size, it.yaw, w.slice, w.flex, seen);
                    int bare = deep ? 1 : 0;
                    if (!one && dm < midAt + 2f * MidHalf * outAt + spareMid) w.codes[w.codeCount++] = q * 8 + bare;
                    if ((one || dm >= midAt + 2f * MidHalf * inAt - spareMid) && de < farAt + 2f * FarHalf * outAt + spareFar) w.codes[w.codeCount++] = q * 8 + 2 + bare;
                }
            }

            /// <summary>M19.14: a square of pictures only.</summary>
            [BurstCompile]
            internal static void Far(ref Work w)
            {
                bool bush = w.bush != 0;
                for (int q = w.start; q < w.end; q++)
                {
                    ref var it = ref w.items[q];
                    if (it.share > w.drawn || w.single != 0 && w.inner[q] != 0) continue;   // single: the bushes deep in the wood are gone here
                    float x = it.x + w.offset.x, z = it.z + w.offset.z, dx = x - w.eye.x, dz = z - w.eye.z;
                    bool kept = FarKeep(w, it.id, Mathf.Sqrt(dx * dx + dz * dz), x, z, bush, it.ridge, Grown(w, x, z), out float seen);
                    if (!kept) continue;
                    float size = it.scale * SizeOf(it.id, w.proto);
                    if (BehindHill(w, x, it.y + w.tall * size, z)) continue;
                    Picture(ref w, x, it.y, z, size, it.yaw, w.slice, w.flex, seen);
                }
            }

            /// <summary>A patch of the woods going on past the terrain (Strip): places of the scene.</summary>
            [BurstCompile]
            internal static void Beyond(ref Work w)
            {
                for (int q = w.start; q < w.end; q++)
                {
                    ref var it = ref w.items[q];
                    if (KeepDice(it.id) > w.most) break;   // the rest of the patch have greater ones
                    if (it.share > w.drawn) continue;
                    float stands = 1f;
                    if (w.strip != 0)
                    {
                        if (Mathf.Max(Mathf.Abs(it.x - w.middle.x), Mathf.Abs(it.z - w.middle.y)) > w.shownHalf) continue;   // the present strip has it
                        stands = 1f - Grown(w, it.x, it.z);
                    }
                    float dx = it.x - w.eye.x, dy = it.y - w.eye.y, dz = it.z - w.eye.z, d2 = dx * dx + dy * dy + dz * dz;
                    if (d2 > w.lod.z * w.lod.z || !InView(w, new Vector3(it.x, it.y + 6f, it.z), 15f, Vector3.zero)) continue;
                    if (!FarKeep(w, it.id, Mathf.Sqrt(d2), it.x, it.z, false, it.ridge, stands, out float seen)) continue;
                    // set into the ground by its bare trunk: they stand apart, and from afar a trunk is thinner than a pixel —
                    // the crown was left floating in the sky. Thinned without growing: no closed canopy to keep here
                    float size = it.scale * SizeOf(it.id, it.proto);
                    int slice = w.slices[it.proto];
                    Picture(ref w, it.x, it.y - w.sunk[it.proto] * size, it.z, size, it.yaw, slice, WindFlex(it.proto), seen);
                }
            }

            /// <summary>The pictures nearest first, by bands of distance: a counting sort.</summary>
            [BurstCompile]
            internal static void Sort(Vector4* cpu, Vector4* sorted, ushort* band, int* bandCount, int bands, int count)
            {
                for (int b = 0; b <= bands; b++) bandCount[b] = 0;
                for (int i = 0; i < count; i++) bandCount[band[i]]++;
                for (int b = 0, at = 0; b <= bands; b++) { int c = bandCount[b]; bandCount[b] = at; at += c; }
                for (int i = 0; i < count; i++)
                {
                    int to = bandCount[band[i]]++;
                    sorted[to * 2] = cpu[i * 2];
                    sorted[to * 2 + 1] = cpu[i * 2 + 1];
                }
            }
        }

        int[] codes = new int[4096];
        readonly float[] sunkBy = new float[ProtoCount];

        enum Way { Near, Far, Beyond }

        /// <summary>One run through Burst: its pictures and shadows into <paramref name="to"/>, the plants drawn as meshes into codes.</summary>
        unsafe int Through(ref Work w, Way way, Instance[] items, FloraImpostors to)
        {
            int n = w.end - w.start;
            if (n <= 0) return 0;
            to?.Room(n, way == Way.Near ? n : 0);
            if (way == Way.Near && codes.Length < n * 2) codes = new int[Mathf.NextPowerOfTwo(n * 2)];
            w.count = to != null ? to.count : 0; w.castCount = to != null ? to.castCount : 0; w.codeCount = 0;
            fixed (Instance* pItems = items)
            fixed (bool* pInner = inner)
            fixed (float* pSlope = hills ? horizon.slope : null, pSunk = sunkBy)
            fixed (int* pRing = hills ? horizon.ringOf : null, pCodes = codes, pSlices = impSlice)
            fixed (Vector4* pCpu = to?.cpu, pCast = to?.cast)
            fixed (ushort* pBand = to?.band)
            {
                w.items = pItems; w.inner = (byte*)pInner; w.slope = pSlope; w.ringOf = pRing; w.rings = hills ? horizon.ringOf.Length : 0;
                w.sunk = pSunk; w.slices = pSlices; w.codes = pCodes; w.cpu = pCpu; w.cast = pCast; w.band = pBand;
                if (way == Way.Near) Fast.Near(ref w); else if (way == Way.Far) Fast.Far(ref w); else Fast.Beyond(ref w);
            }
            if (to != null) (to.count, to.castCount) = (w.count, w.castCount);
            return w.codeCount;
        }
    }
}
