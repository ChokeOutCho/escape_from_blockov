////////////////////////////////////////////////////////////////////////
// BattleContent v16: 인벤토리·장비·가방 안 아이템 옮기기·방탄복·연막 (game-spec 29장)
// BattleContent.cpp와 같은 클래스. Content 단일 스레드에서만 실행된다.
//
// 장비 칸(EQUIP_*): W1 특수 무기(specialWeaponId) / W2 권총(고정, 옮길 수 없음) / 투척 / 방탄복 / 가방
// 인벤토리: inv[0..Capacity-1], Capacity = inventory_base_slots + 가방 v1. 총은 인벤토리에 들어가지 않는다.
// 옮기기는 서버 권위: 상태를 복사해 두고 바꾼 뒤 칸 수·종류를 검사해 어긋나면 되돌린다.
////////////////////////////////////////////////////////////////////////
#include "BattleContent.h"
#include <cmath>
#include <algorithm>
#include <sstream>
#include <cstdlib>
#include <cstring>

namespace
{
	bool IsInvLoc(uint8_t l) { return l < MAX_INV_SLOTS; }
	bool IsEquipLoc(uint8_t l) { return l >= ITEM_LOC_EQUIP && l < ITEM_LOC_EQUIP + EQUIP_COUNT; }
	bool IsContLoc(uint8_t l) { return l >= ITEM_LOC_CONTAINER && l < ITEM_LOC_CONTAINER + MAX_CONTAINER_ITEMS; }
	const uint8_t LOC_NONE = 0xFD;      // AutoTarget: 갈 곳 없음

	struct InvSnapshot
	{
		uint8_t equipped, specialWeaponId, weaponId;
		ItemStack throwStack, vest, bag;
		ItemStack inv[MAX_INV_SLOTS];
		void Save(const GamePlayer* p)
		{
			equipped = p->equipped; specialWeaponId = p->specialWeaponId; weaponId = p->weaponId;
			throwStack = p->throwStack; vest = p->vest; bag = p->bag;
			for (int i = 0; i < MAX_INV_SLOTS; i++) inv[i] = p->inv[i];
		}
		void Restore(GamePlayer* p) const
		{
			p->equipped = equipped; p->specialWeaponId = specialWeaponId; p->weaponId = weaponId;
			p->throwStack = throwStack; p->vest = vest; p->bag = bag;
			for (int i = 0; i < MAX_INV_SLOTS; i++) p->inv[i] = inv[i];
		}
	};
}

int BattleContent::InvCapacity(const GamePlayer* p) const
{
	int cap = m_cfg.inventoryBaseSlots;
	if (!p->bag.Empty())
	{
		const ItemDef* d = Item(p->bag.id);
		if (d && d->cat == ITEM_CAT_BAG) cap += d->v1;
	}
	return std::clamp(cap, 0, MAX_INV_SLOTS);
}

int BattleContent::CountItem(const GamePlayer* p, uint8_t id) const
{
	int n = 0;
	for (int i = 0; i < MAX_INV_SLOTS; i++) if (p->inv[i].id == id) n += p->inv[i].count;
	if (p->throwStack.id == id) n += p->throwStack.count;
	return n;
}

int BattleContent::AddToInventory(GamePlayer* p, uint8_t id, int count, uint16_t dur)
{
	const ItemDef* d = Item(id);
	if (!d || count <= 0 || d->cat == ITEM_CAT_GUN) return count;
	const int cap = InvCapacity(p);
	// 1) 같은 종류 묶음에 합치기
	if (d->stack > 1)
		for (int i = 0; i < cap && count > 0; i++)
		{
			ItemStack& s = p->inv[i];
			if (s.id != id || s.count >= d->stack) continue;
			int m = std::min<int>(count, d->stack - s.count);
			s.count = (uint8_t)(s.count + m);
			count -= m;
		}
	// 2) 빈 칸
	for (int i = 0; i < cap && count > 0; i++)
	{
		ItemStack& s = p->inv[i];
		if (!s.Empty()) continue;
		int m = std::min<int>(count, d->stack);
		s.Clear(); s.id = id; s.count = (uint8_t)m; s.dur = dur;
		count -= m;
	}
	return count;
}

bool BattleContent::RemoveItem(GamePlayer* p, uint8_t id, int count)
{
	if (count <= 0) return true;
	int have = 0;
	for (int i = 0; i < MAX_INV_SLOTS; i++) if (p->inv[i].id == id) have += p->inv[i].count;
	if (have < count) return false;
	for (int i = MAX_INV_SLOTS - 1; i >= 0 && count > 0; i--)
	{
		ItemStack& s = p->inv[i];
		if (s.id != id) continue;
		int m = std::min<int>(count, s.count);
		s.count = (uint8_t)(s.count - m);
		count -= m;
		if (s.count == 0) s.Clear();
	}
	return true;
}

void BattleContent::EnsureItem(GamePlayer* p, uint8_t id, int count)
{
	if (!id) return;
	int have = CountItem(p, id);
	if (have < count) AddToInventory(p, id, count - have);
}

void BattleContent::ClearInventory(GamePlayer* p)
{
	p->specialWeaponId = 0;
	p->specialDurability = 0;
	p->equipped = SLOT_PISTOL;
	p->weaponId = (uint8_t)m_cfg.defaultWeaponId;
	memset(p->accW1, 0, sizeof(p->accW1));
	memset(p->accW2, 0, sizeof(p->accW2));
	p->throwStack.Clear();
	p->vest.Clear();
	p->bag.Clear();
	for (auto& s : p->inv) s.Clear();
}

// 투척 칸을 id × count로 (다른 종류가 들어 있으면 인벤토리로 옮긴다, 못 넣으면 버림)
void BattleContent::SetThrow(GamePlayer* p, uint8_t id, int count)
{
	const ItemDef* d = Item(id);
	if (!d || d->cat != ITEM_CAT_THROW || count <= 0) return;
	if (!p->throwStack.Empty() && p->throwStack.id != id)
	{
		AddToInventory(p, p->throwStack.id, p->throwStack.count);
		p->throwStack.Clear();
	}
	int have = p->throwStack.Empty() ? 0 : p->throwStack.count;
	p->throwStack.id = id;
	p->throwStack.count = (uint8_t)std::min<int>(d->stack, std::max(have, count));
}

void BattleContent::RefillThrow(GamePlayer* p)
{
	if (!p->throwStack.Empty()) return;
	uint8_t id = p->throwStack.id;
	p->throwStack.Clear();
	if (!id) return;
	for (int i = 0; i < MAX_INV_SLOTS; i++)
		if (p->inv[i].id == id && p->inv[i].count > 0)
		{
			p->throwStack = p->inv[i];
			p->inv[i].Clear();
			return;
		}
}

// "id:개수,id:개수" (진영전 start_items / 생존전 br_start_items)
void BattleContent::GiveStartItems(GamePlayer* p, const std::string& spec)
{
	std::stringstream ss(spec);
	std::string tok;
	while (std::getline(ss, tok, ','))
	{
		size_t c = tok.find(':');
		int id = atoi(tok.substr(0, c).c_str());
		int n = c == std::string::npos ? 1 : atoi(tok.substr(c + 1).c_str());
		const ItemDef* d = (id > 0 && id < 256) ? Item((uint8_t)id) : nullptr;
		if (!d || n <= 0) continue;
		switch (d->cat)
		{
		case ITEM_CAT_GUN:
			if (const WeaponDef* w = m_weapons.Find(d->id); w && w->slot == SLOT_SPECIAL) { p->specialWeaponId = d->id; p->specialDurability = w->durability; p->equipped = SLOT_SPECIAL; p->weaponId = d->id; }
			break;
		case ITEM_CAT_THROW: SetThrow(p, d->id, n); break;
		case ITEM_CAT_VEST: if (p->vest.Empty()) { p->vest.Clear(); p->vest.id = d->id; p->vest.count = 1; p->vest.dur = d->v2; } else AddToInventory(p, d->id, 1, d->v2); break;
		case ITEM_CAT_BAG: if (p->bag.Empty()) { p->bag.Clear(); p->bag.id = d->id; p->bag.count = 1; } else AddToInventory(p, d->id, 1); break;
		default: AddToInventory(p, d->id, n); break;
		}
	}
}

void BattleContent::GiveSpawnLoadout(GamePlayer* p)
{
	ClearInventory(p);
	AddToInventory(p, m_weapons.Items().BandageId(), std::max(0, m_cfg.startBandages));
	if (const WeaponDef* g = m_weapons.Throwable(); g && m_cfg.respawnGrenades > 0) SetThrow(p, g->id, m_cfg.respawnGrenades);
	GiveStartItems(p, m_cfg.startItems);
}

void BattleContent::GiveBrLoadout(GamePlayer* p)
{
	ClearInventory(p);
	AddToInventory(p, m_weapons.Items().BandageId(), std::max(0, m_cfg.startBandages));
	if (const WeaponDef* g = m_weapons.Throwable(); g && m_cfg.brGrenades > 0) SetThrow(p, g->id, m_cfg.brGrenades);
	GiveStartItems(p, m_cfg.brStartItems);
}

void BattleContent::CompactInventory(GamePlayer* p)
{
	int w = 0;
	for (int i = 0; i < MAX_INV_SLOTS; i++)
	{
		if (p->inv[i].Empty()) { p->inv[i].Clear(); continue; }
		if (i != w) { p->inv[w] = p->inv[i]; p->inv[i].Clear(); }
		w++;
	}
}

bool BattleContent::FitsEquip(const ItemDef* d, int e) const
{
	if (!d) return false;
	switch (e)
	{
	case EQUIP_W1: { if (d->cat != ITEM_CAT_GUN) return false; const WeaponDef* w = m_weapons.Find(d->id); return w && w->slot == SLOT_SPECIAL; }
	case EQUIP_THROW: return d->cat == ITEM_CAT_THROW;
	case EQUIP_VEST: return d->cat == ITEM_CAT_VEST;
	case EQUIP_BAG: return d->cat == ITEM_CAT_BAG;
	default: return false;     // W2 권총은 고정
	}
}

bool BattleContent::ReadLoc(GamePlayer* p, Container* c, uint8_t loc, ItemStack& out) const
{
	out.Clear();
	if (IsInvLoc(loc)) { if (loc >= InvCapacity(p)) return false; out = p->inv[loc]; return true; }
	if (IsEquipLoc(loc))
	{
		switch (loc - ITEM_LOC_EQUIP)
		{
		case EQUIP_W1: if (p->specialWeaponId) { out.id = p->specialWeaponId; out.count = 1; out.dur = p->specialDurability; memcpy(out.acc, p->accW1, ACC_SLOTS); } return true;
		case EQUIP_W2: return false;
		case EQUIP_THROW: out = p->throwStack; return true;
		case EQUIP_VEST: out = p->vest; return true;
		case EQUIP_BAG: out = p->bag; return true;
		}
		return false;
	}
	if (IsContLoc(loc))
	{
		if (!c) return false;
		size_t i = loc - ITEM_LOC_CONTAINER;
		if (i < c->items.size()) out = c->items[i];
		return i <= c->items.size();
	}
	return false;
}

void BattleContent::WriteLoc(GamePlayer* p, Container* c, uint8_t loc, const ItemStack& s)
{
	ItemStack v = s;
	if (v.Empty()) v.Clear();
	if (IsInvLoc(loc)) { p->inv[loc] = v; return; }
	if (IsEquipLoc(loc))
	{
		switch (loc - ITEM_LOC_EQUIP)
		{
		case EQUIP_W1: p->specialWeaponId = v.id; p->specialDurability = v.dur; memcpy(p->accW1, v.acc, ACC_SLOTS); break;     // 총의 dur = 남은 내구도 (무기표 durability, v10부터 0)
		case EQUIP_THROW: p->throwStack = v; break;
		case EQUIP_VEST: p->vest = v; break;
		case EQUIP_BAG: p->bag = v; break;
		}
		return;
	}
	if (IsContLoc(loc) && c)
	{
		size_t i = loc - ITEM_LOC_CONTAINER;
		if (i < c->items.size()) c->items[i] = v;          // 빈 칸은 끝에서 정리
		else if (!v.Empty() && c->items.size() < (size_t)MAX_CONTAINER_ITEMS) c->items.push_back(v);
	}
}

void BattleContent::ContainerAdd(Container& c, const ItemStack& s, const ItemTable& items)
{
	if (s.Empty()) return;
	ItemStack left = s;
	const ItemDef* d = items.Find(s.id);
	int stack = d ? d->stack : 1;
	if (stack > 1)
		for (auto& e : c.items)
		{
			if (e.id != left.id || e.count >= stack) continue;
			int m = std::min<int>(left.count, stack - e.count);
			e.count = (uint8_t)(e.count + m);
			left.count = (uint8_t)(left.count - m);
			if (left.count == 0) return;
		}
	if (c.items.size() < (size_t)MAX_CONTAINER_ITEMS) c.items.push_back(left);
}

// 0xFF(알아서)의 목적지
uint8_t BattleContent::AutoTarget(GamePlayer* p, Container* c, uint8_t from, const ItemDef* d) const
{
	if (IsEquipLoc(from))
	{
		if (d->cat == ITEM_CAT_GUN) return c ? ITEM_LOC_CONT_ANY : LOC_NONE;     // 총은 인벤토리에 안 들어감 → 가방에
		return ITEM_LOC_INV_ANY;
	}
	switch (d->cat)
	{
	case ITEM_CAT_GUN: return (uint8_t)(ITEM_LOC_EQUIP + EQUIP_W1);
	case ITEM_CAT_THROW:
	{
		const ItemDef* td = p->throwStack.Empty() ? nullptr : Item(p->throwStack.id);
		if (p->throwStack.Empty() || (p->throwStack.id == d->id && td && p->throwStack.count < td->stack)) return (uint8_t)(ITEM_LOC_EQUIP + EQUIP_THROW);
		if (IsInvLoc(from)) return (uint8_t)(ITEM_LOC_EQUIP + EQUIP_THROW);     // 인벤토리에서 = 바꿔 장착
		return ITEM_LOC_INV_ANY;
	}
	case ITEM_CAT_VEST:
		if (p->vest.Empty() || IsInvLoc(from)) return (uint8_t)(ITEM_LOC_EQUIP + EQUIP_VEST);
		return ITEM_LOC_INV_ANY;
	case ITEM_CAT_BAG:
		if (p->bag.Empty() || IsInvLoc(from)) return (uint8_t)(ITEM_LOC_EQUIP + EQUIP_BAG);
		return ITEM_LOC_INV_ANY;
	default:
		if (IsContLoc(from)) return ITEM_LOC_INV_ANY;
		return c ? ITEM_LOC_CONT_ANY : LOC_NONE;
	}
}

int BattleContent::DoItemMove(GamePlayer* p, Container* c, uint8_t from, uint8_t to, uint8_t count)
{
	ItemStack src;
	if (from == ITEM_LOC_AUTO || from == ITEM_LOC_INV_ANY || from == ITEM_LOC_CONT_ANY) return 0;
	if (!ReadLoc(p, c, from, src) || src.Empty()) return 0;
	const ItemDef* sd = Item(src.id);
	if (!sd) return 0;
	if (to == ITEM_LOC_AUTO) to = AutoTarget(p, c, from, sd);
	if (to == from || to == LOC_NONE) return 0;
	if ((IsContLoc(to) || to == ITEM_LOC_CONT_ANY) && (!c || IsContLoc(from))) return 0;
	if ((IsInvLoc(to) || to == ITEM_LOC_INV_ANY) && sd->cat == ITEM_CAT_GUN) return 0;     // 총은 인벤토리에 넣지 않는다
	const int n = (count == 0 || count > src.count) ? src.count : count;

	InvSnapshot snap; snap.Save(p);
	std::vector<ItemStack> contSnap;
	if (c) contSnap = c->items;
	const uint8_t prevSpecial = p->specialWeaponId;
	bool ok = false;

	if (to == ITEM_LOC_INV_ANY)
	{
		// 인벤토리 아무 곳: 원래 자리에서 빼고 합치기·빈 칸 (넣지 못한 것은 원래 자리에 남김)
		ItemStack rest = src;
		WriteLoc(p, c, from, ItemStack());
		int left = AddToInventory(p, src.id, n, src.dur);
		rest.count = (uint8_t)(src.count - n + left);
		WriteLoc(p, c, from, rest);
		ok = left < n;
	}
	else if (to == ITEM_LOC_CONT_ANY)
	{
		size_t before = c->items.size();
		ItemStack moved = src; moved.count = (uint8_t)n;
		ItemStack rest = src; rest.count = (uint8_t)(src.count - n);
		int totalBefore = 0; for (auto& e : c->items) totalBefore += e.count;
		ContainerAdd(*c, moved, m_weapons.Items());
		int totalAfter = 0; for (auto& e : c->items) totalAfter += e.count;
		ok = totalAfter - totalBefore == n;
		(void)before;
		if (ok) WriteLoc(p, c, from, rest);
	}
	else if (IsInvLoc(to) || IsEquipLoc(to) || IsContLoc(to))
	{
		if (IsEquipLoc(to) && !FitsEquip(sd, to - ITEM_LOC_EQUIP)) ok = false;
		else if (IsInvLoc(to) && to >= InvCapacity(p)) ok = false;
		else
		{
			ItemStack dst;
			bool readable = ReadLoc(p, c, to, dst) || (IsInvLoc(to));
			if (IsInvLoc(to)) dst = p->inv[to];
			if (!readable) ok = false;
			else if (dst.Empty())
			{
				ItemStack moved = src; moved.count = (uint8_t)n;
				if (IsEquipLoc(to) && to - ITEM_LOC_EQUIP != EQUIP_THROW) moved.count = 1;
				ItemStack rest = src; rest.count = (uint8_t)(src.count - moved.count);
				WriteLoc(p, c, from, rest);
				WriteLoc(p, c, to, moved);
				ok = true;
			}
			else if (dst.id == src.id && sd->stack > 1)
			{
				int m = std::min<int>(n, sd->stack - dst.count);
				if (m > 0)
				{
					dst.count = (uint8_t)(dst.count + m);
					ItemStack rest = src; rest.count = (uint8_t)(src.count - m);
					WriteLoc(p, c, to, dst);
					WriteLoc(p, c, from, rest);
					ok = true;
				}
			}
			else
			{
				// 바꾸기: 통째로만, 상대 묶음이 원래 자리에 들어갈 수 있어야 한다
				const ItemDef* dd = Item(dst.id);
				bool back = dd != nullptr && n == src.count;
				if (back && IsEquipLoc(from)) back = FitsEquip(dd, from - ITEM_LOC_EQUIP);
				if (back && IsInvLoc(from)) back = dd->cat != ITEM_CAT_GUN;
				if (back)
				{
					WriteLoc(p, c, from, dst);
					WriteLoc(p, c, to, src);
					ok = true;
				}
			}
		}
	}

	if (ok)
	{
		// 가방 칸 수: 넘치면 앞으로 당기고, 그래도 넘치면 되돌린다
		const int cap = InvCapacity(p);
		int used = 0;
		bool beyond = false;
		for (int i = 0; i < MAX_INV_SLOTS; i++) if (!p->inv[i].Empty()) { used++; if (i >= cap) beyond = true; }
		if (used > cap) ok = false;
		else if (beyond) CompactInventory(p);
	}
	if (!ok)
	{
		snap.Restore(p);
		if (c) c->items = contSnap;
		return 0;
	}
	if (c)
		c->items.erase(std::remove_if(c->items.begin(), c->items.end(), [](const ItemStack& s) { return s.Empty(); }), c->items.end());
	ApplyWeaponChange(p, prevSpecial);
	return 1;
}

// W1이 바뀐 뒤: 없어지면 권총, 새로 생기면(전에 없었으면) 바로 장착 (v9 규칙), 다른 총으로 바뀌면 장착 무기 갱신
void BattleContent::ApplyWeaponChange(GamePlayer* p, uint8_t prevSpecial)
{
	if (p->specialWeaponId == prevSpecial) return;
	CancelReload(p);
	StopSpin(p);
	if (p->specialWeaponId == 0)
	{
		p->equipped = SLOT_PISTOL;
		p->weaponId = (uint8_t)m_cfg.defaultWeaponId;
	}
	else
	{
		if (p->equipped != SLOT_SPECIAL) CancelBandage(p);
		p->equipped = SLOT_SPECIAL;
		p->weaponId = p->specialWeaponId;
		const WeaponDef* w = m_weapons.Find(p->weaponId);
		if (w) p->ammo[0] = w->magazineSize;
	}
	const WeaponDef* w = m_weapons.Find(p->weaponId);
	if (w) p->fireTokens = std::min(p->fireTokens, FireTokenCap(w));
}

BattleContent::Container* BattleContent::OpenContainerOf(GamePlayer* p, uint32_t id, float extra)
{
	if (id == 0 || p->openContainerId != id) return nullptr;
	auto it = m_containers.find(id);
	if (it == m_containers.end())
	{
		p->openContainerId = 0;
		std::vector<uint32_t> gone{ id };
		SendContainerDelete(p, gone);
		return nullptr;
	}
	Container& c = it->second;
	float ex = c.x - p->x, ez = c.z - p->z;
	float maxD = m_cfg.interactRange + extra;
	if (ex * ex + ez * ez > maxD * maxD) { p->openContainerId = 0; return nullptr; }
	return &c;
}

void BattleContent::HandleItemMove(GamePlayer* p, uint8_t from, uint8_t to, uint8_t count, uint32_t containerId, uint32_t now)
{
	(void)now;
	Container* c = containerId ? OpenContainerOf(p, containerId, 1.0f) : nullptr;
	const bool needC = IsContLoc(from) || IsContLoc(to) || to == ITEM_LOC_CONT_ANY;
	int ok = (needC && !c) ? 0 : DoItemMove(p, c, from, to, count);
	SendInventory(p);      // 성공·실패 모두 (실패면 클라 화면을 서버 상태로 되돌림)
	if (!c) return;
	if (!ok) { SendContents(p, *c); return; }
	if (!IsContLoc(from) && !IsContLoc(to) && to != ITEM_LOC_CONT_ANY && !(to == ITEM_LOC_AUTO)) return;
	BroadcastContents(*c);
	if (c->items.empty()) RemoveContainer(c->id);
}

////////////////////////////////////////////////////////////////////////
// 방탄복 (29.3)
////////////////////////////////////////////////////////////////////////
uint16_t BattleContent::ArmorReduce(GamePlayer* victim, uint16_t damage)
{
	if (victim->IsDowned() || victim->vest.Empty() || victim->vest.dur == 0 || damage == 0) return damage;
	const ItemDef* d = Item(victim->vest.id);
	if (!d || d->cat != ITEM_CAT_VEST || d->v1 == 0) return damage;
	uint16_t reduced = (uint16_t)std::max(1, (int)lroundf(damage * (100 - d->v1) / 100.0f));
	victim->vest.dur = (uint16_t)(victim->vest.dur > damage ? victim->vest.dur - damage : 0);
	if (!victim->disconnecting)
	{
		Packet* pkt = Packet::NetAlloc();
		W16(pkt, PT_SC_EQUIP_DUR);
		W8(pkt, (uint8_t)EQUIP_VEST);
		W8(pkt, victim->vest.id);
		W16(pkt, victim->vest.dur);
		SendTo(victim, pkt);
	}
	return reduced;
}

////////////////////////////////////////////////////////////////////////
// 패킷
////////////////////////////////////////////////////////////////////////
void BattleContent::SendItemDefs(GamePlayer* p)
{
	const auto& defs = m_weapons.Items().All();
	for (size_t start = 0; start < defs.size(); start += MAX_ITEM_DEFS_PER_PACKET)
	{
		size_t n = std::min(defs.size() - start, (size_t)MAX_ITEM_DEFS_PER_PACKET);
		Packet* pkt = Packet::NetAlloc();
		W16(pkt, PT_SC_ITEM_DEFS);
		W8(pkt, (uint8_t)n);
		for (size_t i = start; i < start + n; i++)
		{
			const ItemDef& d = defs[i];
			W8(pkt, d.id); W8(pkt, d.cat); W8(pkt, d.stack); W8(pkt, d.level); W16(pkt, d.v1); W16(pkt, d.v2);
		}
		SendTo(p, pkt);
	}
}

void BattleContent::SendInventory(GamePlayer* p)
{
	Packet* pkt = Packet::NetAlloc();
	W16(pkt, PT_SC_INVENTORY);
	W8(pkt, p->equipped);
	const int cap = InvCapacity(p);
	W8(pkt, (uint8_t)cap);
	for (int e = 0; e < EQUIP_COUNT; e++)
	{
		ItemStack s;
		const uint8_t* acc = nullptr;
		switch (e)
		{
		case EQUIP_W1: if (p->specialWeaponId) { s.id = p->specialWeaponId; s.count = 1; s.dur = p->specialDurability; } acc = p->accW1; break;
		case EQUIP_W2: s.id = (uint8_t)m_cfg.defaultWeaponId; s.count = 1; acc = p->accW2; break;
		case EQUIP_THROW: s = p->throwStack; break;
		case EQUIP_VEST: s = p->vest; break;
		case EQUIP_BAG: s = p->bag; break;
		}
		if (s.Empty()) s.Clear();
		W8(pkt, s.id); W8(pkt, s.count); W16(pkt, s.dur);
		for (int a = 0; a < ACC_SLOTS; a++) W8(pkt, acc ? acc[a] : s.acc[a]);
	}
	uint8_t n = 0;
	for (int i = 0; i < cap; i++) if (!p->inv[i].Empty()) n++;
	W8(pkt, n);
	for (int i = 0; i < cap; i++)
	{
		const ItemStack& s = p->inv[i];
		if (s.Empty()) continue;
		W8(pkt, (uint8_t)i); W8(pkt, s.id); W8(pkt, s.count); W16(pkt, s.dur);
	}
	SendTo(p, pkt);
}

void BattleContent::SendContents(GamePlayer* to, const Container& c)
{
	Packet* pkt = Packet::NetAlloc();
	W16(pkt, PT_SC_CONTAINER_CONTENTS);
	W32(pkt, c.id);
	size_t n = std::min(c.items.size(), (size_t)MAX_CONTAINER_ITEMS);
	W8(pkt, (uint8_t)n);
	for (size_t i = 0; i < n; i++)
	{
		const ItemStack& s = c.items[i];
		W8(pkt, s.id); W8(pkt, s.count); W16(pkt, s.dur);
	}
	SendTo(to, pkt);
}

////////////////////////////////////////////////////////////////////////
// 연막 (29.5): 피해 없음. 시야만 가린다(클라 연출·더미 시야). 방 전체에 알린다
////////////////////////////////////////////////////////////////////////
void BattleContent::CreateSmoke(float x, float z, float y, float r, uint32_t now)
{
	Smoke s{ m_nextSmokeId++, x, z, y, r, now, now + (uint32_t)std::max(1000, m_cfg.smokeMs) };
	if (m_nextSmokeId == 0) m_nextSmokeId = 1;
	m_smokes.push_back(s);
	std::vector<unsigned long long> hs;
	AllHandles(hs);
	SendSmoke(hs, s);
}

void BattleContent::SendSmoke(const std::vector<unsigned long long>& hs, const Smoke& s)
{
	if (hs.empty()) return;
	Packet* pkt = Packet::Alloc();
	W16(pkt, PT_SC_SMOKE);
	W32(pkt, s.id);
	WF(pkt, s.x); WF(pkt, s.z);
	W8(pkt, EncodeY(s.y));
	W8(pkt, (uint8_t)std::min(255.0f, s.r * 10.0f + 0.5f));
	W32(pkt, s.start);
	W32(pkt, s.end);
	Multicast(hs, pkt);
}
