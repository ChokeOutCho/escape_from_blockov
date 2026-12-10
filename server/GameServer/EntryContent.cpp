#include "EntryContent.h"

EntryContent::EntryContent(const GameConfig& cfg, const std::vector<BattleContent*>& rooms)
	: NetLib_Content(cfg.entryTickMs), m_cfg(cfg), m_rooms(rooms), m_rng((unsigned)timeGetTime())
{
}

void EntryContent::OnBegin()
{
	m_lastCheck = GetServerTimeMs();
	GameLog("[entry] begin (rooms %d)", (int)m_rooms.size());
}

void EntryContent::OnEnter(unsigned long long sessionHandle, void* completionKey)
{
	m_waiting[sessionHandle] = { GetServerTimeMs(), false };
	m_waitingCount = (long)m_waiting.size();
}

void EntryContent::OnLeave(unsigned long long sessionHandle)
{
	// 방으로 이동 (Move_Content를 호출한 이 Content의 스레드에서 실행됨)
	m_waiting.erase(sessionHandle);
	m_waitingCount = (long)m_waiting.size();
}

void EntryContent::OnRelease(unsigned long long sessionHandle, SESSION_LEAVE_CODE code, unsigned long IP, unsigned short port)
{
	LobbyRemove(sessionHandle, GetServerTimeMs(), false);
	unsigned long long hub = sessionHandle;
	if (BattleContent::s_dummyHub.compare_exchange_strong(hub, 0)) GameLog("[entry] dummy hub 0x%llx left", sessionHandle);
	m_waiting.erase(sessionHandle);
	m_waitingCount = (long)m_waiting.size();
}

void EntryContent::OnRecv(unsigned long long sessionHandle, char* payload, int payloadLen)
{
	auto it = m_waiting.find(sessionHandle);
	if (it == m_waiting.end() || it->second.closing) return;
	uint32_t now = GetServerTimeMs();

	PayloadReader r(payload, payloadLen);
	uint16_t type = r.U16();
	it->second.lastRecv = now;

	if (type == PT_CS_HEARTBEAT && payloadLen == LEN_CS_HEARTBEAT) return;
	if (type == PT_CS_PING && payloadLen == LEN_CS_PING)
	{
		Packet* pkt = Packet::NetAlloc();
		W16(pkt, PT_SC_PONG);
		W32(pkt, r.U32());
		W32(pkt, GetServerTimeMs());
		m_server->SendPacketFastWithoutIOCount(sessionHandle, pkt);
		return;
	}
	// v9 타이틀 패킷 (19.11)
	int lobbyLen = -1;
	switch (type)
	{
	case PT_CS_TEAM_COUNT_REQ: lobbyLen = LEN_CS_TEAM_COUNT_REQ; break;
	case PT_CS_LOBBY_CREATE: lobbyLen = LEN_CS_LOBBY_CREATE; break;
	case PT_CS_LOBBY_JOIN: lobbyLen = LEN_CS_LOBBY_JOIN; break;
	case PT_CS_LOBBY_KICK: lobbyLen = LEN_CS_LOBBY_KICK; break;
	case PT_CS_LOBBY_BOT: lobbyLen = LEN_CS_LOBBY_BOT; break;
	case PT_CS_LOBBY_START: lobbyLen = LEN_CS_LOBBY_START; break;
	case PT_CS_LOBBY_LEAVE: lobbyLen = LEN_CS_LOBBY_LEAVE; break;
	default: break;
	}
	// v14 더미 허브 (26.1): 더미 프로세스의 요청 창구. 생존전 방이 빈자리를 채울 더미를 여기로 요청한다
	if (type == PT_CS_DUMMY_HUB && payloadLen == LEN_CS_DUMMY_HUB)
	{
		uint8_t token[DUMMY_TOKEN_LEN], want[DUMMY_TOKEN_LEN] = {};
		for (int i = 0; i < DUMMY_TOKEN_LEN; i++) token[i] = r.U8();
		const std::string& t = m_cfg.dummyToken;
		for (size_t i = 0; i < t.size() && i < (size_t)DUMMY_TOKEN_LEN; i++) want[i] = (uint8_t)t[i];
		if (t.empty() || memcmp(want, token, DUMMY_TOKEN_LEN) != 0) { Reject(sessionHandle, ENTER_BAD_TOKEN, now); return; }
		it->second.titled = true;       // 하트비트 타임아웃
		BattleContent::s_dummyHub.store(sessionHandle);
		GameLog("[entry] dummy hub 0x%llx registered", sessionHandle);
		return;
	}
	if (lobbyLen >= 0 && payloadLen == lobbyLen)
	{
		it->second.titled = true;
		HandleLobby(sessionHandle, it->second, type, r, now);
		return;
	}

	if (type != PT_CS_ENTER_GAME || payloadLen != LEN_CS_ENTER_GAME)
	{
		Packet* pkt = Packet::NetAlloc();
		W16(pkt, PT_SC_KICK);
		W8(pkt, KICK_INVALID_PACKET);
		m_server->SendPacketFastWithoutIOCount(sessionHandle, pkt);
		it->second.closing = true;
		m_pending.push_back({ sessionHandle, now + 300 });
		return;
	}

	uint32_t version = r.U32();
	char16_t rawName[NAME_LEN];
	r.Name(rawName, NAME_LEN);
	uint8_t team = r.U8() ? 1 : 0;
	uint8_t partyMode = r.U8();
	char partyCode[PARTY_CODE_LEN];
	for (int i = 0; i < PARTY_CODE_LEN; i++) partyCode[i] = (char)r.U8();
	uint8_t token[DUMMY_TOKEN_LEN];
	bool hasToken = false;
	for (int i = 0; i < DUMMY_TOKEN_LEN; i++) { token[i] = r.U8(); if (token[i]) hasToken = true; }
	uint8_t gameMode = r.U8() == GAME_MODE_BR ? GAME_MODE_BR : GAME_MODE_WAR;     // v14
	uint8_t squad = r.U8();     // v14: 5단계(스쿼드) 전까지 무시
	(void)squad;

	if (version != GAME_PROTOCOL_VERSION)
	{
		Reject(sessionHandle, ENTER_VERSION_MISMATCH, now);
		return;
	}
	LobbyRemove(sessionHandle, now, false);     // 로비에 있었으면 나가고 솔로로

	// 더미 식별 (18.10): 토큰이 0이면 사람, 0이 아닌데 설정과 다르면 거부
	bool isDummy = false;
	if (hasToken)
	{
		uint8_t want[DUMMY_TOKEN_LEN] = {};
		const std::string& t = m_cfg.dummyToken;
		for (size_t i = 0; i < t.size() && i < (size_t)DUMMY_TOKEN_LEN; i++) want[i] = (uint8_t)t[i];
		if (t.empty() || memcmp(want, token, DUMMY_TOKEN_LEN) != 0)
		{
			Reject(sessionHandle, ENTER_BAD_TOKEN, now);
			return;
		}
		isDummy = true;
	}
	// v9: 사람은 파티를 타이틀 로비에서만 만든다 → 사람의 PartyMode는 무시(솔로).
	//     더미는 더미끼리 파티(만들기·코드 참가)와 로비 봇 자리 참가에 쓴다 (19.13, 19.17-6)
	if (!isDummy) partyMode = PARTY_MODE_SOLO;
	if (gameMode == GAME_MODE_BR) { partyMode = PARTY_MODE_SOLO; team = 0; }     // v14 생존전 솔로 (스쿼드는 5단계)

	// 파티 참가: 파티의 방·진영으로 (18.9)
	PartyDirectory& dir = PartyDirectory::Instance();
	uint32_t partyId = 0;
	int partyRoom = -1;
	if (partyMode == PARTY_MODE_JOIN)
	{
		uint8_t partyTeam = 0;
		PartyDirectory::Result pr = dir.ReserveJoin(partyCode, m_cfg.partyMax, partyRoom, partyTeam, partyId, false, isDummy);
		if (pr != PartyDirectory::OK)
		{
			Reject(sessionHandle, pr == PartyDirectory::FULL ? ENTER_PARTY_FULL : ENTER_PARTY_NOT_FOUND, now);
			return;
		}
		team = partyTeam;
	}

	BattleContent::ReserveResult rr = BattleContent::RESERVE_ROOM_FULL;
	BattleContent* room = ReserveRoom(team, isDummy, partyRoom, gameMode, rr);
	if (room == nullptr)
	{
		if (partyId) dir.CancelReserve(partyId, now);
		Reject(sessionHandle, rr == BattleContent::RESERVE_TEAM_LOCKED ? ENTER_TEAM_LOCKED : (rr == BattleContent::RESERVE_MATCH_RUNNING ? ENTER_MATCH_RUNNING : ENTER_SERVER_FULL), now);
		return;
	}
	if (partyMode == PARTY_MODE_CREATE)
	{
		char code[PartyDirectory::CODE_LEN];
		partyId = dir.Create(room->RoomNo(), team, code);     // 만든 사람 자리 1개 예약
	}

	GamePlayer* player = new GamePlayer(sessionHandle);
	NormalizeName(rawName, player->name, m_rng);
	player->team = team;
	player->isDummy = isDummy;
	player->pendingPartyId = partyId;
	player->gameMode = gameMode;

	if (!m_server->Move_Content(room, sessionHandle, player))
	{
		// 세션이 이미 끊김
		room->Unreserve(team, isDummy);
		if (partyId) dir.CancelReserve(partyId, now);
		delete player;
	}
}

BattleContent* EntryContent::ReserveRoom(uint8_t team, bool isDummy, int onlyRoom, uint8_t gameMode, BattleContent::ReserveResult& outResult)
{
	// 채우기 우선: 방 번호 순으로 첫 번째 여유 방 (파티 참가는 그 파티의 방만). v14: 모드가 같은 방만
	outResult = BattleContent::RESERVE_ROOM_FULL;
	for (BattleContent* room : m_rooms)
	{
		if (onlyRoom >= 0 && room->RoomNo() != onlyRoom) continue;
		if (room->IsBR() != (gameMode == GAME_MODE_BR)) continue;
		BattleContent::ReserveResult res = room->TryReserve(team, isDummy);
		if (res == BattleContent::RESERVE_OK) { outResult = res; return room; }
		if (res == BattleContent::RESERVE_TEAM_LOCKED || res == BattleContent::RESERVE_MATCH_RUNNING) outResult = res;
	}
	return nullptr;
}

void EntryContent::Reject(unsigned long long h, uint8_t result, uint32_t now)
{
	// Result != 0 이면 나머지 필드는 0 (고정 크기 유지)
	Packet* pkt = Packet::NetAlloc();
	W16(pkt, PT_SC_ENTER_GAME);
	W8(pkt, result);
	for (int i = 0; i < LEN_SC_ENTER_GAME - 3; i++) W8(pkt, 0);
	m_server->SendPacketFastWithoutIOCount(h, pkt);

	auto it = m_waiting.find(h);
	if (it != m_waiting.end()) it->second.closing = true;
	m_pending.push_back({ h, now + 1000 });
	GameLog("[entry] reject session 0x%llx result %d", h, result);
}

void EntryContent::KickTimeout(unsigned long long h, uint32_t now)
{
	Packet* pkt = Packet::NetAlloc();
	W16(pkt, PT_SC_KICK);
	W8(pkt, KICK_TIMEOUT);
	m_server->SendPacketFastWithoutIOCount(h, pkt);
	m_pending.push_back({ h, now + 300 });
}

void EntryContent::OnUpdate(float deltaTime)
{
	uint32_t now = GetServerTimeMs();

	if (TimeDiff(now, m_lastCheck) >= 500)
	{
		m_lastCheck = now;
		std::vector<unsigned long long> timeouts;
		for (auto& kv : m_waiting)
		{
			if (kv.second.closing) continue;
			bool late = kv.second.titled ? TimeDiff(now, kv.second.lastRecv) > m_cfg.heartbeatTimeoutMs
			                             : TimeDiff(now, kv.second.enterTime) > m_cfg.enterTimeoutMs;
			if (late) timeouts.push_back(kv.first);
		}
		for (unsigned long long h : timeouts)
		{
			LobbyRemove(h, now, false);
			auto w = m_waiting.find(h);
			if (w != m_waiting.end()) w->second.closing = true;
			KickTimeout(h, now);
		}
	}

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
}

void EntryContent::NormalizeName(const char16_t* in, char16_t* out, std::mt19937& rng)
{
	char16_t tmp[NAME_LEN];
	int n = 0;
	for (int i = 0; i < NAME_LEN; i++)
	{
		char16_t c = in[i];
		if (c == 0) break;
		if (c < 0x20 || c == 0x7F || (c >= 0x80 && c < 0xA0)) continue;   // 제어문자 제거
		tmp[n++] = c;
	}
	auto isSpace = [](char16_t c) { return c == u' ' || c == u'\t' || c == 0x3000 || c == 0x00A0; };
	int b = 0, e = n;
	while (b < e && isSpace(tmp[b])) b++;
	while (e > b && isSpace(tmp[e - 1])) e--;
	// 잘린 서로게이트 쌍 제거
	if (e > b && tmp[e - 1] >= 0xD800 && tmp[e - 1] <= 0xDBFF) e--;

	for (int i = 0; i < NAME_LEN; i++) out[i] = 0;
	if (e <= b)
	{
		int num = std::uniform_int_distribution<int>(0, 9999)(rng);
		char buf[16];
		snprintf(buf, sizeof(buf), "Guest%04d", num);
		for (int i = 0; buf[i] && i < NAME_LEN; i++) out[i] = (char16_t)buf[i];
		return;
	}
	for (int i = b; i < e; i++) out[i - b] = tmp[i];
}

////////////////////////////////////////////////////////////////////////
// v9 타이틀: 진영 인원 · 파티 로비 (game-spec 19.11, 19.17-6/7)
////////////////////////////////////////////////////////////////////////
void EntryContent::SendTeamCount(unsigned long long h)
{
	// 원자적이거나 정확할 필요 없음 (19.11): 방 0의 진영 예약 수(사람 + 더미)
	BattleContent* room = nullptr;
	for (BattleContent* r0 : m_rooms) if (!r0->IsBR()) { room = r0; break; }     // 진영전 방 (v14: 생존전 방 제외)
	Packet* pkt = Packet::NetAlloc();
	W16(pkt, PT_SC_TEAM_COUNT);
	W16(pkt, (uint16_t)std::max(0, room ? room->TeamReserved(0) : 0));
	W16(pkt, (uint16_t)std::max(0, room ? room->TeamReserved(1) : 0));
	m_server->SendPacketFastWithoutIOCount(h, pkt);
}

void EntryContent::SendLobbyResult(unsigned long long h, uint8_t code)
{
	Packet* pkt = Packet::NetAlloc();
	W16(pkt, PT_SC_LOBBY_RESULT);
	W8(pkt, code);
	m_server->SendPacketFastWithoutIOCount(h, pkt);
}

void EntryContent::SendLobbyInfo(const Lobby& lb)
{
	for (int me = 0; me < LOBBY_SLOTS; me++)
	{
		if (lb.slots[me].kind != 1) continue;
		Packet* pkt = Packet::NetAlloc();
		W16(pkt, PT_SC_LOBBY_INFO);
		for (int i = 0; i < PARTY_CODE_LEN; i++) W8(pkt, (uint8_t)lb.code[i]);
		W8(pkt, (uint8_t)lb.leader);
		W8(pkt, (uint8_t)me);
		for (int i = 0; i < LOBBY_SLOTS; i++)
		{
			W8(pkt, lb.slots[i].kind);
			WName(pkt, lb.slots[i].name, NAME_LEN);
		}
		m_server->SendPacketFastWithoutIOCount(lb.slots[me].handle, pkt);
	}
}

void EntryContent::HandleLobby(unsigned long long h, Waiting& w, uint16_t type, PayloadReader& r, uint32_t now)
{
	PartyDirectory& dir = PartyDirectory::Instance();
	switch (type)
	{
	case PT_CS_TEAM_COUNT_REQ:
		SendTeamCount(h);
		return;
	case PT_CS_LOBBY_CREATE:
	case PT_CS_LOBBY_JOIN:
	{
		uint32_t version = r.U32();
		char16_t rawName[NAME_LEN];
		r.Name(rawName, NAME_LEN);
		char code[PARTY_CODE_LEN] = {};
		if (type == PT_CS_LOBBY_JOIN) for (int i = 0; i < PARTY_CODE_LEN; i++) code[i] = (char)r.U8();
		if (version != GAME_PROTOCOL_VERSION) { SendLobbyResult(h, LOBBY_RES_VERSION); return; }
		LobbyRemove(h, now, false);
		Lobby* lb = nullptr;
		int slot = 0;
		if (type == PT_CS_LOBBY_CREATE)
		{
			char newCode[PARTY_CODE_LEN];
			uint32_t pid = dir.CreateLobby(newCode);
			Lobby& n = m_lobbies[pid];
			n.partyId = pid;
			memcpy(n.code, newCode, PARTY_CODE_LEN);
			n.leader = 0;
			lb = &n;
		}
		else
		{
			int room = -1;
			uint8_t team = 0;
			uint32_t pid = 0;
			PartyDirectory::Result pr = dir.ReserveJoin(code, std::min(m_cfg.partyMax, LOBBY_SLOTS), room, team, pid, true, false);
			if (pr != PartyDirectory::OK)
			{
				SendLobbyResult(h, pr == PartyDirectory::FULL ? LOBBY_RES_FULL : (pr == PartyDirectory::STARTED ? LOBBY_RES_STARTED : LOBBY_RES_NOT_FOUND));
				return;
			}
			auto it = m_lobbies.find(pid);
			if (it == m_lobbies.end()) { dir.CancelReserve(pid, now); SendLobbyResult(h, LOBBY_RES_NOT_FOUND); return; }
			lb = &it->second;
			slot = -1;
			for (int i = 0; i < LOBBY_SLOTS; i++) if (lb->slots[i].kind == 0) { slot = i; break; }
			if (slot < 0) { dir.CancelReserve(pid, now); SendLobbyResult(h, LOBBY_RES_FULL); return; }
		}
		LobbySlot& s = lb->slots[slot];
		s.kind = 1;
		s.handle = h;
		NormalizeName(rawName, s.name, m_rng);
		w.lobby = lb->partyId;
		SendLobbyResult(h, LOBBY_RES_OK);
		SendLobbyInfo(*lb);
		return;
	}
	default:
		break;
	}

	// 이하 로비 안에서만
	auto it = m_lobbies.find(w.lobby);
	if (w.lobby == 0 || it == m_lobbies.end()) { SendLobbyResult(h, LOBBY_RES_NOT_FOUND); return; }
	Lobby& lb = it->second;
	int me = -1;
	for (int i = 0; i < LOBBY_SLOTS; i++) if (lb.slots[i].kind == 1 && lb.slots[i].handle == h) me = i;
	if (me < 0) return;
	bool leader = me == lb.leader;

	switch (type)
	{
	case PT_CS_LOBBY_LEAVE:
		LobbyRemove(h, now, false);
		return;
	case PT_CS_LOBBY_KICK:
	{
		int slot = r.U8();
		if (!leader || slot < 0 || slot >= LOBBY_SLOTS || slot == me) { SendLobbyResult(h, LOBBY_RES_NO_PERMISSION); return; }
		if (lb.slots[slot].kind == 1) LobbyRemove(lb.slots[slot].handle, now, true);
		else if (lb.slots[slot].kind == 2)
		{
			lb.slots[slot] = LobbySlot();
			dir.CancelReserve(lb.partyId, now);
			SendLobbyInfo(lb);
		}
		return;
	}
	case PT_CS_LOBBY_BOT:
	{
		int slot = r.U8();
		uint8_t add = r.U8();
		if (!leader || slot < 0 || slot >= LOBBY_SLOTS) { SendLobbyResult(h, LOBBY_RES_NO_PERMISSION); return; }
		LobbySlot& s = lb.slots[slot];
		if (add && s.kind == 0)
		{
			if (!dir.LobbyAddSeat(lb.partyId, std::min(m_cfg.partyMax, LOBBY_SLOTS))) { SendLobbyResult(h, LOBBY_RES_FULL); return; }
			s = LobbySlot();
			s.kind = 2;
			const char* bot = "Bot";
			for (int i = 0; bot[i]; i++) s.name[i] = (char16_t)bot[i];
		}
		else if (!add && s.kind == 2)
		{
			s = LobbySlot();
			dir.CancelReserve(lb.partyId, now);
		}
		SendLobbyInfo(lb);
		return;
	}
	case PT_CS_LOBBY_START:
	{
		uint8_t team = r.U8() ? 1 : 0;
		if (!leader) { SendLobbyResult(h, LOBBY_RES_NO_PERMISSION); return; }
		LobbyStart(lb, team, now);
		return;
	}
	default:
		return;
	}
}

// 로비에서 h를 뺀다 (나가기·내보내기·끊김·솔로 입장). 파티장이면 다음 사람이 파티장, 사람이 없으면 로비 해산
void EntryContent::LobbyRemove(unsigned long long h, uint32_t now, bool kicked)
{
	auto w = m_waiting.find(h);
	if (w == m_waiting.end() || w->second.lobby == 0) return;
	uint32_t pid = w->second.lobby;
	w->second.lobby = 0;
	auto it = m_lobbies.find(pid);
	if (it == m_lobbies.end()) return;
	Lobby& lb = it->second;
	PartyDirectory& dir = PartyDirectory::Instance();
	int me = -1;
	for (int i = 0; i < LOBBY_SLOTS; i++) if (lb.slots[i].kind == 1 && lb.slots[i].handle == h) me = i;
	if (me < 0) return;
	lb.slots[me] = LobbySlot();
	dir.CancelReserve(pid, now);
	if (kicked) SendLobbyResult(h, LOBBY_RES_KICKED);
	int humans = 0, next = -1;
	for (int i = 0; i < LOBBY_SLOTS; i++) if (lb.slots[i].kind == 1) { humans++; if (next < 0) next = i; }
	if (humans == 0)
	{
		// 해산: 남은 봇 자리 반납 → 코드는 party_code_ttl_ms 뒤 만료
		for (int i = 0; i < LOBBY_SLOTS; i++) if (lb.slots[i].kind == 2) dir.CancelReserve(pid, now);
		m_lobbies.erase(it);
		return;
	}
	if (me == lb.leader) lb.leader = next;
	SendLobbyInfo(lb);
}

// 파티장 시작 (19.17-7): 고른 진영에 사람 전원 자리가 있어야 한다(없으면 거부). 사람은 바로 입장, 봇은 더미 프로세스에 요청
void EntryContent::LobbyStart(Lobby& lb, uint8_t team, uint32_t now)
{
	PartyDirectory& dir = PartyDirectory::Instance();
	unsigned long long leaderH = lb.slots[lb.leader].handle;
	BattleContent* room = nullptr;
	for (BattleContent* r0 : m_rooms) if (!r0->IsBR()) { room = r0; break; }     // 진영전 방 (v14: 생존전 방 제외)
	if (!room) { SendLobbyResult(leaderH, LOBBY_RES_TEAM_FULL); return; }
	std::vector<int> humans;
	int bots = 0;
	humans.push_back(lb.leader);        // 파티장이 먼저 들어가야 방 안 파티의 파티장이 된다
	for (int i = 0; i < LOBBY_SLOTS; i++)
	{
		if (lb.slots[i].kind == 1 && i != lb.leader) humans.push_back(i);
		else if (lb.slots[i].kind == 2) bots++;
	}
	// 봇까지 진영 최대 인원 안에 드는지 (대략, 원자적일 필요 없음)
	if (room->TeamReserved(team) + (int)humans.size() + bots > m_cfg.teamHardMax) { SendLobbyResult(leaderH, LOBBY_RES_TEAM_FULL); return; }
	std::vector<int> reserved;
	for (int i : humans)
	{
		if (room->TryReserve(team, false) != BattleContent::RESERVE_OK)
		{
			for (size_t k = 0; k < reserved.size(); k++) room->Unreserve(team, false);
			SendLobbyResult(leaderH, LOBBY_RES_TEAM_FULL);
			return;
		}
		reserved.push_back(i);
	}

	Lobby copy = lb;            // Move_Content가 OnLeave를 부르며 m_waiting을 바꾸므로 복사본으로 진행
	m_lobbies.erase(copy.partyId);
	dir.StartLobby(copy.partyId, room->RoomNo(), team, bots, now, 30000);
	GameLog("[entry] lobby %.6s start team %s, humans %d, bots %d", copy.code, team ? "R" : "L", (int)humans.size(), bots);
	for (int i : humans)
	{
		unsigned long long h = copy.slots[i].handle;
		auto w = m_waiting.find(h);
		if (w != m_waiting.end()) w->second.lobby = 0;
		GamePlayer* player = new GamePlayer(h);
		memcpy(player->name, copy.slots[i].name, sizeof(player->name));
		player->team = team;
		player->isDummy = false;
		player->pendingPartyId = copy.partyId;
		if (!m_server->Move_Content(room, h, player))
		{
			room->Unreserve(team, false);
			dir.CancelReserve(copy.partyId, now);
			delete player;
		}
	}
	// 봇: 더미 프로세스의 연결 하나로 요청 → 더미 프로세스가 새 더미를 이 파티 코드·진영으로 접속시킨다 (19.17-6)
	if (bots > 0)
	{
		unsigned long long ctl = room->DummyController();
		if (ctl)
		{
			Packet* pkt = Packet::Alloc();
			W16(pkt, PT_SC_DUMMY_REQUEST);
			for (int i = 0; i < PARTY_CODE_LEN; i++) W8(pkt, (uint8_t)copy.code[i]);
			W8(pkt, team);
			W8(pkt, (uint8_t)bots);
			m_server->SendPacket(ctl, pkt);
			Packet::Free(pkt);
		}
		else GameLog("[entry] lobby %.6s: no dummy process connected, %d bot seats will expire", copy.code, bots);
	}
}
