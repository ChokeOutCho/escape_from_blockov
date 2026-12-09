"""바닥 높이(floor) 굽기: 올라설 수 있는 낮은 엄폐물의 윗면 높이 (설계 br-mode-design 1.3.1).

사용: python floor_map.py out          (out/obstacles.bmp + out/objects.json → out/floor.raw)
bake_map.py가 굽기 끝에 write_floor(out_dir)를 부른다.

floor.raw: 960×480 u8, 0.1m 단위, 아래 줄(z=0)부터 (height.raw와 같은 배치).
- 회색 낮은 엄폐물(128,128,128) 칸만 값이 있다. 칸을 덮는 낮은 엄폐물 오브젝트 높이의 최댓값,
  덮는 오브젝트가 없으면 1.0m. 물(파랑)·벽·파괴 가능(빨강)·빈 칸은 0.
- 파괴 가능 엄폐물은 올라설 수 없다(2D 탄 판정 때문, 설계 1.3.1).
"""
import json, os, sys
import numpy as np
from PIL import Image

# 오브젝트 종류별 윗면 높이(m). bake_map.ASSET_INFO의 높이와 같게 유지한다.
LOW_HEIGHT = {"sandbag": 1.0, "barricade": 1.1, "car_wreck": 1.2, "material_pile": 1.2}
DEFAULT_LOW = 1.0
MAX_FLOOR = 12  # 1.2m


def compute_floor(rgb, objects):
    """rgb: BMP (H, W, 3), 위 줄 = z 최대. 반환: (H, W) u8, 위 줄 = z 최대."""
    H, W = rgb.shape[:2]
    gray = (rgb[..., 0] == 128) & (rgb[..., 1] == 128) & (rgb[..., 2] == 128)
    floor = np.zeros((H, W), np.uint8)
    xs = np.arange(W) + 0.5
    zs = H - (np.arange(H) + 0.5)
    X, Z = np.meshgrid(xs, zs)
    for o in objects:
        if o.get("solid") != "low":
            continue
        h = int(round(LOW_HEIGHT.get(o["type"], DEFAULT_LOW) * 10))
        w, d = (o["w"], o["d"]) if int(o.get("rot", 0)) % 180 == 0 else (o["d"], o["w"])
        m = (np.abs(X - o["x"]) < w / 2) & (np.abs(Z - o["z"]) < d / 2) & gray
        floor[m] = np.maximum(floor[m], h)
    floor[gray & (floor == 0)] = int(round(DEFAULT_LOW * 10))
    return np.minimum(floor, MAX_FLOOR)


def write_floor(out_dir):
    rgb = np.array(Image.open(os.path.join(out_dir, "obstacles.bmp")).convert("RGB"))
    with open(os.path.join(out_dir, "objects.json"), encoding="utf-8") as fp:
        objects = json.load(fp)["objects"]
    floor = compute_floor(rgb, objects)
    floor[::-1].tofile(os.path.join(out_dir, "floor.raw"))
    vals, cnt = np.unique(floor[floor > 0], return_counts=True)
    print("floor.raw:", ", ".join(f"{v / 10:.1f}m {c}" for v, c in zip(vals, cnt)))
    return floor


if __name__ == "__main__":
    write_floor(sys.argv[1] if len(sys.argv) > 1 else "out")
