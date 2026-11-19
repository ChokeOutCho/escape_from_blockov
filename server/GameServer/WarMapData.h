#pragma once
////////////////////////////////////////////////////////////////////////
// v11 섬 맵 거점 연결표 - map/v11/export_war_map.py가 생성 (직접 고치지 말 것)
//  원본: map/v11/island_v11.json (points, point_links) → bake_map.py → out/points.json
//  영토 단위 = 거점 r (0..Count-1). 위치의 거점 = 가장 가까운 거점. 진영 0 = A(L), 1 = B(R), 2 = 중립
//  NetLib 의존 없음 (DummyClient도 사용)
////////////////////////////////////////////////////////////////////////
#include <cstdint>

namespace WarMapData
{
	const int WorldW = 960, WorldH = 480;
	const int Count = 13;
	const int MaxAdj = 4;
	const int BaseL = 0, BaseR = 1;     // 본진 거점 (A, B)

	struct Point
	{
		const char* id;
		float x, z;
		uint8_t startOwner;     // 0 L, 1 R, 2 중립
		bool isBase;
		int8_t adjCount;
		int8_t adj[MaxAdj];
	};

	const Point Points[Count] =
	{
		{ "A", 70.0f, 260.0f, 0, true, 3, { 2, 5, 8, -1 } },      // 0
		{ "B", 890.0f, 260.0f, 1, true, 3, { 3, 6, 9, -1 } },      // 1
		{ "N1", 220.0f, 366.0f, 0, false, 2, { 0, 4, -1, -1 } },      // 2
		{ "N3", 740.0f, 366.0f, 1, false, 2, { 1, 4, -1, -1 } },      // 3
		{ "N2", 480.0f, 412.0f, 2, false, 3, { 2, 3, 7, -1 } },      // 4
		{ "M1", 265.0f, 260.0f, 0, false, 3, { 0, 7, 10, -1 } },      // 5
		{ "M3", 695.0f, 260.0f, 1, false, 3, { 1, 7, 11, -1 } },      // 6
		{ "M2", 480.0f, 266.0f, 2, false, 3, { 5, 6, 4, -1 } },      // 7
		{ "S1", 165.0f, 135.0f, 0, false, 2, { 0, 10, -1, -1 } },      // 8
		{ "S5", 795.0f, 135.0f, 1, false, 2, { 1, 11, -1, -1 } },      // 9
		{ "S2", 308.0f, 131.0f, 0, false, 3, { 5, 8, 12, -1 } },      // 10
		{ "S4", 652.0f, 131.0f, 1, false, 3, { 6, 9, 12, -1 } },      // 11
		{ "S3", 480.0f, 143.0f, 2, false, 2, { 10, 11, -1, -1 } },      // 12
	};

	// 부활 거점 (id 순서 = 서버·클라 부활 거점 번호). 본진은 여러 개, 나머지 거점은 1개
	struct Spawn { uint8_t point; float x, z; };
	const int SpawnCount = 17;
	const Spawn Spawns[SpawnCount] =
	{
		{ 0, 84.0f, 260.0f },     // A
		{ 0, 84.0f, 240.0f },     // A
		{ 0, 84.0f, 282.0f },     // A
		{ 1, 876.0f, 260.0f },     // B
		{ 1, 876.0f, 240.0f },     // B
		{ 1, 876.0f, 282.0f },     // B
		{ 2, 220.0f, 366.0f },     // N1
		{ 3, 740.0f, 366.0f },     // N3
		{ 4, 480.0f, 412.0f },     // N2
		{ 5, 265.0f, 260.0f },     // M1
		{ 6, 695.0f, 260.0f },     // M3
		{ 7, 480.0f, 266.0f },     // M2
		{ 8, 165.0f, 135.0f },     // S1
		{ 9, 795.0f, 135.0f },     // S5
		{ 10, 308.0f, 131.0f },     // S2
		{ 11, 652.0f, 131.0f },     // S4
		{ 12, 480.0f, 143.0f },     // S3
	};

	// 위치 → 거점 (가장 가까운 거점, 같으면 번호가 작은 쪽)
	inline int PointOfPos(float x, float z)
	{
		int best = 0;
		float bd = 1e30f;
		for (int i = 0; i < Count; i++)
		{
			float dx = x - Points[i].x, dz = z - Points[i].z, d = dx * dx + dz * dz;
			if (d < bd) { bd = d; best = i; }
		}
		return best;
	}
}
