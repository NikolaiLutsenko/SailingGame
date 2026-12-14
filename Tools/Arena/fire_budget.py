"""Where a bot ship's firing time goes (#146, #148; MECHANICS.md M20.7): per ship-second — the side toward the enemy
reloading, loaded but off the arc, in the arc but out of reach / held, firing; the firing-turn plans and why they drop.
Streaming gzip, json only on relevant lines, multiprocessing over battles. Prints compact tables.
Usage: python fire_budget.py <run dir> [--first N]      (arena.ps1 budget -Run X [-First N] -> analysis_budget.txt)
--first N: only battles number 1..N of the run (to pair a short run with the same battles of a long one)."""
import sys, os, re, gzip, json, glob, time, math, bisect
from collections import Counter, defaultdict
from multiprocessing import Pool

NOMINAL = {"Round": 13.75, "Chain": 20.625, "Grape": 9.625}   # M5.1: 12.5 s x ammo multiplier
ARC = 7.0            # traverseLimit 6 + 1 (ShipAI.Gunnery inArc)
MIN_D = 15.0

R_HOLD = re.compile(r"^\[AI\] (\S+): (Port|Starboard) loaded, holds fire — (.*)$")
R_FAR = re.compile(r"far off: (\d+)° from the guns, (\d+) m")
R_REACH_OF = re.compile(r"out of reach (\d+) m of (\d+)")
R_REACHES = re.compile(r"\((Round|Chain|Grape) reaches (\d+)\)")
R_TURNING = re.compile(r"^\[AI\] (\S+): volley (Port|Starboard) — turning (\d+)° now: ~([\d.]+) s at ([\d.]+)°/s, loaded in ([\d.]+) s; then (\d+) m, chance (\d+)% \((\w+)\)")
R_PLANNED = re.compile(r"^\[AI\] (\S+): volley (Port|Starboard) planned( \(instead of (Port|Starboard)\))?: loaded in ([\d.]+) s, turn (\d+)°")
R_GAVEUP = re.compile(r"^\[AI\] (\S+): volley (Port|Starboard) — gave up \(heading off (-?\d+)°.*last check: (.*)\)$")
R_DROP = re.compile(r"^\[AI\] (\S+): volley plan dropped — Port: (.*); Starboard: (.*)$")
R_BIG = re.compile(r"turn (\d+)° too big \(≤ (\d+)° now\)")
R_NOVOL = re.compile(r"^\[AI\] (\S+): no volley for (\d+) s — (\w+), (\d+) m")
R_HOLDTILL = re.compile(r"^\[AI\] (\S+): closing in from \d+ m \(wants \d+\) — (holds his fire till he is in|fires on the way in)")
R_SUPP = re.compile(r"^\[Guns\] (\S+): suppressed (Port|Starboard) \+([\d.]+) s")

SIDES = ("Port", "Starboard")


def kind_of(why):
    w = why
    for k in ("far off", "out of arc", "out of reach", "hit chance only", "a friend", "she is swinging",
              "waiting reaction", "converging"):
        if w.startswith(k):
            return k
    return "other:" + w[:20]


def plan_kind(w):
    for k, n in (("turn ", "turn too big"), ("out of reach then", "out of reach then"), ("firing heading", "off the wind"),
                 ("collision risk", "collision risk"), ("hit chance then", "hit chance then low"),
                 ("gave it up", "gave it up a moment ago"), ("no gun", "no gun can fire")):
        if w.startswith(k):
            return n
    return "other:" + w[:25] if w else "(no reason)"


def dband(d):
    return "0-100" if d < 100 else "100-200" if d < 200 else "200-300" if d < 300 else "300-450" if d < 450 else "450+"


def abin(a):
    return "<20" if a < 20 else "20-50" if a < 50 else "50-90" if a < 90 else ">90"


def short_class(c):
    c = c or "?"
    for k, n in (("Victory", "Victory"), ("Trinidad", "Trinidad"), ("Ajax", "Ajax"), ("Rose", "BHR"), ("BHR", "BHR"), ("Bon Homme", "BHR"), ("Фрегат", "frigate"),
                 ("Frigate", "frigate"), ("frigate", "frigate")):
        if k in c:
            return n
    return c[:14]


def wrap(a):
    return (a + 180.0) % 360.0 - 180.0


def process(path):
    states = defaultdict(list)    # ship -> [state dict]
    fires = defaultdict(list)     # ship -> [(t, side, ammo, loadedFor, dist)]
    logs = []                     # (t, text)
    arena = None
    endt = None
    with gzip.open(path, "rt", encoding="utf-8") as f:
        for line in f:
            if line.startswith('{"e":"state"'):
                d = json.loads(line)
                if d.get("player"):
                    continue
                states[d["ship"]].append(d)
            elif line.startswith('{"e":"log"'):
                if "[AI]" in line or "[Guns]" in line:
                    d = json.loads(line)
                    logs.append((d["t"], d["text"]))
            elif line.startswith('{"e":"fire"'):
                d = json.loads(line)
                fires[d["ship"]].append((d["t"], d["side"], d["ammo"], d.get("loadedFor", -1), d.get("dist", 0), d.get("aiMode")))
            elif line.startswith('{"e":"arena"'):
                arena = json.loads(line)
            elif line.startswith('{"e":"end"'):
                endt = json.loads(line)["t"]
    if arena is None:
        return None
    info = {arena["a"]: (arena.get("aLevel", "?"), short_class(arena.get("aClass"))),
            arena["b"]: (arena.get("bLevel", "?"), short_class(arena.get("bClass")))}

    # ---- per-ship log timelines
    reason = {sh: {0: [], 1: []} for sh in info}     # (t, kind, angle, dist)
    reach = {sh: defaultdict(list) for sh in info}   # ammo -> [(t, R)]
    holdtill = {sh: [] for sh in info}               # (t, bool)
    planev = {sh: [] for sh in info}                 # (t, type, side, data)
    big = []                                         # (ship, angle, limit, src, t)
    supp = Counter()
    supp_ev = []
    novol = Counter()
    for t, tx in logs:
        m = R_HOLD.match(tx)
        if m:
            sh = m.group(1)
            if sh not in reason:
                continue
            s = SIDES.index(m.group(2)); why = m.group(3); k = kind_of(why)
            ang = None; dd = None
            mf = R_FAR.match(why)
            if mf:
                ang = float(mf.group(1)); dd = float(mf.group(2))
            mr = R_REACH_OF.match(why)
            if mr:
                dd = float(mr.group(1))
            reason[sh][s].append((t, k, ang, dd))
            continue
        if tx.startswith("[Guns]"):
            m = R_SUPP.match(tx)
            if m:
                supp["n"] += 1; supp["sec"] += float(m.group(3))
                supp_ev.append((m.group(1), m.group(2), t, float(m.group(3))))
            continue
        sh = tx[5:tx.find(":", 5)] if tx.startswith("[AI] ") else None
        if sh not in info:
            continue
        for mm in R_REACHES.finditer(tx):
            reach[sh][mm.group(1)].append((t, float(mm.group(2))))
        if "out of reach" in tx and " m of " in tx:
            # "holds fire — out of reach D m of R": ammo unknown here; handled via state ammo below (skip)
            pass
        m = R_TURNING.match(tx)
        if m:
            planev[sh].append((t, "turning", SIDES.index(m.group(2)), dict(deg=float(m.group(3)), tt=float(m.group(4)),
                              rate=float(m.group(5)), ready=float(m.group(6)), dist=float(m.group(7)),
                              chance=float(m.group(8)), ammo=m.group(9))))
            continue
        m = R_PLANNED.match(tx)
        if m:
            planev[sh].append((t, "planned", SIDES.index(m.group(2)), dict(instead=m.group(4), deg=float(m.group(6)))))
            continue
        m = R_GAVEUP.match(tx)
        if m:
            planev[sh].append((t, "gaveup", SIDES.index(m.group(2)), dict(off=float(m.group(3)), why=kind_of(m.group(4)))))
            continue
        m = R_DROP.match(tx)
        if m:
            planev[sh].append((t, "dropped", -1, dict(why=(m.group(2), m.group(3)))))
            for w in (m.group(2), m.group(3)):
                mb = R_BIG.match(w)
                if mb:
                    big.append((sh, float(mb.group(1)), float(mb.group(2)), "dropped", t))
            continue
        m = R_NOVOL.match(tx)
        if m:
            sts = []
            for part in tx.split(" | ")[1:]:
                if "turning onto it" in part:
                    sts.append("turning")
                elif part.rstrip().endswith(", planned"):
                    sts.append("planned")
                elif "no plan: " in part:
                    sts.append("no plan: " + plan_kind(part[part.find("no plan: ") + 9:]))
                elif part.rstrip().endswith("no plan"):
                    sts.append("no plan (not asked)")
                else:
                    sts.append("?")
            if "turning" not in sts and "planned" not in sts:
                best_ = None
                for part in tx.split(" | ")[1:]:
                    mf = re.search(r"far off: (\d+)° from the guns", part)
                    ang_ = float(mf.group(1)) if mf else 0.0
                    i = part.find("no plan: ")
                    why_ = plan_kind(part[i + 9:]) if i >= 0 else "no plan (not asked)"
                    if "reload 0.0 s" in part and (best_ is None or ang_ < best_[0]):
                        best_ = (ang_, why_)
                if best_:
                    novol[("nearwhy", best_[1])] += 1
            if "turning" in sts:
                lab = "a side turning onto its heading"
            elif "planned" in sts:
                lab = "a side planned (slack left)"
            else:
                lab = " + ".join(sorted(sts))
            novol[(m.group(3), lab)] += 1
            novol[("all", lab)] += 1
            # last check reasons of loaded sides
            for part in tx.split(" | ")[1:]:
                if "reload 0.0 s" in part:
                    i = part.find("last check: ")
                    if i >= 0:
                        novol[("lastcheck", kind_of(part[i + 12:]))] += 1
            for part in tx.split(" | ")[1:]:
                i = part.find("no plan: ")
                if i >= 0:
                    mb = R_BIG.match(part[i + 9:])
                    if mb:
                        big.append((sh, float(mb.group(1)), float(mb.group(2)), "novolley", t))
            continue
        m = R_HOLDTILL.match(tx)
        if m:
            holdtill[sh].append((t, m.group(2).startswith("holds")))

    # ---- reach from the "out of reach D m of R" lines need the ammo: map via state at that time (done in loop)
    out = dict(budget=Counter(), volleys=Counter(), sec=Counter(), plans=Counter(), lists=defaultdict(list),
               big=big, supp=supp, reachobs=defaultdict(list), novol=novol)

    phase_t = None
    for sh, st in states.items():
        for d in st:
            if d.get("dist", 1e9) < 450:
                phase_t = d["t"] if phase_t is None else min(phase_t, d["t"])
                break

    prev_near = {}
    for sh, st in states.items():
        if sh not in info:
            continue
        level, cls = info[sh]
        st.sort(key=lambda d: d["t"])
        rs = reason[sh]
        ri = [0, 0]; cur = [None, None]
        hi = 0; hold = False
        reach_cur = {}
        rl = {a: sorted(v) for a, v in reach[sh].items()}
        rli = {a: 0 for a in rl}
        for a, v in rl.items():
            for _, R in v:
                out["reachobs"][(cls, a)].append(R)
        # plan status timeline
        pe = sorted(planev[sh], key=lambda x: x[0])
        pi = 0; plan_state = None   # (side, committed)
        fl = sorted(fires[sh])
        fi = 0
        hyp = [4.0, 4.0]   # hypothetical side timers: loaded at t=4 (M11.5)
        eps_loaded = [None, None]   # current actual loaded episode: [start, in_ar_seen, reason]
        lastt = None
        for j, d in enumerate(st):
            t = d["t"]
            dt = (st[j + 1]["t"] - t) if j + 1 < len(st) else 1.0
            dt = max(0.0, min(dt, 2.0))
            while ri[0] < len(rs[0]) and rs[0][ri[0]][0] <= t:
                cur[0] = rs[0][ri[0]]; ri[0] += 1
            while ri[1] < len(rs[1]) and rs[1][ri[1]][0] <= t:
                cur[1] = rs[1][ri[1]]; ri[1] += 1
            while hi < len(holdtill[sh]) and holdtill[sh][hi][0] <= t:
                hold = holdtill[sh][hi][1]; hi += 1
            for a in rl:
                while rli[a] < len(rl[a]) and rl[a][rli[a]][0] <= t:
                    reach_cur[a] = rl[a][rli[a]][1]; rli[a] += 1
            while pi < len(pe) and pe[pi][0] <= t:
                tp, typ, sd, dat = pe[pi]; pi += 1
                if typ == "turning":
                    plan_state = (sd, True)
                elif typ == "planned":
                    plan_state = (sd, False)
                elif typ in ("gaveup", "dropped"):
                    plan_state = None
            while fi < len(fl) and fl[fi][0] <= t:
                if plan_state and plan_state[0] == SIDES.index(fl[fi][1]):
                    plan_state = None
                fi += 1
            mode = d.get("aiMode", "?")
            if mode in ("Struck", "Idle") or t < 0.5:
                continue
            dist = d.get("dist", 1e9); brg = d.get("bearing", 0.0); yaw = d.get("yawRate", 0.0) or 0.0
            brate = d.get("bearingRate", 0.0) or 0.0
            band = dband(dist); ph = "pre" if (phase_t is None or t < phase_t) else "post"
            keys = (level, cls, mode, band, ph)
            best = None
            sideinfo = {}
            for s in (0, 1):
                pre = "port" if s == 0 else "stbd"
                guns = d.get(pre + "Guns", 0); rel = d.get(pre + "Reload", 0.0); am = d.get(pre + "Ammo", "Round")
                beam = -90.0 if s == 0 else 90.0
                off = wrap(brg - beam); aoff = abs(off)
                R = reach_cur.get(am) or FALLBACK.get((cls, am)) or FALLBACK.get(("*", am), 400)
                geo_arc = aoff <= ARC; geo_reach = MIN_D < dist <= R
                # hypothetical: fire whenever geometry allows
                if guns > 0:
                    hyp[s] -= dt
                    if t >= 4.0 and hyp[s] <= 0 and geo_arc and geo_reach:
                        out["sec"]["hyp_volleys"] += 1
                        hyp[s] = NOMINAL.get(am, 13.75)
                loaded = guns > 0 and rel <= 0.05
                sideinfo[s] = (guns, rel, am, off, aoff, geo_arc, geo_reach, R)
                if not loaded:
                    if eps_loaded[s] is not None:
                        e = eps_loaded[s]
                        out["sec"]["ep_n"] += 1
                        out["sec"]["ep_inar"] += e[1]
                        eps_loaded[s] = None
                    continue
                if eps_loaded[s] is None:
                    eps_loaded[s] = [t, 0]
                if geo_arc and geo_reach:
                    eps_loaded[s][1] = 1
                c = cur[s]
                k = c[1] if c is not None else None
                if k in ("waiting reaction", "converging", "she is swinging", "hit chance only", "a friend"):
                    rank, lab = 0, "in arc+reach: " + k
                elif k == "out of reach":
                    rank, lab = 1, "in arc, beyond reach (" + am + ")"
                elif k == "far off" and aoff <= ARC + 14:
                    rank, lab = 1, "in arc, beyond reach (" + am + ")"
                elif k in ("out of arc", "far off") or (k is None and not geo_arc):
                    # turning toward / away / holding (own yaw against the side's offset)
                    sg = 1.0 if off > 0 else -1.0
                    own = sg * yaw
                    tw = "toward" if own > 0.5 else "away" if own < -0.5 else "holding"
                    rank, lab = 2, "out of arc " + ("7-20" if aoff < 20 else abin(aoff)) + " | " + tw
                elif k is None:
                    rank, lab = (0, "in arc+reach: (no reason logged)") if geo_reach else (1, "in arc, beyond reach (" + am + ")")
                else:
                    rank, lab = 3, k
                cand = (rank, aoff, lab, am, s, off)
                if best is None or cand[:2] < best[:2]:
                    best = cand
            if best is None:
                g = (d.get("portGuns", 0) or 0) + (d.get("stbdGuns", 0) or 0)
                lab = "no side loaded" if g > 0 else "no guns can fire"
                rank = 9; am = None; aoff = None
            else:
                rank, aoff, lab, am, s, off = best
            out["sec"]["total"] += dt
            # ---- near side (the side the enemy lies on)
            ns = 1 if brg >= 0 else 0
            g, rel, am_n, off_n, aoff_n, ga, gr, Rn = sideinfo[ns]
            fg, frel = sideinfo[1 - ns][0], sideinfo[1 - ns][1]
            far_loaded = fg > 0 and frel <= 0.05
            if g <= 0:
                nlab = "near side: no gun can fire"
            elif rel > 0.05:
                nlab = "near side reloading" + (" (far side loaded)" if far_loaded else " (far side too)")
            else:
                c = cur[ns]; k = c[1] if c is not None else None
                if k in ("waiting reaction", "converging", "she is swinging", "hit chance only", "a friend"):
                    nlab = "near loaded, in arc+reach: " + k
                elif aoff_n <= ARC or k == "out of reach":
                    nlab = "near loaded, in arc: " + ("beyond reach (" + am_n + ")" if not gr or k == "out of reach" else "in reach (no reason)")
                else:
                    sg = 1.0 if off_n > 0 else -1.0
                    own = sg * yaw
                    tw = "toward" if own > 0.5 else "away" if own < -0.5 else "holding"
                    nlab = "near loaded, off arc " + ("7-20" if aoff_n < 20 else abin(aoff_n)) + " | " + tw
            # near-side plan state, turn effort, arc crossings
            if nlab.startswith("near loaded, off arc"):
                ps = "none" if plan_state is None else ("turning-this" if plan_state[0] == ns and plan_state[1] else
                                                         "planned-this" if plan_state[0] == ns else
                                                         "turning-other" if plan_state[1] else "planned-other")
                capst = "holdTillIn" if (mode == "Approach" and hold) else mode if mode not in ("Approach", "Broadside", "Rake") else "fighting"
                out["budget"][("Nplan", ps, capst)] += dt
                if nlab.endswith("toward") and aoff_n >= 20:
                    tr = d.get("turnRate", 0) or 0
                    if tr > 0.5:
                        out["lists"]["yawshare"].append(min(abs(yaw) / tr, 2.0))
                        out["lists"]["rudder"].append(abs(d.get("rudder", 0) or 0))
            prevn = getattr(process, "_prev", None)
            key_ = (sh,)
            pv = prev_near.get(sh)
            if pv is not None and pv[0] == ns and g > 0 and rel <= 0.05 and pv[2] and t - pv[3] <= 1.6:
                if (pv[1] > 0) != (off_n > 0) and abs(pv[1]) < 45 and abs(off_n) < 45:
                    fired = any(abs(f_[0] - t) <= 2.0 and SIDES.index(f_[1]) == ns for f_ in fl)
                    out["sec"]["cross_n"] += 1; out["sec"]["cross_fired"] += fired
                    if not fired:
                        c = cur[ns]
                        out["budget"][("crossmiss", c[1] if c else "(none)", "")] += 1
                        out["lists"]["cross_swing"].append(abs(off_n - pv[1]) / max(t - pv[3], 0.1))
                    else:
                        out["lists"]["cross_swing_f"].append(abs(off_n - pv[1]) / max(t - pv[3], 0.1))
            prev_near[sh] = (ns, off_n, g > 0 and rel <= 0.05, t)
            for kk, kv in (("N", "all"), ("Nband", band), ("Nphase", ph), ("Nmode", mode), ("Nlevel", level), ("Nclass", cls)):
                out["budget"][(kk, kv, nlab)] += dt
                out["budget"][(kk, kv, "__total")] += dt
            # plan state + cap state for the out-of-arc seconds
            if rank == 2:
                if mode == "Approach" and hold:
                    cap = "holdTillIn"
                elif mode in ("Evade", "Lure"):
                    cap = "mode no plan"
                elif mode == "Retreat":
                    cap = "retreat cap35"
                elif mode == "Ram":
                    cap = "ram cap15"
                else:
                    cap = "fighting"
                ps = "none" if plan_state is None else ("turning-this" if plan_state[0] == best[4] and plan_state[1] else
                                                          "planned-this" if plan_state[0] == best[4] else
                                                          "turning-other" if plan_state[1] else "planned-other")
                out["budget"][("arcplan", ps, cap)] += dt
                # closing net (own yaw + line rotation)
                sg = 1.0 if off > 0 else -1.0
                net = sg * (brate - yaw)
                out["budget"][("arcnet", "closing" if net < -0.5 else "opening" if net > 0.5 else "steady")] += dt
            for kk, kv in (("all", "all"), ("level", level), ("class", cls), ("mode", mode), ("band", band), ("phase", ph)):
                out["budget"][(kk, kv, lab)] += dt
                out["budget"][(kk, kv, "__total")] += dt
            # volley-equivalent capacity lost (seconds / nominal reload of the side's ammo)
            if am:
                out["budget"][("vlost", lab)] += dt / NOMINAL.get(am, 13.75)
        for e in eps_loaded:
            if e is not None:
                out["sec"]["ep_n"] += 1; out["sec"]["ep_inar"] += e[1]
        # actual volleys by split (the state just before the fire)
        si = 0
        for (tf, side, am, lf, dd, md) in fl:
            out["volleys"][("all", "all")] += 1
            out["volleys"][("level", level)] += 1
            out["volleys"][("class", cls)] += 1
            out["volleys"][("mode", md or "?")] += 1
            out["volleys"][("band", dband(dd))] += 1
            out["volleys"][("phase", "pre" if (phase_t is None or tf < phase_t) else "post")] += 1
        # reload sanity: same side consecutive volleys
        for a_, b_ in zip(fl, fl[1:]):
            out["sec"]["seq_n"] += 1
            out["sec"]["seq_same"] += (a_[1] == b_[1])
        bys = defaultdict(list)
        for v in fl:
            bys[v[1]].append(v)
        for side, vs in bys.items():
            if vs:
                out["lists"]["firstLoadedFor"].append(vs[0][3])
            for a, b in zip(vs, vs[1:]):
                gap = b[0] - a[0]
                out["lists"]["gap:" + b[2]].append(gap)
                out["lists"]["loadedFor:" + b[2]].append(b[3])
                if b[3] is not None and b[3] >= 0:
                    rel = gap - b[3]
                    sup = sum(x[3] for x in supp_ev if x[0] == sh and x[1] == side and a[0] < x[2] <= b[0])
                    ah = any(dd.get("duty", "Normal") != "Normal" for dd in st if a[0] < dd["t"] < b[0] - b[3])
                    clean = (not ah) and sup < 0.05
                    out["lists"]["reload:" + b[2]].append(rel)
                    if clean:
                        out["lists"]["reloadClean:" + b[2]].append(rel)
                    out["lists"]["reloadSup:" + b[2]].append(sup)
                    out["sec"]["rl_n"] += 1; out["sec"]["rl_allhands"] += ah
        # ---- plan episodes
        eps = []
        open_ep = None
        allev = [(tp, typ, sd, dat) for (tp, typ, sd, dat) in pe] + [(f[0], "fire", SIDES.index(f[1]), None) for f in fl]
        allev.sort(key=lambda x: (x[0], 0 if x[1] == "fire" else 1))
        last_t = st[-1]["t"] if st else 0
        st_t = [d_["t"] for d_ in st]
        htl = holdtill[sh]
        def hold_at(tq):
            v = False
            for th, hv in htl:
                if th <= tq:
                    v = hv
                else:
                    break
            return v
        for tp, typ, sd, dat in allev:
            if typ == "turning":
                out["plans"]["turning_logs"] += 1
                out["lists"]["plan_deg"].append(dat["deg"])
                if open_ep and open_ep["side"] == sd:
                    open_ep["recommit"] += 1
                    out["lists"]["recommit_gap"].append(tp - open_ep.get("lastlog", open_ep["t0"]))
                    out["lists"]["recommit_deg"].append(dat["deg"])
                    j_ = bisect.bisect_right(st_t, tp) - 1
                    if j_ >= 0:
                        d_ = st[j_]
                        far_ = "far" if d_.get("dist", 0) > 1.3 * 200 + 40 else "near"
                        out["plans"]["recommit_by:%s:%s:%s" % (d_.get("aiMode"), dband(d_.get("dist", 0)), "hold" if hold_at(tp) else "-")] += 1
                    open_ep["lastlog"] = tp
                    continue
                if open_ep:
                    open_ep["end"] = "switched to other side"; open_ep["t1"] = tp; eps.append(open_ep)
                open_ep = dict(side=sd, t0=tp, deg=dat["deg"], tt=dat["tt"], ready=dat["ready"], ammo=dat["ammo"],
                               dist=dat["dist"], recommit=0)
            elif typ == "planned":
                if open_ep and open_ep["side"] != sd:
                    open_ep["end"] = "switched to other side"; open_ep["t1"] = tp; eps.append(open_ep); open_ep = None
            elif typ == "fire":
                if open_ep:
                    if open_ep["side"] == sd:
                        open_ep["end"] = "volley"; open_ep["t1"] = tp; eps.append(open_ep); open_ep = None
                    else:
                        open_ep["end"] = "other side fired"; open_ep["t1"] = tp; eps.append(open_ep); open_ep = None
            elif typ == "gaveup":
                if open_ep and open_ep["side"] == sd:
                    open_ep["end"] = "gave up (timer): last " + dat["why"]; open_ep["t1"] = tp; open_ep["gaveoff"] = dat["off"]
                    eps.append(open_ep); open_ep = None
            elif typ == "dropped":
                if open_ep:
                    open_ep["end"] = "dropped: " + plan_kind(dat["why"][open_ep["side"]]); open_ep["t1"] = tp
                    eps.append(open_ep); open_ep = None
        if open_ep:
            open_ep["end"] = "battle/ship end"; open_ep["t1"] = last_t; eps.append(open_ep)
        for e in eps:
            out["plans"]["ep"] += 1
            out["plans"]["end:" + e["end"]] += 1
            out["plans"]["recommit"] += e["recommit"]
            dur = e["t1"] - e["t0"]
            if e["end"] == "volley":
                out["lists"]["ep_dur_volley"].append(dur)
                out["lists"]["ep_over_plan"].append(dur - max(e["tt"], e["ready"]))
                out["lists"]["ep_plan_tt"].append(e["tt"])
                out["lists"]["ep_deg_volley"].append(e["deg"])
            else:
                out["lists"]["ep_dur_other"].append(dur)
                out["lists"]["ep_deg_other"].append(e["deg"])
            out["plans"]["degbin:%s:%s" % (abin(e["deg"]) if e["deg"] >= 20 else "<20", "v" if e["end"] == "volley" else "x")] += 1
    return out


FALLBACK = {}


def merge(acc, o):
    for k in ("budget", "volleys", "sec", "plans", "supp", "novol"):
        acc[k].update(o[k])
    for k, v in o["lists"].items():
        acc["lists"][k].extend(v)
    acc["big"].extend(o["big"])
    for k, v in o["reachobs"].items():
        acc["reachobs"][k].extend(v)


def pct(v, q):
    if not v:
        return float("nan")
    v = sorted(v)
    i = min(len(v) - 1, max(0, int(round(q / 100 * (len(v) - 1)))))
    return v[i]


def init(fb):
    FALLBACK.update(fb)


def main():
    run = sys.argv[1]
    first = int(sys.argv[sys.argv.index("--first") + 1]) if "--first" in sys.argv else 0
    files = sorted(glob.glob(os.path.join(run, "w*", "battles", "*.jsonl.gz")))
    if first > 0:
        keep = set()
        for ix in glob.glob(os.path.join(run, "w*", "arena_index.jsonl")):
            with open(ix, encoding="utf-8") as f:
                for line in f:
                    m = re.match(r'\{"id":"([^"]+)","n":(\d+)', line)
                    if m and int(m.group(2)) <= first:
                        keep.add(m.group(1))
        files = [f for f in files if os.path.basename(f)[len("battle_"):-len(".jsonl.gz")] in keep]
    t0 = time.time()
    # pre-pass: reach per class/ammo from 80 battles
    with Pool(24) as p:
        pre = p.map(process, files[:: max(1, len(files) // 80)])
    obs = defaultdict(list)
    for o in pre:
        if o:
            for k, v in o["reachobs"].items():
                obs[k].extend(v)
    fb = {k: pct(v, 50) for k, v in obs.items()}
    allam = defaultdict(list)
    for (c, a), v in obs.items():
        allam[a].extend(v)
    for a, v in allam.items():
        fb[("*", a)] = pct(v, 50)
    with Pool(24, initializer=init, initargs=(fb,)) as p:
        res = p.map(process, files, chunksize=4)
    acc = dict(budget=Counter(), volleys=Counter(), sec=Counter(), plans=Counter(), supp=Counter(), novol=Counter(),
               lists=defaultdict(list), big=[], reachobs=defaultdict(list))
    nb = 0
    for o in res:
        if o:
            merge(acc, o); nb += 1
    report(acc, nb, fb, time.time() - t0)


def report(acc, nb, fb, wall):
    B = acc["budget"]; V = acc["volleys"]; S = acc["sec"]; P = acc["plans"]; L = acc["lists"]
    tot = S["total"]
    print(f"battles {nb}, ship-minutes in budget {tot / 60:.0f}, volleys {V[('all', 'all')]}, "
          f"volleys/ship-min {V[('all', 'all')] / (tot / 60):.2f}, wall {wall:.0f} s")
    print("reach fallback (0.95 range, median of logged):", {f"{k[0]}/{k[1]}": round(v) for k, v in sorted(fb.items())})

    def table(dim, vals, minshare=0.005):
        labs = Counter()
        for key, v in B.items():
            if len(key) == 3 and key[0] == dim and key[2] != "__total":
                labs[key[2]] += v
        order = [l for l, _ in labs.most_common()]
        vd = {"N": "all"}.get(dim, dim[1:] if dim.startswith("N") and dim != "N" else dim)
        print(f"\n== budget by {dim} (share of ship-seconds; last row volleys/ship-min) ==")
        print(f"{'state':52s}" + "".join(f"{str(v):>10s}" for v in vals))
        for lab in order:
            row = [B[(dim, v, lab)] / max(B[(dim, v, '__total')], 1e-9) for v in vals]
            if max(row) < minshare:
                continue
            print(f"{lab[:52]:52s}" + "".join(f"{x * 100:9.1f}%" for x in row))
        print(f"{'ship-minutes':52s}" + "".join(f"{B[(dim, v, '__total')] / 60:10.0f}" for v in vals))
        print(f"{'volleys / ship-min':52s}" + "".join(f"{V[(vd, v)] / max(B[(dim, v, '__total')] / 60, 1e-9):10.2f}" for v in vals))

    table("N", ["all"], 0.0)
    table("Nband", ["0-100", "100-200", "200-300", "300-450", "450+"], 0.01)
    table("Nphase", ["pre", "post"], 0.01)
    table("Nmode", ["Approach", "Broadside", "Rake", "Retreat", "Lure"], 0.01)
    table("Nlevel", ["Easy", "Normal", "Hard"], 0.01)
    table("Nclass", sorted({k[1] for k in B if len(k) == 3 and k[0] == "Nclass"}), 0.01)
    npl = Counter({(k[1], k[2]): v for k, v in B.items() if len(k) == 3 and k[0] == "Nplan"})
    tn = sum(npl.values())
    print("\nnear side loaded & off arc — plan state (from logs) / cap state:")
    for k, v in npl.most_common(10):
        print(f"   {k[0]:14s} {k[1]:12s} {v / tn * 100:5.1f}%")
    ys = L["yawshare"]; rd = L["rudder"]
    print(f"turning toward a near side >=20° off: |yaw|/turnRate p25/50/75 {[round(pct(ys, q), 2) for q in (25, 50, 75)]}, "
          f"|rudder| p50 {pct(rd, 50):.2f}")
    print(f"near side loaded, swung THROUGH its arc between two 1-Hz samples: {S['cross_n']:.0f} "
          f"({S['cross_n'] / (tot / 60):.2f}/ship-min), fired within 2 s: {S['cross_fired'] / max(S['cross_n'], 1) * 100:.0f}%; "
          f"sweep rate p50 missed {pct(L['cross_swing'], 50):.1f}°/s vs fired {pct(L['cross_swing_f'], 50):.1f}°/s")
    cm = Counter({k[1]: v for k, v in B.items() if len(k) == 3 and k[0] == "crossmiss"})
    tc = sum(cm.values())
    print("   missed crossings, AI's last reason:", {k: f"{v / tc * 100:.0f}%" for k, v in cm.most_common(8)})
    print(f"consecutive volleys of a ship from the same side: {S['seq_same'] / max(S['seq_n'], 1) * 100:.0f}% of {S['seq_n']:.0f}")
    table("all", ["all"], 0.0)
    # condensed groups
    grp = Counter()
    for key, v in B.items():
        if len(key) != 3:
            continue
        kk, kv, lab = key
        if kk == "all" and lab != "__total":
            g = lab.split(" |")[0] if lab.startswith("out of arc") else ("in arc, beyond reach" if lab.startswith("in arc, beyond") else lab)
            grp[g] += v
    print("\n== condensed ==")
    for g, v in grp.most_common():
        print(f"  {g:45s} {v / tot * 100:5.1f}%")
    tw = Counter()
    for key, v in B.items():
        if len(key) == 3 and key[0] == "all" and key[2].startswith("out of arc"):
            lab = key[2]
            tw[lab.split("| ")[1]] += v
    st = sum(tw.values())
    print("out-of-arc own turn:", {k: f"{v / st * 100:.0f}%" for k, v in tw.items()})
    net = {k[1]: v for k, v in B.items() if k[0] == "arcnet"}
    sn = sum(net.values())
    print("out-of-arc gap (own yaw + line rotation):", {k: f"{v / sn * 100:.0f}%" for k, v in net.items()})
    pl = Counter({(k[1], k[2]): v for k, v in B.items() if k[0] == "arcplan"})
    print("out-of-arc by plan state / turn-cap state (share of out-of-arc time):")
    for k, v in pl.most_common():
        print(f"   {k[0]:14s} {k[1]:14s} {v / sn * 100:5.1f}%")

    table("band", ["0-100", "100-200", "200-300", "300-450", "450+"])
    table("phase", ["pre", "post"])
    table("mode", ["Approach", "Broadside", "Rake", "Ram", "Retreat", "Evade", "Lure"])
    table("level", ["Easy", "Normal", "Hard"])
    table("class", sorted({k[1] for k in B if len(k) == 3 and k[0] == "class"}))

    print("\n== opportunity ==")
    print(f"hypothetical 'fire whenever a side bears and reaches, nominal reload, same tracks': {S['hyp_volleys']} "
          f"= {S['hyp_volleys'] / (tot / 60):.2f}/ship-min  vs actual {V[('all', 'all')] / (tot / 60):.2f}")
    print(f"loaded episodes (side) {S['ep_n']:.0f}; with >=1 s geometrically in arc+reach: {S['ep_inar']:.0f} "
          f"({S['ep_inar'] / max(S['ep_n'], 1) * 100:.0f}%)")
    vl = Counter({k[1]: v for k, v in B.items() if k[0] == "vlost"})
    print("loaded-but-not-firing capacity, volley-equivalents per ship-min (seconds / nominal reload):")
    for k, v in vl.most_common(25):
        print(f"   {k[:60]:60s} {v / (tot / 60):.3f}")

    print("\n== firing-turn plans ==")
    sm = tot / 60
    print(f"'turning N° now' logs {P['turning_logs']} ({P['turning_logs'] / sm:.2f}/ship-min); episodes {P['ep']} "
          f"({P['ep'] / sm:.2f}/ship-min); recommits same side {P['recommit']}")
    ends = Counter({k[4:]: v for k, v in P.items() if k.startswith("end:")})
    for k, v in ends.most_common(20):
        print(f"   {k[:70]:70s} {v:6d} {v / max(P['ep'], 1) * 100:5.1f}%")
    d = L["plan_deg"]
    print("planned turn deg p10/50/90:", [round(pct(d, q)) for q in (10, 50, 90)],
          "| volley eps deg p50", round(pct(L['ep_deg_volley'], 50)), "| failed eps deg p50", round(pct(L['ep_deg_other'], 50)))
    for b in ("<20", "20-50", "50-90", ">90"):
        v = P[f"degbin:{b}:v"]; x = P[f"degbin:{b}:x"]
        print(f"   plan turn {b:6s}: {v + x:6d} episodes, {v / max(v + x, 1) * 100:4.0f}% end in a volley")
    print("episode duration to volley p50/p90:", round(pct(L['ep_dur_volley'], 50), 1), round(pct(L['ep_dur_volley'], 90), 1),
          "| failed p50/p90:", round(pct(L['ep_dur_other'], 50), 1), round(pct(L['ep_dur_other'], 90), 1))
    big = acc["big"]
    for src in ("dropped", "novolley"):
        b = [x for x in big if x[3] == src]
        if not b:
            continue
        ang = [x[1] for x in b]; lim = [x[2] for x in b]
        print(f"'turn too big' in {src}: {len(b)} ({len(b) / sm:.2f}/ship-min); angle p10/50/90 {[round(pct(ang, q)) for q in (10, 50, 90)]}; "
              f"limit p10/50/90 {[round(pct(lim, q)) for q in (10, 50, 90)]}; angle<=70 {sum(a <= 70 for a in ang) / len(b) * 100:.0f}%, "
              f"<=90 {sum(a <= 90 for a in ang) / len(b) * 100:.0f}%, >150 {sum(a > 150 for a in ang) / len(b) * 100:.0f}%; "
              f"limit<70 {sum(l < 70 for l in lim) / len(b) * 100:.0f}%")
        lb = Counter()
        for x in b:
            lb["lim<=45" if x[2] <= 45 else "lim46-65" if x[2] <= 65 else "lim66-100" if x[2] <= 100 else "lim>100"] += 1
        print("    limits:", dict(lb))

    print("\n== reload sanity ==")
    for am in ("Round", "Chain", "Grape"):
        g = L["gap:" + am]; r = L["reload:" + am]; lf = L["loadedFor:" + am]
        if not g:
            continue
        rc = L["reloadClean:" + am]; sp = L["reloadSup:" + am]
        print(f"   {am}: clean reloads (no all-hands, no suppression) n={len(rc)} p10/50/90 {[round(pct(rc, q), 1) for q in (10, 50, 90)]}; "
              f"suppression per reload mean {sum(sp) / max(len(sp), 1):.2f} s")
        print(f"{am:6s} nominal {NOMINAL[am]:5.2f}s | same-side gap n={len(g)} p10/50/90 {[round(pct(g, q), 1) for q in (10, 50, 90)]} "
              f"| reload (gap - loadedFor) p10/50/90 {[round(pct(r, q), 1) for q in (10, 50, 90)]} "
              f"| loaded->volley p50/p90 {[round(pct(lf, q), 1) for q in (50, 90)]} mean {sum(lf) / max(len(lf), 1):.1f} >30s {sum(x > 30 for x in lf) / max(len(lf), 1) * 100:.0f}%")
    fl_ = L["firstLoadedFor"]
    print("first volley of a side: loadedFor p50/p90", [round(pct(fl_, q), 1) for q in (50, 90)],
          f"| reload intervals with all-hands duty: {S['rl_allhands'] / max(S['rl_n'], 1) * 100:.0f}%")
    nv = acc["novol"]
    for grpk in ("all", "Approach", "Broadside", "Rake"):
        tot_ = sum(v for k, v in nv.items() if k[0] == grpk)
        if not tot_:
            continue
        print(f"'no volley for' status lines ({grpk}, n={tot_}; 5-s samples of silences >=15 s within 1.1x worth range):")
        for k, v in sorted(((k, v) for k, v in nv.items() if k[0] == grpk), key=lambda x: -x[1])[:9]:
            print(f"     {k[1][:85]:85s} {v / tot_ * 100:5.1f}%")
    tnw = sum(v for k, v in nv.items() if k[0] == "nearwhy")
    print(f"   no side planned: the loaded side nearest to bearing — why no plan (n={tnw}):",
          {k[1]: f"{v / tnw * 100:.0f}%" for k, v in sorted(((k, v) for k, v in nv.items() if k[0] == "nearwhy"), key=lambda x: -x[1])})
    rg = L["recommit_gap"]
    print(f"re-logged 'turning' on the same side within an episode: gap p10/25/50/75/90 {[round(pct(rg, q), 2) for q in (10, 25, 50, 75, 90)]} s; "
          f"<=1 s {sum(x <= 1 for x in rg) / max(len(rg), 1) * 100:.0f}%; deg at re-log p50 {pct(L['recommit_deg'], 50):.0f}")
    rb = Counter({k[12:]: v for k, v in P.items() if k.startswith("recommit_by:")})
    trb = sum(rb.values())
    print("   re-logs by mode:band:holdTillIn —", {k: f"{v / trb * 100:.0f}%" for k, v in rb.most_common(12)})
    eo = L["ep_over_plan"]
    print(f"volley episodes: planned time p50 {pct(L['ep_plan_tt'], 50):.1f} s; real minus max(plan turn, reload) p25/50/75/90 "
          f"{[round(pct(eo, q), 1) for q in (25, 50, 75, 90)]}")
    tl = sum(v for k, v in nv.items() if k[0] == "lastcheck")
    print("   loaded sides' last check in those lines:", {k[1]: f"{v / tl * 100:.0f}%" for k, v in sorted(((k, v) for k, v in nv.items() if k[0] == "lastcheck"), key=lambda x: -x[1])})
    su = acc["supp"]
    print(f"suppression logs {su['n']}, total +{su['sec']:.0f} s ({su['sec'] / max(su['n'], 1):.1f} s each, "
          f"{su['sec'] / sm:.2f} s per ship-min)")


if __name__ == "__main__":
    main()
