#pragma once
////////////////////////////////////////////////////////////////////////
// 더미 길찾기 (v9, game-spec 18.16): 깃발마다 거리장(BFS)을 만들어 벽·건물에 갇히지 않고 깃발로 간다.
//  - 걸을 수 있는 칸: 1m 칸 중심에 반지름(캐릭터 + 여유) 원을 놓았을 때 엄폐물과 겹치지 않는 칸
//    (파괴 가능 엄폐물은 항상 막힌 것으로 본다. 더미는 파괴 상태를 추적하지 않음)
//  - 거리장: 깃발 주변 칸에서 8방향 BFS (대각선은 양옆 칸이 모두 걸을 수 있을 때만)
//  - 구역별로 처음 요청될 때 만들고 이후에는 읽기만 한다 (여러 로직 스레드가 공유, 만들 때만 잠금)
////////////////////////////////////////////////////////////////////////
#include <vector>
#include <memory>
#include <mutex>
#include <cstdint>
#include "../GameServer/ObstacleMap.h"

class NavField
{
public:
	static NavField& Instance() { static NavField s; return s; }

	// 맵을 읽은 뒤 1번 호출 (radius = 캐릭터 반지름)
	void Init(const ObstacleMap& map, float radius);
	bool Ready() const { return m_ready; }

	// (x,z)에서 구역 region의 깃발(fx,fz)로 가는 다음 경유점. 직선으로 걸어갈 수 있는 가장 먼 경로 칸의 중심.
	// 거리장이 없거나 닿을 수 없으면 false
	bool Waypoint(int region, float fx, float fz, float x, float z, float& wx, float& wz);
	// (ax,az)→(bx,bz) 직선이 걸을 수 있는 칸만 지나는가 (0.5m 간격 표본)
	bool LineWalkable(float ax, float az, float bx, float bz) const;

	// 움직이는 목표(파티장·빈사 아군)용 국소 거리장: 목표 둘레 LOCAL_R m 창 안에서 BFS (더미마다 따로 보관)
	static const int LOCAL_R = 40;
	struct Local
	{
		int ox = 0, oz = 0;               // 창 왼쪽 아래 칸
		float tx = 0, tz = 0;             // 만든 때의 목표
		uint32_t builtAt = 0;
		bool ok = false;
		std::vector<uint16_t> d;
	};
	bool BuildLocal(float tx, float tz, Local& out) const;
	bool LocalWaypoint(const Local& L, float x, float z, float& wx, float& wz) const;
	// 구역 깃발이 없을 때(본진) 거리장 목표로 쓰는 구역 가운데
	static void RegionCenter(int region, float& x, float& z)
	{
		x = (region % MapConst::RegionsX) * (MapConst::SectorSize * 3.0f) + MapConst::SectorSize * 1.5f;
		z = (region / MapConst::RegionsX) * (MapConst::SectorSize * 3.0f) + MapConst::SectorSize * 1.5f;
	}

private:
	NavField() = default;
	const std::vector<uint16_t>* Field(int region, float fx, float fz);
	bool Walk(int x, int z) const { return x >= 0 && z >= 0 && x < m_w && z < m_h && m_walk[(size_t)z * m_w + x] != 0; }

	static const uint16_t INF = 0xFFFF;
	bool m_ready = false;
	int m_w = 0, m_h = 0;
	std::vector<uint8_t> m_walk;
	std::mutex m_lock;
	std::unique_ptr<std::vector<uint16_t>> m_fields[MapConst::Regions];
};
