# The far woods' light (WoodsFromAbove.hlsl, WoodsLit) fitted to the game's own trees: leaf points of the coarse level, a wood of them, the nearest seen in each cell
import numpy as np,glob,struct,os
rng=np.random.default_rng(2); r=np.radians
ss=lambda a,b,x:(lambda t:t*t*(3-2*t))(np.clip((x-a)/(b-a),0,1))
def ball(c): a=np.arccos(np.clip(c,-1,1)); return .2122*(np.sin(a)+(np.pi-a)*c)
def sun(alt,az): return np.array([np.sin(az)*np.cos(alt),np.sin(alt),-np.cos(az)*np.cos(alt)])
def load(f):
    b=open(f,'rb').read(); o=8; L=struct.unpack_from('<i',b,4)[0]
    for l in range(L):
        v,w,q=struct.unpack_from('<3i',b,o); o+=12
        V=np.frombuffer(b,'<f4',v*9,o).reshape(v,9); o+=v*36; T=np.frombuffer(b,'<i4',w+q,o)[w:].reshape(-1,3); o+=(w+q)*4
    A=V[T]; e=np.cross(A[:,1,:3]-A[:,0,:3],A[:,2,:3]-A[:,0,:3]); ar=np.linalg.norm(e,axis=1)
    k=rng.choice(len(T),30000,p=ar/ar.sum()); u=rng.random((30000,2)); fl=u.sum(1)>1; u[fl]=1-u[fl]
    w=np.stack([1-u.sum(1),u[:,0],u[:,1]],1)[:,:,None]; P=(A[k]*w).sum(1); n=P[:,3:6]; n=n/np.linalg.norm(n,axis=1)[:,None]
    return P[:,:3],n,P[:,1]/V[:,1].max(),P[:,8]
trees=[load(f) for f in sorted(glob.glob(os.path.join(os.path.dirname(__file__),'../../SailingGame/Assets/_Project/**/Resources/Trees/*.bytes'),recursive=True))]
def wood(step=8.3,N=11):
    P=[];n=[];h=[];s=[]
    for i in range(N):
        for j in range(N):
            p,q,hh,sh=trees[rng.integers(len(trees))]; a=rng.uniform(0,2*np.pi); c,d=np.cos(a),np.sin(a); R=np.array([[c,0,d],[0,1,0],[-d,0,c]])
            P.append(p@R.T*rng.uniform(.8,1.15)+np.array([(i-N/2)*step+rng.uniform(-3,3),0,(j-N/2)*step+rng.uniform(-3,3)])); n.append(q@R.T); h.append(hh); s.append(sh)
    return np.concatenate(P),np.concatenate(n),np.concatenate(h),np.concatenate(s)
def seen(W,el,sl,cell=.35):
    P,n,h,s=W; P=P.copy(); P[:,1]+=np.tan(sl)*P[:,2]   # the ground rises away from the viewer
    V=np.array([0,np.sin(el),-np.cos(el)]); up=np.array([0,np.cos(el),np.sin(el)])
    x=np.floor(P[:,0]/cell).astype(int); y=np.floor(P@up/cell).astype(int); d=P@V
    key=(x-x.min()).astype(np.int64)*100000+(y-y.min()); o=np.lexsort((-d,key)); _,f=np.unique(key[o],return_index=True); k=o[f]
    m=(abs(P[k,0])<25)&(abs(P[k,2])<25); k=k[m]; return n[k],h[k],s[k]
if __name__=='__main__':
    print(len(trees),'trees; leaf n.y mean',[round(float(t[1][:,1].mean()),2) for t in trees])
    W=wood(); rows=[];U=[]
    for el in (4,9,18):
        for sl in (0,12,25,38):
            n,h,s=seen(W,r(el),r(sl)); tp=.6+.6*ss(.3,1,h); V=np.array([0,np.sin(r(el)),-np.cos(r(el))]); vn=np.sin(r(el+sl)); w=s**.7*s
            w=w/w.mean(); U.append((vn,(n[:,1]*tp*w).mean(),(n@V*tp*w).mean(),(tp*w).mean()))
            for alt in (6,20,36,60,85):
                for az in (0,45,90,135,180):
                    L=sun(r(alt),r(az)); rows.append((V@L,L[1],vn,(np.maximum(n@L,0)*tp*w).mean()))
    D=np.array(rows);U=np.array(U)
    for i,nm in ((1,'up'),(2,'to eye'),(3,'tops')): print(nm,np.polyfit(U[:,0],U[:,i],1).round(3),U[:,i].round(2))
    now=.891*ball(D[:,0])+(.625-.628*D[:,2])*D[:,1]*np.clip(1+.9*np.minimum(D[:,0],0),0,1)
    k=(now@D[:,3])/(now@now); print('now: scale',k.round(3),'rms',np.sqrt(((now*k-D[:,3])**2).mean()).round(3))
    best=None
    for q in np.arange(-.5,1.5,.05):
        g=D[:,1]*np.clip(1+q*np.minimum(D[:,0],0),0,2); A=np.stack([ball(D[:,0]),g,-g*D[:,2],np.ones(len(D))],1); s=np.linalg.lstsq(A,D[:,3],rcond=None)[0]; z=((A@s-D[:,3])**2).sum()
        if best is None or z<best[0]: best=(z,np.append(s,q),A@s-D[:,3])
    print('fit',best[1].round(3),'rms',np.sqrt((best[2]**2).mean()).round(3),'max',abs(best[2]).max().round(3))
    for alt,az in ((85,0),(36,45),(36,135),(36,180),(6,45)):
        L=sun(r(alt),r(az)); n,h,s=seen(W,r(9),r(25)); tp=.6+.6*ss(.3,1,h); w=s**1.7; a=(np.maximum(n@L,0)*tp*w).sum()/w.sum(); V=np.array([0,np.sin(r(9)),-np.cos(r(9))]); c=V@L; b=.891*ball(c)+(.625-.628*np.sin(r(34)))*L[1]*max(0,1+.9*min(c,0)); print(alt,az,'trees',a.round(3),'picture',round(float(b),3),'ratio',round(float(a/b),2))
