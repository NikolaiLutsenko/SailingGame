# A part of the stand's pictures pixel by pixel: python close.py <radius, m> <left> <right> <foot> <top, m of the island> <out.png> [km ...]
import math,os,sys
from PIL import Image,ImageDraw,ImageFont
root=os.path.dirname(os.path.abspath(__file__))+'/../../SailingGame/Builds/GameMono/Screenshots/stand/'
radius,x0,x1,h0,h1=map(float,sys.argv[1:6]); kms=[int(a) for a in sys.argv[7:]] or [5,10,15]
F=ImageFont.truetype('C:/Windows/Fonts/arial.ttf',24); W=900; H=int(W*(h1-h0)/(x1-x0))
o=Image.new('RGB',(W*2+6,(H+6)*len(kms)),'white'); d=ImageDraw.Draw(o)
for r,km in enumerate(kms):
    px=540/math.tan(math.radians(20))/(km*1000+radius); y0=540+45*px
    for c,k in enumerate(('full','model')):
        o.paste(Image.open(root+f'{km:02}_{k}.png').convert('RGB').transform((W,H),Image.EXTENT,(960+x0*px,y0-h1*px,960+x1*px,y0-h0*px),Image.NEAREST),(c*(W+6),r*(H+6)))
    d.text((8,r*(H+6)+6),f'{km} км: справжній | модель',fill='white',stroke_width=2,stroke_fill='black',font=F)
o.save(sys.argv[6])
