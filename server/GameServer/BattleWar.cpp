////////////////////////////////////////////////////////////////////////
// BattleContent v8: 진영전 · 부활 · 관전 · 파티 (game-spec 18장)
// BattleContent.cpp와 같은 클래스. Content 단일 스레드에서만 실행된다.
// 예외: PartyDirectory는 EntryContent와 공유하므로 내부 mutex로 보호된다.
////////////////////////////////////////////////////////////////////////
#include "BattleContent.h"
#include <cmath>
#include <algorithm>

namespace
{
	const float PI_F = 3.14159265358979f;
	float ClampF(float v, float lo, float hi) { return v < lo ? lo : (v > hi ? hi : v); }
	const char* TeamName(uint8_t t) { return t == War::TEAM_L ? "L" : (t == War::TEAM_R ? "R" : "N"); }
}

////////////////////////////////////////////////////////////////////////
// 영토
////////////////////////////////////////////////////////////////////////
void BattleContent::ResetTerritory(uint32_t now)
{
	m_terr.Reset();
	// 테스트 모드: 시작 영토 지정 (test_territory, 거점 순서 13글자, 본진은 그대로)
	if (m_cfg.testMode && m_cfg.testTerritory.size() == (size_t)War::REGIONS)
		for (int r = 0; r < War::REGIONS; r++)
			if (!War::IsBase(r))
			{
				char c = m_cfg.testTerritory[r];
				m_terr.owner[r] = (c == 'R' || c == 'r') ? War::TEAM_R : ((c == 'N' || c == 'n') ? War::NEUTRAL : War::TEAM_L);
			}
	for (int r = 0; r < War::REGIONS; r++)
	{
		m_progress[r] = 0;
		m_progTeam[r] = War::NO_TEAM;
		m_holdA[r] = m_holdD[r] = 0;
		m_isolateFlipAt[r] = 0;
		m_lastEnemyProgress[r] = 0;
		m_everEnemyProgress[r] = false;
		m_capParticipants[r].clear();
		m_capSent[r] = CaptureSent{};
	}
	RecomputeConnectivity(now);
	m_terrDirty = true;
	m_warState = 0;
	m_winner = War::NO_TEAM;
	m_warStateEnd = 0;
	m_warStart = now;
}

// 연결 영토 다시 계산 + 고립 카운트다운 시작/취소 (18.2)
void BattleContent::RecomputeConnectivity(uint32_t now)
{
	m_terr.Connected(War::TEAM_L, m_conn[War::TEAM_L]);
	m_terr.Connected(War::TEAM_R, m_conn[War::TEAM_R]);
	for (int r = 0; r < War::REGIONS; r++)
	{
		uint8_t t = m_terr.owner[r];
		if (War::IsBase(r) || !War::IsTeam(t)) { m_isolateFlipAt[r] = 0; continue; }      // 중립은 고립되지 않는다
		if (!m_conn[t][r])
		{
			if (m_isolateFlipAt[r] == 0)
			{
				m_isolateFlipAt[r] = now + (uint32_t)std::max(1, m_cfg.isolateFlipMs);
				if (m_isolateFlipAt[r] == 0) m_isolateFlipAt[r] = 1;
				GameLog("[room %d] region %d (%s) isolated, flips in %dms", m_roomNo, r, TeamName(t), m_cfg.isolateFlipMs);
			}
		}
		else if (m_isolateFlipAt[r] != 0)
		{
			m_isolateFlipAt[r] = 0;
			GameLog("[room %d] region %d (%s) reconnected", m_roomNo, r, TeamName(t));
		}
	}
}

void BattleContent::FlipRegion(int r, uint8_t newOwner, uint32_t now, const char* why)
{
	uint8_t old = m_terr.owner[r];
	m_terr.owner[r] = newOwner;
	m_progress[r] = 0;
	m_progTeam[r] = War::NO_TEAM;
	m_capParticipants[r].clear();
	m_isolateFlipAt[r] = 0;
	m_lastEnemyProgress[r] = 0;
	m_everEnemyProgress[r] = false;
	m_terrDirty = true;
	GameLog("[room %d] region %d %s -> %s (%s), territory L %d : R %d", m_roomNo, r, TeamName(old), TeamName(newOwner), why,
		m_terr.Count(War::TEAM_L), m_terr.Count(War::TEAM_R));
	RecomputeConnectivity(now);
	CheckVictory(now);
}

void BattleContent::CompleteCapture(int r, uint32_t now)
{
	uint8_t attacker = m_progTeam[r];
	if (!War::IsTeam(attacker)) return;
	m_teamCaptures[attacker]++;
	std::vector<uint32_t> ids = m_capParticipants[r];
	for (uint32_t id : ids)
	{
		GamePlayer* q = FindById(id);
		if (!q || q->team != attacker) continue;
		q->capturesDone++;
		AddScore(q, m_cfg.scoreCaptureDone, now);
	}
	// v10 (20.4): 상대 소유 → 중립 → 내 소유, 단계마다 capture_base_ms
	if (m_cfg.captureViaNeutral && War::IsTeam(m_terr.owner[r])) FlipRegion(r, War::NEUTRAL, now, "neutralized");
	else FlipRegion(r, attacker, now, "captured");
}

////////////////////////////////////////////////////////////////////////
// 깃발 점령 (v9, game-spec 18.3): 깃발 반경 capture_range(6m) 안에 서 있으면 참여 (F 없음)
////////////////////////////////////////////////////////////////////////
void BattleContent::ReleaseCapture(GamePlayer* p)
{
	p->captureRegion = -1;
}

// v9: CS_CAPTURE는 더 이상 쓰지 않는다 (구버전 호환으로 받기만 하고 무시)
void BattleContent::HandleCapture(GamePlayer*, uint8_t, uint8_t, uint32_t)
{
}

// 구역 r 게이지의 진영(progTeam)이 정해진 상태에서
//  a = progTeam 쪽 참여 인원(점령 가능할 때만), d = 반대쪽 인원(소유 진영 수비 또는 중립에서 맞서는 진영)
//  n = clamp(a - d, ±capture_max_holders): 양수면 올라가고 음수면 내려간다. 아무도 없으면 방치 감소
void BattleContent::UpdateCapture(float dt, uint32_t now)
{
	const float range = std::max(0.5f, m_cfg.captureRange);
	const float range2 = range * range;
	std::vector<GamePlayer*> inZone[2];
	const int maxHold = std::max(1, m_cfg.captureMaxHolders);
	const float baseRate = 100.0f / (std::max(1, m_cfg.captureBaseMs) / 1000.0f);     // 1명 기준 %/초
	for (auto& kv : m_players) kv.second->captureRegion = -1;
	for (int r = 0; r < War::REGIONS; r++)
	{
		m_holdA[r] = m_holdD[r] = 0;
		if (War::IsBase(r)) continue;
		const ObstacleMap::WarPoint* f = m_obstacles.FlagOfRegion(r);
		if (!f) continue;
		inZone[0].clear(); inZone[1].clear();
		m_sectors.ForEachInView(MapConst::ToSectorX(f->x), MapConst::ToSectorZ(f->z), 1, [&](GamePlayer* q) {
			if (!q->IsAlive() || q->disconnecting || q->team > War::TEAM_R) return;
			float dx = q->x - f->x, dz = q->z - f->z;
			if (dx * dx + dz * dz > range2) return;
			inZone[q->team].push_back(q);
			q->captureRegion = r;
		});
		const uint8_t owner = m_terr.owner[r];
		const bool can[2] = { m_terr.CapturableBy(War::TEAM_L, r, m_conn[War::TEAM_L]), m_terr.CapturableBy(War::TEAM_R, r, m_conn[War::TEAM_R]) };
		float prog = m_progress[r];
		uint8_t pt = m_progTeam[r];
		if (War::IsTeam(owner)) pt = War::Other(owner);          // 소유 구역: 게이지는 항상 상대 쪽
		else if (prog <= 0.0f)
		{
			// 중립 + 게이지 0: 더 많이 서 있는(점령 가능한) 진영이 게이지를 가져간다
			int eL = can[0] ? (int)inZone[0].size() : 0, eR = can[1] ? (int)inZone[1].size() : 0;
			pt = eL > eR ? War::TEAM_L : (eR > eL ? War::TEAM_R : War::NO_TEAM);
		}
		int a = 0, d = 0;
		if (War::IsTeam(pt))
		{
			a = can[pt] ? (int)inZone[pt].size() : 0;
			d = (int)inZone[War::Other(pt)].size();
		}
		m_holdA[r] = (uint8_t)std::min(255, a);
		m_holdD[r] = (uint8_t)std::min(255, d);
		if (War::IsTeam(pt) && (a > 0 || d > 0))
		{
			int n = std::clamp(a - d, -maxHold, maxHold);      // 실제 인원 차를 ±4로 자름
			if (n != 0)
			{
				float rate = baseRate * (1.0f + m_cfg.captureExtraMult * (float)(std::abs(n) - 1));   // v10 기본 설정은 배율 0 (20.4)
				if (n > 0)
				{
					float delta = std::min(rate * dt, 100.0f - prog);
					prog += delta;
					m_lastEnemyProgress[r] = now;
					m_everEnemyProgress[r] = true;
					for (GamePlayer* q : inZone[pt])
					{
						AddContribution(q, delta / (float)a, now);
						auto& parts = m_capParticipants[r];
						if (std::find(parts.begin(), parts.end(), q->playerId) == parts.end()) parts.push_back(q->playerId);
					}
				}
				else
				{
					float delta = std::min(rate * dt, prog);
					prog -= delta;
					for (GamePlayer* q : inZone[War::Other(pt)]) AddContribution(q, delta / (float)d, now);
				}
			}
		}
		else if (a == 0 && d == 0)
		{
			prog = std::max(0.0f, prog - m_cfg.captureDecayPerSec * dt);
		}
		if (prog <= 0.0f)
		{
			prog = 0.0f;
			m_capParticipants[r].clear();
			if (!War::IsTeam(owner)) pt = War::NO_TEAM;
		}
		m_progress[r] = prog;
		m_progTeam[r] = pt;
		if (prog >= 100.0f)
		{
			for (GamePlayer* q : inZone[pt]) if (q->capContrib < 0xFFFF) q->capContrib++;    // 점령 기여 (20.7)
			CompleteCapture(r, now);
			if (InWarResult()) return;
		}
	}
}

void BattleContent::AddContribution(GamePlayer* p, float amount, uint32_t now)
{
	if (amount <= 0) return;
	p->contribAccum += amount;
	p->contribTotal += amount;
	if (p->contribAccum >= 10.0f - 0.01f)     // 매 틱 나눠 더한 부동소수 오차 흡수
	{
		int k = (int)((p->contribAccum + 0.01f) / 10.0f);
		p->contribAccum -= 10.0f * (float)k;
		AddScore(p, k * m_cfg.scoreCapturePer10, now);
	}
}

void BattleContent::AddScore(GamePlayer* p, int amount, uint32_t now)
{
	if (amount <= 0) return;
	p->score += (uint32_t)amount;
	p->scoreReachedTick = now;
	SendScore(p);
}

void BattleContent::SendScore(GamePlayer* p)
{
	if (p->disconnecting) return;
	Packet* sc = Packet::NetAlloc();
	W16(sc, PT_SC_SCORE);
	W32(sc, p->score);
	W16(sc, (uint16_t)std::min<uint32_t>(p->kills, 0xFFFF));
	SendTo(p, sc);
}

////////////////////////////////////////////////////////////////////////
// 전쟁 진행 · 승패 · 초기화 (18.5)
////////////////////////////////////////////////////////////////////////
void BattleContent::UpdateWar(float dt, uint32_t now)
{
	if (m_warState != 0)
	{
		if (TimeDiff(now, m_warStateEnd) >= 0) EndWarResult(now);
	}
	else
	{
		UpdateCapture(dt, now);
		// 고립 영토 넘어감
		for (int r = 0; r < War::REGIONS && !InWarResult(); r++)
			if (m_isolateFlipAt[r] != 0 && TimeDiff(now, m_isolateFlipAt[r]) >= 0 && War::IsTeam(m_terr.owner[r]))
				FlipRegion(r, m_cfg.captureViaNeutral ? War::NEUTRAL : War::Other(m_terr.owner[r]), now, "isolated");      // v10: 고립되면 중립 (20.4)
	}
	if (m_terrDirty)
	{
		m_terrDirty = false;
		BroadcastTerritory();
	}
	FlushCaptureState(now, false);
}

void BattleContent::CheckVictory(uint32_t now)
{
	if (m_warState != 0) return;
	uint8_t w = m_terr.Winner();
	if (w == War::NO_TEAM) return;
	m_warState = 1;
	m_winner = w;
	m_warStateEnd = now + (uint32_t)std::max(0, m_cfg.warResultMs);
	m_terrDirty = true;
	for (auto& kv : m_players) ReleaseCapture(kv.second);

	// 진영별 MVP (점수 → 먼저 달성 → id)
	GamePlayer* mvp[2] = { nullptr, nullptr };
	for (auto& kv : m_players)
	{
		GamePlayer* q = kv.second;
		if (q->disconnecting) continue;
		GamePlayer*& m = mvp[q->team];
		if (!m || q->score > m->score || (q->score == m->score && TimeDiff(q->scoreReachedTick, m->scoreReachedTick) < 0)) m = q;
	}
	uint32_t durationSec = (uint32_t)std::max(0, TimeDiff(now, m_warStart)) / 1000;
	std::vector<unsigned long long> hs;
	AllHandles(hs);
	if (!hs.empty())
	{
		Packet* pkt = Packet::Alloc();
		W16(pkt, PT_SC_WAR_RESULT);
		W8(pkt, w);
		W32(pkt, durationSec);
		char16_t emptyName[NAME_LEN] = {};
		for (int t = 0; t < 2; t++)
		{
			W32(pkt, mvp[t] ? mvp[t]->playerId : 0);
			WName(pkt, mvp[t] ? mvp[t]->name : emptyName, NAME_LEN);
			W32(pkt, mvp[t] ? mvp[t]->score : 0);
		}
		Multicast(hs, pkt);
	}
	GameLog("[room %d] war %u won by %s in %us", m_roomNo, m_warId, TeamName(w), durationSec);
	// DB 대비 통계 (18.5): 사람 플레이어만
	for (auto& kv : m_players)
	{
		GamePlayer* q = kv.second;
		if (q->isDummy || q->disconnecting) continue;
		GameLog("[room %d] war %u stat player %u team %s score %u kills %u contrib %.0f captures %u damage %u result %s", m_roomNo, m_warId,
			q->playerId, TeamName(q->team), q->score, q->kills, q->contribTotal, q->capturesDone, q->damageDealt, q->team == w ? "win" : "lose");
	}
	SendWarStats();
}

// v10 결과창 통계 (20.7): 진영별 킬·점령 수, 진영별 피해량 상위 5명, 내 기록. 플레이어마다 따로 보낸다
void BattleContent::SendWarStats()
{
	std::vector<GamePlayer*> t[2];
	uint32_t kills[2] = { 0, 0 };
	for (auto& kv : m_players)
	{
		GamePlayer* q = kv.second;
		if (q->disconnecting || q->team > War::TEAM_R) continue;
		kills[q->team] += q->kills;
		t[q->team].push_back(q);
	}
	for (int k = 0; k < 2; k++)
	{
		std::sort(t[k].begin(), t[k].end(), [](const GamePlayer* a, const GamePlayer* b) {
			return a->damageDealt != b->damageDealt ? a->damageDealt > b->damageDealt : a->playerId < b->playerId; });
		if (t[k].size() > (size_t)WAR_STATS_TOP) t[k].resize(WAR_STATS_TOP);
	}
	for (auto& kv : m_players)
	{
		GamePlayer* q = kv.second;
		if (q->disconnecting) continue;
		Packet* pkt = Packet::NetAlloc();
		W16(pkt, PT_SC_WAR_STATS);
		W32(pkt, kills[0]); W32(pkt, kills[1]);
		W32(pkt, m_teamCaptures[0]); W32(pkt, m_teamCaptures[1]);
		W8(pkt, (uint8_t)t[0].size()); W8(pkt, (uint8_t)t[1].size());
		for (int k = 0; k < 2; k++)
			for (GamePlayer* e : t[k])
			{
				WName(pkt, e->name, NAME_LEN);
				W16(pkt, (uint16_t)std::min<uint32_t>(e->kills, 0xFFFF));
				W16(pkt, e->capContrib);
				W32(pkt, e->damageDealt);
			}
		W16(pkt, (uint16_t)std::min<uint32_t>(q->kills, 0xFFFF));
		W16(pkt, q->capContrib);
		W32(pkt, q->damageDealt);
		SendTo(q, pkt);
	}
}

// v10 (20.4, 20.5): 영역 회복 + 민병대. 살아 있는 플레이어마다 매 틱
void BattleContent::UpdateZoneEffects(GamePlayer* p, uint32_t now)
{
	int r = MapConst::RegionOfPos(p->x, p->z);
	if (r < 0 || r >= War::REGIONS) return;
	bool inBase = r == War::BasePoint(p->team);
	if (inBase && !p->inBaseCol) SetMilitia(p, now ? now : 1);       // 본진 영역에 들어갈 때마다 다시 걸림
	p->inBaseCol = inBase;
	if (p->militiaStart && (TimeDiff(now, p->militiaStart) >= m_cfg.militiaMs || m_terr.owner[r] != p->team))
		SetMilitia(p, 0);                                             // 시간 끝 또는 우리 영토 밖

	bool zone = inBase;
	if (!zone && m_terr.owner[r] == p->team)
	{
		const ObstacleMap::WarPoint* f = m_obstacles.FlagOfRegion(r);
		float range = std::max(0.5f, m_cfg.captureRange);
		if (f) zone = (p->x - f->x) * (p->x - f->x) + (p->z - f->z) * (p->z - f->z) <= range * range;
	}
	if (zone && p->hp < p->maxHp && m_cfg.zoneHealPerSec > 0)
	{
		if (p->nextHealAt == 0) p->nextHealAt = now + 1000;
		else if (TimeDiff(now, p->nextHealAt) >= 0)
		{
			p->hp = (uint16_t)std::min<int>(p->maxHp, p->hp + m_cfg.zoneHealPerSec);
			p->nextHealAt = now + 1000;
			SendHp(p);
		}
	}
	else p->nextHealAt = 0;
}

void BattleContent::EndWarResult(uint32_t now)
{
	m_warId++;
	ResetTerritory(now);
	std::vector<unsigned long long> hs;
	AllHandles(hs);

	// 1) 초기화 알림 → 새 영토
	if (!hs.empty())
	{
		Packet* pkt = Packet::Alloc();
		W16(pkt, PT_SC_WAR_RESET);
		W32(pkt, m_warId);
		Multicast(hs, pkt);
	}
	m_terrDirty = false;
	SendTerritory(hs);

	// 2) 파괴 가능 엄폐물 전부 재생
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
	// 3) 가방·에어드랍 제거, 에어드랍 예고 취소
	{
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
	// 4) 점수 0, 전원 본진 부활
	m_partyBaseSpawn.clear();       // 파티는 새 본진 거점에 함께 (20.6)
	m_teamCaptures[0] = m_teamCaptures[1] = 0;
	for (auto& kv : m_players)
	{
		GamePlayer* q = kv.second;
		q->score = 0;
		q->kills = 0;
		q->damageDealt = 0;
		q->capContrib = 0;
		q->contribAccum = q->contribTotal = 0;
		q->capturesDone = 0;
		q->scoreReachedTick = now;
		q->spawnPointId = SPAWN_POINT_BASE;
		SendScore(q);
	}
	for (auto& kv : m_players)
		if (!kv.second->disconnecting) Respawn(kv.second, now, true);
	UpdateRanking(true);
	GameLog("[room %d] war %u start (reset)", m_roomNo, m_warId);
}

////////////////////////////////////////////////////////////////////////
// 전선 패킷
////////////////////////////////////////////////////////////////////////
void BattleContent::BroadcastTerritory()
{
	std::vector<unsigned long long> hs;
	AllHandles(hs);
	SendTerritory(hs);
}

void BattleContent::SendTerritory(const std::vector<unsigned long long>& hs)
{
	if (hs.empty()) return;
	Packet* pkt = Packet::Alloc();
	W16(pkt, PT_SC_TERRITORY);
	W8(pkt, m_warState);
	W8(pkt, m_winner);
	W32(pkt, m_warStateEnd);
	uint8_t bits[War::OWNER_BYTES];
	m_terr.Pack(bits);
	for (int i = 0; i < War::OWNER_BYTES; i++) W8(pkt, bits[i]);
	Multicast(hs, pkt);
}

uint32_t BattleContent::SpawnUnblockAt(int r) const
{
	if (War::IsBase(r) || !m_everEnemyProgress[r]) return 0;
	uint32_t at = m_lastEnemyProgress[r] + (uint32_t)std::max(0, m_cfg.spawnBlockMs);
	if (at == 0) at = 1;
	return TimeDiff(at, GetServerTimeMs()) > 0 ? at : 0;
}

void BattleContent::FlushCaptureState(uint32_t now, bool force)
{
	if (!force && TimeDiff(now, m_lastCaptureFlush) < m_cfg.captureStateIntervalMs) return;
	m_lastCaptureFlush = now;
	std::vector<int> changed;
	for (int r = 0; r < War::REGIONS; r++)
	{
		if (War::IsBase(r)) continue;
		CaptureSent c{};
		float pr = m_progress[r];
		c.progress = pr <= 0 ? 0 : (uint8_t)std::clamp((int)pr, 1, 100);
		c.holders = (uint8_t)((std::min<int>(m_holdA[r], 15) << 4) | std::min<int>(m_holdD[r], 15));
		c.iso = m_isolateFlipAt[r];
		c.unblock = SpawnUnblockAt(r);
		c.flags = (uint8_t)((c.iso ? CAPTURE_FLAG_ISOLATED : 0) | (c.unblock ? CAPTURE_FLAG_SPAWN_BLOCKED : 0) |
			(m_progTeam[r] == War::TEAM_R ? CAPTURE_FLAG_PROG_R : 0));
		const CaptureSent& o = m_capSent[r];
		if (c.progress != o.progress || c.holders != o.holders || c.flags != o.flags || c.iso != o.iso || c.unblock != o.unblock)
		{
			m_capSent[r] = c;
			changed.push_back(r);
		}
	}
	if (changed.empty()) return;
	std::vector<unsigned long long> hs;
	AllHandles(hs);
	SendCaptureStates(hs, changed);
}

void BattleContent::SendCaptureStates(const std::vector<unsigned long long>& hs, const std::vector<int>& regions)
{
	if (hs.empty()) return;
	for (size_t start = 0; start < regions.size(); start += MAX_CAPTURE_STATE_PER_PACKET)
	{
		size_t n = std::min(regions.size() - start, (size_t)MAX_CAPTURE_STATE_PER_PACKET);
		Packet* pkt = Packet::Alloc();
		W16(pkt, PT_SC_CAPTURE_STATE);
		W8(pkt, (uint8_t)n);
		for (size_t i = start; i < start + n; i++)
		{
			const CaptureSent& c = m_capSent[regions[i]];
			W8(pkt, (uint8_t)regions[i]);
			W8(pkt, c.progress);
			W8(pkt, c.holders);
			W8(pkt, c.flags);
			W32(pkt, c.iso);
			W32(pkt, c.unblock);
		}
		Multicast(hs, pkt);
	}
}

// 깃발·부활 거점 목록 (입장 시 본인에게). 클라는 BMP 임포트 결과 대신 이 값을 쓴다
void BattleContent::SendWarPoints(GamePlayer* p)
{
	for (int kind = 1; kind <= 2; kind++)
	{
		const auto& pts = kind == 1 ? m_obstacles.Flags() : m_obstacles.SpawnPoints();
		for (size_t start = 0; start < pts.size() || start == 0; start += MAX_WAR_POINTS_PER_PACKET)
		{
			size_t n = start < pts.size() ? std::min(pts.size() - start, (size_t)MAX_WAR_POINTS_PER_PACKET) : 0;
			Packet* pkt = Packet::NetAlloc();
			W16(pkt, PT_SC_WAR_POINTS);
			W8(pkt, (uint8_t)kind);
			W8(pkt, (uint8_t)start);
			W8(pkt, (uint8_t)n);
			for (size_t i = start; i < start + n; i++)
			{
				W8(pkt, pts[i].region);
				WF(pkt, pts[i].x);
				WF(pkt, pts[i].z);
			}
			SendTo(p, pkt);
			if (n == 0) break;
		}
	}
}

void BattleContent::SendTeamCount(const std::vector<unsigned long long>& hs)
{
	if (hs.empty()) return;
	Packet* pkt = Packet::Alloc();
	W16(pkt, PT_SC_TEAM_COUNT);
	W16(pkt, (uint16_t)std::max(0, m_teamCount[0]));
	W16(pkt, (uint16_t)std::max(0, m_teamCount[1]));
	Multicast(hs, pkt);
}

// 진영 인원이 바뀌면 최소 1초 간격으로 방송 (18.12, 더미 프로세스의 조절 근거)
void BattleContent::UpdateTeamCount(uint32_t now)
{
	if (m_teamCount[0] == m_sentTeamCount[0] && m_teamCount[1] == m_sentTeamCount[1]) return;
	if (TimeDiff(now, m_lastTeamCountSend) < 1000) return;
	m_sentTeamCount[0] = m_teamCount[0];
	m_sentTeamCount[1] = m_teamCount[1];
	m_lastTeamCountSend = now;
	std::vector<unsigned long long> hs;
	AllHandles(hs);
	SendTeamCount(hs);
}

////////////////////////////////////////////////////////////////////////
// 부활 (18.4)
////////////////////////////////////////////////////////////////////////
bool BattleContent::SpawnPointUsable(int spawnId, uint8_t team, uint32_t now) const
{
	const auto& sps = m_obstacles.SpawnPoints();
	if (spawnId < 0 || spawnId >= (int)sps.size()) return false;
	int r = sps[spawnId].region;
	if (m_terr.owner[r] != team) return false;
	if (War::IsBase(r)) return true;                        // 본진 거점은 항상
	if (!m_conn[team][r]) return false;                     // ① 고립 영토
	if (m_progress[r] > 0 && m_holdA[r] > 0) return false;  // ② 상대가 게이지를 올리는 중
	if (m_everEnemyProgress[r] && TimeDiff(now, m_lastEnemyProgress[r] + (uint32_t)m_cfg.spawnBlockMs) < 0) return false;   // ③ 최근 30초
	return true;
}

int BattleContent::PickBaseSpawn(uint8_t team)
{
	const auto& sps = m_obstacles.SpawnPoints();
	int bp = War::BasePoint(team);
	int best = 1 << 30;
	std::vector<int> cands;
	for (int i = 0; i < (int)sps.size(); i++)
	{
		if (sps[i].region != bp) continue;
		int n = m_sectors.CountInView(MapConst::ToSectorX(sps[i].x), MapConst::ToSectorZ(sps[i].z), m_cfg.viewSectorRadius);
		if (n < best) { best = n; cands.clear(); }
		if (n == best) cands.push_back(i);
	}
	if (cands.empty()) return -1;
	return cands[std::uniform_int_distribution<int>(0, (int)cands.size() - 1)(m_rng)];
}

void BattleContent::ChooseSpawnFor(GamePlayer* p, uint32_t now, bool forceBase, float& outX, float& outZ, uint8_t& outSpawnId)
{
	outSpawnId = SPAWN_POINT_BASE;
	int id = -1;
	if (!forceBase && p->spawnPointId != SPAWN_POINT_BASE && SpawnPointUsable(p->spawnPointId, p->team, now)) id = p->spawnPointId;
	// 테스트 모드: 본진 대신 테스트 섹터 (고른 거점이 사용 가능하면 그 거점)
	if (m_cfg.testMode && id < 0) { ChooseTestSpawn(outX, outZ); return; }
	// v10 (20.6): 파티는 같은 본진 거점에 모여서 (입장·본진 부활·초기화)
	uint32_t pid = p->partyId ? p->partyId : p->pendingPartyId;
	bool partySpawn = false;
	if (id < 0 && pid)
	{
		auto it = m_partyBaseSpawn.find(pid);
		const auto& sps = m_obstacles.SpawnPoints();
		if (it != m_partyBaseSpawn.end() && it->second >= 0 && it->second < (int)sps.size() &&
			sps[it->second].region == War::BasePoint(p->team)) id = it->second;
		if (id < 0) { id = PickBaseSpawn(p->team); if (id >= 0) m_partyBaseSpawn[pid] = id; }
		partySpawn = id >= 0;
	}
	if (id < 0) id = PickBaseSpawn(p->team);
	float cx, cz;
	if (id >= 0)
	{
		cx = m_obstacles.SpawnPoints()[id].x;
		cz = m_obstacles.SpawnPoints()[id].z;
		outSpawnId = (uint8_t)id;
	}
	else
	{
		int r = War::BasePoint(p->team);
		cx = MapConst::RegionCenterX(r);
		cz = MapConst::RegionCenterZ(r);
	}
	float rad = std::max(0.0f, partySpawn ? std::min(m_cfg.spawnRadius, m_cfg.partySpawnRadius) : m_cfg.spawnRadius);
	std::uniform_real_distribution<float> ang(0, 2 * PI_F), u(0.0f, 1.0f);
	float a = ang(m_rng), d = sqrtf(u(m_rng)) * rad;
	outX = ClampF(cx + cosf(a) * d, MapConst::MinPos, MapConst::MaxPosX);
	outZ = ClampF(cz + sinf(a) * d, MapConst::MinPos, MapConst::MaxPosZ);
	if (!m_obstacles.FindFree(outX, outZ, m_cfg.characterRadius + 0.5f, 48.0f))
		GameLog("[room %d] no free spawn position near (%.1f, %.1f)", m_roomNo, outX, outZ);
}

void BattleContent::ResetForRespawn(GamePlayer* p, uint32_t now)
{
	p->state = PlayerState::Alive;
	p->y = 0; p->vy = 0; p->air = false; p->vClock = 0; p->lastJumpAt = 0;     // v13
	p->maxHp = (uint16_t)m_cfg.maxHp;
	p->hp = p->maxHp;
	p->weaponId = (uint8_t)m_cfg.defaultWeaponId;
	p->equipped = SLOT_PISTOL;
	p->specialWeaponId = 0;
	p->specialDurability = 0;
	RefillAmmo(p);
	p->spinning = false;
	p->militiaStart = 0;
	p->inBaseCol = false;
	p->nextHealAt = 0;
	p->bandages = (uint8_t)std::clamp(m_cfg.startBandages, 0, std::max(0, m_cfg.maxBandages));
	p->grenades = m_weapons.Throwable() ? (uint8_t)std::clamp(m_cfg.respawnGrenades, 0, std::max(0, m_cfg.maxGrenades)) : 0;     // v13 (25장)
	p->lastThrowAt = 0;
	p->rolling = p->rollCheckPending = false;
	p->rollUntil = now;
	p->stamina = m_cfg.staminaMax;
	p->exhausted = p->sprinting = false;
	p->downedHp = 0; p->downedBy = 0; p->reviverId = 0; p->reviveEndMs = 0; p->revivingTarget = 0;
	p->respawnAt = 0;
	CancelBandage(p);
	p->openContainerId = 0;
	p->captureRegion = -1;
	p->moveBudget = m_cfg.moveSpeed;
	p->fireTokens = 3.0f;
	p->lastMovedTime = now;
	p->spectateTarget = 0;
	p->deathSx = p->deathSy = -1;
	p->vx = p->vz = 0;
	p->history.Clear();
}

void BattleContent::Respawn(GamePlayer* p, uint32_t now, bool forceBase)
{
	// 이전 시야 기준: 살아 있으면 등록 섹터(전쟁 초기화), 죽었으면 관전 기준점
	int osx, osy;
	if (p->InWorld())
	{
		CancelRevivingBy(p, now);
		osx = p->sectorX; osy = p->sectorY;
		ReleaseCapture(p);
		RemoveFromWorld(p);         // 주변에 삭제 알림
	}
	else
	{
		osx = p->obsX; osy = p->obsY;
		m_sectors.RemoveObserver(p);
	}

	float x, z;
	uint8_t spawnId;
	ChooseSpawnFor(p, now, forceBase, x, z, spawnId);
	ResetForRespawn(p, now);
	p->x = x; p->z = z;
	p->RecordHistory(now);
	int nsx = MapConst::ToSectorX(x), nsy = MapConst::ToSectorZ(z);

	SendViewDiffTo(p, osx, osy, nsx, nsy);      // 이전 시야 → 새 시야 (18.4)
	m_sectors.Add(p, nsx, nsy);

	Packet* pkt = Packet::NetAlloc();
	W16(pkt, PT_SC_RESPAWN);
	WF(pkt, x); WF(pkt, z);
	W16(pkt, p->hp);
	W8(pkt, spawnId);
	SendTo(p, pkt);
	SendInventory(p);

	std::vector<unsigned long long> hs;
	CollectRecipients(nsx, nsy, p, hs);
	if (!hs.empty()) Multicast(hs, BuildCreateOne(p, CREATE_FLAG_SPAWN));
	if (p->partyId) { RoomParty* party = FindParty(p->partyId); if (party) SendPartyInfo(*party); }
}

// p 본인에게만: 시야 (osx,osy) → (nsx,nsy) 사이의 캐릭터·가방 생성/삭제. osx < 0이면 새 시야 전부 생성
void BattleContent::SendViewDiffTo(GamePlayer* p, int osx, int osy, int nsx, int nsy)
{
	if (osx == nsx && osy == nsy) return;
	const int r = m_cfg.viewSectorRadius;
	std::vector<GamePlayer*> removed, added;
	if (osx >= 0)
		m_sectors.ForEachInView(osx, osy, r, [&](GamePlayer* q) {
			if (q != p && (nsx < 0 || !SectorMap::IsNear(q->sectorX, q->sectorY, nsx, nsy, r))) removed.push_back(q);
		});
	if (nsx >= 0)
		m_sectors.ForEachInView(nsx, nsy, r, [&](GamePlayer* q) {
			if (q != p && (osx < 0 || !SectorMap::IsNear(q->sectorX, q->sectorY, osx, osy, r))) added.push_back(q);
		});
	SendDeleteList(p, removed);
	SendCreateList(p, added);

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

void BattleContent::MoveObserver(GamePlayer* p, int nsx, int nsy)
{
	if (nsx < 0 || (p->obsX == nsx && p->obsY == nsy)) return;
	SendViewDiffTo(p, p->obsX, p->obsY, nsx, nsy);
	m_sectors.RemoveObserver(p);
	m_sectors.AddObserver(p, nsx, nsy);
}

// p가 섹터를 옮김: p를 관전 중인 사망자 기준점도 따라간다 (파티원·무작위 관전 모두)
void BattleContent::OnPlayerMovedSector(GamePlayer* p)
{
	for (auto& kv : m_players)
	{
		GamePlayer* q = kv.second;
		if (q != p && q->IsDead() && q->spectateTarget == p->playerId) MoveObserver(q, p->sectorX, p->sectorY);
	}
}

bool BattleContent::HasAlivePartyMember(GamePlayer* viewer, uint32_t exclude) const
{
	if (!viewer->partyId) return false;
	auto it = m_parties.find(viewer->partyId);
	if (it == m_parties.end()) return false;
	for (uint32_t id : it->second.members)
	{
		GamePlayer* c = FindById(id);
		if (c && c != viewer && c->playerId != exclude && c->IsAlive() && !c->disconnecting) return true;
	}
	return false;
}

// v9 무작위 관전 (game-spec 18.4): 최근 SPECTATE_COMBAT_MS 안에 쏘거나 맞은 살아있는 플레이어 중 무작위.
// 없으면 살아있는 아무나, 그것도 없으면 0(사망 지점)
uint32_t BattleContent::PickCombatTarget(GamePlayer* viewer, uint32_t exclude, uint32_t now)
{
	std::vector<uint32_t> combat, alive;
	for (auto& kv : m_players)
	{
		GamePlayer* c = kv.second;
		if (c == viewer || c->playerId == exclude || !c->IsAlive() || c->disconnecting) continue;
		alive.push_back(c->playerId);
		if (c->lastCombatMs != 0 && TimeDiff(now, c->lastCombatMs) <= SPECTATE_COMBAT_MS) combat.push_back(c->playerId);
	}
	const std::vector<uint32_t>& from = !combat.empty() ? combat : alive;
	if (from.empty()) return 0;
	return from[std::uniform_int_distribution<int>(0, (int)from.size() - 1)(m_rng)];
}

// 관전 대상 바꾸기 + 기준점 이동 + SC_SPECTATE
void BattleContent::SetSpectate(GamePlayer* q, uint32_t target)
{
	GamePlayer* t = target ? FindById(target) : nullptr;
	if (t && t->IsAlive() && !t->disconnecting)
	{
		MoveObserver(q, t->sectorX, t->sectorY);
		q->spectateTarget = t->playerId;
	}
	else
	{
		MoveObserver(q, q->deathSx, q->deathSy);
		q->spectateTarget = 0;
	}
	if (q->disconnecting) return;
	Packet* pkt = Packet::NetAlloc();
	W16(pkt, PT_SC_SPECTATE);
	W32(pkt, q->spectateTarget);
	SendTo(q, pkt);
}

// p가 죽거나 나가거나 파티를 떠남: p를 관전하던 사람은 살아있는 파티원 → 교전 중 무작위 플레이어 → 사망 지점 순으로
void BattleContent::OnPlayerGone(GamePlayer* p)
{
	uint32_t now = GetServerTimeMs();
	for (auto& kv : m_players)
	{
		GamePlayer* q = kv.second;
		if (q == p || !q->IsDead() || q->spectateTarget != p->playerId) continue;
		uint32_t next = 0;
		if (q->partyId && q->partyId == p->partyId)
		{
			RoomParty* party = FindParty(q->partyId);
			if (party)
				for (uint32_t id2 : party->members)
				{
					GamePlayer* c = FindById(id2);
					if (c && c != p && c != q && c->IsAlive() && !c->disconnecting) { next = c->playerId; break; }
				}
		}
		if (!next && !HasAlivePartyMember(q, p->playerId)) next = PickCombatTarget(q, p->playerId, now);
		SetSpectate(q, next);
	}
}

void BattleContent::HandleSpectate(GamePlayer* p, uint32_t targetId)
{
	if (!p->IsDead()) return;
	if (targetId == 0) { SetSpectate(p, 0); return; }
	if (targetId == SPECTATE_NEXT)
	{
		// 다음 교전 중 플레이어 (지금 대상 제외, 다른 대상이 없으면 그대로)
		uint32_t next = PickCombatTarget(p, p->spectateTarget, GetServerTimeMs());
		SetSpectate(p, next ? next : p->spectateTarget);
		return;
	}
	GamePlayer* t = FindById(targetId);
	if (t && t != p && p->partyId && t->partyId == p->partyId && t->IsAlive() && !t->disconnecting)
		SetSpectate(p, targetId);
	else
		SetSpectate(p, p->spectateTarget);     // 파티원이 아님 → 지금 대상 유지
}

////////////////////////////////////////////////////////////////////////
// 파티 (18.9)
////////////////////////////////////////////////////////////////////////
BattleContent::RoomParty* BattleContent::FindParty(uint32_t id)
{
	auto it = m_parties.find(id);
	return it == m_parties.end() ? nullptr : &it->second;
}

uint32_t BattleContent::CreateRoomParty(GamePlayer* leader, uint32_t now)
{
	char code[PartyDirectory::CODE_LEN];
	uint32_t id = PartyDirectory::Instance().Create(m_roomNo, leader->team, code);
	PartyDirectory::Instance().Confirm(id);
	JoinRoomParty(leader, id);
	GameLog("[room %d] party %u (%.6s) created by player %u", m_roomNo, id, code, leader->playerId);
	return id;
}

void BattleContent::JoinRoomParty(GamePlayer* p, uint32_t partyId)
{
	RoomParty* party = FindParty(partyId);
	if (!party)
	{
		m_parties[partyId] = RoomParty{ partyId, p->playerId, {} };
		party = &m_parties[partyId];
	}
	if (std::find(party->members.begin(), party->members.end(), p->playerId) == party->members.end())
		party->members.push_back(p->playerId);
	p->partyId = partyId;
	// 이 플레이어에게 걸린 다른 초대는 무효
	for (size_t i = 0; i < m_invites.size();)
	{
		if (m_invites[i].target == p->playerId) { m_invites[i] = m_invites.back(); m_invites.pop_back(); }
		else i++;
	}
}

void BattleContent::RemoveFromParty(GamePlayer* p, uint32_t now, bool kicked)
{
	uint32_t pid = p->partyId;
	RoomParty* party = FindParty(pid);
	if (!party) { p->partyId = 0; return; }
	OnPlayerGone(p);    // p를 관전하던 사람 대상 전환
	auto& m = party->members;
	m.erase(std::remove(m.begin(), m.end(), p->playerId), m.end());
	PartyDirectory::Instance().Leave(pid, now);
	p->partyId = 0;
	// p가 파티원을 관전 중이었으면 이제 파티가 없으므로 교전 중 무작위 플레이어로 (v9, 18.4)
	if (p->IsDead() && !p->disconnecting)
	{
		GamePlayer* t = p->spectateTarget ? FindById(p->spectateTarget) : nullptr;
		if (p->spectateTarget == 0 || (t && t->partyId == pid)) SetSpectate(p, PickCombatTarget(p, 0, now));
	}
	if (m.empty())
	{
		m_parties.erase(pid);
	}
	else
	{
		if (party->leader == p->playerId) party->leader = m.front();     // 가장 먼저 들어온 파티원
		SendPartyInfo(*party);
	}
	if (!p->disconnecting)
	{
		SendPartyInfoTo(p, nullptr);
		if (kicked) SendPartyResult(p, PARTY_RES_KICKED);
	}
}

void BattleContent::SendPartyInfo(RoomParty& party)
{
	for (uint32_t id : party.members)
	{
		GamePlayer* q = FindById(id);
		if (q && !q->disconnecting) SendPartyInfoTo(q, &party);
	}
}

void BattleContent::SendPartyInfoTo(GamePlayer* p, RoomParty* party)
{
	Packet* pkt = Packet::NetAlloc();
	W16(pkt, PT_SC_PARTY_INFO);
	char code[PartyDirectory::CODE_LEN] = {};
	if (party) PartyDirectory::Instance().Code(party->id, code);
	for (int i = 0; i < PartyDirectory::CODE_LEN; i++) W8(pkt, (uint8_t)code[i]);
	W32(pkt, party ? party->leader : 0);
	std::vector<GamePlayer*> ms;
	if (party)
		for (uint32_t id : party->members) { GamePlayer* q = FindById(id); if (q) ms.push_back(q); }
	W8(pkt, (uint8_t)ms.size());
	for (GamePlayer* q : ms)
	{
		W32(pkt, q->playerId);
		WName(pkt, q->name, NAME_LEN);
		W16(pkt, q->IsAlive() ? q->hp : 0);
		W8(pkt, q->IsAlive() ? 1 : (q->IsDowned() ? 2 : 0));       // v9: 0 사망, 1 생존, 2 빈사
	}
	SendTo(p, pkt);
}

void BattleContent::SendPartyResult(GamePlayer* p, uint8_t code)
{
	if (!p || p->disconnecting) return;
	Packet* pkt = Packet::NetAlloc();
	W16(pkt, PT_SC_PARTY_RESULT);
	W8(pkt, code);
	SendTo(p, pkt);
}

void BattleContent::HandlePartyCreate(GamePlayer* p, uint32_t now)
{
	if (p->isDummy) return;
	if (p->partyId) { SendPartyResult(p, PARTY_RES_TARGET_HAS_PARTY); return; }
	uint32_t id = CreateRoomParty(p, now);
	SendPartyInfo(*FindParty(id));
	SendPartyResult(p, PARTY_RES_OK);
}

void BattleContent::HandlePartyInvite(GamePlayer* p, uint32_t targetId, uint32_t now)
{
	if (p->isDummy) return;
	GamePlayer* t = FindById(targetId);
	if (!t || t == p || t->team != p->team || !p->IsAlive() || !t->IsAlive() || t->disconnecting ||
		!SectorMap::IsNear(p->sectorX, p->sectorY, t->sectorX, t->sectorY, m_cfg.viewSectorRadius))
	{
		SendPartyResult(p, PARTY_RES_NO_TARGET);
		return;
	}
	if (t->partyId) { SendPartyResult(p, PARTY_RES_TARGET_HAS_PARTY); return; }
	if (!p->partyId)
	{
		CreateRoomParty(p, now);        // 파티가 없으면 초대할 때 생긴다
		SendPartyInfo(*FindParty(p->partyId));
	}
	RoomParty* party = FindParty(p->partyId);
	if (!party || (int)party->members.size() >= m_cfg.partyMax) { SendPartyResult(p, PARTY_RES_FULL); return; }
	for (size_t i = 0; i < m_invites.size();)
	{
		if (m_invites[i].target == t->playerId && m_invites[i].partyId == party->id) { m_invites[i] = m_invites.back(); m_invites.pop_back(); }
		else i++;
	}
	m_invites.push_back({ p->playerId, t->playerId, party->id, now + (uint32_t)std::max(0, m_cfg.partyInviteMs) });
	Packet* pkt = Packet::NetAlloc();
	W16(pkt, PT_SC_PARTY_INVITE);
	W32(pkt, p->playerId);
	WName(pkt, p->name, NAME_LEN);
	SendTo(t, pkt);
	SendPartyResult(p, PARTY_RES_OK);
}

void BattleContent::HandlePartyReply(GamePlayer* p, uint32_t inviterId, uint8_t accept, uint32_t now)
{
	auto it = std::find_if(m_invites.begin(), m_invites.end(),
		[&](const PartyInvite& v) { return v.target == p->playerId && v.inviter == inviterId; });
	if (it == m_invites.end()) { SendPartyResult(p, PARTY_RES_TIMEOUT); return; }
	PartyInvite inv = *it;
	m_invites.erase(it);
	GamePlayer* inviter = FindById(inviterId);
	if (!accept) { SendPartyResult(inviter, PARTY_RES_DECLINED); return; }
	if (p->partyId) { SendPartyResult(p, PARTY_RES_TARGET_HAS_PARTY); return; }
	RoomParty* party = FindParty(inv.partyId);
	if (!party) { SendPartyResult(p, PARTY_RES_NO_TARGET); return; }
	// 코드 참가(EntryContent)와 동시에 와도 정원을 넘지 않도록 디렉터리에서 자리를 얻는다 (18.9)
	if (PartyDirectory::Instance().ReserveInRoom(inv.partyId, m_cfg.partyMax) != PartyDirectory::OK)
	{
		SendPartyResult(p, PARTY_RES_FULL);
		SendPartyResult(inviter, PARTY_RES_FULL);
		return;
	}
	PartyDirectory::Instance().Confirm(inv.partyId);
	JoinRoomParty(p, inv.partyId);
	SendPartyInfo(*party);
}

void BattleContent::HandlePartyLeave(GamePlayer* p, uint32_t now)
{
	if (!p->partyId) return;
	RemoveFromParty(p, now, false);
}

void BattleContent::HandlePartyKick(GamePlayer* p, uint32_t targetId, uint32_t now)
{
	RoomParty* party = FindParty(p->partyId);
	if (!party || party->leader != p->playerId) { SendPartyResult(p, PARTY_RES_NO_PERMISSION); return; }
	GamePlayer* t = FindById(targetId);
	if (!t || t == p || t->partyId != p->partyId) { SendPartyResult(p, PARTY_RES_NO_TARGET); return; }
	RemoveFromParty(t, now, true);
	SendPartyResult(p, PARTY_RES_OK);
}

void BattleContent::UpdateParties(uint32_t now)
{
	// 초대 만료
	for (size_t i = 0; i < m_invites.size();)
	{
		if (TimeDiff(now, m_invites[i].expireAt) >= 0)
		{
			SendPartyResult(FindById(m_invites[i].inviter), PARTY_RES_TIMEOUT);
			m_invites[i] = m_invites.back();
			m_invites.pop_back();
		}
		else i++;
	}
	// 파티원 위치·HP·부활 시각 (3x3 밖이어도)
	if (TimeDiff(now, m_lastPartyPos) >= m_cfg.partyPosIntervalMs)
	{
		m_lastPartyPos = now;
		for (auto& kv : m_parties)
		{
			RoomParty& party = kv.second;
			if (party.members.size() < 2) continue;
			std::vector<GamePlayer*> ms;
			for (uint32_t id : party.members) { GamePlayer* q = FindById(id); if (q) ms.push_back(q); }
			std::vector<unsigned long long> hs;
			for (GamePlayer* q : ms) if (!q->disconnecting) hs.push_back(q->sessionHandle);
			if (hs.empty()) continue;
			Packet* pkt = Packet::Alloc();
			W16(pkt, PT_SC_PARTY_POS);
			W8(pkt, (uint8_t)ms.size());
			for (GamePlayer* q : ms)
			{
				W32(pkt, q->playerId);
				WF(pkt, q->x); WF(pkt, q->z);
				W16(pkt, q->IsAlive() ? q->hp : (q->IsDowned() ? (uint16_t)ceilf(q->downedHp) : 0));
				W32(pkt, q->IsAlive() ? 0 : q->respawnAt);
				W8(pkt, q->StateCode());            // v9: 0 생존 1 빈사 2 사망
			}
			Multicast(hs, pkt);
		}
	}
	// 빈 파티 코드 만료
	if (TimeDiff(now, m_lastPartyExpire) >= 1000)
	{
		m_lastPartyExpire = now;
		PartyDirectory::Instance().Expire(now, m_cfg.partyCodeTtlMs);
	}
}
