# 효과음 합성 (game-spec 12.4). 22050Hz mono 16bit WAV
import numpy as np, wave, sys, os
SR=22050
rng=np.random.default_rng(20261001)
def t(d): return np.arange(int(SR*d))/SR
def env(n, a=0.002, d=0.1):  # 빠른 어택 + 지수 감쇠
    x=np.arange(n)/SR; e=np.exp(-x/d); att=np.clip(x/a,0,1); return e*att
def lp(x, k):  # 단순 1차 저역 통과
    y=np.empty_like(x); acc=0.0; a=k
    for i,v in enumerate(x): acc+=a*(v-acc); y[i]=acc
    return y
def noise(n): return rng.uniform(-1,1,n)
def save(name, x, gain=0.9):
    x=x/ (np.max(np.abs(x))+1e-9)*gain
    pcm=(np.clip(x,-1,1)*32767).astype('<i2')
    with wave.open(name+'.wav','wb') as w:
        w.setnchannels(1); w.setsampwidth(2); w.setframerate(SR); w.writeframes(pcm.tobytes())
    print(name, len(x)/SR)
out=sys.argv[1] if len(sys.argv)>1 else '.'
os.chdir(out)
# 권총: 짧은 노이즈 크랙 + 낮은 펀치
n=int(SR*0.25); x=lp(noise(n),0.5)*env(n,0.001,0.035) + 0.6*np.sin(2*np.pi*140*t(0.25)*(1-0.4*t(0.25)))*env(n,0.001,0.05)
save('sfx_pistol', x)
# 샷건: 더 길고 두꺼운 폭음
n=int(SR*0.55); x=lp(noise(n),0.25)*env(n,0.001,0.12) + 0.9*np.sin(2*np.pi*80*t(0.55)*(1-0.5*t(0.55)))*env(n,0.001,0.12) + 0.3*lp(noise(n),0.08)*env(n,0.01,0.25)
save('sfx_shotgun', x, 0.95)
# 저격총: 날카로운 크랙 + 긴 울림
n=int(SR*0.9); tt=t(0.9); x=noise(n)*env(n,0.0005,0.015)*1.2 + lp(noise(n),0.15)*env(n,0.002,0.25)*0.7 + 0.5*np.sin(2*np.pi*95*tt)*env(n,0.001,0.18)
save('sfx_sniper', x, 0.95)
# 명중: 짧고 높은 '틱'
n=int(SR*0.09); x=np.sin(2*np.pi*1900*t(0.09))*env(n,0.0005,0.02) + 0.4*np.sin(2*np.pi*2850*t(0.09))*env(n,0.0005,0.012)
save('sfx_hit', x, 0.7)
# 피격: 둔탁한 퍽
n=int(SR*0.22); tt=t(0.22); x=np.sin(2*np.pi*(180-300*tt)*tt)*env(n,0.001,0.06) + 0.5*lp(noise(n),0.2)*env(n,0.001,0.04)
save('sfx_hurt', x, 0.85)
# 처치: 두 음 상승 차임
tt=t(0.5); n=len(tt); x=np.zeros(n)
for f,st in [(880,0.0),(1320,0.12)]:
    m=tt>=st; tl=tt[m]-st
    x[m]+=(np.sin(2*np.pi*f*tl)+0.3*np.sin(2*np.pi*2*f*tl))*np.exp(-tl/0.18)*np.clip(tl/0.003,0,1)
save('sfx_kill', x, 0.7)
# 엄폐물 피격: 나무 '툭'
n=int(SR*0.15); tt=t(0.15); x=(np.sin(2*np.pi*420*tt)+0.6*np.sin(2*np.pi*690*tt))*env(n,0.0005,0.03) + 0.4*lp(noise(n),0.4)*env(n,0.0005,0.015)
save('sfx_cover_hit', x, 0.75)
# 엄폐물 파괴: 부서지는 소리 (노이즈 버스트 여러 개)
tt=t(0.7); n=len(tt); x=lp(noise(n),0.3)*env(n,0.002,0.2)
for k in range(7):
    st=rng.uniform(0,0.35); m=tt>=st; tl=tt[m]-st
    x[m]+=lp(noise(m.sum()),rng.uniform(0.2,0.7))*np.exp(-tl/rng.uniform(0.02,0.06))*0.8
x+=0.5*np.sin(2*np.pi*70*tt)*env(n,0.002,0.15)
save('sfx_cover_break', x, 0.9)
# 스폰: 상승 쉬익 + 반짝
tt=t(0.8); n=len(tt); sweep=np.sin(2*np.pi*np.cumsum(300+900*tt/0.8)/SR)
x=sweep*np.sin(np.pi*tt/0.8)*0.6 + lp(noise(n),0.6)*np.sin(np.pi*tt/0.8)*0.25
m=tt>=0.45; tl=tt[m]-0.45; x[m]+=0.5*np.sin(2*np.pi*1760*tl)*np.exp(-tl/0.12)
save('sfx_spawn', x, 0.6)
# 붕대: 천 감는 소리 (필터된 노이즈 스윕 3번, 약 1초)
tt=t(1.0); n=len(tt); x=np.zeros(n)
for k,st in enumerate([0.0,0.32,0.64]):
    m=(tt>=st)&(tt<st+0.3); tl=tt[m]-st
    x[m]+=lp(noise(m.sum()),0.35+0.1*k)*np.sin(np.pi*tl/0.3)**2
save('sfx_bandage', x, 0.6)
# 회복: 부드러운 상승 3음
tt=t(0.6); n=len(tt); x=np.zeros(n)
for f,st in [(660,0.0),(880,0.09),(1100,0.18)]:
    m=tt>=st; tl=tt[m]-st
    x[m]+=np.sin(2*np.pi*f*tl)*np.exp(-tl/0.2)*np.clip(tl/0.01,0,1)
save('sfx_heal', x, 0.55)
# ---- v10 (game-spec 20장) ----
def click(n_total, at, f=2500, d=0.012, g=1.0):
    x=np.zeros(n_total); s=int(SR*at); m=min(n_total-s, int(SR*0.06))
    tl=np.arange(m)/SR; x[s:s+m]=g*(lp(noise(m),0.6)*0.6+np.sin(2*np.pi*f*tl))*np.exp(-tl/d)
    return x
# 재장전: 탄창 빼기(딸깍) → 넣기(철컥) → 노리쇠 (약 1초)
n=int(SR*1.0); x=click(n,0.05,1800,0.015,0.8)+click(n,0.45,1200,0.02,1.0)+click(n,0.50,3000,0.01,0.5)+click(n,0.78,2200,0.018,0.9)+click(n,0.83,900,0.03,0.7)
save('sfx_reload', x, 0.7)
# 기관총 예열: 1초 동안 올라가는 모터 '위잉'
tt=t(1.0); f=120+380*tt**1.4; ph=2*np.pi*np.cumsum(f)/SR
x=(np.sin(ph)+0.4*np.sin(2*ph)+0.2*np.sin(3*ph))*np.clip(tt/0.05,0,1)*(0.5+0.5*tt) + 0.15*lp(noise(len(tt)),0.2)
save('sfx_spin_up', x, 0.55)
# 기관총 회전 유지: 0.5초 반복 (끝과 처음이 이어지게 정수 주기)
tt=t(0.5); ph=2*np.pi*500*tt
x=np.sin(ph)+0.4*np.sin(2*ph)+0.2*np.sin(3*ph)+0.12*np.sin(2*np.pi*40*tt)
save('sfx_spin_loop', x, 0.5)
# 기관총 회전 멈춤: 1초 동안 내려감
tt=t(1.0); f=500-420*tt**0.7; ph=2*np.pi*np.cumsum(f)/SR
x=(np.sin(ph)+0.4*np.sin(2*ph)+0.2*np.sin(3*ph))*(1-tt)**1.5
save('sfx_spin_down', x, 0.5)
# 기관총 발사: 아주 짧은 크랙
n=int(SR*0.12); x=lp(noise(n),0.55)*env(n,0.001,0.02)+0.5*np.sin(2*np.pi*170*t(0.12))*env(n,0.001,0.03)
save('sfx_mg', x, 0.8)
# 소총: 권총보다 날카롭고 조금 긴 꼬리
n=int(SR*0.3); x=lp(noise(n),0.7)*env(n,0.001,0.045)+0.6*np.sin(2*np.pi*190*t(0.3)*(1-0.3*t(0.3)))*env(n,0.001,0.06)+0.2*lp(noise(n),0.1)*env(n,0.005,0.12)
save('sfx_rifle', x, 0.9)
# 발소리: 낮고 짧은 툭
n=int(SR*0.09); x=lp(noise(n),0.08)*env(n,0.003,0.025)+0.5*np.sin(2*np.pi*90*t(0.09))*env(n,0.002,0.02)
save('sfx_step', x, 0.6)
# 진열대 무기 집기: 금속 철컥 2번
n=int(SR*0.35); x=click(n,0.0,2600,0.015,0.9)+click(n,0.12,1500,0.025,1.0)
save('sfx_rack', x, 0.7)
# v19 슬라이딩: 바람 + 눈 긁는 소리 1.5초 반복 (끝 0.3초를 앞과 겹쳐 이음매 없음)
n=int(SR*1.5); f=int(SR*0.3); raw=noise(n+f)
x=1.6*lp(lp(raw,0.12),0.12)+0.22*(raw-lp(raw,0.35))
k=np.linspace(0,1,f); x[:f]=x[:f]*np.sqrt(k)+x[n:]*np.sqrt(1-k); x=x[:n]
x=x*(1+0.18*np.sin(2*np.pi*2*np.arange(n)/n)+0.1*np.sin(2*np.pi*5*np.arange(n)/n))
save('sfx_slide_loop', x, 0.6)
