"""During A's turns onto a firing heading with that side loaded: is the wanted heading ahead of the bow, is she ahead of the beam, how much of the turn rate is used."""
import sys,glob,gzip,json,os,re
def q(v,p): v=sorted(v); return v[min(len(v)-1,int(len(v)*p))] if v else 0
def da(a,b): return (b-a+180)%360-180
R=re.compile(r'\[AI\] (\S+): decision — heading (\d+)° \(now (\d+)°.*?\): (.*)$')
src=sys.argv[1]
W=[];E=[];U=[];L=[];T=[];C=[];n=arc=0
for f in sorted(glob.glob(src+'/w*/battles/*.jsonl.gz') or glob.glob(src+'/*.jsonl.gz'))[:int(os.environ.get('NF','100000'))]:
    rows=[];first=None;hp=False
    for l in gzip.open(f,'rt',encoding='utf-8'):
        if '"e":"state"' in l:
            j=json.loads(l); rows.append(j); hp|=bool(j.get('player'))
            if first is None: first=j['ship']
        elif 'decision — heading' in l: rows.append(json.loads(l))
    kind=None;prev=None
    for j in rows:
        if j['e']=='log':
            m=R.search(j['text'])
            if m and ((hp and not m.group(1).startswith('Player')) or m.group(1)==first or hp):
                w=m.group(4); kind='V' if 'onto the firing heading' in w and 'held within' not in w else 'o'
            continue
        if (hp and j.get('player')) or (not hp and j['ship']!=first): continue
        b=j['bearing']; true=(j['heading']+b)%360
        rate=da(prev[0],true)/max(j['t']-prev[1],0.2) if prev else 0
        prev=(true,j['t'])
        if kind!='V' or j.get('aiMode') in (None,'Idle','Struck') or j['dist']>=450 or 'want' not in j: continue
        st=b>0
        if (j['stbdReload'] if st else j['portReload'])>0: continue
        if abs(rate)<0.3: sg=1 if da(j['heading'],j['want'])>=0 else -1
        else: sg=1 if rate>0 else -1
        beam=90 if st else -90
        n+=1; e=sg*da(beam,b); arc+=abs(e)<=7
        W.append(sg*da(j['heading'],j['want'])); E.append(e); U.append(sg*j.get('yawRate',0)/max(j['turnRate'],0.3)); L.append(abs(rate)); T.append(j['turnRate']); C.append(abs(rate)/max(j['turnRate'],0.3))
print(f"{src}: {n/60:.0f} min of turns onto a firing heading with the side loaded; her within 7° of the beam {arc/max(n,1)*100:.0f}%")
for name,v in (('wanted heading ahead of the bow, ° (+ = the way the line to her turns)',W),('she ahead of the beam, °',E),('share of his turn rate in use (+ = with the line)',U),('the line to her turns, °/s',L),('his turn rate available, °/s',T),('line rate / his rate',C)):
    print(f"   {name:68} p10 {q(v,.1):+6.1f}  p25 {q(v,.25):+6.1f}  p50 {q(v,.5):+6.1f}  p75 {q(v,.75):+6.1f}  p90 {q(v,.9):+6.1f}")
