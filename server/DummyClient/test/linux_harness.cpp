////////////////////////////////////////////////////////////////////////
// [테스트 전용] 리눅스에서 Dummy 로직(Dummy.cpp)만 돌려 보는 하네스.
//  - Windows IOCP Network 대신 단일 스레드 poll() 소켓, EventLog는 stdout
//  - fill 조절기는 Windows main과 같은 Fill.cpp (FillHost로 더미 벡터를 넘김)
// 빌드: g++ -std=c++20 -O1 -I test/shim test/linux_harness.cpp Dummy.cpp Nav.cpp Fill.cpp ../GameServer/ObstacleMap.cpp -o /tmp/dummy_harness
// 실행: /tmp/dummy_harness <port> <seconds> <fill|fixed:N> [cap] [token] [map] [fill_max]
////////////////////////////////////////////////////////////////////////
#include "../Common.h"
#include "../Dummy.h"
#include "../Nav.h"
#include "../Fill.h"
#include "../Network.h"
#include "../EventLog.h"
#include <sys/socket.h>
#include <netinet/in.h>
#include <netinet/tcp.h>
#include <arpa/inet.h>
#include <poll.h>
#include <unistd.h>
#include <fcntl.h>
#include <chrono>
#include <thread>
#include <cstdarg>

Stats g_stats;
DummyConfig g_cfg;
ObstacleMap g_map;
std::atomic<int> g_targetCount{ 0 };
std::atomic<bool> g_fireEnabled{ true };
std::atomic<bool> g_reconnectMode{ true };
std::atomic<int> g_connectTokens{ 1000 };
std::atomic<uint32_t> g_serverMapHash{ 0 };
std::atomic<int> g_teamTotal[2]{ {-1}, {-1} };
std::atomic<uint32_t> g_teamCountAt{ 0 };
std::vector<std::u16string> g_names;
EventLog g_eventLog;
Network g_net;

uint32_t RealNow() { using namespace std::chrono; return (uint32_t)duration_cast<milliseconds>(steady_clock::now().time_since_epoch()).count(); }

// EventLog stub
bool EventLog::Open(const std::string&) { return true; }
void EventLog::Close() {}
void EventLog::Write(const char* type, const char* fmt, ...) { va_list a; va_start(a, fmt); printf("[%s] ", type); vprintf(fmt, a); printf("\n"); va_end(a); }
void EventLog::WriteNoWait(const char* type, const char* msg) { printf("[%s] %s\n", type, msg); }
void EventLog::Flush() {}
std::string EventLog::ErrorText(int err) { return std::to_string(err); }

// Network stub: 블로킹 connect 후 논블로킹, 메인 루프가 poll
static int g_port = 10505;
bool Network::Start(int, const std::string&, int, std::string&) { return true; }
void Network::Stop() {}
bool Network::Connect(Dummy* d, uint32_t now)
{
	int s = socket(AF_INET, SOCK_STREAM, 0);
	sockaddr_in a{}; a.sin_family = AF_INET; a.sin_port = htons(g_port); a.sin_addr.s_addr = htonl(0x7f000001);
	if (::connect(s, (sockaddr*)&a, sizeof(a)) != 0) { ::close(s); return false; }
	int one = 1; setsockopt(s, IPPROTO_TCP, TCP_NODELAY, &one, sizeof(one));
	fcntl(s, F_SETFL, O_NONBLOCK);
	d->sock = (SOCKET)s;
	d->net = NetState::Connected;
	d->recvLen = 0;
	d->closeIntended = false;
	d->connectedAt = now;
	g_stats.connectOk++;
	d->OnConnected(now);
	return true;
}
void Network::Send(Dummy* d, const char* data, int len)
{
	if (d->net != NetState::Connected) return;
	ssize_t w = ::send((int)d->sock, data, len, MSG_NOSIGNAL);
	if (w == len) { g_stats.sendPkts++; g_stats.sendBytes += len; }
}
void Network::Close(Dummy* d, bool intended, uint32_t now, const char* reason, int)
{
	if (d->net == NetState::Idle) return;
	if (!d->closeReason) d->closeReason = reason;
	::close((int)d->sock);
	d->sock = INVALID_SOCKET;
	d->net = NetState::Idle;
	g_stats.disconnects++;
	d->OnClosed(now, intended);
	d->closeReason = nullptr;
}
// 메인 루프에서: 수신 처리
static void Pump(Dummy* d, uint32_t now)
{
	if (d->net != NetState::Connected) return;
	for (;;)
	{
		ssize_t r = ::recv((int)d->sock, d->recvBuf + d->recvLen, Dummy::RECV_BUF - d->recvLen, 0);
		if (r == 0) { g_net.Close(d, false, now, "server closed"); return; }
		if (r < 0) break;
		d->recvLen += (int)r;
		int off = 0;
		while (d->recvLen - off >= 5)
		{
			int len = (uint8_t)d->recvBuf[off + 1] | ((uint8_t)d->recvBuf[off + 2] << 8);
			if (d->recvLen - off < 5 + len) break;
			d->lastRecvAt = now;
			d->OnPacket((const uint8_t*)d->recvBuf + off + 5, len, now);
			if (d->net != NetState::Connected) return;
			off += 5 + len;
		}
		memmove(d->recvBuf, d->recvBuf + off, d->recvLen - off);
		d->recvLen -= off;
	}
}

// fill 조절기는 Windows main과 같은 Fill.cpp를 쓴다
struct HarnessFillHost : FillHost
{
	std::vector<Dummy*>* ds = nullptr;
	int Allocated() override { return (int)ds->size(); }
	Dummy* At(int i) override { return (*ds)[i]; }
	bool Grow() override { Dummy* d = new Dummy(); d->Init((int)ds->size()); ds->push_back(d); return true; }
};

int main(int argc, char** argv)
{
	g_port = argc > 1 ? atoi(argv[1]) : 10505;
	int secs = argc > 2 ? atoi(argv[2]) : 20;
	std::string mode = argc > 3 ? argv[3] : "fixed:4";
	g_cfg.teamCapacity = argc > 4 ? atoi(argv[4]) : 3;
	g_cfg.dummyToken = argc > 5 ? argv[5] : "";
	std::string map = argc > 6 ? argv[6] : "";
	if (argc > 7) g_cfg.fillMax = atoi(argv[7]);
	g_cfg.fillMode = mode == "fill";
	int count = g_cfg.fillMode ? std::min(g_cfg.fillMax + 8, 2 * (g_cfg.teamCapacity + 4)) : atoi(mode.c_str() + 6);
	if (!map.empty()) { std::string err; g_map.LoadBmp(map.c_str(), err); }
	NavField::Instance().Init(g_map, 0.5f);
	g_targetCount = g_cfg.fillMode ? 0 : count;
	std::vector<Dummy*> ds;
	for (int i = 0; i < count; i++) { Dummy* d = new Dummy(); d->Init(i); ds.push_back(d); }
	HarnessFillHost host;
	host.ds = &ds;
	uint32_t start = RealNow(), lastFill = 0, lastPrint = 0;
	// 갇힘 측정 (v9): 10초마다 위치를 기록해, 살아서 점령·교전 중이 아닌데 30초 동안 3m 안에 머문 더미 수
	std::vector<std::vector<std::pair<float, float>>> trail(count);
	uint32_t lastTrail = 0;
	while (TimeDiff(RealNow(), start) < secs * 1000)
	{
		uint32_t now = RealNow();
		for (Dummy* d : ds) { Pump(d, now); d->Tick(now); }
		if (g_cfg.fillMode && TimeDiff(now, lastFill) >= 1000) { lastFill = now; FillControl(host, now); }
		if (TimeDiff(now, lastTrail) >= 10000)
		{
			lastTrail = now;
			int stuck = 0, alive = 0;
			if (trail.size() < ds.size()) trail.resize(ds.size());
			for (int i = 0; i < (int)ds.size(); i++)
			{
				Dummy* d = ds[i];
				bool ok = d->Net() == NetState::Connected && d->Game() == GameState::InGame && !d->CaptureHolding() && !d->InCombat();
				if (!ok) { trail[i].clear(); continue; }
				alive++;
				trail[i].push_back({ d->PosX(), d->PosZ() });
				if (trail[i].size() > 4) trail[i].erase(trail[i].begin());
				if (trail[i].size() == 4)
				{
					float mx = 0;
					for (auto& p : trail[i]) mx = std::max(mx, hypotf(p.first - trail[i][0].first, p.second - trail[i][0].second));
					if (mx < 3.0f) { stuck++; printf("   STUCK #%d at (%.1f, %.1f)\n", i, d->PosX(), d->PosZ()); }
				}
			}
			printf("[stuck] %d / %d moving dummies stayed within 3m for 30s\n", stuck, alive);
		}
		if (TimeDiff(now, lastPrint) >= 2000)
		{
			lastPrint = now;
			int in = 0, dead = 0, mine[2] = {};
			for (Dummy* d : ds) { if (d->Net() == NetState::Connected) { if (d->Game() == GameState::InGame) in++; if (d->Game() == GameState::Dead) dead++; mine[d->Team()]++; } }
			printf("[%2us] ingame %d dead %d | server L %d R %d | mine L %d R %d | captureHolds %lld respawns %lld kills %lld shots %lld hits %lld corr %lld kicks %lld/%lld locked %lld released %lld\n",
				(unsigned)(TimeDiff(now, start) / 1000), in, dead, g_teamTotal[0].load(), g_teamTotal[1].load(), mine[0], mine[1],
				(long long)g_stats.captureHolds, (long long)g_stats.respawns, (long long)g_stats.kills, (long long)g_stats.shots,
				(long long)g_stats.hitsConfirmed, (long long)g_stats.corrections, (long long)g_stats.kicks[2], (long long)g_stats.kicks[3],
				(long long)g_stats.teamLocked, (long long)g_stats.fillReleased);
			printf("      v10: rack %lld ammoCorr %lld\n", (long long)g_stats.rackTakes.load(), (long long)g_stats.ammoCorrections.load());
			printf("      v14: br requested %lld entered %lld wins %lld out %lld\n", (long long)g_stats.brRequested.load(), (long long)g_stats.brEntered.load(), (long long)g_stats.brWins.load(), (long long)g_stats.brOut.load());
			printf("      v9: party %d bots %d | downs %lld claims %lld starts %lld revives %lld quits %lld botsAdded %lld\n", g_fillParty, g_botCount,
				(long long)g_stats.downs, (long long)g_stats.reviveClaims, (long long)g_stats.reviveStarts, (long long)g_stats.revives, (long long)g_stats.quits, (long long)g_stats.botsAdded);
#ifdef HARNESS_DEBUG
			for (Dummy* d : ds) if (d->Net() == NetState::Connected && d->BotAdded())
				printf("   %s\n", d->DebugState().c_str());
#endif
			fflush(stdout);
		}
		std::this_thread::sleep_for(std::chrono::milliseconds(20));
	}
	return 0;
}
