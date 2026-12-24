# GameServer

escape_from_blockov 게임 서버 (명세 `GAME_SPEC.md`). NetLib(`../ContentEchoServer/NetLib`) 위에서 동작한다.

## 빌드 / 실행
1. `GameServer.sln`을 Visual Studio 2022(v143)로 열고 **Release | x64** 빌드.
2. 작업 디렉터리는 이 폴더(`game_config.txt`, `weapons.txt`, 맵 `../../map/v11/out/obstacles.bmp`, v11 섬 맵). exe를 직접 실행하면 `game_config.txt`가 있는 위쪽 폴더로 자동으로 옮긴다.
3. 보통은 저장소 최상단 `start_server.bat`으로 서버·게이트웨이·웹서버를 함께 띄운다.
4. 콘솔 `Q` = 종료.
5. 크래시하면 `dumps/Dump_YYYYMMDD_HHMMSS_<pid>.dmp`(전체 메모리 덤프)와 게임 로그 `syslogs/game_*.log`의 `[crash]` 줄이 남는다. 같은 빌드의 `x64\Release\GameServer.pdb`로 Visual Studio에서 연다.

## 구성
| 파일 | 역할 |
|---|---|
| `GameServer.*` | NetLib_Server 상속. Entry 1개 + Battle N개 등록, 접속 시 Entry로 이동 |
| `EntryContent.*` | CS_ENTER_GAME 대기(10초), 버전·이름 검증, 방 예약(채우기 우선), GamePlayer 생성 후 방으로 이동 |
| `BattleContent.*` | 방 1개: 입장 시퀀스, 스폰, 이동 검증, 사격·피격(되감기) 검증, 사망·점수·랭킹, 섹터 시야, 아이템·가방·에어드랍(예고), 파괴 가능 엄폐물 상태, 타임아웃 |
| `BattleWar.cpp` | v8 진영전(game-spec 18장): 영토·깃발 점령·고립·부활·관전·전쟁 결과/초기화·파티·`SC_WAR_POINTS`·진영 인원 |
| `Territory.h` | `War::TerritoryMap` 영토(v11: 거점 연결표 13개) 소유·연결 BFS·점령 가능·승리 판정·비트 압축 |
| `WarMapData.h` | v11 거점·연결표·부활 거점 표 (`map/v11/export_war_map.py`가 생성, 직접 고치지 말 것) |
| `PartyDirectory.h` | 서버 전역 파티 코드·인원·입장 예약 (뮤텍스, Entry와 방이 함께 사용) |
| `GamePlayer.h` | 플레이어 상태, 위치 이력(64), 사격 기록(64), 위반 카운터 |
| `SectorMap.h` | 섹터(40m, v11 24×12) 그리드, 반경 r 시야 조회 |
| `ObstacleMap.*` | 엄폐물 BMP(벽·낮은 엄폐물·파괴 가능 엄폐물) 로더, 이동·총알 판정. NetLib 의존 없음(DummyClient도 사용) |
| `GameData.*` | weapons.txt 로더 |
| `GameConfig.h` | game_config.txt 로더 (키 수 제한 없음) |
| `NetLibBridge.h` | NetLib include + 직렬화/수신 헬퍼 + 게임 로그. `GAME_STUB_NETLIB` 정의 시 리눅스 테스트 스텁 사용 |
| `test/` | 리눅스 스텁 NetLib + Node 봇 시나리오 테스트 (Windows 빌드에는 포함되지 않음) |

## 테스트 (`test/`, 서버를 각 폴더에서 실행)
| 폴더 / 포트 | 스크립트 |
|---|---|
| `test/run` 10501 | `node test/bot_test.js 127.0.0.1 10501` |
| `test/item` 10502 | `node test/item_test.js 127.0.0.1 10502` |
| `test/obs` 10502 | `node test/obstacle_test.js run 127.0.0.1 10502` |
| `test/cover` 10503 | `node test/cover_test.js run 127.0.0.1 10503` (맵: `node test/cover_test.js make test/cover/cover_map.bmp`) |
| `test/spawn` 10504 | `node test/cover_test.js spawn 127.0.0.1 10504` |
| `test/v11` 10513 | `node test/v11_test.js 127.0.0.1 10513` — v11 실제 맵: 영토 13거점·깃발·부활 거점, 연결표 인접, 점령, 승리·초기화 |
| `test/v11` 10513 | `node test/v12_test.js 127.0.0.1 10513` — v12 송신 시각 검증: `SC_MOVE.TimeMs`·`SC_ROLL.StartTimeMs` (game-spec 23장) |
| `test/v13` 10514 | `node test/v13_test.js 127.0.0.1 10514` — v13 높이 필드·점프 (game-spec 24장): 바닥 해시, 점프 없이 막힘, 점프로 모래주머니 위 착지, 윗면 걷기·제자리 점프, 공중 점프 거부, 떨어지기, 구르기 |
| `test/v13` 10514 | `node test/v13_blast_test.js 127.0.0.1 10514` — v13 유탄발사기(직사·곡사)·수류탄·폭발·아군/본인 피해·넉백·곡사 벽 넘기 (game-spec 25장). `test/v13` 설정은 기본 무기 = 유탄발사기, 수류탄 3 |
| (서버 없음) | 높이 공통 벡터: `g++ -std=c++20 -I. test/height_vectors_gen.cpp ObstacleMap.cpp -o hvgen` → `./hvgen ../../map/v11/out/obstacles.bmp ../../map/v11/out/floor.raw > test/height_vectors.json`. 클라는 Unity 메뉴 `Blockov/Test/Height Vectors`로 같은 결과인지 확인 |
| `test/v15` 10517 | `node test/v15_test.js 127.0.0.1 10517` — v15 탄 높이 판정 (game-spec 27장): Slope 전달·자르기, 머리 위로 지나간 탄·바닥에서 멈춘 탄의 명중 보고 무시(위반 아님), 높은 곳(모래주머니 1.0m)에서 쏘기. `test/v13`과 같고 기본 무기 = 권총 |
| `test/cd` 10518 | `node test/cd_test.js 127.0.0.1 10518` — 무기별 쿨타임 (game-spec 28장): 쿨타임 중 사격 버림(위반 아님)·예정보다 250ms 안쪽은 받음. `test/v15`와 같고 권총 쿨타임 720ms |
| `test/v16` 10519 | `node test/v16_test.js 127.0.0.1 10519` — v16 인벤토리·장비·방탄복·연막탄·사망 가방 (game-spec 29장). `test/v15` + `items.txt`·`start_items` |
| `test/v19` 10522 | `node test/v19_test.js 127.0.0.1 10522` — 슬라이딩 최대 18.2 m/s·구르기 0.6초·8m (game-spec 32장, v11 맵 빌드) |
| `test/v20` 10523 | (남극 맵, 기본 빌드) `node test/v20_gear_test.js 127.0.0.1 10523` — 악세서리·상태 이상·소모품·보조장비, `node test/v20_test.js 127.0.0.1 10523` — 생존전 바닥 아이템 줍기·버리기 (game-spec 33장) |
| `test/br` 10515 | `node test/br_test.js 127.0.0.1 10515` — v14 생존전 뼈대 (game-spec 26장): 모드 입장·더미 허브 빈자리 요청·대기실 피해 없음·비행기·낙하·착지·자기장·순위·대기실 복귀. 정원 4·빠른 비행기·자기장 1단계 |
| `test/v18` 10521 | 남극 맵(기본 빌드): 해시·거점 15곳·본관 벽·문·1320m 비행기·자기장 `node test/v18_test.js 127.0.0.1 10521`. **나머지 테스트는 v11 맵 기준이라 `BLOCKOV_MAP_V11`로 컴파일한 서버로 돌린다**(명세 31.4) |
| `test/br_dummy` 10516 | 더미만으로 생존전 판 반복 (`br_min_humans` 0, 정원 12): `../DummyClient/test/linux_harness.cpp`를 `<port> 70 fill 0 blockov-dummy <map> 0`으로 |
| ~~`test/war` 10505 · `test/war_win` 10508~~ | v10 구역 격자(7×5) 전용 — v11에서 폐기, `v11_test.js`로 대체 |
| `test/party` 10506 | `node test/party_test.js 127.0.0.1 10506` — 파티 코드·초대·파티장·추방·위치 |
| `test/fill` 10507 | `node test/fill_test.js 127.0.0.1 10507` — 더미 토큰·진영 한도 |
| `test/fill2` 10509 | 더미 `fill` 모드 확인용 (`../DummyClient/test/linux_harness.cpp`) |

v8 공용 패킷 모듈은 `test/v8lib.js`. 기존 테스트도 v8 입장(54B)으로 갱신되어 있다. v13: 입장 버전 13, `SC_ENTER_GAME` 70B, 캐릭터 항목 55B.
`item_test.js`의 에어드랍 위치 검사 2개는 v9 구역 격자(7×5) 기준이라 v11 맵 이후 무작위로 실패한다(v13 변경과 무관, 고칠 일).