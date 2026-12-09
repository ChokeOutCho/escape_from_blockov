"""맵 원본(JSON)을 구워서 결과물을 만든다.

사용: python bake_map.py island_v11.json out_dir

결과물
  obstacles.bmp   충돌 판정 (서버·DummyClient). 색 규칙은 COLL_COLORS
  ground.png      바닥 재질 인덱스 (Unity 임포터용, 값 = GROUND 인덱스)
  height.png      화면용 높이 (0=지면, 255=plateau_height). 서버는 쓰지 않음
  floor.raw       바닥 높이 (올라설 수 있는 낮은 엄폐물 윗면, u8 0.1m, 아래 줄부터). floor_map.py
  objects.json    배치 오브젝트 목록 (type/x/z/rot/w/d/variant). Unity는 type → 프리팹 대응표로 생성
  points.json     거점 목록
  preview.png     확인용 미리보기 (위: 화면 근사, 아래: 충돌 판정)
"""
import json, math, sys, os
import numpy as np
import cv2
from PIL import Image, ImageDraw, ImageFont
from scipy import ndimage

# ---- 충돌 판정 색 (기존 BMP 규칙) ----------------------------------------
EMPTY, WALL, HILL, LOW, WATER, BRIDGE, DESTR = 0, 1, 2, 3, 4, 5, 6
COLL_COLORS = {
    EMPTY:  (255, 255, 255),
    WALL:   (0, 0, 0),          # 벽 (인공물·나무·바위)
    HILL:   (120, 80, 40),      # 언덕 = 벽 판정 (절벽·해안 바위)
    LOW:    (128, 128, 128),    # 낮은 엄폐물  ※ 저장소 규칙의 회색 값과 맞출 것
    WATER:  (40, 150, 220),     # 강 = 낮은 엄폐물 판정 (바다·호수)
    BRIDGE: (200, 160, 100),    # 다리 = 빈 칸
}
BLOCKING = (WALL, HILL, LOW, WATER, DESTR)

# ---- 바닥 재질 ---------------------------------------------------------
GROUND = ["sea", "sand", "grass", "dirt", "paved", "base_floor", "cliff", "lake", "plateau_grass", "bridge_deck"]
G = {n: i for i, n in enumerate(GROUND)}
GROUND_COLORS = {
    "sea": (28, 98, 168), "sand": (226, 204, 150), "grass": (122, 170, 82), "dirt": (204, 172, 116),
    "paved": (120, 122, 128), "base_floor": (150, 156, 170), "cliff": (128, 116, 104), "lake": (44, 124, 196),
    "plateau_grass": (142, 186, 96), "bridge_deck": (150, 140, 128),
}

W = H = 0


def grid(meta):
    global W, H
    W, H = meta["width"], meta["height"]
    xs = np.arange(W) + 0.5
    zs = H - (np.arange(H) + 0.5)
    X, Z = np.meshgrid(xs, zs)
    return X, Z


def mirror_pts(pts):
    return [[960 - p[0] if False else (W - p[0]), p[1]] for p in pts]


def mirrored(items, key_x="x"):
    """x<W/2 항목을 좌우 복제."""
    out = []
    for it in items:
        out.append(it)
        if it.get("full"):
            continue
        if "points" in it:
            xs = [p[0] for p in it["points"]]
            if max(xs) <= W / 2 + 1e-6 and min(xs) < W / 2:
                m = dict(it); m["id"] = it.get("id", "") + "_m"; m["points"] = [[W - p[0], p[1]] for p in it["points"]]
                out.append(m)
        elif "poly" in it:
            m = json.loads(json.dumps(it)); m["id"] = "B" if it["id"] == "A" else it["id"] + "_m"; m["team"] = "B"
            m["poly"] = [[W - p[0], p[1]] for p in it["poly"]]
            m["gates"] = [{"at": [W - g["at"][0], g["at"][1]], "width": g["width"]} for g in it["gates"]]
            for o in m["objects"]:
                o["x"] = W - o["x"]
            out.append(m)
        elif "x0" in it:
            if it["x1"] <= W / 2 + 1e-6:
                m = dict(it); m["id"] = it.get("id", "") + "_m"; m["x0"], m["x1"] = W - it["x1"], W - it["x0"]; out.append(m)
        elif "cx" in it:
            if it["cx"] < W / 2 - 1e-6:
                m = dict(it); m["id"] = it.get("id", "") + "_m"; m["cx"] = W - it["cx"]; out.append(m)
        elif key_x in it and it[key_x] < W / 2 - 1e-6:
            m = dict(it); m[key_x] = W - it[key_x]
            if "id" in it: m["id"] = it["id"] + "_m"
            out.append(m)
    return out


# ---- 에셋 종류표 (Unity 대응표·에셋 제작 기준) ----------------------------
# fit: uniform = w/기준폭 비율로 균등 확대, xz = 가로(w)·세로(d)를 각각 맞춤, none = 크기 그대로
# rot: free = 아무 각도(자연물), edge = 경계선 방향, axis = 0/90°만
ASSET_INFO = {
    "tree_pine":       ("소나무", 4, 4, 7.0, "uniform", "free", "군락 안·경계 띠. 판정은 군락이 담당"),
    "tree_round":      ("활엽수", 4, 4, 6.0, "uniform", "free", "군락 안·경계 띠"),
    "bush":            ("덤불", 3, 3, 1.4, "uniform", "free", "경계 띠 맨 바깥, 막힌 틈 메움"),
    "tree_clump":      ("나무 무더기(엄폐)", 6, 6, 6.0, "xz", "axis", "공터 엄폐물. 자체 판정(벽)"),
    "rock_small":      ("작은 바위", 4, 4, 2.0, "uniform", "free", "판정 벽"),
    "rock_large":      ("큰 바위", 6, 6, 3.0, "uniform", "free", "판정 벽"),
    "rock_coast":      ("해안 바위", 6, 6, 3.0, "uniform", "free", "화면용. 판정은 해안 절벽 칸"),
    "concrete_wall":   ("콘크리트 담", 4, 1, 2.6, "xz", "edge", "길이 1.5~4m로 늘어남 → 길이 방향으로 늘려도 어색하지 않게"),
    "wall_post":       ("담 기둥", 1, 1, 2.8, "xz", "edge", "직선 경계 꼭짓점"),
    "container":       ("컨테이너 40ft", 12, 2.5, 2.6, "xz", "edge", "직선 경계"),
    "container_short": ("컨테이너 20ft", 6, 2.5, 2.6, "xz", "edge", "직선 경계 남는 길이"),
    "container_stack": ("쌓인 컨테이너", 12, 4, 5.2, "xz", "axis", "공터 엄폐물(벽). 2단"),
    "material_pile":   ("쌓인 자재", 6, 4, 1.2, "xz", "axis", "낮은 엄폐 6×4, 파괴 가능 4×4(hp)"),
    "house_small":     ("작은 집", 8, 8, 4.0, "xz", "axis", "벽"),
    "house_long":      ("긴 집", 12, 8, 4.0, "xz", "axis", "벽"),
    "shed":            ("창고", 6, 6, 3.0, "xz", "axis", "벽"),
    "ruin":            ("폐허", 8, 8, 3.0, "xz", "axis", "벽"),
    "bus_wreck":       ("버스 잔해", 10, 4, 3.0, "xz", "axis", "벽"),
    "car_wreck":       ("차량 잔해", 6, 4, 1.2, "xz", "axis", "도로 낮은 엄폐 (6×4, 8×4)"),
    "barricade":       ("바리케이드", 4, 4, 1.1, "xz", "axis", "도로 낮은 엄폐"),
    "sandbag":         ("모래주머니", 6, 4, 1.0, "xz", "axis", "거점 주변 낮은 엄폐"),
    "crate":           ("나무 상자(파괴)", 4, 4, 1.2, "xz", "axis", "파괴 가능. 부서지면 잔해"),
    "capture_tower":   ("점령 탑", 6, 6, 12.0, "xz", "axis", "거점 중심. 진영 색 표시"),
    "base_tower":      ("본진 탑", 8, 8, 16.0, "xz", "axis", "본진 중심"),
    "base_hq":         ("본진 본부", 16, 12, 5.0, "xz", "axis", "벽"),
    "base_barracks":   ("본진 막사", 18, 10, 4.0, "xz", "axis", "벽"),
    "base_helipad":    ("헬기장", 14, 14, 0.1, "xz", "axis", "바닥 장식, 판정 없음"),
    "weapon_rack":     ("총기 진열대", 6, 2, 1.5, "xz", "axis", "판정 없음"),
    "base_wall":       ("본진 담", 4, 4, 3.0, "xz", "edge", "길이 가변, 두께 4m"),
    "stairs":          ("고지 계단", 8, 6, 5.0, "xz", "edge", "고지 높이(plateau_height)만큼 오름. w=폭, d=깊이"),
    "ramp":            ("고지 경사로", 16, 6, 5.0, "xz", "edge", "도로·다리가 고지로 올라가는 경사"),
    "bridge":          ("다리", 8, 100, 0.6, "xz", "edge", "w=폭, d=길이. 길이 방향으로 늘어남(타일 권장)"),
}


def write_asset_table(out_dir, objects):
    stat = {}
    for o in objects:
        s = stat.setdefault(o["type"], {"count": 0, "sizes": {}, "solid": set()})
        s["count"] += 1
        k = f'{o["w"]:g}x{o["d"]:g}' if o["type"] not in ("concrete_wall", "base_wall", "bridge") else "가변"
        s["sizes"][k] = s["sizes"].get(k, 0) + 1
        s["solid"].add(o.get("solid", "none"))
    rows, js = [], []
    for t in sorted(stat, key=lambda t: (-stat[t]["count"])):
        inf = ASSET_INFO.get(t, (t, 4, 4, 2.0, "xz", "axis", "(정보 없음)"))
        name, rw, rd, hgt, fit, rot, note = inf
        sizes = ", ".join(f"{k}({v})" for k, v in sorted(stat[t]["sizes"].items(), key=lambda kv: -kv[1])[:4])
        solid = "/".join(sorted(stat[t]["solid"]))
        rows.append(f"| `{t}` | {name} | {stat[t]['count']} | {rw:g}×{rd:g} | {hgt:g} | {fit} | {rot} | {solid} | {sizes} | {note} |")
        js.append({"type": t, "name": name, "count": stat[t]["count"], "ref_w": rw, "ref_d": rd, "height": hgt,
                   "fit": fit, "rot": rot, "solid": sorted(stat[t]["solid"]), "note": note})
    md = ["# v11 맵 에셋 목록 (bake_map.py가 자동 생성)", "",
          "- 좌표·크기 단위는 m. **피벗 = 바닥 중앙**, 앞(로컬 +X) = 오브젝트의 w(가로) 방향.",
          "- `rot`(objects.json)은 Unity Y 회전(도). 로컬 X가 월드 (cos rot, −sin rot) 방향을 향한다.",
          "- 기준 크기(ref)로 모델을 만들면 임포터가 `fit` 규칙으로 실제 w×d에 맞춘다.",
          "- 판정(solid)은 서버 BMP가 정한다. `grove`/`none`은 화면용(판정 없음 또는 군락·지형이 대신 막음).", "",
          "| type | 이름 | 개수 | 기준 w×d | 높이 | fit | 회전 | 판정 | 쓰인 크기(개수) | 비고 |",
          "|---|---|---|---|---|---|---|---|---|---|"] + rows + ["",
          "## 바닥 재질 (ground.png 값)", "",
          "| 값 | 재질 |", "|---|---|"] + [f"| {i} | `{n}` |" for i, n in enumerate(GROUND)]
    with open(os.path.join(out_dir, "ASSETS.md"), "w", encoding="utf-8") as fp:
        fp.write("\n".join(md) + "\n")
    with open(os.path.join(out_dir, "asset_types.json"), "w", encoding="utf-8") as fp:
        json.dump({"ground_materials": GROUND, "types": js}, fp, ensure_ascii=False, indent=1)

# ---- 도형 래스터 ------------------------------------------------------
def seg_dist(X, Z, pts):
    d = np.full(X.shape, np.inf)
    for (x0, z0), (x1, z1) in zip(pts[:-1], pts[1:]):
        vx, vz = x1 - x0, z1 - z0
        L2 = vx * vx + vz * vz
        t = np.clip(((X - x0) * vx + (Z - z0) * vz) / L2, 0, 1)
        d = np.minimum(d, np.hypot(X - (x0 + t * vx), Z - (z0 + t * vz)))
    return d


def shape_mask(X, Z, s):
    if s["shape"] == "ellipse":
        return ((X - s["cx"]) / s["rx"]) ** 2 + ((Z - s["cz"]) / s["rz"]) ** 2 <= 1
    if s["shape"] == "circle":
        return np.hypot(X - s["cx"], Z - s["cz"]) <= s["r"]
    if s["shape"] == "poly":
        return poly_mask(X, Z, s["points"])
    if s["shape"] == "rect":
        return (X >= s["x0"]) & (X < s["x1"]) & (Z >= s["z0"]) & (Z < s["z1"])
    raise ValueError(s["shape"])


def poly_mask(X, Z, poly):
    img = Image.new("L", (W, H), 0)
    ImageDraw.Draw(img).polygon([(p[0], H - p[1]) for p in poly], fill=1)
    return np.array(img, bool)


def rect_mask(X, Z, cx, cz, w, d):
    return (np.abs(X - cx) < w / 2) & (np.abs(Z - cz) < d / 2)


def value_noise(shape, freq, rng):
    """부드러운 0~1 노이즈 (격자 값 + 3차 보간)."""
    h, w = shape
    gh, gw = int(freq * h / max(h, w)) + 3, freq + 3
    g = rng.random((gh, gw))
    return np.clip(ndimage.zoom(g, (h / (gh - 2), w / (gw - 2)), order=3)[:h, :w], 0, 1)


def angle_noise(theta, freq, rng):
    """좌우 대칭 각도 노이즈: theta는 |dx| 기준 각도(−90~90)."""
    k = np.arange(1, freq + 1)
    a = rng.normal(size=freq) / k
    p = rng.random(freq) * 2 * np.pi
    v = sum(a[i] * np.sin(k[i] * theta * 2 + p[i]) for i in range(freq))
    return v / (np.abs(a).sum() + 1e-9)


# ---- 굽기 ------------------------------------------------------------
def bake(src, out_dir):
    meta = src["meta"]
    X, Z = grid(meta)
    rng = np.random.default_rng(meta["seed"])
    half = X < W / 2  # 노이즈 기반 결과는 왼쪽에서 만들고 오른쪽에 복제

    coll = np.full((H, W), EMPTY, np.uint8)
    ground = np.full((H, W), G["grass"], np.uint8)
    height = np.zeros((H, W), np.float32)
    objects = []
    warnings = []

    # 1) 섬 윤곽 + 해안
    isl = src["island"]
    land = poly_mask(X, Z, isl["points"])
    dist_in = ndimage.distance_transform_edt(land)
    coast_rock = np.zeros((H, W), bool)
    for c_ in src.get("coast_rocks", []):
        coast_rock |= poly_mask(X, Z, c_["points"])
    coast_rock &= land
    ground[land] = G["dirt"]   # 군락 밖 빈 땅 = 흙길·공터
    ground[~land] = G["sea"]; coll[~land] = WATER
    sand = land & (dist_in <= isl["sand_width"]) & ~coast_rock
    ground[sand] = G["sand"]
    ground[coast_rock] = G["cliff"]; coll[coast_rock] = HILL

    # 2) 호수·연못, 그 위에 육지 패치
    water_items = mirrored(src["water"] + src.get("water_extra", []))
    lake = np.zeros((H, W), bool)
    for w in water_items:
        lake |= shape_mask(X, Z, w)
    for l in mirrored(src["land"]):
        lake &= ~shape_mask(X, Z, l)
    ground[lake] = G["lake"]; coll[lake] = WATER
    shore = ndimage.binary_dilation(lake, iterations=3) & ~lake & land & ~coast_rock
    ground[shore] = G["sand"]

    # 3) 고지 (절벽 고리만 벽, 위는 빈 칸)
    cliff_all = np.zeros((H, W), bool)
    for p in mirrored(src["plateaus"]):
        e = ((X - p["cx"]) / p["rx"]) ** 2 + ((Z - p["cz"]) / p["rz"]) ** 2
        inner = ((X - p["cx"]) / (p["rx"] - p["ring"])) ** 2 + ((Z - p["cz"]) / (p["rz"] - p["ring"])) ** 2
        top = inner <= 1
        ring = (e <= 1) & ~top
        ground[e <= 1] = G["plateau_grass"]; height[e <= 1] = 1.0
        coll[e <= 1] = EMPTY
        for o in p["openings"]:
            a = math.radians(o["angle"])
            bx, bz = p["cx"] + p["rx"] * math.cos(a), p["cz"] + p["rz"] * math.sin(a)
            ux, uz = bx - p["cx"], bz - p["cz"]; L = math.hypot(ux, uz); ux, uz = ux / L, uz / L
            ddx, ddz = X - p["cx"], Z - p["cz"]
            perp = np.abs(ddx * uz - ddz * ux)
            gap = ring & (perp < o["width"] / 2) & (ddx * ux + ddz * uz > 0)
            ring &= ~gap
            # 경사로·계단 부분은 높이를 0.5로 (화면용)
            height[gap] = 0.5
            objects.append({"type": "stairs" if o["kind"] == "stairs" else "ramp",
                            "x": round(bx, 2), "z": round(bz, 2), "rot": round((90 - o["angle"]) % 360, 1),
                            "w": o["width"], "d": p["ring"] + 2, "solid": "none"})
        ground[ring] = G["cliff"]; coll[ring] = HILL
        cliff_all |= ring

    # 4) 도로·흙길
    road_d = np.full((H, W), np.inf); path_d = np.full((H, W), np.inf)
    for r in mirrored(src["roads"]):
        d = seg_dist(X, Z, r["points"])
        m = (d <= r["width"] / 2) & ~lake & land
        ground[m & (ground != G["plateau_grass"]) | (m & (r["material"] == "paved"))] = G[r["material"]]
        coll[m & (coll == HILL) & ~cliff_all] = EMPTY  # 길이 해안 바위를 지나면 틈을 낸다
        if r["material"] == "paved": road_d = np.minimum(road_d, d - r["width"] / 2)
        else: path_d = np.minimum(path_d, d - r["width"] / 2)

    # 5) 다리 (물 위 빈 칸)
    def extend_to_land(p0, p1):
        """p0 쪽 끝이 물 위면 p1→p0 방향으로 땅 2m 안까지 늘린다."""
        dx, dz = p0[0] - p1[0], p0[1] - p1[1]; L = math.hypot(dx, dz); ux, uz = dx / L, dz / L
        x, z = p0
        for _ in range(80):
            j, i = int(H - z), int(x)
            if not (0 <= j < H and 0 <= i < W): break
            if not lake[j, i]:
                return [x + ux * 2, z + uz * 2]
            x, z = x + ux * 0.5, z + uz * 0.5
        return list(p0)
    bridge_any = np.zeros((H, W), bool)
    for b in mirrored(src["bridges"]):
        b = dict(b); pts_b = [list(p) for p in b["points"]]
        pts_b[0] = extend_to_land(pts_b[0], pts_b[1]); pts_b[-1] = extend_to_land(pts_b[-1], pts_b[-2])
        b["points"] = pts_b
        d = seg_dist(X, Z, b["points"])
        m = d <= b["width"] / 2
        ground[m & lake] = G["bridge_deck"]; coll[m & lake] = BRIDGE
        bridge_any |= ndimage.binary_dilation(m, iterations=6)
        (x0, z0), (x1, z1) = b["points"][0], b["points"][-1]
        objects.append({"type": "bridge", "x": round((x0 + x1) / 2, 2), "z": round((z0 + z1) / 2, 2),
                        "rot": round(math.degrees(math.atan2(x1 - x0, z1 - z0)) % 360, 1),
                        "w": b["width"], "d": round(math.hypot(x1 - x0, z1 - z0), 2), "solid": "none"})
        road_d = np.minimum(road_d, d - b["width"] / 2)

    # 5b) 꼭 열어 둘 통로 (군락이 덮지 못함)
    corridor = np.zeros((H, W), bool)
    for c_ in mirrored(src.get("corridors", [])):
        dd = seg_dist(X, Z, c_["points"])
        corridor |= (dd <= c_["width"] / 2) & land & ~lake
    ground[corridor & ~cliff_all & (height == 0) & ~np.isin(ground, [G["paved"], G["base_floor"]])] = G["dirt"]
    coll[corridor & (coll == HILL) & ~cliff_all] = EMPTY

    # 6) 본진
    base_mask = np.zeros((H, W), bool)
    placed = []  # (type, cx, cz, w, d, solid)
    for b in mirrored(src["bases"]):
        inside = poly_mask(X, Z, b["poly"])
        shrunk = ndimage.binary_erosion(inside, iterations=b["wall"])
        wall = inside & ~shrunk
        for g in b["gates"]:
            wall &= np.hypot(X - g["at"][0], Z - g["at"][1]) > g["width"] / 2
        ground[inside] = G["base_floor"]; coll[inside] = EMPTY; coll[wall] = WALL
        base_mask |= inside
        # 담 모습: 다각형 변을 4m 조각으로, 문 자리는 비운다 (판정 두께 = wall)
        poly_b = b["poly"]; th = b["wall"]
        cxb = sum(p_[0] for p_ in poly_b) / len(poly_b); czb = sum(p_[1] for p_ in poly_b) / len(poly_b)
        for k in range(len(poly_b)):
            (x0, z0), (x1, z1) = poly_b[k], poly_b[(k + 1) % len(poly_b)]
            L = math.hypot(x1 - x0, z1 - z0); ux, uz = (x1 - x0) / L, (z1 - z0) / L
            nx, nz = -uz, ux
            if (cxb - x0) * nx + (cz_ := czb - z0) * nz < 0: nx, nz = -nx, -nz
            rot = math.degrees(math.atan2(-uz, ux))
            nseg = max(1, round(L / 4)); sl = L / nseg
            for q in range(nseg):
                mx_, mz_ = x0 + ux * sl * (q + 0.5), z0 + uz * sl * (q + 0.5)
                if any(math.hypot(mx_ - g["at"][0], mz_ - g["at"][1]) < g["width"] / 2 for g in b["gates"]): continue
                objects.append({"type": "base_wall", "x": round(mx_ + nx * th / 2, 2), "z": round(mz_ + nz * th / 2, 2),
                                "rot": round(rot % 360, 1), "w": round(sl, 2), "d": th, "solid": "wall", "base": b["id"]})
        for o in b["objects"]:
            placed.append(dict(o, base=b["id"]))

    # 7) 거점 (탑 + 엄폐물)
    pd = src["point_defaults"]
    pts_out = []
    for p in mirrored(src["points"]):
        team = p["owner"]
        if p["x"] > W / 2 + 1e-6 and team == "A": team = "B"
        lbl = p["label"]
        if p["id"].endswith("_m"):
            base_id = p["id"][:-2]
            mirror_name = {"A": "B", "N1": "N3", "M1": "M3", "S1": "S5", "S2": "S4"}[base_id]
            lbl = {"A": "B 본진", "N1": "북3", "M1": "중3", "S1": "남5", "S2": "남4"}[base_id]
            p = dict(p, id=mirror_name)
        sp = p.get("spawns") or [[p["x"], p["z"]]]
        if p["x"] > W / 2 + 1e-6 and p.get("spawns"):
            sp = [[W - s_[0], s_[1]] for s_ in p["spawns"]]
        pts_out.append({"id": p["id"], "label": lbl, "x": p["x"], "z": p["z"], "owner": team,
                        "base": p.get("tower") == "base_tower", "spawns": sp})
        if p.get("tower") == "base_tower":
            placed.append({"type": "base_tower", "x": p["x"], "z": p["z"], "w": 8, "d": 8})
            continue
        ts = pd["tower_size"]
        placed.append({"type": pd["tower"], "x": p["x"], "z": p["z"], "w": ts, "d": ts})
        lc, cr = pd["low_cover"], pd["crate"]
        for a in lc["angles"]:
            ar = math.radians(a)
            placed.append({"type": lc["type"], "x": p["x"] + lc["dist"] * math.cos(ar), "z": p["z"] + lc["dist"] * math.sin(ar),
                           "w": lc["w"], "d": lc["d"], "solid": "low", "optional": True})
        for a in cr["angles"]:
            ar = math.radians(a)
            placed.append({"type": cr["type"], "x": p["x"] + cr["dist"] * math.cos(ar), "z": p["z"] + cr["dist"] * math.sin(ar),
                           "w": cr["w"], "d": cr["d"], "solid": "destructible", "hp": cr["hp"], "optional": True})
    for o in mirrored(src["objects"]):
        placed.append(o)

    # 오브젝트 배치 검사: 물·절벽·길 위면 건너뜀 (거점 엄폐물은 길이면 건너뜀)
    obj_mask = np.zeros((H, W), bool)
    for o in placed:
        o["x"], o["z"] = round(o["x"]), round(o["z"])  # 1m 격자에 맞춤
        m = rect_mask(X, Z, o["x"], o["z"], o["w"], o["d"])
        solid = o.get("solid", True)
        bad = (m & (lake | cliff_all | ~land)).any()
        on_road = solid is not False and (m & (road_d <= 0.5)).any() and "base" not in o
        if o["type"] in ("capture_tower", "base_tower"): on_road = False
        if bad:
            warnings.append(f"skip {o['type']} ({o['x']},{o['z']}): 물/절벽 위"); continue
        if on_road and o.get("optional"):  # 거점 기본 엄폐물만 길이면 건너뜀. 직접 둔 것은 길 위 허용
            warnings.append(f"skip {o['type']} ({o['x']},{o['z']}): 길 위"); continue
        if solid is True: coll[m] = WALL
        elif solid == "low": coll[m] = LOW
        elif solid == "destructible": coll[m] = DESTR
        obj_mask |= m
        rec = {"type": o["type"], "x": o["x"], "z": o["z"], "rot": 0, "w": o["w"], "d": o["d"],
               "solid": {True: "wall", False: "none", "low": "low", "destructible": "destructible"}[solid]}
        if solid == "destructible": rec["hp"] = o["hp"]
        if "base" in o: rec["base"] = o["base"]
        objects.append(rec)

    # 8) 군락 = 이동 불가 구역. 경계를 콘크리트 담·컨테이너로 두르고 안은 나무로 채운다(화면용).
    #    바위 군락은 그대로 개별 바위(벽)로 둔다. 왼쪽 절반에서 만들고 복제.
    f = src["forest"]; gc = src["grove_fence"]
    def union(items):
        m = np.zeros((H, W), bool)
        for it in items: m |= shape_mask(X, Z, it)
        return m
    grove_raw = union(src.get("groves", []))
    rockc = union(src.get("rock_clusters", [])) & land & ~lake & ~coast_rock & ~base_mask
    clear = np.zeros((H, W), bool)
    for p in pts_out:
        clear |= np.hypot(X - p["x"], Z - p["z"]) <= pd["clear_radius"]
    forbid = (~land | coast_rock | base_mask | clear | corridor
              | (road_d <= f["margin_road"])
              | ndimage.binary_dilation(lake, iterations=f["margin_water"])
              | ndimage.binary_dilation(cliff_all, iterations=f["margin_cliff"])
              | ndimage.binary_dilation(obj_mask, iterations=f["margin_object"]))
    for o in objects:
        if o["type"] in ("stairs", "ramp"):
            forbid |= np.hypot(X - o["x"], Z - o["z"]) <= 10

    # 군락 영역 정리 → 직선 다각형으로 단순화 (담·컨테이너가 곧게 서도록)
    g = grove_raw & ~forbid
    g = ndimage.binary_opening(g, structure=np.ones((gc["min_width"], gc["min_width"])))
    # 좁은 틈 메우기: 군락끼리, 또는 군락과 물·절벽·해안 사이가 gap_close m 미만이면 막아 버린다
    other_block = lake | cliff_all | coast_rock | ~land
    keep_open = base_mask | clear | corridor | (road_d <= f["margin_road"]) | ndimage.binary_dilation(obj_mask, iterations=f["margin_object"])
    for o in objects:
        if o["type"] in ("stairs", "ramp"):
            keep_open |= np.hypot(X - o["x"], Z - o["z"]) <= 10
    k = gc["gap_close"]
    comb = ndimage.binary_closing(g | other_block, structure=np.ones((k, k)))
    g = (g | (comb & ~other_block)) & ~keep_open
    g = ndimage.binary_opening(g, structure=np.ones((gc["min_width"], gc["min_width"])))
    g = ndimage.binary_fill_holes(g)
    forbid = forbid & ~(g & ~keep_open)  # 메운 틈은 금지 구역에서 뺀다
    lab_, n_ = ndimage.label(g)
    if n_:
        ar = ndimage.sum(g, lab_, range(1, n_ + 1))
        g = np.isin(lab_, 1 + np.nonzero(ar >= gc["min_area"])[0])
    hw = W // 2
    gl = np.zeros((H, hw + 1), np.uint8); gl[:, :hw] = g[:, :hw]; gl[:, hw] = g[:, hw - 1]
    cs, _ = cv2.findContours(gl, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_NONE)
    to_w = lambda i, j: (float(i) + 0.5, H - (float(j) + 0.5))
    grove_polys, runs = [], []   # runs: (kind, [(x,z)...])
    len_curve = len_straight = 0.0
    # 1차: 모든 변을 모으고 직선으로 바꿔도 되는 변(거의 곧은 변)을 표시
    contours = []
    elig_len = total_len = 0.0
    for c in cs:
        raw = c[:, 0, :].astype(float)
        n = len(raw)
        if n < 12: continue
        sm = ndimage.gaussian_filter1d(raw, gc["smooth"], axis=0, mode="wrap")
        seam = raw[:, 0] >= hw - 1
        sm[seam] = raw[seam]
        ap = cv2.approxPolyDP(c, gc["simplify"], True)[:, 0, :]
        first = {}
        for k, (i, j) in enumerate(raw.astype(int)): first.setdefault((i, j), k)
        idx = sorted({first[(int(i), int(j))] for i, j in ap})
        if len(idx) < 3: idx = [0, n // 3, 2 * n // 3]
        segs = []
        for a_, b_ in zip(idx, idx[1:] + [idx[0] + n]):
            seg_idx = [k % n for k in range(a_, b_ + 1)]
            seg = sm[seg_idx]
            arc = float(np.hypot(*np.diff(seg, axis=0).T).sum()) if len(seg) > 1 else 0.0
            chord = float(np.hypot(*(raw[b_ % n] - raw[a_ % n])))
            on_seam = bool(seam[seg_idx].all())
            elig = (not on_seam) and chord >= gc["straight_min_len"] and arc <= chord * gc["straight_max_bend"]
            segs.append([a_, b_, seg_idx, arc, on_seam, elig])
            if not on_seam: total_len += arc
            if elig: elig_len += arc
        contours.append((raw, sm, n, segs))
    p_straight = min(1.0, gc["straight_ratio"] * total_len / max(elig_len, 1.0))
    # 2차: 다각형 만들기
    for raw, sm, n, segs in contours:
        poly = []
        for a_, b_, seg_idx, arc, on_seam, elig in segs:
            straight = elig and rng.random() < p_straight
            pts_ = [raw[a_ % n], raw[b_ % n]] if straight else list(sm[seg_idx])
            wpts = [to_w(i, j) for i, j in pts_]
            poly.extend(wpts[:-1])
            if not on_seam:
                runs.append(("straight" if straight else "curve", wpts))
                if straight: len_straight += arc
                else: len_curve += arc
        if len(poly) >= 3: grove_polys.append(poly)
    grove = np.zeros((H, W), bool)
    for poly in grove_polys:
        grove |= poly_mask(X, Z, [list(p) for p in poly])
    grove |= g & (X >= hw - 4)  # 가운데 이음매는 원래 모양 유지
    grove[:, hw:] = grove[:, :hw][:, ::-1]
    grove &= ~keep_open & ~(lake | cliff_all | coast_rock | ~land)
    grove = ndimage.binary_opening(grove, structure=np.ones((4, 4)))
    coll[grove] = WALL
    ground[grove & (height == 0)] = G["grass"]
    ground[grove & (height > 0)] = G["plateau_grass"]
    tot = len_curve + len_straight
    warnings.append(f"군락 경계: 곡선 {len_curve:.0f}m ({100 * len_curve / max(tot, 1):.0f}%), 직선 {len_straight:.0f}m")

    # 경계 오브젝트: 곡선 = 빽빽한 나무 띠, 직선 = 콘크리트 담·컨테이너
    fence = []
    types, tw = zip(*f["tree_types"]); sizes, sw = zip(*f["tree_sizes"])
    tw = np.array(tw) / sum(tw); sw = np.array(sw) / sum(sw)
    def inside_g(x, z):
        j, i = int(H - z), int(x)
        return 0 <= j < H and 0 <= i < W and grove[j, i]
    def put(t, cx, cz, w_, d_, rot, var):
        if not inside_g(cx, cz): return
        fence.append({"type": t, "x": round(cx, 2), "z": round(cz, 2), "rot": round(rot % 360, 1),
                      "w": round(w_, 2), "d": d_, "solid": "grove", "variant": var})
    def inward(x0, z0, x1, z1):
        dx, dz = x1 - x0, z1 - z0; L = math.hypot(dx, dz) or 1.0
        ux, uz = dx / L, dz / L; nx, nz = -uz, ux
        if not inside_g((x0 + x1) / 2 + nx * 2, (z0 + z1) / 2 + nz * 2): nx, nz = -nx, -nz
        return ux, uz, nx, nz, L
    tb = gc["tree_band"]
    for kind, wpts in runs:
        if kind == "curve":
            # 곡선을 일정 간격으로 다시 찍고, 세 줄(덤불 · 나무 · 엇갈린 큰 나무)로 채운다
            P = np.array(wpts); seg = np.hypot(*np.diff(P, axis=0).T); cum = np.concatenate([[0], np.cumsum(seg)])
            if cum[-1] < 1: continue
            for k, s_ in enumerate(np.arange(0, cum[-1], tb["step"])):
                q = np.searchsorted(cum, s_, side="right") - 1; q = min(q, len(P) - 2)
                tt = (s_ - cum[q]) / max(seg[q], 1e-6)
                x, z = P[q] + (P[q + 1] - P[q]) * tt
                ux, uz, nx, nz, _ = inward(*P[q], *P[q + 1])
                var = int(rng.integers(0, 1 << 16))
                put("bush", x + nx * tb["bush_in"], z + nz * tb["bush_in"], tb["bush_size"], tb["bush_size"], rng.uniform(0, 360), var)
                tt_ = types[rng.choice(len(types), p=tw)]; sz = [4, 6][rng.integers(2)]
                put(tt_, x + nx * tb["row1_in"], z + nz * tb["row1_in"], sz, sz, rng.uniform(0, 360), var)
                if k % 2 == 0:
                    sx, sz2 = x + ux * tb["step"] / 2, z + uz * tb["step"] / 2
                    tt_ = types[rng.choice(len(types), p=tw)]
                    put(tt_, sx + nx * tb["row2_in"], sz2 + nz * tb["row2_in"], 6, 6, rng.uniform(0, 360), var ^ 1)
        else:
            (x0, z0), (x1, z1) = wpts[0], wpts[-1]
            ux, uz, nx, nz, L = inward(x0, z0, x1, z1)
            rot = math.degrees(math.atan2(-uz, ux))
            use_cont = rng.random() < gc["container_ratio"] and L >= gc["container_len"] * 0.75
            t = 0.0
            while L - t > 0.3:
                rest = L - t
                if use_cont and rest >= gc["container_len"] * 0.75:
                    ln = min(gc["container_len"], rest); typ = "container"
                    if ln < gc["container_len"]: typ, ln = "container_short", min(rest, gc["container_len"] / 2)
                else:
                    ln = min(gc["wall_len"], rest); typ = "concrete_wall"
                    if rest - ln < 1.5: ln = rest
                th = gc["container_thick"] if typ.startswith("container") else gc["wall_thick"]
                put(typ, x0 + ux * (t + ln / 2) + nx * (th / 2 + 0.2), z0 + uz * (t + ln / 2) + nz * (th / 2 + 0.2),
                    ln, th, rot, int(rng.integers(0, 1 << 16)))
                t += ln
            for (px, pz) in (wpts[0], wpts[-1]):
                put("wall_post", px + nx * 0.7, pz + nz * 0.7, 1.0, 1.0, rot, 0)
    for o in fence:
        objects.append(o)
        m = dict(o); m["x"] = round(W - o["x"], 2); m["rot"] = round((180 - o["rot"]) % 360, 1)
        if o["type"] in ("bush",) or o["type"].startswith("tree"): m["rot"] = round((360 - o["rot"]) % 360, 1)
        objects.append(m)

    # 군락 안 나무 (화면용, 판정은 군락이 이미 벽)
    types, tw = zip(*f["tree_types"]); sizes, sw = zip(*f["tree_sizes"])
    tw = np.array(tw) / sum(tw); sw = np.array(sw) / sum(sw)
    inner = ndimage.binary_erosion(grove, iterations=gc["inner_margin"])
    sp = f["spacing"]
    for gz in np.arange(sp / 2, H, sp):
        for gx in np.arange(sp / 2, hw, sp):
            x = gx + rng.uniform(-sp * 0.35, sp * 0.35); z = gz + rng.uniform(-sp * 0.35, sp * 0.35)
            j, i = int(H - z), int(x)
            if not (0 <= j < H and 0 <= i < hw) or not inner[j, i]: continue
            if rng.random() > f["core_prob"]: continue
            t = types[rng.choice(len(types), p=tw)]; s = sizes[rng.choice(len(sizes), p=sw)]
            rot = float(rng.uniform(0, 360)); var = int(rng.integers(0, 1 << 16))
            for xx, rr2 in ((round(x, 1), rot), (round(W - x, 1), (360 - rot) % 360)):
                objects.append({"type": t, "x": xx, "z": round(z, 1), "rot": round(rr2, 1), "w": s, "d": s,
                                "solid": "grove", "variant": var})

    # 바위 군락 (개별 바위 = 벽)
    occ = grove.copy()
    placed_nat = []
    sp = f["rock_spacing"]
    for gz in np.arange(sp / 2, H, sp):
        for gx in np.arange(sp / 2, hw, sp):
            x = round(gx + rng.uniform(-1.5, 1.5)); z = round(gz + rng.uniform(-1.5, 1.5))
            j, i = int(H - z), int(x)
            if not (0 <= j < H and 0 <= i < W) or not rockc[j, i]: continue
            t, s = f["rock_types"][rng.integers(len(f["rock_types"]))]
            if x - s / 2 < 0 or x + s / 2 > hw - 1 or z - s / 2 < 0 or z + s / 2 > H: continue
            j0, j1 = int(H - (z + s / 2)), int(H - (z - s / 2)); i0, i1 = int(x - s / 2), int(x + s / 2)
            if forbid[j0:j1, i0:i1].any() or occ[max(j0 - 1, 0):j1 + 1, max(i0 - 1, 0):i1 + 1].any(): continue
            occ[j0:j1, i0:i1] = True
            placed_nat.append((t, x, z, s, float(rng.uniform(0, 360)), int(rng.integers(0, 1 << 16))))
    for t, x, z, s, rot, var in placed_nat:
        for xx, rr2 in ((x, rot), (W - x, (360 - rot) % 360)):
            coll[rect_mask(X, Z, xx, z, s, s)] = WALL
            objects.append({"type": t, "x": xx, "z": z, "rot": round(rr2, 1), "w": s, "d": s, "solid": "wall", "variant": var})

    # 9) 해안 바위 오브젝트 (화면용, 판정은 이미 HILL)
    edge = coast_rock & half
    ys, xs = np.nonzero(edge)
    order = rng.permutation(len(xs))
    taken = np.zeros((H, W), bool)
    for k in order:
        j, i = ys[k], xs[k]
        if taken[max(j-4,0):j+5, max(i-4,0):i+5].any(): continue
        taken[j, i] = True
        x, z = i + 0.5, H - (j + 0.5); var = int(rng.integers(0, 1 << 16)); rot = float(rng.uniform(0, 360))
        for xx, rr2 in ((x, rot), (W - x, (360 - rot) % 360)):
            objects.append({"type": "rock_coast", "x": round(xx, 1), "z": round(z, 1), "rot": round(rr2, 1),
                            "w": 6, "d": 6, "solid": "none", "variant": var})

    # 8b) 엄폐물: 도로 = 바리케이드·차량 잔해, 공터·우회로 = 컨테이너·쌓인 자재·나무 무더기 (왼쪽에서 만들고 복제)
    cv = src["cover"]
    hw = W // 2
    blocking_now = lambda: np.isin(coll, BLOCKING)
    gates = [g_["at"] for b_ in mirrored(src["bases"]) for g_ in b_["gates"]]
    towers = [(p_["x"], p_["z"]) for p_ in pts_out]
    def near_any(x, z, pts_, r): return any(math.hypot(x - a_, z - b_) < r for a_, b_ in pts_)
    def free_rect(x, z, w_, d_, pad):
        m = rect_mask(X, Z, x, z, w_ + 2 * pad, d_ + 2 * pad)
        return not (m & (blocking_now() | base_mask | ~land)).any()
    def place(t, x, z, w_, d_, solid, hp=None):
        m = rect_mask(X, Z, x, z, w_, d_)
        rec = {"type": t, "x": x, "z": z, "rot": 0 if w_ >= d_ else 90, "w": max(w_, d_), "d": min(w_, d_), "solid": solid,
               "variant": int(rng.integers(0, 1 << 16))}
        if hp: rec["hp"] = hp
        rec2 = dict(rec); rec2["x"] = W - x
        code = {"wall": WALL, "low": LOW, "destructible": DESTR}[solid]
        coll[m] = code; coll[rect_mask(X, Z, W - x, z, w_, d_)] = code
        objects.extend([rec, rec2])
    def connected_ok():
        free = np.isin(coll, (EMPTY, BRIDGE)); f4 = ndimage.binary_opening(free, structure=np.ones((4, 4)))
        lab4, _ = ndimage.label(f4)
        ids = set()
        for p_ in pts_out:
            got = None
            for dx_, dz_ in ((10, 0), (-10, 0), (0, 10), (0, -10), (14, 0), (-14, 0)):
                j, i = int(H - p_["z"] - dz_), int(p_["x"] + dx_)
                if 0 <= j < H and 0 <= i < W and lab4[j, i]: got = lab4[j, i]; break
            ids.add(got)
        return len(ids) == 1 and None not in ids
    n_road = n_open = 0
    # 도로
    rc_ = cv["road"]
    for r in src["roads"]:
        if r["material"] != "paved": continue
        P_ = np.array(r["points"], float); seg = np.hypot(*np.diff(P_, axis=0).T); cum = np.concatenate([[0], np.cumsum(seg)])
        k = 0
        for s_ in np.arange(rc_["start"], cum[-1] - 5, rc_["spacing"]):
            q = min(np.searchsorted(cum, s_, side="right") - 1, len(P_) - 2)
            x, z = P_[q] + (P_[q + 1] - P_[q]) * ((s_ - cum[q]) / seg[q])
            side = 1 if k % 2 == 0 else -1; k += 1
            off = r["width"] / 2 - rc_["edge_gap"]
            if x >= hw - 6 or near_any(x, z, gates, 14) or near_any(x, z, towers, 8): continue
            t, w_, d_ = rc_["kinds"][k % len(rc_["kinds"])]
            xx, zz = round(x), round(z + side * (off - d_ / 2))
            if not free_rect(xx, zz, w_, d_, 0): continue
            place(t, xx, zz, w_, d_, "low"); n_road += 1
            if not connected_ok():
                objects[-2:] = []; coll[rect_mask(X, Z, xx, zz, w_, d_)] = EMPTY; coll[rect_mask(X, Z, W - xx, zz, w_, d_)] = EMPTY; n_road -= 1
    # 공터·우회로
    oc = cv["open"]
    blk = blocking_now() | ~land | base_mask
    dt_open = ndimage.distance_transform_edt(~blk)
    cand = (dt_open >= oc["min_clear"]) & (X < hw - 8) & ~(road_d <= 3) & ~corridor & ~bridge_any
    for p_ in pts_out: cand &= np.hypot(X - p_["x"], Z - p_["z"]) > 9
    js, is_ = np.nonzero(cand)
    order = rng.permutation(len(js))
    taken = []
    kinds = oc["kinds"]; kw = np.array([k_[4] for k_ in kinds], float); kw /= kw.sum()
    for o_ in order:
        x, z = int(is_[o_]) + 0.5, H - (int(js[o_]) + 0.5)
        x, z = round(x), round(z)
        if near_any(x, z, taken, oc["spacing"]): continue
        t, w_, d_, solid, _ = kinds[rng.choice(len(kinds), p=kw)]
        opts = [(w_, d_), (d_, w_)]; rng.shuffle(opts)
        ok = False
        for ww, dd in opts:
            if free_rect(x, z, ww, dd, oc["pad"]):
                place(t, x, z, ww, dd, solid, oc.get("hp") if solid == "destructible" else None)
                if connected_ok(): ok = True; break
                objects[-2:] = []; coll[rect_mask(X, Z, x, z, ww, dd)] = EMPTY; coll[rect_mask(X, Z, W - x, z, ww, dd)] = EMPTY
        if ok:
            taken.append((x, z)); n_open += 1
    warnings.append(f"엄폐물: 도로 {n_road * 2}개, 공터·우회로 {n_open * 2}개")

    # 10) 좌우 대칭 강제 (래스터 반올림 차이 제거) 후 확인
    hw = W // 2
    for arr in (coll, ground, height):
        arr[:, hw:] = arr[:, :hw][:, ::-1]
    asym = (coll != coll[:, ::-1]).sum()
    if asym: warnings.append(f"충돌 판정 비대칭 픽셀 {asym}개")

    # 11·12) 4×4 보정과 막힌 틈 메우기를 번갈아 (메우기가 새 얇은 칸을, 보정이 새 틈을 만들 수 있다)
    def is_nat(o): return o["type"].startswith(("tree", "rock", "bush"))
    art = np.zeros((H, W), bool)
    for o in objects:
        if o.get("solid") in ("wall", "low", "destructible") and not is_nat(o):
            art |= rect_mask(X, Z, o["x"], o["z"], o["w"], o["d"])
    art_near = ndimage.binary_dilation(art, iterations=2)
    def fix_thin():
        nonlocal_thin = 0
        # 판정이 같은 묶음(벽·언덕 / 낮은 엄폐·물 / 파괴 가능)별로 4×4 미만 부분을 찾는다
        for grp in ((WALL, HILL), (LOW, WATER), (DESTR,)):
            m = np.isin(coll, grp) & land
            thin = m & ~ndimage.binary_opening(m, structure=np.ones((4, 4)))
            if not thin.any(): continue
            nonlocal_thin += int(thin.sum())
            for c in grp:   # 1차: 빈 칸 쪽으로 두껍게
                t_c = thin & (coll == c)
                if not t_c.any(): continue
                grow = ndimage.binary_dilation(t_c, structure=np.ones((4, 4))) & (coll == EMPTY) & ~(road_d <= 0) & ~corridor & ~base_mask
                coll[grow] = c
                if c == WALL: ground[grow & (height == 0)] = G["grass"]
            m = np.isin(coll, grp) & land
            thin = m & ~ndimage.binary_opening(m, structure=np.ones((4, 4)))
            # 2차: 그래도 얇은 자연 지형(숲 메움·물가 물줄기)은 지운다. 본진 담·인공물·해안 바위는 그대로
            erase = thin & ~art & ~base_mask & np.isin(ground, [G["grass"], G["plateau_grass"], G["lake"], G["dirt"], G["sand"]])
            coll[erase] = EMPTY
            ground[erase & (ground == G["lake"])] = G["sand"]
        coll[:, hw:] = coll[:, :hw][:, ::-1]; ground[:, hw:] = ground[:, :hw][:, ::-1]
        return nonlocal_thin
    thin_total = 0; fill_total = 0; nb = 0
    for it_ in range(5):
        thin_total += fix_thin()
        free = np.isin(coll, (EMPTY, BRIDGE))
        f4 = ndimage.binary_opening(free, structure=np.ones((4, 4)))
        lab4, n4 = ndimage.label(f4)
        sz4 = ndimage.sum(f4, lab4, range(1, n4 + 1))
        main = lab4 == 1 + int(np.argmax(sz4))
        fill = free & ~main & land & np.isin(ground, [G["dirt"], G["sand"], G["grass"], G["plateau_grass"]])
        fill[:, hw:] = fill[:, :hw][:, ::-1]
        if not fill.any(): continue
        coll[fill] = WALL
        ground[fill & (height == 0)] = G["grass"]; ground[fill & (height > 0)] = G["plateau_grass"]
        fill_total += int(fill.sum())
        dist_f = ndimage.distance_transform_edt(fill)
        for j in range(1, H, 3):
            for i in range(1, hw, 3):
                if not fill[j, i] or art_near[j, i]: continue   # 건물·잔해 옆에는 덤불을 심지 않음
                x, z = i + 0.5 + rng.uniform(-1, 1), H - (j + 0.5) + rng.uniform(-1, 1)
                var = int(rng.integers(0, 1 << 16)); rot = float(rng.uniform(0, 360))
                t = "bush" if dist_f[j, i] < 3 else types[rng.choice(len(types), p=tw)]
                s_ = 3 if t == "bush" else 4
                for xx, rr2 in ((x, rot), (W - x, (360 - rot) % 360)):
                    objects.append({"type": t, "x": round(xx, 1), "z": round(z, 1), "rot": round(rr2, 1), "w": s_, "d": s_,
                                    "solid": "grove", "variant": var})
                nb += 1
    thin_total += fix_thin()
    still = 0
    for grp in ((WALL, HILL), (LOW, WATER), (DESTR,)):
        m = np.isin(coll, grp) & land
        still += int((m & ~ndimage.binary_opening(m, structure=np.ones((4, 4)))).sum())
    warnings.append(f"4x4 규칙: 얇은 칸 {thin_total}개 보정, 남은 얇은 칸 {still}개")
    warnings.append(f"막힌 틈·빈 땅 {fill_total}칸을 막음 (덤불·나무 {nb * 2}개)")
    # 판정 있는 인공물과 겹치는 나무·덤불 지우기
    before = len(objects)
    keep = []
    for o in objects:
        if is_nat(o) and o.get("solid") == "grove":
            r_ = max(o["w"], o["d"]) / 2
            j, i = int(H - o["z"]), int(o["x"])
            j0, j1 = max(int(H - o["z"] - r_), 0), min(int(H - o["z"] + r_) + 1, H)
            i0, i1 = max(int(o["x"] - r_), 0), min(int(o["x"] + r_) + 1, W)
            if art[j0:j1, i0:i1].any(): continue
        keep.append(o)
    objects[:] = keep
    warnings.append(f"인공물과 겹친 나무·덤불 {before - len(objects)}개 지움")

    # ---- 출력 ----
    os.makedirs(out_dir, exist_ok=True)
    rgb = np.zeros((H, W, 3), np.uint8)
    for c, col in COLL_COLORS.items():
        rgb[coll == c] = col
    for o in objects:
        if o["solid"] == "destructible":
            hp = o["hp"]; r = int(round(150 + (hp - 10) * (105 / 90)))
            rgb[rect_mask(X, Z, o["x"], o["z"], o["w"], o["d"])] = (r, 0, 0)
    Image.fromarray(rgb).save(os.path.join(out_dir, "obstacles.bmp"))
    Image.fromarray(ground).save(os.path.join(out_dir, "ground.png"))
    Image.fromarray((height * 255).astype(np.uint8)).save(os.path.join(out_dir, "height.png"))
    # Unity용 원시 바이트: W×H, 아래 줄(z=0)부터 (PNG 회색 읽기 방식 차이를 피함)
    ground[::-1].astype(np.uint8).tofile(os.path.join(out_dir, "ground.raw"))
    (height * 255).astype(np.uint8)[::-1].tofile(os.path.join(out_dir, "height.raw"))
    with open(os.path.join(out_dir, "objects.json"), "w", encoding="utf-8") as fp:
        json.dump({"map": meta["name"], "width": W, "height": H, "ground_materials": GROUND,
                   "plateau_height": meta["plateau_height"], "objects": objects}, fp, ensure_ascii=False, indent=0)
    # 바닥 높이 (올라설 수 있는 낮은 엄폐물 윗면, br-mode-design 1.3.1)
    import floor_map
    floor_map.write_floor(out_dir)
    # 거점 연결표 (영토 인접, point_links): 오른쪽 절반은 좌우 복제
    MIRROR_ID = {"A": "B", "N1": "N3", "M1": "M3", "S1": "S5", "S2": "S4"}
    ids = [p_["id"] for p_ in pts_out]
    adj = {i: [] for i in ids}
    for a, b in src.get("point_links", {}).get("links", []):
        for a_, b_ in ((a, b), (MIRROR_ID.get(a, a), MIRROR_ID.get(b, b))):
            if a_ not in adj or b_ not in adj:
                raise SystemExit("point_links: unknown id %s-%s" % (a_, b_))
            if b_ not in adj[a_]: adj[a_].append(b_)
            if a_ not in adj[b_]: adj[b_].append(a_)
    for p_ in pts_out:
        p_["adj"] = adj[p_["id"]]
        if not p_["adj"]: warnings.append("거점 %s: 연결 없음 (point_links)" % p_["id"])
    with open(os.path.join(out_dir, "points.json"), "w", encoding="utf-8") as fp:
        json.dump(pts_out, fp, ensure_ascii=False, indent=1)
    render_preview(out_dir, ground, height, coll, rgb, objects, pts_out, meta)
    write_asset_table(out_dir, objects)
    try:
        import export_war_map
        export_war_map.export(out_dir)
    except Exception as e_:   # 코드 생성 실패는 굽기를 막지 않는다
        warnings.append("export_war_map 실패: %s" % e_)

    counts = {}
    for o in objects: counts[o["type"]] = counts.get(o["type"], 0) + 1
    print("objects:", counts)
    for w_ in warnings: print("warn:", w_)


def render_preview(out_dir, ground, height, coll, coll_rgb, objects, pts, meta):
    S = 2
    pal = np.array([GROUND_COLORS[n] for n in GROUND], np.float32)
    img = pal[ground]
    # 높이 음영: 고지 밝게, 절벽 어둡게
    img = img * (1 + 0.12 * height[..., None])
    grove_px = (coll == WALL) & np.isin(ground, [G["grass"], G["plateau_grass"]])
    img[grove_px] *= 0.72
    img = np.clip(img, 0, 255).astype(np.uint8)
    top = Image.fromarray(img).resize((W * S, H * S), Image.NEAREST)
    d = ImageDraw.Draw(top)
    col = {"tree_pine": (38, 104, 52), "tree_round": (62, 132, 56), "rock_small": (132, 130, 126), "rock_large": (112, 110, 106),
           "rock_coast": None, "house_small": (176, 92, 70), "house_long": (150, 80, 66), "shed": (160, 120, 80),
           "base_hq": (70, 84, 120), "base_barracks": (84, 96, 126), "base_helipad": (96, 100, 110), "weapon_rack": (220, 200, 40),
           "crate": (196, 64, 48), "sandbag": (186, 170, 120), "car_wreck": (110, 70, 60), "barricade": (180, 170, 140),
           "ruin": (130, 110, 100), "bus_wreck": (190, 150, 40), "bush": (84, 140, 60), "container_stack": (60, 110, 170), "material_pile": (190, 150, 90), "tree_clump": (40, 110, 50), "base_wall": (170, 175, 190), "capture_tower": (70, 90, 230), "base_tower": (70, 90, 230), "stairs": (210, 200, 180), "ramp": (190, 180, 160), "bridge": None}
    CONT = [(196, 92, 44), (52, 98, 160), (60, 130, 80), (170, 50, 50), (200, 160, 50)]
    order = sorted(objects, key=lambda o: 0 if o["type"].startswith("tree") else 1)
    for o in order:
        t = o["type"]
        if t.startswith("container"): c = CONT[o.get("variant", 0) % len(CONT)]
        elif t in ("concrete_wall", "wall_post"): c = (205, 205, 200)
        else: c = col.get(t, (255, 0, 255))
        if c is None or t in ("stairs", "ramp"): continue
        if t.startswith("tree") or t.startswith("rock") or t == "bush":
            x0, z0 = (o["x"] - o["w"] / 2) * S, (H - o["z"] - o["d"] / 2) * S
            d.ellipse([x0, z0, x0 + o["w"] * S - 1, z0 + o["d"] * S - 1], fill=c, outline=tuple(int(v * 0.7) for v in c))
            continue
        r = math.radians(o.get("rot", 0))
        ax, az = math.cos(r), -math.sin(r); bx, bz = math.sin(r), math.cos(r)
        hw_, hd_ = o["w"] / 2, o["d"] / 2
        pts_ = []
        for sx, sz in ((-1, -1), (1, -1), (1, 1), (-1, 1)):
            wx = o["x"] + ax * hw_ * sx + bx * hd_ * sz; wz = o["z"] + az * hw_ * sx + bz * hd_ * sz
            pts_.append((wx * S, (H - wz) * S))
        d.polygon(pts_, fill=c, outline=(40, 40, 40))
    for p in pts:
        c = {"A": (60, 110, 255), "B": (230, 60, 60), "neutral": (240, 240, 240)}[p["owner"]]
        cx, cz = p["x"] * S, (H - p["z"]) * S
        d.ellipse([cx - 40, cz - 40, cx + 40, cz + 40], outline=c, width=3)
        d.text((cx + 10, cz - 30), p["id"], fill=(255, 255, 255), stroke_width=2, stroke_fill=(0, 0, 0))
    # 섹터 격자
    for gx in range(0, W + 1, meta["sector"]):
        d.line([(gx * S, 0), (gx * S, H * S)], fill=(255, 255, 255, 60), width=1)
    for gz in range(0, H + 1, meta["sector"]):
        d.line([(0, gz * S), (W * S, gz * S)], fill=(255, 255, 255), width=1)
    bot = Image.fromarray(coll_rgb).resize((W * S, H * S), Image.NEAREST)
    out = Image.new("RGB", (W * S, H * S * 2 + 8), (20, 20, 20))
    out.paste(top, (0, 0)); out.paste(bot, (0, H * S + 8))
    out.save(os.path.join(out_dir, "preview.png"))


if __name__ == "__main__":
    with open(sys.argv[1], encoding="utf-8") as fp:
        src = json.load(fp)
    bake(src, sys.argv[2] if len(sys.argv) > 2 else "out")
