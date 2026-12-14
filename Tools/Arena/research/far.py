"""Beyond 450 m: where the time goes (python far.py <run>). Per ship-second: sub-band, mode, the side toward her."""
import sys,glob,gzip,json,os
from collections import defaultdict,Counter
src='ArenaData/'+sys.argv[1]; ARC=12
B=defaultdict(Counter); M=defaultdict(Counter); V=Counter(); T=Counter(); PH=defaultdict(Counter); CL=defaultdict(list)
def band(d): return '450-520' if d<520 else '520-584' if d<584 else '584+'
for f in sorted(glob.glob(src+'/w*/battles/*.jsonl.gz'))[:int(os.environ.get('NF','100000'))]:
    rows=[]
    for l in gzip.open(f,'rt',encoding='utf-8'):
        if '"e":"state"' in l: rows.append(json.loads(l))
    prev={}; fired=set()
    for j in rows:
        s=j['ship']; p=prev.get(s); prev[s]=(j['portReload'],j['stbdReload'])
        d=j.get('dist',0)
        v=0
        if p:
            if j['portReload']>p[0]+8 and p[0]<1: v+=1
            if j['stbdReload']>p[1]+8 and p[1]<1: v+=1
        if v: fired.add(s)
        if d<450 or 'bearing' not in j or j.get('aiMode') in (None,'Idle','Struck'): continue
        b=band(d); T[b]+=1; V[b]+=v
        st=j['bearing']>0; rl=j['stbdReload'] if st else j['portReload']; off=abs(abs(j['bearing'])-90)
        c='reloading' if rl>0 else 'loaded, in arc' if off<=ARC else 'loaded, off arc 12-40' if off<=40 else 'loaded, bow/stern on (40+)'
        B[b][c]+=1; M[b][j['aiMode']]+=1; PH[b]['before his first broadside' if s not in fired else 'after']+=1; CL[b].append(j.get('closing',0))
tot=sum(T.values())
for b in ('450-520','520-584','584+'):
    n=max(T[b],1); c=sorted(CL[b])
    print(f"{b:8} {T[b]/60:5.0f} ship-min ({T[b]/max(tot,1)*100:.0f}% of the far time), {V[b]/(n/60):.2f} volleys/min | "+', '.join(f"{k} {x/n*100:.0f}%" for k,x in B[b].most_common())+" | modes "+', '.join(f"{k} {x/n*100:.0f}%" for k,x in M[b].most_common(4))+" | "+', '.join(f"{k} {x/n*100:.0f}%" for k,x in PH[b].most_common())+(f" | closing p50 {c[len(c)//2]:+.1f} m/s" if c else ''))
