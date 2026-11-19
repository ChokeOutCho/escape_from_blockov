# v11 맵 에셋 목록 (bake_map.py가 자동 생성)

- 좌표·크기 단위는 m. **피벗 = 바닥 중앙**, 앞(로컬 +X) = 오브젝트의 w(가로) 방향.
- `rot`(objects.json)은 Unity Y 회전(도). 로컬 X가 월드 (cos rot, −sin rot) 방향을 향한다.
- 기준 크기(ref)로 모델을 만들면 임포터가 `fit` 규칙으로 실제 w×d에 맞춘다.
- 판정(solid)은 서버 BMP가 정한다. `grove`/`none`은 화면용(판정 없음 또는 군락·지형이 대신 막음).

| type | 이름 | 개수 | 기준 w×d | 높이 | fit | 회전 | 판정 | 쓰인 크기(개수) | 비고 |
|---|---|---|---|---|---|---|---|---|---|
| `tree_pine` | 소나무 | 3614 | 4×4 | 7 | uniform | free | grove | 6x6(2098), 4x4(1432), 8x8(84) | 군락 안·경계 띠. 판정은 군락이 담당 |
| `bush` | 덤불 | 3587 | 3×3 | 1.4 | uniform | free | grove | 3x3(3587) | 경계 띠 맨 바깥, 막힌 틈 메움 |
| `tree_round` | 활엽수 | 1844 | 4×4 | 6 | uniform | free | grove | 6x6(1072), 4x4(734), 8x8(38) | 군락 안·경계 띠 |
| `rock_coast` | 해안 바위 | 832 | 6×6 | 3 | uniform | free | none | 6x6(832) | 화면용. 판정은 해안 절벽 칸 |
| `concrete_wall` | 콘크리트 담 | 424 | 4×1 | 2.6 | xz | edge | grove | 가변(424) | 길이 1.5~4m로 늘어남 → 길이 방향으로 늘려도 어색하지 않게 |
| `base_wall` | 본진 담 | 240 | 4×4 | 3 | xz | edge | wall | 가변(240) | 길이 가변, 두께 4m |
| `wall_post` | 담 기둥 | 206 | 1×1 | 2.8 | xz | edge | grove | 1x1(206) | 직선 경계 꼭짓점 |
| `rock_small` | 작은 바위 | 102 | 4×4 | 2 | uniform | free | wall | 4x4(102) | 판정 벽 |
| `container` | 컨테이너 40ft | 82 | 12×2.5 | 2.6 | xz | edge | grove | 12x2.5(82) | 직선 경계 |
| `rock_large` | 큰 바위 | 52 | 6×6 | 3 | uniform | free | wall | 6x6(52) | 판정 벽 |
| `material_pile` | 쌓인 자재 | 44 | 6×4 | 1.2 | xz | axis | destructible/low | 6x4(26), 4x4(18) | 낮은 엄폐 6×4, 파괴 가능 4×4(hp) |
| `tree_clump` | 나무 무더기(엄폐) | 36 | 6×6 | 6 | xz | axis | wall | 6x6(36) | 공터 엄폐물. 자체 판정(벽) |
| `sandbag` | 모래주머니 | 30 | 6×4 | 1 | xz | axis | low | 6x4(30) | 거점 주변 낮은 엄폐 |
| `container_stack` | 쌓인 컨테이너 | 24 | 12×4 | 5.2 | xz | axis | wall | 12x4(24) | 공터 엄폐물(벽). 2단 |
| `container_short` | 컨테이너 20ft | 22 | 6×2.5 | 2.6 | xz | edge | grove | 6x2.5(22) | 직선 경계 남는 길이 |
| `car_wreck` | 차량 잔해 | 22 | 6×4 | 1.2 | xz | axis | low | 6x4(14), 8x4(8) | 도로 낮은 엄폐 (6×4, 8×4) |
| `barricade` | 바리케이드 | 16 | 4×4 | 1.1 | xz | axis | low | 4x4(16) | 도로 낮은 엄폐 |
| `crate` | 나무 상자(파괴) | 14 | 4×4 | 1.2 | xz | axis | destructible | 4x4(14) | 파괴 가능. 부서지면 잔해 |
| `house_small` | 작은 집 | 14 | 8×8 | 4 | xz | axis | wall | 8x8(14) | 벽 |
| `capture_tower` | 점령 탑 | 11 | 6×6 | 12 | xz | axis | wall | 6x6(11) | 거점 중심. 진영 색 표시 |
| `stairs` | 고지 계단 | 5 | 8×6 | 5 | xz | edge | none | 8x6(5) | 고지 높이(plateau_height)만큼 오름. w=폭, d=깊이 |
| `ramp` | 고지 경사로 | 4 | 16×6 | 5 | xz | edge | none | 16x6(2), 10x6(2) | 도로·다리가 고지로 올라가는 경사 |
| `bridge` | 다리 | 4 | 8×100 | 0.6 | xz | edge | none | 가변(4) | w=폭, d=길이. 길이 방향으로 늘어남(타일 권장) |
| `ruin` | 폐허 | 4 | 8×8 | 3 | xz | axis | wall | 8x8(2), 8x6(2) | 벽 |
| `base_hq` | 본진 본부 | 2 | 16×12 | 5 | xz | axis | wall | 16x12(2) | 벽 |
| `base_barracks` | 본진 막사 | 2 | 18×10 | 4 | xz | axis | wall | 18x10(2) | 벽 |
| `base_helipad` | 헬기장 | 2 | 14×14 | 0.1 | xz | axis | none | 14x14(2) | 바닥 장식, 판정 없음 |
| `weapon_rack` | 총기 진열대 | 2 | 6×2 | 1.5 | xz | axis | none | 6x2(2) | 판정 없음 |
| `base_tower` | 본진 탑 | 2 | 8×8 | 16 | xz | axis | wall | 8x8(2) | 본진 중심 |
| `house_long` | 긴 집 | 2 | 12×8 | 4 | xz | axis | wall | 12x8(2) | 벽 |
| `shed` | 창고 | 2 | 6×6 | 3 | xz | axis | wall | 6x6(2) | 벽 |
| `bus_wreck` | 버스 잔해 | 2 | 10×4 | 3 | xz | axis | wall | 10x4(2) | 벽 |

## 바닥 재질 (ground.png 값)

| 값 | 재질 |
|---|---|
| 0 | `sea` |
| 1 | `sand` |
| 2 | `grass` |
| 3 | `dirt` |
| 4 | `paved` |
| 5 | `base_floor` |
| 6 | `cliff` |
| 7 | `lake` |
| 8 | `plateau_grass` |
| 9 | `bridge_deck` |
