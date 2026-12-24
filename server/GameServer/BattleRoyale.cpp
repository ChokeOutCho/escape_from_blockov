////////////////////////////////////////////////////////////////////////
// BattleContent v14: 생존전(배틀로얄) 방 (game-spec 26장, 설계 claude/br-mode-design.md 3장)
// BattleContent.cpp와 같은 클래스. Content 단일 스레드에서만 실행된다.
// 예외: m_brPhaseShared(EntryContent가 예약할 때 읽음), s_dummyHub(EntryContent가 등록).
//
// 흐름: 대기실(피해 없음) -> 비행기(관전자로 경로를 따라감, F로 뛰어내림) -> 낙하(판정 없음, 수평 이동만)
//       -> 착지 -> 자기장 단계 -> 마지막 1명 -> 결과 -> 대기실(전원 다시 대기실로)
// 솔로만 (스쿼드·기절은 5단계). 시작 무장은 br_weapon_id (맨손·파밍은 4단계)
////////////////////////////////////////////////////////////////////////
#include "BattleContent.h"
#include <cmath>
#include <algorithm>

namespace
{
	const float BR_PI = 3.14159265358979f;
	float BrClamp(float v, float lo, float hi) { return v < lo ? lo : (v > hi ? hi : v); }
	const int BR_STATE_MIN_MS = 200;        // 인원 변화 방송 최소 간격
	const int BR_FILL_INTERVAL_MS = 3000;   // 더미 요청 간격
	const int BR_PLANE_OBS_MS = 300;        // 비행기 관전 기준점 갱신 간격
	const int BR_START_LEAD_MS = 1000;      // SC_BR_START 뒤 비행 시작까지 (클라 준비)
	const int BR_LAST_ATTACKER_MS = 10000;  // 자기장 사망의 처치자 인정 시간
}

void BattleContent::BrBegin()
{
	m_brPhase = BR_PHASE_LOBBY;
	m_brPhaseShared.store(BR_PHASE_LOBBY);
	m_brPhaseEnd = 0;
	m_zoneStage = -1;
	m_zoneNextAt = 0;
	GameLog("[room %d] battle royale room (capacity %d, lobby %dms, zone stages %d)", m_roomNo, m_cfg.brCapacity, m_cfg.brLobbyMs, (int)m_cfg.brZone.size());
}

int BattleContent::BrHumans() const
{
	int n = 0;
	for (auto& kv : m_players)
		if (!kv.second->isDummy && !kv.second->disconnecting) n++;
	return n;
}

void BattleContent::BrLobbySpawn(float& outX, float& outZ)
{
	if (m_cfg.testMode) { ChooseTestSpawn(outX, outZ); return; }
	std::uniform_real_distribution<float> ang(0, 2 * BR_PI), u(0.0f, 1.0f);
	float a = ang(m_rng), d = sqrtf(u(m_rng)) * std::max(0.0f, m_cfg.brLobbyRadius);
	outX = BrClamp(m_cfg.brLobbyX + cosf(a) * d, MapConst::MinPos, MapConst::MaxPosX);
	outZ = BrClamp(m_cfg.brLobbyZ + sinf(a) * d, MapConst::MinPos, MapConst::MaxPosZ);
	if (!m_obstacles.FindFree(outX, outZ, m_cfg.characterRadius + 0.5f, 60.0f))
		GameLog("[room %d] no free lobby position near (%.1f, %.1f)", m_roomNo, outX, outZ);
}

// 생존전 무장 (필드만 바꾼다. 패킷은 호출자가: 입장 시퀀스·SC_RESPAWN 뒤 SendInventory)
void BattleContent::BrLoadout(GamePlayer* p, uint32_t now)
{
	int wid = m_cfg.brWeaponId >= 0 ? m_cfg.brWeaponId : m_cfg.defaultWeaponId;
	if (!m_weapons.Find((uint8_t)wid)) wid = m_cfg.defaultWeaponId;
	GiveBrLoadout(p);         // v16 (29장): 장비·인벤토리 초기화 + 붕대·br_grenades·br_start_items
	if (const WeaponDef* pw = m_weapons.Find((uint8_t)wid); pw && pw->slot != SLOT_SPECIAL && !pw->Thrown()) p->pistolId = (uint8_t)wid;
	if (p->specialWeaponId == 0) { p->weaponId = (uint8_t)wid; p->equipped = SLOT_PISTOL; }
	RefillAmmo(p);
	p->brStage = BR_STAGE_NONE;
	p->fallUntil = 0;
	p->autoDropAt = 0;
	p->lastAttackerId = 0;
	p->lastAttackedAt = 0;
	p->zoneDamageAcc = 0;
	(void)now;
}

void BattleContent::BrOnEnter(GamePlayer* p, uint32_t now)
{
	std::vector<unsigned long long> self{ p->sessionHandle };
	SendBrState(self);
	SendZone(self);
	m_brStateDirty = true;
	if (p->brStage == BR_STAGE_OUT)
	{
		// 판이 이미 시작됨: 교전 중인 플레이어 관전 (다음 판에 대기실로)
		uint32_t t = PickCombatTarget(p, 0, now);
		if (t) SetSpectate(p, t);
	}
}

// 퇴장(OnRelease): 판 중에 살아 있던 참가자면 탈락으로 센다
void BattleContent::BrOnLeave(GamePlayer* p, uint32_t now)
{
	m_brStateDirty = true;
	if ((m_brPhase == BR_PHASE_PLANE || m_brPhase == BR_PHASE_RUNNING) && p->brStage != BR_STAGE_OUT)
	{
		p->brStage = BR_STAGE_OUT;
		m_brAlive = std::max(0, m_brAlive - 1);
		GameLog("[room %d] br %u player %u left (alive %d)", m_roomNo, m_brMatchId, p->playerId, m_brAlive);
	}
	(void)now;
}

////////////////////////////////////////////////////////////////////////
// 틱
////////////////////////////////////////////////////////////////////////
void BattleContent::UpdateBR(float dt, uint32_t now)
{
	(void)dt;
	std::vector<unsigned long long> hs;
	switch (m_brPhase)
	{
	case BR_PHASE_LOBBY:
	{
		int n = 0;
		for (auto& kv : m_players) if (!kv.second->disconnecting) n++;
		// br_min_humans 0 = 더미만으로도 판을 돌린다 (빈 방에서도 카운트다운·채우기 요청, 스트레스 테스트용)
		bool canCount = m_cfg.brMinHumans <= 0 || (n > 0 && BrHumans() >= m_cfg.brMinHumans);
		if (!canCount)
		{
			if (m_brPhaseEnd) { m_brPhaseEnd = 0; m_brStateDirty = true; }
			break;
		}
		if (!m_brPhaseEnd)
		{
			m_brPhaseEnd = now + (uint32_t)std::max(0, m_cfg.brLobbyMs);
			if (m_brPhaseEnd == 0) m_brPhaseEnd = 1;
			m_brStateDirty = true;
			m_brLastFillReq = 0;
		}
		if (n >= m_cfg.brCapacity && TimeDiff(m_brPhaseEnd, now) > m_cfg.brFullStartMs)
		{
			m_brPhaseEnd = now + (uint32_t)std::max(0, m_cfg.brFullStartMs);
			m_brStateDirty = true;
		}
		// 빈자리 채우기 (26.1): 더미 허브에 남은 자리만큼 요청. 넘치게 들어온 더미는 예약에서 거절된다
		unsigned long long hub = s_dummyHub.load();
		if (m_cfg.brFill && hub && !m_cfg.dummyToken.empty() && (m_brLastFillReq == 0 || TimeDiff(now, m_brLastFillReq) >= BR_FILL_INTERVAL_MS))
		{
			m_brLastFillReq = now ? now : 1;
			int need = m_cfg.brCapacity - Reserved();
			if (need > 0)
			{
				Packet* pkt = Packet::Alloc();
				W16(pkt, PT_SC_BR_FILL_REQUEST);
				W8(pkt, (uint8_t)m_roomNo);
				W8(pkt, (uint8_t)std::min(need, 255));
				m_server->SendPacket(hub, pkt);
				Packet::Free(pkt);
			}
		}
		if (TimeDiff(now, m_brPhaseEnd) >= 0)
		{
			if (n >= 2) BrStartMatch(now);
			else { m_brPhaseEnd = now + (uint32_t)std::max(1000, m_cfg.brLobbyMs); m_brStateDirty = true; }    // 혼자면 다시 기다림
		}
		break;
	}
	case BR_PHASE_PLANE:
	case BR_PHASE_RUNNING:
	{
		// 비행기: 자동 낙하 + 관전 기준점을 비행기 아래로
		bool anyPlane = false;
		bool moveObs = TimeDiff(now, m_brLastPlaneObs) >= BR_PLANE_OBS_MS;
		if (moveObs) m_brLastPlaneObs = now;
		float px, pz;
		BrPlanePos(now, px, pz);
		for (auto& kv : m_players)
		{
			GamePlayer* p = kv.second;
			if (p->brStage != BR_STAGE_PLANE || p->disconnecting) continue;
			if (TimeDiff(now, p->autoDropAt) >= 0 || TimeDiff(now, m_planeEndMs) >= 0) { BrDrop(p, now); continue; }
			anyPlane = true;
			if (moveObs) MoveObserver(p, MapConst::ToSectorX(px), MapConst::ToSectorZ(pz));
		}
		if (m_brPhase == BR_PHASE_PLANE && !anyPlane && TimeDiff(now, m_brStartMs) >= 0)
		{
			m_brPhase = BR_PHASE_RUNNING;
			m_brPhaseShared.store(BR_PHASE_RUNNING);
			m_brStateDirty = true;
		}
		if (m_zoneNextAt && TimeDiff(now, m_zoneNextAt) >= 0) BrNextZone(now);
		if (TimeDiff(now, m_brLastZoneTick) >= 1000) { m_brLastZoneTick = now; UpdateZoneDamage(now); }
		if (m_brAlive <= 1)
		{
			GamePlayer* winner = nullptr;
			for (auto& kv : m_players)
				if (kv.second->brStage != BR_STAGE_OUT && !kv.second->disconnecting) { winner = kv.second; break; }
			BrEndMatch(winner, now);
		}
		break;
	}
	case BR_PHASE_END:
		if (TimeDiff(now, m_brPhaseEnd) >= 0) BrResetToLobby(now);
		break;
	}

	if (m_brStateDirty && TimeDiff(now, m_brLastStateSend) >= BR_STATE_MIN_MS)
	{
		m_brStateDirty = false;
		m_brLastStateSend = now;
		AllHandles(hs);
		SendBrState(hs);
	}
}

////////////////////////////////////////////////////////////////////////
// 판 시작 · 비행기 · 낙하
////////////////////////////////////////////////////////////////////////
void BattleContent::BrStartMatch(uint32_t now)
{
	m_brMatchId++;
	m_brPhase = BR_PHASE_PLANE;
	m_brPhaseShared.store(BR_PHASE_PLANE);
	m_brPhaseEnd = 0;
	std::vector<unsigned long long> hs;
	AllHandles(hs);
	ResetWorldObjects(hs);
	m_blasts.clear();

	// 비행 경로: 맵 가운데 근처의 한 점을 지나는 무작위 방향 직선, 맵 경계에서 경계까지 (26.2)
	const float W = MapConst::WorldW, H = MapConst::WorldH;
	std::uniform_real_distribution<float> u(-1.0f, 1.0f), ang(0, 2 * BR_PI);
	float cx = W * 0.5f + u(m_rng) * W * 0.2f, cz = H * 0.5f + u(m_rng) * H * 0.2f;
	float a = ang(m_rng), dx = cosf(a), dz = sinf(a);
	float tmin = -1e9f, tmax = 1e9f;
	auto slab = [&](float o, float d, float lo, float hi) {
		if (fabsf(d) < 1e-5f) return;
		float t1 = (lo - o) / d, t2 = (hi - o) / d;
		if (t1 > t2) std::swap(t1, t2);
		tmin = std::max(tmin, t1); tmax = std::min(tmax, t2);
	};
	slab(cx, dx, 1.0f, W - 1.0f);
	slab(cz, dz, 1.0f, H - 1.0f);
	m_planeAX = cx + dx * tmin; m_planeAZ = cz + dz * tmin;
	m_planeBX = cx + dx * tmax; m_planeBZ = cz + dz * tmax;
	float len = tmax - tmin;
	uint32_t dur = (uint32_t)(len / std::max(1.0f, m_cfg.brPlaneSpeed) * 1000.0f);
	m_brStartMs = now + BR_START_LEAD_MS;
	m_planeEndMs = m_brStartMs + dur;
	m_brLastPlaneObs = 0;

	int psx = MapConst::ToSectorX(m_planeAX), psy = MapConst::ToSectorZ(m_planeAZ);
	std::uniform_real_distribution<float> frac(0.15f, 0.85f);
	int count = 0;
	for (auto& kv : m_players)
	{
		GamePlayer* p = kv.second;
		if (p->disconnecting) continue;
		int osx, osy;
		if (p->InWorld())
		{
			CancelRevivingBy(p, now);
			osx = p->sectorX; osy = p->sectorY;
			RemoveFromWorld(p);
		}
		else
		{
			osx = p->obsX; osy = p->obsY;
			m_sectors.RemoveObserver(p);
		}
		ResetForRespawn(p, now);
		BrLoadout(p, now);
		if (p->isDummy && m_cfg.brDummyGuns) BrDummyGun(p);     // v17: 더미는 줍지 않으므로 무작위 주무기로 시작
		p->score = 0; p->kills = 0; p->damageDealt = 0;
		p->state = PlayerState::Dead;           // 비행기 = 세계에 없음 (관전자)
		p->brStage = BR_STAGE_PLANE;
		p->brMatchStart = m_brStartMs;
		p->deathSx = psx; p->deathSy = psy;
		float f = p->isDummy ? frac(m_rng) : BrClamp(m_cfg.brAutoDropFrac, 0.0f, 1.0f);
		p->autoDropAt = m_brStartMs + (uint32_t)(dur * f);
		SendViewDiffTo(p, osx, osy, psx, psy);
		m_sectors.AddObserver(p, psx, psy);
		count++;
	}
	// v17 (33.7): 바닥 아이템 배치 -> 비행기 출발 지점 주변 것부터 보낸다. 바뀐 인벤토리도
	SpawnLoot(now);
	for (auto& kv : m_players)
	{
		GamePlayer* p = kv.second;
		if (p->disconnecting) continue;
		SendGroundDiff(p, -1, -1, psx, psy);
		SendInventory(p);
	}
	m_brTotal = m_brAlive = count;

	// 자기장: 맵 전체를 덮는 원에서 시작, 첫 공지 = 비행 끝 + 낙하 시간 (26.3)
	m_zoneStage = -1;
	m_zoneCX = m_zoneNX = W * 0.5f; m_zoneCZ = m_zoneNZ = H * 0.5f;
	m_zoneR = m_zoneNR = sqrtf(W * W + H * H) * 0.5f + 5.0f;
	m_zoneShrinkStart = m_zoneShrinkEnd = 0;
	m_zoneDps = 0;
	m_zoneNextAt = m_planeEndMs + (uint32_t)std::max(0, m_cfg.brFallMs) + (uint32_t)std::max(0, m_cfg.brZoneFirstMs);
	if (m_zoneNextAt == 0) m_zoneNextAt = 1;
	m_brLastZoneTick = now;

	SendBrStart(hs);
	SendBrState(hs);
	SendZone(hs);
	m_brStateDirty = false;
	m_brLastStateSend = now;
	GameLog("[room %d] br %u start: %d players (%d humans), plane (%.0f,%.0f)->(%.0f,%.0f) %ums", m_roomNo, m_brMatchId, count, BrHumans(),
		m_planeAX, m_planeAZ, m_planeBX, m_planeBZ, dur);
}

void BattleContent::BrPlanePos(uint32_t t, float& x, float& z) const
{
	float k = 0;
	int32_t span = TimeDiff(m_planeEndMs, m_brStartMs);
	if (span > 0) k = BrClamp((float)TimeDiff(t, m_brStartMs) / (float)span, 0.0f, 1.0f);
	x = m_planeAX + (m_planeBX - m_planeAX) * k;
	z = m_planeAZ + (m_planeBZ - m_planeAZ) * k;
}

void BattleContent::HandleBrDrop(GamePlayer* p, uint32_t now)
{
	if (p->brStage != BR_STAGE_PLANE) return;
	if (m_brPhase != BR_PHASE_PLANE && m_brPhase != BR_PHASE_RUNNING) return;
	if (TimeDiff(now, m_brStartMs) < 0) return;     // 아직 이륙 전
	BrDrop(p, now);
}

void BattleContent::BrDrop(GamePlayer* p, uint32_t now)
{
	float x, z;
	BrPlanePos(now, x, z);
	x = BrClamp(x, MapConst::MinPos, MapConst::MaxPosX);
	z = BrClamp(z, MapConst::MinPos, MapConst::MaxPosZ);
	int osx = p->obsX, osy = p->obsY;
	m_sectors.RemoveObserver(p);
	p->state = PlayerState::Alive;
	p->brStage = BR_STAGE_FALLING;
	p->fallUntil = now + (uint32_t)std::max(0, m_cfg.brFallMs);
	p->x = x; p->z = z;
	p->y = 0; p->vy = 0; p->air = false; p->vClock = 0;
	p->vx = p->vz = 0;
	p->moveBudget = 0;
	p->rolling = p->rollCheckPending = false;
	p->history.Clear();
	p->RecordHistory(now);
	p->lastMoveRecvAt = now;
	p->lastMovedTime = now;
	p->spectateTarget = 0;
	int nsx = MapConst::ToSectorX(x), nsy = MapConst::ToSectorZ(z);
	SendViewDiffTo(p, osx, osy, nsx, nsy);
	m_sectors.Add(p, nsx, nsy);

	std::vector<unsigned long long> hs;
	CollectRecipients(nsx, nsy, p, hs);
	if (!hs.empty()) Multicast(hs, BuildCreateOne(p));     // Flags bit3 낙하
	hs.clear();
	CollectRecipients(nsx, nsy, nullptr, hs);
	Packet* pkt = Packet::Alloc();
	W16(pkt, PT_SC_BR_DROP);
	W32(pkt, p->playerId);
	WF(pkt, x); WF(pkt, z);
	W32(pkt, p->fallUntil);
	Multicast(hs, pkt);
}

// 낙하 중 이동 (26.2): 벽·높이 판정 없음, 수평 속도 br_fall_speed, 맵 안
void BattleContent::HandleFallMove(GamePlayer* p, float px, float pz, float vx, float vz, float aim, uint16_t seq, uint32_t sendTime, uint32_t now)
{
	(void)sendTime;
	uint8_t viol = VIOL_NONE;
	if (!(std::isfinite(px) && std::isfinite(pz) && std::isfinite(vx) && std::isfinite(vz) && std::isfinite(aim))) viol = VIOL_MOVE_VALUE;
	float tx = px, tz = pz;
	if (!viol)
	{
		tx = BrClamp(px, MapConst::MinPos, MapConst::MaxPosX);
		tz = BrClamp(pz, MapConst::MinPos, MapConst::MaxPosZ);
		float speed = sqrtf(vx * vx + vz * vz);
		if (speed > m_cfg.brFallSpeed * 1.1f) { viol = VIOL_MOVE_SPEED; p->lastViolValue = speed; p->lastViolLimit = m_cfg.brFallSpeed * 1.1f; }
	}
	if (!viol)
	{
		float dx = tx - p->x, dz = tz - p->z, d = sqrtf(dx * dx + dz * dz);
		if (d > p->moveBudget + 0.5f) { viol = VIOL_MOVE_BUDGET; p->lastViolValue = d; p->lastViolLimit = p->moveBudget + 0.5f; }
		else p->moveBudget = std::max(0.0f, p->moveBudget - d);
	}
	if (viol)
	{
		SendCorrect(p, seq);
		CountMoveViolation(p, now, viol);
		return;
	}
	p->x = tx; p->z = tz;
	p->vx = vx; p->vz = vz;
	float a = fmodf(aim, 360.0f);
	p->aim = a < 0 ? a + 360.0f : a;
	p->lastMoveRecvAt = now;
	p->lastMovedTime = now;
	p->RecordHistory(now);
	int nsx = MapConst::ToSectorX(p->x), nsy = MapConst::ToSectorZ(p->z);
	if (nsx != p->sectorX || nsy != p->sectorY) ChangeSector(p, nsx, nsy);

	std::vector<unsigned long long> hs;
	CollectRecipients(p->sectorX, p->sectorY, p, hs);
	if (hs.empty()) return;
	Packet* pkt = Packet::Alloc();
	W16(pkt, PT_SC_MOVE);
	W32(pkt, p->playerId);
	WF(pkt, p->x); WF(pkt, p->z); WF(pkt, p->vx); WF(pkt, p->vz); WF(pkt, p->aim);
	W32(pkt, now);
	W8(pkt, 0);
	Multicast(hs, pkt);
}

// 착지 (26.2): 벽·물·구조물 위면 가장 가까운 빈 땅으로. 착지 직후 오는 낙하 중 이동은 구르기처럼 흡수하고 첫 이동만 위치 검사
void BattleContent::BrLand(GamePlayer* p, uint32_t now)
{
	p->brStage = BR_STAGE_NONE;
	p->fallUntil = 0;
	const float footR = m_cfg.characterRadius - 0.1f;
	if (m_obstacles.CircleBlockedAt(p->x, p->z, footR, 0, m_coverDestroyed.data(), m_hp))
	{
		float x = p->x, z = p->z;
		if (m_obstacles.FindFree(x, z, m_cfg.characterRadius + 0.5f, 80.0f)) { p->x = x; p->z = z; }
		else GameLog("[room %d] br landing: no free cell near (%.1f, %.1f)", m_roomNo, p->x, p->z);
	}
	p->y = 0; p->vy = 0; p->air = false; p->vClock = 0;
	p->vx = p->vz = 0;
	p->moveBudget = m_cfg.moveSpeed;
	p->rolling = true;
	p->rollUntil = now + 300;
	p->rollCheckPending = true;
	p->history.Clear();
	p->RecordHistory(now);
	p->lastMoveRecvAt = now;
	int nsx = MapConst::ToSectorX(p->x), nsy = MapConst::ToSectorZ(p->z);
	if (nsx != p->sectorX || nsy != p->sectorY) ChangeSector(p, nsx, nsy);

	std::vector<unsigned long long> hs;
	CollectRecipients(p->sectorX, p->sectorY, nullptr, hs);
	Packet* pkt = Packet::Alloc();
	W16(pkt, PT_SC_BR_LAND);
	W32(pkt, p->playerId);
	WF(pkt, p->x); WF(pkt, p->z);
	W8(pkt, EncodeY(p->y));
	Multicast(hs, pkt);
}

////////////////////////////////////////////////////////////////////////
// 자기장 (26.3)
////////////////////////////////////////////////////////////////////////
void BattleContent::BrZoneAt(uint32_t t, float& cx, float& cz, float& r) const
{
	if (m_zoneStage < 0 || TimeDiff(t, m_zoneShrinkStart) <= 0)
	{
		cx = m_zoneCX; cz = m_zoneCZ; r = m_zoneR;
		return;
	}
	int32_t span = TimeDiff(m_zoneShrinkEnd, m_zoneShrinkStart);
	float k = span > 0 ? BrClamp((float)TimeDiff(t, m_zoneShrinkStart) / (float)span, 0.0f, 1.0f) : 1.0f;
	cx = m_zoneCX + (m_zoneNX - m_zoneCX) * k;
	cz = m_zoneCZ + (m_zoneNZ - m_zoneCZ) * k;
	r = m_zoneR + (m_zoneNR - m_zoneR) * k;
}

void BattleContent::BrNextZone(uint32_t now)
{
	const auto& stages = m_cfg.brZone;
	int idx = m_zoneStage + 1;
	if (idx >= (int)stages.size()) { m_zoneNextAt = 0; return; }
	float cx, cz, r;
	BrZoneAt(now, cx, cz, r);
	const GameConfig::ZoneStage& st = stages[idx];
	float nr = std::max(0.0f, std::min(st.radius, r));

	// 다음 원: 현재 원 안에 완전히 (|d중심| <= R - R다음), 중심은 걸을 수 있는 땅, 원 안 땅 비율 >= br_zone_min_land
	auto walkable = [&](float x, float z) {
		int ix = (int)floorf(x), iz = (int)floorf(z);
		if (ix < 0 || iz < 0 || ix >= MapConst::WorldCellsX || iz >= MapConst::WorldCellsY) return false;
		uint8_t c = m_obstacles.At(ix, iz);
		return c == ObstacleMap::EMPTY || (c == ObstacleMap::LOW && m_obstacles.FloorAt(ix, iz) > 0);
	};
	std::uniform_real_distribution<float> u01(0.0f, 1.0f), ang(0, 2 * BR_PI);
	float bestX = cx, bestZ = cz, bestRatio = -1;
	for (int tryN = 0; tryN < 60; tryN++)
	{
		float a = ang(m_rng), d = sqrtf(u01(m_rng)) * std::max(0.0f, r - nr);
		float x = cx + cosf(a) * d, z = cz + sinf(a) * d;
		if (x < MapConst::MinPos || z < MapConst::MinPos || x > MapConst::MaxPosX || z > MapConst::MaxPosZ) continue;
		if (!walkable(x, z)) continue;
		float ratio = 1.0f;
		if (nr >= 2.0f)
		{
			int land = 0;
			const int SAMPLES = 64;
			for (int s = 0; s < SAMPLES; s++)
			{
				float sa = ang(m_rng), sd = sqrtf(u01(m_rng)) * nr;
				if (walkable(x + cosf(sa) * sd, z + sinf(sa) * sd)) land++;
			}
			ratio = (float)land / SAMPLES;
		}
		if (ratio > bestRatio) { bestRatio = ratio; bestX = x; bestZ = z; }
		if (ratio >= m_cfg.brZoneMinLand) break;
	}
	m_zoneStage = idx;
	m_zoneCX = cx; m_zoneCZ = cz; m_zoneR = r;
	m_zoneNX = bestX; m_zoneNZ = bestZ; m_zoneNR = nr;
	m_zoneShrinkStart = now + (uint32_t)std::max(0, st.waitMs);
	m_zoneShrinkEnd = m_zoneShrinkStart + (uint32_t)std::max(0, st.shrinkMs);
	m_zoneDps = std::max(0.0f, st.dps);
	m_zoneNextAt = (idx + 1 < (int)stages.size()) ? (m_zoneShrinkEnd ? m_zoneShrinkEnd : 1) : 0;
	std::vector<unsigned long long> hs;
	AllHandles(hs);
	SendZone(hs);
	GameLog("[room %d] br %u zone %d: (%.0f,%.0f) r%.0f -> (%.0f,%.0f) r%.0f land %.2f, dps %.1f", m_roomNo, m_brMatchId, idx,
		cx, cz, r, bestX, bestZ, nr, bestRatio, m_zoneDps);
}

// 1초마다: 지금 원 밖의 땅 위 플레이어에게 단계 피해 (낙하 중 제외). 처치자 = 10초 안 마지막 가해자
void BattleContent::UpdateZoneDamage(uint32_t now)
{
	if (m_zoneStage < 0 || m_zoneDps <= 0) return;
	float cx, cz, r;
	BrZoneAt(now, cx, cz, r);
	m_tmpPlayers.clear();
	for (auto& kv : m_players)
	{
		GamePlayer* p = kv.second;
		if (!p->InWorld() || p->disconnecting || p->Falling() || p->brStage == BR_STAGE_OUT) continue;
		float dx = p->x - cx, dz = p->z - cz;
		if (dx * dx + dz * dz <= r * r) continue;
		m_tmpPlayers.push_back(p);
	}
	std::vector<GamePlayer*> victims = m_tmpPlayers;
	for (GamePlayer* p : victims)
	{
		if (m_brAlive <= 1) break;      // 마지막 1명은 남긴다 (동시 사망으로 승자가 없어지지 않게)
		p->zoneDamageAcc += m_zoneDps;
		uint16_t dmg = (uint16_t)std::min(65535.0f, floorf(p->zoneDamageAcc));
		if (dmg == 0) continue;
		p->zoneDamageAcc -= dmg;
		uint16_t dealt = std::min(p->hp, dmg);
		p->hp = (uint16_t)(p->hp - dealt);
		CancelBandage(p);
		std::vector<unsigned long long> hs;
		CollectRecipients(p->sectorX, p->sectorY, nullptr, hs);
		Packet* pkt = Packet::Alloc();
		W16(pkt, PT_SC_DAMAGE);
		W32(pkt, 0);            // 공격자 0 = 자기장
		W32(pkt, p->playerId);
		W32(pkt, 0);
		W16(pkt, dmg);
		W16(pkt, p->hp);
		Multicast(hs, pkt);
		if (p->hp == 0)
		{
			GamePlayer* killer = nullptr;
			if (p->lastAttackerId && TimeDiff(now, p->lastAttackedAt) <= BR_LAST_ATTACKER_MS) killer = FindById(p->lastAttackerId);
			if (killer == p) killer = nullptr;
			Kill(p, killer, now);
		}
	}
}

////////////////////////////////////////////////////////////////////////
// 탈락 · 결과 · 대기실
////////////////////////////////////////////////////////////////////////
void BattleContent::BrEliminate(GamePlayer* victim, GamePlayer* killer, uint32_t now)
{
	if (victim->brStage == BR_STAGE_OUT) return;
	uint8_t rank = (uint8_t)std::clamp(m_brAlive, 1, 255);
	victim->brStage = BR_STAGE_OUT;
	m_brAlive = std::max(0, m_brAlive - 1);
	m_brStateDirty = true;
	SendBrResult(victim, rank, killer, now);
	GameLog("[room %d] br %u player %u out #%d by %u (alive %d)", m_roomNo, m_brMatchId, victim->playerId, rank, killer ? killer->playerId : 0, m_brAlive);
}

void BattleContent::BrEndMatch(GamePlayer* winner, uint32_t now)
{
	m_brPhase = BR_PHASE_END;
	m_brPhaseShared.store(BR_PHASE_END);
	m_brPhaseEnd = now + (uint32_t)std::max(0, m_cfg.brEndMs);
	m_zoneNextAt = 0;
	if (winner)
	{
		winner->brStage = BR_STAGE_OUT;
		SendBrResult(winner, 1, nullptr, now);
	}
	std::vector<unsigned long long> hs;
	AllHandles(hs);
	SendBrState(hs);
	m_brStateDirty = false;
	m_brLastStateSend = now;
	GameLog("[room %d] br %u end: winner %u (%s), %d players, %us", m_roomNo, m_brMatchId, winner ? winner->playerId : 0,
		winner ? (winner->isDummy ? "dummy" : "human") : "-", m_brTotal, (unsigned)std::max(0, TimeDiff(now, m_brStartMs)) / 1000);
	for (auto& kv : m_players)
	{
		GamePlayer* q = kv.second;
		if (q->isDummy || q->disconnecting) continue;
		GameLog("[room %d] br %u stat player %u kills %u damage %u", m_roomNo, m_brMatchId, q->playerId, q->kills, q->damageDealt);
	}
}

void BattleContent::BrResetToLobby(uint32_t now)
{
	m_brPhase = BR_PHASE_LOBBY;
	m_brPhaseShared.store(BR_PHASE_LOBBY);
	m_brPhaseEnd = 0;
	m_zoneStage = -1;
	m_zoneNextAt = 0;
	m_zoneDps = 0;
	m_brAlive = m_brTotal = 0;
	m_blasts.clear();
	std::vector<unsigned long long> hs;
	AllHandles(hs);
	ResetWorldObjects(hs);
	for (auto& kv : m_players)
		if (!kv.second->disconnecting) Respawn(kv.second, now, true);    // 대기실로 (ChooseSpawnFor -> BrLobbySpawn, BrLoadout)
	SendZone(hs);
	SendBrState(hs);
	m_brStateDirty = false;
	m_brLastStateSend = now;
	GameLog("[room %d] br lobby (match %u done)", m_roomNo, m_brMatchId);
}

// 전쟁 초기화(18.5)·생존전 판 시작/끝: 파괴 가능 엄폐물 전부 재생, 가방·에어드랍 제거, 에어드랍 예고 취소
void BattleContent::ResetWorldObjects(const std::vector<unsigned long long>& hs)
{
	if (!m_destroyedCovers.empty())
	{
		std::vector<uint16_t> restored = m_destroyedCovers;
		for (uint16_t id : restored)
		{
			m_coverDestroyed[id] = 0;
			m_coverHp[id] = m_obstacles.Covers()[id].maxHp;
		}
		m_destroyedCovers.clear();
		SendCoverStates(hs, restored);
	}
	ClearGround(hs);     // v17 바닥 아이템
	std::vector<uint32_t> ids;
	for (auto& kv : m_containers) ids.push_back(kv.first);
	for (uint32_t id : ids) RemoveContainer(id);
	if (m_forecastActive)
	{
		m_forecastActive = false;
		m_forecastPos.clear();
		m_forecastAlive.clear();
		SendForecast(hs);       // Count 0 = 예고 없음
	}
}

////////////////////////////////////////////////////////////////////////
// 패킷
////////////////////////////////////////////////////////////////////////
void BattleContent::SendBrState(const std::vector<unsigned long long>& hs)
{
	if (hs.empty()) return;
	int n = 0;
	for (auto& kv : m_players) if (!kv.second->disconnecting) n++;
	bool lobby = m_brPhase == BR_PHASE_LOBBY;
	Packet* pkt = Packet::Alloc();
	W16(pkt, PT_SC_BR_STATE);
	W8(pkt, m_brPhase);
	W32(pkt, m_brPhaseEnd);
	W8(pkt, (uint8_t)std::clamp(lobby ? n : m_brAlive, 0, 255));
	W8(pkt, (uint8_t)std::clamp(lobby ? m_cfg.brCapacity : m_brTotal, 0, 255));
	W8(pkt, (uint8_t)std::clamp(BrHumans(), 0, 255));
	W32(pkt, m_brMatchId);
	Multicast(hs, pkt);
}

void BattleContent::SendZone(const std::vector<unsigned long long>& hs)
{
	if (hs.empty()) return;
	bool active = (m_brPhase == BR_PHASE_PLANE || m_brPhase == BR_PHASE_RUNNING || m_brPhase == BR_PHASE_END) && m_zoneStage >= 0;
	Packet* pkt = Packet::Alloc();
	W16(pkt, PT_SC_ZONE);
	W8(pkt, active ? (uint8_t)m_zoneStage : ZONE_STAGE_NONE);
	WF(pkt, m_zoneCX); WF(pkt, m_zoneCZ); WF(pkt, m_zoneR);
	WF(pkt, m_zoneNX); WF(pkt, m_zoneNZ); WF(pkt, m_zoneNR);
	W32(pkt, active ? m_zoneShrinkStart : 0);
	W32(pkt, active ? m_zoneShrinkEnd : 0);
	W16(pkt, (uint16_t)std::min(65535.0f, m_zoneDps * 10.0f + 0.5f));
	Multicast(hs, pkt);
}

void BattleContent::SendBrStart(const std::vector<unsigned long long>& hs)
{
	if (hs.empty()) return;
	Packet* pkt = Packet::Alloc();
	W16(pkt, PT_SC_BR_START);
	W32(pkt, m_brMatchId);
	W32(pkt, m_brStartMs);
	WF(pkt, m_planeAX); WF(pkt, m_planeAZ); WF(pkt, m_planeBX); WF(pkt, m_planeBZ);
	WF(pkt, m_cfg.brPlaneSpeed);
	W16(pkt, (uint16_t)std::clamp(m_cfg.brFallMs, 0, 65535));
	W8(pkt, (uint8_t)std::clamp(m_brTotal, 0, 255));
	Multicast(hs, pkt);
}

void BattleContent::SendBrResult(GamePlayer* p, uint8_t rank, GamePlayer* killer, uint32_t now)
{
	if (p->disconnecting) return;
	Packet* pkt = Packet::NetAlloc();
	W16(pkt, PT_SC_BR_RESULT);
	W8(pkt, rank);
	W8(pkt, (uint8_t)std::clamp(m_brTotal, 0, 255));
	W16(pkt, (uint16_t)std::min<uint32_t>(p->kills, 65535));
	W32(pkt, p->damageDealt);
	W32(pkt, (uint32_t)std::max(0, TimeDiff(now, p->brMatchStart)));
	char16_t emptyName[NAME_LEN] = {};
	W32(pkt, killer ? killer->playerId : 0);
	WName(pkt, killer ? killer->name : emptyName, NAME_LEN);
	SendTo(p, pkt);
}
