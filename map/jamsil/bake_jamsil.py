"""잠실 생존전 맵 굽기: seoul_jamsil_1km JSON(schema 2.2.0) → out/

사용: python bake_jamsil.py seoul_jamsil_1km.json out

결정 (2026-12-10, br-mode-design 결정 13):
- 100명 생존전, 월드 1000×1000 m (섹터 40 m → 25×25). 플레이 영역은 반지름 500 m 원, 밖은 물.
- 지형 높이는 모두 버린다(완전 평지). 언덕·경사는 판정도 연출도 없음.
- 실내 건물: 벽·파괴 패널만 판정, 실내는 빈 칸(다닐 수 있음). 지붕은 판정 없이 buildings.json으로
  클라에 넘겨 들어가면 숨긴다.
- 배 노선(park_ferry)은 보행교로 바꾼다. 다리 폭 25 m(BRIDGE_WIDTH), 배 노선 자리는 15 m(FERRY_BRIDGE_WIDTH).
- 판 길이 약 15분: JSON 자기장 6단계의 원 크기는 그대로, 시간만 줄인다(zone.json).

좌표: 원본은 x 동쪽·y 남쪽·원점 북서. 게임은 x 오른쪽·z 위쪽·원점 왼쪽 아래 → z = 1000 − y.
BMP 위 줄 = z 최대 = 원본 y 0 이라서 픽셀 (열, 행) = (x, y) 그대로다. *.raw는 아래 줄부터(v11과 같음).

결과물:
  obstacles.bmp  충돌 1000×1000 (v11 색 규칙)
  floor.raw      바닥 높이 u8 0.1m (낮은 블록 1.2m)
  ground.raw/png 바닥 재질 (v11 목록), height.raw 전부 0
  objects.json   배치 오브젝트 (type·x·z·rot·w·d·solid·hp·building)
  buildings.json 실내 건물 (실내 사각형·문·지붕 칸) — 지붕 숨김용
  regions.json   지명 20곳 (위치 표시·파밍 등급)
  loot_points.json 파밍 지점
  zone.json      자기장 단계(15분), 비행기 규칙
  preview.png
"""
import json, math, os, sys
import numpy as np
from PIL import Image, ImageDraw
from scipy import ndimage

W = H = 1000
SECTOR = 40

EMPTY, WALL, HILL, LOW, WATER, BRIDGE, DESTR = range(7)
COLL_COLORS = {
    EMPTY: (255, 255, 255), WALL: (0, 0, 0), HILL: (120, 80, 40), LOW: (128, 128, 128),
    WATER: (40, 150, 220), BRIDGE: (200, 160, 100), DESTR: (200, 0, 0),
}
GROUND = ["sea", "sand", "grass", "dirt", "paved", "base_floor", "cliff", "lake", "plateau_grass", "bridge_deck"]
G = {n: i for i, n in enumerate(GROUND)}
GROUND_COLORS = {
    "sea": (40, 110, 170), "sand": (214, 196, 150), "grass": (110, 150, 80), "dirt": (150, 120, 80),
    "paved": (140, 140, 140), "base_floor": (175, 170, 160), "cliff": (110, 90, 70), "lake": (60, 140, 190),
    "plateau_grass": (120, 160, 90), "bridge_deck": (170, 130, 90),
}

DESTR_HP = 80
LOW_FLOOR = 12  # 1.2 m (점프 최고 1.5 m 이하)
BRIDGE_WIDTH = 25  # 다리 폭 (m)
FERRY_BRIDGE_WIDTH = 15  # 배 노선 자리 보행교 폭 (m)

# 원본 prefab_id → (게임 type, 판정)
PREFAB = {
    "low_jump_block": ("low_block", "low"),
    "high_block": ("high_block", True),
    "destructible_high_block": ("destructible_block", "destructible"),
    "wall": ("wall_panel", True),
    "parked_vehicle": ("car_parked", "low"),
    "barricade": ("barricade", "low"),
    "tree": ("street_tree", True),
}
ASSET_INFO = {  # type: (기준 w, d, 높이, 판정, 설명)
    "low_block": (4, 4, 1.2, "low", "점프로 올라서는 낮은 블록"),
    "high_block": (4, 4, 3.0, "wall", "높은 블록"),
    "destructible_block": (4, 4, 3.0, "destructible", "부술 수 있는 높은 블록 (hp 80)"),
    "wall_panel": (4, 1, 3.0, "wall", "벽 (4 m 칸 가운데 두께 1 m)"),
    "roof_block": (4, 4, 3.0, "none", "지붕 (지상 3 m, 판정 없음, 실내에 들어가면 숨김)"),
    "tower_tier": (12, 12, 3.0, "wall/none", "롯데월드타워 단 (접지층만 판정)"),
    "car_parked": (4, 6, 1.7, "low", "주차 차량 (판정 높이 1.2 m)"),
    "barricade": (4, 4, 1.2, "low", "바리케이드"),
    "street_tree": (4, 4, 5.0, "wall", "가로수"),
    "tree_clump": (6, 6, 6.0, "wall", "자동 엄폐: 나무 군락"),
    "crate": (4, 4, 1.2, "destructible", "나무 상자 (hp 80): 자동 엄폐·다리 위"),
    "bus_wreck": (4, 10, 3.0, "wall", "버스 잔해: 다리 위 엄폐 (긴 쪽 = 다리 방향)"),
    "rock_large": (6, 6, 3.0, "wall", "자동 엄폐: 바위"),
    "bridge": (25, 0, 0.6, "none", "다리 폭 25 m, 배 노선 자리 15 m (길이 = d)"),
}


def to_z(y):
    return H - y


class Raster:
    def __init__(self):
        self.coll = np.full((H, W), EMPTY, np.uint8)
        self.ground = np.full((H, W), G["grass"], np.uint8)
        self.floor = np.zeros((H, W), np.uint8)
        self.objs = []

    @staticmethod
    def rect_idx(x, y, w, d):
        """원본 좌표 (x, y 남쪽) 중심, 가로 w(동서) × 세로 d(남북)."""
        c0, c1 = int(round(x - w / 2)), int(round(x + w / 2))
        r0, r1 = int(round(y - d / 2)), int(round(y + d / 2))
        return slice(max(r0, 0), min(r1, H)), slice(max(c0, 0), min(c1, W))

    def put(self, x, y, w, d, val, floor=0):
        s = self.rect_idx(x, y, w, d)
        self.coll[s] = val
        self.floor[s] = floor if val == LOW else 0


def poly_mask(pts):
    img = Image.new("L", (W, H), 0)
    ImageDraw.Draw(img).polygon([tuple(p) for p in pts], fill=1)
    return np.array(img, bool)


def line_mask(path, width):
    img = Image.new("L", (W, H), 0)
    dr = ImageDraw.Draw(img)
    pts = [tuple(p) for p in path]
    dr.line(pts, fill=1, width=int(width))
    r = width / 2
    for x, y in pts:
        dr.ellipse([x - r, y - r, x + r, y + r], fill=1)
    return np.array(img, bool)


def bake(src_path, out_dir):
    os.makedirs(out_dir, exist_ok=True)
    src = json.load(open(src_path, encoding="utf-8"))
    R = Raster()
    ys, xs = np.mgrid[0:H, 0:W] + 0.5
    cs = src["coordinate_system"]["play_boundary"]
    cx, cy, rad = cs["center_m"][0], cs["center_m"][1], cs["radius_m"]
    circle = (xs - cx) ** 2 + (ys - cy) ** 2 <= rad ** 2

    # ---- 지형: 육지(원에 클리핑) − 호수, 나머지는 강·바다 ----
    ter = src["terrain"]
    land = np.zeros((H, W), bool)
    for lp in ter["land_polygons"]:
        land |= poly_mask(lp["vertices_m"])
    lake = np.zeros((H, W), bool)
    for wc in ter["water_cutouts"]:
        lake |= poly_mask(wc["vertices_m"])
    land &= circle & ~lake
    R.coll[~land] = WATER
    R.ground[~land] = G["sea"]
    R.ground[lake] = G["lake"]
    sand = land & ndimage.binary_dilation(~land, iterations=3)
    R.ground[sand] = G["sand"]

    # ---- 다리 (배 노선 → 폭 8 m 보행교). 끝이 물 위면 땅까지 늘림 ----
    bridges = []
    for cr in src["transport"]["crossings"]:
        # 원본 8 m(보행교 4 m) → 25 m, 배 노선 → 15 m 보행교 (12-10 사용자 결정)
        width = FERRY_BRIDGE_WIDTH if cr["mode"] == "player_boat" else BRIDGE_WIDTH
        (x0, y0), (x1, y1) = cr["path_m"]
        L = math.hypot(x1 - x0, y1 - y0); ux, uy = (x1 - x0) / L, (y1 - y0) / L

        def on_land(x, y):
            return 0 <= int(x) < W and 0 <= int(y) < H and land[int(y), int(x)]
        k = 0
        while not on_land(x0 + ux * 2, y0 + uy * 2) and k < 40:
            x0 -= ux; y0 -= uy; k += 1
        k = 0
        while not on_land(x1 - ux * 2, y1 - uy * 2) and k < 40:
            x1 += ux; y1 += uy; k += 1
        x0 -= ux * 3; y0 -= uy * 3; x1 += ux * 3; y1 += uy * 3   # 땅에 3 m 걸치기
        m = line_mask([(x0, y0), (x1, y1)], width)
        R.coll[m & ~land] = BRIDGE
        R.ground[m] = G["bridge_deck"]
        L = math.hypot(x1 - x0, y1 - y0)
        rot = int(round(math.degrees(math.atan2(x1 - x0, -(y1 - y0))))) % 360  # 북쪽(z+) 기준
        bridges.append({"id": cr["id"], "name": cr["name_ko"], "width": width,
                        "from": "boat" if cr["mode"] == "player_boat" else cr["mode"],
                        "geom": (x0, y0, x1, y1)})
        R.objs.append({"type": "bridge", "x": round((x0 + x1) / 2, 1), "z": round(to_z((y0 + y1) / 2), 1),
                       "rot": rot, "w": width, "d": round(L, 1), "solid": "none", "id": cr["id"]})

    # ---- 다리 위 엄폐물: 진짜 엄폐(버스 잔해 = 벽, 상자 = 파괴 가능)를 좌우 번갈아 ----
    place_bridge_cover(R, bridges)

    # ---- 도로·보행로 (바닥 재질만) ----
    for rd in src["transport"]["roads"]:
        R.ground[line_mask(rd["path_m"], rd["width_m"]) & land] = G["paved"]
    for pc in src["transport"]["pedestrian_connectors"]:
        R.ground[line_mask(pc["path_m"], max(pc["width_m"], 2)) & land] = G["paved"]
    road_any = np.zeros((H, W), bool)
    for rd in src["transport"]["roads"]:
        road_any |= line_mask(rd["path_m"], rd["width_m"])

    # ---- 거점 배치 (13×13, 4 m 칸) ----
    pb = src["prefab_blockouts"]
    buildings = []
    wall_cells = []          # (x, y, axis)
    block_centers = set()    # 4 m 칸 중심 (벽 잇기용)
    for lay in pb["layouts"]:
        pcx, pcy = lay["world_center_m"]
        R.ground[R.rect_idx(pcx, pcy, 52, 52)] = np.where(land[R.rect_idx(pcx, pcy, 52, 52)], G["base_floor"], R.ground[R.rect_idx(pcx, pcy, 52, 52)])
        for p in lay["placements"]:
            x, y = p["world_xy_m"]; w, d = p["footprint_m"]
            role = p.get("role", "")
            if role == "roof":
                continue  # 지붕은 판정 없음 (buildings.json)
            t, solid = PREFAB[p["prefab_id"]]
            o = {"type": t, "x": float(x), "z": float(to_z(y)), "rot": 0, "w": w, "d": d, "solid": solid}
            if p.get("building_id"):
                o["building"] = p["building_id"]
            if p["prefab_id"] == "wall":
                axis = p.get("wall_long_axis", "EW")
                o.update(w=4, d=1, rot=0 if axis == "EW" else 90)
                wall_cells.append((x, y, axis))
                if axis == "EW":
                    R.put(x, y, 4, 1, WALL)
                else:
                    R.put(x, y, 1, 4, WALL)
                block_centers.add((x, y))
            elif solid == "low":
                R.put(x, y, w, d, LOW, LOW_FLOOR)
            elif solid == "destructible":
                o["hp"] = DESTR_HP
                R.put(x, y, w, d, DESTR)
                block_centers.add((x, y))
            else:
                R.put(x, y, w, d, WALL)
                block_centers.add((x, y))
            R.objs.append(o)

        for b in lay["buildings"]:
            roofs = [p for p in lay["placements"] if p.get("building_id") == b["id"] and p.get("role") == "roof"]
            xs_ = [p["world_xy_m"][0] for p in roofs]; ys_ = [p["world_xy_m"][1] for p in roofs]
            x0, x1, y0, y1 = min(xs_) - 2, max(xs_) + 2, min(ys_) - 2, max(ys_) + 2
            for p in roofs:
                R.objs.append({"type": "roof_block", "x": float(p["world_xy_m"][0]), "z": float(to_z(p["world_xy_m"][1])),
                               "rot": 0, "w": 4, "d": 4, "base_y": 3.0, "solid": "none", "building": b["id"]})
            buildings.append({
                "id": b["id"], "name": b["name_ko"], "poi": lay["poi_id"],
                "rect": {"x0": x0, "x1": x1, "z0": to_z(y1), "z1": to_z(y0)},   # 지붕 사각형(게임 좌표)
                "roof_y": 3.0, "roof_top": b.get("roof_top_m", 6),
                "doors": [[dx, to_z(dy)] for dx, dy in b["door_world_xy_m"]],
                "breach": [b["breach_panel"]["world_xy_m"][0], to_z(b["breach_panel"]["world_xy_m"][1])] if b.get("breach_panel") else None,
                "roof_cells": len(roofs),
            })
            R.ground[R.rect_idx((x0 + x1) / 2, (y0 + y1) / 2, x1 - x0, y1 - y0)] = G["base_floor"]

    # 벽 잇기: 벽 칸 가운데에서 이웃(4방향) 블록·벽 칸 가운데까지 두께 1 m로 이어 모서리 틈을 막는다
    for x, y, axis in wall_cells:
        for dx, dy in ((4, 0), (-4, 0), (0, 4), (0, -4)):
            if (x + dx, y + dy) in block_centers:
                if dx:
                    s = R.rect_idx(x + dx / 2, y, 4, 1)
                else:
                    s = R.rect_idx(x, y + dy / 2, 1, 4)
                keep = R.coll[s] == DESTR
                R.coll[s] = np.where(keep, DESTR, WALL)

    # ---- 롯데월드타워: 접지층 3×3 칸(12×12)만 판정. 위 단은 화면용 ----
    lm = src["landmark"]
    tx, ty = lm["world_xy_m"]
    R.put(tx, ty, 12, 12, WALL)
    for tier in lm["tower_tiers"]:
        n = tier["footprint_cells"][0] * 4
        R.objs.append({"type": "tower_tier", "x": float(tx), "z": float(to_z(ty)), "rot": 0, "w": n, "d": n,
                       "base_y": tier["start_level"] * 3.0, "levels": tier["count_levels"],
                       "solid": True if tier["start_level"] == 0 else "none"})

    # ---- 거리 소품 ----
    sd = src["street_detail"]
    for sc in sd["minor_scenes"] + sd["roadside_scenes"]:
        for p in sc["placements"]:
            x, y = p["world_xy_m"]; w, d = p["footprint_m"]
            t, solid = PREFAB[p["prefab_id"]]
            rot = int(p.get("heading_deg", 0)) % 180
            ww, dd = (w, d) if rot == 0 else (d, w)
            if not land[int(y), int(x)]:
                continue
            R.put(x, y, ww, dd, LOW if solid == "low" else WALL, LOW_FLOOR)
            R.objs.append({"type": t, "x": float(x), "z": float(to_z(y)), "rot": rot, "w": w, "d": d, "solid": solid,
                           "scene": sc["id"]})

    # ---- 지명 ----
    regions = []
    for p in src["points_of_interest"]:
        major = p["type"] == "major"
        regions.append({"id": p["id"], "label": p["name_ko"], "x": float(p["center_m"][0]), "z": float(to_z(p["center_m"][1])),
                        "tier": "high" if major else "mid", "r": 40 if major else 25, "landmass": p["landmass"]})
    tier_override = {"tower_plaza": "high", "river_island": "high", "east_stadium": "high"}
    for r in regions:
        r["tier"] = tier_override.get(r["id"], r["tier"])

    # ---- 자동 엄폐: 땅 어디서나 진짜 엄폐(벽·파괴 가능)까지 40 m 이하가 되도록 ----
    rng = np.random.default_rng(1210)
    poi_keep = np.zeros((H, W), bool)
    for lay in pb["layouts"]:
        poi_keep[R.rect_idx(*lay["world_center_m"], 60, 60)] = True
    bridge_zone = ndimage.binary_dilation(R.ground == G["bridge_deck"], iterations=6)
    auto_types = [("tree_clump", 6, 6, WALL, True), ("rock_large", 6, 6, WALL, True), ("crate", 4, 4, DESTR, "destructible")]
    TARGET = 26.0
    for it in range(400):
        real = (R.coll == WALL) | (R.coll == DESTR)
        dist = ndimage.distance_transform_edt(~real)
        bad = land & (dist > TARGET) & ~poi_keep
        if not bad.any():
            break
        # 가장 먼 곳 부근에 하나
        cand = np.argwhere(bad & (dist >= dist[bad].max() - 4))
        r_, c_ = cand[rng.integers(len(cand))]
        t, w, d, val, solid = auto_types[rng.choice(3, p=[0.55, 0.25, 0.2])]
        x, y = c_ + 0.5 + rng.uniform(-3, 3), r_ + 0.5 + rng.uniform(-3, 3)
        x, y = round(x), round(y)
        s = R.rect_idx(x, y, w + 8, d + 8)
        if (R.coll[s] != EMPTY).any() or road_any[s].any() or bridge_zone[s].any() or (~land[s]).any():
            # 도로·물 옆이면 조금 비켜서 다시
            ok = False
            for _ in range(20):
                x2, y2 = x + rng.integers(-12, 13), y + rng.integers(-12, 13)
                s = R.rect_idx(x2, y2, w + 8, d + 8)
                if s[0].stop - s[0].start == d + 8 and s[1].stop - s[1].start == w + 8 and \
                   not ((R.coll[s] != EMPTY).any() or road_any[s].any() or bridge_zone[s].any() or (~land[s]).any()):
                    x, y, ok = x2, y2, True
                    break
            if not ok:
                poi_keep[r_ - 3:r_ + 4, c_ - 3:c_ + 4] = True  # 포기 표시(검수에서 드러남)
                continue
        R.put(x, y, w, d, val)
        o = {"type": t, "x": float(x), "z": float(to_z(y)), "rot": 0, "w": w, "d": d, "solid": solid, "auto": True}
        if val == DESTR:
            o["hp"] = DESTR_HP
        R.objs.append(o)
    n_auto = sum(1 for o in R.objs if o.get("auto"))

    # ---- 몸 연결: 가장 큰 덩어리에서 캐릭터(지름 1 m, 여유 1 m)가 갈 수 없는 빈 땅은 메운다 ----
    # (4 m 통로 폭 규칙은 audit_jamsil.py가 따로 검사. 문 폭이 정확히 4 m라 여기서 4 m로 깎으면 실내가 메워진다)
    walk = (R.coll == EMPTY) | (R.coll == BRIDGE)
    body = ndimage.binary_erosion(walk, structure=np.ones((3, 3)), iterations=1)  # 3 m 이상 통로
    lab, n = ndimage.label(body)
    sizes = ndimage.sum(body, lab, range(1, n + 1))
    main = lab == (1 + int(np.argmax(sizes)))
    reach = ndimage.binary_dilation(main, structure=np.ones((3, 3)), iterations=1) & walk
    pockets = walk & ~reach
    # 건물 안은 메우지 않고 경고만 (문 폭 4 m라 보통 이어짐)
    n_pocket = int(pockets.sum())
    pocket_lab, pocket_n = ndimage.label(pockets)
    R.coll[pockets & land] = WALL
    R.ground[pockets & land] = np.where(R.ground[pockets & land] == G["base_floor"], G["base_floor"], G["grass"])

    # ---- 파밍 지점 (100명 → 약 2,400개) ----
    loot = make_loot(R, regions, pb["layouts"], buildings, land, rng)

    # ---- 자기장 (15분) ----
    zone = make_zone(src)

    # ---- 저장 ----
    rgb = np.zeros((H, W, 3), np.uint8)
    for c, col in COLL_COLORS.items():
        rgb[R.coll == c] = col
    Image.fromarray(rgb).save(os.path.join(out_dir, "obstacles.bmp"))
    Image.fromarray(R.ground).save(os.path.join(out_dir, "ground.png"))
    R.ground[::-1].tofile(os.path.join(out_dir, "ground.raw"))
    np.zeros((H, W), np.uint8).tofile(os.path.join(out_dir, "height.raw"))
    fl = np.where(R.coll == LOW, R.floor, 0).astype(np.uint8)
    fl[(R.coll == LOW) & (fl == 0)] = LOW_FLOOR
    fl[::-1].tofile(os.path.join(out_dir, "floor.raw"))

    def dump(name, obj):
        with open(os.path.join(out_dir, name), "w", encoding="utf-8") as fp:
            json.dump(obj, fp, ensure_ascii=False, indent=1)
    dump("objects.json", {"map": src["map_id"], "width": W, "height": H, "ground_materials": GROUND,
                          "plateau_height": 0.0, "objects": R.objs})
    dump("buildings.json", {"buildings": buildings})
    dump("regions.json", {"regions": regions})
    dump("loot_points.json", {"count": len(loot), "points": loot})
    dump("zone.json", zone)
    dump("asset_types.json", {t: {"w": v[0], "d": v[1], "height": v[2], "solid": v[3], "note": v[4],
                                  "count": sum(1 for o in R.objs if o["type"] == t)} for t, v in ASSET_INFO.items()})
    render_preview(out_dir, R, regions, loot, buildings)

    print(f"bake: {W}x{H}, objects {len(R.objs)} (auto cover {n_auto}), buildings {len(buildings)}, "
          f"regions {len(regions)}, loot {len(loot)}, bridges {len(bridges)}")
    print(f"  4m-unreachable cells filled: {n_pocket} in {pocket_n} pockets")
    return R


def place_bridge_cover(R, bridges):
    """다리 축을 따라 약 20 m 간격으로 좌우를 번갈아 엄폐물을 둔다. 물 위 다리 칸에만 놓는다.
    25 m 다리: 축에서 ±6 m(가장자리 4.5 m 길 남김), 15 m 다리: ±2.5 m. 가운데는 늘 열어 둔다.
    버스 잔해 4×10(벽, 긴 쪽이 다리 방향)과 상자 두 개 4×4(hp 80, 다리 방향으로 1 m 띄움)를 번갈아."""
    for b in bridges:
        x0, y0, x1, y1 = b["geom"]
        L = math.hypot(x1 - x0, y1 - y0); ux, uy = (x1 - x0) / L, (y1 - y0) / L
        px, py = -uy, ux
        off = 6.0 if b["width"] >= 20 else 2.5
        rot = int(round(math.degrees(math.atan2(ux, -uy)))) % 180   # 다리 방향(게임 z+ 기준)
        t = 14.0; side = 1; k = 0
        while t <= L - 14.0:
            cx, cy = x0 + ux * t + px * off * side, y0 + uy * t + py * off * side
            if k % 2 == 0:
                pieces = [("bus_wreck", 0.0, 4, 10, WALL, True)]
            else:
                pieces = [("crate", -2.5, 4, 4, DESTR, "destructible"), ("crate", 2.5, 4, 4, DESTR, "destructible")]
            for t_, dt, w, d, val, solid in pieces:
                qx, qy = cx + ux * dt, cy + uy * dt
                hw, hd = w / 2, d / 2
                poly = [(qx + px * a * hw + ux * c * hd, qy + py * a * hw + uy * c * hd)
                        for a, c in ((-1, -1), (1, -1), (1, 1), (-1, 1))]
                m = poly_mask(poly)
                if not (R.coll[m] == BRIDGE).all():
                    continue  # 땅 쪽 끝·물 밖이면 건너뜀
                R.coll[m] = val
                o = {"type": t_, "x": round(qx, 1), "z": round(to_z(qy), 1), "rot": rot, "w": w, "d": d,
                     "solid": solid, "bridge": b["id"]}
                if val == DESTR:
                    o["hp"] = DESTR_HP
                R.objs.append(o)
            t += 20.0; side = -side; k += 1


def make_loot(R, regions, layouts, buildings, land, rng):
    """지명 안에 몰고(대형 high·소형 mid), 실내에 조금 더, 밖에는 엄폐물 영에 low.
    지점 간 2 m 이상, 빈 칸 또는 낮은 엄폐물 윗면, 섹터당 30개 이하."""
    free = (R.coll == EMPTY) | (R.coll == LOW)
    free &= land
    walk = (R.coll == EMPTY) | (R.coll == BRIDGE)
    near_wall = ndimage.distance_transform_edt(walk) <= 3
    taken = np.zeros((H, W), bool)
    per_sector = np.zeros((H // SECTOR, W // SECTOR), int)
    pts = []

    def try_add(x, y, tier, region):
        c, r = int(x), int(y)
        if not (0 <= c < W and 0 <= r < H) or not free[r, c] or taken[r, c]:
            return False
        sr, sc = r // SECTOR, c // SECTOR
        if per_sector[sr, sc] >= 30:
            return False
        taken[max(r - 2, 0):r + 3, max(c - 2, 0):c + 3] = True
        per_sector[sr, sc] += 1
        pts.append({"x": round(c + 0.5, 1), "z": round(to_z(r + 0.5), 1), "tier": tier, "region": region,
                    "on_low": bool(R.coll[r, c] == LOW)})
        return True

    def scatter(cx, cy, rr, n, tier, region, bias=None, tries=4000):
        got = 0
        for _ in range(tries):
            if got >= n:
                break
            a = rng.uniform(0, 2 * math.pi); d = rr * math.sqrt(rng.uniform())
            x, y = cx + d * math.cos(a), cy + d * math.sin(a)
            if bias is not None and not bias[int(min(max(y, 0), H - 1)), int(min(max(x, 0), W - 1))] and rng.uniform() < 0.7:
                continue
            got += try_add(x, y, tier, region)
        return got

    # 1) 실내 건물: 6개씩 (high)
    for b in buildings:
        rc = b["rect"]
        x0, x1 = rc["x0"] + 1.5, rc["x1"] - 1.5
        y0, y1 = H - rc["z1"] + 1.5, H - rc["z0"] - 1.5
        got = 0
        for _ in range(400):
            if got >= 6:
                break
            got += try_add(rng.uniform(x0, x1), rng.uniform(y0, y1), "high", b["poi"])
    # 2) 거점 루팅 앵커
    for lay in layouts:
        for a in lay["loot_anchors"]:
            x, y = a["world_xy_m"]
            for dx, dy in ((0, 0), (2, 0), (-2, 0), (0, 2)):
                try_add(x + dx + 0.5, y + dy + 0.5, "high", lay["poi_id"])
    # 3) 지명 안
    quota = {"high": 95, "mid": 45}
    for r in regions:
        have = sum(1 for p in pts if p["region"] == r["id"])
        scatter(r["x"], H - r["z"], r["r"] + (6 if r["tier"] == "high" else 0), max(quota[r["tier"]] - have, 0),
                r["tier"], r["id"], bias=near_wall)
    # 4) 밖: 엄폐물 옆 low (외딴 곳)
    target_total = 2400
    region_mask = np.zeros((H, W), bool)
    for r in regions:
        yy, xx = np.ogrid[:H, :W]
        region_mask |= (xx + 0.5 - r["x"]) ** 2 + (yy + 0.5 - (H - r["z"])) ** 2 <= (r["r"] + 10) ** 2
    cand = np.argwhere(free & near_wall & ~region_mask & (R.coll == EMPTY))
    rng.shuffle(cand)
    # 무리 지어 놓기: 씨앗 하나에 3~6개
    i = 0
    while len(pts) < target_total and i < len(cand):
        r_, c_ = cand[i]; i += 1
        scatter(c_ + 0.5, r_ + 0.5, 5, int(rng.integers(3, 7)), "low", "", bias=None, tries=40)
    return pts


def make_zone(src):
    """JSON 6단계 원 크기 유지, 시간 15분으로. 대기(공지)·수축 비율은 원본 비율을 따른다."""
    st = src["safe_zone"]["example_stages"]
    fc = src["safe_zone"]["final_collapse"]
    total_src = fc["end_s"]
    total = 900
    k = total / total_src
    stages = []
    prev = 0
    for s in st:
        stages.append({"stage": s["stage"], "radius_m": s["radius_m"],
                       "wait_s": round((s["reveal_s"] - prev) * k), "shrink_s": round((s["close_s"] - s["reveal_s"]) * k),
                       "example_center": [s["center_m"][0], to_z(s["center_m"][1])]})
        prev = s["close_s"]
    stages.append({"stage": len(st) + 1, "radius_m": 0, "wait_s": round((fc["start_s"] - prev) * k),
                   "shrink_s": round((fc["end_s"] - fc["start_s"]) * k)})
    dps = [1, 2, 3, 5, 8, 12, 16]
    for s, d in zip(stages, dps):
        s["dps"] = d
    return {
        "players": 100, "match_target_s": total, "start_radius_m": 500, "start_center": [500, 500],
        "stages": stages,
        "rule": "다음 원은 현재 원 안에 완전히, 중심은 땅, 원 안 땅 30% 이상. 예시 중심은 참고용(매 판 무작위)",
        "plane": {"count": 1, "speed_mps": 30, "route": "판마다 무작위 직선, 원(반지름 500) 밖 물 위에서 시작·끝",
                  "source_example_routes": [[[p["route_m"][0][0], to_z(p["route_m"][0][1])], [p["route_m"][1][0], to_z(p["route_m"][1][1])]]
                                            for p in src["drop"]["planes"]]},
    }


def render_preview(out_dir, R, regions, loot, buildings):
    pal = np.array([GROUND_COLORS[n] for n in GROUND], np.uint8)
    img = pal[R.ground].astype(np.float32)
    img[R.coll == WALL] = (40, 40, 40)
    img[R.coll == LOW] = (150, 150, 150)
    img[R.coll == DESTR] = (190, 50, 40)
    img[R.coll == WATER] = np.where(R.ground[R.coll == WATER, None] == G["lake"], (60, 140, 190), (40, 110, 170))
    im = Image.fromarray(img.astype(np.uint8)).resize((2000, 2000), Image.NEAREST)
    dr = ImageDraw.Draw(im)
    for b in buildings:
        rc = b["rect"]
        dr.rectangle([rc["x0"] * 2, (H - rc["z1"]) * 2, rc["x1"] * 2, (H - rc["z0"]) * 2], outline=(255, 200, 0), width=2)
    for p in loot:
        x, y = p["x"] * 2, (H - p["z"]) * 2
        col = {"high": (255, 60, 200), "mid": (255, 230, 0), "low": (0, 255, 255)}[p["tier"]]
        dr.ellipse([x - 2, y - 2, x + 2, y + 2], fill=col)
    for r in regions:
        x, y = r["x"] * 2, (H - r["z"]) * 2
        rr = r["r"] * 2
        dr.ellipse([x - rr, y - rr, x + rr, y + rr], outline=(255, 255, 255), width=2)
    for i in range(0, 2001, SECTOR * 2):
        dr.line([(i, 0), (i, 2000)], fill=(255, 255, 255, 60), width=1)
        dr.line([(0, i), (2000, i)], fill=(255, 255, 255, 60), width=1)
    im.save(os.path.join(out_dir, "preview.png"))


if __name__ == "__main__":
    bake(sys.argv[1], sys.argv[2] if len(sys.argv) > 2 else "out")
