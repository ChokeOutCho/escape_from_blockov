#include "Fill.h"
#include <random>
#include <unordered_map>
#include <algorithm>

////////////////////////////////////////////////////////////////////////
// fill 모드 조절기 (game-spec 18.10, 19.13, 19.17-6/8): 1초마다 메인 스레드에서 (Windows main과 Linux 하네스 공용)
//  - 서버 진영 총인원(SC_TEAM_COUNT) + 접속 중인 내 더미 - 끊는 중인 내 더미 < team_capacity → 대기 더미를 그 진영으로 접속
//  - 넘으면: 아직 접속 전인 더미를 취소하고, 부활 대기 중인 더미를 끊는다 (살아있는 더미는 끊지 않는다)
//  - 서버 집계를 모르면(게임 중인 내 더미가 없음) 진영마다 1명만 먼저 넣어 집계를 받는다
//  - 같은 진영을 조절한 뒤 1.5초는 다시 조절하지 않는다 (서버 집계 반영 대기)
//  - v9: 더미는 최대 fill_max(185)명, 그중 약 party_ratio(60%)가 2~4명 파티. 로비 봇 요청은 별개로 새 더미를 붙인다
////////////////////////////////////////////////////////////////////////
int g_fillMine[2] = { 0, 0 };
int g_fillParty = 0, g_botCount = 0;

namespace
{
std::mt19937 g_fillRng{ 20261112u };
uint32_t g_fillCooldown[2] = { 0, 0 };

// v9 더미 파티 묶음 (19.13): 파티장 더미가 만들고(PartyMode 1) 코드를 받으면 나머지가 코드로 참가
struct FillGroup { int team; int leader; std::vector<int> waiting; uint32_t createdAt; };
std::unordered_map<int, FillGroup> g_groups;
int g_nextGroup = 1;
int g_hubIndex = -1;            // v14 허브 더미 번호 (26.1)

// v10 (20.14): 진영마다 더미 난이도 비율 낮음 50% · 보통 30% · 높음 20%. 들어가는 더미에게 가장 모자란 난이도를 준다
//  (빠질 때는 고르지 않는다 = 무작위). self는 호출자가 잠그고 있으므로 건너뛴다
const float LEVEL_RATIO[3] = { 0.5f, 0.3f, 0.2f };
int ChooseLevel(FillHost& H, int team, Dummy* self)
{
	int cnt[3] = { 0, 0, 0 }, total = 0;
	int n = H.Allocated();
	for (int i = 0; i < n; i++)
	{
		Dummy* d = H.At(i);
		if (d == self) continue;
		AcquireSRWLockShared(&d->lock);
		int t = d->FillTeam(), lv = d->Level();
		ReleaseSRWLockShared(&d->lock);
		if (t != team || lv < 0 || lv > 2) continue;
		cnt[lv]++; total++;
	}
	int best = 0; float bestGap = -1e9f;
	for (int lv = 0; lv < 3; lv++)
	{
		float gap = LEVEL_RATIO[lv] * (float)(total + 1) - (float)cnt[lv];
		if (gap > bestGap) { bestGap = gap; best = lv; }
	}
	return best;
}
void AssignTeam(FillHost& H, Dummy* d, int team)     // d->lock 보유 상태에서
{
	d->SetFillTeam(team);
	d->SetLevel(ChooseLevel(H, team, d));
}
}

void FillControl(FillHost& H, uint32_t now)
{
	if (!g_cfg.fillMode) return;

	// v9 로비 [봇 추가] 요청 (19.17-6): 더미 수 상한과 별개로 새 더미를 그 파티 코드·진영으로
	BotRequest req;
	while (PopBotRequest(req))
	{
		for (int k = 0; k < req.count; k++)
		{
			int n0 = H.Allocated();
			int pick = -1;
			for (int i = 0; i < n0 && pick < 0; i++)
			{
				Dummy* d = H.At(i);
				AcquireSRWLockShared(&d->lock);
				bool idle = d->FillTeam() < 0 && d->Net() == NetState::Idle && d->Group() < 0 && !d->BotAdded() && !d->IsHub();
				ReleaseSRWLockShared(&d->lock);
				if (idle) pick = i;
			}
			if (pick < 0 && n0 < g_cfg.maxDummies && H.Grow()) pick = n0;
			if (pick < 0) break;
			Dummy* d = H.At(pick);
			AcquireSRWLockExclusive(&d->lock);
			d->SetParty(PARTY_MODE_JOIN, req.code, true);
			AssignTeam(H, d, req.team);
			ReleaseSRWLockExclusive(&d->lock);
			g_stats.botsAdded++;
		}
	}

	// v14 허브 (26.1): 생존전 빈자리 요청을 받는 연결 1개 (입장하지 않음)
	if (g_cfg.brHub && !g_cfg.dummyToken.empty() && (g_hubIndex < 0 || g_hubIndex >= H.Allocated()))
	{
		int n0 = H.Allocated(), pick = -1;
		for (int i = 0; i < n0 && pick < 0; i++)
		{
			Dummy* d = H.At(i);
			AcquireSRWLockShared(&d->lock);
			bool idle = d->FillTeam() < 0 && d->Net() == NetState::Idle && d->Group() < 0 && !d->BotAdded();
			ReleaseSRWLockShared(&d->lock);
			if (idle) pick = i;
		}
		if (pick < 0 && n0 < g_cfg.maxDummies && H.Grow()) pick = n0;
		if (pick >= 0)
		{
			Dummy* d = H.At(pick);
			AcquireSRWLockExclusive(&d->lock);
			d->SetHub(true);
			ReleaseSRWLockExclusive(&d->lock);
			g_hubIndex = pick;
		}
	}
	// v14 생존전 빈자리 요청: 접속 중(입장 전)인 생존전 더미만큼 빼고 대기 더미를 생존전으로 보낸다
	BrFillRequest br;
	while (PopBrFillRequest(br))
	{
		g_stats.brRequested += br.count;
		int n0 = H.Allocated(), pendingBr = 0, brTotal = 0;
		for (int i = 0; i < n0; i++)
		{
			Dummy* d = H.At(i);
			AcquireSRWLockShared(&d->lock);
			bool b = d->BrMode();
			GameState gs = d->Game();
			ReleaseSRWLockShared(&d->lock);
			if (!b) continue;
			brTotal++;
			if (gs != GameState::InGame && gs != GameState::Dead) pendingBr++;
		}
		int want = std::min((int)br.count - pendingBr, g_cfg.brMax - brTotal);
		for (int k = 0; k < want; k++)
		{
			int n1 = H.Allocated(), pick = -1;
			for (int i = 0; i < n1 && pick < 0; i++)
			{
				Dummy* d = H.At(i);
				AcquireSRWLockShared(&d->lock);
				bool idle = d->FillTeam() < 0 && d->Net() == NetState::Idle && d->Group() < 0 && !d->BotAdded() && !d->IsHub();
				ReleaseSRWLockShared(&d->lock);
				if (idle) pick = i;
			}
			if (pick < 0 && n1 < g_cfg.maxDummies && H.Grow()) pick = n1;
			if (pick < 0) break;
			Dummy* d = H.At(pick);
			AcquireSRWLockExclusive(&d->lock);
			d->SetParty(PARTY_MODE_SOLO, nullptr, true);     // 채우기 계산에서 빼려고 봇 추가 더미로 표시
			d->SetBr(true);
			AssignTeam(H, d, 0);
			ReleaseSRWLockExclusive(&d->lock);
		}
	}

	int n = H.Allocated();
	int pending[2] = { 0, 0 }, live[2] = { 0, 0 }, releasing[2] = { 0, 0 }, mine[2] = { 0, 0 };
	int partied = 0, bots = 0;
	std::vector<int> idle, pendingIdle[2], dead[2];
	std::unordered_map<int, int> groupLive;
	for (int i = 0; i < n; i++)
	{
		Dummy* d = H.At(i);
		AcquireSRWLockShared(&d->lock);
		int t = d->FillTeam();
		NetState ns = d->Net();
		GameState gs = d->Game();
		bool rel = d->ReleasePending();
		bool bot = d->BotAdded();
		int grp = d->Group();
		bool hub = d->IsHub();
		ReleaseSRWLockShared(&d->lock);
		if (hub) continue;                              // v14 허브
		if (bot) { if (t >= 0) bots++; continue; }       // 봇 추가 더미는 채우기 계산에서 뺀다
		if (t < 0)
		{
			if (ns != NetState::Idle) continue;
			bool waiting = false;
			if (grp >= 0) { auto g = g_groups.find(grp); waiting = g != g_groups.end() && std::find(g->second.waiting.begin(), g->second.waiting.end(), i) != g->second.waiting.end(); }
			if (waiting) { pending[g_groups[grp].team]++; continue; }
			if (grp >= 0)
			{
				// 진영에서 빠진 파티 더미는 묶음에서 뺀다
				AcquireSRWLockExclusive(&d->lock);
				d->SetGroup(-1);
				d->SetParty(PARTY_MODE_SOLO, nullptr, false);
				ReleaseSRWLockExclusive(&d->lock);
			}
			idle.push_back(i);
			continue;
		}
		mine[t]++;
		if (grp >= 0) { partied++; groupLive[grp]++; }
		if (rel || ns == NetState::Closing) releasing[t]++;
		else if (ns == NetState::Connected && gs == GameState::Dead) { live[t]++; dead[t].push_back(i); }
		else if (ns == NetState::Connected && gs == GameState::InGame) live[t]++;
		else { pending[t]++; if (ns == NetState::Idle) pendingIdle[t].push_back(i); }
	}
	g_fillMine[0] = mine[0]; g_fillMine[1] = mine[1];
	g_fillParty = partied; g_botCount = bots;

	// 파티장이 코드를 받았으면 기다리던 파티원을 그 코드로 접속시킨다. 파티장이 없어졌으면 묶음 해산
	for (auto it = g_groups.begin(); it != g_groups.end();)
	{
		FillGroup& g = it->second;
		Dummy* L = H.At(g.leader);
		AcquireSRWLockShared(&L->lock);
		char code[PARTY_CODE_LEN];
		bool hasCode = L->PartyCode(code);
		bool leaderGone = L->FillTeam() < 0;
		ReleaseSRWLockShared(&L->lock);
		if (!g.waiting.empty() && hasCode)
		{
			for (int i : g.waiting)
			{
				Dummy* d = H.At(i);
				AcquireSRWLockExclusive(&d->lock);
				d->SetParty(PARTY_MODE_JOIN, code, false);
				AssignTeam(H, d, g.team);
				ReleaseSRWLockExclusive(&d->lock);
			}
			g.waiting.clear();
		}
		bool stale = !g.waiting.empty() && (leaderGone || TimeDiff(now, g.createdAt) > 20000);
		if (stale)
		{
			for (int i : g.waiting) { Dummy* d = H.At(i); AcquireSRWLockExclusive(&d->lock); d->SetGroup(-1); ReleaseSRWLockExclusive(&d->lock); }
			g.waiting.clear();
		}
		if (g.waiting.empty() && groupLive[it->first] == 0 && leaderGone) it = g_groups.erase(it);
		else ++it;
	}

	uint32_t at = g_teamCountAt.load();
	bool fresh = at != 0 && TimeDiff(now, at) < 5000 && (live[0] + live[1]) > 0;
	const int cap = std::max(0, g_cfg.teamCapacity);
	int room = std::max(0, g_cfg.fillMax - (mine[0] + mine[1]));    // 더미 최대 수 (19.17-8)
	auto activate = [&](int t, int count) {
		count = std::min(count, room);
		while (count > 0 && !idle.empty())
		{
			int total = mine[0] + mine[1];
			bool party = count >= 2 && idle.size() >= 2 && (total == 0 || (float)partied / (float)total < g_cfg.partyRatio);
			if (party)
			{
				int size = std::min({ count, (int)idle.size(), std::uniform_int_distribution<int>(2, 4)(g_fillRng) });
				int gid = g_nextGroup++;
				FillGroup g{ t, idle.back(), {}, now };
				idle.pop_back();
				for (int k = 1; k < size; k++) { g.waiting.push_back(idle.back()); idle.pop_back(); }
				Dummy* L = H.At(g.leader);
				AcquireSRWLockExclusive(&L->lock);
				L->SetParty(PARTY_MODE_CREATE, nullptr, false);
				L->SetGroup(gid);
				AssignTeam(H, L, t);
				ReleaseSRWLockExclusive(&L->lock);
				for (int i : g.waiting) { Dummy* d = H.At(i); AcquireSRWLockExclusive(&d->lock); d->SetGroup(gid); ReleaseSRWLockExclusive(&d->lock); }
				g_groups[gid] = g;
				partied += size; mine[t] += size; count -= size; room -= size;
			}
			else
			{
				Dummy* d = H.At(idle.back());
				idle.pop_back();
				AcquireSRWLockExclusive(&d->lock);
				d->SetParty(PARTY_MODE_SOLO, nullptr, false);
				d->SetGroup(-1);
				AssignTeam(H, d, t);
				ReleaseSRWLockExclusive(&d->lock);
				mine[t]++; count--; room--;
			}
		}
	};
	// fill_max 예산이 모자라면 두 진영 합계가 같아지도록 나눈다 (작은 쪽부터 1명씩)
	int allow[2] = { 0, 0 };
	if (fresh)
	{
		int eff[2], need[2];
		for (int t = 0; t < 2; t++)
		{
			eff[t] = g_teamTotal[t].load() + pending[t] - releasing[t];
			need[t] = std::max(0, cap - eff[t]);
		}
		int budget = room;
		while (budget > 0 && (need[0] > allow[0] || need[1] > allow[1]))
		{
			int t;
			if (need[0] <= allow[0]) t = 1;
			else if (need[1] <= allow[1]) t = 0;
			else t = (eff[0] + allow[0] <= eff[1] + allow[1]) ? 0 : 1;
			allow[t]++; budget--;
		}
	}
	for (int t = 0; t < 2; t++)
	{
		if (TimeDiff(now, g_fillCooldown[t]) < 0) continue;
		if (!fresh)
		{
			// 집계를 모름: 진영마다 1명만 넣어 SC_TEAM_COUNT를 받는다
			if (mine[t] == 0 && cap > 0) { activate(t, 1); g_fillCooldown[t] = now + 1500; }
			continue;
		}
		int effective = g_teamTotal[t].load() + pending[t] - releasing[t];
		if (effective < cap)
		{
			int n = std::min({ cap - effective, std::max(1, g_cfg.connectPerSec), allow[t] });
			if (n > 0) { activate(t, n); g_fillCooldown[t] = now + 1500; }
		}
		else if (effective > cap)
		{
			int excess = effective - cap;
			for (size_t k = 0; k < pendingIdle[t].size() && excess > 0; k++, excess--)
			{
				Dummy* d = H.At(pendingIdle[t][k]);
				AcquireSRWLockExclusive(&d->lock);
				if (d->Net() == NetState::Idle) d->SetFillTeam(-1);
				ReleaseSRWLockExclusive(&d->lock);
			}
			for (size_t k = 0; k < dead[t].size() && excess > 0; k++, excess--)
			{
				Dummy* d = H.At(dead[t][k]);
				AcquireSRWLockExclusive(&d->lock);
				d->RequestRelease();
				ReleaseSRWLockExclusive(&d->lock);
			}
			g_fillCooldown[t] = now + 1500;
		}
	}
}

