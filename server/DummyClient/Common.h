#pragma once
////////////////////////////////////////////////////////////////////////
// 더미 클라이언트 공용: 전역 설정/상태, 통계, 패킷 작성·읽기 도우미
////////////////////////////////////////////////////////////////////////
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <winsock2.h>
#include <ws2tcpip.h>
#include <mswsock.h>
#include <windows.h>
#include <timeapi.h>
#include <atomic>
#include <cstdint>
#include <cstring>
#include <string>
#include <vector>

#include "DummyConfig.h"
#include "../GameServer/GameProtocol.h"
#include "../GameServer/ObstacleMap.h"
#include "../GameServer/Territory.h"

// NetLib 와이어 헤더: | Code(0x77) | Len(2) | RandKey(0) | CheckSum(0) | Payload |
const uint8_t NET_HEADER_CODE = 0x77;
const int NET_HEADER_SIZE = 5;
const int NET_MAX_PAYLOAD = 512;

inline uint32_t NowMs() { return timeGetTime(); }
inline int32_t TimeDiff(uint32_t a, uint32_t b) { return (int32_t)(a - b); }

////////////////////////////////////////////////////////////////////////
// 통계 (모든 스레드에서 원자적으로 누적, 대시보드가 1초마다 차분)
////////////////////////////////////////////////////////////////////////
struct Stats
{
	std::atomic<long long> sendBytes{ 0 }, recvBytes{ 0 }, sendPkts{ 0 }, recvPkts{ 0 };
	std::atomic<long long> connectOk{ 0 }, connectFail{ 0 }, disconnects{ 0 }, unexpectedDisconnects{ 0 };
	std::atomic<long long> enterOk{ 0 }, enterFull{ 0 }, enterOther{ 0 }, enterTimeout{ 0 };
	std::atomic<long long> corrections{ 0 };
	std::atomic<long long> kicks[5]{};          // [1]타임아웃 [2]잘못된 패킷 [3]치트 의심 [4]서버 종료
	std::atomic<long long> shots{ 0 }, hitsReported{ 0 }, hitsConfirmed{ 0 }, deaths{ 0 }, kills{ 0 }, rolls{ 0 }, specialPickups{ 0 };
	std::atomic<long long> rackTakes{ 0 }, ammoCorrections{ 0 };     // v10: 진열대 무기 획득, 서버 탄 보정(SC_AMMO)
	std::atomic<long long> captureHolds{ 0 }, respawns{ 0 }, teamLocked{ 0 }, fillReleased{ 0 };    // v8
	std::atomic<long long> downs{ 0 }, revives{ 0 }, quits{ 0 }, botsAdded{ 0 }, reviveClaims{ 0 }, reviveStarts{ 0 };                   // v9
	std::atomic<long long> brRequested{ 0 }, brEntered{ 0 }, brWins{ 0 }, brOut{ 0 };     // v14 생존전 (26장)
	std::atomic<long long> rttSum{ 0 }, rttCount{ 0 };
	std::atomic<int> rttMax{ 0 };

	void AddRtt(int ms)
	{
		rttSum += ms;
		rttCount++;
		int m = rttMax.load();
		while (ms > m && !rttMax.compare_exchange_weak(m, ms)) {}
	}
};

extern Stats g_stats;
extern DummyConfig g_cfg;
extern ObstacleMap g_map;
extern std::atomic<int> g_targetCount;      // 목표 인원 (앞 번호부터 활성)
extern std::atomic<bool> g_fireEnabled;
extern std::atomic<bool> g_reconnectMode;   // true: 사망 시 재접속, false: 퇴장
extern std::atomic<int> g_connectTokens;    // 초당 접속 수 제한용 토큰
extern std::atomic<uint32_t> g_serverMapHash;  // SC_ENTER_GAME의 서버 맵 해시 (대시보드에서 더미 맵과 비교)
extern std::atomic<int> g_teamTotal[2];        // v8 SC_TEAM_COUNT: 서버 진영 총인원 (사람 + 더미, -1 = 모름)
extern std::atomic<uint32_t> g_teamCountAt;    // 마지막 SC_TEAM_COUNT 수신 시각 (로컬 ms, 0 = 없음)

// v9 로비 봇 요청 (SC_DUMMY_REQUEST, game-spec 19.17-6): 받은 더미가 쌓고 메인 스레드가 처리
struct BotRequest { char code[PARTY_CODE_LEN]; uint8_t team; uint8_t count; };
void PushBotRequest(const BotRequest& r);
bool PopBotRequest(BotRequest& out);
// v14 생존전 빈자리 요청 (SC_BR_FILL_REQUEST, game-spec 26.1): 허브 연결이 받아 쌓고 메인 스레드(FillControl)가 처리
struct BrFillRequest { uint8_t room; uint8_t count; };
void PushBrFillRequest(const BrFillRequest& r);
bool PopBrFillRequest(BrFillRequest& out);
// v9 빈사 아군 구하기 예약 (19.17-9): 빈사 1명당 더미 1명. 성공하면 true (이미 내가 예약했으면 true)
bool ClaimRevive(uint32_t downedId, int dummyIndex, uint32_t now);
void ReleaseRevive(uint32_t downedId, int dummyIndex);

inline bool TakeConnectToken()
{
	if (g_connectTokens.fetch_sub(1) > 0) return true;
	g_connectTokens.fetch_add(1);
	return false;
}

////////////////////////////////////////////////////////////////////////
// 패킷 작성 (헤더 포함, 리틀 엔디안). 512B 넘으면 무시(작성 오류 방지)
////////////////////////////////////////////////////////////////////////
class PacketWriter
{
public:
	explicit PacketWriter(uint16_t type) { W16(type); }

	void W8(uint8_t v) { Put(&v, 1); }
	void W16(uint16_t v) { Put(&v, 2); }
	void W32(uint32_t v) { Put(&v, 4); }
	void WF(float v) { Put(&v, 4); }
	void WName(const std::string& ascii)
	{
		for (int i = 0; i < NAME_LEN; i++)
			W16(i < (int)ascii.size() ? (uint16_t)(unsigned char)ascii[i] : 0);
	}
	void WName16(const std::u16string& name)
	{
		for (int i = 0; i < NAME_LEN; i++)
			W16(i < (int)name.size() ? (uint16_t)name[i] : 0);
	}

	// 헤더를 채운 뒤 전체 바이트 반환
	const char* Data()
	{
		m_buf[0] = (char)NET_HEADER_CODE;
		uint16_t len = (uint16_t)m_len;
		memcpy(m_buf + 1, &len, 2);
		m_buf[3] = 0;
		m_buf[4] = 0;
		return m_buf;
	}
	int Size() const { return NET_HEADER_SIZE + m_len; }
	bool Ok() const { return !m_overflow; }

private:
	void Put(const void* p, int n)
	{
		if (m_len + n > NET_MAX_PAYLOAD) { m_overflow = true; return; }
		memcpy(m_buf + NET_HEADER_SIZE + m_len, p, n);
		m_len += n;
	}
	char m_buf[NET_HEADER_SIZE + NET_MAX_PAYLOAD];
	int m_len = 0;
	bool m_overflow = false;
};

////////////////////////////////////////////////////////////////////////
// 페이로드 읽기 (범위 밖이면 0 반환 + Ok() false)
////////////////////////////////////////////////////////////////////////
class PacketReader
{
public:
	PacketReader(const uint8_t* p, int len) : m_p(p), m_len(len) {}
	uint8_t U8() { uint8_t v = 0; Get(&v, 1); return v; }
	uint16_t U16() { uint16_t v = 0; Get(&v, 2); return v; }
	uint32_t U32() { uint32_t v = 0; Get(&v, 4); return v; }
	float F() { float v = 0; Get(&v, 4); return v; }
	void Skip(int n) { if (m_pos + n > m_len) { m_ok = false; m_pos = m_len; } else m_pos += n; }
	int Remain() const { return m_len - m_pos; }
	bool Ok() const { return m_ok; }

private:
	void Get(void* out, int n)
	{
		if (m_pos + n > m_len) { m_ok = false; m_pos = m_len; return; }
		memcpy(out, m_p + m_pos, n);
		m_pos += n;
	}
	const uint8_t* m_p;
	int m_len;
	int m_pos = 0;
	bool m_ok = true;
};

////////////////////////////////////////////////////////////////////////
// UTF-8 <-> UTF-16 (닉네임 목록 파일은 UTF-8, 프로토콜 이름은 UTF-16)
////////////////////////////////////////////////////////////////////////
inline std::u16string Utf8ToU16(const std::string& s)
{
	std::u16string out;
	for (size_t i = 0; i < s.size();)
	{
		unsigned char c = (unsigned char)s[i];
		uint32_t cp; int n;
		if (c < 0x80) { cp = c; n = 1; }
		else if ((c >> 5) == 6) { cp = c & 0x1F; n = 2; }
		else if ((c >> 4) == 14) { cp = c & 0x0F; n = 3; }
		else if ((c >> 3) == 30) { cp = c & 0x07; n = 4; }
		else { i++; continue; }
		if (i + n > s.size()) break;
		for (int k = 1; k < n; k++) cp = (cp << 6) | ((unsigned char)s[i + k] & 0x3F);
		i += n;
		if (cp >= 0x10000) { cp -= 0x10000; out += (char16_t)(0xD800 + (cp >> 10)); out += (char16_t)(0xDC00 + (cp & 0x3FF)); }
		else out += (char16_t)cp;
	}
	return out;
}

inline std::string U16ToUtf8(const std::u16string& s)
{
	std::string out;
	for (size_t i = 0; i < s.size(); i++)
	{
		uint32_t cp = s[i];
		if (cp >= 0xD800 && cp < 0xDC00 && i + 1 < s.size()) { cp = 0x10000 + ((cp - 0xD800) << 10) + (s[i + 1] - 0xDC00); i++; }
		if (cp < 0x80) out += (char)cp;
		else if (cp < 0x800) { out += (char)(0xC0 | (cp >> 6)); out += (char)(0x80 | (cp & 0x3F)); }
		else if (cp < 0x10000) { out += (char)(0xE0 | (cp >> 12)); out += (char)(0x80 | ((cp >> 6) & 0x3F)); out += (char)(0x80 | (cp & 0x3F)); }
		else { out += (char)(0xF0 | (cp >> 18)); out += (char)(0x80 | ((cp >> 12) & 0x3F)); out += (char)(0x80 | ((cp >> 6) & 0x3F)); out += (char)(0x80 | (cp & 0x3F)); }
	}
	return out;
}

// 닉네임 목록 (dummy_names.txt, main에서 로드 후 섞음). 비어 있으면 name_prefix + 번호
extern std::vector<std::u16string> g_names;

// 산탄 i의 [0,1) 난수: 클라 GameSession.PelletRand와 같은 식 (game-spec 5.3)
inline float PelletRand(uint8_t seed, int i)
{
	uint32_t h = (uint32_t)(seed + 1) * 73856093u ^ (uint32_t)(i + 1) * 19349663u;
	h ^= h >> 13; h *= 0x5bd1e995u; h ^= h >> 15;
	return (float)(h & 0xFFFF) / 65536.0f;
}
