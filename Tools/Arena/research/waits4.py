"""The waits where the guns just do not come on (python waits4.py <run> [lo hi] [show N]): she stays on that side, in reach,
he has way and his rig. What steered, what the planner and the gunner said; prints the N-th such wait second by second."""
import sys,glob,gzip,json,os,re
from collections import defaultdict,Counter
src='ArenaData/'+sys.argv[1]; lo=float(sys.argv[2]) if len(sys.argv)>2 else 300; hi=float(sys.argv[3]) if len(sys.argv)>3 else 450
show=int(sys.argv[4]) if len(sys.argv)>4 else -1
def q(v,p): v=sorted(v); return v[min(len(v)-1,int(len(v)*p))] if v else 0
def da(a,b): return (b-a+180)%360-180
num=lambda s: re.sub(r'[-+]?\d+(\.\d+)?','N',s)
EP=[]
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
                    w=b['t']-rows[start]['t']
                    if w>10:
                        seg=rows[start:i]; n=len(seg)
                        other=sum(1 for r in seg if (r['bearing']>0)!=(side=='S'))/n
                        crip=sum(1 for r in seg if r.get('rig',1)<0.5 or r['speed']<2)/n
                        far=sum(1 for r in seg if r['dist']>520)/n
                        rep=sum(1 for r in seg if r.get('duty','Normal')!='Normal')/n
                        if crip<=0.5 and other<=0.4 and far<=0.4 and rep<=0.5: EP.append((f,name,side,rows[start]['t'],b['t'],seg))
                    start=None
S=Counter(); G=Counter(); PL=Counter(); tot=0; P=defaultdict(list)
D=re.compile(r'decision — heading (\d+)° \(now (\d+)°.*?\): (.*)$')
for f,name,side,t0,t1,seg in EP:
    w=t1-t0; tot+=w; full='Port' if side=='P' else 'Starboard'
    steer=None; cs=Counter(); cg=Counter(); cp=Counter()
    for l in gzip.open(f,'rt',encoding='utf-8'):
        if '"e":"log"' not in l or ('[AI] '+name+':') not in l: continue
        j=json.loads(l); t=j['t']; x=j['text']
        if t<t0-4 or t>t1: continue
        m=D.search(x)
        if m:
            ww=m.group(3); k='volley turn onto '+('this' if full in ww else 'the OTHER')+' side' if 'onto the firing heading' in ww and 'held within' not in ww else num(ww.split(':')[0].split(';')[0])[:28]+(' (held near firing heading)' if 'held within' in ww else '')
            cs[k]+=1
        elif full+' loaded, holds fire' in x: cg[num(x.split('holds fire — ')[1])[:46]]+=1
        elif 'volley plan dropped' in x or ' — gave up' in x or 'no plan' in x and 'no volley for' in x:
            if 'volley plan dropped' in x:
                for part in x.split('dropped — ')[1].split('; '): cp['dropped: '+num(part)[:60]]+=1
            elif 'gave up' in x: cp['gave up: '+num(x.split(': ',1)[1])[:60]]+=1
    for c,C in ((cs,S),(cg,G),(cp,PL)):
        z=sum(c.values())
        for k,v in c.items(): C[k]+=w*v/z
    for r in seg:
        beam=90 if side=='S' else -90; e=da(beam,r['bearing']); ahead=-e if side=='S' else e
        P['ahead'].append(ahead); P['helm'].append(abs(r['helm'])); P['use'].append(abs(r.get('yawRate',0))/max(r['turnRate'],0.3)); P['tr'].append(r['turnRate']); P['los'].append(abs(r.get('bearingRate',0)))
        P['err'].append(abs(da(r['heading'],r['want'])) if 'want' in r else 0); P['spd'].append(r['speed']); P['fspd'].append(r.get('foeSpeed',0)); P['twa'].append(r['twa']); P['dist'].append(r['dist'])
print(f"{sys.argv[1]} {lo:.0f}-{hi:.0f} m: {len(EP)} waits where the guns just do not come on, {tot/60:.0f} ship-min, mean {tot/max(len(EP),1):.0f} s")
for nm,k in (('she ahead (+) / aft (-) of the beam, °','ahead'),('bow off the wanted heading, °','err'),('|helm|','helm'),('share of his turn rate in use','use'),('his turn rate, °/s','tr'),('the line to her turns, °/s','los'),('his speed','spd'),('her speed','fspd'),('his angle to the wind','twa'),('range','dist')):
    v=P[k]; print(f"   {nm:38} p10 {q(v,.1):6.1f}  p25 {q(v,.25):6.1f}  p50 {q(v,.5):6.1f}  p75 {q(v,.75):6.1f}  p90 {q(v,.9):6.1f}")
print('   who steered:  '+' | '.join(f"{k} {v/tot*100:.0f}%" for k,v in S.most_common(7)))
print('   the gunner:   '+' | '.join(f"{k} {v/tot*100:.0f}%" for k,v in G.most_common(6)))
print('   the planner:  '+' | '.join(f"{k} {v/tot*100:.0f}%" for k,v in PL.most_common(8)))
if show>=0 and show<len(EP):
    f,name,side,t0,t1,seg=sorted(EP,key=lambda e:-(e[4]-e[3]))[show]
    print(f"--- {os.path.basename(f)} {name} side {side} {t0:.0f}-{t1:.0f}")
    for l in gzip.open(f,'rt',encoding='utf-8'):
        if '"e":"state"' in l:
            j=json.loads(l)
            if j['ship']==name and t0-6<=j['t']<=min(t1+2,t0+70) and 'bearing' in j:
                print(f"{j['t']:5.0f} {j.get('aiMode','')[:5]:5} d {j['dist']:3.0f} hdg {j['heading']:3.0f} want {j.get('want',0):3.0f} brg {j['bearing']:+4.0f} helm {j['helm']:+.2f} yaw {j.get('yawRate',0):+4.1f}/{j['turnRate']:.1f} spd {j['speed']:4.1f} sail {j['sail']:.2f} twa {j['twa']:3.0f} rl P{j['portReload']:2.0f} S{j['stbdReload']:2.0f} LOS {j.get('bearingRate',0):+4.1f} foe spd {j.get('foeSpeed',0):4.1f} hdg {j.get('foeHeading',0):3.0f}")
        elif '"e":"log"' in l and ('[AI] '+name+':') in l:
            j=json.loads(l); x=j['text']
            if t0-6<=j['t']<=min(t1+2,t0+70) and any(k in x for k in ('decision — heading','volley','holds fire','fires ','plan clock','no volley')): print(f"{j['t']:7.1f}   {x[x.find(':',5)+2:][:230]}")
