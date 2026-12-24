# escape_from_blockov 게임 명세서 v0.34

> 기준: 2026-12-25, 프로토콜 **v17** (커밋 "v19 + v20" + 작업 중인 v21 연습장 코드와 대조함)
> 대상: Unity 6000.6.3f1 클라이언트(`client/escape_from_blockov`), NetLib 기반 게임 서버(`server/GameServer`), WS↔TCP 게이트웨이(`server/gateway`), 더미 클라이언트(`server/DummyClient`)
> 함께 볼 문서: `server/ContentEchoServer/CONTENT_SERVER_LIBRARY.md`(서버 작업 전 필독), `map/antarctic/README.md`(맵 제작)
>
> **이 문서는 현재 동작만 적는다.** 없어진 규칙과 옛 수치는 지우고, 변경 내역은 맨 끝 「변경 이력」에 한 줄로만 남긴다. 기능을 바꾸면 새 장을 덧붙이지 말고 해당 장을 고친다.
> 코드 주석에 남은 옛 장 번호(18.4, 24.1a, 33.6 등)는 20장 표에서 찾는다.

| 장 | 내용 | 장 | 내용 |
|---|---|---|---|
| 0~1 | 요약 · 개요 | 11 | 서버 검증 · 연결 종료 |
| 2 | 시스템 구성 | 12 | 클라이언트 설계 |
| 3 | 월드 · 맵 | 13~14 | NetLib 요구값 · WebSocket |
| 4 | 캐릭터 · 조작 | 15~16 | 트래픽 · 열린 이슈 |
| 5 | 무기 · 폭발 | 17 | 실행 · 운영 · 테스트 · 더미 |
| 6 | 아이템 · 장비 | **18** | **진영전 · 파티** (보조 모드) |
| 7 | 공통 규칙 | **19** | **생존전** (주 모드) |
| 8 | 네트워크 프로토콜 | 20 | 옛 장 번호 대응표 |
| 9~10 | 시각 동기화 · 서버 설계 | | 변경 이력 |

---

## 0. 요약

| 항목 | 내용 |
|---|---|
| 장르 / 플랫폼 | 2.5D PvP 슈팅, Unity WebGL (모바일 브라우저는 가로 화면) |
| 모드 | **생존전**(주 모드, 솔로) · **진영전**(보조 모드, 100대100·파티) · **연습장**(오프라인) |
| 방 | 진영전 방 1개(정원 240) + 생존전 방 2개(정원 100). 방 = `BattleContent` 인스턴스 |
| 전송 | 클라는 WebSocket, 게이트웨이가 WS↔TCP로 중계. 패킷 = NetHeader 5B + 페이로드 ≤ 512B, 암호화 없음 |
| 맵 | 남극 맵 1320×1320m, 섹터 60m × 22×22, 평지, 지명 15곳, 천장 없는 실내 건물 17채 |
| 시야 | 자기 섹터 + 인접 8섹터(3×3) → 어느 방향이든 최소 60m. 시야 안개(가림) 없음 |
| 이동 | 클라 권위 + 서버 검증. 걷기 5 m/s, 슬라이딩 최대 16 m/s, 구르기 9m(0.6초), 점프 1.5m |
| 시점 | E로 쿼터뷰 ↔ 숄더뷰(저격총은 조준경). 두 시점 모두 마우스 잠금 |
| 체력 | 300. 어떤 조합으로도 한 발에 죽지 않는다 |
| 무기 | 무기군 6 × 화력 / 균형 / 속사 = 18종. 탄창·재장전 없이 무기별 쿨타임. 총 사거리는 모두 60m |
| 장비 | 주무기 2 · 권총 · 투척 · 방탄복 · 가방 · 보조장비 2, 악세서리 38종 + 보조장비 20종 |
| 피격 | 사수 클라가 판정·보고 → 서버가 과거 위치로 되감아 검증(높이 포함) |
| 폭발 | 유탄·수류탄은 서버 판정. 아군·본인도 피해, 넉백 |
| 닉네임 | 1~12자(UTF-16), 양끝 공백 제거, 중복 허용, 비면 `Guest####` |
| 영속성 | 계정·DB·저장 없음. 서버를 다시 켜면 모두 초기화 |

---

## 1. 게임 개요

- **생존전(19장)**: 대기실 → 비행기에서 낙하 → 바닥 아이템 파밍 → 줄어드는 자기장 → 최후의 1인. 부족한 인원은 더미가 채운다.
- **진영전(18장)**: 지명 15곳을 거점으로 나눠 갖고 점령으로 전선을 민다. 상대 본진과 이웃한 거점을 하나 점령하면 승리하고, 초기화 후 계속된다. 죽으면 30초 뒤 부활.
- **연습장(12.5)**: 서버 없이 과녁과 진열대로 무기를 시험한다.
- **이동이 핵심 재미**: 배로 미끄러지는 슬라이딩으로 큰 맵을 건너고, 구르기·점프로 교전한다. 슬라이딩 중에는 쏠 수 없다.
- 캐릭터는 펭귄이다.

---

## 2. 시스템 구성

### 2.1 현재 구성 (게이트웨이)

```mermaid
flowchart LR
    C1[Unity WebGL<br/>jslib WebSocket] -- "ws(s) binary" --> WEB
    WEB[serve_webgl.js :8090<br/>페이지 + /ws 중계] --> GW
    C2[Unity Editor/Standalone<br/>ClientWebSocket] -- "ws binary" --> GW
    GW[WS↔TCP 게이트웨이 :8080<br/>server/gateway] -- "TCP 1:1" --> EC
    D[DummyClient<br/>TCP 직접] --> EC
    subgraph GS["게임 서버 :10301 (Windows, NetLib)"]
        EC[EntryContent<br/>입장·로비·더미 허브]
        B0[BattleContent #0<br/>진영전]
        B1[BattleContent #1·#2<br/>생존전]
    end
    EC -- Move_Content --> B0 & B1
```

- HTTPS 운영에서는 맨 앞에 Caddy를 둔다(17.4).
- 게이트웨이는 패킷을 해석하지 않고 바이트만 중계한다.
- **WS 메시지 ↔ 패킷 계약**
  - 클라 → 서버: WS 바이너리 메시지 1개 = NetHeader 패킷 정확히 1개.
  - 서버 → 클라: WS 바이너리 메시지 1개 = 패킷 1개 이상. 경계는 보장하지 않으므로 받는 쪽은 바이트 스트림으로 재조립한다.
- 전투 검증은 사람과 더미가 같다. 더미는 입장할 때 토큰으로만 구분한다(18.10).

### 2.2 목표 구성

게이트웨이를 없애고 NetLib이 직접 WebSocket을 말한다(14.2). 클라와 컨텐츠 코드는 바뀌지 않는다.

---

## 3. 월드 · 맵

### 3.1 크기 · 섹터 · 시야

| 항목 | 값 |
|---|---|
| 씬 | Title(빌드 0) → `Assets/Scenes/TestArena.unity`(빌드 1) |
| 단위 | 1 unit = 1m. 평면 X-Z, 높이 Y |
| 월드 | 1320 × 1320m = 섹터 60m × 22 × 22. 원점 = 섹터 (0,0) 왼쪽 아래 |
| 섹터 계산 | `sx = floor(x/60)`, `sy = floor(z/60)`, 인덱스 `sy × 22 + sx` |
| 이동 범위 | `x, z ∈ [2, 1318]` |
| 크기의 원본 | 지명 표: 서버 `WarMapData.h`(→ `MapConst`), 클라 `WarMapData.cs`(→ `SectorGrid`·`ObstacleMap`). 맵 굽기가 둘 다 만든다 |

- 서버는 자기 섹터의 3×3(`view_sector_radius` 1) 안의 정보만 보낸다. 섹터 경계에 서 있어도 **최소 60m**가 보장되므로 무기 사거리는 60m를 넘지 않는다(넘는 값은 서버가 자른다).
- 화면 구석은 60m보다 멀리 보인다. 클라는 다른 캐릭터를 기준점(나 또는 관전 대상)에서 수평 **58m 밖이면 숨기고 56m 안에서 다시 보인다**(`GameController.UpdateDistanceCull`).
- 거리 안개: 캐릭터 앞 수평 40m부터 짙어져 58m에서 다 가린다. 색 `#D9D9D9`, 카메라 배경도 같은 단색. 흐릿하게라도 보이는 적은 사거리 안이다.
- 벽은 이동과 총알만 막고 정보 송신은 막지 않는다. 벽 뒤를 가리는 시야 안개(`FogOfWar`)는 코드만 있고 붙이지 않는다.

### 3.2 지명 · 거점

지명 15곳이 위치 표기, 파밍 등급, 진영전 거점을 겸한다. **어떤 위치의 지명 = 가장 가까운 지명**(보로노이, 같으면 번호가 작은 쪽, `GameSession.RegionLabel`).

| r | 지명 | 위치 (x, z) | 파밍 등급 | 진영전 시작 소유 | 이웃 r |
|---|---|---|---|---|---|
| 0 | 중앙 연구기지 | 640, 680 | 상 | 중립 | 1 9 12 5 |
| 1 | 대형 막사 | 300, 935 | 상 | A | 10 13 11 0 |
| 2 | 좌초한 쇄빙선 | 1080, 330 | 상 | B | 6 4 5 |
| 3 | 통신 기지 | 1040, 980 | 중 | B | 4 12 14 |
| 4 | 연료 저장소 | 1165, 660 | 중 | **B 본진** | 2 5 3 |
| 5 | 발전소 | 950, 500 | 중 | B | 0 2 4 |
| 6 | 보급항 | 900, 170 | 중 | 중립 | 7 2 |
| 7 | 빙상 활주로 | 540, 270 | 중 | 중립 | 8 9 6 |
| 8 | 펭귄 마을 | 235, 290 | 중 | A | 10 7 |
| 9 | 버려진 기지 | 420, 455 | 중 | A | 10 7 0 |
| 10 | 얼음 미로 | 185, 640 | 중 | **A 본진** | 1 8 9 |
| 11 | 천문대 | 620, 1130 | 중 | 중립 | 1 14 12 13 |
| 12 | 시추 기지 | 905, 850 | 중 | 중립 | 0 3 11 |
| 13 | 고래 무덤 | 225, 1130 | 하 | A | 1 11 |
| 14 | 빙산 해변 | 1120, 1165 | 하 | B | 3 11 |

지형은 완전한 평지다. 바깥은 바다이고 균열(물) 3곳, 다리 4개, 얼음 호수 1곳이 있다. 실내 건물 17채는 천장이 없고 벽 두께 2m, 높이 7m, 문·틈은 7m 이상이다.

### 3.3 판정 맵 (BMP)

`map/antarctic/out/obstacles.bmp`. 1픽셀 = 1m × 1m 칸, 이미지 왼쪽 아래 = 월드 (0,0), 위쪽 = +Z. 무압축 1/4/8/24/32비트. **굽기 결과물이므로 직접 고치지 않는다.**

판정은 아래 순서로 한다. 서버 `ObstacleMap`과 클라 `ObstacleMapImporter`가 같은 규칙을 쓴다.

| 순서 | 종류 | 색 조건 | 판정 | 칸 값(해시) |
|---|---|---|---|---|
| 1 | 파괴 가능 엄폐물 | R ≥ 150, G ≤ 100, B ≤ 100 | 멀쩡하면 이동·총알 차단, 파괴되면 통과(3.6) | 3 + level × 16 |
| 2 | 깃발 마커 | B ≥ 150, R ≤ 100, G ≤ 100 | 빈 칸. 그 거점의 깃발 위치를 덮어쓴다(남극 맵에는 없음) | 4 |
| 3 | 부활 거점 마커 | G ≥ 150, R ≤ 100, B ≤ 100 | 빈 칸. 무시하고 경고만 남긴다 | 8 |
| 4 | 언덕·절벽(갈색) | R 100~140, G 60~100, B 20~60 | 벽 | 2 |
| 4 | 물(파랑) | R ≤ 100, G 120~200, B ≥ 180 | 낮은 엄폐물(이동만 차단). 올라설 수 없다 | 1 |
| 4 | 다리(황토) | R 170~230, G 130~190, B 70~130 | 빈 칸 | 0 |
| 5 | 벽 | 밝기 < 64 | 이동·총알 차단 | 2 |
| 5 | 낮은 엄폐물 | 64 ≤ 밝기 < 224 | 이동 차단, 총알은 높이에 따라 통과(5.4) | 1 |
| 5 | 빈 칸 | 밝기 ≥ 224 | – | 0 |

- 밝기 = `(299R + 587G + 114B) / 1000`. 맵 밖은 벽으로 본다.
- 파괴 가능 엄폐물의 단계 `level = 1 + (R − 150) × 9 / 105`(정수, 1~10), 체력 = level × 10. 같은 색으로 상하좌우 이어진 칸 묶음이 1개이고, id는 z → x 순서로 처음 만난 묶음부터 0, 1, 2….
- **해시**: 칸 값을 z → x 순서로 FNV-1a 32bit. 서버가 `SC_ENTER_GAME.MapHash`로 보내고, 클라 값과 다르면 화면에 경고가 뜬다. 서버가 맵을 못 읽으면 0. 현재 맵은 `0x5307E877`(벽 91,547칸, 낮은 엄폐물·물 510,734칸, 파괴 가능 14,592칸 = 228개).
- **올라설 수 없는 벽은 화면 높이 7m 이상**(`ObstacleMap.BlockingWallMinHeight`)으로 세워 낮은 구조물(1.0~1.2m)과 헷갈리지 않게 한다. 곡사의 벽 판정도 7m다(5.5).

### 3.4 높이 필드

- `out/floor.raw`(칸마다 u8, 0.1m 단위, z = 0 줄부터) = 올라설 수 있는 낮은 엄폐물의 윗면 높이. 현재 1.0 / 1.1 / 1.2m, 30,674칸, 해시 `0x9E89B26D`.
- 서버는 `floor_map` 설정(비우면 `obstacle_map`과 같은 폴더의 `floor.raw`)으로 읽고, 클라는 `Resources/Map/floor_map.bytes`(임포터가 복사)를 쓴다. 해시가 `SC_ENTER_GAME.FloorHash`와 다르면 경고.
- 파괴 가능 엄폐물·물·벽 위에는 올라설 수 없다.

### 3.5 전체 맵 (M)

- M으로 열고 닫으며 Esc로도 닫는다. 휠 1~8배 줌(가리킨 지점 고정), 좌클릭 끌기로 이동, 열 때마다 1배로 초기화. 열려 있는 동안 쏘지 않는다. 연습장에는 없다.
- 표시: 지형, 지명, 내 위치, 카메라 범위, 파티원.
  - 생존전: 지금 원(파랑), 다음 원(흰색), 비행 경로(노란 점선).
  - 진영전: 거점 영토 색, 전선(흰 선), 연결표 점선(소유가 다른 이웃은 노랑), 깃발과 점령 게이지, 고립 남은 초, 부활 거점.
- 적 위치는 표시하지 않는다.

### 3.6 파괴 가능한 엄폐물

| 항목 | 규칙 |
|---|---|
| 모양 | 현재 맵은 8 × 8m 상자(`Resources/Map/CoverCrate`, 높이 2.4m), 체력 80 |
| 피해 | 무기 피해 × `cover_damage_mult`(0.33, 최소 1). 탄은 엄폐물에서 멈춘다. 폭발은 거리 감쇠 후 같은 배율 |
| 파괴 | 바닥 잔해만 남고 이동·총알 모두 통과 |
| 재생 | 파괴 `cover_regen_ms`(30초) 뒤. 그 칸에 살아 있는 플레이어가 있으면 비킬 때까지 기다린다(0.5초마다 확인). 생존전 판 시작·끝, 진영전 초기화 때 모두 재생 |
| 표시 | 가리킬 때만 체력 바. 파괴 상태면 재생 게이지와 남은 초 |
| 동기화 | 체력은 주변 3×3(`SC_COVER_HP`), 파괴·재생은 방 전체(`SC_COVER_STATE`). 방마다 상태가 따로다 |

스폰 위치 찾기와 더미의 이동은 파괴 여부와 관계없이 막힌 것으로 본다.

### 3.7 맵을 고칠 때

1. `map/antarctic/antarctic_v1.json`을 고치고 `python bake_antarctic.py` 실행. 모델을 고쳤으면 `node build_models.js`도. 판정 BMP, 높이, 배치, 파밍 지점, 자기장, 검수 결과, 지명 표가 나온다.
2. 낮은 엄폐물이 바뀌었으면 `server/GameServer/test/height_vectors.json`을 다시 만든다(`test/height_vectors_gen.cpp`).
3. 서버와 더미를 빌드한다.
4. Unity `Blockov/Map/Antarctic - Apply to TestArena (game)` → WebGL 재빌드. 명령줄 빌드(`BlockovBuild.ImportAndBuildWebGL`)는 적용까지 자동.

- 모델 교체는 `Assets/MapAssets/Antarctic/MapAssetCatalog.asset`의 칸만 바꾼다. 다른 폴더의 에셋을 넣은 칸은 덮어쓰지 않는다.
- 원본 형식과 배치 규칙은 `map/antarctic/README.md`.
- `map/v11/`(섬 맵 960×480)은 **옛 서버 테스트 전용**이다. 컴파일 옵션 `BLOCKOV_MAP_V11`로 만든 서버만 쓴다(17.3).

---

## 4. 캐릭터 · 조작

판정은 X-Z 원(반지름 0.5m, `character_radius`)이고, 탄 판정에만 몸통 높이를 쓴다(11.3). 최대 체력 300(`max_hp`), 생존전에는 자연 회복이 없다.

### 4.1 입력

| 입력 | 동작 |
|---|---|
| WASD | 이동(지금 시점의 방향 기준) |
| 같은 방향키 두 번 | 구르기 (4.5) |
| Space | 점프 (4.6). 비행기에서는 뛰어내리기 |
| Shift(누르고 있기) | 슬라이딩 (4.7) |
| 마우스 / 좌클릭 | 조준 / 사격. 누르고 있으면 연사, 유탄발사기는 길게 누르면 곡사 |
| E | 쿼터뷰 ↔ 숄더뷰 (저격총은 조준경) |
| 우클릭 끌기 / Z · C | 쿼터뷰 회전 |
| 1 · 2 / 3 / 4 | 주무기 1 · 2 / 권총 / 투척 |
| Q | 방금 들었던 총으로. 없으면 다른 주무기 → 권총. 투척을 들고 있으면 총으로 |
| 7 / 8 / 9 | 물고기 / 오징어 / 새우 |
| F | 줍기 · 가방 열기 · 아군 살리기 · 진열대 · 비행기에서 뛰어내리기 |
| Tab | 장비창 · 인벤토리 |
| M / Esc | 전체 맵 / 창 닫기, 마우스 잠금 풀기 |
| ← / → | 관전 대상 바꾸기 (사망 중) |
| H / F3 | 조작법 패널 / 레이턴시 표시 |
| Alt+`[` `]`, Alt+P, Alt+`-` `=` | 디버그: 줌, 카메라 기본값, 커서 감도 (화면 안내 없음) |

### 4.2 시점

| 항목 | 쿼터뷰 | 숄더뷰 | 저격총 조준경 |
|---|---|---|---|
| 투영 | 원근, 세로 시야각 40°, 피치 25° | 원근 60° | 1인칭 20°, 둘레 어둡게 |
| 자리 | 캐릭터 중심(보이는 반경 15m) | 뒤 5m, 오른쪽 1.2m, 높이 1.8m | 눈 높이 1.6m |
| 조준 | 가상 커서 | 화면 가운데 | 화면 가운데 |
| 회전 | 우클릭 끌기 0.25°/px, Z·C 90°/초 | 마우스 0.12°/px, 피치 ±35° | 감도 × 20/60 |
| 비고 | | 벽·바닥에 가리면 카메라를 당긴다 | 이동 × 0.3, 흔들림 0 |

- **조준점** = 화면 레이가 처음 닿는 바닥·윗면·벽·적 몸통(`CameraRig.ScreenAimPoint`). 두 시점이 같은 레이캐스트를 쓴다.
- **E 전환**: 0.3초 동안 캐릭터를 중심으로 도는 궤도 보간(`CameraRig.Transitioning`). 쿼터뷰 → 숄더뷰는 지금 화면 방향 그대로 들어가고, 돌아올 때도 숄더뷰 방향을 유지한다. 선택은 `PlayerPrefs`에 저장된다.
- 조준경은 숄더뷰 상태에서 무기군이 저격총일 때만 켜진다. 조준경 없이 쏘는 저격총은 흔들림 ±30°다.
- 터치·사망·전체 맵에서는 쿼터뷰, 슬라이딩 중에는 E 설정과 상관없이 숄더뷰다.

### 4.3 마우스 잠금 · 가상 커서

- 게임 화면을 클릭하면 두 시점 모두 마우스를 잠근다(Pointer Lock). 쿼터뷰 커서는 게임이 그리는 가상 커서(`VirtualCursor`)다. **실제 커서 위치(`Mouse.position`) 대신 `VirtualCursor.Position`을 쓴다.** 감도 0.2~4.0(기본 1.0).
- 잠금을 푸는 상태: 전체 맵, 장비창·가방 창, 사망·관전·결과 화면, 글자 입력, 비행기, 타이틀, 끊김, 터치.
- Esc로 풀리면 "화면을 클릭하면 계속합니다"가 뜬다. 다시 잠그는 클릭은 사격으로 치지 않고, 버튼을 한 번 뗄 때까지 쏘지 않는다.
- **WebGL 주의**: `stickyCursorLock` 때문에 브라우저가 잠금을 풀어도 `Cursor.lockState`는 Locked로 남는다. 그래서 `CameraRig.PointerLocked`는 `document.pointerLockElement`까지 확인하고, 다시 잠글 때는 jslib에서 `requestPointerLock`을 직접 부른다(`BlockovClipboard.jslib`).

### 4.4 이동 속도

`걷기 = move_speed(5 m/s) × 무기 이동 배율 × 방탄판·발 배율 × 둔화 × 민병대(진영전)`

| 상태 | 속도 |
|---|---|
| 음식 먹는 중 | 걷기 × 0.5 (취식보행이면 그대로) |
| 조준경 | 걷기 × 0.3 |
| 기관총 사격 · 유탄 곡사 조준 | 이동·구르기 불가. 점프는 가능, 경량화 기관총은 이동 가능 |
| 빈사 | 1.6 m/s |
| 슬라이딩 최대 | 걷기 × `sprint_multiplier`(3.2) × 지느러미 배율. 배율이 없으면 16 m/s |
| 생존전 낙하 | 수평 18 m/s |

둔화·먹는 중·조준경 감속은 클라가 적용하고 서버는 검사하지 않는다. 스태미나 코드는 남아 있지만 소모량이 0이라 제한이 없다.

### 4.5 구르기

- 같은 방향키를 **0.22초**(`GameSession.DoubleTapSeconds`) 안에 두 번. 사이에 다른 방향키를 누르면 처음부터 센다. 방향은 두 번째로 누른 순간의 이동 입력. 슬라이딩 중에는 세지 않는다.
- **거리 9m, 0.6초**, 횟수·쿨타임 없음. 무적이 아니며 구르는 동안 이동·사격·먹기 불가. 이동 속도 배율과 무관하고, 스프링 발이면 거리만 늘고, 오리발이면 구를 수 없다.
- **단계는 비율**이다: 앞 1/3 시간(0.2초)에 거리의 절반(엎드리기), 남은 2/3에 나머지 절반(미끄러지며 일어나기). 클라 `GameSession.Roll*` = 서버 `GameProtocol.h` `ROLL_*` = 더미 — **함께 고칠 것**.
- 0.25m 단위로 나아가다 막히면 그 앞에서 멈춘다. 걸린 시간은 같다. 도착점은 서버가 계산하고 위치 이력에 단계 꺾임마다 기록한다.
- 땅이나 윗면에서만 구를 수 있고, 끝에서 발밑이 낮으면 떨어진다.
- 구른 뒤 첫 이동이 서버 도착점과 1m(+ 지난 시간만큼의 이동 거리) 넘게 다르면 보정한다. 위반으로 세지 않는다.
- 구르기 시간을 사람마다 다르게 하려면 `SC_ROLL`에 시간을 추가해야 한다. 지금 원격 화면은 상수를 쓴다.

### 4.6 점프 · 높이

| 설정 = 클라 상수 | 값 |
|---|---|
| `jump_velocity` / `gravity` | 7 m/s / 16.33 m/s² (최고 1.5m, 체공 0.86초) |
| `step_height` | 0.4m (걸어서 오르는 높이 차) |
| `jump_cooldown_ms` | 600 (서버 여유 100ms) |
| `height_tolerance` | 0.3m (서버 허용 오차) |

- 낮은 엄폐물(1.0~1.2m)은 점프로 올라서고, 윗면끼리 0.4m 이하 차이는 걸어서 건넌다. 윗면에서 걸어 나가면 떨어진다.
- 공식은 서버 `ObstacleMap::StepMove` = 클라 `ObstacleMap.StepMove`: 0.25m·0.05초 조각마다 중력 → 칸 진입 검사 → 착지 또는 낙하. 발밑 높이 = 반지름 0.4m 원과 겹치는 칸 윗면의 최댓값. 공통 벡터 `height_vectors.json`으로 비교한다(Unity `Blockov/Test/Height Vectors`).
- **y는 클라가 보내지 않는다.** 서버가 이동 경로로 계산한다(11.1).

### 4.7 슬라이딩

펭귄이 배로 미끄러진다. 서버는 최대 속도와 사격만 검사하고 나머지는 클라 상수(`GameSession.Slide*`)다.

- **시작**: 땅에서 이동 입력이 있을 때 Shift를 누르고 있으면 바로. 구르는 중·공중이면 끝난 뒤.
- **조작(자동차식)**: W 가속, S 브레이크(후진 없음), 손을 떼면 천천히 감속, A/D 회전. A·S·D로 출발하면 누른 키를 바꿀 때까지 그 방향으로 가속한다. 공중에서는 속도가 그대로이고 방향만 돈다. 벽에 부딪히면 막힌 성분만큼 느려지고 벽을 따라간다.
- **끝**: Shift를 떼면 걷기 × 1.05까지 빠르게 감속한다(꼬리).

| 상수 | 값 |
|---|---|
| 시작 속도 | 2 m/s |
| 가속도 | (0.824 + 0.0981 × (속도 − 2)) × 아이템 배율. 기본값이면 16 m/s까지 약 10초 |
| 손 뗀 감속 / 브레이크 / 꼬리 | 1.5 / 18 / 26 m/s² |
| 회전 | 최대 120°/초 (4 m/s 이상에서 최대) |

- **사격 제한**: 슬라이딩과 꼬리 동안 사격·투척 불가. 서버도 마지막 이동 속도가 걷기 × 1.3을 넘으면(300ms 안의 이동) 사격을 위반 없이 버린다.
- 먹는 중·빈사·낙하·넉백·기관총 사격 중에는 슬라이딩할 수 없다.
- **카메라**: 캐릭터 뒤 6.5m, 마우스로 자유롭게 둘러본다(진행 방향은 A/D로만).
- **속도감 연출(내 화면만)**: 14 m/s에서 시작해 16 m/s에서 가장 세다. 시야각 +20°, 카메라 1.2m 더 뒤로, 떨림 5cm, 화면 가장자리 속도선, 바람 소리, 눈가루. 도는 쪽으로 몸이 최대 25° 기운다.
- 패킷에 슬라이딩 표시가 없어 원격 화면은 움직임으로 추정한다(`RemoteCharacter.LooksSliding`: 걷기 × 1.15 초과, 또는 느리지만 보는 방향 = 가는 방향).

### 4.8 모바일

- WebGL 템플릿은 `Assets/WebGLTemplates/Blockov`(창 전체 캔버스, Unity 로고 없음).
- 가로 화면에서만. 세로면 회전 안내가 덮는다. 터치가 한 번이라도 있으면 `TouchControls`가 켜진다.
- 왼쪽 절반 = 이동 스틱(끝까지 밀면 슬라이딩, 스틱 방향으로 회전), 오른쪽 절반 = 조준 스틱(35% 넘게 밀면 사격).
- 버튼: 구르기, 점프, F, 1(주무기 1), 2(총 돌려 들기 = Q), 7(물고기), 지도. **투척·오징어·새우 버튼은 아직 없다.**

### 4.9 펭귄 애니메이션

- 클립 가져오기는 **클립 자신의 뼈대로 아바타를 만든다**(CreateFromThisModel). 펭귄 아바타 복사(CopyFromOther)로 바꾸면 몸이 꼬인다.
- 컨트롤러와 슬라이딩·무기 자세 클립은 `Assets/Editor/PenguinAnimatorBuilder.cs`가 만든다. 직접 고치지 말 것. 명령줄 WebGL 빌드가 다시 만들고, 아바타를 만들지 못한 클립이 있으면 빌드를 실패시킨다.
- 레이어: Base(이동·점프·사망·슬라이딩), Upper(무기 교체: 0.15초 내림 → 모양 바꿈 → 0.22초 올림), Recoil(반동 더하기), Throw(투척, 상체만).
- 무기 자세 묶음 4개: 소총(소총·저격총·산탄총), 권총(투척 포함), 유탄발사기, 기관총. 묶음마다 8방향 걷기 블렌드.
- 걷기 재생 속도 = 실제 이동 속도 × 0.48(`CharacterModel.WalkPlaybackPerMps`).
- 투척: 누르는 동안 팔을 젖히고 떼면 던진다. 다른 사람은 `SC_LOB`를 받을 때 던지는 동작만 나온다.

---

## 5. 무기 · 폭발

### 5.1 무기 표 (`weapons.txt`)

서버 `server/GameServer/weapons.txt`가 **유일한 원본**이다. 입장할 때 `SC_WEAPON_DEFS`로 보내므로 수치를 바꿔도 클라를 다시 빌드할 필요가 없다. 연습장용 사본 `Assets/Resources/Data/weapons.txt`는 에디터가 자동으로 맞춘다(`WeaponTableSync`).

```
id name damage range speed intervalMs radius magazine reloadMs spreadDeg pellets pierce
   jitterDeg durability slot movePct spinUpMs kind blastRadius fuseMs class
```

| 열 | 뜻 |
|---|---|
| damage / pellets | 산탄 1개의 피해 / 한 번에 나가는 수(≤ 8). 폭발 무기는 중심 피해 |
| intervalMs | 쿨타임 |
| spreadDeg / jitterDeg | 산탄 전체 확산각 / 발사 방향 흔들림 ± |
| slot | 1 주무기, 2 권총, 5 투척 |
| movePct | 들고 있을 때 이동 속도 % |
| kind | 0 직사, 1 유탄, 2 수류탄, 3 연막탄 |
| class | 무기군: 1 권총, 2 산탄총, 3 저격총, 4 기관총, 5 소총, 6 유탄발사기. **무기 종류는 id가 아니라 이 값(`WeaponDef.Cls`)으로 구분한다** |
| magazine, reloadMs, durability, spinUpMs | 모두 0(쓰지 않음). 코드는 남아 있다 |

### 5.2 총 18종 (체력 300 기준)

id 규칙: 균형 1~6, 화력 = 100 + 무기군, 속사 = 110 + 무기군. 사거리는 모두 60m(유탄 곡사 최대 거리 = 59 − 폭발 반경).

| id | 이름 | 피해 | 쿨타임(초) | DPS | 흔들림 | 이동 | 탄속 |
|---|---|---|---|---|---|---|---|
| 105 | 화력 소총 | 40 | 0.34 | 118 | ±2° | −10% | 200 |
| 5 | 균형 소총 | 25 | 0.20 | 125 | ±2° | −5% | 200 |
| 115 | 속사 소총 | 18 | 0.14 | 129 | ±2° | 0 | 200 |
| 104 | 화력 기관총 | 40 | 0.17 | 235 | ±3° | −25% | 200 |
| 4 | 균형 기관총 | 25 | 0.10 | 250 | ±3° | −20% | 200 |
| 114 | 속사 기관총 | 18 | 0.07 | 257 | ±3° | −15% | 200 |
| 101 | 화력 권총 | 80 | 0.62 | 129 | ±1° | +5% | 100 |
| 1 | 균형 권총 | 54 | 0.40 | 135 | ±1° | +10% | 100 |
| 111 | 속사 권총 | 36 | 0.26 | 138 | ±1° | +15% | 100 |
| 102 | 화력 산탄총 | 46×5 | 1.50 | 153 | 퍼짐 12° | −5% | 300 |
| 2 | 균형 산탄총 | 34×5 | 1.00 | 170 | 퍼짐 12° | 0 | 300 |
| 112 | 속사 산탄총 | 22×5 | 0.60 | 183 | 퍼짐 12° | +5% | 300 |
| 103 | 화력 저격총 | 230 | 3.20 | 72 | ±30° | −20% | 400 |
| 3 | 균형 저격총 | 160 | 2.20 | 73 | ±30° | −15% | 400 |
| 113 | 속사 저격총 | 105 | 1.30 | 81 | ±30° | −10% | 400 |
| 106 | 화력 유탄발사기 | 180 | 2.70 | 67 | ±1° | −15% | 35 |
| 6 | 균형 유탄발사기 | 140 | 2.00 | 70 | ±1° | −10% | 35 |
| 116 | 속사 유탄발사기 | 100 | 1.35 | 74 | ±1° | −5% | 35 |

- 폭발 반경: 유탄 화력 4.5 / 균형 4 / 속사 3.5m. 저격총 ±30°는 조준경 없이 쏠 때만.
- **밸런스 원칙**
  - 화력 = 한 발이 세고 느림, 이동 −5%p. 속사 = 약하고 빠름, 이동 +5%p.
  - 기관총 = 같은 접두어 소총과 피해가 같고 쿨타임이 절반, 쏘는 동안 제자리.
  - 권총 = 다 맞히면 같은 접두어 소총보다 DPS가 약 8~10% 높지만 탄이 느리고 가늘다.
- **한 발로 죽지 않는다**: 최강 악세서리 조합 × 경량 방탄판 × 총잡이 첫 발 + 기폭까지 합쳐도 최대 285. 서버가 시작할 때 `WeaponTable::OneShotCheck`로 검사해 넘으면 `[weapons] ... one shot` 경고를 남긴다.

### 5.3 쿨타임 · 전환

- 쿨타임은 **총 칸(주무기 1, 권총, 주무기 2)마다 따로** 돈다. 총을 바꿔도 이어서 돌고, 바꾼 직후 0.15초는 쏠 수 없다.
- 서버 `SlotCooldownOk`: 쿨타임 400ms 이상 무기는 예정보다 250ms 넘게 일찍 온 사격을 위반 없이 버린다. 400ms 미만은 사격 토큰(11.2)만 본다.

### 5.4 발사 방향 · 산탄 · 탄 높이

- 발사 방향 = 조준 방향 + 무작위 흔들림. 클라는 흔들림을 적용한 방향을 `CS_FIRE.Dir`로 보낸다.
- 산탄 i의 각도 = `(PelletRand(SpreadSeed, i) − 0.5) × SpreadDeg`. 시드를 그대로 전달하므로 사수와 관찰자가 같은 산탄을 그린다. 클라와 더미가 같은 식(32비트 부호 없는 연산)을 쓴다.

```
h = ((seed+1)*73856093) ^ ((i+1)*19349663)
h ^= h >> 13;  h *= 0x5bd1e995;  h ^= h >> 15
return (h & 0xFFFF) / 65536
```

- **탄 높이**: 총구 = 발 + 1.3m. 수평 거리 d에서 `발 y + 1.3 + Slope/100 × d`. `Slope`는 int8(tan × 100), ±60으로 자른다.
- **기울기** = (조준점 높이 − 총구 높이) / 조준 거리. 1.5m 안이면 0.
  - 쿼터뷰에서 바닥을 가리키면 조준 높이 = 그 바닥 + 1.3m → 같은 높이끼리는 수평 사격.
  - 숄더뷰·조준경은 레이가 닿은 실제 높이.
- **탄이 멈추는 곳**: 벽과 멀쩡한 파괴 가능 엄폐물은 높이와 상관없이 막는다. 바닥과 낮은 엄폐물은 탄 높이가 그 윗면보다 낮아지는 지점에서 막는다. 수평 사격은 낮은 엄폐물을 넘는다(서버·클라 `BulletGroundStop`).
- 다른 사람의 탄(`SC_FIRE`)은 연출일 뿐 판정하지 않는다.

### 5.5 유탄발사기 · 투척

| 무기 | 조작 | 규칙 |
|---|---|---|
| 유탄발사기 | 0.2초 미만 클릭 = **직사** | 적·벽·엄폐물·바닥·사거리 끝에서 폭발 |
| 유탄발사기 | 길게 누르기 = **곡사** | 착탄 거리가 4m ↔ 최대를 2.4초 주기로 오간다. 떼는 순간의 거리로 발사. 누르는 동안 이동 불가 |
| 수류탄(id 7) | 4로 들고 누르는 동안 궤적, 떼면 투척 | 중심 피해 220, 사거리 30m, 반경 4.5m, 착탄 1.2초 뒤 폭발 |
| 연막탄(id 8) | 〃 | 사거리 30m, 반경 6m, 착탄 0.5초 뒤 연기 20초(`smoke_ms`) |

- 투척 간격 0.8초(`throw_cooldown_ms`). 칸이 비면 인벤토리의 같은 종류로 채우고, 다 쓰면 총으로 돌아간다. 착탄 범위 원은 보여 주지 않는다.
- **곡사 경로**(서버 `ObstacleMap::LobLanding` = 클라): 발 + 1.3m에서 시작해 꼭대기 `max(2m, 거리 × 0.35)`인 포물선. 벽 칸을 7m보다 낮게 지나면 벽에 맞는다. 유탄은 맞은 높이에서 폭발하고, 투척은 벽 앞 바닥으로 떨어진다. 높게 지나면 벽을 넘는다.
- 비행 시간 = 0.6초 + 0.8초 × 거리/사거리.
- 직사 폭발은 서버가 도착 시각 + 150ms로 예약하고, 그 전에 명중 보고가 오면 보고된 지점에서 바로 터뜨린다.
- 연막은 피해·넉백이 없고 탄도 막지 않는다. 연기 너머 적은 이름표·체력·조준선 강조가 사라지고, 더미는 연기를 지나는 시선을 막힌 것으로 본다.

### 5.6 폭발 · 넉백

- 폭발 순간의 서버 위치로 판정한다(되감기 없음). 거리는 3D(캐릭터 발 + 1m 기준)이고, 벽이나 멀쩡한 엄폐물에 가리면 피해가 없다.
- 피해 = 중심 피해 × `(1 − 0.7 × 거리/반경)`, 끝에서 30%(`blast_min_mult`). 본인은 × 0.5(`self_blast_mult`).
- **아군도 피해를 입지만** 처치·빈사 공로와 피해 통계는 없고, 화상·둔화도 걸지 않는다.
- **넉백**: 중심 바깥으로 `6m × (1 − 거리/반경)`(1m 미만이면 없음)을 0.3초 동안. 도착점은 서버가 `StepMove`로 계산한다(벽 앞에서 멈추고 구조물 끝에서 떨어짐). 밀리는 동안 온 이동은 무시하고, 먹기·점령·살리기는 취소된다.

---

## 6. 아이템 · 장비

### 6.1 아이템 표 · 장비 칸

`items.txt`(`id name cat stack level v1 v2`)의 87종을 `SC_ITEM_DEFS`로 보낸다.

| cat | 종류 | cat | 종류 |
|---|---|---|---|
| 1 | 총 (id = 무기 id) | 6 | 무기 악세서리 (28종) |
| 2 | 투척 | 7 | 방탄복 악세서리 (6종) |
| 3 | 소모품 | 8 | 가방 악세서리 (4종) |
| 4 | 방탄복 | 9 | 보조장비 (20종) |
| 5 | 가방 | | |

cat 6~9는 `v1` = 효과 번호(`FX_*`), `v2` = 수치. 등급은 level 1 하 / 2 중 / 3 상 / 0 없음.

| 장비 칸 (패킷 순서) | 내용 | 악세서리 칸 |
|---|---|---|
| 0 W1 · 5 MAIN2 | 주무기 1 · 2 | 2 |
| 1 W2 | 권총. 바꾸기만 되고 버릴 수 없다 | 2 |
| 2 투척 | 수류탄 또는 연막탄 한 묶음(3개) | – |
| 3 방탄복 | Lv1~3 | 1 |
| 4 가방 | Lv1~3: 인벤토리 +4 / +8 / +12칸 | 1 |
| 6 · 7 | 보조장비 2칸 | – |

- 장착 슬롯 번호(`CS_SWITCH_WEAPON`)는 1 주무기 1, 2 권총, 4 주무기 2.
- 인벤토리 = 6칸(`inventory_base_slots`) + 가방. 같은 아이템은 stack까지 겹친다. **총은 인벤토리에 들어가지 않는다.**

| 시작 장비 | 내용 |
|---|---|
| 생존전 | 균형 권총 + 물고기 2 (+ `br_grenades` 0, `br_start_items`) |
| 진영전 입장·부활 | 균형 권총 + 물고기 2 + 수류탄 1 (+ `start_items`) |

### 6.2 옮기기 (`CS_ITEM_MOVE`)

- **서버 권위**이며 클라는 예측하지 않는다. 서버가 상태를 복사해 바꾼 뒤 칸 수·종류가 맞지 않으면 되돌린다(위반 아님). 결과는 항상 `SC_INVENTORY`.
- 위치 값:

| 값 | 뜻 |
|---|---|
| 0..31 / `0x3F` | 인벤토리 칸 / 인벤토리 아무 곳 |
| `0x40 + e` | 장비 칸 e |
| `0x60 + e×4 + k` | 장비 칸 e의 k번째 악세서리 |
| `0x80 + i` / `0xFE` | 열어 둔 가방의 i번째 / 가방 아무 곳 |
| `0xFC` | 바닥에 버리기 |
| `0xFF` | 알아서(장착·줍기·넣기) |

- **알아서** 규칙
  - 주무기: 빈 칸 → 들고 있는 주무기 칸 → 1번. 권총은 권총 칸.
  - 악세서리: 들고 있는 총부터 빈 칸을 찾고, 같은 효과의 낮은 등급이 있으면 바꾼다.
  - 투척·방탄복·가방: 칸이 비었으면 장착, 아니면 인벤토리.
- 같은 효과의 악세서리 두 개는 등급이 달라도 안 되고, 직사포 + 곡사포도 안 된다. 보조장비는 같은 부위(지느러미·발·부리·깃털) 두 개가 안 된다.
- 총을 버리거나 바꾸면 끼운 악세서리가 따라간다.
- **장비창(Tab)**: 끌어서 옮기기, 우클릭·두 번 클릭 = 알아서, 창 밖에 놓기 = 버리기, 마우스를 올리면 설명. 열려 있어도 이동은 된다.

### 6.3 악세서리

여러 배율은 곱한다. 계산식은 서버 `WeaponTable::Stats` = 클라 `GameSession.StatsOf` — **함께 고칠 것**.

| 끼우는 곳 | 이름 | 효과 (하 / 중 / 상) |
|---|---|---|
| 모든 총 | 공격력 | 피해 +4 / 6 / 8% |
| | 쿨타임 감소 | 쿨타임 −4 / 6 / 8% |
| | 소이탄 | 명중하면 화상 +1 |
| | 기폭 | 화상 4 이상인 적을 맞히면 화상을 없애고 화상 × 2 추가 피해 |
| | 끈끈이 | 0.5초 둔화 6 / 9 / 12% |
| 산탄총 | 집탄 | 퍼짐 −15 / 20 / 25%, 피해 −10% |
| 저격총 | 속사 | 쿨타임 −30 / 35 / 40%, 피해 −20% |
| 기관총 | 경량화 | 쏘면서 이동, 피해 −20% |
| 유탄발사기 | 직사포 | 직사만, 피해 +30% |
| | 곡사포 | 곡사만, 폭발 반경 +30%, 피해 −10% |
| 권총 | 총잡이 | 권총으로 바꾼 뒤 첫 발 피해 +30% |
| | 기동 타격 | 들고 있는 동안 이동 +3 / 6 / 9% |
| | 테이저건 | 0.5초 둔화 50%, 피해 −60%, 쿨타임 +1초 |
| 소총 | 기동 타격 | 들고 있는 동안 이동 +2 / 4 / 6% |
| 방탄복 | 중량 방탄판 | 받는 피해 −10 / 15 / 20%, 이동 −20% |
| | 경량 방탄판 | 이동 +3 / 5 / 7%, 받는 피해 +10% |
| 가방 | 물고기 / 오징어 / 새우 어항 | 최대 소지량 +3 / +1 / +2 |
| | 물고기 수집가 | 물고기 +10, 오징어·새우 소지 불가 |

방탄판은 방탄복을 입고 있으면 내구도가 0이어도 적용된다.

### 6.4 보조장비

| 부위 | 이름 | 효과 | 처리 |
|---|---|---|---|
| 지느러미 | 가속 | 슬라이딩 가속 +10 / 20 / 30% | 클라 |
| | 최고 속도 | 슬라이딩 최고 속도 +10 / 15 / 20% | 서버 |
| | 슬로우 스타터 | 최고 속도 +30%, 가속 −30% | 서버·클라 |
| 발 | 스프링 | 구르기 거리 +15% | 서버 |
| | 오리발 | 걷기 +10%, 구르기 불가 | 서버 |
| | 맨발로 걷기 | 걷기 +2 / 4 / 6% | 서버 |
| | 취식보행 | 먹는 동안 느려지지 않음 | 클라 |
| 부리 | 편식 | 물고기 회복 +20%, 먹는 속도 +15%, 오징어·새우 사용 불가 | 서버 |
| | 빨리 먹기 | 먹는 속도 +10% | 서버 |
| | 잡식 | 물고기·오징어 회복 +10% | 서버 |
| 깃털 | 젖은 깃털 | 화상을 입지 않음, 둔화 시간 +20% | 서버 |
| | 기름진 깃털 | 둔화 면역, 화상 피해 2배 | 서버 |
| | 배치기 | 걷기 기준 속도(5 m/s) × 1.5보다 빠르게 부딪힌 적 1명에게 50, 1초에 한 번 | 서버 |
| | 과시 | 처치하면 바로 체력 100 회복 | 서버 |

### 6.5 방탄복

| 레벨 | 받는 피해 | 내구도 |
|---|---|---|
| Lv1 / Lv2 / Lv3 | −10 / −20 / −30% | 300 / 450 / 600 |

- 총과 폭발에만 적용한다. 자기장·화상·기폭 추가 피해와 빈사 체력에는 적용하지 않는다. 최소 피해 1.
- 내구도는 **줄이기 전 피해**만큼 줄고, 0이면 감소 효과만 없어진다(입은 채로 남음). 바뀌면 본인에게 `SC_EQUIP_DUR`.

### 6.6 소모품 (`CS_USE_ITEM`)

| 이름 (키) | 회복 | 사용 시간 | 최대 소지량 |
|---|---|---|---|
| 물고기 (7) | 75 | 3초 | 5 |
| 오징어 (8) | 300 | 6초 | 2 |
| 새우 (9) | 20초에 걸쳐 120 | 1.5초 | 3 |

- 사격, 구르기, 점프, 무기 전환, 넉백, 자기장 피해가 사용을 취소한다. 체력이 가득이거나 공중이면 먹을 수 없다. 새우 효과는 겹치지 않는다.
- 최대 소지량을 넘으면 발밑에 떨어진다.
- 코드의 "붕대"(`bandage_*`, `CS_USE_BANDAGE`)는 물고기를 뜻한다. `CS_USE_BANDAGE`는 더미와 옛 테스트만 쓴다.

### 6.7 상태 이상 (`SC_STATUS`, 본인에게만)

- **화상**: 최대 5중첩. 1초마다 중첩 수만큼 피해(`burn_damage` 1)를 입고 1 줄어든다.
- **둔화**: 끈끈이와 테이저 각각 0.5초. 다시 맞으면 시간만 갱신하고, 둘 다 걸리면 강한 쪽만 적용한다.

### 6.8 바닥 아이템

- 3×3 섹터 시야로 보인다(`SC_GROUND_CREATE` / `SC_GROUND_DELETE`). F로 2.5m 안에서 가장 가까운 것을 줍는다(`CS_PICKUP`, 서버 여유 1m). 여럿이 동시에 주우면 먼저 도착한 요청만 성공한다.
- 주운 것은 "알아서" 규칙으로 들어간다. 주무기 두 칸이 차 있으면 들고 있는 것과 바꾸고 원래 총은 바닥에 놓인다. 다 못 넣은 개수는 제자리에 남는다.
- 버린 것은 발 주변 0.8~1.4m에 놓인다. 진영전에서는 60초 뒤 사라지고 생존전에서는 판이 끝날 때까지 남는다.
- 생존전 배치 규칙은 19.6.
- **화면**(`GroundItemManager`): 45m 안의 것만 만든다(50m 밖이면 없앰). 카메라를 보는 아이콘(총 1.15m, 나머지 0.85m) + 받침, 5m 안에서 이름표.
- **아이콘 87종**: `client/escape_from_blockov/Tools/icons/build_icons.py`가 `items.txt`에서 만든다(`Resources/Icons/item_icons.png`).
  - 테두리·칸 수 = 등급(하 흰색 1, 중 하늘 2, 상 금색 3).
  - 바탕판 = 종류(무기 악세서리 보라, 방탄복 파랑, 가방 갈색, 보조장비 초록).
  - 오른쪽 아래 동그라미 = 끼우는 곳.

### 6.9 사망 가방

- 죽은 자리에 가진 것을 모두 담은 가방이 생긴다. 권총은 기본 권총이 아니거나 악세서리가 있을 때만 들어간다. 줄 것이 없으면 만들지 않는다.
- 수명: 생존전은 판 끝까지(`br_bag_lifetime_ms` 0), 진영전은 60초(`bag_lifetime_ms`, 0이면 가방 없음).
- 2.5m 안에서 F를 **1초** 누르면 열린다(움직이면 취소). 여러 명이 함께 열 수 있고 먼저 도착한 요청만 성공한다. 비면 바로 사라진다. [모두 갖기] 지원. 최대 40묶음.

### 6.10 에어드랍 (꺼짐)

`airdrop_interval_ms` 0으로 꺼 두었다. 예고 → 투하 → 상자 열기 코드와 패킷(`SC_AIRDROP`, `SC_AIRDROP_FORECAST`)은 남아 있다. 다시 켜면 투하 위치 규칙과 내용물을 새 아이템에 맞게 다시 정해야 한다.

---

## 7. 공통 규칙

### 7.1 입장

- 타이틀 씬이 열리면 접속만 먼저 해 둔다. 첫 화면 버튼: **[생존전 시작]**(기본, Enter), [진영전], [진영전 파티], [연습장].

```mermaid
flowchart LR
    T[타이틀: 이름 입력] --> BR[생존전 시작] --> LB[생존전 대기실]
    T --> W[진영전] --> TS[진영 선택] --> G[본진 스폰]
    T --> P[진영전 파티] --> LO[로비: 코드·봇 추가] --> TS
    T --> PR[연습장: 오프라인]
```

- `CS_ENTER_GAME` → 버전·이름·토큰 확인 → 모드가 같은 방에 배정 → 입장 시퀀스(8.5). 새 플레이어는 주변 3×3에 스폰 이펙트와 함께 나타난다.
- 입장 직후 `CS_PING`을 200ms 간격으로 3회 보내 시각을 맞추고, `CS_HEARTBEAT` 60초 타이머를 켠다.

### 7.2 전투 · 피격

- 사수 클라가 탄(산탄 각각)을 시뮬레이션해 충돌을 판정한다. 히트 마커를 바로 보여 주고, 첫 항목 후 100ms 또는 29건이 차면 `CS_HIT_REPORT`로 보낸다.
- 서버는 `ViewTime + 탄 비행 시간`의 대상 위치를 이력에서 복원해 검증한다(11.3).
- **체력은 서버의 `SC_DAMAGE`로만 바뀐다**(예측하지 않음).
- 총알은 아군을 통과한다. 생존전에서는 나 말고 모두 적이다.

### 7.3 사망 · 관전

- 체력 0 → 진영전은 빈사(18.7), 생존전은 바로 탈락(19.5). 사망하면 가방이 생기고 2초 동안 쓰러지는 연출이 나온다. 연결은 끊지 않는다.
- 죽은 플레이어는 세계에 없는 **관전자**다. 관전 대상(없으면 사망 지점)이 있는 섹터의 3×3을 받는다.
- 관전 대상: 살아 있는 파티원 → 최근 5초 안에 교전한 무작위 플레이어 → 살아 있는 아무나 → 사망 지점. ←/→로 바꾸고, 대상이 죽거나 나가면 같은 순서로 자동 전환한다.

### 7.4 순위 표시

점수 상위 3명을 우상단에 표시한다. 정렬은 점수 → 먼저 달성 → PlayerID. 점수 규칙은 진영전 것(18.6)이며 생존전도 처치 점수만 쌓인다.

### 7.5 퇴장

섹터에서 제거하고 주변에 `SC_DELETE_CHARACTERS`를 보낸다. 생존전 판 중이면 탈락으로 센다. 재접속은 지원하지 않는다(새 입장).

---

## 8. 네트워크 프로토콜

### 8.1 공통 규칙

```
| Code(1) | Len(2) | RandKey(1) | CheckSum(1) | Payload(Len) |
  NetHeader 5B                                 Payload = WORD Type + 본문
```

- Code = 119(0x77). 암호화하지 않는다(`RandKey` = `CheckSum` = 0). 서버는 Code와 Len만 검사한다.
- 리틀 엔디안, `pack(1)`. **Len ≤ 512.** 넘는 목록은 나눠 보낸다.
- 받는 쪽은 타입별 길이를 확인하고 다르면 끊는다.
- 이름은 `WCHAR[12]` 고정 24B(UTF-16LE, 남는 칸 0). 12자가 꽉 차면 null이 없다.
- 방향은 정규화한 `(DirX, DirZ)`. 길이가 0.9~1.1 밖이면 거부한다.
- `AimAngle`은 도 단위, +X축 기준 반시계, [0, 360).
- 시각은 서버 시각(서버 시작 기준 ms, UINT32, wrap 허용, 부호 있는 차이로 비교).
- 높이(Y)는 BYTE, 0.1m 단위.
- PlayerID는 방 안에서 고유한 UINT32, 1부터(0 = 없음). sessionHandle은 노출하지 않는다.
- 타입 범위: C→S 3000~3099, S→C 3100~3199. 서버 `GameProtocol.h` = 클라 `NetProtocol.cs`. 서버 상수는 `PT_` 접두사(windows.h 매크로 충돌 회피).
- 버전 `GAME_PROTOCOL_VERSION` = `NetConst.ProtocolVersion` = **17**. 다르면 입장 거부. 바꾸면 `test/*.js`와 `Dummy.cpp`의 파싱도 함께 고친다.

### 8.2 Client → Server

크기는 Type 2B를 포함한다.

| 값 | 이름 | 본문 | 크기 |
|---|---|---|---|
| 3000 | CS_ENTER_GAME | UINT32 Version, WCHAR Name[12], BYTE Team, BYTE PartyMode(더미 전용, 사람은 무시), char PartyCode[6], BYTE DummyToken[16], BYTE Mode(0 진영전 / 1 생존전), BYTE Squad(0, 예약) | 56 |
| 3001 | CS_MOVE | float X, Z, VX, VZ, Aim, UINT16 MoveSeq, UINT32 SendTimeMs | 28 |
| 3002 | CS_FIRE | UINT32 ShotSeq, BYTE WeaponID, float OX, OZ, DX, DZ, UINT32 ViewTimeMs, BYTE SpreadSeed, INT8 Slope | 29 |
| 3003 | CS_HIT_REPORT | BYTE n, {UINT32 ShotSeq, BYTE Pellet, UINT32 TargetID, float HX, HZ}[n ≤ 29]. TargetID = PlayerID 또는 `0x80000000 \| CoverId` | 3 + 17n |
| 3004 | CS_PING | UINT32 ClientTimeMs | 6 |
| 3005 | CS_HEARTBEAT | – | 2 |
| 3006 | CS_ROLL | float StartX, StartZ, DirX, DirZ, UINT32 SendTimeMs | 22 |
| 3007 | CS_SWITCH_WEAPON | BYTE Slot (1 주무기 1 / 2 권총 / 4 주무기 2) | 3 |
| 3008 | CS_USE_BANDAGE | – (= 물고기, 더미·옛 테스트용) | 2 |
| 3009 | CS_OPEN_CONTAINER | UINT32 ContainerId | 6 |
| 3010 | CS_TAKE_ITEM | UINT32 ContainerId, BYTE Item (1 총 / 3 물고기 / 4 모두) | 7 |
| 3012 | CS_RESPAWN_SELECT | BYTE SpawnPointId (255 = 본진) | 3 |
| 3013 | CS_SPECTATE | UINT32 TargetId (0 = 사망 지점, 0xFFFFFFFF = 다음 교전 중) | 6 |
| 3017 | CS_PARTY_LEAVE | – | 2 |
| 3019 | CS_REVIVE | UINT32 TargetId, BYTE Begin | 7 |
| 3020 | CS_TEAM_COUNT_REQ | – (입장 전) | 2 |
| 3021 | CS_LOBBY_CREATE | UINT32 Version, WCHAR Name[12] | 30 |
| 3022 | CS_LOBBY_JOIN | UINT32 Version, WCHAR Name[12], char Code[6] | 36 |
| 3023 | CS_LOBBY_KICK | BYTE Slot | 3 |
| 3024 | CS_LOBBY_BOT | BYTE Slot, BYTE Add | 4 |
| 3025 | CS_LOBBY_START | BYTE Team | 3 |
| 3026 | CS_LOBBY_LEAVE | – | 2 |
| 3029 | CS_TAKE_RACK | BYTE ItemId (진열대) | 3 |
| 3030 | CS_JUMP | float StartX, StartZ, UINT32 SendTimeMs | 14 |
| 3031 | CS_LOB | UINT32 ShotSeq, BYTE WeaponId, float OX, OZ, TX, TZ, UINT32 SendTimeMs | 27 |
| 3032 | CS_BR_DROP | – | 2 |
| 3033 | CS_DUMMY_HUB | BYTE DummyToken[16] (입장 전) | 18 |
| 3034 | CS_ITEM_MOVE | BYTE From, To, Count(0 = 전부), UINT32 ContainerId (6.2) | 9 |
| 3035 | CS_PICKUP | UINT32 GroundId | 6 |
| 3036 | CS_USE_ITEM | BYTE ItemId | 3 |

**쓰지 않는 번호**(정의만 남음): 3011 CS_CAPTURE, 3014~3016·3018 게임 안 파티 만들기·초대·추방, 3027 CS_RELOAD, 3028 CS_SPIN.

### 8.3 Server → Client

| 값 | 이름 | 대상 | 본문 | 크기 |
|---|---|---|---|---|
| 3100 | SC_ENTER_GAME | 본인 | 8.4 | 71 |
| 3101 | SC_WEAPON_DEFS | 본인 | 8.4 | 3 + 42n (n ≤ 12) |
| 3102 | SC_CREATE_CHARACTERS | 본인 / 3×3 | 8.4 | 3 + 55n (n ≤ 9) |
| 3103 | SC_DELETE_CHARACTERS | 본인 / 3×3 | BYTE n, UINT32 PlayerID[n] | 3 + 4n (n ≤ 127) |
| 3104 | SC_MOVE | 3×3 (본인 제외) | UINT32 PlayerID, float X, Z, VX, VZ, Aim, UINT32 TimeMs, BYTE Y | 31 |
| 3105 | SC_POSITION_CORRECT | 본인 | float X, Z, UINT16 MoveSeq | 12 |
| 3106 | SC_FIRE | 3×3 (본인 제외) | UINT32 ShooterID, ShotSeq, BYTE WeaponID, float OX, OZ, DX, DZ, BYTE SpreadSeed, INT8 Slope | 29 |
| 3107 | SC_DAMAGE | 피해자 3×3 | UINT32 AttackerID(0 = 자기장), VictimID, ShotSeq, WORD Damage, WORD VictimHP(빈사면 빈사 체력) | 18 |
| 3108 | SC_PLAYER_DIE | 피해자 3×3 | UINT32 VictimID, KillerID | 10 |
| 3110 | SC_SCORE | 본인 | UINT32 Score, UINT16 Kills | 8 |
| 3111 | SC_RANKING_TOP3 | 방 전체 | BYTE n, {BYTE Rank, UINT32 PlayerID, WCHAR Name[12], UINT32 Score, BYTE Team}[n] | 3 + 34n |
| 3112 | SC_KICK | 본인 | BYTE Reason (1 TIMEOUT, 2 INVALID_PACKET, 3 CHEAT_SUSPECT, 4 SERVER_SHUTDOWN) | 3 |
| 3113 | SC_PONG | 본인 | UINT32 ClientTimeMs, ServerTimeMs | 10 |
| 3114 | SC_PLAYER_COUNT | 방 전체 | UINT32 TotalPlayers (서버 전체) | 6 |
| 3115 | SC_INVENTORY | 본인 | 8.4 | ≤ 229 |
| 3116 | SC_ROLL | 3×3 (본인 제외) | UINT32 PlayerId, float StartX, StartZ, EndX, EndZ, UINT32 StartTimeMs | 26 |
| 3117 | SC_HP | 3×3 | UINT32 PlayerId, WORD Hp | 8 |
| 3118 | SC_CONTAINER_CREATE | 3×3 | BYTE n, {UINT32 Id, BYTE Type(1 가방 / 2 에어드랍), float X, Z}[n] | 3 + 13n |
| 3119 | SC_CONTAINER_DELETE | 3×3 | BYTE n, UINT32 Id[n] | 3 + 4n |
| 3120 | SC_CONTAINER_CONTENTS | 연 사람 | UINT32 Id, BYTE n, {BYTE Id, BYTE Count, WORD Dur}[n ≤ 40] | 7 + 4n |
| 3121 | SC_AIRDROP | 방 전체 | (꺼짐) UINT32 Id, float X, Z, BYTE SectorX, SectorY, IsNew | 17 |
| 3122 | SC_COVER_HP | 엄폐물 3×3 | WORD CoverId, BYTE Hp | 5 |
| 3123 | SC_COVER_STATE | 방 전체 | BYTE n, {WORD CoverId, BYTE Destroyed, UINT32 DestroyedAtMs, WORD RegenSec}[n ≤ 56] | 3 + 9n |
| 3124 | SC_AIRDROP_FORECAST | 방 전체 | (꺼짐) UINT32 DropAtMs, BYTE n, {float X, Z}[n] | 7 + 8n |
| 3125 | SC_TERRITORY | 방 전체 | BYTE WarState(0 진행 / 1 결과), BYTE Winner(255 없음), UINT32 StateEndMs, BYTE Owner[13] | 21 |
| 3126 | SC_CAPTURE_STATE | 방 전체 | BYTE n, {BYTE Region, Progress, Holders, Flags, UINT32 IsolateFlipMs, UINT32 SpawnUnblockMs}[n ≤ 42] | 3 + 12n |
| 3127 | SC_DEATH_INFO | 피해자 | UINT32 KillerId, WCHAR KillerName[12], UINT32 RespawnAtMs(생존전 0) | 34 |
| 3128 | SC_RESPAWN | 본인 | float X, Z, WORD Hp, BYTE SpawnPointId | 13 |
| 3129 | SC_WAR_RESULT | 방 전체 | BYTE Winner, UINT32 DurationSec, {UINT32 Id, WCHAR Name[12], UINT32 Score}[2] | 71 |
| 3130 | SC_WAR_RESET | 방 전체 | UINT32 WarId | 6 |
| 3131 | SC_PARTY_INFO | 파티원 | char Code[6], UINT32 LeaderId, BYTE n, {UINT32 Id, WCHAR Name[12], WORD Hp, BYTE Alive(0 사망 / 1 생존 / 2 빈사)}[n ≤ 4] | 13 + 31n |
| 3132 | SC_PARTY_POS | 파티원 | BYTE n, {UINT32 Id, float X, Z, WORD Hp, UINT32 RespawnAtMs, BYTE State(0 생존 / 1 빈사 / 2 사망)}[n] | 3 + 19n |
| 3134 | SC_PARTY_RESULT | 본인 | BYTE Code | 3 |
| 3135 | SC_SPECTATE | 본인 | UINT32 TargetId | 6 |
| 3136 | SC_TEAM_COUNT | 방 전체 / 요청자 | WORD TotalL, TotalR (더미 포함) | 6 |
| 3137 | SC_WAR_POINTS | 본인 | BYTE Kind(1 깃발 / 2 부활 거점), BYTE Start, BYTE n, {BYTE Region, float X, Z}[n ≤ 56] | 5 + 9n |
| 3138 | SC_PLAYER_DOWN | 3×3 | UINT32 VictimId, AttackerId, WORD DownedHp, UINT32 RespawnAtMs, WORD DecayPerSec×100 | 18 |
| 3139 | SC_REVIVE | 3×3 | UINT32 TargetId, ReviverId, BYTE State(0 취소 / 1 시작 / 2 완료), UINT32 EndMs | 15 |
| 3140 | SC_LOBBY_INFO | 로비 | char Code[6], BYTE LeaderSlot, MySlot, {BYTE Kind(0 빈칸 / 1 사람 / 2 봇), WCHAR Name[12]}[4] | 110 |
| 3141 | SC_LOBBY_RESULT | 본인 | BYTE Code (0 OK, 1 없음, 2 가득 참, 3 권한 없음, 4 진영 자리 부족, 5 내보내짐, 6 버전, 7 이미 시작) | 3 |
| 3142 | SC_DUMMY_REQUEST | 더미 | char Code[6], BYTE Team, BYTE Count | 10 |
| 3145 | SC_MILITIA | 3×3 | UINT32 PlayerId, UINT32 StartMs (0 = 끝) | 10 |
| 3146 | SC_WAR_STATS | 각자 | UINT32 Kills[2], Captures[2], BYTE N[2], {WCHAR Name[12], WORD Kills, WORD Caps, UINT32 Damage}[N0+N1], WORD MyKills, MyCaps, UINT32 MyDamage | ≤ 348 |
| 3147 | SC_JUMP | 3×3 (본인 제외) | UINT32 PlayerId, StartTimeMs, BYTE StartY | 11 |
| 3148 | SC_LOB | 3×3 (사수 제외) | UINT32 ShooterId, BYTE WeaponId, float OX, OZ, BYTE OY, float TX, TZ, BYTE TY, UINT32 StartMs, WORD FlightMs, FuseMs | 33 |
| 3149 | SC_EXPLOSION | 폭발 3×3 | UINT32 ShooterId, BYTE WeaponId, float X, Z, BYTE Y, BYTE Radius(0.1m) | 17 |
| 3150 | SC_KNOCKBACK | 3×3 | UINT32 PlayerId, float SX, SZ, EX, EZ, UINT32 StartTimeMs, WORD DurMs, BYTE EndY | 29 |
| 3152 | SC_BR_STATE | 방 전체 | BYTE Phase(0 대기실 / 1 비행기 / 2 진행 / 3 결과), UINT32 PhaseEndMs, BYTE Alive, Total, Humans, UINT32 MatchId | 14 |
| 3153 | SC_BR_START | 방 전체 | UINT32 MatchId, StartMs, float AX, AZ, BX, BZ, Speed, WORD FallMs, BYTE Total | 33 |
| 3154 | SC_BR_DROP | 3×3 | UINT32 PlayerId, float X, Z, UINT32 LandAtMs | 18 |
| 3155 | SC_BR_LAND | 3×3 | UINT32 PlayerId, float X, Z, BYTE Y | 15 |
| 3156 | SC_ZONE | 방 전체 | BYTE Stage(255 없음), float CX, CZ, CR, NX, NZ, NR, UINT32 ShrinkStartMs, ShrinkEndMs, WORD DpsX10 | 37 |
| 3157 | SC_BR_RESULT | 본인 | BYTE Rank, Total, WORD Kills, UINT32 Damage, SurviveMs, KillerId, WCHAR KillerName[12] | 42 |
| 3158 | SC_BR_FILL_REQUEST | 더미 허브 | BYTE Room, BYTE Count | 4 |
| 3159 | SC_ITEM_DEFS | 본인 | BYTE n, {BYTE Id, Cat, Stack, Level, WORD V1, V2}[n ≤ 60] | 3 + 8n |
| 3160 | SC_EQUIP_DUR | 본인 | BYTE EquipSlot, BYTE Id, WORD Dur | 6 |
| 3161 | SC_SMOKE | 방 전체 | UINT32 Id, float X, Z, BYTE Y, BYTE Radius(0.1m), UINT32 StartMs, EndMs | 24 |
| 3162 | SC_GROUND_CREATE | 시야 | BYTE n, {UINT32 Id, BYTE Item, Count, WORD Dur, BYTE Acc[2], WORD X20, Z20}[n ≤ 36]. 좌표 = 값 × 0.05m | 3 + 14n |
| 3163 | SC_GROUND_DELETE | 시야 | BYTE n (0 = 전부), UINT32 Id[n] | 3 + 4n |
| 3164 | SC_STATUS | 본인 | BYTE Burn, BYTE StickyPct, WORD StickyMs, BYTE TaserPct, WORD TaserMs | 9 |

**쓰지 않는 번호**: 3109 SC_DEATH_RESULT, 3133 SC_PARTY_INVITE, 3143 SC_AMMO, 3144 SC_SPIN(예열·탄창이 0이라 화면에 영향 없음).

- `SC_TERRITORY.Owner`: bit r = B 소유, bit 56 + r = 중립, 둘 다 0 = A 소유.
- `SC_CAPTURE_STATE.Holders`: 위 4비트 = 게이지 진영 쪽 인원, 아래 4비트 = 반대쪽(각 최대 15). `Flags`: bit0 고립, bit1 부활 차단, bit2 게이지가 B 쪽.

### 8.4 주요 구조

```
SC_ENTER_GAME (71B)                 // Result ≠ 0이면 나머지는 0, 서버가 1초 뒤 끊음
    WORD Type; BYTE Result;         // 0 OK, 1 SERVER_FULL, 2 VERSION_MISMATCH, 3 INVALID_NAME(예약),
                                    // 4 TEAM_LOCKED, 5 PARTY_NOT_FOUND, 6 PARTY_FULL, 7 BAD_TOKEN, 8 MATCH_RUNNING
    UINT32 MyPlayerID; BYTE RoomNo;
    float SpawnX, SpawnZ; WORD HP, MaxHP;
    float MoveSpeed, CharacterRadius; BYTE WeaponID;
    UINT32 ServerTimeMs; WCHAR MyName[12];
    UINT32 MapHash; float SprintMultiplier;    // 슬라이딩 최대 배율
    BYTE Team; UINT32 FloorHash; BYTE Mode;    // 0 진영전, 1 생존전

SC_WEAPON_DEFS 항목 (42B)
    BYTE WeaponID; WORD Damage; float Range, ProjectileSpeed; WORD FireIntervalMs;
    float ProjectileRadius; WORD MagazineSize, ReloadMs; float SpreadDeg; BYTE Pellets, Pierce;
    float JitterDeg; WORD Durability; BYTE Slot;
    BYTE KindClass;                 // 아래 4비트 kind, 위 4비트 무기군
    BYTE BlastRadius;               // 0.1m
    float MoveMult; WORD SpinUpMs;

SC_CREATE_CHARACTERS 항목 (55B)
    UINT32 PlayerID; WCHAR Name[12]; float X, Z, VX, VZ, Aim; WORD HP, MaxHP; BYTE WeaponID;
    BYTE Flags;                     // bit0 스폰 이펙트, bit1 진영 B, bit2 빈사, bit3 낙하 중
    BYTE Y;

SC_INVENTORY (≤ 229B)
    WORD Type; BYTE Equipped; BYTE Capacity;
    { BYTE Id, Count; WORD Dur; BYTE Acc[4]; }[8]      // 장비 칸 순서 6.1
    BYTE n; { BYTE Slot, Id, Count; WORD Dur; }[n]     // 인벤토리의 빈 칸이 아닌 것
```

### 8.5 입장 시퀀스 (본인에게, 이 순서)

`SC_ENTER_GAME` → `SC_PLAYER_COUNT` → *`SC_TEAM_COUNT`* → `SC_WEAPON_DEFS`(2패킷) → `SC_ITEM_DEFS`(2패킷) → `SC_INVENTORY` → `SC_SMOKE`(진행 중인 것) → *`SC_TERRITORY` → `SC_WAR_POINTS`(깃발, 부활 거점) → `SC_CAPTURE_STATE`* → `SC_CREATE_CHARACTERS` → `SC_CONTAINER_CREATE` → `SC_GROUND_CREATE` → `SC_COVER_STATE` → `SC_RANKING_TOP3` → 진영전: `SC_PARTY_INFO`(파티가 있으면) / 생존전: `SC_BR_STATE`, `SC_ZONE`

*기울임*은 진영전 방에서만 보낸다.

### 8.6 사격 · 피격 순서

```mermaid
sequenceDiagram
    participant A as 클라 A(사수)
    participant S as BattleContent
    participant N as B 주변 3×3 (B 포함)
    A->>S: CS_FIRE(ShotSeq=7, Dir, ViewTime=T, Slope)
    S->>S: 쿨타임·원점·ViewTime 검증, 사격 기록(그 순간의 악세서리 수치)
    S-->>N: SC_FIRE (A 제외, 연출용)
    A->>A: 로컬 탄 이동, B 몸통과 충돌
    A->>S: CS_HIT_REPORT[(7,0,B,hit)] (≤100ms 모아서)
    S->>S: B 이력에서 T+비행시간의 위치·높이 복원 → 검증(11.3)
    S-->>N: SC_DAMAGE
    alt 체력 0
        S-->>N: 진영전 SC_PLAYER_DOWN / 생존전 SC_PLAYER_DIE
    end
```

---

## 9. 시각 동기화 · 레이턴시

### 9.1 서버 시각

`GetServerTimeMs()` = 서버 시작 기준 경과 ms. 모든 방이 같은 시계를 쓴다.

### 9.2 클라 추정 · 원격 보간

- `CS_PING` 2초마다. `rtt = now − ClientTimeMs`, `offset = ServerTimeMs + rtt/2 − now`. 최근 8개 중 RTT가 가장 작은 표본의 offset을 쓰고 초당 50ms 이내로 보정한다(1초 이상 차이는 바로 맞춤).
- `EstServerNow = localNow + offset`
- 원격 스냅샷의 시각 = **보낸 클라가 찍은 시각**(서버 검증값, 9.5). 렌더 시각 `EstServerNow − InterpDelay`로 보간한다.
- `InterpDelay`는 최근 64개 이동의 지연 95백분위 + 135ms를 목표로 100~350ms 안에서 움직인다. 늘릴 때 초당 60ms, 줄일 때 15ms.
- 새 스냅샷 때문에 렌더 위치가 튀면 차이를 약 80ms에 걸쳐 줄인다(3m 넘으면 바로). 스냅샷이 모자라면 최대 200ms 외삽한다.
- **`ViewTimeMs = EstServerNow − InterpDelay`**(발사 순간). 서버 되감기의 기준이다.

### 9.3 레이턴시 표시

`LatencyHUD`가 좌상단에 RTT와 `interp N ms`를 표시한다. 평균 80ms 이하 초록, 150ms 이하 노랑, 그 이상 빨강. F3으로 켜고 끈다. RTT에는 서버 틱 대기(최대 33ms)가 들어 있다.

### 9.4 하트비트

- 서버: 마지막 수신 후 3분(`heartbeat_timeout_ms`)이면 끊는다. 모든 패킷이 수신 시각을 갱신한다.
- 클라: 60초마다 `CS_HEARTBEAT`. WebGL은 JS `setInterval`, 에디터는 스레드 타이머에서 보내므로 탭이 백그라운드여도 유지된다.

### 9.5 송신 시각 검증 (`ValidateSendTime`)

`CS_MOVE`·`CS_ROLL`의 `SendTimeMs`에 적용한다.

| 지연 (now − SendTimeMs) | 쓰는 값 |
|---|---|
| 0~300ms | 그대로 |
| 300~2000ms | now − 300 |
| 미래, 또는 2000ms 초과 | now |

그 뒤 직전 이력 시각 이하이면 직전 + 1. 이 시각을 위치 이력과 `SC_MOVE.TimeMs`에 함께 써서 원격 화면과 되감기 판정이 같은 시간축에 놓인다. 이동 예산·속도 검증은 서버 수신 시각 기준이다.

---

## 10. 서버 설계

### 10.1 구성 (`server/GameServer/`)

| 파일 | 역할 |
|---|---|
| `GameServer.*` | `NetLib_Server` 상속. `EntryContent` 1개 + `BattleContent` N개 생성·등록 |
| `EntryContent.*` | 입장 대기(10초), 버전·이름·토큰 검증, 방 배정, 진영전 파티 로비, 더미 허브 등록. tick 50ms |
| `BattleContent.*` | 방 1개(tick 33ms, **단일 스레드**). 입장·이동·사격·피격 검증, 폭발, 섹터 시야, 엄폐물, 랭킹 |
| `BattleItems.cpp` | 인벤토리·장비 옮기기, 방탄복, 연막 |
| `BattleLoot.cpp` | 바닥 아이템, 소모품, 상태 이상, 보조장비 효과 |
| `BattleRoyale.cpp` | 생존전: 대기실·비행기·낙하·자기장·결과 (`m_br` 분기) |
| `BattleWar.cpp` | 진영전: 점령·부활·관전·전쟁 결과·파티 |
| `GamePlayer.h` | 플레이어 상태, 위치 이력(64), 사격 기록(64), 위반 카운터 |
| `ObstacleMap.*` | BMP·높이 필드 로드, 이동·총알·곡사 판정. **NetLib 의존 없이 유지**(DummyClient가 함께 컴파일) |
| `Territory.h` · `WarMapData.h` | 영토 연결·승리 판정 / 지명 표(맵 굽기가 생성, 직접 고치지 말 것) |
| `GameData.*` | `weapons.txt`·`items.txt`·`loot.txt` 로드, 악세서리 계산, 한 발 처치 검사 |
| `SectorMap.h` · `PartyDirectory.h` | 섹터별 플레이어·관전자 목록 / 서버 전역 파티 코드·예약(mutex) |
| `GameProtocol.h` · `GameConfig.h` | 패킷 정의 / 설정 로드 |

- 소스는 **CP949 + CRLF**. `near`, `far`, `min`, `max`, `IGNORE`, `ERROR` 같은 windows.h 매크로 이름을 지역 변수로 쓰지 않는다(리눅스 스텁 빌드에서는 드러나지 않음).
- 방 번호 `0 .. room_count−1` = 진영전, 그 뒤 `br_room_count`개 = 생존전.

### 10.2 방 배정

- 모드가 같은 방 중 번호 순으로 자리가 있는 첫 방에 예약한다(`std::atomic`). `OnRelease`에서 예약을 내린다. `GetSessionCount()`는 ENTER 처리 전까지 늘지 않으므로 쓰지 않는다.
- 생존전 방은 **대기실 단계일 때만** 받는다. 열린 방이 없으면 `MATCH_RUNNING`.
- Content는 바쁜 루프다. 서버는 `room_count + br_room_count + 1 ≤ workerTH_Pool_size − 2`가 아니면 시작할 때 경고한다.

### 10.3 송신 규칙 (라이브러리 문서 5.2)

- 본인 대상: `Packet::NetAlloc()` + `SendPacketFastWithoutIOCount`.
- 여러 명: `Packet::Alloc()` + `SendPacketMulticast` 후 호출자가 `Packet::Free`.
- 다른 Content의 세션(더미 허브): `SendPacket`(IOCount 획득).
- 512B를 넘는 목록은 반드시 나눈다. 직렬화 오버플로는 조용히 실패한다.

### 10.4 섹터 · 시야

- 살아 있거나 빈사인 플레이어는 섹터 하나에 등록된다. 사망·비행기 안의 플레이어는 **관전자**로 등록되어 방송은 받지만 시야 조회 대상은 아니다.
- 섹터가 바뀌면 옛 3×3과 새 3×3의 차이만큼 캐릭터·가방·바닥 아이템의 생성/삭제를 보낸다.
- 3×3 관계는 대칭이므로 피해자 3×3에 보내면 사수도 받는다.
- 더미에게는 바닥 아이템과 상태 이상 패킷을 보내지 않는다.

### 10.5 위치 이력

- `{시각, x, z, vx, vz, y}` 64개 링. 기록 시점: 스폰, 통과한 이동, 구르기 시작·단계 꺾임·도착, 넉백 시작·도착, 정지 중 200ms마다(마지막 이력과 마지막 이동 수신이 모두 200ms 넘었을 때).
- `PosAt(t)`: 두 기록 사이는 선형 보간, 최신 이후는 속도로 최대 200ms 외삽, 가장 오래된 기록 이전은 판정 불가.

### 10.6 설정 (`game_config.txt`)

`"key": value` 형식. 상대 경로는 작업 폴더 기준. ★ = 클라 `GameSession`에도 같은 상수가 있어 **함께 바꿔야 한다**.

| 묶음 | 키 = 값 |
|---|---|
| 네트워크 | `port` 10301, `workerTH_Pool_size` / `concurrentTH_size` 8 / 8, `maxofsession` 600, `sendbuf` 1000, `zerocopy` true |
| 방 | `room_count` 1, `room_capacity` 240, `battle_tick_ms` 33, `entry_tick_ms` 50, `view_sector_radius` 1, `enter_timeout_ms` 10000, `heartbeat_timeout_ms` 180000 |
| 파일 | `weapons_file`, `items_file`, `loot_file`, `loot_points_file`(비우면 맵 폴더), `obstacle_map` `../../map/antarctic/out/obstacles.bmp`, `floor_map`(비우면 맵 폴더) |
| 캐릭터 | `move_speed` 5, `sprint_multiplier` 3.2, `character_radius` 0.5, `max_hp` 300 |
| 구르기 · 점프 ★ | `roll_ms` 600, `roll_distance` 9, `jump_velocity` 7, `gravity` 16.33, `step_height` 0.4, `jump_cooldown_ms` 600, `height_tolerance` 0.3 |
| 판정 | `max_rewind_ms` 500, `hit_tolerance` 1.0 |
| 폭발 · 투척 | `knockback_max` 6, `knockback_ms` 300, `blast_min_mult` 0.3 ★, `self_blast_mult` 0.5, `lob_min_dist` 4 ★, `throw_cooldown_ms` 800 ★, `smoke_ms` 20000 |
| 아이템 | `default_weapon_id` 1, `inventory_base_slots` 6 ★, `start_bandages` 2, `max_bandages` 5(진열대 보급량), `bandage_heal` / `bandage_ms` 75 / 3000(`items.txt`에 값이 없을 때만), `respawn_grenades` 1, `start_items`, `burn_damage` 1, `shrimp_regen_ms` 20000 |
| 상호작용 | `interact_range` 2.5 ★, `bag_open_ms` 1000 ★, `bag_lifetime_ms` 60000, `cover_regen_ms` 30000, `cover_damage_mult` 0.33 |
| 진영전 | 18장. `team_capacity` / `team_human_max` / `team_hard_max` 100 / 100 / 120, `dummy_token`, `capture_range` 20 ★, `capture_base_ms` 30000, `capture_extra_mult` 0, `capture_max_holders` 4, `capture_decay_per_sec` 1, `capture_via_neutral` true, `isolate_flip_ms` 30000, `respawn_ms` 30000, `spawn_block_ms` 30000, `spawn_radius` 8, `party_spawn_radius` 3, `war_result_ms` 15000, `score_kill` / `score_capture_per10` / `score_capture_done` 10 / 1 / 20, `zone_heal_per_sec` 6, `militia_ms` / `militia_bonus` 10000 / 2.0 ★, `rack_range` 12, `party_max` 4, `party_code_ttl_ms` 60000, `party_pos_interval_ms` 1000, `capture_state_interval_ms` 250 |
| 빈사 ★ | `downed_hp` 300, `downed_decay_per_sec` 18, `downed_speed` 1.6, `revive_ms` 5000, `revive_range` 2, `revive_hp` 90 |
| 생존전 | 19장. `br_room_count` 2, `br_capacity` 100, `br_lobby_ms` 60000, `br_full_start_ms` 5000, `br_min_humans` 1, `br_end_ms` 15000, `br_plane_speed` 30, `br_fall_ms` 10000, `br_fall_speed` 18 ★, `br_auto_drop_frac` 0.9, `br_weapon_id` −1(= 기본 무기), `br_grenades` 0, `br_start_items`, `br_bag_lifetime_ms` 0, `br_lobby_x` / `z` / `radius` 690 / 268 / 12, `br_fill` true, `br_loot` true, `br_dummy_guns` true, `br_zone`, `br_zone_min_land` 0.3, `br_zone_first_ms` 0 |
| 꺼진 기능 | `airdrop_*`(주기 0), `stamina_*`(소모 0), `roll_speed_mult`(`roll_distance`가 0일 때만), `party_invite_ms`, `max_grenades` |
| 테스트 | `test_mode` false, `test_spawn_sector_x` / `y`, `test_spawn_x` / `z`(월드 좌표, 0 이상이면 우선), `test_spawn_radius`(−1 섹터 전체, 0 중심, > 0 반경), `test_territory`(거점 순서 L·R·N 15글자) |

클라에만 있는 수치: 두 번 누르기 간격, 슬라이딩 가속·감속·회전, 곡사 주기, 음식 먹는 중 이동 배율, 조준경 이동 배율.

### 10.7 작업 폴더

작업 폴더에 `game_config.txt`가 없으면 실행 파일 폴더와 그 위쪽에서 찾아 옮긴다. exe를 직접 실행해도 상대 경로가 맞는다. 더미도 `dummy_config.txt`로 같은 방식이다.

### 10.8 크래시 덤프

서버와 더미는 `Utils/CrashDump.h`로 `dumps/Dump_YYYYMMDD_HHMMSS_<pid>.dmp`(전체 메모리)를 남기고 로그에 한 줄을 쓴다. 같은 빌드의 `.pdb`와 함께 Visual Studio로 연다.

---

## 11. 서버 검증 · 연결 종료

### 11.1 이동 (CS_MOVE)

1. 구르기·넉백 중이면 무시한다(끝나기 100ms 이내는 받음). 끝난 뒤 첫 이동은 도착점과 비교해 보정만 한다.
2. NaN·Inf 거부, 맵 밖이면 자르고 보정.
3. **속도**: 최대 = `move_speed × sprint_multiplier × 허용 배율 × 지느러미`. 보고 속도가 × 1.1을 넘으면 거부.
   - 허용 배율 = 무기 × 방탄판·발 × 민병대(700ms 전 값). 배율이 갑자기 줄면 1초 동안 이전 값을 허용한다.
4. **경로·높이**: `StepMove`로 진행하며 발 높이를 계산한다. 높이 때문에 막히면 0.3m 여유로 다시 보고, 통과하면 보정만 한다(위반 아님).
5. **이동 예산**: 매 틱 `최대 속도 × dt × 1.2` 충전, 상한 1초분. 이동 거리가 예산 + 0.5m를 넘으면 거부.
6. 거부하면 서버 위치를 유지하고 `SC_POSITION_CORRECT` + 이동 위반 1회.

공중인데 60ms 넘게 이동이 오지 않으면 서버가 제자리에서 수직만 진행한다. 점프는 구르는 중·공중이면 보정만 하고, 간격이 짧거나 시작 위치가 3m 넘게 다르면 이동 위반이다.

### 11.2 사격 (CS_FIRE · CS_LOB)

| 검사 | 기준 | 어기면 |
|---|---|---|
| 무기 | 장착 무기와 같음 | 부정 |
| ShotSeq | 직전보다 큼 | 부정 |
| 원점 | 서버 위치에서 3m 이내 | 부정 |
| 방향 | 길이 0.9~1.1, 유한값 | 부정 |
| ViewTime | 50ms보다 미래면 거부. `max_rewind_ms`보다 과거면 자름 | 부정 |
| 연사 토큰 | 상한 `clamp(1 + 500/쿨타임, 1, 3)`, 충전 × 1.1 | 부정 |
| 곡사 | 폭발 무기, 목표 거리 ≤ 사거리 + 0.5m | 부정 |
| 쿨타임(5.3), 슬라이딩 중(4.7), 직사포·곡사포 규칙, 곡사 최대 거리 | | 버림(세지 않음) |
| 투척 칸의 종류·개수·간격 | | `SC_INVENTORY`로 보정 |

통과하면 그 순간의 악세서리 적용 수치(피해, 퍼짐, 효과)를 사격 기록에 남긴다. 명중할 때 다시 계산하지 않는다.

### 11.3 명중 (CS_HIT_REPORT 항목별)

1. 사격 기록이 있다. 이미 지난 seq면 세지 않고, 보낸 적 없는 미래 seq면 부정.
2. 산탄 번호, 관통 수, 중복 대상.
3. 대상이 세계에 있고(빈사 포함) 적이며, 낙하 중이 아니고 사수의 3×3 안이다. 아니면 세지 않음.
4. 보고 시한: `탄 비행 시간 + max_rewind_ms + 200ms`. 넘으면 세지 않음.
5. 거리 ≤ 사거리 + 탄 반지름.
6. 각도 ≤ 퍼짐/2 + 3° (2m 안이면 생략).
7. **과거 위치**: `ViewTime + 거리/탄속` 시각의 대상 위치와 충돌 지점 차이 ≤ `캐릭터 반지름 + 탄 반지름 + hit_tolerance`.
8. 발사 위치 → 충돌 지점 사이에 벽·멀쩡한 파괴 가능 엄폐물이 없다.
9. **높이**: 그 거리의 탄 높이가 대상 몸통 [발 − 0.3, 발 + 2.3m] 안이고, 바닥·낮은 엄폐물에서 이미 멈춘 탄이 아니다. 아니면 세지 않음.

통과하면 방탄복으로 줄인 피해에 기폭 추가 피해를 더해 체력을 깎고, 그 뒤 화상·둔화를 건다. 파괴 가능 엄폐물은 같은 흐름에서 충돌 지점이 엄폐물 칸 + 탄 반지름 + 0.75m 안인지 본다.

- 사수 기준 판정이라 피해자는 이미 피했다고 느낀 탄에 맞을 수 있다. 되감기 한도 500ms로 제한한다.

### 11.4 연결을 끊는 조건

| 단계 | 조건 | 처리 |
|---|---|---|
| NetLib | Code ≠ 119, Len > 512 | 즉시 |
| NetLib | 완성 패킷 없이 recv 10회 연속 | 즉시 |
| NetLib | 한 틱에 세션 수신 누적 > 2047B | 즉시 |
| NetLib | 송신 큐 > `sendbuf`(1000개) | 즉시 |
| 입장 | 10초 안에 요청 없음 / 잘못된 패킷 | `SC_KICK` 후 0.3초 |
| 입장 | 거부(Result ≠ 0) | 1초 뒤 |
| 게임 | 알 수 없는 타입·길이 불일치 | `SC_KICK(INVALID_PACKET)` 후 0.3초 |
| 게임 | 3분 무응답 | `SC_KICK(TIMEOUT)` 후 0.3초 |
| 게임 | **이동 위반 5초에 10회** / **부정 10초에 20회** | `SC_KICK(CHEAT_SUSPECT)` 후 0.3초 |

| 카운터 | 종류 (`ViolationKind`) |
|---|---|
| 이동 | `move:value` `move:speed` `move:blocked` `move:budget` `roll:cooldown` `jump:cooldown` `jump:value` |
| 부정 | `fire:*`(weapon, seq, value, dir, origin>3m, viewtime-future, rate) `hit:*`(no-shot, weapon, pellet, pierce, dup-target, self, value, range, angle, position, wall) `roll:dir` `switch:slot` `take:item` `lob:value` `lob:range` |

사망 중에는 부활 선택, 관전, 파티, 핑, 하트비트만 처리하고 나머지 알려진 패킷은 위반 없이 무시한다.

> 클라나 더미의 맵이 서버와 다르면 정상 이동이 `move:blocked`로 거부되어 킥된다. 서버 `[Map]` 줄, 클라 해시 경고, 더미 `MAP_MISMATCH`로 확인한다.

### 11.5 게임 로그

- `syslogs/game_YYYYMMDD_HHMMSS.log`(실행마다 새 파일) + 대시보드 최근 10줄.
- 기록: 시작, 데이터 경고, 점령·고립·승리, 생존전 판 시작·자기장·탈락·결과, 사람 플레이어 통계, 킥 상세, 크래시.
- 킥 상세 한 줄: 기간 내 횟수와 마지막 종류, 마지막 위반 값 > 한도, 속도 배율, 민병대, 무기, 종류별 누적, 세지 않은 명중 거부 수, 접속 시간.

---

## 12. 클라이언트 설계

### 12.1 통신 모듈 (`Assets/Scripts/Network/`)

| 파일 | 내용 |
|---|---|
| `IWebSocket` | 플랫폼 공통 인터페이스. WebGL `JsWebSocket` + `BlockovWebSocket.jslib`(이벤트를 매 프레임 폴링), 에디터 `DotNetWebSocket` |
| `PacketAssembler` | WS 메시지 경계를 무시하고 바이트 스트림을 재조립. Code·Len이 틀리면 연결 종료 |
| `PacketWriter` / `PacketReader` | 리틀 엔디안. 512B 초과·범위 초과는 예외 |
| `NetProtocol` | 패킷 번호·상수(서버 헤더와 1:1) |
| `NetworkManager` | 싱글톤. `Disconnected → Connecting → Title → Entering → InGame`. 입장 성공 뒤 오는 패킷은 TestArena가 준비될 때까지 보류 |
| `ServerClock` / `LatencyHUD` | 9.2 / 9.3 |

**접속 주소**: 에디터는 `ws://127.0.0.1:8080/`. WebGL은 URL의 `?server=` 값, 없으면 페이지를 준 서버의 `/ws`(https면 `wss://`).

### 12.2 게임 로직 (`Assets/Scripts/Game/`)

| 구성 | 역할 |
|---|---|
| `TitleController` | 이름, 모드 선택, 진영 선택, 파티 로비, 오류 메시지 |
| `GameSession` | 입장 정보, 서버와 맞춘 상수, 무기·아이템 표, 인벤토리, 악세서리·장비 계산, 상태 이상 |
| `GameController` | 패킷 처리, 캐릭터 생성, 거리 숨김, 관전 |
| `LocalPlayerController` | 입력 → 이동 예측, 구르기·점프·슬라이딩, 사격·곡사·투척, 먹기 |
| `RemoteCharacter` / `CharacterView` / `CharacterModel` | 원격 보간 / 외형·연출 / 펭귄 애니메이션 |
| `Projectile` / `HitReporter` / `Explosives` / `SmokeCloud` | 탄 판정 / 명중 보고 묶음 / 곡사·폭발 연출 / 연막 |
| `CameraRig` / `VirtualCursor` | 4.2 / 4.3 |
| `PracticeRange` / `ItemRules` | 연습장 / 연습장용 아이템 옮기기 규칙 (12.5) |
| `InventoryUI` / `GroundItemManager` / `ItemIcons` / `ContainerManager` | 장비창 / 바닥 아이템 / 아이콘 / 가방·F 대상 |
| `BrSession` / `BrManager` | 생존전 상태 / 비행기·낙하산·자기장·결과 화면 |
| `WarSession` / `TerritoryManager` / `PartyManager` / `WeaponRackManager` | 진영전 상태 / 깃발·영토 / 파티 / 진열대 |
| `CoverManager` / `OccluderFade` | 파괴 가능 엄폐물 / 캐릭터를 가리는 벽 반투명 |
| `GameHUD` / `UiKit` / `TouchControls` / `SoundManager` / `SlideFx` | HUD(IMGUI) / 그리기 도구 / 모바일 / 효과음 / 속도감 |

**CS_MOVE 전송**: 이동 중·공중이거나 조준이 5° 이상 바뀌면 100ms마다, 속도가 바뀌면 즉시(최소 간격 50ms). 구르기·넉백 중에는 보내지 않는다. 보정(`SC_POSITION_CORRECT`)을 받으면 위치를 바로 맞춘다.

**개발 규칙**
- 에디터는 도메인·씬 리로드를 끈 상태라 정적 필드가 이전 플레이 값을 갖는다. 새 정적 상태는 `PlaySessionReset`에 초기화를 넣는다.
- 실행 중 `CreatePrimitive` 등으로 만든 렌더러에는 `RuntimeMaterials.Apply()`를 쓴다. 기본 머티리얼은 WebGL에서 분홍색이 된다.
- `OccluderFade`가 쓰는 `Resources/Shaders/BlockovOccluderLit.shader`는 URP 17.6 `Lit.shader` 복사본이다. URP를 올리면 다시 만든다.
- 한글은 `NotoSansKR-Subset.otf`(OFL). WebGL 글자 입력은 HTML `<input>` 오버레이.

### 12.3 HUD

카툰 스타일(크림색 둥근 패널, 진한 테두리, 민트 게이지).

| 위치 | 내용 |
|---|---|
| 좌상단 | RTT, 알약(생존전 `N 생존` `N 처치` / 진영전 점수·처치), 킬 피드 |
| 상단 가운데 | 나침반(생존전 다음 안전지대 파란 점, 파티원 연두 점), 생존전 단계 안내 / 진영전 영토 막대·인원 |
| 우상단 | 미니맵(180m, 북쪽 위, 나 = 노란 화살표, 자기장 원 / 영토 색), 자기장 타이머 또는 지명, TOP 3 |
| 좌하단 | 진영전 파티 카드(이름, 위치, 빈사·부활 초, HP), [나가기] |
| 하단 가운데 | HP 바(50% 이하 노랑, 25% 이하 빨강 깜빡임), 방탄복 내구도, 화상·둔화, 먹기 게이지 |
| 우하단 | 카드 7장: 주무기 2, 권총, 투척, 물고기, 오징어, 새우. 쿨타임은 위에서부터 어둡게 + 남은 초. `H 조작법` |
| 월드 위 | 이름표, 가리킨 적의 체력 바(파티원·빈사 아군은 항상), 피해 숫자, 히트 텍스트(GOOD, GREAT!, DOWN!, KILL!, 1 SHOT 1 KILL) |
| 조준점 | 네 조각 원 + 작은 십자. 적 위에서 빨강. 쿨타임 0.4초 이상이면 차오르는 고리 |

- 생존전에서는 적의 이름을 숨긴다. 조준선(긴 선)은 꺼 두었다(`AimLineAccessory`).
- 피해 숫자 색: 준 피해 노랑, 빈사 대상 주황, 받은 피해 빨강, 회복 초록.

### 12.4 연출 · 사운드

- 효과음은 `Resources/Audio/*.wav`(`Tools/make_sfx.py`로 합성). 발사음은 무기군별이고 유탄발사기는 산탄총 소리를 쓴다.
- 거리 감쇠: 10m까지 최대, `1 − log10(d/10)`, 100m에서 0. 좌우 팬 최대 ±0.8. 같은 소리는 한 프레임에 한 번, 동시 16개.
- 스폰: 흰 빛 기둥과 바닥 고리, 약 1초.
- 폭발: 연기, 충격 고리, 불꽃. 총구 화염·탄피, 저격총 빛줄기 궤적, 벽 불꽃.

### 12.5 연습장 (오프라인, `PracticeRange`)

- 서버 없이 클라만으로 돈다(`GameSession.Practice`, 패킷을 보내지 않음). 100m × 100m, 월드 (10,10)부터 `ObstacleMap.LoadCustom`으로 만들고, 타이틀로 돌아가면 게임 맵으로 되돌린다.
- 과녁 10개: 고정 10·20·35m, 이동 15·30m, 상자·계단 위 3개, 벽·기둥 위(7m) 2개. 피해·DPS·체력 바 표시. **체력 1000이고 1초마다 1000으로 다시 찬다**(`PracticeRange.TargetHp`·`TargetRefill`). 그 사이 0이 되면 KILL!이 뜨고 과녁은 그대로 서 있다.
- 명중 효과는 서버 `DetonateBonus`·`ApplyOnHit`·`UpdateStatus`와 같은 규칙으로 과녁에 적용한다(화상·기폭·끈끈이·테이저, 유탄 폭발 포함). 화상 수와 둔화는 체력 바 아래에 표시되고, 둔화된 이동 과녁은 느려진다. 총잡이 첫 발도 된다. 체력이 다시 차도 화상·둔화는 남고, 0이 되면 지워진다.
- **아이템**: F 줍기, Tab 장비창(옮기기·장착·버리기), 주무기 2칸, 악세서리·보조장비를 온라인과 같은 규칙으로 쓴다.
  - 오른쪽 아래 구석에 모든 아이템을 전시한다. 전시품은 주워도 남고 한 묶음을 가득 준다. 버린 것·바꿔 든 것은 발밑에 놓이고 60초 뒤 사라진다.
  - 진열대 총은 빈 주무기 칸 → 2번을 들고 있으면 2번 → 1번에 들어간다(진영전 진열대는 언제나 1번). 진열대로 바꾼 총은 악세서리를 끼운 것만 발밑에 남는다.
- **옮기기 규칙이 두 벌이다**: 클라 `ItemRules.cs`는 서버 `BattleItems.cpp`·`BattleLoot.cpp`의 규칙을 옮긴 것으로 **연습장에서만** 쓴다. 서버 규칙이나 `items.txt`·`weapons.txt`를 바꾸면 `ItemRules.cs`도 고치고, `test/item_vectors_gen.cpp`로 `item_vectors.txt`를 다시 만들어 Unity `Blockov/Test/Item Vectors`로 비교한다.
- 탄·폭발은 서버와 같은 규칙으로 클라가 판정한다.
- **되는 효과**: 총 수치, 이동·슬라이딩·구르기에 붙는 효과, 명중 효과. **아직 안 되는 것**: 소모품 먹기, 내가 받는 피해, 배치기·과시. 남은 단계는 프로젝트 문서 `claude/practice-offline-design.md`.

---

## 13. NetLib 요구값

| 대상 | 값 |
|---|---|
| `PAYLOAD_LEN_DEFAULT` / `PACKET_BUFFER_SIZE` | 512 / 517 |
| 세션·컨텐츠 수신 링버퍼 | 2048 (틱당 누적 2047B 초과 시 끊김) |
| 암호화 | `nullptr` 전달 → 헤더 Code 0x77, RandKey·CheckSum 0 |
| 하트비트 | 3분 |

- 알려진 문제: `NetLib_Server::Stop` 종료 시 null 역참조, `DisconnectAll` 뒤쪽 슬롯 누락.
- 라이브러리(`NetLib/`, `Utils/`)를 고치면 `CONTENT_SERVER_LIBRARY.md`도 함께 갱신한다.

---

## 14. WebSocket 연결 계층

### 14.1 게이트웨이 (`server/gateway/index.js`)

- Node.js 18+ 내장 모듈만 사용. WS 1개 ↔ TCP 1개. 한쪽이 끊기면 다른 쪽도 끊는다.
- 바이너리 프레임만 허용(텍스트 → 1003), 단편화 재조립, ping/pong, 마스크 없는 클라 프레임 거부, 메시지 최대 4KB.
- 환경변수: `GW_HOST`, `GW_PORT` 8080, `GAME_HOST`, `GAME_PORT` 10301, `MAX_MSG` 4096, `MAX_PER_IP` 8, `ALLOWED_ORIGINS`, `TRUST_XFF`.
- 서버가 보는 IP는 모두 게이트웨이다. IP 제한은 게이트웨이에서 한다.
- 새 TCP 클라이언트(테스트 봇·도구)는 **Nagle을 끈다**(`setNoDelay(true)`, `TCP_NODELAY`). 이유는 프로젝트 문서 `claude/nagle-note.md`.

### 14.2 NetLib 네이티브 WebSocket (예정)

| 영역 | 필요한 것 |
|---|---|
| 핸드셰이크 | HTTP Upgrade 파싱, `Sec-WebSocket-Accept`, 헤더 크기·시간 제한, Origin 검사 |
| 수신 / 송신 | 프레임 해석·마스크 해제 후 기존 recv 경로로 / WS 헤더 추가, 여러 패킷 묶기, 멀티캐스트 헤더 공유 |
| 제어·안전 | Ping·Close 응답, 프레임 크기 제한, `max_recvPostCnt` 규칙 재정의 |
| TLS | NetLib은 하지 않는다. 앞단에서 끝내고 실제 IP는 PROXY protocol로 받는다 |

---

## 15. 트래픽 · 확장성

비용은 한 3×3(180m × 180m)에 모인 인원의 제곱으로 커진다. 전원이 한곳에 모인 최악의 추정:

| 모인 인원 | SC_MOVE (10Hz, 36B) | SC_FIRE (4Hz, 34B) | 합계 |
|---|---|---|---|
| 50 | 24.5k pkt/s ≈ 0.88 MB/s | 9.8k pkt/s ≈ 0.33 MB/s | ≈ 1.2 MB/s |
| 100 | 99k pkt/s ≈ 3.6 MB/s | 39.6k pkt/s ≈ 1.3 MB/s | ≈ 4.9 MB/s |

- 헤더 5B 포함, TCP/IP 헤더 제외. 기관총(초당 10~14발)이 많으면 사격 쪽이 커진다.
- 더 큰 밀집이 필요하면 ① 수신자별 이동 묶음, ② 위치 16bit 양자화, ③ 먼 대상의 갱신 주기 낮추기 순으로 도입한다. 방 안 멀티스레드는 틱 시간을 잰 뒤 판단한다.
- 방을 늘리면 바쁜 루프 스레드가 늘어난다(10.2). `maxofsession`은 모든 방 정원 + 여유로 잡는다.
- 실측(개인전 시절, 로컬 1대): 더미 5,000명 이동만 → 서버 송신 195k pkt/s, CPU 23%.

---

## 16. 열린 이슈 · 남은 일

| # | 내용 | 상태 |
|---|---|---|
| 1 | 생존전 스쿼드·기절 | 미구현. `CS_ENTER_GAME.Squad`만 예약 |
| 2 | 더미의 파밍 | 줍지 않고 무작위 주무기로 시작 |
| 3 | 연습장의 소모품·피격·배치기 | 설계만 있음 (12.5) |
| 4 | 진영전 최종 방어전·수호자 | 미구현. 지금은 본진 이웃 거점 1개로 승리 |
| 5 | 생존전 인원 | 서버 정원은 100(`br_capacity`)인데 타이틀 문구는 "50인"이다. 하나로 맞출 것 |
| 6 | 장비 아이콘 | 인벤토리·무기 카드·진열대는 아직 글자·상자. 바닥 아이콘(`ItemIcons`)을 그대로 쓸 수 있다 |
| 7 | 모바일 | 투척·오징어·새우 버튼 없음. 안내 문구에 "붕대"가 남아 있음 |
| 8 | 원격 슬라이딩 | 움직임으로 추정한다. 틀리면 패킷에 표시 추가 |
| 9 | 화상 | 체력 300에 비해 약하다(초당 최대 5). `burn_damage`로 조절 |
| 10 | 자기장 시간·맵 크기 | 100명 기준 실제 플레이로 확인 필요 |
| 11 | 틱 시간 측정 | Windows에서 진영전 더미 200명으로 `BattleContent` 틱 시간을 아직 재지 않음 |
| 12 | 옛 테스트 | `item_test`의 에어드랍 위치 검사 2건은 옛 구역 격자 기준이라 실패한다 |
| 13 | 스폰 보호, 재접속, 욕설 필터 | 없음 |
| 14 | 백그라운드 탭 | 수신 패킷이 JS 큐에 쌓인다. 복귀 시 처리 방식 미정 |
| 15 | 계정·DB | 범위 밖. 사람 플레이어 통계를 게임 로그에 남겨 둔다 |

---

## 17. 실행 · 운영

### 17.1 서버 실행 (저장소 최상단)

| 명령 | 동작 |
|---|---|
| `start_server.bat` | 게임 서버, 게이트웨이, WebGL 웹서버를 새 창으로 실행. exe가 없으면 먼저 빌드 |
| `start_server.bat build` / `web` / `https` | 다시 빌드 / 브라우저 열기 / Caddy HTTPS. 함께 쓸 수 있다 |
| `stop_server.bat` | 모두 종료 |

- 필요: Node.js 18+, Visual C++ 재배포 패키지(x64), 빌드할 때 Visual Studio 2022.
- 포트: 게임 서버 TCP 10301, 게이트웨이 8080(이 PC만), 웹 + `/ws` 8090.
- 서버 창에서 Q = 정상 종료. 에디터 테스트는 서버를 띄운 뒤 Title 씬에서 플레이.
- 스크립트에서 서버를 띄울 때 표준 출력은 파일로 돌린다. 읽지 않는 파이프는 서버를 멈추게 한다.

### 17.2 서버 콘솔

1초마다 대시보드를 다시 그린다: 가동 시간·프로토콜, 세션, 방별 인원, 네트워크, 패킷 풀, CPU, 메모리, NIC, 맵(칸 수·해시), 최근 로그 10줄.

### 17.3 테스트 (`server/GameServer/test/`)

각 폴더에서 서버를 띄운 뒤 `node <스크립트> 127.0.0.1 <포트>`를 실행한다.

| 폴더 | 포트 | 스크립트 | 내용 |
|---|---|---|---|
| **기본 빌드 (남극 맵)** | | | |
| `v18` | 10521 | `v18_test.js` | 맵·높이 해시, 거점, 벽·문, 비행기, 자기장 |
| `v20` | 10523 | `v20_test.js`, `v20_gear_test.js` | 바닥 아이템 / 악세서리·상태 이상·소모품·보조장비 |
| **`BLOCKOV_MAP_V11` 빌드 (옛 섬 맵)** | | | |
| `v11` | 10513 | `v11_test.js`, `v12_test.js` | 점령·승리·초기화 / 송신 시각 |
| `v13` | 10514 | `v13_test.js`, `v13_blast_test.js` | 높이·점프 / 폭발·넉백·곡사 |
| `br` / `br_dummy` | 10515 / 10516 | `br_test.js` / 더미 하네스 | 생존전 흐름 / 더미만으로 판 반복 |
| `v15` · `cd` · `v16` · `v17` · `v19` | 10517~10520, 10522 | `v15_test.js` · `cd_test.js` · `v16_test.js` · `v17_test.js` · `v19_test.js` | 탄 높이 · 쿨타임 · 인벤토리 · 슬라이딩 · 구르기 |
| `run` · `item` · `obs` · `cover` · `spawn` | 10501~10504 | `bot_test.js` · `item_test.js` · `obstacle_test.js` · `cover_test.js` | 초기 기능 |
| `party` · `fill` · `fill2` · `downed` | 10506 · 10507 · 10509 · 10510 | `party_test.js` · `fill_test.js` · 더미 · `downed_test.js` | 로비 · 더미 한도 · 빈사 |
| `stress` | 10301 | – | 대규모 부하 설정 |

- `obstacle_test.js`와 `cover_test.js`는 첫 인자로 `run`(스폰 규칙은 `spawn`)을 준다: `node cover_test.js spawn 127.0.0.1 10504`.
- 쓰지 않음: `war`, `war_win`(→ `v11_test`), `v10`(탄창 폐지).
- 옛 맵 빌드: Windows `x64/TestV11/GameServer.exe`, Linux는 아래 명령에 `-DBLOCKOV_MAP_V11` 추가.
- Linux 스텁 빌드(`server/GameServer`에서): `g++ -std=c++20 -O2 -DGAME_STUB_NETLIB -I. -Itest *.cpp test/StubNetLib.cpp -lpthread`
- 서버·클라 공식 비교(Unity 메뉴): `Blockov/Test/Height Vectors`(이동 높이), `Blockov/Test/Item Vectors`(아이템 옮기기, 3,000번).
- **마지막 전체 확인(2026-12-24, Windows, v20)**: 서버(두 빌드)·더미 빌드, v11~v20·cd·br 테스트, 높이 벡터, WebGL 빌드 통과. `run`, `item`, `obs`, `cover`, `spawn`, `party`, `fill`, `downed`는 이때 돌리지 않았다. 그 뒤의 v21 연습장 변경은 Unity 빌드·화면 확인 전이다.

### 17.4 외부 접속

**HTTP (간단히)**
1. 공유기에서 외부 8090/TCP → 이 PC. 방화벽에서 8090 인바운드 허용.
2. `http://<공인IP>:8090/`을 알려 준다. 8080과 10301은 열지 않는다.
3. 공유기 WAN IP와 실제 공인 IP가 다르면 CGNAT라 포트포워딩이 안 된다.

**HTTPS (도메인 + Caddy)**
1. 도메인 A 레코드 → 공인 IP, 공유기 80·443/TCP → 이 PC.
2. `deploy/domain.txt`(도메인), `deploy/acme_email.txt`(이메일), `caddy.exe`(`deploy/` 또는 PATH) 준비.
3. `start_server.bat https`. Caddy가 인증서를 자동 발급·갱신하고(ZeroSSL 우선, Let's Encrypt 보조) `127.0.0.1:8090`으로 넘긴다. 클라는 자동으로 `wss://`를 쓴다.

웹서버는 `Builds/WebGL` 밖 요청을 거부하고 GET/HEAD만 받는다. 한 IP에서 동시 8명까지다.

### 17.5 더미 클라이언트 (`server/DummyClient`)

빈자리를 채우고 부하를 거는 C++ IOCP 콘솔. 게임 서버에 TCP로 직접 붙는다. 자세한 사용법은 그 폴더의 README.

| 항목 | 내용 |
|---|---|
| `fill` 모드(기본) | 진영마다 사람 + 더미를 100명으로 유지. 더미는 최대 `fill_max` 185. 넘치면 부활 대기 중인 더미부터 뺀다 |
| `fixed` 모드 | 인원을 직접 정한다. 무인 실행 `--count N --duration 초` |
| 생존전 | 허브 연결 1개가 빈자리 요청을 받아 대기 더미를 보낸다(최대 `br_max` 200). 다음 원 밖이면 안쪽으로 걷는다. 결과를 받으면 나가서 대기 |
| 인식 | 앞 160°, `engage_range` 60m, 벽·연막에 가리지 않은 적. 잡은 대상은 인식 거리를 벗어날 때까지 유지, 빈사 아닌 적 우선 |
| 강도 | 진영마다 낮음 50 / 보통 30 / 높음 20%. 약함 w(`weakness_min` 0.2 ~ `weakness_max` 1.0)에 따라 반응 +300ms × w, 사격 간격 × 1.1(1 + w), 조준 오차 ±8° × w, 리드 확률 1 − w |
| 진영전 행동 | 교전 → 빈사 아군 구하기(1명당 1명) → 파티장 따라가기(60m) → 점령·수비(50%). 진열대에서 폭발 무기를 뺀 무작위 무기를 든다 |
| 파티 | 약 60%가 2~4명 파티. 사망할 때 2%는 접속을 끊고 다른 이름으로 다시 들어온다 |
| 하지 않는 것 | 줍기, 소모품, 수류탄, 점프, 슬라이딩 |
| 로그 | `logs/dummy_*.log`: DISCONNECT, ENTER_FAIL, CONNECT_FAIL, MAP_MISMATCH, CRASH |

- `dummy_config.txt`의 `dummy_token`, `roll_*`, `capture_range`, `revive_ms`, `obstacle_map`은 서버와 같아야 한다.
- 위치 보정·킥이 0이 아니면 더미 로직이나 서버 검증에 문제가 있다는 뜻이다.

---

## 18. 진영전 · 파티 (보조 모드)

### 18.1 개요

A팀(L) 대 B팀(R), 진영당 100명(사람 + 더미). 색은 나를 기준으로 우리 파랑, 상대 빨강, 중립 회색, 파티원 이름 초록. 끝없는 전쟁으로, 승리하면 결과를 보여 주고 초기화한다.

### 18.2 영토

- 영토 단위 = 지명 15곳(3.2). 본진(A 얼음 미로, B 연료 저장소)은 항상 그 진영 소유이고 점령할 수 없다.
- **연결 영토** = 본진에서 이웃 표를 따라 자기 거점만 밟아 닿는 거점.
- **점령 가능** = 내 소유가 아니고 본진이 아니며, 내 연결 영토와 이웃한 거점.
- **고립**: 연결이 끊긴 거점은 30초 뒤 중립이 된다. 그 전에 다시 이어지면 취소.
- 깃발은 본진을 뺀 거점마다 1개(거점 중심). 부활 거점은 본진마다 3개 + 나머지 거점마다 1개 = 19개. 서버가 `SC_WAR_POINTS`로 보낸다.

### 18.3 점령

- 깃발 20m(`capture_range`) 안에 살아 있는 플레이어가 있으면 자동으로 참여한다. 이동·사격 중에도 되고 빈사는 제외.
- 점령 쪽 인원이 더 많으면 게이지가 오르고 적으면 내려간다. 같으면 멈춘다. **속도는 인원 차와 상관없이 한 단계 30초.** 아무도 없으면 초당 1% 감소.
- 상대 소유 → 중립 → 내 소유, 두 단계다. 중립 거점은 먼저 게이지를 올린 진영 쪽으로 찬다.

### 18.4 부활

- 빈사가 된 순간부터 30초 뒤 부활한다(빈사 없이 죽으면 사망 시점부터).
- 사망 화면의 [부활 위치 지정]으로 전체 맵에서 거점을 고른다. 고르지 않거나 쓸 수 없으면 본진의 거점 중 주변 인원이 가장 적은 곳.
- 전방 거점을 쓸 수 없는 경우: 고립됨, 상대가 게이지를 올리는 중, 최근 30초 안에 상대가 올린 적 있음.
- 거점 8m 안 무작위 빈 자리. 파티는 같은 본진 거점 3m 안에 모인다. 장비는 시작 장비로 초기화되고 점수는 유지된다.

### 18.5 승패 · 초기화

- 상대 본진과 이웃한 거점을 하나라도 소유하면 즉시 승리.
- 결과 15초 동안 사격·점령·피해가 없다. 결과창에는 진영별 킬·점령 수, 진영별 피해량 상위 5명, 내 기록이 나온다. 빈사 체력에 준 피해는 세지 않는다.
- 초기화: 영토, 점수, 킬, 엄폐물, 가방, 바닥 아이템을 되돌리고 전원 본진에서 부활. 진영과 파티는 유지.

### 18.6 점수

처치 +10, 점령 기여(게이지 변화를 참여자끼리 나눠 10%마다) +1, 점령 단계 완료에 참여 +20. 사망해도 유지되고 초기화 때 0이 된다.

### 18.7 빈사 · 살리기

- 체력 0 → 빈사: 체력 300, 초당 18 감소(약 16.7초), 기어가기 1.6 m/s, 다른 행동 불가. 적 탄에 맞으면 더 줄고 0이면 사망. 처치 점수는 빈사로 만든 사람에게.
- 살리기: 아군이 2m 안에서 F를 5초 유지. 살리는 중에는 시간 감소가 멈춘다. 한 번에 1명. 부활 체력 90.

### 18.8 본진 효과

- **민병대**: 본진 영역에 들어갈 때마다 이동 +200%, 10초에 걸쳐 0으로 줄어든다. 피격·사격·우리 영토 밖이면 끝난다. 속도 계산은 `EstServerNow` 기준이다(`Time.time`을 쓰면 프레임이 끊길 때 속도 위반이 난다).
- **영역 회복**: 본진 영역 또는 우리 깃발 20m 안에서 초당 6.
- **진열대**: 본진 부활 거점마다 주무기 전 종류, 연막탄, 방탄복 Lv3, 가방 Lv3. 2.5m 안에서 F(서버는 부활 거점 12m 안이면 허용). 주무기 1번 칸을 바꾸고 물고기를 5개까지, 수류탄을 1개까지 채운다. 끼운 악세서리는 인벤토리로 옮긴다. 테스트용이며 나중에 상점으로 바꾼다.

### 18.9 파티

- 타이틀 로비에서만 만든다. 최대 4명, 코드 6자(`ABCDEFGHJKMNPQRSTUVWXYZ23456789`).
- 파티장: 봇 추가·빼기, 내보내기, 시작(진영 선택). 나가면 다음 칸의 사람이 파티장이 되고, 사람이 없으면 해산.
- 시작할 때 사람 전원의 자리가 그 진영에 있어야 한다. 봇은 더미 프로세스가 `SC_DUMMY_REQUEST`를 받아 접속시키고, 원래 파티장이 나가면 함께 나간다.
- 게임 안에서는 목록, 위치·HP(1초마다, 시야 밖 포함), 관전, [나가기]만 있다.
- 파티 인원과 입장 예약은 `PartyDirectory`가 락 안에서 함께 관리한다. 방에 파티원이 없으면 60초 뒤 코드가 만료된다.

### 18.10 진영 배정 · 더미

- 진영 전체 최대 120명, 사람은 최대 100명. 넘으면 `TEAM_LOCKED`.
- **더미 식별**: `dummy_token`과 같은 값을 `CS_ENTER_GAME.DummyToken`에 실은 연결만 더미다. 0이면 사람, 틀리면 `BAD_TOKEN`. 다른 플레이어에게는 더미 여부를 보내지 않는다.
- 총알은 아군을 통과하고 폭발은 아군에게도 피해를 준다(5.6).

### 18.11 화면

- 바닥에 영토 색, 깃발에 게이지 원. 점령 원 안이면 "점령 중 / 방어 중 / 점령 불가"와 양쪽 인원.
- 소유 → 중립 단계의 게이지는 중립색, 중립 → 소유 단계는 진영색.
- 상단에 영토 비율과 진영 인원, 공격받는 거점과 고립 알림, 화면 밖 목표 화살표.

---

## 19. 생존전 (주 모드)

솔로, 정원 100명(사람 + 더미). 서버 `BattleRoyale.cpp`, 클라 `BrSession` / `BrManager`.

```mermaid
flowchart LR
    L[대기실<br/>피해 없음] -->|카운트다운| P[비행기] -->|F 또는 자동| F[낙하 10초] --> G[진행<br/>파밍·자기장] -->|1명 남음| E[결과 15초] --> L
```

### 19.1 대기실

- 빙상 활주로 (690, 268) 반경 12m에 스폰. 움직이고 쏠 수 있지만 피해, 넉백, 엄폐물 피해가 없다.
- 사람이 1명 이상이면 60초 뒤 시작. 정원이 차면 5초 안에 시작. 시작 순간 2명 미만이면 다시 기다린다.
- **빈자리 채우기**: 카운트다운 동안 3초마다 방이 더미 허브(`CS_DUMMY_HUB`로 등록한 연결)에 모자란 수를 요청한다. 넘치게 온 더미는 예약에서 거절된다.

### 19.2 비행기 · 낙하

- 경로는 맵 가운데 근처의 한 점을 지나는 무작위 직선이고 속도 30 m/s. 이륙은 시작 1초 뒤.
- 비행기 안에서는 비행기 아래 섹터의 관전자다. F·Space로 뛰어내리며, 사람은 경로의 90%, 더미는 15~85% 지점에서 자동으로 떨어진다.
- 낙하 10초 동안 수평 이동만 되고(18 m/s) 벽 판정이 없으며 맞지도 쏘지도 않는다.
- 착지 자리가 막혀 있으면 80m 안의 가장 가까운 빈 땅으로 옮긴다. 착지 직후 0.3초 동안 온 이동은 흡수한다.

### 19.3 시작 장비 · 더미

6.1의 시작 장비(균형 권총 + 물고기 2). 더미는 줍지 못하므로 폭발 무기를 뺀 무작위 주무기 하나를 더 받고(`br_dummy_guns`), 죽으면 가방에 남긴다.

### 19.4 자기장 (`br_zone`)

`"대기ms,축소ms,다음 반지름,초당 피해; ..."`. 7단계, 약 12분.

| 단계 | 대기(초) | 축소(초) | 다음 반지름(m) | 초당 피해 |
|---|---|---|---|---|
| 1 | 60 | 100 | 480 | 3 |
| 2 | 45 | 85 | 330 | 6 |
| 3 | 40 | 75 | 215 | 12 |
| 4 | 35 | 65 | 130 | 18 |
| 5 | 30 | 55 | 70 | 27 |
| 6 | 25 | 45 | 30 | 36 |
| 7 | 20 | 40 | 0 | 48 |

- 시작 원은 맵 전체를 덮는다. 첫 공지는 비행이 끝나고 낙하 시간이 지난 뒤, 이후에는 축소가 끝나는 즉시 다음 공지.
- 다음 원은 지금 원 안에 완전히 들어가고, 중심이 걸을 수 있는 칸이며, 원 안의 걸을 수 있는 비율이 30% 이상이어야 한다. 60번 안에 못 찾으면 비율이 가장 높았던 후보.
- 1초마다 원 밖 플레이어에게 피해(낙하 중 제외). 방탄복이 막지 못하고 먹기를 끊는다. **마지막 1명은 자기장으로 죽지 않는다.**
- `map/antarctic/out/zone.json`의 피해 값은 체력 100 기준이다. 게임 값은 3배로 올린 `game_config.txt`가 원본.

### 19.5 탈락 · 결과

- 빈사 없이 바로 탈락하고 부활이 없다. 탈락하면 `SC_BR_RESULT`(순위, 처치, 피해, 생존 시간, 처치자)를 받고 계속 관전하거나 타이틀로 간다. 판 중에 나가도 탈락이다.
- 자기장에 죽으면 10초 안 마지막 가해자가 처치자다.
- 1명이 남으면 결과 15초 뒤 전원 대기실로 돌아가 다음 판을 기다린다.

### 19.6 파밍 (`loot.txt`)

- 판을 시작할 때 파밍 지점 2,400곳(`map/antarctic/out/loot_points.txt`)마다 한 번씩 굴린다. 실제로 약 2,000개가 놓이고 그중 총이 약 600자루다.
- 순서: 빈 곳 여부 → 묶음(소총, 산탄총, 방탄복, 악세서리…) 무게 추첨 → 묶음 안에서 고르게. 등급이 있는 아이템은 레벨 비율을 먼저 뽑는다.

| 지점 등급 | 빈 곳 | 레벨 하 / 중 / 상 |
|---|---|---|
| 하 | 35% | 70 / 25 / 5 |
| 중 | 15% | 45 / 40 / 15 |
| 상 | 0% | 20 / 45 / 35 |

묶음별 무게는 `loot.txt`가 원본이다. 물고기는 한 묶음에 2개.

---

## 20. 옛 장 번호 대응표

v0.33에서 버전별로 덧붙이던 장(18~34장)을 주제별로 합쳤다. 코드 주석·README·배치 파일에 남은 번호는 아래에서 찾는다. 0~17장은 같은 주제를 유지한다(세부 번호는 표 참고).

| 옛 번호 | 지금 | 옛 번호 | 지금 |
|---|---|---|---|
| 3.1 시야 · 3.2 카메라 | 3.1 · 4.2 | 21장 지형 색 | 3.3 |
| 3.4 구역 번호 | 3.2 (지명) | 22장 거점 영토 | 3.2, 18.2 |
| 4.2 구르기 · 4.3 조준선 | 4.5 · 꺼짐 | 23장 송신 시각·보간 | 9.2, 9.5 |
| 5.3 산탄 · 5.4 전환·내구도 | 5.4 · 5.3 | 24.1 시점 · 24.1a 마우스 잠금 | 4.2 · 4.3 |
| 6.2 붕대 | 6.6 | 24.2~24.4 높이·점프 | 3.4, 4.6, 11.1 |
| 6.3 상호작용 · 6.5 가방 | 6.9 | 25장 유탄·폭발·넉백 | 5.5, 5.6 |
| 6.4 에어드랍 | 6.10 (꺼짐) | 26장 생존전 | 19장 |
| 8.5 아이템 패킷 | 8.2, 8.3 | 27장 탄 높이 | 5.4, 11.3 |
| 18.7 BMP 깃발·거점 | 3.3, 18.2 | 28장 쿨타임·Q | 5.3, 4.1 |
| 18.8 에어드랍 위치 | 6.10 | 29.1 섹터·사거리 | 3.1, 5.2 |
| 18.12 · 19.18 · 20.13 패킷 | 8장 | 29.2 인벤토리 · 29.3 방탄복 | 6.1, 6.2 · 6.5 |
| 18.16 · 19.13 · 20.8 더미 | 17.5 | 29.4 사망 가방 · 29.5 연막 | 6.9 · 5.5 |
| 19.3 · 20.4 점령 | 18.3 | 30장 · 32.1~32.3 슬라이딩 | 4.7 |
| 19.4 관전 | 7.3 | 31장 남극 맵 | 3장 |
| 19.7 HTTPS | 17.4 | 32.4 애니메이션 | 4.9 |
| 19.8 스태미나 · 20.2 탄창 | 꺼짐 (4.4 · 5.1) | 32.5 구르기 단계 | 4.5 |
| 19.10 모바일 | 4.8 | 33.1 무기군 | 5.2 |
| 19.11 · 19.12 로비·파티 | 7.1, 18.9 | 33.2 상태 이상 | 6.7 |
| 19.15 · 20.6 빈사 | 18.7 | 33.3~33.5 악세서리·보조장비 | 6.1~6.4 |
| 19.17 · 20.12 검수 결정 | 각 주제의 장 | 33.6 소모품 | 6.6 |
| 20.3 진열대 · 20.5 민병대 | 18.8 | 33.7 바닥 아이템 | 6.8, 19.6 |
| 20.7 결과 통계 | 18.5 | | |
| 20.10 십자선·시야 | 12.3, 3.1 | 19.1 · 20.11 구역 격자·깃발 | 3.2, 18.2 |
| 18.13 · 18.14 서버·설정 | 10.1, 10.6 | 19.2 승리 조건 | 18.5 |
| 18.15 클라 | 12.2 | 19.14 피해 숫자 · 19.16 사망 화면 | 12.3 · 18.4 |
| 19.5 · 19.6 가방·획득 | 6.9 | 19.9 시작 로고·템플릿 | 4.8 |
| 20.1 구르기·달리기 | 4.4, 4.5 | 20.9 진영 이름·색 | 18.1 |
| 20.14 · 20.15 수정 모음 | 각 주제의 장 | 22.7 시야 안개 끔 | 3.1 |
| 34장 연습장 줍기·장비창 | 12.5 | | |

---

## 변경 이력

자세한 옛 내용은 git 기록의 `GAME_SPEC.md`에 있다.

| 버전 | 날짜 | 요약 |
|---|---|---|
| **v0.34** | 2026-12-25 | 연습장 과녁 체력 1000(1초마다 회복)·명중 효과·총잡이 |
| v0.33 | 2026-12-25 | 문서 정리: 버전별로 쌓인 18~34장을 주제별로 통합, 폐지된 규칙·옛 수치·검증 기록 삭제, 코드·설정과 대조. 게임 변경 없음 |
| v0.32 | 2026-12-25 | 연습장 줍기·장비창·악세서리 (`ItemRules.cs`) |
| v0.31 | 2026-12-24 | 무기 18종·체력 300, 주무기 2칸, 악세서리·보조장비 58종, 상태 이상, 소모품 3종, 생존전 바닥 아이템·아이콘 (프로토콜 v17) |
| v0.30 | 2026-12-23 | 구르기 = 방향키 두 번(0.6초·9m), 걷기 5·슬라이딩 16 m/s, 속도감 연출, 펭귄 애니메이션 수정 |
| v0.29 | 2026-12-23 | 게임 맵을 남극 맵(1320×1320m)으로 교체, 자기장 7단계 |
| v0.28 | 2026-12-17 | 슬라이딩, 점프 수치 변경 |
| v0.27 | 2026-12-12 | 인벤토리·장비창·방탄복·가방·연막탄, 섹터·사거리 60m (v16) |
| v0.26 | 2026-12-12 | 탄창 폐지 → 무기별 쿨타임, HUD 카툰 스타일 |
| v0.25 | 2026-12-11 | 탄 높이 판정 (v15), 연습장 |
| v0.24 | 2026-12-10 | 생존전 뼈대 (v14), 마우스 잠금·가상 커서 |
| v0.23 | 2026-12-10 | 숄더뷰, 높이 필드·점프, 유탄·수류탄·폭발·넉백 (v13) |
| v0.22 | 2026-11-20 | 보낸 클라 시각으로 원격 보간 (v12) |
| v0.21 | 2026-11-19 | 섬 맵, 거점 연결표 영토 (v11) |
| v0.18~v0.20 | 2026-11-12~13 | 빈사, 파티 로비, HTTPS, 모바일, 진열대, 민병대, 지형 (v9~v10) |
| v0.16~v0.17 | 2026-11-11~12 | 100대100 진영전·파티 (v8) |
| v0.1~v0.15 | 2026-09-30~10-01 | 개인전, 되감기 검증, BMP 맵, 파괴 가능 엄폐물, 더미 클라이언트 (v1~v7) |
