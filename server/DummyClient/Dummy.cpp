#include "Dummy.h"
#include "Nav.h"
#include <mutex>
#include <deque>

////////////////////////////////////////////////////////////////////////
// v9 공유 표: 로비 봇 요청 큐, 빈사 구하기 예약 (game-spec 19.17-6/9)
////////////////////////////////////////////////////////////////////////
namespace
{
	std::mutex g_botReqLock;
	std::deque<BotRequest> g_botReqs;
	std::deque<BrFillRequest> g_brReqs;     // v14 (g_botReqLock으로 보호)
	struct ReviveClaim { int dummy; uint32_t at; };
	std::mutex g_reviveLock;
	std::unordered_map<uint32_t, ReviveClaim> g_reviveClaims;
}
void PushBotRequest(const BotRequest& r) { std::lock_guard<std::mutex> g(g_botReqLock); g_botReqs.push_back(r); }
void PushBrFillRequest(const BrFillRequest& r) { std::lock_guard<std::mutex> g(g_botReqLock); g_brReqs.push_back(r); }
bool PopBrFillRequest(BrFillRequest& out)
{
	std::lock_guard<std::mutex> g(g_botReqLock);
	if (g_brReqs.empty()) return false;
	out = g_brReqs.front();
	g_brReqs.pop_front();
	return true;
}
bool PopBotRequest(BotRequest& out)
{
	std::lock_guard<std::mutex> g(g_botReqLock);
	if (g_botReqs.empty()) return false;
	out = g_botReqs.front();
	g_botReqs.pop_front();
	return true;
}
bool ClaimRevive(uint32_t downedId, int dummyIndex, uint32_t now)
{
	std::lock_guard<std::mutex> g(g_reviveLock);
	auto it = g_reviveClaims.find(downedId);
	// 예약은 빈사 1명당 1명. 오래된 예약(20초)은 버린다 (예약한 더미가 끊겼거나 멈춤)
	if (it != g_reviveClaims.end() && it->second.dummy != dummyIndex && TimeDiff(now, it->second.at) < 20000) return false;
	g_reviveClaims[downedId] = { dummyIndex, now };
	return true;
}
void ReleaseRevive(uint32_t downedId, int dummyIndex)
{
	std::lock_guard<std::mutex> g(g_reviveLock);
	auto it = g_reviveClaims.find(downedId);
	if (it != g_reviveClaims.end() && it->second.dummy == dummyIndex) g_reviveClaims.erase(it);
}
#include "Network.h"
#include "EventLog.h"
#include <cmath>
#include <algorithm>

namespace
{
	const float PI_F = 3.14159265f;
	const int ENTER_TIMEOUT_MS = 10000;
	const int MOVE_SEND_MS = 100;           // 이동 중 CS_MOVE 주기 (클라와 동일)
	const int MOVE_MIN_MS = 50;             // 속도 변화 시 최소 간격
	const float AIM_SEND_DEG = 5.0f;
	const int PING_MS = 2000;
	const int HEARTBEAT_MS = 60000;
	const int REMOTE_EXTRAPOLATE_MAX_MS = 200;
	const int MAX_LOS_CHECKS = 4;           // 대상 선택 시 시야선(벽) 검사 최대 횟수
	const int HIT_STALE_MS = 1500;          // 보고 시한을 넘긴 명중은 버린다

	float AngleDiff(float a, float b)
	{
		float d = fmodf(fabsf(a - b), 360.0f);
		return d > 180.0f ? 360.0f - d : d;
	}
	float ToAim(float dx, float dz)
	{
		float a = atan2f(dz, dx) * 180.0f / PI_F;
		return a < 0 ? a + 360.0f : a;
	}
}

void Dummy::Init(int idx)
{
	index = idx;
	InitializeSRWLock(&lock);
	m_rng.seed((uint32_t)idx * 2654435761u ^ NowMs());
	float lo = std::clamp(g_cfg.weaknessMin, 0.0f, 1.0f), hi = std::clamp(g_cfg.weaknessMax, 0.0f, 1.0f);
	if (hi < lo) std::swap(lo, hi);
	m_weak = lo + (hi - lo) * Rand01();
	m_reconnectAt = NowMs() + (uint32_t)RandInt(0, 500);
}

void Dummy::SetLevel(int lv)
{
	float lo = std::clamp(g_cfg.weaknessMin, 0.0f, 1.0f), hi = std::clamp(g_cfg.weaknessMax, 0.0f, 1.0f);
	if (hi < lo) std::swap(lo, hi);
	m_level = lv;
	float base = lv == 0 ? hi : (lv == 1 ? (lo + hi) * 0.5f : lo);
	m_weak = std::clamp(base + (Rand01() - 0.5f) * 0.1f, lo, hi);
}

void Dummy::Send(PacketWriter& w)
{
	if (!w.Ok()) return;
	const char* data = w.Data();
	g_net.Send(this, data, w.Size());
}

////////////////////////////////////////////////////////////////////////
// 로직 틱
////////////////////////////////////////////////////////////////////////
void Dummy::Tick(uint32_t now)
{
	// fill 모드: 조절기가 진영을 배정한 더미만, fixed 모드: 앞 번호부터 목표 인원까지 (game-spec 18.16)
	bool wanted = g_cfg.fillMode ? (m_fillTeam >= 0) : (index < g_targetCount.load(std::memory_order_relaxed) && !m_retired);

	// v14 허브 (26.1): 입장하지 않고 생존전 빈자리 요청만 받는다. 끊기면 다시 연결
	if (m_hub)
	{
		if (net == NetState::Idle)
		{
			if (TimeDiff(now, m_reconnectAt) >= 0 && TakeConnectToken() && !g_net.Connect(this, now)) m_reconnectAt = now + 2000;
		}
		else if (net == NetState::Connected && TimeDiff(now, m_nextHeartbeat) >= 0)
		{
			PacketWriter w(PT_CS_HEARTBEAT);
			Send(w);
			m_nextHeartbeat = now + HEARTBEAT_MS;
		}
		return;
	}
	// v14 생존전 결과를 받은 더미는 잠시 뒤 나간다 (다음 판은 서버가 새로 요청)
	if (m_brMode && m_brLeaveAt && net == NetState::Connected && TimeDiff(now, m_brLeaveAt) >= 0)
	{
		BrRelease(now, "br: match over");
		return;
	}

	if (net == NetState::Idle)
	{
		if (wanted && TimeDiff(now, m_reconnectAt) >= 0 && TakeConnectToken())
		{
			if (!g_net.Connect(this, now))
				m_reconnectAt = now + 1000 + (uint32_t)RandInt(0, 1000);
		}
		return;
	}
	if (!wanted && (net == NetState::Connected || net == NetState::Connecting))
	{
		g_net.Close(this, true, now, "target count reduced");     // 인원 축소
		return;
	}
	if (net != NetState::Connected) return;

	switch (game)
	{
	case GameState::Entering:
		if (TimeDiff(now, m_enterDeadline) > 0)
		{
			g_stats.enterTimeout++;
			m_reconnectAt = now + 3000;
			g_net.Close(this, false, now, "enter timeout (no SC_ENTER_GAME in 10s)");
		}
		break;
	case GameState::InGame:
		GameTick(now);
		break;
	case GameState::Dead:
		// v8: 사망해도 연결 유지 → 서버가 respawn_ms 뒤 부활시킨다 (SC_RESPAWN).
		// fill 모드에서 진영이 넘쳤거나, fixed 모드의 퇴장(death_mode leave)이면 부활 대기 중에 끊는다
		if (m_fillRelease)
		{
			g_stats.fillReleased++;
			m_fillTeam = -1;
			m_fillRelease = false;
			if (m_botAdded) SetParty(0, nullptr, false);
			g_net.Close(this, true, now, "fill: team over capacity");
		}
		else if (m_quitOnDeath)
		{
			// v9 (19.17-8): 사망할 때 2% 확률로 나갔다가 reconnect_delay_ms 뒤 다른 이름으로 다시 들어온다 (파티 더미는 같은 파티 코드로)
			m_quitOnDeath = false;
			m_nameSalt++;
			g_stats.quits++;
			if (m_partyMode == 1) m_partyMode = m_partyCode[0] ? 2 : 0;    // 파티장이었으면 이제 코드로 참가
			g_net.Close(this, true, now, "quit on death (2%)");
		}
		else if (m_retired) g_net.Close(this, true, now, "death_mode leave");
		else if (TimeDiff(now, m_nextHeartbeat) >= 0)
		{
			// 사망 중에도 하트비트 유지
			PacketWriter w(PT_CS_HEARTBEAT);
			Send(w);
			m_nextHeartbeat = now + HEARTBEAT_MS;
		}
		break;
	default:
		break;
	}
}

////////////////////////////////////////////////////////////////////////
// 네트워크 콜백
////////////////////////////////////////////////////////////////////////
void Dummy::OnConnected(uint32_t now)
{
	game = GameState::Entering;
	m_enterDeadline = now + ENTER_TIMEOUT_MS;

	lastKick = 0;
	// 진영: fill = 조절기가 배정, fixed = team 설정(auto면 번호로 번갈아, TEAM_LOCKED 받으면 반대쪽)
	if (g_cfg.fillMode && m_fillTeam >= 0) m_team = (uint8_t)m_fillTeam;
	else if (g_cfg.fixedTeam >= 0) m_team = (uint8_t)g_cfg.fixedTeam;
	else m_team = (uint8_t)((index + m_autoTeamFlip) & 1);
	m_brPlane = m_brFalling = false;
	m_brLeaveAt = 0;
	m_zoneActive = false;
	if (m_hub)
	{
		// v14 허브 등록 (CS_DUMMY_HUB): 입장 대기 Content에 남아 하트비트만 보낸다
		game = GameState::None;
		m_nextHeartbeat = now + HEARTBEAT_MS;
		PacketWriter h(PT_CS_DUMMY_HUB);
		for (int i = 0; i < DUMMY_TOKEN_LEN; i++) h.W8(i < (int)g_cfg.dummyToken.size() ? (uint8_t)g_cfg.dummyToken[i] : 0);
		Send(h);
		g_eventLog.Write("BR_HUB", "#%d hub connected", index + 1);
		return;
	}
	if (m_brMode) { m_team = 0; m_partyMode = 0; }
	PacketWriter w(PT_CS_ENTER_GAME);
	w.W32(GAME_PROTOCOL_VERSION);
	w.WName16(Name16());
	w.W8(m_team);
	w.W8(m_partyMode);          // v9: 더미끼리 파티(만들기·참가), 로비 봇은 코드 참가 (19.13, 19.17-6)
	for (int i = 0; i < PARTY_CODE_LEN; i++) w.W8(m_partyMode == 2 ? (uint8_t)m_partyCode[i] : 0);
	for (int i = 0; i < DUMMY_TOKEN_LEN; i++) w.W8(i < (int)g_cfg.dummyToken.size() ? (uint8_t)g_cfg.dummyToken[i] : 0);   // v8 더미 식별 (18.10)
	w.W8(m_brMode ? GAME_MODE_BR : GAME_MODE_WAR);     // v14 모드
	w.W8(0);                                           // v14 스쿼드 (5단계)
	Send(w);
}

// 닉네임: dummy_names.txt(섞인 순서)에서 번호대로, 목록보다 많으면 목록 이름 + 번호 (12자 이내)
std::u16string Dummy::Name16() const
{
	if (g_names.empty())
	{
		std::string name = g_cfg.namePrefix + std::to_string(index + 1 + (int)m_nameSalt * 100000);
		if (name.size() > (size_t)NAME_LEN) name = name.substr(name.size() - NAME_LEN);
		return std::u16string(name.begin(), name.end());
	}
	size_t n = g_names.size();
	size_t key = (size_t)index + (size_t)m_nameSalt * 7u * n + (size_t)m_nameSalt;     // 다시 들어오면 다른 이름 (19.17-8)
	if (key < n) return g_names[key];
	std::u16string base = g_names[(key * 7919u) % n];
	std::string num = std::to_string(key / n + 1);
	size_t keep = std::min(base.size(), (size_t)NAME_LEN - num.size());
	return base.substr(0, keep) + std::u16string(num.begin(), num.end());
}

std::string Dummy::Name() const
{
	return U16ToUtf8(Name16());
}

const char* Dummy::StateName(GameState g) const
{
	switch (g)
	{
	case GameState::Entering: return "Entering";
	case GameState::InGame: return "InGame";
	case GameState::Dead: return "Dead";
	default: return "None";
	}
}

void Dummy::LogConnectFail(const char* reason, int err)
{
	g_eventLog.Add(EventLog::CONNECT_FAIL);
	g_eventLog.Write("CONNECT_FAIL", "#%d %s %s (%d %s)", index + 1, Name().c_str(), reason, err, EventLog::ErrorText(err).c_str());
}

void Dummy::OnClosed(uint32_t now, bool intended)
{
	if (!intended && game == GameState::InGame) g_stats.unexpectedDisconnects++;
	GameState prev = game;

	// 비정상 종료 기록: 우리가 끊지 않았고, 사망 후 서버의 정상 종료(death_disconnect)도 아닌 경우
	if (!intended && prev != GameState::Dead)
	{
		const char* reason = closeReason ? closeReason : "unknown";
		std::string errText = closeError ? std::to_string(closeError) + " " + EventLog::ErrorText(closeError) : std::string("-");
		if (closedWhileConnecting)
		{
			g_eventLog.Add(EventLog::CONNECT_FAIL);
			g_eventLog.Write("CONNECT_FAIL", "#%d %s %s (%s)", index + 1, Name().c_str(), reason, errText.c_str());
		}
		else
		{
			bool enterFail = (prev == GameState::Entering || prev == GameState::None);
			g_eventLog.Add(enterFail ? EventLog::ENTER_FAIL : EventLog::DISCONNECT);
			g_eventLog.Write(enterFail ? "ENTER_FAIL" : "DISCONNECT",
				"#%d %s id=%u state=%s reason=\"%s\" err=(%s) kick=%d connected=%dms lastRecv=%dms pos=(%.1f,%.1f) visible=%d sendQ=%dB",
				index + 1, Name().c_str(), m_myId, StateName(prev), reason, errText.c_str(), (int)lastKick,
				TimeDiff(now, connectedAt), TimeDiff(now, lastRecvAt), m_x, m_z, (int)m_remotes.size(), (int)sendQ.size());
		}
	}
	game = GameState::None;
	m_remotes.clear();
	m_hits.clear();
	m_targetId = 0;
	m_vx = m_vz = 0;

	// 다음 접속 시각: 사망 후엔 reconnect_delay, 그 외(끊김·실패)는 1~3초 백오프
	uint32_t delay = (prev == GameState::Dead) ? (uint32_t)g_cfg.reconnectDelayMs : 1000u;
	uint32_t at = now + delay + (uint32_t)RandInt(0, 1000);
	if (TimeDiff(at, m_reconnectAt) > 0) m_reconnectAt = at;
}

void Dummy::Die(uint32_t now)
{
	if (game == GameState::Dead) return;
	game = GameState::Dead;
	m_deadAt = now;
	g_stats.deaths++;
	if (!g_cfg.fillMode && !g_reconnectMode.load()) m_retired = true;
	m_vx = m_vz = 0;
	// v8: 사망 중에도 관전자로 시야 방송을 받으므로 m_remotes는 유지한다 (부활 시 서버가 시야 차이만 보냄)
	m_hits.clear();
	m_targetId = 0;
	m_capHolding = false;
	m_objRegion = -1;
	m_downed = false;
	StopReviving();
	if (g_cfg.fillMode && !m_botAdded && Rand01() < g_cfg.quitOnDeathChance) m_quitOnDeath = true;
	ChooseRespawnPoint();
}

void Dummy::OnPacket(const uint8_t* payload, int len, uint32_t now)
{
	PacketReader r(payload, len);
	uint16_t type = r.U16();

	if (m_hub)
	{
		// v14 허브: 생존전 빈자리 요청만 처리
		if (type == PT_SC_BR_FILL_REQUEST)
		{
			BrFillRequest q{};
			q.room = r.U8();
			q.count = r.U8();
			if (r.Ok() && q.count > 0) PushBrFillRequest(q);
		}
		else if (type == PT_SC_KICK) { lastKick = r.U8(); }
		else if (type == PT_SC_ENTER_GAME && r.U8() != ENTER_OK) g_eventLog.Write("BR_HUB", "hub rejected (dummy_token?)");
		return;
	}

	switch (type)
	{
	case PT_SC_ENTER_GAME:
	{
		uint8_t result = r.U8();
		if (result != ENTER_OK)
		{
			if (m_brMode)
			{
				// v14: 생존전 자리가 없거나(정원) 판이 시작됨 → 대기 더미로 (다음 요청을 기다린다)
				g_stats.enterOther++;
				m_fillTeam = -1;
				m_brMode = false;
				SetParty(0, nullptr, false);
				m_reconnectAt = now + 1000;
				g_net.Close(this, true, now, result == ENTER_MATCH_RUNNING ? "br: match running" : "br: room full");
				return;
			}
			if (result == ENTER_SERVER_FULL) { g_stats.enterFull++; m_reconnectAt = now + 5000 + (uint32_t)RandInt(0, 2000); }
			else if (result == ENTER_TEAM_LOCKED)
			{
				// 진영 한도 (18.10): fill 모드는 배정 해제(조절기가 다시 판단), fixed auto는 다음에 반대 진영
				g_stats.teamLocked++;
				if (g_cfg.fillMode) m_fillTeam = -1;
				else if (g_cfg.fixedTeam < 0) m_autoTeamFlip ^= 1;
				m_reconnectAt = now + 2000 + (uint32_t)RandInt(0, 2000);
			}
			else if (result == ENTER_PARTY_NOT_FOUND || result == ENTER_PARTY_FULL)
			{
				// 파티가 사라졌거나 가득 참 → 솔로로 (로비 봇은 그만둔다)
				g_stats.enterOther++;
				if (m_botAdded) { m_fillTeam = -1; SetParty(0, nullptr, false); }
				else { SetParty(0, nullptr, false); m_group = -1; }
				m_reconnectAt = now + 1000;
			}
			else g_stats.enterOther++;
			static const char* names[] = { "OK", "enter rejected: SERVER_FULL", "enter rejected: VERSION_MISMATCH", "enter rejected: INVALID_NAME",
				"enter rejected: TEAM_LOCKED", "enter rejected: PARTY_NOT_FOUND", "enter rejected: PARTY_FULL", "enter rejected: BAD_TOKEN (dummy_token)", "enter rejected: MATCH_RUNNING" };
			g_net.Close(this, false, now, result < 9 ? names[result] : "enter rejected: unknown result");
			return;
		}
		m_myId = r.U32();
		r.U8();                         // room
		m_x = r.F(); m_z = r.F();
		r.U16(); r.U16();               // hp, maxHp
		m_moveSpeed = r.F();
		m_radius = r.F();
		m_weaponId = r.U8();
		uint32_t serverTime = r.U32();
		r.Skip(NAME_LEN * 2);
		uint32_t mapHash = r.U32();
		if (r.Remain() >= 4) m_sprintMul = r.F();
		if (r.Remain() >= 1) m_team = r.U8();      // v8
		g_serverMapHash.store(mapHash);
		static std::atomic<bool> s_mapWarned{ false };
		if ((!g_map.Loaded() || mapHash != g_map.Hash()) && !s_mapWarned.exchange(true))
			g_eventLog.Write("MAP_MISMATCH", "server 0x%08X dummy 0x%08X (%s) -> moves will be rejected (move:blocked) and dummies kicked",
				mapHash, g_map.Loaded() ? g_map.Hash() : 0u, g_map.Loaded() ? "different map" : "dummy map not loaded");

		game = GameState::InGame;
		g_stats.enterOk++;
		m_clockOffset = (int32_t)(serverTime - now);    // 대략값 → 핑으로 보정
		m_bestRtt = 1 << 30;
		m_pingsSent = 0;
		m_nextPing = now;
		m_nextHeartbeat = now + HEARTBEAT_MS;
		m_lastTick = now;
		m_nextTurn = now;
		m_nextTargetScan = now + 300;
		m_nextFire = now;
		m_vx = m_vz = 0;
		m_lastSentVx = m_lastSentVz = 0;
		m_forceMove = true;
		m_remotes.clear();
		m_hits.clear();
		m_targetId = 0;
		m_haveWeapon = false;
		m_rolling = false;
		m_rollReadyAt = now + 1000;
		m_nextWanderRollCheck = now + 1000;
		// 무기·인벤토리·에어드랍 초기화 (입장마다 권총으로 시작)
		m_pistolId = m_weaponId;
		m_equipped = 2; m_specialId = 0; m_specialDur = 0; m_switchSent = false;
		m_defCount = 0;
		m_airdrops.clear();
		m_lootIgnore.clear();
		ResetLoot();
		ResetWarState();
		m_terrKnown = false;
		m_spawns.clear();
		for (int i = 0; i < War::REGIONS; i++) m_hasFlag[i] = false;
		m_downed = false;
		m_stamina = g_cfg.staminaMax; m_exhausted = false; m_staminaUsedAt = 0;
		m_partyId = 0; m_partyLeader = 0; m_leaderState = 2; m_leaderPosAt = 0;
		m_reviveTarget = 0; m_reviveSent = false;
		m_reloading = m_spinning = false; m_aimVel = 0; m_hitLookUntil = now; m_followBack = false;
		m_rackAt = now + 250 + (uint32_t)RandInt(0, 250);
		if (m_brMode) { m_rackAt = 0; g_stats.brEntered++; }
		return;
	}
	// v14 생존전 (26장)
	case PT_SC_BR_START:
		m_brPlane = true;
		m_brFalling = false;
		m_remotes.clear();
		m_hits.clear();
		m_targetId = 0;
		m_vx = m_vz = 0;
		m_zoneActive = false;
		ResetLoot();
		return;
	case PT_SC_BR_DROP:
	{
		uint32_t id = r.U32();
		float x = r.F(), z = r.F();
		if (!r.Ok() || id != m_myId) return;
		m_brPlane = false;
		m_brFalling = true;
		m_x = x; m_z = z;
		m_vx = m_vz = 0;
		return;
	}
	case PT_SC_BR_LAND:
	{
		uint32_t id = r.U32();
		float x = r.F(), z = r.F();
		if (!r.Ok() || id != m_myId) return;
		m_brFalling = false;
		m_x = x; m_z = z;
		m_vx = m_vz = 0;
		m_lastSentVx = m_lastSentVz = 0;
		m_forceMove = true;
		m_rolling = false;
		m_rollReadyAt = now + 1000;
		m_lastTick = now;
		m_nextTurn = now;
		m_lastMoveSend = now + 350;     // 서버가 착지 직후 300ms 이동을 흡수한다
		return;
	}
	case PT_SC_ZONE:
	{
		uint8_t stage = r.U8();
		r.F(); r.F(); r.F();
		float nx = r.F(), nz = r.F(), nr = r.F();
		if (!r.Ok()) return;
		m_zoneActive = stage != ZONE_STAGE_NONE;
		m_zoneNX = nx; m_zoneNZ = nz; m_zoneNR = nr;
		return;
	}
	case PT_SC_BR_RESULT:
	{
		uint8_t rank = r.U8();
		uint8_t total = r.U8();
		if (!r.Ok()) return;
		if (rank == 1) g_stats.brWins++; else g_stats.brOut++;
		g_eventLog.Write("BR_RESULT", "#%d %s rank %d/%d", index + 1, Name().c_str(), (int)rank, (int)total);
		m_brLeaveAt = now + 1500 + (uint32_t)RandInt(0, 1500);
		if (m_brLeaveAt == 0) m_brLeaveAt = 1;
		return;
	}
	case PT_SC_WEAPON_DEFS:
	{
		int n = r.U8();
		for (int i = 0; i < n && r.Ok(); i++)
		{
			WeaponInfo w;
			w.id = r.U8(); w.damage = r.U16(); w.range = r.F(); w.speed = r.F();
			w.intervalMs = r.U16(); w.radius = r.F();
			w.magazine = r.U16(); w.reloadMs = r.U16();
			w.spreadDeg = r.F(); w.pellets = r.U8(); r.U8();    // spread, pellets, pierce
			r.F(); w.durability = r.U16(); w.slot = r.U8(); w.kind = (uint8_t)(r.U8() & 15); r.U8();   // jitterDeg, durability, slot, v13 kind·폭발 반경 (36B)
			w.moveMult = r.F(); w.spinUpMs = r.U16();                    // v10 (42B)
			if (!(w.moveMult > 0.05f && w.moveMult < 5.0f)) w.moveMult = 1.0f;
			if (w.pellets < 1) w.pellets = 1;
			if (!r.Ok() || w.speed <= 0) continue;
			if (m_defCount < MAX_DEFS) m_defs[m_defCount++] = w;
			if (w.id == m_pistolId) { m_weapon = w; m_haveWeapon = true; }
		}
		RefillAmmo();
		return;
	}
	case PT_SC_AMMO:
	{
		uint8_t id = r.U8();
		uint16_t ammo = r.U16();
		uint32_t endMs = r.U32();
		if (!r.Ok()) return;
		int slot = (id == m_pistolId) ? 1 : 0;
		m_ammo[slot] = ammo;
		m_spinning = false;     // 서버가 발사를 버렸다 (예열 불일치일 수 있음) → 다시 예열
		g_stats.ammoCorrections++;
		if (slot == AmmoSlot())
		{
			m_reloading = endMs != 0;
			if (m_reloading) m_reloadUntil = endMs - (uint32_t)m_clockOffset + 50;
		}
		return;
	}
	case PT_SC_INVENTORY:
	{
		// v16 (game-spec 29장): Equipped, Capacity, 장비 5칸 {Id, Count, Dur, Acc[4]}, 인벤토리 (더미는 W1만 본다)
		uint8_t prevSpecial = m_specialId;
		m_equipped = r.U8();
		r.U8();     // capacity
		m_specialId = r.U8();
		r.U8();
		m_specialDur = r.U16();
		if (!r.Ok()) return;
		if (m_specialId == 0) m_switchSent = false;
		EquipFromInventory();
		if (m_specialId != prevSpecial)
		{
			const WeaponInfo* sw = m_specialId ? FindDef(m_specialId) : nullptr;
			m_ammo[0] = sw ? sw->magazine : 0;
			m_reloading = false;
			if (m_specialId) g_stats.rackTakes++;
			if (m_spinning) m_spinning = false;     // 서버가 무기 교체 때 멈춤
		}
		// 특수 무기를 얻었으면 바로 1번으로 전환해 사용 (game-spec 17.5)
		if (m_specialId != 0 && m_equipped != 1 && !m_switchSent)
		{
			PacketWriter w(PT_CS_SWITCH_WEAPON);
			w.W8(1);
			Send(w);
			m_switchSent = true;
			m_equipped = 1;
			EquipFromInventory();
			m_nextFire = now + 200;
			g_stats.specialPickups++;
		}
		return;
	}
	case PT_SC_SMOKE:
	{
		r.U32();
		SmokeInfo s;
		s.x = r.F(); s.z = r.F(); r.U8();
		s.r = r.U8() * 0.1f;
		uint32_t st = r.U32(), en = r.U32();
		if (!r.Ok()) return;
		s.start = st - (uint32_t)m_clockOffset; s.end = en - (uint32_t)m_clockOffset;
		m_smokes.push_back(s);
		return;
	}
	case PT_SC_AIRDROP:
	{
		AirdropInfo a;
		a.id = r.U32(); a.x = r.F(); a.z = r.F();
		if (!r.Ok()) return;
		for (auto& e : m_airdrops) if (e.id == a.id) return;
		m_airdrops.push_back(a);
		return;
	}
	case PT_SC_CONTAINER_DELETE:
	{
		int n = r.U8();
		for (int i = 0; i < n && r.Ok(); i++)
		{
			uint32_t id = r.U32();
			m_airdrops.erase(std::remove_if(m_airdrops.begin(), m_airdrops.end(), [id](const AirdropInfo& a) { return a.id == id; }), m_airdrops.end());
			if (id == m_lootId) ResetLoot();
		}
		return;
	}
	case PT_SC_CONTAINER_CONTENTS:
	{
		// v16: Id, N, {Id, Count, Dur}[N] → 특수 무기(slot 1)가 있는지만 본다
		uint32_t id = r.U32();
		int n = r.U8();
		uint8_t special = 0;
		for (int i = 0; i < n && r.Ok(); i++)
		{
			uint8_t iid = r.U8(); r.U8(); r.U16();
			const WeaponInfo* wi = FindDef(iid);
			if (!special && wi && wi->slot == 1) special = iid;
		}
		if (!r.Ok() || id != m_lootId) return;
		if (special != 0 && m_specialId == 0)
		{
			PacketWriter w(PT_CS_TAKE_ITEM);
			w.W32(id);
			w.W8(ITEM_SPECIAL_WEAPON);
			Send(w);
		}
		m_lootIgnore.push_back(id);     // 결과와 관계없이 이 에어드랍은 다시 노리지 않음
		ResetLoot();
		return;
	}
	case PT_SC_CREATE_CHARACTERS:
	{
		int n = r.U8();
		for (int i = 0; i < n && r.Ok(); i++)
		{
			uint32_t id = r.U32();
			r.Skip(NAME_LEN * 2);
			RemotePlayer p;
			p.x = r.F(); p.z = r.F(); p.vx = r.F(); p.vz = r.F();
			r.F(); r.U16(); r.U16(); r.U8();           // aim, hp, maxHp, weapon
			uint8_t flags = r.U8();
			r.U8();                                     // v13 발 높이 (더미는 쓰지 않음)
			p.team = (flags & CREATE_FLAG_TEAM_R) ? 1 : 0;
			p.downed = (flags & CREATE_FLAG_DOWNED) != 0;
			p.t = now;
			if (r.Ok() && id != m_myId) m_remotes[id] = p;
		}
		return;
	}
	case PT_SC_DELETE_CHARACTERS:
	{
		int n = r.U8();
		for (int i = 0; i < n && r.Ok(); i++)
		{
			uint32_t id = r.U32();
			m_remotes.erase(id);
			if (id == m_targetId) m_targetId = 0;
		}
		return;
	}
	case PT_SC_ROLL:
	{
		// 대상이 굴렀다: 도착점으로 옮기고, 그 대상에 대한 미보고 명중은 버린다 (되감기 검증에서 빗나감 → 부정 카운트 방지)
		uint32_t id = r.U32();
		r.F(); r.F();
		auto it = m_remotes.find(id);
		RemotePlayer p;
		p.x = r.F(); p.z = r.F(); p.vx = 0; p.vz = 0;
		p.t = now + 250;
		p.team = it != m_remotes.end() ? it->second.team : (uint8_t)(m_team ^ 1);
		p.downed = false;
		if (!r.Ok() || id == m_myId) return;
		m_remotes[id] = p;
		m_hits.erase(std::remove_if(m_hits.begin(), m_hits.end(), [id](const PendingHit& h) { return h.targetId == id; }), m_hits.end());
		return;
	}
	case PT_SC_MOVE:
	{
		uint32_t id = r.U32();
		auto it = m_remotes.find(id);
		if (it == m_remotes.end()) return;      // CREATE 전 이동은 버린다 (진영을 모름)
		RemotePlayer& p = it->second;
		p.x = r.F(); p.z = r.F(); p.vx = r.F(); p.vz = r.F();
		p.t = now;
		return;
	}
	case PT_SC_KNOCKBACK:
	{
		// v13 폭발 넉백 (25.4): 서버가 정한 도착점으로. 원격이면 구르기처럼 도착점으로 옮기고 그 대상의 미보고 명중은 버린다
		uint32_t id = r.U32();
		r.F(); r.F();
		float ex = r.F(), ez = r.F();
		if (!r.Ok()) return;
		if (id == m_myId)
		{
			m_x = ex; m_z = ez; m_vx = m_vz = 0;
			m_rolling = false;
			m_nextTurn = now;
			m_forceMove = true;
			return;
		}
		auto it = m_remotes.find(id);
		if (it == m_remotes.end()) return;
		it->second.x = ex; it->second.z = ez; it->second.vx = it->second.vz = 0; it->second.t = now + 300;
		m_hits.erase(std::remove_if(m_hits.begin(), m_hits.end(), [id](const PendingHit& h) { return h.targetId == id; }), m_hits.end());
		return;
	}
	case PT_SC_POSITION_CORRECT:
	{
		m_x = r.F(); m_z = r.F();
		m_vx = m_vz = 0;
		m_rolling = false;
		m_capHolding = false;       // 위치가 바뀌었으면 서버가 점령 참여를 해제했을 수 있다 → 다시 접근
		m_nextTurn = now;
		m_forceMove = true;
		g_stats.corrections++;
		return;
	}
	case PT_SC_DAMAGE:
	{
		uint32_t attacker = r.U32();
		uint32_t victim = r.U32();
		if (attacker == m_myId) g_stats.hitsConfirmed++;
		// v10: 대상이 없을 때 맞으면 공격한 쪽을 돌아본다 (20.8)
		if (victim == m_myId && m_targetId == 0)
		{
			auto it = m_remotes.find(attacker);
			if (it != m_remotes.end()) { m_hitLookAim = ToAim(it->second.x - m_x, it->second.z - m_z); m_hitLookUntil = now + 1500; }
		}
		return;
	}
	case PT_SC_PLAYER_DIE:
	{
		uint32_t victim = r.U32();
		uint32_t killer = r.U32();
		if (victim == m_myId) { Die(now); return; }
		if (killer == m_myId) g_stats.kills++;
		m_remotes.erase(victim);
		if (victim == m_targetId) m_targetId = 0;
		if (victim == m_reviveTarget) StopReviving();
		return;
	}
	case PT_SC_PLAYER_DOWN:
	{
		uint32_t victim = r.U32();
		if (!r.Ok()) return;
		if (victim == m_myId)
		{
			// 빈사 (19.15): 이동·사격·점령 중지
			m_downed = true;
			m_spinning = m_reloading = false;
			m_vx = m_vz = 0;
			m_forceMove = true;
			m_targetId = 0;
			m_hits.clear();
			ReleaseCaptureHold();
			StopReviving();
			g_stats.downs++;
			return;
		}
		auto it = m_remotes.find(victim);
		if (it != m_remotes.end()) it->second.downed = true;
		if (victim == m_targetId) m_targetId = 0;      // 빈사는 쏘지 않는다
		return;
	}
	case PT_SC_REVIVE:
	{
		uint32_t target = r.U32(), reviver = r.U32();
		uint8_t st = r.U8();
		if (!r.Ok()) return;
		if (st == REVIVE_DONE)
		{
			if (target == m_myId) { m_downed = false; m_forceMove = true; }
			auto it = m_remotes.find(target);
			if (it != m_remotes.end()) it->second.downed = false;
			if (reviver == m_myId) g_stats.revives++;
			if (target == m_reviveTarget) StopReviving();
		}
		else if (st == REVIVE_CANCEL && reviver == m_myId) m_reviveSent = false;
		return;
	}
	case PT_SC_PARTY_INFO:
	{
		char code[PARTY_CODE_LEN];
		for (int i = 0; i < PARTY_CODE_LEN; i++) code[i] = (char)r.U8();
		uint32_t leader = r.U32();
		int n = r.U8();
		bool origIn = false;
		for (int i = 0; i < n && r.Ok(); i++)
		{
			uint32_t id = r.U32();
			r.Skip(NAME_LEN * 2); r.U16(); r.U8();
			if (id == m_origLeader) origIn = true;
		}
		if (!r.Ok()) return;
		m_partyLeader = n > 0 ? leader : 0;
		if (n > 0 && code[0]) memcpy(m_partyCode, code, PARTY_CODE_LEN);
		if (m_botAdded)
		{
			// 로비 봇: 처음 본 파티장이 파티를 떠나면 함께 나간다 (19.17-6)
			if (m_origLeader == 0 && n > 0) m_origLeader = leader;
			else if (m_origLeader != 0 && !origIn)
			{
				m_fillTeam = -1;
				SetParty(0, nullptr, false);
				g_net.Close(this, true, now, "bot: party leader left");
			}
		}
		return;
	}
	case PT_SC_PARTY_POS:
	{
		int n = r.U8();
		for (int i = 0; i < n && r.Ok(); i++)
		{
			uint32_t id = r.U32();
			float x = r.F(), z = r.F();
			r.U16(); r.U32();
			uint8_t st = r.U8();
			if (r.Ok() && id == m_partyLeader) { m_leaderX = x; m_leaderZ = z; m_leaderState = st; m_leaderPosAt = now; }
		}
		return;
	}
	case PT_SC_DUMMY_REQUEST:
	{
		BotRequest q{};
		for (int i = 0; i < PARTY_CODE_LEN; i++) q.code[i] = (char)r.U8();
		q.team = r.U8();
		q.count = r.U8();
		if (r.Ok() && q.count > 0) PushBotRequest(q);
		return;
	}
	case PT_SC_DEATH_RESULT:
	case PT_SC_DEATH_INFO:          // v8: 결과창 대신 사망 정보 (연결 유지)
		Die(now);
		return;
	case PT_SC_RESPAWN:
	{
		m_x = r.F(); m_z = r.F();
		if (!r.Ok()) return;
		game = GameState::InGame;
		g_stats.respawns++;
		m_vx = m_vz = 0;
		m_lastSentVx = m_lastSentVz = 0;
		m_forceMove = true;
		m_rolling = false;
		m_rollReadyAt = now + 1000;
		m_hits.clear();
		m_targetId = 0;
		m_lastTick = now;
		m_nextTurn = now;
		m_nextTargetScan = now + 300;
		m_nextFire = now;
		m_equipped = 2; m_specialId = 0; m_specialDur = 0; m_switchSent = false;
		EquipFromInventory();
		ResetLoot();
		m_objRegion = -1;
		m_capHolding = false;
		m_nextObjPick = now;
		m_downed = false;
		m_stamina = g_cfg.staminaMax; m_exhausted = false;
		RefillAmmo();
		m_spinning = false; m_aimVel = 0; m_hitLookUntil = now; m_followBack = false;
		m_rackAt = now + 150 + (uint32_t)RandInt(0, 250);
		return;
	}
	case PT_SC_TERRITORY:
	{
		uint8_t state = r.U8();
		r.U8(); r.U32();            // winner, state end
		uint8_t bits[13];
		for (int i = 0; i < 13; i++) bits[i] = r.U8();
		if (!r.Ok()) return;
		m_terr.Unpack(bits);
		m_terrKnown = true;
		m_warResult = state != 0;
		RecomputeConn();
		if (m_warResult) ReleaseCaptureHold();
		return;
	}
	case PT_SC_WAR_RESET:
		ResetWarState();
		return;
	case PT_SC_WAR_POINTS:
	{
		uint8_t kind = r.U8();
		int start = r.U8();
		int n = r.U8();
		if (kind == 2 && start == 0) m_spawns.clear();
		for (int i = 0; i < n && r.Ok(); i++)
		{
			uint8_t reg = r.U8();
			float x = r.F(), z = r.F();
			if (!r.Ok() || reg >= War::REGIONS) break;
			if (kind == 1) { m_hasFlag[reg] = true; m_flagX[reg] = x; m_flagZ[reg] = z; }
			else m_spawns.push_back({ x, z, reg });
		}
		return;
	}
	case PT_SC_CAPTURE_STATE:
	{
		int n = r.U8();
		for (int i = 0; i < n && r.Ok(); i++)
		{
			uint8_t reg = r.U8();
			uint8_t prog = r.U8(), holders = r.U8(), flags = r.U8();
			r.U32(); r.U32();
			if (!r.Ok() || reg >= War::REGIONS) break;
			m_capProgress[reg] = prog;
			m_capAtt[reg] = (uint8_t)(holders >> 4);
			m_capFlags[reg] = flags;
		}
		return;
	}
	case PT_SC_TEAM_COUNT:
	{
		int l = r.U16(), rr = r.U16();
		if (!r.Ok()) return;
		g_teamTotal[0].store(l);
		g_teamTotal[1].store(rr);
		g_teamCountAt.store(now ? now : 1);
		return;
	}
	case PT_SC_KICK:
	{
		uint8_t reason = r.U8();
		lastKick = reason;
		g_stats.kicks[reason < 5 ? reason : 0]++;
		return;
	}
	case PT_SC_PONG:
	{
		uint32_t clientTime = r.U32();
		uint32_t serverTime = r.U32();
		int rtt = TimeDiff(now, clientTime);
		if (rtt < 0) return;
		g_stats.AddRtt(rtt);
		// 최근 10초 안에서 RTT가 가장 작은 표본으로 오프셋 추정
		if (rtt <= m_bestRtt || TimeDiff(now, m_bestRttAt) > 10000)
		{
			m_bestRtt = rtt;
			m_bestRttAt = now;
			m_clockOffset = (int32_t)(serverTime + (uint32_t)(rtt / 2) - now);
		}
		return;
	}
	default:
		return;     // SC_FIRE, SC_SCORE, SC_RANKING_TOP3 등은 무시
	}
}

////////////////////////////////////////////////////////////////////////
// 게임 AI: 배회 → 적 발견 시 정지 후 사격
////////////////////////////////////////////////////////////////////////
void Dummy::GameTick(uint32_t now)
{
	float dt = TimeDiff(now, m_lastTick) / 1000.0f;
	if (dt > 0.2f) dt = 0.2f;
	if (dt < 0) dt = 0;
	m_lastTick = now;

	// 시각 동기화: 입장 직후 200ms 간격 3회, 이후 2초마다
	if (TimeDiff(now, m_nextPing) >= 0)
	{
		PacketWriter w(PT_CS_PING);
		w.W32(now);
		Send(w);
		m_pingsSent++;
		m_nextPing = now + (m_pingsSent < 3 ? 200 : PING_MS);
	}
	if (TimeDiff(now, m_nextHeartbeat) >= 0)
	{
		PacketWriter w(PT_CS_HEARTBEAT);
		Send(w);
		m_nextHeartbeat = now + HEARTBEAT_MS;
	}

	FlushHits(now);

	// v14 생존전: 비행기·낙하 중에는 움직이지 않는다 (서버가 떨어뜨리고 SC_BR_LAND로 착지 위치를 준다)
	if (m_brPlane || m_brFalling) { m_vx = m_vz = 0; return; }

	// 빈사 (19.15): 그 자리에 멈춰 기다린다 (사격·이동 없음)
	if (m_downed)
	{
		m_vx = m_vz = 0;
		SendMoveIfNeeded(now);
		return;
	}
	UpdateStamina(now, dt);
	UpdateFacing(now, dt);
	if (!m_brMode) RackTick(now);
	if (m_reloading && TimeDiff(now, m_reloadUntil) >= 0) { m_reloading = false; m_ammo[AmmoSlot()] = m_weapon.magazine; }

	// 구르는 중: 위치만 보간, 이동 패킷·사격 없음
	if (UpdateRoll(now)) return;

	bool canFire = g_fireEnabled.load(std::memory_order_relaxed) && m_haveWeapon;
	if (canFire && TimeDiff(now, m_nextTargetScan) >= 0)
	{
		SelectTarget(now);
		m_nextTargetScan = now + 250 + (uint32_t)RandInt(0, 100);
		// 반응 속도: 새 대상을 잡으면 첫 사격까지 reaction_base_ms × 약함 만큼 더 기다린다
		if (m_targetId != m_lastTargetId)
		{
			m_lastTargetId = m_targetId;
			if (m_targetId) m_firstShotAt = now + (uint32_t)(g_cfg.reactionBaseMs * m_weak);
		}
	}

	auto it = (canFire && m_targetId) ? m_remotes.find(m_targetId) : m_remotes.end();
	// v10: 살리는 중이면 빈사 적 때문에 멈추지 않는다 (20.8)
	if (it != m_remotes.end() && it->second.downed && m_reviveSent) it = m_remotes.end();
	if (it == m_remotes.end() && m_spinning) SetSpin(false, now);
	if (it != m_remotes.end())
	{
		// 교전: 대상 주위를 옆으로 돌며 조준·사격 (game-spec 17.5). 에어드랍 열기 대기는 처음부터 다시
		if (m_lootStage == 2) { m_lootStage = 1; m_lootOpenSent = false; }
		ReleaseCaptureHold();       // 깃발을 잡고 있었으면 놓고 싸운다 (18.16)
		StopReviving();             // 적이 보이면 구하기보다 교전 (19.13)
		const RemotePlayer& t = it->second;
		float age = std::min(TimeDiff(now, t.t), REMOTE_EXTRAPOLATE_MAX_MS) / 1000.0f;
		float tx = t.x + t.vx * age, tz = t.z + t.vz * age;
		float dx = tx - m_x, dz = tz - m_z;
		float dist = sqrtf(dx * dx + dz * dz);
		float range = std::min(g_cfg.engageRange, m_weapon.range - 2.0f);
		if (dist > range || dist < 0.01f)
		{
			m_targetId = 0;
		}
		else
		{
			m_wantAim = ToAim(dx, dz);
			CombatMove(now, dt, dx, dz, dist, range);
			// 교전 중 구르기: 쿨타임이 지나면 초당 roll_combat_per_sec 확률로 적의 옆 방향
			if (g_cfg.roll && TimeDiff(now, m_rollReadyAt) >= 0 && m_stamina >= g_cfg.staminaRoll + 2.0f && Rand01() < g_cfg.rollCombatPerSec * dt)
			{
				float side = Rand01() < 0.5f ? 1.0f : -1.0f;
				if (TryRoll(now, -dz / dist * side, dx / dist * side)) return;
			}
			SendMoveIfNeeded(now);      // 위치·조준을 먼저 알린 뒤 사격 (서버 원점 검사: 3m 이내)
			// 대상이 구르는 중이면(SC_ROLL 후 0.25초) 쏘지 않는다: 되감기 위치가 경로 중간이라 명중 보고가 거부됨
			// v10: 보간 회전으로 대상 쪽을 거의 바라볼 때만, 탄창·예열 준비가 되면 사격
			if (TimeDiff(now, m_nextFire) >= 0 && TimeDiff(now, t.t) >= 0 && TimeDiff(now, m_firstShotAt) >= 0 &&
				AngleDiff(m_aim, m_wantAim) < 12.0f && AmmoReady(now))
				Fire(now, tx, tz, t.vx, t.vz);
			return;
		}
	}
	else
	{
		m_targetId = 0;
	}

	// v14 생존전: 다음 자기장 원 밖이면 원 안으로 (교전 다음 순위)
	if (m_brMode && ZoneTick(now, dt)) { SendMoveIfNeeded(now); return; }

	// v9: 빈사 아군 구하기 (예약 1명) → 파티장 따라가기 (19.13, 19.17-9)
	if (ReviveTick(now, dt)) { SendMoveIfNeeded(now); return; }
	if (FollowTick(now, dt)) { SendMoveIfNeeded(now); return; }

	// 교전 중이 아니면 인식 거리 안의 에어드랍에서 특수 무기를 가져온다 (game-spec 17.5)
	if (LootTick(now, dt))
	{
		SendMoveIfNeeded(now);
		return;
	}

	// v8: 점령 가능 깃발로 가서 점령 / 공격받는 내 구역 수비 (18.16). 생존전에는 없음
	if (!m_brMode && CaptureTick(now, dt))
	{
		SendMoveIfNeeded(now);
		return;
	}

	Wander(now, dt);
	// 배회 중 구르기: 쿨타임마다 roll_wander_chance 확률로 진행 방향
	if (g_cfg.roll && (m_vx != 0 || m_vz != 0) && TimeDiff(now, m_rollReadyAt) >= 0 && m_stamina >= g_cfg.staminaRoll + 2.0f && TimeDiff(now, m_nextWanderRollCheck) >= 0)
	{
		m_nextWanderRollCheck = now + (uint32_t)g_cfg.rollCooldownMs;
		if (Rand01() < g_cfg.rollWanderChance)
		{
			float sp = sqrtf(m_vx * m_vx + m_vz * m_vz);
			SendMoveIfNeeded(now);
			if (TryRoll(now, m_vx / sp, m_vz / sp)) return;
		}
	}
	SendMoveIfNeeded(now);
}

// 서버 HandleRoll과 같은 계산: 0.25m 단위 직진, 엄폐물(반지름 그대로)에 닿으면 그 앞에서 멈춤
bool Dummy::TryRoll(uint32_t now, float dx, float dz)
{
	float len = sqrtf(dx * dx + dz * dz);
	if (len < 0.5f || m_stamina < g_cfg.staminaRoll) return false;
	dx /= len; dz /= len;
	float dist = g_cfg.rollDistance > 0 ? g_cfg.rollDistance : m_moveSpeed * g_cfg.rollSpeedMult * (float)g_cfg.rollMs / 1000.0f;
	int steps = std::max(1, (int)ceilf(dist / 0.25f));
	float stepLen = dist / (float)steps;
	float cx = m_x, cz = m_z;
	for (int i = 0; i < steps; i++)
	{
		float nx = std::clamp(cx + dx * stepLen, MapConst::MinPos, MapConst::MaxPosX);
		float nz = std::clamp(cz + dz * stepLen, MapConst::MinPos, MapConst::MaxPosZ);
		if (g_map.CircleBlocked(nx, nz, m_radius)) break;
		cx = nx; cz = nz;
	}
	if ((cx - m_x) * (cx - m_x) + (cz - m_z) * (cz - m_z) < 1.0f) return false;     // 벽 바로 앞 → 굴러도 의미 없음

	PacketWriter w(PT_CS_ROLL);
	w.WF(m_x); w.WF(m_z); w.WF(dx); w.WF(dz);
	w.W32(now + (uint32_t)m_clockOffset);    // v12: 보낸 순간의 서버 시각 추정값
	Send(w);
	m_spinning = false;     // v10: 서버는 구르면 기관총 회전을 멈춘다 → 다시 예열
	m_reloading = false;    // v10.2: 구르면 재장전도 끊긴다 → 탄이 0이면 AmmoReady가 다시 시작
	g_stats.rolls++;
	m_rolling = true;
	m_rollStart = now;
	m_rollReadyAt = now + (uint32_t)g_cfg.rollMs + 400;             // v9: 쿨타임 없음 (스태미나), 연속 구르기만 조금 띄움
	m_stamina -= g_cfg.staminaRoll;
	m_staminaUsedAt = now;
	if (m_stamina <= 0.0f) { m_stamina = std::max(m_stamina, -5.0f); m_exhausted = true; }
	m_rollFromX = m_x; m_rollFromZ = m_z;
	m_rollToX = cx; m_rollToZ = cz;
	m_wantAim = ToAim(dx, dz);
	return true;
}

// 구르는 중이면 위치 보간 후 true. 끝나면 도착점에서 이동 패킷을 다시 보내도록 표시
bool Dummy::UpdateRoll(uint32_t now)
{
	if (!m_rolling) return false;
	float k = (float)TimeDiff(now, m_rollStart) / (float)g_cfg.rollMs;
	if (k >= 1.0f)
	{
		m_rolling = false;
		m_x = m_rollToX; m_z = m_rollToZ;
		m_forceMove = true;
		return false;
	}
	k = RollProgress(k);      // v19: 서버·클라와 같은 단계 비율
	m_x = m_rollFromX + (m_rollToX - m_rollFromX) * k;
	m_z = m_rollFromZ + (m_rollToZ - m_rollFromZ) * k;
	return true;
}

// v16 연막: 선분 a→b가 연기 원(반지름 r)을 지나면 true. 끝난 연기는 지운다
bool Dummy::SmokeBlocks(float ax, float az, float bx, float bz, uint32_t now)
{
	bool blocked = false;
	for (size_t i = 0; i < m_smokes.size();)
	{
		const SmokeInfo& s = m_smokes[i];
		if (TimeDiff(now, s.end) >= 0) { m_smokes[i] = m_smokes.back(); m_smokes.pop_back(); continue; }
		i++;
		if (blocked || TimeDiff(now, s.start) < 0) continue;
		float dx = bx - ax, dz = bz - az, len2 = dx * dx + dz * dz;
		float t = len2 > 1e-6f ? ((s.x - ax) * dx + (s.z - az) * dz) / len2 : 0.0f;
		t = t < 0 ? 0 : (t > 1 ? 1 : t);
		float cx = ax + dx * t - s.x, cz = az + dz * t - s.z;
		if (cx * cx + cz * cz < s.r * s.r) blocked = true;
	}
	return blocked;
}

void Dummy::SelectTarget(uint32_t now)
{
	float range = std::min(g_cfg.engageRange, m_weapon.range - 2.0f);
	float r2 = range * range;
	(void)now;

	// v10 (20.8): 한번 잡은 대상은 인식 거리를 벗어날 때까지 유지 (벽 뒤로 가도 바라보며 따라감, 사격은 시야선이 열릴 때만).
	// 대상이 빈사가 되면 다시 고른다: 빈사가 아닌 적이 보이면 그쪽, 없으면 빈사 적을 계속
	bool keepDowned = false;
	if (m_targetId)
	{
		auto it = m_remotes.find(m_targetId);
		if (it != m_remotes.end() && Enemy(it->second.team))
		{
			float dx = it->second.x - m_x, dz = it->second.z - m_z;
			if (dx * dx + dz * dz <= r2)
			{
				if (!it->second.downed) return;
				keepDowned = true;
			}
		}
	}

	// 새 대상: 바라보는 방향 앞 view_cone_deg 안 + 인식 거리 + 벽에 가리지 않음. 빈사 아닌 적 먼저, 가까운 순
	const float half = g_cfg.viewConeDeg * 0.5f;
	struct Cand { float key; uint32_t id; float x, z; };
	Cand best[8];
	int nBest = 0;
	for (const auto& kv : m_remotes)
	{
		const RemotePlayer& p = kv.second;
		if (!Enemy(p.team)) continue;     // 아군은 쏘지 않는다 (18.10), 생존전은 모두 적
		float age = std::min(TimeDiff(now, p.t), REMOTE_EXTRAPOLATE_MAX_MS) / 1000.0f;
		float x = p.x + p.vx * age, z = p.z + p.vz * age;
		float dx = x - m_x, dz = z - m_z;
		float d2 = dx * dx + dz * dz;
		if (d2 > r2) continue;
		if (d2 > 0.25f && AngleDiff(m_aim, ToAim(dx, dz)) > half) continue;
		float key = d2 + (p.downed ? 1.0e7f : 0.0f);
		if (nBest < 8) best[nBest++] = { key, kv.first, x, z };
		else
		{
			int worst = 0;
			for (int i = 1; i < 8; i++) if (best[i].key > best[worst].key) worst = i;
			if (key < best[worst].key) best[worst] = { key, kv.first, x, z };
		}
	}
	std::sort(best, best + nBest, [](const Cand& a, const Cand& b) { return a.key < b.key; });

	int checks = std::min(nBest, MAX_LOS_CHECKS);
	for (int i = 0; i < checks; i++)
	{
		if (keepDowned && best[i].key >= 1.0e7f) return;      // 빈사 아닌 적이 없으면 지금 대상 유지
		if (!g_map.SegmentBlocked(m_x, m_z, best[i].x, best[i].z, true) && !SmokeBlocks(m_x, m_z, best[i].x, best[i].z, now))
		{
			m_targetId = best[i].id;
			return;
		}
	}
	if (!keepDowned) m_targetId = 0;
}

void Dummy::Fire(uint32_t now, float tx, float tz, float tvx, float tvz)
{
	// 조준점: 확률 (1 - 약함)로 리드(탄 도착 시점의 대상 위치 예측), 아니면 현재 위치 (game-spec 17.5)
	float dx = tx - m_x, dz = tz - m_z;
	float flight = sqrtf(dx * dx + dz * dz) / m_weapon.speed;
	float ax = tx, az = tz;
	if (Rand01() >= m_weak) { ax = tx + tvx * flight; az = tz + tvz * flight; }
	dx = ax - m_x; dz = az - m_z;
	float dist = sqrtf(dx * dx + dz * dz);
	if (dist < 0.01f || dist > m_weapon.range) return;
	if (g_map.SegmentBlocked(m_x, m_z, ax, az, true)) return;     // 벽에 막힘: 대상은 유지하고 쏘지 않음 (v10)
	if (SmokeBlocks(m_x, m_z, ax, az, now)) return;               // v16 연막 너머는 보이지 않음

	// 조준 오차 ±aim_error_max_deg × 약함
	float err = (Rand01() * 2.0f - 1.0f) * g_cfg.aimErrorMaxDeg * m_weak * PI_F / 180.0f;
	float ux = dx / dist, uz = dz / dist;
	float c = cosf(err), sn = sinf(err);
	float fx = ux * c - uz * sn, fz = ux * sn + uz * c;
	uint8_t seed = (uint8_t)RandInt(0, 255);

	// ViewTime: 내가 알고 있는 대상 위치에 해당하는 서버 시각 (= 추정 서버 시각 - 편도 지연)
	int oneWay = m_bestRtt < (1 << 29) ? m_bestRtt / 2 : 0;
	uint32_t viewTime = ServerNow(now) - (uint32_t)oneWay - 20;

	m_shotSeq++;
	PacketWriter w(PT_CS_FIRE);
	w.W32(m_shotSeq);
	w.W8(m_weapon.id);
	w.WF(m_x); w.WF(m_z);
	w.WF(fx); w.WF(fz);
	w.W32(viewTime);
	w.W8(seed);
	w.W8(0);           // v15 Slope 0: 더미는 언제나 바닥에 서서 수평으로 쏜다 (game-spec 27.7)
	Send(w);
	g_stats.shots++;
	if (m_weapon.magazine > 0 && m_ammo[AmmoSlot()] > 0 && --m_ammo[AmmoSlot()] == 0) StartReload(now);

	// 연사 간격 × 1.1(서버 토큰 버킷 여유) × (1 + 약함)
	m_nextFire = now + (uint32_t)(m_weapon.intervalMs * 1.1f * (1.0f + m_weak)) + (uint32_t)RandInt(0, 20);

	// 산탄마다 실제 탄 경로로 명중 판정: 탄 도착 시점의 대상 예상 위치 P와 발사 직선의 최근접점 (산탄 각도는 클라와 같은 시드 식)
	float px = tx + tvx * flight, pz = tz + tvz * flight;
	float hitR = m_radius + m_weapon.radius;
	for (int i = 0; i < m_weapon.pellets; i++)
	{
		float pdx = fx, pdz = fz;
		if (m_weapon.spreadDeg > 0)
		{
			float off = (PelletRand(seed, i) - 0.5f) * m_weapon.spreadDeg * PI_F / 180.0f;
			float oc = cosf(off), os = sinf(off);
			pdx = fx * oc - fz * os; pdz = fx * os + fz * oc;
		}
		float sproj = (px - m_x) * pdx + (pz - m_z) * pdz;
		if (sproj <= 0 || sproj > m_weapon.range) continue;
		float cx = m_x + pdx * sproj, cz = m_z + pdz * sproj;
		float ex = px - cx, ez = pz - cz;
		if (ex * ex + ez * ez > hitR * hitR) continue;              // 빗나감 → 보고하지 않음
		if (g_map.SegmentBlocked(m_x, m_z, cx, cz, true)) continue;

		PendingHit h;
		h.due = now + (uint32_t)(sproj / m_weapon.speed * 1000.0f) + 20;
		h.shotSeq = m_shotSeq;
		h.targetId = m_targetId;
		h.hx = cx; h.hz = cz;
		h.pellet = (uint8_t)i;
		m_hits.push_back(h);
	}

	// 특수 무기 내구도 (서버와 같은 규칙: 0이 되면 사라지고 권총으로)
	if (m_equipped == 1 && m_weapon.durability > 0)
	{
		if (m_specialDur > 0) m_specialDur--;
		if (m_specialDur == 0) { m_specialId = 0; m_equipped = 2; m_switchSent = false; EquipFromInventory(); }
	}
}

// 장착 슬롯에 맞춰 현재 무기 설정 (1 특수 무기 / 2 기본 무기)
void Dummy::EquipFromInventory()
{
	const WeaponInfo* w = (m_equipped == 1 && m_specialId != 0) ? FindDef(m_specialId) : FindDef(m_pistolId);
	if (w) { m_weapon = *w; m_haveWeapon = true; }
}

// 에어드랍 특수 무기 획득 (game-spec 17.5). 이동·정지 중이면 true (배회하지 않음)
bool Dummy::LootTick(uint32_t now, float dt)
{
	if (!g_cfg.loot || m_specialId != 0 || m_airdrops.empty()) { if (m_lootId) ResetLoot(); return false; }

	const AirdropInfo* target = nullptr;
	if (m_lootId)
	{
		for (auto& a : m_airdrops) if (a.id == m_lootId) target = &a;
		if (!target || TimeDiff(now, m_lootGiveUpAt) >= 0)
		{
			if (target) m_lootIgnore.push_back(m_lootId);   // 시간 안에 못 감 → 포기
			ResetLoot();
			return false;
		}
	}
	else
	{
		float best = g_cfg.lootRange * g_cfg.lootRange;
		for (auto& a : m_airdrops)
		{
			if (std::find(m_lootIgnore.begin(), m_lootIgnore.end(), a.id) != m_lootIgnore.end()) continue;
			float d2 = (a.x - m_x) * (a.x - m_x) + (a.z - m_z) * (a.z - m_z);
			if (d2 <= best) { best = d2; target = &a; }
		}
		if (!target) return false;
		m_lootId = target->id;
		m_lootStage = 1;
		m_lootGiveUpAt = now + 30000;
	}

	float dx = target->x - m_x, dz = target->z - m_z;
	float d = sqrtf(dx * dx + dz * dz);
	if (m_lootStage == 1)
	{
		if (d > 1.5f)
		{
			// 직선으로 못 가면 그 구역 깃발 거리장을 따라간다 (v9, 에어드랍은 깃발 10~25m 옆)
			int reg = MapConst::RegionOfPos(target->x, target->z);
			MoveToward(now, dt, target->x, target->z, m_hasFlag[reg] ? reg : -1);
			return true;
		}
		// 도착: 멈추고 열기 시간(2초)만큼 정지
		m_vx = m_vz = 0;
		m_forceMove = true;
		m_lootStage = 2;
		m_lootStopAt = now;
		m_lootOpenSent = false;
		return true;
	}

	// m_lootStage == 2: 정지 대기 → CS_OPEN_CONTAINER → SC_CONTAINER_CONTENTS에서 획득 요청
	m_vx = m_vz = 0;
	if (!m_lootOpenSent && TimeDiff(now, m_lootStopAt) >= g_cfg.airdropOpenMs + 300)
	{
		PacketWriter w(PT_CS_OPEN_CONTAINER);
		w.W32(m_lootId);
		Send(w);
		m_lootOpenSent = true;
		m_lootOpenAt = now;
	}
	else if (m_lootOpenSent && TimeDiff(now, m_lootOpenAt) > 2000)
	{
		// 응답 없음(정지 판정 실패 등) → 다시 정지부터
		m_lootStopAt = now;
		m_lootOpenSent = false;
	}
	return true;
}

void Dummy::FlushHits(uint32_t now)
{
	if (m_hits.empty()) return;
	PacketWriter w(PT_CS_HIT_REPORT);
	uint8_t count = 0;
	char items[MAX_HIT_ITEMS * LEN_HIT_ITEM];
	size_t keep = 0;
	for (size_t i = 0; i < m_hits.size(); i++)
	{
		const PendingHit& h = m_hits[i];
		if (TimeDiff(now, h.due) < 0) { m_hits[keep++] = h; continue; }
		if (TimeDiff(now, h.due) > HIT_STALE_MS) continue;
		if (m_remotes.find(h.targetId) == m_remotes.end()) continue;     // 이미 사망/시야 이탈
		if (count >= MAX_HIT_ITEMS) { m_hits[keep++] = h; continue; }
		char* p = items + count * LEN_HIT_ITEM;
		memcpy(p, &h.shotSeq, 4); memcpy(p + 4, &h.pellet, 1); memcpy(p + 5, &h.targetId, 4);
		memcpy(p + 9, &h.hx, 4); memcpy(p + 13, &h.hz, 4);
		count++;
	}
	m_hits.resize(keep);
	if (count == 0) return;

	w.W8(count);
	for (int i = 0; i < count * LEN_HIT_ITEM; i++) w.W8((uint8_t)items[i]);
	Send(w);
	g_stats.hitsReported += count;
}

void Dummy::PickHeading(uint32_t now)
{
	float speed = Rand01() < g_cfg.sprintChance ? SprintSpeed() : Speed();
	for (int tryN = 0; tryN < 8; tryN++)
	{
		float a = Rand01() * 2.0f * PI_F;
		float cx = cosf(a), cz = sinf(a);
		float ax = m_x + cx * 3.0f, az = m_z + cz * 3.0f;
		if (ax < MapConst::MinPos + m_radius || az < MapConst::MinPos + m_radius ||
			ax > MapConst::MaxPosX - m_radius || az > MapConst::MaxPosZ - m_radius) continue;
		if (g_map.CircleBlocked(ax, az, m_radius) || g_map.SegmentBlocked(m_x, m_z, ax, az, false)) continue;
		m_vx = cx * speed;
		m_vz = cz * speed;
		m_wantAim = ToAim(cx, cz);
		m_nextTurn = now + (uint32_t)RandInt(2000, 6000);
		return;
	}
	// 갈 곳이 없으면 잠시 정지 후 재시도
	m_vx = m_vz = 0;
	m_nextTurn = now + 500;
}

// 0.25m 단위로 나눠 이동 (클라 LocalPlayerController와 같은 방식). 막히면 그 앞에서 멈추고 false
bool Dummy::MoveStep(float dt)
{
	float mx = m_vx * dt, mz = m_vz * dt;
	float len = sqrtf(mx * mx + mz * mz);
	if (len <= 0) return true;
	int steps = std::max(1, (int)ceilf(len / 0.25f));
	float sx = mx / steps, sz = mz / steps;
	for (int i = 0; i < steps; i++)
	{
		float nx = m_x + sx, nz = m_z + sz;
		if (nx < MapConst::MinPos + m_radius || nz < MapConst::MinPos + m_radius ||
			nx > MapConst::MaxPosX - m_radius || nz > MapConst::MaxPosZ - m_radius ||
			g_map.CircleBlocked(nx, nz, m_radius))
			return false;
		m_x = nx;
		m_z = nz;
	}
	return true;
}

void Dummy::Wander(uint32_t now, float dt)
{
	if ((m_vx == 0 && m_vz == 0) || TimeDiff(now, m_nextTurn) >= 0)
	{
		PickHeading(now);
		if (m_vx == 0 && m_vz == 0) return;
	}
	if (!MoveStep(dt))
	{
		// 막히면 멈추고 다음 틱에 방향 전환
		m_vx = m_vz = 0;
		m_nextTurn = now;
		m_forceMove = true;
	}
}

// 교전 중 이동: 대상의 옆 방향(1~3초마다 좌우 전환)으로 걷고, 너무 가까우면 뒤로 / 멀면 앞으로 (game-spec 17.5)
void Dummy::CombatMove(uint32_t now, float dt, float dx, float dz, float dist, float range)
{
	if (TimeDiff(now, m_nextStrafeSwitch) >= 0)
	{
		m_strafeSide = Rand01() < 0.5f ? 1.0f : -1.0f;
		m_nextStrafeSwitch = now + (uint32_t)RandInt(1000, 3000);
	}
	float ux = dx / dist, uz = dz / dist;
	float mx = -uz * m_strafeSide, mz = ux * m_strafeSide;
	// v10 (20.8): 더미마다 선호 교전 거리를 다르게 + 가까운 아군에게서 떨어지기 → 한곳에 몰리지 않게
	float prefer = range * (0.4f + 0.45f * fmodf((float)index * 0.618f, 1.0f));
	if (dist < prefer - 4.0f) { mx -= ux * 0.8f; mz -= uz * 0.8f; }
	else if (dist > prefer + 4.0f) { mx += ux * 0.8f; mz += uz * 0.8f; }
	for (const auto& kv : m_remotes)
	{
		const RemotePlayer& q = kv.second;
		if (q.team != m_team || q.downed) continue;
		float ex = m_x - q.x, ez = m_z - q.z, e2 = ex * ex + ez * ez;
		if (e2 >= 36.0f || e2 < 0.0001f) continue;
		float e = sqrtf(e2), wgt = (6.0f - e) / 6.0f * 1.6f;
		mx += ex / e * wgt; mz += ez / e * wgt;
	}
	float ml = sqrtf(mx * mx + mz * mz);
	if (ml < 0.01f) { m_vx = m_vz = 0; return; }
	m_vx = mx / ml * Speed();
	m_vz = mz / ml * Speed();
	if (!MoveStep(dt))
	{
		// 엄폐물에 막힘 → 반대쪽으로
		m_strafeSide = -m_strafeSide;
		m_nextStrafeSwitch = now + (uint32_t)RandInt(1000, 3000);
		m_vx = m_vz = 0;
		m_forceMove = true;
	}
}

void Dummy::SendMoveIfNeeded(uint32_t now)
{
	bool velChanged = fabsf(m_vx - m_lastSentVx) > 0.01f || fabsf(m_vz - m_lastSentVz) > 0.01f;
	bool moving = m_vx != 0 || m_vz != 0;
	bool aimChanged = AngleDiff(m_aim, m_lastSentAim) >= AIM_SEND_DEG;
	int since = TimeDiff(now, m_lastMoveSend);

	bool send = false;
	if ((velChanged || m_forceMove) && since >= MOVE_MIN_MS) send = true;
	else if ((moving || aimChanged) && since >= MOVE_SEND_MS) send = true;
	if (!send) return;

	m_moveSeq++;
	PacketWriter w(PT_CS_MOVE);
	w.WF(m_x); w.WF(m_z); w.WF(m_vx); w.WF(m_vz); w.WF(m_aim);
	w.W16(m_moveSeq);
	w.W32(now + (uint32_t)m_clockOffset);    // v12: 보낸 순간의 서버 시각 추정값
	Send(w);
	m_lastMoveSend = now;
	m_lastSentVx = m_vx;
	m_lastSentVz = m_vz;
	m_lastSentAim = m_aim;
	m_forceMove = false;
}

////////////////////////////////////////////////////////////////////////
// v8 진영전 행동 (game-spec 18.16)
//  - 교전 중이 아니면 점령 가능한 깃발(가까운 3곳 중 무작위)로 가서 capture_range 안에 서 있는다 (v9: F·CS_CAPTURE 없음)
//  - 내 진영 구역이 공격받으면 defend_chance 확률로 그 깃발로 수비
//  - 사망하면 가장 앞쪽(상대 본진에 가까운) 사용 가능 부활 거점 선택
////////////////////////////////////////////////////////////////////////
void Dummy::ResetWarState()
{
	ReleaseCaptureHold();
	m_objRegion = -1;
	m_nextObjPick = 0;
	m_warResult = false;
	for (int i = 0; i < War::REGIONS; i++) { m_capProgress[i] = 0; m_capAtt[i] = 0; m_capFlags[i] = 0; }
}

void Dummy::ReleaseCaptureHold()
{
	m_capHolding = false;
	m_capSpotRegion = -1;
}

void Dummy::PickObjective(uint32_t now)
{
	m_nextObjPick = now + 3000 + (uint32_t)RandInt(0, 2000);
	m_objRegion = -1;
	m_objDefend = false;
	if (!m_terrKnown) return;
	const uint8_t me = m_team;

	// 수비: 공격받는 내 구역 중 가장 가까운 곳 (400m 이내)
	if (Rand01() < g_cfg.defendChance)
	{
		float best = 400.0f * 400.0f;
		for (int r = 0; r < War::REGIONS; r++)
		{
			if (!m_hasFlag[r] || m_terr.owner[r] != me || m_capAtt[r] == 0 || m_capProgress[r] == 0) continue;
			float d2 = (m_flagX[r] - m_x) * (m_flagX[r] - m_x) + (m_flagZ[r] - m_z) * (m_flagZ[r] - m_z);
			if (d2 < best) { best = d2; m_objRegion = r; m_objDefend = true; }
		}
		if (m_objRegion >= 0) return;
	}
	// 공격: 점령 가능 깃발 중 가까운 3곳에서 무작위 (전선에 고르게 퍼지도록)
	struct C { float d2; int r; };
	C c[3]; int n = 0;
	for (int r = 0; r < War::REGIONS; r++)
	{
		if (!m_hasFlag[r] || !m_terr.CapturableBy(me, r, m_conn[me])) continue;
		float d2 = (m_flagX[r] - m_x) * (m_flagX[r] - m_x) + (m_flagZ[r] - m_z) * (m_flagZ[r] - m_z);
		if (n < 3) c[n++] = { d2, r };
		else
		{
			int w = 0;
			for (int i = 1; i < 3; i++) if (c[i].d2 > c[w].d2) w = i;
			if (d2 < c[w].d2) c[w] = { d2, r };
		}
	}
	if (n > 0) m_objRegion = c[RandInt(0, n - 1)].r;
}

// 목표로 이동. 직선이 막혀 있으면 navRegion 깃발의 거리장(Nav.h)을 따라 돌아간다 (v9: 건물·L자 벽에 갇히지 않게).
// 거리장이 없으면 예전처럼 직진하다 막히면 잠시 옆으로
bool Dummy::MoveToward(uint32_t now, float dt, float tx, float tz, int navRegion)
{
	float dx = tx - m_x, dz = tz - m_z;
	float d = sqrtf(dx * dx + dz * dz);
	if (d < 0.01f) return false;
	NavField& nav = NavField::Instance();
	float gx = tx, gz = tz;
	float nfx = 0, nfz = 0;
	if (navRegion >= 0)
	{
		if (m_hasFlag[navRegion]) { nfx = m_flagX[navRegion]; nfz = m_flagZ[navRegion]; }
		else NavField::RegionCenter(navRegion, nfx, nfz);       // 깃발 없는 구역(본진): 가운데로 거리장
	}
	bool useNav = navRegion >= 0 && nav.Ready() && TimeDiff(now, m_detourUntil) >= 0 && !nav.LineWalkable(m_x, m_z, tx, tz) &&
		nav.Waypoint(navRegion, nfx, nfz, m_x, m_z, gx, gz);
	if (TimeDiff(now, m_detourUntil) >= 0)
	{
		float gdx = gx - m_x, gdz = gz - m_z;
		float gd = sqrtf(gdx * gdx + gdz * gdz);
		if (gd < 0.05f) { gdx = dx; gdz = dz; gd = d; }
		float sp = d > 30.0f ? SprintSpeed() : Speed();
		float step = std::min(sp, (useNav ? std::max(gd, 1.0f) : d) / std::max(dt, 0.01f));     // 목표를 지나치지 않게
		m_vx = gdx / gd * step;
		m_vz = gdz / gd * step;
	}
	m_wantAim = ToAim(m_vx, m_vz);
	if (!MoveStep(dt))
	{
		float side = Rand01() < 0.5f ? 1.0f : -1.0f;
		float a = atan2f(m_vz, m_vx) + side * (PI_F * 0.5f + (Rand01() - 0.5f) * 0.8f);
		m_vx = cosf(a) * Speed();
		m_vz = sinf(a) * Speed();
		m_detourUntil = now + (useNav ? 250 : 600 + (uint32_t)RandInt(0, 600));
		m_forceMove = true;
	}
	return true;
}

// v14 생존전 (26.3): 다음 원 밖이면(반지름의 80% 또는 15m 안쪽까지) 원 중심 쪽으로
bool Dummy::ZoneTick(uint32_t now, float dt)
{
	if (!m_zoneActive) return false;
	float dx = m_x - m_zoneNX, dz = m_z - m_zoneNZ;
	float keep = std::max(m_zoneNR * 0.8f, m_zoneNR - 15.0f);
	if (dx * dx + dz * dz <= keep * keep) return false;
	return MoveToward(now, dt, m_zoneNX, m_zoneNZ);
}

void Dummy::BrRelease(uint32_t now, const char* why)
{
	m_brLeaveAt = 0;
	m_brMode = false;
	m_brPlane = m_brFalling = false;
	m_fillTeam = -1;
	SetParty(0, nullptr, false);
	g_net.Close(this, true, now, why);
}

bool Dummy::MoveToPoint(uint32_t now, float dt, float tx, float tz)
{
	NavField& nav = NavField::Instance();
	if (!nav.Ready() || nav.LineWalkable(m_x, m_z, tx, tz)) return MoveToward(now, dt, tx, tz, -1);
	float dx = tx - m_x, dz = tz - m_z;
	if (dx * dx + dz * dz <= (float)((NavField::LOCAL_R - 2) * (NavField::LOCAL_R - 2)))
	{
		NavField::Local& L = m_local;
		float mx = tx - L.tx, mz = tz - L.tz;
		if (L.builtAt == 0 || TimeDiff(now, L.builtAt) > 1000 || mx * mx + mz * mz > 9.0f)
		{
			nav.BuildLocal(tx, tz, L);
			L.builtAt = now | 1;
		}
		float wx, wz;
		if (TimeDiff(now, m_detourUntil) >= 0 && nav.LocalWaypoint(L, m_x, m_z, wx, wz))
		{
			float ex = wx - m_x, ez = wz - m_z;
			float ed = sqrtf(ex * ex + ez * ez);
			// 경유점이 너무 가까우면 같은 방향으로 1m 앞을 목표로 (매 틱 감속 방지)
			if (ed > 0.01f && ed < 1.0f) { wx = m_x + ex / ed; wz = m_z + ez / ed; }
			return MoveToward(now, dt, wx, wz, -1);
		}
	}
	return MoveToward(now, dt, tx, tz, MapConst::RegionOfPos(tx, tz));
}

// 깃발 이동·점령 중이면 true (배회하지 않음). v9: 점령 영역(capture_range) 안에 서 있으면 서버가 참여로 센다
bool Dummy::CaptureTick(uint32_t now, float dt)
{
	if (!g_cfg.capture || !m_terrKnown || m_warResult) { ReleaseCaptureHold(); return false; }

	// 목표가 더 이상 유효하지 않으면 (점령 완료·인접 깨짐·수비 끝) 다시 고른다
	if (m_objRegion >= 0)
	{
		int r = m_objRegion;
		bool valid = m_objDefend ? (m_terr.owner[r] == m_team && (m_capProgress[r] > 0 || m_capHolding))
		                         : m_terr.CapturableBy(m_team, r, m_conn[m_team]);
		if (!valid) { ReleaseCaptureHold(); m_objRegion = -1; m_nextObjPick = now; }
	}
	if (m_objRegion < 0 || (!m_capHolding && TimeDiff(now, m_nextObjPick) >= 0))
	{
		int prev = m_objRegion;
		PickObjective(now);
		if (m_objRegion != prev) ReleaseCaptureHold();
	}
	if (m_objRegion < 0) return false;

	float fx = m_flagX[m_objRegion], fz = m_flagZ[m_objRegion];
	float dx = fx - m_x, dz = fz - m_z;
	float d = sqrtf(dx * dx + dz * dz);
	if (!m_capHolding)
	{
		// 영역 안 무작위 자리(깃발에서 영역 반지름의 60% 안)를 정해 두고 그리로 간다 → 한 점에 몰리지 않게
		float stand = std::max(0.5f, g_cfg.captureRange * 0.6f);
		if (m_capSpotRegion != m_objRegion)
		{
			float a = Rand01() * 2.0f * PI_F, rr = sqrtf(Rand01()) * stand;
			m_capSpotX = fx + cosf(a) * rr;
			m_capSpotZ = fz + sinf(a) * rr;
			// v11: 깃발 자리에 점령 탑(벽)이 서 있다 → 막힌 자리면 다시 뽑고, 끝내 막히면 가까운 빈 자리
			for (int tries = 0; tries < 8 && g_map.CircleBlocked(m_capSpotX, m_capSpotZ, m_radius); tries++)
			{
				a = Rand01() * 2.0f * PI_F; rr = 5.0f + sqrtf(Rand01()) * std::max(0.0f, stand - 5.0f);
				m_capSpotX = fx + cosf(a) * rr;
				m_capSpotZ = fz + sinf(a) * rr;
			}
			if (g_map.CircleBlocked(m_capSpotX, m_capSpotZ, m_radius)) g_map.FindFree(m_capSpotX, m_capSpotZ, m_radius, 15.0f);
			m_capSpotRegion = m_objRegion;
		}
		float sx = m_capSpotX - m_x, sz = m_capSpotZ - m_z;
		if (sx * sx + sz * sz > 0.6f * 0.6f || d > g_cfg.captureRange - 0.5f)
		{
			MoveToward(now, dt, m_capSpotX, m_capSpotZ, m_objRegion);
			return true;
		}
		m_capHolding = true;
		g_stats.captureHolds++;
	}
	// 영역 안: 멈춰서 버틴다 (밀려 나가면 다시 들어간다)
	if (d > g_cfg.captureRange - 0.3f) { m_capHolding = false; return true; }
	if (m_vx != 0 || m_vz != 0) { m_vx = m_vz = 0; m_forceMove = true; }
	return true;
}

void Dummy::ChooseRespawnPoint()
{
	if (net != NetState::Connected) return;
	int best = -1;
	int bestCol = -1;
	for (int i = 0; i < (int)m_spawns.size() && i < 255; i++)
	{
		int r = m_spawns[i].region;
		if (r >= War::REGIONS || m_terr.owner[r] != m_team) continue;
		if (!War::IsBase(r) && (!m_conn[m_team][r] || (m_capFlags[r] & (CAPTURE_FLAG_ISOLATED | CAPTURE_FLAG_SPAWN_BLOCKED)) || m_capAtt[r] > 0)) continue;
		int col = (int)(m_team == War::TEAM_L ? MapConst::RegionCenterX(r) : MapConst::WorldW - MapConst::RegionCenterX(r));     // 상대 본진 쪽일수록 큼 (v11: 거점 x)
		if (col > bestCol || (col == bestCol && Rand01() < 0.5f)) { bestCol = col; best = i; }
	}
	PacketWriter w(PT_CS_RESPAWN_SELECT);
	w.W8(best >= 0 ? (uint8_t)best : SPAWN_POINT_BASE);
	Send(w);
}

std::string Dummy::DebugState() const
{
	char buf[300];
	snprintf(buf, sizeof(buf), "#%d team %d pos (%.1f,%.1f) v (%.1f,%.1f) terr %d flags %d obj %d%s hold %d remotes %zu target %u | leader %u (%.0f,%.0f) st %d revive %u st %.0f",
		index, m_team, m_x, m_z, m_vx, m_vz, m_terrKnown ? 1 : 0, (int)std::count(m_hasFlag, m_hasFlag + War::REGIONS, true),
		m_objRegion, m_objDefend ? "(def)" : "", m_capHolding ? 1 : 0, m_remotes.size(), m_targetId,
		m_partyLeader, m_leaderX, m_leaderZ, (int)m_leaderState, m_reviveTarget, m_stamina);
	return buf;
}

////////////////////////////////////////////////////////////////////////
// v9 스태미나 · 빈사 구하기 · 파티장 따라가기 (game-spec 19.13, 19.17-3/9)
////////////////////////////////////////////////////////////////////////
// 서버와 같은 규칙: 달리면 초당 20 감소, 쓰지 않은 지 0.8초 뒤 초당 25 회복, 0이면 resume까지 걷기
void Dummy::UpdateStamina(uint32_t now, float dt)
{
	float sp = sqrtf(m_vx * m_vx + m_vz * m_vz);
	if (sp > Speed() * 1.05f)
	{
		m_stamina -= g_cfg.staminaSprintPerSec * dt;
		m_staminaUsedAt = now;
		if (m_stamina <= 0.0f) { m_stamina = 0.0f; m_exhausted = true; }
	}
	else if (TimeDiff(now, m_staminaUsedAt) >= g_cfg.staminaRegenDelayMs)
		m_stamina = std::min(g_cfg.staminaMax, m_stamina + g_cfg.staminaRegenPerSec * dt);
	if (m_exhausted && m_stamina >= g_cfg.staminaResume) m_exhausted = false;
	if (m_exhausted && sp > Speed())
	{
		// 지쳤으면 걷기 속도로
		m_vx = m_vx / sp * Speed();
		m_vz = m_vz / sp * Speed();
	}
}

void Dummy::StopReviving()
{
	if (!m_reviveTarget) return;
	if (m_reviveSent && net == NetState::Connected)
	{
		PacketWriter w(PT_CS_REVIVE);
		w.W32(m_reviveTarget);
		w.W8(0);
		Send(w);
	}
	ReleaseRevive(m_reviveTarget, index);
	m_reviveTarget = 0;
	m_reviveSent = false;
}

// 적이 보이지 않을 때: 빈사 아군에게 가서 F 유지(CS_REVIVE). 빈사 1명당 예약한 더미 1명만 간다
bool Dummy::ReviveTick(uint32_t now, float dt)
{
	if (m_reviveTarget)
	{
		auto it = m_remotes.find(m_reviveTarget);
		if (it == m_remotes.end() || !it->second.downed || it->second.team != m_team || TimeDiff(now, m_reviveGiveUpAt) >= 0)
		{
			StopReviving();
			return false;
		}
		const RemotePlayer& t = it->second;
		float dx = t.x - m_x, dz = t.z - m_z;
		float d = sqrtf(dx * dx + dz * dz);
		if (d > 1.4f && !m_reviveSent)
		{
			MoveToPoint(now, dt, t.x, t.z);
			return true;
		}
		if (d > 2.0f) { m_reviveSent = false; MoveToPoint(now, dt, t.x, t.z); return true; }
		if (m_vx != 0 || m_vz != 0) { m_vx = m_vz = 0; m_forceMove = true; }
		m_wantAim = ToAim(dx, dz);
		if (!m_reviveSent)
		{
			SendMoveIfNeeded(now);
			PacketWriter w(PT_CS_REVIVE);
			w.W32(m_reviveTarget);
			w.W8(1);
			Send(w);
			m_reviveSent = true;
			g_stats.reviveStarts++;
		}
		return true;
	}
	// 가장 가까운 빈사 아군 (예약이 비어 있는 사람)
	uint32_t best = 0;
	float bestD = g_cfg.reviveSearchRange * g_cfg.reviveSearchRange;
	for (auto& kv : m_remotes)
	{
		const RemotePlayer& p = kv.second;
		if (!p.downed || p.team != m_team) continue;
		float dx = p.x - m_x, dz = p.z - m_z, d2 = dx * dx + dz * dz;
		if (d2 < bestD) { bestD = d2; best = kv.first; }
	}
	if (!best || !ClaimRevive(best, index, now)) return false;
	g_stats.reviveClaims++;
	ReleaseCaptureHold();
	m_reviveTarget = best;
	m_reviveSent = false;
	m_reviveGiveUpAt = now + 15000 + (uint32_t)g_cfg.reviveMs;
	return true;
}

// 파티원 더미: 파티장이 살아 있으면 followRange 안을 따라다닌다 (교전은 GameTick에서 먼저).
// 파티장이 죽었거나 빈사·위치를 모르면 자유 행동 (false)
bool Dummy::FollowTick(uint32_t now, float dt)
{
	if (m_partyLeader == 0 || m_partyLeader == m_myId) return false;
	float lx = m_leaderX, lz = m_leaderZ;
	auto it = m_remotes.find(m_partyLeader);
	bool known = TimeDiff(now, m_leaderPosAt) < 3000 && m_leaderState == 0;
	if (it != m_remotes.end() && !it->second.downed) { lx = it->second.x; lz = it->second.z; known = true; }
	else if (it != m_remotes.end() && it->second.downed) known = false;
	if (!known) return false;
	float dx = lx - m_x, dz = lz - m_z;
	float d = sqrtf(dx * dx + dz * dz);
	// 파티장 둘레 3~5m의 자기 자리(번호별 각도)로 간다 → 한 점에 몰리지 않게
	float a = (float)(index % 8) * (PI_F * 0.25f);
	float gx = lx + cosf(a) * 4.0f, gz = lz + sinf(a) * 4.0f;
	if (g_map.CircleBlocked(gx, gz, m_radius)) { gx = lx; gz = lz; }
	float gdx = gx - m_x, gdz = gz - m_z;
	float gd = sqrtf(gdx * gdx + gdz * gdz);
	// v10 (20.8): 파티장 follow_range(60m) 안에서는 자유 행동, 벗어나면 그 60% 안으로 돌아올 때까지 따라간다
	if (d > g_cfg.followRange) m_followBack = true;
	if (m_followBack && (d < g_cfg.followRange * 0.6f || gd < 2.5f)) m_followBack = false;
	if (m_followBack)
	{
		ReleaseCaptureHold();
		MoveToPoint(now, dt, gx, gz);
		return true;
	}
	return false;
}

////////////////////////////////////////////////////////////////////////
// v10 탄창 · 예열 · 진열대 · 회전 보간 (game-spec 20.8)
////////////////////////////////////////////////////////////////////////
void Dummy::RefillAmmo()
{
	const WeaponInfo* s = m_specialId ? FindDef(m_specialId) : nullptr;
	const WeaponInfo* b = FindDef(m_pistolId);
	m_ammo[0] = s ? s->magazine : 0;
	m_ammo[1] = b ? b->magazine : 0;
	m_reloading = false;
}

void Dummy::StartReload(uint32_t now)
{
	if (m_weapon.magazine == 0 || m_reloading) return;
	SetSpin(false, now);
	PacketWriter w(PT_CS_RELOAD);
	w.W8(m_weapon.id);
	Send(w);
	m_reloading = true;
	m_reloadUntil = now + m_weapon.reloadMs + 80;
}

void Dummy::SetSpin(bool on, uint32_t now)
{
	if (m_spinning == on) return;
	if (on && m_weapon.spinUpMs == 0) return;
	m_spinning = on;
	if (on) m_spinStart = now;
	PacketWriter w(PT_CS_SPIN);
	w.W8(on ? 1 : 0);
	Send(w);
}

// 쏠 수 있으면 true. 재장전 중·탄 없음(→ 재장전 시작)·예열 중(→ 예열 시작)이면 false
bool Dummy::AmmoReady(uint32_t now)
{
	if (m_reloading)
	{
		if (TimeDiff(now, m_reloadUntil) < 0) return false;
		m_reloading = false;
		m_ammo[AmmoSlot()] = m_weapon.magazine;
	}
	if (m_weapon.magazine > 0 && m_ammo[AmmoSlot()] == 0) { StartReload(now); return false; }
	if (m_weapon.spinUpMs > 0)
	{
		if (!m_spinning) { SetSpin(true, now); return false; }
		if (TimeDiff(now, m_spinStart) < (int)m_weapon.spinUpMs + 40) return false;
	}
	return true;
}

// 본진에서 태어나면 진열대에서 특수 무기 하나를 무작위로 가져간다 (20.3)
void Dummy::RackTick(uint32_t now)
{
	if (!m_rackAt || TimeDiff(now, m_rackAt) < 0 || m_defCount == 0) return;     // 무기표를 받기 전이면 기다린다
	m_rackAt = 0;
	if (m_specialId != 0 || m_downed) return;
	if (MapConst::RegionOfPos(m_x, m_z) != War::BasePoint(m_team)) return;
	uint8_t ids[MAX_DEFS];
	int n = 0;
	for (int i = 0; i < m_defCount && n < MAX_DEFS; i++) if (m_defs[i].slot == 1 && m_defs[i].kind == 0) ids[n++] = m_defs[i].id;     // v13: 유탄발사기는 고르지 않는다 (아군 폭발 피해)
	if (n == 0) return;
	PacketWriter w(PT_CS_TAKE_RACK);
	w.W8(ids[RandInt(0, n - 1)]);
	Send(w);
}

// 바라보는 방향 보간: 임계 감쇠 스프링(천천히 시작해 빨라졌다가 멈춤, 등속 아님).
// 정착 시간 = 평소 0.15~0.4초, 대상 없이 맞았을 때 공격 방향 0.2~0.5초 (약함 0 → 1)
void Dummy::UpdateFacing(uint32_t now, float dt)
{
	float want = m_wantAim;
	bool hit = m_targetId == 0 && TimeDiff(now, m_hitLookUntil) < 0;
	if (hit) want = m_hitLookAim;
	else if (m_targetId == 0 && (m_vx != 0 || m_vz != 0)) want = m_wantAim = ToAim(m_vx, m_vz);     // 대상이 없으면 가는 방향
	float settle = (hit ? 0.2f + 0.3f * m_weak : 0.15f + 0.25f * m_weak);
	float wn = 5.8f / settle;
	int steps = std::max(1, (int)ceilf(dt / 0.01f));
	float h = dt / (float)steps;
	for (int i = 0; i < steps; i++)
	{
		float d = fmodf(want - m_aim + 540.0f, 360.0f) - 180.0f;
		m_aimVel += (wn * wn * d - 2.0f * wn * m_aimVel) * h;
		m_aim += m_aimVel * h;
	}
	m_aim = fmodf(m_aim + 720.0f, 360.0f);
}
