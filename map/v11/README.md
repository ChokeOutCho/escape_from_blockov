# v11 섬 맵 (원본 → 굽기)

맵은 **원본(JSON)** 하나에서 모든 결과물을 굽는다. BMP를 직접 고치지 않는다.

```
reference/layout_island.png ──(trace_reference.py)──▶ island_v11.json ──(bake_map.py)──▶ out/
     배치도 그림                 윤곽·호수·숲 군락·바위를 따서 넣음        원본               결과물
```

## 파일
| 파일 | 내용 |
|---|---|
| `island_v11.json` | 맵 원본. 좌표는 월드 m(x 오른쪽, z 위쪽), `mirror_x`로 왼쪽 절반을 좌우 복제. 직접 적은 값(본진·도로·다리·고지·거점·건물·통로·엄폐물 규칙)과 배치도에서 딴 도형(`full: true`)이 함께 들어 있다 |
| `trace_reference.py` | 배치도 그림 → 섬 윤곽·호수·해안 바위·숲 군락·바위 군락 도형을 JSON에 다시 넣는다. 직접 적은 값은 건드리지 않음 |
| `bake_map.py` | 원본 → `out/` 굽기 |
| `audit.py` | 검수: 거점 간 걸어서 거리·통로 폭·점령 원 엄폐·4×4·보이지 않는 벽 → `out/audit.png` |
| `export_war_map.py` | `out/points.json` → 서버 `server/GameServer/WarMapData.h`(CP949) · 클라 `Assets/Scripts/Map/WarMapData.cs`. 굽기 끝에 자동 실행 |

## 결과물 (`out/`)
| 파일 | 쓰는 곳 |
|---|---|
| `obstacles.bmp` | 충돌 판정 960×480 (서버·DummyClient, 기존 색 규칙). 깃발·부활 거점 마커는 넣지 않음 → `points.json` |
| `points.json` | 거점 13개 (id·이름·위치·시작 소유·`base`·`spawns` 부활 거점·`adj` 연결표). 순서 = 서버·클라 거점 번호 |
| `objects.json` | 배치 오브젝트 (type·x·z·rot·w·d·solid·variant·hp). Unity는 type → 프리팹 대응표로 만든다 |
| `ground.png` | 바닥 재질 번호 (값 = `ASSETS.md`의 바닥 재질 표) |
| `height.png` | 화면용 높이 (0 = 지면, 255 = `plateau_height` 5m). 서버는 쓰지 않음 (높이 규칙 없음) |
| `floor.raw` | **바닥 높이**(판정): 올라설 수 있는 낮은 엄폐물(모래주머니 1.0 · 바리케이드 1.1 · 차량·자재 1.2m) 칸의 윗면 높이, u8 0.1m 단위, 960×480 아래 줄부터. 서버·더미·클라가 점프·올라서기에 쓴다(`floor_map.py`, 굽기 끝에 자동. 따로 실행: `python floor_map.py out`) |
| `ground.raw`, `height.raw` | 위 두 그림과 같은 값의 원시 바이트(960×480, z = 0 줄부터). Unity 임포터가 읽는다 |
| `ASSETS.md`, `asset_types.json` | **에셋 목록**: 종류별 개수·기준 크기·높이·맞춤 규칙·회전·판정. 에셋 제작 기준서 |
| `preview.png`, `compare.png`, `audit.png` | 미리보기 (위 화면 근사 / 아래 충돌), 배치도 비교, 검수 표시 |

## 실행
```
python trace_reference.py reference/layout_island.png island_v11.json   # 배치도를 다시 딸 때만
python bake_map.py island_v11.json out
python audit.py                                                         # out/ 기준
```
(Python 3 + numpy, scipy, pillow, opencv-python, scikit-image)

## 거점 · 연결표 (게임 영토, game-spec 22장)
- `points[]`: 왼쪽 절반 + 가운데만 적는다(오른쪽은 복제). 본진은 `spawns`로 부활 거점 3개, 나머지 거점은 거점 위치 1개(서버가 탑 옆 빈 자리로 옮김).
- `point_links.links`: 이웃 거점 쌍(왼쪽·가운데 id). 오른쪽(B·N3·M3·S5·S4)은 자동 복제. 점령은 연결표로 이웃한 거점만, 승리는 상대 본진과 이웃한 거점 하나.
- 거점·연결표를 바꾸면 다시 굽고(→ `WarMapData.h/.cs` 갱신) 서버·더미·클라를 함께 빌드한다.

## 규칙 요약
- 군락(숲)은 통째로 이동 불가. 경계 약 70%는 곡선(덤불·나무 세 줄), 30%는 직선(콘크리트 담·컨테이너).
- 4m 폭 몸으로 갈 수 없는 틈·빈 땅은 막고 덤불을 심는다. 모든 거점은 4m 폭으로 이어진다(굽기 중 확인).
- 고지는 절벽 고리만 벽, 위는 빈 칸(높이는 화면 연출).
- 다리 끝이 물 위면 땅까지 자동으로 늘린다. `corridors`에 적은 길은 숲이 덮지 못한다.
- 움직일 수 없는 것은 4×4m 이상(굽기 끝에 보정, 남는 칸은 경고로 출력).

## 게임에 적용 (2026-11-19부터 지금 게임 맵)
서버·더미는 `out/obstacles.bmp`를 직접 읽는다(재시작). Unity는 `Blockov/Map v11/Apply to TestArena (game)` → WebGL 재빌드(명령줄 빌드는 자동으로 적용).

## 에셋 교체
Unity `Blockov/Map v11/...` 메뉴 (`Assets/Editor/MapV11Builder.cs`):
1. **Create Placeholder Assets** — `Assets/MapAssets/`에 종류별 임시 프리팹(`Placeholders/<type>.prefab`)과 대응표(`MapAssetCatalog.asset`)를 만든다.
2. **Build Preview Scene** — `out/`을 읽어 `Assets/Scenes/MapV11Preview.unity`에 맵을 세운다.
3. **Apply to TestArena (game)** — 게임 씬에 판정 임포트 + 같은 대응표로 합친 메시(평평한 화면)를 세운다.
4. 에셋을 만들면 `MapAssetCatalog.asset`에서 해당 type의 프리팹 칸만 바꾸고(여러 개 넣으면 variant로 골라 씀) 2·3을 다시 실행한다. 프리팹은 `ASSETS.md`의 기준 크기·피벗 규칙대로 만든다.
