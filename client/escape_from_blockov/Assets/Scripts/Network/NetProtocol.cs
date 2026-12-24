namespace Blockov.Net
{
    /// <summary>
    /// 서버 NetLib 와이어 규약 상수. 서버 NetLibraryProtocol.h / Packet.h / GameServer/GameProtocol.h 와 일치해야 한다.
    /// | Code(1) | Len(2) | RandKey(1) | CheckSum(1) | Payload(Len) |
    /// 암호화 미사용: RandKey/CheckSum = 0, Payload 평문.
    /// </summary>
    public static class NetConst
    {
        public const byte HeaderCode = 119;   // 0x77
        public const int HeaderSize = 5;
        public const int MaxPayload = 512;    // 서버 PAYLOAD_LEN_DEFAULT

        public const uint ProtocolVersion = 17;  // v17: 무기군 18종·주무기 2칸·보조장비·악세서리·바닥 아이템·상태 이상·소모품 3종 (game-spec 33장).   // v16: 인벤토리·장비창·방탄복·가방·투척 칸·사망 가방 전 소지품·연막탄 (CS_ITEM_MOVE, SC_ITEM_DEFS, SC_INVENTORY·SC_CONTAINER_CONTENTS 새 형식, SC_EQUIP_DUR, SC_SMOKE, game-spec 29장).   // v15: 탄 높이 판정 (CS_FIRE 마지막 바이트 = Slope, SC_FIRE + Slope, game-spec 27장).   // v14: 생존전 뼈대 (CS_ENTER_GAME +Mode·Squad, SC_ENTER_GAME +Mode, 대기실·비행기·낙하·자기장·결과, game-spec 26장).   // v13: 높이 필드·점프 (CS_JUMP/SC_JUMP, SC_MOVE·SC_CREATE_CHARACTERS 발 높이, SC_ENTER_GAME 바닥 높이 해시, game-spec 24장).   // v12: 이동·구르기에 보낸 클라의 서버 시각 → 원격 보간 기준 (game-spec 23장).   // v11: 섬 맵 960x480 · 거점 연결표 영토 13개 (game-spec 22장).   // v10: 탄창·재장전·기관총 예열·본진 진열대·민병대·전쟁 통계 (game-spec 20장).   // v6: 아이템·구르기·에어드랍·가방, v7: 파괴 가능 엄폐물·에어드랍 예고·스폰 플래그, v8: 진영전·파티, v9: 7x5 맵·중립·영역 점령·빈사·로비 (game-spec 19장)
        public const int NameLength = 12;     // WCHAR Name[12]
        public const int MaxHitItems = 29;    // CS_HIT_REPORT (3 + 17n <= 512)
        public const uint HitTargetCover = 0x80000000u;   // CS_HIT_REPORT TargetID = 0x80000000 | CoverId
        public const byte CreateFlagSpawn = 0x01;         // SC_CREATE_CHARACTERS Flags bit0 = 방금 스폰
        public const byte CreateFlagTeamR = 0x02;         // v8: Flags bit1 = 진영 R
        public const byte CreateFlagDowned = 0x04;        // v9: Flags bit2 = 빈사
        public const byte CreateFlagFalling = 0x08;       // v14: Flags bit3 = 낙하 중 (착지는 SC_BR_LAND)
        public const byte ModeWar = 0, ModeBr = 1;        // v14 CS_ENTER_GAME.Mode
        public const byte ZoneNone = 255;                 // v14 SC_ZONE.Stage: 자기장 없음
        public const uint SpectateNext = 0xFFFFFFFFu;     // v9 CS_SPECTATE: 다음 교전 중 플레이어
        public const int LobbySlots = 4;
        public const byte ItemSpecial = 1, ItemBandage = 3, ItemAll = 4;   // CS_TAKE_ITEM.Item (v9: 4 = 모두)
        public const int PartyCodeLength = 6;
        public const int DummyTokenLength = 16;
        public const byte SpawnPointBase = 255;           // CS_RESPAWN_SELECT: 본진 자동
        // v16 인벤토리 (game-spec 29장). 장비 칸 순서, CS_ITEM_MOVE 위치
        public const int EquipW1 = 0, EquipW2 = 1, EquipThrow = 2, EquipVest = 3, EquipBag = 4, EquipMain2 = 5, EquipGear1 = 6, EquipGear2 = 7, EquipCount = 8, AccSlots = 4, MaxInvSlots = 32;
        public const byte LocInvAny = 0x3F, LocEquip = 0x40, LocContainer = 0x80, LocContAny = 0xFE, LocAuto = 0xFF;
        public const byte CatGun = 1, CatThrow = 2, CatHeal = 3, CatVest = 4, CatBag = 5, CatAcc = 6, CatAccVest = 7, CatAccBag = 8, CatGear = 9;
        // v17 (33장): 0x60 + 장비칸*4 + k = 악세서리 칸, 0xFC = 바닥에 버리기
        public const byte LocAcc = 0x60, LocGround = 0xFC;
    }

    /// <summary>패킷 타입. 서버 GameServer/GameProtocol.h 와 1:1.</summary>
    public enum PacketType : ushort
    {
        // C -> S
        CS_ENTER_GAME = 3000,
        CS_MOVE = 3001,             // float PosX, PosZ, VelX, VelZ, Aim, UINT16 Seq, UINT32 SendTimeMs (v12)
        CS_FIRE = 3002,
        CS_HIT_REPORT = 3003,
        CS_PING = 3004,
        CS_HEARTBEAT = 3005,
        CS_ROLL = 3006,             // float StartX, StartZ, DirX, DirZ, UINT32 SendTimeMs (v12)
        CS_SWITCH_WEAPON = 3007,    // BYTE Slot (1 특수 무기, 2 기본 무기)
        CS_USE_BANDAGE = 3008,
        CS_OPEN_CONTAINER = 3009,   // UINT32 ContainerId
        CS_TAKE_ITEM = 3010,        // UINT32 ContainerId, BYTE Item (1 특수 무기, 3 붕대, 4 모두)
        // v8 진영전·파티 (game-spec 18.12)
        CS_CAPTURE = 3011,          // (v9 미사용: 영역 안에 서 있으면 점령)
        CS_RESPAWN_SELECT = 3012,   // BYTE SpawnPointId (255 = 본진)
        CS_SPECTATE = 3013,         // UINT32 TargetId (0 = 사망 지점, 0xFFFFFFFF = 다음 교전 중 플레이어)
        CS_PARTY_CREATE = 3014,
        CS_PARTY_INVITE = 3015,     // UINT32 TargetId
        CS_PARTY_INVITE_REPLY = 3016, // UINT32 InviterId, BYTE Accept
        CS_PARTY_LEAVE = 3017,
        CS_PARTY_KICK = 3018,       // (v9 미사용)
        // v9 빈사·타이틀 로비 (game-spec 19장)
        CS_REVIVE = 3019,           // UINT32 TargetId, BYTE Begin (1 시작 / 0 그만)
        CS_TEAM_COUNT_REQ = 3020,   // 입장 전 → SC_TEAM_COUNT
        CS_LOBBY_CREATE = 3021,     // UINT32 Version, WCHAR Name[12]
        CS_LOBBY_JOIN = 3022,       // UINT32 Version, WCHAR Name[12], char Code[6]
        CS_LOBBY_KICK = 3023,       // BYTE Slot (파티장)
        CS_LOBBY_BOT = 3024,        // BYTE Slot, BYTE Add (파티장)
        CS_LOBBY_START = 3025,      // BYTE Team (파티장)
        CS_LOBBY_LEAVE = 3026,
        // v10 (game-spec 20장)
        CS_RELOAD = 3027,           // BYTE WeaponId
        CS_SPIN = 3028,             // BYTE On (기관총 예열)
        CS_TAKE_RACK = 3029,        // BYTE WeaponId (본진 진열대)
        // v13 (game-spec 24장)
        CS_JUMP = 3030,             // float StartX, StartZ, UINT32 SendTimeMs
        CS_LOB = 3031,              // v13 곡사·투척 (25장): UINT32 ShotSeq, BYTE WeaponId, float OX, OZ, TX, TZ, UINT32 SendTimeMs
        // v14 생존전 (26장)
        CS_BR_DROP = 3032,          // 비행기에서 뛰어내리기 (F)
        // v16 (29장)
        CS_ITEM_MOVE = 3034,        // BYTE From, BYTE To, BYTE Count(0 = 전부), UINT32 ContainerId
        CS_PICKUP = 3035,           // v17: UINT32 GroundId
        CS_USE_ITEM = 3036,         // v17: BYTE ItemId (물고기·오징어·새우)

        // S -> C
        SC_ENTER_GAME = 3100,
        SC_WEAPON_DEFS = 3101,
        SC_CREATE_CHARACTERS = 3102,
        SC_DELETE_CHARACTERS = 3103,
        SC_MOVE = 3104,             // UINT32 PlayerId, float X, Z, VX, VZ, Aim, UINT32 TimeMs (v12: 보낸 클라 시각, 서버 검증), BYTE Y (v13 발 높이 0.1m)
        SC_POSITION_CORRECT = 3105,
        SC_FIRE = 3106,
        SC_DAMAGE = 3107,
        SC_PLAYER_DIE = 3108,
        SC_DEATH_RESULT = 3109,
        SC_SCORE = 3110,
        SC_RANKING_TOP3 = 3111,
        SC_KICK = 3112,
        SC_PONG = 3113,
        SC_PLAYER_COUNT = 3114,     // UINT32 TotalPlayers (서버 전체 접속 인원, 접속·해제 시 방송)
        SC_INVENTORY = 3115,        // v16: BYTE Equipped, BYTE Capacity, {BYTE Id, Count, WORD Dur, BYTE Acc[4]}[5], BYTE N, {BYTE Slot, Id, Count, WORD Dur}[N]
        SC_ROLL = 3116,             // UINT32 PlayerId, float StartX, StartZ, EndX, EndZ, UINT32 StartTimeMs (v12)
        SC_HP = 3117,               // UINT32 PlayerId, WORD Hp
        SC_CONTAINER_CREATE = 3118, // BYTE Count, {UINT32 Id, BYTE Type, float X, Z}[n]
        SC_CONTAINER_DELETE = 3119, // BYTE Count, UINT32 Id[n]
        SC_CONTAINER_CONTENTS = 3120, // v16: UINT32 Id, BYTE N, {BYTE Id, Count, WORD Dur}[N]
        SC_AIRDROP = 3121,          // UINT32 Id, float X, Z, BYTE SectorX, SectorY, BYTE IsNew
        SC_COVER_HP = 3122,         // WORD CoverId, BYTE Hp
        SC_COVER_STATE = 3123,      // BYTE Count, {WORD CoverId, BYTE Destroyed, UINT32 DestroyedAtMs, WORD RegenSec}[n]
        SC_AIRDROP_FORECAST = 3124, // UINT32 DropAtMs, BYTE Count, {float X, Z}[n]
        // v8 진영전·파티 (game-spec 18.12)
        SC_TERRITORY = 3125,        // BYTE WarState, BYTE Winner, UINT32 StateEndMs, BYTE Owner[13]
        SC_CAPTURE_STATE = 3126,    // BYTE Count, {BYTE Region, Progress, Holders, Flags, UINT32 IsolateFlipMs, SpawnUnblockMs}[n]
        SC_DEATH_INFO = 3127,       // UINT32 KillerId, WCHAR KillerName[12], UINT32 RespawnAtMs
        SC_RESPAWN = 3128,          // float X, Z, WORD Hp, BYTE SpawnPointId
        SC_WAR_RESULT = 3129,       // BYTE Winner, UINT32 DurationSec, {UINT32 Id, WCHAR Name[12], UINT32 Score}[2]
        SC_WAR_RESET = 3130,        // UINT32 WarId
        SC_PARTY_INFO = 3131,       // char Code[6], UINT32 LeaderId, BYTE Count, {UINT32 Id, WCHAR Name[12], WORD Hp, BYTE Alive}[n]
        SC_PARTY_POS = 3132,        // BYTE Count, {UINT32 Id, float X, Z, WORD Hp, UINT32 RespawnAtMs, BYTE State(0 생존 1 빈사 2 사망)}[n]
        SC_PARTY_INVITE = 3133,     // UINT32 InviterId, WCHAR InviterName[12]
        SC_PARTY_RESULT = 3134,     // BYTE Code
        SC_SPECTATE = 3135,         // UINT32 TargetId
        SC_TEAM_COUNT = 3136,       // WORD TotalL, WORD TotalR
        SC_WAR_POINTS = 3137,       // BYTE Kind(1 깃발, 2 부활 거점), BYTE Start, BYTE Count, {BYTE Region, float X, Z}[n]
        // v9
        SC_PLAYER_DOWN = 3138,      // UINT32 VictimId, AttackerId, WORD DownedHp, UINT32 RespawnAtMs, WORD DecayPerSec x100
        SC_REVIVE = 3139,           // UINT32 TargetId, ReviverId, BYTE State(0 취소 1 시작 2 완료), UINT32 EndMs
        SC_LOBBY_INFO = 3140,       // char Code[6], BYTE LeaderSlot, MySlot, {BYTE Kind(0 빈칸 1 사람 2 봇), WCHAR Name[12]}[4]
        SC_LOBBY_RESULT = 3141,     // BYTE Code
        SC_DUMMY_REQUEST = 3142,    // (더미 프로세스 전용)
        // v10
        SC_AMMO = 3143,             // BYTE WeaponId, WORD Ammo, UINT32 ReloadEndMs (서버 보정)
        SC_SPIN = 3144,             // UINT32 PlayerId, BYTE On
        SC_MILITIA = 3145,          // UINT32 PlayerId, UINT32 StartMs (0 = 끝)
        SC_WAR_STATS = 3146,        // 결과창 통계 (진영 킬·점령, 진영별 피해량 상위 5, 내 기록)
        SC_JUMP = 3147,             // v13: UINT32 PlayerId, UINT32 StartTimeMs, BYTE StartY (0.1m)
        SC_LOB = 3148,              // v13 (25장): UINT32 Shooter, BYTE Weapon, float OX, OZ, BYTE OY, float TX, TZ, BYTE TY, UINT32 StartMs, WORD FlightMs, WORD FuseMs
        SC_EXPLOSION = 3149,        // v13: UINT32 Shooter, BYTE Weapon, float X, Z, BYTE Y, BYTE Radius(0.1m)
        SC_KNOCKBACK = 3150,        // v13: UINT32 PlayerId, float SX, SZ, EX, EZ, UINT32 StartTimeMs, WORD DurMs, BYTE EndY
        // v14 생존전 (26장)
        SC_BR_STATE = 3152,         // BYTE Phase(0 대기실 1 비행기 2 진행 3 결과), UINT32 PhaseEndMs, BYTE Alive, BYTE Total, BYTE Humans, UINT32 MatchId
        SC_BR_START = 3153,         // UINT32 MatchId, UINT32 StartMs, float AX, AZ, BX, BZ, float Speed, WORD FallMs, BYTE Total
        SC_BR_DROP = 3154,          // UINT32 PlayerId, float X, Z, UINT32 LandAtMs
        SC_BR_LAND = 3155,          // UINT32 PlayerId, float X, Z, BYTE Y
        SC_ZONE = 3156,             // BYTE Stage(255 없음), float CX, CZ, CR, NX, NZ, NR, UINT32 ShrinkStartMs, ShrinkEndMs, WORD DpsX10
        // v16 (29장)
        SC_ITEM_DEFS = 3159,        // BYTE Count, {BYTE Id, Cat, Stack, Level, WORD V1, V2}[n]
        SC_EQUIP_DUR = 3160,        // BYTE EquipSlot, BYTE Id, WORD Dur (방탄복 내구도)
        SC_SMOKE = 3161,            // UINT32 Id, float X, Z, BYTE Y, BYTE Radius(0.1m), UINT32 StartMs, EndMs
        SC_GROUND_CREATE = 3162,    // v17: BYTE N, {UINT32 Id, BYTE Item, Count, WORD Dur, BYTE Acc[2], WORD X20, Z20}[N]
        SC_GROUND_DELETE = 3163,    // v17: BYTE N (0 = 전부), UINT32 Id[N]
        SC_STATUS = 3164,           // v17: BYTE Burn, BYTE StickyPct, WORD StickyMs, BYTE TaserPct, WORD TaserMs (본인)
        SC_BR_RESULT = 3157,        // BYTE Rank, BYTE Total, WORD Kills, UINT32 Damage, UINT32 SurviveMs, UINT32 KillerId, WCHAR KillerName[12]
    }

    /// <summary>v9 SC_LOBBY_RESULT.Code</summary>
    public enum LobbyResult : byte
    {
        Ok = 0,
        NotFound = 1,
        Full = 2,
        NoPermission = 3,
        TeamFull = 4,
        Kicked = 5,
        Version = 6,
        Started = 7,
    }

    /// <summary>v9 SC_REVIVE.State</summary>
    public enum ReviveState : byte { Cancel = 0, Begin = 1, Done = 2 }

    public enum EnterResult : byte
    {
        Ok = 0,
        ServerFull = 1,
        VersionMismatch = 2,
        InvalidName = 3,
        TeamLocked = 4,
        PartyNotFound = 5,
        PartyFull = 6,
        BadToken = 7,
        MatchRunning = 8,   // v14: 생존전 판이 진행 중 (대기실이 열린 방이 없음)
    }

    /// <summary>v8 CS_ENTER_GAME.PartyMode</summary>
    public enum PartyMode : byte
    {
        Solo = 0,
        Create = 1,
        Join = 2,
    }

    /// <summary>v8 SC_PARTY_RESULT.Code</summary>
    public enum PartyResult : byte
    {
        Ok = 0,
        NoTarget = 1,
        TargetHasParty = 2,
        Full = 3,
        NoPermission = 4,
        Declined = 5,
        Timeout = 6,
        Kicked = 7,
    }

    public enum KickReason : byte
    {
        None = 0,
        Timeout = 1,
        InvalidPacket = 2,
        CheatSuspect = 3,
        ServerShutdown = 4,
    }
}
