#pragma once
////////////////////////////////////////////////////////////////////////
// 맵 상수 + 장애물 맵 (NetLib 의존 없음)
//  - GameServer와 DummyClient가 함께 컴파일한다.
////////////////////////////////////////////////////////////////////////
#include <vector>
#include <string>
#include <cstdint>
#include <cmath>

#include "WarMapData.h"

namespace MapConst
{
	// v18 (game-spec 31장): 남극 맵 1320 x 1320m = 섹터 60m x 22 x 22. 크기는 지명 표(WarMapData.h, 맵 굽기가 생성)에서 온다.
	//  BLOCKOV_MAP_V11로 컴파일하면 옛 v11 맵 960 x 480 (서버 기능 테스트 전용)
	const float SectorSize = 60.0f;
	const int SectorCountX = WarMapData::WorldW / 60;     // 가로(X) 섹터 수 (22)
	const int SectorCountY = WarMapData::WorldH / 60;     // 세로(Z) 섹터 수 (22)
	const int SectorCells = SectorCountX * SectorCountY;
	const float WorldW = SectorSize * SectorCountX;     // 1320
	const float WorldH = SectorSize * SectorCountY;     // 1320
	const int WorldCellsX = WarMapData::WorldW;  // 장애물 격자: 1m x 1m
	const int WorldCellsY = WarMapData::WorldH;
	const float MinPos = 2.0f;                  // 외벽 두께 2
	const float MaxPosX = WorldW - 2.0f;        // 1318
	const float MaxPosZ = WorldH - 2.0f;        // 1318
	static_assert(WarMapData::WorldW % 60 == 0 && WarMapData::WorldH % 60 == 0, "맵 크기는 섹터(60m)의 배수여야 한다");

	inline int ToSectorX(float v)
	{
		int s = (int)(v / SectorSize);
		if (s < 0) s = 0;
		if (s >= SectorCountX) s = SectorCountX - 1;
		return s;
	}
	inline int ToSectorZ(float v)
	{
		int s = (int)(v / SectorSize);
		if (s < 0) s = 0;
		if (s >= SectorCountY) s = SectorCountY - 1;
		return s;
	}

	// 영토 단위 (v11, game-spec 22.2): 거점 r = 0..Regions-1 (WarMapData::Points 순서, map/v11/out/points.json).
	//  위치의 거점 = 가장 가까운 거점 (보로노이). v0.20까지의 구역 격자 7x5는 없어졌다
	const int Regions = WarMapData::Count;       // 15 (v11은 13)
	inline int RegionOfPos(float x, float z) { return WarMapData::PointOfPos(x, z); }
	inline int RegionOfSector(int sx, int sy) { return RegionOfPos((sx + 0.5f) * SectorSize, (sy + 0.5f) * SectorSize); }
	inline float RegionCenterX(int r) { return WarMapData::Points[r].x; }
	inline float RegionCenterZ(int r) { return WarMapData::Points[r].z; }
}

////////////////////////////////////////////////////////////////////////
// 장애물 맵 (BMP, 1픽셀 = 1m x 1m, 이미지 좌하단 = 월드 (0,0), 위쪽 = +Z)
//  - 빨강(R>=150, G<=100, B<=100): DEST → 파괴 가능한 엄폐물 (멀쩡하면 이동·총알 차단, 파괴되면 통과)
//                                  체력 단계 level = 1 + (R-150)*9/105 (1~10), 체력 = level*10
//  - 어두운 픽셀(밝기 < 64)  : WALL  → 이동·총알 차단
//  - 중간 밝기(64 ~ 223)     : LOW   → 이동만 차단 (총알 통과)
//  - 밝은 픽셀(>= 224)       : EMPTY
//  - 파랑(B>=150, R<=100, G<=100): FLAG  → 점령 깃발 위치 (빈 칸) (18.7)
//  - 초록(G>=150, R<=100, B<=100): SPAWN → 부활 거점 위치 (빈 칸)
//    v11: 깃발·부활 거점은 WarMapData(거점 연결표)에서 온다. BMP 깃발은 거점 위치를 덮어쓰는 용도로만, BMP 부활 거점은 무시(경고)
//  - v0.20 지형: 언덕(갈색) = WALL, 강(파랑) = LOW, 다리(황토) = EMPTY (TerrainOf)
//  판정 순서: 파괴 가능(빨강) → 깃발(파랑) → 부활 거점(초록) → 지형 → 밝기
//  셀 값(해시 대상): EMPTY 0, LOW 1, WALL 2, DEST 3 + level*16, FLAG 4, SPAWN 8 (하위 2비트 = 종류 → 마커 칸은 EMPTY)
//  파괴 가능 엄폐물 1개 = 같은 셀 값으로 상하좌우 이어진 칸 묶음. id는 z→x 순서로 처음 만나는 묶음부터 0,1,2...
//  (클라 ObstacleMapImporter와 같은 규칙·같은 해시)
//  1/4/8/24/32bpp 비압축 BMP 지원 (그림판 저장 형식)
////////////////////////////////////////////////////////////////////////
class ObstacleMap
{
public:
	enum : uint8_t { EMPTY = 0, LOW = 1, WALL = 2, DEST = 3 };
	enum : uint8_t { CELL_FLAG = 4, CELL_SPAWN = 8 };     // 마커 셀 값 (종류는 EMPTY)

	// v0.20 지형 색 (game-spec 21장). 판정은 언덕 = WALL, 강 = LOW, 다리 = EMPTY (해시도 판정 값으로)
	//  언덕 갈색 R 100~140 · G 60~100 · B 20~60 (예: 120,80,40)
	//  강   파랑 R 0~100 · G 120~200 · B 180~255 (예: 40,150,220)
	//  다리 황토 R 170~230 · G 130~190 · B 70~130 (예: 200,160,100)
	enum : uint8_t { TERRAIN_NONE = 0, TERRAIN_HILL = 1, TERRAIN_RIVER = 2, TERRAIN_BRIDGE = 3 };
	static uint8_t TerrainOf(uint8_t r, uint8_t g, uint8_t b)
	{
		if (r >= 100 && r <= 140 && g >= 60 && g <= 100 && b >= 20 && b <= 60) return TERRAIN_HILL;
		if (r <= 100 && g >= 120 && g <= 200 && b >= 180) return TERRAIN_RIVER;
		if (r >= 170 && r <= 230 && g >= 130 && g <= 190 && b >= 70 && b <= 130) return TERRAIN_BRIDGE;
		return TERRAIN_NONE;
	}

	// 진영전 지점 (game-spec 18.7, v11 22.2): 깃발(본진 제외 거점마다 1개)·부활 거점
	struct WarPoint
	{
		float x, z;
		uint8_t region;
		bool generated;             // BMP에 없어서 서버가 만든 지점
	};

	struct Cover
	{
		uint16_t id;
		uint8_t maxHp;
		int x0, z0, x1, z1;         // 칸 범위 (포함)
		float cx, cz;               // 중심
		int sx, sy;                 // 중심 섹터
		uint32_t cellStart, cellCount;   // CoverCells() 안의 범위 (z*WorldCellsX+x)
	};
	static const int MAX_COVERS = 65000;

	bool LoadBmp(const char* path, std::string& err);
	bool Loaded() const { return m_loaded; }

	uint8_t At(int x, int z) const
	{
		if (x < 0 || z < 0 || x >= MapConst::WorldCellsX || z >= MapConst::WorldCellsY) return WALL;
		if (!m_loaded) return EMPTY;
		return (uint8_t)(m_cells[(size_t)z * MapConst::WorldCellsX + x] & 3);
	}
	bool BlocksMove(int x, int z) const { return At(x, z) != EMPTY; }
	// 방의 파괴 상태(엄폐물 id별)를 반영한 이동 차단. destroyed가 없으면 BlocksMove와 같다
	bool BlocksMove(int x, int z, const uint8_t* destroyed) const
	{
		uint8_t t = At(x, z);
		if (t == EMPTY) return false;
		if (t == DEST && destroyed)
		{
			int id = CoverAt(x, z);
			return !(id >= 0 && destroyed[id]);
		}
		return true;
	}
	// 파괴 상태를 모를 때(정적): 파괴 가능 엄폐물도 총알을 막는 것으로 본다
	bool BlocksBullet(int x, int z) const { uint8_t t = At(x, z); return t == WALL || t == DEST; }
	// 파괴 가능 엄폐물 id (없으면 -1)
	int CoverAt(int x, int z) const
	{
		if (!m_loaded || x < 0 || z < 0 || x >= MapConst::WorldCellsX || z >= MapConst::WorldCellsY) return -1;
		return (int)m_coverOf[(size_t)z * MapConst::WorldCellsX + x] - 1;
	}
	const std::vector<Cover>& Covers() const { return m_covers; }
	const std::vector<uint32_t>& CoverCells() const { return m_coverCells; }
	// 점(x,z)에서 엄폐물 칸까지 최단 거리
	float DistanceToCover(int coverId, float x, float z) const;

	// 원(x,z,r)이 이동 차단 셀과 겹치는가 (destroyed: 파괴된 엄폐물 칸은 빈 칸으로 본다)
	bool CircleBlocked(float x, float z, float r, const uint8_t* destroyed = nullptr) const;
	// 선분 A→B가 지나는 셀 중 차단 셀이 있는가
	//  bullets=false: WALL+LOW+멀쩡한 DEST(이동). destroyed가 없으면 DEST는 항상 막음
	//  bullets=true : WALL + 멀쩡한 DEST. destroyed(엄폐물 id별 파괴 여부)가 없으면 DEST는 항상 막음. ignoreCover는 막지 않음
	bool SegmentBlocked(float ax, float az, float bx, float bz, bool bullets,
	                    const uint8_t* destroyed = nullptr, int ignoreCover = -1) const;
	// (x,z) 근처에서 반경 r 원이 비어 있는 위치 탐색 (나선형, 최대 maxDist)
	bool FindFree(float& x, float& z, float r, float maxDist) const;

	// 진영전 지점 확정 (LoadBmp 성공 여부와 관계없이 1번 호출). 경고 문장을 warnings에 넣는다
	//  - 깃발: 본진(cx 0, 6)을 뺀 25구역마다 1개. 없으면 구역 중심 근처 빈 칸, 여러 개면 id 순 첫 번째, 본진 깃발은 무시
	//  - 부활 거점: BMP 지점 전부 + 본진 열마다 3개 이상(모자라면 cy 0,2,4 구역 중심에 생성)
	void FinalizeWarPoints(std::vector<std::string>& warnings);
	// 구역 r의 깃발 (본진이면 nullptr)
	const WarPoint* FlagOfRegion(int r) const { return (r >= 0 && r < MapConst::Regions && m_flagOf[r] >= 0) ? &m_flags[m_flagOf[r]] : nullptr; }
	const std::vector<WarPoint>& Flags() const { return m_flags; }
	const std::vector<WarPoint>& SpawnPoints() const { return m_spawns; }

	// ---- 높이 필드 (game-spec 24장, 설계 br-mode-design 1.3) ----
	//  floor.raw (map/v11/floor_map.py): 칸마다 올라설 수 있는 낮은 엄폐물 윗면 높이 (u8, 0.1m, z=0 줄부터).
	//  LOW 칸 중 floor > 0만 올라설 수 있다(모래주머니·바리케이드·차량·자재). floor 0인 LOW = 물(들어갈 수 없음).
	//  파괴 가능 엄폐물은 올라설 수 없다(2D 탄 판정). 사격·명중은 v15부터 탄 높이를 쓴다(BulletGroundStop, game-spec 27장).
	//  서버·DummyClient·클라(C# HeightField)가 같은 공식을 쓴다 (test/height_vectors.json)
	struct HeightParams { float jumpVelocity = 7.0f, gravity = 16.33f, stepHeight = 0.4f; };     // v17 (game-spec 30장)
	struct VState { float y = 0, vy = 0; bool air = false; };
	bool LoadFloor(const char* path, std::string& err);
	bool FloorLoaded() const { return m_floorLoaded; }
	uint32_t FloorHash() const { return m_floorHash; }
	int FloorCells() const { return m_floorCells; }
	// 칸 윗면 높이(m). 올라설 수 있는 LOW 칸이 아니면 0
	float FloorAt(int x, int z) const
	{
		if (!m_floorLoaded || x < 0 || z < 0 || x >= MapConst::WorldCellsX || z >= MapConst::WorldCellsY) return 0;
		return m_floor[(size_t)z * MapConst::WorldCellsX + x] * 0.1f;
	}
	// 발 높이 y로 칸에 들어갈 수 있는가: 빈 칸 o, 벽·멀쩡한 파괴 가능·물 x, 올라설 수 있는 칸은 윗면 <= y + stepHeight + tol
	bool CanEnter(int x, int z, float y, const uint8_t* destroyed, const HeightParams& hp, float tol = 0) const;
	// 원(x,z,r)이 높이 y에서 막히는가 (CircleBlocked의 높이 판)
	bool CircleBlockedAt(float x, float z, float r, float y, const uint8_t* destroyed, const HeightParams& hp, float tol = 0) const;
	// 발밑 바닥 = 원(x,z,r)과 겹치는 칸 윗면 높이의 최댓값 (r은 이동 판정과 같은 characterRadius - 0.1)
	float FootFloor(float x, float z, float r) const;
	// 수평 이동 a→b(dt초)와 수직 상태(중력·착지·떨어짐)를 함께 진행한다. 0.25m·0.05초 단위 조각.
	//  조각마다 중심 칸을 CanEnter로 검사, 끝에서 원(r)을 검사. 막히면 false (상태·out은 막히기 직전 조각까지)
	bool StepMove(VState& s, float ax, float az, float bx, float bz, float dt, float r,
	              const uint8_t* destroyed, const HeightParams& hp, float tol = 0, float* outX = nullptr, float* outZ = nullptr) const;

	// ---- 곡사·폭발 (game-spec 25장, 클라 ObstacleMap.LobLanding과 같은 규칙) ----
	// 곡사 착탄 (2026-12-11): a(발 높이 ay)에서 b로 포물선(시작 ay + 1.3m, 끝 b 바닥 + 0.15m, 꼭대기 높이 max(2, 거리 × 0.35))을
	// 0.25m 간격으로 따라간다. WALL 칸을 그 높이가 LobWallHeight(7m, 화면의 벽 최소 높이)보다 낮게 지나면 벽에 맞은 것 → 그 앞 지점,
	// 높게 지나면 넘어간다. 끝까지 가면 마지막으로 WALL이 아닌 지점 (b 칸이 벽이면 그 앞). 클라 ObstacleMap.LobTrace와 같은 식
	// hitWall = 벽에 맞음, hitY = 맞은 높이 (유탄은 그 높이에서 폭발, 수류탄은 벽 앞 바닥으로 떨어진다)
	static constexpr float LobWallHeight = 7.0f, LobStartHeight = 1.3f, LobEndHeight = 0.15f;
	void LobLanding(float ax, float az, float ay, float bx, float bz, float& lx, float& lz, float& hitY, bool& hitWall) const;
	// 직사 탄이 처음 막히는 거리 (WALL 또는 멀쩡한 DEST, 0.1m 단위). 막히지 않으면 maxDist
	float BulletDistance(float ax, float az, float dx, float dz, float maxDist, const uint8_t* destroyed) const;
	// v15 (game-spec 27.3): 탄 높이(y0 + slope × d)가 칸 윗면(LOW = 바닥 높이 필드, 그 밖 0)보다 낮아지는 첫 거리 (0.1m 단위).
	//  벽·DEST는 보지 않는다(BulletDistance·SegmentBlocked). 멈추지 않으면 maxDist. 클라 ObstacleMap.BulletGroundStop과 같은 식
	float BulletGroundStop(float ax, float az, float y0, float slope, float dx, float dz, float maxDist) const;
	static constexpr float MuzzleHeight = 1.3f;          // 탄 출발 높이 = 발 + 1.3m
	static constexpr float BodyBelow = 0.3f, BodyAbove = 2.3f;     // 몸통 높이 판정 = [발 - 0.3, 발 + 2.3]

	uint32_t Hash() const { return m_hash; }
	int WallCells() const { return m_wall; }
	int LowCells() const { return m_low; }
	int DestCells() const { return m_dest; }
	int ImageWidth() const { return m_imgW; }
	int ImageHeight() const { return m_imgH; }

private:
	void ComputeHash();
	void BuildCovers();
	void CollectMarkers(uint8_t cellValue, std::vector<WarPoint>& out) const;

	bool m_loaded = false;
	std::vector<uint8_t> m_cells;           // 셀 값 (하위 2비트 = 종류, DEST는 상위 4비트 = level)
	std::vector<uint16_t> m_coverOf;        // 엄폐물 id + 1 (0 = 없음)
	std::vector<Cover> m_covers;
	std::vector<uint32_t> m_coverCells;
	std::vector<WarPoint> m_flags;          // 깃발 (FlagOfRegion으로 조회)
	int m_flagOf[MapConst::Regions] = {};
	std::vector<WarPoint> m_spawns;
	uint32_t m_hash = 0;
	std::vector<uint8_t> m_floor;           // 윗면 높이 (0.1m), 올라설 수 있는 LOW 칸만
	bool m_floorLoaded = false;
	uint32_t m_floorHash = 0;
	int m_floorCells = 0;
	int m_wall = 0, m_low = 0, m_dest = 0, m_imgW = 0, m_imgH = 0;
};
