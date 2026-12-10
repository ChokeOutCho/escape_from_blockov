"""잠실 맵 검수 (out/ 기준) → out/audit.png, out/audit.json

- 4 m 폭 몸 연결: 다닐 수 있는 땅 중 4 m 폭 몸으로 본 덩어리에 닿지 않는 칸
- 진짜 엄폐(벽·파괴 가능)까지 거리: 최대·40 m 초과 칸 수
- 무작위 자기장 마지막 원(25 m) 1,000개: 원 안 땅 30% 이상 비율
- 섹터당 파밍 지점 최대
- 실내 건물: 문으로 바깥과 이어지는지
사용: python audit_jamsil.py [out]
"""
import json, os, sys
import numpy as np
from PIL import Image, ImageDraw
from scipy import ndimage

out = sys.argv[1] if len(sys.argv) > 1 else "out"
rgb = np.array(Image.open(os.path.join(out, "obstacles.bmp")).convert("RGB")).astype(int)
H, W = rgb.shape[:2]


def is_col(c):
    return (rgb[..., 0] == c[0]) & (rgb[..., 1] == c[1]) & (rgb[..., 2] == c[2])


empty, wall, low, water, bridge = is_col((255, 255, 255)), is_col((0, 0, 0)), is_col((128, 128, 128)), is_col((40, 150, 220)), is_col((200, 160, 100))
destr = (rgb[..., 0] >= 150) & (rgb[..., 1] == 0) & (rgb[..., 2] == 0)
walk = empty | bridge
land = ~water

res = {}
# 4 m 몸
body4 = ndimage.binary_erosion(walk, np.ones((3, 3)), iterations=2)
lab, n = ndimage.label(body4)
main = lab == 1 + int(np.argmax(ndimage.sum(body4, lab, range(1, n + 1))))
reach4 = ndimage.binary_dilation(main, np.ones((3, 3)), iterations=2) & walk
narrow = walk & ~reach4
res["walk_cells"] = int(walk.sum())
res["not_reachable_with_4m_body"] = int(narrow.sum())

# 1 m 몸(실제 캐릭터) 연결
lab1, n1 = ndimage.label(walk)
res["walk_components_1m"] = int(n1)

# 엄폐 거리
real = wall | destr
dist = ndimage.distance_transform_edt(~real)
dl = dist[walk]
res["cover_dist_max_m"] = round(float(dl.max()), 1)
res["cover_dist_over_40m_cells"] = int((dl > 40).sum())
res["cover_dist_over_30m_cells"] = int((dl > 30).sum())

# 자기장 마지막 원
rng = np.random.default_rng(7)
yy, xx = np.mgrid[0:H, 0:W] + 0.5
cand = np.argwhere(walk & ((xx - 500) ** 2 + (yy - 500) ** 2 <= 470 ** 2))
ok = 0
ratios = []
for _ in range(1000):
    r, c = cand[rng.integers(len(cand))]
    r0, r1, c0, c1 = max(r - 25, 0), min(r + 26, H), max(c - 25, 0), min(c + 26, W)
    sub = land[r0:r1, c0:c1]
    m = (xx[r0:r1, c0:c1] - c - 0.5) ** 2 + (yy[r0:r1, c0:c1] - r - 0.5) ** 2 <= 625
    ratio = sub[m].mean()
    ratios.append(ratio)
    ok += ratio >= 0.3
res["final_circle_land30_ratio"] = ok / 1000

# 파밍
loot = json.load(open(os.path.join(out, "loot_points.json"), encoding="utf-8"))["points"]
ps = np.zeros((H // 40, W // 40), int)
for p in loot:
    ps[int((H - p["z"]) // 40), int(p["x"] // 40)] += 1
res["loot_total"] = len(loot)
res["loot_per_sector_max"] = int(ps.max())
res["loot_by_tier"] = {t: sum(1 for p in loot if p["tier"] == t) for t in ("high", "mid", "low")}

# 건물 문 연결
blds = json.load(open(os.path.join(out, "buildings.json"), encoding="utf-8"))["buildings"]
bad = []
for b in blds:
    rc = b["rect"]
    c, r = int((rc["x0"] + rc["x1"]) / 2), int(H - (rc["z0"] + rc["z1"]) / 2)
    inside = walk[int(H - rc["z1"]) + 2:int(H - rc["z0"]) - 2, int(rc["x0"]) + 2:int(rc["x1"]) - 2]
    sub_lab = lab1[int(H - rc["z1"]) + 2:int(H - rc["z0"]) - 2, int(rc["x0"]) + 2:int(rc["x1"]) - 2]
    ids = set(np.unique(sub_lab[inside])) - {0}
    main1 = 1 + int(np.argmax(ndimage.sum(walk, lab1, range(1, n1 + 1))))
    if ids != {main1}:
        bad.append(b["id"])
res["buildings_not_connected"] = bad

json.dump(res, open(os.path.join(out, "audit.json"), "w", encoding="utf-8"), ensure_ascii=False, indent=1)
print(json.dumps(res, ensure_ascii=False, indent=1))

img = np.zeros((H, W, 3), np.uint8)
img[land] = (90, 120, 80)
img[water] = (40, 80, 130)
img[real] = (20, 20, 20)
img[low] = (140, 140, 140)
heat = walk & (dist > 30)
img[heat] = (255, 160, 0)
img[walk & (dist > 40)] = (255, 0, 0)
img[narrow] = (255, 0, 255)
Image.fromarray(img).save(os.path.join(out, "audit.png"))
