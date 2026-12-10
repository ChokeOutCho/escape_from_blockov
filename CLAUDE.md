# escape_from_blockov — 작업 규칙

WebGL 빌드 2.5D PvP 슈팅 게임(동시 50인) 클라이언트(`client/`)와 게임 서버(`server/`).

## 서버 작업 전 필독
- 서버는 자체 IOCP 컨텐츠 서버 라이브러리(NetLib) 위에 구현한다.
- **서버 코드를 보거나 수정하기 전에 `server/ContentEchoServer/CONTENT_SERVER_LIBRARY.md`를 먼저 읽을 것.**
  특히 5.2(송신 API 소유권), 5.3(Content 스레딩 규칙), 8장(패킷 크기 제약·알려진 이슈).
- 라이브러리(`NetLib/`, `Utils/`) 동작을 바꾸면 위 문서도 함께 갱신한다.
- 서버 소스는 CP949 + CRLF 인코딩. 편집 시 인코딩을 유지한다.

## 파일 삭제 규칙
- 파일 삭제는 허용하되 **반드시 휴지통으로** 보낸다(영구 삭제 금지).
  - 일반 파일(PowerShell에서 `Add-Type -AssemblyName Microsoft.VisualBasic` 후): `[Microsoft.VisualBasic.FileIO.FileSystem]::DeleteFile($p, 'OnlyErrorDialogs', 'SendToRecycleBin')`
  - Unity 에셋: `AssetDatabase.MoveAssetToTrash(path)`

## 구성 (2026-09-30, v11 맵 적용 2026-11-19, v13 조작·높이 2026-12-10)
- 게임 명세: 저장소 `GAME_SPEC.md` (v0.24, 프로젝트 문서 `claude/game-spec.md`는 v0.19.1까지 — 동기화 필요). 프로토콜 v14 (진영전·파티 18장, v9 19장, v10 20장, 섹터 40m·지형 21장, v11 섬 맵·거점 연결표 22장, v12 보낸 클라 시각으로 원격 보간 23장, v13 팡팡식 조작·높이 필드·점프 24장, 유탄발사기·수류탄·폭발·넉백 25장, v14 생존전 뼈대 26장). 생존전 남은 단계(파밍·스쿼드·더미 AI) 설계: 프로젝트 문서 `claude/br-mode-design.md`
- 생존전(26장): 게임 방향이 생존전 중심으로 바뀜(진영전은 타이틀에서 고르는 보조 모드로 남김). 방 번호 `room_count` 뒤가 생존전 방(`br_room_count`). 서버 `BattleRoyale.cpp`(대기실·비행기·낙하·자기장·결과, `m_br` 분기), 클라 `BrSession`/`BrManager`. 빈자리는 더미 프로세스의 허브 연결(`CS_DUMMY_HUB`)에 `SC_BR_FILL_REQUEST`로 요청. 자기장 수치(`br_zone`)는 새 생존전 맵에 맞춰 다시 정할 것(맵 제작 브리프 `claude/map-authoring-brief.md`)
- 조작: E 쿼터뷰 ↔ 숄더뷰(`CameraRig`; 숄더뷰는 FPS식 가운데 조준, 들어갈 때 캐릭터 조준 방향, 돌아올 때 숄더뷰 방향에 가상 커서, 저격총이면 1인칭 조준경), 쿼터뷰 피치 35°·우클릭 끌기 또는 Q/Z 회전·가상 커서 조준. **두 시점 모두 마우스 잠금**(`VirtualCursor`, 지도·사망/결과·상자 창·비행기에서는 풀림, Esc → "클릭하여 계속", 명세 24.1a). 실제 커서 위치(`Mouse.position`) 대신 `VirtualCursor.Position`을 쓸 것, Space 점프, Shift 구르기, 5 수류탄, 유탄발사기 짧게 직사·길게 곡사. 카메라 줌 `[` `]`은 디버그용(화면 안내 없음), 마우스 휠은 전체 맵(M) 줌 전용. 위치 표기는 가장 가까운 거점 이름(`GameSession.RegionLabel`, "북1")
- 더미 강도: `server/DummyClient/dummy_config.txt`의 `weakness_min/max`, `reaction_base_ms`, `aim_error_max_deg` (명세 17.5)
- 실행: 저장소 최상단 `start_server.bat` [`build`] [`web`] / `stop_server.bat` (명세 17장). 게임 서버·게이트웨이·WebGL 웹서버를 한 번에 실행, `web`은 브라우저 열기
- 테스트 모드: `server/GameServer/game_config.txt`의 `test_mode: true` → 모든 플레이어를 섹터 (0,0)에 스폰
- 게임 서버: `server/GameServer/` (README 참고, `GameServer.sln` Release x64). 로직 테스트: `test/` 스텁 + Node 봇
- 더미 클라이언트: `server/DummyClient/` (C++ IOCP, `DummyClient.sln` Release x64, README 참고). 대규모 테스트 서버 설정: `server/GameServer/test/stress/`
- `ObstacleMap.h/.cpp`(서버)는 NetLib 의존 없이 유지할 것 — DummyClient가 함께 컴파일한다
- 게이트웨이: `server/gateway/index.js` (WS 8080 → TCP 10301)
- **맵 = v11 섬 맵** (2026-11-19부터 게임 맵): `map/v11/` — 원본 `island_v11.json` → `bake_map.py` → `out/`(충돌 BMP `out/obstacles.bmp` 960×480·바닥 높이 `out/floor.raw`(낮은 엄폐물 윗면, `floor_map.py`, 클라 `Resources/Map/floor_map.bytes`로 복사)·points(연결표 `adj`·부활 거점)·objects·ground/height·`ASSETS.md`). BMP는 직접 고치지 말고 원본을 고쳐 다시 굽는다(README). 굽기 끝에 `export_war_map.py`가 거점 표 `server/GameServer/WarMapData.h`(CP949) · 클라 `Assets/Scripts/Map/WarMapData.cs`를 만든다(직접 고치지 말 것). BMP 색 규칙은 예전 그대로(검정 벽, 회색 낮은 엄폐물, 빨강 파괴 가능, 갈색 언덕 = 벽, 파랑 강 = 낮은 엄폐물, 황토 다리 = 빈 칸)
  - 영토 = 거점 13개 연결표(명세 22장), 위치의 거점 = 가장 가까운 거점. 승리 = 상대 본진과 이웃한 거점 소유(최종 방어전·수호자는 아직, 설계 `claude/map-v11-design.md`)
  - 맵 수정 후: 다시 굽기 → 서버·더미 빌드·재시작 → Unity `Blockov/Map v11/Apply to TestArena (game)`(판정 임포트 + 대응표 `Assets/MapAssets/MapAssetCatalog.asset` 메시 청크, 평평한 화면) → WebGL 재빌드. 명령줄 빌드(`BlockovBuild.ImportAndBuildWebGL`)는 적용까지 자동. 에셋 교체 = 대응표 칸만 바꾸고 다시 적용. 미리보기(높이 연출) `Build Preview Scene` → `Assets/Scenes/MapV11Preview.unity`
  - 파괴 가능 엄폐물 상자는 씬 `Covers`(CoverManager)가 실행 시 만든다(파괴되면 잔해, 이동·총알 통과). 진열대는 `WeaponRackManager`(본진 부활 거점)
  - 예전 840×600 예시 맵 `map/obstacles.bmp`·`generate_example_map.py`는 더 이상 쓰지 않음
- 스폰: 고정 지점 없음(주변 3x3 인원이 가장 적은 섹터). 테스트 설정은 `test_mode` + `test_spawn_sector_x/y` + `test_spawn_radius`
- 효과음: `client/.../Assets/Resources/Audio/*.wav` (`client/escape_from_blockov/Tools/make_sfx.py`로 합성)
- 크래시 덤프: 서버·더미 모두 작업 폴더 `dumps/` (`Utils/CrashDump.h`)
- 섹터: 40m × 24×12 = 월드 960×480m (`SectorGrid.cs` / 서버 `ObstacleMap.h`의 `MapConst`). 구역 격자는 없어짐(영토 = 거점). 무기 사거리 ≤ 40m(시야 보장 거리)
- 아이템(명세 5·6·20장): 슬롯 1 특수 무기(샷건·저격총·기관총·소총, 본진 진열대 F) / 2 기본 무기(권총) / 3 붕대, Space 구르기(6m, 게이지 2칸), R 재장전. 내구도·달리기·가방·에어드랍 없음(설정으로 끔). 무기는 `weapons.txt`(17열: … jitterDeg durability slot movePct spinUpMs). 수치는 `game_config.txt`
  - 클라는 구르기·붕대·스태미나·민병대·점령 범위(0.25초·6m / 3초 / 200·100·33.34 / 10초·+200% / 20m)와 점프·높이(9.5 m/s·30 m/s²·계단 0.4m·600ms)를 `GameSession` 상수로 가지고 있다. 서버 설정을 바꾸면 함께 바꿀 것. 높이 공식은 서버 `ObstacleMap::StepMove` = 클라 `ObstacleMap.StepMove` (공통 벡터 `server/GameServer/test/height_vectors.json`, Unity `Blockov/Test/Height Vectors`)
  - 탄 수는 서버 권위 + 클라 예측(`CS_RELOAD`, 어긋나면 `SC_AMMO`). 시야(안개)는 클라 전용(`FogOfWar`)
  - 서버 기능 테스트: `server/GameServer/README.md` 표 (run 10501 / item 10502 / obs 10502 / cover 10503 / spawn 10504 / v10 10512 / v11 10513 / v12 10513 `v12_test.js` / v13 10514 `v13_test.js`·`v13_blast_test.js` / br 10515 `br_test.js` / br_dummy 10516 더미 하네스로 생존전 판 반복). Linux 스텁 빌드: `g++ -std=c++20 -O2 -DGAME_STUB_NETLIB -I. -Itest *.cpp test/StubNetLib.cpp -lpthread` (server/GameServer에서)
- 클라: `client/escape_from_blockov` — 씬 Title(0) → TestArena(1), 스크립트 `Assets/Scripts/Network`, `Assets/Scripts/Game`, `Assets/Scripts/Map`, 에디터 도구 `Assets/Editor`
- WebGL: `start_server.bat` → `http://localhost:8090/` (웹서버가 `/ws`로 게임 WS 중계). 외부 접속은 공유기 TCP 8090 포트포워딩(명세 17.4). 8080·10301은 외부에 열지 않음

## Git
- 저장소 최상위 하나로 관리(`main`). 변경 작업을 마치면 의미 단위로 커밋한다. 원격(push)은 설정하지 않음.
- `skills/`는 서브모듈(Unity-Technologies/skills). 업데이트: `git submodule update --remote skills`
- `.gitattributes`: 최상위는 `* -text`(CP949/CRLF 서버 소스·배치 파일을 바이트 그대로 보존). `client/escape_from_blockov/`는 Unity 템플릿 규칙(일부 바이너리는 Git LFS)이 우선.
- 커밋은 Windows git(`C:\Program Files\Git`)으로 한다. **Linux VM에서는 git을 실행하지 말 것**(`git status`조차 VM에서 지울 수 없는 `.git/index.lock`을 남겨 Windows git을 막는다. 남았다면 크기 0인 lock만 휴지통으로).
- 스크립트에서 git을 실행할 때 stdout/stderr를 동시에(비동기로) 읽거나 파일로 리다이렉트할 것. 순차로 ReadToEnd 하면 경고 출력이 파이프를 채워 git과 호출측이 서로 멈춘다.

## 작업 시 주의
- `start` 로 창을 띄우는 배치 파일을 출력 리다이렉트/ReadToEnd로 실행하지 말 것(자식이 파이프를 물고 있어 호출측이 멈춤).
- 서버를 스크립트에서 띄울 때 표준 출력은 파일로 리다이렉트(읽지 않는 파이프 금지).
- 런타임에 `CreatePrimitive` 등으로 만든 렌더러에는 반드시 `RuntimeMaterials.Apply()`(URP Lit 에셋)를 쓸 것. 기본 머티리얼은 WebGL 빌드에서 분홍색이 된다.
- 프로토콜을 바꾸면 `GAME_PROTOCOL_VERSION`/`NetConst.ProtocolVersion`과 `server/GameServer/test/*.js`의 버전·길이도 함께 갱신. DummyClient는 `GameProtocol.h`를 공유하지만 패킷 파싱(`Dummy.cpp`)은 따로 고쳐야 한다.
- 서버 코드에서 `near`/`far`/`min`/`max`/`IGNORE`/`ERROR` 같은 이름을 지역 변수로 쓰지 말 것 (windows.h 매크로. 리눅스 스텁 빌드에서는 드러나지 않음).
