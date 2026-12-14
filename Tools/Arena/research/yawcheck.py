"""#152: the turn rate the bot reckons with (state.turnRate = helm.TurnRateNow) against the real yaw rate with the rudder hard over."""
import sys,glob,gzip,json,os
from multiprocessing import Pool
def pct(v,p): v=sorted(v); return v[min(len(v)-1,int(len(v)*p/100))]
def proc(f):
    out=[]; run={}
    try:
        for l in gzip.open(f,'rt',encoding='utf-8'):
            if '"e":"state"' not in l: continue
            j=json.loads(l); s=j['ship']; r=j.get('rudder',0)
            if j.get('aiMode') in ('Idle','Struck',None): run[s]=0; continue
            if abs(r)>=0.9 and (run.get(s,0)==0 or (r>0)==(run[s]>0)):
                run[s]=run.get(s,0)+(1 if r>0 else -1)
            else: run[s]=0
            n=abs(run[s])
            if n>=1 and j.get('turnRate',0)>0.5:
                out.append((min(n,12),abs(j.get('yawRate',0))/j['turnRate'],j['speed'],j.get('class','')))
    except Exception: pass
    return out
if __name__=='__main__':
    files=sorted(glob.glob(os.path.join(sys.argv[1],'w*','battles','*.jsonl.gz')))[:int(sys.argv[2]) if len(sys.argv)>2 else None]
    with Pool(24) as p: res=p.map(proc,files,chunksize=4)
    T=[x for r in res for x in r]
    print('seconds with the rudder hard over (|rudder|>=0.9):',len(T))
    print('s hard over | real yaw rate / reckoned rate p25 p50 p75 | n')
    for n in (1,2,3,4,5,6,8,10,12):
        S=[x[1] for x in T if x[0]==n]
        if S: print(f"   {n:>2}{'+' if n==12 else ' '}     | {pct(S,25):4.2f} {pct(S,50):4.2f} {pct(S,75):4.2f} | {len(S)}")
    for lo,hi in ((0,3),(3,6),(6,9),(9,99)):
        S=[x[1] for x in T if x[0]>=8 and lo<=x[2]<hi]
        if S: print(f"   steady (8 s+), speed {lo}-{hi} m/s: p50 {pct(S,50):4.2f}  n {len(S)}")
