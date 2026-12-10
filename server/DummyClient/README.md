# DummyClient — 스트레스 / 플레이 테스트용 더미 클라이언트

게임 서버(`server/GameServer`)에 **TCP로 직접** 접속하는 더미 플레이어를 원하는 수만큼 띄운다.
Windows IOCP 기반이라 한 프로세스로 수천 명을 처리한다.

## 빌드

`DummyClient.sln` → Release x64 (VS 2022). 서버와 같은 `../GameServer/ObstacleMap.cpp`, `GameProtocol.h`를 함께 컴파일한다.

```
MSBuild DummyClient.sln /p:Configuration=Release /p:Platform=x64
```

## 실행

작업 디렉터리는 `server/DummyClient` (설정 파일·맵·닉네임 목록·로그 상대 경로 기준). `x64\Release\DummyClient.exe`를 직접 실행해 작업 폴더에 `dummy_config.txt`가 없으면 실행 파일 위쪽 폴더에서 찾아 그곳으로 옮긴다.
엄폐물 맵을 못 읽거나 서버 맵과 해시가 다르면 대시보드에 `[경고]` 줄이 뜨고 로그에 `MAP_MISMATCH`가 남는다(이 상태면 더미 이동이 `move:blocked`로 거부되어 킥된다).

| 방법 | 설명 |
|---|---|
| `x64\Release\DummyClient.exe` | 인원 수를 입력받고 대시보드 표시 |
| `x64\Release\DummyClient.exe --count 1000 --duration 60` | 무인 실행: 60초 동안 5초마다 통계 한 줄 출력 후 종료 |

인자: `--count N`, `--duration 초`, `--server ip:port`, `--config 파일`, `--leave`(사망 시 퇴장), `--nofire`(사격 안 함)

### 대시보드 키

| 키 | 동작 |
|---|---|
| `C` | 인원 수 다시 입력 (퇴장 모드로 빠진 더미도 다시 채움) |
| `+` / `-` | 100명 늘리기 / 줄이기 |
| `M` | 사망 모드 전환: **재접속**(인원 유지) ↔ **퇴장**(죽으면 빠짐) |
| `F` | 사격 켜기/끄기 (끄면 배회만 → 이동 트래픽만 측정) |
| `Q` | 종료 (모든 연결 정리 후 요약 출력) |

## v8 진영전 (game-spec 18.10, 18.16)

- **fill 모드**(기본, `mode: fill`): 진영마다 총인원(사람 + 더미, `SC_TEAM_COUNT`)을 `team_capacity`(100)로 유지한다. 모자라면 그 진영으로 새 더미를 접속시키고, 넘으면 **부활 대기 중인 자기 더미**부터 끊는다(살아 있는 더미는 끊지 않음). 사람이 들어오면 잠깐 100을 넘었다가 더미가 죽는 대로 100으로 돌아온다. 인원 입력·`C`/`+`/`-`/`M`은 쓰지 않는다.
- **fixed 모드**(`mode: fixed`): 이전처럼 인원을 직접 정한다(스트레스·테스트용). 진영은 `team`(auto | left | right).
- 입장 시 `CS_ENTER_GAME`에 `dummy_token`과 진영을 싣는다. 서버 `game_config.txt`의 `dummy_token`과 같아야 한다(틀리면 `BAD_TOKEN`).
- 사망하면 연결을 유지하고 서버의 30초 부활을 기다린다. 부활 거점은 사용 가능한 것 중 상대 본진에 가장 가까운 것.
- 아군은 교전·명중 보고 대상에서 뺀다. 교전 중이 아니면 가장 가까운 점령 가능 깃발로 가서 3m 안에서 `CS_CAPTURE`를 유지하고(적이 보이면 해제하고 교전), 내 구역이 공격받으면 `defend_chance` 확률로 수비하러 간다.
- 파티 초대는 무시한다(시간 초과), 관전은 쓰지 않는다.
- 대시보드에 진영별 총인원·자기 더미 수·점령 참여·`TEAM_LOCKED`·fill 해제 수가 나온다.
- Linux 확인용 하네스: `test/linux_harness.cpp` + `test/shim/*.h`(서버 스텁과 함께 빌드).

## v9 (game-spec 19장)

- **인원**: fill 모드는 진영 총인원 `team_capacity`(100)를 유지하되 더미는 최대 `fill_max`(185)명. 예산이 모자라면 두 진영 총인원이 같아지도록 나눠 넣는다.
- **더미 파티**: 더미의 약 `party_ratio`(60%)가 2~4명 파티(파티장이 만들고 나머지가 코드로 참가). 파티원은 파티장 둘레 4m 자기 자리로 `follow_range`(15m) 안을 따라다닌다. 교전이 먼저, 파티장이 빈사·사망이면 자유 행동, 부활하면 다시 따라간다.
- **로비 봇**: 사람이 타이틀 로비에서 [봇 추가] 후 시작하면 서버가 더미 연결로 `SC_DUMMY_REQUEST`(코드·진영·수)를 보낸다. 더미 프로세스가 새 더미를 그 코드로 접속시킨다(`fill_max` 밖). 원래 파티장이 나가면 봇도 나간다.
- **빈사 구하기**: 적이 보이지 않으면 `revive_search_range`(40m) 안의 빈사 아군에게 가서 `CS_REVIVE`를 유지한다. 빈사 1명당 예약한 더미 1명만 간다. 빈사 적은 쏘지 않는다(교전으로 보지 않음).
- **길찾기**: 깃발 거리장(깃발 없는 본진은 구역 가운데) + 움직이는 목표(파티장·빈사 아군) 둘레 40m 국소 거리장.
- **스태미나**: 서버와 같은 규칙(`stamina_*`)으로 달리기·구르기를 아낀다. 구르기 쿨타임은 서버에서 없어졌고 스태미나로 막힌다.
- **사망 후 끊기**: 사망할 때 `quit_on_death_chance`(2%)로 접속을 끊고 `reconnect_delay_ms` 뒤 다른 이름으로 다시 채운다(파티 코드는 같게).
- 대시보드 `[v9]` 줄: 파티 더미 수, 로비 봇 수, 빈사·구하기·끊기 누적.

## v14 생존전 (game-spec 26장)

- **허브**: fill 모드면 더미 1개가 입장하지 않고 입장 대기 Content에 `CS_DUMMY_HUB`(더미 토큰)로 남아 하트비트만 보낸다(`br_hub` true). 서버 생존전 방이 대기실 카운트다운 동안 3초마다 `SC_BR_FILL_REQUEST`(방, 수)를 허브로 보낸다.
- **채우기**: 요청 수에서 접속 중(입장 전)인 생존전 더미 수를 빼고 대기 더미를 생존전 모드(`CS_ENTER_GAME` Mode 1)로 입장시킨다(최대 `br_max` 200). 진영전 채우기 계산에서는 빠진다. 정원 초과·판 진행 중으로 거절되면 대기 더미로 돌아간다.
- **행동**: 모두 적(진영 무시), 점령·진열대 없음. `SC_BR_START` 뒤 비행기·낙하 중에는 멈춰 있고(서버가 15~85% 지점에서 떨어뜨림) `SC_BR_LAND` 위치에서 다시 움직인다. 다음 자기장 원 밖이면(반지름 80% 또는 −15m 안쪽까지) 원 중심 쪽으로 걷는다(교전이 먼저). `SC_BR_RESULT`를 받으면 1.5~3초 뒤 연결을 끊고 대기 더미로(다음 판은 서버가 새로 요청).
- 대시보드 `[생존전]` 줄: 요청·입장·1등·탈락 누적.

## 더미 행동 (개인전 시절 기본 동작, 진영전에서도 교전·이동·구르기·에어드랍은 같다)

1. 접속 → `CS_ENTER_GAME`(이름: `dummy_names.txt` 300개를 섞어 번호 순으로, 더미가 더 많으면 목록 이름 + 번호. 파일이 없으면 `Dummy<번호>`. 서버는 더미와 사람을 구분하지 않는다) → 입장 후 핑 3회(200ms)로 서버 시각 동기화, 이후 2초마다 핑
2. **배회**: 무작위 방향으로 2~6초씩 이동(`sprint_chance` 확률로 달리기). 서버와 같은 `obstacles.bmp`로 벽·낮은 엄폐물을 피한다(0.25m 단위 충돌 검사)
3. **교전**: 시야(3x3 섹터) 안의 플레이어 중 교전 거리 이내이고 벽에 가리지 않은 가장 가까운 대상 → **대상 주위를 옆으로 돌며(걷기 속도, 1~3초마다 좌우 전환, 너무 가까우면 뒤로·멀면 앞으로)** 조준하고 연사 간격 x1.1로 사격 (game-spec 17.5)
   - 대상 속도로 탄 도착 위치를 예측(리드)해 쏘고, 탄 비행 시간 뒤 그 위치를 `CS_HIT_REPORT`로 보고 → 서버의 오토타게팅 되감기 검증을 그대로 거친다
   - `ViewTime` = 추정 서버 시각 - 편도 지연
   - **강도(game-spec 17.5)**: 더미마다 약함 w(기본 0~1 균등 무작위)를 한 번 뽑아 모두 연동한다
     - 반응: 새 대상을 잡은 뒤 첫 사격까지 `reaction_base_ms`(300) × w 추가 지연 (현재 반응 ~ 100% 느림)
     - 연사: 간격 × (1 + w) / 조준 오차: ±`aim_error_max_deg`(8°) × w / 리드 사격: 확률 1 - w (아니면 현재 위치 조준)
     - 명중 보고는 실제 탄 직선이 대상 예상 위치를 지날 때만 (빗나간 탄은 보고하지 않음)
4. **구르기** (game-spec 17.5): 교전 중 쿨타임(3초)이 지나면 초당 30% 확률로 적의 옆 방향, 배회 중 쿨타임마다 10% 확률로 진행 방향으로 `CS_ROLL`. 도착점은 서버와 같은 계산(0.25m 단위, 엄폐물 앞 정지)이라 보정이 나지 않아야 한다. 붕대는 쓰지 않는다
5. **에어드랍 특수 무기** (game-spec 17.5): 교전 중이 아니고 `loot_range`(50m) 안에 에어드랍이 있으면 그쪽으로 걸어가(막히면 잠시 옆으로 돌아감) 1.5m 안에서 멈추고 2.3초 뒤 `CS_OPEN_CONTAINER` → 특수 무기가 있으면 `CS_TAKE_ITEM` → 얻으면 바로 1번으로 전환해 사용(샷건은 산탄 5발 각각 판정·보고, 내구도 0이면 권총). 30초 안에 못 열면 포기. 이미 특수 무기가 있으면 가지 않는다
6. **사망**: 재접속 모드면 `reconnect_delay_ms` 뒤 다시 입장, 퇴장 모드면 빠진다
7. 대상에는 사람 플레이어와 다른 더미가 모두 포함된다
8. 파괴 가능한 엄폐물(맵의 빨강 칸)은 상태를 추적하지 않고 항상 총알을 막는 것으로 본다. 시야선이 확보된 대상만 쏘므로 엄폐물을 쏘지 않는다(이동은 파괴 여부와 무관하게 막힘)
9. 그 밖의 패킷(가방·체력·엄폐물 상태·에어드랍 예고 등)은 받기만 하고 무시한다

## 설정 (`dummy_config.txt`)

| 키 | 기본값 | 설명 |
|---|---|---|
| server_ip / server_port | 127.0.0.1 / 10301 | 게임 서버 (게이트웨이 아님) |
| count | 0 | 0이면 시작 시 입력 |
| max_dummies | 20000 | 한 프로세스 최대 수 |
| io_threads / logic_threads | 4 / 4 | IOCP 워커 / AI 틱 스레드 |
| tick_ms | 50 | AI 틱 간격 |
| connect_per_sec | 300 | 초당 신규 접속 수 (서버 accept 폭주 방지) |
| death_mode | reconnect | 개인전용 `reconnect` 또는 `leave`. v8 진영전에서는 쓰지 않음(부활 대기) |
| reconnect_delay_ms | 2000 | 사망 후 재접속 대기 |
| fire | true | 사격 여부 |
| engage_range | 60 | 교전 거리 (무기 사거리-2 와 작은 값) |
| sprint_chance | 0.3 | 배회 중 달리기 비율 |
| names_file | dummy_names.txt | 닉네임 목록 (UTF-8, 한 줄에 하나, 12자 이내) |
| name_prefix | Dummy | 목록 파일이 없을 때 이름 접두사 (번호 포함 12자 이내) |
| loot / loot_range | true / 50 | 에어드랍 특수 무기 획득 / 인식 거리(m) |
| weakness_min / weakness_max | 0 / 1 | 더미 약함 범위 (0 = 이전처럼 가장 강함, 1 = 반응·연사 2배 느림, 조준 ±8°, 리드 안 함) |
| reaction_base_ms | 300 | 약함 1일 때 추가되는 반응 지연 |
| aim_error_max_deg | 8 | 약함 1일 때 조준 오차 (±) |
| roll | true | 구르기 사용 |
| roll_combat_per_sec | 0.3 | 교전 중 쿨타임 후 초당 구르기 확률 (적의 옆 방향) |
| roll_wander_chance | 0.1 | 배회 중 쿨타임마다 구르기 확률 (진행 방향) |
| roll_cooldown_ms / roll_ms / roll_speed_mult | 3000 / 250 / 3.0 | 서버 `game_config.txt`와 같게 |
| obstacle_map | ../../map/v11/out/obstacles.bmp | 서버와 같은 엄폐물 맵 (v11 섬 맵) |
| mode | fill | `fill`(진영 100명 유지) 또는 `fixed` |
| team_capacity | 100 | fill 모드 진영 목표 총인원 |
| dummy_token | blockov-dummy | 서버 `dummy_token`과 같은 값 (16자 이하) |
| team | auto | fixed 모드 진영: `auto` / `left` / `right` |
| capture / defend_chance / capture_range | true / 0.5 / 3.0 | 깃발 점령 사용 / 수비하러 갈 확률 / 서버 `capture_range` |

## 비정상 이벤트 로그 (`logs/dummy_YYYYMMDD_HHMMSS.log`)

실행할 때마다 실행 폴더 아래 `logs/`에 새 파일을 만든다(1초마다 flush, `.gitignore`의 `*.log`로 제외). 대시보드 `[로그]` 줄과 무인 모드 `log a/b/c`에 건수가 나온다.

| 종류 | 기록 조건 |
|---|---|
| `DISCONNECT` | 게임 중(InGame) 우리가 끊지 않았는데 연결이 끊김. 사망 후 서버의 정상 종료(3초 뒤)와 인원 축소로 인한 종료는 제외 |
| `ENTER_FAIL` | 입장 중 끊김, 입장 거부(SERVER_FULL / VERSION_MISMATCH / INVALID_NAME), 입장 타임아웃(10초) |
| `CONNECT_FAIL` | TCP 접속 실패(서버 꺼짐, 포트 고갈 등) |
| `MAP_MISMATCH` | 엄폐물 맵을 못 읽었거나 서버 맵 해시와 다름 (1회) |
| `CRASH` | 더미 프로그램이 죽음. 덤프는 `dumps/Dump_YYYYMMDD_HHMMSS_<pid>.dmp` (game-spec 10.8) |

한 줄 형식:

```
2026-10-01 01:20:14.480 [DISCONNECT] #760 Dummy760 id=3 state=InGame reason="recv error" err=(64 지정된 네트워크 이름을 더 이상 사용할 수 없습니다) kick=0 connected=87ms lastRecv=8ms pos=(325.0,325.0) visible=0 sendQ=0B
```

| 필드 | 의미 |
|---|---|
| reason | `server closed connection (FIN)`(서버가 정상 종료), `recv error`/`send error`(RST 등 소켓 오류), `protocol error`, `send queue overflow`(서버가 수신하지 않음), `enter timeout`, `enter rejected: ...` |
| err | Windows/WSA 오류 코드와 설명 (64 = 상대가 연결을 끊음, 10054 = 연결 재설정 등) |
| kick | 끊기기 전에 받은 `SC_KICK` 사유 (1 타임아웃, 2 잘못된 패킷, 3 치트 의심, 4 서버 종료) |
| connected / lastRecv | 접속 후 경과 시간 / 마지막 패킷 수신 후 경과 시간 |
| pos / visible / sendQ | 마지막 위치, 시야 안 인원, 남은 송신 큐 |

## 대규모 테스트 시 서버 설정

기본 `game_config.txt`는 방 4 x 50명, `maxofsession` 1000이라 수천 명을 받을 수 없다.
`server/GameServer/test/stress/game_config.txt`(방 4 x 1250 = 5000명, 세션 6000)를 쓰려면 그 폴더에서 서버를 실행한다:

```
cd server\GameServer\test\stress
..\..\x64\Release\GameServer.exe
```

- 모두를 한 곳에 모아 최악의 밀집(시야 인원² 트래픽)을 보려면 그 설정에서 `"test_mode": true`
- 방 수를 늘리면 Content 바쁜 루프 스레드가 늘어나므로 `room_count + 1 <= workerTH_Pool_size - 2`를 지키고 정원(`room_capacity`)을 늘리는 편이 낫다
- 한 PC에서 한 서버 주소로 만들 수 있는 연결은 임시 포트 수(기본 약 16,000)가 한계. 더미는 abortive close로 끊어 TIME_WAIT를 남기지 않는다

## 대시보드 항목

| 줄 | 내용 |
|---|---|
| 상태 | 게임중 / 입장중 / 사망 / 접속중 / 종료중 / 대기 인원 |
| 접속 / 입장 | 누적 접속 성공·실패, 끊김(비정상 = 게임 중 서버가 끊음), 입장 OK·FULL·거부·타임아웃 |
| 수신 / 송신 | 전체 KB/s, pkt/s |
| RTT | 최근 1초 핑 평균·최대 (서버 Content 틱 대기 포함) |
| 전투 | 초당 사격·명중 보고·명중 확인(SC_DAMAGE)·사망·킬·구르기, 더미 약함 평균 |
| 검증 | 위치 보정(SC_POSITION_CORRECT), 킥 사유별 누적 — 0이 아니면 더미 로직 또는 서버 검증 문제 |
| 클라 | 더미 프로세스 CPU·메모리 (클라가 병목인지 확인) |

## 측정 기록 (2026-09-30, 로컬 1대: 서버·더미 같은 PC, stress 설정 방 4 x 1250)

| 시나리오 | 결과 |
|---|---|
| 200명 사격, 40초 | 접속·입장 875회(사망 후 재접속 포함) 실패 0, 사격 7,368 / 명중 보고 4,918 / 서버 확인 4,021 (82%), 위치 보정 0, 킥 0 |
| 3,000명 사격, 70초 | 접속·입장 21,010회 실패 0, 명중 확인 102,433, 사망 20,227, 위치 보정 0, 킥 0. 서버 송신 72k pkt/s (2.4 MB/s), 서버 프로세스 CPU 19.5%, 더미 CPU 4% · 87 MB |
| 5,000명 이동만(`--nofire`), 60초 | 5,000명 동시 게임중(방 4개 정원), 더미 수신 최대 630k pkt/s (19 MB/s, 스폰 밀집 시) → 분산 후 220k pkt/s, 서버 송신 195k pkt/s · CPU 23%, RTT 평균 48 ms, 위치 보정 0, 킥 0 |

참고: 스폰 지점이 50개뿐이라 수천 명이면 스폰마다 수십 명이 모여 곧바로 교전한다. 3,000명 사격 시 초당 약 300명이 죽어
`connect_per_sec`(300)가 재접속을 따라가지 못해 동시 게임중 인원이 약 800명에 머문다. 사격 상태로 동시 인원을 유지하려면
`connect_per_sec`를 올리거나 스폰 지점을 늘릴 것.
