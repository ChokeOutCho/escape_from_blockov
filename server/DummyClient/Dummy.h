#pragma once
////////////////////////////////////////////////////////////////////////
// 더미 플레이어 1명: 연결 상태(Network가 사용) + 게임 상태/AI
//  - 모든 멤버는 lock(SRWLOCK)으로 보호. IOCP 워커(수신·송신 완료)와 로직 스레드(Tick)가 공유
//  - 객체는 프로그램 종료까지 해제하지 않는다 (진행 중 I/O가 있어도 안전)
////////////////////////////////////////////////////////////////////////
#include "Common.h"
#include "Nav.h"
#include <vector>
#include <unordered_map>
#include <random>

enum class NetState : uint8_t { Idle, Connecting, Connected, Closing };
enum class GameState : uint8_t { None, Entering, InGame, Dead };

enum IoType : int { IO_CONNECT = 1, IO_RECV = 2, IO_SEND = 3 };
struct IoCtx
{
	OVERLAPPED ov;
	int type;
};

struct RemotePlayer
{
	float x, z, vx, vz;
	uint32_t t;         // 마지막 수신 시각 (로컬 ms)
	uint8_t team;       // v8: 0 L, 1 R (SC_CREATE_CHARACTERS Flags bit1)
	bool downed = false; // v9 빈사
};

struct SpawnPointInfo
{
	float x, z;
	uint8_t region;
};

struct PendingHit
{
	uint32_t due;       // 탄이 도착하는 로컬 시각 → 이때 보고
	uint32_t shotSeq;
	uint32_t targetId;
	float hx, hz;
	uint8_t pellet;
};

struct WeaponInfo
{
	uint8_t id = 0;
	uint16_t damage = 0;
	float range = 0;
	float speed = 0;
	uint16_t intervalMs = 0;
	float radius = 0;
	float spreadDeg = 0;
	uint8_t pellets = 1;
	uint16_t durability = 0;
	uint8_t slot = 2;
	uint16_t magazine = 0, reloadMs = 0, spinUpMs = 0;     // v10 탄창·재장전·예열
	float moveMult = 1.0f;                                  // v10 들고 있을 때 이동속도 배율
	uint8_t kind = 0;                                       // v13 0 직사 / 1 유탄 / 2 투척 (더미는 직사 무기만 쓴다)
};

struct AirdropInfo
{
	uint32_t id;
	float x, z;
};

// v16 연막 (game-spec 29.5): 연기를 지나는 시선은 막힌 것으로 본다 (서버 판정은 없음)
struct SmokeInfo
{
	float x, z, r;
	uint32_t start, end;        // 더미 로컬 시각
};

class Dummy
{
public:
	void Init(int index);

	// 로직 스레드 (lock 보유 상태에서 호출)
	void Tick(uint32_t now);

	// Network 콜백 (lock 보유 상태에서 호출)
	void OnConnected(uint32_t now);
	void OnPacket(const uint8_t* payload, int len, uint32_t now);
	void OnClosed(uint32_t now, bool intended);
	void LogConnectFail(const char* reason, int err);     // 소켓 생성 단계 실패 (lock 보유)

	// 퇴장 모드에서 빠진 더미를 다시 활성화 (lock 보유)
	void ClearRetired() { m_retired = false; }

	// v8 fill 모드 (main의 조절기가 lock 보유 상태에서 호출, game-spec 18.10)
	int FillTeam() const { return m_fillTeam; }
	void SetFillTeam(int team) { m_fillTeam = team; m_fillRelease = false; }
	void RequestRelease() { m_fillRelease = true; }     // 부활 대기 중이면 끊는다
	bool ReleasePending() const { return m_fillRelease; }
	uint8_t Team() const { return m_team; }
	float PosX() const { return m_x; }
	float PosZ() const { return m_z; }
	bool CaptureHolding() const { return m_capHolding; }
	// v9 파티 (main 조절기, lock 보유): mode 0 솔로, 1 만들기, 2 코드 참가. botAdded = 로비 [봇 추가] 더미
	void SetParty(uint8_t mode, const char* code, bool botAdded)
	{
		m_partyMode = mode;
		memset(m_partyCode, 0, sizeof(m_partyCode));
		if (code) memcpy(m_partyCode, code, PARTY_CODE_LEN);
		m_botAdded = botAdded;
		m_origLeader = 0;
	}
	bool PartyCode(char out[PARTY_CODE_LEN]) const { if (!m_partyCode[0]) return false; memcpy(out, m_partyCode, PARTY_CODE_LEN); return true; }
	uint8_t PartyMode() const { return m_partyMode; }
	bool BotAdded() const { return m_botAdded; }
	int Group() const { return m_group; }
	void SetGroup(int g) { m_group = g; }
	bool InCombat() const { return m_targetId != 0; }
	// v14 생존전 (26장, main 조절기가 lock 보유 상태에서): 허브 = 입장하지 않고 요청만 받는 연결, BR = 생존전 방으로 입장
	void SetHub(bool on) { m_hub = on; }
	bool IsHub() const { return m_hub; }
	void SetBr(bool on) { m_brMode = on; }
	bool BrMode() const { return m_brMode; }
	std::string DebugState() const;     // 진단용 한 줄 (위치·목표·점령 상태)

	// 대시보드용 (lock 없이 읽는 대략값)
	NetState Net() const { return net; }
	GameState Game() const { return game; }
	float Weakness() const { return m_weak; }
	// v10 난이도 (20.14): 0 낮음(weakness_max) 1 보통(가운데) 2 높음(weakness_min), -1 = 무작위(fill 아님)
	int Level() const { return m_level; }
	void SetLevel(int lv);
	int m_level = -1;

public:
	int index = 0;
	SRWLOCK lock;

	// ---- 네트워크 (Network 전용) ----
	SOCKET sock = INVALID_SOCKET;
	volatile NetState net = NetState::Idle;
	int ioCount = 0;
	bool closeIntended = false;
	bool closedWhileConnecting = false;
	const char* closeReason = nullptr;    // 로그용: 첫 종료 원인
	int closeError = 0;
	uint8_t lastKick = 0;                 // 마지막으로 받은 SC_KICK 사유
	uint32_t connectedAt = 0, lastRecvAt = 0;
	IoCtx connCtx{}, recvCtx{}, sendCtx{};
	static const int RECV_BUF = 8192;
	char recvBuf[RECV_BUF];
	int recvLen = 0;
	std::vector<char> sendQ, sendInflight;
	bool sending = false;

private:
	void Send(PacketWriter& w);
	void GameTick(uint32_t now);
	void Wander(uint32_t now, float dt);
	void PickHeading(uint32_t now);
	void SelectTarget(uint32_t now);
	void Fire(uint32_t now, float tx, float tz, float tvx, float tvz);
	void FlushHits(uint32_t now);
	void SendMoveIfNeeded(uint32_t now);
	void Die(uint32_t now);
	bool TryRoll(uint32_t now, float dx, float dz);
	bool MoveStep(float dt);
	void CombatMove(uint32_t now, float dt, float dx, float dz, float dist, float range);
	bool UpdateRoll(uint32_t now);
	std::string Name() const;            // 로그용 (UTF-8)
	std::u16string Name16() const;       // 프로토콜용
	bool LootTick(uint32_t now, float dt);
	// v14 생존전
	bool ZoneTick(uint32_t now, float dt);          // 다음 자기장 원 밖이면 안으로
	void BrRelease(uint32_t now, const char* why);  // 생존전 더미를 대기 상태로 돌린다
	bool Enemy(uint8_t team) const { return m_brMode || team != m_team; }     // 생존전 솔로: 모두 적
	// v8 진영전
	bool CaptureTick(uint32_t now, float dt);
	void PickObjective(uint32_t now);
	void ReleaseCaptureHold();
	bool MoveToward(uint32_t now, float dt, float tx, float tz, int navRegion = -1);
	bool MoveToPoint(uint32_t now, float dt, float tx, float tz);      // 움직이는 목표: 가까우면 국소 거리장, 멀면 목표 구역 거리장     // 직선이 막히면 깃발 거리장으로 돌아감. 이동했으면 true
	void ChooseRespawnPoint();
	void ResetWarState();
	void RecomputeConn() { m_terr.Connected(War::TEAM_L, m_conn[0]); m_terr.Connected(War::TEAM_R, m_conn[1]); }
	void ResetLoot() { m_lootId = 0; m_lootStage = 0; m_lootOpenSent = false; }
	void EquipFromInventory();
	// v9
	bool FollowTick(uint32_t now, float dt);        // 파티장 따라가기 (19.13)
	bool ReviveTick(uint32_t now, float dt);        // 빈사 아군 구하기 (19.17-9)
	void StopReviving();
	void UpdateStamina(uint32_t now, float dt);
	bool CanSprint() const { return !m_exhausted && m_stamina > 0.0f; }
	float Speed() const { return m_moveSpeed * m_weapon.moveMult; }      // v10 무기 이동속도 배율
	float SprintSpeed() const { return Speed() * (CanSprint() ? m_sprintMul : 1.0f); }
	// v10 (game-spec 20장)
	int AmmoSlot() const { return (m_equipped == 1 && m_specialId != 0) ? 0 : 1; }
	void RefillAmmo();
	bool AmmoReady(uint32_t now);
	void StartReload(uint32_t now);
	void SetSpin(bool on, uint32_t now);
	void RackTick(uint32_t now);
	void UpdateFacing(uint32_t now, float dt);
	const char* StateName(GameState g) const;
	uint32_t ServerNow(uint32_t now) const { return now + (uint32_t)m_clockOffset; }
	float Rand01() { return std::uniform_real_distribution<float>(0.0f, 1.0f)(m_rng); }
	int RandInt(int lo, int hi) { return std::uniform_int_distribution<int>(lo, hi)(m_rng); }

	volatile GameState game = GameState::None;
	bool m_retired = false;         // 퇴장 모드에서 사망 → 다시 접속하지 않음
	uint32_t m_reconnectAt = 0;
	uint32_t m_enterDeadline = 0;
	uint32_t m_deadAt = 0;

	// 내 캐릭터
	uint32_t m_myId = 0;
	float m_x = 0, m_z = 0, m_vx = 0, m_vz = 0, m_aim = 0;
	float m_moveSpeed = 12.0f, m_radius = 0.5f, m_sprintMul = 1.2f;
	uint8_t m_weaponId = 0;
	WeaponInfo m_weapon;
	bool m_haveWeapon = false;

	// 전송 상태
	uint16_t m_moveSeq = 0;
	uint32_t m_shotSeq = 0;
	uint32_t m_lastTick = 0, m_lastMoveSend = 0, m_nextTurn = 0, m_nextFire = 0;
	uint32_t m_nextPing = 0, m_nextHeartbeat = 0, m_nextTargetScan = 0;
	int m_pingsSent = 0;
	float m_lastSentVx = 0, m_lastSentVz = 0, m_lastSentAim = 0;
	bool m_forceMove = false;

	// 구르기 (game-spec 4.2, 17.5)
	bool m_rolling = false;
	uint32_t m_rollStart = 0, m_rollReadyAt = 0, m_nextWanderRollCheck = 0;
	float m_rollFromX = 0, m_rollFromZ = 0, m_rollToX = 0, m_rollToZ = 0;

	// 시각 동기화 (서버 시각 = 로컬 + offset)
	int32_t m_clockOffset = 0;
	int m_bestRtt = 1 << 30;
	uint32_t m_bestRttAt = 0;

	// 시야 / 교전
	std::unordered_map<uint32_t, RemotePlayer> m_remotes;
	uint32_t m_targetId = 0;
	std::vector<PendingHit> m_hits;

	// 강도 (game-spec 17.5)
	float m_weak = 0;
	uint32_t m_lastTargetId = 0;
	uint32_t m_firstShotAt = 0;

	// 무기 (game-spec 6.1): 무기표 전체, 기본 무기 id, 인벤토리
	static const int MAX_DEFS = 64;     // v17 무기 18종 + 투척 (예전 8)
	WeaponInfo m_defs[MAX_DEFS];
	int m_defCount = 0;
	uint8_t m_pistolId = 1;
	uint8_t m_equipped = 2, m_specialId = 0;
	uint16_t m_specialDur = 0;
	bool m_switchSent = false;
	const WeaponInfo* FindDef(uint8_t id) const { for (int i = 0; i < m_defCount; i++) if (m_defs[i].id == id) return &m_defs[i]; return nullptr; }

	// 에어드랍 특수 무기 획득 (game-spec 17.5)
	std::vector<AirdropInfo> m_airdrops;
	std::vector<SmokeInfo> m_smokes;
	bool SmokeBlocks(float ax, float az, float bx, float bz, uint32_t now);
	std::vector<uint32_t> m_lootIgnore;
	uint32_t m_lootId = 0;
	int m_lootStage = 0;                // 0 없음, 1 이동, 2 정지 후 열기 대기
	uint32_t m_lootGiveUpAt = 0, m_lootStopAt = 0, m_lootOpenAt = 0, m_lootDetourUntil = 0;
	bool m_lootOpenSent = false;

	// 교전 중 이동 (game-spec 17.5)
	float m_strafeSide = 1.0f;
	uint32_t m_nextStrafeSwitch = 0;

	// v8 진영전 (game-spec 18장, 18.16)
	uint8_t m_team = 0;
	int m_fillTeam = -1;                // fill 모드: 배정된 진영 (-1 = 쓰지 않음)
	bool m_fillRelease = false;         // fill 모드: 진영이 넘쳐 끊기 요청됨
	int m_autoTeamFlip = 0;             // fixed auto: TEAM_LOCKED 받으면 다음엔 반대 진영
	War::TerritoryMap m_terr{};
	bool m_terrKnown = false;
	bool m_warResult = false;
	bool m_conn[2][War::REGIONS] = {};
	bool m_hasFlag[War::REGIONS] = {};
	float m_flagX[War::REGIONS] = {}, m_flagZ[War::REGIONS] = {};
	uint8_t m_capProgress[War::REGIONS] = {}, m_capAtt[War::REGIONS] = {}, m_capFlags[War::REGIONS] = {};
	std::vector<SpawnPointInfo> m_spawns;
	int m_objRegion = -1;               // 목표 깃발 구역
	bool m_objDefend = false;
	bool m_capHolding = false;          // 점령 영역 안에 도착해 버티는 중 (v9)
	int m_capSpotRegion = -1;           // 영역 안에 설 자리를 정한 구역
	float m_capSpotX = 0, m_capSpotZ = 0;
	uint32_t m_nextObjPick = 0, m_detourUntil = 0;
	NavField::Local m_local;            // 국소 거리장 (MoveToPoint: 파티장·빈사 아군 쪽)

	// v9 빈사·부활 (19.15)
	bool m_downed = false;
	uint32_t m_reviveTarget = 0;        // 구하러 가는 빈사 아군
	bool m_reviveSent = false;
	uint32_t m_reviveGiveUpAt = 0, m_reviveDoneAt = 0;
	// v9 스태미나 (19.17-3)
	float m_stamina = 100.0f;
	bool m_exhausted = false;
	uint32_t m_staminaUsedAt = 0;
	// v9 파티 (19.13)
	uint8_t m_partyMode = 0;
	char m_partyCode[PARTY_CODE_LEN + 1] = {};
	bool m_botAdded = false;
	int m_group = -1;                   // fill 모드 더미 파티 묶음 (main이 관리)
	uint32_t m_partyId = 0, m_partyLeader = 0, m_origLeader = 0;
	float m_leaderX = 0, m_leaderZ = 0;
	uint8_t m_leaderState = 2;          // 0 생존 1 빈사 2 사망/모름
	uint32_t m_leaderPosAt = 0;
	bool m_quitOnDeath = false;         // 사망하면 접속을 끊는다 (2%)
	uint32_t m_nameSalt = 0;            // 다시 들어올 때 다른 이름

	// v10 탄창·예열·진열대·시야·회전 (game-spec 20장)
	uint16_t m_ammo[2] = { 0, 0 };
	bool m_reloading = false;
	uint32_t m_reloadUntil = 0;
	bool m_spinning = false;
	uint32_t m_spinStart = 0;
	uint32_t m_rackAt = 0;              // 이 시각에 본진 진열대에서 특수 무기 가져가기 (0 = 없음)
	float m_wantAim = 0, m_aimVel = 0;  // 바라볼 방향(도), 회전 속도(도/초): m_aim은 보간된 실제 방향
	float m_hitLookAim = 0;
	uint32_t m_hitLookUntil = 0;        // 대상 없이 맞으면 공격 방향을 돌아본다
	bool m_followBack = false;          // 파티장에게서 너무 멀어져 돌아가는 중

	// v14 생존전 (26장)
	bool m_hub = false;
	bool m_brMode = false;
	bool m_brPlane = false;             // 비행기 안 (서버가 자동으로 떨어뜨린다)
	bool m_brFalling = false;           // 낙하 중 (SC_BR_LAND까지 움직이지 않는다)
	uint32_t m_brLeaveAt = 0;           // 결과를 받았다 → 이 시각에 나간다
	bool m_zoneActive = false;
	float m_zoneNX = 0, m_zoneNZ = 0, m_zoneNR = 0;

	std::mt19937 m_rng;
};
