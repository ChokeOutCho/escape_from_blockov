#pragma once
////////////////////////////////////////////////////////////////////////
// 전투 방 1개 (game-spec 7, 10.3~10.5, 11). 플레이어·섹터·랭킹·전투 판정·아이템·에어드랍·파괴 가능 엄폐물 상태를 모두 소유.
// Content 콜백은 단일 스레드로 실행되므로 멤버에 락이 필요 없다.
// reserved(방 배정 예약 수)·진영별 예약 수만 EntryContent와 공유 → atomic.
// v8 진영전·파티 로직은 BattleWar.cpp (game-spec 18장)
////////////////////////////////////////////////////////////////////////
#include <atomic>
#include <random>
#include <unordered_map>
#include <vector>
#include "NetLibBridge.h"
#include "GameConfig.h"
#include "GameData.h"
#include "GamePlayer.h"
#include "SectorMap.h"
#include "Territory.h"
#include "PartyDirectory.h"

class BattleContent : public NetLib_Content
{
public:
	BattleContent(int roomNo, const GameConfig& cfg, const WeaponTable& weapons, const ObstacleMap& obstacles, bool battleRoyale = false);
	~BattleContent();

	// EntryContent에서 호출 (다른 스레드)
	enum ReserveResult { RESERVE_OK, RESERVE_ROOM_FULL, RESERVE_TEAM_LOCKED, RESERVE_MATCH_RUNNING };
	// 방 + 진영 자리 예약 (18.10): 진영 전체 team_hard_max, 사람은 team_human_max
	ReserveResult TryReserve(uint8_t team, bool isDummy);
	void Unreserve(uint8_t team, bool isDummy);
	int Reserved() const { return m_reserved.load(); }
	// v9: 타이틀 팀 선택 표시용 진영 인원(예약 포함, 원자적일 필요 없음), 사람 수
	int TeamReserved(int team) const { return m_teamReserved[team ? 1 : 0].load(); }
	int TeamHumanReserved(int team) const { return m_teamHumanReserved[team ? 1 : 0].load(); }
	// v9 봇 추가 요청을 보낼 더미 연결 (0 = 더미 없음). EntryContent가 SendPacket으로 보낸다
	unsigned long long DummyController() const { return m_dummyCtl.load(); }
	int PlayerCount() const { return m_playerCount.load(); }
	int RoomNo() const { return m_roomNo; }
	// v14 생존전 (26장)
	bool IsBR() const { return m_br; }
	int BrPhase() const { return m_brPhaseShared.load(); }
	// 더미 프로세스 허브 연결 (EntryContent가 CS_DUMMY_HUB로 등록, 0 = 없음). 생존전 방이 빈자리 채우기를 요청한다
	static std::atomic<unsigned long long> s_dummyHub;
	// 서버 전체 접속 인원 (모든 방 합계). 입장 시 +1, 연결 해제 시 -1
	static int OnlineTotal() { return s_online.load(); }

	void OnBegin() override;
	void OnUpdate(float deltaTime) override;
	void OnRecv(unsigned long long sessionHandle, char* payload, int payloadLen) override;
	void OnEnter(unsigned long long sessionHandle, void* completionKey) override;
	void OnLeave(unsigned long long sessionHandle) override;
	void OnRelease(unsigned long long sessionHandle, SESSION_LEAVE_CODE code, unsigned long IP, unsigned short port) override;

private:
	struct PendingDisconnect { unsigned long long handle; uint32_t at; };
	struct RankEntry { uint32_t id; uint32_t score; };

	// 가방·에어드랍 (game-spec 6.3~6.5)
	struct Container
	{
		uint32_t id;
		uint8_t type;           // CONTAINER_BAG / CONTAINER_AIRDROP
		float x, z;
		int sx, sy;
		std::vector<ItemStack> items;     // v16: 묶음 목록 (최대 MAX_CONTAINER_ITEMS)
		uint32_t expireAt;      // 가방만 (0 = 만료 없음, 에어드랍은 비면 제거)
	};

	// 수신 처리
	void HandleMove(GamePlayer* p, PayloadReader& r, uint32_t now);
	void HandleFire(GamePlayer* p, PayloadReader& r, uint32_t now);
	void HandleHitReport(GamePlayer* p, PayloadReader& r, int count, uint32_t now);
	void HandleRoll(GamePlayer* p, PayloadReader& r, uint32_t now);
	// v13 높이·점프 (game-spec 24장)
	void HandleJump(GamePlayer* p, PayloadReader& r, uint32_t now);
	// v13 곡사·폭발 (game-spec 25장)
	struct PendingBlast
	{
		uint16_t damage;            // v17: 쏜 순간의 악세서리 적용 값 (33장)
		float radius;
		uint8_t fx, sticky;
		uint32_t at;                // 폭발 시각 (서버)
		float x, z, y;              // 폭발 지점 (y = 높이)
		uint32_t shooterId;
		uint8_t shooterTeam;
		uint8_t weaponId;
		uint32_t shotSeq;
		bool direct;                // 유탄 직사: 명중 보고가 오면 그 지점에서 먼저 터진다
		bool done;
		int ignoreCover;            // 직사로 맞은 파괴 가능 엄폐물 (시야 판정에서 제외)
	};
	std::vector<PendingBlast> m_blasts;
	void HandleLob(GamePlayer* p, PayloadReader& r, uint32_t now);
	void UpdateBlasts(uint32_t now);
	void Explode(const PendingBlast& b, uint32_t now);
	void DirectBlast(GamePlayer* p, uint32_t shotSeq, float hx, float hz, float hy, int coverId, uint32_t now);
	void ApplyBlastDamage(uint32_t shooterId, GamePlayer* credit, GamePlayer* victim, uint32_t shotSeq, uint16_t damage, uint32_t now, uint16_t bonus = 0);
	void Knockback(GamePlayer* p, float dirX, float dirZ, float dist, uint32_t now);
	uint32_t ClientTimeOf(uint32_t sendTime, uint32_t now, GamePlayer* p);    // 클라 송신 시각 축으로 (쓰레기 값이면 now - 마지막 지연)
	float VerticalDt(const GamePlayer* p, uint32_t t) const;                  // vClock → t 경과 (0~0.25초)
	void AdvanceVertical(GamePlayer* p, uint32_t t);                          // 제자리에서 수직 상태를 t까지 진행
	void SendCorrect(GamePlayer* p, uint16_t seq);
	static uint8_t EncodeY(float y) { int v = (int)lroundf(y * 10.0f); return (uint8_t)(v < 0 ? 0 : (v > 255 ? 255 : v)); }
	void HandleSwitch(GamePlayer* p, uint8_t slot, uint32_t now);
	void HandleBandage(GamePlayer* p, uint32_t now);
	void HandleOpen(GamePlayer* p, uint32_t id, uint32_t now);
	void HandleTake(GamePlayer* p, uint32_t id, uint8_t item, uint32_t now);
	// v16 인벤토리·장비 (BattleItems.cpp, game-spec 29장)
	void HandleItemMove(GamePlayer* p, uint8_t from, uint8_t to, uint8_t count, uint32_t containerId, uint32_t now);
	Container* OpenContainerOf(GamePlayer* p, uint32_t id, float extra);     // 열어 둔 가방 (범위 밖이면 닫고 nullptr)
	int DoItemMove(GamePlayer* p, Container* c, uint8_t from, uint8_t to, uint8_t count);     // 1 성공 0 실패 (실패하면 상태 그대로)
	uint8_t AutoTarget(GamePlayer* p, Container* c, uint8_t from, const ItemDef* d) const;
	bool ReadLoc(GamePlayer* p, Container* c, uint8_t loc, ItemStack& out) const;
	void WriteLoc(GamePlayer* p, Container* c, uint8_t loc, const ItemStack& s);
	bool FitsEquip(const GamePlayer* p, const ItemDef* d, int e, int fromEquip = -1) const;
	const ItemDef* Item(uint8_t id) const { return m_weapons.Items().Find(id); }
	int InvCapacity(const GamePlayer* p) const;
	int CountItem(const GamePlayer* p, uint8_t id) const;            // 인벤토리 + 투척 칸
	int AddToInventory(GamePlayer* p, uint8_t id, int count, uint16_t dur = 0);    // 남은 개수 (못 넣은 것)
	bool RemoveItem(GamePlayer* p, uint8_t id, int count);           // 인벤토리 뒤쪽 묶음부터 (모자라면 그대로 false)
	void EnsureItem(GamePlayer* p, uint8_t id, int count);           // count개가 되도록 채움
	void ClearInventory(GamePlayer* p);
	void GiveStartItems(GamePlayer* p, const std::string& spec);
	void GiveSpawnLoadout(GamePlayer* p);                            // 진영전 입장·부활: 초기화 + 붕대·수류탄·start_items
	void GiveBrLoadout(GamePlayer* p);                               // 생존전 대기실: 초기화 + 붕대·br_grenades·br_start_items
	void SetThrow(GamePlayer* p, uint8_t id, int count);             // 투척 칸 (다른 종류가 있으면 인벤토리로)
	void RefillThrow(GamePlayer* p);                                 // 투척 칸이 비면 인벤토리의 같은 종류로
	void ApplyWeaponChange(GamePlayer* p, uint8_t prevSpecial, uint8_t prevMain2, uint8_t prevPistol);      // 총이 바뀐 뒤 장착 무기 정리
	void CompactInventory(GamePlayer* p);
	uint16_t ArmorReduce(GamePlayer* victim, uint16_t damage);       // 방탄복 피해 감소 + 내구도 (본인에게 SC_EQUIP_DUR)
	static void ContainerAdd(Container& c, const ItemStack& s, const ItemTable& items);   // 합치고 뒤에 (가득이면 버림)
	void SendItemDefs(GamePlayer* p);
	// v17 (BattleLoot.cpp, game-spec 33장): 바닥 아이템·소모품·상태 이상·장비 효과
	struct GroundItem { uint32_t id; ItemStack s; float x, z; int sx, sy; uint32_t expireAt; };
	std::unordered_map<uint32_t, GroundItem> m_ground;
	std::vector<std::vector<uint32_t>> m_groundCells;
	uint32_t m_nextGroundId = 1;
	void DropGround(const ItemStack& s, float x, float z, uint32_t now, bool scatter);     // 바닥에 놓고 주변에 알린다
	uint32_t AddGround(const ItemStack& s, float x, float z, uint32_t expireAt);          // 알리지 않음 (판 시작 배치)
	void RemoveGround(uint32_t id);
	void ClearGround(const std::vector<unsigned long long>& hs);
	void SpawnLoot(uint32_t now);
	void BrDummyGun(GamePlayer* p);
	void SendGroundDiff(GamePlayer* p, int osx, int osy, int nsx, int nsy);                // osx < 0 = 전에 보던 것 없음
	void SendGroundList(GamePlayer* p, const std::vector<uint32_t>& ids);
	void HandlePickup(GamePlayer* p, uint32_t id, uint32_t now);
	void HandleUseItem(GamePlayer* p, uint8_t itemId, uint32_t now);
	void FinishUseItem(GamePlayer* p, uint32_t now);
	int HealCap(const GamePlayer* p, const ItemDef* d) const;      // 물고기·오징어·새우 최대 소지량 (-1 = 제한 없음)
	void EnforceHealCaps(GamePlayer* p, uint32_t now);             // 넘친 것은 바닥에
	static uint8_t FxOf(const ItemDef* d) { return d ? (uint8_t)d->v1 : 0; }
	const ItemDef* GearFx(const GamePlayer* p, uint8_t fx) const;  // 낀 보조장비 중 이 효과 (없으면 nullptr)
	const ItemDef* PlateFx(const GamePlayer* p, uint8_t fx) const;
	GunStats StatsOf(const GamePlayer* p, uint8_t slot) const;
	uint8_t GunIdOf(const GamePlayer* p, uint8_t slot) const { uint8_t g = p->GunOf(slot); return (!g && slot == SLOT_PISTOL) ? (uint8_t)m_cfg.defaultWeaponId : g; }
	float GearWalkMult(const GamePlayer* p) const;                 // 방탄판·발
	float SlideTopMult(GamePlayer* p, uint32_t now);               // 지느러미 (뺀 직후 1초는 이전 값)
	void ApplyOnHit(GamePlayer* shooter, GamePlayer* victim, uint8_t fx, uint8_t sticky, uint32_t now);
	uint16_t DetonateBonus(GamePlayer* victim, uint8_t fx);
	void UpdateStatus(GamePlayer* p, uint32_t now);
	void ClearStatus(GamePlayer* p);
	void SendStatus(GamePlayer* p, uint32_t now);
	void BellyBump(GamePlayer* p, float speed, uint32_t now);
	void OnGunChanged(GamePlayer* p);
	uint8_t AccSlotCount(int e) const { return (e == EQUIP_W1 || e == EQUIP_W2 || e == EQUIP_MAIN2) ? 2 : ((e == EQUIP_VEST || e == EQUIP_BAG) ? 1 : 0); }
	bool FitsAcc(const GamePlayer* p, const ItemDef* d, int e, int k) const;               // 그 장비의 k번째 악세서리 칸에 들어가는가
	uint8_t* AccArray(GamePlayer* p, int e) const;
	// v16 연막 (29.5)
	struct Smoke { uint32_t id; float x, z, y, r; uint32_t start, end; };
	std::vector<Smoke> m_smokes;
	uint32_t m_nextSmokeId = 1;
	void CreateSmoke(float x, float z, float y, float r, uint32_t now);
	void SendSmoke(const std::vector<unsigned long long>& hs, const Smoke& s);
	// v10 (game-spec 20장)
	void HandleReload(GamePlayer* p, uint8_t weaponId, uint32_t now);
	void HandleSpin(GamePlayer* p, uint8_t on, uint32_t now);
	void HandleTakeRack(GamePlayer* p, uint8_t weaponId, uint32_t now);
	const WeaponDef* SlotWeapon(const GamePlayer* p, uint8_t slot) const;
	void RefillAmmo(GamePlayer* p);
	void SendAmmo(GamePlayer* p, uint8_t slot);
	void FinishReloadIfDone(GamePlayer* p, uint32_t now);
	void StopSpin(GamePlayer* p);
	void CancelReload(GamePlayer* p) { p->reloading = false; p->reloadUntil = 0; }
	bool SlotCooldownOk(GamePlayer* p, int si, int intervalMs, uint32_t now);
	float MilitiaMult(const GamePlayer* p, uint32_t at) const;
	float AllowedSpeedMult(GamePlayer* p, uint32_t now);         // 지연 여유를 둔 현재 최대 이동속도 배율
	void SetMilitia(GamePlayer* p, uint32_t start);              // 0 = 끝
	void UpdateZoneEffects(GamePlayer* p, uint32_t now);         // BattleWar.cpp: 민병대·영역 회복
	void SendWarStats();
	std::unordered_map<uint32_t, int> m_partyBaseSpawn;          // 파티 id → 이번 전쟁에서 쓰는 본진 거점 (20.6)
	uint32_t m_teamCaptures[2] = { 0, 0 };
	static int ExpectedLen(uint16_t type);     // 고정 길이(Type 포함), -1 = 가변(CS_HIT_REPORT), -2 = 모르는 타입

	// v14 생존전 (BattleRoyale.cpp, game-spec 26장)
	void BrBegin();
	void BrOnEnter(GamePlayer* p, uint32_t now);
	void BrOnLeave(GamePlayer* p, uint32_t now);
	void UpdateBR(float dt, uint32_t now);
	void BrStartMatch(uint32_t now);
	void BrEndMatch(GamePlayer* winner, uint32_t now);
	void BrResetToLobby(uint32_t now);
	void BrLoadout(GamePlayer* p, uint32_t now);
	void BrLobbySpawn(float& outX, float& outZ);
	void HandleBrDrop(GamePlayer* p, uint32_t now);
	void BrDrop(GamePlayer* p, uint32_t now);
	void BrLand(GamePlayer* p, uint32_t now);
	void HandleFallMove(GamePlayer* p, float px, float pz, float vx, float vz, float aim, uint16_t seq, uint32_t sendTime, uint32_t now);
	void BrEliminate(GamePlayer* victim, GamePlayer* killer, uint32_t now);   // Kill 안에서: 순위·결과
	void BrPlanePos(uint32_t t, float& x, float& z) const;
	void BrNextZone(uint32_t now);
	void BrZoneAt(uint32_t now, float& cx, float& cz, float& r) const;
	void UpdateZoneDamage(uint32_t now);
	void SendBrState(const std::vector<unsigned long long>& hs);
	void SendZone(const std::vector<unsigned long long>& hs);
	void SendBrStart(const std::vector<unsigned long long>& hs);
	void SendBrResult(GamePlayer* p, uint8_t rank, GamePlayer* killer, uint32_t now);
	void ResetWorldObjects(const std::vector<unsigned long long>& hs);    // 엄폐물 재생·가방·에어드랍 제거 (전쟁 초기화·생존전 판 시작)
	bool BrNoCombat() const { return m_br && (m_brPhase == BR_PHASE_LOBBY || m_brPhase == BR_PHASE_END); }   // 대기실·결과: 피해 없음
	bool Allies(const GamePlayer* a, const GamePlayer* b) const { return m_br ? a == b : a->team == b->team; }   // 생존전 솔로: 자기 자신만
	bool AlliedTeam(uint8_t shooterTeam, uint32_t shooterId, const GamePlayer* v) const { return m_br ? v->playerId == shooterId : v->team == shooterTeam; }
	const bool m_br;
	uint8_t m_brPhase = BR_PHASE_LOBBY;
	std::atomic<int> m_brPhaseShared{ BR_PHASE_LOBBY };     // EntryContent가 읽는다
	uint32_t m_brPhaseEnd = 0;          // 대기실: 시작 시각(0 = 카운트다운 전), 결과: 대기실로 가는 시각
	uint32_t m_brMatchId = 0;
	uint32_t m_brStartMs = 0;           // 비행 시작
	float m_planeAX = 0, m_planeAZ = 0, m_planeBX = 0, m_planeBZ = 0;
	uint32_t m_planeEndMs = 0;
	int m_brTotal = 0, m_brAlive = 0;
	bool m_brStateDirty = false;
	uint32_t m_brLastStateSend = 0, m_brLastFillReq = 0, m_brLastPlaneObs = 0, m_brLastZoneTick = 0;
	int m_zoneStage = -1;               // 지금 공지된 단계 (-1 = 아직)
	float m_zoneCX = 0, m_zoneCZ = 0, m_zoneR = 0;      // 이번 단계 시작 원 (수축 전)
	float m_zoneNX = 0, m_zoneNZ = 0, m_zoneNR = 0;     // 다음 원
	uint32_t m_zoneShrinkStart = 0, m_zoneShrinkEnd = 0, m_zoneNextAt = 0;
	float m_zoneDps = 0;
	int BrHumans() const;

	// v8 진영전 (BattleWar.cpp, game-spec 18장)
	void HandleCapture(GamePlayer* p, uint8_t begin, uint8_t region, uint32_t now);
	void ReleaseCapture(GamePlayer* p);
	void HandleSpectate(GamePlayer* p, uint32_t targetId);
	void ResetTerritory(uint32_t now);
	void RecomputeConnectivity(uint32_t now);
	void UpdateCapture(float dt, uint32_t now);
	void CompleteCapture(int r, uint32_t now);
	void FlipRegion(int r, uint8_t newOwner, uint32_t now, const char* why);
	bool SpawnPointUsable(int spawnId, uint8_t team, uint32_t now) const;
	uint32_t SpawnUnblockAt(int r) const;
	int PickBaseSpawn(uint8_t team);
	void ChooseSpawnFor(GamePlayer* p, uint32_t now, bool forceBase, float& outX, float& outZ, uint8_t& outSpawnId);
	void Respawn(GamePlayer* p, uint32_t now, bool forceBase);
	void ResetForRespawn(GamePlayer* p, uint32_t now);
	void SendViewDiffTo(GamePlayer* p, int osx, int osy, int nsx, int nsy);
	void MoveObserver(GamePlayer* p, int nsx, int nsy);
	void OnPlayerMovedSector(GamePlayer* p);     // 이 플레이어를 관전 중인 파티원 기준점 이동
	void OnPlayerGone(GamePlayer* p);            // 사망·퇴장: 관전 중이던 사람 대상 전환
	bool HasAlivePartyMember(GamePlayer* viewer, uint32_t exclude) const;
	uint32_t PickCombatTarget(GamePlayer* viewer, uint32_t exclude, uint32_t now);   // v9 교전 중 무작위 (0 = 없음)
	void SetSpectate(GamePlayer* q, uint32_t target);
	static const int SPECTATE_COMBAT_MS = 5000;  // 이 시간 안에 쏘거나 맞았으면 교전 중
	void AddContribution(GamePlayer* p, float amount, uint32_t now);
	void AddScore(GamePlayer* p, int amount, uint32_t now);
	void SendScore(GamePlayer* p);
	void CheckVictory(uint32_t now);
	void EndWarResult(uint32_t now);
	void UpdateWar(float dt, uint32_t now);
	void BroadcastTerritory();
	void SendTerritory(const std::vector<unsigned long long>& hs);
	void FlushCaptureState(uint32_t now, bool force);
	void SendCaptureStates(const std::vector<unsigned long long>& hs, const std::vector<int>& regions);
	void SendWarPoints(GamePlayer* p);
	void SendTeamCount(const std::vector<unsigned long long>& hs);
	void UpdateTeamCount(uint32_t now);
	bool InWarResult() const { return m_warState != 0; }

	// v8 파티 (BattleWar.cpp, 18.9)
	struct RoomParty
	{
		uint32_t id;
		uint32_t leader;
		std::vector<uint32_t> members;      // 들어온 순서
	};
	struct PartyInvite
	{
		uint32_t inviter, target, partyId;
		uint32_t expireAt;
	};
	void HandlePartyCreate(GamePlayer* p, uint32_t now);
	void HandlePartyInvite(GamePlayer* p, uint32_t targetId, uint32_t now);
	void HandlePartyReply(GamePlayer* p, uint32_t inviterId, uint8_t accept, uint32_t now);
	void HandlePartyLeave(GamePlayer* p, uint32_t now);
	void HandlePartyKick(GamePlayer* p, uint32_t targetId, uint32_t now);
	uint32_t CreateRoomParty(GamePlayer* leader, uint32_t now);      // 디렉터리 생성 + 확정 + 방 파티 등록
	void JoinRoomParty(GamePlayer* p, uint32_t partyId);             // 디렉터리 확정은 호출자가 끝낸 상태
	void RemoveFromParty(GamePlayer* p, uint32_t now, bool kicked);
	RoomParty* FindParty(uint32_t id);
	void SendPartyInfo(RoomParty& party);
	void SendPartyInfoTo(GamePlayer* p, RoomParty* party);
	void SendPartyResult(GamePlayer* p, uint8_t code);
	void UpdateParties(uint32_t now);
	// 0 = 통과, >0 = 위반(ViolationKind, 부정 카운트), <0 = 정상 플레이에서도 생기는 거부(세지 않음)
	int ValidateHit(GamePlayer* shooter, uint32_t shotSeq, uint8_t pellet, uint32_t targetId,
	                float hx, float hz, uint32_t now, GamePlayer** outTarget, const WeaponDef** outWeapon);
	int ValidateCoverHit(GamePlayer* shooter, uint32_t shotSeq, uint8_t pellet, int coverId,
	                     float hx, float hz, uint32_t now, const WeaponDef** outWeapon);

	// 파괴 가능 엄폐물 (game-spec 3.6)
	void DamageCover(int coverId, uint16_t damage, uint32_t now);
	void UpdateCovers(uint32_t now);
	void SendCoverStates(const std::vector<unsigned long long>& hs, const std::vector<uint16_t>& ids);
	bool CoverOccupied(int coverId) const;

	// 게임 규칙
	void ChooseTestSpawn(float& outX, float& outZ);     // 테스트 모드: 지정 섹터 안 무작위 위치
	void ChangeSector(GamePlayer* p, int nsx, int nsy);
	void ApplyDamage(GamePlayer* shooter, GamePlayer* victim, uint32_t shotSeq, uint16_t damage, uint32_t now, uint16_t bonus = 0);     // bonus = 방탄복에 줄지 않는 추가 피해
	void Kill(GamePlayer* victim, GamePlayer* killer, uint32_t now);
	// v9 빈사 (19.15)
	void Down(GamePlayer* victim, GamePlayer* attacker, uint32_t now);
	void HandleRevive(GamePlayer* p, uint32_t targetId, uint8_t begin, uint32_t now);
	void CancelRevivingBy(GamePlayer* p, uint32_t now);
	void Revive(GamePlayer* t, GamePlayer* reviver, uint32_t now);
	void BroadcastRevive(GamePlayer* target, uint32_t reviverId, uint8_t state);
	void Kick(GamePlayer* p, uint8_t reason, uint32_t now);
	void ScheduleDisconnect(GamePlayer* p, uint32_t at);
	void RemoveFromWorld(GamePlayer* p);
	void UpdateRanking(bool force);
	void ComputeTop3(std::vector<RankEntry>& out) const;
	void CountCheat(GamePlayer* p, uint32_t now, uint8_t kind);
	void CountMoveViolation(GamePlayer* p, uint32_t now, uint8_t kind);
	void LogKickDetail(GamePlayer* p, uint8_t reason);
	void UpdateOnlineCount(uint32_t now);

	// v6 아이템·컨테이너
	void CancelBandage(GamePlayer* p) { p->usingBandage = false; p->bandageUntil = 0; }
	void SendInventory(GamePlayer* p);
	void SendHp(GamePlayer* p);                                     // 3x3
	float FireTokenCap(int intervalMs) const;
	void CreateBag(GamePlayer* victim, uint32_t now);
	bool PickAirdropPos(const std::vector<std::pair<int, int>>& taken, float& x, float& z, int& groupAlive);
	void CreateAirdrop(float x, float z, int groupAlive);
	void PlanAirdrops(std::vector<std::pair<float, float>>& out, std::vector<int>& groupAlive);
	void AirdropRound(uint32_t now);         // 예고 없이 즉시 (빈 방 첫 입장)
	void ForecastAirdrops(uint32_t now);     // 투하 예정 위치 결정 + 방 전체 공개
	void SendForecast(const std::vector<unsigned long long>& hs);
	int AirdropCap() const;
	void RemoveContainer(uint32_t id);
	void SendContents(GamePlayer* to, const Container& c);
	void BroadcastContents(const Container& c);
	void SendAirdrop(const std::vector<unsigned long long>& hs, const Container& c, bool isNew);
	void CollectBagsInView(int sx, int sy, std::vector<uint32_t>& out) const;
	void SendContainerCreate(GamePlayer* to, const std::vector<uint32_t>& ids);
	void SendContainerDelete(GamePlayer* to, const std::vector<uint32_t>& ids);
	void AllHandles(std::vector<unsigned long long>& out) const;
	void UpdateContainers(uint32_t now);

	// 송신
	void SendTo(GamePlayer* p, Packet* netPacket);                 // Packet::NetAlloc() 패킷, 소유권 이전
	void Multicast(const std::vector<unsigned long long>& handles, Packet* packet);   // Packet::Alloc() 패킷, 호출 후 Free
	void CollectView(GamePlayer* center, GamePlayer* exclude, std::vector<GamePlayer*>& out) const;
	void CollectViewOfSector(int sx, int sy, std::vector<unsigned long long>& out) const;   // 관전자 포함
	// 섹터 (sx,sy) 시야의 방송 대상: 플레이어 + 관전자 (exclude 제외)
	void CollectRecipients(int sx, int sy, GamePlayer* exclude, std::vector<unsigned long long>& out) const;
	void Handles(const std::vector<GamePlayer*>& players, std::vector<unsigned long long>& out) const;
	void WriteCreateEntry(Packet* pkt, GamePlayer* p, uint8_t flags = 0) const;
	void SendCreateList(GamePlayer* to, const std::vector<GamePlayer*>& list);
	void SendDeleteList(GamePlayer* to, const std::vector<GamePlayer*>& list);
	Packet* BuildCreateOne(GamePlayer* p, uint8_t flags = 0) const;        // Alloc
	Packet* BuildDeleteOne(GamePlayer* p) const;        // Alloc
	Packet* BuildRanking(const std::vector<RankEntry>& top) const;   // Alloc
	void SendEnterSequence(GamePlayer* p);

	GamePlayer* FindById(uint32_t id) const;

	const int m_roomNo;
	const GameConfig& m_cfg;
	const WeaponTable& m_weapons;
	const ObstacleMap& m_obstacles;
	ObstacleMap::HeightParams m_hp;     // v13 (game-spec 24장), OnBegin에서 설정값으로

	std::atomic<int> m_reserved{ 0 };
	std::atomic<unsigned long long> m_dummyCtl{ 0 };
	std::atomic<int> m_teamReserved[2]{ {0}, {0} };        // 진영별 예약(사람 + 더미)
	std::atomic<int> m_teamHumanReserved[2]{ {0}, {0} };   // 진영별 예약(사람)

	// v8 진영전 상태
	War::TerritoryMap m_terr;
	bool m_conn[2][War::REGIONS] = {};          // 진영별 연결 영토
	float m_downedDecay = 6.0f;                 // 실제 빈사 감소량 (빈사 지속이 respawn_ms를 넘지 않게, 19.15)
	float m_progress[War::REGIONS] = {};        // 0~100, m_progTeam 쪽으로 차오름
	uint8_t m_progTeam[War::REGIONS] = {};      // 게이지 진영: 소유 구역 = 상대 진영, 중립 = 먼저 올린 진영 (NO_TEAM = 없음)
	uint8_t m_holdA[War::REGIONS] = {}, m_holdD[War::REGIONS] = {};   // 이번 틱 공격·수비 참여 인원
	uint32_t m_isolateFlipAt[War::REGIONS] = {};    // 고립 → 넘어가는 시각 (0 = 고립 아님)
	uint32_t m_lastEnemyProgress[War::REGIONS] = {};    // 상대가 게이지를 마지막으로 올린 시각
	bool m_everEnemyProgress[War::REGIONS] = {};
	std::vector<uint32_t> m_capParticipants[War::REGIONS];
	struct CaptureSent { uint8_t progress, holders, flags; uint32_t iso, unblock; };
	CaptureSent m_capSent[War::REGIONS] = {};
	uint32_t m_lastCaptureFlush = 0;
	bool m_terrDirty = false;
	uint8_t m_warState = 0;                     // 0 진행, 1 결과
	uint8_t m_winner = War::NO_TEAM;
	uint32_t m_warStateEnd = 0;
	uint32_t m_warStart = 0;
	uint32_t m_warId = 1;
	int m_teamCount[2] = { 0, 0 };              // 방 안 진영 인원 (사람 + 더미)
	int m_sentTeamCount[2] = { -1, -1 };
	uint32_t m_lastTeamCountSend = 0;
	uint32_t m_lastPartyPos = 0;
	uint32_t m_lastPartyExpire = 0;
	std::unordered_map<uint32_t, RoomParty> m_parties;
	std::vector<PartyInvite> m_invites;
	std::atomic<int> m_playerCount{ 0 };

	std::unordered_map<unsigned long long, GamePlayer*> m_players;     // sessionHandle → player
	std::unordered_map<uint32_t, GamePlayer*> m_byId;
	SectorMap m_sectors;
	uint32_t m_nextPlayerId = 1;
	std::mt19937 m_rng;

	std::unordered_map<uint32_t, Container> m_containers;
	std::vector<std::vector<uint32_t>> m_bagCells;     // 섹터별 가방 id (시야 계산)
	uint32_t m_nextContainerId = 1;
	uint32_t m_nextAirdropAt = 0;           // 다음 투하 시각
	bool m_airdropActive = false;
	bool m_forecastActive = false;          // 다음 투하 위치가 정해져 공개됨
	std::vector<std::pair<float, float>> m_forecastPos;
	std::vector<int> m_forecastAlive;

	// 파괴 가능 엄폐물 상태 (id별)
	std::vector<uint8_t> m_coverHp;
	std::vector<uint8_t> m_coverDestroyed;
	std::vector<uint32_t> m_coverDestroyedAt;
	std::vector<uint16_t> m_destroyedCovers;    // 파괴된 id 목록 (재생 검사·입장 동기화)
	uint32_t m_lastCoverCheck = 0;
	uint32_t m_lastContainerCheck = 0;

	std::vector<PendingDisconnect> m_pending;
	std::vector<RankEntry> m_lastTop;
	static std::atomic<int> s_online;
	int m_lastSentOnline = -1;
	uint32_t m_lastOnlineSend = 0;
	uint32_t m_lastSecondTick = 0;
	uint32_t m_lastUpdateTime = 0;

	// 재사용 스크래치 버퍼
	std::vector<GamePlayer*> m_tmpPlayers;
	std::vector<GamePlayer*> m_tmpPlayers2;
	std::vector<unsigned long long> m_tmpHandles;
};
