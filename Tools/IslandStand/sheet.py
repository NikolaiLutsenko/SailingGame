# The stand's pictures (World/IslandStandCapture) in one sheet: a row a distance; the land whole, its model, what the game shows.
# python sheet.py <passport's radius, m> <width to show, m> [out.png] [km ...]
import sys,math,os,glob
from PIL import Image,ImageDraw,ImageFont
root=os.path.dirname(os.path.abspath(__file__))+'/../../SailingGame/Builds/GameMono/Screenshots/stand/'
radius,span=float(sys.argv[1]),float(sys.argv[2]); out=sys.argv[3] if len(sys.argv)>3 else root+'sheet.png'
kms=[int(a) for a in sys.argv[4:]] or sorted(int(os.path.basename(f)[:2]) for f in glob.glob(root+'*_full.png'))
W,H,TOP=800,250,40; kinds=[('full','Повна якість'),('model','Наша модель'),('game','Гра зараз')]
font=ImageFont.truetype('C:/Windows/Fonts/arial.ttf',24)
sheet=Image.new('RGB',(W*3+8,TOP+(H+4)*len(kms)),'white'); d=ImageDraw.Draw(sheet)
for c,(_,name) in enumerate(kinds): d.text((c*(W+4)+8,6),name,fill='black',font=font)
for r,km in enumerate(kms):
    way=km*1000+radius; px=540/math.tan(math.radians(20))/way   # pixels a metre
    wide=min(1920,span*px); tall=wide*H/W; foot=540+45*px
    for c,(k,_) in enumerate(kinds):
        f=root+f'{km:02}_{k}.png'
        if not os.path.exists(f): continue
        box=(960-wide/2,foot-tall*.8,960+wide/2,foot+tall*.2)
        im=Image.open(f).convert('RGB').transform((W,H),Image.EXTENT,box,Image.BICUBIC)
        sheet.paste(im,(c*(W+4),TOP+r*(H+4)))
    d.text((8,TOP+r*(H+4)+6),f'{km} км, на екрані {wide:.0f} px',fill='white',stroke_width=2,stroke_fill='black',font=font)
sheet.save(out); print(sheet.size)
