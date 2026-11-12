#pragma once
////////////////////////////////////////////////////////////////////////
// 파티 디렉터리 (game-spec 18.9, 18.13). 서버 전역, EntryContent와 BattleContent가 함께 쓴다 → mutex
//  - 코드 → (방, 진영, 파티 id), 파티 인원 + 입장 예약 수
//  - 자리 얻기(Create/ReserveJoin/ReserveInRoom)는 인원 + 예약 < 정원일 때만 → 동시에 와도 정원을 넘지 않는다
//  - 멤버 목록·파티장은 방(BattleContent)이 가진다
////////////////////////////////////////////////////////////////////////
#include <cstdint>
#include <cstring>
#include <mutex>
#include <random>
#include <string>
#include <unordered_map>
#include <algorithm>

class PartyDirectory
{
public:
	static const int CODE_LEN = 6;
	enum Result { OK = 0, NOT_FOUND = 1, FULL = 2, STARTED = 3 };

	static PartyDirectory& Instance() { static PartyDirectory d; return d; }

	// 새 파티. 만든 사람 자리 1개를 예약한 상태로 돌려준다
	uint32_t Create(int room, uint8_t team, char outCode[CODE_LEN])
	{
		std::lock_guard<std::mutex> g(m_lock);
		std::string code;
		do code = RandomCode(); while (m_byCode.count(code));
		uint32_t id = m_nextId++;
		if (m_nextId == 0) m_nextId = 1;
		Entry e{ id, room, team, 0, 1, 0, code, false, 0, 0 };
		m_byCode[code] = id;
		m_byId[id] = e;
		memcpy(outCode, code.data(), CODE_LEN);
		return id;
	}

	// v9 타이틀 로비 파티 (19.11): 방·진영은 시작할 때 정한다. 만든 사람 자리 1개 예약
	uint32_t CreateLobby(char outCode[CODE_LEN])
	{
		uint32_t id = Create(-1, 255, outCode);
		std::lock_guard<std::mutex> g(m_lock);
		m_byId[id].lobby = true;
		return id;
	}

	// 코드로 참가 자리 예약
	//  - lobbyJoin(타이틀 로비 참가): 로비 단계 파티만. 이미 시작했으면 STARTED
	//  - 게임 입장 참가(CS_ENTER_GAME PartyMode 2): 사람은 불가(파티는 로비에서만), 더미는 봇 자리 → 일반 자리 순
	Result ReserveJoin(const char code[CODE_LEN], int maxMembers, int& outRoom, uint8_t& outTeam, uint32_t& outId, bool lobbyJoin = false, bool isDummy = true)
	{
		std::lock_guard<std::mutex> g(m_lock);
		std::string c = Normalize(code);
		auto it = m_byCode.find(c);
		if (it == m_byCode.end()) return NOT_FOUND;
		Entry& e = m_byId[it->second];
		if (lobbyJoin && !e.lobby) return STARTED;
		if (!lobbyJoin && (e.lobby || !isDummy)) return NOT_FOUND;
		outRoom = e.room; outTeam = e.team; outId = e.id;
		if (!lobbyJoin && e.botSeats > 0) { e.botSeats--; return OK; }      // 로비에서 잡아 둔 봇 자리 (이미 reserved에 포함)
		if (e.members + e.reserved >= maxMembers) return FULL;
		e.reserved++;
		return OK;
	}

	// 로비 봇 자리 추가 (reserved++)
	bool LobbyAddSeat(uint32_t id, int maxMembers)
	{
		std::lock_guard<std::mutex> g(m_lock);
		auto it = m_byId.find(id);
		if (it == m_byId.end() || !it->second.lobby) return false;
		if (it->second.members + it->second.reserved >= maxMembers) return false;
		it->second.reserved++;
		return true;
	}

	// 로비 시작: 방·진영 확정, 봇 자리는 botDeadline까지 더미가 채우지 않으면 반납
	void StartLobby(uint32_t id, int room, uint8_t team, int bots, uint32_t now, int botWaitMs)
	{
		std::lock_guard<std::mutex> g(m_lock);
		auto it = m_byId.find(id);
		if (it == m_byId.end()) return;
		Entry& e = it->second;
		e.lobby = false;
		e.room = room;
		e.team = team;
		e.botSeats = bots;
		e.botDeadline = now + (uint32_t)botWaitMs;
	}

	// 같은 방 안 초대 수락 자리 예약
	Result ReserveInRoom(uint32_t id, int maxMembers)
	{
		std::lock_guard<std::mutex> g(m_lock);
		auto it = m_byId.find(id);
		if (it == m_byId.end()) return NOT_FOUND;
		if (it->second.members + it->second.reserved >= maxMembers) return FULL;
		it->second.reserved++;
		return OK;
	}

	void Confirm(uint32_t id)
	{
		std::lock_guard<std::mutex> g(m_lock);
		auto it = m_byId.find(id);
		if (it == m_byId.end()) return;
		if (it->second.reserved > 0) it->second.reserved--;
		it->second.members++;
	}

	void CancelReserve(uint32_t id, uint32_t now)
	{
		std::lock_guard<std::mutex> g(m_lock);
		auto it = m_byId.find(id);
		if (it == m_byId.end()) return;
		if (it->second.reserved > 0) it->second.reserved--;
		if (it->second.members == 0 && it->second.reserved == 0) it->second.emptySince = now;
	}

	void Leave(uint32_t id, uint32_t now)
	{
		std::lock_guard<std::mutex> g(m_lock);
		auto it = m_byId.find(id);
		if (it == m_byId.end()) return;
		if (it->second.members > 0) it->second.members--;
		if (it->second.members == 0 && it->second.reserved == 0) it->second.emptySince = now;
	}

	// 파티원·예약이 0명이 된 지 ttl이 지난 코드 제거
	void Expire(uint32_t now, int ttlMs)
	{
		std::lock_guard<std::mutex> g(m_lock);
		for (auto it = m_byId.begin(); it != m_byId.end();)
		{
			Entry& e = it->second;
			if (e.botSeats > 0 && (int32_t)(now - e.botDeadline) >= 0)
			{
				// 더미가 오지 않은 봇 자리 반납
				e.reserved = std::max(0, e.reserved - e.botSeats);
				e.botSeats = 0;
				if (e.members == 0 && e.reserved == 0) e.emptySince = now;
			}
			if (e.members == 0 && e.reserved == 0 && (int32_t)(now - e.emptySince) >= ttlMs)
			{
				m_byCode.erase(e.code);
				it = m_byId.erase(it);
			}
			else ++it;
		}
	}

	bool Code(uint32_t id, char outCode[CODE_LEN])
	{
		std::lock_guard<std::mutex> g(m_lock);
		auto it = m_byId.find(id);
		if (it == m_byId.end()) { memset(outCode, 0, CODE_LEN); return false; }
		memcpy(outCode, it->second.code.data(), CODE_LEN);
		return true;
	}

	int Count()
	{
		std::lock_guard<std::mutex> g(m_lock);
		return (int)m_byId.size();
	}

	// 0 O 1 I L 제외 31자
	static const char* Alphabet() { return "ABCDEFGHJKMNPQRSTUVWXYZ23456789"; }

private:
	struct Entry
	{
		uint32_t id;
		int room;
		uint8_t team;
		int members;
		int reserved;
		uint32_t emptySince;
		std::string code;
		bool lobby = false;         // v9 타이틀 로비 단계 (시작 전)
		int botSeats = 0;           // 시작 때 잡아 둔, 아직 더미가 오지 않은 봇 자리
		uint32_t botDeadline = 0;
	};

	PartyDirectory() : m_rng(std::random_device{}()) {}

	std::string RandomCode()
	{
		const char* a = Alphabet();
		std::uniform_int_distribution<int> d(0, 30);
		std::string s(CODE_LEN, 'A');
		for (int i = 0; i < CODE_LEN; i++) s[i] = a[d(m_rng)];
		return s;
	}
	// 소문자 → 대문자 (입력 편의)
	static std::string Normalize(const char code[CODE_LEN])
	{
		std::string s(code, CODE_LEN);
		for (char& c : s) if (c >= 'a' && c <= 'z') c = (char)(c - 'a' + 'A');
		return s;
	}

	std::mutex m_lock;
	std::unordered_map<std::string, uint32_t> m_byCode;
	std::unordered_map<uint32_t, Entry> m_byId;
	uint32_t m_nextId = 1;
	std::mt19937 m_rng;
};
