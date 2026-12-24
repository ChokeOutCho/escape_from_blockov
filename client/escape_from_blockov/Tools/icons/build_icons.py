# -*- coding: utf-8 -*-
"""바닥 아이템 아이콘 → Assets/Resources/Icons/item_icons.png(아틀라스) + item_icons_map.txt(아이템 id → 칸)

실행:  pip install bpy opencv-python numpy resvg-py  →  python build_icons.py [출력 폴더] [낱장 폴더]
      아이템 목록은 server/GameServer/items.txt에서 읽는다. PNG는 직접 고치지 말고 여기·draw_items.py·render_guns.py를 고쳐 다시 만든다.
      .meta와 M_ItemIcon.mat은 건드리지 않는다.
"""
import base64
import os
import sys

import cv2
import numpy as np
import resvg_py

import draw_items
import render_guns

HERE = os.path.dirname(os.path.abspath(__file__))
SIZE, CELL, COLS = 2048, 204, 10           # 아틀라스 10×10칸
ART = 1024                                 # 그릴 때 크기
MARGIN = 10                                # 칸 안쪽 여백 (밉맵이 옆 칸과 섞이지 않게)
INK = (32, 26, 24)
# 등급 테두리 색 (BGR): 0 없음·1 하 = 흰색, 2 중 = 하늘, 3 상 = 금색
GRADE = {0: (255, 255, 255), 1: (255, 255, 255), 2: (255, 178, 64), 3: (40, 190, 255)}
CLASS = {1: 'Pistol', 2: 'Shotgun', 3: 'Sniper', 4: 'MG', 5: 'Rifle', 6: 'Launcher'}


def read_items(path):
    out = []
    for raw in open(path, 'rb').read().split(b'\n'):
        t = raw.split(b'#')[0].split()
        if len(t) >= 7:
            i, cat, _, lv, v1 = int(t[0]), *(int(v) for v in t[2:6])
            out.append((i, cat, lv, v1))
    return out


def svg_rgba(body):
    svg = f'<svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" viewBox="0 0 256 256" width="{ART}" height="{ART}">{body}</svg>'
    return cv2.imdecode(np.frombuffer(bytes(resvg_py.svg_to_bytes(svg_string=svg)), np.uint8), cv2.IMREAD_UNCHANGED)


def disk(r):
    return cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (2 * r + 1, 2 * r + 1))


def over(dst, color, mask):
    """dst(프리멀티플라이 float) 위에 단색을 mask만큼"""
    a = mask[..., None].astype(np.float32) / 255
    dst[..., :3] = dst[..., :3] * (1 - a) + np.array(color, np.float32) * a
    dst[..., 3:] = dst[..., 3:] * (1 - a) + 255 * a


TAG_R, TAG_AT = 172, 792                 # 분류 아이콘 반지름·가운데 (1024 기준)


def finish(art, level, fill=.90, tag=None):
    """그림 → 먹선 + 등급색 테두리 + 등급 칸 → CELL 크기 RGBA"""
    ys, xs = np.nonzero(art[..., 3] > 8)
    y0, y1, x0, x1 = ys.min(), ys.max() + 1, xs.min(), xs.max() + 1
    crop = art[y0:y1, x0:x1].astype(np.float32)
    crop[..., :3] *= crop[..., 3:] / 255
    N = 1024
    inner = N * (1 - 2 * MARGIN / CELL) * fill
    k = inner / max(crop.shape[:2])
    crop = cv2.resize(crop, None, fx=k, fy=k, interpolation=cv2.INTER_AREA if k < 1 else cv2.INTER_CUBIC)
    crop = np.clip(crop, 0, 255)
    c = np.zeros((N, N, 4), np.float32)
    oy, ox = (N - crop.shape[0]) // 2, (N - crop.shape[1]) // 2
    c[oy:oy + crop.shape[0], ox:ox + crop.shape[1]] = crop
    a = c[..., 3].astype(np.uint8)
    ink = cv2.dilate(a, disk(17))
    pips = np.zeros((N, N), np.uint8)
    pin = np.zeros((N, N), np.uint8)
    if level:                                  # 아래쪽 등급 칸 1~3개
        w, h, g = 118, 78, 22
        tot = level * w + (level - 1) * g
        for i in range(level):
            x = (N - tot) // 2 + i * (w + g) - (125 if tag is not None else 0)      # 분류 아이콘과 겹치지 않게 왼쪽으로
            p = np.array([[x + 24, 868], [x + w + 12, 868], [x + w - 12, 868 + h], [x, 868 + h]])
            cv2.fillPoly(pin, [p], 255, cv2.LINE_AA)
        pips = cv2.dilate(pin, disk(17))
    spot = np.zeros((N, N), np.uint8)
    if tag is not None:
        cv2.circle(spot, (TAG_AT, TAG_AT), TAG_R, 255, -1, cv2.LINE_AA)
    rim = cv2.dilate(np.maximum(np.maximum(ink, pips), spot), disk(17))
    out = np.zeros((N, N, 4), np.float32)
    over(out, GRADE[level], rim)
    over(out, INK, ink)
    al = c[..., 3:] / 255
    out[..., :3] = out[..., :3] * (1 - al) + c[..., :3]
    out[..., 3:] = np.maximum(out[..., 3:], c[..., 3:])
    if level:
        over(out, INK, pips)
        over(out, GRADE[level], pin)
    if tag is not None:
        over(out, INK, spot)
        d = 2 * (TAG_R - 15)
        t = cv2.resize(tag[40:-40, 40:-40], (d, d), interpolation=cv2.INTER_AREA).astype(np.float32)
        p = TAG_AT - d // 2
        m = t[..., 3:] / 255
        out[p:p + d, p:p + d, :3] = out[p:p + d, p:p + d, :3] * (1 - m) + t[..., :3] * m
    out = cv2.resize(out, (CELL, CELL), interpolation=cv2.INTER_AREA)
    al = out[..., 3:] / 255
    out[..., :3] = np.where(al > .002, out[..., :3] / np.maximum(al, .002), 0)
    return np.clip(out + .5, 0, 255).astype(np.uint8)


def main(outdir, single=None):
    items = read_items(os.path.join(HERE, '../../../../server/GameServer/items.txt'))
    guns = render_guns.all_guns()
    img = {}
    for k in ('Pistol_Balanced', 'Rifle_Balanced', 'MG_Rapid'):      # 악세서리 그림 안에 쓰는 총 (먹선 포함)
        g = guns[k]
        ink = cv2.dilate(g[..., 3], disk(26))
        m = g[..., 3:] / 255.
        g = np.dstack([(g[..., :3] * m + np.array(INK) * (1 - m)).astype(np.uint8), ink])
        img[k] = f'<image x="0" y="0" width="256" height="256" xlink:href="data:image/png;base64,{base64.b64encode(cv2.imencode(".png", g)[1]).decode()}"/>'
    tags = {}
    atlas = np.zeros((SIZE, SIZE, 4), np.uint8)
    lines = [f'# 자동 생성 (Tools/icons/build_icons.py). 아이템 id → item_icons.png 칸 (왼쪽 위부터)', f'grid {SIZE} {CELL} {COLS}']
    os.makedirs(outdir, exist_ok=True)
    if single:
        os.makedirs(single, exist_ok=True)
    for n, it in enumerate(items):
        i, cat, lv, v1 = it
        tg = None
        if cat >= 6:
            kind = draw_items.tag_of(cat, v1)
            if kind not in tags:
                tags[kind] = svg_rgba(draw_items.tag(kind))
            tg = tags[kind]
        if cat == 1:
            art = guns[CLASS[i % 10] + '_' + ('Rapid' if i > 110 else 'Power' if i > 100 else 'Balanced')]
        else:
            art = svg_rgba(draw_items.draw(it, img))
        ic = finish(art, lv if cat >= 4 else 0, .93 if cat == 1 else .90, tg)
        x, y = n % COLS * CELL, n // COLS * CELL
        atlas[y:y + CELL, x:x + CELL] = ic
        lines.append(f'{i} {n}')
        if single:
            cv2.imwrite(os.path.join(single, f'{i:03d}.png'), ic)
    # 투명한 곳의 색 = 가까운 테두리 색 (선형 보간·밉맵에서 검은 띠가 생기지 않게)
    rgb, a = atlas[..., :3].copy(), atlas[..., 3]
    known = (a > 40).astype(np.uint8)
    for _ in range(MARGIN + 6):
        w = cv2.blur(known.astype(np.float32), (3, 3))
        s = cv2.blur(rgb.astype(np.float32) * known[..., None], (3, 3))
        new = (known == 0) & (w > 0)
        rgb[new] = (s[new] / w[new][:, None]).astype(np.uint8)
        known[new] = 1
    rgb[known == 0] = 255
    cv2.imwrite(os.path.join(outdir, 'item_icons.png'), np.dstack([rgb, a]))
    open(os.path.join(outdir, 'item_icons_map.txt'), 'w', encoding='utf-8', newline='\n').write('\n'.join(lines) + '\n')
    print(len(items), '개 →', outdir)


if __name__ == '__main__':
    out = sys.argv[1] if len(sys.argv) > 1 else os.path.normpath(os.path.join(HERE, '..', '..', 'Assets', 'Resources', 'Icons'))
    main(out, sys.argv[2] if len(sys.argv) > 2 else None)
