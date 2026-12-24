#pragma once
////////////////////////////////////////////////////////////////////////
// escape_from_blockov 게임 프로토콜 (GAME_SPEC.md 7장)
//  - 리틀 엔디안, pack(1), NetHeader(5B) 뒤 Payload = WORD Type + 본문
//  - C->S 3000~3099, S->C 3100~3199
//  - 페이로드 최대 PAYLOAD_LEN_DEFAULT(512)
//  - 클라이언트 대응 파일: client/.../Assets/Scripts/Network/NetProtocol.cs
////////////////////////////////////////////////////////////////////////
#include <cstdint>

const uint32_t GAME_PROTOCOL_VERSION = 17;  // v17: 무기군·무기 18종, 주무기 2칸·보조장비 2칸·악세서리, 바닥 아이템, 화상·둔화, 물고기·오징어·새우 (CS_PICKUP, CS_USE_ITEM, SC_GROUND_CREATE·DELETE, SC_STATUS, SC_INVENTORY 장비 8칸, SC_WEAPON_DEFS kind 상위 4비트 = 무기군, game-spec 33장).   // v16: 인벤토리·장비창(방탄복·가방·투척 칸·악세서리 칸 자리)·사망 가방 전 소지품·연막탄 (CS_ITEM_MOVE, SC_ITEM_DEFS, SC_INVENTORY·SC_CONTAINER_CONTENTS 새 형식, SC_EQUIP_DUR, SC_SMOKE, game-spec 29장).   // v15: 탄 높이 판정 - CS_FIRE 예약 바이트 = Slope(int8, tan×100), SC_FIRE + Slope (29B), 바닥·낮은 엄폐물 정지·몸통 높이 명중 검증 (game-spec 27장).   // v14: 생존전(배틀로얄) 뼈대 - 모드 선택·대기실·비행기·낙하·자기장·탈락 결과 (CS_ENTER_GAME +Mode·Squad, SC_ENTER_GAME +Mode, game-spec 26장).   // v13: 높이 필드·점프 (CS_JUMP/SC_JUMP, SC_MOVE·SC_CREATE_CHARACTERS에 발 높이, SC_ENTER_GAME에 바닥 높이 해시, game-spec 24장).   // v12: 이동·구르기에 보낸 클라의 서버 시각 추정값 → 원격 보간 기준 (game-spec 23장).   // v11: 섬 맵 960x480 · 거점 연결표 영토 13개 (패킷 형식은 v10과 같음, game-spec 22장).   // v10: 탄창·재장전·기관총 예열·본진 진열대·민병대·전쟁 통계 (game-spec 20장).   // v6: 아이템·구르기·에어드랍·가방, v7: 파괴 가능 엄폐물·에어드랍 예고·스폰 플래그, v8: 진영전·파티, v9: 7x5 맵·중립·영역 점령·무작위 관전·모두 갖기 (game-spec 18장)
const int NAME_LEN = 12;                // WCHAR Name[12] (UTF-16LE, 24B)

// 접두사 PT_: windows.h의 SC_MOVE/SC_CLOSE 등(WM_SYSCOMMAND) 매크로와 충돌을 피하기 위함
enum en_GAME_PACKET_TYPE : uint16_t
{
	// C -> S
	PT_CS_ENTER_GAME = 3000,   // UINT32 ProtocolVersion, WCHAR Name[12], BYTE Team, BYTE PartyMode, char PartyCode[6], BYTE DummyToken[16], BYTE Mode(v14 0 진영전 1 생존전), BYTE Squad(v14 0 솔로) (56B)
	PT_CS_MOVE = 3001,         // float PosX,PosZ,VelX,VelZ,AimAngle, UINT16 MoveSeq, UINT32 SendTimeMs   (28B)  v12: SendTimeMs = 보낸 순간의 EstServerNow
	PT_CS_FIRE = 3002,         // UINT32 ShotSeq, BYTE WeaponID, float OX,OZ,DX,DZ, UINT32 ViewTimeMs, BYTE SpreadSeed, INT8 Slope (29B, v15: 탄 기울기 tan×100, game-spec 27장)
	PT_CS_HIT_REPORT = 3003,   // BYTE Count, {UINT32 ShotSeq, BYTE Pellet, UINT32 TargetID(또는 0x80000000|CoverId), float HX,HZ}[n] (3+17n)
	PT_CS_PING = 3004,         // UINT32 ClientTimeMs                                                      (6B)
	PT_CS_HEARTBEAT = 3005,    // -                                                                        (2B)
	PT_CS_ROLL = 3006,         // float StartX,StartZ,DirX,DirZ, UINT32 SendTimeMs                         (22B)
	PT_CS_SWITCH_WEAPON = 3007,// BYTE Slot(1 특수 무기, 2 기본 무기)                                       (3B)
	PT_CS_USE_BANDAGE = 3008,  // -                                                                        (2B)
	PT_CS_OPEN_CONTAINER = 3009,// UINT32 ContainerId                                                      (6B)
	PT_CS_TAKE_ITEM = 3010,    // UINT32 ContainerId, BYTE Item(1 특수 무기, 3 붕대, 4 모두)                (7B)
	// v8 진영전·파티 (game-spec 18.12)
	PT_CS_CAPTURE = 3011,      // (v9 미사용: 점령은 영역 안 위치로 판정) BYTE Begin, BYTE Region              (4B)
	PT_CS_RESPAWN_SELECT = 3012,// BYTE SpawnPointId (255 = 본진)                                          (3B)
	PT_CS_SPECTATE = 3013,     // UINT32 TargetId (0 = 사망 지점, 0xFFFFFFFF = 다음 교전 중 플레이어)        (6B)
	PT_CS_PARTY_CREATE = 3014, // -                                                                        (2B)
	PT_CS_PARTY_INVITE = 3015, // UINT32 TargetId                                                          (6B)
	PT_CS_PARTY_INVITE_REPLY = 3016, // UINT32 InviterId, BYTE Accept                                      (7B)
	PT_CS_PARTY_LEAVE = 3017,  // -                                                                        (2B)
	PT_CS_PARTY_KICK = 3018,   // (v9 미사용) UINT32 TargetId                                              (6B)
	// v9 빈사·로비 (game-spec 19장)
	PT_CS_REVIVE = 3019,       // UINT32 TargetId, BYTE Begin(1 시작 / 0 그만)                              (7B)
	PT_CS_TEAM_COUNT_REQ = 3020,   // 입장 전: 진영 인원 요청 → SC_TEAM_COUNT                              (2B)
	PT_CS_LOBBY_CREATE = 3021, // 입장 전: UINT32 Version, WCHAR Name[12] → 파티 로비 만들기              (30B)
	PT_CS_LOBBY_JOIN = 3022,   // 입장 전: UINT32 Version, WCHAR Name[12], char Code[6]                    (36B)
	PT_CS_LOBBY_KICK = 3023,   // BYTE Slot (파티장만)                                                    (3B)
	PT_CS_LOBBY_BOT = 3024,    // BYTE Slot, BYTE Add(1 봇 추가 / 0 빼기) (파티장만)                       (4B)
	PT_CS_LOBBY_START = 3025,  // BYTE Team (파티장만) → 파티 전원 입장                                    (3B)
	PT_CS_LOBBY_LEAVE = 3026,  // 로비 나가기                                                              (2B)
	// v10 (game-spec 20장)
	PT_CS_RELOAD = 3027,       // BYTE WeaponId                                                            (3B)
	PT_CS_SPIN = 3028,         // BYTE On (기관총 예열 시작 1 / 멈춤 0)                                     (3B)
	PT_CS_TAKE_RACK = 3029,    // BYTE WeaponId (본진 진열대에서 특수 무기 가져가기)                         (3B)
	// v13 높이 필드·점프 (game-spec 24장)
	PT_CS_JUMP = 3030,         // float StartX,StartZ, UINT32 SendTimeMs                                   (14B)
	PT_CS_LOB = 3031,          // 곡사·투척 (game-spec 25장): UINT32 ShotSeq, BYTE WeaponId, float OX,OZ, float TX,TZ, UINT32 SendTimeMs (27B)
	// v14 생존전 (game-spec 26장)
	PT_CS_BR_DROP = 3032,      // 비행기에서 뛰어내리기 (F)                                                 (2B)
	PT_CS_ITEM_MOVE = 3034,    // v16 (29장): BYTE From, BYTE To, BYTE Count(0 = 전부), UINT32 ContainerId(열어 둔 가방, 없으면 0) (9B). 위치는 ITEM_LOC_*
	// v17 (33장)
	PT_CS_PICKUP = 3035,       // UINT32 GroundId (F, 바닥 아이템 줍기 = 알아서 장착·넣기)                  (6B)
	PT_CS_USE_ITEM = 3036,     // BYTE ItemId (소모품: 물고기·오징어·새우)                                   (3B)
	PT_CS_DUMMY_HUB = 3033,    // 입장 전: BYTE DummyToken[16] → 더미 프로세스의 요청 창구로 등록 (생존전 빈자리 채우기) (18B)

	// S -> C
	PT_SC_ENTER_GAME = 3100,
	PT_SC_WEAPON_DEFS = 3101,
	PT_SC_CREATE_CHARACTERS = 3102,
	PT_SC_DELETE_CHARACTERS = 3103,
	PT_SC_MOVE = 3104,         // UINT32 PlayerId, float PosX,PosZ,VelX,VelZ,AimAngle, UINT32 TimeMs, BYTE Y (31B)  v12: TimeMs = 서버가 검증한 이동 시각, v13: Y = 발 높이(0.1m)
	PT_SC_POSITION_CORRECT = 3105,
	PT_SC_FIRE = 3106,         // UINT32 Shooter, UINT32 ShotSeq, BYTE WeaponID, float OX,OZ,DX,DZ, BYTE SpreadSeed, INT8 Slope (29B, v15)
	PT_SC_DAMAGE = 3107,
	PT_SC_PLAYER_DIE = 3108,
	PT_SC_DEATH_RESULT = 3109,
	PT_SC_SCORE = 3110,
	PT_SC_RANKING_TOP3 = 3111,
	PT_SC_KICK = 3112,
	PT_SC_PONG = 3113,
	PT_SC_PLAYER_COUNT = 3114,  // UINT32 TotalPlayers (서버 전체 접속 인원)                            (6B)
	PT_SC_INVENTORY = 3115,     // v16 (29장): BYTE Equipped, BYTE Capacity, {BYTE Id, BYTE Count, WORD Dur, BYTE Acc[4]}[EQUIP_COUNT=5], BYTE N, {BYTE Slot, BYTE Id, BYTE Count, WORD Dur}[N] (최대 205B)
	PT_SC_ROLL = 3116,          // UINT32 PlayerId, float StartX,StartZ,EndX,EndZ, UINT32 StartTimeMs      (26B)  v12
	PT_SC_HP = 3117,            // UINT32 PlayerId, WORD Hp                                                (8B)
	PT_SC_CONTAINER_CREATE = 3118, // BYTE Count, {UINT32 Id, BYTE Type, float X,Z}[n]                     (3+13n)
	PT_SC_CONTAINER_DELETE = 3119, // BYTE Count, UINT32 Id[n]                                             (3+4n)
	PT_SC_CONTAINER_CONTENTS = 3120, // v16: UINT32 Id, BYTE N, {BYTE Id, BYTE Count, WORD Dur}[N] (N ≤ MAX_CONTAINER_ITEMS, 최대 167B)
	PT_SC_AIRDROP = 3121,       // UINT32 Id, float X,Z, BYTE SectorX,SectorY, BYTE IsNew                  (17B)
	PT_SC_COVER_HP = 3122,      // WORD CoverId, BYTE Hp                                                   (5B)
	PT_SC_COVER_STATE = 3123,   // BYTE Count, {WORD CoverId, BYTE Destroyed, UINT32 DestroyedAtMs, WORD RegenSec}[n] (3+9n)
	PT_SC_AIRDROP_FORECAST = 3124, // UINT32 DropAtMs, BYTE Count, {float X,Z}[n]                          (7+8n)
	// v8 진영전·파티 (game-spec 18.12)
	PT_SC_TERRITORY = 3125,     // BYTE WarState, BYTE Winner, UINT32 StateEndMs, BYTE Owner[13]           (21B)
	PT_SC_CAPTURE_STATE = 3126, // BYTE Count, {BYTE Region, BYTE Progress, BYTE Holders, BYTE Flags, UINT32 IsolateFlipMs, UINT32 SpawnUnblockMs}[n] (3+12n)
	PT_SC_DEATH_INFO = 3127,    // UINT32 KillerId, WCHAR KillerName[12], UINT32 RespawnAtMs              (34B)
	PT_SC_RESPAWN = 3128,       // float X,Z, WORD Hp, BYTE SpawnPointId                                  (13B)
	PT_SC_WAR_RESULT = 3129,    // BYTE Winner, UINT32 DurationSec, {UINT32 Id, WCHAR Name[12], UINT32 Score}[2] (71B)
	PT_SC_WAR_RESET = 3130,     // UINT32 WarId                                                           (6B)
	PT_SC_PARTY_INFO = 3131,    // char Code[6], UINT32 LeaderId, BYTE Count, {UINT32 Id, WCHAR Name[12], WORD Hp, BYTE Alive}[n] (13+31n)
	PT_SC_PARTY_POS = 3132,     // BYTE Count, {UINT32 Id, float X,Z, WORD Hp, UINT32 RespawnAtMs, BYTE State}[n] (3+19n, v9 State 0 생존 1 빈사 2 사망)
	PT_SC_PARTY_INVITE = 3133,  // UINT32 InviterId, WCHAR InviterName[12]                                (30B)
	PT_SC_PARTY_RESULT = 3134,  // BYTE Code                                                              (3B)
	PT_SC_SPECTATE = 3135,      // UINT32 TargetId                                                        (6B)
	PT_SC_TEAM_COUNT = 3136,    // WORD TotalL, WORD TotalR                                               (6B)
	PT_SC_WAR_POINTS = 3137,    // BYTE Kind(1 깃발, 2 부활 거점), BYTE Start, BYTE Count, {BYTE Region, float X,Z}[n] (5+9n)
	// v9
	PT_SC_PLAYER_DOWN = 3138,   // UINT32 VictimId, UINT32 AttackerId, WORD DownedHp, UINT32 RespawnAtMs, WORD DecayPerSec x100 (빈사 진입, 3x3) (18B)
	PT_SC_REVIVE = 3139,        // UINT32 TargetId, UINT32 ReviverId, BYTE State(0 취소 1 시작 2 완료), UINT32 EndMs (15B)
	PT_SC_LOBBY_INFO = 3140,    // char Code[6], BYTE LeaderSlot, BYTE MySlot, {BYTE Kind(0 빈칸 1 사람 2 봇), WCHAR Name[12]}[4] (110B)
	PT_SC_LOBBY_RESULT = 3141,  // BYTE Code (LOBBY_RES_*)                                                 (3B)
	PT_SC_DUMMY_REQUEST = 3142, // 더미 프로세스에게: char Code[6], BYTE Team, BYTE Count → 그 파티로 봇 접속 (10B)
	// v10
	PT_SC_AMMO = 3143,          // BYTE WeaponId, WORD Ammo, UINT32 ReloadEndMs(0 = 재장전 아님) (서버 보정)   (9B)
	PT_SC_SPIN = 3144,          // UINT32 PlayerId, BYTE On (3x3, 본인 제외)                               (7B)
	PT_SC_MILITIA = 3145,       // UINT32 PlayerId, UINT32 StartMs (0 = 끝) (3x3, 본인 포함)               (10B)
	PT_SC_LOB = 3148,           // v13 (25장): UINT32 ShooterId, BYTE WeaponId, float OX,OZ, BYTE OY, float TX,TZ, BYTE TY, UINT32 StartMs, WORD FlightMs, WORD FuseMs (3x3, 사수 제외) (33B)
	PT_SC_EXPLOSION = 3149,     // v13 (25장): UINT32 ShooterId, BYTE WeaponId, float X,Z, BYTE Y, BYTE Radius(0.1m) (폭발 지점 3x3)  (17B)
	PT_SC_KNOCKBACK = 3150,     // v13 (25장): UINT32 PlayerId, float SX,SZ,EX,EZ, UINT32 StartTimeMs, WORD DurMs, BYTE EndY (3x3, 본인 포함) (29B)
	PT_SC_JUMP = 3147,          // v13: UINT32 PlayerId, UINT32 StartTimeMs, BYTE StartY(0.1m) (3x3, 본인 제외)   (11B)
	// v14 생존전 (game-spec 26장)
	PT_SC_BR_STATE = 3152,      // BYTE Phase(0 대기실 1 비행기 2 진행 3 결과), UINT32 PhaseEndMs, BYTE Alive, BYTE Total, BYTE Humans, UINT32 MatchId (방 전체) (14B)
	PT_SC_BR_START = 3153,      // UINT32 MatchId, UINT32 StartMs, float AX,AZ,BX,BZ, float Speed, WORD FallMs, BYTE Total (방 전체) (33B)
	PT_SC_BR_DROP = 3154,       // UINT32 PlayerId, float X,Z, UINT32 LandAtMs (3x3, 본인 포함) (18B)
	PT_SC_BR_LAND = 3155,       // UINT32 PlayerId, float X,Z, BYTE Y (3x3, 본인 포함. 착지 위치 보정 겸) (15B)
	PT_SC_ZONE = 3156,          // BYTE Stage(255 없음), float CX,CZ,CR, float NX,NZ,NR, UINT32 ShrinkStartMs, UINT32 ShrinkEndMs, WORD DpsX10 (방 전체) (37B)
	PT_SC_BR_RESULT = 3157,     // BYTE Rank, BYTE Total, WORD Kills, UINT32 Damage, UINT32 SurviveMs, UINT32 KillerId, WCHAR KillerName[12] (본인) (42B)
	PT_SC_ITEM_DEFS = 3159,     // v16 (29장): BYTE Count, {BYTE Id, BYTE Cat, BYTE Stack, BYTE Level, WORD V1, WORD V2}[n] (3+8n, 입장 때)
	PT_SC_EQUIP_DUR = 3160,     // v16: BYTE EquipSlot, BYTE Id, WORD Dur (본인, 방탄복 내구도가 줄 때) (6B)
	PT_SC_SMOKE = 3161,         // v16: UINT32 Id, float X,Z, BYTE Y, BYTE Radius(0.1m), UINT32 StartMs, UINT32 EndMs (방 전체, 입장 때 진행 중인 것) (24B)
	PT_SC_GROUND_CREATE = 3162, // v17 (33장): BYTE N, {UINT32 Id, BYTE Item, BYTE Count, WORD Dur, BYTE Acc[2], WORD X20, WORD Z20 (0.05m)}[N] (3+14n, 시야 3x3)
	PT_SC_GROUND_DELETE = 3163, // v17: BYTE N (0 = 전부), UINT32 Id[N]
	PT_SC_STATUS = 3164,        // v17: BYTE Burn, BYTE StickyPct, WORD StickyMs, BYTE TaserPct, WORD TaserMs (본인) (9B)
	PT_SC_BR_FILL_REQUEST = 3158, // 더미 허브에게: BYTE Room, BYTE Count → 그 생존전 방으로 더미 접속 (4B)
	PT_SC_WAR_STATS = 3146,     // UINT32 Kills[2], UINT32 Captures[2], BYTE N[2], {WCHAR Name[12], WORD Kills, WORD Caps, UINT32 Damage}[N0+N1], WORD MyKills, WORD MyCaps, UINT32 MyDamage (최대 352B)
};

// 고정 길이 페이로드 크기 (Type 포함). 수신 검증에 사용
const int LEN_CS_ENTER_GAME = 56;      // v14 (v8 54B + Mode, Squad)
const int LEN_CS_MOVE = 28;            // v12
const int LEN_CS_FIRE = 29;
const int LEN_CS_HIT_REPORT_HEAD = 3;
const int LEN_HIT_ITEM = 17;
const int MAX_HIT_ITEMS = 29;           // 3 + 17*29 = 496 <= 512
const int LEN_CS_PING = 6;
const int LEN_CS_HEARTBEAT = 2;
// v19 구르기 단계 비율 (game-spec 32.5, 클라 GameSession.Roll*와 같게): 돌진 = 시간의 1/3에 거리의 절반,
// 남은 2/3에 나머지 절반 (미끄러지면서 일어나기). 시간·거리는 roll_ms·roll_distance
const float ROLL_DASH_TIME = 1.0f / 3.0f;
const float ROLL_DASH_DIST = 0.5f;
// 구르기 시간 비율 k(0~1) -> 이동 거리 비율
inline float RollProgress(float k)
{
	if (k <= 0.0f) return 0.0f;
	if (k < ROLL_DASH_TIME) return ROLL_DASH_DIST * k / ROLL_DASH_TIME;
	if (k < 1.0f) return ROLL_DASH_DIST + (1.0f - ROLL_DASH_DIST) * (k - ROLL_DASH_TIME) / (1.0f - ROLL_DASH_TIME);
	return 1.0f;
}
const int LEN_CS_ROLL = 22;            // v12
const int LEN_CS_SWITCH_WEAPON = 3;
const int LEN_CS_USE_BANDAGE = 2;
const int LEN_CS_OPEN_CONTAINER = 6;
const int LEN_CS_TAKE_ITEM = 7;
const int LEN_CS_CAPTURE = 4;
const int LEN_CS_RESPAWN_SELECT = 3;
const int LEN_CS_SPECTATE = 6;
const int LEN_CS_PARTY_CREATE = 2;
const int LEN_CS_PARTY_INVITE = 6;
const int LEN_CS_PARTY_INVITE_REPLY = 7;
const int LEN_CS_PARTY_LEAVE = 2;
const int LEN_CS_PARTY_KICK = 6;
const int LEN_CS_REVIVE = 7;
const int LEN_CS_TEAM_COUNT_REQ = 2;
const int LEN_CS_LOBBY_CREATE = 30;
const int LEN_CS_LOBBY_JOIN = 36;
const int LEN_CS_LOBBY_KICK = 3;
const int LEN_CS_LOBBY_BOT = 4;
const int LEN_CS_LOBBY_START = 3;
const int LEN_CS_LOBBY_LEAVE = 2;
const int LEN_CS_RELOAD = 3;
const int LEN_CS_SPIN = 3;
const int LEN_CS_TAKE_RACK = 3;
const int LEN_CS_JUMP = 14;            // v13
const int LEN_CS_LOB = 27;             // v13 (25장)
const int LEN_CS_BR_DROP = 2;          // v14 (26장)
const int LEN_CS_DUMMY_HUB = 18;       // v14
const int LEN_CS_ITEM_MOVE = 9;        // v16 (29장)
const int LEN_CS_PICKUP = 6;           // v17 (33장)
const int LEN_CS_USE_ITEM = 3;
// v14 생존전 (26장)
const uint8_t GAME_MODE_WAR = 0, GAME_MODE_BR = 1;
const uint8_t BR_PHASE_LOBBY = 0, BR_PHASE_PLANE = 1, BR_PHASE_RUNNING = 2, BR_PHASE_END = 3;
const uint8_t ZONE_STAGE_NONE = 255;
const int WAR_STATS_TOP = 5;            // 진영당 피해량 상위 5명
const int LOBBY_SLOTS = 4;
enum en_LOBBY_RESULT : uint8_t
{
	LOBBY_RES_OK = 0,
	LOBBY_RES_NOT_FOUND = 1,
	LOBBY_RES_FULL = 2,
	LOBBY_RES_NO_PERMISSION = 3,
	LOBBY_RES_TEAM_FULL = 4,
	LOBBY_RES_KICKED = 5,
	LOBBY_RES_VERSION = 6,
	LOBBY_RES_STARTED = 7,
};
const uint8_t REVIVE_CANCEL = 0, REVIVE_BEGIN = 1, REVIVE_DONE = 2;
const uint8_t PLAYER_STATE_ALIVE = 0, PLAYER_STATE_DOWNED = 1, PLAYER_STATE_DEAD = 2;
const int DUMMY_TOKEN_LEN = 16;
const int PARTY_CODE_LEN = 6;

// 목록형 패킷의 패킷당 최대 항목 수 (512B 한도)
const int MAX_CREATE_PER_PACKET = 9;    // 3 + 55*9 = 498 (v13 항목 55B: + BYTE Y)
const int MAX_DELETE_PER_PACKET = 127;  // 3 + 4*127 = 511
const int MAX_WEAPON_DEFS_PER_PACKET = 12;   // 3 + 42*12 = 507 (v10 항목 42B: + float MoveMult, WORD SpinUpMs)
const int MAX_CONTAINER_CREATE_PER_PACKET = 39;  // 3 + 13*39 = 510
const int MAX_CONTAINER_DELETE_PER_PACKET = 127;
const int MAX_COVER_STATE_PER_PACKET = 56;          // 3 + 9*56 = 507
const int MAX_ITEM_DEFS_PER_PACKET = 60;            // 3 + 8*60 = 483 (v16)
// v16 인벤토리·장비 (game-spec 29장)
const int EQUIP_W1 = 0, EQUIP_W2 = 1, EQUIP_THROW = 2, EQUIP_VEST = 3, EQUIP_BAG = 4;
const int EQUIP_MAIN2 = 5, EQUIP_GEAR1 = 6, EQUIP_GEAR2 = 7, EQUIP_COUNT = 8;     // v17 (33장): 두 번째 주무기, 보조장비 2칸. EQUIP_W2 = 보조무기(권총)
const int ACC_SLOTS = 4;                            // 장비마다 악세서리 칸 (목록이 정해지기 전까지 모두 0)
const int MAX_INV_SLOTS = 32;                       // 인벤토리 칸 상한 (기본 + 가방)
const int MAX_CONTAINER_ITEMS = 40;                 // 가방 한 개에 담기는 묶음 수 (7 + 4*40 = 167)
// CS_ITEM_MOVE 위치: 0..31 인벤토리 칸, 0x3F 인벤토리 아무 곳(합치고 빈 칸), 0x40+e 장비 칸, 0x80+i 가방 i번째, 0xFE 가방(합치거나 뒤에), 0xFF 알아서
const uint8_t ITEM_LOC_INV_ANY = 0x3F, ITEM_LOC_EQUIP = 0x40, ITEM_LOC_CONTAINER = 0x80, ITEM_LOC_CONT_ANY = 0xFE, ITEM_LOC_AUTO = 0xFF;
// items.txt 종류
const uint8_t ITEM_CAT_GUN = 1, ITEM_CAT_THROW = 2, ITEM_CAT_HEAL = 3, ITEM_CAT_VEST = 4, ITEM_CAT_BAG = 5, ITEM_CAT_ACC = 6;
// v17 (33장): 6 무기 악세서리 / 7 방탄복 악세서리 / 8 가방 악세서리 / 9 보조장비. items.txt v1 = 효과 번호(FX_*), v2 = 수치(%)
const uint8_t ITEM_CAT_ACC_VEST = 7, ITEM_CAT_ACC_BAG = 8, ITEM_CAT_GEAR = 9;
// CS_ITEM_MOVE 위치 추가: 0x60 + 장비칸*4 + k = 그 장비의 k번째 악세서리 칸, 0xFC = 바닥에 버리기
const uint8_t ITEM_LOC_ACC = 0x60, ITEM_LOC_GROUND = 0xFC;
const int MAX_GROUND_PER_PACKET = 36;               // 3 + 14*36 = 507
const uint8_t WCLASS_PISTOL = 1, WCLASS_SHOTGUN = 2, WCLASS_SNIPER = 3, WCLASS_MG = 4, WCLASS_RIFLE = 5, WCLASS_LAUNCHER = 6;
enum en_FX : uint8_t
{
	FX_DAMAGE = 1, FX_COOLDOWN = 2, FX_INCENDIARY = 3, FX_DETONATE = 4, FX_STICKY = 5,
	FX_CHOKE = 10, FX_SNIPER_RAPID = 11, FX_MG_LIGHT = 12, FX_LAUNCHER_DIRECT = 13, FX_LAUNCHER_LOB = 14,
	FX_PISTOL_QUICKDRAW = 15, FX_PISTOL_MOBILE = 16, FX_PISTOL_TASER = 17, FX_RIFLE_MOBILE = 18,
	FX_PLATE_HEAVY = 30, FX_PLATE_LIGHT = 31,
	FX_BAG_FISH = 40, FX_BAG_SQUID = 41, FX_BAG_SHRIMP = 42, FX_BAG_COLLECTOR = 43,
	FX_FIN_ACCEL = 50, FX_FIN_TOP = 51, FX_FIN_SLOW_START = 52,
	FX_FOOT_SPRING = 60, FX_FOOT_DUCK = 61, FX_FOOT_BARE = 62, FX_FOOT_EATWALK = 63,
	FX_BEAK_PICKY = 70, FX_BEAK_FAST = 71, FX_BEAK_OMNI = 72,
	FX_FEATHER_WET = 80, FX_FEATHER_OILY = 81, FX_FEATHER_BELLY = 82, FX_FEATHER_SHOWOFF = 83,
};
const uint32_t HIT_TARGET_COVER = 0x80000000u;      // CS_HIT_REPORT TargetID 최상위 비트 = 파괴 가능 엄폐물
const uint8_t CREATE_FLAG_SPAWN = 0x01;             // SC_CREATE_CHARACTERS Flags: 방금 스폰
const uint8_t CREATE_FLAG_TEAM_R = 0x02;            // SC_CREATE_CHARACTERS Flags: 진영 (0 L, 1 R) (v8)
const uint8_t CREATE_FLAG_DOWNED = 0x04;            // v9: 빈사 상태
const uint8_t CREATE_FLAG_FALLING = 0x08;           // v14: 낙하 중 (착지는 SC_BR_LAND)
const int LEN_SC_ENTER_GAME = 71;      // v14 (v13 70B + BYTE Mode)
const int MAX_CAPTURE_STATE_PER_PACKET = 42;        // 3 + 12*42 = 507
const int MAX_WAR_POINTS_PER_PACKET = 56;           // 5 + 9*56 = 509
const uint32_t SPECTATE_NEXT = 0xFFFFFFFFu;         // v9 CS_SPECTATE: 다음 교전 중 플레이어
const uint8_t SPAWN_POINT_BASE = 255;               // CS_RESPAWN_SELECT / SC_RESPAWN: 본진 거점 자동 선택
const int LEN_SC_PLAYER_COUNT = 6;

enum en_ENTER_RESULT : uint8_t
{
	ENTER_OK = 0,
	ENTER_SERVER_FULL = 1,
	ENTER_VERSION_MISMATCH = 2,
	ENTER_INVALID_NAME = 3,
	ENTER_TEAM_LOCKED = 4,
	ENTER_PARTY_NOT_FOUND = 5,
	ENTER_PARTY_FULL = 6,
	ENTER_BAD_TOKEN = 7,
	ENTER_MATCH_RUNNING = 8,    // v14: 생존전 판이 진행 중이고 대기실이 열린 방이 없다
};

enum en_KICK_REASON : uint8_t
{
	KICK_TIMEOUT = 1,
	KICK_INVALID_PACKET = 2,
	KICK_CHEAT_SUSPECT = 3,
	KICK_SERVER_SHUTDOWN = 4,
};

// v6 아이템 슬롯 / 컨테이너 (game-spec 6)
enum en_SLOT : uint8_t
{
	SLOT_SPECIAL = 1,
	SLOT_PISTOL = 2,
	SLOT_BANDAGE = 3,
	SLOT_MAIN2 = 4,             // v17 두 번째 주무기 (키 2)
};
// 장착 슬롯 -> 배열 위치 (탄·쿨타임): 0 주무기 1, 1 권총, 2 주무기 2
inline int SlotIndex(uint8_t slot) { return slot == SLOT_SPECIAL ? 0 : (slot == SLOT_MAIN2 ? 2 : 1); }

enum en_ITEM : uint8_t
{
	ITEM_SPECIAL_WEAPON = 1,
	ITEM_BANDAGE = 3,
	ITEM_ALL = 4,               // v9: 특수 무기 + 붕대 모두
};

enum en_CONTAINER_TYPE : uint8_t
{
	CONTAINER_BAG = 1,
	CONTAINER_AIRDROP = 2,
};

// v8 파티 모드 (CS_ENTER_GAME.PartyMode)
enum en_PARTY_MODE : uint8_t
{
	PARTY_MODE_SOLO = 0,
	PARTY_MODE_CREATE = 1,
	PARTY_MODE_JOIN = 2,
};

// v8 SC_PARTY_RESULT.Code
enum en_PARTY_RESULT : uint8_t
{
	PARTY_RES_OK = 0,
	PARTY_RES_NO_TARGET = 1,
	PARTY_RES_TARGET_HAS_PARTY = 2,
	PARTY_RES_FULL = 3,
	PARTY_RES_NO_PERMISSION = 4,
	PARTY_RES_DECLINED = 5,
	PARTY_RES_TIMEOUT = 6,
	PARTY_RES_KICKED = 7,
};

// v8 SC_CAPTURE_STATE.Flags
const uint8_t CAPTURE_FLAG_ISOLATED = 0x01;
const uint8_t CAPTURE_FLAG_SPAWN_BLOCKED = 0x02;
const uint8_t CAPTURE_FLAG_PROG_R = 0x04;          // v9: 게이지가 R 진영 쪽 (중립 구역은 먼저 올린 진영)
