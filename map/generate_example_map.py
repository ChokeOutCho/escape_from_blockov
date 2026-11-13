# 예시 엄폐물 맵 생성기 (4비트 16색 BMP, 가로 1050 x 세로 750, 1픽셀 = 1m x 1m)
#   검정 = 벽(이동·총알 차단), 회색 = 낮은 엄폐물(이동만 차단), 흰색 = 빈 곳
#   빨강 계열 = 파괴 가능한 엄폐물 (R 150~255, G·B 40 → 체력 10~100, game-spec 3.3)
#   파랑 = 진영전 깃발 (본진을 뺀 25구역마다 1개), 초록 = 부활 거점 (본진 열마다 3개 + 그 밖 약 3구역에 1개, game-spec 18.7)
#   구역 7열 x 5행(150m). 깃발은 구역 중심에서 20m(섹터의 2/5) 안 무작위, 주변 반지름 9m는 비운다 (점령 영역은 20m).
#   막다른 주머니(지름 1m 캐릭터가 바깥과 오갈 수 없는 빈 곳)는 낮은 엄폐물로 메운다 → 더미가 갇히지 않게.
# 사용: python generate_example_map.py [out=obstacles.bmp] [seed=20260930] [destructibles=1050]
import sys, os, random, struct
import numpy as np

NX, NZ = 1050, 750   # 월드 크기 (m) = 섹터 50m x 21 x 15
SECTOR = 50
RX, RY = 7, 5         # 구역 열 x 행
EMPTY, LOW, WALL, DEST = 0, 1, 2, 3
out = sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.path.dirname(__file__), "obstacles.bmp")
seed = int(sys.argv[2]) if len(sys.argv) > 2 else 20260930
DEST_TARGET = int(sys.argv[3]) if len(sys.argv) > 3 else 1050
rng = random.Random(seed)
grid = np.zeros((NZ, NX), dtype=np.uint8)   # [z, x]

def rect(x, z, w, h, t):
    x0, z0, x1, z1 = max(0, x), max(0, z), min(NX, x + w), min(NZ, z + h)
    if x0 < x1 and z0 < z1:
        grid[z0:z1, x0:x1] = t

def wall_seg(cx, cz, t):
    L = rng.randint(6, 22); th = rng.choice([1, 2]) if t == WALL else 1
    if rng.random() < 0.5: rect(cx - L // 2, cz, L, th, t)
    else: rect(cx, cz - L // 2, th, L, t)

def l_shape(cx, cz):
    a, b = rng.randint(6, 16), rng.randint(6, 16)
    sx, sz = rng.choice([-1, 1]), rng.choice([-1, 1])
    rect(cx if sx > 0 else cx - a, cz, a, 2, WALL)
    rect(cx, cz if sz > 0 else cz - b, 2, b, WALL)

def building(cx, cz):
    w, h = rng.randint(12, 26), rng.randint(12, 26)
    x0, z0 = cx - w // 2, cz - h // 2
    rect(x0, z0, w, 1, WALL); rect(x0, z0 + h - 1, w, 1, WALL)
    rect(x0, z0, 1, h, WALL); rect(x0 + w - 1, z0, 1, h, WALL)
    # 문 2~3개 (폭 3)
    for _ in range(rng.randint(2, 3)):
        side = rng.randint(0, 3)
        if side < 2:
            dx = rng.randint(2, w - 5); rect(x0 + dx, z0 if side == 0 else z0 + h - 1, 3, 1, EMPTY)
        else:
            dz = rng.randint(2, h - 5); rect(x0 if side == 2 else x0 + w - 1, z0 + dz, 1, 3, EMPTY)
    # 내부 낮은 엄폐물
    if rng.random() < 0.6:
        rect(cx - 1, cz - 1, 2, 2, LOW)

def crates(cx, cz):
    for _ in range(rng.randint(2, 5)):
        s = rng.randint(2, 4)
        rect(cx + rng.randint(-10, 10), cz + rng.randint(-10, 10), s, s, LOW)

def barricade(cx, cz):
    L = rng.randint(4, 12)
    if rng.random() < 0.5: rect(cx - L // 2, cz, L, 1, LOW)
    else: rect(cx, cz - L // 2, 1, L, LOW)

features = [(wall_seg, 0.26), (l_shape, 0.14), (building, 0.12), (crates, 0.22), (barricade, 0.26)]
def pick():
    r = rng.random(); acc = 0
    for f, p in features:
        acc += p
        if r < acc: return f
    return features[-1][0]

for sy in range(NZ // SECTOR):
    for sx in range(NX // SECTOR):
        if rng.random() < 0.25: continue          # 빈 섹터
        for _ in range(rng.randint(1, 3)):
            cx = sx * SECTOR + rng.randint(10, SECTOR - 10)
            cz = sy * SECTOR + rng.randint(10, SECTOR - 10)
            f = pick()
            if f is wall_seg: f(cx, cz, WALL)
            else: f(cx, cz)

# 외벽 안쪽 2m (외벽과 겹치는 영역) 비움
grid[:3, :] = 0; grid[-3:, :] = 0; grid[:, :3] = 0; grid[:, -3:] = 0

# 파괴 가능한 엄폐물: level 1~10 (체력 = level x 10). 약 1/4은 기존 벽 일부를 바꾸고, 나머지는 빈 곳에 상자 묶음으로 둔다.
#  - 같은 level로 상하좌우가 이어진 칸 묶음 = 엄폐물 1개 (서버·클라 동일 규칙) → 새 상자는 주변 2칸을 비워 서로 붙지 않게 한다.
drng = random.Random(seed + 1)
level = np.zeros((NZ, NX), dtype=np.uint8)
from scipy import ndimage

def count_objects():
    n = 0
    for lv in range(1, 11):
        n += ndimage.label(level == lv)[1]
    return n

def free(x, z, w, h, margin):
    x0, z0, x1, z1 = x - margin, z - margin, x + w + margin, z + h + margin
    if x0 < 4 or z0 < 4 or x1 > NX - 4 or z1 > NZ - 4: return False
    return not grid[z0:z1, x0:x1].any()

def place(x, z, w, h):
    grid[z:z + h, x:x + w] = DEST
    level[z:z + h, x:x + w] = drng.randint(1, 10)

# 1) 기존 벽 일부(길이 2~4)를 파괴 가능으로
wall_target = DEST_TARGET // 4
tries = 0
converted = 0
while converted < wall_target and tries < wall_target * 200:
    tries += 1
    x, z = drng.randint(4, NX - 8), drng.randint(4, NZ - 8)
    if grid[z, x] != WALL: continue
    horiz = grid[z, x + 1] == WALL and grid[z, x - 1] == WALL
    vert = grid[z + 1, x] == WALL and grid[z - 1, x] == WALL
    if not (horiz or vert): continue
    L = drng.randint(2, 4)
    if horiz:
        # 두께 2짜리 벽이면 두 줄 모두 바꾼다
        th = 2 if (grid[z + 1, x] == WALL and grid[z + 1, x + L - 1] == WALL) else 1
        seg = grid[z:z + th, x:x + L]
        if seg.shape != (th, L) or (seg != WALL).any(): continue
        if (level[z - 1:z + th + 1, x - 1:x + L + 1] > 0).any(): continue
        place(x, z, L, th)
    else:
        th = 2 if (grid[z, x + 1] == WALL and grid[z + L - 1, x + 1] == WALL) else 1
        seg = grid[z:z + L, x:x + th]
        if seg.shape != (L, th) or (seg != WALL).any(): continue
        if (level[z - 1:z + L + 1, x - 1:x + th + 1] > 0).any(): continue
        place(x, z, th, L)
    converted += 1

# 2) 빈 곳에 상자 묶음 (1~4개, 크기 1x1 ~ 3x2)
sizes = [(1, 1), (2, 1), (1, 2), (2, 2), (2, 2), (3, 1), (1, 3), (3, 2), (2, 3)]
crates_target = DEST_TARGET - converted
placed = 0
tries = 0
while placed < crates_target and tries < crates_target * 100:
    tries += 1
    cx, cz = drng.randint(8, NX - 9), drng.randint(8, NZ - 9)
    for _ in range(drng.randint(1, 4)):
        if placed >= crates_target: break
        w, h = drng.choice(sizes)
        x, z = cx + drng.randint(-8, 8), cz + drng.randint(-8, 8)
        if free(x, z, w, h, 2):
            place(x, z, w, h)
            placed += 1

# 진영전 지점 (game-spec 18.7): 구역 150m, r = cy*7 + cx. 깃발은 구역 중심(주변 반지름 9m 비움),
#  부활 거점은 중심에서 자기 본진 쪽 30m(가운데 중립 열은 중심). 주변 5x5 칸이 모두 빈 곳인 가장 가까운 칸에 찍는다
REGION = 150
FLAG_CLEAR = 9
FLAG_RANDOM_R = SECTOR * 2 // 5     # 20m
marks = {}          # (x, z) -> 'flag' | 'spawn'
def clear_circle(cx, cz, r):
    zz, xx = np.ogrid[0:NZ, 0:NX]
    m = (xx - cx) ** 2 + (zz - cz) ** 2 <= r * r
    grid[m] = EMPTY
    level[m] = 0
def free_near(x, z, r=40):
    for d in range(0, r):
        for dz in range(-d, d + 1):
            for dx in range(-d, d + 1):
                if max(abs(dx), abs(dz)) != d: continue
                px, pz = x + dx, z + dz
                if px < 3 or pz < 3 or px >= NX - 3 or pz >= NZ - 3: continue
                if (px, pz) in marks: continue
                if (grid[pz - 2:pz + 3, px - 2:px + 3] == EMPTY).all(): return px, pz
    return None
flags = spawn_pts = 0
mid = RX // 2
for cy in range(RY):
    for cx in range(RX):
        ccx, ccz = cx * REGION + REGION // 2, cy * REGION + REGION // 2
        base = cx in (0, RX - 1)
        if not base:
            # v10 (game-spec 20.11): 깃발은 구역 중심에서 반지름 섹터의 2/5(20m) 원 안 무작위 위치
            ang = rng.uniform(0, 2 * np.pi); rad = FLAG_RANDOM_R * np.sqrt(rng.random())
            fx, fz = int(round(ccx + np.cos(ang) * rad)), int(round(ccz + np.sin(ang) * rad))
            clear_circle(fx, fz, FLAG_CLEAR)
            marks[(fx, fz)] = 'flag'; flags += 1
        # 부활 거점: 본진 cy 0·2·4, 그 밖은 (cx + 2*cy) % 3 == 0 인 구역
        if (base and cy in (0, 2, 4)) or (not base and (cx + 2 * cy) % 3 == 0):
            toward = 0 if base or cx == mid else (-30 if cx < mid else 30)
            p = free_near(ccx + toward, ccz)
            if p: marks[p] = 'spawn'; spawn_pts += 1

# 막다른 주머니 메우기: 지름 1m 캐릭터 기준(2x2 칸이 모두 빈 곳이어야 설 수 있음)으로
#  가장 큰 연결 영역에 닿지 않는 빈 칸은 낮은 엄폐물로 바꾼다 (파괴 가능 엄폐물은 막힌 것으로 본다)
empty = grid == EMPTY
stand = empty[:-1, :-1] & empty[1:, :-1] & empty[:-1, 1:] & empty[1:, 1:]
lab, n = ndimage.label(stand)
sizes_ = np.bincount(lab.ravel()); sizes_[0] = 0
main = lab == sizes_.argmax()
reach = np.zeros_like(empty)
reach[:-1, :-1] |= main; reach[1:, :-1] |= main; reach[:-1, 1:] |= main; reach[1:, 1:] |= main
pocket = empty & ~reach
pocket[:3, :] = False; pocket[-3:, :] = False; pocket[:, :3] = False; pocket[:, -3:] = False
for (mx, mz) in marks: pocket[mz, mx] = False
grid[pocket] = LOW
filled = int(pocket.sum())
objects = count_objects()

# 4비트 BMP 저장 (팔레트: 0 검정 = 벽, 1 회색 = 낮은 엄폐물, 2 흰색 = 빈 곳, 3~12 빨강 R 150~255 = 파괴 가능 level 1~10)
#  그림판에서 편집 후 저장할 때는 '24비트 비트맵'으로 저장할 것 (16색으로 저장하면 기본 팔레트로 바뀌어 빨강 단계가 사라짐)
DEST_R = [150, 162, 174, 186, 198, 210, 222, 234, 246, 255]
#  13 파랑 = 깃발, 14 초록 = 부활 거점 (game-spec 18.7)
pal = [(0, 0, 0), (128, 128, 128), (255, 255, 255)] + [(r, 40, 40) for r in DEST_R] + [(0, 0, 255), (0, 200, 0), (255, 255, 255)]
idx = np.full((NZ, NX), 2, dtype=np.uint8)
idx[grid == WALL] = 0
idx[grid == LOW] = 1
d = grid == DEST
idx[d] = 2 + level[d]
for (mx, mz), kind in marks.items():
    idx[mz, mx] = 13 if kind == 'flag' else 14
rows = idx[::1]                                   # bottom-up: 파일의 첫 행 = z 0 (맵 남쪽)
packed = ((rows[:, 0::2] << 4) | rows[:, 1::2]).astype(np.uint8)   # NX/2 bytes/row
stride = ((NX * 4 + 31) // 32) * 4                # 행은 4바이트 정렬 (1050 → 528)
if stride > packed.shape[1]:
    packed = np.hstack([packed, np.full((NZ, stride - packed.shape[1]), 0x22, dtype=np.uint8)])
offbits = 14 + 40 + 16 * 4
with open(out, "wb") as f:
    f.write(b"BM" + struct.pack("<IHHI", offbits + stride * NZ, 0, 0, offbits))
    f.write(struct.pack("<IiiHHIIiiII", 40, NX, NZ, 1, 4, 0, stride * NZ, 2835, 2835, 16, 16))
    for r, g, b in pal: f.write(struct.pack("<BBBB", b, g, r, 0))
    f.write(packed.tobytes())
print(f"war points: flags {flags}, spawn points {spawn_pts}, pocket cells filled {filled}")
print(f"{out}: wall {(grid == WALL).sum()} cells, low {(grid == LOW).sum()} cells, destructible {(grid == DEST).sum()} cells / {objects} objects (wall-converted {converted}, crates {placed})")
