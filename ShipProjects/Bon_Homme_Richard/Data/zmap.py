"""Bon Homme Richard: the kit plans' upper works lowered to the real ship (MECHANICS.md -> M13.8, 2026-12-12).

The kit (sheets 1-3) draws the hull 1.45 m too tall above the 12-pdr gun deck: the forecastle and quarterdeck 2.65 m over
the gun deck (Indiamen and frigates of the time ~1.9-2.0 m; Victory's tweens 2.0-2.15 m) and the rail 2.2 m over them
(~1.4-1.5 m). The NARA wooden model (Reference/nav_098629203.jpg) has keel->rail ~0.26 of the length; the kit plan 0.32.
Below the gun-deck port tops (10.25 m above the keel bottom) the plan is kept as drawn (hold 19 ft, lower deck, ports).
zmap(z): plan height (m above the keel bottom) -> model height; piecewise linear."""
import numpy as np
#      plan    model
PTS = [(0.0,   0.0),
       (10.25, 10.25),   # top of the 12-pdr ports: everything below as on the plans
       (11.5,  10.8),    # forecastle / quarterdeck / gangways: 2.65 -> 1.95 m over the gun deck (8.85)
       (13.7,  12.25),   # waist rail: 2.2 -> 1.45 m over the quarterdeck
       (20.0,  16.4)]    # above: the same slope (0.66)
def zmap(z):
    return float(np.interp(z, [p[0] for p in PTS], [p[1] for p in PTS]))
def zunmap(z):
    return float(np.interp(z, [p[1] for p in PTS], [p[0] for p in PTS]))
