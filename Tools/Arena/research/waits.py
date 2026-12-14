"""Long waits with a side loaded, by range band (python waits.py <run> [lo hi]): a side came loaded at lo..hi m and
did not fire for over 10 s — where she was, what he was doing, what the gunner said."""
import sys,glob,gzip,json,os,re
from collections import defaultdict,Counter
src='ArenaData/'+sys.argv[1]; lo=float(sys.argv[2]) if len(sys.argv)>2 else 300; hi=float(sys.argv[3]) if len(sys.argv)>3 else 450
def q(v,p): v=sorted(v); return v[min(len(v)-1,int(len(v)*p))] if v else 0
H=re.compile(r'\[AI\] (\S+): (Port|Starboard) loaded, holds fire — (.*)$')
D=re.compile(r'\[AI\] (\S+): decision — heading .*?\): (.*)$')
n=0; long=0; secs=0; OFF=[]; MODE=Counter(); WHY=Counter(); STEER=Counter(); DUTY=0; OFFEND=[]; DIST=[]; SPD=[]
for f in sorted(glob.glob(src+'/w*/battles/*.jsonl.gz'))[:int(os.environ.get('NF','100000'))]:
    ships=defaultdict(list); logs=defaultdict(list)
    for l in gzip.open(f,'rt',encoding='utf-8'):
        if '"e":"state"' in l:
            j=json.loads(l)
            if 'bearing' in j: ships[j['ship']].append(j)
        elif 'loaded, holds fire' in l:
            j=json.loads(l); m=H.search(j['text'])
            if m: logs[m.group(1)].append((j['t'],m.group(2)[0],'G: '+re.sub(r'[-+]?\d+(\.\d+)?','N',m.group(3))[:48]))
        elif 'decision — heading' in l:
            j=json.loads(l); m=D.search(j['text'])
            if m:
                w=m.group(2)
                k='volley turn' if 'onto the firing heading' in w and 'held within' not in w else re.sub(r'[-+]?\d+(\.\d+)?','N',w.split(':')[0].split(';')[0])[:30]
                logs[m.group(1)].append((j['t'],'*','S: '+k))
    for name,rows in ships.items():
        for side,key in (('P','portReload'),('S','stbdReload')):
            loaded=None; info=None
            for i in range(1,len(rows)):
                a,b=rows[i-1],rows[i]
                if a[key]>0 and b[key]<=0 and lo<=b['dist']<hi and (b['bearing']>0)==(side=='S') and b.get('aiMode') not in (None,'Idle','Struck','Retreat'):
                    loaded=b['t']; info=b
                elif loaded is not None and (b[key]>a[key]+8 or i==len(rows)-1 or b.get('aiMode') in ('Retreat','Struck')):
                    w=b['t']-loaded; n+=1
                    if w>10:
                        long+=1; secs+=w
                        OFF.append(abs(abs(info['bearing'])-90)); MODE[info.get('aiMode')]+=1; DIST.append(b['dist']-info['dist']); SPD.append(info['speed'])
                        mid=[r for r in rows if loaded<=r['t']<=b['t']]
                        DUTY+=sum(1 for r in mid if r.get('duty','Normal')!='Normal')/max(len(mid),1)
                        OFFEND.append(q([abs(abs(r['bearing'])-90) for r in mid],.5))
                        g=Counter(x[2] for x in logs[name] if loaded<=x[0]<=b['t'] and x[1]==side and x[2].startswith('G'))
                        s=Counter(x[2] for x in logs[name] if loaded-3<=x[0]<=b['t'] and x[2].startswith('S'))
                        for k,_ in g.most_common(1): WHY[k]+=w
                        if not g: WHY['G: (nothing said)']+=w
                        for k,c in s.items(): STEER[k]+=w*c/max(sum(s.values()),1)
                    loaded=None
print(f"{sys.argv[1]}, a side toward her came loaded at {lo:.0f}-{hi:.0f} m: {n} times; waited over 10 s {long} ({long/max(n,1)*100:.0f}%), {secs/60:.0f} ship-min, mean {secs/max(long,1):.0f} s")
print(f"   at that moment: she off the beam p25/p50/p75 {q(OFF,.25):.0f}/{q(OFF,.5):.0f}/{q(OFF,.75):.0f}°, within 12° {sum(1 for x in OFF if x<=12)/max(long,1)*100:.0f}% | his speed p50 {q(SPD,.5):.1f} | modes "+', '.join(f"{k} {c/long*100:.0f}%" for k,c in MODE.most_common(3)))
print(f"   during the wait: she off the beam (median of the wait) p50 {q(OFFEND,.5):.0f}° | all hands off the guns {DUTY/max(long,1)*100:.0f}% of it | the range changed by p50 {q(DIST,.5):+.0f} m")
print("   the gunner's reason (by seconds): "+' | '.join(f"{k[3:]} {v/secs*100:.0f}%" for k,v in WHY.most_common(7)))
print("   who steered (by seconds): "+' | '.join(f"{k[3:]} {v/secs*100:.0f}%" for k,v in STEER.most_common(7)))
