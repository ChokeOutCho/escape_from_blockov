////////////////////////////////////////////////////////////////////////
// BattleContent v17: 바닥 아이템 · 소모품 · 상태 이상 · 장비 효과 (game-spec 33장)
// BattleContent.cpp와 같은 클래스. Content 단일 스레드에서만 실행된다.
//
// 바닥 아이템: m_ground(id -> 아이템) + m_groundCells(섹터별 id). 캐릭터처럼 3x3 섹터 시야로 보인다.
//  생존전 판 시작에 파밍 지점(loot_points.txt)마다 loot.txt 확률로 놓고, 줍기(CS_PICKUP)·버리기(CS_ITEM_MOVE To 0xFC)로 바뀐다.
////////////////////////////////////////////////////////////////////////
#include "BattleContent.h"
#include <cmath>
#include <algorithm>
#include <cstring>

namespace
{
	const float LOOT_PI = 3.14159265358979f;
	const float PICKUP_EXTRA = 1.0f;            // 줍기 거리 지연 여유
	const int WAR_GROUND_LIFETIME_MS = 60000;   // 진영전에서 버린 것
	const int BELLY_COOLDOWN_MS = 1000;
}

////////////////////////////////////////////////////////////////////////
// 바닥 아이템
////////////////////////////////////////////////////////////////////////
uint32_t BattleContent::AddGround(const ItemStack& s, float x, float z, uint32_t expireAt)
{
	if (s.Empty()) return 0;
	GroundItem g{};
	g.id = m_nextGroundId++;
	if (m_nextGroundId == 0) m_nextGroundId = 1;
	g.s = s;
	g.x = x; g.z = z;
	g.sx = MapConst::ToSectorX(x); g.sy = MapConst::ToSectorZ(z);
	g.expireAt = expireAt;
	m_ground[g.id] = g;
	m_groundCells[g.sy * MapConst::SectorCountX + g.sx].push_back(g.id);
	return g.id;
}

static void WriteGround(Packet* pkt, uint32_t id, const ItemStack& s, float x, float z)
{
	W32(pkt, id);
	W8(pkt, s.id); W8(pkt, s.count); W16(pkt, s.dur);
	W8(pkt, s.acc[0]); W8(pkt, s.acc[1]);
	W16(pkt, (uint16_t)lroundf(x * 20.0f)); W16(pkt, (uint16_t)lroundf(z * 20.0f));
}

void BattleContent::DropGround(const ItemStack& s, float x, float z, uint32_t now, bool scatter)
{
	if (s.Empty()) return;
	if (scatter)
	{
		// 발 주변 0.8~1.4m, 막히지 않은 자리 (없으면 발밑)
		std::uniform_real_distribution<float> ang(0, 2 * LOOT_PI), rad(0.8f, 1.4f);
		for (int i = 0; i < 8; i++)
		{
			float a = ang(m_rng), d = rad(m_rng);
			float nx = std::clamp(x + cosf(a) * d, MapConst::MinPos, MapConst::MaxPosX), nz = std::clamp(z + sinf(a) * d, MapConst::MinPos, MapConst::MaxPosZ);
			if (m_obstacles.CircleBlockedAt(nx, nz, 0.3f, 0, m_coverDestroyed.data(), m_hp) || m_obstacles.SegmentBlocked(x, z, nx, nz, true, m_coverDestroyed.data())) continue;
			x = nx; z = nz;
			break;
		}
	}
	uint32_t exp = m_br ? 0 : now + (uint32_t)WAR_GROUND_LIFETIME_MS;
	uint32_t id = AddGround(s, x, z, exp);
	const GroundItem& g = m_ground[id];
	std::vector<unsigned long long> hs;
	CollectRecipients(g.sx, g.sy, nullptr, hs);
	if (hs.empty()) return;
	Packet* pkt = Packet::Alloc();
	W16(pkt, PT_SC_GROUND_CREATE);
	W8(pkt, 1);
	WriteGround(pkt, g.id, g.s, g.x, g.z);
	Multicast(hs, pkt);
}

void BattleContent::RemoveGround(uint32_t id)
{
	auto it = m_ground.find(id);
	if (it == m_ground.end()) return;
	const int sx = it->second.sx, sy = it->second.sy;
	auto& cell = m_groundCells[sy * MapConst::SectorCountX + sx];
	auto ci = std::find(cell.begin(), cell.end(), id);
	if (ci != cell.end()) { *ci = cell.back(); cell.pop_back(); }
	m_ground.erase(it);
	std::vector<unsigned long long> hs;
	CollectRecipients(sx, sy, nullptr, hs);
	if (hs.empty()) return;
	Packet* pkt = Packet::Alloc();
	W16(pkt, PT_SC_GROUND_DELETE);
	W8(pkt, 1);
	W32(pkt, id);
	Multicast(hs, pkt);
}

void BattleContent::ClearGround(const std::vector<unsigned long long>& hs)
{
	if (m_ground.empty()) return;
	m_ground.clear();
	for (auto& c : m_groundCells) c.clear();
	if (hs.empty()) return;
	Packet* pkt = Packet::Alloc();
	W16(pkt, PT_SC_GROUND_DELETE);
	W8(pkt, 0);         // 0 = 전부
	Multicast(hs, pkt);
}

// 판 시작: 파밍 지점마다 등급별 확률로 하나 (알리지 않는다. BrStartMatch가 시야 목록을 보낸다)
void BattleContent::SpawnLoot(uint32_t now)
{
	const LootTable& t = m_weapons.Loot();
	if (!m_br || !m_cfg.brLoot || t.rows.empty() || t.points.empty()) return;
	std::uniform_real_distribution<float> u(0.0f, 1.0f);
	int guns = 0, n = 0;
	for (const auto& pt : t.points)
	{
		const int tier = pt.tier;
		if (u(m_rng) * 100.0f < t.emptyPct[tier]) continue;
		float sum = 0;
		for (const auto& r : t.rows) sum += r.w[tier];
		if (sum <= 0) continue;
		float pick = u(m_rng) * sum;
		const LootTable::Row* row = nullptr;
		for (const auto& r : t.rows) { if (r.w[tier] <= 0) continue; row = &r; pick -= r.w[tier]; if (pick < 0) break; }
		if (!row) continue;
		std::vector<uint8_t> ids = row->ids;
		if (row->leveled)
		{
			float ls = t.level[tier][0] + t.level[tier][1] + t.level[tier][2], lp = u(m_rng) * ls;
			int lv = lp < t.level[tier][0] ? 1 : (lp < t.level[tier][0] + t.level[tier][1] ? 2 : 3);
			std::vector<uint8_t> c;
			for (uint8_t id : row->ids) { const ItemDef* d = Item(id); if (d && (d->level == 0 || d->level == lv)) c.push_back(id); }
			if (!c.empty()) ids = c;
		}
		const ItemDef* d = Item(ids[std::uniform_int_distribution<int>(0, (int)ids.size() - 1)(m_rng)]);
		if (!d) continue;
		float x = pt.x, z = pt.z;
		if (m_obstacles.CircleBlockedAt(x, z, 0.3f, 0, m_coverDestroyed.data(), m_hp) && !m_obstacles.FindFree(x, z, 0.5f, 6.0f)) continue;
		ItemStack s;
		s.id = d->id;
		s.count = (uint8_t)std::min<int>(t.count[d->id], d->stack);
		if (d->cat == ITEM_CAT_VEST) s.dur = d->v2;
		AddGround(s, x, z, 0);
		n++;
		if (d->cat == ITEM_CAT_GUN) guns++;
	}
	GameLog("[room %d] br %u loot: %d items (%d guns) at %d points", m_roomNo, m_brMatchId, n, guns, (int)t.points.size());
	(void)now;
}

void BattleContent::SendGroundList(GamePlayer* p, const std::vector<uint32_t>& ids)
{
	for (size_t start = 0; start < ids.size(); start += MAX_GROUND_PER_PACKET)
	{
		size_t n = std::min(ids.size() - start, (size_t)MAX_GROUND_PER_PACKET);
		Packet* pkt = Packet::NetAlloc();
		W16(pkt, PT_SC_GROUND_CREATE);
		W8(pkt, (uint8_t)n);
		for (size_t i = start; i < start + n; i++)
		{
			const GroundItem& g = m_ground.at(ids[i]);
			WriteGround(pkt, g.id, g.s, g.x, g.z);
		}
		SendTo(p, pkt);
	}
}

// 섹터 시야가 바뀔 때: 새로 보이는 섹터의 것을 보내고, 안 보이게 된 섹터의 것을 지운다 (더미는 줍지 않으므로 보내지 않음)
void BattleContent::SendGroundDiff(GamePlayer* p, int osx, int osy, int nsx, int nsy)
{
	if (m_ground.empty() || p->isDummy || p->disconnecting) return;
	const int r = m_cfg.viewSectorRadius;
	std::vector<uint32_t> add, del;
	auto collect = [&](int cx, int cy, int ox, int oy, std::vector<uint32_t>& out) {
		if (cx < 0) return;
		for (int y = cy - r; y <= cy + r; y++)
			for (int x = cx - r; x <= cx + r; x++)
			{
				if (!SectorMap::InRange(x, y) || (ox >= 0 && SectorMap::IsNear(x, y, ox, oy, r))) continue;
				const auto& cell = m_groundCells[y * MapConst::SectorCountX + x];
				out.insert(out.end(), cell.begin(), cell.end());
			}
	};
	collect(osx, osy, nsx, nsy, del);
	collect(nsx, nsy, osx, osy, add);
	for (size_t start = 0; start < del.size(); start += MAX_DELETE_PER_PACKET)
	{
		size_t n = std::min(del.size() - start, (size_t)MAX_DELETE_PER_PACKET);
		Packet* pkt = Packet::NetAlloc();
		W16(pkt, PT_SC_GROUND_DELETE);
		W8(pkt, (uint8_t)n);
		for (size_t i = start; i < start + n; i++) W32(pkt, del[i]);
		SendTo(p, pkt);
	}
	SendGroundList(p, add);
}

void BattleContent::HandlePickup(GamePlayer* p, uint32_t id, uint32_t now)
{
	auto it = m_ground.find(id);
	if (it == m_ground.end())
	{
		// 먼저 주운 사람이 있음 -> 클라 정리
		Packet* pkt = Packet::NetAlloc();
		W16(pkt, PT_SC_GROUND_DELETE);
		W8(pkt, 1);
		W32(pkt, id);
		SendTo(p, pkt);
		return;
	}
	const GroundItem g = it->second;
	const float dx = g.x - p->x, dz = g.z - p->z, lim = m_cfg.interactRange + PICKUP_EXTRA;
	if (dx * dx + dz * dz > lim * lim) return;
	// 한 묶음짜리 임시 가방으로 옮기기 규칙을 그대로 쓴다. 바꿔 든 총·남은 개수는 임시 가방에 남는다
	Container tmp{};
	tmp.items.push_back(g.s);
	if (!DoItemMove(p, &tmp, ITEM_LOC_CONTAINER, ITEM_LOC_AUTO, 0)) { SendInventory(p); return; }
	RemoveGround(id);
	for (const auto& s : tmp.items)
	{
		if (s.id == g.s.id && s.count < g.s.count) DropGround(s, g.x, g.z, now, false);      // 다 못 넣음: 제자리에
		else DropGround(s, p->x, p->z, now, true);                                            // 바꿔 든 것
	}
	EnforceHealCaps(p, now);
	SendInventory(p);
}

////////////////////////////////////////////////////////////////////////
// 장비 효과
////////////////////////////////////////////////////////////////////////
const ItemDef* BattleContent::GearFx(const GamePlayer* p, uint8_t fx) const
{
	for (const auto& g : p->gear)
	{
		const ItemDef* d = g.Empty() ? nullptr : Item(g.id);
		if (d && d->cat == ITEM_CAT_GEAR && d->v1 == fx) return d;
	}
	return nullptr;
}

const ItemDef* BattleContent::PlateFx(const GamePlayer* p, uint8_t fx) const
{
	if (p->vest.Empty() || !p->vest.acc[0]) return nullptr;
	const ItemDef* d = Item(p->vest.acc[0]);
	return d && d->cat == ITEM_CAT_ACC_VEST && d->v1 == fx ? d : nullptr;
}

GunStats BattleContent::StatsOf(const GamePlayer* p, uint8_t slot) const
{
	const WeaponDef* w = m_weapons.Find(slot == p->equipped ? p->weaponId : GunIdOf(p, slot));
	if (!w) return GunStats();
	return m_weapons.Stats(*w, p->AccOf(slot));
}

void BattleContent::OnGunChanged(GamePlayer* p)
{
	p->fireTokens = std::min(p->fireTokens, FireTokenCap(StatsOf(p, p->equipped).intervalMs));
}

// 걷기 배율: 방탄판(중량 -20% / 경량 +v2%) x 발(오리발·맨발). 클라 GameSession.GearWalkMult와 같게
float BattleContent::GearWalkMult(const GamePlayer* p) const
{
	float m = 1.0f;
	if (PlateFx(p, FX_PLATE_HEAVY)) m *= 0.8f;
	else if (const ItemDef* l = PlateFx(p, FX_PLATE_LIGHT)) m *= 1.0f + l->v2 / 100.0f;
	if (const ItemDef* d = GearFx(p, FX_FOOT_DUCK)) m *= 1.0f + d->v2 / 100.0f;
	if (const ItemDef* d = GearFx(p, FX_FOOT_BARE)) m *= 1.0f + d->v2 / 100.0f;
	return m;
}

float BattleContent::SlideTopMult(GamePlayer* p, uint32_t now)
{
	float cur = 1.0f;
	if (const ItemDef* d = GearFx(p, FX_FIN_TOP)) cur = 1.0f + d->v2 / 100.0f;
	else if (const ItemDef* s = GearFx(p, FX_FIN_SLOW_START)) cur = 1.0f + s->v2 / 100.0f;
	if (cur >= p->slideTopHold) { p->slideTopHold = cur; p->slideTopHoldUntil = now + 1000; return cur; }
	if (TimeDiff(now, p->slideTopHoldUntil) < 0) return p->slideTopHold;
	p->slideTopHold = cur;
	return cur;
}

// 깃털 - 배치기: 슬라이딩으로 부딪힌 적에게 피해 (1초에 한 번)
void BattleContent::BellyBump(GamePlayer* p, float speed, uint32_t now)
{
	if (speed < m_cfg.moveSpeed * 1.5f || TimeDiff(now, p->bellyAt) < 0) return;
	const ItemDef* d = GearFx(p, FX_FEATHER_BELLY);
	if (!d) return;
	const float R = m_cfg.characterRadius * 2.0f + 0.6f;
	GamePlayer* hit = nullptr;
	m_sectors.ForEachInView(p->sectorX, p->sectorY, 1, [&](GamePlayer* q) {
		if (hit || q == p || !q->IsAlive() || q->disconnecting || q->Falling() || Allies(q, p) || fabsf(q->y - p->y) > 1.5f) return;
		float dx = q->x - p->x, dz = q->z - p->z;
		if (dx * dx + dz * dz <= R * R) hit = q;
	});
	if (!hit) return;
	p->bellyAt = now + BELLY_COOLDOWN_MS;
	ApplyDamage(p, hit, 0, d->v2, now);
}

////////////////////////////////////////////////////////////////////////
// 상태 이상 (33.2)
////////////////////////////////////////////////////////////////////////
uint16_t BattleContent::DetonateBonus(GamePlayer* v, uint8_t fx)
{
	if (!(fx & GUNFX_DETONATE) || v->burn < 4) return 0;
	uint16_t b = (uint16_t)(v->burn * 2);
	v->burn = 0;
	if (v->IsAlive()) SendStatus(v, GetServerTimeMs());
	return b;
}

void BattleContent::ApplyOnHit(GamePlayer* shooter, GamePlayer* v, uint8_t fx, uint8_t sticky, uint32_t now)
{
	if (BrNoCombat()) return;
	bool changed = false;
	if ((fx & GUNFX_INCENDIARY) && !GearFx(v, FX_FEATHER_WET))
	{
		if (v->burn == 0) v->burnNextAt = now + 1000;
		v->burn = (uint8_t)std::min(MAX_BURN, v->burn + 1);
		v->burnBy = shooter->playerId;
		changed = true;
	}
	if ((sticky || (fx & GUNFX_TASER)) && !GearFx(v, FX_FEATHER_OILY))
	{
		const ItemDef* wet = GearFx(v, FX_FEATHER_WET);
		const uint32_t ms = (uint32_t)(500 * (wet ? 1.0f + wet->v2 / 100.0f : 1.0f));
		// 중첩 없이 시간만 갱신. 끈끈이는 더 강한 쪽이 이긴다 (클라는 끈끈이·테이저 중 강한 쪽만 적용)
		if (sticky)
		{
			if (TimeDiff(now, v->stickyUntil) >= 0 || sticky >= v->stickyPct) v->stickyPct = sticky;
			v->stickyUntil = now + ms;
		}
		if (fx & GUNFX_TASER) { v->taserPct = 50; v->taserUntil = now + ms; }
		changed = true;
	}
	if (changed) SendStatus(v, now);
}

void BattleContent::SendStatus(GamePlayer* p, uint32_t now)
{
	if (p->disconnecting || p->isDummy) return;
	auto left = [&](uint32_t until, uint8_t pct) { return pct ? (uint16_t)std::clamp(TimeDiff(until, now), 0, 60000) : (uint16_t)0; };
	Packet* pkt = Packet::NetAlloc();
	W16(pkt, PT_SC_STATUS);
	W8(pkt, p->burn);
	W8(pkt, p->stickyPct); W16(pkt, left(p->stickyUntil, p->stickyPct));
	W8(pkt, p->taserPct); W16(pkt, left(p->taserUntil, p->taserPct));
	SendTo(p, pkt);
}

void BattleContent::ClearStatus(GamePlayer* p)
{
	const bool had = p->burn || p->stickyPct || p->taserPct;
	p->burn = 0; p->burnBy = 0;
	p->stickyPct = p->taserPct = 0;
	p->regenLeft = 0;
	p->quickReady = false;
	if (had) SendStatus(p, GetServerTimeMs());
}

void BattleContent::UpdateStatus(GamePlayer* p, uint32_t now)
{
	// 새우 회복
	if (p->regenLeft > 0 && TimeDiff(now, p->regenNextAt) >= 0)
	{
		p->regenNextAt += 1000;
		const ItemDef* d = nullptr;
		for (const auto& e : m_weapons.Items().All()) if (e.cat == ITEM_CAT_HEAL && e.level == 3) { d = &e; break; }
		const int total = d ? d->v1 : p->regenLeft;
		int step = std::min(p->regenLeft, std::max(1, (int)ceilf(total * 1000.0f / (float)std::max(1000, m_cfg.shrimpRegenMs))));
		p->regenLeft -= step;
		if (p->hp < p->maxHp) { p->hp = (uint16_t)std::min<int>(p->maxHp, p->hp + step); SendHp(p); }
	}
	if (p->burn == 0 || TimeDiff(now, p->burnNextAt) < 0) return;
	p->burnNextAt = now + 1000;
	if (BrNoCombat() || InWarResult() || (m_br && m_brAlive <= 1)) { p->burn = 0; SendStatus(p, now); return; }
	const uint16_t dmg = (uint16_t)std::max(1L, lroundf(p->burn * m_cfg.burnDamage * (GearFx(p, FX_FEATHER_OILY) ? 2.0f : 1.0f)));
	p->burn--;
	SendStatus(p, now);
	GamePlayer* by = FindById(p->burnBy);
	if (by) { p->lastAttackerId = by->playerId; p->lastAttackedAt = now; }
	const uint16_t dealt = std::min(p->hp, dmg);
	if (by && by != p) by->damageDealt += dealt;
	p->hp = (uint16_t)(p->hp - dealt);
	std::vector<unsigned long long> hs;
	CollectRecipients(p->sectorX, p->sectorY, nullptr, hs);
	Packet* pkt = Packet::Alloc();
	W16(pkt, PT_SC_DAMAGE);
	W32(pkt, p->burnBy);
	W32(pkt, p->playerId);
	W32(pkt, 0);
	W16(pkt, dmg);
	W16(pkt, p->hp);
	Multicast(hs, pkt);
	if (p->hp == 0) Down(p, by, now);
}

////////////////////////////////////////////////////////////////////////
// 소모품 (33.6): items.txt cat 3, level 1 물고기 / 2 오징어 / 3 새우. v1 회복량, v2 사용 시간(ms)
////////////////////////////////////////////////////////////////////////
int BattleContent::HealCap(const GamePlayer* p, const ItemDef* d) const
{
	if (!d || d->cat != ITEM_CAT_HEAL || d->level == 0) return -1;      // level 0 = 예전 붕대 표 (제한 없음)
	int cap = d->stack;
	const ItemDef* b = (p->bag.Empty() || !p->bag.acc[0]) ? nullptr : Item(p->bag.acc[0]);
	if (!b || b->cat != ITEM_CAT_ACC_BAG) return cap;
	if (b->v1 == FX_BAG_COLLECTOR) return d->level == 1 ? cap + b->v2 : 0;
	if ((b->v1 == FX_BAG_FISH && d->level == 1) || (b->v1 == FX_BAG_SQUID && d->level == 2) || (b->v1 == FX_BAG_SHRIMP && d->level == 3)) cap += b->v2;
	return cap;
}

void BattleContent::EnforceHealCaps(GamePlayer* p, uint32_t now)
{
	for (const auto& d : m_weapons.Items().All())
	{
		const int cap = HealCap(p, &d);
		if (cap < 0) continue;
		int over = CountItem(p, d.id) - cap;
		if (over <= 0 || !RemoveItem(p, d.id, over)) continue;
		ItemStack s; s.id = d.id; s.count = (uint8_t)std::min(over, 99);
		DropGround(s, p->x, p->z, now, true);
	}
}

void BattleContent::HandleUseItem(GamePlayer* p, uint8_t itemId, uint32_t now)
{
	const ItemDef* d = Item(itemId);
	if (!d || d->cat != ITEM_CAT_HEAL) { CountCheat(p, now, VIOL_ITEM); return; }
	if (p->usingBandage || CountItem(p, itemId) == 0 || p->hp >= p->maxHp || p->rolling) return;
	if (d->level >= 2 && GearFx(p, FX_BEAK_PICKY)) return;       // 편식: 오징어·새우 불가 (클라가 막는다)
	if (d->level == 3 && p->regenLeft > 0) return;               // 새우 효과는 겹치지 않는다
	ReleaseCapture(p);
	float ms = d->v2 ? (float)d->v2 : (float)m_cfg.bandageMs;
	if (const ItemDef* b = GearFx(p, FX_BEAK_FAST)) ms /= 1.0f + b->v2 / 100.0f;
	if (GearFx(p, FX_BEAK_PICKY)) ms /= 1.15f;
	p->usingBandage = true;
	p->usingItem = itemId;
	p->bandageUntil = now + (uint32_t)ms;
}

void BattleContent::FinishUseItem(GamePlayer* p, uint32_t now)
{
	CancelBandage(p);
	const ItemDef* d = Item(p->usingItem);
	if (!d || p->hp >= p->maxHp || p->disconnecting || !RemoveItem(p, d->id, 1)) return;
	float heal = d->v1 ? (float)d->v1 : (float)m_cfg.bandageHeal;
	if (const ItemDef* b = GearFx(p, FX_BEAK_PICKY)) heal *= 1.0f + b->v2 / 100.0f;
	if (const ItemDef* b = GearFx(p, FX_BEAK_OMNI); b && d->level <= 2) heal *= 1.0f + b->v2 / 100.0f;
	const int h = (int)lroundf(heal);
	if (d->level == 3) { p->regenLeft = h; p->regenNextAt = now + 1000; }
	else p->hp = (uint16_t)std::min<int>(p->maxHp, p->hp + h);
	SendHp(p);          // 새우도 보낸다 (클라가 사용 완료로 본다)
	SendInventory(p);
}

// 더미는 바닥 아이템을 줍지 않으므로 판 시작에 무작위 주무기 하나 (폭발 무기 제외). 쓰러지면 사망 가방에 남는다
void BattleContent::BrDummyGun(GamePlayer* p)
{
	std::vector<const WeaponDef*> c;
	for (const auto& w : m_weapons.All()) if (w.slot == SLOT_SPECIAL && w.kind == 0) c.push_back(&w);
	if (c.empty()) return;
	const WeaponDef* w = c[std::uniform_int_distribution<int>(0, (int)c.size() - 1)(m_rng)];
	p->specialWeaponId = w->id;
	p->equipped = SLOT_SPECIAL;
	p->weaponId = w->id;
	RefillAmmo(p);
	OnGunChanged(p);
}
