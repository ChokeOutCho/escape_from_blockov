#include "GameData.h"
#include "NetLibBridge.h"
#include "GameProtocol.h"
#include <fstream>
#include <sstream>
#include <iterator>
#include <cmath>

bool WeaponTable::Load(const char* path, float maxRange)
{
	std::ifstream f(path);
	if (!f) return false;
	std::string line;
	while (std::getline(f, line))
	{
		size_t hash = line.find('#');
		if (hash != std::string::npos) line = line.substr(0, hash);
		std::istringstream is(line);
		int id, damage, interval, magazine, reload, pellets, pierce;
		WeaponDef d;
		if (!(is >> id >> d.name >> damage >> d.range >> d.projectileSpeed >> interval >> d.projectileRadius
			>> magazine >> reload >> d.spreadDeg >> pellets >> pierce))
			continue;
		// v6 선택 열: jitterDeg durability slot
		float jitter = 0; int durability = 0, slot = 2, movePct = 0, spinUp = 0;
		int kind = 0, fuse = 0; float blast = 0;
		if (is >> jitter)
		{
			if (!(is >> durability)) durability = 0;
			if (!(is >> slot)) slot = 2;
			else if (is >> movePct)
			{
				if (!(is >> spinUp)) spinUp = 0;
				else if (is >> kind) { if (!(is >> blast)) blast = 0; if (!(is >> fuse)) fuse = 0; }      // v13 (25장)
				else kind = 0;
			}
			else movePct = 0;
		}
		d.kind = (uint8_t)(kind >= 1 && kind <= 3 ? kind : 0);      // v16: 3 연막탄
		d.blastRadius = (!std::isfinite(blast) || blast < 0) ? 0 : (blast > 15 ? 15 : blast);
		d.fuseMs = (uint16_t)(fuse < 0 ? 0 : (fuse > 10000 ? 10000 : fuse));
		if (d.kind != 0 && d.blastRadius < 0.5f) { GameLog("[weapons] weapon %d explosive without blastRadius, set 3", id); d.blastRadius = 3; }
		movePct = movePct < -90 ? -90 : (movePct > 200 ? 200 : movePct);
		d.moveMult = 1.0f + movePct / 100.0f;
		d.spinUpMs = (uint16_t)(spinUp < 0 ? 0 : (spinUp > 10000 ? 10000 : spinUp));
		d.jitterDeg = (jitter < 0 || !std::isfinite(jitter)) ? 0 : (jitter > 45 ? 45 : jitter);
		d.durability = (uint16_t)(durability < 0 ? 0 : (durability > 65535 ? 65535 : durability));
		d.slot = (uint8_t)(slot == 1 ? 1 : (slot == 5 ? 5 : 2));
		if (d.kind == WEAPON_KIND_THROW || d.kind == WEAPON_KIND_SMOKE) d.slot = SLOT_THROW;
		if (id < 1 || id > 255) { GameLog("[weapons] invalid id %d, skipped", id); continue; }
		d.id = (uint8_t)id;
		d.damage = (uint16_t)damage;
		d.fireIntervalMs = (uint16_t)(interval < 1 ? 1 : interval);
		d.magazineSize = (uint16_t)magazine;
		d.reloadMs = (uint16_t)reload;
		d.pellets = (uint8_t)(pellets < 1 ? 1 : (pellets > 8 ? 8 : pellets));
		d.pierce = (uint8_t)(pierce < 0 ? 0 : (pierce > 3 ? 3 : pierce));
		if (d.projectileSpeed <= 0) d.projectileSpeed = 1;
		// 사거리는 시야 보장 거리 이하 (game-spec 3.1)
		if (d.range > maxRange)
		{
			GameLog("[weapons] weapon %d range %.1f > %.1f (view guarantee), clamped", id, d.range, maxRange);
			d.range = maxRange;
		}
		m_defs.push_back(d);
	}
	return !m_defs.empty();
}

const WeaponDef* WeaponTable::Find(uint8_t id) const
{
	for (const auto& d : m_defs)
		if (d.id == id) return &d;
	return nullptr;
}

////////////////////////////////////////////////////////////////////////
// v16 아이템 표 (game-spec 29장)
////////////////////////////////////////////////////////////////////////
void ItemTable::Index()
{
	for (auto& i : m_index) i = -1;
	for (size_t i = 0; i < m_defs.size(); i++) m_index[m_defs[i].id] = (int16_t)i;
}

bool ItemTable::Load(const char* path, const WeaponTable& weapons, std::string& log)
{
	m_defs.clear();
	std::ifstream f(path);
	if (f)
	{
		std::string line;
		while (std::getline(f, line))
		{
			size_t hash = line.find('#');
			if (hash != std::string::npos) line = line.substr(0, hash);
			std::istringstream is(line);
			int id, cat, stack, level, v1, v2;
			ItemDef d;
			if (!(is >> id >> d.name >> cat >> stack >> level >> v1 >> v2)) continue;
			if (id < 1 || id > 255 || cat < 1 || cat > 6) { log += "[items] bad row " + std::to_string(id) + "\n"; continue; }
			bool dup = false;
			for (const auto& e : m_defs) if (e.id == id) dup = true;
			if (dup) { log += "[items] duplicate id " + std::to_string(id) + "\n"; continue; }
			d.id = (uint8_t)id; d.cat = (uint8_t)cat;
			d.stack = (uint8_t)(stack < 1 ? 1 : (stack > 99 ? 99 : stack));
			d.level = (uint8_t)(level < 0 ? 0 : (level > 9 ? 9 : level));
			d.v1 = (uint16_t)(v1 < 0 ? 0 : (v1 > 65535 ? 65535 : v1));
			d.v2 = (uint16_t)(v2 < 0 ? 0 : (v2 > 65535 ? 65535 : v2));
			// 총·투척 아이템 id = 무기 id. 무기표에 없거나 종류가 다르면 버린다
			if (cat == ITEM_CAT_GUN || cat == ITEM_CAT_THROW)
			{
				const WeaponDef* w = weapons.Find(d.id);
				if (!w || (cat == ITEM_CAT_THROW) != w->Thrown()) { log += "[items] item " + std::to_string(id) + " has no matching weapon, skipped\n"; continue; }
				if (cat == ITEM_CAT_GUN) d.stack = 1;
			}
			if (cat == ITEM_CAT_VEST || cat == ITEM_CAT_BAG) d.stack = 1;
			if (cat == ITEM_CAT_VEST && d.v1 > 90) d.v1 = 90;
			m_defs.push_back(d);
		}
	}
	if (m_defs.empty())
	{
		log += std::string("[items] ") + path + " not found or empty: default table (weapons + bandage 20)\n";
		for (const auto& w : weapons.All())
		{
			ItemDef d; d.id = w.id; d.name = w.name;
			d.cat = w.Thrown() ? ITEM_CAT_THROW : ITEM_CAT_GUN;
			d.stack = w.Thrown() ? 3 : 1;
			m_defs.push_back(d);
		}
		bool has20 = false;
		for (const auto& d : m_defs) if (d.id == 20) has20 = true;
		if (!has20) { ItemDef b; b.id = 20; b.name = "Bandage"; b.cat = ITEM_CAT_HEAL; b.stack = 5; m_defs.push_back(b); }
	}
	// 무기표의 총·투척 중 표에 없는 것은 기본값으로 넣는다 (무기만 추가해도 동작)
	for (const auto& w : weapons.All())
	{
		bool found = false;
		for (const auto& d : m_defs) if (d.id == w.id) found = true;
		if (found) continue;
		ItemDef d; d.id = w.id; d.name = w.name;
		d.cat = w.Thrown() ? ITEM_CAT_THROW : ITEM_CAT_GUN;
		d.stack = w.Thrown() ? 3 : 1;
		m_defs.push_back(d);
	}
	Index();
	return true;
}
