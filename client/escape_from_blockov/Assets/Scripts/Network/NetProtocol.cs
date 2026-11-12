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

        public const uint ProtocolVersion = 8;   // v6: 아이템·구르기·에어드랍·가방, v7: 파괴 가능 엄폐물·에어드랍 예고·스폰 플래그, v8: 진영전·파티 (game-spec 18장)
        public const int NameLength = 12;     // WCHAR Name[12]
        public const int MaxHitItems = 29;    // CS_HIT_REPORT (3 + 17n <= 512)
        public const uint HitTargetCover = 0x80000000u;   // CS_HIT_REPORT TargetID = 0x80000000 | CoverId
        public const byte CreateFlagSpawn = 0x01;         // SC_CREATE_CHARACTERS Flags bit0 = 방금 스폰
        public const byte CreateFlagTeamR = 0x02;         // v8: Flags bit1 = 진영 R
        public const int PartyCodeLength = 6;
        public const int DummyTokenLength = 16;
        public const byte SpawnPointBase = 255;           // CS_RESPAWN_SELECT: 본진 자동
    }

    /// <summary>패킷 타입. 서버 GameServer/GameProtocol.h 와 1:1.</summary>
    public enum PacketType : ushort
    {
        // C -> S
        CS_ENTER_GAME = 3000,
        CS_MOVE = 3001,
        CS_FIRE = 3002,
        CS_HIT_REPORT = 3003,
        CS_PING = 3004,
        CS_HEARTBEAT = 3005,
        CS_ROLL = 3006,             // float StartX, StartZ, DirX, DirZ
        CS_SWITCH_WEAPON = 3007,    // BYTE Slot (1 특수 무기, 2 기본 무기)
        CS_USE_BANDAGE = 3008,
        CS_OPEN_CONTAINER = 3009,   // UINT32 ContainerId
        CS_TAKE_ITEM = 3010,        // UINT32 ContainerId, BYTE Item (1 특수 무기, 3 붕대)
        // v8 진영전·파티 (game-spec 18.12)
        CS_CAPTURE = 3011,          // BYTE Begin, BYTE Region
        CS_RESPAWN_SELECT = 3012,   // BYTE SpawnPointId (255 = 본진)
        CS_SPECTATE = 3013,         // UINT32 TargetId (0 = 사망 지점)
        CS_PARTY_CREATE = 3014,
        CS_PARTY_INVITE = 3015,     // UINT32 TargetId
        CS_PARTY_INVITE_REPLY = 3016, // UINT32 InviterId, BYTE Accept
        CS_PARTY_LEAVE = 3017,
        CS_PARTY_KICK = 3018,       // UINT32 TargetId

        // S -> C
        SC_ENTER_GAME = 3100,
        SC_WEAPON_DEFS = 3101,
        SC_CREATE_CHARACTERS = 3102,
        SC_DELETE_CHARACTERS = 3103,
        SC_MOVE = 3104,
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
        SC_INVENTORY = 3115,        // BYTE Equipped, BYTE SpecialWeaponId, WORD Durability, BYTE Bandages
        SC_ROLL = 3116,             // UINT32 PlayerId, float StartX, StartZ, EndX, EndZ
        SC_HP = 3117,               // UINT32 PlayerId, WORD Hp
        SC_CONTAINER_CREATE = 3118, // BYTE Count, {UINT32 Id, BYTE Type, float X, Z}[n]
        SC_CONTAINER_DELETE = 3119, // BYTE Count, UINT32 Id[n]
        SC_CONTAINER_CONTENTS = 3120, // UINT32 Id, BYTE SpecialWeaponId, WORD Durability, BYTE Bandages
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
        SC_PARTY_POS = 3132,        // BYTE Count, {UINT32 Id, float X, Z, WORD Hp, UINT32 RespawnAtMs}[n]
        SC_PARTY_INVITE = 3133,     // UINT32 InviterId, WCHAR InviterName[12]
        SC_PARTY_RESULT = 3134,     // BYTE Code
        SC_SPECTATE = 3135,         // UINT32 TargetId
        SC_TEAM_COUNT = 3136,       // WORD TotalL, WORD TotalR
        SC_WAR_POINTS = 3137,       // BYTE Kind(1 깃발, 2 부활 거점), BYTE Start, BYTE Count, {BYTE Region, float X, Z}[n]
    }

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
