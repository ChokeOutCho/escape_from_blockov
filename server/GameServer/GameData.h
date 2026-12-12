#pragma once
////////////////////////////////////////////////////////////////////////
// 불변 게임 데이터: 무기 테이블(weapons.txt), 맵 상수.
// 로드 후 읽기 전용 → 모든 Content가 락 없이 공유.
////////////////////////////////////////////////////////////////////////
#include <vector>
#include <string>
#include <cstdint>
#include <cmath>

#include "ObstacleMap.h"

struct WeaponDef
{
	uint8_t id = 0;
	std::string name;
	uint16_t damage = 0;
	float range = 0;
	float projectileSpeed = 0;
	uint16_t fireIntervalMs = 0;
	float projectileRadius = 0;
	uint16_t magazineSize = 0;
	uint16_t reloadMs = 0;
	float spreadDeg = 0;
	uint8_t pellets = 1;
	uint8_t pierce = 0;
	float jitterDeg = 0;        // 발사 방향 무작위 흔들림 ±jitterDeg (클라 적용)
	uint16_t durability = 0;    // 특수 총 최대 내구도(발사 횟수). 0 = 무한
	uint8_t slot = 2;           // 1 특수 총, 2 기본 총
	float moveMult = 1.0f;      // v10: 들고 있을 때 이동속도 배율 (weapons.txt 퍼센트 열, 예 -15 → 0.85)
	uint16_t spinUpMs = 0;      // v10: 예열 시간 (기관총). 0 = 없음
	// v13 곡사·폭발 (game-spec 25장): kind 0 직사 / 1 유탄(짧게 = 직사 후 폭발, 길게 = 곡사) / 2 투척(수류탄) / 3 연막탄(v16, 29장: blastRadius = 연기 반경, 피해 없음)
	uint8_t kind = 0;
	float blastRadius = 0;      // 폭발 반경 (m). damage = 폭발 중심 피해
	uint16_t fuseMs = 0;        // 착탄 뒤 폭발까지 (수류탄)
	bool Explosive() const { return kind != 0; }
	bool Thrown() const { return kind == 2 || kind == 3; }      // 투척 칸 (수류탄·연막탄)
};
const uint8_t WEAPON_KIND_DIRECT = 0, WEAPON_KIND_LAUNCHER = 1, WEAPON_KIND_THROW = 2, WEAPON_KIND_SMOKE = 3;
// 곡사·투척 비행 시간 (클라 GameSession.LobFlightMs와 같음): 0.6초 + 0.8초 × 거리/사거리
inline uint16_t LobFlightMs(float dist, float range)
{
	float k = range > 0.01f ? dist / range : 0.0f;
	k = k < 0 ? 0 : (k > 1 ? 1 : k);
	return (uint16_t)(600 + (int)(800.0f * k));
}
const uint8_t SLOT_THROW = 5;     // weapons.txt slot 5 = 투척 (장착 무기가 아님, 투척 칸 개수로 쓴다)

// v16 아이템 (items.txt, game-spec 29장). 총·투척 아이템 id = 무기 id
struct ItemDef
{
	uint8_t id = 0;
	std::string name;
	uint8_t cat = 0;            // ITEM_CAT_* (GameProtocol.h)
	uint8_t stack = 1;          // 한 칸에 겹치는 최대 개수
	uint8_t level = 0;          // 방탄복·가방 레벨
	uint16_t v1 = 0, v2 = 0;    // 방탄복: v1 피해 감소 %, v2 최대 내구도 / 가방: v1 추가 칸
};

class WeaponTable;
class ItemTable
{
public:
	ItemTable() { for (auto& i : m_index) i = -1; }
	// 형식: id name cat stack level v1 v2 (# 주석). 파일이 없으면 무기표(총·투척) + 붕대(20)로 기본 표를 만든다
	bool Load(const char* path, const WeaponTable& weapons, std::string& log);
	const ItemDef* Find(uint8_t id) const { return (id && m_index[id] >= 0) ? &m_defs[m_index[id]] : nullptr; }
	const std::vector<ItemDef>& All() const { return m_defs; }
	uint8_t FirstOf(uint8_t cat) const { for (const auto& d : m_defs) if (d.cat == cat) return d.id; return 0; }
	uint8_t BandageId() const { return FirstOf(3); }
private:
	void Index();
	std::vector<ItemDef> m_defs;
	int16_t m_index[256];       // id → m_defs 위치 (-1 = 없음). 복사해도 안전하게 포인터 대신 위치
};

class WeaponTable
{
public:
	// 형식(공백 구분, # 주석):
	// id name damage range speed intervalMs radius magazine reloadMs spreadDeg pellets pierce [jitterDeg durability slot [movePct spinUpMs [kind blastRadius fuseMs]]]
	// (v6 열 3개는 생략 가능: 0 0 2, v10 열 2개: 0 0). durability는 v10부터 쓰지 않음(탄창)
	// maxRange: 시야 보장 거리(섹터 크기 × 시야 반경). 넘으면 잘라낸다 (game-spec 3.1)
	bool Load(const char* path, float maxRange);
	const WeaponDef* Find(uint8_t id) const;
	const std::vector<WeaponDef>& All() const { return m_defs; }
	// 투척 무기 (slot 5, 수류탄). 없으면 nullptr
	const WeaponDef* Throwable() const
	{
		for (const auto& d : m_defs) if (d.kind == WEAPON_KIND_THROW) return &d;
		return nullptr;
	}
	// v16 아이템 표 (무기표와 함께 읽기 전용으로 공유)
	ItemTable& Items() { return m_items; }
	const ItemTable& Items() const { return m_items; }
	// 특수 총(slot 1) 목록 (에어드랍 내용물 선택용)
	std::vector<const WeaponDef*> Specials() const
	{
		std::vector<const WeaponDef*> v;
		for (const auto& d : m_defs) if (d.slot == 1) v.push_back(&d);
		return v;
	}

private:
	std::vector<WeaponDef> m_defs;
	ItemTable m_items;
};
