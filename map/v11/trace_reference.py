"""배치도 그림에서 섬 윤곽·호수·숲 군락·바위 군락을 따서 맵 원본(JSON)에 넣는다.

사용: python trace_reference.py 배치도.png island_v11.json
- 그림은 960×480m로 늘려 1픽셀 = 1m로 본다.
- 왼쪽 절반(A 진영)을 기준으로 따고 오른쪽은 좌우 반전 복제한다.
- 결과 도형은 "full": true (이미 좌우 대칭이라 굽기에서 다시 복제하지 않음).
- 본진·도로·다리·고지·거점은 JSON에 직접 적은 값을 그대로 둔다(따지 않음).
"""
import json, sys
import numpy as np
import cv2
from PIL import Image
from scipy import ndimage

W, H = 960, 480


def classify(path):
    im = np.array(Image.open(path).convert("RGB").resize((W, H), Image.LANCZOS)).astype(int)
    im = ndimage.uniform_filter(im, size=(3, 3, 1))
    r, g, b = im[..., 0], im[..., 1], im[..., 2]
    mx, mn = im.max(2), im.min(2)
    water = (b > 140) & (b > r + 50) & (b > g + 10)
    sand = (r > 150) & (r > b + 35) & (g > 115)
    grass = (g > r + 8) & (g > b + 5) & (g >= 118)
    tree = (g >= r) & (g > b - 25) & (g < 125) & ~grass
    gray = (mx - mn < 28) & (mx > 110)
    rock = ~(water | sand | grass | tree)  # 회색 포함 나머지
    return dict(water=water & ~sand, sand=sand & ~water, grass=grass & ~sand & ~water,
                tree=tree & ~sand & ~water & ~grass, gray=gray & ~sand & ~water, rock=rock)


def sym(m):
    m = m.copy(); m[:, W // 2:] = m[:, :W // 2][:, ::-1]; return m


def keep_large(m, min_area):
    lab, n = ndimage.label(m)
    if n == 0: return m
    area = ndimage.sum(m, lab, range(1, n + 1))
    return np.isin(lab, 1 + np.nonzero(area >= min_area)[0])


def polys(m, eps, min_area):
    cs, _ = cv2.findContours(m.astype(np.uint8), cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_NONE)
    out = []
    for c in cs:
        if cv2.contourArea(c) < min_area: continue
        a = cv2.approxPolyDP(c, eps, True)[:, 0, :]
        if len(a) < 3: continue
        out.append([[int(x), int(H - y)] for x, y in a])  # 픽셀 → 월드 (z 위쪽)
    return out


def ellipse_mask(cx, cz, rx, rz):
    xs = np.arange(W) + 0.5; zs = H - (np.arange(H) + 0.5)
    X, Z = np.meshgrid(xs, zs)
    return ((X - cx) / rx) ** 2 + ((Z - cz) / rz) ** 2 <= 1


def main(img, js):
    src = json.load(open(js, encoding="utf-8"))
    c = classify(img)
    S = np.ones((3, 3), bool)

    # 바다 = 가장자리에 닿은 물. 육지 = 나머지 중 가장 큰 덩어리
    lab, _ = ndimage.label(c["water"])
    border = np.unique(np.concatenate([lab[0], lab[-1], lab[:, 0], lab[:, -1]]))
    sea = np.isin(lab, border[border > 0])
    land = ndimage.binary_fill_holes(~sea)
    land = ndimage.binary_opening(ndimage.binary_closing(land, S, 4), S, 4)
    land = keep_large(sym(land), 20000)
    land = ndimage.binary_fill_holes(land)

    # 호수·연못
    lake = c["water"] & land & ~sea
    lake = ndimage.binary_opening(ndimage.binary_closing(lake, S, 3), S, 2)
    lake = keep_large(sym(lake), 150)

    # 직접 정의한 영역(본진·고지·도로)은 군락 대상에서 뺀다
    excl = np.zeros((H, W), bool)
    xs = np.arange(W) + 0.5; zs = H - (np.arange(H) + 0.5); X, Z = np.meshgrid(xs, zs)
    for b in src["bases"]:
        from PIL import ImageDraw
        im = Image.new("L", (W, H), 0)
        ImageDraw.Draw(im).polygon([(p[0], H - p[1]) for p in b["poly"]], fill=1)
        m = np.array(im, bool); excl |= m | m[:, ::-1]
    for p in src["plateaus"]:
        excl |= ellipse_mask(p["cx"], p["cz"], p["rx"] + 2, p["rz"] + 2)
    for r in src["roads"]:
        if r["material"] != "paved": continue
        for (x0, z0), (x1, z1) in zip(r["points"][:-1], r["points"][1:]):
            vx, vz = x1 - x0, z1 - z0; L2 = vx * vx + vz * vz
            t = np.clip(((X - x0) * vx + (Z - z0) * vz) / L2, 0, 1)
            d = np.hypot(X - (x0 + t * vx), Z - (z0 + t * vz))
            m = d <= r["width"] / 2 + 3; excl |= m | m[:, ::-1]
    bridge_corr = np.zeros((H, W), bool)
    for b in src["bridges"]:
        (x0, z0), (x1, z1) = b["points"][0], b["points"][-1]
        vx, vz = x1 - x0, z1 - z0; L2 = vx * vx + vz * vz
        t = np.clip(((X - x0) * vx + (Z - z0) * vz) / L2, 0, 1)
        m = np.hypot(X - (x0 + t * vx), Z - (z0 + t * vz)) <= b["width"] / 2 + 3
        excl |= m | m[:, ::-1]
        bridge_corr |= m | m[:, ::-1]

    dist_sea = ndimage.distance_transform_edt(land)

    # 호수 정리: 다리 밑은 물로 메우고, 본진·고지·도로 안의 파란 빛(탑 조명)은 버린다
    lake_closed = ndimage.binary_closing(lake, S, 10)
    lake = (lake & ~excl) | (bridge_corr & lake_closed)
    near_pt = np.zeros((H, W), bool)
    for q in src["points"]:
        for qx in (q["x"], W - q["x"]):
            near_pt |= np.hypot(X - qx, Z - q["z"]) <= 20
    lab, n = ndimage.label(lake)
    bad = np.unique(lab[near_pt & lake]); bad = bad[bad > 0]
    area = ndimage.sum(lake, lab, bad) if len(bad) else []
    small_bad = [b for b, a in zip(bad, area) if a < 1500]   # 탑 조명 같은 작은 파란 점만 버림
    lake &= ~np.isin(lab, small_bad)
    lake = keep_large(lake, 150)
    holes = ndimage.binary_fill_holes(lake) & ~lake
    lab_h, n_h = ndimage.label(holes)
    if n_h:
        ar_h = ndimage.sum(holes, lab_h, range(1, n_h + 1))
        lake |= np.isin(lab_h, 1 + np.nonzero(ar_h < 400)[0])   # 보트·바위 같은 작은 섬은 물로

    # 해안 바위: 바다에서 16m 안의 바위·회색
    coast = (c["rock"] | c["gray"]) & land & (dist_sea <= 16) & ~excl
    coast = ndimage.binary_opening(ndimage.binary_closing(coast, S, 2), S, 2)
    coast = keep_large(sym(coast), 30)

    # 숲 군락: 나무 + 풀. 가까운 나무끼리 묶고 구멍 메움
    veg = (c["tree"] | c["grass"]) & land & ~lake & ~excl & ~coast
    veg = ndimage.binary_closing(veg, S, 2)
    veg = ndimage.binary_fill_holes(veg)
    veg = ndimage.binary_opening(veg, S, 2)
    veg = keep_large(sym(veg & ~excl), 40)
    # 나무 밀도 핵심부(나무 픽셀만)
    tree_core = ndimage.binary_opening(c["tree"] & veg, S, 1)
    tree_core = keep_large(sym(ndimage.binary_closing(tree_core, S, 1)), 20)

    # 내륙 바위 군락
    rocks = c["rock"] & land & (dist_sea > 16) & ~excl & ~lake & ~ndimage.binary_dilation(lake, S, 3)
    rocks = ndimage.binary_opening(rocks, S, 1)
    rocks = keep_large(sym(rocks), 150)

    land_poly = max(polys(land, 1.5, 1000), key=len)
    src["island"] = {"shape": "poly", "points": land_poly, "full": True,
                     "sand_width": 5, "comment": "배치도에서 딴 윤곽"}
    src["water"] = [{"id": f"lake_{i}", "shape": "poly", "points": p, "full": True}
                    for i, p in enumerate(polys(lake, 1.2, 150))]
    src["land"] = [l for l in src["land"] if l["id"] == "lake_island"]
    src["coast_rocks"] = [{"shape": "poly", "points": p, "full": True} for p in polys(coast, 1.2, 30)]
    src["groves"] = [{"shape": "poly", "points": p, "full": True} for p in polys(veg, 1.2, 40)]
    src["tree_cores"] = [{"shape": "poly", "points": p, "full": True} for p in polys(tree_core, 1.0, 20)]
    src["rock_clusters"] = [{"shape": "poly", "points": p, "full": True} for p in polys(rocks, 1.0, 150)]
    src["roads"] = [r for r in src["roads"] if r["material"] == "paved"]
    json.dump(src, open(js, "w", encoding="utf-8"), ensure_ascii=False, indent=1)
    print("water", len(src["water"]), "coast", len(src["coast_rocks"]), "groves", len(src["groves"]),
          "cores", len(src["tree_cores"]), "rocks", len(src["rock_clusters"]))


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2])
