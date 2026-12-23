// 남극 맵 모델 → models.json (Unity MapV11Builder가 읽어 프리팹으로 만든다). 실행: node build_models.js
//  - 단위 m, 피벗 = 바닥 중앙, 로컬 X = w. 모델 코드의 +z는 화면 앞쪽(three.js 방향)이고, 저장할 때 Unity 방향(z 반대, 시계 방향 면)으로 바꾼다.
//  - 색은 팔레트 번호 하나씩: 모든 모델이 머티리얼 하나(팔레트 텍스처)를 같이 쓴다.
//  - 크기·높이는 bake_antarctic.py ASSETS와 맞출 것.
'use strict';
const fs=require('fs'),path=require('path');
const palette=[];
const col=c=>{let i=palette.indexOf(c);if(i<0){i=palette.length;palette.push(c)}return i};
// 회전: 오일러 XYZ (R = Rx·Ry·Rz)
function mat(rx,ry,rz){const a=Math.cos(rx),b=Math.sin(rx),c=Math.cos(ry),d=Math.sin(ry),e=Math.cos(rz),f=Math.sin(rz);
  return[c*e,-c*f,d,a*f+b*e*d,a*e-b*f*d,-b*c,b*f-a*e*d,b*e+a*f*d,a*c]}
function kit(){
  const V=[],C=[],T=[];
  // faces: [[점, …](바깥에서 봐 반시계 방향)], 볼록 다각형
  const put=(faces,c,x,y,z,rx=0,ry=0,rz=0,sx=1,sy=1,sz=1)=>{const m=mat(rx,ry,rz),ci=col(c);
    for(const f of faces){const p=f.map(([u,v,w])=>{u*=sx;v*=sy;w*=sz;return[m[0]*u+m[1]*v+m[2]*w+x,m[3]*u+m[4]*v+m[5]*w+y,m[6]*u+m[7]*v+m[8]*w+z]});
      if(p.every(q=>q[1]<=0.001))continue;                       // 바닥에 닿은 면은 안 보인다
      const b=V.length/3;for(const q of p){V.push(+q[0].toFixed(3),+q[1].toFixed(3),+(-q[2]).toFixed(3));C.push(ci)}
      for(let i=1;i<p.length-1;i++)T.push(b,b+i+1,b+i)}};
  const boxF=(w,h,d)=>{const x=w/2,y=h/2,z=d/2;return[[[-x,-y,z],[x,-y,z],[x,y,z],[-x,y,z]],[[x,-y,-z],[-x,-y,-z],[-x,y,-z],[x,y,-z]],[[x,-y,z],[x,-y,-z],[x,y,-z],[x,y,z]],[[-x,-y,-z],[-x,-y,z],[-x,y,z],[-x,y,-z]],[[-x,y,z],[x,y,z],[x,y,-z],[-x,y,-z]],[[-x,-y,-z],[x,-y,-z],[x,-y,z],[-x,-y,z]]]};
  const cylF=(r0,r1,h,n)=>{const F=[],top=[],bot=[],p=(r,i,y)=>[r*Math.sin(i/n*2*Math.PI),y,r*Math.cos(i/n*2*Math.PI)];
    for(let i=0;i<n;i++){F.push([p(r1,i,-h/2),p(r1,i+1,-h/2),p(r0,i+1,h/2),p(r0,i,h/2)]);top.push(p(r0,i,h/2));bot.unshift(p(r1,i,-h/2))}F.push(top,bot);return F};
  const icoF=r=>{const t=(1+Math.sqrt(5))/2,q=[[-1,t,0],[1,t,0],[-1,-t,0],[1,-t,0],[0,-1,t],[0,1,t],[0,-1,-t],[0,1,-t],[t,0,-1],[t,0,1],[-t,0,-1],[-t,0,1]].map(a=>a.map(b=>b*r/Math.hypot(1,t)));
    return[[0,11,5],[0,5,1],[0,1,7],[0,7,10],[0,10,11],[1,5,9],[5,11,4],[11,10,2],[10,7,6],[7,1,8],[3,9,4],[3,4,2],[3,2,6],[3,6,8],[3,8,9],[4,9,5],[2,4,11],[6,2,10],[8,6,7],[9,8,1]].map(f=>f.map(i=>q[i]))};
  return{V,C,T,
    box:(w,h,d,c,x=0,y=0,z=0,ry=0,rx=0,rz=0)=>put(boxF(w,h,d),c,x,y+h/2,z,rx,ry,rz),
    cyl:(r0,r1,h,n,c,x=0,y=0,z=0,rx=0,ry=0,rz=0)=>put(cylF(r0,r1,h,n),c,x,y+h/2,z,rx,ry,rz),
    ico:(r,c,x,y,z,sx=1,sy=1,sz=1,ry=0)=>put(icoF(r),c,x,y,z,0,ry,0,sx,sy,sz),
    gcyl:(a,c,x,y,z,rx,ry,rz)=>put(cylF(...a),c,x,y,z,rx,ry,rz),gbox:(a,c,x,y,z,rx,ry,rz)=>put(boxF(...a),c,x,y,z,rx,ry,rz)}
}
const SN='#ffffff',OR='#e2622c',GR='#6b7680',DK='#2a3540',OL='#76845f',RD='#c8372b',YE='#e8b02e',BL='#2f6aa3',IC=['#bfe0f0','#a3d0e8','#d6ecf6'],BONE='#eee6d2',ST='#9aa7b1';
const M={
 module(k){k.box(23,1.2,15,DK);k.box(24,6.6,16,OR,0,1,0);k.box(24.4,.7,16.4,SN,0,7.6,0);for(let x=-8;x<=8;x+=4){k.box(2.6,1.7,.3,DK,x,4.2,8);k.box(2.6,1.7,.3,DK,x,4.2,-8)}k.box(.3,4.2,2.8,'#8a3a18',12.02,1,0);k.box(3,1.6,3,ST,-7,8.2,2);k.box(24.1,.5,16.1,'#f3d9c8',0,2.6,0)},
 quonset(k){for(let i=0;i<7;i++){const a=(i+.5)/7*Math.PI,r=10;k.box(36,4.6,.5,i%2?OL:'#6a7855',0,Math.sin(a)*r*.77-2.3,-Math.cos(a)*r*.98,0,Math.atan2(Math.sin(a)*.98,Math.cos(a)*.77))}
  k.box(.5,4.6,17,'#5a6748',17.6,0,0);k.box(.5,7,9,'#5a6748',17.6,0,0);k.box(.5,4.6,17,'#5a6748',-17.6,0,0);k.box(.5,7,9,'#5a6748',-17.6,0,0);k.box(.7,4.6,5,DK,17.8,0,0);k.box(30,.4,5,SN,0,7.7,0)},
 ice_cliff(k){k.box(16,7.5,12,IC[1]);k.box(13,4,10,IC[0],-1,7.5,.4,.06);k.box(8,2.5,7,IC[2],1.4,11.5,-.6,.2);k.box(5,4.5,5,IC[0],5,7.5,-3);k.box(12.6,.35,9.6,SN,-1,11.45,.4,.06);k.box(16.4,.8,12.4,SN);k.box(7.6,.3,6.6,SN,1.4,14,-.6,.2)},
 comms_tower(k){k.box(16,1.6,16,GR);const e=[[-1,-1],[1,-1],[-1,1],[1,1]];for(let y=0;y<4;y++){const s=5.4-y*1.1;for(const[a,b]of e)k.box(.8,7.3,.8,y%2?SN:RD,a*s,1.6+y*7,b*s);for(const q of[1,-1]){k.box(s*2,.5,.5,'#e9eef1',0,8.2+y*7,q*s);k.box(.5,.5,s*2,'#e9eef1',q*s,8.2+y*7,0)}}k.ico(3,SN,0,31,0);k.box(6,4,5,OR,0,1.6,0);k.box(.3,6,.3,RD,0,33,0)},
 ice_rock(k){k.ico(6.4,IC[0],0,2.4,0,1,.78,.94);k.ico(3,IC[2],2.4,4.6,1,1,.7,1,1);k.ico(2.9,SN,-.6,6.3,-.4,1.2,.35,1,.5)},
 container(k){k.box(24,7,5,BL);for(let x=-11;x<=11;x+=2)k.box(.35,6.5,5.2,'#24557f',x,.2,0);k.box(24.1,.25,5.25,'#1a4060',0,3.4,0);k.box(24.1,.4,5.1,SN,0,7,0)},
 snowcat(k){for(const s of[1,-1])k.box(12,.8,1.8,DK,0,0,s*3);k.box(10,.75,4.6,RD,0,.4,0);k.box(3.6,.1,4,'#9fc6d8',2.6,1.12,0);k.box(3,.1,4.2,SN,-3,1.12,0)},
 snow_mound(k){k.box(12,.5,8,'#e6eff5');k.box(10,.3,6.4,'#f1f6fa',0,.5,0);k.box(7,.2,4.4,SN,0,.8,0)},
 drums(k){k.box(12,.2,8,'#6b5a3a');const c=[RD,YE,BL];let i=0;for(let x=-4.8;x<5;x+=2.4)for(let z=-2.6;z<3;z+=2.6)k.cyl(1.05,1.05,1,8,c[i++%3],x,.2,z)},
 crate(k){k.box(8,2.4,8,'#b07a3e');k.box(8.1,.4,8.1,'#7a5228',0,1,0);k.box(.8,2.45,8.15,OR);k.box(8.15,2.45,.8,OR)},
 sandbag(k){for(let i=0;i<4;i++)k.box(2.9,.5,4,'#e3ebf0',-4.5+i*3,0,0);for(let i=0;i<4;i++)k.box(2.7,.5,2.8,'#d3dfe7',-4.3+i*2.9,.5,0)},
 fuel_tank(k){k.cyl(11,11,11,20,'#e9eef1');k.cyl(11.1,11.1,1.4,20,OR,0,7,0);k.cyl(2,11,1.2,20,SN,0,11,0);k.box(1.2,11,1.2,GR,11,0,0)},
 satellite(k){k.cyl(3,4.6,3,8,GR);k.box(1,5,1,DK,0,3,0);k.gcyl([5.6,1.2,2,14],'#eef2f4',0,8,0,.9,0,0);k.box(.3,3.6,.3,RD,0,7.8,2,0,.9)},
 comms_mast(k){k.box(4,1.2,4,GR);k.box(.8,21,.8,RD);k.box(5,.3,.3,SN,0,17,0);k.box(3.4,.3,.3,SN,0,13,0);k.box(.3,.3,5,SN,0,19,0)},
 drill_rig(k){k.box(20,3,20,GR);k.box(20.2,.5,20.2,YE,0,2.4,0);for(const[a,b]of[[-1,-1],[1,-1],[-1,1],[1,1]]){k.gbox([.9,24,.9],YE,a*3.6,15,b*3.6,-b*.2,0,a*.2)}for(let y=7;y<26;y+=5){const s=6-(y-3)*.2;for(const q of[1,-1]){k.box(s*2,.4,.4,DK,0,y,q*s);k.box(.4,.4,s*2,DK,q*s,y,0)}}k.box(3,2,3,RD,0,26,0);k.box(1,24,1,DK,0,3,0);k.box(6,4,5,OR,-6,3,-6)},
 plane(k){k.cyl(4,4,50,8,'#d7dee3',-3,-21,0,0,0,Math.PI/2);k.cyl(4,1.2,8,8,RD,26,0,0,0,0,-Math.PI/2);k.box(10,9,.8,RD,-26,4,0);k.box(50,.6,.3,RD,-3,4.5,4);k.box(50,.6,.3,RD,-3,4.5,-4);k.box(26,.4,3,SN,-4,7.7,0);k.box(9,.4,9,'#c4ced5',-26,6,0)},
 whale_rib(k){for(const s of[1,-1]){k.box(3.4,7,3,BONE,0,0,s*11.5,0,s*-.12);k.box(3,6,2.4,BONE,0,6,s*9.9,0,s*-.5);k.box(3.8,1.2,7,SN,0,0,s*11.5)}},
 whale_skull(k){k.box(12,6,12,BONE,-5,0,0);k.box(14,2.6,7,BONE,5,3,0);k.box(13,1.6,2,BONE,5,0,5);k.box(13,1.6,2,BONE,5,0,-5);k.box(2.4,2,12.4,DK,-2,2.6,0);k.box(8,1,9,SN,-6,6,0)},
 lab_bench(k){k.box(12,1.1,4,'#dfe6ea');k.box(2,.5,1.4,BL,-3,1.1,0);k.box(1.2,.7,1.2,OR,2,1.1,.4)},
 bunk(k){k.box(8,.8,4,DK);k.box(7.6,.4,3.6,OL,0,.8,0);k.box(1.6,.3,2.8,SN,-2.8,1.1,0)},
 server_rack(k){k.box(10,7,4,DK);for(let x=-3.7;x<=3.8;x+=2.5){k.box(2.1,6,.2,'#3e4e5b',x,.5,2);k.box(1.2,.2,.3,'#63d0ff',x,5.4,2);k.box(2.1,6,.2,'#3e4e5b',x,.5,-2)}},
 shelf(k){k.box(18,7,3,GR);for(let y=0;y<6;y+=2.3)for(let x=-6.6;x<7;x+=4.4)k.box(3.6,1.7,4,[OR,'#b07a3e',BL][(x+y|0)&1?1:(y>3?2:0)],x,y+.3,0)},
 generator(k){k.box(16,1.5,8,DK);k.cyl(3.4,3.4,13,10,YE,-1,-1.6,0,0,0,Math.PI/2);k.box(3,5.5,7,GR,6.4,1.5,0)},
 telescope(k){k.cyl(5,6,3,12,GR);k.box(3,5,5,DK,0,3,0);k.gcyl([2.4,2.4,13,12],'#eef2f4',0,9.5,0,.8,0,0);k.gcyl([2.6,2.6,1.2,12],OR,0,13.8,4.4,.8,0,0)},
 ship_bridge(k){k.box(22,7,20,'#f0f3f5');k.box(17,5,20,'#f0f3f5',-2,7,0);k.box(17.2,1.8,20.2,DK,-2,9,0);k.box(11,5,14,'#f0f3f5',-3,12,0);k.cyl(2.2,2.6,8,8,RD,-7,12,0);k.box(.4,8,.4,DK,4,14,0)},
 ship_crane(k){k.box(5,4,5,GR);k.box(1.6,12,1.6,YE,0,4,0);k.box(17,1.2,1.2,YE,-7,14.5,0)},
};
// 실내 건물 벽: 기준 10×2 m (임포터가 길이만 늘린다)
const SKIN={module:[OR,SN],quonset:[OL,'#5a6748'],ship:['#b7301f','#1f2a33'],plant:['#8494a0',YE],warehouse:[BL,'#dfe6ea'],ruin:['#96a0a6','#c9d3d8'],dome:['#e4eaee',OR],igloo:['#d5ebf5',SN]};
const wall=(st,h)=>k=>{const[a,b]=SKIN[st];k.box(10,h-.5,2,a);k.box(10,.5,2.4,b,0,h-.5,0);if(st!=='igloo'&&st!=='ruin')k.box(10,.5,2.12,b,0,1.4,0)};
for(const st in SKIN)if(st!=='ruin')M['wall_'+st]=wall(st,7);
M['wall_ruin']=wall('ruin',7);M['wall_ruin#1']=wall('ruin',7.8);M['wall_ruin#2']=wall('ruin',8.7);
M.quonset_rib=k=>k.box(.7,3,1.1,'#5a6748',0,6.6,0,0,-.45);
M.bridge=k=>{for(const s of[1,-1])k.box(10,.5,.6,IC[0],0,0,s*11.7)};
const out=[];let tri=0;
for(const key in M){const k=kit();M[key](k);const[type,v]=key.split('#');out.push({type,variant:+(v||0),v:k.V,c:k.C,t:k.T});tri+=k.T.length/3}
fs.writeFileSync(path.join(__dirname,'out','models.json'),JSON.stringify({palette,models:out}));
console.log(`models ${out.length}, triangles ${tri}, colors ${palette.length}`);
