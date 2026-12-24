#pragma once
////////////////////////////////////////////////////////////////////////
// 플레이어 상태 + 위치 이력(game-spec 10.5) + 사격 기록(11.2)
// EntryContent에서 생성 → Move_Content의 completionKey로 BattleContent에 전달 → BattleContent가 소유/삭제
////////////////////////////////////////////////////////////////////////
#include <cstdint>
#include <cstring>
#include <cmath>
#include "GameProtocol.h"

class PositionHistory
{
public:
	static const int CAPACITY = 64;

	struct Entry { uint32_t t; float x, z, vx, vz, y; };     // v15: y = 발 높이 (탄 높이 판정, game-spec 27.4)

	void Clear() { m_head = 0; m_count = 0; }
	int Count() const { return m_count; }

	void Add(uint32_t t, float x, float z, float vx, float vz, float y)
	{
		m_buf[m_head] = { t, x, z, vx, vz, y };
		m_head = (m_head + 1) % CAPACITY;
		if (m_count < CAPACITY) m_count++;
	}

	const Entry& At(int i) const   // 0 = 가장 오래된 기록
	{
		return m_buf[(m_head - m_count + i + CAPACITY * 2) % CAPACITY];
	}

	uint32_t LastTime() const { return m_count ? At(m_count - 1).t : 0; }

	// v15: 시각 t의 발 높이 (앞뒤 기록 사이 보간, 마지막 기록 뒤는 그 값). 기록이 없으면 false
	bool YAt(uint32_t t, float& outY) const
	{
		if (m_count == 0) return false;
		const Entry& newest = At(m_count - 1);
		if ((int32_t)(t - newest.t) >= 0) { outY = newest.y; return true; }
		for (int i = m_count - 2; i >= 0; i--)
		{
			const Entry& a = At(i);
			if ((int32_t)(t - a.t) >= 0)
			{
				const Entry& b = At(i + 1);
				int32_t span = (int32_t)(b.t - a.t);
				float k = span > 0 ? (float)(int32_t)(t - a.t) / (float)span : 0.0f;
				outY = a.y + (b.y - a.y) * k;
				return true;
			}
		}
		outY = At(0).y;
		return true;
	}

	// 시각 t의 위치. 가장 오래된 기록 이전이면 false (판정 불가)
	bool PosAt(uint32_t t, float& outX, float& outZ) const
	{
		if (m_count == 0) return false;
		const Entry& oldest = At(0);
		if ((int32_t)(t - oldest.t) < 0) return false;

		const Entry& newest = At(m_count - 1);
		int32_t sinceNewest = (int32_t)(t - newest.t);
		if (sinceNewest >= 0)
		{
			float dt = (float)(sinceNewest > 200 ? 200 : sinceNewest) / 1000.0f;
			outX = newest.x + newest.vx * dt;
			outZ = newest.z + newest.vz * dt;
			return true;
		}
		for (int i = m_count - 2; i >= 0; i--)
		{
			const Entry& a = At(i);
			if ((int32_t)(t - a.t) >= 0)
			{
				const Entry& b = At(i + 1);
				int32_t span = (int32_t)(b.t - a.t);
				float k = span > 0 ? (float)(int32_t)(t - a.t) / (float)span : 0.0f;
				outX = a.x + (b.x - a.x) * k;
				outZ = a.z + (b.z - a.z) * k;
				return true;
			}
		}
		outX = oldest.x;
		outZ = oldest.z;
		return true;
	}

private:
	Entry m_buf[CAPACITY];
	int m_head = 0;
	int m_count = 0;
};

struct ShotRecord
{
	static const int MAX_PELLETS = 8;
	static const int MAX_TARGETS = 4;       // 1 + Pierce(≤3)

	bool valid;
	uint32_t seq;
	uint8_t weaponId;
	float ox, oz, dx, dz;
	float y0, slope;        // v15: 탄 출발 높이(발 + 1.3)·기울기 (game-spec 27.1)
	float groundStop;       // v15: 바닥·낮은 엄폐물에서 멈추는 수평 거리 (멈추지 않으면 사거리)
	uint32_t viewTime;      // 클램프 후
	uint32_t recvTime;
	uint8_t hitCount[MAX_PELLETS];
	uint32_t hitTargets[MAX_PELLETS][MAX_TARGETS];
	uint16_t damage;        // v17 (33장): 쏜 순간의 총 악세서리까지 적용한 값
	float spreadDeg;
	uint8_t fx, sticky;     // GUNFX_*, 끈끈이 %
	uint8_t coverHit[MAX_PELLETS];      // 산탄이 파괴 가능 엄폐물에 맞음 (탄은 거기서 멈춤)
};

// 기간 내 위반 횟수 카운터
struct ViolationCounter
{
	uint32_t windowStart = 0;
	int count = 0;

	// 위반 1회 추가. 기간 내 한도 도달 시 true
	bool Add(uint32_t now, int windowMs, int limit)
	{
		if (count == 0 || (int32_t)(now - windowStart) > windowMs)
		{
			windowStart = now;
			count = 0;
		}
		return ++count >= limit;
	}
};

// v16 아이템 묶음 (game-spec 29장): 인벤토리 칸·장비 칸·가방 안 한 묶음
struct ItemStack
{
	uint8_t id = 0;             // 0 = 빈 칸
	uint8_t count = 0;
	uint16_t dur = 0;           // 방탄복 내구도
	uint8_t acc[ACC_SLOTS] = {};    // 악세서리 (목록 미정, 지금은 0)
	bool Empty() const { return id == 0 || count == 0; }
	void Clear() { *this = ItemStack(); }
};

enum class PlayerState : uint8_t { Alive, Downed, Dead };     // v9 Downed = 빈사 (19.15)
// v14 생존전 (26장): 비행기(Dead 상태 관전자) → 낙하(Alive, 판정 없음) → 땅 → 탈락(Dead 관전)
enum BrStage : uint8_t { BR_STAGE_NONE = 0, BR_STAGE_PLANE = 1, BR_STAGE_FALLING = 2, BR_STAGE_OUT = 3 };

// 위반 종류 (game-spec 11.4). 킥 로그에 종류별 횟수와 마지막 종류를 남긴다
enum ViolationKind : uint8_t
{
	VIOL_NONE = 0,
	// 이동 위반 (5초 10회)
	VIOL_MOVE_VALUE, VIOL_MOVE_SPEED, VIOL_MOVE_BLOCKED, VIOL_MOVE_BUDGET, VIOL_ROLL_STAMINA,
	VIOL_JUMP_COOLDOWN, VIOL_JUMP_AIR, VIOL_JUMP_VALUE,     // v13 (game-spec 24장)
	// 부정 행위 (10초 20회)
	VIOL_FIRE_WEAPON, VIOL_FIRE_SEQ, VIOL_FIRE_VALUE, VIOL_FIRE_DIR, VIOL_FIRE_ORIGIN, VIOL_FIRE_FUTURE, VIOL_FIRE_RATE,
	VIOL_HIT_FAKE_SHOT, VIOL_HIT_WEAPON, VIOL_HIT_PELLET, VIOL_HIT_PIERCE, VIOL_HIT_DUP, VIOL_HIT_SELF,
	VIOL_HIT_VALUE, VIOL_HIT_RANGE, VIOL_HIT_ANGLE, VIOL_HIT_POSITION, VIOL_HIT_WALL,
	VIOL_ROLL_DIR, VIOL_SLOT, VIOL_ITEM,
	VIOL_CAPTURE_VALUE, VIOL_PARTY_VALUE,
	VIOL_LOB_VALUE, VIOL_LOB_RANGE,     // v13 곡사·투척 (25장, 부정 카운터)
	VIOL_KIND_COUNT
};

inline const char* ViolationName(uint8_t k)
{
	static const char* names[VIOL_KIND_COUNT] = {
		"-",
		"move:value", "move:speed", "move:blocked", "move:budget", "roll:cooldown",
		"jump:cooldown", "jump:airborne", "jump:value",
		"fire:weapon", "fire:seq", "fire:value", "fire:dir", "fire:origin>3m", "fire:viewtime-future", "fire:rate",
		"hit:no-shot(future-seq)", "hit:weapon", "hit:pellet", "hit:pierce", "hit:dup-target", "hit:self",
		"hit:value", "hit:range", "hit:angle", "hit:position", "hit:wall",
		"roll:dir", "switch:slot", "take:item",
		"capture:value", "party:value",
		"lob:value", "lob:range",
	};
	return k < VIOL_KIND_COUNT ? names[k] : "?";
}

class GamePlayer
{
public:
	static const int SHOT_RING = 64;

	explicit GamePlayer(unsigned long long sessionHandle) : sessionHandle(sessionHandle)
	{
		memset(name, 0, sizeof(name));
		memset(shots, 0, sizeof(shots));
	}

	const unsigned long long sessionHandle;
	uint32_t playerId = 0;
	char16_t name[NAME_LEN];

	PlayerState state = PlayerState::Alive;
	float x = 0, z = 0, vx = 0, vz = 0, aim = 0;
	// v13 높이 (game-spec 24장): 발 높이·수직 속도·공중 여부. 서버가 이동 경로·점프로 계산한다
	float y = 0, vy = 0;
	bool air = false;
	uint32_t vClock = 0;                // 수직 상태를 마지막으로 진행한 시각 (클라 송신 시각 축)
	uint32_t lastJumpAt = 0;            // 마지막 점프 시작 (클라 송신 시각 축)
	int32_t lastLagMs = 0;              // 마지막 이동의 (수신 - 송신) 지연, 정지 중 수직 진행용
	uint16_t hp = 0, maxHp = 0;
	uint8_t weaponId = 0;

	uint32_t score = 0;
	uint32_t kills = 0;		// 처치 수
	uint32_t scoreReachedTick = 0;
	uint32_t enterTime = 0;
	uint32_t lastRecv = 0;
	uint32_t deadTime = 0;
	bool disconnecting = false;     // 킥 후 끊기 예약됨 → 입력 무시

	// v8 진영전 (game-spec 18장)
	uint8_t team = 0;               // 0 L, 1 R
	bool isDummy = false;           // 더미 토큰으로 들어옴 (다른 플레이어에게는 보내지 않음)
	uint32_t partyId = 0;           // 0 = 없음
	uint32_t pendingPartyId = 0;    // EntryContent가 디렉터리 자리를 예약해 둔 파티 (OnEnter에서 확정)
	int captureRegion = -1;         // 이번 틱 서 있는 점령 영역의 구역 (-1 = 없음, v9: 위치로 판정)
	uint32_t lastCombatMs = 0;      // 마지막 교전 시각 (사격·피격, 무작위 관전 대상 선정용)
	float contribAccum = 0;         // 점령 기여 누적 (10%마다 점수)
	float contribTotal = 0;         // 전쟁 동안 기여 합 (통계)
	uint32_t capturesDone = 0;      // 점령 완료 참여 수 (통계)
	uint32_t respawnAt = 0;         // 사망 중: 부활 시각
	uint8_t spawnPointId = 255;     // 고른 부활 거점 (255 = 본진)
	uint32_t spectateTarget = 0;    // 사망 중 관전 대상 (0 = 사망 지점)
	int obsX = -1, obsY = -1;       // 사망 중 관전 기준 섹터 (관전자로 등록된 섹터)
	int deathSx = -1, deathSy = -1; // 사망한 섹터

	int sectorX = -1, sectorY = -1;

	float moveBudget = 0;
	uint32_t lastShotSeq = 0;
	float fireTokens = 3;
	// 2026-12-12 무기별 쿨타임 (탄창 대신): 슬롯(0 특수 / 1 기본)마다 다음 사격 가능 시각. 쿨타임 400ms 이상 무기만 본다
	uint32_t slotReadyAt[3] = { 0, 0, 0 };

	// v6 인벤토리 (game-spec 6.1) → v16 장비·인벤토리 (29장)
	uint8_t equipped = SLOT_PISTOL;     // 1 특수 무기, 2 권총
	uint8_t specialWeaponId = 0;        // 장비 칸 W1 (0 = 없음)
	uint16_t specialDurability = 0;     // v10: 쓰지 않음
	uint8_t accW1[ACC_SLOTS] = {}, accW2[ACC_SLOTS] = {};     // 총 악세서리 (목록 미정)
	// v17 (33장): 두 번째 주무기, 보조무기(권총) 종류, 보조장비, 상태 이상
	uint8_t main2Id = 0;
	uint8_t pistolId = 0;
	uint8_t accM2[ACC_SLOTS] = {};
	ItemStack gear[2];
	bool quickReady = false;            // 총잡이: 권총으로 바꾼 뒤 첫 발
	uint8_t burn = 0;                   // 화상 (0~5)
	uint32_t burnNextAt = 0, burnBy = 0;
	uint8_t stickyPct = 0, taserPct = 0;
	uint32_t stickyUntil = 0, taserUntil = 0;
	int regenLeft = 0;                  // 새우: 남은 회복량
	uint32_t regenNextAt = 0;
	uint8_t usingItem = 0;              // 쓰는 중인 소모품 id
	uint32_t bellyAt = 0;               // 배치기 다음 가능 시각
	float slideTopHold = 1.0f;          // 최고 속도 보너스를 뺀 직후 이전 값 유지
	uint32_t slideTopHoldUntil = 0;
	uint8_t GunOf(uint8_t slot) const { return slot == SLOT_SPECIAL ? specialWeaponId : (slot == SLOT_MAIN2 ? main2Id : pistolId); }
	uint8_t* AccOf(uint8_t slot) { return slot == SLOT_SPECIAL ? accW1 : (slot == SLOT_MAIN2 ? accM2 : accW2); }
	const uint8_t* AccOf(uint8_t slot) const { return const_cast<GamePlayer*>(this)->AccOf(slot); }
	ItemStack throwStack;               // 장비 칸 투척 (수류탄·연막탄 한 묶음)
	ItemStack vest;                     // 장비 칸 방탄복
	ItemStack bag;                      // 장비 칸 가방
	ItemStack inv[MAX_INV_SLOTS];       // 인벤토리 (앞에서 Capacity칸까지 사용)
	uint32_t lastThrowAt = 0;

	// v10 탄창 (game-spec 20.2): [0] 특수 무기, [1] 권총. 서버 권위 + 클라 예측
	uint16_t ammo[3] = { 0, 0, 0 };
	uint32_t reloadUntil = 0;           // 재장전 끝 시각
	bool reloading = false;
	uint8_t reloadSlot = 0;             // 재장전 중인 슬롯 (SLOT_SPECIAL / SLOT_PISTOL)
	bool spinning = false;              // 기관총 예열 중·회전 중
	uint32_t spinStart = 0;
	// v10 민병대 (20.5): 본진 열에 들어가면 시작, 피격·사격·우리 영토 밖이면 끝
	uint32_t militiaStart = 0;          // 0 = 없음
	bool inBaseCol = false;
	float speedMultHold = 1.0f;         // 이동속도 배율이 줄어든 직후 이전 값 유지 (지연 여유)
	uint32_t speedMultHoldUntil = 0;
	float lastViolValue = 0, lastViolLimit = 0;     // 마지막 이동 위반 값 (킥 로그)
	float lastSpeedMult = 1.0f;
	// v10 영역 회복 (20.4)
	uint32_t nextHealAt = 0;
	// v10 전쟁 통계 (20.7)
	uint32_t damageDealt = 0;           // 적 체력에 준 피해 (빈사 체력 제외)
	uint16_t capContrib = 0;            // 점령 단계 완료 순간 점령 원 안에 있었던 횟수

	// v14 생존전 (26장)
	uint8_t gameMode = 0;               // 입장 때 고른 모드 (GAME_MODE_*)
	uint8_t brStage = BR_STAGE_NONE;
	uint32_t fallUntil = 0;             // 낙하 끝 시각
	uint32_t autoDropAt = 0;            // 비행기에서 자동으로 뛰어내리는 시각
	uint32_t brMatchStart = 0;          // 이 판 시작 시각 (생존 시간)
	uint32_t lastAttackerId = 0;        // 자기장 사망의 처치자 = 10초 안 마지막 가해자
	uint32_t lastAttackedAt = 0;
	float zoneDamageAcc = 0;            // 자기장 피해 소수점 누적
	bool Falling() const { return brStage == BR_STAGE_FALLING; }

	// 구르기 (4.2)
	uint32_t rollUntil = 0;             // 구르기 끝 시각 (이 전의 CS_MOVE 무시)
	bool rolling = false;
	bool rollCheckPending = false;      // 구르기 후 첫 CS_MOVE에서 도착점 차이 검사

	// v9 스태미나 (19.17-3): 달리기·구르기. 서버는 클라보다 15만큼 더 내려가야 지친 것으로 본다(지연 여유)
	float stamina = 100.0f;
	bool exhausted = false;             // 지침: 회복해서 stamina_resume이 될 때까지 걷기 속도 예산
	bool sprinting = false;             // 마지막 CS_MOVE 속도가 걷기보다 빠름
	float lastMoveSpeed = 0;            // v17 마지막 CS_MOVE 속도 (슬라이딩 중 사격 거부, game-spec 30장)
	uint32_t staminaUsedAt = 0;         // 마지막으로 쓴 시각 (회복 지연 기준)

	// v9 빈사 (19.15)
	float downedHp = 0;
	uint32_t downedBy = 0;              // 빈사로 만든 사람 (처치 점수)
	uint32_t downedAt = 0;
	uint32_t reviverId = 0;             // 지금 살리고 있는 아군 (0 = 없음)
	uint32_t reviveEndMs = 0;
	uint32_t revivingTarget = 0;        // 내가 살리고 있는 대상

	// 붕대 (6.2)
	uint32_t bandageUntil = 0;
	bool usingBandage = false;

	// 상호작용 (6.3)
	uint32_t lastMovedTime = 0;
	uint32_t lastMoveRecvAt = 0;       // v12: 마지막 CS_MOVE/CS_ROLL 수신(서버 시각). 이력 시각은 클라 송신 시각이라 정지 보충은 이것으로 판단
	uint32_t openContainerId = 0;

	ViolationCounter moveViolations;
	ViolationCounter cheatViolations;
	uint16_t violationCounts[VIOL_KIND_COUNT] = {};    // 입장 후 종류별 누적 (킥 로그용)
	uint8_t lastMoveViolation = VIOL_NONE;
	uint8_t lastCheatViolation = VIOL_NONE;
	uint32_t ignoredHits = 0;                           // 위반으로 세지 않은 명중 보고 거부 (대상 사망 등)

	PositionHistory history;
	ShotRecord shots[SHOT_RING];

	bool IsAlive() const { return state == PlayerState::Alive; }
	bool IsDowned() const { return state == PlayerState::Downed; }
	bool IsDead() const { return state == PlayerState::Dead; }
	bool InWorld() const { return state != PlayerState::Dead; }      // 섹터에 등록되어 보이는 상태 (생존·빈사)
	uint8_t StateCode() const { return IsAlive() ? 0 : (IsDowned() ? 1 : 2); }

	ShotRecord* FindShot(uint32_t seq)
	{
		ShotRecord& r = shots[seq % SHOT_RING];
		return (r.valid && r.seq == seq) ? &r : nullptr;
	}

	void RecordHistory(uint32_t now) { history.Add(now, x, z, vx, vz, y); }
};
