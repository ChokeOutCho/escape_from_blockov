#pragma once
#ifdef BLOCKOV_MAP_V11
#include "WarMapDataV11.h"      // 옛 v11 맵 (서버 기능 테스트 빌드 전용)
#else
////////////////////////////////////////////////////////////////////////
// 남극 맵 지명 표 - map/antarctic/export_regions.py가 생성 (직접 고치지 말 것)
//  원본: map/antarctic/antarctic_v1.json (regions, war)
//  영토 단위 = 거점 r (0..Count-1). 위치의 거점 = 가장 가까운 거점. 진영 0 = A(L), 1 = B(R), 2 = 중립
//  NetLib 의존 없음 (DummyClient도 사용)
////////////////////////////////////////////////////////////////////////
#include <cstdint>

namespace WarMapData
{
	const int WorldW = 1320, WorldH = 1320;
	const int Count = 15;
	const int MaxAdj = 4;
	const int BaseL = 10, BaseR = 4;     // 본진 거점 (maze, fuel)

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
		{ "research", 640.0f, 680.0f, 2, false, 4, { 1, 9, 12, 5 } },      // 0
		{ "barracks", 300.0f, 935.0f, 0, false, 4, { 10, 13, 11, 0 } },      // 1
		{ "icebreaker", 1080.0f, 330.0f, 1, false, 3, { 6, 4, 5, -1 } },      // 2
		{ "comms", 1040.0f, 980.0f, 1, false, 3, { 4, 12, 14, -1 } },      // 3
		{ "fuel", 1165.0f, 660.0f, 1, true, 3, { 2, 5, 3, -1 } },      // 4
		{ "power", 950.0f, 500.0f, 1, false, 3, { 0, 2, 4, -1 } },      // 5
		{ "port", 900.0f, 170.0f, 2, false, 2, { 7, 2, -1, -1 } },      // 6
		{ "runway", 540.0f, 270.0f, 2, false, 3, { 8, 9, 6, -1 } },      // 7
		{ "village", 235.0f, 290.0f, 0, false, 2, { 10, 7, -1, -1 } },      // 8
		{ "oldbase", 420.0f, 455.0f, 0, false, 3, { 10, 7, 0, -1 } },      // 9
		{ "maze", 185.0f, 640.0f, 0, true, 3, { 1, 8, 9, -1 } },      // 10
		{ "observatory", 620.0f, 1130.0f, 2, false, 4, { 1, 14, 12, 13 } },      // 11
		{ "drill", 905.0f, 850.0f, 2, false, 3, { 0, 3, 11, -1 } },      // 12
		{ "whale", 225.0f, 1130.0f, 0, false, 2, { 1, 11, -1, -1 } },      // 13
		{ "berg", 1120.0f, 1165.0f, 1, false, 2, { 3, 11, -1, -1 } },      // 14
	};

	// 부활 거점 (id 순서 = 서버·클라 부활 거점 번호). 본진은 여러 개, 나머지 거점은 1개
	struct Spawn { uint8_t point; float x, z; };
	const int SpawnCount = 19;
	const Spawn Spawns[SpawnCount] =
	{
		{ 0, 640.0f, 680.0f },     // research
		{ 1, 300.0f, 935.0f },     // barracks
		{ 2, 1080.0f, 330.0f },     // icebreaker
		{ 3, 1040.0f, 980.0f },     // comms
		{ 4, 1112.0f, 665.0f },     // fuel
		{ 4, 1112.0f, 678.0f },     // fuel
		{ 4, 1112.0f, 690.0f },     // fuel
		{ 5, 950.0f, 500.0f },     // power
		{ 6, 900.0f, 170.0f },     // port
		{ 7, 540.0f, 270.0f },     // runway
		{ 8, 235.0f, 290.0f },     // village
		{ 9, 420.0f, 455.0f },     // oldbase
		{ 10, 262.0f, 640.0f },     // maze
		{ 10, 262.0f, 653.0f },     // maze
		{ 10, 262.0f, 668.0f },     // maze
		{ 11, 620.0f, 1130.0f },     // observatory
		{ 12, 905.0f, 850.0f },     // drill
		{ 13, 225.0f, 1130.0f },     // whale
		{ 14, 1120.0f, 1165.0f },     // berg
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
#endif
