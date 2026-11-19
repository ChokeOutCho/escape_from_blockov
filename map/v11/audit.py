import json, math, numpy as np
from PIL import Image, ImageDraw
from scipy import ndimage
from skimage.graph import MCP_Geometric
H,W=480,960
a=np.array(Image.open('out/obstacles.bmp')).astype(int)
def isc(c): return (a==c).all(2)
EMPTY=isc((255,255,255)); BRIDGE=isc((200,160,100)); WALL=isc((0,0,0)); HILL=isc((120,80,40))
LOW=isc((128,128,128)); WATER=isc((40,150,220)); DESTR=(a[...,0]>=150)&(a[...,1]==0)&(a[...,2]==0)
free=EMPTY|BRIDGE
objs=json.load(open('out/objects.json',encoding='utf-8'))['objects']
pts=json.load(open('out/points.json',encoding='utf-8')); P={p['id']:p for p in pts}
ground=np.array(Image.open('out/ground.png'))
R={}
# 1. 이동: 4m 폭 몸 기준 최단 거리
f4=ndimage.binary_opening(free,np.ones((4,4)))
lab,n=ndimage.label(f4); big=1+int(np.argmax(ndimage.sum(f4,lab,range(1,n+1)))); f4=lab==big
cost=np.where(f4,1.0,np.inf)
def rc(p): return (H-int(p['z'])-1,int(p['x']))
def near_free(p):
    j,i=rc(p); best=None
    for r in range(0,30):
        ys,xs=np.nonzero(f4[max(j-r,0):j+r+1,max(i-r,0):i+r+1])
        if len(ys): return (max(j-r,0)+ys[0],max(i-r,0)+xs[0])
def dist_from(pid):
    m=MCP_Geometric(cost); d,_=m.find_costs([near_free(P[pid])]); return d
adj=[('A','N1'),('A','M1'),('A','S1'),('N1','N2'),('M1','M2'),('N2','M2'),('M1','S2'),('S1','S2'),('S2','S3'),('N1','M1')]
D={}
for s in ['A','N1','M1','S1','S2','N2','M2','S3']:
    D[s]=dist_from(s)
print('== 인접 거점 간 걸어서 거리(m) / 직선거리 / 우회 비율')
for u,v in adj:
    j,i=near_free(P[v]); g=D[u][j,i]; e=math.hypot(P[u]['x']-P[v]['x'],P[u]['z']-P[v]['z'])
    print(f'  {u}-{v}: {g:6.0f}  직선 {e:5.0f}  x{g/e:.2f}')
print('== A 본진 → 상대 본진 인접 거점(승리 조건)까지')
for t in ['N3','M3','S5']:
    j,i=near_free(P[t]); print(f'  A→{t}: {D["A"][j,i]:.0f}m')
for t in ['N2','M2','S3']:
    j,i=near_free(P[t]); print(f'  A→{t}(중립): {D["A"][j,i]:.0f}m')
# 2. 통로 폭: 최단 경로상의 가장 좁은 곳
dt=ndimage.distance_transform_edt(free)
def path_min_width(u,v):
    m=MCP_Geometric(cost); m.find_costs([near_free(P[u])]); tr=m.traceback(near_free(P[v]))
    w=[dt[j,i]*2 for j,i in tr]; k=int(np.argmin(w)); return min(w), tr[k]
print('== 인접 경로의 가장 좁은 폭')
choke=[]
for u,v in adj:
    w,(j,i)=path_min_width(u,v); choke.append((u,v,w,i,H-j)); print(f'  {u}-{v}: {w:.1f}m at ({i},{H-j})')
# 3. 거점 원(20m) 안 엄폐: 막는 칸 비율, 반지름 20~40m 엄폐
X,Z=np.meshgrid(np.arange(W)+.5,H-(np.arange(H)+.5))
print('== 거점 주변 엄폐 (0~20m 점령 원 / 20~40m 접근로): 벽·낮은 엄폐 칸 비율')
for p in pts:
    r=np.hypot(X-p['x'],Z-p['z'])
    for lo,hi in ((0,20),(20,40)):
        m=(r>=lo)&(r<hi)&~WATER
        pass
    m1=(r<20); m2=(r>=20)&(r<40)
    blk=lambda m:(((WALL|HILL|LOW|DESTR)&m).sum()/max(m.sum(),1))
    print(f"  {p['id']:3s}: {100*blk(m1):4.1f}% / {100*blk(m2):4.1f}%   물 {100*(WATER&m2).sum()/m2.sum():.0f}%")
# 4. 4x4 규칙
thin=0; thinpos=[]
for nm,m in (('wall',WALL),('hill',HILL),('low',LOW),('destr',DESTR)):
    t=m&~ndimage.binary_opening(m,np.ones((4,4))); thin+=t.sum()
    ys,xs=np.nonzero(t); thinpos+=list(zip(xs,ys)); print(f'== 4x4 위반 {nm}: {t.sum()}칸')
# 5. 보이지 않는 벽: 막힌 칸인데 덮는 오브젝트·지형이 없음
cover=np.zeros((H,W),bool)
for o in objs:
    if o['solid'] in ('none',) and o['type'] not in ('bridge',): continue
    r=math.radians(o.get('rot',0)); hw_,hd_=o['w']/2,o['d']/2
    if o['type'].startswith(('tree','rock','bush')): m=np.hypot(X-o['x'],Z-o['z'])<=max(hw_,hd_)+0.8
    else:
        lx=(X-o['x'])*math.cos(r)-(Z-o['z'])*math.sin(r); lz=(X-o['x'])*math.sin(r)+(Z-o['z'])*math.cos(r)
        m=(np.abs(lx)<=hw_+0.8)&(np.abs(lz)<=hd_+0.8)
    cover|=m
G_GRASS=2; G_PL=8
grove_area=np.isin(ground,[G_GRASS,G_PL])&WALL  # 군락·막은 곳(나무로 표현)
inv=WALL&~cover&~grove_area
inv_l=ndimage.label(inv)
print(f'== 덮는 오브젝트 없는 벽 칸: {inv.sum()} (덩어리 {inv_l[1]})')
# 군락 안인데 나무가 성긴 곳(보이지 않는 벽처럼 보임): 군락 칸 중 오브젝트 반경 밖
sparse=grove_area&~cover
print(f'== 군락 판정인데 나무·덤불이 안 덮는 칸: {sparse.sum()} ({100*sparse.sum()/grove_area.sum():.1f}%)')
# 6. 오브젝트 겹침: 판정 있는 인공물이 길(포장) 위 / 나무가 건물과 겹침
bad_over=[]
solid_art=[o for o in objs if o['solid'] in ('wall','low','destructible') and not o['type'].startswith(('tree','rock','bush'))]
nat=[o for o in objs if o['type'].startswith(('tree','bush'))]
import itertools
for o in solid_art:
    for t in nat:
        if abs(o['x']-t['x'])<(o['w']+t['w'])/2-0.5 and abs(o['z']-t['z'])<(o['d']+t['d'])/2-0.5:
            bad_over.append((o['type'],o['x'],o['z'],t['type'])); break
print(f'== 나무와 겹치는 판정 오브젝트: {len(bad_over)}', bad_over[:6])
# 7. 시야: 40m 이상 트인 직선 (도로 등) - 막힘 없는 가장 긴 가로/세로 선
opaque=WALL|HILL
def longest(axis_mask):
    best=0
    for row in axis_mask:
        run=0
        for v in row:
            run=run+1 if v else 0; best=max(best,run)
    return best
print('== 벽에 안 막히는 가장 긴 시선: 가로', longest(~opaque & np.isin(ground,[0],invert=True)), 'm, 세로', longest((~opaque & np.isin(ground,[0],invert=True)).T),'m')
# 8. 섹터별 걸을 수 있는 땅 비율
sect=f4.reshape(12,40,24,40).mean((1,3))
print('== 섹터(40m) 이동 가능 비율 하위 5 (바다 제외 땅 섹터):')
landm=(~isc((40,150,220))|BRIDGE)
ls=(ground!=0).reshape(12,40,24,40).mean((1,3))
cand=[(sect[r,c],c,11-r) for r in range(12) for c in range(12) if ls[r,c]>0.6]
for v,c,r in sorted(cand)[:5]: print(f'  섹터({c},{r}) {100*v:.0f}%')
json.dump(dict(choke=choke),open('out/audit.json','w'))
# 그림: 문제 표시
pv=Image.open('out/preview.png').crop((0,0,1920,960)).convert('RGB'); d=ImageDraw.Draw(pv)
for x,y in thinpos: d.rectangle([x*2,y*2,x*2+1,y*2+1],fill=(255,0,255))
ys,xs=np.nonzero(inv)
for x,y in zip(xs,ys): d.point((x*2,y*2),fill=(255,0,0))
for u,v,w,x,z in choke:
    c=(255,0,0) if w<6 else (255,160,0)
    d.ellipse([x*2-14,(H-z)*2-14,x*2+14,(H-z)*2+14],outline=c,width=3); d.text((x*2+16,(H-z)*2-8),f'{u}-{v} {w:.0f}m',fill=c,stroke_width=2,stroke_fill=(0,0,0))
pv.save('out/audit.png')

print('\n== (보정) 경로 양 끝 25m를 뺀 가장 좁은 폭')
choke=[]
for u,v in adj:
    m=MCP_Geometric(cost); m.find_costs([near_free(P[u])]); tr=m.traceback(near_free(P[v]))
    tr=tr[25:-25] if len(tr)>60 else tr
    w=[dt[j,i]*2 for j,i in tr]; k=int(np.argmin(w)); j,i=tr[k]
    choke.append((u,v,min(w),i,H-j)); print(f'  {u}-{v}: {min(w):.1f}m at ({i},{H-j})')
print('== 덮는 오브젝트 없는 벽 덩어리 위치')
labi,ni=inv_l
for k in range(1,ni+1):
    ys,xs=np.nonzero(labi==k); print(f'  {len(xs)}칸 중심({int(xs.mean())},{H-int(ys.mean())}) 범위 x{xs.min()}-{xs.max()} z{H-ys.max()}-{H-ys.min()}')

print('\n== (보정2) 통로 폭 = 경로 주변 8m 안 최대 중심선 폭, 그 최솟값')
dtmax=ndimage.maximum_filter(dt,size=13)
choke=[]
for u,v in adj:
    m=MCP_Geometric(cost); m.find_costs([near_free(P[u])]); tr=m.traceback(near_free(P[v]))
    tr=tr[25:-25] if len(tr)>60 else tr
    w=[dtmax[j,i]*2 for j,i in tr]; k=int(np.argmin(w)); j,i=tr[k]
    choke.append((u,v,min(w),i,H-j)); print(f'  {u}-{v}: {min(w):.1f}m at ({i},{H-j})')
pv=Image.open('out/preview.png').crop((0,0,1920,960)).convert('RGB'); d=ImageDraw.Draw(pv)
for x,y in thinpos: d.rectangle([x*2,y*2,x*2+1,y*2+1],fill=(255,0,255))
ys,xs=np.nonzero(inv)
for x,y in zip(xs,ys): d.point((x*2,y*2),fill=(255,0,0))
for u,v,w,x,z in choke:
    c=(255,0,0) if w<6 else (255,160,0)
    d.ellipse([x*2-14,(H-z)*2-14,x*2+14,(H-z)*2+14],outline=c,width=3); d.text((x*2+16,(H-z)*2-8),f'{u}-{v} {w:.0f}m',fill=c,stroke_width=2,stroke_fill=(0,0,0))
# 우회 큰 경로 그리기
for u,v,col in (('N2','M2',(255,255,0)),('M1','S2',(0,255,255)),('A','S1',(255,128,255))):
    m=MCP_Geometric(cost); m.find_costs([near_free(P[u])]); tr=m.traceback(near_free(P[v]))
    d.line([(i*2,j*2) for j,i in tr[::3]],fill=col,width=3)
pv.save('out/audit.png')
