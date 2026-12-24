using System.Collections.Generic;
using Blockov.Net;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Blockov.Game
{
    /// <summary>
    /// TestArena 씬의 게임 진행 (game-spec 7, 12.2).
    /// 서버 패킷을 받아 로컬/원격 캐릭터, 투사체, 점수·랭킹·사망을 처리한다.
    /// 씬에 GameController 오브젝트 하나만 두면 카메라·HUD는 런타임에 구성된다.
    /// </summary>
    public sealed class GameController : MonoBehaviour
    {
        public static GameController Instance { get; private set; }

        public struct KillFeed { public string Text; public float Time; }
        /// <summary>v9 피해 숫자 (19.14): 맞은 위치 위로 떠오르며 사라진다</summary>
        public struct DamageNumber { public Vector3 World; public int Value; public float Time; public bool ToMe; public bool Downed; public bool Heal; }
        /// <summary>팡팡식 히트 텍스트: 내가 맞힘(GOOD·GREAT!) · 빈사(DOWN!) · 처치(KILL!) · 한 방 처치(1 SHOT 1 KILL). 튀어나왔다가 떠오르며 사라진다</summary>
        public struct PopText { public Vector3 World; public string Text; public float Time; public Color Color; public bool Big; public uint Victim; }
        public const float PopLife = 0.8f, PopBigLife = 1.4f;

        public CharacterView LocalView { get; private set; }
        public LocalPlayerController Local { get; private set; }
        public CameraRig Rig { get; private set; }
        public ContainerManager Containers { get; private set; }
        public CoverManager Covers { get; private set; }
        /// <summary>v17 바닥 아이템 (33.7)</summary>
        public GroundItemManager Ground { get; private set; }
        public TerritoryManager Territory { get; private set; }
        public PartyManager Party { get; private set; }
        /// <summary>v14 생존전 방이면 연출·HUD (game-spec 26장), 진영전이면 null</summary>
        public BrManager Br { get; private set; }
        /// <summary>v8 사망 중 관전 대상 (0 = 사망 지점, game-spec 18.4)</summary>
        public uint SpectateTarget { get; private set; }
        /// <summary>v8 고른 부활 거점 (255 = 본진 자동)</summary>
        public int SelectedSpawn { get; private set; } = NetConst.SpawnPointBase;
        public IEnumerable<RemoteCharacter> RemoteCharacters => _remotes.Values;
        public IReadOnlyDictionary<uint, RemoteCharacter> Remotes => _remotes;
        public List<KillFeed> Feed { get; } = new List<KillFeed>();
        public List<DamageNumber> DamageNumbers { get; } = new List<DamageNumber>();
        public List<PopText> PopTexts { get; } = new List<PopText>();
        readonly Dictionary<uint, float> _lastHitWord = new Dictionary<uint, float>();
        readonly Dictionary<uint, (float time, bool oneShot)> _lastMyHit = new Dictionary<uint, (float, bool)>();
        /// <summary>v9 내가 빈사 (SC_PLAYER_DOWN ~ 부활·사망)</summary>
        public bool LocalDowned { get; private set; }
        /// <summary>v9 빈사 때 받은 부활 시각 (빈사 중에도 부활 타이머가 흐른다, 19.16)</summary>
        public double DownedRespawnAtMs { get; private set; }
        /// <summary>v9 서버 빈사 체력 감소 (SC_PLAYER_DOWN). 나중에 보이는 빈사 캐릭터에도 쓴다</summary>
        public float DownedDecay { get; private set; } = 6f;
        public float LastHitMarkerTime { get; private set; } = -10f;
        public bool LocalDead { get; private set; }
        public bool Disconnected { get; private set; }
        /// <summary>M 키로 전체 맵 표시 토글</summary>
        public bool ShowMinimap { get; set; }
        /// <summary>v16 Tab 장비창·인벤토리 (game-spec 29.2). 열려 있으면 마우스 잠금을 풀고 사격하지 않는다 (이동은 된다)</summary>
        public bool ShowInventory { get; set; }

        readonly Dictionary<uint, RemoteCharacter> _remotes = new Dictionary<uint, RemoteCharacter>();
        readonly List<Projectile> _observerShots = new List<Projectile>();
        readonly HitReporter _hits = new HitReporter();
        bool _leaving;

        void Awake()
        {
            Instance = this;
        }

        void Start()
        {
            var net = NetworkManager.Instance;
            bool practice = GameSession.Practice;      // 오프라인 연습장 (PracticeRange): 서버 없음
            if (!practice && (net == null || !GameSession.InGame))
            {
                // 에디터에서 TestArena를 바로 실행한 경우 등 → 타이틀로
                SceneManager.LoadScene(0);
                return;
            }

            if (practice)
            {
                // 판정 맵은 타이틀에서 PracticeRange.LoadMap으로 이미 만들었다. 게임 맵 화면은 숨긴다
                var mapRoot = GameObject.Find(OccluderFade.MapRootName);
                if (mapRoot != null) mapRoot.SetActive(false);
                if (GetComponent<PracticeRange>() == null) gameObject.AddComponent<PracticeRange>();
            }
            else ObstacleMap.EnsureLoaded();

            // 로컬 플레이어
            var go = new GameObject("LocalPlayer");
            LocalView = go.AddComponent<CharacterView>();
            LocalView.Init(GameSession.MyPlayerId, GameSession.MyName, true, GameSession.CharacterRadius);
            LocalView.Hp = GameSession.Hp;
            LocalView.MaxHp = GameSession.MaxHp;
            LocalView.WeaponId = GameSession.WeaponId;
            LocalView.SetTeam(GameSession.MyTeam, false);
            Local = go.AddComponent<LocalPlayerController>();
            Local.Teleport(GameSession.SpawnX, GameSession.SpawnZ);

            // 카메라
            var cam = Camera.main;
            if (cam == null)
            {
                cam = new GameObject("Main Camera").AddComponent<Camera>();
                cam.tag = "MainCamera";
            }
            Rig = cam.GetComponent<CameraRig>();
            if (Rig == null) Rig = cam.gameObject.AddComponent<CameraRig>();
            Rig.Target = go.transform;
            Rig.SnapTo(go.transform.position);
            Local.Rig = Rig;
            // 팡팡식 벽 반투명: 캐릭터를 가리는 벽·오브젝트에 디더 구멍
            var occ = GetComponent<OccluderFade>();
            if (occ == null) occ = gameObject.AddComponent<OccluderFade>();
            occ.Init(Rig);

            Containers = GetComponent<ContainerManager>();
            if (Containers == null) Containers = gameObject.AddComponent<ContainerManager>();
            Ground = GetComponent<GroundItemManager>();
            if (Ground == null) Ground = gameObject.AddComponent<GroundItemManager>();
            // 파괴 가능 엄폐물: 씬의 Covers(CoverManager). 없으면 만든다
            Covers = CoverManager.Instance != null ? CoverManager.Instance : FindAnyObjectByType<CoverManager>();
            if (Covers == null) Covers = new GameObject("Covers").AddComponent<CoverManager>();
            // v8 진영전·파티 (game-spec 18장)
            if (!practice) Territory = new GameObject("Territory").AddComponent<TerritoryManager>();
            Party = GetComponent<PartyManager>();
            if (Party == null) Party = gameObject.AddComponent<PartyManager>();
            if (GetComponent<TouchControls>() == null) gameObject.AddComponent<TouchControls>();     // v9 모바일 (19.10)
            if (GetComponent<SlideFx>() == null) gameObject.AddComponent<SlideFx>();     // v19 슬라이딩 속도감 (32장)
            // v10 (game-spec 20장): 시야(안개), 본진 무기 진열대
            // 시야(안개) 끔 (2026-11-23): FogOfWar를 붙이지 않는다 → 모든 캐릭터·탄이 보인다. 되살리려면 이 줄 주석을 푼다
            // if (GetComponent<FogOfWar>() == null) gameObject.AddComponent<FogOfWar>();
            if (!practice && !GameSession.IsBR && GetComponent<WeaponRackManager>() == null) gameObject.AddComponent<WeaponRackManager>();
            if (GameSession.IsBR) Br = gameObject.AddComponent<BrManager>();      // v14 생존전 (26장)
            GameSession.RefillAmmo();
            GameSession.MilitiaStart = -100f;
            GameSession.MilitiaStartMs = -1;

            // 스폰 이펙트 (본인)
            SpawnEffect.Play(new Vector2(GameSession.SpawnX, GameSession.SpawnZ));
            if (GetComponent<GameHUD>() == null) gameObject.AddComponent<GameHUD>();

            if (practice) return;       // 연습장: 서버 패킷을 받지 않는다 (타이틀 연결은 그대로 둔다)
            net.PacketReceived += OnPacket;
            net.StateChanged += OnStateChanged;
            net.HoldDispatch = false;   // 씬 준비 완료 → 보류했던 패킷 처리 시작
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
            var net = NetworkManager.Instance;
            if (net == null) return;
            net.PacketReceived -= OnPacket;
            net.StateChanged -= OnStateChanged;
        }

        /// <summary>
        /// v16 (29.1): 서버는 60m 섹터 3x3(최소 60m)을 보내지만 화면 구석은 그보다 멀리 보인다 → 다른 캐릭터는
        /// 카메라 기준점(내 캐릭터·관전 대상)에서 수평 58m 밖이면 숨기고 56m 안에 들어오면 보인다. 섹터 경계에서 갑자기 생기는 것이 보이지 않게
        /// </summary>
        public const float CullHide = 58f, CullShow = 56f;
        void UpdateDistanceCull()
        {
            Vector3 c = Rig != null && Rig.Target != null ? Rig.Target.position : (LocalView != null ? LocalView.transform.position : Vector3.zero);
            var me = new Vector2(c.x, c.z);
            foreach (var rc in _remotes.Values)
            {
                if (rc == null) continue;
                float d2 = (rc.PosXZ - me).sqrMagnitude;
                float lim = rc.FogVisible ? CullHide : CullShow;
                rc.SetFogVisible(d2 <= lim * lim);
            }
        }

        void Update()
        {
#if ENABLE_INPUT_SYSTEM
            var kb = UnityEngine.InputSystem.Keyboard.current;
            // v10.2: M은 살아 있을 때도 전체 지도를 연다 (20.15)
            if (kb != null && kb.mKey.wasPressedThisFrame && !GameSession.Practice) ShowMinimap = !ShowMinimap;
            // v10.2: 디버그 키는 Alt (20.15)
            bool alt = kb != null && (kb.leftAltKey.isPressed || kb.rightAltKey.isPressed);
            if (alt && kb.pKey.wasPressedThisFrame && Rig != null) Rig.ResetView();            // 카메라 기본값
            if (kb != null && kb.escapeKey.wasPressedThisFrame) { ShowMinimap = false; ShowInventory = false; }   // Esc로 맵·장비창 닫기 (21.3)
            if (kb != null && kb.tabKey.wasPressedThisFrame && !LocalDead && !WebTextInput.IsOpen) ShowInventory = !ShowInventory;     // v16 (29.2)
            if (LocalDead) ShowInventory = false;
#endif
            if (TouchControls.Active && TouchControls.Instance.ConsumeMap() && !GameSession.Practice) ShowMinimap = !ShowMinimap;
            UpdateDistanceCull();
            _hits.Update();
            _observerShots.RemoveAll(p => p == null);
            if (LocalDead) UpdateSpectate();
            float now = Time.time;
            Feed.RemoveAll(f => now - f.Time > 6f);
            DamageNumbers.RemoveAll(d => now - d.Time > 0.9f);
            PopTexts.RemoveAll(p => now - p.Time > (p.Big ? PopBigLife : PopLife));
        }

        void OnStateChanged(NetworkManager.State s)
        {
            if (s != NetworkManager.State.Disconnected) return;
            Disconnected = true;
            var net = NetworkManager.Instance;
            GameSession.TitleMessage = "서버와의 연결이 끊어졌습니다." +
                (net != null && !string.IsNullOrEmpty(net.LastError) ? $"\n({net.LastError})" : "");
            ReturnToTitle();
        }

        public void ReturnToTitle()
        {
            if (_leaving) return;
            _leaving = true;
            if (GameSession.Practice) GameSession.EndPractice();
            else _hits.Flush();
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            SceneManager.LoadScene(0);
        }

        // 로컬 탄이 원격 캐릭터에 맞음 (예측)
        public void OnLocalHit(Projectile p, RemoteCharacter target, Vector2 hitPoint)
        {
            _hits.Add(p.ShotSeq, p.Pellet, target.PlayerId, hitPoint);
            LastHitMarkerTime = Time.time;
        }

        // 로컬 탄이 파괴 가능 엄폐물에 맞음 → 서버에 보고 (판정은 서버, 체력은 SC_COVER_HP로)
        public void OnLocalCoverHit(Projectile p, int coverId, Vector2 hitPoint)
        {
            _hits.Add(p.ShotSeq, p.Pellet, NetConst.HitTargetCover | (uint)coverId, hitPoint);
            SoundManager.Play(SoundManager.CoverHit, 0.8f);
            DustPuff.Spawn(new Vector3(hitPoint.x, 0.6f, hitPoint.y), 0.6f);
        }

        public string NameOf(uint id)
        {
            if (id == GameSession.MyPlayerId) return GameSession.MyName;
            return _remotes.TryGetValue(id, out var r) && r != null ? r.DisplayName : "?";
        }

        ////////////////////////////////////////////////////////////////////
        // 패킷 처리
        ////////////////////////////////////////////////////////////////////
        void OnPacket(PacketReader r)
        {
            switch (r.Type)
            {
                case PacketType.SC_WEAPON_DEFS: GameSession.ReadWeaponDefs(r); GameSession.RefillAmmo(); break;
                case PacketType.SC_AMMO: OnAmmo(r); break;
                case PacketType.SC_SPIN:
                {
                    // v10.1: 다른 사람의 기관총 회전 소리는 재생하지 않는다 (내 것만, 20.2)
                    r.ReadUInt32(); r.ReadByte();
                    break;
                }
                case PacketType.SC_MILITIA: OnMilitia(r); break;
                case PacketType.SC_WAR_STATS: WarSession.ReadWarStats(r); break;
                case PacketType.SC_CREATE_CHARACTERS: OnCreate(r); break;
                case PacketType.SC_DELETE_CHARACTERS: OnDelete(r); break;
                case PacketType.SC_MOVE: OnMove(r); break;
                case PacketType.SC_POSITION_CORRECT: OnCorrect(r); break;
                case PacketType.SC_FIRE: OnFire(r); break;
                case PacketType.SC_DAMAGE: OnDamage(r); break;
                case PacketType.SC_PLAYER_DIE: OnDie(r); break;
                case PacketType.SC_DEATH_INFO: OnDeathInfo(r); break;
                case PacketType.SC_RESPAWN: OnRespawn(r); break;
                case PacketType.SC_SPECTATE: SpectateTarget = r.ReadUInt32(); break;
                case PacketType.SC_TERRITORY: WarSession.ReadTerritory(r); break;
                case PacketType.SC_CAPTURE_STATE: WarSession.ReadCaptureState(r); break;
                case PacketType.SC_WAR_POINTS: WarSession.ReadWarPoints(r); break;
                case PacketType.SC_TEAM_COUNT: WarSession.ReadTeamCount(r); break;
                case PacketType.SC_WAR_RESULT: WarSession.ReadWarResult(r); break;
                case PacketType.SC_WAR_RESET: WarSession.OnWarReset(r); SelectedSpawn = NetConst.SpawnPointBase; break;
                case PacketType.SC_PARTY_INFO: if (Party != null) { Party.OnInfo(r); RefreshColors(); } break;
                case PacketType.SC_PARTY_POS: if (Party != null) Party.OnPos(r); break;
                case PacketType.SC_PLAYER_DOWN: OnPlayerDown(r); break;
                case PacketType.SC_REVIVE: OnRevive(r); break;
                case PacketType.SC_PARTY_RESULT: if (Party != null) Party.OnResult(r); break;
                case PacketType.SC_SCORE:
                    GameSession.Score = r.ReadUInt32();
                    GameSession.Kills = r.ReadUInt16();
                    break;
                case PacketType.SC_RANKING_TOP3: OnRanking(r); break;
                case PacketType.SC_PLAYER_COUNT: GameSession.OnlineCount = (int)r.ReadUInt32(); break;
                case PacketType.SC_INVENTORY:
                    GameSession.ReadInventory(r);
                    if (Local != null) Local.OnInventory();
                    break;
                case PacketType.SC_ITEM_DEFS: GameSession.ReadItemDefs(r); break;      // v16 (29장)
                case PacketType.SC_EQUIP_DUR: GameSession.ReadEquipDur(r); break;
                case PacketType.SC_SMOKE: OnSmoke(r); break;
                // v17 (33장)
                case PacketType.SC_GROUND_CREATE: if (Ground != null) Ground.OnCreate(r); break;
                case PacketType.SC_GROUND_DELETE: if (Ground != null) Ground.OnDelete(r); break;
                case PacketType.SC_STATUS: GameSession.ReadStatus(r); break;
                case PacketType.SC_ROLL: OnRoll(r); break;
                case PacketType.SC_JUMP: OnJump(r); break;
                case PacketType.SC_LOB: OnLob(r); break;
                case PacketType.SC_EXPLOSION: OnExplosion(r); break;
                case PacketType.SC_KNOCKBACK: OnKnockback(r); break;
                case PacketType.SC_HP: OnHp(r); break;
                case PacketType.SC_CONTAINER_CREATE: if (Containers != null) Containers.OnCreate(r); break;
                case PacketType.SC_CONTAINER_DELETE: if (Containers != null) Containers.OnDelete(r); break;
                case PacketType.SC_CONTAINER_CONTENTS: if (Containers != null) Containers.OnContents(r); break;
                case PacketType.SC_AIRDROP: if (Containers != null) Containers.OnAirdrop(r); break;
                case PacketType.SC_AIRDROP_FORECAST: if (Containers != null) Containers.OnForecast(r); break;
                case PacketType.SC_COVER_HP: if (Covers != null) Covers.OnCoverHp(r); break;
                case PacketType.SC_COVER_STATE: if (Covers != null) Covers.OnCoverState(r); break;
                // v14 생존전 (26장)
                case PacketType.SC_BR_STATE: if (Br != null) Br.OnState(r); break;
                case PacketType.SC_BR_START: if (Br != null) Br.OnStart(r); break;
                case PacketType.SC_BR_DROP: if (Br != null) Br.OnDrop(r); break;
                case PacketType.SC_BR_LAND: if (Br != null) Br.OnLand(r); break;
                case PacketType.SC_ZONE: if (Br != null) Br.OnZone(r); break;
                case PacketType.SC_BR_RESULT: if (Br != null) Br.OnResult(r); break;
                case PacketType.SC_KICK:
                    // NetworkManager가 사유를 LastError에 기록. 곧 서버가 끊는다.
                    break;
            }
        }

        void OnCreate(PacketReader r)
        {
            int count = r.ReadByte();
            double now = NetworkManager.Instance.EstServerNow;
            for (int i = 0; i < count; i++)
            {
                uint id = r.ReadUInt32();
                string name = r.ReadName();
                float x = r.ReadFloat(), z = r.ReadFloat(), vx = r.ReadFloat(), vz = r.ReadFloat(), aim = r.ReadFloat();
                ushort hp = r.ReadUInt16(), maxHp = r.ReadUInt16();
                byte weapon = r.ReadByte();
                byte flags = r.ReadByte();
                float y = r.ReadByte() * 0.1f;      // v13 발 높이
                if (id == GameSession.MyPlayerId) continue;
                if ((flags & NetConst.CreateFlagSpawn) != 0) SpawnEffect.Play(new Vector2(x, z));   // 방금 스폰한 플레이어

                if (!_remotes.TryGetValue(id, out var rc) || rc == null)
                {
                    var go = new GameObject();
                    rc = go.AddComponent<RemoteCharacter>();
                    rc.Init(id, name, false, GameSession.CharacterRadius);
                    rc.SetPosition(x, z, y);
                    rc.SetAim(aim);
                    _remotes[id] = rc;
                }
                rc.DisplayName = name;
                rc.SetTeam((flags & NetConst.CreateFlagTeamR) != 0 ? GameSession.TeamR : GameSession.TeamL, Party != null && Party.IsMember(id));
                rc.Hp = hp;
                rc.MaxHp = maxHp;
                rc.WeaponId = weapon;
                if ((flags & NetConst.CreateFlagDowned) != 0) { if (!rc.IsDowned) rc.SetDowned(GameSession.DownedHpMax * 0.5f, DownedDecay); }
                else if (rc.IsDowned) rc.StandUp(hp);
                if (Br != null) Br.OnRemoteCreated(rc, id, (flags & NetConst.CreateFlagFalling) != 0);     // v14 낙하 중
                // 생성 시점의 상태를 렌더 시각에 두어 곧바로 보이게 한다 (이후 SC_MOVE는 보낸 클라 시각이라 now보다 이전일 수 있음)
                rc.AddSnapshot(now - ServerClock.InterpDelayMs, x, z, vx, vz, aim, y);
            }
        }

        void OnDelete(PacketReader r)
        {
            int count = r.ReadByte();
            for (int i = 0; i < count; i++)
            {
                uint id = r.ReadUInt32();
                if (_remotes.TryGetValue(id, out var rc))
                {
                    if (rc != null) Destroy(rc.gameObject);
                    _remotes.Remove(id);
                }
            }
        }

        void OnMove(PacketReader r)
        {
            uint id = r.ReadUInt32();
            float x = r.ReadFloat(), z = r.ReadFloat(), vx = r.ReadFloat(), vz = r.ReadFloat(), aim = r.ReadFloat();
            uint t = r.ReadUInt32();
            float y = r.Remaining >= 1 ? r.ReadByte() * 0.1f : 0f;     // v13 발 높이 (서버 계산)
            if (_remotes.TryGetValue(id, out var rc) && rc != null)
            {
                // v12 (23장): 받은 시각이 아니라 보낸 클라가 찍은 시각(서버 검증)으로 보간 → 서버 틱·네트워크·프레임 흔들림 제거
                var net = NetworkManager.Instance;
                double now = net.EstServerNow;
                double st = ServerTimeNear(t, now);
                net.Clock.ObserveRemoteLag(now - st);
                rc.AddSnapshot(st, x, z, vx, vz, aim, y);
            }
        }

        /// <summary>v13 SC_LOB (game-spec 25장): 다른 사람의 유탄 곡사·수류탄 (내 것은 보낼 때 바로 그린다)</summary>
        void OnLob(PacketReader r)
        {
            uint shooter = r.ReadUInt32();
            byte weapon = r.ReadByte();
            float ox = r.ReadFloat(), oz = r.ReadFloat(), oy = r.ReadByte() * 0.1f;
            float tx = r.ReadFloat(), tz = r.ReadFloat(), ty = r.ReadByte() * 0.1f;
            r.ReadUInt32();                         // start (서버 시각)
            float flight = r.ReadUInt16() / 1000f, fuse = r.ReadUInt16() / 1000f;
            bool grenade = GameSession.Weapons.TryGetValue(weapon, out var w) && (w.Kind == 2 || w.Kind == 3);     // v16 연막탄도 던지는 것
            Explosives.SpawnLob(new Vector3(ox, oy + 1.3f, oz), new Vector3(tx, ty + 0.15f, tz), flight, fuse, grenade, 0f);     // 2026-12-11: 착탄 범위 원 없음
            if (grenade && _remotes.TryGetValue(shooter, out var thrower) && thrower != null) thrower.PlayThrow();
            SoundManager.PlayAt(grenade ? SoundManager.Step : SoundManager.Shotgun, new Vector2(ox, oz));
        }

        /// <summary>v16 SC_SMOKE (29.5): 연막 (방 전체, 시작·끝은 서버 시각)</summary>
        void OnSmoke(PacketReader r)
        {
            r.ReadUInt32();
            float x = r.ReadFloat(), z = r.ReadFloat(), y = r.ReadByte() * 0.1f;
            float radius = r.ReadByte() * 0.1f;
            double start = r.ReadUInt32(), end = r.ReadUInt32();
            var net = NetworkManager.Instance;
            double now = net != null ? net.EstServerNow : start;
            float left = (float)((end - now) / 1000.0);
            if (left <= 0.2f) return;
            SmokeCloud.Spawn(new Vector3(x, y, z), radius, left, (float)((now - start) / 1000.0));
        }

        /// <summary>v13 SC_EXPLOSION (25.3): 폭발 연출·소리. 피해·넉백은 SC_DAMAGE·SC_KNOCKBACK</summary>
        void OnExplosion(PacketReader r)
        {
            r.ReadUInt32();
            byte weapon = r.ReadByte();
            float x = r.ReadFloat(), z = r.ReadFloat(), y = r.ReadByte() * 0.1f;
            float radius = r.ReadByte() * 0.1f;
            bool grenade = GameSession.Weapons.TryGetValue(weapon, out var w) && w.Kind == 2;
            Explosives.SpawnExplosion(new Vector3(x, y, z), radius, grenade);
            SoundManager.PlayAt(SoundManager.CoverBreak, new Vector2(x, z));
        }

        /// <summary>v13 SC_KNOCKBACK (25.4): 본인이면 도착점까지 미끄러지고, 원격이면 구르기처럼 시작·도착 스냅샷</summary>
        void OnKnockback(PacketReader r)
        {
            uint id = r.ReadUInt32();
            float sx = r.ReadFloat(), sz = r.ReadFloat(), ex = r.ReadFloat(), ez = r.ReadFloat();
            uint t = r.ReadUInt32();
            float dur = r.ReadUInt16() / 1000f;
            float ey = r.ReadByte() * 0.1f;
            if (id == GameSession.MyPlayerId)
            {
                if (Local != null && !LocalDead) Local.StartKnockback(new Vector2(sx, sz), new Vector2(ex, ez), dur);
                return;
            }
            if (!_remotes.TryGetValue(id, out var rc) || rc == null) return;
            double st = ServerTimeNear(t, NetworkManager.Instance.EstServerNow);
            float aim = rc.AimAngle;
            rc.AddSnapshot(st, sx, sz, 0, 0, aim);
            rc.AddSnapshot(st + dur * 1000.0, ex, ez, 0, 0, aim, ey);
        }

        /// <summary>v13 SC_JUMP (game-spec 24장): 보간 시각이 시작 시각에 닿으면 포물선 연출</summary>
        void OnJump(PacketReader r)
        {
            uint id = r.ReadUInt32();
            uint t = r.ReadUInt32();
            float y = r.ReadByte() * 0.1f;
            if (!_remotes.TryGetValue(id, out var rc) || rc == null) return;
            rc.AddJump(ServerTimeNear(t, NetworkManager.Instance.EstServerNow), y);
        }

        /// <summary>UINT32 서버 시각 → now 근처의 double 시각 (wrap 처리)</summary>
        static double ServerTimeNear(uint t, double now) => now + (int)(t - (uint)(long)now);

        void OnCorrect(PacketReader r)
        {
            float x = r.ReadFloat(), z = r.ReadFloat();
            r.ReadUInt16();
            if (Local != null && !LocalDead) Local.Teleport(x, z);
        }

        ////////////////////////////////////////////////////////////////////
        // v9 빈사 · 살리기 (game-spec 19.15)
        ////////////////////////////////////////////////////////////////////
        void OnPlayerDown(PacketReader r)
        {
            uint victim = r.ReadUInt32();
            uint attacker = r.ReadUInt32();
            float hp = r.ReadUInt16();
            double respawnAt = r.Remaining >= 6 ? r.ReadUInt32() : 0;
            float decay = r.Remaining >= 2 ? r.ReadUInt16() / 100f : 0f;
            if (decay > 0) DownedDecay = decay;
            Feed.Add(new KillFeed { Text = $"{NameOf(attacker)}  ▷  {NameOf(victim)} <color=#ffb74d>빈사</color>", Time = Time.time });
            if (Feed.Count > 5) Feed.RemoveAt(0);
            if (victim == GameSession.MyPlayerId)
            {
                LocalDowned = true;
                DownedRespawnAtMs = respawnAt;
                GameSession.Hp = 0;
                if (LocalView != null) LocalView.SetDowned(hp, DownedDecay);
                if (Local != null) Local.OnDowned();
                _hits.Flush();
                SoundManager.Play(SoundManager.Hurt);
            }
            else if (_remotes.TryGetValue(victim, out var rc) && rc != null)
            {
                if (attacker == GameSession.MyPlayerId) AddKillPop(victim, rc.transform.position, false);
                rc.SetDowned(hp, DownedDecay);
            }
        }

        void OnRevive(PacketReader r)
        {
            uint target = r.ReadUInt32();
            uint reviver = r.ReadUInt32();
            var st = (ReviveState)r.ReadByte();
            double endMs = r.ReadUInt32();
            CharacterView v = target == GameSession.MyPlayerId ? LocalView : (_remotes.TryGetValue(target, out var rc) ? rc : null);
            if (v != null)
            {
                if (st == ReviveState.Begin) { v.ReviveEndMs = endMs; v.ReviverId = reviver; }
                else { v.ReviveEndMs = 0; v.ReviverId = 0; }
                if (st == ReviveState.Done) v.StandUp((ushort)Mathf.Max(1, v.Hp));
            }
            if (st == ReviveState.Done && target == GameSession.MyPlayerId)
            {
                LocalDowned = false;
                DownedRespawnAtMs = 0;
                if (Local != null) Local.IsDowned = false;
            }
            if (st == ReviveState.Done && reviver == GameSession.MyPlayerId)
                Feed.Add(new KillFeed { Text = $"<color=#b9f28c>{NameOf(target)} 님을 살렸습니다</color>", Time = Time.time });
            if (Containers != null) Containers.OnReviveState(target, reviver, st);
        }

        void OnFire(PacketReader r)
        {
            uint shooter = r.ReadUInt32();
            uint seq = r.ReadUInt32();
            byte weaponId = r.ReadByte();
            float ox = r.ReadFloat(), oz = r.ReadFloat(), dx = r.ReadFloat(), dz = r.ReadFloat();
            byte seed = r.ReadByte();
            float slope = r.Remaining >= 1 ? (sbyte)r.ReadByte() / 100f : 0f;     // v15 탄 기울기 (27.6)
            if (!GameSession.Weapons.TryGetValue(weaponId, out var w)) return;
            if (_remotes.TryGetValue(shooter, out var src) && src != null)
            {
                src.WeaponId = weaponId;
                src.SetAim(Mathf.Atan2(dz, dx) * Mathf.Rad2Deg);
                src.MuzzleFlash();      // v10: 총구 화염은 시야 밖에서도 보인다 (20.10)
            }

            var dir = new Vector2(dx, dz);
            float sy = src != null ? src.transform.position.y : 0f;     // v13 쏜 사람 발 높이 (연출)
            SoundManager.PlayAt(SoundManager.FireClip(w), new Vector2(ox, oz));
            for (byte i = 0; i < w.Pellets; i++)
            {
                var p = Projectile.Spawn(shooter, seq, i, false, new Vector2(ox, oz), GameSession.PelletDir(dir, seed, i, w.SpreadDeg), w, sy);
                if (slope != 0f) p.SetSlope(slope);
                _observerShots.Add(p);
            }
        }

        // 원격 구르기: 시작 → 도착(RollSeconds) 스냅샷 (game-spec 4.2)
        void OnRoll(PacketReader r)
        {
            uint id = r.ReadUInt32();
            float sx = r.ReadFloat(), sz = r.ReadFloat(), ex = r.ReadFloat(), ez = r.ReadFloat();
            uint t = r.ReadUInt32();
            if (!_remotes.TryGetValue(id, out var rc) || rc == null) return;
            double now = NetworkManager.Instance.EstServerNow;
            double st = ServerTimeNear(t, now);     // v12: 구르기 시작 = 보낸 클라 시각 (이동과 같은 시간축)
            float aim = rc.AimAngle;
            rc.AddSnapshot(st, sx, sz, 0, 0, aim);
            // 단계(GameSession.Roll*)의 꺾이는 점마다 하나씩 → 직선 보간이 구르기 움직임과 같아진다 (서버 위치 이력도 같은 점)
            double ms = GameSession.RollSeconds * 1000.0;
            const float d = GameSession.RollDashDist;
            rc.AddSnapshot(st + ms * GameSession.RollDashTime, sx + (ex - sx) * d, sz + (ez - sz) * d, 0, 0, aim);
            rc.AddSnapshot(st + ms, ex, ez, 0, 0, aim);
            double delay = st - (now - ServerClock.InterpDelayMs);                  // 렌더 시각이 시작 시각에 닿을 때 화면에서 구름
            rc.PlayRoll(new Vector2(ex - sx, ez - sz), (float)(System.Math.Max(0, delay) / 1000.0));
        }

        // 체력 변경 (붕대 회복)
        void OnHp(PacketReader r)
        {
            uint id = r.ReadUInt32();
            ushort hp = r.ReadUInt16();
            CharacterView hv = null;
            int gain = 0;
            if (id == GameSession.MyPlayerId)
            {
                gain = hp - GameSession.Hp;
                GameSession.Hp = hp;
                if (LocalView != null) LocalView.Hp = hp;
                if (Local != null) Local.OnHealed();
                hv = LocalView;
            }
            else if (_remotes.TryGetValue(id, out var rc) && rc != null)
            {
                gain = hp - rc.Hp;
                rc.Hp = hp;
                hv = rc;
            }
            // v10 (20.4): 회복 수치를 초록 글씨로
            if (hv != null && gain > 0 && hv.FogVisible)
            {
                var jitter = new Vector3(Random.Range(-0.4f, 0.4f), 0, 0);
                DamageNumbers.Add(new DamageNumber { World = hv.transform.position + Vector3.up * 2.2f + jitter, Value = gain, Time = Time.time, Heal = true });
                if (DamageNumbers.Count > 40) DamageNumbers.RemoveAt(0);
            }
        }

        void OnDamage(PacketReader r)
        {
            uint attacker = r.ReadUInt32();
            uint victim = r.ReadUInt32();
            uint seq = r.ReadUInt32();
            ushort damage = r.ReadUInt16();
            ushort hp = r.ReadUInt16();     // v9: 빈사면 빈사 체력

            CharacterView vv = null;
            if (victim == GameSession.MyPlayerId)
            {
                vv = LocalView;
                if (LocalView != null && LocalView.IsDowned) LocalView.SetDownedHp(hp);
                else
                {
                    GameSession.Hp = hp;
                    if (LocalView != null) LocalView.OnDamaged(hp);
                }
                SoundManager.Play(SoundManager.Hurt);
            }
            else if (_remotes.TryGetValue(victim, out var rc) && rc != null)
            {
                vv = rc;
                if (attacker == GameSession.MyPlayerId && damage > 0)
                {
                    // 한 방 처치 판정용: 체력이 가득한 상태에서 한 번에 체력 이상을 맞힘
                    bool oneShot = !rc.IsDowned && rc.Hp >= rc.MaxHp && damage >= rc.Hp;
                    _lastMyHit[victim] = (Time.time, oneShot);
                    AddHitWord(victim, rc.transform.position, damage);
                }
                if (rc.IsDowned) rc.SetDownedHp(hp);
                else rc.OnDamaged(hp);
            }
            // 피해 숫자 (19.14): 내가 준 피해 · 내가 받은 피해
            if (vv != null && damage > 0 && (attacker == GameSession.MyPlayerId || victim == GameSession.MyPlayerId))
            {
                var jitter = new Vector3(Random.Range(-0.5f, 0.5f), 0, Random.Range(-0.3f, 0.3f));
                DamageNumbers.Add(new DamageNumber { World = vv.transform.position + Vector3.up * 2.2f + jitter, Value = damage, Time = Time.time,
                                                     ToMe = victim == GameSession.MyPlayerId, Downed = vv.IsDowned });
                if (DamageNumbers.Count > 40) DamageNumbers.RemoveAt(0);
            }
            if (attacker == GameSession.MyPlayerId && victim != GameSession.MyPlayerId) SoundManager.Play(SoundManager.Hit);

            // 해당 사격의 관찰자 탄 제거 (연출)
            for (int i = _observerShots.Count - 1; i >= 0; i--)
            {
                var p = _observerShots[i];
                if (p != null && p.ShooterId == attacker && p.ShotSeq == seq)
                {
                    p.Finish(vv != null ? vv.PosXZ : (Vector2?)null);       // 저격총이면 맞은 자리까지 궤적
                    _observerShots.RemoveAt(i);
                }
            }
        }

        ////////////////////////////////////////////////////////////////////
        // 팡팡식 히트 텍스트
        ////////////////////////////////////////////////////////////////////
        /// <summary>연습장 과녁 피격 (PracticeRange): 피해 숫자·히트 마커·소리·GOOD/GREAT</summary>
        public void ShowPracticeHit(uint id, Vector3 at, int damage, bool burn = false)
        {
            var jitter = new Vector3(Random.Range(-0.5f, 0.5f), 0, Random.Range(-0.3f, 0.3f));
            DamageNumbers.Add(new DamageNumber { World = at + Vector3.up * 2.2f + jitter, Value = damage, Time = Time.time });
            if (DamageNumbers.Count > 40) DamageNumbers.RemoveAt(0);
            if (burn) return;      // 화상은 숫자만
            LastHitMarkerTime = Time.time;
            SoundManager.Play(SoundManager.Hit);
            AddHitWord(id, at, damage);
        }
        /// <summary>연습장 과녁 체력이 0이 됨</summary>
        public void ShowPracticeKill(uint id, Vector3 at) => AddKillPop(id, at, true);

        void AddHitWord(uint victim, Vector3 at, int damage)
        {
            if (_lastHitWord.TryGetValue(victim, out float last) && Time.time - last < 0.35f) return;     // 연사 때 너무 많지 않게
            _lastHitWord[victim] = Time.time;
            bool great = damage >= 100;     // v17 체력 300 기준
            AddPop(new PopText { World = at + Vector3.up * 2.6f, Text = great ? "GREAT!" : "GOOD", Time = Time.time,
                                 Color = great ? new Color(1f, 0.6f, 0.2f) : new Color(1f, 0.92f, 0.3f), Victim = victim });
        }

        /// <summary>처치(killed = true)·빈사. 방금(0.6초 안) 내 한 방이 체력 가득한 상대를 끝냈으면 "1 SHOT 1 KILL"</summary>
        void AddKillPop(uint victim, Vector3 at, bool killed)
        {
            bool oneShot = _lastMyHit.TryGetValue(victim, out var h) && h.oneShot && Time.time - h.time < 0.6f;
            if (killed && _lastMyHit.ContainsKey(victim)) _lastMyHit.Remove(victim);
            // 같은 대상의 방금 뜬 GOOD·GREAT는 지운다
            PopTexts.RemoveAll(p => p.Victim == victim && !p.Big && Time.time - p.Time < 0.1f);
            string text = oneShot ? "1 SHOT 1 KILL" : killed ? "KILL!" : "DOWN!";
            var col = oneShot ? new Color(1f, 0.3f, 0.35f) : killed ? new Color(1f, 0.35f, 0.25f) : new Color(1f, 0.65f, 0.25f);
            AddPop(new PopText { World = at + Vector3.up * 2.9f, Text = text, Time = Time.time, Color = col, Big = true, Victim = victim });
        }

        void AddPop(PopText p)
        {
            PopTexts.Add(p);
            if (PopTexts.Count > 24) PopTexts.RemoveAt(0);
        }

        void OnDie(PacketReader r)
        {
            uint victim = r.ReadUInt32();
            uint killer = r.ReadUInt32();
            string killerName = killer == 0 && GameSession.IsBR ? "<color=#9ec5ff>자기장</color>" : NameOf(killer);     // v14 자기장 사망
            Feed.Add(new KillFeed { Text = $"{killerName}  ▶  {NameOf(victim)}", Time = Time.time });
            if (killer == GameSession.MyPlayerId && victim != GameSession.MyPlayerId) SoundManager.Play(SoundManager.Kill);
            if (Feed.Count > 5) Feed.RemoveAt(0);

            if (victim == GameSession.MyPlayerId)
            {
                LocalDead = true;
                LocalDowned = false;
                GameSession.Hp = 0;
                if (LocalView != null) LocalView.PlayDeath();
                if (Local != null) Local.InputEnabled = false;
                _hits.Flush();
            }
            else if (_remotes.TryGetValue(victim, out var rc))
            {
                if (rc != null && killer == GameSession.MyPlayerId) AddKillPop(victim, rc.transform.position, true);
                if (rc != null) rc.PlayDeath();     // 연출 후 스스로 제거
                _remotes.Remove(victim);
            }
        }

        ////////////////////////////////////////////////////////////////////
        // v8 사망 · 부활 · 관전 (game-spec 18.4)
        ////////////////////////////////////////////////////////////////////
        void OnDeathInfo(PacketReader r)
        {
            GameSession.Death = new DeathInfo
            {
                KillerId = r.ReadUInt32(),
                KillerName = r.ReadName(),
                RespawnAtMs = r.ReadUInt32(),
            };
            LocalDead = true;
            LocalDowned = false;
            SpectateTarget = 0;
            if (Local != null) Local.InputEnabled = false;
            // v9 (19.16): 지도는 [부활 위치 지정] 버튼으로 연다
        }

        void OnRespawn(PacketReader r)
        {
            float x = r.ReadFloat(), z = r.ReadFloat();
            ushort hp = r.ReadUInt16();
            r.ReadByte();       // spawn point id
            GameSession.Death = null;
            GameSession.Hp = hp;
            LocalDead = false;
            LocalDowned = false;
            DownedRespawnAtMs = 0;
            SpectateTarget = 0;
            if (LocalView != null) { LocalView.MaxHp = GameSession.MaxHp; LocalView.Revive(); LocalView.Hp = hp; }
            if (Local != null) { Local.ResetStamina(); Local.Teleport(x, z); Local.InputEnabled = true; }
            GameSession.RefillAmmo();
            GameSession.MilitiaStart = -100f;
            GameSession.MilitiaStartMs = -1;
            if (LocalView != null) { LocalView.MilitiaStart = -100f; LocalView.SetSpinning(false); }
            if (Rig != null && LocalView != null) { Rig.Target = LocalView.transform; Rig.SnapTo(LocalView.transform.position); }
            ShowMinimap = false;
            if (Br != null) Br.OnRespawned();       // v14 생존전: 대기실로
            SpawnEffect.Play(new Vector2(x, z));
        }

        /// <summary>v14 생존전 비행기 탑승: 보이던 원격 캐릭터를 모두 지운다 (서버도 시야를 비행기 아래로 옮긴다)</summary>
        public void ClearRemotes()
        {
            foreach (var kv in _remotes) if (kv.Value != null) Destroy(kv.Value.gameObject);
            _remotes.Clear();
        }

        public void SelectSpawn(int id)
        {
            SelectedSpawn = id;
            NetworkManager.Instance.Send(new PacketWriter(PacketType.CS_RESPAWN_SELECT).WriteByte((byte)id));
        }

        /// <summary>
        /// 사망 중 관전 (19.4): 살아 있는 파티원이 있으면 ←/→로 파티원(0 = 사망 지점), 없으면 서버가 교전 중인 무작위 플레이어를 보여 주고
        /// ←/→는 다음 교전 중 플레이어(SPECTATE_NEXT). 카메라는 대상을 따라간다
        /// </summary>
        public void SpectateStep(int step)
        {
            if (step == 0 || NetworkManager.Instance == null) return;
            if (Party != null && Party.HasAliveOther)
            {
                var cands = new List<uint> { 0 };
                foreach (var m in Party.Members) if (m.Id != GameSession.MyPlayerId && m.Alive) cands.Add(m.Id);
                int i = Mathf.Max(0, cands.IndexOf(SpectateTarget));
                uint next = cands[(i + step + cands.Count) % cands.Count];
                NetworkManager.Instance.Send(new PacketWriter(PacketType.CS_SPECTATE).WriteUInt32(next));
            }
            else NetworkManager.Instance.Send(new PacketWriter(PacketType.CS_SPECTATE).WriteUInt32(NetConst.SpectateNext));
        }

        void UpdateSpectate()
        {
            int step = 0;
#if ENABLE_INPUT_SYSTEM
            var kb = UnityEngine.InputSystem.Keyboard.current;
            if (kb != null)
            {
                if (kb.rightArrowKey.wasPressedThisFrame) step = 1;
                else if (kb.leftArrowKey.wasPressedThisFrame) step = -1;
            }
#endif
            SpectateStep(step);
            if (Rig == null) return;
            Transform t = LocalView != null ? LocalView.transform : null;
            if (SpectateTarget != 0 && _remotes.TryGetValue(SpectateTarget, out var rc) && rc != null) t = rc.transform;
            if (t != null && Rig.Target != t) Rig.Target = t;
        }

        /// <summary>파티 구성이 바뀌면 캐릭터 색(파티원 연두)을 다시 칠한다</summary>
        void RefreshColors()
        {
            foreach (var kv in _remotes)
                if (kv.Value != null) kv.Value.SetTeam(kv.Value.Team, Party.IsMember(kv.Key));
        }

        // v10 (20.2): 서버가 탄 수·재장전을 바로잡을 때만 온다
        void OnAmmo(PacketReader r)
        {
            byte wid = r.ReadByte();
            ushort ammo = r.ReadUInt16();
            uint endMs = r.ReadUInt32();
            int slot = wid == GameSession.PistolWeaponId ? 1 : (wid == GameSession.Main2WeaponId && wid != GameSession.SpecialWeaponId ? 2 : 0);
            GameSession.Ammo[slot] = ammo;
            if (slot == GameSession.AmmoSlot)
            {
                var net = NetworkManager.Instance;
                if (endMs != 0 && net != null)
                {
                    GameSession.Reloading = true;
                    float left = Mathf.Max(0f, (float)((endMs - net.EstServerNow) / 1000.0));
                    var w = GameSession.MyWeapon;
                    GameSession.ReloadEnd = Time.time + left;
                    GameSession.ReloadStart = GameSession.ReloadEnd - (w != null ? w.ReloadMs / 1000f : left);
                }
                else GameSession.Reloading = false;
            }
        }

        // v10 민병대 (20.5): 시작 시각(서버) → Time.time
        void OnMilitia(PacketReader r)
        {
            uint id = r.ReadUInt32();
            uint start = r.ReadUInt32();
            float t = -100f;
            var net = NetworkManager.Instance;
            if (start != 0 && net != null) t = Time.time - Mathf.Max(0f, (float)((net.EstServerNow - start) / 1000.0));
            if (id == GameSession.MyPlayerId)
            {
                GameSession.MilitiaStart = t;
                GameSession.MilitiaStartMs = start != 0 ? (double)start : -1;
                if (LocalView != null) LocalView.MilitiaStart = t;
            }
            else if (_remotes.TryGetValue(id, out var rc) && rc != null) rc.MilitiaStart = t;
        }

        void OnRanking(PacketReader r)
        {
            GameSession.Top3.Clear();
            int count = r.ReadByte();
            for (int i = 0; i < count; i++)
            {
                GameSession.Top3.Add(new RankEntry
                {
                    Rank = r.ReadByte(),
                    PlayerId = r.ReadUInt32(),
                    Name = r.ReadName(),
                    Score = r.ReadUInt32(),
                    Team = r.ReadByte(),     // v8
                });
            }
        }
    }
}
