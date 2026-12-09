#include "GameData.h"
#include "NetLibBridge.h"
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
		d.kind = (uint8_t)(kind == 1 || kind == 2 ? kind : 0);
		d.blastRadius = (!std::isfinite(blast) || blast < 0) ? 0 : (blast > 15 ? 15 : blast);
		d.fuseMs = (uint16_t)(fuse < 0 ? 0 : (fuse > 10000 ? 10000 : fuse));
		if (d.kind != 0 && d.blastRadius < 0.5f) { GameLog("[weapons] weapon %d explosive without blastRadius, set 3", id); d.blastRadius = 3; }
		movePct = movePct < -90 ? -90 : (movePct > 200 ? 200 : movePct);
		d.moveMult = 1.0f + movePct / 100.0f;
		d.spinUpMs = (uint16_t)(spinUp < 0 ? 0 : (spinUp > 10000 ? 10000 : spinUp));
		d.jitterDeg = (jitter < 0 || !std::isfinite(jitter)) ? 0 : (jitter > 45 ? 45 : jitter);
		d.durability = (uint16_t)(durability < 0 ? 0 : (durability > 65535 ? 65535 : durability));
		d.slot = (uint8_t)(slot == 1 ? 1 : (slot == 5 ? 5 : 2));
		if (d.kind == WEAPON_KIND_THROW) d.slot = SLOT_THROW;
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
