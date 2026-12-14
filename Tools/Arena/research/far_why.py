"""Why the ships are beyond 450 m (python far_why.py <run>): the opening, and each time the range opens past 450 m again."""
import sys,glob,gzip,json,os
from collections import Counter,defaultdict
src='ArenaData/'+sys.argv[1]
def da(a,b): return abs((b-a+180)%360-180)
open_s=0; tot=0; allsec=0; EP=defaultdict(list); MODES=Counter(); firstC=[]
for f in sorted(glob.glob(src+'/w*/battles/*.jsonl.gz'))[:int(os.environ.get('NF','100000'))]:
    by=defaultdict(list)
    for l in gzip.open(f,'rt',encoding='utf-8'):
        if '"e":"state"' in l:
            j=json.loads(l); by[round(j['t'])].append(j)
    ts=sorted(by); met=False; ep=None
    for t in ts:
        r=by[t]
        if len(r)<2 or 'dist' not in r[0]: continue
        d=r[0]['dist']; allsec+=2
        if d<450:
            if not met: met=True; firstC.append(t)
            if ep: EP[ep[0]].append(t-ep[1]); ep=None
            continue
        tot+=2
        if not met: open_s+=2; continue
        if ep is None:
            a,b=r[0],r[1]
            rel=da(a['heading'],b['heading'])
            kind='opposite courses (they pass each other)' if rel>120 else 'same way (side by side / chase)' if rel<60 else 'crossing courses'
            ma,mb=a.get('aiMode'),b.get('aiMode')
            if 'Retreat' in (ma,mb): kind='one of them retreats'
            ep=(kind,t); MODES[f"{ma}/{mb}" if (ma or '')<=(mb or '') else f"{mb}/{ma}"]+=1
    if ep: EP[ep[0]].append(ts[-1]-ep[1])
print(f"{sys.argv[1]}: ship-time beyond 450 m {tot/60:.0f} min = {tot/max(allsec,1)*100:.0f}% of all; the opening (before they first come within 450 m) {open_s/60:.0f} min = {open_s/max(tot,1)*100:.0f}% of it, first within 450 m at p50 {sorted(firstC)[len(firstC)//2] if firstC else 0} s")
for k,v in sorted(EP.items(),key=lambda x:-sum(x[1])):
    v2=sorted(v); print(f"   the range opens past 450 m again — {k}: {len(v)} times, {2*sum(v)/60:.0f} ship-min ({2*sum(v)/max(tot,1)*100:.0f}% of the far time), lasts p50 {v2[len(v2)//2]} s, p90 {v2[int(len(v2)*.9)]} s")
print('   modes of the two at that moment:', ', '.join(f"{k} {n}" for k,n in MODES.most_common(6)))
