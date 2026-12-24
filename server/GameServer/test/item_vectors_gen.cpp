// [test] item move rule vectors (game-spec 34): runs the real BattleContent::DoItemMove / EnforceHealCaps with random operations
//  and prints the state after each one. The client copy (ItemRules.cs, practice range) must give the same states:
//  Unity menu Blockov/Test/Item Vectors.
//  build (server/GameServer): g++ -std=c++20 -O1 -DGAME_STUB_NETLIB -I. -Itest test/item_vectors_gen.cpp $(ls *.cpp | grep -v main.cpp) test/StubNetLib.cpp -lpthread -o /tmp/ivgen
//  run: /tmp/ivgen > test/item_vectors.txt     (again after changing items.txt, weapons.txt or the rules)
#include <vector>
#include <string>
#include <map>
#include <unordered_map>
#include <set>
#include <random>
#include <sstream>
#include <fstream>
#include <functional>
#include <memory>
#include <mutex>
#include <thread>
#include <atomic>
#include <deque>
#include <queue>
#include <list>
#include <array>
#include <algorithm>
#include <cstring>
#include <cstdio>
#define private public
#define protected public
#include "BattleContent.h"
#undef private
#undef protected

static std::string St(const ItemStack& s, const uint8_t* acc = nullptr)
{
	if (s.Empty()) return "-";
	const uint8_t* a = acc ? acc : s.acc;
	char b[64]; snprintf(b, sizeof b, "%d.%d.%d.%d.%d", s.id, s.count, s.dur, a[0], a[1]);
	return b;
}

static std::string State(BattleContent& bc, GamePlayer* p)
{
	std::string o = std::to_string(p->equipped);
	for (int e = 0; e < EQUIP_COUNT; e++) { ItemStack s; bc.ReadLoc(p, nullptr, (uint8_t)(ITEM_LOC_EQUIP + e), s); o += "," + St(s); }
	o += "/";
	for (int i = 0; i < MAX_INV_SLOTS; i++) if (!p->inv[i].Empty()) o += std::to_string(i) + ":" + St(p->inv[i]) + ",";
	return o;
}

int main()
{
	GameConfig cfg;
	WeaponTable wt;
	if (!wt.Load("weapons.txt", 60.0f)) { fprintf(stderr, "weapons.txt\n"); return 1; }
	std::string log;
	if (!const_cast<ItemTable&>(wt.Items()).Load("items.txt", wt, log)) { fprintf(stderr, "items: %s\n", log.c_str()); return 1; }
	ObstacleMap map;
	auto* bc = new BattleContent(0, cfg, wt, map);
	auto* p = new GamePlayer(1);
	p->disconnecting = true;       // no packets
	p->x = p->z = 100;
	std::mt19937 rng(20261225);
	auto R = [&](int n) { return (int)(rng() % n); };
	const auto& defs = wt.Items().All();
	printf("base %d\n", cfg.inventoryBaseSlots);
	int okN = 0, total = 0;
	for (int run = 0; run < 30; run++)
	{
		bc->ClearInventory(p);
		printf("R|1|%s||\n", State(*bc, p).c_str());
		for (int k = 0; k < 100; k++)
		{
			std::vector<uint8_t> have, all;
			for (int i = 0; i < 20; i++) { all.push_back((uint8_t)i); if (!p->inv[i].Empty()) have.push_back((uint8_t)i); }
			for (int e = 0; e < EQUIP_COUNT; e++) for (int a = -1; a < 2; a++)
			{
				uint8_t l = a < 0 ? (uint8_t)(ITEM_LOC_EQUIP + e) : (uint8_t)(ITEM_LOC_ACC + e * ACC_SLOTS + a);
				all.push_back(l);
				ItemStack s; if (bc->ReadLoc(p, nullptr, l, s) && !s.Empty()) have.push_back(l);
			}
			std::vector<ItemStack> left;
			int ok = 0;
			char op[64];
			const int r = R(100);
			if (r < 40 || have.empty())
			{
				// a third of the pickups: bags, consumables, bag accessories (carry limits)
				int di = R((int)defs.size());
				if (R(3) == 0) while (defs[di].cat != ITEM_CAT_HEAL && defs[di].cat != ITEM_CAT_ACC_BAG && defs[di].cat != ITEM_CAT_BAG) di = R((int)defs.size());
				const ItemDef& d = defs[di];
				ItemStack s; s.id = d.id; s.count = (uint8_t)(1 + R(d.stack)); if (d.cat == ITEM_CAT_VEST) s.dur = d.v2;
				snprintf(op, sizeof op, "P %d %d %d", s.id, s.count, s.dur);
				BattleContent::Container c{}; c.items.push_back(s);
				ok = bc->DoItemMove(p, &c, ITEM_LOC_CONTAINER, ITEM_LOC_AUTO, 0);
				left = c.items;
			}
			else if (r < 48)
			{
				uint8_t f = have[R((int)have.size())]; int n = R(3);
				snprintf(op, sizeof op, "D %d %d", f, n);
				BattleContent::Container c{};
				ok = bc->DoItemMove(p, &c, f, ITEM_LOC_CONT_ANY, (uint8_t)n);
				left = c.items;
			}
			else if (r < 53)
			{
				static const uint8_t sl[] = { SLOT_SPECIAL, SLOT_PISTOL, SLOT_MAIN2 };
				uint8_t s = sl[R(3)];
				if (p->GunOf(s)) { p->equipped = s; p->weaponId = p->GunOf(s); ok = 1; }
				snprintf(op, sizeof op, "W %d", s);
			}
			else
			{
				uint8_t f = have[R((int)have.size())];
				int t = R(10);
				uint8_t to = t < 4 ? ITEM_LOC_AUTO : (t == 4 ? ITEM_LOC_INV_ANY : all[R((int)all.size())]);
				int n = R(4) ? 0 : 1 + R(2);
				snprintf(op, sizeof op, "M %d %d %d", f, to, n);
				ok = bc->DoItemMove(p, nullptr, f, to, (uint8_t)n);
			}
			bc->m_ground.clear(); for (auto& c : bc->m_groundCells) c.clear();
			const uint32_t first = bc->m_nextGroundId;
			if (ok) bc->EnforceHealCaps(p, 0);
			std::string ls, os;
			for (auto& s : left) ls += St(s) + ",";
			for (uint32_t g = first; g < bc->m_nextGroundId; g++) os += St(bc->m_ground[g].s) + ",";
			printf("%s|%d|%s|%s|%s\n", op, ok, State(*bc, p).c_str(), ls.c_str(), os.c_str());
			okN += ok; total++;
		}
	}
	fprintf(stderr, "%d ops, %d ok\n", total, okN);
	fflush(stdout);
	_Exit(0);
}
