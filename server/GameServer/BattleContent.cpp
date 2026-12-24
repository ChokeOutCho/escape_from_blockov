#include "BattleContent.h"
#include <cmath>
#include <algorithm>

namespace
{
	const float PI = 3.14159265358979f;
	const int MOVE_VIOLATION_WINDOW_MS = 5000;
	const int MOVE_VIOLATION_LIMIT = 10;
	const int CHEAT_WINDOW_MS = 10000;
	const int CHEAT_LIMIT = 20;
	const int HISTORY_REFILL_MS = 200;
	const float FIRE_TOKEN_CAP = 3.0f;
	const float FIRE_ORIGIN_TOLERANCE = 3.0f;
	const int FUTURE_VIEWTIME_TOLERANCE_MS = 50;
	const int SEND_TIME_MAX_LAG_MS = 300;      // v12 (23장): 클라 송신 시각은 서버 시각 기준 최대 300ms 과거까지 인정
	const int SEND_TIME_GARBAGE_MS = 2000;     // 이보다 어긋나면 쓰레기 값으로 보고 서버 수신 시각을 쓴다
	const int ONLINE_BROADCAST_MIN_MS = 200;   // 접속 인원 방송 최소 간격 (대량 접속 시 병합)

	bool Finite(float v) { return std::isfinite(v); }
	float Clampf(float v, float lo, float hi) { return v < lo ? lo : (v > hi ? hi : v); }
	// v12: 클라가 보낸 시각(EstServerNow) 검증 → [now - 300, now], 직전 이력 시각보다 뒤 (보간·되감기 순서 보장)
	uint32_t ValidateSendTime(uint32_t sendTime, uint32_t now, const GamePlayer* p)
	{
		int32_t lag = (int32_t)(now - sendTime);
		uint32_t t = now;
		if (lag >= 0 && lag <= SEND_TIME_GARBAGE_MS) t = lag > SEND_TIME_MAX_LAG_MS ? now - (uint32_t)SEND_TIME_MAX_LAG_MS : sendTime;
		if (p->history.Count() > 0 && (int32_t)(t - p->history.LastTime()) <= 0) t = p->history.LastTime() + 1;
		return t;
	}

	// 정지 중 이력 보충: 마지막 이력·마지막 이동 수신 모두 200ms 넘게 지났을 때만 (v12: 이동 중에는 클라 시간축 이력 사이에 서버 시각을 끼우지 않는다)
	bool NeedHistoryRefill(const GamePlayer* p, uint32_t now)
	{
		return (int32_t)(now - p->history.LastTime()) > HISTORY_REFILL_MS && (int32_t)(now - p->lastMoveRecvAt) > HISTORY_REFILL_MS;
	}

	float NormalizeAngle(float deg)
	{
		float a = fmodf(deg, 360.0f);
		if (a < 0) a += 360.0f;
		return a;
	}
}

std::atomic<int> BattleContent::s_online{ 0 };
std::atomic<unsigned long long> BattleContent::s_dummyHub{ 0 };

BattleContent::BattleContent(int roomNo, const GameConfig& cfg, const WeaponTable& weapons, const ObstacleMap& obstacles, bool battleRoyale)
	: NetLib_Content(cfg.battleTickMs), m_br(battleRoyale), m_roomNo(roomNo), m_cfg(cfg), m_weapons(weapons), m_obstacles(obstacles),
	  m_rng((unsigned)(roomNo * 7919 + timeGetTime())),
	  m_bagCells(MapConst::SectorCells)
{
	m_groundCells.resize(MapConst::SectorCells);     // v17 (33장)
	const auto& covers = m_obstacles.Covers();
	m_coverHp.resize(covers.size());
	m_coverDestroyed.assign(covers.size(), 0);
	m_coverDestroyedAt.assign(covers.size(), 0);
	for (size_t i = 0; i < covers.size(); i++) m_coverHp[i] = covers[i].maxHp;
}

BattleContent::~BattleContent()
{
	for (auto& kv : m_players) delete kv.second;
}

BattleContent::ReserveResult BattleContent::TryReserve(uint8_t team, bool isDummy)
{
	team = team ? 1 : 0;
	if (m_br)
	{
		// v14 생존전 (26.1): 대기실일 때만, 정원 br_capacity. 진영 한도 없음 (예약 수는 Unreserve와 맞추려고 진영 0에 센다)
		if (m_brPhaseShared.load() != BR_PHASE_LOBBY) return RESERVE_MATCH_RUNNING;
		if (m_reserved.fetch_add(1) >= m_cfg.brCapacity) { m_reserved.fetch_sub(1); return RESERVE_ROOM_FULL; }
		m_teamReserved[team].fetch_add(1);
		if (!isDummy) m_teamHumanReserved[team].fetch_add(1);
		return RESERVE_OK;
	}
	int prev = m_reserved.fetch_add(1);
	if (prev >= m_cfg.roomCapacity)
	{
		m_reserved.fetch_sub(1);
		return RESERVE_ROOM_FULL;
	}
	// 진영 한도 (18.10): 전체 team_hard_max, 사람은 team_human_max
	if (m_teamReserved[team].fetch_add(1) >= m_cfg.teamHardMax)
	{
		m_teamReserved[team].fetch_sub(1);
		m_reserved.fetch_sub(1);
		return RESERVE_TEAM_LOCKED;
	}
	if (!isDummy && m_teamHumanReserved[team].fetch_add(1) >= m_cfg.teamHumanMax)
	{
		m_teamHumanReserved[team].fetch_sub(1);
		m_teamReserved[team].fetch_sub(1);
		m_reserved.fetch_sub(1);
		return RESERVE_TEAM_LOCKED;
	}
	return RESERVE_OK;
}

void BattleContent::Unreserve(uint8_t team, bool isDummy)
{
	team = team ? 1 : 0;
	m_reserved.fetch_sub(1);
	m_teamReserved[team].fetch_sub(1);
	if (!isDummy) m_teamHumanReserved[team].fetch_sub(1);
}

void BattleContent::OnBegin()
{
	m_lastUpdateTime = GetServerTimeMs();
	m_lastSecondTick = m_lastUpdateTime;
	m_lastContainerCheck = m_lastUpdateTime;
	m_lastCoverCheck = m_lastUpdateTime;
	m_airdropActive = false;    // 빈 방에 첫 플레이어가 들어오면 시작 (6.4)
	m_hp.jumpVelocity = m_cfg.jumpVelocity;
	m_hp.gravity = m_cfg.gravity;
	m_hp.stepHeight = m_cfg.stepHeight;
	m_forecastActive = false;
	ResetTerritory(m_lastUpdateTime);
	// 빈사 지속(downed_hp / 감소량)은 부활 타이머보다 길 수 없다 (19.15)
	m_downedDecay = std::max(0.01f, m_cfg.downedDecayPerSec);
	if (m_br) BrBegin();
	if (m_cfg.respawnMs > 0 && m_cfg.downedHp / m_downedDecay * 1000.0f > (float)m_cfg.respawnMs)
		m_downedDecay = m_cfg.downedHp * 1000.0f / (float)m_cfg.respawnMs;
	GameLog("[room %d] begin (tick %dms, capacity %d, team %d/%d human/%d hard)", m_roomNo, m_cfg.battleTickMs, m_cfg.roomCapacity,
		m_cfg.teamCapacity, m_cfg.teamHumanMax, m_cfg.teamHardMax);
}

////////////////////////////////////////////////////////////////////////
// 입장
////////////////////////////////////////////////////////////////////////
void BattleContent::OnEnter(unsigned long long sessionHandle, void* completionKey)
{
	GamePlayer* p = (GamePlayer*)completionKey;
	uint32_t now = GetServerTimeMs();
	if (p == nullptr || p->sessionHandle != sessionHandle)
	{
		// 비정상. 예약은 EntryContent가 잡아둔 것이므로 여기서 해제
		if (p) Unreserve(p->team, p->isDummy);
		else m_reserved.fetch_sub(1);
		m_server->Disconnect(sessionHandle);
		return;
	}

	p->playerId = m_nextPlayerId++;
	if (m_nextPlayerId == 0) m_nextPlayerId = 1;
	p->state = PlayerState::Alive;
	p->maxHp = (uint16_t)m_cfg.maxHp;
	p->hp = p->maxHp;
	p->weaponId = (uint8_t)m_cfg.defaultWeaponId;
	p->enterTime = now;
	p->lastRecv = now;
	p->scoreReachedTick = now;
	p->moveBudget = m_cfg.moveSpeed;    // 시작 시 1초치
	p->fireTokens = FIRE_TOKEN_CAP;
	p->slotReadyAt[0] = p->slotReadyAt[1] = p->slotReadyAt[2] = now;
	GiveSpawnLoadout(p);      // v16 (29장): 장비·인벤토리 초기화 + 붕대·수류탄·start_items
	RefillAmmo(p);
	p->spinning = false;
	p->militiaStart = 0;
	p->inBaseCol = false;
	p->damageDealt = 0;
	p->capContrib = 0;
	p->rolling = p->rollCheckPending = false;
	p->rollUntil = now;
	p->stamina = m_cfg.staminaMax;
	p->exhausted = p->sprinting = false;
	p->lastMoveSpeed = 0;
	CancelBandage(p);
	p->lastMovedTime = now;
	p->openContainerId = 0;
	p->captureRegion = -1;
	p->spawnPointId = SPAWN_POINT_BASE;
	uint8_t spawnId = SPAWN_POINT_BASE;
	ChooseSpawnFor(p, now, true, p->x, p->z, spawnId);    // 입장 = 본진 거점 (18.4), 생존전은 대기실
	if (m_br) BrLoadout(p, now);
	p->vx = p->vz = 0;
	p->aim = 0;
	p->RecordHistory(now);

	m_players[sessionHandle] = p;
	m_byId[p->playerId] = p;
	m_playerCount.store((int)m_players.size());
	m_teamCount[p->team]++;
	if (p->isDummy && m_dummyCtl.load() == 0) m_dummyCtl.store(sessionHandle);
	s_online.fetch_add(1);
	// v14 생존전: 판이 이미 시작됐으면(예약 직후 시작된 경우) 관전자로
	const bool brLate = m_br && m_brPhase != BR_PHASE_LOBBY;
	if (brLate)
	{
		p->state = PlayerState::Dead;
		p->brStage = BR_STAGE_OUT;
		p->deathSx = MapConst::ToSectorX(p->x); p->deathSy = MapConst::ToSectorZ(p->z);
		m_sectors.AddObserver(p, p->deathSx, p->deathSy);
	}
	else m_sectors.Add(p, MapConst::ToSectorX(p->x), MapConst::ToSectorZ(p->z));

	// 파티 (18.9): EntryContent가 디렉터리 자리를 예약해 두었으면 확정
	if (p->pendingPartyId)
	{
		uint32_t pid = p->pendingPartyId;
		p->pendingPartyId = 0;
		PartyDirectory::Instance().Confirm(pid);
		JoinRoomParty(p, pid);
	}

	SendEnterSequence(p);
	if (m_br) BrOnEnter(p, now);
	if (brLate) return;

	// 빈 방에 첫 플레이어 → 에어드랍 즉시 1회차(예고 없음) + 주기 타이머 시작 (6.4)
	if (!m_br && m_players.size() == 1 && m_cfg.airdropIntervalMs > 0)
	{
		m_airdropActive = true;
		m_forecastActive = false;
		m_nextAirdropAt = now + (uint32_t)m_cfg.airdropIntervalMs;
		AirdropRound(now);
	}

	// 주변에 신규 1명 알림 (스폰 플래그 → 스폰 이펙트)
	std::vector<unsigned long long> hs;
	CollectRecipients(p->sectorX, p->sectorY, p, hs);
	if (!hs.empty()) Multicast(hs, BuildCreateOne(p, CREATE_FLAG_SPAWN));
	if (p->partyId) { RoomParty* party = FindParty(p->partyId); if (party) SendPartyInfo(*party); }
}

void BattleContent::SendEnterSequence(GamePlayer* p)
{
	// 1) PT_SC_ENTER_GAME
	Packet* pkt = Packet::NetAlloc();
	W16(pkt, PT_SC_ENTER_GAME);
	W8(pkt, ENTER_OK);
	W32(pkt, p->playerId);
	W8(pkt, (uint8_t)m_roomNo);
	WF(pkt, p->x); WF(pkt, p->z);
	W16(pkt, p->hp); W16(pkt, p->maxHp);
	WF(pkt, m_cfg.moveSpeed);
	WF(pkt, m_cfg.characterRadius);
	W8(pkt, p->weaponId);
	W32(pkt, GetServerTimeMs());
	WName(pkt, p->name, NAME_LEN);
	W32(pkt, m_obstacles.Hash());
	WF(pkt, m_cfg.sprintMultiplier);
	W8(pkt, p->team);       // v8
	W32(pkt, m_obstacles.FloorHash());     // v13 바닥 높이 해시 (클라 floor 데이터 확인용)
	W8(pkt, m_br ? GAME_MODE_BR : GAME_MODE_WAR);     // v14
	SendTo(p, pkt);

	// 1-1) PT_SC_PLAYER_COUNT (현재 서버 전체 인원, 이후 변경은 UpdateOnlineCount가 방송)
	Packet* cnt = Packet::NetAlloc();
	W16(cnt, PT_SC_PLAYER_COUNT);
	W32(cnt, (uint32_t)s_online.load());
	SendTo(p, cnt);
	std::vector<unsigned long long> self{ p->sessionHandle };
	if (!m_br) SendTeamCount(self);     // v8 (생존전 방은 진영 정보를 보내지 않는다)

	// 2) PT_SC_WEAPON_DEFS (16개 단위)
	const auto& defs = m_weapons.All();
	for (size_t start = 0; start < defs.size(); start += MAX_WEAPON_DEFS_PER_PACKET)
	{
		size_t n = std::min(defs.size() - start, (size_t)MAX_WEAPON_DEFS_PER_PACKET);
		Packet* w = Packet::NetAlloc();
		W16(w, PT_SC_WEAPON_DEFS);
		W8(w, (uint8_t)n);
		for (size_t i = start; i < start + n; i++)
		{
			const WeaponDef& d = defs[i];
			W8(w, d.id); W16(w, d.damage); WF(w, d.range); WF(w, d.projectileSpeed);
			W16(w, d.fireIntervalMs); WF(w, d.projectileRadius); W16(w, d.magazineSize);
			W16(w, d.reloadMs); WF(w, d.spreadDeg); W8(w, d.pellets); W8(w, d.pierce);
			WF(w, d.jitterDeg); W16(w, d.durability); W8(w, d.slot);   // v6 (36B, v10 무기표는 내구도 0)
			W8(w, (uint8_t)(d.kind | (d.cls << 4))); W8(w, (uint8_t)std::min(255.0f, d.blastRadius * 10.0f + 0.5f));     // v13: 예약 2B → kind, 폭발 반경(0.1m) (25장)
			WF(w, d.moveMult); W16(w, d.spinUpMs);                               // v10 (42B)
		}
		SendTo(p, w);
	}

	// 2-1) v16 PT_SC_ITEM_DEFS, PT_SC_INVENTORY, PT_SC_SMOKE (진행 중인 연막)
	SendItemDefs(p);
	SendInventory(p);
	for (const auto& s : m_smokes) SendSmoke(self, s);

	// 2-2) v8: PT_SC_TERRITORY, PT_SC_WAR_POINTS(깃발·부활 거점), PT_SC_CAPTURE_STATE(기본값이 아닌 구역). v14 생존전 방은 없음
	if (!m_br)
	{
		SendTerritory(self);
		SendWarPoints(p);
		std::vector<int> regs;
		for (int r = 0; r < War::REGIONS; r++)
		{
			const CaptureSent& c = m_capSent[r];
			if (c.progress || c.holders || c.flags || c.iso || c.unblock) regs.push_back(r);
		}
		SendCaptureStates(self, regs);
	}

	// 3) PT_SC_CREATE_CHARACTERS (시야 내 기존 플레이어)
	std::vector<GamePlayer*> view;
	CollectView(p, p, view);
	SendCreateList(p, view);

	// 3-1) PT_SC_CONTAINER_CREATE (시야 안 가방), PT_SC_AIRDROP (기존 에어드랍, IsNew=0)
	std::vector<uint32_t> bags;
	CollectBagsInView(p->sectorX, p->sectorY, bags);
	SendContainerCreate(p, bags);
	SendGroundDiff(p, -1, -1, p->sectorX >= 0 ? p->sectorX : p->obsX, p->sectorX >= 0 ? p->sectorY : p->obsY);     // v17 바닥 아이템 (33장)
	for (auto& kv : m_containers)
		if (kv.second.type == CONTAINER_AIRDROP) SendAirdrop(self, kv.second, false);
	// 3-2) PT_SC_AIRDROP_FORECAST (예고 중이면), PT_SC_COVER_STATE (파괴된 엄폐물 전부)
	if (m_forecastActive) SendForecast(self);
	SendCoverStates(self, m_destroyedCovers);

	// 4) PT_SC_RANKING_TOP3 (현재 상태)
	std::vector<RankEntry> top;
	ComputeTop3(top);
	Packet* rk = BuildRanking(top);
	std::vector<unsigned long long> me{ p->sessionHandle };
	Multicast(me, rk);
}

void BattleContent::ChooseTestSpawn(float& outX, float& outZ)
{
	// 테스트 모드: 지정 섹터(기본 0,0) 안 무작위 위치
	const float S = (float)MapConst::SectorSize;
	int sx = std::clamp(m_cfg.testSpawnSectorX, 0, MapConst::SectorCountX - 1);
	int sy = std::clamp(m_cfg.testSpawnSectorY, 0, MapConst::SectorCountY - 1);
	const float margin = m_cfg.characterRadius + 4.0f;
	const bool worldCenter = m_cfg.testSpawnX >= 0 && m_cfg.testSpawnZ >= 0;     // v16: 월드 좌표 중심
	const float cx = worldCenter ? m_cfg.testSpawnX : (sx + 0.5f) * S, cz = worldCenter ? m_cfg.testSpawnZ : (sy + 0.5f) * S;
	if (m_cfg.testSpawnRadius >= 0 || worldCenter)
	{
		// 섹터 중심에서 반경 test_spawn_radius 안 (0 = 정확히 중심)
		const float R = (float)std::max(0, m_cfg.testSpawnRadius);
		std::uniform_real_distribution<float> ang(0, 2 * PI), rad(0.0f, std::max(0.001f, R));
		float a = ang(m_rng), d = R > 0 ? sqrtf(rad(m_rng) / R) * R : 0.0f;
		outX = Clampf(cx + cosf(a) * d, MapConst::MinPos, MapConst::MaxPosX);
		outZ = Clampf(cz + sinf(a) * d, MapConst::MinPos, MapConst::MaxPosZ);
	}
	else
	{
		std::uniform_real_distribution<float> ux(sx * S + margin, (sx + 1) * S - margin), uz(sy * S + margin, (sy + 1) * S - margin);
		outX = Clampf(ux(m_rng), MapConst::MinPos, MapConst::MaxPosX);
		outZ = Clampf(uz(m_rng), MapConst::MinPos, MapConst::MaxPosZ);
	}
	if (!m_obstacles.FindFree(outX, outZ, m_cfg.characterRadius + 0.5f, 48.0f))
		GameLog("[room %d] no free test spawn position near (%.1f, %.1f)", m_roomNo, outX, outZ);
}

////////////////////////////////////////////////////////////////////////
// 수신
////////////////////////////////////////////////////////////////////////
void BattleContent::OnRecv(unsigned long long sessionHandle, char* payload, int payloadLen)
{
	auto it = m_players.find(sessionHandle);
	if (it == m_players.end()) return;
	GamePlayer* p = it->second;
	uint32_t now = GetServerTimeMs();
	p->lastRecv = now;

	if (payloadLen < 2) { Kick(p, KICK_INVALID_PACKET, now); return; }
	PayloadReader r(payload, payloadLen);
	uint16_t type = r.U16();

	switch (type)
	{
	case PT_CS_PING:
	{
		if (payloadLen != LEN_CS_PING) { Kick(p, KICK_INVALID_PACKET, now); return; }
		uint32_t clientTime = r.U32();
		Packet* pkt = Packet::NetAlloc();
		W16(pkt, PT_SC_PONG);
		W32(pkt, clientTime);
		W32(pkt, GetServerTimeMs());
		SendTo(p, pkt);
		return;
	}
	case PT_CS_HEARTBEAT:
		if (payloadLen != LEN_CS_HEARTBEAT) Kick(p, KICK_INVALID_PACKET, now);
		return;
	default:
		break;
	}

	// 길이 검사 (18.12: 알 수 없는 타입·길이 불일치는 상태와 관계없이 킥)
	int expect = ExpectedLen(type);
	if (expect == -2) { Kick(p, KICK_INVALID_PACKET, now); return; }
	if (expect >= 0 && payloadLen != expect) { Kick(p, KICK_INVALID_PACKET, now); return; }
	if (p->disconnecting) return;

	// 상태와 관계없이 받는 패킷 (사망 중 포함): 부활 거점 선택, 관전, 파티
	switch (type)
	{
	case PT_CS_RESPAWN_SELECT:
	{
		uint8_t id = r.U8();
		p->spawnPointId = (id < m_obstacles.SpawnPoints().size()) ? id : SPAWN_POINT_BASE;
		return;
	}
	case PT_CS_SPECTATE: if (p->brStage != BR_STAGE_PLANE) HandleSpectate(p, r.U32()); return;
	case PT_CS_BR_DROP: HandleBrDrop(p, now); return;     // v14 (26.2)
	// v9 (19.12): 게임 안 파티 만들기·초대·추방은 없다 (파티는 타이틀 로비에서만). 나가기만 받는다
	case PT_CS_PARTY_CREATE:
	case PT_CS_PARTY_INVITE:
	case PT_CS_PARTY_INVITE_REPLY:
	case PT_CS_PARTY_KICK: SendPartyResult(p, PARTY_RES_NO_PERMISSION); return;
	case PT_CS_PARTY_LEAVE: HandlePartyLeave(p, now); return;
	default: break;
	}

	// 이하 게임 입력: 사망 중이면 위반으로 세지 않고 무시 (죽는 순간 오던 이동·사격 등, 18.12)
	if (p->IsDead()) return;
	// 빈사 (19.15): 기어가기(이동)만. 그 밖의 입력은 위반으로 세지 않고 무시
	if (p->IsDowned() || p->Falling())     // v14: 낙하 중도 이동만 (26.2)
	{
		if (type == PT_CS_MOVE) HandleMove(p, r, now);
		return;
	}

	switch (type)
	{
	case PT_CS_MOVE:
		HandleMove(p, r, now);
		break;
	case PT_CS_FIRE:
		HandleFire(p, r, now);
		break;
	case PT_CS_ROLL:
		HandleRoll(p, r, now);
		break;
	case PT_CS_JUMP:
		HandleJump(p, r, now);
		break;
	case PT_CS_LOB:
		HandleLob(p, r, now);
		break;
	case PT_CS_SWITCH_WEAPON:
		HandleSwitch(p, r.U8(), now);
		break;
	case PT_CS_USE_BANDAGE:
		CancelRevivingBy(p, now);
		HandleBandage(p, now);
		break;
	case PT_CS_USE_ITEM: { uint8_t id = r.U8(); CancelRevivingBy(p, now); HandleUseItem(p, id, now); break; }     // v17
	case PT_CS_PICKUP: HandlePickup(p, r.U32(), now); break;
	case PT_CS_OPEN_CONTAINER:
		HandleOpen(p, r.U32(), now);
		break;
	case PT_CS_TAKE_ITEM:
	{
		uint32_t id = r.U32();
		HandleTake(p, id, r.U8(), now);
		break;
	}
	case PT_CS_CAPTURE:
	{
		uint8_t begin = r.U8();
		HandleCapture(p, begin, r.U8(), now);
		break;
	}
	case PT_CS_REVIVE:
	{
		uint32_t target = r.U32();
		HandleRevive(p, target, r.U8(), now);
		break;
	}
	case PT_CS_RELOAD: HandleReload(p, r.U8(), now); break;
	case PT_CS_SPIN: HandleSpin(p, r.U8(), now); break;
	case PT_CS_TAKE_RACK: HandleTakeRack(p, r.U8(), now); break;
	case PT_CS_ITEM_MOVE:
	{
		uint8_t from = r.U8(), to = r.U8(), cnt = r.U8();
		HandleItemMove(p, from, to, cnt, r.U32(), now);
		break;
	}
	case PT_CS_HIT_REPORT:
	{
		if (payloadLen < LEN_CS_HIT_REPORT_HEAD) { Kick(p, KICK_INVALID_PACKET, now); return; }
		int count = r.U8();
		if (count < 1 || count > MAX_HIT_ITEMS || payloadLen != LEN_CS_HIT_REPORT_HEAD + LEN_HIT_ITEM * count)
		{
			Kick(p, KICK_INVALID_PACKET, now);
			return;
		}
		HandleHitReport(p, r, count, now);
		break;
	}
	default:
		Kick(p, KICK_INVALID_PACKET, now);
		break;
	}
}

int BattleContent::ExpectedLen(uint16_t type)
{
	switch (type)
	{
	case PT_CS_MOVE: return LEN_CS_MOVE;
	case PT_CS_FIRE: return LEN_CS_FIRE;
	case PT_CS_HIT_REPORT: return -1;
	case PT_CS_ROLL: return LEN_CS_ROLL;
	case PT_CS_SWITCH_WEAPON: return LEN_CS_SWITCH_WEAPON;
	case PT_CS_USE_BANDAGE: return LEN_CS_USE_BANDAGE;
	case PT_CS_OPEN_CONTAINER: return LEN_CS_OPEN_CONTAINER;
	case PT_CS_TAKE_ITEM: return LEN_CS_TAKE_ITEM;
	case PT_CS_CAPTURE: return LEN_CS_CAPTURE;
	case PT_CS_RESPAWN_SELECT: return LEN_CS_RESPAWN_SELECT;
	case PT_CS_SPECTATE: return LEN_CS_SPECTATE;
	case PT_CS_PARTY_CREATE: return LEN_CS_PARTY_CREATE;
	case PT_CS_PARTY_INVITE: return LEN_CS_PARTY_INVITE;
	case PT_CS_PARTY_INVITE_REPLY: return LEN_CS_PARTY_INVITE_REPLY;
	case PT_CS_PARTY_LEAVE: return LEN_CS_PARTY_LEAVE;
	case PT_CS_PARTY_KICK: return LEN_CS_PARTY_KICK;
	case PT_CS_REVIVE: return LEN_CS_REVIVE;
	case PT_CS_RELOAD: return LEN_CS_RELOAD;
	case PT_CS_SPIN: return LEN_CS_SPIN;
	case PT_CS_TAKE_RACK: return LEN_CS_TAKE_RACK;
	case PT_CS_JUMP: return LEN_CS_JUMP;
	case PT_CS_LOB: return LEN_CS_LOB;
	case PT_CS_BR_DROP: return LEN_CS_BR_DROP;
	case PT_CS_ITEM_MOVE: return LEN_CS_ITEM_MOVE;
	case PT_CS_PICKUP: return LEN_CS_PICKUP;
	case PT_CS_USE_ITEM: return LEN_CS_USE_ITEM;
	default: return -2;
	}
}

void BattleContent::HandleMove(GamePlayer* p, PayloadReader& r, uint32_t now)
{
	float px = r.F(), pz = r.F(), vx = r.F(), vz = r.F(), aim = r.F();
	uint16_t seq = r.U16();
	uint32_t sendTime = r.U32();
	if (p->Falling()) { HandleFallMove(p, px, pz, vx, vz, aim, seq, sendTime, now); return; }     // v14 (26.2)

	// 구르는 동안의 이동은 무시 (4.2). 구르기 끝 무렵(100ms 이내)에 도착한 이동은 도착 편차로 보고 받는다
	if (p->rolling)
	{
		if (TimeDiff(now, p->rollUntil) < -100) return;
		p->rolling = false;
	}
	// 구르기 후 첫 이동: 클라 도착점이 서버 계산과 1m 넘게 다르면 보정 (위반으로 세지 않음).
	// 구르기 직후의 이동이 패킷 뭉침으로 구르는 중에 도착해 무시되었을 수 있으므로, 구르기 종료 후 경과 시간만큼 이동 거리를 더 허용
	if (p->rollCheckPending)
	{
		p->rollCheckPending = false;
		if (Finite(px) && Finite(pz))
		{
			float ex = px - p->x, ez = pz - p->z;
			float allow = 1.0f + m_cfg.moveSpeed * (1.0f + m_cfg.militiaBonus) * (float)std::max(0, TimeDiff(now, p->rollUntil)) / 1000.0f;
			if (ex * ex + ez * ez > allow * allow)
			{
				Packet* pkt = Packet::NetAlloc();
				W16(pkt, PT_SC_POSITION_CORRECT);
				WF(pkt, p->x); WF(pkt, p->z);
				W16(pkt, seq);
				SendTo(p, pkt);
				return;
			}
		}
	}

	uint8_t viol = VIOL_NONE;
	if (!(Finite(px) && Finite(pz) && Finite(vx) && Finite(vz) && Finite(aim))) viol = VIOL_MOVE_VALUE;
	float tx = px, tz = pz;
	bool clamped = false;
	if (!viol)
	{
		tx = Clampf(px, MapConst::MinPos, MapConst::MaxPosX);
		tz = Clampf(pz, MapConst::MinPos, MapConst::MaxPosZ);
		clamped = (tx != px || tz != pz);

		float speed = sqrtf(vx * vx + vz * vz);
		// v10: 달리기 없음. 무기 이동속도 배율 × 민병대 (20.3, 20.5), 빈사는 기어가기 속도
		float mult = p->IsDowned() ? 1.0f : AllowedSpeedMult(p, now);
		float maxSpeed = p->IsDowned() ? m_cfg.downedSpeed : m_cfg.moveSpeed * m_cfg.sprintMultiplier * mult * SlideTopMult(p, now);     // v17 지느러미
		if (speed > maxSpeed * 1.1f) { viol = VIOL_MOVE_SPEED; p->lastViolValue = speed; p->lastViolLimit = maxSpeed * 1.1f; }
		p->sprinting = !p->IsDowned() && speed > m_cfg.moveSpeed * mult * 1.05f;     // sprint_multiplier 1이면 달리기 없음
		p->lastMoveSpeed = speed;          // v17: 슬라이딩(30장)은 sprint_multiplier 속도까지
	}
	// 엄폐물·높이 (v13, game-spec 24.3): 경로를 0.25m 조각으로 따라가며 발 높이를 진행하고, 조각마다 중심 칸·도착 원을 검사.
	//  높이 때문에 막히면 height_tolerance만큼 높여 다시 검사 → 통과하면 위반으로 세지 않고 보정만
	const float footR = m_cfg.characterRadius - 0.1f;
	const uint32_t vt = ClientTimeOf(sendTime, now, p);
	ObstacleMap::VState vs{ p->y, p->vy, p->air };
	bool heightCorrect = false;
	if (!viol)
	{
		const float vdt = VerticalDt(p, vt);
		ObstacleMap::VState s1 = vs;
		if (m_obstacles.StepMove(s1, p->x, p->z, tx, tz, vdt, footR, m_coverDestroyed.data(), m_hp, 0))
			vs = s1;
		else
		{
			ObstacleMap::VState s2 = vs;
			if (m_obstacles.StepMove(s2, p->x, p->z, tx, tz, vdt, footR, m_coverDestroyed.data(), m_hp, m_cfg.heightTolerance))
				heightCorrect = true;
			else
				viol = VIOL_MOVE_BLOCKED;
		}
	}
	if (heightCorrect)
	{
		AdvanceVertical(p, vt);
		SendCorrect(p, seq);
		return;
	}
	if (!viol)
	{
		float dx = tx - p->x, dz = tz - p->z;
		float d = sqrtf(dx * dx + dz * dz);
		if (d > p->moveBudget + 0.5f) { viol = VIOL_MOVE_BUDGET; p->lastViolValue = d; p->lastViolLimit = p->moveBudget + 0.5f; }
		else p->moveBudget = std::max(0.0f, p->moveBudget - d);
	}

	if (viol)
	{
		AdvanceVertical(p, vt);
		SendCorrect(p, seq);
		CountMoveViolation(p, now, viol);
		return;
	}

	p->y = vs.y; p->vy = vs.vy; p->air = vs.air;
	if ((int32_t)(vt - p->vClock) > 0 || p->vClock == 0) p->vClock = vt;
	if (fabsf(tx - p->x) > 0.01f || fabsf(tz - p->z) > 0.01f || vx * vx + vz * vz > 0.01f)
		p->lastMovedTime = now;
	p->x = tx; p->z = tz;
	p->vx = clamped ? 0 : vx;
	p->vz = clamped ? 0 : vz;
	p->aim = NormalizeAngle(aim);
	const float moveSpeedNow = sqrtf(vx * vx + vz * vz);
	const uint32_t moveTime = ValidateSendTime(sendTime, now, p);    // v12: 원격 보간·되감기 기준 시각
	p->lastMoveRecvAt = now;
	p->RecordHistory(moveTime);

	int nsx = MapConst::ToSectorX(p->x), nsy = MapConst::ToSectorZ(p->z);
	if (nsx != p->sectorX || nsy != p->sectorY)
		ChangeSector(p, nsx, nsy);

	std::vector<unsigned long long> hs;
	CollectRecipients(p->sectorX, p->sectorY, p, hs);
	if (!hs.empty())
	{
		Packet* pkt = Packet::Alloc();
		W16(pkt, PT_SC_MOVE);
		W32(pkt, p->playerId);
		WF(pkt, p->x); WF(pkt, p->z); WF(pkt, p->vx); WF(pkt, p->vz); WF(pkt, p->aim);
		W32(pkt, moveTime);
		W8(pkt, EncodeY(p->y));            // v13
		Multicast(hs, pkt);
	}

	if (clamped)
	{
		Packet* pkt = Packet::NetAlloc();
		W16(pkt, PT_SC_POSITION_CORRECT);
		WF(pkt, p->x); WF(pkt, p->z);
		W16(pkt, seq);
		SendTo(p, pkt);
	}
	if (!p->IsDowned()) BellyBump(p, moveSpeedNow, now);     // v17 깃털 - 배치기 (33.5)
}

void BattleContent::HandleFire(GamePlayer* p, PayloadReader& r, uint32_t now)
{
	uint32_t shotSeq = r.U32();
	uint8_t weaponId = r.U8();
	float ox = r.F(), oz = r.F(), dx = r.F(), dz = r.F();
	uint32_t viewTime = r.U32();
	uint8_t spreadSeed = r.U8();
	int slopeRaw = (int)(int8_t)r.U8();     // v15 탄 기울기 (game-spec 27.1): tan x 100, +-60으로 자른다 (위반 아님)
	if (slopeRaw > 60) slopeRaw = 60;
	if (slopeRaw < -60) slopeRaw = -60;

	// 구르는 중 사격은 클라가 막는다. 패킷 뭉침을 감안해 명백히 이른 것만 조용히 버린다 (4.2)
	if (p->rolling && TimeDiff(p->rollUntil, now) > 150) return;
	// 전쟁 결과 표시 중에는 사격을 무시한다 (18.5)
	if (InWarResult()) return;

	const WeaponDef* w = m_weapons.Find(weaponId);
	uint8_t viol = VIOL_NONE;
	float len = 0;
	int32_t rewind = TimeDiff(now, viewTime);
	if (w == nullptr || weaponId != p->weaponId) viol = VIOL_FIRE_WEAPON;       // 장착 무기만 (5.4)
	else if (shotSeq <= p->lastShotSeq) viol = VIOL_FIRE_SEQ;
	else if (!(Finite(ox) && Finite(oz) && Finite(dx) && Finite(dz))) viol = VIOL_FIRE_VALUE;
	else
	{
		len = sqrtf(dx * dx + dz * dz);
		float ex = ox - p->x, ez = oz - p->z;
		if (len < 0.9f || len > 1.1f) viol = VIOL_FIRE_DIR;
		else if (sqrtf(ex * ex + ez * ez) > FIRE_ORIGIN_TOLERANCE) viol = VIOL_FIRE_ORIGIN;
		else if (rewind < -FUTURE_VIEWTIME_TOLERANCE_MS) viol = VIOL_FIRE_FUTURE;
		else if (p->fireTokens < 1.0f) viol = VIOL_FIRE_RATE;
	}
	if (viol)
	{
		CountCheat(p, now, viol);
		return;
	}
	// v17 슬라이딩 (game-spec 30장): 미끄러지는 중의 사격은 클라가 막는다. 마지막 이동 속도가 걷기 × 1.3을 넘는 동안(300ms 안에 받은 이동)
	//  도착한 사격은 위반으로 세지 않고 버린다 (클라는 걷기 × 1.05 이하로 느려진 뒤에만 쏜다)
	if (!p->IsDowned() && p->lastMoveSpeed > m_cfg.moveSpeed * AllowedSpeedMult(p, now) * 1.3f && TimeDiff(now, p->lastMoveRecvAt) <= 300)
	{
		p->lastShotSeq = shotSeq;
		p->ignoredHits++;
		return;
	}
	const GunStats gs = StatsOf(p, p->equipped);     // v17 악세서리 적용 수치 (33장)
	if (gs.fx & GUNFX_LOB_ONLY) { p->lastShotSeq = shotSeq; p->ignoredHits++; return; }     // 곡사포: 직사 불가 (클라가 막는다)
	// v10 탄창·예열 (20.2): 탄 없음·재장전 중·예열 덜 됨이면 위반으로 세지 않고 버리고 SC_AMMO로 보정
	{
		int si = SlotIndex(p->equipped);
		FinishReloadIfDone(p, now);
		bool spinOk = w->spinUpMs == 0 || (p->spinning && TimeDiff(now, p->spinStart) >= (int)w->spinUpMs - 150);
		if ((w->magazineSize > 0 && (p->reloading || p->ammo[si] == 0)) || !spinOk || !SlotCooldownOk(p, si, gs.intervalMs, now))
		{
			p->lastShotSeq = shotSeq;
			p->ignoredHits++;
			SendAmmo(p, p->equipped);
			return;
		}
		if (w->magazineSize > 0) p->ammo[si]--;
	}

	if (rewind > m_cfg.maxRewindMs) viewTime = now - (uint32_t)m_cfg.maxRewindMs;
	if (rewind < 0) viewTime = now;
	p->fireTokens -= 1.0f;
	p->lastShotSeq = shotSeq;
	dx /= len; dz /= len;
	CancelBandage(p);
	ReleaseCapture(p);

	// 사격하면 민병대 끝 (20.5)
	if (p->militiaStart) SetMilitia(p, 0);
	// 특수 무기 내구도 (5.4, v10 무기표는 0 = 쓰지 않음): 0이 되면 사라지고 권총으로 전환
	if (p->equipped == SLOT_SPECIAL && w->durability > 0)
	{
		if (p->specialDurability > 0) p->specialDurability--;
		if (p->specialDurability == 0)
		{
			p->specialWeaponId = 0;
			p->equipped = SLOT_PISTOL;
			p->weaponId = (uint8_t)m_cfg.defaultWeaponId;
			const WeaponDef* pw = m_weapons.Find(p->weaponId);
			if (pw) p->fireTokens = std::min(p->fireTokens, FireTokenCap(pw->fireIntervalMs));
			SendInventory(p);
		}
	}

	p->lastCombatMs = now;      // v9 무작위 관전 대상 (교전 중)
	CancelRevivingBy(p, now);
	ShotRecord& s = p->shots[shotSeq % GamePlayer::SHOT_RING];
	memset(&s, 0, sizeof(s));
	s.valid = true;
	s.seq = shotSeq;
	s.weaponId = weaponId;
	s.ox = ox; s.oz = oz; s.dx = dx; s.dz = dz;
	s.y0 = p->y + ObstacleMap::MuzzleHeight;
	s.slope = slopeRaw / 100.0f;
	s.groundStop = m_obstacles.BulletGroundStop(ox, oz, s.y0, s.slope, dx, dz, w->range);
	s.viewTime = viewTime;
	s.recvTime = now;
	s.damage = gs.damage; s.spreadDeg = gs.spreadDeg; s.fx = gs.fx; s.sticky = gs.sticky;
	if ((gs.fx & GUNFX_QUICKDRAW) && p->quickReady) s.damage = (uint16_t)lroundf(gs.damage * 1.3f);     // 총잡이 첫 발
	p->quickReady = false;

	std::vector<unsigned long long> hs;
	CollectRecipients(p->sectorX, p->sectorY, p, hs);
	if (!hs.empty())
	{
		Packet* pkt = Packet::Alloc();
		W16(pkt, PT_SC_FIRE);
		W32(pkt, p->playerId);
		W32(pkt, shotSeq);
		W8(pkt, weaponId);
		WF(pkt, ox); WF(pkt, oz); WF(pkt, dx); WF(pkt, dz);
		W8(pkt, spreadSeed);    // 사수 클라와 같은 산탄 각도 (5.3)
		W8(pkt, (uint8_t)(int8_t)slopeRaw);     // v15 탄 기울기 (연출, 27.6)
		Multicast(hs, pkt);
	}

	// v13 유탄 직사 (25.2): 벽·멀쩡한 파괴 가능 엄폐물 또는 사거리 끝에서 터진다. 그 전에 명중 보고가 오면 그 자리에서 먼저 터진다(DirectBlast)
	//  보고가 늦게 올 수 있으므로 벽 도착 시각 + 150ms에 예약
	if (w->kind == WEAPON_KIND_LAUNCHER)
	{
		float d = m_obstacles.BulletDistance(ox, oz, dx, dz, w->range, m_coverDestroyed.data());
		bool ground = s.groundStop < d;         // v15: 바닥·낮은 엄폐물에 먼저 닿으면 거기서 (27.5)
		if (ground) d = s.groundStop;
		float bd = ground ? d : (d - 0.3f > 0.0f ? d - 0.3f : 0.0f);
		float by = s.y0 + s.slope * bd;
		if (by < 0.0f) by = 0.0f;
		PendingBlast b{};
		b.at = now + (uint32_t)(d / w->projectileSpeed * 1000.0f) + 150;
		b.x = ox + dx * bd; b.z = oz + dz * bd; b.y = by;
		b.shooterId = p->playerId; b.shooterTeam = p->team; b.weaponId = weaponId; b.shotSeq = shotSeq;
		b.direct = true; b.done = false; b.ignoreCover = -1;
		b.damage = s.damage; b.radius = gs.blastRadius; b.fx = gs.fx; b.sticky = gs.sticky;
		m_blasts.push_back(b);
	}
}

void BattleContent::HandleHitReport(GamePlayer* p, PayloadReader& r, int count, uint32_t now)
{
	if (InWarResult() || BrNoCombat()) return;      // 결과 표시 중 피해 없음 (18.5), 생존전 대기실·결과 (26.1)
	for (int i = 0; i < count; i++)
	{
		uint32_t shotSeq = r.U32();
		uint8_t pellet = r.U8();
		uint32_t targetId = r.U32();
		float hx = r.F(), hz = r.F();

		if (!p->IsAlive() || p->disconnecting) return;

		const WeaponDef* w = nullptr;
		// 파괴 가능 엄폐물 피격 (game-spec 11.3)
		if (targetId & HIT_TARGET_COVER)
		{
			int coverId = (int)(targetId & 0xFFFF);
			if ((targetId & 0x7FFF0000u) != 0) coverId = -1;
			int cres = ValidateCoverHit(p, shotSeq, pellet, coverId, hx, hz, now, &w);
			if (cres != 0)
			{
				if (cres < 0) { p->ignoredHits++; continue; }
				CountCheat(p, now, (uint8_t)cres);
				if (p->disconnecting) return;
				continue;
			}
			p->FindShot(shotSeq)->coverHit[pellet] = 1;
			if (w->Explosive()) { DirectBlast(p, shotSeq, hx, hz, p->y + 1.0f, coverId, now); continue; }     // v13 유탄 직사 (25.2)
			DamageCover(coverId, p->FindShot(shotSeq)->damage, now);
			continue;
		}

		GamePlayer* target = nullptr;
		int res = ValidateHit(p, shotSeq, pellet, targetId, hx, hz, now, &target, &w);
		if (res != 0)
		{
			// 대상 사망·시야 이탈·보고 시한 초과 등 정상 플레이에서도 생기는 거부는 세지 않는다 (11.3)
			if (res < 0) { p->ignoredHits++; continue; }
			CountCheat(p, now, (uint8_t)res);
			if (p->disconnecting) return;
			continue;
		}
		ShotRecord* s = p->FindShot(shotSeq);
		s->hitTargets[pellet][s->hitCount[pellet]++] = targetId;
		if (w->Explosive()) { DirectBlast(p, shotSeq, hx, hz, target->y + 1.0f, -1, now); continue; }      // v13 유탄 직사 (25.2)
		// v17: 쏜 순간의 피해 + 기폭, 맞은 뒤 화상·끈끈이·테이저 (33장)
		const uint16_t bonus = DetonateBonus(target, s->fx);
		ApplyDamage(p, target, shotSeq, s->damage, now, bonus);
		if (target->IsAlive()) ApplyOnHit(p, target, bonus ? (uint8_t)(s->fx & ~GUNFX_INCENDIARY) : s->fx, s->sticky, now);
	}
}

int BattleContent::ValidateHit(GamePlayer* shooter, uint32_t shotSeq, uint8_t pellet, uint32_t targetId,
                               float hx, float hz, uint32_t now, GamePlayer** outTarget, const WeaponDef** outWeapon)
{
	const int HIT_IGNORE = -1;     // 정상 플레이에서도 생기는 거부 (세지 않음, 10.3)

	// 1. 사격 기록 존재. 서버가 거부했거나 오래된 사격(seq ≤ 마지막 사격)은 세지 않고, 보낸 적 없는 미래 seq만 위반
	ShotRecord* s = shooter->FindShot(shotSeq);
	if (s == nullptr) return shotSeq > shooter->lastShotSeq ? VIOL_HIT_FAKE_SHOT : HIT_IGNORE;
	const WeaponDef* w = m_weapons.Find(s->weaponId);
	if (w == nullptr) return VIOL_HIT_WEAPON;

	// 2. 펠릿 번호
	if (pellet >= w->pellets || pellet >= ShotRecord::MAX_PELLETS) return VIOL_HIT_PELLET;

	// 3. 관통 수 / 중복 대상
	int maxTargets = std::min(1 + (int)w->pierce, ShotRecord::MAX_TARGETS);
	if (s->hitCount[pellet] >= maxTargets) return VIOL_HIT_PIERCE;
	for (int i = 0; i < s->hitCount[pellet]; i++)
		if (s->hitTargets[pellet][i] == targetId) return VIOL_HIT_DUP;

	// 4. 대상 상태 / 시야: 대상이 이미 죽었거나 나갔거나 시야 밖이면 세지 않음
	GamePlayer* t = FindById(targetId);
	if (t == shooter) return VIOL_HIT_SELF;
	if (t == nullptr || !t->InWorld()) return HIT_IGNORE;      // 빈사도 맞는다 (19.17-4)
	if (Allies(t, shooter) || t->Falling()) return HIT_IGNORE;      // 아군 사격 없음 (18.10), 낙하 중은 맞지 않음 (26.2)
	if (!SectorMap::IsNear(shooter->sectorX, shooter->sectorY, t->sectorX, t->sectorY, m_cfg.viewSectorRadius)) return HIT_IGNORE;

	// 5. 보고 시한 (지연·패킷 뭉침으로 늦을 수 있음 → 세지 않음)
	float flightMs = w->range / w->projectileSpeed * 1000.0f;
	if ((float)TimeDiff(now, s->recvTime) > flightMs + m_cfg.maxRewindMs + 200.0f) return HIT_IGNORE;

	// 6. 거리
	if (!Finite(hx) || !Finite(hz)) return VIOL_HIT_VALUE;
	float rx = hx - s->ox, rz = hz - s->oz;
	float dist = sqrtf(rx * rx + rz * rz);
	if (dist > w->range + w->projectileRadius) return VIOL_HIT_RANGE;

	// 7. 각도
	if (dist >= 2.0f)
	{
		float cosA = (rx * s->dx + rz * s->dz) / dist;
		cosA = Clampf(cosA, -1.0f, 1.0f);
		float angleDeg = acosf(cosA) * 180.0f / PI;
		if (angleDeg > s->spreadDeg * 0.5f + 3.0f) return VIOL_HIT_ANGLE;
	}

	// 8. 과거 위치 일치 (대상 이력이 아직 없는 시각이면 판정 불가 → 세지 않음)
	uint32_t tHit = s->viewTime + (uint32_t)(dist / w->projectileSpeed * 1000.0f);
	float px, pz;
	if (!t->history.PosAt(tHit, px, pz)) return HIT_IGNORE;
	float ex = hx - px, ez = hz - pz;
	if (sqrtf(ex * ex + ez * ez) > m_cfg.characterRadius + w->projectileRadius + m_cfg.hitTolerance) return VIOL_HIT_POSITION;

	// 9. 사선: 발사 위치 → 충돌 지점 사이에 벽·멀쩡한 파괴 가능 엄폐물이 없어야 한다 (낮은 엄폐물·반 블럭은 통과)
	if (m_obstacles.SegmentBlocked(s->ox, s->oz, hx, hz, true, m_coverDestroyed.data())) return VIOL_HIT_WALL;

	// v15 (game-spec 27.4): 10. 높이: 그 거리의 탄 높이가 대상 몸통 [발 - 0.3, 발 + 2.3] 안. 11. 바닥·낮은 엄폐물에서 이미 멈춘 탄이 아님.
	//  지연·점프로도 생길 수 있어 위반으로 세지 않는다
	if (dist > s->groundStop + 0.3f) return HIT_IGNORE;
	float ty;
	if (!t->history.YAt(tHit, ty)) ty = t->y;
	float by = s->y0 + s->slope * dist;
	if (by < ty - ObstacleMap::BodyBelow || by > ty + ObstacleMap::BodyAbove) return HIT_IGNORE;

	*outTarget = t;
	*outWeapon = w;
	return 0;
}

int BattleContent::ValidateCoverHit(GamePlayer* shooter, uint32_t shotSeq, uint8_t pellet, int coverId,
                                    float hx, float hz, uint32_t now, const WeaponDef** outWeapon)
{
	const int HIT_IGNORE = -1;

	ShotRecord* s = shooter->FindShot(shotSeq);
	if (s == nullptr) return shotSeq > shooter->lastShotSeq ? VIOL_HIT_FAKE_SHOT : HIT_IGNORE;
	const WeaponDef* w = m_weapons.Find(s->weaponId);
	if (w == nullptr) return VIOL_HIT_WEAPON;
	if (pellet >= w->pellets || pellet >= ShotRecord::MAX_PELLETS) return VIOL_HIT_PELLET;
	if (s->coverHit[pellet]) return VIOL_HIT_DUP;             // 탄은 엄폐물에서 멈춘다

	const auto& covers = m_obstacles.Covers();
	if (coverId < 0 || coverId >= (int)covers.size()) return VIOL_HIT_VALUE;
	if (m_coverDestroyed[coverId]) return HIT_IGNORE;          // 그 사이 파괴됨
	const ObstacleMap::Cover& c = covers[coverId];
	if (!SectorMap::IsNear(shooter->sectorX, shooter->sectorY, c.sx, c.sy, m_cfg.viewSectorRadius)) return HIT_IGNORE;

	float flightMs = w->range / w->projectileSpeed * 1000.0f;
	if ((float)TimeDiff(now, s->recvTime) > flightMs + m_cfg.maxRewindMs + 200.0f) return HIT_IGNORE;

	if (!Finite(hx) || !Finite(hz)) return VIOL_HIT_VALUE;
	float rx = hx - s->ox, rz = hz - s->oz;
	float dist = sqrtf(rx * rx + rz * rz);
	if (dist > w->range + w->projectileRadius) return VIOL_HIT_RANGE;
	if (dist >= 2.0f)
	{
		float cosA = Clampf((rx * s->dx + rz * s->dz) / dist, -1.0f, 1.0f);
		float angleDeg = acosf(cosA) * 180.0f / PI;
		if (angleDeg > s->spreadDeg * 0.5f + 3.0f) return VIOL_HIT_ANGLE;
	}
	if (m_obstacles.DistanceToCover(coverId, hx, hz) > w->projectileRadius + 0.75f) return VIOL_HIT_POSITION;
	if (m_obstacles.SegmentBlocked(s->ox, s->oz, hx, hz, true, m_coverDestroyed.data(), coverId)) return VIOL_HIT_WALL;
	if (dist > s->groundStop + 0.3f) return HIT_IGNORE;      // v15: 바닥·낮은 엄폐물에서 먼저 멈춘 탄 (27.4)

	*outWeapon = w;
	return 0;
}

////////////////////////////////////////////////////////////////////////
// 파괴 가능 엄폐물 (game-spec 3.6)
////////////////////////////////////////////////////////////////////////
void BattleContent::DamageCover(int coverId, uint16_t damage, uint32_t now)
{
	if (BrNoCombat()) return;
	const ObstacleMap::Cover& c = m_obstacles.Covers()[coverId];
	uint8_t hp = m_coverHp[coverId];
	if (m_cfg.coverDamageMult != 1.0f) damage = (uint16_t)std::max(1L, lroundf(damage * m_cfg.coverDamageMult));     // v17 체력 300 기준 피해 -> 엄폐물
	hp = (hp > damage) ? (uint8_t)(hp - damage) : 0;
	m_coverHp[coverId] = hp;

	std::vector<unsigned long long> hs;
	CollectViewOfSector(c.sx, c.sy, hs);
	if (!hs.empty())
	{
		Packet* pkt = Packet::Alloc();
		W16(pkt, PT_SC_COVER_HP);
		W16(pkt, (uint16_t)coverId);
		W8(pkt, hp);
		Multicast(hs, pkt);
	}
	if (hp > 0) return;

	// 파괴 → 반 블럭 (방 전체)
	m_coverDestroyed[coverId] = 1;
	m_coverDestroyedAt[coverId] = now;
	m_destroyedCovers.push_back((uint16_t)coverId);
	AllHandles(hs);
	std::vector<uint16_t> ids{ (uint16_t)coverId };
	SendCoverStates(hs, ids);
}

bool BattleContent::CoverOccupied(int coverId) const
{
	const ObstacleMap::Cover& c = m_obstacles.Covers()[coverId];
	bool occupied = false;
	m_sectors.ForEachInView(c.sx, c.sy, 1, [&](GamePlayer* q) {
		if (!occupied && q->InWorld() && m_obstacles.DistanceToCover(coverId, q->x, q->z) < m_cfg.characterRadius)
			occupied = true;
	});
	return occupied;
}

// 재생: 파괴 시각 + cover_regen_ms가 지났고 겹친 플레이어가 없으면 복구 (0.5초마다)
void BattleContent::UpdateCovers(uint32_t now)
{
	if (TimeDiff(now, m_lastCoverCheck) < 500 || m_destroyedCovers.empty()) return;
	m_lastCoverCheck = now;
	std::vector<uint16_t> restored;
	for (size_t i = 0; i < m_destroyedCovers.size();)
	{
		uint16_t id = m_destroyedCovers[i];
		if (TimeDiff(now, m_coverDestroyedAt[id] + (uint32_t)m_cfg.coverRegenMs) >= 0 && !CoverOccupied(id))
		{
			m_coverDestroyed[id] = 0;
			m_coverHp[id] = m_obstacles.Covers()[id].maxHp;
			restored.push_back(id);
			m_destroyedCovers[i] = m_destroyedCovers.back();
			m_destroyedCovers.pop_back();
		}
		else i++;
	}
	if (restored.empty()) return;
	std::vector<unsigned long long> hs;
	AllHandles(hs);
	SendCoverStates(hs, restored);
}

void BattleContent::SendCoverStates(const std::vector<unsigned long long>& hs, const std::vector<uint16_t>& ids)
{
	if (hs.empty()) return;
	for (size_t start = 0; start < ids.size(); start += MAX_COVER_STATE_PER_PACKET)
	{
		size_t n = std::min(ids.size() - start, (size_t)MAX_COVER_STATE_PER_PACKET);
		Packet* pkt = Packet::Alloc();
		W16(pkt, PT_SC_COVER_STATE);
		W8(pkt, (uint8_t)n);
		for (size_t i = start; i < start + n; i++)
		{
			uint16_t id = ids[i];
			W16(pkt, id);
			W8(pkt, m_coverDestroyed[id]);
			W32(pkt, m_coverDestroyedAt[id]);
			W16(pkt, (uint16_t)std::clamp(m_cfg.coverRegenMs / 1000, 0, 65535));
		}
		Multicast(hs, pkt);
	}
}

////////////////////////////////////////////////////////////////////////
// 규칙
////////////////////////////////////////////////////////////////////////
void BattleContent::ApplyDamage(GamePlayer* shooter, GamePlayer* victim, uint32_t shotSeq, uint16_t damage, uint32_t now, uint16_t bonus)
{
	if (BrNoCombat() || victim->Falling()) return;
	if (shooter && shooter != victim) { victim->lastAttackerId = shooter->playerId; victim->lastAttackedAt = now; }     // 자기장 사망 처치자 (26.3)
	damage = (uint16_t)(ArmorReduce(victim, damage) + bonus);     // v16 방탄복 (29.3), v17 기폭 추가 피해는 줄지 않음
	// 빈사면 빈사 체력이 줄고 (SC_DAMAGE.VictimHP = 빈사 체력), 아니면 체력
	if (victim->IsDowned()) victim->downedHp = std::max(0.0f, victim->downedHp - (float)damage);
	else
	{
		uint16_t dealt = std::min(victim->hp, damage);
		if (shooter && shooter->team != victim->team) shooter->damageDealt += dealt;     // 전쟁 통계 (20.7, 빈사 체력 제외)
		victim->hp = (uint16_t)(victim->hp - dealt);
		victim->lastCombatMs = now;
		if (victim->militiaStart) SetMilitia(victim, 0);     // 피격되면 민병대 끝 (20.5)
	}
	if (shooter) shooter->lastCombatMs = now;

	std::vector<unsigned long long> hs;
	CollectRecipients(victim->sectorX, victim->sectorY, nullptr, hs);     // 피해자 3x3 (피해자·사수·관전자 포함)
	Packet* pkt = Packet::Alloc();
	W16(pkt, PT_SC_DAMAGE);
	W32(pkt, shooter->playerId);
	W32(pkt, victim->playerId);
	W32(pkt, shotSeq);
	W16(pkt, damage);
	W16(pkt, victim->IsDowned() ? (uint16_t)ceilf(victim->downedHp) : victim->hp);
	Multicast(hs, pkt);

	if (victim->IsDowned())
	{
		if (victim->downedHp <= 0.0f) Kill(victim, FindById(victim->downedBy), now);    // 처치 점수는 빈사로 만든 사람
	}
	else if (victim->hp == 0)
		Down(victim, shooter, now);
}

// 빈사 진입 (19.15): 체력 0 → 즉시 사망이 아니라 빈사. 부활 타이머는 지금부터 돈다
void BattleContent::Down(GamePlayer* victim, GamePlayer* attacker, uint32_t now)
{
	if (m_br) { Kill(victim, attacker, now); return; }     // v14 생존전 솔로: 빈사 없이 탈락 (26.5)
	victim->state = PlayerState::Downed;
	victim->downedHp = m_cfg.downedHp;
	victim->downedBy = attacker ? attacker->playerId : 0;
	victim->downedAt = now;
	victim->respawnAt = now + (uint32_t)std::max(0, m_cfg.respawnMs);
	CancelBandage(victim);
	CancelRevivingBy(victim, now);
	CancelReload(victim);
	StopSpin(victim);
	if (victim->militiaStart) SetMilitia(victim, 0);
	victim->openContainerId = 0;
	victim->rolling = false;
	victim->sprinting = false;
	victim->lastMoveSpeed = 0;
	victim->vx = victim->vz = 0;
	victim->moveBudget = std::min(victim->moveBudget, m_cfg.downedSpeed);
	std::vector<unsigned long long> hs;
	CollectRecipients(victim->sectorX, victim->sectorY, nullptr, hs);
	Packet* pkt = Packet::Alloc();
	W16(pkt, PT_SC_PLAYER_DOWN);
	W32(pkt, victim->playerId);
	W32(pkt, victim->downedBy);
	W16(pkt, (uint16_t)std::max(0.0f, victim->downedHp));
	W32(pkt, victim->respawnAt);
	W16(pkt, (uint16_t)std::min(65535.0f, m_downedDecay * 100.0f));
	Multicast(hs, pkt);
	OnPlayerGone(victim);           // 빈사는 관전 대상이 아니다
	if (victim->partyId) { RoomParty* party = FindParty(victim->partyId); if (party) SendPartyInfo(*party); }
}

void BattleContent::BroadcastRevive(GamePlayer* target, uint32_t reviverId, uint8_t state)
{
	std::vector<unsigned long long> hs;
	CollectRecipients(target->sectorX, target->sectorY, nullptr, hs);
	if (hs.empty()) return;
	Packet* pkt = Packet::Alloc();
	W16(pkt, PT_SC_REVIVE);
	W32(pkt, target->playerId);
	W32(pkt, reviverId);
	W8(pkt, state);
	W32(pkt, state == REVIVE_BEGIN ? target->reviveEndMs : 0);
	Multicast(hs, pkt);
}

// CS_REVIVE (19.15): 아군 빈사를 2m 안에서 F 유지 5초. 한 번에 1명(먼저 시작한 사람)
void BattleContent::HandleRevive(GamePlayer* p, uint32_t targetId, uint8_t begin, uint32_t now)
{
	if (!begin)
	{
		CancelRevivingBy(p, now);
		return;
	}
	GamePlayer* t = FindById(targetId);
	if (!t || t == p || !t->IsDowned() || !Allies(t, p) || t->disconnecting) return;
	float dx = t->x - p->x, dz = t->z - p->z;
	float range = m_cfg.reviveRange + 0.5f;      // 지연 여유
	if (dx * dx + dz * dz > range * range) return;
	if (t->reviverId && t->reviverId != p->playerId) return;    // 이미 다른 사람이 살리는 중
	if (p->revivingTarget && p->revivingTarget != targetId) CancelRevivingBy(p, now);
	CancelBandage(p);
	t->reviverId = p->playerId;
	t->reviveEndMs = now + (uint32_t)std::max(0, m_cfg.reviveMs);
	p->revivingTarget = t->playerId;
	BroadcastRevive(t, p->playerId, REVIVE_BEGIN);
}

// p가 살리던 것을 그만둠 (F 떼기·사격·구르기·멀어짐·빈사·사망·퇴장)
void BattleContent::CancelRevivingBy(GamePlayer* p, uint32_t now)
{
	if (!p->revivingTarget) return;
	GamePlayer* t = FindById(p->revivingTarget);
	p->revivingTarget = 0;
	if (t && t->reviverId == p->playerId)
	{
		t->reviverId = 0;
		t->reviveEndMs = 0;
		BroadcastRevive(t, p->playerId, REVIVE_CANCEL);
	}
	(void)now;
}

void BattleContent::Revive(GamePlayer* t, GamePlayer* reviver, uint32_t now)
{
	t->state = PlayerState::Alive;
	t->hp = (uint16_t)std::clamp(m_cfg.reviveHp, 1, (int)t->maxHp);
	t->downedHp = 0;
	t->downedBy = 0;
	t->reviverId = 0;
	t->reviveEndMs = 0;
	t->respawnAt = 0;
	t->moveBudget = 0;
	if (reviver) reviver->revivingTarget = 0;
	BroadcastRevive(t, reviver ? reviver->playerId : 0, REVIVE_DONE);
	SendHp(t);
	if (t->partyId) { RoomParty* party = FindParty(t->partyId); if (party) SendPartyInfo(*party); }
	(void)now;
}

void BattleContent::Kill(GamePlayer* victim, GamePlayer* killer, uint32_t now)
{
	// 1~2. 피해자 3x3에 사망 알림 후 섹터에서 제거 → 사망한 섹터의 관전자로 (18.4)
	std::vector<unsigned long long> hs;
	CollectRecipients(victim->sectorX, victim->sectorY, nullptr, hs);
	Packet* die = Packet::Alloc();
	W16(die, PT_SC_PLAYER_DIE);
	W32(die, victim->playerId);
	W32(die, killer ? killer->playerId : 0);
	Multicast(hs, die);

	int dsx = victim->sectorX, dsy = victim->sectorY;
	bool wasDowned = victim->IsDowned();
	CancelRevivingBy(victim, now);
	if (victim->reviverId) { GamePlayer* rv = FindById(victim->reviverId); if (rv) rv->revivingTarget = 0; victim->reviverId = 0; }
	ReleaseCapture(victim);
	m_sectors.Remove(victim);
	CancelBandage(victim);
	ClearStatus(victim);
	victim->openContainerId = 0;
	CreateBag(victim, now);     // 사망 위치에 가방 (6.5)
	victim->state = PlayerState::Dead;
	victim->deadTime = now;
	victim->vx = victim->vz = 0;
	victim->rolling = false;
	victim->deathSx = dsx; victim->deathSy = dsy;
	victim->spectateTarget = 0;
	m_sectors.AddObserver(victim, dsx, dsy);
	// 부활 타이머는 빈사가 된 순간부터 (19.15). 빈사 없이 죽었으면 지금부터
	if (m_br) victim->respawnAt = 0;     // v14 생존전: 부활 없음
	else if (!wasDowned || victim->respawnAt == 0) victim->respawnAt = now + (uint32_t)std::max(0, m_cfg.respawnMs);

	// 3. 킬러 점수 (18.6)
	if (killer)
	{
		killer->kills += 1;
		// v17 깃털 - 과시: 처치하면 바로 회복
		if (const ItemDef* sf = GearFx(killer, FX_FEATHER_SHOWOFF); sf && killer->IsAlive() && killer->hp < killer->maxHp)
		{
			killer->hp = (uint16_t)std::min<int>(killer->maxHp, killer->hp + sf->v2);
			SendHp(killer);
		}
		AddScore(killer, m_cfg.scoreKill, now);
	}

	// 4. 피해자에게 사망 정보 (연결은 끊지 않는다)
	Packet* res = Packet::NetAlloc();
	W16(res, PT_SC_DEATH_INFO);
	char16_t emptyName[NAME_LEN] = {};
	W32(res, killer ? killer->playerId : 0);
	WName(res, killer ? killer->name : emptyName, NAME_LEN);
	W32(res, victim->respawnAt);
	SendTo(victim, res);
	if (m_br) BrEliminate(victim, killer, now);     // v14 순위·결과 (26.6)

	// 5. 관전 (v9, 18.4): 살아있는 파티원이 없으면 교전 중인 무작위 플레이어를 자동으로 관전
	if (!HasAlivePartyMember(victim, 0))
	{
		uint32_t t = PickCombatTarget(victim, 0, now);
		if (t) SetSpectate(victim, t);
	}
	// 6. 이 플레이어를 관전하던 사람은 다른 대상으로
	OnPlayerGone(victim);
	if (victim->partyId) { RoomParty* party = FindParty(victim->partyId); if (party) SendPartyInfo(*party); }
}

void BattleContent::Kick(GamePlayer* p, uint8_t reason, uint32_t now)
{
	if (p->disconnecting) return;
	Packet* pkt = Packet::NetAlloc();
	W16(pkt, PT_SC_KICK);
	W8(pkt, reason);
	SendTo(p, pkt);
	LogKickDetail(p, reason);
	ScheduleDisconnect(p, now + 300);   // 킥 패킷이 나갈 시간을 준다
}

void BattleContent::ScheduleDisconnect(GamePlayer* p, uint32_t at)
{
	if (p->disconnecting) return;
	p->disconnecting = true;
	m_pending.push_back({ p->sessionHandle, at });
}

void BattleContent::CountCheat(GamePlayer* p, uint32_t now, uint8_t kind)
{
	if (kind < VIOL_KIND_COUNT && p->violationCounts[kind] < 0xFFFF) p->violationCounts[kind]++;
	p->lastCheatViolation = kind;
	if (p->cheatViolations.Add(now, CHEAT_WINDOW_MS, CHEAT_LIMIT))
		Kick(p, KICK_CHEAT_SUSPECT, now);
}

void BattleContent::CountMoveViolation(GamePlayer* p, uint32_t now, uint8_t kind)
{
	if (kind < VIOL_KIND_COUNT && p->violationCounts[kind] < 0xFFFF) p->violationCounts[kind]++;
	p->lastMoveViolation = kind;
	if (p->moveViolations.Add(now, MOVE_VIOLATION_WINDOW_MS, MOVE_VIOLATION_LIMIT))
		Kick(p, KICK_CHEAT_SUSPECT, now);
}

// 킥 로그 (11.4): 사유, 이동/부정 카운터(기간 내 횟수·마지막 종류), 입장 후 종류별 누적, 세지 않은 명중 거부 수
void BattleContent::LogKickDetail(GamePlayer* p, uint8_t reason)
{
	static const char* kickNames[] = { "-", "TIMEOUT", "INVALID_PACKET", "CHEAT_SUSPECT", "SERVER_SHUTDOWN" };
	char counts[320];
	int n = 0;
	counts[0] = 0;
	for (int k = 1; k < VIOL_KIND_COUNT && n < (int)sizeof(counts) - 40; k++)
		if (p->violationCounts[k])
			n += snprintf(counts + n, sizeof(counts) - n, "%s%s=%u", n ? " " : "", ViolationName((uint8_t)k), (unsigned)p->violationCounts[k]);
	GameLog("[room %d] kick player %u %s: move %d/%ds last %s (%.2f > %.2f, speed x%.2f militia %d weapon %u), cheat %d/%ds last %s | %s | ignored-hit %u, in-game %ums",
		m_roomNo, p->playerId, reason < 5 ? kickNames[reason] : "?",
		p->moveViolations.count, MOVE_VIOLATION_WINDOW_MS / 1000, ViolationName(p->lastMoveViolation),
		p->lastViolValue, p->lastViolLimit, p->lastSpeedMult, p->militiaStart ? 1 : 0, (unsigned)p->weaponId,
		p->cheatViolations.count, CHEAT_WINDOW_MS / 1000, ViolationName(p->lastCheatViolation),
		n ? counts : "no violations", p->ignoredHits, (unsigned)TimeDiff(GetServerTimeMs(), p->enterTime));
}

void BattleContent::ChangeSector(GamePlayer* p, int nsx, int nsy)
{
	const int r = m_cfg.viewSectorRadius;
	int osx = p->sectorX, osy = p->sectorY;

	std::vector<GamePlayer*> removed, added;
	m_sectors.ForEachInView(osx, osy, r, [&](GamePlayer* q) {
		if (q != p && !SectorMap::IsNear(q->sectorX, q->sectorY, nsx, nsy, r)) removed.push_back(q);
	});
	m_sectors.ForEachInView(nsx, nsy, r, [&](GamePlayer* q) {
		if (q != p && !SectorMap::IsNear(q->sectorX, q->sectorY, osx, osy, r)) added.push_back(q);
	});

	// 관전자 diff: 관전자는 p를 보기만 한다
	std::vector<unsigned long long> obsRemoved, obsAdded;
	m_sectors.ForEachObserverInView(osx, osy, r, [&](GamePlayer* q) {
		if (!SectorMap::IsNear(q->obsX, q->obsY, nsx, nsy, r)) obsRemoved.push_back(q->sessionHandle);
	});
	m_sectors.ForEachObserverInView(nsx, nsy, r, [&](GamePlayer* q) {
		if (!SectorMap::IsNear(q->obsX, q->obsY, osx, osy, r)) obsAdded.push_back(q->sessionHandle);
	});

	m_sectors.Remove(p);
	m_sectors.Add(p, nsx, nsy);

	if (!obsRemoved.empty()) Multicast(obsRemoved, BuildDeleteOne(p));
	if (!obsAdded.empty()) Multicast(obsAdded, BuildCreateOne(p));

	SendGroundDiff(p, osx, osy, nsx, nsy);     // v17 바닥 아이템 (33장)
	// 가방 시야 diff (6.5)
	{
		std::vector<uint32_t> oldBags, newBags, bagRemoved, bagAdded;
		CollectBagsInView(osx, osy, oldBags);
		CollectBagsInView(nsx, nsy, newBags);
		for (uint32_t id : oldBags)
			if (std::find(newBags.begin(), newBags.end(), id) == newBags.end()) bagRemoved.push_back(id);
		for (uint32_t id : newBags)
			if (std::find(oldBags.begin(), oldBags.end(), id) == oldBags.end()) bagAdded.push_back(id);
		SendContainerDelete(p, bagRemoved);
		SendContainerCreate(p, bagAdded);
	}

	if (!removed.empty())
	{
		SendDeleteList(p, removed);
		std::vector<unsigned long long> hs;
		Handles(removed, hs);
		Multicast(hs, BuildDeleteOne(p));
	}
	if (!added.empty())
	{
		SendCreateList(p, added);
		std::vector<unsigned long long> hs;
		Handles(added, hs);
		Multicast(hs, BuildCreateOne(p));
	}
	OnPlayerMovedSector(p);     // 관전 중인 파티원 기준점 이동 (18.4)
}

void BattleContent::RemoveFromWorld(GamePlayer* p)
{
	if (p->sectorX >= 0)
	{
		std::vector<unsigned long long> hs;
		CollectRecipients(p->sectorX, p->sectorY, p, hs);
		m_sectors.Remove(p);
		if (!hs.empty()) Multicast(hs, BuildDeleteOne(p));
	}
	m_sectors.RemoveObserver(p);
}

////////////////////////////////////////////////////////////////////////
// 틱
////////////////////////////////////////////////////////////////////////
void BattleContent::OnUpdate(float deltaTime)
{
	uint32_t now = GetServerTimeMs();
	float dt = deltaTime;
	if (!m_blasts.empty()) UpdateBlasts(now);     // v13 폭발 (25장)

	for (auto& kv : m_players)
	{
		GamePlayer* p = kv.second;
		if (p->IsDead())
		{
			// 부활 (18.4). 전쟁 결과 중에는 초기화 때 한꺼번에 부활
			if (!m_br && !p->disconnecting && !InWarResult() && TimeDiff(now, p->respawnAt) >= 0) Respawn(p, now, false);
			continue;
		}
		// v13 (24.3): 공중인데 이동이 오지 않으면(제자리 점프·떨어짐) 수직 상태를 서버가 진행
		if (p->air && !p->rolling && TimeDiff(now, p->lastMoveRecvAt) > 60)
			AdvanceVertical(p, now - (uint32_t)p->lastLagMs);
		if (p->Falling())
		{
			// v14 낙하 (26.2): 수평 이동 예산 = 낙하 속도, 끝나면 착지
			p->moveBudget = std::min(p->moveBudget + m_cfg.brFallSpeed * dt * 1.2f, m_cfg.brFallSpeed);
			if (TimeDiff(now, p->fallUntil) >= 0) BrLand(p, now);
			else if (NeedHistoryRefill(p, now)) p->RecordHistory(now);
			continue;
		}
		if (p->IsDowned())
		{
			// 빈사 (19.15): 기어가기 예산, 빈사 체력 감소, 아군 부활 진행
			p->moveBudget = std::min(p->moveBudget + m_cfg.downedSpeed * dt * 1.2f, m_cfg.downedSpeed * 1.0f);
			if (NeedHistoryRefill(p, now)) p->RecordHistory(now);
			if (InWarResult()) continue;
			if (p->reviverId)
			{
				GamePlayer* rv = FindById(p->reviverId);
				float lim = m_cfg.reviveRange + 0.3f;
				bool ok = rv && rv->IsAlive() && !rv->disconnecting && rv->revivingTarget == p->playerId &&
					(rv->x - p->x) * (rv->x - p->x) + (rv->z - p->z) * (rv->z - p->z) <= lim * lim;
				if (!ok)
				{
					if (rv) rv->revivingTarget = 0;
					uint32_t rid = p->reviverId;
					p->reviverId = 0;
					p->reviveEndMs = 0;
					BroadcastRevive(p, rid, REVIVE_CANCEL);
				}
				else if (TimeDiff(now, p->reviveEndMs) >= 0)
				{
					Revive(p, rv, now);
					continue;
				}
			}
			if (!p->reviverId) p->downedHp -= m_downedDecay * dt;     // v10: 살리는 중에는 줄지 않음 (20.6)
			if (p->downedHp <= 0.0f) Kill(p, FindById(p->downedBy), now);
			continue;
		}

		// 스태미나 (19.17-3): 달리는 동안 감소, 쓰지 않은 지 regen_delay 뒤 회복. -15에서 지침 → resume까지 걷기 예산
		if (p->sprinting && TimeDiff(now, p->lastMovedTime) <= 250)
		{
			p->stamina = std::max(-15.0f, p->stamina - m_cfg.staminaSprintPerSec * dt);
			p->staminaUsedAt = now;
			if (p->stamina <= -15.0f) p->exhausted = true;
		}
		else if (TimeDiff(now, p->staminaUsedAt) >= m_cfg.staminaRegenDelayMs)
		{
			p->stamina = std::min(m_cfg.staminaMax, p->stamina + m_cfg.staminaRegenPerSec * dt);
		}
		if (p->exhausted && p->stamina >= m_cfg.staminaResume) p->exhausted = false;

		// 이동 예산 (11.1). 지친 상태면 걷기 속도 기준
		const float maxSpeed = m_cfg.moveSpeed * m_cfg.sprintMultiplier * AllowedSpeedMult(p, now) * SlideTopMult(p, now);   // v10: 무기 배율 × 민병대, v17 지느러미
		FinishReloadIfDone(p, now);
		if (!m_br && !InWarResult()) UpdateZoneEffects(p, now);
		const float refill = p->exhausted ? m_cfg.moveSpeed : maxSpeed;
		p->moveBudget = std::min(p->moveBudget + refill * dt * 1.2f, maxSpeed * 1.0f);

		// 사격 토큰 (11.2)
		const WeaponDef* w = m_weapons.Find(p->weaponId);
		if (w)
		{
			const int iv = StatsOf(p, p->equipped).intervalMs;     // v17 악세서리 적용
			p->fireTokens = std::min(FireTokenCap(iv), p->fireTokens + dt * (1000.0f / iv) * 1.1f);
		}

		// 구르기 종료
		if (p->rolling && TimeDiff(now, p->rollUntil) >= 0) p->rolling = false;

		// 소모품 완료 (6.2, v17 33.6)
		if (p->usingBandage && TimeDiff(now, p->bandageUntil) >= 0) FinishUseItem(p, now);
		UpdateStatus(p, now);
		if (p->IsDead() || p->IsDowned()) continue;     // 화상으로 쓰러짐

		// 정지 중 이력 보충 (10.5)
		if (NeedHistoryRefill(p, now))
			p->RecordHistory(now);
	}

	// 1초마다 하트비트 타임아웃
	if (TimeDiff(now, m_lastSecondTick) >= 1000)
	{
		m_lastSecondTick = now;
		m_smokes.erase(std::remove_if(m_smokes.begin(), m_smokes.end(), [now](const Smoke& s) { return TimeDiff(now, s.end) >= 0; }), m_smokes.end());     // v16
		if (!m_br && !m_ground.empty())
		{
			std::vector<uint32_t> gone;     // v17 진영전에서 버린 것은 1분 뒤 사라진다
			for (auto& kv : m_ground) if (kv.second.expireAt && TimeDiff(now, kv.second.expireAt) >= 0) gone.push_back(kv.first);
			for (uint32_t id : gone) RemoveGround(id);
		}
		for (auto& kv : m_players)
		{
			GamePlayer* p = kv.second;
			if (!p->disconnecting && TimeDiff(now, p->lastRecv) > m_cfg.heartbeatTimeoutMs)
				Kick(p, KICK_TIMEOUT, now);
		}
	}

	// 예약된 끊기
	for (size_t i = 0; i < m_pending.size();)
	{
		if (TimeDiff(now, m_pending[i].at) >= 0)
		{
			m_server->Disconnect(m_pending[i].handle);
			m_pending[i] = m_pending.back();
			m_pending.pop_back();
		}
		else i++;
	}

	if (m_br) UpdateBR(dt, now);
	else UpdateWar(dt, now);
	UpdateParties(now);
	UpdateContainers(now);
	UpdateCovers(now);
	UpdateRanking(false);
	UpdateOnlineCount(now);
	if (!m_br) UpdateTeamCount(now);
}

// 서버 전체 접속 인원이 바뀌었으면 방 전체에 방송 (최소 간격 ONLINE_BROADCAST_MIN_MS로 병합)
void BattleContent::UpdateOnlineCount(uint32_t now)
{
	int total = s_online.load();
	if (total == m_lastSentOnline || TimeDiff(now, m_lastOnlineSend) < ONLINE_BROADCAST_MIN_MS) return;
	m_lastSentOnline = total;
	m_lastOnlineSend = now;

	std::vector<unsigned long long> hs;
	hs.reserve(m_players.size());
	for (auto& kv : m_players)
		if (!kv.second->disconnecting) hs.push_back(kv.first);
	if (hs.empty()) return;
	Packet* pkt = Packet::Alloc();
	W16(pkt, PT_SC_PLAYER_COUNT);
	W32(pkt, (uint32_t)total);
	Multicast(hs, pkt);
}

void BattleContent::ComputeTop3(std::vector<RankEntry>& out) const
{
	out.clear();
	// v8: 점수는 죽어도 유지되므로 사망 중인 플레이어도 순위에 든다 (18.6)
	std::vector<GamePlayer*> alive;
	alive.reserve(m_players.size());
	for (auto& kv : m_players)
		if (!kv.second->disconnecting) alive.push_back(kv.second);

	auto better = [](GamePlayer* a, GamePlayer* b) {
		if (a->score != b->score) return a->score > b->score;
		int32_t d = (int32_t)(a->scoreReachedTick - b->scoreReachedTick);
		if (d != 0) return d < 0;
		return a->playerId < b->playerId;
	};
	size_t n = std::min<size_t>(3, alive.size());
	std::partial_sort(alive.begin(), alive.begin() + n, alive.end(), better);
	for (size_t i = 0; i < n; i++) out.push_back({ alive[i]->playerId, alive[i]->score });
}

void BattleContent::UpdateRanking(bool force)
{
	std::vector<RankEntry> top;
	ComputeTop3(top);
	bool changed = force || top.size() != m_lastTop.size();
	for (size_t i = 0; !changed && i < top.size(); i++)
		changed = top[i].id != m_lastTop[i].id || top[i].score != m_lastTop[i].score;
	if (!changed) return;
	m_lastTop = top;

	std::vector<unsigned long long> hs;
	AllHandles(hs);
	Multicast(hs, BuildRanking(top));
}

////////////////////////////////////////////////////////////////////////
// 퇴장
////////////////////////////////////////////////////////////////////////
void BattleContent::OnLeave(unsigned long long sessionHandle)
{
	// 이 게임에서는 방 → 다른 Content 이동이 없다. 만약 발생하면 퇴장과 동일하게 정리.
	OnRelease(sessionHandle, SESSION_LEAVE_CODE::NONE, 0, 0);
}

void BattleContent::OnRelease(unsigned long long sessionHandle, SESSION_LEAVE_CODE code, unsigned long IP, unsigned short port)
{
	auto it = m_players.find(sessionHandle);
	if (it == m_players.end()) return;
	GamePlayer* p = it->second;

	uint32_t now = GetServerTimeMs();
	if (m_br) BrOnLeave(p, now);     // v14: 판 중 퇴장 = 탈락
	ReleaseCapture(p);
	CancelRevivingBy(p, now);
	if (p->reviverId) { GamePlayer* rv = FindById(p->reviverId); if (rv) rv->revivingTarget = 0; p->reviverId = 0; }
	RemoveFromWorld(p);
	OnPlayerGone(p);
	if (p->partyId) RemoveFromParty(p, now, false);
	for (size_t i = 0; i < m_invites.size();)
	{
		if (m_invites[i].inviter == p->playerId || m_invites[i].target == p->playerId) { m_invites[i] = m_invites.back(); m_invites.pop_back(); }
		else i++;
	}
	m_players.erase(it);
	m_byId.erase(p->playerId);
	if (m_dummyCtl.load() == sessionHandle)
	{
		unsigned long long next = 0;
		for (auto& kv : m_players) if (kv.second->isDummy && !kv.second->disconnecting) { next = kv.first; break; }
		m_dummyCtl.store(next);
	}
	m_playerCount.store((int)m_players.size());
	m_teamCount[p->team]--;
	s_online.fetch_sub(1);
	Unreserve(p->team, p->isDummy);
	delete p;
	if (m_players.empty()) { m_airdropActive = false; m_forecastActive = false; }    // 방이 비면 타이머·예고 정지 (남은 에어드랍은 유지)
}

////////////////////////////////////////////////////////////////////////
// v6: 구르기 · 무기 전환 · 붕대 · 가방 · 에어드랍 (game-spec 6)
////////////////////////////////////////////////////////////////////////
float BattleContent::FireTokenCap(int intervalMs) const
{
	// 연사 간격이 긴 무기는 토큰을 적게 쌓는다 (전환 직후 연속 발사 방지). 권총(250ms) = 3
	if (intervalMs <= 0) return FIRE_TOKEN_CAP;
	return Clampf(1.0f + 500.0f / (float)intervalMs, 1.0f, FIRE_TOKEN_CAP);
}

void BattleContent::HandleRoll(GamePlayer* p, PayloadReader& r, uint32_t now)
{
	float sx = r.F(), sz = r.F(), dx = r.F(), dz = r.F();
	uint32_t sendTime = r.U32();
	bool ok = Finite(sx) && Finite(sz) && Finite(dx) && Finite(dz);
	float len = ok ? sqrtf(dx * dx + dz * dz) : 0;
	ok = ok && len >= 0.9f && len <= 1.1f;
	if (!ok)
	{
		CountCheat(p, now, VIOL_ROLL_DIR);
		return;
	}
	if (GearFx(p, FX_FOOT_DUCK)) { SendCorrect(p, 0); return; }     // v17 오리발: 구르기 불가 (클라가 막는다, 위반 아님)
	CancelReload(p);	// v10.2: 구르면 재장전이 끊긴다 (클라는 보내기 전에 끊음, 20.15)
	// v9 스태미나 (19.17-3): 쿨타임 대신 stamina_roll 필요 (지연 여유 8). 거부 시 서버 위치로 보정
	if (p->rolling || p->stamina < m_cfg.staminaRoll - 8.0f)
	{
		Packet* pkt = Packet::NetAlloc();
		W16(pkt, PT_SC_POSITION_CORRECT);
		WF(pkt, p->x); WF(pkt, p->z);
		W16(pkt, 0);
		SendTo(p, pkt);
		CountMoveViolation(p, now, VIOL_ROLL_STAMINA);
		return;
	}
	dx /= len; dz /= len;

	// v13 (24.5): 구르기는 땅에서만. 서버가 아직 공중으로 보고 있으면 발밑 높이로 내려놓는다(높이를 얻을 수는 없다)
	const float footR = m_cfg.characterRadius - 0.1f;
	const uint32_t rollClientTime = ClientTimeOf(sendTime, now, p);
	AdvanceVertical(p, rollClientTime);
	if (p->air) { p->y = m_obstacles.FootFloor(p->x, p->z, footR); p->vy = 0; p->air = false; }

	// 시작 위치: 클라 값이 서버 위치 3m 이내이고 막히지 않았으면 채택 (클라와 같은 계산을 위해)
	float ox = p->x, oz = p->z;
	sx = Clampf(sx, MapConst::MinPos, MapConst::MaxPosX);
	sz = Clampf(sz, MapConst::MinPos, MapConst::MaxPosZ);
	{
		float ex = sx - p->x, ez = sz - p->z;
		ObstacleMap::VState st{ p->y, 0, false };
		if (ex * ex + ez * ez <= 9.0f && m_obstacles.StepMove(st, p->x, p->z, sx, sz, 0, footR, m_coverDestroyed.data(), m_hp) && !st.air)
		{
			ox = sx; oz = sz;
			p->y = st.y;
		}
	}

	// 도착점: 0.25m 단위로 전진, 엄폐물(반지름 그대로)에 닿으면 그 앞에서 멈춤 (클라 LocalPlayerController와 동일)
	// v10: roll_distance > 0이면 거리 고정 (20.1), 0이면 이전 규칙 (이동속도 × roll_speed_mult)
	const ItemDef* spring = GearFx(p, FX_FOOT_SPRING);     // v17 발 - 스프링: 거리만 늘어난다 (시간 그대로)
	const float speed = (spring ? 1.0f + spring->v2 / 100.0f : 1.0f) * (m_cfg.rollDistance > 0 ? m_cfg.rollDistance * 1000.0f / (float)std::max(1, m_cfg.rollMs) : m_cfg.moveSpeed * m_cfg.rollSpeedMult);
	StopSpin(p);
	const float dist = speed * (float)m_cfg.rollMs / 1000.0f;
	int steps = std::max(1, (int)ceilf(dist / 0.25f));
	float stepLen = dist / (float)steps;
	float cx = ox, cz = oz;
	for (int i = 0; i < steps; i++)
	{
		float nx = Clampf(cx + dx * stepLen, MapConst::MinPos, MapConst::MaxPosX);
		float nz = Clampf(cz + dz * stepLen, MapConst::MinPos, MapConst::MaxPosZ);
		if (m_obstacles.CircleBlockedAt(nx, nz, m_cfg.characterRadius, p->y, m_coverDestroyed.data(), m_hp)) break;
		cx = nx; cz = nz;
	}
	// 구르기 끝: 발밑이 낮으면 떨어지기 시작 (구조물 끝에서 굴러 떨어짐), 높으면(계단) 올라선다
	{
		float f = m_obstacles.FootFloor(cx, cz, footR);
		if (f < p->y - 0.01f) { p->air = true; p->vy = 0; }
		else p->y = f;
		p->vClock = rollClientTime + (uint32_t)m_cfg.rollMs;
	}

	CancelBandage(p);
	CancelRevivingBy(p, now);
	ReleaseCapture(p);
	p->rolling = true;
	p->rollUntil = now + (uint32_t)m_cfg.rollMs;
	p->stamina = std::max(-15.0f, p->stamina - m_cfg.staminaRoll);
	p->staminaUsedAt = now;
	if (p->stamina <= -15.0f) p->exhausted = true;
	p->rollCheckPending = true;
	p->lastMovedTime = p->rollUntil;

	// 위치 이력: 시작(now) → 도착(now + roll_ms). 되감기 판정이 구르는 경로를 따른다
	// v12: 이력 시각은 클라 송신 시각(검증값) 기준 - 이동 이력·원격 보간과 같은 시간축. 구르기 판정(rollUntil)은 서버 수신 시각 그대로
	const uint32_t rollTime = ValidateSendTime(sendTime, now, p);
	p->lastMoveRecvAt = now;
	// v19 (32.5): 단계가 꺾이는 점마다 기록 -> 직선 보간이 클라의 구르기 움직임(RollProgress)과 같아진다
	const float rollMsF = (float)m_cfg.rollMs;
	p->history.Add(rollTime, ox, oz, 0, 0, p->y);
	p->history.Add(rollTime + (uint32_t)(rollMsF * ROLL_DASH_TIME), ox + (cx - ox) * ROLL_DASH_DIST, oz + (cz - oz) * ROLL_DASH_DIST, 0, 0, p->y);
	p->history.Add(rollTime + (uint32_t)m_cfg.rollMs, cx, cz, 0, 0, p->y);
	p->x = cx; p->z = cz;
	p->vx = p->vz = 0;
	p->lastMoveSpeed = 0;

	int nsx = MapConst::ToSectorX(p->x), nsy = MapConst::ToSectorZ(p->z);
	if (nsx != p->sectorX || nsy != p->sectorY)
		ChangeSector(p, nsx, nsy);

	std::vector<unsigned long long> hs;
	CollectRecipients(p->sectorX, p->sectorY, p, hs);
	if (!hs.empty())
	{
		Packet* pkt = Packet::Alloc();
		W16(pkt, PT_SC_ROLL);
		W32(pkt, p->playerId);
		WF(pkt, ox); WF(pkt, oz); WF(pkt, cx); WF(pkt, cz);
		W32(pkt, rollTime);
		Multicast(hs, pkt);
	}
}

void BattleContent::HandleSwitch(GamePlayer* p, uint8_t slot, uint32_t now)
{
	if (slot != SLOT_SPECIAL && slot != SLOT_PISTOL && slot != SLOT_MAIN2) { CountCheat(p, now, VIOL_SLOT); return; }
	CancelBandage(p);
	ReleaseCapture(p);
	if (GunIdOf(p, slot) == 0)
	{
		SendInventory(p);   // 클라 상태 불일치(내구도 소진 직후 등) → 재동기화
		return;
	}
	if (p->equipped == slot) return;
	CancelReload(p);    // v10: 무기를 바꾸면 재장전 취소, 예열 멈춤 (20.2)
	StopSpin(p);
	p->equipped = slot;
	p->weaponId = GunIdOf(p, slot);
	OnGunChanged(p);
	p->quickReady = (StatsOf(p, slot).fx & GUNFX_QUICKDRAW) != 0;     // 총잡이 (33.3)
}

// 예전 붕대 패킷 = 물고기 (더미·테스트). v17부터 클라는 CS_USE_ITEM을 보낸다
void BattleContent::HandleBandage(GamePlayer* p, uint32_t now)
{
	HandleUseItem(p, m_weapons.Items().BandageId(), now);
}

void BattleContent::HandleOpen(GamePlayer* p, uint32_t id, uint32_t now)
{
	auto it = m_containers.find(id);
	if (it == m_containers.end())
	{
		std::vector<uint32_t> gone{ id };
		SendContainerDelete(p, gone);   // 이미 사라짐 → 클라 정리
		return;
	}
	const Container& c = it->second;
	float ex = c.x - p->x, ez = c.z - p->z;
	float maxD = m_cfg.interactRange + 0.5f;
	if (ex * ex + ez * ez > maxD * maxD) return;
	if (c.type == CONTAINER_BAG && !SectorMap::IsNear(p->sectorX, p->sectorY, c.sx, c.sy, m_cfg.viewSectorRadius)) return;
	int hold = (c.type == CONTAINER_BAG) ? m_cfg.bagOpenMs : m_cfg.airdropOpenMs;
	if (TimeDiff(now, p->lastMovedTime) < hold - 250) return;     // 움직이지 않고 누르고 있었는가
	p->openContainerId = id;
	SendContents(p, c);
}


void BattleContent::HandleTake(GamePlayer* p, uint32_t id, uint8_t item, uint32_t now)
{
	// v16: 예전 요청(더미·테스트)을 아이템 옮기기로 처리 (1 = 총 하나, 3 = 붕대 전부, 4 = 모두 알아서)
	if (item != ITEM_SPECIAL_WEAPON && item != ITEM_BANDAGE && item != ITEM_ALL)
	{
		CountCheat(p, now, VIOL_ITEM);
		return;
	}
	Container* c = OpenContainerOf(p, id, 1.0f);
	if (!c) { if (m_containers.find(id) == m_containers.end()) { std::vector<uint32_t> gone{ id }; SendContainerDelete(p, gone); } return; }
	bool changed = false;
	const uint8_t bandageId = m_weapons.Items().BandageId();
	// 앞에서부터 하나씩: 옮기면 빈 묶음이 지워져 같은 자리를 다시 본다
	for (size_t i = 0; i < c->items.size();)
	{
		const ItemDef* d = Item(c->items[i].id);
		bool want = d && (item == ITEM_ALL || (item == ITEM_SPECIAL_WEAPON && d->cat == ITEM_CAT_GUN) || (item == ITEM_BANDAGE && d->id == bandageId));
		size_t before = c->items.size();
		uint8_t cntBefore = c->items[i].count;
		if (want && DoItemMove(p, c, (uint8_t)(ITEM_LOC_CONTAINER + i), ITEM_LOC_AUTO, 0))
		{
			changed = true;
			if (item == ITEM_SPECIAL_WEAPON) break;
			if (c->items.size() < before) continue;                 // 통째로 옮겨짐 → 같은 자리에 다음 묶음
			if (c->items[i].count != cntBefore && c->items[i].id != 0 && d->cat != ITEM_CAT_GUN) { i++; continue; }   // 일부만 (칸 부족)
		}
		i++;
	}
	if (!changed)
	{
		SendContents(p, *c);     // 먼저 가져간 사람이 있음 → 최신 내용
		return;
	}
	SendInventory(p);
	BroadcastContents(*c);
	if (c->items.empty()) RemoveContainer(id);
}


void BattleContent::CreateBag(GamePlayer* victim, uint32_t now)
{
	// v16 (29.4): 가진 것 전부(특수 무기·투척·방탄복·가방·인벤토리). 권총은 남지 않는다. 줄 것이 없으면 만들지 않는다
	int lifetime = m_br ? m_cfg.brBagLifetimeMs : m_cfg.bagLifetimeMs;
	if (!m_br && lifetime <= 0) { ClearInventory(victim); return; }      // 진영전 bag_lifetime_ms 0 = 가방 없음
	Container c{};
	if (victim->specialWeaponId) { ItemStack g; g.id = victim->specialWeaponId; g.count = 1; g.dur = victim->specialDurability; memcpy(g.acc, victim->accW1, ACC_SLOTS); c.items.push_back(g); }
	if (victim->main2Id) { ItemStack g; g.id = victim->main2Id; g.count = 1; memcpy(g.acc, victim->accM2, ACC_SLOTS); c.items.push_back(g); }
	{
		// v17: 권총도 악세서리가 있거나 기본 권총이 아니면 남긴다
		bool any = victim->pistolId != 0 && victim->pistolId != (uint8_t)m_cfg.defaultWeaponId;
		for (uint8_t a : victim->accW2) any = any || a != 0;
		if (any) { ItemStack g; g.id = GunIdOf(victim, SLOT_PISTOL); g.count = 1; memcpy(g.acc, victim->accW2, ACC_SLOTS); c.items.push_back(g); }
	}
	for (const auto& g : victim->gear) if (!g.Empty()) c.items.push_back(g);
	if (!victim->throwStack.Empty()) c.items.push_back(victim->throwStack);
	if (!victim->vest.Empty()) c.items.push_back(victim->vest);
	if (!victim->bag.Empty()) c.items.push_back(victim->bag);
	for (const auto& s : victim->inv) if (!s.Empty()) ContainerAdd(c, s, m_weapons.Items());
	ClearInventory(victim);
	if (c.items.empty()) return;
	c.id = m_nextContainerId++;
	if (m_nextContainerId == 0) m_nextContainerId = 1;
	c.type = CONTAINER_BAG;
	c.x = victim->x; c.z = victim->z;
	c.sx = MapConst::ToSectorX(c.x); c.sy = MapConst::ToSectorZ(c.z);
	c.expireAt = lifetime > 0 ? now + (uint32_t)lifetime : 0;     // 생존전 0 = 판 끝까지
	m_containers[c.id] = c;
	m_bagCells[c.sy * MapConst::SectorCountX + c.sx].push_back(c.id);

	std::vector<unsigned long long> hs;
	CollectRecipients(c.sx, c.sy, nullptr, hs);
	if (hs.empty()) return;
	Packet* pkt = Packet::Alloc();
	W16(pkt, PT_SC_CONTAINER_CREATE);
	W8(pkt, 1);
	W32(pkt, c.id); W8(pkt, c.type); WF(pkt, c.x); WF(pkt, c.z);
	Multicast(hs, pkt);
}

void BattleContent::RemoveContainer(uint32_t id)
{
	auto it = m_containers.find(id);
	if (it == m_containers.end()) return;
	Container c = it->second;
	m_containers.erase(it);

	std::vector<unsigned long long> hs;
	if (c.type == CONTAINER_BAG)
	{
		auto& cell = m_bagCells[c.sy * MapConst::SectorCountX + c.sx];
		auto ci = std::find(cell.begin(), cell.end(), id);
		if (ci != cell.end()) { *ci = cell.back(); cell.pop_back(); }
		CollectRecipients(c.sx, c.sy, nullptr, hs);
	}
	else
	{
		AllHandles(hs);
	}
	for (auto& kv : m_players)
		if (kv.second->openContainerId == id) kv.second->openContainerId = 0;
	if (hs.empty()) return;
	Packet* pkt = Packet::Alloc();
	W16(pkt, PT_SC_CONTAINER_DELETE);
	W8(pkt, 1);
	W32(pkt, id);
	Multicast(hs, pkt);
}

void BattleContent::UpdateContainers(uint32_t now)
{
	// 가방 만료 (0.5초마다 검사)
	if (TimeDiff(now, m_lastContainerCheck) >= 500)
	{
		m_lastContainerCheck = now;
		std::vector<uint32_t> expired;
		for (auto& kv : m_containers)
			if (kv.second.type == CONTAINER_BAG && kv.second.expireAt != 0 && TimeDiff(now, kv.second.expireAt) >= 0) expired.push_back(kv.first);
		for (uint32_t id : expired) RemoveContainer(id);
	}

	// 에어드랍 (6.4): 투하 notice 전에 위치를 정해 예고 → 투하 시각에 그 위치에 생성
	if (!m_airdropActive || m_cfg.airdropIntervalMs <= 0) return;
	int notice = std::clamp(m_cfg.airdropNoticeMs, 0, m_cfg.airdropIntervalMs);
	if (!m_forecastActive && TimeDiff(now, m_nextAirdropAt - (uint32_t)notice) >= 0)
		ForecastAirdrops(now);
	if (TimeDiff(now, m_nextAirdropAt) >= 0)
	{
		if (m_forecastActive)
		{
			for (size_t i = 0; i < m_forecastPos.size(); i++)
				CreateAirdrop(m_forecastPos[i].first, m_forecastPos[i].second, m_forecastAlive[i]);
		}
		m_forecastActive = false;
		m_forecastPos.clear();
		m_forecastAlive.clear();
		while (TimeDiff(now, m_nextAirdropAt) >= 0) m_nextAirdropAt += (uint32_t)m_cfg.airdropIntervalMs;
	}
}

// 방 인원 기준 최대 개수 = min(airdrop_max, ceil(인원 / airdrop_players_per)), 최소 1
int BattleContent::AirdropCap() const
{
	int n = (int)m_players.size();
	int per = std::max(1, m_cfg.airdropPlayersPer);
	int cap = std::max(1, (n + per - 1) / per);
	return std::min(cap, m_cfg.airdropMax);
}

// 한 회차의 개수·위치: 남은 자리(최대 - 현재) 중 1~남은 자리 무작위 개수, 남은 자리가 없으면 0개
void BattleContent::PlanAirdrops(std::vector<std::pair<float, float>>& out, std::vector<int>& groupAlive)
{
	out.clear();
	groupAlive.clear();
	std::vector<std::pair<int, int>> taken;
	for (auto& kv : m_containers)
		if (kv.second.type == CONTAINER_AIRDROP) taken.push_back({ kv.second.sx, kv.second.sy });
	int cap = AirdropCap();
	int remain = cap - (int)taken.size();
	if (remain <= 0)
	{
		GameLog("[room %d] airdrop round skipped (%d / cap %d)", m_roomNo, (int)taken.size(), cap);
		return;
	}
	int count = std::uniform_int_distribution<int>(1, remain)(m_rng);
	for (int i = 0; i < count; i++)
	{
		float x, z;
		int alive;
		if (!PickAirdropPos(taken, x, z, alive)) break;
		out.push_back({ x, z });
		groupAlive.push_back(alive);
		taken.push_back({ MapConst::ToSectorX(x), MapConst::ToSectorZ(z) });
	}
}

void BattleContent::AirdropRound(uint32_t now)
{
	std::vector<std::pair<float, float>> pos;
	std::vector<int> alive;
	PlanAirdrops(pos, alive);
	for (size_t i = 0; i < pos.size(); i++) CreateAirdrop(pos[i].first, pos[i].second, alive[i]);
}

void BattleContent::ForecastAirdrops(uint32_t now)
{
	PlanAirdrops(m_forecastPos, m_forecastAlive);
	m_forecastActive = true;
	std::vector<unsigned long long> hs;
	AllHandles(hs);
	SendForecast(hs);
	if (!m_forecastPos.empty())
		GameLog("[room %d] airdrop forecast %d, first at (%.1f, %.1f), drop in %dms", m_roomNo, (int)m_forecastPos.size(),
			m_forecastPos[0].first, m_forecastPos[0].second, TimeDiff(m_nextAirdropAt, now));
}

void BattleContent::SendForecast(const std::vector<unsigned long long>& hs)
{
	if (hs.empty()) return;
	Packet* pkt = Packet::Alloc();
	W16(pkt, PT_SC_AIRDROP_FORECAST);
	W32(pkt, m_nextAirdropAt);
	W8(pkt, (uint8_t)m_forecastPos.size());
	for (auto& xz : m_forecastPos) { WF(pkt, xz.first); WF(pkt, xz.second); }
	Multicast(hs, pkt);
}

// v8 위치 (18.8): 접전 구역(어느 진영이든 점령 가능) 중 깃발 주변 3x3 섹터 인원이 가장 많은 구역(동점 무작위),
// 기존·예정 에어드랍이 있는 구역 제외. 깃발에서 airdrop_flag_offset_min~max 떨어진 무작위 빈 자리.
// 접전 구역이 없으면 개인전 규칙(아래)으로
bool BattleContent::PickAirdropPos(const std::vector<std::pair<int, int>>& taken, float& outX, float& outZ, int& groupAlive)
{
	const int NX = MapConst::SectorCountX, NY = MapConst::SectorCountY;
	{
		bool used[War::REGIONS] = {};
		for (auto& e : taken) used[MapConst::RegionOfSector(e.first, e.second)] = true;
		int bestN = -1;
		std::vector<int> cands;
		for (int r = 0; r < War::REGIONS; r++)
		{
			if (used[r]) continue;
			if (!m_terr.CapturableBy(War::TEAM_L, r, m_conn[War::TEAM_L]) && !m_terr.CapturableBy(War::TEAM_R, r, m_conn[War::TEAM_R])) continue;
			const ObstacleMap::WarPoint* f = m_obstacles.FlagOfRegion(r);
			if (!f) continue;
			int n = m_sectors.CountInView(MapConst::ToSectorX(f->x), MapConst::ToSectorZ(f->z), 1);
			if (n > bestN) { bestN = n; cands.clear(); }
			if (n == bestN) cands.push_back(r);
		}
		if (!cands.empty())
		{
			int r = cands[std::uniform_int_distribution<int>(0, (int)cands.size() - 1)(m_rng)];
			const ObstacleMap::WarPoint* f = m_obstacles.FlagOfRegion(r);
			float lo = std::max(0.0f, m_cfg.airdropFlagOffsetMin), hi = std::max(lo, m_cfg.airdropFlagOffsetMax);
			std::uniform_real_distribution<float> ang(0, 2 * PI), dist(lo, hi);
			float a = ang(m_rng), d = dist(m_rng);
			outX = Clampf(f->x + cosf(a) * d, MapConst::MinPos, MapConst::MaxPosX);
			outZ = Clampf(f->z + sinf(a) * d, MapConst::MinPos, MapConst::MaxPosZ);
			m_obstacles.FindFree(outX, outZ, 1.0f, 20.0f);
			groupAlive = bestN;
			return true;
		}
	}

	std::vector<int> alive(NX * NY, 0);
	int total = 0;
	for (int y = 0; y < NY; y++)
		for (int x = 0; x < NX; x++)
		{
			int n = 0;
			for (GamePlayer* q : m_sectors.Cell(x, y)) if (q->IsAlive() && !q->disconnecting) n++;
			alive[y * NX + x] = n;
			total += n;
		}
	if (total == 0) return false;

	int best = -1;
	std::vector<int> cands;
	for (int cy = 0; cy < NY; cy++)
		for (int cx = 0; cx < NX; cx++)
		{
			bool tooClose = false;
			for (auto& e : taken)
				if (std::max(abs(e.first - cx), abs(e.second - cy)) < 3) { tooClose = true; break; }
			if (tooClose) continue;
			int sum = 0;
			for (int y = cy - 1; y <= cy + 1; y++)
				for (int x = cx - 1; x <= cx + 1; x++)
					if (SectorMap::InRange(x, y)) sum += alive[y * NX + x];
			if (sum > best) { best = sum; cands.clear(); }
			if (sum == best) cands.push_back(cy * NX + cx);
		}
	if (cands.empty()) return false;
	int pick = cands[std::uniform_int_distribution<int>(0, (int)cands.size() - 1)(m_rng)];
	int csx = pick % NX, csy = pick / NX;

	const float S = (float)MapConst::SectorSize;
	const float margin = 4.0f;
	std::uniform_real_distribution<float> ux(csx * S + margin, (csx + 1) * S - margin), uz(csy * S + margin, (csy + 1) * S - margin);
	outX = Clampf(ux(m_rng), MapConst::MinPos, MapConst::MaxPosX);
	outZ = Clampf(uz(m_rng), MapConst::MinPos, MapConst::MaxPosZ);
	m_obstacles.FindFree(outX, outZ, 1.0f, 20.0f);
	groupAlive = best;
	return true;
}

void BattleContent::CreateAirdrop(float x, float z, int groupAlive)
{
	Container c{};
	c.id = m_nextContainerId++;
	if (m_nextContainerId == 0) m_nextContainerId = 1;
	c.type = CONTAINER_AIRDROP;
	c.x = x; c.z = z;
	c.sx = MapConst::ToSectorX(x); c.sy = MapConst::ToSectorZ(z);
	auto specials = m_weapons.Specials();
	if (!specials.empty())
	{
		const WeaponDef* w = specials[std::uniform_int_distribution<int>(0, (int)specials.size() - 1)(m_rng)];
		ItemStack g; g.id = w->id; g.count = 1; g.dur = w->durability;
		c.items.push_back(g);
	}
	if (uint8_t bid = m_weapons.Items().BandageId())
	{
		ItemStack b; b.id = bid; b.count = (uint8_t)std::clamp(m_cfg.maxBandages, 1, 99);
		ContainerAdd(c, b, m_weapons.Items());
	}
	c.expireAt = 0;
	m_containers[c.id] = c;

	std::vector<unsigned long long> hs;
	AllHandles(hs);
	SendAirdrop(hs, c, true);
	GameLog("[room %d] airdrop %u at sector (%d,%d) pos (%.1f, %.1f), group alive %d, weapon %d",
		m_roomNo, c.id, c.sx, c.sy, c.x, c.z, groupAlive, c.items.empty() ? 0 : c.items[0].id);
}

void BattleContent::SendAirdrop(const std::vector<unsigned long long>& hs, const Container& c, bool isNew)
{
	if (hs.empty()) return;
	Packet* pkt = Packet::Alloc();
	W16(pkt, PT_SC_AIRDROP);
	W32(pkt, c.id);
	WF(pkt, c.x); WF(pkt, c.z);
	W8(pkt, (uint8_t)c.sx); W8(pkt, (uint8_t)c.sy);
	W8(pkt, isNew ? 1 : 0);
	Multicast(hs, pkt);
}


void BattleContent::SendHp(GamePlayer* p)
{
	std::vector<unsigned long long> hs;
	CollectRecipients(p->sectorX, p->sectorY, nullptr, hs);
	if (hs.empty()) return;
	Packet* pkt = Packet::Alloc();
	W16(pkt, PT_SC_HP);
	W32(pkt, p->playerId);
	W16(pkt, p->hp);
	Multicast(hs, pkt);
}


void BattleContent::BroadcastContents(const Container& c)
{
	for (auto& kv : m_players)
	{
		GamePlayer* q = kv.second;
		if (q->openContainerId == c.id && !q->disconnecting) SendContents(q, c);
	}
}

void BattleContent::CollectBagsInView(int sx, int sy, std::vector<uint32_t>& out) const
{
	out.clear();
	if (sx < 0) return;
	const int r = m_cfg.viewSectorRadius;
	for (int y = sy - r; y <= sy + r; y++)
		for (int x = sx - r; x <= sx + r; x++)
			if (SectorMap::InRange(x, y))
			{
				const auto& cell = m_bagCells[y * MapConst::SectorCountX + x];
				out.insert(out.end(), cell.begin(), cell.end());
			}
}

void BattleContent::SendContainerCreate(GamePlayer* to, const std::vector<uint32_t>& ids)
{
	for (size_t start = 0; start < ids.size(); start += MAX_CONTAINER_CREATE_PER_PACKET)
	{
		size_t n = std::min(ids.size() - start, (size_t)MAX_CONTAINER_CREATE_PER_PACKET);
		Packet* pkt = Packet::NetAlloc();
		W16(pkt, PT_SC_CONTAINER_CREATE);
		W8(pkt, (uint8_t)n);
		for (size_t i = start; i < start + n; i++)
		{
			const Container& c = m_containers.at(ids[i]);
			W32(pkt, c.id); W8(pkt, c.type); WF(pkt, c.x); WF(pkt, c.z);
		}
		SendTo(to, pkt);
	}
}

void BattleContent::SendContainerDelete(GamePlayer* to, const std::vector<uint32_t>& ids)
{
	for (size_t start = 0; start < ids.size(); start += MAX_CONTAINER_DELETE_PER_PACKET)
	{
		size_t n = std::min(ids.size() - start, (size_t)MAX_CONTAINER_DELETE_PER_PACKET);
		Packet* pkt = Packet::NetAlloc();
		W16(pkt, PT_SC_CONTAINER_DELETE);
		W8(pkt, (uint8_t)n);
		for (size_t i = start; i < start + n; i++) W32(pkt, ids[i]);
		SendTo(to, pkt);
	}
}

void BattleContent::AllHandles(std::vector<unsigned long long>& out) const
{
	out.clear();
	out.reserve(m_players.size());
	for (auto& kv : m_players)
		if (!kv.second->disconnecting) out.push_back(kv.first);
}

////////////////////////////////////////////////////////////////////////
// 송신 헬퍼
////////////////////////////////////////////////////////////////////////
void BattleContent::SendTo(GamePlayer* p, Packet* netPacket)
{
	m_server->SendPacketFastWithoutIOCount(p->sessionHandle, netPacket);
}

void BattleContent::Multicast(const std::vector<unsigned long long>& handles, Packet* packet)
{
	if (!handles.empty())
		m_server->SendPacketMulticast(const_cast<unsigned long long*>(handles.data()), (long)handles.size(), packet);
	Packet::Free(packet);
}

void BattleContent::CollectView(GamePlayer* center, GamePlayer* exclude, std::vector<GamePlayer*>& out) const
{
	out.clear();
	if (center->sectorX < 0) return;
	m_sectors.ForEachInView(center->sectorX, center->sectorY, m_cfg.viewSectorRadius, [&](GamePlayer* q) {
		if (q != exclude) out.push_back(q);
	});
}

void BattleContent::CollectViewOfSector(int sx, int sy, std::vector<unsigned long long>& out) const
{
	out.clear();
	m_sectors.ForEachInView(sx, sy, m_cfg.viewSectorRadius, [&](GamePlayer* q) {
		if (!q->disconnecting) out.push_back(q->sessionHandle);
	});
	m_sectors.ForEachObserverInView(sx, sy, m_cfg.viewSectorRadius, [&](GamePlayer* q) {
		if (!q->disconnecting) out.push_back(q->sessionHandle);
	});
}

void BattleContent::CollectRecipients(int sx, int sy, GamePlayer* exclude, std::vector<unsigned long long>& out) const
{
	out.clear();
	if (sx < 0) return;
	m_sectors.ForEachInView(sx, sy, m_cfg.viewSectorRadius, [&](GamePlayer* q) {
		if (q != exclude) out.push_back(q->sessionHandle);
	});
	m_sectors.ForEachObserverInView(sx, sy, m_cfg.viewSectorRadius, [&](GamePlayer* q) {
		if (q != exclude) out.push_back(q->sessionHandle);
	});
}

void BattleContent::Handles(const std::vector<GamePlayer*>& players, std::vector<unsigned long long>& out) const
{
	out.clear();
	out.reserve(players.size());
	for (GamePlayer* q : players) out.push_back(q->sessionHandle);
}

////////////////////////////////////////////////////////////////////////
// v13 곡사 · 폭발 · 넉백 (game-spec 25장)
////////////////////////////////////////////////////////////////////////
void BattleContent::HandleLob(GamePlayer* p, PayloadReader& r, uint32_t now)
{
	uint32_t shotSeq = r.U32();
	uint8_t weaponId = r.U8();
	float ox = r.F(), oz = r.F(), tx = r.F(), tz = r.F();
	r.U32();    // SendTimeMs (예약: 지금은 서버 수신 시각 기준)
	if (InWarResult()) return;
	if (p->rolling && TimeDiff(p->rollUntil, now) > 150) return;     // 구르는·밀려나는 중 (클라가 막는다)
	const WeaponDef* w = m_weapons.Find(weaponId);
	if (w == nullptr || !w->Explosive() || !(Finite(ox) && Finite(oz) && Finite(tx) && Finite(tz))) { CountCheat(p, now, VIOL_LOB_VALUE); return; }
	{
		float ex = ox - p->x, ez = oz - p->z;
		if (ex * ex + ez * ez > FIRE_ORIGIN_TOLERANCE * FIRE_ORIGIN_TOLERANCE) { CountCheat(p, now, VIOL_FIRE_ORIGIN); return; }
	}
	float ddx = tx - ox, ddz = tz - oz;
	float dist = sqrtf(ddx * ddx + ddz * ddz);
	if (dist > w->range + 0.5f) { CountCheat(p, now, VIOL_LOB_RANGE); return; }

	GunStats gs;                                     // v17 (33장)
	gs.damage = w->damage; gs.blastRadius = w->blastRadius;
	if (w->kind == WEAPON_KIND_LAUNCHER)
	{
		// 유탄 곡사: 장착 무기·탄창·연사 규칙은 CS_FIRE와 같다
		if (weaponId != p->weaponId) { CountCheat(p, now, VIOL_FIRE_WEAPON); return; }
		if (shotSeq <= p->lastShotSeq) { CountCheat(p, now, VIOL_FIRE_SEQ); return; }
		if (p->fireTokens < 1.0f) { CountCheat(p, now, VIOL_FIRE_RATE); return; }
		int si = SlotIndex(p->equipped);
		FinishReloadIfDone(p, now);
		if (w->magazineSize > 0 && (p->reloading || p->ammo[si] == 0)) { p->lastShotSeq = shotSeq; SendAmmo(p, p->equipped); return; }
		gs = StatsOf(p, p->equipped);
		if ((gs.fx & GUNFX_DIRECT_ONLY) || dist > std::min(w->range, VIEW_LOB_LIMIT - gs.blastRadius) + 0.5f) { p->lastShotSeq = shotSeq; p->ignoredHits++; return; }     // 직사포·곡사 최대 거리 (클라가 막는다)
		if (!SlotCooldownOk(p, si, gs.intervalMs, now)) { p->lastShotSeq = shotSeq; p->ignoredHits++; return; }
		if (w->magazineSize > 0) p->ammo[si]--;
		p->fireTokens -= 1.0f;
		p->lastShotSeq = shotSeq;
	}
	else
	{
		// 투척(수류탄·연막탄, v16 투척 칸): 칸의 종류·개수·간격 (어긋나면 위반으로 세지 않고 인벤토리로 보정)
		if (p->throwStack.Empty() || p->throwStack.id != weaponId || (p->lastThrowAt != 0 && TimeDiff(now, p->lastThrowAt) < m_cfg.throwCooldownMs - 150)) { SendInventory(p); return; }
		p->throwStack.count--;
		RefillThrow(p);
		p->lastThrowAt = now;
		SendInventory(p);
	}
	CancelBandage(p);
	ReleaseCapture(p);
	if (p->militiaStart) SetMilitia(p, 0);
	p->lastCombatMs = now;
	CancelRevivingBy(p, now);

	float lx, lz, hitY;
	bool hitWall;
	m_obstacles.LobLanding(ox, oz, p->y, tx, tz, lx, lz, hitY, hitWall);
	float ldist = sqrtf((lx - ox) * (lx - ox) + (lz - oz) * (lz - oz));
	uint16_t flight = LobFlightMs(ldist, w->range);
	float ly = m_obstacles.FloorAt((int)floorf(lx), (int)floorf(lz));
	// 2026-12-11: 유탄이 벽에 맞으면 맞은 높이에서 폭발. 수류탄은 벽 앞 바닥으로 떨어져 지연 뒤 폭발
	bool wallBurst = hitWall && w->kind == 1;
	if (wallBurst) ly = hitY - 0.3f;
	PendingBlast b{};
	b.at = now + flight + w->fuseMs;
	b.x = lx; b.z = lz; b.y = ly + 0.3f;
	b.shooterId = p->playerId; b.shooterTeam = p->team; b.weaponId = weaponId; b.shotSeq = shotSeq;
	b.direct = false; b.done = false; b.ignoreCover = -1;
	b.damage = gs.damage; b.radius = gs.blastRadius; b.fx = gs.fx; b.sticky = gs.sticky;
	m_blasts.push_back(b);

	std::vector<unsigned long long> hs;
	CollectRecipients(p->sectorX, p->sectorY, p, hs);
	if (!hs.empty())
	{
		Packet* pkt = Packet::Alloc();
		W16(pkt, PT_SC_LOB);
		W32(pkt, p->playerId);
		W8(pkt, weaponId);
		WF(pkt, ox); WF(pkt, oz); W8(pkt, EncodeY(p->y));
		WF(pkt, lx); WF(pkt, lz); W8(pkt, EncodeY(wallBurst ? hitY : ly));
		W32(pkt, now);
		W16(pkt, flight);
		W16(pkt, w->fuseMs);
		Multicast(hs, pkt);
	}
}

void BattleContent::DirectBlast(GamePlayer* p, uint32_t shotSeq, float hx, float hz, float hy, int coverId, uint32_t now)
{
	for (auto& b : m_blasts)
	{
		if (b.done || !b.direct || b.shooterId != p->playerId || b.shotSeq != shotSeq) continue;
		b.done = true;
		PendingBlast hit = b;
		hit.x = hx; hit.z = hz; hit.y = hy; hit.ignoreCover = coverId;
		Explode(hit, now);
		return;
	}
	// 이미 벽·사거리 끝에서 터졌으면 무시
}

void BattleContent::UpdateBlasts(uint32_t now)
{
	// Explode 안에서 m_blasts가 바뀌지 않으므로 인덱스로 돈다 (지난 것만)
	for (size_t i = 0; i < m_blasts.size(); i++)
	{
		if (m_blasts[i].done || TimeDiff(now, m_blasts[i].at) < 0) continue;
		m_blasts[i].done = true;
		PendingBlast b = m_blasts[i];
		Explode(b, now);
	}
	m_blasts.erase(std::remove_if(m_blasts.begin(), m_blasts.end(), [](const PendingBlast& b) { return b.done; }), m_blasts.end());
}

void BattleContent::Explode(const PendingBlast& b, uint32_t now)
{
	const WeaponDef* w = m_weapons.Find(b.weaponId);
	if (w == nullptr) return;
	const float R = std::max(0.5f, b.radius);
	if (w->kind == WEAPON_KIND_SMOKE) { CreateSmoke(b.x, b.z, b.y - 0.3f, R, now); return; }     // v16 연막: 피해·넉백 없음 (29.5)

	std::vector<unsigned long long> hs;
	CollectViewOfSector(MapConst::ToSectorX(b.x), MapConst::ToSectorZ(b.z), hs);
	if (!hs.empty())
	{
		Packet* pkt = Packet::Alloc();
		W16(pkt, PT_SC_EXPLOSION);
		W32(pkt, b.shooterId);
		W8(pkt, b.weaponId);
		WF(pkt, b.x); WF(pkt, b.z); W8(pkt, EncodeY(b.y));
		W8(pkt, (uint8_t)std::min(255.0f, R * 10.0f + 0.5f));
		Multicast(hs, pkt);
	}
	if (InWarResult() || BrNoCombat()) return;      // 결과 표시 중 피해 없음 (18.5), 생존전 대기실·결과 (26.1)

	struct Hit { GamePlayer* p; uint16_t dmg; float kx, kz, push; };
	std::vector<Hit> hits;
	for (auto& kv : m_players)
	{
		GamePlayer* v = kv.second;
		if (!v->InWorld() || v->disconnecting || v->Falling()) continue;
		float dx = v->x - b.x, dz = v->z - b.z, dy = (v->y + 1.0f) - b.y;
		float d = sqrtf(dx * dx + dz * dz + dy * dy);
		if (d > R) continue;
		if (m_obstacles.SegmentBlocked(b.x, b.z, v->x, v->z, true, m_coverDestroyed.data(), b.ignoreCover)) continue;     // 벽 뒤는 피해 없음
		float k = 1.0f - (1.0f - m_cfg.blastMinMult) * (d / R);
		float dmg = (float)b.damage * k;
		if (v->playerId == b.shooterId) dmg *= m_cfg.selfBlastMult;
		float hd = sqrtf(dx * dx + dz * dz);
		Hit h{ v, (uint16_t)std::max(1.0f, dmg + 0.5f), 0, 0, m_cfg.knockbackMax * (1.0f - d / R) };
		if (hd > 0.05f) { h.kx = dx / hd; h.kz = dz / hd; }
		else { float a = v->aim * PI / 180.0f; h.kx = -cosf(a); h.kz = -sinf(a); }     // 바로 위: 바라보는 반대쪽으로
		hits.push_back(h);
	}
	GamePlayer* shooter = FindById(b.shooterId);
	for (auto& h : hits)
	{
		// 아군(같은 진영·자기 자신)도 피해를 입지만 처치·빈사 공로는 없다 (25.3)
		bool friendly = AlliedTeam(b.shooterTeam, b.shooterId, h.p);
		const uint16_t bonus = friendly ? (uint16_t)0 : DetonateBonus(h.p, b.fx);
		ApplyBlastDamage(b.shooterId, friendly ? nullptr : shooter, h.p, b.shotSeq, h.dmg, now, bonus);
		if (!friendly && shooter && h.p->IsAlive()) ApplyOnHit(shooter, h.p, bonus ? (uint8_t)(b.fx & ~GUNFX_INCENDIARY) : b.fx, b.sticky, now);
		if (h.p->InWorld() && !h.p->disconnecting && h.push >= 1.0f) Knockback(h.p, h.kx, h.kz, h.push, now);
	}
	// 파괴 가능 엄폐물
	for (const auto& c : m_obstacles.Covers())
	{
		if (c.id < m_coverDestroyed.size() && m_coverDestroyed[c.id]) continue;
		float d = m_obstacles.DistanceToCover(c.id, b.x, b.z);
		if (d > R) continue;
		float k = 1.0f - (1.0f - m_cfg.blastMinMult) * (d / R);
		DamageCover(c.id, (uint16_t)std::max(1.0f, b.damage * k + 0.5f), now);
	}
}

void BattleContent::ApplyBlastDamage(uint32_t shooterId, GamePlayer* credit, GamePlayer* victim, uint32_t shotSeq, uint16_t damage, uint32_t now, uint16_t bonus)
{
	// ApplyDamage와 같다. 다만 사수가 나갔을 수 있고(id만), 아군 폭발이면 credit = nullptr (빈사·처치 공로 없음)
	if (credit && credit != victim) { victim->lastAttackerId = credit->playerId; victim->lastAttackedAt = now; }
	damage = (uint16_t)(ArmorReduce(victim, damage) + bonus);     // v16 방탄복 (폭발 포함, 29.3)
	if (victim->IsDowned()) victim->downedHp = std::max(0.0f, victim->downedHp - (float)damage);
	else
	{
		uint16_t dealt = std::min(victim->hp, damage);
		if (credit) credit->damageDealt += dealt;
		victim->hp = (uint16_t)(victim->hp - dealt);
		victim->lastCombatMs = now;
		if (victim->militiaStart) SetMilitia(victim, 0);
	}
	if (credit) credit->lastCombatMs = now;

	std::vector<unsigned long long> hs;
	CollectRecipients(victim->sectorX, victim->sectorY, nullptr, hs);
	Packet* pkt = Packet::Alloc();
	W16(pkt, PT_SC_DAMAGE);
	W32(pkt, shooterId);
	W32(pkt, victim->playerId);
	W32(pkt, shotSeq);
	W16(pkt, damage);
	W16(pkt, victim->IsDowned() ? (uint16_t)ceilf(victim->downedHp) : victim->hp);
	Multicast(hs, pkt);

	if (victim->IsDowned())
	{
		if (victim->downedHp <= 0.0f) Kill(victim, FindById(victim->downedBy), now);
	}
	else if (victim->hp == 0)
		Down(victim, credit, now);
}

void BattleContent::Knockback(GamePlayer* p, float dirX, float dirZ, float dist, uint32_t now)
{
	// 도착점은 서버가 계산한다: StepMove (수평 0.25m 조각, 높이 규칙). 벽·물·높은 구조물 앞에서 멈추고 구조물 끝에서는 떨어진다
	const float footR = m_cfg.characterRadius - 0.1f;
	const int ms = std::max(50, m_cfg.knockbackMs);
	float sx = p->x, sz = p->z;
	float tx = Clampf(sx + dirX * dist, MapConst::MinPos, MapConst::MaxPosX);
	float tz = Clampf(sz + dirZ * dist, MapConst::MinPos, MapConst::MaxPosZ);
	ObstacleMap::VState s{ p->y, p->vy, p->air };
	float ex = sx, ez = sz;
	m_obstacles.StepMove(s, sx, sz, tx, tz, (float)ms / 1000.0f, footR, m_coverDestroyed.data(), m_hp, 0, &ex, &ez);

	CancelBandage(p);
	ReleaseCapture(p);
	if (p->IsAlive()) CancelRevivingBy(p, now);
	// 위치 이력: 클라 시간축(수신 - 지연)으로 시작 → 도착. 되감기 판정이 밀려나는 경로를 따른다
	uint32_t ht = now - (uint32_t)p->lastLagMs;
	if (p->history.Count() > 0 && (int32_t)(ht - p->history.LastTime()) <= 0) ht = p->history.LastTime() + 1;
	float vx = (ex - sx) * 1000.0f / ms, vz = (ez - sz) * 1000.0f / ms;
	p->history.Add(ht, sx, sz, vx, vz, p->y);
	p->history.Add(ht + (uint32_t)ms, ex, ez, 0, 0, s.y);
	p->x = ex; p->z = ez;
	p->vx = p->vz = 0;
	p->y = s.y; p->vy = s.vy; p->air = s.air;
	p->vClock = ht + (uint32_t)ms;
	// 밀려나는 동안의 CS_MOVE는 무시, 끝난 뒤 첫 이동은 도착점 기준 검사 (구르기 4.2와 같은 장치)
	p->rolling = true;
	p->rollUntil = now + (uint32_t)ms;
	p->rollCheckPending = true;
	p->lastMovedTime = p->rollUntil;
	p->lastMoveRecvAt = now;

	int nsx = MapConst::ToSectorX(p->x), nsy = MapConst::ToSectorZ(p->z);
	if (nsx != p->sectorX || nsy != p->sectorY)
		ChangeSector(p, nsx, nsy);

	std::vector<unsigned long long> hs;
	CollectRecipients(p->sectorX, p->sectorY, nullptr, hs);     // 본인 포함
	Packet* pkt = Packet::Alloc();
	W16(pkt, PT_SC_KNOCKBACK);
	W32(pkt, p->playerId);
	WF(pkt, sx); WF(pkt, sz); WF(pkt, ex); WF(pkt, ez);
	W32(pkt, ht);
	W16(pkt, (uint16_t)ms);
	W8(pkt, EncodeY(p->y));
	Multicast(hs, pkt);
}

////////////////////////////////////////////////////////////////////////
// v13 높이 · 점프 (game-spec 24장)
////////////////////////////////////////////////////////////////////////
uint32_t BattleContent::ClientTimeOf(uint32_t sendTime, uint32_t now, GamePlayer* p)
{
	int32_t lag = (int32_t)(now - sendTime);
	if (lag >= 0 && lag <= SEND_TIME_GARBAGE_MS)
	{
		p->lastLagMs = std::min(lag, SEND_TIME_MAX_LAG_MS);
		return sendTime;
	}
	return now - (uint32_t)p->lastLagMs;
}

float BattleContent::VerticalDt(const GamePlayer* p, uint32_t t) const
{
	if (p->vClock == 0) return 0;
	int32_t d = (int32_t)(t - p->vClock);
	if (d <= 0) return 0;
	if (d > 250) d = 250;
	return (float)d / 1000.0f;
}

void BattleContent::AdvanceVertical(GamePlayer* p, uint32_t t)
{
	if (p->air)
	{
		ObstacleMap::VState s{ p->y, p->vy, p->air };
		m_obstacles.StepMove(s, p->x, p->z, p->x, p->z, VerticalDt(p, t), m_cfg.characterRadius - 0.1f, m_coverDestroyed.data(), m_hp, 1000.0f);
		p->y = s.y; p->vy = s.vy; p->air = s.air;
	}
	if ((int32_t)(t - p->vClock) > 0 || p->vClock == 0) p->vClock = t;
}

void BattleContent::SendCorrect(GamePlayer* p, uint16_t seq)
{
	Packet* pkt = Packet::NetAlloc();
	W16(pkt, PT_SC_POSITION_CORRECT);
	WF(pkt, p->x); WF(pkt, p->z);
	W16(pkt, seq);
	SendTo(p, pkt);
}

void BattleContent::HandleJump(GamePlayer* p, PayloadReader& r, uint32_t now)
{
	float sx = r.F(), sz = r.F();
	uint32_t sendTime = r.U32();
	if (!(Finite(sx) && Finite(sz))) { CountMoveViolation(p, now, VIOL_JUMP_VALUE); return; }
	const uint32_t t = ClientTimeOf(sendTime, now, p);
	if (p->rolling && TimeDiff(now, p->rollUntil) < 0) { SendCorrect(p, 0); return; }        // 구르는 중: 무시 (위반 아님)
	AdvanceVertical(p, t);
	const float footR = m_cfg.characterRadius - 0.1f;
	if (p->air)
	{
		// 착지 직전(허용 오차 안)이면 착지로 본다. 더 높으면 공중 점프 → 거부 + 보정 (클라·서버 착지 시각 차이일 수 있어 세지 않음)
		float f = m_obstacles.FootFloor(p->x, p->z, footR);
		if (p->y - f <= m_cfg.heightTolerance) { p->y = f; p->vy = 0; p->air = false; }
		else
		{
			p->violationCounts[VIOL_JUMP_AIR] = (uint16_t)std::min(0xFFFF, p->violationCounts[VIOL_JUMP_AIR] + 1);
			SendCorrect(p, 0);
			return;
		}
	}
	float ex = sx - p->x, ez = sz - p->z;
	if (ex * ex + ez * ez > 9.0f) { SendCorrect(p, 0); CountMoveViolation(p, now, VIOL_JUMP_VALUE); return; }
	if (p->lastJumpAt != 0 && (int32_t)(t - p->lastJumpAt) < m_cfg.jumpCooldownMs - 100)
	{
		SendCorrect(p, 0);
		CountMoveViolation(p, now, VIOL_JUMP_COOLDOWN);
		return;
	}
	CancelBandage(p);
	p->air = true;
	p->vy = m_cfg.jumpVelocity;
	p->lastJumpAt = t;
	p->vClock = t;
	p->lastMoveRecvAt = now;

	std::vector<unsigned long long> hs;
	CollectRecipients(p->sectorX, p->sectorY, p, hs);
	if (!hs.empty())
	{
		Packet* pkt = Packet::Alloc();
		W16(pkt, PT_SC_JUMP);
		W32(pkt, p->playerId);
		W32(pkt, t);
		W8(pkt, EncodeY(p->y));
		Multicast(hs, pkt);
	}
}

void BattleContent::WriteCreateEntry(Packet* pkt, GamePlayer* p, uint8_t flags) const
{
	W32(pkt, p->playerId);
	WName(pkt, p->name, NAME_LEN);
	WF(pkt, p->x); WF(pkt, p->z); WF(pkt, p->vx); WF(pkt, p->vz); WF(pkt, p->aim);
	W16(pkt, p->hp); W16(pkt, p->maxHp);
	W8(pkt, p->weaponId);
	W8(pkt, (uint8_t)(flags | (p->team ? CREATE_FLAG_TEAM_R : 0) | (p->IsDowned() ? CREATE_FLAG_DOWNED : 0) | (p->Falling() ? CREATE_FLAG_FALLING : 0)));     // bit0 스폰, bit1 진영 R, bit2 빈사 (v9), bit3 낙하 (v14)
	W8(pkt, EncodeY(p->y));     // v13 발 높이
}

void BattleContent::SendCreateList(GamePlayer* to, const std::vector<GamePlayer*>& list)
{
	for (size_t start = 0; start < list.size(); start += MAX_CREATE_PER_PACKET)
	{
		size_t n = std::min(list.size() - start, (size_t)MAX_CREATE_PER_PACKET);
		Packet* pkt = Packet::NetAlloc();
		W16(pkt, PT_SC_CREATE_CHARACTERS);
		W8(pkt, (uint8_t)n);
		for (size_t i = start; i < start + n; i++) WriteCreateEntry(pkt, list[i]);
		SendTo(to, pkt);
	}
}

void BattleContent::SendDeleteList(GamePlayer* to, const std::vector<GamePlayer*>& list)
{
	for (size_t start = 0; start < list.size(); start += MAX_DELETE_PER_PACKET)
	{
		size_t n = std::min(list.size() - start, (size_t)MAX_DELETE_PER_PACKET);
		Packet* pkt = Packet::NetAlloc();
		W16(pkt, PT_SC_DELETE_CHARACTERS);
		W8(pkt, (uint8_t)n);
		for (size_t i = start; i < start + n; i++) W32(pkt, list[i]->playerId);
		SendTo(to, pkt);
	}
}

Packet* BattleContent::BuildCreateOne(GamePlayer* p, uint8_t flags) const
{
	Packet* pkt = Packet::Alloc();
	W16(pkt, PT_SC_CREATE_CHARACTERS);
	W8(pkt, 1);
	WriteCreateEntry(pkt, p, flags);
	return pkt;
}

Packet* BattleContent::BuildDeleteOne(GamePlayer* p) const
{
	Packet* pkt = Packet::Alloc();
	W16(pkt, PT_SC_DELETE_CHARACTERS);
	W8(pkt, 1);
	W32(pkt, p->playerId);
	return pkt;
}

Packet* BattleContent::BuildRanking(const std::vector<RankEntry>& top) const
{
	Packet* pkt = Packet::Alloc();
	W16(pkt, PT_SC_RANKING_TOP3);
	W8(pkt, (uint8_t)top.size());
	for (size_t i = 0; i < top.size(); i++)
	{
		GamePlayer* p = FindById(top[i].id);
		char16_t emptyName[NAME_LEN] = {};
		W8(pkt, (uint8_t)(i + 1));
		W32(pkt, top[i].id);
		WName(pkt, p ? p->name : emptyName, NAME_LEN);
		W32(pkt, top[i].score);
		W8(pkt, p ? p->team : 0);      // v8
	}
	return pkt;
}

GamePlayer* BattleContent::FindById(uint32_t id) const
{
	auto it = m_byId.find(id);
	return it == m_byId.end() ? nullptr : it->second;
}

////////////////////////////////////////////////////////////////////////
// v10 탄창 · 예열 · 진열대 · 이동속도 (game-spec 20장)
////////////////////////////////////////////////////////////////////////
const WeaponDef* BattleContent::SlotWeapon(const GamePlayer* p, uint8_t slot) const
{
	const uint8_t id = GunIdOf(p, slot);
	return id ? m_weapons.Find(id) : nullptr;
}

void BattleContent::RefillAmmo(GamePlayer* p)
{
	const WeaponDef* s = SlotWeapon(p, SLOT_SPECIAL);
	const WeaponDef* b = SlotWeapon(p, SLOT_PISTOL);
	p->ammo[0] = s ? s->magazineSize : 0;
	p->ammo[1] = b ? b->magazineSize : 0;
	const WeaponDef* m = SlotWeapon(p, SLOT_MAIN2);
	p->ammo[2] = m ? m->magazineSize : 0;
	CancelReload(p);
}

void BattleContent::SendAmmo(GamePlayer* p, uint8_t slot)
{
	if (p->disconnecting) return;
	const WeaponDef* w = SlotWeapon(p, slot);
	Packet* pkt = Packet::NetAlloc();
	W16(pkt, PT_SC_AMMO);
	W8(pkt, w ? w->id : 0);
	W16(pkt, p->ammo[SlotIndex(slot)]);
	W32(pkt, (p->reloading && p->reloadSlot == slot) ? p->reloadUntil + 150 : 0);    // 클라 기준 끝 시각 (서버는 150ms 여유)
	SendTo(p, pkt);
}

/// 2026-12-12 무기별 쿨타임 (탄창 대신, weapons.txt intervalMs): 슬롯마다 따로 돌아서 1<->2 교체로 긴 쿨타임을 건너뛸 수 없다.
/// 쿨타임 400ms 이상 무기만 본다 (짧은 무기는 사격 토큰이 맡는다). 도착 시각 흔들림으로 예정보다 250ms까지 일찍 온 것은 받는다.
/// 통과하면 다음 가능 시각을 정한다. 실패는 위반이 아니라 버림 (SC_AMMO 보정처럼)
bool BattleContent::SlotCooldownOk(GamePlayer* p, int si, int intervalMs, uint32_t now)
{
	if (intervalMs < 400 || si < 0 || si > 2) return true;
	const int32_t tol = 250;
	if (TimeDiff(now, p->slotReadyAt[si]) < -tol) return false;
	uint32_t base = TimeDiff(p->slotReadyAt[si], now) > 0 ? p->slotReadyAt[si] : now;     // 일찍 온 만큼은 다음 예정에서 이어 간다
	p->slotReadyAt[si] = base + (uint32_t)intervalMs;
	return true;
}

void BattleContent::FinishReloadIfDone(GamePlayer* p, uint32_t now)
{
	if (!p->reloading || TimeDiff(now, p->reloadUntil) < 0) return;
	const WeaponDef* w = SlotWeapon(p, p->reloadSlot);
	p->ammo[SlotIndex(p->reloadSlot)] = w ? w->magazineSize : 0;
	CancelReload(p);
}

void BattleContent::HandleReload(GamePlayer* p, uint8_t weaponId, uint32_t now)
{
	const WeaponDef* w = SlotWeapon(p, p->equipped);
	if (!w || w->magazineSize == 0) return;
	if (weaponId != w->id) { SendAmmo(p, p->equipped); return; }
	FinishReloadIfDone(p, now);
	if (p->reloading) return;
	int si = SlotIndex(p->equipped);
	if (p->ammo[si] >= w->magazineSize) { SendAmmo(p, p->equipped); return; }
	p->reloading = true;
	p->reloadSlot = p->equipped;
	p->reloadUntil = now + (uint32_t)std::max(0, (int)w->reloadMs - 150);
	StopSpin(p);
}

void BattleContent::StopSpin(GamePlayer* p)
{
	if (!p->spinning) return;
	p->spinning = false;
	if (!p->InWorld()) return;
	std::vector<unsigned long long> hs;
	CollectRecipients(p->sectorX, p->sectorY, p, hs);
	if (hs.empty()) return;
	Packet* pkt = Packet::Alloc();
	W16(pkt, PT_SC_SPIN);
	W32(pkt, p->playerId);
	W8(pkt, 0);
	Multicast(hs, pkt);
}

void BattleContent::HandleSpin(GamePlayer* p, uint8_t on, uint32_t now)
{
	if (!on) { StopSpin(p); return; }
	const WeaponDef* w = SlotWeapon(p, p->equipped);
	if (!w || w->spinUpMs == 0 || p->spinning) return;
	FinishReloadIfDone(p, now);
	if (p->reloading || p->rolling) return;
	p->spinning = true;
	p->spinStart = now;
	std::vector<unsigned long long> hs;
	CollectRecipients(p->sectorX, p->sectorY, p, hs);
	if (hs.empty()) return;
	Packet* pkt = Packet::Alloc();
	W16(pkt, PT_SC_SPIN);
	W32(pkt, p->playerId);
	W8(pkt, 1);
	Multicast(hs, pkt);
}

// 본진 진열대 (20.3): 우리 본진 부활 거점 rack_range 안에서 특수 무기를 가져간다 (무한, 탄창 가득)
void BattleContent::HandleTakeRack(GamePlayer* p, uint8_t weaponId, uint32_t now)
{
	// v16 (29.6): 진열대에 방탄복·가방·투척(연막탄)도 있다. weaponId = 아이템 id
	const ItemDef* item = Item(weaponId);
	const WeaponDef* w = m_weapons.Find(weaponId);
	bool gear = item && (item->cat == ITEM_CAT_THROW || item->cat == ITEM_CAT_VEST || item->cat == ITEM_CAT_BAG);
	if (w && p->specialWeaponId != weaponId) { for (int k = 0; k < ACC_SLOTS; k++) if (p->accW1[k] && !gear && w->slot == SLOT_SPECIAL && !m_br && !InWarResult()) { AddToInventory(p, p->accW1[k], 1); p->accW1[k] = 0; } }     // v17: 끼운 악세서리는 인벤토리로
	if ((!gear && (!w || w->slot != SLOT_SPECIAL)) || InWarResult() || m_br) { SendInventory(p); return; }     // 생존전에는 진열대 없음
	// v10.1: 같은 무기를 다시 집으면 탄창·붕대만 채운다 (붕대도 보급, 20.3)
	bool near_ = false;
	const float lim = m_cfg.rackRange + 0.5f;
	for (const auto& sp : m_obstacles.SpawnPoints())
	{
		if (sp.region != War::BasePoint(p->team)) continue;
		float dx = sp.x - p->x, dz = sp.z - p->z;
		if (dx * dx + dz * dz <= lim * lim) { near_ = true; break; }
	}
	if (!near_) { SendInventory(p); return; }
	if (gear)
	{
		if (item->cat == ITEM_CAT_THROW) SetThrow(p, item->id, item->stack);
		else if (item->cat == ITEM_CAT_VEST) { p->vest.Clear(); p->vest.id = item->id; p->vest.count = 1; p->vest.dur = item->v2; }
		else { p->bag.Clear(); p->bag.id = item->id; p->bag.count = 1; }
		SendInventory(p);
		return;
	}
	if (p->specialWeaponId != weaponId || p->equipped != SLOT_SPECIAL)
	{
		CancelBandage(p);
		CancelReload(p);
		StopSpin(p);
	}
	EnsureItem(p, m_weapons.Items().BandageId(), m_cfg.maxBandages);     // 붕대 보급 (20.3)
	if (const WeaponDef* g = m_weapons.Throwable(); g && (p->throwStack.Empty() || p->throwStack.id == g->id)) SetThrow(p, g->id, m_cfg.respawnGrenades);     // v13 수류탄
	p->specialWeaponId = weaponId;
	p->specialDurability = w->durability;
	p->equipped = SLOT_SPECIAL;
	p->weaponId = weaponId;
	p->ammo[0] = w->magazineSize;
	OnGunChanged(p);
	SendInventory(p);
	(void)now;
}

float BattleContent::MilitiaMult(const GamePlayer* p, uint32_t at) const
{
	if (!p->militiaStart || m_cfg.militiaMs <= 0) return 1.0f;
	int el = std::max(0, TimeDiff(at, p->militiaStart));
	float k = 1.0f - (float)el / (float)m_cfg.militiaMs;
	return k > 0 ? 1.0f + m_cfg.militiaBonus * k : 1.0f;
}

// 최대 이동속도 배율: 무기 배율 × 민병대(400ms 전 값 = 지연 여유). 배율이 갑자기 줄면(무기 전환·민병대 끝) 600ms 동안 이전 값 허용
float BattleContent::AllowedSpeedMult(GamePlayer* p, uint32_t now)
{
	const float gun = m_weapons.Find(p->weaponId) ? StatsOf(p, p->equipped).moveMult : 1.0f;     // v17 기동 타격 포함
	float cur = gun * GearWalkMult(p) * MilitiaMult(p, now - 700);
	if (cur < p->lastSpeedMult - 0.01f)
	{
		p->speedMultHold = p->lastSpeedMult;
		p->speedMultHoldUntil = now + 1000;
	}
	p->lastSpeedMult = cur;
	if (TimeDiff(now, p->speedMultHoldUntil) < 0) return std::max(cur, p->speedMultHold);
	return cur;
}

void BattleContent::SetMilitia(GamePlayer* p, uint32_t start)
{
	if (p->militiaStart == start) return;
	p->militiaStart = start;
	if (!p->InWorld()) return;
	std::vector<unsigned long long> hs;
	CollectRecipients(p->sectorX, p->sectorY, nullptr, hs);
	if (hs.empty()) return;
	Packet* pkt = Packet::Alloc();
	W16(pkt, PT_SC_MILITIA);
	W32(pkt, p->playerId);
	W32(pkt, start);
	Multicast(hs, pkt);
}
