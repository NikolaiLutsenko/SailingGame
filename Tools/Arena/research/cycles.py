"""Broadside cycles by distance band (python cycles.py <run>): from one broadside of a side to its next —
how long the loading took and why, how long it then waited loaded and where she was."""
import sys,glob,gzip,json,os
from collections import defaultdict,Counter
src='ArenaData/'+sys.argv[1]
BANDS=((0,200),(200,300),(300,450),(450,584))
def band(d):
    for lo,hi in BANDS:
        if lo<=d<hi: return f"{lo}-{hi}"
    return None
def q(v,p): v=sorted(v); return v[min(len(v)-1,int(len(v)*p))] if v else 0
S=defaultdict(lambda: defaultdict(list)); A=defaultdict(Counter); M=defaultdict(Counter); W=defaultdict(Counter)
for f in sorted(glob.glob(src+'/w*/battles/*.jsonl.gz'))[:int(os.environ.get('NF','100000'))]:
    ships=defaultdict(list)
    for l in gzip.open(f,'rt',encoding='utf-8'):
        if '"e":"state"' in l:
            j=json.loads(l)
            if 'bearing' in j: ships[j['ship']].append(j)
    for rows in ships.values():
        for side,key,ammo in (('P','portReload','portAmmo'),('S','stbdReload','stbdAmmo')):
            fire=None; loaded=None; duty=0; n=0; info=None
            for i in range(1,len(rows)):
                a,b=rows[i-1],rows[i]
                if b[key]>a[key]+8 and a[key]<1:      # fired
                    if fire is not None and loaded is not None and info:
                        bd=info['band']
                        if bd:
                            s=S[bd]; s['load'].append(loaded-fire); s['wait'].append(b['t']-loaded); s['duty'].append(duty/max(n,1)); s['cycle'].append(b['t']-fire)
                            s['off'].append(info['off']); s['facing'].append(info['facing']); A[bd][info['ammo']]+=1; M[bd][info['mode']]+=1
                            wt=b['t']-loaded
                            W[bd]['fired within 3 s' if wt<=3 else '3-10 s' if wt<=10 else '10-25 s' if wt<=25 else 'over 25 s']+=1
                    fire=b['t']; loaded=None; duty=0; n=0; info=None
                elif fire is not None and loaded is None:
                    n+=1; duty+=b.get('duty','Normal')!='Normal'
                    if b[key]<=0:
                        loaded=b['t']
                        facing=(b['bearing']>0)==(side=='S')
                        info={'band':band(b['dist']),'off':abs(abs(b['bearing'])-90),'facing':facing,'ammo':b.get(ammo,'?'),'mode':b.get('aiMode','?')}
print(f"{sys.argv[1]}: cycles of one side, by the range when it came loaded")
for lo,hi in BANDS:
    bd=f"{lo}-{hi}"; s=S[bd]; n=len(s['load'])
    if not n: continue
    mean=lambda v: sum(v)/max(len(v),1)
    print(f"== {bd} m: {n} cycles | cycle mean {mean(s['cycle']):.1f} s = loading {mean(s['load']):.1f} (p50 {q(s['load'],.5):.0f}, p90 {q(s['load'],.9):.0f}) + waiting loaded {mean(s['wait']):.1f} (p50 {q(s['wait'],.5):.0f}, p90 {q(s['wait'],.9):.0f})")
    print(f"   loading: all hands off the guns {mean(s['duty'])*100:.0f}% of it; cycles with any such time {sum(1 for x in s['duty'] if x>0)/n*100:.0f}% (their loading mean {mean([l for l,d in zip(s['load'],s['duty']) if d>0]):.1f} s, the others {mean([l for l,d in zip(s['load'],s['duty']) if d==0]):.1f} s) | shot: "+', '.join(f"{k} {c/n*100:.0f}%" for k,c in A[bd].most_common()))
    print(f"   when it came loaded: the side faced her {mean(s['facing'])*100:.0f}% | she off its beam p50 {q(s['off'],.5):.0f}°, within 12° {sum(1 for x in s['off'] if x<=12)/n*100:.0f}% | modes "+', '.join(f"{k} {c/n*100:.0f}%" for k,c in M[bd].most_common(3)))
    print("   waited loaded: "+', '.join(f"{k} {W[bd][k]/n*100:.0f}%" for k in ('fired within 3 s','3-10 s','10-25 s','over 25 s')))
