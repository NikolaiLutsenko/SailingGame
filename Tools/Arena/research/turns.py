import sys,glob,gzip,json,os
from multiprocessing import Pool
def proc(f):
    out=[]
    try:
        for l in gzip.open(f,'rt',encoding='utf-8'):
            if '"e":"turn"' in l:
                j=json.loads(l)
                if j.get('planDeg',0)>0 and j.get('modeIn') in ('Broadside','Rake','Approach') and j.get('distIn',999)<450:
                    out.append((j['planDeg'],abs(j['deg']),j['plan'],j['dur'],j.get('wantJumps',0)))
    except Exception: pass
    return out
def pct(v,p): v=sorted(v); return v[min(len(v)-1,int(len(v)*p/100))]
if __name__=='__main__':
    files=sorted(glob.glob(os.path.join(sys.argv[1],'w*','battles','*.jsonl.gz')))
    with Pool(24) as p: res=p.map(proc,files,chunksize=4)
    T=[x for r in res for x in r]
    print('turns with a plan, fighting, <450 m:',len(T))
    for lo,hi in ((0,20),(20,50),(50,90),(90,181)):
        S=[x for x in T if lo<=x[0]<hi]
        if not S: continue
        over=[x[1]/max(x[0],1) for x in S]; late=[x[3]/max(x[2],1) for x in S]
        tot=sum(x[3] for x in S)
        print(f"planned {lo:3}-{hi:3} deg: n {len(S):5}  real deg/planned p50 {pct(over,50):4.1f} p75 {pct(over,75):4.1f} p90 {pct(over,90):5.1f} | real s/planned p50 {pct(late,50):4.1f} p90 {pct(late,90):5.1f} | dur p50 {pct([x[3] for x in S],50):5.1f} s p90 {pct([x[3] for x in S],90):5.1f} | want jumps p50 {pct([x[4] for x in S],50)} | total {tot/60:6.0f} min")

    print('by jumps of the wanted heading (>30 deg) during the turn:')
    for a,b in ((0,1),(1,2),(2,4),(4,8),(8,999)):
        S=[x for x in T if a<=x[4]<b]
        if S: print(f"  jumps {a}-{b-1 if b<999 else '+'}: {len(S)/len(T)*100:5.1f}% of turns, {sum(x[3] for x in S)/sum(x[3] for x in T)*100:5.1f}% of turning time | dur p50 {pct([x[3] for x in S],50):5.1f} s | real s/planned p50 {pct([x[3]/max(x[2],1) for x in S],50):4.1f} | real deg/planned p50 {pct([x[1]/max(x[0],1) for x in S],50):4.1f}")
