# escape_from_blockov 게임 명세서 v0.30

> 작성일: 2026-11-12 (v0.21: 2026-11-19, v0.22: 2026-11-20, v0.23·v0.24: 2026-12-10, v0.25: 2026-12-11, v0.26: 2026-12-12, v0.28: 2026-12-17, v0.29·v0.30: 2026-12-23)
> 대상: Unity 6000.6.3f1 클라이언트(`client/escape_from_blockov`), NetLib 기반 게임 서버(`server/GameServer`), WS↔TCP 게이트웨이(`server/gateway`), 더미 클라이언트(`server/DummyClient`)
> 선행 문서: `server/ContentEchoServer/CONTENT_SERVER_LIBRARY.md`, 맵 섹터 규격(`claude/map-sector-spec.md`)
> 이 문서는 **현재 동작**을 기술한다. 버전별 변경 내역은 맨 끝 「변경 이력」에만 짧게 남긴다.
> **v0.17**: 개인전 → 100대100 진영전 + 파티를 **구현**했다(프로토콜 v8). 진영전 규칙은 **18장**이 기준이며, 3~17장의 개인전 서술과 충돌하면 18장을 따른다(각 장으로 합치는 정리는 남은 작업). 설계와 달라진 점은 18.18.

---

## 0. 요약

| 항목 | 내용 |
|---|---|
| 장르/플랫폼 | 2.5D 탑다운 PvP 슈팅, Unity WebGL |
| 진입 흐름 | 로비 없음. 타이틀에서 이름 입력 → 즉시 방 배정 → 전투 |
| 방 구성 | 다중 방 자동 배정. 방 = `BattleContent` 인스턴스. 정원 `room_capacity` 300, 방 4개 |
| 전송 | WebSocket 단일(에디터/Standalone 포함). 서버까지는 게이트웨이가 WS↔TCP 중계 |
| 패킷 | NetHeader 5B + 페이로드 ≤ 512B, 암호화 없음(Code 119만 검사), 프로토콜 v8 |
| 하트비트 | 서버 타임아웃 3분, 클라 60초마다 `CS_HEARTBEAT` |
| 레이턴시 | `CS_PING`/`SC_PONG`(2초)으로 RTT 측정·시각 동기화, 화면 좌상단 표시 |
| 이동 | 클라 권위 + 서버 검증(속도·맵 경계·엄폐물). 위반 시 위치 보정. Shift 달리기 ×1.5 |
| 구르기 | Space: 키보드 이동 방향으로 이동속도×3, 0.25초(약 9m), 쿨타임 3초, 엄폐물 앞 정지, 무적 없음 |
| 피격 | 오토타게팅: 사수 클라가 판정·보고 → 서버가 발사 시각 기준 과거 위치로 되감아 검증 |
| 시야 | 기준 섹터 + 인접 8섹터(3×3, 섹터 50m). 브로드캐스트도 3×3 한정(랭킹·접속 인원·에어드랍만 방 전체) |
| 엄폐물 | BMP 1픽셀 = 1m. 검정 = 벽(이동·총알 차단), 회색 = 낮은 엄폐물(이동만 차단, 베이지 사선 줄무늬로 표시), 빨강 = 파괴 가능한 엄폐물(체력 10~100, 파괴되면 30초 동안 바닥 잔해만 남아 지나갈 수 있음, 약 3,000개) |
| 무기 | 슬롯 1 특수 무기(샷건·저격총, 내구도), 슬롯 2 기본 무기(권총, 무한), 슬롯 3 붕대(최대 5) |
| 에어드랍 | 1분 주기, 투하 30초 전에 예정 위치를 방 전체에 공개(전체 맵에 위치·남은 초), 방 인원 30명당 1개(최대 7), 첫 입장 즉시 생성, 특수 무기를 가져가면 즉시 제거. 화면 밖이면 가장자리 세모 화살표로 방향·거리 표시 |
| 가방 | 쓰러진 자리에 30초. 특수 무기(남은 내구도)·붕대 |
| 전체 맵 | M 토글, 구역 번호 1~100, 휠 줌·드래그, Esc 닫기 |
| 스폰 | 주변 3×3 섹터 인원이 가장 적은 섹터 안 무작위 위치. 스폰 이펙트(빛 기둥 + 바닥 링) |
| 사운드 | 무기별 발사, 명중, 피격, 처치, 엄폐물 피격·파괴, 스폰. 다른 사람 발사 소리는 거리 감쇠·좌우 방향 |
| 사망 | 결과창 → 타이틀 복귀(연결 종료). 점수 소멸 |
| 점수/랭킹 | 킬 시 +1 + floor(피해자 점수 × 0.5). 방 내 상위 3명 우상단 표시 |
| 닉네임 | 1~12자(UTF-16), 양끝 공백 제거, 중복 허용, 비면 `Guest####`. 식별은 서버 발급 PlayerID |
| 교전 밀도 | 넓은 맵에 드문 교전은 의도된 설계 |
| **진영전 (18장)** | 100대100 진영전(구역 깃발 점령·끝없는 전쟁·30초 부활, 방 1개를 더미로 상시 200명 유지), 파티(코드 6자, 최대 4명), 프로토콜 v8. 위 표의 방 구성·사망·점수·스폰·에어드랍 위치는 18장 규칙으로 바뀌었다 |

---

## 1. 게임 개요

- **목표**: 적을 처치해 점수를 쌓고 방 내 상위 3위 안에 드는 것. 죽으면 점수를 잃고 처음부터 다시 시작한다(slither.io식 긴장감).
- **한 판의 흐름**: 접속 → 스폰 → 탐색·이동/사격·아이템 획득 → (처치 시 점수 흡수) → 사망 → 결과창 → 타이틀.
- **맵 성격**: 1500×1500m 맵에 소수가 흩어져 있어 조우가 드물다. 에어드랍이 인원이 많은 곳에 떨어져 조우를 유도한다.
- **영속성 없음**: 계정·DB·저장 없음. 서버 재시작 시 모든 상태 초기화.

---

## 2. 시스템 구성

### 2.1 현재 구성 (게이트웨이)

```mermaid
flowchart LR
    C1[Unity WebGL<br/>jslib WebSocket] -- "WebSocket binary" --> WEB
    WEB[serve_webgl.js :8090<br/>페이지 + /ws 중계] --> GW
    C2[Unity Editor/Standalone<br/>ClientWebSocket] -- "WebSocket binary" --> GW
    GW[WS↔TCP 게이트웨이 :8080<br/>server/gateway] -- "TCP 1:1<br/>(NetHeader 바이트 그대로)" --> EC
    D[DummyClient<br/>TCP 직접] --> EC
    subgraph GS["게임 서버 :10301 (Windows, NetLib)"]
        EC[EntryContent<br/>이름 수신·방 배정]
        B1[BattleContent #0]
        Bn[BattleContent #N]
    end
    EC -- Move_Content --> B1 & Bn
```

### 2.2 목표 구성 (NetLib 네이티브 WebSocket, 14.2)

```mermaid
flowchart LR
    C[Unity 클라이언트] -- "wss" --> TLS[TLS 종단<br/>nginx stream 등] -- "ws (TCP)" --> NL[NetLib<br/>WS 핸드셰이크·프레이밍] --> EC[EntryContent] --> B[BattleContent ×N]
```

- 게이트웨이는 **바이트 투명 중계**만 한다(패킷 해석 없음).
- **WS 메시지 ↔ 패킷 계약**(두 구성 공통):
  - 클라 → 서버: WS 바이너리 메시지 1개 = NetHeader 패킷 **정확히 1개**.
  - 서버 → 클라: WS 바이너리 메시지 1개 = NetHeader 패킷 **1개 이상**(경계는 보장하지 않음).
  - 수신측은 WS 메시지 경계를 신뢰하지 않고 **바이트 스트림으로 재조립**한다.
- 서버는 사람 클라와 더미 클라를 구분하지 않는다(같은 프로토콜, 같은 검증).

---

## 3. 월드 / 맵

| 항목 | 값 |
|---|---|
| 씬 | `Assets/Scenes/TestArena.unity` (빌드 인덱스 1) |
| 단위 | 1 unit = 1 m. 평면은 X-Z, Y는 높이(게임 로직은 2D X-Z만 사용) |
| 섹터 | **50×50m, 30×30개**, 월드 1500×1500. 원점 = 섹터(0,0) 좌하단 |
| 섹터 계산 | `sx = floor(x/50)`, `sy = floor(z/50)`, 인덱스 `sy*30+sx` (클라 `SectorGrid.cs`, 서버 `MapConst`/`SectorMap.h`) |
| 이동 가능 영역 | 외벽 두께 2 → `x, z ∈ [2.0, 1498.0]` |
| 바닥 | 섹터 체커 무늬 쿼드 1장(`Ground`, 텍스처 30×30, 1텍셀 = 1섹터). 메뉴 `Blockov/Map/Rebuild Sector Ground` |
| 스폰 | 고정 지점 없음. 서버가 인원 분포로 정한다(아래) |
| 엄폐물 | `map/obstacles.bmp` (3.3) |

**스폰 선택(서버)**: 900개 섹터마다 그 섹터와 인접 8섹터(3×3, 시야 범위)의 살아있는 인원을 세어 **가장 적은 섹터들 중 무작위** 1개 → 그 섹터 안 무작위 위치(경계에서 4m 안쪽). 그 지점이 엄폐물과 겹치면 가장 가까운 빈 칸으로 옮긴다(`ObstacleMap::FindFree`). 입장한 본인과 시야 안 플레이어에게 스폰 이펙트가 재생된다(12.4).

**테스트 모드**(`test_mode: true`): 섹터 (`test_spawn_sector_x`, `test_spawn_sector_y`)(기본 (0,0)) 안의 무작위 위치(경계에서 반지름+4m 안쪽)에 스폰하고, 엄폐물과 겹치면 가까운 빈 칸으로 옮긴다. 서버 시작 로그와 대시보드에 `[TEST MODE]`가 표시된다.

### 3.1 시야

- 서버 시야(3×3 섹터, `view_sector_radius` 1)는 플레이어가 섹터 경계에 있을 때 한 방향으로 **최소 50m**를 보장한다.
- 무기 사거리는 **≤ 50**(= 섹터 크기 × `view_sector_radius`). 서버가 무기 테이블 로드 시 초과값을 50으로 자른다(안 보이는 적을 맞추는 일 방지).
- 엄폐물은 이동·총알만 막고 시야(정보 송신)는 막지 않는다.

### 3.2 카메라

- 2.5D 정사영 사선 카메라(피치 55°), 로컬 플레이어 추적.
- 보이는 반경 기본 25. 디버그용으로 `[` 줌인 / `]` 줌아웃(누르는 동안 연속, 초당 약 ×2.5, 범위 15~200)이 있으며 화면 조작 안내에는 표시하지 않는다(16장 열린 이슈 1).
- 50~200 구간은 서버가 정보를 주지 않을 수 있어 적이 화면 안에서 나타나거나 사라질 수 있다(디버그 중 허용).

### 3.3 엄폐물 맵 (BMP)

| 항목 | 규칙 |
|---|---|
| 파일 | `map/obstacles.bmp` (저장소 최상단 `map/`). 서버 설정 `obstacle_map`, 클라는 임포트 도구로 반영 |
| 크기 | **1500×1500 픽셀**, 1픽셀 = 월드 1m×1m 칸. 크기가 다르면 있는 부분만 읽고 나머지는 빈 칸 |
| 좌표 | 이미지 **왼쪽 아래 = 월드 (0,0)**, 오른쪽 = +X, 위쪽 = +Z. 픽셀 (px, 위에서부터 py) → 칸 `x = px`, `z = 1499 - py` |
| 형식 | 무압축 BMP 1/4/8/24/32비트 (그림판 기본 저장 형식 모두 가능) |
| 색 판정 | 밝기 `L = (299R + 587G + 114B) / 1000` |
| **벽** (Wall) | `L < 64` (검정) → 이동 차단 + 총알 차단 |
| **낮은 엄폐물** (Low) | `64 ≤ L < 224` (회색) → 이동 차단, 총알 통과 |
| **파괴 가능** (Destructible) | `R ≥ 150` 이고 `G ≤ 100`, `B ≤ 100` (빨강, 밝기 판정보다 먼저) → 멀쩡할 때 이동·총알 차단, 파괴되면 통과(3.6). 체력 단계 `level = 1 + (R − 150) × 9 / 105`(정수 나눗셈, 1~10), 체력 = level × 10 |
| 빈 칸 | `L ≥ 224` (흰색) |
| 맵 밖 | 벽으로 취급 |
| 해시 | 1500×1500 칸 값을 z 오름차순·x 오름차순으로 FNV-1a 32bit. 칸 값 = 빈 칸 0, 낮은 엄폐물 1, 벽 2, 파괴 가능 `3 + level × 16`. 서버가 `SC_ENTER_GAME.MapHash`로 전달, 클라는 임포트 시 계산한 값과 비교해 다르면 화면 상단에 "맵 데이터가 서버와 다릅니다" 경고. 서버가 맵을 못 읽으면 해시 0(엄폐물 없이 실행)이라 경고가 뜬다 |

**파괴 가능한 엄폐물 색** (G = B = 40 기준, 그림판 '색 편집'에서 빨강 값만 입력)

| 체력 | 10 | 20 | 30 | 40 | 50 | 60 | 70 | 80 | 90 | 100 |
|---|---|---|---|---|---|---|---|---|---|---|
| R | 150 | 162 | 174 | 186 | 198 | 210 | 222 | 234 | 246 | 255 |

- **같은 색(같은 R)으로 상하좌우가 이어진 칸 묶음 = 엄폐물 1개**. 서로 다른 엄폐물로 두려면 한 칸 이상 띄우거나 색을 다르게 한다.
- 엄폐물 번호(id)는 z 오름차순·x 오름차순으로 칸을 훑다가 처음 만나는 묶음부터 0, 1, 2, … (서버·클라 동일).

**그림판으로 편집하기**
1. `map/obstacles.bmp`(약 1.1MB, 4비트 16색, 빨강 10단계를 넣은 전용 팔레트)를 그림판으로 연다.
2. 검정(벽)·회색(낮은 엄폐물)·빨강(파괴 가능, 위 표)·흰색(지우기)으로 그린다. 확대(Ctrl+휠)해서 1픽셀 단위 편집 가능. 캐릭터 지름이 1m이므로 통로는 2픽셀 이상.
3. **다른 이름으로 저장 → 24비트 비트맵**. 16색으로 저장하면 그림판 기본 팔레트로 바뀌어 빨강 단계가 사라진다. PNG/JPG는 읽지 못한다.
4. 서버: 재시작하면 반영. 시작 로그와 대시보드 `[Map]` 줄에서 벽/낮은 칸 수와 해시를 확인(`NOT LOADED`면 경로 문제).
5. 클라: Unity 메뉴 **`Blockov/Map/Import Obstacles (default BMP)`**(또는 `Blockov/Map/Obstacle Map Importer...` 창에서 다른 BMP 선택) → TestArena 씬의 `Obstacles` 루트와 `Resources/Map/obstacle_map.bytes` 갱신, 씬 저장. 이후 WebGL 재빌드.
6. 서버 해시와 클라 해시(임포터 로그, 게임 화면 경고 유무)가 같아야 한다.

**클라 임포트 도구** (`Assets/Editor/ObstacleMapImporter.cs`)
- BMP → 칸 배열 → 같은 칸 값끼리 **최대 직사각형으로 병합**(그리디) → `Resources/Map/obstacle_map.bytes`(`"BKOM"`, 버전 2, 크기, 해시, 사각형 목록 `{type u8, x/z/w/h u16, cover u16}`, 엄폐물 목록 `{maxHp u8}`). 파괴 가능 사각형은 속한 엄폐물 id를 가진다.
- 벽·낮은 엄폐물은 256m 청크 단위로 합친 메시를 `Assets/Map/Generated/ObstacleChunks.asset`에 만들고 씬 `Obstacles` 아래에 배치(벽 높이 2.5m, 낮은 엄폐물 1.1m — 임포터 창에서 변경, 재질 `M_Obstacle_Wall`/`M_Obstacle_Low`). 메시에 UV(윗면 = 월드 X·Z, 옆면 = 둘레·높이)를 넣어 낮은 엄폐물 재질의 사선 줄무늬 텍스처(`Assets/Materials/Arena/T_LowStripes`)가 1m당 1회 반복되게 한다. 이전 생성물은 휴지통으로 이동.
- 파괴 가능한 엄폐물은 높이가 바뀌므로 정적 메시에 넣지 않는다. 씬의 `Covers` 오브젝트(`CoverManager`)가 실행 시 `obstacle_map.bytes`를 읽어 엄폐물마다 상자를 만든다(멀쩡 2.0m, 파괴되면 0.15m 잔해, 재질 `Resources/Materials/M_Cover`).
- 런타임(`ObstacleMap.cs`)은 `obstacle_map.bytes`로 이동·총알 판정 격자를 만든다(충돌·전체 맵용, 씬 메시와 독립).
- 예시 맵: `map/generate_example_map.py`(numpy·scipy, 시드 고정). 1500×1500, 벽 23,709칸 / 낮은 엄폐물 11,765칸 / 파괴 가능 10,339칸 = 3,000개(기존 벽 일부를 바꾼 750개 + 빈 곳의 상자 2,250개), 해시 `0xC89DE93F`.

### 3.4 구역 번호

- 섹터 3×3(150m)을 한 **구역**으로 묶어 10×10 = 100개.
- 번호는 왼쪽 위(북서)가 1, 오른쪽으로 증가, 행 단위로 아래로: `번호 = (9 - ⌊sy/3⌋) × 10 + ⌊sx/3⌋ + 1` (1~100).
- 화면의 모든 위치 표기(에어드랍 공지·전체 맵·루팅 창·디버그 줄)는 `구역 37` 형식이다. 서버는 패킷·로그에서 섹터 (sx, sy)를 쓰고 변환은 클라가 한다(`GameSession.RegionNumber/RegionLabel`).

### 3.5 전체 맵 (M)

- 전투 중 **M**으로 토글, **Esc**로 닫기(루팅 창도 함께 닫힘). 열 때마다 1배·내 위치 기준으로 초기화.
- 전체 1500×1500 맵을 텍스처(1px = 1m, `ObstacleMap.BuildMinimap`, 최초 1회 생성)로 표시: 벽 짙은 색, 낮은 엄폐물 밝은 베이지, 파괴 가능 엄폐물 빨강, 섹터 경계 가는 선, 구역 경계 굵은 선, 구역 가운데에 반투명 큰 구역 번호.
- 표시 대상: 내 위치(파란 사각형), 현재 카메라 영역(흰 사각형), 에어드랍(주황 사각형, 방 전체의 정확한 위치), **에어드랍 투하 예정 위치**(주황 테두리 원 + 남은 초 `0:25`, 6.4), 파괴 가능한 엄폐물(빨강, 정적 표시). 다른 플레이어와 조준 방향은 표시하지 않는다.
- 조작: **휠로 1~8배 줌**(마우스가 가리키는 지점 고정), **좌클릭 드래그로 이동**. 맵이 열려 있는 동안 사격하지 않는다.

### 3.6 파괴 가능한 엄폐물

| 항목 | 규칙 |
|---|---|
| 정의 | BMP 빨강 칸 묶음 1개 = 엄폐물 1개(3.3). 체력 10~100(색으로 지정). 방마다 상태를 따로 가진다 |
| 멀쩡할 때 | 이동·총알 차단(벽과 같음). 높이 2.0m 상자 |
| 피해 | 탄(산탄 1개)이 맞으면 그 무기의 데미지만큼 체력 감소. 탄은 엄폐물에서 멈춘다. 판정은 사수 클라가 보고하고 서버가 검증(11.3) |
| 파괴 | 체력 0 → **잔해 상태**: 높이 0.15m의 어두운 바닥 잔해만 남고 **이동·총알 모두 통과** |
| 재생 | 파괴 시각 + `cover_regen_ms`(30초) 뒤 체력 최대로 복구. 그 순간 엄폐물 칸에 살아있는 플레이어(캐릭터 원)가 겹쳐 있으면 비켜설 때까지 대기(0.5초마다 다시 확인). 재생된 뒤에는 다시 이동·총알을 막는다 |
| 표시 | **마우스로 가리킬 때만**(지면 위 마우스 지점이 엄폐물 칸에서 0.5m 이내): 멀쩡하면 체력 바, 파괴됐으면 **재생 게이지**(막대 + 남은 초. 서버가 알려준 파괴 시각을 기준으로 클라가 1초마다 갱신, 30초가 지나도 재생되지 않으면 게이지가 찬 채로 '재생 대기') |
| 동기화 | 체력 변화는 엄폐물 주변 3×3 플레이어에게(`SC_COVER_HP`), 파괴·재생은 방 전체에(`SC_COVER_STATE`). 입장 시 파괴된 엄폐물 목록을 받는다 |
| 이동 판정 | 서버 이동·구르기 검증과 클라 충돌은 방의 파괴 상태를 따른다(파괴된 칸은 빈 칸). 상태가 바뀌는 순간 클라·서버 사이에 잠깐 차이가 나면 위치 보정이 날 수 있다(위반으로 세지 않음). 스폰·에어드랍 위치 찾기와 더미 이동은 파괴 여부와 무관하게 항상 막힌 것으로 본다 |

---

## 4. 캐릭터 · 조작

| 항목 | 값 | 비고 |
|---|---|---|
| 형태 | Capsule (높이 2, 반지름 0.5) | 판정은 X-Z 원(반지름 `CharacterRadius`) |
| 이동 속도 `MoveSpeed` | 12 m/s | 서버 설정, 입장 응답으로 전달 |
| 달리기 | Shift 누르는 동안 × `SprintMultiplier`(1.5 → 18 m/s), 스태미나 없음 | 서버 설정, 입장 응답으로 전달 |
| 최대 체력 `MaxHP` | 100 | 자연 회복 없음(붕대로만 회복) |
| 상태 | `ALIVE` → `DEAD` | |

서버 `GamePlayer`는 스탯을 `Stats` 구조체(MaxHP, MoveSpeed, Radius…)로 묶고, 패킷은 현재 HP/MaxHP만 노출한다.

### 4.1 조작

| 입력 | 동작 |
|---|---|
| WASD | 8방향 이동(정규화) |
| Shift | 달리기 |
| 마우스 이동 | 조준(지면 y=0 평면 레이캐스트) |
| 좌클릭 | 사격(누르고 있으면 연사) |
| Space | 구르기 (4.2) |
| 1 / 2 | 특수 무기 / 기본 무기 장착 (5.4) |
| 3 | 붕대 사용 (6.2) |
| F (누르고 있기) | 가방·에어드랍 열기 (6.3) |
| M / Esc | 전체 맵 열기·닫기 (3.5) |
| `[` / `]` | 카메라 줌인 / 줌아웃 (디버그, 화면 안내 없음, 3.2) |
| F3 | 레이턴시 표시 토글 |

### 4.2 구르기 (Space)

- 방향: **키보드 이동 입력 방향**(WASD 8방향). 이동 키를 누르지 않았으면 마지막으로 움직였던 방향, 입장 후 한 번도 움직이지 않았으면 조준 방향.
- 이동속도 × `roll_speed_mult`(3) = 36 m/s로 `roll_ms`(0.25초) → 약 9m. 벽·낮은 엄폐물·멀쩡한 파괴 가능 엄폐물에 닿으면 그 앞에서 멈춘다(0.25m 단위 검사, 서버·클라 같은 계산, 파괴된 엄폐물은 통과).
- 쿨타임 `roll_cooldown_ms`(3초), 무적 없음. 구르는 동안 사격·붕대 불가(붕대 사용 중이면 취소).
- 서버 처리: `CS_ROLL{시작 위치, 방향}` → 쿨타임·시작 위치(서버 위치와 3m 이내)·방향 검증 → **도착점을 서버가 계산**해 위치로 확정, 위치 이력에 시작(now)·도착(now+250) 기록, 3×3(본인 제외)에 `SC_ROLL`.
  - 구르는 0.25초 동안의 `CS_MOVE`는 무시하되, 끝나기 100ms 이내에 도착한 것은 도착 편차로 본다.
  - 구르기 후 첫 `CS_MOVE`가 서버 도착점과 `1m + 구르기 종료 후 경과 시간 × 최고 속도`보다 멀면 `SC_POSITION_CORRECT`(위반으로 세지 않음).
- 연출: 구르는 0.25초 동안 캐릭터(캡슐+총)가 진행 방향으로 몸 중심 기준 앞으로 한 바퀴(360°) 회전, 지나간 자리에 먼지 잔상 4개(회색 구, 0.5초 동안 작아지며 사라짐). 로컬은 `CS_ROLL` 전송 시, 원격은 `SC_ROLL` 수신 후 보간 지연(100ms) 뒤에 재생.

### 4.3 조준선

- 캐릭터에서 마우스 방향으로 **20m 고정 길이**(본인에게만 보임). 벽(총알이 막히는 칸)에 닿으면 그 지점에서 끊긴다. 낮은 엄폐물은 통과.
- 전체 맵이 열려 있으면 표시하지 않는다.

---

## 5. 무기

### 5.1 무기 정의 (`WeaponDef`)

서버가 `weapons.txt`에서 로드하는 **단일 진실 원본**. 입장 시 `SC_WEAPON_DEFS`로 클라에 보내므로 수치 변경 시 클라 재빌드가 필요 없다. 클라는 `WeaponID → 프리팹/사운드/이펙트`만 매핑한다.

| 필드 | 타입 | 설명 |
|---|---|---|
| WeaponID | BYTE | 1~255 |
| Damage | WORD | 1발(산탄 1개) 데미지 |
| Range | float | 사거리(≤50) |
| ProjectileSpeed | float | 탄속 m/s |
| FireIntervalMs | WORD | 연사 간격 |
| ProjectileRadius | float | 탄 반지름 |
| MagazineSize | WORD | 0 = 무한 (현재 0 고정) |
| ReloadMs | WORD | 재장전 시간 (미사용) |
| SpreadDeg | float | 산탄 퍼짐 전체 각도 |
| Pellets | BYTE | 1발당 투사체 수 (≤8) |
| Pierce | BYTE | 관통 가능 추가 대상 수 |
| JitterDeg | float | 흔들림: 발사마다 조준 방향에서 ±JitterDeg 무작위 |
| Durability | WORD | 내구도(발사 1회당 1 감소, 0 → 소멸). 0 = 무한 |
| Slot | BYTE | 1 = 특수 무기, 2 = 기본 무기 |

`weapons.txt` 한 줄: `id name damage range speed intervalMs radius magazine reloadMs spreadDeg pellets pierce jitterDeg durability slot` (마지막 3열 생략 시 0 0 2).

### 5.2 무기표

| ID | 이름 | 슬롯 | 데미지 | 사거리 | 탄속 | 발사 간격 | 산탄 | 퍼짐(전체) | 흔들림(±) | 내구도 |
|---|---|---|---|---|---|---|---|---|---|---|
| 1 | Pistol | 2 기본 무기 | 20 | 32 | 100 | 250ms | 1 | 0 | 3° | 무한 |
| 2 | Shotgun | 1 특수 무기 | 20/발 | 25 | 130 | 1000ms | 5 | 12° (±6°) | 0 | 40 |
| 3 | Sniper | 1 특수 무기 | 60 | 45 | 200 | 2000ms | 1 | 0 | 0 | 30 |

탄 반지름은 모두 0.2. 탄은 벽에 닿으면 소멸하고 낮은 엄폐물은 통과한다.

### 5.3 발사 방향 · 흔들림 · 산탄

- 발사 방향 = 조준 방향 + 무작위 흔들림(±`JitterDeg`). 클라는 흔들림을 적용한 **후의** 방향을 `CS_FIRE.Dir`로 보낸다.
- 산탄 i(0..Pellets-1)의 각도 = `(PelletRand(SpreadSeed, i) - 0.5) × SpreadDeg` (Dir 기준). `SpreadSeed`는 `CS_FIRE`에 실려 `SC_FIRE`로 그대로 전달되므로 사수·관찰자가 같은 산탄을 그린다. 서버는 산탄 각도를 계산하지 않고 각도 허용치로 검증한다(11.3).
- `PelletRand` (클라 C#·더미 C++ 공통, 32비트 부호 없는 연산):
  ```
  h = ((seed+1)*73856093) ^ ((i+1)*19349663)
  h ^= h >> 13;  h *= 0x5bd1e995;  h ^= h >> 15
  return (h & 0xFFFF) / 65536
  ```

### 5.4 장착 · 전환 · 내구도

- 1 = 특수 무기(가지고 있을 때만), 2 = 기본 무기. 서버가 장착 무기를 알고 있으며 `CS_FIRE.WeaponID`가 장착 무기와 다르면 거부한다.
- 특수 무기는 발사 1회(산탄 수와 무관)마다 내구도 1 감소, 0이 되면 사라지고 자동으로 기본 무기로 전환된다.
- 사격 토큰 상한 = `clamp(1 + 500 / intervalMs, 1, 3)` (권총 3, 샷건 1.5, 저격총 1.25): 전환 직후 느린 무기의 연속 발사를 막는다.

---

## 6. 아이템

### 6.1 슬롯

| 키 | 슬롯 | 내용 |
|---|---|---|
| 1 | 특수 무기 | 샷건 또는 저격총 1자루(없을 수 있음). 내구도 = 남은 발사 횟수 |
| 2 | 기본 무기 | 권총(항상 보유, 무한) |
| 3 | 붕대 | 최대 `max_bandages`(5)개. 입장(스폰)마다 `start_bandages`(2)개 |

- 특수 무기를 새로 얻으면 기존 특수 무기는 **덮어쓴다**(버려짐). 장착 상태는 유지.
- 하단 가운데 슬롯 바에 무기 이름·내구도·붕대 개수·선택 표시.

### 6.2 붕대 (3)

- `bandage_ms`(2초) 사용(진행 게이지) 후 체력 +`bandage_heal`(30), 최대 100.
- 사용 중에는 **달리기 불가, 걷기 속도의 절반**(6 m/s, 클라 처리 — 서버 속도 검증 범위 안). 사격·구르기·무기 전환 시 취소. 체력이 가득이거나 붕대가 0이면 사용 불가.
- `CS_USE_BANDAGE` → 서버 타이머. 완료 시 붕대 -1, 3×3에 `SC_HP`, 본인에게 `SC_INVENTORY`. 취소는 서버가 사격·구르기·전환을 받을 때 처리한다.
- 소리(본인만): 사용 시작 시 붕대 감는 소리(`sfx_bandage`, 약 1초), 회복 완료(`SC_HP`로 내 체력이 오름) 시 회복음(`sfx_heal`).

### 6.3 상호작용 (F)

- 대상(가방·에어드랍)이 `interact_range`(2.5m) 이내면 가장 가까운 것을 대상으로 "F키를 눌러 열기" 표시.
- F를 누르는 동안 대상 위에 원형 게이지(가방 `bag_open_ms` 1초 / 에어드랍 `airdrop_open_ms` 2초). 이동 입력·구르기·F 떼기로 취소.
- 게이지가 차면 `CS_OPEN_CONTAINER` → 서버 검증: 거리 ≤ 3m, 마지막 이동 이후 경과 ≥ (필요 시간 - 250ms). 통과 시 `SC_CONTAINER_CONTENTS`.
- **루팅 창**: 특수 무기(이름·남은 내구도)와 붕대(개수) 칸, 각 칸에 [획득] 버튼. 3m 넘게 멀어지거나 F·Esc를 누르면 닫힘.
- `CS_TAKE_ITEM{컨테이너, 1=특수 무기 | 3=붕대}`:
  - 특수 무기: 컨테이너에 표시된 **내구도 그대로** 획득(덮어쓰기).
  - 붕대: 최대 5개까지만 가져가고 남은 개수는 컨테이너에 유지.
- 여러 명이 동시에 열 수 있고 같은 아이템은 **서버에 먼저 도착한 요청**만 성공. 내용이 바뀌면 그 컨테이너를 열어 둔 모두에게 `SC_CONTAINER_CONTENTS` 갱신.

### 6.4 에어드랍

| 항목 | 규칙 |
|---|---|
| 주기 | 방마다 `airdrop_interval_ms`(1분). 방에 플레이어가 있는 동안만 타이머가 돈다 |
| 예고 | 투하 `airdrop_notice_ms`(30초) 전에 그 회차의 개수·위치를 정하고 방 전체에 `SC_AIRDROP_FORECAST`(투하 시각 + 위치들) 송신. 클라는 전체 맵에 예정 위치와 남은 초를 표시하고, 받은 투하 시각을 기준으로 1초마다 갱신한다. 정해진 위치·개수는 투하 시각에 그대로 생성(그 사이 인원 변화와 무관). 방이 비면 예고 취소 |
| 즉시 생성 | 빈 방(0명)에 첫 플레이어가 들어오면 그 순간 1회차를 예고 없이 생성하고 주기 타이머를 그때부터 시작. 방이 비면 타이머 정지(남은 에어드랍은 유지) |
| 최대 개수(방마다) | `min(airdrop_max(7), ceil(방 인원 / airdrop_players_per(30)))`, 최소 1 → 1~30명 1개, 31~60명 2개, …, 181명 이상 7개 |
| 회차당 개수 | 예고 시점의 남은 자리(최대 - 현재)가 1 이상이면 1~남은 자리 중 균등 무작위, 0이면 그 회차는 예고·투하 없음 |
| 위치 | 예고 시점에 하나씩 배치: 모든 3×3 섹터 묶음(가운데 섹터 기준) 중 살아있는 인원이 가장 많은 묶음(동점 무작위), 기존·예정 에어드랍 섹터와 체비셰프 거리 3 미만인 묶음 제외. 가운데 섹터 안 무작위 빈 자리 |
| 내용물 | 특수 무기 무작위 1종(최대 내구도) + 붕대 5개. 여는 시간 2초 |
| 제거 | 누군가 **특수 무기를 가져가면 즉시 제거**(남은 붕대도 사라짐). 붕대만 가져가면 비었을 때 제거 |
| 알림 | 생성 시 방 전체에 `SC_AIRDROP(IsNew=1)` → 화면 상단 공지 "에어드랍 투하!" 6초(위치 표기 없음, 위치는 전체 맵에서 확인). 입장한 플레이어는 기존 에어드랍을 `SC_AIRDROP(IsNew=0)`로 받는다. 시야와 무관하게 방 전체가 알고 전체 맵에 정확한 위치 표시 |
| 표시 | 주황색(월드 상자·신호 기둥, 전체 맵 마커, 공지 배경, 루팅 창 테두리) |

### 6.5 가방

- 플레이어(더미 포함)가 쓰러지면 그 자리에 **항상** 가방 생성: 그 플레이어의 특수 무기(남은 내구도)와 붕대 전부. 여는 시간 1초.
- 생성 후 `bag_lifetime_ms`(**30초**) 뒤 제거(비어도 30초 유지).
- 가방은 캐릭터처럼 **섹터 시야(3×3)** 로 보인다: 생성·제거 시 가방 위치의 3×3에 `SC_CONTAINER_CREATE/DELETE`, 플레이어가 섹터를 옮기면 새로 보이게 된/안 보이게 된 가방을 CREATE/DELETE, 입장 시 시야 안 가방 목록.

---

## 7. 게임 규칙

### 7.1 입장
1. 타이틀에서 이름 입력 → WebSocket 접속 → `CS_ENTER_GAME`.
2. 서버가 방 배정·스폰 위치 결정(3장) 후 본인에게 입장 시퀀스(8.5) 송신, 주변(3×3) 플레이어에게 `SC_CREATE_CHARACTERS`(신규 1명, `Flags`의 스폰 비트 = 1 → 스폰 이펙트).
3. 클라는 입장 직후 `CS_PING`을 200ms 간격 3회 보내 시각 동기화를 수렴시키고 `CS_HEARTBEAT` 60초 타이머를 시작한다.

### 7.2 전투 / 피격 (오토타게팅 + 과거 위치)
- 사수 클라는 발사 시 **발사 방향 벡터**와 **ViewTime**(= 자신이 화면에 그리고 있던 원격 캐릭터들의 서버 시각, 9.2)을 `CS_FIRE`로 보낸다.
- 사수 클라가 탄(산탄 각각)을 로컬 시뮬레이션하고 원격 캐릭터·멀쩡한 파괴 가능 엄폐물과의 충돌을 판정한다. 엄폐물에 맞으면 탄은 멈추고 엄폐물 피격으로 보고한다.
- 충돌 시 즉시 히트 마커(예측)를 보여주고 보고 목록에 적재 → 첫 항목 후 100ms 또는 29건이 차면 `CS_HIT_REPORT`로 일괄 송신.
- 서버는 **ViewTime + 탄 비행 시간** 시점의 대상 위치를 위치 이력에서 복원해 충돌 지점과 비교한다(11.3).
- **HP 감소는 서버의 `SC_DAMAGE`로만 반영**(예측하지 않음).
- 다른 사람의 탄(`SC_FIRE`)은 **연출 전용**: 관찰자는 충돌 판정을 하지 않고, 사거리 도달·벽 충돌 또는 해당 ShotSeq의 `SC_DAMAGE` 수신 시 제거.

### 7.3 사망
- HP ≤ 0이면 서버가:
  1. 피해자를 섹터에서 제거, 상태 `DEAD`, 이후 모든 입력 무시. 그 자리에 가방 생성(6.5).
  2. 피해자 3×3에 `SC_PLAYER_DIE` (클라는 사망 연출 후 캐릭터 제거).
  3. 킬러 점수 갱신 → 킬러에게 `SC_SCORE`.
  4. 피해자에게 `SC_DEATH_RESULT` 송신 후 `death_disconnect_ms`(3초) 뒤 끊음(즉시 끊으면 결과 패킷이 유실될 수 있음).
- 피해자 클라는 결과창(처치자 이름, 최종 점수, 킬 수, 생존 시간) → [타이틀로] → 연결 종료.

### 7.4 점수 / 랭킹
- 킬: `killer.score += 1 + floor(victim.score * 0.5)`, `killer.kills += 1`, `killer.scoreReachedTick = now`. 피해자 점수는 사라진다.
- 정렬: 점수 내림차순 → `scoreReachedTick` 오름차순(먼저 달성) → PlayerID 오름차순.
- 상위 3명의 (ID, 점수, 순서)가 바뀌면 해당 틱 끝에 1회 방 전체로 `SC_RANKING_TOP3`(같은 틱 내 변경 병합). 트리거: 킬, 입장(3명 미만일 때), 퇴장/사망.

### 7.5 퇴장
- 연결 종료 시 섹터에서 제거, 3×3에 `SC_DELETE_CHARACTERS`, 랭킹 재계산, 방 인원 감소, 접속 인원 방송.

---

## 8. 네트워크 프로토콜

### 8.1 공통 규칙

```
| Code(1) | Len(2) | RandKey(1) | CheckSum(1) | Payload(Len) |
  NetHeader 5B                                 Payload = WORD Type + 본문
```

- 이 바이트열이 WebSocket 바이너리 메시지에 실린다(2장의 메시지↔패킷 계약).
- Code = 119(0x77). **암호화 미사용**: `RandKey = 0`, `CheckSum = 0`, 페이로드 평문. 서버는 Code와 Len만 검사한다.
- **리틀 엔디안**, `#pragma pack(1)`, 패딩 없음.
- **Len ≤ 512**. 수신측은 타입별 최소/정확 길이를 검증하고 불일치 시 끊는다.
- 문자열: `WCHAR Name[12]` 고정 24B, UTF-16LE, 남는 칸 0 채움(12자 꽉 차면 null 없음).
- 방향: **정규화된 2D 벡터 `(DirX, DirZ)`** (float×2). 수신측은 길이 0.9~1.1 밖이면 거부, 통과 시 재정규화.
- 조준(이동 패킷): `AimAngle` float, 도, +X축 기준 반시계(= `Atan2(z, x)`), `[0, 360)`.
- 시각: `UINT32` **서버 시각(ms)** = 서버 프로세스 시작 기준 경과 ms (`GameProtocol.h`의 `GetServerTimeMs()`, 49일 wrap 허용, 비교는 부호 있는 차이로).
- PlayerID: UINT32, 방 내 고유, 1부터 증가(0 = 없음). **sessionHandle은 클라에 노출하지 않는다.**
- 패킷 타입 범위: C→S `3000~3099`, S→C `3100~3199` (`server/GameServer/GameProtocol.h`, 클라 `NetProtocol.cs`). 서버 C++ 상수는 `PT_` 접두사(`PT_SC_MOVE` 등, windows.h 매크로 충돌 회피).
- 프로토콜 버전: `GAME_PROTOCOL_VERSION` (현재 12, 버전별 변경은 18장 이후 각 장). 버전이 다르면 입장 거부(`VERSION_MISMATCH`).

### 8.2 패킷 목록

| 값 | 이름 | 방향 | 대상 | 페이로드(B) | 상태 |
|---|---|---|---|---|---|
| 3000 | CS_ENTER_GAME | C→S | – | 30 | |
| 3001 | CS_MOVE | C→S | – | 28 | v12 (23장) |
| 3002 | CS_FIRE | C→S | – | 29 | v15: 마지막 바이트 = Slope (27장) |
| 3003 | CS_HIT_REPORT | C→S | – | 3 + 17n (n≤29 → 496) | |
| 3004 | CS_PING | C→S | – | 6 | |
| 3005 | CS_HEARTBEAT | C→S | – | 2 | |
| 3100 | SC_ENTER_GAME | S→C | 본인 | **65** | |
| 3101 | SC_WEAPON_DEFS | S→C | 본인 | 3 + 36n (n≤14) | |
| 3102 | SC_CREATE_CHARACTERS | S→C | 본인 / 3×3 | 3 + 54n (n≤9) | |
| 3103 | SC_DELETE_CHARACTERS | S→C | 본인 / 3×3 | 3 + 4n (n≤127) | |
| 3104 | SC_MOVE | S→C | 3×3(본인 제외) | 30 | v12 (23장) |
| 3105 | SC_POSITION_CORRECT | S→C | 본인 | 12 | |
| 3106 | SC_FIRE | S→C | 3×3(본인 제외) | 29 | v15: + Slope (27장) |
| 3107 | SC_DAMAGE | S→C | 피해자 3×3 | 18 | |
| 3108 | SC_PLAYER_DIE | S→C | 피해자 3×3 | 10 | |
| 3109 | SC_DEATH_RESULT | S→C | 피해자 | 38 | |
| 3110 | SC_SCORE | S→C | 본인 | 8 | |
| 3111 | SC_RANKING_TOP3 | S→C | 방 전체 | 3 + 33n (n≤3) | |
| 3112 | SC_KICK | S→C | 본인 | 3 | |
| 3113 | SC_PONG | S→C | 본인 | 10 | |
| 3114 | SC_PLAYER_COUNT | S→C | 방 전체 | 6 | |
| 3006~3010, 3115~3121 | 아이템·구르기·컨테이너 | | | 8.5 | |
| 3122~3124 | 파괴 가능 엄폐물·에어드랍 예고 | | | 8.5 | |

### 8.3 Client → Server

```
CS_ENTER_GAME (3000)                         // 접속 직후 1회. 10초 내 미수신 시 끊음
{
    WORD    Type
    UINT32  ProtocolVersion                  // GAME_PROTOCOL_VERSION
    WCHAR   Name[12]
}

CS_MOVE (3001)                               // 이동/조준 상태. 전송 규칙은 12.2
{
    WORD    Type
    float   PosX, PosZ                       // 현재 위치
    float   VelX, VelZ                       // 현재 속도 (정지 = 0,0)
    float   AimAngle
    UINT16  MoveSeq                          // 클라 증가 번호 (보정 응답 매칭용, wrap 허용)
    UINT32  SendTimeMs                       // v12: 보낸 순간의 EstServerNow (23장)
}

CS_FIRE (3002)                               // 발사 1회 (Pellets개 투사체 포함)
{
    WORD    Type
    UINT32  ShotSeq                          // 클라 증가 번호, 1부터
    BYTE    WeaponID
    float   OriginX, OriginZ                 // 발사 위치
    float   DirX, DirZ                       // 사용자가 바라본 방향 (정규화, 확산 적용 전)
    UINT32  ViewTimeMs                       // 발사 순간 화면에 그려진 원격 캐릭터들의 서버 시각 (9.2)
    BYTE    SpreadSeed                       // 산탄 각도 시드 (서버가 SC_FIRE.SpreadSeed로 그대로 전달, 5.3)
    BYTE    _reserved                        // 0
}

CS_HIT_REPORT (3003)                         // 누적 피격 보고
{
    WORD    Type
    BYTE    Count                            // 1..29 (512B 한도)
    {
        UINT32  ShotSeq
        BYTE    PelletIndex                  // 0..Pellets-1
        UINT32  TargetID                     // 플레이어 ID, 또는 0x80000000 | CoverId (파괴 가능 엄폐물 피격)
        float   HitX, HitZ                   // 클라가 판정한 충돌 지점
    } [Count]
}

CS_PING (3004)                               // 2초마다(앱이 활성일 때). RTT 측정 겸 시각 동기화
{
    WORD    Type
    UINT32  ClientTimeMs                     // 클라 로컬 ms (그대로 되돌려 받음)
}

CS_HEARTBEAT (3005)                          // 60초마다. 브라우저 setInterval / 스레드 타이머에서 송신
{                                            // → 탭이 백그라운드라 Unity 루프가 멈춰도 연결 유지
    WORD    Type
}
```

### 8.4 Server → Client

```
SC_ENTER_GAME (3100)
{
    WORD    Type
    BYTE    Result             // 0 OK, 1 SERVER_FULL, 2 VERSION_MISMATCH, 3 INVALID_NAME
    UINT32  MyPlayerID
    BYTE    RoomNo
    float   SpawnX, SpawnZ
    WORD    HP, MaxHP
    float   MoveSpeed
    float   CharacterRadius
    BYTE    WeaponID           // 장착 무기
    UINT32  ServerTimeMs       // 시각 동기화 초기값
    WCHAR   MyName[12]         // 서버가 정규화한 본인 이름 (공백 제거, Guest#### 치환 등)
    UINT32  MapHash            // 서버가 읽은 엄폐물 맵 해시 (3.3, 로드 실패 시 0)
    float   SprintMultiplier   // Shift 달리기 속도 배율 (설정 sprint_multiplier)
}
```
> Result ≠ 0이면 나머지 필드는 0이며, 서버는 1초 뒤 끊는다.

```
SC_WEAPON_DEFS (3101)
{
    WORD    Type
    BYTE    Count
    {
        BYTE    WeaponID
        WORD    Damage
        float   Range
        float   ProjectileSpeed
        WORD    FireIntervalMs
        float   ProjectileRadius
        WORD    MagazineSize
        WORD    ReloadMs
        float   SpreadDeg
        BYTE    Pellets
        BYTE    Pierce
        float   JitterDeg
        WORD    Durability     // 0 = 무한
        BYTE    Slot           // 1 특수 무기, 2 기본 무기
        BYTE    _reserved[2]
    } [Count]                  // 36B each, 패킷당 ≤14개
}

SC_CREATE_CHARACTERS (3102)    // 시야 진입 / 입장 시 주변 목록. 9명 초과 시 여러 패킷으로 분할
{
    WORD    Type
    BYTE    Count
    {
        UINT32  PlayerID
        WCHAR   Name[12]
        float   PosX, PosZ
        float   VelX, VelZ
        float   AimAngle
        WORD    HP, MaxHP
        BYTE    WeaponID
        BYTE    Flags          // bit0 = 방금 스폰함(스폰 이펙트 재생)
    } [Count]                  // 54B each
}

SC_DELETE_CHARACTERS (3103)    // 시야 이탈 / 퇴장
{
    WORD    Type
    BYTE    Count
    UINT32  PlayerID[Count]
}

SC_MOVE (3104)
{
    WORD    Type
    UINT32  PlayerID
    float   PosX, PosZ
    float   VelX, VelZ
    float   AimAngle
    UINT32  TimeMs                           // v12: 서버가 검증한 이동 시각 = 원격 보간 기준 (23장)
}

SC_POSITION_CORRECT (3105)     // 이동 검증 실패 시 본인에게. 클라는 즉시 스냅
{
    WORD    Type
    float   PosX, PosZ
    UINT16  MoveSeq            // 거부된 CS_MOVE의 MoveSeq
}

SC_FIRE (3106)
{
    WORD    Type
    UINT32  ShooterID
    UINT32  ShotSeq
    BYTE    WeaponID
    float   OriginX, OriginZ
    float   DirX, DirZ
    BYTE    SpreadSeed         // CS_FIRE.SpreadSeed 그대로 (사수와 같은 산탄 각도)
}

SC_DAMAGE (3107)
{
    WORD    Type
    UINT32  AttackerID
    UINT32  VictimID
    UINT32  ShotSeq
    WORD    Damage
    WORD    VictimHP           // 적용 후 HP (0이면 곧 SC_PLAYER_DIE)
}

SC_PLAYER_DIE (3108)
{
    WORD    Type
    UINT32  VictimID
    UINT32  KillerID
}

SC_DEATH_RESULT (3109)         // 피해자 본인에게만
{
    WORD    Type
    WCHAR   KillerName[12]
    UINT32  FinalScore
    UINT32  Kills
    UINT32  SurvivalSec
}

SC_SCORE (3110)                // 본인 점수 변경 시
{
    WORD    Type
    UINT32  Score
    UINT16  Kills
}

SC_RANKING_TOP3 (3111)
{
    WORD    Type
    BYTE    Count              // 0..3
    {
        BYTE    Rank           // 1..3
        UINT32  PlayerID
        WCHAR   Name[12]
        UINT32  Score
    } [Count]                  // 33B each
}

SC_KICK (3112)                 // 서버가 끊기 직전 사유 통지 (best effort)
{
    WORD    Type
    BYTE    Reason             // 1 TIMEOUT, 2 INVALID_PACKET, 3 CHEAT_SUSPECT, 4 SERVER_SHUTDOWN
}

SC_PONG (3113)
{
    WORD    Type
    UINT32  ClientTimeMs       // CS_PING 값 그대로
    UINT32  ServerTimeMs       // 서버가 응답을 만든 시각
}

SC_PLAYER_COUNT (3114)         // 서버 전체 접속 인원 (모든 방 합계)
{                              // 입장 시퀀스에서 본인에게 1회 + 이후 인원이 바뀌면 각 방이 방 전체에 방송
    WORD    Type               // (방 틱마다 검사, 최소 200ms 간격으로 병합 → 대량 접속 시 폭주 방지)
    UINT32  TotalPlayers       // 방에 입장한 플레이어 수 (입장 대기·연결 중 제외, 사망 후 끊기기 전까지는 포함)
}
```

### 8.5 아이템 · 구르기 · 컨테이너 패킷

| 값 | 이름 | 방향 | 본문 (Type 제외) | 크기 |
|---|---|---|---|---|
| 3006 | CS_ROLL | C→S | float StartX, StartZ, DirX, DirZ, UINT32 SendTimeMs (v12) | 22 |
| 3007 | CS_SWITCH_WEAPON | C→S | BYTE Slot (1, 2) | 3 |
| 3008 | CS_USE_BANDAGE | C→S | – | 2 |
| 3009 | CS_OPEN_CONTAINER | C→S | UINT32 ContainerId | 6 |
| 3010 | CS_TAKE_ITEM | C→S | UINT32 ContainerId, BYTE Item (1 특수 무기, 3 붕대) | 7 |
| 3115 | SC_INVENTORY | S→C 본인 | BYTE Equipped(1·2), BYTE SpecialWeaponId(0=없음), WORD Durability, BYTE Bandages | 7 |
| 3116 | SC_ROLL | S→C 3×3(본인 제외) | UINT32 PlayerId, float StartX, StartZ, EndX, EndZ, UINT32 StartTimeMs (v12) | 26 |
| 3117 | SC_HP | S→C 3×3 | UINT32 PlayerId, WORD Hp | 8 |
| 3118 | SC_CONTAINER_CREATE | S→C 3×3 | BYTE Count, {UINT32 Id, BYTE Type(1 가방, 2 에어드랍), float X, Z}[n] | 3 + 13n |
| 3119 | SC_CONTAINER_DELETE | S→C 3×3·방 전체(에어드랍) | BYTE Count, UINT32 Id[n] | 3 + 4n |
| 3120 | SC_CONTAINER_CONTENTS | S→C 연 사람 | UINT32 Id, BYTE SpecialWeaponId, WORD Durability, BYTE Bandages | 10 |
| 3121 | SC_AIRDROP | S→C 방 전체 | UINT32 Id, float X, Z, BYTE SectorX, SectorY, BYTE IsNew | 17 |
| 3122 | SC_COVER_HP | S→C 엄폐물 3×3 | WORD CoverId, BYTE Hp (0이면 곧 SC_COVER_STATE) | 5 |
| 3123 | SC_COVER_STATE | S→C 방 전체 | BYTE Count, {WORD CoverId, BYTE Destroyed(1 파괴 / 0 재생), UINT32 DestroyedAtMs(서버 시각), WORD RegenSec}[n] (n ≤ 56) | 3 + 9n |
| 3124 | SC_AIRDROP_FORECAST | S→C 방 전체 | UINT32 DropAtMs(서버 시각), BYTE Count(0 = 예고 없음), {float X, Z}[n] | 7 + 8n |

**입장 시퀀스**(본인에게, 이 순서): `SC_ENTER_GAME` → `SC_PLAYER_COUNT` → `SC_WEAPON_DEFS` → `SC_INVENTORY` → `SC_CREATE_CHARACTERS`(시야 안 플레이어) → `SC_CONTAINER_CREATE`(시야 안 가방) → `SC_AIRDROP`(기존 에어드랍, IsNew=0) → `SC_AIRDROP_FORECAST`(예고 중이면) → `SC_COVER_STATE`(파괴된 엄폐물 전부) → `SC_RANKING_TOP3`.

### 8.6 사격·피격 시퀀스

```mermaid
sequenceDiagram
    participant A as 클라 A(사수)
    participant S as BattleContent
    participant B as 클라 B(피해자)
    participant N as B 주변 3×3
    A->>S: CS_FIRE(ShotSeq=7, Dir, ViewTime=T)
    S->>S: 연사·원점·ViewTime 검증, 사격 기록 저장
    S-->>N: SC_FIRE(A,7) (A 제외, 연출용)
    A->>A: 로컬 탄 이동, B 캡슐과 충돌
    A->>S: CS_HIT_REPORT[(7,0,B,hit)] (≤100ms 모아서)
    S->>S: B 위치 이력에서 T+비행시간 위치 복원 → 검증(11.3)
    S-->>N: SC_DAMAGE(A→B, 7, 20, HP=0)
    S-->>N: SC_PLAYER_DIE(B, A)
    S-->>A: SC_SCORE
    S-->>B: SC_DEATH_RESULT
    S-->>S: 방 전체 SC_RANKING_TOP3 (틱 끝)
    Note over S,B: 3초 후 Disconnect(B)
```

---

## 9. 시각 동기화 / 레이턴시

### 9.1 서버 시각
- `ServerTimeMs` = 서버 시작 기준 경과 ms(UINT32, `GetServerTimeMs()`). 모든 방이 같은 시계를 쓴다.
- 서버는 CS_MOVE의 송신 시각(검증값, 23.2)을 위치 이력의 시각으로 기록한다(10.5). v11까지는 수신 시각.

### 9.2 클라 추정
- `CS_PING`을 2초마다 전송(입장 직후 200ms 간격 3회). `SC_PONG` 수신 시:
  - `rtt = now - ClientTimeMs`
  - `offsetSample = ServerTimeMs + rtt/2 - now`
  - 최근 8개 샘플 중 **RTT가 가장 작은 샘플의 offset** 채택, 급변은 초당 50ms 이내로 완만히 보정(1초 이상 차이는 즉시 스냅). `ServerClock.cs`
- `EstServerNow = localNow + offset`
- 원격 캐릭터는 스냅샷(시각 = 보낸 클라 시각, 23장)을 **렌더 지연 `InterpDelay`**(받은 지연에 맞춰 100~350ms 자동, 23.3)로 보간. 새 스냅샷으로 렌더 위치가 튀면 그 차이를 오차로 두고 약 80ms에 걸쳐 줄인다(3m 넘으면 즉시 맞춤) → 화면에 보이는 원격 캐릭터의 서버 시각은 `EstServerNow - InterpDelay`.
- **`ViewTimeMs = EstServerNow - InterpDelay`** (발사 순간 값). 이 값이 서버의 과거 위치 복원 기준이 된다.

### 9.3 레이턴시 표시
- `LatencyHUD`가 화면 좌상단에 `Ping {마지막 RTT} ms (avg {최근 8개 평균} / min {최소})`를 표시. 평균 ≤80ms 초록, ≤150ms 노랑, 그 이상 빨강. F3으로 토글.
- 연결 전/실패 시 상태(`Connecting...`, `Disconnected + 사유`) 표시.

### 9.4 하트비트
- 서버: 마지막 패킷 수신 후 **3분**(`HEARTBEAT_TIME_OUT = 180000`) 경과 시 끊음. 모든 패킷이 수신 시각을 갱신한다.
- 클라: 입장 후 `CS_HEARTBEAT`를 60초마다 전송. WebGL은 jslib `setInterval`, Editor/Standalone은 `System.Threading.Timer`에서 보내므로 탭 백그라운드·에디터 비활성에도 유지된다(브라우저의 백그라운드 타이머 스로틀링은 최대 분당 1회 수준이라 3분 안에 도착).

---

## 10. 서버 설계

### 10.1 클래스 구성 (`server/GameServer/`)

| 클래스 | 상속 | 역할 |
|---|---|---|
| `GameServer` | `NetLib_Server` | 설정 로드, `EntryContent` 1개 + `BattleContent` N개 생성·등록. `OnConnectionRequest`→true, `OnClientJoin`→`Move_Content(entry)`. 생성자 `opt_encryption = nullptr` |
| `EntryContent` | `NetLib_Content` (tick 50ms) | `CS_ENTER_GAME` 대기(10초), 버전·이름 검증, 방 선택, `GamePlayer` 생성 후 `Move_Content(room, h, player)` |
| `BattleContent` | `NetLib_Content` (tick 33ms) | 방 1개. 플레이어·섹터·랭킹·전투 판정·아이템·컨테이너·에어드랍·파괴 가능 엄폐물 상태 전부 소유. 방마다 단일 스레드 |
| `GamePlayer` | – | 플레이어 상태, 인벤토리, 위치 이력·사격 기록 링, 위반 카운터. 방 입장·퇴장 시 new/delete |
| `PositionHistory` | – | 고정 링버퍼 64개 `{timeMs, x, z, vx, vz}`, `PosAt(t)` (10.5) |
| `SectorMap` | – | 섹터 30×30(50m)별 플레이어 목록, 3×3 조회·diff |
| `ObstacleMap` | – | `ObstacleMap.h/.cpp`(NetLib 의존 없음, DummyClient도 함께 컴파일). BMP 로드, 칸 조회, 파괴 가능 엄폐물 목록(칸 묶음·최대 체력·칸→id), `CircleBlocked`, `SegmentBlocked`(DDA, 이동/총알 모드, 총알은 방의 파괴 상태를 받아 판정), `FindFree`, `Hash`. 불변 전역, 락 없이 읽음 |
| `WeaponTable` | – | `weapons.txt` 로드, 불변 전역 |
| `GameLogBuffer` | – | 게임 로그 메모리 버퍼(200줄) + 파일 기록 (11.5) |

`ContentEchoServer`는 NetLib 예제로 남아 있고 `GameServer`는 별도 VS 솔루션에서 NetLib 소스를 공유한다. 소스 인코딩은 CP949 + CRLF.

### 10.2 방 배정 (EntryContent)

- 각 `BattleContent`에 `std::atomic<int> reserved`. `GetSessionCount()`는 ENTER 처리 전까지 늘지 않으므로 배정 판단에 쓰지 않는다.
- 방 번호 순으로 `reserved < room_capacity`인 첫 방에 `fetch_add`, 초과면 되돌리고 다음 방 → **채우기 우선**.
- 전부 가득 → `SC_ENTER_GAME(SERVER_FULL)` 후 1초 뒤 끊음. `BattleContent::OnRelease`에서 `reserved--`.
- Content는 바쁜 루프이므로 `room_count + 1 ≤ workerTH_Pool_size - 2`를 권장(세션 I/O용 워커 확보).

### 10.3 BattleContent 처리

**OnRecv (타입별)**

| 타입 | 처리 |
|---|---|
| CS_MOVE | 길이 검사 → ALIVE 확인 → 이동 검증(11.1) → 통과: 위치 갱신, 위치 이력 기록, 섹터 변경 처리(10.4), 3×3(본인 제외)에 `SC_MOVE` / 실패: `SC_POSITION_CORRECT` |
| CS_FIRE | 사격 검증(11.2) → 사격 기록 링(64개) 저장, 내구도 감소, 3×3(본인 제외)에 `SC_FIRE` |
| CS_HIT_REPORT | 항목별 검증(11.3) → 통과 항목마다 데미지·`SC_DAMAGE`, 사망 처리(7.3) |
| CS_ROLL | 4.2 |
| CS_SWITCH_WEAPON / CS_USE_BANDAGE | 5.4 / 6.2 |
| CS_OPEN_CONTAINER / CS_TAKE_ITEM | 6.3 |
| CS_PING | 즉시 `SC_PONG` |
| CS_HEARTBEAT | 수신 시각 갱신만 |
| 그 외 / 길이 불일치 | `SC_KICK(INVALID_PACKET)` 후 끊음 |

모든 패킷이 `lastRecvTick`을 갱신한다.

**OnUpdate**
- 1초마다 하트비트 타임아웃 검사, DEAD 후 3초 지난 세션 끊음.
- 이동 예산·사격 토큰 충전(11.1, 11.2), 붕대 타이머, 가방 만료, 에어드랍 예고·투하(6.4), 파괴된 엄폐물 재생(3.6, 0.5초마다).
- 정지 중인 플레이어는 마지막 이력 기록이 200ms 넘었으면 현재 위치를 이력에 한 번 더 기록.
- `rankingDirty`면 `SC_RANKING_TOP3` 방 전체, 접속 인원 변경 시 `SC_PLAYER_COUNT`(최소 200ms 간격 병합).

**송신 API 규칙** (라이브러리 문서 5.2)
- 본인 대상: `Packet::NetAlloc()` + `SendPacketFastWithoutIOCount`.
- 다수 대상: `Packet::Alloc()` + `SendPacketMulticast(handles, n, pkt)` 후 호출자가 `Packet::Free`. 핸들 배열은 `room_capacity` 크기로 미리 확보.
- 512B 넘는 목록(CREATE 9명 초과 등)은 반드시 분할 — 직렬화 오버플로는 무음 실패.

### 10.4 섹터 / 시야 처리

- 플레이어는 ALIVE일 때 정확히 하나의 섹터에 등록.
- 섹터 변경 시 `old3x3`, `new3x3` 계산:
  - `removed = old - new` 섹터의 플레이어들 ↔ 나: 서로에게 `SC_DELETE_CHARACTERS`, 그 섹터의 가방은 나에게 `SC_CONTAINER_DELETE`.
  - `added = new - old` 섹터의 플레이어들 ↔ 나: 서로에게 `SC_CREATE_CHARACTERS`, 그 섹터의 가방은 나에게 `SC_CONTAINER_CREATE`.
- 3×3 관계는 대칭("A가 B를 본다 ⇔ B가 A를 본다"). `SC_DAMAGE`를 피해자 3×3에 보내면 사수도 포함된다.
- 시야 반경은 `view_sector_radius`(기본 1 = 3×3) 설정값이다.

### 10.5 위치 이력 (과거 위치 추정용)

- `GamePlayer`마다 링 64개. 기록 시점: 스폰, 통과한 CS_MOVE(v12: 검증한 송신 시각, 23.2), 위치 보정, 구르기 시작·도착, 정지 중 200ms 주기 보충.
- 3초 이상 보관 → `max_rewind_ms`(500) + 탄 비행 시간을 충분히 덮는다.
- `PosAt(t)`: 두 기록 사이 → 선형 보간 / 최신 기록 이후 → 최신 위치 + 속도 × min(경과, 200ms) / 가장 오래된 기록 이전 → 판정 불가(피격 거부).

### 10.6 설정 (`game_config.txt`)

`"key": value` 형식(JSON 유사), 키 수 제한 없음. 상대 경로는 작업 폴더(10.7) 기준.

| 키 | 값 | 설명 |
|---|---|---|
| port | 10301 | TCP 포트 |
| workerTH_Pool_size / concurrentTH_size | 8 / 8 | NetLib 워커 |
| maxofsession | 1500 | 최대 세션 |
| sendbuf | 1000 | 세션 송신 큐 상한(초과 시 끊음) |
| zerocopy | true | |
| room_count / room_capacity | 4 / 300 | |
| battle_tick_ms / entry_tick_ms | 33 / 50 | |
| view_sector_radius | 1 | 3×3 시야 |
| enter_timeout_ms | 10000 | |
| heartbeat_timeout_ms | 180000 | |
| death_disconnect_ms | 3000 | |
| move_speed / sprint_multiplier | 12.0 / 1.5 | |
| character_radius / max_hp | 0.5 / 100 | |
| max_rewind_ms / hit_tolerance | 500 / 1.0 | |
| default_weapon_id | 1 | 기본 무기 |
| weapons_file | weapons.txt | |
| obstacle_map | `../../map/obstacles.bmp` | `server/GameServer` 기준. 못 읽으면 경고 후 엄폐물 없이 실행 |
| airdrop_interval_ms / airdrop_notice_ms / airdrop_max / airdrop_players_per | 60000 / 30000 / 7 / 30 | 6.4 (예고 시간이 주기보다 길면 주기만큼) |
| cover_regen_ms | 30000 | 3.6 |
| bag_lifetime_ms | 30000 | 6.5 |
| start_bandages / max_bandages / bandage_heal / bandage_ms | 2 / 5 / 30 / 2000 | 6.2 |
| roll_ms / roll_speed_mult / roll_cooldown_ms | 250 / 3.0 / 3000 | 4.2 |
| interact_range / bag_open_ms / airdrop_open_ms | 2.5 / 1000 / 2000 | 6.3 |
| test_mode / test_spawn_sector_x / test_spawn_sector_y / test_spawn_radius | false / 0 / 0 / -1 | 3장. 반경 -1 = 섹터 전체, 0 = 섹터 중심, >0 = 중심에서 그 반경 안 |

클라는 구르기·붕대·상호작용 수치를 서버에서 받지 않고 `GameSession` 상수로 같은 값을 가진다(16장 열린 이슈 10).

### 10.7 작업 폴더 자동 맞춤

- 서버는 작업 폴더에 `game_config.txt`가 없으면 실행 파일 폴더, 그 위, 그 위의 위 순서로 찾아 **처음 발견한 폴더로 작업 폴더를 옮긴다**(콘솔에 `working directory -> ...`). 따라서 `x64\Release\GameServer.exe`를 직접 실행해도 `server/GameServer` 기준 상대 경로(맵·무기·로그·덤프)가 맞는다.
- 더미 클라이언트도 같은 방식으로 `dummy_config.txt`를 찾는다(17.5).

### 10.8 크래시 덤프

- 서버와 더미 클라이언트는 `server/ContentEchoServer/Utils/CrashDump.h`(NetLib 유틸)를 쓴다. 프로그램 시작 시 정적 객체가 처리기를 등록한다.
- 잡는 예외: 처리되지 않은 SEH 예외(접근 위반 등, `SetUnhandledExceptionFilter`), CRT 잘못된 인자·순수 가상 호출·CRT 보고, `abort()`(SIGABRT), `std::terminate`(처리되지 않은 C++ 예외 포함).
- 덤프 파일: 작업 폴더 `dumps/Dump_YYYYMMDD_HHMMSS_<pid>.dmp`, 전체 메모리 덤프(`MiniDumpWithFullMemory`). 같은 날 여러 번 죽어도 덮어쓰지 않는다. 한 프로세스에서 덤프는 한 번만 쓴다(동시에 여러 스레드가 죽어도).
- 덤프 직전에 등록된 콜백을 호출한다: 서버는 게임 로그(11.5)에 `[crash] exception 0x<코드> -> dumps/...` 한 줄을 남긴다(로그 잠금을 기다리지 않음). 더미는 이벤트 로그에 `CRASH`를 남긴다.
- 덤프 분석: Visual Studio로 `.dmp`를 열고 같은 빌드의 `.pdb`(x64\Release)를 기호 경로에 둔다.

---

## 11. 서버 검증 · 연결 종료

### 11.1 이동 검증 (CS_MOVE)

- **이동 예산(토큰 버킷)**: `MaxSpeed = MoveSpeed × sprint_multiplier`. 매 틱 `budget += MaxSpeed × dt × 1.2`, 상한 `MaxSpeed × 1.0s`. CS_MOVE마다 `d = |new - cur|`; `d ≤ budget + 0.5`면 통과 후 `budget -= d`. 여러 패킷이 뭉쳐 도착해도 평균 속도를 제한한다.
- 좌표 NaN/Inf, 맵 밖(`[2, 1498]` 초과) → 클램프 후 보정.
- **엄폐물**: 이전 위치→새 위치 선분이 벽·낮은 엄폐물·멀쩡한 파괴 가능 엄폐물 칸을 지나거나(`SegmentBlocked` 이동 모드), 새 위치의 원(반지름 `CharacterRadius - 0.1`)이 막힌 칸과 겹치면(`CircleBlocked`) 거부. 파괴된 엄폐물 칸은 빈 칸.
- 보고 속도 `|Vel| ≤ MaxSpeed × 1.1`, AimAngle 유한값.
- 실패 시 서버 위치 유지 + `SC_POSITION_CORRECT`, 이동 위반 카운트(11.4).

### 11.2 사격 검증 (CS_FIRE)

| 검사 | 기준 |
|---|---|
| 상태 | ALIVE, 구르는 중 아님 |
| 무기 | WeaponID = 장착 무기 |
| ShotSeq | 직전 ShotSeq보다 커야 함 |
| 연사 | 토큰 버킷: 상한 `clamp(1 + 500/intervalMs, 1, 3)`, 충전 `1 / FireIntervalMs × 1.1`. 부족 시 무시 |
| 원점 | `|Origin - 서버 위치| ≤ 3.0` |
| 방향 | `|Dir|` ∈ [0.9, 1.1], 유한값 → 재정규화 |
| ViewTime | `rewind = now - ViewTime`. `rewind < -50ms`(미래) → 거부. `rewind > max_rewind_ms` → `now - max_rewind_ms`로 클램프 |

실패 건은 무시(연출·기록 안 함). 통과 시 `{ShotSeq, WeaponID, Origin, Dir, ViewTime, recvTime, 명중 기록}` 저장.

### 11.3 오토타게팅 피격 검증 (CS_HIT_REPORT 항목별)

기호: `W` = 무기, `S` = 사격 기록, `T` = 대상

1. `S`가 사수의 사격 기록 링에 존재.
2. `PelletIndex < W.Pellets`.
3. 같은 (ShotSeq, PelletIndex)로 맞춘 대상 수 `< 1 + W.Pierce`, 같은 대상 중복 아님.
4. `T` 존재, ALIVE, `T ≠ 사수`, 사수와 시야(3×3) 관계.
5. **보고 시한**: `now - S.recvTime ≤ W.Range / W.ProjectileSpeed + max_rewind_ms + 200ms`.
6. **거리**: `|Hit - S.Origin| ≤ W.Range + W.ProjectileRadius`.
7. **각도**: `Hit - S.Origin`과 `S.Dir` 사이 각 `≤ W.SpreadDeg / 2 + 3°` (거리 < 2면 생략).
8. **과거 위치**: `tHit = S.ViewTime + dist / W.ProjectileSpeed × 1000`, `P = T.history.PosAt(tHit)`(판정 불가면 거부), `|Hit - P| ≤ CharacterRadius + W.ProjectileRadius + hit_tolerance`.
9. **엄폐**: `S.Origin → Hit` 선분이 벽 칸이나 멀쩡한 파괴 가능 엄폐물 칸을 지나면 거부(총알 모드 — 낮은 엄폐물·파괴된 엄폐물 통과).

모두 통과 → `T.HP -= W.Damage`, `SC_DAMAGE`. 한 패킷 안에서 앞 항목으로 대상이 죽었으면 뒤 항목은 4번에서 걸린다.

**파괴 가능 엄폐물 피격**(`TargetID = 0x80000000 | CoverId`): 1·2·5·6·7번은 위와 같고, 이어서
- 같은 (ShotSeq, PelletIndex)로 이미 엄폐물을 맞췄으면 거부(탄은 엄폐물에서 멈춤, `hit:dup-target`).
- CoverId가 맵에 없으면 `hit:value`. 이미 파괴된 엄폐물이면 세지 않는 거부.
- 엄폐물이 사수의 시야(3×3) 밖이면 세지 않는 거부.
- 충돌 지점이 엄폐물 칸에서 `ProjectileRadius + 0.75m` 넘게 떨어져 있으면 `hit:position`.
- `S.Origin → Hit` 선분이 벽이나 그 엄폐물이 아닌 다른 멀쩡한 파괴 가능 엄폐물을 지나면 `hit:wall`.
- 통과 → 엄폐물 체력 -= `W.Damage`, 주변 3×3에 `SC_COVER_HP`. 0이 되면 파괴(3.6), 방 전체에 `SC_COVER_STATE`.

**세지 않는 거부**(정상 플레이에서도 생김, `ignored-hit`로만 집계): 대상이 이미 죽음·퇴장(4), 시야 밖(4), 보고 시한 초과(5), 대상 이력이 아직 없는 시각(8), 사격 기록이 없지만 seq ≤ 마지막 사격(서버가 거부했거나 오래된 사격). 그 밖의 거부(보낸 적 없는 미래 seq 포함)는 부정 카운트(11.4).

**특성 / 한계**
- 사수 기준 판정: 피해자는 이미 피했다고 느낀 탄에 맞을 수 있다. 되감기 한도 `max_rewind_ms`로 제한.
- 서버 이력 시각은 대상의 이동 패킷 도착 시각이라 대상의 편도 지연만큼 오차가 있다 → `hit_tolerance`로 흡수.
- ViewTime을 조작해도 되감기 한도(500ms) 안의 이득만 가능.

### 11.4 서버가 연결을 끊는 조건

| 단계 | 조건 | 처리 |
|---|---|---|
| NetLib | 헤더 Code ≠ 119, Len > 512 | 즉시 끊음 |
| NetLib | 완성 패킷 없이 recv 완료 10회 연속(`max_recvPostCnt`) | 즉시 끊음 |
| NetLib | 한 Content 틱 동안 세션 수신 누적 > 2047B | 즉시 끊음 |
| NetLib | 세션 송신 큐 > `sendbuf`(1000개) | 즉시 끊음 |
| 입장 | 접속 후 `enter_timeout_ms`(10초) 안에 CS_ENTER_GAME 없음 | `SC_KICK(TIMEOUT)` 후 0.3초 |
| 입장 | 입장 전 다른 패킷·길이 불일치 | `SC_KICK(INVALID_PACKET)` 후 0.3초 |
| 입장 | 버전 불일치 / 만원 | `SC_ENTER_GAME(Result)` 후 1초 |
| 게임 | 알 수 없는 타입·패킷별 길이 불일치 | `SC_KICK(INVALID_PACKET)` 후 0.3초 |
| 게임 | 마지막 수신 후 `heartbeat_timeout_ms`(3분) | `SC_KICK(TIMEOUT)` 후 0.3초 |
| 게임 | **이동 위반 5초 안에 10회** | `SC_KICK(CHEAT_SUSPECT)` 후 0.3초 |
| 게임 | **부정 행위 10초 안에 20회** | `SC_KICK(CHEAT_SUSPECT)` 후 0.3초 |
| 게임 | 사망 | `SC_DEATH_RESULT` 후 3초 |

`SC_KICK.Reason`: 1 TIMEOUT, 2 INVALID_PACKET, 3 CHEAT_SUSPECT, 4 SERVER_SHUTDOWN.

위반 종류(`ViolationKind`, `GamePlayer.h`):

| 카운터 | 종류 |
|---|---|
| 이동(5초 10회) | `move:value`(NaN 등), `move:speed`, `move:blocked`(엄폐물), `move:budget`, `roll:cooldown` |
| 부정(10초 20회) | 사격 `fire:weapon`, `fire:seq`, `fire:value`, `fire:dir`, `fire:origin>3m`, `fire:viewtime-future`, `fire:rate` / 명중 `hit:no-shot(future-seq)`, `hit:weapon`, `hit:pellet`, `hit:pierce`, `hit:dup-target`, `hit:self`, `hit:value`, `hit:range`, `hit:angle`, `hit:position`, `hit:wall` / 기타 `roll:dir`, `switch:slot`, `take:item` |

구르기 후 첫 이동 보정(4.2), 구르는 중 너무 이른 사격, 세지 않는 명중 거부(11.3)는 카운트하지 않는다.

> 참고: 클라(또는 더미)와 서버의 엄폐물 맵이 다르면(예: 한쪽이 맵을 못 읽음) 정상 이동이 `move:blocked`로 거부되어 킥된다. 서버는 `[Map]` 줄, 클라는 맵 해시 경고, 더미는 `MAP_MISMATCH`로 확인한다.

### 11.5 게임 로그

- 서버 게임 로그는 메모리(200줄, 대시보드 하단 최근 10줄)와 **파일** `syslogs/game_YYYYMMDD_HHMMSS.log`(작업 폴더 기준, 실행마다 새 파일, 다른 프로그램이 읽는 중에도 기록 가능)에 남는다.
- 기록 항목: 방·입장 시작, 입장 거부, 무기표 경고, 스폰 위치 실패, 에어드랍 예고·생성·건너뜀, 킥 상세, 크래시(10.8). 플레이어 입장·퇴장(정상 종료)은 기록하지 않는다.
- **킥 상세** 한 줄:
  `[room <n>] kick player <id> CHEAT_SUSPECT: move <기간 내 횟수>/5s last <종류>, cheat <횟수>/10s last <종류> | <종류별 누적> | ignored-hit <세지 않은 거부 수>, in-game <ms>`

---

## 12. 클라이언트 설계

### 12.1 통신 모듈 (`Assets/Scripts/Network/`, 네임스페이스 `Blockov.Net`)

```mermaid
flowchart TD
    subgraph WS["IWebSocket (플랫폼별 백엔드)"]
        T1["JsWebSocket<br/>WebGL: BlockovWebSocket.jslib<br/>JS 이벤트 큐를 매 프레임 폴링"]
        T2["DotNetWebSocket<br/>Editor/Standalone: ClientWebSocket<br/>백그라운드 수신 루프 + 단일 송신 루프"]
    end
    T1 & T2 -->|"WsEvent(Open/Message/Close)"| NM["NetworkManager.Update()<br/>프레임당 최대 256 이벤트"]
    NM -->|byte[]| AS["PacketAssembler<br/>스트림 재조립 → Code/Len 검사"]
    AS -->|payload| D["Dispatch: LOGIN/PONG 내부 처리<br/>그 외 PacketReceived 이벤트"]
    D --> G[게임 로직 핸들러]
    G -->|PacketWriter.ToPacket| WS
    NM -. "SetKeepAlive(CS_HEARTBEAT, 60s)" .-> WS
```

| 구성 | 파일 | 내용 |
|---|---|---|
| `IWebSocket` | `IWebSocket.cs` | `Connect(url)`, `Send(byte[])`, `Close()`, `SetKeepAlive(packet, intervalMs)`, `TryDequeue(out WsEvent)`. `WebSocketFactory.Create()`가 플랫폼별 선택 |
| `JsWebSocket` | `JsWebSocket.cs` + `Assets/Plugins/WebGL/BlockovWebSocket.jslib` | `binaryType='arraybuffer'`, JS가 이벤트를 배열에 쌓고 C#이 폴링. 텍스트 프레임 수신 시 1003으로 닫음. 하트비트는 JS `setInterval` |
| `DotNetWebSocket` | `DotNetWebSocket.cs` | `ClientWebSocket`. 수신 Task 루프, 송신 큐 + 단일 루프. 하트비트는 `System.Threading.Timer` |
| `PacketAssembler` | `PacketAssembler.cs` | WS 메시지 경계를 무시하고 재조립. Code≠119, Len>512, Len<2 → 연결 종료 |
| `PacketWriter/Reader` | `PacketWriter.cs`, `PacketReader.cs` | 리틀 엔디안. Writer는 512B 초과 시 예외, Reader는 범위 초과 시 `FormatException` → 연결 종료 |
| `NetProtocol` | `NetProtocol.cs` | `NetConst`(119, 5, 512), `PacketType` enum (서버 헤더와 1:1) |
| `NetworkManager` | `NetworkManager.cs` | `DontDestroyOnLoad` 싱글톤. 상태 `Disconnected → Connecting → Entering → InGame`. SC_ENTER_GAME(OK) 수신 시 이후 패킷을 보류했다가 TestArena의 GameController가 준비되면 해제(씬 전환 중 순서 보존) |
| `LatencyHUD` / `ServerClock` | | 9.3 / 9.2 |

**접속 대상**: 에디터/Standalone은 `NetworkManager.serverUrl`(기본 `ws://127.0.0.1:8080/`). WebGL은 ① 페이지 URL의 `?server=` 값, ② 없으면 **페이지를 준 서버의 `/ws`** (`http://host:8090/` → `ws://host:8090/ws`, `https://domain/` → `wss://domain/ws`).

### 12.2 씬 / 게임 로직

UI는 IMGUI(`UiKit`). 한글 표시를 위해 `Assets/Resources/Fonts/NotoSansKR-Subset.otf`(한글 음절·자모·ASCII, SIL OFL)를 쓰고, 라벨은 글자 영역을 잘라내지 않는다(줄 높이에 맞춘 사각형, Overflow). WebGL 이름 입력은 HTML `<input>` 오버레이(`BlockovTextInput.jslib`).

| 씬/컴포넌트 | 역할 |
|---|---|
| Title (빌드 0) | 이름 입력(PlayerPrefs 기억), [시작]/Enter, 오류 메시지(SERVER_FULL, 버전 불일치, 연결 실패, 게임 중 끊김 사유) |
| TestArena (빌드 1) | 전투 |
| `GameSession` | 입장 정보·서버 설정값, 클라 상수(구르기·붕대·상호작용), 구역 번호 변환 |
| `LocalPlayerController` | 입력 → 즉시 이동(예측), 달리기·붕대 감속, 엄폐물 충돌(0.25m 단위, 막히면 축별 미끄러짐), 구르기, 무기 전환·붕대, 조준선, 사격(흔들림·산탄 시드) |
| `RemotePlayer` | 스냅샷 버퍼 보간(스냅샷 시각 = 보낸 클라 시각, 렌더 시각 `EstServerNow - InterpDelay`(자동 100~350ms), 튐 오차 감쇠), 부족 시 속도 외삽 최대 200ms |
| `CharacterView` / `DustPuff` | 캐릭터 외형(캡슐+총), 구르기 회전 연출 / 먼지 잔상 |
| `Projectile` | 로컬 탄: 이동 + 원격 캐릭터 충돌 판정 → HitReporter. 관찰자 탄: 연출만. 둘 다 벽에서 소멸 |
| `HitReporter` | 보고 버퍼, 첫 항목 후 100ms 또는 29건 시 flush |
| `ContainerManager` | 가방·에어드랍 표시, 에어드랍 예고, F 게이지, 루팅 창 상태 |
| `CoverManager` | 파괴 가능 엄폐물 상자 생성(씬 `Covers`), 파괴·재생 상태와 높이, 체력 바·재생 게이지 정보 |
| `SoundManager` / `SpawnEffect` | 효과음 재생(거리 감쇠·팬) / 스폰 이펙트 (12.4) |
| `GameController` | 패킷 처리 전반, 로컬 플레이어·카메라 구성, 끊김 시 타이틀 복귀 |
| `CameraRig` | 정사영 사선 카메라, `[` `]` 줌 |
| `WeaponRegistry` | `SC_WEAPON_DEFS` 수치 + 로컬 표현 결합 |
| `RuntimeMaterials` | 런타임 생성 오브젝트 공용 머티리얼 `Resources/Materials/M_RuntimeLit.mat`(URP Lit, 색은 `_BaseColor` MaterialPropertyBlock). `CreatePrimitive` 기본 머티리얼은 WebGL(URP)에서 분홍색이 되므로 반드시 교체 |
| `ObstacleMap` / `ObstacleChunkSet` | 런타임 엄폐물 비트셋 / 씬 청크 메시 |
| `DeathResultUI` | 처치자, 최종 점수, 킬, 생존 시간, [타이틀로] |

**CS_MOVE 전송 규칙**: 이동 중이거나 조준이 5° 이상 바뀌었으면 100ms마다, 속도 변화(출발·정지·방향 전환) 시 즉시 — 최소 간격 50ms. 정지·조준 불변이면 보내지 않는다.

**보정 처리**: `SC_POSITION_CORRECT` 수신 시 로컬 위치를 즉시 스냅하고 이후 이동을 이어서 보낸다.

### 12.3 HUD

카툰 스타일(2026-12-12): 크림색 둥근 패널 + 진한 테두리 + 아래 그림자, 게이지는 민트 알약(`UiKit.Card`·`Round`·`PillBar`, 9-slice 둥근 텍스처를 실행 시 생성).

| 위치 | 내용 |
|---|---|
| 좌상단 | RTT(`LatencyHUD`), 그 아래 알약(생존전 `N 생존` `N 처치` / 진영전 `N 점수` `N 처치` / 연습장), 킬 피드 |
| 상단 가운데 | 나침반(카메라 방향, 15° 눈금·N NE E…, 생존전 다음 안전지대 파란 점·파티원 연두 점), 그 아래 진영전 영토 바 / 생존전 대기실·종료 안내, 에어드랍 공지, 맵 해시 불일치 경고 |
| 우상단 | 미니맵(180m, 북쪽 위, 내 위치 = 노란 화살표(조준 방향), 생존전 자기장 원·비행 경로, 진영전 거점 영토 색, 파티원 점). 아래 알약: 생존전 `구역 축소 mm:ss` / `축소 중 mm:ss`(파랑) / 진영전 지금 거점 이름. 그 아래 TOP 3. 전체 맵(M)·사망 중에는 숨김 |
| 좌하단 | 파티 카드(나 먼저, 이름 첫 글자 원 · 이름 · 위치/빈사/부활 초 · HP 바, 파티장 금색 점), [나가기]. 맨 아래 흐린 디버그 줄(좌표·거점·시계) |
| 하단 가운데 | HP 바(큰 숫자 + 민트 게이지, 50% 이하 노랑·25% 이하 빨강 깜빡임 | 손에 든 무기 이름·쿨타임), 위에 붕대 진행 게이지 |
| 우하단 | 무기 카드 4장(① 주무기 · ② 보조무기 · ③ 투척(개수) · ④ 회복(붕대 개수)): 고른 카드는 민트 테두리로 살짝 들림, 쿨타임은 위에서부터 어둡게 + 남은 초. 위에 `H 조작법` 알약 — **H**로 조작법 패널(키캡·마우스 그림, 눌린 입력 반투명) 켜고 끔(PlayerPrefs `hud_controls`). 터치 조작 중에는 카드가 HP 바 위 가운데 |
| 월드 위 | 이름표(항상), **다른 플레이어 체력 바는 마우스로 그 캐릭터를 가리킬 때만**(화면에서 캐릭터 중심과 마우스 거리 ≤ 40px, 내 체력 바는 항상), 히트 마커, 상호작용 문구·원형 게이지, 조준선, 파괴 가능 엄폐물의 체력 바·재생 게이지(마우스로 가리킬 때만, 3.6) |
| 화면 가장자리 | **에어드랍 방향 화살표**: 에어드랍·투하 예정 위치가 화면 밖이면 그 방향의 화면 가장자리(여백 24px)에 작은 세모(에어드랍 = 채운 주황, 투하 예정 = 주황 테두리). 옆에 거리 `120m`, 투하 예정은 남은 초 `0:25`도. 화면 안에 들어오면 사라진다 |
| 화면 중앙 | 루팅 창(6.3), 전체 맵(3.5, 에어드랍 예정 위치·남은 초 포함) |

### 12.4 연출 · 사운드

**스폰 이펙트** (`SpawnEffect`): 스폰 위치에 흰색 반투명 빛 기둥이 내려앉고 바닥에 링이 퍼지며 약 1초 뒤 사라진다. 캐릭터가 기둥 안에서 보이도록 기둥·링 크기는 이전의 1.5배(기둥 지름 최대 2.1m, 링 최대 6m)이고 기둥은 옅게(불투명도 최대 0.45) 그린다. 스폰 소리. 로컬은 입장 직후, 원격은 `SC_CREATE_CHARACTERS`의 스폰 비트가 1일 때(시야 진입은 0).

**사운드** (`SoundManager`, `Resources/Audio/*.wav` — 스크립트로 합성한 효과음, 같은 이름으로 교체 가능)

| 소리 | 파일 | 재생 시점 | 음량 |
|---|---|---|---|
| 권총 / 샷건 / 저격총 발사 | `sfx_pistol`, `sfx_shotgun`, `sfx_sniper` | 내 발사(로컬 즉시), 다른 사람 발사(`SC_FIRE`) | 내 것 최대, 다른 사람은 거리 감쇠 |
| 명중 | `sfx_hit` | 내가 쏜 탄의 피해가 서버에서 확인됨(`SC_DAMAGE`, 공격자 = 나) | 최대 |
| 피격 | `sfx_hurt` | 내가 피해를 입음(`SC_DAMAGE`, 피해자 = 나) | 최대 |
| 처치 | `sfx_kill` | 내가 적을 처치(`SC_PLAYER_DIE`, 처치자 = 나) | 최대 |
| 엄폐물 피격 / 파괴 | `sfx_cover_hit`, `sfx_cover_break` | 내 탄이 엄폐물에 맞음 / 엄폐물 파괴(`SC_COVER_STATE`) | 피격 최대, 파괴는 거리 감쇠 |
| 스폰 | `sfx_spawn` | 스폰 이펙트와 함께 | 거리 감쇠 |
| 붕대 / 회복 | `sfx_bandage`, `sfx_heal` | 내가 붕대 사용 시작 / 회복 완료 (6.2) | 최대 |

- **거리 감쇠**: 거리 d(m)에서 음량 = 1 (d ≤ 10), `1 − log10(d / 10)` (10 < d < 100), 0 (d ≥ 100). 브로드캐스트 범위(3×3 섹터) 밖의 소리는 오지 않는다.
- **방향감**: 카메라 오른쪽 방향 기준으로 소리 위치가 왼쪽/오른쪽이면 스테레오 팬 최대 ±0.8 (`팬 = clamp(가로 거리 / 30, −0.8, 0.8)`).
- 같은 소리가 한 프레임에 여러 번 오면(산탄 등) 한 번만 재생하고, 동시에 재생되는 소리는 최대 16개.

---

## 13. NetLib 요구값

| 대상 | 값 |
|---|---|
| `PAYLOAD_LEN_DEFAULT` (`Packet.h`) | 512 |
| `SerializeBuffer` 기본 크기 | `PACKET_BUFFER_SIZE` = 512 + 5 |
| `Session` recv `RingBuffer` | 2048 (`SESSION_RECV_BUFFER_SIZE`, `NetLibDefine.h`) |
| 컨텐츠 수신 링버퍼 | 2048 (`SESSION_CONTENT_BUFFER_SIZE`) — 틱당 세션별 누적 2047B 초과 시 끊김 |
| 수신 스택 버퍼 `iobuf`/`serializeBuf` | 헤더 + 512 |
| `SimpleEncoder` `MAX_PACKET_SIZE` | 513 |
| 암호화 `nullptr` | 헤더 Code 기본 0x77, RandKey/CheckSum 0 |
| `echo_config.txt` `encryption` | false → `nullptr` 전달 |
| 하트비트 | 3분 |

알려진 이슈: `NetLib_Server::Stop` 종료 시 null 역참조, `DisconnectAll` 뒤쪽 슬롯 누락, `SendPacket/SendPacketFast`의 `rand()`.

규칙: 라이브러리 수정 시 `CONTENT_SERVER_LIBRARY.md`(및 프로젝트 문서)를 함께 갱신. 소스는 CP949 + CRLF 유지. `windows.h` 매크로와 겹치는 식별자(`near`, `far`, `min`, `max`, `IGNORE`, `ERROR` 등)는 쓰지 않는다.

---

## 14. WebSocket 연결 계층

### 14.1 WS↔TCP 게이트웨이 (`server/gateway/index.js`)

| 항목 | 내용 |
|---|---|
| 구현 | Node.js 18+ 내장 모듈만 사용(외부 패키지 없음). WebSocket 핸드셰이크·프레임 파서 직접 구현 |
| 실행 | `node index.js`. 환경변수 `GW_PORT`(8080) `GW_HOST` `GAME_HOST`(127.0.0.1) `GAME_PORT`(10301) `MAX_MSG`(4096) `MAX_PER_IP`(8) `ALLOWED_ORIGINS`(쉼표 구분, 비우면 전체 허용) `TRUST_XFF`(앞단 프록시 있을 때만 1) |
| 매핑 | WS 연결 1개 ↔ TCP 연결 1개. 한쪽 종료 시 다른 쪽도 종료. TCP 연결 전 도착한 메시지는 대기 후 전달 |
| 데이터 | 바이너리 프레임만 허용(텍스트 → 1003 종료), 단편화 재조립, ping→pong, close 처리, 마스크 없는 클라 프레임 거부. TCP 수신 청크는 그대로 WS 메시지 1개로 전송 |
| 보안 | `Origin` 화이트리스트, WS 메시지 최대 4KB, IP당 동시 연결 수 제한. TLS(wss)는 앞단에서 종단 |

서버가 보는 접속 IP는 모두 게이트웨이 IP다 → IP 기반 제한은 게이트웨이에서 한다.

### 14.2 NetLib 네이티브 WebSocket (예정)

게이트웨이를 제거하고 NetLib 세션이 직접 WebSocket을 말한다. 클라이언트와 컨텐츠 코드는 변경 없음(2장 메시지↔패킷 계약 유지).

| 영역 | 요구 사항 |
|---|---|
| 핸드셰이크 | 세션 상태 `HANDSHAKE → OPEN`. HTTP `GET` + `Upgrade: websocket` 파싱, `Sec-WebSocket-Key` + GUID → SHA-1 → Base64로 `101 Switching Protocols`. 헤더 최대 크기·타임아웃 제한. `Origin` 검사 |
| 수신 | WS 프레임 파서를 NetHeader 파서 앞단에: 헤더 해석, 마스크 해제, 바이너리 페이로드만 기존 recv 경로로. 단편화 지원, 텍스트 프레임은 끊음, 프레임 최대 크기 제한 |
| 제어 프레임 | Ping → Pong, Close → Close 응답 후 종료 |
| 송신 | 서버 프레임은 마스크 없음. 패킷마다 WS 헤더(2~4B)를 붙이거나 모아 보낼 패킷들을 WS 메시지 1개로 묶음. 멀티캐스트는 WS 헤더 공유 가능 |
| 안전장치 | `max_recvPostCnt` 규칙을 WS 계층 기준으로 재정의 |
| 옵션 | 서버 설정 `transport = tcp \| websocket` |
| TLS | NetLib은 TLS를 하지 않는다 → wss는 앞단 TLS 종단 필요. 실제 IP는 PROXY protocol v1/v2로 받아 `OnConnectionRequest`에 전달 |

---

## 15. 트래픽 · 확장성

**최악 추정**(방 1개, 전원이 한 3×3에 밀집):

| 방 인원 | SC_MOVE (10Hz, 31B) | SC_FIRE (4Hz, 33B) | 합계 |
|---|---|---|---|
| 50 | ≈ 24.5k pkt/s ≈ 760 KB/s | 9.8k pkt/s ≈ 325 KB/s | ≈ 1.1 MB/s |
| 100 | ≈ 99k pkt/s ≈ 3.1 MB/s | 39.6k pkt/s ≈ 1.3 MB/s | ≈ 4.4 MB/s |

밀집 시 비용은 시야 내 인원의 제곱으로 커진다. 더 큰 밀집이 필요해지면 수신자별 이동 묶음(`SC_MOVE_BATCH`), 위치 16bit 양자화, 원거리 대상 갱신 주기 낮추기를 도입한다.

| 항목 | 현재 | 인원 증가 시 |
|---|---|---|
| 방 정원 | `room_capacity` 설정 | 값만 변경 |
| 멀티캐스트 핸들 배열 | `room_capacity` 크기 | 자동 대응 |
| 목록 패킷 | 512B 단위 분할, Count BYTE | 자동 대응 |
| 스폰 | 고정 지점 없음, 주변 인원 최소 섹터 무작위(3장) | 진영전에서는 부활 거점(18.4) |
| 방 Content 수 | 바쁜 루프 → 워커 수 제약 | 방당 인원을 늘려 방 수를 줄이는 쪽이 유리 |
| `maxofsession` | 설정 | `room_count × room_capacity + 여유` |

---

## 16. 열린 이슈

| # | 내용 | 현재 가정 |
|---|---|---|
| 1 | 카메라 반경 200 vs 시야 보장 50 | 디버그 중 200 유지. 릴리스 전 카메라 축소 또는 5×5 시야(`view_sector_radius` 2, 사거리 상한도 함께 변경) 결정 |
| 2 | 엄폐물 뒤 적의 가시성 | 엄폐물은 시야(정보 송신)를 막지 않는다 |
| 3 | 재접속/새로고침 | 지원 안 함(새 입장) |
| 4 | 스폰 보호(무적 시간) | 없음 |
| 5 | 욕설 필터 (`INVALID_NAME`) | 코드만 예약 |
| 6 | 백그라운드 탭에서 수신 패킷이 JS 큐에 쌓임 | 복귀 시점 처리 방식 미정 |
| 7 | 표시 RTT에 서버 Content 틱 대기(최대 33ms) 포함 | 측정용으로 허용 |
| 8 | 그래픽/UI는 임시(Capsule, IMGUI) | 아트·uGUI 교체 시점 미정 |
| 9 | Content 바쁜 루프로 유휴 시에도 CPU 사용(방 4개 약 24%) | 라이브러리 구조상 허용 |
| 10 | 클라 구르기·붕대·상호작용 수치는 서버 설정을 받지 않는 상수 | 서버 설정을 바꾸면 `GameSession` 상수도 함께 바꾼다 |
| 11 | 방 내 섹터 멀티스레드 처리 | **미룸**. 진영전 구현 후 더미 200명으로 BattleContent 틱 시간을 먼저 측정한다. 여유가 없으면 ① 수신자별 이동 묶음(`SC_MOVE_BATCH`)·위치 양자화(15장), ② 틱 안 fork-join(상태는 방 스레드 소유, 묶음 패킷 만들기만 별도 작업 풀에서 병렬, 그 스레드에서는 `SendPacketFast`/`Multicast`만 사용), ③ 가로 띠(행) 단위 공간 분할(Folia식 리전) 순으로 검토 |
| 12 | 계정·DB 점수 합산 (18.5) | 이번 범위 밖. 전쟁 종료 시 플레이어별 통계를 게임 로그에 남겨 두기만 한다 |
| 13 | 아군 위치 공유 | 파티원만 시야 밖 위치를 받는다. 진영 전체 아군 위치(전체 맵)는 표시하지 않는다 |

---

## 17. 실행 / 운영

### 17.1 서버 실행 (`start_server.bat`, 저장소 최상단)

| 명령 | 동작 |
|---|---|
| `start_server.bat` | 게임 서버(`server/GameServer/x64/Release/GameServer.exe`, 창 제목 **Blockov GameServer**), WS 게이트웨이(창 **Blockov Gateway**), WebGL 웹서버(`Tools/serve_webgl.js`, 8090, 창 **Blockov WebGL**, `/ws` 중계)를 각각 새 창으로 실행. exe가 없으면 먼저 빌드 |
| `start_server.bat build` | 서버를 Release x64로 다시 빌드한 뒤 실행 (vswhere로 VS 2022 MSBuild 탐색) |
| `start_server.bat web` | 추가로 브라우저에서 `http://localhost:8090/`을 연다 |
| `stop_server.bat` | 제목이 `Blockov`로 시작하는 창과 `GameServer.exe` 종료 |

- 필요: Node.js 18+, (빌드 시) Visual Studio 2022(C++ 데스크톱).
- 포트: 게임 서버 TCP 10301, 게이트웨이 ws 8080(127.0.0.1 전용, `TRUST_XFF=1`), WebGL + `/ws` 8090(모든 인터페이스).
- 서버 창에서 **Q**로 정상 종료.
- 서버 exe를 직접 실행해도 작업 폴더가 자동으로 맞춰진다(10.7).
- Unity 에디터 테스트: `start_server.bat` 실행 후 Title 씬에서 플레이(기본 `ws://127.0.0.1:8080/`).

### 17.2 서버 콘솔 모니터링

서버 창은 1초마다 맨 위에 대시보드를 다시 그린다(스크롤 없음, 빠른 편집 모드 해제). 게임 로그는 직접 printf하지 않고 버퍼에 쌓아 최근 10줄을 하단에 표시한다(11.5).

| 줄 | 항목 |
|---|---|
| Uptime | 가동 시간, 포트, 프로토콜 버전 |
| [Sessions] | 전체 세션 수, 입장 대기 수 |
| [Rooms] | 방별 인원 `#N 현재/정원` |
| [Network] | Recv/Send KB/s, pkt/s, Accept/s |
| [Pool] | 패킷 풀 생성 수 |
| [CPU] | 시스템 전체 / 프로세스 CPU % |
| [Memory] | 사용 가능 메모리, NonPaged pool, 프로세스 private |
| [NIC] | 네트워크 어댑터 송수신 KB/s (루프백 제외) |
| [Map] | 엄폐물 파일, 로드 상태(`NOT LOADED` 여부), 벽/낮은 칸 수, 해시 |
| log | 최근 10줄 |

### 17.3 테스트 도구 (`server/GameServer/test/`)

| 파일 | 용도 |
|---|---|
| `bot_test.js` + `test/run` | 입장·이동·사격·피격·사망·랭킹·위반 카운트(늦은 명중 보고는 킥 없음, 미래 seq 보고는 킥) 시나리오 |
| `item_test.js` + `test/item` | 무기표·인벤토리·전환·붕대·구르기·가방(생성·열기·획득·만료)·에어드랍(즉시 생성·예고·인원 비례 최대 개수·위치 규칙·동시 열기·특수 무기 획득 시 제거)·특수 무기 사격. 설정: 에어드랍 짧은 주기, `airdrop_players_per` 1, 가방 8초 |
| `cover_test.js` + `test/cover` | 파괴 가능 엄폐물(입장 시 상태, 피격·체력 방송, 파괴·재생, 파괴 전 관통 거부·파괴 후 통과, 잘못된 보고)·스폰 규칙. 테스트용 BMP를 직접 만든다(`node cover_test.js make`) |
| `obstacle_test.js` | 엄폐물 검증. `make`로 테스트 BMP 생성 → 서버 실행 → `run` |
| `wander_bot.js` | 배회 봇 |
| `ws_enter_test.js` | 웹서버 `/ws` 경유 입장 테스트. `node ws_enter_test.js ws://<주소>:8090/ws [이름] [동시수]` |
| `StubNetLib.*` | Linux에서 컨텐츠 로직만 빌드하는 NetLib 대체(`GAME_STUB_NETLIB`) |
| `stress/game_config.txt` | 대규모 테스트 설정. 이 폴더에서 `..\..\x64\Release\GameServer.exe` 실행 |

서버를 스크립트에서 띄울 때 표준 출력은 파일로 리다이렉트한다(읽지 않는 파이프는 콘솔 출력을 막을 수 있음).

### 17.4 외부(인터넷)에서 접속하기

구성: `브라우저 ─ http://<공인IP>:8090 ─ 공유기 ─ 이 PC:8090 (serve_webgl.js) ─ /ws ─ 127.0.0.1:8080 (게이트웨이) ─ 127.0.0.1:10301 (게임 서버)`

1. `start_server.bat` 실행. `Blockov WebGL` 창에 LAN 주소(예: `http://192.168.0.2:8090/`)가 표시된다.
2. 같은 공유기의 다른 기기에서 LAN 주소로 입장 확인.
3. 공유기 포트포워딩: 외부 **8090/TCP** → 이 PC의 LAN IP:8090. DHCP 고정 할당으로 PC IP 고정.
4. Windows 방화벽: `node.exe` 인바운드 허용, 또는 관리자 PowerShell `New-NetFirewallRule -DisplayName "Blockov Web 8090" -Direction Inbound -Protocol TCP -LocalPort 8090 -Action Allow`.
5. 외부 확인: 휴대폰 Wi-Fi를 끄고 `http://<공인IP>:8090/` 접속(헤어핀 NAT 미지원 공유기가 많음).
6. 다른 사람에게는 `http://<공인IP>:8090/`만 알려주면 된다.

**주의**
- 공유기 WAN IP와 "내 IP 확인" 결과가 다르면 CGNAT → 포트포워딩 불가(터널·클라우드 필요).
- 공인 IP는 바뀔 수 있다(공유기 DDNS 사용 가능).
- 외부에 여는 포트는 8090 하나. 웹서버는 `Builds/WebGL` 밖 요청을 거부(403)하고 GET/HEAD만 허용. 8080·10301은 포워딩하지 않는다. IP당 동시 접속 8개(`MAX_PER_IP`, 같은 집·PC방의 4인 파티 2개).
- 평문 http/ws. 공개 운영 시 도메인 + HTTPS(리버스 프록시 TLS 종단, `wss://domain/ws`).
- Brotli 압축 빌드는 http에서 Unity 로더가 JS로 해제한다(첫 로딩이 약간 느림).

### 17.5 더미 클라이언트 (`server/DummyClient`)

스트레스·플레이 테스트용. 인원 수만큼 더미 플레이어를 게임 서버에 **TCP 직접** 접속시킨다. 자세한 사용법은 `server/DummyClient/README.md`.

| 항목 | 내용 |
|---|---|
| 구현 | C++ Windows IOCP 콘솔(`DummyClient.sln`, Release x64). 서버 `GameProtocol.h`·`ObstacleMap.cpp` 공유. 크래시 덤프(10.8) |
| 작업 폴더 | `server/DummyClient` 기준. exe를 직접 실행해 `dummy_config.txt`가 없으면 실행 파일 위쪽 폴더에서 찾아 옮긴다(시작 시 `작업 폴더 -> ...`) |
| 맵 확인 | 엄폐물 맵을 못 읽거나 서버 `MapHash`와 다르면 대시보드 `[경고]` 줄과 이벤트 로그 `MAP_MISMATCH`(1회). 이 상태의 더미는 `move:blocked`로 킥될 수 있다 |
| 닉네임 | `dummy_names.txt`(UTF-8, 한 줄 하나, 한글·영문 300개, 12자 이내)를 섞어 차례로 사용. 더미가 목록보다 많으면 목록 이름 + 번호. 파일이 없으면 `Dummy<번호>`. 서버는 더미를 구분하지 않는다 |
| 배회 | 무작위 방향 2~6초씩 이동(일부 달리기), 엄폐물 회피 |
| 교전 | 시야 안 교전 거리 이내·시야선이 확보된 가장 가까운 대상 → **대상 주위를 옆으로 돌며(걷기, 1~3초마다 좌우 전환, 막히면 반대쪽, 교전 거리 40%보다 가까우면 뒤로·(교전 거리-4m)보다 멀면 앞으로) 조준·사격**. 명중 보고는 실제 탄 직선이 대상 예상 위치를 지날 때만(산탄은 산탄마다) |
| 강도 | 더미마다 약함 w ∈ [`weakness_min`, `weakness_max`](0~1)를 한 번 뽑아 연동: 반응 지연 `reaction_base_ms`(300) × w, 사격 간격 × 1.1 × (1 + w), 조준 오차 ±`aim_error_max_deg`(8°) × w, 리드 사격 확률 1 - w |
| 구르기 | 교전 중 쿨타임 후 초당 30% 확률로 적의 옆 방향, 배회 중 쿨타임마다 10% 확률로 진행 방향 |
| 에어드랍 | 교전 중이 아니고 특수 무기가 없으며 `loot_range`(50m) 안에 에어드랍이 있으면 걸어가서 1.5m 안에서 멈추고 `airdrop_open_ms` + 300ms 뒤 `CS_OPEN_CONTAINER` → 특수 무기가 있으면 `CS_TAKE_ITEM` → 얻으면 즉시 1번 장착해 사용(내구도 0이면 권총). 30초 안에 못 열면 포기 |
| 파괴 가능 엄폐물 | 상태를 추적하지 않고 항상 총알을 막는 것으로 본다(시야선이 있을 때만 쏘므로 엄폐물을 쏘지 않음). 이동은 상태와 무관하게 막힘 |
| 미사용 | 붕대, 가방 |
| 사망 | 재접속(인원 유지) / 퇴장. 설정 `death_mode` 또는 실행 중 `M` |
| 조작 | 시작 시 인원 입력, `C` 인원 변경, `+`/`-` 100명, `M` 사망 모드, `F` 사격, `Q` 종료 |
| 무인 실행 | `DummyClient.exe --count N --duration 초 [--server ip:port] [--config 파일] [--leave] [--nofire]` → 5초마다 통계 한 줄 |
| 이벤트 로그 | `logs/dummy_YYYYMMDD_HHMMSS.log`: 게임 중 비정상 끊김(`DISCONNECT`), 입장 실패(`ENTER_FAIL`), 접속 실패(`CONNECT_FAIL`), `MAP_MISMATCH`, `CRASH` |
| 대시보드 | 상태별 인원, 접속·입장 결과, 송수신, RTT, 사격·명중·사망·구르기·특수 무기 획득, 위치 보정·킥(0이 아니면 검증 문제), 맵 경고, 클라 CPU·메모리 |

`dummy_config.txt` 주요 키: `server_ip`/`server_port`, `count`, `max_dummies`(20000), `io_threads`/`logic_threads`, `tick_ms`(50), `connect_per_sec`(300), `death_mode`, `reconnect_delay_ms`, `fire`, `engage_range`(60), `sprint_chance`(0.3), `weakness_min`/`weakness_max`, `reaction_base_ms`, `aim_error_max_deg`, `roll`, `roll_combat_per_sec`, `roll_wander_chance`, `roll_cooldown_ms`/`roll_ms`/`roll_speed_mult`, `names_file`(dummy_names.txt), `name_prefix`(Dummy), `loot`(true), `loot_range`(50), `airdrop_open_ms`(2000), `obstacle_map`(`../../map/obstacles.bmp`).

측정(로컬 1대): 5,000명 동시 게임중(이동만) 서버 송신 195k pkt/s · CPU 23%, RTT 평균 48ms / 3,000명 사격 시 서버 확인 명중 약 1,500/s / 300명 사격 90초(exe 직접 실행) 위치 보정 0 · 킥 0.

---

## 18. 진영전 · 파티 (v0.17 구현)

> 이 장은 **구현된 동작**이다(프로토콜 v8, 서버·더미·클라). 3~17장의 개인전 서술과 충돌하면 이 장을 따른다. 내용을 해당 장(3·4·6·7·8·10·12·17장)에 합치고 이 장을 줄이는 정리는 남은 작업이다.
> 설계 단계(v0.16)와 달라진 점은 18.18에 모았다.

### 18.1 개요

| 항목 | 내용 |
|---|---|
| 규칙 | 개인전 → **100대100 진영전**. 왼쪽 진영(L, 파랑) 대 오른쪽 진영(R, 빨강) |
| 방 | **방 1개**(`room_count` 1). 더미가 항상 진영당 100명을 채운다(18.10) |
| 정원 | 진영 목표 `team_capacity` 100, 사람은 진영당 최대 100명, 더미 포함 진영 최대 `team_hard_max` 120(사람이 들어와 잠깐 넘는 것 허용) |
| 영토 | 구역 10×10(3.4)이 영토 단위. 본진을 뺀 80구역에 깃발 1개씩 |
| 교전 장치 | 내 영토와 맞닿은 적 구역의 깃발을 F로 점령해 전선을 민다(에어드랍은 접전 구역에 투하) |
| 승패 | **끝없는 전쟁**: 상대 본진까지 밀면 승리 → 결과 15초 → 영토 초기화 후 계속 |
| 사망 | 연결을 끊지 않는다. 30초 뒤 아군 부활 거점에서 부활, 대기 중 파티원 관전 |
| 아군 사격 | 없음. 탄이 아군을 통과한다 |
| 점수 | 처치·점령 기여 합산, 죽어도 유지, 전쟁 초기화 때 리셋(나중에 DB 계정 합산 예정, 더미 제외) |
| 파티 | 코드 6자, 최대 4명, 같은 진영. 파티장·추방, 파티원 위치 항상 표시 |
| 진영 선택 | 타이틀에서 왼쪽/오른쪽 선택 |

### 18.2 영토 · 구역 좌표

- 구역 좌표: `cx = ⌊sx/3⌋`, `cy = ⌊sy/3⌋` (0~9, 왼쪽 아래가 (0,0)). 구역 인덱스 `r = cy × 10 + cx`(서버·패킷). 화면 표기는 기존 구역 번호(3.4, `GameSession.RegionLabel`).
- **본진**: L = `cx 0` 열 10개, R = `cx 9` 열 10개. 본진은 항상 그 진영 소유이며 점령할 수 없다. 본진에는 깃발이 없다.
- **시작 영토**: `cx 0~4` = L, `cx 5~9` = R (경계는 5열과 6열 사이, 화면 열 번호 기준).
- **연결 영토**: 자기 본진에서 상하좌우(4방향)로 자기 구역만 밟아 닿을 수 있는 구역. 소유가 바뀔 때마다 서버가 두 진영 각각 BFS로 다시 계산한다(100칸, 비용 무시 가능). 클라도 같은 알고리즘으로 계산한다.
- **고립 영토**: 연결 영토가 아닌 자기 구역. 고립되는 순간 `isolate_flip_ms`(30초) 카운트다운을 시작하고, 그 안에 다시 연결되면 취소, 끝나면 상대 진영 소유로 넘어간다(게이지 0, 점수 없음). 고립 영토는 점령의 근거(인접)가 되지 못하고 부활에도 쓸 수 없다.
- **점령 가능 구역**(진영 T 기준): 상대 소유이고, 본진이 아니며, T의 **연결 영토**와 상하좌우로 맞닿은 구역. 이 조건이 없으면 게이지를 올릴 수 없다(백도어 불가).
- **접전 구역**: 어느 한 진영에게라도 점령 가능한 구역. 에어드랍 투하·화면 표시 기준.

### 18.3 깃발 점령

| 항목 | 규칙 |
|---|---|
| 깃발 | 본진을 뺀 80구역에 1개씩, 위치는 BMP에서 지정(18.7). 깃발 칸은 빈 칸(이동·총알 통과) |
| F 대상 | 깃발(`capture_range` 3m)·가방·에어드랍(`interact_range` 2.5m) 중 **각자의 범위 안에 있는 것 가운데 가장 가까운 하나**만 F 대상이 된다(6.3의 "가장 가까운 것" 규칙을 깃발까지 넓힘). 위치를 조금 옮기면 대상이 바뀐다 |
| 시작 | 깃발이 F 대상일 때 **F를 누르고 있는 동안** 점령 참여. 클라가 `CS_CAPTURE(Begin, r)` / 떼면 `CS_CAPTURE(End)`. 서버는 시작 시 깃발까지 거리 ≤ `capture_range` + 0.5m(지연 여유)를 확인 |
| 공격 | 점령 가능 구역에서 상대 진영 소유 깃발을 잡으면 공격자, 내 소유 구역 깃발을 잡으면 수비자 |
| 참여 해제 | F 떼기, 시작 위치에서 0.3m 넘게 이동, 사격, 구르기, 붕대 시작, 무기 전환, 사망. 맞는 것은 해제하지 않는다 |
| 진행 | 게이지 `p` ∈ [0, 100] (소유자가 아닌 진영 쪽으로 차오름). 매 틱 `a` = 공격 참여 인원, `d` = 수비 참여 인원(실제 인원), `n = clamp(a − d, −capture_max_holders, +capture_max_holders)`(±4) |
| 속도 | `n > 0`: `p += 100 / (capture_base_ms/1000) × (1 + capture_extra_mult × (n−1))` /초 → 1명 10초, 2명 1.5배, 3명 2배, 4명 이상 2.5배(4초). `n < 0`: 같은 식으로 `|n|`만큼 감소. `n = 0`이고 누군가 잡고 있으면 정지 |
| 방치 | 아무도 잡지 않으면 `capture_decay_per_sec`(1%/초)씩 감소. 손을 떼도 진행분은 남는다 |
| 점령 불가가 되면 | 인접 조건이 깨지면 공격자는 참여 해제, 게이지는 방치처럼 감소 |
| 완료 | `p = 100` → 소유가 공격 진영으로, `p = 0`. 연결·고립 재계산, 승리 판정(18.5) |
| 참여 판정 | 서버 권위. 클라는 F 게이지 UI만 그리고 진행 값은 `SC_CAPTURE_STATE`로만 반영 |

### 18.4 부활

| 항목 | 규칙 |
|---|---|
| 사망 | HP 0 → 가방 생성(6.5), 3×3에 `SC_PLAYER_DIE`, 본인에게 `SC_DEATH_INFO`(처치자, 부활 가능 시각). **연결을 끊지 않는다**(`death_disconnect_ms` 폐지) |
| 대기 | `respawn_ms`(30초). 대기 중 전체 맵에서 부활 거점을 고른다(기본값 = 마지막으로 고른 거점, 사용 불가면 본진 거점) |
| 부활 | 대기가 끝나는 순간 고른 거점이 사용 가능하면 그 거점, 아니면 본진 거점. 거점에서 `spawn_radius`(8m) 안 무작위 빈 자리(`FindFree`). HP 최대, 권총 + 붕대 `start_bandages`, 특수 무기 없음, 점수 유지. 본인에게 `SC_RESPAWN`, 3×3에 `SC_CREATE_CHARACTERS`(스폰 비트 1) |
| 본진 거점 | 본진 열의 부활 거점들(18.7, 진영마다 3개 이상). "본진 거점"으로 부활할 때는 그중 주변 3×3 인원이 가장 적은 거점(동점 무작위). 입장 스폰도 같다 |
| 부활 거점 | 본진 + 약 3구역마다 1개, BMP에서 지정(18.7). 거점이 놓인 구역의 소유 진영만 쓴다 |
| 사용 불가 | ① 고립 영토, ② 상대가 게이지를 올리는 중(`p > 0`이고 공격자 참여 중), ③ 최근 `spawn_block_ms`(30초) 안에 상대가 그 구역 게이지를 올린 적 있음. 본진 거점은 항상 사용 가능 |
| 사망 중 시야 | 죽은 플레이어는 섹터에 등록되지 않는 **관전자**다(보이지 않음, 시야 조회 대상 아님). 관전 기준점의 3×3 방송만 받는다. 기준점 = 관전 대상 파티원의 섹터, 대상이 없으면 **사망한 섹터**(그 3×3을 계속 받음). 기준점 섹터가 바뀌면 시야 diff 규칙(10.4)으로 생성/삭제를 받는다 |
| 관전 | 대기 중 파티원 카메라를 볼 수 있다(←/→로 대상 전환, `CS_SPECTATE(id)`, 0 = 사망 지점). 관전 대상이 죽으면 살아있는 다른 파티원으로 자동 전환, 없으면 기준점은 그대로(그 대상이 죽은 섹터). 서버가 바꾼 대상은 `SC_SPECTATE`로 알린다 |
| 부활 순간 | 관전자에서 빠지고 부활 위치 섹터에 등록. 직전 기준점의 3×3과 새 3×3의 diff(10.4)로 `SC_DELETE_CHARACTERS`/`SC_CREATE_CHARACTERS`·가방 생성/삭제를 보낸 뒤 `SC_RESPAWN` |
| 결과창 | 개인전 결과창(`DeathResultUI`)은 부활 대기 화면으로 바꾼다: 처치자, 남은 초, 거점 선택, 관전 대상, [타이틀로](연결 종료) |

### 18.5 승패 · 전쟁 초기화

- **승리**: 상대 본진에 맞닿은 열(L이 이기려면 `cx 8`, R이 이기려면 `cx 1`)의 구역 10개를 **모두** 소유하면 즉시 승리.
- **결과**: 방 전체에 `SC_WAR_RESULT`(승리 진영, 전쟁 시간, 진영별 MVP 1명). `war_result_ms`(15초) 동안 사격·점령·피해를 서버가 무시하고 결과 패널을 띄운다.
- **초기화**: 영토를 시작 상태로, 게이지·고립·부활 차단 0, 파괴 가능 엄폐물 전부 재생, 가방·에어드랍 제거, 개인 점수·킬 0, 살아있는 플레이어와 대기 중 플레이어 전원을 본진 거점에서 즉시 부활(인벤토리 초기화, 본진 거점 전체에 고르게 나눔). 진영·파티는 유지. `SC_WAR_RESET` 후 새 상태(`SC_TERRITORY` 등) 방송.
- **DB 대비**: 전쟁이 끝날 때 **사람 플레이어**별 {점수, 킬, 점령 기여, 점령 완료 수, 승패}를 게임 로그에 한 줄씩 남긴다(더미 제외, 나중에 계정 합산의 입력이 된다). 계정·DB는 이 버전 범위가 아니다.

### 18.6 점수 · 랭킹

| 항목 | 점수 |
|---|---|
| 처치 | +`score_kill`(10) |
| 점령 기여 | 공격 중 게이지 증가분, 수비 중 감소분을 그 틱의 참여자에게 **균등 분배**해 누적. 누적 10%마다 +`score_capture_per10`(1) |
| 점령 완료 | 그 구역 게이지가 0에서 오른 뒤 완료될 때까지 공격에 참여한 모든 플레이어 +`score_capture_done`(20) |

- 흡수형 점수(7.4의 `+ floor(victim × 0.5)`)와 사망 시 점수 소멸은 폐지. 사망해도 유지, 전쟁 초기화 때 0.
- 상위 3명(`SC_RANKING_TOP3`, 항목에 진영 추가)과 정렬 규칙(7.4)은 유지. 더미도 순위에 들어간다(다른 플레이어에게 구분되지 않음). 패널에 진영 색을 붙인다.

### 18.7 맵: 깃발 · 부활 거점 (BMP)

3.3의 색 판정에 두 가지를 추가한다. 판정 순서: 파괴 가능(빨강) → **깃발(파랑)** → **부활 거점(초록)** → 밝기 판정.

| 종류 | 색 조건 | 그림판 권장색 | 칸 성질 |
|---|---|---|---|
| 깃발 | `B ≥ 150`, `R ≤ 100`, `G ≤ 100` | (0, 0, 255) | 빈 칸 |
| 부활 거점 | `G ≥ 150`, `R ≤ 100`, `B ≤ 100` | (0, 200, 0) | 빈 칸 |

- 같은 색으로 상하좌우가 이어진 칸 묶음 = 지점 1개, 위치 = 묶음의 칸 중심 평균. 1픽셀이면 충분하다.
- **깃발 검증**: 본진을 뺀 80구역마다 정확히 1개. 없으면 서버가 구역 중심에서 가장 가까운 빈 칸에 두고, 여러 개면 id 순 첫 번째만 쓴다. 본진 구역의 깃발은 무시한다(모두 게임 로그 경고, 대시보드 `[Map]` 줄에 깃발 수).
- **부활 거점 검증**: 본진 열마다 3개 이상(입장·초기화 때 진영 100명이 나뉘도록). 모자라면 본진 `cy 1, 4, 7` 구역 중 거점이 없는 곳의 중심에 만든다(경고).
- id는 엄폐물과 같은 규칙(z·x 오름차순으로 처음 만나는 묶음부터 0)으로 종류별로 매긴다. 서버·클라 동일.
- **해시**: 칸 값에 깃발 **4**, 부활 거점 **8**을 추가(아래 2비트가 0이라 종류 판정은 빈 칸). 마커가 없는 기존 맵은 해시가 그대로다. 예시 맵(깃발 80·부활 거점 32) 해시 `0x18F808B7`.
- **팔레트**: `map/obstacles.bmp`의 4비트 전용 팔레트(현재 13색 사용)에 파랑·초록 2색을 넣는다(15색).
- **위치 전달**: 깃발·부활 거점 목록은 서버가 입장 시 `SC_WAR_POINTS`(18.12)로 보낸다(서버가 대체 생성한 지점까지 정확히 일치). 클라 임포터는 마커 칸을 해시에만 넣고 빈 칸으로 바꾼다(`obstacle_map.bytes` 형식은 버전 2 그대로, 로그에 마커 칸 수). 깃발 오브젝트는 `TerritoryManager`가 실행 시 만든다.
- **예시 맵**: `generate_example_map.py`가 본진을 뺀 80구역에 깃발 1개(구역 중심 근처 빈 칸), 부활 거점은 본진 열마다 3개(`cy 1, 4, 7`)와 그 밖에 3구역마다 1개를 찍는다.
- `ObstacleMap.h/.cpp`는 계속 NetLib 의존 없이 둔다(더미가 깃발 위치를 쓴다).

### 18.8 에어드랍 (변경)

- 주기·예고·개수·내용물·제거 규칙(6.4)은 그대로. **위치만 바꾼다**: 예고 시점의 접전 구역 중 깃발 주변 3×3 섹터 인원이 가장 많은 구역(동점 무작위, 기존·예정 에어드랍 구역 제외), 깃발에서 `airdrop_flag_offset_min~max`(10~25m) 떨어진 무작위 빈 자리.
- **월드 안 예고 표시**(신규): 투하 예정 위치 바닥에 주황 원(반지름 3m, 천천히 회전하는 점선)과 위로 옅은 주황 빛 기둥, 위에 남은 초 `0:25`. 카메라 안에 있으면 보이고, 밖이면 기존 가장자리 화살표.

### 18.9 파티

| 항목 | 규칙 |
|---|---|
| 정원 | `party_max` 4. 파티는 항상 같은 진영 |
| 코드 | 6자, 문자 집합 31자(`ABCDEFGHJKMNPQRSTUVWXYZ23456789`, 0 O 1 I L 제외). 서버 전체에서 고유 |
| 타이틀 | 이름 + 진영 선택 + [혼자 시작] / [파티 만들고 시작] / 코드 입력 후 [파티 참가]. 참가는 파티의 방·진영으로 들어가므로 진영 선택을 무시한다 |
| 게임 안 생성 | P 파티 패널: [파티 만들기], 코드 표시·[복사](WebGL jslib 클립보드), 파티원 목록, [나가기], 파티장에게만 [추방] |
| 게임 안 초대 | 아군 캐릭터를 **마우스 오른쪽 클릭** → 메뉴 [파티 초대]. 대상은 3×3 안 아군, 파티가 없는 사람. 파티원 누구나 초대 가능, 파티가 없으면 초대할 때 파티가 생긴다. 받는 사람에게 `party_invite_ms`(10초) 동안 수락/거절 창 |
| 파티장 | 만든 사람. 파티장이 나가면 가장 먼저 들어온 파티원에게 넘어간다. 추방은 파티장만. 추방·나가기 후에도 같은 진영의 솔로로 남는다 |
| 수명 | 방 안 파티원이 0명이 되면 `party_code_ttl_ms`(60초) 뒤 코드 만료(그 사이 새로고침 재입장 가능) |
| 거부 | 코드 없음 `PARTY_NOT_FOUND`, 4명 참 `PARTY_FULL`, 파티 진영 정원 참 `TEAM_LOCKED` |
| 정원 관리 | 코드 참가(`EntryContent`)와 게임 안 초대 수락(방)이 동시에 일어날 수 있으므로, 파티 인원 + 입장 예약 수는 `PartyDirectory`가 락 안에서 함께 관리한다. 둘 다 디렉터리에서 자리를 얻은 뒤에만 진행한다(5명 방지) |
| 더미 | 파티를 만들거나 초대를 받지 않는다. 더미에게 보낸 초대는 시간 초과(`SC_PARTY_RESULT` 6)로 끝난다 |
| HUD | 왼쪽에 파티원 목록(이름, HP 바, 구역, 사망 시 남은 부활 초 — 모두 `SC_PARTY_POS`로 갱신). 파티원 이름표·맵 마커는 연두색 |
| 위치 | 파티원 위치·HP·부활 시각은 3×3 밖이어도 `party_pos_interval_ms`(1초)마다 `SC_PARTY_POS`로 받아 전체 맵과 화면 가장자리 화살표(연두)에 표시 |
| 관전 | 18.4 |

### 18.10 진영 배정 · 더미 채우기 · 아군 표시

**더미로 진영 100명 유지**
- 방은 1개. 더미 프로세스가 진영마다 총인원(사람 + 더미)을 `team_capacity`(100)로 유지한다. 사람이 적어도 항상 100대100 전투가 된다(빈 진영 점수 파밍 방지).
- **더미 식별**: 서버 설정 `dummy_token`(비어 있으면 더미 기능 끔)과 같은 토큰을 `CS_ENTER_GAME.DummyToken`에 실은 연결만 더미로 본다. 토큰이 0이면 사람, 0이 아닌데 틀리면 `BAD_TOKEN`으로 거부. 다른 플레이어에게는 더미 여부를 보내지 않는다.
- **입장 제한**(사람·더미 공통): 진영 총인원이 `team_hard_max`(120)면 `TEAM_LOCKED`. 사람은 추가로 진영의 사람 수가 `team_human_max`(100)면 `TEAM_LOCKED`. 진영 인원 차이로 잠그는 규칙은 두지 않는다(더미가 메운다).
- **더미 프로세스의 조절**(1초마다, `SC_TEAM_COUNT` 기준): 진영 총인원이 100을 넘으면 넘은 수만큼 **부활 대기 중인 자기 더미**를 끊는다(살아있는 더미는 끊지 않아 화면에서 갑자기 사라지지 않는다). 100보다 적으면 모자란 수만큼 그 진영으로 새 더미를 접속시킨다(접속 중인 수를 빼서 과잉 접속 방지, `connect_per_sec` 제한). 따라서 사람이 들어오면 잠깐 101~120명이 되었다가 더미가 죽는 대로 100으로 돌아온다.
- 사람이 진영을 꽉 채운 경우(사람 100명)에는 그 진영에 더미가 없다. 사람이 120명 한도에 막히면 타이틀에 "잠시 후 다시 시도하거나 반대 진영으로 입장하세요".

**아군 사격 없음**
- 클라는 원격 캐릭터를 진영별 목록으로 나눠 내 탄은 적 목록하고만 충돌 검사한다(3×3 인원이 반반이면 검사가 절반).
- 서버는 11.3의 4번에서 같은 진영 대상을 **세지 않는 거부**로 버린다. 파괴 가능 엄폐물 피격은 그대로.

**표시 색**
- 이름표: L 파랑 / R 빨강 / 파티원 연두 / 나 흰색. 전체 맵의 내 위치는 흰 사각형.
- 진영 빨강과 겹치지 않게 **파괴 가능 엄폐물은 갈색 계열**로 바꾼다: 월드 상자(`M_Cover`)·체력 바·전체 맵 표시. BMP의 빨강 색 규칙(3.3)은 그대로다. 에어드랍 주황은 유지.
- 아군 위치는 3×3 시야 안에서만 보인다(파티원만 예외).

### 18.11 전선 · 화면 표시

전선 정보는 구역 100칸의 소유(비트 100개)와 바뀐 구역의 게이지뿐이다. 적 위치는 담지 않는다. 클라가 이 값으로 경계·연결·고립을 다시 계산해 그린다.

| 위치 | 표시 |
|---|---|
| 전체 맵(M) | 구역을 진영색으로 반투명하게 칠함, 소유가 다른 구역 사이 변에 굵은 선(전선), 깃발 아이콘 + 게이지 원(공격 진영 색), 점령 가능 구역은 테두리 점멸, 고립 영토는 사선 무늬 + 남은 초, 부활 거점 아이콘(사용 가능 초록 / 불가 회색 + 남은 초) |
| 월드 바닥 | 구역 소유 10×10 오버레이 텍스처(진영색, 옅게)를 섹터 바닥 위에 겹침. 전선 변을 따라 높이 1.5m 반투명 빛 띠(양쪽 진영색) |
| 깃발 | 깃대 + 소유 진영 색 깃발, 바닥에 반지름 3m 원(게이지만큼 공격 진영 색으로 참). 3m 안에서 "F를 눌러 점령/방어", 누르는 동안 참여 인원 `▲3 ▼1` |
| HUD 상단 | 영토 비율 바 `L 47 : 53 R`(구역 수) + 진영 인원 `L 100 / R 104`(`SC_TEAM_COUNT`, 더미 포함 총인원) |
| 알림 | 내 진영 구역의 게이지가 오르기 시작하면 "구역 37 공격받는 중"(같은 구역은 10초에 1번), 내 구역이 고립되면 "구역 52 고립! 0:30", 점령 완료·상실 시 짧은 공지 |
| 화면 가장자리 | 가장 가까운 점령 가능 깃발(공격, 진영색 세모)과 공격받는 내 구역(수비, 테두리 세모). 에어드랍·파티원 화살표와 함께 |

### 18.12 프로토콜 v8 (변경 · 추가)

**변경**

| 패킷 | 변경 | 크기(B) |
|---|---|---|
| CS_ENTER_GAME (3000) | + `BYTE Team`(0 L, 1 R) + `BYTE PartyMode`(0 혼자, 1 생성, 2 참가) + `char PartyCode[6]`(ASCII, 참가 시) + `BYTE DummyToken[16]`(사람은 0) | 30 → 54 |
| SC_ENTER_GAME (3100) | + `BYTE Team`. Result 추가: 4 `TEAM_LOCKED`, 5 `PARTY_NOT_FOUND`, 6 `PARTY_FULL`, 7 `BAD_TOKEN` | 65 → 66 |
| SC_CREATE_CHARACTERS (3102) | `Flags` bit1 = 진영(0 L, 1 R). 크기 그대로 | 3 + 54n |
| SC_RANKING_TOP3 (3111) | 항목에 `BYTE Team` 추가 | 3 + 33n → 3 + 34n |
| SC_DEATH_RESULT (3109) | 폐지 → `SC_DEATH_INFO` | |
| SC_AIRDROP_FORECAST (3124) | 형식 그대로, 위치 규칙만 18.8 | |

**추가 C→S**

| 값 | 이름 | 본문 (Type 제외) | 크기 |
|---|---|---|---|
| 3011 | CS_CAPTURE | BYTE Begin(1 시작 / 0 끝), BYTE Region | 4 |
| 3012 | CS_RESPAWN_SELECT | BYTE SpawnPointId | 3 |
| 3013 | CS_SPECTATE | UINT32 TargetId (0 = 사망 지점) | 6 |
| 3014 | CS_PARTY_CREATE | – | 2 |
| 3015 | CS_PARTY_INVITE | UINT32 TargetId | 6 |
| 3016 | CS_PARTY_INVITE_REPLY | UINT32 InviterId, BYTE Accept | 7 |
| 3017 | CS_PARTY_LEAVE | – | 2 |
| 3018 | CS_PARTY_KICK | UINT32 TargetId | 6 |

**추가 S→C**

| 값 | 이름 | 대상 | 본문 (Type 제외) | 크기 |
|---|---|---|---|---|
| 3125 | SC_TERRITORY | 방 전체 | BYTE WarState(0 진행, 1 결과), BYTE Winner(0 L, 1 R, 255 없음), UINT32 StateEndMs, BYTE Owner[13](bit r = 1이면 R 소유) | 21 |
| 3126 | SC_CAPTURE_STATE | 방 전체 | BYTE Count, {BYTE Region, BYTE Progress(0~100), BYTE Holders(공격 << 4 \| 수비, 각 최대 15), BYTE Flags(bit0 고립, bit1 부활 차단), UINT32 IsolateFlipMs(고립 → 넘어가는 시각, 아니면 0), UINT32 SpawnUnblockMs(부활 차단 → 풀리는 시각, 아니면 0)}[n] (n ≤ 42) | 3 + 12n |
| 3127 | SC_DEATH_INFO | 피해자 | UINT32 KillerId, WCHAR KillerName[12], UINT32 RespawnAtMs | 34 |
| 3128 | SC_RESPAWN | 본인 | float X, Z, WORD Hp, BYTE SpawnPointId | 13 |
| 3129 | SC_WAR_RESULT | 방 전체 | BYTE Winner, UINT32 DurationSec, {UINT32 PlayerId, WCHAR Name[12], UINT32 Score}[2](L MVP, R MVP) | 71 |
| 3130 | SC_WAR_RESET | 방 전체 | UINT32 WarId | 6 |
| 3131 | SC_PARTY_INFO | 파티원 | char Code[6], UINT32 LeaderId, BYTE Count, {UINT32 Id, WCHAR Name[12], WORD Hp, BYTE Alive}[n] (n ≤ 4, Count 0 = 파티 없음). 구성·파티장이 바뀔 때 | 13 + 31n |
| 3132 | SC_PARTY_POS | 파티원 | BYTE Count, {UINT32 Id, float X, Z, WORD Hp, UINT32 RespawnAtMs(살아 있으면 0)}[n] | 3 + 18n |
| 3133 | SC_PARTY_INVITE | 초대 대상 | UINT32 InviterId, WCHAR InviterName[12] | 30 |
| 3134 | SC_PARTY_RESULT | 본인 | BYTE Code(0 OK, 1 대상 없음, 2 대상 파티 있음, 3 가득 참, 4 권한 없음, 5 거절, 6 시간 초과, 7 추방됨) | 3 |
| 3135 | SC_SPECTATE | 본인 | UINT32 TargetId (0 = 사망 지점) | 6 |
| 3136 | SC_TEAM_COUNT | 방 전체 | WORD TotalL, WORD TotalR (더미 포함 진영 총인원) | 6 |
| 3137 | SC_WAR_POINTS | 본인(입장 시) | BYTE Kind(1 깃발, 2 부활 거점), BYTE Start, BYTE Count, {BYTE Region, float X, Z}[n]. 목록 순서 = 서버 id. 종류별로 Start 0부터 나눠 보내고, 받는 쪽은 Start 0에서 목록을 비운다 | 5 + 9n |

- `SC_CAPTURE_STATE`는 바뀐 구역만 `capture_state_interval_ms`(250ms)마다 모아 보낸다. 입장 시퀀스에는 기본값(게이지 0, 플래그 0)이 아닌 구역 전부(42개 넘으면 분할).
- `SC_TEAM_COUNT`는 진영 인원이 바뀌면 방 틱 끝에 최소 1초 간격으로 병합해 방송한다(더미 프로세스의 조절 근거, 18.10).
- **입장 시퀀스**(v8): `SC_ENTER_GAME` → `SC_PLAYER_COUNT` → `SC_TEAM_COUNT` → `SC_WEAPON_DEFS` → `SC_INVENTORY` → `SC_TERRITORY` → `SC_WAR_POINTS`(깃발 → 부활 거점) → `SC_CAPTURE_STATE` → `SC_CREATE_CHARACTERS` → `SC_CONTAINER_CREATE` → `SC_AIRDROP` → `SC_AIRDROP_FORECAST` → `SC_COVER_STATE` → `SC_RANKING_TOP3` → `SC_PARTY_INFO`(파티 있으면, 시퀀스 직후).
- **사망 중 수신**: DEAD 상태에서는 `CS_RESPAWN_SELECT`, `CS_SPECTATE`, 파티 패킷, `CS_PING`, `CS_HEARTBEAT`만 처리하고, 그 밖의 **알려진 타입**(죽는 순간 오던 `CS_MOVE`·`CS_FIRE`·`CS_HIT_REPORT`·`CS_CAPTURE` 등)은 위반으로 세지 않고 무시한다. 알 수 없는 타입·길이 불일치는 그대로 킥(11.4).
- 트래픽 추정(방 200~240명): 접전 구역 약 20개가 모두 바뀌어도 `SC_CAPTURE_STATE` 243B × 4Hz × 240명 ≈ 233 KB/s, `SC_PARTY_POS` 75B × 1Hz × 240명 ≈ 18 KB/s. 이동·사격 팬아웃(15장)에 비해 작다.
- **본진 혼잡**: 입장과 전쟁 초기화 때 한 진영 100명이 본진 거점(3개 이상)에 나뉘어 나타난다. 거점 하나의 3×3에 30명 이상이 모이면 15장 추정(50명 1.1 MB/s)에 가까운 순간 부하가 생긴다. 열린 이슈 11의 측정 항목이다.

### 18.13 서버 설계 (변경)

| 대상 | 변경 |
|---|---|
| `ObstacleMap` | 깃발·부활 거점 파싱, 구역별 깃발 id(본진 제외), 검증·대체 생성, 해시 값 추가 |
| `Territory` (신규, `BattleContent` 소유) | `owner[100]`, `progress[100]`, 참여자 목록, `lastEnemyProgressMs[100]`, `isolatedSince[100]`, 연결 BFS, 승리 판정, 바뀐 구역 dirty 비트 |
| `BattleContent::OnUpdate` | 점령 진행(18.3), 고립 카운트다운, 부활 대기 → 부활, 전쟁 결과·초기화, `SC_CAPTURE_STATE` 250ms 병합, `SC_PARTY_POS` 1초, `SC_TEAM_COUNT` 1초 병합, 파티 초대 만료·코드 만료 |
| `GamePlayer` | `team`, `isDummy`, `partyId`, `captureRegion`·시작 위치, `respawnAtMs`, `spawnPointId`, `spectateTarget`·관전 기준 섹터, 점수 항목(킬, 기여 누적, 완료 수) |
| `SectorMap` | 섹터별 관전자 목록(방송 대상에 포함, 시야 조회 대상에서는 제외) |
| 파티 | 파티 멤버십 변경은 방 스레드가 하되, 파티 인원 + 입장 예약 수는 서버 전역 `PartyDirectory`(SRWLOCK, 라이브러리 스레딩 규칙 2)가 함께 가진다. `EntryContent`(코드 참가)와 방(초대 수락)은 둘 다 디렉터리 락 안에서 자리를 얻은 뒤 진행하고, 방이 입장 확정·실패 시 예약을 내린다 |
| `EntryContent` | 방 1개. 진영 인원(사람·전체) 예약 `std::atomic<int>`, 입장 제한(18.10), 더미 토큰 확인, 파티 코드 조회·예약, 결과 코드 4~7 |
| 검증 | 11.3 4번에 같은 진영 대상 → 세지 않는 거부. 새 위반: `capture:value`(잘못된 구역·범위), `party:value`(부정 카운트) |
| 사망 | `death_disconnect_ms` 끊기 제거. 사망 중 수신 규칙은 18.12 |
| 스폰 | 입장 스폰은 본진 거점 규칙(18.4). 3장의 "인원 최소 섹터" 규칙은 폐지. `test_mode`는 유지 |
| 게임 로그 | 점령 완료·상실, 고립 넘어감, 승리·초기화, 전쟁 종료 시 사람 플레이어별 통계(18.5) |

### 18.14 설정 변경 (`game_config.txt`, 게이트웨이)

| 키 | 값 | 설명 |
|---|---|---|
| room_count / room_capacity | 1 / 240 | 방 1개, 방 정원 = 진영 최대 120 × 2 |
| team_capacity / team_human_max / team_hard_max | 100 / 100 / 120 | 18.10 |
| dummy_token | (16자 이하 문자열, 비우면 더미 끔) | 18.10. 더미 `dummy_config.txt`에도 같은 값 |
| capture_range / capture_base_ms / capture_extra_mult / capture_max_holders / capture_decay_per_sec | 3.0 / 10000 / 0.5 / 4 / 1.0 | 18.3 |
| isolate_flip_ms | 30000 | 18.2 |
| respawn_ms / spawn_block_ms / spawn_radius | 30000 / 30000 / 8 | 18.4 |
| war_result_ms | 15000 | 18.5 |
| score_kill / score_capture_per10 / score_capture_done | 10 / 1 / 20 | 18.6 |
| airdrop_flag_offset_min / airdrop_flag_offset_max | 10 / 25 | 18.8 |
| party_max / party_code_ttl_ms / party_invite_ms / party_pos_interval_ms | 4 / 60000 / 10000 / 1000 | 18.9 |
| capture_state_interval_ms | 250 | 18.12 |
| test_territory | (비움) | 테스트 모드 전용 시작 영토: 100글자 `L`/`R`(r = cy×10+cx 순서, 본진 열은 무시). 길이가 100이 아니면 무시 |

- `death_disconnect_ms`는 폐지. 클라는 `capture_range`·`respawn_ms`를 `GameSession` 상수로도 가진다(16장 열린 이슈 10과 같은 방식).
- `maxofsession`은 방 1개 기준 `240 + 여유`로 줄여도 된다.
- **게이트웨이** `MAX_PER_IP` 3 → **8**(같은 집·PC방에서 4인 파티 2개까지, 14.1·17.4 반영).
- 현재 `game_config.txt`: `room_count` 1, `room_capacity` 240, `maxofsession` 600, `dummy_token` `blockov-dummy`(더미 `dummy_config.txt`와 같은 값).

### 18.15 클라이언트 (변경)

| 대상 | 변경 |
|---|---|
| Title | 진영 선택(왼쪽/오른쪽), 파티 버튼 3종·코드 입력칸, 결과 코드 4~7 메시지(`TEAM_LOCKED`는 반대 진영 입장 안내) |
| `GameSession` | 진영, 파티, 영토 상태, 구역 좌표 ↔ 인덱스 변환 |
| `WarSession` (신규, 정적) | `SC_TERRITORY`/`SC_CAPTURE_STATE`/`SC_WAR_POINTS`/`SC_TEAM_COUNT`/`SC_WAR_RESULT` 반영, 연결 BFS·점령 가능·부활 거점 사용 가능 계산(서버와 같은 규칙) |
| `TerritoryManager` (신규) | 바닥 오버레이(10×10 텍스처)·전선 빛 띠·깃발 오브젝트(깃대·깃발·바닥 원·게이지 원)·영토 알림. F 점령 입력(`CS_CAPTURE`)과 F 대상 선택("범위 안 가장 가까운 하나", 18.3)은 `ContainerManager`가 한다 |
| `PartyManager` + 파티 패널(P) | 파티 상태, 초대 창, 우클릭 메뉴, 파티원 HUD, 화살표 |
| 부활 대기 화면 (`GameHUD.DrawRespawnPanel`, 결과창 대체) | 18.4. 전체 맵을 자동으로 열고 초록 거점을 클릭해 고른다 |
| `Projectile` | 충돌 대상 = 적 진영 목록만 |
| `ContainerManager` | 에어드랍 월드 안 예고 표시(18.8) |
| `CoverManager` | 파괴 가능 엄폐물 색을 갈색 계열로(18.10) |
| `CameraRig` | 관전 대상 추적(`GameController.UpdateSpectate`가 대상을 바꿈) |
| 전체 맵 | 18.11 |
| 조작 | P 파티 패널, 우클릭 플레이어 메뉴, 사망 중 ←/→ 관전 대상. 하단 조작 안내에 P·우클릭 추가 |

### 18.16 더미 클라이언트 (변경)

- **역할 변경**: 스트레스 도구에서 **상시 채우기 인원**으로. 진영마다 총인원 100을 유지한다(18.10의 조절 규칙). 실행 시 `fill` 모드(기본)와 기존처럼 인원을 직접 정하는 `fixed` 모드(스트레스·테스트용)를 둔다.
- 접속: `CS_ENTER_GAME`에 `dummy_token`과 진영을 싣는다. `SC_TEAM_COUNT`로 진영 총인원을 보고 접속·해제를 정한다.
- 사망: 개인전의 `death_mode`(재접속/퇴장)·`reconnect_delay_ms`는 진영전에서 쓰지 않는다. 죽으면 부활 대기 후 부활하고, `fill` 모드에서 진영이 100을 넘으면 대기 중인 더미부터 끊는다.
- 아군(`Flags` bit1)은 교전 대상에서 제외하고 탄 명중 보고도 하지 않는다.
- 행동: 교전 중이 아니면 가장 가까운 점령 가능 깃발로 이동 → 3m 안에서 `CS_CAPTURE` 유지(시야 안에 적이 보이면 해제하고 교전). 내 진영 구역 게이지가 오르면 일부(`defend_chance` 0.5)는 그 깃발로 수비.
- 부활: 대기 후 가장 앞쪽(상대 본진에 가까운) 사용 가능 거점 선택. 파티 초대는 무시(시간 초과), 관전은 쓰지 않는다.
- 패킷 파싱(`Dummy.cpp`) v8 반영, 대시보드에 진영별 총인원·자기 더미 수·점령 횟수 추가.
- 키 추가: `mode`(fill | fixed), `dummy_token`, `team`(fixed 모드: auto | left | right), `capture`(true), `defend_chance`(0.5).

### 18.17 테스트

Linux 스텁 빌드(`GAME_STUB_NETLIB`) + Node 봇으로 검증한다. 각 테스트는 자기 설정 폴더에서 서버를 띄운 뒤 `node <테스트>.js`(필요하면 `make`로 테스트 BMP 생성). 전체 199개 검사 통과.

| 파일 | 설정 폴더 · 포트 | 내용 |
|---|---|---|
| `v8lib.js` | – | v8 패킷 읽기·쓰기 공용 모듈 |
| `war_test.js` | `test/war` · 10505 (`war_map.bmp`, 짧은 `capture_base_ms`·`respawn_ms`·`isolate_flip_ms`·`spawn_block_ms` 8000) | 인접 조건·백도어 거부, 다인원 속도·인원 차 상한, 수비 되돌림·정지·방치 감소, F 대상(깃발 옆 가방), 고립 카운트다운·취소·넘어감, 부활 거점 차단 3종, 사망 중 패킷 무시, 관전 시야·부활 시 시야 전환, 아군 명중 거부, 점수 |
| `war_test.js win` | `test/war_win` · 10508 (`test_territory`로 승리 직전 영토) | 승리 판정·`SC_WAR_RESULT`·초기화(`SC_WAR_RESET`, 영토·점수 리셋) |
| `party_test.js` | `test/party` · 10506 | 코드 생성·참가·가득 참·없음, 코드 참가와 초대 수락 동시(5명 방지), 진영 정원, 초대·수락·거절·만료, 파티장 위임·추방, 코드 만료, 파티 위치·HP 방송 |
| `fill_test.js` | `test/fill` · 10507 (`team_human_max` 2, `team_hard_max` 3으로 축소) | 더미 토큰(맞음·틀림·없음), 진영 한도(사람·전체), `SC_TEAM_COUNT` |
| 더미 `fill` 모드 확인용 | `test/fill2` · 10509 (한도 5/5) | 아래 더미 하네스와 함께 사용 |
| 기존 `bot_test`·`item_test`·`cover_test`·`obstacle_test`·`wander_bot`·`ws_enter_test` | 기존 폴더 | v8 입장(54B)으로 갱신. `item_test`의 에어드랍 위치 검사는 접전 구역(테스트 스폰 섹터 13,13) 기준 |

- 더미: `server/DummyClient/test/linux_harness.cpp`(+ `test/shim/*.h`)로 Linux에서 더미 로직을 서버와 함께 돌린다. 확인: 점령 진행, 위치 보정 0·킥 0, `fill` 모드에서 사람 입장 후 대기 더미 해제 → 100 복귀.
- 남은 측정: Windows에서 더미 200명(`fill`)으로 BattleContent 틱 시간(`PROFILING`) — 열린 이슈 11의 판단 근거.

### 18.18 설계(v0.16)와 달라진 점

| 항목 | 설계 | 구현 |
|---|---|---|
| 부활 거점 칸 해시 값 | 5 | **8** (깃발 4). 아래 2비트 = 0이라 종류 판정이 빈 칸과 같다 |
| 깃발·거점 위치 전달 | 임포터 `obstacle_map.bytes` 버전 3 | 서버가 입장 시 `SC_WAR_POINTS`(3137)로 보냄. 서버가 대체 생성한 지점도 그대로 전달된다 |
| 클라 구성 | `FlagManager`, `RespawnUI` | 깃발 표시는 `TerritoryManager`, F 점령 입력은 `ContainerManager`, 부활 대기 화면은 `GameHUD`. 영토 상태는 정적 `WarSession` |
| 아군 탄 충돌 | 클라가 진영별 목록으로 나눠 검사 | 원격 캐릭터를 돌며 같은 진영이면 건너뜀(결과 같음) |
| 테스트 모드 스폰 | – | `test_mode`에서 입장·부활은 테스트 섹터. 단, 고른 부활 거점(본진 아님)이 사용 가능하면 그 거점 |
| 테스트 시작 영토 | – | `test_territory`(18.14) |
| `SC_PARTY_INFO` 순서 | 입장 시퀀스 중간 | 시퀀스 끝(`SC_RANKING_TOP3` 뒤) |
| 점령 기여 점수 | 10%마다 +1 | 같음. 부동소수 오차로 9.99%가 되지 않게 0.01 여유를 두고 센다 |

---

## 19. v0.18 변경 (구현)

> 2026-11-12 요구사항 두 묶음(검수 결정 19.17)을 구현한 장이다. 이 장과 3~18장이 충돌하면 이 장을 따른다. 프로토콜 **v9**.
> 코드 주석의 `19.x` 번호는 이 장의 절 번호다.

#### 19.1 맵 7열 × 5행 · 중립

| 항목 | 값 |
|---|---|
| 월드 | 가로 1050 × 세로 750m (섹터 50m 21 × 15, 구역 150m 7 × 5 = 35). 이동 범위 x 2~1048, z 2~748 |
| 구역 인덱스 | `r = cy × 7 + cx`. 화면 번호 1~35 (왼쪽 위 1, 행 단위). 섹터 표기 A~U, 1~15 |
| 본진 | 0열(블루) · 6열(레드). 깃발 25개(본진 제외) |
| 시작 영토 | 0~2열 블루, **3열 중립**(회색), 4~6열 레드 |
| 중립 | 어느 진영 영토도 아니다(연결·고립 계산 제외). 맞닿은 진영이면 누구나 점령 가능, 점령 시간은 같다. 게이지는 먼저 올린 진영 쪽으로 차고, 상대가 더 많이 서 있으면 0까지 되돌린 뒤 그 진영 쪽으로 찬다. 초기화 때 다시 중립 |
| 맵 파일 | `map/obstacles.bmp` 1050 × 750 (`map/generate_example_map.py`). 깃발 25 · 부활 거점 14(본진 포함), 깃발 주변 반지름 9m 비움, **막다른 주머니 메우기**(2×2 칸 창으로 캐릭터가 바깥과 오갈 수 없는 빈 칸은 낮은 엄폐물로). 해시 `0xDCF00FFC` |
| 클라 맵 데이터 | `obstacle_map.bytes` v3 (`u16 sizeX, sizeZ`). 가져오기(Blockov/Map 도구·빌드)가 씬의 `SectorGrid`를 21 × 15로 맞추고 바닥을 다시 만든다 |
| 패킷 | `SC_TERRITORY.Owner[13]` 크기 그대로: bit r = 레드, bit 56+r = 중립(둘 다 0 = 블루). `SC_CAPTURE_STATE.Flags` bit2 = 게이지가 레드 쪽 |

#### 19.2 승리 조건

- 상대 본진 옆 열(블루는 5열, 레드는 1열)의 구역을 **하나라도** 소유하면 즉시 승리 → 결과 15초 → 초기화.

#### 19.3 영역 점령 (F 없음)

- 깃발 반지름 `capture_range` **6m** 안에 살아 있는(빈사 아님) 플레이어가 서 있으면 참여(이동·사격·붕대 중에도). `CS_CAPTURE`는 쓰지 않는다(받으면 무시).
- `SC_CAPTURE_STATE.Holders`: 상위 4비트 = 게이지 진영 쪽 영역 안 인원, 하위 4비트 = 반대쪽. 인원 차·속도·방치 감소·인접 조건·부활 차단 규칙은 18.3 그대로.
- 클라: 깃발 바닥 원 지름 12m(누군가 서 있으면 진하게), 영역 안이면 깃발 위 게이지 + "점령 중 / 방어 중 / 점령 불가" + 아군·적 인원.

#### 19.4 무작위 관전

- 사망했을 때 살아 있는 파티원이 없으면 **교전 중인 무작위 플레이어**(최근 5초 안에 쏘거나 맞음, 진영 무관)를 자동 관전. 없으면 살아 있는 아무나, 그것도 없으면 사망 지점.
- 관전 대상이 죽거나 빈사가 되거나 나가면 같은 규칙으로 다음 대상. ←/→(사망 화면 ◀ ▶) = 다음 교전 중 플레이어(`CS_SPECTATE` 0xFFFFFFFF). 파티원이 살아 있으면 18.4처럼 파티원 관전.

#### 19.5 가방 · 에어드랍

| 항목 | 규칙 |
|---|---|
| 가방 생성 | 특수 무기가 없고 붕대가 0이면 만들지 않는다 |
| 가방 수명 | `bag_lifetime_ms` 30초 → **15초**. 비면 즉시 제거 |
| 에어드랍 | 특수 무기를 가져가도 붕대가 남으면 유지, 모두 비면 제거 |

#### 19.6 획득 · 타이틀 조작법

- 루팅 창 **[모두 갖기]** = `CS_TAKE_ITEM` Item 4 (특수 무기 + 붕대). 특수 무기를 얻으면 1번(특수 무기)으로 바로 장착.
- 타이틀 첫 화면에 조작법 표, 버튼에 마우스를 올리면 설명 툴팁.

#### 19.7 HTTPS (도메인 + Caddy)

- `deploy/Caddyfile`: `{$BLOCKOV_DOMAIN}` → `reverse_proxy 127.0.0.1:8090`. Caddy가 Let's Encrypt 인증서를 자동 발급·갱신한다. 웹소켓(`/ws`)도 그대로 중계.
- 실행: `start_server.bat https` (도메인 = `deploy/domain.txt` 첫 줄 또는 환경변수 `BLOCKOV_DOMAIN`, `caddy.exe`는 `deploy/` 또는 PATH). 이때 `serve_webgl.js`는 `SERVE_HOST=127.0.0.1`(Caddy만 접속) + `TRUST_PROXY=1`(루프백에서 온 연결은 Caddy의 `X-Forwarded-For` 마지막 값을 실제 IP로 → 게이트웨이 IP당 8 제한이 그대로 동작).
- 준비: 도메인 A 레코드 → 공인 IP, 공유기 TCP **80·443** → 이 PC, 방화벽 허용. 8090은 외부에 열지 않아도 된다. 클라는 https 페이지면 `wss://<도메인>/ws`로 자동 접속(코드 변경 없음). 에디터·더미·게임 서버(TCP 10301)는 그대로.
- 영향: 브라우저가 https 페이지에서 ws(평문) 접속을 막으므로 HTTPS로 바꾸면 페이지·웹소켓이 함께 바뀌어야 한다(위 구성이 그렇게 한다). 지연은 TLS 핸드셰이크 1번 외에 차이 없음.

#### 19.8 스태미나

| 항목 | 값 (서버 `stamina_*`, 클라 `GameSession` 같은 값) |
|---|---|
| 최대 | 100 |
| 달리기 | 초당 20 |
| 구르기 | 1회 30, 30 이상일 때만 (**쿨타임 없음**) |
| 회복 | 쓰지 않은 지 0.8초 뒤 초당 25 |
| 바닥 | 0이 되면 20 찰 때까지 달리기 불가 |
| 서버 검증 | 서버도 같은 값을 계산. 지연 여유로 -15까지 허용, 바닥난 동안 이동 예산은 걷기 속도. 스태미나 부족 구르기는 거부(`VIOL_ROLL_STAMINA`, 여유 8) |
| 화면 | 내 캐릭터 오른쪽 아래 원형 게이지(가득 차면 숨김, 30 아래 주황, 바닥나면 빨강, 30 위치 흰 점) |

- 실제 달리기 배율은 `sprint_multiplier` **1.2**(14.4 m/s). 4장 표의 1.5는 이전 값.

#### 19.9 시작 로고 · WebGL 템플릿

- 빌드(`BlockovBuild.ApplyPlayerSettings`)가 스플래시 화면을 끄고 WebGL 템플릿을 `PROJECT:Blockov`(`Assets/WebGLTemplates/Blockov`)로 맞춘다. 템플릿: 창 전체 캔버스, 노란 제목 + 진행 막대(Unity 로고·푸터 없음).

#### 19.10 모바일 (가로 · 트윈 스틱)

- 모바일 브라우저 접속 허용. **가로 화면에서만**: 세로이면 페이지가 게임 위에 휴대폰 회전 그림 + "휴대폰을 가로로 돌려 주세요"를 덮는다(CSS `orientation: portrait`). 첫 터치에 전체 화면 + 가로 고정을 시도(지원 브라우저만).
- `TouchControls`(모바일이거나 터치가 한 번이라도 있으면 켜짐): 화면 왼쪽 절반 = 누른 곳이 중심인 이동 스틱(끝까지 밀면 달리기), 오른쪽 절반 = 조준 스틱(35% 넘게 밀면 그 방향으로 사격), 오른쪽 버튼 구르기 · F(누르고 있기) · 1 · 2 · 3(붕대) · 지도. 터치가 켜지면 키보드 조작 안내 패널은 숨긴다. 전체 맵·사망 화면 버튼은 탭으로 누른다.

#### 19.11 타이틀 흐름 · 로비

```mermaid
flowchart LR
    T[조작법 + 이름] --> S[솔로] --> TS1[진영 선택<br/>진영 인원 표시] --> G[입장]
    T --> P[파티] --> PC[파티 만들기<br/>4칸 + 초대 코드 + 봇 추가] --> ST[파티장 시작] --> TS2[진영 선택] --> G
    P --> PJ[코드로 참가] --> W[파티장 시작 대기] --> G
```

- 타이틀 씬이 열리면 먼저 접속만 해 둔다(`NetworkManager.ConnectTitle`, 상태 `Title`). 접속 직후 `CS_TEAM_COUNT_REQ`를 보내므로 서버는 이 연결을 입장 대기 시간 대신 하트비트 시간으로 유지한다.
- 진영 선택 화면을 열 때 `CS_TEAM_COUNT_REQ` → `SC_TEAM_COUNT`(사람+더미, 방 0의 예약 포함)를 1번 표시(원자성·갱신 없음).
- 솔로 = `CS_ENTER_GAME`(PartyMode 0). 사람의 입장 패킷 파티 모드·코드는 무시(파티는 로비로만).
- 로비(EntryContent): `CS_LOBBY_CREATE`(코드 6자 발급, 0번 칸 파티장) / `CS_LOBBY_JOIN`(코드) / `CS_LOBBY_KICK`·`CS_LOBBY_BOT`(파티장만) / `CS_LOBBY_LEAVE` → 변경마다 `SC_LOBBY_INFO`(4칸: 빈칸·사람·봇). 파티장이 나가면 다음 칸의 사람이 파티장, 사람이 없으면 해산.
- `CS_LOBBY_START(Team)`: 고른 진영에 파티 **사람** 전원 자리가 없으면 `LOBBY_RES_TEAM_FULL`(진영 선택으로 돌아감). 있으면 파티장부터 사람 전원 입장(`SC_ENTER_GAME`), 봇 칸 수만큼 더미 연결에 `SC_DUMMY_REQUEST`(코드·진영·수), 시작 뒤 30초 동안 봇 자리 예약. 시작한 파티에 로비 참가 = `LOBBY_RES_STARTED`.

#### 19.12 게임 안 파티

- 게임 안 파티 만들기·초대·추방(`SC_PARTY_RESULT` 4 = 권한 없음), P 패널, 오른쪽 클릭 메뉴 제거. **파티원 목록 HUD(생존·빈사·사망 + 부활 초) · 위치 표시 · 파티원 관전 · [나가기](두 번 눌러 확인)** 는 유지.
- `SC_PARTY_INFO.Alive`: 0 사망 · 1 생존 · 2 빈사. `SC_PARTY_POS` 항목 19B (State 0 생존 1 빈사 2 사망).

#### 19.13 더미

| 항목 | 규칙 |
|---|---|
| 인원 | 진영마다 (사람+더미) `team_capacity` 100을 목표로 채우되 더미는 최대 `fill_max` **185**. 예산이 모자라면 두 진영 총인원이 같아지도록 나눈다(사람 0명이면 92·93) |
| 파티 | 더미의 약 `party_ratio` **60%** 가 2~4명 파티(파티장 더미가 만들고 나머지가 코드로 참가) |
| 따라가기 | 파티원 더미는 파티장 둘레 4m 자기 자리(번호별 각도)로, 파티장 `follow_range` 15m 안을 유지. 교전이 먼저, 파티장이 빈사·사망이면 자유 행동, 부활하면 다시 합류 |
| 빈사 구하기 | 적이 보이지 않으면 `revive_search_range` 40m 안 빈사 아군에게 가서 `CS_REVIVE` 유지. **빈사 1명당 예약한 더미 1명**만(프로세스 공유 표). 빈사 적은 쏘지 않는다(교전으로 보지 않음 → 구하기가 끊기지 않게) |
| 로비 봇 | `SC_DUMMY_REQUEST`를 받으면 새 더미를 그 코드·진영으로 접속(`fill_max` 밖). 원래 파티장이 게임을 떠나면 봇도 나간다 |
| 사망 후 끊기 | 사망할 때 `quit_on_death_chance` **2%** 로 접속을 끊고 `reconnect_delay_ms`(2초) 뒤 다른 이름으로 다시 채운다(파티 더미는 같은 코드) |
| 길찾기 | 깃발마다 거리장(1m 칸 8방향 BFS, 캐릭터 반지름 + 0.15m 여유, 처음 필요할 때 만들어 공유). 깃발 없는 본진은 구역 가운데로 거리장. 움직이는 목표(파티장·빈사 아군)는 목표 둘레 40m 창 국소 BFS(1초 또는 3m 움직이면 다시)(`DummyClient/Nav.h`) |
| 스태미나 | 서버와 같은 규칙으로 달리기·구르기를 아낀다 |

- 실측(Linux 하네스, 실제 맵, 더미 50명 180초): 30초 동안 3m 안에 머문 더미 0, 진영 25:25, 빈사 72 · 구하기 시작 28 · 부활 12, 킥 0. 로비 봇 2명이 560m 밖에서 25초 안에 파티장 5m 안으로 합류(`DummyClient/test/lobby_bot_test.js`).

#### 19.14 피해 숫자

- `SC_DAMAGE` 기준으로 맞은 캐릭터 머리 위에 숫자를 0.9초 동안 떠오르며 흐려지게 표시. 내가 준 피해 노랑 · 빈사 대상 주황 · 내가 받은 피해 빨강.

#### 19.15 빈사

| 항목 | 규칙 |
|---|---|
| 진입 | 체력 0 → 즉시 사망이 아니라 **빈사**(`SC_PLAYER_DOWN`, 3x3). 엎드려 기어가는 자세 |
| 빈사 체력 | `downed_hp` 100, 초당 `downed_decay_per_sec` 6(약 16.7초). 빈사 지속이 `respawn_ms`보다 길면 감소량을 자동으로 늘린다. 적 탄에 맞으면 감소(`SC_DAMAGE.VictimHP` = 빈사 체력). 0이면 사망 |
| 처치 | 처치 점수·처치자 = 빈사로 만든 사람 |
| 부활 | 아군이 `revive_range` 2m 안에서 F 유지 `revive_ms` **5초**(`CS_REVIVE` 1/0 → `SC_REVIVE` 시작·취소·완료). 2.5m(지연 여유 0.5) 밖이면 취소. 한 번에 1명(먼저 시작한 사람). 부활 후 체력 `revive_hp` 30(`SC_HP`) |
| 빈사 중 | 기어가기 2 m/s만. 사격·구르기·붕대·루팅·무기 전환 불가. 점령 인원·관전 대상·교전 판정에서 제외. `SC_CREATE_CHARACTERS` Flags bit2 = 빈사 |
| 부활 타이머 | 빈사가 되는 순간부터 돈다(`SC_PLAYER_DOWN.RespawnAtMs`). 빈사 화면에 빈사 체력 막대 + "사망하면 N초 뒤 부활" |
| 화면 | 빈사 캐릭터 위 주황 빈사 체력 막대(항상), 살리는 중이면 연두 원형 게이지. 2m 안이면 "F 누르고 있기: OOO 살리기" |

#### 19.16 사망 화면

- 사망하면 2초 동안 쓰러지는(넘어진 뒤 가라앉는) 연출.
- 하단 창: 처치자 · 부활까지 초 · 부활 위치 · 관전 대상, 버튼 **◀ [부활 위치 지정] ▶ [타이틀로]**. [부활 위치 지정]은 전체 맵(사망 중에는 위로 작게)을 연다.
- 전체 맵: 내 진영 부활 거점(본진 거점 = "B" 포함)에서 쓸 수 있는 것에 마우스를 올리면 노랗게 강조 + "OO에서 부활", 클릭으로 선택. 쓸 수 없는 거점은 회색(차단 남은 초). 따로 있던 [본진에서 부활] 버튼은 없다. 고르지 않으면 본진 자동.

### 19.17 검수 결과 (2026-11-12 결정)

| # | 항목 | 결정 |
|---|---|---|
| 1 | HTTPS | **도메인 + Caddy** (19.7) |
| 2 | 모바일 조작 | **트윈 스틱** (19.10) |
| 3 | 스태미나 | 제안값, 구르기 쿨타임 폐지, 서버 검증 (19.8) |
| 4 | 빈사 | 부활 5초, 기어가기 2 m/s, 빈사 중 피격, 처치 = 빈사로 만든 사람, 점령·관전·교전 제외, 행동 제한, 부활 체력 30, 부활자 1명 (19.15) |
| 5 | 게임 안 파티 | 생성·초대·추방·P 패널·우클릭 제거, 목록·위치·관전·나가기 유지 (19.12) |
| 6 | 봇 추가 | 체크박스 없이 로비 빈 칸마다 [봇 추가], 더미 프로세스가 새로 접속, 상한 밖, 파티장이 나가면 나감 (19.11, 19.13) |
| 7 | 로비 | EntryContent, 자리 부족 시 시작 거부, 파티장 위임, 내보내기 (19.11) |
| 8 | 더미 수 | 진영 100 목표, 더미 최대 185, 사망 시 2% 끊기 (19.13) |
| 9 | 구하기 몰림 | 예약 1명 (19.13) |
| 10 | 타이틀 분리 | 클라 타이틀은 Unity 씬(메인 스레드), 서버 입장·로비는 EntryContent(전투와 다른 스레드) |

### 19.18 프로토콜 v9 (추가 · 변경)

| 패킷 | 번호 | 내용 |
|---|---|---|
| `CS_REVIVE` | 3019 | UINT32 TargetId, BYTE Begin (7B) |
| `CS_TEAM_COUNT_REQ` | 3020 | 입장 전 (2B) |
| `CS_LOBBY_CREATE` | 3021 | UINT32 Version, WCHAR Name[12] (30B) |
| `CS_LOBBY_JOIN` | 3022 | UINT32 Version, WCHAR Name[12], char Code[6] (36B) |
| `CS_LOBBY_KICK` | 3023 | BYTE Slot (3B) |
| `CS_LOBBY_BOT` | 3024 | BYTE Slot, BYTE Add (4B) |
| `CS_LOBBY_START` | 3025 | BYTE Team (3B) |
| `CS_LOBBY_LEAVE` | 3026 | (2B) |
| `SC_PLAYER_DOWN` | 3138 | UINT32 VictimId, AttackerId, WORD DownedHp, UINT32 RespawnAtMs, WORD DecayPerSec×100 (18B) |
| `SC_REVIVE` | 3139 | UINT32 TargetId, ReviverId, BYTE State(0 취소 1 시작 2 완료), UINT32 EndMs (15B) |
| `SC_LOBBY_INFO` | 3140 | char Code[6], BYTE LeaderSlot, MySlot, {BYTE Kind, WCHAR Name[12]}[4] (110B) |
| `SC_LOBBY_RESULT` | 3141 | BYTE Code: 0 OK 1 없음 2 가득 참 3 권한 없음 4 진영 자리 부족 5 내보내짐 6 버전 7 이미 시작 (3B) |
| `SC_DUMMY_REQUEST` | 3142 | 더미 연결에만: char Code[6], BYTE Team, BYTE Count (10B) |
| 변경 | | `CS_TAKE_ITEM` Item 4 = 모두, `CS_SPECTATE` 0xFFFFFFFF = 다음 교전 중, `CS_CAPTURE` 무시, `SC_TERRITORY` 중립 비트, `SC_CAPTURE_STATE.Flags` bit2, `SC_CREATE_CHARACTERS` Flags bit2 빈사, `SC_PARTY_POS` 19B, `SC_PARTY_INFO.Alive` 0/1/2, `SC_DAMAGE.VictimHP` 빈사면 빈사 체력 |

### 19.19 설정 · 테스트

- 서버 `game_config.txt` 추가: `stamina_max/sprint_per_sec/roll/regen_delay_ms/regen_per_sec/resume`, `downed_hp`, `downed_decay_per_sec`, `downed_speed`, `revive_ms`, `revive_range`, `revive_hp`. 변경: `capture_range` 6, `bag_lifetime_ms` 15000. 삭제: `roll_cooldown_ms`. `test_territory`는 35글자(L·R·N).
- 더미 `dummy_config.txt` 추가: `fill_max`, `party_ratio`, `follow_range`, `revive_search_range`, `quit_on_death_chance`, `stamina_*`, `revive_ms`. 대시보드 `[v9]` 줄(파티 더미·로비 봇·빈사·구하기·끊기).
- 테스트(Node, Linux 스텁 서버): `war` 33 · `war_win` 7 · `party`(로비) 28 · `fill` 9 · `downed`(포트 10510) 18 · `run` 34 · `item` 56 · `cover` 24 · `spawn` 15 · `obs` 8 항목 모두 통과. 더미: `DummyClient/test/lobby_bot_test.js`(서버 + 더미 실행 중).

---

## 20. v0.19 변경 (구현)

> 2026-11-13 요구사항(검수 결정 20.12)을 구현한 장이다. 이 장과 3~19장이 충돌하면 이 장을 따른다. 프로토콜 **v10**.
> 코드 주석의 `20.x` 번호는 이 장의 절 번호다. 다양한 지형(언덕·강·다리)은 다음 묶음(20.13).

#### 20.1 이동 · 구르기 · 제거된 것

| 항목 | 값 |
|---|---|
| 걷기 | `move_speed` **9** (12 → 9). 빈사 기어가기 1.6 |
| 달리기 | 없음 (`sprint_multiplier` 1.0, `stamina_sprint_per_sec` 0). Shift·터치 끝까지 밀기 무시 |
| 구르기 | 거리 **7.2m 고정**(`roll_distance`, 이동속도·민병대와 무관), 0.4초 (v0.24.2: 6m·0.25초 → 팡팡 영상 기준) |
| 구르기 게이지 | 스태미나 200 = 단추 2칸. 1회 100, 한 칸 3초에 회복(`stamina_regen_per_sec` 33.34, 지연 0). 내 체력 바 아래 단추 2개: 차는 중 회색 작은 점, 다 차면 초록 + 퍼지는 고리. 원형 게이지 폐지 |
| 붕대 | `bandage_ms` **3000** |
| 가방 · 에어드랍 | 없음 (`bag_lifetime_ms` 0, `airdrop_interval_ms` 0). 코드·패킷은 남아 있고 설정으로 끈다 |
| 타이틀 툴팁 | `GUI.tooltip` 대신 이번 Repaint에서 마우스가 올라간 버튼의 설명만 표시 (버튼이 사라지면 함께 사라짐) |

#### 20.2 탄창 · 재장전 (내구도 폐지)

| 무기 | 탄창 | 재장전 | 이동속도 | 비고 |
|---|---|---|---|---|
| 1 권총 | 5 | 2초 | +10% | 기본 무기 |
| 2 샷건 | 2 | 1.5초 | 0 | |
| 3 저격총 | 1 | 4초 | −15% | |
| 4 기관총 | 50 | 10초 | −20% | 피해 7, 100ms, 탄속 200, 사거리 25, 흔들림 ±5°, **예열 1초** |
| 5 소총 | 10 | 4초 | −5% | 피해 10, 200ms, 탄속 200, 사거리 25, 흔들림 ±2° |

- 예비 탄 무한. R = 재장전, 탄을 다 쓰면 자동. 무기를 바꾸면 재장전 취소(남은 탄은 무기마다 유지). 부활·진열대에서 무기를 얻으면 가득.
- `weapons.txt` 17열: `… jitterDeg durability slot movePct spinUpMs` (durability는 0 = 쓰지 않음). `SC_WEAPON_DEFS` 항목 42B(+ float MoveMult, WORD SpinUpMs).
- **클라 예측**: 클라는 쏘면 바로 탄을 줄이고, R·탄 소진 때 바로 재장전 막대를 시작하며 `CS_RELOAD`를 보낸다. 서버는 같은 규칙으로 따로 센다(재장전 끝 = 받은 시각 + 장전 시간 − 150ms 여유). 탄 없음·재장전 중·예열 덜 됨으로 발사를 버릴 때만 `SC_AMMO{무기, 탄, 재장전 끝 시각}`로 보정(위반으로 세지 않음).
- 기관총 예열: 왼쪽 버튼을 누르면 `CS_SPIN 1` → 1초 뒤부터 연사. 떼기·재장전·무기 전환·구르기·빈사면 `CS_SPIN 0`(서버도 멈춤). 3x3에 `SC_SPIN`: 예열 '위잉'(1초) → 회전 반복음, 멈추면 1초 감속음.
- 화면: 재장전 중 화면 가운데 아래 막대 + 남은 초, 재장전 소리. 무기 슬롯 위 `탄/탄창`(0이면 빨강), 들고 있는 무기 옆 `재장전 R`.

#### 20.3 무기 이동속도 · 본진 진열대

- 이동 속도 = `move_speed` × 들고 있는 무기 배율 × 민병대. 서버는 지연 여유로 민병대를 400ms 전 값으로 보고, 배율이 갑자기 줄면(전환·민병대 끝) 600ms 동안 이전 값을 허용.
- **진열대**(테스트용, 나중에 상점): 우리 본진 부활 거점마다 특수 무기 전 종류를 1.6m 간격으로 늘어놓는다. 2.5m 안에서 F → `CS_TAKE_RACK{무기}`(서버는 본진 거점 `rack_range` 9m 안이면 허용, 무한) → 슬롯 1 교체·바로 장착·탄창 가득. 더미는 본진에서 태어나면 무작위로 하나 가져간다.

#### 20.4 점령 · 영역 회복

- 점령 원 반지름 `capture_range` **20m**. 단계: 상대 소유 → **중립** → 내 소유 (`capture_via_neutral` true), 단계마다 `capture_base_ms` **30초**, 인원 배율 없음(`capture_extra_mult` 0, 인원 차의 부호만 본다). 방치 감소·인접 조건·수비·부활 차단은 그대로. 고립 영토는 30초 뒤 **중립**이 된다.
- 영역 회복: 우리 소유 깃발의 점령 원 안 또는 우리 본진 열에서 1초 머무를 때마다 체력 +`zone_heal_per_sec`(2) (`SC_HP`). 회복 수치는 초록 `+2`.

#### 20.5 민병대 (본진 열)

- 우리 본진 열에 **들어갈 때마다**(스폰·부활·초기화 포함) 이동속도 +200%에서 10초 동안 0으로 줄어든다(`militia_ms`, `militia_bonus`).
- 끝: 피격, 사격, 우리 영토가 아닌 구역. 서버가 `SC_MILITIA{id, 시작 시각 | 0}`을 3x3에 보낸다. 클라는 쏘는 순간 스스로 끝낸다(예측).
- 연출: 발밑 하늘색 원판 + 도는 조각 3개, 효과가 줄면 작아진다.

#### 20.6 빈사 · 파티

- 살리는 중에는 빈사 체력이 시간으로 줄지 않는다(적 탄에는 줄어든다).
- 적의 빈사 체력 막대는 마우스를 올렸을 때만, 아군은 항상. 파티원 체력 막대는 항상.
- 파티는 입장·본진 부활·전쟁 초기화 때 같은 본진 거점에 모인다(`party_spawn_radius` 3m). 전방 거점을 고르면 고른 대로.

#### 20.7 결과창 통계

- 전쟁이 끝나면 `SC_WAR_STATS`를 플레이어마다: 진영별 킬 합·점령 횟수(중립화 포함), 진영별 **가한 피해량 상위 5명**(이름·킬·점령 기여·피해), 내 기록.
- 피해량 = 적 체력에 실제로 들어간 양(남은 체력까지만). **빈사 체력에 준 피해는 제외**. 점령 기여 = 점령 단계가 완료되는 순간 점령 원 안에 있었던 횟수.

#### 20.8 더미

| 항목 | 규칙 |
|---|---|
| 인식 | 바라보는 방향 앞 `view_cone_deg` 160° + `engage_range` + 벽에 가리지 않음 |
| 타게팅 유지 | 잡은 대상은 인식 거리를 벗어날 때까지 유지(벽 뒤로 가도 바라보며 따라감, 사격은 시야선이 열릴 때만). 대상이 빈사가 되면 다시 고른다: 빈사 아닌 적 우선, 없으면 빈사 적 |
| 빈사 적 | 쏜다(빈사 아닌 적 우선). 살리는 중이면 빈사 적 때문에 멈추지 않는다 |
| 회전 | 임계 감쇠 스프링(천천히 시작해 빨라졌다 멈춤, 등속 아님). 정착 시간 0.15~0.4초(약함 0→1). 대상 없이 맞으면 공격 방향으로 0.2~0.5초. 거의 바라볼 때(12° 이내)만 사격 |
| 분산 | 더미마다 선호 교전 거리가 다르고, 6m 안 아군에게서 떨어진다 |
| 파티 | 파티장 `follow_range` **60m** 안에서는 자유 행동, 벗어나면 그 60% 안으로 돌아올 때까지 따라간다 |
| 무기 | 탄창·재장전·기관총 예열을 서버와 같은 규칙으로 지키고, 본진 진열대 무기를 쓴다 |

#### 20.9 진영 이름 · 색

- 블루팀/레드팀 → **A팀/B팀**(L/R). 색은 나를 기준: 우리 진영 파랑, 상대 진영 빨강, 중립 회색(캐릭터·영토 지도·상단 막대·결과창). 파티원은 몸이 진영색, 이름만 초록.

#### 20.10 화면 · 연출

- **십자선**: 마우스 커서 대신. 보이는 적 위에 올리면 0.6초 동안 좁혀지고(빨강), 쏠 때마다 벌어졌다 모인다(보이기만, 실제 조준은 흔들리지 않음). 모바일은 다음에.
- **조준선**: 기본으로 끔(`LocalPlayerController.AimLineAccessory`, 나중에 악세서리).
- **카메라** 20% 가깝게(보이는 반경 25 → 20). 섹터 크기는 그대로.
- 총구 화염(시야 밖에서도 보임), 탄은 짧고 약간 두꺼운 궤적(1.6m), 벽·엄폐물에 막히면 불꽃.
- **시야(안개, 클라 전용)**: 주변 20m 원(360°) + 조준 방향 앞 150° · 100m (2026-11-19 변경, 이전 6m · 160° · 무제한. 서버가 보내는 범위는 아직 3x3 섹터라 그 밖의 캐릭터는 오지 않는다 → v11에서 넓힘). 벽·멀쩡한 파괴 가능 엄폐물이 가린다(낮은 엄폐물은 안 가림). 시야 밖은 어둡게 덮고 적·아군 캐릭터와 탄을 숨긴다. 파티원은 항상 보이고 파티원 주변 20m를 공유. 발소리는 시야 밖에서도 들린다. 관전 중에는 관전 대상의 시야.
- 효과음 추가(`Tools/make_sfx.py`): 재장전, 기관총 예열·회전·감속, 기관총·소총 발사, 발소리, 진열대.

#### 20.11 맵 표시 · 깃발 위치

- 깃발은 구역 중심에서 반지름 섹터의 2/5(20m) 원 안 무작위 위치(맵 생성 때, `generate_example_map.py`). 맵을 다시 만들면 해시가 바뀌므로 Unity Import 후 WebGL 재빌드.
- 전체 지도: 깃발 아이콘(깃대 + 진영색 깃발), 점령 중이면 큰 게이지 고리 + 퍼센트. 부활 거점 표시를 키우고 마우스를 올리면 강조(사망 중에는 클릭으로 선택).

#### 20.12 검수 결과 (2026-11-13 결정)

| # | 항목 | 결정 |
|---|---|---|
| 1 | 빈사 적 공격 vs 타게팅 유지 | 대상이 빈사가 되면 다시 고른다(빈사 아닌 적 우선) |
| 2 | 빈사 적 공격 vs 구하기 | 살리는 중이면 빈사 적 때문에 멈추지 않음 |
| 3 | 적 빨강 | 나 기준 색(아군 파랑·적 빨강·중립 회색) |
| 4 | 파티 스폰 | 같은 본진 거점, 더미 파티원은 파티장 60m 안 자유 |
| 5 | 섹터 크기 | 바꾸지 않음 (카메라만 20% 가깝게) |
| 6 | 이동 | 걷기 9, 구르기 6m |
| 7~9 | 십자선·빈사 체력바·살리는 중 감소 | 보이기만·적은 마우스 올릴 때·감소 멈춤 |
| 10 | 점령 | 20m, 인원 배율 없음, 단계 30초 |
| 11 | 구르기 게이지 | 체력 바 아래 단추 2개, 한 칸 3초 |
| 12 | 탄 수 | 서버 관리 + 클라 예측 (20.2) |
| 16 | 시야 | 총구 화염 보임, 발소리, 아군도 숨김, 파티원 6m 공유 |
| 18 | 민병대 | 피격·사격·우리 영토 밖이면 끝, 본진 열에 들어갈 때마다 |
| 20 | 영역 회복 | 우리 깃발 점령 원·본진 열, 초당 2 |
| 22 | 결과창 | 빈사 피해 제외, 진영당 상위 5명 |

#### 20.13 프로토콜 v10 · 설정 · 테스트

| 패킷 | 번호 | 내용 |
|---|---|---|
| `CS_RELOAD` | 3027 | BYTE WeaponId (3B) |
| `CS_SPIN` | 3028 | BYTE On (3B) |
| `CS_TAKE_RACK` | 3029 | BYTE WeaponId (3B) |
| `SC_AMMO` | 3143 | BYTE WeaponId, WORD Ammo, UINT32 ReloadEndMs (9B) |
| `SC_SPIN` | 3144 | UINT32 PlayerId, BYTE On (7B) |
| `SC_MILITIA` | 3145 | UINT32 PlayerId, UINT32 StartMs (10B) |
| `SC_WAR_STATS` | 3146 | UINT32 Kills[2], Captures[2], BYTE N[2], {WCHAR Name[12], WORD Kills, WORD Caps, UINT32 Damage}[N0+N1], WORD MyKills, MyCaps, UINT32 MyDamage (최대 348B) |
| 변경 | | `SC_WEAPON_DEFS` 항목 42B (최대 12개/패킷) |

- `game_config.txt` 추가: `roll_distance`(0 = 이전 규칙), `capture_via_neutral`(false = 이전 규칙), `militia_ms`, `militia_bonus`, `zone_heal_per_sec`, `rack_range`, `party_spawn_radius`. 이전 테스트 설정은 새 키가 없어 이전 규칙 그대로 돈다.
- `dummy_config.txt` 추가: `roll_distance`, `view_cone_deg`. 변경: `follow_range` 60, `capture_range` 20, `stamina_*`, `sprint_chance` 0.
- 테스트: 기존 10묶음 + `v10`(포트 10512: 42B 무기표, 탄창 거부·SC_AMMO, 재장전, 진열대 거리, 무기 이동속도) 모두 통과(Linux 스텁). 더미 하네스 40명 80초: 킥 0.
- 다음 묶음(지형): BMP에 언덕(벽 판정·시야 차단)·강(낮은 엄폐물 판정: 이동만 막음)·다리(빈 칸) 색 추가 → 임포터가 언덕 윗면·절벽, 물면·강가, 다리 메시를 생성(에셋 없이 노이즈 텍스처 합성).

#### 20.14 v10.1 수정 (2026-11-13 오후)

| 항목 | 내용 |
|---|---|
| 전체 지도 | 부활 위치를 고를 수 있을 때(사망 중)만 연다. 살아 있는 동안 M은 무시 |
| 시야 경계 | 안개 고리 5겹(0.9m 간격, 겹당 불투명도 0.18)으로 경계가 번지게. 적 판정은 몸 중심 + 양옆 ±0.45m 시야선 중 하나라도 열리면 보임 |
| 붕대 | **원인**: 영역 회복(+2)도 `SC_HP`로 와서 클라가 붕대 완료로 보고 게이지를 끄는데 서버는 계속 감아 완료했다. 클라는 붕대 시간이 거의 끝났을 때(−0.4초)만 완료로 본다. 진열대에서 다른 무기를 집으면 클라도 붕대를 취소(서버와 같음) |
| 진열대 보급 | F로 무기를 집을 때마다 붕대를 최대(5)로 채운다. 같은 무기면 탄창·붕대만 채운다(붕대·재장전 취소 없음). 서버 `rack_range` 12m |
| 기관총 소리 | 예열·회전 소리는 내 것만 (`SC_SPIN`은 받고 무시) |
| 더미 기관총 | **원인**: 구르면 서버가 회전을 멈추는데 더미는 회전 중으로 알고 쏘다가 계속 거부됨. 구르기·`SC_AMMO` 때 회전 상태를 끄고 다시 예열한다. 대상이 있는 동안은 누르고 있는 것처럼 회전 유지 |
| 더미 진열대 | 스폰 0.15~0.5초 뒤(무기표를 받은 뒤) 가져간다(전에는 0.6~1.5초라 거점에서 걸어 나가 거부되는 경우가 많았음). 하네스 40명 → 40명 획득. 대시보드 `[v10] 진열대 무기 · 탄 보정` |
| 더미 난이도 | 진영마다 낮음 50% · 보통 30% · 높음 20%(약함 = weakness_max · 가운데 · weakness_min, ±0.05). 들어가는 더미에게 가장 모자란 난이도를 준다. 인원 초과로 빠지는 더미는 고르지 않는다(무작위) |
| 숨은 키 | Ctrl+O 안개 끄기/켜기, Ctrl+[ / Ctrl+] 줌, Ctrl+P 카메라 기본값(줌 20, 내 위치). 화면 안내 없음 |
| 초기화 때 튕김 | **원인(추정)**: 사람 플레이어가 초기화 7초 뒤 이동 속도 위반 10회로 킥(로그 `kick … CHEAT_SUSPECT move:speed`). 초기화 때 캐릭터 수백 개를 한꺼번에 만들며 프레임이 끊기면 `Time.time`이 실제 시간보다 늦어지는데, 클라의 민병대 속도가 `Time.time` 기준이라 서버보다 빨라졌다. 이동 속도용 민병대는 서버 시각(`EstServerNow`) 기준으로 바꾸고, 서버 여유를 700ms 전 값 · 배율 감소 후 1초로 늘렸다. 킥 로그에 마지막 위반 값·한도·배율·민병대·무기를 남긴다 |
| 다음 맵 | 맵을 바꿀 때 섹터 크기를 20% 줄인다(50m → 40m) |

#### 20.15 v10.2 수정 (2026-11-13)

| 항목 | 내용 |
|---|---|
| 구르기 · 재장전 | 구르면 재장전이 끊긴다(서버 `HandleRoll`·클라 `StartRoll`·더미 모두). 구르는 동안 R은 무시. 다시 R(또는 탄 0에서 사격)로 처음부터 |
| 전체 지도 | 20.14를 되돌림: 살아 있을 때도 M(터치 지도 버튼)으로 연다. 사망 중 [부활 위치 지정]은 그대로. 조작 안내 `지도(사망)` → `지도` |
| 숨은 키 | Ctrl → **Alt**: Alt+O 안개, Alt+[ / Alt+] 줌, Alt+P 카메라 기본값 |
| 점령 게이지 색 | 진영 소유 구역이 중립으로 넘어가는 단계(소유 → 중립)의 게이지(바닥 원·HUD 고리·지도 고리)는 **중립색**. 중립 → 소유 단계는 게이지 진영색 그대로 (`WarSession.GaugeColor`) |

---

## 21. v0.20 변경 (구현): 섹터 40m · 다양한 지형

> 프로토콜은 v10 그대로(패킷 변경 없음). 맵 해시가 바뀌므로 서버·클라는 같은 `map/obstacles.bmp`로 함께 갱신해야 한다.

### 21.1 섹터 40m
| 항목 | v0.19 | v0.20 |
|---|---|---|
| 섹터 | 50m × 21 × 15 | **40m** × 21 × 15 |
| 월드 | 1050 × 750m | **840 × 600m** |
| 구역 | 150m (섹터 3×3), 7열 × 5행 | **120m** (섹터 3×3), 7열 × 5행 그대로 |
| 깃발 무작위 반지름 | 20m (섹터의 2/5) | 16m (섹터의 2/5). 점령 원 `capture_range` 20m는 그대로 |
| 부활 거점 치우침 | 본진 쪽 30m | 24m |
| 시야 보장 거리 | 50m (섹터 × `view_sector_radius` 1) | 40m. 무기 사거리는 이 값 이하(최대 40m, 저격총·테스트 무기표 45 → 40) |
- 상수: 서버·더미 `ObstacleMap.h`의 `MapConst`(`SectorSize` 40, `WorldCellsX/Y` 840/600), 클라 `SectorGrid.DefaultSectorSize` 40, `WarSession.RegionSize` = 섹터 × 3.
- 임포터가 씬 `SectorGrid`·바닥·바깥 경계벽(`Boundary/Wall_*`)을 새 크기로 다시 만든다.
- 테스트: 좌표를 새 구역·섹터에 맞게 옮겼다(`war` −120/−90, `cover`·`obs` −105, 섹터 계산 `/40`, 해시 루프 840 × 600). 테스트 맵 BMP(`war_map`·`cover_map`·`test_map`)도 다시 생성.

### 21.2 지형 (BMP 색 · 판정)
| 지형 | BMP 색 (판정 범위) | 판정 | 화면 |
|---|---|---|---|
| 언덕 | 갈색 (120,80,40) — R 100~140 · G 60~100 · B 20~60 | **벽** (이동·총알·시야 차단) | 높이 3.2m, 풀·흙 윗면 + 지층 무늬 절벽 |
| 강 | 파랑 (40,150,220) — R ≤100 · G 120~200 · B ≥180 | **낮은 엄폐물** (이동만 차단, 총알·시야 통과) | 바닥 높이의 물면(잔물결), 둘레 1칸 강가(모래) |
| 다리 | 황토 (200,160,100) — R 170~230 · G 130~190 · B 70~130 | **빈 칸** | 나무 상판 + 강과 맞닿은 변에 난간(0.75m, 보기만) |
- 판정 순서: 파괴 가능(빨강) → 깃발(파랑) → 부활 거점(초록) → **지형** → 밝기. 해시는 판정 값(벽 2 · 낮은 엄폐물 1 · 빈 칸 0)으로 계산하므로 지형 종류는 해시에 들어가지 않는다.
- 서버 `ObstacleMap::TerrainOf`, 클라 `ObstacleMapImporter.TerrainOf`가 같은 범위를 쓴다. 더미는 서버 `ObstacleMap`을 함께 컴파일하므로 언덕·강을 벽·낮은 엄폐물로 보고 길을 찾는다.
- 런타임 `obstacle_map.bytes` v4: 끝에 지형 사각형 `i32 n {u8 kind, u16 x,z,w,h}[n]` 추가(미니맵에 언덕·강·다리 색).
- 임포터: 지형 메시는 기존 청크 메시의 서브메시 2~6(언덕 윗면·절벽·물면·강가·다리). 머티리얼·텍스처는 `Assets/Materials/Arena/Terrain/`에 노이즈를 합성해 처음 한 번 만든다(`TerrainMaterials`, 지우면 다시 생성).

### 21.3 예시 맵 (`map/generate_example_map.py`)
- 8비트 팔레트 BMP(팔레트 18색: 15 언덕 · 16 강 · 17 다리 추가). 그림판으로 고칠 때는 24비트로 저장.
- 강 2줄: 가운데 열 양옆(x ≈ 310~350, 거울 490~530)을 남북으로 굽이침, 폭 8~12m. 다리는 약 75m마다(65~85m) 폭 6m, 좌우 같은 높이. 다리 앞뒤 6m와 지형 둘레 1m는 엄폐물을 비운다.
- 언덕: 왼쪽 반에 반지름 10~20m의 울퉁불퉁한 언덕 5개(강에서 18m, 서로 20m 이상), 오른쪽은 거울 → 좌우 대칭. 본진 열(양 끝 120m)에는 지형 없음.
- 깃발은 둘레 12m에 지형이 없는 자리, 부활 거점은 둘레 4m에 지형이 없는 자리. 파괴 가능 엄폐물 기본 670개(넓이 비례).
- 결과(seed 20260930): 언덕 10개 10192칸, 강 11046칸, 다리 16개 970칸, 깃발 25 · 부활 거점 14, 해시 **0xC2C4F118**.

### 21.4 검증
- Linux 스텁 서버: 테스트 11묶음(`war`·`war_win`·`party`·`fill`·`downed`·`run`·`item`·`cover`·`spawn`·`obs`·`v10`) 모두 통과.
- 더미 하네스 40명 100초(새 맵): 킥 0, 갇힘 0, 진열대 40/40.
- 클라 해시: 임포터와 같은 규칙의 파이썬 재현으로 0xC2C4F118 확인. Unity 빌드·실제 화면은 사용자 확인 필요.

## 22. v0.21 변경 (구현): v11 섬 맵 · 거점 연결표 영토

> 프로토콜 **v11**(패킷 형식은 v10과 같음. 맵·영토 의미가 바뀌어 버전만 올림). 맵 원본·굽기는 `map/v11/README.md`, 설계·결정은 프로젝트 문서 `claude/map-v11-design.md`.
> 최종 방어전(설계 4장)·수호자(7장)·시야 남은 일(3장 ①②)은 아직. 승리는 지금처럼 "상대 본진과 이웃한 거점 하나 소유 → 즉시".

### 22.1 맵 (960 × 480m)
| 항목 | v0.20 | v0.21 |
|---|---|---|
| 맵 파일 | `map/obstacles.bmp` 840 × 600 (예시 맵) | **`map/v11/out/obstacles.bmp` 960 × 480** (`island_v11.json` → `bake_map.py`로 구운 결과물, 직접 고치지 않음) |
| 섹터 | 40m × 21 × 15 | 40m × **24 × 12** (A~X, 1~12) |
| 이동 범위 | x 2~838, z 2~598 | x 2~958, z 2~478 |
| 해시 | 0xC2C4F118 | **0x228A1B3F** (벽 159328 · 낮은 엄폐물 146654 · 파괴 가능 512칸 32개) |
- BMP 색 규칙은 그대로(벽 검정, 낮은 엄폐물 회색 128, 언덕 갈색 = 벽(절벽·해안 바위), 강 파랑 = 낮은 엄폐물(바다·호수), 다리 황토 = 빈 칸, 빨강 = 파괴 가능). 깃발·부활 거점 마커는 넣지 않는다.
- 상수: 서버·더미 `ObstacleMap.h` `MapConst`(24 × 12, 960 × 480), 클라 `SectorGrid.DefaultSectorCountX/Y` 24 / 12. 설정 `obstacle_map`(서버·더미)은 `../../map/v11/out/obstacles.bmp`.

### 22.2 영토 = 거점 연결표
- 영토 단위가 구역 격자(7 × 5)에서 **거점 13개**(본진 2 + 점령 거점 11)로 바뀌었다. 거점 번호 r = `out/points.json` 순서:
  `0 A 본진 · 1 B 본진 · 2 북1 · 3 북3 · 4 북2 · 5 중1 · 6 중3 · 7 중2 · 8 남1 · 9 남5 · 10 남2 · 11 남4 · 12 남3`.
- **위치의 거점 = 가장 가까운 거점**(보로노이, 같으면 번호 작은 쪽). 민병대·본진 판정(본진 거점 영역), 영역 회복, 에어드랍 접전 판정, 화면 위치 표기가 이 규칙을 쓴다.
- **연결표**(`island_v11.json`의 `point_links`, 오른쪽 절반은 좌우 복제 → `points.json`의 `adj`):
  A–북1·중1·남1, 북1–북2, 중1–중2·남2, 남1–남2, 남2–남3, 중2–북2 (B 쪽 대칭).
- 시작 소유: 북1·중1·남1·남2 = A, 북3·중3·남5·남4 = B, 북2·중2·남3 = 중립.
- 연결 영토 = 본진에서 연결표를 따라 자기 거점만 밟아 닿는 거점. 점령 가능 = 내 소유 아님 + 본진 아님 + 내 연결 영토와 연결표로 이웃. 고립·중립 단계·게이지·인원·부활 차단 규칙은 18~20장 그대로.
- **승리**: 상대 본진과 이웃한 거점(A 기준 북3·중3·남5) 하나라도 소유하면 즉시.
- `SC_TERRITORY` Owner[13] 비트 규칙 그대로(bit r = B, bit 56 + r = 중립 → 거점 56개까지). `test_territory`는 거점 순서 13글자.
- 코드 생성: `map/v11/export_war_map.py`(굽기 끝에 자동)가 `points.json` → 서버 `server/GameServer/WarMapData.h`(CP949) · 클라 `Assets/Scripts/Map/WarMapData.cs`. 거점·연결표를 바꾸면 다시 굽고 서버·더미·클라를 함께 빌드한다.

### 22.3 깃발 · 부활 거점
- 깃발: 본진을 뺀 거점마다 1개, 위치 = 거점(점령 탑) 중심. 탑(6m, 벽)이 서 있어도 점령은 깃발까지 거리(`capture_range` 20m)로만 판정한다. BMP에 파랑 칸이 있으면 그 거점 위치를 덮어쓴다.
- 부활 거점 17개(id 순서 고정): 본진마다 3개(`island_v11.json` A `spawns` (84,260)·(84,240)·(84,282), B는 대칭) + 점령 거점마다 1개(탑 옆 가장 가까운 빈 자리, 서버가 시작 때 옮김). BMP 초록 칸은 무시(경고).
- 본진 진열대·입장 스폰·본진 부활은 본진 거점의 부활 거점을 쓴다(서로 20m 안이라 v0.20의 "다른 플레이어 3×3 밖" 분산은 없다).

### 22.4 클라이언트
- `WarSession`: 연결표 BFS·점령 가능, `Label(r)` = 거점 이름. 화면 위치 표기(`GameSession.RegionLabel*`)는 구역 번호 대신 가장 가까운 거점 이름("북1", "A 본진").
- 영토 그림 `TerritoryTexture`: 칸마다 가장 가까운 거점의 소유 색, 소유가 다른 경계 = 전선(흰 선). 바닥 오버레이 4m 칸, 전체 맵 2m 칸. v0.20의 1.5m 전선 빛 띠는 없앴다.
- 전체 맵: 구역 격자·번호 대신 영토 색 + 거점 이름 + 연결표 점선(소유가 다른 이웃은 노랑).
- 게임 씬: 메뉴 `Blockov/Map v11/Apply to TestArena (game)` = v11 BMP 판정 임포트 + 대응표(`MapAssetCatalog`)로 바닥·물·절벽·오브젝트를 128m 청크·재질별 합친 메시로 세움(`Assets/Map/Generated/MapV11Chunks.asset`). 셀 메시·바닥 판은 숨긴다. **화면은 평평**(고지 높이 0, 절벽 2.5m), 계단·경사로·진열대·파괴 가능 상자는 세우지 않는다(진열대 = `WeaponRackManager`, 상자 = `CoverManager`). 임시 프리팹은 상자만으로 만든다(나무·덤불 9천 개, WebGL 정점 수).
- 명령줄 빌드(`BlockovBuild.ImportAndBuildWebGL`)도 이 적용을 먼저 한다.

### 22.5 더미
- 연결표 영토를 서버와 같은 `Territory.h`로 계산. 점령 자리는 탑을 피해 다시 뽑고(8번), 끝내 막히면 가까운 빈 자리. 부활 거점 선택은 상대 본진 쪽 x가 큰 거점 우선, 진열대는 본진 거점 영역에서.

### 22.6 검증 (2026-11-19, Linux 스텁)
- 새 테스트 `test/v11` 10513 `node test/v11_test.js 127.0.0.1 10513`(실제 맵): 영토 13·깃발 11·부활 거점 17, 연결표 인접(백도어 불가), 같은 인원 정지, 중립 점령, 중3 점령 → 승리 → 초기화. 통과.
- 기존 묶음 `run`·`item`·`obs`·`cover`·`spawn`·`party`·`fill`·`downed`·`v10` 통과(해시 루프 960 × 480, 스폰 = 본진, 빈사 좌표 z −105로 수정). `war`·`war_win`은 구역 격자 전용이라 폐기(v11_test로 대체).
- 더미 하네스 60명 400초(실제 맵): 킥 0, 갇힘 0, 진열대 전원, 중립 거점 점령 확인(남3·중2 → A, 북2 → B).
- 클라 해시 0x228A1B3F: 임포터 규칙의 파이썬 재현으로 확인. Unity 컴파일·빌드·실제 화면은 Windows에서 확인 필요.

---

## 23. v0.22 변경 (구현): 보낸 클라 시각으로 원격 보간 (프로토콜 v12)

> 원격 캐릭터 이동이 버벅이던 원인: 스냅샷 시각이 **받은 시각**이라 보내는 쪽 전송 간격(프레임 단위라 100/117ms), 서버 틱 묶음(0~33ms), 네트워크, 받는 쪽 프레임(16ms)의 흔들림이 그대로 구간 길이에 들어가 같은 거리를 빨랐다 느렸다 그렸다. 렌더 지연을 늘리거나 서버 틱을 줄여도 구간 길이의 흔들림은 남는다.

### 23.1 프로토콜
| 패킷 | v11 | v12 |
|---|---|---|
| `CS_MOVE` (3001) | … UINT16 MoveSeq (24B) | + `UINT32 SendTimeMs` (28B) = 보낸 순간의 `EstServerNow` |
| `CS_ROLL` (3006) | float StartX, StartZ, DirX, DirZ (18B) | + `UINT32 SendTimeMs` (22B) |
| `SC_MOVE` (3104) | UINT32 PlayerId, float X, Z, VX, VZ, Aim (26B) | + `UINT32 TimeMs` (30B) = 서버가 검증한 이동 시각 |
| `SC_ROLL` (3116) | UINT32 PlayerId, float StartX, StartZ, EndX, EndZ (22B) | + `UINT32 StartTimeMs` (26B) |

### 23.2 서버 검증 (`BattleContent.cpp` `ValidateSendTime`)
- `lag = now - SendTimeMs`. `0 ≤ lag ≤ 300` → 그대로, `300 < lag ≤ 2000` → `now - 300`, 미래·2000ms 넘게 과거(쓰레기) → `now`.
- 그 뒤 직전 위치 이력 시각 이하이면 `직전 + 1`(이력·스냅샷 순서 보장).
- 이 시각으로 **위치 이력을 기록**한다(10.5. 이전엔 수신 시각). 원격 화면과 되감기 판정이 같은 시간축 → `ViewTimeMs`(쏜 사람 화면의 서버 시각)와 그대로 맞는다.
- 구르기: 이력 = 검증 시각 → +roll_ms. 구르기 판정(`rollUntil`, 구르는 중 이동 무시)은 서버 수신 시각 그대로.
- 정지 중 이력 보충(200ms)은 마지막 이력과 **마지막 이동 수신(`lastMoveRecvAt`)** 모두 200ms 넘게 지났을 때만(이동 중 클라 시간축 이력 사이에 서버 시각을 끼우지 않는다).
- 이동 예산·속도·막힘 검증은 바뀌지 않음(서버 수신 시각 기준).

### 23.3 클라 (`GameController.OnMove/OnRoll`, `ServerClock`)
- 스냅샷 시각 = `TimeMs`(wrap 처리해 `EstServerNow` 근처 double로). 구르기 연출은 렌더 시각이 `StartTimeMs`에 닿을 때(`StartTimeMs - (EstServerNow - InterpDelay)` 뒤) 재생.
- **`InterpDelay` 자동 조정**: 보낸 시각 기준이면 지연이 흔들림뿐 아니라 보낸 쪽 → 받는 쪽 전체 시간 + 전송 간격을 덮어야 한다. `SC_MOVE`마다 `lag = EstServerNow - TimeMs`를 최근 64개 모아 0.5초마다 95백분위 + 135ms(전송 간격 최대 ~117ms + 여유)를 목표로, 100~350ms 범위에서 늘릴 때 초당 60ms·줄일 때 초당 15ms로 움직인다(초기 150ms). `ViewTimeMs`도 이 값을 쓴다(서버 `max_rewind_ms` 500 이내).
- 핑 표시(F3)에 `interp N ms` 추가.
- 새 스냅샷으로 렌더 위치가 튀면(늦게 온 스냅샷 → 외삽 오차) 그 차이를 약 80ms에 걸쳐 줄인다(3m 넘으면 즉시).
- 생성(`SC_CREATE`) 스냅샷은 렌더 시각 하나만(이후 `SC_MOVE`가 그보다 이전 시각일 수 있음).

### 23.4 더미·테스트
- 더미: `CS_MOVE`·`CS_ROLL`에 `now + m_clockOffset`. 수신 파싱은 앞부분만 읽으므로 그대로.
- Node 테스트: 버전 12, `CS_MOVE`/`CS_ROLL`에 `u32(0)`(쓰레기 값 → 서버 수신 시각 = 예전 동작). `v8lib`이 `SC_MOVE.t`·`SC_ROLL` 파싱.
- 새 테스트 `node test/v12_test.js 127.0.0.1 10513`(`test/v11` 설정): 300ms 넘는 과거 자름, 80ms 과거 그대로, 직전 이력 이전 → +1, 쓰레기·미래 → 수신 시각, `SC_ROLL` 시작 시각, 구르기 뒤 이동 순서. 통과.
- 기존 `run`·`item`·`obs`·`cover`·`spawn`·`v11`·`party`·`fill`·`downed`·`v10` 통과. 더미 하네스 8명 25초: 킥 0, 보정 수는 변경 전과 같은 수준.
- Unity 컴파일·실제 화면은 Windows에서 확인 필요.

### 22.7 시야(안개) 끔 (2026-11-23)
- 클라가 `FogOfWar`를 붙이지 않는다(`GameController`, 한 줄 주석). 어둡게 덮는 안개가 없고 모든 캐릭터·탄·벽 불꽃이 보인다. 숨은 키 Alt+O도 없앴다. 서버·프로토콜 변경 없음(받는 범위는 그대로 3×3 섹터). `FogOfWar.cs`와 시야 수치(설계 3장)는 다시 켤 때를 위해 남겨 둔다.

---

## 24. v0.23 변경 (구현): 팡팡식 조작 · 높이 필드 · 점프 (프로토콜 v13)

> 설계: 프로젝트 문서 `claude/br-mode-design.md` (생존전 모드 + 케로로팡팡식 조작, 이 장은 그 1단계). 생존전·곡사 무기는 아직.
> 사격·명중·되감기는 **2D 그대로**다. 높이는 이동(올라서기·떨어지기)과 화면에만 쓴다.

### 24.1 조작 · 시점
| 입력 | v0.22 | v0.23 |
|---|---|---|
| Space | 구르기 | **점프** (24.2) |
| Shift | (달리기, 꺼짐) | **구르기** (7.2m·0.4초·게이지 1칸, 땅·윗면에서만) |
| E | - | **쿼터뷰 ↔ 숄더뷰** 전환 (`PlayerPrefs` 기억). 저격총을 들고 있으면 숄더뷰 대신 **1인칭 조준경** (케로로팡팡의 R) |
| 우클릭 끌기 | - | 쿼터뷰에서만 **시점 회전** (0.25°/px, UI·전체 맵 위에서 누른 것은 무시) |
| 5 | - | 수류탄 들기 (25장) |
- **쿼터뷰** = 원근(시야각 40°), **피치 25°**(v0.22 55° → 35° → 20° → 30° → 2026-12-12 25°: 머리 위가 아니라 앞이 더 보이게) + 오른쪽 버튼으로 돌린 방향. 커서는 보이고 **탄은 커서가 가리키는 지면 쪽으로**(케로로팡팡: 직사 무기는 커서 위치로 정해진 방향으로 날아간다). 이동(WASD)은 쿼터뷰 방향 기준(돌리지 않았으면 예전과 같음).
- **숄더뷰** (`CameraRig`): 일반 FPS처럼 **마우스 잠금, 조준점은 화면 가운데 고정, 마우스 움직임으로 시점**(0.12°/px, 피치 −35°~+35°). 원근 FOV 60, 오른쪽 어깨 뒤(뒤 5m · 옆 1.2m · 높이 1.8m + 발 높이, 하늘을 봐서 카메라가 바닥(윗면) + 0.3m 아래로 내려가면 암을 줄인다), 이동은 시점 방향 기준. **E로 들어갈 때 지금 쿼터뷰 화면 방향 그대로(피치 3°) 들어가고, 조준점은 화면 가운데** (2026-12-12, 에임 방향으로 화면을 돌리지 않음). 전환 연출 중의 사격도 도착할 숄더뷰 시점의 가운데 레이로 조준·기울기를 정한다. 조준점 = 화면 가운데 레이를 0.25m 간격으로 따라가 처음 닿는 바닥·윗면·벽(3m 아래)·적 몸통, 없으면 45m 지점 → 캐릭터에서 그 점으로의 **수평 방향**을 `CS_FIRE.Dir`로 보낸다. 캐릭터–카메라 사이에 벽이 있으면 카메라를 당긴다(스프링 암). Esc로 잠금이 풀리면 화면을 클릭해 다시 잠그며, 그 클릭은 쏘지 않는다.
- **저격총 조준경**: 숄더뷰 상태에서 저격총(사거리 35m 이상)을 들고 있으면 1인칭(눈 높이 1.6m, 몸 앞 0.55m, FOV 20, 둘레 어둡게), 시점 감도 × 20/60, 이동 ×0.3. 저격총으로 바꾸면 숄더뷰가 조준경으로, 다른 무기로 바꾸면 숄더뷰로 돌아간다. **조준경 없이 쏘면 흔들림 ±6° 추가**(클라 처리, 서버는 방향 길이만 검증).
- 숄더뷰 안개: 선형, 카메라 거리 43.5~58.5m(= 캐릭터 기준 40~55m, 서버 시야 보장 40m). far 70m. `GraphicsSettings` 안개 변형 제거를 Custom(선형 유지)으로 바꿨다.
- 터치(모바일)·사망·전체 맵 열림 중에는 쿼터뷰(마우스 잠금 해제). 터치에 [점프] 버튼 추가.
- 하단 조작 안내: Q 무기 교체(28.2, 예전 R 재장전) · Shift 구르기 · Space 점프 · E 시점(저격총이면 조준경) · 5 수류탄 · 쿼터뷰 우클릭 끌기 회전 / 숄더뷰 마우스로 시점.

### 24.1a 마우스 잠금 · 가상 커서 (2026-12-10, 클라만)
- **쿼터뷰도 마우스를 잠근다**(Pointer Lock). 게임 화면을 클릭(좌·우)하면 잠기고, 커서는 게임이 그리는 **가상 커서**(`VirtualCursor`)다: 마우스 이동량 × 감도(기본 1.0, Alt+- / Alt+= 로 0.1씩, PlayerPrefs `blockov.cursor.sens`)만큼 움직이고 화면 가장자리에서 멈춘다. 전체화면에서 커서가 맨 위에 닿아 브라우저 툴바가 뜨거나, 창 모드에서 커서가 캔버스 밖으로 나가 클릭이 브라우저로 새는 일이 없다.
- 잠기기 전에는 실제 커서를 따라가므로 잠글 때 순간이동하지 않는다. 화면 크기가 바뀌면 비율을 유지한다. 오른쪽 버튼 끌기 회전 중에는 가상 커서가 멈춘다. 보조 회전 키 **Q(왼쪽)·Z(오른쪽)** 90°/초.
- 조준·사격·조준선·명중 표시·엄폐물 가리키기·이름표 강조는 모두 가상 커서 위치를 쓴다. HUD 위(파티 [나가기] 등)에서는 화살표 모양 가상 커서를 그리고, 잠금 중 그 버튼 클릭은 가상 커서로 직접 판정한다(`VirtualCursor.Clicked`).
- **잠금을 푸는 상태**: 전체 맵(M), 사망·관전·생존전 결과 창, 상자·에어드랍 창, 글자 입력, 생존전 비행기, 타이틀, 연결 끊김, 터치 기기. 닫히면 다음 클릭에서 다시 잠근다(브라우저가 자동 재잠금을 막음). 생존전 대기실은 움직이고 쏘는 곳이라 잠근다.
- **Esc**: 브라우저가 잠금을 푼다 → 화면 가운데 "화면을 클릭하면 계속합니다". 풀린 동안의 클릭은 다시 잠그는 데만 쓰고, 다시 잠긴 뒤에도 버튼을 한 번 뗄 때까지 쏘지 않는다. 풀린 직후 약 1초 동안 Chrome이 재잠금을 거부해도 오류 없이 다음 클릭에서 다시 시도.
- **E 전환 = 같은 지점 조준**: 잠금 유지. 두 시점이 같은 화면 레이캐스트(`CameraRig.ScreenAimPoint`: 바닥·낮은 엄폐물 윗면·벽(3m까지)·적 몸통 중 레이가 처음 닿는 곳)를 쓴다. 쿼터뷰 → 숄더뷰는 가상 커서 레이가 닿은 지점을 숄더뷰(조준경) 화면 가운데가 지나도록 시점 각도를 구하고(카메라 위치가 각도에 따라 바뀌어 6번 반복, 위아래 ±35°로 자름, 캐릭터 2.5m 안이면 방향만), 숄더뷰 → 쿼터뷰는 화면 가운데 레이가 닿은 지점을 쿼터뷰 화면에 투영해 가상 커서를 놓는다(화면 밖이면 캐릭터 → 지점 방향을 유지한 채 가장자리로).
- 쿼터뷰 조준점도 이 레이캐스트로 바뀌었다: 커서가 적 몸통·윗면·벽 위면 그 지점(예전에는 항상 지면 y=0 평면), 아니면 지면. 수류탄 투척 지점도 같다.
- 전체 맵 창은 닫기 버튼이 화면 맨 위 60px 안에 들지 않게 아래로 내렸다.
- **실제 잠금 확인 (2026-12-17)**: Unity Web은 `stickyCursorLock`(기본 켜짐) 때문에 브라우저가 잠금을 풀어도(Esc, Chrome의 재잠금 거부 등) `Cursor.lockState`가 Locked로 남고, 다시 Locked로 설정해도 상태가 그대로라 재요청하지 않는다 → 숄더뷰에서 마우스가 화면 끝에 닿으면 회전이 멈추고(360° 회전 불가) "클릭하여 계속"도 뜨지 않았다. `CameraRig.PointerLocked` = `Cursor.lockState` Locked **그리고** `document.pointerLockElement`(`BlockovClipboard.jslib`의 `BlockovPointer_IsLocked`, 프레임당 1번), 다시 잠글 때는 다음 마우스 떼기·키 입력 안에서 캔버스 `requestPointerLock`을 직접 부른다(`BlockovPointer_RequestOnNextInput`). `VirtualCursor.Locked`도 이 값을 쓴다.

### 24.2 높이 필드
- `map/v11/floor_map.py`(굽기 끝에 자동, 따로 `python floor_map.py out`)가 `out/floor.raw`(960×480 u8, 0.1m, z=0 줄부터)를 만든다. 값 = 칸을 덮는 **낮은 엄폐물 오브젝트 윗면 높이**: 모래주머니 1.0 · 바리케이드 1.1 · 차량 잔해 1.2 · 쌓인 자재(낮은 엄폐) 1.2m. 회색 2192칸 전부(720 + 256 + 1216). 해시 **0xE29EDF85**.
- 파괴 가능 엄폐물·물(강 = 낮은 엄폐물)·벽은 올라설 수 없다(파괴 가능 엄폐물은 탄을 막으므로 2D 판정과 어긋남).
- 서버: `floor_map` 설정(비우면 `obstacle_map`과 같은 폴더의 `floor.raw`), 시작 로그·대시보드 `[Map]` 줄에 칸 수·해시. LOW가 아닌 칸의 값은 버린다.
- 클라: `Resources/Map/floor_map.bytes`(= floor.raw 복사, `ObstacleMapImporter`가 BMP 옆 floor.raw를 복사). 서버 해시(`SC_ENTER_GAME` 끝 4B)와 다르면 화면 경고.

### 24.3 이동 규칙 (서버 `ObstacleMap` · 클라 `ObstacleMap.cs` 같은 공식)
| 상수 (설정 / `GameSession`) | 값 |
|---|---|
| `jump_velocity` | 9.5 m/s (최고 1.5m, 체공 0.63초) |
| `gravity` | 30 m/s² |
| `step_height` | 0.4 m (걸어서 오를 수 있는 높이 차) |
| `jump_cooldown_ms` | 600 (점프 시작 간격, 서버는 −100ms 여유) |
| `height_tolerance` | 0.3 m (서버 높이 허용 오차) |
- 칸 진입 `CanEnter(y)`: 빈 칸 o / 벽·멀쩡한 파괴 가능·물 x / 올라설 수 있는 칸은 윗면 ≤ y + step_height. 원 판정 `CircleBlockedAt`, 발밑 `FootFloor` = 반지름 `character_radius − 0.1` 원과 겹치는 칸 윗면 최댓값.
- `StepMove`: 경로를 0.25m·0.05초 조각으로 나눠, 조각마다 중력(정확한 포물선 `y += vy·dt − g·dt²/2`) → 중심 칸 `CanEnter` → 발밑이 발 + step_height보다 높으면 막힘 → 발밑보다 낮으면 그 높이로(내려오는 중이면 착지), 땅인데 발밑이 낮아지면 떨어지기 시작. 끝에서 원 검사.
- 걸어서는 낮은 구조물(1.0~1.2m)에 오를 수 없다 → 점프해야 한다. 구조물끼리 0.2m 차이는 걸어서 건넌다. 윗면에서 걸어 나가면 떨어진다.
- 공통 테스트 벡터: `server/GameServer/test/height_vectors.json`(`height_vectors_gen.cpp`로 생성, 16개) — Unity `Blockov/Test/Height Vectors`가 클라 결과와 비교.

### 24.4 서버 검증
- **y는 클라가 보내지 않는다.** 서버가 `CS_MOVE` 경로(이전 위치 → 새 위치)를 `StepMove`로 진행해 계산한다. 시간 = 직전 수직 진행 시각(`vClock`)부터 이번 `SendTimeMs`까지(0~250ms). `SendTimeMs`가 쓰레기면 `수신 시각 − 마지막 지연`.
- 높이 때문에 막히면 `height_tolerance`(0.3m)를 더해 다시 검사 → 통과하면 위반으로 세지 않고 `SC_POSITION_CORRECT`만, 그래도 막히면 `move:blocked`(기존과 같이 5초 10회).
- 공중인데 60ms 넘게 이동이 오지 않으면 `OnUpdate`가 제자리에서 수직을 진행한다(제자리 점프·떨어짐).
- `CS_JUMP{StartX, StartZ, SendTimeMs}`(3030, 14B): 구르는 중·공중(발밑 + 0.3m 위)이면 거부 + 보정(세지 않음, 공중은 `jump:airborne` 누적만). 시작 위치 3m 초과 `jump:value`, 간격 `jump_cooldown_ms − 100` 미만 `jump:cooldown`(이동 위반 카운터). 통과하면 붕대 취소, `vy = jump_velocity`, 3×3(본인 제외)에 `SC_JUMP{PlayerId, StartTimeMs, StartY}`(3147, 11B). 빈사·사망 중에는 무시.
- 구르기: 시작 때 서버가 공중이면 발밑 높이로 내려놓는다(높이를 얻을 수 없음). 경로는 현재 높이 기준 `CircleBlockedAt`, 끝에서 발밑이 낮으면 떨어지기 시작.
- 부활(`ResetForRespawn`)은 높이 상태를 지운다. 스폰·부활·에어드랍 위치 찾기는 기존 `CircleBlocked`(낮은 구조물 = 막힘)를 그대로 써서 항상 땅이다.

### 24.5 프로토콜 v13
| 패킷 | v12 | v13 |
|---|---|---|
| `CS_JUMP` (3030) | - | float StartX, StartZ, UINT32 SendTimeMs (14B) |
| `SC_JUMP` (3147) | - | UINT32 PlayerId, UINT32 StartTimeMs, BYTE StartY(0.1m) (11B) |
| `SC_MOVE` (3104) | … UINT32 TimeMs (30B) | + BYTE Y (31B, 서버 계산 발 높이 0.1m) |
| `SC_CREATE_CHARACTERS` 항목 | 54B | + BYTE Y (55B, 패킷당 9개 = 498B) |
| `SC_ENTER_GAME` | 66B | + UINT32 FloorHash (70B) |
- 원격 캐릭터: `SC_MOVE.Y`를 보간하고, `SC_JUMP` 시작 시각부터 포물선과 비교해 높은 쪽으로 그린다. 탄 궤적 높이 = 쏜 사람 발 높이 + 1.3m(연출).
- 더미: 버전 13, 캐릭터 항목 55B 파싱. 점프는 하지 않는다(땅에서는 막힘 규칙이 예전과 같다).

### 24.6 검증 (2026-12-10, Linux 스텁)
- 새 테스트 `test/v13` 10514 `node test/v13_test.js 127.0.0.1 10514`(실제 맵, 스폰 섹터 (5,9), 모래주머니 (229,375)): 통과.
- 기존 `run`·`obs`·`cover`·`spawn`·`v10`·`v11`·`v12`·`party`·`fill`·`downed` 통과. `item`은 에어드랍 위치 검사 2개가 v9 구역 격자 기준이라 무작위 실패(이번 변경과 무관).
- 더미 하네스 40명 80초(실제 맵): 킥 0, 보정 0, 갇힘 0.
- Unity 컴파일·`Blockov/Test/Height Vectors`·WebGL 숄더뷰 화면·FPS는 Windows에서 확인 필요.

---

## 25. v0.23 변경 (구현): 유탄발사기 · 수류탄 · 폭발 · 넉백 (프로토콜 v13에 포함)

> 설계 `claude/br-mode-design.md` 2장(생존전 2단계). v13이 아직 배포 전이라 같은 프로토콜 버전에 넣었다.

### 25.1 무기 (`weapons.txt` 열 추가: `kind blastRadius fuseMs`, 없으면 0)
| id | 이름 | kind | 피해(중심) | 사거리 | 폭발 반경 | 기타 |
|---|---|---|---|---|---|---|
| 6 | 유탄발사기 | 1 | 80 | 30m (곡사 최대 거리 = 직사 사거리) | 4.0m | 특수 무기(slot 1, 본진 진열대), 탄창 1 · 재장전 2.5초 · 간격 1초, 탄속 35, 이동 −10% |
| 7 | 수류탄 | 2 | 90 | 22m | 4.5m | slot 5(투척, 장착 무기 아님), 착탄 뒤 1.2초에 폭발 |
- `SC_WEAPON_DEFS` 항목 크기는 그대로(42B): 예약 2바이트에 `kind`, 폭발 반경(0.1m)을 싣는다.
- 수류탄 개수: 입장·부활 때 `respawn_grenades`(1), 최대 `max_grenades`(3). 본진 진열대에서 무기를 받을 때 `respawn_grenades`까지 채운다. `SC_INVENTORY` 끝에 BYTE Grenades(8B).

### 25.2 조작 (케로로팡팡 바주카 방식)
- **유탄발사기**: 좌클릭 **짧게(0.2초 미만) = 직사**: 일반 탄처럼 커서(숄더뷰는 가운데) 방향으로 날아가 적·벽·파괴 가능 엄폐물·사거리 끝에서 폭발. **길게 = 곡사**: 조준 방향으로 착탄 거리가 4m ↔ 최대 거리를 2.4초 주기로(v0.24.4: 1.2 → 2.4초) 저절로 오가고(예고선·착탄 원 표시) **손을 떼는 순간의 거리**로 발사. 구르기·넉백·빈사·재장전이면 취소.
- **수류탄**: 5로 들고(다시 5·1·2·3이면 넣음), 좌클릭으로 커서 지면 지점(숄더뷰는 가운데 레이가 닿은 곳, 최대 거리로 자름)에 던진다. 던지면 손에서 내려간다. 간격 `throw_cooldown_ms`(0.8초).
- 곡사·투척 경로(서버 `ObstacleMap::LobLanding` = 클라 `ObstacleMap.LobLanding`): 포물선(시작 = 발 + 1.3m, 끝 = 착탄 칸 바닥 + 0.15m, 꼭대기 높이 max(2m, 거리 × 0.35))을 0.25m 간격으로 따라가며 **벽 칸을 7m(화면의 벽 최소 높이)보다 낮게 지나면 벽에 맞는다** — 유탄은 벽면에 맞은 높이에서 폭발(`SC_LOB`·`SC_EXPLOSION`의 y = 맞은 높이), 수류탄은 벽 앞 바닥으로 툭 떨어져 지연 뒤 폭발. **높게 지나면 넘어간다**(v0.24.7). 끝까지 가면 마지막으로 벽이 아닌 지점(목표 칸이 벽이면 그 앞). (v0.24.4~6: 높이와 상관없이 넘어감, v0.24.3까지: 벽 칸에 닿으면 그 앞) 비행 시간 = 0.6초 + 0.8초 × 거리/사거리. 착탄 높이 = 그 칸의 바닥 높이.
- 화면: 예고선(점 16개 포물선) + 착탄 원(폭발 반경), 날아가는 탄(포물선 높이 = 거리의 35%, 최소 2m), 수류탄은 착탄 뒤 빨갛게 깜빡임, 폭발 구·바닥 고리·먼지 + 파괴음. 슬롯 바 오른쪽에 `[5] 수류탄 xN`.

### 25.3 서버 판정
- `CS_LOB`(3031, 27B: ShotSeq, WeaponId, OX, OZ, TX, TZ, SendTimeMs): 시작 위치 3m 이내(`fire:origin>3m`), 목표 거리 ≤ 사거리 + 0.5(`lob:range`), 폭발 무기(`lob:value`). 유탄은 `CS_FIRE`와 같은 장착·seq·연사·탄창 규칙, 수류탄은 개수·간격(어긋나면 `SC_INVENTORY`로 보정, 위반 아님). 착탄 지점을 다시 계산해 폭발을 예약(발사 + 비행 + fuse)하고 3×3(사수 제외)에 `SC_LOB`(3148, 33B).
- 유탄 직사는 `CS_FIRE`로 쏘고 기록한 뒤, 벽·멀쩡한 파괴 가능 엄폐물까지의 거리(`BulletDistance`, 없으면 사거리)에 **도착 시각 + 150ms**로 폭발을 예약한다. 그 전에 그 탄의 명중 보고(`CS_HIT_REPORT`, 기존 검증 그대로)가 오면 **보고된 지점에서 바로** 터지고 예약은 취소된다(적 직격은 따로 피해를 주지 않고 폭발 피해만).
- 폭발(`SC_EXPLOSION` 3149, 17B, 폭발 지점 3×3): 그 순간의 서버 위치로 반경 안 캐릭터(생존·빈사)를 찾는다(되감기 없음). 거리 = 3D(캐릭터 발 + 1m 기준). 폭발 지점 → 캐릭터 직선이 벽·멀쩡한 파괴 가능 엄폐물에 막히면 피해 없음. 피해 = damage × (1 − 0.7 × 거리/반경)(`blast_min_mult` 0.3), 본인은 × `self_blast_mult`(0.5).
- **아군도 피해를 입는다.** 같은 진영(본인 포함)의 폭발 피해는 빈사·처치 공로가 없다(`downedBy` 0, 처치 점수·피해 통계 없음). `SC_DAMAGE.AttackerId`는 사수.
- 반경 안의 멀쩡한 파괴 가능 엄폐물도 같은 감쇠로 피해. 전쟁 결과 중에는 연출만.

### 25.4 넉백
- 폭발에 맞은 캐릭터(생존·빈사)는 폭발 중심에서 바깥으로 `knockback_max`(6m) × (1 − 거리/반경)만큼 `knockback_ms`(0.3초) 동안 밀린다(1m 미만이면 없음, 넘어뜨림 없음). 바로 위에서 터지면 바라보는 반대쪽.
- 도착점은 서버가 `StepMove`(24.3)로 계산한다: 벽·물·높은 구조물 앞에서 멈추고 구조물 끝에서는 떨어진다. 위치 이력에 시작·도착을 넣고 3×3(본인 포함)에 `SC_KNOCKBACK`(3150, 29B).
- 밀리는 동안 그 플레이어의 `CS_MOVE`는 무시하고, 끝난 뒤 첫 이동은 도착점 기준으로 검사한다(구르기와 같은 장치, 위반 아님). 붕대·점령 참여·살리기는 취소.
- 클라: 본인은 받는 즉시 도착점까지 미끄러지고(입력·이동 송신 멈춤, 구르기·점프·곡사 취소), 원격은 시작·도착 스냅샷으로 보간.

### 25.5 설정 (`game_config.txt`)
`max_grenades` 3 · `respawn_grenades` 1 · `knockback_max` 6.0 · `knockback_ms` 300 · `blast_min_mult` 0.3 · `self_blast_mult` 0.5 · `lob_min_dist` 4.0(클라 상수) · `throw_cooldown_ms` 800. 클라 `GameSession` 상수(곡사 0.2초·1.2초 주기·4m, 수류탄 지연 1.2초)도 함께 바꾼다.

### 25.6 더미
- 무기표 예약 바이트에서 `kind`를 읽고, 본진 진열대에서 **폭발 무기는 고르지 않는다**(아군 폭발 피해 방지). 수류탄도 쓰지 않는다.
- `SC_KNOCKBACK`: 본인이면 도착점으로 위치를 옮기고, 원격이면 그 대상의 미보고 명중을 버린다.

### 25.7 검증 (2026-12-10, Linux 스텁)
- 새 테스트 `node test/v13_blast_test.js 127.0.0.1 10514`(`test/v13`, 기본 무기 = 유탄발사기, 수류탄 3): 수류탄 비행 + 1.2초 폭발 · 적 피해 80 · 넉백 5.07m, 내 발밑 50%, 넉백 뒤 이동 보정 없음, 사거리 밖 거부, 0개 거부, 유탄 직사 명중 지점 폭발·예약 취소, 빗나가면 벽에서 폭발, 유탄 곡사. 통과.
- 기존 묶음 통과(`v10_test`는 인벤토리 8B로 갱신). 더미 하네스 40명 70초: 킥 0, 보정 0.

## 26. v0.24 변경 (구현): 생존전(배틀로얄) 뼈대 (프로토콜 v14)

> 설계 `claude/br-mode-design.md` 3장(생존전 3단계). 솔로만, 시작 무장은 `br_weapon_id`(기본 = 권총). 파밍·맨손(4단계), 스쿼드·기절(5단계), 더미 생존전 AI 강화(6단계)는 남은 일. 진영전은 그대로 남아 있다(타이틀에서 고름).

### 26.1 방 · 입장 · 빈자리 채우기
- 방 번호 `0..room_count-1` = 진영전 방, `room_count..room_count+br_room_count-1` = **생존전 방**(`br_room_count`, 기본 2). 정원 `br_capacity` 100(사람 + 더미, 설계 결정 13). 진영 한도 없음.
- `CS_ENTER_GAME` 56B: 끝에 **BYTE Mode**(0 진영전, 1 생존전), **BYTE Squad**(0 솔로, 5단계 전까지 무시). 생존전이면 파티 모드·진영은 무시(진영 0). `SC_ENTER_GAME` 71B: 끝에 **BYTE Mode**.
- 생존전 방은 **대기실일 때만** 예약을 받는다. 대기실이 열린 방이 없으면 `ENTER_MATCH_RUNNING`(8). 예약 직후 판이 시작된 경우는 관전자로 들어온다(다음 판에 대기실로).
- **대기실**: `br_lobby_x/z` 둘레 `br_lobby_radius`(12m, 테스트 모드면 테스트 섹터). 움직이고 쏠 수 있지만 **피해·폭발 피해·넉백·엄폐물 피해가 없다**. 생존전 방은 영토·깃발·부활 거점·진영 인원 패킷을 보내지 않고 본진 진열대도 없다.
- **카운트다운**: 사람이 `br_min_humans`(1)명 이상이면 `br_lobby_ms`(60초) 뒤 시작, 정원이 차면 `br_full_start_ms`(5초) 안에 시작. 시작 순간 2명 미만이면 다시 기다린다. `br_min_humans` 0이면 빈 방에서도 카운트다운(더미만으로 판을 돌리는 스트레스 테스트용).
- **빈자리 채우기**: 더미 프로세스가 입장 대기 Content에 **허브 연결**을 하나 열어 둔다(`CS_DUMMY_HUB` 3033, 18B: 더미 토큰 16B, 토큰이 틀리면 `ENTER_BAD_TOKEN`). 카운트다운 동안 3초마다 방이 허브에 `SC_BR_FILL_REQUEST`(3158, 4B: Room, Count = 정원 − 예약 수)를 보내고, 더미 프로세스는 접속 중인 생존전 더미 수를 뺀 만큼 대기 더미를 생존전으로 입장시킨다. 넘치게 들어온 더미는 예약에서 거절되어 대기 더미로 돌아간다. 허브는 `BattleContent::s_dummyHub`(atomic)에 두고, 방은 `SendPacket`(IOCount 획득, 호출자가 Free)으로 보낸다.

### 26.2 비행기 · 낙하 · 착지
- 판 시작: 엄폐물 재생·가방 제거 → 전원을 세계에서 빼고(관전자) 체력·무장 초기화 → 비행 경로 = 맵 가운데 ±20% 근처 한 점을 지나는 무작위 방향 직선을 맵 경계(1m 안)에서 경계까지, 속도 `br_plane_speed`(30m/s, 가로지르는 데 약 30초). 이륙은 1초 뒤. 방 전체에 `SC_BR_START`(3153, 33B: MatchId, StartMs, AX, AZ, BX, BZ, Speed, FallMs, Total), `SC_BR_STATE`, `SC_ZONE`.
- 비행기 안의 플레이어는 비행기 아래 섹터의 관전자로 따라간다(0.3초마다). **F**(클라는 Space·터치 점프도) → `CS_BR_DROP`(3032, 2B). 이륙 전·비행기 밖이면 무시. 사람은 경로의 `br_auto_drop_frac`(90%) 지점, 더미는 15~85% 무작위 지점에서 서버가 자동으로 떨어뜨린다.
- **낙하** `br_fall_ms`(10초): 비행기 위치에 생존 상태로 나타나 3×3에 생성(Flags bit3 `CREATE_FLAG_FALLING`) + `SC_BR_DROP`(3154, 18B: PlayerId, X, Z, LandAtMs, 3×3 본인 포함). 낙하 중에는 **이동만**(수평 `br_fall_speed` 18m/s, 벽·높이 판정 없음, 맵 안. 속도·예산 위반은 이동 위반) 받고, 사격·점프·구르기·곡사는 무시, **맞지도 않는다**(명중·폭발·자기장 제외).
- **착지**: 원(반지름 − 0.1)이 벽·물·멀쩡한 파괴 가능 엄폐물·올라설 수 없는 구조물에 걸리면 `FindFree`(80m)로 가장 가까운 빈 땅. 높이 0, 3×3에 `SC_BR_LAND`(3155, 15B: PlayerId, X, Z, Y). 착지 직후 0.3초 동안 오는 이동은 흡수하고 그 뒤 첫 이동만 위치 검사(구르기와 같은 장치, 위반 아님).
- 클라: 비행기 = 상자 비행기(높이 30m) + 카메라가 비행기 아래 땅을 따라감, 내 캐릭터는 숨김. 낙하 = 낙하산 + 몸 높이 40m → 0(연출만, 카메라·이름표는 땅 위치). 원격 낙하 캐릭터도 같은 연출.

### 26.3 자기장
- `br_zone`: `"대기ms,줄어드는ms,다음 반지름,초당 피해; ..."`. 단계 수는 자유. 기본 6단계 `60000,60000,300,1; 60000,45000,180,2; 45000,40000,100,4; 40000,30000,55,7; 30000,25000,25,10; 20000,20000,0,15`(약 9분, v11 맵 기준). **잠실 맵을 적용하면 `map/jamsil/out/zone.json`(7단계·약 15분)으로 바꾼다.**
- 시작 원 = 맵 가운데, 반지름 = 대각선/2 + 5(맵 전체). 첫 공지 = 비행 끝 + 낙하 시간 + `br_zone_first_ms`(0). 공지마다 다음 원을 정하고 대기 → 수축(선형) → 수축이 끝나면 바로 다음 공지.
- 다음 원: 현재 원 안에 완전히(중심 거리 ≤ R − R다음), 중심이 맵 안의 걸을 수 있는 칸(빈 칸·다리·올라설 수 있는 낮은 엄폐물), 원 안 무작위 64점 중 걸을 수 있는 비율 ≥ `br_zone_min_land`(0.3). 60번 안에 못 찾으면 비율이 가장 높았던 후보.
- `SC_ZONE`(3156, 37B: Stage(255 = 없음), CX, CZ, CR, NX, NZ, NR, ShrinkStartMs, ShrinkEndMs, DpsX10) 방 전체. 클라는 같은 식으로 보간한다(`BrSession.ZoneAt`).
- 1초마다 지금 원 밖의 땅 위 플레이어(낙하 중 제외)에게 단계 피해(소수점 누적). `SC_DAMAGE`의 공격자 0. 체력 0이면 탈락, 처치자 = 10초 안 마지막 가해자. **생존자가 1명 남으면 그 틱의 나머지 피해는 주지 않는다**(동시 사망으로 승자가 없어지지 않게).

### 26.4 탈락 · 결과 · 대기실
- 솔로는 빈사 없이 바로 탈락(`Down` → `Kill`). 부활 없음, 교전 중인 플레이어를 관전(←/→). 사망 위치 가방은 진영전과 같은 설정(`bag_lifetime_ms`).
- 탈락하면 본인에게 `SC_BR_RESULT`(3157, 42B: Rank, Total, Kills, Damage, SurviveMs, KillerId, KillerName). 순위 = 탈락 직전 생존자 수. 판 중 접속 종료도 탈락으로 센다(결과 없음).
- 생존자가 1명 이하 → 남은 1명에게 1등 결과, 결과 단계 `br_end_ms`(15초) → **전원 대기실로**(`SC_RESPAWN`, 엄폐물 재생, 자기장 없음) → 다시 카운트다운. 사람 통계는 게임 로그에.
- `SC_BR_STATE`(3152, 14B: Phase 0 대기실 1 비행기 2 진행 3 결과, PhaseEndMs(대기실 = 시작 시각·0 = 대기, 결과 = 대기실로 가는 시각), Alive(대기실 = 방 인원), Total(대기실 = 정원), Humans, MatchId). 단계가 바뀌면 바로, 인원 변화는 0.2초 간격으로 방 전체.

### 26.5 클라 · 더미
- 타이틀: **[생존전 시작]**(Enter)이 기본, 아래 [진영전](진영 선택) · [진영전 파티]. 조작법 표를 v13 조작으로 갱신.
- `BrSession`(상태)·`BrManager`(비행기·낙하산·자기장 벽·HUD): 상단 단계·남은 인원·자기장 시간, 비행기 안 "F 뛰어내리기", 낙하 남은 초, 자기장 밖이면 화면 테두리 빨강 + "자기장 밖! 초당 N 피해 · 안전지대까지 Nm", 다음 원 밖이면 안전지대 방향 세모, 결과 창(#순위/총원·처치·피해·생존 시간·처치자, [관전하기]/[타이틀로]), 전체 맵(M)에 지금 원(파랑)·다음 원(흰색)·비행 경로(노란 점선). 생존전 방에서는 영토 바·점령 안내·부활 창을 그리지 않는다. 킬 피드에 자기장 사망은 "자기장".
- 더미(`server/DummyClient`): fill 모드에서 허브 연결 1개(`br_hub` true), 요청마다 대기 더미를 생존전으로(`br_max` 200). 생존전에서는 모두 적, 점령·진열대 없음, 비행기·낙하 중 정지(서버가 떨어뜨림), 다음 원 밖이면(반지름 80% 또는 −15m) 원 중심 쪽으로 이동, 결과를 받으면 1.5~3초 뒤 나가 대기 더미로.

### 26.6 설정 (`game_config.txt`)
`br_room_count` 2 · `br_capacity` 100 · `br_lobby_ms` 60000 · `br_full_start_ms` 5000 · `br_min_humans` 1 · `br_end_ms` 15000 · `br_plane_speed` 30 · `br_fall_ms` 10000 · `br_fall_speed` 18(클라 `GameSession.BrFallSpeed`와 같게) · `br_auto_drop_frac` 0.9 · `br_weapon_id` −1(= `default_weapon_id`) · `br_grenades` 0 · `br_lobby_x/z/radius` 480/240/12 · `br_fill` true · `br_zone_min_land` 0.3 · `br_zone_first_ms` 0 · `br_zone`(26.3).

### 26.7 검증 (2026-12-10, Linux 스텁)
- 새 테스트 `node test/br_test.js 127.0.0.1 10515`(`test/br`: 진영전 방 1 + 생존전 방 1, 정원 4, 빠른 비행기·자기장): 생존전 입장 71B·mode 1, 카운트다운·허브 요청 3명, 진영전 입장 유지, 대기실 피해 없음, 정원 초과 거절, `SC_BR_START`·비행기 단계, 판 중 입장 거절(8), 뛰어내리기·낙하 이동(2m 통과·40m 보정)·착지, 더미 자동 낙하, 자기장 공지·피해, 순위 1~4, 결과 → 대기실 부활 → 다시 입장. 통과.
- 더미 하네스 + `test/br_dummy`(10516, 정원 12, `br_min_humans` 0): 더미만으로 70초 동안 판 3번(요청·입장·낙하·교전·자기장·결과·재요청), 보정 0, 킥 0.
- 기존 묶음(run·obs·cover·spawn·v10·v11·v12·v13·v13_blast·party·fill·downed) 통과(입장 패킷 56B·응답 71B로 갱신).

---

## 27. v0.25 변경 (구현): 탄 높이 판정 (프로토콜 v15)

> 2026-12-11. 지금까지 탄 판정은 높이 없는 2D였다(화면에서만 기울어짐). 숄더뷰에서 보이는 대로 맞도록 **발사 기울기**를 보내고 서버가 탄 높이로 바닥·낮은 엄폐물 정지와 몸통 명중을 판정한다. 쿼터뷰는 바닥을 찍으면 수평이라 손맛이 그대로다.

### 27.1 탄 높이
- 탄은 사수 발 높이 + **1.3m**(총구 높이)에서 출발해 수평 거리 d마다 `기울기 × d`만큼 오르내린다: `탄 높이(d) = 사수 y + 1.3 + Slope/100 × d`.
- `Slope`(int8, 0.01 단위 = tan(위아래 각도) × 100)는 **−60 ~ +60**(약 ±31°). 범위 밖은 서버가 잘라 쓴다(위반 아님). v14 클라·더미는 0(수평)을 보낸다.

### 27.2 클라가 정하는 기울기
- 조준 지점(커서·숄더뷰 화면 가운데 레이가 처음 닿는 곳, `CameraRig.ScreenAimPoint`)의 높이 `aimY`, 수평 거리 `aimDist`로 `Slope = (aimY − (사수 y + 1.3)) / aimDist` (aimDist < 1.5m면 0), 잘라서 0.01 단위로 반올림.
- **쿼터뷰**: 조준 지점이 **바닥**(바닥·윗면 높이 + 0.15 이하)이면 `aimY = 그 바닥 + 1.3` → 같은 높이끼리는 수평, 높은 곳에서 아래를 쏘면 커서 지점의 가슴 높이로 내려간다. 적 몸통·벽·과녁을 가리키면 그 높이.
- **숄더뷰·조준경**: 레이가 닿은 실제 지점의 높이 (바닥을 겨누면 바닥으로 내려간다).
- 화면의 탄은 총구에서 같은 기울기로 날아간다(`Projectile`). 관찰자 탄은 `SC_FIRE.Slope`로 같은 기울기.

### 27.3 탄이 멈추는 곳
- **벽·멀쩡한 파괴 가능 엄폐물**: 높이와 상관없이 막는다 (지금과 같음. 위로 쏜 탄이 7m 벽을 넘지 않는다).
- **바닥·낮은 엄폐물**: 탄 높이가 그 칸의 윗면(낮은 엄폐물 = 바닥 높이 필드 값 1.0~1.2m, 그 밖 = 0)보다 낮아지는 지점에서 멈춘다. 수평 사격(1.3m)은 낮은 엄폐물을 넘고, 위에서 내려 쏜 탄은 낮은 엄폐물·바닥에 막힌다.
- 서버 `ObstacleMap::BulletStopDistance(ox, oz, y0, slope, dx, dz, maxDist, destroyed)` = 클라 `ObstacleMap.BulletGroundStop`(바닥·낮은 엄폐물만, 벽은 기존 `RaycastBullet`): 0.1m 간격.

### 27.4 명중 검증 (11.3에 추가)
- 9번(사선) 다음 **10. 높이**: 충돌 지점까지 수평 거리 d의 탄 높이가 대상 몸통 `[대상 발 y − 0.3, 대상 발 y + 2.3]` 안이어야 한다. 대상 발 y는 위치 이력(10.5)에서 그 시각으로 되감은 값 — **위치 이력에 발 높이 추가**.
- **11. 바닥 정지**: d가 그 탄의 바닥·낮은 엄폐물 정지 거리 + 0.3보다 멀면 안 된다.
- 10·11 거부는 지연으로도 생길 수 있어 **위반으로 세지 않고 무시**(`ignoredHits`). 파괴 가능 엄폐물 피격 보고도 11을 확인한다.

### 27.5 유탄 직사
- 예약 폭발 지점 = min(벽·파괴 가능 엄폐물 거리, 바닥·낮은 엄폐물 정지 거리), 높이 = 그 지점의 탄 높이(바닥에 닿으면 바닥). 명중 보고 시 폭발은 지금과 같이 그 자리.

### 27.6 패킷 (v15)
| 패킷 | 변경 |
|---|---|
| `CS_FIRE` (3002, 29B) | 마지막 예약 바이트 → **int8 Slope** (길이 그대로) |
| `SC_FIRE` (3106, 28 → **29B**) | 끝에 **int8 Slope** |
| 버전 | `GAME_PROTOCOL_VERSION` / `NetConst.ProtocolVersion` 14 → **15** |

### 27.7 연습장 · 더미
- 연습장(오프라인)은 클라가 같은 규칙으로 판정한다(과녁 몸통 = 발 y − 0.3 ~ + 2.3, 바닥·낮은 엄폐물 정지).
- 더미는 언제나 바닥에 서 있으므로 Slope 0을 보낸다(코드 변경 없음, `SC_FIRE`는 읽지 않는다). 낮은 엄폐물 위의 사람(몸통 0.8~3.4m)도 수평 탄(1.3m)에 맞는다.

### 27.8 검증
- `node test/v15_test.js 127.0.0.1 10514`(`test/v13` 설정): 수평 탄 명중, 기울기로 높은 대상 명중/빗나감(무시·위반 아님), 아래로 쏜 탄이 바닥에서 멈춘 뒤의 명중 보고 무시, `SC_FIRE.Slope` 전달, 범위 밖 Slope 자르기.

## 28. v0.26 변경 (구현): 쿨타임 무기 · Q 무기 교체 · 기관총 제자리 사격 (프로토콜 v15 그대로)

### 28.1 탄창·재장전 → 무기별 쿨타임
- 탄 수·재장전(R)·재장전 막대·`탄/탄창` 표시를 없앤다. `weapons.txt`의 magazine·reloadMs = 0(무한), **intervalMs = 그 무기의 쿨타임**.
- 값은 예전 평균 연사(탄창 + 재장전)에 맞춘다: 권총 720ms, 샷건 900ms, 저격총 4000ms, 소총 580ms, 유탄발사기 2500ms. 기관총은 쏘는 동안 이동할 수 없으므로(28.3) 150ms(예열 1초 그대로). 수류탄은 개수 그대로.
- 쿨타임은 **슬롯(1 특수 / 2 기본)마다 따로** 돈다. 1↔2를 바꿔도 각 무기의 쿨타임은 이어서 돌고, 바꾼 직후 0.15초는 못 쏜다(예전 그대로).
- 서버(`BattleContent::SlotCooldownOk`): 쿨타임 400ms 이상 무기는 슬롯마다 다음 가능 시각을 두고, 그보다 250ms 넘게 일찍 온 `CS_FIRE`·유탄 `CS_LOB`은 위반으로 세지 않고 버린다(`ignoredHits`). 통과하면 다음 가능 시각 = max(예정, 지금) + 쿨타임. 400ms 미만은 기존 사격 토큰만 본다. 탄창 처리 코드(`magazine > 0`)는 남아 있다.
- 화면: 무기 슬롯 아랫줄 `쿨타임 N초`, 쿨타임 중에는 슬롯을 남은 만큼 위에서부터 어둡게 덮고 슬롯 위에 남은 초(0.3초 이상), 들고 있는 무기의 쿨타임이 0.4초 이상이면 조준선 바깥에 차오르는 점 고리.

### 28.2 Q = 1·2번 무기 빠른 교체
- Q: 1(특수 무기) ↔ 2(권총). 특수 무기가 없으면 아무 일 없음. 수류탄을 들고 있으면 들고 있던 총으로 돌아간다.
- 쿼터뷰 회전 보조 키는 Q/Z → **Z(왼쪽)/C(오른쪽)**. 조작 안내의 R 재장전 → Q 무기 교체.

### 28.3 기관총 제자리 사격
- 예열 무기(기관총, spinUpMs > 0)를 들고 왼쪽 버튼을 누르는 동안(예열 포함) 이동·구르기 입력을 막는다. 점프는 된다. 클라 규칙(`LocalPlayerController.StationaryFiring`)이며 서버·더미는 아직 따로 막지 않는다.

### 28.4 검증
- `node test/cd_test.js 127.0.0.1 10518`(`test/cd` 설정, 권총 720ms): 첫 발 발사, 쿨타임 중 사격 버림(킥 없음), 예정보다 250ms 안쪽으로 이른 사격은 받음.

## 29. v0.27 변경 (구현): 인벤토리·장비창·방탄복·가방·연막탄 · 섹터 60m (프로토콜 v16)

> 2026-12-12. 바닥 아이템 줍기(파밍)와 악세서리 목록은 아직 (사용자가 따로 정리). 이번 장은 그 그릇: 장비·인벤토리·가방 옮기기·사망 가방.

### 29.1 섹터 60m · 사거리
- 섹터 40m × 24×12 → **60m × 16×8** (서버 `MapConst`, 클라 `SectorGrid`·TestArena 씬). 받는 범위 3×3 = 180m 정사각형, 시야 보장 60m (평균 트래픽 약 2.25배, 밀집 시 최대치는 거의 같음).
- 총 사거리 **60m 통일**(권총·샷건·저격·기관총·소총), 유탄발사기 **55m** (곡사 = 59 − 폭발 반경 4), 수류탄 **30m**. 소총 쿨타임 **250ms**.
- 화면 구석은 60m보다 멀리 보이므로(쿼터뷰 약 68m, 숄더뷰 약 60m) 클라가 다른 캐릭터를 기준점(내 캐릭터·관전 대상)에서 수평 **58m 밖이면 숨기고 56m 안이면 보인다** (`GameController.UpdateDistanceCull`, 이름표도). 안개(두 시점 모두): 캐릭터 앞 수평 거리 40m부터 짙어져 **58m에서 다 가림**(카메라 깊이 = 카메라 거리 + 앞 거리 × cos 피치) → 흐릿하게라도 보이는 적은 사거리 60m 안이라 맞는다. 시점 전환 중에도 안개를 끄지 않고 보간(예전에는 0.3초 꺼져서 깜빡임).
- 조준경 무기 = 저격총 id 3 (`CameraRig.SniperWeaponId`, 예전 "사거리 35m 이상").
- 테스트 설정은 `test_spawn_x/z`(월드 좌표 중심)로 예전 위치를 유지한다.

### 29.2 장비 · 인벤토리
| 칸 | 내용 |
|---|---|
| 장비 W1 주무기 | 특수 총 (진열대·가방에서) |
| 장비 W2 권총 | 고정, 옮길 수 없음 |
| 장비 투척 | 수류탄 또는 연막탄 한 묶음 (3번) |
| 장비 방탄복 | Lv1~3 (29.3) |
| 장비 가방 | Lv1~3: 인벤토리 +4/+8/+12칸 |
| 인벤토리 | `inventory_base_slots`(6) + 가방 칸, 최대 32. 같은 아이템은 묶음 최대(`items.txt` stack)까지 겹침. 총은 들어가지 않는다 |
- 장비 칸마다 **악세서리 4칸** 자리(패킷에 포함, 지금은 모두 0).
- `items.txt` (`id name cat stack level v1 v2`): cat 1 총(id = 무기 id) / 2 투척 / 3 회복 / 4 방탄복(v1 감소 %, v2 내구도) / 5 가방(v1 추가 칸) / 6 악세서리. 없으면 무기표 + 붕대(20)로 기본 표. 기본: 수류탄·연막탄 3, 붕대 5, 방탄복 30~32 (20/30/40%, 100/150/200), 가방 40~42 (+4/+8/+12).
- 붕대 = 인벤토리 붕대 합 (예전 "최대 5개"는 진열대 보급량 `max_bandages`로만). 3 투척 · 4 붕대, 투척 칸이 비면 인벤토리의 같은 종류로 채운다.
- **옮기기** `CS_ITEM_MOVE{From, To, Count, ContainerId}` (3034, 9B). 위치: 0..31 인벤토리 칸, 0x3F 인벤토리 아무 곳, 0x40+e 장비 칸, 0x80+i 열어 둔 가방의 i번째, 0xFE 가방(합치거나 뒤에), 0xFF 알아서(장착·줍기·넣기). 서버가 상태를 복사해 바꾼 뒤 종류·칸 수가 맞지 않으면 되돌린다(위반 아님). 결과는 항상 `SC_INVENTORY`(가방이 바뀌면 `SC_CONTAINER_CONTENTS` 방송, 비면 제거). 가방을 벗을 때 칸이 모자라면 거부, 남으면 앞으로 당긴다.
- 예전 `CS_TAKE_ITEM`(1 총 / 3 붕대 / 4 모두)은 같은 옮기기로 처리한다(더미·[모두 갖기]).
- 시작 장비: 진영전 입장·부활 = 붕대 `start_bandages` + 투척 칸 수류탄 `respawn_grenades` + `start_items`("id:개수,..."), 생존전 대기실 = 붕대 + `br_grenades` + `br_start_items`. 진열대(진영전 본진)에는 연막탄·방탄복3·가방3도 있다(`CS_TAKE_RACK`이 아이템 id를 받는다).
- 클라 **Tab** = 장비창·인벤토리 (`InventoryUI`, 마우스 잠금 해제·사격 안 함, 이동은 됨). 가방을 F로 열면 오른쪽에 가방 칸. 끌어서 옮기기, 오른쪽 클릭·두 번 클릭 = 알아서, 가방 창 빈 곳에 놓으면 넣기, [모두 갖기]. 연습장은 보기만(진열대 F로 장비).

### 29.3 방탄복
- 받는 피해(총·폭발, 빈사 체력 제외) × (100 − v1)%, 최소 1. 내구도는 **줄이기 전 피해**만큼 줄고 0이면 효과 없음(입은 채로 남음). 내구도가 바뀌면 본인에게 `SC_EQUIP_DUR{Slot, Id, Dur}`(3160, 6B). 자기장 피해는 줄이지 않는다.
- HUD: HP 바 위 파란 내구도 막대 + "방탄복 LvN".

### 29.4 사망 가방
- 쓰러져 죽으면 그 자리에 **가진 것 전부**(주무기·투척·방탄복·가방·인벤토리, 권총 제외) 가방. 진영전 `bag_lifetime_ms`(60초, 0 = 가방 없음), 생존전 `br_bag_lifetime_ms`(0 = 판 끝까지). 여는 방법(F 1초)·시야(3×3)는 예전과 같다.
- `SC_CONTAINER_CONTENTS` = `UINT32 Id, BYTE N, {BYTE Id, Count, WORD Dur}[N]` (최대 40묶음). 총의 Dur = 남은 내구도(무기표 durability, 지금은 0).

### 29.5 연막탄
- `weapons.txt` id 8 kind **3**: 사거리 30, 반경 6m, 착탄 0.5초 뒤 연기, 지속 `smoke_ms` 20초. 투척 칸에 장착해 수류탄처럼 던진다(`CS_LOB`, 벽 규칙 같음).
- 서버: 피해·넉백 없음, 방 전체에 `SC_SMOKE{Id, X, Z, Y, Radius, StartMs, EndMs}`(3161, 24B), 입장 때 진행 중인 것. 판정은 바꾸지 않는다(탄은 연기를 지난다).
- 클라: 회색 연기 덩어리(`SmokeCloud`), 연기 너머 적은 이름표·체력·조준선 빨강이 없다. 더미: 연기를 지나는 시선은 막힌 것으로 본다(겨냥·사격 안 함).

### 29.6 기타
- 구르기 횟수·쿨타임 없음(`stamina_roll` 0, 게이지 숨김).
- 유탄 곡사를 누르고 있는 동안(0.2초 이후) 이동·구르기 불가 (클라).
- 프로토콜 v16: 위 패킷 + `SC_ITEM_DEFS`(3159, `{Id, Cat, Stack, Level, WORD V1, V2}`, 입장 때), `SC_INVENTORY` = `BYTE Equipped, BYTE Capacity, {BYTE Id, Count, WORD Dur, BYTE Acc[4]}[5], BYTE N, {BYTE Slot, Id, Count, WORD Dur}[N]`.

- 안개 색 **#D9D9D9**, 카메라 배경도 같은 색 단색(Skybox 대신, `CameraRig.FogColor`·TestArena 씬): 먼 지형이 배경에 그대로 녹아든다.

### 29.7 검증 (Linux 스텁)
- 새 `node test/v16_test.js 127.0.0.1 10519` (`test/v16`): 아이템 표·칸 수·장비 옮기기·가방 벗기/입기·칸 밖 거부·권총 고정·연막탄(SC_SMOKE, 피해 없음, 칸 비움)·방탄복 피해 20→14·내구도 소진·사망 가방 내용·가방에서 장착/모두 갖기·부활 장비. 통과.
- 기존 run·obs·cover·spawn·v11·v12·v13·v13_blast·v15·cd·br·party·fill·downed 통과. item은 에어드랍 위치 2건(예전부터). v10은 탄창 폐지(28장) 뒤로 쓰지 않음. 더미 하네스 생존전 70초 보정 0·킥 0.

## 30. v0.28 변경 (구현): 슬라이딩 · 걷기 7 m/s · 점프 7/20 (프로토콜 v16 그대로)

> 2026-12-17. 주인공 펭귄이 배로 미끄러져 빨리 이동한다 → 생존전 맵을 키울 수 있게 (이동 수단 대신). 패킷은 바뀌지 않는다 (`SC_ENTER_GAME`의 `sprint_multiplier`를 슬라이딩 최대 배율로 쓴다).

### 30.1 수치
| 설정 (`game_config.txt` / `GameSession`) | 이전 | v0.28 |
|---|---|---|
| `move_speed` | 9 | **6** m/s |
| `sprint_multiplier` | 1 | **2.3334** (슬라이딩 최대 14 m/s) |
| `jump_velocity` / `gravity` | 9.5 / 30 | **7 / 16.33** (최고 1.5m 그대로, 체공 0.63 → 0.86초로 느리게) |
- 구르기는 거리 고정(`roll_distance` 7.2m · 0.4초)이라 그대로.
- 클라 전용 슬라이딩 수치(`GameSession`): 시작 `SlideStartSpeed` 4 m/s(걷기보다 느림, 무기 배율로 걷기가 더 느리면 걷기) · 가속 `SlideAccel` 2.5 m/s²(W, 4 → 14까지 4초) · 손 뗌 감속 `SlideCoastDecel` 1.5 · 브레이크 `SlideBrakeDecel` 14 · Shift 뗀 뒤 감속 `SlideExitDecel` 20 · 회전 `SlideTurnDegPerSec` 120°/초(속도 `SlideFullTurnSpeed` 4 m/s 이상에서 최대, 멈춰 있으면 돌지 않음).
- 높이 공통 벡터(`test/height_vectors.json`)를 7/16.33으로 다시 만들었다. `v13`·`v15` 테스트 설정은 경로가 9.5/30 기준이라 그 값을 설정에 고정했다.

### 30.2 조작 (자동차식)
- **Shift 누르는 순간 = 구르기**(예전과 같음). **계속 누르고 있으면** 구르기가 끝난 뒤 4 m/s에서 **슬라이딩** 시작(땅에서, 이동 입력이 있을 때. 구르기를 못 하는 상태(공중)여도 착지하면 시작).
- 슬라이딩 중: **W 가속 · S 브레이크(멈추면 그대로 엎드려 있음, 후진 없음) · 아무것도 안 누르면 천천히 감속 · A/D 방향 전환**. 공중(점프)에서는 속도가 그대로이고 방향만 돈다. 벽에 막히면 막힌 성분만큼 느려지고 벽을 따라 미끄러진다.
- Shift를 떼면 걷기 속도 × 1.05가 될 때까지 진행 방향으로 빠르게 감속(꼬리), 그 뒤 걷기.
- 터치: 이동 스틱을 끝까지 밀면 슬라이딩, 스틱 방향으로 돈다.
- 무기 이동 배율·민병대 배율은 슬라이딩 속도에도 곱한다(서버 최대 속도 = 걷기 × 무기 × 민병대 × `sprint_multiplier`).
- 붕대 사용·빈사·낙하·넉백·기관총 사격(제자리) 중에는 슬라이딩하지 않는다.

### 30.3 사격 제한
- 슬라이딩 중과 꼬리 동안 **사격·유탄·투척 불가**(클라 `LocalPlayerController.SlideBlocksFire`, 조준선도 숨김). 슬라이딩을 시작하면 누르고 있던 곡사·투척과 기관총 예열이 풀린다.
- 서버: 마지막 `CS_MOVE` 속도가 **걷기 × 무기·민병대 배율 × 1.3**을 넘고 그 이동을 300ms 안에 받았으면 `CS_FIRE`를 **위반으로 세지 않고 버린다**(`GamePlayer.lastMoveSpeed`, 구르기·부활·빈사 때 0). 클라는 걷기 × 1.05 이하에서만 쏘고 그 순간 이동을 바로 보내므로(감속 20 m/s² × 50ms 간격 → 마지막 보고 ≤ 8.35 m/s) 정상 플레이에서는 버려지지 않는다.

### 30.4 화면
- **슬라이딩 중에는 숄더뷰**(`CameraRig.ForceShoulder`, E 설정과 무관). 쿼터뷰에서 들어가면 진행 방향(`SlideYaw`) 뒤(피치 3°)에서 시작하고, 그 뒤로는 **마우스로 자유롭게 둘러본다**(진행 방향은 A/D로만 바뀐다, 2026-12-17 — 처음의 진행 방향 되돌리기는 좌우로 일정 각도 이상 못 돌게 만들어 없앰). 카메라는 어깨 옆이 아니라 캐릭터 바로 뒤, 1.5m 더 멀리(0.3초에 걸쳐). 저격총 조준경은 쓰지 않는다. 슬라이딩이 끝나면 E 설정 시점으로 돌아간다(쿼터뷰로 돌아오면 진행 방향 그대로).
- 자세: 0.15초에 걸쳐 진행 방향으로 80° 엎드리고 몸을 0.45m로 낮춘다(`CharacterView.Sliding`), 땅에 닿아 있으면 0.12초마다 눈가루(먼지). 몸·조준 방향 = 진행 방향(`CS_MOVE.Aim`).
- 원격: 보고 속도가 걷기 × 1.15를 넘으면 슬라이딩 자세(민병대 가속 중 제외, `RemoteCharacter`).
- **기울기**: 좌우로 돌 때 도는 쪽으로 썰매처럼 기운다 — 진행 방향이 도는 빠르기(°/초) × 0.21, **최대 25°**(A/D 최대 회전 120°/초 ≈ 25°), 진행 방향 축으로 피벗을 돌리고 부드럽게(1 − e^−10t) 따라간다(`CharacterView.UpdateSlideLean`, 로컬·원격 같은 식).
- 원격 보간은 그대로(보정 오차 감쇠 0.08초). 슬라이딩은 방향이 천천히 바뀌어 직선 보간 오차가 작다. 화면 보정을 더 느리게 하면 그린 위치와 판정 위치(`hit_tolerance` 1m)가 벌어지므로 늘리지 않았다.

### 30.5 검증 (2026-12-17, Linux 스텁)
- 새 테스트 `test/v17` 10520 `node test/v17_test.js 127.0.0.1 10520`: 14 m/s 이동 보정 없음 · 그 직후 사격 버림 · 멈춘 뒤 사격 발사 · 17 m/s 이동 보정 · 킥 없음 — 통과.
- `v13`·`v13_blast`·`v15`·`cd`·`v16`·`br` 통과.
- 클라: 클라우드 csc로 컴파일 확인(오류는 기존과 같은 참조 DLL 문제뿐). Unity 컴파일·높이 벡터·실제 조작감은 Windows에서 확인 필요.

## 31. v0.29 변경 (구현): 남극 맵 1320×1320m (프로토콜 v16 그대로)

> 2026-12-23. 게임 맵을 v11 섬 맵(960×480)에서 생존전용 남극 맵으로 바꿨다. 22장의 맵 크기·거점 13개·연결표 서술과 충돌하면 이 장을 따른다.

### 31.1 맵
| 항목 | 값 |
|---|---|
| 월드 | **1320×1320m**, 섹터 60m × 22×22 (슬라이딩 14 m/s로 가로 약 95초) |
| 원본 | `map/antarctic/antarctic_v1.json` → `bake_antarctic.py`(판정·배치·지명 표·검수) + `build_models.js`(모델) → `out/` |
| 지형 | 완전 평지. 바깥은 바다, 균열(물) 3곳·다리 4개·얼음 호수 1곳 |
| 실내 건물 | 17채, **천장 없음**(지붕 숨김 처리 필요 없음). 벽 두께 2m·높이 7m, 문·틈 7m 이상 |
| 랜드마크 | 상: 중앙 연구기지(본관 120×80)·대형 막사(126×70)·좌초한 쇄빙선(160×38) / 중 10곳 / 하 2곳 |
- 실내 벽·벽 오브젝트는 회전할 수 있다(칸 단위로 판정). 상자(파괴 가능, 8×8m, hp 80)는 회전하지 않는다.
- 파밍 지점 2,400개(`out/loot_points.json`)는 데이터만 있고 바닥 아이템 구현은 아직이다.

### 31.2 크기·지명 표
- 맵 크기의 원본은 지명 표다: 서버 `WarMapData.h`(→ `MapConst`), 클라 `WarMapData.cs`(→ `SectorGrid`·`ObstacleMap`). 굽기 끝의 `export_regions.py`가 둘 다 만든다. 직접 고치지 않는다.
- 지명 15곳 = 거점 15곳. 위치 표시는 가장 가까운 지명(`RegionLabel`). 진영전(보조 모드)은 새 연결표를 쓴다: 본진 L = 얼음 미로, R = 연료 저장소(원본 `war`).
- `br_zone` 7단계 약 12분(반지름 480 → 330 → 215 → 130 → 70 → 30 → 0m, `out/zone.json`), 대기실 `br_lobby_x/z` 690/268(활주로).

### 31.3 클라
- `MapV11Builder`(이름만 예전 것): `models.json` → `Assets/MapAssets/Antarctic/`의 메시·프리팹·대응표. 모델은 모두 머티리얼 하나(팔레트 텍스처)를 쓴다. 대응표에 다른 폴더의 에셋을 넣은 칸은 덮어쓰지 않는다.
- 물은 y −2.5m, 땅 가장자리에 빙붕 옆면(`IceEdge`). 파괴 가능 상자는 `Resources/Map/CoverCrate` 모델(높이 2.4m).
- 미니맵 색: 얼음 바탕·짙은 물.
- `HeightVectorTest.RunBatch`는 맵을 먼저 적용한다(벡터가 게임 맵의 눈 방벽 (1040,955)을 쓴다).

### 31.4 옛 테스트
- 서버 기능 테스트(v8~v17)는 v11 맵 좌표로 짜여 있다 → 컴파일 옵션 `BLOCKOV_MAP_V11`(`WarMapDataV11.h`)로 만든 서버로 돌린다. Windows는 `x64/TestV11/GameServer.exe`(`Claude outputs/build_v18.bat`이 만든다), Linux 스텁은 `-DBLOCKOV_MAP_V11`.

### 31.5 검증 (2026-12-23, Linux 스텁)
- 새 테스트 `test/v18` 10521 `node test/v18_test.js 127.0.0.1 10521`(기본 빌드): 바닥 높이 해시, 거점 15곳, 본관 벽·문 통과, 1320m 비행 경로·착지, 자기장, 판 종료 — 통과.
- `BLOCKOV_MAP_V11` 빌드로 v17·v16·v15·cd·br·v13·v13_blast·v11·v12 통과. 더미 하네스 12명 생존전 판 2번: 끼임 0, 보정 0.
- 클라: 클라우드 csc로 확인(참조 DLL 문제만 남음). Unity 적용·화면은 Windows 빌드에서 확인 필요.

## 32. v0.30 변경 (구현): 구르기 = 방향키 두 번 · 슬라이딩 +30%·속도감 · 펭귄 애니메이션 수정 (프로토콜 v16 그대로)

> 2026-12-23. 30장(슬라이딩)의 조작·수치 가운데 아래와 다른 부분은 이 장을 따른다.

### 32.1 조작
- **구르기 = 같은 방향키(WASD)를 0.22초(`GameSession.DoubleTapSeconds`) 안에 두 번**. 사이에 다른 방향키를 누르면 처음부터 다시 센다. 방향은 두 번째로 누른 순간의 이동 입력(함께 누른 키 포함, 카메라 기준). 슬라이딩 중(감속하는 꼬리 포함)에는 세지 않는다. 터치는 구르기 버튼 그대로.
- **Shift = 슬라이딩만**. 이동 입력이 있으면 누르는 즉시 시작(구르는 중이면 끝난 뒤). A·S·D로 출발하면 누른 키를 바꿀 때까지는 그 방향으로 가속하고, 바꾼 뒤부터 W 가속·S 브레이크·A/D 회전이다.

### 32.2 수치
| 항목 | v0.28 | v0.30 |
|---|---|---|
| 구르기 시간 `roll_ms` / `RollSeconds` | 400ms | **600ms** (단계 비율은 32.5) |
| 구르기 거리 `roll_distance` / `RollDistance` | 7.2m | **9m** |
| 슬라이딩 최대 (`sprint_multiplier`) | 14 m/s (2.3334) | **16 m/s (3.2, = 5 × 3.2)** |
| 시작 속도 `SlideStartSpeed` | 4 | **2 m/s** |
| 가속 | 2.5 고정 (4초) | 가속도(m/s²) = (`SlideAccelBase` 0.824 + `SlideAccelGrow` 0.0981 × (속도 − 2)) × `SlideAccelMult`(아이템용, 기본 1). **시간은 정하지 않는다**: 기본값이면 최고 속도까지 10초(2초 3.8, 4초 6.0, 7초 10.3), 가속도·최고 속도가 바뀌면 시간도 바뀐다 |
| 이동 속도 `move_speed` | 6 | **5 m/s** (12-24) |
| 브레이크 / Shift 뗀 뒤 감속 | 14 / 20 | 18 / 26 |
- 더미 `dummy_config.txt`의 `roll_ms`·`roll_distance`도 같은 값.

### 32.3 속도감 연출 (내 화면만, 세기 = `CameraRig.SlideSpeed01`: 14 m/s(`SlideFxFrom`)에서 0 → 16 m/s(`SlideFxFull`)에서 1)
- 카메라: 시야각 60 → 최대 80°, 1.2m 더 뒤로, 최대 5cm 떨림. 출발 순간 시야각이 넓어지던 연출은 없앰(출발이 빨라 보여서).
- 원격 화면의 슬라이딩 판정(`RemoteCharacter.LooksSliding`): 걷기 × 1.15 초과, 또는 걷기보다 느린데 보는 방향 = 가는 방향. 패킷에 표시가 없어 움직임으로 알아낸다.
- `SlideFx`: 화면 가장자리 속도선(가운데 33%는 비움), 바람 소리 `sfx_slide_loop`(음량·높이가 속도를 따라감).
- 눈가루(`CharacterView.SlidePuff`): 흰색, 빠를수록 자주·크게, 도는 쪽 바깥으로 튐. 원격 캐릭터는 0.12초마다 하나.

### 32.4 펭귄 애니메이션
- **원인**: 클립 14개 중 13개는 예전 펭귄(V1) 뼈대로 만든 파일이다(뼈 길이 0.65~3.65배, 기본 회전 12~180° 차이). 모델을 V2로 바꾼 뒤에도 가져오기가 V2 아바타를 복사(CopyFromOther)해서 근육값이 틀어졌다 → 꼬임·기울어짐. V2로 만든 `Rifle_Aiming_Idle`만 정상이라 쏠 때마다 두 자세가 섞여 움찔거렸다.
- **가져오기**: 클립마다 자기 뼈대로 아바타를 만든다(CreateFromThisModel). **CopyFromOther로 되돌리지 말 것.** `CharacterModel.YawOffset` 350 → 0.
- **컨트롤러**: Base(온몸 이동·점프·사망·슬라이딩) / Upper(두 팔, 무기 교체만: 총을 내린 자세 `Stow_*`를 0.15초 내림 → 모양 바꿈 → 0.22초 올림, 쏘면 바로 끝냄) / Recoil(더하기: Fire·Hit). 팔만 다른 클립으로 덮어쓰지 않는다. 반동은 쏘는 프레임에 `Animator.Play`로 처음부터 재생하고, 쿨타임이 클립(0.267초)보다 짧은 무기는 빨리 재생한다. 시점 전환은 정지 자세 블렌드(`AimBlend` 0.3초).
- **슬라이딩**(엎드리기 0.32초 → 루프 → 일어나기 0.36초): 루트 방향·높이를 포즈에 굽는다. 전에는 굽지 않아 엎드릴 때 선 높이에 떠 있고 일어날 때 파묻혔다. Shift를 떼는 순간 일어나기가 시작된다. 슬라이딩 중 점프는 엎드린 채 뛰고 점프 동작을 예약하지 않는다.
- **걷기 발 구르기**: 재생 속도 = 실제 이동 속도 × `CharacterModel.WalkPlaybackPerMps`(0.48, 5 m/s에서 초당 2.4바퀴). 이동 속도가 아이템·무기로 바뀌면 따라간다.
- **투척**(수류탄·연막탄): Throw 레이어(상체만, 걸으면서 가능). 좌클릭을 누르는 동안 팔을 뒤로 젖히고(`ThrowReady`), 떼면 던진다(`Throw` 0.5초, 0.08초에 손을 놓음). 다른 사람은 `SC_LOB`를 받을 때 던지는 동작만. 원본 `Assets/PenguinAnimSources/Penguin_Grenade_Throw.fbx`.
- 명령줄 WebGL 빌드(`BlockovBuild.ImportAndBuildWebGL`)가 컨트롤러를 다시 만들고, 아바타를 만들지 못한 클립이 있으면 빌드를 실패시킨다.

### 32.5 구르기 단계 (비율)
| 단계 | 시간 비율 | 0.6초 기준 | 이동 | 동작 |
|---|---|---|---|---|
| 돌진 `RollDashTime` | 1/3 | 0.2초 | 거리의 절반 `RollDashDist` | 엎드리기 |
| 미끄러지며 일어나기 | 남은 2/3 | 0.4초 | 나머지 절반 | 배가 닿으면 바로 일어나기 (루프 없음) |
- 제자리에 멈춰 있는 시간은 없다. 구르기가 끝날 때까지 이동한다.
- 시간·거리만 바꾸면 단계는 비율로 따라간다. 비율은 클라 `GameSession.Roll*`와 서버 `GameProtocol.h`의 `ROLL_*` **두 곳을 같게** 바꾼다.
- 앞구르기 회전은 없앴다. 슬라이딩과 같은 클립을 단계 시간에 맞는 속도로 재생하고(`CharacterModel.SetSlideTiming`), 몸은 앞 2/3 동안 구르는 방향을 보고 마지막 1/3에 조준 방향으로 돌아온다(`RollFaceEnd`). 구르는 동안 시점은 바뀌지 않는다.
- 서버 위치 이력과 원격 스냅샷은 단계가 꺾이는 점마다 기록한다 → 되감기 판정과 화면이 같은 움직임을 따른다.
- 구르는 0.6초 동안 이동·사격 불가는 예전과 같다. 벽에 막혀 거리가 짧아져도 시간은 같다.
- 아이템으로 사람마다 시간이 달라지면 `SC_ROLL`에 구르기 시간을 추가해야 한다(지금 원격 화면은 상수 `RollSeconds`를 쓴다). 거리는 도착점으로 전달되므로 그대로 된다.

### 32.6 검증 (2026-12-23)
- Linux 스텁: `test/v19` 10522 `node test/v19_test.js 127.0.0.1 10522`(16 m/s 보정 없음, 21 m/s 보정, 구르기 0.6초·9m), v17·v13·v12·cd 통과.
- 클립을 Blender로 V2 모델에 입혀 비교: 지금 방식은 꼬임, 자기 뼈대 기준은 정상. **Unity에서의 실제 화면은 아직 확인하지 않음.**

## 33. v0.31 변경 (구현): 무기 18종 · 체력 300 · 악세서리 · 상태 이상 · 생존전 바닥 아이템 (프로토콜 v17)

> 2026-12-24. 이 장이 5·6·20·28·29장과 충돌하면 이 장을 따른다. 데이터: `server/GameServer/weapons.txt`·`items.txt`·`loot.txt`, 파밍 지점 `map/antarctic/out/loot_points.txt`(굽기가 만든다).

### 33.1 무기군 · 밸런스 (체력 300)
- 무기군 6 × 접두어 3(화력 100번대 / 균형 1~6 / 속사 110번대). `weapons.txt` 마지막 열 `class` = 무기군, 조준경·소리·모양·자세·전용 악세서리가 이 값을 따른다. `SC_WEAPON_DEFS`의 kind 바이트 위 4비트로 보낸다.
- 사거리는 모두 60m (유탄 곡사 = 59 − 폭발 반경). 예열 없음.
- 기관총 = 같은 접두어 소총과 피해가 같고 쿨타임이 절반, 쏘는 동안 제자리(클라 규칙). 권총 = 다 맞히면 같은 접두어 소총보다 DPS 약 8~10% 높음 (탄속 100·탄 반지름 0.15로 맞히기 어렵게). 저격총 ±30°는 조준경 없이 쏠 때만.
- **한 발로 죽지 않는다**: 악세서리 두 칸 최강 조합 × 경량 방탄판(+10%) × 총잡이 첫 발 + 기폭까지 해도 최대 285 (화력 산탄총). 서버가 시작할 때 `WeaponTable::OneShotCheck`로 검사해 넘으면 `[weapons] ... one shot` 경고.

| id | 이름 | 피해 | 쿨타임(초) | DPS | 흔들림 | 이동 |
|---|---|---|---|---|---|---|
| 105 | 화력 소총 | 40 | 0.34 | 118 | ±2° | -10% |
| 5 | 균형 소총 | 25 | 0.2 | 125 | ±2° | -5% |
| 115 | 속사 소총 | 18 | 0.14 | 129 | ±2° | +0% |
| 104 | 화력 기관총 | 40 | 0.17 | 235 | ±3° | -25% |
| 4 | 균형 기관총 | 25 | 0.1 | 250 | ±3° | -20% |
| 114 | 속사 기관총 | 18 | 0.07 | 257 | ±3° | -15% |
| 101 | 화력 권총 | 80 | 0.62 | 129 | ±1° | +5% |
| 1 | 균형 권총 | 54 | 0.4 | 135 | ±1° | +10% |
| 111 | 속사 권총 | 36 | 0.26 | 138 | ±1° | +15% |
| 102 | 화력 산탄총 | 46×5 | 1.5 | 153 | 퍼짐 12° | -5% |
| 2 | 균형 산탄총 | 34×5 | 1 | 170 | 퍼짐 12° | +0% |
| 112 | 속사 산탄총 | 22×5 | 0.6 | 183 | 퍼짐 12° | +5% |
| 103 | 화력 저격총 | 230 | 3.2 | 72 | ±30° | -20% |
| 3 | 균형 저격총 | 160 | 2.2 | 73 | ±30° | -15% |
| 113 | 속사 저격총 | 105 | 1.3 | 81 | ±30° | -10% |
| 106 | 화력 유탄발사기 | 180 | 2.7 | 67 | ±1° | -15% |
| 6 | 균형 유탄발사기 | 140 | 2 | 70 | ±1° | -10% |
| 116 | 속사 유탄발사기 | 100 | 1.35 | 74 | ±1° | -5% |

- 유탄 폭발 반경: 화력 4.5 / 균형 4 / 속사 3.5m. 수류탄 중심 220.
- 체력 300에 맞춰 바꾼 설정: `max_hp` 300, 빈사 300(초당 18 감소)·부활 90, 영역 회복 6, 자기장 피해 ×3, 파괴 가능 엄폐물이 받는 피해 ×0.33(`cover_damage_mult`), 방탄복 -10/-20/-30%·내구도 300/450/600.

### 33.2 상태 이상
- 화상: 중첩 상한 5. 1초마다 화상 수만큼 피해(`burn_damage` 1)를 입고 1 줄어든다. 방탄복에 줄지 않음. 기폭 추가 피해도 줄지 않음.
- 둔화: 끈끈이·테이저 각각 0.5초, 다시 맞으면 시간만 갱신, 둘 다 걸리면 강한 쪽만. 이동 속도는 클라가 적용한다(서버는 검사하지 않음).
- `SC_STATUS`(3164, 본인).

### 33.3 장비 칸 · 조작
- 장비 8칸: W1·MAIN2 주무기 / W2 권총(바꾸기만, 버릴 수 없음) / 투척 / 방탄복 / 가방 / 보조장비 2칸. 슬롯 번호는 1 주무기1, 2 권총, 4 주무기2 (예전 번호 유지).
- 악세서리 칸: 총 2, 방탄복 1, 가방 1. 같은 효과 두 개 불가(등급이 달라도), 직사포 + 곡사포 불가. 보조장비는 같은 부위(지느러미·발·부리·깃털) 두 개 불가. 총을 버리거나 바꾸면 끼운 악세서리가 따라간다.
- 키: 1·2 주무기, 3 권총, 4 투척, 7 물고기 · 8 오징어 · 9 새우, Q 방금 들었던 총, F 줍기, Tab 창(창 밖에 놓기 = 버리기).
- `CS_ITEM_MOVE` 위치 추가: 0x60 + 장비칸×4 + k 악세서리 칸, 0xFC 바닥.

### 33.4 악세서리 · 방탄판 · 가방
- 효과 번호 `FX_*`(`GameProtocol.h` = 클라 `GameSession.Fx`), 수치는 `items.txt` v2. 여러 배율은 곱한다. 수치 계산은 서버 `WeaponTable::Stats` = 클라 `GameSession.StatsOf`(같은 식, 함께 고칠 것).
- 방탄판은 방탄복을 입고 있는 동안 (내구도 0이어도) 적용.

### 33.5 보조장비
- 서버가 검사: 최고 속도·걷기(속도 검사), 구르기 거리·오리발, 부리, 깃털. 클라만: 슬라이딩 가속, 취식보행.
- 배치기: 걷기 × 1.5보다 빠르게 부딪힌 적 하나에게 50, 1초에 한 번.

### 33.6 소모품 (`CS_USE_ITEM`)
| 이름 | 회복 | 사용 | 최대 소지량 |
|---|---|---|---|
| 물고기 (7) | 75 | 3초 | 5 |
| 오징어 (8) | 300 | 6초 | 2 |
| 새우 (9) | 20초 동안 120 | 1.5초 | 3 |

- 최대 소지량은 가방 악세서리로 늘어난다. 넘치면 발밑에 떨어진다. 체력이 가득이면 먹을 수 없다.

### 33.7 생존전 바닥 아이템
- 판 시작에 파밍 지점 2,400곳마다 `loot.txt`로 한 번 굴린다: 빈 곳 하 35·중 15·상 0%, 묶음 무게, 등급별 레벨 비율. 약 2,000개(총 약 570자루).
- 3×3 섹터 시야: `SC_GROUND_CREATE`(3162, 14B × 최대 36)·`SC_GROUND_DELETE`(3163, 0개 = 전부). 줍기 `CS_PICKUP`(3035, 2.5m + 여유 1m) = 알아서 장착, 자리가 없으면 인벤토리, 주무기 두 칸이 차 있으면 들고 있는 것과 바꾸고 원래 것은 바닥에.
- 더미는 줍지 않는다: 바닥 아이템 패킷을 보내지 않고, 판 시작에 무작위 주무기 하나를 준다(`br_dummy_guns`). 진영전에서 버린 것은 60초 뒤 사라진다.
- 클라 `GroundItemManager`: 45m 안의 것만 모양을 만든다. 모양 = 카메라를 보는 아이콘(총 1.15m, 나머지 0.85m) + 받침. 아이콘 87종은 `Tools/icons/build_icons.py`가 `items.txt`에서 만든다(`Resources/Icons/item_icons.png`). 테두리·칸 수 = 등급(하 흰색 1 · 중 하늘 2 · 상 금색 3), 바탕판 = 악세서리 종류(무기 보라 · 방탄복 파랑 · 가방 갈색 · 보조장비 초록). 악세서리 오른쪽 아래 작은 동그라미 = 끼우는 곳(총알 세 발 = 아무 총, 총 종류 6, 방탄복, 가방, 지느러미·발·부리·깃털). 연습장 오른쪽 아래 구석(사격선 옆)에 모든 아이템을 전시한다(`PracticeRange.BuildGroundItems`, 줍기 없음, 2.5m 안에서 이름·설명).

### 33.8 검증 (2026-12-24, Linux 스텁)
- 새 테스트 `v20_test.js`(판 시작·줍기·버리기)·`v20_gear_test.js`(악세서리·상태 이상·소모품·방탄복·보조장비), 포트 10523, 남극 맵 기본 빌드. 기존 v19·v18·v17·v16·cd·v15·v13·v13_blast·br·v12 통과. 더미 60명 생존전 반복: 킥 0, 보정 수 이전과 같음.
- 클라는 컴파일 확인만. **Unity 화면·실제 플레이는 미확인.**

## 변경 이력

- v0.31 (2026-12-24): 무기군 18종(화력/균형/속사)·체력 300 밸런스·한 발 처치 없음, 주무기 2칸·보조장비·악세서리 58종, 화상·둔화, 물고기·오징어·새우, 생존전 바닥 아이템, 프로토콜 v17 (33장).- v0.30 (2026-12-23): 32장 (구르기 = 방향키 두 번·0.6초·9m·2단계 비율, 슬라이딩과 같은 동작, Shift = 슬라이딩만, 슬라이딩 최대 16 m/s·속도감 연출, 펭귄 클립 아바타·컨트롤러·슬라이딩 클립 수정, `v19_test.js`).
- v0.29 (2026-12-23): 31장 (게임 맵 = 남극 맵 1320×1320m·섹터 22×22, 지명 15곳, 천장 없는 실내 건물, 모델·대응표, 자기장 7단계 12분, 옛 테스트는 `BLOCKOV_MAP_V11` 빌드, `v18_test.js`).
- v0.28 (2026-12-17): 30장 (슬라이딩: Shift 길게, 자동차식 W 가속·S 브레이크·A/D 회전, 최대 14 m/s, 사격 불가·서버는 걷기 × 1.3 초과 이동 중 사격 버림, 슬라이딩 중 숄더뷰·자유 둘러보기. 걷기 9 → 6 m/s, 점프 9.5/30 → 7/16.33(높이 1.5m 그대로), `v17_test.js`).
- v0.27 (2026-12-12): 29장 (프로토콜 v16: 섹터 60m·사거리 60m·유탄 55m·수류탄 30m·소총 250ms·구르기 제한 없음, 장비창·인벤토리·방탄복·가방·악세서리 칸 자리·사망 가방 전 소지품·연막탄, `v16_test.js`).
- v0.26.1 (2026-12-12): 쿼터뷰 카메라 피치 30 → 25°(`CameraRig.Pitch`, TestArena 씬). HUD 카툰 스타일 개편(12.3) — 좌상단 생존·처치 알약, 상단 나침반, 우상단 미니맵 + 자기장 타이머 알약, 하단 HP 바, 우하단 무기 카드 4장, 좌하단 파티 카드, 조작법은 H로 켜고 끔.
- v0.26 (2026-12-12): 28장 (탄창·재장전 폐지 → 무기별·슬롯별 쿨타임(서버 `SlotCooldownOk`), Q 무기 교체·Z/C 회전, 기관총 사격 중 이동 불가, `cd_test.js`). 24.1 숄더뷰 진입 = 지금 화면 방향, 숄더뷰 카메라 5/1.2/1.8·바닥 위로 암 줄이기, 생존전은 나 말고 모두 적(이름 숨김·빨강·클라 명중 판정).
- v0.25 (2026-12-11): 27장 (프로토콜 v15: 탄 높이 판정 — `CS_FIRE` 예약 바이트 = Slope, `SC_FIRE` + Slope, 위치 이력에 발 높이, 바닥·낮은 엄폐물 정지, 몸통 높이 명중 검증, 유탄 직사 바닥 폭발, 쿼터뷰 바닥 조준 = 수평 / 숄더뷰 = 실제 각도, `v15_test.js`).
- v0.24.9 (2026-12-11): 연습장 과녁 5 → 10개: 상자 위 1.1m 2개·계단 위 1.2m·벽 위 7m·기둥 위 7m(벽 앞면 바로 안쪽, 조준 연습용 — 실전에서는 벽에 설 수 없음). 연습장 탄 판정에 높이 추가(탄 연출 높이가 과녁 발 ~ 발 + 2m를 지나야 명중), 폭발 거리는 과녁 발 높이 + 1m 기준.
- v0.24.8 (2026-12-11): 올라설 수 없는 벽 최소 높이 5 → 7m(클라 `ObstacleMap.BlockingWallMinHeight` = 서버 `ObstacleMap::LobWallHeight`, 곡사 벽 판정도 7m, 맵 다시 적용 필요), `v13_blast_test.js` 벽 넘기 경우를 25m 투척으로.
- v0.24.7 (2026-12-11): 곡사·투척 착탄을 포물선 높이로 판정(유탄은 벽면에 맞은 높이에서 폭발, 수류탄은 벽에 맞고 바닥으로 떨어짐)(서버 `ObstacleMap::LobLanding(ax, az, ay, …)` = 클라 `ObstacleMap.LobLanding(a, b, ay)`): 벽 칸을 5m보다 낮게 지나면 벽 앞에 떨어지고 높게 지나면 넘어감. 화면 포물선도 같은 높이 식(벽을 넘기 위해 따로 높이던 것 제거). `v13_blast_test.js`에 "낮게 지나면 벽 앞" 추가.
- v0.24.6 (2026-12-11): 클라: 수류탄을 무기처럼(3으로 들면 손에 수류탄, 좌클릭 누르는 동안 조준 방향 궤적·착탄 거리 4m ↔ 최대 거리, 떼면 투척, 다 쓰면 총으로, 착탄 범위 원·위험 원 없음). 올라설 수 없는 벽(벽·숲 오브젝트·고지 절벽·연습장 벽)은 화면 높이 5m 이상(맵 다시 적용 필요), 조준 레이캐스트 벽 높이 6m, 벽을 넘는 곡사는 포물선 높이 7m 이상. 시점 전환을 캐릭터 기준 궤도 보간(피벗·방향·피치·거리 로그·옆 이동·시야각, 0.3초 4차 ease-out)으로, 쿼터뷰로 돌아오면 숄더뷰 방향 유지.
- v0.24.5 (2026-12-11): 케로로팡팡 협동전 영상 기준 클라 조정(프로토콜 변경 없음): 쿼터뷰를 원근으로(피치 35° 정사영 → 20°·세로 시야각 40°, 대상 자리 화면 세로 절반 = Zoom이 되는 거리, 카메라 기준 거리 + 40~55m 안개), 숄더뷰 거리 2.5m·오른쪽 1.1m·높이 1.4m·기본 피치 3°, 전환 0.25초 ease-out, 십자선 흰 네 조각 원 + 안쪽 눈금 + 가운데 작은 십자(적·과녁 위 빨강), 기관총 큰 별 모양 총구 불꽃 + 탄피(소총·권총도 탄피), 저격총 분홍 빛줄기 궤적 0.8초 + 끝점 번쩍임, 기관총 연사 간격 100 → 120ms(`weapons.txt`).
- v0.24.4 (2026-12-11): 곡사·투척이 벽을 넘어간다(서버·클라 `LobLanding`, `v13_blast_test.js`에 벽 넘기·벽 칸 목표 추가). 클라: 곡사 거리 주기 1.2 → 2.4초, 키 3 수류탄(유탄발사기처럼 짧게 = 커서 지점, 길게 = 거리가 오가다 떼면 투척)·4 붕대(이전 5·3), 내 탄은 총구에서 조준 지점 높이로 기울어 날아감(연출, 판정은 2D), 숄더뷰 ↔ 쿼터뷰 전환 연출 0.35초(원근 보간 후 정사영), 숄더뷰 → 쿼터뷰에서 가상 커서는 화면 가운데, 십자선 노란 원 + 굵은 십자 + 외곽선, 연습장 진열대를 스폰 바로 앞으로, 에디터 플레이 재시작 시 정적 상태 초기화(`PlaySessionReset`), 무기 표 사본 자동 동기화(`WeaponTableSync`: 빌드·플레이 직전).
- v0.24.3 (2026-12-10): 오프라인 연습장(클라 전용, 프로토콜 변경 없음): 타이틀 [연습장] → 100m×100m(경계벽·벽·올라설 수 있는 상자·계단), 과녁 5개(고정 10·20·35m, 좌우 이동 15m 3m/s·30m 4.5m/s, 피해 숫자·DPS·합계), 진열대(특수 무기 전부·수류탄 상자, F 즉시 장착·탄 보충), 탄 명중·유탄 직사·곡사·수류탄 폭발을 클라가 서버 규칙(25.3 감쇠·벽 차단)으로 판정, 무기 표는 클라 사본 `Resources/Data/weapons.txt`.
- v0.24.2 (2026-12-10): 구르기 6m·0.25초 → 7.2m·0.4초(걷기의 2배 속도, 케로로팡팡 영상 측정 기준, `roll_ms` 400·`roll_distance` 7.2, 더미 `roll_ms` 추가). 클라 연출: 벽 반투명(`OccluderFade`), 폭발 연기·충격 고리·불꽃, 수류탄 위험 원·착탄 원반, 히트 텍스트(프로토콜 변경 없음).
- v0.24.1 (2026-12-10): 24.1a (쿼터뷰 마우스 잠금·가상 커서·Esc "클릭하여 계속"·잠금 해제 상태·숄더뷰 → 쿼터뷰 에임 방향 유지·Q/Z 회전·커서 감도).
- v0.24 (2026-12-10): 26장 (프로토콜 v14: 생존전 뼈대 — 생존전 방·모드 입장(56B/71B), 대기실(피해 없음)·카운트다운·더미 허브 빈자리 채우기, 비행기·F 뛰어내리기·낙하(판정 없음)·착지 보정, 자기장 6단계·원 밖 피해, 솔로 탈락·순위 결과·대기실 복귀, 타이틀 [생존전 시작], `BrSession`/`BrManager`, 더미 허브·생존전 행동, `br_test.js`).
- v0.23 (2026-12-10): 24장 (프로토콜 v13: 케로로팡팡식 조작 — E 숄더뷰(FPS식 마우스 시점·가운데 조준) ↔ 쿼터뷰(피치 35°, 우클릭 끌기 회전, 커서 조준), 저격총은 E = 조준경, Shift 구르기, Space 점프. 높이 필드 `floor.raw`(낮은 엄폐물 윗면 1.0~1.2m), 점프로 올라서기·윗면 걷기·떨어지기, 서버가 경로로 y 계산·허용 오차 0.3m, `CS_JUMP`/`SC_JUMP`, `SC_MOVE`·캐릭터 항목에 Y, 입장 응답에 바닥 해시, 공통 테스트 벡터, `v13_test.js`). 25장 (유탄발사기 짧게 직사·길게 곡사, 수류탄 5, 서버 폭발 판정·아군 피해·넉백, `CS_LOB`/`SC_LOB`/`SC_EXPLOSION`/`SC_KNOCKBACK`, `v13_blast_test.js`).
- v0.21.1 (2026-11-23): 22.7 시야(안개) 끔.
- v0.22 (2026-11-20): 23장 (프로토콜 v12: `CS_MOVE`·`CS_ROLL`에 보낸 순간의 서버 시각, 서버 검증 후 `SC_MOVE`·`SC_ROLL`로 중계·위치 이력 기록, 클라는 그 시각으로 보간·렌더 지연 자동 조정, 정지 이력 보충 조건, `v12_test.js`).
- v0.21 (2026-11-19): 22장 (v11 섬 맵 960×480 적용, 영토 = 거점 연결표 13개·보로노이 위치, 깃발 = 거점 탑·부활 거점 17, 프로토콜 v11, 클라 영토 텍스처·거점 이름·연결표 지도, TestArena 대응표 메시 적용, 더미 점령 자리 탑 회피).
- v0.20 (2026-11-13): 21장 (섹터 40m · 월드 840×600 · 구역 120m, 지형: 언덕 = 벽 · 강 = 낮은 엄폐물 · 다리 = 빈 칸, 예시 맵 강 2줄·다리·언덕 대칭, 임포터 지형 메시·노이즈 머티리얼, 미니맵 지형 색, 경계벽 크기 맞춤).
- v0.19.2 (2026-11-13): 20.15 (구르기가 재장전을 끊음, 지도 다시 항상 열림, 디버그 키 Alt, 소유 → 중립 단계 게이지 중립색).
- v0.19.1 (2026-11-13): 20.14 (지도는 사망 중만, 안개 경계 번짐·시야선 3개, 붕대 게이지 끊김 수정, 진열대 붕대 보급, 내 기관총 소리만, 더미 기관총 발사·진열대 획득 수정, 더미 난이도 비율, Ctrl+O/[/]/P, 민병대 속도 서버 시각 기준·킥 로그 상세).
- v0.19 (2026-11-13): 20장 구현(서버·더미·클라, 프로토콜 v10): 걷기 9·달리기 제거·구르기 6m·게이지 2칸, 붕대 3초, 가방·에어드랍 끔, 탄창·재장전(클라 예측 + SC_AMMO)·내구도 폐지, 기관총(예열)·소총, 무기 이동속도, 본진 진열대, 점령 20m·중립 단계 30초·인원 배율 없음·고립 → 중립, 영역 회복, 민병대, 살리는 중 감소 멈춤, 파티 같은 거점 스폰, 결과창 통계, 더미 시야 160°·타게팅 유지·회전 보간·분산·빈사 적 공격·파티 60m, A팀/B팀·나 기준 색, 십자선, 조준선 끔, 카메라 20% 가깝게, 시야(안개)·발소리, 총구 화염·궤적 탄·벽 불꽃, 깃발 무작위 20m·지도 깃발·거점 표시, 타이틀 툴팁 수정.
- v0.18 (2026-11-12): 19장 구현(서버·더미·클라, 프로토콜 v9): 맵 7×5·가운데 열 중립, 상대 본진 옆 구역 1개로 승리, F 없는 영역 점령(6m), 무작위 교전 관전, 가방 줄이기·에어드랍 유지·모두 갖기·특수 무기 자동 장착, 더미 거리장 길찾기·파티·빈사 구하기·185명·2% 끊기·로비 봇, HTTPS(Caddy), 시작 로고 제거·WebGL 템플릿·모바일 가로·트윈 스틱, 스태미나(구르기 쿨타임 폐지), 블루팀/레드팀, 타이틀 로비(솔로/파티·봇 추가), 게임 안 파티 생성 제거, 피해 숫자, 빈사·살리기, 사망 화면 [부활 위치 지정].
- v0.17 (2026-11-12): 18장 진영전·파티 구현(서버·더미·클라, 프로토콜 v8). 설계와 다른 점: 부활 거점 해시 값 8, 깃발·거점 위치를 `SC_WAR_POINTS`(3137)로 전달, 클라 `WarSession`/`TerritoryManager`/`PartyManager`, `test_territory`·테스트 모드 부활 규칙, 게이트웨이 IP당 8. 테스트 `war`·`party`·`fill`(18.17).
- v0.16 (2026-11-11): 100대100 진영전·파티 설계 추가(18장, 구현 전): 구역 깃발 점령(상하좌우 인접·백도어 불가, F 유지 10초·인원당 +50%, 수비도 F, 방치 감소), 고립 영토 30초 뒤 넘어감, 끝없는 전쟁(상대 본진 앞 열 전부 점령 시 승리 → 15초 결과 → 초기화), 30초 부활·부활 거점(본진 + 약 3구역에 1개, BMP 초록)·부활 차단 3종·파티원 관전, 깃발(BMP 파랑), 에어드랍을 접전 구역에 투하·월드 안 예고 표시, 아군 사격 없음, 처치·점령 기여 점수, 타이틀 진영 선택·진영 잠금, 파티(코드 6자·최대 4명·우클릭 초대·파티장·추방·위치 항상 표시), 프로토콜 v8 패킷. 섹터 멀티스레드는 열린 이슈 11로 미룸. 검수 반영: 깃발은 본진 제외 80개, F는 범위 안 가장 가까운 대상 하나, 점령 인원 차는 실제 인원으로 구한 뒤 ±4로 자름, 방 1개 + 더미가 진영 100명 상시 유지(토큰 식별, 진영 최대 120), `SC_TEAM_COUNT`·랭킹 진영·파티원 HP/부활 시각 추가, 파티 정원 경합 방지, 사망 중 수신·시야 규칙, 파괴 가능 엄폐물 갈색, 게이트웨이 IP당 8, 15장 스폰 표·3.3 참조 수정.
- v0.15 (2026-10-01): 상대 체력 바가 명중해도 줄지 않던 문제 수정, 파괴된 엄폐물은 바닥 잔해만 남고 지나갈 수 있음(이동 판정이 파괴 상태를 따름), 낮은 엄폐물 가시성 개선(밝은 베이지 사선 줄무늬·높이 1.1m), 다른 플레이어·엄폐물 체력 표시는 마우스로 가리킬 때만, 붕대 소리, 스폰 이펙트 흰색·1.5배, 화면 밖 에어드랍 방향 화살표, 에어드랍 최대 7개.
- v0.14 (2026-10-01): 크래시 덤프(서버·더미, `dumps/`), 스폰을 주변 인원 최소 섹터의 무작위 위치로(고정 스폰 제거), 스폰 이펙트, 효과음(발사·명중·피격·처치·엄폐물·스폰, 거리 감쇠), 파괴 가능한 엄폐물(BMP 빨강, 체력 10~100, 반 블럭·30초 재생·게이지, 예시 맵 3,000개), 에어드랍 1분 주기·30초 전 예고(전체 맵 위치·남은 초)·공지에서 위치 제거, 조작 안내에서 `[` `]` 제거. 프로토콜 v7.
- v0.13 (2026-10-01): 샷건 내구도 40·탄속 130·퍼짐 12°, 저격총 내구도 30, 명칭 "특수 무기"/"기본 무기", 가방 30초, 더미 닉네임 목록 파일, 더미 에어드랍 특수 무기 획득·사용, 서버·더미 작업 폴더 자동 맞춤, 더미 맵 불일치 경고, 게임 로그에서 플레이어 퇴장 제외. 문서를 현재 동작 기준으로 재구성.
- v0.12 (2026-10-01): 정상 플레이에서 생기는 명중 거부를 부정 카운트에서 제외, 연결 종료 조건·위반 종류·킥 상세 로그, 게임 로그 파일.
- v0.11 (2026-10-01): 서버 맵 경로 수정, 붕대 30, 에어드랍 2분·인원 비례 최대 개수·첫 입장 즉시 생성·특수 무기 획득 시 제거·주황 표시, IMGUI 글자 잘림 수정.
- v0.10 (2026-10-01): 더미 이동 사격, 구역 번호, Esc로 맵 닫기, 붕대 중 감속, 구르기 키보드 방향.
- v0.9 (2026-10-01): 구르기 연출, 조준선 20m, `[` `]` 줌, 전체 맵 줌·드래그, 더미 강도.
- v0.8 (2026-10-01): 아이템 슬롯·특수 무기·구르기·붕대·에어드랍·가방·F 상호작용, 프로토콜 v6.
- v0.7 (2026-10-01): 방 정원 300, 섹터 50m·30×30, 스폰 49개, 프로토콜 v5(`SC_PLAYER_COUNT`).
- v0.6 / v0.6.1 (2026-09-30): Shift 달리기, 프로토콜 v4, 테스트 모드, 더미 클라이언트.
- v0.5 / v0.5.1 (2026-09-30): BMP 엄폐물 맵, 전체 맵, 프로토콜 v3, 서버 대시보드, 실행 배치, 외부 접속.
- v0.4 (2026-09-30): 서버·클라 1차 구현.
- v0.3 (2026-09-30): 페이로드 512B, 암호화 미사용, 하트비트 3분.
- v0.2 (2026-09-30): WebSocket 단일 전송, 과거 위치 되감기 검증, 시각 동기화.
- v0.1 (2026-09-30): 최초 작성.
