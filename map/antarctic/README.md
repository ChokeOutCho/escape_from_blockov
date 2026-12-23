# 남극 생존전 맵 (2026-12-23부터 게임 맵, 명세 31장)

원본 `antarctic_v1.json` → `python bake_antarctic.py antarctic_v1.json out` (Python 3 + numpy, scipy, pillow).
BMP는 직접 고치지 말고 원본을 고쳐 다시 굽는다. 검수(`audit.json`·`audit.png`)도 함께 나온다.
모델은 `node build_models.js` → `out/models.json` (의존성 없음).
굽기 끝에 `export_regions.py`가 지명 표(서버 `WarMapData.h`·클라 `WarMapData.cs`)를 만든다.

## 결정
| 항목 | 값 |
|---|---|
| 월드 | 1320×1320 m, 섹터 60 m → 22×22 (v17 슬라이딩 14 m/s로 약 95초) |
| 높이 지형 | 없음(완전 평지, `height.raw` 없음) |
| 크기 | 시안의 2배. 연구기지 본관은 가로·세로 10배(120×80), 대형 퀀셋 막사는 7배(126×70) |
| 실내 건물 | 17채, **천장 없음**. 벽 두께 2 m·높이 7 m, 문·틈 7 m 이상 |
| 키우지 않은 높이 | 낮은 엄폐물(설상차·눈 둔덕·드럼)은 1.0~1.2 m 그대로. 2배(2.0~2.4 m)면 점프(최고 1.5 m)로 못 올라선다 |
| 더 키운 높이 | 얼음 바위 6 → 7 m, 컨테이너 5.2 → 7 m (못 올라가는 벽은 7 m 이상 규칙) |

## 원본 형식
- `objects`: `[종류, x, z, rot]`. 종류·크기·판정은 `bake_antarctic.py`의 `ASSETS`.
- `buildings[].walls`: 건물 가운데 기준 `[x0, z0, x1, z1, [[시작점에서 거리, 문 폭], …]]`. `ring`은 둥근 벽(이글루·돔). `inside`는 실내 물건(건물 가운데 기준).
- `rot`은 Unity Y 회전(도), 로컬 X → 월드 (cos, −sin). v11 규칙과 같다.
- `auto_cover`: 진짜 엄폐(벽·파괴 가능)까지 35 m가 넘는 곳에 얼음벽·바위·상자를 무리 지어 놓는다. 도로·활주로·다리·건물 옆은 비운다.

## 결과물 (`out/`)
`obstacles.bmp`(v11 색 규칙, 파괴 가능 hp 80) · `floor.raw`(u8 0.1 m, z = 0 줄부터) · `ground.raw/png`(바닥 재질, 새 목록) · `objects.json` · `buildings.json` · `regions.json` · `loot_points.json` · `zone.json`(`br_zone` 문자열 포함) · `asset_types.json` · `models.json` · `preview.png` · `audit.*`

## 고친 뒤 할 일
1. `python bake_antarctic.py` (모델을 고쳤으면 `node build_models.js`도)
2. 낮은 엄폐물이 바뀌었으면 `server/GameServer/test/height_vectors.json` 다시 생성 (`test/height_vectors_gen.cpp` 머리말)
3. 서버·더미 빌드, Unity `Blockov/Map/Antarctic - Apply to TestArena (game)`, WebGL 재빌드 (명령줄 빌드는 적용 자동)
