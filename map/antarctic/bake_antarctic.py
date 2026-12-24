"""남극 생존전 맵 굽기: antarctic_v1.json → out/   (+ 검수 audit.json/audit.png)

사용: python bake_antarctic.py antarctic_v1.json out
(Python 3 + numpy, scipy, pillow)

- 월드 1320×1320 m, 섹터 60 m → 22×22. 완전 평지(height.raw 없음). BMP 색 규칙은 v11과 같다.
- 끝나면 export_regions.py가 지명 표(서버 WarMapData.h · 클라 WarMapData.cs)를 만든다. 모델은 build_models.js → out/models.json.
- 실내 건물은 천장이 없다: 벽(두께 2 m)만 판정, 안은 빈 칸. 지붕 숨김 연출이 필요 없다.
- 배열은 모두 [z][x], z = 0 줄부터. 그림으로 저장할 때만 위아래를 뒤집는다.
"""
import json, math, os, sys
import numpy as np
from PIL import Image, ImageDraw
from scipy import ndimage

EMPTY, WALL, LOW, WATER, BRIDGE, DESTR = range(6)
DESTR_HP = 80
DESTR_RED = 150 + math.ceil((DESTR_HP / 10 - 1) * 105 / 9)      # 서버 Classify: level = 1 + (R-150)*9/105
COLL_COLORS = {EMPTY: (255, 255, 255), WALL: (0, 0, 0), LOW: (128, 128, 128), WATER: (40, 150, 220),
               BRIDGE: (200, 160, 100), DESTR: (DESTR_RED, 0, 0)}
GROUND = ["sea", "snow", "packed_snow", "ice_runway", "indoor", "lake", "ice_bridge", "shelf_edge"]
G = {n: i for i, n in enumerate(GROUND)}
GROUND_COLORS = [(38, 92, 128), (240, 246, 250), (206, 220, 230), (168, 206, 226), (196, 200, 204), (52, 118, 156), (190, 222, 236), (214, 232, 242)]

WALL_T, WALL_H = 2, 7.0     # 실내 건물 벽 두께, 높이(못 올라가는 벽 = 7 m 이상 규칙)
# type: (w, d, 높이, 판정, 모양, 이름, 시안 대비)
ASSETS = {
    "module":      (24, 16, 8.0, "wall", "box", "연구기지 모듈", "2배"),
    "quonset":     (36, 20, 8.0, "wall", "box", "퀀셋 막사", "2배"),
    "ice_cliff":   (16, 12, 14.0, "wall", "box", "얼음벽", "2배"),
    "comms_tower": (16, 16, 32.0, "wall", "box", "통신 탑", "2배"),
    "ice_rock":    (12, 12, 7.0, "wall", "round", "얼음 바위", "2배, 높이 6 → 7"),
    "container":   (24, 5, 7.0, "wall", "box", "컨테이너", "2배, 높이 5.2 → 7"),
    "snowcat":     (12, 8, 1.2, "low", "box", "설상차 잔해", "2배, 높이 유지"),
    "snow_mound":  (12, 8, 1.0, "low", "box", "눈 둔덕", "2배, 높이 유지"),
    "drums":       (12, 8, 1.2, "low", "box", "연료 드럼 더미", "2배, 높이 유지"),
    "crate":       (8, 8, 2.4, "destructible", "box", "보급 상자", "2배"),
    "sandbag":     (12, 4, 1.0, "low", "box", "눈 방벽", "새로 추가"),
    "fuel_tank":   (22, 22, 12.0, "wall", "round", "연료 탱크", "새로 추가"),
    "satellite":   (10, 10, 11.0, "wall", "round", "위성 안테나", "새로 추가"),
    "comms_mast":  (4, 4, 22.0, "wall", "box", "안테나 기둥", "새로 추가"),
    "drill_rig":   (20, 20, 28.0, "wall", "box", "시추탑", "새로 추가"),
    "plane":       (64, 9, 8.0, "wall", "box", "수송기 잔해", "새로 추가"),
    "whale_rib":   (4, 30, 12.0, "wall", "rib", "고래 갈비뼈", "새로 추가"),
    "whale_skull": (24, 14, 7.0, "wall", "box", "고래 머리뼈", "새로 추가"),
    "lab_bench":   (12, 4, 1.1, "low", "box", "실험대", "실내"),
    "bunk":        (8, 4, 1.2, "low", "box", "침상", "실내"),
    "server_rack": (10, 4, 7.0, "wall", "box", "장비 캐비닛", "실내"),
    "shelf":       (18, 4, 7.0, "wall", "box", "창고 선반", "실내"),
    "generator":   (16, 8, 7.0, "wall", "box", "발전기", "실내"),
    "telescope":   (12, 12, 14.0, "wall", "round", "대형 망원경", "실내"),
    "ship_bridge": (22, 20, 18.0, "wall", "box", "쇄빙선 함교", "실내"),
    "ship_crane":  (5, 5, 16.0, "wall", "box", "갑판 크레인", "실내"),
    "bridge":      (10, 24, 0.5, "none", "box", "얼음 다리 난간", "판정 없음, 길이 가변"),
    "quonset_rib": (1, 1, 10.0, "none", "box", "막사 뼈대 끝", "장식"),
}
STYLES = {"module": "연구기지", "quonset": "퀀셋", "ship": "쇄빙선", "plant": "발전소", "warehouse": "창고", "ruin": "폐기지", "dome": "관측 돔", "igloo": "이글루"}
for _s, _n in STYLES.items():          # 실내 건물 벽: 기준 10×2, 길이는 임포터가 늘린다
    ASSETS["wall_" + _s] = (10, WALL_T, WALL_H, "wall", "box", _n + " 벽", "길이 가변")
CODE = {"wall": WALL, "low": LOW, "destructible": DESTR}


class Map:
    def __init__(s, src):
        s.src, m = src, src["meta"]
        s.W, s.H, s.S = m["width"], m["height"], m["sector"]
        s.zz, s.xx = np.mgrid[0:s.H, 0:s.W] + 0.5
        s.coll = np.zeros((s.H, s.W), np.uint8)
        s.floor = np.zeros((s.H, s.W), np.uint8)
        s.ground = np.full((s.H, s.W), G["snow"], np.uint8)
        s.keep = np.zeros((s.H, s.W), bool)          # 자동 엄폐 금지
        s.objs, s.buildings, s.warn = [], [], []
        s.rng = np.random.default_rng(m["seed"])

    def window(s, x, z, r):
        x0, x1 = max(int(x - r) - 1, 0), min(int(x + r) + 2, s.W)
        z0, z1 = max(int(z - r) - 1, 0), min(int(z + r) + 2, s.H)
        sl = (slice(z0, z1), slice(x0, x1))
        return sl, s.xx[sl] - x, s.zz[sl] - z

    def shape(s, x, z, w, d, rot, kind="box"):
        """(부분 배열 슬라이스, 마스크). 로컬 X = (cos, -sin)"""
        sl, dx, dz = s.window(x, z, math.hypot(w, d) / 2)
        c, n = math.cos(math.radians(rot)), math.sin(math.radians(rot))
        u, v = dx * c - dz * n, dx * n + dz * c
        if kind == "round":
            return sl, (u / (w / 2)) ** 2 + (v / (d / 2)) ** 2 <= 1
        m = (np.abs(u) < w / 2 + 1e-6) & (np.abs(v) < d / 2 + 1e-6)
        if kind == "rib":                                # 양쪽 갈비 두 개, 가운데 16 m는 통로
            m &= np.abs(v) > 8
        return sl, m

    def place(s, typ, x, z, rot=0, w=None, d=None, h=None, check=False, **extra):
        aw, ad, ah, solid, kind = ASSETS[typ][:5]
        w, d, h = w or aw, d or ad, h or ah
        sl, m = s.shape(x, z, w, d, rot, kind)
        if check and (s.coll[sl][m] != EMPTY).any():
            s.warn.append(f"겹침: {typ} ({x},{z}) {sorted(set(s.coll[sl][m].tolist()))}")
        if solid != "none":
            s.coll[sl][m] = CODE[solid]
            s.floor[sl][m] = round(h * 10) if solid == "low" else 0
        o = {"type": typ, "x": round(x, 2), "z": round(z, 2), "rot": round(rot, 2), "w": round(w, 2), "d": round(d, 2), "h": h,
             "solid": solid, "variant": int(s.rng.integers(0, 4))}
        if solid == "destructible":
            o["hp"] = DESTR_HP
        o.update(extra)
        s.objs.append(o)
        return o

    def line(s, pts, width):
        img = Image.new("L", (s.W, s.H), 0)
        dr = ImageDraw.Draw(img)
        pts = [tuple(p) for p in pts]
        dr.line(pts, fill=1, width=int(width))
        for x, z in pts:
            dr.ellipse([x - width / 2, z - width / 2, x + width / 2, z + width / 2], fill=1)
        return np.array(img, bool)


def terrain(M):
    isl = M.src["island"]
    rad = isl["radii"]
    pts, N = [], 360
    knots = np.arange(len(rad) + 1) * 360 / len(rad)
    base = np.interp(np.arange(N), knots, rad + rad[:1])
    base = ndimage.gaussian_filter1d(base, 5, mode="wrap")
    noise = M.rng.normal(0, 1, N // 3).repeat(3)         # 계단처럼 부서진 빙붕 가장자리
    r = base + noise * isl["jag"] * 0.6 + ndimage.gaussian_filter1d(M.rng.normal(0, 1, N), 4, mode="wrap") * isl["jag"] * 2
    for a in range(N):
        t = math.radians(a)
        pts.append((min(max(isl["cx"] + r[a] * math.cos(t), 32), M.W - 32), min(max(isl["cz"] + r[a] * math.sin(t), 32), M.H - 32)))
    img = Image.new("L", (M.W, M.H), 0)
    ImageDraw.Draw(img).polygon(pts, fill=1)
    land = np.array(img, bool)
    lake = np.zeros_like(land)
    for w in M.src["water"]:
        if w["shape"] == "ellipse":
            a = np.arctan2(M.zz - w["cz"], M.xx - w["cx"])
            lake |= ((M.xx - w["cx"]) / w["rx"]) ** 2 + ((M.zz - w["cz"]) / w["rz"]) ** 2 <= 1 + 0.1 * np.sin(5 * a)
        else:
            p = [w["points"][0]]                          # 균열은 들쭉날쭉하게
            for q in w["points"][1:]:
                mx, mz = (p[-1][0] + q[0]) / 2, (p[-1][1] + q[1]) / 2
                p += [[mx + M.rng.uniform(-7, 7), mz + M.rng.uniform(-7, 7)], q]
            lake |= M.line(p, w["width"])
    M.lake = lake & land
    land &= ~lake
    lab, n = ndimage.label(land)                          # 떨어진 얼음 조각은 물로
    if n > 1:
        land = lab == 1 + int(np.argmax(ndimage.sum(land, lab, range(1, n + 1))))
    M.land0 = land
    M.coll[~land] = WATER
    M.ground[~land] = G["sea"]
    M.ground[M.lake] = G["lake"]
    edge = land & (ndimage.distance_transform_edt(land) < 6)
    M.ground[edge] = G["shelf_edge"]
    for rd in M.src["roads"]:
        m = M.line(rd["points"], rd["width"]) & land
        M.ground[m] = G["packed_snow"]
        M.keep |= m
    rw = M.src["runway"]
    sl, m = M.shape(rw["x"], rw["z"], rw["w"], rw["d"], 0)
    M.ground[sl][m] = G["ice_runway"]
    M.keep[sl] |= m
    for b in M.src["bridges"]:
        (ax, az), (bx, bz) = b["a"], b["b"]
        L = math.hypot(bx - ax, bz - az)
        rot = -math.degrees(math.atan2(bz - az, bx - ax))
        sl, m = M.shape((ax + bx) / 2, (az + bz) / 2, L, b["width"], rot)
        over = m & (M.coll[sl] == WATER)
        M.coll[sl][over] = BRIDGE
        M.ground[sl][m] = G["ice_bridge"]
        M.keep[sl] |= m
        M.objs.append({"type": "bridge", "id": b["id"], "x": (ax + bx) / 2, "z": (az + bz) / 2, "rot": rot, "w": L, "d": b["width"], "h": 0.0, "solid": "none", "variant": 0})


def ring_walls(ring):
    n, r, out = ring["n"], ring["r"], []
    for i in range(n):
        a, b = (2 * math.pi * (i + k) / n for k in (-0.5, 0.5))
        p = [r * math.cos(a), r * math.sin(a), r * math.cos(b), r * math.sin(b)]
        L = math.dist(p[:2], p[2:])
        out.append(p + [[[L / 2, ring["gap_w"]]] if i in ring["gaps"] else []])
    return out


def building(M, b):
    c, n = math.cos(math.radians(b["rot"])), math.sin(math.radians(b["rot"]))
    tw = lambda u, v: (b["x"] + u * c + v * n, b["z"] - u * n + v * c)
    sl, m = M.shape(b["x"], b["z"], b["w"], b["d"], b["rot"], "round" if "ring" in b else "box")
    if (M.coll[sl][m] != EMPTY).any():
        M.warn.append(f"건물 {b['id']} 자리에 이미 다른 것이 있음")
    if b["style"] not in ("igloo", "ruin", "ship"):
        M.ground[sl][m] = G["indoor"]
    M.keep[sl] |= ndimage.binary_dilation(m, iterations=6)
    doors = []
    for x0, z0, x1, z1, gaps in b.get("walls") or ring_walls(b["ring"]):
        L = math.hypot(x1 - x0, z1 - z0)
        ux, uz = (x1 - x0) / L, (z1 - z0) / L
        cuts = [-WALL_T / 2]
        for g, gw in sorted(gaps):
            cuts += [g - gw / 2, g + gw / 2]
            dx, dz = tw(x0 + ux * g, z0 + uz * g)
            doors.append({"x": round(dx, 1), "z": round(dz, 1), "w": gw})
        cuts.append(L + WALL_T / 2)
        for s0, s1 in zip(cuts[::2], cuts[1::2]):
            if s1 - s0 < 0.6:
                continue
            mid = (s0 + s1) / 2
            wx, wz = tw(x0 + ux * mid, z0 + uz * mid)
            rot = b["rot"] - math.degrees(math.atan2(uz, ux))
            M.place("wall_" + b["style"], wx, wz, rot, w=s1 - s0, d=WALL_T, building=b["id"])
            if b["style"] == "quonset" and abs(z0 + z1) / 2 > 30:      # 긴 벽 위에 안으로 휜 뼈대 끝
                for o in np.arange(3, s1 - s0 - 2, 6):
                    M.place("quonset_rib", *tw(x0 + ux * (s0 + o), z0 + uz * (s0 + o)), rot + (180 if z0 < 0 else 0), building=b["id"])
    for t, u, v, r in b.get("inside", []):
        x, z = tw(u, v)
        if t == "crate":                                      # 파괴 가능 상자는 칸에 딱 맞게 (엄폐물 하나 = 사각형 하나)
            x, z, r = round(x), round(z), -b["rot"]
        M.place(t, x, z, b["rot"] + r, check=True, building=b["id"])
    M.buildings.append({"id": b["id"], "name": b["name"], "region": b["region"], "style": b["style"], "x": b["x"], "z": b["z"],
                        "rot": b["rot"], "w": b["w"], "d": b["d"], "roof": False, "wall_height": WALL_H, "doors": doors})


def auto_cover(M):
    ac = M.src["auto_cover"]
    land = M.coll != WATER
    inland = ndimage.distance_transform_edt(land)
    road = ndimage.distance_transform_edt(~M.keep)
    kinds, p = list(ac["kinds"]), np.array(list(ac["kinds"].values()), float)
    n0 = len(M.objs)

    def fits(x, z, w, d, rot, kind, gap):
        sl, m = M.shape(x, z, w + 2 * gap, d + 2 * gap, rot)     # 주위 gap m는 통로로 비운다
        return m.sum() > 0 and not (M.coll[sl][m] != EMPTY).any()

    blocked = np.zeros((M.H, M.W), bool)
    for _ in range(3000):
        dist = ndimage.distance_transform_edt(~((M.coll == WALL) | (M.coll == DESTR)))
        # 한 번에 여러 개: 먼 곳부터 서로 떨어지게 고른다
        d2 = np.where((M.coll == EMPTY) & (inland > ac["edge_gap"]) & (road > ac["road_gap"]) & ~blocked, dist, 0)
        cand = np.argwhere(d2 > ac["max_dist"])
        if len(cand) == 0:
            break
        M.rng.shuffle(cand)
        used = []
        for z, x in cand[:400]:
            if any((x - a) ** 2 + (z - b) ** 2 < 60 ** 2 for a, b in used):
                continue
            used.append((x, z))
            ok = False
            for t in M.rng.choice(kinds, 5, p=p / p.sum()):
                w, d, _, _, kind = ASSETS[t][:5]
                rot = float(M.rng.choice([0, 90])) if t in ("crate", "container") else float(M.rng.integers(0, 24) * 15)
                if fits(x + 0.0, z + 0.0, w, d, rot, kind, 5):
                    M.place(t, float(x), float(z), rot, auto=True)
                    ok = True
                    # 무리 짓기: 옆에 벽·낮은 엄폐를 붙여 얼음 능선처럼 만든다(사이 통로 5 m 이상, 무리 밖은 비워 슬라이딩 길)
                    want, a0 = int(M.rng.integers(ac["group"][0], ac["group"][1] + 1)), M.rng.uniform(0, 360)
                    for k in range(want * 4):
                        if want == 0:
                            break
                        a, q = math.radians(a0 + k * 53), M.rng.uniform(17, 25)
                        cx, cz = float(x + q * math.cos(a)), float(z + q * math.sin(a))
                        t2 = str(M.rng.choice(["ice_rock", "ice_cliff", "snow_mound", "snow_mound", "crate"]))
                        w, d, _, _, kind = ASSETS[t2][:5]
                        r2 = 0.0 if t2 == "crate" else float(M.rng.integers(0, 24) * 15)
                        iz, ix = int(np.clip(cz, 0, M.H - 1)), int(np.clip(cx, 0, M.W - 1))
                        if inland[iz, ix] > ac["edge_gap"] and road[iz, ix] > ac["road_gap"] and fits(cx, cz, w, d, r2, kind, 5):
                            M.place(t2, cx, cz, r2, auto=True)
                            want -= 1
                    break
            if not ok:
                blocked[max(z - 3, 0):z + 4, max(x - 3, 0):x + 4] = True
    n1 = len(M.objs)
    lk, lp = list(ac["low_kinds"]), np.array(list(ac["low_kinds"].values()), float)
    free = np.argwhere((M.coll == EMPTY) & (inland > 10) & (road > 9))
    tries = 0
    while len(M.objs) - n1 < ac["low_count"] and tries < 6000:
        tries += 1
        z, x = free[M.rng.integers(len(free))]
        t = M.rng.choice(lk, p=lp / lp.sum())
        w, d, _, _, kind = ASSETS[t][:5]
        rot = float(M.rng.integers(0, 12) * 15)
        if fits(float(x), float(z), w, d, rot, kind, 6):
            M.place(str(t), float(x), float(z), rot, auto=True)
    return n1 - n0, len(M.objs) - n1


def loot(M):
    L, W, H = M.src["loot"], M.W, M.H
    dist = ndimage.distance_transform_edt(M.coll == EMPTY)
    ok = (M.coll == EMPTY) & (dist > 1.5)
    real = ndimage.distance_transform_edt(~((M.coll == WALL) | (M.coll == DESTR) | (M.coll == LOW)))
    taken, sec, pts = np.zeros((H, W), bool), {}, []
    inside = np.zeros((H, W), bool)
    for b in M.buildings:
        sl, m = M.shape(b["x"], b["z"], b["w"], b["d"], b["rot"])
        inside[sl] |= m

    def fill(mask, n, tier, region):
        c = np.argwhere(mask & ok)
        M.rng.shuffle(c)
        k = 0
        for z, x in c:
            if k >= n:
                break
            key = (z // M.S, x // M.S)
            if taken[z, x] or sec.get(key, 0) >= L["sector_cap"]:
                continue
            g = L["min_gap"]
            taken[max(z - g, 0):z + g + 1, max(x - g, 0):x + g + 1] = True
            sec[key] = sec.get(key, 0) + 1
            pts.append({"x": x + 0.5, "z": z + 0.5, "tier": tier, "region": region})
            k += 1
        return k
    for r in M.src["regions"]:
        n = L["per_region"][r["tier"]]
        near = (M.xx - r["x"]) ** 2 + (M.zz - r["z"]) ** 2 <= r["r"] ** 2
        k = fill(near & inside, int(n * 0.65), r["tier"], r["id"]) if (near & inside).any() else 0
        k += fill(near & (real < 9), n - k, r["tier"], r["id"])
        r["loot"] = k
    fill((real < 6), L["total"] - len(pts), "low", "")
    return pts, max(sec.values())


def audit(M, pts, sec_max, out):
    walk = (M.coll == EMPTY) | (M.coll == BRIDGE)
    real = (M.coll == WALL) | (M.coll == DESTR)
    land = M.coll != WATER
    body = ndimage.binary_erosion(walk, np.ones((4, 4)))
    lab, n = ndimage.label(body)
    main = lab == 1 + int(np.argmax(ndimage.sum(body, lab, range(1, n + 1))))
    reach = ndimage.binary_dilation(main, np.ones((4, 4)), origin=-1) | ndimage.binary_dilation(main, np.ones((4, 4)))
    narrow = walk & ~reach
    lab1, n1 = ndimage.label(walk)
    dist = ndimage.distance_transform_edt(~real)
    dw = dist[walk]
    cand, ok = np.argwhere(walk), 0
    rng = np.random.default_rng(7)
    for _ in range(1000):
        z, x = cand[rng.integers(len(cand))]
        sl, m = M.shape(x + .5, z + .5, 60, 60, 0, "round")
        ok += land[sl][m].mean() >= 0.3
    main1 = 1 + int(np.argmax(ndimage.sum(walk, lab1, range(1, n1 + 1))))
    bad = []
    for b in M.buildings:
        sl, m = M.shape(b["x"], b["z"], b["w"] - 8, b["d"] - 8, b["rot"], "round" if b["style"] in ("igloo", "dome") else "box")
        ids = set(np.unique(lab1[sl][m])) - {0}
        if ids != {main1} or not reach[sl][m & walk[sl]].mean() > 0.9:
            bad.append(b["id"])
    res = {"land_m2": int(land.sum()), "walk_m2": int(walk.sum()), "area_per_player_m2": int(walk.sum() / M.src["meta"]["players"]),
           "walk_components_1m": int(n1), "cells_not_reachable_4m_body": int(narrow.sum()),
           "cover_dist_max_m": round(float(dw.max()), 1), "cover_dist_mean_m": round(float(dw.mean()), 1), "cover_over_40m_pct": round(float((dw > 40).mean() * 100), 3),
           "final_circle_30m_land30_pct": ok / 10, "loot_total": len(pts), "loot_per_sector_max": sec_max,
           "roofless_buildings": len(M.buildings), "buildings_not_connected": bad, "overlap_warnings": M.warn}
    img = np.array([(255, 255, 255), (30, 34, 40), (150, 160, 170), (52, 118, 156), (190, 222, 236), (190, 90, 40)], np.uint8)[M.coll]
    img[walk & (dist > 30)] = (255, 200, 90)
    img[walk & (dist > 40)] = (230, 40, 40)
    img[narrow] = (255, 0, 255)
    Image.fromarray(img[::-1]).save(os.path.join(out, "audit.png"))
    return res


def main(src_path, out):
    os.makedirs(out, exist_ok=True)
    src = json.load(open(src_path, encoding="utf-8"))
    M = Map(src)
    terrain(M)
    for b in src["buildings"]:
        building(M, b)
    for t, x, z, r in src["objects"]:
        M.place(t, x, z, r, check=True)
    na, nl = auto_cover(M)
    walk = (M.coll == EMPTY) | (M.coll == BRIDGE)         # 갇힌 빈 칸은 벽으로
    lab, n = ndimage.label(walk)
    pocket = walk & (lab != 1 + int(np.argmax(ndimage.sum(walk, lab, range(1, n + 1)))))
    M.coll[pocket] = WALL
    pts, sec_max = loot(M)
    M.floor[M.coll != LOW] = 0

    rgb = np.zeros((M.H, M.W, 3), np.uint8)
    for c, col in COLL_COLORS.items():
        rgb[M.coll == c] = col
    Image.fromarray(rgb[::-1]).save(os.path.join(out, "obstacles.bmp"))
    M.floor.tofile(os.path.join(out, "floor.raw"))
    M.ground.tofile(os.path.join(out, "ground.raw"))
    pal = Image.fromarray(M.ground[::-1], "P")
    pal.putpalette(sum(map(list, GROUND_COLORS), []) + [0] * (768 - 3 * len(GROUND_COLORS)))
    pal.save(os.path.join(out, "ground.png"))

    def dump(name, obj):
        with open(os.path.join(out, name), "w", encoding="utf-8") as fp:
            json.dump(obj, fp, ensure_ascii=False, indent=1)
    dump("objects.json", {"map": src["meta"]["name"], "width": M.W, "height": M.H, "ground_materials": GROUND, "plateau_height": 0.0, "objects": M.objs})
    dump("buildings.json", {"buildings": M.buildings})
    dump("regions.json", {"regions": src["regions"]})
    dump("loot_points.json", {"count": len(pts), "points": pts})
    # 서버용 (생존전 바닥 아이템, 명세 33.7): x z 등급(0 하 1 중 2 상)
    with open(os.path.join(out, "loot_points.txt"), "w", newline="\n") as lf:
        lf.write("".join(f"{p['x']} {p['z']} {('low', 'mid', 'high').index(p['tier'])}\n" for p in pts))
    z = src["zone"]
    dump("zone.json", {**z, "match_s": sum(s["wait_s"] + s["shrink_s"] for s in z["stages"]),
                       "br_zone": "; ".join(f"{s['wait_s']*1000},{s['shrink_s']*1000},{s['radius_m']},{s['dps']}" for s in z["stages"])})
    dump("asset_types.json", {"ground_materials": GROUND, "types": [
        {"type": t, "name": v[5], "ref_w": v[0], "ref_d": v[1], "height": v[2], "solid": v[3], "fit": "xz", "rot": "free", "note": v[6],
         "count": sum(o["type"] == t for o in M.objs)} for t, v in ASSETS.items()]})
    res = audit(M, pts, sec_max, out)
    res["auto_cover"], res["auto_low"], res["objects"], res["pocket_filled"] = na, nl, len(M.objs), int(pocket.sum())
    dump("audit.json", res)
    print(json.dumps(res, ensure_ascii=False, indent=1))
    preview(M, pts, out)
    import export_regions                                     # 지명 표 → 서버·클라 코드
    export_regions.export(src)


def preview(M, pts, out):
    img = np.array(GROUND_COLORS, np.uint8)[M.ground]
    img[M.coll == WALL] = (70, 84, 100)
    img[M.coll == LOW] = (150, 168, 182)
    img[M.coll == DESTR] = (196, 120, 50)
    for o in M.objs:
        if o["type"].startswith("wall_"):
            sl, m = M.shape(o["x"], o["z"], o["w"], o["d"], o["rot"])
            img[sl][m] = (206, 72, 36)
    Image.fromarray(img[::-1]).save(os.path.join(out, "preview.png"))


if __name__ == "__main__":
    main(sys.argv[1] if len(sys.argv) > 1 else "antarctic_v1.json", sys.argv[2] if len(sys.argv) > 2 else "out")
