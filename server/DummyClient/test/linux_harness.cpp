////////////////////////////////////////////////////////////////////////
// [테스트 전용] 리눅스에서 Dummy 로직(Dummy.cpp)만 돌려 보는 하네스.
//  - Windows IOCP Network 대신 단일 스레드 poll() 소켓, EventLog는 stdout
//  - fill 조절기는 main.cpp의 FillControl과 같은 규칙을 축약해 둔다 (main.cpp는 Windows 콘솔 의존)
// 빌드: g++ -std=c++20 -O1 -I test/shim test/linux_harness.cpp Dummy.cpp ../GameServer/ObstacleMap.cpp -o /tmp/dummy_harness
// 실행: /tmp/dummy_harness <port> <seconds> <fill|fixed:N> [cap] [token] [map]
////////////////////////////////////////////////////////////////////////
#include "../Common.h"
#include "../Dummy.h"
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

// main.cpp FillControl 축약판 (같은 규칙)
static uint32_t s_cool[2] = { 0, 0 };
static void Fill(std::vector<Dummy*>& ds, uint32_t now)
{
	int pending[2] = {}, live[2] = {}, releasing[2] = {}, mine[2] = {};
	std::vector<Dummy*> idle, dead[2];
	for (Dummy* d : ds)
	{
		int t = d->FillTeam();
		if (t < 0) { if (d->Net() == NetState::Idle) idle.push_back(d); continue; }
		mine[t]++;
		if (d->ReleasePending()) releasing[t]++;
		else if (d->Net() == NetState::Connected && d->Game() == GameState::Dead) { live[t]++; dead[t].push_back(d); }
		else if (d->Net() == NetState::Connected && d->Game() == GameState::InGame) live[t]++;
		else pending[t]++;
	}
	uint32_t at = g_teamCountAt.load();
	bool fresh = at && TimeDiff(now, at) < 5000 && (live[0] + live[1]) > 0;
	for (int t = 0; t < 2; t++)
	{
		if (TimeDiff(now, s_cool[t]) < 0) continue;
		if (!fresh) { if (mine[t] == 0 && !idle.empty()) { idle.back()->SetFillTeam(t); idle.pop_back(); s_cool[t] = now + 1500; } continue; }
		int eff = g_teamTotal[t].load() + pending[t] - releasing[t];
		if (eff < g_cfg.teamCapacity) { for (int k = 0; k < g_cfg.teamCapacity - eff && !idle.empty(); k++) { idle.back()->SetFillTeam(t); idle.pop_back(); } s_cool[t] = now + 1500; }
		else if (eff > g_cfg.teamCapacity) { int ex = eff - g_cfg.teamCapacity; for (Dummy* d : dead[t]) { if (ex-- <= 0) break; d->RequestRelease(); } s_cool[t] = now + 1500; }
	}
}

int main(int argc, char** argv)
{
	g_port = argc > 1 ? atoi(argv[1]) : 10505;
	int secs = argc > 2 ? atoi(argv[2]) : 20;
	std::string mode = argc > 3 ? argv[3] : "fixed:4";
	g_cfg.teamCapacity = argc > 4 ? atoi(argv[4]) : 3;
	g_cfg.dummyToken = argc > 5 ? argv[5] : "";
	std::string map = argc > 6 ? argv[6] : "";
	g_cfg.fillMode = mode == "fill";
	int count = g_cfg.fillMode ? 2 * (g_cfg.teamCapacity + 4) : atoi(mode.c_str() + 6);
	if (!map.empty()) { std::string err; g_map.LoadBmp(map.c_str(), err); }
	g_targetCount = g_cfg.fillMode ? 0 : count;
	std::vector<Dummy*> ds;
	for (int i = 0; i < count; i++) { Dummy* d = new Dummy(); d->Init(i); ds.push_back(d); }
	uint32_t start = RealNow(), lastFill = 0, lastPrint = 0;
	while (TimeDiff(RealNow(), start) < secs * 1000)
	{
		uint32_t now = RealNow();
		for (Dummy* d : ds) { Pump(d, now); d->Tick(now); }
		if (g_cfg.fillMode && TimeDiff(now, lastFill) >= 1000) { lastFill = now; Fill(ds, now); }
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
#ifdef HARNESS_DEBUG
			for (Dummy* d : ds) if (d->Net() == NetState::Connected)
				printf("   %s\n", d->DebugState().c_str());
#endif
			fflush(stdout);
		}
		std::this_thread::sleep_for(std::chrono::milliseconds(20));
	}
	return 0;
}
