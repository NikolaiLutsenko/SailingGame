"""#152: the bot against the PLAYER, by day — from the game's own battle records (BattleData/records)."""
import sys,glob,gzip,json,os,re
from collections import Counter,defaultdict
D=defaultdict(lambda: dict(n=0,sec=0,botV=0,plV=0,mode=Counter(),band=Counter(),why=Counter(),steer=Counter(),vdist=[]))
R=re.compile(r'decision — heading \d+° \(now \d+°.*?\): (.*)$')
def band(d): return '0-150' if d<150 else '150-300' if d<300 else '300-450' if d<450 else '450+'
for f in sorted(glob.glob(sys.argv[1]+'/*.jsonl.gz')):
    day=os.path.basename(f)[9:15]
    sec=0; botV=plV=0; mode=Counter(); bd=Counter(); why=Counter(); st=Counter(); cur='?'; vd=[]; hasPlayer=False
    try:
        for l in gzip.open(f,'rt',encoding='utf-8'):
            if '"e":"state"' in l:
                j=json.loads(l)
                if j.get('player'): hasPlayer=True; continue
                m=j.get('aiMode')
                if m in (None,'Idle','Struck'): continue
                sec+=1; mode[m]+=1; bd[band(j.get('dist',999))]+=1; st[cur]+=1
            elif '"e":"fire"' in l:
                j=json.loads(l)
                if j.get('player'): plV+=1
                else: botV+=1; vd.append(j.get('dist',0))
            elif '"e":"log"' in l:
                if 'decision — heading' in l:
                    m=R.search(json.loads(l)['text'])
                    if m:
                        w=m.group(1); cur='VOLLEY turn' if 'firing heading' in w and 'held within' not in w else 'GROUND' if 'ground ahead' in w else w.split(':')[0][:22]
                elif 'holds fire — ' in l:
                    w=json.loads(l)['text'].split('holds fire — ')[1]
                    why[re.split(r'[:\d(]',w)[0].strip()[:30]]+=1
    except Exception: continue
    if not hasPlayer or sec<60: continue
    d=D[day]; d['n']+=1; d['sec']+=sec; d['botV']+=botV; d['plV']+=plV; d['mode'].update(mode); d['band'].update(bd); d['why'].update(why); d['steer'].update(st); d['vdist']+=vd
def top(c,n=5):
    t=sum(c.values()) or 1
    return ', '.join(f"{k} {v/t*100:.0f}%" for k,v in c.most_common(n))
for day in sorted(D):
    d=D[day]; m=d['sec']/60
    print(f"\n== 2026-{day[2:4]}-{day[4:6]}: {d['n']} battles, {m:.0f} bot-min | bot {d['botV']/m:.2f} volleys/min, player {d['plV']/m:.2f}")
    print('   bot mode :',top(d['mode'],6))
    print('   distance :',top(d['band'],4))
    print('   who steers:',top(d['steer'],6))
    print('   holds fire:',top(d['why'],6))
