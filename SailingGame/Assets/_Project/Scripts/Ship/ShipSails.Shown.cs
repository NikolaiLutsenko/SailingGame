using System.Collections.Generic;
using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>
    /// What is seen of the canvas, apart from what drives the ship (MECHANICS.md -> M7.4, M2.11; #93). Looks only: thrust,
    /// damage and the bot read <c>sailOut</c>; the mesh, the ball tests against it and the sound of sail handling read
    /// <c>shown</c>. On the arena (Looks.Off) the two are one.
    /// - An order: each mast, each sail of it, starts a moment apart; sail being set catches up by the time it would be set.
    /// - A sail badly torn while set (both clews or rags; fore-and-aft: any corner) is not taken in; one in rags while
    ///   furled is not set.
    /// - Mending (the mast's damage going down): the sails are mended one at a time on a mast, the masts not together;
    ///   a badly torn one is furled first, mended, then set again if the order wants it.
    /// </summary>
    public partial class ShipSails
    {
        // Order: the start of a mast (each drawn anew with each order), of each sail of it on top of that
        const float MastStartDelay = 1.2f, SailStartDelay = 0.4f;
        // Mending: a sail of the mean area of its mast takes this long, the next mast's sail starts this long after
        const float MendTime = 1.5f, OtherMastGapMin = 1.5f, OtherMastGapMax = 3f;
        // Shown less than this: furled (what hits it goes to its yard)
        const float FurledShown = 0.15f;

        float[] shown, shownGoal, startAt, catchUp, shownBefore;
        int[] due;                  // the hurt level the damage asks for (hurtLevel follows: worse at once, mended in turn)
        float[] spent;              // the worst damage seen furled: the tears up to it went into its yard
        bool[] keepFurled;          // went to rags furled: not set
        int lastTier = -1;
        readonly Dictionary<int, float> mastDelay = new Dictionary<int, float>();

        class Mending { public int sail; public bool furl; public float until = -1f; }
        readonly Dictionary<int, Mending> mending = new Dictionary<int, Mending>();     // mast -> its sail at work
        float nextOtherMast;
        int lastMendMast = int.MinValue;

        void StartShown()
        {
            int n = sails.Length;
            shown = new float[n];
            shownGoal = new float[n];
            startAt = new float[n];
            catchUp = new float[n];
            shownBefore = new float[n];
            due = new int[n];
            spent = new float[n];
            keepFurled = new bool[n];
            SyncShown();
        }

        /// <summary>What is seen of sail i, 0..1 (as sailOut).</summary>
        float Shown(int i) => shown != null && i < shown.Length ? shown[i] : sailOut[i];

        /// <summary>What is seen of sail i now, 0 (furled) .. 1 (set); #165, the ship's shape in the sea's mirror.</summary>
        public float SeenOut(int i) => sailOut == null || i < 0 || i >= sailOut.Length ? 0f : Shown(i);

        /// <summary>Sail i as it is seen goes out now (1), comes in (-1), stays (0): for the men at its ropes (ShipSailCrews).</summary>
        public int CanvasMoves(int i)
        {
            if (shown == null || i < 0 || i >= shown.Length || (frozen != null && frozen[i])) return 0;
            float d = shown[i] - shownBefore[i];
            return d > 1e-6f ? 1 : d < -1e-6f ? -1 : 0;
        }

        bool ShownFurled(int i) => !SailingGame.Core.Looks.Off && Shown(i) < FurledShown;

        int MastKey(int i) => mastOf != null && i < mastOf.Length ? mastOf[i] : -1 - i;

        /// <summary>The canvas seen as it drives the ship (a new battle, the start).</summary>
        void SyncShown()
        {
            if (shown == null) return;
            for (int i = 0; i < sails.Length; i++) { shown[i] = shownGoal[i] = sailOut[i]; startAt[i] = 0f; catchUp[i] = 1f; }
            lastTier = Tier;
        }

        /// <summary>Badly torn: it cannot be got in to its yard (stay) as it is.</summary>
        bool BadlyTorn(int i)
        {
            if (hurtLevel == null) return false;
            var h = Hurt(i);
            return sails[i].kind == SailKind.Square ? h == SailHurt.BothClews || h == SailHurt.Rags : h != SailHurt.None;
        }

        /// <summary>The seen canvas follows the order (after its moment), held by what is torn and by the mending.</summary>
        void UpdateShown(float now, float dt, float crew)
        {
            if (shown == null) return;
            if (SailingGame.Core.Looks.Off)
            {
                for (int i = 0; i < sails.Length; i++) shown[i] = sailOut[i];
                return;
            }
            if (Tier != lastTier)
            {
                lastTier = Tier;
                mastDelay.Clear();
            }
            for (int i = 0; i < sails.Length; i++) shownBefore[i] = shown[i];
            UpdateMending(now);
            float setRate = 1f / Mathf.Max(setTime, 0.1f) / crew, furlRate = 1f / Mathf.Max(furlTime, 0.1f) / crew;
            for (int i = 0; i < sails.Length; i++)
            {
                if (frozen != null && frozen[i]) continue;
                float order = Tier >= sailTier[i] ? 1f : 0f;
                if (order != shownGoal[i])
                {
                    // A new order for this sail: its moment (a new order before it started cancels the old one)
                    int key = MastKey(i);
                    if (!mastDelay.TryGetValue(key, out float md)) mastDelay[key] = md = MastStartDelay * (float)Luck.NextDouble();
                    float delay = md + SailStartDelay * (float)Luck.NextDouble();
                    shownGoal[i] = order;
                    startAt[i] = now + delay;
                    // Set: it goes faster, so it is out when the canvas that drives the ship is (lags ~half its moment)
                    float left = Mathf.Abs(order - sailOut[i]) / setRate;
                    catchUp[i] = order > 0f && left > delay ? left / Mathf.Max(left - delay, 0.5f * left) : 1f;
                }
                float goal = order;
                if (mending.TryGetValue(MastKey(i), out var m) && m.sail == i) goal = m.furl ? 0f : shown[i];
                else if (keepFurled[i]) goal = 0f;
                else if (BadlyTorn(i) && shown[i] > 0f) goal = 1f;
                else if (now < startAt[i]) continue;
                float rate = goal > shown[i] ? setRate * catchUp[i] : furlRate;
                shownBefore[i] = shown[i];
                shown[i] = Mathf.MoveTowards(shown[i], goal, rate * dt);
            }
        }

        /// <summary>The canvas seen going out / coming in this frame, by area (the crew's sound follows what is seen).</summary>
        void ShownHandling(out float goingOut, out float goingIn)
        {
            goingOut = goingIn = 0f;
            for (int i = 0; i < sails.Length; i++)
            {
                if (shown[i] > shownBefore[i]) goingOut += sailArea[i];
                else if (shown[i] < shownBefore[i]) goingIn += sailArea[i];
            }
        }

        // ------------------------------------------------------------------ mending, one sail at a time

        /// <summary>The worse of what the damage asks for comes at once; the mending waits its turn (UpdateMending).</summary>
        void ApplyDue()
        {
            for (int i = 0; i < sails.Length; i++)
                if (due[i] > hurtLevel[i]) SetHurtLevel(i, due[i]);
        }

        void UpdateMending(float now)
        {
            if (due == null || hurtLevel == null || wear == null) return;
            // Finished ones
            List<int> done = null;
            foreach (var kv in mending)
            {
                var m = kv.Value;
                if (frozen[m.sail]) { (done ??= new List<int>()).Add(kv.Key); continue; }
                if (m.until < 0f)
                {
                    // Furling it first: mended once it is in
                    if (m.furl && shown[m.sail] > 0f) continue;
                    hurtLevel[m.sail] = Mathf.Min(hurtLevel[m.sail], due[m.sail]);
                    if (keepFurled[m.sail] && wear[m.sail] < RagsAt(m.sail)) keepFurled[m.sail] = false;
                    catchUp[m.sail] = 1f;
                    m.until = now + MendTime * AreaShare(m.sail);
                }
                else if (now >= m.until) (done ??= new List<int>()).Add(kv.Key);
            }
            if (done != null) foreach (int k in done) mending.Remove(k);
            // The next: a mast with nothing at work, not together with another mast
            for (int i = 0; i < sails.Length; i++)
            {
                if (IsFrozen(i)) continue;
                bool torn = due[i] < hurtLevel[i], rags = keepFurled[i] && wear[i] < RagsAt(i);
                if (!torn && !rags) continue;
                int key = MastKey(i);
                if (mending.ContainsKey(key)) continue;
                if (key != lastMendMast && now < nextOtherMast) continue;
                bool furl = rags || (Shown(i) > 0f && BadlyTorn(i));
                mending[key] = new Mending { sail = i, furl = furl };
                if (key != lastMendMast) nextOtherMast = now + Mathf.Lerp(OtherMastGapMin, OtherMastGapMax, (float)Luck.NextDouble());
                lastMendMast = key;
                if (!furl) { hurtLevel[i] = Mathf.Min(hurtLevel[i], due[i]); mending[key].until = now + MendTime * AreaShare(i); }
            }
        }

        /// <summary>Sail i's area to the mean of its mast's.</summary>
        float AreaShare(int i)
        {
            float total = 0f;
            int n = 0;
            for (int j = 0; j < sails.Length; j++) if (SameMast(i, j)) { total += sailArea[j]; n++; }
            return n > 0 && total > 0f ? sailArea[i] * n / total : 1f;
        }

        void ClearShown()
        {
            if (due == null) return;
            for (int i = 0; i < due.Length; i++) { due[i] = 0; spent[i] = 0f; keepFurled[i] = false; }
            mending.Clear();
            nextOtherMast = 0f;
            lastMendMast = int.MinValue;
        }
    }
}
