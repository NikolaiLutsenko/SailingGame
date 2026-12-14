"""Long waits by cause (python waits3.py <run> [lo hi])."""
import sys,glob,gzip,json,os
from collections import defaultdict,Counter
src='ArenaData/'+sys.argv[1]; lo=float(sys.argv[2]) if len(sys.argv)>2 else 300; hi=float(sys.argv[3]) if len(sys.argv)>3 else 450
def q(v,p): v=sorted(v); return v[min(len(v)-1,int(len(v)*p))] if v else 0
C=Counter(); SEC=Counter(); L=Counter(); LS=Counter(); tot=0; allband=0
for f in sorted(glob.glob(src+'/w*/battles/*.jsonl.gz'))[:int(os.environ.get('NF','100000'))]:
    ships=defaultdict(list)
    for l in gzip.open(f,'rt',encoding='utf-8'):
        if '"e":"state"' in l:
            j=json.loads(l)
            if 'bearing' in j: ships[j['ship']].append(j)
    for name,rows in ships.items():
        allband+=sum(1 for r in rows if lo<=r['dist']<hi)
        for side,key in (('P','portReload'),('S','stbdReload')):
            start=None
            for i in range(1,len(rows)):
                a,b=rows[i-1],rows[i]
                if a[key]>0 and b[key]<=0 and lo<=b['dist']<hi and (b['bearing']>0)==(side=='S') and b.get('aiMode') not in (None,'Idle','Struck','Retreat'): start=i
                elif start is not None and (b[key]>a[key]+8 or i==len(rows)-1 or b.get('aiMode') in ('Retreat','Struck')):
                    w=b['t']-rows[start]['t']
                    if w>10:
                        seg=rows[start:i]; n=len(seg)
                        other=sum(1 for r in seg if (r['bearing']>0)!=(side=='S'))/n
                        crip=sum(1 for r in seg if r.get('rig',1)<0.5 or r['speed']<2)/n
                        far=sum(1 for r in seg if r['dist']>520)/n
                        rep=sum(1 for r in seg if r.get('duty','Normal')!='Normal')/n
                        herc=sum(1 for r in seg if r.get('foeRig',1)<0.3)/n
                        k=('he is crippled (rig under 50% or under 2 m/s)' if crip>0.5 else 'she went over to his other side' if other>0.4 else 'the range opened past 520 m' if far>0.4
                           else 'all hands at repairs' if rep>0.5 else 'she is on that side, in reach, he has way: the guns just do not come on')
                        C[k]+=1; SEC[k]+=w; tot+=w
                        lb='10-25 s' if w<=25 else '25-60 s' if w<=60 else 'over 60 s'; L[lb]+=1; LS[lb]+=w
                    start=None
print(f"{sys.argv[1]} {lo:.0f}-{hi:.0f} m: long waits {sum(C.values())}, {tot/60:.0f} ship-min = {tot/max(allband,1)*100:.0f}% of the ship-time in this band")
print('   by length: '+' | '.join(f"{k}: {L[k]} waits, {LS[k]/tot*100:.0f}% of the seconds" for k in ('10-25 s','25-60 s','over 60 s')))
for k,c in sorted(SEC.items(),key=lambda x:-x[1]): print(f"   {c/tot*100:4.0f}% of the seconds, {C[k]:3} waits, mean {c/C[k]:3.0f} s — {k}")
