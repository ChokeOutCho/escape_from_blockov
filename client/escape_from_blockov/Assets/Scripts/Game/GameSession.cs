using System.Collections.Generic;
using Blockov.Net;

namespace Blockov.Game
{
    /// <summary>서버 무기 정의 (SC_WEAPON_DEFS, game-spec 5.1)</summary>
    public sealed class WeaponDef
    {
        public byte Id;
        public ushort Damage;
        public float Range;
        public float ProjectileSpeed;
        public ushort FireIntervalMs;
        public float ProjectileRadius;
        public ushort MagazineSize;
        public ushort ReloadMs;
        public float SpreadDeg;
        public byte Pellets;
        public byte Pierce;
        /// <summary>발사 방향 무작위 흔들림 ±JitterDeg (v6)</summary>
        public float JitterDeg;
        /// <summary>특수 무기 최대 내구도(발사 횟수). 0 = 무한</summary>
        public ushort Durability;
        /// <summary>1 특수 무기, 2 기본 무기</summary>
        public byte Slot;
        /// <summary>v10 들고 있을 때 이동속도 배율 / 예열(ms, 기관총)</summary>
        public float MoveMult = 1f;
        public ushort SpinUpMs;
        /// <summary>v13 (game-spec 25장): 0 직사 / 1 유탄(짧게 = 직사 후 폭발, 길게 = 곡사) / 2 투척(수류탄). 폭발 반경(m)</summary>
        public byte Kind;
        public float BlastRadius;
        /// <summary>착탄 뒤 폭발까지(ms, 수류탄). 연습장 사본에서만 채운다 (서버는 SC_LOB.FuseMs로 보냄)</summary>
        public ushort FuseMs;
        public bool Explosive => Kind != 0;
        public string Name;
    }

    public struct RankEntry
    {
        public byte Rank;
        public uint PlayerId;
        public string Name;
        public uint Score;
        public byte Team;       // v8
    }

    /// <summary>v8 사망 정보 (SC_DEATH_INFO): 연결은 유지되고 RespawnAtMs(서버 시각)에 부활 (game-spec 18.4)</summary>
    public sealed class DeathInfo
    {
        public uint KillerId;
        public string KillerName;
        public double RespawnAtMs;
    }

    /// <summary>
    /// 씬 사이에 유지되는 현재 게임 정보 (Title → TestArena).
    /// SC_ENTER_GAME 수신 시 채워지고, 타이틀 복귀 시 초기화된다.
    /// </summary>
    public static class GameSession
    {
        public static string RequestedName = "";
        /// <summary>v8 타이틀에서 고른 진영(0 L, 1 R)·파티 모드·코드</summary>
        public static byte RequestedTeam;
        public static PartyMode RequestedPartyMode = PartyMode.Solo;
        public static string RequestedPartyCode = "";
        public static byte RequestedMode = Blockov.Net.NetConst.ModeBr;      // v14 타이틀에서 고른 모드
        public static byte Mode;                                              // v14 들어간 방의 모드 (SC_ENTER_GAME)
        public static bool IsBR => Mode == Blockov.Net.NetConst.ModeBr;

        /// <summary>v8 내 진영 (SC_ENTER_GAME.Team). 0 = 블루팀(L, 왼쪽), 1 = 레드팀(R, 오른쪽). v9: 영토 소유 2 = 중립</summary>
        public static byte MyTeam;
        public const byte TeamL = 0, TeamR = 1, TeamNeutral = 2;
        public static string TeamName(byte t) => t == TeamL ? "A팀" : t == TeamR ? "B팀" : "중립";
        public static readonly UnityEngine.Color ColorL = new UnityEngine.Color(0.3f, 0.6f, 1f);
        public static readonly UnityEngine.Color ColorR = new UnityEngine.Color(1f, 0.33f, 0.3f);
        public static readonly UnityEngine.Color ColorNeutral = new UnityEngine.Color(0.72f, 0.72f, 0.72f);
        public static readonly UnityEngine.Color ColorParty = new UnityEngine.Color(0.55f, 0.95f, 0.35f);
        /// <summary>v10 (20.9): 색은 나를 기준으로 — 우리 진영 파랑(ColorL), 상대 진영 빨강(ColorR), 중립 회색</summary>
        public static UnityEngine.Color TeamColor(byte t) => t == TeamNeutral || t > TeamR ? ColorNeutral : (t == MyTeam ? ColorL : ColorR);
        public const float CaptureRange = 20f;        // 서버 capture_range (v10 20.4)

        public static uint MyPlayerId;
        public static string MyName = "";
        public static byte RoomNo;
        public static float SpawnX, SpawnZ;
        public static ushort Hp, MaxHp;
        public static float MoveSpeed = 12f;
        public static float CharacterRadius = 0.5f;
        public static byte WeaponId;
        /// <summary>서버가 읽은 엄폐물 맵의 해시 (클라 ObstacleMap.Hash와 달라야 할 이유가 없음)</summary>
        public static uint MapHash;
        public static uint FloorHash;          // v13 서버 바닥 높이 해시 (클라 ObstacleMap.FloorHash와 비교)
        // v13 높이·점프 (game-spec 24장). 서버 game_config.txt jump_velocity/gravity/step_height/jump_cooldown_ms와 같게
        //  v17 (game-spec 30장): 9.5 / 30 → 7 / 16.33 (최고 높이 1.5m 그대로, 체공 0.63 → 0.86초로 느리게)
        public const float JumpVelocity = 7f, Gravity = 16.33f, StepHeight = 0.4f, JumpCooldown = 0.6f;
        // v17 슬라이딩 (game-spec 30장, 클라 전용 수치. 서버는 최대 속도 = move_speed × sprint_multiplier만 검사)
        //  Shift를 누르고 있으면 배로 미끄러진다. 자동차처럼 W 가속 · S 브레이크 · A/D 방향 전환, 아무것도 안 누르면 천천히 느려진다
        public const float SlideStartSpeed = 4f;       // 슬라이딩 시작 속도 (걷기 6보다 느리게 엎드려 출발)
        public const float SlideAccel = 2.5f;          // W: 4 → 최대 14 m/s까지 4초
        public const float SlideCoastDecel = 1.5f;     // 손을 떼고 미끄러질 때 감속
        public const float SlideBrakeDecel = 14f;      // S 브레이크
        public const float SlideExitDecel = 20f;       // Shift를 떼면 걷기 속도까지 빠르게 줄어든다 (그동안 사격 불가)
        public const float SlideTurnDegPerSec = 120f;  // A/D 회전 (최대)
        public const float SlideFullTurnSpeed = 4f;    // 이 속도 이상에서 최대 회전 (멈춰 있으면 돌지 않음)
        public const float BrFallSpeed = 18f;     // v14 생존전 낙하 중 수평 속도 (서버 br_fall_speed와 같게)
        /// <summary>Shift 달리기 속도 배율 (서버 설정 sprint_multiplier)</summary>
        public static float SprintMultiplier = 1.2f;
        /// <summary>서버 전체 접속 인원 (SC_PLAYER_COUNT, 입장·퇴장 시 서버가 방송)</summary>
        public static int OnlineCount;

        public static uint Score;
        public static uint Kills;
        public static float EnterRealtime;

        public static readonly Dictionary<byte, WeaponDef> Weapons = new Dictionary<byte, WeaponDef>();
        public static readonly List<RankEntry> Top3 = new List<RankEntry>();
        /// <summary>사망 중이면 사망 정보 (부활하면 null)</summary>
        public static DeathInfo Death;

        /// <summary>타이틀에 표시할 메시지 (입장 실패, 연결 끊김 사유 등)</summary>
        public static string TitleMessage;

        public static bool InGame => Practice || (NetworkManager.Instance != null && NetworkManager.Instance.CurrentState == NetworkManager.State.InGame);

        ////////////////////////////////////////////////////////////////
        // 오프라인 연습장 (PracticeRange): 서버 없이 클라만으로. 무기 표는 Resources/Data/weapons.txt(서버 weapons.txt 사본)
        ////////////////////////////////////////////////////////////////
        public static bool Practice;
        public const byte ModePractice = 255;
        public const string BundledWeaponsPath = "Data/weapons";
        /// <summary>서버 game_config.txt blast_min_mult (폭발 반경 끝 피해 배율)</summary>
        public const float BlastMinMult = 0.3f;

        /// <summary>타이틀 [연습장]: 서버 입장 대신 로컬 상태를 채운다. 맵은 PracticeRange.LoadMap</summary>
        public static void StartPractice(string name)
        {
            Practice = true;
            Mode = ModePractice;
            MyPlayerId = 1;
            MyName = string.IsNullOrEmpty(name) ? "연습생" : name;
            RoomNo = 0;
            MyTeam = TeamL;
            MaxHp = 100; Hp = 100;          // 서버 max_hp
            MoveSpeed = 6f;                 // 서버 move_speed (v17)
            CharacterRadius = 0.5f;         // 서버 character_radius
            SprintMultiplier = 2.3334f;     // 서버 sprint_multiplier (v17 슬라이딩 최대 6 × 2.3334 = 14 m/s)
            Score = 0; Kills = 0; OnlineCount = 0;
            Death = null;
            Top3.Clear();
            LoadBundledWeapons();
            PistolWeaponId = 1;
            foreach (var w in Weapons.Values) if (w.Slot == SlotPistol) { PistolWeaponId = w.Id; break; }
            WeaponId = PistolWeaponId;
            Equipped = SlotPistol;
            SpecialWeaponId = 0;
            SpecialDurability = 0;
            ResetInventory();
            LoadDefaultItems();
            Capacity = (byte)InventoryBaseSlots;
            Bandages = MaxBandages;
            SetThrowSlot(7, MaxGrenades);
            MilitiaStart = -100f; MilitiaStartMs = -1;
            WarSession.Reset();
            BrSession.Reset();
            RefillAmmo();
            EnterRealtime = UnityEngine.Time.realtimeSinceStartup;
            PracticeRange.LoadMap();
            SpawnX = PracticeRange.SpawnPos.x; SpawnZ = PracticeRange.SpawnPos.y;
        }

        /// <summary>플레이 시작마다 (PlaySessionReset): 이전 플레이의 연습장·방 상태를 지운다</summary>
        internal static void ResetStatics()
        {
            Practice = false;
            Mode = 0;
            Death = null;
            TitleMessage = null;
            Reloading = false;
            Weapons.Clear();
            Top3.Clear();
        }

        public static void EndPractice()
        {
            if (!Practice) return;
            Practice = false;
            Mode = 0;
            ObstacleMap.ResetToDefault();
        }

        /// <summary>서버 weapons.txt 형식: id name damage range speed intervalMs radius magazine reloadMs spreadDeg pellets pierce jitterDeg durability slot movePct spinUpMs [kind blastRadius fuseMs]</summary>
        public static void LoadBundledWeapons()
        {
            Weapons.Clear();
            var ta = UnityEngine.Resources.Load<UnityEngine.TextAsset>(BundledWeaponsPath);
            if (ta == null) { UnityEngine.Debug.LogWarning("[Practice] Resources/" + BundledWeaponsPath + ".txt 없음"); return; }
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            foreach (var raw in ta.text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                var t = line.Split(new[] { ' ', '\t' }, System.StringSplitOptions.RemoveEmptyEntries);
                if (t.Length < 17) continue;
                float F(int i) => float.Parse(t[i], inv);
                int I(int i) => int.Parse(t[i], inv);
                var d = new WeaponDef
                {
                    Id = (byte)I(0),
                    Damage = (ushort)I(2),
                    Range = F(3),
                    ProjectileSpeed = F(4),
                    FireIntervalMs = (ushort)I(5),
                    ProjectileRadius = F(6),
                    MagazineSize = (ushort)I(7),
                    ReloadMs = (ushort)I(8),
                    SpreadDeg = F(9),
                    Pellets = (byte)UnityEngine.Mathf.Max(1, I(10)),
                    Pierce = (byte)I(11),
                    JitterDeg = F(12),
                    Durability = 0,                 // 연습장: 내구도 없음 (서버도 v10부터 쓰지 않음)
                    Slot = (byte)I(14),
                    MoveMult = 1f + F(15) / 100f,
                    SpinUpMs = (ushort)I(16),
                };
                if (t.Length >= 19) { d.Kind = (byte)I(17); d.BlastRadius = F(18); }
                if (t.Length >= 20) d.FuseMs = (ushort)I(19);
                d.Name = WeaponName(d.Id);
                Weapons[d.Id] = d;
            }
            UnityEngine.Debug.Log($"[Practice] 무기 {Weapons.Count}종 (클라 사본)");
        }

        /// <summary>SC_ENTER_GAME(Result=OK) 본문 파싱. Type·Result는 이미 읽힌 상태.</summary>
        public static void ReadEnter(PacketReader r)
        {
            EndPractice();      // 실제 방에 들어가면 연습장 상태는 끝 (게임 맵을 다시 읽는다)
            MyPlayerId = r.ReadUInt32();
            RoomNo = r.ReadByte();
            SpawnX = r.ReadFloat();
            SpawnZ = r.ReadFloat();
            Hp = r.ReadUInt16();
            MaxHp = r.ReadUInt16();
            MoveSpeed = r.ReadFloat();
            CharacterRadius = r.ReadFloat();
            WeaponId = r.ReadByte();
            uint serverTime = r.ReadUInt32();
            MyName = r.ReadName();
            MapHash = r.ReadUInt32();
            SprintMultiplier = r.ReadFloat();
            MyTeam = r.Remaining >= 1 ? r.ReadByte() : (byte)0;     // v8
            FloorHash = r.Remaining >= 4 ? r.ReadUInt32() : 0u;      // v13
            Mode = r.Remaining >= 1 ? r.ReadByte() : (byte)0;        // v14

            var net = NetworkManager.Instance;
            net.Clock.InitFromServerTime(serverTime, net.LocalTimeMsExact);

            Score = 0;
            Kills = 0;
            OnlineCount = 0;
            Death = null;
            Weapons.Clear();
            Top3.Clear();
            PistolWeaponId = WeaponId;
            Equipped = SlotPistol;
            SpecialWeaponId = 0;
            SpecialDurability = 0;
            ResetInventory();
            LoadDefaultItems();      // SC_ITEM_DEFS가 오면 덮어쓴다
            WarSession.Reset();
            BrSession.Reset();
        }

        public static void ReadWeaponDefs(PacketReader r)
        {
            int count = r.ReadByte();
            for (int i = 0; i < count; i++)
            {
                var d = new WeaponDef
                {
                    Id = r.ReadByte(),
                    Damage = r.ReadUInt16(),
                    Range = r.ReadFloat(),
                    ProjectileSpeed = r.ReadFloat(),
                    FireIntervalMs = r.ReadUInt16(),
                    ProjectileRadius = r.ReadFloat(),
                    MagazineSize = r.ReadUInt16(),
                    ReloadMs = r.ReadUInt16(),
                    SpreadDeg = r.ReadFloat(),
                    Pellets = r.ReadByte(),
                    Pierce = r.ReadByte(),
                    JitterDeg = r.ReadFloat(),
                    Durability = r.ReadUInt16(),
                    Slot = r.ReadByte(),
                };
                d.Kind = r.ReadByte();           // v13: 예약 2B → kind, 폭발 반경(0.1m) (25장)
                d.BlastRadius = r.ReadByte() * 0.1f;
                d.MoveMult = r.ReadFloat();      // v10 (42B)
                d.SpinUpMs = r.ReadUInt16();
                if (!(d.MoveMult > 0.05f && d.MoveMult < 5f)) d.MoveMult = 1f;
                d.Name = WeaponName(d.Id);
                Weapons[d.Id] = d;
            }
        }

        public static WeaponDef MyWeapon => Weapons.TryGetValue(WeaponId, out var w) ? w : null;

        ////////////////////////////////////////////////////////////////
        // 지도 좌표 (game-spec 3.4): 열 A..X (sx), 행 1..12 (위쪽 = 북 = z 큰 쪽이 1). v11: 가로 24 x 세로 12 섹터
        ////////////////////////////////////////////////////////////////
        public static int SectorCountX => SectorGrid.DefaultSectorCountX;
        public static int SectorCountY => SectorGrid.DefaultSectorCountY;

        public static string SectorColumn(int sx)
        {
            string s = "";
            int n = sx + 1;
            while (n > 0) { int m = (n - 1) % 26; s = (char)('A' + m) + s; n = (n - 1) / 26; }
            return s;
        }

        public static int SectorRow(int sy) => SectorCountY - sy;

        public static string SectorLabel(int sx, int sy) => SectorColumn(sx) + SectorRow(sy);

        public static string SectorLabelAt(UnityEngine.Vector2 worldXZ)
        {
            int sx = UnityEngine.Mathf.Clamp(UnityEngine.Mathf.FloorToInt(worldXZ.x / SectorGrid.DefaultSectorSize), 0, SectorCountX - 1);
            int sy = UnityEngine.Mathf.Clamp(UnityEngine.Mathf.FloorToInt(worldXZ.y / SectorGrid.DefaultSectorSize), 0, SectorCountY - 1);
            return SectorLabel(sx, sy);
        }

        ////////////////////////////////////////////////////////////////
        // 위치 표기 (v11, game-spec 22.2): 가장 가까운 거점 이름 ("북1", "A 본진"). v0.20까지의 구역 번호 1~35는 없어졌다
        ////////////////////////////////////////////////////////////////
        public static string RegionLabel(int sx, int sy) =>
            WarSession.Label(WarSession.RegionOf(new UnityEngine.Vector2((sx + 0.5f) * SectorGrid.DefaultSectorSize, (sy + 0.5f) * SectorGrid.DefaultSectorSize)));

        public static string RegionLabelAt(UnityEngine.Vector2 worldXZ) => WarSession.Label(WarSession.RegionOf(worldXZ));

        public static string WeaponName(byte id)
        {
            switch (id)
            {
                case 1: return "권총";
                case 2: return "샷건";
                case 3: return "저격총";
                case 4: return "기관총";
                case 5: return "소총";
                case 6: return "유탄발사기";
                case 7: return "수류탄";
                case 8: return "연막탄";
                default: return id == 0 ? "없음" : $"무기 {id}";
            }
        }

        ////////////////////////////////////////////////////////////////
        // v6 인벤토리 (SC_INVENTORY, game-spec 6.1)
        ////////////////////////////////////////////////////////////////
        public const byte SlotSpecial = 1, SlotPistol = 2, SlotBandage = 3;
        public const int MaxBandages = 5;
        // v13 곡사·투척 (game-spec 25장)
        /// <summary>v16: 투척 칸 개수 (수류탄·연막탄, 예전 이름 그대로)</summary>
        public static byte Grenades { get => Equip[NetConst.EquipThrow].Count; set { Equip[NetConst.EquipThrow].Count = value; if (value == 0) Equip[NetConst.EquipThrow].Id = 0; InventoryVersion++; } }
        public const int MaxGrenades = 3;
        public const float LobMinDist = 4f, LobCycleSeconds = 2.4f, LobHoldSeconds = 0.2f, ThrowCooldown = 0.8f;
        public const float GrenadeFuseSeconds = 1.2f;     // weapons.txt 수류탄 fuseMs (내 화면 연출용, 다른 사람 것은 SC_LOB.FuseMs)
        /// <summary>v16: 투척 칸의 무기 (수류탄 kind 2·연막탄 kind 3). 비었으면 null</summary>
        public static WeaponDef ThrowWeapon => Equip[NetConst.EquipThrow].Id != 0 && Weapons.TryGetValue(Equip[NetConst.EquipThrow].Id, out var w) ? w : null;
        public const float SmokeFuseSeconds = 0.5f;       // weapons.txt 연막탄 fuseMs
        /// <summary>곡사·투척 비행 시간 (서버 LobFlightMs와 같음): 0.6초 + 0.8초 × 거리/사거리</summary>
        public static int LobFlightMs(float dist, float range)
        {
            float k = range > 0.01f ? dist / range : 0f;
            k = k < 0 ? 0 : (k > 1 ? 1 : k);
            return 600 + (int)(800f * k);
        }
        public const float BandageSeconds = 3f;       // v10 서버 bandage_ms
        public const int BandageHeal = 30;            // 서버 bandage_heal (22.3)
        public const float BandageMoveMult = 0.5f;     // 붕대 사용 중 걷기 속도 배율 (21.4)
        public const float RollSeconds = 0.4f, RollSpeedMult = 2f, RollDistance = 7.2f;   // 팡팡 영상 기준(2026-12-10): 0.4초·7.2m = 걷기의 2배 속도 (서버 roll_ms·roll_distance)      // v9: 구르기 쿨타임 없음 → 스태미나 (19.8)
        // v9 스태미나 (서버 stamina_* 기본값과 같아야 한다, 19.8)
        // v10 (20.1): 달리기 없음. 구르기 게이지 2칸 = 스태미나 200, 1회 100, 한 칸 3초 회복 (서버 stamina_*)
        public const float StaminaMax = 200f, StaminaSprintPerSec = 0f, StaminaRoll = 0f, StaminaRegenPerSec = 33.34f, StaminaResume = 0f, StaminaRegenDelay = 0f;
        // v10 민병대 (20.5): 본진 열에 들어가면 +200%에서 10초 동안 0으로
        public const float MilitiaSeconds = 10f, MilitiaBonus = 2f;
        /// <summary>내 민병대 시작 (Time.time, 서버 SC_MILITIA 기준. 음수 = 없음)</summary>
        public static float MilitiaStart = -100f;
        public static float MilitiaMult(float start) { float k = 1f - (UnityEngine.Time.time - start) / MilitiaSeconds; return start >= 0 && k > 0 ? 1f + MilitiaBonus * k : 1f; }
        /// <summary>v10.1: 이동 속도용 민병대는 서버 시각 기준 (Time.time은 프레임이 끊기면 늦어져 서버보다 빨라짐 → 속도 위반 킥)</summary>
        public static double MilitiaStartMs = -1;
        public static float MilitiaMultNow()
        {
            var net = NetworkManager.Instance;
            if (MilitiaStartMs < 0 || net == null) return 1f;
            float k = 1f - (float)((net.EstServerNow - MilitiaStartMs) / 1000.0) / MilitiaSeconds;
            return k > 0 ? 1f + MilitiaBonus * Mathf01(k) : 1f;
        }
        static float Mathf01(float v) => v < 0 ? 0 : (v > 1 ? 1 : v);
        // v10 탄창 (20.2): [0] 특수 무기, [1] 권총. 클라 예측 + 서버 SC_AMMO 보정
        public static readonly ushort[] Ammo = new ushort[2];
        public static bool Reloading;
        public static float ReloadStart, ReloadEnd;      // Time.time
        public static int AmmoSlot => Equipped == SlotSpecial && SpecialWeaponId != 0 ? 0 : 1;
        public static void RefillAmmo()
        {
            Ammo[0] = SpecialWeaponId != 0 && Weapons.TryGetValue(SpecialWeaponId, out var s) ? s.MagazineSize : (ushort)0;
            Ammo[1] = Weapons.TryGetValue(PistolWeaponId, out var b) ? b.MagazineSize : (ushort)0;
            Reloading = false;
        }
        public const float RackRange = 2.5f;          // 진열대 무기 F 거리 (서버 rack_range는 여유 있게 9m)
        // v9 빈사 (19.15): 빈사 체력 100, 기어가기 2m/s, 아군이 2m 안에서 F 5초 → 체력 30으로 부활
        public const float DownedHpMax = 100f, DownedSpeed = 1.6f, ReviveRange = 2f, ReviveSeconds = 5f;
        public const float DeathFallSeconds = 2f;      // 사망 쓰러짐 연출
        public const float InteractRange = 2.5f, LootCloseRange = 3f;
        public const float BagOpenSeconds = 1f, AirdropOpenSeconds = 2f;

        public static byte Equipped = SlotPistol;
        public static byte SpecialWeaponId;
        public static ushort SpecialDurability;
        /// <summary>v16: 인벤토리의 붕대 합 (설정은 연습장만)</summary>
        public static byte Bandages
        {
            get { int n = 0; byte id = BandageItemId; for (int i = 0; i < Inv.Length; i++) if (Inv[i].Id == id) n += Inv[i].Count; return (byte)Mathf255(n); }
            set { byte id = BandageItemId; for (int i = 0; i < Inv.Length; i++) if (Inv[i].Id == id) Inv[i] = default; if (value > 0) AddLocal(id, value); }
        }
        static int Mathf255(int v) => v > 255 ? 255 : v;
        public static byte PistolWeaponId = 1;

        ////////////////////////////////////////////////////////////////
        // v16 인벤토리·장비 (SC_ITEM_DEFS, SC_INVENTORY, game-spec 29장)
        ////////////////////////////////////////////////////////////////
        public struct ItemStack
        {
            public byte Id, Count;
            public ushort Dur;
            public byte[] Acc;          // 장비 칸만 (악세서리 4칸, 목록 미정)
            public bool Empty => Id == 0 || Count == 0;
        }
        public sealed class ItemDef
        {
            public byte Id, Cat, Stack, Level;
            public ushort V1, V2;
        }
        public const int InventoryBaseSlots = 6;      // 서버 inventory_base_slots (연습장용, 온라인은 SC_INVENTORY.Capacity)
        public static readonly Dictionary<byte, ItemDef> Items = new Dictionary<byte, ItemDef>();
        public static readonly ItemStack[] Equip = new ItemStack[NetConst.EquipCount];
        public static readonly ItemStack[] Inv = new ItemStack[NetConst.MaxInvSlots];
        public static byte Capacity = InventoryBaseSlots;
        /// <summary>인벤토리가 바뀔 때마다 1씩 (UI 갱신용)</summary>
        public static int InventoryVersion;
        public static byte BandageItemId { get { foreach (var d in Items.Values) if (d.Cat == NetConst.CatHeal) return d.Id; return 20; } }
        public static ItemDef Item(byte id) => Items.TryGetValue(id, out var d) ? d : null;

        public static string ItemName(byte id)
        {
            var d = Item(id);
            if (d == null) return id == 0 ? "" : (Weapons.ContainsKey(id) ? WeaponName(id) : $"아이템 {id}");
            switch (d.Cat)
            {
                case NetConst.CatHeal: return "붕대";
                case NetConst.CatVest: return $"방탄복 Lv{d.Level}";
                case NetConst.CatBag: return $"가방 Lv{d.Level}";
                case NetConst.CatAcc: return $"악세서리 {id}";
                default: return WeaponName(id);
            }
        }

        static void ResetInventory()
        {
            for (int i = 0; i < Equip.Length; i++) Equip[i] = default;
            for (int i = 0; i < Inv.Length; i++) Inv[i] = default;
            Capacity = InventoryBaseSlots;
            InventoryVersion++;
        }

        /// <summary>서버 items.txt 기본값 (연습장·SC_ITEM_DEFS 전)</summary>
        static void LoadDefaultItems()
        {
            Items.Clear();
            void A(byte id, byte cat, byte stack, byte lv = 0, ushort v1 = 0, ushort v2 = 0) => Items[id] = new ItemDef { Id = id, Cat = cat, Stack = stack, Level = lv, V1 = v1, V2 = v2 };
            for (byte g = 1; g <= 6; g++) A(g, NetConst.CatGun, 1);
            A(7, NetConst.CatThrow, 3); A(8, NetConst.CatThrow, 3);
            A(20, NetConst.CatHeal, 5);
            A(30, NetConst.CatVest, 1, 1, 20, 100); A(31, NetConst.CatVest, 1, 2, 30, 150); A(32, NetConst.CatVest, 1, 3, 40, 200);
            A(40, NetConst.CatBag, 1, 1, 4); A(41, NetConst.CatBag, 1, 2, 8); A(42, NetConst.CatBag, 1, 3, 12);
        }

        public static void ReadItemDefs(PacketReader r)
        {
            int n = r.ReadByte();
            for (int i = 0; i < n; i++)
            {
                var d = new ItemDef { Id = r.ReadByte(), Cat = r.ReadByte(), Stack = r.ReadByte(), Level = r.ReadByte(), V1 = r.ReadUInt16(), V2 = r.ReadUInt16() };
                Items[d.Id] = d;
            }
            InventoryVersion++;
        }

        public static void ReadInventory(PacketReader r)
        {
            byte prevSpecial = SpecialWeaponId;
            Equipped = r.ReadByte();
            Capacity = r.ReadByte();
            for (int e = 0; e < NetConst.EquipCount; e++)
            {
                var s = new ItemStack { Id = r.ReadByte(), Count = r.ReadByte(), Dur = r.ReadUInt16(), Acc = new byte[NetConst.AccSlots] };
                for (int a = 0; a < NetConst.AccSlots; a++) s.Acc[a] = r.ReadByte();
                Equip[e] = s;
            }
            for (int i = 0; i < Inv.Length; i++) Inv[i] = default;
            int n = r.ReadByte();
            for (int i = 0; i < n; i++)
            {
                byte slot = r.ReadByte();
                var s = new ItemStack { Id = r.ReadByte(), Count = r.ReadByte(), Dur = r.ReadUInt16() };
                if (slot < Inv.Length) Inv[slot] = s;
            }
            SpecialWeaponId = Equip[NetConst.EquipW1].Id;
            SpecialDurability = Equip[NetConst.EquipW1].Dur;
            if (Equip[NetConst.EquipW2].Id != 0) PistolWeaponId = Equip[NetConst.EquipW2].Id;
            if (SpecialWeaponId != prevSpecial)
            {
                Ammo[0] = SpecialWeaponId != 0 && Weapons.TryGetValue(SpecialWeaponId, out var sw) ? sw.MagazineSize : (ushort)0;
                if (AmmoSlot == 0 || Equipped == SlotSpecial) Reloading = false;
            }
            if (Equipped == SlotSpecial && SpecialWeaponId == 0) Equipped = SlotPistol;
            WeaponId = Equipped == SlotSpecial ? SpecialWeaponId : PistolWeaponId;
            InventoryVersion++;
        }

        /// <summary>SC_EQUIP_DUR: 방탄복 내구도</summary>
        public static void ReadEquipDur(PacketReader r)
        {
            int e = r.ReadByte();
            byte id = r.ReadByte();
            ushort dur = r.ReadUInt16();
            if (e >= 0 && e < Equip.Length && Equip[e].Id == id) { Equip[e].Dur = dur; InventoryVersion++; }
        }

        /// <summary>입고 있는 방탄복 정의 (없으면 null)</summary>
        public static ItemDef VestDef => Equip[NetConst.EquipVest].Empty ? null : Item(Equip[NetConst.EquipVest].Id);

        /// <summary>연습장(서버 없음): 투척 칸·장비·인벤토리를 직접 바꾼다</summary>
        public static void SetThrowSlot(byte id, int count)
        {
            Equip[NetConst.EquipThrow] = count > 0 ? new ItemStack { Id = id, Count = (byte)count, Acc = new byte[NetConst.AccSlots] } : default;
            InventoryVersion++;
        }
        public static void SetEquipLocal(int e, byte id, ushort dur)
        {
            Equip[e] = id != 0 ? new ItemStack { Id = id, Count = 1, Dur = dur, Acc = new byte[NetConst.AccSlots] } : default;
            if (e == NetConst.EquipBag) { var d = Item(id); Capacity = (byte)(InventoryBaseSlots + (d != null && d.Cat == NetConst.CatBag ? d.V1 : 0)); }
            InventoryVersion++;
        }
        public static void AddLocal(byte id, int count)
        {
            var d = Item(id);
            int stack = d != null ? Mathf255(d.Stack) : 1;
            for (int i = 0; i < Capacity && count > 0; i++)
                if (Inv[i].Id == id && Inv[i].Count < stack) { int m = System.Math.Min(count, stack - Inv[i].Count); Inv[i].Count += (byte)m; count -= m; }
            for (int i = 0; i < Capacity && count > 0; i++)
                if (Inv[i].Empty) { int m = System.Math.Min(count, stack); Inv[i] = new ItemStack { Id = id, Count = (byte)m }; count -= m; }
            InventoryVersion++;
        }
        public static bool RemoveLocal(byte id, int count)
        {
            for (int i = Inv.Length - 1; i >= 0 && count > 0; i--)
                if (Inv[i].Id == id) { int m = System.Math.Min(count, Inv[i].Count); Inv[i].Count -= (byte)m; count -= m; if (Inv[i].Count == 0) Inv[i] = default; }
            InventoryVersion++;
            return count == 0;
        }

        /// <summary>CS_ITEM_MOVE (온라인만, 결과는 서버 SC_INVENTORY)</summary>
        public static void SendItemMove(byte from, byte to, byte count = 0, uint containerId = 0)
        {
            if (Practice || NetworkManager.Instance == null) return;
            NetworkManager.Instance.Send(new PacketWriter(PacketType.CS_ITEM_MOVE).WriteByte(from).WriteByte(to).WriteByte(count).WriteUInt32(containerId));
        }

        /// <summary>산탄 i의 [0,1) 난수 (시드 공유 → 사수·관찰자 같은 각도, game-spec 5.3)</summary>
        public static float PelletRand(byte seed, int i)
        {
            uint h = (uint)(seed + 1) * 73856093u ^ (uint)(i + 1) * 19349663u;
            h ^= h >> 13; h *= 0x5bd1e995u; h ^= h >> 15;
            return (h & 0xFFFF) / 65536f;
        }

        /// <summary>산탄 i의 방향 (기준 방향 dir, 전체 확산각 spreadDeg)</summary>
        public static UnityEngine.Vector2 PelletDir(UnityEngine.Vector2 dir, byte seed, int i, float spreadDeg)
        {
            if (spreadDeg <= 0) return dir;
            float off = (PelletRand(seed, i) - 0.5f) * spreadDeg * UnityEngine.Mathf.Deg2Rad;
            float c = UnityEngine.Mathf.Cos(off), s = UnityEngine.Mathf.Sin(off);
            return new UnityEngine.Vector2(dir.x * c - dir.y * s, dir.x * s + dir.y * c);
        }
    }
}
