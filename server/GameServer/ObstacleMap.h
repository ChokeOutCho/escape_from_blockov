#pragma once
////////////////////////////////////////////////////////////////////////
// 맵 상수 + 장애물 맵 (NetLib 의존 없음)
//  - GameServer와 DummyClient가 함께 컴파일한다.
////////////////////////////////////////////////////////////////////////
#include <vector>
#include <string>
#include <cstdint>
#include <cmath>

namespace MapConst
{
	// v9 (game-spec 3장): 가로 1050 x 세로 750m = 섹터 21 x 15 = 구역 7열 x 5행
	const float SectorSize = 50.0f;
	const int SectorCountX = 21;                // 가로(X) 섹터 수
	const int SectorCountY = 15;                // 세로(Z) 섹터 수
	const int SectorCells = SectorCountX * SectorCountY;
	const float WorldW = SectorSize * SectorCountX;     // 1050
	const float WorldH = SectorSize * SectorCountY;     // 750
	const int WorldCellsX = 1050;               // 장애물 격자: 1m x 1m
	const int WorldCellsY = 750;
	const float MinPos = 2.0f;                  // 외벽 두께 2
	const float MaxPosX = WorldW - 2.0f;        // 1048
	const float MaxPosZ = WorldH - 2.0f;        // 748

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

	// 구역 (game-spec 3.4, 18.2): 섹터 3x3 = 150m, 7열 x 5행. 인덱스 r = cy*7 + cx (왼쪽 아래 (0,0))
	const int RegionSectors = 3;
	const int RegionsX = 7;                      // 열
	const int RegionsY = 5;                      // 행
	const int Regions = RegionsX * RegionsY;     // 35
	const float RegionSize = SectorSize * RegionSectors;   // 150
	inline int RegionOfSector(int sx, int sy) { return (sy / RegionSectors) * RegionsX + sx / RegionSectors; }
	inline int RegionOfPos(float x, float z) { return RegionOfSector(ToSectorX(x), ToSectorZ(z)); }
	inline float RegionCenterX(int r) { return ((r % RegionsX) + 0.5f) * RegionSize; }
	inline float RegionCenterZ(int r) { return ((r / RegionsX) + 0.5f) * RegionSize; }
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
//  판정 순서: 파괴 가능(빨강) → 깃발(파랑) → 부활 거점(초록) → 밝기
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

	// 진영전 지점 (game-spec 18.7): 깃발(본진 제외 구역마다 1개)·부활 거점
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
		uint32_t cellStart, cellCount;   // CoverCells() 안의 범위 (z*1050+x)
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
	int m_wall = 0, m_low = 0, m_dest = 0, m_imgW = 0, m_imgH = 0;
};
