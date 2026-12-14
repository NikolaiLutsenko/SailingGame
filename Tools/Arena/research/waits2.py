"""Inside the long waits (python waits2.py <run> [lo hi]): second by second while a side toward her waits loaded over 10 s."""
import sys,glob,gzip,json,os
from collections import defaultdict,Counter
src='ArenaData/'+sys.argv[1]; lo=float(sys.argv[2]) if len(sys.argv)>2 else 300; hi=float(sys.argv[3]) if len(sys.argv)>3 else 450
def q(v,p): v=sorted(v); return v[min(len(v)-1,int(len(v)*p))] if v else 0
def da(a,b): return (b-a+180)%360-180
P=defaultdict(list); K=Counter(); ex=[]
for f in sorted(glob.glob(src+'/w*/battles/*.jsonl.gz'))[:int(os.environ.get('NF','100000'))]:
    ships=defaultdict(list)
    for l in gzip.open(f,'rt',encoding='utf-8'):
        if '"e":"state"' in l:
            j=json.loads(l)
            if 'bearing' in j: ships[j['ship']].append(j)
    for name,rows in ships.items():
        for side,key in (('P','portReload'),('S','stbdReload')):
            start=None
            for i in range(1,len(rows)):
                a,b=rows[i-1],rows[i]
                if a[key]>0 and b[key]<=0 and lo<=b['dist']<hi and (b['bearing']>0)==(side=='S') and b.get('aiMode') not in (None,'Idle','Struck','Retreat'): start=i
                elif start is not None and (b[key]>a[key]+8 or i==len(rows)-1 or b.get('aiMode') in ('Retreat','Struck')):
                    if b['t']-rows[start]['t']>10:
                        seg=rows[start:i]
                        if len(ex)<400: ex.append((b['t']-rows[start]['t'],f,name,rows[start]['t'],b['t']))
                        for r in seg:
                            beam=90 if side=='S' else -90
                            e=da(beam,r['bearing'])            # + = she is aft of the beam for S... sign by side below
                            ahead=-e if side=='S' else e       # + = she is ahead of the beam
                            sg=1 if ahead>0 else -1            # the way he must turn his bow relative to her: toward where she is
                            P['ahead'].append(ahead); P['helm'].append(abs(r['helm'])); P['spd'].append(r['speed']); P['fspd'].append(r.get('foeSpeed',0))
                            P['tr'].append(r['turnRate']); P['yawuse'].append(abs(r.get('yawRate',0))/max(r['turnRate'],0.3)); P['los'].append(abs(r.get('bearingRate',0)))
                            P['err'].append(abs(da(r['heading'],r['want'])) if 'want' in r else 0); P['sail'].append(r['sail']); P['rig'].append(r.get('rig',1)); P['twa'].append(r['twa'])
                            K['she is AHEAD of the beam' if ahead>12 else 'she is AFT of the beam' if ahead<-12 else 'she is within the arc']+=1
                            K2='his rig under 50%' if r.get('rig',1)<0.5 else 'speed under 2 m/s' if r['speed']<2 else 'ok'
                            K['~'+K2]+=1
                    start=None
n=len(P['helm'])
print(f"{sys.argv[1]} {lo:.0f}-{hi:.0f} m, inside the waits over 10 s: {n/60:.0f} ship-min")
print('   '+' | '.join(f"{k} {c/n*100:.0f}%" for k,c in K.most_common() if not k.startswith('~')))
print('   '+' | '.join(f"{k[1:]} {c/n*100:.0f}%" for k,c in K.most_common() if k.startswith('~')))
for nm,k in (('she ahead (+) / aft (-) of the beam, °','ahead'),('bow off the wanted heading, °','err'),('|helm|','helm'),('share of his turn rate in use','yawuse'),('his turn rate available, °/s','tr'),('the line to her turns, °/s','los'),('his speed, m/s','spd'),('her speed, m/s','fspd'),('his sail','sail'),('his rig','rig'),('his angle to the wind, °','twa')):
    v=P[k]; print(f"   {nm:40} p10 {q(v,.1):6.1f}  p25 {q(v,.25):6.1f}  p50 {q(v,.5):6.1f}  p75 {q(v,.75):6.1f}  p90 {q(v,.9):6.1f}")
ex.sort(reverse=True)
print('   longest:', [(round(w),os.path.basename(f)[7:27],nm,round(t0)) for w,f,nm,t0,t1 in ex[:4]])
