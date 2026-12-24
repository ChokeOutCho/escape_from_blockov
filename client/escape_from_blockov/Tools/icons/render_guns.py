# -*- coding: utf-8 -*-
"""무기 모델 18종(Tools/weapons/build_weapons.py)을 만화풍(3단 명암 + 안쪽 선)으로 그린다 → {무기 키: RGBA 그림}

옆모습(총구 오른쪽 위)에서 살짝 위·뒤로 돌려 본다. 긴 총은 작은 아이콘에서도 읽히게 길이만 줄인다(SQUASH).
"""
import math, os, sys
import cv2
import numpy as np

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'weapons'))
SQUASH = {'Sniper': .58, 'Rifle': .72, 'MG': .78, 'Shotgun': .78, 'Launcher': .95, 'Pistol': .95}
YAW, PITCH, ROLL = 24, 20, 27      # 도: 총구를 화면 안쪽으로 / 위에서 내려다봄 / 화면에서 기울기
INK = (32, 26, 24)                 # BGR


def triangles(bw, key):
    """(삼각형 n×3×3 Unity 좌표, 색 n×3 BGR, 발광 n)"""
    fat, theme = bw.FAT[key.split('_')[0]], bw.THEME[key.split('_')[1]]
    k = bw.Kit(fat, theme)
    k.extra = {}
    bw.W[key]['fn'](k)
    kits = [k]
    for fn in k.extra.values():
        kk = bw.Kit(fat, theme)
        fn(kk)
        kits.append(kk)
    tri, col, glow = [], [], []
    for kk in kits:
        me = kk.mesh('t')
        me.calc_loop_triangles()
        uv = me.uv_layers[0].data
        for t in me.loop_triangles:
            tri.append([(-me.vertices[i].co.x, me.vertices[i].co.z, -me.vertices[i].co.y) for i in t.vertices])
            u = uv[t.loops[0]].uv
            name = bw.NAMES[int(u.x * bw.GRID) + int((1 - u.y) * bw.GRID) * bw.GRID]
            h, g = bw.PALETTE[name]
            col.append([int(h[j:j + 2], 16) for j in (5, 3, 1)])
            glow.append(g)
    return np.array(tri, float), np.array(col, float), np.array(glow, float)


def render(tri, col, glow, squash, size=1024, pad=70):
    t = tri.copy()
    t[..., 2] *= squash
    # 보는 쪽 = 총의 오른쪽(+x). 화면 x = z, 화면 y = y, 깊이(클수록 가까움) = x
    p = np.stack([t[..., 2], t[..., 1], t[..., 0]], -1)
    a, b, c = (math.radians(v) for v in (YAW, PITCH, ROLL))
    ry = np.array([[math.cos(a), 0, math.sin(a)], [0, 1, 0], [-math.sin(a), 0, math.cos(a)]])
    rx = np.array([[1, 0, 0], [0, math.cos(b), -math.sin(b)], [0, math.sin(b), math.cos(b)]])
    rx[1, 2], rx[2, 1] = -math.sin(b), math.sin(b)
    rz = np.array([[math.cos(c), -math.sin(c), 0], [math.sin(c), math.cos(c), 0], [0, 0, 1]])
    view = rx @ ry
    q = p @ view.T
    n = np.cross(q[:, 1] - q[:, 0], q[:, 2] - q[:, 0])
    n /= np.linalg.norm(n, axis=1, keepdims=True) + 1e-12
    n[n[:, 2] < 0] *= -1                         # 보이는 면은 언제나 이쪽을 본다 (깊이 버퍼가 뒷면을 가린다)
    s = q @ rz.T
    lo, hi = s.reshape(-1, 3).min(0), s.reshape(-1, 3).max(0)
    sc = (size - 2 * pad) / max(hi[0] - lo[0], hi[1] - lo[1])
    mid = (lo + hi) / 2
    X = (s[..., 0] - mid[0]) * sc + size / 2
    Y = size / 2 - (s[..., 1] - mid[1]) * sc
    Z = s[..., 2] * sc
    light = np.array([-.25, .80, .55])
    light /= np.linalg.norm(light)
    d = n @ light
    shade = np.where(d > .80, 1.20, np.where(d > .42, 1.0, .70))
    shade = np.where(glow > .5, 1.1, shade)
    rgb = np.clip((col * .97 + 22) * shade[:, None], 0, 255)
    zb = np.full((size, size), -1e9)
    img = np.zeros((size, size, 3), np.float32)
    nid = np.zeros((size, size, 3), np.float32)
    for i in range(len(t)):
        x, y, z = X[i], Y[i], Z[i]
        x0, x1 = max(int(x.min()), 0), min(int(x.max()) + 2, size)
        y0, y1 = max(int(y.min()), 0), min(int(y.max()) + 2, size)
        den = (y[1] - y[2]) * (x[0] - x[2]) + (x[2] - x[1]) * (y[0] - y[2])
        if abs(den) < 1e-9:
            continue
        gx, gy = np.meshgrid(np.arange(x0, x1) + .5, np.arange(y0, y1) + .5)
        w0 = ((y[1] - y[2]) * (gx - x[2]) + (x[2] - x[1]) * (gy - y[2])) / den
        w1 = ((y[2] - y[0]) * (gx - x[2]) + (x[0] - x[2]) * (gy - y[2])) / den
        w2 = 1 - w0 - w1
        zz = w0 * z[0] + w1 * z[1] + w2 * z[2]
        sub = zb[y0:y1, x0:x1]
        m = (w0 >= -1e-6) & (w1 >= -1e-6) & (w2 >= -1e-6) & (zz > sub)
        sub[m] = zz[m]
        img[y0:y1, x0:x1][m] = rgb[i]
        nid[y0:y1, x0:x1][m] = n[i]
    a = zb > -1e8
    # 안쪽 선: 깊이가 뚝 떨어지는 곳
    zf = np.where(a, zb, zb[a].min() - 40).astype(np.float32)
    step = cv2.dilate(zf, np.ones((3, 3))) - zf
    edge = ((step > 13) & a).astype(np.uint8)
    edge = cv2.dilate(edge, cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (7, 7))) & a.astype(np.uint8)
    img[edge > 0] = INK
    return np.dstack([img, a * 255.]).astype(np.uint8)


def all_guns():
    import bpy
    import build_weapons as bw
    bpy.ops.wm.read_factory_settings(use_empty=True)
    return {k: render(*triangles(bw, k), SQUASH[k.split('_')[0]]) for k in bw.W}


if __name__ == '__main__':
    out = sys.argv[1]
    os.makedirs(out, exist_ok=True)
    for k, im in all_guns().items():
        cv2.imwrite(os.path.join(out, k + '.png'), im)
