# The woods and the bare ground of the stand's pictures, real against the model, by one or more folders of a round (a time of day each):
# python tone.py <radius, m> <km,km> <the folder the masks are taken from (day)> <folder ...>
# What is wood is told by the day's picture; the camera stands the same at every time.
import math,sys,numpy as np
from PIL import Image
radius=float(sys.argv[1]); kms=[int(k) for k in sys.argv[2].split(',')]; day=sys.argv[3]
def load(d,km,k): return np.asarray(Image.open(f'{d}/{km:02}_{k}.png').convert('RGB')).astype(float)
for d in sys.argv[4:]:
    for km in kms:
        px=540/math.tan(math.radians(20))/(km*1000+radius); y0=540+45*px; out=[]
        def box(l,r,f,t): return slice(int(y0-t*px),int(y0-f*px)),slice(int(960+l*px),int(960+r*px))
        for name,b,green in (('ліс',box(-800,600,40,330),True),('попіл',box(-250,250,390,470),False)):
            c=[]
            for k in ('full','model'):
                m=load(day,km,k)[b]; g=(m[...,1]>m[...,2]+2)&(m[...,1]>m[...,0]+4)
                c.append(load(d,km,k)[b][g if green else ~g].mean(0))
            out.append(f'{name} {c[0].round().astype(int)} | {c[1].round().astype(int)} різниця {(c[1]-c[0]).round().astype(int)}')
        print(d.replace('\\','/').split('/')[-1],km,'км ',' ; '.join(out))
