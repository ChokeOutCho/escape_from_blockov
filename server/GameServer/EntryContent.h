#pragma once
////////////////////////////////////////////////////////////////////////
// 입장 대기 Content (game-spec 7.1, 10.2)
//  - 접속 직후 여기로 이동. 아무 패킷도 없이 10초가 지나면 끊는다(타이틀 패킷을 보낸 세션은 하트비트 타임아웃).
//  - 솔로: PT_CS_ENTER_GAME → 버전·이름 검증 → 더미 토큰·파티 코드 → 방·진영 예약 → GamePlayer 생성 → Move_Content(room)
//  - v9 타이틀 (19.11): 진영 인원 조회, 파티 로비(만들기·참가·내보내기·봇 추가·시작). 로비는 이 Content 스레드만 만진다
////////////////////////////////////////////////////////////////////////
#include <random>
#include <unordered_map>
#include <vector>
#include "NetLibBridge.h"
#include "GameConfig.h"
#include "BattleContent.h"

class EntryContent : public NetLib_Content
{
public:
	EntryContent(const GameConfig& cfg, const std::vector<BattleContent*>& rooms);

	void OnBegin() override;
	void OnUpdate(float deltaTime) override;
	void OnRecv(unsigned long long sessionHandle, char* payload, int payloadLen) override;
	void OnEnter(unsigned long long sessionHandle, void* completionKey) override;
	void OnLeave(unsigned long long sessionHandle) override;
	void OnRelease(unsigned long long sessionHandle, SESSION_LEAVE_CODE code, unsigned long IP, unsigned short port) override;

	int WaitingCount() const { return (int)m_waitingCount; }

	// 이름 정규화: 제어문자 제거, 양끝 공백 제거, 비면 Guest#### (game-spec 0장 닉네임 규칙)
	static void NormalizeName(const char16_t* in, char16_t* out, std::mt19937& rng);

private:
	struct Waiting
	{
		uint32_t enterTime;
		bool closing;       // 거절 응답 후 끊기 대기
		bool titled = false;            // 타이틀 패킷을 보냄 → 입장 타임아웃 대신 하트비트 타임아웃
		uint32_t lastRecv = 0;
		uint32_t lobby = 0;             // 들어가 있는 로비(파티 id), 0 = 없음
	};
	struct LobbySlot
	{
		uint8_t kind = 0;               // 0 빈칸, 1 사람, 2 봇
		unsigned long long handle = 0;
		char16_t name[NAME_LEN] = {};
	};
	struct Lobby
	{
		uint32_t partyId = 0;
		char code[PARTY_CODE_LEN] = {};
		LobbySlot slots[LOBBY_SLOTS];
		int leader = 0;
	};
	struct PendingDisconnect { unsigned long long handle; uint32_t at; };

	void Reject(unsigned long long h, uint8_t result, uint32_t now);
	void KickTimeout(unsigned long long h, uint32_t now);
	BattleContent* ReserveRoom(uint8_t team, bool isDummy, int onlyRoom, uint8_t gameMode, BattleContent::ReserveResult& outResult);
	// v9 타이틀 로비
	void HandleLobby(unsigned long long h, Waiting& w, uint16_t type, PayloadReader& r, uint32_t now);
	void LobbyRemove(unsigned long long h, uint32_t now, bool kicked);
	void LobbyStart(Lobby& lb, uint8_t team, uint32_t now);
	void SendLobbyInfo(const Lobby& lb);
	void SendLobbyResult(unsigned long long h, uint8_t code);
	void SendTeamCount(unsigned long long h);

	const GameConfig& m_cfg;
	std::vector<BattleContent*> m_rooms;
	std::unordered_map<unsigned long long, Waiting> m_waiting;
	std::unordered_map<uint32_t, Lobby> m_lobbies;
	std::vector<PendingDisconnect> m_pending;
	std::mt19937 m_rng;
	volatile long m_waitingCount = 0;
	uint32_t m_lastCheck = 0;
};
